// 0.38.1: `diff` and `diff --renamed` compare a link that Mutagen gives as a number, as bytes or shifted by the record it names. Before, a build with one
// more master had false changes (its numbers follow the new master list), and a link that kept its old number, which names the new master's record now, was
// not seen when the record's bytes were the same. Each test runs the built program.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using static SfModCheck.Tests.HiddenLinksTests;

namespace SfModCheck.Tests;

public class DiffLinksTests
{
    static byte[] Id(uint id) => BitConverter.GetBytes(id);

    /// <summary>Fields with one link each: the record, the bytes for a link, and the field's name in a report.</summary>
    static readonly (string Record, string Sig, Func<uint, byte[]> Data, string Field)[] Places =
    [
        ("B_Misc", "DSDL", Id, "Destructible"), ("B_Ref", "XSAD", n => [.. Id(n), 1, 2, 3, .. new byte[10]], "ShipArrival"),
        ("B_Ref", "XSL1", n => [.. Id(1), .. Id(n), .. Id(1), .. Id(9), .. Id(8)], "SnapLinks"), ("B_Ref", "XNSE", n => Spline(("Start", n), ("End", 0x801)), "XNSE"),
        ("D_Quest", "CTDA", n => Condition(961, 0, n, 0), "DialogConditions"), ("B_Msg", "INAM", Id, "INAM"), ("D_Weather", "CLDC", Id, "CLDC"),
        ("D_Line", "TPIC", Id, "TPIC"), ("D_Line", "TROI", Id, "TROI"), ("D_Map", "NVMI", n => [.. Id(0x801), .. new byte[20], .. Id(0), .. Id(0), .. Id(0), .. Traversals(n)], "MapInfos"),
    ];

    static byte[] Traversals(uint link)
    {
        var end = SfModCheck.Tests.Bytes.Traversal(0x800, 0x801);
        Id(0x801).CopyTo(end, 4 + 4); Id(0x801).CopyTo(end, 4 + 8); Id(link).CopyTo(end, 4 + 60 + 1 + 8);   // the cell, the traversal record, the parent cell
        return end;
    }

