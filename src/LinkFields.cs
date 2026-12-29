// 0.36.0: the field a link sits in. Mutagen's own list of a record's links gives each link's kind and target, not its
// field, and one kind of link serves many fields: a teleport door and a script's placed object are both "a placed
// object". So a record type the official masters use in one field was accepted in all of them (CRIT of 2026-12-22).
// This walks a record's fields by their declared types and opens only those that can hold the kind looked for.
// A field of a record is named by the record type ("FACT.MerchantContainer"). A field of a part that several record types
// share (a condition function's parameter, a container item) is named by the part ("ContainerItem.Item"): it is the same
// field wherever it sits. LinkFieldTests holds that every link Mutagen lists is found here.
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

public static class LinkFields
{
    static readonly Assembly Asm = typeof(IStarfieldModGetter).Assembly;

    // Mutagen's getter interfaces for records and their parts. The others in its assembly (IEnchantableGetter) show the
    // same data under a second name.
    static readonly Lazy<Type[]> Parts = new(() => Asm.GetTypes().Where(IsPart).ToArray());

    static bool IsPart(Type t)
    {
        if (!t.IsInterface || t.Assembly != Asm) return false;
        var n = t.Name.Split('`')[0];
        return n.StartsWith('I') && n.EndsWith("Getter") && Asm.GetType($"{t.Namespace}.{n[1..^6]}_Registration") != null;
    }

    /// <summary>The getter interfaces of a record or part that hold its fields, the most derived first.</summary>
    static readonly ConcurrentDictionary<Type, Type[]> partsOf = new();
    static Type[] PartsOf(Type t) => partsOf.GetOrAdd(t, static t =>
        (t.IsInterface ? t.GetInterfaces().Append(t) : t.GetInterfaces()).Where(IsPart).OrderByDescending(i => i.GetInterfaces().Length).ToArray());

    static string PartName(Type part) => part.Name.Split('`')[0][1..^6];

    // A record type's own signature; the kinds of object mod share OMOD.
    static string OwnerName(Type t)
    {
        var part = PartsOf(t)[0];
        return typeof(IMajorRecordGetter).IsAssignableFrom(part) && Checker.SigsOf(part) is { Count: > 0 } s ? s.First() : PartName(part);
    }

    /// <summary>The kinds of link a field of this declared type holds itself, and the parts it holds.</summary>
    static (List<Type> Kinds, List<Type> Parts) Inside(Type declared)
    {
        var kinds = new List<Type>();
        var parts = new List<Type>();
        Look(declared);
        return (kinds, parts);

        void Look(Type t)
        {
            if (t.IsArray) { Look(t.GetElementType()!); return; }
            if (t.IsGenericType && t.Name.StartsWith("IFormLink") && t.GetGenericArguments()[0] is var a && typeof(IMajorRecordGetter).IsAssignableFrom(a)) { kinds.Add(a); return; }
            if (typeof(IMajorRecordGetter).IsAssignableFrom(t) || typeof(IModGetter).IsAssignableFrom(t)) return;   // a child record has its own turn
            if (IsPart(t)) { parts.Add(t); return; }
            if (t.IsGenericType) foreach (var x in t.GetGenericArguments()) Look(x);
        }
    }

    // A part's declared type stands for every type derived from it (a condition's data, a component).
    static IEnumerable<Type> Derived(Type part)
    {
        var open = part.IsGenericType ? part.GetGenericTypeDefinition() : part;
        return Parts.Value.Where(p => p == open || p.GetInterfaces().Any(i => (i.IsGenericType ? i.GetGenericTypeDefinition() : i) == open));
    }

    static readonly ConcurrentDictionary<Type, HashSet<Type>> reach = new();
    /// <summary>Every kind of link a part can hold, at any depth.</summary>
    static HashSet<Type> Reach(Type part) => reach.GetOrAdd(part.IsGenericType ? part.GetGenericTypeDefinition() : part, static start =>
    {
        var kinds = new HashSet<Type>();
        var seen = new HashSet<Type>();
        var todo = new Stack<Type>([start]);
        while (todo.TryPop(out var p))
            foreach (var d in Derived(p))
            {
                if (!seen.Add(d)) continue;
                foreach (var f in PartsOf(d).SelectMany(i => i.GetProperties()))
                {
                    var (ks, ps) = Inside(f.PropertyType);
                    kinds.UnionWith(ks);
                    foreach (var x in ps) todo.Push(x);
                }
            }
        return kinds;
    });

