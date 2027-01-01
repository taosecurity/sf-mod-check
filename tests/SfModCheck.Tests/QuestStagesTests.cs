// The quest-stage check (0.19.0): made-up quests on the test plugin, with made-up scripts built byte by byte
// (PexBytes) and written as loose files beside the plugin. No game data.
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class QuestStagesTests
{
    const string Unset = "quest-stage-unset", Missing = "quest-stage-missing";

    static Quest StageQuest(StarfieldMod m, string editorId, params int[] stages)
    {
        var q = m.Quests.AddNew(editorId);
        foreach (var s in stages) q.Stages.Add(new QuestStage { Index = (ushort)s });
        return q;
    }

    static ScriptEntry Script(string name, params ScriptProperty[] props)
    {
        var e = new ScriptEntry { Name = name };
        foreach (var p in props) e.Properties.Add(p);
        return e;
    }

    /// <summary>A loose script beside the plugin: one object with an OnInit function holding the code given.</summary>
    static void WriteScript(World w, string name, string parent, PIns[] code, (string, string, PV)[]? vars = null,
        (string, string)[]? locals = null, PFn[]? more = null)
    {
        var fns = new List<PFn> { new("OnInit", Locals: locals ?? [("::temp0", "Bool")], Code: code) };
        if (more != null) fns.AddRange(more);
        var bytes = PexBytes.Build([new PObj(name, parent, Vars: vars, States: [("", fns.ToArray())])]);
        var path = Path.Combine([w.Dir, "Scripts", .. name.Split(':')]) + ".pex";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    static PIns SetStage(string on, PV stage) => PIns.CallMethod("SetStage", on, "::temp0", stage);

    [Fact]
    public void Unset_stage_and_set_but_missing_stage_are_warned()
    {
        using var w = new World();
        WriteScript(w, "SFM:StageScript", "Quest", [SetStage("self", PV.Int(20)), SetStage("self", PV.Int(40))]);
        var p = w.Build("unset", m =>
        {
            var q = StageQuest(m, "SFM_StageQuest", 10, 20, 30);
            q.Stages[0].Flags = QuestStage.Flag.RunOnStart;
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:StageScript"));
        });
        var r = w.Check(p);
        Expect.Finding(r, "WARNING", Unset, "SFM_StageQuest");
        var unset = Assert.Single(r.Findings, f => f.Check == Unset);
        Assert.Contains("sets stage 30 (1 of 3)", unset.Text);
        var missing = Assert.Single(r.Findings, f => f.Check == Missing);
        Assert.Equal("WARNING", missing.Severity);
        Assert.Contains("script SFM:StageScript sets stage 40 on SFM_StageQuest", missing.Text);
        Assert.Contains("has no stage 40", missing.Text);
    }

    [Fact]
    public void Correct_quest_stays_quiet()
    {
        using var w = new World();
        // stage 10: start stage; 20: a response's end; 30: a scene's begin; 40: a response fragment through GetOwningQuest
        // and a cast; 50: an int property the record sets; 60: a helper function called with a constant
        WriteScript(w, "SFM:InfoFragment", "TopicInfo",
        [
            PIns.CallMethod("GetOwningQuest", "self", "::temp1"),
            new PIns(0x0E, [PV.Id("kmyQuest"), PV.Id("::temp1")]),
            SetStage("kmyQuest", PV.Int(40)),
        ], locals: [("::temp0", "Bool"), ("::temp1", "Quest"), ("kmyQuest", "Quest")]);
        WriteScript(w, "SFM:GoodQuestScript", "Quest",
        [
            SetStage("self", PV.Id("::Stage_var")),
            PIns.CallMethod("Advance", "self", "::NoneVar", PV.Int(60)),
        ], vars: [("::Stage_var", "Int", PV.Int(0))], more:
        [
            new PFn("Advance", Params: [("aiStage", "Int")], Locals: [("::temp0", "Bool")], Code: [SetStage("self", PV.Id("aiStage"))]),
        ]);
        var p = w.Build("good", m =>
        {
            var q = StageQuest(m, "SFM_GoodQuest", 10, 20, 30, 40, 50, 60);
            q.Stages[0].Flags = QuestStage.Flag.RunOnStart;
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:GoodQuestScript", new ScriptIntProperty { Name = "Stage", Data = 50 }));
            var topic = new DialogTopic(m) { EditorID = "SFM_GoodTopic", Quest = q.ToLink<IQuestGetter>() };
            q.DialogTopics.Add(topic);
            var info = new DialogResponses(m) { EditorID = "SFM_GoodInfo", SetParentQuestStage = new DialogSetParentQuestStage { OnBegin = -1, OnEnd = 20 } };
            info.VirtualMachineAdapter = new DialogResponsesAdapter { ScriptFragments = new ScriptFragments { Script = Script("SFM:InfoFragment") } };
            topic.Responses.Add(info);
            var scene = new Scene(m) { EditorID = "SFM_GoodScene", Quest = q.ToNullableLink<IQuestGetter>(), SetParentQuestStage = new SceneSetParentQuestStage { OnBegin = 30, OnEnd = -1 } };
            q.Scenes.Add(scene);
        });
        var r = w.Check(p);
        Expect.No(r, Unset);
        Expect.No(r, Missing);
    }

    [Fact]
    public void Calls_on_another_object_are_not_credited_to_the_scripts_own_quest()
    {
        // code review 0.19.0, round 2: GetOwningQuest on a property (an alias of another quest) is not this quest, and a
        // same-named helper called on another object is not this script's helper
        using var w = new World();
        WriteScript(w, "SFM:OtherScript", "Quest",
        [
            PIns.CallMethod("GetOwningQuest", "::OtherAlias_var", "::temp1"),
            SetStage("::temp1", PV.Int(90)),
            PIns.CallMethod("Advance", "::OtherScript_var", "::NoneVar", PV.Int(80)),
            PIns.CallMethod("Advance", "self", "::NoneVar", PV.Int(10)),
        ], vars: [("::OtherAlias_var", "ReferenceAlias", PV.None), ("::OtherScript_var", "Quest", PV.None)],
           locals: [("::temp0", "Bool"), ("::temp1", "Quest")], more:
        [
            new PFn("Advance", Params: [("aiStage", "Int")], Locals: [("::temp0", "Bool")], Code: [SetStage("self", PV.Id("aiStage"))]),
        ]);
        var p = w.Build("other", m =>
        {
            var q = StageQuest(m, "SFM_OtherQuest", 10);
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:OtherScript"));
        });
        var r = w.Check(p);
        Expect.No(r, Missing);
        Expect.No(r, Unset);
    }

    [Fact]
    public void A_property_default_counts_as_set_but_never_as_missing()
    {
        using var w = new World();
        WriteScript(w, "SFM:DefaultScript", "Quest", [SetStage("self", PV.Id("::Stage_var"))], vars: [("::Stage_var", "Int", PV.Int(-1))]);
        var p = w.Build("default", m =>
        {
            var q = StageQuest(m, "SFM_DefaultQuest", 10);
            q.Stages[0].Flags = QuestStage.Flag.RunOnStart;
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:DefaultScript"));
        });
        var r = w.Check(p);
        Expect.No(r, Missing);
        Expect.No(r, Unset);
    }

    [Fact]
    public void A_stage_number_worked_out_at_run_time_gives_one_note()
    {
        using var w = new World();
        WriteScript(w, "SFM:DynamicScript", "Quest",
        [
            PIns.CallMethod("GetCurrentStageID", "self", "::temp1"),
            new PIns(0x01, [PV.Id("::temp2"), PV.Id("::temp1"), PV.Int(10)]),   // iadd: the current stage + 10
            SetStage("self", PV.Id("::temp2")),
        ], locals: [("::temp0", "Bool"), ("::temp1", "Int"), ("::temp2", "Int")]);
        var p = w.Build("dynamic", m =>
        {
            var q = StageQuest(m, "SFM_DynamicQuest", 10, 20, 30);
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:DynamicScript"));
        });
        var r = w.Check(p);
        var f = Assert.Single(r.Findings, f => f.Check == Unset);
        Assert.Equal("NOTE", f.Severity);
        Assert.Contains("SFM_DynamicQuest", f.Text);
        Assert.Contains("worked out while the game runs", f.Text);
        Expect.No(r, Missing);
    }

    [Fact]
    public void An_unreadable_script_turns_the_unset_rule_into_one_note()
    {
        using var w = new World();
        // a script that isn't a compiled script at all
        var bad = Path.Combine(w.Dir, "Scripts", "SFM", "BrokenScript.pex");
        Directory.CreateDirectory(Path.GetDirectoryName(bad)!);
        File.WriteAllBytes(bad, [1, 2, 3, 4, 5, 6, 7, 8]);
        WriteScript(w, "SFM:SetsMissing", "Quest", [SetStage("self", PV.Int(99))]);
        var p = w.Build("unreadable", m =>
        {
            var q = StageQuest(m, "SFM_BrokenQuest", 10, 20);
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:BrokenScript"));
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:SetsMissing"));
        });
        var r = w.Check(p);
        var f = Assert.Single(r.Findings, f => f.Check == Unset);
        Assert.Equal("NOTE", f.Severity);
        Assert.Contains("1 attached script(s) couldn't be found or read (e.g. SFM:BrokenScript", f.Text);
        // the missing rule still runs
        Expect.Finding(r, "WARNING", Missing, "sets stage 99 on SFM_BrokenQuest");
    }

    [Fact]
    public void A_mod_parent_script_is_read_but_a_native_base_type_is_not()
    {
        using var w = new World();
        // a made-up base type with a native function whose own code sets stage 0 (as the game's base types can)
        var baseBytes = PexBytes.Build([new PObj("SFMBaseType", "", States: [("",
        [
            new PFn("NativeThing", Flags: 2),
            new PFn("ResetAll", Locals: [("::temp0", "Bool")], Code: [SetStage("self", PV.Int(0))]),
        ])])]);
        File.WriteAllBytes(Path.Combine(w.Sub("Scripts"), "SFMBaseType.pex"), baseBytes);
        WriteScript(w, "SFM:ParentScript", "SFMBaseType", [SetStage("self", PV.Int(20))]);
        WriteScript(w, "SFM:ChildScript", "SFM:ParentScript", [SetStage("self", PV.Int(10))]);
        var p = w.Build("parent", m =>
        {
            var q = StageQuest(m, "SFM_ParentQuest", 10, 20);
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:ChildScript"));
        });
        var r = w.Check(p);
        Expect.No(r, Unset);     // 20 comes from the mod's parent script
        Expect.No(r, Missing);   // the base type's stage 0 isn't the plugin's call
    }

    [Fact]
    public void A_fragment_of_a_stage_the_quest_no_longer_has_is_not_read()
    {
        using var w = new World();
        // stage 10's fragment sets stage 20; a fragment left from a deleted stage 99 sets stage 77, which doesn't
        // exist, and stage 30, which does: neither call can run
        WriteScript(w, "SFM:QF_FragQuest", "Quest", [], more:
        [
            new PFn("Fragment_Stage_0010_Item_00", Locals: [("::temp0", "Bool")], Code: [SetStage("self", PV.Int(20))]),
            new PFn("Fragment_Stage_0099_Item_00", Locals: [("::temp0", "Bool")], Code: [SetStage("self", PV.Int(77)), SetStage("self", PV.Int(30))]),
        ]);
        var p = w.Build("deadfrag", m =>
        {
            var q = StageQuest(m, "SFM_FragQuest", 10, 20, 30);
            q.Stages[0].Flags = QuestStage.Flag.RunOnStart;
            q.VirtualMachineAdapter = new QuestAdapter { Script = Script("SFM:QF_FragQuest") };
            q.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = 10, ScriptName = "SFM:QF_FragQuest", FragmentName = "Fragment_Stage_0010_Item_00" });
            q.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = 99, ScriptName = "SFM:QF_FragQuest", FragmentName = "Fragment_Stage_0099_Item_00" });
        });
        var r = w.Check(p);
        Expect.No(r, Missing);   // stage 77 is only in the dead fragment
        var unset = Assert.Single(r.Findings, f => f.Check == Unset);
        Assert.Equal("WARNING", unset.Severity);
        Assert.Contains("sets stage 30 (1 of 3)", unset.Text);   // 20 comes from the live fragment, 30 only from the dead one
    }

    [Fact]
    public void A_negative_stage_from_a_property_is_a_placeholder()
    {
        using var w = new World();
        WriteScript(w, "SFM:GenericScript", "Quest", [SetStage("self", PV.Id("::StageToSet_var"))], vars: [("::StageToSet_var", "Int", PV.Int(0))]);
        var p = w.Build("negative", m =>
        {
            var q = StageQuest(m, "SFM_NegativeQuest", 10);
            q.Stages[0].Flags = QuestStage.Flag.RunOnStart;
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:GenericScript", new ScriptIntProperty { Name = "StageToSet", Data = -1 }));
        });
        var r = w.Check(p);
        Expect.No(r, Missing);
        Expect.No(r, Unset);
    }

    [Fact]
    public void Skipped_with_no_assets()
    {
        using var w = new World();
        var p = w.Build("noassets", m => StageQuest(m, "SFM_NoAssetsQuest", 10, 20));
        Expect.Finding(w.Check(p), "WARNING", Unset, "SFM_NoAssetsQuest");
        Expect.No(w.Check(p, o => o.NoAssets = true), Unset);
    }

    // code-review round 1 (2026-11-25): a static or parent call's result replaces what the variable held before
    [Fact]
    public void A_static_call_result_is_not_the_owning_quest_any_more()
    {
        using var w = new World();
        WriteScript(w, "SFM:StaticScript", "Quest",
        [
            PIns.CallMethod("GetOwningQuest", "self", "::temp1"),
            PIns.CallStatic("SFM:Lib", "GetOtherQuest", "::temp1"),
            SetStage("::temp1", PV.Int(50)),
            PIns.CallMethod("GetOwningQuest", "self", "::temp1"),
            PIns.CallParent("GetOtherQuest", "::temp1"),
            SetStage("::temp1", PV.Int(60)),
        ], locals: [("::temp0", "Bool"), ("::temp1", "Quest")]);
        var p = w.Build("static", m =>
        {
            var q = StageQuest(m, "SFM_StaticQuest", 10);
            q.Stages[0].Flags = QuestStage.Flag.RunOnStart;
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:StaticScript"));
        });
        var r = w.Check(p);
        Expect.No(r, Missing);
    }

    // 0.43.0: the shape of the game's default scripts. The script keeps the stage in a property, its parent script calls
    // a global function with the quest and the stage, and that one calls another, which has the SetStage call. Without a
    // quest in the property, the parent takes the owning quest.
    static void DefaultScripts(World w)
    {
        var lib = PexBytes.Build([new PObj("SFM:Lib", "ScriptObject", States: [("",
        [
            new PFn("TryToSet", Flags: 1, Params: [("Caller", "ScriptObject"), ("TheQuest", "Quest"), ("TheStage", "Int"), ("Before", "Int")], Locals: [("::nonevar", "None")],
                Code: [PIns.CallStatic("SFM:Lib", "SafeSet", "::nonevar", PV.Id("TheQuest"), PV.Id("TheStage"))]),
            new PFn("SafeSet", Flags: 1, Params: [("TheQuest", "Quest"), ("TheStage", "Int")], Locals: [("::temp0", "Bool")],
                Code: [PIns.CallMethod("setStage", "TheQuest", "::temp0", PV.Id("TheStage"))]),
        ])])]);
        File.WriteAllBytes(Path.Combine(w.Sub("Scripts/SFM"), "Lib.pex"), lib);
        WriteScript(w, "SFM:SetterParent", "Quest",
        [
            PIns.Assign("questToSet", PV.Id("::QuestToSet_var")),
            new(0x0F, [PV.Id("::temp2"), PV.Id("questToSet"), PV.None]),
            new(0x16, [PV.Id("::temp2"), PV.Int(2)]),
            PIns.CallMethod("GetOwningQuest", "self", "questToSet"),
            PIns.CallStatic("sfm:lib", "trytoset", "::nonevar", PV.Id("self"), PV.Id("questToSet"), PV.Id("::StageToSet_var"), PV.Id("::PrereqStage_var")),
        ], vars: [("::QuestToSet_var", "Quest", PV.None), ("::StageToSet_var", "Int", PV.Int(-1)), ("::PrereqStage_var", "Int", PV.Int(-1))],
            locals: [("::nonevar", "None"), ("::temp2", "Bool"), ("questToSet", "Quest")]);
        WriteScript(w, "SFM:Setter", "SFM:SetterParent", []);
    }

    static ScriptEntry Setter(int stage, Quest? quest = null)
    {
        var e = Script("SFM:Setter", new ScriptIntProperty { Name = "StageToSet", Data = stage }, new ScriptIntProperty { Name = "PrereqStage", Data = 5 });
        if (quest != null) e.Properties.Add(new ScriptObjectProperty { Name = "QuestToSet", Object = quest.ToLink<IStarfieldMajorRecordGetter>() });
        return e;
    }

    [Fact]
    public void A_stage_a_global_function_sets_counts_with_what_the_call_passes()
    {
        using var w = new World();
        DefaultScripts(w);
        var p = w.Build("defaults", m =>
        {
            var own = StageQuest(m, "SFM_OwnQuest", 20, 30);
            var other = StageQuest(m, "SFM_OtherQuest", 20, 30);
            own.VirtualMachineAdapter = new QuestAdapter();
            own.VirtualMachineAdapter.Scripts.Add(Setter(20));          // no quest in the property: its own
            var third = StageQuest(m, "SFM_ThirdQuest", 30);
            third.VirtualMachineAdapter = new QuestAdapter();
            third.VirtualMachineAdapter.Scripts.Add(Setter(30, other));  // the quest in the property, not its own
        });
        var r = w.Check(p);
        Expect.No(r, Missing);   // the stage the script waits for (5) isn't one it sets
        var unset = r.Findings.Where(f => f.Check == Unset).ToList();
        Assert.Equal(3, unset.Count);
        Assert.All(unset, f => Assert.Equal("WARNING", f.Severity));
        Assert.Contains(unset, f => f.Text.StartsWith("SFM_OwnQuest") && f.Text.Contains("sets stage 30 (1 of 2)"));
        Assert.Contains(unset, f => f.Text.StartsWith("SFM_OtherQuest") && f.Text.Contains("sets stage 20 (1 of 2)"));
        Assert.Contains(unset, f => f.Text.StartsWith("SFM_ThirdQuest") && f.Text.Contains("sets stage 30 (1 of 1)"));
    }

    [Fact]
    public void A_global_function_that_sets_a_stage_the_quest_lacks_is_warned()
    {
        using var w = new World();
        DefaultScripts(w);
        var p = w.Build("defaultsmissing", m =>
        {
            var q = StageQuest(m, "SFM_LackingQuest", 10);
            q.Stages[0].Flags = QuestStage.Flag.RunOnStart;
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Setter(40));
        });
        var r = w.Check(p);
        Expect.No(r, Unset);
        Assert.Contains("script SFM:Setter sets stage 40 on SFM_LackingQuest", Assert.Single(r.Findings, f => f.Check == Missing).Text);
    }

    // a stage that the global function itself names counts; one it works out from what the call passes isn't known
    [Fact]
    public void A_global_functions_own_stage_counts_and_a_stage_it_works_out_is_unknown()
    {
        using var w = new World();
        var lib = PexBytes.Build([new PObj("SFM:Lib", "ScriptObject", States: [("",
        [
            new PFn("SetTwenty", Flags: 1, Params: [("TheQuest", "Quest")], Locals: [("::temp0", "Bool")], Code: [SetStage("TheQuest", PV.Int(20))]),
            new PFn("SetNext", Flags: 1, Params: [("TheQuest", "Quest"), ("TheStage", "Int")], Locals: [("::temp0", "Bool")],
                Code: [new(0x01, [PV.Id("TheStage"), PV.Id("TheStage"), PV.Int(1)]), SetStage("TheQuest", PV.Id("TheStage"))]),
        ])])]);
        File.WriteAllBytes(Path.Combine(w.Sub("Scripts/SFM"), "Lib.pex"), lib);
        WriteScript(w, "SFM:LibScript", "Quest",
            [PIns.CallStatic("SFM:Lib", "SetTwenty", "::temp0", PV.Id("self")), PIns.CallStatic("SFM:Lib", "SetNext", "::temp0", PV.Id("self"), PV.Int(30))]);
        var p = w.Build("libstages", m =>
        {
            var q = StageQuest(m, "SFM_LibQuest", 31);
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:LibScript"));
        });
        Assert.Contains("sets stage 20 on SFM_LibQuest", Assert.Single(w.Check(p).Findings, f => f.Check == Missing).Text);
    }

    /// <summary>A quest's script that calls the first function of a library, and what check says. functions: the library's code, by place.</summary>
    static Result Library(World w, int functions, Func<int, PIns[]> code)
    {
        var lib = PexBytes.Build([new PObj("SFM:Lib", "ScriptObject", States: [("", [.. Enumerable.Range(0, functions).Select(i => new PFn($"F{i}", Flags: 1, Params: [("TheQuest", "Quest")], Locals: [("::temp0", "Bool")], Code: code(i)))])])]);
        File.WriteAllBytes(Path.Combine(w.Sub("Scripts/SFM"), "Lib.pex"), lib);
        WriteScript(w, "SFM:Caller", "Quest", [PIns.CallStatic("SFM:Lib", "F0", "::temp0", PV.Id("self"))]);
        return w.Check(w.Build("library", m =>
        {
            var q = StageQuest(m, "SFM_LibQuest", 10);
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:Caller"));
        }));
    }
    static PIns Next(int i) => PIns.CallStatic("SFM:Lib", $"F{i + 1}", "::temp0", PV.Id("TheQuest"));

    /// <summary>Each function calls the next. Up to the limit the stage is found; past it nothing is said to be unset, and a very long chain ends too.</summary>
    [Theory]
    [InlineData(QuestStages.MaxGlobals, true)]
    [InlineData(QuestStages.MaxGlobals + 1, false)]
    [InlineData(10000, false)]
    public void A_long_chain_of_global_functions_is_followed_to_a_fixed_depth(int length, bool followed)
    {
        using var w = new World();
        var r = Library(w, length, i => i == length - 1 ? [SetStage("TheQuest", PV.Int(10))] : [Next(i)]);
        if (followed) Expect.No(r, Unset);
        else
        {
            var f = Assert.Single(r.Findings, f => f.Check == Unset);
            Assert.Equal("NOTE", f.Severity);
            Assert.Contains("1 script(s) couldn't be found or read to the end (e.g. SFM:Lib: more than 16 global functions, each called by the one before)", f.Text);
        }
    }

    /// <summary>Each function calls the next one twice: the list of calls doesn't double at each step.</summary>
    [Fact]
    public void A_call_that_comes_twice_is_kept_once()
    {
        using var w = new World();
        var r = Library(w, QuestStages.MaxGlobals, i => i == QuestStages.MaxGlobals - 1 ? [SetStage("TheQuest", PV.Int(10)), SetStage("TheQuest", PV.Int(77))] : [Next(i), Next(i)]);
        Expect.No(r, Unset);
        Assert.Single(r.Findings, f => f.Check == Missing);
        var st = new QuestStages.State();
        var pex = Pex.ReadFile(Path.Combine(w.Dir, "Scripts", "SFM", "Lib.pex"));
        Assert.Equal(2, QuestStages.GlobalCalls("SFM:Lib", "F0", _ => (pex, null), st, 1).Count);
    }

    // a script compiled before the global function got its second parameter passes one value only: the stage isn't known
    [Fact]
    public void A_call_that_passes_fewer_values_than_the_function_takes_has_an_unknown_stage()
    {
        using var w = new World();
        var lib = PexBytes.Build([new PObj("SFM:Lib", "ScriptObject", States: [("",
            [new PFn("SetIt", Flags: 1, Params: [("TheQuest", "Quest"), ("TheStage", "Int")], Locals: [("::temp0", "Bool")], Code: [SetStage("TheQuest", PV.Id("TheStage"))])])])]);
        File.WriteAllBytes(Path.Combine(w.Sub("Scripts/SFM"), "Lib.pex"), lib);
        WriteScript(w, "SFM:OldScript", "Quest", [PIns.CallStatic("SFM:Lib", "SetIt", "::temp0", PV.Id("self"))]);
        var p = w.Build("oldcall", m =>
        {
            var q = StageQuest(m, "SFM_OldQuest", 10);
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:OldScript"));
        });
        var r = w.Check(p);
        Expect.No(r, Missing);
        var f = Assert.Single(r.Findings, f => f.Check == Unset);
        Assert.Equal("NOTE", f.Severity);
        Assert.Contains("1 SetStage call(s) take the stage number from a value worked out while the game runs", f.Text);
    }

    [Fact]
    public void A_global_function_that_calls_itself_ends_the_scan()
    {
        using var w = new World();
        var lib = PexBytes.Build([new PObj("SFM:Loop", "ScriptObject", States: [("",
        [
            new PFn("Again", Flags: 1, Params: [("TheQuest", "Quest"), ("TheStage", "Int")], Locals: [("::temp0", "Bool")],
                Code: [PIns.CallStatic("SFM:Loop", "Again", "::temp0", PV.Id("TheQuest"), PV.Id("TheStage")), SetStage("TheQuest", PV.Id("TheStage"))]),
        ])])]);
        File.WriteAllBytes(Path.Combine(w.Sub("Scripts/SFM"), "Loop.pex"), lib);
        WriteScript(w, "SFM:LoopScript", "Quest", [PIns.CallStatic("SFM:Loop", "Again", "::temp0", PV.Id("self"), PV.Int(10))]);
        var p = w.Build("loop", m =>
        {
            var q = StageQuest(m, "SFM_LoopQuest", 10);
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:LoopScript"));
        });
        var r = w.Check(p);
        Expect.No(r, Unset);
        Expect.No(r, Missing);
    }

    // 0.20.0 F4: a script name with a line break goes through SafeText.OneLine in the finding text
    [Fact]
    public void A_script_name_with_a_line_break_stays_on_one_line_in_the_finding()
    {
        using var w = new World();
        var p = w.Build("badname", m =>
        {
            var q = StageQuest(m, "SFM_BadNameQuest", 10, 20);
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:Bad\nName"));
        });
        var r = w.Check(p);
        var f = Assert.Single(r.Findings, f => f.Check == Unset && f.Severity == "NOTE" && f.Text.Contains("SFM:Bad"));
        Assert.DoesNotContain('\n', f.Text);
        Assert.DoesNotContain('\r', f.Text);
    }

    // 0.20.0 F5: the hint says any error in the check can stop it, not only an unreadable script
    [Fact]
    public void The_check_stopped_hint_names_any_error()
    {
        var hint = Hints.ByCheck["quest-stage-unset"];
        Assert.Contains("any error inside the check", hint);
        Assert.Contains("--verbose", hint);
    }

    // code-review round 1 (2026-11-25): a broken script is one unreadable script, not the end of the check
    [Fact]
    public void A_truncated_script_is_unreadable_and_the_check_goes_on()
    {
        using var w = new World();
        WriteScript(w, "SFM:BrokenScript", "Quest", [SetStage("self", PV.Int(20))]);
        var path = Path.Combine(w.Dir, "Scripts", "SFM", "BrokenScript.pex");
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, bytes[..(bytes.Length * 2 / 3)]);
        var p = w.Build("broken", m =>
        {
            var q = StageQuest(m, "SFM_BrokenQuest", 10, 20);
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:BrokenScript"));
            StageQuest(m, "SFM_PlainQuest", 10, 20);
        });
        var r = w.Check(p);
        Assert.DoesNotContain(r.Findings, f => f.Text.Contains("check stopped"));
        Assert.Contains(r.Findings, f => f.Check == Unset && f.Severity == "NOTE" && f.Text.Contains("SFM:BrokenScript"));
    }
}
