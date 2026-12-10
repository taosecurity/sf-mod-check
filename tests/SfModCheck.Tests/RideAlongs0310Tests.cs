// sf-mod-check 0.31.0 (plan step 9, ride-alongs): --log never overwrites a load order list (Round 4 A1: it emptied the
// Plugins.txt the run was about to read) or patch check's manifest, and a refused --log names its reason on the RESULT
// line (PMTW6 V-E1-1). Each test runs the built program as a child process. All plugins and names are made up.
using BuildKit;
using Mutagen.Bethesda;
using Xunit;

namespace SfModCheck.Tests;

public class RideAlongs0310Tests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    static string MakePlugin(string dir, string name, string kw)
    {
        using var g = new GameData(dir);
        var m = Plugin.New(name, PluginStyle.Full, "test", "made-up");
        m.Keywords.AddNew(kw);
        PluginWriter.Write(m, dir, g, NoGap);
        return Path.Combine(dir, name);
    }

    const string LoadOrder = "# This file is used by the game to keep track of your downloaded content.\r\n*ModA.esm\r\nModB.esm\r\n";

    [Theory]
    [InlineData("conflict", "CANNOT CHECK")]
    [InlineData("patch", "CANNOT BUILD")]
    [InlineData("overrides", "CANNOT CHECK")]
    public void Log_naming_the_load_order_is_refused_and_the_load_order_is_kept(string cmd, string result)
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        MakePlugin(data, "ModA.esm", "A_Kw");
        MakePlugin(data, "ModB.esm", "B_Kw");
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllText(txt, LoadOrder);
        var args = new List<string> { cmd, "--data", data, "--plugins", txt, "--log", txt };
        if (cmd == "patch") args.AddRange(["--out", s.Sub("out")]);
        var (code, stdout, stderr) = ExeTests.RunSplit(args.ToArray());
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Equal(LoadOrder, File.ReadAllText(txt));
        Assert.Equal($"RESULT: {result} (--log names a load order)", ExeTests.ResultLine(stdout));
        Assert.Contains("is already a load order", stderr);
    }

    [Fact]
    public void Log_naming_a_copy_of_a_load_order_by_another_name_is_refused()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var p = MakePlugin(data, "ModA.esm", "A_Kw");
        var copy = Path.Combine(s.Dir, "my-order.log");
        File.WriteAllText(copy, "*ModA.esm\n*ModB.esp\n");
        var (code, stdout, stderr) = ExeTests.RunSplit("check", p, "--data", data, "--log", copy);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Equal("*ModA.esm\n*ModB.esp\n", File.ReadAllText(copy));
        Assert.Equal("RESULT: CANNOT CHECK (--log names a load order)", ExeTests.ResultLine(stdout));
    }

    [Fact]
    public void Log_over_an_old_log_or_notes_is_still_written()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var p = MakePlugin(data, "ModA.esm", "A_Kw");
        var notes = Path.Combine(s.Dir, "notes.txt");
        File.WriteAllText(notes, "my notes\n*ModA.esm\n");   // a plugin line among other text: not a load order
        var (code, stdout, stderr) = ExeTests.RunSplit("check", p, "--data", data, "--log", notes);
        Assert.True(code == 0, $"exit {code}\n{stdout}{stderr}");
        Assert.Contains("sf-mod-check", File.ReadAllText(notes));
        var empty = Path.Combine(s.Dir, "empty.txt");
        File.WriteAllText(empty, "");
        (code, stdout, stderr) = ExeTests.RunSplit("check", p, "--data", data, "--log", empty);
        Assert.True(code == 0, $"exit {code}\n{stdout}{stderr}");
    }

    [Fact]
    public void Patch_check_log_naming_the_manifest_or_the_patch_sources_file_is_refused()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var patch = MakePlugin(data, "Mod.esm", "M_Kw");
        var beside = Path.Combine(data, "patch-sources.json");
        File.WriteAllText(beside, "{\"precious\": true}");
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "check", patch, "--log", beside, "--data", data);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Equal("{\"precious\": true}", File.ReadAllText(beside));
        Assert.Equal("RESULT: CANNOT CHECK (--log is the same file as the patch's own patch-sources.json)", ExeTests.ResultLine(stdout));

        var other = Path.Combine(s.Dir, "sources.json");
        File.WriteAllText(other, "keep");
        (code, stdout, stderr) = ExeTests.RunSplit("patch", "check", patch, "--manifest", other, "--log",
            Path.Combine(data, "..", "sources.json"), "--data", data);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Equal("keep", File.ReadAllText(other));
        Assert.Equal("RESULT: CANNOT CHECK (--log is the same file as the --manifest file)", ExeTests.ResultLine(stdout));
    }

    [Fact]
    public void A_refused_log_names_its_reason_on_the_result_line()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var p = MakePlugin(data, "ModA.esm", "A_Kw");
        var (code, stdout, stderr) = ExeTests.RunSplit("check", p, "--data", data, "--log", Path.Combine(s.Dir, "MyMod-1.0.zip"));
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Equal("RESULT: CANNOT CHECK (--log names a mod file)", ExeTests.ResultLine(stdout));
        (code, stdout, stderr) = ExeTests.RunSplit("find", "A_Kw", "--plugin", p, "--log", s.Dir);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Equal("RESULT: CANNOT CHECK (--log is a folder)", ExeTests.ResultLine(stdout));
        // a folder that doesn't exist is still "can't be written"
        (code, stdout, stderr) = ExeTests.RunSplit("check", p, "--data", data, "--log", Path.Combine(s.Dir, "nope", "log.txt"));
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Equal("RESULT: CANNOT CHECK (the log file can't be written)", ExeTests.ResultLine(stdout));
    }
}
