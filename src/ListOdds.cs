// sf-mod-check: what a leveled list can give at a player level (catalog M3-9). LVLI (items), LVLN (NPCs), LVLB (base
// forms, the ship lists) and LVLP (pack-ins, such as the mine lists): each result's chance, the chance of nothing, which
// plugin added each entry, and the entries that can never appear. Nested lists are followed.
//
// How a list is read, and where each rule comes from ("wiki" is the official Creation Kit wiki, page in brackets):
//   level     An entry counts from its own level on. Without "Calculate from all levels <= PC's level" (0x01) only the
//             entries at the level closest to the player's, not above it, count [LeveledItem, LeveledCharacter]. An LVLP
//             has no such flag: its level is a minimum [Leveled PackIn].
//   pick one  The default is one entry picked at random [LeveledItem]. ASSUMED: every entry that counts is equally likely.
//   use all   Flag 0x04 on an LVLI: the list gives all of its contents [LeveledItem]. ASSUMED: at or below the player's
//             level, each with its own roll of its chance of none. On LVLN and LVLB xEdit names the same bit "Calculate
//             All (Still picks just one)", so those still pick one here.
//   stack     Flag 0x20 (not on LVLB, where xEdit and Mutagen have no name for it): read from top to bottom [LeveledItem]
//             "until an item is placed" [Leveled PackIn]. An entry that gives nothing passes on to the next one:
//             all 63 official lists with an entry below an unconditioned one have a chance of none on the entry above
//             (census 2026-12-22), such as LL_Loot_Credits_Small_To_Large_Boss_Stack with 95%, 50% and 0%.
//   max count (LVLM) Only official Use All lists set it, and the wiki doesn't have it. A max of 1 is read as "the first
//             entry that gives something, from the top": SFBGS001_LL_Loot_Legendary_Boss (ShatteredSpace.esm) has rank 3
//             (chance of none 90%), rank 2 (75%) and rank 1 (0%) in that order. ASSUMED, as no page says so. A higher max
//             that the entries' counts pass isn't worked out, and the report says so.
//   none      An entry's own chance of none doesn't make a pick-one list pick again: the list gives nothing
//             [LeveledItem]. The list's own chance of none is a fixed number or a global [LeveledItem].
//   count     An entry's count multiplies what it gives [LeveledItem]; on an LVLN it isn't used [LeveledCharacter]. For
//             a nested list, its own flag "Calculate for each item in count" (0x02) says whether the list is rolled
//             again for each one, or once with the result multiplied [LeveledItem].
//   conditions can't be evaluated: the odds are worked out as if every condition were true.
// The report prints each ASSUMED rule it used.
using System.Globalization;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>What to work out: the list, the player level (1 or more), the load order, and its identifier link cache.</summary>
public sealed record ListOddsSettings(FormKey List, int Level, IReadOnlyList<PluginInfo> Plugins, ILinkCache Ids);

/// <summary>One entry of the asked list. Index counts from 1, as the list has it. Chance: that this entry gives
/// something when the list is used once. AddedBy, ChangedBy: the plugin that brought the entry, and the last one that
/// changed it (null: none). Why: the reason its chance is 0 at this level (Never: at every level).</summary>
public sealed record ListOddsEntry(int Index, string Target, bool IsList, int Level, int Count, double ChanceNone, double Chance,
    string AddedBy, string? ChangedBy, IReadOnlyList<string> Conditions, string? Why, bool Never);

/// <summary>One thing the list can give at this level: the chance of at least one, and how many on average.</summary>
public sealed record ListOddsItem(FormKey FormKey, string Name, double Chance, double Average);

/// <summary>An entry (Index from 1) or a whole list (Index null), in the asked list or a nested one, with what is said about it.</summary>
public sealed record ListOddsNote(string List, int? Index, string? Target, string Text);

/// <summary>A plugin's share of the asked list. Share: its part of what the list gives, null for a use-all list, where
/// several entries give something at once, and for a list that gives nothing.</summary>
public sealed record ListOddsShare(string Plugin, int Entries, double? Share);

public sealed class ListOddsResult
{
    /// <summary>Why there is no answer (no such list), or null.</summary>
    public string? Problem;
    public required FormKey List;
    public required int Level;
    public string Name = "", Type = "", Winner = "", How = "";
    /// <summary>Every plugin that holds a copy, in load order.</summary>
    public List<string> Copies = [];
    public double Nothing;
    public List<ListOddsEntry> Entries = [];
    public List<ListOddsItem> Items = [];
    public List<ListOddsShare> Shares = [];
    /// <summary>Entries that can't appear at any level, and lists that always give nothing: the asked list and the nested ones.</summary>
    public List<ListOddsNote> Never = [];
    /// <summary>Entries and lists with conditions, in the asked list and the nested ones.</summary>
    public List<ListOddsNote> Conditional = [];
    /// <summary>The nested lists, with their winning plugin.</summary>
    public List<ListOddsNote> Nested = [];
    public List<string> Assumed = [];
    /// <summary>What couldn't be read or worked out, so that the odds may be wrong; one line each.</summary>
    public List<string> NotChecked = [];
}

public static class ListOdds
{
    /// <summary>Lines shown per part without --max.</summary>
    public const int DefaultMax = 20;

    const int AllLevels = 0x01, EachInCount = 0x02, UseAllFlag = 0x04, Stack = 0x20, ShiftUp = 0x40, FromBiome = 0x80, AllBeforeRepeat = 0x100;

