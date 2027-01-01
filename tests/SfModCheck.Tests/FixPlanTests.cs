// 0.41.0: `check --fix-plan` writes a recipe of the fixes for what check found, and `recipe` runs it.
using System.Text.RegularExpressions;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class FixPlanTests
{
    const string Yes = " <fill in: delete this blank to do this step, or delete the line to leave it out>";

    static FormKey Key(string key) => FormKey.Factory(key);

    /// <summary>Each fault, with the line that the plan has for it. A blank's answer is after "=> ".</summary>
    static readonly Dictionary<string, (Action<Builder> Build, string Finding, string Line)> Faults = new()
    {
        ["an ITM"] = (b => b.Top<MiscItem>("B_Misc"), "is identical to the master version", "clean Mod.esm --out cleaned"),
        ["a deleted placed object"] = (b => b.Ref().IsDeleted = true, "1 deleted REFR record(s)", "clean Mod.esm --out cleaned"),
        ["a deleted navmesh"] = (b => b.Navm().IsDeleted = true, "1 deleted NAVM record(s)", "clean Mod.esm --out restored-navmesh --restore-navmesh" + Yes),
        ["another deleted record"] = (b => b.Top<Hazard>("B_Hazard").IsDeleted = true, "1 deleted HAZD record(s)", "clean Mod.esm --out restored --restore-deleted" + Yes),
        ["a broken form list entry"] = (b => b.Mod.FormLists.AddNew("M_List").Items.Add(Key("000900:Mod.esm").ToLink<IStarfieldMajorRecordGetter>()), "links to 000900:Mod.esm, which doesn't exist", "edit Mod.esm --out Mod.esm --fix-lists"),
        ["a broken leveled list entry"] = (b => b.Mod.LeveledNpcs.AddNew("M_Crowd").Entries = [new LeveledNpcEntry { Reference = Key("000906:Mod.esm").ToLink<INpcSpawnGetter>(), Level = 1, Count = 1 }],
            "links to 000906:Mod.esm, which doesn't exist", "edit Mod.esm --out Mod.esm --fix-lists"),
        ["a broken item of a container"] = (b => b.Mod.Containers.AddNew("M_Box").Items = [new ContainerEntry { Item = new ContainerItem { Item = Key("000907:Mod.esm").ToLink<IItemGetter>(), Count = 1 } }],
            "links to 000907:Mod.esm, which doesn't exist", "edit Mod.esm --out Mod.esm --fix-lists"),
        ["a broken link of a script"] = (b => b.Mod.MiscItems.AddNew("M_Item").VirtualMachineAdapter = Script("000908:Mod.esm"), "links to 000908:Mod.esm, which doesn't exist", "edit Mod.esm --out Mod.esm --fix-lists"),
        ["a broken keyword"] = (b => b.Mod.MiscItems.AddNew("M_Item").Keywords = [Key("000901:Mod.esm").ToLink<IKeywordGetter>()], "links to 000901:Mod.esm, which doesn't exist",
            "edit Mod.esm --out Mod.esm --type MISC --where \"FormKey = 000805:Mod.esm\" --remove-from Keywords=000901:Mod.esm"),
        ["a broken link of a field"] = (b => b.Mod.ConstructibleObjects.AddNew("M_Recipe").WorkbenchKeyword.SetTo(Key("000902:Mod.esm")), "links to 000902:Mod.esm, which doesn't exist",
            "edit Mod.esm --out Mod.esm --type COBJ --where \"FormKey = 000805:Mod.esm\" --set \"WorkbenchKeyword=<fill in: another Keyword record, as its EditorID or FormKey>\" => B_Keyword"),
        ["a link of the wrong type"] = (b => b.Mod.ConstructibleObjects.AddNew("M_Recipe").WorkbenchKeyword.SetTo(b.Top<MiscItem>("B_Misc").FormKey), "a MISC, where it expects Keyword",
            "edit Mod.esm --out Mod.esm --type COBJ --where \"FormKey = 000805:Mod.esm\" --set \"WorkbenchKeyword=<fill in: another Keyword record, as its EditorID or FormKey>\" => B_Keyword"),
        ["a link to a deleted record"] = (b =>
        {
            var gone = b.Mod.Keywords.AddNew("M_Gone");
            gone.IsDeleted = true;
            b.Mod.ConstructibleObjects.AddNew("M_Recipe").WorkbenchKeyword.SetTo(gone);
        }, "links to 000805:Mod.esm (KYWD), which is deleted", "edit Mod.esm --out Mod.esm --redirect \"000805:Mod.esm=<fill in: another KYWD record, as its EditorID or FormKey>\" => B_Keyword"),
        ["a broken link of a placed object"] = (b => b.Ref().Base.SetTo(Key("000903:Mod.esm")), "links to 000903:Mod.esm, which doesn't exist",
            "edit Mod.esm --out Mod.esm --redirect \"000903:Mod.esm=<fill in: another PlaceableObject record, as its EditorID or FormKey>\" => B_Misc"),
        ["a broken link to a placed object"] = (b => b.Ref().LinkedReferences.Add(new LinkedReferences { Reference = Key("000904:Mod.esm").ToLink<IPlacedGetter>() }), "links to 000904:Mod.esm, which doesn't exist",
            "edit Mod.esm --out Mod.esm --redirect \"000904:Mod.esm=<fill in: another Placed record, as its EditorID or FormKey>\" => B_FarRef"),
        // the official files have a dialogue line in this field once, and edit points no link at one
        ["a broken link of a ship's cell"] = (b =>
        {
            b.Ref();
            b.Mod.EnumerateMajorRecords<ICell>().Single().ShipBlueprintSnapLinks = [new CellShipBlueprintSnapLink { LinkedReference = Key("000905:Mod.esm").ToLink<IPlacedObjectGetter>() }];
            var quest = b.Mod.Quests.AddNew("M_Quest");
            var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink<IQuestGetter>() };
            topic.Responses.Add(new DialogResponses(b.Mod));
            quest.DialogTopics.Add(topic);
        }, "links to 000905:Mod.esm, which doesn't exist", "edit Mod.esm --out Mod.esm --redirect \"000905:Mod.esm=<fill in: another PlacedObject record, as its EditorID or FormKey>\" => B_FarRef"),
        ["a name that a master has"] = (b => b.Mod.MiscItems.AddNew("B_Misc"), "new record with EditorID B_Misc, which Base.esm already uses",
            "edit Mod.esm --out Mod.esm --rename-editorids \"B_Misc=<fill in: a new EditorID>\" => M_Misc"),
        ["a record in a master's range"] = (b => b.Mod.Keywords.Add(new Keyword(Key("000ABC:Base.esm"), StarfieldRelease.Starfield) { EditorID = "M_Injected" }), "overrides 000ABC:Base.esm, which isn't in Base.esm (injected record)",
            "edit Mod.esm --out Mod.esm --change-id \"000ABC:Base.esm=<fill in: an ID of the plugin's own that no record has, such as 000900>\" => 000900"),
        ["a missing model"] = (b => b.Mod.MiscItems.AddNew("M_Item").Model = new Model { File = @"Mod\Missing.nif" }, @"model meshes\mod\missing.nif is in no loose file",
            "edit Mod.esm --out Mod.esm --type MISC --where \"FormKey = 000805:Mod.esm\" --set \"Model.File=<fill in: the path of a model, without meshes\\ in front, such as MyMod\\Cup.nif>\" => Mod\\There.nif"),
    };

    static VirtualMachineAdapter Script(string key) => new()
    {
        Scripts = { new ScriptEntry { Name = "M:Script", Properties = { new ScriptObjectProperty { Name = "It", Flags = ScriptProperty.Flag.Edited, Object = Key(key).ToLink<IStarfieldMajorRecordGetter>(), Alias = -1 } } } },
    };

    public static TheoryData<string> Names => [.. Faults.Keys];

    static string Plan(Game game) => Path.Combine(game.Dir, "fixes.txt");

    static string[] Arguments(Game game) => [Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--fix-plan", Plan(game)];

    /// <summary>What check finds, one finding on a line, and what it says of the plan.</summary>
    static (string Findings, string Said) Check(Game game, params string[] more)
    {
        var r = Checked([.. Arguments(game), .. more]);
        return (string.Join("\n", r.Findings.Where(f => f.Severity != "NOTE").Select(f => $"[{f.Check}] {f.Text}")), r.FixPlan!);
    }

    static Result Checked(string[] args)
    {
        Assert.Null(CheckCli.Parse(args, out var given));
        given.Options.Plugin = given.Plugin!;
        return Checker.Run(given.Options);
    }

    static (int Code, string Stdout, string Stderr) Make(Game game) => RecipeCommandTests.Run(Plan(game), "--out", Path.Combine(game.Dir, "fixes-build"));

    static string[] Lines(Game game) => [.. File.ReadAllLines(Plan(game)).Where(l => l.Length > 0 && !l.StartsWith('#'))];

    /// <summary>Runs the plan with its blanks filled in, and gives the findings of its last line.</summary>
    static string Fixed(Game game, string answer)
    {
        File.WriteAllText(Plan(game), Regex.Replace(File.ReadAllText(Plan(game)).Replace(Yes, ""), "<fill in: [^>]*>(?=\")", _ => answer));
        var (code, stdout, stderr) = Make(game);
        Assert.True(code == 0, stdout + stderr);
        Assert.True(File.Exists(Path.Combine(game.Dir, "fixes-build", "Mod.esm")));
        return stdout[stdout.LastIndexOf(": check Mod.esm", StringComparison.Ordinal)..];
    }

    /// <summary>Every kind of line: check finds the fault, the plan has the line, recipe refuses its blank and then runs it, and the last
    /// check no longer has the finding.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public void The_plan_has_a_line_that_puts_it_right(string fault)
    {
        var (build, finding, line) = Faults[fault];
        using var game = new Game();
        game.Mod("Starfield.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(5); build(b); }, ["Starfield.esm"]);
        Directory.CreateDirectory(Path.Combine(game.Data, "meshes", "Mod"));
        File.WriteAllText(Path.Combine(game.Data, "meshes", "Mod", "There.nif"), "a model");
        var original = File.ReadAllBytes(Path.Combine(game.Data, "Mod.esm"));

        var (stdout, stderr) = Check(game);
        Assert.Contains(finding, stdout);
        var parts = line.Split(" => ");
        Assert.True(Lines(game).Contains(parts[0].Replace(Yes, "") + " --data Data" + (line.Contains(Yes) ? Yes : "")), stderr + "\n" + File.ReadAllText(Plan(game)));
        if (line.Contains("<fill in"))
        {
            var run = Make(game);
            Assert.Equal(2, run.Code);
            Assert.Matches("^RESULT: REFUSED \\(line [0-9]+: a blank isn't filled in yet: <fill in", ExeTests.ResultLine(run.Stdout));
        }
        Assert.DoesNotContain(finding, Fixed(game, parts[^1]));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(game.Data, "Mod.esm")));
    }

    /// <summary>--fix-lists puts right only what it can. Another field that names the missing record keeps its own line, which still works after it, and one in the same record isn't said to be fixed.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_missing_record_in_a_script_and_in_a_field(bool same)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(5);
            var r = b.Ref();
            r.Base.SetTo(Key("000903:Mod.esm"));
            if (same) r.VirtualMachineAdapter = Script("000903:Mod.esm");
            else b.Mod.MiscItems.AddNew("M_Item").VirtualMachineAdapter = Script("000903:Mod.esm");
        });
        var (_, said) = Check(game);
        Assert.StartsWith(same ? "1 step for 1 of 3 findings" : "2 steps for 2 of 3 findings", said);   // the third is the missing script
        if (same) return;
        Assert.Equal(["edit Mod.esm --out Mod.esm --fix-lists --data Data", "edit Mod.esm --out Mod.esm --redirect \"000903:Mod.esm=<fill in: another PlaceableObject record, as its EditorID or FormKey>\" --data Data"],
            Lines(game).Where(l => l.StartsWith("edit ")));
        Assert.DoesNotContain("which doesn't exist", Fixed(game, "B_Misc"));
    }

    /// <summary>What the comment of the --fix-lists step advises, each part as edit does it: --redirect refuses a record that only form lists or scripts name.</summary>
    [Fact]
    public void The_advice_beside_fix_lists_is_what_edit_takes()
    {
        using var game = new Game();
        // with a filled form list, as the real one has many: edit learns from it where an empty list gets its first entry
        game.Mod("Starfield.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.FormLists.AddNew("S_List").Items.Add(Key("000800:Starfield.esm").ToLink<IStarfieldMajorRecordGetter>()); });
        ContainerEntry Item(string key) => new() { Item = new ContainerItem { Item = Key(key).ToLink<IItemGetter>(), Count = 1 } };
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(5);
            b.Mod.LeveledNpcs.AddNew("M_Other");
            b.Mod.LeveledNpcs.AddNew("M_Crowd").Entries = [new LeveledNpcEntry { Reference = Key("000906:Mod.esm").ToLink<INpcSpawnGetter>(), Level = 1, Count = 1 }];
            b.Mod.Containers.AddNew("M_Box").Items = [Item("000907:Mod.esm")];
            b.Mod.Npcs.AddNew("M_Npc").Items = [Item("000909:Mod.esm")];
            b.Mod.FormLists.AddNew("M_List").Items.Add(Key("000900:Mod.esm").ToLink<IStarfieldMajorRecordGetter>());
            b.Mod.MiscItems.AddNew("M_Item").VirtualMachineAdapter = Script("000908:Mod.esm");
        }, ["Starfield.esm"]);
        Check(game);
        // the comment stands on several lines
        Assert.Contains("In the properties of scripts such an entry becomes none. To point an entry of a leveled list, a container or an NPC's items at another record instead, " +
            "delete this line and use edit --redirect. That doesn't work for an entry of a form list or a script's property: a form list takes another entry with edit --add-to after this step, and a script's property is set in the Creation Kit.",
            Regex.Replace(File.ReadAllText(Plan(game)), @"\r?\n# ", " "));

        var n = 0;
        (int Code, string Stdout, string Stderr) Edit(string plugin, params string[] what) => ExeTests.RunSplit(["edit", plugin, "--out", Path.Combine(Directory.CreateDirectory(Path.Combine(game.Dir, $"e{n++}")).FullName, "Mod.esm"), "--data", game.Data, .. what]);
        var mod = Path.Combine(game.Data, "Mod.esm");
        foreach (var to in new[] { "000906:Mod.esm=M_Other", "000907:Mod.esm=B_Misc", "000909:Mod.esm=B_Misc" })
        {
            var (code, stdout, stderr) = Edit(mod, "--redirect", to);
            Assert.True(code == 0, stdout + stderr);
        }
        foreach (var to in new[] { "000900:Mod.esm=B_Misc", "000908:Mod.esm=B_Misc" }) Assert.Contains("says which type it had", Edit(mod, "--redirect", to).Stdout);
        Assert.Equal(0, Edit(mod, "--fix-lists").Code);
        var after = Edit(Path.Combine(game.Dir, "e5", "Mod.esm"), "--type", "FLST", "--where", "EditorID = M_List", "--add-to", "Items=B_Misc");
        Assert.True(after.Code == 0, after.Stdout + after.Stderr);
    }

    /// <summary>A plan with several steps: a new version under the same name after each, and any one of them can be deleted.</summary>
    [Fact]
    public void Steps_work_together_and_without_each_other()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(5); foreach (var f in new[] { "an ITM", "a broken form list entry", "a name that a master has" }) Faults[f].Build(b); });
        Check(game, "--editorid-prefix", "M_");
        var all = Lines(game);
        Assert.Equal(["start", "clean", "edit", "edit", "edit", "check"], all.Select(l => l.Split(' ')[0]));
        Assert.Contains("--rename-editorids =M_", all[4]);
        var plan = File.ReadAllText(Plan(game));
        Assert.Contains("RESULT: OK, 0 errors, 0 warnings", Fixed(game, "M_Misc"));
        // the prefix alone gives the taken name another one too
        for (var gone = 1; gone <= 4; gone++)
        {
            Directory.Delete(Path.Combine(game.Dir, "fixes-build"), true);
            File.WriteAllText(Plan(game), plan.Replace(all[gone] + Environment.NewLine, ""));
            Assert.Equal(all[gone].Contains("B_Misc="), Fixed(game, "M_Misc").Contains("RESULT: OK, 0 errors, 0 warnings"));
        }
    }

    [Fact]
    public void Official_nodes_masters_in_the_wrong_order_and_the_header_have_steps()
    {
        using var game = new Game();
        game.Mod("SFBGSFFF.esm", PluginStyle.Full, b => b.Mod.StoryManagerBranchNodes.AddNew("O_Node").MaxConcurrentQuests = 1);
        game.Mod("Second.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.FormLists.AddNew("S_List").Items.Add(Key("000800:SFBGSFFF.esm").ToLink<IStarfieldMajorRecordGetter>()); }, ["SFBGSFFF.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(5);
            b.Mod.StoryManagerBranchNodes.Add(new StoryManagerBranchNode(Key("000800:SFBGSFFF.esm"), StarfieldRelease.Starfield) { EditorID = "O_Node", MaxConcurrentQuests = 3 });
            b.Mod.FormLists.AddNew("M_List").Items.Add(Key("000800:Second.esm").ToLink<IStarfieldMajorRecordGetter>());
        }, ["Second.esm", "SFBGSFFF.esm"]);
        var path = Path.Combine(game.Data, "Mod.esm");
        var bytes = File.ReadAllBytes(path);
        Bytes.SetU32(bytes, 24 + 6 + 8, 0x801);   // HEDR's next FormID
        File.WriteAllBytes(path, bytes);

        var (stdout, _) = Check(game);
        Assert.Contains("master Second.esm comes before its own master SFBGSFFF.esm", stdout);
        Assert.Contains("HEDR next FormID", stdout);
        Assert.Contains("[trees] O_Node", stdout);
        const string data = " --data Data";
        Assert.Equal([$"start {path}", "edit Mod.esm --out Mod.esm --sort-masters" + data, "clean Mod.esm --out cleaned" + data, "edit Mod.esm --out Mod.esm --remove 000800:SFBGSFFF.esm" + data + Yes, "check Mod.esm" + data], Lines(game));
        Assert.Contains("RESULT: OK, 0 errors, 0 warnings", Fixed(game, ""));
    }

    /// <summary>A node that goes at the end can still have its broken link put right before that.</summary>
    [Theory]
    [InlineData("--set", "O_Other")]
    [InlineData("--redirect", "B_Misc")]
    public void A_record_is_changed_before_it_is_taken_out(string option, string answer)
    {
        using var game = new Game();
        game.Mod("SFBGSFFF.esm", PluginStyle.Full, b => { b.Mod.StoryManagerBranchNodes.AddNew("O_Node").MaxConcurrentQuests = 1; b.Mod.StoryManagerBranchNodes.AddNew("O_Other"); });
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            var node = new StoryManagerBranchNode(Key("000800:SFBGSFFF.esm"), StarfieldRelease.Starfield) { EditorID = "O_Node", MaxConcurrentQuests = 3 };
            var counts = new GetItemCountConditionData();
            counts.FirstParameter.Link.SetTo(Key("000900:Mod.esm"));
            node.Parent.SetTo(Key(option == "--set" ? "000900:Mod.esm" : "000801:SFBGSFFF.esm"));
            if (option == "--redirect") node.Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = counts });
            b.Mod.StoryManagerBranchNodes.Add(node);
        }, ["SFBGSFFF.esm"]);
        Check(game);
        Assert.Equal(["start", option, "--remove", "check"], Lines(game).Select(l => l.Split(' ').FirstOrDefault(w => w is "--set" or "--redirect" or "--remove") ?? l.Split(' ')[0]));
        Assert.Contains("RESULT: OK, 0 errors, 0 warnings", Fixed(game, answer));
    }

    /// <summary>A record of the plugin with the number of a master's record of another type.</summary>
    [Fact]
    public void A_record_in_the_place_of_another_type_can_be_taken_out()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(5); b.Mod.MiscItems.AddNew("M_Item"); });
        game.Restore("Mod.esm", 0x01000805, 0x00000801);   // B_Keyword's
        var (stdout, _) = Check(game);
        Assert.Contains("M_Item [MISC:000801:Base.esm] overrides 000801:Base.esm, which is a KYWD in Base.esm", stdout);
        Assert.Contains("edit Mod.esm --out Mod.esm --remove 000801:Base.esm --data Data" + Yes, Lines(game));
        Assert.DoesNotContain("overrides 000801:Base.esm", Fixed(game, ""));
    }

    /// <summary>A record can get an ID of the plugin's own after the lines that name it by the one it has. Each such record has a line of its own.</summary>
    [Fact]
    public void A_record_is_changed_before_it_gets_another_ID()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            var recipe = new ConstructibleObject(Key("000ABC:Base.esm"), StarfieldRelease.Starfield) { EditorID = "M_Recipe" };
            recipe.WorkbenchKeyword.SetTo(Key("000902:Mod.esm"));
            b.Mod.ConstructibleObjects.Add(recipe);
            b.Mod.Keywords.Add(new Keyword(Key("000ABD:Base.esm"), StarfieldRelease.Starfield) { EditorID = "M_Keyword" });
        });
        Check(game);
        Assert.Equal(["start", "--set", "--change-id", "--change-id", "check"], Lines(game).Select(l => l.Split(' ').FirstOrDefault(w => w is "--set" or "--change-id") ?? l.Split(' ')[0]));
        File.WriteAllText(Plan(game), Regex.Replace(File.ReadAllText(Plan(game)), "<fill in: another [^>]*>", "B_Keyword").Replace("000ABD:Base.esm=<fill in: an ID of the plugin's own that no record has, such as 000900>", "000ABD:Base.esm=000901"));
        Assert.Contains("RESULT: OK, 0 errors, 0 warnings", Fixed(game, "000900"));
    }

    /// <summary>One line repairs the links to a missing record in every place that --set doesn't change, and another missing record has its own. A link that
    /// edit can't redirect, such as one to a number below 000800, has none.</summary>
    [Theory]
    [InlineData("000903:Mod.esm", 1)]
    [InlineData("000904:Mod.esm", 2)]
    [InlineData("000123:Mod.esm", 1)]
    public void A_missing_record_has_one_line_for_all_its_links(string second, int lines)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(3);
            b.Ref().Base.SetTo(Key("000903:Mod.esm"));
            // a link of another kind, in a record that names a keyword too
            var recipe = b.Mod.ConstructibleObjects.AddNew("A_Recipe");
            recipe.WorkbenchKeyword.SetTo(Key("000801:Base.esm"));
            recipe.ConstructableComponents = [new ConstructibleObjectComponent { Component = Key(second).ToLink<IItemGetter>(), RequiredCount = 1 }];
        });
        var (_, said) = Check(game);
        Assert.Equal(lines, Lines(game).Count(l => l.Contains(" --redirect ")));
        var left = second == "000123:Mod.esm";
        Assert.StartsWith($"{lines} step{(lines == 1 ? "" : "s")} for {(left ? 1 : 2)} of 2 findings", said);
        Assert.Equal(left, File.ReadAllText(Plan(game)).Contains("Not in this plan: 1 finding"));
        Assert.Contains($"RESULT: {(left ? "FAILED, 1 error," : "OK, 0 errors,")}", Fixed(game, "B_Misc"));
    }

    /// <summary>A plugin that lost its medium flag gets it back, when a medium plugin can hold all its records.</summary>
    [Theory]
    [InlineData(0x850, 0, true)]
    [InlineData(0x123, 0, false)]
    [InlineData(0x850, 0x02012345, false)]   // a record of its own past 00FFFF, in the full form
    public void Records_written_as_a_medium_plugins_get_the_flag(uint id, uint moved, bool fits)
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.MiscItems.Add(new MiscItem(new FormKey(b.Mod.ModKey, 0x12345), StarfieldRelease.Starfield) { EditorID = "E_Far" }); });
        game.Mod("Mod.esm", PluginStyle.Medium, b =>
        {
            b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = "M_Keyword" });
            b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, 0x900), StarfieldRelease.Starfield) { EditorID = "M_Other" });
            b.Mod.MiscItems.Add(new MiscItem(Key("012345:Extra.esm"), StarfieldRelease.Starfield) { EditorID = "E_Far", Value = 7 });   // a master's record, so its ID doesn't count
        }, ["Extra.esm"]);
        if (moved != 0) game.Restore("Mod.esm", 0xFD000900, moved);
        var path = Path.Combine(game.Data, "Mod.esm");
        var bytes = File.ReadAllBytes(path);
        Bytes.SetU32(bytes, 8, Bytes.U32(bytes, 8) & ~Flags.Medium);
        File.WriteAllBytes(path, bytes);

        var (found, said) = Check(game);
        Assert.Contains($"[ids] KYWD FD00{id:X4}: own record written medium-style in a full plugin", found);
        if (!fits) { Assert.DoesNotContain("--set-medium", File.Exists(Plan(game)) ? File.ReadAllText(Plan(game)) : said); return; }
        Assert.Equal(["edit Mod.esm --out Mod.esm --set-medium --data Data" + Yes, "check Mod.esm --data Data"], Lines(game).Skip(1));
        Assert.Contains("RESULT: OK, 0 errors, 0 warnings", Fixed(game, ""));
    }

    /// <summary>What no command fixes is named with no line for it, and a plan of nothing isn't written.</summary>
    [Fact]
    public void What_has_no_step_is_said()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(5); b.Mod.MiscItems.AddNew("M_Same"); b.Mod.Keywords.AddNew("M_Same"); });
        Assert.Equal("no plan was written: it has no step for the finding. The HINT lines say what to do", Check(game).Said);
        Assert.False(File.Exists(Plan(game)));

        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(5); b.Top<MiscItem>("B_Misc"); b.Mod.MiscItems.AddNew("M_Same"); b.Mod.Keywords.AddNew("M_Same"); });
        Assert.StartsWith("1 step for 1 of 2 findings, in ", Check(game).Said);
        Assert.Matches(@"# Not in this plan: 1 finding\. .*\r?\n#   (WARNING|ERROR) \[editorids\] EditorID M_Same", File.ReadAllText(Plan(game)));

        File.Delete(Plan(game));
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Fill(5));
        Assert.Equal("check found nothing to fix, so no plan was written", Check(game).Said);
        // edit gives a record below 000800 no other ID
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.Keywords.Add(new Keyword(Key("000123:Base.esm"), StarfieldRelease.Starfield) { EditorID = "M_Low" }); });
        Assert.StartsWith("no plan was written: it has no step for the finding", Check(game).Said);
        // edit keeps the name of a game setting, because the game finds it by that
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.GameSettings.Add(new GameSettingFloat(b.Mod) { EditorID = "fMine", Data = 1 }));
        Assert.StartsWith("no plan was written: it has no step for the finding", Check(game, "--editorid-prefix", "M_").Said);
        File.Copy(Path.Combine(game.Data, "Mod.esm"), Path.Combine(game.Data, "SFBGS003.esm"));
        Assert.Null(CheckCli.Parse([Path.Combine(game.Data, "SFBGS003.esm"), .. Arguments(game).Skip(1)], out var official));
        official.Options.Plugin = official.Plugin!;
        Assert.StartsWith("no plan was written: this is one of the game's own plugins", Checker.Run(official.Options).FixPlan);
        Assert.False(File.Exists(Plan(game)));
    }

    /// <summary>A finding's text names three of the records that use a missing model. The plan has a line for each of them, and names the one that edit
    /// can't change.</summary>
    [Fact]
    public void Every_record_that_uses_a_missing_model_has_a_line_or_is_named()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            for (var i = 1; i <= 4; i++) b.Mod.MiscItems.AddNew($"M_Item{i}").Model = new Model { File = @"Mod\Missing.nif" };
            b.Mod.ArmorAddons.AddNew("M_Addon").WorldModel = new GenderedItem<Model?>(new Model { File = @"Mod\Missing.nif" }, null);
        });
        File.WriteAllText(Path.Combine(game.Sub("Data/meshes/Mod"), "There.nif"), "a model");
        var (found, said) = Check(game);
        Assert.Matches(@"used by M_Item1 \[.*, M_Item2 \[.*, M_Item3 \[[^,]* and 2 more$", found);
        Assert.StartsWith("4 steps for 1 of 1 finding (1 of them not for every record), 4 with a blank to fill in, in ", said);
        Assert.Equal(4, Lines(game).Count(l => l.Contains(" --set ")));
        var plan = File.ReadAllText(Plan(game));
        Assert.Contains("1 of 1 finding has a step here (1 of them not for every record).", plan);
        Assert.Matches(@"# Not in this plan: these records use a missing file .*\r?\n#   model meshes\\mod\\missing\.nif: M_Addon \[ARMA:000804:Mod\.esm\]\r?\n", plan);
        Assert.Matches(@"missing\.nif is in no .*; used by M_Addon \[[^,]*\r?\n", Fixed(game, @"Mod\There.nif"));
    }

    /// <summary>One line can put several findings right, and it names them all.</summary>
    [Fact]
    public void A_line_names_every_finding_it_fixes()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            var gone = b.Mod.Keywords.AddNew("M_Gone");
            gone.IsDeleted = true;
            foreach (var name in new[] { "M_First", "M_Second" }) b.Mod.ConstructibleObjects.AddNew(name).WorkbenchKeyword.SetTo(gone);
        });
        Check(game);
        Assert.Matches(@"# Step 1\. Points every link .*\r?\n# .*M_First .*\r?\n# .*M_Second .*\r?\nedit Mod\.esm --out Mod\.esm --redirect ", File.ReadAllText(Plan(game)));
        Assert.Single(Lines(game), l => l.Contains("--redirect"));
        Assert.DoesNotContain("which is deleted", Fixed(game, "B_Keyword"));
    }

    /// <summary>A folder is the same with a slash at its end, also when it is the plan's own. The masters are only in that one here.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("\\")]
    [InlineData("/")]
    public void Folders_are_on_every_line_as_given(string slash)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc"); });
        File.Move(Path.Combine(game.Data, "Base.esm"), Path.Combine(game.Dir, "Base.esm"));
        slash = slash.Replace('\\', Path.DirectorySeparatorChar);
        Check(game, "--data", game.Data + slash, "--masters-dir", game.Dir + slash);
        var folders = $" --data Data --masters-dir {FixPlan.Quoted(game.Dir)}";
        Assert.Equal(["clean Mod.esm --out cleaned" + folders, "check Mod.esm" + folders], Lines(game).Skip(1));
        Assert.Contains("RESULT: OK, 0 errors, 0 warnings", Fixed(game, ""));
    }

    /// <summary>The names that an exceptions file keeps are renamed too, so the step is the author's decision, and the last check has the file.</summary>
    [Fact]
    public void A_prefix_with_an_exceptions_file_must_be_decided()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Mod.MiscItems.AddNew("Old_Item"); b.Mod.MiscItems.AddNew("Kept_Item"); });
        File.WriteAllText(Path.Combine(game.Dir, "keep.txt"), "Kept_*\n");
        Check(game, "--editorid-prefix", "M_", "--editorid-exceptions", Path.Combine(game.Dir, "keep.txt"));
        const string check = "check Mod.esm --data Data --editorid-prefix M_ --editorid-exceptions keep.txt";
        Assert.Equal(["edit Mod.esm --out Mod.esm --rename-editorids =M_ --data Data" + Yes, check], Lines(game).Skip(1));
        Assert.Contains("That includes the names your exceptions file keeps.", File.ReadAllText(Plan(game)));
        // the file's own line matches nothing now, which only a check that has the file says
        var last = Fixed(game, "");
        Assert.DoesNotContain("doesn't start with", last);
        Assert.Contains("Kept_*", last);
    }

    /// <summary>The last check looks for files where the first one did: without the option, it finds a model missing that the first one didn't.</summary>
    [Theory]
    [InlineData("--no-assets")]
    [InlineData("--ini", "mine.ini")]
    [InlineData("--language", "de")]
    public void The_last_check_has_the_options_of_the_first(string option, params string[] value)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            var list = b.Mod.FormLists.AddNew("M_List").Items;
            list.Add(Key("000900:Mod.esm").ToLink<IStarfieldMajorRecordGetter>());
            list.Add(Key("000800:Base.esm").ToLink<IStarfieldMajorRecordGetter>());   // keeps the master, whose archives count
            b.Mod.MiscItems.AddNew("M_Item").Model = new Model { File = @"Mod\Packed.nif" };
        });
        File.WriteAllText(Path.Combine(game.Dir, "mine.ini"), "[Archive]\nsResourceArchiveList2=Shared.ba2\n");
        if (value.Length > 0) File.WriteAllBytes(Path.Combine(game.Data, option == "--ini" ? "Shared.ba2" : "Base - Voices_de.ba2"), AssetsTests.Ba2("GNRL", @"meshes\mod\packed.nif"));
        Assert.DoesNotContain("packed.nif", Check(game, [option, .. value.Select(v => option == "--ini" ? Path.Combine(game.Dir, v) : v)]).Findings);
        Assert.Equal(string.Join(" ", ["check Mod.esm --data Data", option, .. value]), Lines(game)[^1]);
        Assert.Contains("RESULT: OK, 0 errors, 0 warnings", Fixed(game, ""));

        Directory.Delete(Path.Combine(game.Dir, "fixes-build"), true);
        File.Delete(Plan(game));
        Assert.Contains("packed.nif is in no loose file", Check(game).Findings);
    }

    /// <summary>clean writes nothing inside the game's folder, so a plan that is there gives another place for the new folder.</summary>
    [Fact]
    public void A_plan_in_the_game_folder_is_built_outside_it()
    {
        using var game = new Game();
        game.Mod("Starfield.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Top<MiscItem>("B_Misc"));
        string inside = Path.Combine(game.Sub("Data/Mine"), "fixes.txt"), outside = Path.Combine(CleanCommand.Documents(), "fixes-build");
        Check(game, "--data", game.Data);
        Assert.Contains("# To run it from this folder: sf-mod-check recipe fixes.txt --out fixes-build" + Environment.NewLine, File.ReadAllText(Plan(game)));
        Checked([Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--fix-plan", inside]);
        Assert.Contains($"# To run it from this folder: sf-mod-check recipe fixes.txt --out {FixPlan.Quoted(outside)}{Environment.NewLine}# The new folder is in your Documents folder, because", File.ReadAllText(inside));

        var build = Path.Combine(Path.GetDirectoryName(inside)!, "fixes-build");
        var (code, stdout, stderr) = RecipeCommandTests.Run(inside, "--out", build);
        Assert.Equal(2, code);
        Assert.StartsWith($"RESULT: REFUSED (--out {build} is inside the game's folder", stdout);   // the only line: nothing ran
        Assert.Contains($"for example \"{outside}\"", stderr);
        Assert.False(Directory.Exists(build));
        Assert.Equal(0, RecipeCommandTests.Run(inside, "--out", Path.Combine(game.Dir, "fixes-build")).Code);
        // edit does write there
        File.WriteAllText(inside, "edit ../Mod.esm --out New.esm --set-light");
        Assert.Equal(0, RecipeCommandTests.Run(inside, "--out", build).Code);
    }

    /// <summary>The built program: it says what it wrote, and never writes over a file.</summary>
    [Fact]
    public void A_plan_is_never_written_over_a_file()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Top<MiscItem>("B_Misc"));
        var first = ExeTests.RunSplit(["check", .. Arguments(game)]);
        Assert.Contains($"fix plan: 1 step for 1 of 1 finding, in {Plan(game)}", first.Stderr);
        Assert.Contains("[itm]", first.Stdout);
        File.WriteAllText(Plan(game), "mine");
        var (code, _, stderr) = ExeTests.RunSplit(["check", .. Arguments(game)]);
        Assert.Equal(2, code);
        Assert.Contains("exists already, and a plan is never written over a file. Give a new file name", stderr);
        Assert.Equal("mine", File.ReadAllText(Plan(game)));
        string? Refused(params string[] to) => CheckCli.Parse([Path.Combine(game.Data, "Mod.esm"), "--fix-plan", Path.Combine([game.Dir, .. to])], out _)?.Message;
        Assert.StartsWith("--fix-plan ", Refused("New.esm"));
        Assert.StartsWith("the folder for --fix-plan ", Refused("no", "plan.txt"));
    }

    /// <summary>What check found isn't lost when the plan can't be saved.</summary>
    [Fact]
    public void A_plan_that_cant_be_written_leaves_the_findings()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Top<MiscItem>("B_Misc"));
        Assert.Null(CheckCli.Parse(Arguments(game), out var given));
        given.Options.Plugin = given.Plugin!;
        File.WriteAllText(Plan(game), "mine");   // made after the options were read
        var r = Checker.Run(given.Options);
        Assert.Contains(r.Findings, f => f.Check == "itm");
        Assert.StartsWith("no plan was written: ", r.FixPlan);
        Assert.Equal("mine", File.ReadAllText(Plan(game)));
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("")]
    [InlineData(@"C:\My Mods\")]
    [InlineData(@"say ""go"" now\")]
    [InlineData(@"C:\Mods\My.esm")]
    [InlineData(@"a\""b")]
    public void A_word_is_quoted_as_a_line_is_read(string word) => Assert.Equal(["x", word, "y"], Recipe.Words($"x {FixPlan.Quoted(word)} y"));
}
