// `edit --set` on the copy of a record that Mutagen reads (0.42.0): finds the place that a path names, turns the text of an option into
// a value of that place, and puts it there. Carry.cs brings the difference into the record's bytes.
using System.Collections;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using Noggog;
using SfModCheck.Conflict;
using Activator = System.Activator;

namespace SfModCheck;

/// <summary>A place in the copy of a record: a field of Holder, or a row of the list that is in that field.</summary>
sealed class FieldSpot(object holder, PropertyInfo member, object? list = null, int row = -1)
{
    public object Holder => holder;
    public PropertyInfo Field => member;
    public object? List => list;
    public int Row => row;

    /// <summary>The type that the place holds.</summary>
    public Type Declared => FieldPath.Bare(row < 0 ? member.PropertyType : FieldPath.EntryType(member.PropertyType));

    /// <summary>The value as Mutagen has it.</summary>
    public object? Stored
    {
        get => row < 0 ? member.GetValue(holder) : FieldSet.ValueOf(((IEnumerable)list!).Cast<object?>().ElementAt(row));
        set
        {
            if (row < 0) member.SetValue(holder, value);
            else ((IList)list!)[row] = value;
        }
    }

    /// <summary>The value as the plugin holds it (Misread).</summary>
    public object? Value => As(Stored);

    /// <summary>What a value of Mutagen's is as the plugin holds it.</summary>
    public object? As(object? stored) => row < 0 ? Misread.Value(holder, member.Name, stored) : stored;
}

/// <summary>--set, and --add-to and --remove-from for a flag. BulkEdit.MakeSet also looks for the place of a value that isn't in a list by itself, and the two must agree.</summary>
sealed class SetField : FieldChange
{
    (FormKey Key, string Sig, string? EditorId, uint Number)? target;
    readonly bool link;
    /// <summary>The new flags for the old ones; null for --set.</summary>
    readonly Func<object, object>? flags;

    SetField(BulkChange asked, List<PathPart> path, bool link, Func<object, object>? flags) : base(asked, path[0].Name, string.Join(".", path.Select(p => p.Text))) => (this.link, this.flags) = (link, flags);

    const string Look = "`sf-mod-check find <record> --full` shows a record's fields with their names, and the rows of a list counted from 0.";

    /// <summary>Checks the path. Throws EditRefusedException when the type has no such field, or the option can't change it.</summary>
    /// <param name="flags">the new flags for the old ones, when several options change them together</param>
    public static SetField Read(BulkChange c, string sig, Func<object, object>? flags = null)
    {
        var rec = FindWhere.Types.Value[sig].Class;
        if (FieldPath.Of(c.Field, rec, sig, c.Option, out var why) is not { } path) throw new EditRefusedException(why + ".", Look);
        var shown = string.Join(".", path.Select(p => p.Text));
        var name = $"{sig}'s {shown}";
        var types = FieldPath.TypesAt(rec, path);
        foreach (var t in types) RefuseFixed(sig, [.. path.Select(p => p.Name)], t, name, c.Option);
        if (path.Take(path.Count - 1).FirstOrDefault(p => p is { List: true, Picks: false, Single: false }) is { } list)
            throw new EditRefusedException($"{name} is in a list, where a record can have several, and {c.Option} changes one value of a record.", $"Say which row of {list.Shown} is meant, for example {list.Shown}[0] or {list.Shown}[last]. {Look}");
        if (path[^1] is { List: true, Picks: false, Single: false })
            throw new EditRefusedException($"{name} is a list, and {c.Option} changes one value.", $"Name one row and the part of it that changes, for example {path[^1].Shown}[0]. {Look}");
        if (c.Option != BulkEdit.Set && flags == null)
        {
            if (!types.Any(FindWhere.IsFlags)) throw new EditRefusedException($"{name} is {FindWhere.Kind(types[0])} and no set of flags, and {c.Option} doesn't change a list inside a list.", $"Use {ListRows.Add} or {ListRows.Remove} for a row, and {BulkEdit.Set} for a value.");
            flags = old => BulkEdit.WithFlag(sig, c, shown, (Enum)old);
        }
        return new(c, path, flags == null && types.Any(t => typeof(IFormLinkGetter).IsAssignableFrom(t)), flags);
    }

