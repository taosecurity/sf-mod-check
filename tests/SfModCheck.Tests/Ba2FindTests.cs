// sf-mod-check 0.27.0: ba2 find (Ba2Find.cs; the 0.27.0 design notes, parts C and D). All plugins and archives are
// made up: two empty plugins (ModA.esm, ModB.esm, in that order) and small archives written here with the name-table
// writer the 0.6.0 tests use. No game files are needed.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

/// <summary>The two made-up plugins, built once; each test copies them into its own Data folder.</summary>
public sealed class Ba2FindPlugins : Sandbox
{
    public readonly string Folder;

    public Ba2FindPlugins()
    {
        Folder = Sub("plugins");
        var opts = new WriteOptions { GapCheck = false, FixEffects = false };
        foreach (var name in new[] { "ModA.esm", "ModB.esm" })
        {
            var m = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            m.MiscItems.AddNew(name[..4] + "_Misc");
            using var g = new GameData(Folder);
            PluginWriter.Write(m, Folder, g, opts);
        }
    }
}

public class Ba2FindTests(Ba2FindPlugins plugins) : IClassFixture<Ba2FindPlugins>
{
    /// <summary>One test's game: a Data folder with the two plugins and a Plugins.txt listing ModA then ModB.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data, Txt;

        public Game(Ba2FindPlugins p)
        {
            Data = Sub("Game\\Data");
            foreach (var f in Directory.GetFiles(p.Folder, "*.esm")) File.Copy(f, Path.Combine(Data, Path.GetFileName(f)));
            Txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(Txt, ["*ModA.esm", "*ModB.esm"]);
        }

        public void Archive(string name, string type, params string[] names) =>
            File.WriteAllBytes(Path.Combine(Data, name), AssetsTests.Ba2(type, names));

        public string Loose(string dir, string rel)
        {
            var p = Path.Combine(dir, rel.Replace('\\', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, [1, 2, 3]);
            return p;
        }

        public (int Code, string Out, string Err) Run(params string[] args) =>
            ExeTests.RunSplit(["ba2", "find", .. args, "--data", Data, "--plugins", Txt, "--quiet"]);
    }

    /// <summary>The holder lines printed under one name (the numbered lines after it), without their numbers.</summary>
    static List<string> Holders(string stdout, string name)
    {
        var lines = stdout.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var at = lines.IndexOf(name);
        Assert.True(at >= 0, $"{name} not listed:\n{stdout}");
        return lines.Skip(at + 1).TakeWhile(l => l.StartsWith("  ", StringComparison.Ordinal))
            .Select(l => l.Trim()[(l.Trim().IndexOf(". ", StringComparison.Ordinal) + 2)..]).ToList();
    }

