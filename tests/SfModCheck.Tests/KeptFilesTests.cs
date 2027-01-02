// kept-files (0.40.0; KeptFilesCommand.cs): lists what sf-mod-check keeps on disk and removes it, on made-up folders.
using System.Diagnostics;
using Xunit;

namespace SfModCheck.Tests;

public class KeptFilesTests
{
    /// <summary>A mirror folder, a caches folder and a temp folder of the test's own, and the built program run on them.</summary>
    sealed class Place : Sandbox
    {
        public string Mirror => Sub("Mirror");
        public string Cache => Sub("Cache");
        public string Temp => Sub("Temp");

        public (int Code, string Out) Run(params string[] args) => RunWith(Mirror, args);

        public (int Code, string Out) RunWith(string? mirror, params string[] args)
        {
            var (code, stdout, stderr) = ExeTests.RunSplit(env =>
            {
                env["SFMODCHECK_CACHE_DIR"] = Cache;
                if (mirror != null) env["SFMODCHECK_MIRROR"] = mirror;
                foreach (var v in new[] { "TEMP", "TMP", "TMPDIR" }) env[v] = Temp;
            }, ["kept-files", .. args]);
            return (code, stdout + stderr);
        }

        /// <summary>A copy that the real sync made of a Data folder with one plugin.</summary>
        public string Copy(string data, string mirror)
        {
            File.WriteAllText(Path.Combine(Sub(data), data + ".esm"), "a plugin");
            return DataMirror.Sync(Sub(data), mirror, quiet: true, new MirrorSettings { Err = new StringWriter() }).Folder;
        }

