// `edit --set "<field>*=<number>"`, also /=, += and -= (0.43.0): the new value is worked out from the one that a record has, and --round, --min and --max
// say what to do with the result. SetField then sets it, so what --set refuses is refused here too. A record without the field is left out and counted.
using System.Globalization;
using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;

namespace SfModCheck;

sealed class ValueMath : FieldChange
{
    public const string Round = "--round", Min = "--min", Max = "--max";
    /// <summary>The signs that can stand before the = of --set.</summary>
    internal const string Signs = "*/+-";
    internal const string Example = "\"Value*=1.2\"";

    /// <summary>The refusal of a value of --min or --max that is no number, or null.</summary>
    internal static string? NotANumber(string option, string text) =>
        Number(text) != null ? null : $"{option} needs a number, written with a point, for example {option} 2.5, not \"{SafeText.OneLine(text)}\".";

    static double? Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    readonly string sig, by;
    bool stepped;

    /// <summary>The chosen records that don't have the field.</summary>
    public HashSet<FormKey> Without { get; } = [];

    /// <summary>What the report says under the changes.</summary>
    public IEnumerable<string> Notes(int chosen)
    {
        if (Without.Count is > 0 and var n) yield return $"{FormIdChange.Many(n)} of the {FormIdChange.Many(chosen)} {sig} record{(chosen == 1 ? "" : "s")} chosen {(n == 1 ? "doesn't have" : "don't have")} {Shown}, so {(n == 1 ? "it was" : "they were")} left as {(n == 1 ? "it is" : "they are")}.";
        if (stepped) yield return $"{sig}'s {Shown} is stored in steps, and where a result is between two of them the record gets the nearest one. Each change above shows what the record holds.";
    }

    ValueMath(BulkChange asked, FieldChange set, string sig) : base(asked, set.Top, set.Shown) => (this.sig, by) = (sig, asked.Value.Trim());

    /// <summary>The change for one such option. Throws EditRefusedException when the field holds no number, or the number is none.</summary>
    public static ValueMath Read(BulkChange c, string sig)
    {
        var (given, plain) = ($"{c.Option} \"{SafeText.OneLine(c.Field)}{c.Sign}={SafeText.OneLine(c.Value.Trim())}\"", $"Give the new value itself: {c.Option} \"{SafeText.OneLine(c.Field)}=<value>\".");
        if (Number(c.Value) is not { } n) throw new EditRefusedException($"{given} needs a number after the =.", $"Write it with a point, for example {c.Option} \"{SafeText.OneLine(c.Field)}{c.Sign}=1.5\".");
        if (c.Sign == '/' && n == 0) throw new EditRefusedException($"{given} would divide by 0.", "Give another number.");
        if (c is { Min: { } low, Max: { } high } && Number(low) > Number(high)) throw new EditRefusedException($"{Min} {low} is higher than {Max} {high}.", "Give the lower number to " + Min + ".");
        var value = c with { Sign = null, Value = "1" };
        if (c.Path is [{ Picks: false } flags] && flags.Name.Equals(nameof(IMajorRecordGetter.MajorRecordFlagsRaw), StringComparison.OrdinalIgnoreCase)) HeaderFlags.Read(value, sig, $"{sig}'s {nameof(IMajorRecordGetter.MajorRecordFlagsRaw)}", false);   // says which options change them
        if (SetPacked.Read(value, sig) != null) throw new EditRefusedException($"{given}: {c.Field} is in a block of packed data, where a value can't be worked out from the old one yet.", plain);
        if (SetCondition.Read(value, sig) != null) throw new EditRefusedException($"{given}: {c.Field} is a part of a condition, where a value can't be worked out from the old one yet.", plain);
        var set = SetField.Read(value, sig);
        var rec = FindWhere.Types.Value[sig].Class;
        // the kinds of game settings and of object mods have their own classes, so those are looked at in each record
        if (sig is not ("GMST" or "OMOD") && FieldPath.Of(c.Field, rec, sig, c.Option, out _) is { } path && FieldPath.TypesAt(rec, path) is var types && !types.Any(t => IsNumber(FieldPath.Bare(t)) || t == typeof(object)))
            throw new EditRefusedException($"{given}: {sig}'s {set.Shown} is {FindWhere.Kind(types[0])} and no number.",
                FindWhere.Kind(types[0]) == "a group of fields" ? "Name the part that holds the number. `sf-mod-check find <record> --full` shows the parts." : plain);
        return new(c, set, sig);
    }

    /// <summary>Whether a field of this type holds only whole numbers.</summary>
    internal static bool IsWhole(Type t) => !t.IsEnum && Type.GetTypeCode(t) is >= TypeCode.SByte and <= TypeCode.UInt64;

    static bool IsNumber(Type t) => t == typeof(Percent) || !t.IsEnum && Type.GetTypeCode(t) is >= TypeCode.SByte and <= TypeCode.Double;

