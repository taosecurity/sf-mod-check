// check's place in the command table, and its command line read from there (0.36.0; until then Program.cs read the
// options by hand).
namespace SfModCheck;

/// <summary>check's arguments: the options the checks read, and what the command itself does with the output.</summary>
public sealed class CheckArgs
{
    /// <summary>The plugins as given, then those of --plugins-from (0.44.0).</summary>
    public readonly List<string> Plugins = [];
    public string? PluginsFrom;
    /// <summary>The first plugin, or null when none was given.</summary>
    public string? Plugin => Plugins.Count > 0 ? Plugins[0] : null;
    /// <summary>The run is one of a list, with a heading for each plugin and one RESULT line for all.</summary>
    public bool IsList => PluginsFrom != null || Plugins.Count > 1;
    public readonly Options Options = new() { Plugin = "" };
    public bool DataGiven, Quiet, Verbose, Help, Hints = true;
    public string? LogFile;
}

public static class CheckCli
{
    const string FixPlanOption = "--fix-plan";

    /// <summary>The help text of check. The first page of the whole tool is CommandsCommand.FirstPage (0.42.0).</summary>
    public const string Usage =
        "usage: sf-mod-check check <plugin>... [--data <Data folder>] [--masters-dir <folder>]... [--max <lines per check>] [--quiet] [--no-hints]\n" +
        "                          [--no-assets] [--ini <file>]... [--language <code>] [--verbose] [--log <file>]\n" +
        "                          [--editorid-prefix <prefix> [--editorid-exceptions <file>]] [--fix-plan <new file>]\n" +
        "                          [--plugins-from <file>]\n" +
        "  Checks a plugin's structure, FormIDs, links, conditions, scenes, perks, leveled lists and assets. It prints each\n" +
        "  finding, a hint for each kind of finding, and one RESULT line. It changes nothing. Several plugins are checked one\n" +
        "  after the other, faster than in runs of their own: each has a heading, and one more RESULT line for all comes last.\n" +
        "  --data                 the game's Data folder (default: Steam's usual folder, or the plugin's own folder when that\n" +
        "                         holds Starfield.esm and Steam's doesn't)\n" +
        "  --masters-dir          look for masters here first (default: the plugin's own folder), then in the Data folder\n" +
        "  --max                  the most lines printed for each check (default 100). The counts in the RESULT line are\n" +
        "                         always complete\n" +
        "  --no-hints             leave out the HINT lines\n" +
        "  --no-assets            skip the check for missing scripts, models, materials, textures and sounds\n" +
        "  --ini                  also read this INI's [Archive] lists for the archives the game loads\n" +
        "  --language             the voice language whose archives count: en (default), de, fr, es, it, ja, pl, ptbr or zhhans\n" +
        "  --editorid-prefix      report every new record whose EditorID doesn't start with this prefix\n" +
        "  --editorid-exceptions  a text file of EditorIDs that keep a name without the prefix\n" +
        "  --fix-plan             also write the fixes for what was found into this new file, as a recipe that the recipe\n" +
        "                         command runs. A fix that needs your decision has a blank to fill in\n" +
        "  --plugins-from         also check the plugins that this text file names, one path on each line. Blank lines and # lines\n" +
        "                         are left out. A relative path counts from the folder you are in\n" +
        "  --quiet                leave out the tool's name and version line and the summary line\n" +
        "  --verbose              also print the log to stderr\n" +
        "  --log                  write that log to a file, for a bug report\n" +
        "Exit 0 = no errors (there can be warnings), 1 = errors, 2 = could not run. Of several plugins: the worst of theirs.";

