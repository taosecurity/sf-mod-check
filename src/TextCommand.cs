// sf-mod-check text (0.28.0): every string a player can see that one plugin adds or changes. Read only.
//   sf-mod-check text <plugin | archive> [--data <Data folder>] [--masters-dir <folder>]... [--type <SIG>,...]
//                     [--json] [--out <file>] [--quiet] [--verbose] [--log <file>]
// The input goes through --plugin's path (LoadOrderInput), as summary's does, so the masters are found the same way and
// an archive with several plugins gets one section per plugin, in load order. A player-facing string is any
// value Mutagen types as ITranslatedStringGetter, at any depth of a record (the type the game localizes); child records
// are listed as records of their own. A new record lists every string; an override lists only the strings whose text
// differs from the winning master version's (the master-closure link cache summary builds), with that text as "was";
// a master string the override lacks is listed with no text (0.28.0 step 5).
// NOTES.md "0.28.0 (Followups)", part (a), has the design.
// 0.36.1: --lint judges those strings instead of listing them (TextLint.cs).
// 0.37.0: --export writes every text of the plugin to a table for translation (TextTable.cs), which `edit --import-text` reads.
// 0.37.1: --languages and --string-id read the string tables of every language instead (Languages.cs).
// Exit 0 = listed (also when nothing is found), 1 = --lint-fail and a finding, or a string missing in a language, 2 = could not run. Text ends with one RESULT line; --json prints one object.
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

public static class TextCommand
{
    public const string Usage =
        "usage: sf-mod-check text <plugin | archive> [--data <Data folder>] [--masters-dir <folder>]... [--type <SIG>,...]\n" +
        "                         [--lint [--lint-rules <file>] [--lint-only <rule>,...] [--lint-fail] [--max <n>]]\n" +
        "                         [--languages [--lang <language>] | --string-id <ID> [--used-by]] [--max <n>]\n" +
        "                         [--export <new table>] [--json] [--out <file>] [--quiet] [--verbose] [--log <file>]\n" +
        "  Lists every string a player can see that a plugin adds or changes: item, book, message and terminal text, quest\n" +
        "  names and objectives, dialogue, and every other text the game translates. A new record lists all its strings;\n" +
        "  an override lists only the strings it changes, each with the master's text as \"was\" (a string it clears\n" +
        "  shows as (no text), except in a partial form or a localized plugin).\n" +
        "  <plugin | archive>  a plugin (.esm, .esp or .esl), a mod archive (.zip, .7z or .rar). An\n" +
        "               archive with several plugins gets one section per plugin, in load order. The masters are\n" +
        "               looked up in the plugin's own folder, then each --masters-dir, then the game's Data folder. A\n" +
        "               localized plugin's text is read from its Strings folder or its BA2 (English).\n" +
        "  --type       only these record types, comma-separated (--type BOOK,MESG)\n" +
        "  --lint       report typos and wording slips in the text instead of listing it: common misspellings, doubled\n" +
        "               words, a space before punctuation, brackets that don't match, and straight and curly quotes mixed.\n" +
        "               The built-in rules know English only. An override is judged on the strings it changes\n" +
        "  --lint-rules  your own words and patterns to refuse, each with a message, from a text file with one rule per\n" +
        "               line: \"word: <word> | <message>\", \"pattern: <regular expression> | <message>\" or \"allow: <word>\"\n" +
        "  --lint-only  only these built-in rules, comma-separated: misspelling, doubled-word, space-before-punctuation,\n" +
        "               brackets, mixed-quotes, title-case (capitals inside quest objectives that are no\n" +
        "               name in the plugin or its masters; it runs only when named here)\n" +
        "  --lint-fail  a finding fails the check (exit 1), for a release script; exit 2 when there is none but\n" +
        "               something couldn't be checked\n" +
        "  --languages  read a localized plugin's string files in every language, loose or in its archives, and report the\n" +
        "               strings that one language has and another lacks, and each record's text in one language. With\n" +
        "               --type, only the strings that records of those types use\n" +
        "  --lang       the language for the records' text with --languages: a file code (en, de, es, fr, it, ja, pl, ptbr,\n" +
        "               zhhans) or a name (French). The default is en. It turns --languages on\n" +
        "  --string-id  find one string ID (0xDF62, or 57186) in those files instead: which file holds it, and its text in\n" +
        "               each language. It doesn't go with --type or --lang\n" +
        "  --used-by    with --string-id: also read the records and name those that use the string\n" +
        "  --max        with --lint, --languages or --string-id: the most rows of each list (default 100; 0 lists them all);\n" +
        "               --json is never cut\n" +
        "  --export     write a table for translation to this new file instead of listing the text: every text of the plugin, also\n" +
        "               those an override keeps from its master, one row each, with an empty Translation column. Fill that in with a\n" +
        "               spreadsheet or an editor, and `edit --import-text` puts it into the plugin. The file is tab-separated UTF-8. An\n" +
        "               existing file is never replaced. One plugin at a time, and not a localized one (its text is in .STRINGS files)\n" +
        "  --json       print one JSON object instead of the text\n" +
        "  --out        write the text (or the JSON) to this file, replacing it, and print only the counts\n" +
        "               (a mod file, a program, an .ini, a loose asset, a link to one, the --log file or a folder is refused)\n" +
        "Exit 0 = listed (also when nothing is found), 1 = with --lint-fail, a finding; with --languages, a string\n" +
        "missing in a language; with --string-id, no such string, 2 = could not run, or with one of the three, not all checked.";

