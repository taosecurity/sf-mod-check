// The quest-fragment-cast rule (0.36.0): a stage fragment that casts the quest to a script the quest doesn't carry, or
// a parent of one. Made-up quests and made-up scripts built byte by byte (PexBytes), in the shape the compiler writes
// for "Quest __temp = self as Quest" and "MyScript kmyQuest = __temp as MyScript". No game data.
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class QuestFragmentCastTests
{
    const string Rule = "quest-fragment-cast";
    const string Fragments = "SFM:QF_Cast", Stage10 = "Fragment_Stage_0010_Item_00", Stage20 = "Fragment_Stage_0020_Item_00";

    static void Write(World w, string name, string parent, params PFn[] fns)
    {
        var path = Path.Combine([w.Dir, "Scripts", .. name.Split(':')]) + ".pex";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, PexBytes.Build([new PObj(name, parent, States: [("", fns)])]));
    }

    static PIns Cast(string to, string from) => new(0x0E, [PV.Id(to), PV.Id(from)]);
    static readonly PIns Call = PIns.CallMethod("GiveReward", "kmyQuest", "::NoneVar");

    /// <summary>A fragment that casts the quest to the script named, then runs the code given.</summary>
    static PFn Fragment(string function, string script, params PIns[] then) =>
        new(function, Locals: [("::NoneVar", "None"), ("::temp1", "String"), ("::temp2", "Bool"), ("__temp", "Quest"), ("kmyQuest", script)],
            Code: [Cast("::temp1", "self"), Cast("__temp", "self"), Cast("kmyQuest", "__temp"), .. then]);

    /// <summary>A quest with stages 10 (a start stage) and 20, the stage fragments given and the quest scripts given.</summary>
    static Quest AddQuest(StarfieldMod m, string editorId, string[] carries, params (int Stage, string Function)[] fragments)
    {
        var q = m.Quests.AddNew(editorId);
        foreach (var s in new[] { 10, 20 }) q.Stages.Add(new QuestStage { Index = (ushort)s, Flags = QuestStage.Flag.RunOnStart });
        q.VirtualMachineAdapter = new QuestAdapter { Script = new ScriptEntry { Name = Fragments } };
        foreach (var c in carries) q.VirtualMachineAdapter.Scripts.Add(new ScriptEntry { Name = c });
        foreach (var (stage, fn) in fragments)
            q.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = (ushort)stage, ScriptName = Fragments, FragmentName = fn });
        return q;
    }

    [Fact]
    public void A_cast_to_a_script_the_quest_does_not_carry_is_an_error()
    {
        using var w = new World();
        Write(w, "SFM:Carried", "Quest");
        Write(w, "SFM:Other", "Quest");
        Write(w, Fragments, "Quest", Fragment(Stage10, "SFM:Other", Call), Fragment(Stage20, "sfm:other", Call));
        var r = w.Check(w.Build("cast", m => AddQuest(m, "SFM_CastQuest", ["SFM:Carried"], (10, Stage10), (20, Stage20))));
        var f = Assert.Single(r.Findings, f => f.Check == Rule);
        Assert.Equal("ERROR", f.Severity);
        Assert.Contains("SFM_CastQuest", f.Text);
        Assert.Contains("fragment script SFM:QF_Cast casts the quest to SFM:Other (stage 10, 20)", f.Text);
        Assert.Contains("the quest carries SFM:Carried", f.Text);
    }

    [Fact]
    public void A_cast_to_a_carried_script_or_a_parent_of_it_is_fine()
    {
        using var w = new World();
        Write(w, "SFM:Grandparent", "Quest");
        Write(w, "SFM:Parent", "SFM:Grandparent");
        Write(w, "SFM:Carried", "SFM:Parent");
        Write(w, Fragments, "Quest", Fragment(Stage10, "sfm:carried", Call), Fragment(Stage20, "SFM:Grandparent", Call));
        var r = w.Check(w.Build("parent", m => AddQuest(m, "SFM_ParentQuest", ["SFM:Carried"], (10, Stage10), (20, Stage20))));
        Expect.No(r, Rule);
    }

    [Fact]
    public void A_child_of_the_carried_script_is_not_carried()
    {
        using var w = new World();
        Write(w, "SFM:Carried", "Quest");
        Write(w, "SFM:Child", "SFM:Carried");
        Write(w, Fragments, "Quest", Fragment(Stage10, "SFM:Child", Call));
        var r = w.Check(w.Build("child", m => AddQuest(m, "SFM_ChildQuest", ["SFM:Carried"], (10, Stage10))));
        Expect.Finding(r, "ERROR", Rule, "casts the quest to SFM:Child");
    }

    [Fact]
    public void A_quest_with_no_script_at_all_is_reported()
    {
        using var w = new World();
        Write(w, Fragments, "Quest", Fragment(Stage10, "SFM:Other", Call));
        var r = w.Check(w.Build("none", m => AddQuest(m, "SFM_NoScriptQuest", [], (10, Stage10))));
        Expect.Finding(r, "ERROR", Rule, "the quest carries no script");
    }

    [Fact]
    public void A_cast_that_is_tested_or_never_used_is_a_warning()
    {
        using var w = new World();
        // stage 10: if kmyQuest ... endif; stage 20: the Creation Kit's own cast line with nothing after it
        Write(w, Fragments, "Quest",
            Fragment(Stage10, "SFM:Tested", Cast("::temp2", "kmyQuest"), new PIns(0x16, [PV.Id("::temp2"), PV.Int(2)]), Call),
            Fragment(Stage20, "SFM:Unused"));
        var r = w.Check(w.Build("tested", m => AddQuest(m, "SFM_TestedQuest", [], (10, Stage10), (20, Stage20))));
        Expect.Finding(r, "WARNING", Rule, "casts the quest to SFM:Tested (stage 10), SFM:Unused (stage 20)");
        Assert.DoesNotContain(r.Findings, f => f.Check == Rule && f.Severity == "ERROR");
    }

    [Fact]
    public void A_cast_of_something_else_and_a_fragment_no_stage_runs_are_left_out()
    {
        using var w = new World();
        // stage 10 casts another quest, held in a variable that held this quest before; stage 99 is gone from the quest
        Write(w, Fragments, "Quest",
            new PFn(Stage10, Locals: [("::NoneVar", "None"), ("__temp", "Quest"), ("kmyQuest", "SFM:Other")],
                Code: [Cast("__temp", "self"), PIns.CallStatic("SFM:Lib", "GetOtherQuest", "__temp"), Cast("kmyQuest", "__temp"), Call]),
            Fragment("Fragment_Stage_0099_Item_00", "SFM:Other", Call));
        var r = w.Check(w.Build("else", m => AddQuest(m, "SFM_ElseQuest", [], (10, Stage10), (99, "Fragment_Stage_0099_Item_00"))));
        Expect.No(r, Rule);
    }

    [Fact]
    public void A_fragment_script_that_is_not_found_is_reported_as_not_checked()
    {
        using var w = new World();
        var r = w.Check(w.Build("nofrag", m => AddQuest(m, "SFM_NoFragQuest", [], (10, Stage10))));
        var f = Assert.Single(r.Findings, f => f.Check == Rule);
        Assert.Equal("NOTE", f.Severity);
        Assert.Contains("1 quest(s)", f.Text);
        Assert.Contains("SFM_NoFragQuest", f.Text);
        Assert.Contains("SFM:QF_Cast: not found", f.Text);
        Assert.Contains("not checked", f.Text);
    }

    [Fact]
    public void A_carried_script_that_is_not_found_leaves_only_the_unmatched_cast_not_checked()
    {
        using var w = new World();
        // SFM:Gone's own name is known, its parents are not
        Write(w, Fragments, "Quest", Fragment(Stage10, "SFM:Gone", Call), Fragment(Stage20, "SFM:MaybeParent", Call));
        var ok = w.Check(w.Build("gone1", m => AddQuest(m, "SFM_GoneOkQuest", ["SFM:Gone"], (10, Stage10))));
        Expect.No(ok, Rule);
        var r = w.Check(w.Build("gone2", m => AddQuest(m, "SFM_GoneQuest", ["SFM:Gone"], (10, Stage10), (20, Stage20))));
        var f = Assert.Single(r.Findings, f => f.Check == Rule);
        Assert.Equal("NOTE", f.Severity);
        Assert.Contains("SFM:Gone: not found", f.Text);
    }

    // A partial form (flag 0x4000) can hold only the EditorID and script data, as ShatteredSpace.esm's copies of vanilla
    // quests do: the stages and the scripts it leaves out are the full copy's.
    [Fact]
    public void A_partial_form_keeps_the_full_copys_stages_and_scripts()
    {
        using var w = new World();
        Write(w, "SFM:Carried", "Quest");
        Write(w, Fragments, "Quest", Fragment(Stage10, "SFM:Carried", Call), Fragment(Stage20, "SFM:Other", Call));
        (PexFile?, string?) Scripts(string s)
        {
            var path = Path.Combine([w.Dir, "Scripts", .. s.Split(':')]) + ".pex";
            return File.Exists(path) ? (Pex.ReadFile(path), null) : (null, "not found");
        }
        var baseMod = new StarfieldMod(ModKey.FromFileName("SFMBase.esm"), StarfieldRelease.Starfield);
        var full = AddQuest(baseMod, "SFM_PartialQuest", ["SFM:Carried"], (10, Stage10));
        var mod = new StarfieldMod(ModKey.FromFileName("SFMOver.esm"), StarfieldRelease.Starfield);
        var part = new Quest(full.FormKey, StarfieldRelease.Starfield) { EditorID = "SFM_PartialQuest", VirtualMachineAdapter = new QuestAdapter { Script = new ScriptEntry { Name = Fragments } } };
        part.MajorRecordFlagsRaw |= 0x4000;
        part.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = 10, ScriptName = Fragments, FragmentName = Stage10 });
        mod.Quests.Add(part);
        List<string> Run()
        {
            var found = new List<string>();
            QuestFragmentCasts.Check(mod, fk => fk == full.FormKey ? full : null, Scripts, r => r.EditorID ?? "", (sev, check, text) => found.Add($"{sev} {check} {text}"));
            return found;
        }
        Assert.Empty(Run());
        part.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = 20, ScriptName = Fragments, FragmentName = Stage20 });
        Assert.Contains("casts the quest to SFM:Other (stage 20), but the quest carries SFM:Carried", Assert.Single(Run()));
    }

    [Fact]
    public void Skipped_with_no_assets()
    {
        using var w = new World();
        Write(w, Fragments, "Quest", Fragment(Stage10, "SFM:Other", Call));
        var p = w.Build("noassets", m => AddQuest(m, "SFM_NoAssetsQuest", [], (10, Stage10)));
        Expect.Finding(w.Check(p), "ERROR", Rule, "SFM_NoAssetsQuest");
        Expect.No(w.Check(p, o => o.NoAssets = true), Rule);
    }
}
