// The two small rules of 0.43.0: scene-no-ending and console-log-text. Each is for a fault found by reading a mod, and
// the made-up plugins have its shape.
using System.IO.Compression;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.AuditRulesTests;

namespace SfModCheck.Tests;

public class SmallRulesTests
{
    static ConditionFloat When(ConditionData data, CompareOperator op = CompareOperator.EqualTo, float value = 1, bool or = false) =>
        new() { CompareOperator = op, ComparisonValue = value, Data = data, Flags = or ? Condition.Flag.OR : 0 };

    // ---- scene-no-ending ----

    static ConditionFloat Is(FormKey global, float value, CompareOperator op = CompareOperator.EqualTo, bool or = false)
    {
        var d = new GetGlobalValueConditionData();
        d.FirstParameter.Link.SetTo(global);
        return When(d, op, value, or);
    }

    /// <summary>What a scene with the phases given says when a mod's script gives the global 1, 2 and 3 through a variable. A phase is its conditions, and the last
    /// two end the scene with a fragment.</summary>
    static List<string> Scene(Func<FormKey, Condition[]> nextToLast, Func<FormKey, Condition[]> last, Action<Scene, FormKey>? also = null, PIns[]? code = null, float start = 0, bool fragments = true, bool partial = false)
    {
        using var w = new World();
        // both endings tell the quest's script that the scene is over
        Write(w, "SF_AM", "Scene", [.. new[] { 1, 2 }.Select(i => new PFn($"Fragment_{i}", Locals: [("::temp1", "Quest")],
            Code: [CallOn("self", "GetOwningQuest", "::temp1"), CallOn("::temp1", "SceneEnded", "::NoneVar")]))]);
        Write(w, "Quest", "", []);
        Write(w, "GlobalVariable", "", []);
        FormKey quest = default, scene = default;
        var global = Master(w, "ArMaster.esm", m =>
        {
            var g = new Global(m) { EditorID = "AM_Result", Data = start };
            m.Globals.Add(g);
            var s = new Scene(m) { EditorID = "AM_Scene", Phases = [new ScenePhase { Name = "start" }, new ScenePhase { Name = "a" }, new ScenePhase { Name = "b" }] };
            s.Phases[1].StartConditions.AddRange(nextToLast(g.FormKey));
            s.Phases[2].StartConditions.AddRange(last(g.FormKey));
            if (fragments)
                s.VirtualMachineAdapter = new() { ScriptFragments = new() { Script = new() { Name = "SF_AM" }, PhaseFragments = [.. new byte[] { 1, 2 }.Select(i => new ScenePhaseFragment { Index = i, ScriptName = "SF_AM", FragmentName = $"Fragment_{i}" })] } };
            also?.Invoke(s, g.FormKey);
            var q = m.Quests.AddNew("AM_Quest");
            q.Scenes.Add(s);
            (quest, scene) = (q.FormKey, s.FormKey);
            return g.FormKey;
        });
        // Int ending = 1; If ...; ending = 2; ...; ending = 3; EndIf; Result.SetValue(ending as Float)
        Write(w, "SFM:Skips", "Quest", [new PFn("DoIt", Locals: [("ending", "Int"), ("::temp1", "Float")], Code: code ??
            [PIns.Assign("ending", PV.Int(1)), PIns.Assign("ending", PV.Int(2)), PIns.Assign("ending", PV.Int(3)), Op("cast", PV.Id("::temp1"), PV.Id("ending")), CallOn("::Result_var", "SetValue", "::NoneVar", PV.Id("::temp1"))])],
            [("::Result_var", "GlobalVariable", PV.None)], [new PProp("Result", "GlobalVariable", AutoVar: "::Result_var")]);
        return Texts(w.Check(w.Build("skips", m =>
        {
            m.Quests.AddNew("AR_Skips").VirtualMachineAdapter = new QuestAdapter { Scripts = [Script("SFM:Skips", ("Result", global))] };
            if (partial) m.Quests.Add(new Quest(quest, StarfieldRelease.Starfield) { EditorID = "AM_Quest", MajorRecordFlagsRaw = 0x4000,
                Scenes = [new Scene(scene, StarfieldRelease.Starfield) { EditorID = "AM_Scene", MajorRecordFlagsRaw = 0x4000 }] });
        })), "scene-no-ending");
    }

