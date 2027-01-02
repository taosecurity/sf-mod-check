// `edit --make-partial <record>` (0.44.0): an override becomes a partial form that sets only what it changes, for the four kinds of record of which
// the official plugins have partial forms, and nothing that they don't do is made. Made-up plugins only; no game data.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.EditListFixTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class MakePartialTests
{
    static FormKey Key(uint id) => new(ModKey.FromFileName("Land.esm"), id);
    static FormLink<T> To<T>(uint id) where T : class, IMajorRecordGetter => new(Key(id));

    /// <summary>Land.esm has a place, a quest, a world and a room with every field that the tests need; Mod.esm overrides each with a full copy, which change
    /// then alters. The quest has a topic of the mod's own, and the room an object.</summary>
    static Game Lands(Action<Location, Quest, Worldspace, Cell>? change = null, Action<StarfieldMod>? more = null)
    {
        var game = new Game();
        game.Mod("Land.esm", PluginStyle.Full, b => Fill(b.Mod, null));
        game.Mod("Mod.esm", PluginStyle.Full, b => { Fill(b.Mod, change ?? ((_, _, _, _) => { })); more?.Invoke(b.Mod); }, ["Land.esm"]);
        return game;
    }

    static void Fill(StarfieldMod mod, Action<Location, Quest, Worldspace, Cell>? change)
    {
        var place = new Location(Key(0x801), StarfieldRelease.Starfield) { EditorID = "L_Place", Name = "The place", Keywords = [new FormLink<IKeywordGetter>(FormKey.Factory("000801:Base.esm"))] };
        var quest = new Quest(Key(0x802), StarfieldRelease.Starfield)
        {
            EditorID = "L_Quest", Name = "The quest", Stages = [new QuestStage { Index = 10 }],
            VirtualMachineAdapter = new QuestAdapter { Scripts = [new ScriptEntry { Name = "L:Script", Properties = [new ScriptIntProperty { Name = "Count", Data = 2 }] }] },
        };
        var world = new Worldspace(Key(0x803), StarfieldRelease.Starfield) { EditorID = "L_World", Name = "The world", ObjectBoundsMin = new P2Float(-1, -1), ObjectBoundsMax = new P2Float(1, 1), Components = [new WorldSpaceOverlayComponent { SNAM = new byte[] { 1, 2, 3, 4 }, PNAM = new byte[] { 5, 6, 7, 8 } }] };
        var room = new Cell(Key(0x804), StarfieldRelease.Starfield) { EditorID = "L_Room", Name = "The room", Flags = Cell.Flag.IsInteriorCell, WaterHeight = 3 };
        if (change != null)
        {
            quest.DialogTopics.Add(new DialogTopic(mod) { EditorID = "M_Topic" });
            room.Temporary.Add(new PlacedObject(mod) { EditorID = "M_Ref", Base = new FormLinkNullable<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")) });
            change(place, quest, world, room);
        }
        else place.MasterUniqueNpcs = [new LocationCellUnique { Actor = To<INpcGetter>(0x805), Ref = To<IPlacedNpcGetter>(0x806), Location = To<ILocationGetter>(0x801) }];
        mod.Locations.Add(place);
        mod.Quests.Add(quest);
        mod.Worldspaces.Add(world);
        mod.Cells.Add(new CellBlock { SubBlocks = [new CellSubBlock { Cells = [room] }] });
    }

    static LocationCellUnique Someone => new() { Actor = To<INpcGetter>(0x805), Ref = To<IPlacedNpcGetter>(0x806), Location = To<ILocationGetter>(0x801) };

    static string Fields(Game game, string record) => string.Join(" ", Record(New(game), record).Subrecords().Select(s => s.Sig));

    [Fact]
    public void An_override_keeps_only_what_it_changes()
    {
        using var game = Lands((place, _, world, _) =>
        {
            place.AddedUniqueNpcs = [Someone];
            world.ObjectBoundsMax = new P2Float(9, 9);
        });
        var said = Ok(game, "--make-partial", "L_Place", "--make-partial", "L_Quest", "--make-partial", "L_World", "--make-partial", "L_Room");
        Assert.Contains("4 overrides made partial forms", said);
        Assert.Matches(@"make-partial .*LCTN L_Place .* is a partial form now: it changes AddedUniqueNpcs; \d+ of \d+ subrecords left to its master \(it holds EDID, ACUN\)", said);
        Assert.Contains("it changes no field of its master's", said);
        Assert.Contains("(it holds EDID, its components, NAM0, NAM9)", said);
        Assert.Equal(("EDID ACUN", "EDID VMAD", "EDID BFCB SNAM PNAM BFCE NAM0 NAM9", "EDID"), (Fields(game, "L_Place"), Fields(game, "L_Quest"), Fields(game, "L_World"), Fields(game, "L_Room")));
        foreach (var r in new[] { "L_Place", "L_Quest", "L_World", "L_Room" })
            Assert.Equal(Record(Input(game), r).Flags | FieldCompare.PartialFormFlag, Record(New(game), r).Flags);
        // what belongs to them stays as it was
        foreach (var r in new[] { "M_Topic", "M_Ref" }) Assert.Equal(Record(Input(game), r).Bytes.ToArray(), Record(New(game), r).Bytes.ToArray());

        File.Move(New(game), Input(game), true);
        var (code, o, e) = ExeTests.RunSplit(["find", "L_World", "--data", game.Data, "--plugin", Input(game), "--quiet"]);
        Assert.True(code == 0, o + e);
        Assert.Contains("\"The world\"", o);
        Assert.True(o.Contains("the partial form in Mod.esm sets: Components, ObjectBoundsMin, ObjectBoundsMax"), o);
    }

    /// <summary>Nobody has loaded such a record in the game, and whoever makes one is told so, once for a run (user, 2027-01-01).</summary>
    [Fact]
    public void A_note_says_that_such_a_record_wasnt_tried_in_the_game()
    {
        using var game = Lands();
        const string note = "a record that --make-partial makes hasn't been tried in the game yet, so try it on a copy of a save first.";
        string[] both = ["--make-partial", "L_Place", "--make-partial", "L_World"];
        Assert.Equal(2, Ok(game, both).Split("NOTE: " + note).Length);
        File.Delete(New(game));
        var (_, o, _) = Edit(game, [.. both, "--json"]);
        using var json = JsonDocument.Parse(o[..(o.LastIndexOf('}') + 1)]);
        Assert.Equal(note, Assert.Single(json.RootElement.GetProperty("notes").EnumerateArray()).GetString());
    }

    [Fact]
    public void The_json_has_what_it_sets()
    {
        using var game = Lands((place, _, _, _) => place.AddedUniqueNpcs = [Someone]);
        var (code, o, e) = Edit(game, "--make-partial", "L_Place", "--json");
        Assert.True(code == 0, o + e);
        using var json = JsonDocument.Parse(o[..(o.LastIndexOf('}') + 1)]);
        var edit = Assert.Single(json.RootElement.GetProperty("edits").EnumerateArray());
        Assert.Equal(("LCTN", "L_Place", "AddedUniqueNpcs"), (edit.GetProperty("type").GetString(), edit.GetProperty("editorId").GetString(), Assert.Single(edit.GetProperty("sets").EnumerateArray()).GetString()));
        Assert.True(edit.GetProperty("leftOut").GetInt32() > 0);
    }

    public static TheoryData<string, string> Bad => new()
    {
        { "L_Place", "changes Name, and no official partial form of this type does that" },
        { "L_Quest", "changes Name, and no official partial form of this type changes a field" },
        { "L_World", "has no Name, and its masters do. A partial form can't take a field away" },
        { "L_Room", "changes WaterHeight, and no official partial form of this type changes a field" },
        { "B_Misc", "can't be a partial form: in the official plugins only cells, locations, quests and worldspaces are" },
        { "M_Own", "is Mod.esm's own record, and a partial form needs an earlier copy" },
        { "M_Ref", "can't be a partial form" },
    };

    [Theory, MemberData(nameof(Bad))]
    public void What_no_official_form_does_is_refused(string record, string why)
    {
        using var game = Lands((place, quest, world, room) => { place.Name = "Another"; quest.Name = "Another"; world.Name = null; room.WaterHeight = 0; }, m =>
        {
            m.Locations.AddNew("M_Own");
            m.MiscItems.Add(new MiscItem(FormKey.Factory("000800:Base.esm"), StarfieldRelease.Starfield) { EditorID = "B_Misc", Value = 7 });
        });
        var (code, o, e) = Edit(game, "--make-partial", record);
        Assert.True(code == 2, o + e);
        Assert.Contains(why, o + e);
        Assert.False(File.Exists(New(game)));
    }

    static List<ObjectProperty> Props => [new ObjectProperty { ActorValue = new FormLink<IActorValueInformationGetter>(Key(0x807)), Value = 4 }];

    /// <summary>A location's two lists of properties have one name in the file, so the form must have something that tells them apart.</summary>
    [Fact]
    public void A_location_with_its_own_properties_needs_a_reference_list()
    {
        using (var game = Lands((place, _, _, _) => { place.Properties = [.. Props]; place.AddedUniqueNpcs = [Someone]; }))
        {
            Assert.Contains("it changes Properties, AddedUniqueNpcs", Ok(game, "--make-partial", "L_Place"));
            Assert.Equal("EDID PRPS ACUN", Fields(game, "L_Place"));
        }
        using var alone = Lands((place, _, _, _) => place.Properties = [.. Props]);
        var (code, o, e) = Edit(alone, "--make-partial", "L_Place");
        Assert.True(code == 2, o + e);
        Assert.Contains("nothing in a partial form tells which one it sets", o + e);
    }

    [Fact]
    public void A_partial_form_a_deleted_copy_and_a_record_named_twice_are_refused()
    {
        using var game = Lands((place, _, _, room) => { place.MajorRecordFlagsRaw |= (int)FieldCompare.PartialFormFlag; room.IsDeleted = true; });
        Assert.Contains("is a partial form already", Edit(game, "--make-partial", "L_Place").Stderr);
        Assert.Contains("is marked deleted", Edit(game, "--make-partial", "000804:Land.esm").Stderr);
        Assert.Contains("is named by more than one --make-partial", Edit(game, "--make-partial", "L_World", "--make-partial", "000803:Land.esm").Stderr);
    }

    /// <summary>The game doesn't use the script property values of a partial quest.</summary>
    [Fact]
    public void A_quest_with_another_script_value_is_refused()
    {
        using var game = Lands((_, quest, _, _) => ((ScriptIntProperty)quest.VirtualMachineAdapter!.Scripts[0].Properties[0]).Data = 3);
        var (code, o, e) = Edit(game, "--make-partial", "L_Quest");
        Assert.True(code == 2, o + e);
        Assert.Contains("changes VirtualMachineAdapter, and no official partial form", o + e);
    }

    [Fact]
    public void A_cell_with_another_header_flag_is_refused()
    {
        using var game = Lands((_, _, _, room) => room.MajorRecordFlagsRaw |= 0x400);
        Assert.Contains("changes the header's flags", Edit(game, "--make-partial", "L_Room").Stderr);
    }

    /// <summary>The value comes back from the new file with the masters under it, or nothing is kept.</summary>
    [Fact]
    public void A_bad_write_isnt_kept()
    {
        using var game = Lands((_, _, world, _) => world.ObjectBoundsMax = new P2Float(9, 9));
        EditProof.CorruptForTest = b => { b[b.AsSpan().IndexOf("NAM9"u8) + 7] ^= 1; return b; };
        try
        {
            var (code, o, _) = Edit(game, "--make-partial", "L_World");
            Assert.Equal(1, code);
            Assert.True(o.Contains("would have another ObjectBoundsMax as a partial form"), o);
        }
        finally { EditProof.CorruptForTest = null; }
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>Changes the stored fields of one record of a plugin.</summary>
    static void Raw(Game game, string plugin, uint id, Action<List<(string Type, byte[] Data)>> change)
    {
        var path = Path.Combine(game.Data, plugin);
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, _) => new PluginEdit.RecordChange(rec.FormId, body =>
        {
            var fields = Subrecords.Parse(body, out var _);
            if (rec.FormId == id) change(fields);
            return PluginEdit.PackFields(fields);
        }) { Flags = rec.Flags }));
    }

    /// <summary>Land.esm, Dlc.esm with a partial form of each of its four records that holds the EditorID, and Mod.esm with full overrides on both. unknown: a field that the library doesn't know, in
    /// the place of Land.esm, Dlc.esm and Mod.esm (null: it has none).</summary>
    static Game OnPartial(byte? land, byte? dlc, byte? mod, Action<Location, Quest, Worldspace, Cell>? change = null)
    {
        var game = new Game();
        game.Mod("Land.esm", PluginStyle.Full, b => Fill(b.Mod, null));
        game.Mod("Dlc.esm", PluginStyle.Full, b => Fill(b.Mod, (place, quest, world, room) =>
        {
            quest.DialogTopics.Clear(); room.Temporary.Clear();
            foreach (var r in new IMajorRecord[] { place, quest, world, room }) r.MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag;
        }), ["Land.esm"]);
        foreach (var id in new uint[] { 0x01000801, 0x01000802, 0x01000803, 0x01000804 }) Raw(game, "Dlc.esm", id, f => f.RemoveAll(x => x.Type != "EDID"));
        game.Mod("Mod.esm", PluginStyle.Full, b => Fill(b.Mod, change ?? ((_, _, _, _) => { })), ["Land.esm", "Dlc.esm"]);
        foreach (var (plugin, value) in new[] { ("Land.esm", land), ("Dlc.esm", dlc), ("Mod.esm", mod) })
            if (value is { } v) Raw(game, plugin, 0x01000801, f => f.Add(("ZZZZ", [v, 2, 3, 4])));
        return game;
    }

    /// <summary>The newest master's copy is a partial form, which leaves most fields to the one before it: what the override has of those is no change.</summary>
    [Fact]
    public void A_partial_form_among_the_masters_makes_no_change_of_what_it_leaves_out()
    {
        using var game = OnPartial(1, null, 1);
        Assert.Contains("4 overrides made partial forms", Ok(game, "--make-partial", "L_Place", "--make-partial", "L_Quest", "--make-partial", "L_World", "--make-partial", "L_Room"));
        Assert.Equal("EDID", Fields(game, "L_Place"));
    }

    [Theory]
    [InlineData(1, null, null)]   // the override takes it out, and a partial form would bring it back
    [InlineData(1, null, 2)]
    [InlineData(1, 2, 2)]         // the master's partial form sets it
    [InlineData(1, 2, 1)]
    public void A_field_that_the_library_does_not_know_and_that_a_partial_form_would_lose_is_refused(int land, int? dlc, int? mod)
    {
        using var game = OnPartial((byte)land, (byte?)dlc, (byte?)mod);
        var (code, o, e) = Edit(game, "--make-partial", "L_Place");
        Assert.True(code == 2, o + e);
        Assert.Contains("ZZZZ", o + e);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>A component that the library doesn't know is kept with the others, and the proof reads its bytes.</summary>
    [Fact]
    public void The_proof_looks_at_a_component_that_the_library_does_not_know()
    {
        using var game = Lands();
        foreach (var plugin in new[] { "Land.esm", "Mod.esm" })
            Raw(game, plugin, 0x01000803, f => f.InsertRange(f.FindIndex(x => x.Type == "BFCB"), [("BFCB", [.. "MadeUp_Component"u8, 0]), ("ZZZZ", [11, 12, 13, 14]), ("BFCE", [])]));
        Ok(game, "--make-partial", "L_World");
        Assert.Equal("EDID BFCB ZZZZ BFCE BFCB SNAM PNAM BFCE NAM0 NAM9", Fields(game, "L_World"));
        File.Delete(New(game));
        EditProof.CorruptForTest = b => { b[b.AsSpan().IndexOf("ZZZZ"u8) + 7] ^= 1; return b; };
        try
        {
            var (code, o, _) = Edit(game, "--make-partial", "L_World");
            Assert.True(code == 1, o);
            Assert.Contains("ZZZZ", o);
        }
        finally { EditProof.CorruptForTest = null; }
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>A full copy between the two took the list away, and the override brings it back.</summary>
    [Fact]
    public void A_list_that_a_later_master_took_out_is_kept_when_the_override_has_it()
    {
        using var game = new Game();
        game.Mod("Land.esm", PluginStyle.Full, b => { Fill(b.Mod, null); b.Mod.Locations.First().AddedUniqueNpcs = [Someone]; });
        game.Mod("Mid.esm", PluginStyle.Full, b => Fill(b.Mod, (_, quest, _, room) => { quest.DialogTopics.Clear(); room.Temporary.Clear(); }), ["Land.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b => Fill(b.Mod, (place, _, _, _) => place.AddedUniqueNpcs = [Someone]), ["Land.esm", "Mid.esm"]);
        Ok(game, "--make-partial", "L_Place");
        Assert.Equal("EDID ACUN", Fields(game, "L_Place"));
    }

    /// <summary>Makes a plugin localized, with a table of names in each language.</summary>
    static void Localize(Game game, string plugin, params (string Language, string Place)[] tables)
    {
        foreach (var id in new uint[] { 0x01000801, 0x01000802, 0x01000803, 0x01000804 })
            Raw(game, plugin, id, f => { for (int i = 0; i < f.Count; i++) if (f[i].Type == "FULL") f[i] = ("FULL", BitConverter.GetBytes(id & 0xFFF)); });
        var path = Path.Combine(game.Data, plugin);
        var bytes = File.ReadAllBytes(path);
        bytes[8] |= 0x80;
        File.WriteAllBytes(path, bytes);
        foreach (var (language, place) in tables)
        {
            using var table = new BinaryWriter(File.Create(Path.Combine(Directory.CreateDirectory(Path.Combine(game.Data, "Strings")).FullName, $"{Path.GetFileNameWithoutExtension(plugin)}_{language}.STRINGS")));
            var texts = new[] { (0x801, place), (0x802, "q " + language), (0x803, "w " + language), (0x804, "r " + language) }.Select(t => (t.Item1, Text: System.Text.Encoding.UTF8.GetBytes(t.Item2 + "\0"))).ToList();
            table.Write(texts.Count);
            table.Write(texts.Sum(t => t.Text.Length));
            int at = 0;
            foreach (var (id, text) in texts) { table.Write(id); table.Write(at); at += text.Length; }
            foreach (var (_, text) in texts) table.Write(text);
        }
    }

    /// <summary>A text that differs in another language than English is a change too.</summary>
    [Theory]
    [InlineData("Le lieu", true)]
    [InlineData("Un autre", false)]
    public void A_translation_that_differs_is_a_change(string french, bool right)
    {
        using var game = Lands();
        Localize(game, "Land.esm", ("en", "The place"), ("fr", "Le lieu"));
        Localize(game, "Mod.esm", ("en", "The place"), ("fr", french));
        var (code, o, e) = Edit(game, "--make-partial", "L_Place");
        Assert.True(code == (right ? 0 : 2), o + e);
        if (!right) Assert.Contains("changes Name in French", o + e);
    }

    /// <summary>A plugin that isn't localized has one text for every language, and it is compared with its master's English one.</summary>
    [Fact]
    public void One_text_for_every_language_is_compared_with_the_english_one()
    {
        using var game = Lands();
        Localize(game, "Land.esm", ("en", "The place"), ("fr", "Le lieu"));
        Ok(game, "--make-partial", "L_Place");
    }

    [Fact]
    public void A_record_without_an_EditorID_is_refused()
    {
        using var game = Lands();
        foreach (var plugin in new[] { "Land.esm", "Mod.esm" }) Raw(game, plugin, 0x01000804, f => f.RemoveAll(x => x.Type == "EDID"));
        var (code, o, e) = Edit(game, "--make-partial", "000804:Land.esm");
        Assert.True(code == 2, o + e);
        Assert.Contains("has no EditorID, and every official partial form has one", o + e);
    }

    [Fact]
    public void A_record_of_another_type_in_a_master_is_named()
    {
        using var game = new Game();
        Location Place() => new(FormKey.Factory("000800:Base.esm"), StarfieldRelease.Starfield) { EditorID = "B_Place", Name = "x" };
        game.Mod("Land.esm", PluginStyle.Full, b => b.Mod.Locations.Add(Place()));
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.Locations.Add(Place()), ["Land.esm"]);
        var (code, o, e) = Edit(game, "--make-partial", "B_Place");
        Assert.True(code == 2, o + e);
        Assert.Contains("is another type of record in Base.esm (MISC)", o + e);
    }

    [Fact]
    public void Its_help_names_what_it_takes() =>
        Assert.Equal("a record the plugin overrides (EditorID or FormKey)", EditCommand.Spec.Options.Single(x => x.Name == MakePartial.Option).What);

    static void NotMade(Game game, string record, string why)
    {
        var (code, o, e) = Edit(game, "--make-partial", record);
        Assert.True(code == 2, o + e);
        Assert.Contains(why, o + e);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>A location's LCUR is one more of the lists that only the plugin that the location is from holds, and an empty list is the same as none. It is seen in real mods (review, round 1).</summary>
    [Theory]
    [InlineData(0, null)]
    [InlineData(1, null)]
    [InlineData(null, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    public void A_list_of_the_locations_own_plugin_may_be_left_out(int? land, int? mod)
    {
        using var game = CellUnique(land, mod);
        Assert.Contains("it changes no field of its master's", Ok(game, "--make-partial", "L_Place"));
        Assert.Equal("EDID", Fields(game, "L_Place"));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(0, 1)]
    [InlineData(null, 1)]
    public void Another_list_of_cell_references_is_a_change(int? land, int? mod)
    {
        using var game = CellUnique(land, mod);
        NotMade(game, "L_Place", "changes LocationCellUniqueReferences, and no official partial form of this type does that");
    }

    /// <summary>The place has a LCUR with so many entries of 12 bytes, or none.</summary>
    static Game CellUnique(int? land, int? mod)
    {
        var game = Lands();
        foreach (var (plugin, count) in new[] { ("Land.esm", land), ("Mod.esm", mod) })
            if (count is { } n)
                Raw(game, plugin, 0x01000801, fields => fields.Insert(1, ("LCUR", [.. Enumerable.Range(0, n * 12).Select(i => (byte)(i % 4 == 0 ? 1 + i / 12 : 0))])));
        return game;
    }

    /// <summary>The Creation Kit writes a quest's scripts, properties, fragments and aliases in another order when it saves. It is seen in real mods (review, round 1).</summary>
    [Fact]
    public void Script_data_in_another_order_is_no_change()
    {
        using var game = Scripted(data =>
        {
            static void FirstGoesLast<T>(IList<T> list) { var first = list[0]; list.RemoveAt(0); list.Add(first); }   // two of one name stay in their order
            FirstGoesLast(data.Scripts);
            foreach (var s in data.Scripts) s.Properties.Reverse();
            data.Script.Properties.Reverse();
            data.Fragments.Reverse();
            FirstGoesLast(data.Aliases);
            foreach (var a in data.Aliases) a.Scripts.Reverse();
            foreach (var s in data.Scripts.SelectMany(s => s.Properties).OfType<ScriptStructListProperty>().SelectMany(l => l.Structs)) s.Members.Reverse();
        });
        Assert.Contains("it changes no field of its master's", Ok(game, "--make-partial", "L_Quest"));
        Assert.Equal("EDID VMAD", Fields(game, "L_Quest"));
        byte[] Data(string path) => Record(path, "L_Quest").Subrecords().Single(s => s.Sig == "VMAD").Data.ToArray();
        Assert.Equal(Data(Input(game)), Data(New(game)));
        Assert.NotEqual(Data(Path.Combine(game.Data, "Land.esm")), Data(New(game)));
    }

    /// <summary>By name, so that the list of tests can hold the cases.</summary>
    static readonly Dictionary<string, Action<QuestAdapter>> ScriptChanges = new()
    {
        ["the entries of an array"] = d => ((ScriptIntListProperty)d.Scripts[0].Properties[1]).Data.Reverse(),
        ["the structs of an array"] = d => ((ScriptStructListProperty)d.Scripts[0].Properties[2]).Structs.Reverse(),
        ["a value"] = d => ((ScriptIntProperty)d.Scripts[0].Properties[0]).Data = 9,
        ["two scripts of one name"] = d => (d.Scripts[1], d.Scripts[2]) = (d.Scripts[2], d.Scripts[1]),
        ["one of two scripts of one name twice"] = d => d.Scripts[2] = d.Scripts[1].DeepCopy(),
        ["the values of two scripts"] = d => (d.Scripts[0].Name, d.Scripts[1].Name) = (d.Scripts[1].Name, d.Scripts[0].Name),
        ["a script left out"] = d => d.Scripts.RemoveAt(1),
        ["a fragment's stage"] = d => d.Fragments[0].Stage = 30,
        ["a fragment twice"] = d => d.Fragments[1] = d.Fragments[0].DeepCopy(),
        ["the scripts of two aliases"] = d => (d.Aliases[0].Property.Alias, d.Aliases[1].Property.Alias) = (d.Aliases[1].Property.Alias, d.Aliases[0].Property.Alias),
        ["two entries of one alias"] = d => (d.Aliases[1], d.Aliases[2]) = (d.Aliases[2], d.Aliases[1]),
        ["an alias script's value"] = d => ((ScriptIntProperty)d.Aliases[0].Scripts[0].Properties[0]).Data = 9,
    };

    public static TheoryData<string> NamesOfScriptChanges => [.. ScriptChanges.Keys];

    [Theory]
    [MemberData(nameof(NamesOfScriptChanges))]
    public void Other_script_data_is_a_change(string what)
    {
        using var game = Scripted(ScriptChanges[what]);
        NotMade(game, "L_Quest", "changes VirtualMachineAdapter, and no official partial form of this type changes a field");
    }

    /// <summary>Both plugins have a quest with this script data, and the mod's is altered.</summary>
    static Game Scripted(Action<QuestAdapter> change)
    {
        static ScriptProperty Int(string name, int value) => new ScriptIntProperty { Name = name, Data = value };
        static ScriptEntry Script(string name, params ScriptProperty[] properties) => new() { Name = name, Properties = [.. properties] };
        static ScriptEntryStructs Struct(int a, int b) => new() { Members = [Int("A", a), Int("B", b)] };
        static QuestScriptFragment Fragment(ushort stage) => new() { Stage = stage, ScriptName = "L:Fragments", FragmentName = $"Fragment_Stage_{stage:0000}_Item_00" };
        static QuestFragmentAlias Alias(short number, int value) => new()
        {
            Property = new ScriptObjectProperty { Object = To<IStarfieldMajorRecordGetter>(0x802), Alias = number }, Scripts = [Script("L:AliasScript", Int("Count", value)), Script("L:OtherAlias")],
        };
        static QuestAdapter Data() => new()
        {
            Scripts = [Script("L:Script", Int("Count", 2), new ScriptIntListProperty { Name = "Numbers", Data = [1, 2] }, new ScriptStructListProperty { Name = "Structs", Structs = [Struct(1, 2), Struct(3, 4)] }),
                Script("L:Twice", Int("Count", 3)), Script("L:Twice", Int("Count", 4))],
            Script = Script("L:Fragments", Int("X", 1), Int("Y", 2)),
            Fragments = [Fragment(10), Fragment(20)],
            Aliases = [Alias(1, 5), Alias(2, 6), Alias(2, 7)],
        };
        var game = new Game();
        game.Mod("Land.esm", PluginStyle.Full, b => { Fill(b.Mod, null); b.Mod.Quests.Single().VirtualMachineAdapter = Data(); });
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            var data = Data();
            change(data);
            Fill(b.Mod, (_, quest, _, _) => quest.VirtualMachineAdapter = data);
        }, ["Land.esm"]);
        return game;
    }

    /// <summary>All 39 official partial cells are interiors without a place in a grid (review, round 1).</summary>
    [Theory]
    [InlineData(false, true, "is an exterior cell")]
    [InlineData(false, false, "is an exterior cell")]
    [InlineData(true, true, "has a place in a worldspace's grid (XCLC)")]
    public void A_cell_that_is_no_interior_is_refused(bool interior, bool grid, string why)
    {
        using var game = Lands();
        foreach (var plugin in new[] { "Land.esm", "Mod.esm" })
            Raw(game, plugin, 0x01000804, fields =>
            {
                int at = fields.FindIndex(f => f.Type == "DATA");
                if (!interior) fields[at].Data[0] &= 0xFE;
                if (grid) fields.Insert(at + 1, ("XCLC", new byte[12]));
            });
        NotMade(game, "L_Room", why + ", and every official partial cell is an interior without one");
    }

    [Fact]
    public void It_goes_last()
    {
        Assert.Null(EditCommand.Parse(["Mod.esm", "--make-partial", "L_Place", "--type", "LCTN", "--set", "Name=New"], out var error, out _));
        Assert.Contains("run edit with --set first, then again on the new file with --make-partial", error);
    }
}
