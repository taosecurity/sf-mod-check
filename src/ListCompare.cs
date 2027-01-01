// sf-mod-check: compare two item lists entry by entry (catalog M1-12). Two form lists, containers, leveled lists or
// outfits, in any mix, or one list field (such as Keywords) of any record, in two records or in two plugins' copies of
// one record. It says which entries only one list has, which are in both with another count, level or other value, and
// whether the order differs. Every entry is reported: nothing is cut unless --max asks for it.
// 0.38.1: find --compare (FindCommand.FillCompare).
//
// Entries are matched by the record they name. A record listed several times is matched value by value first, and what
// is left over is paired with the entry that differs least. An entry that names no record (a condition, a text) is
// matched by its whole value. Values are compared as ListValues.cs reads them: a link counts as the record it names, not
// as the number the plugin stores. A form list's conditional entry holds only the place of its entry in the list, so it is
// matched by the record in that place.
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One of the two lists: every copy of its record in load order, as find looks it up, and the load order those
/// copies come from. The two lists may come from two load orders (two builds of one plugin).</summary>
public sealed record ListSide(FormKey Record, IReadOnlyList<(PluginInfo Plugin, IMajorRecordGetter Rec)> Copies, IReadOnlyList<PluginInfo> Plugins, ILinkCache Ids)
{
    /// <summary>The list as it is once this plugin has loaded; null: once every plugin has.</summary>
    public string? Plugin { get; init; }
    /// <summary>Where the list was read, when the plugin's name doesn't tell the two apart (two builds).</summary>
    public string? Source { get; init; }
    /// <summary>What the lookup of the record couldn't read; each line starts with a plugin's file name.</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];
}

/// <summary>Field: the list field to compare. Null takes the item list of a form list, container, outfit or leveled list.</summary>
public sealed record ListCompareSettings(ListSide First, ListSide Second, string? Field = null);

/// <summary>What was compared. Plugin: whose copy it is; From: the plugin the list itself comes from (another one when
/// the copy is a partial form that leaves the field out). Repeats: entries that name a record listed before.</summary>
public sealed record ListInfo(string Name, string Type, string Plugin, string From, string? Source, string Field, int Entries, int Repeats);

/// <summary>One entry. Index counts from 1; a conditional entry has that of its entry in the form list. Values: its count,
/// level and so on. TimesInFirst, TimesInSecond: how often each list has this record.</summary>
public sealed record ListEntryRow(int Index, FormKey? Target, string Name, string Values, int TimesInFirst, int TimesInSecond);

public sealed record ListValueChange(string Name, string First, string Second);

/// <summary>An entry both lists have. Changes: the values that differ (none: the same).</summary>
public sealed record ListPair(ListEntryRow First, ListEntryRow Second, IReadOnlyList<ListValueChange> Changes);

/// <summary>A record the lists name that the load order doesn't have, or has only as deleted or unreadable (or whose plugin couldn't be read in full).</summary>
public sealed record ListGoneRow(FormKey Target, string Why, IReadOnlyList<int> InFirst, IReadOnlyList<int> InSecond);

public sealed class ListCompareResult
{
    /// <summary>Why there is no answer (no such copy or field), or null.</summary>
    public string? Problem;
    public ListInfo? First, Second;
    /// <summary>The plugin, when both lists are one plugin's copy of one record, so that nothing can differ; or null.</summary>
    public string? OneCopy;
    public List<ListEntryRow> OnlyFirst = [], OnlySecond = [];
    public List<ListPair> Changed = [], Same = [];
    /// <summary>In both, but a value couldn't be read, so it isn't known whether they are the same (NotChecked names it).</summary>
    public List<ListPair> Unsure = [];
    /// <summary>Entries that couldn't be read at all and so aren't in any other list here.</summary>
    public int Skipped;
    /// <summary>The entries in both that are outside the longest run the two lists have in the same order.</summary>
    public List<ListPair> Moved = [];
    public List<ListGoneRow> Gone = [];
    /// <summary>What the answer leaves out, one line each (a value only one kind of list has, conditional entries).</summary>
    public List<string> Notes = [];
    /// <summary>What couldn't be read, so that the answer may be wrong; one line each.</summary>
    public List<string> NotChecked = [];
    /// <summary>How many of NotChecked only cost the entries their names.</summary>
    public int NamesNotRead;

    public bool SameEntries => Problem == null && OnlyFirst.Count + OnlySecond.Count + Changed.Count + Unsure.Count + Skipped == 0;
    /// <summary>The same entries with the same values, in another order.</summary>
    public bool OrderOnly => SameEntries && Moved.Count > 0;
    /// <summary>Everything was compared.</summary>
    public bool Complete => Problem == null && Unsure.Count + Skipped == 0 && NotChecked.Count == NamesNotRead;
    public bool Equal => Complete && SameEntries && Moved.Count == 0;
}

public static class ListCompare
{
    const int MaxPairs = 1_000_000;

    /// <summary>A value of an entry. Error: why it couldn't be read.</summary>
    sealed class Val(string name, object? value, ListValues from, string? error = null, object? holder = null)
    {
        /// <summary>The name that is shown; the value is looked up by Mutagen's.</summary>
        public readonly string Name = holder == null ? name : Misread.NameOf(holder.GetType(), name);
        public readonly object? Value = value;
        public readonly string? Error = error;
        PlainValue? plain;
        /// <summary>The value as it is compared.</summary>
        public PlainValue Plain => plain ??= from.Plain(Value, holder, name);
    }

    /// <summary>Key: what the entry is matched by. Target: the record it names, null when it is matched by its whole value (Whole).</summary>
    sealed class Entry(int index, string key, FormKey? target, Val? whole, List<Val> values)
    {
        public readonly int Index = index;
        public readonly string Key = key;
        public readonly FormKey? Target = target;
        public readonly Val? Whole = whole;
        public readonly List<Val> Values = values;
        /// <summary>The data in it that may hold a link nobody knows of.</summary>
        public IEnumerable<byte[]> Unknown => Whole?.Plain.Unknown ?? Values.SelectMany(v => v.Plain.Unknown);
    }

