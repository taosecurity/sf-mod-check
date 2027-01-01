// `copy --as-new` of dialogue lines that name a group (0.43.0, CopiedGroups.cs): a made-up topic in the shape of the game's own, whose group line has no
// words and holds the conditions of its lines.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class CopiedGroupsTests
{
    /// <summary>M_Topic holds the group line M_Group and two lines of the group; M_Strays holds a line of M_Group too, which is a fault. Each line has a
    /// condition with a link, which is stored after the group.</summary>
    /// <param name="more">that many more groups in M_Topic, M_Group1 with the line M_Line_1 and so on</param>
    static Game Talk(string file = "Mod.esm", int more = 0, bool deleted = false)
    {
        var game = new Game();
        game.Mod(file, PluginStyle.Full, b =>
        {
            b.Fill(2);
            var global = new Global(b.Mod) { EditorID = "M_Global", Data = 1f };
            b.Mod.Globals.Add(global);
            var quest = b.Mod.Quests.AddNew("M_Quest");
            DialogTopic Topic(string name, params string[] lines)
            {
                var topic = new DialogTopic(b.Mod) { EditorID = name, Quest = quest.ToLink<IQuestGetter>() };
                foreach (var line in lines)
                {
                    var asks = new GetGlobalValueConditionData();
                    asks.FirstParameter.Link.SetTo(global.FormKey);
                    topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = line, Conditions = [new ConditionFloat { Data = asks, ComparisonValue = 1 }] });
                }
                EditRemoveTests.ListLines(topic);
                quest.DialogTopics.Add(topic);
                return topic;
            }
            var talk = Topic("M_Topic", ["M_Group", "M_Line", "M_Line2", .. Enumerable.Range(1, more).SelectMany(i => new[] { $"M_Group{i}", $"M_Line_{i}" })]);
            var strays = Topic("M_Strays", "M_Stray");
            foreach (var line in talk.Responses.Skip(1).Take(2).Concat(strays.Responses)) line.DialogGroup.SetTo(talk.Responses[0].FormKey);
            for (int i = 3; i < talk.Responses.Count; i += 2) talk.Responses[i + 1].DialogGroup.SetTo(talk.Responses[i].FormKey);
            talk.Responses[0].IsDeleted = deleted;
        });
        return game;
    }

    static uint? GroupOf(Game game, string line) =>
        Record(New(game), line).Subrecords().Where(f => f.Sig == "GNAM").Select(f => (uint?)BitConverter.ToUInt32(f.Data)).SingleOrDefault();

    static (string Out, int Code) AsNew(Game game, string records, params string[] more)
    {
        var (code, stdout, stderr) = Copy(game, [.. records.Split(' ').SelectMany(r => new[] { "--record", r }), "--as-new", "--prefix", "N_", .. more]);
        Assert.True(code == 0 && File.Exists(New(game)), stdout + stderr);
        return (stdout, code);
    }

    [Fact]
    public void A_line_whose_group_stays_behind_gets_none_and_the_report_says_so()
    {
        using var game = Talk();
        var text = AsNew(game, "M_Quest M_Topic M_Line M_Line2 M_Global").Out;
        Assert.Null(GroupOf(game, "N_M_Line"));
        Assert.Null(GroupOf(game, "N_M_Line2"));
        var note = Assert.Single(text.Split('\n'), l => l.StartsWith("NOTE: "));
        Assert.Contains("the copies of INFO M_Line [", note);
        Assert.Contains("M_Line2 [", note);
        Assert.Contains("have no dialogue group, because the group ", note);
        Assert.Contains("The group's conditions and flags (who says its lines and when, and whether they play at random) don't count for them", note);
        Assert.Matches("To keep the group, copy it too: --record [0-9A-F]{6}:Mod.esm\\.", note);
        Assert.Contains("and without the dialogue group in 2 lines", text);
        Assert.Contains("proof check: passed", text);
        Assert.DoesNotContain("Mod.esm", GameData.HeaderMasters(New(game)));   // a group left behind needs no master
    }

    /// <summary>The group's line in the plugin, as `--record` takes it.</summary>
    static string GroupKey(Game game, string file) => $"{Records(Path.Combine(game.Data, file)).First(r => r.Type == "INFO").FormId & 0xFFFFFF:X6}:{file}";

    static (int Code, string Stdout, string Stderr) CopyFrom(Game game, string file, params string[] records) =>
        ExeTests.RunSplit(["copy", Path.Combine(game.Data, file), "--data", game.Data, "--out", New(game), "--quiet", "--as-new", "--prefix", "N_", .. records.SelectMany(r => new[] { "--record", r })]);

    static string Note(string text) => Assert.Single(text.Split('\n'), l => l.StartsWith("NOTE: ")).TrimEnd();

    /// <summary>The commands work as they are printed: from any folder, and with a space in the plugin's name.</summary>
    [Theory]
    [InlineData("Mod.esm")]
    [InlineData("My Mod.esm")]
    public void The_note_gives_the_path_of_the_plugin_and_quotes_names_with_a_space(string file)
    {
        using var game = Talk(file);
        var (code, stdout, stderr) = CopyFrom(game, file, "M_Topic", "M_Line");
        Assert.True(code == 0, stdout + stderr);
        var (note, group) = (Note(stdout), LinesCommand.Quoted(GroupKey(game, file)));
        Assert.Equal(file.Contains(' '), group.StartsWith('"'));
        Assert.Contains($"`sf-mod-check find {group} --plugin {LinesCommand.Quoted(Path.Combine(game.Data, file))} --full`", note);
        Assert.EndsWith($"To keep the group, copy it too: --record {group}.", note);
        var found = ExeTests.RunSplit("find", GroupKey(game, file), "--plugin", Path.Combine(game.Data, file), "--full", "--data", game.Data);
        Assert.True(found.Code == 0, found.Stdout + found.Stderr);
    }

    /// <summary>A mod that overrides a topic of its master can hold the master's group line too, and copy takes it from there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_masters_group_can_be_copied_too_when_the_plugin_holds_its_line(bool holds)
    {
        using var game = Talk();
        game.Mod("Over.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            using var g = new GameData(game.Data);
            g.Open("Base.esm");
            var quest = g.Open("Mod.esm").Quests.Single().DeepCopy();
            if (!holds) quest.DialogTopics[0].Responses.RemoveAt(0);   // the topic's list still names it
            b.Mod.Quests.Add(quest);
        }, ["Mod.esm"]);
        var (code, stdout, stderr) = CopyFrom(game, "Over.esm", "M_Topic", "M_Line");
        Assert.True(code == 0, stdout + stderr);
        var advice = $"To keep the group, copy it too: --record {GroupKey(game, "Mod.esm")}.";
        if (!holds) { Assert.DoesNotContain("copy it too", Note(stdout)); return; }
        Assert.EndsWith(advice, Note(stdout));
        File.Delete(New(game));
        (code, stdout, stderr) = CopyFrom(game, "Over.esm", "M_Topic", "M_Line", GroupKey(game, "Mod.esm"));
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(Record(New(game), "N_M_Group").FormId, GroupOf(game, "N_M_Line"));
    }

    [Fact]
    public void A_group_that_copy_refused_is_not_offered_again()
    {
        using var game = Talk(deleted: true);
        var (code, stdout, stderr) = CopyFrom(game, "Mod.esm", "M_Topic", "M_Line", GroupKey(game, "Mod.esm"));
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("NOT COPIED: INFO ", stdout);
        Assert.Contains("it is deleted", stdout);
        Assert.DoesNotContain("copy it too", Note(stdout));
    }

    [Theory]
    [InlineData(4, null)]
    [InlineData(5, "NOTE: 1 line of 1 more group has no dialogue group either: with --json, withoutGroup names each line and its group.")]
    [InlineData(7, "NOTE: 3 lines of 3 more groups have no dialogue group either: with --json, withoutGroup names each line and its group.")]
    public void The_report_names_five_groups_and_counts_the_rest(int more, string? rest)
    {
        using var game = Talk(more: more);
        var notes = AsNew(game, "M_Topic M_Line " + string.Join(' ', Enumerable.Range(1, more).Select(i => $"M_Line_{i}"))).Out.Split('\n').Select(l => l.TrimEnd()).Where(l => l.StartsWith("NOTE: ")).ToList();
        Assert.Equal(5, notes.Count(n => n.Contains("has no dialogue group, because the group ")));
        Assert.Equal(rest == null ? 5 : 6, notes.Count);
        if (rest != null) Assert.Equal(rest, notes[^1]);
    }

    [Fact]
    public void Json_names_the_line_and_its_group()
    {
        using var game = Talk();
        using var json = JsonDocument.Parse(AsNew(game, "M_Topic M_Line", "--json").Out);
        var line = Assert.Single(json.RootElement.GetProperty("withoutGroup").EnumerateArray());
        Assert.Equal("M_Line", line.GetProperty("editorId").GetString());
        Assert.EndsWith(":New.esm", line.GetProperty("newFormKey").GetString());
        Assert.EndsWith(":Mod.esm", line.GetProperty("group").GetString());
        Assert.NotEqual(line.GetProperty("formKey").GetString(), line.GetProperty("group").GetString());
    }

    [Theory]
    [InlineData("M_Topic M_Group M_Line")]   // the group is copied into the topic too, and the new line names the copy
    [InlineData("M_Line")]                   // the line stays in its topic, and so does its group
    public void A_group_in_the_same_topic_stays(string records)
    {
        using var game = Talk();
        var text = Copy(game, [.. records.Split(' ').SelectMany(r => new[] { "--record", r }), "--as-new", "--prefix", "N_"]).Stdout;
        Assert.DoesNotContain("NOTE: ", text);
        var group = GroupOf(game, "N_M_Line");
        if (records != "M_Line") Assert.Equal(Record(New(game), "N_M_Group").FormId, group);
        else Assert.Equal("Mod.esm", GameData.HeaderMasters(New(game))[(int)(group!.Value >> 24)]);
    }

    /// <summary>The group's line is copied, but into another topic: naming the copy would be the fault again, and copying it once more is no help.</summary>
    [Fact]
    public void A_group_of_another_topic_is_left_behind_too()
    {
        using var game = Talk();
        var text = AsNew(game, "M_Topic M_Strays", "--with-children").Out;
        Assert.Null(GroupOf(game, "N_M_Stray"));
        Assert.Equal(Record(New(game), "N_M_Group").FormId, GroupOf(game, "N_M_Line"));
        Assert.DoesNotContain("copy it too", Assert.Single(text.Split('\n'), l => l.StartsWith("NOTE: ")));
    }
}
