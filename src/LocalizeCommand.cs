// `sf-mod-check localize` (0.41.0): the command line, the text report and --json around Localize.Run.
//   sf-mod-check localize <plugin> --out <new folder> [--language <code>,...]
//   sf-mod-check localize <plugin> --into-plugin --out <new folder> [--language <code>]
//   sf-mod-check localize <plugin> --import-text <table> --language <code> --out <new folder>
// Exit 0 = the new files were kept, 1 = a proof failed (nothing kept), 2 = refused or couldn't run.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SfModCheck;

static class LocalizeCommand
{
    public const string Name = "localize", IntoPlugin = "--into-plugin";
    const string Example = "sf-mod-check localize MyMod.esm --out MyMod-localized";

    /// <summary>What every run that writes string files says at its end. When a test in the game has shown that Starfield reads them, take this out: here and in the README.</summary>
    internal const string NotTried = "The string files that sf-mod-check writes have not yet been tried in the game: look at one of the texts in the game before you share the mod.";

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    static readonly string Codes = string.Join(", ", StringFiles.Languages);

    public static readonly string Usage =
        "usage: sf-mod-check localize <plugin> --out <new folder> [--language <code>,...]\n" +
        "       sf-mod-check localize <plugin> --into-plugin --out <new folder> [--language <code>]\n" +
        "       sf-mod-check localize <plugin> --import-text <table> --language <code> --out <new folder>\n" +
        "                             [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "  Moves a plugin's texts out into string files, one set for each language, so that a game in another language can show\n" +
        "  other texts. Or it moves them back into the plugin, or writes the string files of one language with a translation.\n" +
        "  The plugin itself is never changed: the new files go into a new folder, the string files into its Strings folder.\n" +
        "  Without --into-plugin and --import-text, the plugin must hold its texts itself. Each language's files then hold the\n" +
        "  same texts, until you translate them: write a table with `text --export`, fill it in, and import it.\n" +
        "  The new files are kept only when two proofs pass: texts (every text is there again, in each language) and rest\n" +
        "  (nothing else in the plugin changed).\n" +
        "  --into-plugin  put the texts of a localized plugin into the plugin itself, in one language: --language, or English.\n" +
        "                 The report names the languages that are left out\n" +
        "  --import-text  put the translations of a table that `text --export` wrote from this plugin into the string files of\n" +
        "                 one --language. Only that language's three files are written. A row without a translation keeps the text\n" +
        "                 that language has, or the original when it has none. It is refused when a row's original isn't the\n" +
        "                 plugin's text any more\n" +
        $"  --language     {Codes}. Without it, all of them are written, as\n" +
        "                 the game's own localized plugins have them\n" +
        "  --out          the new folder; it must not exist yet, or be empty, and it can't be in the game's Data folder\n" +
        "  --data         the game's Data folder, for the masters (default: Steam's usual folder)\n" +
        "  --masters-dir  look for masters here first (default: the plugin's own folder), then in the Data folder\n" +
        "  --json         print one JSON object: the languages, the new files, the warnings and each proof's result\n" +
        "  --quiet        leave out the tool's name and version line\n" +
        "  --verbose      also print the log to stderr\n" +
        "  --log <file>   write that log to a file, for a bug report\n" +
        "The string files are found in the Strings folder beside the plugin, or in an archive there that is named after it.\n" +
        NotTried + "\n" +
        "Exit 0 = the new files were kept, 1 = a proof failed (nothing kept), 2 = refused or could not run.";

