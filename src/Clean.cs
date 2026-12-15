// `sf-mod-check clean` (0.34.0): the fixes, as byte-to-byte steps on one plugin. Design: NOTES.md "## 0.34.0
// (unreleased): clean (2026-12-14)" > "### Design" (f). This part holds fix 1, the ITM passes:
//   1. read the current bytes with Mutagen; 2. Overrides.FindItms against the masters (a parent with children in the
//   plugin is kept, as check keeps it); 3. drop those records with the raw writer (groups they empty go too);
//   4. repeat on the new bytes until a pass removes nothing, at most Cap passes. xEdit's Quick Auto Clean does the
//   cascade in one post-order walk; one pass per level gives the same result (a ref, then its emptied cell's groups,
//   then the cell itself when it is identical). A pass that would still remove something after the cap is reported as
//   "more remain". The header is left as it is here: fix 4 rewrites HEDR and ONAM afterwards.
// Fix 3 (DropUnusedMasters) drops the masters left unused through edit's --drop-master; fix 4 (FixHeader) sets HEDR's
// count and next ID and removes the ONAM entries of records that left the plugin.
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

/// <summary>One record a fix removed: its type, its FormKey (as text, 000800:Plugin.esm) and its EditorID; Deleted when
/// the plugin had it deleted (an ITM of a record its master deletes too).</summary>
public sealed record CleanRemoval(string Sig, string FormKey, string? EditorId)
{
    public bool Deleted { get; init; }
}

/// <summary>What the ITM passes did: the new bytes, the records removed in order, the passes that removed something,
/// whether ITMs remain after the cap, and the overrides FindItms couldn't compare (in the last pass).</summary>
public sealed class ItmPasses
{
    public required byte[] Output { get; set; }
    public List<CleanRemoval> Removed { get; } = [];
    public int Passes { get; set; }
    public bool MoreRemain { get; set; }
    public int NotCompared { get; set; }
    /// <summary>ITMs Mutagen reported that the raw walk can't place exactly once (a FormID stored twice, or not found):
    /// left in the plugin and reported.</summary>
    public List<string> Unplaced { get; } = [];
}

/// <summary>What fix 4 did to the header: the new bytes (the same array when nothing changed), HEDR's record count and
/// next object ID before and after (null when the header has no 12-byte HEDR), and the ONAM entries removed (as
/// FormKey text).</summary>
public sealed class HeaderFix
{
    public required byte[] Output { get; set; }
    public uint? CountBefore { get; set; }
    public uint? CountAfter { get; set; }
    public uint? NextBefore { get; set; }
    public uint? NextAfter { get; set; }
    public List<string> OnamRemoved { get; } = [];
    public bool Changed { get; set; }
}

/// <summary>A record a fix left as it was, with why (FormKey as text).</summary>
public sealed record CleanSkip(string Sig, string FormKey, string Reason);

/// <summary>One ref fix 2 undeleted: its type, FormKey (as text), EditorID (the master version's), the master its body
/// was rebuilt from, its stored FormID in the plugin, and whether it is persistent (its Z is then kept).</summary>
public sealed record CleanUndelete(string Sig, string FormKey, string? EditorId, string Source, uint StoredId, bool Persistent);

/// <summary>What fix 2 did: the new bytes, the refs undeleted and disabled, the deleted refs and navmeshes left as they
/// were (with why), the ONAM entries added (as FormKey text) and the refs whose deleted copy named another base than
/// the master version (the master's is used, as xEdit does).</summary>
public sealed class UdrFix
{
    public required byte[] Output { get; set; }
    public List<CleanUndelete> Undeleted { get; } = [];
    public List<CleanSkip> Skipped { get; } = [];
    public List<string> OnamAdded { get; } = [];
    public List<string> BaseDiffers { get; } = [];
}

/// <summary>What fix 3 did: the new bytes, the masters dropped (in the order they were dropped) and the masters kept
/// with why (only those the use check looked at, or kept as a master of a used master).</summary>
public sealed class MasterFix
{
    public required byte[] Output { get; set; }
    public List<string> Dropped { get; } = [];
    public List<(string Master, string Why)> Kept { get; } = [];
    /// <summary>A stored FormID of the input as the output stores it, through every drop in turn (null when nothing was
    /// dropped). The proofs use it to match the input's gap and check messages to the output's.</summary>
    public Func<uint, uint>? Remap { get; set; }
}

