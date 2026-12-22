// Moved from an older private tool (FieldCompare.cs) into sfmodcheck on 2026-11-16.
// Field-by-field comparison of two versions of the same record (DeepEq/Dump come from itm-check).
using System.Collections;
using System.Reflection;
using Mutagen.Bethesda.Plugins.Records;

namespace SfModCheck.Conflict;


public static class FieldCompare
{
    // Bookkeeping that differs between plugins without changing the record.
    static readonly HashSet<string> Ignored =
    [
        "VersionControl", "Version2", "FormVersion", "Timestamp", "TemporaryTimestamp", "UnknownGroupData",
        "TemporaryUnknownGroupData", "IsCompressed", "FormKey", "Registration", "StaticRegistration",
        "PersistentTimestamp", "PersistentUnknownGroupData", "SubCellsTimestamp", "SubCellsUnknown",
        "TopCellTimestamp", "TopCellUnknown",
        // Typed views of MajorRecordFlagsRaw, which is compared instead.
        "StarfieldMajorRecordFlags", "MajorFlags",
        // Worldspace data the Creation Kit regenerates; plugins rarely carry it and the engine copes.
        "OffsetData", "CellSizeData", "LargeReferences",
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

    // The value this version contributes for a field, or null if it is a partial form that leaves the field alone.
    public static bool Provides(IMajorRecordGetter r, PropertyInfo p, out object? value)
    {
        value = Get(p, r);
        return !(IsPartial(r) && (IsEmpty(value) || IsBlank(r, p, value)));
    }

    /// <summary>Whether a value is only what Mutagen gives for a field the file doesn't hold (0.36.0): a size of zeros, a
    /// light's field of view of 90, an empty description. Such a field is never null, so IsEmpty can't tell. It is
    /// compared with the same field of a made-up record of that type that holds no fields. A copy that stores that very
    /// value reads the same.</summary>
    public static bool IsBlank(IMajorRecordGetter r, PropertyInfo p, object? value)
    {
        if (value is null || BlankOf(r) is not { } blank) return false;
        object? none;
        try { none = Get(p, blank); }
        catch (Exception e) when (Fatal.Recoverable(e)) { return false; }   // an NPC's Flags and Level: no default to mistake
        return DeepEq(value, none, 0);
    }

    static readonly Dictionary<Type, IMajorRecordGetter?> Blanks = new();

    // A record of r's type that holds no fields, read the way a plugin's own records are, or null when Mutagen can't
    // read such a record or r isn't of a type with a group of its own. A topic is read inside a quest; no other such type
    // (a placed object, a dialogue line) has a field like this.
    static IMajorRecordGetter? BlankOf(IMajorRecordGetter r)
    {
        var t = r.GetType();
        lock (Blanks)
        {
            if (Blanks.TryGetValue(t, out var made)) return made;
            try { made = SfModCheck.Checker.SigsOf(t)?.Select(ReadBlank).FirstOrDefault(b => b?.GetType() == t); }
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"no empty {r.Registration.ClassType.Name} to compare partial copies with: {e.GetType().Name}"); }
            return Blanks[t] = made;
        }
    }

    // A plugin in memory: its header (HEDR), then one group with one record of the type and no fields. A topic (DIAL) goes
    // in the child group (type 10) of a quest with no fields.
    static IMajorRecordGetter? ReadBlank(string sig)
    {
        static byte[] Record(string type, byte id) =>
            [.. System.Text.Encoding.ASCII.GetBytes(type), .. new byte[8], id, 8, 0, 0, 0, 0, 0, 0, 0x45, 2, 0, 0];
        static byte[] Group(ReadOnlySpan<byte> label, byte type, byte[] body) =>
            [.. "GRUP"u8, .. BitConverter.GetBytes(24 + body.Length), .. label, type, .. new byte[11], .. body];
        byte[] file =
        [
            .. "TES4"u8, 18, 0, 0, 0, .. new byte[12], 0x45, 2, 0, 0,
            .. "HEDR"u8, 12, 0, .. BitConverter.GetBytes(0.96f), 1, 0, 0, 0, 0, 9, 0, 0,
            .. sig == "DIAL"
                ? Group("QUST"u8, 0, [.. Record("QUST", 0), .. Group([0, 8, 0, 0], 10, Record(sig, 1))])
                : Group(System.Text.Encoding.ASCII.GetBytes(sig), 0, Record(sig, 0)),
        ];
        return Mutagen.Bethesda.Starfield.StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(file, writable: false),
            Mutagen.Bethesda.Starfield.StarfieldRelease.Starfield, Mutagen.Bethesda.Plugins.ModKey.FromFileName("Blank.esm"), null)
            .EnumerateMajorRecords().LastOrDefault();   // the topic, not its quest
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

    public static string Show(IMajorRecordGetter rec, string field, int max = 600)
    {
        try
        {
            var p = rec.GetType().GetProperty(field);
            var s = p is null ? "?" : Dump(Get(p, rec)).Replace("\n", " ").Replace("|", "/");
            return s.Length > max ? s[..max] + "…" : s;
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
            .Select(p => p.Name + "=" + Dump(p.GetValue(v), depth + 1, take))) + "}";
    }
}
