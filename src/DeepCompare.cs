// One field-by-field comparer for two versions of a value (0.5.2). Until 0.5.1 there were two: check's itm rule
// (Overrides.DeepEq, the package-check gate) and conflict's (FieldCompare.DeepEq), both grown from the same itm-check
// code. They differed in six rules, and each command's answers depend on its own set, so the rules are options here and
// each command keeps exactly the answers it gave before (proved on the official masters and a 149-plugin load order).
//
// Mutagen's list types compare by reference, so lists and nested objects are walked by value. The order of the steps
// matters: reads are lazy, a damaged field throws when it is read, and a step that answers early never reads the rest.
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;

namespace SfModCheck;

public sealed class DeepCompare
{
    /// <summary>Deeper than this, two values count as different (a guard; real records stay far above it).</summary>
    public const int MaxDepth = 12;

    // ---- the six rules where the two commands differ ----

    /// <summary>Rule 1. Ask the value's own Equals before anything else (conflict). Mutagen's Equals runs its own deep
    /// comparison at every level of the walk, which check's itm rule avoids for speed (a set of armor object templates:
    /// 2 s for one record). With Equals first, the depth limit comes straight after it; without it, the depth limit
    /// comes after the value-type step, as itm-check had it.</summary>
    public bool EqualsFirst { get; init; }

    /// <summary>Rule 2. Walk a list that is a value type (Mutagen's memory slices) entry by entry (conflict), instead of
    /// asking its Equals (check). Byte blobs are compared by their bytes either way.</summary>
    public bool WalkValueTypeLists { get; init; }

    /// <summary>Rule 3. Compare a System.Type value with Equals (check) rather than walking its properties.</summary>
    public bool TypesByEquals { get; init; }

    /// <summary>Rule 4. An object with nothing to walk (no compared properties, no public fields) keeps its data out of
    /// sight, so only its own Equals can tell (check). Conflict calls two such objects equal: its Equals-first step has
    /// already said they differ by Equals, and the walk finds nothing.</summary>
    public bool EmptyByEquals { get; init; }

    /// <summary>Rule 5. The properties compared on a type, in order. Check skips bookkeeping and child records at every
    /// level and compares texts last; conflict skips only Mutagen's registration data (check: Overrides.FindCompared;
    /// conflict: FieldCompare.NestedProperties).</summary>
    public required Func<Type, PropertyInfo[]> SelectProperties { get; init; }

    /// <summary>Rule 6. Leave out Mutagen's undocumented "Unknown*" members (padding the Creation Kit fills with junk);
    /// conflict uses it to tell an "undocumented fields only" difference apart.</summary>
    public bool IgnoreUnknown { get; init; }

    /// <summary>Rule 7 (diff, 0.11.0). Leave out the members Mutagen names as padding: "Unused", "Unused1", "Unused2"
    /// and so on (a leveled-list entry's bytes 2-3 and 11). Longer names such as UnusedConditions or
    /// UnusedWorldspaceParent hold data and stay compared. Since 0.13.0 also a condition's (CTDA) padding, which
    /// Mutagen 0.54.4 names Unknown1 (the 3 bytes after the operator and flags) and Unknown2 (the 2 bytes after the
    /// function index) on Condition only; every other Unknown* member, ConditionData.Unknown3 (the third
    /// parameter) among them, stays compared.</summary>
    public bool IgnorePadding { get; init; }

    /// <summary>Whether a member name is one of Mutagen's padding names (rule 7).</summary>
    public static bool IsPadding(string name) =>
        name.StartsWith("Unused", StringComparison.Ordinal) && name.AsSpan(6).IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>Whether a member of holder is padding (rule 7): a padding name, a condition's CTDA padding, or a climate's phase length. Starfield stores
    /// no such length (each TNAM field of Starfield.esm's 47 climates ends one byte before it), so Mutagen reads a byte of what comes after the field.</summary>
    public static bool IsPadding(Type holder, string name) =>
        IsPadding(name) || (name is "Unknown1" or "Unknown2" && typeof(IConditionGetter).IsAssignableFrom(holder))
        || (name == "PhaseLength" && typeof(IClimateGetter).IsAssignableFrom(holder));