    enum How { PickOne, UseAll, Stack }

    sealed record Entry(int Level, int Count, double None, IFormLinkGetter Ref, IReadOnlyList<IConditionGetter> Conditions, object Raw);

    /// <summary>One copy of a list. None: its fixed chance of none, 0 to 100. Special: what sets its odds in a way that isn't
    /// worked out. Notes: what the odds leave out that doesn't change what the list picks.</summary>
    sealed record Copy(string Plugin, string Sig, int Flags, double None, FormKey? Global, IReadOnlyList<IConditionGetter> Conditions,
        List<Entry> Entries, int Max, List<string> Special, List<string> Notes)
    {
        /// <summary>What the list needs besides its conditions: a biome or a resource vein.</summary>
        public List<IFormLinkGetter> Needs { get; init; } = [];
        public bool Deleted { get; init; }
    }

    /// <summary>A list as the game has it (its winning copy). Links[i]: the nested list entry i points to; Cut[i]: the
    /// entry leads back to a list it came from, or to a list that couldn't be read, so what it gives isn't known.</summary>
    sealed class Node
    {
        public required FormKey Key;
        public required string Name;
        public required Copy Won;
        public required List<Copy> Copies;
        public double None;
        public bool NoneFixed = true;
        public Node?[] Links = [];
        public bool[] Cut = [];
        /// <summary>Why entry i points to nothing the game has, or null.</summary>
        public string?[] Gone = [];
        public readonly SortedSet<int> Levels = [];
        public readonly Dictionary<int, bool> May = [], Sure = [];
        public bool AllFlag => Won.Sig == "LVLI" && (Won.Flags & UseAllFlag) != 0;
        /// <summary>Whether the list has the flag Eval As Stack (a Use All list with a max count of 1 is read the same way, but hasn't).</summary>
        public bool StackFlag => !AllFlag && Won.Sig != "LVLB" && (Won.Flags & ListOdds.Stack) != 0;
        public How How => StackFlag || AllFlag && Won.Max == 1 ? How.Stack : AllFlag ? How.UseAll : How.PickOne;
        public bool EveryLevel => Won.Sig == "LVLP" || AllFlag || (Won.Flags & AllLevels) != 0;
        /// <summary>Whether the list may take an entry from a higher level when none counts (Allow Shift Up).</summary>
        public bool MayShiftUp => Won.Entries.Count > 0 && Won.Sig is "LVLN" or "LVLB" && (Won.Flags & ShiftUp) != 0;
        public int CountOf(Entry e) => Won.Sig == "LVLN" ? 1 : e.Count;
    }

    /// <summary>What one use of a list or an entry gives: Gives is the chance of anything at all.</summary>
    sealed record Odds(double Gives, Dictionary<FormKey, (double Chance, double Average)> Items);

    public static ListOddsResult Run(ListOddsSettings s)
    {
        if (s.Level < 1) throw new ArgumentException("the player level starts at 1", nameof(s));
        return new Reader(s).Run();
    }

    sealed class Reader(ListOddsSettings s)
    {
        readonly ListOddsResult r = new() { List = s.List, Level = s.Level };
        readonly Dictionary<FormKey, Node?> nodes = [];
        readonly List<Node> order = [];
        readonly Dictionary<FormKey, Odds> odds = [];
        readonly HashSet<FormKey> open = [];
        readonly HashSet<string> assumed = [];

        string Link(IFormLinkGetter l) => FindCommand.LinkText(l, s.Ids);

        void NotChecked(string text) { if (!r.NotChecked.Contains(text)) r.NotChecked.Add(text); }

        void Assume(string text) { if (assumed.Add(text)) r.Assumed.Add(text); }

        readonly Dictionary<string, int> notes = [];

        /// <summary>Something left out for many lists: one line at the end, with how many lists it concerns.</summary>
        void Note(string text) => notes[text] = notes.GetValueOrDefault(text) + 1;

