// Command "triage" (0.8.0): a first-pass, offline report on someone else's mod, before you use or rebuild it.
//   sf-mod-check triage <mod.zip | .7z | .rar | folder | plugin> [--game <folder>] [--out <folder>] [--manalyze <exe>]
//                     [--quiet] [--verbose] [--log <file>]
// It is triage, not a verdict: each finding is a NOTE (information) or a LOOK (worth a person's look), with the file and
// the reason. It writes <out>\<mod>-triage.html, .txt and .json and nothing else (an archive is unpacked into a temp
// folder that is always removed). It never uploads anything and never runs the mod's code.
// Exit 0 = report written, 2 = bad input or setup. The report has no "fail" exit; only --fail-on-replaced (0.36.1,
// ReplacedGate.cs) ends with 1, when the mod replaces a game file that the given text file doesn't name.
// The sections live in TriageFiles.cs (files, replaces vanilla), TriageSwf.cs (menu files, 0.32.0), TriagePlugins.cs,
// TriageScripts.cs and TriageBinaries.cs; the report writer in TriageReport.cs.
using System.Diagnostics.CodeAnalysis;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace SfModCheck;

public enum TriageLevel { Note, Look }

/// <summary>Path's name helpers for triage's paths, which use backslashes (Ba2Names.Normalize) on every system. On
/// Linux and macOS a backslash isn't a separator, so Path.GetFileName("data\mod.esm") gave the whole string (found by
/// CI on ubuntu, 2026-11-20). These treat both slashes as separators; on Windows they give what Path gives.</summary>
public static class RelPath
{
    // only a relative path (triage's own "data\mod.esm" form) is read with backslashes as separators; a full path of
    // the file system is passed to Path as it is (a backslash is a legal name character on Linux; review)
    static string? Unix(string? s) => s == null || Path.IsPathRooted(s) ? s : s.Replace('\\', '/');
    static string? Back(string? s, string? original) => s != null && original != null && !Path.IsPathRooted(original) && original.Contains('\\') && !OperatingSystem.IsWindows() ? s.Replace('/', '\\') : s;
    // null only for a null path, as Path.GetFileName: the attribute tells callers with a non-null path so (0.13.0)
    [return: NotNullIfNotNull(nameof(s))]
    public static string? FileName(string? s) => Path.GetFileName(Unix(s));
    public static string FileNameWithoutExtension(string? s) => Path.GetFileNameWithoutExtension(Unix(s)) ?? "";
    public static string Extension(string? s) => Path.GetExtension(Unix(s)) ?? "";
    public static string? DirectoryName(string? s) => Back(Path.GetDirectoryName(Unix(s)), s);
}

/// <summary>One line of the report. Section is one of the TriageSections names; File is the mod-relative path
/// (Ba2Names.Normalize form; "" when the finding is about the whole mod).</summary>
public sealed record TriageFinding(TriageLevel Level, string Section, string File, string Text);

public static class TriageSections
{
    public const string Files = "Files";
    public const string ReplacesVanilla = "Replaces vanilla";
    public const string Plugins = "Plugins";
    public const string Scripts = "Scripts";
    public const string Binaries = "Binaries";
    /// <summary>0.32.0: shown only when the mod ships a menu file (OnlyWhenUsed).</summary>
    public const string MenuFiles = "Menu files (SWF)";
    public static readonly string[] Order = [Files, ReplacesVanilla, MenuFiles, Plugins, Scripts, Binaries];
    /// <summary>Sections the report shows only when they have a finding or a table.</summary>
    public static readonly string[] OnlyWhenUsed = [MenuFiles];
}

public enum TriageInputKind { Zip, SevenZip, Rar, Folder, Plugin }

public sealed class TriageOptions
{
    public string Input { get; set; } = "";
    /// <summary>The game's Data folder (from --game, or Steam's usual one).</summary>
    public string DataDir { get; set; } = DataFolder.Default;
    public bool GameGiven { get; set; }
    public string? Out { get; set; }
    public string? Manalyze { get; set; }
}

