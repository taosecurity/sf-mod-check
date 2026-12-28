// sf-mod-check spec-check: the command line of SpecCheck.cs. Read only.
//   sf-mod-check spec-check <plugin> <spec file> [--max <n>] [--data <Data folder>] [--masters-dir <folder>]... [--json]
//                           [--quiet] [--verbose] [--log <file>]
// Exit 0 = every record of the spec matches; 1 = one is different or missing; 2 = an error in the spec, something that
// couldn't be read, or it could not run. Text ends with one RESULT line; --json prints one object.
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SfModCheck.Conflict;

namespace SfModCheck;

public static class SpecCheckCommand
{
    public const int DefaultMax = 20;

    public const string Usage =
        "usage: sf-mod-check spec-check <plugin> <spec file> [--max <n>] [--data <Data folder>] [--masters-dir <folder>]...\n" +
        "                               [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "  Compares a built plugin with a spec that names records, fields and the values they should have. Says which records\n" +
        "  match, which differ and how, and which are missing, and counts the plugin's records that the spec doesn't name.\n" +
        "  <plugin>      the plugin file; its masters are found in its folder, then each --masters-dir, then --data\n" +
        "  <spec file>   JSON: { \"records\": [ { \"record\": \"MyMug\", \"fields\": { \"Name\": \"Tin Mug\", \"Value\": 10,\n" +
        "                \"Keywords\": { \"holds\": [\"MyKeyword\"] } } } ] }\n" +
        "                or a tab-separated table whose first line is record, field, expected (and optionally type, compare,\n" +
        "                ignore). A record is an EditorID or a FormKey, a field has the name that find prints, and\n" +
        "                List[0].Part or List[Part=value].Part picks an entry. A list in the spec is the whole list in its\n" +
        "                order, \"holds\" asks for some entries of it, and null means empty.\n" +
        "  A partial form (record flag 0x4000) is compared only if it is a cell, topic, location, quest or worldspace. One of\n" +
        "  another type is NOT CHECKED (exit 2).\n" +
        "  --max         how many matching records, and how many records outside the spec, are listed (default 20; 0 lists\n" +
        "                them all). Every record that doesn't match is always listed.\n" +
        "Exit 0 = every record of the spec matches, 1 = a record is different or missing, 2 = an error in the spec, something\n" +
        "couldn't be read, or it could not run.";