        public ListOddsResult Run()
        {
            if (Load(s.List) is not { } root)
            {
                r.Problem = r.NotChecked.Count > 0 ? $"{s.List} couldn't be read" : $"{s.List} is no leveled item, NPC, base form or pack-in list in this load order";
                return r;
            }
            (r.Name, r.Type, r.Winner) = (root.Name, root.Won.Sig, root.Won.Plugin);
            if (root.Won.Deleted) { r.Problem = $"{root.Name} is marked deleted in {root.Won.Plugin}, so it gives nothing"; return r; }
            r.Copies = root.Copies.Select(c => c.Plugin).ToList();
            r.How = HowText(root);
            var all = Roll(root, out var entries);
            r.Nothing = Math.Clamp(1 - all.Gives, 0, 1);
            r.Items = all.Items.Where(i => i.Value.Chance > 0).Select(i => new ListOddsItem(i.Key, itemNames[i.Key], Math.Min(1, i.Value.Chance), i.Value.Average))
                .OrderByDescending(i => i.Chance).ThenBy(i => i.Name, StringComparer.Ordinal).ToList();
            var origins = Origins(root.Copies);
            for (int i = 0; i < root.Won.Entries.Count; i++)
            {
                var e = root.Won.Entries[i];
                var never = Never(root, i);
                r.Entries.Add(new ListOddsEntry(i + 1, Target(e), root.Links[i] != null, e.Level, e.Count, e.None, entries[i],
                    origins[i].Added, origins[i].Changed, Words(e.Conditions), never ?? (entries[i] > 0 ? null : NotNow(root, i)), never != null));
            }
            Shares(root, all.Gives);
            foreach (var n in order)
            {
                if (n != root) r.Nested.Add(new ListOddsNote(n.Name, null, null, n.Won.Plugin));
                if (n.NoneFixed && n.None >= 1) r.Never.Add(new ListOddsNote(n.Name, null, null, "the list's own chance of none is 100%, so it never gives anything"));
                if (n.Won.Entries.Count == 0) r.Never.Add(new ListOddsNote(n.Name, null, null, "the list has no entries"));
                if (Needs(n.Won) is { Count: > 0 } needs) r.Conditional.Add(new ListOddsNote(n.Name, null, null, string.Join("; ", needs)));
                for (int i = 0; i < n.Won.Entries.Count; i++)
                {
                    var e = n.Won.Entries[i];
                    if (Never(n, i) is { } why) r.Never.Add(new ListOddsNote(n.Name, i + 1, Target(e), why));
                    if (e.Conditions.Count > 0) r.Conditional.Add(new ListOddsNote(n.Name, i + 1, Target(e), string.Join("; ", Words(e.Conditions))));
                }
            }
            if (r.Conditional.Count > 0) Assume("every condition is taken as true; an entry or a list whose condition fails gives nothing, and the other chances change with it");
            foreach (var (text, n) in notes) Assume($"{text} ({S(n, "list", "lists")})");
            return r;
        }

        static string Target(Entry e, string name) => e.Ref.IsNull ? "(nothing)" : name;
        string Target(Entry e) => Target(e, e.Ref.IsNull ? "" : Link(e.Ref));

        List<string> Words(IReadOnlyList<IConditionGetter> c)
        {
            if (c.Count == 0) return [];
            try { return SceneWords.Text(c, Link); }
            catch (Exception e) when (Fatal.Recoverable(e)) { return ["(a condition that can't be shown)"]; }
        }

        static string HowText(Node n) => n.How switch
        {
            How.UseAll => "gives every entry at or below the level (Use All)",
            How.Stack => $"is read from top to bottom until an entry gives something ({(n.StackFlag ? "Eval As Stack" : "Use All with a max count of 1")})",
            _ => "gives one entry picked at random",
        } + (n.EveryLevel ? "" : ", from the entries at the level closest to the player's");

        // ---- reading ----

        /// <summary>The list and every list under it, or null when key is no list or can't be read (NotChecked says which).</summary>
        Node? Load(FormKey key)
        {
            if (nodes.TryGetValue(key, out var known)) return known;
            nodes[key] = null;
            var copies = CopiesOf(key);
            if (copies.Count == 0) return null;
            var node = new Node { Key = key, Copies = copies, Won = copies[^1], Name = Link(LinkFor(key, copies[^1].Sig)) };
            nodes[key] = node;
            order.Add(node);
            open.Add(key);
            ReadNone(node);
            foreach (var what in node.Won.Special) NotChecked($"{node.Name}: {what}");
            foreach (var what in node.Won.Notes) Note(what);
            int n = node.Won.Entries.Count;
            (node.Links, node.Cut, node.Gone) = (new Node?[n], new bool[n], new string?[n]);
            for (int i = 0; i < n; i++)
            {
                var e = node.Won.Entries[i];
                node.Levels.Add(Math.Max(1, e.Level));
                if (e.Ref.IsNull) { node.Gone[i] = "it points to nothing"; continue; }
                var fk = e.Ref.FormKey;
                var (target, file, unreadAfter) = Winner(e.Ref);
                if (target is { IsDeleted: true } && unreadAfter != null)
                {
                    node.Cut[i] = true;
                    NotChecked($"[{fk}] in {unreadAfter} (Mutagen can't read the record); {file} marks it deleted");
                    continue;
                }
                if (target is { IsDeleted: true }) { node.Gone[i] = $"{Link(e.Ref)} is marked deleted in {file}"; continue; }
                if (open.Contains(fk))
                {
                    node.Cut[i] = true;
                    NotChecked($"{node.Name}, entry {i + 1}: {Link(e.Ref)} leads back to a list it is in, so the entry is counted as giving nothing");
                    continue;
                }
                if (Load(fk) is { } child) { node.Links[i] = child; node.Levels.UnionWith(child.Levels); }
                else if (target is ILeveledItemGetter or ILeveledNpcGetter or ILeveledBaseFormGetter or ILeveledPackInGetter || target == null && unread.Contains(fk)) node.Cut[i] = true;
                else if (target == null && !Exists(e.Ref)) node.Gone[i] = "it points to a record that isn't in this load order";
            }
            open.Remove(key);
            return node;
        }

        readonly HashSet<FormKey> unread = [];

        /// <summary>Whether some loaded plugin has the record as any type. Mutagen indexes every record for this, so it is
        /// asked only for a link whose own types don't have it.</summary>
        bool Exists(IFormLinkGetter l) => s.Ids.TryResolveIdentifier(l.FormKey, typeof(IStarfieldMajorRecordGetter), out _);

        readonly Dictionary<Type, List<System.Reflection.PropertyInfo>> groups = [];

