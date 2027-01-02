// diff (0.11.0) step 3: the field compare. Each record that changed by bytes (DiffRecords.cs) is read in both versions
// with Mutagen and compared field by field with conflict's rule set, leaving out the members Mutagen names as padding
// (DeepCompare.DiffIgnoringPadding). The top-level fields that differ are named; a record whose bytes differ but whose
// fields are all equal is resave noise (padding, field order, -0 and +0) and is counted as noise, not as a change. NOTES.md "0.11.0 diff relay" has the design.
// 0.37.0: what Mutagen doesn't read of a record is compared in the plugin files (ItmFields.Between) and named by its field type.
using System.Reflection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One record changed by bytes. After the field compare, Fields names the top-level fields that differ, or
/// NotCompared says why the fields weren't compared (the record then still counts as changed).</summary>
public sealed class ChangedRecord
{
    public required RecKey Key { get; init; }
    public required RecInfo Old { get; init; }
    public required RecInfo New { get; init; }
    public List<string> Fields { get; } = [];
    /// <summary>Fields as every command shows them (0.38.1): Fields has Mutagen's names, and the signatures of the stored fields.</summary>
    public IEnumerable<string> FieldNames => Fields.Select(f => Misread.NameOf(Old.Sig, f));
    public string? NotCompared { get; set; }
    /// <summary>The bytes are equal: only the parent cell changed (a move), so Mutagen isn't asked.</summary>
    public bool SameBytes { get; init; }
    /// <summary>0.38.1: the bytes are equal, but the masters aren't, and a number in them names another record now. So Mutagen is asked after all.</summary>
    internal bool OtherNumbers { get; set; }
    internal bool OnlyMoved => SameBytes && !OtherNumbers;
    /// <summary>The record sits under another cell than before.</summary>
    public bool Moved => Old.Cell != New.Cell;
    /// <summary>A leveled list whose entries changed: the entries only in the new version and only in the old one
    /// (null when the record has no entries or they weren't compared). OtherEntryChanges: the (level, reference, count)
    /// lists are the same, so something else in the entries changed (conditions, chance, order).</summary>
    public List<LeveledEntry>? EntriesAdded { get; set; }
    public List<LeveledEntry>? EntriesRemoved { get; set; }
    public bool OtherEntryChanges { get; set; }
    /// <summary>0.22.0 (code review round 2): the entries in both versions (the old list less EntriesRemoved, the new
    /// less EntriesAdded), so the detail can still show a change inside a kept entry (its conditions or chance).</summary>
    internal (List<object> Old, List<object> New)? EntriesKept { get; set; }
    /// <summary>0.37.1: the entries in both versions stand in another order (EntriesKept lists both in the new one).</summary>
    internal bool EntriesMoved { get; set; }
    /// <summary>A placed object whose base object changed: the old and the new base (null when not a swap).</summary>
    public (RecKey? Old, RecKey? New)? BaseSwap { get; set; }
    /// <summary>0.22.0: the field-by-field detail of the change, as triage has it since 0.17.0 (TriageDetail): one line
    /// per changed value or list entry, a reordered list and dropped or added translations named. DetailNotShown counts
    /// the lines past TriageDetail.MaxPerRecord (none with --max 0).</summary>
    public List<(string Field, DetailLine Line)> Detail { get; } = [];
    public int DetailNotShown { get; set; }
}

/// <summary>One leveled-list entry as the diff shows it: level, the record it gives, and how many.</summary>
public readonly record struct LeveledEntry(int Level, RecKey? Ref, int Count);

public static class DiffFields
{
    const int CompressedFlag = 0x40000;

    /// <summary>The master styles Mutagen needs to place the plugin's FormIDs, from the styles the record index already
    /// found (a master not found was taken as full there, so it is here too and both passes key records alike).</summary>
    internal static LoadOrder<IModMasterStyledGetter> Styles(RecordIndex ix) =>
        new(ix.MasterStyles.Select(kv => (IModMasterStyledGetter)new KeyedMasterStyle(ModKey.FromFileName(kv.Key), kv.Value switch
        {
            Style.Light => MasterStyle.Small,
            Style.Medium => MasterStyle.Medium,
            _ => MasterStyle.Full,
        })));