    sealed class Pair(Entry a, Entry b, Difference d)
    {
        public readonly Entry A = a, B = b;
        public readonly Difference D = d;
    }

    sealed class Difference
    {
        public readonly List<(Val A, Val B)> Changed = [];
        public readonly List<string> OnlyOne = [], Unread = [];
    }

    public static ListCompareResult Run(ListCompareSettings s)
    {
        var r = new ListCompareResult();
        var wholes = new Dictionary<PlainValue, string>();
        ListValues? inA = null, inB = null;
        var a = Load(s.First, s.Field, "the first list", wholes, r, ref inA);
        var b = r.Problem == null ? Load(s.Second, s.Field, "the second list", wholes, r, ref inB) : null;
        if (a == null || b == null) return r;
        if (r.First!.Field == nameof(IGenericBaseFormGetter.Components)) SayUnknown(s, r);
        if (s.First.Record == s.Second.Record && ReferenceEquals(s.First.Plugins, s.Second.Plugins) && r.First!.Plugin == r.Second!.Plugin) r.OneCopy = r.First.Plugin;

        if (Match(a, b) is not { } pairs) { r.Problem = $"the lists repeat the same records too often to be compared ({a.Count} and {b.Count} entries)"; return r; }
        var (pairedA, pairedB) = (pairs.Select(p => p.A).ToHashSet(), pairs.Select(p => p.B).ToHashSet());

        var names = new Names(s.First);
        var otherNames = ReferenceEquals(s.First.Plugins, s.Second.Plugins) ? names : new Names(s.Second);
        if (ReferenceEquals(names, otherNames)) names.Read(a.Concat(b)); else { names.Read(a); otherNames.Read(b); }
        foreach (var u in names.Unread.Concat(otherNames.Unread).Distinct()) { r.NotChecked.Add($"names: {u}"); r.NamesNotRead++; }

        var timesA = Times(a);
        var timesB = Times(b);
        ListEntryRow Row(Entry e, Names n) => new(e.Index, e.Target, n.Of(e), n.Values(e), timesA.GetValueOrDefault(e.Key), timesB.GetValueOrDefault(e.Key));
        r.OnlyFirst = a.Where(e => !pairedA.Contains(e)).Select(e => Row(e, names)).ToList();
        r.OnlySecond = b.Where(e => !pairedB.Contains(e)).Select(e => Row(e, otherNames)).ToList();
        SayAlike(r);
        if (r.First!.From != r.Second!.From && a.Where(e => !pairedA.Contains(e)).Concat(b.Where(e => !pairedB.Contains(e))).Concat(pairs.Where(p => p.D.Changed.Count > 0).Select(p => p.A)).Any(e => e.Unknown.Any()))
            r.Notes.Add("entries that differ hold data that is only known as bytes or as a number; a link in it has other bytes in a plugin with other masters, so such an entry can differ although it says the same");
        pairs = pairs.OrderBy(p => p.A.Index).ToList();
        // the conditional entries' own order says nothing; that of the entries they belong to is compared with the items
        var moved = r.First!.Field == nameof(IFormListGetter.ConditionalEntries) ? [] : Moved(pairs);
        foreach (var p in pairs)
        {
            foreach (var u in p.D.Unread) r.NotChecked.Add($"entry {p.A.Index} of the first list and entry {p.B.Index} of the second, {names.Of(p.A)}: {u}");
            var row = new ListPair(Row(p.A, names), Row(p.B, otherNames), p.D.Changed.Select(c => Change(c.A, c.B, names, otherNames)).ToList());
            (row.Changes.Count > 0 ? r.Changed : p.D.Unread.Count > 0 ? r.Unsure : r.Same).Add(row);
            if (moved.Contains(p)) r.Moved.Add(row);
        }
        bool Exists(FormKey k) => s.First.Ids.TryResolveIdentifier(k, out _) || s.Second.Ids.TryResolveIdentifier(k, out _);
        if (r.First!.From != r.Second!.From && pairs.Where(p => p.D.Changed.Count == 0 && p.A.Unknown.Any(d => inA!.NamesAnother(d, inB!, Exists))).Select(p => p.A.Index).ToList() is { Count: > 0 } trap)
            r.Notes.Add($"{(trap.Count == 1 ? "entry" : "entries")} {string.Join(", ", trap)} of the first list {(trap.Count == 1 ? "is" : "are")} counted as the same as in the second, but {(trap.Count == 1 ? "it holds" : "they hold")} "
                + "data that is only known as bytes or as a number; if a link is in it, it can name another record there");
        if (r.First!.From != r.Second!.From && pairs.Where(p => VoiceUnsure(p)).Select(p => p.A.Index).ToList() is { Count: > 0 } voices)
            r.Notes.Add($"the voice file number (WEMFile) of {(voices.Count == 1 ? "entry" : "entries")} {string.Join(", ", voices)} of the first list is counted as the same as in the second, "
                + "but it doesn't say which light or medium plugin's file it is; it can be another plugin's there");
        var known = r.Same.Concat(r.Unsure).ToList();
        SayTextMissing(a.ExceptBy(known.Select(p => p.First.Index), e => e.Index), "the first list", r);
        SayTextMissing(b.ExceptBy(known.Select(p => p.Second.Index), e => e.Index), "the second list", r);
        if (pairs.SelectMany(p => p.D.OnlyOne).Distinct().ToList() is { Count: > 0 } one)
            r.Notes.Add($"not compared, because only one of the two kinds of list has it: {string.Join(", ", one)}");

        foreach (var g in a.Select(e => (e, First: true)).Concat(b.Select(e => (e, First: false)))
                     .Where(x => x.e.Target is { IsNull: false }).GroupBy(x => x.e.Target!.Value))
        {
            // Two load orders may each lack it in their own way, so each list's entries get their own reason.
            foreach (var why in g.GroupBy(x => (x.First ? names : otherNames).Gone(g.Key)).Where(w => w.Key != null))
                r.Gone.Add(new ListGoneRow(g.Key, why.Key!, why.Where(x => x.First).Select(x => x.e.Index).ToList(), why.Where(x => !x.First).Select(x => x.e.Index).ToList()));
        }
        return r;
    }

