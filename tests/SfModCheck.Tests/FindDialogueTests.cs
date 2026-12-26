// sf-mod-check find --full on dialogue (0.22.0, item A): a topic (DIAL) lists its lines (INFO children) with the plugin
// that wins each one and each response's number, text, emotion and face-animation fields; an INFO's own tree shows
// those fields under Mutagen's names. Made-up plugins only. The DIAL list fails on 0.21.0 (no "lines:" block, no
// "infos" JSON key); the INFO tree test passes there too (the fields already printed: it only needed a test).
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class FindDialogueTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>FdBase.esm (full): keywords AnimFaceArchetypeHappy and FD_Face, idle FD_Idle, quest FD_Quest with topic
    /// FD_Topic holding FD_InfoA (two responses: "Made-up hello." with emotion Happy, emotion out 50, face archetype
    /// FD_Face and NPC animation FD_Idle; "Made-up second line.") and FD_InfoB (one response "Made-up bye.").
    /// FdMod.esm (light, master FdBase.esm) overrides FD_InfoB with the text "Made-up bye, changed.". Plugins.txt lists
    /// both. Mods\ holds the same FdMod.esm for --plugin runs (its master found through --masters-dir Data).</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data, PluginsTxt;
        public readonly FormKey Topic, InfoA, InfoB, Happy, Face;

        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("FdBase.esm", PluginStyle.Full, "test", "made-up base");
            var happy = b.Keywords.AddNew("AnimFaceArchetypeHappy");
            var face = b.Keywords.AddNew("FD_Face");
            var idle = b.IdleAnimations.AddNew("FD_Idle");
            Happy = happy.FormKey; Face = face.FormKey;
            var quest = b.Quests.AddNew("FD_Quest");
            var topic = new DialogTopic(b) { EditorID = "FD_Topic", Quest = quest.ToLink<IQuestGetter>(), Category = DialogTopic.CategoryEnum.Misc, Subtype = DialogTopic.SubtypeEnum.Custom };
            quest.DialogTopics.Add(topic);
            Topic = topic.FormKey;
            var a = new DialogResponses(b) { EditorID = "FD_InfoA" };
            var first = new DialogResponse { ResponseText = "Made-up hello.", WEMFile = 0x101, EmotionOut = 50 };
            first.Emotion.SetTo(happy);
            first.Animation = new Animation();
            first.Animation.FaceArchetype.SetTo(face);
            first.Animation.NpcAnimation.SetTo(idle);
            a.Responses.Add(first);
            a.Responses.Add(new DialogResponse { ResponseText = "Made-up second line.", WEMFile = 0x102 });
            topic.Responses.Add(a);
            InfoA = a.FormKey;
            var bi = new DialogResponses(b) { EditorID = "FD_InfoB" };
            bi.Responses.Add(new DialogResponse { ResponseText = "Made-up bye.", WEMFile = 0x103 });
            topic.Responses.Add(bi);
            InfoB = bi.FormKey;
            using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);

            var m = Plugin.New("FdMod.esm", PluginStyle.Light, "test", "made-up mod");
            using (var g = new GameData(Data))
            {
                var baseMod = g.Open("FdBase.esm");
                var bq = baseMod.Quests.First();
                var q = m.Quests.GetOrAddAsOverride(bq);
                q.DialogTopics.Clear(); q.Scenes.Clear();
                var t = (DialogTopic)bq.DialogTopics.First().DeepCopy();
                t.Responses.Clear();
                var over = (DialogResponses)bq.DialogTopics.First().Responses.First(i => i.EditorID == "FD_InfoB").DeepCopy();
                over.Responses[0].ResponseText = "Made-up bye, changed.";
                t.Responses.Add(over);
                q.DialogTopics.Add(t);
                PluginWriter.Write(m, Data, g, NoGap);
            }
            PluginsTxt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(PluginsTxt, ["*FdBase.esm", "*FdMod.esm"]);
            if (Environment.GetEnvironmentVariable("SFMODCHECK_FIND_DIALOGUE_KEEP") is { Length: > 0 } keep)
            {
                Directory.CreateDirectory(Path.Combine(keep, "Data"));
                foreach (var f in Directory.EnumerateFiles(Data)) File.Copy(f, Path.Combine(keep, "Data", Path.GetFileName(f)), true);
                File.Copy(PluginsTxt, Path.Combine(keep, "Plugins.txt"), true);
            }
        }

        public (int Code, string Stdout, string Stderr) Find(params string[] args) =>
            ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--data", Data, "--plugins", PluginsTxt]).ToArray());

        public (int Code, string Stdout, string Stderr) FindPlugin(params string[] args) =>
            ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--plugin", Path.Combine(Data, "FdMod.esm"), "--data", Data]).ToArray());
    }

    [Fact]
    public void Lines_block_cap_counts_the_infos_it_leaves_out()
    {
        var mod = Plugin.New("FdCap.esm", PluginStyle.Full, "test", "made-up");
        var quest = mod.Quests.AddNew("FC_Quest");
        var topic = new DialogTopic(mod) { EditorID = "FC_Topic", Quest = quest.ToLink<IQuestGetter>() };
        for (int i = 0; i < 5; i++)
        {
            var info = new DialogResponses(mod) { EditorID = $"FC_Info{i}" };
            info.Responses.Add(new DialogResponse { ResponseText = $"Made-up line {i}." });
            topic.Responses.Add(info);
        }
        var old = TopicInfos.MaxListed;
        TopicInfos.MaxListed = 3;
        try
        {
            var plugin = new SfModCheck.Conflict.PluginInfo(0, "FdCap.esm", false, [], null!);
            var infos = TopicInfos.Collect([(plugin, topic)], l => $"[{l.FormKey}]", null);
            Assert.Equal(5, infos.Total);
            var lines = TopicInfos.Lines(infos);
            Assert.Contains("  lines: 5 INFOs (winning copies)", lines);
            Assert.Contains("    ... and 2 more INFOs not shown (--max 0 shows them all)", lines);
            Assert.Equal(5, TopicInfos.Lines(infos, new(all: true)).Count(l => l.StartsWith("    FC_Info", StringComparison.Ordinal)));
            Assert.Equal(3, lines.Count(l => l.StartsWith("    FC_Info", StringComparison.Ordinal)));
            var json = TopicInfos.Json(infos, 4);
            Assert.Equal(4, json["records"]!.AsArray().Count);
            Assert.Equal(1, (int)json["notShown"]!);
        }
        finally { TopicInfos.MaxListed = old; }
    }

    [Fact]
    public void A_line_its_winner_deletes_is_marked_deleted_in_text_and_json()
    {
        // Code review round 1: a deleted INFO was listed like a live line.
        var mk = ModKey.FromFileName("FdBase.esm");
        var t = new TopicLines();
        t.Records.Add(new TopicLine(new FormKey(mk, 0x801), "FD_Live", "FdBase.esm", [new TopicResponse(1, "Made-up hello.", new())], null));
        t.Records.Add(new TopicLine(new FormKey(mk, 0x802), null, "FdMod.esm", [], null, Deleted: true));
        var text = string.Join("\n", TopicInfos.Lines(t));
        Assert.Contains("FD_Live [000801:FdBase.esm], winner FdBase.esm\n", text + "\n");
        Assert.Contains("(no EditorID) [000802:FdBase.esm], winner FdMod.esm (DELETED by its winner: the game doesn't use this line)", text);
        var recs = JsonDocument.Parse(TopicInfos.Json(t).ToJsonString()).RootElement.GetProperty("records");
        Assert.False(recs[0].TryGetProperty("deleted", out _));
        Assert.True(recs[1].GetProperty("deleted").GetBoolean());
    }

    [Fact]
    public void A_partial_form_winner_with_no_responses_keeps_the_earlier_copys_lines()
    {
        // Code review round 3: a partial-form INFO override (a condition change only) showed "(no responses)",
        // though the game merges it with the copy before it and keeps that copy's lines.
        var mod = Plugin.New("FdPart.esm", PluginStyle.Full, "test", "made-up");
        var quest = mod.Quests.AddNew("FP_Quest");
        var topic = new DialogTopic(mod) { EditorID = "FP_Topic", Quest = quest.ToLink<IQuestGetter>() };
        var info = new DialogResponses(mod) { EditorID = "FP_Info" };
        info.Responses.Add(new DialogResponse { ResponseText = "Made-up partial line." });
        topic.Responses.Add(info);
        var over = topic.DeepCopy();
        over.Responses[0].Responses.Clear();
        over.Responses[0].MajorRecordFlagsRaw |= 0x4000;
        var full = topic.DeepCopy();
        full.Responses[0].Responses.Clear();
        var basePlugin = new SfModCheck.Conflict.PluginInfo(0, "FdPart.esm", false, [], null!);
        var modPlugin = new SfModCheck.Conflict.PluginInfo(1, "FdPartMod.esm", false, [], null!);

        var t = TopicInfos.Collect([(basePlugin, topic), (modPlugin, over)], l => $"[{l.FormKey}]", null);
        var line = Assert.Single(t.Records);
        Assert.Equal("FdPartMod.esm", line.Winner);
        Assert.Equal("FdPart.esm", line.LinesFrom);
        Assert.Equal("Made-up partial line.", Assert.Single(line.Responses).Text);
        Assert.Contains(TopicInfos.Lines(t), l => l.EndsWith("winner FdPartMod.esm (a partial form; its lines come from FdPart.esm)", StringComparison.Ordinal));
        var rec = JsonDocument.Parse(TopicInfos.Json(t).ToJsonString()).RootElement.GetProperty("records")[0];
        Assert.Equal("FdPart.esm", rec.GetProperty("linesFrom").GetString());

        // a full (not partial) override with no responses still wins with none
        var t2 = TopicInfos.Collect([(basePlugin, topic), (modPlugin, full)], l => $"[{l.FormKey}]", null);
        Assert.Empty(Assert.Single(t2.Records).Responses);
        Assert.Null(t2.Records[0].LinesFrom);
    }

    [Fact]
    public void A_partial_form_winner_keeps_its_own_EditorID_and_an_earlier_copys_shared_lines()
    {
        // Code review round 4: the merged line showed the earlier copy's EditorID, and a partial form over an INFO that
        // uses shared lines (SharedDialog) showed "(no responses)".
        var mod = Plugin.New("FdPart2.esm", PluginStyle.Full, "test", "made-up");
        var quest = mod.Quests.AddNew("FQ_Quest");
        var topic = new DialogTopic(mod) { EditorID = "FQ_Topic", Quest = quest.ToLink<IQuestGetter>() };
        var source = new DialogResponses(mod) { EditorID = "FQ_Source" };
        var info = new DialogResponses(mod) { EditorID = "FQ_Info" };
        info.SharedDialog.SetTo(source);
        topic.Responses.Add(info);
        var over = topic.DeepCopy();
        over.Responses[0].SharedDialog.Clear();
        over.Responses[0].EditorID = "FQ_InfoRenamed";
        over.Responses[0].MajorRecordFlagsRaw |= 0x4000;
        var basePlugin = new SfModCheck.Conflict.PluginInfo(0, "FdPart2.esm", false, [], null!);
        var modPlugin = new SfModCheck.Conflict.PluginInfo(1, "FdPart2Mod.esm", false, [], null!);

        var t = TopicInfos.Collect([(basePlugin, topic), (modPlugin, over)], l => $"[{l.FormKey}]", null);
        var line = Assert.Single(t.Records);
        Assert.Equal("FdPart2Mod.esm", line.Winner);
        Assert.Equal("FQ_InfoRenamed", line.EditorId);
        Assert.Equal("FdPart2.esm", line.LinesFrom);
        Assert.Equal($"[{source.FormKey}]", line.SharedFrom);
        Assert.DoesNotContain(TopicInfos.Lines(t), l => l.Contains("(no responses)", StringComparison.Ordinal));
    }

    [Fact]
    public void A_partial_form_winner_with_no_EditorID_keeps_the_earlier_copys_EditorID()
    {
        // Code review round 5: a bare partial form (no EDID, no lines) showed "(no EditorID)".
        var mod = Plugin.New("FdPart3.esm", PluginStyle.Full, "test", "made-up");
        var quest = mod.Quests.AddNew("FQ_Quest");
        var topic = new DialogTopic(mod) { EditorID = "FQ_Topic", Quest = quest.ToLink<IQuestGetter>() };
        var info = new DialogResponses(mod) { EditorID = "FQ_Info" };
        info.Responses.Add(new DialogResponse { ResponseText = "made-up line" });
        topic.Responses.Add(info);
        var over = topic.DeepCopy();
        over.Responses[0].Responses.Clear();
        over.Responses[0].EditorID = null;
        over.Responses[0].MajorRecordFlagsRaw |= 0x4000;
        var over2 = topic.DeepCopy();   // a partial form that keeps its lines but has no EditorID
        over2.Responses[0].EditorID = null;
        over2.Responses[0].MajorRecordFlagsRaw |= 0x4000;
        var p0 = new SfModCheck.Conflict.PluginInfo(0, "FdPart3.esm", false, [], null!);
        var p1 = new SfModCheck.Conflict.PluginInfo(1, "FdPart3Mod.esm", false, [], null!);

        var t = TopicInfos.Collect([(p0, topic), (p1, over)], l => $"[{l.FormKey}]", null);
        var line = Assert.Single(t.Records);
        Assert.Equal("FQ_Info", line.EditorId);
        Assert.Equal("FdPart3.esm", line.LinesFrom);
        Assert.Contains(TopicInfos.Lines(t), l => l.Contains("FQ_Info [", StringComparison.Ordinal));
        var rec = JsonDocument.Parse(TopicInfos.Json(t).ToJsonString()).RootElement.GetProperty("records")[0];
        Assert.Equal("FQ_Info", rec.GetProperty("editorId").GetString());

        var t2 = TopicInfos.Collect([(p0, topic), (p1, over2)], l => $"[{l.FormKey}]", null);
        Assert.Equal("FQ_Info", Assert.Single(t2.Records).EditorId);
        Assert.Null(t2.Records[0].LinesFrom);
    }
}
