// sf-mod-check find --full (0.20.0): every nested value of a record as a tree of nodes. The text view and the JSON view
// both print from the same nodes, so they can't drift apart. Design: NOTES.md "Step 3 design", the "--full" part.
// What prints: every member except null objects, null links, empty strings, empty lists and empty byte arrays; numbers,
// enums and booleans print even when 0 or false. Mutagen's padding members (Unused, Unused2, a condition's CTDA padding)
// are left out. Links print as "EditorID [FormKey]", conditions as one line each, byte arrays as their length and up to
// 64 bytes in hex. Packed data (0.42.0) prints as the values in it (PackedData), the empty ones too: only the data has their names.
// An entry that is found by a key (a package's data, a race's body slots) prints as its key and its value (0.43.0), and a text
// that none of the plugin's string files has as a leaf that says so.
// Caps: 12 levels deep, 20,000 nodes per record (JSON), 2,000 text lines per record; --max 0 lifts them (0.37.1).
using System.Collections;
using System.Globalization;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One node of a --full tree: a member or a list entry ("[i]"). A leaf has Text and no Children; a list has
/// Text "(N entries)" and its entries as Children; an object has no Text and its members as Children.</summary>
internal sealed class TreeNode
{
    public required string Name;
    public string? Text;
    public List<TreeNode>? Children;
    public bool IsList;
    /// <summary>The text says why the value isn't shown, and not what it is.</summary>
    public bool NotShown;
    /// <summary>A list whose places have a meaning: the male and the female value of a field.</summary>
    public bool ByPlace;
    /// <summary>The value itself, for a compare (CutShort.Exact): two can differ in what their nodes don't show.</summary>
    public object? Value;
}

internal static class FindTree
{
    /// <summary>The caps (settable from tests; restore them afterwards).</summary>
    internal static int MaxDepth = 12, MaxLines = 2000, MaxNodes = 20000;
    public const int MaxBytesShown = 64;
    /// <summary>The depth with --max 0: far past any record, and below the 64 levels System.Text.Json writes.</summary>
    const int MaxDepthAll = 50;

    sealed class Budget { public required int Left, Depth; public required CutShort Cut; public int NotShown; }

    /// <summary>The record's tree: its top-level fields (as find's fields block, EditorID and Name in the heading, child
    /// records left out) and everything below them. NotShown counts the nodes past the node cap. 0.32.0 (partial-winner
    /// guard): get reads a top-level field (find passes FindCommand.GameValue, so a partial winning copy's left-out
    /// fields come from the earlier copy, and packed data opened with that copy's masters); without it, the record's own value. cut: counts the values cut short.</summary>
    public static (List<TreeNode> Nodes, int NotShown) Build(IMajorRecordGetter rec, Func<IFormLinkGetter, string> link,
                                                             Func<System.Reflection.PropertyInfo, object?>? get = null, CutShort? cut = null)
    {
        cut ??= new();
        var b = new Budget { Left = cut.All ? int.MaxValue : MaxNodes, Depth = cut.All ? MaxDepthAll : MaxDepth, Cut = cut };
        var nodes = new List<TreeNode>();
        var t = rec.GetType();
        // 0.36.0: a cell's owner first; after its large blocks it fell past the text view's line cap
        foreach (var p in FieldCompare.Fields(t).OrderBy(p => rec is ICellGetter && p.Name == nameof(ICellGetter.Ownership) ? 0 : 1))
        {
            if (p.Name is "EditorID" or "Name" || DeepCompare.IsPadding(t, p.Name)) continue;
            object? v;
            try { v = Misread.Value(null, p.Name, get != null ? get(p) : FieldCompare.Get(p, rec)); }
            catch (Exception e) when (Fatal.Recoverable(e)) { Add(nodes, new TreeNode { Name = Misread.NameOf(p), Text = $"(unreadable: {e.GetType().Name})", NotShown = true }, b); continue; }
            Walk(Misread.NameOf(p), v, link, 0, false, b, nodes);
        }
        return (nodes, b.NotShown);
    }

    /// <summary>0.36.0: says at the place `path` leads to that the value isn't the record's own: a partial form left it out,
    /// and Mutagen gives it as empty or 0 (FieldCompare.HeldInPart).</summary>
    public static void MarkLeftOut(List<TreeNode> nodes, string[] path, string text)
    {
        for (int i = 0; i < path.Length; i++)
        {
            var n = nodes.Find(x => x.Name == path[i]);
            if (n is null) nodes.Add(n = new TreeNode { Name = path[i] });
            if (i == path.Length - 1) { n.Text = text; n.Children = null; n.IsList = false; n.NotShown = true; return; }
            nodes = n.Children ??= new();
        }
    }

    /// <summary>Adds a leaf while the budget lasts; past it the leaf is counted as not shown.</summary>
    static int Add(List<TreeNode>? into, TreeNode leaf, Budget b)
    {
        if (into == null) return 1;
        if (b.Left <= 0) { b.NotShown++; return 1; }
        b.Left--;
        into.Add(leaf);
        return 1;
    }

