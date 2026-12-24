// sf-mod-check patch proof <patch> (0.37.1): does a patch change only what it is meant to change? It holds the patch's
// overrides against an expectation file (--expect), or writes one from the patch as it is now (--write-expect).
// PatchProof.cs compares and prints; PatchProofFile.cs reads and writes the file. With only the patch given, it reads the
// patch and its masters, as find --plugin does; with a load order, each plugin comes from there.
// Exit 0 = as expected (or the file was written), 1 = not as expected (or written without an override that no master has),
// 2 = something wasn't checked, or it could not run. Ends with one RESULT line, or with --json prints one object.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SfModCheck.Conflict;

namespace SfModCheck;

public static class PatchProofCommand
{
    public const int DefaultMax = 20;

    public const string Usage =
        "usage: sf-mod-check patch proof <patch.esm> --expect <file> | --write-expect <file> [--against <master>]\n" +
        "                                [--masters-dir <folder>]... [--data <Data folder>] [--max <n>] [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "       sf-mod-check patch proof <patch.esm> --expect <file> | --write-expect <file> [--against <master>]\n" +
        "                                [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]] [--data <Data folder>] [--extra-data <folder>] [...]\n" +
        "  Compares each override in the patch with the newest copy of the record among the patch's masters, field by field\n" +
        "  and byte by byte, and lists every change the expectation file doesn't have and every expectation the patch\n" +
        "  doesn't meet. It never changes a plugin.\n" +
        "  --expect <file>        the expectation file (JSON) to hold the patch against\n" +
        "  --write-expect <file>  write an expectation file from the patch as it is now. It describes the patch with its\n" +
        "                         mistakes, so read it before you rely on it. A file that exists is never replaced\n" +
        "  --against <master>     with --write-expect: compare with this master's copy when it has the record. The file\n" +
        "                         keeps the choice\n" +
        "  --max <n>              rows and notes listed (default 20, 0 = all). --json always lists them all\n" +
        "  With only the patch given, its masters are looked up in its own folder, then each --masters-dir, then the game's\n" +
        "  Data folder. With --plugins, --mo2 or --extra-data they come from that load order, which must hold the patch.\n" +
        "Exit 0 = as expected, or the file was written; 1 = not as expected, or written without an override that no master has;\n" +
        "2 = something wasn't checked, or it could not run.";

    static readonly string[] OrderOptions = ["--plugins", "--mo2", "--profile", "--extra-data"];

