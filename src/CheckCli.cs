// check's place in the command table, and its command line read from there (0.36.0; until then Program.cs read the
// options by hand).
namespace SfModCheck;

/// <summary>check's arguments: the options the checks read, and what the command itself does with the output.</summary>
public sealed class CheckArgs
{
    /// <summary>The plugin as given, or null when none was.</summary>
    public string? Plugin;
    public readonly Options Options = new() { Plugin = "" };
    public bool DataGiven, Quiet, Verbose, Help, Hints = true;
    public string? LogFile;
}

public static class CheckCli
{
    const string FixPlanOption = "--fix-plan";

    /// <summary>The help text of check and of the whole tool.</summary>
    public const string Usage =
        "usage: sf-mod-check check <plugin> [--data <Data folder>] [--masters-dir <folder>]... [--max <lines per check>] [--quiet] [--no-hints]\n" +
        "                                 [--no-assets] [--ini <file>]... [--language <code>] [--verbose] [--log <file>]\n" +
        "                                 [--editorid-prefix <prefix> [--editorid-exceptions <file>]] [--fix-plan <new file>]\n" +
        "       sf-mod-check conflict [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]] [--data <Data folder>] [--extra-data <folder or archive>]\n" +
        "                           [--out <folder>] [--max-memory <GB>] [--no-assets] [--no-priorities] [--ini <file>]... [--language <code>]\n" +
        "                           [--quiet] [--verbose] [--log <file>] [--candidate <mod archive or folder>] [--accept-file <file>]...\n" +
        LoadOrderInput.VortexUsage +
        "       sf-mod-check release <zip>... [--profile basic|house|creations] [--dmmdeps <exe>] [...]   (sf-mod-check release --help)\n" +
        "       sf-mod-check forbidden-text <zip | folder | plugin | file> --words <file> [--allow <file>] [--whole-word] [--match-case] [--json] [...]   (sf-mod-check forbidden-text --help)\n" +
        "       sf-mod-check triage <mod.zip | .7z | .rar | folder | plugin> [--game <folder>] [--out <folder>] [...]   (sf-mod-check triage --help)\n" +
        "       sf-mod-check clean <plugin | mod.zip | folder> [--out <folder>] [--preview] [--restore-deleted] [--restore-navmesh] [--remove-noise] [...]   (sf-mod-check clean --help)\n" +
        "       sf-mod-check patch [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]] [--only <a.esm>,<b.esm>] [--pick <FormKey>=<plugin>]... [--out <folder>] [...]   (sf-mod-check patch --help)\n" +
        "       sf-mod-check patch check <patch.esm> [--plugins <Plugins.txt>] [--json <file>] [...]   (sf-mod-check patch check --help)\n" +
        "       sf-mod-check diff <old> <new> [--data <Data folder>] [--json] [--out <file>] [...]   (sf-mod-check diff --help)\n" +
        "       sf-mod-check gap <plugin> [--data <Data folder>] [--masters-dir <folder>]... [--quiet] [...]   (sf-mod-check gap --help)\n" +
        "       sf-mod-check find <EditorID | FormKey | FormID> [--type <SIG>] [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]] [--json] [...]   (sf-mod-check find --help)\n" +
        "       sf-mod-check find --type <SIG> --where \"<field> <op> [<value>]\"... [--editorid-match <regex>] [--plugins <Plugins.txt> | --plugin <file>] [--max <n>] [--json] [...]   (sf-mod-check find --help)\n" +
        "       sf-mod-check overrides [--plugins <Plugins.txt> | --mo2 <MO2 folder> | --plugin <plugin or archive>...] [--type <SIG>,...] [--min <n>] [--records <file>] [--json] [...]   (sf-mod-check overrides --help)\n" +
        "       sf-mod-check summary <plugin or archive> [--data <Data folder>] [--masters-dir <folder>]... [--max <n>] [--json] [...]   (sf-mod-check summary --help)\n" +
        "       sf-mod-check spec-check <plugin> <spec file> [--max <n>] [--data <Data folder>] [--masters-dir <folder>]... [--json] [...]   (sf-mod-check spec-check --help)\n" +
        "       sf-mod-check flags <plugin or archive>... [--record <EditorID or FormKey>] [--type <SIG>] [--max <n>] [--json] [...]   (sf-mod-check flags --help)\n" +
        "       sf-mod-check text <plugin | archive> [--data <Data folder>] [--masters-dir <folder>]... [--type <SIG>,...] [--json] [--out <file>] [...]   (sf-mod-check text --help)\n" +
        "       sf-mod-check cell <cell> | --ref <reference> | --near <worldspace> <x> <y> <radius> | --near-ref <reference> <radius> [--plugins <Plugins.txt> | --plugin <file>] [--max <n>] [--json] [...]   (sf-mod-check cell --help)\n" +
        "       sf-mod-check lines <NPC EditorID | FormKey | FormID> [--plugin <plugin file or archive>] [--type <name>] [--json] [...]   (sf-mod-check lines --help)\n" +
        "       sf-mod-check scenes <NPC | quest> [--plugin <plugin file or archive>] [--out <file.md>] [--json] [--max <n>] [...]   (sf-mod-check scenes --help)\n" +
        "       sf-mod-check voice-lines <plugin> [--out <file>] [--voice <voice type EditorID>]... [--utf8] [...]   (sf-mod-check voice-lines --help)\n" +
        "       sf-mod-check asset-use <plugin> [--mod-folder <folder>]... [--max <n>] [--json] [...]   (sf-mod-check asset-use --help)\n" +
        "       sf-mod-check ba2 list <archive> [<pattern>]   |   ba2 extract <archive> <pattern> --out <folder> [--force] [...]   (sf-mod-check ba2 --help)\n" +
        "       sf-mod-check ba2 find <pattern> [--plugins <Plugins.txt> | --mo2 <MO2 folder>] [--archives <folder>] [--json] [...]   (sf-mod-check ba2 find --help)\n" +
        "       sf-mod-check voice-format <plugin | archive.ba2 | folder>... [--quiet] [--verbose] [--log <file>]   (sf-mod-check voice-format --help)\n" +
        "       sf-mod-check edit <plugin> --out <new plugin> [--drop-master <master>] [--set-light] [--set-text <record> --text \"<text>\"]... [--rename-editorids <old>=<new>] [--json] [...]   (sf-mod-check edit --help)\n" +
        "       sf-mod-check copy <plugin> --record <record>... --out <new plugin> [--records-from <file>] [...]   (sf-mod-check copy --help)\n" +
        "       sf-mod-check localize <plugin> --out <new folder> [--language <code>,...] | --into-plugin | --import-text <table>   (sf-mod-check localize --help)\n" +
        "       sf-mod-check recipe <recipe file> --out <new folder> | --check <folder> | --list [--json] | --add \"<line>\" | --remove <line number> --stamp <stamp>   (sf-mod-check recipe --help)\n" +
        "       sf-mod-check kept-files [--remove unused|all [--yes]] [--max <n>]   (sf-mod-check kept-files --help)\n" +
        "       sf-mod-check commands [--json]   (sf-mod-check commands --help)\n" +
        "       sf-mod-check --version";

