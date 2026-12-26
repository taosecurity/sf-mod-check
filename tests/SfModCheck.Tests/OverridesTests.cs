// sf-mod-check 0.26.0: the overrides command (OverridesCommand.cs) and more than one --plugin (LoadOrderInput.cs,
// A.8). All plugins are made up: a made-up Starfield.esm and SFBGS003.esm stand in for the official files.
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Xunit;

namespace SfModCheck.Tests;

public class OverridesTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Data\: Starfield.esm (keywords S_A, S_B, S_C; misc item S_Misc) and SFBGS003.esm (overrides S_C).
    /// mods\: A.esm (overrides S_A, S_B, S_Misc; adds A_New), B.esm (masters Starfield.esm and A.esm; overrides S_A,
    /// S_Misc and A_New), C.esm (overrides S_A) and D.esm (master Missing.esm, which exists nowhere).</summary>
    sealed class Set : Sandbox
    {
        public readonly string Data, ModDir, Tmp;
        public readonly FormKey SA, SB, SC, SMisc, ANew;

        public Set()
        {
            Data = Sub("Data");
            ModDir = Sub("mods");
            Tmp = Sub("tmp");
            var s = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
            SA = s.Keywords.AddNew("S_A").FormKey;
            SB = s.Keywords.AddNew("S_B").FormKey;
            SC = s.Keywords.AddNew("S_C").FormKey;
            SMisc = s.MiscItems.AddNew("S_Misc").FormKey;
            using (var g = new GameData(Data)) PluginWriter.Write(s, Data, g, NoGap);
            using (var g = new GameData(Data))
            {
                var sf = g.Open("Starfield.esm");
                var u = Plugin.New("SFBGS003.esm", PluginStyle.Full, "test", "made-up official update");
                u.Keywords.GetOrAddAsOverride(sf.Keywords.First(k => k.EditorID == "S_C"));
                PluginWriter.Write(u, Data, g, NoGap);
            }
            using (var g = new GameData(Data, [ModDir]))
            {
                var sf = g.Open("Starfield.esm");
                var a = Plugin.New("A.esm", PluginStyle.Full, "test", "made-up mod A");
                foreach (var k in sf.Keywords.Where(k => k.EditorID is "S_A" or "S_B")) a.Keywords.GetOrAddAsOverride(k);
                a.MiscItems.GetOrAddAsOverride(sf.MiscItems.First());
                ANew = a.Keywords.AddNew("A_New").FormKey;
                PluginWriter.Write(a, ModDir, g, NoGap);
                var c = Plugin.New("C.esm", PluginStyle.Full, "test", "made-up mod C");
                c.Keywords.GetOrAddAsOverride(sf.Keywords.First(k => k.EditorID == "S_A"));
                PluginWriter.Write(c, ModDir, g, NoGap);
            }
            using (var g = new GameData(Data, [ModDir]))
            {
                var sf = g.Open("Starfield.esm");
                var am = g.Open("A.esm");
                var b = Plugin.New("B.esm", PluginStyle.Full, "test", "made-up mod B");
                b.Keywords.GetOrAddAsOverride(sf.Keywords.First(k => k.EditorID == "S_A"));
                b.MiscItems.GetOrAddAsOverride(sf.MiscItems.First());
                b.Keywords.GetOrAddAsOverride(am.Keywords.First(k => k.EditorID == "A_New"));
                PluginWriter.Write(b, ModDir, g, NoGap);
            }
            // D.esm's master Missing.esm is written into a folder of its own, which no run is given
            var hidden = Sub("hidden");
            var miss = Plugin.New("Missing.esm", PluginStyle.Full, "test", "made-up missing master");
            miss.Keywords.AddNew("M_Kw");
            using (var g = new GameData(hidden)) PluginWriter.Write(miss, hidden, g, NoGap);
            using (var g = new GameData(hidden))
            {
                var mm = g.Open("Missing.esm");
                var d = Plugin.New("D.esm", PluginStyle.Full, "test", "made-up mod D");
                d.Keywords.GetOrAddAsOverride(mm.Keywords.First());
                PluginWriter.Write(d, ModDir, g, NoGap);
            }
        }

        public string PluginsTxt(params string[] lines)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, lines);
            return txt;
        }

        public string Zip(string name, params string[] plugins)
        {
            var zip = Path.Combine(Sub("zips"), name);
            using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
            foreach (var p in plugins) z.CreateEntryFromFile(Path.Combine(ModDir, p), p);
            return zip;
        }

        /// <summary>overrides over Data and A, B and C (Plugins.txt), mods\ as --extra-data.</summary>
        public (int Code, string Stdout, string Stderr) Overrides(params string[] extra) =>
            Run(new[] { "overrides", "--data", Data, "--plugins", PluginsTxt("*A.esm", "*B.esm", "*C.esm"), "--extra-data", ModDir }.Concat(extra).ToArray());

        public (int Code, string Stdout, string Stderr) Run(params string[] args)
        {
            var dir = AppContext.BaseDirectory;
            var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "sf-mod-check.exe" : "sf-mod-check");
            var psi = File.Exists(exe) ? new ProcessStartInfo(exe) : new ProcessStartInfo("dotnet") { ArgumentList = { Path.Combine(dir, "sf-mod-check.dll") } };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["SFMODCHECK_CACHE_DIR"] = Path.Combine(TestSetup.RunDir, "exe-cache");
            psi.Environment.Remove("SFMODCHECK_MIRROR");   // 0.33.0: never the house Data-folder copy
            psi.Environment["TMP"] = psi.Environment["TEMP"] = psi.Environment["TMPDIR"] = Tmp;
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(120_000), "sf-mod-check didn't finish in 2 minutes");
            return (p.ExitCode, stdout.Result, stderr.Result);
        }
    }

    static List<string> Lines(string stdout) => stdout.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

    /// <summary>The record line of key (it starts with the FormKey, two spaces in).</summary>
    static string? LineOf(string stdout, FormKey key) => Lines(stdout).FirstOrDefault(l => l.StartsWith($"  {key}"));

    [Fact]
    public void Records_two_mods_hold_are_listed_with_the_winner_and_one_mod_alone_or_officials_only_are_not()
    {
        using var s = new Set();
        var (code, stdout, stderr) = s.Overrides();
        Assert.True(code == 0, stdout + stderr);
        // two or more mods overriding one vanilla record: the holders in load order, the last wins
        Assert.Equal($"  {s.SA} S_A: A.esm, B.esm, C.esm (wins)", LineOf(stdout, s.SA));
        Assert.Equal($"  {s.SMisc} S_Misc: A.esm, B.esm (wins)", LineOf(stdout, s.SMisc));
        // a mod's own new record that a second mod overrides counts both
        Assert.Equal($"  {s.ANew} A_New: A.esm (adds), B.esm (wins)", LineOf(stdout, s.ANew));
        // one mod alone (S_B: A only) and an official-only override (S_C: SFBGS003) are not listed
        Assert.Null(LineOf(stdout, s.SB));
        Assert.Null(LineOf(stdout, s.SC));
        Assert.Contains("KYWD (2 records)", stdout);
        Assert.Contains("MISC (1 record)", stdout);
        Assert.Contains("RESULT: 3 records held by 2 or more non-official plugins (KYWD 2, MISC 1)", stdout);
        // the types are sorted: KYWD before MISC
        Assert.True(stdout.IndexOf("KYWD (", StringComparison.Ordinal) < stdout.IndexOf("MISC (", StringComparison.Ordinal), stdout);
    }

    [Fact]
    public void Help_exits_0_and_the_top_level_help_names_overrides()
    {
        using var s = new Set();
        var (code, stdout, _) = s.Run("overrides", "--help");
        Assert.Equal(0, code);
        Assert.Contains("usage: sf-mod-check overrides", stdout);
        var (_, top, topErr) = s.Run("--help");
        Assert.Contains("sf-mod-check overrides", top + topErr);
    }
}
