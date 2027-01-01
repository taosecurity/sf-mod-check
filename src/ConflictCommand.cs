// sfmodcheck conflict: reads a whole load order and reports the changes it throws away (official changes undone by
// mods, one mod's changes lost to another, ITMs, load-order problems), with a recommendation for each. Read-only:
// it writes only its report folder. Moved in from the author's older private tool on 2026-11-16 (0.5.0).
//   sfmodcheck conflict [--plugins <Plugins.txt>] [--data <Data folder>] [--extra-data <folder>] [--out <folder>]
//                       [--max-memory <GB>] [--no-assets] [--no-priorities] [--ini <file>]... [--language <code>]
//                       [--accept-file <file>]... [--quiet] [--verbose] [--log <file>]
// Exit 0 = report written, 2 = could not run, 3 = stopped at --max-memory. Every run ends with one RESULT line.
using System.Diagnostics;
using System.Globalization;
using SfModCheck.Conflict;

namespace SfModCheck;

public static class ConflictCommand
{
    public const string Usage =
        "usage: sf-mod-check conflict [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]] [--data <Data folder>]\n" +
        "                           [--extra-data <folder or archive>] [--out <folder>] [--max-memory <GB>] [--no-assets] [--no-priorities]\n" +
        "                           [--ini <file>]... [--language <code>] [--quiet] [--verbose] [--log <file>]\n" +
        "                           [--candidate <mod archive or folder>] [--accept-file <file>]...\n" +
        LoadOrderInput.VortexUsage +
        "  --extra-data  a folder, or a mod archive (.zip, .7z or .rar, unpacked to a temporary folder that is deleted afterwards);\n" +
        "                its files win over the Data folder's, and a plugin in it that Plugins.txt doesn't list is read as the last plugin\n" +
        "  --candidate   a mod archive or folder you haven't installed: it is added the same way, and only what involves it is\n" +
        "                reported: lost changes, missing masters and files, ITMs and type changes (not with --extra-data)\n" +
        "  --accept-file a text file of lost changes you accept, one per line: <record>:<losing plugin>:<winning plugin>:<field>[,<field>...]\n" +
        "                (the report has a ready-made line for each), or a .modgroups file of plugins that were checked together. The\n" +
        "                changes stay in the report, marked as accepted, and don't count";

    public static readonly CommandSpec Spec = new("conflict", "Report the changes a load order throws away.")
    {
        Help = "Reads the whole load order and reports the official changes that mods undo, the changes one mod loses to another, " +
               "identical-to-master records and load-order problems, with a recommendation for each. It writes only its report folder.",
        Options =
        [
            ..LoadOrderInput.Options(archives: ArchiveInput.Use.Everything),
            new("--candidate", "A mod archive or folder you are thinking of installing. It is added to the load order as --extra-data adds it, and only what involves its plugins is reported.",
                    Accepts.Folder, Accepts.Archive)
                { What = "a mod archive (.zip, .7z or .rar) or folder", Example = "SomeMod-1.2.zip", Excludes = ["--extra-data"] },
            new("--out", "The folder for the report. Without it, sf-mod-check-conflict in the current folder.", Accepts.Folder)
                { What = "a folder", Example = "conflict-report", Output = true },
            CommonOptions.MaxMemory,
            new("--no-assets", "Skip the check for missing scripts, models, materials, textures and sounds. The archives are still counted.", Accepts.Switch),
            new("--accept-file", "A text file of lost changes you accept, one per line as the report prints them, or a .modgroups file of plugins that were checked together. They are still listed, marked as accepted, and don't count.", Accepts.File)
                { What = "a text file of lost changes you accept (one per line), or a .modgroups file", Example = "accepted.txt", Repeatable = true },
            new("--no-priorities", "Count every differing field as a lost change, without the field priorities that show benign ones apart.", Accepts.Switch),
            CommonOptions.Ini,
            CommonOptions.Language,
            CommonOptions.QuietHeading,
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        Writes = WriteKind.Folder,
        WritesTo = "--out",
        Returns =
        [
            new(OutputKind.Text, "stdout"),
            new(OutputKind.Html, "--out") { File = "report.html" },
            new(OutputKind.Markdown, "--out") { File = "report.md" },
            new(OutputKind.Json, "--out") { File = "conflicts.json", Records = "lost" },
        ],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The report was written."),
            new(2, ExitResult.Failed, "It could not run."),
            new(3, ExitResult.Failed, "It stopped at --max-memory, so no report was written."),
        ],
    };