    /// <summary>Refuses a field that says how other data is stored, that isn't in the file, or that Mutagen is known to read or write wrongly.</summary>
    /// <param name="path">Mutagen's names</param>
    /// <param name="type">the field's type</param>
    internal static void RefuseFixed(string sig, string[] path, Type type, string name, string option)
    {
        var (first, last) = (path[0], path[^1]);
        // Mutagen's own notes on which parts a record has (VersioningBreaks, DNAMDataType) aren't in the file
        if (last is "DESTCount" or "ExtraBindDataVersion" or "ObjectFormat" || last == "Version" && path.Contains("VirtualMachineAdapter") || type.IsEnum && (type.Name == "VersioningBreaks" || type.Name.EndsWith("DataType", StringComparison.Ordinal)))
            throw new EditRefusedException($"{name} says how other data in the record is stored.", $"Leave it as it is: {option} would make that data unreadable.");
        if (last == nameof(ILocationTargetRadiusGetter.Radius) && sig == "PACK")
            throw new EditRefusedException($"{name} is a whole number in some packages and one with decimals in others, and nothing says which.", "Change it in the Creation Kit.");
        if (path.Contains("NavmeshGeometry"))
            throw new EditRefusedException($"{name} is a part of a navmesh, which edit doesn't change.", "Change navmeshes in the Creation Kit.");
        if (sig == "QUST" && path.Contains("Collection") || sig == "PACK" && first is "OnBegin" or "OnEnd" or "OnChange" && path.Contains("Topics") || sig == "REFR" && first is "Traversals" or "LightLayerData"
            || typeof(IAObjectModificationGetter).IsAssignableFrom(FindWhere.Types.Value[sig].Class) && first == "Unknown2")
            throw new EditRefusedException($"{name} is one of the few fields that the library behind sf-mod-check doesn't read or write in full, so {option} can't change it.", "Change it in the Creation Kit.");
    }

    public override void Ready(EditRun run)
    {
        if (link) target = run.Target(Asked.Value.Trim(), Asked.Option);
    }

    public override IEnumerable<FormKey> Named => target is { } t ? [t.Key] : [];
    public override BulkChange ByFormKey => target is { } t ? Asked with { Value = t.Key.ToString() } : Asked;

    /// <summary>The number goes in as it was typed. A time or a share can be stored in steps, and Mutagen cuts it down to one. Only when the field holds another number
    /// then, one a hair higher and one as much above it as the first came out below are tried too, and the record gets the nearest one.</summary>
    public override Carried Apply(EditRun run, ChosenRecord rec, List<(string Type, byte[] Data)> fields)
    {
        if (CutDown(run)) return Once(run, rec, fields, x => Math.Floor(x * 65535 / 24 + 0.01) * 24 / 65535).Its;   // the 0.01: 0.9997711 is a step, written with 7 digits
        var (best, off) = Once(run, rec, fields, x => x);
        foreach (var up in off == 0 ? Array.Empty<Func<double, double>>() : [FieldSet.Hair, x => FieldSet.Hair(x + off)])
            if (Once(run, rec, fields, up) is ({ Said.Refusal: null } next, var its) && Math.Abs(its) < Math.Abs(off)) (best, off) = (next, its);
        return Top == nameof(IWeatherSettingGetter.ReflectionParent) && best.Fields is { } now && CopyField.OtherParent(run, rec.Rec, now) is { } why ? Carried.No(why) : best;
    }

    /// <summary>A line's reset hours are 24 hours in 65,535 steps. The lines of Starfield.esm have them cut down (1 hour is step 2,730 and not 2,731), and Mutagen writes
    /// the nearest step.</summary>
    bool CutDown(EditRun run) => run.Sig == "INFO" && Shown.Equals("Flags.ResetHours", StringComparison.OrdinalIgnoreCase);

