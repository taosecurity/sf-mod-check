// `sf-mod-check clean` (0.34.0), plan step B2: the proofs. Design: NOTES.md "## 0.34.0 (unreleased): clean
// (2026-12-14)" > "### Design" > "(f)" > "Proofs". A cleaned plugin is written to a temporary file and kept only when all
// three proofs pass, as edit's are:
//   diff  - edit's DiffProof with clean's allowance: the records gone are exactly those the fixes removed, and each is
//           re-proved from the input's bytes by a second reader (DiffFields.Differ, the diff command's comparer, against
//           the winning master version, not Overrides.FindItms); the header changes only in HEDR's count and next ID,
//           the ONAM entries of removed records and the masters fix 3 dropped; everything else is byte-identical, or
//           field-identical with only the renumbering a dropped master causes. Fix 2's undeleted refs are re-proved against their master version (ReproveUndeleted).
//   gap   - no gap error or warning the input doesn't have (edit's GapProof).
//   check - no check ERROR the input doesn't have, no ITM left (unless the cap was reached or one couldn't be placed),
//           and no new WARNING of the ids and header kinds (the next ID); each deleted count drops by exactly what was fixed.
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

/// <summary>What the fixes say they did, as the proofs check it: the diff allowance, the renumbering of fix 3 (to match
/// the input's gap and check messages to the output's) and whether ITMs may be left.</summary>
public sealed class CleanClaims
{
    public required DiffAllowance Diff { get; init; }
    public Func<uint, uint>? Remap { get; init; }
    /// <summary>The ITM passes reached their cap, or an ITM couldn't be placed in the raw file: check may still find ITMs.</summary>
    public bool ItmsMayRemain { get; init; }
    /// <summary>By record type, how many deleted records the fixes took away (undeleted by fix 2, or removed as an ITM):
    /// check's deleted count of each type must drop by exactly this.</summary>
    public Dictionary<string, int> DeletedDrop { get; init; } = new(StringComparer.Ordinal);
    /// <summary>The undeleted refs' FormIDs as the new file stores them (after fix 3's renumbering): gap's warning that
    /// one lacks XTEL, and only XTEL, is fix 2's intended loss (xEdit removes the teleport too).</summary>
    public HashSet<uint> UndeletedStored { get; init; } = [];

    static readonly System.Text.RegularExpressions.Regex LacksXtel = new(@"^[A-Z0-9_]{4} ([0-9A-F]{8}) \(.*\): fields the master has but this plugin lacks: XTEL$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Whether a new gap warning is fix 2's intended loss (an undeleted ref that lacks only XTEL).</summary>
    public bool IntendedGap(string warning) =>
        LacksXtel.Match(warning) is { Success: true } m && UndeletedStored.Contains(Convert.ToUInt32(m.Groups[1].Value, 16));
}

/// <summary>One plugin's proofs: each result, and whether the file was kept (moved to keepAt).</summary>
public sealed class CleanProofOutcome
{
    public List<ProofResult> Proof { get; } = [];
    public bool Kept { get; set; }
    public ProofResult? Failed => Proof.FirstOrDefault(p => !p.Passed);
}

public static class CleanProof
{
    const int CompressedFlag = 0x40000;

