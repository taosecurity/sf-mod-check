// sf-mod-check (sfmodcheck until 0.8.0): read-only checks of Starfield mods. Command "check" covers the error check our
// build gates use: it prints ERROR / WARNING lines, a HINT line per check that found something, and one RESULT line.
// Exit 0 = no errors, 1 = errors, 2 = could not run.
//   sf-mod-check check <plugin> [--data <Data folder>] [--masters-dir <folder>]... [--max <lines per check>] [--quiet] [--no-hints]
//                    [--no-assets] [--ini <file>]... [--language <code>] [--editorid-prefix <p> [--editorid-exceptions <file>]] (0.31.0)
//                             [--verbose] [--log <file>]        (troubleshooting log: Log.cs)
//   sf-mod-check conflict [--plugins <Plugins.txt>] [--data D] [--extra-data F] [--out F] [--max-memory GB] [--no-assets]
//                       [--no-priorities] [--ini F]... [--language C] [--quiet] [--verbose] [--log <file>]        (whole load order: ConflictCommand.cs; exit 0, 2 or 3)
//   sf-mod-check release <zip>... [...]          (release zips: ReleaseCommand.cs; exit 0, 1 or 2)
//   sf-mod-check triage <mod> [...]              (first-pass report on someone else's mod: TriageCommand.cs; exit 0 or 2)
//   sf-mod-check patch [...]                     (builds a local conflict patch: PatchCommand.cs, 0.9.0; exit 0, 1, 2 or 3)
//   sf-mod-check diff <old> <new> [...]          (two versions of a plugin or mod: DiffCommand.cs, 0.11.0; exit 0, 1 or 2)
//   sf-mod-check version-patch <old> <new> --out <patch> [...]  (the changes of a new version as a patch of the old one: VersionPatchCommand.cs, 0.44.0; exit 0, 1 or 2)
//   sf-mod-check find <record> [...]             (looks up one record in a load order: FindCommand.cs, 0.16.0; exit 0, 1 or 2)
//   sf-mod-check overrides [...]                 (records two or more mods hold, by type: OverridesCommand.cs, 0.26.0; exit 0, 1 or 2)
//   sf-mod-check summary <plugin | archive>    (what one plugin adds and changes: SummaryCommand.cs, 0.26.0; exit 0 or 2)
//   sf-mod-check spec-check <plugin> <spec>    (a built plugin against the table that described it: SpecCheckCommand.cs, 0.38.1; exit 0, 1 or 2)
//   sf-mod-check flags <plugin | archive>...   (what a plugin's header holds and which record flags it sets: FlagsCommand.cs, 0.36.1; exit 0, 1 or 2)
//   sf-mod-check text <plugin | archive>       (the player-facing strings one plugin adds or changes: TextCommand.cs, 0.28.0; exit 0, 1 or 2)
//   sf-mod-check forbidden-text <input> --words <file>   (words that must not appear in a release: ForbiddenTextCommand.cs, 0.36.1; exit 0, 1 or 2)
//   sf-mod-check cell <cell> | --ref | --near    (what a cell holds or what is near a point: CellCommand.cs, 0.27.0; exit 0 or 2)
//   sf-mod-check lines <NPC> [...]               (the dialogue lines one NPC can speak: LinesCommand.cs, 0.21.0; exit 0, 1 or 2)
//   sf-mod-check scenes <NPC | quest> [...]      (an NPC's or a quest's conversations as a tree, checked: ScenesCommand.cs, 0.24.0; exit 0, 1 or 2)
//   sf-mod-check voice-lines <plugin> [...]      (a plugin's voiced lines as a voice-tool TSV: VoiceLinesCommand.cs, 0.21.0; exit 0 or 2)
//   sf-mod-check asset-use <plugin> [...]        (the model and voice files a plugin names, and the mod's files nothing names: AssetUseCommand.cs, 0.38.1; exit 0, 1 or 2)
//   sf-mod-check ba2 list|extract <archive> ... (lists or extracts a BA2's files: Ba2Command.cs, 0.22.0; exit 0, 1 or 2)
//   sf-mod-check voice-format <input>... (a report of voice files' formats and lip files: VoiceFormatCommand.cs, 0.23.0; exit 0 or 2)
//   sf-mod-check edit <plugin> --out <new> ...  (a few safe edits written to a new, proved file: EditCli.cs, 0.25.0; exit 0, 1 or 2)
//   sf-mod-check copy <plugin> --record <record>... --out <new>  (records as overrides in a new, proved plugin: CopyCommand.cs, 0.37.0; exit 0, 1 or 2)
//   sf-mod-check localize <plugin> --out <new folder>  (a plugin's texts into string files, one set for each language, and back: LocalizeCommand.cs, 0.41.0; exit 0, 1 or 2)
//   sf-mod-check recipe <file> --out <new folder> | --check <folder>  (a text file of edit and copy commands: RecipeCommand.cs, 0.39.0; exit 0, 1 or 2)
//   sf-mod-check clean <plugin | archive | folder> [...]  (ITMs, deleted references and unused masters, into a new folder: CleanCommand.cs, 0.34.0; exit 0, 1 or 2)
//   sf-mod-check kept-files [--remove unused|all [--yes]]  (what this tool keeps on disk, and removing it: KeptFilesCommand.cs, 0.40.0; exit 0, 1 or 2)
//   sf-mod-check new <plugin> [...]             (a new plugin with nothing in it: NewCommand.cs, 0.43.0; exit 0 or 2)
//   sf-mod-check skips <mod> [...]              (what the quest stages that a mod sets or skips do: SkipsCommand.cs, 0.43.0; exit 0, 1 or 2)
//   sf-mod-check commands [--json]               (this tool's own commands, as text or as the PMT command list: CommandsCommand.cs, 0.36.0; exit 0 or 2)
//   sf-mod-check <plugin> [...]                  (same as check: older callers, and a plugin dropped on the exe)
//   sf-mod-check --version
// Hidden maintenance modes (run on the official masters after a game update):
//   sf-mod-check --census <plugin>...      (raw layout counts; used to set the structure rules)
//   sf-mod-check --learn-link-types <out> [Data]     (record types each Mutagen link type points to)
//   sf-mod-check --learn-conditions <out> [Data]     (condition form parameters in the official masters)
//   sf-mod-check --learn-condition-functions <out> [Data]   (function numbers the masters use that Mutagen lacks)
//   sf-mod-check --learn-scene-quirks <out> [Data]   (official scenes the scenes rule must skip)
//   sf-mod-check --learn-required-fields <out> [Data]   (fields every official record of a type has; 0.10.0)
// Until 2026-11-09 (0.3.0) this program was called StarfieldPluginCheck.
using System.Diagnostics;
using SfModCheck;

