// `sf-mod-check copy` (0.37.0): the command line, the text report and --json around CopyRecords.Run.
//   sf-mod-check copy <plugin> --record <record>... --out <new.esm> [--records-from <file>] [--with-children]
//                     [--as-new --prefix <prefix>] [--into <plugin> [--overwrite]] [--data <dir>] [--masters-dir <dir>]... [--json] [--quiet] [--verbose] [--log <file>]
// Exit 0 = every record copied, 1 = a proof failed (the new file deleted), 2 = refused, couldn't run, or some records left out.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SfModCheck;

static class CopyCommand
{
    public const string Example = "sf-mod-check copy MyMod.esm --record MyMod_Sword --out MyPatch.esm";


    const string Tool = "sf-mod-check copy";
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static readonly string Usage =
        "usage: sf-mod-check copy <plugin> --record <record>... --out <new plugin> [--records-from <file>]\n" +
        "                         [--with-children] [--as-new --prefix <prefix>] [--into <plugin> [--overwrite]]\n" +
        "                         [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "  Copies records from a plugin into a NEW plugin, as overrides: the new plugin changes the same records, and holds them\n" +
        "  as the plugin stores them. The plugin itself is never changed. Its masters are added where a copy needs them, and so\n" +
        "  is the plugin itself when a copied record is its own or links to one of its records. From a localized plugin, such as\n" +
        "  Starfield.esm, the copies hold their English texts themselves.\n" +
        "  The new file is kept only when three proofs pass on it: copies (each record equals the original, and nothing else is\n" +
        "  in the file), gap (no new loss) and check (no new ERROR). Otherwise it is deleted, and the proof that failed says why.\n" +
        "  A record that belongs to a cell, a worldspace, a quest or a topic brings that one along, as the plugin has it. A copy\n" +
        "  of a worldspace leaves out three lists the Creation Kit makes itself (its RNAM, OFST and CLSZ fields).\n" +
        "  --record       a record to copy: its EditorID, FormKey (000801:MyMod.esm) or console FormID. Repeat it for more.\n" +
        "                 What belongs to a cell, worldspace, quest or topic is copied only with --with-children.\n" +
        "  --records-from a text file with one FormKey or console FormID on each line; blank lines and # lines are left out\n" +
        "  --with-children also copy everything that belongs to a named cell, worldspace, quest or topic: its placed objects and\n" +
        "                 navmeshes, its cells, its topics, lines, scenes and branches\n" +
        "  --as-new       make each named record a new record of the new plugin, with a new FormID, instead of an override. A link\n" +
        "                 from one new record to another follows the copy; every other link stays. What a record belongs to is\n" +
        "                 still brought along as an override. Partial forms, deleted records, game settings, navmeshes,\n" +
        "                 worldspaces and exterior cells can't be new records, so they are left out. Files aren't copied: a new\n" +
        "                 record uses the original's scripts and models, and a new dialogue line has no voice file.\n" +
        "  --prefix       with --as-new: the text that goes in front of each new record's EditorID, for example Abc_\n" +
        "  --into         start the new plugin from this one instead of an empty one: the new file at --out holds all of its\n" +
        "                 records, and the copies. This plugin isn't changed. The masters the copies need go at the end of its\n" +
        "                 list. A record you name must not be in it, unless --overwrite replaces it there. A cell, worldspace,\n" +
        "                 quest or topic that is only brought along stays as it has it. A fourth proof (diff) shows that\n" +
        "                 nothing else changed in it. A copied record can be an older version, without fields that a later\n" +
        "                 master's version has: the file is kept then, and a WARNING names the record and the fields.\n" +
        "  --overwrite    with --into: a record you name that the --into plugin changes too is replaced in the new file by this\n" +
        "                 plugin's version, whole. The report names each replaced record and the fields that differ. What\n" +
        "                 belongs to it in the --into plugin stays, and with --with-children the records both plugins hold are\n" +
        "                 replaced too. A worldspace keeps the three lists the Creation Kit makes itself. A WARNING names each\n" +
        "                 quest alias, quest stage, scene phase, scene action and perk rank that is gone and that another record\n" +
        "                 of the --into plugin names by its number. It doesn't look at a number that only a script holds, at\n" +
        "                 the rank in a GetPerkRank condition or a research project, or at another quest's alias in a\n" +
        "                 collection alias. These are left out: a record the --into plugin adds itself, a navmesh it holds,\n" +
        "                 a record that it holds more than once, and a record that it has in another cell, block of\n" +
        "                 cells, worldspace, topic or quest.\n" +
        "  --out          the new plugin file; it must not exist yet, and it can't have the name of the plugin or of one of its\n" +
        "                 masters. It is a full plugin, so an .esl name is refused (with --into, it is what that plugin is).\n" +
        "  --data         the game's Data folder, for the masters (default: Steam's usual folder)\n" +
        "  --masters-dir  look for masters here first, then in the plugin's own folder and the Data folder\n" +
        "  --json         print one JSON object: every copied record with its new ID, the ones left out and why, the masters, the\n" +
        "                 warnings, each proof's result and whether the new file was kept\n" +
        "  --quiet        leave out the tool's name and version line\n" +
        "  --verbose      also print the log (each step and proof in detail) to stderr\n" +
        "  --log <file>   write that log to a file, for a bug report\n" +
        "A record that can't be copied whole is left out and named, the others are copied, and the result is INCOMPLETE. The game's\n" +
        "navmesh map (NAVI) is always left out, because only the Creation Kit can make it.\n" +
        $"The report names each record up to {LongList.Listed} of a kind (replaced, copied, left out). Above that it counts them; --json and --log name all.\n" +
        "Exit 0 = every record was copied, 1 = a proof failed (nothing kept), 2 = refused, could not run, or a record was left out.";