    /// <summary>A component Mutagen doesn't know isn't among the entries (ReadRepair, 0.38.0), so it is named as not compared. An empty
    /// mark that both copies have is the same in both.</summary>
    static void SayUnknown(ListCompareSettings s, ListCompareResult r)
    {
        static List<ReadRepair.UnknownComponent> Of(ListSide side, ListInfo i) => (FindCommand.UnknownComponents(side.Plugins).GetValueOrDefault(i.From)?[side.Record] ?? []).ToList();
        var (a, b) = (Of(s.First, r.First!), Of(s.Second, r.Second!));
        var marks = a.Where(u => u.IsMark).Select(u => u.Name).Intersect(b.Where(u => u.IsMark).Select(u => u.Name)).ToHashSet(StringComparer.Ordinal);
        foreach (var (which, from, of) in new[] { ("the first list", r.First!.From, a), ("the second list", r.Second!.From, b) })
            foreach (var name in of.Select(u => u.Name).Distinct().Where(n => !marks.Contains(n)))
                r.NotChecked.Add($"{which}: the component {SafeText.OneLine(name)} in {from} isn't compared, because Mutagen doesn't know it");
    }

    /// <summary>Whether two paired entries have equal voice files of which one can be another plugin's.</summary>
    static bool VoiceUnsure(Pair p)
    {
        if (p.A.Whole is { } a && p.B.Whole is { } b) return a.Plain.VoiceUnsure || b.Plain.VoiceUnsure;
        return p.A.Values.Any(x => p.B.Values.Find(v => v.Name == x.Name) is { } y && p.D.Changed.All(c => c.A != x) && (x.Plain.VoiceUnsure || y.Plain.VoiceUnsure));
    }

    // ---- matching ----

    static Dictionary<string, int> Times(List<Entry> l) => l.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

    /// <summary>Pairs the entries of the two lists, each at most once: first the equal ones, along the longest run both
    /// lists have in the same order, so a repeat is matched with the one in its own place; then the other equal ones; then
    /// what is left of a record by the fewest differing values. Null when repeats would make more than MaxPairs pairs to
    /// look at (a surface tree has 65,536 entries).</summary>
    static List<Pair>? Match(List<Entry> a, List<Entry> b)
    {
        // The equal entries both lists start and end with are pairs already.
        var pairs = new List<Pair>();
        bool Equal(Entry x, Entry y)
        {
            if (x.Key != y.Key || Compare(x, y) is not { Changed.Count: 0, Unread.Count: 0 } d) return false;
            pairs.Add(new Pair(x, y, d));
            return true;
        }
        int start = 0, end = 0, most = Math.Min(a.Count, b.Count);
        while (start < most && Equal(a[start], b[start])) start++;
        while (end < most - start && Equal(a[^(end + 1)], b[^(end + 1)])) end++;
        (a, b) = (a[start..^end], b[start..^end]);

        var inB = b.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        if (a.Sum(x => (long)(inB.GetValueOrDefault(x.Key)?.Count ?? 0)) > MaxPairs) return null;
        var equal = new List<Pair>();   // the first list's order, and for one entry the second list's from the end
        var near = new List<Pair>();
        foreach (var x in a)
            foreach (var y in Enumerable.Reverse(inB.GetValueOrDefault(x.Key) ?? []))
            {
                var p = new Pair(x, y, Compare(x, y));
                if (p.D.Changed.Count + p.D.Unread.Count == 0) equal.Add(p);
                else if (x.Target != null || p.D.Changed.Count == 0) near.Add(p);
            }
        var (doneA, doneB) = (new HashSet<Entry>(), new HashSet<Entry>());
        void Take(IEnumerable<Pair> from)
        {
            foreach (var p in from)
                if (!doneA.Contains(p.A) && !doneB.Contains(p.B)) { pairs.Add(p); doneA.Add(p.A); doneB.Add(p.B); }
        }
        Take(LongestRun(equal, p => p.B.Index));
        Take(equal.OrderBy(p => p.A.Index).ThenBy(p => p.B.Index));
        Take(near.OrderBy(p => p.D.Changed.Count + p.D.Unread.Count).ThenBy(p => p.A.Index).ThenBy(p => p.B.Index));
        return pairs;
    }

    static Difference Compare(Entry a, Entry b)
    {
        var d = new Difference();
        if (a.Whole is { } v && b.Whole is { } w)
        {
            if (!Same(v, w, out var bad)) d.Changed.Add((v, w));
            else if (bad != null) d.Unread.Add($"it couldn't be compared ({bad})");
        }
        foreach (var x in a.Values)
        {
            if (b.Values.Find(v => v.Name == x.Name) is not { } y) { d.OnlyOne.Add(x.Name); continue; }
            if ((x.Error ?? y.Error) is { } bad) { d.Unread.Add($"{x.Name} couldn't be read ({bad})"); continue; }
            if (!Same(x, y, out var error)) d.Changed.Add((x, y));
            else if (error != null) d.Unread.Add($"{x.Name} couldn't be compared ({error})");
        }
        d.OnlyOne.AddRange(b.Values.Where(v => a.Values.All(x => x.Name != v.Name)).Select(v => v.Name));
        return d;
    }

