// The values of one record as a tree, for the rename compare (RenameDiff.cs). FindTree prints a record and cuts long
// values, long lists and deep ones; here nothing is cut, because the trees are compared. Each leaf keeps what the file
// says (Raw) and what it should be after the rename (Match): only Match counts for equality. The members are the ones
// `diff` compares (FieldCompare.Fields, then DeepCompare.DiffIgnoringPadding), and a script or script property is found
// by its name, not its place.
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

enum NodeShape { Leaf, Object, List, Named }

sealed class RenameNode
{
    /// <summary>A member's name as Mutagen has it: the compare finds a member by it.</summary>
    public string Name = "";
    /// <summary>The name the report has for it (Misread.NameOf), when it is another one.</summary>
    public string? Shown;
    public string Label => Shown ?? Name;
    public NodeShape Shape;
    /// <summary>A leaf's value as the file has it, or the kind of an object.</summary>
    public string Raw = "";
    /// <summary>The value the new build should have.</summary>
    public string Match = "";
    /// <summary>A line's voice file, as the new build should have it. Match has only its number, because the plugin isn't always known.</summary>
    public VoiceFile? Sound;
    /// <summary>The record a link names.</summary>
    public RecKey? Link;
    public List<RenameNode> Kids = [];
    /// <summary>A rename (or a renumbered link) changed something in here.</summary>
    public bool Mapped;
    /// <summary>Something in here couldn't be read, so nothing is said about it: it is neither equal nor a change.</summary>
    public bool Unread;
    /// <summary>How many values in here are set to something else than nothing, 0 or false.</summary>
    public int Values;
    public int Hash;

    public RenameNode? Kid(string name) => Kids.Find(k => k.Name == name);

    public RenameNode Done()
    {
        // scripts and script properties count in any order
        if (Shape == NodeShape.Named) Kids = Kids.OrderBy(k => k.Kid("Name")?.Match, StringComparer.Ordinal).ThenBy(k => k.Hash).ToList();
        var h = new HashCode();
        h.Add(Shape);
        h.Add(Match, StringComparer.Ordinal);
        foreach (var k in Kids)
        {
            if (Shape == NodeShape.Object) h.Add(k.Name, StringComparer.Ordinal);
            h.Add(k.Hash);
            Mapped |= k.Mapped;
            Unread |= k.Unread;
            Values += k.Values;
        }
        Hash = h.ToHashCode();
        return this;
    }

    public bool Matches(RenameNode o) => Match == o.Match && Equals(Sound, o.Sound);

    public static bool Same(RenameNode a, RenameNode b)
    {
        if (a.Unread || b.Unread || a.Hash != b.Hash || a.Shape != b.Shape || !a.Matches(b) || a.Kids.Count != b.Kids.Count) return false;
        for (int i = 0; i < a.Kids.Count; i++)
            if (a.Shape == NodeShape.Object && a.Kids[i].Name != b.Kids[i].Name || !Same(a.Kids[i], b.Kids[i])) return false;
        return true;
    }

    /// <summary>The whole value on one line; the report cuts it (RenameDiff.Window).</summary>
    public string Show()
    {
        var b = new System.Text.StringBuilder();
        void Put(RenameNode n)
        {
            if (n.Shape == NodeShape.Leaf) { b.Append(n.Raw); return; }
            bool list = n.Shape != NodeShape.Object;
            b.Append(list ? "[" : n.Raw + "{");
            for (int i = 0; i < n.Kids.Count; i++)
            {
                if (i > 0) b.Append(", ");
                if (!list) b.Append(n.Kids[i].Label).Append('=');
                Put(n.Kids[i]);
            }
            b.Append(list ? "]" : "}");
        }
        Put(this);
        return b.ToString();
    }
}