    public static readonly CommandSpec Spec = new("patch proof", "Check that a patch changes only what it is meant to change.")
    {
        Help = "Compares each override in the patch with the newest copy of the record among the patch's masters, field by field and byte by byte, " +
               "and holds the changes against an expectation file. It never changes a plugin.",
        Arguments = [new("patch", "The patch to check. With only the patch given, it reads the patch and its masters.", Accepts.Plugin) { Required = true }],
        Options =
        [
            new("--expect", "The expectation file (JSON) to hold the patch against.", Accepts.File)
                { What = "an expectation file", Example = "MyPatch-expect.json", Excludes = ["--write-expect", "--against"] },
            new("--write-expect", "Write an expectation file from the patch as it is now. Read it before you rely on it. A file that exists is never replaced.", Accepts.File)
                { What = "a new file name", Example = "MyPatch-expect.json", Output = true, Excludes = ["--expect"] },
            new("--against", "With --write-expect: compare with this master's copy when it has the record. The file keeps the choice.", Accepts.Text)
                { What = "a master's file name", Example = "BaseMod.esm", Default = "the newest copy", Needs = ["--write-expect"], Excludes = ["--expect"] },
            ..LoadOrderInput.Options(),
            CommonOptions.MastersDirOfPlugin with { Excludes = OrderOptions },
            new("--max", "Rows and notes listed. 0 lists them all. --json always lists them all.", Accepts.Integer)
                { What = "a number of rows (0 = all)", Example = "100", Minimum = 0, Default = $"{DefaultMax}" },
            new("--json", "Print one JSON object.", Accepts.Switch),
            CommonOptions.QuietHeading,
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        OneOf = [["--expect", "--write-expect"]],
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Json, "stdout") { With = ["--json"] }, new(OutputKind.Json, "--write-expect") { With = ["--write-expect"] }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The patch is as expected, or the expectation file was written."),
            new(1, ExitResult.Attention, "The patch isn't as expected, or the file was written without an override that no master has."),
            new(2, ExitResult.Failed, "Something wasn't checked, or it could not run."),
        ],
    };

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static int Run(string[] a, string version, string byline)
    {
        bool json = a.Contains("--json");
        try
        {
            var code = RunLogged(a, version, byline, out var cantWhy);
            if (cantWhy != null) CannotRun(json, version, cantWhy);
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

    static void CannotRun(bool json, string version, string why) => Console.WriteLine(json ? CannotRunJson(version, why) : $"RESULT: CANNOT CHECK ({why})");

    static string CannotRunJson(string version, string why) =>
        new JsonObject { ["tool"] = "sf-mod-check patch proof", ["version"] = version, ["result"] = "cannot run", ["error"] = why }.ToJsonString(Indented);

    /// <summary>The run. cantWhy: why it could not run (Run then prints the RESULT line), or null when the result is printed.</summary>
    static int RunLogged(string[] a, string version, string byline, out string? cantWhy)
    {
        cantWhy = "bad arguments; see the message above";
        string? patch = null, expect = null, write = null, against = null, logFile = null;
        bool quiet = false, verbose = false, json = false;
        int max = DefaultMax;
        using var input = new LoadOrderInput(allowPlugin: true, command: "patch proof", positionalPlugin: true);
        var reader = new OptionReader(Spec);
        input.Register(reader, "--plugins", "--mo2", "--profile", "--data", "--extra-data", "--masters-dir");
        reader.Refuse(_ => new("patch proof doesn't take --plugin: give the patch itself as the first argument (sf-mod-check patch proof MyPatch.esm --expect MyPatch-expect.json).",
            "patch proof doesn't take --plugin"), "--plugin");
        reader.Value("--expect", v => { expect = v; });
        reader.Value("--write-expect", v => { write = v; });
        reader.Value("--against", v => { against = v; });
        reader.Value("--log", v => { logFile = v; });
        reader.Value("--max", v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out max) ? null
            : new($"--max needs a whole number of rows, 0 or more (0 lists them all), not \"{SafeText.OneLine(v)}\".", "--max needs a whole number"));
        reader.Switch("--json", () => json = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Switch("--verbose", () => verbose = true);
        reader.Argument(v =>
        {
            if (patch != null) return new($"patch proof reads one patch per run, not {SafeText.OneLine(patch)} and {SafeText.OneLine(v)} (a path with spaces needs quotes around it).", "more than one patch given");
            patch = v;
            return null;
        });
        if (reader.Read(a, out var help) is { } problem)
        {
            problem.Print(Usage);
            cantWhy = problem.Why ?? cantWhy;
            return 2;
        }
        if (help) { Console.WriteLine(Usage); cantWhy = null; return 0; }

        int Cant(string why, string message, out string? cant)
        {
            Console.Error.WriteLine(message);
            Log.Write($"stopped: {message}");
            cant = why;
            return 2;
        }
        if (string.IsNullOrWhiteSpace(patch))
            return Cant("no patch given", "patch proof needs the patch, for example: sf-mod-check patch proof MyPatch.esm --expect MyPatch-expect.json", out cantWhy);
        if (expect != null && write != null)
            return Cant("--expect with --write-expect", "--expect holds the patch against a file and --write-expect makes one: give one of them.", out cantWhy);
        if (expect == null && write == null)
            return Cant("no --expect or --write-expect", "patch proof needs an expectation file: --expect <file> holds the patch against it, and --write-expect <file> writes one from the patch as it is now, for you to read and correct.", out cantWhy);
        if (expect != null && against != null)
            return Cant("--against with --expect", "--against goes with --write-expect. With --expect, the file says which master to compare with (\"against\").", out cantWhy);
        // a whole load order was asked for, and the patch is looked up in it; else the patch and its masters are the order
        bool inOrder = a.Any(OrderOptions.Contains);
        if (inOrder && input.MastersDirs.Count > 0)
            return Cant("--masters-dir with a load order", "--masters-dir says where the masters are when only the patch is given, so it doesn't go with --plugins, --mo2, --profile or --extra-data. To add a folder of plugins to a load order, use --extra-data.", out cantWhy);
        if (write != null)
        {
            if (OutGuard.Problem(write, "--write-expect", "the expectation file", "MyPatch-expect.json") is { } refused) return Cant(refused.Why, refused.Message, out cantWhy);
            if (File.Exists(write))
                return Cant("the --write-expect file already exists", $"--write-expect {SafeText.OneLine(Path.GetFullPath(write))} already exists, and a file you may have corrected is never replaced. Give a new file name, or move the old file away first.", out cantWhy);
            if (Path.GetDirectoryName(Path.GetFullPath(write)) is { } folder && !Directory.Exists(folder))
                return Cant("the --write-expect folder doesn't exist", $"can't write --write-expect {SafeText.OneLine(Path.GetFullPath(write))}: the folder {SafeText.OneLine(folder)} doesn't exist. Make the folder, or give a path in a folder that exists.", out cantWhy);
        }
        if (!inOrder)
        {
            int at = 0;
            if (input.TryOption(["--plugin", patch], ref at, Usage) != true) return 2;
        }

        if (!quiet && !json) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        if (logFile != null && Log.ToFile(logFile, [.. expect != null ? [(expect, "the --expect file")] : Array.Empty<(string, string)>(), .. write != null ? [(write, "the --write-expect file")] : Array.Empty<(string, string)>()]) is { } logError)
        {
            Console.Error.WriteLine(logError);
            cantWhy = Log.FailWhy;
            return 2;
        }
        Log.Write($"sf-mod-check {version} patch proof on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");

        PatchExpectations? expected = null;
        if (expect != null && (expected = PatchExpectations.Read(expect, out var badFile)) == null)
            return Cant("the expectation file can't be used", $"can't use the expectation file: {SafeText.OneLine(badFile!).TrimEnd('.')}. Correct it, or write a new one with --write-expect.", out cantWhy);
        // a patch named by path has to be there; a bare name may be the load order's own
        bool isFile = File.Exists(patch);
        if (inOrder && !isFile && Path.GetFileName(patch) != patch)
            return Cant("the patch doesn't exist", $"can't read the patch {SafeText.OneLine(Path.GetFullPath(patch))}: that file doesn't exist. Check the path (a path with spaces needs quotes).", out cantWhy);
        if (!input.Resolve(out var why)) { cantWhy = why; return 2; }

        var sw = Stopwatch.StartNew();
        LoadOrderSetup lo;
        try { lo = input.Build(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return Cant($"the load order can't be read: {e.GetType().Name}",
                $"can't read the load order: {SafeText.OneLine(e.Message)} Check that this account can read that file or folder, close any program that has a plugin open (xEdit, the Creation Kit), and try again.", out cantWhy);
        }
        try
        {
            Log.Write($"loaded {lo.Plugins.Count} plugins, {lo.ProblemCounts}");
            lo.LogProblems();
            if (!quiet && !json) Console.Error.WriteLine($"Loaded {lo.Plugins.Count} plugins ({lo.ProblemCounts}) in {sw.Elapsed.TotalSeconds:F0} s");
            var name = Path.GetFileName(input.Plugin ?? patch);
            if (FindCommand.Unloaded(lo, name) is { } unloaded) { cantWhy = unloaded; return 2; }
            // the load order may hold another build of the patch than the file given
            var read = lo.Plugins.First(p => p.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)).Path;
            if (inOrder && isFile && !OutGuard.SameFile(patch, read) && !File.ReadAllBytes(patch).AsSpan().SequenceEqual(File.ReadAllBytes(read)))
                return Cant("the load order has another build of the patch",
                    $"the load order reads {SafeText.OneLine(name)} from {SafeText.OneLine(read)}, which isn't the same as {SafeText.OneLine(Path.GetFullPath(patch))}. " +
                    "To check the file you gave, name its folder with --extra-data; to check the load order's copy, give the file name alone from another folder.", out cantWhy);

            var r = PatchProof.Run(new(lo, name) { Expect = expected, Against = against });
            if (r.Error != null) return Cant(SafeText.OneLine(r.Error), $"can't check {SafeText.OneLine(name)}: {SafeText.OneLine(r.Error)}.", out cantWhy);
            string? written = null;
            if (write != null)
            {
                written = Path.GetFullPath(write);
                try
                {
                    using var file = new FileStream(written, FileMode.CreateNew, FileAccess.Write);
                    file.Write(new UTF8Encoding(false).GetBytes(PatchProof.Starter(r, against).ToJson()));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return Cant("the expectation file can't be written", $"can't write --write-expect {SafeText.OneLine(written)}: {SafeText.OneLine(e.Message)} Give a path you can write to.", out cantWhy);
                }
            }
            var result = write == null ? PatchProof.Summary(r) : $"{(r.Complete ? "WRITTEN" : "WRITTEN, NOT COMPLETE")} ({SafeText.OneLine(Path.GetFileName(written!))}: {PatchProof.Summary(r)})";
            int code = !r.Complete ? 2 : r.AsExpected ? 0 : 1;
            if (json)
            {
                var o = new JsonObject { ["tool"] = "sf-mod-check patch proof", ["version"] = version, ["result"] = result, ["exitCode"] = code, ["written"] = written };
                foreach (var (k, v) in PatchProof.Json(r).ToList()) if (k != "error") o[k] = v?.DeepClone();
                Console.WriteLine(o.ToJsonString(Indented));
            }
            else
            {
                if (!quiet) Console.WriteLine($"sf-mod-check {version} patch proof of {SafeText.OneLine(name)} in {SafeText.OneLine(lo.OrderSource)}");
                foreach (var l in PatchProof.Lines(r, max)) Console.WriteLine(l);
                Console.WriteLine("RESULT: " + result);
            }
            cantWhy = null;
            Fatal.AfterResult(() => Log.Write($"result: {result}, exit code {code}, {sw.Elapsed.TotalSeconds:F1} s"));
            return code;
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }
}