        /// <summary>The winning copy of what a link points to and its plugin, from the record groups the link's type allows
        /// (an item link: weapons, armor and so on); null when none of them has it. Partial forms are passed over, as in
        /// CopiesOf. UnreadAfter: a later plugin whose copy Mutagen can't read.</summary>
        (IMajorRecordGetter? Rec, string? Plugin, string? UnreadAfter) Winner(IFormLinkGetter l)
        {
            if (!groups.TryGetValue(l.Type, out var g))
                groups[l.Type] = g = typeof(IStarfieldModGetter).GetProperties().Where(p => p.PropertyType.IsGenericType
                    && typeof(IGroupGetter).IsAssignableFrom(p.PropertyType) && l.Type.IsAssignableFrom(p.PropertyType.GetGenericArguments()[0])).ToList();
            string? unreadAfter = null;
            foreach (var p in s.Plugins.Reverse().Where(p => Related(p, l.FormKey)))
            {
                if (ReadRepair.LeftOutOf(p.Mod).Contains(l.FormKey)) { unreadAfter ??= p.FileName; continue; }
                foreach (var prop in g)
                    try { if (Records(p.Mod, prop).TryGetValue(l.FormKey) is { } rec && !FieldCompare.IsPartial(rec)) return (rec, p.FileName, unreadAfter); }
                    catch (Exception e) when (Fatal.Recoverable(e)) { NotChecked($"{prop.Name} in {p.FileName} ({(e.InnerException ?? e).GetType().Name}), where {Link(l)} may have a later copy"); }
            }
            return (null, null, unreadAfter);
        }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Dictionary<System.Reflection.PropertyInfo, Noggog.IReadOnlyCache<IMajorRecordGetter, FormKey>>> caches = [];

        /// <summary>A record group of a plugin, kept: Mutagen reads every record header of the group each time it is asked for one.</summary>
        static Noggog.IReadOnlyCache<IMajorRecordGetter, FormKey> Records(IStarfieldModGetter m, System.Reflection.PropertyInfo group)
        {
            var c = caches.GetOrCreateValue(m);
            if (!c.TryGetValue(group, out var records)) c[group] = records = ((IGroupGetter)group.GetValue(m)!).RecordCache;
            return records;
        }

        static System.Reflection.PropertyInfo Group(string name) => typeof(IStarfieldModGetter).GetProperty(name)!;

        static readonly System.Reflection.PropertyInfo[] ListGroups = [Group(nameof(IStarfieldModGetter.LeveledItems)),
            Group(nameof(IStarfieldModGetter.LeveledNpcs)), Group(nameof(IStarfieldModGetter.LeveledBaseForms)), Group(nameof(IStarfieldModGetter.LeveledPackIns))];
        static readonly System.Reflection.PropertyInfo GlobalGroup = Group(nameof(IStarfieldModGetter.Globals));

        static IFormLinkGetter LinkFor(FormKey k, string sig) => sig switch
        {
            "LVLI" => new FormLink<ILeveledItemGetter>(k),
            "LVLN" => new FormLink<ILeveledNpcGetter>(k),
            "LVLB" => new FormLink<ILeveledBaseFormGetter>(k),
            _ => new FormLink<ILeveledPackInGetter>(k),
        };

        static bool Related(PluginInfo p, FormKey k) =>
            p.FileName.Equals(k.ModKey.FileName.String, StringComparison.OrdinalIgnoreCase) || p.Masters.Contains(k.ModKey.FileName.String, StringComparer.OrdinalIgnoreCase);

        List<Copy> CopiesOf(FormKey key)
        {
            var l = new List<Copy>();
            foreach (var p in s.Plugins.Where(p => Related(p, key)))
            {
                if (ReadRepair.LeftOutOf(p.Mod).Contains(key)) { NotChecked($"[{key}] in {p.FileName} (Mutagen can't read the record)"); unread.Add(key); continue; }
                try
                {
                    if (Find(p.Mod, key) is not { } rec) continue;
                    // No official plugin has a leveled list as a partial form, so how the game would merge one isn't known.
                    if (FieldCompare.IsPartial(rec)) { NotChecked($"[{key}] in {p.FileName} is a partial form; its changes aren't counted"); continue; }
                    l.Add(Read(rec, p.FileName));
                }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    NotChecked($"[{key}] in {p.FileName} ({e.GetType().Name}: {e.Message.Split('\n')[0]})");
                    unread.Add(key);
                }
            }
            return l;
        }

        static IMajorRecordGetter? Find(IStarfieldModGetter m, FormKey k) => ListGroups.Select(g => Records(m, g).TryGetValue(k)).FirstOrDefault(x => x != null);

