// Moved from an older private tool (FieldCompare.cs) into sfmodcheck on 2026-11-16.
// Field-by-field comparison of two versions of the same record (DeepEq/Dump come from itm-check).
using System.Collections;
using System.Reflection;
using Mutagen.Bethesda.Plugins.Records;
using SF = Mutagen.Bethesda.Starfield;

namespace SfModCheck.Conflict;


public static class FieldCompare
{
    /// <summary>Worldspace data the Creation Kit regenerates; plugins rarely carry it and the engine copes.</summary>
    internal static readonly string[] MadeAnew = ["LargeReferences", "OffsetData", "CellSizeData"];

    // Bookkeeping that differs between plugins without changing the record.
    static readonly HashSet<string> Ignored =
    [
        "VersionControl", "Version2", "FormVersion", "Timestamp", "TemporaryTimestamp", "UnknownGroupData",
        "TemporaryUnknownGroupData", "IsCompressed", "FormKey", "Registration", "StaticRegistration",
        "PersistentTimestamp", "PersistentUnknownGroupData", "SubCellsTimestamp", "SubCellsUnknown",
        "TopCellTimestamp", "TopCellUnknown",
        // Typed views of MajorRecordFlagsRaw, which is compared instead.
        "StarfieldMajorRecordFlags", "MajorFlags",
        .. MadeAnew,
    ];
    public static IReadOnlyCollection<string> IgnoredFields => Ignored;
    const int CompressedFlag = 0x40000;
    public const int PartialFormFlag = 0x4000;

    static readonly Dictionary<Type, PropertyInfo[]> PropCache = new();