    bool Skipped(Type holder, string name) =>
        (IgnoreUnknown && name.StartsWith("Unknown")) || (IgnorePadding && IsPadding(holder, name));

    /// <summary>Rule 8 (diff, 0.11.0). Compare a list of scripts, or of script properties, by name instead of by
    /// position: Papyrus finds scripts and properties by name, so a resave that only reorders them changes nothing in
    /// game (the user's decision, 2026-11-21). Each entry of one list is matched with an equal entry of the same name
    /// in the other (entries that share a name, such as one script attached twice, are matched by value), so a
    /// changed name, flag or value, or a script or property added or removed, is still a difference. Names are
    /// compared exactly: a change of letter case alone counts as a change, although the game ignores case (a careful
    /// choice, stated in the README and CHANGELOG). Only these lists are matched by name: a record's or an alias's
    /// Scripts, a script's Properties, and the Members of one element of a struct array. Never an array property's
    /// elements (Objects, Structs), whose order is the array's order, nor a struct property's Members, which Mutagen
    /// reads as one entry (code-review, 0.11.0 VMAD order).</summary>
    public bool ScriptsByName { get; init; }

    /// <summary>Rule 9 (edit --drop-master, 0.31.0). Two byte blobs of the same kind always count as equal, so a
    /// compare tells only whether a value Mutagen reads as data (text, a number, a link) changed.</summary>
    public bool BlobsAlwaysEqual { get; init; }

    /// <summary>Rule 10 (edit --compact and --renumber, 0.37.0). The new keys of records that were renumbered: a link in the first value is equal
    /// to one in the second that has the new key, and not to one that kept the old. Not with EqualsFirst, which would see only the old.</summary>
    public IReadOnlyDictionary<FormKey, FormKey>? NewKeys { get; init; }

    /// <summary>Rule 11 (diff, 0.38.1). The two records the values are from, so that a link Mutagen gives as a number or as bytes is compared by the record it
    /// names. Not with EqualsFirst when the two builds' masters differ, which would see only the numbers.</summary>
    internal LinkPair? Links { get; init; }

    /// <summary>Which two records are compared, and the link of the new build that an old one is.</summary>
    internal sealed class LinkPair(Func<HiddenLink, HiddenLink> moved)
    {
        public DiffLinks.View? Old, New;
        public Func<HiddenLink, HiddenLink> Moved => moved;
    }

    /// <summary>The links and other parts of two values, when one of them holds such a link; null when neither does.</summary>
    /// <param name="ha">the object that has the member; null for an entry of a list</param>
    internal (IReadOnlyList<object>? Old, IReadOnlyList<object>? New, bool Same)? LinksIn(object? ha, object? hb, string member, object? a, object? b)
    {
        if (Links is not { Old: { } old, New: { } now } pair || a is null && b is null) return null;
        var (x, y) = (old.Parts(ha, member, a), now.Parts(hb, member, b));
        if (x is null && y is null)
            return a is uint or int && b is uint or int && !a.Equals(b) && DiffLinks.View.Renumbered(old, Number(a), now, Number(b), pair.Moved) ? ([], [], true) : null;
        return (x, y, x != null && y != null && x.Select(p => p is HiddenLink l ? pair.Moved(l) : p).SequenceEqual(y));

        static uint Number(object v) => v is int i ? unchecked((uint)i) : (uint)v;
    }

    /// <summary>Whether a and b, the values of one member of two records, are the same.</summary>
    internal bool EqMember(object ha, object hb, string member, object? a, object? b) => LinksIn(ha, hb, member, a, b)?.Same ?? Eq(a, b, 0);