        static Copy Read(IMajorRecordGetter rec, string plugin)
        {
            static Entry E(int level, int count, Noggog.Percent none, IFormLinkGetter to, IReadOnlyList<IConditionGetter> c, object raw) =>
                // Mutagen reads the count as signed; the official credit lists go up to 65535 (PEO_LLS_VendorCredits_5_XXLarge)
                new(level, (ushort)count, none.Value, to, c, raw);
            var (special, notes) = (new List<string>(), new List<string>());
            Copy c = rec switch
            {
                ILeveledItemGetter i => new(plugin, "LVLI", (int)i.Flags, i.ChanceNone, i.UseChanceNoneGlobal.FormKeyNullable, i.Conditions,
                    i.Entries?.Select(e => E(e.Level, e.Count, e.ChanceNone, e.Reference, e.Conditions, e)).ToList() ?? [], i.MaxCount ?? 0, special, notes)
                    { Needs = new IFormLinkGetter[] { i.RequiredBiome, i.RequiredResourceVein }.Where(l => !l.IsNull).ToList() },
                ILeveledNpcGetter n => new(plugin, "LVLN", (int)n.Flags, n.ChanceNone, n.UseGlobal.FormKeyNullable, n.Conditions,
                    n.Entries?.Select(e => E(e.Level, e.Count, e.ChanceNone, e.Reference, e.Conditions, e)).ToList() ?? [], 0, special, notes),
                ILeveledBaseFormGetter b => new(plugin, "LVLB", (int)b.Flags, b.ChanceNone, b.UseGlobal.FormKeyNullable, b.Conditions,
                    b.Entries?.Select(e => E(e.Level, e.Count, e.ChanceNone, e.Reference, e.Conditions, e)).ToList() ?? [], 0, special, notes),
                ILeveledPackInGetter p => new(plugin, "LVLP", (int)p.Flags, p.ChanceNone, p.UseGlobal.FormKeyNullable, p.Conditions,
                    p.Entries?.Select(e => E(e.Level, e.Count, e.ChanceNone, e.Reference, e.Conditions, e)).ToList() ?? [], 0, special, notes),
                _ => throw new InvalidOperationException(rec.GetType().Name + " is no leveled list"),
            };
            if (c.Sig == "LVLI" && (c.Flags & FromBiome) != 0) special.Add("its chance comes from a biome (Get Chance From Required Biome), which isn't worked out; its own chance of none is used");
            if ((c.Flags & AllBeforeRepeat) != 0) notes.Add("the flag Do All Before Repeating makes later uses depend on earlier ones; the odds are for one use on its own");
            if (rec is ILeveledItemGetter { FilterKeywordChances.Count: > 0 } or ILeveledNpcGetter { FilterKeywordChances.Count: > 0 } or ILeveledBaseFormGetter { FilterKeywordChances.Count: > 0 })
                notes.Add("filter keyword chances aren't counted");
            return c with { Deleted = rec.IsDeleted };
        }

        List<string> Needs(Copy c) => [.. Words(c.Conditions), .. c.Needs.Select(l => $"needs {Link(l)}")];

        void ReadNone(Node n)
        {
            n.None = Math.Clamp(n.Won.None / 100, 0, 1);
            if (n.Won.Global is not { } g || g.IsNull) return;
            n.NoneFixed = false;
            float? value = null;
            foreach (var p in s.Plugins.Where(p => Related(p, g)))
                if (ReadRepair.LeftOutOf(p.Mod).Contains(g)) NotChecked($"the global [{g}] in {p.FileName} (Mutagen can't read the record), so {n.Name} may have another chance of none");
                else try { if (Records(p.Mod, GlobalGroup).TryGetValue(g) is IGlobalGetter { Data: { } v }) value = v; }
                catch (Exception e) when (Fatal.Recoverable(e)) { NotChecked($"the global [{g}] in {p.FileName} ({e.GetType().Name})"); }
            var name = Link(new FormLink<IGlobalGetter>(g));
            if (value is not { } x) { NotChecked($"{n.Name}: its chance of none is the global {name}, which has no value here; the list's fixed number is used"); return; }
            n.None = Math.Clamp(x / 100.0, 0, 1);
            Assume($"the chance of none of {n.Name} is the global {name}, {Num(x)} in the plugins; the game can change it");
        }

        // ---- odds at one level ----

        /// <summary>Whether entry i counts at a player level.</summary>
        static bool Counts(Node n, int i, int level)
        {
            var e = n.Won.Entries[i];
            if (Math.Max(1, e.Level) > level) return false;
            return n.EveryLevel || Math.Max(1, e.Level) == Closest(n, level);
        }

        static int Closest(Node n, int level) => n.Won.Entries.Select(e => Math.Max(1, e.Level)).Where(l => l <= level).DefaultIfEmpty(0).Max();

        readonly Dictionary<FormKey, string> itemNames = [];

        /// <summary>1 for a sum of shares that misses it by rounding alone (seven times 1/7), so that "always" stays exact.</summary>
        static double Whole(double p) => p > 1 - 1e-9 ? 1 : p;

        /// <summary>One use of an entry, its own chance of none included.</summary>
        Odds RollEntry(Node n, int i)
        {
            var e = n.Won.Entries[i];
            int count = n.CountOf(e);
            if (n.Cut[i] || n.Gone[i] != null || count <= 0) return new(0, []);
            double some = 1 - e.None;
            if (n.Links[i] is not { } child)
            {
                itemNames.TryAdd(e.Ref.FormKey, Link(e.Ref));
                return new(some, new() { [e.Ref.FormKey] = (some, some * count) });
            }
            if (!odds.TryGetValue(child.Key, out var o)) odds[child.Key] = o = Roll(child, out _);
            bool each = (child.Won.Flags & EachInCount) != 0;
            double Times(double p) => each && count > 1 ? 1 - Math.Pow(1 - p, count) : p;
            return new(some * Times(o.Gives), o.Items.ToDictionary(x => x.Key, x => (some * Times(x.Value.Chance), some * x.Value.Average * count)));
        }

        readonly Dictionary<FormKey, double> mosts = [];