    /// <summary>The change with the number asked for moved by up, and how far off the stored one is then; 0 also when it is refused or no number.</summary>
    (Carried Its, double Off) Once(EditRun run, ChosenRecord rec, List<(string Type, byte[] Data)> fields, Func<double, double> up)
    {
        Said said = null!;
        object want = null!;
        string before = "";
        var rows = new List<int>();
        double off = 0;
        var its = run.Carry.Change(run.Sig, rec.Head, fields, Tops.ToHashSet(), copy => said = Make(run, copy, up, rows, out want, out before), (made, changed) =>
        {
            // the same place again: a row can't be found by the name that it had
            var path = FieldPath.Of(Asked.Field, made.GetType(), run.Sig, Asked.Option, out _)!;
            foreach (var (part, row) in Enumerable.Range(0, path.Count).Where(i => path[i].Picks).Zip(rows).ToList()) path[part] = new(path[part].Name, row, null, null) { Shown = path[part].Shown };
            var held = FieldSet.Find(made, path, _ => null, out _)?.Value;
            if (FieldSet.Same(held, want)) return null;
            Said Stored() => changed ? said with { New = BulkEdit.Plain(held!), What = $"{before} -> {BulkEdit.Text(held)}", Held = held } : Said.Already;
            if (FieldSet.Size(want) is { } asked && FieldSet.Size(held) is { } size)
            {
                if (!changed && !FieldSet.Near(want, held!)) return null;
                off = asked - size;
                return off == 0 ? Stored() : Stored() with { Note = $"{run.Sig}'s {Shown} can't hold {SafeText.OneLine(Asked.Value.Trim())} exactly, because it is stored in steps. {(CutDown(run) ? "Cut down to a step, as the game's own lines are, it is" : "The nearest that it can hold is")} {BulkEdit.Text(held)}, and that is what {Asked.Option} gives it." };
            }
            if (!changed) return null;
            if (want is Enum all && FindWhere.IsFlags(all.GetType()) && held is Enum some && (FindWhere.Bits(all) & ~FindWhere.Bits(some)) is > 0 and var lost)
                return Said.No($"it has no room for 0x{lost:X}", "Leave that flag out: the plugin stores fewer flags there than the number has.");
            return Said.No($"it would hold {BulkEdit.Text(held)} then, and not {BulkEdit.Text(want)}", $"Give a value that it can hold. {Look}");
        });
        return (its, its.Said.Refusal == null ? off : 0);
    }

    /// <param name="up">moves a number before it goes in</param>
    /// <param name="rows">gets the row that each part of the path picks</param>
    /// <param name="want">the value asked for</param>
    /// <param name="before">the old value, for the report</param>
    Said Make(EditRun run, IMajorRecord copy, Func<double, double> up, List<int> rows, out object want, out string before)
    {
        (want, before) = ("", "");
        string? fix = null;
        if (FieldPath.Of(Asked.Field, copy.GetType(), run.Sig, Asked.Option, out var why) is not { } path
            || FieldSet.Find(copy, path, name => FormKey.TryFactory(name, out var key) ? key : run.Target(name, Asked.Option).Key, out why, out fix, rows) is not { } spot) return Said.No(why!, fix);
        if (typeof(ITranslatedStringGetter).IsAssignableFrom(spot.Declared)) run.RefuseTexts?.Invoke();
        var old = spot.Value;
        if (FieldSet.ValueType(spot) is var type && FieldSet.KindOf(type) is not { } kind) return Said.No($"it is {FindWhere.Kind(type)}");
        object? now;
        if (flags != null) now = flags(old ?? Enum.ToObject(type, 0));
        else if (typeof(IFormLinkGetter).IsAssignableFrom(type))
        {
            BulkEdit.RefuseWrongType(run.Sig, type.GetGenericArguments()[0], LinkFields.NameOf(spot.Holder.GetType(), spot.Field.Name), Shown, target!.Value.Sig, TargetShown);
            now = target.Value.Key;
        }
        else if (type.IsEnum) now = BulkEdit.Named(run.Sig, Asked, Shown, type);
        else now = FieldSet.Parse(type, Asked.Value, old);
        if (now == null) throw new EditRefusedException($"{run.Sig}'s {Shown} is {kind.What}, and \"{SafeText.OneLine(Asked.Value.Trim())}\" isn't one it can hold.", $"Write it like this: {Asked.Option} \"{Shown}={kind.Example}\".");
        var isText = now is string;
        if (isText) now = ForbiddenText.Cp1252.GetString(TextImport.Stored((string)now, out _).AsSpan(0..^1));   // what Mutagen makes of UTF-8
        if (FieldSet.Same(old, now) || flags != null && old == null && FindWhere.Bits((Enum)now) == 0) return Said.Already;   // no flags to take one out of
        string? was;
        if (old != null) old = BulkEdit.AsStored(old);
        (was, before, want) = (old == null ? null : BulkEdit.Plain(old), BulkEdit.Text(old), now);   // a link that is there takes the new record itself
        var into = FieldSet.Moved(now, up);
        FieldSet.Put(spot, into);
        if (!FieldSet.Same(spot.Value, into)) return Said.No($"it can't become {BulkEdit.Text(now)}");
        if (isText) now = Asked.Value;
        return new(was, BulkEdit.Plain(now), $"{before} -> {(target != null ? TargetShown : BulkEdit.Text(now))}") { Text = isText ? Asked.Value : null, Translated = typeof(ITranslatedStringGetter).IsAssignableFrom(type), Path = typeof(IAssetLinkGetter).IsAssignableFrom(type) };
    }

    string TargetShown => target is { } t ? $"{(t.EditorId is { } name ? SafeText.OneLine(name) + " " : "")}[{SafeText.OneLine(t.Key.ToString())}]" : "";
}

static class FieldSet
{
    /// <summary>The type of the value in a place, as the plugin holds it.</summary>
    internal static Type ValueType(FieldSpot spot)
    {
        var t = spot.Declared;
        if (typeof(IFormLinkGetter).IsAssignableFrom(t) || !t.IsValueType) return t;
        return spot.As(spot.Stored ?? Activator.CreateInstance(t))!.GetType();
    }