    public static readonly CommandSpec Spec = new("spec-check", "Compare a built plugin with the table that described it.")
    {
        Help = "Reads a spec (JSON or a tab-separated table) that names records, fields and the values they should have. Says which records match, which differ " +
               "and how, and which are missing, and counts the plugin's records that the spec doesn't name. A partial form is compared only if it is a cell, topic, location, quest or worldspace. It changes nothing.",
        Arguments =
        [
            new("plugin", "The plugin to check. Its masters are found in its folder, then each --masters-dir, then the Data folder.", Accepts.Plugin) { Required = true },
            new("spec", "The spec: JSON, or a tab-separated table with the columns record, field and expected.", Accepts.File) { Required = true },
        ],
        Options =
        [
            new("--max", "How many matching records, and how many records outside the spec, are listed. 0 lists them all. Problems are always all listed.", Accepts.Integer)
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
            new(0, ExitResult.Ok, "Every record of the spec matches."),
            new(1, ExitResult.Attention, "A record of the spec is different or missing."),
            new(2, ExitResult.Failed, "The spec has an error, something couldn't be read, or it could not run."),
        ],
    };

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static int Run(string[] a, string version, string byline)
    {
        bool json = a.Contains("--json");
        string CannotRun(string why) => json
            ? new JsonObject { ["tool"] = "sf-mod-check spec-check", ["version"] = version, ["result"] = "cannot run", ["error"] = why }.ToJsonString(Indented)
            : $"RESULT: CANNOT CHECK ({why})";
        try
        {
            var code = RunLogged(a, version, byline, out var cantWhy);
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
        finally { Log.Close(); }
    }

    /// <summary>cantWhy: why nothing was compared (the caller prints the RESULT line), or null.</summary>
    static int RunLogged(string[] a, string version, string byline, out string? cantWhy)
    {
        cantWhy = "bad arguments; see the message above";
        string? plugin = null, specFile = null, logFile = null;
        bool quiet = false, verbose = false, json = false;
        int max = DefaultMax;
        using var input = new LoadOrderInput(allowPlugin: true, command: "spec-check", positionalPlugin: true);
        var reader = new OptionReader(Spec);
        input.Register(reader, "--data", "--masters-dir");
        reader.Refuse(o => new($"spec-check reads one plugin and its masters, so it doesn't take {o}: give the plugin file as the first argument, and its masters' folder with --masters-dir or --data.",
                $"spec-check doesn't take {o}"),
            "--plugin", "--plugins", "--mo2", "--profile", "--extra-data");
        reader.Value("--max", v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out max) ? null
            : new ArgProblem($"--max needs a whole number of records, 0 or more (0 lists them all), not \"{SafeText.OneLine(v)}\".", "--max needs a whole number"));
        reader.Value("--log", v => { logFile = v; });
        reader.Switch("--json", () => json = true);
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Argument(v =>
        {
            if (plugin == null) { plugin = v; return null; }
            if (specFile != null) return new($"spec-check compares one plugin with one spec: {SafeText.OneLine(v)} is one argument too many. Run it once for each spec.", "too many arguments");
            specFile = v;
            return null;
        });
        if (reader.Read(a, out var help) is { } problem)
        {
            problem.Print(Usage);
            cantWhy = problem.Why ?? cantWhy;
            return 2;
        }
        if (help) { Console.WriteLine(Usage); cantWhy = null; return 0; }
        if (string.IsNullOrWhiteSpace(plugin) || string.IsNullOrWhiteSpace(specFile))
        {
            Console.Error.WriteLine("spec-check needs the plugin file and the spec file, for example: sf-mod-check spec-check MyMod\\MyMod.esm myspec.json");
            Console.Error.WriteLine(Usage);
            cantWhy = string.IsNullOrWhiteSpace(plugin) ? "no plugin given" : "no spec file given";
            return 2;
        }
        int at = 0;
        if (input.TryOption(["--plugin", plugin], ref at, Usage) != true) return 2;

        if (!quiet && !json) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        if (logFile != null && Log.ToFile(logFile, (specFile, "the spec file")) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
        Log.Write($"sf-mod-check {version} spec-check on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");

        if (SpecCheck.Load(specFile, out var specWhy) is not { } spec)
        {
            Console.Error.WriteLine($"can't use the spec: {specWhy}");
            Log.Write($"stopped: the spec: {specWhy}");
            cantWhy = specWhy;
            return 2;
        }
        if (!input.Resolve(out var why)) { cantWhy = why; return 2; }

        var sw = Stopwatch.StartNew();
        LoadOrderSetup lo;
        try { lo = input.Build(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            cantWhy = $"the plugin or a master can't be read: {e.GetType().Name}";
            Console.Error.WriteLine($"can't read the plugin or a master: {e.Message} Check that this account can read that file or folder, close any program that has a plugin open (such as the Creation Kit), and try again.");
            Log.Write($"stopped: reading the plugins: {e}");
            return 2;
        }
        try
        {
            Log.Write($"loaded {lo.Plugins.Count} plugins, {lo.ProblemCounts}");
            lo.LogProblems();
            if (FindCommand.Unloaded(lo, input.Plugin!) is { } unloaded) { cantWhy = unloaded; return 2; }
            // what can't be read in a master is said in the result when the spec needs it
            var name = Path.GetFileName(input.Plugin!);
            foreach (var l in lo.Problems) Console.Error.WriteLine($"note: load-order problem: {l}");
            foreach (var l in lo.NotRead.Where(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))) Console.Error.WriteLine($"note: records not read in full: {l}");

            var result = SpecCheck.Run(new(lo.Plugins, name, spec));
            cantWhy = null;
            if (json)
            {
                var root = new JsonObject { ["tool"] = "sf-mod-check spec-check", ["version"] = version };
                foreach (var (key, value) in SpecCheck.Json(result)) root[key] = value?.DeepClone();
                root["result"] = result.ExitCode switch { 0 => "matching", 1 => "different", _ => result.Count(SpecStatus.SpecError) > 0 ? "error in the spec" : "not fully checked" };
                Console.WriteLine(root.ToJsonString(Indented));
            }
            else
            {
                foreach (var l in SpecCheck.Lines(result, max)) Console.WriteLine(l);
                Console.WriteLine("RESULT: " + SpecCheck.Summary(result));
            }
            Log.Write($"result: {SpecCheck.Summary(result)}, exit code {result.ExitCode}, {sw.Elapsed.TotalSeconds:F1} s");
            return result.ExitCode;
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }
}
