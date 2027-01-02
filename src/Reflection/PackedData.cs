// Packed data as find shows it (0.42.0). Material swaps, atmospheres, weather, effects and more are kept in one block of bytes that carries its own names and
// types (ReflectionData). Here a block becomes plain values: texts, numbers, links, lists and groups of named parts. FindTree, FindWhere and FindVersions then
// treat them like Mutagen's own. A block that can't be read to its last byte stays a line of bytes.
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>A group of named parts in packed data.</summary>
/// <param name="names">the names of the parts it can have; a difference block holds only some of them</param>
/// <param name="links">the names of its parts that are links, also of those that are none</param>
internal sealed class PackedGroup(IReadOnlyList<(string Name, object? Value)> parts, IEnumerable<string> names, IEnumerable<string>? links = null) : IEquatable<PackedGroup>
{
    public IReadOnlyList<(string Name, object? Value)> Parts => parts;
    public IEnumerable<string> Names => names;
    public IEnumerable<string> Links => links ?? [];
    public (string Name, object? Value)? Part(string name) => parts.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Name: not null } p ? p : null;
    public bool Equals(PackedGroup? o) => o != null && parts.SequenceEqual(o.Parts);
    public override bool Equals(object? o) => Equals(o as PackedGroup);
    public override int GetHashCode() => parts.Count;
    public override string ToString() => $"{{{string.Join(", ", parts.Select(p => $"{p.Name}={FieldCompare.Dump(p.Value, 0, int.MaxValue)}"))}}}";
}

/// <summary>A list in packed data. The rows of a map are groups with a Key and a Value.</summary>
internal sealed class PackedList(IReadOnlyList<object?> rows) : IReadOnlyList<object?>, IEquatable<PackedList>
{
    public object? this[int at] => rows[at];
    public int Count => rows.Count;
    public IEnumerator<object?> GetEnumerator() => rows.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => rows.GetEnumerator();
    public bool Equals(PackedList? o) => o != null && rows.SequenceEqual(o);
    public override bool Equals(object? o) => Equals(o as PackedList);
    public override int GetHashCode() => rows.Count;
}

/// <summary>A link in packed data. The block doesn't say which type of record it names.</summary>
internal sealed class PackedLink(FormKey key) : IFormLinkGetter, IEquatable<PackedLink>
{
    readonly FormLink<IStarfieldMajorRecordGetter> link = new(key);
    public FormKey FormKey => key;
    public FormKey? FormKeyNullable => key;
    public bool IsNull => key.IsNull;
    public Type Type => typeof(IStarfieldMajorRecordGetter);
    public bool TryGetModKey(out ModKey plugin) => link.TryGetModKey(out plugin);
    bool ILink.TryResolveFormKey(ILinkCache cache, out FormKey found) => link.TryResolveFormKey(cache, out found);
    bool ILink.TryResolveCommon(ILinkCache cache, [MaybeNullWhen(false)] out IMajorRecordGetter found) => link.TryResolveCommon(cache, out found);
    public bool Equals(PackedLink? o) => key == o?.FormKey;
    public override bool Equals(object? o) => Equals(o as PackedLink);
    public override int GetHashCode() => key.GetHashCode();
}

internal static class PackedData
{
    /// <summary>The names of the parts that sf-mod-check adds: which of several classes a row is, and the two sides of a map's row.</summary>
    internal const string Class = "Class", Key = "Key", Value = "Value";

    /// <summary>The fields that hold packed data, by Mutagen's name.</summary>
    static readonly HashSet<string> Names = ["REFL", "Reflection", "ReflectionDiff", "PTCL", "PCCC", "XNSE"];

    /// <summary>Whether a field of this name and type holds packed data.</summary>
    internal static bool IsField(string name, Type type) => Names.Contains(name) && (Nullable.GetUnderlyingType(type) ?? type) is var t
        && (t == typeof(byte[]) || t.IsGenericType && t.GetGenericArguments() is [var of] && of == typeof(byte));

    /// <summary>The block's one object, when every byte was understood; else null.</summary>
    internal static (ReflectionData Data, ReflectionValue Root)? Read(ReadOnlySpan<byte> block) =>
        ReflectionData.TryParse(block) is { FullyDecoded: true, Objects: [var root] } data && (data.Classes.Any(c => c.IsUser) ? Named(root, data) : root) is { } named ? (data, named) : null;

    /// <summary>The Position of an object whose values stand one after another, each with its type, in the object that stores itself (a sound hook's do). ReflectionWriter writes it back so.</summary>
    internal const int Spread = -1;

