// sf-mod-check find --compare --every-field (0.43.0): every field of two records of one type, or of two plugins' copies of one
// record, side by side. Both records are read as find --full reads them (FindTree, with nothing cut), and each value that
// differs is one line. Each field is also compared as --versions compares it, but every number exactly, and the plugin files are
// compared where Mutagen knows less than they hold (ItmFields.Between). A field is "the same" only when nothing differs in
// any of the three. What couldn't be read is never called the same: it is listed as not checked, and the run ends with exit 2.
//
// The entries of two lists are matched first where they are equal, then by what names an entry (its ID, its index, the
// record it links to), then by their place. So one more entry at the front doesn't make every entry after it differ.
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One value that differs. First, Second: what each record holds there, null for nothing; of an entry that only moved, its place in each.</summary>
/// <param name="Moved">the entry that is the same in both, in another place; null for any other line</param>
/// <param name="Note">the end of Second that says something about the line (DetailLine.Note), so it is never cut</param>
internal sealed record PairLine(string Path, string? First, string? Second, string? Moved = null, string Note = "");

/// <summary>One field that differs in some value.</summary>
internal sealed record PairField(string Name, List<PairLine> Lines);

internal sealed class FieldPairs
{
    /// <summary>Why nothing was compared, or null.</summary>
    public string? Problem;
    /// <summary>Each record: its type, name and FormKey, and the plugins its values come from.</summary>
    public string First = "", Second = "";
    public List<PairField> Differ = [];
    /// <summary>The fields that hold the same, apart from those that neither record has.</summary>
    public List<(string Name, TreeNode Value)> Same = [];
    public List<string> Notes = [], NotChecked = [];
    /// <summary>The fields that one of the records has and that are never compared: what the Creation Kit makes anew when it saves a worldspace.</summary>
    public List<string> LeftOut = [];

    public int Lines => Differ.Sum(f => f.Lines.Count);
    public bool Complete => Problem == null && NotChecked.Count == 0;

    /// <summary>The text after RESULT.</summary>
    public string ResultText
    {
        get
        {
            if (Problem != null) return $"FIELDS NOT COMPARED: {SafeText.OneLine(Problem)}";
            return (Differ.Count > 0 ? $"FIELDS DIFFERENT: {Localize.Count(Lines, "difference")} in {Localize.Count(Differ.Count, "field")}" : Complete ? "FIELDS THE SAME: no difference found" : "FIELDS NOT COMPARED IN FULL: no difference found")
                + $", {Localize.Count(Same.Count, "field")} the same" + (LeftOut.Count > 0 ? $"; {Localize.Count(LeftOut.Count, "field")} left out" : "") + (NotChecked.Count > 0 ? $"; {Localize.Count(NotChecked.Count, "thing")} not checked" : "");
        }
    }
}