public static class Clean
{
    /// <summary>The most ITM passes in one run (plan: cap 5).</summary>
    public const int Cap = 5;

    /// <summary>Fix 1: removes every override identical to its master version, pass after pass. selfName is the plugin's
    /// file name; masters holds the plugin's masters, open (their style and link cache are used).</summary>
    public static ItmPasses RemoveItms(byte[] input, string selfName, MasterSet masters, int cap = Cap)
    {
        var self = ModKey.FromFileName(selfName);
        var cur = input;
        var result = new ItmPasses { Output = input };
        var StyleOf = Styles(masters);
        for (int pass = 1; ; pass++)
        {
            var (style, masterNames, hsize, records) = PluginEdit.Layout(cur);
            var ids = new IdMap(selfName, style, masterNames.Select(m => (m, StyleOf(m))));
            // every raw record by the FormKey Mutagen gives it: (file, local ID masked to that file's style)
            var byKey = new Dictionary<(string, uint), List<RawRecord>>();
            foreach (var r in records)
            {
                var d = ids.Decode(r.FormId);
                if (d.File == null) continue;   // a master index past the list: Mutagen reads it as the plugin's own
                var fileStyle = d.File == selfName ? style : StyleOf(d.File);
                var k = (d.File.ToLowerInvariant(), IdMap.Mask(d.Local, fileStyle));
                if (!byKey.TryGetValue(k, out var l)) byKey[k] = l = [];
                l.Add(r);
            }

            List<(string FormKey, string? EditorId, (string, uint) Key)> itms;
            using (var ms = new MemoryStream(cur, writable: false))
            using (var mod = StarfieldMod.CreateFromBinaryOverlay(ms, StarfieldRelease.Starfield, self, masters.ReadParams()))
            {
                var seen = new HashSet<FormKey>();
                var overrides = mod.EnumerateMajorRecords().Where(r => r.FormKey.ModKey != self && seen.Add(r.FormKey)).Cast<IMajorRecordGetter>().ToList();
                var (found, notCompared) = Overrides.FindItms(mod, overrides, masters.LinkCache);
                result.NotCompared = notCompared;
                itms = found.Select(r => (r.FormKey.ToString(), r.EditorID, (r.FormKey.ModKey.FileName.String.ToLowerInvariant(), r.FormKey.ID))).ToList();
            }
            var drop = new Dictionary<long, RawRecord>();
            foreach (var (fk, eid, key) in itms)
            {
                if (byKey.TryGetValue(key, out var hits) && hits.Count == 1) drop[hits[0].Offset] = hits[0];
                else if (!result.Unplaced.Contains(fk))
                {
                    result.Unplaced.Add(fk);
                    Log.Write($"clean: itm: {fk} is identical to its master version but is stored {(hits == null ? "nowhere the raw walk can find" : $"{hits.Count} times")}; left in");
                }
            }
            if (drop.Count == 0) break;
            if (pass > cap)
            {
                result.MoreRemain = true;
                Log.Write($"clean: itm: {drop.Count} more ITM(s) after {cap} passes; left for another run");
                break;
            }
            var eids = itms.Where(i => byKey.TryGetValue(i.Key, out var h) && h.Count == 1).ToDictionary(i => byKey[i.Key][0].Offset, i => (i.FormKey, i.EditorId));
            foreach (var r in drop.Values.OrderBy(r => r.Offset))
                result.Removed.Add(new(r.Sig, eids[r.Offset].FormKey, eids[r.Offset].EditorId) { Deleted = (r.Flags & Flags.Deleted) != 0 });
            cur = PluginEdit.Rewrite(cur, cur[..(24 + (int)hsize)], (rec, _) => drop.ContainsKey(rec.Offset) ? PluginEdit.RecordChange.Dropped(rec.FormId) : null);
            result.Passes = pass;
            Log.Write($"clean: itm pass {pass}: removed {drop.Count} ({string.Join(", ", drop.Values.GroupBy(r => r.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"))})");
        }
        result.Output = cur;
        return result;
    }

    /// <summary>Fix 3: drops every master the plugin no longer uses, one at a time, through `edit --drop-master`'s
    /// checks and renumbering (PluginEdit.Apply with EditPlan.DropMaster). A master is used when a record of the plugin
    /// is one of its records (an override; found raw, without reading the master), or when the drop-master use check
    /// refuses to drop it. As xEdit does for Starfield (EnforceAllMasters), every master of a used master (and theirs)
    /// is kept too. The use check runs on the input as it is; the drops then run on the new bytes in turn, each checked
    /// again. selfName is the plugin's file name; masters must be able to locate every master.</summary>
    public static MasterFix DropUnusedMasters(byte[] input, string selfName, MasterSet masters)
    {
        var result = new MasterFix { Output = input };
        var StyleOf = Styles(masters);
        var (style, names, _, records) = PluginEdit.Layout(input);
        if (names.Count == 0) return result;
        var ids = new IdMap(selfName, style, names.Select(m => (m, StyleOf(m))));
        var overridden = records.Select(r => ids.Decode(r.FormId).File).Where(f => f != null && f != selfName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(names.Where(overridden.Contains), StringComparer.OrdinalIgnoreCase);

        // every master of a master, by name (from the masters' headers)
        var mastersOf = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        List<string> MastersOf(string name)
        {
            if (!mastersOf.TryGetValue(name, out var l))
                mastersOf[name] = l = masters.Locate(name) is { } p && RawHeader.Read(p) is { } h ? h.Masters : [];
            return l;
        }
        HashSet<string> Required(IEnumerable<string> usedOnes)
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var todo = new Stack<string>(usedOnes);
            while (todo.Count > 0)
                foreach (var m in MastersOf(todo.Pop()))
                    if (keep.Add(m)) todo.Push(m);
            return keep;
        }

        // the use check for every master that isn't plainly used or plainly required, each on the input as it is
        Style? MasterStyle(string m) => masters.Locate(m) is { } p && RawHeader.Read(p) is { } h ? h.Style : null;
        var unused = new List<string>();
        var dir = Path.Combine(Path.GetTempPath(), "sf-mod-check-clean-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant());
        try
        {
            string WriteIn(byte[] bytes)
            {
                Directory.CreateDirectory(dir);
                var p = Path.Combine(dir, selfName);
                File.WriteAllBytes(p, bytes);
                return p;
            }
            var inputPath = WriteIn(input);
            var early = Required(used);
            foreach (var m in names)
            {
                if (used.Contains(m) || early.Contains(m)) continue;
                try
                {
                    PluginEdit.Apply(input, selfName, MasterStyle, new EditPlan { DropMaster = m }, inputPath, masters.Locate);
                    unused.Add(m);
                }
                catch (EditRefusedException e)
                {
                    used.Add(m);
                    result.Kept.Add((m, e.Reason));
                    Log.Write($"clean: masters: {m} is kept: {e.Reason}");
                }
            }
            var required = Required(used);
            foreach (var m in names.Where(n => !used.Contains(n) && required.Contains(n)))
            {
                result.Kept.Add((m, "it is a master of a master the plugin uses"));
                Log.Write($"clean: masters: {m} is kept: it is a master of a master the plugin uses");
            }

            // the drops, one at a time on the new bytes (each runs the use check again)
            var cur = input;
            foreach (var m in unused.Where(m => !required.Contains(m)))
            {
                try
                {
                    var r = PluginEdit.Apply(cur, selfName, MasterStyle, new EditPlan { DropMaster = m }, WriteIn(cur), masters.Locate);
                    cur = r.Output;
                    result.Dropped.Add(m);
                    if (r.Remap is { } step)
                    {
                        var before = result.Remap;
                        result.Remap = before == null ? step : v => step(before(v));
                    }
                    Log.Write($"clean: masters: dropped {m} ({r.Changes[0].What})");
                }
                catch (EditRefusedException e)
                {
                    result.Kept.Add((m, e.Reason));
                    Log.Write($"clean: masters: {m} is kept: the second use check refused it after an earlier drop: {e.Reason}");
                }
            }
            result.Output = cur;
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"clean: can't delete {dir}: {e.Message}"); }
        }
        if (result.Dropped.Count == 0) Log.Write($"clean: masters: none of {names.Count} dropped");
        return result;
    }

    /// <summary>Fix 4, the header (NOTES "(f)" Fix order, "(b)" Our rule): HEDR's record count becomes the records plus
    /// groups after the header; HEDR's next object ID is raised to the highest own local ID + 1 when it is at or below
    /// it (the top byte kept; the Creation Kit's 0 and 000800 placeholders left alone, as check leaves them); ONAM loses
    /// the entries whose record was in the original plugin and is no longer in this one (an ONAM left empty goes). Other
    /// header fields are kept as they are. original is the plugin before any fix; current is after the others. INCC isn't
    /// changed (Choices made overnight).</summary>
    public static HeaderFix FixHeader(byte[] original, byte[] current, string selfName, MasterSet masters)
    {
        var StyleOf = Styles(masters);
        HashSet<(string, uint)> Keys(byte[] b, out IdMap ids, out List<RawRecord> recs)
        {
            var (style, names, _, records) = PluginEdit.Layout(b);
            var map = new IdMap(selfName, style, names.Select(m => (m, StyleOf(m))));
            ids = map;
            recs = records;
            return records.Select(r => Key(map, r.FormId)).OfType<(string, uint)>().ToHashSet();
        }
        (string, uint)? Key(IdMap map, uint fid)
        {
            var d = map.Decode(fid);
            if (d.File == null) return null;
            return (d.File.ToLowerInvariant(), IdMap.Mask(d.Local, d.File == selfName ? map.SelfStyle : StyleOf(d.File)));
        }
        var before = Keys(original, out _, out _);
        var now = Keys(current, out var ids, out var recs);
        var gone = before.Where(k => !now.Contains(k)).ToHashSet();

        var hsize = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(current.AsSpan(4));
        var fields = Subrecords.Parse(current.AsSpan(24, hsize), out var why);
        if (why != null) throw new EditRefusedException($"The plugin's header fields don't add up ({why}).", "Run `sf-mod-check check` on it; the header is damaged.");
        var result = new HeaderFix { Output = current };
        bool changed = false;

        // HEDR: count and next ID
        int hedr = fields.FindIndex(f => f.Type == "HEDR");
        if (hedr >= 0 && fields[hedr].Data.Length >= 12)
        {
            var d = (byte[])fields[hedr].Data.Clone();
            uint count = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(4)), next = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(8));
            result.CountBefore = count;
            result.NextBefore = next;
            var newCount = (uint)CountItems(current, 24 + hsize);
            // the highest own local ID, decoded as check decodes it (an index past the master list reads as the plugin)
            uint maxOwn = 0;
            bool anyOwn = false;
            foreach (var r in recs)
            {
                var a = ids.DecodeAsRead(r.FormId);
                if (a.File != selfName) continue;
                anyOwn = true;
                maxOwn = Math.Max(maxOwn, a.Local);
            }
            var low = next & 0xFFFFFF;
            var newNext = anyOwn && low is not (0 or 0x800) && low <= maxOwn ? (next & 0xFF000000) | ((maxOwn + 1) & 0xFFFFFF) : next;
            result.CountAfter = newCount;
            result.NextAfter = newNext;
            if (newCount != count || newNext != next)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), newCount);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(8), newNext);
                fields[hedr] = ("HEDR", d);
                changed = true;
                Log.Write($"clean: header: HEDR record count {count} -> {newCount}, next object ID {next:X8} -> {newNext:X8}");
            }
        }

        // ONAM: entries whose record left the plugin
        for (int i = 0; i < fields.Count; i++)
        {
            if (fields[i].Type != "ONAM") continue;
            var d = fields[i].Data;
            var kept = new MemoryStream(d.Length);
            for (int j = 0; j + 4 <= d.Length; j += 4)
            {
                var v = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(j));
                if (Key(ids, v) is { } k && gone.Contains(k))
                {
                    result.OnamRemoved.Add($"{k.Item2:X6}:{ids.Decode(v).File}");
                    continue;
                }
                kept.Write(d, j, 4);
            }
            if (d.Length % 4 != 0) kept.Write(d, d.Length - d.Length % 4, d.Length % 4);   // a stray tail stays as found
            if (kept.Length == d.Length) continue;
            changed = true;
            if (kept.Length == 0) { fields.RemoveAt(i); i--; }
            else fields[i] = ("ONAM", kept.ToArray());
        }
        if (result.OnamRemoved.Count > 0)
            Log.Write($"clean: header: {result.OnamRemoved.Count} ONAM entr{(result.OnamRemoved.Count == 1 ? "y" : "ies")} removed (their records left the plugin), e.g. {string.Join(", ", result.OnamRemoved.Take(3))}");

        if (!changed) return result;
        var body = PluginEdit.PackFields(fields);
        var head = new byte[24 + body.Length];
        current.AsSpan(0, 24).CopyTo(head);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)body.Length);
        body.CopyTo(head, 24);
        var output = new byte[head.Length + current.Length - 24 - hsize];
        head.CopyTo(output, 0);
        current.AsSpan(24 + hsize).CopyTo(output.AsSpan(head.Length));
        result.Output = output;
        result.Changed = true;
        return result;
    }

    /// <summary>Starfield's placed-reference record types (NOTES "(a)"): xEdit's Quick Auto Clean undeletes all ten.</summary>
    public static readonly HashSet<string> RefSigs = new(StringComparer.Ordinal) { "REFR", "ACHR", "PGRE", "PMIS", "PARW", "PBAR", "PBEA", "PCON", "PFLA", "PHZD" };
    public const uint PersistentFlag = 0x400, DisabledFlag = 0x800;
    /// <summary>The Z xEdit gives an undeleted temporary ref (wbInterface.pas: UDRSetZValue).</summary>
    public const float HiddenZ = -30000f;
    /// <summary>The player's FormID in Starfield.esm, XESP's parent after fix 2 (xEdit writes 00000014).</summary>
    public const uint PlayerLocal = 0x14;
    const string GameMaster = "Starfield.esm";

    // The fields that come after XESP in each layout (xEdit wbDefinitionsSF1.pas: REFR about line 9065, ACHR 8558, the
    // eight projectile types' ReferenceRecord 7141): a new XESP goes before the first of them.
    static readonly HashSet<string> AfterXespRefr = new(StringComparer.Ordinal) { "XTV2", "XNDP", "XATP", "XSCL", "ONAM", "XLTW", "DATA", "MNAM" };
    static readonly HashSet<string> AfterXespAchr = new(StringComparer.Ordinal) { "XATP", "XSCL", "DATA", "MNAM" };
    static readonly HashSet<string> AfterXespProj = new(StringComparer.Ordinal) { "XATP", "XLRL", "XSCL", "DATA", "XLTW", "MNAM" };

    /// <summary>Fix 2 (NOTES "(a)" to "(c)"): every deleted placed ref of the ten types is rebuilt from the last master
    /// (in the header's order) holding a version of it that isn't deleted, its body taken whole, then: Deleted cleared and
    /// Initially Disabled set (the other header flags stay the input's, Compressed and Persistent among them); XESP set to
    /// the player with "opposite of parent" (added when the master version has none); XTEL removed; a temporary ref's
    /// position Z set to -30000. A temporary ref of a full or medium master that ONAM doesn't list is added to it (in
    /// FormID order when the list is sorted, else at the end); light-master refs are never added (the Creation Kit leaves
    /// them out). Left deleted and reported: navmeshes, the plugin's own records, refs no master holds undeleted, a master
    /// version of another type or without a base (NAME), and a master version whose FormIDs would need renumbering for the
    /// plugin's master list (only a master whose IDs the plugin writes the same way is copied; Starfield.esm always is).
    /// Run before the ITM passes, so the undeleted refs aren't ITM candidates. The HEDR count doesn't change.</summary>
    public static UdrFix UndeleteRefs(byte[] input, string selfName, MasterSet masters)
    {
        var StyleOf = Styles(masters);
        var (style, names, hsize, records) = PluginEdit.Layout(input);
        var ids = new IdMap(selfName, style, names.Select(m => (m, StyleOf(m))));
        var result = new UdrFix { Output = input };
        void Skip(string sig, string fk, string why)
        {
            result.Skipped.Add(new(sig, fk, why));
            Log.Write($"clean: undelete: {sig} {fk} left deleted: {why}");
        }

        // the deleted refs to rebuild, by (master file, masked local ID)
        var todo = new Dictionary<(string File, uint Local), (RawRecord Rec, string Key)>();
        foreach (var r in records)
        {
            if ((r.Flags & Flags.Deleted) == 0 || r.Sig != "NAVM" && !RefSigs.Contains(r.Sig)) continue;
            var d = ids.DecodeAsRead(r.FormId);
            var own = d.File == selfName;
            var local = IdMap.Mask(d.Local, own ? style : StyleOf(d.File));
            var fk = $"{local:X6}:{d.File}";
            if (r.Sig == "NAVM") Skip(r.Sig, fk, "a navmesh (xEdit leaves deleted navmeshes too)");
            else if (own) Skip(r.Sig, fk, "the plugin's own record: no master holds a version to rebuild it from");
            else if (!todo.TryAdd((d.File.ToLowerInvariant(), local), (r, fk))) Skip(r.Sig, fk, "it is stored twice in the plugin");
        }
        if (todo.Count == 0) return result;

        // the source of each: the masters from the last to the first, the first holding a version that isn't deleted
        var source = new Dictionary<(string, uint), (string Master, string Sig, byte[] Body)>();
        var deletedThere = new HashSet<(string, uint)>();
        // the player as the plugin stores it: Starfield.esm's index (made-up test plugins without it: index 0)
        int gameIndex = ids.List(Style.Full).ToList().FindIndex(m => m.Equals(GameMaster, StringComparison.OrdinalIgnoreCase));
        uint player = gameIndex >= 0 ? ((uint)gameIndex << 24) | PlayerLocal : PlayerLocal;
        var sameIds = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        for (int mi = names.Count - 1; mi >= 0 && source.Count < todo.Count; mi--)
        {
            var m = names[mi];
            var path = masters.Locate(m);
            var head = path == null ? null : RawHeader.Read(path);
            if (head == null) continue;   // the command refuses a missing master before any fix runs
            var mm = m;
            var targets = todo.Keys.Where(k => !source.ContainsKey(k) && (k.File.Equals(mm, StringComparison.OrdinalIgnoreCase) || head.Masters.Any(x => x.Equals(k.File, StringComparison.OrdinalIgnoreCase)))).ToHashSet();
            if (targets.Count == 0) continue;
            var mIds = new IdMap(m, head.Style, head.Masters.Select(x => (x, StyleOf(x))));
            sameIds[m] = SameWriting(mIds, m, head.Style, ids);
            var found = new Dictionary<(string, uint), (string Sig, byte[] Body)>();
            using (var mf = new RawFile(path!))
                new RawWalker(mf, deep: false, (_, _, _) => { })
                {
                    OnRecord = rec =>
                    {
                        if (!RefSigs.Contains(rec.Sig)) return;
                        var d = mIds.Decode(rec.FormId);
                        if (d.File == null) return;
                        var k = (d.File.ToLowerInvariant(), IdMap.Mask(d.Local, d.File == m ? head.Style : StyleOf(d.File)));
                        if (!targets.Contains(k) || found.ContainsKey(k)) return;
                        if ((rec.Flags & Flags.Deleted) != 0) { deletedThere.Add(k); return; }
                        var stored = mf.Span(rec.Offset + 24, (int)rec.Size);
                        var body = (rec.Flags & Flags.Compressed) == 0 ? stored.ToArray() : Subrecords.Decompress(stored, out _);
                        if (body != null) found[k] = (rec.Sig, body);
                    },
                }.Walk();
            foreach (var (k, v) in found) source[k] = (m, v.Sig, v.Body);
        }

        // the header's ONAM, as keys, for the entries to add
        var fields = Subrecords.Parse(input.AsSpan(24, (int)hsize), out var why);
        if (why != null) throw new EditRefusedException($"The plugin's header fields don't add up ({why}).", "Run `sf-mod-check check` on it; the header is damaged.");
        var onamIdx = fields.FindIndex(f => f.Type == "ONAM");
        var onam = onamIdx < 0 ? new List<uint>() : Enumerable.Range(0, fields[onamIdx].Data.Length / 4).Select(i => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(fields[onamIdx].Data.AsSpan(i * 4))).ToList();
        (string, uint)? KeyOfStored(uint v)
        {
            var d = ids.Decode(v);
            return d.File == null ? null : (d.File.ToLowerInvariant(), IdMap.Mask(d.Local, d.File == selfName ? style : StyleOf(d.File)));
        }
        var listed = onam.Select(KeyOfStored).OfType<(string, uint)>().ToHashSet();
        bool master = (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(8)) & Flags.Master) != 0;
        var toAdd = new List<uint>();

        var changes = new Dictionary<long, PluginEdit.RecordChange>();
        foreach (var (k, (rec, fk)) in todo.OrderBy(t => t.Value.Rec.Offset))
        {
            if (!source.TryGetValue(k, out var src))
            {
                Skip(rec.Sig, fk, deletedThere.Contains(k) ? "every master that holds it has it deleted too" : "no master holds a version of it (an injected ref, or one its master doesn't have)");
                continue;
            }
            if (src.Sig != rec.Sig) { Skip(rec.Sig, fk, $"its version in {src.Master} is a {src.Sig}"); continue; }
            if (!sameIds[src.Master])
            {
                Skip(rec.Sig, fk, $"its version in {src.Master} would need its FormIDs renumbered for this plugin's master list, which clean doesn't do yet");
                continue;
            }
            var persistent = (rec.Flags & PersistentFlag) != 0;
            var body = Rebuild(rec.Sig, src.Body, persistent, player, out var editorId, out var bad);
            if (body == null) { Skip(rec.Sig, fk, $"its version in {src.Master} {bad}"); continue; }
            var stub = Subrecords.Parse(PluginEdit.Body(input, rec), out _);
            var stubName = stub.FirstOrDefault(f => f.Type == "NAME").Data;
            var srcName = Subrecords.Parse(src.Body, out _).First(f => f.Type == "NAME").Data;
            if (stubName != null && !stubName.AsSpan().SequenceEqual(srcName))
            {
                result.BaseDiffers.Add(fk);
                Log.Write($"clean: undelete: {rec.Sig} {fk}: its deleted copy names another base than {src.Master}'s version; the master's is used");
            }
            changes[rec.Offset] = new PluginEdit.RecordChange(rec.FormId, null) { Replace = body, Flags = (rec.Flags & ~Flags.Deleted) | DisabledFlag };
            result.Undeleted.Add(new(rec.Sig, fk, editorId, src.Master, rec.FormId, persistent));
            if (master && !persistent && StyleOf(names.First(n => n.Equals(k.File, StringComparison.OrdinalIgnoreCase))) != Style.Light && !listed.Contains(k))
            {
                toAdd.Add(rec.FormId);
                result.OnamAdded.Add(fk);
            }
        }
        if (changes.Count == 0) return result;

        var header = input.AsSpan(0, 24 + (int)hsize).ToArray();
        if (toAdd.Count > 0)
        {
            bool sorted = onam.Zip(onam.Skip(1)).All(p => p.First <= p.Second);
            if (sorted) { onam.AddRange(toAdd); onam.Sort(); }
            else onam.AddRange(toAdd);
            var data = onam.SelectMany(BitConverter.GetBytes).ToArray();
            if (onamIdx >= 0) fields[onamIdx] = ("ONAM", data);
            else
            {
                // the Creation Kit writes ONAM right after the master list
                int at = fields.FindLastIndex(f => f.Type == "MAST");
                if (at >= 0 && at + 1 < fields.Count && fields[at + 1].Type == "DATA") at++;
                fields.Insert(at < 0 ? fields.Count : at + 1, ("ONAM", data));
            }
            var hb = PluginEdit.PackFields(fields);
            header = new byte[24 + hb.Length];
            input.AsSpan(0, 24).CopyTo(header);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)hb.Length);
            hb.CopyTo(header, 24);
            Log.Write($"clean: undelete: {toAdd.Count} ONAM entr{(toAdd.Count == 1 ? "y" : "ies")} added, e.g. {string.Join(", ", result.OnamAdded.Take(3))}");
        }
        result.Output = PluginEdit.Rewrite(input, header, (rec, _) => changes.TryGetValue(rec.Offset, out var c) ? c : null);
        Log.Write($"clean: undelete: {result.Undeleted.Count} ref(s) undeleted and disabled ({string.Join(", ", result.Undeleted.GroupBy(u => u.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"))}), {result.Undeleted.Count(u => u.Persistent)} persistent; {result.Skipped.Count} left deleted");
        return result;
    }

    /// <summary>Whether every FormID the master m can write means the same file in the plugin: each of m's master lists
    /// (and m itself, after its own style's list) is the start of the plugin's list of that style.</summary>
    static bool SameWriting(IdMap source, string m, Style mStyle, IdMap plugin)
    {
        foreach (var s in new[] { Style.Full, Style.Medium, Style.Light })
        {
            var want = source.List(s).ToList();
            if (s == mStyle) want.Add(m);
            var have = plugin.List(s);
            if (want.Count > have.Count) return false;
            for (int i = 0; i < want.Count; i++)
                if (!want[i].Equals(have[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>A master version's body as fix 2 writes it (xEdit's UndeleteAndDisable): XTEL removed; XESP set to the
    /// player with flags 1 ("opposite of parent"; a Pop In bit is lost, as in xEdit), or added before the first field
    /// that follows it; a temporary ref's position Z set to -30000. Null (with why) when its fields can't be read or it
    /// has no base.</summary>
    internal static byte[]? Rebuild(string sig, byte[] src, bool persistent, uint player, out string? editorId, out string? why)
    {
        editorId = null;
        var fields = Subrecords.Parse(src, out var p);
        if (p != null) { why = $"can't be read ({p})"; return null; }
        if (!fields.Any(f => f.Type == "NAME")) { why = "has no base (NAME)"; return null; }
        if (fields.FirstOrDefault(f => f.Type == "EDID").Data is { } e) editorId = System.Text.Encoding.UTF8.GetString(e).TrimEnd('\0');
        fields.RemoveAll(f => f.Type == "XTEL");
        if (!persistent)
        {
            int di = fields.FindIndex(f => f.Type == "DATA");
            if (di >= 0 && fields[di].Data.Length >= 12)
            {
                var d = (byte[])fields[di].Data.Clone();
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(8), HiddenZ);
                fields[di] = ("DATA", d);
            }
        }
        int xi = fields.FindIndex(f => f.Type == "XESP");
        var x = xi >= 0 && fields[xi].Data.Length >= 5 ? (byte[])fields[xi].Data.Clone() : new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(x.AsSpan(0), player);
        x[4] = 1;
        if (xi >= 0) fields[xi] = ("XESP", x);
        else
        {
            var after = sig == "REFR" ? AfterXespRefr : sig == "ACHR" ? AfterXespAchr : AfterXespProj;
            int at = fields.FindIndex(f => after.Contains(f.Type));
            fields.Insert(at < 0 ? fields.Count : at, ("XESP", x));
        }
        why = null;
        return PluginEdit.PackFields(fields);
    }

    /// <summary>The records plus groups from pos to the end (what HEDR's count holds in every mod plugin surveyed).</summary>
    internal static int CountItems(byte[] b, long pos)
    {
        int n = 0;
        while (pos + 24 <= b.Length)
        {
            n++;
            var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos + 4));
            // a group's size includes its 24-byte header, so step into it; a record's doesn't
            pos += b[(int)pos] == (byte)'G' && b.AsSpan((int)pos, 4).SequenceEqual("GRUP"u8) ? 24 : 24 + size;
        }
        return n;
    }

    /// <summary>A master's style from its header (full when it can't be found; the command refuses a missing master
    /// before any fix runs), read once per name.</summary>
    static Func<string, Style> Styles(MasterSet masters)
    {
        var known = new Dictionary<string, Style>(StringComparer.OrdinalIgnoreCase);
        return name =>
        {
            if (!known.TryGetValue(name, out var s))
                known[name] = s = masters.Locate(name) is { } p && RawHeader.Read(p) is { } h ? h.Style : Style.Full;
            return s;
        };
    }
}
