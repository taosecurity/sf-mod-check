// `sf-mod-check version-patch` (0.44.0): the command line, the text report and --json around VersionPatch.Run.
//   sf-mod-check version-patch <old plugin> <new plugin> --out <new plugin file> [--data <folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]
// Exit 0 = the old version with the patch is the new version, 1 = a proof failed (the patch deleted), 2 = refused, couldn't run, or some changes aren't in the patch.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SfModCheck;

public static class VersionPatchCommand
{
    public const string Name = "version-patch";
    public const string Example = "sf-mod-check version-patch 1.0\\MyMod.esm 1.1\\MyMod.esm --out MyMod-patch.esm";
    const string Tool = "sf-mod-check " + Name, Cant = "CANNOT WRITE";
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static readonly string Usage =
        "usage: sf-mod-check version-patch <old plugin> <new plugin> --out <new plugin file> [--data <Data folder>]\n" +
        "                                  [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "  Writes a NEW plugin that holds what the new version of a plugin changes, as overrides of the old version's records.\n" +
        "  With that patch loaded after the old version, the game uses the new version's records. It also makes a patch from a\n" +
        "  plugin that replaces another one: give the original as the old version. Both versions stay as they are.\n" +
        "  Both files have the plugin's own file name, so they are in two folders. They need the same type (full, medium or\n" +
        "  light), and each holds its own texts: a localized plugin is refused.\n" +
        "  A record that the new version added keeps its number, which is in the old plugin's range, so every link to it stays\n" +
        "  right. `check` gives each of them a WARNING for an injected record. A new version is refused when it gives a used\n" +
        "  number to another type of record, adds a navmesh, or moves a line, topic or scene to another topic or quest.\n" +
        "  A patch can't do everything. What the old version keeps is named in the report, and the result is INCOMPLETE:\n" +
        "    STAYS     a record that only the old version has; an override can't take it out\n" +
        "    PARTLY    a partial form in the new version, which leaves fields of the old version as they are, and may leave\n" +
        "              entries of its lists\n" +
        "    LEFT OUT  a changed record that can't be copied whole, and the game's navmesh map (NAVI)\n" +
        "  The plugin's header (its author, description and flags) and its other files (scripts, models, sounds, voice) aren't\n" +
        "  part of the patch. `sf-mod-check diff` on both versions of the whole mod names the files that changed.\n" +
        "  The patch is kept only when four proofs pass on it: copies, gap and check, as in `copy`, and versions: read again, the\n" +
        "  old version with the patch has the new version's records, but for those named.\n" +
        "  --out          the patch's file; it must not exist yet, and it can't have the name of the plugin or of one of its\n" +
        "                 masters. It is a full plugin, so an .esl name is refused.\n" +
        "  --data         the game's Data folder, for the masters (default: Steam's usual folder)\n" +
        "  --masters-dir  look for masters here first, then beside the two versions and in the Data folder\n" +
        "  --json         print one JSON object: every record in the patch, what the old version keeps and why, the masters, the\n" +
        "                 warnings, each proof's result and whether the patch was kept\n" +
        "  --quiet        leave out the tool's name and version line, and the lines about progress\n" +
        "  --verbose      also print the log (each step and proof in detail) to stderr\n" +
        "  --log <file>   write that log to a file, for a bug report\n" +
        $"The report names each record up to {LongList.Listed} of a kind. Above that it counts them; --json and --log name all.\n" +
        "Exit 0 = the old version with the patch has the new version's records, 1 = a proof failed (nothing kept), 2 = refused,\n" +
        "could not run, or the patch was written and the old version keeps something.";