    /// <summary>Rule 12 (conflict, patch, find --versions, triage, check and clean, 0.38.1). A link that Mutagen gives as a number, as bytes or as text is the
    /// record it names in its own plugin (HiddenCompare), so one number can be two values and two numbers one.</summary>
    public bool HiddenLinks { get; init; }

    /// <summary>Rule 13 (the same commands and patch's read-back, 0.38.1). The owner of a container's entry is compared by what it says, whatever type Mutagen
    /// gives it (SameOwner). diff has neither this nor rule 12.</summary>
    public bool OwnersByMeaning { get; init; }

    /// <summary>Rule 14 (copy, from a localized plugin). A text that is missing equals an empty one: a localized plugin has the number 0 for it.</summary>
    public bool NoTextIsEmpty { get; init; }

    /// <summary>Rule 15 (0.43.0: conflict, patch, triage and check's undoes-official, for a plugin whose string files weren't found). Two texts always count as
    /// equal, one that isn't there too, because nothing is known of the one that wasn't found (MissingTexts).</summary>
    public bool TextsAlwaysEqual { get; init; }

    /// <summary>Whether a member's list is matched by name (rule 8); holder: the type that holds the member.</summary>
    internal static bool NamedList(Type holder, string member) => member is "Scripts" or "Properties"
        || (member == "Members" && typeof(IScriptEntryStructsGetter).IsAssignableFrom(holder));

    /// <summary>A script's or script property's name; null for anything else.</summary>
    static string? NameOf(object? o) => o switch
    {
        IScriptEntryGetter s => s.Name ?? "",
        IScriptPropertyGetter p => p.Name ?? "",
        _ => null,
    };

    /// <summary>Whether rule 8 applies to a list: two or more entries, all scripts or all script properties.</summary>
    static bool AllNamed(List<object?> l) =>
        l.Count >= 2 && (l.All(o => o is IScriptEntryGetter) || l.All(o => o is IScriptPropertyGetter));

    /// <summary>Rule 8 for two lists of one length: every entry of la has its own equal entry of the same name in lb.
    /// Greedy matching is enough because Eq is an equivalence (equal values are interchangeable). In a name group of
    /// several entries, only entries with the same Hash are compared (equal values hash alike under the walking
    /// options rule 8 runs with), so many entries sharing one name cost one hash each instead of a compare per pair;
    /// an entry whose hash is 2 (a part couldn't be read) is compared with every free entry of its name, and so is every
    /// entry with new keys (rule 10) or links (rule 11), which the hash doesn't know.</summary>
    bool NamedEq(List<object?> la, List<object?> lb, int depth)
    {
        var free = new Dictionary<string, List<(object? Value, int? Hash)>>(StringComparer.Ordinal);
        foreach (var y in lb) (free.TryGetValue(NameOf(y)!, out var c) ? c : free[NameOf(y)!] = []).Add((y, null));
        foreach (var x in la)
        {
            if (!free.TryGetValue(NameOf(x)!, out var c) || c.Count == 0) return false;
            int i;
            if (c.Count == 1) i = Eq(x, c[0].Value, depth + 1) ? 0 : -1;
            else
            {
                for (int k = 0; k < c.Count; k++) c[k] = (c[k].Value, c[k].Hash ?? Hash(c[k].Value, depth + 1));
                int hx = Hash(x, depth + 1);
                i = c.FindIndex(y => (NewKeys != null || Links != null || hx == 2 || y.Hash == 2 || y.Hash == hx) && Eq(x, y.Value, depth + 1));
            }
            if (i < 0) return false;
            c.RemoveAt(i);
        }
        return true;
    }

    readonly ConcurrentDictionary<Type, PropertyInfo[]> props = new();
    readonly ConcurrentDictionary<Type, FieldInfo[]> fields = new();