    static Condition[] None(FormKey _) => [];

    [Fact]
    public void A_script_that_the_games_own_copy_of_the_record_has_is_left_out()
    {
        using var w = new World();
        Write(w, "Quest", "", []);
        Write(w, "GlobalVariable", "", []);
        Write(w, "AM_Fragments", "Quest", [new PFn("DoIt", Code: [CallOn("::Result_var", "SetValueInt", "::NoneVar", PV.Int(7))])],
            [("::Result_var", "GlobalVariable", PV.None)], [new PProp("Result", "GlobalVariable", AutoVar: "::Result_var")]);
        var (quest, global) = Master(w, "ArMaster.esm", m =>
        {
            var g = new Global(m) { EditorID = "AM_Result", Data = 0f };
            m.Globals.Add(g);
            var s = new Scene(m) { EditorID = "AM_Scene", Phases = [new ScenePhase { Name = "a", PhaseSetParentQuestStage = new SceneSetParentQuestStage { OnBegin = -1, OnEnd = 10 } }] };
            s.Phases[0].StartConditions.Add(Is(g.FormKey, 1));
            var q = m.Quests.AddNew("AM_Quest");
            q.Scenes.Add(s);
            q.VirtualMachineAdapter = new QuestAdapter { Scripts = [Script("AM_Fragments", ("Result", g.FormKey))] };
            return (q.FormKey, g.FormKey);
        });
        List<string> Over(string file, FormKey on) => Texts(w.Check(w.Build(file, m => m.Quests.Add(new Quest(on, StarfieldRelease.Starfield)
            { EditorID = "AR_Quest", VirtualMachineAdapter = new QuestAdapter { Scripts = [Script("am_fragments", ("Result", global))] } }))), "scene-no-ending");
        Assert.Empty(Over("over", quest));
        Assert.Single(Over("own", new FormKey(World.PluginName, 0x900)));   // the same script on a quest of the plugin's own
    }

    [Fact]
    public void A_scene_without_an_ending_for_a_value_that_a_script_sets_is_warned()
    {
        var text = Assert.Single(Scene(g => [Is(g, 2)], g => [Is(g, 1)]));
        Assert.StartsWith("script SFM:Skips (DoIt) sets AM_Result ", text);
        Assert.Contains(" to 3, and scene AM_Scene ", text);
        Assert.DoesNotContain(" to 2", text);
    }

    [Fact]
    public void A_partial_copy_of_the_scene_does_not_hide_it() => Assert.Single(Scene(g => [Is(g, 2)], g => [Is(g, 1)], partial: true));

    [Fact]
    public void A_phase_that_sets_a_quest_stage_ends_the_scene_like_a_fragment() =>
        Assert.Contains(" to 3, and scene AM_Scene ", Assert.Single(Scene(g => [Is(g, 2)], g => [Is(g, 1)], fragments: false, also: (s, _) =>
        {
            s.Phases[1].PhaseSetParentQuestStage = new SceneSetParentQuestStage { OnBegin = 10, OnEnd = -1 };
            s.Phases[2].PhaseSetParentQuestStage = new SceneSetParentQuestStage { OnBegin = -1, OnEnd = 20 };
        })));

    [Fact]
    public void A_number_in_the_call_counts()
    {
        Assert.Contains(" to 7, and", Assert.Single(Scene(g => [Is(g, 2)], g => [Is(g, 1)], code: [CallOn("::Result_var", "SetValueInt", "::NoneVar", PV.Int(7))])));
        Assert.Contains(" to 7.5, and", Assert.Single(Scene(g => [Is(g, 2)], g => [Is(g, 1)], code: [CallOn("::Result_var", "SetValue", "::NoneVar", PV.Flt(7.5f))])));
    }

