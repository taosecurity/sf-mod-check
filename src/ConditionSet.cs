// The parts of a condition for `edit --set` (0.42.0). `find --full` prints a condition as one line, so its parts have no names of their own there:
//   Conditions[2].Function=GetStageDone   First   Second   Third   Value   Operator   RunOn   Reference   Or
// They change in Mutagen's copy of the record, as every other field does (Carry.cs). A condition's function says what its parameters are, so another
// function can need new ones: a parameter of another kind must be set by a later option of the same run. The same goes for RunOn.
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Activator = System.Activator;

namespace SfModCheck;

/// <summary>--set for one part of a condition, and --clear for a parameter that is a record.</summary>
sealed class SetCondition : FieldChange
{
    const string First = "First", Second = "Second", Third = "Third", RunOn = "RunOn", Reference = "Reference";
    static readonly string[] Parts = ["Function", First, Second, Third, "Value", "Operator", RunOn, Reference, "Or"];
    static readonly string Names = $"A condition's parts are {string.Join(", ", Parts)}, for example {BulkEdit.Set} \"Conditions[0].Value=1\".";

    /// <summary>The operators as find prints them, each at the number of its CompareOperator.</summary>
    static readonly string[] Signs = ["==", "!=", ">", ">=", "<", "<="];

    readonly string condition, part;

    SetCondition(BulkChange asked, string top, string condition, string part) : base(asked, top, $"{condition}.{part}") => (this.condition, this.part) = (condition, part);