sealed class RenameTree
{
    const int CompressedFlag = 0x40000;
    /// <summary>What a text should be after the rename; the flag is true for a text a player reads.</summary>
    public required Func<string, bool, string> Text;
    /// <summary>What a link is compared by, how it is shown, the record it names, and whether the rename changed it.</summary>
    public required Func<FormKey, (string Match, string Shown, RecKey Key, bool Mapped)> Link;
    /// <summary>The voice file of the new build that one of this build is.</summary>
    public required Func<HiddenLink, HiddenLink> Voice;
    /// <summary>The record's links that Mutagen gives as a number or as bytes.</summary>
    public required DiffLinks.View Links;
    public required Action TextMissing;
    /// <summary>The fields that couldn't be read, with the reason.</summary>
    public readonly List<string> Unread = [];

    /// <summary>The record's fields, without its EditorID.</summary>
    public RenameNode Build(IMajorRecordGetter rec)
    {
        var t = rec.GetType();
        var root = new RenameNode { Shape = NodeShape.Object, Match = Kind(t), Raw = Kind(t) };
        foreach (var p in FieldCompare.Fields(t))
        {
            if (p.Name == "EditorID" || DeepCompare.IsPadding(t, p.Name)) continue;
            Member(root, rec, p.Name, () => p.Name == "MajorRecordFlagsRaw" && p.GetValue(rec) is int flags ? flags & ~CompressedFlag : Misread.Get(p, rec), Misread.NameOf(p), 0);
        }
        return root.Done();
    }

    static string Kind(Type t) => t.Name.Replace("BinaryOverlay", "");

    void Member(RenameNode into, object holder, string name, Func<object?> get, string path, int depth)
    {
        RenameNode? n;
        try
        {
            var v = get();
            n = Links.Parts(name == "" ? null : holder, name, v) is { } parts ? Linked(parts, v is string) : Node(v, path, depth, DeepCompare.NamedList(holder.GetType(), name));
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            var why = (e as TargetInvocationException)?.InnerException ?? e;
            Unread.Add($"{path} ({why.GetType().Name}: {SafeText.OneLine(why.Message)})");
            n = NotRead();
        }
        if (n == null) return;
        (n.Name, n.Shown) = (name, Misread.NameOf(holder.GetType(), name));
        into.Kids.Add(n);
    }

    static readonly Dictionary<Type, Type?> linkOrIndex = [];