        /// <summary>The most things one use of the list can give at the asked level, max counts left out.</summary>
        double Most(Node n)
        {
            if (mosts.TryGetValue(n.Key, out var known)) return known;
            var l = Enumerable.Range(0, n.Won.Entries.Count).Where(i => Counts(n, i, s.Level) && !n.Cut[i] && MayEntry(n, i, s.Level))
                .Select(i => n.CountOf(n.Won.Entries[i]) * (n.Links[i] is { } child ? Most(child) : 1)).DefaultIfEmpty(0);
            return mosts[n.Key] = n.How == How.UseAll ? l.Sum() : l.Max();
        }

        Odds Roll(Node n, out double[] entries)
        {
            entries = new double[n.Won.Entries.Count];
            var on = Enumerable.Range(0, entries.Length).Where(i => Counts(n, i, s.Level)).ToList();
            var items = new Dictionary<FormKey, (double Chance, double Average)>();
            double some = 1 - n.None, gives = 0, reached = 1;
            if (on.Count > 1) Assume(n.How switch
            {
                How.UseAll => "a Use All list gives each entry at or below the level, each with its own roll of its chance of none",
                How.Stack when n.StackFlag => "a list read from top to bottom goes on to the next entry when one gives nothing, as the official lists are built",
                How.Stack => "a Use All list with a max count of 1 gives the first entry, from the top, that gives something",
                _ => "a list that picks one entry gives each entry that counts the same chance",
            });
            if (on.Count == 0 && n.MayShiftUp)
                NotChecked($"{n.Name}: no entry counts at level {s.Level}, and Allow Shift Up may take one from a higher level");
            if (n.AllFlag && n.Won.Max > 0 && Most(n) is var most && most > n.Won.Max)
                if (n.How == How.Stack && on.Any(i => n.Links[i] is { } child && Most(child) > 1))
                    NotChecked($"{n.Name}: its max count is 1 and a list in it can give {Num(most)}; what the game leaves out isn't known, so the odds are without that limit");
                else if (n.How == How.Stack) Note("a max count of 1 where one entry can give more isn't counted in the averages, which may be too high");
                else NotChecked($"{n.Name}: its max count is {n.Won.Max} and it can give {Num(most)}; what the game leaves out isn't known, so the odds are without the max count");
            foreach (var i in on)
            {
                var o = RollEntry(n, i);
                double weight = n.How switch { How.PickOne => 1.0 / on.Count, How.Stack => reached, _ => 1 };
                entries[i] = some * weight * o.Gives;
                gives = n.How == How.UseAll ? 1 - (1 - gives) * (1 - o.Gives) : gives + weight * o.Gives;
                foreach (var (k, v) in o.Items)
                {
                    var (chance, average) = items.GetValueOrDefault(k);
                    items[k] = (n.How == How.UseAll ? 1 - (1 - chance) * (1 - v.Chance) : chance + weight * v.Chance, average + weight * v.Average);
                }
                if (n.How == How.Stack) reached *= 1 - o.Gives;
            }
            foreach (var k in items.Keys.ToList()) items[k] = (some * items[k].Chance, some * items[k].Average);
            return new(some * Whole(gives), items);
        }

        // ---- entries that can never appear ----

        /// <summary>Whether the list can give something at a level (conditions true); true when that isn't known.</summary>
        static bool May(Node n, int level)
        {
            if (n.May.TryGetValue(level, out var m)) return m;
            var on = Enumerable.Range(0, n.Won.Entries.Count).Where(i => Counts(n, i, level)).ToList();
            return n.May[level] = !(n.NoneFixed && n.None >= 1) && (on.Any(i => MayEntry(n, i, level)) || on.Count == 0 && n.MayShiftUp);
        }

        static bool MayEntry(Node n, int i, int level)
        {
            var e = n.Won.Entries[i];
            if (n.Cut[i]) return true;
            return n.Gone[i] == null && e.None < 1 && n.CountOf(e) > 0 && (n.Links[i] is not { } child || May(child, level));
        }

        /// <summary>Whether the list gives something at a level whatever its conditions and globals say.</summary>
        static bool Sure(Node n, int level)
        {
            if (n.Sure.TryGetValue(level, out var m)) return m;
            var on = Enumerable.Range(0, n.Won.Entries.Count).Where(i => Counts(n, i, level)).ToList();
            bool plain = n.NoneFixed && n.None <= 0 && n.Won.Conditions.Count == 0 && n.Won.Needs.Count == 0 && n.Won.Special.Count == 0;
            return n.Sure[level] = plain && on.Count > 0 && (n.How == How.PickOne ? on.All(i => SureEntry(n, i, level)) : on.Any(i => SureEntry(n, i, level)));
        }

        static bool SureEntry(Node n, int i, int level)
        {
            var e = n.Won.Entries[i];
            return !n.Cut[i] && n.Gone[i] == null && e.None <= 0 && n.CountOf(e) > 0 && e.Conditions.Count == 0 && (n.Links[i] is not { } child || Sure(child, level));
        }

        /// <summary>The entry above i that always gives something at this level, in a list read from top to bottom, or -1.</summary>
        static int Blocker(Node n, int i, int level) =>
            n.How != How.Stack ? -1 : Enumerable.Range(0, i).Where(j => Counts(n, j, level) && SureEntry(n, j, level)).DefaultIfEmpty(-1).First();

