// `edit --fix-lists` in leveled lists, containers, the items of NPCs and the properties of scripts (0.43.0). Made-up plugins only.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class ListFix0430Tests
{
    const string Gone = "0009FF:Base.esm", GoneToo = "000900:Mod.esm";

    /// <summary>Two misc items (000804 and 000805), and what each test adds.</summary>
    static Game Mod(Action<Builder> build, PluginStyle style = PluginStyle.Full)
    {
        var game = new Game();
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(4);
            b.Mod.MiscItems.AddNew("M_One");
            b.Mod.MiscItems.AddNew("M_Two");
            build(b);
        });
        return game;
    }

    static FormLink<T> To<T>(string key) where T : class, IMajorRecordGetter => new(FormKey.Factory(key));

    static LeveledItemEntry Entry(string key, short level, float? when = null) => new()
    {
        Reference = To<IItemGetter>(key), Level = level, Count = 1, Conditions = when is { } v ? [new ConditionFloat { ComparisonValue = v, Data = new GetDeadConditionData() }] : [],
    };

    static ContainerEntry Item(string key, int count) => new() { Item = new ContainerItem { Item = To<IItemGetter>(key), Count = count } };

    static ScriptObjectProperty Object(string name, string key, short alias = -1) => new() { Name = name, Flags = ScriptProperty.Flag.Edited, Object = To<IStarfieldMajorRecordGetter>(key), Alias = alias };

    static T Read<T>(Game game, Func<IStarfieldModGetter, T> what)
    {
        using var g = new GameData(game.Data);
        g.Open("Base.esm");
        using var mod = g.OpenPlugin(New(game));
        return what(mod);
    }

    /// <summary>The links that check reports as broken in a plugin.</summary>
    static List<string> Broken(Game game, string path)
    {
        var (_, stdout, stderr) = ExeTests.RunSplit("check", path, "--data", game.Data);
        return (stdout + stderr).Split('\n').Where(l => l.Contains("which doesn't exist")).ToList();
    }

    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Broken_rows_of_a_leveled_list_go_with_their_conditions(PluginStyle style)
    {
        using var game = Mod(b => b.Mod.LeveledItems.AddNew("M_Loot").Entries = [Entry(Gone, 1, 9), Entry("000804:Mod.esm", 2, 7), Entry(GoneToo, 3), Entry("000805:Mod.esm", 4), Entry("000804:Mod.esm", 5, 8), Entry(Gone, 6)], style);
        Assert.Equal(3, Broken(game, EditListFixTests.Input(game)).Count(l => l.Contains("M_Loot")));
        var said = EditListFixTests.Ok(game, "--fix-lists");
        Assert.Contains("fixed list: LVLI M_Loot [000806:Mod.esm]: entry 1 of 6 dropped, 0009FF:Base.esm, which doesn't exist; its conditions went with it" + Environment.NewLine, said);
        Assert.Contains("fixed list: LVLI M_Loot [000806:Mod.esm]: entry 3 of 6 dropped, 000900:Mod.esm, which doesn't exist" + Environment.NewLine, said);
        Assert.Contains("fixed list: LVLI M_Loot [000806:Mod.esm]: entry 6 of 6 dropped, 0009FF:Base.esm, which doesn't exist" + Environment.NewLine, said);
        Assert.Contains("; 3 entries dropped from 1 list; ", said);
        Assert.Equal(["000804 2 7", "000805 4 ", "000804 5 8"], Read(game, m => m.LeveledItems.Single().Entries!.Select(e => $"{e.Reference.FormKey.ID:X6} {e.Level} {string.Join(",", e.Conditions!.OfType<IConditionFloatGetter>().Select(c => c.ComparisonValue))}").ToList()));
        Assert.Equal(3, Record(New(game), "M_Loot").Subrecords().Single(f => f.Sig == "LLCT").Data[0]);
        Assert.DoesNotContain(Broken(game, New(game)), l => l.Contains("M_Loot"));
    }

    [Fact]
    public void A_container_and_an_npc_keep_their_other_items()
    {
        using var game = Mod(b =>
        {
            b.Mod.Containers.AddNew("M_Box").Items = [Item("000804:Mod.esm", 2), Item(Gone, 3), Item("000805:Mod.esm", 4)];
            b.Mod.Npcs.AddNew("M_Npc").Items = [Item(GoneToo, 1), Item("000805:Mod.esm", 6)];
        });
        var said = EditListFixTests.Ok(game, "--fix-lists");
        Assert.Contains("fixed list: CONT M_Box [000806:Mod.esm]: entry 2 of 3 dropped, 0009FF:Base.esm, which doesn't exist", said);
        Assert.Contains("fixed list: NPC_ M_Npc [000807:Mod.esm]: entry 1 of 2 dropped, 000900:Mod.esm, which doesn't exist", said);
        Assert.Contains("; 2 entries dropped from 2 lists; ", said);
        static string Show(IEnumerable<IContainerEntryGetter>? items) => string.Join(" ", items!.Select(i => $"{i.Item.Item.FormKey.ID:X6}x{i.Item.Count}"));
        Assert.Equal(("000804x2 000805x4", "000805x6"), Read(game, m => (Show(m.Containers.Single().Items), Show(m.Npcs.Single().Items))));
        Assert.Equal((2u, 1u), (BitConverter.ToUInt32(Record(New(game), "M_Box").Subrecords().Single(f => f.Sig == "COCT").Data), BitConverter.ToUInt32(Record(New(game), "M_Npc").Subrecords().Single(f => f.Sig == "COCT").Data)));
    }

    [Fact]
    public void A_list_left_empty_says_so_and_a_form_list_goes_in_the_same_run()
    {
        using var game = Mod(b =>
        {
            b.Mod.LeveledItems.AddNew("M_Loot").Entries = [Entry(Gone, 1), Entry(GoneToo, 2)];
            b.Mod.FormLists.AddNew("M_List").Items.AddRange([To<IStarfieldMajorRecordGetter>(Gone), To<IStarfieldMajorRecordGetter>("000804:Mod.esm")]);
        });
        var said = EditListFixTests.Ok(game, "--fix-lists");
        Assert.Contains("entry 2 of 2 dropped, 000900:Mod.esm, which doesn't exist; the list is empty now", said);
        Assert.Contains("fixed list: FLST M_List [", said);
        Assert.Contains("; 3 entries dropped from 2 lists; ", said);
        Assert.Equal((0, 1), Read(game, m => (m.LeveledItems.Single().Entries?.Count ?? 0, m.FormLists.Single().Items.Count)));
    }

    /// <summary>A script goes by the places in its lists, so a broken entry becomes none there, with no alias.</summary>
    [Fact]
    public void A_broken_entry_of_a_script_becomes_none_and_keeps_its_place()
    {
        using var game = Mod(b => b.Mod.MiscItems.First().VirtualMachineAdapter = new VirtualMachineAdapter
        {
            Scripts =
            {
                new ScriptEntry
                {
                    Name = "M:Script", Properties =
                    {
                        new ScriptObjectListProperty { Name = "Many", Flags = ScriptProperty.Flag.Edited, Objects = { Object("", "000804:Mod.esm"), Object("", Gone), Object("", "000805:Mod.esm") } },
                        Object("One", GoneToo, 3),
                        Object("Kept", "000805:Mod.esm"),
                        new ScriptStructListProperty { Name = "Rows", Flags = ScriptProperty.Flag.Edited, Structs = { new ScriptEntryStructs { Members = { Object("Here", "000804:Mod.esm") } }, new ScriptEntryStructs { Members = { Object("Here", Gone) } } } },
                    },
                },
            },
        });
        var said = EditListFixTests.Ok(game, "--fix-lists");
        Assert.Contains("fixed script: MISC M_One [000804:Mod.esm]: script M:Script, property Many, entry 2 of 3: 0009FF:Base.esm, which doesn't exist, is none now", said);
        Assert.Contains("fixed script: MISC M_One [000804:Mod.esm]: script M:Script, property One: 000900:Mod.esm, which doesn't exist, is none now", said);
        Assert.Contains("fixed script: MISC M_One [000804:Mod.esm]: script M:Script, property Rows[1].Here: 0009FF:Base.esm, which doesn't exist, is none now", said);
        Assert.Contains("RESULT: KEPT (3 proofs passed; New.esm; 3 script entries none now in 1 record; ", said);
        var now = Read(game, m => m.MiscItems.First().VirtualMachineAdapter!.Scripts[0].Properties.Select(Show).ToList());
        Assert.Equal(["Many 804/-1 0/-1 805/-1", "One 0/-1", "Kept 805/-1", "Rows 804/-1 0/-1"], now);
        static string Show(IScriptPropertyGetter p) => p.Name + string.Concat((p switch
        {
            IScriptObjectListPropertyGetter l => l.Objects,
            IScriptStructListPropertyGetter s => s.Structs.SelectMany(x => x.Members).Cast<IScriptObjectPropertyGetter>(),
            _ => [(IScriptObjectPropertyGetter)p],
        }).Select(o => $" {o.Object.FormKey.ID:X}/{o.Alias}"));
        Assert.Empty(Broken(game, New(game)));
    }

    [Fact]
    public void The_json_report_names_the_type_the_place_and_the_property()
    {
        Assert.Contains("takes broken entries out of " + ListFix.What, EditCommand.Spec.Help);
        using var game = Mod(b =>
        {
            b.Mod.Containers.AddNew("M_Box").Items = [Item("000804:Mod.esm", 2), Item(Gone, 3)];
            b.Mod.MiscItems.First().VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { new ScriptEntry { Name = "S", Properties = { Object("One", Gone) } } } };
        });
        var (code, stdout, stderr) = EditListFixTests.Edit(game, "--fix-lists", "--json");
        Assert.True(code == 0, stdout + stderr);
        var edits = JsonDocument.Parse(stdout).RootElement.GetProperty("edits").EnumerateArray().Select(e => $"{e.GetProperty("edit")} {e.GetProperty("type")} {e.GetProperty("editorId")} {e.GetProperty("entry")} {e.GetProperty("oldTarget")} {(e.TryGetProperty("property", out var p) ? p : "-")}").Order().ToList();
        Assert.Equal(["fix-lists CONT M_Box 2 0009FF:Base.esm -", "fix-lists MISC M_One  0009FF:Base.esm script S, property One"], edits);
    }

    /// <summary>A struct that is no list, in a script.</summary>
    [Fact]
    public void A_broken_entry_in_a_struct_becomes_none()
    {
        using var game = Mod(b => Scripted(b, new ScriptStructProperty { Name = "Pair", Flags = ScriptProperty.Flag.Edited, Members = { new ScriptEntry { Name = "", Properties = { Object("In", Gone) } } } }));
        Assert.Contains("property Pair.In: 0009FF:Base.esm, which doesn't exist, is none now", EditListFixTests.Ok(game, "--fix-lists"));
        Assert.Empty(Broken(game, New(game)));
    }

    static void Scripted(Builder b, params ScriptProperty[] properties) =>
        b.Mod.MiscItems.First().VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { new ScriptEntry { Name = "S", Properties = [.. properties] } } };

    /// <summary>Two whole numbers of the script have the same bytes as the broken entry, so which of them to change isn't known.</summary>
    [Fact]
    public void Script_data_where_the_entry_cant_be_told_from_numbers_is_refused()
    {
        using var game = Mod(b => Scripted(b, Object("One", Gone), new ScriptIntListProperty { Name = "Numbers", Data = [unchecked((int)0xFFFF0000), 0x9FF] }));
        var (code, stdout, stderr) = EditListFixTests.Edit(game, "--fix-lists");
        Assert.True(code == 2, stdout);
        Assert.Contains("MISC M_One [000804:Mod.esm]'s script data has a broken entry in a form that can't be changed yet.", stderr);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>An override that gets fewer rows than its master's is what was asked for, so the gap proof lets it pass.</summary>
    [Fact]
    public void An_overrides_list_may_get_shorter_than_its_masters()
    {
        using var game = new Game();
        game.Mod("First.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            b.Mod.LeveledItems.AddNew("F_Loot").Entries = [Entry("000801:First.esm", 1, 1), Entry("000801:First.esm", 2, 2)];
        });
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.LeveledItems.Add(new LeveledItem(FormKey.Factory("000802:First.esm"), StarfieldRelease.Starfield)
        {
            EditorID = "F_Loot", Entries = [Entry("000801:First.esm", 1, 1), Entry("000900:Mod.esm", 2, 2)],
        }), ["First.esm"]);
        Assert.Contains("; 1 entry dropped from 1 list; ", EditListFixTests.Ok(game, "--fix-lists"));
    }

    [Theory]
    [InlineData("entry", "LVLI M_Loot [000806:Mod.esm] differs in more than its ")]
    [InlineData("count", "LVLI M_Loot [000806:Mod.esm] differs in more than its ")]
    [InlineData("flags", "LVLI M_Loot [000806:Mod.esm]'s record header changed")]
    [InlineData("script", "MISC M_One [000804:Mod.esm] differs in more than its ")]
    public void The_diff_proof_catches_a_wrong_repair(string what, string why)
    {
        using var game = Mod(b =>
        {
            Scripted(b, Object("One", Gone), Object("Two", "000805:Mod.esm"));
            b.Mod.LeveledItems.AddNew("M_Loot").Entries = [Entry(Gone, 1), Entry("000804:Mod.esm", 2), Entry("000805:Mod.esm", 3)];
        });
        EditProof.CorruptForTest = bytes =>
        {
            int Of(byte[] what, int from) => from + bytes.AsSpan(from).IndexOf(what);
            int list = Of([.. "M_Loot"u8], 0), script = Of([.. "VMAD"u8], Of([.. "M_One"u8], 0));
            switch (what)
            {
                case "entry": CopyCommandTests.Id(0x01000801).CopyTo(bytes, Of(CopyCommandTests.Id(0x01000804), list)); break;
                case "count": bytes[Of([.. "LLCT"u8], list) + 6]++; break;
                case "flags": bytes[list - 6 - 24 + 9] |= 1; break;
                default: CopyCommandTests.Id(0x01000801).CopyTo(bytes, Of(CopyCommandTests.Id(0x01000805), script)); break;
            }
            return bytes;
        };
        try
        {
            var (code, stdout, stderr) = EditListFixTests.Edit(game, "--fix-lists");
            Assert.True(code == 1, stdout + stderr);
            Assert.Contains("proof diff: FAILED: " + why, stdout);
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>The repair itself is read again too, by another reader than the one that made it.</summary>
    [Theory]
    [InlineData("LVLO", "LVLI M_Loot [000806:Mod.esm] doesn't have just the entries that exist")]
    [InlineData("COCT", "CONT M_Box [000807:Mod.esm] counts another number of entries than it has")]
    [InlineData("LVLF", "LVLI M_Loot [000806:Mod.esm] reads otherwise in Flags")]
    public void The_diff_proof_reads_the_repair_again(string field, string why)
    {
        using var game = Mod(b =>
        {
            var loot = b.Mod.LeveledItems.AddNew("M_Loot");
            (loot.Entries, loot.Flags) = ([Entry(Gone, 1), Entry("000804:Mod.esm", 2), Entry("000805:Mod.esm", 3)], (LeveledItem.Flag)1);
            b.Mod.Containers.AddNew("M_Box").Items = [Item(Gone, 3), Item("000805:Mod.esm", 4)];
        });
        ListFix.CorruptForTest = fields => fields.Select(f => f.Type == field ? (f.Type, [(byte)(f.Data[0] + 2), .. f.Data[1..]]) : f).ToList();
        try
        {
            var (code, stdout, stderr) = EditListFixTests.Edit(game, "--fix-lists");
            Assert.True(code == 1, stdout + stderr);
            Assert.True(stdout.Contains("proof diff: FAILED: " + why), stdout);
            Assert.False(File.Exists(New(game)));
        }
        finally { ListFix.CorruptForTest = null; }
    }

    /// <summary>The four other leveled lists.</summary>
    [Fact]
    public void Every_kind_of_leveled_list_is_repaired()
    {
        using var game = Mod(b =>
        {
            var npcs = b.Mod.LeveledNpcs.AddNew("M_Npcs");
            npcs.Entries = [new() { Count = 1 }];
            npcs.Entries[0].Reference.SetTo(FormKey.Factory(Gone));
            var bases = b.Mod.LeveledBaseForms.AddNew("M_Bases");
            bases.Entries = [new() { Count = 1 }];
            bases.Entries[0].Reference.SetTo(FormKey.Factory(Gone));
            var packs = b.Mod.LeveledPackIns.AddNew("M_Packs");
            packs.Entries = [new() { Count = 1 }];
            packs.Entries[0].Reference.SetTo(FormKey.Factory(Gone));
            var cells = b.Mod.LeveledSpaceCells.AddNew("M_Cells");
            cells.Entries = [new() { Count = 1 }];
            cells.Entries[0].Reference.SetTo(FormKey.Factory(Gone));
        });
        var said = EditListFixTests.Ok(game, "--fix-lists");
        foreach (var list in new[] { "LVLN M_Npcs", "LVLB M_Bases", "LVLP M_Packs", "LVSC M_Cells" }) Assert.Contains($"fixed list: {list} [", said);
        Assert.Contains("; 4 entries dropped from 4 lists; ", said);
        Assert.Empty(Broken(game, New(game)));
    }

    /// <summary>A list that the plugin stores in another way than Mutagen writes it can't be changed, and the reason is the one of --remove-row.</summary>
    [Fact]
    public void A_list_whose_row_cant_go_is_refused()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            b.Mod.Containers.AddNew("M_Box").Items = [Item(Gone, 1), Item("000801:Base.esm", 2)];
        }, null, ("M_Box", "COCT", _ => [2, 0, 0, 0, 0]));   // a byte more than the count has
        var (code, stdout, stderr) = EditListFixTests.Edit(game, "--fix-lists");
        Assert.True(code == 2, stdout);
        Assert.True(stderr.Contains("CONT M_Box [000804:Mod.esm]: entry 1 of Items can't be repaired: the plugin stores it in another way than Mutagen writes it."), stdout + stderr);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>A quest's fragment script and the scripts on its aliases have properties too.</summary>
    [Fact]
    public void The_other_scripts_of_a_quest_are_repaired_too()
    {
        using var game = Mod(b =>
        {
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.Aliases = [new QuestReferenceAlias { ID = 3, Name = "One" }];
            quest.VirtualMachineAdapter = new()
            {
                Script = new() { Name = "QF_M", Properties = { Object("InFragments", Gone) } },
                Aliases = [new QuestFragmentAlias { Property = new() { Object = quest.ToLink<IStarfieldMajorRecordGetter>(), Alias = 3 }, Version = 6, ObjectFormat = 2, Scripts = [new() { Name = "M:OnAlias", Properties = { Object("OnAlias", GoneToo) } }] }],
            };
        });
        var said = EditListFixTests.Ok(game, "--fix-lists");
        Assert.Contains("script QF_M, property InFragments: 0009FF:Base.esm, which doesn't exist, is none now", said);
        Assert.Contains("script M:OnAlias, property OnAlias: 000900:Mod.esm, which doesn't exist, is none now", said);
        Assert.Empty(Broken(game, New(game)));
    }

    /// <summary>A new text of the same record, in the same run, stays beside the repair.</summary>
    [Fact]
    public void Another_edit_of_the_record_goes_with_it()
    {
        using var game = Mod(b => b.Mod.Messages.Add(new Message(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield)
        {
            EditorID = "M_Text", Description = "Old", VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { new ScriptEntry { Name = "S", Properties = { Object("One", Gone) } } } },
        }));
        EditListFixTests.Ok(game, "--fix-lists", "--set-text", "M_Text", "--text", "New");
        Assert.Equal(("New", true), Read(game, m => (m.Messages.Single().Description.String!, ((IScriptObjectPropertyGetter)m.Messages.Single().VirtualMachineAdapter!.Scripts[0].Properties[0]).Object.IsNull)));
    }
}