    /// <summary>The claims of fixes 1 to 4 on the plugin at inFull (what is read: the mirror copy for an input in Data).
    /// udr is fix 2's result (null: fix 2 didn't run). masters must stay open until the proofs have run (the re-proofs
    /// read them).</summary>
    public static CleanClaims Claims(string inFull, ItmPasses itm, MasterFix mast, MasterSet masters, UdrFix? udr = null)
    {
        var self = ModKey.FromFileName(Path.GetFileName(inFull));
        RecKey Key(string text) => FormKey.TryFactory(text, out var fk) ? DiffFields.KeyOf(fk, self)
            : throw new InvalidOperationException($"clean: a fix gave a FormKey that doesn't read back: {text}");
        var allow = new DiffAllowance
        {
            HeaderCounts = true, Word = "fix",
            Reprove = keys => ReproveItms(inFull, keys, masters),
            ReproveChanged = udr == null ? null : (keys, outPath, outIx) => ReproveUndeleted(inFull, outPath, outIx, keys, masters),
        };
        var drop = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in itm.Removed)
        {
            allow.Removed[Key(r.FormKey)] = "ITM";
            if (r.Deleted) drop[r.Sig] = drop.GetValueOrDefault(r.Sig) + 1;
        }
        foreach (var u in udr?.Undeleted ?? [])
        {
            allow.Changed[Key(u.FormKey)] = "undeleted";
            drop[u.Sig] = drop.GetValueOrDefault(u.Sig) + 1;
        }
        foreach (var a in udr?.OnamAdded ?? []) allow.OnamAdded.Add(Key(a));
        foreach (var m in mast.Dropped) allow.MastersRemoved.Add(m);
        return new CleanClaims
        {
            Diff = allow, Remap = mast.Remap, ItmsMayRemain = itm.MoreRemain || itm.Unplaced.Count > 0, DeletedDrop = drop,
            UndeletedStored = (udr?.Undeleted ?? []).Select(u => mast.Remap?.Invoke(u.StoredId) ?? u.StoredId).ToHashSet(),
        };
    }

    const uint DeletedFlag = 0x20;

    /// <summary>The second reader for fix 2 (NOTES "(f)" > Proofs > Changed): each undeleted ref is read from the input
    /// (it must be deleted there) and from the new file with Mutagen, and compared with its master version (the first
    /// version among the masters, winner first, of its cell that holds it and isn't deleted):
    ///   flags   - the input's, Deleted cleared and Initially Disabled set (Compressed aside);
    ///   fields  - the only fields that differ from the master version are the record flags, EnableParent, the teleport
    ///             and the position; the enable parent is the player with "opposite of parent" only, no teleport is left,
    ///             X, Y and the rotation are the master's, and Z is -30000 (a temporary ref) or the master's (persistent);
    ///   raw     - the stored body is the master version's field for field and byte for byte, apart from XESP (flags 1),
    ///             XTEL (gone) and DATA's Z.
    /// Returns the first problem, or null.</summary>
    public static string? ReproveUndeleted(string inFull, string outPath, RecordIndex outIx, IReadOnlyDictionary<RecKey, string> keys, MasterSet masters)
    {
        var name = Path.GetFileName(inFull);
        var wanted = keys.Where(k => k.Value == "undeleted").Select(k => k.Key).ToHashSet();
        if (wanted.FirstOrDefault(k => k.Own) is { File: not null } own) return $"{own.Show(name)} was undeleted, but it is the plugin's own record";
        using var inMod = masters.OpenPlugin(inFull);
        using var outMod = masters.OpenPlugin(outPath);
        var self = inMod.ModKey;
        Dictionary<RecKey, IMajorRecordGetter> Find(IStarfieldModGetter mod)
        {
            var d = new Dictionary<RecKey, IMajorRecordGetter>();
            foreach (var r in mod.EnumerateMajorRecords())
                if (wanted.Contains(DiffFields.KeyOf(r.FormKey, mod.ModKey))) d.TryAdd(DiffFields.KeyOf(r.FormKey, mod.ModKey), r);
            return d;
        }
        var ins = Find(inMod);
        var outs = Find(outMod);
        var parentCell = new Dictionary<FormKey, FormKey>();
        foreach (var cell in outMod.EnumerateMajorRecords<ICellGetter>())
            foreach (var child in cell.EnumerateMajorRecords())
                if (child.FormKey != cell.FormKey) parentCell.TryAdd(child.FormKey, cell.FormKey);
        var masterNames = inMod.ModHeader.MasterReferences.Select(m => m.Master.FileName.String).ToList();
        FormKey? player = masterNames.Any(m => m.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase)) ? new FormKey(ModKey.FromFileName("Starfield.esm"), SfModCheck.Clean.PlayerLocal) : null;
        var outBytes = File.ReadAllBytes(outPath);