    public static readonly CommandSpec Spec = new("copy", "Copy records from a plugin into a new plugin.")
    {
        Help = "The copies are overrides of the same records (with --as-new, new records), stored as the plugin has them, and the masters they need are added. " +
               "From a localized plugin, such as Starfield.esm, the copies hold their English texts themselves. " +
               "The new file is kept only when three proofs pass on it, and the plugin itself is never changed.",
        Arguments = [new("plugin", "The plugin to copy from. It is never changed.", Accepts.Plugin) { Required = true }],
        Options =
        [
            new("--record", "A record to copy. If it belongs to a cell, a worldspace, a quest or a topic, that one is brought along. What belongs to the record itself is copied only with --with-children.", Accepts.Record)
                { What = "a record (EditorID, FormKey or console FormID)", Example = "MyMod_Sword", Repeatable = true },
            new("--records-from", "A text file that names the records to copy, with one FormKey or console FormID on each line. Blank lines and # lines are left out.", Accepts.File)
                { What = "a text file with one FormKey or console FormID on each line", Example = "records.txt" },
            new("--with-children", "Also copy everything that belongs to a named cell, worldspace, quest or topic: its placed objects and navmeshes, its cells, its topics, lines, scenes and branches.", Accepts.Switch),
            new("--as-new", "Make each named record a new record of the new plugin, with a new FormID, instead of an override. Links between the new records follow the copies, and what a record belongs to is still an override.", Accepts.Switch)
                { Needs = ["--prefix"] },
            new("--prefix", "The text that goes in front of each new record's EditorID.", Accepts.Text)
                { What = "the start of the new EditorIDs, without spaces", Example = "Abc_", ValueName = "prefix", Needs = ["--as-new"] },
            new("--into", "Start the new plugin from this one instead of an empty one. The new file at --out holds all of its records and the copies; this plugin itself is never changed. It must not hold a record you name, unless --overwrite replaces it or --as-new makes a new one.", Accepts.Plugin)
                { What = "the plugin to add the records to", Example = "MyPatch.esm", ValueName = "plugin" },
            new(CopyReplace.Option, "With --into: replace each record you name that the --into plugin changes too by this plugin's version. What belongs to the record in the --into plugin stays; with --with-children, what both plugins hold is replaced too.", Accepts.Switch)
                { Needs = ["--into"], Excludes = ["--as-new"] },
            new("--out", "The new plugin file. It must not exist yet, its folder must exist, and it can't have the name of the plugin or of one of its masters.", Accepts.Plugin)
                { What = "the new plugin's file name", Example = "MyPatch-new.esm", ValueName = "new plugin", Required = true, Output = true },
            CommonOptions.Data with { Help = "The game's Data folder, for the masters. Without it, Steam's usual folder is used, or the plugin's own folder when Steam's has no Starfield.esm." },
            CommonOptions.MastersDir with { Help = "A folder to look for masters in before the plugin's own folder and the Data folder." },
            new("--json", "Print one JSON object: every copied record with its new ID, the ones left out and why, the masters, the warnings, each proof's result and whether the new file was kept.", Accepts.Switch),
            CommonOptions.Quiet,
            CommonOptions.Verbose,
            CommonOptions.Log with { Example = "copy-log.txt" },
        ],
        OneOf = [["--record", "--records-from"]],
        Writes = WriteKind.File,
        WritesTo = "--out",
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Json, "stdout") { With = ["--json"] }, new(OutputKind.Plugin, "--out")],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "Every record was copied, and the new file was kept."),
            new(1, ExitResult.Failed, "A proof failed, so nothing was kept."),
            new(2, ExitResult.Attention, "It refused or could not run, or a record was left out."),
        ],
    };

    internal sealed class Args
    {
        public string? Input, Into, Out, RecordsFrom, Prefix, Log;
        public List<string> Records = [], MastersDirs = [];
        public string DataDir = DataFolder.Default;
        public bool DataGiven, WithChildren, AsNew, Overwrite, Json, Quiet, Verbose;
    }

    internal static (Args? Args, string? Error, bool Help) Parse(string[] a)
    {
        var o = new Args();
        static ArgProblem? Once(ref string? into, string v, string option)
        {
            if (into != null) return new($"give {option} once.");
            into = v;
            return null;
        }
        var reader = new OptionReader(Spec);
        reader.Value("--record", v => o.Records.Add(v.Trim()));
        reader.Value("--records-from", v => Once(ref o.RecordsFrom, v, "--records-from"));
        reader.Value("--into", v => Once(ref o.Into, v, "--into"));
        reader.Value("--out", v => Once(ref o.Out, v, "--out"));
        reader.Value("--data", v => { o.DataDir = v; o.DataGiven = true; });
        reader.Value("--masters-dir", o.MastersDirs.Add);
        reader.Value("--log", v => { o.Log = v; });
        reader.Switch("--with-children", () => o.WithChildren = true);
        reader.Switch("--as-new", () => o.AsNew = true);
        reader.Switch(CopyReplace.Option, () => o.Overwrite = true);
        reader.Value("--prefix", v => EditorIdPrefix.BadPrefix(v, "--prefix") is { } bad ? new(bad) : Once(ref o.Prefix, v, "--prefix"));
        reader.Switch("--json", () => o.Json = true);
        reader.Switch("--quiet", () => o.Quiet = true);
        reader.Switch("--verbose", () => o.Verbose = true);
        reader.Argument(v => o.Input == null ? Once(ref o.Input, v, "the plugin")
            : new($"copy takes one plugin per run: got {SafeText.OneLine(o.Input)} and {SafeText.OneLine(v)}. Each record goes after its own --record, and a path with spaces needs quotes around it."));
        if (reader.Read(a, out var help) is { } problem) return (null, problem.Message, false);
        if (help) return (null, null, true);
        if (string.IsNullOrWhiteSpace(o.Input)) return (null, $"give the plugin to copy from, for example: {Example}", false);
        if (o.Records.Count == 0 && o.RecordsFrom == null) return (null, $"name at least one record with --record or --records-from, for example: {Example}", false);
        if (o.AsNew && o.Prefix == null) return (null, "--as-new needs --prefix, because a new record can't have the original's EditorID, for example: --as-new --prefix Abc_", false);
        if (o.Prefix != null && !o.AsNew) return (null, "--prefix works only with --as-new, because an override keeps its EditorID; add --as-new or leave --prefix out", false);
        if (o.Overwrite && o.Into == null) return (null, $"{CopyReplace.Option} needs --into, the plugin whose records are replaced, for example: --into MyPatch.esm {CopyReplace.Option}", false);
        if (o.Overwrite && o.AsNew) return (null, $"give {CopyReplace.Option} or --as-new, not both: a new record replaces none", false);
        return (o, null, false);
    }

    /// <summary>The records a --records-from file names.</summary>
    static List<string> ReadRecords(string path)
    {
        var name = SafeText.OneLine(Path.GetFileName(path));
        string[] lines;
        try { lines = File.ReadAllLines(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new EditRefusedException($"--records-from {name} can't be read ({SafeText.OneLine(e.Message)}).", "Give a text file with one FormKey or console FormID on each line.");
        }
        var records = new List<string>();
        for (int n = 0; n < lines.Length; n++)
        {
            var line = lines[n].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (OverridesCommand.ParseRecordLine(line) is (null, null))
                throw new EditRefusedException($"--records-from {name} line {n + 1}: \"{SafeText.OneLine(line)}\" is neither a FormKey (000801:MyMod.esm) nor a console FormID (01000801).", "Correct that line. A record can be named by its EditorID with --record.");
            records.Add(line);
        }
        if (records.Count == 0) throw new EditRefusedException($"--records-from {name} lists no record (only blank and # lines).", "Put one FormKey or console FormID on each line.");
        return records;
    }

    public static int Run(string[] a, string version, string byline) => Run(a, version, byline, Console.Out, Console.Error);

    /// <summary>The command, writing to the given streams (the tests run it in process, for EditProof.CorruptForTest).</summary>
    public static int Run(string[] a, string version, string byline, TextWriter stdout, TextWriter stderr)
    {
        var target = new Report { Version = version, Json = a.Contains("--json") };
        try { return RunLogged(a, target, byline, stdout, stderr); }
        catch (Exception e)
        {
            stdout.WriteLine(Fatal.ResultLine(e, () => target.Stopped("CANNOT COPY", $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}", null)));
            Fatal.AfterResult(() =>
            {
                stderr.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log copy-log.txt and look at that file.");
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
        int Stop(string why, string detail, string? fix = null, string result = "CANNOT COPY")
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
            stdout.WriteLine(report.Stopped("CANNOT COPY", report.Json ? $"bad arguments: {error}" : "bad arguments; see the message above", null));
            return 2;
        }
        (report.Input, report.Out, report.Into, report.AsNew) = (EditCommand.SafeFullPath(o.Input!), o.Out == null ? "" : EditCommand.SafeFullPath(o.Out), o.Into == null ? null : EditCommand.SafeFullPath(o.Into), o.AsNew);
        if (!o.Quiet && !o.Json) stderr.WriteLine(byline);
        if (o.Verbose) Log.ToStderr();
        if (o.Log != null)
        {
            if (EditCommand.LogProblem(o.Log, o.Input!, o.Out) is { } lp) return Stop("the log file can't be used", lp);
            if (Log.ToFile(o.Log, [.. o.RecordsFrom != null ? [(o.RecordsFrom, "the --records-from file")] : Array.Empty<(string, string)>(), .. o.Into != null ? [(o.Into, "the --into plugin")] : Array.Empty<(string, string)>()]) is { } le) return Stop(Log.FailWhy, le);
        }
        Log.Write($"sf-mod-check {report.Version} copy on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");
        foreach (var (option, dir) in o.MastersDirs.Select(m => ("--masters-dir", m)).Concat(o.DataGiven ? [("--data", o.DataDir)] : []))
            if (!Directory.Exists(dir))
                return Stop($"the {option} folder {EditCommand.SafeFullPath(dir)} doesn't exist",
                    $"can't use {option} {EditCommand.SafeFullPath(dir)}: that folder doesn't exist. Check the path (a path with spaces needs quotes around it).");
        var (dataDir, dataWhy) = EditCommand.DataFor(o.Input!, o.DataDir, o.DataGiven);
        Log.Write($"Data folder: {EditCommand.SafeFullPath(dataDir)}: {dataWhy}");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        CopyOutcome outcome;
        try
        {
            var records = o.RecordsFrom == null ? o.Records : [.. o.Records, .. ReadRecords(o.RecordsFrom)];
            outcome = CopyRecords.Run(o.Input!, o.Out, records, o.WithChildren, o.Prefix, o.Into, dataDir, o.MastersDirs, dataIsOwnFolder: dataDir != o.DataDir, overwrite: o.Overwrite);
        }
        catch (EditRefusedException r)
        {
            var reason = SafeText.OneLine(r.Reason);
            return Stop(reason, $"copy refused: {reason}", SafeText.OneLine(r.Fix), "REFUSED");
        }
        var (text, code) = report.Of(outcome, sw.Elapsed.TotalSeconds);
        Log.Write($"copy: {(outcome.Kept ? "kept" : "not kept")}, exit code {code}, {sw.Elapsed.TotalSeconds:F1} s");
        stdout.WriteLine(text);
        return code;
    }

    /// <summary>What a run prints: the text report, or with --json one object with the same facts.</summary>
    sealed class Report
    {
        public required string Version { get; init; }
        public required bool Json { get; init; }
        public string Input = "", Out = "";
        public string? Into;
        public bool AsNew;

        /// <summary>A run that stopped before anything was written.</summary>
        /// <param name="result">REFUSED or CANNOT COPY</param>
        public string Stopped(string result, string why, string? fix)
        {
            if (!Json) return $"RESULT: {result} ({SafeText.OneLine(why)})";
            return Object(null, result == "REFUSED" ? "refused" : "cannot run", 2, why, fix);
        }

        /// <summary>The report on a finished run, and the exit code.</summary>
        public (string Text, int Code) Of(CopyOutcome o, double seconds)
        {
            var code = o.Failed != null ? 1 : o.LeftOut.Count > 0 ? 2 : 0;
            var error = o.Failed is { } f ? $"the {f.Name} proof failed: {SafeText.OneLine(f.Reason)}"
                : o.Copied.Count == 0 ? $"none of the {Count(o.LeftOut.Count)} can be copied, so no file was written" : null;
            // a log is read without the report, so it names every replaced record; the text report logs the ones that it cuts itself
            var replaced = o.Copied.Where(r => r.Replaces).ToList();
            if (Json || replaced.Count <= LongList.Listed) foreach (var r in replaced) Log.Write($"copy: {Line(o, r)}");
            return (Json ? Object(o, error != null ? "not kept" : code == 0 ? "kept" : "incomplete", code, error, null) : Text(o, seconds), code);
        }

        string Object(CopyOutcome? o, string result, int code, string? error, string? fix)
        {
            static JsonArray Array<T>(IEnumerable<T>? items, Func<T, JsonNode?> one) => new((items ?? []).Select(one).ToArray());
            static JsonObject Record(CopiedRecord r) => new() { ["type"] = r.Rec.Sig, ["editorId"] = r.EditorId, ["formKey"] = r.Key.ToString() };
            var proof = new JsonObject();
            foreach (var p in o?.Proof ?? []) proof[p.Name] = new JsonObject { ["passed"] = p.Passed, ["reason"] = p.Reason };
            var root = new JsonObject
            {
                ["tool"] = Tool, ["version"] = Version, ["input"] = Input, ["into"] = Into, ["out"] = Out, ["asNew"] = AsNew,
                ["copied"] = Array(o?.Copied, r =>
                {
                    var copy = Record(r);
                    copy["newEditorId"] = r.NewEditorId;
                    copy["newFormKey"] = r.AsNew ? $"{r.NewId:X6}:{Path.GetFileName(Out)}" : null;
                    copy["broughtAlong"] = r.Along;
                    copy["replaces"] = r.Replaces;
                    // null: nothing replaced, or the fields can't be compared
                    copy["changedFields"] = r.Changes is { } changes ? Array(changes, f => JsonValue.Create(f)) : null;
                    copy["staysUnderIt"] = r.Staying.Count;
                    copy["namedByNumber"] = Array(r.Lost, l => new JsonObject { ["type"] = l.Type, ["editorId"] = l.EditorId, ["formKey"] = l.Key.ToString(), ["parts"] = Array(l.Parts, p => JsonValue.Create(p)) });
                    copy["linksRenumbered"] = r.Renumbered;
                    copy["linksToCopies"] = r.Followed;
                    return copy;
                }),
                ["stays"] = Array(o?.Held, Record),
                ["leftOut"] = Array(o?.LeftOut, l =>
                {
                    var left = Record(l.Record);
                    left["reason"] = l.Why;
                    return left;
                }),
                // one the --into plugin had already has no reason
                ["masters"] = Array(o?.Masters, m => new JsonObject { ["name"] = m.Name, ["reason"] = m.Why == "" ? null : m.Why }),
                // from a localized plugin: the texts the copies hold themselves
                ["texts"] = o?.Texts != null ? OwnTexts.Json(o.TextCount) : null,
                ["proof"] = proof,
                ["warnings"] = Array(o?.Warnings, w => JsonValue.Create(w)),
                ["withoutGroup"] = Array(o?.Copied.Where(o.Ungrouped.ContainsKey), r =>
                {
                    var line = Record(r);
                    line["newFormKey"] = $"{r.NewId:X6}:{Path.GetFileName(Out)}";
                    line["group"] = o!.Ungrouped[r].Group.ToString();
                    return line;
                }),
                ["kept"] = o?.Kept ?? false, ["result"] = result, ["exitCode"] = code,
            };
            if (error != null) root["error"] = error;
            if (fix != null) root["fix"] = fix;
            return root.ToJsonString(Indented);
        }

        static string Count(int n, string what = "record") => $"{n} {what}{(n == 1 ? "" : "s")}";

        static void List(StringBuilder sb, IReadOnlyList<CopiedRecord> records, Func<CopiedRecord, string> line, Func<CopiedRecord, string> group, Func<string, List<CopiedRecord>, string> summary) =>
            LongList.Write(sb, "copy", records, line, group, summary, r => r.Shown);

        static string Verb(CopiedRecord r) => r.Replaces ? "replaced" : "copied";
        static string Links(int n) => $"{n} link{(n == 1 ? "" : "s")}";

        /// <summary>What a replaced record's fields say.</summary>
        static string Changes(CopyOutcome o, CopiedRecord r)
        {
            var into = SafeText.OneLine(o.Into!.Name);
            var changed = r.Changes switch
            {
                null => "its fields can't be compared",
                [] => $"its fields are the same as {into}'s",
                [var one] => $"field that changed: {one}",
                var some => $"fields that changed: {string.Join(", ", some)}",
            };
            return r.Staying.Count == 0 ? changed : $"{changed}; {Count(r.Staying.Count)} of {into} under it stay{(r.Staying.Count == 1 ? "s" : "")}";
        }

        /// <summary>The line of a record that was copied or replaced.</summary>
        static string Line(CopyOutcome o, CopiedRecord r)
        {
            var asNew = r.AsNew ? $" as {(r.NewEditorId is { } edid ? SafeText.OneLine(edid) + " " : "")}[{r.NewId:X6}:{SafeText.OneLine(Path.GetFileName(o.Out))}]" : "";
            string[] links = [.. r.Renumbered > 0 ? [$"{Links(r.Renumbered)} renumbered for the new masters"] : Array.Empty<string>(), .. r.Followed > 0 ? [$"{Links(r.Followed)} to other copies"] : Array.Empty<string>()];
            string[] facts = [.. r.Replaces ? [Changes(o, r)] : Array.Empty<string>(), .. links.Length > 0 ? [string.Join(", ", links)] : Array.Empty<string>()];
            return $"{Verb(r)} {r.Shown}{asNew}{(facts.Length > 0 ? ": " + string.Join("; ", facts) : "")}{(r.Along ? " (brought along: a record that belongs to it is copied)" : "")}";
        }

        /// <summary>The text report, which ends in one RESULT line.</summary>
        string Text(CopyOutcome o, double seconds)
        {
            var outName = SafeText.OneLine(Path.GetFileName(o.Out));
            var sb = new StringBuilder();
            var into = o.Into == null ? null : SafeText.OneLine(o.Into.Name);
            sb.AppendLine($"sf-mod-check {Version} copy: {SafeText.OneLine(Path.GetFileName(o.Input))} -> {outName}{(into != null ? $", which starts from {into}" : "")}");
            var why = o.LeftOut.ToDictionary(l => l.Record, l => l.Why);
            List(sb, o.LeftOut.Select(l => l.Record).ToList(), r => $"NOT COPIED: {r.Shown}: {why[r]}",
                r => r.Parent != null && why.ContainsKey(r.Parent) ? "each belongs to a record that isn't copied" : why[r],
                (reason, some) => $"NOT COPIED: {Count(some.Count)}, because {reason}");
            if (o.Copied.Count == 0) return sb.Append($"RESULT: NOT KEPT (none of the {Count(o.LeftOut.Count)} can be copied, so no file was written; {seconds:F1} s)").ToString();
            int replaced = o.Copied.Count(r => r.Replaces);
            int staying = o.Copied.SelectMany(r => r.Staying).Select(r => r.Offset).Distinct().Count();   // one under a cell is under its worldspace too
            // the replaced ones in a list of their own, so that many copies beside them don't cut what changed
            foreach (var some in o.Copied.GroupBy(r => r.Replaces).OrderByDescending(g => g.Key)) List(sb, some.ToList(), r => Line(o, r), r => $"{Verb(r)} {r.Rec.Sig}", (_, some) => $"{Verb(some[0])} {some.Count} {some[0].Rec.Sig}{(some.Count(r => r.Along) is > 0 and var n ? $" ({n} brought along)" : "")}");
            List(sb, o.Held, r => $"stays as {into} has it: {r.Shown} (a record that belongs to it is copied)", r => r.Rec.Sig, (type, some) => $"{some.Count} {type} stay as {into} has them (records that belong to them are copied)");
            if (o.AsNew) sb.AppendLine("note: files aren't copied. The new records use the originals' scripts and models, and a new dialogue line has no voice file.");
            if (o.Into != null) sb.AppendLine($"from {into}: {(replaced == 0 ? $"its {Count(o.Into.Records.Count)}" : Count(o.Into.Records.Count - replaced, "other record"))}{(staying > 0 ? $", {staying} of them under {(replaced == 1 ? "the replaced one" : "replaced ones")}" : "")}{(o.Into.Renumbered ? ", with new numbers for its own ones, because a new master comes before them" : "")}");
            if (o.Texts != null) sb.AppendLine(OwnTexts.Line(o.TextCount, Path.GetFileName(o.Input)));
            foreach (var m in o.Masters.Where(m => m.Why != "")) sb.AppendLine($"master {SafeText.OneLine(m.Name)}: {m.Why}");
            foreach (var p in o.Proof) sb.AppendLine($"proof {p.Name}: {(p.Passed ? "passed" : "FAILED")}: {SafeText.OneLine(p.Reason)}");
            if (o.Failed is { } f)
            {
                sb.AppendLine($"not kept: the {f.Name} proof failed: {SafeText.OneLine(f.Reason)}. The new file was deleted; {SafeText.OneLine(Path.GetFileName(o.Input))} {(into != null ? $"and {into} are" : "is")} unchanged.");
                return sb.Append($"RESULT: NOT KEPT (the {f.Name} proof failed; {seconds:F1} s)").ToString();
            }
            foreach (var w in o.Warnings) sb.AppendLine($"WARNING: {SafeText.OneLine(w)}");
            foreach (var left in CopiedGroups.Notes(o)) sb.AppendLine($"NOTE: {left}");
            sb.AppendLine($"kept {SafeText.OneLine(o.Out)}");
            var along = (replaced > 0 ? $", {replaced} of them in place of {into}'s" : "") + (o.AsNew ? $", {o.Copied.Count(r => r.AsNew)} of them as new" : "") + (o.Copied.Count(r => r.Along) is > 0 and var n ? $", {n} of them brought along" : "");
            var tail = $"{o.Proof.Count} proofs passed; {outName}; {seconds:F1} s)";
            return o.LeftOut.Count > 0
                ? sb.Append($"RESULT: INCOMPLETE ({o.Copied.Count} of {Count(o.Copied.Count + o.LeftOut.Count)} copied{along}, {o.LeftOut.Count} left out; {tail}").ToString()
                : sb.Append($"RESULT: KEPT ({Count(o.Copied.Count)} copied{along}; {tail}").ToString();
        }
    }
}
