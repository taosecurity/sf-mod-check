// 0.42.0: what a bulk edit reports is what the new file holds, and a record that would then stand in the wrong place isn't changed (BulkEdit.cs, FieldSet.cs).
// Made-up records.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.EditListFixTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class EditStoredTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");
    static string Field(string path, string record, string sig) => string.Join(" ", Record(path, record).Subrecords().Where(s => s.Sig == sig).Select(s => Convert.ToHexString(s.Data)));

    static string No(Game game, params string[] args)
    {
        var (code, stdout, stderr) = Edit(game, args);
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED"), stdout + stderr);
        Assert.False(File.Exists(New(game)));
        return stderr;
    }

    // ---- --set-raw with bytes that Mutagen doesn't tell apart: it reads any light layer but 0 as 1

    static Game Layers()
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            b.Ref().Scale = 2;
            b.Mod.MiscItems.AddNew("M_One").Value = 1;
            b.Mod.MiscItems.AddNew("M_Two").Value = 2;
        }, null, ("B_Ref", "XLLD", _ => Id(15)));
        return game;
    }

    /// <summary>Seen in a real mod: such a record was reported as changed and left out of the new file, or refused as "so already".</summary>
    [Fact]
    public void Bytes_that_mutagen_reads_the_same_are_changed()
    {
        using var game = Layers();
        var stdout = Ok(game, "--type", "REFR", "--set-raw", "XLLD=0E 00 00 00");
        Assert.True(stdout.Contains("XLLD: 0F 00 00 00 -> 0E 00 00 00") && stdout.Contains("; 1 record changed; ") && !stdout.Contains("already so"), stdout);
        Assert.Equal("0E000000", Field(New(game), "B_Ref", "XLLD"));
    }

    /// <summary>The second reader looks at each record that the report names, also at one that wasn't written.</summary>
    [Fact]
    public void A_record_in_the_report_must_be_in_the_new_file()
    {
        using var game = Layers();
        var result = PluginEdit.Apply(File.ReadAllBytes(Input(game)), "Mod.esm", n => RawHeader.Read(Path.Combine(game.Data, n))!.Style,
            new EditPlan { Bulk = new() { Type = "MISC", Changes = [new("--set", "Value", "2")] } }, Input(game), n => Path.Combine(game.Data, n), [game.Data]);
        var file = Path.Combine(game.Dir, "Mod.esm");
        File.WriteAllBytes(file, result.Output);
        Assert.Equal((1, 1), result.Bulk!.Count);
        Assert.Null(result.Bulk.Problem(file));
        // the other record has other bytes in the file than the edit says
        var raw = RawPlugin.Read(file);
        var two = Record(file, "M_Two");
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [two.FormId] = two.WithSubrecords(two.Subrecords().Select(s => s.Sig == "DATA" ? (s.Sig, new byte[8]) : s).ToList()) });
        raw.Write(file);
        Assert.Null(result.Bulk.Problem(file));
        result.Bulk.Changes.Add(result.Bulk.Changes[0] with { Record = PluginEdit.KeyFor(game.Map(file, "Mod.esm"), two.FormId).ToString() });
        Assert.Contains("M_Two", result.Bulk.Problem(file));
    }

    // ---- a record whose new value belongs to another place in the plugin

    /// <summary>Seen in a real mod: an object moved 200 to the west stayed under its old cell. A cell outside is 100 by 100.</summary>
    [Theory]
    [InlineData("M_T1", "Position=-0.1, 20, 1", "its new Position is in the outdoor cell at -1, 0, and it stands under the one at 0, 0")]
    [InlineData("M_T3", "Position=110, 100, 1", "its new Position is in the outdoor cell at 1, 1, and it stands under the one at 1, 0")]
    public void An_object_that_goes_to_another_outdoor_cell_is_refused(string record, string set, string why)
    {
        using var game = EditPersistentTests.Outdoors();
        string[] its = ["--type", "REFR", "--where", $"EditorID = {record}"];
        var stderr = No(game, [.. its, "--set", set]);
        Assert.True(stderr.Contains($"{record} [") && stderr.Contains($"can't get this change: {why}.") && stderr.Contains("Make this change in the Creation Kit"), stderr);
        Assert.Contains(why, No(game, [.. its, "--set", set, "--as-overrides"]));
        var data = Record(Input(game), record).Subrecords().Single(s => s.Sig == "DATA").Data;
        BitConverter.GetBytes(-50f).CopyTo(data, 0);
        Assert.Contains("in the outdoor cell at -1, 0", No(game, [.. its, "--set-raw", $"DATA={Convert.ToHexString(data)}"]));
    }

    /// <summary>In the same cell, as a persistent object and indoors it can move.</summary>
    [Theory]
    [InlineData("M_T1", "0, 99.9, 1", true)]
    [InlineData("M_Far", "500, 500, 1", true)]
    [InlineData("M_T1", "500, 500, 1", false)]
    public void An_object_that_stays_in_its_cell_can_move(string record, string to, bool outside)
    {
        using var game = outside ? EditPersistentTests.Outdoors() : EditPersistentTests.Rooms();
        Assert.Contains($"Position: ", Ok(game, "--type", "REFR", "--where", $"EditorID = {record}", "--set", $"Position={to}"));
        Assert.StartsWith(string.Concat(to.Split(',').Select(x => Convert.ToHexString(BitConverter.GetBytes(float.Parse(x, System.Globalization.CultureInfo.InvariantCulture))))), Field(New(game), record, "DATA"));
    }

    /// <summary>One that stands under a wrong cell can go where it belongs, and move in the square that it is in.</summary>
    [Fact]
    public void An_object_under_a_wrong_cell_can_go_to_its_cell()
    {
        using var game = EditPersistentTests.Outdoors();
        var raw = RawPlugin.Read(Input(game));
        var one = Record(Input(game), "M_T1");
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [one.FormId] = one.WithSubrecords(one.Subrecords().Select(s => s.Sig == "DATA" ? (s.Sig, [.. BitConverter.GetBytes(210f), .. s.Data[4..]]) : s).ToList()) });
        raw.Write(Input(game));
        string[] its = ["--type", "REFR", "--where", "EditorID = M_T1", "--set"];
        Assert.Contains("cell at 3, 0, and it stands under the one at 0, 0", No(game, [.. its, "Position=310, 20, 1"]));
        Ok(game, [.. its, "Position=220, 20, 1"]);
        File.Delete(New(game));
        Ok(game, [.. its, "Position=20, 20, 1"]);
    }

    [Theory]
    [InlineData("M_C05", "Grid.Point=7, 0", null)]
    [InlineData("M_C05", "Grid.Point=8, 5", "its new Grid is in another sub-block of the world")]
    [InlineData("M_CN1", "Grid.Point=-1, -1", "its new Grid is in another sub-block of the world")]
    [InlineData("M_Top", "Grid.Point=90, 90", null)]
    [InlineData("M_C05", "Flags=0x1", "it is an outdoor cell and would be an indoor one")]
    public void A_cell_stays_in_its_block(string record, string set, string? why)
    {
        using var game = EditPersistentTests.Outdoors();
        string[] its = ["--type", "CELL", "--where", $"EditorID = {record}", "--set", set];
        if (why == null) Ok(game, its);
        else Assert.Contains($"can't get this change: {why}.", No(game, its));
    }

    [Fact]
    public void An_indoor_cell_stays_indoors()
    {
        using var game = EditPersistentTests.Rooms();
        Assert.Contains("can't get this change: it is an indoor cell and would be an outdoor one.", No(game, "--type", "CELL", "--where", "EditorID = M_Both", "--remove-from", "Flags=0x1"));
    }

    [Fact]
    public void A_scene_a_topic_and_a_branch_stay_with_their_quest()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            b.Fill(2);
            var quest = b.Mod.Quests.AddNew("M_Quest");
            b.Mod.Quests.AddNew("M_Other");
            quest.Scenes.Add(new Scene(b.Mod) { EditorID = "M_Scene", Quest = new FormLinkNullable<IQuestGetter>(quest.FormKey) });
            quest.DialogTopics.Add(new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink() });
            quest.DialogBranches.Add(new DialogBranch(b.Mod) { EditorID = "M_Branch", Quest = quest.ToLink() });
        });
        foreach (var type in new[] { "SCEN", "DIAL", "DLBR" })
        {
            Assert.Contains("can't get this change: its new Quest is another one than the quest it stands with.", No(game, "--type", type, "--set", "Quest=M_Other"));
            Assert.Contains("is so already", No(game, "--type", type, "--set", "Quest=M_Quest"));
        }
    }

    // ---- a field that is stored in steps, or that has no room for what was asked

    static Game Steps()
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            b.Mod.Climates.AddNew("M_Climate").SunriseBegin = new TimeOnly(5, 0);
            b.Mod.Climates.AddNew("M_Late").SunriseBegin = new TimeOnly(5, 30);
            b.Mod.Grasses.AddNew("M_Grass").DirtinessMin = new Percent(1);
            var list = b.Mod.LeveledItems.AddNew("M_List");
            list.Entries = [new LeveledItemEntry { Reference = new FormLink<IItemGetter>(FormKey.Factory("000800:Base.esm")), Count = 1, ChanceNone = new Percent(0.5) }];
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.Stages.Add(new QuestStage { Index = 10, Flags = QuestStage.Flag.RunOnStart });
            var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink() };
            topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = "M_Line", Flags = new DialogResponseFlags { ResetHours = 24 } });
            quest.DialogTopics.Add(topic);
        });
        return game;
    }

    /// <summary>The report names what the new file holds: the value nearest to the one that was typed. Seen in real mods (05:33 is 05:30), also in
    /// leveled lists and lines. A line's reset hours are cut down, as the game's own are: 413 lines of Starfield.esm have 0.9997711 for 1 hour.</summary>
    [Theory]
    [InlineData("CLMT", "M_Climate", "SunriseBegin", "05:33", "05:00 -> 05:30", true)]
    [InlineData("CLMT", "M_Climate", "SunriseBegin", "05:37", "05:00 -> 05:40", true)]
    [InlineData("CLMT", "M_Climate", "SunriseBegin", "23:58", "05:00 -> 23:50", true)]
    [InlineData("CLMT", "M_Climate", "SunriseBegin", "05:40", "05:00 -> 05:40", false)]
    [InlineData("LVLI", "M_List", "Entries[0].ChanceNone", "33.6%", "50% -> 34%", true)]
    [InlineData("LVLI", "M_List", "Entries[0].ChanceNone", "0.332", "50% -> 33%", true)]
    [InlineData("LVLI", "M_List", "Entries[0].ChanceNone", "29%", "50% -> 29%", false)]
    [InlineData("GRAS", "M_Grass", "DirtinessMin", "12.5%", "100% -> 12.549%", true)]
    [InlineData("INFO", "M_Line", "Flags.ResetHours", "1", "24 -> 0.9997711", true)]
    [InlineData("INFO", "M_Line", "Flags.ResetHours", "0.9997711", "24 -> 0.9997711", false)]
    [InlineData("INFO", "M_Line", "Flags.ResetHours", "12", "24 -> 11.999817", true)]
    [InlineData("INFO", "M_Line", "Flags.ResetHours", "0.2", "24 -> 0.19995423", true)]
    [InlineData("INFO", "M_Line", "Flags.ResetHours", "3", "24 -> 2.9996796", true)]
    [InlineData("INFO", "M_Line", "Flags.ResetHours", "6", "24 -> 5.9997253", true)]
    [InlineData("INFO", "M_Line", "Flags.ResetHours", "8", "24 -> 8", false)]
    public void A_value_between_two_steps_becomes_the_nearest_one(string type, string record, string field, string value, string said, bool note)
    {
        using var game = Steps();
        string[] which = ["--type", type, "--where", $"EditorID = {record}", "--set"];
        var stdout = Ok(game, [.. which, $"{field}={value}"]);
        Assert.True(stdout.Contains($": {field}: {said}"), stdout);
        Assert.Equal(note, stdout.Contains($"NOTE: {type}'s {field} can't hold {value} exactly, because it is stored in steps. {(type == "INFO" ? "Cut down to a step, as the game's own lines are, it is" : "The nearest that it can hold is")} {said[(said.IndexOf(" -> ") + 4)..]}"));
        // the new file has it so: the value that the report names is there already
        var held = stdout.Split('\n').Single(l => l.StartsWith("changed ")).Trim();
        var (code, again, stderr) = OnNew(game, [.. which, $"{field}={held[(held.IndexOf(" -> ") + 4)..]}"]);
        Assert.True(code == 2 && stderr.Contains("is so already"), again + stderr);
    }

    static (int, string, string) OnNew(Game game, params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        return (EditCommand.Run([New(game), "--preview", "--data", game.Data, "--quiet", .. args], "9.9.9", "byline", o, e), o.ToString(), e.ToString());
    }

    /// <summary>Mutagen writes 29%, 57% and 58% one lower than it read them. Such a value can be the old one and the new one.</summary>
    [Fact]
    public void Every_share_can_become_another_one()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            for (int i = 0; i <= 100; i++) b.Mod.LeveledItems.AddNew($"M_{i}").Entries = [new LeveledItemEntry { Reference = new FormLink<IItemGetter>(FormKey.Factory("000800:Base.esm")), Count = 1 }];
        });
        var raw = RawPlugin.Read(Input(game));
        raw.Splice(raw.Records().Where(r => PatchLinksTests.Edid(r).StartsWith("M_")).ToDictionary(r => r.FormId, r => r.WithSubrecords(r.Subrecords().Select(s => s.Sig == "LVLO" ? (s.Sig, With(s.Data, int.Parse(PatchLinksTests.Edid(r)[2..]))) : s).ToList())));
        raw.Write(Input(game));
        foreach (var to in new[] { 29, 58, 34 })
        {
            File.Delete(New(game));
            Assert.Contains("; 100 records changed; ", Ok(game, "--type", "LVLI", "--set", $"Entries[0].ChanceNone={to}%"));
            Assert.All(Records(New(game)).Where(r => PatchLinksTests.Edid(r).StartsWith("M_")), r => Assert.Equal(to, r.Subrecords().Single(s => s.Sig == "LVLO").Data[^2]));
        }
        static byte[] With(byte[] data, int share) { data[^2] = (byte)share; return data; }
    }

    /// <summary>A record that has the nearest value already stays as it is, and doesn't stop the others.</summary>
    [Fact]
    public void A_record_that_has_the_nearest_value_is_so_already()
    {
        using var game = Steps();
        var (code, json, stderr) = Edit(game, "--type", "CLMT", "--set", "SunriseBegin=05:33", "--json");
        var root = System.Text.Json.JsonDocument.Parse(json).RootElement;
        Assert.True(code == 0, json + stderr);
        Assert.Equal((1, "05:30", 1), (root.GetProperty("alreadySo").GetInt32(), root.GetProperty("edits").EnumerateArray().Single().GetProperty("newValue").GetString(), root.GetProperty("notes").GetArrayLength()));
        File.Delete(New(game));
        Assert.Contains("NOTE: CLMT's SunriseBegin can't hold 05:33 exactly", Ok2(game, "--type", "CLMT", "--set", "SunriseBegin=05:33", "--preview"));
        stderr = No(game, "--type", "CLMT", "--where", "EditorID = M_Late", "--set", "SunriseBegin=05:33");
        Assert.True(stderr.Contains("is so already") && stderr.Contains("can't hold 05:33 exactly"), stderr);
        Assert.Contains("Mutagen can't write it", No(game, "--type", "INFO", "--set", "Flags.ResetHours=48"));
    }

    static string Ok2(Game game, params string[] args)
    {
        var (code, stdout, stderr) = Edit(game, args);
        Assert.True(code == 0, stdout + stderr);
        return stdout;
    }

    /// <summary>A stage's flags are one byte. A flag that it has no room for was cut off, and the report named it.</summary>
    [Theory]
    [InlineData("--set", "Stages[0].Flags=0x101", "0x100")]
    [InlineData("--set", "Stages[0].Flags=0x304", "0x300")]
    public void A_flag_that_the_field_has_no_room_for_is_refused(string option, string value, string lost)
    {
        using var game = Steps();
        Assert.Contains($"can't change Stages[0].Flags: it has no room for {lost}.", No(game, "--type", "QUST", option, value));
    }

    // ---- flags of a field that the record doesn't store

    static Game Models()
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            b.Fill(2);
            b.Mod.Activators.AddNew("M_Plain").Model = new Model { File = "a.nif" };
            b.Mod.Activators.AddNew("M_Bare");
            b.Mod.Activators.AddNew("M_Flags").Model = new Model { File = "a.nif", Flags = (Model.Flag)3 };
        });
        return game;
    }

    /// <summary>Seen in a real mod: such a record got a new field with 0 in it.</summary>
    [Fact]
    public void Taking_a_flag_out_adds_no_field()
    {
        using var game = Models();
        var stdout = Ok(game, "--type", "ACTI", "--remove-from", "Model.Flags=1");
        Assert.True(stdout.Contains("; 1 record changed; ") && stdout.Contains("already so: 2 of"), stdout);
        Assert.Equal(("", "", "02"), (Field(New(game), "M_Plain", "XFLG"), Field(New(game), "M_Bare", "XFLG"), Field(New(game), "M_Flags", "XFLG")));
        File.Delete(New(game));
        Assert.Contains("is so already", No(game, "--type", "ACTI", "--where", "EditorID = M_Plain", "--remove-from", "Model.Flags=1"));
    }

    /// <summary>They were one line under the first option's name.</summary>
    [Fact]
    public void Each_flag_is_reported_by_itself()
    {
        using var game = Models();
        string[] its = ["--type", "ACTI", "--where", "EditorID = M_Plain", "--remove-from", "Model.Flags=1", "--add-to", "Model.Flags=2", "--add-to", "Model.Flags=4"];
        var (code, json, stderr) = Edit(game, [.. its, "--json"]);
        Assert.True(code == 0, json + stderr);
        Assert.Equal(["add-to  SupportModelOnlySwap", "add-to  0x4"], System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("edits").EnumerateArray().Select(e => $"{e.GetProperty("edit")} {e.GetProperty("oldValue")} {e.GetProperty("newValue")}"));
        Assert.Equal("06", Field(New(game), "M_Plain", "XFLG"));
        File.Delete(New(game));
        Assert.Contains("Model.Flags: 0x4 added, now SupportModelOnlySwap, 0x4", Ok(game, its));
    }

    /// <summary>Mutagen's way and the place found by trying are two answers to one question. They never disagreed in a real record.</summary>
    [Fact]
    public void Two_answers_that_differ_are_refused()
    {
        static List<(string, byte[])> Fields(byte value) => [("EDID", [65, 0]), ("DATA", [value, 0, 0, 0])];
        BulkEdit.RefuseTwoAnswers(Fields(1), Fields(1), "MISC M_Thing", "Value", "--set");
        var e = Assert.Throws<EditRefusedException>(() => BulkEdit.RefuseTwoAnswers(Fields(1), Fields(2), "MISC M_Thing", "Value", "--set"));
        Assert.Equal("MISC M_Thing: sf-mod-check finds Value in two ways, and they don't agree on where it is stored, so --set can't change it.", e.Reason);
    }

    /// <summary>An object mod is of several classes, and each must be read as its own.</summary>
    [Fact]
    public void Object_mods_of_several_kinds_change()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            b.Fill(2);
            b.Mod.ObjectModifications.Add(new WeaponModification(b.Mod) { EditorID = "M_Weapon", Name = "Weapon", Properties = [new ObjectModIntProperty<Weapon.Property> { Property = Weapon.Property.AmmoCapacity, Value = 5 }] });
            b.Mod.ObjectModifications.Add(new ArmorModification(b.Mod) { EditorID = "M_Armor", Name = "Armor", Properties = [new ObjectModIntProperty<Armor.Property> { Property = Armor.Property.Rating, Value = 5 }] });
        });
        Assert.Contains("; 2 records changed; ", Ok(game, "--type", "OMOD", "--set", "Name=New"));
        File.Delete(New(game));
        Ok(game, "--type", "OMOD", "--where", "EditorID = M_Weapon", "--set", "Properties[0].Value=7");
        // each one's property has its own names
        File.Delete(New(game));
        Assert.Contains("Properties[0].Property: Rating -> Value", Ok(game, "--type", "OMOD", "--where", "EditorID = M_Armor", "--set", $"Properties[0].Property={(uint)Armor.Property.Value}"));
        File.Delete(New(game));
        Assert.Contains("Properties[0].Property: AmmoCapacity -> AimInnerConeAngleDegrees", Ok(game, "--type", "OMOD", "--where", "EditorID = M_Weapon", "--set", $"Properties[0].Property={(uint)Weapon.Property.AimInnerConeAngleDegrees}"));
    }

    /// <summary>A material type's color is stored without alpha.</summary>
    [Fact]
    public void An_alpha_that_the_field_cant_hold_is_refused()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            b.Fill(2);
            b.Mod.MaterialTypes.AddNew("M_None");
            b.Mod.MaterialTypes.AddNew("M_Red").HavokDisplayColor = System.Drawing.Color.FromArgb(255, 0, 0);
        });
        Assert.Contains("; 2 records changed; ", Ok(game, "--type", "MATT", "--set", "HavokDisplayColor=0, 255, 0"));
        File.Delete(New(game));
        Assert.Contains("can't change HavokDisplayColor: it would hold ", No(game, "--type", "MATT", "--where", "EditorID = M_Red", "--set", "HavokDisplayColor=0, 255, 0, 200"));
    }

    /// <summary>A number that is far from the stored one isn't there already.</summary>
    [Fact]
    public void A_value_that_isnt_near_the_stored_one_is_refused_when_no_byte_changes()
    {
        using var game = Steps();
        string[] which = ["--type", "INFO", "--set"];
        Ok(game, [.. which, "Flags.ResetHours=0"]);
        var (code, stdout, stderr) = OnNew(game, [.. which, "Flags.ResetHours=0.0001"]);
        Assert.True(code == 2 && stderr.Contains("Mutagen doesn't write a new value there"), stdout + stderr);
    }

    // ---- a number that the field can hold

    static Game Planets()
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            b.Fill(2);
            var planet = b.Mod.Planets.AddNew("M_Planet");
            planet.OrbitedData = new OrbitedData { GravityWell = 0.123, Gravity = 0.123f };
            planet.MasterWorldspaces = [new MasterWorldspace { Longitude = 0.123 }];
        });
        return game;
    }

    /// <summary>Seen in real mods and in Starfield.esm: 100 was refused, and 25 in a row became 24.999999999999996 with a note that the field can't hold it.</summary>
    [Theory]
    [InlineData("OrbitedData.GravityWell", "100")]
    [InlineData("OrbitedData.GravityWell", "50")]
    [InlineData("OrbitedData.GravityWell", "12.5")]
    [InlineData("MasterWorldspaces[0].Longitude", "25")]
    public void A_number_that_the_field_can_hold_is_stored_as_typed(string field, string value)
    {
        using var game = Planets();
        var stdout = Ok(game, "--type", "PNDT", "--set", $"{field}={value}");
        Assert.True(stdout.Contains($": {field}: 0.123 -> {value}") && !stdout.Contains("NOTE"), stdout);
    }

    /// <summary>Each whole number from 1 to 1000 and each tenth up to 100, in a 64-bit field, in one of a row, and in a 32-bit field.</summary>
    [Theory]
    [InlineData("OrbitedData.GravityWell")]
    [InlineData("MasterWorldspaces[0].Longitude")]
    [InlineData("OrbitedData.Gravity")]
    public void Every_plain_number_comes_back_as_typed(string field)
    {
        using var game = Planets();
        var bytes = File.ReadAllBytes(Input(game));
        var (style, masters, _, records) = PluginEdit.Layout(bytes);
        var ids = new IdMap("Mod.esm", style, masters.Select(m => (m, Style.Full)));
        var run = new EditRun("PNDT", new Carry(ids, masters, _ => Style.Full, records), bytes, records, ids, _ => null, _ => Style.Full, null);
        var raw = records.Single(r => r.Sig == "PNDT");
        var rec = new ChosenRecord(raw, new FormKey(ModKey.FromFileName("Mod.esm"), raw.FormId & 0xFFF), "M_Planet", "M_Planet", bytes.AsSpan((int)raw.Offset, 24).ToArray());
        var fields = Subrecords.Parse(PluginEdit.Body(bytes, raw), out _);
        var wrong = new List<string>();
        foreach (var value in Enumerable.Range(1, 1000).Select(n => $"{n}").Concat(Enumerable.Range(1, 1000).Select(n => (n / 10m).ToString(System.Globalization.CultureInfo.InvariantCulture))))
        {
            var its = SetField.Read(new BulkChange("--set", field, value), "PNDT").Apply(run, rec, fields);
            var planet = its.Fields == null ? null : (Planet)run.Carry.Read("PNDT", rec.Head, its.Fields);
            object? held = field switch { "OrbitedData.Gravity" => planet?.OrbitedData?.Gravity, "OrbitedData.GravityWell" => planet?.OrbitedData?.GravityWell, _ => planet?.MasterWorldspaces?[0].Longitude };
            object typed = field == "OrbitedData.Gravity" ? float.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
            if (!typed.Equals(held) || its.Said.Note != null) wrong.Add($"{value} is {held}");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count}: {string.Join(", ", wrong)}");
    }
}