    public static readonly CommandSpec Spec = new(Name, "Make a patch from two versions of a plugin.")
    {
        Help = "Writes a new plugin that holds what the new version changes, as overrides of the old version's records. A record that the new version added keeps its number. " +
               "What a patch can't do is named, such as taking a record out. The patch is kept only when four proofs pass on it, and both versions stay as they are.",
        Arguments =
        [
            new("old", "The old version of the plugin, or the plugin that the new one replaces.", Accepts.Plugin) { Required = true },
            new("new", "The new version. It has the same file name, in another folder.", Accepts.Plugin) { Required = true },
        ],
        Options =
        [
            new("--out", "The patch to write. It must not exist yet, its folder must exist, and it can't have the name of the plugin or of one of its masters.", Accepts.Plugin)
                { What = "the patch's file name", Example = "MyMod-patch.esm", ValueName = "new plugin", Required = true, Output = true },
            CommonOptions.Data,
            CommonOptions.MastersDir with { Help = "A folder to look for masters in before the folders of the two versions and the Data folder." },
            new("--json", "Print one JSON object: every record in the patch, what the old version keeps and why, the masters, the warnings, each proof's result and whether the patch was kept.", Accepts.Switch),
            CommonOptions.Quiet,
            CommonOptions.Verbose,
            CommonOptions.Log with { Example = "version-patch-log.txt" },
        ],
        Writes = WriteKind.File,
        WritesTo = "--out",
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Json, "stdout") { With = ["--json"] }, new(OutputKind.Plugin, "--out")],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The patch was written, and the old version with it has the new version's records."),
            new(1, ExitResult.Failed, "A proof failed, so nothing was kept."),
            new(2, ExitResult.Attention, "It refused or could not run, or the patch was written and the old version keeps something that the report names."),
        ],
    };

    sealed class Args
    {
        public string? Old, New, Out, Log;
        public List<string> MastersDirs = [];
        public string DataDir = DataFolder.Default;
        public bool DataGiven, Json, Quiet, Verbose;
    }

    static (Args? Args, string? Error, bool Help) Parse(string[] a)
    {
        var o = new Args();
        var reader = new OptionReader(Spec);
        reader.Value("--out", v =>
        {
            if (o.Out != null) return new("give --out once.");
            o.Out = v;
            return null;
        });
        reader.Value("--data", v => { o.DataDir = v; o.DataGiven = true; });
        reader.Value("--masters-dir", o.MastersDirs.Add);
        reader.Value("--log", v => { o.Log = v; });
        reader.Switch("--json", () => o.Json = true);
        reader.Switch("--quiet", () => o.Quiet = true);
        reader.Switch("--verbose", () => o.Verbose = true);
        reader.Argument(v =>
        {
            if (o.Old == null) o.Old = v;
            else if (o.New == null) o.New = v;
            else return new($"{Name} takes two plugins, the old version and the new one: {SafeText.OneLine(v)} is one too many. A path with spaces needs quotes around it.");
            return null;
        });
        if (reader.Read(a, out var help) is { } problem) return (null, problem.Message, false);
        if (help) return (null, null, true);
        if (string.IsNullOrWhiteSpace(o.Old) || string.IsNullOrWhiteSpace(o.New)) return (null, $"give the old version and the new one, for example: {Example}", false);
        return (o, null, false);
    }

    public static int Run(string[] a, string version, string byline) => Run(a, version, byline, Console.Out, Console.Error);

    /// <summary>The command, writing to the given streams (the tests run it in process, for EditProof.CorruptForTest).</summary>
    public static int Run(string[] a, string version, string byline, TextWriter stdout, TextWriter stderr)
    {
        var report = new Report { Version = version, Json = a.Contains("--json") };
        try { return RunLogged(a, report, byline, stdout, stderr); }
        catch (Exception e)
        {
            stdout.WriteLine(Fatal.ResultLine(e, () => report.Stopped(Cant, $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}", null)));
            Fatal.AfterResult(() =>
            {
                stderr.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log version-patch-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { Log.Close(); }
    }

    static int RunLogged(string[] a, Report report, string byline, TextWriter stdout, TextWriter stderr)
    {
        var (o, error, help) = Parse(a);
        if (help) { stdout.WriteLine(Usage); return 0; }
        int Stop(string why, string detail, string? fix = null, string result = Cant)
        {
            stderr.WriteLine(detail);
            if (fix != null) stderr.WriteLine(fix);
            Log.Write($"stopped: {detail}{(fix != null ? " " + fix : "")}");
            stdout.WriteLine(report.Stopped(result, why, fix));
            return 2;
        }
        if (o == null)
        {
            stderr.WriteLine(error);
            stderr.WriteLine(Usage);
            stdout.WriteLine(report.Stopped(Cant, report.Json ? $"bad arguments: {error}" : "bad arguments; see the message above", null));
            return 2;
        }
        (report.Old, report.New, report.Out) = (EditCommand.SafeFullPath(o.Old!), EditCommand.SafeFullPath(o.New!), o.Out == null ? "" : EditCommand.SafeFullPath(o.Out));
        if (!o.Quiet && !o.Json) stderr.WriteLine(byline);
        if (o.Verbose) Log.ToStderr();
        if (o.Log != null)
        {
            if ((EditCommand.LogProblem(o.Log, o.Old!, o.Out) ?? EditCommand.LogProblem(o.Log, o.New!, o.Out)) is { } lp) return Stop("the log file can't be used", lp);
            if (Log.ToFile(o.Log) is { } le) return Stop(Log.FailWhy, le);
        }
        Log.Write($"sf-mod-check {report.Version} {Name} on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        foreach (var (option, dir) in o.MastersDirs.Select(m => ("--masters-dir", m)).Concat(o.DataGiven ? [("--data", o.DataDir)] : []))
            if (!Directory.Exists(dir))
                return Stop($"the {option} folder {EditCommand.SafeFullPath(dir)} doesn't exist",
                    $"can't use {option} {EditCommand.SafeFullPath(dir)}: that folder doesn't exist. Check the path (a path with spaces needs quotes around it).");
        var (dataDir, dataWhy) = EditCommand.DataFor(o.New!, o.DataDir, o.DataGiven);
        Log.Write($"Data folder: {EditCommand.SafeFullPath(dataDir)}: {dataWhy}");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        VersionPatchOutcome outcome;
        try
        {
            outcome = VersionPatch.Run(o.Old!, o.New!, o.Out, dataDir, o.MastersDirs, dataIsOwnFolder: dataDir != o.DataDir, o.Quiet || o.Json ? null : stderr.WriteLine);
        }
        catch (EditRefusedException r)
        {
            var reason = SafeText.OneLine(r.Reason);
            return Stop(reason, $"{Name} refused: {reason}", SafeText.OneLine(r.Fix), "REFUSED");
        }
        var (text, code) = report.Of(outcome, sw.Elapsed.TotalSeconds);
        Log.Write($"{Name}: {(outcome.Copy.Kept ? "kept" : "not kept")}, exit code {code}, {sw.Elapsed.TotalSeconds:F1} s");
        stdout.WriteLine(text);
        return code;
    }

    /// <summary>What a run prints: the text report, or with --json one object with the same facts.</summary>
    sealed class Report
    {
        public required string Version { get; init; }
        public required bool Json { get; init; }
        public string Old = "", New = "", Out = "";

        /// <summary>A run that stopped before anything was written.</summary>
        /// <param name="result">REFUSED or CANNOT WRITE</param>
        public string Stopped(string result, string why, string? fix) =>
            Json ? Object(null, result == "REFUSED" ? "refused" : "cannot run", 2, why, fix) : $"RESULT: {result} ({SafeText.OneLine(why)})";

        /// <summary>The report on a finished run, and the exit code.</summary>
        public (string Text, int Code) Of(VersionPatchOutcome o, double seconds)
        {
            var copy = o.Copy;
            var error = copy.Failed is { } f ? $"the {f.Name} proof failed: {SafeText.OneLine(f.Reason)}" : copy.Kept ? null : "none of the changed records can be copied, so no file was written";
            var code = copy.Failed != null ? 1 : error != null || o.Limits.Count > 0 ? 2 : 0;
            return (Json ? Object(o, error != null ? "not kept" : code == 0 ? "kept" : "incomplete", code, error, null) : Text(o, code, seconds), code);
        }

        /// <summary>What to know about a patch that was kept.</summary>
        static string[] Notes(VersionPatchOutcome o) =>
        [
            $"the patch holds records only. Load it after the old {SafeText.OneLine(Path.GetFileName(o.New))}, and give the players the files that changed too (scripts, models, sounds, voice): `sf-mod-check diff` on both versions of the whole mod names them.",
            $"a patch that {Name} makes hasn't been tried in the game yet, so try it on a copy of a save first.",
        ];

        static readonly string[] Changes = ["changed", "added", "the same", "brought along"];

        static string Change(VersionPatchOutcome o, CopiedRecord r) => o.Added.Contains(r.Key) ? "added" : r.Along ? "brought along" : o.Again.Contains(r.Key) ? "the same" : "changed";

        string Object(VersionPatchOutcome? o, string result, int code, string? error, string? fix)
        {
            static JsonArray Array<T>(IEnumerable<T>? items, Func<T, JsonNode?> one) => new((items ?? []).Select(one).ToArray());
            var proof = new JsonObject();
            foreach (var p in o?.Copy.Proof ?? []) proof[p.Name] = new JsonObject { ["passed"] = p.Passed, ["reason"] = p.Reason };
            var root = new JsonObject
            {
                ["tool"] = Tool, ["version"] = Version, ["old"] = Old, ["new"] = New, ["out"] = Out,
                ["records"] = Array(o?.Copy.Copied, r => new JsonObject { ["type"] = r.Rec.Sig, ["editorId"] = r.EditorId, ["formKey"] = r.Key.ToString(), ["change"] = Change(o!, r) }),
                ["oldVersionKeeps"] = Array(o?.Limits, l => new JsonObject { ["type"] = l.Sig, ["editorId"] = l.EditorId, ["formKey"] = l.Key.ToString(), ["kind"] = l.Kind, ["reason"] = l.Why }),
                ["masters"] = Array(o?.Copy.Masters, m => new JsonObject { ["name"] = m.Name, ["reason"] = m.Why }),
                ["proof"] = proof,
                ["warnings"] = Array(o?.Warnings, w => JsonValue.Create(w)),
                ["notes"] = Array(o?.Copy.Kept == true ? Notes(o) : null, n => JsonValue.Create(n)),
                ["kept"] = o?.Copy.Kept ?? false, ["result"] = result, ["exitCode"] = code,
            };
            if (error != null) root["error"] = error;
            if (fix != null) root["fix"] = fix;
            return root.ToJsonString(Indented);
        }

        static string Count(int n, string what = "record") => $"{n:N0} {what}{(n == 1 ? "" : "s")}";

        /// <summary>The text report, which ends in one RESULT line.</summary>
        static string Text(VersionPatchOutcome o, int code, double seconds, string version)
        {
            var (copy, name, outName) = (o.Copy, SafeText.OneLine(Path.GetFileName(o.New)), SafeText.OneLine(Path.GetFileName(o.Copy.Out)));
            var sb = new StringBuilder();
            var copied = copy.Copied.ToLookup(r => Change(o, r));
            sb.AppendLine($"sf-mod-check {version} {Name}: two versions of {name} -> {outName}");
            foreach (var kind in Changes)
            {
                var why = kind == "the same" ? " in both versions, and here because the new version has a new master" : kind == "brought along" ? ", because a record that belongs to it is in the patch" : "";
                LongList.Write(sb, Name, copied[kind].ToList(), r => $"{kind}: {r.Shown}{why}", r => r.Rec.Sig, (sig, some) => $"{kind}: {some.Count} {sig}{why}", r => r.Shown);
            }
            foreach (var (kind, word) in new[] { (PatchLimit.Lost, "STAYS"), (PatchLimit.Partly, "PARTLY"), (PatchLimit.LeftOut, "LEFT OUT") })
                LongList.Write(sb, Name, o.Limits.Where(l => l.Kind == kind).ToList(), l => $"{word}: {l.Shown}: {l.Why}", l => l.Sig, (sig, some) => $"{word}: {some.Count} {sig}", l => l.Shown);
            if (!copy.Kept && copy.Failed == null) return sb.Append($"RESULT: NOT KEPT (none of the changed records can be copied, so no file was written; {seconds:F1} s)").ToString();
            foreach (var m in copy.Masters) sb.AppendLine($"master {SafeText.OneLine(m.Name)}: {m.Why}");
            foreach (var p in copy.Proof) sb.AppendLine($"proof {p.Name}: {(p.Passed ? "passed" : "FAILED")}: {SafeText.OneLine(p.Reason)}");
            if (copy.Failed is { } f)
            {
                sb.AppendLine($"not kept: the {f.Name} proof failed: {SafeText.OneLine(f.Reason)}. The patch was deleted; both versions are unchanged.");
                return sb.Append($"RESULT: NOT KEPT (the {f.Name} proof failed; {seconds:F1} s)").ToString();
            }
            foreach (var w in o.Warnings) sb.AppendLine($"WARNING: {SafeText.OneLine(w)}");
            foreach (var n in Notes(o)) sb.AppendLine($"NOTE: {n}");
            sb.AppendLine($"kept {SafeText.OneLine(copy.Out)}");
            var parts = Changes.Where(copied.Contains).Select(k => $"{copied[k].Count():N0} {k}");
            var tail = $"{copy.Proof.Count} proofs passed; {outName}; {seconds:F1} s)";
            return code == 0 ? sb.Append($"RESULT: KEPT ({Count(copy.Copied.Count)}: {string.Join(", ", parts)}; {tail}").ToString()
                : sb.Append($"RESULT: INCOMPLETE ({Count(copy.Copied.Count)}: {string.Join(", ", parts)}; the old version keeps {Count(o.Limits.Count, "thing")} named above; {tail}").ToString();
        }

        string Text(VersionPatchOutcome o, int code, double seconds) => Text(o, code, seconds, Version);
    }
}
