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

    /// <summary>With the same masters a changed link still names both records, where Mutagen's own value or HiddenNumbers tells.</summary>
    [Fact]
    public void A_changed_link_is_shown_as_a_link()
    {
        using var game = WithExtra();
        var (old, now) = (Build(game, 1, own => own | 0x801), Build(game, 2, own => own | 0x802));
        foreach (var mode in Modes)
        {
            var (code, text) = Diff(game, old, now, mode);
            Assert.True(code == 1, text);
            foreach (var p in Places.Where(p => p.Sig is "DSDL" or "XSAD" or "XSL1" or "XNSE" or "CTDA")) Names(text, p.Field, "000801:Mod.esm", "000802:Mod.esm");
        }
    }

    /// <summary>A record that changed elsewhere isn't said to have another link too.</summary>
    [Fact]
    public void Only_the_real_change_of_a_record_is_named()
    {
        using var game = WithExtra();
        static void Change(PatchLinksTests.Builder b)
        {
            b.Mod.MiscItems.Single().Value = 77; b.Mod.Messages.Single().Name = "New"; b.Ref().Scale = 3; b.Mod.Quests.Single().Name = "New";
            b.Mod.Quests.Single().DialogTopics.Single().Responses.Single().Prompt = "New"; b.Mod.NavigationMeshInfoMaps.Single().NavMeshVersion = 9;
            b.Mod.Weathers.Single().TransDelta = 9;
        }
        var (old, now) = (Build(game, 1, own => own | 0x801), Build(game, 2, own => own | 0x801, ["Extra.esm"], Change));
        foreach (var mode in Modes)
        {
            var (_, text) = Diff(game, old, now, mode);
            foreach (var p in Places)
            {
                Assert.True(text.Contains(" " + p.Record), text);   // it is listed
                Assert.False(text.Split('\n').Any(l => l.TrimStart() is var line && line.StartsWith(p.Field) && ":[.".Contains(line[p.Field.Length])), p.Field + text);
            }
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

    /// <summary>A record whose stored fields can't be read is named, and the links of the others are still looked up.</summary>
    [Fact]
    public void A_damaged_record_does_not_stop_the_others()
    {
        using var game = WithExtra();
        var old = Build(game, 1, own => own | 0x801);
        File.Copy(Build(game, 2, own => own | 0x801, ["Extra.esm"]), Path.Combine(game.Data, "Mod.esm"));
        game.Damage("Mod.esm", "D_Weather");
        foreach (var mode in Modes)
        {
            var (code, text) = Diff(game, old, Path.Combine(game.Data, "Mod.esm"), mode);
            Assert.True(code == (mode.Length == 3 ? 2 : 1), text);
            Assert.True(text.Contains(mode.Length == 3 ? "D_Weather: its stored fields can't be read" : "D_Weather: CLDC"), text);
            foreach (var p in Places.Where(p => p.Record != "D_Weather")) Assert.False(text.Contains(" " + p.Record), text);
        }
    }

    /// <summary>A plugin made light stores its own records under other numbers.</summary>
    [Fact]
    public void Such_links_are_the_same_in_a_plugin_that_became_light()
    {
        using var game = WithExtra();
        var (old, light) = (Build(game, 1, own => own | 0x801), Build(game, 2, own => own | 0x801, style: PluginStyle.Light));
        Assert.Equal(["01080001", "010800FE"], new[] { old, light }.Select(p => Convert.ToHexString(Field(p, "B_Msg", "INAM"))));
        NoneChanged(Diff(game, old, light).Text, false);
        NoneChanged(Diff(game, old, light, "--renamed").Text, true);
        var other = Build(game, 3, own => own | 0x802, style: PluginStyle.Light);
        Names(Diff(game, old, other, "--max", "0").Text, "INAM", "000801:Mod.esm", "000802:Mod.esm");
        Names(Diff(game, old, other, "--renamed", "--max", "0").Text, "INAM", "000801:Mod.esm", "000802:Mod.esm");
    }

    /// <summary>A voice file number past the end of the masters is read as the plugin's own, as such a FormID is.</summary>
    [Fact]
    public void A_voice_file_number_past_the_masters_stays_the_same_when_a_master_takes_the_gap()
    {
        using var game = WithExtra();
        var old = Build(game, 1, own => own | 0x801, voice: 0x02ABCDEF);
        var now = Build(game, 2, own => own | 0x801, ["Extra.esm"], voice: 0x02ABCDEF);
        NoneChanged(Diff(game, old, now).Text, false);
        NoneChanged(Diff(game, old, now, "--renamed").Text, true);
    }

    /// <summary>With --renamed a hidden link follows the plugin's and a master's new name, and a record's new FormID.</summary>
    [Fact]
    public void Such_links_follow_a_rename_and_a_new_FormID()
    {
        using var game = WithExtra();
        game.Mod("Other.esm", PluginStyle.Full, b => b.Fill(4));
        static void Build(PatchLinksTests.Builder b, int between)
        {
            b.Mod.Keywords.AddNew("K0");
            for (int i = 0; i < between; i++) b.Mod.Keywords.AddNew($"New{i}");
            b.Mod.Keywords.AddNew("K1");
            b.Top<MiscItem>("B_Misc"); b.Ref();
        }
        string Version(int version, int between, Func<uint, uint> link, string name = "Mod.esm", string[]? masters = null) => DiffStoredTests.Version(game, version, b => Build(b, between), masters, name,
            ("B_Misc", "DSDL", own => Id(link(own))), ("B_Ref", "XSAD", own => [.. Id(link(own)), 1, 2, 3, .. new byte[10]]), ("B_Ref", "XSL1", own => [.. Id(1), .. Id(link(own)), .. Id(0)]));
        var old = Version(1, 0, own => own | 0x801);
        var (_, text) = Diff(game, old, Version(2, 2, own => own | 0x803, "NewMod.esm"), "--renamed");
        Assert.True(ExeTests.ResultLine(text).Contains(", 0 changed; 1 with a new FormID"), text);
        (_, text) = Diff(game, old, Version(3, 2, own => own | 0x801, "NewMod.esm"), "--renamed");   // New0 has the number now
        Assert.True(ExeTests.ResultLine(text).Contains(", 2 changed; 1 with a new FormID"), text);
        Assert.Contains("SnapLinks", text);
        Assert.Contains("ShipArrival", text);
        Assert.Contains("000801:Mod.esm K1 -> 000801:NewMod.esm New0", text);

        var before = Version(4, 0, _ => 0x01000801, masters: ["Extra.esm"]);
        var after = Version(5, 0, _ => 0x01000801, masters: ["Other.esm"]);
        Assert.Equal(0, Diff(game, before, after, "--renamed", "--map", "Extra.esm=Other.esm").Code);
        File.Delete(Path.Combine(game.Data, "Extra.esm"));   // only the renamed master is left
        (var code, text) = Diff(game, before, after, "--renamed", "--map", "Extra.esm=Other.esm");
        Assert.True(code == 0, text);
        File.Copy(Path.Combine(game.Data, "Other.esm"), Path.Combine(game.Data, "Extra.esm"));
        Assert.Contains(", 2 changed; 2 plugin header changes", ExeTests.ResultLine(Diff(game, before, after, "--renamed").Text));
    }

    /// <summary>A mod with what `build` adds and these fields, moved to a folder of its own under a name of its own.</summary>
    static string Made(Game game, string folder, Action<PatchLinksTests.Builder> build, string[]? masters = null, PluginStyle style = PluginStyle.Full, string name = "Mod.esm",
        params (string Record, string Sig, Func<uint, byte[]> Data)[] fields)
    {
        game.Mod("Mod.esm", style, b => { b.Fill(4); build(b); }, masters, fields);
        var path = Path.Combine(game.Sub(folder), name);
        File.Move(Path.Combine(game.Data, "Mod.esm"), path);
        return path;
    }

    static void Line(PatchLinksTests.Builder b, uint voice)
    {
        var quest = b.Mod.Quests.AddNew("D_Quest");
        var topic = new DialogTopic(b.Mod) { EditorID = "D_Topic", Quest = quest.ToLink<IQuestGetter>() };
        var line = new DialogResponses(b.Mod) { EditorID = "D_Line" };
        line.Responses.Add(new DialogResponse { ResponseText = "Words.", WEMFile = voice });
        topic.Responses.Add(line);
        quest.DialogTopics.Add(topic);
    }

    /// <summary>A light plugin's voice file number has two forms: the plugin's place, and FE, which means any light plugin. With other masters or another name
    /// both stay the same file, and another master's file is a change.</summary>
    [Fact]
    public void A_light_plugins_voice_file_is_the_same_in_both_forms()
    {
        using var game = WithExtra(PluginStyle.Light);
        game.Mod("Full.esm", PluginStyle.Full, b => b.Fill(4));
        string Version(int n, uint voice, string[]? masters = null, string name = "Mod.esm") => Made(game, "f" + n, b => Line(b, voice), masters, PluginStyle.Light, name);
        var (place, form) = (Version(1, 0x01ABCDEF), Version(2, 0xFEABCDEF));
        foreach (var now in new[] { Version(3, 0xFEABCDEF, ["Full.esm"]), Version(4, 0x02ABCDEF, ["Full.esm"]), Version(5, 0xFEABCDEF, ["Extra.esm"]) })
            foreach (var old in new[] { place, form })
            {
                NoneChanged(Diff(game, old, now).Text, false);
                NoneChanged(Diff(game, old, now, "--renamed").Text, true);
            }
        NoneChanged(Diff(game, form, Version(6, 0xFEABCDEF, ["Full.esm"], "NewMod.esm"), "--renamed").Text, true);
        NoneChanged(Diff(game, place, Version(7, 0xFEABCDEF, ["Full.esm"], "NewMod.esm"), "--renamed").Text, true);
        var left = Version(8, 0x01ABCDEF, ["Full.esm"]);
        foreach (var mode in Modes) Names(Diff(game, form, left, mode).Text, mode.Length == 3 ? "Responses[0].WEMFile" : "Responses", "voice file ABCDEF:Mod.esm", "voice file ABCDEF:Full.esm");
    }

    /// <summary>A plugin's name is one name in upper and lower case.</summary>
    [Fact]
    public void A_masters_name_in_another_case_is_no_change()
    {
        using var game = WithExtra();
        var old = Made(game, "a", b => Line(b, 0x01ABCDEF), ["Extra.esm"]);
        var now = Path.Combine(game.Sub("b"), "Mod.esm");
        var bytes = File.ReadAllBytes(old);
        "eXTRA"u8.CopyTo(bytes.AsSpan(bytes.AsSpan().IndexOf("Extra.esm"u8)));
        File.WriteAllBytes(now, bytes);
        foreach (var mode in Modes) Assert.True(Diff(game, old, now, mode) is (0, _), Diff(game, old, now, mode).Text);
    }

    /// <summary>A perk names its records in a text, so its bytes stay the same when the number means another record.</summary>
    [Fact]
    public void A_link_left_behind_in_a_perks_text_is_a_change()
    {
        using var game = WithExtra();
        static void Perk(PatchLinksTests.Builder b) =>
            b.Mod.Perks.AddNew("D_Perk").Ranks.Add(new PerkRank { Activities = new ExtendedList<Activity> { new Activity { ATAN = "Actor Value", Configuration = $"{{\"Stream\":[\"{0x01000801}\"]}}" } } });
        var (old, left) = (Made(game, "a", Perk), Made(game, "b", Perk, ["Extra.esm"]));
        foreach (var mode in Modes) Names(Diff(game, old, left, mode).Text, "Ranks[0].Activities[0].Configuration", "000801:Mod.esm", "000801:Extra.esm");
    }

    /// <summary>A size of 1 and the letters of the field before it are no link, although together they look like one into the new master.</summary>
    [Fact]
    public void A_record_with_the_same_bytes_and_no_moved_link_is_the_same()
    {
        using var game = WithExtra();
        static void Topic(PatchLinksTests.Builder b) => Line(b, 0);
        (string, string, Func<uint, byte[]>) one = ("D_Topic", "ZZZZ", _ => [0]);
        var old = Made(game, "a", Topic, style: PluginStyle.Medium, fields: one);
        var now = Made(game, "b", Topic, ["Extra.esm"], PluginStyle.Medium, "NewMod.esm", one);
        var (_, text) = Diff(game, old, now);
        Assert.DoesNotContain("D_Topic", text);
        // nor is a whole field of four bytes that the lookup doesn't find to be a link
        (string, string, Func<uint, byte[]>) misc = ("D_Topic", "ZZZZ", _ => Id(0x01000801));
        (_, text) = Diff(game, Made(game, "c", Topic, style: PluginStyle.Medium, fields: misc), Made(game, "d", Topic, ["Extra.esm"], PluginStyle.Medium, "NewMod.esm", misc));
        Assert.DoesNotContain("D_Topic", text);
    }

    /// <summary>With the same masters, a list of snap links that comes or goes as a whole shows as any other list does.</summary>
    [Fact]
    public void Snap_links_added_as_a_whole_are_shown_as_added()
    {
        using var game = WithExtra();
        var without = Made(game, "a", b => b.Ref());
        var with = Made(game, "b", b => b.Ref(), fields: ("B_Ref", "XSL1", own => [.. Id(1), .. Id(own | 0x801), .. Id(1), .. Id(9), .. Id(8)]));
        Assert.Contains("SnapLinks: added: [SnapLink{", Diff(game, without, with).Text);
        Assert.Contains("SnapLinks: removed: [SnapLink{", Diff(game, with, without).Text);
        Assert.Contains("\"kind\": \"added\"", Diff(game, without, with, "--json").Text);
    }

    /// <summary>A changed record with a condition that is too short is listed with the field that can't be read.</summary>
    [Fact]
    public void A_changed_record_that_mutagen_cannot_read_is_listed()
    {
        using var game = WithExtra();
        static void Quest(PatchLinksTests.Builder b, string name)
        {
            var quest = b.Mod.Quests.AddNew("D_Quest");
            quest.Name = name;
            quest.DialogConditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() });
        }
        (string, string, Func<uint, byte[]>) cut = ("D_Quest", "CTDA", _ => new byte[10]);
        var (code, text) = Diff(game, Made(game, "a", b => Quest(b, "Old"), fields: cut), Made(game, "b", b => Quest(b, "New"), ["Extra.esm"], fields: cut));
        Assert.True(code == 1 && text.Contains("DialogConditions (unreadable)") && text.Contains("\"Old\" -> \"New\""), text);
    }

    /// <summary>A link that Mutagen gives as a plain number and only LinkPlaces knows: the first two numbers of XVL2.</summary>
    [Fact]
    public void A_renumbered_link_that_mutagen_gives_as_a_plain_number_is_no_change()
    {
        using var game = WithExtra();
        (string, string, Func<uint, byte[]>) Volume(uint id) => ("B_Ref", "XVL2", own => [.. Id(own | id), .. Id(own | id), .. Id(own | id), .. Id(own | id), .. new byte[69]]);
        var old = Made(game, "a", b => b.Ref(), fields: Volume(0x801));
        var now = Made(game, "b", b => b.Ref(), ["Extra.esm"], fields: Volume(0x801));
        var scaled = Made(game, "c", b => b.Ref().Scale = 3, ["Extra.esm"], fields: Volume(0x801));
        var other = Made(game, "d", b => b.Ref(), ["Extra.esm"], fields: Volume(0x802));
        foreach (var mode in Modes)
        {
            NoneChanged(Diff(game, old, now, mode).Text, mode.Length == 3);
            var (_, text) = Diff(game, old, scaled, mode);
            Assert.True(text.Contains("Scale: ") && !text.Contains("VolumeData"), text);
            Assert.Contains("VolumeData", Diff(game, old, other, mode).Text);
        }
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

    /// <summary>A number in the medium form names nothing in a plugin without a medium master. With one it can name a record, and then the record isn't the
    /// same, although its bytes are.</summary>
    [Fact]
    public void A_broken_link_that_names_a_record_under_the_new_masters_is_a_change()
    {
        using var game = WithExtra(PluginStyle.Medium);
        var (old, now) = (Build(game, 1, _ => 0xFD000803), Build(game, 2, _ => 0xFD000803, ["Extra.esm"]));
        foreach (var mode in Modes)
        {
            var text = Diff(game, old, now, mode).Text;
            foreach (var record in Places.Select(p => p.Record).Distinct()) Assert.True(text.Contains(" " + record), $"{record}: {text}");
        }
    }

    /// <summary>Without a master the links can't be looked up. The ones Mutagen's values show are still compared by record, and the rest is said.</summary>
    [Fact]
    public void A_missing_master_is_named_when_a_number_may_be_a_link()
    {
        using var game = WithExtra();
        var (old, now) = (Build(game, 1, own => own | 0x801, only: "TPIC"), Build(game, 2, own => own | 0x801, ["Extra.esm"], only: "TPIC"));
        var (oldMisc, nowMisc) = (Build(game, 3, own => own | 0x801, only: "DSDL"), Build(game, 4, own => own | 0x801, ["Extra.esm"], only: "DSDL"));
        File.Delete(Path.Combine(game.Data, "Extra.esm"));
        var (_, text) = Diff(game, old, now);
        Assert.Contains("  note: 1 record holds a number that may be a link and names another record in the other version, because the masters changed. It couldn't be told whether it is a link (its master Extra.esm wasn't found)", text);
        (_, text) = Diff(game, oldMisc, nowMisc);
        Assert.DoesNotContain("may be a link", text);
        NoneChanged(text, false);
        var (code, renamed) = Diff(game, old, now, "--renamed");
        Assert.True(code == 2, renamed);
        Assert.Contains("INFO 000807:Mod.esm D_Line", renamed);
    }
}
