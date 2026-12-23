// sf-mod-check 0.36.1: the PC game doesn't load an Xbox or PlayStation archive ("MyMod - Main_xbox.ba2"), so a file
// that only such an archive holds is missing on PC. All plugins and archives are made up.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class ConsoleArchiveTests(Ba2FindPlugins plugins) : IClassFixture<Ba2FindPlugins>
{
    const string Nif = @"meshes\catest\thing.nif", Dds = @"textures\catest\thing.dds";

    static void Put(string dir, string archive, string type, params string[] names) =>
        File.WriteAllBytes(Path.Combine(dir, archive), AssetsTests.Ba2(type, names));

    /// <summary>A misc item with a model, and a lens flare with a texture.</summary>
    static void Uses(StarfieldMod mod, MiscItem misc)
    {
        misc.Model = new Model { File = @"CaTest\Thing.nif" };
        mod.LensFlares.Add(new LensFlare(mod) { EditorID = "Ca_Flare", Sprites = [new LensFlareSprite { Texture = @"CaTest\Thing.dds" }] });
    }

    [Theory]
    [InlineData("CaTest - Main_xbox.ba2", true)]
    [InlineData("CaTest - Textures01_XBOX.ba2", true)]
    [InlineData("CaTest - Main_ps.ba2", true)]
    [InlineData("CaTest - Textures_ps5.ba2", true)]
    [InlineData("CaTest - Voices_en_xbox.ba2", true)]
    [InlineData("CaTest - Main.ba2", false)]
    [InlineData("CaTest - Main01.ba2", false)]
    [InlineData("CaTest - Voices_en.ba2", false)]
    [InlineData("CaTest_xbox - Main.ba2", false)]   // the plugin's own name ends in _xbox
    public void A_console_archive_is_known_by_the_end_of_its_name(string name, bool console) =>
        Assert.Equal(console, AssetIndex.ConsoleArchive(name));

    [Theory]
    [InlineData("_xbox", true)]
    [InlineData("_ps", true)]
    [InlineData("_ps5", true)]
    [InlineData("", false)]
    public void Check_warns_about_a_model_and_a_texture_that_only_a_console_archive_holds(string suffix, bool missing)
    {
        using var w = new World();
        var p = w.Build("catest", m => Uses(m, m.MiscItems.First()));
        Put(w.Dir, "catest - Main.ba2", "GNRL", @"scripts\catest\other.pex");
        // the ordinary case beside it: the PC archives hold the files too
        Put(w.Dir, $"catest - {(suffix == "" ? "Main01" : "Main" + suffix)}.ba2", "GNRL", Nif);
        Put(w.Dir, $"catest - Textures{suffix}.ba2", "DX10", Dds);
        var r = w.Check(p);
        if (!missing) { Found(r); return; }
        Expect.Finding(r, "WARNING", "assets", $"model {Nif} is in no loose file or loaded archive (only in catest - Main{suffix}.ba2, which the PC game doesn't load); used by");
        Expect.Finding(r, "WARNING", "assets", Dds);
        Put(w.Dir, "catest - Main.ba2", "GNRL", Nif);
        Put(w.Dir, "catest - Textures.ba2", "DX10", Dds);
        Found(w.Check(p));

        // the made-up model isn't a real .nif, which is a warning of its own
        static void Found(Result r) => Assert.DoesNotContain(r.Findings, f => f.Check == "assets" && !f.Text.Contains("it doesn't start with a Gamebryo header"));
    }

    [Fact]
    public void Release_warns_about_a_model_and_a_texture_that_only_the_xbox_archives_hold()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        ReleaseNeedsTests.Write(data, "Starfield.esm", (_, _) => { });
        List<ReleaseFinding> Run(string name, bool alsoOnPc)
        {
            var pkg = s.Sub(name);
            ReleaseNeedsTests.Write(pkg, name + ".esm", Uses);
            Put(pkg, name + " - Main.ba2", "GNRL", alsoOnPc ? [@"scripts\catest\other.pex", Nif] : [@"scripts\catest\other.pex"]);
            Put(pkg, name + " - Main_xbox.ba2", "GNRL", @"scripts\catest\other.pex", Nif);
            if (alsoOnPc) Put(pkg, name + " - Textures.ba2", "DX10", Dds);
            Put(pkg, name + " - Textures_xbox.ba2", "DX10", Dds);
            return ReleaseNeeds.Run(ReleaseNeedsTests.Context(s, pkg, data)).ToList();
        }
        var f = Run("CaXbox", alsoOnPc: false);
        Assert.Contains(f, x => x.Level == Level.Warning && x.Rule == "model-missing" && x.Text.Contains($"{Nif}, which is in none of CaXbox-0.1.0.zip's loose files or PC archives (only in CaXbox - Main_xbox.ba2, which the PC game doesn't load), a"));
        Assert.Contains(f, x => x.Level == Level.Warning && x.Rule == "texture-missing" && x.Text.Contains(Dds) && x.Text.Contains("(only in CaXbox - Textures_xbox.ba2, which the PC game doesn't load)"));
        f = Run("CaBoth", alsoOnPc: true);
        Assert.DoesNotContain(f, x => x.Rule is "model-missing" or "texture-missing");
    }

    [Fact]
    public void Release_doesnt_take_a_masters_console_archive_or_give_one_to_dmmdeps()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        ReleaseNeedsTests.Write(data, "Starfield.esm", (_, _) => { });
        var masters = s.Sub("masters");
        File.WriteAllText(Path.Combine(masters, "Other.esm"), "not read");
        Put(masters, "Other - Main_xbox.ba2", "GNRL", Nif);
        Put(masters, "Other - Textures.ba2", "DX10", Dds);
        var pkg = s.Sub("CaMaster");
        ReleaseNeedsTests.Write(pkg, "CaMaster.esm", Uses);
        // texture archives: their files are staged by name only, so a made-up one needs no contents
        Put(pkg, "CaMaster - Textures.ba2", "DX10", @"textures\catest\pc.dds");
        Put(pkg, "CaMaster - Textures_xbox.ba2", "DX10", @"textures\catest\pc.dds", @"textures\catest\xbox.dds");
        var c = ReleaseNeedsTests.Context(s, pkg, data, o => o.MastersDirs.Add(masters));
        var f = ReleaseNeeds.Run(c).ToList();
        Assert.Contains(f, x => x.Rule == "model-missing" && x.Text.Contains(Nif) && x.Text.Contains("(only in Other - Main_xbox.ba2, which the PC game doesn't load)"));
        Assert.DoesNotContain(f, x => x.Rule == "texture-missing");
        Assert.Equal([@"textures\catest\pc.dds"], ReleaseNeeds.Stage(c.Packages[0], Path.Combine(s.Dir, "scratch"), []));
    }

    [Fact]
    public void Conflicts_reports_name_the_console_archive_that_holds_a_missing_file()
    {
        using var s = new Sandbox();
        var data = s.Sub("Game\\Data");
        ReleaseNeedsTests.Write(data, "Starfield.esm", (_, _) => { });
        ReleaseNeedsTests.Write(data, "CaConf.esm", Uses);
        Put(data, "CaConf - Main_xbox.ba2", "GNRL", Nif);
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*CaConf.esm"]);
        var o = Path.Combine(s.Dir, "out");
        var (code, stdout, stderr) = ExeTests.RunSplit(["conflict", "--data", data, "--plugins", txt, "--out", o, "--quiet"]);
        Assert.True(code == 0, stdout + stderr);
        var md = File.ReadAllText(Path.Combine(o, "report.md"));
        Assert.Contains(md.Split('\n'), l => l.Contains($"`{Nif}` (only in CaConf - Main\\_xbox.ba2, which the PC game doesn't load) |"));
        Assert.Contains(md.Split('\n'), l => l.Contains($"`{Dds}` |"));   // in no archive at all: no such words
        Assert.Contains($"<code>{Nif}</code> (only in CaConf - Main_xbox.ba2, which the PC game doesn", File.ReadAllText(Path.Combine(o, "report.html")));
    }

    [Fact]
    public void Dmmdeps_messages_name_the_console_archive_that_holds_the_file()
    {
        string? Only(string p) => p == Nif ? AssetIndex.ConsoleOnly(["My - Main_xbox.ba2", "My - Main_ps.ba2"]) : null;
        var none = new Dictionary<string, HashSet<string>>();
        List<ReleaseFinding> Map(string file) => ReleaseNeeds.MapLists("My.zip", [], [("My.esm", [file], [], [file])], [], none, null, Only);
        var f = Map(Nif);
        Assert.True(f.Count == 2 && f.All(x => x.Text.Contains(" (only in My - Main_xbox.ba2 and My - Main_ps.ba2, which the PC game doesn't load): add")), ReleaseNeedsTests.List(f));
        Assert.DoesNotContain(Map(@"meshes\catest\nowhere.nif"), x => x.Text.Contains("only in"));
    }

    [Fact]
    public void Ba2_find_never_names_a_console_archive_as_the_winner_unless_an_ini_lists_it()
    {
        using var s = new Sandbox();
        var data = s.Sub("Game\\Data");
        foreach (var p in Directory.GetFiles(plugins.Folder, "*.esm")) File.Copy(p, Path.Combine(data, Path.GetFileName(p)));
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*ModA.esm", "*ModB.esm"]);
        (int Code, string Out, string Err) Find(string name, params string[] more) =>
            ExeTests.RunSplit(["ba2", "find", name, .. more, "--data", data, "--plugins", txt, "--quiet"]);
        Put(data, "ModA - Main.ba2", "GNRL", @"meshes\both.nif");
        Put(data, "ModA - Main_xbox.ba2", "GNRL", @"meshes\both.nif", Nif);
        Put(data, "ModA - Textures_xbox.ba2", "DX10", Dds);
        foreach (var only in new[] { Nif, Dds })
        {
            var (code, o, e) = Find(only);
            Assert.True(code == 1 && o.Contains("RESULT: NOT FOUND"), o + e);
            Assert.Contains($"note: 1 matching file is only in ModA - {(only == Nif ? "Main" : "Textures")}_xbox.ba2, which the PC game doesn't load", o);
        }
        var both = Find(@"meshes\both.nif");
        Assert.True(both.Code == 0, both.Out + both.Err);
        Assert.Contains("ModA - Main.ba2 (named after ModA.esm)   <- wins", both.Out);
        Assert.DoesNotContain("_xbox", both.Out);
        var j = Find(@"meshes\both.nif", "--json");
        Assert.Equal(["ModA - Main_xbox.ba2", "ModA - Textures_xbox.ba2"], JsonDocument.Parse(j.Out).RootElement.GetProperty("skipped").EnumerateArray()
            .Where(x => x.GetProperty("why").GetString() == "an Xbox or PlayStation archive, which the PC game doesn't load").Select(x => x.GetProperty("archive").GetString()));
        // an INI that lists the archive loads it on purpose
        var ini = Path.Combine(s.Dir, "Listed.ini");
        File.WriteAllText(ini, "[Archive]\nsResourceArchiveList2=ModA - Main_xbox.ba2\n");
        var listed = Find(Nif, "--ini", ini);
        Assert.True(listed.Code == 0 && listed.Out.Contains("ModA - Main_xbox.ba2 (listed in Listed.ini"), listed.Out + listed.Err);
    }
}
