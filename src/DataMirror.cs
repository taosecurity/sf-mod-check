// 0.33.0: the Data-folder copy ("mirror"). With SFMODCHECK_MIRROR set to a folder, a run first brings a copy of the
// Data folder's plugins (.esm, .esp, .esl at its top) up to date in a subfolder there, then reads plugins from that
// copy (DataFolder.cs), so the live Data folder is held only for a quick copy and a mod manager can change mods while
// a long run works. Archives, loose files, INIs and text strings still come from the Data folder.
//   - one subfolder per Data folder: the first 12 hex digits of the SHA-256 of its full path (lower case on Windows),
//     with source.txt naming that Data folder
//   - compare by size and last-write time from a folder listing (a listing opens no file)
//   - copy a new or changed plugin to ".<name>.partial" (the source opened with ReadWrite and Delete sharing, so a
//     mod manager can still replace or delete it meanwhile), check the source again, set the copy's time, rename over
//   - remove the copy of a plugin that is gone from Data (plugin files only)
//   - a plugin that can't be copied: 3 tries over about 5 s, then the older copy is kept (warning), or with no older
//     copy it is left out (warning); the live file is never read for the run
//   - ".sync.lock" keeps two runs from copying at once: the second waits up to 10 s, then uses the copy as it is when
//     every plugin has one, else waits (a line every 30 s) up to 15 minutes for the first run's copy
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace SfModCheck;

/// <summary>The wait times, the source opener and the output of the sync. Tests swap them (DataMirrorTests) so a
/// locked file and a held lock can be tried fast, on Windows and Linux.</summary>
internal sealed class MirrorSettings
{
    /// <summary>Opens a source plugin for copying. ReadWrite and Delete sharing: a mod manager may still replace or
    /// delete the file while it is read (the re-check after the copy catches that).</summary>
    public Func<string, Stream> OpenSource = path =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
    /// <summary>Tries per plugin before it is given up for this run.</summary>
    public int Tries = 3;
    /// <summary>The pause between two tries (3 tries over about 5 s).</summary>
    public TimeSpan RetryDelay = TimeSpan.FromSeconds(2.5);
    /// <summary>How long a run waits for another run's lock before it uses the copy as it is.</summary>
    public TimeSpan LockWait = TimeSpan.FromSeconds(10);
    /// <summary>How long a run waits in all when the copy still lacks plugins (another run's first copy).</summary>
    public TimeSpan LockMaxWait = TimeSpan.FromMinutes(15);
    /// <summary>How often a waiting run says it is still waiting.</summary>
    public TimeSpan LockLineEvery = TimeSpan.FromSeconds(30);
    /// <summary>How often a waiting run tries the lock again.</summary>
    public TimeSpan LockPoll = TimeSpan.FromMilliseconds(250);
    /// <summary>Progress lines are printed when more than this is to be copied (the first copy: about 3.45 GB).</summary>
    public long ProgressBytes = 200L * 1024 * 1024;
    /// <summary>Where progress, warnings and the summary go; null = standard error.</summary>
    public TextWriter? Err;
}

/// <summary>SFMODCHECK_MIRROR can't be used for this Data folder (it overlaps it, or its folder can't be made or
/// locked). Not an IOException on purpose: code that skips an unreadable file must not skip this, so the command stops
/// with exit 2 as the docs say.</summary>
public sealed class MirrorException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What one sync did.</summary>
public sealed class MirrorResult
{
    /// <summary>The copy's folder (the hash subfolder).</summary>
    public string Folder = "";
    /// <summary>The Data folder it copies.</summary>
    public string Source = "";
    public readonly List<string> Copied = new(), Removed = new(), KeptOld = new(), LeftOut = new();
    public int Unchanged;
    public long BytesCopied;
    public TimeSpan Elapsed;
    /// <summary>Another run held the lock, so the copy was used as it was (nothing compared or copied).</summary>
    public bool UsedAsIs;

    /// <summary>The summary line: "mirror &lt;folder&gt;: 2 copied, 1 removed, 159 unchanged (source &lt;Data&gt;)".</summary>
    public string Summary =>
        UsedAsIs ? $"mirror {Folder}: used as it is, {Unchanged} plugins (another sf-mod-check run was updating it; source {Source})"
        : $"mirror {Folder}: {Copied.Count} copied, {Removed.Count} removed, {Unchanged} unchanged" +
          (KeptOld.Count > 0 ? $", {KeptOld.Count} not updated (older copy used)" : "") +
          (LeftOut.Count > 0 ? $", {LeftOut.Count} left out (no copy)" : "") + $" (source {Source})";
}

