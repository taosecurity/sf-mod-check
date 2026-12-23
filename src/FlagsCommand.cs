// sf-mod-check flags (0.36.1): what a plugin's header says, and which record flags it sets, by name. Read only.
//   sf-mod-check flags <plugin or archive>... [--record <EditorID or FormKey>] [--type <SIG>] [--max <n>] [--data <Data folder>]
//                      [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]
// RecordFlags.cs reads the plugins' raw bytes and words the report; this file finds the plugins and their masters'
// headers. No load order is built, so a plugin whose masters aren't there is still read, with each one named.
// Exit 0 = every plugin was read, 1 = the record asked for is in none of them, 2 = could not run, or not all was read.
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

public static class FlagsCommand
{
    public const int DefaultMax = 20;

    public const string Usage =
        "usage: sf-mod-check flags <plugin or archive>... [--record <EditorID or FormKey>] [--type <SIG>] [--max <n>]\n" +
        "                          [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "  Says what each plugin's header holds (type, flags, form version, masters, record count, next object ID, author,\n" +
        "  description), lists its deleted records and partial forms, and counts each record flag by record type. The same\n" +
        "  flag number means different things in different types, so names are per type, and a flag whose meaning isn't\n" +
        "  known is shown as its number. A placed object's (REFR) flags other than Persistent and Initially Disabled depend\n" +
        "  on its base object, so they are shown as numbers too.\n" +
        "  <plugin or archive>  a plugin (.esm, .esp or .esl) or a mod archive (.zip, .7z or .rar), one or more. Masters are\n" +
        "               looked up in the plugins' own folders, then each --masters-dir, then the game's Data folder; only\n" +
        "               their headers are read, and one that isn't found is named\n" +
        "  --record     also show each plugin's copy of this record, with its flags\n" +
        "  --type       count and list only records of this four-letter type (--record still searches every type)\n" +
        "  --max        deleted and partial records listed per plugin (default 20; 0 lists them all). --json lists them all.\n" +
        "Exit 0 = every plugin was read, 1 = no plugin has the record asked for, 2 = could not run, or not everything could\n" +
        "be read.";