    public PropertyInfo[] Properties(Type t) => props.GetOrAdd(t, t =>
        IgnoreUnknown || IgnorePadding ? SelectProperties(t).Where(p => !Skipped(t, p.Name)).ToArray() : SelectProperties(t));

    public FieldInfo[] Fields(Type t) => fields.GetOrAdd(t, t => t.GetFields(BindingFlags.Public | BindingFlags.Instance)
        .Where(f => !Skipped(t, f.Name)).ToArray());

    /// <summary>Whether a and b hold the same value. depth: how deep the walk is (0 for a record's field).</summary>
    public bool Eq(object? a, object? b, int depth) => Eq(a, b, depth, false);

    /// <summary>As <see cref="Eq(object?, object?, int)"/>; <paramref name="named"/>: a and b are held by a member whose
    /// list rule 8 matches by name (<see cref="NamedList"/>).</summary>
    bool Eq(object? a, object? b, int depth, bool named)
    {
        // an undocumented member that names another record is no undocumented difference (rule 12 over rule 6)
        if (IgnoreUnknown && HiddenLinks && depth == 0 && !HiddenCompare.SameLinks(a, b)) return false;
        if (NewKeys != null)
        {
            if (a is IFormLinkGetter la0 && b is IFormLinkGetter lb0)
                return la0.FormKeyNullable is { } from ? NewKeys.GetValueOrDefault(from, from) == lb0.FormKeyNullable : lb0.FormKeyNullable is null;
            // a condition's parameter that is a link gives the number as its index too
            if (ConditionWalker.Param(a) is { Kind: ConditionWalker.Kind.Link } pa && ConditionWalker.Param(b) is { Kind: ConditionWalker.Kind.Link } pb)
                return NewKeys.GetValueOrDefault(pa.Key, pa.Key) == pb.Key;
            // an entry of a dictionary (a package's data) is a value type, so its own Equals would answer for the links in it
            if (a?.GetType() is { IsGenericType: true } pair && pair.GetGenericTypeDefinition() == typeof(KeyValuePair<,>) && b?.GetType() == pair)
                return Properties(pair).All(p => Eq(p.GetValue(a), p.GetValue(b), depth + 1));
        }
        if (TextsAlwaysEqual && (a ?? b) is ITranslatedStringGetter) return true;
        if (HiddenLinks) (a, b) = HiddenCompare.Whole(a, b);
        if (EqualsFirst && Equals(a, b)) return !HiddenLinks || HiddenCompare.SameLinks(a, b);
        if (a is null || b is null) return a is null && b is null;
        if (a is HiddenCompare.Named || b is HiddenCompare.Named) return Equals(a, b);
        if (EqualsFirst && depth > MaxDepth) return false;
        // names and texts: the text itself (default language), whether it's stored in the plugin or in .strings files.
        // Walking a translated string's properties loads every language's strings files (1-2 s per record).
        if (a is ITranslatedStringGetter ta && b is ITranslatedStringGetter tb)
            return string.Equals(ta.String ?? (NoTextIsEmpty ? "" : null), tb.String ?? (NoTextIsEmpty ? "" : null), StringComparison.Ordinal);
        if (a is string || b is string) return a is string sa && b is string sb && string.Equals(sa, sb, StringComparison.Ordinal);
        if (OwnersByMeaning && a is IOwnerTargetGetter oa && b is IOwnerTargetGetter ob && (a.GetType() != b.GetType() || a is IUntypedOwnerGetter)) return SameOwner(oa, ob);
        if (a.GetType() != b.GetType()) return false;
        // byte blobs (unknown data, navmesh geometry): compare bytes, not slice positions in two different files
        if (Overrides.BlobEq(a, b) is bool blobs) return LinksIn(null, null, "", a, b)?.Same ?? (blobs || BlobsAlwaysEqual);
        // XCLC (cell grid) = X, Y, one byte of land flags, 3 unused bytes (see NOTICE). Mutagen 0.54.4
        // reads flags + unused as one 4-byte value, and Bethesda leaves junk in the unused bytes (Starfield.esm cell
        // 0151D8: A9CE0000), so compare only the point and the low byte (0.5.0).
        if (a is ICellGridGetter ga && b is ICellGridGetter gb) return Overrides.CellGridEq(ga, gb);
        var t = a.GetType();
        bool lists = a is IEnumerable && b is IEnumerable;
        // simple values: Equals is the answer (with Equals first it has already said no)
        if (t.IsValueType && !(WalkValueTypeLists && lists)) return !EqualsFirst && Equals(a, b);
        if (TypesByEquals && a is Type) return Equals(a, b);
        if (ReferenceEquals(a, b)) return true;   // (with Equals first, object.Equals has already said yes to the same instance)
        if (!EqualsFirst && depth > MaxDepth) return false;
        if (lists)
        {
            var la = ((IEnumerable)a).Cast<object?>().ToList(); var lb = ((IEnumerable)b).Cast<object?>().ToList();
            if (la.Count != lb.Count) return false;
            if (named && AllNamed(la) && AllNamed(lb)) return NamedEq(la, lb, depth);
            for (int i = 0; i < la.Count; i++) if (!Eq(la[i], lb[i], depth + 1)) return false;
            return true;
        }
        var ps = Properties(t);
        var fs = Fields(t);
        if (ps.Length == 0 && fs.Length == 0) return !EmptyByEquals || Equals(a, b);
        foreach (var p in ps)
        {
            var (va, vb) = HiddenLinks ? HiddenCompare.Get(p, a, b) : (p.GetValue(a), p.GetValue(b));
            if (LinksIn(a, b, p.Name, va, vb) is { } links)
            {
                if (!links.Same) return false;
                continue;
            }
            // a condition's parameter that is a link has the stored number as its index too
            if (HiddenLinks && a is IConditionDataGetter && ConditionWalker.Param(va) is { Kind: ConditionWalker.Kind.Link } pa && ConditionWalker.Param(vb) is { Kind: ConditionWalker.Kind.Link } pb)
            {
                if (pa.Key != pb.Key) return false;
                continue;
            }
            if (!Eq(va, vb, depth + 1, ScriptsByName && NamedList(t, p.Name))) return false;
        }
        foreach (var f in fs) if (!Eq(f.GetValue(a), f.GetValue(b), depth + 1, ScriptsByName && NamedList(t, f.Name))) return false;
        return true;
    }

