// sf-mod-check 0.32.0: leftovers from the 0.31.1 relay baton's "For the review" list. Made-up plugins only.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class Leftovers0320Tests
{
    /// <summary>check --ini with a file that isn't there (or a folder) stops with exit 2 and says which; 0.31.1 skipped it
    /// with only a log line and exited 0, so a mistyped INI name checked the assets without that INI's archives. A real
    /// INI still runs.</summary>
    [Fact]
    public void Check_with_a_hand_given_ini_that_is_not_there_exits_2()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var p = Plugin.New("IniMod.esm", PluginStyle.Full, "test", "made-up plugin");
        p.Keywords.AddNew("INI_Keyword");
        using (var g = new GameData(data)) PluginWriter.Write(p, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        var plugin = Path.Combine(data, "IniMod.esm");
        var missing = Path.Combine(s.Dir, "Missing.ini");

        var (code, stdout, stderr) = ExeTests.RunSplit("check", plugin, "--data", data, "--ini", missing);
        Assert.Equal(2, code);
        Assert.Contains($"can't use --ini {missing}: no such file.", stderr);
        Assert.Contains("RESULT: CANNOT CHECK (the --ini file Missing.ini: no such file)", stdout);

        (code, stdout, stderr) = ExeTests.RunSplit("check", plugin, "--data", data, "--ini", s.Sub("Folder.ini"));
        Assert.Equal(2, code);
        Assert.Contains("that is a folder, not an INI file", stderr);

        var real = Path.Combine(s.Dir, "Real.ini");
        File.WriteAllLines(real, ["[Archive]", "bInvalidateOlderFiles=1"]);
        (code, stdout, stderr) = ExeTests.RunSplit("check", plugin, "--data", data, "--ini", real);
        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain("--ini", stderr);
    }
}
