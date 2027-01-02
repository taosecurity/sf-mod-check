// Every command that the program prints as advice is one that it takes (0.44.0): hints, refusals, notes, reports and RESULT lines. The bug hunts
// checked this by hand until then. SourceTexts reads the texts from src, and this file finds the commands in them:
//   in backticks    `sf-mod-check find <record> --full`, `edit --set-light`, and `--clear SharedDialog`, which goes on with the command before it
//   in a sentence   "for example: sf-mod-check new MyMod.esm" or "for example: --max 20", up to the first word that is no part of a command
// A command with an argument (a plugin, a record) is a whole one: the program itself reads its words, with --help behind them, so that
// it takes each word and then stops. Without an argument it is only named, and its options have to be on the command table.
// edit, check, clean and copy are read here, by the parser that the program uses; The_program_reads_a_command_as_its_parser_does starts
// the program for one command of each.
// The lines of a fix plan are run by FixPlanTests, the command lines of README.md and AGENTS.md are read by Documents.cs.
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace SfModCheck.Tests;

public class AdvisedCommandTests(ITestOutputHelper output)
{
    static readonly string Names = string.Join("|", CommandTable.All.Select(c => c.Name).OrderByDescending(n => n.Length).Select(Regex.Escape));

    /// <summary>A command as a text has it, without sf-mod-check.</summary>
    /// <param name="Before">of a text that starts with an option: the command it goes on with</param>
    sealed record Advice(string Words, string? Before = null);

    static List<Advice> In(string text)
    {
        var found = new List<Advice>();
        string? last = null;
        foreach (var line in text.Split('\n').Where(l => !l.Contains("usage: ") && !Regex.IsMatch(l, @"\[(--|<|\.\.\.)")))
        {
            foreach (Match m in Regex.Matches(line, $"(?i)example:? sf-mod-check (?!({Names})(?![\\w-])|ba2 {SourceTexts.Unknown})(?<no>[a-z]\\S*)")) found.Add(new(m.Groups["no"].Value));
            foreach (Match m in Regex.Matches(line, "(?i)for example:? (?=--[a-z])")) found.Add(new(CommandPart(line[(m.Index + m.Length)..])));
            foreach (Match m in Regex.Matches(line, $"`(?<code>[^`]+)`|(?<![\\w`\\\\/-])sf-mod-check (?<plain>({Names})(?![\\w-]).*)"))
            {
                if (m.Groups["plain"].Success)
                {
                    foreach (Match one in Regex.Matches(line, $"(?<![\\w`\\\\/-])sf-mod-check (?=({Names})(?![\\w-]))"))
                        if (line[..one.Index].Count(c => c == '`') % 2 == 0) found.Add(new(last = CommandPart(line[(one.Index + one.Length)..])));
                    break;
                }
                var code = m.Groups["code"].Value.Trim();
                if (code.StartsWith("--")) found.Add(new(code, last));
                else if (Regex.Match(code, $"^(?<tool>sf-mod-check )?(?<words>({Names})(?= |$).*)") is { Success: true } c && (c.Groups["tool"].Success || code.Contains(" --"))) found.Add(new(last = c.Groups["words"].Value));
                else if (Regex.IsMatch(code, "^sf-mod-check [a-z]")) found.Add(new(code[13..]));
            }
        }
        return found;
    }

    /// <summary>The words of a sentence that are a command's: its name, options and their values, and what looks like a file, a record or a placeholder.</summary>
    static string CommandPart(string text)
    {
        var name = Regex.Match(text, $"^({Names})(?![\\w-])").Value;
        var (words, values) = (name, 0);   // values: how many the last option still takes
        foreach (Match m in Regex.Matches(text[name.Length..], """\G *((?:"[^"]*"|<[^<>]*>|[^\s"<])+)"""))
        {
            var word = m.Groups[1].Value;
            var bare = Regex.Replace(word, $"[.,;:)]+({SourceTexts.Unknown})*$", "");
            var part = bare.StartsWith("--") || values > 0 || Regex.IsMatch(bare, @"^[""<]|[\\_]|\.(esm|esp|esl|ba2|zip|txt|json)$");
            if (!part || bare.Length == 0 || bare[0] == '(') break;
            words += " " + bare;
            if (bare != word) break;
            values = !bare.StartsWith("--") ? values - 1 : CommandTable.All.Where(c => name.Length == 0 || c.Name == name).Select(c => c.Option(bare)).FirstOrDefault(o => o != null) is { IsSwitch: false } o ? Math.Max(1, o.Parts.Length) : 0;
        }
        return words.Trim();
    }

