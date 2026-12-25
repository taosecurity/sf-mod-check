// 0.37.1: a record that equals the base game's undoes a later master's change. When nothing else in the plugin needs that master, clean dropped it, the
// record became an ITM, the check proof failed and nothing was kept. Made-up plugins, cleaned by the built program.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class CleanUndoneMasterTests
{
    /// <summary>Cleans Late.esm; its records (EditorIDs) and masters afterwards, and what the run printed.</summary>
    static (List<string> Records, List<string> Masters, string Out, string Folder) Cleaned(Game game)
    {
        var folder = Path.Combine(game.Dir, "cleaned");
        var (code, stdout, stderr) = ExeTests.RunSplit(["clean", Path.Combine(game.Data, "Late.esm"), "--data", game.Data, "--out", folder]);
        Assert.True(code == 0, stdout + stderr);
        var path = Path.Combine(folder, "Late.esm");
        return (RawPlugin.Read(path).Records().Select(PatchLinksTests.Edid).Order().ToList(), RawHeader.Read(path)!.Masters, stdout, folder);
    }

    static void Value(PatchLinksTests.Builder b, int value) => b.Top<MiscItem>("B_Misc").Value = value;

    [Theory]
    [InlineData("B_Misc")]
    [InlineData("B_Ref")]   // a placed object: its cell stays with it
    public void A_master_whose_change_the_plugin_undoes_stays(string record)
    {
        using var game = new Game();
        game.Mod("Mid.esm", PluginStyle.Full, b => { if (record == "B_Misc") Value(b, 9); else b.Ref().Scale = 2; });
        game.Mod("Late.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            if (record == "B_Misc") b.Top<MiscItem>(record); else b.Ref();
            b.Top<ObjectEffect>("B_Ench");   // a true ITM, still removed
        }, ["Mid.esm"]);
        var (records, masters, stdout, folder) = Cleaned(game);
        Assert.Contains(record, records);
        Assert.DoesNotContain("B_Ench", records);
        Assert.Equal(["Base.esm", "Mid.esm"], masters);
        Assert.Contains("  masters dropped: none", stdout);
        Assert.Contains($"  master kept: Mid.esm: the plugin undoes its change to {record} [", stdout);
        Assert.Contains("`Mid.esm` was kept: the plugin undoes its change to", File.ReadAllText(Path.Combine(folder, "clean-report.md")));

        var (_, json, _) = ExeTests.RunSplit(["clean", Path.Combine(game.Data, "Late.esm"), "--data", game.Data, "--out", folder + "-json", "--json"]);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("Mid.esm", doc.RootElement.GetProperty("plugins")[0].GetProperty("mastersKept")[0].GetProperty("master").GetString());
    }

    /// <summary>Only the master whose version wins stays: not one that changed the record before it, one whose change the plugin
    /// replaces with its own, or one that shares no record with the plugin.</summary>
    [Fact]
    public void Masters_nobody_needs_still_go()
    {
        using var game = new Game();
        game.Mod("First.esm", PluginStyle.Full, b => Value(b, 7));
        game.Mod("Mid.esm", PluginStyle.Full, b => { Value(b, 9); b.Top<Hazard>("B_Hazard").Name = "Mid"; });
        game.Mod("Replaced.esm", PluginStyle.Full, b => b.Top<Spell>("B_Spell").Name = "Theirs");
        game.Mod("Apart.esm", PluginStyle.Full, b => b.Top<ObjectEffect>("B_Ench").Name = "Theirs");
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc"); b.Top<Hazard>("B_Hazard"); b.Top<Spell>("B_Spell").Name = "Mine"; },
            ["First.esm", "Mid.esm", "Replaced.esm", "Apart.esm"]);
        var (records, masters, stdout, _) = Cleaned(game);
        Assert.Equal(["B_Hazard", "B_Misc", "B_Spell", "Late_K0"], records);
        Assert.Equal(["Base.esm", "Mid.esm"], masters);
        Assert.Contains("master kept: Mid.esm: the plugin undoes its changes to 2 records, e.g. ", stdout);
        Assert.DoesNotContain("master kept: First.esm", stdout);
    }

    /// <summary>The kept master's own master stays too, though the plugin doesn't use it.</summary>
    [Fact]
    public void Its_own_master_stays_with_it()
    {
        using var game = new Game();
        game.Mod("First.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Mid.esm", PluginStyle.Full, b => Value(b, 9), ["First.esm"]);
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc"); b.Top<ObjectEffect>("B_Ench"); }, ["First.esm", "Mid.esm"]);
        var (records, masters, _, _) = Cleaned(game);
        Assert.Equal(["B_Misc", "Late_K0"], records);
        Assert.Equal(["Base.esm", "First.esm", "Mid.esm"], masters);
    }

    /// <summary>The change can be one of a master's own master, which the plugin doesn't list: the reason names the file that made it.</summary>
    [Fact]
    public void The_reason_names_the_file_whose_change_is_undone()
    {
        using var game = new Game();
        game.Mod("Hidden.esm", PluginStyle.Full, b => Value(b, 9));
        game.Mod("Mid.esm", PluginStyle.Full, b => b.Fill(1), ["Hidden.esm"]);
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc"); b.Top<ObjectEffect>("B_Ench"); }, ["Mid.esm"]);
        var (records, masters, stdout, _) = Cleaned(game);
        Assert.Equal(["B_Misc", "Late_K0"], records);
        Assert.Equal(["Base.esm", "Mid.esm"], masters);
        Assert.Contains("  master kept: Mid.esm: the plugin undoes the change of its master Hidden.esm to B_Misc [", stdout);
    }

    /// <summary>A cleaned load order shares its open masters between plugins (SharedMasters).</summary>
    [Fact]
    public void A_whole_load_order_too()
    {
        using var game = new Game();
        game.Mod("Mid.esm", PluginStyle.Full, b => Value(b, 9));
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc"); b.Top<ObjectEffect>("B_Ench"); }, ["Mid.esm"]);
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*Mid.esm", "*Late.esm"]);
        var folder = Path.Combine(game.Dir, "all");
        var (code, stdout, stderr) = ExeTests.RunSplit(["clean", "--all", "--plugins", txt, "--data", game.Data, "--out", folder]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("master kept: Mid.esm", stdout);
        Assert.Equal(["Base.esm", "Mid.esm"], RawHeader.Read(Path.Combine(folder, "Late.esm"))!.Masters);
    }

    /// <summary>First.esm's header spells the master in other letter case, and in such a run that name is the one it was opened by.</summary>
    [Fact]
    public void A_master_spelled_in_other_letter_case_stays_too()
    {
        using var game = new Game();
        game.Mod("Mid.esm", PluginStyle.Full, b => Value(b, 9));
        game.Mod("First.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<Spell>("B_Spell").Name = "First"; }, ["Mid.esm"]);
        var first = Path.Combine(game.Data, "First.esm");
        var bytes = File.ReadAllBytes(first);
        "mid.esm"u8.CopyTo(bytes.AsSpan(bytes.AsSpan().IndexOf("Mid.esm"u8)));
        File.WriteAllBytes(first, bytes);
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc"); b.Top<ObjectEffect>("B_Ench"); }, ["Mid.esm"]);
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*Mid.esm", "*First.esm", "*Late.esm"]);
        var folder = Path.Combine(game.Dir, "all");
        var (code, stdout, stderr) = ExeTests.RunSplit(["clean", "--all", "--plugins", txt, "--data", game.Data, "--out", folder]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["Base.esm", "Mid.esm"], RawHeader.Read(Path.Combine(folder, "Late.esm"))!.Masters);
    }
}
