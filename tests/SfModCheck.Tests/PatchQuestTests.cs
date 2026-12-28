// sf-mod-check patch (0.19.0): a quest's stages, objectives and aliases merge by key, and its condition lists stay one
// value (StarfieldPluginCheck NOTES.md, "0.19.0 (GapFix)", Step 4, tests 1-9 and 19). Each test builds a tiny game in a
// sandbox, runs the built program and reads the patch it writes. No game files are needed.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class PatchQuestTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    const string QuestFk = "000800:Base.esm";

    /// <summary>Base.esm (full) with one quest: stages 10 and 20 (one log entry each), objective 10 (one target on
    /// alias 0), reference aliases 0 and 1, and two dialogue conditions chained with OR.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data;
        public Game(Action<Quest>? baseQuest = null) : this((_, q) => baseQuest?.Invoke(q)) { }

        public Game(Action<StarfieldMod, Quest> baseQuest)
        {
            Data = Sub("Data");
            var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
            var q = b.Quests.AddNew("B_Quest");
            q.Name = "Base quest";
            q.Stages.Add(Stage(10, "base 10"));
            q.Stages.Add(Stage(20, "base 20"));
            q.Objectives.Add(new QuestObjective { Index = 10, DisplayText = "Go there", Targets = [new QuestObjectiveTarget { AliasID = 0 }] });
            q.Aliases = [new QuestReferenceAlias { ID = 0, Name = "Hero" }, new QuestReferenceAlias { ID = 1, Name = "Friend" }];
            q.DialogConditions.Add(Cond(1, Condition.Flag.OR));
            q.DialogConditions.Add(Cond(2));
            baseQuest(b, q);
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        public void Mod(string name, Action<Quest> change) => Mod(name, (_, q) => change(q));

        public void Mod(string name, Action<StarfieldMod, Quest> change)
        {
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            change(mod, mod.Quests.GetOrAddAsOverride(g.Open("Base.esm").Quests.First()));
            PluginWriter.Write(mod, Data, g, NoGap);
            mods.Add(name);
        }

        readonly List<string> mods = new();
        public string Out => Path.Combine(Dir, "patch");
        public string Report => File.ReadAllText(Path.Combine(Out, "patch-report.md"));

        public (int Code, string Stdout, string Stderr) Patch(params string[] extra)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, new[] { "Base.esm" }.Concat(mods).Select(a => "*" + a));
            return ExeTests.RunSplit(new[] { "patch", "--data", Data, "--plugins", txt, "--out", Out, "--quiet" }.Concat(extra).ToArray());
        }

        readonly List<GameData> opened = new();

        /// <summary>The patched quest, read from the written patch.</summary>
        public IQuestGetter Quest()
        {
            var g = new GameData(Data, [Out]);
            opened.Add(g);
            return Assert.Single(g.Open("ConflictPatch.esm").Quests);
        }

        public void CloseAll() { foreach (var g in opened) g.Dispose(); opened.Clear(); }

        public override void Dispose()
        {
            foreach (var g in opened) g.Dispose();
            base.Dispose();
        }
    }

    static QuestStage Stage(ushort index, params string[] notes) =>
        new() { Index = index, LogEntries = [.. notes.Select(n => new QuestLogEntry { Note = n })] };

    static ConditionFloat Cond(float value, Condition.Flag flags = 0) =>
        new() { CompareOperator = CompareOperator.EqualTo, Flags = flags, Data = new GetValueConditionData(), ComparisonValue = value };

    /// <param name="byHand">records left out for the user to do by hand; the run then ends with exit code 2 (0.36.1)</param>
    static void Ok((int Code, string Stdout, string Stderr) run, int byHand = 0)
    {
        Assert.True(run.Code == (byHand == 0 ? 0 : 2), run.Stdout + run.Stderr);
        if (byHand > 0) Assert.Contains($", {byHand} to do by hand, ", ExeTests.ResultLine(run.Stdout));
        Assert.DoesNotContain("reads back differently", run.Stdout + run.Stderr);
        Assert.StartsWith("RESULT: OK, patch ", ExeTests.ResultLine(run.Stdout));
    }

    [Fact]
    public void Alias_reference_check_takes_a_version_with_no_alias_list()
    {
        // a real merged-patch rebuild had a quest version whose alias list is absent
        var mod = new StarfieldMod(ModKey.FromNameAndExtension("X.esm"), StarfieldRelease.Starfield);
        var bare = mod.Quests.AddNew("Bare");
        bare.Aliases = null!;
        var full = bare.DeepCopy();
        full.Aliases = [new QuestReferenceAlias { ID = 1 }];
        full.Objectives.Add(new QuestObjective { Index = 10, Targets = [new QuestObjectiveTarget { AliasID = 1 }] });
        var patched = full.DeepCopy();
        patched.Aliases = null!;
        Assert.Empty(QuestMerge.MissingAliasRefs(bare, [bare]));
        Assert.Equal(new[] { "objective 10's target names alias 1, which the merged quest doesn't have" },
            QuestMerge.MissingAliasRefs(patched, [bare, full]));
    }

    // ---------- the quest's script data (step 5b, tests 10-12) ----------

    const string FragScript = "MyMod:QF_Quest";

    static ScriptIntProperty Int(string name, int value) => new() { Name = name, Data = value };

    static QuestScriptFragment Frag(ushort stage) => new() { Stage = stage, StageIndex = 0, FragmentName = $"Fragment_Stage_{stage:D4}_Item_00" };

    /// <summary>The base quest's script data: script MyQuestScript (Count 1, Level 1) and the fragment script with
    /// stage 10's fragment.</summary>
    static void BaseVmad(Quest q)
    {
        var vm = new QuestAdapter { Script = new ScriptEntry { Name = FragScript } };
        vm.Scripts.Add(new ScriptEntry { Name = "MyQuestScript", Properties = [Int("Count", 1), Int("Level", 1)] });
        vm.Fragments.Add(Frag(10));
        q.VirtualMachineAdapter = vm;
    }

    static ScriptIntProperty Prop(Quest q, string script, string name) =>
        (ScriptIntProperty)q.VirtualMachineAdapter!.Scripts.First(s => s.Name == script).Properties.First(p => p.Name == name);

    static int Value(IQuestGetter q, string script, string name) =>
        ((IScriptIntPropertyGetter)q.VirtualMachineAdapter!.Scripts.First(s => s.Name == script).Properties.First(p => p.Name == name)).Data;

    [Fact]
    public void Vmad_properties_merge_by_name()
    {
        using var game = new Game(BaseVmad);
        game.Mod("ModA.esm", q => { Prop(q, "MyQuestScript", "Count").Data = 5; Prop(q, "MyQuestScript", "Level").Data = 3; });
        game.Mod("ModB.esm", q =>
        {
            Prop(q, "MyQuestScript", "Level").Data = 7;
            q.VirtualMachineAdapter!.Scripts.Add(new ScriptEntry { Name = "OtherScript", Properties = [Int("Mode", 2)] });
        });
        Ok(game.Patch());
        var quest = game.Quest();
        Assert.Equal(new[] { "MyQuestScript", "OtherScript" }, quest.VirtualMachineAdapter!.Scripts.Select(s => s.Name));
        Assert.Equal(5, Value(quest, "MyQuestScript", "Count"));   // only ModA changed it
        Assert.Equal(7, Value(quest, "MyQuestScript", "Level"));   // both changed it: the winner's
        Assert.Equal(2, Value(quest, "OtherScript", "Mode"));
        Assert.Contains("merged by script and property name", game.Report);
        Assert.Contains("both changed script MyQuestScript property Level; ModB.esm's value is kept", game.Report);
    }

    // Not in the design's list: the forward path (two losers, the winner left the script data alone).
    [Fact]
    public void Two_losers_change_different_script_properties_both_are_kept()
    {
        using var game = new Game(BaseVmad);
        static void Adds(Quest q, string script) => q.VirtualMachineAdapter!.Scripts.Add(new ScriptEntry { Name = script, Properties = [] });
        game.Mod("ModA.esm", q => { Prop(q, "MyQuestScript", "Count").Data = 5; Adds(q, "ScriptOfA"); });
        game.Mod("ModB.esm", q => { Prop(q, "MyQuestScript", "Level").Data = 7; Adds(q, "ScriptOfB"); });
        game.Mod("ModC.esm", q => q.Name = "Renamed");
        Ok(game.Patch());
        var quest = game.Quest();
        Assert.Equal("Renamed", quest.Name?.String);
        Assert.Equal((5, 7), (Value(quest, "MyQuestScript", "Count"), Value(quest, "MyQuestScript", "Level")));
        // merged with no Choice row: the decisions say so all the same (0.41.0)
        var scripts = PatchChoicesTests.Field(Decisions(game), "000800:Base.esm", "VirtualMachineAdapter");
        Assert.Equal(("merged", false), (scripts.GetProperty("decision").GetString(), scripts.GetProperty("choice").GetBoolean()));
        Assert.Matches("ScriptOfA.*ScriptOfB|ScriptOfB.*ScriptOfA", scripts.GetProperty("patchValue").GetString()!);
    }

    // ---------- dialogue topics and lines (step 5c, tests 13-18) ----------

    /// <summary>The base quest's dialogue: topic B_Topic with lines B_Info1 (one response, one condition) and B_Info2,
    /// listed in that order in its TopicInfoList.</summary>
    static void BaseDialog(StarfieldMod b, Quest q)
    {
        var topic = new DialogTopic(b) { EditorID = "B_Topic", Quest = q.ToLink<IQuestGetter>(), Priority = 50, TopicInfoList = [] };
        q.DialogTopics.Add(topic);
        foreach (var (edid, text) in new[] { ("B_Info1", "Hello"), ("B_Info2", "Goodbye") })
        {
            var info = new DialogResponses(b) { EditorID = edid, Prompt = "base prompt" };
            info.Responses.Add(new DialogResponse { ResponseText = text, WEMFile = 1 });
            info.Conditions.Add(Cond(1));
            topic.Responses.Add(info);
            topic.TopicInfoList.Add(info.ToLink<IDialogResponsesGetter>());
        }
    }

    static DialogTopic Topic(Quest q) => q.DialogTopics.Single(t => t.EditorID == "B_Topic");
    static DialogResponses Info(Quest q, string edid) => Topic(q).Responses.Single(i => i.EditorID == edid);

    // 0.36.0, code review round 6: a quest that Mutagen can't read in the last mod went in as the parent of a patched line
    // from the copies before it, so the patch undid that mod's quest
    [Theory]
    [InlineData("QUST")]
    [InlineData("DIAL")]
    public void A_line_whose_parent_mutagen_cant_read_is_not_built(string sig)
    {
        using var game = new Game(BaseDialog);
        game.Mod("ModA.esm", q => Info(q, "B_Info1").Prompt = "A prompt");
        game.Mod("ModB.esm", q => Info(q, "B_Info1").StartScenePhase = "B phase");
        game.Mod("ModC.esm", q => { q.Name = "C quest"; Topic(q).Priority = 70; Topic(q).Responses.Clear(); });
        PatchCellsTests.MakeUnreadable(Path.Combine(game.Data, "ModC.esm"), sig);
        var (code, stdout, stderr) = game.Patch();
        Assert.True(code == 2, stdout + stderr);   // 0.36.1: a record to do by hand
        Assert.Contains("Mutagen can't read ModC.esm's copy", game.Report);
        Assert.False(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")), stdout);
    }

    // code review 0.19.0, round 3: a topic added as a parent in the line pass and dropped in the quest pass leaves no
    // "is in the patch" note behind
    [Fact]
    public void Parent_topic_dropped_with_its_quest_leaves_no_in_the_patch_note()
    {
        using var game = new Game(BaseDialog);
        game.Mod("ModA.esm", q => Info(q, "B_Info1").Prompt = "A prompt");
        game.Mod("ModB.esm", q => Info(q, "B_Info1").StartScenePhase = "B phase");
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, new[] { "*Base.esm", "*ModA.esm", "*ModB.esm" });
        var lo = LoadOrderSetup.Build(game.Data, txt);
        var questKey = FormKey.Factory(QuestFk);
        PatchCommand.Plan plan;
        try
        {
            PatchCommand.ComposeFailsForTest.Value = k => k == questKey;
            plan = PatchCommand.Build(lo, Analyzer.Run(lo.Plugins), new HashSet<string>(), new List<PatchCommand.Pick>());
        }
        finally
        {
            PatchCommand.ComposeFailsForTest.Value = null;
            foreach (var p in lo.Plugins) p.Mod.Dispose();
        }
        Assert.Empty(plan.Records);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("is in the patch as the parent of"));
        Assert.Contains(plan.Notes, n => n.Contains("[000801:Base.esm] was needed only as the parent of patched dialogue"));
        Assert.Contains(plan.NotBuilt, r => r.EditorID == "B_Info1");
        // 0.20.0 F2: the refusal rows list the changed fields (they were empty)
        Assert.All(plan.NotBuilt.Where(r => r.EditorID == "B_Info1"), r => Assert.NotEmpty(r.Fields));
    }

    static JsonElement Decisions(Game game) => JsonDocument.Parse(File.ReadAllText(Path.Combine(game.Out, "patch-decisions.json"))).RootElement;

    // 0.41.0: a record the choices file leaves alone is not one to do by hand, and a report with nothing to patch names both reasons
    [Fact]
    public void A_scene_left_alone_is_not_to_do_by_hand()
    {
        static void Has(Quest q, uint flags)
        {
            q.Scenes.Clear();
            q.Scenes.Add(new Scene(new FormKey(q.FormKey.ModKey, 0x801), StarfieldRelease.Starfield) { EditorID = "B_Scene", Quest = q.ToNullableLink<IQuestGetter>(), Flags = (Scene.Flag)flags });
        }
        using var game = new Game(q => Has(q, 0));
        game.Mod("ModA.esm", q => { q.Name = "A name"; Has(q, 1); });
        game.Mod("ModB.esm", q => { q.Summary = "B summary"; Has(q, 0); });
        string Leave(params string[] records)
        {
            File.WriteAllLines(Path.Combine(game.Dir, "choices.txt"), records.Select(r => r + ":Base.esm=leave-alone"));
            return Path.Combine(game.Dir, "choices.txt");
        }
        const string quest = "000800", scene = "000801";

        var run = game.Patch("--choices", Leave(quest));
        Assert.True(run.Code == 2, run.Stdout + run.Stderr);
        Assert.StartsWith("RESULT: OK, nothing to patch: 0 forwardable fields, 1 record not built, 1 to do by hand, 1 record left alone (report: ", ExeTests.ResultLine(run.Stdout));
        Assert.Contains("Nothing to patch: your choices file leaves out the record under Left alone, the record under Not built could not be built, and this run brings back no other change.", game.Report);
        var d = Decisions(game);
        var row = Assert.Single(d.GetProperty("notBuilt").EnumerateArray());
        Assert.Equal((scene + ":Base.esm", "Scene", "B_Scene", true), (row.GetProperty("formKey").GetString(), row.GetProperty("recordType").GetString(), row.GetProperty("editorID").GetString(), row.GetProperty("toDoByHand").GetBoolean()));
        Assert.Equal(["Flags"], row.GetProperty("fields").EnumerateArray().Select(f => f.GetString()));
        Assert.StartsWith("scenes and dialogue branches are not built", row.GetProperty("why").GetString());
        Assert.Equal((1, 1, 1), (d.GetProperty("counts").GetProperty("recordsNotBuilt").GetInt32(), d.GetProperty("counts").GetProperty("toDoByHand").GetInt32(), d.GetProperty("counts").GetProperty("recordsLeftAlone").GetInt32()));

        // a choice that keeps today's value, beside a record that can't be built
        run = game.Patch("--pick", quest + ":Base.esm:Name=ModB.esm");
        Assert.True(run.Code == 2, run.Stdout + run.Stderr);
        Assert.Contains("Nothing to patch: your choices keep the values the game uses today, the record under Not built could not be built, and this run brings back no other change.", game.Report);

        run = game.Patch("--choices", Leave(scene));
        Assert.True(run.Code == 0, run.Stdout + run.Stderr);
        Assert.Contains(", 0 records not built, 1 record left alone, ", ExeTests.ResultLine(run.Stdout));
        Assert.DoesNotContain("## Not built", game.Report);
    }

    [Fact]
    public void Scene_and_branch_still_not_built_with_new_reason()
    {
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(IDialogTopicGetter)));
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(IDialogResponsesGetter)));
        Assert.Equal("scenes and dialogue branches are not built by this version: sf-mod-check can't merge their fields yet, so make that change in the Creation Kit", PatchCommand.WhyNotBuilt(typeof(ISceneGetter)));
        Assert.Equal("scenes and dialogue branches are not built by this version: sf-mod-check can't merge their fields yet, so make that change in the Creation Kit", PatchCommand.WhyNotBuilt(typeof(IDialogBranchGetter)));
    }

    [Fact]
    public void Quest_with_a_nonzero_unknown_and_a_patched_topic_reads_back()
    {
        // code review 0.19.0, round 2: with a topic in the patch the quest's dialogue group (and its Unknown) is written
        using var game = new Game((b, q) => { BaseDialog(b, q); q.Unknown = 7; });
        game.Mod("ModA.esm", q => Info(q, "B_Info1").Prompt = "A prompt");
        game.Mod("ModB.esm", q => Info(q, "B_Info1").StartScenePhase = "B phase");
        Ok(game.Patch());
    }

    [Fact]
    public void Patch_with_quest_and_dialogue_reads_back_and_passes_gap_and_check()
    {
        using var game = new Game(BaseDialog);
        game.Mod("ModA.esm", q => { q.Stages.Add(Stage(15, "A 15")); Info(q, "B_Info1").Prompt = "A prompt"; Topic(q).Priority = 60; });
        game.Mod("ModB.esm", q => { q.Name = "Renamed"; Info(q, "B_Info1").StartScenePhase = "B phase"; Info(q, "B_Info2").Prompt = "B prompt"; });
        Ok(game.Patch());
        var quest = game.Quest();
        Assert.Equal(new[] { 10, 15, 20 }, quest.Stages.Select(s => (int)s.Index));
        var topic = Assert.Single(quest.DialogTopics);
        Assert.Equal(60f, topic.Priority);
        Assert.Equal(new[] { "B_Info1" }, topic.Responses.Select(i => i.EditorID));
        game.CloseAll();
        var patch = Path.Combine(game.Out, "ConflictPatch.esm");
        var gap = ExeTests.RunSplit("gap", patch, "--data", game.Data);
        Assert.True(gap.Code == 0, gap.Stdout + gap.Stderr);
        var check = ExeTests.RunSplit("check", patch, "--data", game.Data);
        Assert.True(check.Code == 0, check.Stdout + check.Stderr);
        Assert.DoesNotContain("ERROR", check.Stdout);
    }
}
