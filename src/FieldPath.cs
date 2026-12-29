// The path of a field, as spec-check and edit take it (0.42.0; before that it was a part of SpecCheck.cs):
//   Model.File                       a part of a field
//   Conditions[2]                    row 2 of a list, counted from 0 as find --full prints them
//   ConstructableComponents[last]    the last row
//   Scripts[Name=MyScript]           the row whose part has this value
// Read knows how a path is written, and Of also checks it against the record's class.
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One part of a path: a member's name, and which entries of its list are meant: Index, the Last one, or the entries whose
/// Member has the value Value. All of them when none is set.</summary>
sealed record PathPart(string Name, int? Index, string[]? Member, string? Value)
{
    /// <summary>[last]: the last entry of the list as it is at that moment.</summary>
    public bool Last { get; init; }
    /// <summary>Set by Of: the member is a list.</summary>
    public bool List { get; init; }
    /// <summary>Set by Of: the member is one value, in at least one kind of what holds it.</summary>
    public bool Single { get; init; }
    public bool Picks => Index != null || Last || Member != null;
    /// <summary>The name as the spec has it and the report shows it; Name is Mutagen's once Of has read the path (Misread.NameOf).</summary>
    public string Shown { get; init; } = Name;
    public string Text => Shown + (Last ? "[last]" : Index != null ? $"[{Index}]" : Member != null ? $"[{MemberShown}={Value}]" : "");
    /// <summary>Member as the report shows it; Member has Mutagen's names once Of has read the path.</summary>
    public string? MemberShown { get; init; } = Member == null ? null : string.Join(".", Member);
}

static class FieldPath
{
    // a picked value ends at the bracket that ends the part
    static readonly Regex PartText = new(@"\G(?:^|\.)(?<name>[A-Za-z0-9_]+)(?:\[(?:(?<index>[0-9]{1,6})|(?<last>last)|(?<member>[A-Za-z0-9_.]+)=(?<value>.*?))\])?(?=\.|\z)", RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>Reads how a path is written. Null with the reason when it isn't one.</summary>
    public static List<PathPart>? Read(string path, out string? why)
    {
        var parts = new List<PathPart>();
        var end = 0;
        foreach (Match x in PartText.Matches(path))
        {
            parts.Add(new(x.Groups["name"].Value, x.Groups["index"].Success ? int.Parse(x.Groups["index"].Value, CultureInfo.InvariantCulture) : null,
                x.Groups["member"].Success ? x.Groups["member"].Value.Split('.') : null, x.Groups["value"].Success ? x.Groups["value"].Value : null) { Last = x.Groups["last"].Success });
            end = x.Index + x.Length;
        }
        why = parts.Count == 0 || end != path.Length ? $"\"{path}\" isn't a field name: write Field, Field.Part, Field[0].Part, Field[last].Part or Field[Part=value].Part" : null;
        return why == null ? parts : null;
    }

    /// <summary>Where the = is that ends the path in "path=value": the first one outside brackets, or -1.</summary>
    public static int EndOf(string text)
    {
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '[') depth++;
            else if (text[i] == ']') depth--;
            else if (text[i] == '=' && depth <= 0) return i;
        return -1;
    }

    /// <summary>Reads a path and checks it against the record's class. Null with the reason when a part of it doesn't
    /// exist. FindWhere.Check can't do this alone: it doesn't know the parts that only some kinds of an entry have, such as
    /// the value of a script property.</summary>
    /// <param name="rec">the class of the record</param>
    /// <param name="by">what names the field, for the refusal: "a spec", "--set"</param>
    public static List<PathPart>? Of(string path, Type rec, string sig, string by, out string? why)
    {
        if (Read(path, out why) is not { } parts) return null;
        var props = FieldCompare.Fields(rec).Where(p => !DeepCompare.IsPadding(rec, p.Name)).ToList();
        if (!props.Any(p => Misread.Is(p, parts[0].Name)))
        {
            var top = new FindWhere.Filter { Text = path, Path = [parts[0].Name], Op = FindWhere.Op.Exists, OpText = "" };
            why = FindWhere.Check(sig, [top], by) ?? $"{by} can't reach {parts[0].Shown} in this kind of {sig} record";
            return null;
        }
        for (int i = 0; i < parts.Count; i++)
        {
            var here = string.Join(".", parts.Take(i).Select(p => p.Text));
            if (Step(ref props, parts[i].Name, here, out var list, out var single, ref why) is not { } name) return null;
            parts[i] = parts[i] with { Name = name.Name, Shown = Misread.NameOf(name), List = list, Single = single };
            if (!parts[i].Picks) continue;
            if (!list) { why = $"{(here.Length > 0 ? here + "." : "")}{parts[i].Shown} isn't a list, so \"{parts[i].Text}\" can't pick an entry"; return null; }
            if (parts[i].Member is not { } member) continue;
            var inside = props;
            var shown = new List<string>();
            for (int k = 0; k < member.Length; k++)
            {
                if (Step(ref inside, member[k], string.Join(".", parts.Take(i + 1).Select(p => p.Shown).Concat(shown)), out _, out _, ref why) is not { } known) return null;
                member[k] = known.Name;
                shown.Add(Misread.NameOf(known));
            }
            parts[i] = parts[i] with { MemberShown = string.Join(".", shown) };
        }
        return parts;
    }

