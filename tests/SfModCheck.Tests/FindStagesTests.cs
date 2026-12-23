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
    public void Stages_reads_what_each_stage_fragment_sets_and_says_plainly_what_it_cant_read()
    {
        using var game = new Game();
        var (code, stdout, stderr) = game.Find("SQ_FragQuest", "--stages");
        Assert.True(code == 0, stdout + stderr);
        var text = Norm(stdout);
        var other = $"SQ_Quest [{game.Quest}]";
        Assert.Contains("      log entry 0: \"Made-up stage 10.\"\n" +
                        "        fragment SQ:QF_FragQuest.Fragment_Stage_0010_Item_00: sets stage 20; shows objective 10\n", text);
        Assert.Contains("      log entry 0: \"Made-up stage 20.\"\n" +
                        $"        fragment SQ:QF_FragQuest.Fragment_Stage_0020_Item_00: sets stage 20 of {other}; completes objective 10\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(StageProp) on self (the stage number is worked out while the game runs)\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(::temp2) on self (the stage number is worked out while the game runs)\n" +
                        "          a call sf-mod-check can't read the value of: SetObjectiveFailed(10, True) on ::temp0 (the quest it runs on can't be told)\n", text);
        Assert.Contains("      fragment SQ:QF_FragQuest.Fragment_Stage_0020_Item_03 (for log entry 3, which stage 20 doesn't have): " +
                        "can't be read: the script SQ:QF_FragQuest has no function Fragment_Stage_0020_Item_03\n", text);
        Assert.Contains("        fragment SQ:QF_Missing.Fragment_Stage_0030_Item_00: can't be read: the script SQ:QF_Missing was not found\n", text);
        Assert.DoesNotContain("stage 77", text);   // stage 99's fragment never runs
        Assert.DoesNotContain("Fragment_Stage_0099", text);
        Assert.Contains("    objective 10: \"Made-up fragment objective.\"\n" +
                        "      changed by stage 10 (log entry 0): shows it\n" +
                        "      changed by stage 20 (log entry 0): completes it\n", text);

        (code, stdout, stderr) = game.Find("SQ_FragQuest", "--stages", "--json");
        Assert.True(code == 0, stdout + stderr);
        using var doc = JsonDocument.Parse(stdout);
        var st = doc.RootElement.GetProperty("matches")[0].GetProperty("stages");
        var f10 = st.GetProperty("stages")[0].GetProperty("logEntries")[0].GetProperty("fragment");
        Assert.Equal("SQ:QF_FragQuest", f10.GetProperty("script").GetString());
        Assert.Equal("Fragment_Stage_0010_Item_00", f10.GetProperty("function").GetString());
        Assert.Equal(JsonValueKind.Null, f10.GetProperty("problem").ValueKind);
        Assert.Equal(20, f10.GetProperty("setsStages")[0].GetProperty("stage").GetInt32());
        Assert.Equal(JsonValueKind.Null, f10.GetProperty("setsStages")[0].GetProperty("quest").ValueKind);   // this quest
        var oc = f10.GetProperty("objectiveCalls")[0];
        Assert.Equal("SetObjectiveDisplayed", oc.GetProperty("call").GetString());
        Assert.Equal(10, oc.GetProperty("objective").GetInt32());
        Assert.True(oc.GetProperty("value").GetBoolean());
        var s20 = st.GetProperty("stages")[1];
        var f20 = s20.GetProperty("logEntries")[0].GetProperty("fragment");
        Assert.Equal(1, f20.GetProperty("setsStages").GetArrayLength());
        Assert.Equal(other, f20.GetProperty("setsStages")[0].GetProperty("quest").GetString());
        Assert.Equal(3, f20.GetProperty("unread").GetArrayLength());
        Assert.Contains("has no function", s20.GetProperty("otherFragments")[0].GetProperty("problem").GetString());
        Assert.Equal("the script SQ:QF_Missing was not found",
            st.GetProperty("stages")[2].GetProperty("logEntries")[0].GetProperty("fragment").GetProperty("problem").GetString());
        var setBy = st.GetProperty("objectives")[0].GetProperty("setBy");
        Assert.Equal(2, setBy.GetArrayLength());
        Assert.Equal(20, setBy[1].GetProperty("stage").GetInt32());
        Assert.Equal("SetObjectiveCompleted", setBy[1].GetProperty("call").GetString());

        // a quest with no fragments: no fragment keys filled, as before
        (code, stdout, _) = game.Find("SQ_Quest", "--stages", "--json");
        using var plain = JsonDocument.Parse(stdout);
        var log0 = plain.RootElement.GetProperty("matches")[0].GetProperty("stages").GetProperty("stages")[0].GetProperty("logEntries")[0];
        Assert.Equal(JsonValueKind.Null, log0.GetProperty("fragment").ValueKind);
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

    /// <summary>Bug hunt (plan step 6): a downloaded mod's zip that holds its scripts loose (Scripts\SQ\QF_FragQuest.pex
    /// next to the plugin). find --plugin &lt;zip&gt; --stages reads the fragments from the zip; 0.30.0 before the fix wrote
    /// only the plugins and their strings, and said "the script SQ:QF_FragQuest was not found".</summary>
    [Fact]
    public void Stages_with_plugin_zip_reads_the_scripts_the_zip_holds_loose()
    {
        using var game = new Game();
        var zip = Path.Combine(game.Sub("Downloads"), "SqBase-1.0.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(z, Path.Combine(game.Data, "SqBase.esm"), "SqBase.esm");
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(z, Path.Combine(game.Data, "Scripts", "SQ", "QF_FragQuest.pex"), "Scripts/SQ/QF_FragQuest.pex");
        }
        var noScripts = game.Sub("NoScriptsData");   // a Data folder without the script, so only the zip can supply it
        var (code, stdout, stderr) = ExeTests.RunSplit(["find", "SQ_FragQuest", "--stages", "--plugin", zip, "--data", noScripts]);
        Assert.True(code == 0, stdout + stderr);
        var text = Norm(stdout);
        Assert.Contains("        fragment SQ:QF_FragQuest.Fragment_Stage_0010_Item_00: sets stage 20; shows objective 10\n", text);
        Assert.DoesNotContain("the script SQ:QF_FragQuest was not found", text);
        Assert.Contains("the script SQ:QF_Missing was not found", text);   // the zip doesn't hold that one
    }

    /// <summary>The made-up script SQ:QF_BranchQuest. Stage 10's fragment picks the stage in an if/else (jmpf, then jmp),
    /// so SetStage(::temp2) can't be read; then ::temp2 = 60 and SetStage(::temp2) sets stage 60; then array_findelement
    /// writes ::temp2 (its second argument) and SetStage(::temp2) can't be read; then SetObjectiveDisplayed(10).
    /// Stage 20's fragment sets stage <paramref name="stage20"/>, and a second fragment for the same log entry sets 40.</summary>
    static byte[] BranchScript(int stage20)
    {
        PFn Fn(string name, params PIns[] code) => new(name, Locals: [("::temp1", "Bool"), ("::temp2", "Int"), ("::arr", "Int[]")], Code: code);
        return PexBytes.Build([new PObj("SQ:QF_BranchQuest", "Quest", States: [("",
        [
            Fn("Fragment_Stage_0010_Item_00",
                new PIns(0x16, [PV.Id("::temp1"), PV.Int(3)]),   // 0: jmpf ::temp1 to 3
                PIns.Assign("::temp2", PV.Int(10)),               // 1
                new PIns(0x14, [PV.Int(2)]),                      // 2: jmp to 4
                PIns.Assign("::temp2", PV.Int(20)),               // 3
                PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::temp2")),   // 4: 10 or 20
                PIns.Assign("::temp2", PV.Int(60)),
                PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::temp2")),   // 60
                new PIns(0x22, [PV.Id("::arr"), PV.Id("::temp2"), PV.Int(5), PV.Int(0)]),   // array_findelement into ::temp2
                PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::temp2")),   // the index found
                PIns.CallMethod("SetObjectiveDisplayed", "self", "::NoneVar", PV.Int(10))),
            Fn("Fragment_Stage_0020_Item_00", PIns.CallMethod("SetStage", "self", "::temp1", PV.Int(stage20))),
            Fn("Fragment_Stage_0020_Item_00b", PIns.CallMethod("SetStage", "self", "::temp1", PV.Int(40))),
        ])])]);
    }

    /// <summary>Code review 0.30.0, round 1. SqBranch.esm's quest SQ_BranchQuest has its fragment script in
    /// "SqBranch - Main.ba2"; SqFix.esm (no master of it, no records) loads later and its "SqFix - Main.ba2" replaces the
    /// script, so stage 20 sets 50, not 30, as in the game. Before the fixes, find --stages read SqBranch's own archive
    /// (stage 30), took a constant across the if/else (stage 20) and kept 60 after array_findelement wrote ::temp2,
    /// called the second fragment's log entry missing, and stopped on the objective's bit-31 flag.</summary>
    [Fact]
    public void Stages_reads_branches_array_finds_and_the_archive_that_wins_in_the_load_order()
    {
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var b = Plugin.New("SqBranch.esm", PluginStyle.Full, "test", "made-up branch quest");
        var q = b.Quests.AddNew("SQ_BranchQuest");
        foreach (var s in new[] { 10, 20, 30, 40, 50, 60 })
        {
            var st = new QuestStage { Index = (ushort)s };
            st.LogEntries.Add(new QuestLogEntry { Entry = $"Made-up branch stage {s}." });
            q.Stages.Add(st);
        }
        q.Objectives.Add(new QuestObjective { Index = 10, DisplayText = "Made-up branch objective.", Flags = (QuestObjective.Flag)unchecked((int)0x80000000) });
        q.VirtualMachineAdapter = new QuestAdapter { Script = new ScriptEntry { Name = "SQ:QF_BranchQuest" } };
        foreach (var (stage, fn) in new[] { (10, "Fragment_Stage_0010_Item_00"), (20, "Fragment_Stage_0020_Item_00"), (20, "Fragment_Stage_0020_Item_00b") })
            q.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = (ushort)stage, StageIndex = 0, ScriptName = "SQ:QF_BranchQuest", FragmentName = fn });
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        var fix = Plugin.New("SqFix.esm", PluginStyle.Light, "test", "made-up script fix");
        using (var g = new GameData(data)) PluginWriter.Write(fix, data, g, NoGap);
        File.WriteAllBytes(Path.Combine(data, "SqBranch - Main.ba2"), AssetFilesTests.Gnrl(("Scripts/SQ/QF_BranchQuest.pex", BranchScript(30))));
        File.WriteAllBytes(Path.Combine(data, "SqFix - Main.ba2"), AssetFilesTests.Gnrl(("Scripts/SQ/QF_BranchQuest.pex", BranchScript(50))));
        var txt = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*SqBranch.esm", "*SqFix.esm"]);

        var (code, stdout, stderr) = ExeTests.RunSplit(["find", "SQ_BranchQuest", "--stages", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        var text = Norm(stdout);
        Assert.Contains("        fragment SQ:QF_BranchQuest.Fragment_Stage_0010_Item_00: sets stage 60; shows objective 10\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(::temp2) on self (the stage number is worked out while the game runs)\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(::temp2) on self (the stage number is worked out while the game runs)\n", text);
        Assert.DoesNotContain("sets stage 20", text);
        Assert.DoesNotContain("sets stage 60; sets stage 60", text);
        Assert.Contains("        fragment SQ:QF_BranchQuest.Fragment_Stage_0020_Item_00: sets stage 50\n", text);   // SqFix's copy wins
        Assert.DoesNotContain("sets stage 30", text);
        Assert.Contains("      fragment SQ:QF_BranchQuest.Fragment_Stage_0020_Item_00b (a second fragment for log entry 0): sets stage 40\n", text);
        Assert.Contains("    objective 10 [0x80000000]: \"Made-up branch objective.\"\n", text);
    }

    /// <summary>Code review 0.30.0, round 2. SQ_PropQuest's fragment script SQ:QF_PropQuest (loose); the record fills
    /// its properties StageProp = 20 and NextStage = 10.
    ///   stage 10: StageProp += 10, then SetStage(StageProp): the game sets 30, so the call can't be read
    ///   stage 20: if ::temp1, StageProp = 50; then SetStage(StageProp): 20 or 50, so it can't be read
    ///   stage 30: kmyQuest.SetStage(kmyQuest.NextStage) reads the quest script's NextStage, not the fragment script's,
    ///             so it can't be read; self.NextStage is the fragment script's own, which stage 60 changes, so it
    ///             can't be read either (round 6: a number property is never read)
    ///   stage 60 writes NextStage = 40; stage 70: SetStage(NextStage) sets 40 in the game, so it can't be read
    /// Before the fix all three read the record's value (sets stage 20, 20 and 10). SQ_BigQuest has 700 stages, so
    /// find --full cuts its text: the cut-off line names --stages only when --stages wasn't given.</summary>
    [Fact]
    public void Stages_never_reads_a_changed_property_or_the_quest_scripts_property_as_the_records_value()
    {
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var b = Plugin.New("SqProp.esm", PluginStyle.Full, "test", "made-up property quest");
        var q = b.Quests.AddNew("SQ_PropQuest");
        foreach (var s in new[] { 10, 20, 30, 40, 50, 60, 70 })
        {
            var st = new QuestStage { Index = (ushort)s };
            st.LogEntries.Add(new QuestLogEntry { Entry = $"Made-up property stage {s}." });
            q.Stages.Add(st);
        }
        var script = new ScriptEntry { Name = "SQ:QF_PropQuest" };
        script.Properties.Add(new ScriptIntProperty { Name = "StageProp", Data = 20 });
        script.Properties.Add(new ScriptIntProperty { Name = "NextStage", Data = 10 });
        q.VirtualMachineAdapter = new QuestAdapter { Script = script };
        foreach (var s in new[] { 10, 20, 30, 40, 50, 60, 70 })
            q.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = (ushort)s, StageIndex = 0, ScriptName = "SQ:QF_PropQuest", FragmentName = $"Fragment_Stage_00{s}_Item_00" });
        var big = b.Quests.AddNew("SQ_BigQuest");
        for (var s = 0; s < 700; s++)
        {
            var st = new QuestStage { Index = (ushort)s };
            st.LogEntries.Add(new QuestLogEntry { Entry = $"Made-up big stage {s}." });
            big.Stages.Add(st);
        }
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);

        PFn Fn(string name, params PIns[] code) => new(name, Locals: [("::temp0", "Quest"), ("::temp1", "Bool"), ("::temp2", "Int"), ("kmyQuest", "Quest")], Code: code);
        var pex = PexBytes.Build([new PObj("SQ:QF_PropQuest", "Quest",
            Vars: [("::StageProp_var", "Int", PV.Int(0)), ("::NextStage_var", "Int", PV.Int(0))],
            States: [("",
            [
                Fn("Fragment_Stage_0010_Item_00",
                    new PIns(0x01, [PV.Id("::StageProp_var"), PV.Id("::StageProp_var"), PV.Int(10)]),   // iadd
                    PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::StageProp_var"))),
                Fn("Fragment_Stage_0020_Item_00",
                    new PIns(0x16, [PV.Id("::temp1"), PV.Int(2)]),          // 0: jmpf ::temp1 to 2
                    PIns.Assign("::StageProp_var", PV.Int(50)),             // 1
                    PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::StageProp_var"))),   // 2: 20 or 50
                Fn("Fragment_Stage_0030_Item_00",
                    new PIns(0x0E, [PV.Id("::temp0"), PV.Id("self")]),
                    new PIns(0x0E, [PV.Id("kmyQuest"), PV.Id("::temp0")]),
                    new PIns(0x1C, [PV.Id("NextStage"), PV.Id("kmyQuest"), PV.Id("::temp2")]),   // propget on the quest script
                    PIns.CallMethod("SetStage", "kmyQuest", "::temp1", PV.Id("::temp2")),
                    new PIns(0x1C, [PV.Id("NextStage"), PV.Id("self"), PV.Id("::temp2")]),       // propget on the fragment script
                    PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::temp2"))),
                // code review 0.30.0 round 4: self.StageProp = 40, then SetStage(self.StageProp): the game sets 40
                Fn("Fragment_Stage_0040_Item_00",
                    new PIns(0x1D, [PV.Id("StageProp"), PV.Id("self"), PV.Int(40)]),            // propset
                    new PIns(0x1C, [PV.Id("StageProp"), PV.Id("self"), PV.Id("::temp2")]),
                    PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::temp2")),
                    PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::StageProp_var"))),
                // code review 0.30.0 round 5: in a loop, SetStage(StageProp) comes before self.StageProp = 60, so the
                // second pass sets 60: the call can't be read, though the write comes later in the code
                Fn("Fragment_Stage_0050_Item_00",
                    PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::StageProp_var")),    // 0
                    new PIns(0x1D, [PV.Id("StageProp"), PV.Id("self"), PV.Int(60)]),            // 1: propset
                    new PIns(0x14, [PV.Int(-2)])),                                               // 2: jmp to 0
                // code review 0.30.0 round 6: stage 60's fragment writes NextStage = 40 (the compiled form of a write to
                // the script's own property), and stage 70's sets stage NextStage: the game sets 40, not the record's 10
                Fn("Fragment_Stage_0060_Item_00", PIns.Assign("::NextStage_var", PV.Int(40))),
                Fn("Fragment_Stage_0070_Item_00", PIns.CallMethod("SetStage", "self", "::temp1", PV.Id("::NextStage_var"))),
            ])])]);
        var path = Path.Combine(data, "Scripts", "SQ", "QF_PropQuest.pex");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, pex);
        var txt = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*SqProp.esm"]);

        var (code, stdout, stderr) = ExeTests.RunSplit(["find", "SQ_PropQuest", "--stages", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        var text = Norm(stdout);
        Assert.Contains("        fragment SQ:QF_PropQuest.Fragment_Stage_0010_Item_00: no call sf-mod-check can read\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(StageProp) on self (the stage number is worked out while the game runs)\n", text);
        Assert.Contains("        fragment SQ:QF_PropQuest.Fragment_Stage_0020_Item_00: no call sf-mod-check can read\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(StageProp) on self (the stage number is worked out while the game runs)\n", text);
        Assert.Contains("        fragment SQ:QF_PropQuest.Fragment_Stage_0030_Item_00: no call sf-mod-check can read\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(::temp2) on kmyQuest (the stage number is worked out while the game runs)\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(::temp2) on self (the stage number is worked out while the game runs)\n", text);
        Assert.Contains("        fragment SQ:QF_PropQuest.Fragment_Stage_0070_Item_00: no call sf-mod-check can read\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(NextStage) on self (the stage number is worked out while the game runs)\n", text);
        Assert.DoesNotContain("sets stage 10", text);
        Assert.Contains("        fragment SQ:QF_PropQuest.Fragment_Stage_0040_Item_00: no call sf-mod-check can read\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(::temp2) on self (the stage number is worked out while the game runs)\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(StageProp) on self (the stage number is worked out while the game runs)\n", text);
        Assert.Contains("        fragment SQ:QF_PropQuest.Fragment_Stage_0050_Item_00: no call sf-mod-check can read\n" +
                        "          a call sf-mod-check can't read the value of: SetStage(StageProp) on self (the stage number is worked out while the game runs)\n", text);
        Assert.DoesNotContain("sets stage 20", text);

        // the cut-off line: --stages named only when it wasn't given
        (code, stdout, stderr) = ExeTests.RunSplit(["find", "SQ_BigQuest", "--full", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("use --json --full for the whole record (up to 20,000 nodes), or --stages for its stages, log entries and objectives", stdout);
        (code, stdout, stderr) = ExeTests.RunSplit(["find", "SQ_BigQuest", "--full", "--stages", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("use --json --full for the whole record (up to 20,000 nodes)", stdout);
        Assert.DoesNotContain("or --stages for its", stdout);
    }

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

    /// <summary>0.31.0 (0.30.0 review leftover): SqLoc.esm is localized and its strings files are damaged, so its log
    /// entry and objective texts can't be read (a missing strings file reads as no text, not as unreadable). 0.30.0 printed the "(unreadable: ...)" marker in quotes, like real text;
    /// now it is printed bare.</summary>
    [Fact]
    public void Stages_prints_an_unreadable_text_marker_bare_not_in_quotes()
    {
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var b = Plugin.New("SqLoc.esm", PluginStyle.Full, "test", "made-up localized quest", localized: true);
        var q = b.Quests.AddNew("SQ_LocQuest");
        var st = new QuestStage { Index = 10 };
        st.LogEntries.Add(new QuestLogEntry { Entry = Localized.Text("Made-up localized entry.") });
        q.Stages.Add(st);
        q.Objectives.Add(new QuestObjective { Index = 10, DisplayText = Localized.Text("Made-up localized objective.") });
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        var strings = Path.Combine(data, "Strings");
        Assert.True(Directory.Exists(strings), "the localized plugin wrote no Strings folder");
        foreach (var f in Directory.GetFiles(strings)) File.WriteAllBytes(f, [0xFF, 0xFF, 0xFF, 0x7F, 0x10, 0x00, 0x00, 0x00]);   // damaged
        var txt = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*SqLoc.esm"]);

        var (code, stdout, stderr) = ExeTests.RunSplit(["find", "SQ_LocQuest", "--stages", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        var text = Norm(stdout);
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(text, @"\n      log entry 0: \(unreadable: [A-Za-z]+\)\n"), text);
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(text, @"\n    objective 10: \(unreadable: [A-Za-z]+\)\n"), text);
        Assert.DoesNotContain("\"(unreadable", text);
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

    /// <summary>0.32.0 (next step "From the 0.31.1 relay baton"): RqBase.esm holds misc item RQ_Misc; RqQuest.esm
    /// reuses its FormKey for a partial quest (flag 0x4000) with no stages. 0.31.1 cast every earlier copy to a quest
    /// while looking for the stages, so the run stopped with an InvalidCastException (exit 2); the misc copy is now
    /// skipped and isn't named as a copy of the quest.</summary>
    [Fact]
    public void Stages_skips_an_earlier_copy_of_another_record_type_under_a_partial_quest_winner()
    {
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var b = Plugin.New("RqBase.esm", PluginStyle.Full, "test", "made-up base");
        var misc = b.MiscItems.AddNew("RQ_Misc");
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        using (var g = new GameData(data))
        {
            g.Open("RqBase.esm");   // the writer needs the master loaded to number the FormIDs
            var p = Plugin.New("RqQuest.esm", PluginStyle.Light, "test", "made-up reused FormKey");
            p.Quests.Add(new Quest(misc.FormKey, StarfieldRelease.Starfield) { EditorID = "RQ_Reused", MajorRecordFlagsRaw = SfModCheck.Conflict.FieldCompare.PartialFormFlag });
            PluginWriter.Write(p, data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("RqBase.esm")] });
        }
        var txt = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*RqBase.esm", "*RqQuest.esm"]);
        var (code, stdout, stderr) = ExeTests.RunSplit(["find", misc.FormKey.ToString(), "--stages", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        var text = Norm(stdout);
        Assert.Contains("  winner: RqQuest.esm", text);
        Assert.Contains("  stages: 0 (the winning copy in RqQuest.esm is a partial form that holds no stages, and no full copy of the quest is loaded)\n", text);
        Assert.Contains("RESULT: FOUND 1 record", text);
    }

    [Fact]
    public void A_partial_winner_with_no_name_never_shows_the_name_of_another_record_type()
    {
        // 0.32.0 code review: GameName and GameEditorId walked back past a copy of another record type, so the heading
        // showed the MISC's name and EditorID for a partial quest that holds neither
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var b = Plugin.New("RnBase.esm", PluginStyle.Full, "test", "made-up base");
        var misc = b.MiscItems.AddNew("RN_MiscEdid");
        misc.Name = "Made Up Misc Name";
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        using (var g = new GameData(data))
        {
            g.Open("RnBase.esm");
            var p = Plugin.New("RnQuest.esm", PluginStyle.Light, "test", "made-up reused FormKey");
            p.Quests.Add(new Quest(misc.FormKey, StarfieldRelease.Starfield) { MajorRecordFlagsRaw = SfModCheck.Conflict.FieldCompare.PartialFormFlag });
            PluginWriter.Write(p, data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("RnBase.esm")] });
        }
        var txt = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*RnBase.esm", "*RnQuest.esm"]);
        foreach (var json in new[] { false, true })
        {
            string[] args = ["find", misc.FormKey.ToString(), "--data", data, "--plugins", txt];
            var (code, stdout, stderr) = ExeTests.RunSplit(json ? [.. args, "--json"] : args);
            Assert.True(code == 0, stdout + stderr);
            Assert.Contains("RnQuest.esm", stdout);
            Assert.DoesNotContain("RN_MiscEdid", stdout);
            Assert.DoesNotContain("Made Up Misc Name", stdout);
        }
    }

    [Fact]
    public void Stages_and_fields_both_stop_at_a_copy_of_another_record_type()
    {
        // 0.32.0 code review: FindStages.From went past a copy of another type to an older quest copy while the fields
        // stopped there, so one output mixed copies. Base quest with 2 stages, then the FormKey as a MISC, then a partial
        // quest winner: the stages, like the fields, don't reach past the MISC.
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var b = Plugin.New("RsBase.esm", PluginStyle.Full, "test", "made-up base");
        var quest = b.Quests.AddNew("RS_Quest");
        quest.Name = "Made Up Quest";
        quest.Stages.Add(new QuestStage { Index = 10 });
        quest.Stages.Add(new QuestStage { Index = 20 });
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        var masters = new[] { ModKey.FromFileName("RsBase.esm") };
        using (var g = new GameData(data))
        {
            g.Open("RsBase.esm");
            var mid = Plugin.New("RsMid.esm", PluginStyle.Light, "test", "made-up reused FormKey");
            mid.MiscItems.Add(new MiscItem(quest.FormKey, StarfieldRelease.Starfield) { EditorID = "RS_Misc" });
            PluginWriter.Write(mid, data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [.. masters] });
        }
        using (var g = new GameData(data))
        {
            g.Open("RsBase.esm");
            var top = Plugin.New("RsTop.esm", PluginStyle.Light, "test", "made-up partial quest");
            top.Quests.Add(new Quest(quest.FormKey, StarfieldRelease.Starfield) { EditorID = "RS_Quest", MajorRecordFlagsRaw = SfModCheck.Conflict.FieldCompare.PartialFormFlag });
            PluginWriter.Write(top, data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [.. masters] });
        }
        var txt = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*RsBase.esm", "*RsMid.esm", "*RsTop.esm"]);
        var (code, stdout, stderr) = ExeTests.RunSplit(["find", quest.FormKey.ToString(), "--stages", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        var text = Norm(stdout);
        Assert.Contains("  winner: RsTop.esm", text);
        Assert.Contains("  stages: 0 ", text);
        Assert.DoesNotContain("Made Up Quest", text);
        // the partial form line says why no earlier value is shown
        (code, stdout, stderr) = ExeTests.RunSplit(["find", quest.FormKey.ToString(), "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("and the copy before it, in RsMid.esm, is another record type, so find shows only the winning copy's own values", stdout);
        Assert.DoesNotContain("no earlier copy of them is loaded", stdout);
    }

    [Fact]
    public void A_partial_copy_that_sets_an_optional_field_to_zero_shows_zero()
    {
        // 0.32.0 code review: GameValue counted a nullable field set to 0 as left out and showed the earlier copy's
        // value. RZ_Loc: a location with ActorFadeMult 2.5, then a partial copy (LCTN partials are real in SFBGS050.esm)
        // that sets it to 0.
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var b = Plugin.New("RzBase.esm", PluginStyle.Full, "test", "made-up base");
        var loc = b.Locations.AddNew("RZ_Loc");
        loc.ActorFadeMult = 2.5f;
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        using (var g = new GameData(data))
        {
            g.Open("RzBase.esm");
            var p = Plugin.New("RzTop.esm", PluginStyle.Light, "test", "made-up partial copies");
            p.Locations.Add(new Location(loc.FormKey, StarfieldRelease.Starfield) { EditorID = "RZ_Loc", ActorFadeMult = 0f, MajorRecordFlagsRaw = SfModCheck.Conflict.FieldCompare.PartialFormFlag });
            PluginWriter.Write(p, data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("RzBase.esm")] });
        }
        var txt = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*RzBase.esm", "*RzTop.esm"]);
        var (code, stdout, stderr) = ExeTests.RunSplit(["find", "RZ_Loc", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("  winner: RzTop.esm", stdout);
        Assert.DoesNotContain("2.5", stdout);
    }

    [Fact]
    public void A_partial_winner_shows_its_own_header_flags_not_the_earlier_copys()
    {
        // 0.32.0 code review: GameValue walked back for MajorRecordFlagsRaw too, so a partial winner (flags 0x4000 only,
        // shown as 0) showed the earlier copy's header flags
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var b = Plugin.New("RfBase.esm", PluginStyle.Full, "test", "made-up base");
        var loc = b.Locations.AddNew("RF_Loc");
        loc.MajorRecordFlagsRaw = 0x00000800;
        loc.ActorFadeMult = 2.5f;
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        using (var g = new GameData(data))
        {
            g.Open("RfBase.esm");
            var p = Plugin.New("RfTop.esm", PluginStyle.Light, "test", "made-up partial copy");
            p.Locations.Add(new Location(loc.FormKey, StarfieldRelease.Starfield) { EditorID = "RF_Loc", MajorRecordFlagsRaw = SfModCheck.Conflict.FieldCompare.PartialFormFlag });
            PluginWriter.Write(p, data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("RfBase.esm")] });
        }
        var txt = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*RfBase.esm", "*RfTop.esm"]);
        var (code, stdout, stderr) = ExeTests.RunSplit(["find", "RF_Loc", "--data", data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("  winner: RfTop.esm", stdout);
        Assert.Contains("ActorFadeMult: 2.5", stdout);   // a field the partial copy leaves out still comes from the base
        Assert.DoesNotContain("MajorRecordFlagsRaw", stdout);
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

    // ---- find --stage-effects (0.36.1; what it lists is in StageEffectsTests) ----

    [Fact]
    public void Stage_effects_lists_what_the_fragments_do_in_place_of_the_fields()
    {
        using var game = new Game();
        var (code, stdout, stderr) = game.Find("SQ_FragQuest", "--stage-effects", "all");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("  stage effects: 3 of 3 stage(s) read, ", stdout);
        Assert.Contains($"SetStage(20) on SQ_Quest [{game.Quest}] (property OtherQuest): stage 20", stdout);
        Assert.Contains("NOT READ: SQ:QF_Missing.Fragment_Stage_0030_Item_00", stdout);
        Assert.Contains("RESULT: FOUND 1 record, 2 fragments not read (", stdout);
        Assert.DoesNotContain("  fields:", stdout);

        (code, stdout, stderr) = game.Find("SQ_FragQuest", "--stage-effects", "10,25-99", "--json");
        Assert.True(code == 0, stdout + stderr);
        var match = JsonDocument.Parse(stdout).RootElement.GetProperty("matches")[0];
        Assert.False(match.TryGetProperty("stages", out _));
        Assert.Equal([10, 30], match.GetProperty("stageEffects").GetProperty("stages").EnumerateArray().Select(x => x.GetProperty("index").GetInt32()));

        // a range that matches nothing is named, and the others are still read
        (code, stdout, _) = game.FindPlugin("SQ_FragQuest", "--stage-effects", "10,50");
        Assert.Equal(0, code);
        Assert.Contains("the quest has no stage 50", stdout);
        Assert.EndsWith("s)", stdout.TrimEnd());
        Assert.DoesNotContain("not read (", stdout);
    }

    [Fact]
    public void Stage_effects_refuses_what_it_cannot_read()
    {
        using var game = new Game();
        void Refused(string message, params string[] args)
        {
            var (code, stdout, stderr) = game.Find(args);
            Assert.True(code == 2, $"{string.Join(' ', args)}: exit {code}\n{stdout}{stderr}");
            Assert.Contains(message, stderr);
            Assert.Contains("RESULT: CANNOT CHECK (", stdout);
        }
        Refused("--stage-effects needs all, or the stages after it", "SQ_FragQuest", "--stage-effects");
        Refused("--stage-effects: \"ten\" isn't a stage number or a range; write stages as 10, 10-200 or 10-200,300, or all.", "SQ_FragQuest", "--stage-effects", "ten");
        Refused("SQ_FragQuest has no stage 40-50, 77, so nothing was read", "SQ_FragQuest", "--stage-effects", "40-50,77");
        Refused("SQ_Keyword is a KYWD record, and --stage-effects reads only a quest (QUST)", "SQ_Keyword", "--stage-effects", "all");
        Refused("--stage-effects reads a quest (QUST), so it doesn't go with --type MISC", "SQ_FragQuest", "--type", "MISC", "--stage-effects", "all");
        Refused("--stage-effects doesn't go with --editorid-match", "--editorid-match", "SQ_", "--stage-effects", "all");
        var (listing, _, listingError) = ExeTests.RunSplit(["find", "--plugin", Path.Combine(game.Data, "SqBase.esm"), "--data", game.Data, "--stage-effects", "all"]);
        Assert.Equal(2, listing);
        Assert.Contains("--stage-effects looks at one quest", listingError);
    }

    // ---- find --stage-checks (0.36.1; what it lists is in StageUsersTests) ----

    [Fact]
    public void Stage_checks_lists_the_records_that_check_a_stage_in_place_of_the_fields()
    {
        using var game = new Game();
        var (code, stdout, stderr) = game.Find("SQ_Quest", "--stage-checks", "10");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"  stage checks: SQ_Quest [{game.Quest}], stage 10", stdout.ReplaceLineEndings("\n").Split('\n'));
        Assert.Contains($"        Stages[0] (stage 10) LogEntries[1].Conditions: after SQ_Quest [{game.Quest}] stage 10: true once stage 10 is done", stdout);
        Assert.Contains($"RESULT: FOUND 1 record; 1 record checks stage 10 of SQ_Quest [{game.Quest}] (", stdout);
        Assert.DoesNotContain("  fields:", stdout);

        (code, stdout, stderr) = game.Find("SQ_Quest", "--stage-checks", "all", "--max", "0", "--json");
        Assert.True(code == 0, stdout + stderr);
        var found = JsonDocument.Parse(stdout).RootElement.GetProperty("matches")[0].GetProperty("stageChecks");
        Assert.Equal((10, 2), (found.GetProperty("stages")[0].GetProperty("stage").GetInt32(), found.GetProperty("stages")[0].GetProperty("getStageDone").GetInt32()));
        Assert.Equal(1, found.GetProperty("total").GetInt32());
    }

    [Fact]
    public void Stage_checks_refuses_what_it_cannot_read()
    {
        using var game = new Game();
        void Refused(string message, params string[] args)
        {
            var (code, stdout, stderr) = game.Find(args);
            Assert.True(code == 2, $"{string.Join(' ', args)}: exit {code}\n{stdout}{stderr}");
            Assert.Contains(message, stderr);
            Assert.Contains("RESULT: CANNOT CHECK (", stdout);
        }
        Refused("--stage-checks needs one stage number, such as 20, or all, not \"10-20\"", "SQ_Quest", "--stage-checks", "10-20");
        Refused("SQ_Keyword is a KYWD record, and --stage-checks reads only a quest (QUST)", "SQ_Keyword", "--stage-checks", "10");
        Refused("--stage-checks reads a quest (QUST), so it doesn't go with --type MISC", "SQ_Quest", "--type", "MISC", "--stage-checks", "10");
        Refused("--stage-checks doesn't go with --editorid-match", "--editorid-match", "SQ_", "--stage-checks", "all");
        var (listing, _, listingError) = ExeTests.RunSplit(["find", "--plugin", Path.Combine(game.Data, "SqBase.esm"), "--data", game.Data, "--stage-checks", "all"]);
        Assert.Equal(2, listing);
        Assert.Contains("--stage-checks looks at one quest", listingError);
        Assert.Contains("while reading conditions in MyMod.esm and its masters, which is already the smallest set --stage-checks reads", FindCommand.MemoryStop("MyMod.esm", stageChecks: true));
    }
}