    [Fact]
    public void A_script_that_does_what_the_endings_do_is_fine()
    {
        PIns set = CallOn("::Result_var", "SetValueInt", "::NoneVar", PV.Int(7));
        Assert.Empty(Scene(g => [Is(g, 2)], g => [Is(g, 1)], code: [set, CallOn("Sarah", "SceneEnded", "::NoneVar")]));
        // GetOwningQuest, which a fragment calls on itself, is not that
        Assert.Single(Scene(g => [Is(g, 2)], g => [Is(g, 1)], code: [set, CallOn("Sarah", "GetOwningQuest", "::NoneVar")]));
    }

    [Fact]
    public void A_scene_that_ends_for_every_value_is_fine()
    {
        Assert.Empty(Scene(g => [Is(g, 2)], None));   // a last phase for all
        Assert.Empty(Scene(None, g => [Is(g, 1)]));
        Assert.Empty(Scene(g => [Is(g, 2)], g => [Is(g, 1, or: true), Is(g, 3)]));
        Assert.Empty(Scene(g => [Is(g, 2, CompareOperator.GreaterThanOrEqualTo)], g => [Is(g, 1)]));
        Assert.Empty(Scene(g => [Is(g, 1, CompareOperator.GreaterThan)], g => [Is(g, 2, CompareOperator.LessThan)]));
        Assert.Empty(Scene(g => [Is(g, 1, CompareOperator.NotEqualTo)], g => [Is(g, 1, CompareOperator.LessThanOrEqualTo)]));
    }

    [Fact]
    public void A_scene_that_cannot_be_judged_is_left_out()
    {
        Assert.Empty(Scene(g => [Is(g, 2)], g => [Is(g, 1)], also: (s, g) => s.Conditions.Add(Is(g, 3, CompareOperator.LessThan))));   // it doesn't play with 3
        Assert.Empty(Scene(g => [Is(g, 2)], g => [Is(g, 1)], also: (s, _) => s.VirtualMachineAdapter!.ScriptFragments!.OnEnd = new ScriptFragment { ScriptName = "SF_AM", FragmentName = "Fragment_End" }));
        Assert.Empty(Scene(g => [Is(g, 2)], g => [Is(g, 1)], also: (s, _) => s.SetParentQuestStage = new SceneSetParentQuestStage { OnBegin = -1, OnEnd = 50 }));
        Assert.Empty(Scene(g => [Is(g, 2)], g => [Is(g, 1)], also: (s, _) => s.Phases.Add(new ScenePhase { Name = "more" })));   // it goes on after them
        Assert.Empty(Scene(g => [Is(g, 2)], g => [Is(g, 1)], also: (s, g) => s.Phases.Add(new ScenePhase { Name = "more", StartConditions = [Is(g, 1)] })));
        Assert.Empty(Scene(g => [Is(g, 2)], g => [Is(g, 1)], start: 3));   // the value the game itself starts with
    }

