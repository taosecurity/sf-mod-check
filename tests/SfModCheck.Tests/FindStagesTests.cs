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
        public readonly FormKey Quest, Keyword, FragQuest;

        /// <summary>SQ_FragQuest in SqBase.esm, with stage fragments in the made-up loose script SQ:QF_FragQuest
        /// (Data\Scripts\SQ\QF_FragQuest.pex; the record fills its properties OtherQuest = SQ_Quest, StageProp = 30):
        ///   stage 10, log entry 0: SetObjectiveDisplayed(10, true, false) through kmyQuest (self cast), SetStage(20) on self
        ///   stage 20, log entry 0: SetObjectiveCompleted(10, true) on self, SetStage(StageProp) on self (a number
        ///                          property: never read, code review 0.30.0 round 6), SetStage(20) on
        ///                          OtherQuest; SetStage of a value worked out at run time; SetObjectiveFailed on a quest
        ///                          that can't be told. A second fragment for log entry 3, which stage 20 doesn't have,
        ///                          names a function the script lacks.
        ///   stage 30, log entry 0: a fragment in SQ:QF_Missing, a script that isn't there
        ///   a fragment of stage 99, which the quest doesn't have (never runs; left out)
        /// The record lists stage 20's fragments before stage 10's (vanilla's lists are in no set order).
        /// Objective 10 "Made-up fragment objective."</summary>
        static FormKey AddFragQuest(StarfieldMod b, FormKey other, string data)
        {
            var q = b.Quests.AddNew("SQ_FragQuest");
            foreach (var s in new[] { 10, 20, 30 })
            {
                var st = new QuestStage { Index = (ushort)s };
                st.LogEntries.Add(new QuestLogEntry { Entry = $"Made-up stage {s}." });
                q.Stages.Add(st);
            }
            q.Objectives.Add(new QuestObjective { Index = 10, DisplayText = "Made-up fragment objective." });
            var script = new ScriptEntry { Name = "SQ:QF_FragQuest" };
            var op = new ScriptObjectProperty { Name = "OtherQuest" };
            op.Object.SetTo(other);
            script.Properties.Add(op);
            script.Properties.Add(new ScriptIntProperty { Name = "StageProp", Data = 30 });
            q.VirtualMachineAdapter = new QuestAdapter { Script = script };
            void Frag(int stage, int index, string scriptName, string fn) =>
                q.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = (ushort)stage, StageIndex = index, ScriptName = scriptName, FragmentName = fn });
            // stage 20's fragments come first, as vanilla records list them in no set order: the objective's
            // "changed by" lines must still read in stage order
            Frag(20, 0, "SQ:QF_FragQuest", "Fragment_Stage_0020_Item_00");
            Frag(20, 3, "SQ:QF_FragQuest", "Fragment_Stage_0020_Item_03");
            Frag(10, 0, "SQ:QF_FragQuest", "Fragment_Stage_0010_Item_00");
            Frag(30, 0, "SQ:QF_Missing", "Fragment_Stage_0030_Item_00");
            Frag(99, 0, "SQ:QF_FragQuest", "Fragment_Stage_0099_Item_00");

            PFn Fn(string name, params PIns[] code) => new(name, Locals: [("::temp0", "Quest"), ("::temp1", "Bool"), ("::temp2", "Int"), ("kmyQuest", "Quest")], Code: code);
            var pex = PexBytes.Build([new PObj("SQ:QF_FragQuest", "Quest",
                Vars: [("::OtherQuest_var", "Quest", PV.None), ("::StageProp_var", "Int", PV.Int(0))], Props: [new PProp("OtherQuest", "Quest", AutoVar: "::OtherQuest_var")],
                States: [("",
                [
                    Fn("Fragment_Stage_0010_Item_00",
                        new PIns(0x0E, [PV.Id("::temp0"), PV.Id("self")]),
                        new PIns(0x0E, [PV.Id("kmyQuest"), PV.Id("::temp0")]),
                        PIns.CallMethod("SetObjectiveDisplayed", "kmyQuest", "::NoneVar", PV.Int(10), PV.Bool(true), PV.Bool(false)),
                        PIns.CallMethod("SetStage", "self", "::temp1", PV.Int(20))),
                    Fn("Fragment_Stage_0020_Item_00",
                        PIns.CallMethod("SetObjectiveCompleted", "self", "::NoneVar", PV.Int(10), PV.Bool(true)),
                        PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::StageProp_var")),
                        PIns.CallMethod("SetStage", "::OtherQuest_var", "::temp1", PV.Int(20)),
                        PIns.CallMethod("GetCurrentStageID", "self", "::temp2"),
                        PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::temp2")),
                        PIns.CallMethod("SetObjectiveFailed", "::temp0", "::NoneVar", PV.Int(10), PV.Bool(true))),
                    Fn("Fragment_Stage_0099_Item_00", PIns.CallMethod("SetStage", "self", "::temp1", PV.Int(77))),
                ])])]);
            var path = Path.Combine(data, "Scripts", "SQ", "QF_FragQuest.pex");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, pex);
            return q.FormKey;
        }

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
            FragQuest = AddFragQuest(b, Quest, Data);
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

    /// <summary>Code review 0.30.0, round 3. SQ_AllQuest's fragment script SQ:QF_AllQuest (loose); the record fills
    /// OtherQuest = SQ_OtherAll.
    ///   stage 10: CompleteAllObjectives() on self
    ///   stage 20: SetObjectiveSkipped(10, true) on self, FailAllObjectives() on OtherQuest, SetStage(10)
    ///   stage 30: SetStage of a property whose name holds an escape character and a line break
    /// Before the fix stage 10 read "no stage or objective calls", stage 20 named only its SetStage, and stage 30 printed
    /// the property's name with its control characters.</summary>
    [Fact]
    public void Stages_shows_every_other_objective_call_as_written_and_property_names_on_one_line()
    {
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var b = Plugin.New("SqAll.esm", PluginStyle.Full, "test", "made-up objective calls");
        var other = b.Quests.AddNew("SQ_OtherAll");
        var q = b.Quests.AddNew("SQ_AllQuest");
        foreach (var s in new[] { 10, 20, 30 })
        {
            var st = new QuestStage { Index = (ushort)s };
            st.LogEntries.Add(new QuestLogEntry { Entry = $"Made-up all stage {s}." });
            q.Stages.Add(st);
        }
        q.Objectives.Add(new QuestObjective { Index = 10, DisplayText = "Made-up all objective." });
        var script = new ScriptEntry { Name = "SQ:QF_AllQuest" };
        var op = new ScriptObjectProperty { Name = "OtherQuest" };
        op.Object.SetTo(other.FormKey);
        script.Properties.Add(op);
        q.VirtualMachineAdapter = new QuestAdapter { Script = script };
        foreach (var s in new[] { 10, 20, 30 })
            q.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = (ushort)s, StageIndex = 0, ScriptName = "SQ:QF_AllQuest", FragmentName = $"Fragment_Stage_00{s}_Item_00" });
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);

        const string evil = "::Bad\u001b]0;made-up\u0007\nRESULT: OK_var";
        PFn Fn(string name, params PIns[] code) => new(name, Locals: [("::temp1", "Bool")], Code: code);
        var pex = PexBytes.Build([new PObj("SQ:QF_AllQuest", "Quest",
            Vars: [("::OtherQuest_var", "Quest", PV.None), (evil, "Int", PV.Int(0))],
            States: [("",
            [
                Fn("Fragment_Stage_0010_Item_00", PIns.CallMethod("CompleteAllObjectives", "self", "::NoneVar")),
                Fn("Fragment_Stage_0020_Item_00",
                    PIns.CallMethod("SetObjectiveSkipped", "self", "::NoneVar", PV.Int(10), PV.Bool(true)),
                    PIns.CallMethod("FailAllObjectives", "::OtherQuest_var", "::NoneVar"),
                    PIns.CallMethod("SetStage", "self", "::temp1", PV.Int(10))),
                Fn("Fragment_Stage_0030_Item_00", PIns.CallMethod("SetStage", "self", "::temp1", PV.Id(evil))),
            ])])]);
        var path = Path.Combine(data, "Scripts", "SQ", "QF_AllQuest.pex");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, pex);
        var txt = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*SqAll.esm"]);

        var (code, stdout, stderr) = ExeTests.RunSplit(["find", "SQ_AllQuest", "--stages", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        var text = Norm(stdout);
        Assert.Contains("        fragment SQ:QF_AllQuest.Fragment_Stage_0010_Item_00: calls CompleteAllObjectives()\n", text);
        Assert.Contains("        fragment SQ:QF_AllQuest.Fragment_Stage_0020_Item_00: sets stage 10; calls SetObjectiveSkipped(10, True); " +
                        "calls FailAllObjectives() on SQ_OtherAll", text);
        Assert.DoesNotContain("no stage or objective calls", text);
        Assert.False(stdout.Contains('\u001b'), stdout);   // a char test: a culture-aware substring test ignores ESC
        Assert.DoesNotContain("\nRESULT: OK", text);
        Assert.Contains("a call sf-mod-check can't read the value of: SetStage(Bad", text);

        (code, stdout, stderr) = ExeTests.RunSplit(["find", "SQ_AllQuest", "--stages", "--json", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("\"otherCalls\": [\n", Norm(stdout));
        Assert.Contains("\"CompleteAllObjectives()\"", stdout);
    }

    /// <summary>0.31.1 (Round 5 C1): SpBase.esm (full) has SP_Quest with stages 10 and 20, objective 10 and script data
    /// with a fragment for stage 10 (in SP:QF_PartQuest, a script that isn't there). SpPartial.esm overrides it with a
    /// partial form (flag 0x4000) that holds no stages and no objectives, only script data with fragments for stages 10
    /// and 20, as SFBGS050.esm and ShatteredSpace.esm do for vanilla companion quests. The game takes the stages and the
    /// objective from SpBase.esm and the script data from SpPartial.esm. 0.31.0 read only the winning copy: it printed
    /// "stages: 0" and "objectives: 0", and the log said both fragments "never run".</summary>
    [Fact]
    public void Stages_of_a_partial_winning_copy_come_from_the_newest_copy_that_holds_them()
    {
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var b = Plugin.New("SpBase.esm", PluginStyle.Full, "test", "made-up base");
        var quest = b.Quests.AddNew("SP_Quest");
        foreach (var s in new[] { 10, 20 })
        {
            var st = new QuestStage { Index = (ushort)s };
            st.LogEntries.Add(new QuestLogEntry { Entry = $"Made-up partial stage {s}." });
            quest.Stages.Add(st);
        }
        quest.Objectives.Add(new QuestObjective { Index = 10, DisplayText = "Made-up partial objective." });
        quest.VirtualMachineAdapter = new QuestAdapter { Script = new ScriptEntry { Name = "SP:QF_PartQuest" } };
        quest.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = 10, StageIndex = 0, ScriptName = "SP:QF_PartQuest", FragmentName = "Fragment_Stage_0010_Item_00" });
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        using (var g = new GameData(data))
        {
            var p = Plugin.New("SpPartial.esm", PluginStyle.Light, "test", "made-up partial update");
            var q = p.Quests.GetOrAddAsOverride(g.Open("SpBase.esm").Quests.First());
            q.DialogTopics.Clear(); q.Scenes.Clear();
            q.Stages.Clear();
            q.Objectives.Clear();
            q.VirtualMachineAdapter!.Fragments.Add(new QuestScriptFragment { Stage = 20, StageIndex = 0, ScriptName = "SP:QF_PartQuest", FragmentName = "Fragment_Stage_0020_Item_00" });
            q.MajorRecordFlagsRaw |= 0x4000;
            PluginWriter.Write(p, data, g, NoGap);
        }
        var txt = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*SpBase.esm", "*SpPartial.esm"]);
        var log = Path.Combine(box.Dir, "stages.log");

        var (code, stdout, stderr) = ExeTests.RunSplit(["find", "SP_Quest", "--stages", "--data", data, "--plugins", txt, "--log", log]);
        Assert.True(code == 0, stdout + stderr);
        var text = Norm(stdout);
        Assert.Contains("  winner: SpPartial.esm", text);
        Assert.Contains("  stages: 2 (from SpBase.esm: the winning copy in SpPartial.esm is a partial form that holds no stages; " +
                        "SpPartial.esm overrides SpBase.esm)\n", text);
        Assert.Contains("  stage fragments: from the script data in SpPartial.esm (the winning copy)\n", text);
        Assert.Contains("    stage 10\n      log entry 0: \"Made-up partial stage 10.\"\n" +
                        "        fragment SP:QF_PartQuest.Fragment_Stage_0010_Item_00: can't be read: the script SP:QF_PartQuest was not found\n", text);
        Assert.Contains("    stage 20\n      log entry 0: \"Made-up partial stage 20.\"\n" +
                        "        fragment SP:QF_PartQuest.Fragment_Stage_0020_Item_00: can't be read: the script SP:QF_PartQuest was not found\n", text);
        Assert.Contains("  objectives: 1 (from SpBase.esm: the winning copy holds no objectives)\n" +
                        "    objective 10: \"Made-up partial objective.\"\n", text);
        var logText = File.ReadAllText(log);
        Assert.DoesNotContain("never runs", logText);
        Assert.Contains("stages: the winning copy in SpPartial.esm is a partial form: stages from SpBase.esm, objectives from SpBase.esm, " +
                        "script data from SpPartial.esm", logText);

        (code, stdout, stderr) = ExeTests.RunSplit(["find", "SP_Quest", "--stages", "--json", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        using (var doc = JsonDocument.Parse(stdout))
        {
            var st = doc.RootElement.GetProperty("matches")[0].GetProperty("stages");
            Assert.Equal("SpPartial.esm", st.GetProperty("source").GetString());
            Assert.True(st.GetProperty("winnerPartial").GetBoolean());
            Assert.Equal("SpBase.esm", st.GetProperty("stagesFrom").GetString());
            Assert.Equal("SpBase.esm", st.GetProperty("objectivesFrom").GetString());
            Assert.Equal("SpPartial.esm", st.GetProperty("scriptsFrom").GetString());
            Assert.Equal(2, st.GetProperty("stages").GetArrayLength());
            Assert.Equal(1, st.GetProperty("objectives").GetArrayLength());
        }

        // the partial update checked on its own (--plugin loads its master too): the stages still come from the master
        (code, stdout, stderr) = ExeTests.RunSplit(["find", "SP_Quest", "--stages", "--plugin", Path.Combine(data, "SpPartial.esm"), "--data", data]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("  stages: 2 (from SpBase.esm: the winning copy in SpPartial.esm is a partial form that holds no stages; ", Norm(stdout));
    }
}