    /// <summary>A list's entry; for a list that is looked up by a key, its value.</summary>
    internal static object? ValueOf(object? entry) =>
        entry?.GetType() is { IsGenericType: true } t && t.GetGenericTypeDefinition() == typeof(KeyValuePair<,>) ? t.GetProperty("Value")!.GetValue(entry) : entry;

    // ---- the place

    /// <summary>The place that a path names in a record; a group of fields on the way that the record doesn't have is made. Null with the reason when the record hasn't got it.</summary>
    /// <param name="path">as FieldPath.Of read it</param>
    /// <param name="keyOf">the record that a text names</param>
    /// <param name="fix">what to do when a row isn't there or several fit; null for any other reason</param>
    /// <param name="picked">gets the row that each part of the path picks</param>
    public static FieldSpot? Find(object rec, IReadOnlyList<PathPart> path, Func<string, FormKey?> keyOf, out string? why, out string? fix, List<int>? picked = null)
    {
        why = fix = null;
        var here = rec;
        for (int i = 0; ; i++)
        {
            var before = string.Join(".", path.Take(i).Select(p => p.Text));
            var name = before.Length > 0 ? $"{before}.{path[i].Shown}" : path[i].Shown;
            var type = here.GetType();
            if ((i == 0 ? FieldCompare.Fields(type) : FieldCompare.NestedProperties(type)).FirstOrDefault(p => p.Name == path[i].Name) is not { } field)
            {
                why = $"{(i == 0 ? "it" : before)} has no {path[i].Shown} here ({Analyzer.TypeShort(type)})";
                return null;
            }
            var spot = new FieldSpot(here, field);
            var value = field.GetValue(here);
            if (path[i].Picks)
            {
                if (value != null && !FieldPath.IsListType(field.PropertyType)) { why = $"{name} is one value here and no list, so there is no {path[i].Text}"; return null; }
                var rows = value == null ? [] : ((IEnumerable)value).Cast<object?>().Select(ValueOf).ToList();
                var its = path[i].Last ? Enumerable.Range(rows.Count - 1, Math.Min(1, rows.Count)).ToList() : path[i].Index is { } at ? Enumerable.Range(at, at < rows.Count ? 1 : 0).ToList()
                    : Enumerable.Range(0, rows.Count).Where(r => Fits(rows[r], path[i], keyOf)).ToList();
                if (its.Count != 1)
                {
                    why = its.Count == 0 ? $"it has no {name}[{path[i].Text.Split('[', 2)[1]}: the list has {(rows.Count == 1 ? "1 row" : $"{rows.Count} rows")}" : $"{its.Count} rows of {name} have {path[i].MemberShown} = {path[i].Value}";
                    fix = $"`sf-mod-check find <record> --full` shows the rows, counted from 0. Name one row that is there, or leave the record out with {BulkEdit.Where}.";
                    return null;
                }
                picked?.Add(its[0]);
                // a male and female pair is a list to find, and two fields to Mutagen
                spot = FieldCompare.IsGendered(value!.GetType()) ? new(value, value.GetType().GetProperty(its[0] == 0 ? "Male" : "Female")!) : new(here, field, value, its[0]);
                value = rows[its[0]];
            }
            if (i == path.Count - 1) return spot;
            if (value == null)
            {
                var kind = spot.Declared;
                if (kind.IsAbstract || kind.IsInterface || kind.GetConstructor(Type.EmptyTypes) == null)
                {
                    why = $"it has no {path[i].Text}{(kind.IsAbstract || kind.IsInterface ? ", which can be of several kinds" : "")}";
                    return null;
                }
                spot.Stored = value = Activator.CreateInstance(kind);
            }
            here = value!;
        }
    }

