// sf-mod-check forbidden-text (0.36.1): words that must not appear in a release or a project folder. Read only.
//   sf-mod-check forbidden-text <zip|7z|rar|folder|plugin|ba2|file> --words <file> [--allow <file>] [--whole-word] [--match-case]
//                               [--max <n>] [--json] [--quiet] [--verbose] [--log <file>]
// ForbiddenText.cs searches and words the report; this file reads the arguments and gives it a temp folder.
// Exit 0 = none of the words is there, 1 = a word was found, 2 = could not run, or something wasn't searched.
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SfModCheck;

public static class ForbiddenTextCommand
{
    public const int DefaultMax = 100;

    public const string Usage =
        "usage: sf-mod-check forbidden-text <zip | 7z | rar | folder | plugin | ba2 | file> --words <file> [--allow <file>]\n" +
        "                                   [--whole-word] [--match-case] [--max <n>] [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "  Looks for words that must not appear in a release or a project folder, such as a mod's old name after a rename: in\n" +
        "  file and folder names, text files, every field of every plugin record, string files, compiled scripts, and the\n" +
        "  files inside .ba2 files and archives. Files with no plain text (sounds, meshes, textures, programs,\n" +
        "  .swf menus, .cdb databases) are searched by name only.\n" +
        "  A plugin given alone brings its \"<name> - *.ba2\" files and string files beside it, not loose scripts.\n" +
        "  --words      the words to look for, one per line (# starts a comment)\n" +
        "  --allow      known hits to keep quiet: a phrase per line, or <file pattern> | <phrase>\n" +
        "  --whole-word only whole words: no letter or digit right before or after (an underscore ends a word)\n" +
        "  --match-case upper and lower case must match\n" +
        "  --max        the most rows of each list (default 100; 0 lists them all). --json is never cut.\n" +
        "Exit 0 = none of the words was found, 1 = a word was found, 2 = could not run, or no word was found but something\n" +
        "couldn't be searched.";

