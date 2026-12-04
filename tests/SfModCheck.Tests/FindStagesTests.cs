// sf-mod-check find --stages (0.30.0): a quest's stages (index, flags, log entries with text, note and conditions) and
// objectives (index, flags, text, targets) from the winning copy, in text and JSON; another record type is refused with
// exit 2, and so is --stages with --type of another type or with the --plugin listing. Made-up plugins only. Every test
// here fails on 0.29.0 ("unknown option --stages").
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class FindStagesTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>SqBase.esm (full): keyword SQ_Keyword; quest SQ_Quest "Made-up quest" with
    ///   stage 10 [RunOnStart]: log entry 0 "Made-up start." (note "Made-up note."), log entry 1 [CompleteQuest]
    ///                          "Made-up end." with the condition GetStageDone(SQ_Quest, 10) == 1
    ///   stage 20: no log entries
    ///   objective 10 "Made-up objective.", target alias 0 [Hostile] with GetStageDone(SQ_Quest, 10) == 0
    ///   objective 20 [OrWithPrevious] "Made-up second objective."
    /// SqMod.esm (light, master SqBase.esm) overrides SQ_Quest: stage 10's first log entry reads "Made-up start,
    /// changed." and it adds stage 30. Plugins.txt lists both. Mods\SqMod.esm is the same plugin for --plugin runs.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data, PluginsTxt;
        public readonly FormKey Quest, Keyword;

        static ConditionFloat StageDone(FormKey q, int stage, float value)
        {
            var d = new GetStageDoneConditionData { SecondParameter = stage };
            d.FirstParameter.Link.SetTo(q);
            return new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = value, Data = d };
        }

        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("SqBase.esm", PluginStyle.Full, "test", "made-up base");
            var kw = b.Keywords.AddNew("SQ_Keyword");
            Keyword = kw.FormKey;
            var quest = b.Quests.AddNew("SQ_Quest");
            quest.Name = "Made-up quest";
            Quest = quest.FormKey;
            var s10 = new QuestStage { Index = 10, Flags = QuestStage.Flag.RunOnStart };
            s10.LogEntries.Add(new QuestLogEntry { Entry = "Made-up start.", Note = "Made-up note." });
            var end = new QuestLogEntry { Entry = "Made-up end.", Flags = QuestLogEntry.Flag.CompleteQuest };
            end.Conditions.Add(StageDone(Quest, 10, 1));
            s10.LogEntries.Add(end);
            quest.Stages.Add(s10);
            quest.Stages.Add(new QuestStage { Index = 20 });
            var o10 = new QuestObjective { Index = 10, DisplayText = "Made-up objective." };
            var target = new QuestObjectiveTarget { AliasID = 0, Flags = Mutagen.Bethesda.Starfield.Quest.TargetFlag.Hostile };
            target.Conditions.Add(StageDone(Quest, 10, 0));
            o10.Targets.Add(target);
            quest.Objectives.Add(o10);
            quest.Objectives.Add(new QuestObjective { Index = 20, Flags = QuestObjective.Flag.OrWithPrevious, DisplayText = "Made-up second objective." });
            using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);

            var m = Plugin.New("SqMod.esm", PluginStyle.Light, "test", "made-up mod");
            using (var g = new GameData(Data))
            {
                var bq = g.Open("SqBase.esm").Quests.First();
                var q = m.Quests.GetOrAddAsOverride(bq);
                q.DialogTopics.Clear(); q.Scenes.Clear();
                q.Stages[0].LogEntries[0].Entry = "Made-up start, changed.";
                q.Stages.Add(new QuestStage { Index = 30 });
                PluginWriter.Write(m, Data, g, NoGap);
            }
            PluginsTxt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(PluginsTxt, ["*SqBase.esm", "*SqMod.esm"]);
        }

        public (int Code, string Stdout, string Stderr) Find(params string[] args) =>
            ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--data", Data, "--plugins", PluginsTxt]).ToArray());

        public (int Code, string Stdout, string Stderr) FindPlugin(params string[] args) =>
            ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--plugin", Path.Combine(Data, "SqBase.esm"), "--data", Data]).ToArray());
    }

    static string Norm(string s) => s.Replace("\r", "");

    [Fact]
    public void Stages_lists_stages_log_entries_conditions_and_objectives_from_the_winning_copy()
    {
        using var game = new Game();
        var (code, stdout, stderr) = game.Find("SQ_Quest", "--stages");
        Assert.True(code == 0, stdout + stderr);
        var text = Norm(stdout);
        Assert.Contains($"SQ_Quest [{game.Quest}] QUST \"Made-up quest\"", text);
        Assert.Contains("  winner: SqMod.esm\n", text);
        Assert.Contains("  stages: 3 (from the winning copy in SqMod.esm, which overrides SqBase.esm)\n", text);
        Assert.Contains("    stage 10 [RunOnStart]\n", text);
        Assert.Contains("      log entry 0: \"Made-up start, changed.\"\n", text);
        Assert.DoesNotContain("\"Made-up start.\"", text);   // the losing copy's text
        Assert.Contains("        note: \"Made-up note.\"\n", text);
        Assert.Contains("      log entry 1 [CompleteQuest]: \"Made-up end.\"\n", text);
        Assert.Contains($"        condition: GetStageDone(SQ_Quest [{game.Quest}], 10) == 1 (run on Subject)\n", text);
        Assert.Contains("    stage 20\n      (no log entries)\n", text);
        Assert.Contains("    stage 30\n", text);
        Assert.Contains("  objectives: 2\n", text);
        Assert.Contains("    objective 10: \"Made-up objective.\"\n", text);
        Assert.Contains("      target: alias 0 [Hostile]\n", text);
        Assert.Contains($"        condition: GetStageDone(SQ_Quest [{game.Quest}], 10) == 0 (run on Subject)\n", text);
        Assert.Contains("    objective 20 [OrWithPrevious]: \"Made-up second objective.\"\n", text);
        Assert.DoesNotContain("  fields:", text);   // --stages replaces the fields block
        Assert.Contains("RESULT: FOUND 1 record (", text);

        (code, stdout, stderr) = game.Find("SQ_Quest", "--stages", "--json");
        Assert.True(code == 0, stdout + stderr);
        using var doc = JsonDocument.Parse(stdout);
        var match = doc.RootElement.GetProperty("matches")[0];
        Assert.True(match.TryGetProperty("fields", out _));   // the JSON keeps its keys
        var st = match.GetProperty("stages");
        Assert.Equal("SqMod.esm", st.GetProperty("source").GetString());
        Assert.Equal("SqBase.esm", st.GetProperty("overrides")[0].GetString());
        var stages = st.GetProperty("stages");
        Assert.Equal(3, stages.GetArrayLength());
        Assert.Equal(10, stages[0].GetProperty("index").GetInt32());
        Assert.Equal("RunOnStart", stages[0].GetProperty("flags")[0].GetString());
        var logs = stages[0].GetProperty("logEntries");
        Assert.Equal(2, logs.GetArrayLength());
        Assert.Equal(0, logs[0].GetProperty("number").GetInt32());
        Assert.Equal("Made-up start, changed.", logs[0].GetProperty("text").GetString());
        Assert.Equal("Made-up note.", logs[0].GetProperty("note").GetString());
        Assert.Equal("CompleteQuest", logs[1].GetProperty("flags")[0].GetString());
        Assert.Equal($"GetStageDone(SQ_Quest [{game.Quest}], 10) == 1 (run on Subject)", logs[1].GetProperty("conditions")[0].GetString());
        Assert.Equal(0, stages[1].GetProperty("logEntries").GetArrayLength());
        var objs = st.GetProperty("objectives");
        Assert.Equal(2, objs.GetArrayLength());
        Assert.Equal("Made-up objective.", objs[0].GetProperty("text").GetString());
        Assert.Equal(0, objs[0].GetProperty("targets")[0].GetProperty("alias").GetInt32());
        Assert.Equal("Hostile", objs[0].GetProperty("targets")[0].GetProperty("flags")[0].GetString());
        Assert.Equal("OrWithPrevious", objs[1].GetProperty("flags")[0].GetString());

        // without --stages: the fields block and no stages key, as in 0.29.0
        (code, stdout, _) = game.Find("SQ_Quest");
        Assert.Equal(0, code);
        Assert.Contains("  fields:", stdout);
        Assert.DoesNotContain("  stages:", stdout);
        (code, stdout, _) = game.Find("SQ_Quest", "--json");
        using var plain = JsonDocument.Parse(stdout);
        Assert.False(plain.RootElement.GetProperty("matches")[0].TryGetProperty("stages", out _));
    }

    [Fact]
    public void Stages_with_plugin_reads_that_plugins_copy_and_names_no_override()
    {
        using var game = new Game();
        var (code, stdout, stderr) = game.FindPlugin("SQ_Quest", "--stages");
        Assert.True(code == 0, stdout + stderr);
        var text = Norm(stdout);
        Assert.Contains("  stages: 2 (from the winning copy in SqBase.esm)\n", text);
        Assert.Contains("      log entry 0: \"Made-up start.\"\n", text);
    }

    [Fact]
    public void Stages_refuses_another_record_type_with_exit_2()
    {
        using var game = new Game();
        var (code, stdout, stderr) = game.Find("SQ_Keyword", "--stages");
        Assert.Equal(2, code);
        Assert.Contains("SQ_Keyword is a KYWD record, and --stages reads only a quest (QUST).", stderr);
        Assert.Contains("RESULT: CANNOT CHECK (--stages needs a quest, and SQ_Keyword is a KYWD record)", stdout);

        (code, stdout, stderr) = game.Find("SQ_Keyword", "--stages", "--json");
        Assert.Equal(2, code);
        using var doc = JsonDocument.Parse(stdout);
        Assert.Equal("cannot run", doc.RootElement.GetProperty("result").GetString());

        (code, _, stderr) = game.Find("SQ_Quest", "--stages", "--type", "KYWD");
        Assert.Equal(2, code);
        Assert.Contains("--stages reads a quest (QUST), so it doesn't go with --type KYWD", stderr);

        (code, _, stderr) = game.FindPlugin("--stages");
        Assert.Equal(2, code);
        Assert.Contains("--stages looks at one quest", stderr);

        (code, _, stderr) = game.Find("--stages", "--type", "QUST", "--where", "Name exists");
        Assert.Equal(2, code);
        Assert.Contains("--stages doesn't go with --where", stderr);
    }
}
