// 0.29.0 (PMTW6 step 2): two record layouts that the Creation Kit never writes and that Mutagen 0.54.4 can't read, so
// one bad record used to stop check, summary and triage part way (CANNOT CHECK). Seen together in a real mod:
//   1. a BGSStoredTraversals_Component (BFCB) with no STRD field after it. Mutagen's reader assumes the STRD is there
//      and throws "Nullable object must have a value", which ends the read of the whole record group. Every official
//      copy has one (Starfield.esm 1.16.244.0: 799 of 799; an empty list is an 8-byte STRD with two zero counts).
//   2. interior CELL records (with their child groups) straight in the top-level CELL group, outside any block and
//      sub-block group. Mutagen expects a block group there and throws "Read in data that was not a GRUP".
// Neither is changed on disk. When a plugin has one, Mutagen reads an in-memory copy in which (1) gets the empty
// 8-byte STRD and (2) is wrapped in one block and sub-block group, and the command prints one WARNING per kind naming
// the records. Every other plugin is opened from its path exactly as before. The game's handling of either layout is
// not proven.
// 0.38.0: a component (BFCB ... BFCE) whose name Mutagen has no class for stops it the same way ("Requested value ... was
// not found"), and the whole record was left out. The in-memory copy leaves out only that component, and the command
// names it. What compares or writes records still sees it, because that reads the plugin file too (PatchFields.NotWritten).
using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;

namespace SfModCheck;

public static class ReadRepair
{
    const int Hdr = 24;
    static readonly byte[] StoredTraversals = "BGSStoredTraversals_Component"u8.ToArray();
    // The biggest compressed record types, which never hold components: not unpacked by the scan.
    static readonly HashSet<string> NoComponents = new(StringComparer.Ordinal) { "NAVM", "NAVI", "LAND" };

    /// <summary>What the scan found: the records that get an empty STRD, and the stretches of the top-level CELL group
    /// that sit outside a block group.</summary>
    public sealed class Plan
    {
        public readonly List<(string Sig, uint FormId, string? EditorId)> NoStrd = new();
        public readonly HashSet<long> NoStrdOffsets = new();
        public readonly List<(string Sig, uint FormId, string? EditorId)> LooseCells = new();
        public readonly List<(long Start, long End)> LooseRanges = new();
        public long CellGroup = -1;
        /// <summary>(0.38.0) The components Mutagen doesn't know, one entry per component.</summary>
        public readonly List<UnknownComponent> Unknown = new();
        public readonly HashSet<long> UnknownOffsets = new();
        public bool Any => NoStrd.Count > 0 || LooseRanges.Count > 0 || Unknown.Count > 0;

        /// <summary>One WARNING text per kind, each naming up to five records. A component that is only a known mark
        /// has no content to miss, so it gets none (Marks).</summary>
        public List<string> Warnings()
        {
            var w = UnknownTexts(marks: false);
            if (NoStrd.Count > 0)
                w.Add($"{Count(NoStrd.Count, "record")} ({Names(NoStrd)}) {(NoStrd.Count == 1 ? "has" : "have")} a BGSStoredTraversals_Component with no STRD field, " +
                      "which the Creation Kit always writes (an empty list is an 8-byte STRD); Mutagen can't read that, so sf-mod-check read it as an empty list. " +
                      "The game's handling is not proven");
            if (LooseRanges.Count > 0)
                w.Add($"{Count(LooseCells.Count, "interior cell")} ({Names(LooseCells)}) {(LooseCells.Count == 1 ? "sits" : "sit")} straight in the CELL group, outside any block group, " +
                      "which the Creation Kit always writes; Mutagen can't read that, so sf-mod-check read them as if they were in one. The game's handling is not proven");
            return w;
        }

        /// <summary>The known marks among the unknown components, one text per name, for a NOTE.</summary>
        public List<string> Marks() => UnknownTexts(marks: true);

        /// <summary>The other unknown components, one text per name, and how many records have one. A record that has only
        /// the mark was read in full.</summary>
        public (List<string> Texts, int Records) NotRead() =>
            (UnknownTexts(marks: false), Unknown.Where(u => !u.IsMark).Select(u => (u.Sig, u.FormId)).Distinct().Count());

