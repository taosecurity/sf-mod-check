// sf-mod-check 0.29.0 (PMTW6 plan step 6): the Round 3 leftovers of 0.28.1. Output guards: patch check --json never
// overwrites the patch's own patch-sources.json, --log has the --out guard, --out equal to --log is refused, links are
// followed and .exe, .ini, loose assets and files that are mod files by their first bytes are refused; one-line output
// for the check header, triage LOOK lines and patch check findings; a refused patch check --json gives its real reason;
// a master loop gets its own ERROR; the wording nits. Each test runs the built program as a child process. All plugins
// and names are made up.
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Xunit;

namespace SfModCheck.Tests;

public class Leftovers0290Tests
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

    static string Victim(string dir, string name, string text = "precious")
    {
        var p = Path.Combine(dir, name);
        File.WriteAllText(p, text);
        return p;
    }

    static bool HasRaw(string s, char c) => s.IndexOf(c) >= 0;

    // ---- (a) and (e): patch check --json ----

    [Fact]
    public void Patch_check_json_naming_the_patch_sources_file_is_refused_with_its_reason()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var patch = MakePlugin(data, "Mod.esm", "M_Kw");
        var manifest = Victim(data, "patch-sources.json", "{\"precious\": true}");
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "check", patch, "--json", manifest, "--data", data);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Equal("{\"precious\": true}", File.ReadAllText(manifest));
        Assert.Equal("RESULT: CANNOT CHECK (--json is the same file as the patch's own patch-sources.json)", ExeTests.ResultLine(stdout));
        Assert.DoesNotContain("usage:", stderr);

        // the --manifest file, given by another spelling of its path
        var other = Victim(s.Dir, "sources.json", "keep");
        (code, stdout, stderr) = ExeTests.RunSplit("patch", "check", patch, "--manifest", other, "--json",
            Path.Combine(data, "..", "sources.json"), "--data", data);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Equal("keep", File.ReadAllText(other));
        Assert.Contains("the --manifest file", stderr);
    }

    [Fact]
    public void A_refused_patch_check_json_gives_the_real_reason_not_bad_arguments()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var patch = MakePlugin(data, "Mod.esm", "M_Kw");
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "check", patch, "--json", Path.Combine(s.Dir, "x.esm"), "--data", data);
        Assert.Equal(2, code);
        Assert.Equal("RESULT: CANNOT CHECK (--json names a mod file)", ExeTests.ResultLine(stdout));
        Assert.DoesNotContain("usage:", stderr);
    }

    // ---- (b): --log has the --out guard; --out equal to --log ----

    [Theory]
    [InlineData("MyMod-1.0.zip")]
    [InlineData("MyMod.dll")]
    [InlineData("Interface.strings")]
    [InlineData("MyScript.pex")]
    public void Log_naming_a_mod_file_is_refused_and_the_file_is_kept(string name)
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var p = MakePlugin(data, "Mod.esm", "M_Kw");
        var victim = Victim(s.Dir, name);
        var (code, stdout, stderr) = ExeTests.RunSplit("check", p, "--data", data, "--log", victim);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Equal("precious", File.ReadAllText(victim));
        Assert.Contains("won't write the log to", stdout + stderr);
    }

    [Theory]
    [InlineData("text", "@Mod.esm")]
    [InlineData("scenes", "Whatever")]
    [InlineData("voice-lines", "@Mod.esm")]
    public void Out_equal_to_log_is_refused(string cmd, string arg)
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        MakePlugin(data, "Mod.esm", "M_Kw");
        var same = Path.Combine(s.Dir, "same.txt");
        var target = arg.StartsWith('@') ? Path.Combine(data, arg[1..]) : arg;
        var (code, stdout, stderr) = ExeTests.RunSplit(cmd, target, "--out", same, "--log", Path.Combine(s.Dir, ".", "SAME.txt"), "--data", data);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Contains("is the same file as the --log file", stderr);
        Assert.Contains("--out is the same file as the --log file", stdout + stderr);   // the RESULT reason
    }

    // ---- (c): links, more extensions, first bytes ----

    [Theory]
    [InlineData("SFSE.exe")]
    [InlineData("StarfieldCustom.ini")]
    [InlineData("rock.nif")]
    [InlineData("rock_color.dds")]
    [InlineData("rock.mat")]
    [InlineData("line.wem")]
    public void Out_naming_a_program_an_ini_or_a_loose_asset_is_refused(string name)
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        MakePlugin(data, "Mod.esm", "M_Kw");
        var victim = Victim(s.Dir, name);
        var (code, stdout, stderr) = ExeTests.RunSplit("text", Path.Combine(data, "Mod.esm"), "--out", victim, "--data", data);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Equal("precious", File.ReadAllText(victim));
    }

    [Fact]
    public void Out_naming_a_file_that_is_a_plugin_by_its_first_bytes_is_refused()
    {
        // a copy (or a hard link) of a plugin under a .txt name
        using var s = new Sandbox();
        var data = s.Sub("data");
        var p = MakePlugin(data, "Mod.esm", "M_Kw");
        var disguised = Path.Combine(s.Dir, "notes.txt");
        File.Copy(p, disguised);
        var before = File.ReadAllBytes(disguised);
        var (code, stdout, stderr) = ExeTests.RunSplit("text", p, "--out", disguised, "--data", data);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Contains("is already a plugin (by its first bytes)", stderr);
        Assert.Equal(before, File.ReadAllBytes(disguised));
    }

    [Fact]
    public void Out_through_a_link_to_a_string_file_is_refused()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var p = MakePlugin(data, "Mod.esm", "M_Kw");
        var strings = Victim(s.Dir, "Mod_en.strings");
        var link = Path.Combine(s.Dir, "report.txt");
        try { File.CreateSymbolicLink(link, strings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }   // Windows without the link privilege
        var (code, stdout, stderr) = ExeTests.RunSplit("text", p, "--out", link, "--data", data);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Contains("is a link to", stderr);
        Assert.Equal("precious", File.ReadAllText(strings));
    }

    // ---- (d): one-line output ----

    [Fact]
    public void The_check_header_prints_a_bidi_file_name_escaped()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var p = MakePlugin(data, "Mod.esm", "M_Kw");
        var odd = Path.Combine(data, "Mo\u202Ed.esm");
        File.Copy(p, odd);
        var (code, stdout, stderr) = ExeTests.RunSplit("check", odd, "--data", data);
        Assert.True(code is 0 or 1, $"exit {code}\n{stdout}{stderr}");
        var header = stdout.Split('\n').First(l => l.Contains(" check: "));
        Assert.False(HasRaw(header, '\u202E'), header);
        Assert.Contains("Mo\\u202ed.esm", header, StringComparison.Ordinal);
    }

    [Fact]
    public void Triage_look_lines_print_a_bidi_file_name_escaped()
    {
        using var s = new Sandbox();
        var mod = s.Sub("MyMod");
        MakePlugin(mod, "Mod.esm", "M_Kw");
        Directory.CreateDirectory(Path.Combine(mod, "Textures"));
        File.WriteAllText(Path.Combine(mod, "Textures", "ab\u202Ecd.dds"), "not a real texture");
        var game = s.Sub("Game");
        Directory.CreateDirectory(Path.Combine(game, "Data"));
        File.WriteAllText(Path.Combine(game, "Data", "Starfield.esm"), "x");   // a stand-in game, as TriageCommandTests makes
        var (code, stdout, stderr) = ExeTests.RunSplit("triage", mod, "--game", game, "--out", s.Sub("out"));
        Assert.True(code == 0, $"exit {code}\n{stdout}{stderr}");
        var looks = stdout.Split('\n').Where(l => l.StartsWith("LOOK ")).ToList();
        Assert.Contains(looks, l => l.Contains("ab\\u202ecd.dds", StringComparison.Ordinal));
        Assert.DoesNotContain(looks, l => HasRaw(l, '\u202E'));
    }

    [Fact]
    public void Patch_check_findings_print_a_bidi_master_name_escaped()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        var misc = b.MiscItems.AddNew("B_Misc");
        misc.Value = 5;
        misc.Weight = 1;
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        foreach (var name in new[] { "ModA.esm", "ModB.esm" })
        {
            // ModA changes the value and ModB the weight, so the patch merges both (as PatchCheckTests does)
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(data);
            var o = mod.MiscItems.GetOrAddAsOverride(g.Open("Base.esm").MiscItems.First(m => m.EditorID == "B_Misc"));
            if (name == "ModA.esm") o.Value = 10; else o.Weight = 2;
            PluginWriter.Write(mod, data, g, NoGap);
        }
        var outDir = Path.Combine(s.Dir, "patch");
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*ModA.esm", "*ModB.esm"]);
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", data, "--plugins", txt, "--out", outDir, "--quiet");
        Assert.True(code == 0, stdout + stderr);
        // a new plugin, installed after the build, that edits the patched record; its file name holds a bidi control
        File.Copy(Path.Combine(data, "ModB.esm"), Path.Combine(data, "Mo\u202EdC.esm"));
        var now = Path.Combine(s.Dir, "Plugins-now.txt");
        File.WriteAllLines(now, ["*Base.esm", "*ModA.esm", "*ModB.esm", "*Mo\u202EdC.esm", "*ConflictPatch.esm"], new UTF8Encoding(false));
        (code, stdout, stderr) = ExeTests.RunSplit("patch", "check", Path.Combine(outDir, "ConflictPatch.esm"), "--data", data,
            "--extra-data", outDir, "--plugins", now, "--quiet");
        var findings = stdout.Split('\n').Where(l => l.Contains(" [")).ToList();
        Assert.True(findings.Any(l => l.Contains("Mo\\u202edC.esm", StringComparison.Ordinal)), $"exit {code}\n{stdout}{stderr}");
        Assert.DoesNotContain(findings, l => HasRaw(l, '\u202E'));
    }

    // ---- (g): master loops ----

    static string WithMaster(string dir, string name, string masterName)
    {
        using (var g = new GameData(dir))
        {
            if (!File.Exists(Path.Combine(dir, "Base.esm")))
            {
                var bs = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base");
                bs.Keywords.AddNew("B_Kw");
                PluginWriter.Write(bs, dir, g, NoGap);
            }
        }
        using (var g = new GameData(dir))
        {
            var m = Plugin.New(name, PluginStyle.Full, "test", "made-up");
            m.Keywords.GetOrAddAsOverride(g.Open("Base.esm").Keywords.First());
            m.Keywords.AddNew("T_" + name[..4]);
            PluginWriter.Write(m, dir, g, NoGap);
        }
        var path = Path.Combine(dir, name);
        var bytes = File.ReadAllBytes(path);
        var from = Encoding.ASCII.GetBytes("Base.esm");
        var to = Encoding.ASCII.GetBytes(masterName);
        Assert.Equal(from.Length, to.Length);
        for (int i = 0; i + from.Length <= bytes.Length; i++)
            if (bytes.AsSpan(i, from.Length).SequenceEqual(from)) { to.CopyTo(bytes, i); i += from.Length - 1; }
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Two_plugins_that_list_each_other_get_the_loop_error()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var a = WithMaster(data, "AAAA.esm", "BBBB.esm");
        WithMaster(data, "BBBB.esm", "AAAA.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit("check", a, "--data", data);
        Assert.True(code == 1, $"exit {code}\n{stdout}{stderr}");
        Assert.Contains("ERROR [header] AAAA.esm and BBBB.esm list each other as masters (a master loop)", stdout);
    }

    [Fact]
    public void A_ring_of_three_masters_is_named_in_one_error()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var a = WithMaster(data, "AAAA.esm", "BBBB.esm");
        WithMaster(data, "BBBB.esm", "CCCC.esm");
        WithMaster(data, "CCCC.esm", "AAAA.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit("check", a, "--data", data);
        Assert.True(code == 1, $"exit {code}\n{stdout}{stderr}");
        Assert.Single(stdout.Split('\n'), l => l.Contains("the masters form a loop: AAAA.esm needs BBBB.esm needs CCCC.esm needs AAAA.esm"));
    }

    [Fact]
    public void A_master_that_lists_itself_is_named()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        WithMaster(data, "BBBB.esm", "BBBB.esm");
        var a = WithMaster(data, "AAAA.esm", "BBBB.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit("check", a, "--data", data);
        Assert.True(code == 1, $"exit {code}\n{stdout}{stderr}");
        Assert.Contains("master BBBB.esm lists itself as a master", stdout);
        Assert.DoesNotContain("the plugin lists itself as a master", stdout);
    }

    // ---- (h): wording ----

    [Fact]
    public void Text_json_out_suggests_a_json_name()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var p = MakePlugin(data, "Mod.esm", "M_Kw");
        var (code, _, stderr) = ExeTests.RunSplit("text", p, "--json", "--out", Path.Combine(s.Dir, "Other.esm"), "--data", data);
        Assert.Equal(2, code);
        Assert.Contains("such as text.json", stderr);
    }

    [Fact]
    public void A_repeated_plugin_says_the_command_takes_one_plugin_or_archive()
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var a = MakePlugin(data, "AAAA.esm", "A_Kw");
        var b = MakePlugin(data, "BBBB.esm", "B_Kw");
        var (code, _, stderr) = ExeTests.RunSplit("find", "A_Kw", "--plugin", a, "--plugin", b, "--data", data);
        Assert.Equal(2, code);
        Assert.Contains("find takes one --plugin (one plugin or one mod archive)", stderr);
    }
}