    /// <summary>The key the record index gives a record Mutagen read: "" for the plugin's own records.</summary>
    internal static RecKey KeyOf(FormKey fk, ModKey self) =>
        fk.ModKey == self ? new RecKey("", fk.ID) : new RecKey(fk.ModKey.FileName.String.ToLowerInvariant(), fk.ID);

    /// <summary>Reads the wanted records of one plugin with Mutagen (masked hidden, Clean.MutagenView). Returns null and
    /// the reason when it can't be opened.</summary>
    static Dictionary<RecKey, IMajorRecordGetter>? Read(RecordIndex ix, HashSet<RecKey> wanted, out IDisposable? handle, out string? error, IReadOnlySet<(string Sig, uint FormId)>? masked = null)
    {
        handle = null; error = null;
        BytesView view;
        try
        {
            view = Clean.OpenView(ix.Path, masked, new BinaryReadParameters { MasterFlagsLookup = Styles(ix) });   // 0.33.0: a mirror copy's text from its Data folder (DataFolder.ReadParams there)
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            error = $"Mutagen can't open {Path.GetFileName(ix.Path)} ({e.GetType().Name}: {SafeText.OneLine(e.Message)})";
            return null;
        }
        handle = view;
        var mod = view.Mod;
        var found = new Dictionary<RecKey, IMajorRecordGetter>();
        try
        {
            foreach (var rec in mod.EnumerateMajorRecords())
            {
                var k = ix.OldKey(KeyOf(rec.FormKey, mod.ModKey));
                if (wanted.Contains(k)) found.TryAdd(k, rec);   // the first of two with one key, as the index keeps it
            }
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            error = $"Mutagen stopped reading {Path.GetFileName(ix.Path)} ({e.GetType().Name}: {SafeText.OneLine(e.Message)})";
            return null;
        }
        return found;
    }

    /// <summary>The top-level fields compared: conflict's (FieldCompare.Fields: bookkeeping such as the form version and
    /// version control, and child records, left out; child records are compared as records of their own).</summary>
    public static PropertyInfo[] Compared(Type t) => Conflict.FieldCompare.Fields(t).Where(p => !DeepCompare.IsPadding(t, p.Name)).ToArray();

    /// <summary>The top-level fields where a and b differ. A field that can't be read counts as different
    /// ("Name (unreadable)"). The record flags are compared without the compressed bit; the partial-form bit counts.</summary>
    public static List<string> Differ(IMajorRecordGetter a, IMajorRecordGetter b, DeepCompare? by = null)
    {
        var l = new List<string>();
        if (a.GetType() != b.GetType()) { l.Add("(record type)"); return l; }
        foreach (var p in Compared(a.GetType()))
        {
            try
            {
                object? va = p.GetValue(a), vb = p.GetValue(b);
                if (p.Name == "MajorRecordFlagsRaw" && va is int fa && vb is int fb) { if ((fa & ~CompressedFlag) != (fb & ~CompressedFlag)) l.Add(p.Name); continue; }
                if (by?.HiddenLinks == true) (va, vb) = (HiddenCompare.Field(a, p.Name, va), HiddenCompare.Field(b, p.Name, vb));
                if (!(by ?? DeepCompare.DiffIgnoringPadding).EqMember(a, b, p.Name, va, vb)) l.Add(p.Name);
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { l.Add(p.Name + Unreadable); }
        }
        return l;
    }

    /// <summary>What Differ puts after the name of a field that can't be read.</summary>
    internal const string Unreadable = " (unreadable)";

    /// <summary>The name the field list gives a move to another cell.</summary>
    public const string ParentCell = "(parent cell)";

    /// <summary>The path the detail gives the leveled-list entries in both versions (numbered among themselves) when
    /// entries were also added or removed.</summary>
    public const string KeptEntries = "Entries (in both versions)";

    /// <summary>A form link's key as the record index has it, or null for a null link.</summary>
    static RecKey? LinkKey(object? v, ModKey self) =>
        v is IFormLinkGetter fl && !fl.IsNull ? KeyOf(fl.FormKey, self) : null;

    static object? Member(object o, string name) => o.GetType().GetProperty(name)?.GetValue(o);

    /// <summary>A leveled list's entries as (level, reference, count), read by name so every leveled type with an
    /// Entries list (LVLI, LVLN, LVLB, LVLP and others) works; null when the record has none that read this way.</summary>
    static List<(LeveledEntry Key, object Entry)>? EntriesOf(IMajorRecordGetter r, ModKey self)
    {
        if (Member(r, "Entries") is not System.Collections.IEnumerable list) return null;
        var l = new List<(LeveledEntry, object)>();
        foreach (var e in list)
        {
            if (e == null) continue;
            var t = e.GetType();
            if (t.GetProperty("Reference") is not { } refProp) return null;
            static int Num(object? v) => v == null ? 0 : Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture);
            l.Add((new LeveledEntry(Num(Member(e, "Level")), LinkKey(refProp.GetValue(e), self), Num(Member(e, "Count"))), e));
        }
        return l;
    }