    /// <summary>The same for a caller that has an advice of its own.</summary>
    public static FieldSpot? Find(object rec, IReadOnlyList<PathPart> path, Func<string, FormKey?> keyOf, out string? why) => Find(rec, path, keyOf, out why, out _);

    /// <summary>Whether a row's part has the value that the path asks for.</summary>
    static bool Fits(object? row, PathPart part, Func<string, FormKey?> keyOf)
    {
        foreach (var name in part.Member!)
        {
            if (row == null || FieldCompare.NestedProperties(row.GetType()).FirstOrDefault(p => p.Name == name) is not { } p) return false;
            row = Misread.Get(p, row);
        }
        return row switch
        {
            null => false,
            IFormLinkGetter link => !link.IsNull && keyOf(part.Value!) == link.FormKey,
            _ => Parse(row.GetType(), part.Value!, row) is { } want && Same(row, want),
        };
    }

    // ---- a value

    /// <summary>What a field of this type is to --set, in words, with an example. Null for one that it can't set.</summary>
    internal static (string What, string Example)? KindOf(Type t) =>
        t == typeof(string) || typeof(ITranslatedStringGetter).IsAssignableFrom(t) || typeof(IAssetLinkGetter).IsAssignableFrom(t) ? ("a text", "New name")
        : typeof(IFormLinkGetter).IsAssignableFrom(t) ? ("a link", "MyMod_Record")
        : t == typeof(bool) ? ("true or false", "true")
        : t.IsEnum ? ("a named value", "1")
        : t == typeof(float) || t == typeof(double) ? ("a number", "2.5")
        : Type.GetTypeCode(t) is >= TypeCode.SByte and <= TypeCode.UInt64 ? ("a whole number", "2")
        : AxesOf(t) is { Length: var n } axes ? ($"{n} numbers", axes[0].ParameterType == typeof(float) ? (n == 2 ? "1.5, 2" : "1.5, 2, 3") : n == 2 ? "1, 2" : "1, 2, 3")
        : t == typeof(Color) ? ("a color: red, green and blue from 0 to 255, and a fourth number for alpha when it has one", "255, 128, 0")
        : t == typeof(Percent) ? ("a share from 0 to 1, or a percentage", "25%")
        : t == typeof(Guid) ? ("a GUID", "01234567-89ab-cdef-0123-456789abcdef")
        : t == typeof(TimeOnly) ? ("a time", "05:30")
        : t == typeof(RecordType) ? ("a code of four letters", "HELO")
        : IsBytes(t) ? ("raw bytes in hex", "01 08 00 00") : null;

