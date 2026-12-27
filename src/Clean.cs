// `sf-mod-check clean` (0.34.0): the fixes, as byte-to-byte steps on one plugin. Design: NOTES.md "## 0.34.0
// (unreleased): clean (2026-12-14)" > "### Design" (f). This part holds fix 1, the ITM passes:
//   1. read the current bytes with Mutagen; 2. Overrides.FindItms against the masters (a parent with children in the
//   plugin is kept, as check keeps it); 3. drop those records with the raw writer (groups they empty go too);
//   4. repeat on the new bytes until a pass removes nothing, at most Cap passes. xEdit's Quick Auto Clean does the
//   cascade in one post-order walk; one pass per level gives the same result (a ref, then its emptied cell's groups,
//   then the cell itself when it is identical). A pass that would still remove something after the cap is reported as
//   "more remain". The header is left as it is here: fix 4 rewrites HEDR and ONAM afterwards.
// Fix 3 (DropUnusedMasters, on top of Quick Auto Clean, which keeps them: xEdit's Clean Masters command drops them)
// drops the masters left unused through edit's --drop-master; fix 4 (FixHeader) sets HEDR's
// count and next ID and removes the ONAM and TNAM entries of records that left the plugin. Fix 2 (UndeleteRefs) undeletes and
// disables deleted refs; the opt-in fixes 5 and 6 (RestoreDeleted) and 7 (RemoveNoise, near-ITMs) run before the ITM passes.
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One record a fix removed: its type, its FormKey (as text, 000800:Plugin.esm) and its EditorID; Deleted when
/// the plugin had it deleted (an ITM of a record its master deletes too).</summary>
public sealed record CleanRemoval(string Sig, string FormKey, string? EditorId)
{
    public bool Deleted { get; init; }
    /// <summary>A deleted ref fix 2 rebuilt from a master version that was already undeleted and disabled (a master
    /// cleaned before), so the rebuilt ref equalled it and the ITM passes removed it (Clean.SettleUndeleted): the deleted
    /// stub goes and the master's disabled copy stands. Proved as a deleted record removed (CleanProof.ReproveRestored).</summary>
    public bool MasterDisables { get; init; }
}

/// <summary>A Mutagen read of a version of a plugin held in memory (B11, code-review round 1). Mutagen's stream read
/// doesn't use the string tables (StringsFolderOverride is ignored), so a localized plugin's text read empty there,
/// and clean's ITM pass missed localized ITMs that check, reading the file, finds. When stringsFrom (the plugin's
/// path) is given and the bytes are localized, they are written to a new temporary folder and read from that file with
/// stringsFrom's string tables; the folder is deleted on Dispose. Anything else is read from memory as before.
/// Clean.OpenView also wraps a plain read of a plugin file in one, so the proofs dispose every read the same way.</summary>
public sealed class BytesView : IDisposable
{
    public IStarfieldModDisposableGetter Mod { get; }
    readonly string? tempDir;
    [ThreadStatic] static int copies;

    /// <summary>The temporary copies this thread has written (C1, code review round 3: a test reads it to show that
    /// finding the unreadable records writes none).</summary>
    internal static int CopiesOnThisThread => copies;

    /// <summary>A read already open (a plugin file), disposed with the view.</summary>
    internal BytesView(IStarfieldModDisposableGetter mod) => Mod = mod;

    /// <param name="owners">reads the owners of containers' entries too; diff --raw doesn't, and lists such a record as not mapped</param>
    public BytesView(byte[] bytes, string selfName, BinaryReadParameters param, string? stringsFrom, bool owners = true)
    {
        var key = ModKey.FromFileName(selfName);
        bool localized = bytes.Length >= 12 && (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)) & Flags.Localized) != 0;
        if (stringsFrom == null || !localized)
        {
            Mod = StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(bytes, writable: false), StarfieldRelease.Starfield, key, param);
            if (owners) WithOwners(Mod, bytes, key);
            return;
        }
        tempDir = Path.Combine(Path.GetTempPath(), "sf-mod-check-view-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var file = Path.Combine(tempDir, Path.GetFileName(key.FileName.String));
            File.WriteAllBytes(file, bytes);
            copies++;
            Mod = StarfieldMod.CreateFromBinaryOverlay(new ModPath(key, file), StarfieldRelease.Starfield, Clean.StreamParams(stringsFrom, param));
        }
        catch { Delete(); throw; }
    }

    /// <summary>Mutagen makes its index of the plugin's records only for a file, and can't read the owner of a container's entry without it (0.38.1).</summary>
    /// <param name="mod">a read of these bytes from memory</param>
    internal static IStarfieldModDisposableGetter WithOwners(IStarfieldModDisposableGetter mod, byte[] bytes, ModKey key)
    {
        if (HiddenCompare.MetaOf(mod.ModHeader) is { RecordInfoCache: null } meta)
            meta.RecordInfoCache = new(() => new Mutagen.Bethesda.Plugins.Binary.Streams.MutagenBinaryReadStream(new MemoryStream(bytes, writable: false), meta), key);
        return mod;
    }

    public void Dispose()
    {
        Mod.Dispose();
        Delete();
    }

    void Delete()
    {
        if (tempDir == null) return;
        try { Directory.Delete(tempDir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"clean: the temporary copy {tempDir} could not be removed ({e.GetType().Name}: {SafeText.OneLine(e.Message)})"); }
    }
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
    /// <summary>Records Mutagen can't read (Clean.FindUnreadable): left exactly as they are, never an ITM.</summary>
    public List<UnreadableRecord> Unreadable { get; } = [];
    /// <summary>Records of Output that Mutagen lists but can't read in full (0.36.0, Clean.PartlyReadIn). Each one
    /// stays in the plugin: a comparison that meets the field stops, and such a record is never taken for an ITM.</summary>
    public List<PartlyRead> Partly { get; set; } = [];
    /// <summary>The same records by type and stored FormID: what every Mutagen read of this plugin's bytes hides
    /// (Clean.MutagenView).</summary>
    public HashSet<(string Sig, uint FormId)> Masked { get; } = [];
}

/// <summary>A record Mutagen can't read (B5 follow-up part 2, 2026-12-15): its type, stored FormID, FormKey (as text),
/// EditorID and what Mutagen said (the field and the message).</summary>
public sealed record UnreadableRecord(string Sig, uint StoredId, string FormKey, string? EditorId, string Why);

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
    /// <summary>How many entries left the header's lists of scenes and topics (TNAM).</summary>
    public int TnamRemoved { get; set; }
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
    /// <summary>Undeleted temporary refs moved from another grid cell into the cell their master version sits in.</summary>
    public List<string> CellMoved { get; } = [];
    /// <summary>Undeleted temporary refs left in another grid cell than their master version's: the plugin doesn't hold
    /// that cell, and clean adds none.</summary>
    public List<string> CellKept { get; } = [];
    /// <summary>Undeleted refs whose master version's FormIDs were renumbered for the plugin's master list (0.35.0).</summary>
    public List<string> Renumbered { get; } = [];
}

/// <summary>One deleted record fix 5 or 6 restores (or would restore, when its option isn't given): its type, FormKey
/// (as text), EditorID (the master version's), the master whose version comes back, and for a navmesh the warning
/// that the plugin adds its own navmesh in that cell. UsedBy is filled by the command after the fix: the records of
/// the plugin and its masters that point at it (Users counts them all; UsedBy holds the first few).</summary>
public sealed record CleanRestore(string Sig, string FormKey, string? EditorId, string Source)
{
    public bool Navmesh => Sig == "NAVM";
    public string? Warning { get; init; }
    public int Users { get; set; }
    public List<string> UsedBy { get; } = [];
}

/// <summary>What fixes 5 (--restore-deleted) and 6 (--restore-navmesh) did: the new bytes (the input's when neither
/// option is given or nothing could be restored), the records restored, the records each option would restore when it
/// isn't given (for the report's recommendations), and the deleted records an option asked for but couldn't restore,
/// with why.</summary>
public sealed class RestoreFix
{
    public required byte[] Output { get; set; }
    public List<CleanRestore> Restored { get; } = [];
    public List<CleanRestore> Available { get; } = [];
    public List<CleanSkip> Skipped { get; } = [];
}

/// <summary>One near-ITM fix 7 removes (or would remove, without --remove-noise): its type, FormKey (as text), EditorID
/// (the master version's), the master whose version wins again, and its largest difference from that version (Field
/// names it: "position X" to "rotation Z"; Largest is the absolute difference, in units or radians).</summary>
public sealed record CleanNoise(string Sig, string FormKey, string? EditorId, string Source, string Field, double Largest);

/// <summary>What fix 7 (--remove-noise) did: the new bytes (the input's when the option isn't given or nothing
/// qualifies), the near-ITMs removed, and the near-ITMs found when the option isn't given (for the report).</summary>
public sealed class NoiseFix
{
    public required byte[] Output { get; set; }
    public List<CleanNoise> Removed { get; } = [];
    public List<CleanNoise> Available { get; } = [];
    /// <summary>Report 9 (accidental edits, B5): placed-ref overrides whose only change from the master is position or
    /// rotation, by the threshold or more (a drag in the Creation Kit's render window is the usual accidental edit).
    /// Listed for the author to look at, never changed.</summary>
    public List<CleanNoise> Moved { get; } = [];
}

/// <summary>What fix 3 did: the new bytes, the masters dropped (in the order they were dropped) and the masters kept
/// with why (only those the use check looked at, or kept as a master of a used master).</summary>
public sealed class MasterFix
{
    public required byte[] Output { get; set; }
    public List<string> Dropped { get; } = [];
    public List<(string Master, string Why)> Kept { get; } = [];
    /// <summary>The kept ones that nothing in the plugin names, but whose changes it undoes (0.37.1, Clean.Undone).</summary>
    public List<(string Master, string Why)> Undone { get; } = [];
    /// <summary>A stored FormID of the input as the output stores it, through every drop in turn (null when nothing was
    /// dropped). The proofs use it to match the input's gap and check messages to the output's.</summary>
    public Func<uint, uint>? Remap { get; set; }
    /// <summary>The records with a new number in a link that Mutagen doesn't list, for the diff proof.</summary>
    public HashSet<RecKey> HiddenLinks { get; } = [];
}

public static class Clean
{
    /// <summary>The most ITM passes in one run (plan: cap 5).</summary>
    public const int Cap = 5;

