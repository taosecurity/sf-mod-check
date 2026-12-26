// How the compares see a link that Mutagen gives as a plain number, as bytes or as text (0.38.1). A stored number means a record only with the
// master list of the plugin it is in: two plugins can hold one number and name two records, or two numbers and name one. So where both values
// were read from a plugin, a member that can hold such a link is compared, and shown, as the records it names. HiddenMembers and HiddenNumbers
// say where the links are; nothing here repeats it. A value built or copied in memory has no master list and is compared as it is stored.
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

static class HiddenCompare
{
    /// <summary>A value with the records in the place of the numbers that name them.</summary>
    /// <param name="text">how it is shown</param>
    internal sealed class Named(IReadOnlyList<object> parts, string text) : IEquatable<Named>
    {
        public bool Equals(Named? other) => other != null && parts.SequenceEqual(other.Parts);
        IReadOnlyList<object> Parts => parts;
        public override bool Equals(object? other) => Equals(other as Named);
        public override int GetHashCode() => parts.Aggregate(parts.Count, HashCode.Combine);
        public override string ToString() => text;
    }

    /// <summary>Mutagen keeps what it read an object with in a private field. CompareLinksTests fails when a new Mutagen has it no longer.</summary>
    internal static readonly Func<object, ParsingMeta?> MetaOf = MakeMetaOf();
    static readonly ConditionalWeakTable<IReadOnlySeparatedMasterPackage, IdMap> Maps = new();
    /// <summary>The master lists of the parts of a plugin's record that Mutagen builds in memory (a condition's data, a package's data), noted when they are read.</summary>
    static readonly ConditionalWeakTable<object, IdMap> InMemory = new();
    static readonly ConcurrentDictionary<Type, PropertyInfo[]> LinkedProperties = new();

    static Func<object, ParsingMeta?> MakeMetaOf()
    {
        var overlay = typeof(ParsingMeta).Assembly.GetType("Mutagen.Bethesda.Plugins.Binary.Overlay.PluginBinaryOverlay", throwOnError: true)!;
        var package = overlay.GetField("_package", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) ?? throw new MissingFieldException(overlay.FullName, "_package");
        var value = Expression.Parameter(typeof(object));
        return Expression.Lambda<Func<object, ParsingMeta?>>(Expression.Condition(Expression.TypeIs(value, overlay),
            Expression.Field(Expression.Field(Expression.Convert(value, overlay), package), "MetaData"), Expression.Constant(null, typeof(ParsingMeta))), value).Compile();
    }

    /// <summary>The master list of the plugin an object was read from; null for one made or copied in memory.</summary>
    internal static IdMap? IdsOf(object value) =>
        MetaOf(value)?.MasterReferences is { } package ? Maps.GetValue(package, Map) : InMemory.TryGetValue(value, out var ids) ? ids : null;

    static IdMap Map(IReadOnlySeparatedMasterPackage package)
    {
        return new(package.Raw.CurrentMod.FileName.String, StyleOf(package.Raw.CurrentMod), package.Raw.Masters.Select(m => (m.Master.FileName.String, StyleOf(m.Master))));

        Style StyleOf(ModKey file) => package.TryLookupModKey(file, true, out var style, out _) ? style switch { MasterStyle.Small => Style.Light, MasterStyle.Medium => Style.Medium, _ => Style.Full } : Style.Full;
    }

    /// <summary>A member of two values that are compared: as the records it names when both were read from a plugin, else as Mutagen gives it.</summary>
    public static (object? A, object? B) Get(PropertyInfo p, object a, object b)
    {
        object? va = p.GetValue(a), vb = p.GetValue(b);
        if (va is null && vb is null) return (null, null);
        if (HiddenMembers.MayHold(a, p.Name)) return IdsOf(a) is { } of && IdsOf(b) is { } ofB ? (In(a, va, of), In(b, vb, ofB)) : (va, vb);
        Note(a, va);
        Note(b, vb);
        return (va, vb);

        object? In(object holder, object? value, IdMap ids) => HiddenMembers.Parts(holder, p.Name, value, ids) is { } parts ? new Named(parts, string.Join(value is string ? "" : " ", parts)) : value;
    }

    /// <summary>Notes the master list for the parts of a value that Mutagen built in memory.</summary>
    /// <param name="holder">the object that has the value</param>
    static void Note(object holder, object? value)
    {
        if (value is IConditionDataGetter) { if (IdsOf(holder) is { } its) InMemory.AddOrUpdate(value, its); return; }
        if (value is IReadOnlyDictionary<sbyte, IAPackageDataGetter> inputs) { foreach (var input in inputs.Values) Note(holder, input); return; }
        if (value is null or string || !HiddenMembers.CanHold(value.GetType()) || (value is System.Collections.IEnumerable list ? list.Cast<object?>().FirstOrDefault() : value) is not { } one
            || MetaOf(one) != null || IdsOf(holder) is not { } ids) return;
        foreach (var part in HiddenMembers.HoldersIn(value)) if (MetaOf(part) == null) InMemory.AddOrUpdate(part, ids);
    }

