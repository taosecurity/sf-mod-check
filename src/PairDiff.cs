// sf-mod-check find --compare and find --layout --template (M15): two different records of one type side by side.
// `diff` and --versions compare copies of one record; these compare any two, such as a quest and the new quest that was
// made from it, or a new record and the vanilla record it was modeled on.
//
// Compare reads every top-level field as the game uses it (FindCommand.GameValue, so a partial winning copy's left-out
// fields come from the earlier copy) and builds both sides as a tree. A link from a record to itself counts as the same
// on both sides, so a copy that points at itself where the original points at itself is no difference, while a copy that
// still points at the original is. Lists are compared in order, except the few whose order means nothing to the game
// (Unordered below). Mutagen's padding members are left out, and texts are compared in English.
//
// Layout compares only the shape: which subrecords, in what order, of what size. It never says a value is right.
using System.Collections;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One of the two records: every copy of it in load order, the winning one last (FindCommand.Match.Copies).</summary>
public sealed record PairSide(FormKey Key, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> Copies);

/// <summary>The two records, and how a link is named (FindCommand.LinkText with the load order's names).</summary>
public sealed record PairSettings(PairSide First, PairSide Second, Func<IFormLinkGetter, string> Link)
{
    /// <summary>The field that is left out, because ListCompare compares it entry by entry; else null.</summary>
    public string? Skip { get; init; }
}

/// <summary>One difference. First and Second are the values, "" when the kind says which side has none.</summary>
public sealed record PairChange(string Path, string Kind, string First, string Second)
{
    /// <summary>Where two long values start to differ, since both are cut when they are shown; else "".</summary>
    public string Note { get; init; } = "";
}

/// <summary>One script compared property by property. First or Second is null when only the other record has it.</summary>
public sealed record PairScript(string Path, string? First, string? Second, int Same, List<string> Differ, List<string> OnlyFirst, List<string> OnlySecond);

public sealed class PairResult
{
    public required string Type, SecondType;
    public required FormKey First, Second;
    public string? FirstEditorId, SecondEditorId;
    public required string FirstPlugin, SecondPlugin;
    /// <summary>The field that was left out (PairSettings.Skip), or null.</summary>
    public string? Skipped;
    /// <summary>Fields equal with a value in at least one record, and fields empty in both.</summary>
    public int Same, Empty;
    public List<(string Field, List<PairChange> Changes)> Differ = [];
    /// <summary>Fields a part of which couldn't be read, and why. Such a field is never counted as the same.</summary>
    public List<(string Field, string Why)> NotRead = [];
    /// <summary>Lists that hold the same entries in another order, where the order means nothing (Unordered).</summary>
    public List<string> OrderOnly = [];
    public List<PairScript> Scripts = [];
    /// <summary>The records hold child records (topics, placed objects), which aren't compared.</summary>
    public bool HasChildren;

    public bool TypesDiffer => Type != SecondType;
    /// <summary>Everything was compared.</summary>
    public bool Complete => !TypesDiffer && NotRead.Count == 0;
    public bool Equal => Complete && Differ.Count == 0;
}

public static class PairDiff
{
    public const string Differs = "differs", OnlyFirst = "only in the first", OnlySecond = "only in the second",
        OtherOrder = "same entries, other order", Moved = "entries moved";

    /// <summary>The lists whose order means nothing to the game: Papyrus finds scripts, properties and struct members by
    /// name, and a record has a keyword or a faction or it doesn't. Every other list keeps its order as a difference:
    /// conditions, packages, stages, form lists, leveled entries and the rest.</summary>
    public const string Unordered = "keywords, factions, scripts, script properties, and the members of a struct in a script's struct array";

    /// <summary>Characters of a value in the text lines (as --versions) and in the JSON.</summary>
    public const int MaxTextValue = RecordVersions.MaxTextValue, MaxJsonValue = TriageDetail.MaxValue;
    const long MaxLcsCells = RawDiffs.MaxLcsCells;

    // ---- the tree ----

    sealed class Node
    {
        public required string Name;
        /// <summary>A leaf's or a condition's text; null for a value that isn't set.</summary>
        public string? Text;
        /// <summary>Equal keys = equal values, whatever the order of an unordered list. Raw also follows that order.</summary>
        public string Key = "", Raw = "";
        public List<Node>? Kids;
        public bool List, Sorted, Script, HoldsScripts;
        /// <summary>What names this entry in its list (a dictionary's key, a quest alias's number), or null.</summary>
        public string? Id;
        public byte[]? Bytes;
        /// <summary>The kind of an object (ScriptIntProperty), or null for a leaf or a list.</summary>
        public string? Type;
        public string? Unread;

        public Node? Kid(string name) => Kids?.FirstOrDefault(k => k.Name == name);
    }

    sealed class Builder(FormKey self, Func<IFormLinkGetter, string> link)
    {
        string Link(IFormLinkGetter l) => l.FormKey == self ? "this record" : link(l);

        static Node Leaf(string name, string? text, string key) => new() { Name = name, Text = text, Key = Hash(key), Raw = Hash(key) };

        static Node Bad(string name, string why) => new() { Name = name, Text = $"({why})", Key = "?", Raw = "?", Unread = why };

        public Node Read(string name, Func<object?> get, Type? holder, int depth)
        {
            try { return Build(name, get(), holder, depth); }
            catch (Exception e) when (Fatal.Recoverable(e)) { return Bad(name, $"unreadable: {Reason(e)}"); }
        }

        static string Reason(Exception e) => (e is System.Reflection.TargetInvocationException { InnerException: { } i } ? i : e).GetType().Name;