        public string TempFolder(string name, int daysOld)
        {
            var d = Path.Combine(Temp, name);
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "x.esm"), "left");
            Directory.SetLastWriteTimeUtc(d, DateTime.UtcNow.AddDays(-daysOld));
            return d;
        }
    }

    static string Leftover => OperatingSystem.IsWindows() ? "sf-mod-check-edit-abcd1234.x0z" : "sf-mod-check-edit-aB3dEf";

    [Fact]
    public void It_lists_copies_caches_and_leftovers_and_changes_nothing()
    {
        using var p = new Place();
        var here = p.Copy("Here", p.Mirror);
        var gone = p.Copy("Gone", p.Mirror);
        Directory.Delete(p.Sub("Gone"), true);
        Directory.CreateDirectory(Path.Combine(p.Cache, "edid-cache"));
        File.WriteAllText(Path.Combine(p.Cache, "edid-cache", "a.txt"), "12345");
        var left = p.TempFolder(Leftover, 3);
        var (code, text) = p.Run();
        Assert.Equal(0, code);
        Assert.Contains($"{here}  ", text);
        Assert.Contains($"copy of: {p.Sub("Here")}", text);
        Assert.Contains("its Data folder is gone: " + Path.Combine(p.Dir, "Gone"), text);
        Assert.Contains(Path.Combine(p.Cache, "edid-cache") + "  5 bytes, the masters' EditorIDs", text);
        Assert.Contains(left + "  4 bytes, last used ", text);
        Assert.StartsWith("RESULT: LISTED 4 folders, ", ExeTests.ResultLine(text));
        Assert.EndsWith(", 2 of no use any more (nothing was changed)", ExeTests.ResultLine(text));
        Assert.True(Directory.Exists(gone) && Directory.Exists(left));
    }

    [Fact]
    public void Remove_shows_first_and_removes_only_with_yes()
    {
        using var p = new Place();
        var here = p.Copy("Here", p.Mirror);
        var gone = p.Copy("Gone", p.Mirror);
        Directory.Delete(Path.Combine(p.Dir, "Gone"), true);
        var left = p.TempFolder(Leftover, 3);
        var (code, text) = p.Run("--remove", "unused");
        Assert.Equal(0, code);
        Assert.StartsWith("RESULT: PREVIEW (2 folders, ", ExeTests.ResultLine(text));
        var total = System.Text.RegularExpressions.Regex.Match(ExeTests.ResultLine(text), @"\((.*) would be removed; nothing was removed\)").Groups[1].Value;
        Assert.DoesNotContain(here, text);
        Assert.True(Directory.Exists(gone) && Directory.Exists(left));

        (code, text) = p.Run("--remove", "unused", "--yes");
        Assert.Equal(0, code);
        Assert.Equal($"RESULT: REMOVED {total}", ExeTests.ResultLine(text));
        Assert.False(Directory.Exists(gone) || Directory.Exists(left));
        Assert.True(File.Exists(Path.Combine(here, "Here.esm")));
        Assert.True(File.Exists(Path.Combine(p.Dir, "Here", "Here.esm")));
    }

    /// <summary>Every name that the code gives a work folder is found, also one of two words (spec-check, seen on a real PC), and no other.</summary>
    [Fact]
    public void Every_work_folder_is_found_and_no_other_name()
    {
        using var p = new Place();
        var end = Leftover["sf-mod-check-edit-".Length..];
        foreach (var word in WorkFolders.Words) p.TempFolder(WorkFolders.Front(word) + end, 3);
        string[] others = ["sf-mod-check-mywork-" + end, "sf-mod-check-spec-" + end, "sf-mod-check-patch-output", "sf-mod-check-patch-notes-" + end,
            .. OperatingSystem.IsWindows() ? new[] { "sf-mod-check-patch-261227", "sf-mod-check-patch-Merged" } : []];
        foreach (var name in others) p.TempFolder(name, 3);
        var (code, text) = p.Run("--remove", "unused", "--yes");
        Assert.Equal(0, code);
        Assert.Contains(WorkFolders.Front("spec-check") + end, text);
        Assert.StartsWith($"RESULT: REMOVED {WorkFolders.Words.Length} folders, ", ExeTests.ResultLine(text));
        Assert.Equal(others.Order(StringComparer.Ordinal), Directory.GetDirectories(p.Temp).Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal));

        // off Windows the system can give six small letters, which IsName leaves out on purpose
        string made;
        do Directory.Delete(made = WorkFolders.New("spec-check"));
        while (!OperatingSystem.IsWindows() && made[^6..].All(char.IsAsciiLetterLower));
        Assert.True(WorkFolders.IsName(Path.GetFileName(made)), made);
        Assert.Throws<ArgumentException>(() => WorkFolders.New("mywork"));
    }

    /// <summary>A work folder made past WorkFolders would be one that kept-files doesn't know.</summary>
    [Fact]
    public void Only_WorkFolders_names_a_work_folder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "WorkFolders.cs"))) dir = dir.Parent;
        var past = Directory.GetFiles(Path.Combine(dir!.FullName, "src"), "*.cs").Where(f => Path.GetFileName(f) != "WorkFolders.cs")
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"CreateTempSubdirectory|""sf-mod-check-[a-z{}-]*-""")).Select(Path.GetFileName);
        Assert.Empty(past);
    }

    /// <summary>A report folder, a folder of someone else's, a run's folder of the last day and a copy that also holds a file
    /// of the user's: none of them goes, whatever is asked.</summary>
    [Fact]
    public void Remove_all_leaves_what_isnt_its_own()
    {
        using var p = new Place();
        var copy = p.Copy("Here", p.Mirror);
        var mixed = p.Copy("Mixed", p.Mirror);
        File.WriteAllText(Path.Combine(mixed, "notes.txt"), "mine");
        var other = Directory.CreateDirectory(Path.Combine(p.Mirror, "0123456789ab")).FullName;
        File.WriteAllText(Path.Combine(other, "source.txt"), p.Dir);   // not the folder's own name
        var report = p.TempFolder("sf-mod-check-patch", 30);
        var named = p.TempFolder("sf-mod-check-patch-output", 30);
        var running = p.TempFolder(Leftover, 0);
        File.WriteAllText(Path.Combine(p.Cache, "mine.txt"), "mine");
        Directory.CreateDirectory(Path.Combine(p.Cache, "scene-quirks"));

        var (code, text) = p.Run("--remove", "all", "--yes");
        Assert.Equal(1, code);
        Assert.Contains($"not removed: {mixed}: it also holds notes.txt, which sf-mod-check didn't put there", text);
        Assert.StartsWith("RESULT: REMOVED 2 folders, ", ExeTests.ResultLine(text));
        Assert.False(Directory.Exists(copy) || Directory.Exists(Path.Combine(p.Cache, "scene-quirks")));
        Assert.All(new[] { Path.Combine(mixed, "Mixed.esm"), Path.Combine(mixed, "source.txt"), Path.Combine(other, "source.txt"), Path.Combine(p.Cache, "mine.txt") }, f => Assert.True(File.Exists(f), f));
        Assert.All(new[] { report, named, running }, d => Assert.True(Directory.Exists(d), d));
    }

    /// <summary>In a folder that goes, a link is removed and not what it leads to. A copy that was moved away, with a
    /// link left in its place, is not touched.</summary>
    [LinksFact]
    public void What_a_link_leads_to_stays()
    {
        using var p = new Place();
        var mine = Path.Combine(p.Sub("Mine"), "mine.txt");
        File.WriteAllText(mine, "mine");
        void Link(string at, string? to = null) => Assert.True(FollowUps091Tests.TryLink(at, to ?? p.Sub("Mine"), folder: true), at);
        var left = p.TempFolder(Leftover, 3);
        var cache = Directory.CreateDirectory(Path.Combine(p.Cache, "edid-cache")).FullName;
        var copy = p.Copy("Here", p.Mirror);
        Link(Path.Combine(cache, "link"));
        Link(Path.Combine(copy, "link"));
        Link(Path.Combine(left, "link"));
        Directory.SetLastWriteTimeUtc(left, DateTime.UtcNow.AddDays(-3));
        var (moved, to) = (p.Copy("Moved", p.Mirror), Path.Combine(p.Dir, "away"));
        Directory.Move(moved, to);
        Link(moved, to);

        var (code, text) = p.Run("--remove", "all", "--yes");
        Assert.Equal(1, code);
        Assert.Contains($"not removed: {copy}: it also holds link, which sf-mod-check didn't put there", text);
        // with a junction inside, Windows leaves the emptied folder itself for the next run
        Assert.False(File.Exists(Path.Combine(left, "x.esm")) || Directory.Exists(Path.Combine(cache, "link")) || Directory.Exists(Path.Combine(left, "link")), text);
        Assert.True(Directory.Exists(moved) && File.Exists(Path.Combine(to, "Moved.esm")), text);
        Assert.Equal("mine", File.ReadAllText(mine));
    }

    /// <summary>The help says what goes with a folder that is removed whole.</summary>
    [Fact]
    public void Help_says_that_a_cache_goes_whole()
    {
        using var p = new Place();
        var cache = Directory.CreateDirectory(Path.Combine(p.Cache, "edid-cache")).FullName;
        File.WriteAllText(Path.Combine(cache, "my patch.esm"), "mine");
        var copy = p.Copy("Here", p.Mirror);
        File.WriteAllText(Path.Combine(copy, "my patch.esm"), "mine");
        Assert.Equal(0, p.Run("--remove", "all", "--yes").Code);
        Assert.False(Directory.Exists(cache));
        Assert.False(Directory.Exists(copy));
        var help = string.Join(' ', p.Run("--help").Out.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("--yes removes a cache or a temporary folder whole, with anything else in it", help);
        Assert.Contains("A copy of a Data folder goes with every plugin file in it, one that you saved there too. Any other file of yours keeps the copy.", help);
        Assert.DoesNotContain("never", help);
    }

    [Fact]
    public void A_copy_that_a_run_is_updating_stays()
    {
        using var p = new Place();
        var copy = p.Copy("Here", p.Mirror);
        using (DataMirror.TryLock(copy))
        {
            var (code, text) = p.Run("--remove", "all", "--yes");
            Assert.Equal(1, code);
            Assert.Contains($"not removed: {copy}: another sf-mod-check run is using it", text);
        }
        Assert.True(File.Exists(Path.Combine(copy, "Here.esm")));
    }

    [WindowsFact("Windows refuses to rename a folder with an open file")]
    public void A_copy_that_a_run_is_reading_stays_whole()
    {
        using var p = new Place();
        var copy = p.Copy("Here", p.Mirror);
        using (File.OpenRead(Path.Combine(copy, "Here.esm")))
            Assert.Equal(1, p.Run("--remove", "all", "--yes").Code);
        Assert.Equal([".sync.lock", "Here.esm", "source.txt"], Directory.GetFiles(copy).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
    }

    /// <summary>A run notes its mirror folder in the caches folder, so the folder is found when the variable is gone.</summary>
    [Fact]
    public void A_mirror_folder_that_the_variable_no_longer_names_is_found()
    {
        using var p = new Place();
        LearnedCache.Root = p.Cache;
        File.WriteAllText(Path.Combine(p.Sub("Here"), "Here.esm"), "a plugin");
        try
        {
            DataFolder.Reset(p.Mirror, quiet: true);
            DataFolder.Plugins(p.Sub("Here"));
            DataFolder.Reset(p.Mirror, quiet: true);
            DataFolder.Plugins(p.Sub("Here"));
        }
        finally { DataFolder.Reset(); }
        Assert.Equal([p.Mirror], File.ReadAllLines(Path.Combine(p.Cache, "mirror-folders.txt")));
        Assert.StartsWith("RESULT: LISTED 1 folder, ", ExeTests.ResultLine(p.RunWith(null).Out));
        Assert.Equal(0, p.RunWith(null, "--remove", "all", "--yes").Code);
        Assert.Empty(Directory.GetDirectories(p.Mirror));
        Assert.False(Directory.Exists(p.Cache) && File.Exists(Path.Combine(p.Cache, "mirror-folders.txt")));
    }

    [Fact]
    public void A_drive_that_isnt_there_is_not_a_folder_that_is_gone()
    {
        using var s = new Sandbox();
        Assert.True(KeptFilesCommand.Gone(Path.Combine(s.Dir, "gone", "Data"), out var unknown));
        Assert.Null(unknown);
        if (!OperatingSystem.IsWindows()) return;
        var free = "ZYXWVUTSRQPONM".First(c => !Directory.Exists(c + @":\"));
        Assert.False(KeptFilesCommand.Gone(free + @":\Starfield\Data", out unknown));
        Assert.Contains("can't be reached", unknown);
    }

    [Theory]
    [InlineData("--yes goes with --remove unused or --remove all", "--yes")]
    [InlineData("--remove takes unused or all, not everything", "--remove", "everything")]
    [InlineData("kept-files takes no argument, and got all", "all")]
    [InlineData("--max needs a whole number, 0 or more, not -1", "--max", "-1")]
    public void A_wrong_argument_is_refused(string message, params string[] args)
    {
        using var p = new Place();
        var (code, text) = p.Run(args);
        Assert.Equal(2, code);
        Assert.Contains(message, text);
        Assert.Equal("RESULT: CANNOT LIST (bad arguments; see the message above)", ExeTests.ResultLine(text));
    }
}