    /// <summary>The option as a change of one part of a condition; null when its path leads to something else.</summary>
    public static SetCondition? Read(BulkChange c, string sig)
    {
        var (parts, rec) = (c.Path, FindWhere.Types.Value[sig].Class);
        for (int i = 1; i <= parts.Count; i++)
        {
            if (FieldPath.Of(string.Join(".", parts.Take(i).Select(p => p.Text)), rec, sig, c.Option, out _) is not { } path) return null;
            if (!FieldPath.TypesAt(rec, path).Any(t => typeof(IConditionGetter).IsAssignableFrom(FieldPath.IsListType(t) ? FieldPath.EntryType(t) : t))) continue;
            if (c.Option == ListRows.Clear && i == parts.Count) return null;   // the whole condition or list: ListRows
            var condition = string.Join(".", path.Select(p => p.Text));
            if (path.Find(p => p is { List: true, Picks: false }) is { } list)
                throw new EditRefusedException($"{sig}'s {condition} is a list of conditions, and {c.Option} changes one part of one of them.", $"Say which one, counted from 0 as `sf-mod-check find <record> --full` prints them: {list.Shown}[0]. {Names}");
            var asked = string.Join(".", parts.Skip(i).Select(p => p.Text));
            if (c.Option == ListRows.Clear && !asked.Equals(First, StringComparison.OrdinalIgnoreCase) && !asked.Equals(Second, StringComparison.OrdinalIgnoreCase))
                throw new EditRefusedException($"{c.Option} empties a condition's {First} or {Second}, and no other part of it.", $"Give another part its new value with {BulkEdit.Set}.");
            return Array.Find(Parts, p => p.Equals(asked, StringComparison.OrdinalIgnoreCase)) is { } part ? new(c, path[0].Name, condition, part)
                : throw new EditRefusedException($"{sig}'s {condition} is a condition, {(asked.Length == 0 ? $"and {c.Option} changes one part of it" : $"which has no part \"{SafeText.OneLine(asked)}\"")}.", Names);
        }
        return null;
    }

    // ---- the record that the option names. Only the condition says whether it takes one, so it is looked up when the condition is read

    (FormKey Key, string Sig, string? EditorId, uint Number)? target;

    bool Clears => Asked.Option == ListRows.Clear;

    /// <param name="link">the type of the link that takes it, and the part and field that hold the link</param>
    FormKey Target(EditRun run, Type? link, object? holder = null, string member = "")
    {
        if (Clears) return FormKey.Null;
        var its = target ??= run.Target(Asked.Value.Trim(), Asked.Option);
        if (link != null) BulkEdit.RefuseWrongType(run.Sig, link, holder == null ? "" : LinkFields.NameOf(holder.GetType(), member), Shown, its.Sig, TargetShown);
        return its.Key;
    }

    string TargetShown => target is { } t ? $"{(t.EditorId is { } name ? SafeText.OneLine(name) + " " : "")}[{SafeText.OneLine(t.Key.ToString())}]" : "none";
    public override IEnumerable<FormKey> Named => target is { } t ? [t.Key] : [];
    public override BulkChange ByFormKey => target is { } t ? Asked with { Value = t.Key.ToString() } : Asked;

    // ---- the change

    /// <summary>Whether a later option of the run gives another part of the same condition its value.</summary>
    bool Later(EditRun run, string other) =>
        run.Asked.SkipWhile(c => !ReferenceEquals(c, Asked)).Any(c => c.Option is BulkEdit.Set or ListRows.Clear && c.Field.Equals($"{condition}.{other}", StringComparison.OrdinalIgnoreCase));

    static Said Put(string? old, string now, Action put, string? shown = null)
    {
        if (old == now) return Said.Already;
        put();
        return new(old, now, $"{old ?? "none"} -> {shown ?? now}");
    }

    Said PutLink(FormKey old, FormKey now, Action put)
    {
        if (old == now) return Said.Already;
        put();
        return new(old.IsNull ? null : old.ToString(), Clears ? null : now.ToString(), $"{(old.IsNull ? "none" : Key(old))} -> {TargetShown}");
    }

    static string Key(FormKey key) => $"[{SafeText.OneLine(key.ToString())}]";

    T Read<T>(string sig, string what, string example) => FieldSet.Parse(typeof(T), Asked.Value) is T value ? value
        : throw new EditRefusedException($"{sig}'s {Shown} is {what}, and \"{SafeText.OneLine(Asked.Value.Trim())}\" isn't one it can hold.", $"Write it like this: {Asked.Option} \"{Shown}={example}\".");

    protected override Said Make(EditRun run, ChosenRecord rec, IMajorRecord copy)
    {
        string? fix = null;
        if (FieldPath.Of(condition, copy.GetType(), run.Sig, Asked.Option, out var why) is not { } path
            || FieldSet.Find(copy, path, name => run.Target(name, Asked.Option).Key, out why, out fix) is not { } spot) return Said.No(why!, fix);
        var its = (Condition)spot.Stored!;
        var data = its.Data;
        switch (part)
        {
            case "Function": return SetFunction(run, its);
            case First or Second: return SetParameter(run, rec, data);
            case RunOn: return SetRunOn(run, data);
            case Third when HiddenNumbers.ThirdIsLink((uint)data.RunOnType):
                var word = Target(run, typeof(IKeywordGetter));
                return PutLink(KeyOf(run, data.Unknown3), word, () => data.Unknown3 = Number);
            case Third:
                var third = Read<int>(run.Sig, "a whole number", "3");
                return Put(BulkEdit.Plain(data.Unknown3), BulkEdit.Plain(third), () => data.Unknown3 = third);
            case "Value" when its is ConditionGlobal global:
                var to = Target(run, typeof(IGlobalGetter), global, nameof(global.ComparisonValue));
                return PutLink(global.ComparisonValue.FormKey, to, () => global.ComparisonValue.SetTo(to));
            case "Value":
                var number = (ConditionFloat)its;
                var value = Read<float>(run.Sig, "a number here (a condition can't change from a number to a global)", "1");
                return Put(BulkEdit.Plain(number.ComparisonValue), BulkEdit.Plain(value), () => number.ComparisonValue = value);
            case "Operator":
                var sign = Asked.Value.Trim();
                if (Array.IndexOf(Signs, sign) < 0) throw new EditRefusedException($"{run.Sig}'s {Shown} is one of {string.Join(" ", Signs)}, and \"{SafeText.OneLine(sign)}\" isn't.", $"Write it like this: {Asked.Option} \"{Shown}=>=\".");
                return Put(Signs.ElementAtOrDefault((int)its.CompareOperator), sign, () => its.CompareOperator = (CompareOperator)Array.IndexOf(Signs, sign));
            case Reference:
                if (data.RunOnType != Condition.RunOnType.Reference) return Said.No($"the condition runs on {On(data.RunOnType)}, where a reference counts for nothing", $"Give {Asked.Option} \"{condition}.{RunOn}={Reference}\" before it, in the same run.");
                var on = Target(run, typeof(IPlacedGetter), data, nameof(data.Reference));
                return PutLink(data.Reference.FormKey, on, () => data.Reference.SetTo(on));
            default:
                var or = Read<bool>(run.Sig, "true or false", "true");
                return Put(BulkEdit.Plain(its.Flags.HasFlag(Condition.Flag.OR)), BulkEdit.Plain(or), () => its.Flags = or ? its.Flags | Condition.Flag.OR : its.Flags & ~Condition.Flag.OR);
        }
    }

    /// <summary>The number that the plugin gives the record that the option names, for a link that Mutagen has as a number.</summary>
    int Number => unchecked((int)(target?.Number ?? 0));
    static FormKey KeyOf(EditRun run, int number) => number == 0 ? FormKey.Null : PluginEdit.KeyFor(run.Ids, unchecked((uint)number));

    // ---- what it runs on

    /// <summary>The name of a Run On value, or its number: Mutagen has some of them one too high (Misread).</summary>
    static string On(Condition.RunOnType value) => BulkEdit.Plain(Misread.Value(null, nameof(ConditionData.RunOnType), value)!);
    static readonly Condition.RunOnType[] RunOns = [.. Enumerable.Range(0, 13).Select(n => (Condition.RunOnType)n)];

    Said SetRunOn(EditRun run, ConditionData data)
    {
        var text = Asked.Value.Trim();
        if (RunOns.Where(r => On(r).Equals(text, StringComparison.OrdinalIgnoreCase) || r.ToString("D") == text).Select(r => (Condition.RunOnType?)r).FirstOrDefault() is not { } now)
            throw new EditRefusedException($"{run.Sig}'s {Shown} has no value \"{SafeText.OneLine(text)}\".", $"Give a number or a name: {string.Join(", ", RunOns.Where(r => On(r) != r.ToString("D")).Select(r => $"{On(r)} ({r:D})"))}.");
        var old = data.RunOnType;
        if (old == now) return Said.Already;
        var third = now is Condition.RunOnType.QuestAlias or Condition.RunOnType.PackageData or Condition.RunOnType.EventData;
        if (now == Condition.RunOnType.Reference ? !Later(run, Reference) : third && !Later(run, Third))
            return Said.No($"a condition that runs on {On(now)} must also say which one", $"Give {Asked.Option} \"{condition}.{(third ? $"{Third}=<number>" : $"{Reference}=<placed object>")}\" after it, in the same run.");
        return Put(On(old), On(now), () =>
        {
            data.RunOnType = now;
            data.Unknown3 = third || HiddenNumbers.ThirdIsLink((uint)now) ? 0 : -1;   // as the game's own conditions have it
            data.Reference.SetTo(FormKey.Null);
        });
    }

    // ---- the function and its parameters

    static PropertyInfo? Slot(ConditionData data, string which) => which == Second ? data.GetType().GetProperty("SecondParameter")
        : data.GetType().GetProperty("FirstParameter") ?? data.GetType().GetProperty(nameof(GetIsVoiceTypeConditionData.VoiceTypeOrList));

    static Condition.Function FunctionOf(ConditionData data) => ((IConditionDataGetter)data).Function;

    /// <summary>Whether Mutagen has a parameter as a number that is a record.</summary>
    static bool IsRawLink(ConditionData data, string which) => which == First && HiddenNumbers.FirstIsLink((int)FunctionOf(data));

    static bool IsLinkOrIndex(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IFormLinkOrIndex<>);

    Said SetFunction(EditRun run, Condition its)
    {
        var text = Asked.Value.Trim();
        if (!Enum.TryParse<Condition.Function>(text, ignoreCase: true, out var function) || !function.ToString().Equals(text, StringComparison.OrdinalIgnoreCase))
        {
            var near = Enum.GetNames<Condition.Function>().Where(n => text.Length > 2 && n.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(8).ToList();
            throw new EditRefusedException($"{run.Sig}'s {Shown} is a condition function, and \"{SafeText.OneLine(text)}\" isn't one.", near.Count > 0 ? $"These have it in their name: {string.Join(", ", near)}." : $"Write it like this: {Asked.Option} \"{Shown}=GetStageDone\".");
        }
        var old = its.Data;
        if (FunctionOf(old) == function) return Said.Already;
        if (typeof(Condition).Assembly.GetType($"{typeof(Condition).Namespace}.{function}ConditionData") is not { } type) return Said.No($"sf-mod-check doesn't know what {function} takes");
        var made = (ConditionData)Activator.CreateInstance(type)!;
        (made.RunOnType, made.Unknown3) = (old.RunOnType, old.Unknown3);
        made.Reference.SetTo(old.Reference.FormKey);
        var kept = new List<(PropertyInfo From, PropertyInfo To)>();
        var zero = new List<string>();
        foreach (var which in new[] { First, Second })
        {
            if (Slot(made, which) is not { } to) return Said.No($"{function} has parameters that edit can't set");
            if (Slot(old, which) is { } from && from.PropertyType == to.PropertyType) kept.Add((from, to));
            else if (to.PropertyType == typeof(int)) zero.Add(which);   // many functions don't use it, and nothing says which
            else if (!Later(run, which)) return Said.No($"{function} takes another kind of {which} than {FunctionOf(old)}", $"Give {Asked.Option} \"{condition}.{which}=<value>\" after it, in the same run{(to.PropertyType == typeof(string) ? "" : $", or {ListRows.Clear} \"{condition}.{which}\" for none")}.");
        }
        if (kept.Any(k => IsLinkOrIndex(k.To.PropertyType))) (made.UseAliases, made.UsePackageData) = (old.UseAliases, old.UsePackageData);
        foreach (var (from, to) in kept)
            if (IsLinkOrIndex(to.PropertyType)) PutSlot(made, to, KeyIn(old, from), IndexIn(old, from));
            else to.SetValue(made, from.GetValue(old));
        var before = Line(its);
        its.Data = made;
        return new(FunctionOf(old).ToString(), function.ToString(), $"{before} -> {Line(its)}{(zero.Count > 0 ? $" ({string.Join(" and ", zero)} {(zero.Count > 1 ? "are" : "is")} 0 now)" : "")}");
    }

    static string Line(Condition c) => SafeText.OneLine(FindCommand.ConditionText(c, l => Key(l.FormKey)));

    static object? LinkIn(ConditionData data, PropertyInfo slot, string member) => slot.GetValue(data) is { } both ? slot.PropertyType.GetInterfaces().Append(slot.PropertyType).Select(i => i.GetProperty(member)).First(p => p != null)!.GetValue(both) : null;
    static bool ByIndex(ConditionData data) => data.UseAliases || data.UsePackageData;
    static FormKey? KeyIn(ConditionData data, PropertyInfo slot) => ByIndex(data) ? null : (LinkIn(data, slot, "Link") as IFormLinkGetter)?.FormKeyNullable;
    static uint? IndexIn(ConditionData data, PropertyInfo slot) => ByIndex(data) ? LinkIn(data, slot, "Index") as uint? : null;

    static void PutSlot(ConditionData data, PropertyInfo slot, FormKey? key, uint? index) =>
        slot.SetValue(data, Activator.CreateInstance(typeof(FormLinkOrIndex<>).MakeGenericType(slot.PropertyType.GetGenericArguments()), data, index is { } n ? n : key ?? FormKey.Null));

    Said SetParameter(EditRun run, ChosenRecord rec, ConditionData data)
    {
        if (Slot(data, part) is not { } slot) return Said.No($"edit can't set the parameters of {FunctionOf(data)}");
        var type = slot.PropertyType;
        if (IsRawLink(data, part))
        {
            var record = Target(run, null);
            return PutLink(KeyOf(run, unchecked((int)Convert.ToInt64(slot.GetValue(data), CultureInfo.InvariantCulture))), record, () => slot.SetValue(data, type.IsEnum ? Enum.ToObject(type, Number) : Number));
        }
        if (IsLinkOrIndex(type)) return SetLinkOrIndex(run, rec, data, slot);
        if (typeof(IFormLinkGetter).IsAssignableFrom(type))
        {
            var record = Target(run, type.GetGenericArguments()[0], data, slot.Name);
            return PutLink(((IFormLinkGetter)slot.GetValue(data)!).FormKey, record, () => slot.SetValue(data, Activator.CreateInstance(typeof(FormLink<>).MakeGenericType(type.GetGenericArguments()), record)));
        }
        if (Clears) return Said.No($"it is no record in {FunctionOf(data)}", $"Give it a value with {BulkEdit.Set}.");
        // Mutagen writes this text in Windows-1252 only, with another letter or a ? for one that isn't in there
        if (type == typeof(string) && !TextImport.Fits(Asked.Value))
            throw new EditRefusedException($"{run.Sig}'s {Shown} is a text that sf-mod-check can only store in Windows-1252, and \"{SafeText.OneLine(Asked.Value.Trim())}\" has letters that Windows-1252 doesn't have.", "Give a text without those letters.");
        var old = slot.GetValue(data);
        var now = type.IsEnum ? BulkEdit.Named(run.Sig, Asked, Shown, type) : type == typeof(string) ? Asked.Value : type == typeof(float) ? Read<float>(run.Sig, "a number", "2.5") : (object)Read<int>(run.Sig, "a whole number", "2");
        return Put(old == null ? null : BulkEdit.Plain(old), BulkEdit.Plain(now), () => slot.SetValue(data, now), BulkEdit.Text(now));
    }

    /// <summary>A parameter that is a record, or the number of a quest's alias or of a package's data. The condition says once for both parameters which of them it is.</summary>
    Said SetLinkOrIndex(EditRun run, ChosenRecord rec, ConditionData data, PropertyInfo slot)
    {
        var text = Asked.Value.Trim();
        var index = Regex.Match(text, @"^(?<alias>alias|package data) (?<n>[0-9]{1,9})\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var (alias, package) = (index.Success && index.Groups["alias"].Length == 5, index.Success && index.Groups["alias"].Length > 5);
        uint? number = index.Success ? uint.Parse(index.Groups["n"].Value, CultureInfo.InvariantCulture) : null;
        var key = index.Success ? (FormKey?)null : Target(run, slot.PropertyType.GetGenericArguments()[0], data, slot.Name);
        string Now(PropertyInfo p) => FindCommand.ParamText(p.GetValue(data), l => Key(l.FormKey))!.Value.Text;
        string Place(string which) => $"{rec.Key} {condition}.{which}";
        var old = run.Were.Remove(Place(part), out var was) ? was : Now(slot);
        if ((data.UseAliases, data.UsePackageData) != (alias, package))
        {
            var other = part == First ? Second : First;
            var beside = Slot(data, other) is { } b && IsLinkOrIndex(b.PropertyType) ? b : null;
            if (beside != null && (ByIndex(data) || KeyIn(data, beside) is { IsNull: false }) && !Later(run, other))
                return Said.No($"its {other} is {Now(beside)}, and a condition says once for both whether they are records or numbers of aliases", $"Give {Asked.Option} \"{condition}.{other}=<value>\" after it, in the same run.");
            if (beside != null) run.Were.TryAdd(Place(other), Now(beside));   // from here on it reads as a number of the other kind
            (data.UseAliases, data.UsePackageData) = (alias, package);
        }
        else if (key is { } same ? KeyIn(data, slot) == same : IndexIn(data, slot) == number) return Said.Already;
        PutSlot(data, slot, key, number);
        return new(old, Clears ? null : key?.ToString() ?? Now(slot), $"{old} -> {(key == null ? Now(slot) : TargetShown)}");
    }
}