        /// <summary>Why entry i can't appear at any level, or null. What an entry gives changes only at a level some entry
        /// of the list or of a nested list has, so those levels stand for all.</summary>
        string? Never(Node n, int i)
        {
            var e = n.Won.Entries[i];
            if (n.Gone[i] is { } gone) return gone;
            if (e.None >= 1) return "its chance of none is 100%";
            if (n.CountOf(e) <= 0) return $"its count is {e.Count}";
            var on = n.Levels.Where(l => Counts(n, i, l) && MayEntry(n, i, l)).ToList();
            if (on.Count == 0) return $"{Link(e.Ref)} gives nothing at any level this entry counts at";
            if (!n.StackFlag) return null;
            var above = on.Select(l => Blocker(n, i, l)).ToList();
            if (above.Contains(-1)) return null;
            return $"the list is read from top to bottom, and {Entries(above)} above it {(above.Distinct().Count() == 1 ? "has" : "have")} no condition and always give{(above.Distinct().Count() == 1 ? "s" : "")} something";
        }

        static string Entries(IEnumerable<int> l)
        {
            var d = l.Distinct().Order().Select(i => i + 1).ToList();
            return d.Count == 1 ? $"entry {d[0]}" : $"entries {string.Join(", ", d)}";
        }

        /// <summary>Why entry i, which can appear at some level, has no chance at the asked one.</summary>
        string NotNow(Node n, int i)
        {
            var e = n.Won.Entries[i];
            if (n.Cut[i]) return "not worked out (see not checked)";
            if (Math.Max(1, e.Level) > s.Level) return $"its level {e.Level} is above {s.Level}";
            if (!Counts(n, i, s.Level)) return $"only the entries at level {Closest(n, s.Level)}, the closest to {s.Level}, count";
            if (n.None >= 1) return "the list's own chance of none is 100%";
            if (!MayEntry(n, i, s.Level) || RollEntry(n, i).Gives <= 0) return $"{Link(e.Ref)} gives nothing at this level";
            if (Blocker(n, i, s.Level) is >= 0 and var b) return $"entry {b + 1} above it has no condition and always gives something at this level";
            var first = Enumerable.Range(0, i).First(j => Counts(n, j, s.Level) && RollEntry(n, j).Gives >= 1);
            return $"entry {first + 1} above it gives something when its conditions are true; this entry can appear only when they aren't";
        }

        // ---- plugins ----

