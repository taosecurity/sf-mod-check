// `edit --make-partial <record>` (0.44.0): makes an override a partial form (record flag 0x4000), which sets only some fields; the game keeps the
// earlier copy's value for the others.
// Kinds is the evidence: the 109 partial forms in the 12 official plugins (counted in their bytes, 2027-01-01) are cells, locations, quests and
// worldspaces, and no others. What they hold and what they change is all that is allowed here. The header's other flags are the earlier copy's in
// all 109, and so is the EditorID. The Creation Kit's documents say nothing about partial forms.
// Problem is the second reader: it lays the new form over the masters' copies, and each field must have the value that the full override had, also those
// that Mutagen doesn't read.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>What --make-partial changes.</summary>
sealed class MakePartial
{
    public const string Option = "--make-partial";
    /// <summary>What to know about a file that was kept.</summary>
    public const string Note = $"a record that {Option} makes hasn't been tried in the game yet, so try it on a copy of a save first.";
    const uint Flag = FieldCompare.PartialFormFlag;
    const string EditorId = "EDID", ComponentStart = "BFCB", ComponentEnd = "BFCE", Properties = "PRPS";

    /// <param name="Holds">the subrecords that every official partial form of the kind holds when its master does, changed or not</param>
    /// <param name="Components">the same of the record's components</param>
    /// <param name="Lists">the subrecords that it holds when they have something of its own</param>
    /// <param name="May">the fields, by Mutagen's names, that an official one has another value in</param>
    sealed record Kind(string Plural, string[] Holds, bool Components, string[] Lists, string[] May);

    static readonly Dictionary<string, Kind> Kinds = new()
    {
        ["CELL"] = new("cells", [], false, [], []),                     // 39 forms, all of interiors: the EditorID and nothing else
        ["LCTN"] = new("locations", [], false, [Properties, "ACPR", "ACUR", "ACUN", "ACSR", "ACID", "ACEP"],   // 48
            [nameof(ILocationGetter.Properties), .. typeof(ILocationGetter).GetProperties().Select(p => p.Name).Where(n => n.StartsWith("Added", StringComparison.Ordinal))]),
        ["QUST"] = new("quests", ["VMAD"], false, [], []),             // 7: the script data as it was, in another order
        ["WRLD"] = new("worldspaces", ["NAM0", "NAM9", "OFST", "CLSZ"], true, [],   // 15
            [nameof(IWorldspaceGetter.ObjectBoundsMin), nameof(IWorldspaceGetter.ObjectBoundsMax), nameof(IWorldspaceGetter.OffsetData), nameof(IWorldspaceGetter.CellSizeData)]),
    };

    /// <summary>The record types that it takes.</summary>
    public static IReadOnlyCollection<string> Types => Kinds.Keys;

    /// <summary>A field that a full override may lack without taking it away: a location's lists of what its masters have, which only the plugin that the location
    /// is from holds (LCEC, LCEP, LCID, LCPR, LCSR, LCUN and LCUR), and what the Creation Kit makes anew for a worldspace.</summary>
    static bool MayLack(IMajorRecordGetter r, string field) => r is ILocationGetter && (field.StartsWith("Master", StringComparison.Ordinal) || field == nameof(ILocationGetter.LocationCellUniqueReferences))
        || FieldCompare.MadeAnew.Contains(field);

    static bool Nothing(object? value) => value is null || value is System.Collections.IEnumerable and not string && FieldCompare.IsEmpty(value);

    /// <summary>Whether a field of the full copy has the value that it has without that copy. An empty list and no list are the same, and a quest's
    /// script data in another order, which the Creation Kit writes when it saves.</summary>
    static bool Same(object? mine, object? theirs) => Nothing(mine) && Nothing(theirs) || FieldCompare.DeepEq(mine, theirs, 0)
        || mine is IQuestAdapterGetter a && theirs is IQuestAdapterGetter b && FieldCompare.DeepEq(Sorted(a), Sorted(b), 0);