    public static readonly CommandSpec Spec = new("forbidden-text", "Look for words that must not appear in a release or a project folder.")
    {
        Help = "Searches file and folder names, text files, plugin records, string files, compiled scripts, and the files inside archives for " +
               "each word of a list, such as a mod's old name. It changes nothing.",
        Arguments = [new("input", "The release, folder, plugin, archive or single file to search.", Accepts.Archive, Accepts.Folder, Accepts.Plugin, Accepts.File) { Required = true }],
        Options =
        [
            new("--words", "The words to look for, one per line. A line that starts with # is a comment.", Accepts.File)
                { What = "a text file of words (one per line)", Example = "old-names.txt", Required = true },
            new("--allow", "Known hits to keep quiet, one per line: a phrase, or a file pattern, a | and a phrase.", Accepts.File)
                { What = "a text file of allowed phrases (one per line)", Example = "allow.txt" },
            new("--whole-word", "Find only whole words, with no letter or digit right before or after. An underscore ends a word.", Accepts.Switch),
            new("--match-case", "Upper and lower case must match.", Accepts.Switch),
            new("--max", "The most rows of each list. 0 lists them all. --json always lists them all.", Accepts.Integer)
                { What = "a number of rows (0 = all)", Example = "20", Minimum = 0, Default = $"{DefaultMax}" },
            new("--json", "Print one JSON object.", Accepts.Switch),
            CommonOptions.Quiet,
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Json, "stdout") { With = ["--json"] }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "None of the words was found."),
            new(1, ExitResult.Attention, "A word was found."),
            new(2, ExitResult.Failed, "It could not run, or no word was found but something that could hold one wasn't searched."),
        ],
    };

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static int Run(string[] a, string version, string byline)
    {
        bool json = a.Contains("--json");
        string CannotRun(string why) => json
            ? new JsonObject { ["tool"] = "sf-mod-check forbidden-text", ["version"] = version, ["result"] = "cannot run", ["error"] = why }.ToJsonString(Indented)
            : $"RESULT: CANNOT CHECK ({why})";
        string? work = null;
        try
        {
            var code = RunLogged(a, version, byline, ref work, out var cantWhy);
            if (cantWhy != null) Console.WriteLine(CannotRun(cantWhy));
            return code;
        }
        catch (Exception e)
        {
            Console.WriteLine(Fatal.ResultLine(e, () => CannotRun($"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}")));
            Fatal.AfterResult(() =>
            {
                Console.Error.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log sf-mod-check-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally
        {
            if (work != null)
                try { Directory.Delete(work, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"couldn't remove the temp folder {work}: {e.Message}"); }
            Log.Close();
        }
    }

    /// <summary>cantWhy: why nothing was searched (the caller prints the RESULT line), or null.</summary>
    static int RunLogged(string[] a, string version, string byline, ref string? work, out string? cantWhy)
    {
        cantWhy = "bad arguments; see the message above";
        string? input = null, words = null, allow = null, logFile = null;
        bool wholeWord = false, matchCase = false, quiet = false, verbose = false, json = false;
        int max = DefaultMax;
        var reader = new OptionReader(Spec);
        ArgProblem? Once(string? given, string option) => given == null ? null : new($"{option} is given twice: give one file, with one entry per line.", $"{option} is given twice");
        reader.Value("--words", v => { words = v; return null; }, () => Once(words, "--words"));
        reader.Value("--allow", v => { allow = v; return null; }, () => Once(allow, "--allow"));
        reader.Switch("--whole-word", () => wholeWord = true);
        reader.Switch("--match-case", () => matchCase = true);
        reader.Value("--max", v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out max) ? null
            : new($"--max needs a whole number of rows, 0 or more (0 lists them all), not \"{SafeText.OneLine(v)}\".", "--max needs a whole number"));
        reader.Value("--log", v => { logFile = v; });
        reader.Switch("--json", () => json = true);
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Argument(v =>
        {
            if (v.Trim().Length == 0) return new("the input's name is empty: give the release, folder, plugin or file to search.", "no input given");
            if (input != null) return new($"forbidden-text searches one input: got {SafeText.OneLine(input)} and {SafeText.OneLine(v)}. Run it once for each, or give the folder that holds them.", "more than one input given");
            input = v;
            return null;
        });
        if (reader.Read(a, out var help) is { } problem)
        {
            problem.Print(Usage);
            cantWhy = problem.Why ?? cantWhy;
            return 2;
        }
        if (help) { Console.WriteLine(Usage); cantWhy = null; return 0; }
        int Refuse(string why, string message, out string? cant) { Console.Error.WriteLine(message); Log.Write($"stopped: {message}"); cant = why; return 2; }
        const string Example = "sf-mod-check forbidden-text MyMod-1.0.zip --words old-names.txt";
        if (input == null) return Refuse("no input given", $"forbidden-text needs a release, folder, plugin or file to search: {Example}\n{Usage}", out cantWhy);
        if (words == null) return Refuse("no --words file given", $"forbidden-text needs the words to look for, in a text file with one per line: {Example}\n{Usage}", out cantWhy);

        var full = Path.GetFullPath(input);
        if (!File.Exists(full) && !Directory.Exists(full))
            return Refuse($"{SafeText.OneLine(Path.GetFileName(full))} doesn't exist", $"can't search {SafeText.OneLine(full)}: there is no such file or folder. Check the path (a path with spaces needs quotes).", out cantWhy);
        foreach (var (option, file) in new[] { ("--words", words), ("--allow", allow) })
            if (file != null && !File.Exists(file))
                return Refuse($"the {option} file doesn't exist", $"can't use {option} {SafeText.OneLine(Path.GetFullPath(file))}: there is no such file. Give a text file with one entry per line.", out cantWhy);
        // the run holds its log open, so a log inside the searched folder would always be a file that can't be read
        if (logFile != null && Directory.Exists(full) && Path.GetFullPath(logFile).StartsWith(Path.TrimEndingDirectorySeparator(full) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return Refuse("--log is inside the searched folder", $"--log {SafeText.OneLine(logFile)} is inside the folder to search, so the log would be one of the searched files. Give --log a path outside {SafeText.OneLine(full)}.", out cantWhy);

        if (!quiet && !json) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        var keep = new[] { (full, "the file to search"), (words, "the --words file"), (allow, "the --allow file") }.Where(k => k.Item1 != null).Select(k => (k.Item1!, k.Item2)).ToArray();
        if (logFile != null && Log.ToFile(logFile, keep) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
        Log.Write($"sf-mod-check {version} forbidden-text on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");

        var sw = Stopwatch.StartNew();
        work = Directory.CreateTempSubdirectory("sf-mod-check-forbidden-").FullName;
        var result = ForbiddenText.Run(new(full, words, work) { AllowFile = allow, WholeWord = wholeWord, MatchCase = matchCase });
        var (code, verdict) = result.Verdict switch
        {
            ForbiddenVerdict.Clean => (0, "OK"),
            ForbiddenVerdict.Found => (1, "FAIL"),
            ForbiddenVerdict.Incomplete => (2, "NOT ALL SEARCHED"),
            _ => (2, "CANNOT CHECK"),
        };
        cantWhy = null;
        var resultLine = $"RESULT: {verdict} ({ForbiddenText.Summary(result)})";
        if (json)
        {
            var root = new JsonObject { ["tool"] = "sf-mod-check forbidden-text", ["version"] = version };
            foreach (var (name, value) in ForbiddenText.Json(result)) root[name] = value?.DeepClone();
            Console.WriteLine(root.ToJsonString(Indented));
        }
        else
        {
            foreach (var l in ForbiddenText.Lines(result, max)) Console.WriteLine(l);
            Console.WriteLine(resultLine);
        }
        Log.Write($"{resultLine}, exit code {code}, {sw.Elapsed.TotalSeconds:F1} s");
        return code;
    }
}