    // Top-level fields worth comparing. Child records (cell refs, quest topics, worldspace blocks) are records in their own right.
    public static PropertyInfo[] Fields(Type t)
    {
        lock (PropCache)
        {
            if (PropCache.TryGetValue(t, out var cached)) return cached;
            var props = t.GetProperties()
                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && !Ignored.Contains(p.Name) && !HoldsRecords(p.PropertyType))
                .ToArray();
            return PropCache[t] = props;
        }
    }

    static bool HoldsRecords(Type t)
    {
        if (typeof(IMajorRecordGetter).IsAssignableFrom(t)) return true;
        var elem = t.IsGenericType && typeof(IEnumerable).IsAssignableFrom(t) ? t.GetGenericArguments().LastOrDefault() : null;
        return elem is not null && (typeof(IMajorRecordGetter).IsAssignableFrom(elem) || elem.Name.Contains("Block"));
    }

    public static object? Get(PropertyInfo p, object rec)
    {
        var v = p.GetValue(rec);
        if (p.Name == "MajorRecordFlagsRaw" && v is int flags) return flags & ~(CompressedFlag | PartialFormFlag);
        return v;
    }

    // Starfield partial forms carry only the fields they change; an absent field means "keep the earlier value".
    public static bool IsPartial(IMajorRecordGetter r) => (r.MajorRecordFlagsRaw & PartialFormFlag) != 0;

    public static bool IsEmpty(object? v) => v switch
    {
        null => true,
        string s => s.Length == 0,
        Mutagen.Bethesda.Plugins.IFormLinkGetter fl => fl.IsNull,
        IEnumerable e => !e.Cast<object?>().Any(),
        _ when v.GetType().IsValueType => v.Equals(Activator.CreateInstance(v.GetType())),  // 0, false, first enum value
        _ => false,
    };

    // The value this version contributes for a field, or null if it is a partial form that leaves the field alone. 0.44.0: a 0, a false, an
    // empty text, list or link that the partial form's file holds is a value it sets.
    public static bool Provides(IMajorRecordGetter r, PropertyInfo p, out object? value)
    {
        try { value = Get(p, r); }
        catch (Exception e) when (Fatal.Recoverable(e) && PartialForm.LeavesOut(r, p)) { value = null; return false; }
        return !IsPartial(r) || (IsEmpty(value) ? PartialForm.SetsEmpty(r, p) : IsHeld(r, p));
    }

    /// <summary>The same for copy i of a record whose copies are known (0.38.0). A partial quest's script property values are
    /// not among them, because the game doesn't use them (PartialQuest). quest: PartialQuest.Of, null for every record without such values.</summary>
    public static bool Provides(PartialQuest? quest, int i, IMajorRecordGetter r, PropertyInfo p, out object? value)
    {
        if (quest is null || p.Name != PartialQuest.Field) return Provides(r, p, out value);
        value = quest.Used(i);
        return quest.Provides(i);
    }

    /// <summary>Get, for copy i of a record whose copies are known (0.38.0, as Provides above).</summary>
    public static object? Get(PartialQuest? quest, int i, PropertyInfo p, IMajorRecordGetter rec) =>
        quest is null || p.Name != PartialQuest.Field ? Get(p, rec) : quest.Used(i);

    /// <summary>Provides, for copy i, for a compare with another plugin's copy: links in a field Mutagen gives as bytes are the records they name (0.38.1).</summary>
    public static bool Compared(PartialQuest? quest, int i, IMajorRecordGetter r, PropertyInfo p, out object? value)
    {
        var provides = Provides(quest, i, r, p, out var held);
        value = HiddenCompare.Field(r, p.Name, held);
        return provides;
    }

    /// <summary>Whether the plugin's own copy of the record holds the subrecord a field is read from (0.36.0). Mutagen gives
    /// some fields a value even when the file doesn't hold them (a size of zeros, a light's field of view of 90, an empty
    /// description, a topic's priority of 50), so the value can't tell. Its reader keeps what it found of
    /// field X in a private member: _XOverlay, _XLocation or _X, null when the file has none, or _X_IsSet for a field inside
    /// a larger subrecord. A field without one counts as held: PartialDefaultFieldTests checks every record type, and fails
    /// when such a field reads as set in a copy that holds nothing.</summary>
    public static bool IsHeld(IMajorRecordGetter r, PropertyInfo p)
    {
        return TestOf(r.GetType(), p.Name) is not { } held || held(r);
    }

    internal static Func<object, bool>? TestOf(Type t, string field)
    {
        lock (HeldBy)
            return HeldBy.TryGetValue((t, field), out var held) ? held : HeldBy[(t, field)] = HeldTest(t, field);
    }

    /// <summary>One field a partial copy holds only part of (0.36.0): the copy (an index into the versions), the parts it
    /// leaves out, each as the names that lead to it, and the earlier copy that holds them.</summary>
    public sealed record PartOnly(string Field, int At, int From, List<string[]> LeftOut)
    {
        public string Text => string.Join(", ", LeftOut.Select(p => string.Concat(p.Select((n, i) => i > 0 && n[0] != '[' ? "." + n : n))));
    }

    /// <summary>The first field that a partial copy above index `after` holds only part of (0.36.0). Mutagen builds some
    /// fields from several subrecords (a model from its mesh, light layer and material swaps), and a partial copy may hold
    /// just one of them; the others then read as empty or 0, as if it set them so. The parts are compared with the copy the
    /// field came from before it. A list counts as one value: a partial copy that holds a list holds it whole. Only the
    /// last copy that holds the field counts, as in the game; olderToo looks at the partial copies under it as well.</summary>
    public static PartOnly? HeldInPart(IReadOnlyList<IMajorRecordGetter> copies, PropertyInfo p, int after = -1, bool olderToo = false)
    {
        for (int at = copies.Count - 1; at > 0 && at > after; at--)
        {
            // a full copy holds every field whole, so it isn't read here: one of its fields may be one Mutagen can't read
            if (!IsPartial(copies[at])) { if (olderToo) continue; return null; }
            if (!Provides(copies[at], p, out var part)) continue;
            for (int from = at - 1; from >= 0 && copies[from].GetType() == copies[at].GetType(); from--)
            {
                if (!Provides(copies[from], p, out var whole)) continue;
                var left = new List<string[]>();
                AddLeftOut(part, whole, [p.Name], left);
                if (left.Count > 0) return new(p.Name, at, from, left);
                if (!IsPartial(copies[from])) break;   // a partial copy may lack the same part, so look under it
            }
            if (!olderToo) return null;
        }
        return null;
    }

    /// <summary>The partial copies above index `after` whose file doesn't show what they set a field to (PartialForm.Doubt), the last one first (0.44.0). One that may empty the
    /// field counts only when a copy under it has a value there. Only copies over the last one that holds the field count; olderToo looks at the others as well.</summary>
    public static IEnumerable<(int At, string Why)> InDoubt(IReadOnlyList<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, PropertyInfo p, int after = -1, bool olderToo = false)
    {
        for (int at = copies.Count - 1; at > 0 && at > after; at--)
        {
            var (plugin, rec) = copies[at];
            if (!IsPartial(rec)) { if (olderToo) continue; yield break; }
            if (PartialForm.Doubt(plugin.FileName, rec, p) is var (why, always)) { if (always || HasValue(at)) yield return (at, why); }
            else if (!olderToo && Provides(rec, p, out _)) yield break;
        }
        bool HasValue(int over)
        {
            for (int from = over - 1; from >= 0 && copies[from].Rec.GetType() == copies[over].Rec.GetType(); from--)
                if (Provides(copies[from].Rec, p, out var under)) return !IsEmpty(under);
            return false;
        }
    }

    // a male and a female value, each from subrecords of its own; Mutagen's class for the two is a list as well
    internal static bool IsGendered(Type t) => t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IGenderedItemGetter<>));

    static void AddLeftOut(object? part, object? whole, string[] path, List<string[]> left)
    {
        if (part is null || whole is null || part.GetType() != whole.GetType()) return;
        // the weather reader's two lists of fixed length, an entry for each cloud layer
        if (part is IEnumerable a && whole is IEnumerable b && !IsGendered(part.GetType()))
        {
            if (path.Length > 1 || path[0] is not ("CloudTextures" or "Clouds")) return;
            int i = 0;
            foreach (var (x, y) in a.Cast<object?>().Zip(b.Cast<object?>()))
            {
                string[] at = [.. path, $"[{i++}]"];
                if (x is null && y is not null) left.Add(at); else AddLeftOut(x, y, at, left);
            }
            return;
        }
        if (part.GetType().Namespace?.StartsWith("Mutagen") != true || part is Mutagen.Bethesda.Plugins.IFormLinkGetter) return;
        // a reader with this method reads subrecords; the others read one struct, where an empty value is one it holds
        bool several = part.GetType().GetMethod("FillRecordType") is not null;
        foreach (var n in NestedProperties(part.GetType()))
        {
            object? x = n.GetValue(part), y = n.GetValue(whole);
            var held = TestOf(part.GetType(), n.Name);
            // a list has no marker: it is just empty when the file has none of its entries. A nullable number or switch is
            // null then, and 0 or false is a value the earlier copy holds (0.36.1: a weather with every cloud layer disabled)
            bool optional = Nullable.GetUnderlyingType(n.PropertyType) is not null;
            if (held is null ? (several && !optional ? IsEmpty(x) : x is null) && (optional ? y is not null : !IsEmpty(y)) : !held(part) && held(whole) && !DeepEq(x, y, 0)) left.Add([.. path, n.Name]);
            else AddLeftOut(x, y, [.. path, n.Name], left);
        }
    }

    static readonly Dictionary<(Type, string), Func<object, bool>?> HeldBy = new();

    static Func<object, bool>? HeldTest(Type? t, string field)
    {
        // three fields with a reader of their own: a weather's 29 cloud textures and 32 cloud layers are always there, each
        // one null (or a layer with nothing in it) when the file says nothing, and a magic effect's archetype is in its DATA
        if (typeof(SF.IWeatherGetter).IsAssignableFrom(t) && field == "CloudTextures")
            return r => ((IEnumerable)r.GetType().GetProperty(field)!.GetValue(r)!).Cast<object?>().Any(c => c is not null);
        if (typeof(SF.IWeatherGetter).IsAssignableFrom(t) && field == nameof(SF.IWeatherGetter.Clouds))
            return r => ((SF.IWeatherGetter)r).Clouds.Any(c => c.Enabled is not null || c.XSpeed is not null || c.YSpeed is not null || c.Colors is not null || c.Alphas is not null);
        if (typeof(SF.IMagicEffectGetter).IsAssignableFrom(t) && field == nameof(SF.IMagicEffectGetter.Archetype)) field = "DATA";
        const BindingFlags Own = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        for (; t is not null; t = t.BaseType)
        {
            if (t.GetProperty($"_{field}_IsSet", Own) is { } isSet && isSet.PropertyType == typeof(bool)) return r => (bool)isSet.GetValue(r)!;
            // _XOverlay first: an armor addon's BoneDataModifiers has a _XLocation too, which is never filled
            foreach (var name in new[] { $"_{field}Overlay", $"_{field}Location", $"_{field}" })
                if (t.GetField(name, Own) is { } at && (!at.FieldType.IsValueType || Nullable.GetUnderlyingType(at.FieldType) is not null)) return r => at.GetValue(r) is not null;
        }
        return null;
    }

    /// <summary>Provides for the commands that show one record's values (find, summary): a nullable field (an optional
    /// subrecord) counts as left out only when it is null, so a partial copy that sets it to 0 or false provides it
    /// (0.32.0 for find --fields, shared with --where and summary in 0.36.0).</summary>
    public static bool ProvidesOptional(IMajorRecordGetter r, PropertyInfo p, out object? value)
    {
        if (Nullable.GetUnderlyingType(p.PropertyType) == null) return Provides(r, p, out value);
        value = Get(p, r);
        return value != null || !IsPartial(r);
    }

    // Since 0.5.2 the comparison itself is DeepCompare (DeepCompare.cs), shared with check's itm rule; conflict keeps its
    // own settings there (Equals first, then the walk). ignoreUnknown: skip Mutagen's undocumented "Unknown*" members.
    public static bool DeepEq(object? a, object? b, int depth, bool ignoreUnknown = false) =>
        (ignoreUnknown ? DeepCompare.ConflictIgnoringUnknown : DeepCompare.Conflict).Eq(a, b, depth);

    // A hash that follows DeepEq's walk, for grouping long lists: values DeepEq finds equal by walking get the same hash.
    public static int DeepHash(object? v, int depth, bool ignoreUnknown = false) =>
        (ignoreUnknown ? DeepCompare.ConflictIgnoringUnknown : DeepCompare.Conflict).Hash(v, depth);

    /// <summary>The properties conflict's comparison walks on a nested value: every readable, non-indexer public one
    /// except Mutagen's registration data (and a cell grid's raw Flags, compared through CellGridEq instead).</summary>
    public static PropertyInfo[] NestedProperties(Type t) => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && !SkipNested(t, p)).ToArray();

    // Registration metadata, and XCLC flags, which hold leftover junk bytes that differ in every official file.
    // Since 0.5.0 DeepEq compares a CellGrid's real land-flag byte itself (Overrides.CellGridEq) before this walk;
    // DeepHash still skips Flags, which keeps equal grids on equal hashes.
    static bool SkipNested(Type t, PropertyInfo p) =>
        p.Name is "StaticRegistration" or "Registration"
        || (p.Name == "Flags" && t.Name.Contains("CellGrid"));

    internal static string Show(object? value, int max)
    {
        var s = Dump(value).Replace("\n", " ").Replace("|", "/");
        return s.Length > max ? s[..max] + "…" : s;
    }

    public static string Show(IMajorRecordGetter rec, string field, int max = 600)
    {
        try
        {
            var p = rec.GetType().GetProperty(field);
            return Show(p is null ? "?" : Misread.Value(null, field, Get(p, rec)), max);
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { SfModCheck.Overrides.OnUnreadable?.Invoke(); return $"(unreadable: {e.GetType().Name})"; }
    }

    // take: how many entries of a list are shown (triage's field-by-field detail shows them all, 0.17.0).
    internal static string Dump(object? v, int depth = 0, int take = 20)
    {
        if (v is null) return "null";
        if (v is Mutagen.Bethesda.Plugins.IFormLinkGetter fl) return fl.FormKey.ToString();
        if (v is Mutagen.Bethesda.Strings.ITranslatedStringGetter ts) return $"\"{SafeText.OneLine(ts.String)}\"";
        if (v is Mutagen.Bethesda.Starfield.ICellGridGetter g) return $"CellGrid{{Point={g.Point}, LandFlags={SfModCheck.Overrides.LandFlagsText(g)}}}";   // without the junk bytes (0.5.0)
        var t = v.GetType();
        if (v is IEnumerable e and not string)
            return "[" + string.Join("; ", e.Cast<object?>().Take(take).Select(x => Dump(x, depth + 1, take))) + "]";
        if (v is string || t.IsPrimitive || t.IsEnum || depth > 3 || t.Namespace?.StartsWith("Mutagen") != true) return v.ToString() ?? "";
        return t.Name.Replace("BinaryOverlay", "") + "{" + string.Join(", ", t.GetProperties().Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && !SkipNested(t, p))
            .Select(p => Misread.NameOf(p) + "=" + Dump(Misread.Get(p, v), depth + 1, take))) + "}";
    }
}