        // the master versions, and which master each comes from (for the raw compare)
        var versions = new Dictionary<RecKey, (IMajorRecordGetter Rec, string Master)>();
        foreach (var key in wanted.OrderBy(k => k.File, StringComparer.Ordinal).ThenBy(k => k.Local))
        {
            if (!ins.TryGetValue(key, out var inRec)) return $"{key.Show(name)} was undeleted, but Mutagen doesn't find it in the input";
            var shown = $"{inRec.Registration.ClassType.Name} [{key.Show(name)}]";
            if ((inRec.MajorRecordFlagsRaw & DeletedFlag) == 0) return $"{shown} was undeleted, but it isn't deleted in the input";
            if (!outs.TryGetValue(key, out var outRec)) return $"{shown} was undeleted, but Mutagen doesn't find it in the new file";
            if (!parentCell.TryGetValue(outRec.FormKey, out var ck)) return $"{shown} was undeleted, but it isn't in a cell";
            var mv = masters.LinkCache.ResolveAllSimpleContexts<ICellGetter>(ck)
                .Select(c => (Cell: c.Record, Master: c.ModKey.FileName.String))
                .Select(c => (Rec: c.Cell.EnumerateMajorRecords().FirstOrDefault(x => x.FormKey == outRec.FormKey && !x.IsDeleted), c.Master))
                .FirstOrDefault(x => x.Rec != null);
            if (mv.Rec == null) return $"{shown} was undeleted, but no master holds a version of it that isn't deleted";
            versions[key] = (mv.Rec, mv.Master);
            if (mv.Rec.GetType() != outRec.GetType()) return $"{shown} was undeleted, but its master version is another type";

            // flags
            const int compressed = 0x40000;
            var wantFlags = (inRec.MajorRecordFlagsRaw & ~(int)DeletedFlag) | (int)SfModCheck.Clean.DisabledFlag;
            if ((outRec.MajorRecordFlagsRaw & ~compressed) != (wantFlags & ~compressed))
                return $"{shown} was undeleted, but its record flags are {outRec.MajorRecordFlagsRaw:X8}, not the input's {inRec.MajorRecordFlagsRaw:X8} with Deleted cleared and Initially Disabled set";
            bool persistent = (inRec.MajorRecordFlagsRaw & (int)SfModCheck.Clean.PersistentFlag) != 0;

            // fields
            var differ = DiffFields.Differ(outRec, mv.Rec).Where(f => !UndeleteFields.Contains(f)).ToList();
            if (differ.Count > 0) return $"{shown} was undeleted, but it differs from its version in {mv.Master} in {string.Join(", ", differ)}";
            if (Placed(outRec) is not { } o || Placed(mv.Rec) is not { } m) return $"{shown} was undeleted, but it isn't a placed reference";
            if (o.EnableParent is not { } ep || ep.Flags != EnableParent.Flag.SetEnableStateToOppositeOfParent
                || (player is { } p ? ep.Reference.FormKey != p : ep.Reference.FormKey.ID != SfModCheck.Clean.PlayerLocal))
                return $"{shown} was undeleted, but its enable parent isn't the player with \"opposite of parent\" only";
            if (outRec is IPlacedObjectGetter po && po.TeleportDestination != null) return $"{shown} was undeleted, but it keeps its teleport";
            if (o.Position.X != m.Position.X || o.Position.Y != m.Position.Y || o.Rotation != m.Rotation)
                return $"{shown} was undeleted, but its position or rotation isn't its master version's";
            if (persistent ? o.Position.Z != m.Position.Z : o.Position.Z != SfModCheck.Clean.HiddenZ)
                return $"{shown} was undeleted, but its Z is {o.Position.Z}, not {(persistent ? $"its master version's {m.Position.Z} (it is persistent)" : SfModCheck.Clean.HiddenZ)}";
        }

