// The option table (0.36.0; CommandTable.cs) and the reader that takes a command's arguments from it (OptionReader.cs).
using System.Text.RegularExpressions;
using Xunit;

namespace SfModCheck.Tests;

public class CommandTableTests
{
    static readonly CommandSpec Sample = new("sample", "A made-up command.")
    {
        Arguments = [new("input", "The input.", Accepts.File)],
        Options =
        [
            new("--name", "A name.", Accepts.Text) { What = "a name", Example = "Rose" },
            new("--loud", "Say it loudly.", Accepts.Switch),
        ],
    };

    static string[] SrcFiles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "Program.cs"))) dir = dir.Parent;
        Assert.True(dir != null, "src\\Program.cs not found above " + AppContext.BaseDirectory);
        return Directory.GetFiles(Path.Combine(dir.FullName, "src"), "*.cs", SearchOption.TopDirectoryOnly);
    }

    /// <summary>Reads args as the sample command: what was taken, in order, and the problem.</summary>
    static (string Taken, ArgProblem? Problem, bool Help) Read(params string[] args)
    {
        var taken = new List<string>();
        var r = new OptionReader(Sample);
        r.Value("--name", v => { taken.Add("name=" + v); });
        r.Switch("--loud", () => taken.Add("loud"));
        r.Argument(v => { taken.Add("arg=" + v); return v == "bad" ? new ArgProblem("that one is bad") : null; });
        var problem = r.Read(args, out var help);
        return (string.Join(" ", taken), problem, help);
    }

    [Fact]
    public void The_reader_takes_values_switches_and_arguments_in_order()
    {
        var (taken, problem, help) = Read("a.txt", "--name", "-5", "--loud", "b.txt", "--name", "x");
        Assert.Equal("arg=a.txt name=-5 loud arg=b.txt name=x", taken);
        Assert.Null(problem);
        Assert.False(help);
    }

    [Theory]
    [InlineData("--name needs a name after it, for example: --name Rose", "--name")]
    [InlineData("--name needs a name after it, for example: --name Rose", "--name", "--loud")]
    [InlineData("--name needs a name after it (it was given an empty value), for example: --name Rose", "--name", " ")]
    [InlineData("unknown option --nmae", "--nmae", "x")]
    [InlineData("unknown option --NAME", "--NAME", "x")]
    public void A_missing_value_or_unknown_option_is_refused_with_the_usage(string message, params string[] args)
    {
        var (taken, problem, _) = Read(args);
        Assert.Equal(message, problem?.Message);
        Assert.True(problem!.ShowUsage);
        Assert.Equal("", taken);
    }

    [Fact]
    public void Reading_stops_at_the_first_problem_and_at_help()
    {
        var (taken, problem, _) = Read("--loud", "bad", "--nope");
        Assert.Equal("loud arg=bad", taken);
        Assert.Equal("that one is bad", problem?.Message);
        Assert.True(Read("--loud", "-h", "--nope").Help);
        Assert.True(Read("--help").Help);
        Assert.False(Read("--nope", "--help").Help);
    }

    [Fact]
    public void An_option_the_table_or_the_command_leaves_out_stops_the_program()
    {
        var r = new OptionReader(Sample);
        Assert.Contains("--volume isn't in the command table", Assert.Throws<InvalidOperationException>(() => r.Switch("--volume", () => { })).Message);
        Assert.Contains("--loud is a switch", Assert.Throws<InvalidOperationException>(() => r.Value("--loud", _ => { })).Message);
        Assert.Contains("--name takes a value", Assert.Throws<InvalidOperationException>(() => r.Switch("--name", () => { })).Message);
        r.Switch("--loud", () => { });
        r.Argument(_ => null);
        Assert.Contains("--name is in the command table, but the command doesn't read it", Assert.Throws<InvalidOperationException>(() => r.Read([], out _)).Message);
    }

    static readonly CommandSpec Grouped = new("grouped", "A made-up command with a group.")
    {
        Options =
        [
            new("--at", "A place.", Accepts.Group) { What = "a map, then x", Example = "Mars 5", Parts = [new("map", "The map.", Accepts.Text), new("x", "The X position.", Accepts.Number)] },
            new("--one", "One value.", Accepts.Text) { What = "a value", Example = "a" },
            new("--loud", "Say it loudly.", Accepts.Switch),
        ],
    };

    /// <summary>Reads args as the grouped command, whose --at and --one are refused the second time.</summary>
    static (string Taken, ArgProblem? Problem) ReadGrouped(params string[] args)
    {
        var taken = new List<string>();
        bool at = false, one = false;
        var r = new OptionReader(Grouped);
        r.Group("--at", v => { at = true; taken.Add("at=" + string.Join("|", v)); return null; }, new ArgProblem("--at needs two values", "too few"),
            before: () => at ? new ArgProblem("--at twice") : null);
        r.Value("--one", v => { one = true; taken.Add("one=" + v); return null; }, before: () => one ? new ArgProblem("--one twice") : null);
        r.Switch("--loud", () => taken.Add("loud"));
        r.Argument(v => { taken.Add("arg=" + v); return null; });
        var problem = r.Read(args, out _);
        return (string.Join(" ", taken), problem);
    }

    [Fact]
    public void A_group_takes_one_value_for_each_part()
    {
        var (taken, problem) = ReadGrouped("--at", "Mars", "-5", "word", "--loud");
        Assert.Equal("at=Mars|-5 arg=word loud", taken);
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("--at needs a map, then x after it, for example: --at Mars 5", "--at")]
    [InlineData("--at needs a map, then x after it, for example: --at Mars 5", "--at", "--loud")]
    [InlineData("--at needs two values", "--at", "Mars")]
    [InlineData("--at needs two values", "--at", "Mars", "--loud")]
    public void A_group_with_too_few_values_is_refused(string message, params string[] args)
    {
        var (taken, problem) = ReadGrouped(args);
        Assert.Equal(message, problem?.Message);
        Assert.Equal("", taken);
    }

    [Fact]
    public void An_option_can_be_refused_before_its_value_is_read()
    {
        Assert.Equal(("one=a", "--one twice"), (ReadGrouped("--one", "a", "--one").Taken, ReadGrouped("--one", "a", "--one").Problem?.Message));
        Assert.Equal("--at twice", ReadGrouped("--at", "Mars", "5", "--at").Problem?.Message);
    }

    [Fact]
    public void A_group_and_a_single_value_are_not_mixed_up()
    {
        var r = new OptionReader(Grouped);
        Assert.Contains("--at is a group", Assert.Throws<InvalidOperationException>(() => r.Value("--at", _ => { })).Message);
        Assert.Contains("--one isn't a group", Assert.Throws<InvalidOperationException>(() => r.Group("--one", _ => null, new ArgProblem(""))).Message);
    }

    [Fact]
    public void An_option_the_command_refuses_gets_its_own_words()
    {
        var r = new OptionReader(Sample);
        r.Value("--name", _ => { });
        r.Switch("--loud", () => { });
        r.Argument(_ => null);
        r.Refuse(o => new ArgProblem($"sample doesn't take {o}"), "--plugin", "--mo2");
        Assert.Equal("sample doesn't take --mo2", r.Read(["--loud", "--mo2", "x"], out _)?.Message);
        Assert.Equal("unknown option --data", r.Read(["--data"], out _)?.Message);
        Assert.Contains("--loud is in the command table", Assert.Throws<InvalidOperationException>(() => r.Refuse(_ => new ArgProblem(""), "--loud")).Message);
    }

    [Fact]
    public void An_option_can_take_the_next_argument_as_it_is()
    {
        (List<string> Taken, ArgProblem? Problem, bool Help) ReadAsIs(params string[] args)
        {
            var taken = new List<string>();
            var r = new OptionReader(Sample);
            r.AsIs("--name", v => { taken.Add(v); return v == "bad" ? new ArgProblem("that one is bad") : null; }, before: () => taken.Count == 3 ? new ArgProblem("three is enough") : null);
            r.Switch("--loud", () => { });
            r.Argument(_ => null);
            var problem = r.Read(args, out var help);
            return (taken, problem, help);
        }
        var (taken, problem, help) = ReadAsIs("--name", "--loud", "--name", "", "--loud", "--name", "--help");
        Assert.Equal(["--loud", "", "--help"], taken);
        Assert.Null(problem);
        Assert.False(help);
        Assert.Equal("--name needs a name after it, for example: --name Rose", ReadAsIs("--loud", "--name").Problem?.Message);
        Assert.Equal("that one is bad", ReadAsIs("--name", "bad").Problem?.Message);
        Assert.Equal("three is enough", ReadAsIs("--name", "a", "--name", "b", "--name", "c", "--name", "d").Problem?.Message);
        Assert.Contains("--loud is a switch", Assert.Throws<InvalidOperationException>(() => new OptionReader(Sample).AsIs("--loud", _ => null)).Message);
    }

    [Fact]
    public void An_unknown_option_is_printed_on_one_line() => Assert.Equal("unknown option --a\\nb", Read("--a\nb").Problem?.Message);

    [Fact]
    public void Edit_takes_no_option_name_as_the_new_text()
    {
        Assert.All(EditCommand.Spec.Options.Select(o => o.Name).Append("--help"), name =>
        {
            Assert.Null(EditCommand.Parse(["My.esm", "--set-text", "MyMod_Line", "--text", name], out var error, out var help));
            Assert.Contains($"the next argument is the option {name}", error);
            Assert.False(help);
        });
    }

    [Theory]
    [InlineData("--out")]
    [InlineData("--force")]
    [InlineData("--max-size")]
    public void Ba2_list_says_which_options_are_extracts(string option)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit("ba2", "list", "My.ba2", option, "3");
        Assert.Equal(2, code);
        Assert.Contains($"{option} is for ba2 extract; ba2 list only reads the archive.", stderr);
        Assert.Contains("RESULT: CANNOT CHECK", stdout);
        Assert.NotNull(Ba2Command.ExtractSpec.Option(option));
        Assert.Null(Ba2Command.ListSpec.Option(option));
    }

    // The rules a list must follow beyond its schema (the command list page, "What a tool must test").
    [Fact]
    public void Every_command_in_the_table_is_well_formed()
    {
        Assert.Equal(CommandTable.All.Length, CommandTable.All.Select(c => c.Name).Distinct().Count());
        foreach (var c in CommandTable.All)
        {
            Assert.True(c.Summary != "" && !c.Summary.Contains('\n'), c.Name);
            Assert.True(c.Returns.Length > 0 && c.ExitCodes.Length > 0, c.Name);
            Assert.Equal(c.ExitCodes.Length, c.ExitCodes.Select(e => e.Code).Distinct().Count());
            var all = c.Arguments.Concat(c.Options).ToList();
            var names = all.Select(p => p.Name).ToHashSet();
            Assert.Equal(all.Count, names.Count);
            Assert.All(c.Options, o => Assert.Matches(@"^--[a-z][a-z0-9-]*\z", o.Name));
            Assert.All(c.Arguments, o => Assert.Matches(@"^[a-z][a-z0-9-]*\z", o.Name));
            foreach (var p in all)
            {
                var at = $"{c.Name} {p.Name}";
                Assert.True(p.Help != "" && p.Accepts.Length > 0, at);
                Assert.True(p.Accepts.Length == 1 || !p.Accepts.Any(t => t is Accepts.Switch or Accepts.Group), at);
                Assert.True(p.Accepts.Contains(Accepts.Choice) == (p.Choices.Length > 0), at);
                Assert.True(p.Accepts.Contains(Accepts.Group) == (p.Parts.Length > 0), at);
                Assert.True(!p.IsSwitch || p.Default == null && !p.Repeatable && !p.Output, at);
                Assert.All(p.Needs.Concat(p.Excludes).Concat(p.BelongsTo != null ? [p.BelongsTo] : []), n => Assert.True(names.Contains(n) && n != p.Name, $"{at}: {n}"));
            }
            Assert.All(c.OneOf.SelectMany(g => g).Concat(c.Returns.SelectMany(r => r.With)).Concat(c.Returns.Select(r => r.Where).Where(w => w != "stdout")),
                n => Assert.True(names.Contains(n), $"{c.Name}: {n}"));
            if (c.WritesTo != null) Assert.True(c.Option(c.WritesTo)?.Output, $"{c.Name}: {c.WritesTo}");
            if (c.Preview != null) Assert.True(c.Option(c.Preview.Option)?.IsSwitch, $"{c.Name}: {c.Preview.Option}");
            Assert.DoesNotContain(c.Arguments.SkipWhile(p => p.Required), p => p.Required);
            Assert.DoesNotContain(c.Arguments.SkipLast(1), p => p.Repeatable);
        }
    }

    [Fact]
    public void No_source_file_reads_an_option_by_hand()
    {
        var files = SrcFiles();
        Assert.Contains(files, f => Path.GetFileName(f) == "Program.cs");
        Assert.All(files, f => Assert.DoesNotMatch(new Regex(@"case\s+""--"), File.ReadAllText(f)));
    }

    [Fact]
    public void Checks_arguments_reach_its_options()
    {
        Assert.Null(CheckCli.Parse(["--data", "D", "--masters-dir", "M1", "My.esm", "--masters-dir", "M2", "--max", "7", "--ini", "a.ini", "--ini", "b.ini",
            "--language", "de", "--editorid-prefix", "Bej", "--no-hints", "--no-assets", "--quiet", "--verbose", "--log", "log.txt"], out var c));
        Assert.Equal("My.esm", c.Plugin);
        Assert.True(c is { DataGiven: true, Quiet: true, Verbose: true, Hints: false, Help: false, LogFile: "log.txt" });
        var o = c.Options;
        Assert.Equal("D", o.DataDir);
        Assert.Equal(["M1", "M2"], o.MastersDirs);
        Assert.Equal(["a.ini", "b.ini"], o.Inis);
        Assert.True(o is { MaxPerCheck: 7, Language: "de", EditorIdPrefix: "Bej", NoAssets: true });
    }

    [Fact]
    public void Checks_defaults_are_the_ones_in_the_table()
    {
        Assert.Null(CheckCli.Parse(["My.esm"], out var c));
        Assert.Equal(CheckCli.Spec.Option("--max")!.Default, c.Options.MaxPerCheck.ToString());
        Assert.Equal(CheckCli.Spec.Option("--language")!.Default, c.Options.Language);
        Assert.True(c is { DataGiven: false, Quiet: false, Verbose: false, Hints: true, LogFile: null });
    }

    [Fact]
    public void The_moved_commands_say_their_real_defaults()
    {
        Assert.Equal($"{CellCommand.DefaultMax}", CellCommand.Spec.Option("--max")!.Default);
        Assert.Equal($"{LinesCommand.DefaultMax}", LinesCommand.Spec.Option("--max")!.Default);
        Assert.Equal($"{ScenesCommand.DefaultMax}", ScenesCommand.Spec.Option("--max")!.Default);
        Assert.Equal($"{SummaryCommand.DefaultMax}", SummaryCommand.Spec.Option("--max")!.Default);
        Assert.Equal($"{FlagsCommand.DefaultMax}", FlagsCommand.Spec.Option("--max")!.Default);
        Assert.Equal($"{SpecCheckCommand.DefaultMax}", SpecCheckCommand.Spec.Option("--max")!.Default);
        Assert.Equal($"{TextCommand.DefaultMax}", TextCommand.Spec.Option("--max")!.Default);
        Assert.Equal($"{ForbiddenTextCommand.DefaultMax}", ForbiddenTextCommand.Spec.Option("--max")!.Default);
        Assert.Equal($"{OverridesCommand.DefaultMax}", OverridesCommand.Spec.Option("--max")!.Default);
        Assert.Contains($"the limit is {FindCommand.DefaultMax}", FindCommand.Spec.Option("--max")!.Help);
        Assert.Contains($"that limit is {ListOdds.DefaultMax}", FindCommand.Spec.Option("--max")!.Help);
        Assert.Contains($"the limit there is {DiffCommand.DefaultMax}", DiffCommand.Spec.Option("--max")!.Help);
        Assert.Equal(PatchCommand.DefaultName, PatchCommand.Spec.Option("--name")!.Default);
        Assert.Equal(new ReleaseOptions().Profile, ReleaseCommand.Spec.Option("--profile")!.Default);
        Assert.Equal($"{Ba2Find.DefaultMax}", Ba2Find.Spec.Option("--max")!.Default);
        Assert.Equal($"{AssetUse.DefaultMax}", AssetUseCommand.Spec.Option("--max")!.Default);
        Assert.Equal($"{Ba2Command.DefaultMaxBytes / 1_000_000_000}", Ba2Command.ExtractSpec.Option("--max-size")!.Default);
        Assert.Equal(EditCommand.Spec.Option("--response")!.Default, $"{EditCommand.Parse(["My.esm", "--set-text", "MyMod_Line", "--text", "x"], out _, out _)!.Plan.Texts[0].Response}");
    }

    [Fact]
    public void Triage_and_diff_take_the_file_types_the_table_names()
    {
        Assert.All(TriageCommand.InputExtensions, e => Assert.NotNull(TriageCommand.KindOf("MyMod" + e)));
        Assert.Equal(Enum.GetValues<TriageInputKind>().Where(k => k != TriageInputKind.Folder), TriageCommand.InputExtensions.Select(e => TriageCommand.KindOf("MyMod" + e)!.Value).Distinct().Order());
    }

    [Theory]   // 0.36.0: gap and patch check left this out while they read their own options
    [InlineData("gap")]
    [InlineData("patch", "check")]
    public void An_empty_value_is_named_as_empty(params string[] command)
    {
        var (code, _, stderr) = ExeTests.RunSplit([.. command, "My.esm", "--log", ""]);
        Assert.Equal(2, code);
        Assert.Contains("--log needs a file name after it (it was given an empty value), for example: --log sf-mod-check-log.txt", stderr);
    }

    [Fact]
    public void The_where_examples_in_the_table_are_filters_find_can_read()
    {
        var examples = Regex.Matches(FindCommand.Spec.Option("--where")!.Help, "\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(2, examples.Count);
        Assert.All(examples, e => Assert.True(FindWhere.Parse(e, out var why) != null, $"{e}: {why}"));
    }

    [Fact]
    public void A_command_on_the_table_takes_the_load_order_options()
    {
        using var input = new LoadOrderInput(allowPlugin: true, ArchiveInput.Use.PluginsOnly, "sample");
        var r = new OptionReader(new CommandSpec("sample", "A made-up command.") { Options = LoadOrderInput.Options(allowPlugin: true, ArchiveInput.Use.PluginsOnly) });
        input.Register(r);
        r.Argument(_ => null);
        Assert.Null(r.Read(["--plugin", "My.esm", "--masters-dir", "A", "--masters-dir", "B"], out _));
        Assert.Equal("My.esm", input.Plugin);
        Assert.Equal(["A", "B"], input.MastersDirs);
        Assert.Contains("--plugin was given twice", r.Read(["--plugin", "Two.esm"], out _)?.Message);
    }

    [Fact]
    public void Load_order_options_follow_what_the_command_takes()
    {
        Assert.Equal(["--plugins", "--mo2", "--profile", "--vortex-loadorder", "--vortex-modlist", "--vortex-staging", "--data", "--extra-data"], LoadOrderInput.Options().Select(o => o.Name));
        var find = LoadOrderInput.Options(allowPlugin: true, ArchiveInput.Use.PluginsOnly).ToDictionary(o => o.Name);
        Assert.Equal(10, find.Count);
        Assert.Equal([Accepts.Plugin, Accepts.Archive], find["--plugin"].Accepts);
        Assert.Equal([Accepts.Folder, Accepts.Archive], find["--extra-data"].Accepts);
        Assert.False(find["--plugin"].Repeatable);
        Assert.True(LoadOrderInput.Options(allowPlugin: true, manyPlugins: true).Single(o => o.Name == "--plugin").Repeatable);

        using var conflict = new LoadOrderInput(command: "conflict");
        int i = 0;
        Assert.Null(conflict.TryOption(["--plugin", "My.esm"], ref i, ""));
        Assert.Equal(0, i);
        Assert.True(conflict.TryOption(["--plugins", "p.txt"], ref i, ""));
        Assert.Equal(1, i);
        Assert.Equal("p.txt", conflict.PluginsTxt);
    }
}