    /// <summary>Whether a field of this declared type can hold a link of this kind (null = any), itself or in its parts.</summary>
    internal static bool CanHold(Type declared, Type? kind = null)
    {
        var (kinds, inner) = Inside(declared);
        return kind == null ? kinds.Count > 0 || inner.Any(i => Reach(i).Count > 0) : kinds.Contains(kind) || inner.Any(i => Reach(i).Contains(kind));
    }

    /// <summary>One field to open: its name and how to read it.</summary>
    sealed record Field(string Name, Func<object, object?> Read);

    static readonly ConcurrentDictionary<(Type, Type?), Field[]> plans = new();
    static Field[] Plan(Type t, Type? kind) => plans.GetOrAdd((t, kind), static k =>
    {
        var (t, kind) = k;
        var parts = PartsOf(t);
        if (parts.Length == 0) return [];
        var owner = OwnerName(t);
        return parts.SelectMany(p => p.GetProperties()).DistinctBy(p => p.Name).Where(p =>
        {
            if (p.GetIndexParameters().Length > 0 || p.GetMethod is null or { IsStatic: true }) return false;
            return CanHold(p.PropertyType, kind);
        }).Select(p => new Field($"{owner}.{p.Name}", p.GetValue)).ToArray();
    });

    /// <summary>Calls onLink with the field and the link for each link of the record (or part), but not of its child
    /// records. kind: only links of this kind.</summary>
    public static void Each(object holder, Type? kind, Action<string, IFormLinkGetter> onLink)
    {
        Part(holder);

        void Part(object part)
        {
            foreach (var f in Plan(part.GetType(), kind))
                if (f.Read(part) is { } v) Value(f.Name, v);
        }

        void Value(string field, object v)
        {
            switch (v)
            {
                case IFormLinkGetter l:
                    if (!l.IsNull && (kind == null || l.Type == kind)) onLink(field, l);
                    return;
                case string or byte[] or IMajorRecordGetter: return;
            }
            var t = v.GetType();
            // a condition's parameter: a link, or a number that names an alias or a package's data
            if (OrIndex(t) is { } or)
            {
                if ((bool)or.Uses.Invoke(v, null)!) Value(field, or.Link.GetValue(v)!);
            }
            else if (PartsOf(t).Length > 0) Part(v);
            else if (v is IEnumerable list) { foreach (var x in list) if (x != null) Value(field, x); }
            else if (t.GetProperty("Value")?.GetValue(v) is { } pair) Value(field, pair);   // an entry of a dictionary or a grid
        }
    }

    static readonly ConcurrentDictionary<Type, (PropertyInfo Link, MethodInfo Uses)?> orIndex = new();
    static (PropertyInfo Link, MethodInfo Uses)? OrIndex(Type t) => orIndex.GetOrAdd(t, static t =>
        t.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IFormLinkOrIndexGetter<>)) is { } i
            ? (i.GetProperty("Link")!, i.GetMethod("UsesLink")!) : null);

    /// <summary>The name that Each gives a field of a record or part of this type.</summary>
    internal static string NameOf(Type holder, string member) => $"{OwnerName(holder)}.{member}";

    /// <summary>The fields of the record that hold a link of this kind to this target, once for each such link.</summary>
    public static List<string> Of(IMajorRecordGetter rec, Type kind, FormKey target)
    {
        var fields = new List<string>();
        Each(rec, kind, (field, l) => { if (l.FormKey == target) fields.Add(field); });
        return fields;
    }

    /// <summary>A field of Each as a message names it: with the name used instead of Mutagen's, when that is wrong (0.38.1).</summary>
    public static string Shown(string field) => field.Split('.') is [var owner, var name] ? $"{owner}.{Misread.NameOf(owner, name)}" : field;

    /// <summary>Every field of Mutagen's Starfield records and their parts that holds links itself, with the kind (not of a
    /// type that only stands for others, such as every object mod).</summary>
    internal static HashSet<(string Field, Type Kind)> All() =>
        Parts.Value.Where(p => !typeof(IModGetter).IsAssignableFrom(p) && Asm.GetType(p.FullName!.Replace(p.Name, p.Name[1..].Replace("Getter", ""))) is { IsAbstract: false }).SelectMany(p =>
            PartsOf(p).SelectMany(i => i.GetProperties()).SelectMany(f => Inside(f.PropertyType).Kinds.Select(k => ($"{OwnerName(p)}.{f.Name}", k)))).ToHashSet();
}
