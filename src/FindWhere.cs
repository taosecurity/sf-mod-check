// sf-mod-check find --where and --editorid-match (0.27.0): list every record of a type whose winning copy matches simple
// field filters, and every record whose EditorID matches a regular expression. Design: NOTES.md "0.27.0", part B.
//   --where "<field> <op> [<value>]"   op: =, !=, ~ (contains), has (a flag, or any list entry), exists (not empty)
//   --editorid-match <regex>           .NET regex, letter case ignored, 2-second match timeout
// Several --where filters are ANDed. Field names are checked against Mutagen's class for the record type before any
// plugin is read, so a typo is refused at once with that type's field list. A dotted path (Factions.Faction) walks one
// level down per part; a list on the way matches when any entry matches. Only the winning copy is tested (a partial
// form's absent field falls back to the earlier copy, as find's fields block does).
// 0.31.0: --fields <a,b,...> prints chosen fields (the same names and paths) for every listed record, and with --type
// alone lists every record of the type; --tsv prints the list as a tab-separated table. A bulk export in one load,
// instead of one find --full per record.
// 0.42.0: a path can go on into packed data (PackedData). Those names are in the records and not in Mutagen's class, so they are checked once the records have been read.
// Exit 0 = at least one match, 1 = no record matched, 2 = could not run.
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Records.Mapping;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

internal static class FindWhere
{
    internal enum Op { Eq, Ne, Contains, Has, Exists }

    /// <summary>One --where filter. Path is the field and its dotted parts; Flag is the flag a "has" on a flags field
    /// tests (set by Check); ConsoleKey is a console FormID value turned into a FormKey once the load order is known.</summary>
    internal sealed class Filter
    {
        public required string Text;
        public required string[] Path;
        public required Op Op;
        public required string OpText;
        public string? Value;
        public Enum? Flag;
        /// <summary>Set by Check: Flag was given as a number (0.40.0), so its bits count, whatever a quest's other kind of alias calls them.</summary>
        public bool FlagIsNumber;
        public FormKey? ConsoleKey;
        /// <summary>Set by Check: the path is a list or goes through one, so it may reach several values (--fields'
        /// JSON gives it as an array).</summary>
        public bool Many;
        /// <summary>Set by Check: the field's declared type, and whether the path goes through a list to get to it (edit --set).</summary>
        public Type? Declared;
        public bool ThroughList;
        /// <summary>Set by Check: the names of the path as every command shows them (Misread.NameOf); Path has Mutagen's then.</summary>
        public string[]? Names;
        /// <summary>For a path that goes on into packed data: how many of its parts are known. Check counts those before the packed data, Note each one that a record has.
        /// 0 for any other path.</summary>
        public int Met;
        /// <summary>Set by Check for such a path: how many of its parts stand before the packed data.</summary>
        public int Inside;
        /// <summary>What stands in the place of the last known part in the records read so far, when it is no group: "text", "a link".</summary>
        public string? Single;
        /// <summary>The names that the records read so far have in the place of the next part.</summary>
        public SortedSet<string> InPlace = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Notes a group of packed data in the place of part `at`: whether it can have that part, and what the part is called there.</summary>
        internal void Note(int at, PackedGroup group)
        {
            if (at != Met) return;
            if (group.Names.FirstOrDefault(n => n.Equals(Path[at], StringComparison.OrdinalIgnoreCase)) is { } name)
            {
                Names![at] = name;
                Met++;
                InPlace.Clear();
                Single = null;
            }
            else InPlace.UnionWith(group.Names);
        }

        /// <summary>Notes a value that has no parts, where the path goes on with part `at`.</summary>
        internal void NoteSingle(int at, Type type)
        {
            if (at == Met && at < Path.Length) Single = Kind(type);
        }

        public string Field => string.Join(".", Names ?? Path);
    }

    internal const string FieldsGrammar = "--fields needs field names separated by commas, for example --fields \"Name,Keywords,Value\"";