    /// <summary>A command with something in the place of each &lt;placeholder&gt;.</summary>
    static string Filled(string words)
    {
        words = words.Replace("<old>=<new>", "Old_=New_").Replace("<FormKey>", "000801:Mod.esm").Replace("<new ID>", "000900").Replace("<type>", "MISC").Replace("<field>", "Name").Replace("<list>", "Keywords");
        words = words.Replace($"[{SourceTexts.Unknown}]", "[1]").Replace($"{NewRecord.Option} \"{SourceTexts.Unknown}=", $"{NewRecord.Option} \"MESG=");
        return Regex.Replace(words, "<([^<>]*)>", m => Regex.IsMatch(m.Groups[1].Value, @"number|\b(row|n)\b|radius|^[xyz]$|value") ? "1" : Regex.IsMatch(m.Groups[1].Value, "language|code") ? "en" : Regex.IsMatch(m.Groups[1].Value, "plugin|master|new file|another file") ? "Any_1.esm" : SourceTexts.Unknown);
    }

    /// <summary>The words that are no option and no option's value.</summary>
    static List<string> Arguments(CommandSpec spec, List<string> rest)
    {
        var found = new List<string>();
        for (var i = 0; i < rest.Count; i++)
            if (spec.Option(rest[i]) is { } o) i += o.IsSwitch ? 0 : Math.Max(1, o.Parts.Length);
            else if (!rest[i].StartsWith("--")) found.Add(rest[i]);
        return found;
    }

    /// <summary>Why the program wouldn't take this command; null when it would.</summary>
    static string? Problem(Advice a)
    {
        if (Recipe.Words(Filled(a.Words)) is not { Count: > 0 } words) return "a quote mark isn't closed, or there is no command";
        if (!words[0].StartsWith("--")) return Problem(words);
        // options on their own go on with the command before them, on the same records; else one of the commands that have them must take them
        var options = words.Where(w => w.StartsWith("--") && w != "--help").ToList();
        if (options.FirstOrDefault(w => CommandTable.All.All(c => c.Option(w) == null)) is { } none) return $"no command has {none}";
        var before = a.Before == null ? null : Recipe.Words(Filled(a.Before));
        var of = CommandTable.All.Where(c => options.All(w => c.Option(w) != null)).ToList();
        if (before != null && Spec(before) is { } its && of.Contains(its)) of = [its];
        if (words.Count == 1) return null;
        if (of.Count == 0) return $"no command has all of {string.Join(" ", options)}";
        string? why = null;
        foreach (var spec in of)
        {
            List<string> all = [.. spec.Name.Split(' ')];
            if (spec == EditCommand.Spec)
            {
                all.AddRange(["Any_1.esm", "--out", "New.esm"]);
                if (options.Any(w => BulkEdit.Options.Contains(w) || w is TableImport.Option or RemoveChosen.Option or BulkEdit.Where) && !options.Contains(BulkEdit.Type)) all.AddRange([BulkEdit.Type, before == null ? "MISC" : At(before, BulkEdit.Type) ?? "MISC"]);
            }
            if ((why = Problem([.. all, .. words])) == null) return null;
        }
        return why;
    }

    static string? Problem(List<string> all)
    {
        if (Spec(all) is not { } spec) return $"{all[0]} isn't a command";
        var rest = all[spec.Name.Split(' ').Length..];
        if (rest.FirstOrDefault(w => w.StartsWith("--") && w != "--help" && spec.Option(w) == null) is { } wrong) return $"{spec.Name} has no {wrong}";
        if (rest.Count > 0 && spec.Option(rest[^1]) is { IsSwitch: false }) rest.RemoveAt(rest.Count - 1);   // only named, without a value
        if (rest.Count == 0 || rest[0] == "--help") return null;
        for (var i = 1; i < rest.Count; i++)
            if (rest[i] == SourceTexts.Unknown && spec.Option(rest[i - 1])?.Choices is { Length: > 0 } choices) rest[i] = choices[0].Value;
        all = [.. spec.Name.Split(' '), .. rest];
        var its = Arguments(spec, rest);
        // words that are known only when the program runs can be options too ("copy {plugin} --out <new plugin> {the records}")
        if (its.Count > spec.Arguments.Length && its[^1] == SourceTexts.Unknown && !spec.Arguments.Any(p => p.Repeatable)) return null;
        if (its.Count > 0)
        {
            if (spec.Options.FirstOrDefault(o => o.Required && o.BelongsTo == null && !rest.Contains(o.Name)) is { } must) return $"{spec.Name} needs {must.Name}";
            if (spec.OneOf.FirstOrDefault(g => !g.Any(n => n[0] != '-' || rest.Contains(n))) is { } one) return $"{spec.Name} needs {string.Join(" or ", one)}";
            if (rest.Select(spec.Option).FirstOrDefault(o => o?.Needs.Length > 0 && !o.Needs.Any(n => n[0] != '-' || rest.Contains(n))) is { } lacks) return $"{lacks.Name} needs {string.Join(" or ", lacks.Needs)}";
            if (Parsers.TryGetValue(spec.Name, out var parse) && parse([.. rest]) is { } refused) return refused;   // in full, without --help
        }
        if (rest.Select(spec.Option).FirstOrDefault(o => o?.Excludes.Any(rest.Contains) == true) is { } not) return $"{not.Name} doesn't go with {string.Join(" or ", not.Excludes.Where(rest.Contains))}";
        return NotRead(spec, all);
    }