        // raw: the stored bodies, against each master's own stored version
        foreach (var group in versions.GroupBy(v => v.Value.Master, StringComparer.OrdinalIgnoreCase))
        {
            var bodies = MasterBodies(group.Key, group.Select(g => g.Key).ToHashSet(), masters);
            foreach (var (key, _) in group)
            {
                var shown = $"{outIx.Records[key].Sig} [{key.Show(name)}]";
                if (!bodies.TryGetValue(key, out var mb)) return $"{shown} was undeleted, but its version in {group.Key} can't be read raw";
                var info = outIx.Records[key];
                var stored = outBytes.AsSpan((int)info.Offset + 24, (int)BitConverter.ToUInt32(outBytes, (int)info.Offset + 4));
                var ob = (info.Flags & Flags.Compressed) == 0 ? stored.ToArray() : Subrecords.Decompress(stored, out _);
                if (ob == null) return $"{shown} was undeleted, but its body doesn't unpack";
                if (RawUndeleteProblem(ob, mb, (info.Flags & SfModCheck.Clean.PersistentFlag) != 0) is { } why) return $"{shown} was undeleted, but {why} (against {group.Key})";
            }
        }
        Log.Write($"clean: proof diff: {versions.Count} undeleted ref(s) re-proved against their master version");
        return null;
    }

    /// <summary>The fields an undeleted ref may differ in from its master version (checked one by one after).</summary>
    static readonly HashSet<string> UndeleteFields = new(StringComparer.Ordinal) { "MajorRecordFlagsRaw", "EnableParent", "TeleportDestination", "Position" };

    sealed record PlacedParts(IEnableParentGetter? EnableParent, Noggog.P3Float Position, Noggog.P3Float Rotation);

    static PlacedParts? Placed(IMajorRecordGetter r) => r switch
    {
        IPlacedObjectGetter o => new(o.EnableParent, o.Position, o.Rotation),
        IPlacedNpcGetter n => new(n.EnableParent, n.Position, n.Rotation),
        IAPlacedTrapGetter t => new(t.EnableParent, t.Position, t.Rotation),
        _ => null,
    };

    /// <summary>The wanted records' unpacked bodies in one master, read raw (keys as the plugin has them).</summary>
    static Dictionary<RecKey, byte[]> MasterBodies(string master, HashSet<RecKey> wanted, MasterSet masters)
    {
        var found = new Dictionary<RecKey, byte[]>();
        if (masters.Locate(master) is not { } path || RawHeader.Read(path) is not { } head) return found;
        Style StyleOf(string f) => f.Equals(master, StringComparison.OrdinalIgnoreCase) ? head.Style : masters.Locate(f) is { } p && RawHeader.Read(p) is { } h ? h.Style : Style.Full;
        var styles = head.Masters.ToDictionary(m => m, StyleOf, StringComparer.OrdinalIgnoreCase);
        var ids = new IdMap(master, head.Style, head.Masters.Select(m => (m, styles[m])));
        using var mf = new RawFile(path);
        new RawWalker(mf, deep: false, (_, _, _) => { })
        {
            OnRecord = rec =>
            {
                if ((rec.Flags & DeletedFlag) != 0) return;
                var d = ids.Decode(rec.FormId);
                if (d.File == null) return;
                var key = new RecKey(d.File.ToLowerInvariant(), IdMap.Mask(d.Local, d.File == master ? head.Style : styles[d.File]));
                if (!wanted.Contains(key) || found.ContainsKey(key)) return;
                var stored = mf.Span(rec.Offset + 24, (int)rec.Size);
                if (((rec.Flags & Flags.Compressed) == 0 ? stored.ToArray() : Subrecords.Decompress(stored, out _)) is { } b) found[key] = b;
            },
        }.Walk();
        return found;
    }

    /// <summary>The raw rule for an undeleted ref: its fields are the master version's in the same order and byte for
    /// byte, except that XTEL is gone, XESP is there once (the master's bytes or 8 new ones, with flags 1) and DATA's Z
    /// (bytes 8 to 12) is -30000 for a temporary ref.</summary>
    internal static string? RawUndeleteProblem(byte[] outBody, byte[] masterBody, bool persistent)
    {
        var a = Subrecords.Parse(masterBody, out var pa);
        var b = Subrecords.Parse(outBody, out var pb);
        if (pa != null || pb != null) return $"its fields can't be read ({pa ?? pb})";
        if (b.Any(f => f.Type == "XTEL")) return "it keeps XTEL";
        var bx = b.Where(f => f.Type == "XESP").ToList();
        if (bx.Count != 1) return $"it has {bx.Count} XESP fields, not 1";
        var ax = a.FirstOrDefault(f => f.Type == "XESP").Data;
        var x = bx[0].Data;
        if (x.Length != (ax?.Length ?? 8) || x.Length < 5 || x[4] != 1) return "its XESP isn't the master's with flags 1 (or a new 8-byte one)";
        if (!x.AsSpan(5).SequenceEqual(ax is { } m ? m.AsSpan(5) : new byte[x.Length - 5])) return "its XESP's unused bytes changed";
        var ra = a.Where(f => f.Type is not ("XESP" or "XTEL")).ToList();
        var rb = b.Where(f => f.Type != "XESP").ToList();
        if (ra.Count != rb.Count) return $"it has {rb.Count} other fields, its master version {ra.Count}";
        for (int i = 0; i < ra.Count; i++)
        {
            if (ra[i].Type != rb[i].Type) return $"field {i + 1} is {rb[i].Type}, its master version's {ra[i].Type}";
            if (ra[i].Type == "DATA" && !persistent && ra[i].Data.Length >= 12 && rb[i].Data.Length == ra[i].Data.Length)
            {
                if (!ra[i].Data.AsSpan(0, 8).SequenceEqual(rb[i].Data.AsSpan(0, 8)) || !ra[i].Data.AsSpan(12).SequenceEqual(rb[i].Data.AsSpan(12)))
                    return "its DATA changed in more than Z";
                if (System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(rb[i].Data.AsSpan(8)) != SfModCheck.Clean.HiddenZ) return "its DATA's Z isn't -30000";
                continue;
            }
            if (!ra[i].Data.AsSpan().SequenceEqual(rb[i].Data)) return $"its {ra[i].Type} field changed";
        }
        return null;
    }

    /// <summary>The second reader for the removed ITMs: each record is read from the input with Mutagen and compared,
    /// field by field with the diff command's comparer (DiffFields.Differ, padding left out), with the winning version
    /// among the masters (for a record inside a cell, the first master version of its cell that holds it). Returns the
    /// first record that isn't identical, or null when all are.</summary>
    public static string? ReproveItms(string inFull, IReadOnlyDictionary<RecKey, string> keys, MasterSet masters)
    {
        var name = Path.GetFileName(inFull);
        using var mod = masters.OpenPlugin(inFull);
        var self = mod.ModKey;
        var wanted = keys.Where(k => k.Value == "ITM").Select(k => k.Key).ToHashSet();
        if (wanted.FirstOrDefault(k => k.Own) is { File: not null } own) return $"{own.Show(name)} was removed as an ITM, but it is the plugin's own record";
        var found = new Dictionary<RecKey, IMajorRecordGetter>();
        foreach (var r in mod.EnumerateMajorRecords())
            if (wanted.Contains(DiffFields.KeyOf(r.FormKey, self))) found.TryAdd(DiffFields.KeyOf(r.FormKey, self), r);
        var parentCell = new Dictionary<FormKey, FormKey>();
        foreach (var cell in mod.EnumerateMajorRecords<ICellGetter>())
            foreach (var child in cell.EnumerateMajorRecords())
                if (child.FormKey != cell.FormKey) parentCell.TryAdd(child.FormKey, cell.FormKey);
        var cells = new Dictionary<FormKey, List<ICellGetter>>();
        List<ICellGetter> CellVersions(FormKey k)
        {
            if (!cells.TryGetValue(k, out var l)) cells[k] = l = masters.LinkCache.ResolveAll<ICellGetter>(k).ToList();
            return l;
        }
        int compared = 0;
        foreach (var key in wanted.OrderBy(k => k.File, StringComparer.Ordinal).ThenBy(k => k.Local))
        {
            if (!found.TryGetValue(key, out var rec)) return $"{key.Show(name)} was removed as an ITM, but Mutagen doesn't find it in the input";
            var shown = $"{rec.Registration.ClassType.Name} {(rec.EditorID is { Length: > 0 } e ? SafeText.OneLine(e) + " " : "")}[{key.Show(name)}]";
            IMajorRecordGetter? orig;
            if (parentCell.TryGetValue(rec.FormKey, out var ck))
                orig = CellVersions(ck).Select(c => c.EnumerateMajorRecords().FirstOrDefault(x => x.FormKey == rec.FormKey)).FirstOrDefault(x => x != null);
            else if (rec is ICellGetter) orig = CellVersions(rec.FormKey).FirstOrDefault();
            else orig = masters.LinkCache.TryResolve(rec.FormKey, rec.Registration.GetterType, out var o) ? o : null;
            if (orig == null) return $"{shown} was removed as an ITM, but no master holds a version of it to compare with";
            if (orig.GetType() != rec.GetType()) return $"{shown} was removed as an ITM, but its master version is another type";
            if ((rec.MajorRecordFlagsRaw & ~CompressedFlag) != (orig.MajorRecordFlagsRaw & ~CompressedFlag))
                return $"{shown} was removed as an ITM, but its record flags differ from its master version's ({rec.MajorRecordFlagsRaw:X8} and {orig.MajorRecordFlagsRaw:X8})";
            var differ = DiffFields.Differ(rec, orig);
            if (differ.Count > 0) return $"{shown} was removed as an ITM, but it differs from its master version in {string.Join(", ", differ)}";
            compared++;
        }
        Log.Write($"clean: proof diff: {compared} removed ITM(s) re-proved identical to their master version");
        return null;
    }

    /// <summary>Writes the cleaned bytes to a temporary file under the plugin's own name, runs the three proofs and, when
    /// all pass and keepAt is given, moves the file there (keepAt must not exist). keepAt null (--preview) proves and
    /// keeps nothing. inFull is the input as read (dataIsOwnFolder and the mirror as edit has them). Throws
    /// EditRefusedException when the input's side of the proofs can't run (a master not found); nothing is written then.</summary>
    public static CleanProofOutcome Prove(string inFull, byte[] output, CleanClaims claims, string dataDir, IReadOnlyList<string> mastersDirs, bool dataIsOwnFolder, string? keepAt)
    {
        var name = Path.GetFileName(inFull);
        var pluginDir = dataIsOwnFolder ? dataDir : DataFolder.Plugins(dataDir);
        var dirs = EditProof.MasterDirs(inFull, mastersDirs, pluginDir);
        var find = EditProof.MasterFinder(dirs);
        var masterOnly = mastersDirs.Count > 0 ? mastersDirs.Select(Path.GetFullPath).ToList() : [Path.GetDirectoryName(inFull)!];

        // the input's side of gap and check first: if they can't run, nothing is written
        GapCheck.Result gapIn;
        try { gapIn = GapCheck.Check(inFull, dirs); }
        catch (GapCheck.MasterNotFoundException e)
        {
            throw new EditRefusedException($"The proof can't run: {e.Message}.", "Give the folder that holds it with --masters-dir, or --data for the game's Data folder.");
        }
        var checkIn = Check(inFull, dataDir, masterOnly, dataIsOwnFolder);

        var written = EditProof.CorruptForTest?.Invoke((byte[])output.Clone()) ?? output;
        var outcome = new CleanProofOutcome();
        var tmp = PluginEdit.WriteTemp(keepAt ?? Path.Combine(Path.GetTempPath(), name), name, written);
        try
        {
            outcome.Proof.Add(EditProof.Guard("diff", () => EditProof.DiffProof(inFull, tmp, claims.Diff, find)));
            outcome.Proof.Add(EditProof.Guard("gap", () => EditProof.GapProof(gapIn, tmp, dirs, name, name, claims.Remap, claims.IntendedGap)));
            outcome.Proof.Add(EditProof.Guard("check", () => CheckProof(checkIn, tmp, dataDir, dataIsOwnFolder, masterOnly, name, claims)));
            foreach (var p in outcome.Proof) Log.Write($"clean: proof {p.Name}: {(p.Passed ? "passed" : "FAILED")}: {p.Reason}");
            if (outcome.Failed == null && keepAt != null)
            {
                File.Move(tmp, keepAt, overwrite: false);
                outcome.Kept = true;
                Log.Write($"clean: kept {keepAt}");
            }
        }
        finally
        {
            PluginEdit.DeleteTemp(tmp);   // after a move only the empty folder is left
        }
        return outcome;
    }

    static Result Check(string plugin, string dataDir, List<string> mastersDirs, bool own) =>
        Checker.Run(new Options { Plugin = plugin, DataDir = dataDir, DataIsOwnFolder = own, MastersDirs = mastersDirs, NoAssets = true, MaxPerCheck = int.MaxValue });

    static readonly System.Text.RegularExpressions.Regex DeletedLine = new(@"^(\d+) deleted ([A-Z0-9_]{4}) record\(s\)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>check's deleted records by type (its "records" WARNING, one per type).</summary>
    static Dictionary<string, int> DeletedCounts(Result r)
    {
        var d = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var f in r.Findings.Where(f => f.Check == "records"))
            if (DeletedLine.Match(f.Text) is { Success: true } m) d[m.Groups[2].Value] = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        return d;
    }

    /// <summary>The kinds of WARNING that cleaning must not add: FormIDs and the header (the next ID among them).</summary>
    static readonly HashSet<string> WatchedWarnings = new(StringComparer.Ordinal) { "ids", "header" };

    static ProofResult CheckProof(Result before, string tmp, string dataDir, bool own, List<string> mastersDirs, string name, CleanClaims claims)
    {
        var after = Check(tmp, dataDir, mastersDirs, own);
        static string Text(Finding f) => f.Severity + " " + f.Check + ": " + f.Text;
        var watched = before.Findings.Where(f => f.Severity == "ERROR" || f.Severity == "WARNING" && WatchedWarnings.Contains(f.Check)).Select(Text).ToList();
        var known = EditProof.KnownIn(watched, name, name, claims.Remap);
        foreach (var f in after.Findings)
        {
            if (f.Severity == "ERROR" && !known(Text(f))) return new("check", false, $"a new check ERROR: {SafeText.OneLine(f.Check + ": " + f.Text)}");
            if (f.Severity == "WARNING" && WatchedWarnings.Contains(f.Check) && !known(Text(f)))
                return new("check", false, $"a new check WARNING ({f.Check}): {SafeText.OneLine(f.Text)}");
        }
        // each deleted count drops by exactly what the fixes took away (undeleted, or removed as an ITM)
        var was = DeletedCounts(before);
        var now = DeletedCounts(after);
        foreach (var sig in was.Keys.Union(now.Keys).Union(claims.DeletedDrop.Keys).Order(StringComparer.Ordinal))
        {
            int b = was.GetValueOrDefault(sig), a = now.GetValueOrDefault(sig), fixedN = claims.DeletedDrop.GetValueOrDefault(sig);
            if (a != b - fixedN)
                return new("check", false, $"check counts {a} deleted {sig} record(s) in the new file, but {b - fixedN} were to be left ({b} in the input, {fixedN} fixed)");
        }
        if (after.Itms > 0 && !claims.ItmsMayRemain)
            return new("check", false, $"check still finds {after.Itms} ITM{(after.Itms == 1 ? "" : "s")} in the new file");
        return new("check", true, $"no new ERROR or ids/header WARNING ({after.Errors} error(s) in all, each in the input too); {after.Itms} ITM(s) left, {before.Itms} in the input");
    }
}