    static Type? LinkOrIndex(Type t)
    {
        if (!linkOrIndex.TryGetValue(t, out var i))
            linkOrIndex[t] = i = t.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition().Name == "IFormLinkOrIndexGetter`1");
        return i;
    }

    static RenameNode NotRead() => new RenameNode { Raw = "(not read)", Unread = true }.Done();

    static RenameNode Leaf(string raw, bool set) => new RenameNode { Raw = raw, Match = raw, Values = set ? 1 : 0 }.Done();

    RenameNode String(string s, bool shown)
    {
        var to = Text(s, shown);
        return new RenameNode { Raw = $"\"{s}\"", Match = $"\"{to}\"", Mapped = to != s, Values = s.Length > 0 ? 1 : 0 }.Done();
    }

    RenameNode? LinkNode(FormKey fk)
    {
        if (fk.IsNull) return null;
        var (match, shown, key, mapped) = Link(fk);
        return new RenameNode { Raw = shown, Match = match, Link = key, Mapped = mapped, Values = 1 }.Done();
    }

    /// <summary>A value with such links in it.</summary>
    /// <param name="text">whether the parts between them are text</param>
    RenameNode Linked(IReadOnlyList<object> parts, bool text)
    {
        var nodes = parts.Select(p =>
        {
            if (p is HiddenLink { Voice: { } sound } file)
            {
                var to = Voice(file);
                return new RenameNode { Raw = file.Text, Match = $"voice file {sound.File:X6}", Sound = to.Voice, Mapped = to != file, Values = 1 }.Done();
            }
            if (p is HiddenLink link) return LinkNode(link.Key)!;
            return text ? String((string)p, false) : Leaf($"({((string)p).Length / 2:N0} bytes) {p}", ((string)p).Trim('0').Length > 0);
        }).ToList();
        return nodes.Count == 1 ? nodes[0] : new RenameNode { Shape = NodeShape.List, Kids = nodes }.Done();
    }

    static string Number(object v) => v switch
    {
        float f => (f == 0 ? 0f : f).ToString("R", CultureInfo.InvariantCulture),   // -0 is 0
        double d => (d == 0 ? 0d : d).ToString("R", CultureInfo.InvariantCulture),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture)!,
    };

    /// <summary>One value; null when there is none.</summary>
    RenameNode? Node(object? v, string path, int depth, bool named)
    {
        switch (v)
        {
            case null: return null;
            case ITranslatedStringGetter ts:
                if (ts.String is { } text) return String(text, true);
                if (ts is not TranslatedString { StringsKey: > 0 }) return null;   // number 0 means no text
                TextMissing();
                return NotRead();
            case string s: return String(s, false);
            case IAssetLinkGetter al: return String(al.GivenPath, false);
            case IFormLinkGetter fl: return fl.FormKeyNullable is { IsNull: true } no ? Leaf(no.ToString(), false) : LinkNode(fl.FormKey);   // Null (0) and None (FFFFFFFF) aren't a missing field
            case FormKey fk: return LinkNode(fk);
            case ModKey mk: return String(mk.FileName.String, false);
            case ICellGridGetter g:
                return new RenameNode { Shape = NodeShape.Object, Kids = { Named("Point", Leaf(g.Point.ToString(), true)), Named("LandFlags", Leaf(Overrides.LandFlagsText(g), false)) } }.Done();
            case Type type: return Leaf(type.Name, false);
        }
        var t = v.GetType();
        if (t.IsPrimitive || t.IsEnum || v is decimal) return Leaf(Number(v), !v.Equals(System.Activator.CreateInstance(t)));
        if (v is Guid or RecordType) return Leaf(v.ToString()!, !v.Equals(System.Activator.CreateInstance(t)));
        if (Overrides.TryBlob(v, out var bytes))
            return Leaf($"({bytes.Length:N0} bytes) {(bytes.Length <= 1000 ? Convert.ToHexString(bytes) : "sha256 " + Convert.ToHexString(SHA256.HashData(bytes)))}", bytes.ContainsAnyExcept((byte)0));
        // a condition's parameter: its link, or its number when it holds one (for a link, Index is the FormID as stored)
        if (LinkOrIndex(t) is { } or)
            return Node(or.GetProperty((bool)or.GetMethod("UsesLink")!.Invoke(v, null)! ? "Link" : "Index")!.GetValue(v), path, depth + 1, false);
        if (depth > DeepCompare.MaxDepth) { Unread.Add($"{path} (deeper than {DeepCompare.MaxDepth} levels)"); return NotRead(); }
        if (v is IEnumerable list)
        {
            var items = list.Cast<object?>().ToList();
            var n = new RenameNode { Shape = named && items.Count > 0 && (items.All(x => x is IScriptEntryGetter) || items.All(x => x is IScriptPropertyGetter)) ? NodeShape.Named : NodeShape.List };
            for (int i = 0; i < items.Count; i++)
            {
                int at = i;
                // an entry with nothing in it still counts as an entry
                var before = n.Kids.Count;
                Member(n, v, "", () => items[at], $"{path}[{at}]", depth + 1);
                if (n.Kids.Count == before) n.Kids.Add(Leaf("(empty)", false));
            }
            return n.Done();
        }
        var o = new RenameNode { Shape = NodeShape.Object, Match = Kind(t), Raw = Kind(t) };
        if (t.IsValueType && t.Namespace?.StartsWith("Mutagen", StringComparison.Ordinal) != true)
        {
            // a point, a color, a percentage: its stored fields hold the whole value
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) Member(o, v, f.Name.TrimStart('_', '<').Replace(">k__BackingField", ""), () => f.GetValue(v), $"{path}.{f.Name}", depth + 1);
            return o.Done();
        }
        foreach (var p in DeepCompare.DiffIgnoringPadding.Properties(t)) Member(o, v, p.Name, () => Misread.Get(p, v), $"{path}.{Misread.NameOf(p)}", depth + 1);
        foreach (var f in DeepCompare.DiffIgnoringPadding.Fields(t)) Member(o, v, f.Name, () => f.GetValue(v), $"{path}.{f.Name}", depth + 1);
        return o.Done();

        static RenameNode Named(string name, RenameNode n) { n.Name = name; return n; }
    }
}