    /// <summary>Walks one value and returns how many nodes it makes (0 when it is left out). into == null counts only
    /// (past the node cap): nothing is kept and links aren't named.</summary>
    static int Walk(string name, object? v, Func<IFormLinkGetter, string> link, int depth, bool entry, Budget b, List<TreeNode>? into)
    {
        string? leaf;
        bool unread = false;
        v = Keyed(v) ?? v;
        try
        {
            leaf = LeafText(v, into == null ? null : link, out var skip, into == null || b.Left <= 0 ? null : b.Cut);
            if (skip) return entry ? Add(into, new TreeNode { Name = name, Text = Empty }, b) : 0;
        }
        catch (Exception x) when (Fatal.Recoverable(x)) { (leaf, unread) = ($"(unreadable: {x.GetType().Name})", true); }
        if (leaf != null) return Add(into, new TreeNode { Name = name, Text = leaf, NotShown = unread || leaf == NoText, Value = b.Cut.Exact ? v : null }, b);

        // a list or a Mutagen object: a node with children
        if (depth >= b.Depth)
        {
            if (into != null && b.Left > 0) b.Cut.Count();
            return Add(into, new TreeNode { Name = name, Text = $"(deeper than {b.Depth} levels, not shown)", NotShown = true }, b);
        }
        bool counting = into == null || b.Left <= 0;
        TreeNode? node = null;
        if (!counting) { node = new TreeNode { Name = name, Children = new(), Value = b.Cut.Exact ? v : null }; b.Left--; into!.Add(node); }
        var kids = node?.Children;
        int made = 0;
        if (v is IEnumerable e)
        {
            List<object?> items;
            try { items = e.Cast<object?>().ToList(); }
            catch (Exception x) when (Fatal.Recoverable(x))
            {
                if (node != null) { node.Children = null; (node.Text, node.NotShown) = ($"(unreadable: {x.GetType().Name})", true); }
                return Counted(1);
            }
            if (node != null) { (node.IsList, node.ByPlace) = (true, FieldCompare.IsGendered(v!.GetType())); node.Text = $"({items.Count} {(items.Count == 1 ? "entry" : "entries")})"; }
            for (int i = 0; i < items.Count; i++) made += Walk($"[{i}]", items[i], link, depth + 1, true, b, kids);
            return Counted(1 + made);
        }
        var t = v!.GetType();
        if (v is PackedGroup group)
            foreach (var (part, value) in group.Parts) made += Walk(SafeText.OneLine(part), value, link, depth + 1, true, b, kids);
        else foreach (var p in FieldCompare.NestedProperties(t))
        {
            if (DeepCompare.IsPadding(t, p.Name)) continue;
            object? pv;
            try { pv = PackedData.Open(v, Misread.Get(p, v)); }
            catch (Exception x) when (Fatal.Recoverable(x)) { made += Add(kids, new TreeNode { Name = Misread.NameOf(p), Text = $"(unreadable: {x.GetType().Name})", NotShown = true }, b); continue; }
            made += Walk(Misread.NameOf(p), pv, link, depth + 1, false, b, kids);
        }
        if (made == 0)
        {
            // nothing in it to print: left out like a null object (a list entry says Empty)
            if (node != null) { into!.Remove(node); b.Left++; }
            return entry ? Add(into, new TreeNode { Name = name, Text = Empty }, b) : 0;
        }
        return Counted(1 + made);

        int Counted(int n)
        {
            // the point where building stopped: this node and everything below it are not shown
            if (into != null && node == null) b.NotShown += n;
            return n;
        }
    }

    /// <summary>The key and the value of an entry that is found by its key, with the value's kind where one list has several (a package's data); null for
    /// any other value.</summary>
    internal static PackedGroup? Keyed(object? v)
    {
        if (v?.GetType() is not { IsGenericType: true } t || t.GetGenericTypeDefinition() != typeof(KeyValuePair<,>)) return null;
        var (key, value) = (t.GetProperty("Key")!.GetValue(v), t.GetProperty("Value")!.GetValue(v));
        List<(string Name, object? Value)> parts = value is IAPackageDataGetter ? [("Key", key), ("Type", value.GetType().Name.Replace("BinaryOverlay", "")), ("Value", value)] : [("Key", key), ("Value", value)];
        return new(parts, parts.Select(p => p.Name));
    }

    /// <summary>A share as a percentage, with at most four decimals as `edit` shows it, or all of them. Mutagen's own text is a whole percentage.</summary>
    internal static string Share(Noggog.Percent share, bool all = false) => (share.Value * 100).ToString(all ? "R" : "0.####", CultureInfo.InvariantCulture) + "%";

    /// <summary>The leaf of a list entry that holds nothing.</summary>
    internal const string Empty = "(empty)";

    /// <summary>The leaf of a text that the plugin has by number and none of its string files holds. No text a plugin has looks like it: those print in quotes.</summary>
    internal const string NoText = "(a text that isn't in the plugin's string files)";