    /// <summary>Fills the entries only in the new version and only in the old one (as multisets: an entry listed twice
    /// and then once is one removed).</summary>
    static void Entries(ChangedRecord c, IMajorRecordGetter a, IMajorRecordGetter b, string oldPath, string newPath, string name)
    {
        List<(LeveledEntry Key, object Entry)>? ea, eb;
        try
        {
            ea = EntriesOf(a, ModKey.FromFileName(Path.GetFileName(oldPath)));
            eb = EntriesOf(b, ModKey.FromFileName(Path.GetFileName(newPath)));
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"diff: {c.Old.Sig} {c.Key.Show(name)}: entries can't be read ({e.GetType().Name}: {SafeText.OneLine(e.Message)})");
            return;
        }
        if (ea == null || eb == null) return;
        // Pair the old and the new entries as multisets by (level, reference, count). Within one key, an entry equal in
        // every field is paired first, then the rest in order, so an unchanged entry isn't paired with a removed one.
        // The kept pairs are listed in the new order on both sides, so the detail compares each entry with its own old
        // copy even when the kept entries moved (code review 0.22.0 round 3).
        var matchedOld = new int[eb.Count];
        Array.Fill(matchedOld, -1);
        var usedOld = new bool[ea.Count];
        for (int pass = 0; pass < 2; pass++)
            for (int j = 0; j < eb.Count; j++)
            {
                if (matchedOld[j] >= 0) continue;
                for (int i = 0; i < ea.Count; i++)
                {
                    if (usedOld[i] || !ea[i].Key.Equals(eb[j].Key)) continue;
                    if (pass == 0 && !Equals(ea[i].Entry, eb[j].Entry)) continue;
                    usedOld[i] = true; matchedOld[j] = i; break;
                }
            }
        var keptOld = new List<object>();
        var keptNew = new List<object>();
        var added = new List<LeveledEntry>();
        for (int j = 0; j < eb.Count; j++)
            if (matchedOld[j] >= 0) { keptOld.Add(ea[matchedOld[j]].Entry); keptNew.Add(eb[j].Entry); }
            else added.Add(eb[j].Key);
        var removed = new List<LeveledEntry>();
        for (int i = 0; i < ea.Count; i++) if (!usedOld[i]) removed.Add(ea[i].Key);
        c.EntriesAdded = added;
        c.EntriesRemoved = removed;
        c.EntriesKept = (keptOld, keptNew);
        var from = matchedOld.Where(i => i >= 0).ToList();
        c.EntriesMoved = from.Zip(from.Skip(1)).Any(p => p.First > p.Second)
            && TriageDetail.InOneOrder(ea.Select(e => e.Key).ToList(), eb.Select(e => e.Key).ToList()) < from.Count;
        c.OtherEntryChanges = c.EntriesAdded.Count == 0 && c.EntriesRemoved.Count == 0;
    }

    /// <summary>Fills the old and the new base object of a placed object whose Base field differs.</summary>
    static void BaseSwap(ChangedRecord c, IMajorRecordGetter a, IMajorRecordGetter b, string oldPath, string newPath, string name)
    {
        try
        {
            var pa = a.GetType().GetProperty("Base"); var pb = b.GetType().GetProperty("Base");
            if (pa == null || pb == null) return;
            c.BaseSwap = (LinkKey(pa.GetValue(a), ModKey.FromFileName(Path.GetFileName(oldPath))),
                          LinkKey(pb.GetValue(b), ModKey.FromFileName(Path.GetFileName(newPath))));
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"diff: {c.Old.Sig} {c.Key.Show(name)}: base object can't be read ({e.GetType().Name}: {SafeText.OneLine(e.Message)})");
        }
    }

    /// <summary>0.22.0: fills c.Detail with TriageDetail's walk of each field that differs, and (when only one version is
    /// localized) of the equal fields too, for the translation kinds. A field the walk can't read keeps its name in
    /// c.Fields and gets no detail lines (logged).</summary>
    static void FieldDetail(ChangedRecord c, IMajorRecordGetter a, IMajorRecordGetter b, string? translations, string name, (CutShort By, int Max) shorten, DeepCompare rules)
    {
        var detail = new TriageDetail { ByNumber = true, Shorten = shorten, Limit = shorten.By.All ? int.MaxValue : TriageDetail.MaxPerRecord, Rules = rules };
        var differ = c.Fields.ToHashSet(StringComparer.Ordinal);
        foreach (var p in Compared(a.GetType()))
        {
            bool changed = differ.Contains(p.Name);
            if (!changed && translations is null) continue;
            // Already reported in their own lines: the leveled-list entries added and removed, and a base-object swap.
            // For the entries, only those in both versions are walked, so a change inside a kept entry (its conditions or
            // chance) still shows (code review 0.22.0 round 2).
            bool keptOnly = p.Name == "Entries" && c.EntriesAdded != null && !c.OtherEntryChanges && c.EntriesKept != null;
            if (p.Name == "Base" && c.BaseSwap != null) continue;
            try
            {
                object? va = p.GetValue(a), vb = p.GetValue(b);
                if (keptOnly)
                {
                    if (c.EntriesMoved) foreach (var l in detail.KeptMoved(p.Name, va, vb)) c.Detail.Add((p.Name, l));
                    var (ko, kn) = c.EntriesKept!.Value;
                    var (kl, _) = detail.Field(KeptEntries, ko, kn, translations);
                    foreach (var l in kl) c.Detail.Add((p.Name, l));
                    continue;
                }
                if (p.Name == "MajorRecordFlagsRaw" && va is int fa && vb is int fb) { va = fa & ~CompressedFlag; vb = fb & ~CompressedFlag; }
                var (lines, _) = detail.Field(p, va, vb, translations, knownEqual: !changed, holders: (a, b));
                foreach (var l in lines) c.Detail.Add((Misread.NameOf(p), l));
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                Log.Write($"diff: {c.Old.Sig} {c.Key.Show(name)}: no detail for {Misread.NameOf(p)} ({e.GetType().Name}: {SafeText.OneLine(e.Message)})");
            }
        }
        c.DetailNotShown = detail.NotShown;
        Log.Write($"diff: {c.Old.Sig} {c.Key.Show(name)}: {c.Detail.Count} detail line(s)" +
                  (c.DetailNotShown > 0 ? $", {c.DetailNotShown} more past the limit of {TriageDetail.MaxPerRecord}" : "") +
                  (translations is null ? "" : $"; one version is localized and the other isn't, so equal fields were walked for translations"));
    }

    /// <summary>One version's plugin file with these records as it stores them. A master that isn't found or isn't a plugin was
    /// taken as full by the index, so it is here too.</summary>
    internal static LinkPlaces.Source Stored(RecordIndex ix, Dictionary<RecKey, IMajorRecordGetter> read, IEnumerable<(RecKey Key, RecInfo At)> records, Func<string, string?>? master)
    {
        var path = new ModPath(ModKey.FromFileName(Path.GetFileName(ix.Path)), ix.Path);
        var source = new LinkPlaces.Source(path.ModKey.FileName, () => new RawFile(ix.Path), ix.Header.Style, [.. ix.Header.Masters],
            SeparatedMasterPackage.Factory(GameRelease.Starfield, path, Styles(ix)),
            m => BuildKit.GameData.IsPlainPluginName(m) && master?.Invoke(m) is { } p && RawHeader.Read(p) != null ? p : null, ix.MasterStyles);
        source.Load(records.Where(r => read.ContainsKey(r.Key)).Select(r => (read[r.Key].FormKey, r.At)));
        return source;
    }

    /// <summary>Puts the records whose bytes are equal, but in which a number names another record now, among the changed ones.</summary>
    static void OtherNumbers(PluginDiff d)
    {
        var moved = d.Changed.Where(c => c.SameBytes).ToDictionary(c => c.Key);
        using var f = new RawFile(d.New.Path);
        foreach (var (k, o) in d.Old.Records)
        {
            if (!d.New.Records.TryGetValue(k, out var n) || n.Hash != o.Hash || n.Sig != o.Sig) continue;
            var body = f.Span(n.Offset + 24, (int)BitConverter.ToUInt32(f.Span(n.Offset + 4, 4)));
            if ((n.Flags & Flags.Compressed) != 0 && Subrecords.Decompress(body, out _) is { } unpacked) body = unpacked;
            // four bytes that run over two fields are no number
            var fields = Subrecords.Parse(body, out var problem);
            if (!(problem != null ? DiffLinks.HasMoved(body, d.Old.Ids, d.New.Ids) : fields.Any(s => s.Type != "EDID" && DiffLinks.HasMoved(s, d.Old.Ids, d.New.Ids)))) continue;
            if (moved.TryGetValue(k, out var c)) { c.OtherNumbers = true; continue; }
            var counts = d.CountsOf(o.Sig, k.Own);
            counts.Same--; counts.Changed++;
            d.Changed.Add(new ChangedRecord { Key = k, Old = o, New = n, SameBytes = true, OtherNumbers = true });
        }
        d.Changed.Sort(PluginDiff.ByKey);
    }

    /// <summary>Compares the fields of every record in d.Changed. A record whose fields are all equal moves to d.Noise
    /// (its type's Changed count goes down and Noise up); the rest keep the fields that differ. When a plugin can't be
    /// read with Mutagen, or a record isn't found there, the record stays changed with NotCompared saying why.</summary>
    /// <param name="name">The plugin as the rest of the log shows it (its spelling on disk); default the new file's name.</param>
    /// <param name="masked">(clean, 0.34.0) Records Mutagen can't read, by type and stored FormID in both versions:
    /// hidden from both reads (Clean.MutagenView), and one of them that changed stays changed, never compared.</param>
    /// <param name="maskedOld">(clean, B11) The old version's own set, when it differs from the new one's; null: masked
    /// for both.</param>
    /// <param name="newMaster">The path of a master of the new version by its name, or null when it isn't found.</param>
    /// <param name="oldMaster">The same for the old version; null: newMaster for both.</param>
    /// <param name="cut">(0.37.1) What cuts the detail lines and their values; null: the usual limits.</param>
    /// <param name="longest">The characters a value keeps.</param>
    /// <param name="links">(0.38.1) Whether links that Mutagen doesn't give as such are compared by the record they name (DiffLinks.cs).</param>
    /// <param name="tell">Gets a line before a step that can take long.</param>
    internal static void Apply(PluginDiff d, string? name = null, IReadOnlySet<(string Sig, uint FormId)>? masked = null, IReadOnlySet<(string Sig, uint FormId)>? maskedOld = null,
                             Func<string, string?>? newMaster = null, Func<string, string?>? oldMaster = null, CutShort? cut = null, int longest = TriageDetail.MaxValue, bool links = false, Action<string>? tell = null)
    {
        var shorten = (By: cut ?? new(), Max: longest);
        name ??= Path.GetFileName(d.New.Path);
        bool otherMasters = links && !DiffLinks.SameNumbers(d.Old.Ids, d.New.Ids);
        if (otherMasters) OtherNumbers(d);
        if (d.Changed.Count == 0) return;
        maskedOld ??= masked;
        foreach (var c in d.Changed.Where(c => c.OnlyMoved)) c.Fields.Add(ParentCell);   // a move only: nothing for Mutagen to compare
        var hidden = d.Changed.Where(c => maskedOld?.Contains((c.Old.Sig, c.Old.FormId)) == true || masked?.Contains((c.New.Sig, c.New.FormId)) == true).ToHashSet();
        foreach (var c in hidden) c.NotCompared = "fields not compared: Mutagen can't read it";
        var wanted = d.Changed.Where(c => !c.OnlyMoved && !hidden.Contains(c)).Select(c => c.Key).ToHashSet();
        if (wanted.Count == 0) return;
        IDisposable? ho = null, hn = null;
        try
        {
            string? why = null;
            Dictionary<RecKey, IMajorRecordGetter>? news = null;
            var olds = Read(d.Old, wanted, out ho, out var eo, maskedOld);
            if (olds == null) why = $"the old version: {eo}";
            else
            {
                news = Read(d.New, wanted, out hn, out var en, masked);
                if (news == null) why = $"the new version: {en}";
            }
            if (why != null)
            {
                foreach (var c in d.Changed.Where(c => c.OtherNumbers && !c.Moved).ToList()) Unchanged(c);
                foreach (var c in d.Changed.Where(c => !c.SameBytes)) c.NotCompared = $"fields not compared: {why}";
                d.FieldsNote = why;
                Log.Write($"diff: {name}: fields not compared: {why}");
                return;
            }
            var translations = TriageDetail.TranslationKind((d.Old.Header.Flags & Flags.Localized) != 0, (d.New.Header.Flags & Flags.Localized) != 0);
            var keep = new List<ChangedRecord>();
            var oldFile = Stored(d.Old, olds!, d.Changed.Select(c => (c.Key, c.Old)), oldMaster ?? newMaster);
            var newFile = Stored(d.New, news!, d.Changed.Select(c => (c.Key, c.New)), newMaster);
            // (edit --compact, --renumber and --change-id) a link to a renumbered record must have its new ID
            var self = ModKey.FromFileName(d.New.ReadAs ?? Path.GetFileName(d.New.Path));
            var moved = d.New.NewKeys;
            var pair = links ? new DeepCompare.LinkPair(l => l) : null;
            var by = moved != null ? DeepCompare.DiffWith(moved) : otherMasters ? DeepCompare.DiffWith(new Dictionary<FormKey, FormKey>(), pair, true) : null;
            var rules = otherMasters ? DeepCompare.DiffWith(new Dictionary<FormKey, FormKey>(), pair, false) : pair == null ? null : TriageDetail.NoPaddingWith(pair);
            // (version-patch) a patch that is read as its master has records of two names, and a link to the patch itself isn't one to that master
            var (oldLinks, newLinks) = (new DiffLinks(d.Old.Ids, self.FileName, oldFile), new DiffLinks(d.New.Ids, d.New.ReadAs == null ? self.FileName : Path.GetFileName(d.New.Path), newFile));
            // the plugin's own records are that master's in the patch. A number past the end of the masters names no record in either
            bool Names(uint number) => DiffLinks.HasMoved(number, d.Old.Ids, d.New.Ids, d.New.ReadAs is { } its && d.Old.Ids.Decode(number).File == d.Old.Ids.Self ? r => (its, r.Local) : null);
            string? notAsked = null;
            int unsure = 0;
            if (otherMasters)
            {
                bool Moves((string Sig, byte[] Data) field) => DiffLinks.HasMoved(field, d.Old.Ids, d.New.Ids, orOwn: true);
                var ask = d.Changed.Where(c => olds!.ContainsKey(c.Key) && news!.ContainsKey(c.Key) && !c.OnlyMoved)
                    .Select(c => (Old: olds![c.Key].FormKey, New: news![c.Key].FormKey)).Where(k => (oldLinks.Any(k.Old, Moves), newLinks.Any(k.New, Moves)) is ({ } was, { } has) && (was || has)).ToList();
                Log.Write($"diff: {name}: the masters or the plugin's type changed, so the links of {ask.Count} record(s) are looked up in both versions");
                if (ask.Count > 0) tell?.Invoke(DiffLinks.Asking(ask.Count));
                var was = ask.ToDictionary(k => k.New, k => k.Old);
                notAsked = oldLinks.Find(d.Old.Path, ask.ConvertAll(k => k.Old), oldMaster ?? newMaster ?? (_ => null))
                    ?? newLinks.Find(d.New.Path, ask.ConvertAll(k => k.New), newMaster ?? (_ => null), k => newLinks.Followed(oldLinks, was[k], k, pair!.Moved, Names));
                if (notAsked != null) { oldLinks.Forget(); newLinks.Forget(); }
            }
            foreach (var c in d.Changed)
            {
                if (c.OnlyMoved || hidden.Contains(c)) { keep.Add(c); continue; }
                if (!olds!.TryGetValue(c.Key, out var a) || !news!.TryGetValue(c.Key, out var b))
                {
                    c.NotCompared = "fields not compared: Mutagen didn't find the record in " + (olds.ContainsKey(c.Key) ? "the new version" : "the old version");
                    keep.Add(c);
                    continue;
                }
                var (oldView, newView) = (oldLinks.Of(a.FormKey), newLinks.Of(b.FormKey));
                if (pair != null) (pair.Old, pair.New) = (oldView, newView);
                c.Fields.AddRange(Differ(a, b, by));
                List<(string Sig, string From, string To)> stored = [];
                try { stored = ItmFields.Between(a, oldFile, b, newFile, onePlugin: d.New.ReadAs == null, whole: shorten.By.All); }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    var problem = $"its stored fields can't be read ({e.GetType().Name}: {SafeText.OneLine(e.Message)})";
                    Log.Write($"diff: {c.Old.Sig} {c.Key.Show(name)}: {problem}");
                    if (c.Fields.Count == 0 && !c.Moved) { c.NotCompared = $"fields not compared: {problem}"; keep.Add(c); continue; }
                }
                if (otherMasters)
                {
                    stored = DiffLinks.Named(stored, oldView, newView, pair!.Moved);
                    if (DiffLinks.View.Same(oldView, newView, pair.Moved) == true)
                    {
                        // the same but for the numbers of links. The text of a localized plugin isn't in the record
                        stored = [];
                        if (c.OtherNumbers) c.Fields.Clear();
                        else if (((d.Old.Header.Flags | d.New.Header.Flags) & Flags.Localized) == 0) c.Fields.RemoveAll(f => f is not (nameof(a.MajorRecordFlagsRaw) or nameof(a.EditorID)));
                    }
                    if (oldView.Unsure(a, Names) || newView.Unsure(b, Names)) { unsure++; Log.Write($"diff: {name}: {c.Old.Sig} {c.Key.Show(name)} has a number that may be a link and was compared as a number"); }
                }
                foreach (var f in stored.Select(s => SafeText.OneLine(s.Sig)).Where(f => !c.Fields.Contains(f))) c.Fields.Add(f);
                if (c.Moved) c.Fields.Add(ParentCell);
                if (c.Fields.Contains("Entries")) Entries(c, a, b, d.Old.Path, d.New.Path, name);
                if (c.Fields.Contains("Base")) BaseSwap(c, a, b, d.Old.Path, d.New.Path, name);
                if (c.Fields.Count > 0) FieldDetail(c, a, b, translations, name, shorten, rules);
                if (otherMasters)
                    foreach (var (sig, others) in DiffLinks.View.Others(oldView, newView, pair!.Moved))
                        foreach (var (from, to) in others.Where(o => !c.Detail.Concat(stored.Select(s => (s.Sig, Line: ItmFields.Line(s)))).Any(l => l.Line.Before.Contains(o.From.Text) && l.Line.After.Contains(o.To.Text))))
                        {
                            if (!c.Fields.Contains(sig)) c.Fields.Add(sig);
                            stored.Add((sig, from.Text, to.Text));
                        }
                if (c.Fields.Count > 0)
                {
                    if (stored.Any(s => s.Sig == "REFL")) c.Detail.RemoveAll(l => ItmFields.ShownEmpty(l.Line));
                    c.Detail.AddRange(stored.Select(s => (SafeText.OneLine(s.Sig), TriageDetail.Short(ItmFields.Line(s), shorten))));
                    keep.Add(c);
                    continue;
                }
                var counts = d.CountsOf(c.Old.Sig, c.Key.Own);
                counts.Changed--;
                if (c.OtherNumbers) { counts.Same++; continue; }
                counts.Noise++;
                d.Noise.Add(c);
            }
            d.Changed.Clear();
            d.Changed.AddRange(keep);
            if (unsure > 0)
                d.LinksNote = $"{unsure:N0} {(unsure == 1 ? "record holds" : "records each hold")} a number that may be a link and names another record in the other version, because the masters changed. " +
                              $"{(notAsked == null ? "Nobody can tell" : "It couldn't be told")} whether it is a link{(notAsked == null ? "" : $" ({notAsked})")}, so it was compared as a plain number. The log names the records";
        }
        finally
        {
            ho?.Dispose();
            hn?.Dispose();
        }

        void Unchanged(ChangedRecord c)
        {
            var counts = d.CountsOf(c.Old.Sig, c.Key.Own);
            counts.Changed--; counts.Same++;
            d.Changed.Remove(c);
        }
    }
}