    internal static bool IsBytes(Type t) => typeof(IEnumerable<byte>).IsAssignableFrom(t);

    /// <summary>The numbers of a point (P3Float, P2Int16), or null.</summary>
    static ParameterInfo[]? AxesOf(Type t) => t.Namespace == typeof(P3Float).Namespace && Regex.IsMatch(t.Name, "^P[23]")
        ? t.GetConstructors().Select(c => c.GetParameters()).FirstOrDefault(p => p.Length == t.Name[1] - '0' && p.All(x => x.ParameterType.IsPrimitive)) : null;

    /// <summary>The value of this type that a text gives; null when it gives none. Not for a link, and for a named value only as FindWhere reads it.</summary>
    /// <param name="old">what is there now, for a color without alpha</param>
    internal static object? Parse(Type t, string text, object? old = null)
    {
        var trimmed = text.Trim();
        if (t == typeof(string) || typeof(ITranslatedStringGetter).IsAssignableFrom(t) || typeof(IAssetLinkGetter).IsAssignableFrom(t)) return text;
        if (t.IsEnum) return FindWhere.EnumOf(trimmed, t);
        if (t == typeof(bool)) return bool.TryParse(trimmed, out var yes) ? yes : null;
        if (t == typeof(float)) return float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f) ? f : null;
        if (t == typeof(double)) return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;
        if (Type.GetTypeCode(t) is >= TypeCode.SByte and <= TypeCode.UInt64)
            try { return Convert.ChangeType(decimal.Parse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), t, CultureInfo.InvariantCulture); }
            catch (Exception e) when (e is FormatException or OverflowException) { return null; }
        if (AxesOf(t) is { } axes)
        {
            var its = trimmed.Split(',').Zip(axes, (x, a) => Parse(a.ParameterType, x)).ToArray();
            return its.Length == axes.Length && trimmed.Count(c => c == ',') == axes.Length - 1 && its.All(x => x != null) ? Activator.CreateInstance(t, its) : null;
        }
        if (t == typeof(Color))
        {
            // also as find prints one: Color [A=0, R=255, G=128, B=0]
            var its = Regex.Match(trimmed, @"^Color \[A=(\d+), R=(\d+), G=(\d+), B=(\d+)\]\z") is { Success: true } m ? [m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value, m.Groups[1].Value] : trimmed.Split(',', StringSplitOptions.TrimEntries);
            var bytes = its.Select(x => Parse(typeof(byte), x) as byte?).ToList();
            return bytes.Count is 3 or 4 && !bytes.Contains(null) ? Color.FromArgb(bytes.Count == 4 ? bytes[3]!.Value : (old as Color?)?.A ?? 0, bytes[0]!.Value, bytes[1]!.Value, bytes[2]!.Value) : null;
        }
        if (t == typeof(Percent))
            return Parse(typeof(double), trimmed.TrimEnd('%')) is double part && (trimmed.EndsWith('%') ? part / 100 : part) is >= 0 and <= 1 and var share ? new Percent(share) : null;
        if (t == typeof(Guid)) return Guid.TryParse(trimmed, out var id) ? id : null;
        if (t == typeof(TimeOnly)) return TimeOnly.TryParse(trimmed, CultureInfo.InvariantCulture, out var time) ? time : null;
        if (t == typeof(RecordType)) return trimmed.Length == 4 && trimmed.All(char.IsAsciiLetterOrDigit) ? (object)new RecordType(trimmed) : null;
        return IsBytes(t) ? Hex(trimmed) : null;
    }

    /// <summary>Bytes from hex, with or without spaces between them; null when it isn't that.</summary>
    internal static byte[]? Hex(string text)
    {
        var digits = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        return Regex.IsMatch(text, @"^\s*([0-9A-Fa-f]{2}\s*)*\z") ? Convert.FromHexString(digits) : null;
    }

    /// <summary>Whether a value that is there is the one asked for (a link's as its FormKey, a text's as a string, bytes as an array).</summary>
    internal static bool Same(object? a, object b) => (a, b) switch
    {
        (null, _) => false,
        (IFormLinkGetter l, FormKey key) => l.FormKey == key,
        (ITranslatedStringGetter t, string s) => t.String == s,
        (IAssetLinkGetter path, string s) => path.GivenPath == s,
        (IEnumerable<byte> x, IEnumerable<byte> y) => x.SequenceEqual(y),
        (float x, float y) => BitConverter.SingleToInt32Bits(x) == BitConverter.SingleToInt32Bits(y),
        (Percent x, Percent y) => Math.Abs(x.Value - y.Value) <= 1.0 / uint.MaxValue,   // the smallest step that a plugin holds
        _ => a.Equals(b),
    };

    /// <summary>How big a value is that can be stored in steps; null for any other kind.</summary>
    internal static double? Size(object? value) => value switch { float f => f, double d => d, Percent p => p.Value, TimeOnly t => t.Ticks, _ => null };

    /// <summary>A hair more, too little to be another time or share: 0.29 * 100 is less than 29, and that would be cut to 28. A 64-bit number can be another one then.</summary>
    internal static double Hair(double x) => x * (1 + 1e-12);

    /// <summary>Such a value moved, within what its type holds; any other as it is.</summary>
    internal static object Moved(object value, Func<double, double> up) => value switch
    {
        float f => (float)up(f),
        double d => up(d),
        Percent p => new Percent(Math.Min(1, up(p.Value))),
        TimeOnly t => new TimeOnly((long)Math.Min(TimeOnly.MaxValue.Ticks, up(t.Ticks))),
        _ => value,
    };

    /// <summary>Whether two such values can be one step apart. The largest steps are 10 minutes and a hundredth; a number counts as near within a twentieth of it.</summary>
    internal static bool Near(object a, object b) => Math.Abs(Size(a)!.Value - Size(b)!.Value) is var off && (a is TimeOnly ? off < TimeSpan.TicksPerMinute * 10 : a is Percent ? off < 0.01 : off <= Math.Abs(Size(a)!.Value) * 0.05);

    /// <summary>Puts a value in a place, given as the plugin holds it: Mutagen has a few of them as something else (Misread).</summary>
    internal static void Put(FieldSpot spot, object value)
    {
        var t = spot.Declared;
        spot.Stored = value switch
        {
            FormKey key => Activator.CreateInstance((t.Name.Contains("Nullable") ? typeof(FormLinkNullable<>) : typeof(FormLink<>)).MakeGenericType(t.GetGenericArguments()[0]), key),
            string s when typeof(ITranslatedStringGetter).IsAssignableFrom(t) => new TranslatedString(Language.English, s),
            string s when typeof(IAssetLinkGetter).IsAssignableFrom(t) => Activator.CreateInstance(typeof(AssetLink<>).MakeGenericType(t.GetGenericArguments()[0]), s),
            byte[] bytes when t.IsGenericType && !t.IsInterface => Activator.CreateInstance(t, [bytes]),
            // the name of the value is another one, or it is a number. Bits that Misread leaves out stay
            _ when t.IsEnum => Enum.ToObject(t, (value is Enum named ? FindWhere.Bits(named) : Convert.ToUInt64(value, CultureInfo.InvariantCulture))
                | (spot is { Stored: Enum all, Value: Enum seen } ? FindWhere.Bits(all) & ~FindWhere.Bits(seen) : 0)),
            // a number that Mutagen reads as another kind of number
            float f when t == typeof(int) => BitConverter.SingleToInt32Bits(f),
            float f when t == typeof(Percent) => new Percent(BitConverter.SingleToUInt32Bits(f) / (double)uint.MaxValue),
            uint n when t == typeof(Percent) => new Percent(n / (double)uint.MaxValue),
            P2Float p when !Same(spot.As(p), p) => new P2Float(p.X / 4096f, p.Y / 4096f),
            _ => value,
        };
    }
}

