// 0.42.0: the kinds of value that `edit --set` takes, and fields that a record doesn't have yet (FieldSet.cs). Made-up records.
using System.Drawing;
using System.Globalization;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class FieldSetTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");

    static Game Kinds()
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Medium, b =>
        {
            b.Fill(2);
            b.Ref().HealthPercent = new Percent(0.5);
            b.Mod.Keywords.AddNew("M_Key").Color = Color.FromArgb(9, 1, 2, 3);
            b.Mod.Climates.AddNew("M_Climate").SunriseBegin = new TimeOnly(4, 0);
            var thing = b.Mod.MiscItems.AddNew("M_Thing");
            (thing.DirtinessScale, thing.PickupSound, thing.FLAG) = (new Percent(0.5), new SoundReference { Start = new Guid("01234567-89ab-cdef-0123-456789abcdef") }, new byte[] { 1, 0, 0, 0 });
            thing.ObjectBounds = new ObjectBounds { First = new P3Float(1, 2, 3), Second = new P3Float(4, 5, 6) };
            b.Mod.MiscItems.AddNew("M_Bare");
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.Event = new RecordType("CLOC");
            quest.Aliases = [new QuestReferenceAlias { ID = 1, Name = "One" }, new QuestLocationAlias { ID = 2, Name = "Two" }];
            var spell = b.Mod.Spells.AddNew("M_Spell");
            spell.Effects.Add(new Effect { Data = new EffectData { Magnitude = 1 } });
            var pack = b.Mod.Packages.AddNew("M_Pack");
            pack.Data.Add(3, new PackageDataFloat { Name = "Wait", Data = 5 });
            b.Mod.BoneModifiers.AddNew("M_Bone");
        });
        return game;
    }

    static List<string> Stored(string path, string record) => Record(path, record).Subrecords().Select(s => $"{s.Sig}:{Convert.ToHexString(s.Data)}").ToList();

    /// <summary>What a run changed: the fields of the record that are gone, and those that are new.</summary>
    static (string Old, string New) Changed(Game game, string record)
    {
        var (old, now) = (Stored(Input(game), record), Stored(New(game), record));
        return (string.Join(" ", old.Except(now)), string.Join(" ", now.Except(old)));
    }

    /// <summary>Each kind of value: the new bytes are in the field, and the report shows the old value and the new one in a form that --set takes.</summary>
    [Theory]
    [InlineData("KYWD", "M_Key", "Color", "255, 128, 0", "CNAM:01020309", "CNAM:FF800009", "Color [A=9, R=1, G=2, B=3]", "Color [A=9, R=255, G=128, B=0]")]
    [InlineData("KYWD", "M_Key", "Color", "255,128,0,7", "CNAM:01020309", "CNAM:FF800007", "Color [A=9, R=1, G=2, B=3]", "Color [A=7, R=255, G=128, B=0]")]
    [InlineData("CLMT", "M_Climate", "SunriseBegin", "05:30", "", "", "04:00", "05:30")]
    [InlineData("REFR", "B_Ref", "HealthPercent", "25%", "XHLT:FFFFFF7F", "XHLT:FFFFFF3F", "50%", "25%")]
    [InlineData("REFR", "B_Ref", "HealthPercent", "0.25", "XHLT:FFFFFF7F", "XHLT:FFFFFF3F", "50%", "25%")]
    [InlineData("MISC", "M_Thing", "PickupSound.Start", "11234567-89ab-cdef-0123-456789abcdef", "", "", "01234567-89ab-cdef-0123-456789abcdef", "11234567-89ab-cdef-0123-456789abcdef")]
    [InlineData("MISC", "M_Thing", "FLAG", "01 08 00 00", "FLAG:01000000", "FLAG:01080000", "01 00 00 00", "01 08 00 00")]
    [InlineData("MISC", "M_Thing", "FLAG", "0a0B", "FLAG:01000000", "FLAG:0A0B", "01 00 00 00", "0A 0B")]
    [InlineData("MISC", "M_Thing", "ObjectBounds.First", "1.5, -2, 3", "OBND:0000803F0000004000004040000080400000A0400000C040", "OBND:0000C03F000000C000004040000080400000A0400000C040", "1, 2, 3", "1.5, -2, 3")]
    [InlineData("QUST", "M_Quest", "Event", "HELO", "ENAM:434C4F43", "ENAM:48454C4F", "CLOC", "HELO")]
    public void Every_kind_of_value_is_set(string type, string record, string field, string value, string gone, string came, string was, string now)
    {
        using var game = Kinds();
        string[] which = ["--type", type, "--where", $"EditorID = {record}", "--set"];
        Assert.Contains($": {field}: {was} -> {now}{Environment.NewLine}", EditListFixTests.Ok(game, [.. which, $"{field}={value}"]));
        var (old, its) = Changed(game, record);
        if (gone.Length > 0) Assert.Equal((gone, came), (old, its));
        else Assert.True(old.Split(' ').Length == 1 && its.Split(' ').Length == 1 && old.Length == its.Length && old != its, $"{old} -> {its}");
        File.Delete(New(game));
        Assert.Contains("is so already", No(game, [.. which, $"{field}={was}"]));
    }

    /// <summary>Mutagen has this one as a percentage, and the plugin a number.</summary>
    [Fact]
    public void A_number_that_mutagen_has_as_a_percentage_is_stored_as_a_number()
    {
        using var game = Kinds();
        Assert.Contains(" -> 0.25" + Environment.NewLine, EditListFixTests.Ok(game, "--type", "MISC", "--where", "EditorID = M_Thing", "--set", "DirtinessScale=0.25"));
        Assert.Equal("0000803E", Changed(game, "M_Thing").New[^8..]);
    }

    static string No(Game game, params string[] args)
    {
        var (code, stdout, stderr) = EditListFixTests.Edit(game, args);
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED"), stdout + stderr);
        Assert.False(File.Exists(New(game)));
        return stderr;
    }

    [Theory]
    [InlineData("KYWD", "M_Key", "Color=255, 128", "is a color: red, green and blue from 0 to 255, and a fourth number for alpha when it has one, and \"255, 128\" isn't one it can hold.", "Color=255, 128, 0\"")]
    [InlineData("KYWD", "M_Key", "Color=256, 128, 0", "\"256, 128, 0\" isn't one it can hold", "")]
    [InlineData("CLMT", "M_Climate", "SunriseBegin=25:00", "SunriseBegin is a time, and \"25:00\"", "05:30")]
    [InlineData("REFR", "B_Ref", "HealthPercent=101%", "is a share from 0 to 1, or a percentage, and \"101%\"", "25%")]
    [InlineData("MISC", "M_Thing", "PickupSound.Start=0123", "is a GUID, and \"0123\"", "")]
    [InlineData("MISC", "M_Thing", "FLAG=01 8", "is raw bytes in hex, and \"01 8\"", "01 08 00 00")]
    [InlineData("MISC", "M_Thing", "FLAG=0 108", "is raw bytes in hex, and \"0 108\"", "")]
    [InlineData("MISC", "M_Thing", "ObjectBounds.First=1, 2", "is 3 numbers, and \"1, 2\"", "1.5, 2, 3")]
    [InlineData("MISC", "M_Thing", "ObjectBounds.First=1, 2, 3, 4", "is 3 numbers, and \"1, 2, 3, 4\"", "")]
    [InlineData("MISC", "M_Thing", "ObjectBounds.First=1, x, 3", "is 3 numbers, and \"1, x, 3\"", "")]
    [InlineData("QUST", "M_Quest", "Event=HELLO", "is a code of four letters, and \"HELLO\"", "HELO")]
    [InlineData("SPEL", "M_Spell", "Effects[0].Data.Magnitude=1e99", "is a number, and \"1e99\" isn't one it can hold", "2.5")]
    [InlineData("QUST", "M_Quest", "Aliases[0].LegendaryRank=256", "is a whole number, and \"256\" isn't one it can hold", "")]
    [InlineData("QUST", "M_Quest", "Aliases[0].Name.Length=2", "Aliases[0].Name is a single value and has no parts.", "find <record> --full")]
    public void A_value_that_a_field_cant_hold_is_refused(string type, string record, string set, string why, string example)
    {
        using var game = Kinds();
        var stderr = No(game, "--type", type, "--where", $"EditorID = {record}", "--set", set);
        Assert.True(stderr.Contains(why), stderr);
        Assert.Contains(example, stderr);
    }

    // ---- a field that the record doesn't have yet

    /// <summary>A record that gets a field is as one that had it from the start, also when a group of fields has to come first.</summary>
    [Theory]
    [InlineData("MISC", "M_Bare", "FLAG=01 00 00 00", "FLAG: none -> 01 00 00 00", "FLAG:01000000")]
    [InlineData("MISC", "M_Bare", "Name=Thing", "Name: none -> \"Thing\"", "FULL:5468696E6700")]
    [InlineData("MISC", "M_Bare", "Model.File=a.nif", "Model.File: none -> \"a.nif\"", "MODL:612E6E696600")]
    [InlineData("QUST", "M_Quest", "Aliases[0].LegendaryRank=2", "Aliases[0].LegendaryRank: none -> 2", "ALLR:02")]
    public void A_field_that_isnt_there_yet_comes(string type, string record, string set, string said, string came)
    {
        using var game = Kinds();
        var stdout = EditListFixTests.Ok(game, "--type", type, "--where", $"EditorID = {record}", "--set", set);
        Assert.True(stdout.Contains($": {said}{Environment.NewLine}"), stdout);
        Assert.Equal(("", came), Changed(game, record));
    }

    [Theory]
    [InlineData("QUST", "M_Quest", "Aliases=1", "QUST's Aliases is a list, and --set changes one value.", "Name one row and the part of it that changes, for example Aliases[0].")]
    [InlineData("QUST", "M_Quest", "Aliases.Name=New", "QUST's Aliases.Name is in a list, where a record can have several, and --set changes one value of a record.", "Say which row of Aliases is meant, for example Aliases[0] or Aliases[last].")]
    [InlineData("QUST", "M_Quest", "Aliases[1].LegendaryRank=2", "can't change Aliases[1].LegendaryRank: Aliases[1] has no LegendaryRank here (QuestLocationAlias)", "")]
    [InlineData("QUST", "M_Quest", "Aliases[2].Name=New", "can't change Aliases[2].Name: it has no Aliases[2]: the list has 2 rows", "")]
    [InlineData("QUST", "M_Quest", "Aliases[0]=1", "it is", "")]
    [InlineData("QUST", "M_Quest", "Aliases.Nme=New", "Aliases has no part \"Nme\"", "")]
    [InlineData("QUST", "M_Quest", "Aliases[0].Nme=New", "Aliases[0] has no part \"Nme\"", "")]
    [InlineData("QUST", "M_Quest", "Aliases[Nme=One].Name=New", "\"Nme\"", "")]
    [InlineData("QUST", "M_Quest", "Aliases[ForcedReference=B_Ref].Name=New", "it has no Aliases[ForcedReference=B_Ref]: the list has 2 rows", "")]
    [InlineData("BMOD", "M_Bone", "Data.Damp=1", "it has no Data, which can be of several kinds", "")]
    [InlineData("REFR", "B_Ref", "Lock.Level=261", "it can't become ", "")]
    [InlineData("MISC", "M_Bare", "Keywords[last]=M_Key", "it has no Keywords[last]: the list has 0 rows", "")]
    [InlineData("MISC", "M_Thing", "Model=1", "it is a group of fields", "")]
    public void A_place_that_is_no_single_value_is_refused(string type, string record, string set, string why, string fix)
    {
        using var game = Kinds();
        var stderr = No(game, "--type", type, "--where", $"EditorID = {record}", "--set", set);
        Assert.True(stderr.Contains(why), stderr);
        Assert.Contains(fix, stderr);
    }

    /// <summary>A package's data is a list that is looked up by a number, and its rows count as any other list's.</summary>
    [Fact]
    public void A_row_of_a_packages_data_changes()
    {
        using var game = Kinds();
        EditListFixTests.Ok(game, "--type", "PACK", "--set", "Data[0].Data=7.5");
        Assert.Equal(("CNAM:0000A040", "CNAM:0000F040"), Changed(game, "M_Pack"));
    }

    // ---- a scene, a line, a perk and scripts

    static Game Quests()
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            b.Fill(2);
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.Aliases = [new QuestReferenceAlias { ID = 1 }, new QuestReferenceAlias { ID = 2, Flags = AQuestAlias.Flag.Optional }, new QuestReferenceAlias { ID = 3 }];
            quest.Scenes.Add(new Scene(b.Mod) { EditorID = "M_Scene", Quest = new FormLinkNullable<IQuestGetter>(quest.FormKey), Flags = (Scene.Flag)0x800, Actions = [new DialogueSceneAction { AliasID = 1 }, new TimerSceneAction { AliasID = 2 }] });
            var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink() };
            topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = "M_Line", Responses = [new() { ResponseText = "Hello" }] });
            quest.DialogTopics.Add(topic);
            b.Mod.Keywords.AddNew("M_Happy");
            var item = b.Mod.MiscItems.AddNew("M_Item").ToLink<IStarfieldMajorRecordGetter>();
            quest.VirtualMachineAdapter = new QuestAdapter { Scripts = [new ScriptEntry { Name = "MyMod:Main", Properties = [new ScriptObjectProperty { Name = "Item", Object = item, Alias = -1 }, new ScriptFloatProperty { Name = "Chance", Data = 1 },
                new ScriptStringProperty { Name = "Word", Data = "one" }, new ScriptBoolProperty { Name = "Open", Data = false }, new ScriptIntListProperty { Name = "Stages", Data = [10, 20, 30] }] }, new ScriptEntry { Name = "MyMod:Other" }] };
            b.Mod.Perks.AddNew("M_Perk").Ranks.Add(new PerkRank { Effects = [new PerkEntryPointModifyValue { PerkConditionTabCount = 1, Value = 2 }] });
        });
        return game;
    }

    /// <summary>One value changes, and the place of the change is the only one that differs. The report has the path as it was given.</summary>
    [Theory]
    [InlineData("SCEN", "M_Scene", "Actions[1].AliasID=3", "2 -> 3")]
    [InlineData("SCEN", "M_Scene", "Flags=PlayerDialogue, 0x800", "NoFollowerIdleChatter -> PlayerDialogue, NoFollowerIdleChatter")]
    [InlineData("INFO", "M_Line", "Responses[0].Emotion=M_Happy", "none -> M_Happy [")]
    [InlineData("PERK", "M_Perk", "Ranks[0].Effects[0].PerkConditionTabCount=3", "1 -> 3")]
    [InlineData("QUST", "M_Quest", "VirtualMachineAdapter.Scripts[Name=MyMod:Other].Name=MyMod:New", "\"MyMod:Other\" -> \"MyMod:New\"")]
    [InlineData("QUST", "M_Quest", "VirtualMachineAdapter.Scripts[Name=MyMod:Main].Properties[Name=Item].Object=B_Misc", "] -> B_Misc [")]
    [InlineData("QUST", "M_Quest", "VirtualMachineAdapter.Scripts[0].Properties[Name=Chance].Data=0.5", "1 -> 0.5")]
    [InlineData("QUST", "M_Quest", "VirtualMachineAdapter.Scripts[0].Properties[Name=Word].Data=three", "\"one\" -> \"three\"")]
    [InlineData("QUST", "M_Quest", "VirtualMachineAdapter.Scripts[0].Properties[Name=Open].Data=true", "false -> true")]
    [InlineData("QUST", "M_Quest", "VirtualMachineAdapter.Scripts[0].Properties[Name=Stages].Data[1]=25", "20 -> 25")]
    public void A_place_deep_in_a_record_changes(string type, string record, string set, string said)
    {
        using var game = Quests();
        var stdout = EditListFixTests.Ok(game, "--type", type, "--where", $"EditorID = {record}", "--set", set);
        Assert.True(stdout.Contains($": {set[..FieldPath.EndOf(set)]}: ") && stdout.Contains(said), stdout);
        var (old, now) = Changed(game, record);
        Assert.True(old.Split(' ').Length == 1 && now.Split(' ').Length == 1 && old[..5] == now[..5] && old != now, $"{old} -> {now}");
        Assert.Equal(Records(Input(game)).Where(r => PatchLinksTests.Edid(r) != record).Select(r => Convert.ToHexString(r.Bytes)), Records(New(game)).Where(r => PatchLinksTests.Edid(r) != record).Select(r => Convert.ToHexString(r.Bytes)));
    }

    /// <summary>The game's own files name records of a type in some fields that Mutagen's list for the link leaves out, and check allows those. So does edit, wherever the field is.</summary>
    [Theory]
    [InlineData("PMFT", "ImageSpace=M_Adapter")]
    [InlineData("PNDT", "AtmosphereData.Atmosphere=B_Ref")]
    [InlineData("NPC_", "Properties[0].ActorValue=M_One")]
    [InlineData("COBJ", "Conditions[0].First=B_Ref")]
    public void A_link_takes_what_the_games_own_files_have_there(string type, string set)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            b.Fill(2); b.Ref();
            b.Mod.Keywords.AddNew("M_Word");
            b.Mod.ImageSpaceAdapters.AddNew("M_Adapter");
            b.Mod.PhotoModeFeatures.AddNew("M_One_PMFT").ImageSpace.SetTo(b.Mod.ImageSpaces.AddNew("M_Space"));
            b.Mod.Planets.AddNew("M_One_PNDT").AtmosphereData = new AtmosphereData { Atmosphere = b.Mod.Atmospheres.AddNew("M_Air").ToNullableLink() };
            b.Mod.Npcs.AddNew("M_One").Properties = [new ObjectProperty { ActorValue = b.Mod.ActorValueInformation.AddNew("M_Value").ToLink(), Value = 1 }];
            b.Mod.ConstructibleObjects.AddNew("M_One_COBJ").Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetInCellConditionData { Unknown3 = -1 } });
        });
        string[] its = ["--type", type, "--where", "EditorID ~ M_One", "--set"];
        Assert.Contains("doesn't take that type", No(game, [.. its, set[..FieldPath.EndOf(set)] + "=M_Word"]));
        EditListFixTests.Ok(game, [.. its, set]);
    }

    /// <summary>A plugin of overrides gets the file of the new record as a master, also when no copied record names that file, and it numbers its records another way.</summary>
    [Theory]
    [InlineData("NPC_", "Properties[0].ActorValue", "X_Value", "PRPS", 0)]
    [InlineData("NPC_", "Properties[0].ActorValue", "own", "PRPS", 0)]
    [InlineData("COBJ", "Conditions[0].First", "X_Value", "CTDA", 12)]
    [InlineData("COBJ", "Conditions[0].First", "own", "CTDA", 12)]
    public void A_new_link_goes_into_a_plugin_of_overrides(string type, string path, string value, string sig, int at)
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(5); b.Mod.ActorValueInformation.AddNew("X_Value"); });
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            var old = b.Mod.ActorValueInformation.AddNew("M_Value");
            b.Mod.ActorValueInformation.AddNew("M_Other");
            b.Mod.Npcs.AddNew("M_NPC_").Properties = [new ObjectProperty { ActorValue = old.ToLink(), Value = 1 }];
            var data = new GetValueConditionData { Unknown3 = -1 };
            data.FirstParameter.SetTo(old);
            b.Mod.ConstructibleObjects.AddNew("M_COBJ").Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = data });
        }, ["Extra.esm"]);
        var own = Record(Input(game), "M_Other").FormId;
        Assert.Equal(2u, own >> 24);
        EditListFixTests.Ok(game, "--type", type, "--where", $"EditorID = M_{type}", "--as-overrides", "--set", $"{path}={(value == "own" ? own.ToString("X8") : value)}");
        var number = BitConverter.ToUInt32(Record(New(game), $"M_{type}").Subrecords().Single(s => s.Sig == sig).Data, at);
        var file = value == "own" ? "Mod.esm" : "Extra.esm";
        Assert.Equal((file, value == "own" ? own & 0xFFFFFF : Record(Path.Combine(game.Data, file), value).FormId & 0xFFFFFF), (RawHeader.Read(New(game))!.Masters[(int)(number >> 24)], number & 0xFFFFFF));
    }

    /// <summary>A new text or path with a letter that Windows-1252 hasn't got is stored as UTF-8, with a WARNING, as in a field that is there already.</summary>
    [Theory]
    [InlineData("ShortName=\u0141\u00f3d\u017a", "NNAM:C581C3B364C5BA00", "text")]
    [InlineData("Model.File=\u0141.nif", "C5812E6E696600", "path")]
    public void A_new_text_can_be_utf_8(string set, string now, string what)
    {
        using var game = Kinds();
        var stdout = EditListFixTests.Ok(game, "--type", "MISC", "--where", "EditorID = M_Bare", "--set", set);
        Assert.True(stdout.Split('\n').Any(l => l.StartsWith("WARNING: ") && l.Contains("UTF-8") && l.Contains(what)), stdout);
        Assert.Contains(now, Changed(game, "M_Bare").New);
    }

    [Fact]
    public void A_flag_deep_in_a_record_comes_and_goes()
    {
        using var game = Quests();
        string[] its = ["--type", "QUST", "--where", "EditorID = M_Quest"];
        EditListFixTests.Ok(game, [.. its, "--add-to", "Aliases[1].Flags=0x40"]);
        Assert.Equal(("FNAM:02000000", "FNAM:42000000"), Changed(game, "M_Quest"));
        File.Delete(New(game));
        EditListFixTests.Ok(game, [.. its, "--remove-from", "Aliases[1].Flags=0x2"]);
        Assert.Equal("FNAM:02000000", Changed(game, "M_Quest").Old);
        File.Delete(New(game));
        Assert.Contains("refused: QUST's Aliases[1].Flags", No(game, [.. its, "--add-to", "Aliases[1].Flags=Nothing"]));
    }

    /// <summary>find --fields takes no path with a row, so the advice for one names find --full.</summary>
    [Fact]
    public void The_advice_for_a_wrong_name_is_a_command_that_works()
    {
        using var game = Quests();
        Assert.Contains("Give a number. `sf-mod-check find <record> --full` shows what a record has there.", No(game, "--type", "QUST", "--where", "EditorID = M_Quest", "--set", "Aliases[1].Flags=Nothing"));
    }

    /// <summary>A row that isn't there, or a part that several rows have, is for the user to correct: the Creation Kit isn't needed.</summary>
    [Theory]
    [InlineData("Aliases[3].Name=New", "it has no Aliases[3]: the list has 3 rows")]
    [InlineData("Aliases[ID=9].Name=New", "it has no Aliases[ID=9]: the list has 3 rows")]
    public void The_advice_for_a_row_that_isnt_there_is_to_look_at_the_rows(string set, string why)
    {
        using var game = Quests();
        var stderr = No(game, "--type", "QUST", "--where", "EditorID = M_Quest", "--set", set);
        Assert.Contains(why, stderr);
        Assert.Contains("`sf-mod-check find <record> --full` shows the rows, counted from 0. Name one row that is there, or leave the record out with --where.", stderr);
        Assert.DoesNotContain("Creation Kit", stderr);
    }

    [Theory]
    [InlineData("--add-to")]
    [InlineData("--remove-from")]
    public void A_flag_of_a_lists_rows_needs_a_row(string option)
    {
        using var game = Quests();
        var stderr = No(game, "--type", "QUST", "--where", "EditorID = M_Quest", option, "Aliases.Flags=0x2");
        Assert.Contains($"QUST's Aliases.Flags is in a list, where a record can have several, and {option} changes one value of a record.", stderr);
        Assert.Contains("Say which row of Aliases is meant, for example Aliases[0] or Aliases[last].", stderr);
    }

    [Theory]
    [InlineData("can't change VirtualMachineAdapter.Scripts[0].Properties[1].Data[0]: VirtualMachineAdapter.Scripts[0].Properties[1].Data is one value here and no list, so there is no Data[0].", "--set", "VirtualMachineAdapter.Scripts[0].Properties[1].Data[0]=1")]
    [InlineData("QUST's Aliases[0].Name is text and no set of flags, and --add-to doesn't change a list inside a list.", "--add-to", "Aliases[0].Name=One")]
    public void A_row_that_isnt_there_is_refused(string why, string option, string value)
    {
        using var game = Quests();
        Assert.Contains(why, No(game, "--type", "QUST", "--where", "EditorID = M_Quest", option, value));
    }

    /// <summary>A male and a female part are two rows to find, and two fields to Mutagen.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void The_male_and_the_female_part_change(int row)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            b.Fill(2);
            b.Mod.Races.AddNew("M_Race").Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(1, 2);
            b.Mod.ArmorAddons.AddNew("M_Armor").WorldModel = new Mutagen.Bethesda.Plugins.Records.GenderedItem<Model?>(new Model { File = "a.nif" }, new Model { File = "b.nif" });
        });
        EditListFixTests.Ok(game, "--type", "ARMA", "--set", $"WorldModel[{row}].File=c.nif");
        Assert.Equal((row == 0 ? "MOD2:612E6E696600" : "MOD3:622E6E696600", row == 0 ? "MOD2:632E6E696600" : "MOD3:632E6E696600"), Changed(game, "M_Armor"));
        File.Delete(New(game));
        Assert.Contains($"Height[{row}]: {row + 1} -> 3", EditListFixTests.Ok(game, "--type", "RACE", "--set", $"Height[{row}]=3"));
    }

    /// <summary>find shows these fields of an object mod, but Mutagen's own class for writing doesn't have them.</summary>
    [Theory]
    [InlineData("MaxRank")]
    [InlineData("LevelTierScaledOffset")]
    [InlineData("DataName")]
    public void A_field_that_only_find_has_is_refused(string field)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            b.Fill(2);
            b.Mod.ObjectModifications.Add(new WeaponModification(b.Mod) { EditorID = "M_Mod" });
        });
        Assert.StartsWith($"edit refused: --set can't reach {field} in this kind of OMOD record.", No(game, "--type", "OMOD", "--set", field + "=5"));
    }

    // ---- what stays refused

    [Theory]
    [InlineData("ARMO", "VirtualMachineAdapter.Version", "says how other data in the record is stored")]
    [InlineData("MISC", "Destructible.Data.DESTCount", "says how other data in the record is stored")]
    [InlineData("ARMO", "VirtualMachineAdapter.ObjectFormat", "says how other data in the record is stored")]
    [InlineData("QUST", "VirtualMachineAdapter.ExtraBindDataVersion", "says how other data in the record is stored")]
    [InlineData("QUST", "Aliases[0].Collection[0].ID", "doesn't read or write in full")]
    [InlineData("PACK", "OnBegin.Topics[0].Subtype", "doesn't read or write in full")]
    [InlineData("OMOD", "Unknown2", "doesn't read or write in full")]
    [InlineData("REFR", "Traversals[0].Unknown", "doesn't read or write in full")]
    [InlineData("REFR", "LightLayerData", "doesn't read or write in full")]
    [InlineData("STAT", "NavmeshGeometry.GridSize", "is a part of a navmesh")]
    [InlineData("MISC", "Transforms.Versioning", "says how other data in the record is stored")]
    [InlineData("MGEF", "DATADataTypeState", "says how other data in the record is stored")]
    [InlineData("PACK", "Data[3].Location.Radius", "is a whole number in some packages and one with decimals in others")]
    public void A_field_that_stays_refused(string type, string field, string why)
    {
        using var game = Kinds();
        var e = Assert.Throws<EditRefusedException>(() => SetField.Read(new("--set", field, "1"), type));
        Assert.StartsWith($"{type}'s {field}", e.Message);
        Assert.Contains(why, e.Message);
    }

    /// <summary>A partial form that leaves a field to its master would take the master's place in it with a value of its own.</summary>
    [Fact]
    public void A_partial_form_gets_no_new_field()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            b.Fill(2);
            var ovr = b.Top<MiscItem>("B_Misc");
            ovr.MajorRecordFlagsRaw |= 0x4000;
            ovr.Name = "Named";
        });
        string[] its = ["--type", "MISC", "--where", "EditorID = B_Misc", "--set"];
        Assert.Contains("can't change ShortName: it is a partial form that leaves this to its master, and a value of its own would take the master's place", No(game, [.. its, "ShortName=New"]));
        EditListFixTests.Ok(game, [.. its, "Name=Other"]);
    }

    // ---- --set-raw

    [Theory]
    [InlineData("MISC", "M_Thing", "FLAG=02 00 00 00", "FLAG:01000000", "FLAG:02000000", "FLAG: 01 00 00 00 -> 02 00 00 00")]
    [InlineData("MISC", "M_Thing", "flag=0200", "FLAG:01000000", "FLAG:0200", "FLAG: 01 00 00 00 -> 02 00")]
    [InlineData("QUST", "M_Quest", "ALID[1]=54776F3200", "ALID:54776F00", "ALID:54776F3200", "ALID[1]: 54 77 6F 00 -> 54 77 6F 32 00")]
    public void Bytes_go_into_a_subrecord(string type, string record, string raw, string old, string now, string said)
    {
        using var game = Kinds();
        var stdout = EditListFixTests.Ok(game, "--type", type, "--where", $"EditorID = {record}", "--set-raw", raw);
        Assert.True(stdout.Contains(said) && stdout.Contains($"WARNING: sf-mod-check can't tell what the bytes that --set-raw put into {said[..said.IndexOf(':')]} mean.") && stdout.Contains("1 warning about new bytes; "), stdout);
        Assert.Equal((old, now), Changed(game, record));
    }

    /// <summary>What an option before it was asked for in the same bytes doesn't count any more.</summary>
    [Fact]
    public void Bytes_go_over_a_value_that_was_just_set()
    {
        using var game = Kinds();
        EditListFixTests.Ok(game, "--type", "MISC", "--where", "EditorID = M_Thing", "--set", "Value=3", "--set-raw", "DATA=09 00 00 00 00 00 80 3F");
        Assert.Equal("DATA:090000000000803F", Changed(game, "M_Thing").New);
    }

    /// <summary>Nor does a row that an option before it added, and an option after it goes on from the new bytes.</summary>
    [Fact]
    public void Bytes_go_between_other_options()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Medium, b =>
        {
            b.Fill(2);
            b.Mod.Keywords.AddNew("M_Key");
            var thing = b.Mod.MiscItems.AddNew("M_Thing");
            (thing.Value, thing.Weight, thing.Keywords) = (1, 1, [Keyword("000801:Base.esm")]);
        });
        string[] its = ["--type", "MISC", "--where", "EditorID = M_Thing"];
        EditListFixTests.Ok(game, [.. its, "--add-to", "Keywords=M_Key", "--set-raw", "KWDA=01 08 00 00 01 08 00 00"]);
        Assert.Contains("KWDA:0108000001080000", Changed(game, "M_Thing").New);   // Base.esm's, twice
        File.Delete(New(game));
        EditListFixTests.Ok(game, [.. its, "--set", "Value=3", "--set-raw", "DATA=09 00 00 00 00 00 80 3F", "--set", "Weight=2"]);
        Assert.Equal("DATA:0900000000000040", Changed(game, "M_Thing").New);
    }

    [Fact]
    public void Bytes_that_are_there_already_are_left_out_of_the_report()
    {
        using var game = Kinds();
        Assert.DoesNotContain("FLAG", EditListFixTests.Ok(game, "--type", "MISC", "--where", "EditorID = M_Thing", "--set-raw", "FLAG=01000000", "--set", "Value=3"));
    }

    /// <summary>The same warning in a preview and in --json. A long subrecord is cut in the report and whole in --json. An option before it that set the same field doesn't count any more.</summary>
    [Fact]
    public void New_bytes_are_reported()
    {
        using var game = Kinds();
        string[] its = ["--type", "MISC", "--where", "EditorID = M_Thing", "--set", "FLAG=03 00 00 00", "--set-raw", $"FLAG={string.Concat(Enumerable.Repeat("AB", 33))}"];
        var (code, stdout, stderr) = EditListFixTests.Edit(game, [.. its, "--preview"]);
        Assert.True(code == 0 && stdout.Contains($"FLAG: 03 00 00 00 -> {string.Join(" ", Enumerable.Repeat("AB", 32))} ... (33 bytes)") && stdout.Contains("WARNING: sf-mod-check can't tell"), stdout + stderr);
        (code, var json, stderr) = EditListFixTests.Edit(game, [.. its, "--json"]);
        Assert.True(code == 0 && json.Contains(string.Concat(Enumerable.Repeat("AB", 33))) && json.Contains("tell what the bytes that --set-raw put into FLAG mean"), json);
        Assert.Equal("FLAG:" + string.Concat(Enumerable.Repeat("AB", 33)), Changed(game, "M_Thing").New);
    }

    [Fact]
    public void Bytes_that_make_a_record_unreadable_are_refused()
    {
        using var game = Quests();
        Assert.Contains("can't change VMAD: the record can't be read with these bytes.", No(game, "--type", "QUST", "--where", "EditorID = M_Quest", "--set-raw", "VMAD=00"));
    }

    [Theory]
    [InlineData("--set-raw doesn't change EditorIDs.", "EDID=41 00")]
    [InlineData("MISC's NVNM is a navmesh, which edit doesn't change.", "NVNM=00")]
    [InlineData("MISC's FLAG is set with bytes in hex, and \"1 0\" isn't that.", "FLAG=1 0")]
    [InlineData("can't change XXAA: the record has no XXAA.", "XXAA=00")]
    [InlineData("can't change FLAG[1]: the record has 1 FLAG, counted from 0.", "FLAG[1]=00")]
    [InlineData("is so already", "FLAG=01000000")]
    [InlineData("--set-raw names FLAG twice.", "FLAG=01", "--set-raw", "FLAG=02")]
    [InlineData("--set-raw and --as-overrides don't go in one run", "FLAG=02", "--as-overrides")]
    public void Bytes_that_cant_go_in_are_refused(string why, string raw, params string[] more)
    {
        using var game = Kinds();
        Assert.Contains(why, No(game, ["--type", "MISC", "--where", "EditorID = M_Thing", "--set-raw", raw, .. more]));
    }

    /// <summary>Mutagen has a few fields as something else than the plugin holds (Misread). A value goes in as the plugin holds it, and bits that Misread leaves out stay.</summary>
    [Fact]
    public void Values_go_into_fields_that_mutagen_has_as_something_else()
    {
        static object? Put(object holder, string field, object value)
        {
            var spot = new FieldSpot(holder, holder.GetType().GetProperty(field)!);
            FieldSet.Put(spot, value);
            Assert.Equal(value, spot.Value);
            return spot.Stored;
        }
        Assert.Equal(0x40200000, Put(new EffectData(), "Area", 2.5f));
        Assert.Equal(new Percent(7 / (double)uint.MaxValue), Put(new FilterKeywordChance(), "Chance", 7u));
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => Assert.Equal(new P2Float(1, 0.5f), Put(b.Mod.Worldspaces.AddNew("M_World"), "ObjectBoundsMin", new P2Float(4096, 2048))));
        Assert.Equal((LockLevel)0x1105, Put(new LockData { Level = (LockLevel)0x1102 }, "Level", (LockLevel)5));
    }

    /// <summary>What a text is as a value of each type: the parts that no record above shows.</summary>
    [Fact]
    public void Texts_are_read_as_values()
    {
        Assert.Equal(new P2Int(1, -2), FieldSet.Parse(typeof(P2Int), "1, -2"));
        Assert.Equal(new P2Float(1.5f, 2), FieldSet.Parse(typeof(P2Float), " 1.5 , 2 "));
        Assert.Equal(1.5, FieldSet.Parse(typeof(double), "1.5"));
        Assert.Null(FieldSet.Parse(typeof(double), "1e999"));
        Assert.Equal(Color.FromArgb(0, 1, 2, 3), FieldSet.Parse(typeof(Color), "1, 2, 3"));
        Assert.Null(FieldSet.Parse(typeof(RecordType), "A B1"));
        Assert.Null(FieldSet.Parse(typeof(Percent), "-1%"));
        Assert.Null(FieldSet.Parse(typeof(object), "1"));
        Assert.False(FieldSet.Same(-0f, 0f));
    }
}