        Node Build(string name, object? v, Type? holder, int depth)
        {
            if (v is null) return Leaf(name, null, "null");
            if (depth > DeepCompare.MaxDepth) return Bad(name, $"deeper than {DeepCompare.MaxDepth} levels");
            var t = v.GetType();
            switch (v)
            {
                case IFormLinkGetter l:
                    return l.IsNull ? Leaf(name, "None", "link none") : Leaf(name, Link(l), l.FormKey == self ? "link self" : $"link {l.FormKey}");
                // a text with no value (none stored, or not found in the strings files) isn't an empty text
                case ITranslatedStringGetter ts: return Leaf(name, Quote(ts.String), ts.String is { } words ? $"text {words}" : "no text");
                // the game's paths ignore letter case, and / is \
                case IAssetLinkGetter al: return Leaf(name, Quote(al.GivenPath), $"path {al.GivenPath.Replace('/', '\\').ToLowerInvariant()}");
                case string s: return Leaf(name, Quote(s), $"text {s}");
                case ICellGridGetter: { var g = FieldCompare.Dump(v); return Leaf(name, g, g); }   // without the junk bytes
                case IEnumerable<byte> b:
                {
                    var bytes = b.ToArray();
                    var n = Leaf(name, FindTree.LeafText(bytes, null, out _, new(true)) ?? "(no bytes)",   // whole; the report cuts it
                        "bytes " + Convert.ToHexString(bytes));
                    n.Bytes = bytes;
                    return n;
                }
            }
            // a condition parameter that is a record or an alias number: Mutagen may fill both, and only one is in use
            if (t.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition().Name == "IFormLinkOrIndexGetter`1") is { } li)
            {
                if ((bool)li.GetMethod("UsesLink")!.Invoke(v, null)!) return Build(name, li.GetProperty("Link")!.GetValue(v), t, depth);
                var text = $"{((bool)li.GetMethod("UsesAlias")!.Invoke(v, null)! ? "alias" : "package data")} {li.GetProperty("Index")!.GetValue(v)}";
                return Leaf(name, text, text);
            }
            if (v is IEnumerable list) return List(name, list, holder, depth);
            if (t.IsPrimitive || t.IsEnum || t.IsValueType || t.Namespace?.StartsWith("Mutagen", StringComparison.Ordinal) != true)
            {
                var text = v is Noggog.Percent pc ? Number(pc.Value) : SafeText.OneLine(Convert.ToString(v, CultureInfo.InvariantCulture)) ?? "";
                return Leaf(name, text, t.IsPrimitive ? Number(v) : t.IsValueType && !t.IsEnum ? Struct(v, t) : text);
            }
            var node = new Node { Name = name, Kids = [] };
            foreach (var p in DeepCompare.DiffIgnoringPadding.Properties(t)) node.Kids.Add(Read(p.Name, () => Misread.Get(p, v), t, depth + 1));
            foreach (var f in DeepCompare.DiffIgnoringPadding.Fields(t)) node.Kids.Add(Read(f.Name, () => f.GetValue(v), t, depth + 1));
            node.Script = v is IScriptEntryGetter;
            if (v is IQuestFragmentAliasGetter qa) node.Id = $"alias {qa.Property.Alias}";
            if (v is IConditionGetter c) node.Text = FindCommand.ConditionText(c, Link);
            node.Type = t.Name.Replace("BinaryOverlay", "");
            Seal(node, node.Type + "{", node.Kids.Select(k => k.Name + "=" + k.Key), node.Kids.Select(k => k.Name + "=" + k.Raw));
            return node;
        }

        /// <summary>A number in full. A fraction closer to 0 than 0.00000001 (-0 too) is 0, much as Mutagen's own
        /// compare has it: rotations and sizes are full of such leftovers.</summary>
        static string Number(object v) => v is float f && Math.Abs(f) < 1e-8f || v is double d && Math.Abs(d) < 1e-8 ? "0" : Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";

        /// <summary>A point, a color or another small value: its numbers in full, since its own text may be rounded.</summary>
        static string Struct(object v, Type t)
        {
            if (v is System.Drawing.Color c) return $"color {c.ToArgb()}";
            var numbers = t.GetProperties().Where(p => p.PropertyType.IsPrimitive && p.GetIndexParameters().Length == 0 && p.GetMethod is { IsStatic: false }).Select(p => (p.Name, V: p.GetValue(v)))
                .Concat(t.GetFields().Where(f => f.FieldType.IsPrimitive && !f.IsStatic).Select(f => (f.Name, V: f.GetValue(v))))
                .Where(x => x.V is float or double or int or uint or short or ushort or byte or sbyte or long or ulong or bool).ToList();
            var floats = numbers.Where(x => x.V is float or double).ToList();
            // the parts made from the others (a point's length) are left out when it has its own X, Y, Z
            if (floats.Any(x => x.Name == "X")) numbers = floats.Where(x => x.Name is "X" or "Y" or "Z" or "W").ToList();
            // no fraction in it (an ID, a grid point): its text is exact
            return floats.Count == 0 ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : string.Join(",", numbers.Select(x => $"{x.Name}={Number(x.V!)}"));
        }

        Node List(string name, IEnumerable list, Type? holder, int depth)
        {
            var items = list.Cast<object?>().ToList();
            var node = new Node { Name = name, List = true, Kids = [] };
            for (int i = 0; i < items.Count; i++)
            {
                var x = items[i];
                var t = x?.GetType();
                // a dictionary (a package's data) or a grid (a surface pattern's blocks): each value under its key
                if (t is { IsGenericType: true } && t.GetGenericTypeDefinition().Name is "KeyValuePair`2" or "KeyValue`2")
                {
                    var k = Convert.ToString(t.GetProperty("Key")!.GetValue(x), CultureInfo.InvariantCulture);
                    var kid = Read($"[{i}]", () => t.GetProperty("Value")!.GetValue(x), null, depth + 1);
                    kid.Id = k;
                    kid.Key = Hash($"{k}={kid.Key}");
                    kid.Raw = Hash($"{k}={kid.Raw}");
                    node.Kids.Add(kid);
                }
                else
                {
                    var kid = Read($"[{i}]", () => x, null, depth + 1);
                    // a struct property keeps its members in a script entry, which is no script
                    if (typeof(IScriptStructPropertyGetter).IsAssignableFrom(holder)) kid.Script = kid.HoldsScripts = false;
                    node.Kids.Add(kid);
                }
            }
            node.Sorted = items.Count > 0 && (
                name is "Keywords" && items.All(x => x is IFormLinkGetter)
                || name is "Factions" && items.All(x => x is IFormLinkGetter or IRankPlacementGetter)
                || items.All(x => x is IScriptEntryGetter) && name is "Scripts"
                || name is "Properties" && items.All(x => x is IScriptPropertyGetter)
                || name is "Members" && typeof(IScriptEntryStructsGetter).IsAssignableFrom(holder));
            Seal(node, "[", node.Sorted ? node.Kids.Select(k => k.Key).Order(StringComparer.Ordinal) : node.Kids.Select(k => k.Key), node.Kids.Select(k => k.Raw));
            return node;
        }