        List<string> UnknownTexts(bool marks) => Unknown.Where(u => u.IsMark == marks).GroupBy(u => u.Name, StringComparer.Ordinal).Select(g =>
        {
            var records = g.Select(u => (u.Sig, u.FormId, u.EditorId)).Distinct().ToList();
            var fields = g.SelectMany(u => u.Fields).Distinct().ToList();
            return $"{Count(records.Count, "record")} ({Names(records)}) {(records.Count == 1 ? "has" : "have")} the component {SafeText.OneLine(g.Key)}, which Mutagen doesn't know. " +
                   (marks ? "It is an empty mark, and the rest of the record was read"
                    : $"The rest of the record was read, but the component {(fields.Count == 0 ? "has no fields" : $"itself wasn't checked (fields {SafeText.OneLine(string.Join(", ", fields))})")}. The game's handling is not proven");
        }).ToList();

        static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

        static string Names(List<(string Sig, uint FormId, string? EditorId)> list) =>
            string.Join(", ", list.Take(5).Select(r => SafeText.OneLine($"{r.Sig} {r.FormId:X8}{(string.IsNullOrEmpty(r.EditorId) ? "" : " " + r.EditorId)}")))
            + (list.Count > 5 ? $" and {list.Count - 5} more" : "");
    }

    /// <summary>A component Mutagen has no class for: its record, its name, the types of the fields in it and its bytes.</summary>
    public sealed record UnknownComponent(string Sig, uint FormId, string? EditorId, string Name, IReadOnlyList<string> Fields, byte[] Data)
    {
        /// <summary>A component of the game that is only a mark: known by name, and with no fields.</summary>
        public bool IsMark => Fields.Count == 0 && KnownMarks.Contains(Name);
    }

    // Components of the game that hold no fields, so nothing of the record is missed without them. BGSCustomShipForm marks a
    // ship made in the ship builder.
    static readonly HashSet<string> KnownMarks = new(StringComparer.Ordinal) { "BGSCustomShipForm" };

    // Per plugin read: the components left out of it.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Plan> plans = new();

    /// <summary>The unknown components of mod's read (a read Open returned), by record type and stored FormID.</summary>
    internal static Plan? UnknownIn(object? mod) => mod is not null && plans.TryGetValue(mod, out var p) ? p : null;

    /// <summary>A plugin that is only read, as DataFolder.Open opens it, except that a component Mutagen doesn't know is
    /// left out of the read (as Open does). Any other record Mutagen can't read still stops the read.</summary>
    public static IStarfieldModDisposableGetter OpenPastUnknown(string path, BinaryReadParameters param) =>
        PastUnknown(path, ModKey.FromFileName(Path.GetFileName(path)), param) ?? DataFolder.Open(path, param);

    /// <summary>The read of OpenPastUnknown for a plugin with a component Mutagen doesn't know; null for any other plugin.</summary>
    internal static IStarfieldModDisposableGetter? PastUnknown(string path, ModKey key, BinaryReadParameters param) =>
        ScanOrNull(path) is { Unknown.Count: > 0 } plan ? Repaired(path, key, DataFolder.ReadParams(path, param), plan, out _) : null;

