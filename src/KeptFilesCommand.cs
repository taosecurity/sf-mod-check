// sf-mod-check kept-files (0.40.0): what sf-mod-check keeps on disk without being asked, and the way to remove it. It
// finds its own folders again, so it needs no log of what it wrote:
//   - the copies of Data folders' plugins (SFMODCHECK_MIRROR; DataMirror.cs): each has a source.txt that names its Data
//     folder, and a folder name made from that path. The mirror folders of earlier runs are in MirrorList.
//   - the caches (LearnedCache.Root): four folders, known by name
//   - temporary folders that stopped runs left behind, known by name and at least a day old
// A file the user asked for (--out, --json, --log, a report) is never listed, and is removed only when it was saved in a cache
// or a temporary folder, which go whole. A copy that holds a file of the user's stays.
//   sf-mod-check kept-files [--remove unused|all [--yes]] [--max <n>]
// Exit 0 = listed, previewed or removed, 1 = something couldn't be removed, 2 = could not run.
using System.Globalization;
using System.Text.RegularExpressions;

namespace SfModCheck;

public static partial class KeptFilesCommand
{
    const int DefaultMax = 20;

    public static readonly string Usage =
        "usage: sf-mod-check kept-files [--remove unused|all [--yes]] [--max <n>]\n" +
        "  Lists what sf-mod-check keeps on your disk between runs, with each folder's size: the copies of Data folders'\n" +
        "  plugins (SFMODCHECK_MIRROR) and the Data folder each one copies, its caches, and temporary folders that stopped\n" +
        "  runs left behind. It doesn't list files that you asked for, such as a patch, a copy or a report. Don't save files of\n" +
        "  your own in the folders it lists: --yes removes a cache or a temporary folder whole, with anything else in it. A\n" +
        "  copy of a Data folder goes with every plugin file in it, one that you saved there too. Any other file of yours\n" +
        "  keeps the copy.\n" +
        "  --remove unused   show what is of no use any more: copies whose Data folder is gone, and temporary folders\n" +
        "                    that stopped runs left (a day old or more)\n" +
        "  --remove all      count every folder it finds, to clear sf-mod-check off this PC, and show as many as --max\n" +
        "                    allows; a later run makes again what it needs\n" +
        "  --yes             with --remove: remove all that it counts, shown or not. Without --yes nothing is removed\n" +
        $"  --max <n>         the most folders shown of each kind (default {DefaultMax}; 0 = all of them)\n" +
        "Exit 0 = done, 1 = something couldn't be removed, 2 = could not run (bad arguments).";