    /// <summary>A copy with its scripts, properties, fragments and aliases in the order of their names and numbers. What has the same one stays in the order that it has, and so do the
    /// entries of an array.</summary>
    static QuestAdapter Sorted(IQuestAdapterGetter data)
    {
        var copy = data.DeepCopy();
        static void Sort<T>(IList<T> list, Func<T, string?> name)
        {
            var sorted = list.OrderBy(name, StringComparer.Ordinal).ToList();   // keeps the order of equal names
            for (int i = 0; i < sorted.Count; i++) list[i] = sorted[i];
        }
        static void Properties(IList<ScriptProperty> list)
        {
            Sort(list, p => p.Name);
            foreach (var p in list)
                if (p is ScriptStructProperty one) foreach (var m in one.Members) Properties(m.Properties);
                else if (p is ScriptStructListProperty many) foreach (var s in many.Structs) Properties(s.Members);
        }
        static void Scripts(IList<ScriptEntry> list)
        {
            Sort(list, s => s.Name);
            foreach (var s in list) Properties(s.Properties);
        }
        Scripts(copy.Scripts);
        Properties(copy.Script.Properties);
        Sort(copy.Fragments, f => $"{f.Stage} {f.StageIndex} {f.ScriptName} {f.FragmentName}");
        Sort(copy.Aliases, a => $"{a.Property.Alias} {a.Property.Object.FormKey} {a.Property.Name}");
        foreach (var a in copy.Aliases) Scripts(a.Scripts);
        return copy;
    }

    /// <summary>"cells, locations and quests".</summary>
    static string Sentence(IReadOnlyList<string> words, string last = "and") => words.Count < 2 ? string.Concat(words) : $"{string.Join(", ", words.SkipLast(1))} {last} {words[^1]}";

    /// <param name="Keep">the new record's fields</param>
    sealed record Form(RawRecord Rec, FormKey Key, string? Name, List<(string Type, byte[] Data)> Keep)
    {
        public string Shown => CopyRecords.Shown(Rec.Sig, Name, Key);
    }

    readonly IdMap ids;
    readonly string inputPath;
    readonly Dictionary<long, Form> forms = [];

    public List<EditChange> Changes { get; } = [];

    MakePartial(IdMap ids, string inputPath) => (this.ids, this.inputPath) = (ids, inputPath);

    string Self => SafeText.OneLine(ids.Self);