    /// <summary>Mod.esm with its own keyword 000801 and these fields. The masters after Base.esm all have a record 000801 too.</summary>
    /// <param name="link">the stored number, by that of the plugin's own first record</param>
    static string Build(Game game, int version, Func<uint, uint> link, string[]? masters = null, Action<PatchLinksTests.Builder>? more = null, uint voice = 0, PluginStyle style = PluginStyle.Full, params string[] only)
    {
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(4);
            b.Top<MiscItem>("B_Misc"); b.Top<Message>("B_Msg"); b.Mod.Weathers.AddNew("D_Weather"); b.Ref();
            var quest = b.Mod.Quests.AddNew("D_Quest");
            quest.DialogConditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() });
            var topic = new DialogTopic(b.Mod) { EditorID = "D_Topic", Quest = quest.ToLink<IQuestGetter>() };
            var line = new DialogResponses(b.Mod) { EditorID = "D_Line" };
            line.Responses.Add(new DialogResponse { ResponseText = "Words.", WEMFile = voice });
            topic.Responses.Add(line);
            quest.DialogTopics.Add(topic);
            b.Mod.NavigationMeshInfoMaps.AddNew("D_Map").MapInfos.Add(new NavigationMapInfo { NavigationMesh = new FormLink<INavigationMeshGetter>(FormKey.Factory("000801:Base.esm")), Data = new byte[20], Unknown = Traversals(0x801) });
            more?.Invoke(b);
        }, masters, [.. Places.Where(p => only.Length == 0 || only.Contains(p.Sig)).Select(p => (p.Record, p.Sig, (Func<uint, byte[]>)(own => p.Data(link(own)))))]);
        var path = Path.Combine(game.Sub($"v{version}"), "Mod.esm");
        File.Move(Path.Combine(game.Data, "Mod.esm"), path);
        return path;
    }

    static Game WithExtra(PluginStyle style = PluginStyle.Full)
    {
        var game = new Game();
        game.Mod("Extra.esm", style, b => b.Fill(4));
        return game;
    }

    static (int Code, string Text) Diff(Game game, string old, string now, params string[] more)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit(["diff", old, now, "--data", game.Data, .. more]);
        return (code, stdout.Replace("\r", "") + stderr);
    }

    static void NoneChanged(string text, bool renamed) => Assert.True(ExeTests.ResultLine(text).Contains(renamed ? ", 0 changed; 1 plugin header change" : " 0 removed, 0 changed, 0 renumbered,"), text);

    /// <summary>The report names the two records a field links to.</summary>
    static void Names(string text, string field, string from, string to) => Assert.True(text.Split('\n').Any(l => l.TrimStart().StartsWith(field)
        && l.Contains(from) && l.Contains("-> " + to, StringComparison.OrdinalIgnoreCase)), $"{field}: {text}");

    static readonly string[][] Modes = [["--max", "0"], ["--renamed", "--max", "0"]];

    [Fact]
    public void A_link_that_follows_a_new_master_is_no_change_and_one_left_behind_is()
    {
        using var game = WithExtra();
        var old = Build(game, 1, own => own | 0x801);
        var follows = Build(game, 2, own => own | 0x801, ["Extra.esm"]);
        var left = Build(game, 3, _ => 0x01000801, ["Extra.esm"]);
        foreach (var mode in Modes)
        {
            var (code, text) = Diff(game, old, follows, mode);
            Assert.True(code == 1, text);   // the new master
            NoneChanged(text, mode.Length == 3);
            Assert.DoesNotContain("may be a link", text);
            (code, text) = Diff(game, old, left, mode);
            Assert.True(code == 1, text);
            Assert.True(ExeTests.ResultLine(text).Contains($" {Places.DistinctBy(p => p.Record).Count()} changed"), text);
            foreach (var p in Places) Names(text, p.Field, "000801:Mod.esm", "000801:Extra.esm");
        }
    }

    /// <summary>The released plain `diff` (0.37.0) called both a change: the voice file numbers and the navmesh map of a plugin that only got a master.</summary>
    [Fact]
    public void Voice_files_and_the_navmesh_map_of_a_plugin_with_one_more_master_are_the_same()
    {
        using var game = WithExtra();
        var old = Build(game, 1, own => own | 0x801, voice: 0x01ABCDEF, only: "NVMI");
        var now = Build(game, 2, own => own | 0x801, ["Extra.esm"], voice: 0x02ABCDEF, only: "NVMI");
        var left = Build(game, 3, own => own | 0x801, ["Extra.esm"], voice: 0x01ABCDEF, only: "NVMI");
        foreach (var renamed in new[] { false, true })
        {
            string[] mode = renamed ? ["--renamed"] : [];
            NoneChanged(Diff(game, old, now, mode).Text, renamed);
            var (_, text) = Diff(game, old, left, mode);
            Assert.True(ExeTests.ResultLine(text).Contains(" 1 changed") && text.Contains("WEMFile") && text.Contains("voice file ABCDEF:Mod.esm -> voice file ABCDEF:Extra.esm"), text);
        }
        // a byte compare lists each of them, and its help says so
        var raw = Diff(game, old, now, "--raw").Text;
        Assert.Contains(" 2 differ;", ExeTests.ResultLine(raw));
        Assert.Contains("link that Mutagen gives as a", ExeTests.RunSplit(["diff", "--help"]).Stdout.Replace("\r", ""));
    }

    /// <summary>The lookup can take long, so a line on stderr says that it starts.</summary>
    [Fact]
    public void A_line_says_that_the_lookup_starts()
    {
        using var game = WithExtra();
        var (old, now) = (Build(game, 1, own => own | 0x801, only: "DSDL"), Build(game, 2, own => own | 0x801, ["Extra.esm"], only: "DSDL"));
        foreach (var mode in Modes)
        {
            string[] args = ["diff", old, now, "--data", game.Data, .. mode];
            var (_, stdout, stderr) = ExeTests.RunSplit(args);
            Assert.Matches(@"(?m)^comparing the links of \d+ records? against the new master list and FormIDs\.\.\.", stderr);
            Assert.DoesNotContain("comparing the links", stdout + ExeTests.RunSplit([.. args, "--quiet"]).Stderr + ExeTests.RunSplit(["diff", old, old, "--data", game.Data, .. mode]).Stderr);
        }
    }

    /// <summary>The lookup is slow, so a record of the new build that is the old one with every link followed isn't looked up again. One with a link left
    /// behind is.</summary>
    [Fact]
    public void Only_a_record_whose_links_did_not_all_follow_is_looked_up_again()
    {
        using var game = WithExtra();
        var old = Build(game, 1, own => own | 0x801);
        var (follow, left) = (Build(game, 2, own => own | 0x801, ["Extra.esm"]), Build(game, 3, own => 0x01000801, ["Extra.esm"], only: "DSDL"));
        var without = Build(game, 4, own => own | 0x801, only: "DSDL");
        foreach (var mode in Modes)
        {
            var (_, text) = Diff(game, old, follow, [.. mode, "--verbose"]);
            NoneChanged(text, mode.Length == 3);
            Assert.Matches(@"the links of 0 record\(s\) are looked up; [1-9]\d* are the old records with their links followed", text);
            (_, text) = Diff(game, without, left, [.. mode, "--verbose"]);
            Names(text, mode.Length == 3 ? "Destructible.DSDL" : "Destructible", "000801:Mod.esm", "000801:Extra.esm");
            Assert.Matches(@"the links of 1 record\(s\) are looked up; [1-9]\d* are the old records with their links followed", text);
        }
    }

}
