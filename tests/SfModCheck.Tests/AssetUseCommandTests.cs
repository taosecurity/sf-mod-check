// The asset-use command line, through the built exe on a made-up mod: exit codes, refusals, --json, --max, and the
// SFMODCHECK_MIRROR copy.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Starfield.Assets;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class AssetUseCommandTests
{
    /// <summary>A game folder whose Data holds a made-up Starfield.esm and one game archive, and a mod folder with MyMod.esm
    /// (it names crate.nif and lamp.nif) and its archive (crate.nif and crate_old.nif).</summary>
    sealed class Setup : Sandbox
    {
        public string Data => Sub(Path.Combine("game", "Data"));
        public string Root => Sub("my mod");   // a path with a space
        public string Mod => Path.Combine(Root, "MyMod.esm");

        public Setup(bool complete = false)
        {
            var o = new WriteOptions { GapCheck = false, FixEffects = false };
            using (var g = new GameData(Data)) PluginWriter.Write(BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), Data, g, o);
            File.WriteAllBytes(Path.Combine(Data, "Starfield - Meshes01.ba2"), TriageScriptsTests.Ba2((@"meshes\game\a.nif", [1, 2], false)));
            var m = BuildKit.Plugin.New("MyMod.esm", PluginStyle.Full, "test", "made-up mod");
            Model(m, "MyCrate", @"MyMod\Crate.nif");
            if (!complete) Model(m, "MyLamp", @"MyMod\Lamp.nif");
            using (var g = new GameData(Data)) PluginWriter.Write(m, Root, g, o);
            var nif = MeshFilesTests.Nif([]);
            var files = new List<(string, byte[], bool)> { (@"meshes\mymod\crate.nif", nif, false) };
            if (!complete) files.Add((@"meshes\mymod\crate_old.nif", nif, true));
            File.WriteAllBytes(Path.Combine(Root, "MyMod - Main.ba2"), TriageScriptsTests.Ba2([.. files]));
        }

        static void Model(StarfieldMod m, string name, string path) =>
            m.MiscItems.AddNew(name).Model = new Model { File = new AssetLink<StarfieldModelAssetType>(path) };

        public (int Code, string Stdout, string Stderr) Run(params string[] args) => ExeTests.RunSplit([.. new[] { "asset-use", Mod, "--data", Data }, .. args]);
    }

    static string Last(string s) => s.TrimEnd().Split('\n')[^1].TrimEnd('\r');

    [Fact]
    public void It_lists_both_lists_and_ends_with_1_when_something_is_missing_or_unused()
    {
        using var s = new Setup();
        var (code, stdout, stderr) = s.Run();
        Assert.Equal(1, code);
        Assert.StartsWith($"sf-mod-check {ProgramVersion.Current} asset-use of MyMod.esm", stdout);
        Assert.Contains(@"  MISSING meshes\mymod\lamp.nif; MyLamp [MISC:", stdout);
        Assert.Contains(@"  archive meshes\mymod\crate.nif [MyMod - Main.ba2]; MyCrate [MISC:", stdout);
        Assert.Contains(@"  meshes\mymod\crate_old.nif [MyMod - Main.ba2]: no record, mesh, material, data file or script of the mod names it", stdout);
        Assert.Equal("RESULT: 2 named files (1 missing); 1 file of the mod with nothing found that names it", Last(stdout));
        Assert.Contains("sf-mod-check", stderr);
        Assert.StartsWith("Files the plugin names", s.Run("--quiet").Stdout);
    }

    [Fact]
    public void A_complete_mod_ends_with_0()
    {
        using var s = new Setup(complete: true);
        var (code, stdout, _) = s.Run();
        Assert.Equal("RESULT: 1 named file (0 missing); 0 files of the mod with nothing found that names them", Last(stdout));
        Assert.Equal(0, code);
    }

    [Fact]
    public void Json_has_every_key_and_max_cuts_the_lists_and_not_the_counts()
    {
        using var s = new Setup();
        var (code, stdout, stderr) = s.Run("--json", "--max", "1");
        Assert.Equal((1, ""), (code, stderr));
        var o = JsonShape.Exactly(JsonDocument.Parse(stdout).RootElement, "asset-use", "tool:string", "version:string", "plugin:string", "result:string",
            "named:array", "namedTotal:number", "missing:number", "unused:array", "unusedTotal:number", "modFiles:number", "usedByName:number",
            "usedByGameRule:number", "usedByOthers:array", "usedByOthersTotal:number", "alsoAsked:array", "replacesFile:number", "notJudged:array", "notJudgedTotal:number", "lookedIn:array", "notChecked:array", "notes:array");
        Assert.Equal(2, o.GetProperty("namedTotal").GetInt32());
        var named = JsonShape.Exactly(Assert.Single(o.GetProperty("named").EnumerateArray()), "named", "kind:string", "path:string", "place:string", "where:string?", "noLip:bool", "users:array");
        Assert.Equal("missing", named.GetProperty("place").GetString());
        JsonShape.Exactly(Assert.Single(o.GetProperty("unused").EnumerateArray()), "unused", "kind:string", "path:string", "where:string", "why:string");
        Assert.Equal(2, JsonDocument.Parse(s.Run("--json", "--max", "0").Stdout).RootElement.GetProperty("named").GetArrayLength());
    }

    [Theory]
    [InlineData("asset-use doesn't take --plugins", "--plugins", "p.txt")]
    [InlineData("--max needs a whole number", "--max", "-1")]
    [InlineData("--language needs a language code", "--language", "e")]
    [InlineData("more than one plugin given", "Other.esm")]
    [InlineData("there is no mod folder", "--mod-folder", "nowhere")]
    [InlineData("the --ini file nothing.ini: no such file", "--ini", "nothing.ini")]
    public void Bad_input_is_refused_with_the_reason(string why, params string[] args)
    {
        using var s = new Setup();
        var (code, stdout, _) = s.Run(args);
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT CHECK (", Last(stdout));
        Assert.Contains(why, Last(stdout));
        var (json, jsonOut, _) = s.Run([.. args, "--json"]);
        Assert.Equal(2, json);
        Assert.Contains(why, JsonDocument.Parse(jsonOut).RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public void An_archive_a_folder_or_a_plugin_that_isnt_there_is_refused()
    {
        using var s = new Setup();
        var zip = Path.Combine(s.Dir, "MyMod.zip");
        File.WriteAllBytes(zip, [0x50, 0x4B, 5, 6]);
        var (code, stdout, stderr) = ExeTests.RunSplit("asset-use", zip, "--data", s.Data);
        Assert.Equal(2, code);
        Assert.Contains("asset-use needs the mod installed or unpacked: give the unpacked plugin file, not the archive MyMod.zip.", stderr);
        Assert.Contains("RESULT: CANNOT CHECK", stdout);
        Assert.Contains("is a folder", ExeTests.RunSplit("asset-use", s.Root, "--data", s.Data).Stdout);
        Assert.Contains("doesn't exist", ExeTests.RunSplit("asset-use", Path.Combine(s.Root, "Gone.esm"), "--data", s.Data).Stdout);
        Assert.Contains("no plugin given", ExeTests.RunSplit("asset-use").Stdout);
    }

    [Fact]
    public void A_plugin_in_Data_read_from_the_mirrors_copy_still_finds_its_own_archive()
    {
        using var s = new Setup();
        foreach (var f in Directory.GetFiles(s.Root)) File.Move(f, Path.Combine(s.Data, Path.GetFileName(f)));
        var (code, stdout, stderr) = DataMirrorTests.Run(Path.Combine(s.Dir, "Mirror"), "asset-use", Path.Combine(s.Data, "MyMod.esm"), "--data", s.Data);
        Assert.Contains("2 copied", stderr);
        Assert.Equal("RESULT: 2 named files (1 missing); 1 file of the mod with nothing found that names it", Last(stdout));
        Assert.Contains("Looked in: MyMod - Main.ba2", stdout);
        Assert.DoesNotContain("installed copy", stdout);
        Assert.Equal(1, code);
    }
}