    /// <summary>One owner of a container's entry, read as two types or twice as none. Mutagen gives an actor or a faction only when the plugin itself holds that record, and
    /// otherwise two links of any type, the second of which is a faction's rank or an actor's global variable.</summary>
    bool SameOwner(IOwnerTargetGetter a, IOwnerTargetGetter b)
    {
        var ((ownerA, secondA, rankA), (ownerB, secondB, rankB)) = (Parts(a), Parts(b));
        if (New(ownerA) != ownerB) return false;
        // a rank that Mutagen took for a link has its low three bytes as the ID, and the rank -1 names another plugin in each file
        return (rankA ?? rankB) is { } rank ? (rank & 0xFFFFFF) == (rankA is null ? secondA : secondB).ID
            : New(secondA) == secondB || secondA.ID == NoRank && secondB.ID == NoRank
            // any other rank is a record of the plugin's first full master, and the patch can have another one. Only patch's read-back (AsStored) calls these the same
            || !HiddenLinks && secondA.ID == secondB.ID && secondA.ID < 0x100;

        FormKey New(FormKey key) => NewKeys?.GetValueOrDefault(key, key) ?? key;

        static (FormKey Owner, FormKey Second, int? Rank) Parts(IOwnerTargetGetter o) => o switch
        {
            INpcOwnerGetter n => (n.Npc.FormKey, n.Global.FormKey, null),
            IFactionOwnerGetter f => (f.Faction.FormKey, FormKey.Null, f.RequiredRank),
            IUntypedOwnerGetter u => (u.OwnerData.FormKey, u.VariableData.FormKey, null),
            _ => default,
        };
    }