    /// <summary>The parsers that the program has for a command, each with what it says against the words; null when it takes them.</summary>
    static readonly Dictionary<string, Func<string[], string?>> Parsers = new()
    {
        ["edit"] = words => EditCommand.Parse(words, out var error, out _) == null ? error : null,
        ["check"] = words => CheckCli.LineProblem(words, out var given) is { } why && !given.Help ? why : null,
        ["clean"] = words => CleanCommand.Parse(words, out var error, out _) == null ? error : null,
        ["copy"] = words => CopyCommand.Parse(words).Error,
    };

    /// <summary>Why a word or a value of this command isn't taken, with --help behind it so that nothing runs; null when each is. A file doesn't have to be there.</summary>
    static string? NotRead(CommandSpec spec, List<string> all)
    {
        var why = Parsers.TryGetValue(spec.Name, out var parse) ? parse([.. all[spec.Name.Split(' ').Length..], "--help"])
            : read.GetOrAdd(string.Join("\n", all), _ => ExeTests.RunSplit([.. all, "--help"]) is { Code: not 0 } run ? run.Stderr : null);
        return why?.Contains("no such file") == false ? why.Split('\n')[0].Trim() : null;
    }

    static readonly ConcurrentDictionary<string, string?> read = new();

    static CommandSpec? Spec(List<string> words) => CommandTable.All.Where(c => words.Take(c.Name.Split(' ').Length).SequenceEqual(c.Name.Split(' '))).MaxBy(c => c.Name.Length);

    static string? At(List<string> words, string option) => words.IndexOf(option) is var i and >= 0 && i + 1 < words.Count ? words[i + 1] : null;

    [Fact]
    public void The_program_takes_every_command_it_advises()
    {
        var advised = SourceTexts.All().SelectMany(t => In(t.Said).Select(a => (At: $"{t.File} line {t.Line}", Advice: a))).DistinctBy(x => x.Advice).ToList();
        var problems = new ConcurrentBag<string>();
        Parallel.ForEach(advised, new ParallelOptions { MaxDegreeOfParallelism = 6 }, x =>
        {
            if (Problem(x.Advice) is { } why) problems.Add($"{x.At}: {x.Advice.Words}\n    {why}{(x.Advice.Before is { } b && x.Advice.Words.StartsWith("--") ? $" (after {b})" : "")}");
        });
        foreach (var x in advised) output.WriteLine($"{x.At}: {x.Advice.Words}");
        output.WriteLine($"{advised.Count} commands, {read.Count} read by the program");
        Assert.True(problems.IsEmpty, $"{problems.Count} of {advised.Count} advised commands aren't taken:\n{string.Join("\n", problems.Order(StringComparer.Ordinal))}");
        Assert.True(advised.Count > 100, $"only {advised.Count} commands found");   // a change to the reading that finds nothing
    }

    /// <summary>"--max needs a number after it, for example: --max 20": each option takes the value that its message gives.</summary>
    [Fact]
    public void Every_option_takes_the_value_in_its_example()
    {
        var problems = new ConcurrentBag<string>();
        Parallel.ForEach(CommandTable.All.SelectMany(c => c.Options.Where(o => !o.IsSwitch && !o.NotBuilt && o.Example != "<value>").Select(o => (Command: c, Option: o))), new ParallelOptions { MaxDegreeOfParallelism = 6 }, x =>
        {
            var first = x.Option.BelongsTo switch { null => "", BulkEdit.Set => $"{BulkEdit.Set} Value*=1.2 ", var of => $"{of} {x.Command.Option(of)!.Example} " };
            var words = Recipe.Words(Filled($"{x.Command.Name} {first}{(first.Contains(x.Option.Name + " ") ? "" : $"{x.Option.Name} {x.Option.Example}")}"))!;
            if (NotRead(x.Command, words) is { } why) problems.Add($"{string.Join(" ", words)}\n    {why}");
        });
        Assert.True(problems.IsEmpty, string.Join("\n", problems.Order(StringComparer.Ordinal)));
    }

    /// <summary>The commands that the tests above read with a parser: the program takes what the parser takes, and refuses what it refuses in the same words.</summary>
    [Theory]
    [InlineData("edit Any_1.esm --out New.esm --set-light", "--bogus")]
    [InlineData("check Any_1.esm --max 20", "--bogus")]
    [InlineData("clean Any_1.esm --preview", "--bogus")]
    [InlineData("copy Any_1.esm --out New.esm --record 000801:Mod.esm", "--bogus")]
    public void The_program_reads_a_command_as_its_parser_does(string taken, string wrong)
    {
        string[] words = taken.Split(' ');
        Assert.Null(Parsers[words[0]](words[1..]));
        var run = ExeTests.RunSplit([.. words, "--help"]);
        Assert.True(run.Code == 0, run.Stderr);
        var refused = ExeTests.RunSplit([.. words, wrong, "--help"]);
        Assert.Equal((2, Parsers[words[0]]([.. words[1..], wrong, "--help"])), (refused.Code, refused.Stderr.Split('\n')[0].Trim()));
    }
}
