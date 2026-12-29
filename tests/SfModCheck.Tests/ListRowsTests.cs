// 0.42.0: `edit --add-row`, `--remove-row`, `--move-row` and `--clear` (ListRows.cs). The options were first run on 19,609 lists of real mods; the made-up
// records here have the shapes that those lists have. The results are read as raw fields, which is not how the options find them.
using System.Buffers.Binary;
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

public class ListRowsTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");
    static string Ok(Game game, params string[] args) => EditListFixTests.Ok(game, args);

    /// <summary>A run that is refused writes nothing. Returns what it says.</summary>
    static string No(Game game, params string[] args)
    {
        var (code, stdout, stderr) = EditListFixTests.Edit(game, args);
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED"), stdout + stderr);
        Assert.False(File.Exists(New(game)));
        return stderr;
    }

    static string[] In(string type, string record, params string[] rest) => ["--type", type, "--where", $"EditorID = {record}", .. rest];

    /// <summary>One record of each kind of list that the options treat in a way of its own, and two misc items (000802 and 000803) and a keyword to name.</summary>
    static Game Mod(PluginStyle style = PluginStyle.Full, Action<Builder>? also = null)
    {
        var game = new Game();
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(2);
            var (iron, lead) = (b.Mod.MiscItems.AddNew("M_Iron"), b.Mod.MiscItems.AddNew("M_Lead"));
            (iron.Name, iron.Keywords, iron.Model) = ("Iron", [.. b.Mod.Keywords.Select(k => k.ToLink<IKeywordGetter>())], new() { File = "MyMod\\Iron.nif" });
            iron.Destructible = new() { Data = new() { Health = 10, DESTCount = 2 }, Stages = [Stage(80), Stage(40)] };
            var recipe = b.Mod.ConstructibleObjects.AddNew("M_Recipe");
            recipe.ConstructableComponents = [.. new[] { (iron, 1u), (lead, 5u), (lead, 5u), (iron, 9u) }.Select(r => new ConstructibleObjectComponent { Component = r.Item1.ToLink<IItemGetter>(), RequiredCount = r.Item2 })];
            recipe.CreatedObject = iron.ToNullableLink<IConstructibleObjectTargetGetter>();
            recipe.Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() });
            b.Mod.ConstructibleObjects.AddNew("M_Bare").Description = "Words";
            also?.Invoke(b);
        });
        return game;
    }

    static DestructionStage Stage(byte health) => new() { HealthPercent = health };

    static List<(string Sig, byte[] Data)> Fields(string path, string record, params string[] sigs) => Record(path, record).Subrecords().Where(s => sigs.Length == 0 || sigs.Contains(s.Sig)).ToList();
    static string Hex(string path, string record, params string[] sigs) => string.Join(" ", Fields(path, record, sigs).Select(s => $"{s.Sig}:{Convert.ToHexString(s.Data)}"));

    static string Parts(string path, string record = "M_Recipe") => string.Join(" ", Fields(path, record, "FVPA").SelectMany(s => s.Data.Chunk(12)).Select(c =>
        $"{BinaryPrimitives.ReadUInt32LittleEndian(c) & 0xFFF:X}:{BinaryPrimitives.ReadUInt32LittleEndian(c.AsSpan(4))}"));

    /// <summary>The new file has the input's records, and only this one is another.</summary>
    static void OnlyIn(Game game, string record) =>
        Assert.Equal([record], Records(Input(game)).Zip(Records(New(game))).Where(p => p.First.FormId != p.Second.FormId || !p.First.Bytes.AsSpan().SequenceEqual(p.Second.Bytes)).Select(p => PatchLinksTests.Edid(p.First)));

    // ---- rows

    [Theory]
    [InlineData("--remove-row", "ConstructableComponents[1]", "802:1 803:5 802:9", "ConstructableComponents[1]: row 1 taken out, 3 left: ConstructibleObjectComponent{Component=000803:Mod.esm, RequiredCount=5")]
    [InlineData("--remove-row", "ConstructableComponents[last]", "802:1 803:5 803:5", "ConstructableComponents[last]: row 3 taken out, 3 left: ")]
    [InlineData("--remove-row", "ConstructableComponents[RequiredCount=1]", "803:5 803:5 802:9", "ConstructableComponents[RequiredCount=1]: row 0 taken out, 3 left: ")]
    [InlineData("--add-row", "ConstructableComponents", "802:1 803:5 803:5 802:9 0:0", "ConstructableComponents: row 4 added, empty: ConstructibleObjectComponent{Component=Null")]
    [InlineData("--add-row", "ConstructableComponents=[1]", "802:1 803:5 803:5 802:9 803:5", "ConstructableComponents: row 4 added, a copy of row 1: ConstructibleObjectComponent{Component=000803:Mod.esm")]
    [InlineData("--add-row", "ConstructableComponents = [last]", "802:1 803:5 803:5 802:9 802:9", "ConstructableComponents: row 4 added, a copy of row 3: ")]
    [InlineData("--add-row", "ConstructableComponents=[RequiredCount=1]", "802:1 803:5 803:5 802:9 802:1", "ConstructableComponents: row 4 added, a copy of row 0: ")]
    [InlineData("--move-row", "ConstructableComponents[3]=0", "802:9 802:1 803:5 803:5", "ConstructableComponents[3]: row 3 is row 0 now: ConstructibleObjectComponent{Component=000802:Mod.esm")]
    [InlineData("--move-row", "ConstructableComponents[0]=2", "803:5 803:5 802:1 802:9", "ConstructableComponents[0]: row 0 is row 2 now: ")]
    [InlineData("--move-row", "ConstructableComponents[1]=last", "802:1 803:5 802:9 803:5", "ConstructableComponents[1]: row 1 is row 3 now: ")]
    public void A_row_comes_goes_or_moves(string option, string text, string now, string said)
    {
        foreach (var style in new[] { PluginStyle.Full, PluginStyle.Medium, PluginStyle.Light })
        {
            using var game = Mod(style);
            var stdout = Ok(game, In("COBJ", "M_Recipe", option, text));
            Assert.Equal(now, Parts(New(game)));
            Assert.Contains($"[000804:Mod.esm]: {said}", stdout);
            OnlyIn(game, "M_Recipe");
            Assert.Equal(Fields(Input(game), "M_Recipe").Where(s => s.Sig != "FVPA"), Fields(New(game), "M_Recipe").Where(s => s.Sig != "FVPA"), (a, b) => a.Sig == b.Sig && a.Data.AsSpan().SequenceEqual(b.Data));
        }
    }

    /// <summary>The examples of the help: a row that was just added is set in the same run, and each option sees the list as the ones before it left it.</summary>
    [Fact]
    public void Options_work_on_the_rows_as_they_are_by_then()
    {
        using var game = Mod();
        Ok(game, In("COBJ", "M_Recipe", "--add-row", "ConstructableComponents=[0]", "--set", "ConstructableComponents[last].Component=M_Lead", "--set", "ConstructableComponents[last].RequiredCount=7",
            "--remove-row", "ConstructableComponents[1]", "--remove-row", "ConstructableComponents[1]", "--move-row", "ConstructableComponents[last]=0"));
        Assert.Equal("803:7 802:1 802:9", Parts(New(game)));
        using var other = Mod();
        Ok(other, In("COBJ", "M_Recipe", "--set", "AmountProduced=3", "--remove-row", "ConstructableComponents[0]", "--set", "Description=New"));
        Assert.Equal(("803:5 803:5 802:9", "DESC:4E657700 NNAM:0300"), (Parts(New(other)), Hex(New(other), "M_Recipe", "DESC", "NNAM")));
    }

    /// <summary>A row goes by the record that it names, which is given by its EditorID or its FormKey.</summary>
    [Theory]
    [InlineData("M_Lead")]
    [InlineData("000803:Mod.esm")]
    public void A_row_is_found_by_the_record_that_it_names(string lead)
    {
        using var game = Mod();
        Ok(game, In("COBJ", "M_Recipe", "--remove-row", "ConstructableComponents[2]", "--add-row", $"ConstructableComponents=[Component={lead}]", "--remove-row", "ConstructableComponents[1]", "--move-row", $"ConstructableComponents[Component={lead}]=0"));
        Assert.Equal("803:5 802:1 802:9", Parts(New(game)));
    }

    /// <summary>Also a row that names a record that isn't there, which is a reason to take it out.</summary>
    [Fact]
    public void A_row_that_names_a_missing_record_can_go()
    {
        using var game = Mod(also: b => b.Mod.LeveledItems.AddNew("M_Loot").Entries = [.. new[] { "000802:Mod.esm", "000900:Base.esm" }.Select(k => new LeveledItemEntry { Level = 1, Count = 1, Reference = new FormLink<IItemGetter>(FormKey.Factory(k)) })]);
        Assert.Contains("row 1 taken out, 1 left", Ok(game, In("LVLI", "M_Loot", "--remove-row", "Entries[Reference=000900:Base.esm]")));
    }

    /// <summary>A record without the list gets it, and one whose last row goes has no list any more, as in the game's files.</summary>
    [Fact]
    public void A_list_comes_with_its_first_row_and_goes_with_its_last()
    {
        using var game = Mod();
        Ok(game, In("COBJ", "M_Bare", "--add-row", "ConstructableComponents", "--set", "ConstructableComponents[0].Component=M_Lead", "--set", "ConstructableComponents[0].RequiredCount=2"));
        Assert.Equal("803:2", Parts(New(game), "M_Bare"));
        using var keys = Mod();
        Ok(keys, In("MISC", "M_Iron", "--remove-row", "Keywords[1]"));
        Assert.Equal("KSIZ:01000000 KWDA:00080001", Hex(New(keys), "M_Iron", "KSIZ", "KWDA"));
        File.Delete(New(keys));
        Ok(keys, In("MISC", "M_Iron", "--remove-row", "Keywords[0]", "--remove-row", "Keywords[0]"));
        Assert.Equal("", Hex(New(keys), "M_Iron", "KSIZ", "KWDA"));
    }

    [Fact]
    public void An_empty_link_takes_a_record()
    {
        using var game = Mod();
        Assert.Contains("Keywords: row 0 added, empty: Null", Ok(game, In("MISC", "M_Lead", "--add-row", "Keywords", "--set", "Keywords[0]=B_Keyword")));
        Assert.Equal("KSIZ:01000000 KWDA:01080000", Hex(New(game), "M_Lead", "KSIZ", "KWDA"));
    }

    /// <summary>A list that every record of the game's files has stays, with no rows in it.</summary>
    [Theory]
    [InlineData("--remove-row", "Items[0]")]
    [InlineData("--clear", "Items")]
    public void A_list_that_is_always_there_stays_empty(string option, string text)
    {
        using var game = Mod(also: b => b.Mod.Outfits.AddNew("M_Outfit").Items = [new FormLink<IOutfitTargetGetter>(FormKey.Factory("000900:Base.esm"))]);
        Ok(game, In("OTFT", "M_Outfit", option, text));
        Assert.Equal("INAM:", Hex(New(game), "M_Outfit", "INAM"));
    }

    /// <summary>What can be left out of a record: a value that is optional, but not a list that the game's files always have, in a part of a record too.</summary>
    [Fact]
    public void What_can_go_is_known()
    {
        static bool CanGo(object at, string field) => ListRows.CanGo("QUST", new(at, at.GetType().GetProperty(field)!));
        Assert.True(CanGo(Of("REFR"), "FactionRank"));
        Assert.False(CanGo(Of("REFR"), "Position"));
        Assert.False(CanGo(Of("QUST"), "Aliases"));
        Assert.True(CanGo(Of("MISC"), "Keywords"));
        Assert.False(CanGo(new SnapTemplateBehaviorItem(), "Conditions"));
    }

    static IMajorRecord Of(string sig) => (IMajorRecord)System.Activator.CreateInstance(FindWhere.Types.Value[sig].Class, FormKey.Factory("000800:Mod.esm"), StarfieldRelease.Starfield)!;

    /// <summary>A list inside a row of another one, a condition, and a script's properties.</summary>
    [Fact]
    public void Rows_of_a_list_in_a_row_change()
    {
        using var game = Mod(also: b =>
        {
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.VirtualMachineAdapter = new() { Scripts = [new() { Name = "MyMod:One", Properties = [new ScriptIntProperty { Name = "A", Data = 1 }, new ScriptIntProperty { Name = "B", Data = 2 }] }] };
        });
        Ok(game, In("QUST", "M_Quest", "--add-row", "VirtualMachineAdapter.Scripts[0].Properties=[Name=A]", "--set", "VirtualMachineAdapter.Scripts[Name=MyMod:One].Properties[last].Name=C", "--remove-row", "VirtualMachineAdapter.Scripts[0].Properties[Name=B]"));
        using var g = new GameData(game.Data);
        g.Open("Base.esm");
        using (var mod = g.OpenPlugin(New(game)))
            Assert.Equal(["A 1", "C 1"], mod.Quests.Single().VirtualMachineAdapter!.Scripts.Single().Properties.Cast<IScriptIntPropertyGetter>().Select(p => $"{p.Name} {p.Data}"));
    }

    /// <summary>An empty condition has function 0 and compares it with 0, and --set gives it its parts.</summary>
    [Fact]
    public void A_condition_comes_and_goes()
    {
        using var game = Mod();
        Assert.Contains("Conditions: row 1 added, empty: GetWantBlocking", Ok(game, In("COBJ", "M_Recipe", "--add-row", "Conditions")));
        var rows = Fields(New(game), "M_Recipe", "CTDA");
        Assert.Equal((2, new string('0', 56) + "FFFFFFFF"), (rows.Count, Convert.ToHexString(rows[1].Data)));   // Third is -1, as in the game's conditions that don't use it
        File.Delete(New(game));
        Assert.Contains("row 0 taken out, 1 left: GetDead", Ok(game, In("COBJ", "M_Recipe", "--add-row", "Conditions", "--set", "Conditions[last].Function=GetIsID", "--set", "Conditions[last].First=M_Lead", "--set", "Conditions[last].Value=1", "--remove-row", "Conditions[0]")));
        var one = Fields(New(game), "M_Recipe", "CTDA").Single().Data;
        Assert.Equal((1f, (ushort)Condition.Function.GetIsID, Record(New(game), "M_Lead").FormId), (BitConverter.ToSingle(one, 4), BitConverter.ToUInt16(one, 8), BitConverter.ToUInt32(one, 12)));
    }

    // ---- numbers that go with the rows

    static Game Loot(int rows, string type = "LVLI") => Mod(also: b =>
    {
        var lead = b.Mod.MiscItems.Last();
        if (type == "LVLI") b.Mod.LeveledItems.AddNew("M_Loot").Entries = [.. Enumerable.Range(1, rows).Select(n => new LeveledItemEntry { Level = (short)n, Count = 1, Reference = lead.ToLink<IItemGetter>() })];
    });

    /// <summary>A leveled list has the number of its rows in one byte. No list of the game or of a real mod is that long (the longest has 137 rows), so the list is made up.</summary>
    [Fact]
    public void A_leveled_list_takes_255_rows_and_no_more()
    {
        using var game = Loot(254);
        Ok(game, In("LVLI", "M_Loot", "--add-row", "Entries=[0]"));
        Assert.Equal((255, "FF"), (Fields(New(game), "M_Loot", "LVLO").Count, Convert.ToHexString(Fields(New(game), "M_Loot", "LLCT").Single().Data)));
        File.Delete(New(game));
        foreach (var row in new[] { "Entries", "Entries=[0]" })
        {
            var why = No(game, In("LVLI", "M_Loot", "--add-row", "Entries=[last]", "--add-row", row));
            Assert.Contains("LVLI M_Loot [000806:Mod.esm]: --add-row can't change Entries: it has 255 rows, and the plugin stores their number in one byte, which holds no higher number.", why);
            Assert.Contains("Put the new entry in a second leveled list, and name that list in a row of this one.", why);
        }
    }

    [Theory]
    [InlineData("LVLI", "Entries", 255)]
    [InlineData("LVLN", "Entries", 255)]
    [InlineData("LVLB", "Entries", 255)]
    [InlineData("LVLP", "Entries", 255)]
    [InlineData("LVSC", "Entries", 255)]
    [InlineData("LVLI", "Components", int.MaxValue)]
    [InlineData("AVMD", "Entries", int.MaxValue)]
    public void The_lists_with_their_number_of_rows_in_one_byte_are_known(string sig, string field, int most)
    {
        var rec = Of(sig);
        Assert.Equal(most, Numbers.Most(sig, new(rec, rec.GetType().GetProperty(field)!)));
    }

    /// <summary>What a destructible object says of its number of stages changes with them.</summary>
    [Theory]
    [InlineData("--add-row", "Destructible.Stages=[1]", 3)]
    [InlineData("--remove-row", "Destructible.Stages[0]", 1)]
    public void The_number_of_stages_follows(string option, string text, byte count)
    {
        using var game = Mod();
        Ok(game, In("MISC", "M_Iron", option, text));
        Assert.Equal(count, Fields(New(game), "M_Iron", "DEST").Single().Data[4]);
        Assert.Equal(count, Fields(New(game), "M_Iron", "DSTD").Count);
    }

    [Fact]
    public void Stages_have_their_number_in_one_byte_too()
    {
        using var game = Mod(also: b => b.Mod.MiscItems.First().Destructible!.Stages.AddRange(Enumerable.Range(0, 253).Select(_ => Stage(1))));
        Assert.Contains("Take a row out first with --remove-row.", No(game, In("MISC", "M_Iron", "--add-row", "Destructible.Stages=[0]")));
    }

    /// <summary>A form list's conditions name their entry by its number.</summary>
    [Theory]
    [InlineData("--remove-row", "Items[0]", "2:0 3:2")]
    [InlineData("--remove-row", "Items[1]", "3:2")]
    [InlineData("--remove-row", "Items[2]", "2:1 3:2")]
    [InlineData("--move-row", "Items[0]=2", "2:0 3:3")]
    [InlineData("--move-row", "Items[3]=1", "2:2 3:1")]
    [InlineData("--move-row", "Items[1]=2", "2:2 3:3")]
    [InlineData("--add-row", "Items=[1]", "2:1 3:3")]
    [InlineData("--remove-row", "ConditionalEntries[0]", "3:3")]
    public void The_conditions_of_a_form_list_stay_with_their_entries(string option, string text, string places)
    {
        using var game = Mod(also: b =>
        {
            var list = b.Mod.FormLists.AddNew("M_List");
            foreach (var n in new[] { 0x802u, 0x803u, 0x801u, 0x800u }) list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(new FormKey(b.Mod.ModKey, n)));
            foreach (var (at, value) in new[] { (1u, 2f), (3u, 3f) })
                list.ConditionalEntries.Add(new() { Index = at, Conditions = [new ConditionFloat { ComparisonValue = value, Data = new GetDeadConditionData() }] });
        });
        Ok(game, In("FLST", "M_List", option, text));
        var its = Fields(New(game), "M_List", "INAM", "CTDA").Chunk(2).Select(c => $"{BitConverter.ToSingle(c.Single(s => s.Sig == "CTDA").Data, 4)}:{BitConverter.ToUInt32(c.Single(s => s.Sig == "INAM").Data)}");
        Assert.Equal(places, string.Join(" ", its));
    }

    static Game Scene() => Mod(also: b =>
    {
        var quest = b.Mod.Quests.AddNew("M_Quest");
        quest.Aliases = [new QuestReferenceAlias { ID = 4, Name = "One" }, new QuestReferenceAlias { ID = 7, Name = "Two" }];
        ScenePhase Phase(string name) => new() { Name = name };
        quest.Scenes.Add(new Scene(b.Mod) { EditorID = "M_Scene", Quest = new FormLinkNullable<IQuestGetter>(quest.FormKey), Phases = [Phase("A"), Phase("B"), Phase("C")], Actions = [new TimerSceneAction { Index = 1, StartPhase = 0, EndPhase = 1 }] });
    });

    /// <summary>An action names its phases by their numbers. Which one it belongs in when one goes or moves is a choice, so that is refused.</summary>
    [Fact]
    public void A_phase_that_an_action_names_stays_where_it_is()
    {
        using var game = Scene();
        foreach (var (option, text) in new[] { ("--remove-row", "Phases[1]"), ("--move-row", "Phases[2]=0") })
        {
            var why = No(game, In("SCEN", "M_Scene", option, text));
            Assert.Contains(": an action of the scene names phase 1 by its number, and that would be another phase or none then.", why);
            Assert.Contains("Change the phases in the Creation Kit.", why);
        }
        Assert.Contains("Actions[0]: row 0 taken out, 0 left", Ok(game, In("SCEN", "M_Scene", "--remove-row", "Actions[0]")));
        File.Delete(New(game));
        Assert.Contains("Phases[2]: row 2 taken out, 2 left", Ok(game, In("SCEN", "M_Scene", "--remove-row", "Phases[2]")));
    }

    [Fact]
    public void A_copied_row_with_an_id_of_its_own_is_named()
    {
        using var face = Mod(also: b => b.Mod.Npcs.AddNew("M_Npc").FaceDialPositions.Add(new() { Index = 51, Position = 0.5f }));
        Assert.Contains(". Its Index is 51, as in row 0: give it another one with --set", Ok(face, In("NPC_", "M_Npc", "--add-row", "FaceDialPositions=[0]")));
        using var game = Scene();
        Assert.Contains("Aliases: row 2 added, a copy of row 0: ", Ok(game, In("QUST", "M_Quest", "--add-row", "Aliases=[0]", "--set", "Aliases[last].ID=9")));
        File.Delete(New(game));
        Assert.Contains(". Its ID is 7, as in row 1: give it another one with --set", Ok(game, In("QUST", "M_Quest", "--add-row", "Aliases=[1]")));
        File.Delete(New(game));
        Assert.DoesNotContain("give it another one", Ok(game, In("COBJ", "M_Recipe", "--add-row", "ConstructableComponents=[1]")));
    }

    // ---- numbers that name or count the rows of a list. The shapes are the ones of the game's own records and of real mods.

    static T Read<T>(Game game, string record) where T : class, IMajorRecordGetter
    {
        using var set = DataFolder.MastersFor(game.Data);
        set.Open("Base.esm");
        return StarfieldMod.CreateFromBinary(new ModPath(ModKey.FromFileName("Mod.esm"), New(game)), StarfieldRelease.Starfield, set.ReadParams()).EnumerateMajorRecords<T>().Single(r => r.EditorID == record);
    }

    /// <summary>A stage has its place as its Index, and the object says how many stages there are.</summary>
    [Theory]
    [InlineData("0:90 1:60 2:30", "--remove-row", "Destructible.Stages[0]", "0:60 1:30 of 2")]
    [InlineData("0:90 1:60 2:30", "--move-row", "Destructible.Stages[2]=0", "0:30 1:90 2:60 of 3")]
    [InlineData("0:90 1:60 2:30", "--add-row", "Destructible.Stages=[0]", "0:90 1:60 2:30 3:90 of 4")]
    [InlineData("0:90 1:60 2:30", "--add-row", "Destructible.Stages", "0:90 1:60 2:30 3:0 of 4")]
    [InlineData("0:90 5:60 2:30", "--remove-row", "Destructible.Stages[0]", "5:60 1:30 of 2")]   // one that isn't its place keeps it
    [InlineData("0:90 1:60 2:30", "--clear", "Destructible.Stages", " of 0")]
    public void The_stages_of_a_destructible_object_have_their_places(string stages, string option, string text, string now)
    {
        using var game = Mod(also: b => b.Mod.MiscItems.First().Destructible!.Stages.SetTo(stages.Split(' ').Select(s => s.Split(':')).Select(s => new DestructionStage { Index = byte.Parse(s[0]), HealthPercent = byte.Parse(s[1]) })));
        Ok(game, In("MISC", "M_Iron", option, text));
        var d = Read<IMiscItemGetter>(game, "M_Iron").Destructible!;
        Assert.Equal(now, $"{string.Join(" ", d.Stages.Select(s => $"{s.Index}:{s.HealthPercent}"))} of {d.Data!.DESTCount}");
    }

    /// <summary>A record that had no destructible data gets it with its first stage, in both orders of the options.</summary>
    [Fact]
    public void A_first_stage_is_counted()
    {
        using var game = Mod();
        foreach (var args in new string[][] { ["--add-row", "Destructible.Stages"], ["--add-row", "Destructible.Stages", "--set", "Destructible.Data.Health=10"], ["--set", "Destructible.Data.Health=10", "--add-row", "Destructible.Stages"] })
        {
            Ok(game, In("MISC", "M_Lead", args));
            var d = Read<IMiscItemGetter>(game, "M_Lead").Destructible!;
            Assert.Equal((1, 1, args.Length == 2 ? 0 : 10), (d.Data!.DESTCount, d.Stages.Count, d.Data.Health));
            File.Delete(New(game));
        }
        Assert.Contains("can't change Destructible.Data: it says how many stages there are.", No(game, In("MISC", "M_Iron", "--clear", "Destructible.Data")));
    }

    static Game WithPerk() => Mod(also: b =>
    {
        var perk = b.Mod.Perks.AddNew("M_Perk");
        ushort id = 0;
        PerkRank Rank(params int[] ranks) => new() { Effects = [.. ranks.Select(r => new PerkEntryPointModifyValue { Rank = (byte)r, PerkEntryID = id++, Value = 1 })] };
        perk.Ranks.SetTo([Rank(0), Rank(1, 1), Rank(2)]);   // PerkEntryID 0, 1 and 2, 3
        perk.VirtualMachineAdapter = new() { ScriptFragments = new() { Script = new() { Name = "Fragments:Perks:PRKF_M_Perk" }, Fragments = [new() { Index = 2, ScriptName = "Fragments:Perks:PRKF_M_Perk", FragmentName = "Fragment_Entry_00" }] } };
    });

    /// <summary>An effect says which rank it is in.</summary>
    [Theory]
    [InlineData("--remove-row", "Ranks[0]", "0/1 0/2 | 1/3")]
    [InlineData("--move-row", "Ranks[2]=0", "0/3 | 1/0 | 2/1 2/2")]
    [InlineData("--add-row", "Ranks=[0]", "0/0 | 1/1 1/2 | 2/3 | 3/0")]
    [InlineData("--remove-row", "Ranks[1].Effects[0]", "0/0 | 1/2 | 2/3")]
    public void An_effect_follows_its_rank(string option, string text, string now)
    {
        using var game = WithPerk();
        var said = Ok(game, In("PERK", "M_Perk", option, text));
        Assert.Equal(now, string.Join(" | ", Read<IPerkGetter>(game, "M_Perk").Ranks.Select(r => string.Join(" ", r.Effects.Select(e => $"{e.Rank}/{e.PerkEntryID}")))));
        Assert.Equal(option == "--add-row", said.Contains(". Its effects have the same PerkEntryID as the ones it was copied from, and a script fragment goes by that: give them others with --set"));
    }

    [Fact]
    public void An_effect_that_a_script_fragment_names_stays()
    {
        using var game = WithPerk();
        foreach (var (option, text) in new[] { ("--remove-row", "Ranks[1]"), ("--remove-row", "Ranks[1].Effects[1]"), ("--clear", "Ranks[1].Effects"), ("--clear", "Ranks") })
        {
            var why = No(game, In("PERK", "M_Perk", option, text));
            Assert.Contains(": a script fragment names the effect with PerkEntryID 2.", why);
            Assert.Contains("Take the fragment out first: --remove-row \"VirtualMachineAdapter.ScriptFragments.Fragments[0]\".", why);
        }
        Ok(game, In("PERK", "M_Perk", "--remove-row", "VirtualMachineAdapter.ScriptFragments.Fragments[0]", "--remove-row", "Ranks[1].Effects[1]"));
        File.Delete(New(game));
        Assert.Contains(". Its PerkEntryID is 1, as in row 0: give it another one with --set", Ok(game, In("PERK", "M_Perk", "--add-row", "Ranks[1].Effects=[0]")));
    }

    static Game WithTemplates() => Mod(also: b => b.Mod.Weapons.AddNew("M_Gun").ObjectTemplates =
        [.. new[] { ("A", -1), ("B", 0), ("C", 1), ("D", 1), ("E", -1) }.Select(t => new ObjectTemplate<Weapon.Property> { Name = t.Item1, AddonIndex = (short)t.Item2 })]);

    /// <summary>An object template names its parent by the parent's place, and -1 is none.</summary>
    [Theory]
    [InlineData("--remove-row", "ObjectTemplates[4]", "A-1 B0 C1 D1")]
    [InlineData("--remove-row", "ObjectTemplates[2]", "A-1 B0 D1 E-1")]
    [InlineData("--move-row", "ObjectTemplates[4]=0", "E-1 A-1 B1 C2 D2")]
    [InlineData("--move-row", "ObjectTemplates[1]=last", "A-1 C4 D4 E-1 B0")]
    [InlineData("--add-row", "ObjectTemplates=[2]", "A-1 B0 C1 D1 E-1 C1")]
    [InlineData("--clear", "ObjectTemplates", "")]
    public void A_template_keeps_its_parent(string option, string text, string now)
    {
        using var game = WithTemplates();
        Ok(game, In("WEAP", "M_Gun", option, text));
        Assert.Equal(now, string.Join(" ", (Read<IWeaponGetter>(game, "M_Gun").ObjectTemplates ?? []).Select(t => $"{t.Name}{t.AddonIndex}")));
    }

    [Fact]
    public void A_template_that_is_a_parent_stays()
    {
        using var game = WithTemplates();
        var why = No(game, In("WEAP", "M_Gun", "--remove-row", "ObjectTemplates[0]"));
        Assert.Contains(": another template names it as its parent.", why);
        Assert.Contains("That is row 1. Give it another parent first, for example --set \"ObjectTemplates[1].ParentCombinationIndex=-1\" for none.", why);
        Ok(game, In("WEAP", "M_Gun", "--set", "ObjectTemplates[1].ParentCombinationIndex=-1", "--remove-row", "ObjectTemplates[0]"));
        Assert.Equal("B-1 C0 D0 E-1", string.Join(" ", Read<IWeaponGetter>(game, "M_Gun").ObjectTemplates!.Select(t => $"{t.Name}{t.AddonIndex}")));
        File.Delete(New(game));
        Ok(game, In("WEAP", "M_Gun", "--add-row", "ObjectTemplates"));
        Assert.Equal(-1, Read<IWeaponGetter>(game, "M_Gun").ObjectTemplates![^1].AddonIndex);
    }

    static Game WithFragments() => Mod(also: b =>
    {
        var quest = b.Mod.Quests.AddNew("M_Quest");
        QuestLogEntry Entry(string note) => new() { Note = note };
        quest.Stages.SetTo([new() { Index = 10, LogEntries = [Entry("a"), Entry("b"), Entry("c")] }, new() { Index = 20, LogEntries = [Entry("d")] }, new() { Index = 30 }]);
        QuestScriptFragment Fragment(ushort stage, int entry) => new() { Stage = stage, StageIndex = entry, ScriptName = "Fragments:Quests:QF_M_Quest", FragmentName = $"Fragment_Stage_{stage}_Item_{entry}" };
        quest.VirtualMachineAdapter = new() { Script = new() { Name = "Fragments:Quests:QF_M_Quest" }, Fragments = [Fragment(10, 1), Fragment(10, 2), Fragment(20, 0)] };
    });

    /// <summary>A quest's script fragment names a log entry by its place in the stage.</summary>
    [Theory]
    [InlineData("--remove-row", "Stages[0].LogEntries[0]", "10:0 10:1 20:0")]
    [InlineData("--move-row", "Stages[0].LogEntries[0]=1", "10:0 10:2 20:0")]
    [InlineData("--move-row", "Stages[0].LogEntries[2]=0", "10:2 10:0 20:0")]
    [InlineData("--add-row", "Stages[0].LogEntries=[0]", "10:1 10:2 20:0")]
    [InlineData("--remove-row", "Stages[2]", "10:1 10:2 20:0")]
    [InlineData("--move-row", "Stages[1]=0", "10:1 10:2 20:0")]
    public void A_fragment_keeps_its_log_entry(string option, string text, string now)
    {
        using var game = WithFragments();
        Ok(game, In("QUST", "M_Quest", option, text));
        var its = Read<IQuestGetter>(game, "M_Quest").VirtualMachineAdapter!.Fragments;
        Assert.Equal(now, string.Join(" ", its.Select(f => $"{f.Stage}:{f.StageIndex}")));
        Assert.Equal(["Fragment_Stage_10_Item_1", "Fragment_Stage_10_Item_2", "Fragment_Stage_20_Item_0"], its.Select(f => f.FragmentName));
    }

    [Fact]
    public void A_log_entry_that_a_fragment_names_stays()
    {
        using var game = WithFragments();
        foreach (var (option, text, entry, fragment) in new[] { ("--remove-row", "Stages[0].LogEntries[1]", "log entry 1 of stage 10", 0), ("--remove-row", "Stages[Index=20]", "log entry 0 of stage 20", 2), ("--clear", "Stages[1].LogEntries", "log entry 0 of stage 20", 2), ("--clear", "Stages", "log entry 1 of stage 10", 0) })
        {
            var why = No(game, In("QUST", "M_Quest", option, text));
            Assert.Contains($": a script fragment names {entry}.", why);
            Assert.Contains($"Take the fragment out first: --remove-row \"VirtualMachineAdapter.Fragments[{fragment}]\".", why);
        }
        Ok(game, In("QUST", "M_Quest", "--remove-row", "VirtualMachineAdapter.Fragments[0]", "--remove-row", "Stages[0].LogEntries[1]"));
        Assert.Equal("10:1 20:0", string.Join(" ", Read<IQuestGetter>(game, "M_Quest").VirtualMachineAdapter!.Fragments.Select(f => $"{f.Stage}:{f.StageIndex}")));
    }

    [Fact]
    public void A_menu_item_that_a_fragment_names_stays()
    {
        using var game = Mod(also: b =>
        {
            var menu = b.Mod.TerminalMenus.AddNew("M_Menu");
            menu.MenuItems = [new() { ID = 3, Text = "One", Target = new TerminalMenuItemReturnToPrevious(), UnusedISET2 = new byte[3] }, new() { ID = 5, Text = "Two", Target = new TerminalMenuItemReturnToPrevious(), UnusedISET2 = new byte[3] }];
            menu.VirtualMachineAdapter = new() { ScriptFragments = new() { Script = new() { Name = "Fragments:TerminalMenus:TMF_M_Menu" }, Fragments = [new() { FragmentIndex = 5, ScriptName = "Fragments:TerminalMenus:TMF_M_Menu", FragmentName = "Fragment_TerminalMenu_05" }] } };
        });
        foreach (var (option, text) in new[] { ("--remove-row", "MenuItems[1]"), ("--clear", "MenuItems") })
            Assert.Contains(": a script fragment names the item with ID 5.", No(game, In("TMLM", "M_Menu", option, text)));
        Ok(game, In("TMLM", "M_Menu", "--remove-row", "MenuItems[0]"));
        Assert.Equal([5], Read<ITerminalMenuGetter>(game, "M_Menu").MenuItems!.Select(m => (int)m.ID));
    }

    /// <summary>Other numbers that a row has as its own.</summary>
    [Fact]
    public void A_copied_tab_effect_or_spoken_line_is_named()
    {
        using var game = Mod(also: b =>
        {
            b.Mod.Perks.AddNew("M_Perk").Ranks.Add(new() { Effects = [new PerkEntryPointModifyValue { PerkEntryID = 1, Value = 1, Conditions = [new() { RunOnTabIndex = 1, Conditions = [new ConditionFloat { Data = new GetDeadConditionData() }] }] }] });
            var spell = b.Mod.Spells.AddNew("M_Spell");
            (spell.Name, spell.Description) = ("Spell", "Words");
            spell.Effects.Add(new() { MUID = 3, BaseEffect = b.Mod.MagicEffects.AddNew("M_Effect").ToNullableLink<IMagicEffectGetter>(), Data = new() });
            var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic" };
            topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = "M_Line", Responses = [new() { WEMFile = 77 }] });
            b.Mod.Quests.AddNew("M_Quest").DialogTopics.Add(topic);
        });
        foreach (var (type, record, list, said) in new[] { ("PERK", "M_Perk", "Ranks[0].Effects[0].Conditions", "RunOnTabIndex is 1"), ("SPEL", "M_Spell", "Effects", "MUID is 3"), ("INFO", "M_Line", "Responses", "WEMFile is 77") })
        {
            Assert.Contains($". Its {said}, as in row 0: give it another one with --set", Ok(game, In(type, record, "--add-row", $"{list}=[0]")));
            File.Delete(New(game));
        }
    }

    static Game Phased(Action<Scene> also, bool byAnother = false) => Mod(also: b =>
    {
        var quest = b.Mod.Quests.AddNew("M_Quest");
        Scene New(string name) => new(b.Mod) { EditorID = name, Quest = new FormLinkNullable<IQuestGetter>(quest.FormKey), Phases = [new() { Name = "A" }, new() { Name = "B" }, new() { Name = "C" }, new() { Name = "D" }] };
        var (scene, other) = (New("M_Scene"), New("M_Other"));
        quest.Scenes.AddRange([scene, other]);
        also(byAnother ? other : scene);
        foreach (var a in other.Actions ?? [])
            foreach (var s in (a as StartSceneAction)?.StartScenes ?? []) s.LCEPScene.SetTo(scene);
        foreach (var a in scene.Actions ?? [])
            foreach (var s in (a as StartSceneAction)?.StartScenes ?? []) s.LCEPScene.SetTo(scene);
    });

    /// <summary>A phase is also named by a script fragment, by a choice of the player, and by what starts the scene at a phase, in it or in another scene of the plugin.</summary>
    [Theory]
    [InlineData("fragment", "a script fragment of the scene names phase 2")]
    [InlineData("choice", "a choice of the player in M_Scene names phase 2")]
    [InlineData("start", "a start of the scene in M_Scene names phase 2")]
    [InlineData("active", "a start of the scene in M_Scene names phase 2")]
    [InlineData("another", "a start of the scene in M_Other names phase 2")]
    public void A_phase_that_other_data_names_stays_where_it_is(string by, string said)
    {
        using var game = Phased(s =>
        {
            if (by == "fragment") s.VirtualMachineAdapter = new() { ScriptFragments = new() { Script = new() { Name = "Fragments:Scenes:SF_M" }, PhaseFragments = [new() { Index = 2, Flags = ScenePhaseFragment.Flag.OnStart, ScriptName = "Fragments:Scenes:SF_M", FragmentName = "Fragment_Phase_03_Begin" }] } };
            else if (by == "choice") s.Actions = [new PlayerDialogueSceneAction { Index = 1, DialogueList = [new() { PhaseIndex = 2 }] }];
            else if (by == "active") s.Actions = [new StartSceneAction { Index = 1, StartScenes = [new() { STSCScene = s.ToNullableLink<ISceneGetter>(), ACTVPhaseIndex = 2 }] }];
            else s.Actions = [new StartSceneAction { Index = 1, StartScenes = [new() { INTTPhaseIndex = 2 }] }];
        }, by == "another");
        foreach (var (option, text) in new[] { ("--remove-row", "Phases[1]"), ("--remove-row", "Phases[2]"), ("--move-row", "Phases[3]=0"), ("--clear", "Phases") })
        {
            var why = No(game, In("SCEN", "M_Scene", option, text));
            Assert.Contains($"{(option == "--remove-row" || by is "fragment" or "another" ? $": {said}" : "")} by its number, and that would be another phase or none then.", why);   // an action names phase 0 too
            Assert.Contains("Change the phases in the Creation Kit.", why);
        }
        Ok(game, In("SCEN", "M_Scene", "--remove-row", "Phases[3]"));
        File.Delete(New(game));
        Ok(game, In("SCEN", "M_Scene", "--add-row", "Phases=[0]"));
    }

    [Fact]
    public void A_copied_action_needs_the_scene_to_count_it()
    {
        using var game = Scene();
        Assert.Contains(". Its Index is 1, as in row 0: give it another one with --set, and give the scene's LastActionIndex the highest one", Ok(game, In("SCEN", "M_Scene", "--add-row", "Actions=[0]")));
        File.Delete(New(game));
        Ok(game, In("SCEN", "M_Scene", "--add-row", "Actions=[0]", "--set", "Actions[last].Index=2", "--set", "LastActionIndex=2"));
        Assert.Equal(2u, Read<ISceneGetter>(game, "M_Scene").LastActionIndex);
    }

    [Fact]
    public void A_form_list_loses_its_conditions_with_its_entries()
    {
        using var game = Mod(also: b =>
        {
            var list = b.Mod.FormLists.AddNew("M_List");
            list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(new FormKey(b.Mod.ModKey, 0x802)));
            list.ConditionalEntries.Add(new() { Index = 0, Conditions = [new ConditionFloat { Data = new GetDeadConditionData() }] });
        });
        Ok(game, In("FLST", "M_List", "--clear", "Items"));
        Assert.Empty(Fields(New(game), "M_List", "LNAM", "INAM", "CTDA", "CITC"));
    }

    /// <summary>Lists with numbers whose right value isn't known, or isn't proven: no row option changes them, and --clear doesn't either.</summary>
    [Theory]
    [InlineData("GBFM", "Components[0].Items", "a ship's parts and their colors are two lists")]
    [InlineData("GBFM", "Components[0].BODSRows", "a ship's parts and their colors are two lists")]
    [InlineData("GBFM", "Components[1].Items", "a display case has two lists that go together")]
    [InlineData("GBFM", "Components[1].DCED", "a display case has two lists that go together")]
    [InlineData("WRLD", "CellWaterHeightLocations", "CellWaterHeightLocations and WaterHeights go together")]
    [InlineData("WRLD", "WaterHeights", "CellWaterHeightLocations and WaterHeights go together")]
    [InlineData("CELL", "XCLAs", "each row has a number of its own")]
    [InlineData("LGDI", "HNAM", "each row has a number of its own")]
    [InlineData("LGDI", "LnamEntries", "each row has a number of its own")]
    [InlineData("SCCO", "Scenes", "each row has a number of its own")]
    [InlineData("SCCO", "XNAMs", "each row has a number of its own")]
    [InlineData("FACT", "Ranks", "each rank has a number, and other records name it by that")]
    [InlineData("STMP", "Nodes", "each node has a number, and other records name it by that")]
    [InlineData("STMP", "ParentNodes", "each node has a number, and other records name it by that")]
    [InlineData("MGEF", "CounterEffects", "the record says in another field how many rows it has")]
    [InlineData("WKMF", "Items", "the record says in another field how many rows it has")]
    [InlineData("ALCH", "ComponentDisplayIndices", "it has a number for each row of Resources")]
    [InlineData("KEYM", "ComponentDisplayIndices", "it has a number for each row of Resources")]
    [InlineData("ALCH", "Resources", "ComponentDisplayIndices has rows too")]
    [InlineData("FURN", "MarkerParameters", "MarkerFiles has rows too")]
    [InlineData("FURN", "MarkerFiles", "MarkerParameters has rows too")]
    [InlineData("LCTN", "Properties", "Properties2 has rows too")]
    [InlineData("LCTN", "Properties2", "Properties has rows too")]
    [InlineData("MISC", "Destructible.Stages", "Resistances has rows too")]
    [InlineData("MISC", "Destructible.Resistances", "Stages has rows too")]
    public void A_list_with_numbers_that_are_not_understood_stays_as_it_is(string sig, string list, string why)
    {
        var type = FindWhere.Types.Value[sig].Class;
        var parts = FieldPath.Read(list, out _)!;
        var rec = (IMajorRecord)System.Activator.CreateInstance(type, new FormKey(ModKey.FromFileName("Mod.esm"), 0x800), StarfieldRelease.Starfield)!;
        object holder = rec;
        if (rec is GenericBaseForm form) { form.Components.Add(new BlueprintComponent()); form.Components.Add(new DisplayCaseComponent()); holder = form.Components[list[11] - '0']; }
        if (rec is MiscItem misc) holder = misc.Destructible = new() { Data = new(), Stages = [Stage(1)], Resistances = [new()] };
        var name = parts[^1].Name;
        if (name is "Resources") ((Ingestible)rec).ComponentDisplayIndices = [1];
        if (rec is Furniture furniture) (furniture.MarkerParameters, furniture.MarkerFiles) = ([new()], [new()]);
        if (rec is Location place) (place.Properties, place.Properties2) = ([new()], [new()]);
        var spot = new FieldSpot(holder, holder.GetType().GetProperty(name)!);
        foreach (var first in new int?[] { null, 0 })
            Assert.StartsWith(why, Numbers.Refuses(new EditRun(sig, null!, [], [], null!, _ => null, _ => null, null), rec, spot, first)!.Refusal);
    }

    [Theory]
    [InlineData("--add-row", "Components[0].Items=[0]")]
    [InlineData("--remove-row", "Components[0].Items[0]")]
    [InlineData("--move-row", "Components[0].Items[0]=1")]
    [InlineData("--clear", "Components[0].Items")]
    public void A_ship_keeps_its_parts(string option, string text)
    {
        using var game = Mod(also: b => b.Mod.GenericBaseForms.AddNew("M_Ship").Components.Add(new BlueprintComponent { Items = [new() { PartID = 1 }, new() { PartID = 2 }], NextPartID = 3 }));
        var why = No(game, In("GBFM", "M_Ship", option, text));
        Assert.Contains(": a ship's parts and their colors are two lists, with a row for each part in both, and each part has a number.", why);
        Assert.Contains("Change it in the Creation Kit.", why);
    }

    // ---- --clear

    [Fact]
    public void The_flags_of_an_indoor_cell_stay()
    {
        using var game = Mod(also: b => b.Mod.Cells.Records.Add(new CellBlock { SubBlocks = [new CellSubBlock { Cells = [new Cell(b.Mod) { EditorID = "M_Cell", Flags = Cell.Flag.IsInteriorCell | Cell.Flag.ShowSky }] }] }));
        Assert.Contains("can't change Flags: it is an indoor cell and would be an outdoor one.", No(game, In("CELL", "M_Cell", "--clear", "Flags")));
    }

    [Theory]
    [InlineData("MISC", "M_Iron", "Name", "FULL", "Name: \"Iron\" -> none")]
    [InlineData("MISC", "M_Iron", "Keywords", "KSIZ KWDA", "Keywords: taken out")]
    [InlineData("MISC", "M_Iron", "Model", "MODL", "Model: taken out")]
    [InlineData("MISC", "M_Iron", "Destructible", "DEST DSTD DSTF", "Destructible: taken out")]
    [InlineData("COBJ", "M_Recipe", "CreatedObject", "CNAM", "CreatedObject: [000802:Mod.esm] -> none")]
    [InlineData("COBJ", "M_Recipe", "Conditions", "CTDA", "Conditions: 1 row taken out")]
    public void A_field_goes(string type, string record, string field, string gone, string said)
    {
        using var game = Mod();
        Assert.Contains(said + Environment.NewLine, Ok(game, In(type, record, "--clear", field)));
        Assert.NotEmpty(Hex(Input(game), record, gone.Split(' ')));
        var left = Fields(New(game), record).Select(s => s.Sig).ToHashSet();
        Assert.Empty(gone.Split(' ').Where(left.Contains));
        OnlyIn(game, record);
        // and a record that is without it stays as it is
        Assert.Contains($"is so already: --clear {field} would change nothing.", EditCheck(game, In(type, type == "MISC" ? "M_Lead" : "M_Bare", "--clear", field)));
    }

    /// <summary>What a run says that must be refused, beside the file of an earlier one.</summary>
    static string EditCheck(Game game, string[] args)
    {
        File.Delete(New(game));
        return No(game, args);
    }

    [Fact]
    public void A_link_that_must_stay_is_none()
    {
        using var game = Mod();
        Assert.Contains("ConstructableComponents[1].Component: [000803:Mod.esm] -> none", Ok(game, In("COBJ", "M_Recipe", "--clear", "ConstructableComponents[1].Component")));
        Assert.Equal("802:1 0:5 803:5 802:9", Parts(New(game)));
        File.Delete(New(game));
        Assert.Contains("; 1 record changed; ", Ok(game, In("COBJ", "M_Recipe", "--clear", "ConstructableComponents[1].Component", "--clear", "ConstructableComponents[1].Component")));
    }

    /// <summary>A link that the record can be without goes, also when it is stored as none.</summary>
    [Fact]
    public void A_link_that_is_none_goes()
    {
        using var game = Mod(also: b => b.Mod.ConstructibleObjects.Last().CreatedObject = new FormLinkNullable<IConstructibleObjectTargetGetter>(FormKey.Null));
        Assert.Equal("CNAM:00000000", Hex(Input(game), "M_Bare", "CNAM"));
        Ok(game, In("COBJ", "M_Bare", "--clear", "CreatedObject"));
        Assert.Equal("", Hex(New(game), "M_Bare", "CNAM"));
    }

    /// <summary>What an earlier option of the run gave a field that goes, or a row that goes, isn't asked for any more.</summary>
    [Fact]
    public void A_later_option_takes_out_what_an_earlier_one_gave()
    {
        using var game = Mod();
        Ok(game, In("MISC", "M_Iron", "--set", "Model.File=MyMod\\Other.nif", "--clear", "Model"));
        Assert.Equal("", Hex(New(game), "M_Iron", "MODL"));
        File.Delete(New(game));
        Ok(game, In("MISC", "M_Iron", "--add-to", "Keywords=000801:Base.esm", "--set", "Keywords[last]=Mod_K0"));
        Assert.Equal("KSIZ:03000000 KWDA:000800010108000100080001", Hex(New(game), "M_Iron", "KSIZ", "KWDA"));
    }

    /// <summary>An override that has fewer rows or fields than its master's is what was asked for, so the gap proof lets it pass.</summary>
    [Theory]
    [InlineData("--remove-row", "Conditions[0]")]
    [InlineData("--clear", "Conditions")]
    public void An_override_may_have_less_than_its_master(string option, string text)
    {
        using var game = Mod(also: b => b.Top<ConstructibleObject>("B_Recipe"));
        Ok(game, In("COBJ", "B_Recipe", option, text));
        Assert.Equal(("", 1), (Hex(New(game), "B_Recipe", "CTDA"), Fields(Path.Combine(game.Data, "Base.esm"), "B_Recipe", "CTDA").Count));
        File.Delete(New(game));
        Assert.Contains("; 1 record changed; ", Ok(game, In("COBJ", "M_Recipe", option, text, "--as-overrides")));
    }

    /// <summary>The only field of a row, or of a group, holds it in the file: without it the row would be gone too, and the report would say another thing.</summary>
    [Fact]
    public void The_last_field_of_a_row_or_a_group_does_not_go_alone()
    {
        using var game = Mod(also: b => b.Mod.Messages.AddNew("M_Msg").MenuButtons.AddRange([new() { Text = "Yes" }, new() { Text = "No" }]));
        var why = No(game, In("MESG", "M_Msg", "--clear", "MenuButtons[0].Text"));
        Assert.Contains("can't change MenuButtons[0].Text: the record would have other rows or values then.", why);
        Assert.Contains("Nothing would be left in MenuButtons[0] that is stored, so take it out whole: --remove-row \"MenuButtons[0]\".", why);
        Assert.Contains("so take it out whole: --clear \"Model\".", No(game, In("MISC", "M_Iron", "--clear", "Model.File")));
    }

    /// <summary>An override that has fewer rows than its master's gets one more. It lacks fewer rows then, which is no new loss.</summary>
    [Fact]
    public void A_shorter_list_in_an_override_takes_a_row()
    {
        using var game = new Game();
        static void Rows(ConstructibleObject r, int n) => r.Conditions.AddRange(Enumerable.Range(0, n).Select(_ => new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() }));
        game.Mod("First.esm", PluginStyle.Full, b => Rows(b.Mod.ConstructibleObjects.AddNew("F_Recipe"), 4));
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            var recipe = new ConstructibleObject(FormKey.Factory("000800:First.esm"), StarfieldRelease.Starfield) { EditorID = "F_Recipe" };
            Rows(recipe, 1);
            b.Mod.ConstructibleObjects.Add(recipe);
        }, ["First.esm"]);
        Ok(game, In("COBJ", "F_Recipe", "--add-row", "Conditions=[0]"));
        Assert.Equal(2, Fields(New(game), "F_Recipe", "CTDA").Count);
    }

    // ---- texts of a localized plugin

    /// <summary>A copied row keeps the number of its text. An empty row with a text of its own would need a new number.</summary>
    [Fact]
    public void A_row_of_a_localized_plugin()
    {
        using var game = Mod(also: b => b.Mod.TerminalMenus.AddNew("M_Menu").BodyTexts = [new() { Text = "xyz" }]);
        EditNameRestoreTests.Localize(game, "Mod.esm");
        Assert.True(RowChange.HasText(new TerminalMenuBodyText { Text = "" }));
        Assert.False(RowChange.HasText(new ConstructibleObjectComponent()));
        Assert.Contains("Mod.esm is localized", No(game, In("TMLM", "M_Menu", "--add-row", "BodyTexts")));
        Ok(game, In("TMLM", "M_Menu", "--add-row", "BodyTexts=[0]"));
        var texts = Fields(New(game), "M_Menu", "BTXT", "UNAM", "FULL", "ITXT").Select(f => Convert.ToHexString(f.Data)).ToList();
        Assert.Equal(["78797A00", "78797A00"], texts);
    }

    // ---- what the report says

    /// <summary>What --json gives for the only change of a run.</summary>
    static string? OldValue(Game game, string[] args)
    {
        File.Delete(New(game));
        var (code, stdout, stderr) = EditListFixTests.Edit(game, [.. args, "--preview", "--json"]);
        Assert.True(code == 0, stdout + stderr);
        return System.Text.Json.JsonDocument.Parse(stdout).RootElement.GetProperty("edits").EnumerateArray().Single().GetProperty("oldValue").GetString();
    }

    /// <summary>The old value is the one that find and --set show: Mutagen has another name for these.</summary>
    [Theory]
    [InlineData("DOOR", "M_Door", "SoundLevel", "Normal")]
    [InlineData("DOOR", "M_Door", "Model.Flags", "SupportModelOnlySwap")]
    public void A_field_that_goes_is_reported_as_find_shows_it(string type, string record, string field, string value)
    {
        using var game = Mod(also: b =>
        {
            var door = b.Mod.Doors.AddNew("M_Door");
            (door.SoundLevel, door.Model) = ((SoundLevel)3, new() { File = "MyMod\\Door.nif", Flags = (Model.Flag)2 });
        });
        Assert.Contains($"{field}: {value} -> none", Ok(game, In(type, record, "--clear", field)));
        Assert.Equal(value, OldValue(game, In(type, record, "--clear", field)));
        Assert.Contains($"{field}: {value} -> ", Ok2(game, In(type, record, "--set", $"{field}=0")));
    }

    static string Ok2(Game game, string[] args)
    {
        File.Delete(New(game));
        return Ok(game, args);
    }

    /// <summary>The copy of a perk's rank is reported with its text and with the number of its own place.</summary>
    [Fact]
    public void A_copied_row_of_a_localized_plugin_is_reported_with_its_new_numbers()
    {
        using var game = Mod(also: b =>
        {
            var perk = b.Mod.Perks.AddNew("M_Perk");
            PerkRank Rank(byte n) => new() { Description = "xyz", Effects = [new PerkEntryPointModifyValue { Rank = n, PerkEntryID = n, Value = 1 }] };
            perk.Description = "xyz";
            perk.Ranks.SetTo([Rank(0), Rank(1)]);
        });
        EditNameRestoreTests.Localize(game, "Mod.esm", (BitConverter.ToUInt32("xyz\0"u8), "Big cup\0"u8.ToArray()));
        Assert.Matches("row 2 added, a copy of row 0: .*[^a-zA-Z]Rank=2,", Ok(game, In("PERK", "M_Perk", "--add-row", "Ranks=[0]")));
        Assert.Equal("0 1 2", string.Join(" ", Fields(New(game), "M_Perk", "PRKE").Select(f => f.Data[1])));   // the kind, the rank, the priority
    }

    /// <summary>A localized plugin has a number in place of a text, here the four bytes of "xyz". The report shows the text of the string tables, as find does,
    /// or says that they don't have it.</summary>
    [Fact]
    public void A_text_of_a_localized_plugin_is_reported_as_find_shows_it()
    {
        using var game = Mod(also: b =>
        {
            b.Mod.MiscItems.AddNew("M_Cup").Name = "xyz";
            b.Mod.MiscItems.AddNew("M_Lost").Name = "QRS";   // no folder of a test has these letters
            var message = b.Mod.Messages.AddNew("M_Msg");
            message.Description = "QRS";   // four bytes too
            message.MenuButtons.AddRange([new() { Text = "xyz" }, new() { Text = "QRS" }]);
            var weapon = b.Mod.Weapons.AddNew("M_Gun");
            (weapon.Description, weapon.ObjectTemplates) = ("QRS", [new() { Name = "QRS" }, new() { Name = "xyz" }]);
        });
        EditNameRestoreTests.Localize(game, "Mod.esm", (BitConverter.ToUInt32("xyz\0"u8), "Big cup\0"u8.ToArray()));
        Assert.Contains("Name: \"Big cup\" -> none", Ok(game, In("MISC", "M_Cup", "--clear", "Name")));
        Assert.Equal("", Hex(New(game), "M_Cup", "FULL"));
        Assert.Equal("Big cup", OldValue(game, In("MISC", "M_Cup", "--clear", "Name")));
        Assert.Contains("Name: a text that isn't in the plugin's string files -> none", Ok2(game, In("MISC", "M_Lost", "--clear", "Name")));
        Assert.Null(OldValue(game, In("MISC", "M_Lost", "--clear", "Name")));
        Assert.Contains("Name: \"Big cup\" -> none", Ok2(game, In("MISC", "M_Cup", "--clear", "Name", "--as-overrides")));   // the records have their texts then
        Assert.Contains("ObjectTemplates: taken out" + Environment.NewLine, Ok2(game, In("WEAP", "M_Gun", "--clear", "ObjectTemplates")));   // a list with such a text in a row is no text

        string[] Row(string option, string text) => In("MESG", "M_Msg", option, text);
        foreach (var (option, text, said) in new[] { ("--remove-row", "MenuButtons[0]", "row 0 taken out, 1 left: "), ("--add-row", "MenuButtons=[0]", "row 2 added, a copy of row 0: "), ("--move-row", "MenuButtons[0]=1", "row 0 is row 1 now: ") })
        {
            Assert.Matches(System.Text.RegularExpressions.Regex.Escape(said) + "[^\r\n]*Text=\"Big cup\"", Ok2(game, Row(option, text)));
            var lost = Ok2(game, Row(option, text.Replace("[0]", "[1]").Replace("=1", "=0")));
            Assert.Matches("Text=\"\"[^\r\n]* [(]a text in it isn't in the plugin's string files[)]", lost);
            Assert.DoesNotContain("QRS", lost);
        }
    }

    // ---- material swaps, which the gap proof counts by themselves

    /// <summary>An override with these swaps of a static that has four of them in its master.</summary>
    static Game Swaps(int kept)
    {
        var game = new Game();
        static ExtendedList<IFormLinkGetter<ILayeredMaterialSwapGetter>> Four(int n) => [.. Enumerable.Range(0, n).Select(i => new FormLink<ILayeredMaterialSwapGetter>(FormKey.Factory($"{0x800 + i:X6}:First.esm")))];
        game.Mod("First.esm", PluginStyle.Full, b =>
        {
            for (int i = 0; i < 4; i++) b.Mod.LayeredMaterialSwaps.AddNew($"F_Swap{i}");
            b.Mod.Statics.AddNew("F_Pillow").Model = new() { File = "MyMod\\Pillow.nif", MaterialSwaps = Four(4) };
        });
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.Statics.Add(new Static(FormKey.Factory("000804:First.esm"), StarfieldRelease.Starfield) { EditorID = "F_Pillow", Model = new() { File = "MyMod\\Pillow.nif", MaterialSwaps = Four(kept) } }), ["First.esm"]);
        return game;
    }

    /// <summary>The swaps that a run takes out of an override are no loss, also beside some that the input lacked already.</summary>
    [Theory]
    [InlineData(4, 3, "--remove-row", "Model.MaterialSwaps[0]")]
    [InlineData(3, 2, "--remove-row", "Model.MaterialSwaps[last]")]
    [InlineData(2, 3, "--add-row", "Model.MaterialSwaps=[0]")]
    [InlineData(4, 0, "--clear", "Model.MaterialSwaps")]
    public void An_override_may_have_fewer_material_swaps_than_its_master(int had, int has, string option, string text)
    {
        using var game = Swaps(had);
        foreach (var how in new string[][] { [], ["--as-overrides"] })
        {
            Ok2(game, [.. In("STAT", "F_Pillow", option, text), .. how]);
            Assert.Equal(has, Fields(New(game), "F_Pillow", "MOLM").Sum(f => BitConverter.ToUInt16(f.Data)));
        }
    }

    /// <summary>A loss of swaps passes only in a record whose swaps the run takes out, or when the input had it.</summary>
    [Theory]
    [InlineData("STAT 00000804 (First.esm F_Pillow): 1 MOLM material swap(s) dropped (master 4, plugin 3)", true)]
    [InlineData("STAT 00000805 (First.esm F_Other): 1 MOLM material swap(s) dropped (master 4, plugin 3)", false)]
    [InlineData("STAT 00000806 (First.esm F_Short): 2 MOLM material swap(s) dropped (master 4, plugin 2)", true)]
    [InlineData("STAT 00000806 (First.esm F_Short): 3 MOLM material swap(s) dropped (master 4, plugin 1)", false)]
    [InlineData("INFO 00000804 (First.esm F_Pillow): TROI dropped (official Mutagen, 0.54.4 and 0.55.0, doesn't know TROI)", false)]
    public void Only_the_swaps_that_a_run_takes_out_are_meant(string error, bool meant) =>
        Assert.Equal(meant, FormListFix.OnlyLacks(error, ["STAT 00000806 (First.esm F_Short): 2 MOLM material swap(s) dropped (master 4, plugin 2)"], where => where.StartsWith("STAT 00000804 (", StringComparison.Ordinal) ? new HashSet<string> { "MOLM" } : []));

    // ---- --add-to and --remove-from beside them

    /// <summary>All --add-to and --remove-from options for one list are made together, so a row option for the same list would work on other rows than its place in the
    /// command says.</summary>
    [Theory]
    [InlineData("MISC", "--move-row", "Keywords[last]=0", "Keywords=000801:Base.esm", "Keywords=Mod_K1")]
    [InlineData("MISC", "--remove-row", "Keywords[last]", "Keywords=000801:Base.esm", "Keywords=Mod_K1")]
    [InlineData("MISC", "--add-row", "keywords=[last]", "Keywords=000801:Base.esm", "Keywords=Mod_K1")]
    [InlineData("MISC", "--clear", "Keywords", "Keywords=000801:Base.esm", "Keywords=Mod_K1")]
    [InlineData("MISC", "--clear", "Model", "Model.Flags=0x1", "Model.Flags=0x2")]
    [InlineData("FLST", "--remove-row", "ConditionalEntries[0]", "Items=000800:Mod.esm", "Items=000801:Mod.esm")]
    [InlineData("FLST", "--remove-row", "ConditionalEntries[0].Conditions[0]", "Items=000800:Mod.esm", "Items=000801:Mod.esm")]
    public void A_row_option_and_an_entry_of_the_same_list_go_in_two_runs(string type, string option, string text, string one, string two)
    {
        using var game = Mod(also: b => b.Mod.FormLists.AddNew("M_List"));
        foreach (var other in new[] { "--add-to", "--remove-from" })
            foreach (var order in new string[][] { [other, one, option, text, other, two], [option, text, other, one], [other, one, option, text] })
            {
                var why = No(game, ["--type", type, .. order]);
                Assert.Contains($"{option} and {other} don't go in one run for {type}'s ", why);
                Assert.Contains("Use two runs, the second one on the new file of the first", why);
            }
    }

    /// <summary>A row that --set changes is another one when it stands between two of those options, and the right one before the first and after the last of them.</summary>
    [Theory]
    [InlineData("MISC", "M_Iron", "--set", "Keywords[last]=Mod_K0", "Keywords=000801:Base.esm", "Keywords=M_Extra", "KWDA", "KWDA:00080001000800010108000007080001", "KWDA:00080001010800010108000000080001")]
    [InlineData("FLST", "M_List", "--set", "Items[0]=M_Iron", "Items=M_Lead", "Items=000801:Base.esm", "LNAM", "LNAM:02080001 LNAM:03080001 LNAM:01080000", "LNAM:02080001 LNAM:03080001 LNAM:01080000")]
    [InlineData("FLST", "M_List", "--set-raw", "LNAM[0]=02080001", "Items=M_Lead", "Items=000801:Base.esm", "LNAM", "LNAM:02080001 LNAM:03080001 LNAM:01080000", "LNAM:02080001 LNAM:03080001 LNAM:01080000")]
    [InlineData("FLST", "M_List", "--set", "ConditionalEntries[0].Conditions[0].Value=5", "Items=M_Lead", "Items=000801:Base.esm", "LNAM", "LNAM:00080001 LNAM:03080001 LNAM:01080000", "LNAM:00080001 LNAM:03080001 LNAM:01080000")]
    public void A_row_is_not_set_between_two_entries_of_its_list(string type, string record, string option, string text, string one, string two, string sig, string before, string after)
    {
        using var game = Mod(also: b =>
        {
            var list = new FormList(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "M_List", ConditionalEntries = [new() { Index = 0, Conditions = [new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() }] }] };
            list.Items.Add(b.Mod.Keywords.First());
            b.Mod.FormLists.Add(list);
            b.Mod.Keywords.AddNew("M_Extra");
        });
        var why = No(game, In(type, record, "--add-to", one, option, text, "--add-to", two));
        Assert.Contains($"{option} \"{text[..text.IndexOf(']')]}", why);
        Assert.Contains($"stands between two options for {type}'s {one.Split('=')[0]}: all --add-to and --remove-from options for it are made together, where the first of them stands.", why);
        Assert.Contains("Use two runs, the second one on the new file of the first.", why);
        Assert.Contains("stands between two options", No(game, In(type, record, "--remove-from", one, option, text, "--add-to", two)));
        Ok(game, In(type, record, option, text, "--add-to", one, "--add-to", two));
        Assert.Equal(before, Hex(New(game), record, sig));
        Ok2(game, In(type, record, "--add-to", one, "--add-to", two, option, text));
        Assert.Equal(after, Hex(New(game), record, sig));
    }

    /// <summary>--copy-field puts another record's list in place of the one that is there, so an entry that is asked for after it would be gone.</summary>
    [Theory]
    [InlineData("MISC", "M_Iron", "Keywords=M_Other", "Keywords=M_Extra", "Keywords=000801:Base.esm")]
    [InlineData("FLST", "M_List", "Items=M_Other_List", "Items=M_Lead", "Items=000801:Base.esm")]
    [InlineData("FLST", "M_List", "ConditionalEntries=M_Other_List", "Items=M_Lead", "Items=000801:Base.esm")]
    [InlineData("NPC_", "M_Npc", "Flags=M_Other_Npc", "Flags=Essential", "Flags=Unique")]
    public void A_list_is_not_copied_between_two_entries_of_it(string type, string record, string copy, string one, string two)
    {
        using var game = Mod(also: b =>
        {
            b.Mod.Keywords.AddNew("M_Extra");
            b.Mod.MiscItems.AddNew("M_Other").Keywords = [b.Mod.Keywords.First().ToLink<IKeywordGetter>()];
            foreach (var name in new[] { "M_List", "M_Other_List" })
            {
                var list = new FormList(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = name, ConditionalEntries = [new() { Index = 0, Conditions = [new ConditionFloat { ComparisonValue = name.Length, Data = new GetDeadConditionData() }] }] };
                list.Items.Add(b.Mod.Keywords.First());
                b.Mod.FormLists.Add(list);
            }
            b.Mod.Npcs.AddNew("M_Npc");
            b.Mod.Npcs.AddNew("M_Other_Npc").Flags = Npc.Flag.Female;
        });
        var why = No(game, In(type, record, "--add-to", one, "--copy-field", copy, "--add-to", two));
        Assert.Contains($"--copy-field \"{copy.Split('=')[0]}\" stands between two options for {type}'s {one.Split('=')[0]}: all --add-to and --remove-from options for it are made together, where the first of them stands.", why);
        Assert.Contains("Use two runs, the second one on the new file of the first.", why);
        string[] copies = type == "FLST" ? ["--copy-field", "Items=M_Other_List", "--copy-field", "ConditionalEntries=M_Other_List"] : ["--copy-field", copy];   // those two go together
        Ok(game, In(type, record, [.. copies, "--add-to", one, "--add-to", two]));
        if (type == "MISC") Assert.Equal(3, Hex(New(game), record, "KWDA").Split(':')[1].Length / 8);
    }

    /// <summary>Options for other lists, for a part of one row, and --set on a row go together as before, in the order given.</summary>
    [Fact]
    public void Options_for_other_lists_go_in_one_run()
    {
        using var game = Mod();
        Ok(game, In("MISC", "M_Iron", "--add-to", "Keywords=000801:Base.esm", "--remove-row", "Destructible.Stages[0]", "--remove-from", "Keywords=Mod_K0"));
        Assert.Equal("KSIZ:02000000 KWDA:0108000101080000", Hex(New(game), "M_Iron", "KSIZ", "KWDA"));
        Assert.Single(Fields(New(game), "M_Iron", "DSTD"));
        Ok2(game, In("MISC", "M_Iron", "--add-row", "Keywords", "--set", "Keywords[last]=000801:Base.esm", "--move-row", "Keywords[last]=0", "--set", "Keywords[last]=Mod_K0"));
        Assert.Equal("KWDA:010800000008000100080001", Hex(New(game), "M_Iron", "KWDA"));
        using var scene = Scene();
        Assert.Contains("Aliases[last].Flags: ", Ok(scene, In("QUST", "M_Quest", "--add-row", "Aliases=[0]", "--add-to", "Aliases[last].Flags=0x2", "--set", "Aliases[last].ID=9")));
    }

    // ---- refusals

    [Theory]
    [InlineData("--remove-row", "Things[0]", "COBJ", "Things", "shows a record's fields with their names, and the rows of a list counted from 0.")]
    [InlineData("--remove-row", "ConstructableComponents[9]", "COBJ", "can't change ConstructableComponents[9]: it has no ConstructableComponents[9]: the list has 4 rows.", "counted from 0")]
    [InlineData("--remove-row", "ConstructableComponents[Component=M_Lead]", "COBJ", "2 rows of ConstructableComponents have Component = M_Lead.", "counted from 0")]
    [InlineData("--remove-row", "ConstructableComponents[Component=M_None]", "COBJ", "M_None", "")]
    [InlineData("--add-row", "ConstructableComponents=[9]", "COBJ", "can't change ConstructableComponents: it has no ConstructableComponents[9]: the list has 4 rows.", "counted from 0")]
    [InlineData("--add-row", "ConstructableComponents=0", "COBJ", "--add-row copies a row of the same list, and \"0\" isn't one.", "--add-row \"ConstructableComponents=[0]\".")]
    [InlineData("--add-row", "ConstructableComponents=[0].Component", "COBJ", "--add-row copies a row of the same list, and \"[0].Component\" isn't one.", "")]
    [InlineData("--add-row", "ConstructableComponents=[Thing=1]", "COBJ", "has no part \"Thing\"", "")]
    [InlineData("--add-row", "Description", "COBJ", "COBJ's Description isn't a list.", "--set changes a single value, and --clear takes a field out.")]
    [InlineData("--move-row", "ConstructableComponents[0]=4", "COBJ", "it has 4 rows, counted from 0, so there is no place 4.", "")]
    [InlineData("--move-row", "ConstructableComponents[0]=-1", "COBJ", "--move-row moves a row to a place, and \"-1\" isn't one.", "counted from 0, or last: --move-row \"ConstructableComponents[0]=0\".")]
    [InlineData("--move-row", "ConstructableComponents[0]=0", "COBJ", "is so already: --move-row ConstructableComponents[0] would change nothing.", "")]
    [InlineData("--move-row", "ConstructableComponents[1]=2", "COBJ", "is so already", "")]
    [InlineData("--add-row", "Components", "COBJ", "can't change Components: a row of it can be of several kinds, and nothing says which.", "Copy a row that is like the new one, for example --add-row \"Components=[0]\", then change it with --set.")]
    [InlineData("--clear", "EditorID", "COBJ", "--clear doesn't take a record's EditorID out.", "")]
    [InlineData("--clear", "AmountProduced", "COBJ", "can't change AmountProduced: the record always stores it.", "Give it another value with --set, or leave it as it is.")]
    [InlineData("--clear", "ConstructableComponents[9].Component", "COBJ", "the list has 4 rows.", "counted from 0")]
    [InlineData("--clear", "ConstructableComponents.Component", "COBJ", "COBJ's ConstructableComponents.Component is in a list, where a record can have several.", "Say which row of ConstructableComponents is meant, for example ConstructableComponents[0] or ConstructableComponents[last].")]
    [InlineData("--clear", "Quest", "SCEN", "SCEN's Quest says where in the file the record stands, so --clear can't take it out.", "Creation Kit")]
    [InlineData("--clear", "Quest", "DIAL", "DIAL's Quest says where", "")]
    [InlineData("--clear", "Quest", "DLBR", "DLBR's Quest says where", "")]
    [InlineData("--clear", "Grid", "CELL", "CELL's Grid says where", "")]
    [InlineData("--clear", "NavmeshGeometry", "STAT", "a part of a navmesh", "")]
    [InlineData("--remove-row", "Aliases[0].Collection[0]", "QUST", "doesn't read or write in full", "")]
    [InlineData("--remove-row", "OnBegin.Topics[0]", "PACK", "doesn't read or write in full", "")]
    [InlineData("--remove-row", "ProcedureTree[0]", "PACK", "PACK's ProcedureTree[0] is a tree: a row says how many of the rows after it belong to it, so --remove-row would give the others another place in it.", "")]
    [InlineData("--remove-row", "FirstPersonModel[0]", "ARMA", "ARMA's FirstPersonModel always has the same rows, so none can be added, taken out or moved.", "--set changes what is in a row.")]
    [InlineData("--add-row", "Clouds", "WTHR", "WTHR's Clouds always has the same rows", "")]
    [InlineData("--move-row", "Subgraphs[0]=1", "RACE", "RACE's Subgraphs is one of the few lists whose rows", "")]
    [InlineData("--remove-row", "AddedEnablePointReferences[0]", "LCTN", "LCTN's AddedEnablePointReferences is one of the few lists whose rows", "")]
    [InlineData("--add-row", "MasterEnablePointReferences", "LCTN", "LCTN's MasterEnablePointReferences is one of the few lists whose rows", "")]
    public void What_cannot_be_done_is_refused(string option, string text, string type, string why, string fix)
    {
        using var game = Mod();
        var said = No(game, [.. type == "COBJ" ? In(type, "M_Recipe") : ["--type", type], option, text]);
        Assert.Contains(why, said);
        Assert.Contains(fix, said);
    }

    /// <summary>A row that has only fields of its own, none of them set, has nothing to store.</summary>
    [Theory]
    [InlineData("MESG", "MenuButtons")]
    [InlineData("MGEF", "Sounds")]
    [InlineData("SMQN", "Quests")]
    [InlineData("NPC_", "Sounds")]
    public void An_empty_row_that_has_nothing_to_store_is_refused(string type, string list)
    {
        using var game = Mod(also: b =>
        {
            b.Mod.Messages.AddNew("M_Own").Description = "Words";
            b.Mod.MagicEffects.AddNew("M_Own2").Description = "Words";
            b.Mod.StoryManagerQuestNodes.AddNew("M_Own3");
            b.Mod.Npcs.AddNew("M_Own4");
        });
        var why = No(game, "--type", type, "--add-row", list);
        Assert.Contains($"can't change {list}: a row with nothing in it can't be stored there.", why);
        Assert.Contains($"Copy a row that is like the new one, for example --add-row \"{list}=[0]\", then change it with --set.", why);
    }

    [Theory]
    [InlineData("they are made in the order of the command line. All --add-to and --remove-from options for one list are made together, where the first of them stands.")]
    [InlineData("--move-row move a row of a list to another place, counted from 0, or to last: \"Conditions[3]=0\"")]
    [InlineData("A flag in the record's header: \"MajorRecordFlagsRaw=Initially Disabled\", or its number.")]
    [InlineData("\"EditorID=MyMod_NewName\" gives one record a new name.")]
    public void The_help_says_in_what_order_options_run_and_what_they_take(string sentence) =>
        Assert.Contains(sentence, string.Join(" ", ExeTests.RunSplit("edit", "--help").Stdout.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

    /// <summary>A script property's Data is a list in some kinds of property and one value in others.</summary>
    [Fact]
    public void One_value_in_a_place_that_can_be_a_list_is_refused()
    {
        using var game = Mod(also: b => b.Mod.Quests.AddNew("M_Quest").VirtualMachineAdapter = new() { Scripts = [new() { Name = "S", Properties = [new ScriptIntProperty { Name = "A", Data = 1 }, new ScriptIntListProperty { Name = "B", Data = [1, 2] }, new ScriptStringListProperty { Name = "C", Data = ["x"] }] }] });
        Assert.Contains("Data: it is one value here and no list.", No(game, In("QUST", "M_Quest", "--add-row", "VirtualMachineAdapter.Scripts[0].Properties[0].Data")));
        Assert.Contains("[last]: \"\" -> \"New\"", Ok(game, In("QUST", "M_Quest", "--add-row", "VirtualMachineAdapter.Scripts[0].Properties[2].Data", "--set", "VirtualMachineAdapter.Scripts[0].Properties[2].Data[last]=New")));
        File.Delete(New(game));
        Assert.Contains("row 2 added, a copy of row 1: 2", Ok(game, In("QUST", "M_Quest", "--add-row", "VirtualMachineAdapter.Scripts[0].Properties[1].Data=[1]")));
    }

    /// <summary>--add-to knows a few lists. For another one it names the options that change its rows, when they do.</summary>
    [Theory]
    [InlineData("QUST", "Stages", "The rows of this one change with --add-row \"Stages=[0]\", --remove-row \"Stages[0]\" and --move-row \"Stages[0]=last\".")]
    [InlineData("QUST", "Stages.LogEntries", "--remove-row \"Stages[0].LogEntries[0]\"")]
    [InlineData("FACT", "Ranks", "FACT has no list it can change. This one changes in the Creation Kit.")]
    [InlineData("PACK", "ProcedureTree", "This one changes in the Creation Kit.")]
    public void A_list_that_add_to_does_not_know_has_other_options(string type, string list, string fix)
    {
        using var game = Mod(also: b => b.Mod.Quests.AddNew("M_Quest").Stages.SetTo([new() { Index = 10, LogEntries = [new() { Note = "a" }, new() { Note = "b" }] }, new() { Index = 20 }]));
        var said = No(game, "--type", type, "--add-to", $"{list}=5");
        Assert.Contains($"{type}'s {list} is a list that --add-to can't change.", said);
        Assert.Contains(fix, said);
        if (type != "QUST") return;
        var rows = list == "Stages" ? list : "Stages[0].LogEntries";
        foreach (var option in new[] { ("--add-row", $"{rows}=[0]"), ("--remove-row", $"{rows}[0]"), ("--move-row", $"{rows}[0]=last") }) Ok2(game, In("QUST", "M_Quest", option.Item1, option.Item2));
    }
}