    public static readonly CommandSpec Spec = new("flags", "Say what a plugin's header holds and which record flags it sets.")
    {
        Help = "Lists the header's facts, the deleted records and the partial forms, and counts each record flag by record type, with its name " +
               "where the meaning is known. It changes nothing.",
        Arguments = [new("plugin", "The plugins or mod archives to read. Their masters are found in their folders, then each --masters-dir, then the Data folder.", Accepts.Plugin, Accepts.Archive)
            { Required = true, Repeatable = true, Extensions = [".esm", ".esp", ".esl", ".zip", ".7z", ".rar"] }],
        Options =
        [
            new("--record", "Also show each plugin's copy of this record, with its flags. Give an EditorID or a FormKey.", Accepts.Record)
                { What = "an EditorID or a FormKey", Example = "000800:MyMod.esm" },
            new("--type", "Count and list only records of this type. --record still searches every type.", Accepts.RecordType) { What = "a four-letter record type", Example = "CELL" },
            new("--max", "Deleted and partial records listed per plugin. 0 lists them all. --json always lists them all.", Accepts.Integer)
                { What = "a number of records (0 = all)", Example = "50", Minimum = 0, Default = $"{DefaultMax}" },
            CommonOptions.Data,
            CommonOptions.MastersDirOfPlugin,
            new("--json", "Print one JSON object.", Accepts.Switch),
            CommonOptions.Quiet,
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Json, "stdout") { With = ["--json"] }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "Every plugin was read."),
            new(1, ExitResult.Attention, "No plugin has the record asked for."),
            new(2, ExitResult.Failed, "It could not run, or a plugin couldn't be read in full."),
        ],
    };

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static int Run(string[] a, string version, string byline)
    {
        bool json = a.Contains("--json");
        string CannotRun(string why) => json
            ? new JsonObject { ["tool"] = "sf-mod-check flags", ["version"] = version, ["result"] = "cannot run", ["error"] = why }.ToJsonString(Indented)
            : $"RESULT: CANNOT CHECK ({why})";
        string? tempDir = null;
        try
        {
            var code = RunLogged(a, version, byline, ref tempDir, out var cantWhy);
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
            if (tempDir != null)
                try { Directory.Delete(tempDir, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"couldn't remove the temp folder {tempDir}: {e.Message}"); }
            Log.Close();
        }
    }

    /// <summary>cantWhy: why nothing was read (the caller prints the RESULT line), or null.</summary>
    static int RunLogged(string[] a, string version, string byline, ref string? tempDir, out string? cantWhy)
    {
        cantWhy = "bad arguments; see the message above";
        var inputs = new List<string>();
        var mastersDirs = new List<string>();
        string? data = null, record = null, type = null, logFile = null;
        bool quiet = false, verbose = false, json = false;
        int max = DefaultMax;
        var reader = new OptionReader(Spec);
        reader.Value("--record", v => { record = v.Trim(); });
        reader.Value("--type", v => { type = v.ToUpperInvariant(); });
        reader.Value("--max", v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out max) ? null
            : new($"--max needs a whole number of records, 0 or more (0 lists them all), not \"{SafeText.OneLine(v)}\".", "--max needs a whole number"));
        reader.Value("--data", v => { data = v; });
        reader.Value("--masters-dir", mastersDirs.Add);
        reader.Value("--log", v => { logFile = v; });
        reader.Switch("--json", () => json = true);
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Argument(v => { inputs.Add(v); return null; });
        if (reader.Read(a, out var help) is { } problem)
        {
            problem.Print(Usage);
            cantWhy = problem.Why ?? cantWhy;
            return 2;
        }
        if (help) { Console.WriteLine(Usage); cantWhy = null; return 0; }
        int Refuse(string why, string message, out string? cant) { Console.Error.WriteLine(message); Log.Write($"stopped: {message}"); cant = why; return 2; }
        if (inputs.Count == 0) return Refuse("no plugin or archive given", "flags needs a plugin or a mod archive: sf-mod-check flags MyMod.esm\n" + Usage, out cantWhy);
        if (type != null && (!FindCommand.Signature.IsMatch(type) || !FindCommand.KnownSigs.Value.Contains(type)))
            return Refuse($"unknown record type {SafeText.OneLine(type)}",
                $"--type needs a Starfield record type of four letters, digits or underscores, such as LCTN, MISC, NPC_ or QUST, not \"{SafeText.OneLine(type)}\".", out cantWhy);
        FormKey? key = null;
        string? editorId = null;
        if (record != null)
        {
            var shown = SafeText.OneLine(record);
            if (FindCommand.EmptyForcedEditorId(record)) return Refuse("an empty EditorID", $"{shown} {FindCommand.EmptyEditorIdText}", out cantWhy);
            editorId = FindCommand.ForcedEditorId(record);
            if (editorId == null && FindCommand.ConsoleId.IsMatch(record))
                return Refuse("a console FormID with flags", $"{shown} is a console FormID, which depends on the game's whole load order, and flags reads only the plugins you give. " +
                    "Give the record's FormKey (six hex digits, a colon and the plugin's file name, for example 000800:MyMod.esm) or its EditorID.", out cantWhy);
            if (editorId == null && record.Contains(':'))
            {
                if (!FormKey.TryFactory(record, out var k))
                    return Refuse("not a FormKey", $"{shown} isn't a FormKey: give six hex digits, a colon and the plugin's file name, for example 01295A:Starfield.esm.", out cantWhy);
                key = k;
            }
            else editorId ??= record;
        }

        if (!quiet && !json) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        if (logFile != null && Log.ToFile(logFile) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
        Log.Write($"sf-mod-check {version} flags on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");

        foreach (var (option, dir) in mastersDirs.Select(d => ("--masters-dir", d)).Concat(data != null ? [("--data", data)] : []))
            if (!Directory.Exists(dir))
                return Refuse($"the {option} folder doesn't exist", $"can't use {option} {SafeText.OneLine(Path.GetFullPath(dir))}: that folder doesn't exist. Check the path (a path with spaces needs quotes).", out cantWhy);
        data = Path.GetFullPath(data ?? DataFolder.Default);

        var plugins = new List<string>();
        foreach (var input in inputs)
        {
            var full = Path.GetFullPath(input);
            var shown = SafeText.OneLine(full);
            if (Directory.Exists(full))
                return Refuse($"{SafeText.OneLine(Path.GetFileName(full))} is a folder", $"can't read {shown}: that is a folder. Give the plugin file itself (.esm, .esp or .esl) or a mod archive (.zip, .7z or .rar).", out cantWhy);
            if (!File.Exists(full))
                return Refuse($"{SafeText.OneLine(Path.GetFileName(full))} doesn't exist", $"can't read {shown}: that file doesn't exist. Check the path (a path with spaces needs quotes).", out cantWhy);
            if (!ArchiveInput.IsArchive(full)) { plugins.Add(DataFolder.CopyPath(full, data)); continue; }
            tempDir ??= Directory.CreateTempSubdirectory("sf-mod-check-flags-").FullName;
            if (ArchiveInput.Open(full, Path.Combine(tempDir, plugins.Count.ToString(CultureInfo.InvariantCulture)), ArchiveInput.Use.PluginsOnly, out var why) is not { } u)
                return Refuse($"{SafeText.OneLine(Path.GetFileName(full))} can't be read", $"can't read {shown}: {why}.", out cantWhy);
            plugins.AddRange(u.Plugins.Select(p => Path.Combine(u.Folder, p)));
        }
        var dirs = plugins.Select(p => Path.GetDirectoryName(p)!).Concat(mastersDirs.Select(Path.GetFullPath)).Append(DataFolder.Plugins(data))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        RawHeader? HeaderOf(string name) => dirs.Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists) is { } path ? RawHeader.Read(path) : null;

        var sw = Stopwatch.StartNew();
        var result = RecordFlags.Read(new(plugins, HeaderOf, type, key, editorId));
        var code = !result.Complete ? 2 : result.AskedForRecord && result.CopiesFound == 0 ? 1 : 0;
        cantWhy = null;
        if (json)
        {
            var root = new JsonObject { ["tool"] = "sf-mod-check flags", ["version"] = version, ["record"] = record };
            foreach (var (name, value) in RecordFlags.Json(result)) root[name] = value?.DeepClone();
            root["result"] = code switch { 0 => "read", 1 => "not found", _ => "not fully read" };
            Console.WriteLine(root.ToJsonString(Indented));
        }
        else
        {
            foreach (var l in RecordFlags.Lines(result, max)) Console.WriteLine(l);
            Console.WriteLine("RESULT: " + RecordFlags.Summary(result));
        }
        Log.Write($"result: {RecordFlags.Summary(result)}, exit code {code}, {sw.Elapsed.TotalSeconds:F1} s");
        return code;
    }
}