    public override Carried Apply(EditRun run, ChosenRecord rec, List<(string Type, byte[] Data)> fields)
    {
        if (Held(run, rec, fields, out var refusal) is not { } old)
        {
            if (refusal != null) return Carried.No(refusal);
            Without.Add(rec.Key);
            return Carried.No(Said.Already);
        }
        var type = old.GetType();
        var unit = old is Percent ? "%" : "";   // a share is counted in percent, as `find` shows it
        var was = BulkEdit.Plain(old).TrimEnd('%');
        if (!IsNumber(type)) return Carried.No(Said.No($"it holds {BulkEdit.Text(old)} there, which is no number", $"Leave the record out with {BulkEdit.Where}."));
        if (Number(was) == null) return Carried.No(Said.No($"it holds {was}, which nothing can be worked out from", $"Leave the record out with {BulkEdit.Where}."));
        var result = Result(was);
        var sum = $"{was}{unit} {Asked.Sign} {by} {(Asked.Round == null ? "is" : $"with {Round} {Asked.Round} is")} {result}{unit}";
        var size = double.Parse(result, CultureInfo.InvariantCulture);
        if (IsWhole(type) && size != Math.Truncate(size))
            return Carried.No(Said.No($"{sum}, and it holds whole numbers", Asked.Round == null ? $"Add {Round} nearest, {Round} down or {Round} up after that {Asked.Option}." : $"Give {Min} and {Max} a whole number."));
        if (FieldSet.Parse(type, result + unit) == null)
            return Carried.No(Said.No($"{sum}, which is too {(size > 0 ? "large" : "small")} for it", $"{Limits(type)}Keep the result in that range with {Min} or {Max} after that {Asked.Option}, or leave the record out with {BulkEdit.Where}."));
        var its = SetField.Read(Asked with { Sign = null, Value = result + unit }, sig).Apply(run, rec, fields);
        if (its.Said.Note == null) return its;
        stepped = true;
        return its with { Said = its.Said with { Note = null } };
    }

    static string Limits(Type type) => type == typeof(Percent) ? "It holds 0% to 100%. " : $"It holds numbers from {Convert.ToString(type.GetField("MinValue")!.GetValue(null), CultureInfo.InvariantCulture)} to {Convert.ToString(type.GetField("MaxValue")!.GetValue(null), CultureInfo.InvariantCulture)}. ";

    /// <summary>The value that the record has; null without a refusal when it hasn't got the field.</summary>
    object? Held(EditRun run, ChosenRecord rec, List<(string Type, byte[] Data)> fields, out Said? refusal)
    {
        refusal = null;
        IMajorRecord copy;
        try { copy = run.Carry.Read(run.Sig, rec.Head, fields); }
        catch (Exception e) when (Fatal.Recoverable(e)) { refusal = Said.No("Mutagen can't read the record"); return null; }
        if (FieldPath.Of(Asked.Field, copy.GetType(), run.Sig, Asked.Option, out _) is not { } path) return null;   // another kind of setting or object mod
        // one part after the other: Find would make a group of fields on the way that the record hasn't got
        object? value = null;
        for (int i = 1; i <= path.Count; i++)
        {
            var spot = FieldSet.Find(copy, path.Take(i).ToList(), name => FormKey.TryFactory(name, out var key) ? key : run.Target(name, Asked.Option).Key, out var why, out var fix);
            if (spot == null && why!.Contains(" rows of ")) refusal = Said.No(why, fix);   // several rows fit, and a row that isn't there is no field
            if ((value = spot?.Value) == null) return null;
        }
        return value;
    }

    /// <summary>The result as text, worked out with the digits that `find` shows, so that 0.1 * 3 is 0.3.</summary>
    string Result(string old)
    {
        var (min, max) = (Asked.Min, Asked.Max);
        if (Exact(old) is { } a && Exact(by) is { } b && (min == null || Exact(min) != null) && (max == null || Exact(max) != null))
            try
            {
                var x = Sum(a, b);
                if (Math.Abs(x) >= 1e-12m || a == 0 || b == 0 || Asked.Sign is '+' or '-')   // a smaller one has lost digits
                {
                    x = Rounded(x);
                    return Plain(Exact(min) is { } low && x < low ? low : Exact(max) is { } high && x > high ? high : x);
                }
            }
            catch (OverflowException) { }
        var y = Rounded(Sum(Number(old)!.Value, Number(by)!.Value));
        var text = min != null && y < Number(min) ? min : max != null && y > Number(max) ? max : y.ToString(CultureInfo.InvariantCulture);
        return Exact(text) is { } its ? Plain(its) : text;   // 1000 for --max 1e3
    }

    static string Plain(decimal x) => x == 0 ? "0" : x.ToString("0.############################", CultureInfo.InvariantCulture);   // and not -0

    T Sum<T>(T a, T b) where T : IFloatingPoint<T> => Asked.Sign switch { '*' => a * b, '/' => a / b, '+' => a + b, _ => a - b };
    T Rounded<T>(T x) where T : IFloatingPoint<T> => Asked.Round switch { "nearest" => T.Round(x, MidpointRounding.AwayFromZero), "down" => T.Floor(x), "up" => T.Ceiling(x), _ => x };

    /// <summary>A number in full as a decimal; null when that type can't hold all of it.</summary>
    internal static decimal? Exact(string? text) =>
        decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && double.Parse(x.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) == Number(text) ? x : null;
}
