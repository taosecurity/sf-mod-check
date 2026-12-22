// sf-mod-check 0.36.0: leftovers from the 0.31.1 relay baton's "For the review" list (Round 5). Made-up plugins only.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class Leftovers0360Tests
{
    // code review round 2: `text --out` without a value suggested conflict's report folder
    [Fact]
    public void Text_out_without_a_value_suggests_a_file()
    {
        var (code, _, e) = ExeTests.RunSplit("text", "MyMod.esm", "--out");
        Assert.Equal(2, code);
        Assert.Contains("--out mod-text.txt", e);
    }

    /// <summary>A Data folder with one plugin, a Plugins.txt that lists it, and the command line that reads them.</summary>
    static string[] Command(Sandbox s, string command)
    {
        var data = s.Sub("Data");
        var p = Plugin.New("IniMod.esm", PluginStyle.Full, "test", "made-up plugin");
        p.Keywords.AddNew("INI_Keyword");
        using (var g = new GameData(data)) PluginWriter.Write(p, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*IniMod.esm"]);
        string[] order = ["--data", data, "--plugins", txt, "--quiet"];
        return command == "conflict" ? ["conflict", .. order, "--out", Path.Combine(s.Dir, "report")] : ["ba2", "find", "*.nif", .. order];
    }

    /// <summary>conflict and ba2 find stop at an --ini file that isn't there, as check does since 0.32.0; 0.35.1 skipped it
    /// with only a log line, so a mistyped name left out that INI's archives.</summary>
    [Theory]
    [InlineData("conflict", 0)]
    [InlineData("ba2 find", 1)]   // 1 = no file matched
    public void A_hand_given_ini_that_is_not_there_exits_2(string command, int codeWithRealIni)
    {
        using var s = new Sandbox();
        var args = Command(s, command);
        var missing = Path.Combine(s.Dir, "Missing.ini");
        var (code, stdout, stderr) = ExeTests.RunSplit([.. args, "--ini", missing]);
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains($"can't use --ini {missing}: no such file.", stderr);
        Assert.Contains("RESULT: CANNOT CHECK (the --ini file Missing.ini: no such file)", stdout);
        Assert.False(Directory.Exists(Path.Combine(s.Dir, "report")));

        (code, stdout, stderr) = ExeTests.RunSplit([.. args, "--ini", s.Sub("Folder.ini")]);
        Assert.Equal(2, code);
        Assert.Contains("that is a folder, not an INI file", stderr);

        var real = Path.Combine(s.Dir, "Real.ini");
        File.WriteAllLines(real, ["[Archive]", "bInvalidateOlderFiles=1"]);
        (code, stdout, stderr) = ExeTests.RunSplit([.. args, "--ini", real]);
        Assert.True(code == codeWithRealIni, stdout + stderr);
        Assert.DoesNotContain("--ini", stderr);
    }

    /// <summary>ba2 find never writes its log over an --ini file, as check and conflict don't since 0.31.1. The INI is a
    /// .txt here, because --log refuses every name that ends in .ini (the game's own INIs too).</summary>
    [Fact]
    public void Ba2_find_never_writes_the_log_over_an_ini_file()
    {
        using var s = new Sandbox();
        var args = Command(s, "ba2 find");
        var ini = Path.Combine(s.Dir, "MyCustom.txt");
        File.WriteAllText(ini, "[Archive]\nbInvalidateOlderFiles=1\n");
        var before = File.ReadAllBytes(ini);
        var (code, stdout, stderr) = ExeTests.RunSplit([.. args, "--ini", ini, "--log", ini]);
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("RESULT: CANNOT CHECK (--log is the same file as the --ini file)", stdout);
        Assert.Equal(before, File.ReadAllBytes(ini));

        var gameIni = Path.Combine(s.Dir, "StarfieldCustom.ini");
        File.WriteAllText(gameIni, "[Archive]\n");
        (code, stdout, _) = ExeTests.RunSplit([.. args, "--log", gameIni]);
        Assert.Equal(2, code);
        Assert.Contains("RESULT: CANNOT CHECK (--log names a mod file)", stdout);
        Assert.Equal("[Archive]\n", File.ReadAllText(gameIni));
    }

    /// <summary>release --moved-since on a release without a plugin (a texture pack) has no reference to compare, which is a
    /// NOTE; 0.35.1 said that no plugin has the same file name, as a WARNING or, with --moved-as-problem, a PROBLEM.</summary>
    [Fact]
    public void Moved_since_on_a_release_without_a_plugin_is_a_note()
    {
        using var s = new Sandbox();
        var old = s.Sub("old");
        File.WriteAllText(Path.Combine(old, "readme.txt"), "x");
        var pkg = s.Sub("pkg");
        File.WriteAllText(Path.Combine(pkg, "readme.txt"), "x");
        var f = MovedRefs.Release(ReleaseNeedsTests.Context(s, pkg, s.Sub("Data"), o => { o.MovedSince = old; o.MovedAsProblem = true; })).ToList();
        var only = Assert.Single(f);
        Assert.Equal(Level.Note, only.Level);
        Assert.Equal("the release has no plugin, so there are no references to compare with old", only.Text);
    }

    /// <summary>A master whose header holds a list too long for the normal field size (an XXXX field, as a city mod's ONAM
    /// list) opens, so the plugins that load it are checked. 0.35.1 (BuildKit 0.8.0) called it damaged and stopped.</summary>
    [Fact]
    public void A_master_with_a_very_large_header_list_opens()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var options = new WriteOptions { GapCheck = false, FixEffects = false };
        var big = Plugin.New("BigHeader.esm", PluginStyle.Full, "test", "made-up master with a long ONAM list");
        var keyword = big.Keywords.AddNew("BH_Keyword");
        using (var g = new GameData(data)) PluginWriter.Write(big, data, g, options);
        var path = Path.Combine(data, "BigHeader.esm");
        var onam = Enumerable.Range(0, 20000).SelectMany(i => BitConverter.GetBytes(0x800 + i * 7)).ToArray();
        File.WriteAllBytes(path, Bytes.RewriteHeader(File.ReadAllBytes(path), fields => fields.Add(("ONAM", onam))));

        var child = Plugin.New("Child.esm", PluginStyle.Full, "test", "made-up plugin");
        child.FormLists.AddNew("CH_List").Items.Add(keyword.FormKey.ToLink<IStarfieldMajorRecordGetter>());
        using (var g = new GameData(data))
        {
            g.Open("BigHeader.esm");
            PluginWriter.Write(child, data, g, options);
        }
        var (code, stdout, stderr) = ExeTests.RunSplit(["check", Path.Combine(data, "Child.esm"), "--data", data]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("RESULT: OK", stdout);
    }

    /// <summary>A CELL's owner prints even when the --full text is cut: 0.35.1 listed it after the large blocks, so in a
    /// big cell it fell past the line cap.</summary>
    [Fact]
    public void A_cells_owner_is_not_lost_to_the_full_text_cut()
    {
        var mod = new StarfieldMod(Mutagen.Bethesda.Plugins.ModKey.FromFileName("Own.esm"), StarfieldRelease.Starfield);
        var faction = mod.Factions.AddNew("OWN_Faction");
        var cell = new Cell(mod) { EditorID = "OWN_Cell", Lighting = new CellLighting(), Ownership = new Ownership() };
        cell.Ownership.Owner.SetTo(faction.FormKey);
        var lines = FindTree.MaxLines;
        try
        {
            FindTree.MaxLines = 4;
            var (nodes, notShown) = FindTree.Build(cell, l => "OWN_Faction");
            var text = FindTree.Lines(nodes, notShown, "");
            Assert.Contains("not shown", text[^1]);   // the tree was cut
            Assert.Contains(text, t => t.Trim() == "Owner: OWN_Faction");
        }
        finally { FindTree.MaxLines = lines; }
    }

    /// <summary>The list --learn-condition-functions writes names the Mutagen version that made it (0.36.0 code review: it
    /// said 0.54.4 whatever version was loaded).</summary>
    [Fact]
    public void The_learned_condition_functions_name_the_loaded_Mutagen()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        ReleaseNeedsTests.Write(data, "Starfield.esm", (_, _) => { });
        var list = Path.Combine(s.Dir, "functions.txt");
        Rules.LearnConditionFunctions(data, list);
        Assert.Contains($"that Mutagen {ProgramVersion.Mutagen}'s list lacks", File.ReadLines(list).First());
    }

    /// <summary>A test folder's name has no extension: a random one could be .hkx, which --out refuses by name.</summary>
    [Fact]
    public void Test_folder_names_have_no_extension()
    {
        using var s = new Sandbox();
        Assert.Equal("", Path.GetExtension(s.Dir));
        Assert.Equal("", Path.GetExtension(TestSetup.RunDir));
    }
}