    public static int Run(string[] a, string version, string byline)
    {
        try
        {
            var code = RunLogged(a, version, byline, out var resultPrinted, out var cantWhy);
            if (code == 2 && !resultPrinted) Console.WriteLine($"RESULT: CANNOT CHECK ({cantWhy})");
            return code;
        }
        catch (Exception e)
        {
            // name the plugin and record it stopped at (0.5.1), and the record Mutagen names in its exception, if any
            // Running out of memory ends here too (Fatal.cs): the plugins are closed by now, and Fatal.ResultLine frees
            // the rest before the line is built.
            Console.WriteLine(Fatal.ResultLine(e, () =>
            {
                var where = Analyzer.Where.Length > 0 ? $" while {Analyzer.Where}" : "";
                var rec = Analyzer.RecordOf(e) is { Length: > 0 } r ? $" at {r}" : "";
                return $"RESULT: CANNOT CHECK ({e.GetType().Name}{rec}{where}: {SafeText.OneLine(e.Message.Split('\n')[0])})";
            }));
            Fatal.AfterResult(() =>
            {
                Console.Error.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log sf-mod-check-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { Log.Close(); }
    }

    /// <summary>The RESULT line's assets part (0.6.0): ", 3 missing assets (1 script, 2 models)" and any unreadable
    /// archives; nothing when none are missing (so a load order with none reads as before).</summary>
    internal static string MissingAssetsPart(Analysis a)
    {
        if (!a.AssetsChecked) return "";
        var part = a.MissingAssets.Count > 0
            ? $", {a.MissingAssets.Count} missing asset{(a.MissingAssets.Count == 1 ? "" : "s")} ({Report.Kinds(a)})"
            : "";
        if (a.UnreadableArchives.Count is var u and > 0) part += $", {u} archive{(u == 1 ? "" : "s")} that can't be read";
        return part;
    }

    /// <summary>The RESULT line's archive-limit part (0.6.0): ", WARNING 261 general archives (over 256)" per registry
    /// over the limit; nothing otherwise, so ordinary runs read as in 0.5.3.</summary>
    internal static string ArchiveLimitPart(Analysis a)
    {
        if (!a.ArchivesCounted) return "";
        var part = "";
        void One(int n, string kind)
        {
            if (n <= AssetIndex.ArchiveSlots) return;
            part += a.LimitFix?.State switch
            {
                Ba2LimitFix.Status.Confirmed => n > Ba2LimitFix.Slots
                    ? $", WARNING {n} {kind} archives (over BA2 Limit Fix's {Ba2LimitFix.Slots})"
                    : $", {n} {kind} archives (over {AssetIndex.ArchiveSlots}, handled by BA2 Limit Fix)",
                Ba2LimitFix.Status.Unconfirmed => $", WARNING {n} {kind} archives (over {AssetIndex.ArchiveSlots}; BA2 Limit Fix not yet confirmed)",
                _ => $", WARNING {n} {kind} archives (over {AssetIndex.ArchiveSlots})",
            };
        }
        One(a.GnrlArchives, "general");
        One(a.Dx10Archives, "texture");
        // with --no-assets the assets part is empty, so archives left out of the counts are named here (code review 0.6.0)
        if (!a.AssetsChecked && a.UnreadableArchives.Count is var u and > 0) part += $", {u} archive{(u == 1 ? "" : "s")} that can't be read (not counted)";
        return part;
    }

    /// <summary>The RESULT line's errors part: the read problems (records not compared), and apart from them the plugins
    /// whose texts weren't compared, though their records were (0.43.0), and the assets step's own notes (it stopped, or
    /// passed --max-memory during its lookups), which don't mean records went uncompared (code review 0.6.0). All are
    /// listed in the report's "Tool limits hit".</summary>
    internal static string ErrorsPart(Analysis a)
    {
        var (read, texts) = (a.Errors.Count - a.AssetNotes - a.MissingTexts.Count, a.MissingTexts.Count);
        var part = read > 0 ? $", {read} read problems (records not compared; see the report's \"Tool limits hit\")" : "";
        if (texts > 0) part += $", {texts} plugin{(texts == 1 ? "" : "s")} whose texts weren't compared (see the report's \"Tool limits hit\")";
        if (a.AssetNotes > 0) part += $", {a.AssetNotes} assets-check note{(a.AssetNotes == 1 ? "" : "s")} (see the report's \"Tool limits hit\")";
        return part;
    }

    /// <summary>The RESULT line's field-priority part (0.10.0): "2 benign entries shown apart (1 critical lost-change
    /// entry), " with priorities on; nothing with --no-priorities, so that line reads as in 0.9.1.</summary>
    internal static string BenignPart(Analysis a)
    {
        if (!a.PrioritiesOn) return "";
        var b = a.Benign.Count;
        var c = a.Lost.Count(l => l.Fields.Any(a.CriticalFields.Contains));
        return $"{b} benign entr{(b == 1 ? "y" : "ies")} shown apart" +
               (c > 0 ? $" ({c} critical lost-change entr{(c == 1 ? "y" : "ies")})" : "") + ", ";
    }

    /// <summary>Applies the built-in field priorities to the analysis and logs what moved and why.</summary>
    static void ApplyPriorities(Analysis analysis)
    {
        Analyzer.Where = "applying the field priorities";
        var table = FieldPriorityTable.Load();
        var before = analysis.Lost.Count;
        table.Apply(analysis);
        var critical = analysis.Lost.Count(l => l.Fields.Any(analysis.CriticalFields.Contains));
        Log.Write($"field priorities: on (data\\field-priorities.txt): {before} lost-change entries before; {analysis.Lost.Count} kept " +
                  $"({critical} with a critical field, listed first), {analysis.Benign.Count} benign entries shown apart");
        foreach (var l in analysis.Benign)
            Log.Write($"field priorities: shown apart: {l.RecordType} {SafeText.OneLine(l.EditorID)} [{l.FormKey}] {l.Winner} over {l.Loser}: " +
                      string.Join(", ", l.Fields.Select(f => $"{f.Name} ({table.NameOf(l, f)})")));
        foreach (var l in analysis.Lost.Where(l => l.Fields.Any(analysis.CriticalFields.Contains)))
            Log.Write($"field priorities: critical: {l.RecordType} {SafeText.OneLine(l.EditorID)} [{l.FormKey}] {l.Winner} over {l.Loser}: " +
                      string.Join(", ", l.Fields.Where(analysis.CriticalFields.Contains).Select(f => f.Name)) +
                      (l.Injected == true ? $" (injected: {l.FormKey.ModKey.FileName} holds no version)"
                       : l.Injected is null && FieldPriorityTable.IsInjected(l) ? $" (taken as injected: {l.FormKey.ModKey.FileName} or its version of the record couldn't be read in full)" : ""));
    }

    static readonly string[] ReportFiles ={ "report.md", "report.html", "conflicts.json" };

    /// <summary>Deletes the three report files after a failed write; returns those still there (a missing file or folder
    /// is no error). fatal: after running out of memory, any error deleting one file moves on to the next (review 0.5.3).</summary>
    static List<string> DeleteReportFiles(string outDir, bool fatal)
    {
        // Never throws a recoverable error, so the files already known to be left are never lost; out of memory is best
        // effort (the fatal caller swallows anything and goes on with the first error).
        var left = new List<string>(ReportFiles.Length);
        // Path.Combine of two non-null strings never throws on .NET (it checks only for null), so the path is built
        // outside the try (0.5.4: building it inside left a null-path branch that could never run).
        foreach (var f in ReportFiles)
        {
            var path = Path.Combine(outDir, f);
            try { File.Delete(path); }
            // no folder, so no file: not an error, like a missing file (0.5.4: was logged). Linux and macOS may give another
            // IOException for a path whose parent isn't a folder, so the folder itself is asked (review).
            catch (IOException x) when (x is DirectoryNotFoundException || !Directory.Exists(outDir)) { }
            catch (Exception x) when (fatal || Fatal.Recoverable(x))
            {
                if (!fatal)
                {
                    // the full exception (0.5.4): the type and message alone left out where it failed
                    try { Log.Write($"report cleanup: {path}: {x}"); }
                    catch (Exception z) when (Fatal.Recoverable(z)) { }
                }
                try { if (File.Exists(path)) left.Add(path); } catch (Exception y) when (fatal || Fatal.Recoverable(y)) { left.Add(path); }
            }
        }
        return left;
    }

    static int RunLogged(string[] a, string version, string byline, out bool resultPrinted, out string cantWhy)
    {
        Analyzer.MaxManagedBytes = 0; Analyzer.Progress = null; Analyzer.Where = "";   // fresh settings for every run in one process (0.5.0)
        resultPrinted = false;
        cantWhy = "bad arguments; see the message above";
        string? outDir = null, logFile = null;
        double maxGb = 0;
        bool quiet = false, verbose = false, noAssets = false, noPriorities = false;
        var inis = new List<string>();
        AcceptedConflicts? accepts = null;
        var language = "en";
        using var input = new LoadOrderInput(archives: ArchiveInput.Use.Everything, command: "conflict");
        var reader = new OptionReader(Spec);
        input.Register(reader);
        reader.Value("--out", v => { outDir = v; });
        reader.Value("--max-memory", m => double.TryParse(m, NumberStyles.Float, CultureInfo.InvariantCulture, out maxGb) && double.IsFinite(maxGb) && maxGb >= 0.000001 && maxGb <= 1_000_000
            ? null   // under 1 KB rounds toward no limit; tiny values stop at once on purpose (tests use 0.000001)
            : new($"--max-memory needs a number of GB from 0.000001 to 1000000, not \"{m}\", for example: --max-memory 8"));
        reader.Value("--log", v => { logFile = v; });
        reader.Value("--candidate", v => { input.Candidate = v; return null; },
            before: () => input.Candidate != null ? new("--candidate was given twice: run it once for each mod.") : null);
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Switch("--no-assets", () => noAssets = true);
        reader.Switch("--no-priorities", () => noPriorities = true);
        reader.Value("--ini", inis.Add);
        reader.Value("--accept-file", v => (accepts ??= new()).Read(v) is { } bad ? new(bad) : null);
        reader.Value("--language", lang =>
        {
            if (lang.Length is < 2 or > 6 || !lang.All(char.IsAsciiLetter))   // 6: zhhans (code review 2026-11-18)
                return new($"--language needs a voice language code as in the archive names (en, de, fr, es, it, ja, pl, ptbr, zhhans), not \"{lang}\"");
            language = lang;
            return null;
        });
        reader.Argument(v => new($"unexpected argument {v} (conflict reads the whole load order; give its Plugins.txt with --plugins, or with MO2 the instance folder with --mo2)", ShowUsage: true));
        if (reader.Read(a, out var help) is { } problem) { problem.Print(Usage); return 2; }
        // help that was asked for: stdout, exit 0, no RESULT line (0.13.0)
        if (help) { Console.WriteLine(Usage); return 0; }
        if (!quiet) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        // 0.31.1 (next step 8): the log never goes over an --ini file the run reads
        if (logFile != null && Log.ToFile(logFile, [.. Log.KeepInis(inis), .. (accepts?.Files ?? []).Select(f => (f, "the --accept-file file"))]) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
        Log.Write($"sf-mod-check {version} conflict on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");

        // The load order (LoadOrderInput, 0.16.0): --plugins, else the game's own Plugins.txt, or an MO2 profile with --mo2.
        // Without one it stops: guessing an order (every plugin in Data, alphabetical) gives wrong answers.
        if (!input.Resolve(out var why)) { cantWhy = why; return 2; }
        if (input.PluginNotSettled(out var open)) { cantWhy = open; return 2; }
        if (AssetIndex.IniProblem(inis) is { } badIni) { Console.Error.WriteLine(badIni.Message); cantWhy = badIni.Why; return 2; }
        var dataDir = input.DataDir;
        var pluginsTxt = input.PluginsTxt!;
        outDir = Path.GetFullPath(outDir ?? "sf-mod-check-conflict");
        Log.Write($"report folder: {outDir}");
        if (input.OutInStaging(outDir) is { } inStaging) { Console.Error.WriteLine(inStaging.Message); cantWhy = inStaging.Why; return 2; }
        if (maxGb > 0) { Analyzer.MaxManagedBytes = (long)(maxGb * 1e9); Log.Write($"memory limit: {maxGb.ToString(CultureInfo.InvariantCulture)} GB"); }

        var sw = Stopwatch.StartNew();
        Analyzer.Info = quiet ? _ => { } : Console.Error.WriteLine;
        if (Log.On) Analyzer.Progress = Log.Write;
        LoadOrderSetup lo;
        try { lo = input.Build(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            cantWhy = $"the load order can't be read: {e.GetType().Name}";
            Console.Error.WriteLine($"can't read the load order: {e.Message} Check that this account can read that file or folder, close any program that has a plugin open (such as the Creation Kit), and try again.");
            Log.Write($"stopped: reading the load order: {e}");
            return 2;
        }
        try
        {
            var mods = lo.Plugins.Count(p => !p.Official);
            lo.ReadInFull();   // 0.36.0: names the records whose fields can't all be compared
            Log.Write($"loaded {lo.Plugins.Count} plugins ({lo.Plugins.Count - mods} official, {mods} mods), {lo.ProblemCounts}");
            lo.LogProblems();
            if (!quiet) Console.Error.WriteLine($"Loaded {lo.Plugins.Count} plugins ({lo.ProblemCounts}) in {sw.Elapsed.TotalSeconds:F0} s");

            if (LoadOrderInput.NoneRead(lo, input.Order().Listed, LoadOrderInput.WhereToLook, out var none, candidate: input.CandidatePlugins)) { cantWhy = none; return 2; }

            Analysis analysis;
            try { analysis = Analyzer.Run(lo.Plugins, classes: new(noPriorities ? null : FieldPriorityTable.Load())); }
            catch (MemoryLimitException e)
            {
                resultPrinted = true;
                Console.WriteLine($"RESULT: STOPPED ({SafeText.OneLine(e.Message)}; no report written)");
                Console.Error.WriteLine("Try a smaller load order, or raise --max-memory if this computer has the memory.");
                Log.Write($"stopped at the memory limit: {e.Message}");
                return 3;
            }
            // Field priorities (0.10.0): the lost changes are split here, never in Analyzer.Run, so patch and triage are unchanged.
            if (noPriorities) Log.Write("field priorities: off (--no-priorities); every differing field counts as a lost change, as in 0.9.1");
            else ApplyPriorities(analysis);
            accepts?.Apply(analysis, lo.Plugins);   // after the priorities, so what they call benign needs no line
            // the assets check (0.6.0): every active plugin's archives load; each mod plugin's scripts, models, materials,
            // textures and sounds are looked up in them and in loose files (the --extra-data folder first, then Data)
            // the archive counts per registry are made either way (--no-assets reads only each archive's header)
            // (with --mo2: MO2's Overwrite and enabled mod folders between them, in MO2's order)
            var assetDirs = input.AssetDirs;
            // A failure here (a folder this account can't list, a disk error) is noted in the report's errors and the
            // report is still written: the slow analysis is done (code review 2026-11-18).
            try
            {
                if (noAssets)
                {
                    Log.Write("assets: skipped (--no-assets); counting archives only");
                    Analyzer.Where = "counting the archives the game loads";
                    Assets.CountArchives(lo.Plugins, assetDirs, AssetIndex.DefaultInis(dataDir, inis), language, analysis);
                }
                else
                {
                    Analyzer.Where = "checking scripts, models, materials, textures and sounds (the assets check)";
                    Assets.CheckLoadOrder(lo.Plugins, assetDirs, AssetIndex.DefaultInis(dataDir, inis), language, analysis);
                    if (!quiet) Console.Error.WriteLine($"Checked scripts, models, materials, textures and sounds: {analysis.MissingAssets.Count} missing, {analysis.ArchivesRead} archives read");
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                analysis.AssetsFailed = $"{e.GetType().Name}: {SafeText.OneLine(e.Message)}";
                analysis.Errors.Add($"the {(noAssets ? "archive count" : "assets check")} stopped while {Analyzer.Where} ({analysis.AssetsFailed}), " +
                                    "so its results are missing or incomplete");
                analysis.AssetNotes++;
                Log.Write($"assets: stopped ({analysis.AssetsFailed})");
                // a warning, like the archive-limit lines below: shown with --quiet too (code review 0.6.0)
                Console.Error.WriteLine($"WARNING: the {(noAssets ? "archive count" : "assets check")} stopped ({analysis.AssetsFailed}); the report notes it");
            }
            Assets.FindLimitFix(input.Mo2?.ModDirs.Select(DataFolder.ForAssets) ?? input.Vortex?.ModDirs.Select(DataFolder.ForAssets) ?? [], dataDir, analysis);
            foreach (var w in Assets.ArchiveLimitWarnings(analysis)) Console.Error.WriteLine($"WARNING: {w}");
            if (!quiet && Assets.ArchiveLimitNote(analysis) is { } limitNote) Console.Error.WriteLine($"note: {limitNote}");
            var candidate = input.CandidateName is { } named ? new CandidateFilter(named, input.CandidatePlugins) : null;
            candidate?.Apply(lo, analysis, input.Order().Listed);
            if (accepts != null)
            {
                foreach (var w in accepts.Warnings) { Console.Error.WriteLine($"WARNING: {w}"); Log.Write($"accept file: WARNING: {w}"); }
                foreach (var line in accepts.UsedGroups.SelectMany(g => new[] { accepts.Hiding(g) is { } h ? $"{h}; the report lists them as accepted" : null, accepts.NotHiding(g) }).OfType<string>())
                {
                    if (!quiet) Console.Error.WriteLine($"note: {line}");
                    Log.Write($"accept file: {line}");
                }
                foreach (var c in accepts.Changes) Log.Write($"accept file: accepted by {string.Join(" and ", c.By)}: {AcceptedConflicts.LineFor(c.Change)}");
            }
            Recommend.Candidate = candidate == null ? null : (candidate.Plugins, Path.GetFullPath(input.Candidate!));
            Analyzer.Where = $"writing the report to {outDir}";
            Recommend.ReportDir = outDir;
            Recommend.DataDir = dataDir;
            Recommend.PluginsTxt = pluginsTxt;
            Recommend.Mo2 = input.Mo2 is { } m2 ? (m2.Instance, m2.Profile) : null;
            Recommend.Vortex = input.Vortex;
            Recommend.Mo2Options = input.RerunOptions();
            try { Report.Write(outDir, lo, analysis); }
            catch (Exception e)
            {
                // Any failure part way (out of memory, a full disk, a file another program holds open) would leave new
                // and old report files mixed: never leave a report that looks whole (code review 0.5.2; every failure
                // since 0.5.3, IO errors included). A file that can't be deleted is named, so nobody trusts it.
                // Out of memory: as little as possible (the deletes and one fixed note, best effort), so the first error
                // is the one that goes on.
                if (Fatal.IsFatal(e))
                {
                    try
                    {
                        if (DeleteReportFiles(outDir, fatal: true).Count > 0)
                            Console.Error.WriteLine("note: some report files could not be removed and may be old or incomplete");
                    }
                    catch (Exception) { }   // never replace the first error
                    throw;
                }
                // recoverable errors stay inside; running out of memory here stops the run, as everywhere (Fatal.cs)
                var left = DeleteReportFiles(outDir, fatal: false);
                if (left.Count > 0)
                {
                    Console.Error.WriteLine($"note: these report files could not be removed and may be old or incomplete: {string.Join(", ", left)}");
                    Log.Write($"report files left after the failure: {string.Join(", ", left)}");
                }
                if (e is not (IOException or UnauthorizedAccessException)) throw;
                cantWhy = $"the report can't be written to {outDir}";
                Console.Error.WriteLine($"can't write the report to {outDir}: {e.Message} Give --out a folder you can write to.");
                Log.Write($"stopped: writing the report: {e}");
                return 2;
            }

            var official = analysis.Lost.Count(l => l.LoserOfficial);
            if (!quiet) Console.WriteLine($"sf-mod-check {version} conflict: {lo.Plugins.Count} plugins ({lo.Plugins.Count - mods} official, {mods} mods), {analysis.RecordsOverriddenByMods} records overridden by mods");
            foreach (var w in analysis.MissingTexts) Console.Error.WriteLine($"WARNING: {w}");   // 0.43.0
            var notes = analysis.Errors.Except(analysis.MissingTexts).ToList();
            foreach (var err in notes.Take(5)) Console.Error.WriteLine($"note: {err}");
            if (notes.Count > 5) Console.Error.WriteLine($"note: ... and {notes.Count - 5} more (the report's \"Tool limits hit\" section)");
            var onlyFor = candidate == null ? "" : $", counting only what involves {string.Join(", ", candidate.Plugins.Select(SafeText.OneLine))}" +
                (candidate.NotLoaded(lo).ToList() is { Count: > 0 } skipped ? $" ({string.Join(", ", skipped.Select(SafeText.OneLine))} not loaded, so not compared)" : "") +
                (candidate.NotCompared.Count is var nc and > 0 ? $", {nc} other active mod{(nc == 1 ? "" : "s")} not compared with it in full (named in the report)" : "");
            Console.WriteLine($"RESULT: OK, {analysis.Lost.Count} lost-change entries ({official} official, {analysis.Lost.Count - official} mod vs mod), " +
                              (analysis.Accepted?.ResultPart ?? "") + BenignPart(analysis) +
                              $"{analysis.Itms.Count} ITMs, {lo.ProblemCounts}" +
                              $"{(analysis.TypeChanges.Count is var tcn and > 0 ? $", {tcn} override{(tcn == 1 ? "" : "s")} that change{(tcn == 1 ? "s" : "")} a record's type" : "")}" +
                              (analysis.Unused.Count is var un and > 0 ? $", {un} script property value{(un == 1 ? "" : "s")} of partial quests that count{(un == 1 ? "s" : "")} as not used by the game" : "") +
                              MissingAssetsPart(analysis) + ArchiveLimitPart(analysis) +
                              ErrorsPart(analysis) + onlyFor + " " +
                              $"(report: {Path.Combine(outDir, "report.html")}; {sw.Elapsed.TotalSeconds:F0} s)");
            Fatal.AfterResult(() => Log.Write($"result: {analysis.Lost.Count} lost-change entries, {analysis.Itms.Count} ITMs, {lo.ProblemCounts}, " +
                      $"{analysis.TypeChanges.Count} type-changing overrides, " +
                      (analysis.AssetsChecked ? $"{analysis.MissingAssets.Count} missing assets, " : "assets not checked, ") +
                      $"{analysis.GnrlArchives} general and {analysis.Dx10Archives} texture archives, " +
                      $"{analysis.Errors.Count} errors, exit code 0, {sw.Elapsed.TotalSeconds:F1} s, peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1e9:F1} GB"));   // after the RESULT line: nothing may print a second one
            return 0;
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }
}