public static class DataMirror
{
    internal static MirrorSettings Settings = new();

    internal const string LockName = ".sync.lock";
    internal const string SourceName = "source.txt";

    static StringComparer NameCase => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>A Data folder's full path as the copy's folder name is made from it: full, no trailing separator.</summary>
    public static string Normalize(string dataDir) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDir));

    /// <summary>The copy's subfolder name for a Data folder: the first 12 hex digits of the SHA-256 of its full path
    /// (lower-cased on Windows, where the same folder may be typed in any case).</summary>
    public static string SubfolderName(string dataDir)
    {
        var full = Normalize(dataDir);
        if (OperatingSystem.IsWindows()) full = full.ToLowerInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..12].ToLowerInvariant();
    }

    /// <summary>The copy's folder for a Data folder under the mirror folder.</summary>
    public static string FolderFor(string mirrorRoot, string dataDir) => Path.Combine(Path.GetFullPath(mirrorRoot), SubfolderName(dataDir));

    static bool IsPlugin(string name)
    {
        var ext = Path.GetExtension(name);
        return ext.Equals(".esm", StringComparison.OrdinalIgnoreCase) || ext.Equals(".esp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".esl", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True for the name of a file that the sync writes into a copy's folder.</summary>
    internal static bool IsOwn(string name) =>
        IsPlugin(name) || name is LockName or SourceName || name.StartsWith('.') && name.EndsWith(".partial", StringComparison.Ordinal);

    /// <summary>The plugins at the top of a folder, by name: size and last-write time, from the listing alone.</summary>
    static Dictionary<string, (long Length, DateTime Time)> List(string dir)
    {
        var d = new Dictionary<string, (long, DateTime)>(NameCase);
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
            if (IsPlugin(f.Name)) d[f.Name] = (f.Length, f.LastWriteTimeUtc);
        return d;
    }

    static bool Inside(string path, string folder)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var p = Normalize(path);
        var f = Normalize(folder);
        return p.Equals(f, cmp) || p.StartsWith(f + Path.DirectorySeparatorChar, cmp) || p.StartsWith(f + Path.AltDirectorySeparatorChar, cmp);
    }

    internal static string Size(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):F2} GB" : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):F1} MB" : $"{bytes:N0} bytes";

    /// <summary>Brings the copy of dataDir's plugins under mirrorRoot up to date and returns what it did. Throws a
    /// MirrorException naming SFMODCHECK_MIRROR when the copy's folder can't be made or overlaps the Data folder.</summary>
    /// <param name="quiet">--quiet: no progress lines and no summary on stderr (warnings still show)</param>
    internal static MirrorResult Sync(string dataDir, string mirrorRoot, bool quiet, MirrorSettings s)
    {
        var sw = Stopwatch.StartNew();
        var err = s.Err ?? Console.Error;
        var source = Normalize(dataDir);
        var folder = FolderFor(mirrorRoot, source);
        var r = new MirrorResult { Folder = folder, Source = source };
        // never write into the Data folder: a mirror folder inside it (or the Data folder itself) is refused
        if (Inside(folder, source) || Inside(source, Path.GetFullPath(mirrorRoot)))
            throw new MirrorException($"SFMODCHECK_MIRROR ({Path.GetFullPath(mirrorRoot)}) and the Data folder {source} overlap; set SFMODCHECK_MIRROR to a folder that is not inside the Data folder and does not hold it");
        try
        {
            Directory.CreateDirectory(folder);
            var sourceTxt = Path.Combine(folder, SourceName);
            var text = source + Environment.NewLine;
            if (!File.Exists(sourceTxt) || File.ReadAllText(sourceTxt) != text) File.WriteAllText(sourceTxt, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new MirrorException($"the SFMODCHECK_MIRROR folder {folder} can't be used ({e.Message}); fix or clear SFMODCHECK_MIRROR", e);
        }

        using var held = TakeLock(folder, source, quiet, s, err, r);
        if (held == null)
        {
            r.Elapsed = sw.Elapsed;
            return r;
        }

        var src = List(source);
        var dst = List(folder);
        // a ".<name>.partial" left by a run that stopped part way
        foreach (var f in Directory.EnumerateFiles(folder, ".*.partial"))
            if (IsPlugin(Path.GetFileName(f)[1..^".partial".Length]))
                try { File.Delete(f); Log.Write($"mirror: removed the unfinished copy {Path.GetFileName(f)}"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"mirror: can't remove the unfinished copy {f} ({e.Message})"); }

        var toCopy = src.Where(p => !dst.TryGetValue(p.Key, out var c) || c.Length != p.Value.Length || c.Time != p.Value.Time)
            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToList();
        r.Unchanged = src.Count - toCopy.Count;
        long total = toCopy.Sum(p => p.Value.Length), done = 0;
        var progress = !quiet && total > s.ProgressBytes;
        if (progress)
            err.WriteLine($"mirror: copying {toCopy.Count} plugin{(toCopy.Count == 1 ? "" : "s")} ({Size(total)}) from {source} to {folder}; " +
                          "later runs copy only what changed");
        int nth = 0;
        foreach (var (name, info) in toCopy)
        {
            nth++;
            if (progress) err.WriteLine($"mirror: {(total == 0 ? 100 : done * 100 / total),3}% {nth} of {toCopy.Count}: {name} ({Size(info.Length)})");
            var outcome = CopyOne(source, folder, name, s, out var copiedBytes, out var why);
            done += info.Length;
            var dest = Path.Combine(folder, name);
            switch (outcome)
            {
                case Outcome.Copied:
                    r.Copied.Add(name);
                    r.BytesCopied += copiedBytes;
                    Log.Write($"mirror: copied {name} ({copiedBytes:N0} bytes, modified {File.GetLastWriteTimeUtc(dest):yyyy-MM-dd HH:mm:ss} UTC)");
                    break;
                case Outcome.Gone:
                    if (dst.ContainsKey(name) && Remove(folder, name, err)) r.Removed.Add(name);
                    Log.Write($"mirror: {name} went from the Data folder during the copy");
                    break;
                default:
                    if (dst.ContainsKey(name))
                    {
                        r.KeptOld.Add(name);
                        var when = dst[name].Time.ToString("yyyy-MM-dd HH:mm:ss");
                        err.WriteLine($"warning: mirror: can't copy {SafeText.OneLine(name)} from {source} ({SafeText.OneLine(why)}); this run reads the older copy, modified {when} UTC");
                        Log.Write($"mirror: kept the older copy of {name} (modified {when} UTC): {why}");
                    }
                    else
                    {
                        r.LeftOut.Add(name);
                        err.WriteLine($"warning: mirror: can't copy {SafeText.OneLine(name)} from {source} ({SafeText.OneLine(why)}), and there is no older copy, so this run goes on without it");
                        Log.Write($"mirror: left out {name} (no copy): {why}");
                    }
                    break;
            }
        }
        foreach (var name in dst.Keys.Where(n => !src.ContainsKey(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            if (Remove(folder, name, err)) r.Removed.Add(name);
        if (progress) err.WriteLine($"mirror: 100% done, {Size(r.BytesCopied)} copied in {sw.Elapsed.TotalSeconds:F1} s");
        r.Elapsed = sw.Elapsed;
        Log.Write($"mirror: {Size(r.BytesCopied)} copied in {r.Elapsed.TotalSeconds:F1} s");
        return r;
    }

    static bool Remove(string folder, string name, TextWriter err)
    {
        try
        {
            File.Delete(Path.Combine(folder, name));
            Log.Write($"mirror: removed {name} (gone from the Data folder)");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            err.WriteLine($"warning: mirror: can't remove the copy of {SafeText.OneLine(name)}, which is gone from the Data folder ({SafeText.OneLine(e.Message)}); this run may still read it");
            Log.Write($"mirror: can't remove {name}: {e.Message}");
            return false;
        }
    }

    enum Outcome { Copied, Gone, Failed }

    /// <summary>Copies one plugin to ".&lt;name&gt;.partial", checks the source didn't change meanwhile, sets the copy's
    /// time and renames it over the old copy. Up to s.Tries tries.</summary>
    static Outcome CopyOne(string source, string folder, string name, MirrorSettings s, out long bytes, out string why)
    {
        var from = Path.Combine(source, name);
        var partial = Path.Combine(folder, "." + name + ".partial");
        var dest = Path.Combine(folder, name);
        bytes = 0;
        why = "";
        bool gone = false;
        for (int attempt = 1; attempt <= s.Tries; attempt++)
        {
            if (attempt > 1) Thread.Sleep(s.RetryDelay);
            try
            {
                var fi = new FileInfo(from);
                if (!fi.Exists) { gone = true; why = "it is gone from the Data folder"; continue; }
                gone = false;
                long length = fi.Length;
                var time = fi.LastWriteTimeUtc;
                long n = 0;
                using (var input = s.OpenSource(from))
                using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    var buffer = new byte[1 << 20];
                    int got;
                    while ((got = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, got);
                        n += got;
                    }
                }
                fi.Refresh();
                if (!fi.Exists || fi.Length != length || fi.LastWriteTimeUtc != time || n != length)
                    throw new IOException("it changed while it was copied");
                File.SetLastWriteTimeUtc(partial, time);
                File.Move(partial, dest, overwrite: true);
                bytes = n;
                return Outcome.Copied;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                gone = !File.Exists(from);
                why = gone ? "it is gone from the Data folder" : e.Message;
                TryDelete(partial);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                why = e.Message.TrimEnd('.', ' ');
                TryDelete(partial);
            }
            Log.Write($"mirror: try {attempt} of {s.Tries} to copy {name} failed: {why}");
        }
        return gone ? Outcome.Gone : Outcome.Failed;
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static FileStream? TryLock(string folder)
    {
        try { return new FileStream(Path.Combine(folder, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (UnauthorizedAccessException) { throw; }
        catch (IOException) { return null; }   // another run holds it
    }

    /// <summary>The lock, or null when another run held it and this run goes on with the copy as it is (the result
    /// then says so).</summary>
    static FileStream? TakeLock(string folder, string source, bool quiet, MirrorSettings s, TextWriter err, MirrorResult r)
    {
        try
        {
            if (TryLock(folder) is { } first) return first;
        }
        catch (UnauthorizedAccessException e)
        {
            throw new MirrorException($"the SFMODCHECK_MIRROR folder {folder} can't be used ({e.Message}); fix or clear SFMODCHECK_MIRROR", e);
        }
        var sw = Stopwatch.StartNew();
        if (!quiet) err.WriteLine($"mirror: another sf-mod-check run is updating the copy in {folder}; waiting up to {s.LockWait.TotalSeconds:F0} s");
        Log.Write($"mirror: {LockName} is held by another run; waiting");
        while (sw.Elapsed < s.LockWait)
        {
            Thread.Sleep(s.LockPoll);
            if (TryLock(folder) is { } got) { Log.Write($"mirror: got the lock after {sw.Elapsed.TotalSeconds:F1} s"); return got; }
        }
        (int Have, int Want) Count()
        {
            var src = List(source);
            var dst = List(folder);
            return (src.Keys.Count(dst.ContainsKey), src.Count);
        }
        var (have, want) = Count();
        if (have == want)
        {
            r.UsedAsIs = true;
            r.Unchanged = want;
            err.WriteLine($"warning: mirror: another sf-mod-check run is still updating {folder}, so this run reads the copy as it is (it may lag the Data folder by a few plugins)");
            Log.Write($"mirror: used as it is after {sw.Elapsed.TotalSeconds:F1} s: every plugin has a copy");
            return null;
        }
        var nextLine = sw.Elapsed + s.LockLineEvery;
        while (sw.Elapsed < s.LockMaxWait)
        {
            Thread.Sleep(s.LockPoll);
            if (TryLock(folder) is { } got) { Log.Write($"mirror: got the lock after {sw.Elapsed.TotalSeconds:F1} s"); return got; }
            if (sw.Elapsed >= nextLine)
            {
                nextLine += s.LockLineEvery;
                (have, want) = Count();
                if (!quiet) err.WriteLine($"mirror: still waiting for another sf-mod-check run to copy the plugins ({have} of {want} copied, {sw.Elapsed.TotalMinutes:F1} min so far)");
            }
        }
        (have, want) = Count();
        r.UsedAsIs = true;
        r.Unchanged = have;
        err.WriteLine($"warning: mirror: gave up waiting for another sf-mod-check run after {sw.Elapsed.TotalMinutes:F0} minutes; going on with the copy as it is " +
                      $"({want - have} of {want} plugins have no copy and are left out)");
        Log.Write($"mirror: gave up waiting after {sw.Elapsed.TotalSeconds:F0} s; {have} of {want} plugins have a copy");
        return null;
    }
}