    [Fact]
    public void A_scene_of_a_master_that_cannot_be_read_does_not_hide_the_others()
    {
        using var w = new World();
        Write(w, "Quest", "", []);
        Write(w, "GlobalVariable", "", []);
        Write(w, "SFM:Sets", "Quest", [new PFn("DoIt", Code: [CallOn("::Result_var", "SetValueInt", "::NoneVar", PV.Int(7))])],
            [("::Result_var", "GlobalVariable", PV.None)], [new PProp("Result", "GlobalVariable", AutoVar: "::Result_var")]);
        var m = Plugin.New("ArMaster.esm", PluginStyle.Full, "test", "made-up master");
        var g = new Global(m) { EditorID = "AM_Result", Data = 0f };
        m.Globals.Add(g);
        var q = m.Quests.AddNew("AM_Quest");
        q.Scenes.Add(new Scene(m) { EditorID = "AM_Broken", Actions = [new TimerSceneAction { Index = 1 }] });
        var s = new Scene(m) { EditorID = "AM_Scene", Phases = [new ScenePhase { Name = "a", PhaseSetParentQuestStage = new SceneSetParentQuestStage { OnBegin = -1, OnEnd = 10 } }] };
        s.Phases[0].StartConditions.Add(Is(g.FormKey, 1));
        q.Scenes.Add(s);
        PluginWriter.Write(m, w.Dir, w.Game, new WriteOptions { GapCheck = false, FixEffects = false });
        // a field that Mutagen doesn't expect in an action, as a real mod's scene has (PAQO)
        var path = Path.Combine(w.Dir, "ArMaster.esm");
        var bytes = File.ReadAllBytes(path);
        int scene = bytes.AsSpan().IndexOf("AM_Broken"u8), action = scene + bytes.AsSpan(scene).IndexOf("ANAM"u8);
        "PAQO"u8.CopyTo(bytes.AsSpan(action + 6 + BitConverter.ToUInt16(bytes, action + 4)));
        File.WriteAllBytes(path, bytes);
        Assert.ThrowsAny<Exception>(() => w.Game.Open("ArMaster.esm").Quests.First().Scenes.ToList());
        var text = Assert.Single(Texts(w.Check(w.Build("sets", x => x.Quests.AddNew("AR_Sets").VirtualMachineAdapter = new QuestAdapter { Scripts = [Script("SFM:Sets", ("Result", g.FormKey))] })), "scene-no-ending"));
        Assert.Contains(" to 7, and scene AM_Scene ", text);
    }

    // ---- console-log-text ----

    static List<ReleaseFinding> Boxes(string profile, params (string Id, string Text, string? Button)[] boxes)
    {
        using var s = new Sandbox();
        var m = Plugin.New("MyBoxes.esm", PluginStyle.Light, "test", "made-up mod");
        foreach (var (id, text, button) in boxes)
        {
            var box = m.Messages.AddNew(id);
            box.Description = text;
            if (button != null) box.MenuButtons.Add(new MessageButton { Text = button });
        }
        using (var g = new GameData(s.Sub("plugin"))) PluginWriter.Write(m, s.Sub("plugin"), g, new WriteOptions { GapCheck = false, FixEffects = false });
        var zip = Path.Combine(s.Sub("zips"), "MyBoxes-1.0.0.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) z.CreateEntryFromFile(Path.Combine(s.Sub("plugin"), "MyBoxes.esm"), "MyBoxes.esm");
        var p = ReleaseCommand.Unpack(zip, Path.Combine(s.Dir, "out"));
        return ReleaseCreations.Run(new ReleaseContext { Options = new ReleaseOptions { Profile = profile, DataDir = s.Sub("Data") }, Packages = [p], Work = s.Sub("work") })
            .Where(f => f.Rule == "console-log-text").ToList();
    }

    [Fact]
    public void A_box_that_sends_a_console_player_to_the_log_or_the_console_is_warned()
    {
        var found = Boxes("creations",
            ("MB_Log", "It failed. Please report it with the lines from the Papyrus log.", null),
            ("MB_Key", "If the menu isn't on screen, open and close the console (~).", null),
            ("MB_Button", "What now?", "Copy the console command"),
            ("MB_Pc", "It failed. On PC, the Papyrus log says why.", null),
            ("MB_PcOnly", "Writes lines to the Papyrus log (PC only).", null),
            ("MB_Story", "The routing consoles go quiet, and the captain's log ends here.", null));
        Assert.All(found, f => Assert.Equal(Level.Warning, f.Level));
        Assert.Equal(3, found.Count);
        Assert.Contains("MyBoxes.esm: message MB_Log ", found[0].Text);
        Assert.Contains("names the Papyrus log, which Xbox and PlayStation don't have", found[0].Text);
        Assert.Contains("message MB_Key ", found[1].Text);
        Assert.Contains("names the console, which", found[1].Text);
        Assert.Contains("message MB_Button ", found[2].Text);
    }

    [Fact]
    public void The_other_profiles_say_nothing_of_it() => Assert.Empty(Boxes("house", ("MB_Log", "See the Papyrus log.", null)));
}