    public static readonly CommandSpec Spec = new("check", "Check one or more plugins for errors.")
    {
        Help = "Checks a plugin's structure, FormIDs, links, conditions, scenes, perks, leveled lists and assets, and prints each finding with a hint. It changes nothing. " +
               "With --fix-plan it also writes a recipe of the fixes, which the recipe command runs.",
        Arguments = [new("plugin", "The plugin to check. Repeat it for more.", Accepts.Plugin) { Repeatable = true }],
        Options =
        [
            CommonOptions.Data with { Help = "The game's Data folder. Without it, Steam's usual folder is used, or the plugin's own folder when that holds Starfield.esm and Steam's doesn't." },
            CommonOptions.MastersDir with { Help = "A folder to look for masters in before the Data folder. Without it, the plugin's own folder is searched first." },
            new("--max", "The most lines printed for each check. The counts in the RESULT line are always complete.", Accepts.Integer)
                { What = "a number", Example = "20", Minimum = 0, Default = "100" },
            new("--no-hints", "Leave out the HINT lines.", Accepts.Switch),
            new("--no-assets", "Skip the check for missing scripts, models, materials, textures and sounds.", Accepts.Switch),
            CommonOptions.Ini,
            CommonOptions.Language,
            new("--editorid-prefix", "Report every new record whose EditorID doesn't start with this prefix.", Accepts.Text)
                { What = "the prefix every new record's EditorID starts with" },
            new("--editorid-exceptions", "A text file of EditorIDs that keep a name without the prefix.", Accepts.File)
                { What = "a text file of EditorIDs that keep their names", Needs = ["--editorid-prefix"] },
            new(FixPlanOption, "Also write the fixes for what was found into this new file, as a recipe that the recipe command runs. A fix that needs your decision has a blank to fill in.", Accepts.File)
                { What = "a new text file", Example = "MyMod-fixes.txt", ValueName = "new file", Output = true, Excludes = [CommonOptions.PluginsFrom.Name] },
            CommonOptions.PluginsFrom,
            CommonOptions.Quiet with { Help = "Leave out the tool's name and version line and the summary line." },
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        OneOf = [["plugin", CommonOptions.PluginsFrom.Name]],
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Text, FixPlanOption) { With = [FixPlanOption] }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "No plugin has errors. There can be warnings."),
            new(1, ExitResult.Attention, "A plugin has errors."),
            new(2, ExitResult.Failed, "It could not run, or one of several plugins could not be checked."),
        ],
    };

    /// <summary>Reads check's arguments into c. Returns the first problem, or null when they can be used (or when help was
    /// asked for, c.Help). A missing plugin is left to the caller.</summary>
    /// <param name="only">the one plugin of a list that this run is about, in place of every plugin named (0.44.0)</param>
    public static ArgProblem? Parse(string[] a, out CheckArgs c, string? only = null)
    {
        var args = c = new CheckArgs();
        var o = args.Options;
        var reader = new OptionReader(Spec);
        reader.Value("--data", v => { o.DataDir = v; args.DataGiven = true; });
        reader.Value("--masters-dir", o.MastersDirs.Add);
        reader.Value("--max", v =>
        {
            if (!int.TryParse(v, out var max) || max < 0) return new($"--max needs a whole number of lines (0 or more), not \"{v}\", for example: --max 20");
            o.MaxPerCheck = max;
            return null;
        });
        reader.Value("--log", v => { args.LogFile = v; });
        reader.Switch("--verbose", () => args.Verbose = true);
        reader.Switch("--quiet", () => args.Quiet = true);
        reader.Switch("--no-hints", () => args.Hints = false);
        reader.Switch("--no-assets", () => o.NoAssets = true);
        reader.Value("--ini", o.Inis.Add);
        reader.Value("--language", v =>
        {
            if (v.Length is < 2 or > 6 || !v.All(char.IsAsciiLetter))   // 6: zhhans (code review 2026-11-18)
                return new($"--language needs a voice language code as in the archive names (en, de, fr, es, it, ja, pl, ptbr, zhhans), not \"{v}\"");
            o.Language = v;
            return null;
        });
        reader.Value("--editorid-prefix", v =>   // 0.31.0 (EditorIdPrefix.cs)
        {
            if (EditorIdPrefix.BadPrefix(v) is { } bad) return new(bad);
            o.EditorIdPrefix = v;
            return null;
        });
        reader.Value("--editorid-exceptions", v =>
        {
            if (EditorIdPrefix.Read(v, out var error) is not { } exceptions) return new(error!);
            o.EditorIdExceptions = exceptions;
            return null;
        });
        string? planFile = null;
        reader.Value(FixPlanOption, v =>
        {
            if (planFile != null) return new($"give {FixPlanOption} once.");
            planFile = v;
            return null;
        });
        reader.Argument(v =>
        {
            if (v.Trim().Length == 0)
                return new("the plugin name is empty: give the path of the .esm to check, for example: " +
                           "sf-mod-check check \"C:\\Program Files (x86)\\Steam\\steamapps\\common\\Starfield\\Data\\MyMod.esm\"");
            args.Plugins.Add(v);
            return null;
        });
        PluginList.Option(reader, () => args.PluginsFrom, v => args.PluginsFrom = v);
        if (reader.Read(a, out args.Help) is { } problem) return problem;
        if (!args.Help && o.EditorIdExceptions != null && o.EditorIdPrefix == null)
            return new("--editorid-exceptions works only with --editorid-prefix (it lists the records that keep a name without the prefix); add --editorid-prefix <prefix> or leave it out");
        if (args.Help) return null;
        if (only != null) { args.Plugins.Clear(); args.Plugins.Add(only); args.PluginsFrom = null; }
        if (args.PluginsFrom != null)
        {
            if (PluginList.Read(args.PluginsFrom, out var error) is not { } more) return new(error!, PluginList.CantUse);
            args.Plugins.AddRange(more);
        }
        if (planFile == null || args.Plugin == null) return null;
        if (args.IsList) return new($"{FixPlanOption} writes the plan of one plugin. Check that plugin in a run of its own.");
        const string example = "MyMod-fixes.txt";
        if ((OutGuard.Problem(planFile, FixPlanOption, "a fix plan", example) ?? (args.LogFile == null ? null : OutGuard.Same(planFile, FixPlanOption, args.LogFile, "the log", example))) is { } bad) return new(bad.Message);
        var full = Path.GetFullPath(planFile);
        if (File.Exists(full)) return new($"{FixPlanOption} {SafeText.OneLine(full)} exists already, and a plan is never written over a file. Give a new file name, or move the old file away first.");
        if (!Directory.Exists(Path.GetDirectoryName(full))) return new($"the folder for {FixPlanOption} {SafeText.OneLine(full)} doesn't exist. Make that folder first, or check the path.");
        o.FixPlan = new(full, Path.GetFullPath(args.Plugin), args.DataGiven);
        return null;
    }

    /// <summary>What check's reader of arguments says against a line of a recipe, or null.</summary>
    internal static string? LineProblem(string[] a, out CheckArgs given) => Parse(a, out given)?.Message ?? (given.Plugin == null ? "check needs a plugin."
        : given.IsList ? "a line of a recipe checks one plugin. Give each plugin a check line of its own." : null);

    /// <summary>A finding as check prints it (0.42.0): it ends with a period. Finding.Text has none, because other code compares it and puts it inside sentences.</summary>
    internal static string Line(Finding f)
    {
        var text = SafeText.OneLine(f.Text);
        return $"{f.Severity} [{f.Check}] {text}{(text.EndsWith('.') || text.EndsWith('!') || text.EndsWith('?') ? "" : ".")}";
    }

    /// <summary>Says once for a list which lines of the --editorid-exceptions file none of its plugins used, and returns what the last RESULT line says of it.</summary>
    internal static string UnusedExceptions(SharedEntries<string> lines, Options o, int plugins)
    {
        if (o.EditorIdExceptions is not { } file || lines.Unused is not { Count: > 0 } unused) return "";
        void Print(string severity, string text) => Console.WriteLine(Line(new(severity, EditorIdPrefix.Check, text)));
        if (lines.MayBeNeeded(plugins, (Path.GetFileName(file.Path), "line", "plugin", "checked")) is { } note)
        {
            Print("NOTE", note);
            return "";
        }
        foreach (var line in unused.Take(o.MaxPerCheck)) Print("WARNING", EditorIdPrefix.Unused(file, line, plugins == 1 ? "the plugin adds" : "the plugins add"));
        if (unused.Count > o.MaxPerCheck) Console.WriteLine($"WARNING [{EditorIdPrefix.Check}] ... and {unused.Count - o.MaxPerCheck} more");
        Log.Write($"findings: {unused.Count} WARNING [{EditorIdPrefix.Check}] for the whole list");
        return $"; {RecipeCommand.Count(unused.Count, "warning")} for the whole list";
    }

    /// <summary>The counts of check's RESULT line: "1 error, 2 warnings".</summary>
    internal static string Counts(Result r) => $"{RecipeCommand.Count(r.Errors, "error")}, {RecipeCommand.Count(r.Warnings, "warning")}";

    /// <summary>check on a line of a recipe (0.41.0): prints the findings, and returns the plugin's name with their counts.</summary>
    internal static string OnLine(string[] a, TextWriter stdout)
    {
        var problem = LineProblem(a, out var given);
        var o = given.Options;
        problem ??= AssetIndex.IniProblem(o.Inis)?.Message ?? o.MastersDirs.Append(o.DataDir).Where(d => !Directory.Exists(d)).Select(d => $"the folder {d} doesn't exist.").FirstOrDefault();
        if (problem != null) throw new EditRefusedException(problem, "See sf-mod-check check --help.");
        o.Plugin = given.Plugin!;
        var r = Checker.Run(o);
        foreach (var g in r.Findings.GroupBy(f => (f.Severity, f.Check)).OrderBy(g => g.Key.Severity == "ERROR" ? 0 : 1))
        {
            foreach (var f in g.Take(o.MaxPerCheck)) stdout.WriteLine(Line(f));
            if (g.Count() > o.MaxPerCheck) stdout.WriteLine($"{g.Key.Severity} [{g.Key.Check}] ... and {g.Count() - o.MaxPerCheck} more");
        }
        var counts = $"{Counts(r)}{(r.CannotCheckLinks ? "; links not checked" : "")}";
        stdout.WriteLine($"RESULT: {(r.Errors > 0 ? "FAILED" : "OK")}, {counts}");
        return $"{SafeText.OneLine(Path.GetFileName(given.Plugin!))}: {counts}";
    }
}
