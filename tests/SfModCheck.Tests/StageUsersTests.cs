// sf-mod-check: the records whose conditions test a quest's stages (StageUsers.cs, catalog M4-15). Made-up plugins only.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class StageUsersTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    static ConditionFloat Done(FormKey q, int stage, float value)
    {
        var d = new GetStageDoneConditionData { SecondParameter = stage };
        d.FirstParameter.Link.SetTo(q);
        return new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = value, Data = d };
    }

    static ConditionFloat At(FormKey q, CompareOperator op, float value)
    {
        var d = new GetStageConditionData();
        d.FirstParameter.Link.SetTo(q);
        return new ConditionFloat { CompareOperator = op, ComparisonValue = value, Data = d };
    }

    static ConditionFloat FormTrue(FormKey form)
    {
        var d = new IsTrueForConditionFormConditionData();
        d.FirstParameter.Link.SetTo(form);
        return new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1, Data = d };
    }

    /// <summary>SuBase.esm: quest SU_Quest with stages 10, 20, 30, and quest SU_Other with stage 10. change edits the
    /// base plugin; Mod adds a plugin on it, last in the load order.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data;
        readonly List<string> order = ["*SuBase.esm"];
        public FormKey Quest, Other;

        public Game(Action<StarfieldMod, Quest, Quest> change)
        {
            Data = Sub("Data");
            var b = Plugin.New("SuBase.esm", PluginStyle.Full, "test", "made-up base");
            var q = b.Quests.AddNew("SU_Quest");
            foreach (var s in new ushort[] { 10, 20, 30 }) q.Stages.Add(new QuestStage { Index = s });
            var o = b.Quests.AddNew("SU_Other");
            o.Stages.Add(new QuestStage { Index = 10 });
            (Quest, Other) = (q.FormKey, o.FormKey);
            change(b, q, o);
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        public Game Mod(string name, Action<StarfieldMod, IStarfieldModGetter> change)
        {
            var m = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            change(m, g.Open("SuBase.esm"));
            PluginWriter.Write(m, Data, g, NoGap);
            order.Add("*" + name);
            return this;
        }

        public T With<T>(Func<IReadOnlyList<PluginInfo>, Func<IFormLinkGetter, string>, T> use)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, order);
            var lo = LoadOrderSetup.Build(Data, txt);
            try
            {
                var ids = lo.Plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
                return use(lo.Plugins, l => FindCommand.LinkText(l, ids));
            }
            finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
        }

        public StageUsersResult Run(int? stage, FormKey? quest = null) =>
            With((plugins, link) => StageUsers.Run(new StageUsersSettings(quest ?? Quest, stage, plugins, link)));
    }

    /// <summary>Breaks the first or last condition of a plugin: cut from 32 bytes to 8, the rest made a field of its own.</summary>
    static void Cut(string path, bool last)
    {
        var bytes = File.ReadAllBytes(path);
        var at = last ? bytes.AsSpan().LastIndexOf("CTDA"u8) : bytes.AsSpan().IndexOf("CTDA"u8);
        Assert.True(at > 0 && BitConverter.ToUInt16(bytes, at + 4) == 32);
        BitConverter.TryWriteBytes(bytes.AsSpan(at + 4), (ushort)8);
        "ZZZZ"u8.CopyTo(bytes.AsSpan(at + 14));
        BitConverter.TryWriteBytes(bytes.AsSpan(at + 18), (ushort)18);
        File.WriteAllBytes(path, bytes);
    }

    static string Text(StageUsersResult r, int max = 0) => string.Join("\n", StageUsers.Lines(r, max)) + "\n";
    static StageUser One(StageUsersResult r, string editorId) => Assert.Single(r.Users, u => u.EditorId == editorId);

    static DialogTopic Topic(StarfieldMod b, Quest q, string id, params ConditionFloat[] conds)
    {
        var t = new DialogTopic(b) { EditorID = id, Quest = q.ToLink<IQuestGetter>(), Subtype = DialogTopic.SubtypeEnum.Hello };
        var info = new DialogResponses(b) { EditorID = id + "_Line" };
        info.Responses.Add(new DialogResponse { ResponseText = "made-up line" });
        foreach (var c in conds) info.Conditions.Add(c);
        t.Responses.Add(info);
        q.DialogTopics.Add(t);
        return t;
    }

    [Fact]
    public void Every_place_a_record_can_hold_a_stage_check_is_listed_with_its_place()
    {
        using var game = new Game((b, q, o) =>
        {
            Topic(b, o, "SU_Topic", Done(q.FormKey, 20, 1));
            o.DialogConditions.Add(Done(q.FormKey, 20, 0));
            var log = new QuestLogEntry { Entry = "made-up entry" };
            log.Conditions.Add(Done(q.FormKey, 20, 1));
            o.Stages[0].LogEntries.Add(log);
            var target = new QuestObjectiveTarget { AliasID = 3 };
            target.Conditions.Add(Done(q.FormKey, 20, 1));
            var objective = new QuestObjective { Index = 50, DisplayText = "made-up objective" };
            objective.Targets.Add(target);
            o.Objectives.Add(objective);
            o.Objectives.Add(new QuestObjective { Index = 60, DisplayText = "made-up second objective" });
            var scene = new Scene(b) { EditorID = "SU_Scene", Quest = o.ToNullableLink<IQuestGetter>() };
            var phase = new ScenePhase { Name = "Wait" };
            phase.StartConditions.Add(Done(q.FormKey, 20, 1));
            scene.Phases.Add(new ScenePhase());
            scene.Phases.Add(phase);
            o.Scenes.Add(scene);
            b.Packages.AddNew("SU_Package").Conditions.Add(Done(q.FormKey, 20, 1));
            var perk = b.Perks.AddNew("SU_Perk");
            var rank = new PerkRank();
            rank.Conditions.Add(Done(q.FormKey, 20, 1));
            perk.Ranks.Add(rank);
            var button = new MessageButton { Text = "made-up button" };
            button.Conditions.Add(Done(q.FormKey, 20, 1));
            var message = b.Messages.AddNew("SU_Message");
            message.Description = "made-up message";
            message.MenuButtons.Add(button);
            b.Messages.AddNew("SU_Silent");
        });
        var r = game.Run(20);
        Assert.Equal(["SU_Message", "SU_Other", "SU_Package", "SU_Perk", "SU_Scene", "SU_Topic_Line"], r.Users.Select(u => u.EditorId!).Order(StringComparer.Ordinal));
        Assert.True(r.NotChecked.Count == 0, string.Join("\n", r.NotChecked));
        Assert.Equal(["DialogConditions", "Objectives[0] (objective 50) Targets[0] (alias 3) Conditions", "Stages[0] (stage 10) LogEntries[0].Conditions"],
            One(r, "SU_Other").Uses.Select(u => u.Where).Order(StringComparer.Ordinal));
        Assert.Equal("Phases[1] (\"Wait\") StartConditions", Assert.Single(One(r, "SU_Scene").Uses).Where);
        Assert.Equal("Ranks[0].Conditions", Assert.Single(One(r, "SU_Perk").Uses).Where);
        Assert.Equal("MenuButtons[0].Conditions", Assert.Single(One(r, "SU_Message").Uses).Where);
        var line = One(r, "SU_Topic_Line");
        Assert.Equal(("INFO", "made-up line"), (line.Type, line.Text));
        Assert.Matches(@"^topic SU_Topic \[.+\] \(Hello\) of quest SU_Other \[.+\]$", line.In);
        Assert.Matches(@"^quest SU_Other \[.+\]$", One(r, "SU_Scene").In);
        Assert.Contains($"Conditions: after SU_Quest [{game.Quest}] stage 20: true once stage 20 is done\n", Text(r));
        Assert.Contains($"DialogConditions: before SU_Quest [{game.Quest}] stage 20: true until stage 20 is done\n", Text(r));
    }

    [Fact]
    public void A_stage_lists_its_own_GetStageDone_and_every_GetStage_with_its_answer()
    {
        using var game = new Game((b, q, o) =>
        {
            b.Packages.AddNew("SU_Done10").Conditions.Add(Done(q.FormKey, 10, 1));
            b.Packages.AddNew("SU_Later").Conditions.Add(At(q.FormKey, CompareOperator.GreaterThanOrEqualTo, 20));
            b.Packages.AddNew("SU_Past").Conditions.Add(At(q.FormKey, CompareOperator.GreaterThan, 20));
            b.Packages.AddNew("SU_OtherQuest").Conditions.Add(Done(o.FormKey, 20, 1));
            var both = b.Packages.AddNew("SU_Both");
            both.Conditions.Add(Done(q.FormKey, 20, 1));
            both.Conditions.Add(Done(q.FormKey, 30, 0));
        });
        var r = game.Run(20);
        Assert.Equal(["SU_Both", "SU_Later", "SU_Past"], r.Users.Select(u => u.EditorId!).Order(StringComparer.Ordinal));
        Assert.Equal(true, One(r, "SU_Later").Uses[0].Tests[0].Verdict(20).Holds);
        Assert.Equal(false, One(r, "SU_Past").Uses[0].Tests[0].Verdict(20).Holds);
        var text = Text(r);
        Assert.Contains($"SU_Quest [{game.Quest}] at stage 20 or later: true while the quest is at stage 20\n", text);
        Assert.Contains($"SU_Quest [{game.Quest}] past stage 20: false while the quest is at stage 20\n", text);
        Assert.Contains($"      also checks: before SU_Quest [{game.Quest}] stage 30\n", text);
        Assert.StartsWith("3 records check stage 20 of SU_Quest", StageUsers.Summary(r));
    }

    [Theory]
    [InlineData(CompareOperator.EqualTo, true)]
    [InlineData(CompareOperator.NotEqualTo, false)]
    [InlineData(CompareOperator.GreaterThan, false)]
    [InlineData(CompareOperator.GreaterThanOrEqualTo, true)]
    [InlineData(CompareOperator.LessThan, false)]
    [InlineData(CompareOperator.LessThanOrEqualTo, true)]
    public void GetStage_is_worked_out_for_each_comparison(CompareOperator op, bool atTwenty) =>
        Assert.Equal(atTwenty, new StageTest(false, 20, op, 20, null, "").Verdict(20).Holds);

    [Fact]
    public void Without_a_stage_every_tested_stage_is_counted()
    {
        using var game = new Game((b, q, o) =>
        {
            b.Packages.AddNew("SU_A").Conditions.Add(Done(q.FormKey, 10, 1));
            var two = b.Packages.AddNew("SU_B");
            two.Conditions.Add(Done(q.FormKey, 10, 0));
            two.Conditions.Add(At(q.FormKey, CompareOperator.LessThan, 10));
            b.Packages.AddNew("SU_C").Conditions.Add(Done(q.FormKey, 77, 1));
        });
        var r = game.Run(null);
        var text = Text(r);
        Assert.Contains("  stage 10: 2 GetStageDone checks, 1 check GetStage < 10, in 2 records\n", text);
        Assert.Contains("  stage 77: 1 GetStageDone check, in 1 record (the quest has no such stage)\n", text);
        Assert.StartsWith("2 stages of SU_Quest", StageUsers.Summary(r));
        Assert.Contains("  note: the quest has no stage 77\n", Text(game.Run(77)));
    }

    [Fact]
    public void An_or_group_is_shown_whole()
    {
        using var game = new Game((b, q, o) =>
        {
            var p = b.Packages.AddNew("SU_Or");
            var first = Done(q.FormKey, 20, 1);
            first.Flags |= Condition.Flag.OR;
            p.Conditions.Add(first);
            p.Conditions.Add(Done(o.FormKey, 10, 1));
        });
        Assert.Equal($"after SU_Quest [{game.Quest}] stage 20 or after SU_Other [{game.Other}] stage 10", Assert.Single(One(game.Run(20), "SU_Or").Uses).Words);
    }

    [Fact]
    public void A_global_value_is_named_and_not_worked_out()
    {
        FormKey glob = default;
        using var game = new Game((b, q, o) =>
        {
            glob = b.Globals.AddNew("SU_Global").FormKey;
            var d = new GetStageConditionData();
            d.FirstParameter.Link.SetTo(q.FormKey);
            var c = new ConditionGlobal { CompareOperator = CompareOperator.GreaterThanOrEqualTo, Data = d };
            c.ComparisonValue.SetTo(glob);
            b.Packages.AddNew("SU_Package").Conditions.Add(c);
        });
        var r = game.Run(20);
        Assert.Null(Assert.Single(One(r, "SU_Package").Uses).Tests[0].Verdict(20).Holds);
        Assert.Contains($"can't be told: it is compared with the global SU_Global [{glob}]\n", Text(r));
        Assert.Contains("  no stage number: 1 GetStage check compared with a global", Text(game.Run(null)));
    }

    [Fact]
    public void A_quest_given_as_an_alias_or_not_at_all_is_listed_as_one_that_cant_be_told()
    {
        using var game = new Game((b, q, o) =>
        {
            var d = new GetStageDoneConditionData { SecondParameter = 20, UseAliases = true };
            d.FirstParameter = new FormLinkOrIndex<IQuestGetter>(d, 4);
            b.Packages.AddNew("SU_ByAlias").Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = d });
            b.Packages.AddNew("SU_NotAsked").Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetStageDoneConditionData { SecondParameter = 99 } });
            b.Packages.AddNew("SU_NoQuest").Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetStageDoneConditionData { SecondParameter = 20 } });
        });
        var r = game.Run(20);
        Assert.Empty(r.Users);
        Assert.Equal(["SU_ByAlias", "SU_NoQuest"], r.Unknown.Select(u => u.EditorId!).Order(StringComparer.Ordinal));
        Assert.Contains("alias 4", Text(r));
        Assert.Contains("0 records check stage 20", StageUsers.Summary(r));
        Assert.Contains("2 checks whose quest can't be told", StageUsers.Summary(r));   // an empty answer that isn't a sure one says so
    }

    [Fact]
    public void Condition_forms_are_followed_one_level_and_named()
    {
        FormKey form = default;
        using var game = new Game((b, q, o) =>
        {
            var f = new ConditionRecord(b) { EditorID = "SU_Form" };
            f.Conditions.Add(Done(q.FormKey, 20, 1));
            f.Conditions.Add(Done(q.FormKey, 30, 0));
            b.ConditionRecords.Add(f);
            form = f.FormKey;
            var outer = new ConditionRecord(b) { EditorID = "SU_Outer" };
            outer.Conditions.Add(FormTrue(form));
            b.ConditionRecords.Add(outer);
            b.Packages.AddNew("SU_Uses").Conditions.Add(FormTrue(form));
            b.Packages.AddNew("SU_UsesOuter").Conditions.Add(FormTrue(outer.FormKey));
            var blast = new Explosion(b) { EditorID = "SU_Blast" };
            blast.Condition.SetTo(form);
            b.Explosions.Add(blast);
            // a worldspace's links include its cells', so it is read by field too
            var horn = new SoundReference();
            horn.Condition.SetTo(form);
            var world = b.Worldspaces.AddNew("SU_World");
            world.Components.Add(new VehicleConfigComponent { WWise = new VehicleWWiseData { HornSound = horn } });
            // a script property on a quest: a quest's links include its children's, so it is read by field
            var script = new ScriptEntry { Name = "SU:Script" };
            var prop = new ScriptObjectProperty { Name = "Form" };
            prop.Object.SetTo(form);
            script.Properties.Add(prop);
            o.VirtualMachineAdapter = new QuestAdapter();
            o.VirtualMachineAdapter.Scripts.Add(script);
        });
        var r = game.Run(20);
        Assert.Equal(["SU_Blast", "SU_Form", "SU_Other", "SU_Outer", "SU_Uses", "SU_World"], r.Users.Select(u => u.EditorId!).Order(StringComparer.Ordinal));
        var use = Assert.Single(One(r, "SU_Uses").Uses);
        Assert.Equal($"SU_Form [{form}]", use.Form);
        Assert.Equal("Condition", Assert.Single(One(r, "SU_Blast").Uses).Where);
        Assert.Null(Assert.Single(One(r, "SU_Form").Uses, u => u.Tests[0].Stage == 20).Form);
        var text = Text(r);
        Assert.Contains($"        after SU_Quest [{game.Quest}] stage 20: true once stage 20 is done\n", text);
        Assert.Contains($"  condition forms that check the quest: SU_Form [{form}]; 5 records use them for this stage (followed one level", text);
        Assert.Empty(game.Run(10).Users);   // the form checks 20 and 30 only
        Assert.Contains("  stage 20: 1 GetStageDone check, in 1 record\n", Text(game.Run(null)));   // counted at the form
    }

    [Fact]
    public void A_full_override_replaces_the_checks_and_a_partial_one_keeps_what_it_leaves_out()
    {
        using var game = new Game((b, q, o) =>
        {
            foreach (var n in new[] { "SU_Dropped", "SU_Partial", "SU_Moved" }) b.Packages.AddNew(n).Conditions.Add(Done(q.FormKey, 20, 1));
        });
        game.Mod("SuMod.esm", (m, b) =>
        {
            foreach (var p in b.Packages)
            {
                var c = m.Packages.GetOrAddAsOverride(p);
                c.Conditions.Clear();
                if (p.EditorID == "SU_Partial") c.MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag;
                if (p.EditorID == "SU_Moved") c.Conditions.Add(Done(b.Quests.First(x => x.EditorID == "SU_Quest").FormKey, 30, 1));
            }
        });
        var r = game.Run(20);
        Assert.Equal("SuMod.esm", Assert.Single(r.Users).Winner);
        Assert.Equal("SU_Partial", r.Users[0].EditorId);
        Assert.Equal(2, r.OnlyInOverridden);
        Assert.Contains("  note: 2 more records check it only in a copy a later plugin overrides\n", Text(r));
        Assert.Equal("SU_Moved", Assert.Single(game.Run(30).Users).EditorId);
    }

    [Fact]
    public void A_partial_form_that_brings_its_own_conditions_replaces_them()
    {
        using var game = new Game((b, q, o) => b.Packages.AddNew("SU_P").Conditions.Add(Done(q.FormKey, 20, 1)));
        game.Mod("SuMod.esm", (m, b) =>
        {
            var c = m.Packages.GetOrAddAsOverride(b.Packages.First());
            c.Conditions.Clear();
            c.Conditions.Add(Done(b.Quests.First(x => x.EditorID == "SU_Other").FormKey, 10, 1));
            c.MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag;
        });
        var r = game.Run(20);
        Assert.Empty(r.Users);
        Assert.Equal(1, r.OnlyInOverridden);
    }

    [Fact]
    public void A_key_that_is_no_quest_gets_a_problem_not_an_empty_answer()
    {
        FormKey pack = default;
        using var game = new Game((b, q, o) => pack = b.Packages.AddNew("SU_P").FormKey);
        var r = game.Run(10, pack);
        Assert.Equal($"{pack} is no quest in this load order", r.Problem);
        Assert.Equal(r.Problem, StageUsers.Summary(r));
        Assert.Equal(r.Problem, StageUsers.Json(r, 0)["problem"]!.GetValue<string>());
    }

    [Fact]
    public void A_record_whose_conditions_cant_be_read_is_listed_as_not_checked()
    {
        using var game = new Game((b, q, o) => b.Packages.AddNew("SU_Broken").Conditions.Add(Done(q.FormKey, 20, 1)));
        Cut(Path.Combine(game.Data, "SuBase.esm"), last: false);
        var r = game.Run(20);
        Assert.Empty(r.Users);
        Assert.Contains("SU_Broken", Assert.Single(r.NotChecked));
        Assert.EndsWith("; 1 not checked", StageUsers.Summary(r));
    }

    [Fact]
    public void A_record_mutagen_leaves_out_is_listed_and_the_quests_own_stages_are_not_denied()
    {
        FormKey pack = default;
        using var game = new Game((b, q, o) => pack = b.Packages.AddNew("SU_P").FormKey);
        var r = game.With((plugins, link) =>
        {
            ReadRepair.Remember(plugins[0].Mod, [], [pack, game.Quest]);
            return StageUsers.Run(new StageUsersSettings(game.Quest, 77, plugins, link));
        });
        Assert.Equal(2, r.NotChecked.Count);
        Assert.Contains(r.NotChecked, x => x.StartsWith($"[{pack}] in SuBase.esm", StringComparison.Ordinal));
        Assert.DoesNotContain("the quest has no stage", Text(r));
        Assert.Null(StageUsers.Json(r, 0)["questHasStage"]);
    }

    [Fact]
    public void A_field_read_only_in_part_keeps_the_earlier_answer()
    {
        using var game = new Game((b, q, o) =>
        {
            foreach (var s in new[] { 10, 20 })
            {
                var log = new QuestLogEntry { Entry = "made-up entry" };
                log.Conditions.Add(Done(q.FormKey, s, 1));
                o.Stages.Add(new QuestStage { Index = (ushort)(100 + s), LogEntries = { log } });
            }
        });
        game.Mod("SuMod.esm", (m, b) => m.Quests.GetOrAddAsOverride(b.Quests.First(x => x.EditorID == "SU_Other")));
        Cut(Path.Combine(game.Data, "SuMod.esm"), last: true);   // the check of stage 20
        var r = game.Run(20);
        Assert.Contains(One(r, "SU_Other").Uses, u => u.Tests[0].Stage == 20);
        Assert.Equal(0, r.OnlyInOverridden);
        Assert.Single(r.NotChecked);
    }

    [Fact]
    public void A_comparison_with_no_number_still_writes_json()
    {
        using var game = new Game((b, q, o) => b.Packages.AddNew("SU_P").Conditions.Add(At(q.FormKey, CompareOperator.EqualTo, float.NaN)));
        Assert.Contains("\"value\":null", StageUsers.Json(game.Run(20), 0).ToJsonString());
    }

    [Fact]
    public void What_was_not_checked_is_in_the_report_and_the_result()
    {
        var r = new StageUsersResult { Quest = FormKey.Null, QuestName = "SU_Quest", Stage = 10 };
        r.NotChecked.AddRange(["one", "two"]);
        Assert.EndsWith("; 2 not checked", StageUsers.Summary(r));
        Assert.Contains("  not checked: 2\n    one\n    ... and 1 more item (--max 0 lists them all)\n", Text(r, 1));
    }

    [Fact]
    public void A_cut_list_says_so_and_the_counts_stay_whole()
    {
        using var game = new Game((b, q, o) =>
        {
            for (int i = 0; i < 3; i++) b.Packages.AddNew("SU_P" + i).Conditions.Add(Done(q.FormKey, 20, 1));
        });
        var r = game.Run(20);
        var text = Text(r, 2);
        Assert.Contains("  PACK: 3 records\n", text);
        Assert.Contains("    ... and 1 more record (--max 0 lists them all)\n", text);
        Assert.StartsWith("3 records check", StageUsers.Summary(r));
        using var doc = JsonDocument.Parse(StageUsers.Json(r, 2).ToJsonString());
        var o = JsonShape.Exactly(doc.RootElement, "root", "quest:string", "questName:string", "stage:number", "problem:string?", "questHasStage:bool",
            "total:number", "listed:number", "records:array", "conditionForms:array", "onlyInOverridden:number", "questUnknown:array", "notChecked:array");
        Assert.Equal((3, 2), (o.GetProperty("total").GetInt32(), o.GetProperty("listed").GetInt32()));
        var rec = JsonShape.Exactly(o.GetProperty("records")[0], "record", "formKey:string", "type:string", "editorId:string", "winner:string",
            "in:string?", "text:string?", "checks:array");
        var check = JsonShape.Exactly(rec.GetProperty("checks")[0], "check", "where:string", "words:string", "conditionForm:string?", "tests:array");
        JsonShape.Exactly(check.GetProperty("tests")[0], "test", "function:string", "stage:number", "operator:string", "value:number", "global:string?",
            "words:string", "asked:string", "trueAtStage:string?");
    }

    /// <summary>The walk that names places meets every condition ConditionWalker does, a package's data inputs included.</summary>
    [Fact]
    public void The_walk_misses_no_condition_the_rule_check_finds()
    {
        using var game = new Game((b, q, o) =>
        {
            var p = b.Packages.AddNew("SU_Package");
            p.Conditions.Add(Done(q.FormKey, 20, 1));
            var input = new PackageDataTarget { Target = new PackageTargetSelf() };
            input.Conditions.Add(Done(q.FormKey, 20, 1));
            p.Data[1] = input;
        });
        game.With((plugins, link) =>
        {
            var rec = plugins[0].Mod.Packages.First();
            int all = 0;
            ConditionWalker.ForEach(rec, _ => all++);
            Assert.Equal(2, all);
            Assert.Equal(all, StageUsers.ConditionsMet(rec, new StageUsersSettings(game.Quest, null, plugins, link)));
            return 0;
        });
        Assert.Equal(2, One(game.Run(20), "SU_Package").Uses.Count);
    }
}