    public static readonly CommandSpec Spec = new("text", "List every string a player can see that a plugin adds or changes.")
    {
        Help = "A new record lists all its strings. An override lists only the strings it changes, each with the master's text. " +
               "An archive with several plugins gets one section for each. With --lint it reports typos and wording slips in that text instead, and with --languages the strings that a language lacks. It changes nothing.",
        Arguments = [new("plugin", "The plugin or mod archive to read. Its masters are found in its folder, then each --masters-dir, then the Data folder.", Accepts.Plugin, Accepts.Archive)
            { Required = true, Extensions = [".esm", ".esp", ".esl", ".zip", ".7z", ".rar"] }],
        Options =
        [
            CommonOptions.Data,
            CommonOptions.MastersDirOfPlugin,
            new("--type", "Only these record types, with commas between them (BOOK,MESG).", Accepts.RecordType)
                { What = "record types, comma-separated (BOOK,MESG)", Example = "LCTN", Separator = ',', ValueName = "record types" },
            new("--lint", "Report typos and wording slips in the text instead of listing it. The built-in rules know English only.", Accepts.Switch),
            new("--lint-rules", "Your own words and patterns to refuse, each with a message: a text file with one rule per line.", Accepts.File)
                { What = "a text file with one rule per line", Example = "words.txt", Needs = ["--lint"] },
            new("--lint-only", $"Only these built-in rules, with commas between them: {string.Join(", ", TextLint.AllRules)}. The rule title-case runs only when it is named here.", Accepts.Text)
                { What = "rule names, comma-separated", Example = "misspelling", Separator = ',', ValueName = "rules", Needs = ["--lint"] },
            new("--lint-fail", "A finding fails the check, for a release script.", Accepts.Switch) { Needs = ["--lint"] },
            new("--languages", "Read the plugin's string files in every language, and report the strings that a language lacks and each record's text in one language.", Accepts.Switch)
                { Excludes = ["--lint", Export] },
            new("--lang", "With --languages, which it turns on: the language the records' text is shown in, as a file code (fr) or a name (French).", Accepts.Text)
                { What = "a language", Example = "fr", ValueName = "language", Default = "en", Excludes = ["--lint", Export, "--string-id"] },
            new("--string-id", "Find one string ID in the plugin's string files: which file holds it, and its text in each language.", Accepts.Text)
                { What = "a string ID, as 0xDF62 or 57186", Example = "0xDF62", ValueName = "ID", Excludes = ["--lint", Export, "--type", "--lang"] },
            new("--used-by", "With --string-id: also read the records, and name those that use the string.", Accepts.Switch) { Needs = ["--string-id"] },
            new("--max", "With --lint, --languages or --string-id, print at most this many rows of each list. 0 prints them all. The JSON is never cut.", Accepts.Integer)
                { What = "a number of rows (0 = all)", Example = "20", Minimum = 0, Default = $"{DefaultMax}", Needs = ["--lint", "--languages", "--lang", "--string-id"] },
            new(Export, "Write every text of the plugin to this new file, a table with an empty Translation column, instead of listing the text. edit --import-text puts the filled table into the plugin. " +
                        "An existing file is never replaced, and a localized plugin is refused.", Accepts.File)
                { What = "a new file name", Example = "MyMod-texts.tsv", ValueName = "new table", Output = true, Excludes = ["--lint", "--out"] },
            new("--json", "Print one JSON object instead of the text.", Accepts.Switch),
            new("--out", "Write the text (or the JSON) to this file, replacing it, and print only the counts. A mod file, a program, an .ini, " +
                         "a loose asset, a link to one, the --log file or a folder is refused.", Accepts.File)
                { What = "a file name", Example = "mod-text.txt", Output = true },
            CommonOptions.QuietHeading,
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        Returns =
        [
            new(OutputKind.Text, "stdout"),
            new(OutputKind.Json, "stdout") { With = ["--json"] },
            new(OutputKind.Text, "--out") { With = ["--out"] },
            new(OutputKind.Json, "--out") { With = ["--out", "--json"] },
            new(OutputKind.Tsv, Export) { With = [Export] },
        ],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The strings were listed. There can be none. With --lint: the text was checked, and a finding is a warning."),
            new(1, ExitResult.Attention, "With --lint-fail: there is a finding. With --languages: a language lacks a string. With --string-id: no string file holds it."),
            new(2, ExitResult.Failed, "It could not run, or with --lint-fail there is no finding but something couldn't be checked, or with --languages or --string-id something couldn't be read."),
        ],
    };

    const string Export = "--export";

    /// <summary>The rows of each list that --lint and --languages print by default (--max changes it).</summary>
    public const int DefaultMax = 100;

    /// <summary>One string of a record: its path (Name, MenuButtons[2].Text), its text, and for a changed override the
    /// master's text (null when the master has no string there).</summary>
    internal sealed record Str(string Field, string Text, string? Was);

    internal const string KindNew = "new", KindChanged = "changed", KindNoMaster = "no master";
    /// <summary>How the text output shows a string an override cleared (its JSON text is "").</summary>
    internal const string NoText = "(no text)";

    /// <summary>One listed record: an own record (new), an override that changes strings (changed), or an override
    /// with no master version to compare (no master: every string listed).</summary>
    internal sealed record Rec(string Type, string FormKey, string? EditorId, string Kind, List<Str> Strings);

    internal sealed class PluginText
    {
        public required string Name;
        public bool Localized;
        public string? Warning;
        public string? MasterWarning;   // a localized master whose strings all read as empty (0.28.0 code review round 2)
        public string? FromArchive;
        public List<Rec> Records = new();
        public List<string> Unread = new();
        public int Strings => Records.Sum(r => r.Strings.Count);
        public int New => Records.Count(r => r.Kind == KindNew);
        public int Changed => Records.Count(r => r.Kind == KindChanged);
        public int NoMaster => Records.Count(r => r.Kind == KindNoMaster);
    }

