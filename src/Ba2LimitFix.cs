// BA2 Limit Fix (BA2LimitSF, an SFSE plugin by another author) lets the game load more than 256 archives of each kind.
// conflict's archive-limit warning asks, only when a count is over 256, whether that fix is there and whether its own
// log shows it at work. Both are only read. The log lines are the ones version 1.0.0 writes (its src\main.cpp and
// src\Hooks.cpp at commit 299b8b3).
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace SfModCheck;

/// <summary>What is known about BA2 Limit Fix for one run. Confirmed: its log shows it working on the installed game.
/// Unconfirmed: the DLL is there and no current log says either way. Failed: a current log says it did not load.
/// OtherVersion: its last log is from another game version than the installed one.</summary>
public sealed record Ba2LimitFix(Ba2LimitFix.Status State, string Why = "", string? LogPath = null, string? GameVersion = null,
                                 Ba2LimitFix.Totals? InGame = null)
{
    public enum Status { NotFound, Unconfirmed, Failed, Confirmed, OtherVersion }

    /// <summary>The log's own totals at kPostDataLoad.</summary>
    public sealed record Totals(int Gnrl, int GnrlOverflow, int Dx10, int Dx10Overflow);

    /// <summary>The archives of each kind the fix can index (0..65534).</summary>
    public const int Slots = 65535;

    const string Dll = "BA2LimitSF.dll", LogName = "BA2LimitSF.log";

    /// <summary>Tests only: the log paths to read instead of the ones under Documents and on the Desktop.</summary>
    internal static string[]? LogPathsOverride;
    /// <summary>Tests only: the installed game's version instead of the one read from Starfield.exe.</summary>
    internal static Func<string, string?>? GameVersionOverride;

    static readonly Regex TotalsLine = new(@"BA2 archive registry at kPostDataLoad: GNRL=([0-9]{1,7}) \(([0-9]{1,7}) overflow\), DX10=([0-9]{1,7}) \(([0-9]{1,7}) overflow\)", RegexOptions.CultureInvariant);
    static readonly Regex ManifestLine = new(@"Selected exact BA2 hook manifest for Starfield (\S+)", RegexOptions.CultureInvariant);

    /// <summary>modDirs: MO2's or Vortex's mod folders (none for a plain install). dataDir: the game's Data folder.</summary>
    public static Ba2LimitFix Detect(IEnumerable<string> modDirs, string dataDir)
    {
        var dll = modDirs.Append(dataDir).Select(FindDll).FirstOrDefault(f => f != null);
        if (dll == null)
        {
            Log.Write($"BA2 Limit Fix: {Dll} not found under SFSE\\Plugins in the Data folder or a mod folder");
            return new(Status.NotFound);
        }
        Log.Write($"BA2 Limit Fix: found {dll}");
        var found = Judge(dll, InstalledVersion(dataDir), LogPathsOverride ?? DefaultLogPaths());
        Log.Write($"BA2 Limit Fix: {found.State}{(found.Why.Length > 0 ? $" ({found.Why})" : "")}{(found.LogPath != null ? $", log {found.LogPath}" : "")}");
        return found;
    }

    // SFSE loads <Data>\SFSE\Plugins\*.dll; matched in any letter case, as Windows and Proton see it
    static string? FindDll(string dir)
    {
        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 };
        try
        {
            if (!Directory.Exists(dir)) return null;
            foreach (var sfse in Directory.EnumerateDirectories(dir, "SFSE", options))
                foreach (var plugins in Directory.EnumerateDirectories(sfse, "Plugins", options))
                    if (Directory.EnumerateFiles(plugins, Dll, options).FirstOrDefault() is { } file) return file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"BA2 Limit Fix: could not look under {dir}: {e.Message}"); }
        return null;
    }

    static string[] DefaultLogPaths()
    {
        var list = new List<string>();
        if (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } docs)
            list.Add(Path.Combine(docs, "My Games", "Starfield", "SFSE", "Logs", LogName));
        if (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) is { Length: > 0 } desktop)
            list.Add(Path.Combine(desktop, LogName));
        return list.ToArray();
    }

    // Starfield.exe sits beside the Data folder; its file version reads like "1.16.244.0", as the log writes it
    static string? InstalledVersion(string dataDir)
    {
        if (GameVersionOverride != null) return GameVersionOverride(dataDir);
        try
        {
            var exe = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDir))) ?? "", "Starfield.exe");
            if (!File.Exists(exe)) return null;
            var v = FileVersionInfo.GetVersionInfo(exe);
            return v.FileVersion == null ? null : $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}.{v.FilePrivatePart}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"BA2 Limit Fix: could not read the game's version: {e.Message}"); return null; }
    }

    static Ba2LimitFix Judge(string dll, string? game, string[] logPaths)
    {
        try
        {
            // the fix rewrites its log at every start: the newest of the two is the last start
            var log = logPaths.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (log == null) return new(Status.Unconfirmed, $"no {LogName} was found under Documents\\My Games\\Starfield\\SFSE\\Logs or on the Desktop");
            if (File.GetLastWriteTimeUtc(log) <= File.GetLastWriteTimeUtc(dll))
                return new(Status.Unconfirmed, "its log is older than its DLL", log);
            string? manifest = null;
            bool extended = false, failed = false;
            Totals? totals = null;
            using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
                while (reader.ReadLine() is { } line)
                {
                    if (ManifestLine.Match(line) is { Success: true } m) manifest = m.Groups[1].Value;
                    else if (line.Contains("BA2 archive limit extended", StringComparison.Ordinal)) extended = true;
                    else if (line.Contains("was not installed", StringComparison.Ordinal)) failed = true;
                    else if (TotalsLine.Match(line) is { Success: true } t)
                        totals = new(int.Parse(t.Groups[1].Value), int.Parse(t.Groups[2].Value), int.Parse(t.Groups[3].Value), int.Parse(t.Groups[4].Value));
                }
            // a failed start: an unsupported game version writes no manifest line, so this is asked first
            if (failed) return new(Status.Failed, "its log says \"BA2 limit extension was not installed\"", log);
            if (game == null) return new(Status.Unconfirmed, "the game's version couldn't be read from Starfield.exe, so its log can't be matched to it", log);
            if (manifest == null) return new(Status.Unconfirmed, "its log doesn't say which game version it ran on", log);
            // a fix that doesn't support the installed version writes no new log, so starting the game can't help
            if (manifest != game)
                return new(Status.OtherVersion, $"its last log is from Starfield {SafeText.OneLine(manifest)}, the game is now {game}", log, game);
            if (!extended) return new(Status.Unconfirmed, "its log doesn't say the archive limit was extended", log);
            return new(Status.Confirmed, "", log, game, totals);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"BA2 Limit Fix: could not read its log: {e.Message}");
            return new(Status.Unconfirmed, "its log couldn't be read");
        }
    }
}