    /// <summary>Fix 1: removes every override identical to its master version, pass after pass. selfName is the plugin's
    /// file name; masters holds the plugin's masters, open (their style and link cache are used). stringsFrom is the
    /// plugin's path, whose string tables a localized plugin's text is read from (B11: without them a localized ITM
    /// was missed here but found by the check proof, so nothing was kept).</summary>
    public static ItmPasses RemoveItms(byte[] input, string selfName, MasterSet masters, int cap = Cap, string? stringsFrom = null)
    {
        var self = ModKey.FromFileName(selfName);
        var cur = input;
        var result = new ItmPasses { Output = input };
        var StyleOf = Styles(masters);
        var read = masters.ReadParams();
        for (int pass = 1; ; pass++)
        {
            var (style, masterNames, hsize, records) = PluginEdit.Layout(cur);
            var byKey = RawByKey(selfName, style, masterNames, records, StyleOf);

            List<(string FormKey, string? EditorId, (string, uint) Key)> itms;
            // a record Mutagen can't read stops its whole read: the first time that happens, each such record is found
            // and hidden from Mutagen (FindUnreadable), and the pass reads again; those records are left as they are
            for (bool retried = false; ; retried = true)
            {
                try
                {
                    using var view = new BytesView(MutagenView(cur, result.Masked), selfName, read, stringsFrom);
                    var mod = view.Mod;
                    var hidden = result.Unreadable.Select(u => u.FormKey).ToHashSet(StringComparer.Ordinal);
                    var seen = new HashSet<FormKey>();
                    var overrides = mod.EnumerateMajorRecords().Where(r => r.FormKey.ModKey != self && seen.Add(r.FormKey) && !hidden.Contains(r.FormKey.ToString())).Cast<IMajorRecordGetter>().ToList();
                    var (found, notCompared) = Itms(cur, mod, overrides, masters, masters);
                    result.NotCompared = notCompared;
                    itms = found.Select(r => (r.FormKey.ToString(), r.EditorID, (r.FormKey.ModKey.FileName.String.ToLowerInvariant(), r.FormKey.ID))).ToList();
                    break;
                }
                catch (Exception e) when (!retried && Fatal.Recoverable(e) && e is not EditRefusedException)
                {
                    Log.Write($"clean: itm pass {pass}: Mutagen can't read every record ({e.GetType().Name}: {SafeText.OneLine(e.Message)}); finding the ones it can't read");
                    FindUnreadable(cur, selfName, read, fk => byKey.TryGetValue((fk.ModKey.FileName.String.ToLowerInvariant(), fk.ID), out var l) ? l : null, result);
                }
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

    /// <summary>Overrides.FindItms for a plugin in memory (bytes, and mod read from them), against the masters open in against: all of the plugin's, or fewer (Undone).</summary>
    static (List<IMajorRecordGetter> Itms, int NotCompared) Itms(byte[] bytes, IStarfieldModGetter mod, List<IMajorRecordGetter> overrides, MasterSet all, MasterSet against)
    {
        var (self, name) = (mod.ModKey, mod.ModKey.FileName.String);
        var (style, masterNames, _, _) = PluginEdit.Layout(bytes);
        return Overrides.FindItms(mod, overrides, against.LinkCache, () => ItmFields.Sources(against, (pathOf, _) =>
            new(name, () => new RawFile(bytes, name), style, masterNames, SeparatedMasterPackage.Factory(GameRelease.Starfield, self,
                style switch { Style.Light => MasterStyle.Small, Style.Medium => MasterStyle.Medium, _ => MasterStyle.Full },
                new MasterReferenceCollection(self, mod.MasterReferences), all.ReadParams().MasterFlagsLookup!), pathOf)));
    }

    /// <summary>Every raw record of a plugin by the FormKey Mutagen gives it: (file, local ID masked to that file's style).</summary>
    internal static Dictionary<(string, uint), List<RawRecord>> RawByKey(string selfName, Style style, List<string> masterNames, List<RawRecord> records, Func<string, Style> StyleOf)
    {
        var ids = new IdMap(selfName, style, masterNames.Select(m => (m, StyleOf(m))));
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
        return byKey;
    }

    /// <summary>The records Mutagen can't read in bytes (FindUnreadable), by type and stored FormID: the set the proofs
    /// hide in their reads of the plugin's input. B11 (code review round 1, finding 5): the ITM passes find theirs on
    /// the bytes fixes 2, 5, 6 and 7 already changed, so a record unreadable only in the input (a deleted ref's stub that
    /// fix 2 rebuilds) stopped the proofs' input reads. Refuses (EditRefusedException) as FindUnreadable does.</summary>
    public static HashSet<(string Sig, uint FormId)> UnreadableIn(byte[] bytes, string selfName, MasterSet masters)
    {
        var (style, masterNames, _, records) = PluginEdit.Layout(bytes);
        var byKey = RawByKey(selfName, style, masterNames, records, Styles(masters));
        var found = new ItmPasses { Output = bytes };
        FindUnreadable(bytes, selfName, masters.ReadParams(), fk => byKey.TryGetValue((fk.ModKey.FileName.String.ToLowerInvariant(), fk.ID), out var l) ? l : null, found);
        return found.Masked;
    }

    /// <summary>The records of bytes Mutagen lists but can't read in full (FullRead), read from memory with masked
    /// hidden. Empty when the listing itself stops (the ITM passes and the proofs report that).</summary>
    public static List<PartlyRead> PartlyReadIn(byte[] bytes, string selfName, MasterSet masters, IReadOnlySet<(string Sig, uint FormId)> masked)
    {
        try
        {
            using var view = new BytesView(MutagenView(bytes, masked), selfName, masters.ReadParams(), stringsFrom: null);
            return FullRead.Of(view.Mod.EnumerateMajorRecords(), selfName);
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"full read: {selfName}: stopped ({e.GetType().Name}: {SafeText.OneLine(e.Message)})");
            return [];
        }
    }

    /// <summary>The most records FindUnreadable hides in one plugin before it refuses it (each one costs a read of the
    /// plugin, up to that record; a real plugin had 373, found in about 5 s).</summary>
    public const int MaxUnreadable = 2000;

    /// <summary>The bytes Mutagen reads for a plugin: the same bytes, except that each record in masked (by type and
    /// stored FormID) keeps only its EDID field (stored uncompressed). Its header, FormID and child groups stay, so the
    /// records around it, and its children, read as before. bytes itself when masked is empty. Only ever read, never
    /// written: every fix and proof works on the real bytes.</summary>
    public static byte[] MutagenView(byte[] bytes, IReadOnlySet<(string Sig, uint FormId)> masked)
    {
        if (masked.Count == 0) return bytes;
        var hsize = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
        return PluginEdit.Rewrite(bytes, bytes[..(24 + hsize)], (rec, stored) => masked.Contains((rec.Sig, rec.FormId))
            ? new PluginEdit.RecordChange(rec.FormId, b => PluginEdit.PackFields(Subrecords.Parse(b, out _).Where(f => f.Type == "EDID").Take(1))) { Flags = rec.Flags & ~Flags.Compressed }
            : null);
    }

    /// <summary>Opens bytes (the plugin at path, or a version of it) through Mutagen with masked hidden (MutagenView),
    /// with the string tables of path's folder. Plain DataFolder.Open of path when nothing is masked. C1 (code review
    /// round 3): a masked localized plugin is read through BytesView from a temporary copy, because Mutagen's read from
    /// memory left its text empty, so the proofs compared an empty name with the master's and failed.</summary>
    public static BytesView OpenView(string path, IReadOnlySet<(string Sig, uint FormId)>? masked, BinaryReadParameters param)
    {
        if (masked is not { Count: > 0 }) return new BytesView(ReadRepair.OpenPastUnknown(path, param));
        return new BytesView(MutagenView(File.ReadAllBytes(path), masked), Path.GetFileName(path), StreamParams(path, param), stringsFrom: path);
    }

    /// <summary>Read settings for a version of the plugin at path read from memory: the string tables (and archives)
    /// of path's folder, or of the Data folder for a mirror copy. A stream read has no folder of its own, so without
    /// them a localized plugin's text reads empty.</summary>
    public static BinaryReadParameters StreamParams(string path, BinaryReadParameters param)
    {
        var read = DataFolder.ReadParams(path, param);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return read with { StringsParam = read.StringsParam ?? new Mutagen.Bethesda.Strings.StringsReadParameters { StringsFolderOverride = Path.Combine(dir, "Strings"), BsaFolderOverride = dir } };
    }

    /// <summary>Finds every record of bytes that Mutagen can't read: reads all records (with the ones found so far
    /// hidden, MutagenView); when the read stops, the record Mutagen names is found raw (rawOf: the records stored
    /// under a FormKey) and hidden, and the read starts again. Each one goes to result.Unreadable and result.Masked.
    /// Refuses the plugin (EditRefusedException) when Mutagen doesn't name the record, the name doesn't match exactly
    /// one raw record, hiding it doesn't help, or more than MaxUnreadable are found: then it can't be cleaned safely.
    /// The reads are from memory, without the string tables, even for a localized plugin: listing the records never
    /// reads text (C1, code review round 3: a temporary copy per try cost a whole-plugin write per unreadable record).
    /// With findCells (0.36.1, read repair only), a cell inside a worldspace is found although Mutagen doesn't name it
    /// (CellThatStops); clean still refuses such a plugin.</summary>
    public static void FindUnreadable(byte[] bytes, string selfName, BinaryReadParameters read, Func<FormKey, List<RawRecord>?> rawOf, ItmPasses result, string logAs = "clean", bool findCells = false)
    {
        var self = ModKey.FromFileName(selfName);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int before = result.Unreadable.Count;
        while (true)
        {
            try
            {
                using var view = new BytesView(MutagenView(bytes, result.Masked), selfName, read, stringsFrom: null);
                foreach (var _ in view.Mod.EnumerateMajorRecords()) { }
                break;
            }
            catch (Exception e) when (Fatal.Recoverable(e) && e is not EditRefusedException)
            {
                var (fk, eid, field) = Named(e);
                var message = e.Message;
                if (fk is null && findCells && CellThatStops(bytes, selfName, read, rawOf, result.Masked, e) is { } cell) (fk, eid, field, message) = cell;
                var why = $"{(field != null ? field + ": " : "")}{SafeText.OneLine(message)}";
                var at = fk is { } k ? $"{(string.IsNullOrEmpty(eid) ? "" : SafeText.OneLine(eid) + " ")}[{k}]" : "a record";
                const string Fix = "Open the plugin in the Creation Kit or xEdit and save it again, or ask its author; a plugin that can't be read isn't cleaned.";
                var hits = fk is { } key ? rawOf(key) : null;
                if (hits is not { Count: 1 })
                    throw new EditRefusedException($"Mutagen can't read {at} ({e.GetType().Name}: {why}), and {(fk == null ? "it doesn't say which record that is" : hits == null ? "that record isn't found in the file" : $"that FormID is stored {hits.Count} times")}.", Fix);
                if (!result.Masked.Add((hits[0].Sig, hits[0].FormId)))
                    throw new EditRefusedException($"Mutagen can't read {at} ({e.GetType().Name}: {why}), even with that record's fields left out.", Fix);
                if (result.Unreadable.Count >= MaxUnreadable)
                    throw new EditRefusedException($"Mutagen can't read more than {MaxUnreadable} of its records (the first: {SafeText.OneLine(result.Unreadable[0].FormKey)}: {SafeText.OneLine(result.Unreadable[0].Why)}).", Fix);
                result.Unreadable.Add(new(hits[0].Sig, hits[0].FormId, fk!.Value.ToString(), eid, why));
                Log.Write($"{logAs}: unreadable: {hits[0].Sig} {at}: {e.GetType().Name}: {why}; left as it is");
            }
        }
        if (result.Unreadable.Count > before)
            Log.Write($"{logAs}: unreadable: {result.Unreadable.Count - before} record(s) Mutagen can't read, found in {sw.Elapsed.TotalSeconds:F1} s ({string.Join(", ", result.Unreadable.Skip(before).GroupBy(u => u.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"))}); they are left as they are and never removed");
    }

    /// <summary>0.36.1: the cell that stops the read when Mutagen doesn't name the record, as for an exterior cell or a
    /// worldspace's persistent cell: its FormKey, EditorID, field and Mutagen's message. Null when no
    /// single cell is the cause. Hiding more cells never brings the error back, so the smallest number of cells that must
    /// be hidden, from the first in the file, is found by halving: the last of them is the cell.</summary>
    static (FormKey?, string?, string?, string)? CellThatStops(byte[] bytes, string selfName, BinaryReadParameters read, Func<FormKey, List<RawRecord>?> rawOf, IReadOnlySet<(string Sig, uint FormId)> masked, Exception first)
    {
        var cells = PluginEdit.Layout(bytes).Records.Where(r => r.Sig == "CELL" && !masked.Contains((r.Sig, r.FormId))).ToList();
        BytesView View(int hide) => new(MutagenView(bytes, masked.Concat(cells.Take(hide).Select(c => (c.Sig, c.FormId))).ToHashSet()), selfName, read, stringsFrom: null);
        // the error no record is named in, or null when the read ends or stops at a record Mutagen names
        Exception? Unnamed(int hide)
        {
            try
            {
                using var view = View(hide);
                foreach (var _ in view.Mod.EnumerateMajorRecords()) { }
                return null;
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { return Named(e).FormKey is null ? e : null; }
        }
        if (cells.Count == 0 || Unnamed(cells.Count) is not null) return null;   // something else than a cell
        int stops = 0, reads = cells.Count;
        while (reads - stops > 1)
        {
            int mid = (stops + reads) / 2;
            if (Unnamed(mid) is { } e) (stops, first) = (mid, e);
            else reads = mid;
        }
        string? field = null;
        for (var x = first; x is not null; x = x.InnerException)
            if (x is Mutagen.Bethesda.Plugins.Exceptions.SubrecordException se) field = se.Subrecord.ToString();
        using var found = View(reads);
        foreach (var r in found.Mod.EnumerateMajorRecords())
            if (r is ICellGetter && rawOf(r.FormKey) is { Count: 1 } hit && hit[0].Offset == cells[stops].Offset)
                return (r.FormKey, r.EditorID, field, first.Message);
        return null;
    }

    // The record Mutagen names in a read error (the innermost record exception with a FormKey), its EditorID and the
    // field (a SubrecordException's subrecord).
    static (FormKey? FormKey, string? EditorId, string? Field) Named(Exception e)
    {
        (FormKey?, string?, string?) best = (null, null, null);
        for (var x = e; x is not null; x = x.InnerException)
            if (x is Mutagen.Bethesda.Plugins.Exceptions.RecordException { FormKey: { } fk } re)
                best = (fk, re.EditorID, x is Mutagen.Bethesda.Plugins.Exceptions.SubrecordException se ? se.Subrecord.ToString() : best.Item3);
        return best;
    }

    /// <summary>Fix 3: drops every master the plugin no longer uses, one at a time, through `edit --drop-master`'s
    /// checks and renumbering (PluginEdit.Apply with EditPlan.DropMaster). A master is used when a record of the plugin
    /// is one of its records (an override; found raw, without reading the master), or when the drop-master use check
    /// refuses to drop it. As xEdit does for Starfield (EnforceAllMasters), every master of a used master (and theirs)
    /// is kept too. The use check runs on the input as it is; the drops then run on the new bytes in turn, each checked
    /// again (the first one finds the input's bytes, so it takes the use check's result). The first use check stops at the
    /// first raw use when Mutagen finds none (EditPlan.StopAtFirstUse): the master is kept either way, and the drops still run the full check. selfName is the plugin's file name; masters
    /// must be able to locate every master. unreadable (the ITM passes' Unreadable count) above 0 keeps every master:
    /// the use check can't tell links from other values in a record Mutagen can't read, and a drop renumbers them.
    /// A master whose changes the plugin undoes is kept too (0.37.1, Undone). stringsFrom: as in RemoveItms.</summary>
    public static MasterFix DropUnusedMasters(byte[] input, string selfName, MasterSet masters, int unreadable = 0, string? stringsFrom = null)
    {
        var result = new MasterFix { Output = input };
        var StyleOf = Styles(masters);
        var (style, names, _, records) = PluginEdit.Layout(input);
        if (names.Count == 0) return result;
        if (unreadable > 0)
        {
            var why = $"{(unreadable == 1 ? "a record" : $"{unreadable} records")} of the plugin can't be read by Mutagen, so its links can't be told from other values";
            foreach (var m in names) result.Kept.Add((m, why));
            Log.Write($"clean: masters: all {names.Count} kept: {why}");
            return result;
        }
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
        (string Master, EditResult Result)? first = null;   // the first drop is the same edit of the same bytes again, and on a large mod it takes minutes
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
                    // StopAtFirstUse: a master the raw scan plainly finds in use is kept without the long unread-value
                    // passes (the answer is the same); a master this check lets go gets the full check below
                    var r = PluginEdit.Apply(input, selfName, MasterStyle, new EditPlan { DropMaster = m, StopAtFirstUse = true }, inputPath, masters.Locate);
                    first ??= (m, r);
                    unused.Add(m);
                }
                catch (EditRefusedException e)
                {
                    used.Add(m);
                    result.Kept.Add((m, e.Reason));
                    Log.Write($"clean: masters: {m} is kept: {e.Reason}");
                }
            }
            foreach (var (m, why) in Undone(input, selfName, masters, names, unused, Required, stringsFrom))
            {
                used.Add(m);
                unused.RemoveAll(u => u.Equals(m, StringComparison.OrdinalIgnoreCase));   // m can come as another plugin's header spells it
                result.Kept.Add((m, why));
                result.Undone.Add((m, why));
                Log.Write($"clean: masters: {m} is kept: {why}");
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
                    var r = first?.Master == m ? first.Value.Result
                        : PluginEdit.Apply(cur, selfName, MasterStyle, new EditPlan { DropMaster = m }, WriteIn(cur), masters.Locate);
                    cur = r.Output;
                    result.Dropped.Add(m);
                    result.HiddenLinks.UnionWith(r.HiddenLinks);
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

    /// <summary>0.37.1: the unused masters fix 3 must keep, with why. An override that equals the base game's version undoes a later
    /// master's change; without that master it would equal its master version, an ITM. For each such record the master
    /// whose version wins stays. Only records that a master about to go also holds are compared, so most plugins cost
    /// a walk of the unused masters. required gives every master of the masters it is given.</summary>
    static List<(string Master, string Why)> Undone(byte[] input, string selfName, MasterSet masters, List<string> names, List<string> unused, Func<IEnumerable<string>, HashSet<string>> required, string? stringsFrom)
    {
        var result = new List<(string, string)>();
        var going = unused.ToList();
        var StyleOf = Styles(masters);
        var (style, masterNames, _, records) = PluginEdit.Layout(input);
        var raw = RawByKey(selfName, style, masterNames, records, StyleOf);
        var held = new Dictionary<string, HashSet<(string, uint)>>(StringComparer.OrdinalIgnoreCase);
        // the plugin's records that a master overrides as well
        HashSet<(string, uint)> Held(string master)
        {
            if (held.TryGetValue(master, out var keys)) return keys;
            held[master] = keys = [];
            if (masters.Locate(master) is not { } path || RawHeader.Read(path) is not { Masters.Count: > 0 }) return keys;
            PluginEdit.WalkMaster(master, path, m => StyleOf(m), (ids, _, r) =>
            {
                var d = ids.Decode(r.FormId);
                if (d.File == null || d.File == master) return;
                var key = (d.File.ToLowerInvariant(), IdMap.Mask(d.Local, StyleOf(d.File)));
                if (raw.ContainsKey(key)) keys.Add(key);
            });
            return keys;
        }
        while (true)
        {
            var staying = names.Except(going, StringComparer.OrdinalIgnoreCase).ToList();
            var stay = required(staying);
            stay.UnionWith(staying);
            going.RemoveAll(stay.Contains);
            // what the drops take away, a dropped master's own masters included, the last to load first
            var gone = required(going);
            gone.UnionWith(going);
            gone.ExceptWith(stay);
            var last = masters.LoadOrder.Select(m => m.ModKey.FileName.String).Where(gone.Contains).Reverse().ToList();
            if (last.All(m => Held(m).Count == 0)) return result;

            using var left = DataFolder.MastersFrom(masters);
            foreach (var m in staying) left.TryOpen(m);
            using var view = new BytesView(input, selfName, masters.ReadParams(), stringsFrom);
            static (string, uint) Key(IMajorRecordGetter r) => (r.FormKey.ModKey.FileName.String.ToLowerInvariant(), r.FormKey.ID);
            var seen = new HashSet<FormKey>();
            var overrides = view.Mod.EnumerateMajorRecords().Where(r => last.Any(m => Held(m).Contains(Key(r))) && seen.Add(r.FormKey)).Cast<IMajorRecordGetter>().ToList();
            var itms = Itms(input, view.Mod, overrides, masters, left).Itms;
            if (itms.Count == 0) return result;
            foreach (var of in itms.GroupBy(r => last.First(m => Held(m).Contains(Key(r)))).ToList())
            {
                // a master the plugin doesn't list itself comes with one that it does
                var keep = going.Contains(of.Key, StringComparer.OrdinalIgnoreCase) ? of.Key : going.LastOrDefault(m => required([m]).Contains(of.Key));
                if (keep == null) continue;   // it stays already, with one kept for another record
                going.RemoveAll(m => m.Equals(keep, StringComparison.OrdinalIgnoreCase));
                var r = of.First();
                var eg = $"{(string.IsNullOrEmpty(r.EditorID) ? "" : SafeText.OneLine(r.EditorID) + " ")}[{SafeText.OneLine(r.FormKey.ToString())}]";
                var (change, changes) = keep.Equals(of.Key, StringComparison.OrdinalIgnoreCase) ? ("its change", "its changes")
                    : ($"the change of its master {SafeText.OneLine(of.Key)}", $"the changes of its master {SafeText.OneLine(of.Key)}");
                result.Add((keep, of.Count() == 1 ? $"the plugin undoes {change} to {eg}, and without this master that record would be an ITM"
                    : $"the plugin undoes {changes} to {of.Count()} records, e.g. {eg}, and without this master they would be ITMs"));
            }
        }
    }

    /// <summary>Fix 4, the header (NOTES "(f)" Fix order, "(b)" Our rule): HEDR's record count becomes the records plus
    /// groups after the header; HEDR's next object ID is raised to the highest own local ID + 1 when it is at or below
    /// it (the top byte kept; the Creation Kit's 0 and 000800 placeholders left alone, as check leaves them); ONAM and
    /// TNAM lose the entries whose record was in the original plugin and is no longer in this one (a list left empty goes). Other
    /// header fields are kept as they are. original is the plugin before any fix; current is after those that take records out. INCC isn't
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

        // ONAM and TNAM: entries whose record left the plugin
        bool Left(uint v) => Key(ids, v) is { } k && gone.Contains(k);
        foreach (var v in TakeOutOfOnam(fields, Left))
        {
            result.OnamRemoved.Add($"{Key(ids, v)!.Value.Item2:X6}:{ids.Decode(v).File}");
            changed = true;
        }
        if (result.OnamRemoved.Count > 0)
            Log.Write($"clean: header: {result.OnamRemoved.Count} ONAM entr{(result.OnamRemoved.Count == 1 ? "y" : "ies")} removed (their records left the plugin), e.g. {string.Join(", ", result.OnamRemoved.Take(3))}");
        if ((result.TnamRemoved = RecordRemoval.TakeOutOfTnam(fields, Left)) > 0)
        {
            changed = true;
            Log.Write($"clean: header: {result.TnamRemoved} TNAM entr{(result.TnamRemoved == 1 ? "y" : "ies")} removed (their records left the plugin)");
        }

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
    /// version of another type or without a base (NAME), and a master version whose FormIDs need renumbering for the
    /// plugin's master list when that can't be done safely. 0.35.0 (fix 25): a master whose IDs the plugin writes another
    /// way (SameWriting: every light or medium master) has its version's FormIDs renumbered, only the values Mutagen reads
    /// as that record's links (CleanRenumber.Fields); a body with none to renumber is copied as it is.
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

        // the player as the plugin stores it: Starfield.esm's index. A plugin without Starfield.esm among its masters
        // can't name the player (00000014 would read as its first master's record), so its refs stay deleted (B11)
        int gameIndex = ids.List(Style.Full).ToList().FindIndex(m => m.Equals(GameMaster, StringComparison.OrdinalIgnoreCase));
        if (gameIndex < 0)
        {
            foreach (var (rec, fk) in todo.Values)
                Skip(rec.Sig, fk, $"{GameMaster} isn't one of the plugin's masters, so the player (the disabled ref's enable parent) can't be named");
            return result;
        }
        uint player = ((uint)gameIndex << 24) | PlayerLocal;

        // the source of each: the masters from the last to the first, the first holding a version that isn't deleted;
        // Cell is the exterior cell (as a key) when that version is a temporary ref of a worldspace's grid cell
        var source = new Dictionary<(string, uint), (string Master, string Sig, byte[] Body, (string, uint)? Cell)>();
        var deletedThere = new HashSet<(string, uint)>();
        var sameIds = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var recodes = new Dictionary<string, IdRecode>(StringComparer.OrdinalIgnoreCase);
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
            if (!sameIds[m]) recodes[m] = new IdRecode(mIds, ids, StyleOf);
            var found = new Dictionary<(string, uint), (string Sig, byte[] Body, (string, uint)? Cell)>();
            (string, uint)? KeyInMaster(uint v)
            {
                var d = mIds.Decode(v);
                return d.File == null ? null : (d.File.ToLowerInvariant(), IdMap.Mask(d.Local, d.File == m ? head.Style : StyleOf(d.File)));
            }
            using (var mf = new RawFile(path!))
            {
                RawWalker? walker = null;
                walker = new RawWalker(mf, deep: false, (_, _, _) => { })
                {
                    OnRecord = rec =>
                    {
                        if (!RefSigs.Contains(rec.Sig)) return;
                        if (KeyInMaster(rec.FormId) is not { } k || !targets.Contains(k) || found.ContainsKey(k)) return;
                        if ((rec.Flags & Flags.Deleted) != 0) { deletedThere.Add(k); return; }
                        var stored = mf.Span(rec.Offset + 24, (int)rec.Size);
                        var body = (rec.Flags & Flags.Compressed) == 0 ? stored.ToArray() : Subrecords.Decompress(stored, out _);
                        var cell = walker!.CurrentWorld != null && walker.CurrentGroupType == 9 && walker.CurrentCell is { } c ? KeyInMaster(c) : null;
                        if (body != null) found[k] = (rec.Sig, body, cell);
                    },
                };
                walker.Walk();
            }
            foreach (var (k, v) in found) source[k] = (m, v.Sig, v.Body, v.Cell);
        }

        // whether a (file, local ID) is a real record of that file, read raw once per file (a file that can't be found counts as yes)
        var ownIds = new Dictionary<string, HashSet<uint>?>(StringComparer.OrdinalIgnoreCase);
        bool NamesRecord(string file, uint local)
        {
            if (!ownIds.TryGetValue(file, out var own))
                ownIds[file] = own = masters.Locate(file) is { } p ? PluginEdit.MasterRecords(file, p, n => StyleOf(n), asRead: true).Own : null;
            return own == null || own.Contains(local);
        }

        // 0.35.0 (fix 25): a master whose FormIDs the plugin writes another way (a light or medium master's own records,
        // which it writes with a full index in its own file) gives bodies to renumber. A body with no value that moves
        // and names a FormID is copied as it is; for the others, the links Mutagen reads in that master's version (one
        // read of each such master)
        var needLinks = new Dictionary<string, HashSet<(string, uint)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, src) in source)
        {
            if (sameIds[src.Master] || src.Sig != todo[k].Rec.Sig) continue;
            var fs = Subrecords.Parse(src.Body, out var bad);
            if (bad != null) continue;
            // a master whose record IDs can't be read counts as needed: Fields then reads them again and skips the ref with why
            bool needed;
            try { needed = CleanRenumber.Needed(fs, recodes[src.Master], NamesRecord, CleanRenumber.Rewritten); }
            catch (Exception e) when (Fatal.Recoverable(e)) { needed = true; }
            if (!needed) continue;
            if (!needLinks.TryGetValue(src.Master, out var set)) needLinks[src.Master] = set = [];
            set.Add(k);
        }
        var linksOf = new Dictionary<(string, uint), HashSet<(string, uint)>>();
        var linkFailure = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (m, keys) in needLinks)
        {
            try
            {
                foreach (var r in masters.Open(m).EnumerateMajorRecords())
                {
                    if (r.IsDeleted) continue;
                    var key = (r.FormKey.ModKey.FileName.String.ToLowerInvariant(), r.FormKey.ID);
                    if (!keys.Contains(key) || linksOf.ContainsKey(key)) continue;
                    linksOf[key] = r.EnumerateFormLinks().Where(l => !l.IsNull).Select(l => (l.FormKey.ModKey.FileName.String.ToLowerInvariant(), l.FormKey.ID)).ToHashSet();
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                linkFailure[m] = $"Mutagen can't read {m} ({e.GetType().Name}), so the links in its version can't be told apart from other values";
                Log.Write($"clean: undelete: {linkFailure[m]}: {SafeText.OneLine(e.Message)}");
            }
            Log.Write($"clean: undelete: {keys.Count} ref(s) of {m} need their FormIDs renumbered for this plugin's master list; Mutagen read the links of {keys.Count(linksOf.ContainsKey)}");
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
        // where each record and cell sits in the plugin, and its exterior cells by key, for the cell moves
        var places = Places(input, 24 + hsize);
        var cellByKey = new Dictionary<(string, uint), uint>();
        foreach (var (cid, info) in places.Cells)
            if (info.Exterior && KeyOfStored(cid) is { } ck) cellByKey.TryAdd(ck, cid);
        var moves = new Dictionary<uint, uint>();
        foreach (var (k, (rec, fk)) in todo.OrderBy(t => t.Value.Rec.Offset))
        {
            if (!source.TryGetValue(k, out var src))
            {
                Skip(rec.Sig, fk, deletedThere.Contains(k) ? "every master that holds it has it deleted too" : "no master holds a version of it (an injected ref, or one its master doesn't have)");
                continue;
            }
            if (src.Sig != rec.Sig) { Skip(rec.Sig, fk, $"its version in {src.Master} is a {src.Sig}"); continue; }
            var persistent = (rec.Flags & PersistentFlag) != 0;
            var body = Rebuild(rec.Sig, src.Body, persistent, player, out var editorId, out var bad);
            if (body == null) { Skip(rec.Sig, fk, $"its version in {src.Master} {bad}"); continue; }
            // 0.35.0 (fix 25): the master version's FormIDs written for this plugin's master list (the rebuilt XESP
            // already names the player the plugin's way)
            if (needLinks.TryGetValue(src.Master, out var need) && need.Contains(k))
            {
                if (!linksOf.TryGetValue(k, out var links))
                {
                    Skip(rec.Sig, fk, linkFailure.TryGetValue(src.Master, out var lf) ? lf : $"Mutagen doesn't find its version in {src.Master}, so the links in it can't be told apart from other values");
                    continue;
                }
                List<(string Type, byte[] Data)>? renumbered;
                string? no;
                int count = 0;
                try { renumbered = CleanRenumber.Fields(Subrecords.Parse(body, out _), recodes[src.Master], links, NamesRecord, CleanRenumber.Rewritten, out count, out no); }
                catch (Exception e) when (Fatal.Recoverable(e)) { renumbered = null; no = $"a master's record IDs can't be read ({e.GetType().Name}: {SafeText.OneLine(e.Message)})"; }
                if (renumbered == null) { Skip(rec.Sig, fk, $"its version in {src.Master} needs its FormIDs renumbered for this plugin's master list, and {no}"); continue; }
                body = PluginEdit.PackFields(renumbered);
                if (count > 0) result.Renumbered.Add(fk);
            }
            var stub = Subrecords.Parse(PluginEdit.Body(input, rec), out _);
            var stubName = stub.FirstOrDefault(f => f.Type == "NAME").Data;
            var srcName = Subrecords.Parse(body, out _).First(f => f.Type == "NAME").Data;
            if (stubName != null && !stubName.AsSpan().SequenceEqual(srcName))
            {
                result.BaseDiffers.Add(fk);
                Log.Write($"clean: undelete: {rec.Sig} {fk}: its deleted copy names another base than {src.Master}'s version; the master's is used");
            }
            changes[rec.Offset] = new PluginEdit.RecordChange(rec.FormId, null) { Replace = body, Flags = (rec.Flags & ~Flags.Deleted) | DisabledFlag };
            result.Undeleted.Add(new(rec.Sig, fk, editorId, src.Master, rec.FormId, persistent));
            // a temporary ref the plugin keeps in another grid cell of the world than its master version's goes into the
            // master version's cell (xEdit parity: its undelete places the ref by its restored position)
            if (!persistent && src.Cell is { } mc && places.Records.TryGetValue(rec.Offset, out var at) && at is { GroupType: 9, Cell: { } cur, World: { } world }
                && places.Cells.TryGetValue(cur, out var curInfo) && curInfo.Exterior && KeyOfStored(cur) != mc)
            {
                if (cellByKey.TryGetValue(mc, out var target) && places.Cells[target].World == world)
                {
                    moves[rec.FormId] = target;
                    result.CellMoved.Add(fk);
                }
                else
                {
                    result.CellKept.Add(fk);
                    Log.Write($"clean: undelete: {rec.Sig} {fk} stays in the plugin's cell {cur:X8}: its version in {src.Master} sits in cell {mc.Item2:X6}:{mc.Item1}, which the plugin doesn't hold (clean adds no cell)");
                }
            }
            if (master && InOnam(rec, StyleOf(names.First(n => n.Equals(k.File, StringComparison.OrdinalIgnoreCase)))) && !listed.Contains(k))
            {
                toAdd.Add(rec.FormId);
                result.OnamAdded.Add(fk);
            }
        }
        if (changes.Count == 0) return result;

        var header = input.AsSpan(0, 24 + (int)hsize).ToArray();
        if (toAdd.Count > 0)
        {
            AddToOnam(fields, toAdd);
            header = PackHeader(header, fields);
            Log.Write($"clean: undelete: {toAdd.Count} ONAM entr{(toAdd.Count == 1 ? "y" : "ies")} added, e.g. {string.Join(", ", result.OnamAdded.Take(3))}");
        }
        result.Output = PluginEdit.Rewrite(input, header, (rec, _) => changes.TryGetValue(rec.Offset, out var c) ? c : null);
        if (moves.Count > 0)
        {
            result.Output = MoveToCells(result.Output, moves.ToDictionary(m => m.Key, m => (m.Value, 9)));
            Log.Write($"clean: undelete: {moves.Count} temporary ref(s) moved into the cell their master version sits in, e.g. {string.Join(", ", result.CellMoved.Take(3))}");
        }
        Log.Write($"clean: undelete: {result.Undeleted.Count} ref(s) undeleted and disabled ({string.Join(", ", result.Undeleted.GroupBy(u => u.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"))}), {result.Undeleted.Count(u => u.Persistent)} persistent; {result.Skipped.Count} left deleted" +
                  (result.CellKept.Count > 0 ? $"; {result.CellKept.Count} left in another cell than their master version's (that cell isn't in the plugin)" : "") +
                  (result.Renumbered.Count > 0 ? $"; {result.Renumbered.Count} with their master version's FormIDs renumbered for this plugin's master list, e.g. {string.Join(", ", result.Renumbered.Take(3))}" : ""));
        return result;
    }

    /// <summary>Where records sit in a plugin, raw: for each record (by offset) the stored FormID of the cell it is under
    /// (a type 6 group's cell: the CELL record just before it, else its label), the type of the group it sits in
    /// directly and the worldspace (the nearest type 1 group's label); for each CELL record (by stored FormID, the first
    /// copy) its worldspace and whether it is a grid cell (directly in a type 5 exterior sub-block).</summary>
    internal sealed record PlaceInfo(Dictionary<long, (uint? Cell, int GroupType, uint? World)> Records, Dictionary<uint, (uint? World, bool Exterior)> Cells);

    internal static PlaceInfo Places(byte[] b, long start)
    {
        var recs = new Dictionary<long, (uint? Cell, int GroupType, uint? World)>();
        var cells = new Dictionary<uint, (uint? World, bool Exterior)>();
        void Go(long pos, long end, int type, uint? cell, uint? world)
        {
            uint? lastCell = null;
            while (pos + 24 <= end)
            {
                var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos + 4));
                if (b.AsSpan((int)pos, 4).SequenceEqual("GRUP"u8))
                {
                    var label = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos + 8));
                    var t = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan((int)pos + 12));
                    Go(pos + 24, pos + size, t, t == 6 ? lastCell ?? label : cell, t == 1 ? label : world);
                    lastCell = null;
                    pos += size;
                    continue;
                }
                var id = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos + 12));
                recs[pos] = (cell, type, world);
                if (b.AsSpan((int)pos, 4).SequenceEqual("CELL"u8))
                {
                    cells.TryAdd(id, (world, type == 5));
                    lastCell = id;
                }
                else lastCell = null;
                pos += 24 + size;
            }
        }
        Go(start, b.Length, -1, null, null);
        return new(recs, cells);
    }

    /// <summary>Moves placed refs (by stored FormID) into the persistent-children (type 8) or temporary-children group (type 9) of a cell the
    /// plugin holds (by the cell's stored FormID): each ref leaves its group (a group it leaves empty goes, as
    /// PluginEdit.Rewrite does) and is added at the end of the cell's group of that type, which is made when the cell has none
    /// (before a type 10 group), with the cell's type 6 children group right after the cell record when that is missing
    /// too. A new group copies its stamp from the group around it. Shared by clean and edit --persistent.</summary>
    internal static byte[] MoveToCells(byte[] buf, Dictionary<uint, (uint Cell, int Group)> moves)
    {
        var hsize = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(4));
        var taken = new List<(uint Id, byte[] Bytes)>();
        var without = PluginEdit.Rewrite(buf, buf.AsSpan(0, 24 + hsize).ToArray(), (rec, _) =>
        {
            if (!RefSigs.Contains(rec.Sig) || !moves.ContainsKey(rec.FormId)) return null;
            if (taken.Any(t => t.Id == rec.FormId)) throw new PluginEdit.WriterPlanException($"internal error: the ref {rec.FormId:X8} to move is stored twice");
            taken.Add((rec.FormId, buf.AsSpan((int)rec.Offset, 24 + (int)rec.Size).ToArray()));
            return PluginEdit.RecordChange.Dropped(rec.FormId);
        });
        if (taken.Count != moves.Count) throw new PluginEdit.WriterPlanException($"internal error: {moves.Count - taken.Count} ref(s) to move not found");
        var into = taken.GroupBy(t => moves[t.Id].Cell).ToDictionary(g => g.Key, g => g.Select(t => (moves[t.Id].Group, t.Bytes)).ToList());
        var o = new MemoryStream(without.Length + taken.Sum(t => t.Bytes.Length) + 48 * into.Count);
        o.Write(without.AsSpan(0, 24 + hsize));
        InsertInto(without, 24 + hsize, without.Length, o, into, null);
        if (into.Count > 0) throw new PluginEdit.WriterPlanException($"internal error: cell(s) {string.Join(", ", into.Keys.Select(k => k.ToString("X8")))} to move refs into not found");
        return o.ToArray();
    }

    /// <summary>Puts a cell record first under a worldspace (by its stored FormID), which is where the world's persistent cell stands.</summary>
    internal static byte[] AddWorldCell(byte[] buf, uint world, byte[] cell)
    {
        long top = 24 + System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(4));
        for (long pos = top, topEnd = 0; pos + 24 <= buf.Length;)
        {
            var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan((int)pos + 4));
            if (!buf.AsSpan((int)pos, 4).SequenceEqual("GRUP"u8)) { pos += 24 + size; continue; }
            var type = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan((int)pos + 12));
            if (type == 0 && pos >= topEnd)
            {
                (top, topEnd) = (pos, pos + size);
                pos += buf.AsSpan((int)pos + 8, 4).SequenceEqual("WRLD"u8) ? 24 : size;
                continue;
            }
            if (type != 1 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan((int)pos + 8)) != world) { pos += size; continue; }
            byte[] made = [.. buf.AsSpan(0, (int)pos + 24), .. cell, .. buf.AsSpan((int)pos + 24)];
            foreach (var group in new[] { top, pos })
                BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan((int)group + 4)) + (uint)cell.Length).CopyTo(made, group + 4);
            return made;
        }
        throw new PluginEdit.WriterPlanException($"internal error: the worldspace {world:X8} to put a cell under has no group");
    }

    static void InsertInto(byte[] b, long pos, long end, MemoryStream o, Dictionary<uint, List<(int Group, byte[] Bytes)>> into, byte[]? around)
    {
        List<(int Group, byte[] Bytes)>? pending = null;   // the refs for the CELL record just copied, until its children group
        uint pendingCell = 0;
        while (pos + 24 <= end)
        {
            var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos + 4));
            if (b.AsSpan((int)pos, 4).SequenceEqual("GRUP"u8))
            {
                var type = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan((int)pos + 12));
                var hdr = b.AsSpan((int)pos, 24).ToArray();
                if (pending != null && type != 6) { NewGroup(o, pendingCell, 6, around, g => NewGroups(g, pendingCell, pending, around)); pending = null; }
                var start = o.Position;
                o.Write(hdr);
                if (pending != null)
                {
                    // the cell's children: add to its groups, or make them before a type 10 group or at the end
                    var refs = pending;
                    pending = null;
                    long p = pos + 24, e = pos + size;
                    while (p + 24 <= e)
                    {
                        var s = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)p + 4));
                        bool grp = b.AsSpan((int)p, 4).SequenceEqual("GRUP"u8);
                        var t = grp ? System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan((int)p + 12)) : 0;
                        long len = grp ? s : 24 + s;
                        if (grp && t == 10) { NewGroups(o, pendingCell, refs, hdr); refs = []; }
                        if (grp && refs.Any(r => r.Group == t))
                        {
                            var gs = o.Position;
                            o.Write(b, (int)p, (int)len);
                            foreach (var r in refs.Where(r => r.Group == t)) o.Write(r.Bytes);
                            Size(o, gs);
                            refs = refs.Where(r => r.Group != t).ToList();
                        }
                        else o.Write(b, (int)p, (int)len);
                        p += len;
                    }
                    NewGroups(o, pendingCell, refs, hdr);
                }
                else InsertInto(b, pos + 24, pos + size, o, into, hdr);
                Size(o, start);
                pos += size;
                continue;
            }
            if (pending != null) { NewGroup(o, pendingCell, 6, around, g => NewGroups(g, pendingCell, pending, around)); pending = null; }
            o.Write(b, (int)pos, 24 + (int)size);
            if (b.AsSpan((int)pos, 4).SequenceEqual("CELL"u8))
            {
                var id = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos + 12));
                if (into.Remove(id, out var l)) (pending, pendingCell) = (l, id);
            }
            pos += 24 + size;
        }
        if (pending != null) NewGroup(o, pendingCell, 6, around, g => NewGroups(g, pendingCell, pending, around));

        static void NewGroups(MemoryStream o, uint cell, List<(int Group, byte[] Bytes)> refs, byte[]? around)
        {
            foreach (var g in refs.GroupBy(r => r.Group)) NewGroup(o, cell, g.Key, around, x => { foreach (var r in g) x.Write(r.Bytes); });
        }
        static void NewGroup(MemoryStream o, uint label, int type, byte[]? around, Action<MemoryStream> body)
        {
            var start = o.Position;
            var h = new byte[24];
            "GRUP"u8.CopyTo(h);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(8), label);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(12), type);
            around?.AsSpan(16, 8).CopyTo(h.AsSpan(16));
            o.Write(h);
            body(o);
            Size(o, start);
        }
        static void Size(MemoryStream o, long start)
        {
            var back = o.Position;
            if (back - start > uint.MaxValue) throw new EditRefusedException("The edited plugin would be over 4 GB.", "Starfield plugins can't be that big; make a smaller edit.");
            o.Position = start + 4;
            o.Write(BitConverter.GetBytes((uint)(back - start)));
            o.Position = back;
        }
    }

    /// <summary>Fixes 5 and 6 (opt-in, beyond xEdit): a deleted override of a record that isn't a placed ref (fix 5,
    /// restoreRecords: DIAL, INFO, QUST, SCEN, COBJ, RFGP and the rest) or of a navmesh (fix 6, restoreNavmesh) is
    /// removed from the plugin, so the master's version comes back in game. Only when the winning version among the
    /// masters (the last master in header order that holds it) isn't deleted and is the same type; a record deleted in
    /// that master too is left to the ITM passes (removing it changes nothing in game). A record with records inside it
    /// in the plugin (a topic's responses, a cell's refs) is removed only when everything inside goes too; otherwise it
    /// is left deleted with why. A navmesh whose cell also holds a navmesh of the plugin's own gets a warning (both will
    /// be in the cell). The plugin's own deleted records and placed refs (fix 2's) are never touched. Records an option
    /// isn't given for are listed in Available, not changed. Run after fix 2 and before the ITM passes, so a cell or topic
    /// left identical goes in those. The header is left to fix 4 (HEDR count, ONAM entries of removed records).</summary>
    public static RestoreFix RestoreDeleted(byte[] input, string selfName, MasterSet masters, bool restoreRecords, bool restoreNavmesh)
    {
        var StyleOf = Styles(masters);
        var (style, names, hsize, records) = PluginEdit.Layout(input);
        var ids = new IdMap(selfName, style, names.Select(m => (m, StyleOf(m))));
        var result = new RestoreFix { Output = input };

        // the candidates: deleted overrides that aren't placed refs, by (master file, masked local ID)
        var todo = new Dictionary<(string File, uint Local), (RawRecord Rec, string Key)>();
        var twice = new HashSet<(string, uint)>();
        foreach (var r in records)
        {
            if ((r.Flags & Flags.Deleted) == 0 || RefSigs.Contains(r.Sig)) continue;
            var d = ids.DecodeAsRead(r.FormId);
            if (d.File == selfName) continue;   // the plugin's own deleted record: nothing to bring back
            var local = IdMap.Mask(d.Local, StyleOf(d.File));
            var k = (d.File.ToLowerInvariant(), local);
            if (!todo.TryAdd(k, (r, $"{local:X6}:{d.File}"))) twice.Add(k);
        }
        if (todo.Count == 0) return result;

        // the winning version among the masters: the last master (header order) that holds it, raw
        var winner = new Dictionary<(string, uint), (string Master, string Sig, bool Deleted, string? EditorId)>();
        for (int mi = names.Count - 1; mi >= 0 && winner.Count < todo.Count; mi--)
        {
            var m = names[mi];
            var path = masters.Locate(m);
            var head = path == null ? null : RawHeader.Read(path);
            if (head == null) continue;   // the command refuses a missing master before any fix runs
            var mm = m;
            var targets = todo.Keys.Where(k => !winner.ContainsKey(k) && (k.File.Equals(mm, StringComparison.OrdinalIgnoreCase) || head.Masters.Any(x => x.Equals(k.File, StringComparison.OrdinalIgnoreCase)))).ToHashSet();
            if (targets.Count == 0) continue;
            var mIds = new IdMap(m, head.Style, head.Masters.Select(x => (x, StyleOf(x))));
            var found = new Dictionary<(string, uint), (string Sig, bool Deleted, string? EditorId)>();
            using (var mf = new RawFile(path!))
                new RawWalker(mf, deep: false, (_, _, _) => { })
                {
                    OnRecord = rec =>
                    {
                        if (RefSigs.Contains(rec.Sig)) return;
                        var d = mIds.Decode(rec.FormId);
                        if (d.File == null) return;
                        var k = (d.File.ToLowerInvariant(), IdMap.Mask(d.Local, d.File == m ? head.Style : StyleOf(d.File)));
                        if (!targets.Contains(k) || found.ContainsKey(k)) return;
                        bool deleted = (rec.Flags & Flags.Deleted) != 0;
                        string? eid = null;
                        if (!deleted)
                        {
                            var stored = mf.Span(rec.Offset + 24, (int)rec.Size);
                            var body = (rec.Flags & Flags.Compressed) == 0 ? stored.ToArray() : Subrecords.Decompress(stored, out _);
                            if (body != null && Subrecords.Parse(body, out _).FirstOrDefault(f => f.Type == "EDID").Data is { } e)
                                eid = System.Text.Encoding.UTF8.GetString(e).TrimEnd('\0');
                        }
                        found[k] = (rec.Sig, deleted, eid);
                    },
                }.Walk();
            foreach (var (k, v) in found) winner[k] = (m, v.Sig, v.Deleted, v.EditorId);
        }

        // what each record holds inside it in the plugin, and the cell each record is in
        var nest = Nesting(input, 24 + hsize);
        var ownNavmeshCells = records.Where(r => r.Sig == "NAVM" && (r.Flags & Flags.Deleted) == 0 && ids.DecodeAsRead(r.FormId).File == selfName && nest.CellOf.ContainsKey(r.Offset))
                                     .Select(r => nest.CellOf[r.Offset]).ToHashSet();

        // the restorable ones, before the nesting rule
        var ok = new Dictionary<long, CleanRestore>();
        var skipWhy = new Dictionary<long, string>();
        foreach (var (k, (rec, fk)) in todo.OrderBy(t => t.Value.Rec.Offset))
        {
            if (twice.Contains(k)) { skipWhy[rec.Offset] = "it is stored twice in the plugin"; continue; }
            if (!winner.TryGetValue(k, out var w)) { skipWhy[rec.Offset] = "no master holds a version of it to bring back"; continue; }
            if (w.Deleted) { Log.Write($"clean: restore: {rec.Sig} {fk} is deleted in {w.Master} too; left to the ITM passes"); continue; }
            if (w.Sig != rec.Sig) { skipWhy[rec.Offset] = $"its version in {w.Master} is a {w.Sig}"; continue; }
            string? warn = rec.Sig == "NAVM" && nest.CellOf.TryGetValue(rec.Offset, out var cell) && ownNavmeshCells.Contains(cell)
                ? "the plugin adds its own navmesh in this cell; with the vanilla one back, both are there (check the cell in the Creation Kit)" : null;
            ok[rec.Offset] = new CleanRestore(rec.Sig, fk, w.EditorId, w.Master) { Warning = warn };
        }

        // a record is removed only when everything inside it goes too (fixed point: a skip can stop its container)
        Dictionary<long, CleanRestore> Plan(bool recs, bool navs, Dictionary<long, string> why)
        {
            var take = ok.Where(o => o.Value.Navmesh ? navs : recs).ToDictionary(o => o.Key, o => o.Value);
            for (bool again = true; again;)
            {
                again = false;
                foreach (var off in take.Keys.ToList())
                {
                    if (!nest.Inside.TryGetValue(off, out var kids)) continue;
                    var stay = kids.Count(c => !take.ContainsKey(c));
                    if (stay == 0) continue;
                    take.Remove(off);
                    why[off] = $"{stay} record{(stay == 1 ? "" : "s")} inside it in the plugin stay{(stay == 1 ? "s" : "")}, and {(stay == 1 ? "it needs" : "they need")} it";
                    again = true;
                }
            }
            return take;
        }
        var drop = Plan(restoreRecords, restoreNavmesh, skipWhy);
        foreach (var (k, (rec, fk)) in todo.OrderBy(t => t.Value.Rec.Offset))
        {
            bool asked = rec.Sig == "NAVM" ? restoreNavmesh : restoreRecords;
            if (!asked || !skipWhy.TryGetValue(rec.Offset, out var why)) continue;
            result.Skipped.Add(new(rec.Sig, fk, why));
            Log.Write($"clean: restore: {rec.Sig} {fk} left deleted: {why}");
        }
        if (!restoreRecords || !restoreNavmesh)
        {
            var all = Plan(true, true, []);
            foreach (var (off, c) in all.OrderBy(a => a.Key))
                if (!drop.ContainsKey(off) && (c.Navmesh ? !restoreNavmesh : !restoreRecords)) result.Available.Add(c);
            if (result.Available.Count > 0)
                Log.Write($"clean: restore: {result.Available.Count} deleted record(s) an option would restore ({string.Join(", ", result.Available.GroupBy(a => a.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"))})");
        }
        if (drop.Count == 0) return result;

        foreach (var off in drop.Keys.Order())
        {
            result.Restored.Add(drop[off]);
            if (drop[off].Warning is { } w) Log.Write($"clean: restore: NAVM {drop[off].FormKey}: {w}");
        }
        result.Output = PluginEdit.Rewrite(input, input[..(24 + (int)hsize)], (rec, _) => drop.ContainsKey(rec.Offset) ? PluginEdit.RecordChange.Dropped(rec.FormId) : null);
        Log.Write($"clean: restore: {drop.Count} deleted record(s) removed so the master's version comes back ({string.Join(", ", result.Restored.GroupBy(a => a.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"))}); {result.Skipped.Count} left deleted");
        return result;
    }

    /// <summary>Fix 7's threshold (NOTES "(d)"): a position (units) or rotation (radians) difference under this is noise.</summary>
    public const double NoiseThreshold = 0.001;

    static readonly string[] DataParts = ["position X", "position Y", "position Z", "rotation X", "rotation Y", "rotation Z"];

    /// <summary>Fix 7 (opt-in, --remove-noise; NOTES "(d)"): a placed-ref override whose only difference from the
    /// winning master version (the last master in header order that holds it) is its position or rotation, each by under
    /// NoiseThreshold, is removed, so the master's version wins again. Read raw: the same record flags (Compressed aside),
    /// the same cell, the same fields in the same order and byte for byte apart from DATA, whose six floats each differ by
    /// under the threshold and at least one by more than 0 (a version equal in value is an ITM, left to the ITM passes);
    /// the rest of DATA is byte-identical. Only a master whose FormIDs the plugin writes the same way is compared
    /// (Starfield.esm always is). Without the option the near-ITMs are listed in Available and the bytes are the input's.
    /// Run after fixes 5 and 6 and before the ITM passes, so a cell left identical goes in those.</summary>
    public static NoiseFix RemoveNoise(byte[] input, string selfName, MasterSet masters, bool remove)
    {
        var StyleOf = Styles(masters);
        var (style, names, hsize, records) = PluginEdit.Layout(input);
        var ids = new IdMap(selfName, style, names.Select(m => (m, StyleOf(m))));
        var result = new NoiseFix { Output = input };
        (string, uint)? KeyOf(IdMap map, uint fid, string self, Style selfStyle)
        {
            var d = map.Decode(fid);
            if (d.File == null) return null;
            return (d.File.ToLowerInvariant(), IdMap.Mask(d.Local, d.File.Equals(self, StringComparison.OrdinalIgnoreCase) ? selfStyle : StyleOf(d.File)));
        }

        // the candidates: placed-ref overrides that aren't deleted and sit in a cell, by (master file, masked local ID)
        var nest = Nesting(input, 24 + hsize);
        var todo = new Dictionary<(string File, uint Local), (RawRecord Rec, string Key, (string, uint) Cell)>();
        var twice = new HashSet<(string, uint)>();
        foreach (var r in records)
        {
            if ((r.Flags & Flags.Deleted) != 0 || !RefSigs.Contains(r.Sig) || !nest.CellOf.TryGetValue(r.Offset, out var cellId)) continue;
            var d = ids.Decode(r.FormId);
            if (d.File == null || d.File == selfName) continue;
            if (KeyOf(ids, cellId, selfName, style) is not { } cell) continue;
            var local = IdMap.Mask(d.Local, StyleOf(d.File));
            var k = (d.File.ToLowerInvariant(), local);
            if (!todo.TryAdd(k, (r, $"{local:X6}:{d.File}", cell))) twice.Add(k);
        }
        foreach (var k in twice) todo.Remove(k);
        if (todo.Count == 0) return result;

        // the winning version among the masters, raw: (master, sig, flags, cell, body; null body when deleted)
        var winner = new Dictionary<(string, uint), (string Master, string Sig, uint Flags, (string, uint)? Cell, byte[]? Body)>();
        var sameIds = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        for (int mi = names.Count - 1; mi >= 0 && winner.Count < todo.Count; mi--)
        {
            var m = names[mi];
            var path = masters.Locate(m);
            var head = path == null ? null : RawHeader.Read(path);
            if (head == null) continue;   // the command refuses a missing master before any fix runs
            var mm = m;
            var targets = todo.Keys.Where(k => !winner.ContainsKey(k) && (k.File.Equals(mm, StringComparison.OrdinalIgnoreCase) || head.Masters.Any(x => x.Equals(k.File, StringComparison.OrdinalIgnoreCase)))).ToHashSet();
            if (targets.Count == 0) continue;
            var mIds = new IdMap(m, head.Style, head.Masters.Select(x => (x, StyleOf(x))));
            sameIds[m] = SameWriting(mIds, m, head.Style, ids);
            var found = new Dictionary<(string, uint), (string Sig, uint Flags, (string, uint)? Cell, byte[]? Body)>();
            using (var mf = new RawFile(path!))
            {
                RawWalker? walker = null;
                walker = new RawWalker(mf, deep: false, (_, _, _) => { })
                {
                    OnRecord = rec =>
                    {
                        if (!RefSigs.Contains(rec.Sig)) return;
                        if (KeyOf(mIds, rec.FormId, m, head.Style) is not { } k || !targets.Contains(k) || found.ContainsKey(k)) return;
                        var cell = walker!.CurrentCell is { } c ? KeyOf(mIds, c, m, head.Style) : null;
                        byte[]? body = null;
                        if ((rec.Flags & Flags.Deleted) == 0)
                        {
                            var stored = mf.Span(rec.Offset + 24, (int)rec.Size);
                            body = (rec.Flags & Flags.Compressed) == 0 ? stored.ToArray() : Subrecords.Decompress(stored, out _);
                        }
                        found[k] = (rec.Sig, rec.Flags, cell, body);
                    },
                };
                walker.Walk();
            }
            foreach (var (k, v) in found) winner[k] = (m, v.Sig, v.Flags, v.Cell, v.Body);
        }

        var drop = new Dictionary<long, CleanNoise>();
        int compared = 0;
        var over = new List<string>();   // only the position or rotation differs, by the threshold or more: left as they are
        foreach (var (k, (rec, fk, cell)) in todo.OrderBy(t => t.Value.Rec.Offset))
        {
            if (!winner.TryGetValue(k, out var w) || w.Body == null || w.Sig != rec.Sig || !sameIds.GetValueOrDefault(w.Master)) continue;
            if (w.Cell != cell || ((w.Flags ^ rec.Flags) & ~Flags.Compressed) != 0) continue;
            compared++;
            if (DataOnly(PluginEdit.Body(input, rec), w.Body) is not { } diff || diff.Largest == 0) continue;   // 0: equal in value, an ITM
            var eid = Subrecords.Parse(w.Body, out _).FirstOrDefault(f => f.Type == "EDID").Data is { } e ? System.Text.Encoding.UTF8.GetString(e).TrimEnd('\0') : null;
            if (!(diff.Largest < NoiseThreshold))
            {
                over.Add($"{rec.Sig} {fk} ({DataParts[diff.Part]} by {diff.Largest:G6})");
                result.Moved.Add(new CleanNoise(rec.Sig, fk, eid, w.Master, DataParts[diff.Part], diff.Largest));
                continue;
            }
            drop[rec.Offset] = new CleanNoise(rec.Sig, fk, eid, w.Master, DataParts[diff.Part], diff.Largest);
        }
        Log.Write($"clean: noise: {compared} placed-ref override(s) compared raw with their master version in the same cell: {drop.Count} near-ITM(s) under {NoiseThreshold}" +
                  (over.Count > 0 ? $"; {over.Count} differ only in position or rotation by {NoiseThreshold} or more, left as they are: {string.Join(", ", over.Take(5))}" : ""));
        if (drop.Count == 0) return result;
        string Types(IEnumerable<CleanNoise> l) => string.Join(", ", l.GroupBy(a => a.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"));
        if (!remove)
        {
            result.Available.AddRange(drop.OrderBy(d => d.Key).Select(d => d.Value));
            Log.Write($"clean: noise: {drop.Count} near-ITM(s) --remove-noise would remove ({Types(result.Available)})");
            return result;
        }
        foreach (var off in drop.Keys.Order())
        {
            var n = drop[off];
            result.Removed.Add(n);
            Log.Write($"clean: noise: {n.Sig} {n.FormKey} removed: its {n.Field} differs from {n.Source}'s by {n.Largest:G6}, its largest difference");
        }
        result.Output = PluginEdit.Rewrite(input, input[..(24 + (int)hsize)], (rec, _) => drop.ContainsKey(rec.Offset) ? PluginEdit.RecordChange.Dropped(rec.FormId) : null);
        Log.Write($"clean: noise: {drop.Count} near-ITM(s) removed so the master's version wins again ({Types(result.Removed)})");
        return result;
    }

    /// <summary>Whether a placed ref's body differs from its master version's only in DATA's six floats, each by under
    /// NoiseThreshold and at least one by more than 0: the largest difference and which float (0 to 5), or null.</summary>
    internal static (int Part, double Largest)? NoiseOnly(byte[] body, byte[] master) =>
        DataOnly(body, master) is { } d && d.Largest > 0 && d.Largest < NoiseThreshold ? d : null;

    /// <summary>Whether a placed ref's body differs from its master version's only in DATA's six floats (the rest of
    /// DATA and every other field byte-identical, no NaN): the largest difference (0 when they are equal in value) and
    /// which float, or null.</summary>
    internal static (int Part, double Largest)? DataOnly(byte[] body, byte[] master)
    {
        var a = Subrecords.Parse(body, out var pa);
        var b = Subrecords.Parse(master, out var pb);
        if (pa != null || pb != null || a.Count != b.Count) return null;
        (int Part, double Largest)? found = null;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Type != b[i].Type || a[i].Data.Length != b[i].Data.Length) return null;
            if (a[i].Data.AsSpan().SequenceEqual(b[i].Data)) continue;
            if (a[i].Type != "DATA" || found != null || a[i].Data.Length < 24 || !a[i].Data.AsSpan(24).SequenceEqual(b[i].Data.AsSpan(24))) return null;
            int part = 0; double largest = 0;
            for (int j = 0; j < 6; j++)
            {
                double x = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(a[i].Data.AsSpan(j * 4)), y = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(b[i].Data.AsSpan(j * 4));
                var diff = Math.Abs(x - y);
                if (double.IsNaN(diff)) return null;
                if (diff > largest) { largest = diff; part = j; }
            }
            found = (part, largest);
        }
        return found;
    }

    /// <summary>The users of each record fixes 5 and 6 restore (the plan's "with a list of who uses each record"): the
    /// records of the plugin's masters and of the cleaned plugin (its bytes; so the deleted copies that were removed
    /// aren't counted) whose winning copy points at it, found
    /// with find --refs' scan (RecordRefs.Scan; links in script structs included). Fills Users and the first `keep`
    /// UsedBy lines of each. A scan past the memory guard or a FormKey that doesn't read back leaves them empty (logged).</summary>
    public static void FindUsers(IReadOnlyList<CleanRestore> restored, byte[] cleaned, string selfName, MasterSet masters, int keep = 5, IReadOnlySet<(string Sig, uint FormId)>? masked = null)
    {
        if (restored.Count == 0) return;
        var byKey = new Dictionary<FormKey, CleanRestore>();
        foreach (var r in restored)
            if (FormKey.TryFactory(r.FormKey, out var fk)) byKey.TryAdd(fk, r);
            else Log.Write($"clean: users: {r.FormKey} doesn't read back as a FormKey; its users aren't looked for");
        var plugins = new List<PluginInfo>();
        try
        {
            foreach (var m in masters.LoadOrder)
            {
                var name = m.ModKey.FileName.String;
                if (masters.Locate(name) is not { } path) continue;
                plugins.Add(new PluginInfo(plugins.Count, name, Checker.IsOfficial(name), m.ModHeader.MasterReferences.Select(x => x.Master.FileName.String).ToList(),
                    Checker.IsOfficial(name) ? DataFolder.Open(path, masters.ReadParams()) : ReadRepair.OpenPastUnknown(path, masters.ReadParams())));
            }
            var self = StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(masked is { Count: > 0 } ? MutagenView(cleaned, masked) : cleaned, writable: false), StarfieldRelease.Starfield, ModKey.FromFileName(selfName), masters.ReadParams());
            plugins.Add(new PluginInfo(plugins.Count, selfName, false, self.ModHeader.MasterReferences.Select(x => x.Master.FileName.String).ToList(), self));
            var unread = new List<string>();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var found = RecordRefs.Scan(byKey.Keys.ToList(), plugins, unread);
            foreach (var u in unread) Log.Write($"clean: users: {u}");
            foreach (var (fk, info) in found)
            {
                var r = byKey[fk];
                r.Users = info.Records.Count;
                foreach (var e in info.Records.OrderBy(e => e.Winner, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.FormKey.ToString(), StringComparer.Ordinal).Take(keep))
                    r.UsedBy.Add($"{e.Type} {(string.IsNullOrEmpty(e.EditorId) ? "" : SafeText.OneLine(e.EditorId) + " ")}[{e.FormKey}] in {e.Winner}");
            }
            Log.Write($"clean: users: {byKey.Count} restored record(s) looked up in {plugins.Count} plugins ({sw.Elapsed.TotalSeconds:F1} s); {restored.Count(r => r.Users > 0)} have users");
        }
        catch (MemoryLimitException e) { Log.Write($"clean: users: not listed: {e.Message}"); }
        finally { foreach (var p in plugins) p.Mod.Dispose(); }
    }

    /// <summary>The plugin's nesting, raw: for each record that has a child group right after it (a world, cell, topic
    /// or quest; group types 1, 6, 7 and 10 labelled with its FormID), the offsets of every record inside that group at
    /// any depth; and for each record inside a cell's groups (types 6, 8 and 9), the cell's stored FormID.</summary>
    internal sealed record Nest(Dictionary<long, List<long>> Inside, Dictionary<long, uint> CellOf);

    internal static Nest Nesting(byte[] b, long start)
    {
        var inside = new Dictionary<long, List<long>>();
        var cellOf = new Dictionary<long, uint>();
        void Go(long pos, long end, List<List<long>> owners, uint? cell)
        {
            long? lastRec = null;
            uint lastId = 0;
            while (pos + 24 <= end)
            {
                var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos + 4));
                if (b.AsSpan((int)pos, 4).SequenceEqual("GRUP"u8))
                {
                    var label = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos + 8));
                    var type = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan((int)pos + 12));
                    var o = owners;
                    if (type is 1 or 6 or 7 or 10 && lastRec is { } parent && label == lastId)
                    {
                        if (!inside.TryGetValue(parent, out var l)) inside[parent] = l = [];
                        o = [.. owners, l];
                    }
                    Go(pos + 24, pos + size, o, type is 6 or 8 or 9 ? label : cell);
                    lastRec = null;
                    pos += size;
                    continue;
                }
                foreach (var l in owners) l.Add(pos);
                if (cell is { } c) cellOf[pos] = c;
                lastRec = pos;
                lastId = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos + 12));
                pos += 24 + size;
            }
        }
        Go(start, b.Length, [], null);
        return new(inside, cellOf);
    }

    /// <summary>Whether every FormID the master m can write means the same file in the plugin: each of m's master lists
    /// (and m itself, after its own style's list) is the start of the plugin's list of that style. m's own records are
    /// written with a full index in its own file (index = its full master count, as the IdMap reads it) whatever its style,
    /// so m comes after the full list too: a light or medium master never qualifies, since the plugin writes it FE or FD
    /// style (before this rule, a real plugin copied its light master's 01000D87 as its own 000D87). Fix 2 renumbers the
    /// bodies of a master that doesn't qualify (0.35.0); fix 7 leaves its near-ITMs alone.</summary>
    internal static bool SameWriting(IdMap source, string m, Style mStyle, IdMap plugin)
    {
        foreach (var s in new[] { Style.Full, Style.Medium, Style.Light })
        {
            var want = source.List(s).ToList();
            if (s == mStyle || s == Style.Full) want.Add(m);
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
    /// <summary>Code review round 4: when a master was cleaned before, its version of a deleted ref is already undeleted
    /// and disabled, so fix 2's rebuild of the plugin's deleted copy equals it and the ITM passes remove it. Such a ref
    /// leaves fix 2's lists (its ONAM entry goes in fix 4, as the record left the plugin), and its removal is marked as
    /// a deleted stub removed so the master's disabled copy stands. Run after RemoveItms on the same run's results.</summary>
    public static void SettleUndeleted(UdrFix udr, ItmPasses itm)
    {
        var undeleted = udr.Undeleted.Select(u => u.FormKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var both = itm.Removed.Select(r => r.FormKey).Where(undeleted.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (both.Count == 0) return;
        udr.Undeleted.RemoveAll(u => both.Contains(u.FormKey));
        foreach (var l in new[] { udr.OnamAdded, udr.BaseDiffers, udr.CellMoved, udr.CellKept, udr.Renumbered }) l.RemoveAll(both.Contains);
        for (int i = 0; i < itm.Removed.Count; i++)
            if (both.Contains(itm.Removed[i].FormKey)) itm.Removed[i] = itm.Removed[i] with { Deleted = true, MasterDisables = true };
        Log.Write($"clean: undelete: {both.Count} deleted ref(s) removed instead: their master version is already undeleted and disabled, e.g. {string.Join(", ", both.Take(3))}");
    }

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

    /// <summary>Whether a master-flagged plugin lists its change to a master's record in its header's ONAM, without which the
    /// game ignores the change: a temporary reference, and what the official plugins and Mutagen list too (survey of 2026-12-23:
    /// every changed navmesh, topic, line and scene; Mutagen also a branch). A light master's records aren't listed. Shared by clean and copy.</summary>
    /// <param name="origin">the style of the master the record is from</param>
    internal static bool InOnam(RawRecord rec, Style origin) =>
        origin != Style.Light && (rec.Sig is "NAVM" or "DIAL" or "INFO" or "SCEN" or "DLBR" || RefSigs.Contains(rec.Sig) && (rec.Flags & PersistentFlag) == 0);

    /// <summary>Adds FormIDs to a header's ONAM, in order when it was in order.</summary>
    internal static void AddToOnam(List<(string Type, byte[] Data)> header, List<uint> toAdd)
    {
        int idx = header.FindIndex(f => f.Type == "ONAM");
        var onam = idx < 0 ? [] : Enumerable.Range(0, header[idx].Data.Length / 4).Select(i => BitConverter.ToUInt32(header[idx].Data, i * 4)).ToList();
        bool sorted = onam.Zip(onam.Skip(1)).All(p => p.First <= p.Second);
        onam.AddRange(toAdd);
        if (sorted) onam.Sort();
        var data = onam.SelectMany(BitConverter.GetBytes).ToArray();
        if (idx >= 0) { header[idx] = ("ONAM", data); return; }
        // the Creation Kit writes ONAM right after the master list
        int at = header.FindLastIndex(f => f.Type == "MAST");
        if (at >= 0 && at + 1 < header.Count && header[at + 1].Type == "DATA") at++;
        header.Insert(at < 0 ? header.Count : at + 1, ("ONAM", data));
    }

    /// <summary>Takes FormIDs out of a header's ONAM, which goes when nothing is left in it, and returns them. Shared by clean and edit --remove.</summary>
    internal static List<uint> TakeOutOfOnam(List<(string Type, byte[] Data)> fields, Func<uint, bool> gone)
    {
        var taken = new List<uint>();
        for (int i = 0; i < fields.Count; i++)
        {
            if (fields[i].Type != "ONAM") continue;
            var d = fields[i].Data;
            var kept = new MemoryStream(d.Length);
            for (int j = 0; j + 4 <= d.Length; j += 4)
            {
                var v = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(j));
                if (gone(v)) taken.Add(v);
                else kept.Write(d, j, 4);
            }
            if (d.Length % 4 != 0) kept.Write(d, d.Length - d.Length % 4, d.Length % 4);   // a stray tail stays as found
            if (kept.Length == d.Length) continue;
            if (kept.Length == 0) { fields.RemoveAt(i); i--; }
            else fields[i] = ("ONAM", kept.ToArray());
        }
        return taken;
    }

    /// <summary>A header record with these fields in place of its own.</summary>
    internal static byte[] PackHeader(byte[] header, List<(string Type, byte[] Data)> fields)
    {
        var body = PluginEdit.PackFields(fields);
        var packed = new byte[24 + body.Length];
        header.AsSpan(0, 24).CopyTo(packed);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(packed.AsSpan(4), (uint)body.Length);
        body.CopyTo(packed, 24);
        return packed;
    }

    /// <summary>How many interior cells a plugin holds (what INCC counts).</summary>
    internal static int Interiors(RawFile f)
    {
        int n = 0;
        var walker = new RawWalker(f, deep: false, (_, _, _) => { });
        walker.OnRecord = r => { if (r.Sig == "CELL" && walker.CurrentGroupType == 3) n++; };
        walker.Walk();
        return n;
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
    internal static Func<string, Style> Styles(MasterSet masters)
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
