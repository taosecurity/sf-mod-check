// What a quest's stage fragments do (StageEffects.cs): the calls and their targets, "only if", loops, followed
// functions, what can't be told, ranges and the combined list. Made-up plugins and scripts only.
using System.Text.Json;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class StageEffectsTests
{
    /// <summary>A quest SE_Quest with alias 5 SE_Alias, one log entry per stage added, a fragment script SE:QF_Quest and
    /// a quest script SE:QuestScript, and the records its script properties name. Everything stays in memory.</summary>
    sealed class Made
    {
        public readonly StarfieldMod Mod = new(ModKey.FromFileName("SeMod.esm"), StarfieldRelease.Starfield);
        public readonly Quest Quest;
        public readonly ScriptEntry Main = new() { Name = "SE:QF_Quest" }, Own = new() { Name = "SE:QuestScript" };
        public readonly List<PFn> Fragments = new(), OwnFunctions = new();
        public readonly List<(string Name, string Type, PV Value)> Vars = new();
        public readonly List<PProp> Props = new(), OwnProps = new();
        public readonly Dictionary<string, PexFile> Scripts = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<FormKey, string> names = new();
        /// <summary>The record types links were looked up as.</summary>
        public readonly HashSet<Type> Asked = new();

        public Made()
        {
            Quest = Mod.Quests.AddNew("SE_Quest");
            names[Quest.FormKey] = "SE_Quest";
            (Quest.Aliases ??= new()).Add(new QuestReferenceAlias { ID = 5, Name = "SE_Alias" });
            Quest.VirtualMachineAdapter = new QuestAdapter { Script = Main };
            Quest.VirtualMachineAdapter.Scripts.Add(Own);
        }

        public static readonly (string, string)[] Locals =
        [
            ("::temp0", "Quest"), ("::temp1", "Bool"), ("::temp2", "ObjectReference"), ("::temp3", "Int"), ("::temp4", "ObjectReference"),
            ("::temp5", "SE:OtherScript"), ("::temp6", "SE:GoneScript"), ("kmyQuest", "SE:QuestScript"), ("spot", "ObjectReference"), ("::temp7", "SE:Base"),
        ];

        /// <summary>A property of the fragment script; fill: the record it is filled with (null leaves it unfilled).</summary>
        public Made Prop(string name, string type, IMajorRecord? fill = null, short alias = -1, bool own = false)
        {
            (own ? OwnProps : Props).Add(new PProp(name, type, AutoVar: $"::{name}_var"));
            if (!own) Vars.Add(($"::{name}_var", type, PV.None));
            if (fill == null) return this;
            names[fill.FormKey] = fill.EditorID!;
            var p = new ScriptObjectProperty { Name = name, Alias = alias };
            p.Object.SetTo(fill.FormKey);
            (own ? Own : Main).Properties.Add(p);
            return this;
        }

        public QuestLogEntry Stage(int index, params PIns[] code)
        {
            var e = new QuestLogEntry();
            var s = new QuestStage { Index = (ushort)index };
            s.LogEntries.Add(e);
            Quest.Stages.Add(s);
            if (code.Length == 0) return e;
            Fragments.Add(new PFn($"Fragment_{index}", Locals: Locals, Code: code));
            Quest.VirtualMachineAdapter!.Fragments.Add(new QuestScriptFragment
                { Stage = (ushort)index, StageIndex = 0, ScriptName = "SE:QF_Quest", FragmentName = $"Fragment_{index}" });
            return e;
        }

        public string Link(string editorId) => $"{editorId} [{names.Single(n => n.Value == editorId).Key}]";

        public void Script(string name, string parent, params PFn[] fns) =>
            Scripts[name] = Pex.Read(PexBytes.Build([new PObj(name, parent, States: [("", fns)])]), name);

        public StageEffectsResult Build(string? stages = null)
        {
            Scripts.TryAdd("SE:QF_Quest", Pex.Read(PexBytes.Build([new PObj("SE:QF_Quest", "Quest", Vars: Vars.ToArray(), Props: Props.ToArray(),
                States: [("", Fragments.ToArray())])]), "main"));
            Scripts.TryAdd("SE:QuestScript", Pex.Read(PexBytes.Build([new PObj("SE:QuestScript", "Quest",
                Vars: OwnProps.Select(p => (p.AutoVar!, p.Type, PV.None)).ToArray(), Props: OwnProps.ToArray(), States: [("", OwnFunctions.ToArray())])]), "own"));
            var plugin = new PluginInfo(0, "SeMod.esm", false, [], null!);
            var ranges = stages == null ? null : StageEffects.ParseStages(stages, out _);
            return StageEffects.Build(new([(plugin, Quest)], l =>
                {
                    Asked.Add(l.Type);
                    return names.TryGetValue(l.FormKey, out var n) ? $"{n} [{l.FormKey}]" : $"[{l.FormKey}]";
                },
                s => Scripts.TryGetValue(s, out var p) ? (p, null) : (null, "not found"), ranges));
        }
    }

    static PIns Call(string on, string fn, params PV[] args) => PIns.CallMethod(fn, on, "::NoneVar", args);
    static PIns Cast(string to, string from) => new(0x0E, [PV.Id(to), PV.Id(from)]);
    static PIns IfNot(string variable, int offset) => new(0x16, [PV.Id(variable), PV.Int(offset)]);
    static PIns Go(int offset) => new(0x14, [PV.Int(offset)]);
    static StageEffect One(StageEffectsResult r, int stage) => Assert.Single(r.Stages.Single(s => s.Index == stage).Effects);

    [Fact]
    public void Each_kind_of_call_is_listed_with_the_record_its_property_holds()
    {
        var m = new Made();
        var other = m.Mod.Quests.AddNew("SE_Other");
        // only the FormKey and the name matter here, so plain records stand in for the scene and the global
        var scene = m.Mod.MiscItems.AddNew("SE_Scene");
        var global = m.Mod.MiscItems.AddNew("SE_Global");
        var value = m.Mod.ActorValueInformation.AddNew("SE_Value");
        var item = m.Mod.MiscItems.AddNew("SE_Item");
        var spot = m.Mod.Statics.AddNew("SE_Spot");
        m.Prop("OtherQuest", "Quest", other).Prop("MyScene", "Scene", scene).Prop("MyGlobal", "GlobalVariable", global)
            .Prop("MyValue", "ActorValue", value).Prop("MyItem", "MiscObject", item).Prop("Spot", "ObjectReference", spot)
            .Prop("Alias_Who", "ReferenceAlias", m.Quest, alias: 5);
        m.Stage(10,
            Call("self", "Stop"),
            Call("::OtherQuest_var", "Start"),
            Call("self", "CompleteQuest"),
            Call("self", "FailAllObjectives"),
            Call("::MyScene_var", "Start"),
            Call("::MyScene_var", "Stop"),
            Call("::OtherQuest_var", "SetStage", PV.Int(30)),
            Call("::OtherQuest_var", "SetObjectiveCompleted", PV.Int(1), PV.Bool(true)),
            PIns.CallMethod("GetReference", "::Alias_Who_var", "::temp2"),
            Call("::temp2", "MoveTo", PV.Id("::Spot_var"), PV.Flt(0)),
            Call("::Alias_Who_var", "TryToEnable", PV.Bool(false)),
            Call("::temp2", "Disable", PV.Bool(false)),
            Call("::MyGlobal_var", "SetValue", PV.Flt(1)),
            new PIns(0x1D, [PV.Id("Value"), PV.Id("::MyGlobal_var"), PV.Flt(2)]),
            Call("::temp2", "SetValue", PV.Id("::MyValue_var"), PV.Flt(3)),
            Call("::temp2", "AddItem", PV.Id("::MyItem_var"), PV.Int(2), PV.Bool(false)),
            Call("::temp2", "RemoveItem", PV.Id("::MyItem_var"), PV.Int(1)),
            Call("::temp2", "PlayIdle"),
            Call("self", "SetObjectiveDisplayed", PV.Int(1), PV.Bool(true)));
        var r = m.Build();
        var s = Assert.Single(r.Stages);
        Assert.Equal(new[]
        {
            "Quest: Stop() on this quest", $"Quest: Start() on {m.Link("SE_Other")} (property OtherQuest)", "Quest: CompleteQuest() on this quest",
            "Quest: FailAllObjectives() on this quest", $"Scene: Start() on {m.Link("SE_Scene")} (property MyScene)",
            $"Scene: Stop() on {m.Link("SE_Scene")} (property MyScene)", $"OtherStage: SetStage(30) on {m.Link("SE_Other")} (property OtherQuest)",
            $"OtherObjective: SetObjectiveCompleted(1, True) on {m.Link("SE_Other")} (property OtherQuest)",
            $"Move: MoveTo({m.Link("SE_Spot")}, 0) on Alias_Who.GetReference() (Alias_Who is alias 5 SE_Alias)",
            "Enable: TryToEnable(False) on alias 5 SE_Alias (property Alias_Who)",
            "Enable: Disable(False) on Alias_Who.GetReference() (Alias_Who is alias 5 SE_Alias)",
            $"Global: SetValue(1) on {m.Link("SE_Global")} (property MyGlobal)", $"Global: Value = 2 on {m.Link("SE_Global")} (property MyGlobal)",
            $"ActorValue: SetValue({m.Link("SE_Value")}, 3) on Alias_Who.GetReference() (Alias_Who is alias 5 SE_Alias)",
            $"Item: AddItem({m.Link("SE_Item")}, 2, False) on Alias_Who.GetReference() (Alias_Who is alias 5 SE_Alias)",
            $"Item: RemoveItem({m.Link("SE_Item")}, 1) on Alias_Who.GetReference() (Alias_Who is alias 5 SE_Alias)",
            "Other: PlayIdle() on Alias_Who.GetReference() (Alias_Who is alias 5 SE_Alias)",
        }, s.Effects.Select(e => $"{e.Kind}: {e.Text()}"));
        Assert.All(s.Effects, e => Assert.Equal(EffectWhen.Always, e.When));
        Assert.Equal(1, s.OwnObjectiveCalls);
    }

    [Fact]
    public void Calls_in_an_if_an_else_and_after_an_early_return_are_only_if()
    {
        var m = new Made();
        m.Stage(10,
            Call("self", "Reset"),                    // always
            IfNot("::temp1", 3),                      // if
            Call("self", "Stop"),
            Go(2),
            Call("self", "Start"),                    // else
            Call("self", "CompleteQuest"),            // always
            IfNot("::temp1", 2),
            PIns.Return(PV.None),
            Call("self", "FailAllObjectives"));       // after a return that may be taken
        m.Stage(20, PIns.Return(PV.None), Call("self", "Stop"));   // never runs
        var r = m.Build();
        Assert.Equal(new[] { "Reset() Always", "Stop() OnlyIf", "Start() OnlyIf", "CompleteQuest() Always", "FailAllObjectives() OnlyIf" },
            r.Stages[0].Effects.Select(e => $"{e.Action} {e.When}"));
        Assert.Empty(r.Stages[1].Effects);
        Assert.Contains(StageEffects.Lines(r), l => l == "      Stop() on this quest [only if]");
    }

    [Fact]
    public void A_while_is_a_loop_and_any_other_jump_back_cant_be_told()
    {
        var m = new Made();
        m.Stage(10, IfNot("::temp1", 3), Call("self", "Stop"), Go(-2), Call("self", "Reset"));
        m.Stage(20, Call("self", "Stop"), new PIns(0x15, [PV.Id("::temp1"), PV.Int(-1)]), Call("self", "Reset"));
        m.Stage(30, Call("self", "Stop"), Go(500));
        var r = m.Build();
        Assert.Equal(new[] { EffectWhen.Loop, EffectWhen.Always }, r.Stages[0].Effects.Select(e => e.When));
        Assert.Equal(new[] { EffectWhen.CantTell, EffectWhen.Always }, r.Stages[1].Effects.Select(e => e.When));
        Assert.Equal(EffectWhen.CantTell, One(r, 30).When);
        Assert.Contains(StageEffects.Lines(r), l => l.EndsWith("[can't tell whether it always runs]"));
    }

    [Fact]
    public void A_function_of_the_quests_own_script_is_followed_one_level()
    {
        var m = new Made();
        var spot = m.Mod.Statics.AddNew("SE_Spot");
        m.Prop("Spot", "ObjectReference", spot).Prop("OwnSpot", "ObjectReference", spot, own: true);
        m.OwnFunctions.Add(new PFn("Tidy", Params: [("what", "ObjectReference")], Locals: Made.Locals, Code:
        [
            Call("what", "Disable"),
            Call("::OwnSpot_var", "Enable"),
            Call("self", "Deeper"),
        ]));
        m.OwnFunctions.Add(new PFn("Deeper", Code: [Call("self", "Stop")]));
        m.Stage(10, Cast("::temp0", "self"), Cast("kmyQuest", "::temp0"), IfNot("::temp1", 2), Call("kmyQuest", "Tidy", PV.Id("::Spot_var")));
        var r = m.Build();
        var s = Assert.Single(r.Stages);
        Assert.Equal(new[]
        {
            $"Disable() on {m.Link("SE_Spot")} (property Spot), in SE:QuestScript.Tidy",
            $"Enable() on {m.Link("SE_Spot")} (property OwnSpot), in SE:QuestScript.Tidy",
            "Deeper() on this quest, in SE:QuestScript.Tidy (a second function down, not followed)",
        }, s.Effects.Select(e => e.Text()));
        Assert.All(s.Effects, e => Assert.Equal(EffectWhen.OnlyIf, e.When));   // the call itself sits in an if
        Assert.Equal(["SE:QuestScript.Tidy"], s.Followed);
        Assert.Contains("      followed one level: SE:QuestScript.Tidy", StageEffects.Lines(r));
    }

    [Fact]
    public void A_property_the_script_inherits_is_named_and_a_call_on_it_has_its_type()
    {
        var m = new Made();
        var other = m.Mod.Quests.AddNew("SE_Other");
        m.Prop("OtherQuest", "Quest", other);   // filled on the fragment script, declared by its parent below
        m.Stage(10, Call("::OtherQuest_var", "Start"));
        m.Scripts["SE:QF_Quest"] = Pex.Read(PexBytes.Build([new PObj("SE:QF_Quest", "SE:Parent", States: [("", m.Fragments.ToArray())])]), "main");
        m.Scripts["SE:Parent"] = Pex.Read(PexBytes.Build([new PObj("SE:Parent", "Quest", Vars: m.Vars.ToArray(), Props: m.Props.ToArray())]), "parent");
        var e = One(m.Build(), 10);
        Assert.Equal((EffectKind.Quest, $"Start() on {m.Link("SE_Other")} (property OtherQuest)"), (e.Kind, e.Text()));
    }

    [Fact]
    public void Reads_are_left_out_in_any_case_and_a_record_is_looked_up_as_its_propertys_type()
    {
        var m = new Made();
        var place = m.Mod.Locations.AddNew("SE_Place");
        m.Prop("Place", "Location", place).Prop("Alias_Who", "ReferenceAlias", m.Quest, alias: 5);
        m.Stage(10,
            PIns.CallMethod("getref", "::Alias_Who_var", "::temp2"), PIns.CallStatic("game", "getplayer", "::temp4"),
            Call("self", "isrunning"), Call("::Place_var", "SetValue", PV.None, PV.Int(1)));
        var e = One(m.Build(), 10);
        Assert.Equal((EffectKind.ActorValue, $"SetValue(None, 1) on {m.Link("SE_Place")} (property Place)"), (e.Kind, e.Text()));
        Assert.Contains(typeof(ILocationGetter), m.Asked);
    }

    [Fact]
    public void Changing_a_local_array_is_no_effect_and_changing_the_scripts_own_is()
    {
        var m = new Made();
        m.Prop("Spots", "ObjectReference[]").Prop("Alias_Who", "ReferenceAlias", m.Quest, alias: 5);
        m.Stage(10,
            PIns.CallMethod("GetLinkedRefChain", "::Alias_Who_var", "spot"),
            new PIns(0x2E, [PV.Id("spot")]),              // array_clear on a local one
            new PIns(0x2E, [PV.Id("::Spots_var")]));
        Assert.StartsWith("changes the array on Spots", One(m.Build(), 10).Text());
    }

    [Fact]
    public void Every_change_to_what_the_script_keeps_is_listed_however_the_code_writes_it()
    {
        var m = new Made();
        m.Prop("Count", "Int").Prop("Seed", "Int").Prop("Data", "SE:QF_Quest#Row[]");
        m.Stage(10, new PIns(0x01, [PV.Id("::Count_var"), PV.Id("::Count_var"), PV.Int(1)]));   // iadd: Count += 1
        m.Stage(20, PIns.CallStatic("Utility", "RandomInt", "::Seed_var", PV.Int(0), PV.Int(9)));
        m.Stage(30, new PIns(0x20, [PV.Id("spot"), PV.Id("::Data_var"), PV.Int(0)]),             // spot = Data[0]
            new PIns(0x27, [PV.Id("spot"), PV.Id("Done"), PV.Bool(true)]));                      // spot.Done = True
        m.Stage(40, new PIns(0x25, [PV.Id("spot")]), new PIns(0x27, [PV.Id("spot"), PV.Id("Done"), PV.Bool(true)]));   // a new struct
        // the matching structs go into the second argument, so Data itself isn't changed
        m.Stage(50, new PIns(0x2F, [PV.Id("::Data_var"), PV.Id("spot"), PV.Str("Done"), PV.Bool(true), PV.Int(0), PV.Int(9)]));
        var r = m.Build();
        Assert.Equal("Count = (worked out while the game runs) (a variable of the quest's script)", One(r, 10).Text());
        Assert.Equal("Seed = Utility.RandomInt(0, 9) (a variable of the quest's script)", One(r, 20).Text());
        Assert.Equal("Done = True on Data[0]", One(r, 30).Text());
        Assert.Empty(r.Stages[3].Effects);
        Assert.Empty(r.Stages[4].Effects);
    }

    [Fact]
    public void A_long_call_inside_another_is_cut_and_the_help_says_so()
    {
        var m = new Made();
        m.Stage(10, PIns.CallStatic("Utility", "Make", "::temp2", PV.Str(new string('x', 400))), Call("self", "Use", PV.Id("::temp2")));
        var text = m.Build().Stages.Single().Effects[^1].Text();
        Assert.Contains("xxx...", text);
        Assert.InRange(text.Length, 303, 330);
        Assert.Contains("always cuts a call inside another call at 300 characters", ExeTests.RunSplit(["find", "--help"]).Item2);
        Assert.Contains("text of a dialogue line or message at 90", ExeTests.RunSplit(["find", "--help"]).Item2);
    }

    [Fact]
    public void A_function_runs_as_the_script_the_record_attaches()
    {
        var m = new Made();
        var spotA = m.Mod.Statics.AddNew("SE_SpotA");
        var spotB = m.Mod.Statics.AddNew("SE_SpotB");
        m.Quest.VirtualMachineAdapter!.Scripts.Clear();
        void Attach(string name, IMajorRecord spot)
        {
            m.Prop("Target", "ObjectReference", spot, own: true);   // names the record; the entry is made here
            var p = new ScriptObjectProperty { Name = "Target", Alias = -1 };
            p.Object.SetTo(spot.FormKey);
            m.Quest.VirtualMachineAdapter!.Scripts.Add(new ScriptEntry { Name = name, Properties = { p } });
        }
        Attach("SE:A", spotA);
        Attach("SE:QuestScript", spotB);
        PexFile Of(string name, string parent, PProp[] props, params PFn[] fns) => Pex.Read(PexBytes.Build([new PObj(name, parent,
            Vars: props.Select(p => (p.AutoVar!, p.Type, PV.None)).ToArray(), Props: props, States: [("", fns)])]), name);
        m.Scripts["SE:Base"] = Of("SE:Base", "Quest", [new PProp("Target", "ObjectReference", AutoVar: "::Target_var")],
            new PFn("Tidy", Locals: Made.Locals, Code: [Call("::Target_var", "Disable")]), new PFn("Finish", Code: [Call("self", "Stop")]));
        m.Scripts["SE:A"] = Of("SE:A", "SE:Base", [], new PFn("Finish", Code: [Call("self", "Reset")]));
        m.Scripts["SE:QuestScript"] = Of("SE:QuestScript", "SE:Base", []);
        m.Stage(10, Cast("kmyQuest", "self"), Call("kmyQuest", "Tidy"));
        m.Stage(20, Cast("::temp7", "self"), Call("::temp7", "Finish"));   // as SE:Base: the first script that extends it
        var r = m.Build();
        Assert.Equal($"Disable() on {m.Link("SE_SpotB")} (property Target), in SE:Base.Tidy", One(r, 10).Text());
        Assert.Equal("Reset() on this quest, in SE:A.Finish", One(r, 20).Text());
    }

    [Fact]
    public void Calls_that_look_harmless_but_arent_known_to_be_are_listed()
    {
        var m = new Made();
        m.OwnFunctions.Add(new PFn("Tidy", Locals: Made.Locals, Code: [PIns.CallParent("HasFinished", "::temp1"), PIns.CallParent("IsRunning", "::temp1")]));
        m.Stage(10, Cast("kmyQuest", "self"), Call("kmyQuest", "Tidy"),
            PIns.CallStatic("Debug", "Trace", "::NoneVar", PV.Str("made up"), PV.Int(0)),
            PIns.CallStatic("Debug", "SetGodMode", "::NoneVar", PV.Bool(true)));
        m.Scripts["SE:QuestScript"] = Pex.Read(PexBytes.Build([new PObj("SE:QuestScript", "SE:Base", States: [("", m.OwnFunctions.ToArray())])]), "own");
        m.Script("SE:Base", "Quest", new PFn("HasFinished", Code: [Call("self", "Stop")]));
        Assert.Equal(new[] { "Parent.HasFinished(), in SE:QuestScript.Tidy (the parent script's function, not followed)", "Debug.SetGodMode(True)" },
            Assert.Single(m.Build().Stages).Effects.Select(e => e.Text()));
    }

    [Fact]
    public void A_target_worked_out_in_the_code_is_shown_as_written_and_never_named()
    {
        var m = new Made();
        var spot = m.Mod.Statics.AddNew("SE_Spot");
        m.Prop("Spots", "ObjectReference[]").Prop("Spot", "ObjectReference", spot).Prop("Empty", "ObjectReference").Prop("Changed", "ObjectReference", spot);
        m.Stage(10, new PIns(0x20, [PV.Id("::temp2"), PV.Id("::Spots_var"), PV.Int(3)]), Call("::temp2", "Disable"));
        m.Stage(20, PIns.CallStatic("Game", "GetPlayer", "::temp4"), Call("::temp4", "AddItem", PV.None, PV.Int(1)));
        m.Stage(30, PIns.Assign("spot", PV.Id("::Spot_var")), IfNot("::temp1", 2), PIns.Assign("spot", PV.None), Call("spot", "Disable"));
        m.Stage(40, Call("::Empty_var", "Disable"));
        m.Stage(50, Call("::Changed_var", "Disable"));
        m.Stage(60, PIns.Assign("::Changed_var", PV.None));
        m.Stage(70, Call("::temp5", "Start"));
        m.Stage(80, Call("::temp6", "Start"));
        m.Script("SE:OtherScript", "Scene");
        var r = m.Build();
        Assert.Equal("Disable() on Spots[3]", One(r, 10).Text());
        Assert.Equal("AddItem(None, 1) on Game.GetPlayer()", One(r, 20).Text());
        Assert.Equal("Disable() on spot", One(r, 30).Text());   // one path leaves Spot in it, the other nothing
        Assert.Equal("Disable() on Empty (the record doesn't fill property Empty)", One(r, 40).Text());
        Assert.Equal($"Disable() on {m.Link("SE_Spot")} (property Changed) (the script changes property Changed)", One(r, 50).Text());
        Assert.Equal("Changed = None (a variable of the quest's script)", One(r, 60).Text());
        Assert.Equal(EffectKind.Scene, One(r, 70).Kind);   // SE:OtherScript extends Scene
        Assert.Equal((EffectKind.Other, "what a SE:GoneScript is can't be told: the script SE:GoneScript was not found"), (One(r, 80).Kind, One(r, 80).Note));
    }

    [Fact]
    public void A_range_gives_one_combined_list_and_names_what_it_couldnt_read()
    {
        var m = new Made();
        m.Stage(10, Call("self", "Stop"), Call("self", "SetStage", PV.Int(20)), Call("self", "SetStage", PV.Int(90)));
        m.Stage(20, IfNot("::temp1", 2), Call("self", "Stop"));
        m.Stage(30).Flags = QuestLogEntry.Flag.CompleteQuest;
        m.Stage(40, Call("self", "Reset"));
        m.Stage(90, Call("self", "FailAllObjectives"));
        m.Quest.VirtualMachineAdapter!.Fragments[2].FragmentName = "Fragment_Gone";
        var r = m.Build("10-40,55");
        Assert.Equal([10, 20, 30, 40], r.Stages.Select(s => s.Index));
        Assert.Equal(["55"], r.NoSuchStage);
        Assert.Equal(1, r.NotRead);
        Assert.Equal(new[] { "Stop() on this quest: 10 Always, 20 OnlyIf", "completes the quest, in log entry 0's CompleteQuest flag: 30 Always", "sets this quest's stage 90: 10 Always" },
            r.Combined.Select(c => $"{c.Text}: {string.Join(", ", c.Stages.Select(x => $"{x.Stage} {x.When}"))}"));
        var lines = StageEffects.Lines(r);
        Assert.Contains("      Stop() on this quest: stage 10, 20 [only if]", lines);
        Assert.Contains("  a run that skips these stages misses 3 effect(s), and what 1 fragment(s) that couldn't be read do", lines);
        Assert.Contains("    the quest has no stage 55", lines);
        Assert.Contains("      NOT READ: SE:QF_Quest.Fragment_Gone: the script SE:QF_Quest has no function Fragment_Gone", lines);
    }

    [Fact]
    public void A_log_entrys_conditions_make_its_effects_only_if_and_an_unclaimed_fragment_cant_be_told()
    {
        var m = new Made();
        var d = new GetStageDoneConditionData { SecondParameter = 10 };
        d.FirstParameter.Link.SetTo(m.Quest.FormKey);
        m.Stage(10, Call("self", "Stop")).Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = d });
        m.Stage(20, Call("self", "Stop"));
        m.Quest.VirtualMachineAdapter!.Fragments[1].StageIndex = 4;
        var r = m.Build();
        Assert.Equal(EffectWhen.OnlyIf, One(r, 10).When);
        Assert.Equal([0], r.Stages[0].ConditionedEntries);
        Assert.Equal(EffectWhen.CantTell, One(r, 20).When);
    }

    /// <summary>The whole text report, as the README's example shows it.</summary>
    [Fact]
    public void The_text_report_reads_as_the_README_shows_it()
    {
        var m = new Made();
        var next = m.Mod.Quests.AddNew("SE_NextQuest");
        var scene = m.Mod.MiscItems.AddNew("SE_FarewellScene");
        m.Prop("NextQuest", "Quest", next).Prop("FarewellScene", "Scene", scene).Prop("Alias_Guard", "ReferenceAlias", m.Quest, alias: 5);
        m.Stage(10, Call("::FarewellScene_var", "Start"));
        m.Stage(20, IfNot("::temp1", 2), Call("::FarewellScene_var", "Start"),
            PIns.CallMethod("GetReference", "::Alias_Guard_var", "::temp2"), Call("::temp2", "Disable", PV.Bool(false)));
        m.Stage(100, Call("::NextQuest_var", "SetStage", PV.Int(10)), Call("self", "Stop"));
        Assert.Equal($"""
              stage effects: 3 of 3 stage(s) read (stages 10-100), stages from SeMod.esm, fragments from SeMod.esm
                stage 10
                  Start() on {m.Link("SE_FarewellScene")} (property FarewellScene)
                stage 20
                  Start() on {m.Link("SE_FarewellScene")} (property FarewellScene) [only if]
                  Disable(False) on Alias_Guard.GetReference() (Alias_Guard is alias 5 SE_Alias)
                stage 100
                  Stop() on this quest
                  SetStage(10) on {m.Link("SE_NextQuest")} (property NextQuest)
              a run that skips these stages misses 4 effect(s)
                quests started, stopped or completed:
                  Stop() on this quest: stage 100
                scenes started or stopped:
                  Start() on {m.Link("SE_FarewellScene")} (property FarewellScene): stage 10, 20 [only if]
                other quests' stages:
                  SetStage(10) on {m.Link("SE_NextQuest")} (property NextQuest): stage 100
                things enabled or disabled:
                  Disable(False) on Alias_Guard.GetReference() (Alias_Guard is alias 5 SE_Alias): stage 20
              not covered: what the quest's other scripts do when a stage is set (OnStageSet), and scenes, dialogue and packages that set or test a stage
            """.Replace("\r", ""), string.Join("\n", StageEffects.Lines(m.Build("10-100"))));
    }

    [Theory]
    [InlineData("10", "10-10")]
    [InlineData("10-200, 300", "10-200 300-300")]
    [InlineData("200-10", "the range 200-10 runs backwards; write 10-200")]
    [InlineData("ten", "\"ten\" isn't a stage number or a range; write stages as 10, 10-200 or 10-200,300")]
    [InlineData("10,", "\"\" isn't a stage number or a range; write stages as 10, 10-200 or 10-200,300")]
    public void Stages_parse(string text, string want)
    {
        var got = StageEffects.ParseStages(text, out var error);
        Assert.Equal(want, error ?? string.Join(" ", got!.Select(r => $"{r.From}-{r.To}")));
    }

    [Fact]
    public void Json_holds_the_same_effects_as_the_text()
    {
        var m = new Made();
        m.Stage(10, Call("self", "Stop"), Call("self", "SetStage", PV.Int(90)));
        using var doc = JsonDocument.Parse(StageEffects.Json(m.Build("10")).ToJsonString());
        var o = JsonShape.Exactly(doc.RootElement, "stageEffects", "stagesFrom:string", "scriptsFrom:string?", "stagesInQuest:number", "ranges:array?",
            "noSuchStage:array", "notRead:number", "stages:array", "combined:array");
        var s = JsonShape.Exactly(o.GetProperty("stages")[0], "stage", "index:number", "fragments:number", "entriesWithConditions:array", "effects:array",
            "followed:array", "ownObjectiveCalls:number", "problems:array");
        Assert.Equal(JsonValueKind.Null, s.GetProperty("effects")[0].GetProperty("ownStage").ValueKind);
        var e = JsonShape.Exactly(s.GetProperty("effects")[1], "effect", "kind:string", "action:string", "target:string?", "record:string?", "property:string?",
            "direct:bool", "when:string", "via:string?", "note:string?", "ownStage:number");
        Assert.Equal(("ownStage", "sets this quest's stage 90", "always"), (e.GetProperty("kind").GetString(), e.GetProperty("action").GetString(), e.GetProperty("when").GetString()));
        var c = JsonShape.Exactly(o.GetProperty("combined")[0], "combined", "kind:string", "text:string", "stages:array");
        Assert.Equal("Stop() on this quest", c.GetProperty("text").GetString());
    }
}
