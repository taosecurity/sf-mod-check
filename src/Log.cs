// The troubleshooting log (0.4.0 step 6, 2026-11-09): what sfmodcheck read, where it found each master, which caches
// it used or rebuilt, how long each stage took, and the full error when it fails. Off unless asked for:
//   --verbose      log lines on stderr, each starting "log: "
//   --log <file>   the same lines, with times, written to that file
// It never writes to stdout, so the ERROR / WARNING / HINT / RESULT lines are the same with or without it.
// 0.4.1: a log file that stops working is closed with a note and the check carries on; --log refuses plugin names.
using System.Diagnostics;
using System.Text;

namespace SfModCheck;

public static class Log
{
    static bool toStderr;
    static StreamWriter? file;
    static string filePath = "";
    static readonly Stopwatch clock = Stopwatch.StartNew();

    public static bool On => toStderr || file != null;

    public static void ToStderr() => toStderr = true;

    /// <summary>The short reason for the RESULT line after <see cref="ToFile"/> returned an error: the guard's reason
    /// ("--log names a load order") for a refused name, else "the log file can't be written".</summary>
    public static string FailWhy { get; private set; } = "the log file can't be written";

    /// <summary>The --ini files of check, conflict and ba2 find, for <see cref="ToFile"/>'s list of files the log never goes over
    /// (0.31.1, next step 8).</summary>
    public static (string Path, string What)[] KeepInis(IEnumerable<string> inis) => inis.Select(i => (i, "the --ini file")).ToArray();

    /// <summary>The --plugins-from file of check and skips, for the same list (0.44.0).</summary>
    public static (string Path, string What)[] KeepList(string? file) => file == null ? [] : [(file, "the --plugins-from file")];

    /// <summary>Opens the log file (overwrites it). Returns an error text naming the file and the fix, or null.
    /// Refuses what <see cref="OutGuard.Problem"/> refuses (0.29.0; it refused only .esm .esp .esl .ba2 and a file that
    /// starts like a plugin before), so a mistyped --log can't overwrite a mod.</summary>
    public static string? ToFile(string path, params (string Path, string What)[] keep)
    {
        FailWhy = "the log file can't be written";
        try
        {
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full);
            if (dir != null && !Directory.Exists(dir))
                return $"can't write the log file {full}: the folder {dir} doesn't exist. Make the folder, or give --log a path in a folder that exists.";
            // 0.29.0 (Round 3 leftovers): the same guard as --out (a mod file by name, by its real path through links or
            // by its first bytes, a file stream, a folder), so a mistyped --log can't overwrite a .zip, .strings, .pex or .dll
            // 0.31.0 (Round 4 A1, PMTW6 V-E1-1): also not the same file as one the run reads (patch check's manifest), and
            // the RESULT line names the refusal's short reason (FailWhy), not only "the log file can't be written"
            var og = OutGuard.Problem(path, "--log", "the log", "sf-mod-check-log.txt");
            foreach (var (other, what) in keep)
                og ??= OutGuard.Same(path, "--log", other, what, "sf-mod-check-log.txt");
            if (og is { } refused)
            {
                FailWhy = refused.Why;
                return $"won't write the log to {SafeText.OneLine(full)}: {refused.Message}";
            }
            file = new StreamWriter(full, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            filePath = full;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"can't write the log file {path}: {e.Message} Give --log a path you can write to, such as a file in your Documents folder.";
        }
    }

    /// <summary>Writes a log line. A log file that stops working (disk full, network share gone) is closed with one
    /// note on stderr, and the check carries on, so its result is the same with or without the log.
    /// 0.13.0: every line passes through <see cref="SafeText.OneLine"/>, so a name holding a control or format
    /// character (U+202E, a zero-width space) can't hide or reorder text (a tab shows as \t), and the lines after
    /// the first of a multi-line text (a full error with its stack trace, or a name holding a newline) are indented
    /// by two spaces, so they can't pass for a log line of their own. Callers pass raw text: escaping it first
    /// would only turn a newline into \n instead of an indented line.</summary>
    public static void Write(string text)
    {
        if (!On) return;
        var first = true;
        foreach (var part in text.Replace("\r", "").Split('\n'))
        {
            var line = (first ? "" : "  ") + SafeText.OneLine(part);
            first = false;
            if (toStderr) Console.Error.WriteLine($"log: {line}");
            ToFileOnly(line);
        }
    }

    static void ToFileOnly(string line)
    {
        if (file == null) return;
        try { file.WriteLine($"{clock.Elapsed.TotalSeconds,8:F2}s  {line}"); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            var f = file;
            file = null;
            try { f.Dispose(); } catch (Exception) { /* already broken */ }
            Console.Error.WriteLine($"note: stopped writing the log file {filePath}: {e.Message} The check carries on.");
        }
    }

    /// <summary>An error Mutagen caught and printed itself (it carries on reading). Each line goes to stderr as
    /// "mutagen: ...", always, and to the --log file, so stdout keeps only sf-mod-check's own lines (0.10.0).</summary>
    public static void Mutagen(string text)
    {
        var lines = text.Replace("\r", "").TrimEnd('\n').Split('\n');
        foreach (var raw in lines)
        {
            var line = SafeText.OneLine(raw);   // Mutagen's text can quote a record's own strings (0.13.0)
            Console.Error.WriteLine($"mutagen: {line}");   // once, with or without --verbose
            ToFileOnly($"mutagen: {line}");
        }
    }

    /// <summary>A file's size and modified time (UTC), for the log.</summary>
    public static string Describe(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists ? $"{fi.FullName} ({fi.Length:N0} bytes, modified {fi.LastWriteTimeUtc:yyyy-MM-dd HH:mm:ss} UTC)" : $"{path} (not found)";
        }
        catch (Exception e) { return $"{path} ({e.GetType().Name}: {e.Message})"; }
    }

    static bool held;

    /// <summary>recipe runs other commands inside its own run (0.39.0): until <see cref="Release"/>, their
    /// <see cref="Close"/> leaves its log open.</summary>
    public static void Hold() => held = true;

    public static void Release()
    {
        held = false;
        Close();
    }

    public static void Close()
    {
        if (held) return;
        try { file?.Dispose(); } catch (Exception) { /* closing a broken log must not change the exit code */ }
        file = null;
    }
}
