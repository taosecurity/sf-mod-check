// patch check (0.15.0): is a conflict patch still up to date? Each finding kind and each exit code, from made-up
// plugins: a patch is built with `patch`, then the load order or a mod is changed and `patch check` reads the result.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class PatchCheckTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    sealed class Game : Sandbox
    {
        public readonly string Data;
        readonly string baseName;
        public Game(string baseName = "Base.esm")
        {
            this.baseName = baseName;
            Data = Sub("Data");
            var b = Plugin.New(baseName, PluginStyle.Full, "test", "made-up base game");
            var misc = b.MiscItems.AddNew("B_Misc");
            misc.Value = 5;
            misc.Weight = 1;
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        /// <summary>A mod that overrides B_Misc; with own, it also adds a record of its own.</summary>
        public void Mod(string name, Action<MiscItem> change, string? own = null)
        {
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            change(mod.MiscItems.GetOrAddAsOverride(g.Open(baseName).MiscItems.First(m => m.EditorID == "B_Misc")));
            if (own != null) mod.MiscItems.AddNew(own);
            PluginWriter.Write(mod, Data, g, NoGap);
        }

        /// <summary>A mod with only a record of its own (it edits nothing the patch holds).</summary>
        public void Own(string name)
        {
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            mod.MiscItems.AddNew(Path.GetFileNameWithoutExtension(name) + "_Own");
            using var g = new GameData(Data);
            PluginWriter.Write(mod, Data, g, NoGap);
        }

        public string Out => Path.Combine(Dir, "patch");
        public string PatchFile => Path.Combine(Out, "ConflictPatch.esm");
        public string Manifest => Path.Combine(Out, "patch-sources.json");

        public void Patch(params string[] active)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, active.Select(a => "*" + a));
            var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", Data, "--plugins", txt, "--out", Out, "--quiet");
            Assert.True(code == 0, stdout + stderr);
            Assert.True(File.Exists(Manifest));
        }

        /// <summary>patch check with this load order (the patch's folder as --extra-data, as before installing it).</summary>
        public (int Code, string Stdout, string Stderr) Check(string[] active, params string[] extra)
        {
            var txt = Path.Combine(Dir, "Plugins-now.txt");
            File.WriteAllLines(txt, active.Select(a => "*" + a));
            return ExeTests.RunSplit(new[] { "patch", "check", PatchFile, "--data", Data, "--extra-data", Out, "--plugins", txt, "--quiet" }.Concat(extra).ToArray());
        }
    }

    static readonly string[] Built = ["Base.esm", "ModA.esm", "ModB.esm"];
    static readonly string[] WithPatch = ["Base.esm", "ModA.esm", "ModB.esm", "ConflictPatch.esm"];

    static Game Ready()
    {
        var game = new Game();
        game.Mod("ModA.esm", m => m.Value = 10);
        game.Mod("ModB.esm", m => m.Weight = 2);
        game.Patch(Built);
        return game;
    }

    static string[] Lines(string stdout, string rule) =>
        stdout.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Contains($"[{rule}]")).ToArray();

    [Fact]
    public void A_master_that_changed_a_patched_record_means_rebuild()
    {
        using var game = Ready();
        game.Mod("ModA.esm", m => m.Value = 11);
        var (code, stdout, _) = game.Check(WithPatch);
        Assert.Equal(1, code);
        var line = Assert.Single(Lines(stdout, "updated"));
        Assert.StartsWith("REVIEW [updated] master ModA.esm changed since the build", line);
        Assert.Contains("000800:Base.esm", line);
        Assert.Equal("RESULT: REBUILD (1 reason)", ExeTests.ResultLine(stdout));
    }

    /// <summary>An official file loads before every mod wherever Plugins.txt lists it, so it never moves after the
    /// patch (found on a real load order, 2026-11-23: sfta02.esm and sfta05.esm were called moved).</summary>
    [Fact]
    public void An_official_master_listed_after_the_patch_hasnt_moved()
    {
        using var game = new Game();
        game.Mod("ModA.esm", m => m.Value = 10);
        game.Mod("sfta09.esm", m => m.Weight = 2);   // an official file's name: it loads before the mods
        game.Patch("Base.esm", "sfta09.esm", "ModA.esm");
        var man = File.ReadAllText(game.Manifest);
        Assert.Contains("\"sfta09.esm\"", man);   // a master of the patch
        var (code, stdout, stderr) = game.Check(["Base.esm", "ModA.esm", "ConflictPatch.esm", "sfta09.esm"]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Empty(Lines(stdout, "moved"));
        Assert.Equal("RESULT: UP TO DATE", ExeTests.ResultLine(stdout));
    }

    [Fact]
    public void Help_prints_the_usage_and_exits_0()
    {
        foreach (var h in new[] { "--help", "-h" })
        {
            var (code, stdout, _) = ExeTests.RunSplit("patch", "check", h);
            Assert.Equal(0, code);
            Assert.Contains("usage: sf-mod-check patch check <patch.esm>", stdout);
            Assert.DoesNotContain("RESULT:", stdout);
        }
        var (pc, pout, _) = ExeTests.RunSplit("patch", "--help");
        Assert.Equal(0, pc);
        Assert.Contains("sf-mod-check patch check <patch.esm>", pout);
    }

    [Fact]
    public void Patch_check_is_in_the_readme_agents_and_changelog()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "PatchCheck.cs"))) dir = dir.Parent;
        Assert.True(dir != null, "src\\PatchCheck.cs not found above " + AppContext.BaseDirectory);
        string Doc(string n) => File.ReadAllText(Path.Combine(dir!.FullName, n));
        var readme = Doc("README.md");
        var agents = Doc("AGENTS.md");
        var changes = Doc("CHANGELOG.md").Split("\n## 0.14.0")[0];
        foreach (var text in new[] { readme, agents, changes })
            Assert.Contains("patch check", text);
        foreach (var rule in new[] { "removed", "moved", "updated", "new-editor", "duplicate", "patch-changed", "patch-off" })
        {
            Assert.True(readme.Contains("`[" + rule + "]`"), $"README.md doesn't name patch check's [{rule}]");
            Assert.True(agents.Contains("`[" + rule + "]`"), $"AGENTS.md doesn't name patch check's [{rule}]");
        }
        foreach (var o in PatchCheck.Spec.Options.Select(o => o.Name).Where(o => o is not ("--quiet" or "--verbose" or "--log" or "--data")))
        {
            Assert.Contains(o, PatchCheck.Usage);
            Assert.True(readme.Contains("`" + o), $"README.md doesn't mention patch check's {o}");
        }
        foreach (var r in new[] { "RESULT: UP TO DATE", "RESULT: REBUILD", "RESULT: CANNOT CHECK" })
        {
            Assert.Contains(r, readme);
            Assert.Contains(r, agents);
        }
    }
}
