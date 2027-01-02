// `sf-mod-check clean` (0.34.0), plan step B2: the proofs. Design: NOTES.md "## 0.34.0 (unreleased): clean
// (2026-12-14)" > "### Design" > "(f)" > "Proofs". A cleaned plugin is written to a temporary file and kept only when all
// three proofs pass, as edit's are:
//   diff  - edit's DiffProof with clean's allowance: the records gone are exactly those the fixes removed, and each is
//           re-proved from the input's bytes by a second reader (DiffFields.Differ, the diff command's comparer, against
//           the winning master version, not Overrides.FindItms); the header changes only in HEDR's count and next ID,
//           the ONAM and TNAM entries of removed records and the masters fix 3 dropped; everything else is byte-identical, or
//           field-identical with only the renumbering a dropped master causes. Fix 2's undeleted refs are re-proved against their master version (ReproveUndeleted);
//           fixes 5 and 6's restored records (ReproveRestored) and fix 7's near-ITMs (ReproveNoise) by their own second readers.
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
    /// <summary>0.38.0: the FormKeys (as text) of the records the ITM passes couldn't read (ItmPasses.Unreadable). check
    /// reads past a component Mutagen doesn't know, so it may find that one of them is an ITM; clean leaves it and says so.</summary>
    public HashSet<string> LeftUnread { get; init; } = [];
    /// <summary>By record type, how many deleted records the fixes took away (undeleted by fix 2, or removed as an ITM):
    /// check's deleted count of each type must drop by exactly this.</summary>
    public Dictionary<string, int> DeletedDrop { get; init; } = new(StringComparer.Ordinal);
    /// <summary>The undeleted refs' FormIDs as the new file stores them (after fix 3's renumbering): gap's warning that
    /// one lacks XTEL, and only XTEL, is fix 2's intended loss (an undeleted door has no teleport).</summary>
    public HashSet<uint> UndeletedStored { get; init; } = [];

    /// <summary>What check says of each link to a pack-in that an undeleted actor got back from its master's version, if the link names no record. The master
    /// has the same link, so clean didn't break it (0.44.0). Read only when the new file has an ERROR that the input hasn't.</summary>
    public Func<IReadOnlySet<string>> MastersLinks { get; init; } = () => new HashSet<string>();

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
    /// read them). inMasked is the records Mutagen can't read in the input (Clean.UnreadableIn; null: itm.Masked, when
    /// no fix before the ITM passes changed the bytes); itm.Masked is the new file's (B11: each side read with its own).</summary>
    public static CleanClaims Claims(string inFull, ItmPasses itm, MasterFix mast, MasterSet masters, UdrFix? udr = null, RestoreFix? restore = null, NoiseFix? noise = null, IReadOnlySet<(string Sig, uint FormId)>? inMasked = null)
    {
        var self = ModKey.FromFileName(Path.GetFileName(inFull));
        RecKey Key(string text) => FormKey.TryFactory(text, out var fk) ? DiffFields.KeyOf(fk, self)
            : throw new InvalidOperationException($"clean: a fix gave a FormKey that doesn't read back: {text}");
        var inSet = inMasked ?? itm.Masked;
        var allow = new DiffAllowance
        {
            HeaderCounts = true, Word = "fix", Masked = itm.Masked.Count > 0 ? itm.Masked : null, MaskedOld = inSet.Count > 0 ? inSet : null,
            // the records Mutagen can't read stay hidden from the re-proofs' reads too (Clean.MutagenView): the input's
            // in the input, the new file's in the new file
            Reprove = keys => ReproveItms(inFull, keys, masters, inSet) ?? ReproveRestored(inFull, keys, masters, inSet) ?? ReproveNoise(inFull, keys, masters, inSet),
            ReproveChanged = udr == null ? null : (keys, outPath, outIx) => ReproveUndeleted(inFull, outPath, outIx, keys, masters, inSet, itm.Masked),
        };
        var drop = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in itm.Removed)
        {
            allow.Removed[Key(r.FormKey)] = r.MasterDisables ? Restored : "ITM";
            if (r.Deleted) drop[r.Sig] = drop.GetValueOrDefault(r.Sig) + 1;
        }
        foreach (var r in restore?.Restored ?? [])
        {
            allow.Removed[Key(r.FormKey)] = Restored;
            drop[r.Sig] = drop.GetValueOrDefault(r.Sig) + 1;
        }
        foreach (var r in noise?.Removed ?? []) allow.Removed[Key(r.FormKey)] = NearItm;
        foreach (var u in udr?.Undeleted ?? [])
        {
            allow.Changed[Key(u.FormKey)] = "undeleted";
            drop[u.Sig] = drop.GetValueOrDefault(u.Sig) + 1;
        }
        foreach (var a in udr?.OnamAdded ?? []) allow.OnamAdded.Add(Key(a));
        foreach (var m in mast.Dropped) allow.MastersRemoved.Add(m);
        allow.HiddenLinks.UnionWith(mast.HiddenLinks);
        return new CleanClaims
        {
            Diff = allow, Remap = mast.Remap, ItmsMayRemain = itm.MoreRemain || itm.Unplaced.Count > 0, DeletedDrop = drop,
            LeftUnread = itm.Unreadable.Select(u => u.FormKey).ToHashSet(StringComparer.Ordinal),
            MastersLinks = () => (udr?.Undeleted ?? []).Where(u => u.Sig == "ACHR").GroupBy(u => u.Source, StringComparer.OrdinalIgnoreCase)
                .SelectMany(g => g.Select(u => u.FormKey).ToHashSet(StringComparer.OrdinalIgnoreCase) is var actors
                    ? masters.Open(g.Key).EnumerateMajorRecords<IPlacedNpcGetter>().Where(a => actors.Contains(a.FormKey.ToString())) : [])
                .SelectMany(a => HiddenMembers.PackIns(a).Select(l => Checker.ToNothing(a, l.Hidden))).ToHashSet(StringComparer.OrdinalIgnoreCase),
            UndeletedStored = (udr?.Undeleted ?? []).Select(u => mast.Remap?.Invoke(u.StoredId) ?? u.StoredId).ToHashSet(),
        };
    }

    const uint DeletedFlag = 0x20;
    /// <summary>The reason fixes 5 and 6 give a removed record in the allowance.</summary>
    public const string Restored = "deleted record restored";

    /// <summary>The reason fix 7 gives a removed record in the allowance.</summary>
    public const string NearItm = "near-ITM";

    /// <summary>The second reader for fix 7: each near-ITM removed is read from the input with Mutagen (not deleted, not
    /// the plugin's own, in a cell) and compared with its version in the first master version of that cell that holds it,
    /// field by field with the diff command's comparer (DiffFields.Differ, record flags included): the only fields that
    /// may differ are the position and the rotation, and each of their six numbers by under Clean.NoiseThreshold. Returns
    /// the first problem, or null.</summary>
    public static string? ReproveNoise(string inFull, IReadOnlyDictionary<RecKey, string> keys, MasterSet masters, IReadOnlySet<(string Sig, uint FormId)>? masked = null)
    {
        var name = Path.GetFileName(inFull);
        var wanted = keys.Where(k => k.Value == NearItm).Select(k => k.Key).ToHashSet();
        if (wanted.Count == 0) return null;
        if (wanted.FirstOrDefault(k => k.Own) is { File: not null } own) return $"{own.Show(name)} was removed as a near-ITM, but it is the plugin's own record";
        using var view = Clean.OpenView(inFull, masked, masters.ReadParams());
        var mod = view.Mod;
        var self = mod.ModKey;
        var found = new Dictionary<RecKey, (IMajorRecordGetter Rec, FormKey Cell)>();
        foreach (var cell in mod.EnumerateMajorRecords<ICellGetter>())
            foreach (var child in cell.EnumerateMajorRecords())
                if (child.FormKey != cell.FormKey && wanted.Contains(DiffFields.KeyOf(child.FormKey, self))) found.TryAdd(DiffFields.KeyOf(child.FormKey, self), (child, cell.FormKey));
        foreach (var key in wanted.OrderBy(k => k.File, StringComparer.Ordinal).ThenBy(k => k.Local))
        {
            if (!found.TryGetValue(key, out var hit)) return $"{key.Show(name)} was removed as a near-ITM, but Mutagen doesn't find it in a cell of the input";
            var rec = hit.Rec;
            var shown = $"{rec.Registration.ClassType.Name} {(rec.EditorID is { Length: > 0 } e ? SafeText.OneLine(e) + " " : "")}[{key.Show(name)}]";
            if ((rec.MajorRecordFlagsRaw & DeletedFlag) != 0) return $"{shown} was removed as a near-ITM, but it is deleted in the input";
            var orig = masters.LinkCache.ResolveAll<ICellGetter>(hit.Cell).Select(c => c.EnumerateMajorRecords().FirstOrDefault(x => x.FormKey == rec.FormKey)).FirstOrDefault(x => x != null);
            if (orig == null) return $"{shown} was removed as a near-ITM, but no master version of its cell holds it";
            if ((orig.MajorRecordFlagsRaw & DeletedFlag) != 0) return $"{shown} was removed as a near-ITM, but its master version is deleted";
            var differ = DiffFields.Differ(rec, orig, DeepCompare.DiffWithMaster);
            var other = differ.Where(f => f is not ("Position" or "Rotation")).ToList();
            if (other.Count > 0) return $"{shown} was removed as a near-ITM, but it differs from its master version in {string.Join(", ", other)}";
            if (Placed(rec) is not { } a || Placed(orig) is not { } b) return $"{shown} was removed as a near-ITM, but it isn't a placed reference";
            double[] da = [a.Position.X, a.Position.Y, a.Position.Z, a.Rotation.X, a.Rotation.Y, a.Rotation.Z];
            double[] db = [b.Position.X, b.Position.Y, b.Position.Z, b.Rotation.X, b.Rotation.Y, b.Rotation.Z];
            for (int i = 0; i < 6; i++)
                if (!(Math.Abs(da[i] - db[i]) < SfModCheck.Clean.NoiseThreshold))
                    return $"{shown} was removed as a near-ITM, but its {(i < 3 ? "position" : "rotation")} {"XYZ"[i % 3]} differs from its master version's by {Math.Abs(da[i] - db[i]):G6}, not under {SfModCheck.Clean.NoiseThreshold}";
        }
        Log.Write($"clean: proof diff: {wanted.Count} removed near-ITM(s) re-proved: only position or rotation differ, each by under {SfModCheck.Clean.NoiseThreshold}");
        return null;
    }

    /// <summary>The second reader for fixes 5 and 6: each record removed so its master version comes back is read from
    /// the input with Mutagen (it must be deleted there and not the plugin's own), and its winning version among the
    /// masters (for a record inside a cell, the first master version of its cell that holds it) must exist, be the same
    /// type and not be deleted. Returns the first problem, or null.</summary>
    public static string? ReproveRestored(string inFull, IReadOnlyDictionary<RecKey, string> keys, MasterSet masters, IReadOnlySet<(string Sig, uint FormId)>? masked = null)
    {
        var name = Path.GetFileName(inFull);
        var wanted = keys.Where(k => k.Value == Restored).Select(k => k.Key).ToHashSet();
        if (wanted.Count == 0) return null;
        if (wanted.FirstOrDefault(k => k.Own) is { File: not null } own) return $"{own.Show(name)} was removed to restore its master version, but it is the plugin's own record";
        using var view = Clean.OpenView(inFull, masked, masters.ReadParams());
        var mod = view.Mod;
        var self = mod.ModKey;
        var found = new Dictionary<RecKey, IMajorRecordGetter>();
        var parentCell = new Dictionary<FormKey, FormKey>();
        foreach (var r in mod.EnumerateMajorRecords())
            if (wanted.Contains(DiffFields.KeyOf(r.FormKey, self))) found.TryAdd(DiffFields.KeyOf(r.FormKey, self), r);
        foreach (var cell in mod.EnumerateMajorRecords<ICellGetter>())
            foreach (var child in cell.EnumerateMajorRecords())
                if (child.FormKey != cell.FormKey) parentCell.TryAdd(child.FormKey, cell.FormKey);
        foreach (var key in wanted.OrderBy(k => k.File, StringComparer.Ordinal).ThenBy(k => k.Local))
        {
            if (!found.TryGetValue(key, out var rec)) return $"{key.Show(name)} was removed to restore its master version, but Mutagen doesn't find it in the input";
            var shown = $"{rec.Registration.ClassType.Name} [{key.Show(name)}]";
            if ((rec.MajorRecordFlagsRaw & DeletedFlag) == 0) return $"{shown} was removed to restore its master version, but it isn't deleted in the input";
            IMajorRecordGetter? orig = parentCell.TryGetValue(rec.FormKey, out var ck)
                ? masters.LinkCache.ResolveAll<ICellGetter>(ck).Select(c => c.EnumerateMajorRecords().FirstOrDefault(x => x.FormKey == rec.FormKey)).FirstOrDefault(x => x != null)
                : masters.LinkCache.TryResolve(rec.FormKey, rec.Registration.GetterType, out var o) ? o : null;
            if (orig == null) return $"{shown} was removed to restore its master version, but no master holds a version of it";
            if (orig.GetType() != rec.GetType()) return $"{shown} was removed to restore its master version, but that version is another type";
            if ((orig.MajorRecordFlagsRaw & DeletedFlag) != 0) return $"{shown} was removed to restore its master version, but that version is deleted too";
        }
        Log.Write($"clean: proof diff: {wanted.Count} restored record(s) re-proved deleted in the input and not deleted in their winning master version");
        return null;
    }

    /// <summary>The second reader for fix 2 (NOTES "(f)" > Proofs > Changed): each undeleted ref is read from the input
    /// (it must be deleted there) and from the new file with Mutagen, and compared with its master version (the first
    /// version among the masters, winner first, of its cell that holds it and isn't deleted):
    ///   flags   - the input's, Deleted cleared and Initially Disabled set (Compressed aside);
    ///   fields  - the only fields that differ from the master version are the record flags, EnableParent, the teleport
    ///             and the position; the enable parent is the player with "opposite of parent" only, no teleport is left,
    ///             X, Y and the rotation are the master's, and Z is -30000 (a temporary ref) or the master's (persistent);
    ///   raw     - the stored body is the master version's field for field and byte for byte, apart from XESP (flags 1),
    ///             XTEL (gone) and DATA's Z.
    /// masked hides the records Mutagen can't read in the input, outMasked those in the new file (B11: an input stub
    /// fix 2 rebuilds can be unreadable; its hidden copy keeps its record flags, all the input side is read for).
    /// Returns the first problem, or null.</summary>
    public static string? ReproveUndeleted(string inFull, string outPath, RecordIndex outIx, IReadOnlyDictionary<RecKey, string> keys, MasterSet masters, IReadOnlySet<(string Sig, uint FormId)>? masked = null, IReadOnlySet<(string Sig, uint FormId)>? outMasked = null)
    {
        var name = Path.GetFileName(inFull);
        var wanted = keys.Where(k => k.Value == "undeleted").Select(k => k.Key).ToHashSet();
        if (wanted.FirstOrDefault(k => k.Own) is { File: not null } own) return $"{own.Show(name)} was undeleted, but it is the plugin's own record";
        using var inView = Clean.OpenView(inFull, masked, masters.ReadParams());
        using var outView = Clean.OpenView(outPath, outMasked, masters.ReadParams());
        var (inMod, outMod) = (inView.Mod, outView.Mod);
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
        // always Starfield.esm's player: fix 2 undeletes nothing in a plugin without Starfield.esm (B11), so a ref whose
        // parent reads as another file's 000014 fails here
        var player = new FormKey(ModKey.FromFileName("Starfield.esm"), SfModCheck.Clean.PlayerLocal);
        var outBytes = File.ReadAllBytes(outPath);

        // the master versions, and which master each comes from (for the raw compare)
        var versions = new Dictionary<RecKey, (IMajorRecordGetter Rec, string Master)>();
        (IMajorRecordGetter? Rec, string Master) InCell(FormKey cell, FormKey rec) =>
            masters.LinkCache.ResolveAllSimpleContexts<ICellGetter>(cell)
                .Select(c => (Cell: c.Record, Master: c.ModKey.FileName.String))
                .Select(c => (Rec: c.Cell.EnumerateMajorRecords().FirstOrDefault(x => x.FormKey == rec && !x.IsDeleted), c.Master))
                .FirstOrDefault(x => x.Rec != null);
        Dictionary<RecKey, FormKey>? elsewhere = null;
        int moved = 0;
        foreach (var key in wanted.OrderBy(k => k.File, StringComparer.Ordinal).ThenBy(k => k.Local))
        {
            if (!ins.TryGetValue(key, out var inRec)) return $"{key.Show(name)} was undeleted, but Mutagen doesn't find it in the input";
            var shown = $"{inRec.Registration.ClassType.Name} [{key.Show(name)}]";
            if ((inRec.MajorRecordFlagsRaw & DeletedFlag) == 0) return $"{shown} was undeleted, but it isn't deleted in the input";
            if (!outs.TryGetValue(key, out var outRec)) return $"{shown} was undeleted, but Mutagen doesn't find it in the new file";
            if (!parentCell.TryGetValue(outRec.FormKey, out var ck)) return $"{shown} was undeleted, but it isn't in a cell";
            var mv = InCell(ck, outRec.FormKey);
            if (mv.Rec == null)
            {
                // the plugin's copy sits in another cell than the master versions (the mod moved it before deleting it,
                // and fix 2 left it there: a persistent or interior ref, or a grid cell the plugin doesn't hold): the
                // cell the masters hold it in, found raw
                elsewhere ??= MasterCells(wanted, masterNames, masters);
                if (elsewhere.TryGetValue(key, out var mc) && mc != ck) { mv = InCell(mc, outRec.FormKey); moved++; }
            }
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
            var differ = DiffFields.Differ(outRec, mv.Rec, DeepCompare.DiffWithMaster).Where(f => !UndeleteFields.Contains(f) && !ReadRaw.Contains(f)).ToList();
            if (differ.Count > 0) return $"{shown} was undeleted, but it differs from its version in {mv.Master} in {string.Join(", ", differ.Select(f => Misread.NameOf(outRec.GetType(), f)))}";
            if (Placed(outRec) is not { } o || Placed(mv.Rec) is not { } m) return $"{shown} was undeleted, but it isn't a placed reference";
            if (o.EnableParent is not { } ep || ep.Flags != EnableParent.Flag.SetEnableStateToOppositeOfParent
                || ep.Reference.FormKey != player)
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
            var recode = Recode(outPath, group.Key, masters);   // the new file's master list (fix 3 may have dropped one)
            foreach (var (key, _) in group)
            {
                var shown = $"{outIx.Records[key].Sig} [{key.Show(name)}]";
                if (!bodies.TryGetValue(key, out var mb)) return $"{shown} was undeleted, but its version in {group.Key} can't be read raw";
                var info = outIx.Records[key];
                var stored = outBytes.AsSpan((int)info.Offset + 24, (int)BitConverter.ToUInt32(outBytes, (int)info.Offset + 4));
                var ob = (info.Flags & Flags.Compressed) == 0 ? stored.ToArray() : Subrecords.Decompress(stored, out _);
                if (ob == null) return $"{shown} was undeleted, but its body doesn't unpack";
                if (RawUndeleteProblem(info.Sig, ob, mb, (info.Flags & SfModCheck.Clean.PersistentFlag) != 0, recode) is { } why) return $"{shown} was undeleted, but {why} (against {group.Key})";
            }
        }
        Log.Write($"clean: proof diff: {versions.Count} undeleted ref(s) re-proved against their master version" +
                  (moved > 0 ? $"; {moved} of them sit in another cell in the plugin than in their master version (as in the input)" : ""));
        return null;
    }

    /// <summary>For each wanted ref, the cell its winning master version (the last master in the header's order holding a
    /// version that isn't deleted) sits in, found raw: the proof's lookup when the plugin keeps the ref in another cell.</summary>
    static Dictionary<RecKey, FormKey> MasterCells(HashSet<RecKey> wanted, List<string> masterNames, MasterSet masters)
    {
        var found = new Dictionary<RecKey, FormKey>();
        for (int mi = masterNames.Count - 1; mi >= 0 && found.Count < wanted.Count; mi--)
        {
            var master = masterNames[mi];
            if (masters.Locate(master) is not { } path || RawHeader.Read(path) is not { } head) continue;
            Style StyleOf(string f) => f.Equals(master, StringComparison.OrdinalIgnoreCase) ? head.Style : masters.Locate(f) is { } p && RawHeader.Read(p) is { } h ? h.Style : Style.Full;
            var styles = head.Masters.ToDictionary(m => m, StyleOf, StringComparer.OrdinalIgnoreCase);
            var ids = new IdMap(master, head.Style, head.Masters.Select(m => (m, styles[m])));
            RecKey? KeyOf(uint stored)
            {
                var d = ids.Decode(stored);
                return d.File == null ? null : new RecKey(d.File.ToLowerInvariant(), IdMap.Mask(d.Local, d.File == master ? head.Style : styles[d.File]));
            }
            using var mf = new RawFile(path);
            RawWalker? walker = null;
            walker = new RawWalker(mf, deep: false, (_, _, _) => { })
            {
                OnRecord = rec =>
                {
                    if ((rec.Flags & DeletedFlag) != 0 || walker!.CurrentCell is not { } cell) return;
                    if (KeyOf(rec.FormId) is not { } key || !wanted.Contains(key) || found.ContainsKey(key)) return;
                    if (KeyOf(cell) is not { } ck) return;
                    var file = ck.File == master.ToLowerInvariant() ? master : head.Masters.First(m => m.Equals(ck.File, StringComparison.OrdinalIgnoreCase));
                    found[key] = new FormKey(ModKey.FromFileName(file), ck.Local);
                },
            };
            walker.Walk();
        }
        return found;
    }

    /// <summary>The fields an undeleted ref may differ in from its master version (checked one by one after).</summary>
    static readonly HashSet<string> UndeleteFields = new(StringComparer.Ordinal) { "MajorRecordFlagsRaw", "EnableParent", "TeleportDestination", "Position" };

    /// <summary>The fields whose links and counts Mutagen reads wrongly (HiddenNumbers), so two right copies can differ to it. The raw check
    /// looks at every number in them.</summary>
    static readonly HashSet<string> ReadRaw = new(StringComparer.Ordinal) { "SnapLinks", "XNSE", "XWCN" };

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

    /// <summary>The proof's own re-encoding of a master's stored FormIDs for the plugin, from the two files' headers
    /// (0.35.0, fix 25), or null when a header can't be read.</summary>
    static IdRecode? Recode(string pluginPath, string master, MasterSet masters)
    {
        if (RawHeader.Read(pluginPath) is not { } ph || masters.Locate(master) is not { } mp || RawHeader.Read(mp) is not { } mh) return null;
        Style StyleOf(string f) => f.Equals(master, StringComparison.OrdinalIgnoreCase) ? mh.Style : masters.Locate(f) is { } p && RawHeader.Read(p) is { } h ? h.Style : Style.Full;
        var plugin = new IdMap(Path.GetFileName(pluginPath), ph.Style, ph.Masters.Select(m => (m, StyleOf(m))));
        return new IdRecode(new IdMap(master, mh.Style, mh.Masters.Select(m => (m, StyleOf(m)))), plugin, StyleOf);
    }

    /// <summary>The raw rule for an undeleted ref: its fields are the master version's in the same order and byte for
    /// byte, except that XTEL is gone, XESP is there once (the master's bytes or 8 new ones, with flags 1) and DATA's Z
    /// (bytes 8 to 12) is -30000 for a temporary ref. 0.35.0 (fix 25): a field may also differ in 4-byte values that
    /// hold the master's FormID as this plugin writes it (recode; the Mutagen compare before this one proves they are
    /// links that still name the same records).</summary>
    internal static string? RawUndeleteProblem(string record, byte[] outBody, byte[] masterBody, bool persistent, IdRecode? recode = null)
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
            var places = HiddenNumbers.InPlaced(record, ra[i].Type, ra[i].Data);
            if (places != null || ra[i].Type is "XSL1" or "XNSE")
            {
                var want = ra[i].Data.ToArray();
                foreach (var at in places ?? [])
                    if (LinkPlaces.U32(want, at) != 0 && recode?.Recode(LinkPlaces.U32(want, at)) is { } number) BitConverter.GetBytes(number).CopyTo(want, at);
                if (!want.AsSpan().SequenceEqual(rb[i].Data)) return $"its {ra[i].Type} field doesn't hold the master's links and counts";
                continue;
            }
            if (!CleanRenumber.OnlyRenumbered(ra[i].Data, rb[i].Data, recode)) return $"its {ra[i].Type} field changed{(recode == null ? "" : " (more than a FormID renumbered for the plugin's master list)")}";
        }
        return null;
    }

    /// <summary>The second reader for the removed ITMs: each record is read from the input with Mutagen and compared,
    /// field by field with the diff command's comparer (DiffFields.Differ, padding left out), with the winning version
    /// among the masters (for a record inside a cell, the first master version of its cell that holds it). Returns the
    /// first record that isn't identical, or null when all are.</summary>
    public static string? ReproveItms(string inFull, IReadOnlyDictionary<RecKey, string> keys, MasterSet masters, IReadOnlySet<(string Sig, uint FormId)>? masked = null)
    {
        var name = Path.GetFileName(inFull);
        using var view = Clean.OpenView(inFull, masked, masters.ReadParams());
        var mod = view.Mod;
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
            var differ = DiffFields.Differ(rec, orig, DeepCompare.DiffWithMaster);
            if (differ.Count > 0) return $"{shown} was removed as an ITM, but it differs from its master version in {string.Join(", ", differ.Select(f => Misread.NameOf(rec.GetType(), f)))}";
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
            outcome.Proof.Add(EditProof.Guard("gap", () => EditProof.GapProof(() => gapIn, tmp, dirs, name, name, claims.Remap, claims.IntendedGap)));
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
        var mastersLinks = new Lazy<IReadOnlySet<string>>(claims.MastersLinks);
        int fromMaster = 0;
        foreach (var f in after.Findings)
        {
            if (f.Severity == "ERROR" && f.Check == "links" && !known(Text(f)) && mastersLinks.Value.Contains(f.Text)) { fromMaster++; continue; }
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
        var unread = after.ItmRecords.Count(k => claims.LeftUnread.Contains(k.ToString()));
        if (after.Itms > unread && !claims.ItmsMayRemain)
            return new("check", false, $"check still finds {after.Itms - unread} ITM{(after.Itms - unread == 1 ? "" : "s")} in the new file");
        // C1 (code review round 3): when check's ITM step stopped on a record Mutagen can't read (its ERROR is in the
        // input too, or the proof failed above), it counted nothing: say so, never "0 ITM(s) left". The ITM passes'
        // own count stands (they read with those records hidden).
        var left = after.ItmsNotChecked
            ? "check couldn't count the ITMs in the new file (Mutagen stopped reading a record it can't read; the ITM passes read around it)"
            : $"{after.Itms} ITM(s) left{(unread > 0 ? $" ({unread} among the records clean can't read)" : "")}, {(before.ItmsNotChecked ? "not counted" : before.Itms.ToString(System.Globalization.CultureInfo.InvariantCulture))} in the input";
        return new("check", true, $"no new ERROR or ids/header WARNING ({after.Errors} error(s) in all, each in the input too{(fromMaster > 0 ? $" but {fromMaster} about a broken link that a deleted actor got back from its master" : "")}); {left}");
    }
}
