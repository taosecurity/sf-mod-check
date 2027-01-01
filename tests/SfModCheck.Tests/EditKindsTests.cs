// 0.40.0: `edit --set`, `--add-to` and `--remove-from` on named values, true/false values, files' paths and flags, and the names that `find` shows
// for them. Made-up plugins, but each place and each refusal was first seen in the records of Starfield.esm.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class EditKindsTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");

    static Game Mod(Action<Builder> build)
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); build(b); });
        return game;
    }

    static Game Npcs() => Mod(b =>
    {
        foreach (var (name, flags) in new[] { ("M_One", Npc.Flag.Female | Npc.Flag.Unique), ("M_Two", Npc.Flag.Essential | (Npc.Flag)0x40000000), ("M_Three", (Npc.Flag)0) })
        {
            var npc = b.Mod.Npcs.AddNew(name);
            (npc.Name, npc.Flags, npc.Aggression) = (name, flags, Npc.AggressionType.Aggressive);
        }
    });

    static void No(Game game, string reason, string advice, params string[] args)
    {
        var (code, stdout, stderr) = EditListFixTests.Edit(game, args);
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED"), stdout + stderr);
        Assert.Contains(reason, stderr);
        Assert.Contains(advice, stderr);
        Assert.False(File.Exists(New(game)));
    }

    static T Read<TRecord, T>(Game game, string record, Func<TRecord, T> what) where TRecord : class, IMajorRecordGetter
    {
        using var g = new GameData(game.Data);
        g.Open("Base.esm");
        using var mod = g.OpenPlugin(New(game));
        return what(mod.EnumerateMajorRecords<TRecord>().Single(m => m.EditorID == record));
    }

    static uint Flags(Game game, string npc) => Read<INpcGetter, uint>(game, npc, n => (uint)n.Flags);

    /// <summary>The bytes of a record that differ in the new file, as "SUBRECORD+offset"; the subrecords must be the same ones with the same sizes.</summary>
    static string Differs(Game game, string record)
    {
        var (old, now) = (Record(Input(game), record).Subrecords(), Record(New(game), record).Subrecords());
        Assert.Equal(old.Select(s => (s.Sig, s.Data.Length)), now.Select(s => (s.Sig, s.Data.Length)));
        return string.Join(" ", old.Zip(now).SelectMany(p => Enumerable.Range(0, p.First.Data.Length).Where(i => p.First.Data[i] != p.Second.Data[i]).Select(i => $"{p.First.Sig}+{i}")));
    }

    static string Find(Game game, params string[] args)
    {
        var (code, o, e) = ExeTests.RunSplit(["find", .. args, "--plugin", Input(game), "--data", game.Data]);
        return code + " " + o + e;
    }

    // ---- named values

    static Game Spells() => Mod(b =>
    {
        foreach (var (name, type) in new[] { ("M_Ability", Spell.SpellType.Ability), ("M_Power", Spell.SpellType.Power) }) b.Mod.Spells.AddNew(name).Type = type;
    });

    /// <summary>A name in any letter case, and the value's number, do the same; the report and --json have the name find shows.</summary>
    [Theory]
    [InlineData("Disease")]
    [InlineData("disease")]
    [InlineData("1")]
    [InlineData("0x1")]
    public void A_named_value_changes_by_name_or_number(string value)
    {
        using var game = Spells();
        var stdout = EditListFixTests.Ok(game, "--type", "SPEL", "--where", "Type = Ability", "--set", "Type=" + value);
        Assert.Equal((Spell.SpellType.Disease, Spell.SpellType.Power), (Read<ISpellGetter, Spell.SpellType>(game, "M_Ability", s => s.Type), Read<ISpellGetter, Spell.SpellType>(game, "M_Power", s => s.Type)));
        Assert.Contains("changed SPEL M_Ability [000801:Mod.esm]: Type: Ability -> Disease" + Environment.NewLine, stdout);
        Assert.Equal("SPIT+8", Differs(game, "M_Ability"));
    }

    [Fact]
    public void A_preview_and_its_json_name_the_values()
    {
        using var game = Spells();
        var (o, e) = (new StringWriter(), new StringWriter());
        Assert.Equal(0, EditCommand.Run([Input(game), "--data", game.Data, "--quiet", "--type", "SPEL", "--where", "Type = Ability", "--set", "Type=1", "--preview", "--json"], "9.9.9", "byline", o, e));
        var edit = JsonDocument.Parse(o.ToString()).RootElement.GetProperty("edits")[0];
        Assert.Equal(("Ability", "Disease"), (edit.GetProperty("oldValue").GetString(), edit.GetProperty("newValue").GetString()));
    }

    /// <summary>An NPC's Aggression was never compared with anything, so its names aren't taken; the refusal gives the number, which is.</summary>
    [Fact]
    public void A_name_that_isnt_proven_is_refused_with_its_number()
    {
        using var game = Npcs();
        No(game, "NPC_'s Aggression shows 0 as Unaggressive, but that name isn't proven for Starfield, so --set doesn't take it.", "--set \"Aggression=0\"", "--type", "NPC_", "--set", "Aggression=unaggressive");
        EditListFixTests.Ok(game, "--type", "NPC_", "--set", "Aggression=0");
        Assert.Equal(Npc.AggressionType.Unaggressive, Read<INpcGetter, Npc.AggressionType>(game, "M_One", n => n.Aggression));
    }

    [Fact]
    public void A_name_that_doesnt_exist_is_refused_with_the_ones_that_do()
    {
        using var game = Spells();
        No(game, "SPEL's Type has no value \"Illness\".", "Disease (1)", "--type", "SPEL", "--set", "Type=Illness");
        No(game, "SPEL's Type has no value \"Disease, Power\".", "Disease (1)", "--type", "SPEL", "--set", "Type=Disease, Power");
    }

    /// <summary>A name that is corrected since 0.38.1 is typed as find shows it: 1 is Large, and Mutagen's own name for 1 is another.</summary>
    [Fact]
    public void A_corrected_name_writes_the_value_it_shows()
    {
        using var game = Mod(b => b.Mod.Statics.AddNew("M_Stat").ObjectPaletteDefaults = new() { FootprintSize = (ObjectPaletteDefaults.FootprintSizes)3 });
        var stdout = EditListFixTests.Ok(game, "--type", "STAT", "--set", "ObjectPaletteDefaults.FootprintSize=Large");
        Assert.Contains("ObjectPaletteDefaults.FootprintSize: Small -> Large", stdout);
        Assert.Equal(1, Read<IStaticGetter, int>(game, "M_Stat", s => (int)s.ObjectPaletteDefaults!.FootprintSize));
    }

    /// <summary>Only the third of a scene actor's corrected flags was proven by ticking its box; the others were named by the order of the boxes.</summary>
    [Fact]
    public void A_scene_actors_unproven_flags_stay_open() =>
        Assert.Equal(["NoPlayerActivation", "Optional", "RunOnlyScenePackages"], Misread.ProvenNames(typeof(Misread.SceneActorFlag)));

    /// <summary>The table names only what it leaves open, so a name there that its set doesn't have would leave nothing open.</summary>
    [Fact]
    public void Every_open_name_is_one_of_its_set()
    {
        var table = (IReadOnlyDictionary<Type, string[]>)typeof(Misread).GetField("Proven", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        foreach (var (names, open) in table)
        {
            Assert.Empty(open.Except(Enum.GetNames(names)));
            Assert.Equal(Enum.GetNames(names).Length - open.Length, Misread.ProvenNames(names).Count());
        }
    }

    // ---- true or false

    [Fact]
    public void True_and_false_change_and_nothing_else_is_taken()
    {
        using var game = Mod(b =>
        {
            var shop = b.Mod.Factions.AddNew("M_Shop");
            shop.VendorValues = new() { StartHour = 8, EndHour = 20, BuysNonStolenItems = true };
        });
        string[] shop = ["--type", "FACT", "--set"];
        var stdout = EditListFixTests.Ok(game, [.. shop, "VendorValues.BuysStolenItems=TRUE"]);
        Assert.Contains("VendorValues.BuysStolenItems: false -> true", stdout);
        Assert.Equal("VENV+8", Differs(game, "M_Shop"));
        File.Delete(New(game));
        EditListFixTests.Ok(game, [.. shop, "VendorValues.BuysNonStolenItems=false"]);
        Assert.Equal("VENV+10", Differs(game, "M_Shop"));
        File.Delete(New(game));
        No(game, "FACT's VendorValues.BuysStolenItems is true or false, and \"1\" is neither.", "\"VendorValues.BuysStolenItems=true\"", [.. shop, "VendorValues.BuysStolenItems=1"]);
    }

    /// <summary>In a planet's details the length of an empty text passes for the value: changed to 1 it moves what comes after it, and Rings reads true then too. Rings also
    /// reads true with a 1 in any of its four bytes. Both were seen in the planets of Starfield.esm. What Mutagen writes for true is the answer.</summary>
    [Fact]
    public void A_byte_that_only_moves_the_value_isnt_taken_for_it()
    {
        using var game = Mod(b =>
        {
            foreach (var (name, yes) in new[] { ("M_Bare", false), ("M_Full", true) })
            {
                var planet = b.Mod.Planets.AddNew(name);
                (planet.Details, planet.SpaceCell) = (new() { Rings = yes, Geostationary = yes }, new() { IsUnique = yes });
            }
        });
        EditListFixTests.Ok(game, "--type", "PNDT", "--where", "EditorID = M_Bare", "--set", "Details.Rings=true", "--set", "Details.Geostationary=true", "--set", "SpaceCell.IsUnique=true");
        List<(string, string)> Stored(string name) => Record(New(game), name).Subrecords().Where(s => s.Sig != "EDID").Select(s => (s.Sig, Convert.ToHexString(s.Data))).ToList();
        Assert.Equal(Stored("M_Full"), Stored("M_Bare"));
    }

    /// <summary>A true that is only the presence of a field has no byte to change: the field comes and goes.</summary>
    [Fact]
    public void A_true_that_is_only_the_presence_of_a_field_comes_and_goes()
    {
        using var game = Mod(b => (b.Mod.Activators.AddNew("M_Act").InvertFacing, b.Mod.Activators.AddNew("M_Other").InvertFacing) = (false, true));
        EditListFixTests.Ok(game, "--type", "ACTI", "--where", "EditorID = M_Act", "--set", "InvertFacing=true");
        List<string> Stored(string path, string name) => Record(path, name).Subrecords().Where(s => s.Sig != "EDID").Select(s => s.Sig + Convert.ToHexString(s.Data)).ToList();
        Assert.Equal(Stored(Input(game), "M_Other"), Stored(New(game), "M_Act"));
        File.Delete(New(game));
        EditListFixTests.Ok(game, "--type", "ACTI", "--where", "EditorID = M_Other", "--set", "InvertFacing=false");
        Assert.Equal(Stored(Input(game), "M_Act"), Stored(New(game), "M_Other"));
    }

    /// <summary>The gap proof warns when an override lacks a field that its master has, and here that is what was asked for.</summary>
    [Fact]
    public void A_presence_goes_from_an_override()
    {
        using var game = new Game();
        game.Mod("Master.esm", PluginStyle.Full, b => b.Mod.Activators.AddNew("M_Act").InvertFacing = true);
        var input = Path.Combine(game.Data, "Master.esm");
        var (code, o, e) = ExeTests.RunSplit(["edit", input, "--data", game.Data, "--as-overrides", "--out", New(game), "--type", "ACTI", "--set", "InvertFacing=false"]);
        Assert.True(code == 0, o + e);
        Assert.Contains("InvertFacing: true -> false", o);
        Assert.Contains(Record(input, "M_Act").Subrecords(), s => s.Sig == "INAM");
        Assert.DoesNotContain(Record(New(game), "M_Act").Subrecords(), s => s.Sig == "INAM");
    }

    // ---- a file's path

    /// <summary>The path goes in as it is typed, whether the file exists or not.</summary>
    [Theory]
    [InlineData(@"MyMod\Cup.nif")]
    [InlineData("mymod/no such file.nif")]
    [InlineData(@"MyMod\Zoë.nif")]
    public void A_path_is_stored_as_given(string path)
    {
        using var game = Mod(b =>
        {
            b.Mod.MiscItems.AddNew("M_Cup").Model = new Model { File = @"Old\Cup.nif" };
            b.Mod.MiscItems.AddNew("M_Bare");
        });
        var stdout = EditListFixTests.Ok(game, "--type", "MISC", "--where", "Model.File exists", "--set", "Model.File=" + path);
        Assert.Equal(path + "\0", System.Text.Encoding.Latin1.GetString(Record(New(game), "M_Cup").Subrecords().Single(s => s.Sig == "MODL").Data));
        Assert.Contains($"Model.File: \"Old\\Cup.nif\" -> \"{path}\"", stdout);
        Assert.Equal(Record(Input(game), "M_Bare").Bytes, Record(New(game), "M_Bare").Bytes);
    }

    /// <summary>A path with letters that Windows-1252 doesn't have is no text that a player reads, and its warning says what isn't known about a file.</summary>
    [Fact]
    public void A_path_that_isnt_in_windows_1252_has_a_warning_of_its_own()
    {
        using var game = Mod(b =>
        {
            b.Mod.MiscItems.AddNew("M_Cup").Model = new Model { File = @"Old\Cup.nif" };
            b.Mod.MiscItems.AddNew("M_Bare");
        });
        var stdout = EditListFixTests.Ok(game, "--type", "MISC", "--set", "Model.File=łyżka.nif");
        Assert.Contains("2 of the new file paths are stored as UTF-8, because they have letters that Windows-1252, which the Creation Kit uses, doesn't have. Whether the game finds such a file isn't known: try it in the game first.", stdout);
        Assert.DoesNotContain("new texts", stdout);
        File.Delete(New(game));
        stdout = EditListFixTests.Ok(game, "--type", "MISC", "--where", "EditorID = M_Cup", "--set", "Model.File=łyżka.nif", "--set", "Name=Łyżka");
        Assert.Contains("1 of the new texts is stored as UTF-8", stdout);
        Assert.Contains("1 of the new file paths is stored as UTF-8", stdout);
    }

    /// <summary>Mutagen reads the bytes of a UTF-8 text as Windows-1252. The report shows the new value as it was typed and the old one as it is stored.</summary>
    [Theory]
    [InlineData("Model.File", "MyMod\\Ł.nif", "Old\\łyżka.nif")]
    [InlineData("Model.File", "MyMod\\é.nif", "Old\\é.nif")]            // Windows-1252 has this letter
    [InlineData("Model.File", "MyMod\\Å‚.nif", @"Old\Cup.nif")]        // it has these two, and their bytes are one letter in UTF-8
    [InlineData("Name", "Łyżka", "łyżka")]
    public void The_report_shows_a_text_with_other_letters_as_it_is(string field, string now, string old)
    {
        var stored = ForbiddenText.Cp1252.GetString(TextImport.Stored(old, out _).AsSpan(0..^1));
        using var game = Mod(b =>
        {
            var cup = b.Mod.MiscItems.AddNew("M_Cup");
            if (field == "Name") cup.Name = stored; else cup.Model = new Model { File = stored, Flags = (Model.Flag)1 };
            b.Mod.MiscItems.AddNew("M_Bare");
        });
        var stdout = EditListFixTests.Ok(game, "--type", "MISC", "--set", $"{field}={now}");
        Assert.Contains($"M_Cup [000801:Mod.esm]: {field}: \"{old}\" -> \"{now}\"", stdout);
        Assert.Contains($"M_Bare [000802:Mod.esm]: {field}: none -> \"{now}\"", stdout);
        File.Delete(New(game));
        using var json = System.Text.Json.JsonDocument.Parse(EditListFixTests.Edit(game, ["--type", "MISC", "--set", $"{field}={now}", "--json"]).Stdout);
        Assert.Equal([(old, now), (null, now)], json.RootElement.GetProperty("edits").EnumerateArray().Select(e => (e.GetProperty("oldValue").GetString(), e.GetProperty("newValue").GetString())));
        File.Delete(New(game));
        Assert.Contains($"M_Cup [000801:Mod.esm]: {field}: \"{old}\" -> none", EditListFixTests.Ok(game, "--type", "MISC", "--clear", field));
    }

    // ---- flags

    [Fact]
    public void Flags_are_added_and_taken_out_one_at_a_time()
    {
        using var game = Npcs();
        var stdout = EditListFixTests.Ok(game, "--type", "NPC_", "--add-to", "Flags=essential", "--add-to", "Flags=0x80000000", "--remove-from", "Flags=Unique");
        Assert.Equal((0x80000003u, 0xC0000002u, 0x80000002u), (Flags(game, "M_One"), Flags(game, "M_Two"), Flags(game, "M_Three")));
        Assert.Contains("NPC_ M_One [000801:Mod.esm]: Flags: Essential added, now Female, Essential, Invulnerable", stdout);
        Assert.Contains("NPC_ M_One [000801:Mod.esm]: Flags: Unique taken out, now Female, Essential, Invulnerable", stdout);
        Assert.DoesNotContain("M_Two [000802:Mod.esm]: Flags: Essential added", stdout);   // it has it
        Assert.DoesNotContain("M_Two [000802:Mod.esm]: Flags: Unique taken out", stdout);
    }

    /// <summary>The flag 0x80 of an NPC says that its level is a multiplier of the player's. Mutagen shows it in Level and leaves it out of Flags, as in Starfield.esm's
    /// Crew_Elite_AdoringFan. It stays, whatever happens to the others, and can't be set here.</summary>
    [Theory]
    [InlineData("--add-to", "Flags=Female", 0xB1)]
    [InlineData("--remove-from", "Flags=Unique", 0x90)]
    [InlineData("--set", "Flags=0", 0x80)]
    public void A_flag_that_is_shown_as_another_field_stays(string option, string change, int stored)
    {
        using var game = Mod(b =>
        {
            var npc = b.Mod.Npcs.AddNew("M_Crew");
            (npc.Level, npc.Flags) = (new PcLevelMult { LevelMult = 1 }, Npc.Flag.AutoCalcStats | Npc.Flag.Unique);
        });
        Assert.Equal(0xB0, Record(Input(game), "M_Crew").Subrecords().Single(s => s.Sig == "ACBS").Data[0]);
        EditListFixTests.Ok(game, "--type", "NPC_", option, change);
        Assert.Equal("ACBS+0", Differs(game, "M_Crew"));
        Assert.Equal(stored, Record(New(game), "M_Crew").Subrecords().Single(s => s.Sig == "ACBS").Data[0]);
        File.Delete(New(game));
        No(game, "can't change Flags: Mutagen doesn't write a new value there.", "use the Creation Kit", "--type", "NPC_", "--add-to", "Flags=0x80");
    }

    /// <summary>The filter that finds a flag, --remove-from and the filter again: no record has it any more.</summary>
    [Fact]
    public void The_records_that_have_a_flag_are_found_by_its_name_or_number()
    {
        using var game = Npcs();
        EditListFixTests.Ok(game, "--type", "NPC_", "--where", "Flags has 0x40000000", "--remove-from", "Flags=0x40000000");
        Assert.Equal((0x21u, 2u, 0u), (Flags(game, "M_One"), Flags(game, "M_Two"), Flags(game, "M_Three")));
    }

    /// <summary>A quest's reference aliases call 0x800000 IsCompanion, and its location aliases have no name for it. Its number finds it in both, its name only where it
    /// has that meaning. Seen in the quests 04A580 and 104AEE of Starfield.esm.</summary>
    [Fact]
    public void A_flags_number_finds_it_in_both_kinds_of_alias()
    {
        using var game = Mod(b =>
        {
            const AQuestAlias.Flag Flags = AQuestAlias.Flag.Optional | AQuestAlias.Flag.IsCompanion;
            b.Mod.Quests.AddNew("M_Place").Aliases = [new QuestLocationAlias { Name = "one", Flags = Flags }];
            b.Mod.Quests.AddNew("M_Person").Aliases = [new QuestReferenceAlias { Name = "one", Flags = Flags }];
        });
        foreach (var number in new[] { "0x800000", "8388608" })
        {
            var both = Find(game, "--type", "QUST", "--where", "Aliases.Flags has " + number);
            Assert.Contains("RESULT: FOUND 2 records", both);
            Assert.Contains("M_Place [", both);
        }
        var named = Find(game, "--type", "QUST", "--where", "Aliases.Flags has IsCompanion");
        Assert.Contains("RESULT: FOUND 1 record", named);
        Assert.Contains("M_Person [", named);
    }

    [Theory]
    [InlineData("Flags=0x30", 0x30u)]
    [InlineData("Flags=48", 48u)]
    [InlineData("Flags=Unique, Female", 0x21u)]
    [InlineData("Flags=0", 0u)]
    [InlineData("Flags=0xC0000002", 0xC0000002u)]
    public void Set_changes_all_the_flags_at_once(string set, uint bits)
    {
        using var game = Npcs();
        EditListFixTests.Ok(game, "--type", "NPC_", "--where", "EditorID = M_Two", "--set", set);
        Assert.Equal(bits, Flags(game, "M_Two"));
    }

    [Fact]
    public void Flags_that_cant_be_changed_are_refused()
    {
        using var game = Npcs();
        No(game, "\"Essential, Unique\" names more than one flag.", "Give --add-to once for each flag.", "--type", "NPC_", "--add-to", "Flags=Essential, Unique");
        No(game, "0 is no flag.", "--set \"Flags=0\" takes them all out.", "--type", "NPC_", "--remove-from", "Flags=0");
        No(game, "NPC_'s Flags has no flag \"Nice\".", "Essential (0x2)", "--type", "NPC_", "--add-to", "Flags=Nice");
        No(game, "NPC_'s Flags has no flag \"0x100000000\".", "Give a number or a name", "--type", "NPC_", "--add-to", "Flags=0x100000000");
        // no name and no number isn't the value 0, which takes every flag out
        No(game, "\",\" has a comma with nothing before it.", "or 0 for none: --set \"Flags=0\".", "--type", "NPC_", "--set", "Flags=,");
        No(game, "\"Female,\" has a comma with nothing after it.", "with one comma between two of them", "--type", "NPC_", "--set", "Flags=Female,");
        No(game, "\"Female, , Unique\" has a comma with nothing after it.", "with one comma between two of them", "--type", "NPC_", "--set", "Flags=Female, , Unique");
        No(game, "Essential is named twice for NPC_'s Flags.", "Give each flag once", "--type", "NPC_", "--add-to", "Flags=Essential", "--remove-from", "Flags=0x2");
        No(game, "--set and --add-to both name Flags.", "Use one of the two: --set gives a field all of its flags", "--type", "NPC_", "--set", "Flags=0", "--add-to", "Flags=Essential");
        No(game, "--set and --clear both name Name.", "Use one of the two: --set gives the field a value, and --clear takes it out.", "--type", "NPC_", "--set", "Name=x", "--clear", "Name");
        No(game, "--set and --copy-field both name HeightMax.", "Use one of the two: --set gives the field a value, and --copy-field gives it the one that another record has.", "--type", "NPC_", "--set", "HeightMax=1", "--copy-field", "HeightMax=B_Npc");
        No(game, "all 3 NPC_ records chosen are so already", "Check the value", "--type", "NPC_", "--remove-from", "Flags=0x8");
        No(game, "NPC_'s MajorRecordFlagsRaw is the record's flags, which --set can't change.", "`sf-mod-check flags` shows them.", "--type", "NPC_", "--set", "MajorRecordFlagsRaw=0x4");
        No(game, "NPC_'s IsDeleted is one of the record's flags, which --set can't change.", "edit --remove takes a record out", "--type", "NPC_", "--set", "IsDeleted=true");
    }

    /// <summary>Mutagen marks a spell's types as flags, but they are numbers from 0 up: Power (2) with Disease (1) would be LesserPower.</summary>
    [Fact]
    public void A_list_of_values_that_only_looks_like_flags_takes_no_flag()
    {
        using var game = Spells();
        No(game, "SPEL's Type is ", "Use --set for a single value.", "--type", "SPEL", "--add-to", "Type=Disease");
        Assert.Contains("has works on flags and lists; Type is ", Find(game, "--type", "SPEL", "--where", "Type has Disease"));
        using var legends = Legends();
        Assert.Contains("has works on flags and lists; LegendaryMods.Slot is a named value", Find(legends, "--type", "LGDI", "--where", "LegendaryMods.Slot has Second"));
    }

    /// <summary>A legendary item with a mod in its fourth slot (3).</summary>
    static Game Legends() => Mod(b => b.Mod.LegendaryItems.AddNew("M_Legend").LegendaryMods = [new LegendaryMod { Slot = LegendaryItem.StarSlot.Fourth }]);

    /// <summary>A misspelled name in a filter is refused with the ones that exist, as before these sets stopped being flags. Names and numbers still work.</summary>
    [Fact]
    public void A_filter_with_a_value_that_doesnt_exist_is_refused()
    {
        using var game = Spells();
        const string Gone = "Type has no value \"Illness\". Its values: Spell, Disease, Power, LesserPower, Ability, Poison, Addiction, Voice";
        foreach (var op in new[] { "=", "!=" })
        {
            var found = Find(game, "--type", "SPEL", "--where", $"Type {op} Illness");
            Assert.Contains(Gone, found);
            Assert.Contains("RESULT: CANNOT CHECK", found);
        }
        No(game, Gone, "The filters are the ones of", "--type", "SPEL", "--where", "Type = Illness", "--set", "Type=Disease");
        // only spaces are no value either, not the value 0 (Spell, and a cast type's ConstantEffect)
        foreach (var op in new[] { "=", "!=" }) Assert.Contains("RESULT: CANNOT CHECK", Find(game, "--type", "SPEL", "--where", $"Type {op} \" \""));
        No(game, "Type has no value \" \"", "The filters are the ones of", "--type", "SPEL", "--where", "Type != \" \"", "--set", "Type=Disease");
        Assert.Contains("RESULT: FOUND 2 records", Find(game, "--type", "SPEL", "--where", "CastType = 0"));
        Assert.Contains("RESULT: NOT FOUND", Find(game, "--type", "SPEL", "--where", "CastType = \" \""));
        var (code, _, stderr) = EditListFixTests.Edit(game, "--type", "SPEL", "--set", "Type=  ");
        Assert.True(code == 2 && stderr.Contains("has nothing after the =") && !File.Exists(New(game)), stderr);
        No(game, "Type has no value", "", "--type", "SPEL", "--set", "Type=\" \"");
        foreach (var right in new[] { "ability", "4", "0x4" }) Assert.Contains("RESULT: FOUND 1 record", Find(game, "--type", "SPEL", "--where", "Type = " + right));
        using var legends = Legends();
        Assert.Contains("LegendaryMods.Slot has no value \"Foo\". Its values: First, Second, Third, Fourth, Fifth", Find(legends, "--type", "LGDI", "--where", "LegendaryMods.Slot = Foo"));
        Assert.Contains("RESULT: FOUND 1 record", Find(legends, "--type", "LGDI", "--where", "LegendaryMods.Slot = Fourth"));
    }

    /// <summary>A faction flag that the names audit left open.</summary>
    [Fact]
    public void A_flag_whose_name_is_open_is_refused_with_its_number()
    {
        using var game = Mod(b => b.Mod.Factions.AddNew("M_Fact"));
        No(game, $"FACT's Flags shows 0x{(uint)Faction.FactionFlag.HiddenFromPC:X} as HiddenFromPC, but that name isn't proven for Starfield", $"--add-to \"Flags=0x{(uint)Faction.FactionFlag.HiddenFromPC:X}\"", "--type", "FACT", "--add-to", "Flags=HiddenFromPC");
    }

    /// <summary>The library reads some sets as signed numbers, so the highest bit makes one negative: a planet's PlayerKnowledge is 0x80000000 in Starfield.esm.</summary>
    [Fact]
    public void The_highest_bit_is_a_bit_like_the_others()
    {
        using var game = Mod(b => b.Mod.Planets.AddNew("M_Planet").PlayerKnowledge = (Planet.PlayerKnowledgeFlag)unchecked((int)0x80000000));
        Assert.Contains("PlayerKnowledge: 0x80000000", Find(game, "--type", "PNDT", "--where", "PlayerKnowledge has 0x80000000"));
        var stdout = EditListFixTests.Ok(game, "--type", "PNDT", "--where", "PlayerKnowledge = 0x80000000", "--add-to", "PlayerKnowledge=0x2");
        Assert.Equal(unchecked((int)0x80000002), Read<IPlanetGetter, int>(game, "M_Planet", p => (int)p.PlayerKnowledge!.Value));
    }

    // ---- what isn't in the file

    [Theory]
    [InlineData("QuestSubGroupTriggerSpecs.AllRecordTypes.Type=1", "QuestSubGroupTriggerSpecs.AllRecordTypes.Type isn't stored in the record.")]
    [InlineData("VirtualMachineAdapter.Version=5", "says how other data in the record is stored")]
    [InlineData("Stages.Flags=1", "QUST's Stages.Flags is in a list, where a record can have several, and --set changes one value of a record.")]
    public void Fields_that_only_describe_the_record_are_refused(string set, string reason)
    {
        using var game = Mod(b => b.Mod.Quests.AddNew("M_Quest"));
        No(game, reason, "", "--type", "QUST", "--set", set);
    }

    // ---- find and --where

    /// <summary>One record, by FormKey or by EditorID, for find and for edit.</summary>
    [Theory]
    [InlineData("FormKey = 000802:Mod.esm")]
    [InlineData("formkey = 000802:mod.esm")]
    [InlineData("EditorID = M_Two")]
    public void Where_names_one_record(string where)
    {
        using var game = Npcs();
        var found = Find(game, "--type", "NPC_", "--where", where);
        Assert.Contains("M_Two [000802:Mod.esm]", found);
        Assert.Contains("RESULT: FOUND 1 record", found);
        Assert.Contains("; 1 record changed; ", EditListFixTests.Ok(game, "--type", "NPC_", "--where", where, "--add-to", "Flags=Unique"));
        Assert.Equal(0x40000022u, Flags(game, "M_Two"));
    }

    [Fact]
    public void Finds_help_names_both_new_filters()
    {
        var help = ExeTests.RunSplit("find", "--help").Stdout;
        Assert.Contains("FormKey = 000800:MyMod.esm", help);
        Assert.Contains("Flags has 0x40000000", help);
    }

    [Theory]
    [InlineData("FormKey ~ 0008")]
    [InlineData("FormKey = M_Two")]
    public void A_FormKey_filter_that_names_no_record_is_refused(string where)
    {
        using var game = Npcs();
        Assert.Contains("FormKey needs = or != and a FormKey, for example --where \"FormKey = 000800:MyMod.esm\"", Find(game, "--type", "NPC_", "--where", where));
    }

    /// <summary>What find shows for a value is what --where takes, a bit without a name included.</summary>
    [Theory]
    [InlineData("Flags = Essential, 0x40000000")]
    [InlineData("Flags = 0x40000002")]
    [InlineData("Flags = 1073741826")]
    [InlineData("Flags has 0x40000000")]
    public void Find_shows_and_takes_the_same_names(string where)
    {
        using var game = Npcs();
        Assert.Contains("RESULT: FOUND 1 record", Find(game, "--type", "NPC_", "--where", where));
        Assert.Matches(@"(?m)^ *Flags: Essential, 0x40000000\r?$", Find(game, "M_Two", "--full"));
        Assert.Matches(@"(?m)^ *Flags: Essential, 0x40000000\r?$", Find(game, "M_Two"));
        Assert.Contains("\"Flags\": \"Essential, 0x40000000\"", Find(game, "M_Two", "--json"));
    }

    /// <summary>Every field that find --full --json names is one that --set knows, or is refused by its name.</summary>
    [Fact]
    public void Every_field_that_find_names_is_known_to_set()
    {
        using var game = Mod(b =>
        {
            var npc = b.Mod.Npcs.AddNew("M_All");
            (npc.Name, npc.Flags, npc.Keywords) = ("All", Npc.Flag.Unique, [Keyword("000800:Mod.esm")]);
            npc.Weight = new() { Thin = 0.5f, Muscular = 0.25f };
            npc.VirtualMachineAdapter = new() { Scripts = [new() { Name = "Mod:Script", Properties = [new ScriptIntProperty { Name = "Count", Data = 3 }] }] };
        });
        var json = Find(game, "M_All", "--full", "--json");
        var match = JsonDocument.Parse(json[json.IndexOf('{')..(json.LastIndexOf('}') + 1)]).RootElement.GetProperty("matches")[0];
        var names = new List<string>();
        foreach (var f in match.GetProperty("fields").EnumerateObject())
        {
            names.Add(f.Name);
            if (f.Value.GetString() is ['{', ..] parts) names.AddRange(System.Text.RegularExpressions.Regex.Matches(parts, @"(?<=[{ ])(\w+)=").Select(m => $"{f.Name}.{m.Groups[1].Value}"));
        }
        Assert.Contains("Weight.Thin", names);
        Assert.Contains("VirtualMachineAdapter.Version", names);
        Assert.True(names.Count > 8, string.Join(" ", names));
        foreach (var name in names)
        {
            var (o, e) = (new StringWriter(), new StringWriter());
            EditCommand.Run([Input(game), "--data", game.Data, "--quiet", "--type", "NPC_", "--set", name + "=1", "--preview"], "9.9.9", "byline", o, e);
            Assert.DoesNotContain("has no field", e.ToString());
            Assert.DoesNotContain("has no part", e.ToString());
            Assert.True(o.ToString().Contains("RESULT: PREVIEW") || e.ToString().Contains(name.Split('.')[0]), $"{name}: {o}{e}");
        }
    }
}