internal static class FindPair
{
    /// <param name="fill">what find --full does to one match, with nothing cut</param>
    public static FieldPairs Run(ListSide first, ListSide second, LoadOrderSetup lo, Action<FindCommand.Match> fill)
    {
        var r = new FieldPairs();
        if (Load(first, "the first record", r, fill) is not { } a || Load(second, "the second record", r, fill) is not { } b) return r;
        (r.First, r.Second) = (Head(a), Head(b));
        if (a.Type != b.Type)
        {
            r.Problem = $"{a.Key} is of type {a.Type} and {b.Key} of type {b.Type}, and --every-field compares two records of one type; to compare one list of these two, such as Keywords, give --field Keywords in place of --every-field";
            return r;
        }
        var opened = Fields(a, b, lo, first.Ids, r);
        try { Stored(a, b, lo, opened, r); }
        catch (Exception e) when (Fatal.Recoverable(e)) { r.NotChecked.Add($"the parts that only the plugin files show couldn't be compared ({(e.InnerException ?? e).GetType().Name}: {SafeText.OneLine((e.InnerException ?? e).Message)})"); }
        if (a.Winner.Rec.GetType() == b.Winner.Rec.GetType() && (a.Winner.Rec, b.Winner.Rec) is var (ra, rb) && (a.Key != b.Key || a.Winner.Plugin != b.Winner.Plugin))
            foreach (var n in FieldCompare.MadeAnew)
                try { if (ra.GetType().GetProperty(n) is { } p && (!FieldCompare.IsEmpty(p.GetValue(ra)) || !FieldCompare.IsEmpty(p.GetValue(rb)))) r.LeftOut.Add(n); }
                catch (Exception e) when (Fatal.Recoverable(e)) { r.NotChecked.Add($"{n} couldn't be read ({(e.InnerException ?? e).GetType().Name})"); }
        if (r.LeftOut.Count > 0) r.Notes.Add($"left out: {string.Join(", ", r.LeftOut)}, which the Creation Kit makes anew when it saves a worldspace; --versions doesn't compare them either");
        if (a.Winner.Rec switch { IQuestGetter => "topics, branches and scenes", IDialogTopicGetter => "lines", ICellGetter => "references and navmeshes", IWorldspaceGetter => "cells", _ => null } is { } kids)
            r.Notes.Add($"the {kids} in the two are records of their own and aren't compared here");
        return r;

        static string Head(FindCommand.Match m) => $"{m.Type} {ListCompare.Title(m.Key, m.Copies)}, the copy in {m.Winner.Plugin.FileName}"
            + (m.FieldsFrom.Count > 0 ? $", a partial form; the fields it leaves out are from {string.Join(", ", m.FieldsFrom)}" : "");
    }

    /// <summary>One record with its whole tree; null when it can't be compared (r.Problem says why).</summary>
    static FindCommand.Match? Load(ListSide side, string which, FieldPairs r, Action<FindCommand.Match> fill)
    {
        var (none, copies, _) = ListCompare.Choose(side, which, "the record", r.NotChecked);
        if (none == null && copies[^1].Rec.IsDeleted) none = $"{ListCompare.Title(side.Record, copies)} is marked deleted in {copies[^1].Plugin.FileName}";
        if ((r.Problem = none) != null) return null;
        var m = new FindCommand.Match { Key = side.Record, Copies = copies };
        fill(m);
        return m;
    }

    // ---- the fields ----

    /// <summary>The rules of --versions (DeepCompare.Conflict) without Mutagen's own Equals, which takes two numbers that are nearly equal for one.</summary>
    static readonly DeepCompare Exact = new()
    {
        EqualsFirst = false, WalkValueTypeLists = true, TypesByEquals = true, EmptyByEquals = true, HiddenLinks = true, OwnersByMeaning = true,
        SelectProperties = FieldCompare.NestedProperties,
    };