    /// <summary>The value with each object that stores itself as one group with its fields' names; null when one of them holds something else than its fields, or
    /// when its classes go on without end or without a value.</summary>
    static ReflectionValue? Named(ReflectionValue v, ReflectionData data)
    {
        bool other = false;
        var now = In(v);
        return other ? null : now;

        ReflectionValue In(ReflectionValue x) => other ? x : x switch
        {
            ReflectionUser { Values: [ReflectionObject own] } u when own.TypeId == u.TypeId => u with { Values = [In(own)] },
            ReflectionUser u => u with { Values = [Gathered(u)] },
            ReflectionObject o => o with { Members = [.. o.Members.Select(m => m with { Value = In(m.Value) })] },
            ReflectionRef { Target: { } to } r => r with { Target = In(to) },
            ReflectionList l => l with { Items = [.. l.Items.Select(In)] },
            ReflectionMap m => m with { Pairs = [.. m.Pairs.Select(p => new KeyValuePair<ReflectionValue, ReflectionValue>(In(p.Key), In(p.Value)))] },
            _ => x,
        };

        ReflectionObject Gathered(ReflectionUser u)
        {
            var left = new Queue<ReflectionValue>(u.Values);
            var its = Group(u.Class, 0);
            other |= left.Count > 0;
            return its;

            ReflectionObject Group(ReflectionClass c, int depth)
            {
                other |= depth > ReflectionData.MaxDepth || c.Fields.Count == 0;
                return new(c.NameId, Spread, c, false, [.. c.Fields.Select((f, i) => new ReflectionMember(i, f, One(f, depth + 1)))]);
            }
            ReflectionValue One(ReflectionField f, int depth)
            {
                if (other) return u;
                if (data.Classes.FirstOrDefault(c => c.NameId == f.TypeId) is { } c) return Group(c, depth);
                if (left.TryDequeue(out var next) && next is ReflectionScalar s)
                {
                    if (s.TypeId == f.TypeId) return s;
                    if (f.TypeId == (uint)ReflectionBuiltInType.Ref && s.Value is uint) return new ReflectionRef(f.TypeId, s.Position, s.TypeId, s);
                }
                other = true;
                return u;
            }
        }
    }

    /// <summary>A member's value with its packed data as plain values; any other value as it is.</summary>
    /// <param name="holder">the object that has the member: its plugin says what the links mean</param>
    internal static object? Open(object holder, object? value) =>
        value != null && Overrides.TryBlob(value, out var bytes) && Read(bytes) is { } block ? Plain(block.Root, HiddenCompare.IdsOf(holder)) : value;

    /// <summary>The same for a record's own field. Mutagen reads one there of more than 65,535 bytes as empty, so that one is read from the plugin file.</summary>
    internal static object? OpenField((PluginInfo Plugin, IMajorRecordGetter Rec) copy, string field, object? value) =>
        value != null && Names.Contains(field) && Overrides.TryBlob(value, out var bytes) && bytes.Length == 0 && Large(copy.Plugin, copy.Rec) is { } large
            && Open(copy.Rec, large) is PackedGroup whole ? whole : Open(copy.Rec, value);

    /// <summary>Two versions of a member, with packed data as plain values. As they are when one of the blocks can't be read, or when the values are the same and
    /// only the bytes differ: the bytes are then the only difference that can be shown.</summary>
    internal static (object? A, object? B) OpenBoth(object? a, object? b, Func<object?, object?> openA, Func<object?, object?> openB)
    {
        var (x, y) = (a == null ? null : openA(a), b == null ? null : openB(b));
        return x is PackedGroup or null && y is PackedGroup or null && !Equals(x, y) ? (x, y) : (a, b);
    }

    static object? Plain(ReflectionValue v, IdMap? ids, bool link = false)
    {
        switch (v)
        {
            case ReflectionScalar { Value: uint number } when link: return number == 0 ? null : ids == null ? number : new PackedLink(PluginEdit.KeyFor(ids, number));
            case ReflectionScalar s: return s.Value;
            case ReflectionRef { Target: null }: return null;
            case ReflectionRef { Target: ReflectionObject o }: return Group(o, ids, o.Class.Name);
            case ReflectionRef { Target: ReflectionUser { Values: [ReflectionObject own] } }: return Group(own, ids, own.Class.Name);
            case ReflectionRef r: return Plain(r.Target, ids, IsLink(r));
            case ReflectionObject o: return Group(o, ids, null);
            case ReflectionList l: return new PackedList([.. l.Items.Select(i => Plain(i, ids))]);
            case ReflectionMap m: return new PackedList([.. m.Pairs.Select(p => new PackedGroup([(Key, Plain(p.Key, ids)), (Value, Plain(p.Value, ids))], [Key, Value]))]);
            default: return Plain(((ReflectionUser)v).Values[0], ids);
        }
    }

    static PackedGroup Group(ReflectionObject o, IdMap? ids, string? name)
    {
        var parts = o.Members.Select(m => (m.Field.Name, Plain(m.Value, ids, IsLink(o.Class, m.Field))));
        var names = o.Class.Fields.Select(f => f.Name);
        var links = o.Members.Where(m => IsLink(o.Class, m.Field) || m.Value is ReflectionRef r && IsLink(r)).Select(m => m.Field.Name);
        return new([.. name == null ? parts : parts.Prepend((Class, name))], name == null ? names : names.Prepend(Class), links);
    }