    public static readonly CommandSpec Spec = new("check", "Check one plugin for errors.")
    {
        Help = "Checks a plugin's structure, FormIDs, links, conditions, scenes, perks, leveled lists and assets, and prints each finding with a hint. It changes nothing. " +
               "With --fix-plan it also writes a recipe of the fixes, which the recipe command runs.",
        Arguments = [new("plugin", "The plugin to check.", Accepts.Plugin) { Required = true }],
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
                { What = "a new text file", Example = "MyMod-fixes.txt", ValueName = "new file", Output = true },
            CommonOptions.Quiet with { Help = "Leave out the tool's name and version line and the summary line." },
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Text, FixPlanOption) { With = [FixPlanOption] }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The plugin has no errors. It can have warnings."),
            new(1, ExitResult.Attention, "The plugin has errors."),
            new(2, ExitResult.Failed, "It could not run."),
        ],
    };

    /// <summary>Reads check's arguments into c. Returns the first problem, or null when they can be used (or when help was
    /// asked for, c.Help). A missing plugin is left to the caller.</summary>
    public static ArgProblem? Parse(string[] a, out CheckArgs c)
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
            if (args.Plugin != null)
                return new($"only one plugin per run: got {args.Plugin} and {v}. Run sf-mod-check once for each plugin " +
                           "(a path with spaces needs quotes around it).");
            args.Plugin = v;
            return null;
        });
        if (reader.Read(a, out args.Help) is { } problem) return problem;
        if (!args.Help && o.EditorIdExceptions != null && o.EditorIdPrefix == null)
            return new("--editorid-exceptions works only with --editorid-prefix (it lists the records that keep a name without the prefix); add --editorid-prefix <prefix> or leave it out");
        if (args.Help || planFile == null || args.Plugin == null) return null;
        const string example = "MyMod-fixes.txt";
        if ((OutGuard.Problem(planFile, FixPlanOption, "a fix plan", example) ?? (args.LogFile == null ? null : OutGuard.Same(planFile, FixPlanOption, args.LogFile, "the log", example))) is { } bad) return new(bad.Message);
        var full = Path.GetFullPath(planFile);
        if (File.Exists(full)) return new($"{FixPlanOption} {SafeText.OneLine(full)} exists already, and a plan is never written over a file. Give a new file name, or move the old file away first.");
        if (!Directory.Exists(Path.GetDirectoryName(full))) return new($"the folder for {FixPlanOption} {SafeText.OneLine(full)} doesn't exist. Make that folder first, or check the path.");
        o.FixPlan = new(full, Path.GetFullPath(args.Plugin), args.DataGiven);
        return null;
    }

    /// <summary>What check's reader of arguments says against a line of a recipe, or null.</summary>
    internal static string? LineProblem(string[] a, out CheckArgs given) => Parse(a, out given)?.Message ?? (given.Plugin == null ? "check needs a plugin." : null);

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
            foreach (var f in g.Take(o.MaxPerCheck)) stdout.WriteLine($"{f.Severity} [{f.Check}] {SafeText.OneLine(f.Text)}");
            if (g.Count() > o.MaxPerCheck) stdout.WriteLine($"{g.Key.Severity} [{g.Key.Check}] ... and {g.Count() - o.MaxPerCheck} more");
        }
        var counts = $"{r.Errors} errors, {r.Warnings} warnings{(r.CannotCheckLinks ? "; links not checked" : "")}";
        stdout.WriteLine($"RESULT: {(r.Errors > 0 ? "FAILED" : "OK")}, {counts}");
        return $"{SafeText.OneLine(Path.GetFileName(given.Plugin!))}: {counts}";
    }
}