public sealed class TriageContext
{
    public required TriageOptions Options { get; init; }
    public required TriageInputKind Kind { get; init; }
    /// <summary>The full path of what the user gave (the archive, folder or plugin).</summary>
    public required string InputPath { get; init; }
    /// <summary>The folder the mod's files are in: the unpacked archive, the given folder, or a plugin's own folder.</summary>
    public required string Root { get; init; }
    /// <summary>Every file of the mod, as Ba2Names.Normalize paths relative to Root ("scripts\foo\bar.pex").</summary>
    public required List<string> Files { get; init; }
    /// <summary>"data\" when every file sits under a top folder named Data (a zip made from the game folder), else "".
    /// DataPath strips it, so paths compare with the game's own.</summary>
    public required string DataPrefix { get; init; }
    /// <summary>The game's Data folder (may not exist: sections then say what they couldn't compare).</summary>
    public required string DataDir { get; init; }
    /// <summary>The game install folder (the one above Data), or null when the Data folder has no parent.</summary>
    public string? GameDir => Path.GetDirectoryName(Path.GetFullPath(DataDir).TrimEnd('\\', '/'));
    /// <summary>0.33.0: the folder the game's plugins are read from: the mirror's copy (SFMODCHECK_MIRROR, made the
    /// first time it is asked for), else DataDir. Archives and loose files stay in DataDir.</summary>
    public string PluginDir => DataFolder.Plugins(DataDir);
    /// <summary>True when the Data folder holds Starfield.esm. The run sets it from the one check the report header
    /// also shows, so the two can't disagree when the file changes during the run (0.8.0 follow-up); without that it is
    /// worked out once, thread-safe (it is read per file).</summary>
    public bool HasGame { get => hasGameGiven ?? hasGame.Value; init => hasGameGiven = value; }
    readonly bool? hasGameGiven;
    readonly Lazy<bool> hasGame;
    // a method group, not a lambda: inside the constructor the compiler counts the required DataDir as not yet set
    // (CS8604), though the Lazy only runs after the object initializer has set it
    public TriageContext() => hasGame = new Lazy<bool>(FindGame);
    bool FindGame() => TriageCommand.HasStarfield(DataDir);
    /// <summary>Files the input holds that triage didn't read, each with why (a link, which is never followed; a second
    /// file whose name differs only in case). The Files section lists them.</summary>
    public List<(string File, string Why)> Skipped { get; init; } = [];
    /// <summary>How many links triage skipped: the distinct names among Skipped entries with LinkWhy (any file or
    /// folder, any extension). Files reached through a link (LinkReachedWhy) aren't links themselves and don't count.
    /// The Files note, the Plugins missing-script LOOK and the Scripts note all use this one number (settled design of
    /// 0.9.1, NOTES-triage.md).</summary>
    public int SkippedLinks => Skipped.Where(s => s.Why == TriageCommand.LinkWhy).Select(s => s.File).Distinct(StringComparer.Ordinal).Count();
    /// <summary>"1 linked item" or "N linked items", for the findings that mention skipped links.</summary>
    public static string LinkedItems(int n) => $"{n:N0} linked item{(n == 1 ? "" : "s")}";
    /// <summary>For a name two or more files share apart from case (Linux, macOS): the lower-case name in Files mapped to
    /// the kept file's own spelling (TriageCommand.OnePerName). Full reads that file and Shown names it.</summary>
    public Dictionary<string, string> CaseKept { get; init; } = new(StringComparer.Ordinal);
    /// <summary>How the report names a file of Files: its own spelling when another file has the same name apart from
    /// case (so the report says which one was read), else the lower-case name.</summary>
    public string Shown(string rel) => CaseKept.TryGetValue(rel, out var own) ? own : rel;
    /// <summary>The folder name Full puts in front of a path it won't follow (a file reached only through a link), so the
    /// path doesn't exist and the Files section can say why.</summary>
    public const string LinkNotFollowed = ".sf-mod-check-link-not-followed";
    /// <summary>True for a path Full gave for a file reached only through a link.</summary>
    public bool BehindLink(string full) =>
        full.StartsWith(Path.Combine(Root, LinkNotFollowed) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>Moves each file of Files that only a link leads to (Full gives a BehindLink path; Linux and macOS) into
    /// Skipped, before any section runs. Each section then sees only files it can read, and the report has one LOOK
    /// for such a file, not "skipped" from the Files section plus "couldn't be read" from Plugins, Scripts or the
    /// archive reader (code review of 0.9.1). Returns how many were moved.</summary>
    public int SetAsideLinked()
    {
        var kept = new List<string>(Files.Count);
        foreach (var f in Files)
            // a file that is itself a link (a plugin named on the command line that is a symlink) is a link like any
            // other: LinkWhy, so the skipped-link count has it; one inside a linked folder is only reached through it
            // (0.9.1 last review)
            if (BehindLink(Full(f))) Skipped.Add((f, IsLinkItself(f) ? TriageCommand.LinkWhy : TriageCommand.LinkReachedWhy));
            else kept.Add(f);
        var moved = Files.Count - kept.Count;
        if (moved == 0) return 0;
        Files.Clear();
        Files.AddRange(kept);
        Skipped.Sort((a, b) => string.CompareOrdinal(a.File, b.File));
        Log.Write($"triage: {moved} files are links or reached only through a link and are skipped");
        return moved;
    }

    /// <summary>The full path of a file in the game's Data folder, its name matched ignoring case; null when none.</summary>
    public string? DataFind(string fileName) => Find(DataDir, fileName);

    /// <summary>0.33.0: as DataFind, for a plugin: looked for where the game's plugins are read from (PluginDir).</summary>
    public string? PluginFind(string fileName) => Find(PluginDir, fileName);

    static string? Find(string dir, string fileName)
    {
        var direct = Path.Combine(dir, fileName);
        if (File.Exists(direct)) return direct;
        if (OperatingSystem.IsWindows()) return null;
        try { return Directory.EnumerateFiles(dir).FirstOrDefault(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>True when the game's Data folder holds a file of this name, ignoring case on every system (names in
    /// Files are lower case; on Linux "starfield - misc.ba2" isn't "Starfield - Misc.ba2").</summary>
    public bool DataHas(string fileName)
    {
        if (File.Exists(Path.Combine(DataDir, fileName))) return true;
        if (OperatingSystem.IsWindows()) return false;
        try { return Directory.EnumerateFiles(DataDir).Any(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
    /// <summary>A temp folder sections may write scratch files into (removed at the end).</summary>
    public required string Work { get; init; }
    public required TriageReport Report { get; init; }

    /// <summary>The full path of a file of the mod. Files holds lower-case names, so where file names are case-sensitive
    /// (Linux, macOS) each part of the path is found by name ignoring case, an exact match first (found by CI on
    /// ubuntu, 2026-11-20: every section missed "Scripts/Foo.pex" as "scripts/foo.pex").</summary>
    public string Full(string rel)
    {
        // the kept spelling of a case twin on both branches (Shown), so Windows and Linux read the same file
        var direct = Path.Combine(Root, Shown(rel).Replace('\\', Path.DirectorySeparatorChar));
        if (OperatingSystem.IsWindows()) return direct;   // elsewhere always the full lookup: a link at any level is refused (security review: a linked parent folder)
        lock (resolved)
        {
            if (resolved.TryGetValue(rel, out var hit)) return hit;
            // every folder whose name matches ignoring case is tried in turn ("Scripts" and "scripts" can both exist),
            // the exact spelling first; each folder is listed once (review of the Linux fix). Of two files whose names
            // differ only in case, the one Gather kept is asked for by its own spelling, so this reads that one.
            var found = Find(Root, Shown(rel).Split('\\'), 0);
            // not there (or only behind a link, which is never followed): a path that doesn't exist, so the caller
            // reports the file as missing (review: the exact-name fallback could be the link itself)
            // The test ignores case like Find does (Linux suite, 2026-11-21: a linked "Scripts" folder or a "Foo.esm"
            // link read as plain missing, because only the lower-case path was tried).
            // Kept like a hit (code review round 7): folder listings are cached already, so the answer can't change,
            // and each section asking again would repeat the walk through the linked folders.
            if (found == null) found = ExistsAnyCase(Root, Shown(rel).Split('\\'), 0) ? Path.Combine(Root, LinkNotFollowed, rel.Replace('\\', Path.DirectorySeparatorChar)) : direct;
            return resolved[rel] = found;
        }
    }

    // True when some path matching ignoring case exists with links followed. Used only to tell "only a link leads to
    // it" from "missing"; the path it finds is never returned or read.
    bool ExistsAnyCase(string dir, string[] parts, int i)
    {
        if (i == parts.Length) return true;
        foreach (var entry in Matches(dir, parts[i]))
        {
            try
            {
                if (i == parts.Length - 1 ? File.Exists(entry) || Directory.Exists(entry) : Directory.Exists(entry) && ExistsAnyCase(entry, parts, i + 1))
                    return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // gone or denied: no match
        }
        return false;
    }

    // Two passes over every folder whose name matches: a file anywhere first, a folder at the last part only when no
    // file matches in any of them (reviews of the Linux fix). Links are never followed.
    string? Find(string dir, string[] parts, int i) => Find(dir, parts, i, folderOk: false) ?? Find(dir, parts, i, folderOk: true);

    string? Find(string dir, string[] parts, int i, bool folderOk)
    {
        if (i == parts.Length) return dir;
        if (i == parts.Length - 1)
            return Matches(dir, parts[i]).FirstOrDefault(e => !IsLink(e) && (File.Exists(e) || folderOk && Directory.Exists(e)));
        foreach (var entry in Matches(dir, parts[i]))
        {
            bool folder;
            try { folder = Directory.Exists(entry) && !IsLink(entry); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { folder = false; }   // gone or denied: no match
            if (folder && Find(entry, parts, i + 1, folderOk) is { } f) return f;
        }
        return null;
    }

    /// <summary>True when the file itself is a link (its folders aren't): its folder is reached without a link, and an
    /// entry there whose name matches ignoring case is a link. False for a file reached only through a linked folder.</summary>
    public bool IsLinkItself(string rel)
    {
        var parts = Shown(rel).Split('\\');
        lock (resolved)
        {
            var folder = Find(Root, parts[..^1], 0, folderOk: true);
            return folder != null && Matches(folder, parts[^1]).Any(IsLink);
        }
    }

    /// <summary>True for a link (symlink, junction); also when its attributes can't be read (then it isn't followed).</summary>
    static bool IsLink(string path)
    {
        try { return TriageCommand.IsRealLink(path, File.GetAttributes(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>The entries of a folder whose name matches ignoring case, the exact spelling first (one listing per folder).</summary>
    IEnumerable<string> Matches(string dir, string name)
    {
        if (!listings.TryGetValue(dir, out var map))
        {
            map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var e in Directory.EnumerateFileSystemEntries(dir))
                {
                    var n = Path.GetFileName(e);
                    if (!map.TryGetValue(n, out var l)) map[n] = l = new List<string>();
                    l.Add(e);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            listings[dir] = map;
        }
        return map.TryGetValue(name, out var list) ? list.OrderBy(e => Path.GetFileName(e) == name ? 0 : 1) : [];
    }
    readonly Dictionary<string, string> resolved = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, List<string>>> listings = new(StringComparer.Ordinal);
    public string DataPath(string rel) => DataPrefix.Length > 0 && rel.StartsWith(DataPrefix, StringComparison.Ordinal) ? rel[DataPrefix.Length..] : rel;

    IEnumerable<string> WithExt(params string[] exts) =>
        Files.Where(f => exts.Contains(Path.GetExtension(f), StringComparer.Ordinal)).Select(Full);
    /// <summary>Full paths of the plugins (.esm .esp .esl).</summary>
    public List<string> Plugins => WithExt(".esm", ".esp", ".esl").ToList();
    /// <summary>Full paths of the archives (.ba2).</summary>
    public List<string> Archives => WithExt(".ba2").ToList();
    /// <summary>Full paths of the loose compiled scripts (.pex); scripts inside archives are the Scripts section's job.</summary>
    public List<string> Scripts => WithExt(".pex").ToList();
    /// <summary>Full paths of the binaries (.dll .exe .asi: an ASI plugin is a DLL an ASI loader puts into the game).</summary>
    public List<string> Binaries => WithExt(".dll", ".exe", ".asi").ToList();
}

public static class TriageCommand
{
    public const string Usage =
        "usage: sf-mod-check triage <mod.zip | mod.7z | mod.rar | mod folder | plugin> [--game <folder>] [--out <folder>]\n" +
        "                         [--manalyze <manalyze.exe>] [--fail-on-replaced <text file>] [--quiet] [--verbose] [--log <file>]\n" +
        "  --fail-on-replaced <text file>  fail (exit 1) when the mod replaces one of the game's own files and this text\n" +
        "            file, such as the mod's description, doesn't name it, or when something couldn't be compared. A script\n" +
        "            is named by its name, any other file by its file name. It also writes <mod>-triage-replaced.json.\n" +
        "  An ERROR of the check command's rules is a LOOK, quest-fragment-cast (0.36.0) and script-property\n" +
        "  (0.37.0) included; the two quest-stage WARNING rules run only in check.";

    /// <summary>The file name endings KindOf knows: what triage, diff and release --moved-since take besides a folder.</summary>
    public static readonly string[] InputExtensions = [".esm", ".esp", ".esl", ".zip", ".7z", ".rar"];

    public static readonly CommandSpec Spec = new("triage", "Look over a downloaded mod before you use it.")
    {
        Help = "Writes a report that lists what the mod holds and what is worth a person's look, with the reason for each. It is not a verdict. " +
               "It works offline, runs nothing from the mod and changes nothing in it.",
        Arguments =
        [
            new("mod", "The mod's download, its folder, or one plugin.", Accepts.Archive, Accepts.Folder, Accepts.Plugin) { Required = true, Extensions = InputExtensions },
        ],
        Options =
        [
            new("--game", "The game's folder or its Data folder, to compare the mod with the game's own files. Without it, Steam's usual folder is used.", Accepts.DataFolder, Accepts.Folder)
                { What = "the game's folder (or its Data folder)" },
            new("--out", "The folder for the report. Without it, the folder the mod is in, or the current folder when the mod is inside a game install.", Accepts.Folder)
                { What = "a folder for the report", Example = "triage-report", Output = true },
            new("--manalyze", "The path of manalyze.exe, to run Manalyze on each DLL and EXE as well, with its offline plugins only.", Accepts.File)
                { What = "the path of manalyze.exe" },
            new("--fail-on-replaced", "Fail when the mod replaces one of the game's own files and this text file, such as the mod's description, doesn't name it. It needs the mod's download or folder, not a plugin.", Accepts.File)
                { What = "a text file that names the replaced game files", Example = "description.txt" },
            CommonOptions.Quiet with { Help = "Leave out the tool's name and version line, the summary line and the LOOK lines, which are all in the report." },
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        Writes = WriteKind.Folder,
        WritesTo = "--out",
        Returns =
        [
            new(OutputKind.Text, "stdout"),
            new(OutputKind.Html, "--out") { File = "*-triage.html" },
            new(OutputKind.Text, "--out") { File = "*-triage.txt" },
            new(OutputKind.Json, "--out") { File = "*-triage.json" },
            new(OutputKind.Json, "--out") { File = "*-triage-replaced.json", With = ["--fail-on-replaced"] },
        ],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The report was written. It can list things to look at."),
            new(1, ExitResult.Attention, "With --fail-on-replaced: a replaced game file isn't named, or something couldn't be checked. The report was written."),
            new(2, ExitResult.Failed, "It could not run, so there is no report."),
        ],
    };

    /// <summary>The sections, in report order. Tests can swap them.</summary>
    public static List<(string Name, Func<TriageContext, IEnumerable<TriageFinding>> Run)> Sections { get; } =
    [
        ("Files", TriageFiles.Run),
        (TriageSections.MenuFiles, TriageSwf.Run),
        ("Plugins", TriagePlugins.Run),
        ("Scripts", TriageScripts.Run),
        ("Binaries", TriageBinaries.Run),
    ];

    public static int Run(string[] a, string version, string byline)
    {
        try { return RunLogged(a, version, byline); }
        catch (Exception e)
        {
            Console.WriteLine(Fatal.ResultLine(e, () => $"RESULT: NO REPORT ({e.GetType().Name}: {SafeText.OneLine(e.Message)})"));
            Fatal.AfterResult(() =>
            {
                Console.Error.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log sf-mod-check-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { Log.Close(); }
    }

    static int CantRun(string why, string detail)
    {
        Console.Error.WriteLine(detail);
        Log.Write($"stopped: {detail}");
        Console.WriteLine($"RESULT: NO REPORT ({why})");
        return 2;
    }

    /// <summary>A bad argument: the message is already on stderr; stdout gets the RESULT line, as for the other
    /// commands (0.13.0 bug hunt).</summary>
    static int BadArgs()
    {
        Console.WriteLine("RESULT: NO REPORT (bad arguments; see the message above)");
        return 2;
    }

    static int RunLogged(string[] a, string version, string byline)
    {
        var o = new TriageOptions();
        bool quiet = false, verbose = false;
        string? logFile = null, game = null, namesFile = null;
        var reader = new OptionReader(Spec);
        reader.Value("--game", v => { game = v; });
        reader.Value("--out", v => { o.Out = v; });
        reader.Value("--manalyze", v => { o.Manalyze = v; });
        reader.Value("--fail-on-replaced", v => { namesFile = v; });
        reader.Value("--log", v => { logFile = v; });
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Argument(v =>
        {
            if (v.Trim().Length == 0) return new("the mod's name is empty: give the path of the mod's download, for example: sf-mod-check triage SomeMod-1.2.zip");
            if (o.Input != "") return new($"one mod per run: got {o.Input} and {v}. Run triage once for each (a path with spaces needs quotes around it).");
            o.Input = v;
            return null;
        });
        if (reader.Read(a, out var help) is { } problem) { problem.Print(Usage); return BadArgs(); }
        if (help) { Console.WriteLine(Usage); return 0; }   // asked-for help: stdout, exit 0 (0.13.0)
        if (o.Input == "")
        {
            Console.Error.WriteLine(Usage);
            Console.Error.WriteLine("To look over a mod you downloaded, before you install it, run: sf-mod-check triage SomeMod-1.2.zip");
            return BadArgs();
        }
        if (!quiet) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        if (logFile != null && Log.ToFile(logFile, namesFile == null ? [] : [(namesFile, "the --fail-on-replaced file")]) is { } logError) return CantRun(Log.FailWhy, logError);
        Log.Write($"sf-mod-check {version} triage on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");

        // ---- the game ----
        if (game != null)
        {
            if (FindData(game) is not { } d)
                return CantRun("no Starfield.esm in the --game folder",
                    $"can't use --game {Path.GetFullPath(game)}: it has no Starfield.esm, in itself, in Data or in Content\\Data. Give the game's folder or its Data folder " +
                    "(Steam: ...\\steamapps\\common\\Starfield; Game Pass: ...\\XboxGames\\Starfield\\Content).");
            o.DataDir = d; o.GameGiven = true;
        }
        var hasGame = HasStarfield(o.DataDir);
        Log.Write($"game Data folder: {Path.GetFullPath(o.DataDir)} ({(o.GameGiven ? "from --game" : "Steam's usual folder")}; Starfield.esm {(hasGame ? "found" : "NOT found")})");
        if (!hasGame)
            Console.Error.WriteLine($"note: no game found in Steam's usual folder ({o.DataDir}), so nothing is compared with the game's own files. " +
                                    "Give --game \"<the game's folder>\" to compare (Game Pass: ...\\XboxGames\\Starfield\\Content).");
        if (o.Manalyze != null && !File.Exists(o.Manalyze))
            return CantRun("--manalyze file not found", $"can't use --manalyze {Path.GetFullPath(o.Manalyze)}: no such file. Give the path of manalyze.exe, or leave the option out.");

        // ---- the input ----
        var input = Path.GetFullPath(o.Input);
        TriageInputKind kind;
        if (Directory.Exists(input))
        {
            // the game's Data folder, its install folder or Game Pass's Content folder (third code review), or a folder in them
            var inGame = FindData(input) != null ? true : InstallCheck(input, o.DataDir);
            if (inGame == true)
                return CantRun("that is the game's own folder",
                    $"won't triage {input}: it is the game's install or a folder inside it. Give the mod's own folder, its download, or one plugin.");
            if (inGame == null)
                return CantRun("the folder's path can't be checked",
                    $"won't triage {input}: its path couldn't be checked against the game's install. Copy the mod to a plain folder such as C:\\Mods\\SomeMod and try again.");
            kind = TriageInputKind.Folder;
        }
        else if (!File.Exists(input))
            return CantRun($"{Shown(input)}: no such file", $"can't triage {input}: no such file or folder. Check the path (a path with spaces needs quotes around it).");
        else if (KindOf(input) is { } k) kind = k;
        else
            return CantRun($"{Shown(input)}: not a mod download or plugin",
                $"can't triage {input}: give a .zip, .7z or .rar download, a mod folder, or a plugin (.esm .esp .esl).");
        Log.Write($"input: {kind} {Log.Describe(input)}");
        if (namesFile != null)
        {
            if (kind == TriageInputKind.Plugin)
                return CantRun("--fail-on-replaced needs the mod's download or folder",
                    $"can't use --fail-on-replaced with one plugin, {input}: the mod's loose files wouldn't be compared. Give the mod's download or folder.");
            if (ReplacedGate.ReadNames(namesFile, out var namesWhy) == null) return CantRun("the --fail-on-replaced file can't be used", namesWhy);
        }

        // an example that works in any shell: a full path, not %USERPROFILE% (only cmd.exe expands it; third code review)
        var example = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } docs ? docs : Path.GetTempPath(), "Triage");
        if ((o.Out ?? DefaultOut(input, o.DataDir)) is not { } outChoice)
            return CantRun("give --out: the input and the current folder are both inside the game",
                $"won't write the report into the game's install: {input} and the current folder ({Environment.CurrentDirectory}) are both inside it. " +
                $"Give --out a folder of your own, for example --out \"{example}\".");
        var outDir = Path.GetFullPath(outChoice);
        // never in the game, --out included (a relative --out run from the game folder lands there)
        switch (InstallCheck(outDir, o.DataDir))
        {
            case true:
                return CantRun("--out is inside the game",
                    $"won't write the report to {outDir}: it is inside the game's install. Give --out a folder of your own, for example --out \"{example}\".");
            case null:
                return CantRun("the report folder's path can't be checked",
                    $"won't write the report to {outDir}: its path couldn't be checked against the game's install. Give --out a plain folder, for example --out \"{example}\".");
        }
        try { Directory.CreateDirectory(outDir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return CantRun("the report folder can't be made", $"can't write the report to {outDir}: {e.Message} Give --out a folder you can write to.");
        }
        Log.Write($"report folder: {outDir}{(o.Out == null ? " (default)" : " (from --out)")}");
        if (namesFile != null && ReportEndings.Append(ReplacedEnding).Any(e => OutGuard.SameFile(Path.Combine(outDir, ReportStem(Shown(input))) + e, namesFile)))
            return CantRun("the --fail-on-replaced file is one this run writes",
                $"can't use --fail-on-replaced {namesFile}: this run writes its report to that file. Give a file of your own, such as the mod's description.");

        // ---- unpack ----
        var work = Directory.CreateTempSubdirectory("sf-mod-check-triage-").FullName;
        Log.Write($"work folder: {work}");
        try
        {
            string root;
            List<string> files;
            var skipped = new List<(string File, string Why)>();
            var caseKept = new Dictionary<string, string>(StringComparer.Ordinal);
            try { (root, files) = Gather(kind, input, Path.Combine(work, "mod"), skipped, caseKept); }
            catch (Exception e) when (IsFileSystem(e))
            {
                // A file-system error: it can be the PC (a lock, a permission, a full disk) or the archive (a path too long
                // to make, a file and a folder of the same name), so the message names both (tenth code review).
                var shown = Shown(input);
                return kind switch
                {
                    TriageInputKind.Folder => CantRun($"a file in {shown} can't be read",
                        $"can't read a file in {input}: {e.Message} Check that you can open the files there and that no other program has them locked."),
                    TriageInputKind.Plugin => CantRun($"the folder of {shown} can't be read",
                        $"can't list the folder of {input} (to find its archives): {e.Message} Check that you can open that folder."),
                    _ => CantRun($"{shown} couldn't be unpacked",
                        $"couldn't unpack {input}: {e.Message} Either the PC stopped it (the file is open in another program, can't be read, or the " +
                        $"temp folder {Path.GetTempPath()} is full) or the archive holds a path Windows can't make (too long, or a file and a folder " +
                        "with the same name). Try again with the file closed elsewhere and free space in the temp folder; if it still fails, the archive is the cause."),
                };
            }
            catch (Exception e) when (e is InvalidDataException or InvalidFormatException or ArchiveException or NotSupportedException or IOException or UnauthorizedAccessException)
            {
                return CantRun($"{Shown(input)} can't be read", $"can't read {input}: {e.Message}");
            }
            Log.Write($"mod files: {files.Count} under {root}");

            var report = new TriageReport
            {
                Tool = $"sf-mod-check {version}",
                InputName = Shown(input),
                InputPath = input,
                InputKind = kind,
                DataDir = Path.GetFullPath(o.DataDir),
                HasGame = hasGame,
            };
            if (kind != TriageInputKind.Folder) report.SetInputFile(input);
            var ctx = new TriageContext
            {
                Options = o, Kind = kind, InputPath = input, Root = root, Files = files,
                DataPrefix = files.Count > 0 && files.All(f => f.StartsWith("data\\", StringComparison.Ordinal)) ? "data\\" : "",
                DataDir = o.DataDir, Work = work, Report = report,
                HasGame = hasGame,   // the header's own answer (0.8.0 follow-up: two checks could disagree)
                Skipped = skipped,
                CaseKept = caseKept,
            };
            ctx.SetAsideLinked();   // one LOOK for a file only a link leads to (code review of 0.9.1)

            foreach (var (name, run) in Sections)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try { report.Findings.AddRange(run(ctx)); }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    // One section that stops leaves the others whole; the report says at the top what is missing.
                    report.Incomplete.Add($"{name}: stopped early ({e.GetType().Name}: {e.Message})");
                    Log.Write($"section {name} stopped: {e}");
                }
                Log.Write($"section {name}: {sw.Elapsed.TotalSeconds:F1} s");
            }

            var stem = Path.Combine(outDir, ReportStem(report.InputName));
            var written = report.WriteAll(stem);
            Log.Write($"written: {string.Join(", ", written)}");
            ReplacedGate.Answer? gate = null;
            if (namesFile != null)
            {
                gate = ReplacedGate.Check(new(ctx, namesFile));
                File.WriteAllText(stem + ReplacedEnding, ReplacedGate.Json(gate), new System.Text.UTF8Encoding(false));
                Log.Write($"written: {stem + ReplacedEnding}");
            }

            int looks = report.Findings.Count(f => f.Level == TriageLevel.Look), notes = report.Findings.Count - looks;
            if (!quiet)
            {
                Console.WriteLine(Header(version, SafeText.OneLine(report.InputName), files.Count));
                foreach (var f in report.Findings.Where(f => f.Level == TriageLevel.Look))
                    Console.WriteLine($"LOOK [{f.Section}] {(f.File != "" ? SafeText.OneLine(f.File) + ": " : "")}{SafeText.OneLine(f.Text)}");   // 0.29.0: names from the mod, one line each
                foreach (var i in report.Incomplete) Console.WriteLine($"INCOMPLETE {SafeText.OneLine(i)}");
            }
            var summary = $"REPORT WRITTEN ({looks} to look at, {notes} notes{(report.Incomplete.Count > 0 ? $", {report.Incomplete.Count} sections incomplete" : "")}) {written[0]}";
            if (gate != null)
            {
                // --fail-on-replaced (0.36.1): the RESULT line is the gate's
                if (!quiet)
                {
                    Console.WriteLine(summary);
                    Console.WriteLine();
                    Console.Write(ReplacedGate.Text(gate));
                }
                var (word, code) = gate.Outcome switch { ReplacedGate.Outcome.Pass => ("OK", 0), ReplacedGate.Outcome.NotNamed => ("NOT NAMED", 1), _ => ("NOT CHECKED", 1) };
                Console.WriteLine($"RESULT: {word} ({ReplacedGate.Verdict(gate)}) {stem + ReplacedEnding}");
                Log.Write($"result: {word}, exit code {code}");
                return code;
            }
            Console.WriteLine($"RESULT: {summary}");
            Log.Write("result: report written, exit code 0");
            return 0;
        }
        finally
        {
            try { Directory.Delete(work, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"couldn't remove the work folder {work}: {e.Message}"); }
        }
    }

    /// <summary>The Data folder for --game: the folder itself, its Data, or its Content\Data (Game Pass), whichever holds
    /// Starfield.esm; null when none does.</summary>
    public static string? FindData(string game)
    {
        foreach (var d in new[] { game, Path.Combine(game, "Data"), Path.Combine(game, "Content", "Data") })
            if (HasStarfield(d)) return Path.GetFullPath(d);
        return null;
    }

    /// <summary>True when the folder holds Starfield.esm, its name matched ignoring case (Linux and macOS too; review of
    /// the Linux fix). Never throws.</summary>
    public static bool HasStarfield(string dir) => StarfieldFile(dir) != null;

    /// <summary>The path of the folder's Starfield.esm with the file's own spelling ("starfield.esm" on a Linux disk
    /// that holds it so), or null when there is none. Never throws. Every later lookup takes a name from a listing or
    /// matches ignoring case (code review of 0.9.1: OfficialMasters, LearnedCache, BuildKit's GameData.Locate,
    /// TriageContext.DataFind and DataHas), so this is the name to use for any new exact-path lookup.</summary>
    public static string? StarfieldFile(string dir)
    {
        try
        {
            var exact = Path.Combine(dir, "Starfield.esm");
            if (File.Exists(exact)) return exact;   // on Windows any spelling opens through this path
            if (OperatingSystem.IsWindows() || !Directory.Exists(dir)) return null;
            return Directory.EnumerateFiles(dir, "starfield.esm", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 }).FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>The input's name for messages: its last part, without a trailing slash; the whole path for a drive root
    /// ("D:\", whose name is empty).</summary>
    public static string Shown(string input) =>
        Path.GetFileName(input.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : input;

    public static TriageInputKind? KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".zip" => TriageInputKind.Zip,
        ".7z" => TriageInputKind.SevenZip,
        ".rar" => TriageInputKind.Rar,
        ".esm" or ".esp" or ".esl" => TriageInputKind.Plugin,
        _ => null,
    };

    /// <summary>What triage adds to ReportStem for each report file (TriageReport.WriteAll), and for --fail-on-replaced's.</summary>
    static readonly string[] ReportEndings = [".html", ".txt", ".json"];
    const string ReplacedEnding = "-replaced.json";

    /// <summary>"Some Mod-1.2.zip" -> "Some Mod-1.2"; a plugin keeps its extension in the name ("Foo.esm" -> "Foo.esm"),
    /// so a plugin's report never lands on top of its download's.</summary>
    public static string ReportStem(string inputName)
    {
        var stem = KindOf(inputName) is TriageInputKind.Plugin or null ? inputName : Path.GetFileNameWithoutExtension(inputName);
        foreach (var c in Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');
        return stem + "-triage";
    }

    /// <summary>Next to the input, unless that is inside a game install (a plugin in Data): then the current folder, unless
    /// that is inside one too: then null (the caller asks for --out), so the report never lands in the game.</summary>
    public static string? DefaultOut(string input, string dataDir, string? currentDir = null)
    {
        var cwd = currentDir ?? Environment.CurrentDirectory;
        var parent = Path.GetDirectoryName(input.TrimEnd('\\', '/')) ?? cwd;
        if (!InGameInstall(parent, dataDir)) return parent;
        return InGameInstall(cwd, dataDir) ? null : cwd;   // 0.8.0 code review: run from the game's folder
    }

    /// <summary>True when the folder is inside a game install: it, or a folder above it, holds Starfield.esm (directly or
    /// in Data), or it is under the install of dataDir. Any install counts, not only the one --game names (0.8.0 code
    /// review: a plugin in a Game Pass Data folder got its report beside it).</summary>
    public static bool InGameInstall(string folder, string dataDir) =>
        InstallCheck(folder, dataDir) ?? true;   // can't tell: count it as the game, so nothing is written there by mistake

    /// <summary>InGameInstall, with null when the path can't be checked (for the message: "couldn't be checked" is not
    /// "it is the game"; fourth code review).</summary>
    public static bool? InstallCheck(string folder, string dataDir)
    {
        try
        {
            // the three layouts FindData accepts: Data itself, the install (Data\), Game Pass (Content\Data\)
            for (var d = new DirectoryInfo(Path.GetFullPath(folder)); d != null; d = d.Parent)
                if (FindData(d.FullName) != null) return true;
            var data = Path.GetFullPath(dataDir).TrimEnd('\\', '/');
            if (!HasStarfield(data)) return false;
            // The install is above a folder named Data (Steam), and above Content too (Game Pass). A game folder by
            // any other name is the install itself, and a drive root never is (fourth code review: --game D:\Data
            // made all of D: "the game").
            var install = data;
            if (Path.GetFileName(data).Equals("Data", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(data) is { } up)
            {
                install = up;
                if (Path.GetFileName(up).Equals("Content", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(up) is { } up2 && !IsRoot(up2)) install = up2;
            }
            if (IsRoot(install)) install = data;   // D:\Data: the drive is not the game (D:\Content\Data keeps D:\Content)
            static bool IsRoot(string p) => Path.GetPathRoot(p) is { } r && p.TrimEnd('\\', '/').Equals(r.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            return (Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar).StartsWith(install.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return null; }
    }

    /// <summary>The mod's root folder and its files. Archives are unpacked into dest; a folder is read where it is; a
    /// plugin brings the archives beside it that share its name ("Foo - Main.ba2").
    /// Links (symlinks, junctions) are never followed: in a folder, and beside a plugin on every system (0.8.0 follow-up:
    /// on Windows a linked .ba2 beside a plugin was read). Each one, and each second file whose name differs from another
    /// only in case (on Linux, Scripts/a.pex and scripts/a.pex), goes into skipped with why, so the report can say so.
    /// write (0.26.0, archive input): for an archive, which entries are written, by the entry's name (null: all; see
    /// ReleaseCommand.Unpack). A folder or a plugin ignores it.</summary>
    public static (string Root, List<string> Files) Gather(TriageInputKind kind, string input, string dest, List<(string File, string Why)>? skipped = null,
        Dictionary<string, string>? caseKept = null, Func<string, bool>? write = null)
    {
        skipped ??= [];
        var (root, files) = GatherAll(kind, input, dest, skipped, write);
        return (root, OnePerName(files, skipped, caseKept));
    }

    /// <summary>One name per file, sorted: Files holds lower-case names, so two files that differ only in case would be
    /// read as one twice (0.8.0 follow-up). An archive refuses such names already; a folder on Linux can hold both. The
    /// input is each file's own spelling (as on disk, with backslashes). Of two or more spellings of one name, one is
    /// kept: the all-lower-case one if there is one, else the first in ordinal order. The others go into skipped under
    /// their own spelling with CaseWhyFor(kept), and caseKept maps the lower-case name to the kept spelling, so the
    /// report names both real files and TriageContext.Full reads the kept one (code review of 0.9.1: on Linux both were
    /// shown under the lower-case name). It groups, so the input needn't be sorted.</summary>
    public static List<string> OnePerName(IEnumerable<string> files, List<(string File, string Why)> skipped, Dictionary<string, string>? caseKept = null)
    {
        var unique = new List<string>();
        foreach (var g in files.GroupBy(Ba2Names.Normalize, StringComparer.OrdinalIgnoreCase))
        {
            // the same spelling twice is one file, not a case twin
            var spellings = g.Select(f => f.Replace('/', '\\').TrimStart('\\')).Distinct(StringComparer.Ordinal).ToList();
            var kept = spellings.OrderBy(f => f == Ba2Names.Normalize(f) ? 0 : 1).ThenBy(f => f, StringComparer.Ordinal).First();
            unique.Add(g.Key);
            if (spellings.Count < 2) continue;
            foreach (var f in spellings)
                if (f != kept) skipped.Add((f, CaseWhyFor(kept)));
            if (caseKept != null) caseKept[g.Key] = kept;
            Log.Write($"triage: {spellings.Count} files are named {g.Key} apart from case; {kept} is read, the others are skipped");
        }
        unique.Sort(StringComparer.Ordinal);
        skipped.Sort((a, b) => string.CompareOrdinal(a.File, b.File));
        return unique;
    }

    /// <summary>How the report names skipped links: by the lower-case name, as files are, except when two links have the
    /// same name apart from case (Linux and macOS), which keep their own spellings, so each gets its own LOOK and the
    /// skipped-link count matches them (0.9.1 last review: two identical LOOKs, counted once).</summary>
    public static List<string> LinkNames(IEnumerable<string> own)
    {
        var names = new List<string>();
        foreach (var g in own.Select(o => o.Replace('/', '\\').TrimStart('\\')).Distinct(StringComparer.Ordinal)
                             .GroupBy(Ba2Names.Normalize, StringComparer.Ordinal))
        {
            var spellings = g.ToList();
            if (spellings.Count == 1) names.Add(g.Key);
            else names.AddRange(spellings);
        }
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    /// <summary>The first line triage prints: the tool, the input and how many files it reads ("1 file", "2 files").</summary>
    public static string Header(string version, string input, int files) =>
        $"sf-mod-check {version} triage: {input} ({files} {(files == 1 ? "file" : "files")}; triage, not a verdict)";

    /// <summary>Why a link is skipped (the Files section marks such a file "link" in its table).</summary>
    public const string LinkWhy = "skipped: it is a link (symlink or junction), and triage never follows links, so what it points to isn't checked. " +
                                  "Run triage on the folder it points to if you want that checked";
    /// <summary>Why a file reached only through a linked folder is skipped (Linux and macOS, where Full finds it).</summary>
    public const string LinkReachedWhy = "skipped: it is reached only through a link (symlink or junction), and triage never follows links, so it isn't checked";
    /// <summary>How the why of a file skipped for its name's case starts (the Files section marks it "same name").</summary>
    public const string CaseWhyStart = "skipped: it has the same name as ";
    /// <summary>Why a file whose name differs from the kept one's only in case is skipped; it names the kept file.</summary>
    public static string CaseWhyFor(string kept) =>
        $"{CaseWhyStart}{kept} apart from upper and lower case, and only {kept} is checked. " +
        "Windows keeps only one of two such files, so which one the game gets depends on how the mod is installed";

    /// <summary>True for a real link: a symbolic link or a junction (mount point), the kinds FileSystemInfo.LinkTarget
    /// reads. Windows also marks other files as reparse points (OneDrive Files On-Demand placeholders, deduplicated
    /// files, cloud and app links); those aren't links, so they are read as normal files and folders (code review of
    /// 0.9.1: a mod in a OneDrive folder had every file skipped). When a reparse point's kind can't be read it counts
    /// as a link, so nothing unknown is followed, and the log says why.</summary>
    public static bool IsRealLink(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) == 0) return false;
        try
        {
            FileSystemInfo fi = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
            return fi.LinkTarget != null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"triage: {path} is a reparse point whose kind couldn't be read ({e.Message}), so it is treated as a link and not followed");
            return true;
        }
    }

    /// <summary>IsRealLink asked once per path for one folder scan (the scan's transform and both predicates ask about
    /// each entry; code review of 0.9.1: a reparse point's log line came up to three times). Queries counts the real
    /// questions, for the tests.</summary>
    public sealed class LinkCache
    {
        readonly Dictionary<string, bool> answers = new(StringComparer.Ordinal);
        public int Queries { get; private set; }
        public bool Is(string full, FileAttributes attributes)
        {
            if ((attributes & FileAttributes.ReparsePoint) == 0) return false;
            if (!answers.TryGetValue(full, out var l))
            {
                Queries++;
                answers[full] = l = IsRealLink(full, attributes);
            }
            return l;
        }
    }

    /// <summary>True for a link (symlink, junction). When its attributes can't be read it counts as a file, so the
    /// section that reads it says what went wrong.</summary>
    static bool IsLinkFile(string path)
    {
        FileAttributes a;
        try { a = File.GetAttributes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        return IsRealLink(path, a);
    }

    static (string Root, List<string> Files) GatherAll(TriageInputKind kind, string input, string dest, List<(string File, string Why)> skipped,
        Func<string, bool>? write)
    {
        switch (kind)
        {
            case TriageInputKind.Zip:
                var p = ReleaseCommand.Unpack(input, dest, write);
                return (p.Root, p.Files);
            case TriageInputKind.SevenZip:
            case TriageInputKind.Rar:
                return (Path.GetFullPath(dest), UnpackOther(input, dest, write));
            case TriageInputKind.Folder:
            {
                var root = input.TrimEnd('\\', '/');
                var files = new List<string>();
                // every file and every link, never going into a linked folder (a link is listed, not followed). Only
                // real links count: a OneDrive placeholder folder is gone into and its files read (code review of 0.9.1).
                var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
                // each entry's answer is worked out once and kept for the scan: the transform and both predicates ask,
                // and a reparse point whose kind can't be read would log its line up to three times (code review of 0.9.1)
                var links = new LinkCache();
                bool Link(string full, FileAttributes attributes) => links.Is(full, attributes);
                var entries = new System.IO.Enumeration.FileSystemEnumerable<(string Path, bool Link)>(root,
                    (ref System.IO.Enumeration.FileSystemEntry e) => (e.ToFullPath(), Link(e.ToFullPath(), e.Attributes)), opts)
                {
                    ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => !e.IsDirectory || Link(e.ToFullPath(), e.Attributes),
                    ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => !Link(e.ToFullPath(), e.Attributes),
                };
                var linked = new List<string>();
                foreach (var (f, link) in entries)
                {
                    // a link by its lower-case name, as before (LinkNames); a file by its own spelling, which OnePerName
                    // lower-cases after it has told apart two names that differ only in case (code review of 0.9.1)
                    var own = Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '\\');
                    if (link) linked.Add(own);
                    else files.Add(own);
                }
                foreach (var l in LinkNames(linked)) skipped.Add((l, LinkWhy));
                files.Sort(StringComparer.Ordinal);
                skipped.Sort((a, b) => string.CompareOrdinal(a.File, b.File));
                return (root, files);
            }
            default:
            {
                var dir = Path.GetDirectoryName(input)!;
                var name = Path.GetFileName(input);
                var stem = Path.GetFileNameWithoutExtension(input);
                var files = new List<string> { name };
                var linked = new List<string>();
                foreach (var b in Directory.EnumerateFiles(dir, "*.ba2", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 }))
                {
                    var bn = Path.GetFileName(b);
                    if (!bn.StartsWith(stem + " - ", StringComparison.OrdinalIgnoreCase)) continue;
                    // a linked archive isn't read, as in a folder (0.8.0 follow-up: on Windows it was followed)
                    if (IsLinkFile(b)) linked.Add(bn);
                    else files.Add(bn);   // its own spelling: OnePerName lower-cases it (two spellings on Linux)
                }
                foreach (var l in LinkNames(linked)) skipped.Add((l, LinkWhy));
                files.Sort(StringComparer.Ordinal);
                return (dir, files);
            }
        }
    }

    /// <summary>Unpacks a .7z or .rar into dest with the same guards as ReleaseCommand.Unpack: no entry outside dest, no
    /// name twice, the same size cap, and a running count so an entry can't unpack past what it declares. Encrypted
    /// archives are refused (triage never asks for a password). write (0.26.0): as for ReleaseCommand.Unpack.</summary>
    public static List<string> UnpackOther(string archive, string dest, Func<string, bool>? write = null)
    {
        // How an error while unpacking is told (decided 2026-11-19 after eight review rounds pulled both ways):
        //  - a guard's own refusal (a marked InvalidDataException) and a file-system error pass through as they are;
        //  - an encryption error means a password;
        //  - any other non-fatal error means the archive can't be read. A damaged archive makes the decoders throw
        //    almost anything (IndexOutOfRange, NullReference, InvalidOperation ...), so no list of types is complete. A
        //    bug of ours can then read as "can't be read", but every case is logged once in full, and every one ends
        //    the run with exit 2 and no report.
        try { return UnpackOtherCore(archive, dest, write); }
        catch (Exception e) when (IsRefusal(e) || IsFileSystem(e))
        {
            Log.Write($"triage: unpacking {archive} stopped: {e}");
            throw;
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"triage: unpacking {archive} stopped: {e}");
            if (e is SharpCompress.Common.CryptographicException or System.Security.Cryptography.CryptographicException)
                throw new InvalidDataException($"it is password-protected or its encrypted data is damaged; sf-mod-check doesn't open encrypted archives ({e.Message})", e);
            // the type is in the message, so a bug of ours (a NullReferenceException) isn't read as plain damage
            throw new InvalidDataException($"it can't be read as an archive ({e.GetType().Name}: {e.Message})", e);
        }
    }

    /// <summary>A file-system error, not a damaged archive: a file or folder not found, a path too long, no permission,
    /// the archive locked by another program, or the disk full. It can be about the archive file, the temp folder it
    /// is unpacked into, or an entry's path there; the caller names it as it is.</summary>
    public static bool IsFileSystem(Exception e) =>
        e is FileNotFoundException or DirectoryNotFoundException or PathTooLongException || IsPcProblem(e);

    /// <summary>A problem of the PC, not of the archive's contents: no permission, a missing drive, the file locked by
    /// another program, or the disk full (Windows codes, and on Linux and macOS the errno that .NET puts in HResult:
    /// ENOSPC 28, EDQUOT 122 or 69). An unpacker lets these through as themselves; anything else about an entry (a
    /// path too long, a missing folder) is the archive's (sixteenth review).</summary>
    public static bool IsPcProblem(Exception e) =>
        e is UnauthorizedAccessException or DriveNotFoundException
        || (e is IOException and not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException or EndOfStreamException) &&
            (OperatingSystem.IsWindows()
                ? Win32Code(e.HResult) is 32 or 33 or 39 or 112 or 59 or 64 or 19 or 21   // sharing, lock; disk full; network dropped; write-protected, not ready
                : e.HResult is 28 or 30 or 5 || e.HResult == (OperatingSystem.IsMacOS() ? 69 : 122) || e.HResult == (OperatingSystem.IsMacOS() ? 35 : 11)));   // ENOSPC, EROFS, EIO; EDQUOT and EAGAIN (a lock) per OS

    /// <summary>The Windows error code an HResult carries: its low 16 bits when it is a Win32 one (facility 7,
    /// 0x8007xxxx, as .NET makes them) or a plain code; -1 for any other HResult, so one whose low word happens to match
    /// isn't taken for a PC problem (0.8.0 follow-up).</summary>
    public static int Win32Code(int hresult) =>
        ((uint)hresult & 0xFFFF0000u) == 0x80070000u ? hresult & 0xFFFF
        : hresult is >= 0 and <= 0xFFFF ? hresult
        : -1;

    const string GuardMark = "sf-mod-check unpack guard";

    /// <summary>A guard of the unpack refusing the archive (an entry outside the folder, a name twice, the size cap):
    /// an InvalidDataException (a sealed type) marked in its Data, so UnpackOther passes it through as it is.</summary>
    static InvalidDataException Refused(string message)
    {
        var e = new InvalidDataException(message);
        e.Data[GuardMark] = true;
        return e;
    }

    /// <summary>True for an exception one of the unpack's own guards threw.</summary>
    public static bool IsRefusal(Exception e) => e is InvalidDataException && e.Data.Contains(GuardMark);

    static List<string> UnpackOtherCore(string archive, string dest, Func<string, bool>? write)
    {
        Directory.CreateDirectory(dest);
        var root = Path.GetFullPath(dest).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> clashFiles = new(StringComparer.Ordinal), clashDirs = new(StringComparer.Ordinal);
        long max = ReleaseCommand.MaxUnpackedBytes;
        using var a = ArchiveFactory.OpenArchive(archive, new SharpCompress.Readers.ReaderOptions());
        var all = a.Entries.ToList();
        if (all.Count > ReleaseCommand.MaxEntries) throw Refused(ReleaseCommand.TooManyEntries(all.Count, "archive"));
        var entries = all.Where(e => !e.IsDirectory).ToList();
        if (a.IsEncrypted || entries.Any(e => e.IsEncrypted))
            throw Refused("it is password-protected; sf-mod-check doesn't open encrypted archives");
        long total = entries.Sum(e => Math.Max(0, e.Size)), written = 0;
        if (total > max)
            throw Refused($"it unpacks to {total / (1024 * 1024 * 1024.0):F1} GB, more than the {max / (1024 * 1024 * 1024)} GB this check allows");
        var buffer = new byte[81920];
        // A solid archive or a .7z is read in one pass (entry by entry would decompress it again for every file);
        // SharpCompress allows that pass only for those, so any other archive (a normal .rar) is read entry by entry
        // (0.8.0 code review). Both write through Write, with the same guards.
        if (a.IsSolid || a.Type == ArchiveType.SevenZip)
        {
            using var reader = a.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                if (reader.Entry.IsDirectory) continue;
                WriteOne(reader.Entry, reader.OpenEntryStream);
            }
        }
        else
            foreach (var e in entries)
                WriteOne(e, e.OpenEntryStream);
        files.Sort(StringComparer.Ordinal);
        return files;

        // The first error in an entry (a guard's refusal, a full disk, a decoder error) is what the user sees, even when
        // closing the entry's stream afterwards fails too (SharpCompress reads the rest of the entry on close).
        void WriteOne(IEntry e, Func<Stream> open)
        {
            // 0.26.0: an entry left unwritten goes through the name guards only, and its data isn't read (a folder
            // record is always checked in full: its stream must be empty)
            var plain = (e.Key ?? "").Replace('\\', '/');
            if (write != null && !plain.EndsWith('/') && !write(plain))
            {
                PathGuards(e.Key ?? "", plain);
                NameGuards(e.Key ?? "", plain);
                return;
            }
            Exception? first = null;
            try
            {
                using var input = open();
                try { Write(e, input); }
                catch (Exception x) { first = x; }   // fatal ones too: kept over a later close error (eleventh review)
            }
            catch (Exception x) when (first != null)
            {
                // the first error wins, unless the close error is fatal and the first one wasn't. After a fatal first
                // error nothing is built here (a log line could itself run out of memory and replace it).
                // (after a fatal first error the close error is dropped unlogged, on purpose)
                if (Fatal.Recoverable(first))
                {
                    Log.Write($"triage: after an error in {e.Key} ({first.GetType().Name}: {first.Message}), closing its stream failed too: {x}");
                    if (!Fatal.Recoverable(x)) throw;
                }
            }
            if (first != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
        }

        void Write(IEntry e, Stream input)
        {
            var key = e.Key ?? "";
            var name = key.Replace('\\', '/');
            PathGuards(key, name);
            // A folder record some tools write as a plain entry ("Data/"): nothing to write (tenth review: it was
            // refused as a clash with the folder its own files made). Only an empty one: its stream is read, not its
            // declared size (twelfth review), so an entry named like a folder can't hide data.
            if (name.EndsWith('/'))
            {
                if (input.ReadByte() >= 0) throw Refused($"the entry \"{key}\" is named like a folder but holds data");
                return;
            }
            var (norm, target) = NameGuards(key, name);
            // a file and a folder of the same name ("Data" and "Data/b.txt") is a broken archive, not a permission problem
            if (Directory.Exists(target))
                throw Refused($"the entry \"{key}\" has the same name as a folder in the archive");
            for (var d = Path.GetDirectoryName(target); d != null && d.Length >= root.Length; d = Path.GetDirectoryName(d))
                if (File.Exists(d)) throw Refused($"the entry \"{key}\" sits in a folder that the archive also holds as a file");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
            {
                long wrote = 0;
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    wrote += n; written += n;
                    if ((e.Size >= 0 && wrote > e.Size) || written > max)
                        throw Refused($"the entry \"{key}\" unpacks to more than the archive says it holds");
                    output.Write(buffer, 0, n);
                }
                if (e.Size >= 0 && wrote != e.Size)
                    throw Refused($"the entry \"{key}\" unpacked to a different size than the archive says");
            }
            files.Add(norm);
        }

        // the path checks first, for every entry (twelfth review: a "../../x/" folder record was skipped, not refused)
        void PathGuards(string key, string name)
        {
            if (name.Length == 0 || name.StartsWith('/') || name.Contains(':') || name.Split('/').Any(x => x == ".."))
                throw Refused($"the entry \"{key}\" points outside the archive's own folders");
            if (ReleaseCommand.ChangedByWindows(name))
                throw Refused($"the entry \"{key}\" has a name Windows changes (a \".\" part, or one ending in a dot or space)");
        }

        // a file's name: not twice, no file and folder of one name, and its place inside dest
        (string Norm, string Target) NameGuards(string key, string name)
        {
            var norm = Ba2Names.Normalize(name);
            if (!seen.Add(norm)) throw Refused($"the archive holds \"{key}\" twice (names differ only in case or slashes)");
            if (ReleaseCommand.NameClash(norm, clashFiles, clashDirs) is { } clash) throw Refused($"the entry \"{key}\" {clash}");
            var target = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw Refused($"the entry \"{key}\" points outside the archive's own folders");
            return (norm, target);
        }
    }
}
