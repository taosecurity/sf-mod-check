// release on a zip with a Data folder at the top (0.36.0, Round 6 B1): it holds the same release as the flat zip, so
// every step must say the same about both. Everything is made up here: no game files.
using System.IO.Compression;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class ReleaseDataRootTests
{
    static byte[] Script(int value) => PexBytes.Build([new PObj("RnRoot:Thing",
        States: [("", [new PFn("Alpha", "Int", Locals: [("::temp0", "Int")], Code: [PIns.Assign("::temp0", PV.Int(value)), PIns.Return(PV.Id("::temp0"))])])])]);

    /// <summary>One release: a plugin with a script in its archive, a loose one and one shipped nowhere; a loose
    /// interface file; a loose sound bank with no manifest; and a README beside the game files. Every game file's name
    /// starts with `prefix`.</summary>
    static string Zip(Sandbox s, string folder, string prefix, int looseValue = 1)
    {
        var made = s.Sub(folder + "-made");
        ReleaseNeedsTests.Write(made, "RnRoot.esm", (_, misc) => misc.VirtualMachineAdapter = new VirtualMachineAdapter
        {
            Scripts = { new ScriptEntry { Name = "RnRoot:Packed" }, new ScriptEntry { Name = "RnRoot:Loose" }, new ScriptEntry { Name = "RnRoot:Gone" } },
        });
        var zip = Path.Combine(s.Sub(folder), "RnRoot-1.0.0.zip");   // the same name in both folders, as messages name it
        using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
        void Put(string name, byte[] data) { using var w = z.CreateEntry(name).Open(); w.Write(data); }
        Put("README-RnRoot.md", [1]);
        Put(prefix + "RnRoot.esm", File.ReadAllBytes(Path.Combine(made, "RnRoot.esm")));
        Put(prefix + "RnRoot - Main.ba2", TriageScriptsTests.Ba2(("scripts/rnroot/packed.pex", Script(1), true)));
        Put(prefix + "Scripts/RnRoot/Loose.pex", Script(looseValue));
        Put(prefix + "Interface/RnRoot.swf", [1]);
        Put(prefix + "Sound/SoundBanks/123.bnk", [1]);
        return zip;
    }

    static ReleaseContext Context(Sandbox s, string zip, string run, Action<ReleaseOptions>? configure = null)
    {
        var data = s.Sub("Data");
        if (!File.Exists(Path.Combine(data, "Starfield.esm"))) ReleaseNeedsTests.Write(data, "Starfield.esm", (_, _) => { });
        var work = s.Sub(run);
        var o = new ReleaseOptions { DataDir = data, DataGiven = true };
        configure?.Invoke(o);
        return new ReleaseContext { Options = o, Packages = [ReleaseCommand.Unpack(zip, Path.Combine(work, "zip0"))], Work = work };
    }

    static List<string> Findings(ReleaseContext c) =>
        ReleaseCommand.Steps.SelectMany(step => step(c)).Select(f => $"{f.Level} [{f.Rule}] {f.Text}").ToList();

    [Theory]
    [InlineData("Data/")]
    [InlineData("data/")]
    public void A_release_under_a_Data_folder_gets_the_flat_zips_findings(string prefix)
    {
        using var s = new Sandbox();
        var stage = s.Sub("stage");
        foreach (var rel in new[] { "Scripts/RnRoot/Packed.pex", "Interface/RnRoot.swf", "Interface/Forgot.swf" })
        {
            var p = Path.Combine(stage, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, [1]);
        }
        string flat = Zip(s, "flat", ""), rooted = Zip(s, "rooted", prefix), tested = Zip(s, "tested", "", looseValue: 2);

        var want = Findings(Context(s, flat, "run-flat"));
        // the flat zip's findings are the right ones: one script is missing, and the bank has no manifest
        Assert.Contains("RnRoot:Gone", Assert.Single(want, x => x.StartsWith("Problem [script-missing]")));
        Assert.Contains(want, x => x.Contains("[sound-bank-manifest-missing]"));
        Assert.Equal(want, Findings(Context(s, rooted, "run-rooted")));

        void Options(ReleaseOptions o) { o.Stage = stage; o.Tested.Add(tested); }
        want = Findings(Context(s, flat, "run-flat2", Options));
        Assert.Contains(@"interface\forgot.swf", Assert.Single(want, x => x.StartsWith("Problem [stage]")));
        Assert.Contains(want, x => x.Contains(@"script differs from the tested build") && x.EndsWith(@"scripts\rnroot\loose.pex"));
        Assert.Equal(want, Findings(Context(s, rooted, "run-rooted2", Options)));
        // and the tested build may be the one with the Data folder
        var testedRooted = Zip(s, "tested-rooted", prefix, looseValue: 2);
        Assert.Equal(want, Findings(Context(s, flat, "run-flat3", o => { o.Stage = stage; o.Tested.Add(testedRooted); })));
    }

    /// <summary>0.36.0 code review: the folder the zip was made from has the zip's layout, so the stage may have the Data
    /// folder at its top too. Its files are compared under the names the game sees, whatever the zip's layout.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("Data/")]
    public void A_stage_under_a_Data_folder_gets_the_flat_stages_findings(string zipPrefix)
    {
        using var s = new Sandbox();
        string Stage(string folder, string prefix)
        {
            var stage = s.Sub(folder);
            foreach (var rel in new[] { "RnRoot.esm", "RnRoot - Main.ba2", "Scripts/RnRoot/Packed.pex", "Scripts/RnRoot/Loose.pex", "Interface/RnRoot.swf", "Interface/Forgot.swf" })
            {
                var p = Path.Combine(stage, prefix + rel);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllBytes(p, [1]);
            }
            return stage;
        }
        var zip = Zip(s, "zip", zipPrefix);
        List<string> Run(string run, string stage) => ReleaseTested.Run(Context(s, zip, run, o => o.Stage = stage)).Select(f => $"{f.Level} [{f.Rule}] {f.Text}").ToList();
        var want = Run("run-flat", Stage("stage-flat", ""));
        Assert.Contains(@"interface\forgot.swf", Assert.Single(want, x => x.Contains("[stage]")));
        Assert.Equal(want, Run("run-rooted", Stage("stage-rooted", "Data/")));
    }

    [Fact]
    public void DMMDeps_gets_the_same_scratch_Data_folder_from_both_zips()
    {
        using var s = new Sandbox();
        (List<string> Staged, List<string> OnDisk) Stage(string folder, string prefix)
        {
            var c = Context(s, Zip(s, folder, prefix), "run-" + folder);
            var scratch = Path.Combine(s.Dir, "scratch-" + folder);
            var f = new List<ReleaseFinding>();
            var staged = ReleaseNeeds.Stage(c.Packages[0], scratch, f);
            Assert.Empty(f);
            return (staged.Order(StringComparer.Ordinal).ToList(),
                Directory.EnumerateFiles(scratch, "*", SearchOption.AllDirectories).Select(x => Ba2Names.Normalize(Path.GetRelativePath(scratch, x)))
                    .Where(x => !x.EndsWith(".md", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList());
        }
        var flat = Stage("flat", "");
        var rooted = Stage("rooted", "Data/");
        Assert.Contains(@"scripts\rnroot\loose.pex", flat.OnDisk);
        Assert.Equal(flat.OnDisk, rooted.OnDisk);
        // the README beside the Data folder never reaches Data
        Assert.Equal(flat.Staged.Where(x => x != "readme-rnroot.md"), rooted.Staged);
    }

    [Fact]
    public void The_lint_finds_the_sources_under_a_Data_folder()
    {
        using var s = new Sandbox();
        var exe = Path.Combine(s.Dir, "papyrus.exe");
        File.WriteAllText(exe, "not papyrus");   // refused by its hash, but only once sources are found
        List<string> Lint(string folder, string prefix)
        {
            var zip = Path.Combine(s.Sub(folder), "RnRoot-1.0.0.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            using (var w = new StreamWriter(z.CreateEntry(prefix + "Scripts/Source/RnRoot/Thing.psc").Open()))
                w.Write("ScriptName RnRoot:Thing extends Quest\n");
            var c = Context(s, zip, "run-" + folder, o => { o.Papyrus = exe; o.CkSources = zip; });
            return ReleaseLint.Run(c).Select(f => $"{f.Level} {f.Text}").ToList();
        }
        var flat = Lint("flat", "");
        Assert.Contains("isn't the tested papyrus-tools", Assert.Single(flat));
        Assert.Equal(flat, Lint("rooted", "Data/"));
    }

    /// <summary>0.36.0 code review: root-md is about the files that land at the top of the game's Data folder. In a zip
    /// with a Data folder those are the ones in it; a README beside it is never installed over another mod's.</summary>
    [Fact]
    public void Root_md_looks_inside_the_Data_folder_and_not_beside_it()
    {
        using var s = new Sandbox();
        var zip = Path.Combine(s.Dir, "RnRoot-1.0.0.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (var name in new[] { "README.md", "Data/RnRoot.esm", "Data/LICENSE.md", "Data/README-RnRoot.md", "Data/Docs/NOTES.md" })
            {
                using var w = z.CreateEntry(name).Open();
                w.WriteByte(1);
            }
        var found = Assert.Single(ReleaseRules.Run(Context(s, zip, "run")), f => f.Rule == "root-md");
        Assert.Contains($": {Path.Combine("Data", "LICENSE.md")};", found.Text);   // the zip's own spelling
    }

    [Theory]
    [InlineData(@"data\", @"data\mymod.esm", @"data\mymod - main.ba2", "readme.md", @"docs\notes.txt")]
    [InlineData(@"data\", @"data\meshes\a.nif")]
    [InlineData("", "mymod.esm", @"scripts\a.pex")]
    [InlineData("", "mymod.esm", @"data\scripts\a.pex")]          // the plugin is at the top, so the game would look for data\data
    [InlineData("", @"optiona\mymod.esm", @"data\mymod.esm")]
    [InlineData("", @"database\a.txt")]
    [InlineData("")]
    public void The_Data_prefix_needs_every_plugin_and_archive_under_it(string prefix, params string[] files) =>
        Assert.Equal(prefix, ReleasePackage.DataPrefixOf(files));
}