        static void Seal(Node n, string head, IEnumerable<string> keys, IEnumerable<string> raws)
        {
            n.Key = Hash(head + string.Join("|", keys));
            n.Raw = Hash(head + string.Join("|", raws));
            n.HoldsScripts = n.Script || n.Kids!.Any(k => k.HoldsScripts);
            n.Unread = n.Kids!.Select(k => k.Unread is { } u ? (k.Name.StartsWith('[') ? "" : ".") + k.Name + (u.StartsWith('.') || u.StartsWith('[') ? "" : " ") + u : null).FirstOrDefault(u => u != null);
        }

        static string Hash(string s) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(s)), 0, 16);

        static string? Quote(string? s) => s == null ? null : "\"" + SafeText.OneLine(s) + "\"";
    }

    // ---- the compare ----

    public static PairResult Compare(PairSettings s)
    {
        var (a, b) = (s.First.Copies[^1], s.Second.Copies[^1]);
        static string TypeOf(IMajorRecordGetter r) => Checker.SigsOf(r.GetType())?.FirstOrDefault() ?? Analyzer.TypeShort(r.GetType());
        var r = new PairResult
        {
            First = s.First.Key, Second = s.Second.Key, FirstPlugin = a.Plugin.FileName, SecondPlugin = b.Plugin.FileName,
            Type = TypeOf(a.Rec), SecondType = TypeOf(b.Rec),
            FirstEditorId = FindCommand.GameEditorId(s.First.Copies), SecondEditorId = FindCommand.GameEditorId(s.Second.Copies),
            Skipped = s.Skip,
            HasChildren = a.Rec is IQuestGetter or ICellGetter or IWorldspaceGetter or IDialogTopicGetter,
        };
        if (r.TypesDiffer) return r;
        if (a.Rec.GetType() != b.Rec.GetType())
        {
            // one signature, two kinds of record (a GMST's or GLOB's number type): no field pairs up
            r.NotRead.Add(("(all)", $"the records are of two kinds, {a.Rec.GetType().Name.Replace("BinaryOverlay", "")} and {b.Rec.GetType().Name.Replace("BinaryOverlay", "")}"));
            return r;
        }
        var ba = new Builder(s.First.Key, s.Link);
        var bb = new Builder(s.Second.Key, s.Link);
        var type = a.Rec.GetType();
        foreach (var p in DiffFields.Compared(type))
        {
            if (p.Name == "EditorID" || p.Name == s.Skip) continue;   // the EditorID always differs between two records
            var na = ba.Read(p.Name, () => Misread.Value(null, p.Name, FindCommand.GameValue(s.First.Copies, p, null)), type, 0);
            var nb = bb.Read(p.Name, () => Misread.Value(null, p.Name, FindCommand.GameValue(s.Second.Copies, p, null)), type, 0);
            var walk = new Walker(r);
            walk.Diff(p.Name, na, nb);
            var bad = na.Unread != null ? $"the first record's {p.Name}{Join(na.Unread)}" : nb.Unread != null ? $"the second record's {p.Name}{Join(nb.Unread)}" : null;
            if (bad != null) r.NotRead.Add((p.Name, bad));
            if (walk.Changes.Count > 0) r.Differ.Add((p.Name, walk.Changes));
            else if (bad == null) { if (IsEmpty(na) && IsEmpty(nb)) r.Empty++; else r.Same++; }
        }
        return r;
        static string Join(string u) => u.StartsWith('.') || u.StartsWith('[') ? u : " " + u;
        static bool IsEmpty(Node n) => n.Text is null or "None" && n.Kids is null or { Count: 0 };
    }

    /// <summary>Compares in the plugin files what Mutagen doesn't read of the two records (a spell's MDOB, a REFL of more than
    /// 65,535 bytes), as diff and --versions do since 0.37.0 (ItmFields.Between), and adds what differs to r. A partial form
    /// leaves such a field to the newest full copy; one that holds such a field itself is named as not compared.</summary>
    /// <param name="whole">no value is cut (--max 0)</param>
    internal static void AddStored(PairResult r, PairSettings s, IReadOnlyList<PluginInfo> plugins, bool whole = false)
    {
        if (r.TypesDiffer || s.First.Copies[^1].Rec.GetType() != s.Second.Copies[^1].Rec.GetType()) return;
        try
        {
            var sides = new[] { s.First, s.Second };
            var read = sides.Select(x => x.Copies.Skip(Math.Max(0, x.Copies.FindLastIndex(c => !FieldCompare.IsPartial(c.Rec)))).ToList()).ToList();
            var names = read.SelectMany(l => l).Select(c => c.Plugin.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var files = ItmFields.Sources(plugins, p => names.Contains(p.FileName)).ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, file) in files)
                file.Load(read.SelectMany(l => l).Where(c => c.Plugin.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(c => c.Rec.FormKey).Distinct().ToList());
            foreach (var (l, who) in read.Zip(new[] { "first", "second" }))
                foreach (var c in l.Skip(1))
                    if (PatchFields.NotWritten(c.Rec, files[c.Plugin.FileName]) is { Count: > 0 } held)
                        r.NotRead.Add((held[0], $"the {who} record's {string.Join(", ", held)}, which the partial form in {c.Plugin.FileName} holds and Mutagen doesn't read"));
            var (a, b) = (read[0][0], read[1][0]);
            foreach (var (sig, from, to) in ItmFields.Between(a.Rec, files[a.Plugin.FileName], b.Rec, files[b.Plugin.FileName], onePlugin: false,
                         new Dictionary<FormKey, FormKey> { [s.First.Key] = s.Second.Key }, whole, bytesLinks: true))
                if (sig != "EDID")
                    r.Differ.Add((sig, [new(sig, from == ItmFields.None ? OnlySecond : to == ItmFields.None ? OnlyFirst : Differs, from == ItmFields.None ? "" : from, to == ItmFields.None ? "" : to)]));
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            r.NotRead.Add(("(stored fields)", $"what Mutagen doesn't read of the two records ({e.GetType().Name}: {e.Message.Split('\n')[0]})"));
        }
    }

    sealed class Walker(PairResult result)
    {
        public readonly List<PairChange> Changes = [];

        void Add(string path, string kind, Node? a, Node? b)
        {
            if (a != null && b != null) { Leaf(path, a, b); return; }
            Changes.Add(new(path, kind, a == null ? "" : Show(a), b == null ? "" : Show(b)));
        }

        public void Diff(string path, Node a, Node b)
        {
            // the scripts of equal values are still walked, because their properties are counted
            if (a.Raw == b.Raw && a.Unread == null && !a.HoldsScripts) return;
            if (a.Unread != null && a.Kids == null || b.Unread != null && b.Kids == null) return;   // the caller lists it as not read
            if (a.Script && b.Script) { Script(path, a, b); return; }
            if (a.Kids is null || b.Kids is null || a.List != b.List)
            {
                if (a.Key == b.Key) return;
                foreach (var (p, n) in ScriptsIn(path, a)) OneSided(p, n, true);
                foreach (var (p, n) in ScriptsIn(path, b)) OneSided(p, n, false);
                Leaf(path, a, b);
                return;
            }
            if (a.List) { Lists(path, a, b); return; }
            if (a.Text != null && a.Text != b.Text) { Leaf(path, a, b); return; }   // a condition, as one line
            if (a.Type != b.Type) { Leaf(path, a, b); return; }   // a script property that is a bool here and an int there
            foreach (var x in a.Kids)
                if (b.Kid(x.Name) is { } y) Diff($"{path}.{x.Name}", x, y); else Add($"{path}.{x.Name}", OnlyFirst, x, null);
            foreach (var y in b.Kids) if (a.Kid(y.Name) == null) Add($"{path}.{y.Name}", OnlySecond, null, y);
        }

        void Leaf(string path, Node a, Node b)
        {
            var (x, y) = (Show(a), Show(b));
            int same = x.AsSpan().CommonPrefixLength(y);
            var note = a.Type != b.Type && a.Type != null && b.Type != null ? $" ({a.Type} -> {b.Type})"
                : a.Bytes != null && b.Bytes != null ? $" (first different at byte {a.Bytes.AsSpan().CommonPrefixLength(b.Bytes)})"
                : same > 100 ? $" (first different at character {same:N0})" : "";
            Changes.Add(new(path, Differs, x, y) { Note = note });
        }

        void Lists(string path, Node a, Node b)
        {
            var (la, lb) = (a.Kids!, b.Kids!);
            if (la.Count > 0 && lb.Count > 0 && la.Concat(lb).All(x => x.Script)) { Scripts(path, la, lb); return; }
            // the same entries: only their order can differ (or the order inside them)
            var pairs = new List<(int I, int J)>();
            var changed = new List<(int I, int J)>();
            var freeA = new List<int>();
            var freeB = new List<int>();
            var ids = Ids(la, lb);
            string At(int i, int j) => ids is { } d ? $"{path}[{(j >= 0 && i < 0 ? d.B[j] : d.A[i])}]" : i < 0 ? $"{path}[{j}]" : j < 0 || i == j ? $"{path}[{i}]" : $"{path}[{i} -> {j}]";
            int moved = 0;
            bool sorted = a.Sorted || b.Sorted;
            if (ids is { } named)
            {
                var byId = named.B.Select((x, j) => (x, j)).ToDictionary(x => x.x, x => x.j, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < la.Count; i++) if (byId.Remove(named.A[i], out var j)) pairs.Add((i, j)); else freeA.Add(i);
                freeB.AddRange(byId.Values.Order());
                moved = pairs.Count - Longest(pairs.Select(p => p.J).ToList());
            }
            else
            {
                if (!sorted && !Align(la, lb, pairs)) { Changes.Add(new(path, Differs, $"({la.Count:N0} entries)", $"({lb.Count:N0} entries; too long to match entry by entry)")); return; }
                // an entry left on both sides sits at another place
                var takenB = pairs.Select(p => p.J).ToHashSet();
                var takenA = pairs.Select(p => p.I).ToHashSet();
                var left = new Dictionary<string, Queue<int>>();
                for (int j = 0; j < lb.Count; j++) if (!takenB.Contains(j)) (left.TryGetValue(lb[j].Key, out var q) ? q : left[lb[j].Key] = new()).Enqueue(j);
                for (int i = 0; i < la.Count; i++)
                    if (!takenA.Contains(i) && left.TryGetValue(la[i].Key, out var q) && q.Count > 0) { pairs.Add((i, q.Dequeue())); moved++; }
                if (sorted) moved = pairs.Count - Longest(pairs.OrderBy(p => p.I).Select(p => p.J).ToList());
                freeA.AddRange(Enumerable.Range(0, la.Count).Except(pairs.Select(p => p.I)));
                freeB.AddRange(Enumerable.Range(0, lb.Count).Except(pairs.Select(p => p.J)));
                // what is left between the same two equal entries is one entry changed (never in a set, where an entry is
                // there or not, and never in a list whose entries moved, where the places say nothing)
                if (!sorted && moved == 0)
                {
                    var gaps = freeB.GroupBy(j => j - freeB.BinarySearch(j)).ToDictionary(g => g.Key, g => new Queue<int>(g));
                    foreach (var (i, k) in freeA.Select((i, k) => (i, k)).ToList())
                        if (gaps.TryGetValue(i - k, out var q) && q.Count > 0) changed.Add((i, q.Dequeue()));
                    freeA.RemoveAll(i => changed.Any(c => c.I == i));
                    freeB.RemoveAll(j => changed.Any(c => c.J == j));
                }
            }
            if (moved > 0)
            {
                if (sorted) result.OrderOnly.Add(path);
                else if (freeA.Count + freeB.Count == 0 && pairs.All(p => la[p.I].Key == lb[p.J].Key)) Changes.Add(new(path, OtherOrder, "", $"{moved} of {la.Count} entries moved"));
                else Changes.Add(new(path, Moved, "", $"{moved} of the {pairs.Count} entries both have are at another place"));
            }
            foreach (var (i, j) in pairs.Concat(changed).OrderBy(p => p.I)) Diff(At(i, j), la[i], lb[j]);
            foreach (var i in freeA) Only(At(i, -1), la[i], true);
            foreach (var j in freeB) Only(At(-1, j), lb[j], false);
        }

        void Only(string path, Node n, bool first)
        {
            foreach (var (p, x) in ScriptsIn(path, n)) OneSided(p, x, first);
            Add(path, first ? OnlyFirst : OnlySecond, first ? n : null, first ? null : n);
        }

        // ---- scripts: matched by name; one left on each side is a script that was swapped for another ----

        void Scripts(string path, List<Node> la, List<Node> lb)
        {
            var (pairs, restA, restB) = ByName(la, lb);
            var order = pairs.Select(p => lb.IndexOf(p.B)).ToList();
            if (Longest(order) < order.Count) result.OrderOnly.Add(path);
            foreach (var (x, y) in pairs) Script($"{path}[{NameOf(x)}]", x, y);
            if (restA.Count == 1 && restB.Count == 1) { Script($"{path}[{NameOf(restA[0])} / {NameOf(restB[0])}]", restA[0], restB[0]); return; }
            foreach (var x in restA) Only($"{path}[{NameOf(x)}]", x, true);
            foreach (var y in restB) Only($"{path}[{NameOf(y)}]", y, false);
        }

        void Script(string path, Node a, Node b)
        {
            foreach (var x in a.Kids!.Where(k => k.Name != "Properties"))
                if (b.Kid(x.Name) is { } y) Diff($"{path}.{x.Name}", x, y);
            var (pa, pb) = (a.Kid("Properties")?.Kids ?? [], b.Kid("Properties")?.Kids ?? []);
            int same = 0;
            var differ = new List<string>();
            var (pairs, restA, restB) = ByName(pa, pb);
            foreach (var (x, y) in pairs)
            {
                Diff($"{path}.Properties[{NameOf(x)}]", x, y);
                if (x.Unread != null || y.Unread != null) continue;   // neither the same nor different; the field says why
                if (x.Key == y.Key) same++; else differ.Add(NameOf(x));
            }
            foreach (var x in restA) Add($"{path}.Properties[{NameOf(x)}]", OnlyFirst, x, null);
            foreach (var y in restB) Add($"{path}.Properties[{NameOf(y)}]", OnlySecond, null, y);
            var places = pairs.Select(p => pb.IndexOf(p.B)).ToList();
            if (Longest(places) < places.Count) result.OrderOnly.Add(path + ".Properties");
            if (NameOf(a) + NameOf(b) == "" && pa.Count + pb.Count == 0) return;   // a quest without a fragment script still has the empty entry
            result.Scripts.Add(new(path, NameOf(a), NameOf(b), same, differ, restA.Select(NameOf).ToList(), restB.Select(NameOf).ToList()));
        }

        void OneSided(string path, Node n, bool first)
        {
            var props = (n.Kid("Properties")?.Kids ?? []).Select(NameOf).ToList();
            if (NameOf(n) == "" && props.Count == 0) return;
            result.Scripts.Add(new(path, first ? NameOf(n) : null, first ? null : NameOf(n), 0, [], first ? props : [], first ? [] : props));
        }

        static IEnumerable<(string Path, Node Script)> ScriptsIn(string path, Node n)
        {
            if (!n.HoldsScripts) return [];
            if (n.Script) return [(path, n)];
            return n.Kids!.SelectMany(k => ScriptsIn(k.Name.StartsWith('[') ? $"{path}[{(k.Script ? NameOf(k) : k.Id ?? k.Name.Trim('[', ']'))}]" : $"{path}.{k.Name}", k));
        }

        /// <summary>Pairs scripts, or properties, by name: over both whole lists first the equal ones, then the ones spelled
        /// the same, then the ones that differ only in letter case, which Papyrus ignores (the name is then the difference).
        /// The pairs come in the first list's order.</summary>
        static (List<(Node A, Node B)> Pairs, List<Node> RestA, List<Node> RestB) ByName(List<Node> la, List<Node> lb)
        {
            var partner = new Dictionary<Node, Node>();
            var restB = lb.ToList();
            foreach (var match in new Func<Node, Node, bool>[] { (x, y) => x.Key == y.Key, (x, y) => NameOf(x) == NameOf(y), (x, y) => NameOf(x).Equals(NameOf(y), StringComparison.OrdinalIgnoreCase) })
                foreach (var x in la)
                    if (!partner.ContainsKey(x) && restB.Find(y => match(x, y)) is { } y) { partner[x] = y; restB.Remove(y); }
            return (la.Where(partner.ContainsKey).Select(x => (x, partner[x])).ToList(), la.Where(x => !partner.ContainsKey(x)).ToList(), restB);
        }

        static string NameOf(Node n) => n.Kid("Name")?.Text is { Length: >= 2 } t ? t[1..^1] : "";

        // ---- lists ----

        /// <summary>The names of both lists' entries when every entry has one and none repeats in its list.</summary>
        static (List<string> A, List<string> B)? Ids(List<Node> la, List<Node> lb)
        {
            if (la.Count == 0 || lb.Count == 0) return null;
            foreach (var m in new[] { "" }.Concat(TriageDetail.Keys))
            {
                string? Of(Node n) => m == "" ? n.Id : n.Text == null && !n.List && n.Kid(m) is { Kids: null, Unread: null, Text: { } t } && t != "None" ? $"{m} {t.Trim('"')}" : null;
                var a = la.Select(Of).OfType<string>().ToList();
                var b = lb.Select(Of).OfType<string>().ToList();
                if (a.Count == la.Count && b.Count == lb.Count && a.Distinct(StringComparer.OrdinalIgnoreCase).Count() == a.Count && b.Distinct(StringComparer.OrdinalIgnoreCase).Count() == b.Count) return (a, b);
            }
            return null;
        }

        /// <summary>Pairs equal entries in order: the common start and end, then a longest common subsequence. False when
        /// the middle is too long for that.</summary>
        static bool Align(List<Node> la, List<Node> lb, List<(int, int)> pairs)
        {
            int pre = 0, suf = 0;
            while (pre < la.Count && pre < lb.Count && la[pre].Key == lb[pre].Key) { pairs.Add((pre, pre)); pre++; }
            while (suf < la.Count - pre && suf < lb.Count - pre && la[^(suf + 1)].Key == lb[^(suf + 1)].Key) { suf++; pairs.Add((la.Count - suf, lb.Count - suf)); }
            int n = la.Count - pre - suf, m = lb.Count - pre - suf;
            if ((long)n * m > MaxLcsCells) return false;
            foreach (var (i, j) in Common(n, m, (i, j) => la[pre + i].Key == lb[pre + j].Key)) pairs.Add((pre + i, pre + j));
            return true;
        }

        /// <summary>How many numbers of the list can stay where they are (its longest rising run, gaps allowed).</summary>
        static int Longest(List<int> l)
        {
            var tails = new List<int>();
            foreach (var x in l) { int k = tails.BinarySearch(x); if (k < 0) k = ~k; if (k == tails.Count) tails.Add(x); else tails[k] = x; }
            return tails.Count;
        }
    }

    /// <summary>A longest common subsequence of two sequences of n and m items, as pairs of places.</summary>
    static List<(int I, int J)> Common(int n, int m, Func<int, int, bool> eq)
    {
        var len = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--) len[i, j] = eq(i, j) ? len[i + 1, j + 1] + 1 : Math.Max(len[i + 1, j], len[i, j + 1]);
        var l = new List<(int, int)>();
        for (int i = 0, j = 0; i < n && j < m;)
            if (eq(i, j)) l.Add((i++, j++)); else if (len[i + 1, j] >= len[i, j + 1]) i++; else j++;
        return l;
    }

    /// <summary>A value on one line, with the parts that aren't set left out.</summary>
    static string Show(Node n)
    {
        if (n.Kids == null || n.Text != null) return n.Text ?? "(not set)";
        if (n.List) return n.Kids.Count == 0 ? "(empty)" : "[" + string.Join("; ", n.Kids.Select(k => k.Id is { } id && !k.HoldsScripts ? $"{id}: {Show(k)}" : Show(k))) + "]";
        return "{" + string.Join(", ", n.Kids.Where(k => k.Text is not (null or "None") || k.Kids is { Count: > 0 }).Select(k => $"{k.Name}={Show(k)}")) + "}";
    }

    // ---- printers ----

    static string Name(string? editorId, FormKey key, string plugin) =>
        SafeText.OneLine($"{(editorId is { Length: > 0 } e ? $"{e} [{key}]" : $"[{key}]")} (from {plugin})");

    static string Count(int n, string one, string? many = null) => $"{n:N0} {(n == 1 ? one : many ?? one + "s")}";

    /// <summary>The report. max: the differences printed at most (0 = all, and their values whole); a longer list says how to see the rest.</summary>
    public static IEnumerable<string> Lines(PairResult r, int max)
    {
        var cut = new CutShort(max == 0);
        string Cut(string s) => cut.Text(s, MaxTextValue);
        yield return $"compare{(r.Skipped != null ? $" the fields other than {r.Skipped}" : "")} (first -> second):";
        yield return $"  first:  {r.Type} {Name(r.FirstEditorId, r.First, r.FirstPlugin)}";
        yield return $"  second: {r.SecondType} {Name(r.SecondEditorId, r.Second, r.SecondPlugin)}";
        if (r.TypesDiffer) { yield return "  the records have different types, so they aren't compared"; yield break; }
        yield return $"  fields: {r.Same:N0} the same, {r.Differ.Count:N0} different, {r.Empty:N0} empty in both" + (r.NotRead.Count > 0 ? $", {r.NotRead.Count:N0} not compared in full" : "");
        foreach (var s in r.Scripts)
            yield return "  script " + SafeText.OneLine(s.Second == null || s.First == null
                ? $"{s.First ?? s.Second}: {(s.Second == null ? OnlyFirst : OnlySecond)}, {Count(s.OnlyFirst.Count + s.OnlySecond.Count, "property", "properties")} set"
                : $"{(s.First == s.Second ? s.First : $"{s.First} and {s.Second}")}: {Count(s.Same, "property", "properties")} the same, {s.Differ.Count:N0} different, " +
                  $"{s.OnlyFirst.Count:N0} only in the first, {s.OnlySecond.Count:N0} only in the second") + (s.Path.Contains(".Aliases[") ? " (on an alias)" : "");
        int left = max == 0 ? int.MaxValue : max, hidden = 0;
        foreach (var c in r.Differ.SelectMany(f => f.Changes))
        {
            if (left-- <= 0) { hidden++; continue; }
            yield return "    " + SafeText.OneLine(c.Kind switch
            {
                OnlyFirst => $"{c.Path}: {c.Kind}: {Cut(c.First)}",
                OnlySecond => $"{c.Path}: {c.Kind}: {Cut(c.Second)}",
                OtherOrder or Moved => $"{c.Path}: {c.Kind}: {c.Second}",
                _ => $"{c.Path}: {Cut(c.First)} -> {Cut(c.Second)}{c.Note}",
            });
        }
        if (hidden > 0) yield return $"    ... and {Count(hidden, "more difference")} (--max 0 or --json lists them all)";
        if (cut.Values > 0) yield return $"    {cut.Note}";
        foreach (var o in r.OrderOnly) yield return $"  in another order, which the game doesn't mind: {SafeText.OneLine(o)}";
        foreach (var (_, why) in r.NotRead) yield return $"  not compared: {SafeText.OneLine(why)}";
        if (r.HasChildren) yield return "  note: the records under these two (dialogue, scenes, placed objects) are records of their own and aren't compared";
    }

    /// <summary>The text after RESULT.</summary>
    public static string Summary(PairResult r) =>
        r.TypesDiffer ? $"NOT COMPARED: the first record is {r.Type} and the second is {r.SecondType}"
        : (r.Differ.Count > 0 ? $"DIFFERENT: {Count(r.Differ.Count, "field differs", "fields differ")}, {r.Same:N0} the same"
           : r.Complete ? $"THE SAME: no field differs apart from the EditorID ({Count(r.Same, "field")} compared)"
           : $"NOT COMPARED IN FULL: no difference found in {Count(r.Same, "field")}")
          + (r.NotRead.Count > 0 ? $"; {Count(r.NotRead.Count, "field")} couldn't be read in full" : "");

    /// <summary>The same as JSON. cut: counts the values it cuts.</summary>
    internal static JsonObject Json(PairResult r, CutShort? cut = null)
    {
        cut ??= new();
        string Cap(string s) => cut.Text(s, TriageDetail.MaxValue);
        static JsonObject Side(string type, FormKey k, string? eid, string plugin) => new() { ["type"] = type, ["formKey"] = k.ToString(), ["editorId"] = eid, ["plugin"] = plugin };
        static JsonArray Texts(IEnumerable<string> l) => new(l.Select(x => (JsonNode)x).ToArray());
        return new JsonObject
        {
            ["first"] = Side(r.Type, r.First, r.FirstEditorId, r.FirstPlugin),
            ["second"] = Side(r.SecondType, r.Second, r.SecondEditorId, r.SecondPlugin),
            ["compared"] = !r.TypesDiffer,
            ["complete"] = r.Complete,
            ["equal"] = r.Equal,
            ["fieldsSame"] = r.Same,
            ["fieldsEmpty"] = r.Empty,
            ["fieldsDiffer"] = Texts(r.Differ.Select(d => d.Field)),
            ["changes"] = new JsonArray(r.Differ.SelectMany(d => d.Changes.Select(c => (JsonNode)new JsonObject
            {
                ["field"] = d.Field, ["path"] = c.Path, ["kind"] = c.Kind, ["first"] = Cap(c.First), ["second"] = Cap(c.Second) + c.Note,
            })).ToArray()),
            ["scripts"] = new JsonArray(r.Scripts.Select(s => (JsonNode)new JsonObject
            {
                ["path"] = s.Path, ["first"] = s.First, ["second"] = s.Second, ["same"] = s.Same,
                ["differ"] = Texts(s.Differ), ["onlyFirst"] = Texts(s.OnlyFirst), ["onlySecond"] = Texts(s.OnlySecond),
            }).ToArray()),
            ["orderOnly"] = Texts(r.OrderOnly),
            ["notCompared"] = Texts(r.NotRead.Select(n => n.Why)),
            ["childRecords"] = r.HasChildren,
        };
    }

    // ---- layout against a template ----

    /// <summary>One subrecord that isn't as the template has it. Kind: added, missing, moved or size. Places count from 0;
    /// null where that side has none.</summary>
    public sealed record LayoutChange(string Kind, string Sig, int? Place, int? TemplatePlace, long? Size, long? TemplateSize);

    public sealed class LayoutResult
    {
        public required RecordLayout Record, Template;
        public FormKey? TemplateKey;
        public List<LayoutChange> Changes = [];
        /// <summary>Why the two weren't compared to the end, or null.</summary>
        public string? Problem;
        /// <summary>The same subrecords in the same order. Sizes may differ (a longer text, more entries).</summary>
        public bool SameShape => Problem == null && Changes.All(c => c.Kind == "size");
        public bool Same => Problem == null && Changes.Count == 0;
    }

    /// <summary>Compares a record's subrecords, their order and sizes with a template record's (RecordLayouts.ReadMany
    /// with RecordLayouts.MaxJson as its cap reads both).</summary>
    public static LayoutResult CompareLayout(RecordLayout record, RecordLayout template, FormKey? templateKey = null)
    {
        var r = new LayoutResult { Record = record, Template = template, TemplateKey = templateKey };
        foreach (var (l, who) in new[] { (record, "the record"), (template, "the template") })
            r.Problem ??= l.Problem != null ? $"{who}: {l.Problem}"
                : l.Total > l.Fields.Count ? $"{who} has {l.Total:N0} subrecords, and only the first {l.Fields.Count:N0} were kept" : null;
        if (r.Problem == null && record.Sig != template.Sig) r.Problem = $"the record is {record.Sig} and the template is {template.Sig}";
        if (r.Problem != null) return r;
        var (a, b) = (template.Fields, record.Fields);
        int pre = 0, suf = 0;
        while (pre < a.Count && pre < b.Count && a[pre].Sig == b[pre].Sig) pre++;
        while (suf < a.Count - pre && suf < b.Count - pre && a[^(suf + 1)].Sig == b[^(suf + 1)].Sig) suf++;
        int n = a.Count - pre - suf, m = b.Count - pre - suf;
        if ((long)n * m > MaxLcsCells) { r.Problem = $"the two have too many subrecords in another order to line up ({a.Count:N0} and {b.Count:N0})"; return r; }
        var pairs = Enumerable.Range(0, pre).Select(i => (I: i, J: i))
            .Concat(Common(n, m, (i, j) => a[pre + i].Sig == b[pre + j].Sig).Select(p => (I: pre + p.I, J: pre + p.J)))
            .Concat(Enumerable.Range(0, suf).Select(k => (I: a.Count - suf + k, J: b.Count - suf + k))).ToList();
        foreach (var (i, j) in pairs) if (a[i].Size != b[j].Size) r.Changes.Add(new("size", b[j].Sig, j, i, b[j].Size, a[i].Size));
        var missing = Enumerable.Range(0, a.Count).Except(pairs.Select(p => p.I)).ToList();
        foreach (var j in Enumerable.Range(0, b.Count).Except(pairs.Select(p => p.J)))
        {
            int k = missing.FindIndex(i => a[i].Sig == b[j].Sig);
            if (k < 0) { r.Changes.Add(new("added", b[j].Sig, j, null, b[j].Size, null)); continue; }
            r.Changes.Add(new("moved", b[j].Sig, j, missing[k], b[j].Size, a[missing[k]].Size));
            missing.RemoveAt(k);
        }
        r.Changes.AddRange(missing.Select(i => new LayoutChange("missing", a[i].Sig, null, i, null, a[i].Size)));
        r.Changes = r.Changes.OrderBy(c => c.TemplatePlace ?? c.Place).ToList();
        return r;
    }

    public static IEnumerable<string> LayoutLines(LayoutResult r, int max)
    {
        var against = $"  layout against the template {r.Template.Sig} {r.Template.StoredId:X8} ({SafeText.OneLine(r.Template.Plugin)}): ";
        if (r.Problem != null) { yield return against + $"not compared: {SafeText.OneLine(r.Problem)}"; yield break; }
        int Of(string k) => r.Changes.Count(c => c.Kind == k);
        yield return against + (r.Same ? $"the same {Count(r.Record.Total, "subrecord")} in the same order with the same sizes"
            : r.SameShape ? $"the same {Count(r.Record.Total, "subrecord")} in the same order, {Count(Of("size"), "size differs", "sizes differ")}"
            : $"{Of("added"):N0} added, {Of("missing"):N0} missing, {Of("moved"):N0} moved, {Count(Of("size"), "size differs", "sizes differ")}");
        if (r.Record.FormVersion != r.Template.FormVersion) yield return $"    form version {r.Record.FormVersion}, the template has {r.Template.FormVersion}";
        uint f = r.Record.Flags & ~Flags.Compressed, g = r.Template.Flags & ~Flags.Compressed;
        if (f != g) yield return $"    record flags 0x{f:X8}, the template has 0x{g:X8}";
        foreach (var (x, who) in new[] { (r.Record, "record"), (r.Template, "template") })
            if ((x.Flags & FieldCompare.PartialFormFlag) != 0) yield return $"    note: the {who}'s copy here is a partial form, which holds only the fields it changes";
        foreach (var c in max == 0 ? r.Changes : r.Changes.Take(max))
            yield return "    " + c.Kind switch
            {
                "added" => $"added    {c.Sig}  as subrecord {c.Place + 1}, {Count((int)c.Size!, "byte")}",
                "missing" => $"missing  {c.Sig}  (the template's subrecord {c.TemplatePlace + 1}, {Count((int)c.TemplateSize!, "byte")})",
                "moved" => $"moved    {c.Sig}  is subrecord {c.Place + 1}, in the template {c.TemplatePlace + 1}" + (c.Size != c.TemplateSize ? $"; {c.Size:N0} bytes, the template has {c.TemplateSize:N0}" : ""),
                _ => $"size     {c.Sig}  subrecord {c.Place + 1}: {c.Size:N0} bytes, the template has {c.TemplateSize:N0}",
            };
        if (max > 0 && r.Changes.Count > max) yield return $"    ... and {r.Changes.Count - max:N0} more (--max 0 or --json lists them all)";
    }

    /// <summary>The part of the RESULT line: "against the template: 3 the same, 1 with other subrecords".</summary>
    public static string LayoutSummary(IReadOnlyCollection<LayoutResult> all)
    {
        var parts = new[]
        {
            (N: all.Count(r => r.Same), Text: "the same"), (N: all.Count(r => r.SameShape && !r.Same), Text: "with other sizes only"),
            (N: all.Count(r => r.Problem == null && !r.SameShape), Text: "with other subrecords or another order"), (N: all.Count(r => r.Problem != null), Text: "NOT COMPARED"),
        };
        return "against the template: " + string.Join(", ", parts.Where(p => p.N > 0).Select(p => $"{p.N:N0} {p.Text}"));
    }

    public static JsonObject LayoutJson(LayoutResult r) => new()
    {
        ["formKey"] = r.TemplateKey?.ToString(),
        ["plugin"] = r.Template.Plugin,
        ["same"] = r.Same,
        ["sameShape"] = r.SameShape,
        ["formVersion"] = r.Template.FormVersion,
        ["flags"] = r.Template.Flags.ToString("X8", CultureInfo.InvariantCulture),
        ["changes"] = new JsonArray(r.Changes.Select(c => (JsonNode)new JsonObject
        {
            ["kind"] = c.Kind, ["signature"] = c.Sig, ["place"] = c.Place, ["templatePlace"] = c.TemplatePlace, ["size"] = c.Size, ["templateSize"] = c.TemplateSize,
        }).ToArray()),
        ["problem"] = r.Problem,
    };
}
