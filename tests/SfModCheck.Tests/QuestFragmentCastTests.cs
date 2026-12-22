// The quest-fragment-cast rule (0.36.0): a stage fragment that casts the quest to a script the quest doesn't carry, or
// a parent of one. Made-up quests and made-up scripts built byte by byte (PexBytes), in the shape the compiler writes
// for "Quest __temp = self as Quest" and "MyScript kmyQuest = __temp as MyScript". No game data.
using BuildKit;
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

    // code review round 2: a cast that is only handed to another function is used, so the WARNING mustn't say it isn't
    [Fact]
    public void A_cast_only_passed_to_a_function_is_a_warning_that_does_not_call_it_unused()
    {
        using var w = new World();
        Write(w, Fragments, "Quest", Fragment(Stage10, "SFM:Other", PIns.CallStatic("SFM:Lib", "Reward", "::NoneVar", PV.Id("kmyQuest"))));
        var r = w.Check(w.Build("passed", m => AddQuest(m, "SFM_PassedQuest", [], (10, Stage10))));
        var f = Assert.Single(r.Findings, f => f.Check == Rule);
        Assert.Equal("WARNING", f.Severity);
        Assert.EndsWith("so the cast gives None (the fragment tests it first or never calls through it)", f.Text);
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
            QuestFragmentCasts.Check(mod, fk => fk == full.FormKey ? [full] : [], Scripts, r => r.EditorID ?? "", (sev, check, text) => found.Add($"{sev} {check} {text}"));
            return found;
        }
        Assert.Empty(Run());
        part.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = 20, ScriptName = Fragments, FragmentName = Stage20 });
        Assert.Contains("casts the quest to SFM:Other (stage 20), but the quest carries SFM:Carried", Assert.Single(Run()));
    }

    // Papyrus's own type test, "If __temp is SFM:Guarded", guards the cast as "If kmyQuest" does
    [Fact]
    public void A_cast_guarded_by_the_is_operator_is_a_warning()
    {
        using var w = new World();
        static PIns Is(string obj, string type) => new(OpCode("is"), [PV.Id("::temp2"), PV.Id(obj), PV.Id(type)]);
        static PIns SkipUnless() => new(OpCode("jmpf"), [PV.Id("::temp2"), PV.Int(3)]);
        PFn Guarded(string function, PIns test) => new(function,
            Locals: [("::NoneVar", "None"), ("::temp2", "Bool"), ("__temp", "Quest"), ("kmyQuest", "SFM:Guarded")],
            Code: [Cast("__temp", "self"), test, SkipUnless(), Cast("kmyQuest", "__temp"), Call]);
        Write(w, Fragments, "Quest", Guarded(Stage10, Is("__temp", "sfm:guarded")));
        var r = w.Check(w.Build("isok", m => AddQuest(m, "SFM_IsQuest", [], (10, Stage10))));
        Expect.Finding(r, "WARNING", Rule, "casts the quest to SFM:Guarded (stage 10)");
        Assert.DoesNotContain(r.Findings, f => f.Check == Rule && f.Severity == "ERROR");
        // a test for another script, or of another object, guards nothing
        foreach (var (file, test) in new[] { ("isother", Is("__temp", "SFM:Else")), ("isobj", Is("akOther", "SFM:Guarded")) })
        {
            Write(w, Fragments, "Quest", Guarded(Stage10, test));
            r = w.Check(w.Build(file, m => AddQuest(m, "SFM_IsQuest", [], (10, Stage10))));
            Expect.Finding(r, "ERROR", Rule, "casts the quest to SFM:Guarded (stage 10)");
        }
    }

    // code review round 8: the compiler writes "If !kmyQuest", "Return" as "not" on the quest's own variable, with no
    // cast to Bool first, and that guards the calls after it as "If kmyQuest" does
    [Fact]
    public void A_cast_guarded_by_not_and_return_is_a_warning()
    {
        using var w = new World();
        Write(w, Fragments, "Quest", Fragment(Stage10, "SFM:Guarded",
            new PIns(OpCode("not"), [PV.Id("::temp2"), PV.Id("kmyQuest")]),
            new PIns(OpCode("jmpf"), [PV.Id("::temp2"), PV.Int(3)]),
            new PIns(OpCode("return"), [PV.Id("::NoneVar")]),
            new PIns(OpCode("jmp"), [PV.Int(1)]),
            Call));
        var r = w.Check(w.Build("notok", m => AddQuest(m, "SFM_NotQuest", [], (10, Stage10))));
        Expect.Finding(r, "WARNING", Rule, "casts the quest to SFM:Guarded (stage 10)");
        Assert.DoesNotContain(r.Findings, f => f.Check == Rule && f.Severity == "ERROR");
    }

    static byte OpCode(string name) => (byte)Array.FindIndex(Pex.Opcodes, o => o.Name == name);

    // ShatteredSpace.esm's partial copies of vanilla quests add scripts, and a mod's own partial copy comes on top: the
    // quest has the scripts and stages of every copy from the newest full one up.
    [Fact]
    public void A_partial_form_keeps_what_the_partial_copies_under_it_add()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        void Put(string name, string parent, params PFn[] fns)
        {
            var path = Path.Combine([data, "Scripts", .. name.Split(':')]) + ".pex";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Script(name, parent, fns));
        }
        const string stage30 = "Fragment_Stage_0030_Item_00";
        Put("SFM:Carried", "Quest");
        Put("SFM:Added", "Quest");
        Put(Fragments, "Quest", Fragment(Stage10, "SFM:Added", Call), Fragment(Stage20, "SFM:Carried", Call), Fragment(stage30, "SFM:Other", Call));
        ReleaseNeedsTests.Write(data, "SfmBase.esm", (m, _) => AddQuest(m, "SFM_LayerQuest", ["SFM:Carried"]));
        string Partial(string name, string under, Action<Quest> add)
        {
            using var g = new GameData(data);
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up partial copy");
            var baseMod = g.Open("SfmBase.esm");
            // a link to the plugin under it, so that it is a master
            mod.FormLists.AddNew(Path.GetFileNameWithoutExtension(name) + "_List").Items
                .Add(g.Open(under).MiscItems.First().FormKey.ToLink<IStarfieldMajorRecordGetter>());
            var q = mod.Quests.GetOrAddAsOverride(baseMod.Quests.First());
            q.Stages.Clear();
            q.VirtualMachineAdapter = new QuestAdapter { Script = new ScriptEntry { Name = Fragments } };
            add(q);
            q.MajorRecordFlagsRaw |= 0x4000;
            mod.MiscItems.AddNew(Path.GetFileNameWithoutExtension(name) + "_Misc");
            PluginWriter.Write(mod, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
            return Path.Combine(data, name);
        }
        Partial("SfmMid.esm", "SfmBase.esm", q =>
        {
            q.VirtualMachineAdapter!.Scripts.Add(new ScriptEntry { Name = "SFM:Added" });
            q.Stages.Add(new QuestStage { Index = 30, Flags = QuestStage.Flag.RunOnStart });
        });
        static void Runs(Quest q, int stage, string fn) =>
            q.VirtualMachineAdapter!.Fragments.Add(new QuestScriptFragment { Stage = (ushort)stage, ScriptName = Fragments, FragmentName = fn });
        List<Finding> Casts(string plugin) =>
            Checker.Run(new Options { Plugin = plugin, DataDir = data, MastersDirs = [data] }).Findings.Where(f => f.Check == Rule).ToList();

        Assert.Empty(Casts(Partial("SfmTop.esm", "SfmMid.esm", q => { Runs(q, 10, Stage10); Runs(q, 20, Stage20); })));
        // a stage only the partial copy under it adds is a stage of the quest too
        var f = Assert.Single(Casts(Partial("SfmTop2.esm", "SfmMid.esm", q => Runs(q, 30, stage30))));
        Assert.Equal("ERROR", f.Severity);
        Assert.Contains("casts the quest to SFM:Other (stage 30), but the quest carries SFM:Added, SFM:Carried", f.Text);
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

    // ---- release: the same rule on the zip's own scripts, then the --masters-dir and --master-archive archives, then the game's ----

    static byte[] Script(string name, string parent, params PFn[] fns) => PexBytes.Build([new PObj(name, parent, States: [("", fns)])]);

    /// <summary>release's needs step on a made-up zip: the plugin, and its scripts loose or in its own archive. The
    /// game's folder holds a made-up Starfield.esm and, with game given, "Starfield - Misc.ba2".</summary>
    static List<ReleaseFinding> Release(Sandbox s, bool loose, Action<StarfieldMod> build, (string Name, byte[] Data)[] scripts,
        (string Name, byte[] Data)[]? game = null, Action<ReleaseOptions>? configure = null)
    {
        var data = s.Sub("Data");
        ReleaseNeedsTests.Write(data, "Starfield.esm", (_, _) => { });
        if (game != null) File.WriteAllBytes(Path.Combine(data, "Starfield - Misc.ba2"), Ba2(game));
        var pkg = s.Sub("RnCast");
        ReleaseNeedsTests.Write(pkg, "RnCast.esm", (m, _) => build(m));
        if (!loose) File.WriteAllBytes(Path.Combine(pkg, "RnCast - Main.ba2"), Ba2(scripts));
        else
            foreach (var (name, bytes) in scripts)
            {
                var path = Path.Combine([pkg, "Scripts", .. name.Split(':')]) + ".pex";
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }
        return ReleaseNeeds.Run(ReleaseNeedsTests.Context(s, pkg, data, configure)).ToList();
    }

    static byte[] Ba2((string Name, byte[] Data)[] scripts) =>
        TriageScriptsTests.Ba2(scripts.Select(x => ("scripts/" + x.Name.Replace(':', '/').ToLowerInvariant() + ".pex", x.Data, true)).ToArray());

    static List<ReleaseFinding> Casts(List<ReleaseFinding> f) => f.Where(x => x.Rule == "plugin-check" && x.Text.Contains($"[{Rule}]")).ToList();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Release_reports_the_cast_as_a_problem(bool loose)
    {
        using var s = new Sandbox();
        var f = Release(s, loose, m => AddQuest(m, "SFM_BadQuest", ["SFM:Carried"], (10, Stage10)),
            [("SFM:Carried", Script("SFM:Carried", "Quest")), ("SFM:Other", Script("SFM:Other", "Quest")), (Fragments, Script(Fragments, "Quest", Fragment(Stage10, "SFM:Other", Call)))]);
        var hit = Assert.Single(Casts(f));
        Assert.Equal(Level.Problem, hit.Level);
        Assert.StartsWith("RnCast.esm: ", hit.Text);
        Assert.Contains("SFM_BadQuest", hit.Text);
        Assert.Contains("casts the quest to SFM:Other (stage 10), but the quest carries SFM:Carried", hit.Text);
        // the plugin check's own line counts it
        Assert.Contains(f, x => x.Level == Level.Note && x.Rule == "plugin-check" && x.Text.StartsWith("RnCast.esm: FAILED, 1 errors"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Release_says_nothing_about_a_cast_to_a_carried_script(bool loose)
    {
        using var s = new Sandbox();
        var f = Release(s, loose, m => AddQuest(m, "SFM_GoodQuest", ["SFM:Carried"], (10, Stage10)),
            [("SFM:Carried", Script("SFM:Carried", "Quest")), (Fragments, Script(Fragments, "Quest", Fragment(Stage10, "SFM:Carried", Call)))]);
        Assert.Empty(Casts(f));
        Assert.Contains(f, x => x.Level == Level.Note && x.Rule == "plugin-check" && x.Text.StartsWith("RnCast.esm: OK, 0 errors"));
    }

    [Theory]
    [InlineData("masters-dir")]
    [InlineData("master-archive")]
    [InlineData("game")]
    public void Release_reads_scripts_from_the_zip_then_the_masters_then_the_game(string from)
    {
        using var s = new Sandbox();
        var elsewhere = s.Sub("masters");
        var parent = new[] { ("SFM:Carried", Script("SFM:Carried", "SFM:Base")) };
        var ba2 = Path.Combine(elsewhere, "Other - Main.ba2");
        if (from != "game")
        {
            File.WriteAllText(Path.Combine(elsewhere, "Other.esm"), "not read");
            File.WriteAllBytes(ba2, Ba2(parent));
        }
        // the game's SFM:Carried extends nothing of the mod's when a master replaces it, and its copy of the fragment
        // script is a bad one that the zip's copy replaces
        var game = new[]
        {
            from == "game" ? parent[0] : ("SFM:Carried", Script("SFM:Carried", "Quest")),
            ("SFM:Base", Script("SFM:Base", "Quest")),
            (Fragments, Script(Fragments, "Quest", Fragment(Stage10, "SFM:Other", Call))),
        };
        var f = Release(s, false, m => AddQuest(m, "SFM_ParentQuest", ["SFM:Carried"], (10, Stage10)),
            [(Fragments, Script(Fragments, "Quest", Fragment(Stage10, "SFM:Base", Call)))], game,
            o => { if (from == "masters-dir") o.MastersDirs.Add(elsewhere); if (from == "master-archive") o.MasterArchives.Add(ba2); });
        Assert.Empty(Casts(f));
        Assert.Contains(f, x => x.Rule == "plugin-check" && x.Text.StartsWith("RnCast.esm: OK, 0 errors"));
    }

    [Fact]
    public void Release_notes_a_fragment_script_found_nowhere_as_not_checked()
    {
        using var s = new Sandbox();
        var f = Release(s, true, m => AddQuest(m, "SFM_NoFragQuest", [], (10, Stage10)), []);
        var hit = Assert.Single(Casts(f));
        Assert.Equal(Level.Note, hit.Level);
        Assert.Contains("SFM:QF_Cast: not found", hit.Text);
        Assert.Contains("SFM_NoFragQuest", hit.Text);
    }

    [Fact]
    public void Release_lists_at_most_25_quests_and_counts_the_rest()
    {
        using var s = new Sandbox();
        var f = Release(s, false, m => { for (int i = 0; i < 28; i++) AddQuest(m, $"SFM_Bad{i:00}Quest", [], (10, Stage10)); },
            [(Fragments, Script(Fragments, "Quest", Fragment(Stage10, "SFM:Other", Call)))]);
        var hits = Casts(f);
        Assert.Equal(26, hits.Count);
        Assert.All(hits, x => Assert.Equal(Level.Problem, x.Level));
        Assert.Contains("... and 3 more", hits[^1].Text);
        Assert.Contains(f, x => x.Rule == "plugin-check" && x.Text.StartsWith("RnCast.esm: FAILED, 28 errors"));
    }
}
