// Reads one command's arguments from its CommandSpec (CommandTable.cs, 0.36.0). The command says what to do with each
// declared option; the reader walks the command line, takes the values, and words the errors every command shares. An
// option that is declared but not handled, or handled but not declared, stops the program, so the table and the code
// can't drift apart.
namespace SfModCheck;

/// <summary>Why an argument was refused: the message, the reason for the RESULT line (null = the command's usual "bad
/// arguments"), and whether the usage text follows the message.</summary>
public sealed record ArgProblem(string Message, string? Why = null, bool ShowUsage = false)
{
    public void Print(string usage)
    {
        Console.Error.WriteLine(Message);
        if (ShowUsage) Console.Error.WriteLine(usage);
    }

    /// <summary>The refusal of an option or a command that is on the command table before it works.</summary>
    public static ArgProblem NotBuilt(string name) => new($"{name} isn't built yet. It is planned for the next version of sf-mod-check.", $"{name} isn't built yet");
}

public sealed class OptionReader(CommandSpec spec)
{
    /// <summary>What to do with an option's values. Before runs first and can refuse the option before its value is read;
    /// TooFew is the problem when a group has fewer values than its parts; AsIs takes any next argument.</summary>
    sealed record Taker(Func<string[], ArgProblem?> Take, Func<ArgProblem?>? Before = null, ArgProblem? TooFew = null, bool AsIs = false);

    readonly Dictionary<string, Taker> values = new(StringComparer.Ordinal);
    readonly Dictionary<string, Action> switches = new(StringComparer.Ordinal);
    readonly Dictionary<string, Func<string, ArgProblem>> refusals = new(StringComparer.Ordinal);
    Func<string, ArgProblem?>? argument;

    /// <summary>What to do with an option's value: null when it is taken, or why it isn't. <paramref name="before"/> can
    /// refuse the option before its value is read (an option given twice).</summary>
    public void Value(string name, Func<string, ArgProblem?> take, Func<ArgProblem?>? before = null) => AddValue(name, take, before, asIs: false);

    /// <summary>An option that takes the next argument as it is, even when it starts with dashes or is empty (edit --text).
    /// Its value is missing only at the end of the command line.</summary>
    public void AsIs(string name, Func<string, ArgProblem?> take, Func<ArgProblem?>? before = null) => AddValue(name, take, before, asIs: true);

    void AddValue(string name, Func<string, ArgProblem?> take, Func<ArgProblem?>? before, bool asIs)
    {
        if (Declared(name).IsSwitch) throw new InvalidOperationException($"{spec.Name}: {name} is a switch in the command table");
        if (Declared(name).Parts.Length > 0) throw new InvalidOperationException($"{spec.Name}: {name} is a group in the command table");
        values.Add(name, new(v => take(v[0]), before, AsIs: asIs));
    }

    /// <summary>An option whose every value is taken.</summary>
    public void Value(string name, Action<string> take) => Value(name, v => { take(v); return null; });

    /// <summary>What to do with the values of a group, one for each of its parts. <paramref name="tooFew"/> is the problem
    /// when the command line ends, or another option follows, before the last part.</summary>
    public void Group(string name, Func<string[], ArgProblem?> take, ArgProblem tooFew, Func<ArgProblem?>? before = null)
    {
        if (Declared(name).Parts.Length == 0) throw new InvalidOperationException($"{spec.Name}: {name} isn't a group in the command table");
        values.Add(name, new(take, before, tooFew));
    }

    public void Switch(string name, Action set)
    {
        if (!Declared(name).IsSwitch) throw new InvalidOperationException($"{spec.Name}: {name} takes a value in the command table");
        switches.Add(name, set);
    }

    /// <summary>Options the command doesn't take but refuses in its own words (summary --plugins). They aren't in the
    /// table.</summary>
    public void Refuse(Func<string, ArgProblem> why, params string[] names)
    {
        foreach (var name in names)
        {
            if (spec.Option(name) != null) throw new InvalidOperationException($"{spec.Name}: {name} is in the command table, so it can't be refused");
            refusals.Add(name, why);
        }
    }

    /// <summary>What to do with each word that isn't an option. Every command needs it: one without arguments refuses the
    /// word in its own terms.</summary>
    public void Argument(Func<string, ArgProblem?> take) => argument = take;

    Param Declared(string name) => spec.Option(name) ?? throw new InvalidOperationException($"{spec.Name}: {name} isn't in the command table");

    /// <summary>Reads the arguments from left to right. Stops at the first problem, which it returns, or at -h or --help
    /// (help is then true); null without help when every argument was taken.</summary>
    public ArgProblem? Read(string[] a, out bool help)
    {
        help = false;
        foreach (var o in spec.Options.Where(o => !o.NotBuilt))
            if (!values.ContainsKey(o.Name) && !switches.ContainsKey(o.Name))
                throw new InvalidOperationException($"{spec.Name}: {o.Name} is in the command table, but the command doesn't read it");
        if (argument == null) throw new InvalidOperationException($"{spec.Name}: the command doesn't say what it does with an argument");
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] is "-h" or "--help") { help = true; return null; }
            if (switches.TryGetValue(a[i], out var set)) { set(); continue; }
            ArgProblem? problem;
            if (spec.Option(a[i])?.NotBuilt == true) return ArgProblem.NotBuilt(a[i]);
            if (values.TryGetValue(a[i], out var take))
                problem = take.Before?.Invoke() ?? TakeAll(a, ref i, Declared(a[i]), take);
            else if (refusals.TryGetValue(a[i], out var refuse)) problem = refuse(a[i]);
            else if (a[i].StartsWith("--")) problem = new($"unknown option {SafeText.OneLine(a[i])}", ShowUsage: true);
            else problem = argument(a[i]);
            if (problem != null) return problem;
        }
        return null;
    }

    static ArgProblem? TakeAll(string[] a, ref int i, Param o, Taker t)
    {
        if (t.AsIs) return i + 1 < a.Length ? t.Take([a[++i]]) : Missing(a, i, o);
        if (TakeValue(a, ref i) is not { } first) return Missing(a, i, o);
        var all = new List<string> { first };
        while (all.Count < o.Parts.Length && i + 1 < a.Length && !a[i + 1].StartsWith("--")) all.Add(a[++i]);
        return all.Count < o.Parts.Length ? t.TooFew : t.Take([.. all]);
    }

    /// <summary>The value after option a[i] (and moves i past it), or null when it is missing: at the end, before another
    /// option, or when it is empty ("" from a script, or a variable that wasn't set; 0.5.0).</summary>
    public static string? TakeValue(string[] a, ref int i) =>
        i + 1 < a.Length && !a[i + 1].StartsWith("--") && a[i + 1].Trim().Length > 0 ? a[++i] : null;

    /// <summary>The problem with option a[i] when TakeValue found no value.</summary>
    public static ArgProblem Missing(string[] a, int i, Param o) => new(
        $"{o.Name} needs {o.What} after it{(i + 1 < a.Length && a[i + 1].Trim().Length == 0 ? " (it was given an empty value)" : "")}, for example: {o.Name} {o.Example}",
        ShowUsage: true);
}