    /// <summary>The holder lines, compared without regard to case: on Windows an exact name's loose path is printed in
    /// the pattern's case.</summary>
    static void Same(List<string> expected, List<string> actual) => Assert.Equal(expected, actual, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void A_bare_file_name_is_found_in_every_folder_of_archives_and_loose_files()
    {
        // 0.36.0: a name without a folder was looked up only at the top of Data, so a file in a folder was NOT FOUND
        using var g = new Game(plugins);
        g.Archive("ModA - Main.ba2", "GNRL", @"scripts\made\quest.pex", @"scripts\made\myquest.pex", @"scripts\quest.pex.bak\other.txt");
        var deep = g.Loose(g.Data, @"Scripts\Other\Quest.pex");
        g.Loose(g.Data, @"Scripts\Other\MyQuest.pex");
        var top = g.Loose(g.Data, "quest.pex");
        var (code, o, e) = g.Run("Quest.pex");
        Assert.True(code == 0, o + e);
        Same(["ModA - Main.ba2 (named after ModA.esm)   <- wins"], Holders(o, @"scripts\made\quest.pex"));
        Same([$"loose: {deep}   <- wins"], Holders(o, @"scripts\other\quest.pex"));
        Same([$"loose: {top}   <- wins"], Holders(o, "quest.pex"));
        Assert.DoesNotContain("myquest.pex", o);
        Assert.DoesNotContain("other.txt", o);
        Assert.Contains("RESULT: 3 files matched in 1 of 1 archive and 1 loose folder", o);
    }

    [Fact]
    public void A_bare_file_name_with_a_wildcard_matches_the_file_name_only()
    {
        using var g = new Game(plugins);
        g.Archive("ModA - Main.ba2", "GNRL", @"scripts\made\quest01.pex", @"scripts\made\myquest01.pex", @"scripts\quest\other.pex");
        g.Loose(g.Data, @"Scripts\Other\Quest02.pex");
        g.Loose(g.Data, @"Scripts\Other\MyQuest02.pex");
        var (code, o, e) = g.Run("quest*.pex");
        Assert.True(code == 0, o + e);
        Assert.Contains(@"scripts\made\quest01.pex", o);
        Assert.Contains(@"scripts\other\quest02.pex", o);
        Assert.DoesNotContain("myquest", o);
        Assert.DoesNotContain(@"scripts\quest\other.pex", o);
        Assert.Contains("RESULT: 2 files matched", o);
    }

    [Fact]
    public void A_bare_file_name_that_is_nowhere_is_exit_1()
    {
        using var g = new Game(plugins);
        g.Archive("ModA - Main.ba2", "GNRL", @"scripts\made\myquest.pex");
        g.Loose(g.Data, @"Scripts\Other\MyQuest.pex");
        var (code, o, e) = g.Run("quest.pex");
        Assert.True(code == 1, o + e);
        Assert.Contains("RESULT: NOT FOUND (no file matches quest.pex in 1 archive and 1 loose folder)", o);
    }

    [Fact]
    public void A_glob_finds_linked_loose_files_and_folders_but_not_a_link_back_up()
    {
        // code review 0.27.0 round 7: symlinked files and folders count for a glob, as they do for an exact name
        using var g = new Game(plugins);
        var elsewhere = Path.Combine(g.Dir, "Elsewhere");
        g.Loose(elsewhere, @"textures\x.dds");
        var target = g.Loose(elsewhere, "linked.nif");
        Directory.CreateDirectory(Path.Combine(g.Data, "meshes"));
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(g.Data, "textures"), Path.Combine(elsewhere, "textures"));
            File.CreateSymbolicLink(Path.Combine(g.Data, "meshes", "linked.nif"), target);
            Directory.CreateSymbolicLink(Path.Combine(g.Data, "meshes", "loop"), Path.Combine(g.Data, "meshes"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }   // Windows without the link privilege
        var (code, o, e2) = g.Run(@"textures\*.dds");
        Assert.True(code == 0, o + e2);
        Assert.Contains(@"textures\x.dds", o);
        (code, o, e2) = g.Run("*.dds");
        Assert.True(code == 0, o + e2);
        Assert.Contains(@"textures\x.dds", o);
        (code, o, e2) = g.Run(@"meshes\*.nif");
        Assert.True(code == 0, o + e2);
        Assert.Contains(@"meshes\linked.nif", o);
        Assert.DoesNotContain(@"meshes\loop\", o);
        Assert.Contains("RESULT: 1 file matched", o);
    }

    [Fact]
    public void The_result_line_says_a_plugin_was_left_out_only_for_a_plugin_that_did_not_load()
    {
        // code review 0.27.0 round 8: a problem about a plugin that still loads leaves none of its archives out
        Assert.Equal("", Ba2Find.ProblemSuffix([]));
        Assert.Equal("; 1 load-order problem", Ba2Find.ProblemSuffix(["Mod.esm: listed before its master Base.esm; the game would fail to load it, so it was analyzed after Base.esm"]));
        Assert.Equal("; 2 load-order problems, and 1 plugin that didn't load has its archives left out",
            Ba2Find.ProblemSuffix(["Gone.esm: listed but not found in Data", "MO2 mod X is enabled but has no folder in C:\\MO2\\mods; reinstall it in MO2 or disable it"]));
        Assert.Equal("; 2 load-order problems, and 2 plugins that didn't load have their archives left out",
            Ba2Find.ProblemSuffix(["A.esm: master Gone.esm is missing or inactive, plugin skipped", "B.esm: cannot be read (IOException), plugin skipped; run sf-mod-check check on it for details"]));
    }

    [Fact]
    public void A_glob_leaves_out_a_linked_file_whose_target_is_gone_and_a_loop_through_an_outside_folder()
    {
        // code review 0.27.0 round 8: a link to nothing isn't a loose copy, and a link back up from a folder reached
        // through a link isn't walked again
        using var g = new Game(plugins);
        var outside = Path.Combine(g.Dir, "Outside");
        var x = Path.Combine(outside, "X");
        g.Loose(x, "foo.nif");
        var gone = g.Loose(outside, "gone.nif");
        Directory.CreateDirectory(Path.Combine(g.Data, "meshes"));
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(g.Data, "meshes", "m"), x);
            Directory.CreateSymbolicLink(Path.Combine(x, "up"), outside);
            Directory.CreateSymbolicLink(Path.Combine(x, "self"), x);
            File.CreateSymbolicLink(Path.Combine(g.Data, "meshes", "dead.nif"), gone);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }   // Windows without the link privilege
        File.Delete(gone);
        var (code, o, e2) = g.Run(@"meshes\*.nif", "--max", "0");
        Assert.True(code == 0, o + e2);
        Assert.Contains(@"meshes\m\foo.nif", o);
        Assert.DoesNotContain(@"meshes\dead.nif", o);
        Assert.DoesNotContain(@"meshes\m\up\", o);
        Assert.DoesNotContain(@"meshes\m\self\", o);
        Assert.Contains("RESULT: 1 file matched", o);
    }

    [Fact]
    public void The_archive_order_holds_texture_archives_and_leaves_the_general_order_alone()
    {
        // 0.27.0 changed AssetIndex to keep one GNRL-plus-DX10 order; the sound-bank order (GNRL only) must not change
        using var s = new Sandbox();
        var data = s.Sub("Data");
        foreach (var a in new[] { "Made - Sounds01.ba2", "Made - Textures.ba2", "MadeMod - Main.ba2", "MadeMod - Textures.ba2" })
            File.WriteAllBytes(Path.Combine(data, a), AssetsTests.Ba2(a.Contains("Textures") ? "DX10" : "GNRL", @"x\a.dds"));
        var ini = Path.Combine(s.Dir, "Made.ini");
        File.WriteAllText(ini, "[Archive]\nsResourceStartUpArchiveList=Made - Textures.ba2, Made - Sounds01.ba2\n");
        foreach (var names in new[] { true, false })
        {
            var index = AssetIndex.Build(["MadeMod.esm"], [data], [ini], "en", names);
            Assert.Equal(["Made - Textures.ba2", "Made - Sounds01.ba2", "MadeMod - Main.ba2", "MadeMod - Textures.ba2"],
                index.ArchivesInLoadOrder().Select(x => Path.GetFileName(x.Path)));
            Assert.Equal(["DX10", "GNRL", "GNRL", "DX10"], index.ArchivesInLoadOrder().Select(x => x.Type));
            Assert.Equal(["Made - Sounds01.ba2", "MadeMod - Main.ba2"], index.GeneralArchivesInLoadOrder().Select(Path.GetFileName));
        }
    }
}