/// <summary>--set-raw: new bytes for one stored subrecord, whole.</summary>
sealed class SetBytes : FieldChange
{
    readonly string type;
    readonly int nth;
    readonly byte[] value;

    SetBytes(BulkChange asked, string type, int nth, byte[] value) : base(asked, type, nth == 0 ? type : $"{type}[{nth}]") => (this.type, this.nth, this.value) = (type, nth, value);

    public static SetBytes Read(BulkChange c, string sig, bool overrides)
    {
        var part = c.Path[0];
        var (type, given) = (part.Name.ToUpperInvariant(), SafeText.OneLine(c.Field));
        if (type == "EDID") throw new EditRefusedException($"{c.Option} doesn't change EditorIDs.", "A record is found by it.");
        if (type == "NVNM") throw new EditRefusedException($"{sig}'s {given} is a navmesh, which edit doesn't change.", "Change navmeshes in the Creation Kit.");
        // the plugin of overrides has its own list of masters, so a record's number in the bytes would mean another record there
        if (overrides) throw new EditRefusedException($"{c.Option} and {BulkEdit.Overrides} don't go in one run: the bytes can hold the number of a record, and a plugin of overrides can number its records another way.",
            $"Leave out {BulkEdit.Overrides}, then copy the changed records from the new file into a plugin of overrides with `sf-mod-check copy`.");
        return new(c, type, part.Index ?? 0, FieldSet.Hex(c.Value) ?? throw new EditRefusedException($"{sig}'s {given} is set with bytes in hex, and \"{SafeText.OneLine(c.Value.Trim())}\" isn't that.", $"Write two digits for each byte: {c.Option} {BulkEdit.ExampleOf(c.Option)}."));
    }