    /// <summary>Whether two values are equal. A value that can't be read (error) counts as equal, and the caller says so.</summary>
    static bool Same(Val a, Val b, out string? error)
    {
        error = null;
        try
        {
            if (!(Blank(a.Value) && Blank(b.Value)))
            {
                error = a.Plain.Error ?? b.Plain.Error;
                if (error == null && !a.Plain.Equals(b.Plain)) return false;
            }
            // a text that isn't there reads as no text, so two different ones would look the same
            if (TextMissing(a.Value) || TextMissing(b.Value)) error = "a text in it isn't in the plugin's string files";
            return true;
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { error = e.GetType().Name; return true; }
    }

    /// <summary>Whether a value has a text of a localized plugin that none of its string files has.</summary>
    internal static bool TextMissing(object? v, int depth = 0)
    {
        if (v is ITranslatedStringGetter ts) return ts.String == null && ts is TranslatedString { StringsKey: > 0 };   // number 0 means no text
        if (v is null or string or IFormLinkGetter or IAssetLinkGetter or IEnumerable<byte> || depth > DeepCompare.MaxDepth) return false;
        if (v is IEnumerable e) return e.Cast<object?>().Any(x => TextMissing(x, depth + 1));
        var t = v.GetType();
        return !t.IsValueType && v is not Type && DeepCompare.DiffIgnoringPadding.Properties(t).Any(p => TextMissing(p.GetValue(v), depth + 1));
    }

    /// <summary>The entries that differ only got compared as if a missing text were no text, so the report says which they are.</summary>
    static void SayTextMissing(IEnumerable<Entry> entries, string which, ListCompareResult r)
    {
        static bool Missing(object? v)
        {
            try { return TextMissing(v); }
            catch (Exception e) when (Fatal.Recoverable(e)) { return false; }   // the entry's own line says it can't be read
        }
        var at = entries.Where(e => Missing(e.Whole?.Value) || e.Values.Any(v => Missing(v.Value))).Select(e => e.Index).ToList();
        if (at.Count > 0) r.NotChecked.Add($"{which}: {(at.Count == 1 ? "entry" : "entries")} {string.Join(", ", at)}: a text isn't in the plugin's string files, so it was compared as no text");
    }

    /// <summary>The pairs outside the longest run that both lists have in the same order. pairs: in the first list's order.</summary>
    static HashSet<Pair> Moved(List<Pair> pairs)
    {
        var moved = pairs.ToHashSet();
        moved.ExceptWith(LongestRun(pairs, p => p.B.Index));
        return moved;
    }

    /// <summary>The longest run of pairs whose places go up in both lists. pairs: in the first list's order, place: the one in the second; pairs that
    /// share an entry of the first list go from the second list's end to its start, so at most one of them is taken.</summary>
    internal static List<T> LongestRun<T>(List<T> pairs, Func<T, int> place)
    {
        var tails = new List<int>();   // tails[n]: the pair that ends the best run of n + 1 pairs so far
        var before = new int[pairs.Count];
        for (int i = 0; i < pairs.Count; i++)
        {
            int lo = 0, hi = tails.Count;
            while (lo < hi) { int m = (lo + hi) / 2; if (place(pairs[tails[m]]) < place(pairs[i])) lo = m + 1; else hi = m; }
            before[i] = lo > 0 ? tails[lo - 1] : -1;
            if (lo == tails.Count) tails.Add(i);
            else if (place(pairs[tails[lo]]) != place(pairs[i])) tails[lo] = i;   // the same place: the earlier of two repeats stays
        }
        var run = new List<T>();
        for (int i = tails.Count > 0 ? tails[^1] : -1; i >= 0; i = before[i]) run.Add(pairs[i]);
        run.Reverse();
        return run;
    }

    /// <summary>Entries without a record that read the same in both lists although they differ (a condition's alias
    /// number, for example, isn't in its text): both rows say so.</summary>
    static void SayAlike(ListCompareResult r)
    {
        var alike = r.OnlyFirst.Where(e => e.Target == null).Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        alike.IntersectWith(r.OnlySecond.Where(e => e.Target == null).Select(e => e.Name));
        List<ListEntryRow> Say(List<ListEntryRow> l) => l.Select(e => e.Target == null && alike.Contains(e.Name)
            ? e with { Name = e.Name + " (the other list has one that reads the same, but differs in a part that isn't shown)" } : e).ToList();
        (r.OnlyFirst, r.OnlySecond) = (Say(r.OnlyFirst), Say(r.OnlySecond));
    }

    // ---- reading ----

    static bool Is(PluginInfo p, string name) => p.FileName.Equals(name, StringComparison.OrdinalIgnoreCase);

    static bool Related(PluginInfo p, FormKey k) => Is(p, k.ModKey.FileName.String) || p.Masters.Contains(k.ModKey.FileName.String, StringComparer.OrdinalIgnoreCase);

    /// <summary>The copies of a side's record that count, down to the one that is compared (the last), and the plugins read up to there; or why there is none.
    /// notChecked gets a line for each copy that can't be read. which: "the first list"; what: "the list".</summary>
    internal static (string? Problem, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> Copies, List<PluginInfo> Plugins) Choose(ListSide s, string which, string what, List<string> notChecked)
    {
        var plugins = s.Plugins.ToList();
        var copies = s.Copies.ToList();
        (string?, List<(PluginInfo, IMajorRecordGetter)>, List<PluginInfo>) No(string why) => (why, copies, plugins);
        // the lookup stopped in these plugins, which may have a copy of the record
        bool Partly(PluginInfo p) => Related(p, s.Record) && !s.Copies.Any(c => Is(c.Plugin, p.FileName)) && s.Unread.Any(u => u.StartsWith(p.FileName + " ", StringComparison.OrdinalIgnoreCase));
        if (s.Plugin is { } name)
        {
            // nothing is known about the copy of a plugin that wasn't read
            if (!plugins.Any(p => Is(p, name))) return No($"{name} isn't in this load order, so its copy of {s.Record} wasn't looked for");
            int at = copies.FindLastIndex(c => Is(c.Plugin, name));
            if (at < 0)
            {
                bool cant = plugins.Any(p => Is(p, name) && ReadRepair.LeftOutOf(p.Mod).Contains(s.Record));
                return No(cant ? $"the copy of {s.Record} in {name} can't be read"
                    : plugins.Any(p => Is(p, name) && Partly(p)) ? $"{name} couldn't be read in full, so it isn't known whether it has a copy of {s.Record}"
                    : $"{name} has no copy of {s.Record}" + (copies.Count > 0 ? $"; these plugins have one: {string.Join(", ", copies.Select(c => c.Plugin.FileName))}" : ""));
            }
            copies = copies[..(at + 1)];
            plugins = plugins.Where(p => p.Index <= copies[^1].Plugin.Index).ToList();
        }
        var unread = plugins.Where(p => ReadRepair.LeftOutOf(p.Mod).Contains(s.Record)).Select(p => p.FileName).ToList();
        if (copies.Count == 0) return No(unread.Count > 0 ? $"{s.Record} can't be read in {string.Join(", ", unread)}" : $"{s.Record} isn't in this load order");
        notChecked.AddRange(unread.Select(p => $"{which}: the copy in {p} can't be read, so its changes aren't counted"));

        notChecked.AddRange(plugins.Where(p => Partly(p) && (p.Index > copies[^1].Plugin.Index || FieldCompare.IsPartial(copies[^1].Rec)))
            .Select(p => $"{which}: {p.FileName} couldn't be read in full, so it isn't known whether it changes {what}"));
        return (null, copies, plugins);
    }

    /// <summary>A record as the compares name it: its EditorID, FormKey and name.</summary>
    internal static string Title(FormKey key, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies) =>
        $"{EditorId(copies)} [{key}]" + (FindCommand.GameName(copies) is { } n ? $" \"{n}\"" : "");

    /// <summary>One list's entries, with its ListInfo put in r; null when there is no such list (r.Problem says why).
    /// wholes: the keys of the entries that name no record, the same for both lists. values: what the entries were read with.</summary>
    static List<Entry>? Load(ListSide s, string? field, string which, Dictionary<PlainValue, string> wholes, ListCompareResult r, ref ListValues? values)
    {
        List<Entry>? No(string why) { r.Problem = why; return null; }
        var (none, copies, plugins) = Choose(s, which, "the list", r.NotChecked);
        if (none != null) return No(none);

        var (plugin, rec) = copies[^1];
        var type = Checker.SigOf(rec) ?? rec.Registration.Name;
        var title = Title(s.Record, copies);
        if (rec.IsDeleted) return No($"{type} {title} is marked deleted in {plugin.FileName}");
        var lists = FieldCompare.Fields(rec.GetType()).Where(IsList).ToList();
        var wanted = field ?? ItemList(rec);
        var prop = wanted == null ? null : lists.Find(p => Misread.Is(p, wanted));
        if (prop == null)
            return No($"{type} {title} {(wanted == null ? "is no form list, container, leveled list or outfit, so name the list field to compare with --field" : Misread.NoSuchField(lists, wanted) ?? $"has no list field {wanted}")}; "
                + (lists.Count > 0 ? $"its list fields are {string.Join(", ", lists.Select(Misread.NameOf))}" : "it has none"));

        var from = new HashSet<int>();
        List<object?> items;
        try
        {
            items = FindCommand.GameValue(copies, prop, from) is IEnumerable e ? e.Cast<object?>().ToList() : [];
            values = new ListValues(copies[from.First()].Plugin, s.Plugins);
            if (items.Count > 0 && rec is IPlacedObjectGetter && prop.Name == nameof(IPlacedObjectGetter.SnapLinks)) items = [.. values.Snaps(s.Record)];
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { return No($"{Misread.NameOf(prop)} of {type} {title} can't be read ({e.GetType().Name})"); }
        var source = copies[from.First()].Plugin.FileName;
        if (source != plugin.FileName) r.Notes.Add($"{which}: the copy in {plugin.FileName} is a partial form without {Misread.NameOf(prop)}, so the list comes from {source}");

        var typed = prop.PropertyType.GetGenericArguments().FirstOrDefault()?.Name is { Length: > 3 } t && t.StartsWith("IA", StringComparison.Ordinal) && char.IsUpper(t[2]);
        List<FormKey>? places = null;   // for conditional entries: the records in the list they belong to
        if (items.Count > 0 && rec is IFormListGetter && prop.Name == nameof(IFormListGetter.ConditionalEntries))
            try { places = Places(copies, from.First(), which, r); }
            catch (Exception e) when (Fatal.Recoverable(e)) { return No($"the items of {type} {title} can't be read ({e.GetType().Name}), so it isn't known which its conditional entries belong to"); }
        var entries = new List<Entry>();
        for (int i = 0; i < items.Count; i++)
            try { entries.Add(places != null && items[i] is IFormListConditionalEntryGetter c ? Conditional(c, places, values, wholes, which, r) : Read(i + 1, items[i], typed, values, wholes)); }
            catch (Exception e) when (Fatal.Recoverable(e)) { r.NotChecked.Add($"{which}: {(places != null ? "conditional entry" : "entry")} {i + 1} can't be read ({e.GetType().Name}), so it isn't compared"); r.Skipped++; }

        if (places != null) entries = entries.OrderBy(x => x.Index).ToList();   // in the order of the list, as Match expects

        var info = new ListInfo(title, type, plugin.FileName, source, s.Source, Misread.NameOf(prop), items.Count, entries.Count - entries.Select(x => x.Key).Distinct().Count());
        if (r.First == null) r.First = info; else r.Second = info;
        if (rec is IFormListGetter && prop.Name == nameof(IFormListGetter.Items)) FormListNotes(s.Record, copies, plugins, which, r);
        return entries;
    }

    /// <summary>The records in a form list by place, as the copy that holds the conditional entries (at) has them.</summary>
    static List<FormKey> Places(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, int at, string which, ListCompareResult r)
    {
        var p = copies[^1].Rec.GetType().GetProperty(nameof(IFormListGetter.Items))!;
        List<FormKey> In(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> l) => FindCommand.GameValue(l, p, null) is IEnumerable e ? e.Cast<IFormLinkGetter>().Select(x => x.FormKey).ToList() : [];
        var places = In(copies[..(at + 1)]);
        if (at < copies.Count - 1 && !places.SequenceEqual(In(copies)))
            r.NotChecked.Add($"{which}: a later partial form changes the items but not the conditional entries of {copies[at].Plugin.FileName}, so the records shown are the ones in that plugin's list");
        return places;
    }

    /// <summary>A conditional entry: known by the record in its place (Index, from 0) of the list. A place past the list's end has none.</summary>
    static Entry Conditional(IFormListConditionalEntryGetter c, List<FormKey> places, ListValues values, Dictionary<PlainValue, string> wholes, string which, ListCompareResult r)
    {
        var at = (int)Math.Min(c.Index ?? 0, int.MaxValue - 1);
        if (at < places.Count) return new Entry(at + 1, ListValues.Key(places[at]), places[at], null, [Value("Conditions", () => c.Conditions, values)]);
        r.Notes.Add($"{which}: a conditional entry is for entry {at + 1}, but the list has {S(places.Count, "entry", "entries")}, so it belongs to no record");
        return Read(at + 1, c, false, values, wholes);
    }

    /// <summary>The EditorID the game uses, or the last one a copy has: a copy that deletes the record has none.</summary>
    static string EditorId(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies) =>
        SafeText.OneLine(FindCommand.GameEditorId(copies) ?? copies.LastOrDefault(c => !string.IsNullOrEmpty(c.Rec.EditorID)).Rec?.EditorID) ?? "(no EditorID)";

    /// <summary>The item list a record is known for, or null.</summary>
    static string? ItemList(IMajorRecordGetter rec) => rec switch
    {
        IFormListGetter or IContainerGetter or IOutfitGetter => "Items",
        ILeveledItemGetter or ILeveledNpcGetter or ILeveledBaseFormGetter or ILeveledPackInGetter or ILeveledSpaceCellGetter => "Entries",
        _ => null,
    };

    static bool IsList(PropertyInfo p)
    {
        var t = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
        return typeof(IEnumerable).IsAssignableFrom(t) && t != typeof(string) && !typeof(IEnumerable<byte>).IsAssignableFrom(t)
            && !(t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)) && t.GetInterfaces().All(i => !i.IsGenericType || i.GetGenericTypeDefinition() != typeof(IReadOnlyDictionary<,>))   // looked up by key, not a list
            && !typeof(ITranslatedStringGetter).IsAssignableFrom(t) && !typeof(IFormLinkGetter).IsAssignableFrom(t) && !typeof(IAssetLinkGetter).IsAssignableFrom(t);
    }

    /// <summary>What a form list holds or gets besides its entries: conditional entries, and other lists' entries through
    /// their Add To List field, which the game adds when it loads them.</summary>
    static void FormListNotes(FormKey key, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, List<PluginInfo> plugins, string which, ListCompareResult r)
    {
        try
        {
            var p = copies[^1].Rec.GetType().GetProperty(nameof(IFormListGetter.ConditionalEntries))!;
            if (FindCommand.GameValue(copies, p, null) is IEnumerable e && e.Cast<object?>().Count() is > 0 and var n)
                r.Notes.Add($"{which} also has {n} conditional {(n == 1 ? "entry" : "entries")}, not compared here; --field ConditionalEntries compares {(n == 1 ? "it" : "them")}");
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { r.NotChecked.Add($"{which}: its conditional entries can't be read ({e.GetType().Name})"); }

        var adders = new Dictionary<FormKey, string>();
        foreach (var p in plugins)
            try
            {
                // a plugin can also change a list already found without knowing this one
                if (!Related(p, key) && !adders.Keys.Any(k => Related(p, k))) continue;
                foreach (var f in p.Mod.FormLists)
                {
                    if (FieldCompare.IsPartial(f) && f.AddToList.IsNull) continue;
                    if (!f.IsDeleted && f.AddToList.FormKey == key) adders[f.FormKey] = $"{SafeText.OneLine(f.EditorID) ?? "(no EditorID)"} [{f.FormKey}]";
                    else adders.Remove(f.FormKey);
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { r.NotChecked.Add($"{which}: the form lists in {p.FileName} can't all be read ({e.GetType().Name}), so some may add entries to it"); }
        if (adders.Count > 0)
            r.Notes.Add($"{which}: {adders.Count} other form {(adders.Count == 1 ? "list adds its" : "lists add their")} entries to it in the game (Add To List), not compared here: {string.Join(", ", adders.Values)}");
    }

    /// <param name="typed">the list mixes kinds of entries, so an entry only matches one of its own kind</param>
    static Entry Read(int index, object? v, bool typed, ListValues values, Dictionary<PlainValue, string> wholes)
    {
        if (v is IFormLinkGetter l) return new Entry(index, ListValues.Key(l.FormKey), l.FormKey, null, []);
        if (v is IContainerEntryGetter c)
            return new Entry(index, ListValues.Key(c.Item.Item.FormKey), c.Item.Item.FormKey, null, [Value("Count", () => c.Item.Count, values), Value("Data", () => c.Data, values)]);
        if (v != null && v is not (IConditionGetter or string or IEnumerable) && v.GetType().Namespace?.StartsWith("Mutagen", StringComparison.Ordinal) == true)
        {
            var t = v.GetType();
            var props = FieldCompare.NestedProperties(t);
            var links = Array.FindAll(props, p => typeof(IFormLinkGetter).IsAssignableFrom(p.PropertyType));
            // A leveled entry is known by its Reference, also when that is empty. Any other entry is known by its first
            // link, or when that is empty by a linked reference's Reference or a property's CurveTable. Later links of
            // other types only describe the entry (a quest alias's voices), so it is matched by its whole value then.
            var link = Array.Find(links, p => p.Name == "Reference" && p == links[0]
                || (p == links[0] || p.Name is "Reference" or "CurveTable") && p.GetValue(v) is IFormLinkGetter { IsNull: false });
            if (link?.GetValue(v) is IFormLinkGetter to)
                return new Entry(index, ListValues.Key(to.FormKey) + (typed ? " " + Kind(t) : "") + (link != links[0] ? " " + link.Name : ""), to.FormKey, null,
                    props.Where(p => p != link && !DeepCompare.IsPadding(t, p.Name)).Select(p => Value(p.Name, () => Misread.Get(p, v), values, v)).ToList());
        }
        var whole = new Val("", v, values);
        if (!wholes.TryGetValue(whole.Plain.Group, out var key)) wholes[whole.Plain.Group] = key = $"={wholes.Count}";
        return new Entry(index, key, null, whole, []);
    }

    static string Kind(Type t) => t.Name.Replace("BinaryOverlay", "", StringComparison.Ordinal);

    static Val Value(string name, Func<object?> get, ListValues values, object? holder = null)
    {
        try
        {
            return new Val(name, get() switch
            {
                short n when name == "Count" => (long)(ushort)n,   // a leveled entry's count: Mutagen reads it as signed
                short n => (long)n,
                int n => (long)n,
                IExtraDataGetter x => values.Typed(x),
                var v => v,
            }, values, null, holder);
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { return new Val(name, null, values, (e.InnerException ?? e).GetType().Name); }
    }

    /// <summary>Whether a value is absent: null, an empty list or text, or a link to nothing.</summary>
    static bool Blank(object? v)
    {
        try { return v == null || v is IFormLinkGetter or IEnumerable && FieldCompare.IsEmpty(v); }
        catch (Exception e) when (Fatal.Recoverable(e)) { return false; }   // a list whose first entry can't be read is not empty
    }

    // ---- names and values as text ----

    /// <summary>The names of the records a side's entries point to, looked up as find looks up a record.</summary>
    sealed class Names(ListSide side)
    {
        readonly Dictionary<FormKey, FindCommand.Match> found = [];
        public readonly List<string> Unread = [];

        public void Read(IEnumerable<Entry> entries)
        {
            var wanted = entries.Select(e => e.Target).OfType<FormKey>().Where(k => !k.IsNull).ToHashSet();
            if (wanted.Count == 0) return;
            foreach (var m in FindCommand.Copies(wanted, [], side.Plugins.ToList(), Unread)) found[m.Key] = m;
        }

        string Link(IFormLinkGetter l) => FindCommand.LinkText(l, side.Ids);

        public string Of(Entry e)
        {
            if (e.Target is not { } k) return Text(e.Whole!.Value);
            if (k.IsNull) return "(no record)";
            if (!found.TryGetValue(k, out var m)) return Engine(k) is { } made ? $"{made} [{k}]" : $"[{k}] ({Gone(k)})";
            var name = FindCommand.GameName(m.Copies);
            return $"{m.Type} {EditorId(m.Copies)} [{k}]{(name != null ? $" \"{name}\"" : "")}{(Gone(k) is { } why ? $" ({why})" : "")}";
        }

        /// <summary>Why the game doesn't have the record, or can't be said to have it; null when it does.</summary>
        public string? Gone(FormKey k)
        {
            var won = found.GetValueOrDefault(k)?.Winner;
            if (side.Plugins.LastOrDefault(p => p.Index > (won?.Plugin.Index ?? -1) && ReadRepair.LeftOutOf(p.Mod).Contains(k)) is { } cant) return $"its copy in {cant.FileName} can't be read";
            if (won is { } w) return w.Rec.IsDeleted ? $"marked deleted in {w.Plugin.FileName}" : null;
            if (Engine(k) != null) return null;
            var owner = k.ModKey.FileName.String;
            if (!side.Plugins.Any(p => Is(p, owner))) return $"{owner} isn't loaded";
            return Unread.Any(u => u.StartsWith(owner + " ", StringComparison.OrdinalIgnoreCase)) ? $"not found, but {owner} couldn't be read in full" : $"{owner} has no such record";
        }

        public string Values(Entry e) => string.Join(", ", e.Values
            .Where(v => v.Error != null || !Blank(v.Value) && !(v.Name == "ChanceNone" && FieldCompare.IsEmpty(v.Value)))
            .Select(v => $"{v.Name} {Shown(v)}"));

        public string Shown(Val v) => v.Error != null ? $"(unreadable: {v.Error})" : Blank(v.Value) ? "none" : Text(v.Value);

        string Text(object? v, int depth = 0)
        {
            try
            {
                if (v is Noggog.Percent p) return (p.Value * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";
                if (FindTree.LeafText(v, Link, out var skip, new(true)) is { } leaf) return leaf;
                if (skip) return "none";
                if (depth >= FindTree.MaxDepth) return "(too deep to show)";
                if (v is IEnumerable e) return "[" + string.Join("; ", e.Cast<object?>().Select(x => Text(x, depth + 1))) + "]";
                var t = v!.GetType();
                return Kind(t) + " {" + string.Join(", ", FieldCompare.NestedProperties(t).Where(x => !DeepCompare.IsPadding(t, x.Name))
                    .Select(x => (Name: Misread.NameOf(x), Value: Misread.Get(x, v))).Where(x => !Blank(x.Value)).Select(x => $"{x.Name} {Text(x.Value, depth + 1)}")) + "}";
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { return $"(unreadable: {(e.InnerException ?? e).GetType().Name})"; }
        }
    }

    /// <summary>The type and EditorID of a record the engine makes at run time, which no plugin has; null for any other.</summary>
    static string? Engine(FormKey k) => Checker.EngineForms.Value.TryGetValue((k.ModKey.FileName.String.ToLowerInvariant(), k.ID), out var e) ? $"{e.Sig} {e.EditorId}".Trim() : null;

    static ListValueChange Change(Val a, Val b, Names na, Names nb)
    {
        var (x, y) = (na.Shown(a), nb.Shown(b));
        return x == y ? new(a.Name, x, y + " (they differ in a part that isn't shown)") : new(a.Name, x, y);
    }

    // ---- output ----

    static string S(int n, string one, string many) => $"{n.ToString(CultureInfo.InvariantCulture)} {(n == 1 ? one : many)}";

    public static string Summary(ListCompareResult r)
    {
        if (r.Problem != null) return SafeText.OneLine(r.Problem);
        var text = r.OrderOnly ? $"the same {S(r.Same.Count, "entry", "entries")} in another order, {r.Moved.Count} moved"
            : r.SameEntries ? $"no difference found, {S(r.Same.Count, "entry", "entries")}"
            : $"{r.OnlyFirst.Count} only in the first list, {r.OnlySecond.Count} only in the second, {r.Changed.Count} in both with other values, {r.Same.Count} the same"
              + (r.Unsure.Count > 0 ? $", {r.Unsure.Count} in both that couldn't be compared in full" : "") + (r.Skipped > 0 ? $", {S(r.Skipped, "entry", "entries")} that couldn't be read" : "")
              + (r.Moved.Count > 0 ? $", {r.Moved.Count} moved" : "");
        return text + (r.OneCopy != null ? $" (both are the copy in {SafeText.OneLine(r.OneCopy)})" : "") + (r.NotChecked.Count > 0 ? $"; {S(r.NotChecked.Count, "thing", "things")} not checked" : "");
    }

    /// <summary>The text after RESULT: the verdict, then Summary.</summary>
    public static string ResultText(ListCompareResult r) => (r.Problem != null ? "LISTS NOT COMPARED"
        : r.OnlyFirst.Count + r.OnlySecond.Count + r.Changed.Count > 0 ? "LISTS DIFFERENT"
        : !r.Complete ? "LISTS NOT COMPARED IN FULL"
        : r.OrderOnly ? "LISTS IN ANOTHER ORDER" : "LISTS THE SAME") + ": " + Summary(r);

    /// <summary>The report. Every entry that differs is listed (max: at most this many in each part, 0 = all; the rest are
    /// counted); the ones that are the same are only counted here, and Json lists them too.</summary>
    public static List<string> Lines(ListCompareResult r, int max = 0)
    {
        var o = new List<string>();
        if (r.Problem != null) return o;
        void Head(string which, ListInfo i) => o.Add($"{which} {i.Type} {i.Name}, {i.Field} in {i.Plugin}{(i.Source != null ? $" ({i.Source})" : "")}: "
            + S(i.Entries, "entry", "entries") + (i.Repeats > 0 ? $", {i.Repeats} of them {(i.Repeats == 1 ? "a repeat" : "repeats")}" : ""));
        Head("first: ", r.First!);
        Head("second:", r.Second!);
        void Part(string title, int count, IEnumerable<string> lines, bool all = false)
        {
            if (count == 0) return;
            o.Add($"{title} ({count}):");
            o.AddRange((all || max == 0 ? lines : lines.Take(max)).Select(l => "  " + l));
            if (!all && max > 0 && count > max) o.Add($"  ... and {count - max} more (--max 0 or --json lists them all)");
        }
        string Entry(ListEntryRow e) => $"entry {e.Index}: {e.Name}{(e.Values.Length > 0 ? ", " + e.Values : "")}"
            + (e.TimesInFirst > 0 && e.TimesInSecond > 0 || e.TimesInFirst + e.TimesInSecond > 1 ? $" (listed {S(e.TimesInFirst, "time", "times")} in the first, {e.TimesInSecond} in the second)" : "");
        string Where(ListPair p) => p.First.Index == p.Second.Index ? $"entry {p.First.Index}" : $"entry {p.First.Index} -> {p.Second.Index}";
        Part("only in the first list", r.OnlyFirst.Count, r.OnlyFirst.Select(Entry));
        Part("only in the second list", r.OnlySecond.Count, r.OnlySecond.Select(Entry));
        Part("in both with other values, first -> second", r.Changed.Count,
            r.Changed.Select(p => $"{Where(p)}: {p.First.Name}: {string.Join("; ", p.Changes.Select(c => $"{c.Name} {c.First} -> {c.Second}"))}"));
        Part("in both, but not compared in full (see not checked)", r.Unsure.Count, r.Unsure.Select(p => $"{Where(p)}: {p.First.Name}"));
        if (r.OrderOnly) o.Add("only the order differs: both lists have the same entries with the same values");
        Part("moved, first -> second", r.Moved.Count, r.Moved.Select(p => $"{Where(p)}: {p.First.Name}"));
        if (r.Same.Count > 0) o.Add($"the same in both: {S(r.Same.Count, "entry", "entries")} (--json lists them)");
        Part("records the lists name that aren't there or can't be read", r.Gone.Count, r.Gone.Select(g => $"[{g.Target}]: {g.Why} ("
            + string.Join("; ", new[] { Places("first", g.InFirst), Places("second", g.InSecond) }.Where(x => x.Length > 0)) + ")"));
        Part("notes", r.Notes.Count, r.Notes, all: true);
        Part("not checked", r.NotChecked.Count, r.NotChecked, all: true);
        return o.Select(l => SafeText.OneLine(l)).ToList();

        static string Places(string which, IReadOnlyList<int> at) => at.Count == 0 ? "" : $"{which} list, {(at.Count == 1 ? "entry" : "entries")} {string.Join(", ", at)}";
    }

    public static JsonObject Json(ListCompareResult r)
    {
        static JsonArray Arr<T>(IEnumerable<T> l, Func<T, JsonNode?> f) => new(l.Select(f).ToArray());
        static JsonObject? Info(ListInfo? i) => i == null ? null : new JsonObject
        {
            ["name"] = i.Name, ["type"] = i.Type, ["plugin"] = i.Plugin, ["listFrom"] = i.From, ["source"] = i.Source,
            ["field"] = i.Field, ["entries"] = i.Entries, ["repeats"] = i.Repeats,
        };
        static JsonObject Entry(ListEntryRow e) => new()
        {
            ["index"] = e.Index, ["formKey"] = e.Target is { IsNull: false } k ? k.ToString() : null, ["name"] = e.Name, ["values"] = e.Values,
            ["timesInFirst"] = e.TimesInFirst, ["timesInSecond"] = e.TimesInSecond,
        };
        static JsonObject Pair(ListPair p) => new()
        {
            ["first"] = Entry(p.First), ["second"] = Entry(p.Second),
            ["changes"] = Arr(p.Changes, c => new JsonObject { ["name"] = c.Name, ["first"] = c.First, ["second"] = c.Second }),
        };
        return new JsonObject
        {
            ["problem"] = r.Problem,
            ["first"] = Info(r.First),
            ["second"] = Info(r.Second),
            ["orderOnly"] = r.OrderOnly,
            ["onlyFirst"] = Arr(r.OnlyFirst, Entry),
            ["onlySecond"] = Arr(r.OnlySecond, Entry),
            ["changed"] = Arr(r.Changed, Pair),
            ["moved"] = Arr(r.Moved, Pair),
            ["same"] = Arr(r.Same, Pair),
            ["unsure"] = Arr(r.Unsure, Pair),
            ["skipped"] = r.Skipped,
            ["gone"] = Arr(r.Gone, g => new JsonObject { ["formKey"] = g.Target.ToString(), ["why"] = g.Why, ["inFirst"] = Arr(g.InFirst, i => i), ["inSecond"] = Arr(g.InSecond, i => i) }),
            ["notes"] = Arr(r.Notes, n => n),
            ["notChecked"] = Arr(r.NotChecked, n => n),
        };
    }
}