    public static readonly CommandSpec Spec = new("kept-files", "List or remove what sf-mod-check keeps on your disk.")
    {
        Help = "Lists the copies of Data folders' plugins, the caches and the leftover temporary folders that sf-mod-check keeps, with their sizes. " +
               "With --remove and --yes it removes them, a cache or a temporary folder whole, with anything else saved in it.",
        Options =
        [
            new("--remove", "Show what would be removed. Add --yes to remove it.", Accepts.Choice)
            {
                What = "unused or all", Example = "unused",
                Choices =
                [
                    new("unused", "Copies whose Data folder is gone, and temporary folders that stopped runs left."),
                    new("all", "Every copy, cache and leftover temporary folder that kept-files finds."),
                ],
            },
            new("--yes", "Remove what --remove names. Without it, nothing is removed.", Accepts.Switch) { Needs = ["--remove"] },
            new("--max", "The most folders shown of each kind. 0 shows all of them. The counts are always complete.", Accepts.Integer)
                { What = "a number", Example = "50", Minimum = 0, Default = DefaultMax.ToString(CultureInfo.InvariantCulture) },
        ],
        Returns = [new(OutputKind.Text, "stdout")],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The folders were listed or removed."),
            new(1, ExitResult.Attention, "Something couldn't be removed."),
            new(2, ExitResult.Failed, "It could not run."),
        ],
    };

    internal enum Kind { Copy, Cache, Leftover }

    /// <summary>One folder sf-mod-check made.</summary>
    /// <param name="Note">what it is, and for a copy, its Data folder and whether that is still there</param>
    /// <param name="Unused">it is of no use any more</param>
    internal sealed record Kept(Kind Kind, string Path, long Bytes, string Note, bool Unused);

    /// <summary>The caches folder's list of the mirror folders used so far, one path on each line. SFMODCHECK_MIRROR may name
    /// another folder by now, or none.</summary>
    static string MirrorList => Path.Combine(LearnedCache.Root, "mirror-folders.txt");

    /// <summary>Notes a mirror folder that a run used, so that this command finds it when the variable no longer names it.</summary>
    internal static void NoteMirror(string root)
    {
        try
        {
            if (Mirrors().Contains(root, DataFolder.PathCase)) return;
            Directory.CreateDirectory(LearnedCache.Root);
            File.AppendAllText(MirrorList, root + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"mirror: couldn't note {root} in {MirrorList}: {e.Message}"); }
    }

    static string[] Mirrors() => File.Exists(MirrorList) ? File.ReadAllLines(MirrorList) : [];

    public static int Run(string[] a, string version)
    {
        string? remove = null;
        bool yes = false;
        int max = DefaultMax;
        var reader = new OptionReader(Spec);
        reader.Value("--remove", v => { remove = v; return v is "unused" or "all" ? null : new($"--remove takes unused or all, not {SafeText.OneLine(v)}"); });
        reader.Switch("--yes", () => yes = true);
        reader.Value("--max", v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out max) ? null : new($"--max needs a whole number, 0 or more, not {SafeText.OneLine(v)}"));
        reader.Argument(v => new($"kept-files takes no argument, and got {SafeText.OneLine(v)}. To name what to remove, use --remove unused or --remove all"));
        var problem = reader.Read(a, out var help);
        if (help) { Console.WriteLine(Usage); return 0; }
        if (problem == null && yes && remove == null) problem = new("--yes goes with --remove unused or --remove all");
        if (problem != null)
        {
            problem.Print(Usage);
            Console.WriteLine("RESULT: CANNOT LIST (bad arguments; see the message above)");
            return 2;
        }
        try { return Run(remove, yes, max == 0 ? int.MaxValue : max, version); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"RESULT: CANNOT LIST ({SafeText.OneLine(e.Message)})");
            return 2;
        }
    }

    static int Run(string? remove, bool yes, int max, string version)
    {
        Console.WriteLine($"sf-mod-check {version} kept-files");
        var roots = Mirrors().Append(DataFolder.MirrorRoot).OfType<string>().Where(r => r.Length > 0).Distinct(DataFolder.PathCase).ToList();
        var all = roots.SelectMany(Copies).Concat(Caches()).Concat(Leftovers()).ToList();
        var chosen = remove == "unused" ? all.Where(k => k.Unused).ToList() : all;
        foreach (var (kind, title) in new[]
                 {
                     (Kind.Copy, "Copies of Data folders' plugins (SFMODCHECK_MIRROR)"),
                     (Kind.Cache, "Caches"),
                     (Kind.Leftover, "Temporary folders that stopped runs left"),
                 })
        {
            var these = chosen.Where(k => k.Kind == kind).OrderByDescending(k => k.Unused).ThenByDescending(k => k.Bytes).ToList();
            Console.WriteLine($"{title}: {(these.Count == 0 ? "none" : Total(these))}");
            foreach (var k in these.Take(max)) Console.WriteLine($"  {SafeText.OneLine(k.Path)}  {DataMirror.Size(k.Bytes)}, {SafeText.OneLine(k.Note)}");
            if (these.Count > max) Console.WriteLine($"  ... and {these.Count - max} more (--max 0 shows all of them)");
        }
        if (remove == null)
        {
            var unused = all.Where(k => k.Unused).ToList();
            if (unused.Count > 0) Console.WriteLine($"{Total(unused)} of no use any more: sf-mod-check kept-files --remove unused");
            Console.WriteLine($"RESULT: LISTED {Total(all)}, {unused.Count} of no use any more (nothing was changed)");
            return 0;
        }
        if (!yes)
        {
            if (chosen.Count > 0) Console.WriteLine($"To remove {(chosen.Count == 1 ? "it" : "them")}: sf-mod-check kept-files --remove {remove} --yes");
            Console.WriteLine($"RESULT: PREVIEW ({Total(chosen)} would be removed; nothing was removed)");
            return 0;
        }
        var removed = new List<Kept>();
        foreach (var k in chosen)
            if ((k.Kind == Kind.Copy ? RemoveCopy(k.Path) : RemoveFolder(k.Path)) is { } why) Console.WriteLine($"not removed: {SafeText.OneLine(k.Path)}: {SafeText.OneLine(why)}");
            else removed.Add(k);
        if (remove == "all") RemoveMirrorList(roots);
        var left = chosen.Count - removed.Count;
        Console.WriteLine($"RESULT: REMOVED {Total(removed)}{(left > 0 ? $"; {left} couldn't be removed (see above)" : "")}");
        return left > 0 ? 1 : 0;
    }

    static string Total(List<Kept> l) => $"{l.Count} folder{(l.Count == 1 ? "" : "s")}, {DataMirror.Size(l.Sum(k => k.Bytes))}";

    static long SizeOf(string dir) =>
        new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => f.Length);

    /// <summary>The folders at the top of dir, without links: what a link leads to isn't sf-mod-check's.</summary>
    static IEnumerable<DirectoryInfo> Folders(string dir) =>
        Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }) : [];

    /// <summary>What RemoveCopy renames a copy to before it deletes the files.</summary>
    const string Removing = ".removing";

    /// <summary>The copies in a mirror folder: the folders whose source.txt gives their own name.</summary>
    static IEnumerable<Kept> Copies(string root)
    {
        foreach (var d in Folders(root))
        {
            string source;
            try { source = File.ReadAllText(Path.Combine(d.FullName, DataMirror.SourceName)).Trim(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            var name = d.Name.EndsWith(Removing, StringComparison.Ordinal) ? d.Name[..^Removing.Length] : d.Name;
            if (!Path.IsPathFullyQualified(source) || DataMirror.SubfolderName(source) != name) continue;
            var gone = Gone(source, out var unknown);
            yield return new(Kind.Copy, d.FullName, SizeOf(d.FullName), $"{(gone ? "its Data folder is gone" : unknown == null ? "copy of" : unknown)}: {source}", gone);
        }
    }

    /// <summary>True when the folder isn't there any more. A drive that isn't connected or a folder this account can't read
    /// is not gone: unknown then says so.</summary>
    internal static bool Gone(string folder, out string? unknown)
    {
        unknown = null;
        if (Directory.Exists(folder)) return false;
        var root = Path.GetPathRoot(folder);
        if (!Directory.Exists(root)) { unknown = $"can't tell whether its Data folder is still there ({root} can't be reached)"; return false; }
        try { File.GetAttributes(folder); return true; }   // a file has its name now
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unknown = "can't tell whether its Data folder is still there (this account can't look)"; return false; }
    }

    static IEnumerable<Kept> Caches() =>
        new (string Path, string Note)[]
        {
            (EditorIds.CacheDir, "the masters' EditorIDs"),
            (LearnedCache.SceneDir, "the official scenes that the scene rule skips"),
            (VanillaIndex.CacheDir, "the file names in the game's archives"),
            (ReleaseLint.SourcesDir, "the game's script sources, for release's script check"),
        }
        .Where(c => Directory.Exists(c.Path)).Select(c => new Kept(Kind.Cache, c.Path, SizeOf(c.Path), c.Note, false));

    /// <summary>The temporary folders of stopped runs. A running one's folder is younger than a day.</summary>
    static IEnumerable<Kept> Leftovers() =>
        Folders(Path.GetTempPath()).Where(d => (WorkFolders.IsName(d.Name) || TempCopy().IsMatch(d.Name)) && DateTime.UtcNow - d.LastWriteTimeUtc > TimeSpan.FromDays(1))
            .Select(d => new Kept(Kind.Leftover, d.FullName, SizeOf(d.FullName), $"last used {d.LastWriteTimeUtc:yyyy-MM-dd}", true));

    /// <summary>The folder PluginEdit.WriteTemp makes for a copy of a plugin: the plugin's name, .tmp- and 12 hex digits.</summary>
    [GeneratedRegex(@"^.+\.es[mpl]\.tmp-[0-9a-f]{12}$")]
    private static partial Regex TempCopy();

    /// <summary>Removes one copy, or says why not. The rename comes first: Windows refuses it while a run has a file of the
    /// copy open, so a copy in use stays whole. A copy that holds a file DataMirror doesn't write is left as it is.</summary>
    static string? RemoveCopy(string folder)
    {
        try
        {
            if (DataMirror.TryLock(folder) is not { } held) return "another sf-mod-check run is using it";
            held.Dispose();
            if (Directory.EnumerateFileSystemEntries(folder).Select(f => Path.GetFileName(f)!).FirstOrDefault(n => !DataMirror.IsOwn(n)) is { } other)
                return $"it also holds {other}, which sf-mod-check didn't put there";
            var aside = folder;
            if (!folder.EndsWith(Removing, StringComparison.Ordinal)) Directory.Move(folder, aside = folder + Removing);
            // source.txt goes last: with it, a later run still knows a half-removed copy
            foreach (var f in Directory.GetFiles(aside).OrderBy(f => Path.GetFileName(f) == DataMirror.SourceName)) File.Delete(f);
            Directory.Delete(aside);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }

    static string? RemoveFolder(string folder)
    {
        try { Directory.Delete(folder, recursive: true); return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }

    /// <summary>Deletes the list of mirror folders when no copy is left in them, and the caches folder when it is empty.</summary>
    static void RemoveMirrorList(List<string> roots)
    {
        try
        {
            if (roots.SelectMany(Copies).Any()) return;
            File.Delete(MirrorList);
            if (Directory.Exists(LearnedCache.Root) && !Directory.EnumerateFileSystemEntries(LearnedCache.Root).Any()) Directory.Delete(LearnedCache.Root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"note: {SafeText.OneLine(MirrorList)} couldn't be deleted ({SafeText.OneLine(e.Message)})"); }
    }
}