    static string Show(byte[] b) => string.Join(" ", b.Take(32).Select(x => x.ToString("X2"))) + (b.Length > 32 ? $" ... ({b.Length} bytes)" : "");

    public override Carried Apply(EditRun run, ChosenRecord rec, List<(string Type, byte[] Data)> fields)
    {
        var places = Enumerable.Range(0, fields.Count).Where(i => fields[i].Type == type).ToList();
        if (nth >= places.Count) return Carried.No(Said.No(places.Count == 0 ? $"the record has no {type}" : $"the record has {places.Count} {type}, counted from 0", $"{Asked.Option} changes a subrecord that is there, by the four letters that the file has for it."));
        var at = places[nth];
        var old = fields[at].Data;
        if (old.AsSpan().SequenceEqual(value)) return Carried.No(Said.Already);
        List<(string Type, byte[] Data)> now = [.. fields];
        now[at] = (type, value);
        try
        {
            var tops = DiffFields.Differ(run.Carry.Read(run.Sig, rec.Head, fields), run.Carry.Read(run.Sig, rec.Head, now)).ToHashSet();
            return new(now, new(Convert.ToHexString(old), Convert.ToHexString(value), $"{Show(old)} -> {Show(value)}"), new HashSet<string>()) { Tops = tops };
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"edit: set-raw: {e}");
            return Carried.No(Said.No("the record can't be read with these bytes", "Check how long the subrecord is and what it holds."));
        }
    }
}