    public static readonly CommandSpec Spec = new(Name, "Move a plugin's texts into string files, one set for each language, or back into the plugin.")
    {
        Help = "With --import-text it writes the string files of one language with the translations of a table that text --export wrote. " +
               "The plugin itself is never changed. The new files are kept only when two proofs pass. " + NotTried,
        Arguments = [new("plugin", "The plugin whose texts are moved. It is never changed.", Accepts.Plugin) { Required = true }],
        Options =
        [
            new("--out", "The folder for the new files. It must not exist yet, or be empty, and it can't be inside the game's Data folder.", Accepts.Folder)
                { What = "a new folder", Example = "\"D:\\Modding\\MyMod-localized\"", ValueName = "new folder", Required = true, Output = true },
            new(IntoPlugin, "Put the texts of a localized plugin into the plugin itself, in one language. Without --language that is English.", Accepts.Switch) { Excludes = [TextImport.Option] },
            new(TextImport.Option, "Put the translations of a table that text --export wrote from this plugin into the string files of one language. A row without a translation changes nothing. It is refused when a row's original isn't the plugin's text any more.", Accepts.File)
                { What = "a table that `text --export` wrote", Example = "MyMod-texts.tsv", ValueName = "table", Needs = ["--language"], Excludes = [IntoPlugin] },
            new("--language", $"The languages to write, with commas between them: {Codes}. Without it, all of them. With {IntoPlugin}, the one to keep; with {TextImport.Option}, the one the translations are in.", Accepts.Text)
                { What = "a language", Example = "de", Separator = ',', ValueName = "languages" },
            CommonOptions.Data with { Help = "The game's Data folder, for the masters. Without it, Steam's usual folder is used, or the plugin's own folder when Steam's has no Starfield.esm." },
            CommonOptions.MastersDir with { Help = "A folder to look for masters in before the Data folder. Without it, the plugin's own folder is searched first." },
            new("--json", "Print one JSON object: the languages, the new files, the warnings and each proof's result.", Accepts.Switch),
            CommonOptions.Quiet,
            CommonOptions.Verbose,
            CommonOptions.Log with { Example = "localize-log.txt" },
        ],
        Writes = WriteKind.Folder,
        WritesTo = "--out",
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Json, "stdout") { With = ["--json"] }, new(OutputKind.Files, "--out"), new(OutputKind.Plugin, "--out") { File = "*.es*" }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The new files were kept."),
            new(1, ExitResult.Failed, "A proof failed, so nothing was kept."),
            new(2, ExitResult.Failed, "It refused or could not run."),
        ],
    };

    sealed record Options(LocalizeRequest Ask, string? Data, string DataWhy, bool Quiet, bool Verbose);

    /// <summary>The options, or why they can't be used; neither after --help.</summary>
    static (Options? Options, string? Error) Parse(string[] a)
    {
        string? input = null, output = null, table = null, log = null;
        List<string>? languages = null;
        var masters = new List<string>();
        string? data = null;
        bool into = false, quiet = false, verbose = false;
        var reader = new OptionReader(Spec);
        static ArgProblem? Once(ref string? into, string v, string option)
        {
            if (into != null) return new($"give {option} once.");
            into = v;
            return null;
        }
        reader.Value("--out", v => Once(ref output, v, "--out"));
        reader.Value(TextImport.Option, v => Once(ref table, v, TextImport.Option));
        reader.Value("--language", v =>
        {
            if (languages != null) return new("give --language once, with commas between the languages.");
            (languages, var error) = StringFiles.Read(v);
            return error == null ? null : new(error);
        });
        reader.Switch(IntoPlugin, () => into = true);
        reader.Value("--data", v => { data = v; });
        reader.Value("--masters-dir", masters.Add);
        reader.Value("--log", v => { log = v; });
        reader.Switch("--json", () => { });
        reader.Switch("--quiet", () => quiet = true);
        reader.Switch("--verbose", () => verbose = true);
        reader.Argument(v => input == null ? Once(ref input, v, "the plugin")
            : new($"localize takes one plugin per run: got {SafeText.OneLine(input)} and {SafeText.OneLine(v)}. A path with spaces needs quotes around it."));
        var error = reader.Read(a, out var help)?.Message;
        if (help) return (null, null);
        error ??= string.IsNullOrWhiteSpace(input) ? $"give the plugin, for example: {Example}"
            : output == null ? $"--out is missing: give a new folder for the new files, for example: {Example}"
            : into && table != null ? $"{IntoPlugin} and {TextImport.Option} don't go in one run. To put a translation into the plugin itself, import it into its string files first, and run localize {IntoPlugin} on the result."
            : table != null && languages?.Count != 1 ? $"{TextImport.Option} needs one --language, the one the translations are in, for example: --language de"
            : into && languages?.Count > 1 ? $"{IntoPlugin} keeps one language, because a plugin that isn't localized has each text once: give one --language."
            : null;
        if (error != null) return (null, error);
        var given = data ?? DataFolder.Default;
        var (dir, why) = EditCommand.DataFor(input!, given, data != null);
        var work = into ? LocalizeWork.IntoPlugin : table != null ? LocalizeWork.ImportText : LocalizeWork.ToStringFiles;
        return (new(new(input!, output!, work, languages ?? [], table, dir, masters, dir != given, log), data, why, quiet, verbose), null);
    }

    public static int Run(string[] a, string version, string byline) => Run(a, version, byline, Console.Out, Console.Error);

    /// <summary>The command, writing to the given streams (the tests run it in process, for Localize.ChangeForTest).</summary>
    public static int Run(string[] a, string version, string byline, TextWriter stdout, TextWriter stderr)
    {
        var json = a.Contains("--json");
        try { return RunLogged(a, version, byline, json, stdout, stderr); }
        catch (Exception e)
        {
            stdout.WriteLine(Fatal.ResultLine(e, () => Stopped(json, version, null, "CANNOT LOCALIZE", $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}", null)));
            Fatal.AfterResult(() =>
            {
                stderr.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log localize-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { Log.Close(); }
    }

    static int RunLogged(string[] a, string version, string byline, bool json, TextWriter stdout, TextWriter stderr)
    {
        var (options, error) = Parse(a);
        if (options == null && error == null) { stdout.WriteLine(Usage); return 0; }
        var ask = options?.Ask;
        int Stop(string why, string detail, string? fix = null, string result = "CANNOT LOCALIZE")
        {
            stderr.WriteLine(detail);
            if (fix != null) stderr.WriteLine(fix);
            Log.Write($"stopped: {detail}{(fix != null ? " " + fix : "")}");
            stdout.WriteLine(Stopped(json, version, ask, result, why, fix));
            return 2;
        }
        if (options == null || ask == null) return Stop(json ? $"bad arguments: {error}" : "bad arguments; see the message above", $"{error}\n{Usage}");
        if (!options.Quiet && !json) stderr.WriteLine(byline);
        if (options.Verbose) Log.ToStderr();
        if (ask.Log != null)
        {
            if (EditCommand.LogProblem(ask.Log, ask.Input, ask.Out, ask.Table) is { } problem) return Stop("the log file can't be used", problem);
            if (Log.ToFile(ask.Log) is { } failed) return Stop(Log.FailWhy, failed);
        }
        Log.Write($"sf-mod-check {version} localize on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");
        Log.Write($"Data folder: {EditCommand.SafeFullPath(ask.DataDir)}: {options.DataWhy}");
        foreach (var (option, dir) in ask.MastersDirs.Select(m => ("--masters-dir", m)).Concat(options.Data is { } d ? [("--data", d)] : []))
            if (!Directory.Exists(dir))
                return Stop($"the {option} folder {EditCommand.SafeFullPath(dir)} doesn't exist", $"can't use {option} {EditCommand.SafeFullPath(dir)}: that folder doesn't exist. Check the path (a path with spaces needs quotes around it).");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        LocalizeOutcome o;
        try { o = Localize.Run(ask); }
        catch (EditRefusedException r)
        {
            var reason = SafeText.OneLine(r.Reason);
            return Stop(reason, $"localize refused: {reason}", SafeText.OneLine(r.Fix), "REFUSED");
        }
        var code = o.Kept ? 0 : 1;
        Log.Write($"localize: {(o.Kept ? "kept" : "not kept")}, exit code {code}, {sw.Elapsed.TotalSeconds:F1} s");
        stdout.WriteLine(json ? Json(version, o, code) : Text(version, o, sw.Elapsed.TotalSeconds));
        return code;
    }

    static string Word(LocalizeWork work) => work switch { LocalizeWork.ToStringFiles => "to string files", LocalizeWork.IntoPlugin => "into the plugin", _ => "import" };
    static JsonArray Array(IEnumerable<string> items) => new(items.Select(i => (JsonNode)i).ToArray());

    static string Stopped(bool json, string version, LocalizeRequest? ask, string result, string why, string? fix)
    {
        if (!json) return $"RESULT: {result} ({SafeText.OneLine(why)})";
        var root = new JsonObject
        {
            ["tool"] = "sf-mod-check localize", ["version"] = version, ["input"] = ask == null ? null : EditCommand.SafeFullPath(ask.Input), ["out"] = ask == null ? null : EditCommand.SafeFullPath(ask.Out),
            ["kept"] = false, ["result"] = result == "REFUSED" ? "refused" : "cannot run", ["exitCode"] = 2, ["error"] = why,
        };
        if (fix != null) root["fix"] = fix;
        return root.ToJsonString(Indented);
    }

    static string Json(string version, LocalizeOutcome o, int code)
    {
        var proof = new JsonObject();
        foreach (var p in o.Proof) proof[p.Name] = new JsonObject { ["passed"] = p.Passed, ["reason"] = p.Reason };
        var root = new JsonObject
        {
            ["tool"] = "sf-mod-check localize", ["version"] = version, ["input"] = o.Input, ["out"] = o.Out, ["work"] = Word(o.Work), ["languages"] = Array(o.Languages),
            ["texts"] = o.Texts, ["records"] = o.Records, ["files"] = Array(o.Files), ["languagesLeftOut"] = Array(o.LeftOut),
        };
        if (o.From != null) root["import"] = new JsonObject { ["originals"] = o.From, ["changed"] = o.Changed, ["withoutTranslation"] = o.Empty, ["filledFromOriginals"] = o.Filled };
        (root["proof"], root["warnings"]) = (proof, Array(o.Warnings));
        if (o.Work != LocalizeWork.IntoPlugin) root["note"] = NotTried;
        (root["kept"], root["result"], root["exitCode"]) = (o.Kept, o.Kept ? "kept" : "not kept", code);
        if (o.Failed is { } f) root["error"] = $"the {f.Name} proof failed: {f.Reason}";
        return root.ToJsonString(Indented);
    }

    /// <summary>The text report, which ends in one RESULT line.</summary>
    static string Text(string version, LocalizeOutcome o, double seconds)
    {
        var name = SafeText.OneLine(Path.GetFileName(o.Input));
        var (texts, records, languages) = (Localize.Count(o.Texts, "text"), Localize.Count(o.Records, "record"), string.Join(", ", o.Languages));
        // what happened, what to know about the new files, and the result, for each kind of work
        var (what, next, result) = o.Work switch
        {
            LocalizeWork.ToStringFiles => (
                $"{texts} in {records} of {name} go into string files for {Localize.Count(o.Languages.Count, "language")}: {languages}.{(o.Languages.Count > 1 ? " Each language has the same texts until you translate them." : "")}",
                $"The plugin needs its string files now: install both, the {StringFiles.Folder} folder beside the plugin.",
                $"{texts} in string files for {Localize.Count(o.Languages.Count, "language")}"),
            LocalizeWork.IntoPlugin => (
                $"{texts} in {records} go into {name} itself, in one language: {languages}. {(o.LeftOut.Count > 0 ? $"Left out: {string.Join(", ", o.LeftOut)}." : "It has string files for no other language.")}",
                "The new plugin doesn't use its old string files any more.",
                $"{texts} in the plugin, in {languages}"),
            _ => (
                $"{Localize.Count(o.Changed, "text")} of the {languages} string files changed, from a table in {o.From}; {Localize.Count(o.Empty, "row")} without a translation.{(o.Filled > 0 ? $" {Localize.Count(o.Filled, "text")} had no {languages} text, and {(o.Filled == 1 ? "has" : "have")} the {o.From} one now." : "")}",
                $"Put them into the {StringFiles.Folder} folder beside the plugin, in place of its {languages} files.",
                $"{Localize.Count(o.Changed, "text")} changed in {languages}"),
        };
        var sb = new StringBuilder();
        sb.AppendLine($"sf-mod-check {version} localize: {name} -> {SafeText.OneLine(o.Out)}");
        sb.AppendLine(what);
        foreach (var p in o.Proof) sb.AppendLine($"proof {p.Name}: {(p.Passed ? "passed" : "FAILED")}: {SafeText.OneLine(p.Reason)}");
        if (o.Failed is { } f)
        {
            sb.AppendLine($"not kept: the {f.Name} proof failed: {SafeText.OneLine(f.Reason)}. The new files were deleted; {name} is unchanged.");
            return sb.Append($"RESULT: NOT KEPT (the {f.Name} proof failed; {seconds:F1} s)").ToString();
        }
        foreach (var w in o.Warnings) sb.AppendLine($"WARNING: {SafeText.OneLine(w)}");
        var strings = o.Files.Count(x => Path.GetDirectoryName(x) == StringFiles.Folder);
        var plugin = o.Work == LocalizeWork.ImportText ? "" : name;
        var files = string.Join(" and ", new[] { plugin, strings > 0 ? $"{Localize.Count(strings, "string file")} in {StringFiles.Folder}" : "" }.Where(x => x != ""));
        sb.AppendLine($"kept {files}, in {SafeText.OneLine(o.Out)}");
        sb.AppendLine(next);
        if (strings > 0) sb.AppendLine($"NOTE: {NotTried}");
        return sb.Append($"RESULT: KEPT ({result}; {o.Proof.Count} proofs passed; {seconds:F1} s)").ToString();
    }
}