    /// <summary>A value's leaf text, or null when it has children (a list or a Mutagen object). skip: an empty value,
    /// left out. link == null (counting only): links aren't named. cut: what may be cut, texts at maxText characters.</summary>
    internal static string? LeafText(object? v, Func<IFormLinkGetter, string>? link, out bool skip, CutShort? cut = null, int maxText = TriageDetail.MaxValue)
    {
        skip = false;
        cut ??= new();
        switch (v)
        {
            case null: skip = true; return null;
            case ITranslatedStringGetter ts:
                if (ListCompare.TextMissing(ts)) return NoText;
                if (string.IsNullOrEmpty(ts.String)) { skip = true; return null; }
                return cut.Quoted(SafeText.OneLine(ts.String), maxText);
            case IAssetLinkGetter al:
                if (string.IsNullOrEmpty(al.GivenPath)) { skip = true; return null; }
                return cut.Quoted(SafeText.OneLine(al.GivenPath), maxText);
            case IFormLinkGetter fl:
                if (fl.IsNull) { skip = true; return null; }
                return link?.Invoke(fl) ?? "";
            case FormKey key: return SafeText.OneLine(key.ToString());   // the record's own, with --where "FormKey = ..."
            case string s:
                if (s.Length == 0) { skip = true; return null; }
                return cut.Quoted(SafeText.OneLine(s), maxText);
            case IConditionGetter c: return link == null ? "" : FindCommand.ConditionText(c, link);
            case Guid g:
                // the plain GUID, as before 0.23.0 (the JSON view keeps it); the text view adds the manifest form (Lines)
                return g.ToString();
            case IEnumerable<byte> bytes:
            {
                var arr = bytes.ToArray();
                if (arr.Length == 0) { skip = true; return null; }
                bool part = !cut.All && arr.Length > MaxBytesShown;
                if (part) cut.Count();
                var hex = string.Join(" ", (part ? arr.Take(MaxBytesShown) : arr).Select(x => x.ToString("X2", CultureInfo.InvariantCulture)));
                return $"({arr.Length} bytes) {hex}{(part ? " ..." : "")}";
            }
            case IEnumerable list:
                if (!list.Cast<object?>().Any()) skip = true;
                return null;
            case PackedGroup: return null;
            case Noggog.Percent share when cut.Exact: return Share(share);
        }
        var t = v.GetType();
        if (v is Enum named) return FindWhere.EnumText(named);   // 0.40.0: a set with a bit that has no name was one number here, and names in find --where
        if (t.IsPrimitive || v is decimal) return SafeText.OneLine(Convert.ToString(v, CultureInfo.InvariantCulture));
        if (t.Namespace?.StartsWith("Mutagen") != true) return SafeText.OneLine(v.ToString());
        return null;
    }

    /// <summary>0.23.0, text view only: a sound GUID (a SoundReference's Start or Stop, a WWED's Start or End) also in
    /// the form a Wwise bank manifest (.json) writes it, so it can be looked up there (.NET's own form never matches).
    /// The JSON view keeps the plain GUID, as before (code review 0.23.0 round 2). Quoted strings never parse.</summary>
    static string ManifestForm(TreeNode n) =>
        n.Children == null && Guid.TryParseExact(n.Text, "D", out var g) && g != Guid.Empty
            ? $" (manifest form {AssetFiles.SoundGuidText(AssetFiles.SoundGuid(g))})" : "";

    /// <summary>The text view: two spaces per level from indent, at most MaxLines lines, then one line with how many more
    /// and how to see them (0.37.1: --max 0, which lifts the limit; 0.30.0: --stages when the record is a quest).</summary>
    public static List<string> Lines(List<TreeNode> nodes, int notShown, string indent, bool quest = false, CutShort? cut = null)
    {
        cut ??= new();
        var all = new List<string>();
        void Put(TreeNode n, string ind)
        {
            all.Add(n.Children == null || n.IsList ? $"{ind}{n.Name}: {n.Text}{ManifestForm(n)}" : $"{ind}{n.Name}:");
            if (n.Children != null) foreach (var c in n.Children) Put(c, ind + "  ");
        }
        foreach (var n in nodes) Put(n, indent);
        if (cut.All || all.Count <= MaxLines && notShown == 0) return all;
        var more = Math.Max(0, all.Count - MaxLines) + notShown;
        var kept = all.Take(MaxLines).ToList();
        kept.Add($"{indent}... and {more} more line{(more == 1 ? "" : "s")} not shown ({cut.Shows} them all" +
                 (quest ? ", and --stages shows its stages, log entries and objectives" : "") + ")");
        return kept;
    }

    /// <summary>The JSON view: an object node is an object of its members, a list an array, a leaf its text.</summary>
    public static JsonObject Json(List<TreeNode> nodes)
    {
        var o = new JsonObject();
        foreach (var n in nodes) o[Unique(o, n.Name)] = Node(n);
        return o;
    }

    static JsonNode? Node(TreeNode n)
    {
        if (n.Children == null) return n.Text;
        if (n.IsList) return new JsonArray(n.Children.Select(Node).ToArray());
        return Json(n.Children);
    }

    static string Unique(JsonObject o, string name)
    {
        if (!o.ContainsKey(name)) return name;
        for (int i = 2; ; i++) if (!o.ContainsKey($"{name}#{i}")) return $"{name}#{i}";
    }
}