/// <summary>Writes what differs between an old tree (its Match values already renamed) and a new one into a record.
/// guessed: whether an old link target and a new one are a guessed pair.</summary>
sealed class RenameTreeDiff(RenameDiffRecord rec, Func<RecKey, RecKey, bool> guessed)
{
    // What tells the entries of a list apart, in this order (as triage's detail does).
    static readonly string[] Keys = ["ID", "Index", "Stage", "Name", "EditorID", "ScriptName", "Actor", "Ref", "Reference", "Marker", "Target", "Item", "Keyword", "Component"];

    void Add(string path, string kind, RenameNode? a, RenameNode? b) =>
        rec.Changes.Add(new(path, kind, a?.Show(), b?.Show(), a?.Link is { } x && b?.Link is { } y && guessed(x, y)));

    public void Walk(string path, RenameNode? a, RenameNode? b)
    {
        if (a != null && NotRead(a) || b != null && NotRead(b)) return;
        if (a == null || b == null) { if (a != b) Add(path, a == null ? "added" : "removed", a, b); return; }
        if (RenameNode.Same(a, b)) return;
        if (a.Shape == NodeShape.Leaf && b.Shape == NodeShape.Leaf && a.Link == null && b.Link == null && a.Raw == b.Raw) { rec.OldNames.Add((path, a.Raw)); return; }
        bool listed = a.Shape is NodeShape.List or NodeShape.Named && b.Shape is NodeShape.List or NodeShape.Named;
        if (listed) { Lists(path, a, b); return; }
        if (a.Shape != b.Shape || a.Shape == NodeShape.Leaf || !a.Matches(b)) { Add(path, "changed", a, b); return; }
        foreach (var k in a.Kids.Concat(b.Kids).DistinctBy(k => k.Name).ToList()) Walk(path.Length == 0 ? k.Label : $"{path}.{k.Label}", a.Kid(k.Name), b.Kid(k.Name));
    }

    void Lists(string path, RenameNode a, RenameNode b)
    {
        var (la, lb) = (a.Kids, b.Kids);
        var to = new int[la.Count];   // the new entry each old one is paired with
        Array.Fill(to, -1);
        var free = Enumerable.Range(0, lb.Count).ToHashSet();
        // entries that stayed in place first, then equal entries anywhere
        for (int i = 0; i < la.Count && i < lb.Count; i++) if (RenameNode.Same(la[i], lb[i])) { to[i] = i; free.Remove(i); }
        var byHash = free.Order().GroupBy(j => lb[j].Hash).ToDictionary(g => g.Key, g => g.ToList());
        for (int i = 0; i < la.Count; i++)
        {
            if (to[i] >= 0 || !byHash.TryGetValue(la[i].Hash, out var c)) continue;
            var at = c.FindIndex(j => RenameNode.Same(la[i], lb[j]));
            if (at < 0) continue;
            to[i] = c[at]; free.Remove(c[at]); c.RemoveAt(at);
        }
        // an entry with a part that couldn't be read pairs with one whose other parts are the same: nothing says it changed
        for (int i = 0; i < la.Count && (a.Unread || b.Unread); i++)
        {
            if (to[i] >= 0) continue;
            bool Fit(int j) => (la[i].Unread || lb[j].Unread) && Fits(la[i], lb[j]);
            var at = free.Contains(i) && Fit(i) ? i : free.Order().Where(Fit).DefaultIfEmpty(-1).First();
            if (at >= 0) { to[i] = at; free.Remove(at); }
        }
        bool named = a.Shape == NodeShape.Named || b.Shape == NodeShape.Named;
        var key = named ? "Name" : Keys.FirstOrDefault(k => Distinct(la, k) && Distinct(lb, k));
        string Label(RenameNode n, int i) => key != null && n.Kid(key) is { } v ? named ? v.Raw.Trim('"') : $"{v.Label} {v.Raw}" : i.ToString(CultureInfo.InvariantCulture);
        var differ = new List<(int Old, int New)>();
        if (key != null)
        {
            var byKey = free.Order().Where(j => lb[j].Kid(key) != null).GroupBy(j => lb[j].Kid(key)!.Match).ToDictionary(g => g.Key, g => new Queue<int>(g));
            foreach (var old in new Func<RenameNode, string?>[] { n => n.Kid(key)?.Match, n => n.Kid(key)?.Raw })   // the new name, else the old one still there
                for (int i = 0; i < la.Count; i++)
                {
                    if (to[i] >= 0 || old(la[i]) is not { } want || !byKey.TryGetValue(want, out var js) || !js.TryDequeue(out var j)) continue;
                    to[i] = j; free.Remove(j); differ.Add((i, j));
                }
        }
        else if (la.Count == lb.Count)
            for (int i = 0; i < la.Count; i++) if (to[i] < 0 && free.Remove(i)) { to[i] = i; differ.Add((i, i)); }

        foreach (var (i, j) in differ.Order()) Walk($"{path}[{Label(lb[j], j)}]", la[i], lb[j]);
        for (int i = 0; i < la.Count; i++) if (to[i] < 0) Add($"{path}[{Label(la[i], i)}]", "removed", la[i], null);
        foreach (var j in free.Order()) Add($"{path}[{Label(lb[j], j)}]", "added", null, lb[j]);
        if (!named && OtherOrder(la, lb, to, key != null)) rec.Changes.Add(new(path, to.Contains(-1) || free.Count > 0 ? TriageDetail.Moved : TriageDetail.Reordered, null, null));
    }