    /// <summary>Finds the records and what each one keeps. Throws EditRefusedException when one can't be a partial form.</summary>
    /// <param name="folders">where the plugin's masters are, the Data folder last</param>
    public static MakePartial Plan(byte[] input, List<RawRecord> records, IdMap ids, IReadOnlyList<string> named, List<string> masters, string inputPath, Func<string, string?> masterPath, IReadOnlyList<string> folders)
    {
        var plan = new MakePartial(ids, inputPath);
        var recs = named.Select(n => PluginEdit.TheOne(input, records, ids, n, Option)).ToList();
        string Shown(RawRecord r) => CopyRecords.Shown(r.Sig, RecordIndex.EditorId(PluginEdit.Body(input, r)) is { Length: > 0 } name ? name : null, PluginEdit.KeyFor(ids, r.FormId));
        if (recs.GroupBy(r => r.Offset).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new EditRefusedException($"{Shown(twice.First())} is named by more than one {Option}.", "Give each record once per run.");
        foreach (var r in recs)
        {
            if (!Kinds.ContainsKey(r.Sig))
                throw new EditRefusedException($"{Shown(r)} can't be a partial form: in the official plugins only {Sentence(Kinds.Values.Select(k => k.Plural).ToList())} are, and nothing shows that the game reads one of another type.", "Leave it a full override.");
            if (ids.DecodeAsRead(r.FormId).File == ids.Self) throw new EditRefusedException($"{Shown(r)} is {plan.Self}'s own record, and a partial form needs an earlier copy for the fields that it leaves out.", $"{Option} takes only overrides of a master's record.");
            if ((r.Flags & Flag) != 0) throw new EditRefusedException($"{Shown(r)} is a partial form already.", "Leave it out.");
            if ((r.Flags & Flags.Deleted) != 0) throw new EditRefusedException($"{Shown(r)} is marked deleted, so it has no fields to set.", "`sf-mod-check clean` brings back a deleted copy of a master's record. Do that first, or leave this one out.");
        }
        MasterList.RefuseUnreadable(plan.Self, masters, masterPath, "the masters' copies of the records can't be read");
        using var game = DataFolder.MastersFor(folders[^1], folders);
        using var opened = Open(inputPath, game);
        var copies = plan.Copies(game, opened, inputPath, recs.Select(r => (r.Sig, PluginEdit.KeyFor(ids, r.FormId))).ToList(), out var sources);
        foreach (var r in recs)
        {
            var (shown, key) = (Shown(r), PluginEdit.KeyFor(ids, r.FormId));
            var (kind, all) = (Kinds[r.Sig], copies[key]);
            if (all[^1].Rec is ICellGetter cell && (!(cell.Flags ?? 0).HasFlag(Cell.Flag.IsInteriorCell) ? "is an exterior cell" : cell.Grid != null ? "has a place in a worldspace's grid (XCLC)" : null) is { } place)
                throw new EditRefusedException($"{shown} {place}, and every official partial cell is an interior without one, so nothing shows that the game reads such a partial form.", "Leave it a full override.");
            var changed = plan.Changed(all, kind, shown, sources);
            var fields = Subrecords.Parse(PluginEdit.Body(input, r), out var why);
            if (why != null) throw new EditRefusedException($"{shown}'s fields don't add up ({why}).", "Run `sf-mod-check check` on the plugin; the record is damaged.");
            var keep = Kept(fields, kind, type => changed.Contains(nameof(ILocationGetter.Properties)) || !SameAsBefore(type, key, sources), changed.Contains(nameof(ILocationGetter.Properties)));
            if (keep.All(f => f.Type != EditorId))
                throw new EditRefusedException($"{shown} has no EditorID, and every official partial form has one, so nothing shows that the game reads one without it.", "Leave it a full override.");
            if (r.Sig == "LCTN" && keep.Any(f => f.Type == Properties) && keep.All(f => f.Type is EditorId or Properties))
                throw new EditRefusedException($"{shown} changes its Properties and has no reference list of its own. A location has two fields that are stored under the name {Properties}, and without such a list nothing in a partial form tells which one it sets.", "Leave it a full override.");
            var form = new Form(r, key, RecordIndex.EditorId(PluginEdit.Body(input, r)) is { Length: > 0 } name ? name : null, keep);
            plan.forms[r.Offset] = form;
            var sets = Names(all[^1].Rec, changed);
            int left = fields.Count - keep.Count;
            plan.Changes.Add(new(Option[2..], key.ToString(), $"{form.Shown} is a partial form now: {(sets.Count == 0 ? "it changes no field of its master's" : $"it changes {string.Join(", ", sets)}")}; {left} of {fields.Count} subrecords left to its master{Holding(keep)}")
                { Partial = (r.Sig, form.Name, sets, left) });
            Log.Write($"edit: make-partial {shown}: keeps {string.Join(" ", keep.Select(f => f.Type))}");
        }
        return plan;
    }

    static string Holding(List<(string Type, byte[] Data)> keep)
    {
        var (shown, inside) = (new List<string>(), false);
        foreach (var (type, _) in keep)
        {
            if (!inside) shown.Add(type == ComponentStart ? "its components" : type);
            inside = type == ComponentStart || inside && type != ComponentEnd;
        }
        return $" (it holds {string.Join(", ", shown.Distinct())})";
    }

    static List<string> Names(IMajorRecordGetter rec, IEnumerable<string> fields) => [.. fields.Select(f => Misread.NameOf(rec.GetType(), f))];

    /// <summary>The fields of the partial form, in the order of the full record.</summary>
    static List<(string Type, byte[] Data)> Kept(List<(string Type, byte[] Data)> fields, Kind kind, Func<string, bool> changedList, bool properties)
    {
        var keep = new List<(string Type, byte[] Data)>();
        bool inside = false, listSeen = false;
        foreach (var f in fields)
        {
            if (f.Type == ComponentStart) inside = true;
            bool kept = inside ? kind.Components : f.Type == EditorId || kind.Holds.Contains(f.Type)
                // a location has two fields of this name, and the lists stand between them. Official forms have only the first
                || (f.Type == Properties ? properties && !listSeen : kind.Lists.Contains(f.Type) && changedList(f.Type));
            if (!inside && f.Type is not (EditorId or Properties)) listSeen = true;
            if (kept) keep.Add(f);
            if (f.Type == ComponentEnd) inside = false;
        }
        return keep;
    }

    /// <summary>Whether the plugin's list has what the game has there without it: the list of the newest earlier copy with one, down to a full copy.</summary>
    /// <param name="sources">the plugin and its masters, the last to load first</param>
    static bool SameAsBefore(string type, FormKey key, List<LinkPlaces.Source> sources)
    {
        var mine = ItmFields.Of(sources[0].Records[key], type);
        foreach (var s in sources.Skip(1))
            if (s.Records.TryGetValue(key, out var its))
            {
                if (ItmFields.Of(its, type) is { Count: > 0 } theirs) return mine.Count == theirs.Count && mine.Zip(theirs).All(p => ItmFields.Same(p.First, sources[0], p.Second, s, outside: true));
                if ((its.Flags & Flag) == 0) break;
            }
        return mine.Count == 0;
    }

    static IStarfieldModDisposableGetter Open(string path, MasterSet game)
    {
        foreach (var m in GameData.HeaderMasters(path)) game.Open(m);
        return ReadRepair.OpenPastUnknown(path, game.ReadParams());
    }

    List<LinkPlaces.Source> SourcesOf(MasterSet game, string path) => ItmFields.Sources(game, (pathOf, styles) => ItmFields.Source(ids.Self, pathOf, styles, path));

    static Type TypeOf(string sig) => FindWhere.Types.Value[sig].Getter;

    /// <summary>A plugin's own copies of these records, without those that can't be read.</summary>
    static Dictionary<FormKey, IMajorRecordGetter> Own(IStarfieldModDisposableGetter mod, List<(string Sig, FormKey Key)> wanted)
    {
        var found = new Dictionary<FormKey, IMajorRecordGetter>();
        foreach (var type in wanted.GroupBy(w => w.Sig, w => w.Key))
        {
            var left = type.Where(k => !ReadRepair.LeftOutOf(mod).Contains(k)).ToHashSet();
            if (left.Count == 0) continue;
            foreach (var r in mod.EnumerateMajorRecords(TypeOf(type.Key)))
                if (left.Remove(r.FormKey))
                {
                    found[r.FormKey] = r;
                    if (left.Count == 0) break;
                }
        }
        return found;
    }

    /// <summary>The copies of these records in load order, the plugin's own last.</summary>
    /// <param name="mod">the plugin: the input, or the new file, which is at path</param>
    /// <param name="sources">the plugin and its masters, the last to load first, with these records in them</param>
    Dictionary<FormKey, List<(PluginInfo Plugin, IMajorRecordGetter Rec)>> Copies(MasterSet game, IStarfieldModDisposableGetter mod, string path, List<(string Sig, FormKey Key)> wanted, out List<LinkPlaces.Source> sources)
    {
        var keys = wanted.Select(w => w.Key).ToList();
        sources = SourcesOf(game, path);
        foreach (var s in sources) s.Load(keys);
        var found = new Dictionary<FormKey, List<(PluginInfo, IMajorRecordGetter)>>();
        var own = Own(mod, wanted);
        foreach (var (sig, key) in wanted)
        {
            var type = TypeOf(sig);
            var shown = CopyRecords.Shown(sig, null, key);
            var mine = own.GetValueOrDefault(key);
            // a cell with ResolveAll only, because each other way makes Mutagen index every cell of the game once more (Overrides.FindItms)
            var theirs = (type == typeof(ICellGetter) ? game.LinkCache.ResolveAll<ICellGetter>(key) : game.LinkCache.ResolveAll(key, type)).Reverse().ToList();
            var holders = sources.Skip(1).Reverse().Where(s => s.Records.ContainsKey(key)).Select(s => s.Name).ToList();
            if (theirs.Count == 0 || holders.Count == 0) throw new EditRefusedException($"{shown} is in none of {Self}'s masters, so there is no earlier copy for the fields that a partial form leaves out.", "Leave it a full record.");
            if (sources.Skip(1).FirstOrDefault(s => s.Records.TryGetValue(key, out var its) && its.Sig != sig) is { } odd)
                throw new EditRefusedException($"{shown} is another type of record in {SafeText.OneLine(odd.Name)} ({SafeText.OneLine(odd.Records[key].Sig)}), so a partial form of it has no earlier copy of its own type there.", "Leave it a full override.");
            // two readers: when they don't agree, a copy can't be read
            if (mine == null || theirs.Count != holders.Count || holders.Any(h => game.Open(h) is var m && ReadRepair.LeftOutOf(m).Contains(key)))
                throw new EditRefusedException($"A copy of {shown} in {Self} or a master can't be read, so it isn't known what a partial form of it would set.", "Leave it a full override.");
            found[key] = [.. holders.Append(ids.Self).Zip(theirs.Append(mine)).Select((c, i) => (new PluginInfo(i, c.First, Checker.IsOfficial(c.First), [], i == holders.Count ? mod : (IStarfieldModDisposableGetter)game.Open(c.First)), c.Second))];
            if (found[key].Zip(holders.Select(h => game.Open(h)).Append(mod)).FirstOrDefault(c => MissingTexts.In(c.First.Item2) && MissingTexts.Of(c.Second)) is { Second: { } without })
                throw new EditRefusedException($"The string files of {SafeText.OneLine(without.ModKey.FileName)} weren't found, so {shown}'s texts can't be compared.", "Put its Strings folder or archives beside it.");
        }
        return found;
    }

    static IEnumerable<System.Reflection.PropertyInfo> FieldsOf(IMajorRecordGetter r) =>
        PartialForm.FieldsOf(r).Where(p => p.Name != "MajorRecordFlagsRaw");   // OtherFlags compares it

    /// <summary>A record as the game has it after these copies.</summary>
    sealed class Layers(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies)
    {
        readonly List<IMajorRecordGetter> recs = [.. copies.Select(c => c.Rec)];
        // made by the first field that asks, so that what it throws is caught as that field's
        readonly Lazy<PartialQuest?> quest = new(() => PartialQuest.Of(copies, why => throw new PartialInDoubt(why)));

        public IReadOnlyList<(PluginInfo Plugin, IMajorRecordGetter Rec)> Copies => copies;
        /// <summary>Whether a text that a copy lacks in some language is missing there. In a plugin that isn't localized the one text stands for every language.</summary>
        public bool Localized { get; } = copies.Any(c => IsLocalized(c.Plugin.Mod));

        public object? Value(System.Reflection.PropertyInfo p)
        {
            foreach (var (_, why) in FieldCompare.InDoubt(copies, p)) throw new PartialInDoubt(why);
            if (FieldCompare.HeldInPart(recs, p) is { } part) throw new PartialInDoubt($"the partial form in {copies[part.At].Plugin.FileName} leaves out {part.Text}");
            for (int i = recs.Count - 1; i >= 0; i--) if (FieldCompare.Compared(quest.Value, i, recs[i], p, out var v)) return v;
            return null;
        }
    }

    static bool IsLocalized(IStarfieldModGetter mod) => mod.ModHeader.Flags.HasFlag(StarfieldModHeader.HeaderFlag.Localized);

    /// <summary>The first language besides English in which a localized plugin's copy has another text than the masters give, or null. DeepEq compares the English ones, and
    /// has found the two values the same. The one text of a plugin that isn't localized is compared with the English one only: with the partial form, the game shows the masters'
    /// translations again.</summary>
    static string? OtherLanguage(PluginInfo plugin, object? mine, object? theirs, Layers masters)
    {
        if (!IsLocalized(plugin.Mod)) return null;
        var (has, had) = (TextCommand.TextsIn(mine), TextCommand.TextsIn(theirs));
        if (has.Count != had.Count) throw new PartialInDoubt("its texts aren't in the same places");
        foreach (var (now, was) in has.Zip(had))
            foreach (var (language, text) in now)
                if (text != (was.TryLookup(language, out var its) ? its : masters.Localized ? null : was.String)) return language.ToString();
        return null;
    }

    /// <summary>What differs between the plugin's full copy, or a partial form among its masters, and the newest full copy among them, in what Mutagen doesn't know or reads in
    /// part, and in links that it has as bytes. A partial form there counts, because what it sets of these isn't laid over the full copy.</summary>
    List<ItmFields.Change> Hidden(IMajorRecordGetter mine, IReadOnlyList<(PluginInfo Plugin, IMajorRecordGetter Rec)> masters, List<LinkPlaces.Source> sources)
    {
        int at = Math.Max(0, Enumerable.Range(0, masters.Count).LastOrDefault(i => !FieldCompare.IsPartial(masters[i].Rec)));
        var full = new HashSet<ModKey> { ModKey.FromFileName(masters[at].Plugin.FileName) };
        return ItmFields.Find([.. masters.Skip(at + 1).Select(c => (c.Plugin.FileName, c.Rec)).Append((ids.Self, mine)).Select(c => new ItmFields.Candidate(c.Item1, c.Item2, masters[at].Rec, full))], sources);
    }

    static uint OtherFlags(IMajorRecordGetter r) => unchecked((uint)r.MajorRecordFlagsRaw) & ~(Flag | Flags.Compressed);

    /// <summary>The fields in which the plugin's full copy differs from the masters' version. Throws EditRefusedException when a partial form can't say that.</summary>
    HashSet<string> Changed(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, Kind kind, string shown, List<LinkPlaces.Source> sources)
    {
        var (mine, before) = (copies[^1].Rec, copies[..^1]);
        if (before[^1].Rec.IsDeleted) throw new EditRefusedException($"{shown} is marked deleted in {SafeText.OneLine(before[^1].Plugin.FileName)}, and a partial form would keep that.", "Leave it a full override.");
        var changed = new HashSet<string>();
        var (lost, other) = (new List<string>(), new List<string>());
        if (OtherFlags(mine) != OtherFlags(before[^1].Rec)) other.Add("the header's flags");
        var masters = new Layers(before);
        foreach (var p in FieldsOf(mine))
        {
            object? now, was;
            string? language = null;
            try
            {
                FieldCompare.Compared(null, 0, mine, p, out now);
                was = masters.Value(p);
                if (Same(now, was) && (language = OtherLanguage(copies[^1].Plugin, now, was, masters)) == null) continue;
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                throw new EditRefusedException($"{shown}'s {Misread.NameOf(p)} can't be compared with its masters' ({SafeText.OneLine((e.InnerException ?? e).Message)}), so it isn't known whether a partial form would keep it.", "Leave it a full override.");
            }
            bool none = Nothing(now);
            if (none && MayLack(mine, p.Name)) continue;
            (none ? lost : kind.May.Contains(p.Name) ? null : other)?.Add(Misread.NameOf(p) + (language == null ? "" : $" in {language}"));
            changed.Add(p.Name);
        }
        var hidden = Hidden(mine, before, sources);
        if (hidden.FirstOrDefault(h => h.NotCompared) is { } unread) throw new EditRefusedException($"{shown}: {unread.Why}, so it isn't known whether a partial form would keep them.", "Leave it a full override.");
        bool MayHold(string sig) => kind.Holds.Contains(sig) || kind.Lists.Contains(sig);
        if (hidden.FirstOrDefault(h => h.Of.Plugin != ids.Self && h.Fields.Any(f => !MayHold(f.Sig))) is { } set)
            throw new EditRefusedException($"The partial form of {shown} in {SafeText.OneLine(set.Of.Plugin)} sets {Sentence(set.Fields.Select(f => f.Sig).Where(s => !MayHold(s)).Select(SafeText.OneLine).ToList())}, which the library that reads plugins doesn't read, so it isn't known what a partial form in {Self} would keep.", "Leave it a full override.");
        other.AddRange(hidden.Where(h => h.Of.Plugin == ids.Self).SelectMany(h => h.Fields).Select(f => f.Sig).Where(s => !MayHold(s)).Select(SafeText.OneLine));
        if (lost.Count > 0)
            throw new EditRefusedException($"{shown} has no {Sentence(lost, "or")}, and its masters do. A partial form can't take a field away: the masters' value would come back.", "Leave it a full override.");
        if (other.Count > 0)
            throw new EditRefusedException($"{shown} changes {Sentence(other)}, and no official partial form of this type {(kind.May.Length == 0 ? "changes a field" : "does that")}, so nothing shows that the game would use the new value.", "Leave it a full override.");
        return changed;
    }

    public PluginEdit.RecordChange? Change(RawRecord rec) => forms.TryGetValue(rec.Offset, out var f) ? new(rec.FormId, _ => PluginEdit.PackFields(f.Keep)) { Flags = rec.Flags | Flag } : null;

    /// <summary>Tells the diff proof what changes. Problem then looks at the values.</summary>
    public DiffAllowance Allow(DiffAllowance allow)
    {
        foreach (var f in forms.Values) allow.Changed[PluginEdit.DiffKey(ids, f.Rec.FormId)] = "made a partial form";
        return allow;
    }

    /// <summary>What is wrong with the new file's partial forms, or null.</summary>
    /// <param name="file">the new file, under the input's name</param>
    public string? Problem(string file, MasterSet game)
    {
        var wanted = forms.Values.Select(f => (f.Rec.Sig, f.Key)).ToList();
        using var input = Open(inputPath, game);
        using var made = Open(file, game);
        var (was, now) = (Own(input, wanted), Copies(game, made, file, wanted, out var files));
        var old = SourcesOf(game, inputPath)[0];
        old.Load([.. wanted.Select(w => w.Key)]);
        var inputs = new PluginInfo(0, ids.Self, false, [], input);
        foreach (var f in forms.Values)
        {
            var (full, form, layers, masters) = (was[f.Key], now[f.Key][^1].Rec, new Layers(now[f.Key]), new Layers(now[f.Key][..^1]));
            if (!FieldCompare.IsPartial(form)) return $"{f.Shown} isn't a partial form in the new file";
            if (OtherFlags(full) != OtherFlags(form)) return $"{f.Shown} has other flags in the new file";
            foreach (var p in FieldsOf(full))
            {
                try
                {
                    FieldCompare.Compared(null, 0, full, p, out var had);
                    if (Nothing(had) && MayLack(full, p.Name)) continue;
                    var has = layers.Value(p);
                    if (!Same(had, has)) return $"{f.Shown} would have another {Misread.NameOf(p)} as a partial form";
                    if (OtherLanguage(inputs, had, has, masters) is { } language) return $"{f.Shown} would have another {Misread.NameOf(p)} in {language} as a partial form";
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { return $"{f.Shown}'s {Misread.NameOf(p)} can't be proven as a partial form ({SafeText.OneLine((e.InnerException ?? e).Message)})"; }
            }
            // and what Mutagen doesn't read: every field that the form holds is the override's, and what differs from the masters there is in the form
            var (held, stored) = (old.Records[f.Key].Fields, files[0].Records[f.Key].Fields);
            var due = f.Keep.Where(k => k.Type != EditorId).ToList();
            if (stored.Zip(due).FirstOrDefault(p => p.First.Sig != p.Second.Type || !p.First.Data.AsSpan().SequenceEqual(p.Second.Data)) is { First.Sig: { } sig }) return $"{f.Shown} has another {SafeText.OneLine(sig)} in the new file";
            if (stored.Count != due.Count) return $"{f.Shown} has {stored.Count} subrecords in the new file and not {due.Count}";
            foreach (var h in Hidden(full, masters.Copies, [old, .. files.Skip(1)]))
                if (h.NotCompared || h.Fields.Any(x => stored.All(s => s.Sig != x.Sig))) return $"{f.Shown} would lose something as a partial form: {h.Why}";
        }
        return null;
    }
}