    /// <summary>One part down: props becomes the parts of that member, or of its entries when it is a list. Returns the
    /// member, or null with the reason.</summary>
    static PropertyInfo? Step(ref List<PropertyInfo> props, string name, string of, out bool list, out bool single, ref string? why)
    {
        // several kinds of an entry can have a part of one name (a script property's Data is a number, a text, a list)
        var hits = props.Where(p => Misread.Is(p, name)).ToList();
        list = hits.Any(p => IsListType(p.PropertyType));
        single = hits.Any(p => !IsListType(p.PropertyType) && PartsOf(p.PropertyType).Count == 0);
        if (hits.Count == 0)
        {
            why = props.Count == 0 ? $"{of} is a single value and has no parts" : Misread.NoSuchField(props, name)
                ?? $"{of} has no part \"{name}\". Its parts: {string.Join(", ", props.Select(Misread.NameOf).Distinct().Order(StringComparer.OrdinalIgnoreCase))}";
            return null;
        }
        props = hits.Select(p => p.PropertyType).Select(t => IsListType(t) ? EntryType(t) : t).Distinct().SelectMany(PartsOf).ToList();
        return hits[0];
    }

    /// <summary>The types that the last part of a path can have in this class, one for each kind of what holds it.</summary>
    /// <param name="path">as Of read it</param>
    internal static List<Type> TypesAt(Type rec, IReadOnlyList<PathPart> path)
    {
        var props = FieldCompare.Fields(rec).ToList();
        for (int i = 0; ; i++)
        {
            var types = props.Where(p => p.Name == path[i].Name).Select(p => path[i].Picks && IsListType(p.PropertyType) ? EntryType(p.PropertyType) : Bare(p.PropertyType)).Distinct().ToList();
            if (i == path.Count - 1) return types;
            props = types.SelectMany(t => PartsOf(IsListType(t) ? EntryType(t) : t)).ToList();
        }
    }

    internal static Type EntryType(Type declared)
    {
        var t = Bare(declared);
        return (t.IsArray ? t.GetElementType() : t.IsGenericType ? t.GetGenericArguments().LastOrDefault() : null) ?? typeof(object);
    }

    static readonly Dictionary<Type, List<PropertyInfo>> PartCache = [];

    /// <summary>The parts of a declared type and of every class built on it; none for a single value.</summary>
    internal static List<PropertyInfo> PartsOf(Type t)
    {
        t = Bare(t);
        lock (PartCache)
        {
            if (PartCache.TryGetValue(t, out var known)) return known;
            var single = t.IsEnum || t.Namespace?.StartsWith("Mutagen") != true || typeof(ITranslatedStringGetter).IsAssignableFrom(t)
                || typeof(IFormLinkGetter).IsAssignableFrom(t) || typeof(IAssetLinkGetter).IsAssignableFrom(t) || typeof(IConditionGetter).IsAssignableFrom(t);
            return PartCache[t] = single ? [] : KindsOf(t).Prepend(t)
                .SelectMany(x => FieldCompare.NestedProperties(x).Where(p => !DeepCompare.IsPadding(x, p.Name))).DistinctBy(p => (p.Name, p.PropertyType)).ToList();
        }
    }

    /// <summary>The classes built on a declared type. Those of an object mod's or a template's property are generic, like the type.</summary>
    internal static IEnumerable<Type> KindsOf(Type t)
    {
        foreach (var x in t.Assembly.GetTypes().Where(x => x.IsClass && !x.IsAbstract && !x.Name.Contains("BinaryOverlay")))
        {
            var kind = x;
            if (x.IsGenericTypeDefinition)
            {
                if (!t.IsGenericType || x.GetGenericArguments().Length != t.GetGenericArguments().Length) continue;
                try { kind = x.MakeGenericType(t.GetGenericArguments()); }
                catch (ArgumentException) { continue; }   // a class for other arguments
            }
            if (t.IsAssignableFrom(kind)) yield return kind;
        }
    }

    internal static Type Bare(Type t) => Nullable.GetUnderlyingType(t) ?? t;

    internal static bool IsListType(Type declared) => Bare(declared) is var t && t != typeof(string) && typeof(IEnumerable).IsAssignableFrom(t) && !typeof(ITranslatedStringGetter).IsAssignableFrom(t)
        && !typeof(IAssetLinkGetter).IsAssignableFrom(t) && !typeof(IFormLinkGetter).IsAssignableFrom(t) && !typeof(IEnumerable<byte>).IsAssignableFrom(t);
}