    /// <summary>Whether the paired entries stand in another order in lb. Without a key two can be equal, and one can stand for another, so B, A to A, B, A is an entry added in front
    /// and no move: the longest run both lists hold in one order is then as long as the number of equal pairs (as TriageDetail.OtherOrder).</summary>
    static bool OtherOrder(List<RenameNode> la, List<RenameNode> lb, int[] to, bool keyed)
    {
        var order = to.Where(j => j >= 0).ToList();
        if (order.Zip(order.Skip(1)).All(x => x.First < x.Second)) return false;
        if (keyed) return true;
        var run = new int[lb.Count + 1];   // run[j]: the longest one of la's entries so far and lb's first j
        foreach (var x in la)
            for (int j = 1, corner = 0; j <= lb.Count; j++)
                (corner, run[j]) = (run[j], x.Hash == lb[j - 1].Hash && RenameNode.Same(x, lb[j - 1]) ? corner + 1 : Math.Max(run[j], run[j - 1]));
        return run[^1] < la.Where((x, i) => to[i] >= 0 && RenameNode.Same(x, lb[to[i]])).Count();
    }

    static bool NotRead(RenameNode n) => n is { Shape: NodeShape.Leaf, Unread: true };

    /// <summary>Whether everything that could be read on both sides is the same.</summary>
    static bool Fits(RenameNode a, RenameNode b)
    {
        if (NotRead(a) || NotRead(b)) return true;
        if (!a.Unread && !b.Unread) return RenameNode.Same(a, b);
        if (a.Shape != b.Shape || !a.Matches(b)) return false;
        if (a.Shape != NodeShape.Object) return a.Kids.Count == b.Kids.Count && a.Kids.Zip(b.Kids).All(k => Fits(k.First, k.Second));
        return a.Kids.Concat(b.Kids).Select(k => k.Name).Distinct().All(n => (a.Kid(n), b.Kid(n)) is var (x, y)
            && (x != null && y != null ? Fits(x, y) : NotRead((x ?? y)!)));
    }

    static bool Distinct(List<RenameNode> l, string key)
    {
        var v = l.Select(n => n.Kid(key) is { Shape: NodeShape.Leaf, Unread: false } k ? k.Match : null).ToList();
        return v.All(x => x != null) && v.Distinct().Count() == v.Count;
    }
}