    /// <summary>0.31.0: parses the --fields values (each a comma-separated list of field names or dotted paths) into
    /// filters that only name a path; a repeated name (letter case ignored) is kept once. Null with the refusal.</summary>
    internal static List<Filter>? ParseFields(IEnumerable<string> values, out string? why)
    {
        why = null;
        var list = new List<Filter>();
        foreach (var v in values)
            foreach (var raw in v.Split(','))
            {
                var name = raw.Trim();
                if (name.Length == 0 || !FieldWord.IsMatch(name)) { why = $"{FieldsGrammar}; got \"{SafeText.OneLine(v)}\""; return null; }
                if (list.Any(f => f.Text.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(new Filter { Text = name, Path = name.Split('.'), Op = Op.Exists, OpText = "exists" });
            }
        if (list.Count == 0) why = FieldsGrammar;
        return list.Count == 0 ? null : list;
    }

    internal const string Grammar = "--where needs \"<field> <op> <value>\", where <op> is =, !=, ~, has or exists, for example --where \"Flags has Unique\"";

    internal static readonly Regex FieldWord = new(@"^[A-Za-z0-9_]+(\.[A-Za-z0-9_]+)*\z", RegexOptions.CultureInvariant);

    /// <summary>Parses one --where value: the field (letters, digits, _ and dots), the operator, then the rest as the
    /// value (trimmed, one pair of surrounding double quotes removed). exists takes no value; the others need one.</summary>
    internal static Filter? Parse(string s, out string? why)
    {
        why = null;
        var t = s.Trim();
        var sp = t.IndexOfAny([' ', '\t']);
        var field = sp < 0 ? t : t[..sp];
        var rest = sp < 0 ? "" : t[sp..].TrimStart();
        var sp2 = rest.IndexOfAny([' ', '\t']);
        var opText = sp2 < 0 ? rest : rest[..sp2];
        var value = sp2 < 0 ? "" : rest[sp2..].Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
        Op? op = opText.ToLowerInvariant() switch
        {
            "=" => Op.Eq, "!=" => Op.Ne, "~" => Op.Contains, "has" => Op.Has, "exists" => Op.Exists, _ => null,
        };
        if (field.Length == 0 || !FieldWord.IsMatch(field) || op == null)
        {
            why = Grammar;
            return null;
        }
        if (op == Op.Exists && value.Length > 0) { why = $"{Grammar} (exists takes no value)"; return null; }
        if (op != Op.Exists && value.Length == 0) { why = $"{Grammar} ({opText} needs a value)"; return null; }
        return new Filter { Text = t, Path = field.Split('.'), Op = op.Value, OpText = opText.ToLowerInvariant(), Value = op == Op.Exists ? null : value };
    }

    /// <summary>Each record type's Mutagen class (with setters, the names the binary overlay shares) and getter
    /// interface, by signature: the getter interface that carries the signature itself, and the class of the same name.</summary>
    internal static readonly Lazy<Dictionary<string, (Type Class, Type Getter)>> Types = new(() =>
    {
        var map = new Dictionary<string, (Type, Type)>(StringComparer.Ordinal);
        var asm = typeof(IStarfieldModGetter).Assembly;
        foreach (var c in asm.GetTypes())
        {
            if (!c.IsClass || c.IsAbstract || c.Namespace != "Mutagen.Bethesda.Starfield" || !typeof(IStarfieldMajorRecord).IsAssignableFrom(c)) continue;
            var g = asm.GetType($"Mutagen.Bethesda.Starfield.I{c.Name}Getter");
            if (g == null || !g.IsInterface) continue;
            foreach (var a in g.GetCustomAttributes<AssociatedRecordTypesAttribute>(false))
                foreach (var rt in a.Types) map.TryAdd(rt.Type, (c, g));
        }
        return map;
    });

    /// <summary>Every record class of a signature (OMOD: armor, weapon, NPC, container, flora and unknown object mods;
    /// GMST: one class per value kind), with their binary-overlay classes, so --where accepts a field any of them has, as
    /// find prints it (0.30.0, Round 4 C1n). A record of a class without that field simply doesn't match.</summary>
    internal static readonly Lazy<Dictionary<string, List<Type>>> Classes = new(() =>
    {
        // every getter interface that carries a signature (an abstract base's too), then every concrete record class
        // built on one of them: the classes with setters, then the binary-overlay classes find reads plugins with,
        // which have a few fields of their own (an OMOD's DataName, MaxRank and LevelTierScaledOffset)
        var map = new Dictionary<string, List<Type>>(StringComparer.Ordinal);
        var asm = typeof(IStarfieldModGetter).Assembly;
        var all = asm.GetTypes();
        var concrete = all.Where(c => c.IsClass && !c.IsAbstract && c.Namespace == "Mutagen.Bethesda.Starfield"
                                      && typeof(IStarfieldMajorRecordGetter).IsAssignableFrom(c))
                          .OrderBy(c => c.Name.Contains("BinaryOverlay")).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
        foreach (var g in all.Where(t => t.IsInterface && t.Namespace == "Mutagen.Bethesda.Starfield"))
        {
            // only an interface of one signature: a shared one (placed references, say) would let one kind's fields
            // pass for another's
            var sigs = g.GetCustomAttributes<AssociatedRecordTypesAttribute>(false).SelectMany(a => a.Types).Select(rt => rt.Type).Distinct().ToList();
            if (sigs.Count != 1) continue;
            if (!map.TryGetValue(sigs[0], out var list)) map[sigs[0]] = list = new();
            foreach (var c in concrete.Where(g.IsAssignableFrom))
                if (!list.Contains(c)) list.Add(c);
        }
        return map;
    });

    /// <summary>A signature's top-level fields as --where names them: those of the class Types names first, then any
    /// other field of a class that shares the signature.</summary>
    static List<PropertyInfo> SigFields(string sig, Type first)
    {
        var list = TopFields(first);
        foreach (var c in Classes.Value.GetValueOrDefault(sig) ?? [])
            if (c != first)
                foreach (var p in TopFields(c))
                    if (!list.Any(q => Misread.Is(q, Misread.NameOf(p)))) list.Add(p);
        return list;
    }

    /// <summary>The members a path part may name on a declared type: its nested properties without padding, and for an
    /// abstract type those of every class in the same assembly built on it (a level list's entries, an NPC's Level).</summary>
    static List<PropertyInfo> Members(Type t)
    {
        var list = FieldCompare.NestedProperties(t).Where(p => !DeepCompare.IsPadding(t, p.Name)).ToList();
        if (t.IsAbstract || t.IsInterface)
            foreach (var sub in t.Assembly.GetTypes().Where(x => x.IsClass && !x.IsAbstract && t.IsAssignableFrom(x) && !x.Name.Contains("BinaryOverlay")))
                foreach (var p in FieldCompare.NestedProperties(sub))
                    if (!DeepCompare.IsPadding(sub, p.Name) && !list.Any(q => Misread.Is(q, Misread.NameOf(p)))) list.Add(p);
        return list;
    }

    static Type Unwrap(Type t) => Nullable.GetUnderlyingType(t) ?? t;

    /// <summary>A declared type that is a list (not text, a link, an asset path or bytes), and its entry type.</summary>
    internal static bool ListType(Type t, out Type entry)
    {
        entry = t;
        if (t == typeof(string) || typeof(ITranslatedStringGetter).IsAssignableFrom(t) || typeof(IFormLinkGetter).IsAssignableFrom(t)
            || typeof(IAssetLinkGetter).IsAssignableFrom(t) || !typeof(IEnumerable).IsAssignableFrom(t)) return false;
        var e = t.IsArray ? t.GetElementType() : t.IsGenericType ? t.GetGenericArguments().LastOrDefault() : null;
        if (e == null) return false;
        if (e == typeof(byte)) return false;   // bytes print as one value
        entry = e;
        return true;
    }

    /// <summary>A declared type with no parts below it, as FindTree prints a leaf.</summary>
    static bool LeafType(Type t) =>
        t == typeof(string) || t.IsPrimitive || t.IsEnum || t == typeof(decimal) || t == typeof(Guid)
        || typeof(ITranslatedStringGetter).IsAssignableFrom(t) || typeof(IFormLinkGetter).IsAssignableFrom(t)
        || typeof(IAssetLinkGetter).IsAssignableFrom(t) || typeof(IConditionGetter).IsAssignableFrom(t)
        || t.Namespace?.StartsWith("Mutagen") != true;

    /// <summary>Whether a type is a set of flags. Mutagen marks two lists of values as one, where Power and Disease together would be LesserPower (0.40.0).</summary>
    internal static bool IsFlags(Type t) => t.IsEnum && t.IsDefined(typeof(FlagsAttribute), false) && t != typeof(Spell.SpellType) && t != typeof(LegendaryItem.StarSlot);

    /// <summary>The first of the flags after = or != that is no name of the type and no 0x number, as find prints the bits without a name; null when
    /// there is none. One plain number is right too.</summary>
    static string? BadFlag(Type flags, string value) => Regex.IsMatch(value, @"^-?[0-9]+\z") ? null
        : value.Split(',', StringSplitOptions.TrimEntries).FirstOrDefault(x => !Enum.GetNames(flags).Contains(x, StringComparer.OrdinalIgnoreCase) && !Regex.IsMatch(x, @"^0[xX][0-9A-Fa-f]+\z"));

    /// <summary>What a declared type is, with its article: "a link", "text", "a number".</summary>
    internal static string Kind(Type t)
    {
        t = Unwrap(t);
        if (ListType(t, out _)) return "a list";
        if (typeof(IFormLinkGetter).IsAssignableFrom(t)) return "a link";
        if (t == typeof(string) || typeof(ITranslatedStringGetter).IsAssignableFrom(t) || typeof(IAssetLinkGetter).IsAssignableFrom(t)) return "text";
        if (t == typeof(bool)) return "a true/false value";
        if (IsFlags(t)) return "a set of flags";
        if (t.IsEnum) return "a named value";
        if (t.IsPrimitive || t == typeof(decimal)) return "a number";
        return LeafType(t) ? "a single value" : "a group of fields";
    }

    /// <summary>A record type's top-level fields as --where names them: find's fields without padding.</summary>
    static List<PropertyInfo> TopFields(Type t) => FieldCompare.Fields(t).Where(p => !DeepCompare.IsPadding(t, p.Name)).ToList();

    /// <summary>Checks every filter against the record type's class before any plugin is read: each path part names a
    /// member, "has" goes on flags or a list, and a flag name is one of its enum's names. Returns the refusal, or null.</summary>
    internal static string? Check(string sig, List<Filter> filters, string opt = "--where")
    {
        if (!Types.Value.TryGetValue(sig, out var tt)) return $"{opt} can't read the fields of {sig} records (Mutagen has no record class for it); --editorid-match still works on them";
        foreach (var f in filters)
        {
            if (opt == "--where" && f.Path is [var only] && only.Equals(nameof(FormKey), StringComparison.OrdinalIgnoreCase))   // 0.40.0: names one record
            {
                if (f.Op is not (Op.Eq or Op.Ne) || !FormKey.TryFactory(f.Value, out _)) return $"FormKey needs = or != and a FormKey, for example {opt} \"FormKey = 000800:MyMod.esm\"";
                (f.Path, f.Names, f.Declared) = ([nameof(FormKey)], [nameof(FormKey)], typeof(FormKey));
                continue;
            }
            var props = SigFields(sig, tt.Class);
            PropertyInfo last = null!;
            Type declared = typeof(object);
            var names = (string[])(f.Names ?? f.Path).Clone();
            bool viaList = false;
            for (int i = 0; i < f.Path.Length; i++)
            {
                var part = names[i];
                var p = props.FirstOrDefault(x => Misread.Is(x, part));
                if (p == null)
                {
                    if (Misread.NoSuchField(props, part) is { } renamed) return renamed;
                    var known = string.Join(", ", props.Select(Misread.NameOf).Distinct().Order(StringComparer.OrdinalIgnoreCase));
                    return i == 0
                        ? $"{sig} has no field \"{SafeText.OneLine(part)}\". Its fields: {known}"
                        : $"{string.Join(".", names[..i])} has no part \"{SafeText.OneLine(part)}\". Its parts: {known}";
                }
                (last, f.Path[i], names[i]) = (p, p.Name, Misread.NameOf(p));
                declared = Unwrap(p.PropertyType);
                if (i == f.Path.Length - 1) break;
                if (opt is "--where" or "--fields" && PackedData.IsField(p.Name, declared))
                {
                    f.Met = f.Inside = i + 1;
                    break;
                }
                var below = declared;
                if (ListType(declared, out var entry))
                {
                    viaList = true;
                    if (opt is BulkEdit.Set or BulkEdit.AddTo or BulkEdit.RemoveFrom) break;   // what is inside a list is SetField's to check (FieldPath.Of), which knows the parts that only some entries' classes have
                    below = Unwrap(entry);
                }
                if (LeafType(below))
                    return $"{string.Join(".", names[..(i + 1)])} is {Kind(below)} and has no parts: leave out \".{string.Join(".", names[(i + 1)..])}\"";
                props = Members(below);
            }
            f.Names = names;
            f.Many = viaList || ListType(declared, out _);
            declared = Misread.Names(last);
            (f.Declared, f.ThroughList) = (declared, viaList);
            if (f.Met > 0) continue;
            if (Misread.NoSuchName(last, f.Value) is { } gone) return gone;
            string NoFlag(string name) => $"{f.Field} has no flag \"{SafeText.OneLine(name)}\". Its flags: {string.Join(", ", Enum.GetNames(declared))}";
            if (f.Op is Op.Eq or Op.Ne && IsFlags(declared) && BadFlag(declared, f.Value!) is { } item)
                return item.Length > 0 ? NoFlag(item) : $"{f.Field} {f.OpText} \"{SafeText.OneLine(f.Value!)}\" has a comma with no flag before or behind it";
            // the two lists of values that Mutagen marks as flags (IsFlags)
            if (f.Op is Op.Eq or Op.Ne && declared.IsDefined(typeof(FlagsAttribute), false) && !IsFlags(declared) && EnumOf(f.Value!, declared) == null)
                return $"{f.Field} has no value \"{SafeText.OneLine(f.Value!)}\". Its values: {string.Join(", ", Enum.GetNames(declared))}";
            if (f.Op != Op.Has) continue;
            if (ListType(declared, out _)) continue;
            if (IsFlags(declared))
            {
                var name = Enum.GetNames(declared).FirstOrDefault(n => n.Equals(f.Value, StringComparison.OrdinalIgnoreCase));
                // 0.40.0: also the number of a bit without a name, as find prints it
                f.Flag = name != null ? (Enum)Enum.Parse(declared, name) : Regex.IsMatch(f.Value!, @"^(0[xX][0-9A-Fa-f]+|[0-9]+)\z") ? EnumOf(f.Value!, declared) : null;
                f.FlagIsNumber = name == null;
                if (f.Flag == null) return NoFlag(f.Value ?? "");
                continue;
            }
            return $"has works on flags and lists; {f.Field} is {Kind(declared)}{(viaList ? " (in a list, where any entry may match)" : "")}, use = or ~";
        }
        return null;
    }

    /// <summary>What to search for: the filters, the EditorID regex, the type (null with --editorid-match alone).</summary>
    internal sealed record Query(string? Type, List<Filter> Filters, Regex? EditorId, string? EditorIdText, int Max, bool Json, bool Quiet, bool PluginMode)
    {
        /// <summary>With --plugin, the plugin's file name (an archive: each of its loaded plugins): only the records they
        /// hold (new or overridden) are listed (code review 0.27.0 round 4: an archive's every plugin, not its last).</summary>
        public IReadOnlyList<string>? PluginNames { get; init; }
        /// <summary>0.31.0, --fields: the fields printed for every listed record (checked by Check, so Many is set).</summary>
        public List<Filter> Fields { get; init; } = [];
        /// <summary>0.31.0, --tsv: a tab-separated table on standard output; the heading, notes and RESULT line go to
        /// standard error.</summary>
        public bool Tsv { get; init; }
        /// <summary>0.43.0, --export: that table goes to this new file instead, and the rest to standard output.</summary>
        public string? Export { get; init; }
        /// <summary>0.37.1: what may be cut short in the values printed (--max 0: nothing), counted for the whole list.</summary>
        public CutShort Cut { get; init; } = new();
    }

    internal sealed class Hit
    {
        public required FormKey Key;
        public required List<(PluginInfo Plugin, IMajorRecordGetter Rec)> Copies;
        public (PluginInfo Plugin, IMajorRecordGetter Rec) Winner => Copies[^1];
        public List<(string Field, string Text)> Shown = new();
        /// <summary>--fields and, for --tsv, the --where fields: every value reached, as text, uncut; null when the
        /// record's class has no such field.</summary>
        public List<(Filter F, List<string>? Texts)> Exported = new();
    }

    /// <summary>What a search found, in the order it is listed. LinkEid gives a link's EditorID, Link the link as find prints it.</summary>
    internal sealed record Found(List<Hit> Hits, int Tested, Func<IFormLinkGetter, string?> LinkEid, Func<IFormLinkGetter, string> Link, List<string> Unread);

    /// <summary>The scan and the output. cantWhy is set when the run stops with exit 2.</summary>
    internal static int Run(LoadOrderSetup lo, Query q, string version, Stopwatch sw, out bool resultPrinted, out string cantWhy)
    {
        resultPrinted = false;
        if (Search(lo, q, Console.Error, out cantWhy) is not { } found) return 2;
        try
        {
            resultPrinted = true;
            return Print(lo, q, version, sw, found);
        }
        catch (TableNotWritten e)
        {
            Console.Error.WriteLine($"can't write {SafeText.OneLine(q.Export)}: {SafeText.OneLine(e.Message)}");
            (resultPrinted, cantWhy) = (false, "the --export file can't be written");
            return 2;
        }
    }

    /// <summary>The refusal of a name in packed data that none of the records read has; null when each path was met, or no record had packed data there.</summary>
    static string? NotInPacked(string? sig, IEnumerable<Filter> filters)
    {
        if (filters.FirstOrDefault(f => f.InPlace.Count > 0 || f.Single != null) is not { } f) return null;
        var known = string.Join(".", f.Names![..f.Met]);
        return f.InPlace.Count > 0 ? $"no {sig} record here has a part \"{SafeText.OneLine(f.Path[f.Met])}\" in {known}. The parts there: {string.Join(", ", f.InPlace.Select(SafeText.OneLine))}"
            : $"{known} is {f.Single} and has no parts: leave out \".{SafeText.OneLine(string.Join(".", f.Path[f.Met..]))}\"";
    }

    /// <summary>The records that match (also edit's, which changes them). Null, with cantWhy, when the search stopped.</summary>
    internal static Found? Search(LoadOrderSetup lo, Query q, TextWriter stderr, out string cantWhy)
    {
        cantWhy = "";
        foreach (var f in q.Filters) Log.Write($"where: {f.Field} {f.OpText}{(f.Value != null ? $" \"{SafeText.OneLine(f.Value)}\"" : "")}");
        if (q.EditorIdText != null) Log.Write($"editorid-match: {SafeText.OneLine(q.EditorIdText)}");
        // a console FormID value names a plugin by its place in this load order (not with --plugin, which loads only a few)
        foreach (var f in q.Filters)
            if (f.Value != null && FindCommand.ConsoleId.IsMatch(f.Value))
            {
                if (q.PluginMode) { Log.Write($"where: {f.Value} is compared as text, not as a console FormID (--plugin loads only the plugin and its masters)"); continue; }
                var fid = uint.Parse(f.Value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? f.Value[2..] : f.Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                f.ConsoleKey = FindCommand.FromConsoleId(fid, lo.Plugins, out _);
                if (f.ConsoleKey != null) Log.Write($"where: console FormID {f.Value} is {f.ConsoleKey}");
            }

        var idCache = lo.Plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
        ILinkCache? fullCache = null;
        var unread = new List<string>();
        var eids = new Dictionary<(FormKey, bool), string?>();
        Dictionary<FormKey, string>? anyEids = null;
        var packed = new PackedNames(lo.Plugins);
        static bool AnyType(IFormLinkGetter l) => typeof(IStarfieldMajorRecordGetter).IsAssignableTo(l.Type);
        string? LinkEid(IFormLinkGetter l)
        {
            if (l is PackedLink) return packed.Name(l.FormKey);
            bool any = AnyType(l);
            if (eids.TryGetValue((l.FormKey, any), out var e)) return e;
            e = null;
            if (!any)
                try
                {
                    // the link type's records plus every base object type, as cell names a base: Mutagen maps a placed
                    // reference's Base link (IPlaceableObjectGetter) to texture sets only (code review 0.27.0 round 3)
                    if (idCache.TryResolveIdentifier(l.FormKey, CellCommand.BaseTypes(l.Type), out var id, out var found))
                    {
                        if (!string.IsNullOrEmpty(id)) e = id;
                        else
                        {
                            // the winning copy has no EditorID: a partial form keeps the earlier copy's, as below
                            fullCache ??= lo.Plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>();
                            foreach (var c in fullCache.ResolveAllSimpleContexts(l.FormKey, found ?? l.Type))
                            {
                                if (!string.IsNullOrEmpty(c.Record.EditorID)) { e = c.Record.EditorID; break; }
                                if (!FieldCompare.IsPartial(c.Record)) break;
                            }
                        }
                    }
                }
                catch (Exception x) when (Fatal.Recoverable(x)) { }
            else
            {
                // a link to any record type (a form list's entries): the link cache would index every type, so one
                // pass over the load order reads each record's winning EditorID instead, once, on the first such link
                anyEids ??= AllEditorIds(lo.Plugins, unread);
                anyEids.TryGetValue(l.FormKey, out e);
            }
            return eids[(l.FormKey, any)] = e;
        }
        // as find prints a link; a link to any record type gets its EditorID only once a filter has read them all
        string Link(IFormLinkGetter l) =>
            (l is not PackedLink && AnyType(l) && anyEids == null ? null : LinkEid(l)) is { } e ? $"{SafeText.OneLine(e)} [{l.FormKey}]" : $"[{l.FormKey}]";

        var hits = new List<Hit>();
        int tested = 0;
        try
        {
            if (q.Type != null)
            {
                var getter = Types.Value.TryGetValue(q.Type, out var tt) ? tt.Getter : null;
                var copies = new Dictionary<FormKey, List<(PluginInfo, IMajorRecordGetter)>>();
                foreach (var p in lo.Plugins)
                {
                    Analyzer.Where = $"reading the {q.Type} records in {p.FileName}";
                    int n = 0;
                    try
                    {
                        var recs = getter != null ? p.Mod.EnumerateMajorRecords(getter) : p.Mod.EnumerateMajorRecords().Where(r => Checker.SigsOf(r.GetType())?.Contains(q.Type) == true);
                        foreach (var r in recs)
                        {
                            n++;
                            if (!copies.TryGetValue(r.FormKey, out var l)) copies[r.FormKey] = l = new();
                            l.Add((p, r));
                        }
                    }
                    catch (Exception e) when (Fatal.Recoverable(e)) { unread.Add($"{p.FileName} couldn't be read in full ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}); its later records weren't searched"); }
                    if (n > 0) Log.Write($"{p.FileName}: {n} {q.Type} record(s)");
                }
                int deleted = 0;
                foreach (var (key, list) in copies)
                {
                    var hit = new Hit { Key = key, Copies = list };
                    if (hit.Winner.Rec.IsDeleted) { deleted++; continue; }   // not in the game: never a match
                    tested++;
                    Analyzer.Where = $"testing {key} from {hit.Winner.Plugin.FileName}";
                    if (q.EditorId != null && !EidMatches(q.EditorId, WinningEditorId(list))) continue;
                    if (q.Filters.All(f => Matches(f, Values(f, list), LinkEid))) hits.Add(hit);
                }
                // a name in packed data that no record tested so far has: the others tell whether there is one
                foreach (var f in q.Filters.Concat(q.Fields).Where(f => f.Met > 0))
                    foreach (var list in copies.Values)
                        if (f.Met < f.Path.Length) Values(f, list);
                        else break;
                if (deleted > 0) Log.Write($"where: {deleted} record(s) whose winning copy is deleted were left out");
            }
            else
            {
                // --editorid-match alone: every record of every type; only the winning copy is kept, and only while it
                // matches. A partial form keeps the earlier EditorID (and name), so it joins the earlier copies as the winner.
                var winners = new Dictionary<FormKey, List<(PluginInfo, IMajorRecordGetter)>>();
                foreach (var p in lo.Plugins)
                {
                    Analyzer.Where = $"reading the EditorIDs in {p.FileName}";
                    int n = 0;
                    try
                    {
                        foreach (var r in p.Mod.EnumerateMajorRecords())
                        {
                            n++;
                            if (r.IsDeleted) { winners.Remove(r.FormKey); continue; }   // not in the game
                            var eid = r.EditorID;
                            bool partial = FieldCompare.IsPartial(r);
                            if (string.IsNullOrEmpty(eid) && partial)
                            {
                                if (winners.TryGetValue(r.FormKey, out var held)) held.Add((p, r));
                                continue;
                            }
                            if (!EidMatches(q.EditorId!, eid)) winners.Remove(r.FormKey);
                            else if (partial && winners.TryGetValue(r.FormKey, out var held)) held.Add((p, r));
                            else winners[r.FormKey] = [(p, r)];
                        }
                    }
                    catch (Exception e) when (e is not RegexMatchTimeoutException && Fatal.Recoverable(e)) { unread.Add($"{p.FileName} couldn't be read in full ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}); its later records weren't searched"); }
                    tested += n;
                    Log.Write($"{p.FileName}: {n} record(s) read");
                }
                // a partial copy that brought its own matching EditorID over earlier copies that didn't match is held
                // alone; a second pass, for those records only, puts the earlier copies (its name) back in front of it
                var before = winners.Where(w => FieldCompare.IsPartial(w.Value[0].Item2)).ToDictionary(w => w.Key, w => w.Value[0].Item1.Index);
                if (before.Count > 0)
                {
                    var earlier = new Dictionary<FormKey, List<(PluginInfo, IMajorRecordGetter)>>();
                    int last = before.Values.Max();
                    foreach (var p in lo.Plugins.Where(p => p.Index < last))
                    {
                        Analyzer.Where = $"reading the earlier copies of partial forms in {p.FileName}";
                        try
                        {
                            foreach (var r in p.Mod.EnumerateMajorRecords())
                            {
                                if (!before.TryGetValue(r.FormKey, out var at) || p.Index >= at) continue;
                                if (r.IsDeleted) earlier.Remove(r.FormKey);
                                else if (FieldCompare.IsPartial(r) && earlier.TryGetValue(r.FormKey, out var l)) l.Add((p, r));
                                else earlier[r.FormKey] = [(p, r)];
                            }
                        }
                        catch (Exception e) when (Fatal.Recoverable(e)) { unread.Add($"{p.FileName} couldn't be read in full ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}); a partial form's earlier copies may be missing"); }
                    }
                    foreach (var (k, l) in earlier) winners[k].InsertRange(0, l);
                    Log.Write($"editorid-match: {before.Count} partial winner(s) without a matching earlier copy, {earlier.Count} of them with earlier copies");
                }
                hits.AddRange(winners.Select(w => new Hit { Key = w.Key, Copies = w.Value }));
            }
        }
        catch (RegexMatchTimeoutException)
        {
            foreach (var u in unread) stderr.WriteLine($"note: {u}");
            stderr.WriteLine($"--editorid-match {SafeText.OneLine(q.EditorIdText ?? "")} took longer than 2 seconds on one EditorID; give a simpler regular expression.");
            cantWhy = "the --editorid-match regular expression took too long";
            Log.Write("stopped: the --editorid-match regex timed out");
            return null;
        }
        foreach (var u in unread) stderr.WriteLine($"note: {u}");
        if (NotInPacked(q.Type, q.Filters.Concat(q.Fields)) is { } wrong)
        {
            stderr.WriteLine(wrong);
            cantWhy = wrong;
            return null;
        }
        if (q.PluginNames is { } onlyList)
        {
            // --plugin: the records the plugin holds, as find's --plugin listing, not its masters' (code review 0.27.0 round 3)
            var only = new HashSet<string>(onlyList, StringComparer.OrdinalIgnoreCase);
            int all = hits.Count;
            hits = hits.Where(h => h.Copies.Any(c => only.Contains(c.Plugin.FileName))).ToList();
            Log.Write($"where: --plugin: {all - hits.Count} match(es) that only its masters hold were left out");
        }
        hits = hits.OrderBy(h => h.Winner.Plugin.Index).ThenBy(h => h.Key.ToString(), StringComparer.Ordinal).ToList();
        return new(hits, tested, LinkEid, Link, unread);
    }

    sealed class TableNotWritten(Exception why) : Exception(why.Message, why);

    static int Print(LoadOrderSetup lo, Query q, string version, Stopwatch sw, Found found)
    {
        var (hits, tested, LinkEid, Link, unread) = found;
        var listed = q.Max == 0 ? hits : hits.Take(q.Max).ToList();
        // 0.31.0, --fields and --tsv: every value of each column, uncut, with each link's EditorID (a link to any record
        // type reads the load order's EditorIDs once, on the first such link)
        string FullLink(IFormLinkGetter l) => LinkEid(l) is { } e ? $"{SafeText.OneLine(e)} [{l.FormKey}]" : $"[{l.FormKey}]";
        // (a --tsv column the fixed ones already hold, EditorID or Name, isn't repeated; a record's own field named like
        // another fixed column, a keyword's Type for one, is a column of its own: real-data run, plan step 10)
        var columns = (q.Tsv ? q.Filters.Concat(q.Fields).Where(f => !TsvSameAsFixed.Contains(f.Field, StringComparer.OrdinalIgnoreCase)) : q.Fields)
            .DistinctBy(f => f.Field, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var h in listed)
        {
            foreach (var f in q.Filters) h.Shown.Add((f.Field, Show(Values(f, h.Copies) ?? [], Link, q.Cut)));
            if (q.Json || q.Tsv)
                foreach (var f in columns) h.Exported.Add((f, Values(f, h.Copies) is { } vals ? ExportTexts(vals, FullLink, q.Tsv) : null));
        }
        Log.Write($"where: {tested} record(s) tested, {hits.Count} match, {listed.Count} listed{(columns.Count > 0 ? $", {columns.Count} field(s) each" : "")}, {sw.Elapsed.TotalSeconds:F1} s");

        var what = Describe(q);
        var whatSp = what.Length > 0 ? " " + what : "";
        var heading = $"sf-mod-check {version} find: every {q.Type ?? "record"}{whatSp} in {lo.Plugins.Count} plugins ({SafeText.OneLine(lo.OrderSource)})";
        var countLine = $"{hits.Count} record{(hits.Count == 1 ? "" : "s")} match{(hits.Count == 1 ? "es" : "")}";
        var resultLine = hits.Count == 0
            ? $"RESULT: NOT FOUND (no {q.Type ?? "record"}{whatSp} in {lo.Plugins.Count} plugins)"
            : $"RESULT: FOUND {hits.Count} record{(hits.Count == 1 ? "" : "s")}{(listed.Count < hits.Count ? $", {listed.Count} listed" : "")} ({sw.Elapsed.TotalSeconds:F0} s)";
        var moreLine = $"... and {hits.Count - listed.Count} more (--max 0 lists them all)";
        if (q.Json)
        {
            Console.WriteLine(Json(version, q, lo, listed, hits.Count, unread));
        }
        else if (q.Tsv)
        {
            // the table alone on standard output, so it can go straight to a file; everything else on standard error
            var (beside, cell) = (q.Export == null ? Console.Error : Console.Out, q.Export == null ? (Func<string?, string>)TsvCell : ExportCell);
            if (!q.Quiet) beside.WriteLine(heading);
            var rows = listed.Select(h => (string?[])[h.Key.ToString(), WinningEditorId(h.Copies), NameOfHit(h), TypeOf(h.Winner.Rec), h.Winner.Plugin.FileName, .. h.Exported.Select(e => e.Texts is { } t ? string.Join("; ", t) : null)])
                .Select(r => r.Select(cell).ToArray()).Prepend([.. TsvFixed, .. columns.Select(f => TsvHeading(f.Field))]);
            if (q.Export == null) foreach (var r in rows) Console.WriteLine(string.Join("\t", r));
            else if (listed.Count > 0)
            {
                try { TextTable.Write(q.Export, rows); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { throw new TableNotWritten(e); }
                beside.WriteLine($"table: {SafeText.OneLine(Path.GetFullPath(q.Export))}");
            }
            if (hits.Count > listed.Count) beside.WriteLine(moreLine);
            beside.WriteLine(countLine);
            beside.WriteLine(resultLine);
        }
        else
        {
            if (!q.Quiet) Console.WriteLine(heading);
            foreach (var h in listed)
            {
                var (wp, rec) = h.Winner;
                var name = NameOfHit(h);
                var eid = WinningEditorId(h.Copies);
                Console.WriteLine($"{(string.IsNullOrEmpty(eid) ? "(no EditorID)" : SafeText.OneLine(eid))} [{h.Key}]{(name != null ? $" \"{name}\"" : "")} ({TypeOf(rec)}, winner {SafeText.OneLine(wp.FileName)})");
                foreach (var (f, t) in h.Shown) Console.WriteLine($"  {f}: {t}");
                // --fields that a --where hasn't already printed, as --where prints its fields (at most 10 values each)
                foreach (var f in q.Fields.Where(f => !h.Shown.Any(s => s.Field.Equals(f.Field, StringComparison.OrdinalIgnoreCase))))
                    Console.WriteLine($"  {f.Field}: {Show(Values(f, h.Copies) ?? [], FullLink, q.Cut)}");
            }
            if (hits.Count > listed.Count) Console.WriteLine(moreLine);
            if (q.Cut.Values > 0) Console.WriteLine(q.Cut.Note);
            Console.WriteLine(countLine);
            Console.WriteLine(resultLine);
        }
        Log.Write($"result: {(hits.Count == 0 ? "not found, exit code 1" : $"found {hits.Count}, exit code 0")}, {sw.Elapsed.TotalSeconds:F1} s");
        return hits.Count == 0 ? 1 : 0;
    }

    /// <summary>The winning copy's name; a partial form without one keeps the earlier copy's, as --where tests it.</summary>
    static string? NameOfHit(Hit h)
    {
        for (int i = h.Copies.Count - 1; i >= 0; i--)
        {
            var r = h.Copies[i].Rec;
            if (FindCommand.NameOf(r) is { } n) return n;
            if (!FieldCompare.IsPartial(r)) return null;
        }
        return null;
    }

    static string TypeOf(IMajorRecordGetter r) => Checker.SigsOf(r.GetType())?.Order(StringComparer.Ordinal).FirstOrDefault() ?? Analyzer.TypeShort(r.GetType());

    /// <summary>"where Flags has Unique and Name exists, EditorID matching ^Boss" for the heading and the RESULT line.</summary>
    static string Describe(Query q)
    {
        var parts = new List<string>();
        if (q.Filters.Count > 0) parts.Add("where " + string.Join(" and ", q.Filters.Select(f => $"{f.Field} {f.OpText}{(f.Value != null ? $" {SafeText.OneLine(f.Value)}" : "")}")));
        if (q.EditorIdText != null) parts.Add($"with an EditorID matching {SafeText.OneLine(q.EditorIdText)}");
        if (q.PluginNames is { Count: > 0 } held) parts.Add($"held by {string.Join(" or ", held.Select(SafeText.OneLine))}");
        return string.Join(", ", parts);
    }

    static bool EidMatches(Regex re, string? eid) => !string.IsNullOrEmpty(eid) && re.IsMatch(eid);

    /// <summary>The winning copy's EditorID; a partial form without one keeps the earlier copy's.</summary>
    static string? WinningEditorId(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies)
    {
        for (int i = copies.Count - 1; i >= 0; i--)
        {
            var r = copies[i].Rec;
            if (!string.IsNullOrEmpty(r.EditorID) || !FieldCompare.IsPartial(r)) return r.EditorID;
        }
        return null;
    }

    /// <summary>Every record's winning EditorID in the load order (a partial form without one keeps the earlier copy's;
    /// a deleted or nameless full copy has none), for links typed to any record type.</summary>
    static Dictionary<FormKey, string> AllEditorIds(List<PluginInfo> plugins, List<string> unread)
    {
        var sw = Stopwatch.StartNew();
        var map = new Dictionary<FormKey, string>();
        foreach (var p in plugins)
        {
            try
            {
                foreach (var r in p.Mod.EnumerateMajorRecords())
                {
                    var eid = r.EditorID;
                    if (r.IsDeleted) map.Remove(r.FormKey);
                    else if (!string.IsNullOrEmpty(eid)) map[r.FormKey] = eid;
                    else if (!FieldCompare.IsPartial(r)) map.Remove(r.FormKey);
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                Log.Write($"where: the EditorIDs in {p.FileName} couldn't be read in full ({e.GetType().Name})");
                unread.Add($"{p.FileName} couldn't be read in full ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}); its later EditorIDs weren't matched against form-list entries");
            }
        }
        Log.Write($"where: a link to any record type: read {map.Count} EditorIDs from {plugins.Count} plugins ({sw.Elapsed.TotalSeconds:F1} s)");
        return map;
    }

    // keyed on top too: a record's top-level fields and its nested properties are different lists (code review 0.27.0 round 4)
    static readonly Dictionary<(Type, string, bool), PropertyInfo?> PropCache = new();

    static PropertyInfo? Prop(Type t, string name, bool top)
    {
        lock (PropCache)
        {
            if (PropCache.TryGetValue((t, name, top), out var p)) return p;
            var props = top ? FieldCompare.Fields(t) : FieldCompare.NestedProperties(t);
            return PropCache[(t, name, top)] = props.FirstOrDefault(x => x.Name.Equals(name, StringComparison.Ordinal));
        }
    }

    /// <summary>A value that is a list of entries (not text, a link, an asset path or bytes).</summary>
    internal static bool IsList(object? v) => v is IEnumerable and not (string or ITranslatedStringGetter or IAssetLinkGetter or IFormLinkGetter or IEnumerable<byte>);

    /// <summary>The values the filter's path reaches on the winning copy: the top-level field (a partial form's absent
    /// field from the earlier copy), then one member per part, fanning out over every list on the way.</summary>
    internal static List<object?>? Values(Filter f, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies)
    {
        // null: the winning copy's class has no such field (an armor mod and a weapon mod's MaxRank, 0.30.0 code review
        // round 4), so the record lacks it and matches no operator, != included
        if (copies.Count > 0 && f.Declared == typeof(FormKey)) return [copies[^1].Rec.FormKey];
        if (copies.Count == 0 || Prop(copies[^1].Rec.GetType(), f.Path[0], true) == null) return null;
        object? top = null;
        int at = 0;
        var quest = f.Path[0] == PartialQuest.Field ? PartialQuest.Of(copies, PartialQuest.Say) : null;   // 0.38.0
        for (int i = copies.Count - 1; i >= 0; i--)
        {
            var r = copies[i].Rec;
            var p = Prop(r.GetType(), f.Path[0], true);
            if (p == null) break;
            at = i;
            if (quest != null && FieldCompare.IsPartial(r))
            {
                top = quest.Used(i);
                if (quest.Provides(i)) break;
                continue;
            }
            try { if (FieldCompare.ProvidesOptional(r, p, out top)) { top = Misread.Own(r, p.Name, top); break; } }
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"where: {r.FormKey}'s {Misread.NameOf(p)} in {copies[i].Plugin.FileName} can't be read ({e.GetType().Name})"); top = null; break; }
            top = null;
        }
        var now = new List<object?> { PackedData.OpenField(copies[at], f.Path[0], Misread.Value(null, f.Path[0], top)) };
        for (int k = 1; k < f.Path.Length; k++)
        {
            var part = f.Path[k];
            var next = new List<object?>();
            foreach (var v in now)
            {
                if (v == null) continue;
                IEnumerable<object?> items;
                try { items = IsList(v) ? ((IEnumerable)v).Cast<object?>().ToList() : [v]; }
                catch (Exception e) when (Fatal.Recoverable(e)) { continue; }
                f.Many |= v is PackedList;
                foreach (var x in items)
                {
                    if (x is PackedGroup packed)
                    {
                        var its = packed.Part(part);
                        if (its is { } there) next.Add(there.Value);
                        f.Note(k, packed);
                        if (its is { Value: null } && packed.Links.Contains(part, StringComparer.OrdinalIgnoreCase)) f.NoteSingle(k + 1, typeof(PackedLink));   // a link that is none
                        continue;
                    }
                    if (f.Inside > 0 && k >= f.Inside)   // Mutagen's members and .NET's own aren't parts of packed data
                    {
                        if (x != null && k > f.Inside) f.NoteSingle(k, x.GetType());   // the first part stands in the block itself, or in the bytes of one that can't be read
                        continue;
                    }
                    if (x == null || Prop(x.GetType(), part, false) is not { } p) continue;
                    try { next.Add(PackedData.Open(x, Misread.Get(p, x))); }
                    catch (Exception e) when (Fatal.Recoverable(e)) { }
                }
            }
            now = next;
        }
        f.Many |= now.Any(v => v is PackedList);
        return now;
    }

    /// <summary>The reached values with each list opened into its entries.</summary>
    static IEnumerable<object?> Flat(List<object?> values)
    {
        foreach (var v in values)
        {
            if (!IsList(v)) { yield return v; continue; }
            List<object?> items;
            try { items = ((IEnumerable)v!).Cast<object?>().ToList(); }
            catch (Exception e) when (Fatal.Recoverable(e)) { continue; }
            foreach (var x in items) yield return x;
        }
    }

    static bool Empty(object? v) => v switch
    {
        null => true,
        ITranslatedStringGetter ts => string.IsNullOrEmpty(ts.String),
        IAssetLinkGetter al => string.IsNullOrEmpty(al.GivenPath),
        _ => FieldCompare.IsEmpty(v),
    };

    internal static bool Matches(Filter f, List<object?>? values, Func<IFormLinkGetter, string?> eid) => values != null && f.Op switch
    {
        Op.Exists => values.Any(v => !Empty(v)),
        Op.Eq => Flat(values).Any(v => Equal(f, v, eid)),
        Op.Ne => !Flat(values).Any(v => Equal(f, v, eid)),
        Op.Contains => Flat(values).Any(v => Contains(v, f.Value!, eid)),
        Op.Has => f.Flag != null
            ? values.Any(v => v is Enum e && (f.FlagIsNumber ? f.Flag : Misread.SameFlag(f.Flag, e)) is { } flag && HasFlag(e, flag))
            : Flat(values).Any(v => Equal(f, v, eid)),
        _ => false,
    };

    static bool HasFlag(Enum value, Enum flag)
    {
        var want = Bits(flag);
        var have = Bits(value);
        return want == 0 ? have == 0 : (have & want) == want;
    }

    /// <summary>An enum's bits. A negative signed value has the bits of its own size (0.40.0: 0x80000000 showed as 0xFFFFFFFF80000000).</summary>
    internal static ulong Bits(Enum e) => Type.GetTypeCode(Enum.GetUnderlyingType(e.GetType())) switch
    {
        TypeCode.SByte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 => unchecked((ulong)Convert.ToInt64(e, CultureInfo.InvariantCulture)) & AllBits(e.GetType()),
        _ => Convert.ToUInt64(e, CultureInfo.InvariantCulture),
    };

    /// <summary>Every bit that a value of this type can have.</summary>
    internal static ulong AllBits(Type names) => ulong.MaxValue >> (64 - 8 * System.Runtime.InteropServices.Marshal.SizeOf(Enum.GetUnderlyingType(names)));

    /// <summary>An enum as text: .NET's names, or for a flags value with bits that have no name (which .NET prints as
    /// a bare number), the named flags that are set and the rest in hex: "Female, Unique, 0x2000010".</summary>
    internal static string EnumText(Enum e)
    {
        var t = e.GetType();
        var s = e.ToString();
        if (!IsFlags(t) || s.Length == 0 || !(char.IsDigit(s[0]) || s[0] == '-')) return s;
        var have = Bits(e);
        var names = new List<string>();
        ulong named = 0;
        foreach (var v in Enum.GetValues(t).Cast<Enum>())
        {
            var b = Bits(v);
            if (b != 0 && (b & (b - 1)) == 0 && (have & b) == b) { names.Add(v.ToString()); named |= b; }
        }
        var rest = have & ~named;
        if (rest != 0) names.Add($"0x{rest:X}");
        return names.Count == 0 ? s : string.Join(", ", names);
    }

    /// <summary>The value that a name or a number stands for (0x too), and for a set of flags several of them in any order with commas between them
    /// (0.40.0, also edit's). Null when it is neither (only spaces or commas too), or a number the type can't hold.</summary>
    internal static Enum? EnumOf(string text, Type names)
    {
        if (text.All(c => c == ',' || char.IsWhiteSpace(c)) || text.Contains(',') && !IsFlags(names) || SpecCheck.BitsOf(text, names) is not { } bits) return null;
        var value = (Enum)Enum.ToObject(names, bits);
        return Bits(value) == bits ? value : null;
    }

    static readonly Regex Bracketed = new(@"\[([0-9A-Fa-f]{6}:[^\]]+)\]\s*\z", RegexOptions.CultureInvariant);

    static bool Equal(Filter f, object? v, Func<IFormLinkGetter, string?> eid)
    {
        var want = f.Value!;
        switch (v)
        {
            case null: return false;
            case IFormLinkGetter fl:
                if (fl.IsNull) return false;
                if (f.ConsoleKey is { } ck && ck == fl.FormKey) return true;
                // a FormKey, or a link as find prints it ("EditorID [FormKey]")
                if (FormKey.TryFactory(want, out var fk) && fk == fl.FormKey) return true;
                if (Bracketed.Match(want) is { Success: true } m && FormKey.TryFactory(m.Groups[1].Value, out var bk) && bk == fl.FormKey) return true;
                return string.Equals(eid(fl), want, StringComparison.OrdinalIgnoreCase);
            case ITranslatedStringGetter ts: return string.Equals(ts.String ?? "", want, StringComparison.OrdinalIgnoreCase);
            case string s: return string.Equals(s, want, StringComparison.OrdinalIgnoreCase);
            case IAssetLinkGetter al: return string.Equals((al.GivenPath ?? "").Replace('/', '\\'), want.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
            case FormKey own: return FormKey.TryFactory(want, out var named) && named == own;
            case bool b: return string.Equals(b ? "true" : "false", want, StringComparison.OrdinalIgnoreCase);
            case Enum e:
                return string.Equals(e.ToString(), want, StringComparison.OrdinalIgnoreCase) || e.Equals(EnumOf(want, e.GetType()));
        }
        if (IsNumber(v) && double.TryParse(want, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return v switch
            {
                float x => x == (float)d,
                double x => x == d,
                decimal x => (double)x == d,
                _ => Convert.ToDouble(v, CultureInfo.InvariantCulture) == d,
            };
        return string.Equals(PlainText(v), want, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Contains(object? v, string want, Func<IFormLinkGetter, string?> eid)
    {
        switch (v)
        {
            case null: return false;
            case IFormLinkGetter fl:
                if (fl.IsNull) return false;
                return fl.FormKey.ToString().Contains(want, StringComparison.OrdinalIgnoreCase)
                       || (eid(fl)?.Contains(want, StringComparison.OrdinalIgnoreCase) ?? false);
        }
        return PlainText(v).Contains(want, StringComparison.OrdinalIgnoreCase);
    }

    static bool IsNumber(object v) => v is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

    /// <summary>A value's text without quotes, as compared by = and ~ (links are compared by EditorID and FormKey).</summary>
    static string PlainText(object v) => v switch
    {
        ITranslatedStringGetter ts => ts.String ?? "",
        string s => s,
        IAssetLinkGetter al => al.GivenPath ?? "",
        Enum e => EnumText(e),
        bool => v.ToString() ?? "",
        _ when IsNumber(v) => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
        _ => FindTree.LeafText(v, null, out _, new(true)) is { Length: > 0 } t ? t : Whole(v),
    };

    /// <summary>A nested value on one line. 0.37.1: with every entry of its lists; Dump alone stops after 20 and doesn't say so.</summary>
    static string Whole(object? v) => FieldCompare.Dump(v, 0, int.MaxValue);

    /// <summary>How a --where field prints beside a match: each value reached (lists opened), as find's --full prints a
    /// leaf, at most 10 of at most 300 characters each unless --max 0 was given, joined with "; ".</summary>
    static string Show(List<object?> values, Func<IFormLinkGetter, string> link, CutShort cut)
    {
        var texts = new List<string>();
        foreach (var v in Flat(values))
        {
            if (Empty(v) && v is not Enum && !(v != null && IsNumber(v)) && v is not bool) continue;
            string t;
            try
            {
                t = v is Enum en ? EnumText(en) : FindTree.LeafText(v, link, out _, cut, 300) ?? SafeText.OneLine(Whole(v));
                if (v is not (string or ITranslatedStringGetter or IAssetLinkGetter or IEnumerable<byte>)) t = cut.Text(t, 300);   // those LeafText cuts
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { t = $"(unreadable: {e.GetType().Name})"; }
            texts.Add(t);
        }
        if (texts.Count == 0) return "(empty)";
        if (cut.All || texts.Count <= 10) return string.Join("; ", texts);
        cut.Count();
        return $"{string.Join("; ", texts.Take(10))}; ... ({texts.Count} in all)";
    }

    /// <summary>0.31.0, --fields: each value reached (lists opened) as plain text, uncut: text without quotes, a link as
    /// "EditorID [FormKey]", flags by name, numbers as written, true or false; empty text and null links are left out.</summary>
    /// <param name="table">--tsv and --export: a share has the digits that `edit` shows, and not the whole percent of the library (0.43.0)</param>
    internal static List<string> ExportTexts(List<object?> values, Func<IFormLinkGetter, string> link, bool table = false)
    {
        var texts = new List<string>();
        foreach (var v in Flat(values))
        {
            if (v == null || Empty(v) && v is not Enum && !IsNumber(v) && v is not bool && !(table && v is Noggog.Percent)) continue;
            string? t;
            try
            {
                t = v switch
                {
                    Enum e => EnumText(e),
                    bool b => b ? "true" : "false",
                    ITranslatedStringGetter ts => ts.String,
                    string s => s,
                    IAssetLinkGetter al => al.GivenPath,
                    IFormLinkGetter fl => link(fl),
                    _ when IsNumber(v) => Convert.ToString(v, CultureInfo.InvariantCulture),
                    Noggog.Percent share when table => BulkEdit.Plain(share),
                    _ => FindTree.LeafText(v, link, out _, new(true)) ?? Whole(v),
                };
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { t = $"(unreadable: {e.GetType().Name})"; }
            if (!string.IsNullOrEmpty(t)) texts.Add(t);
        }
        return texts;
    }

    /// <summary>The first five --tsv columns, in order.</summary>
    static readonly string[] TsvFixed = ["FormKey", "EditorID", "Name", "Type", "Winner"];

    /// <summary>The names whose values the fixed columns already hold (FormKey, in --where only; EditorID; and Name as the
    /// fixed column reads it); the other fixed headings (the record type, the winning plugin) aren't record fields.</summary>
    static readonly string[] TsvSameAsFixed = ["FormKey", "EditorID", "Name"];

    /// <summary>A --fields column's heading: the field's name, or "&lt;name&gt; (field)" when a fixed column has that
    /// heading (a keyword's own Type beside the record type), so no two headings are the same.</summary>
    internal static string TsvHeading(string field) =>
        TsvFixed.Contains(field, StringComparer.OrdinalIgnoreCase) ? field + " (field)" : field;

    /// <summary>0.31.0: one --tsv cell. Tabs, line breaks and other control or direction characters are written as
    /// escapes (\t, \n, ‮), so a value can't add a column or a row; text that a spreadsheet would run as a formula
    /// (starting with =, +, -, @) gets a leading ' unless it is a number.</summary>
    internal static string TsvCell(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return ExportCell(SafeText.OneLine(s));
    }

    /// <summary>0.43.0: the same cell for --export, whose file has quote marks around a cell with a tab or a line break. So a text stays as it is, apart from that '.</summary>
    internal static string ExportCell(string? s) =>
        string.IsNullOrEmpty(s) ? "" : s[0] is '=' or '+' or '-' or '@' && !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? "'" + s : s;

    static string Json(string version, Query q, LoadOrderSetup lo, List<Hit> listed, int total, List<string> unread)
    {
        var root = new JsonObject
        {
            ["tool"] = "sf-mod-check find",
            ["version"] = version,
            ["query"] = null,
            ["type"] = q.Type,
            ["where"] = new JsonArray(q.Filters.Select(f => (JsonNode)new JsonObject { ["field"] = f.Field, ["op"] = f.OpText, ["value"] = f.Value }).ToArray()),
            ["editorIdMatch"] = q.EditorIdText,
            ["loadOrder"] = new JsonObject { ["source"] = lo.OrderSource, ["plugins"] = lo.Plugins.Count },
            ["matches"] = new JsonArray(listed.Select(h =>
            {
                var fields = new JsonObject();
                foreach (var (f, t) in h.Shown) if (!fields.ContainsKey(f)) fields[f] = t;
                var o = new JsonObject
                {
                    ["formKey"] = h.Key.ToString(),
                    ["editorId"] = WinningEditorId(h.Copies),
                    ["name"] = NameOfHit(h),
                    ["type"] = TypeOf(h.Winner.Rec),
                    ["winner"] = h.Winner.Plugin.FileName,
                    ["fields"] = fields,
                };
                if (q.Fields.Count > 0)
                {
                    // 0.31.0, --fields: a list (or a path through one) is an array of texts, any other field one text or
                    // null; a record whose class has no such field gives null
                    var values = new JsonObject();
                    foreach (var (f, texts) in h.Exported)
                        values[f.Field] = texts == null ? null
                            : f.Many ? new JsonArray(texts.Select(t => (JsonNode)t).ToArray())
                            : texts.Count == 0 ? null : (JsonNode)string.Join("; ", texts);
                    o["values"] = values;
                }
                return (JsonNode)o;
            }).ToArray()),
            ["listed"] = listed.Count,
            ["total"] = total,
            ["unread"] = new JsonArray(unread.Select(u => (JsonNode)u).ToArray()),
            ["result"] = total == 0 ? "not found" : "found",
        };
        // 0.31.0, --fields only, so the --where object keeps its keys: the field names asked for
        if (q.Cut.Values > 0) root["cutShort"] = new JsonObject { ["values"] = q.Cut.Values, ["seeAll"] = $"{q.Cut.Shows} everything" };   // 0.37.1
        if (q.Fields.Count > 0) root["exportFields"] = new JsonArray(q.Fields.Select(f => (JsonNode)f.Field).ToArray());
        return FindCommand.Fitting(() => root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
