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

}