    /// <summary>The rules of --versions, where no text and an empty one are the same.</summary>
    static readonly DeepCompare Alike = new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, HiddenLinks = true, OwnersByMeaning = true, NoTextIsEmpty = true,
        SelectProperties = FieldCompare.NestedProperties,
    };

    /// <summary>What a compare of two trees finds. Hidden: two values that differ in what the nodes don't show. Texts: the same English text, where only
    /// one of the two plugins is localized: a difference in every other language, as --versions says.</summary>
    /// <param name="Localized">whether the first is the localized one; null when both are or neither is</param>
    sealed record Found(List<PairLine> Lines, List<PairLine> Hidden, List<PairLine> Texts, bool? Localized)
    {
        /// <summary>The places where only padding differs.</summary>
        public int Padding;
    }

    /// <summary>The lines of --versions for two values that differ and whose trees are alike. None when only a link to nothing or an empty text beside none
    /// tells them apart, which the game takes for the same.</summary>
    static List<PairLine> Unseen(string path, Func<TriageDetail, List<DetailLine>> walk, object? a, object? b)
    {
        var lines = walk(new() { WholeValues = true, Limit = int.MaxValue, Packed = true }).Select(l => new PairLine(l.Path, l.Kind == TriageDetail.Added ? null : l.Before, l.Kind == TriageDetail.Removed ? null : l.After, Note: l.Note)).Where(l => l.First != l.Second).ToList();
        if (lines.Count == 0 && !Alike.Eq(a, b, 0)) lines.Add(new(path, "(differs in a part that isn't shown)", "(differs in a part that isn't shown)"));
        return lines;
    }

    /// <summary>Compares the fields Mutagen knows. True when packed data could be opened, so that it isn't compared again in the files.</summary>
    static bool Fields(FindCommand.Match a, FindCommand.Match b, LoadOrderSetup lo, Mutagen.Bethesda.Plugins.Cache.ILinkCache ids, FieldPairs r)
    {
        bool copies = a.Key == b.Key, oneHolder = a.Winner.Plugin == b.Winner.Plugin && a.FieldsFrom.Count + b.FieldsFrom.Count == 0;
        var (pa, pb) = (FieldCompare.Fields(a.Winner.Rec.GetType()).ToDictionary(p => p.Name), FieldCompare.Fields(b.Winner.Rec.GetType()).ToDictionary(p => p.Name));
        List<string> elsewhere = [], unsure = [];
        bool opened = false;
        foreach (var name in pa.Keys.Union(pb.Keys).OrderBy(n => n is "EditorID" ? 0 : n is "Name" ? 1 : 2))
        {
            if (name == "EditorID" && !copies) continue;   // two records never share one; the head lines have both
            var (p, q) = (pa.GetValueOrDefault(name), pb.GetValueOrDefault(name));
            var shown = Misread.NameOf((p ?? q)!);
            var (x, y) = (Node(a, p, shown), Node(b, q, shown));
            bool oneType = p != null && q != null && p.PropertyType == q.PropertyType;
            bool? localized = null;
            try { if (oneType && RecordVersions.Localized(Value(a, p!).Of.Plugin) is var la && la != RecordVersions.Localized(Value(b, q!).Of.Plugin)) localized = la; }
            catch (Exception e) when (Fatal.Recoverable(e)) { }   // the values are read again below, and it is said there
            var found = new Found([], [], [], localized);
            var (lines, texts) = (found.Lines, found.Texts);
            bool whole = AllShown(x, "first") & AllShown(y, "second");
            try
            {
                Diff(shown, x, y, found);
                // the same test as --versions. What it finds and the tree doesn't show is listed as --versions lists it
                if (oneType)
                {
                    var (va, vb) = (Value(a, p!), Value(b, q!));
                    if (PackedData.IsField(name, p!.PropertyType))
                    {
                        (va.Value, vb.Value, var shownInside) = RecordVersions.OpenPacked(p, va.Value, vb.Value, () => va.Of, () => vb.Of);
                        opened |= shownInside;
                    }
                    bool same = Exact.Eq(va.Value, vb.Value, 0);
                    if (!same) lines.AddRange(found.Hidden);
                    // junk beside a real difference gets no line, as in --versions; alone it gets one below
                    if (!same && lines.Count > 0 && found.Padding > 0) r.Notes.Add($"{shown}: also differs in {Localize.Count(found.Padding, "place")} only in padding (Mutagen's Unused members), which the game doesn't read");
                    if (!same && lines.Count == 0 && whole)
                    {
                        lines.AddRange(Unseen(shown, d => d.Field(p, va.Value, vb.Value, null).Lines, va.Value, vb.Value));
                        if (lines.Count == 0) { same = true; if (texts.Count == 0) elsewhere.Add($"{shown} (stored in two ways that show alike)"); }
                    }
                    if (same && lines.Count > 0) { elsewhere.Add($"{shown} ({string.Join("; ", lines.Take(3).Select(l => Text(l, new(true))))}{(lines.Count > 3 ? $"; and {lines.Count - 3} more" : "")})"); lines.Clear(); }
                    lines.AddRange(texts);
                    if (same && !oneHolder && va.Value != null)
                    {
                        var (la, lb) = (new ListValues(va.Of.Plugin, lo.Plugins), new ListValues(vb.Of.Plugin, lo.Plugins));
                        if (la.Plain(va.Value).Unknown.Any(d => la.NamesAnother(d, lb, k => ids.TryResolveIdentifier(k, out _)))) unsure.Add(shown);
                    }
                }
                // a whole number and a decimal one, say, which can look alike
                else if (p != null && q != null && (x ?? y) != null)
                {
                    if (x is { Children: null, NotShown: false } && y is { Children: null, NotShown: false }) { lines.Clear(); lines.Add(new(shown, $"{x.Text} ({Kind(p.PropertyType)})", $"{y.Text} ({Kind(q.PropertyType)})")); }
                    else if (lines.Count == 0) lines.Add(new(shown, Kind(p.PropertyType), Kind(q.PropertyType)));
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { r.NotChecked.Add($"{shown} couldn't be compared ({(e.InnerException ?? e).GetType().Name})"); whole = false; }
            if (lines.Count > 0) r.Differ.Add(new(shown, lines));
            else if (whole && (x ?? y) is { } one) r.Same.Add((shown, one));

            bool AllShown(TreeNode? n, string which)
            {
                int before = r.NotChecked.Count;
                void Look(string path, TreeNode at)
                {
                    if (at.NotShown) r.NotChecked.Add($"{path} of the {which}: {at.Text}");
                    foreach (var c in at.Children ?? []) Look(Join(path, c.Name), c);
                }
                if (n != null) Look(shown, n);
                return r.NotChecked.Count == before;
            }
        }
        if (elsewhere.Count > 0) r.Notes.Add($"counted as the same, because the game takes both for one value: {string.Join(", ", elsewhere)}");
        if (unsure.Count > 0)
            r.Notes.Add($"{string.Join(", ", unsure)}: counted as the same, but {(unsure.Count == 1 ? "it holds" : "they hold")} data that is only known as bytes or as a number; if a link is in it, it can name another record in the other plugin");
        return opened;

        // what a field of this type holds, in words that tell any two types apart
        static string Kind(Type t) => (Nullable.GetUnderlyingType(t) ?? t) is var u && u == typeof(float) || u == typeof(double) ? "a decimal number" : u == typeof(int) ? "a whole number" : u == typeof(uint) ? "a whole number without a sign"
            : u == typeof(bool) ? "true or false" : u == typeof(string) || typeof(ITranslatedStringGetter).IsAssignableFrom(u) ? "a text"
            : u.IsGenericType ? $"{u.Name.Split('`')[0]} of {string.Join(", ", u.GetGenericArguments().Select(Kind))}" : u.DeclaringType is { } outer ? $"{outer.Name}.{u.Name}" : u.Name;
    }

    static (object? Value, (PluginInfo Plugin, IMajorRecordGetter Rec) Of) Value(FindCommand.Match m, System.Reflection.PropertyInfo p)
    {
        var from = new HashSet<int>();
        var value = FindCommand.GameValue(m.Copies, p, from);
        var of = m.Copies[from.Max()];
        return (HiddenCompare.Field(of.Rec, p.Name, value), of);
    }

    /// <summary>A field's part of the tree, which has the EditorID and the name in the heading instead.</summary>
    static TreeNode? Node(FindCommand.Match m, System.Reflection.PropertyInfo? p, string shown)
    {
        if (p == null) return null;
        if (p.Name is not ("EditorID" or "Name")) return m.Tree!.Find(n => n.Name == shown);
        string? text;
        object? value = null;
        bool unread = false;
        try { text = FindTree.LeafText(value = FindCommand.GameValue(m.Copies, p, null), _ => "", out _, new(true)); }
        catch (Exception e) when (Fatal.Recoverable(e)) { (text, unread) = ($"(unreadable: {e.GetType().Name})", true); }
        return text == null ? null : new() { Name = shown, Text = text, NotShown = unread || text == FindTree.NoText, Value = value };
    }

    // ---- two trees ----

    /// <summary>Adds a line for each value that differs below two nodes of the same name. A value that isn't shown gives none: it is among the not checked.</summary>
    static void Diff(string path, TreeNode? a, TreeNode? b, Found into)
    {
        if (a is { NotShown: true } || b is { NotShown: true }) return;
        if (a is { Children: { } x } && b is { Children: { } y } && a.IsList == b.IsList)
        {
            if (a.IsList && !a.ByPlace) { Lists(path, x, y, into); return; }
            // a name can come twice (a keyed part of packed data), and then the first is matched with the first
            var rest = y.ToList();
            foreach (var n in x)
            {
                var at = rest.FindIndex(o => o.Name == n.Name);
                Diff(Join(path, n.Name), n, at < 0 ? null : rest[at], into);
                if (at >= 0) rest.RemoveAt(at);
            }
            foreach (var n in rest) Diff(Join(path, n.Name), null, n, into);
            Members(path, a.Value, b.Value, into);
        }
        else if (a is { Children: null } && b is { Children: null })
        {
            if (!SameText(a.Text, b.Text)) into.Lines.Add(new(path, a.Text, b.Text));
            else if (a.Value == null || b.Value == null) return;
            else if (a.Value is Noggog.Percent s && b.Value is Noggog.Percent t && s.Value != t.Value) into.Lines.Add(new(path, FindTree.Share(s, all: true), FindTree.Share(t, all: true)));
            else if (!Exact.Eq(a.Value, b.Value, 0)) 
            {
                var unseen = Unseen(path, d => d.Field(path, a.Value, b.Value, null).Lines, a.Value, b.Value);
                if (unseen is [{ Second: { } text }] && text.EndsWith(TriageDetail.PaddingOnly, StringComparison.Ordinal)) into.Padding++;
                else into.Hidden.AddRange(unseen);
            }
            else if (into.Localized is { } first && a.Value is ITranslatedStringGetter) into.Texts.Add(new(path, a.Text + Languages(first), b.Text + Languages(!first)));
        }
        else
        {
            // where one has nothing and the other values, the values say it
            if (a != null && (a.Text != FindTree.Empty || b == null)) Leaves(path, a, true, into.Lines);
            if (b != null && (b.Text != FindTree.Empty || a == null)) Leaves(path, b, false, into.Lines);
        }

        static string Languages(bool localized) => localized ? " (localized)" : " (one text for every language)";
    }

    /// <summary>The members of two objects that their nodes leave out (Mutagen's padding) or give as numbers that can name another record in each plugin.</summary>
    static void Members(string path, object? a, object? b, Found into)
    {
        if (a == null || b == null || a is PackedGroup or System.Collections.IEnumerable || a.GetType() != b.GetType()) return;
        foreach (var p in FieldCompare.NestedProperties(a.GetType()).Where(p => DeepCompare.IsPadding(a.GetType(), p.Name) || HiddenMembers.MayHold(a, p.Name)))
            try
            {
                var (x, y) = HiddenCompare.Shown(p, a, b);
                if (DeepCompare.IsPadding(a.GetType(), p.Name)) { if (!Exact.Eq(x, y, 0)) into.Padding++; }
                else if (Join(path, Misread.NameOf(p)) is var at && !Exact.Eq(x, y, 0) && !into.Lines.Exists(l => l.Path == at || l.Path.StartsWith(at + ".", StringComparison.Ordinal) || l.Path.StartsWith(at + "[", StringComparison.Ordinal))) into.Hidden.Add(new(at, TriageDetail.Show(x, true), TriageDetail.Show(y, true)));
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { }   // the compare of the whole field reads it too, and says so
    }

    static string Join(string path, string name) => name.StartsWith('[') ? path + name : $"{path}.{name}";

    /// <summary>Every value below a node that only one of the two records has.</summary>
    static void Leaves(string path, TreeNode n, bool first, List<PairLine> into)
    {
        if (n.NotShown) return;
        if (n.Children is not { Count: > 0 }) into.Add(first ? new(path, n.Text ?? "", null) : new(path, null, n.Text ?? ""));
        else foreach (var c in n.Children) Leaves(Join(path, c.Name), c, first, into);
    }

    static void Lists(string path, List<TreeNode> a, List<TreeNode> b, Found into)
    {
        var pairs = new List<(int A, int B)>();
        int start = 0, end = 0, most = Math.Min(a.Count, b.Count);
        while (start < most && Same(a[start], b[start])) start++;
        while (end < most - start && Same(a[^(end + 1)], b[^(end + 1)])) end++;
        var (restA, restB) = (Enumerable.Range(start, a.Count - end - start).ToList(), Enumerable.Range(start, b.Count - end - start).ToList());
        var (sa, ka) = Known(a, restA);
        var (sb, kb) = Known(b, restB);
        // in a list of plain numbers the place says what a number is
        if (a.Count != b.Count || !a.Concat(b).All(n => n.Children == null && n.Text is { Length: > 0 } t && (char.IsAsciiDigit(t[0]) || t[0] == '-' || t is "True" or "False")))
        {
            Match(i => sa[i], i => sb[i]);
            Match(i => ka[i], i => kb[i]);
        }
        Match(i => ka[i] == null ? "" : null, i => kb[i] == null ? "" : null);
        pairs.Sort();
        var inOrder = ListCompare.LongestRun(pairs, p => p.B).Select(p => p.A).ToHashSet();
        var with = pairs.ToDictionary(p => p.A, p => p.B);
        for (int i = 0; i < a.Count; i++)
        {
            int j = i < start ? i : i >= a.Count - end ? i + b.Count - a.Count : with.GetValueOrDefault(i, -1);
            if (j < 0) { Leaves($"{path}[{i}]", a[i], true, into.Lines); continue; }
            if (with.ContainsKey(i) && !inOrder.Contains(i)) into.Lines.Add(new(path, $"[{i}]", $"[{j}]", KeyOf(a[i], shown: true) ?? (a[i].Children == null ? a[i].Text : null) ?? "an entry"));
            Diff($"{path}[{i}{(i == j ? "" : $" -> {j}")}]", a[i], b[j], into);
        }
        foreach (var j in restB) Leaves($"{path}[{j}]", b[j], false, into.Lines);

        // the values of the entries left as one text, and what names each
        static (Dictionary<int, string> Values, Dictionary<int, string?> Keys) Known(List<TreeNode> l, List<int> left) => (left.ToDictionary(i => i, i => Canon(l[i])), left.ToDictionary(i => i, i => KeyOf(l[i])));

        // pairs what is left: the first entry with a key and the first with the same one in the other list, and so on
        void Match(Func<int, string?> keyA, Func<int, string?> keyB)
        {
            var at = restB.Where(j => keyB(j) != null).GroupBy(j => keyB(j)!).ToDictionary(g => g.Key, g => new Queue<int>(g));
            var found = new HashSet<int>();
            restA.RemoveAll(i =>
            {
                if (keyA(i) is not { } k || !at.TryGetValue(k, out var same) || !same.TryDequeue(out var j)) return false;
                pairs.Add((i, j));
                return found.Add(j);
            });
            restB.RemoveAll(found.Contains);
        }
    }

    static readonly Regex Record = new(@"\[[0-9A-F]{6}:[^\]]+\]", RegexOptions.CultureInvariant);

    /// <summary>A text with the plugin names of its records in small letters: two plugins can write one master's name in two ways.</summary>
    static string? Plain(string? text) => text == null || !text.Contains('[') ? text : Record.Replace(text, m => m.Value.ToLowerInvariant());
    static bool SameText(string? a, string? b) => a == b || Plain(a) == Plain(b);

    /// <summary>Whether two nodes hold the same: what their Canon says, without making it.</summary>
    static bool Same(TreeNode a, TreeNode b) => SameText(a.Text, b.Text) && a.IsList == b.IsList && (a.Children?.Count ?? 0) == (b.Children?.Count ?? 0)
        && (a.Children ?? []).Zip(b.Children ?? []).All(c => (a.IsList || c.First.Name == c.Second.Name) && Same(c.First, c.Second));

    /// <summary>A node with all its values as one text: two nodes with the same one hold the same.</summary>
    static string Canon(TreeNode n)
    {
        var s = new StringBuilder();
        void Put(TreeNode x)
        {
            s.Append(Plain(x.Text)).Append('\n');
            foreach (var c in x.Children ?? []) { if (!x.IsList) s.Append(c.Name).Append('='); Put(c); }
            s.Append('\v');
        }
        Put(n);
        return s.ToString();
    }

    static readonly string[] Names = ["ID", "Index", "Stage", "Name", "EditorID", "ScriptName", "Key"];
    static readonly Regex IsLink = new(@"\[[0-9A-F]{6}:[^\]]+\]\z", RegexOptions.CultureInvariant);

    /// <summary>What names an entry: its ID, index or name, or else the first record it links to; null when nothing does.</summary>
    /// <param name="shown">as it is printed, and not for a comparison</param>
    static string? KeyOf(TreeNode n, bool shown = false)
    {
        foreach (var name in Names)
            if (n.Children?.Find(c => c.Name == name && c.Children == null) is { Text: { } text }) return $"{name} {(shown ? text : Plain(text))}";
        return Link(n);

        string? Link(TreeNode n) => n.Children == null ? n.Text is { } t && IsLink.IsMatch(t) ? shown ? t : Plain(t) : null : n.Children.Select(Link).FirstOrDefault(l => l != null);
    }

    // ---- what only the plugin files show ----

    /// <summary>The fields Mutagen doesn't know, and those it reads in part, of the two full copies the records are built on.</summary>
    static void Stored(FindCommand.Match a, FindCommand.Match b, LoadOrderSetup lo, bool opened, FieldPairs r)
    {
        static int Full(FindCommand.Match m) => Math.Max(0, m.Copies.FindLastIndex(c => !FieldCompare.IsPartial(c.Rec)));
        var (fa, fb) = (Full(a), Full(b));
        var (ca, cb) = (a.Copies[fa], b.Copies[fb]);
        if (ca == cb && a.Copies.Count == b.Copies.Count) return;   // one copy
        var need = a.Copies.Skip(fa).Concat(b.Copies.Skip(fb)).Distinct().ToList();
        var sources = ItmFields.Sources(lo.Plugins, p => need.Any(c => c.Plugin == p)).ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var s in sources.Values) s.Load(new[] { a.Key, b.Key }.Distinct().ToList());
        foreach (var c in need.Where(c => c != ca && c != cb))
        {
            var held = sources[c.Plugin.FileName].Records[c.Rec.FormKey].InUnknown;
            var unknown = PatchFields.NotWritten(c.Rec, sources[c.Plugin.FileName], known: true).Concat(held[true].Select(f => f.Sig)).Concat(held[false].Select(f => f.Sig).Intersect(ItmFields.ReadInPart)).Distinct().ToList();
            if (unknown.Count > 0) r.NotChecked.Add($"the partial form in {c.Plugin.FileName} holds {string.Join(", ", unknown)}, which Mutagen doesn't know in full, so that part wasn't compared");
        }
        foreach (var f in ItmFields.Between(ca.Rec, sources[ca.Plugin.FileName], cb.Rec, sources[cb.Plugin.FileName], onePlugin: ca.Plugin == cb.Plugin, whole: true).Where(f => !(opened && f.Sig == "REFL")))
            r.Differ.Add(new(f.Sig, [new(f.Sig, f.From == ItmFields.None ? null : f.From, f.To == ItmFields.None ? null : f.To)]));
    }

    // ---- output ----

    static string Text(PairLine l, CutShort cut) => l.Moved != null ? $"{l.Path}: moved from {l.First} to {l.Second}: {cut.Text(l.Moved, RecordVersions.MaxTextValue)}"
        : l.Second == null ? $"{l.Path}: only in the first: {cut.Text(l.First!, RecordVersions.MaxTextValue)}"
        : l.First == null ? $"{l.Path}: only in the second: {cut.Text(l.Second, RecordVersions.MaxTextValue, l.Note)}"
        : $"{l.Path}: {cut.Text(l.First, RecordVersions.MaxTextValue)} -> {cut.Text(l.Second, RecordVersions.MaxTextValue, l.Note)}";

    /// <summary>The report. max: at most this many differences, 0 for all. full: the fields that are the same with their values, not only their names.</summary>
    public static List<string> Lines(FieldPairs r, int max, bool full, CutShort cut)
    {
        var o = new List<string>();
        o.Add($"first:  {SafeText.OneLine(r.First)}");
        o.Add($"second: {SafeText.OneLine(r.Second)}");
        var all = r.Differ.SelectMany(f => f.Lines).ToList();
        o.AddRange((max > 0 ? all.Take(max) : all).Select(l => "  " + SafeText.OneLine(Text(l, cut))));
        if (max > 0 && all.Count > max) o.Add($"  ... and {all.Count - max} more (--max 0 or --json lists them all)");
        if (r.Same.Count > 0)
        {
            o.Add($"the same in both ({r.Same.Count}): " + (full ? "" : string.Join(", ", r.Same.Select(s => s.Name))));
            if (full) o.AddRange(FindTree.Lines(r.Same.ConvertAll(s => s.Value), 0, "  ", cut: cut));
        }
        o.AddRange(r.Notes.Select(n => "note: " + SafeText.OneLine(n)));
        o.AddRange(r.NotChecked.Select(n => "not checked: " + SafeText.OneLine(n)));
        if (cut.Values > 0) o.Add(cut.Note);
        return o;
    }

    /// <summary>The JSON view: every difference, with both values whole.</summary>
    public static JsonObject Json(FieldPairs r, bool full)
    {
        static JsonArray Texts(IEnumerable<string> l) => new(l.Select(t => (JsonNode?)SafeText.OneLine(t)).ToArray());
        var o = new JsonObject { ["result"] = r.ResultText[..r.ResultText.IndexOf(':')].ToLowerInvariant(), ["complete"] = r.Complete };
        if (r.Problem != null) { o["problem"] = SafeText.OneLine(r.Problem); return o; }
        (o["first"], o["second"]) = (SafeText.OneLine(r.First), SafeText.OneLine(r.Second));
        o["differences"] = new JsonArray(r.Differ.SelectMany(f => f.Lines.Select(l =>
        {
            var d = new JsonObject { ["field"] = f.Name, ["path"] = l.Path, ["first"] = l.First, ["second"] = l.Second };
            if (l.Moved != null) d["moved"] = l.Moved;
            return (JsonNode?)d;
        })).ToArray());
        o["same"] = Texts(r.Same.Select(s => s.Name));
        if (full) o["sameValues"] = FindTree.Json(r.Same.ConvertAll(s => s.Value));
        (o["leftOut"], o["notes"], o["notChecked"]) = (Texts(r.LeftOut), Texts(r.Notes), Texts(r.NotChecked));
        return o;
    }
}