    public static int Run(string[] a, string version, string byline)
    {
        bool json = a.Contains("--json");
        try
        {
            var code = RunLogged(a, version, byline, out var resultPrinted, out var cantWhy);
            if (code == 2 && !resultPrinted) CannotRun(json, version, cantWhy);
            return code;
        }
        catch (Exception e)
        {
            Console.WriteLine(Fatal.ResultLine(e, () => json
                ? CannotRunJson(version, $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}")
                : $"RESULT: CANNOT CHECK ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])})"));
            Fatal.AfterResult(() =>
            {
                Console.Error.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log sf-mod-check-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { Log.Close(); }
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    static void CannotRun(bool json, string version, string why) =>
        Console.WriteLine(json ? CannotRunJson(version, why) : $"RESULT: CANNOT CHECK ({why})");

    static string CannotRunJson(string version, string why) => new JsonObject
    {
        ["tool"] = "sf-mod-check text", ["version"] = version, ["result"] = "cannot run", ["error"] = why,
    }.ToJsonString(Indented);

    static int RunLogged(string[] a, string version, string byline, out bool resultPrinted, out string cantWhy)
    {
        resultPrinted = false;
        cantWhy = "bad arguments; see the message above";
        string? target = null, logFile = null, typeArg = null, outFile = null, exportFile = null;
        bool quiet = false, verbose = false, json = false;
        bool lint = false, lintFail = false;   // 0.36.1: --lint (TextLint.cs)
        string? lintRules = null, lintOnly = null;
        int? max = null;
        bool languages = false, usedBy = false;   // 0.37.1: --languages and --string-id (Languages.cs)
        string? lang = null;
        uint? stringId = null;
        using var input = new LoadOrderInput(allowPlugin: true, ArchiveInput.Use.PluginsOnly, "text", positionalPlugin: true);
        var reader = new OptionReader(Spec);
        input.Register(reader, "--data", "--masters-dir");
        reader.Refuse(o => new($"text doesn't take {o}: give the plugin or archive itself as the first argument " +
                               "(sf-mod-check text MyMod.esm), and say where its masters are with --masters-dir or --data.", $"text doesn't take {o}"),
            "--plugin", "--plugins", "--mo2", "--profile", "--extra-data");
        reader.Value("--type", v => { typeArg = v; });
        reader.Switch("--lint", () => lint = true);
        reader.Switch("--lint-fail", () => lintFail = true);
        reader.Value("--lint-rules", v => { lintRules = v; });
        reader.Value("--lint-only", v => { lintOnly = v; });
        reader.Value("--max", v =>
        {
            if (!int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                return new($"--max needs a whole number of rows, 0 or more (0 lists them all), not \"{SafeText.OneLine(v)}\".", "--max needs a whole number");
            max = n;
            return null;
        });
        reader.Switch("--languages", () => languages = true);
        reader.Value("--lang", v =>
        {
            lang = Languages.Code(v);
            return lang != null ? null : new($"--lang: \"{SafeText.OneLine(v)}\" isn't a language of the game's string files. Give one of {string.Join(", ", Languages.GameCodes)}, or a name such as French.", $"--lang: unknown language {SafeText.OneLine(v)}");
        });
        reader.Value("--string-id", v =>
        {
            bool hex = v.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            if (!uint.TryParse(hex ? v[2..] : v, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                return new($"--string-id needs a string ID, as a hex number that starts with 0x (0xDF62) or a decimal number (57186), not \"{SafeText.OneLine(v)}\".", "--string-id needs a string ID");
            stringId = n;
            return null;
        });
        reader.Switch("--used-by", () => usedBy = true);
        reader.Value("--out", v => { outFile = v; });
        reader.Value(Export, v => { exportFile = v; });
        reader.Value("--log", v => { logFile = v; });
        reader.Switch("--json", () => json = true);
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Argument(v =>
        {
            if (target != null) return new($"text takes one plugin or archive: got {SafeText.OneLine(target)} and {SafeText.OneLine(v)}. Run it once for each.", "more than one plugin or archive given");
            target = v;
            return null;
        });
        if (reader.Read(a, out var help) is { } problem)
        {
            problem.Print(Usage);
            cantWhy = problem.Why ?? cantWhy;
            return 2;
        }
        if (help) { Console.WriteLine(Usage); return 0; }
        if (target == null)
        {
            Console.Error.WriteLine("text needs a plugin or a mod archive: sf-mod-check text MyMod.esm");
            Console.Error.WriteLine(Usage);
            cantWhy = "no plugin or archive given";
            return 2;
        }
        var languagesBy = stringId != null ? "--string-id" : lang != null ? "--lang" : languages ? "--languages" : null;   // the option that asked for the string files
        languages = languagesBy != null;
        if (!lint && (lintRules != null ? "--lint-rules" : lintOnly != null ? "--lint-only" : lintFail ? "--lint-fail" : null) is { } needsLint)
        {
            Console.Error.WriteLine($"{needsLint} goes with --lint, which checks the text instead of listing it: add --lint, or leave out {needsLint}.");
            cantWhy = $"{needsLint} without --lint";
            return 2;
        }
        if (max != null && !lint && !languages)
        {
            Console.Error.WriteLine("--max goes with --lint, --languages or --string-id: the plain list is never cut. Add one of them, or leave out --max.");
            cantWhy = "--max without --lint, --languages or --string-id";
            return 2;
        }
        if (usedBy && stringId == null)
        {
            Console.Error.WriteLine("--used-by goes with --string-id, which finds one string: add --string-id <ID>, or leave out --used-by.");
            cantWhy = "--used-by without --string-id";
            return 2;
        }
        if (languages && (lint ? "--lint" : exportFile != null ? Export : null) is { } notWithLanguages)
        {
            Console.Error.WriteLine($"{languagesBy} and {notWithLanguages} don't go in one run: run text once for each.");
            cantWhy = $"{languagesBy} with {notWithLanguages}";
            return 2;
        }
        if (stringId != null && (typeArg != null ? "--type" : lang != null ? "--lang" : null) is { } notWithId)
        {
            Console.Error.WriteLine($"--string-id looks in the string files of every language and shows each one's text, so {notWithId} doesn't go with it: leave out {notWithId}.");
            cantWhy = $"--string-id with {notWithId}";
            return 2;
        }
        if (exportFile != null && (lint ? "--lint" : outFile != null ? "--out" : null) is { } notWithExport)
        {
            Console.Error.WriteLine($"{Export} and {notWithExport} don't go in one run: run text once for each.");
            cantWhy = $"{Export} with {notWithExport}";
            return 2;
        }
        HashSet<string>? types = null;
        if (typeArg != null)
        {
            types = new(StringComparer.Ordinal);
            foreach (var part in typeArg.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var t = part.ToUpperInvariant();
                if (!FindCommand.Signature.IsMatch(t) || !FindCommand.KnownSigs.Value.Contains(t))
                {
                    Console.Error.WriteLine($"--type: \"{SafeText.OneLine(part)}\" isn't a Starfield record type. Known types: {string.Join(", ", FindCommand.KnownSigs.Value.Order(StringComparer.Ordinal))}.");
                    cantWhy = $"unknown record type {SafeText.OneLine(t)}";
                    return 2;
                }
                types.Add(t);
            }
            if (types.Count == 0)
            {
                Console.Error.WriteLine("--type needs at least one record type, for example --type BOOK,MESG.");
                cantWhy = "--type with no record type";
                return 2;
            }
        }
        if (outFile != null && (OutGuard.Problem(outFile, "--out", "a text or JSON file", json ? "text.json" : "text.txt")
                                ?? (logFile != null ? OutGuard.Same(outFile, "--out", logFile, "the --log file", json ? "text.json" : "text.txt") : null)
                                ?? (lintRules != null ? OutGuard.Same(outFile, "--out", lintRules, "the --lint-rules file", json ? "text.json" : "text.txt") : null)) is { } og)
        {
            Console.Error.WriteLine(og.Message);
            cantWhy = og.Why;
            return 2;
        }
        if (exportFile != null && (OutGuard.Problem(exportFile, Export, "a table of texts", "MyMod-texts.tsv")
                                   ?? (logFile != null ? OutGuard.Same(exportFile, Export, logFile, "the --log file", "MyMod-texts.tsv") : null)
                                   ?? (File.Exists(exportFile) ? ($"{Export} {SafeText.OneLine(exportFile)} exists already, and it can hold a translation: give a new file name, or move the old file away first.", $"the {Export} file exists already") : null)) is { } eg)
        {
            Console.Error.WriteLine(eg.Item1);
            cantWhy = eg.Item2;
            return 2;
        }
        var pluginArg = new[] { "--plugin", target };
        int at = 0;
        if (input.TryOption(pluginArg, ref at, Usage) != true) return 2;

        if (!quiet && !json) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        if (logFile != null && Log.ToFile(logFile, lintRules == null ? [] : [(lintRules, "the --lint-rules file")]) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
        Log.Write($"sf-mod-check {version} text on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");
        if (!input.Resolve(out var why)) { cantWhy = why; return 2; }

        var sw = Stopwatch.StartNew();
        LoadOrderSetup lo;
        try { lo = input.Build(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            cantWhy = $"the plugin and its masters can't be read: {e.GetType().Name}";
            Console.Error.WriteLine($"can't read the plugin and its masters: {e.Message} Check that this account can read them, close any program that has a plugin open (xEdit, the Creation Kit), and try again.");
            Log.Write($"stopped: reading the load order: {e}");
            return 2;
        }
        try
        {
            Log.Write($"loaded {lo.Plugins.Count} plugins, {lo.ProblemCounts}");
            lo.LogProblems();
            var wanted = input.ArchivePlugins.Count > 0
                ? new HashSet<string>(input.ArchivePlugins, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>([Path.GetFileName(input.Plugin!)], StringComparer.OrdinalIgnoreCase);
            var targets = lo.Plugins.Where(p => wanted.Contains(p.FileName)).ToList();
            if (targets.Count == 0)
            {
                cantWhy = "the plugin can't be opened";
                Console.Error.WriteLine($"can't open {string.Join(", ", wanted.Select(SafeText.OneLine))}: {string.Join("; ", lo.Problems.Select(SafeText.OneLine))}");
                Log.Write("stopped: no wanted plugin opened");
                return 2;
            }
            if (exportFile != null)
            {
                var stop = targets.Count > 1 ? ($"{SafeText.OneLine(target)} holds {targets.Count} plugins, and a table is for one: unpack it, and run text {Export} on each plugin.", "more than one plugin to export")
                    : IsLocalized(targets[0]) ? ($"{SafeText.OneLine(targets[0].FileName)} is localized: its text is in Strings\\{SafeText.OneLine(Path.GetFileNameWithoutExtension(targets[0].FileName))}_<language>.STRINGS, .DLSTRINGS and .ILSTRINGS, not in the plugin. Translate those files instead, for example with a strings editor.", "the plugin is localized")
                    : ((string Message, string Why)?)null;
                if (stop is { } s) { Console.Error.WriteLine(s.Message); cantWhy = s.Why; return 2; }
                foreach (var l in lo.ProblemLines) if (!quiet && !json) Console.Error.WriteLine($"note: {l}");
                if (!WriteTable(targets[0], lo, types, exportFile, json, version, out resultPrinted, out cantWhy)) return 2;
                Log.Write($"exit code 0, {sw.Elapsed.TotalSeconds:F1} s");
                return 0;
            }
            var archiveName = input.PluginArchive is { } arc ? Path.GetFileName(arc) : null;
            var all = new List<PluginText>();
            foreach (var t in languages ? [] : targets)
            {
                Analyzer.Where = $"listing the text of {t.FileName}";
                var psw = Stopwatch.StartNew();
                var pt = Collect(t, lo, types);
                if (archiveName != null) pt.FromArchive = archiveName;
                all.Add(pt);
                Log.Write($"text: {t.FileName}: {pt.Strings} strings in {pt.Records.Count} records ({pt.New} new, {pt.Changed} changed, {pt.NoMaster} with no master version), {psw.Elapsed.TotalSeconds:F1} s");
            }
            foreach (var l in lo.ProblemLines) if (!quiet && !json) Console.Error.WriteLine($"note: {l}");
            var result = ResultText(all);
            int code = 0;
            string body;
            if (languages)
            {
                var read = new List<Languages.Result>();
                foreach (var t in targets)
                {
                    Analyzer.Where = $"reading the string files of {t.FileName}";
                    var r = Languages.Read(new(t.Path, DataFolder.AssetDirOf(t.Path), stringId == null || usedBy ? t : null, lang, stringId, types) { Archive = archiveName });
                    if (r.RecordsRead) r.NotChecked.AddRange(lo.NotRead.Where(l => l.StartsWith(SafeText.OneLine(t.FileName) + ": ", StringComparison.OrdinalIgnoreCase)));
                    read.Add(r);
                }
                foreach (var w in wanted.Where(w => !targets.Any(t => t.FileName.Equals(w, StringComparison.OrdinalIgnoreCase)))) read.Add(Languages.NotOpened(w, "can't be opened"));
                // the plugin that gave the exit code comes first: one not read, then one that lacks a string; for an ID, one that holds it
                int Rank(Languages.Result r) => stringId != null && r.ExitCode < 2 ? 1 - r.ExitCode : r.ExitCode;
                var ordered = read.OrderByDescending(Rank).ToList();
                code = ordered[0].ExitCode;
                result = string.Join(" | ", ordered.Select(Languages.Summary));
                body = json ? LanguagesJson(version, read, code, result, lo) : LanguagesBody(version, lo.OrderSource, read, max ?? DefaultMax, quiet && outFile == null);
            }
            else if (lint)
            {
                Analyzer.Where = "checking the wording of the text";
                var r = TextLint.Run(all, lo, new TextLintSettings { RulesFile = lintRules, Fail = lintFail,
                    Rules = lintOnly?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(x => x.ToLowerInvariant()).ToList() });
                if (r.Verdict == TextLintVerdict.CannotRun) { cantWhy = TextLint.Summary(r); Log.Write($"stopped: {cantWhy}"); return 2; }
                foreach (var w in wanted.Where(w => !targets.Any(t => t.FileName.Equals(w, StringComparison.OrdinalIgnoreCase)))) r.NotChecked.Add($"{w}: the plugin can't be opened");
                (var word, code) = r.Verdict switch
                {
                    TextLintVerdict.Clean => ("OK", 0), TextLintVerdict.Warnings => ("WARNINGS", 0), TextLintVerdict.Failed => ("FAIL", 1),
                    _ => ("NOT ALL CHECKED", lintFail ? 2 : 0),
                };
                result = $"{word} ({TextLint.Summary(r)})";
                body = json ? LintJson(version, all, r) : LintBody(version, lo.OrderSource, r, max ?? DefaultMax, quiet && outFile == null);
            }
            else body = json ? Json(version, all, lo) : TextBody(version, lo.OrderSource, all, quiet && outFile == null);
            if (outFile != null)
            {
                try { File.WriteAllText(outFile, body, new UTF8Encoding(false)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    Console.Error.WriteLine($"can't write {SafeText.OneLine(outFile)}: {e.Message}");
                    cantWhy = "the --out file can't be written";
                    return 2;
                }
                resultPrinted = true;
                Console.WriteLine(lint || languages ? $"Wrote {SafeText.OneLine(Path.GetFullPath(outFile))}."
                    : $"Wrote {SafeText.OneLine(Path.GetFullPath(outFile))}: {Plural(all.Sum(p => p.Strings), "string", "strings")} in {Plural(all.Sum(p => p.Records.Count), "record", "records")}.");
                Console.WriteLine("RESULT: " + result);
            }
            else
            {
                resultPrinted = true;
                if (json) Console.WriteLine(body);
                else
                {
                    if (languages && LosesLetters(body, Console.Out.Encoding))
                        Console.Error.WriteLine("note: this console can't show some letters of these languages and prints ? for them. --out <file> or --json has every letter.");
                    Console.Write(body);
                    Console.WriteLine("RESULT: " + result);
                }
            }
            Log.Write($"result: {result}, exit code {code}, {sw.Elapsed.TotalSeconds:F1} s");
            return code;
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    /// <summary>--export: writes the table and prints the result. False with the reason when the file can't be written.</summary>
    static bool WriteTable(PluginInfo t, LoadOrderSetup lo, HashSet<string>? types, string path, bool json, string version, out bool printed, out string why)
    {
        Analyzer.Where = $"finding the texts of {t.FileName}";
        (printed, why) = (false, $"the {Export} file can't be written");
        var bytes = File.ReadAllBytes(t.Path);
        var masters = lo.Plugins.ToDictionary(p => p.FileName, p => RawHeader.Read(p.Path)?.Style ?? Style.Full, StringComparer.OrdinalIgnoreCase);
        var ids = new IdMap(t.FileName, PluginEdit.Layout(bytes).Style, t.Masters.Select(m => (m, masters.GetValueOrDefault(m, Style.Full))));
        var (texts, unsure) = TextPlaces.Find(bytes, ids, t, (r, _) => types?.Contains(r.Sig) != false);
        texts = [.. texts.OrderBy(p => p.Rec.Sig, StringComparer.Ordinal)];   // by type as in the list, each type in the plugin's own order
        try { TextTable.Write(path, texts); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"can't write {SafeText.OneLine(path)}: {SafeText.OneLine(e.Message)}");
            return false;
        }
        var full = Path.GetFullPath(path);
        int records = texts.Select(p => p.Rec.Offset).Distinct().Count();
        foreach (var u in unsure) Log.Write($"text: not exported: {u}");
        printed = true;
        if (json)
            Console.WriteLine(new JsonObject
            {
                ["tool"] = "sf-mod-check text", ["version"] = version, ["result"] = "done", ["plugin"] = t.FileName, ["export"] = full,
                ["texts"] = texts.Count, ["records"] = records,
                ["notExported"] = new JsonArray(unsure.Select(u => (JsonNode)u).ToArray()),
                ["loadOrderProblems"] = new JsonArray(lo.Problems.Select(p => (JsonNode)p).ToArray()),
                ["recordsNotRead"] = new JsonArray(lo.NotRead.Select(p => (JsonNode)p).ToArray()),
            }.ToJsonString(Indented));
        else
        {
            Console.WriteLine($"Wrote {SafeText.OneLine(full)}: {Plural(texts.Count, "text", "texts")} in {Plural(records, "record", "records")}. Fill in its Translation column, then run: sf-mod-check edit <plugin> --out <new plugin> {TextImport.Option} <table>");
            foreach (var u in unsure.Take(LongList.Listed)) Console.WriteLine($"WARNING: not exported: {SafeText.OneLine(u)}");
            if (unsure.Count > LongList.Listed) Console.WriteLine($"  and {unsure.Count - LongList.Listed} more (--json or --log names every one)");
            Console.WriteLine($"RESULT: text: exported {Plural(texts.Count, "text", "texts")} in {Plural(records, "record", "records")} of {SafeText.OneLine(t.FileName)}{(unsure.Count > 0 ? $"; WARNING: {unsure.Count} not exported" : "")}");
        }
        return true;
    }

    static string Plural(int n, string one, string many) => n == 1 ? $"{n} {one}" : $"{n} {many}";

    internal static string ResultText(List<PluginText> all)
    {
        int strings = all.Sum(p => p.Strings), records = all.Sum(p => p.Records.Count);
        int added = all.Sum(p => p.New), changed = all.Sum(p => p.Changed), noMaster = all.Sum(p => p.NoMaster);
        var r = $"text: {Plural(strings, "string", "strings")} in {Plural(records, "record", "records")} ({added} new, {changed} changed" +
                (noMaster > 0 ? $", {noMaster} with no master version" : "") + $") in {string.Join(", ", all.Select(p => SafeText.OneLine(p.Name)))}";
        foreach (var p in all.Where(p => p.Warning != null)) r += $"; WARNING: {SafeText.OneLine(p.Name)}'s string files weren't found";
        foreach (var p in all.Where(p => p.MasterWarning != null)) r += $"; WARNING: the string files of {SafeText.OneLine(p.Name)}'s masters weren't found";
        return r;
    }

    internal static bool IsLocalized(PluginInfo p) => (Convert.ToInt64(p.Mod.ModHeader.Flags) & Flags.Localized) != 0;

    internal static string SigOf(IMajorRecordGetter r) =>
        Checker.SigsOf(r.GetType())?.Order(StringComparer.Ordinal).FirstOrDefault() ?? Analyzer.TypeShort(r.GetType());

    internal static string? EditorIdOf(IMajorRecordGetter r)
    {
        try { return r.EditorID; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
    }

    /// <summary>One plugin's strings: its new records' and the changes of its overrides, against the winning version
    /// among its masters (the master closure's link cache, as summary's ITM check).</summary>
    internal static PluginText Collect(PluginInfo t, LoadOrderSetup lo, HashSet<string>? types)
    {
        var pt = new PluginText { Name = t.FileName, Localized = IsLocalized(t) };
        var self = t.Mod.ModKey;
        var seen = new HashSet<FormKey>();
        var news = new List<IMajorRecordGetter>();
        var overrides = new List<IMajorRecordGetter>();
        var reported = new HashSet<string>(StringComparer.Ordinal);
        int walked = 0;
        RecordWalk.Each(t, rec =>
        {
            walked++;
            if (!seen.Add(rec.FormKey)) return;
            if (types != null && !types.Contains(SigOf(rec))) return;
            if (rec.IsDeleted) return;   // a deleted record shows no text
            (rec.FormKey.ModKey == self ? news : overrides).Add(rec);
        }, (what, err) =>
        {
            while (err is System.Reflection.TargetInvocationException { InnerException: { } inner }) err = inner;
            if (reported.Add(what)) pt.Unread.Add($"its {what} records could not be read, so their text is not listed ({SfModCheck.Conflict.Impact.Summary(err)})");
        });

        // the strings seen, empty ones too: a localized plugin whose every string reads as empty lacks its string files
        int seenStrings = 0, nonEmpty = 0;
        // a string of the plugin's own that can't be read (0.36.1: named in the report, not only in the log)
        void NotRead(string what) { if (reported.Add(what)) pt.Unread.Add(what); }
        var listed = new Dictionary<FormKey, Rec>();
        foreach (var r in news)
        {
            var strs = Strings(r, ref seenStrings, ref nonEmpty, NotRead);
            if (strs.Count > 0) listed[r.FormKey] = new Rec(SigOf(r), r.FormKey.ToString(), EditorIdOf(r), KindNew, strs);
        }

        var closure = MasterClosure(t, lo);
        var cache = lo.Plugins.Where(p => closure.Contains(p.FileName)).Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache();
        var paired = new HashSet<FormKey>();
        int pairs = 0;
        // the strings of master versions from a localized master: if every one reads as empty, its string files are missing
        var localizedMasters = lo.Plugins.Where(p => closure.Contains(p.FileName) && IsLocalized(p)).Select(p => p.Mod.ModKey).ToHashSet();
        // counted for each master, so one master's missing files aren't hidden by another's (0.28.0 code review round 4)
        var masterCounts = new Dictionary<ModKey, (int Seen, int NonEmpty)>();
        // A partial-form master version (ShatteredSpace.esm's EDID-only quests) holds only some fields, and the game reads
        // the rest from the version under it (as Rules.FullQuest for check): each top-level field's strings come from the
        // newest version that holds that field, down to the newest full one (0.28.0 code review round 3).
        List<Str> MasterStrings(IMajorRecordGetter master, ref int s, ref int n)
        {
            var result = Strings(master, ref s, ref n);
            if (!IsPartialForm(master)) return result;
            var held = result.Select(x => TopField(x.Field)).ToHashSet(StringComparer.Ordinal);
            var under = new List<Str>();
            int s2 = 0, n2 = 0;
            try
            {
                var versions = master is ICellGetter
                    ? cache.ResolveAll<ICellGetter>(master.FormKey).Cast<IMajorRecordGetter>()
                    : cache.ResolveAll(master.FormKey, master.Registration.GetterType);
                foreach (var v in versions.Skip(1))   // the first is the winning version, master itself
                {
                    var add = Strings(v, ref s2, ref n2).Where(x => !held.Contains(TopField(x.Field))).ToList();
                    under.AddRange(add);
                    held.UnionWith(add.Select(x => TopField(x.Field)));
                    if (!IsPartialForm(v)) break;
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                // the partial form's own strings are still the master's (0.28.0 code review round 4)
                Log.Write($"text: {master.FormKey}: the versions under the partial-form master version could not be read, so only its own strings are compared ({e.GetType().Name})");
                return result;
            }
            result.AddRange(under);
            s += s2; n += n2;
            Log.Write($"text: {master.FormKey}: the winning master version is a partial form, so its left-out strings are read from the versions under it");
            return result;
        }
        void Compared(IMajorRecordGetter ov, IMajorRecordGetter master)
        {
            if (!paired.Add(ov.FormKey)) return;
            pairs++;
            int mSeen = 0, mNonEmpty = 0;
            var was = MasterStrings(master, ref mSeen, ref mNonEmpty);
            if (localizedMasters.Contains(master.FormKey.ModKey))
            {
                var c = masterCounts.GetValueOrDefault(master.FormKey.ModKey);
                masterCounts[master.FormKey.ModKey] = (c.Seen + mSeen, c.NonEmpty + mNonEmpty);
            }
            // a string the master has and the override doesn't (cleared, or its field or list entry left out): the player
            // loses that text, so it is listed with no text and the master's as "was" (0.28.0 step 5). Not for a partial
            // form, whose left-out fields come from the master in the game, and not for a localized plugin, whose string
            // that can't be looked up reads as empty too (0.28.0 code review round 1).
            bool partial = IsPartialForm(ov);
            if (partial) Log.Write($"text: {ov.FormKey}: a partial form, so the master strings it leaves out are not listed as cleared");
            var changed = Changes(was, Strings(ov, ref seenStrings, ref nonEmpty, NotRead), cleared: !partial && !pt.Localized);
            if (changed.Count > 0) listed[ov.FormKey] = new Rec(SigOf(ov), ov.FormKey.ToString(), EditorIdOf(ov) ?? EditorIdOf(master), KindChanged, changed);
        }
        try
        {
            var (_, notCompared) = Overrides.FindItms(t.Mod, overrides, cache, stored: null, Compared);
            if (notCompared > 0)
                pt.Unread.Add($"{Plural(notCompared, "override", "overrides")} couldn't be compared with the master version, so their strings are listed in full as \"{KindNoMaster}\"");
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"text: {t.FileName}: the compare with the masters stopped: {e}");
            pt.Unread.Add($"the overrides could not all be compared with their masters ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])})");
        }
        // an override with no master version of the same type (or one that couldn't be compared): every string listed
        foreach (var ov in overrides)
        {
            if (paired.Contains(ov.FormKey)) continue;
            var strs = Strings(ov, ref seenStrings, ref nonEmpty, NotRead);
            if (strs.Count > 0) listed[ov.FormKey] = new Rec(SigOf(ov), ov.FormKey.ToString(), EditorIdOf(ov), KindNoMaster, strs);
        }
        // in signature order, each type's records in the plugin's own order
        var order = news.Concat(overrides).Select((r, i) => (r.FormKey, i)).ToDictionary(x => x.FormKey, x => x.i);
        pt.Records = listed.OrderBy(kv => kv.Value.Type, StringComparer.Ordinal).ThenBy(kv => order[kv.Key]).Select(kv => kv.Value).ToList();
        if (pt.Localized && seenStrings > 0 && nonEmpty == 0)
            pt.Warning = $"{t.FileName} is localized but every one of its {Plural(seenStrings, "string", "strings")} reads as empty: its string files weren't found. " +
                         $"They belong in Strings\\{Path.GetFileNameWithoutExtension(t.FileName)}_en.STRINGS (and .DLSTRINGS, .ILSTRINGS) next to the plugin, or in its Main BA2.";
        var missing = masterCounts.Where(kv => kv.Value.Seen > 0 && kv.Value.NonEmpty == 0).ToDictionary(kv => kv.Key, kv => kv.Value.Seen);
        if (missing.Count > 0)
        {
            var names = lo.Plugins.Where(p => missing.ContainsKey(p.Mod.ModKey)).Select(p => p.FileName).ToList();
            pt.MasterWarning = $"every one of the {Plural(missing.Values.Sum(), "string", "strings")} of the master versions it overrides from {string.Join(", ", names)} reads as empty, " +
                               $"so their text is not shown as \"was\": their string files weren't found. They belong in a Strings folder next to each master, or in its Localization BA2.";
        }
        Log.Write($"text: {t.FileName}: {walked} records walked, {news.Count} new and {overrides.Count} overrides kept, {pairs} compared with a master version, " +
                  $"{seenStrings} strings seen ({nonEmpty} not empty)");
        return pt;
    }

    static readonly System.Text.RegularExpressions.Regex ListIndex = new(@"\[\d+\]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>A string path's record field: Stages[0].LogEntries[1].Entry is Stages.</summary>
    internal static string TopField(string field) => field.IndexOfAny(['.', '[']) is var i and >= 0 ? field[..i] : field;

    /// <summary>The strings an override changes against its master's (0.28.0 code review round 1). Strings are grouped
    /// by their path with the list indexes taken out (MenuButtons[].Text), and in a group a text the master has too is
    /// unchanged wherever it sits, so an entry added or left out moves no other. The rest are paired, the same path
    /// first: an override string paired with a master one is changed (the master's text as was), one left over has no
    /// text in the master, and a master string left over is cleared (listed with no text) when cleared is true.</summary>
    internal static List<Str> Changes(List<Str> master, List<Str> ov, bool cleared)
    {
        static string Key(string field) => ListIndex.Replace(field, "[]");
        var left = master.GroupBy(s => Key(s.Field), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        // the same path and text first for every override string, then the same text anywhere in its group, so a string
        // that sits at its master entry's place is never paired elsewhere by an earlier one (0.28.0 code review round 2)
        var rest = new List<Str>();
        foreach (var s in ov)
        {
            if (left.TryGetValue(Key(s.Field), out var l) && l.FindIndex(m => m.Field == s.Field && m.Text == s.Text) is var i and >= 0) l.RemoveAt(i);
            else rest.Add(s);
        }
        var unmatched = new List<Str>();
        foreach (var s in rest)
        {
            if (left.TryGetValue(Key(s.Field), out var l) && l.FindIndex(m => m.Text == s.Text) is var i and >= 0) l.RemoveAt(i);
            else unmatched.Add(s);
        }
        var changes = new List<Str>();
        foreach (var s in unmatched)
        {
            string? old = null;
            if (left.TryGetValue(Key(s.Field), out var l) && l.Count > 0)
            {
                int i = Math.Max(0, l.FindIndex(m => m.Field == s.Field));
                old = l[i].Text;
                l.RemoveAt(i);
            }
            changes.Add(s with { Was = old });
        }
        if (cleared)
            foreach (var m in left.Values.SelectMany(l => l)) changes.Add(new Str(m.Field, "", m.Text));
        return changes;
    }

    /// <summary>The Starfield record types Mutagen 0.54.4 reads as partial forms (`IsPartialFormable => true` in its
    /// Quest, Cell and DialogTopic registrations); the flag is FieldCompare.PartialFormFlag.</summary>
    static readonly HashSet<string> PartialFormable = new(StringComparer.Ordinal) { "QUST", "CELL", "DIAL" };

    /// <summary>Whether an override is a partial form: the fields it leaves out are the master's in the game.</summary>
    internal static bool IsPartialForm(IMajorRecordGetter r) => FieldCompare.IsPartial(r) && PartialFormable.Contains(SigOf(r));

    /// <summary>The master names of p and of their masters, from the load order (as summary's).</summary>
    static HashSet<string> MasterClosure(PluginInfo p, LoadOrderSetup lo)
    {
        var byName = lo.Plugins.ToDictionary(x => x.FileName, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string n)
        {
            if (!seen.Add(n)) return;
            if (byName.TryGetValue(n, out var m)) foreach (var mm in m.Masters) Visit(mm);
        }
        foreach (var m in p.Masters) Visit(m);
        return seen;
    }

    /// <summary>A record's non-empty translated strings by path, in field order (EachString). seen counts every string value
    /// met (empty ones too), nonEmpty the ones with text; notRead gets each value that can't be read and could hold text.</summary>
    internal static List<Str> Strings(IMajorRecordGetter rec, ref int seen, ref int nonEmpty, Action<string>? notRead = null)
    {
        var l = new List<Str>();
        int s = 0, n = 0;
        EachString(rec, (path, ts) =>
        {
            s++;
            var text = ts.String;
            if (string.IsNullOrEmpty(text)) return;
            n++;
            l.Add(new Str(path, text, null));
        }, notRead);
        seen += s;
        nonEmpty += n;
        return l;
    }

    /// <summary>Gives visit each translated string value of a record with its path, empty ones too. Child records are left
    /// out (each is a record of its own), as are padding members; the walk stops at FindTree's depth cap. notRead gets each
    /// value that can't be read (visit's own read included) and could hold text.</summary>
    internal static void EachString(IMajorRecordGetter rec, Action<string, ITranslatedStringGetter> visit, Action<string>? notRead)
    {
        var t = rec.GetType();
        void Skip(string path, Type type, Exception e)
        {
            var what = $"[{rec.FormKey}] {path} can't be read ({e.GetType().Name})";
            Log.Write($"text: {what}");
            if (!HoldsNoText(type)) notRead?.Invoke(what);
        }
        foreach (var p in FieldCompare.Fields(t))
        {
            if (DeepCompare.IsPadding(t, p.Name)) continue;
            object? v;
            try { v = FieldCompare.Get(p, rec); }
            catch (Exception e) when (Fatal.Recoverable(e)) { Skip(p.Name, p.PropertyType, e); continue; }
            Walk(p.Name, v, 0, visit, Skip);
        }
    }

    /// <summary>Whether a field of this type holds no translated string: a number, a link, or a list of those.</summary>
    static bool HoldsNoText(Type t) => t.IsValueType || t == typeof(string) || typeof(IFormLinkGetter).IsAssignableFrom(t) || typeof(IAssetLinkGetter).IsAssignableFrom(t)
                                  || t.IsGenericType && t.GetGenericArguments().All(HoldsNoText);

    static void Walk(string path, object? v, int depth, Action<string, ITranslatedStringGetter> visit, Action<string, Type, Exception> skip)
    {
        switch (v)
        {
            case null: return;
            case ITranslatedStringGetter ts:
                try { visit(path, ts); }
                catch (Exception x) when (Fatal.Recoverable(x)) { skip(path, typeof(ITranslatedStringGetter), x); }
                return;
            case string or IFormLinkGetter or IAssetLinkGetter or IMajorRecordGetter: return;
        }
        var t = v.GetType();
        if (t.IsValueType || t.Namespace?.StartsWith("Mutagen") != true && v is not IEnumerable) return;
        if (depth >= FindTree.MaxDepth) return;
        if (v is IEnumerable e)
        {
            if (v is IEnumerable<byte>) return;
            List<object?> items;
            try { items = e.Cast<object?>().ToList(); }
            catch (Exception x) when (Fatal.Recoverable(x)) { skip(path, t, x); return; }
            for (int i = 0; i < items.Count; i++) Walk($"{path}[{i}]", items[i], depth + 1, visit, skip);
            return;
        }
        foreach (var p in FieldCompare.NestedProperties(t))
        {
            if (DeepCompare.IsPadding(t, p.Name)) continue;
            object? pv;
            try { pv = p.GetValue(v); }
            catch (Exception x) when (Fatal.Recoverable(x)) { skip($"{path}.{p.Name}", p.PropertyType, x); continue; }
            Walk($"{path}.{p.Name}", pv, depth + 1, visit, skip);
        }
    }

    /// <summary>A string's lines, each made safe to print (control characters made visible).</summary>
    static string[] SafeLines(string s) =>
        s.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(x => SafeText.OneLine(x)).ToArray();

    static void PutString(StringBuilder sb, string indent, string label, string text)
    {
        var lines = SafeLines(text);
        sb.Append(indent).Append(label).Append(": ").Append(lines[0]).Append('\n');
        foreach (var more in lines.Skip(1)) sb.Append(indent).Append("  ").Append(more).Append('\n');
    }

    internal static string TextBody(string version, string orderSource, List<PluginText> all, bool quiet)
    {
        var sb = new StringBuilder();
        if (!quiet) sb.Append($"sf-mod-check {version} text of {SafeText.OneLine(orderSource)}\n");
        foreach (var p in all)
        {
            sb.Append('\n');
            sb.Append($"{SafeText.OneLine(p.Name)} ({(p.Localized ? "localized, " : "")}{Plural(p.Strings, "string", "strings")} in {Plural(p.Records.Count, "record", "records")}" +
                      $"{(p.FromArchive != null ? $", from {SafeText.OneLine(p.FromArchive)}" : "")})\n");
            if (p.Warning != null) sb.Append($"  WARNING: {SafeText.OneLine(p.Warning)}\n");
            if (p.MasterWarning != null) sb.Append($"  WARNING: {SafeText.OneLine(p.MasterWarning)}\n");
            foreach (var g in p.Records.GroupBy(r => r.Type))
            {
                sb.Append($"  {g.Key} ({Plural(g.Count(), "record", "records")}, {Plural(g.Sum(r => r.Strings.Count), "string", "strings")})\n");
                foreach (var r in g)
                {
                    sb.Append($"    {r.Type}{(r.EditorId is { Length: > 0 } e ? " " + SafeText.OneLine(e) : "")} [{SafeText.OneLine(r.FormKey)}] {r.Kind}\n");
                    foreach (var s in r.Strings)
                    {
                        PutString(sb, "      ", SafeText.OneLine(s.Field), s.Text.Length == 0 ? NoText : s.Text);
                        if (r.Kind == KindChanged) PutString(sb, "        ", "was", s.Was ?? "(no text in the master)");
                    }
                }
            }
            foreach (var u in p.Unread) sb.Append($"  not read: {SafeText.OneLine(u)}\n");
        }
        return sb.ToString();
    }

    /// <summary>--lint's report without its RESULT line (0.36.1).</summary>
    static string LintBody(string version, string orderSource, TextLintResult r, int max, bool quiet)
    {
        var sb = new StringBuilder();
        if (!quiet) sb.Append($"sf-mod-check {version} text --lint of {SafeText.OneLine(orderSource)}\n\n");
        foreach (var l in TextLint.Lines(r, max)) sb.Append(l).Append('\n');
        return sb.ToString();
    }

    static string LintJson(string version, List<PluginText> all, TextLintResult r)
    {
        var root = new JsonObject
        {
            ["tool"] = "sf-mod-check text", ["version"] = version,
            ["plugins"] = new JsonArray(all.Select(p => (JsonNode)p.Name).ToArray()),
        };
        foreach (var (name, value) in TextLint.Json(r).ToList()) if (name != "error") root[name] = value?.DeepClone();   // a run with an error ends in CannotRun
        return root.ToJsonString(Indented);
    }

    /// <summary>Whether a console with this encoding prints ? for some of the text's letters (Japanese in code page 437).</summary>
    internal static bool LosesLetters(string text, Encoding console) => console.GetString(console.GetBytes(text)).Count(c => c == '?') > text.Count(c => c == '?');

    /// <summary>--languages' and --string-id's report without its RESULT line (0.37.1).</summary>
    static string LanguagesBody(string version, string orderSource, List<Languages.Result> read, int max, bool quiet)
    {
        var sb = new StringBuilder();
        if (!quiet) sb.Append($"sf-mod-check {version} text {(read[0].Id != null ? "--string-id" : "--languages")} of {SafeText.OneLine(orderSource)}\n");
        foreach (var r in read)
        {
            if (!quiet || sb.Length > 0) sb.Append('\n');
            foreach (var l in Languages.Lines(r, max)) sb.Append(l).Append('\n');
        }
        return sb.ToString();
    }

    static string LanguagesJson(string version, List<Languages.Result> read, int code, string summary, LoadOrderSetup lo) => new JsonObject
    {
        ["tool"] = "sf-mod-check text", ["version"] = version,
        ["result"] = code == 2 ? "not checked" : read[0].Id != null ? code == 1 ? "not found" : "found" : code == 1 ? "missing" : "nothing missing",
        ["summary"] = summary,
        ["plugins"] = new JsonArray(read.Select(r => (JsonNode)Languages.Json(r)).ToArray()),
        ["loadOrderProblems"] = new JsonArray(lo.Problems.Select(p => (JsonNode)p).ToArray()),
        ["recordsNotRead"] = new JsonArray(lo.NotRead.Select(p => (JsonNode)p).ToArray()),
    }.ToJsonString(Indented);

    internal static string Json(string version, List<PluginText> all, LoadOrderSetup lo)
    {
        JsonNode Plugin(PluginText p)
        {
            var o = new JsonObject
            {
                ["name"] = p.Name,
                ["localized"] = p.Localized,
            };
            if (p.Warning != null) o["warning"] = p.Warning;
            if (p.MasterWarning != null) o["masterWarning"] = p.MasterWarning;
            if (p.FromArchive != null) o["fromArchive"] = p.FromArchive;
            o["records"] = new JsonArray(p.Records.Select(r => (JsonNode)new JsonObject
            {
                ["type"] = r.Type, ["formKey"] = r.FormKey, ["editorId"] = r.EditorId, ["kind"] = r.Kind,
                ["strings"] = new JsonArray(r.Strings.Select(s =>
                {
                    var so = new JsonObject { ["field"] = s.Field, ["text"] = s.Text };
                    if (r.Kind == KindChanged) so["was"] = s.Was;
                    return (JsonNode)so;
                }).ToArray()),
            }).ToArray());
            o["unread"] = new JsonArray(p.Unread.Select(u => (JsonNode)u).ToArray());
            return o;
        }
        var root = new JsonObject
        {
            ["tool"] = "sf-mod-check text",
            ["version"] = version,
            ["result"] = "done",
            ["plugins"] = new JsonArray(all.Select(Plugin).ToArray()),
            ["loadOrderProblems"] = new JsonArray(lo.Problems.Select(p => (JsonNode)p).ToArray()),
            ["recordsNotRead"] = new JsonArray(lo.NotRead.Select(p => (JsonNode)p).ToArray()),
        };
        return root.ToJsonString(Indented);
    }
}