    /// <summary>Whether a pointer is a link to a record: those are stored as a number.</summary>
    internal static bool IsLink(ReflectionRef r) => r.TargetTypeId == (uint)ReflectionBuiltInType.UInt32;

    /// <summary>Whether a field is a link without being a pointer.</summary>
    internal static bool IsLink(ReflectionClass of, ReflectionField field) => ReflectionData.PlainFormIdFields.Contains((of.Name, field.Name));

    // ---- the plugin files ----

    /// <summary>The large block of each record that has one, read once for each open plugin. Not by its path: each line of a recipe can write the same file again.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IModGetter, Dictionary<FormKey, byte[]>> LargeIn = [];

    static byte[]? Large(PluginInfo plugin, IMajorRecordGetter rec)
    {
        if (HiddenCompare.IdsOf(rec) is not { } ids) return null;
        lock (LargeIn)
        {
            if (!LargeIn.TryGetValue(plugin.Mod, out var its)) LargeIn.Add(plugin.Mod, its = ReadLarge(plugin.Path, ids));
            return its.GetValueOrDefault(rec.FormKey);
        }
    }

    /// <summary>Which of a record's stored fields is a block of more than 65,535 bytes; -1 for none.</summary>
    internal static int LargeAt(List<(string Type, byte[] Data)> fields) => fields.FindIndex(f => f.Data.Length > ushort.MaxValue && ReflectionData.IsReflection(f.Data));

    static Dictionary<FormKey, byte[]> ReadLarge(string path, IdMap ids)
    {
        var found = new Dictionary<FormKey, byte[]>();
        using var f = new RawFile(path);
        new RawWalker(f, deep: false, (_, _, _) => { })
        {
            OnRecord = r =>
            {
                if (((r.Flags & Flags.Compressed) != 0 && r.Size >= 4 ? f.U32(r.Offset + 24) : r.Size) <= ushort.MaxValue) return;   // a compressed record starts with its full size
                var fields = Subrecords.Parse(PluginEdit.Body(f, r), out _);
                if (LargeAt(fields) is >= 0 and var at) found.TryAdd(PluginEdit.KeyFor(ids, r.FormId), fields[at].Data);
            },
        }.Walk();
        return found;
    }
}

/// <summary>The EditorIDs of the records that packed data names. Their types aren't known, and Mutagen would read every record of every plugin to find one, so
/// the plugins' record headers are read instead, once for each plugin.</summary>
internal sealed class PackedNames(IReadOnlyList<PluginInfo> plugins)
{
    readonly Dictionary<PluginInfo, (ulong[] Records, long[] Places, List<string> Files)> read = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<FormKey, string?> names = [];

    /// <summary>The last loaded copy's EditorID.</summary>
    public string? Name(FormKey key) => names.TryGetValue(key, out var name) ? name : names[key] = Find(key);

    /// <summary>A link as "EditorID [FormKey]".</summary>
    public string Text(FormKey key) => Name(key) is { } name ? $"{SafeText.OneLine(name)} [{key}]" : $"[{key}]";

    string? Find(FormKey key)
    {
        var file = key.ModKey.FileName.String;
        foreach (var p in plugins.OrderByDescending(p => p.Index))
        {
            bool Is(string other) => other.Equals(file, StringComparison.OrdinalIgnoreCase);
            if (!Is(p.FileName) && !p.Masters.Any(Is)) continue;
            if (!read.TryGetValue(p, out var its)) read[p] = its = Read(p);
            if (its.Files.FindIndex(Is) is var at && at < 0 || Array.BinarySearch(its.Records, (ulong)at << 32 | key.ID) is var i && i < 0) continue;
            using var f = new RawFile(p.Path);
            if (EditorIdAt(f, its.Places[i]) is { } name) return name;   // a partial form without one leaves it to an earlier copy
        }
        return null;
    }

    static (ulong[], long[], List<string>) Read(PluginInfo p)
    {
        var (records, places, files) = (new List<ulong>(), new List<long>(), new List<string>());
        if (HiddenCompare.IdsOf(p.Mod.EnumerateMajorRecords().FirstOrDefault() ?? (object)p) is not { } ids) return ([], [], files);
        using var f = new RawFile(p.Path);
        new RawWalker(f, deep: false, (_, _, _) => { })
        {
            OnRecord = r =>
            {
                var (file, local) = PluginEdit.DecodeFor(ids, r.FormId);
                var at = files.IndexOf(file);
                if (at < 0) { at = files.Count; files.Add(file); }
                records.Add((ulong)at << 32 | local);
                places.Add(r.Offset);
            },
        }.Walk();
        var (sorted, offsets) = (records.ToArray(), places.ToArray());
        Array.Sort(sorted, offsets);
        return (sorted, offsets, files);
    }

    static string? EditorIdAt(RawFile f, long at)
    {
        var body = f.Span(at + 24, (int)f.U32(at + 4));
        return RecordIndex.EditorId((f.U32(at + 8) & Flags.Compressed) != 0 ? Subrecords.Decompress(body, out _) : body);
    }
}