// The version comes from the csproj's <Version>, the only place it is set (0.5.4: Program.cs kept its own constant
// until then, and 0.5.3's release candidate said 0.5.2).
var Version = ProgramVersion.Current;
// Attribution (the author's request, 2026-11-11): stderr at the start of a check (not with --quiet), and --version.
var Byline = "sf-mod-check " + Version + " by Richard Bejtlich - GPL-3.0 - https://github.com/taosecurity/sf-mod-check";
// A plugin past this many records (the header's count) gets the memory note on stderr. Mods stay far below it; the
// official Starfield.esm has about 3.8 million and needs over 30 GB of memory to check.
const int LargeRecordCount = 500_000;

SafeConsoleWriter.Install();   // plugin text never reaches the terminal raw (0.4.1)
var code = Dispatch(args);
if (Interactive.OwnsConsole())
{
    // Started by dropping a plugin on the exe (or by double-clicking it): keep the window open so the result can be read.
    Console.Error.WriteLine();
    Console.Error.Write("Press Enter to close this window.");
    Console.ReadLine();
}
return code;

int Dispatch(string[] args)
{
    TextsOnLinux.Prepare();   // 0.40.0: before any command opens a plugin
    // SFMODCHECK_CACHE_DIR moves both caches, for every mode (the tests use it; so can a portable install).
    if (Environment.GetEnvironmentVariable("SFMODCHECK_CACHE_DIR") is { Length: > 0 } cacheDir)
    {
        try { LearnedCache.Root = Path.GetFullPath(cacheDir); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Console.Error.WriteLine($"SFMODCHECK_CACHE_DIR is not a usable folder path (\"{cacheDir}\": {e.Message}). Fix or clear that environment variable.");
            Console.WriteLine("RESULT: CANNOT CHECK (SFMODCHECK_CACHE_DIR is not a usable folder path)");
            return 2;
        }
    }
    // 0.33.0: SFMODCHECK_MIRROR turns on the Data-folder copy (DataMirror.cs, DataFolder.cs): plugins are read from an
    // up-to-date copy there, made the first time a command reads the Data folder's plugins.
    if (Environment.GetEnvironmentVariable("SFMODCHECK_MIRROR") is { Length: > 0 } mirror)
    {
        string? bad = null;
        try
        {
            var full = Path.GetFullPath(mirror);
            if (File.Exists(full)) bad = "that is a file, not a folder";
            else DataFolder.MirrorRoot = full;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { bad = e.Message; }
        if (bad != null)
        {
            Console.Error.WriteLine($"SFMODCHECK_MIRROR is not a usable folder path (\"{SafeText.OneLine(mirror)}\": {bad}). Fix or clear that environment variable.");
            Console.WriteLine("RESULT: CANNOT CHECK (SFMODCHECK_MIRROR is not a usable folder path)");
            return 2;
        }
    }
    // every command spells it --quiet, and no option takes a value starting with "--" (OptionReader.TakeValue)
    DataFolder.Quiet = args.Contains("--quiet");
    if (args.Length == 1 && args[0] == "--version")
    {
        Console.WriteLine(Byline);
        Console.WriteLine("Reads plugins with Mutagen (https://github.com/Mutagen-Modding/Mutagen), by Noggog and the Mutagen contributors.");
        Console.WriteLine("Free software: you can share and change it under the GNU GPL version 3. It comes with no warranty.");
        return 0;
    }

    if (args.Length >= 2 && args[0] == "--learn-scene-quirks")
    {
        Rules.LearnSceneQuirks(LearnData(args), args[1]);
        return 0;
    }

    if (args.Length >= 2 && args[0] == "--learn-conditions")
    {
        Rules.LearnConditions(LearnData(args), args[1]);
        return 0;
    }

    if (args.Length >= 2 && args[0] == "--learn-condition-functions")
    {
        Rules.LearnConditionFunctions(LearnData(args), args[1]);
        return 0;
    }

    if (args.Length >= 2 && args[0] == "--learn-required-fields")
    {
        RequiredFields.Learn(LearnData(args), args[1]);
        return 0;
    }

    // Hidden: the gap check alone, with mutagen-gap-check.py's own arguments (tools\gap_parity.py compares the two).
    if (args.Length > 0 && args[0] == "--gap-check") return GapCheck.Cli(args.Skip(1).ToArray());

    if (args.Length >= 2 && args[0] == "--census")
    {
        foreach (var path in args.Skip(1))
        {
            var sw = Stopwatch.StartNew();
            using var f = new RawFile(path);
            int problems = 0;
            var w = new RawWalker(f, deep: true, (sev, off, text) => { if (problems++ < 20) Console.WriteLine($"  {sev} @{off:X}: {text}"); });
            w.Walk();
            Console.WriteLine($"{Path.GetFileName(path)}: {w.Records} records, {w.Groups} groups, {problems} problems, {sw.Elapsed.TotalSeconds:F1} s");
            foreach (var (k, v) in w.Census.OrderBy(k => k.Key))
                if (!k.Contains("in type 0") || k.StartsWith("group")) Console.WriteLine($"    {k}: {v}");
        }
        return 0;
    }

    if (args.Length >= 2 && args[0] == "--learn-link-types")
    {
        Checker.LearnLinkTypes(LearnData(args), args[1]);
        return 0;
    }

    // Commands: "check" (one plugin), "conflict" (a whole load order, ConflictCommand.cs, since 0.5.0) and "release"
    // (release zips, ReleaseCommand.cs, since 0.7.0). A first argument that isn't a command is read as the plugin, so
    // callers written for StarfieldPluginCheck keep working.
    if (args.Length > 0 && args[0] == "conflict") return ConflictCommand.Run(args.Skip(1).ToArray(), Version, Byline);
    if (args.Length > 0 && args[0] == "release") return ReleaseCommand.Run(args.Skip(1).ToArray(), Version, Byline);
    if (args.Length > 0 && args[0] == "triage") return TriageCommand.Run(args.Skip(1).ToArray(), Version, Byline);
    if (args.Length > 0 && args[0] == "patch") return PatchCommand.Run(args.Skip(1).ToArray(), Version, Byline);
    if (args.Length > 0 && args[0] == "diff") return DiffCommand.Run(args.Skip(1).ToArray(), Version, Byline);
    if (args.Length > 0 && args[0] == VersionPatchCommand.Spec.Name) return VersionPatchCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.44.0
    if (args.Length > 0 && args[0] == "gap") return GapCheck.Command(args.Skip(1).ToArray(), Version, Byline);   // 0.15.0
    if (args.Length > 0 && args[0] == "find") return FindCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.16.0
    if (args.Length > 0 && args[0] == "overrides") return OverridesCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.26.0
    if (args.Length > 0 && args[0] == "summary") return SummaryCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.26.0
    if (args.Length > 0 && args[0] == "spec-check") return SpecCheckCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.38.1
    if (args.Length > 0 && args[0] == "flags") return FlagsCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.36.1
    if (args.Length > 0 && args[0] == "text") return TextCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.28.0
    if (args.Length > 0 && args[0] == "forbidden-text") return ForbiddenTextCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.36.1
    if (args.Length > 0 && args[0] == "lines") return LinesCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.21.0
    if (args.Length > 0 && args[0] == "scenes") return ScenesCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.24.0
    if (args.Length > 0 && args[0] == "voice-lines") return VoiceLinesCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.21.0
    if (args.Length > 0 && args[0] == "asset-use") return AssetUseCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.38.1
    if (args.Length > 0 && args[0] == "ba2") return Ba2Command.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.22.0
    if (args.Length > 0 && args[0] == "cell") return CellCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.27.0
    if (args.Length > 0 && args[0] == "voice-format") return VoiceFormatCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.23.0
    if (args.Length > 0 && args[0] == "edit") return EditCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.25.0
    if (args.Length > 0 && args[0] == "copy") return CopyCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.37.0
    if (args.Length > 0 && args[0] == "localize") return LocalizeCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.41.0
    if (args.Length > 0 && args[0] == "recipe") return RecipeCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.39.0
    if (args.Length > 0 && args[0] == "clean") return CleanCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.34.0
    if (args.Length > 0 && args[0] == "kept-files") return KeptFilesCommand.Run(args.Skip(1).ToArray(), Version);   // 0.40.0
    if (args.Length > 0 && args[0] == "new") return NewCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.43.0
    if (args.Length > 0 && args[0] == "skips") return SkipsCommand.Run(args.Skip(1).ToArray(), Version, Byline);   // 0.43.0
    if (args.Length > 0 && args[0] == "commands") return CommandsCommand.Run(args.Skip(1).ToArray(), Version);   // 0.36.0
    if (args is ["--help" or "-h", ..]) { Console.WriteLine(CommandsCommand.FirstPage); return 0; }   // 0.42.0
    var rest = args.Length > 0 && args[0] == "check" ? args.Skip(1).ToArray() : args;
    return Check(rest);
}

// The learn modes' Data folder (the third argument, else Steam's usual folder), as the folder its plugins come from.
string LearnData(string[] a) => DataFolder.Plugins(a.Length > 2 ? a[2] : DataFolder.Default);

int Check(string[] a)
{
    try
    {
        return CheckOne(a, null);
    }
    finally { Log.Close(); }
}

// One run of check, or with "only" the run of one plugin of a list (0.44.0), whose log and first line the list has written.
// exceptions: the lines of the list's --editorid-exceptions file, which notes those that this plugin uses.
int CheckOne(string[] a, string? only, SharedEntries<string>? exceptions = null)
{
    try
    {
        var code = CheckLogged(a, only, exceptions, out var resultPrinted, out var cantWhy);
        if (code == 2 && !resultPrinted) Console.WriteLine($"RESULT: CANNOT CHECK ({cantWhy})");
        return code;
    }
    catch (Exception e)
    {
        // Anything not caught on the way (a locked or damaged file, a bad path, running out of memory): still one RESULT
        // line and exit 2 (Fatal.cs).
        Console.WriteLine(Fatal.ResultLine(e, () => $"RESULT: CANNOT CHECK ({e.GetType().Name}: {SafeText.OneLine(e.Message)})"));
        Fatal.AfterResult(() =>
        {
            Console.Error.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log sf-mod-check-log.txt and look at that file.");
            Log.Write($"stopped: {e}");
        });
        return 2;
    }
}

int CheckLogged(string[] a, string? only, SharedEntries<string>? exceptions, out bool resultPrinted, out string cantWhy)
{
    resultPrinted = false;
    cantWhy = "bad arguments; see the message above";
    if (CheckCli.Parse(a, out var given, only) is { } problem) { problem.Print(CheckCli.Usage); cantWhy = problem.Why ?? cantWhy; return 2; }
    // Help that was asked for: stdout, exit 0, no RESULT line (0.13.0; until then exit 2 with a RESULT line).
    if (given.Help) { Console.WriteLine(CheckCli.Usage); return 0; }
    var o = given.Options;
    var plugin = given.Plugin;
    bool quiet = given.Quiet, dataGiven = given.DataGiven;
    var logFile = given.LogFile;
    if (plugin == null)
    {
        Console.Error.WriteLine(args.Length == 0 ? CommandsCommand.FirstPage : CheckCli.Usage);
        if (a.Length == 0) Console.Error.WriteLine("To check a plugin, drag its .esm file onto sf-mod-check.exe, or run: sf-mod-check check MyMod.esm");
        return 2;
    }
    if (!quiet && only == null) Console.Error.WriteLine(Byline);
    if (given.Verbose) Log.ToStderr();
    // 0.31.0 bug hunt: the log never goes over the --editorid-exceptions file the run reads; 0.31.1 (next step 8): nor
    // over an --ini file (a name ending .ini was refused already; this catches any other name and a link)
    if (logFile != null && only == null && Log.ToFile(logFile, [.. EditorIdPrefix.KeepFromLog(o.EditorIdExceptions), .. Log.KeepInis(o.Inis), .. Log.KeepList(given.PluginsFrom)]) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
    Log.Write($"sf-mod-check {Version} on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
    Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
    Log.Write($"working folder: {Environment.CurrentDirectory}");
    if (only == null && given.IsList)
    {
        resultPrinted = true;
        var lines = new SharedEntries<string>([.. o.EditorIdExceptions?.Lines ?? []]);
        return PluginList.Run(given.Plugins, new("plugin", "OK", "without errors", "FAILED", "with errors", "CANNOT CHECK"), p => CheckOne(a, p, lines),
            () => CheckCli.UnusedExceptions(lines, o, given.Plugins.Count));
    }

    if (!File.Exists(plugin))
    {
        var full = Path.GetFullPath(plugin);
        var why = Directory.Exists(full) ? "that is a folder, not a plugin file" : "no such file";
        cantWhy = $"{Path.GetFileName(full)}: {why}";
        Console.Error.WriteLine($"can't check {full}: {why}. Check the path and the file name (a path with spaces needs quotes around it).");
        Log.Write($"stopped: plugin {full}: {why}");
        return 2;
    }
    o.Plugin = plugin;
    Log.Write($"plugin: {Log.Describe(plugin)}");

    // No --data and no game in Steam's usual place: a plugin sitting in a game Data folder (Game Pass and other
    // installs) uses that folder.
    string dataNote = "";
    string dataWhy = dataGiven ? "from --data" : "Steam's usual folder (no --data given)";
    if (!dataGiven && !TriageCommand.HasStarfield(o.DataDir))
    {
        var own = Path.GetDirectoryName(Path.GetFullPath(plugin))!;
        if (TriageCommand.HasStarfield(own)) { o.DataDir = own; dataNote = $"Data folder: {own} (the plugin's own folder)"; dataWhy = "the plugin's own folder (it holds Starfield.esm; Steam's usual folder doesn't)"; }
    }
    foreach (var md in o.MastersDirs)
        if (!Directory.Exists(md))
        {
            Console.Error.WriteLine($"can't use --masters-dir {Path.GetFullPath(md)}: that folder doesn't exist. Check the path " +
                                    "(a path with spaces needs quotes around it).");
            Log.Write($"stopped: --masters-dir {Path.GetFullPath(md)} doesn't exist");
            cantWhy = $"the --masters-dir folder {Path.GetFullPath(md)} doesn't exist";
            return 2;
        }
    // 0.32.0 (next step "From the 0.31.1 relay baton"): an --ini file given by hand that isn't there stops the run; 0.31.1
    // skipped it with only a log line, so a mistyped name checked the assets without the INI's archives and said OK
    if (AssetIndex.IniProblem(o.Inis) is { } badIni) { Console.Error.WriteLine(badIni.Message); cantWhy = badIni.Why; return 2; }
    if (!dataGiven && !Directory.Exists(o.DataDir))
    {
        Console.WriteLine($"RESULT: CANNOT CHECK {SafeText.OneLine(Path.GetFileName(plugin))} (no Data folder: Steam's usual folder {o.DataDir} doesn't exist; give --data)");
        Console.Error.WriteLine($"can't find the game's Data folder: Steam's usual folder {o.DataDir} doesn't exist and the plugin's own folder " +
                                "has no Starfield.esm. Run again with --data \"<the game's Data folder>\" (Game Pass: ...\\Starfield\\Content\\Data).");
        Log.Write($"stopped: no Data folder (Steam's usual folder missing, no --data)");
        resultPrinted = true;
        return 2;
    }
    if (dataGiven && !Directory.Exists(o.DataDir))
    {
        resultPrinted = true;
        Console.WriteLine($"RESULT: CANNOT CHECK {SafeText.OneLine(Path.GetFileName(plugin))} (the Data folder {SafeText.OneLine(Path.GetFullPath(o.DataDir))} doesn't exist)");
        Console.Error.WriteLine($"can't use the Data folder {Path.GetFullPath(o.DataDir)}: it doesn't exist. Give --data the game's Data folder, " +
                                "the one that holds Starfield.esm (a path with spaces needs quotes around it).");
        Log.Write($"stopped: Data folder {Path.GetFullPath(o.DataDir)} doesn't exist");
        return 2;
    }
    var hasStarfield = TriageCommand.HasStarfield(o.DataDir);
    Log.Write($"Data folder: {Path.GetFullPath(o.DataDir)}: {dataWhy}; Starfield.esm {(hasStarfield ? "found there" : "NOT there")}");
    // 0.33.0: a plugin in the Data folder is read from the mirror's copy; the plugin's own folder is never mirrored
    if (dataNote != "") o.DataIsOwnFolder = true;
    else if (DataFolder.PluginPath(plugin, o.DataDir) is var mapped && mapped != plugin)
    {
        if (!File.Exists(mapped))
        {
            cantWhy = $"{Path.GetFileName(plugin)} has no copy in the SFMODCHECK_MIRROR folder";
            Console.Error.WriteLine($"can't check {Path.GetFullPath(plugin)}: it couldn't be copied to {Path.GetDirectoryName(mapped)} (see the warning above). Try again once nothing else is changing the Data folder.");
            Log.Write($"stopped: {plugin} has no copy at {mapped}");
            return 2;
        }
        o.Plugin = plugin = mapped;
    }
    var masterDirs = Checker.MasterDirs(o);
    Log.Write($"masters are looked for in: {string.Join(", ", masterDirs.Select(Path.GetFullPath))} ({(o.MastersDirs.Count > 0 ? "--masters-dir" : "the plugin's own folder")}), then the Data folder");
    Log.Write($"cache folder: {LearnedCache.Root}{(Environment.GetEnvironmentVariable("SFMODCHECK_CACHE_DIR") is { Length: > 0 } ? " (from SFMODCHECK_CACHE_DIR)" : "")}");
    RawHeader? header;
    try { header = RawHeader.Read(plugin); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
    {
        Console.Error.WriteLine($"can't read {Path.GetFullPath(plugin)}: {e.Message} Close any program that has it open (such as the Creation Kit) and try again.");
        Log.Write($"stopped: can't read the plugin header: {e}");
        cantWhy = $"{Path.GetFileName(plugin)} can't be read: {e.GetType().Name}";
        return 2;
    }
    if (!hasStarfield && header?.Masters.Any(m => m.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase)) == true)
        Console.Error.WriteLine($"note: no Starfield.esm in {Path.GetFullPath(o.DataDir)}. If your game is installed somewhere else " +
                                "(Game Pass, another Steam library), run again with --data \"<the game's Data folder>\".");

    if (Checker.IsOfficial(Path.GetFileName(plugin)) || header?.NumRecords > LargeRecordCount)
        Console.Error.WriteLine($"note: {Path.GetFileName(plugin)} is very large; checking it can take 30 GB of memory or more. " +
                                "sf-mod-check is meant for mods, not Bethesda's own masters.");

    o.ReportUnusedEditorIdExceptions = exceptions == null;
    Result r;
    try { r = Checker.Run(o); }
    catch (Exception e)
    {
        // Read errors are skipped and listed inside the check; what reaches here stopped it, running out of memory
        // included (Fatal.cs): never a result that looks whole.
        resultPrinted = true;
        Console.WriteLine(Fatal.ResultLine(e, () => $"RESULT: CANNOT CHECK {SafeText.OneLine(Path.GetFileName(plugin))} ({Fatal.Why(e)})"));
        Fatal.AfterResult(() =>
        {
            Console.Error.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log sf-mod-check-log.txt and look at that file.");
            Log.Write($"stopped: {e}");
        });
        return 2;
    }

    if (r.EditorIdPrefixSummary != null) exceptions?.Read(r.EditorIdExceptionsUsed);   // null: the names weren't checked, so what the plugin needs isn't known
    if (!quiet) Console.WriteLine($"sf-mod-check {Version} check: {SafeText.OneLine(Path.GetFileName(plugin))} ({r.Summary})");   // 0.29.0
    if (dataNote != "") Console.WriteLine(dataNote);
    var groups = r.Findings.GroupBy(f => (f.Severity, f.Check)).OrderBy(g => g.Key.Severity == "ERROR" ? 0 : 1).ToList();
    for (int gi = 0; gi < groups.Count; gi++)
    {
        var g = groups[gi];
        foreach (var f in g.Take(o.MaxPerCheck)) Console.WriteLine(CheckCli.Line(f));
        if (g.Count() > o.MaxPerCheck) Console.WriteLine($"{g.Key.Severity} [{g.Key.Check}] ... and {g.Count() - o.MaxPerCheck} more");
        // The hint comes once, after the check's last group (a check can have an ERROR group and a WARNING group).
        // A NOTE names what was read past or not checked, not a fault, so a check with nothing but NOTEs has nothing to fix.
        if (given.Hints && !groups.Skip(gi + 1).Any(x => x.Key.Check == g.Key.Check) && Hints.For(g.Key.Check) is { } hint
            && groups.Any(x => x.Key.Check == g.Key.Check && x.Key.Severity != "NOTE"))
            Console.WriteLine($"HINT [{g.Key.Check}] {hint}");
    }
    if (Ships.Summary(r.ShipListings) is { } shipLine) Console.WriteLine(shipLine);
    if (r.EditorIdPrefixSummary is { } prefixLine) Console.WriteLine(SafeText.OneLine(prefixLine));   // 0.31.0
    var note = r.CannotCheckLinks ? "; links not checked" : "";
    if (r.ScenesNotChecked > 0) note += $"; {r.ScenesNotChecked} official scene{(r.ScenesNotChecked == 1 ? "" : "s")} not checked ({r.ScenesNotCheckedWhy})";
    var verdict = r.Errors > 0 ? "FAILED" : "OK";
    Console.WriteLine($"RESULT: {verdict}, {CheckCli.Counts(r)}{note} ({SafeText.OneLine(Path.GetFileName(plugin))}: {r.Records} records, {r.LinksText}; {r.Elapsed.TotalSeconds:F1} s)");
    if (Log.On)
    {
        foreach (var g in r.Findings.GroupBy(f => (f.Severity, f.Check)).OrderBy(g => g.Key.Check))
            Log.Write($"findings: {g.Count()} {g.Key.Severity} [{g.Key.Check}]");
        if (r.CannotCheckLinks) Log.Write("links not checked: a master is missing or couldn't be opened (see the [header] or [read] ERROR)");
        Log.Write($"result: {verdict}, {r.Errors} errors, {r.Warnings} warnings, exit code {(r.Errors > 0 ? 1 : 0)}, {r.Elapsed.TotalSeconds:F1} s");
    }
    return r.Errors > 0 ? 1 : 0;
}

namespace SfModCheck
{
    /// <summary>The program's version, read from the assembly (0.5.4): the build writes the csproj's &lt;Version&gt; into
    /// AssemblyInformationalVersion, and the .NET SDK's SourceLink adds "+&lt;commit&gt;", which is cut off.</summary>
    public static class ProgramVersion
    {
        public static string Current { get; } = Of(typeof(ProgramVersion).Assembly);

        /// <summary>The loaded Mutagen.Bethesda.Starfield package's version, for labels and cache keys.</summary>
        public static string Mutagen { get; } = Of(typeof(global::Mutagen.Bethesda.Starfield.StarfieldMod).Assembly);

        public static string Of(System.Reflection.Assembly a) =>
            Clean(System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(a)?.InformationalVersion
                  ?? (a.GetName().Version is { } v ? (v.Build >= 0 ? v.ToString(3) : v.ToString()) : "unknown"));   // ToString(3) throws on a two-part version (review)

        /// <summary>"0.5.3+5a98c1a..." becomes "0.5.3"; a version without a "+" is left as it is.</summary>
        public static string Clean(string informational) =>
            informational.IndexOf('+') is var i and >= 0 ? informational[..i] : informational;
    }
}