        void Shares(Node root, double gives)
        {
            foreach (var g in r.Entries.GroupBy(e => e.AddedBy, StringComparer.OrdinalIgnoreCase))
                r.Shares.Add(new ListOddsShare(g.Key, g.Count(), root.How == How.UseAll || gives <= 0 ? null : g.Sum(e => e.Chance) / gives));
            r.Shares = r.Shares.OrderBy(x => r.Copies.FindIndex(c => c.Equals(x.Plugin, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        /// <summary>An entry as some copy had it. Root: the first version of the same entry.</summary>
        sealed class Seen(Entry e, string added, string? changed, Seen? root)
        {
            public readonly Entry E = e;
            public readonly string Added = added;
            public readonly string? Changed = changed;
            public Seen Root => root ?? this;
        }

        /// <summary>For each entry of the winning copy, the plugin that brought it and the last one that changed it. The
        /// copies are read in load order: an entry equal to one seen before keeps its origin, one that points to the same
        /// record as an entry this copy no longer has is that entry, changed, and any other is new.</summary>
        List<(string Added, string? Changed)> Origins(List<Copy> copies)
        {
            var pool = new List<Seen>();
            var last = Array.Empty<Seen>();
            foreach (var c in copies)
            {
                last = new Seen[c.Entries.Count];
                var used = new HashSet<Seen>();    // the versions this copy has
                var roots = new HashSet<Seen>();   // and their first versions: a changed entry is matched with an entry that is gone
                for (int i = 0; i < last.Length; i++)
                    if (pool.FirstOrDefault(p => !used.Contains(p) && Same(p.E, c.Entries[i], c.Plugin)) is { } same) { used.Add(same); roots.Add(same.Root); last[i] = same; }
                for (int i = 0; i < last.Length; i++)
                {
                    if (last[i] != null) continue;
                    var e = c.Entries[i];
                    var old = pool.FirstOrDefault(p => !roots.Contains(p.Root) && p.E.Ref.FormKey == e.Ref.FormKey);
                    last[i] = old == null ? new Seen(e, c.Plugin, null, null) : new Seen(e, old.Added, c.Plugin, old.Root);
                    roots.Add(last[i].Root);
                    pool.Add(last[i]);
                }
            }
            return last.Select(x => (x.Added, x.Changed)).ToList();
        }

        bool Same(Entry a, Entry b, string plugin)
        {
            if (a.Level != b.Level || a.Count != b.Count || a.None != b.None || a.Ref.FormKey != b.Ref.FormKey) return false;
            try { return DeepCompare.DiffIgnoringPadding.Eq(a.Raw, b.Raw, 0); }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                NotChecked($"whether {plugin} changed the conditions of the entry {Target(a)} ({e.GetType().Name})");
                return true;
            }
        }
    }

    // ---- output ----

    static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>A chance as a percentage; one too small or too close to 100% to show says so.</summary>
    static string Pct(double p) => p <= 0 ? "0%" : p < 0.00005 ? "<0.01%" : p is > 0.99995 and < 1 - 1e-9 ? ">99.99%" : Num(p * 100) + "%";

    static string S(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    /// <summary>The report. max: how many lines each part shows (0: all).</summary>
    public static List<string> Lines(ListOddsResult r, int max)
    {
        var o = new List<string>();
        if (r.Problem != null) { o.Add(r.Problem); NotCheckedLines(); return o.Select(x => SafeText.OneLine(x)).ToList(); }
        void Part<T>(string head, IReadOnlyList<T> l, Func<T, string> line)
        {
            if (l.Count == 0) return;
            o.Add($"  {head} ({l.Count}):");
            foreach (var x in max > 0 ? l.Take(max) : l) o.Add("    " + line(x));
            if (max > 0 && l.Count > max) o.Add($"    ... and {l.Count - max} more (--max 0 lists all)");
        }
        void NotCheckedLines() => Part("not checked, so the odds may be wrong", r.NotChecked, x => x);
        static string Note(ListOddsNote n) => n.List + (n.Index is { } i ? $", entry {i}, {n.Target}" : "") + ": " + n.Text;

        o.Add($"{r.Name} {r.Type} at level {r.Level}, winner {r.Winner}{(r.Copies.Count > 1 ? $" (copies: {string.Join(", ", r.Copies)})" : "")}");
        o.Add($"  the list {r.How}");
        o.Add($"  chance of nothing: {Pct(r.Nothing)}");
        Part("plugins", r.Shares, x => $"{x.Plugin}: {S(x.Entries, "entry", "entries")} of {r.Entries.Count}{(x.Share is { } p ? $", {Pct(p)} of what the list gives" : "")}");
        Part("entries", r.Entries, e => $"{e.Index}. {Pct(e.Chance)}  {e.Target}{(e.IsList ? " (list)" : "")}, level {e.Level}, count {e.Count}"
            + (e.ChanceNone > 0 ? $", chance of none {Pct(e.ChanceNone)}" : "") + (e.Conditions.Count > 0 ? ", conditioned" : "")
            + $", from {e.AddedBy}{(e.ChangedBy != null ? $", changed by {e.ChangedBy}" : "")}" + (e.Why != null ? $"; {(e.Never ? "never" : "not now")}: {e.Why}" : ""));
        Part("results", r.Items, i => $"{Pct(i.Chance)}  {i.Name}, {Num(i.Average)} on average");
        Part("can never appear", r.Never, Note);
        Part("depends on a condition", r.Conditional, Note);
        Part("nested lists", r.Nested, n => $"{n.List}, winner {n.Text}");
        Part("assumed", r.Assumed, x => x);
        NotCheckedLines();
        return o.Select(x => SafeText.OneLine(x)).ToList();
    }

    /// <summary>The result line's text, counted from what Lines and Json show.</summary>
    public static string Summary(ListOddsResult r) => r.Problem ??
        $"{S(r.Items.Count, "result", "results")} at level {r.Level}, {Pct(r.Nothing)} chance of nothing, {r.Never.Count} that can never appear, " +
        $"{r.Conditional.Count} with a condition{(r.NotChecked.Count > 0 ? $", {r.NotChecked.Count} not checked" : "")}";

    /// <summary>The whole result (never cut). Chances are 0 to 1.</summary>
    public static JsonObject Json(ListOddsResult r)
    {
        static JsonArray Texts(IEnumerable<string> l) => new(l.Select(x => (JsonNode)x!).ToArray());
        static JsonArray Notes(IEnumerable<ListOddsNote> l) => new(l.Select(n => (JsonNode)new JsonObject
        { ["list"] = n.List, ["entry"] = n.Index, ["target"] = n.Target, ["text"] = n.Text }).ToArray());
        return new JsonObject
        {
            ["problem"] = r.Problem, ["formKey"] = r.List.ToString(), ["name"] = r.Name, ["type"] = r.Type, ["level"] = r.Level,
            ["winner"] = r.Winner, ["copies"] = Texts(r.Copies), ["how"] = r.How, ["nothing"] = r.Nothing,
            ["plugins"] = new JsonArray(r.Shares.Select(x => (JsonNode)new JsonObject { ["plugin"] = x.Plugin, ["entries"] = x.Entries, ["share"] = x.Share }).ToArray()),
            ["entries"] = new JsonArray(r.Entries.Select(e => (JsonNode)new JsonObject
            {
                ["entry"] = e.Index, ["target"] = e.Target, ["isList"] = e.IsList, ["level"] = e.Level, ["count"] = e.Count, ["chanceNone"] = e.ChanceNone,
                ["chance"] = e.Chance, ["addedBy"] = e.AddedBy, ["changedBy"] = e.ChangedBy, ["conditions"] = Texts(e.Conditions), ["why"] = e.Why, ["never"] = e.Never,
            }).ToArray()),
            ["results"] = new JsonArray(r.Items.Select(i => (JsonNode)new JsonObject
            { ["formKey"] = i.FormKey.ToString(), ["name"] = i.Name, ["chance"] = i.Chance, ["average"] = i.Average }).ToArray()),
            ["never"] = Notes(r.Never), ["conditional"] = Notes(r.Conditional),
            ["nested"] = new JsonArray(r.Nested.Select(n => (JsonNode)new JsonObject { ["list"] = n.List, ["winner"] = n.Text }).ToArray()),
            ["assumed"] = Texts(r.Assumed), ["notChecked"] = Texts(r.NotChecked),
        };
    }
}