    /// <summary>The ID that Mutagen gives a faction owner's rank of -1 when it takes it for a link. No record has it.</summary>
    internal const uint NoRank = 0xFFFFFF;

    /// <summary>A hash that follows Eq's walk (lists in order, then the same properties and fields), for grouping long
    /// lists: values Eq finds equal by walking get the same hash. Meant for the walking options (conflict's): with
    /// EmptyByEquals or TypesByEquals two equal values may still hash apart, which only costs a slower search.
    /// 0 = null, 1 = past the depth limit, 2 = a part couldn't be read, 3 = a link of rule 11, or a value that rules 12 and 13 can call equal.</summary>
    public int Hash(object? v, int depth) => Hash(v, depth, false);

    int Hash(object? v, int depth, bool named)
    {
        if (v is null) return 0;
        if (depth > MaxDepth) return 1;
        if (v is string s) return s.GetHashCode();
        if (v is ITranslatedStringGetter && TextsAlwaysEqual) return 0;   // as no text
        if (v is ITranslatedStringGetter ts) return (ts.String ?? "").GetHashCode();   // as Eq
        var t = v.GetType();
        if (Links != null && ConditionWalker.Param(v) is { Kind: ConditionWalker.Kind.Link } link) return link.Key.GetHashCode();   // it gives its number too
        if (Overrides.BlobHash(v) is int blobHash) return blobHash;
        // what Eq can call equal although Mutagen gives it otherwise (rules 12 and 13) gets one hash
        if (OwnersByMeaning && v is IOwnerTargetGetter || HiddenLinks && v is ISnapLinkGetter) return 3;
        if (t.IsValueType && v is not IEnumerable) return v.GetHashCode();   // slices hash by entries, as Eq walks them (0.5.0)
        var h = new HashCode();
        h.Add(t);
        try
        {
            if (v is IEnumerable e)
            {
                var l = e.Cast<object?>().ToList();
                if (named && AllNamed(l))
                {
                    // rule 8: the same (name, hash) pairs in any order give one hash; each entry is hashed once
                    foreach (var (n, x) in l.Select(x => (NameOf(x)!, Hash(x, depth + 1)))
                        .OrderBy(p => p.Item1, StringComparer.Ordinal).ThenBy(p => p.Item2))
                    { h.Add(n, StringComparer.Ordinal); h.Add(x); }
                }
                else foreach (var x in l) h.Add(Hash(x, depth + 1));
                return h.ToHashCode();
            }
            foreach (var p in Properties(t))
            {
                if (HiddenLinks && HiddenMembers.MayHold(v, p.Name)) continue;
                var value = p.GetValue(v);
                // a list's entries are matched by hash, and one record can have two numbers
                h.Add(Links is { } l && (l.Old?.Parts(v, p.Name, value) ?? l.New?.Parts(v, p.Name, value)) != null ? 3 : Hash(value, depth + 1, ScriptsByName && NamedList(t, p.Name)));
            }
            foreach (var f in Fields(t)) h.Add(Hash(f.GetValue(v), depth + 1, ScriptsByName && NamedList(t, f.Name)));
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { return 2; }
        return h.ToHashCode();
    }

    // ---- the two commands' settings ----

    /// <summary>check's itm rule (the package-check gate): Equals only for simple values, child records and bookkeeping
    /// skipped at every level, texts compared last.</summary>
    public static readonly DeepCompare Itm = new()
    {
        EqualsFirst = false, WalkValueTypeLists = false, TypesByEquals = true, EmptyByEquals = true, HiddenLinks = true, OwnersByMeaning = true,
        SelectProperties = Overrides.FindCompared,
    };

    /// <summary>conflict: Equals first, then the walk.</summary>
    public static readonly DeepCompare Conflict = new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, TypesByEquals = false, EmptyByEquals = false, HiddenLinks = true, OwnersByMeaning = true,
        SelectProperties = SfModCheck.Conflict.FieldCompare.NestedProperties,
    };