    static Plan? ScanOrNull(string path)
    {
        try { return Scan(path); }
        catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"read repair: {path}: scan stopped ({e.GetType().Name}: {e.Message}); opened as it is"); return null; }
    }

    static IStarfieldModDisposableGetter Repaired(string path, ModKey key, BinaryReadParameters param, Plan plan, out byte[] bytes)
    {
        bytes = Apply(path, plan);
        foreach (var w in plan.Warnings().Concat(plan.Marks())) Log.Write($"read repair: {key.FileName}: {w}");
        var mod = FromBytes(bytes, path, key, param);
        if (plan.Unknown.Count > 0) plans.AddOrUpdate(mod, plan);
        return mod;
    }

    /// <summary>Opens a plugin as Mutagen reads it. When the scan finds one of the layouts above, Mutagen reads a
    /// repaired copy in memory and warnings lists what was read differently; otherwise it is opened from its path as
    /// before and warnings is empty.</summary>
    public static IStarfieldModDisposableGetter Open(string path, BinaryReadParameters param, out List<string> warnings) =>
        Open(path, param, out warnings, out _);

    /// <summary>Open, and skipped: the WARNING text for the records left out because Mutagen can't read them (fix 21;
    /// also in warnings), null when none was.</summary>
    public static IStarfieldModDisposableGetter Open(string path, BinaryReadParameters param, out List<string> warnings, out string? skipped)
    {
        var key = ModKey.FromFileName(Path.GetFileName(path));
        warnings = new();
        skipped = null;
        param = DataFolder.ReadParams(path, param);   // 0.33.0: a mirror copy's text comes from its Data folder
        var plan = ScanOrNull(path);
        byte[]? bytes = null;
        IStarfieldModDisposableGetter mod;
        if (plan is not { Any: true })
            mod = StarfieldMod.CreateFromBinaryOverlay(new ModPath(key, path), StarfieldRelease.Starfield, param);
        else
        {
            mod = Repaired(path, key, param, plan, out bytes);
            warnings = plan.Warnings();
        }
        // Fix 21 (0.35.0): a record Mutagen can't read (an FLLD out of place, an empty BFCB name, a PAQO in a scene)
        // stopped every read command on the plugin, or on its whole record group. As clean does since 0.34.0, those
        // records are found (Clean.FindUnreadable) and left out of the copy Mutagen reads, and one WARNING names them.
        if (Readable(mod)) return mod;
        ItmPasses? found;
        HashSet<FormKey> parents;
        IStarfieldModDisposableGetter next;
        try
        {
            bytes ??= File.ReadAllBytes(path);
            found = Unreadable(bytes, key.FileName, param);
            if (found is not { Unreadable.Count: > 0 }) return mod;   // can't be found safely: read as before (the callers' fallbacks)
            parents = ParentsOf(bytes, key.FileName, param, found);
            next = FromBytes(LeftOut(bytes, found.Masked), path, key, param);
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"read repair: {key.FileName}: the records Mutagen can't read couldn't be left out ({e.GetType().Name}: {e.Message}); read as before");
            return mod;
        }
        if (!Readable(next))
        {
            next.Dispose();
            Log.Write($"read repair: {key.FileName}: still unreadable with {found.Unreadable.Count} record(s) left out; read as before");
            return mod;
        }
        mod.Dispose();
        if (plan is { Unknown.Count: > 0 })
        {
            // a record left out whole wasn't read past its component
            plan.Unknown.RemoveAll(u => found.Masked.Contains((u.Sig, u.FormId)));
            warnings = plan.Warnings();
            if (plan.Unknown.Count > 0) plans.AddOrUpdate(next, plan);
        }
        Remember(next, parents, found.Unreadable.Select(u => FormKey.TryFactory(u.FormKey, out var k) ? k : (FormKey?)null).OfType<FormKey>());
        skipped = SkippedText(found.Unreadable);
        warnings.Add(skipped);
        foreach (var u in found.Unreadable)
            Log.Write($"read repair: {key.FileName}: left out {u.Sig} {u.StoredId:X8}{(string.IsNullOrEmpty(u.EditorId) ? "" : " " + u.EditorId)} [{u.FormKey}]: {u.Why}");
        return next;
    }

    /// <summary>A Mutagen read of a copy of path held in memory. Mutagen doesn't know the plugin's folder then: its
    /// string tables and archives are pointed there. Mutagen's read from memory ignores the string tables (BytesView),
    /// so a localized copy is written to a new temporary folder and read from there with path's string tables (fix 21:
    /// a localized plugin's text read empty, in the 0.29.0 repaired copies too). The folder is removed at once if
    /// Mutagen lets go of the file, otherwise when sf-mod-check exits.</summary>
    static IStarfieldModDisposableGetter FromBytes(byte[] bytes, string path, ModKey key, BinaryReadParameters param)
    {
        if (bytes.Length >= 12 && (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)) & Flags.Localized) != 0)
        {
            var temp = Path.Combine(Path.GetTempPath(), "sf-mod-check-read-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            IStarfieldModDisposableGetter mod;
            try
            {
                var file = Path.Combine(temp, key.FileName.String);
                File.WriteAllBytes(file, bytes);
                mod = StarfieldMod.CreateFromBinaryOverlay(new ModPath(key, file), StarfieldRelease.Starfield, Clean.StreamParams(path, param));
            }
            catch { RemoveTemp(temp, atExit: false); throw; }
            RemoveTemp(temp, atExit: true);
            return mod;
        }
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var read = new BinaryReadParameters
        {
            MasterFlagsLookup = param.MasterFlagsLookup,
            StringsParam = param.StringsParam ?? new StringsReadParameters { StringsFolderOverride = Path.Combine(dir, "Strings"), BsaFolderOverride = dir },
        };
        return BytesView.WithOwners(StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(bytes, writable: false), StarfieldRelease.Starfield, key, read), bytes, key);
    }

    // Per plugin read (the object Open returned): the records whose child group lost a record left out (a cell whose
    // only ref can't be read). Without its child such a parent can look identical to its master, but it is in the
    // plugin to hold that child, so the ITM rules keep it (LostChildren).
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, HashSet<FormKey>> lostChildren = new();

    /// <summary>True when mod (a read Open returned) left out a child record of fk's record (fix 21): the ITM rules
    /// count that record as a parent, never an ITM.</summary>
    public static bool LostChildren(object? mod, FormKey fk) =>
        mod is not null && lostChildren.TryGetValue(mod, out var s) && s.Contains(fk);

    // Per plugin read: the records left out of it (code review round 2 of 0.35.0). A plugin that loads after it sees the
    // version before it instead, so conflict doesn't compare those records (LeftOutOf).
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, HashSet<FormKey>> leftOutKeys = new();

    /// <summary>The records left out of mod's read (a read Open returned) because Mutagen can't read them, empty when
    /// none was.</summary>
    public static IReadOnlySet<FormKey> LeftOutOf(object? mod) =>
        mod is not null && leftOutKeys.TryGetValue(mod, out var s) ? s : NoKeys;

    static readonly HashSet<FormKey> NoKeys = [];

    /// <summary>Records for mod (a read) the parents that lost a child record and the records left out (LostChildren,
    /// LeftOutOf). Open calls it; the tests call it on made-up reads.</summary>
    internal static void Remember(object mod, IEnumerable<FormKey> parents, IEnumerable<FormKey> leftOut)
    {
        var p = parents.ToHashSet();
        if (p.Count > 0) lostChildren.AddOrUpdate(mod, p);
        leftOutKeys.AddOrUpdate(mod, leftOut.ToHashSet());
    }

    /// <summary>The records of bytes (as Mutagen keys them) that hold a record of found.Unreadable among their child
    /// records, read from the view in which those keep only their EditorID (Clean.MutagenView).</summary>
    static HashSet<FormKey> ParentsOf(byte[] bytes, string selfName, BinaryReadParameters param, ItmPasses found)
    {
        var gone = found.Unreadable.Select(u => u.FormKey).ToHashSet(StringComparer.Ordinal);
        var parents = new HashSet<FormKey>();
        using var masked = new BytesView(Clean.MutagenView(bytes, found.Masked), selfName, new BinaryReadParameters { MasterFlagsLookup = param.MasterFlagsLookup }, stringsFrom: null);
        foreach (var rec in masked.Mod.EnumerateMajorRecords())
            if (rec is Mutagen.Bethesda.Plugins.Records.IMajorRecordGetterEnumerable holder && !gone.Contains(rec.FormKey.ToString())
                && holder.EnumerateMajorRecords().Any(c => c.FormKey != rec.FormKey && gone.Contains(c.FormKey.ToString())))
                parents.Add(rec.FormKey);
        return parents;
    }

    static readonly List<string> leftTemp = [];

    /// <summary>Removes a temporary folder of FromBytes now; when Mutagen still holds its file and atExit, when the
    /// process exits instead.</summary>
    static void RemoveTemp(string temp, bool atExit)
    {
        try { Directory.Delete(temp, true); return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!atExit) { Log.Write($"read repair: the temporary copy {temp} could not be removed ({e.GetType().Name})"); return; }
        }
        lock (leftTemp)
        {
            if (leftTemp.Count == 0)
                AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                {
                    lock (leftTemp)
                        foreach (var t in leftTemp)
                            try { Directory.Delete(t, true); }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"read repair: the temporary copy {t} could not be removed at exit ({e.GetType().Name})"); }
                };
            leftTemp.Add(temp);
        }
    }

    /// <summary>True when Mutagen lists every record of mod without stopping.</summary>
    static bool Readable(IStarfieldModGetter mod)
    {
        try { foreach (var _ in mod.EnumerateMajorRecords()) { } return true; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return false; }
    }

    /// <summary>The records of bytes Mutagen can't read (Clean.FindUnreadable), or null when they can't be found
    /// safely (Mutagen doesn't name one and it isn't a cell, a FormID is stored twice, too many). The masters' styles come from
    /// param's MasterFlagsLookup (a master it doesn't hold counts as full, as Mutagen reads it).</summary>
    static ItmPasses? Unreadable(byte[] bytes, string selfName, BinaryReadParameters param)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var lookup = param.MasterFlagsLookup;
            Style StyleOf(string name) =>
                lookup?.TryGetValue(ModKey.FromFileName(name)) is { } m ? m.MasterStyle switch
                {
                    MasterStyle.Small => Style.Light,
                    MasterStyle.Medium => Style.Medium,
                    _ => Style.Full,
                } : Style.Full;
            var (style, masterNames, _, records) = PluginEdit.Layout(bytes);
            var byKey = Clean.RawByKey(selfName, style, masterNames, records, StyleOf);
            var found = new ItmPasses { Output = bytes };
            Clean.FindUnreadable(bytes, selfName, new BinaryReadParameters { MasterFlagsLookup = lookup },
                fk => byKey.TryGetValue((fk.ModKey.FileName.String.ToLowerInvariant(), fk.ID), out var l) ? l : null, found, "read repair", findCells: true);
            Log.Write($"read repair: {selfName}: {found.Unreadable.Count} record(s) Mutagen can't read, found in {sw.Elapsed.TotalSeconds:F1} s");
            return found;
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"read repair: {selfName}: the records Mutagen can't read weren't found ({e.GetType().Name}: {e.Message}); read as before");
            return null;
        }
    }

    // Records with child groups: left in the copy with only their EditorID (Clean.MutagenView), so their children
    // still read; any other skipped record is left out whole.
    static readonly HashSet<string> Parents = new(StringComparer.Ordinal) { "CELL", "WRLD", "DIAL", "QUST" };

    /// <summary>The copy Mutagen reads with skip's records (by type and stored FormID) left out: a parent record (CELL,
    /// WRLD, DIAL, QUST) keeps only its EditorID so its child group still reads; every other one is dropped, so no
    /// command sees an empty version of it (an override with no fields would look like it removes the master's). A
    /// QUST kept that way is marked a partial form, so check's alias rules and find take its fields from an earlier
    /// copy instead of reading a quest with no aliases.</summary>
    internal static byte[] LeftOut(byte[] bytes, IReadOnlySet<(string Sig, uint FormId)> skip)
    {
        var hsize = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
        return PluginEdit.Rewrite(bytes, bytes[..(Hdr + hsize)], (rec, stored) => !skip.Contains((rec.Sig, rec.FormId)) ? null
            : Parents.Contains(rec.Sig)
                ? new PluginEdit.RecordChange(rec.FormId, b => PluginEdit.PackFields(Subrecords.Parse(b, out _).Where(f => f.Type == "EDID").Take(1)))
                    { Flags = (rec.Flags & ~Flags.Compressed) | (rec.Sig == "QUST" ? (uint)Conflict.FieldCompare.PartialFormFlag : 0) }
                : PluginEdit.RecordChange.Dropped(rec.FormId));
    }

    /// <summary>The WARNING for the records left out (fix 21): how many, by type, and up to ten of them by type, FormID
    /// and EditorID with what Mutagen said (every one is in the log).</summary>
    internal static string SkippedText(IReadOnlyList<UnreadableRecord> list)
    {
        var types = string.Join(", ", list.GroupBy(u => u.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"));
        var named = string.Join("; ", list.Take(10).Select(u => SafeText.OneLine($"{u.Sig} {u.StoredId:X8}{(string.IsNullOrEmpty(u.EditorId) ? "" : " " + u.EditorId)} ({u.Why})")));
        return $"Mutagen can't read {(list.Count == 1 ? "1 record" : $"{list.Count} records")} of this plugin ({types}), so sf-mod-check left {(list.Count == 1 ? "it" : "them")} out " +
               $"and didn't check {(list.Count == 1 ? "its" : "their")} contents or changes: {named}{(list.Count > 10 ? $"; and {list.Count - 10} more (the log lists every one)" : "")}. " +
               $"xEdit and the Creation Kit may read {(list.Count == 1 ? "it" : "them")}; the game's handling is not proven";
    }

    /// <summary>Finds the layouts. Null when the file isn't laid out as groups the scan can follow (the normal read
    /// then reports what is wrong) or is too big to copy into memory.</summary>
    public static Plan? Scan(string path)
    {
        using var f = new RawFile(path);
        if (f.Length < Hdr || f.Length > int.MaxValue - 4096 || f.Sig(0) != "TES4") return null;
        var plan = new Plan();
        long pos = Hdr + (long)f.U32(4);
        while (pos < f.Length)
        {
            if (pos + Hdr > f.Length || f.Sig(pos) != "GRUP") return null;
            long size = f.U32(pos + 4);
            if (size < Hdr || pos + size > f.Length) return null;
            var label = f.Sig(pos + 8);
            if (label == "CELL" && f.I32(pos + 12) == 0)
            {
                plan.CellGroup = pos;
                if (!Loose(f, pos + Hdr, pos + size, plan)) return null;
            }
            if (!Records(f, pos + Hdr, pos + size, plan)) return null;
            pos += size;
        }
        return plan;
    }

    // The top CELL group's direct children. Mutagen reads any group there as a block (it doesn't check the group type:
    // plugins it wrote with no GroupType set have type 0 there and read fine), so only a record is loose: a run starts
    // at a record and takes the cell child groups (type 6) right after it; any other group ends it.
    static bool Loose(RawFile f, long pos, long end, Plan plan)
    {
        long runStart = -1;
        while (pos < end)
        {
            if (pos + Hdr > end) return false;
            var sig = f.Sig(pos);
            long size = sig == "GRUP" ? f.U32(pos + 4) : Hdr + (long)f.U32(pos + 4);
            if ((sig == "GRUP" && size < Hdr) || pos + size > end) return false;
            if (sig != "GRUP")
            {
                if (runStart < 0) runStart = pos;
                plan.LooseCells.Add((sig, f.U32(pos + 12), EditorId(f, pos)));
            }
            else if (runStart >= 0 && f.I32(pos + 12) != 6)
            {
                plan.LooseRanges.Add((runStart, pos));
                runStart = -1;
            }
            pos += size;
        }
        if (runStart >= 0) plan.LooseRanges.Add((runStart, end));
        return true;
    }

    // Every record in [pos, end): marks a stored-traversals component with no STRD and a component Mutagen doesn't know.
    static bool Records(RawFile f, long pos, long end, Plan plan)
    {
        while (pos < end)
        {
            if (pos + Hdr > end) return false;
            var sig = f.Sig(pos);
            if (sig == "GRUP")
            {
                long gsize = f.U32(pos + 4);
                if (gsize < Hdr || pos + gsize > end) return false;
                if (!Records(f, pos + Hdr, pos + gsize, plan)) return false;
                pos += gsize;
                continue;
            }
            long size = f.U32(pos + 4);
            if (pos + Hdr + size > end) return false;
            // an uncompressed body is searched in place; only a hit (or a compressed body) is copied
            var compressed = (f.U32(pos + 8) & Flags.Compressed) != 0;
            if (!NoComponents.Contains(sig) && (compressed || f.Span(pos + Hdr, (int)size).IndexOf("BFCB"u8) >= 0) && Body(f, pos) is { } body)
            {
                if (body.AsSpan().IndexOf(StoredTraversals) >= 0 && InsertAt(body).Count > 0)
                {
                    plan.NoStrd.Add((sig, f.U32(pos + 12), EditorIdOf(body)));
                    plan.NoStrdOffsets.Add(pos);
                }
                foreach (var u in UnknownAt(body))
                {
                    plan.Unknown.Add(new(sig, f.U32(pos + 12), EditorIdOf(body), u.Name, u.Fields, body[u.Start..u.End]));
                    plan.UnknownOffsets.Add(pos);
                }
            }
            pos += Hdr + size;
        }
        return true;
    }

    // The record's body, unpacked when it is compressed; null when it doesn't unpack.
    static byte[]? Body(RawFile f, long pos)
    {
        var size = (int)f.U32(pos + 4);
        var stored = f.Span(pos + Hdr, size);
        return (f.U32(pos + 8) & Flags.Compressed) != 0 ? Subrecords.Decompress(stored, out _) : stored.ToArray();
    }

    // Offsets in body just after each stored-traversals BFCB whose next field isn't STRD (or an XXXX before one).
    static List<int> InsertAt(byte[] body)
    {
        var at = new List<int>();
        int i = 0;
        uint? big = null;
        int pending = -1;
        while (i + 6 <= body.Length)
        {
            var type = Encoding.Latin1.GetString(body, i, 4);
            long size = BitConverter.ToUInt16(body, i + 4);
            if (type == "XXXX")
            {
                if (size != 4 || i + 10 > body.Length) break;
                big = BitConverter.ToUInt32(body, i + 6);
                pending = -1;   // an XXXX only ever comes before a large field: the STRD is there
                i += 10;
                continue;
            }
            if (big != null) { size = big.Value; big = null; }
            if (i + 6 + size > body.Length) break;
            if (pending >= 0 && type != "STRD") at.Add(pending);
            pending = -1;
            if (type == "BFCB" && body.AsSpan(i + 6, (int)size).TrimEnd((byte)0).SequenceEqual(StoredTraversals)) pending = i + 6 + (int)size;
            i += 6 + (int)size;
        }
        if (pending >= 0) at.Add(pending);
        return at;
    }

    /// <summary>The name in a BFCB field.</summary>
    internal static string ComponentName(ReadOnlySpan<byte> bfcb) => Encoding.Latin1.GetString(bfcb).TrimEnd('\0');

    /// <summary>Whether Mutagen has a class for a component of this name (it looks the name up this way).</summary>
    internal static bool Knows(string component) => Enum.TryParse<AComponent.ComponentType>(component, out _);

    // The components in body that Mutagen has no class for, from the start of the BFCB to the end of its BFCE. One with no
    // name or no BFCE isn't listed: the record is left out whole then, as any other that Mutagen can't read.
    static List<(int Start, int End, string Name, List<string> Fields)> UnknownAt(byte[] body)
    {
        var found = new List<(int, int, string, List<string>)>();
        int i = 0, start = -1;
        uint? big = null;
        string name = "";
        List<string> fields = [];
        while (i + 6 <= body.Length)
        {
            var type = Encoding.Latin1.GetString(body, i, 4);
            long size = BitConverter.ToUInt16(body, i + 4);
            if (type == "XXXX")
            {
                if (size != 4 || i + 10 > body.Length) break;
                big = BitConverter.ToUInt32(body, i + 6);
                i += 10;
                continue;
            }
            if (big != null) { size = big.Value; big = null; }
            if (i + 6 + size > body.Length) break;
            int next = i + 6 + (int)size;
            if (type == "BFCB")
            {
                name = ComponentName(body.AsSpan(i + 6, (int)size));
                start = name.Length > 0 && !Knows(name) ? i : -1;
                fields = [];
            }
            else if (start >= 0 && type == "BFCE")
            {
                found.Add((start, next, name, fields));
                start = -1;
            }
            else if (start >= 0) fields.Add(type);
            i = next;
        }
        return found;
    }

    static byte[] WithoutUnknown(byte[] body)
    {
        var ms = new MemoryStream(body.Length);
        int last = 0;
        foreach (var (start, end, _, _) in UnknownAt(body))
        {
            ms.Write(body, last, start - last);
            last = end;
        }
        ms.Write(body, last, body.Length - last);
        return ms.ToArray();
    }

    /// <summary>A plugin's bytes without the components Mutagen doesn't know: for a proof to read, never to write.</summary>
    internal static byte[] PluginWithoutUnknown(byte[] plugin) =>
        PluginEdit.Rewrite(plugin, plugin[..(Hdr + (int)BitConverter.ToUInt32(plugin, 4))], (rec, _) =>
            !NoComponents.Contains(rec.Sig) && UnknownAt(PluginEdit.Body(plugin, rec)).Count > 0 ? new(rec.FormId, WithoutUnknown) : null);

    static string? EditorIdOf(byte[] body)
    {
        if (body.Length < 6 || Encoding.Latin1.GetString(body, 0, 4) != "EDID") return null;
        int n = BitConverter.ToUInt16(body, 4);
        if (6 + n > body.Length) return null;
        return Encoding.UTF8.GetString(body, 6, n).TrimEnd('\0');
    }

    static string? EditorId(RawFile f, long pos)
    {
        try { return Body(f, pos) is { } b ? EditorIdOf(b) : null; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
    }

    /// <summary>The repaired copy: the same bytes, with an empty STRD after each marked BFCB and without the components
    /// Mutagen doesn't know (the record stored uncompressed), and the loose cells moved into one block and sub-block
    /// group at the end of the CELL group. Every group size on the way is written again.</summary>
    public static byte[] Apply(string path, Plan plan)
    {
        using var f = new RawFile(path);
        var o = new MemoryStream((int)Math.Min(f.Length + 4096, int.MaxValue));
        long tes4 = Hdr + (long)f.U32(4);
        o.Write(f.Span(0, (int)tes4));
        long pos = tes4;
        while (pos < f.Length)
        {
            long size = f.U32(pos + 4);
            Group(f, o, pos, plan);
            pos += size;
        }
        return o.ToArray();
    }

    static void Group(RawFile f, MemoryStream o, long pos, Plan plan)
    {
        long size = f.U32(pos + 4);
        var start = o.Position;
        o.Write(f.Span(pos, Hdr));
        if (pos == plan.CellGroup && plan.LooseRanges.Count > 0)
        {
            long p = pos + Hdr;
            foreach (var (s, e) in plan.LooseRanges)
            {
                Children(f, o, p, s, plan);
                p = e;
            }
            Children(f, o, p, pos + size, plan);
            // the loose cells, wrapped as block 0, sub-block 0 (Mutagen doesn't check the numbers)
            var block = o.Position;
            o.Write(GroupHeader(2));
            var sub = o.Position;
            o.Write(GroupHeader(3));
            foreach (var (s, e) in plan.LooseRanges) Children(f, o, s, e, plan);
            Size(o, sub);
            Size(o, block);
        }
        else Children(f, o, pos + Hdr, pos + size, plan);
        Size(o, start);
    }

    static void Children(RawFile f, MemoryStream o, long pos, long end, Plan plan)
    {
        while (pos < end)
        {
            if (f.Sig(pos) == "GRUP")
            {
                Group(f, o, pos, plan);
                pos += f.U32(pos + 4);
                continue;
            }
            long size = f.U32(pos + 4);
            if ((plan.NoStrdOffsets.Contains(pos) || plan.UnknownOffsets.Contains(pos)) && Body(f, pos) is { } body)
            {
                if (plan.UnknownOffsets.Contains(pos)) body = WithoutUnknown(body);
                var ms = new MemoryStream(body.Length + 64);
                int last = 0;
                foreach (var at in InsertAt(body))
                {
                    ms.Write(body, last, at - last);
                    ms.Write("STRD"u8);
                    ms.Write(BitConverter.GetBytes((ushort)8));
                    ms.Write(new byte[8]);   // no traversals, no activator traversals
                    last = at;
                }
                ms.Write(body, last, body.Length - last);
                var header = f.Span(pos, Hdr).ToArray();
                BitConverter.TryWriteBytes(header.AsSpan(4), (uint)ms.Length);
                BitConverter.TryWriteBytes(header.AsSpan(8), BitConverter.ToUInt32(header, 8) & ~Flags.Compressed);
                o.Write(header);
                o.Write(ms.GetBuffer(), 0, (int)ms.Length);
            }
            else o.Write(f.Span(pos, (int)(Hdr + size)));
            pos += Hdr + size;
        }
    }

    static byte[] GroupHeader(int type)
    {
        var h = new byte[Hdr];
        "GRUP"u8.CopyTo(h);
        BitConverter.TryWriteBytes(h.AsSpan(12), type);   // label (8..11) stays 0: block 0, sub-block 0
        return h;
    }

    static void Size(MemoryStream o, long start)
    {
        var end = o.Position;
        o.Position = start + 4;
        o.Write(BitConverter.GetBytes((uint)(end - start)));
        o.Position = end;
    }
}