    /// <summary>As Get, for a value that is shown: other numbers as the file holds them (Misread).</summary>
    public static (object? A, object? B) Shown(PropertyInfo p, object a, object b)
    {
        var (va, vb) = Get(p, a, b);
        return (Misread.Value(a, p.Name, va), Misread.Value(b, p.Name, vb));
    }

    /// <summary>Two values, as the records they name where the whole value does that: a placed object's snap links. An entry of a package's data gives its value.</summary>
    public static (object? A, object? B) Whole(object? a, object? b)
    {
        if (a is ISnapLinkGetter sa && b is ISnapLinkGetter sb && IdsOf(a) is { } ids && IdsOf(b) is { } idsB)
            return (Links("XSL1", Snap(sa), ids, Nodes) ?? a, Links("XSL1", Snap(sb), idsB, Nodes) ?? b);
        return Input(a) is { } pa && Input(b) is { } pb && pa.Key == pb.Key ? (pa.Value, pb.Value) : (a, b);

        static (sbyte Key, object? Value)? Input(object? entry) => entry switch
        {
            KeyValuePair<sbyte, APackageData> p => (p.Key, p.Value),
            KeyValuePair<sbyte, IAPackageDataGetter> p => (p.Key, p.Value),
            _ => null,
        };
    }

    /// <summary>A record's own field, for a compare: every one goes through here first. Bytes with links in them (a navmesh spline's references) are the records they name.</summary>
    public static object? Field(object record, string field, object? value)
    {
        if (field == nameof(IPlacedObjectGetter.XNSE) && record is IPlacedObjectGetter && value != null && Overrides.TryBlob(value, out var bytes) && IdsOf(record) is { } ids)
            return Links("XNSE", bytes.ToArray(), ids) ?? value;
        Note(record, value);
        return value;
    }

    /// <summary>A field's bytes with the records in the place of the links; null when it isn't laid out as expected.</summary>
    /// <param name="after">what is shown after a link, from the bytes and the place after it; the links and then all the bytes when null</param>
    static Named? Links(string field, byte[] data, IdMap ids, Func<byte[], int, string>? after = null)
    {
        if (HiddenNumbers.Links("REFR", field, data) is not { } links) return null;
        var (parts, end) = (new List<object>(), 0);
        foreach (var at in links)
        {
            parts.Add(Convert.ToHexString(data, end, at - end));
            parts.Add(PluginEdit.KeyFor(ids, LinkPlaces.U32(data, at)));
            end = at + 4;
        }
        parts.Add(Convert.ToHexString(data, end, data.Length - end));
        return new(parts, string.Join("; ", links.Zip(parts.OfType<FormKey>()).Select(l => l.Second + after?.Invoke(data, l.First + 4))) + (after == null ? $" in {Convert.ToHexString(data)}" : ""));
    }

    /// <summary>The node pairs of a snap link: their count, then two numbers each.</summary>
    static string Nodes(byte[] data, int at) => LinkPlaces.U32(data, at) is var n && n == 0 ? "" : $" (nodes {string.Join(", ", Enumerable.Range(0, (int)n).Select(i => $"{LinkPlaces.U32(data, at + 4 + i * 8)} to {LinkPlaces.U32(data, at + 8 + i * 8)}"))})";

    /// <summary>The records that a record read from a plugin names in the links compared here.</summary>
    public static IEnumerable<FormKey> LinksOf(IMajorRecordGetter record) => IdsOf(record) is not { } ids ? []
        : HiddenMembers.Links(record, ids).Select(h => h.Key).Concat(record is IPlacedObjectGetter { SnapLinks: { } snaps }
            ? snaps.Select(Snap).SelectMany(d => HiddenNumbers.Links("REFR", "XSL1", d) is { } at ? at.Select(i => PluginEdit.KeyFor(ids, LinkPlaces.U32(d, i))) : []) : []);

    /// <summary>A snap link's bytes. Mutagen reads the count as a link, and the rest as pairs of numbers.</summary>
    static byte[] Snap(ISnapLinkGetter snap) =>
        [.. BitConverter.GetBytes(snap.LinkedReference.FormKey.ID), .. snap.Links.SelectMany(l => (byte[])[.. BitConverter.GetBytes(l.ParentNode), .. BitConverter.GetBytes(l.LinkedNode)])];

    /// <summary>Whether two values that Mutagen, which sees only the numbers, calls equal name the same records.</summary>
    public static bool SameLinks(object? a, object? b)
    {
        (a, b) = Whole(a, b);
        if (a is Named || b is Named) return Equals(a, b);
        if (a is null || b is null || ReferenceEquals(a, b) || a is string) return true;
        if (!HiddenMembers.CanHold(a.GetType()) || a.GetType() != b.GetType()) return true;
        if (a is System.Collections.IEnumerable la && b is System.Collections.IEnumerable lb) return la.Cast<object?>().Zip(lb.Cast<object?>()).All(x => SameLinks(x.First, x.Second));
        foreach (var p in LinkedProperties.GetOrAdd(a.GetType(), _ => Conflict.FieldCompare.NestedProperties(a.GetType())
            .Where(p => HiddenMembers.CanHold(p.PropertyType) || HiddenMembers.MayHold(a, p.Name)).ToArray()))
        {
            var (va, vb) = Get(p, a, b);
            if (!SameLinks(va, vb)) return false;
        }
        return true;
    }
}