    /// <summary>conflict's rules, with rule 15.</summary>
    public static readonly DeepCompare ConflictWithoutTexts = new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, TypesByEquals = false, EmptyByEquals = false, HiddenLinks = true, OwnersByMeaning = true, TextsAlwaysEqual = true,
        SelectProperties = SfModCheck.Conflict.FieldCompare.NestedProperties,
    };

    /// <summary>conflict's rules for a value of the finished patch and the copy it was made from. That copy has the patch's master list where it needs one (PatchLinks), so
    /// links that Mutagen gives as numbers are compared as they are stored.</summary>
    public static readonly DeepCompare AsStored = new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, TypesByEquals = false, EmptyByEquals = false, OwnersByMeaning = true,
        SelectProperties = SfModCheck.Conflict.FieldCompare.NestedProperties,
    };

    /// <summary>conflict's rules without rules 12 and 13: every value as Mutagen gives it (diff's detail lines).</summary>
    public static readonly DeepCompare ByNumber = new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, TypesByEquals = false, EmptyByEquals = false,
        SelectProperties = SfModCheck.Conflict.FieldCompare.NestedProperties,
    };

    /// <summary>diff's noise test: conflict's rules, leaving out Mutagen's padding members (rule 7) and comparing
    /// scripts and script properties by name, not by position (rule 8). Undocumented "Unknown*" members stay
    /// compared: they may hold real data.</summary>
    public static readonly DeepCompare DiffIgnoringPadding = Diff(noTextIsEmpty: false);

    /// <summary>The same with rule 14.</summary>
    public static readonly DeepCompare DiffOfTexts = Diff(noTextIsEmpty: true);

    static DeepCompare Diff(bool noTextIsEmpty) => new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, TypesByEquals = false, EmptyByEquals = false, IgnorePadding = true, ScriptsByName = true,
        NoTextIsEmpty = noTextIsEmpty, SelectProperties = SfModCheck.Conflict.FieldCompare.NestedProperties,
    };

    /// <summary>The same for a record and its master version, which are in two plugins (clean's proofs).</summary>
    public static readonly DeepCompare DiffWithMaster = new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, TypesByEquals = false, EmptyByEquals = false, IgnorePadding = true, ScriptsByName = true, HiddenLinks = true, OwnersByMeaning = true,
        SelectProperties = SfModCheck.Conflict.FieldCompare.NestedProperties,
    };

    /// <summary>The same for a version whose records have these new keys. Without EqualsFirst, an object with nothing to walk is asked itself.</summary>
    public static DeepCompare DiffWith(IReadOnlyDictionary<FormKey, FormKey> newKeys) => DiffWith(newKeys, null, true);

    /// <summary>The same for a build with other masters or new keys, whose records are those of links.</summary>
    internal static DeepCompare DiffWith(IReadOnlyDictionary<FormKey, FormKey> newKeys, LinkPair? links, bool scriptsByName) => new()
    {
        EqualsFirst = false, WalkValueTypeLists = true, TypesByEquals = true, EmptyByEquals = true, IgnorePadding = true, ScriptsByName = scriptsByName, NewKeys = newKeys, Links = links,
        SelectProperties = SfModCheck.Conflict.FieldCompare.NestedProperties,
    };

    /// <summary>conflict, leaving out Mutagen's "Unknown*" members.</summary>
    public static readonly DeepCompare ConflictIgnoringUnknown = new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, TypesByEquals = false, EmptyByEquals = false, IgnoreUnknown = true, HiddenLinks = true, OwnersByMeaning = true,
        SelectProperties = SfModCheck.Conflict.FieldCompare.NestedProperties,
    };
}
