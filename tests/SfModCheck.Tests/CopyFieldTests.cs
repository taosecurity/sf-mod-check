// 0.42.0: `edit --copy-field "<field>=<record>"`, and `--set "EditorID=<name>"` for one record (CopyField.cs). Made-up plugins; the script copy and the rename
// were first made in released mods.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class CopyFieldTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");

    static VirtualMachineAdapter Script(IFormLinkGetter<IStarfieldMajorRecordGetter> item, int count) => new()
    {
        Scripts = [new ScriptEntry { Name = "MyMod:Box", Properties = [new ScriptObjectProperty { Name = "Item", Object = item.FormKey.ToLink<IStarfieldMajorRecordGetter>(), Alias = -1 }, new ScriptIntProperty { Name = "Count", Data = count }] }],
    };

    static Game Boxes(PluginStyle style = PluginStyle.Full)
    {
        var game = new Game();
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(2);
            var item = b.Mod.MiscItems.AddNew("M_Item");
            (item.Name, item.Weight, item.Keywords) = ("Item", 2, [b.Mod.Keywords.First().ToLink<IKeywordGetter>()]);
            var box = b.Mod.Containers.AddNew("M_BoxA");
            (box.Name, box.VirtualMachineAdapter, box.Model) = ("Box A", Script(item.ToLink<IStarfieldMajorRecordGetter>(), 3), new Model { File = @"MyMod\A.nif" });
            b.Mod.Containers.AddNew("M_BoxB").Name = "Box B";
            b.Mod.Containers.AddNew("M_BoxC").VirtualMachineAdapter = Script(b.Mod.Keywords.First().ToLink<IStarfieldMajorRecordGetter>(), 1);
            b.Mod.Doors.AddNew("M_Door");
            b.Mod.MiscItems.AddNew("M_Plain").Weight = 1;
            b.Mod.VoiceTypes.AddNew("M_Voice");
            b.Mod.Globals.Add(new Global(b.Mod) { EditorID = "M_Global", Data = 1 });
            b.Mod.GameSettings.Add(new GameSettingFloat(b.Mod) { EditorID = "fMySetting", Data = 1 });
            b.Top<MiscItem>("B_Misc").Value = 6;
            b.Ref();
        });
        return game;
    }

    static string No(Game game, params string[] args)
    {
        var (code, stdout, stderr) = EditListFixTests.Edit(game, args);
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED") && !File.Exists(New(game)), stdout + stderr);
        return stderr;
    }

    static string Field(string path, string record, string sig) => string.Join(" ", Record(path, record).Subrecords().Where(s => s.Sig == sig).Select(s => Convert.ToHexString(s.Data)));

    static string[] Without(string path, string record, params string[] sigs) => Record(path, record).Subrecords().Where(s => !sigs.Contains(s.Sig)).Select(s => s.Sig + Convert.ToHexString(s.Data)).ToArray();

    // ---- --copy-field

    /// <summary>A script with its settings goes to records that have none and that have another one, and nothing else in them changes. The one it came from is so already.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void A_script_goes_to_other_records_with_its_settings(PluginStyle style)
    {
        using var game = Boxes(style);
        var stdout = EditListFixTests.Ok(game, "--type", "CONT", "--copy-field", "VirtualMachineAdapter=M_BoxA");
        Assert.Contains("CONT M_BoxB [", stdout);
        Assert.Contains("]: VirtualMachineAdapter: now as CONT M_BoxA [", stdout);
        Assert.Contains("already so: 1 of the records chosen", stdout);
        var from = Field(Input(game), "M_BoxA", "VMAD");
        foreach (var box in new[] { "M_BoxA", "M_BoxB", "M_BoxC" })
        {
            Assert.Equal(from, Field(New(game), box, "VMAD"));
            Assert.Equal(Without(Input(game), box, "VMAD"), Without(New(game), box, "VMAD"));
        }
    }

    /// <summary>A field of one value is shown with the old and the new one, and a part of a field is copied alone.</summary>
    [Theory]
    [InlineData("MISC", "M_Plain", "Weight", "M_Item", "Weight: 1 -> 2, as MISC M_Item [", "1", "2")]
    [InlineData("MISC", "M_Plain", "Name", "M_Item", "Name: none -> \"Item\", as MISC M_Item [", null, "Item")]
    [InlineData("CONT", "M_BoxB", "Model.File", "M_BoxA", "Model.File: none -> \"MyMod\\A.nif\", as CONT M_BoxA [", null, @"MyMod\A.nif")]
    [InlineData("MISC", "M_Plain", "Value", "B_Misc", "Value: 0 -> 6, as MISC B_Misc [", "0", "6")]
    public void One_value_is_copied(string type, string record, string field, string from, string said, string? old, string now)
    {
        using var game = Boxes();
        string[] its = ["--type", type, "--where", $"EditorID = {record}", "--copy-field", $"{field}={from}"];
        Assert.Contains(said, EditListFixTests.Ok(game, its));
        File.Delete(New(game));
        var edit = JsonDocument.Parse(EditListFixTests.Edit(game, ["--json", .. its]).Stdout).RootElement.GetProperty("edits")[0];
        Assert.Equal((field, old, now), (edit.GetProperty("field").GetString(), edit.GetProperty("oldValue").GetString(), edit.GetProperty("newValue").GetString()));
    }

    /// <summary>Keywords are the same kind of list in every type, so a record of another type can give them.</summary>
    [Fact]
    public void Keywords_come_from_a_record_of_another_type()
    {
        using var game = Boxes();
        EditListFixTests.Ok(game, "--type", "CONT", "--where", "EditorID = M_BoxB", "--copy-field", "Keywords=M_Item");
        Assert.Equal((Field(Input(game), "M_Item", "KSIZ"), Field(Input(game), "M_Item", "KWDA")), (Field(New(game), "M_BoxB", "KSIZ"), Field(New(game), "M_BoxB", "KWDA")));
    }

    /// <summary>Two masters: Early.esm changes a record of Base.esm, and Extra.esm, which isn't a master of Mod.esm, is one of Early.esm.</summary>
    static Game Masters(PluginStyle style = PluginStyle.Full, params (string, string, Func<uint, byte[]>)[] bytes)
    {
        var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.MiscItems.AddNew("X_Item"); });
        game.Mod("Early.esm", style, b =>
        {
            b.Fill(3);
            var (own, extra) = (b.Mod.MiscItems.AddNew("E_Item"), FormKey.Factory("000801:Extra.esm"));
            own.Name = "Early item";
            b.Top<MiscItem>("B_Misc").Weight = 7;
            var box = b.Mod.Containers.AddNew("E_Box");
            (box.Name, box.VirtualMachineAdapter) = ("Early box", Script(own.ToLink<IStarfieldMajorRecordGetter>(), 4));
            b.Mod.Containers.AddNew("E_BoxExtra").VirtualMachineAdapter = Script(extra.ToLink<IStarfieldMajorRecordGetter>(), 4);
        }, ["Extra.esm"], bytes);
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(6);
            b.Mod.Containers.AddNew("M_Box").Name = "Box";
            var plain = b.Mod.MiscItems.AddNew("M_Plain");
            (plain.Weight, plain.Keywords) = (1, [b.Mod.Keywords.First().ToLink<IKeywordGetter>()]);
        }, ["Early.esm"]);
        return game;
    }

    /// <summary>A master's script names the same record here, whose number is another one, in the plugin and in a plugin of overrides.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    [InlineData(PluginStyle.Full, "--as-overrides")]
    [InlineData(PluginStyle.Light, "--as-overrides")]
    public void A_masters_field_names_the_same_records_here(PluginStyle style, params string[] more)
    {
        using var game = Masters(style);
        EditListFixTests.Ok(game, ["--type", "CONT", "--copy-field", "VirtualMachineAdapter=E_Box", .. more]);
        using var g = new GameData(game.Data);
        foreach (var m in RawHeader.Read(New(game))!.Masters) g.Open(m);
        using var mod = g.OpenPlugin(New(game));
        var its = Assert.IsAssignableFrom<IScriptObjectPropertyGetter>(mod.Containers.Single().VirtualMachineAdapter!.Scripts[0].Properties[0]);
        Assert.Equal(("Early.esm", "E_Item"), (its.Object.FormKey.ModKey.FileName.String, g.Open("Early.esm").MiscItems.Single(m => m.FormKey == its.Object.FormKey).EditorID));
    }

    /// <summary>Of a record that several masters hold, the last one's copy counts, also when the plugin of overrides needs that master for nothing else.</summary>
    [Theory]
    [InlineData]
    [InlineData("--as-overrides")]
    public void The_last_masters_copy_of_a_record_counts(params string[] more)
    {
        using var game = Masters();
        Assert.Contains("Weight: 1 -> 7, as MISC B_Misc [", EditListFixTests.Ok(game, ["--type", "MISC", "--copy-field", "Weight=B_Misc", .. more]));
        using var g = new GameData(game.Data);
        foreach (var m in RawHeader.Read(New(game))!.Masters) g.Open(m);
        using var mod = g.OpenPlugin(New(game));
        Assert.Equal(7f, mod.MiscItems.Single().Weight);
    }

    /// <summary>The count of the stages is in Data, so Data or Stages alone comes only from a record with as many stages. The whole field comes from any.</summary>
    [Theory]
    [InlineData("M_One", "Data=M_Two", false)]
    [InlineData("M_One", "Stages=M_Two", false)]
    [InlineData("M_None", "Data=M_Two", false)]
    [InlineData("M_One", "Stages=M_Like", true)]
    [InlineData("M_One", "Data=M_Like", true)]
    [InlineData("M_One", "Data.Health=M_Two", true)]
    [InlineData("M_One", "DSDL=M_Two", true)]
    [InlineData("M_One", "=M_Two", true)]
    [InlineData("M_None", "=M_Two", true)]
    public void Half_of_a_destructible_comes_with_as_many_stages(string record, string copy, bool kept)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            foreach (var (name, stages, health) in new[] { ("M_One", 1, 10), ("M_Like", 1, 20), ("M_Two", 2, 30) })
                b.Mod.MiscItems.AddNew(name).Destructible = new Destructible { Data = new DestructableData { Health = health, DESTCount = (byte)stages }, DSDL = Id(0x801), Stages = [.. Enumerable.Range(0, stages).Select(i => new DestructionStage { Index = (byte)i, HealthPercent = (byte)health })] };
            b.Mod.MiscItems.Single(m => m.EditorID == "M_One").Destructible!.DSDL = null;
            b.Mod.MiscItems.AddNew("M_None").Weight = 1;
        });
        string[] its = ["--type", "MISC", "--where", $"EditorID = {record}", "--copy-field", $"Destructible{(copy[0] == '=' ? "" : ".")}{copy}"];
        if (!kept)
        {
            var said = No(game, its);
            Assert.Contains("has another number of stages, and the count of them is in Data", said);
            Assert.Contains("--copy-field \"Destructible=M_Two\"", said);
            return;
        }
        EditListFixTests.Ok(game, its);
        Assert.Equal(Field(New(game), record, "DSTD").Split(' ').Length, Convert.FromHexString(Field(New(game), record, "DEST"))[4]);
    }

    /// <summary>A partial form holds only the fields that it changes, and the copy before it has the rest. The plugin's own copy can be such a form too.</summary>
    [Theory]
    [InlineData("QUST", "Name", "Early.esm", "\"Early quest\"")]
    [InlineData("QUST", "Data.Priority", "Early.esm", "30")]
    [InlineData("QUST", "Data.Priority", "Mod.esm", "30")]
    [InlineData("CELL", "ImageSpace", "Early.esm", "[000802:First.esm]")]
    public void A_partial_form_leaves_a_field_to_the_copy_before_it(string type, string field, string last, string now)
    {
        using var game = new Game();
        void Fill(PatchLinksTests.Builder b, string name)
        {
            var quest = b.Mod.Quests.AddNew(name + "_QUST");
            (quest.Name, quest.Data) = (name, new QuestData { Priority = (byte)(name == "F" ? 30 : 5) });
            b.Mod.Cells.Add(new CellBlock { SubBlocks = [new CellSubBlock { Cells = [new Cell(b.Mod) { EditorID = name + "_CELL", Flags = Cell.Flag.IsInteriorCell, ImageSpace = new FormLinkNullable<IImageSpaceGetter>(name == "F" ? b.Mod.ImageSpaces.AddNew("F_Space").FormKey : FormKey.Null) }] }] });
        }
        game.Mod("First.esm", PluginStyle.Full, b => Fill(b, "F"));
        void Override(string plugin, string[] masters, Action<PatchLinksTests.Builder>? more = null)
        {
            using var g = new GameData(game.Data);
            var from = g.Open("First.esm");
            game.Mod(plugin, PluginStyle.Full, b =>
            {
                more?.Invoke(b);
                if (type == "QUST") ((IGroup<Quest>)b.Mod.Quests).Add((Quest)from.Quests.Single().DeepCopy());
                else from.ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>().ResolveAllContexts<ICell, ICellGetter>(from.EnumerateMajorRecords<ICellGetter>().Single().FormKey).First().GetOrAddAsOverride(b.Mod);
            }, masters);
        }
        Override("Early.esm", ["First.esm"]);
        if (last == "Mod.esm") Override("Mod.esm", ["First.esm", "Early.esm"], b => Fill(b, "M")); else game.Mod("Mod.esm", PluginStyle.Full, b => Fill(b, "M"), ["First.esm", "Early.esm"]);
        // Early.esm's copy changes the name; the others keep only their EditorID
        foreach (var plugin in new[] { "Early.esm", last }.Distinct())
        {
            var raw = RawPlugin.Read(Path.Combine(game.Data, plugin));
            var its = raw.Records().Single(r => PatchLinksTests.Edid(r) == "F_" + type);
            var made = its.WithSubrecords([.. its.Subrecords().Where(s => s.Sig == "EDID"), .. plugin == "Early.esm" && type == "QUST" ? new[] { ("FULL", "Early quest\0"u8.ToArray()) } : []]);
            BitConverter.GetBytes(its.Flags | 0x4000).CopyTo(made.Bytes, 8);
            raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [its.FormId] = made });
            raw.Write(Path.Combine(game.Data, plugin));
        }
        string[] args = ["--type", type, "--where", $"EditorID = M_{type}", "--copy-field", $"{field}=F_{type}"];
        Assert.Contains($"-> {now}, as {type} F_{type} [", EditListFixTests.Ok(game, args));
    }

    /// <summary>A plugin of overrides gets the masters that the copied links need too.</summary>
    [Fact]
    public void Overrides_have_the_masters_of_the_copied_links()
    {
        using var game = new Game();
        game.Mod("First.esm", PluginStyle.Full, b => b.Fill(2));
        game.Mod("Early.esm", PluginStyle.Full, b => b.Mod.MiscItems.AddNew("E_Item").Keywords = [FormKey.Factory("000801:First.esm").ToLink<IKeywordGetter>()], ["First.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.MiscItems.AddNew("M_Plain").Weight = 1, ["First.esm", "Early.esm"]);
        EditListFixTests.Ok(game, "--type", "MISC", "--as-overrides", "--copy-field", "Keywords=E_Item");
        var number = Convert.FromHexString(Field(New(game), "M_Plain", "KWDA"));
        Assert.Equal(("First.esm", 0x801), (RawHeader.Read(New(game))!.Masters[number[3]], number[1] << 8 | number[0]));
    }

    /// <summary>A record's console FormID is another number in the plugin of overrides, which has fewer masters.</summary>
    [Fact]
    public void Overrides_copy_from_a_record_named_by_its_number()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Mod.MiscItems.AddNew("M_Plain").Weight = 1; b.Mod.MiscItems.AddNew("M_Heavy").Weight = 5; }, ["Early.esm"]);
        Assert.Contains("Weight: 1 -> 5, as MISC M_Heavy [", EditListFixTests.Ok(game, "--type", "MISC", "--where", "EditorID = M_Plain", "--as-overrides", "--copy-field", $"Weight={Record(Input(game), "M_Heavy").FormId:X8}"));
    }

    /// <summary>A copied text takes the place of one of the localized plugin's, which the report then doesn't count.</summary>
    [Fact]
    public void Overrides_of_a_localized_plugin_count_the_texts_that_stay()
    {
        using var game = Masters();
        EditNameRestoreTests.Localize(game, "Mod.esm", (0x00786F42, "The box\0"u8.ToArray()));   // "Box" and its zero, read as a number
        var said = EditListFixTests.Ok(game, "--type", "CONT", "--as-overrides", "--copy-field", "Name=E_Box");
        Assert.Contains("Name: \"The box\" -> \"Early box\", as CONT E_Box [", said);
        Assert.DoesNotContain("1 English text", said);
    }

    [Fact]
    public void A_link_to_a_plugin_that_is_no_master_is_refused()
    {
        using var game = Masters();
        var said = No(game, "--type", "CONT", "--copy-field", "VirtualMachineAdapter=E_BoxExtra");
        Assert.Contains("--copy-field can't change VirtualMachineAdapter: CONT E_BoxExtra [", said);
        Assert.Contains("links to 000801:Extra.esm there, and Extra.esm isn't a master of Mod.esm.", said);
        Assert.Contains("`sf-mod-check edit <plugin> --add-master Extra.esm --out <new plugin>`, then run this on the new file.", said);
    }

    /// <summary>A record's number that Mutagen gives as bytes would mean another record here. One of the first master's means the same.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_number_that_would_mean_another_record_is_refused(bool moves)
    {
        using var game = Masters(PluginStyle.Full, ("E_Item", "DSDL", own => BitConverter.GetBytes(moves ? own | 0x801 : 0x801)));
        string[] its = ["--type", "MISC", "--where", "EditorID = M_Plain", "--copy-field", "Destructible=E_Item"];
        if (moves) Assert.Contains("holds the number of a record there in a way that can mean another record in Mod.esm", No(game, its));
        else
        {
            EditListFixTests.Ok(game, its);
            Assert.Equal("01080000", Field(New(game), "M_Plain", "DSDL"));
        }
    }

    [Theory]
    [InlineData("CONT", "VirtualMachineAdapter=M_BoxB", "can't change VirtualMachineAdapter: CONT M_BoxB [", "Name a record that has the field.")]
    [InlineData("CONT", "Model.File=M_BoxB", "] has none.", "Name a record that has the field.")]
    [InlineData("CONT", "Keywords=M_BoxA", "] has none.", "Name a record that has the field.")]
    [InlineData("CONT", "Weight=M_Item", "CONT has no field \"Weight\"", "")]
    [InlineData("MISC", "Value=M_BoxA", "is a CONT, which has no Value of the kind that a MISC has.", "Name a MISC record.")]
    [InlineData("CONT", "Flags=M_Door", "is a DOOR, which has no Flags of the kind that a CONT has.", "Name a CONT record.")]
    [InlineData("CONT", "VirtualMachineAdapter.Scripts[0]=M_BoxA", "is in a list, and --copy-field copies a whole field.", "--copy-field \"VirtualMachineAdapter=M_BoxA\"")]
    [InlineData("CONT", "VirtualMachineAdapter.Scripts.Name=M_BoxA", "is in a list, and --copy-field copies a whole field.", "--copy-field \"VirtualMachineAdapter=M_BoxA\"")]
    [InlineData("CONT", "VirtualMachineAdapter.Version=M_BoxA", "says how other data in the record is stored.", "Leave it as it is")]
    [InlineData("CONT", "EditorID=M_BoxA", "--copy-field doesn't copy EditorIDs", "--set \"EditorID=<new name>\"")]
    [InlineData("CONT", "MajorRecordFlagsRaw=M_BoxA", "--copy-field doesn't copy a record's flags.", "--add-to")]
    [InlineData("CONT", "IsDeleted=M_BoxA", "--copy-field doesn't copy a record's flags.", "--add-to")]
    [InlineData("CONT", "TitleString=M_BoxA", "the library behind sf-mod-check has no way to put a whole one into a record", "Change its parts")]
    [InlineData("CONT", "Name=Nobody", "neither Mod.esm nor a master of it holds EditorID", "")]
    public void What_cant_be_copied_is_refused(string type, string copy, string why, string fix)
    {
        using var game = Boxes();
        var said = No(game, "--type", type, "--copy-field", copy);
        Assert.True(said.Contains(why) && said.Contains(fix), said);
    }

    /// <summary>As --set refuses it. Two fields are fine.</summary>
    [Fact]
    public void A_field_is_copied_once()
    {
        using var game = Boxes();
        string[] its = ["--type", "MISC", "--where", "EditorID = M_Plain", "--copy-field", "Weight=M_Item", "--copy-field"];
        Assert.Contains("--copy-field names Weight twice.", No(game, [.. its, "weight=B_Misc"]));
        Assert.Contains("Weight: 1 -> 2, as MISC M_Item [", EditListFixTests.Ok(game, [.. its, "Name=M_Item"]));
    }

    /// <summary>Records of the kinds that need a look at what they hold.</summary>
    static Game Kinds()
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(3);
            var talk = b.Mod.Packages.AddNew("M_Talk");
            talk.Data[0] = new PackageDataBool { Data = true };
            talk.OnBegin = new PackageEvent { Topics = [new TopicReferenceSubtype()] };
            b.Mod.Packages.AddNew("M_Rest").OnEnd = new PackageEvent { Idle = b.Mod.IdleAnimations.AddNew("M_Idle").ToLink() };
            b.Mod.Packages.AddNew("M_Pack");
            b.Mod.Worldspaces.AddNew("M_World").Name = "World";
            b.Mod.Worldspaces.AddNew("M_World2");
            b.Mod.Quests.AddNew("M_Many").Aliases = [new QuestCollectionAlias { Collection = { new CollectionAlias { ID = 5, ReferenceAlias = new QuestReferenceAlias { ID = 6 } } } }];
            b.Mod.Quests.AddNew("M_One").Aliases = [new QuestReferenceAlias { ID = 1, Name = "One" }];
            b.Mod.Quests.AddNew("M_None");
            b.Mod.BoneModifiers.AddNew("M_Bone").Data = new BoneModifierSpringBoneData { Driver = "Head" };
            b.Mod.BoneModifiers.AddNew("M_BoneBare");
            b.Mod.BoneModifiers.AddNew("M_BoneOther").Data = new BoneModifierLookAtChainData();
            b.Mod.GameSettings.Add(new GameSettingFloat(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "fOne", Data = 1 });
            b.Mod.GameSettings.Add(new GameSettingInt(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "iTwo", Data = 2 });
            b.Mod.Containers.AddNew("M_BoxNull").VirtualMachineAdapter = Script(new FormLink<IStarfieldMajorRecordGetter>(FormKey.Null), 3);
            b.Mod.Containers.AddNew("M_BoxPlain");
            b.Mod.MiscItems.AddNew("M_Item").Weight = 3;
            b.Mod.MiscItems.AddNew("M_NoFile").Model = new Model();
            b.Mod.MiscItems.AddNew("M_Bare").Weight = 4;
            foreach (var name in new[] { "M_ShipA", "M_ShipB", "M_ShipC" }) b.Mod.GenericBaseForms.AddNew(name).Components.Add(new FullNameComponent { Name = name });
            b.Top<WeatherSetting>("B_Weather");
            b.Top<WeatherSetting>("B_Weather2");
        }, null, ("B_Weather", "REFL", own => [.. Game.Refl(8, 0), .. Id(own | 0x801)]));
        return game;
    }

    /// <summary>What a list, a packed field, an empty link and the parts of a component hold comes along, when it means the same here.</summary>
    [Theory]
    [InlineData("PACK", "M_Pack", "OnEnd=M_Rest", "INAM")]
    [InlineData("QUST", "M_None", "Aliases=M_One", "ALID")]
    [InlineData("CONT", "M_BoxPlain", "VirtualMachineAdapter=M_BoxNull", "VMAD")]
    [InlineData("WTHS", "B_Weather2", "REFL=B_Weather", "REFL")]
    [InlineData("GBFM", "M_ShipB", "Components=M_ShipA", "FULL")]
    [InlineData("WRLD", "M_World2", "Name=M_World", "FULL")]
    public void Lists_and_groups_come_whole(string type, string record, string copy, string sig)
    {
        using var game = Kinds();
        EditListFixTests.Ok(game, "--type", type, "--where", $"EditorID = {record}", "--copy-field", copy);
        var its = Field(New(game), record, sig);
        Assert.NotEqual("", its);
        Assert.Equal(Field(Input(game), copy.Split('=')[1], sig), its);
    }

    [Theory]
    [InlineData("PACK", "M_Pack", "OnBegin=M_Talk", "the library behind sf-mod-check doesn't read all of it in PACK M_Talk [")]
    [InlineData("QUST", "M_None", "Aliases=M_Many", "the library behind sf-mod-check doesn't read all of it in QUST M_Many [")]
    [InlineData("BMOD", "M_BoneBare", "Data.Driver=M_Bone", "it has no Data, which can be of several kinds")]
    [InlineData("GMST", "iTwo", "Data=fOne", "GMST fOne [")]
    [InlineData("PACK", "M_Pack", "Data=M_Talk", "the library behind sf-mod-check has no way to put a whole one into a record")]
    [InlineData("MISC", "M_Bare", "Transforms=M_Item", " has none.")]
    [InlineData("MISC", "M_Bare", "FeaturedItemMessage=M_Item", " has none.")]
    [InlineData("MISC", "M_Bare", "Name=M_Item", " has none.")]
    [InlineData("MISC", "M_Bare", "Components=M_Item", " has none.")]
    [InlineData("MISC", "M_Bare", "Model.File=M_NoFile", " has none.")]
    public void A_field_that_cant_come_whole_is_refused(string type, string record, string copy, string why)
    {
        using var game = Kinds();
        var said = No(game, "--type", type, "--where", $"EditorID = {record}", "--copy-field", copy);
        Assert.Contains(why, said);
    }

    /// <summary>A component that Mutagen doesn't know stays out of what it reads, so the list of the others isn't the whole one.</summary>
    [Fact]
    public void Components_with_an_unknown_one_are_refused()
    {
        using var game = Kinds();
        UnknownComponentTests.Put(Input(game), "MadeUp_Component", fields: [("BTST", [1, 2, 3, 4])]);
        Assert.Contains("doesn't read all of it in GBFM M_ShipA [", No(game, "--type", "GBFM", "--where", "EditorID = M_ShipB", "--copy-field", "Components=M_ShipA"));
    }

    [Fact]
    public void Components_of_which_none_is_known_are_refused()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Mod.GenericBaseForms.AddNew("M_Only"); b.Mod.GenericBaseForms.AddNew("M_None"); }, null,
            ("M_Only", "BFCE", _ => []), ("M_Only", "BTST", _ => [1, 2, 3, 4]), ("M_Only", "BFCB", _ => [.. "MadeUp_Component\0"u8]));
        Assert.Contains("doesn't read all of it in GBFM M_Only [", No(game, "--type", "GBFM", "--where", "EditorID = M_None", "--copy-field", "Components=M_Only"));
    }

    /// <summary>Packed data and snap links of another plugin hold records' numbers that Mutagen doesn't give as links.</summary>
    [Theory]
    [InlineData("WTHS", "B_Weather2", "REFL=B_Weather")]
    [InlineData("WTHS", "B_Weather2", "ReflectionDiff=E_Weather")]
    [InlineData("REFR", "B_FarRef", "SnapLinks=B_Ref")]
    [InlineData("REFR", "B_FarRef", "XNSE=B_Ref")]
    [InlineData("ADDN", "M_Node", "Reflection=E_Node")]
    public void Packed_data_of_another_plugin_is_refused(string type, string record, string copy)
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b =>
        {
            b.Fill(3);
            b.Top<WeatherSetting>("B_Weather");
            b.Mod.WeatherSettings.AddNew("E_Weather");
            b.Ref();
            b.Mod.AddonNodes.AddNew("E_Node").Reflection = Game.Refl(8, 0);
        }, null, ("B_Weather", "REFL", _ => Game.Refl(8, 0)), ("E_Weather", "RDIF", _ => Game.Refl(8, 0)), ("B_Ref", "XNSE", _ => HiddenLinksTests.Spline(("Start", 0x801))), ("B_Ref", "XSL1", _ => [.. Id(1), .. Id(0x801), .. Id(1), .. Id(9), .. Id(8)]));
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(3); b.Top<WeatherSetting>("B_Weather2"); b.Ref("B_FarRef"); b.Mod.AddonNodes.AddNew("M_Node"); }, ["Early.esm"]);
        Assert.Contains("holds the number of a record there in a way that can mean another record in Mod.esm", No(game, "--type", type, "--where", $"EditorID = {record}", "--copy-field", copy));
    }

    /// <summary>The block in a ReflectionDiff names the record's ReflectionParent too, so one doesn't come without the other. In any order the two may come in one run,
    /// but not from another plugin and not as overrides, so the advice there isn't to copy both.</summary>
    [Theory]
    [InlineData("M_One", false, "ReflectionDiff=M_Other")]
    [InlineData("M_One", false, "ReflectionParent=M_Other")]
    [InlineData("M_Bare", false, "ReflectionDiff=M_Other")]
    [InlineData("M_One", false, "ReflectionDiff=M_Other", "ReflectionParent=M_Like")]
    [InlineData("M_One", false, "ReflectionParent=E_Other")]
    [InlineData("M_One", false, "ReflectionParent=M_Other", "--as-overrides")]
    [InlineData("M_One", true, "ReflectionDiff=M_Like")]
    [InlineData("M_Bare", true, "ReflectionParent=M_Other")]
    [InlineData("M_One", true, "ReflectionDiff=M_Other", "ReflectionParent=M_Other")]
    [InlineData("M_One", true, "ReflectionParent=M_Other", "reflectiondiff=M_Other")]
    public void A_reflection_block_comes_with_its_parent(string record, bool kept, params string[] copies)
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.WeatherSettings.AddNew("E_Other"); }, null, ("E_Other", "RDIF", _ => [.. Game.Refl(8, 3), .. Id(0x805)]), ("E_Other", "RFDP", _ => Id(0x805)));
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            foreach (var name in new[] { "M_One", "M_Like", "M_Other", "M_Bare" }) b.Mod.WeatherSettings.AddNew(name);
        }, ["Early.esm"], [.. new[] { ("M_One", 0x806u, 1), ("M_Like", 0x806u, 2), ("M_Other", 0x805u, 3) }.SelectMany(r => new (string, string, Func<uint, byte[]>)[] {
            (r.Item1, "RDIF", _ => [.. Game.Refl(8, (byte)r.Item3), .. Id(r.Item2)]), (r.Item1, "RFDP", _ => Id(r.Item2)) })]);
        string[] its = ["--type", "WTHS", "--where", $"EditorID = {record}", .. copies.SelectMany(c => c[0] == '-' ? [c] : new[] { "--copy-field", c })];
        if (kept)
        {
            EditListFixTests.Ok(game, its);
            var (diff, parent) = (Field(New(game), record, "RDIF"), Field(New(game), record, "RFDP"));
            Assert.True(diff == "" || diff.EndsWith(parent), $"{diff} {parent}");
            Assert.Equal(Field(Input(game), copies[0].Split('=')[1], copies[0].Contains("Diff") ? "RDIF" : "RFDP"), copies[0].Contains("Diff") ? diff : parent);
        }
        else
        {
            var said = No(game, its);
            Assert.Contains("a record's ReflectionDiff and its ReflectionParent go together, and only one of the two would come from WTHS ", said);
            Assert.Contains(copies.Any(c => c.EndsWith("E_Other") || c[0] == '-') ? "Copy it in the Creation Kit." : "Copy both: --copy-field \"ReflectionDiff=M_Other\" --copy-field \"ReflectionParent=M_Other\".", said);
        }
    }

    /// <summary>--set gives a record another ReflectionParent only when the block in its ReflectionDiff names that one, or when it has no block.</summary>
    [Theory]
    [InlineData("M_One", "E_Other", "Copy both from a record that has that parent: --copy-field \"ReflectionDiff={0}\" --copy-field \"ReflectionParent={0}\".")]
    [InlineData("M_One", "E_Third", "Copy it in the Creation Kit.")]
    [InlineData("M_One", "E_Other", "Copy it in the Creation Kit.", "--as-overrides")]
    [InlineData("M_Damaged", "E_Other", "Copy both from a record that has that parent")]
    [InlineData("M_Bare", "E_Other", null)]
    [InlineData("M_Wrong", "E_One", null)]
    public void A_new_ReflectionParent_is_the_one_that_the_block_names(string record, string parent, string? advice, params string[] more)
    {
        using var game = new Game();
        var parents = new Dictionary<string, FormKey>();
        uint Number(string name) => 0x01000000 | parents[name].ID;   // Early.esm is the second master of Mod.esm
        game.Mod("Early.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            foreach (var name in new[] { "E_One", "E_Other", "E_Third" })
            {
                var its = b.Mod.Atmospheres.AddNew(name);
                (its.REFL, parents[name]) = (PackedBlock.Whole(1, 12, "Thick", 0), its.FormKey);
            }
        });
        var like = FormKey.Null;
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            foreach (var (name, on, block) in new (string, string, byte[]?)[] { ("M_One", "E_One", PackedBlock.Difference(Number("E_One"), 2, "Thin")), ("M_Bare", "E_One", null), ("M_Damaged", "E_One", Game.Refl(8, 3)),
                ("M_Like", "E_Other", PackedBlock.Difference(Number("E_Other"), 3, "Thin")), ("M_Wrong", "E_Third", PackedBlock.Difference(Number("E_One"), 4, "Thin")) })
            {
                var its = b.Mod.Atmospheres.AddNew(name);
                its.ReflectionParent.SetTo(parents[on]);
                its.ReflectionDiff = block;
                if (name == "M_Like") like = its.FormKey;
            }
        }, ["Early.esm"]);
        string[] its = ["--type", "ATMO", "--where", $"EditorID = {record}"];
        if (advice == null)
        {
            EditListFixTests.Ok(game, [.. its, "--set", $"ReflectionParent={parent}"]);
            Assert.Equal(Convert.ToHexString(Id(Number(parent))), Field(New(game), record, "RFDP"));
            return;
        }
        var said = No(game, [.. its, "--set", $"ReflectionParent={parent}", .. more]);
        Assert.Contains("--set can't change ReflectionParent: its ReflectionDiff says what differs from the parent that it has now, and names that one too.", said);
        Assert.Contains(string.Format(advice, like), said);
        if (!advice.Contains("{0}")) return;
        EditListFixTests.Ok(game, [.. its, "--copy-field", $"ReflectionDiff={like}", "--copy-field", $"ReflectionParent={like}"]);
        Assert.Equal((Field(Input(game), "M_Like", "RDIF"), Field(Input(game), "M_Like", "RFDP")), (Field(New(game), record, "RDIF"), Field(New(game), record, "RFDP")));
    }

    /// <summary>A record's ReflectionParent doesn't go when the block in its ReflectionDiff names it. Both go, in this order.</summary>
    [Theory]
    [InlineData(true, "--clear", "ReflectionParent")]
    [InlineData(true, "--clear", "ReflectionParent", "--as-overrides")]
    [InlineData(false, "--clear", "ReflectionDiff", "--clear", "ReflectionParent")]
    [InlineData(false, "--clear", "ReflectionDiff")]
    public void A_ReflectionParent_that_the_block_names_stays(bool refused, params string[] options)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            var its = b.Mod.Atmospheres.AddNew("M_One");
            its.ReflectionParent.SetTo(b.Mod.Atmospheres.AddNew("M_Parent").FormKey);
            its.ReflectionDiff = PackedBlock.Difference(its.ReflectionParent.FormKey.ID, 2, "Thin");
        });
        string[] args = ["--type", "ATMO", "--where", "EditorID = M_One", .. options];
        if (!refused)
        {
            EditListFixTests.Ok(game, args);
            Assert.Equal(("", options.Length == 2), (Field(New(game), "M_One", "RDIF"), Field(New(game), "M_One", "RFDP") == Field(Input(game), "M_One", "RFDP")));
            return;
        }
        var said = No(game, args);
        Assert.Contains($"{options[0]} can't change ReflectionParent: its ReflectionDiff says what differs from the parent that it has now, and names that one too.", said);
        Assert.Contains("Take both out: --clear \"ReflectionDiff\" --clear \"ReflectionParent\".", said);
    }

    /// <summary>A legendary item, a line and an enchantment, whose links Mutagen doesn't list.</summary>
    static void Holders(PatchLinksTests.Builder b, string name)
    {
        b.Fill(3);
        b.Mod.LegendaryItems.AddNew(name + "_LGDI");
        b.Mod.ObjectEffects.AddNew(name + "_ENCH").Name = "Ench";
        var quest = b.Mod.Quests.AddNew(name + "_Quest");
        quest.DialogTopics.Add(new DialogTopic(b.Mod) { EditorID = name + "_Topic", Quest = quest.ToLink<IQuestGetter>(), Responses = [new DialogResponses(b.Mod) { EditorID = name + "_INFO" }] });
    }

    static byte[] Holding(string sig, uint link) => sig switch { "TPIC" => Id(link), "ENIT" => [.. new byte[19], .. Id(link), .. new byte[4]], _ => [.. Id(0), .. Id(1), .. Id(link)] };

    /// <summary>A link that Mutagen gives as bytes comes from another plugin only when its number means the same record here.
    /// The number is the source's own first record's, or one of a plugin that is no master here, or of the first master of both.</summary>
    [Theory]
    [InlineData("LGDI", "FNAM", "FNAM")]
    [InlineData("LGDI", "KNAM", "KNAM")]
    [InlineData("LGDI", "JNAM", "JNAM")]
    [InlineData("INFO", "TPIC", "TPIC")]
    [InlineData("ENCH", "UnknownENIT", "ENIT")]
    public void A_link_in_bytes_comes_only_when_it_means_the_same_record(string type, string field, string sig)
    {
        foreach (var (style, number, why) in new (PluginStyle, Func<uint, uint>, string?)[]
        {
            (PluginStyle.Full, own => own | 0x801, "holds the number of a record there in a way that can mean another record in Mod.esm"),
            (PluginStyle.Full, _ => 0x01000801, "links to 000801:Extra.esm there, and Extra.esm isn't a master of Mod.esm"),
            (PluginStyle.Full, _ => 0x801, null),
            (PluginStyle.Light, own => own | 0x801, null),   // light masters are counted for themselves
        })
        {
            using var game = new Game();
            game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(2));
            game.Mod("Early.esm", style, b => Holders(b, "E"), ["Extra.esm"], ($"E_{type}", sig, own => Holding(sig, number(own))));
            game.Mod("Mod.esm", PluginStyle.Full, b => Holders(b, "M"), ["Early.esm"]);
            string[] its = ["--type", type, "--copy-field", $"{field}=E_{type}"];
            if (why != null) Assert.Contains(why, No(game, its));
            else
            {
                EditListFixTests.Ok(game, its);
                Assert.Equal(Field(Path.Combine(game.Data, "Early.esm"), $"E_{type}", sig), Field(New(game), $"M_{type}", sig));
            }
        }
    }

    /// <summary>A plugin without masters has its own records at 0 in its list, where this plugin has another one: its numbers are looked at like any other's.</summary>
    [Fact]
    public void A_plugin_without_masters_that_isnt_first_here_is_looked_at()
    {
        using var game = new Game();
        var early = Plugin.New("Early.esm", PluginStyle.Full, "test", "made-up mod");
        early.Keywords.AddNew("E_Keyword"); early.Keywords.AddNew("E_Keyword2");
        early.LegendaryItems.AddNew("E_LGDI").KNAM = Holding("KNAM", 0x801);
        using (var g = new GameData(game.Data)) PluginWriter.Write(early, game.Data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        Assert.Empty(RawHeader.Read(Path.Combine(game.Data, "Early.esm"))!.Masters);
        game.Mod("Mod.esm", PluginStyle.Full, b => Holders(b, "M"), ["Early.esm"]);
        Assert.Contains("holds the number of a record there in a way that can mean another record in Mod.esm", No(game, "--type", "LGDI", "--copy-field", "KNAM=E_LGDI"));
    }

    /// <summary>The numbers in a record's bytes can't be told without the masters of its plugin. The refusal names the one that is missing, also for a field without a number and in a preview.</summary>
    [Theory]
    [InlineData(false, "KNAM", "--copy-field can't change KNAM: the links of LGDI E_LGDI [", " can't be read", "Copy it in the Creation Kit.")]
    [InlineData(true, "KNAM", "Early.esm's master Extra.esm isn't found, so the links of LGDI E_LGDI [", "] can't be told", "with --masters-dir")]
    [InlineData(true, "DirtinessScale", "Early.esm's master Extra.esm isn't found, so the links of LGDI E_LGDI [", "] can't be told", "with --masters-dir")]
    public void A_link_in_bytes_that_cant_be_told_is_refused(bool missing, string field, params string[] why)
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(2));
        game.Mod("Early.esm", PluginStyle.Full, b => { Holders(b, "E"); b.Mod.LegendaryItems.Single().DirtinessScale = new Percent(0.5); }, ["Extra.esm"], ("E_LGDI", "KNAM", _ => Holding("KNAM", 0x801)));
        game.Mod("Mod.esm", PluginStyle.Full, b => Holders(b, "M"), ["Early.esm"]);
        var extra = Path.Combine(game.Data, "Extra.esm");
        if (missing) File.Delete(extra); else File.WriteAllText(extra, "damaged");
        string[] its = ["--type", "LGDI", "--copy-field", $"{field}=E_LGDI"];
        var said = No(game, its);
        Assert.All(why, w => Assert.Contains(w, said));
        Assert.Equal(said, No(game, [.. its, "--preview"]));
    }

    /// <summary>The same for a number in a perk's text, and for a line's voice file, whose number starts with the place of the plugin that the file belongs to (FE: a light one).</summary>
    [Theory]
    [InlineData("PERK", "Ranks", PluginStyle.Full, 0x02000801u, false)]
    [InlineData("PERK", "Ranks", PluginStyle.Full, 0x801u, true)]
    [InlineData("INFO", "Responses", PluginStyle.Full, 0x02ABCDEFu, false)]
    [InlineData("INFO", "Responses", PluginStyle.Full, 0xABCDEFu, true)]
    [InlineData("INFO", "Responses", PluginStyle.Light, 0xFEABCDEFu, true)]
    public void A_number_in_a_text_and_a_voice_file_come_only_when_they_mean_the_same(string type, string field, PluginStyle style, uint number, bool kept)
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(2));
        void Fill(PatchLinksTests.Builder b, string name)
        {
            Holders(b, name);
            b.Mod.Perks.AddNew(name + "_PERK");
            if (name != "E") return;
            b.Mod.Perks.Single().Ranks.Add(new PerkRank { Activities = [new Activity { ATAN = "Actor Value", Configuration = $"{{\"Stream\":[\"{number}\",2049]}}" }] });
            b.Mod.Quests.Single().DialogTopics[0].Responses[0].Responses.Add(new DialogResponse { ResponseText = "Words.", WEMFile = number });
        }
        game.Mod("Early.esm", style, b => Fill(b, "E"), ["Extra.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b => Fill(b, "M"), ["Early.esm"]);
        string[] its = ["--type", type, "--copy-field", $"{field}=E_{type}"];
        if (!kept) Assert.Contains("holds the number of a record there in a way that can mean another record in Mod.esm", No(game, its));
        else
        {
            EditListFixTests.Ok(game, its);
            var sig = type == "PERK" ? "ATAV" : "TRDA";
            Assert.Equal(Field(Path.Combine(game.Data, "Early.esm"), $"E_{type}", sig), Field(New(game), $"M_{type}", sig));
        }
    }

    /// <summary>Only the numbers of the field that is copied count, and one counts too that no public definition calls a link (an AVMD's body part).</summary>
    [Theory]
    [InlineData("QUST", "StoryManagerConditions", true)]
    [InlineData("QUST", "DialogConditions", false)]
    [InlineData("AVMD", "Components", false)]
    public void Only_a_number_in_the_copied_field_counts(string type, string field, bool kept)
    {
        using var game = new Game();
        static void Fill(PatchLinksTests.Builder b, string name)
        {
            b.Fill(3);
            var quest = b.Mod.Quests.AddNew(name + "_QUST");
            b.Mod.ActorValueModulations.AddNew(name + "_AVMD");
            if (name != "E") return;
            quest.DialogConditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() });
            quest.UnusedConditions = [new ConditionFloat { ComparisonValue = 2, Data = new GetDeadConditionData() }];
        }
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(2));
        game.Mod("Early.esm", PluginStyle.Full, b => Fill(b, "E"), ["Extra.esm"],
            ("E_QUST", "CTDA", own => HiddenLinksTests.Condition(961, 0, own | 0x801, 0)),
            ("E_AVMD", "BFCE", _ => []), ("E_AVMD", "GNAM", own => Id(own | 0x801)), ("E_AVMD", "BFCB", _ => [.. "BGSBodyPartInfo_Component\0"u8]));
        game.Mod("Mod.esm", PluginStyle.Full, b => Fill(b, "M"), ["Early.esm"]);
        string[] its = ["--type", type, "--copy-field", $"{field}=E_{type}"];
        if (kept) EditListFixTests.Ok(game, its);
        else Assert.True(No(game, its) is var said && said.Contains("holds the number of a record there in a way that can mean another record in Mod.esm"), said);
    }

    /// <summary>In a plugin of overrides the source is a master's record, also when it is the plugin's own. The preview refuses what the run would.</summary>
    [Theory]
    [InlineData("WTHS", "B_Weather", "REFL=B_Weather2", "in a way that can mean another record in a plugin of overrides")]
    [InlineData("REFR", "B_Ref", "SnapLinks=B_FarRef", "in a way that can mean another record in a plugin of overrides")]
    [InlineData("MISC", "M_Plain", "Weight=M_Heavy", null)]
    [InlineData("MISC", "M_Plain", "EditorID", "--as-overrides makes overrides, and an override keeps its record's EditorID.")]
    public void A_preview_of_overrides_says_what_the_run_does(string type, string record, string copy, string? why)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(3);
            foreach (var name in new[] { "B_Weather", "B_Weather2" }) b.Top<WeatherSetting>(name);
            foreach (var name in new[] { "B_Ref", "B_FarRef" }) b.Ref(name);
            b.Mod.MiscItems.AddNew("M_Plain").Weight = 1;
            b.Mod.MiscItems.AddNew("M_Heavy").Weight = 5;
        }, null, ("B_Weather2", "REFL", _ => Game.Refl(8, 0)), ("B_FarRef", "XSL1", own => [.. Id(1), .. Id(own | 0x801), .. Id(1), .. Id(9), .. Id(8)]));
        string[] its = ["--type", type, "--where", $"EditorID = {record}", "--as-overrides", .. copy == "EditorID" ? new[] { "--set", "EditorID=M_New" } : ["--copy-field", copy]];
        var preview = EditListFixTests.Edit(game, [.. its, "--preview"]);
        if (why == null)
        {
            Assert.True(preview.Code == 0, preview.Stdout + preview.Stderr);
            EditListFixTests.Ok(game, its);
        }
        else
        {
            Assert.Contains(why, preview.Stderr);
            Assert.Equal(preview.Stderr, No(game, its));
        }
    }

    /// <summary>A link in bytes keeps its number in a plugin of overrides, which then gets all masters of the plugin, so that the number means the same record. Another field needs no more masters.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, "JNAM", "Base.esm Extra.esm Mod.esm")]
    [InlineData(PluginStyle.Light, "JNAM", "Base.esm Extra.esm Mod.esm")]
    [InlineData(PluginStyle.Full, "Components", "Mod.esm")]
    public void A_link_in_bytes_means_the_same_record_in_overrides(PluginStyle style, string field, string masters)
    {
        using var game = new Game();
        game.Mod("Extra.esm", style, b => b.Fill(2));
        game.Mod("Mod.esm", style, b =>
        {
            Holders(b, "M");
            // Mutagen gives this link as one, and no other number of the record matters
            b.Mod.LegendaryItems.AddNew("M_Other").Components.Add(new KeywordFormComponent { Keywords = [b.Mod.Keywords.First().ToLink<IKeywordGetter>()] });
        }, ["Extra.esm"], ("M_Other", "JNAM", own => Holding("JNAM", own | 0x801)));
        string[] its = ["--type", "LGDI", "--where", "EditorID = M_LGDI", "--as-overrides", "--copy-field", $"{field}=M_Other"];
        Assert.Equal(0, EditListFixTests.Edit(game, [.. its, "--preview"]).Code);
        EditListFixTests.Ok(game, its);
        Assert.Equal(masters, string.Join(" ", RawHeader.Read(New(game))!.Masters));
        if (field == "JNAM") Assert.Equal("Mod.esm 000801", HiddenLinksTests.Reader(game, New(game), null)(BitConverter.ToUInt32(HiddenLinksTests.Field(New(game), "M_LGDI", "JNAM"), 8)));
    }

    /// <summary>The plugin that is edited is the one that is read for its links, not an older one of that name in the Data folder, which --masters-dir would lead to.</summary>
    [Fact]
    public void The_links_in_bytes_are_those_of_the_plugin_that_is_edited()
    {
        using var game = new Game();
        void Mod(string other, uint number) => game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            Holders(b, "M");
            b.Mod.LegendaryItems.AddNew(other);
        }, [], (other, "JNAM", own => Holding("JNAM", own | number)));
        Mod("M_Other", 0x801);
        var input = Path.Combine(game.Sub("Mine"), "Mod.esm");
        File.Move(Path.Combine(game.Data, "Mod.esm"), input);
        Mod("M_Older", 0x800);
        var said = new StringWriter();
        var code = EditCommand.Run([input, "--out", New(game), "--data", game.Data, "--masters-dir", game.Sub("Others"), "--quiet",
            "--type", "LGDI", "--where", "EditorID = M_LGDI", "--as-overrides", "--copy-field", "JNAM=M_Other"], "9.9.9", "byline", said, said);
        Assert.True(code == 0, said.ToString());
    }

    /// <summary>A localized plugin holds a text's number. It can't go into another plugin, and a text can't go into it.</summary>
    [Fact]
    public void A_text_of_a_localized_plugin_is_refused()
    {
        using var game = Masters();
        EditNameRestoreTests.Localize(game, "Early.esm");
        Assert.Contains("has a text there, and Early.esm keeps its texts in string files", No(game, "--type", "MISC", "--copy-field", "Name=E_Item"));
        EditNameRestoreTests.Localize(game, "Mod.esm");
        Assert.Contains("Mod.esm is localized", No(game, "--type", "MISC", "--copy-field", "Name=B_Spell"));
    }

    /// <summary>The stages can't be copied when their texts are in string files, so nobody is told to copy them.</summary>
    [Theory]
    [InlineData("Early.esm", true, "Copy it in the Creation Kit.")]
    [InlineData("Mod.esm", true, "Copy it in the Creation Kit.")]
    [InlineData("Early.esm", false, "Copy both, without the scripts that it has now: ")]
    [InlineData(null, true, "Copy both, without the scripts that it has now: ")]
    public void The_advice_to_copy_both_is_only_given_where_it_works(string? localized, bool text, string fix)
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            var quest = b.Mod.Quests.AddNew("E_Quest");
            quest.Stages.Add(new() { Index = 10, LogEntries = [new() { Note = "a note", Entry = text ? "abc" : null }] });
            quest.VirtualMachineAdapter = new() { Script = new() { Name = "QF_E" }, Fragments = [new QuestScriptFragment { Stage = 10, ScriptName = "QF_E", FragmentName = "Fragment_0" }] };
        });
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.Quests.AddNew("M_Quest"); }, ["Early.esm"]);
        if (localized != null) EditNameRestoreTests.Localize(game, localized);
        var said = No(game, "--type", "QUST", "--copy-field", "VirtualMachineAdapter=E_Quest");
        Assert.Contains("names log entry 0 of stage 10, and this record has none.", said);
        Assert.Contains(fix, said);
    }

    [Fact]
    public void A_record_that_the_game_makes_itself_has_no_field_to_copy()
    {
        using var game = new Game();
        game.Mod("Starfield.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); b.Ref(); }, ["Starfield.esm"]);
        Assert.Contains("[000014:Starfield.esm] is a record that the game makes itself, so there is no field to copy.", No(game, "--type", "REFR", "--copy-field", "Scale=PlayerRef"));
    }

    [Fact]
    public void A_damaged_record_gives_no_field()
    {
        using var game = Boxes();
        game.Damage("Mod.esm", "M_Item");
        Assert.Contains("MISC M_Item [000802:Mod.esm] is damaged (", No(game, "--type", "MISC", "--where", "FormKey = 000807:Mod.esm", "--copy-field", "Weight=M_Item"));
    }

    // ---- --set "EditorID=..."

    /// <summary>One of two records with the same name gets another one. Nothing else in the plugin changes, and the old name back gives the old bytes.</summary>
    [Theory]
    [InlineData("MISC", "M_Item", "M_NewName")]
    [InlineData("MISC", "M_Item", "m_item")]
    [InlineData("REFR", "B_Nameless", "M_NewName")]
    public void One_record_gets_a_new_name(string type, string old, string name)
    {
        using var game = Boxes();
        if (type == "REFR")
            game.Mod("Mod.esm", PluginStyle.Full, b =>
            {
                b.Fill(1);
                var cell = new Cell(b.Mod) { EditorID = "M_Cell", Flags = Cell.Flag.IsInteriorCell };
                cell.Temporary.Add(new PlacedObject(b.Mod) { Base = b.Top<MiscItem>("B_Misc").ToLink<IPlaceableObjectGetter>() });
                b.Mod.Cells.Add(new CellBlock { SubBlocks = [new CellSubBlock { Cells = [cell] }] });
            });
        var key = PluginEdit.Layout(File.ReadAllBytes(Input(game))).Records.Single(r => r.Sig == type && (type == "REFR" || RecordIndex.EditorId(PluginEdit.Body(File.ReadAllBytes(Input(game)), r)) == old)).FormId & 0xFFFFFF;
        string[] its = ["--type", type, "--where", $"FormKey = {key:X6}:Mod.esm"];
        if (type == "REFR") Assert.Contains("2 records would have the EditorID M_Cell", No(game, [.. its, "--set", "EditorID=M_Cell"]));
        Assert.Contains($": EditorID: {(type == "REFR" ? "none" : $"\"{old}\"")} -> \"{name}\"{Environment.NewLine}", EditListFixTests.Ok(game, [.. its, "--set", $"EditorID= {name} "]));
        Assert.Equal(name, PatchLinksTests.Edid(Records(New(game)).Single(r => r.Type == type && (r.FormId & 0xFFFFFF) == key)));
        if (type == "REFR") return;
        Assert.Equal(Without(Input(game), old, "EDID"), Without(New(game), name, "EDID"));
        var first = File.ReadAllBytes(Input(game));
        File.Move(New(game), Input(game), overwrite: true);
        EditListFixTests.Ok(game, [.. its, "--set", $"EditorID={old}"]);
        Assert.Equal(first, File.ReadAllBytes(New(game)));
    }

    /// <summary>A name with letters that Windows-1252 doesn't have, or has under other bytes, is stored as --rename-editorids stores it, and shown as it was typed. One that is taken is found by its stored bytes.</summary>
    [Theory]
    [InlineData("\u0414\u043e\u0441\u043a\u0430_Name")]
    [InlineData("M_Caf\u00e9")]
    public void A_name_is_stored_as_utf_8(string name)
    {
        using var game = Boxes();
        Assert.Contains($": EditorID: \"M_Item\" -> \"{name}\"", EditListFixTests.Ok(game, "--type", "MISC", "--where", "EditorID = M_Item", "--set", $"EditorID={name}"));
        var one = File.ReadAllBytes(New(game));
        File.Delete(New(game));
        EditListFixTests.Ok(game, "--rename-editorids", $"M_Item={name}");
        Assert.Equal(File.ReadAllBytes(New(game)), one);
        File.Move(New(game), Input(game), overwrite: true);
        string[] first = ["--type", "MISC", "--where", "Weight = 2", "--set"];
        Assert.Contains("is so already", No(game, [.. first, $"EditorID={name}"]));
        Assert.Contains($"2 records would have the EditorID {name}", No(game, "--type", "MISC", "--where", "EditorID = M_Plain", "--set", $"EditorID={name}"));
        Assert.Contains($": EditorID: \"{name}\" -> \"M_Back\"", EditListFixTests.Ok(game, [.. first, "EditorID=M_Back"]));
    }

    /// <summary>One of two records that share a name gets another one, as the hint of the check `editorids` says.</summary>
    [Fact]
    public void One_of_two_records_with_the_same_name_gets_another_one()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { foreach (var weight in new[] { 1, 2 }) b.Mod.MiscItems.AddNew("M_Same").Weight = weight; });
        Assert.Contains("[000801:Mod.esm]: EditorID: \"M_Same\" -> \"M_Other\"", EditListFixTests.Ok(game, "--type", "MISC", "--where", "FormKey = 000801:Mod.esm", "--set", "EditorID=M_Other"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(ForbiddenText.Cp1252.GetString(File.ReadAllBytes(New(game))), "M_Same"));
    }

    [Fact]
    public void A_record_that_is_found_by_its_name_gets_a_warning()
    {
        using var game = Boxes();
        Assert.Contains(@"EditorID: ""M_Voice"" -> ""M_Speaker"". WARNING: the game looks for its voice files in the folder Sound\Voice\<plugin>\<EditorID>, so rename that folder too (it was M_Voice)",
            EditListFixTests.Ok(game, "--type", "VTYP", "--set", "EditorID=M_Speaker"));
    }

    [Theory]
    [InlineData("MISC", "EditorID ~ M_", "M_New", "gives one record a name, and 2 MISC records are chosen.", "--rename-editorids renames many.")]
    [InlineData("MISC", "EditorID = M_Item", "M_BoxA", "2 records would have the EditorID M_BoxA", "Give another new text.")]
    [InlineData("MISC", "EditorID = M_Item", "b_keyword", "is taken: Base.esm has a record with that name.", "Give another new text.")]
    [InlineData("MISC", "EditorID = M_Item", "M_Item", "is so already", "")]
    [InlineData("MISC", "EditorID = B_Misc", "M_New", "belongs to Base.esm, so it keeps its EditorID.", "Only a plugin's own records get a new one")]
    [InlineData("MISC", "EditorID = M_Item", "My Item", "An EditorID has no spaces or control characters", "--set \"EditorID=MyMod_NewName\"")]
    [InlineData("GMST", "EditorID = fMySetting", "fOther", "--set doesn't change a game setting's EditorID: the game finds a game setting by its EditorID", "Creation Kit")]
    public void A_name_that_cant_be_given_is_refused(string type, string where, string name, string why, string fix)
    {
        using var game = Boxes();
        var said = No(game, "--type", type, "--where", where, "--set", $"EditorID={name}");
        Assert.Contains(why, said);
        Assert.Contains(fix, said);
    }

    // ---- a copied list and the numbers that go by its rows

    /// <summary>Of each kind A and B hold the list and what goes by its rows; C has neither, or the list alone.</summary>
    static Game Numbered()
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(6);
            void List(string name, uint[] items, params uint[] when)
            {
                var list = b.Mod.FormLists.AddNew(name);
                foreach (var n in items) list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(new FormKey(b.Mod.ModKey, n)));
                foreach (var n in when) list.ConditionalEntries.Add(new() { Index = n, Conditions = [new ConditionFloat { ComparisonValue = n, Data = new GetDeadConditionData() }] });
            }
            List("M_ListA", [0x801, 0x802, 0x803], 2);
            List("M_ListB", [0x800], 0);
            List("M_ListC", [0x804, 0x805]);
            List("M_ListD", [0x803, 0x800]);
            void Quest(string name, ushort[] stages, params ushort[] scripts)
            {
                var quest = b.Mod.Quests.AddNew(name);
                foreach (var s in stages) quest.Stages.Add(new() { Index = s, LogEntries = [new() { Note = $"{name} {s}" }] });
                if (scripts.Length > 0) quest.VirtualMachineAdapter = new() { Script = new() { Name = $"Fragments:Quests:QF_{name}" }, Fragments = [.. scripts.Select(s => new QuestScriptFragment { Stage = s, ScriptName = $"Fragments:Quests:QF_{name}", FragmentName = $"Fragment_Stage_{s:0000}_Item_00" })] };
            }
            Quest("M_QuestA", [10, 950], 950);
            Quest("M_QuestB", [10, 20], 20);
            Quest("M_QuestC", [30]);
            Quest("M_QuestD", [10, 40], 40);
            var last = b.Mod.Quests.Last();
            last.Aliases = [new QuestReferenceAlias { ID = 3, Name = "One" }];
            last.VirtualMachineAdapter!.Aliases.Add(new QuestFragmentAlias { Property = new() { Object = last.ToLink<IStarfieldMajorRecordGetter>(), Alias = 3 }, Version = 6, ObjectFormat = 2, Scripts = [new() { Name = "MyMod:OnAlias" }] });
            // quests with aliases: E's scripts name none; F, G and H name one of their own in a setting, a list of them, or a struct; K's setting names an alias of E
            void Aliased(string name, uint[] aliases, Func<Quest, ScriptProperty>? setting)
            {
                Quest(name, [10]);
                var quest = b.Mod.Quests.Last();
                quest.Aliases = [.. aliases.Select(a => new QuestReferenceAlias { ID = a, Name = $"{name}{a}" })];
                if (setting != null) quest.VirtualMachineAdapter = new() { Scripts = [new() { Name = "MyMod:OnQuest", Properties = [new ScriptIntProperty { Name = "Count", Data = 2 }, setting(quest)] }] };
            }
            ScriptObjectProperty Names(Quest quest, short alias, string name = "") => new() { Name = name, Object = quest.ToLink<IStarfieldMajorRecordGetter>(), Alias = alias };
            Aliased("M_QuestE", [5, 3], q => Names(q, -1, "ItsQuest"));
            var other = b.Mod.Quests.Last();
            Aliased("M_QuestF", [4, 6], q => Names(q, 4, "PrimaryRef"));
            Aliased("M_QuestG", [4], q => new ScriptObjectListProperty { Name = "Refs", Objects = [Names(q, -1), Names(q, 4)] });
            Aliased("M_QuestH", [4], q => new ScriptStructProperty { Name = "Pair", Members = [new() { Name = "", Properties = [Names(q, 4, "InStruct")] }] });
            Aliased("M_QuestK", [7], _ => Names(other, 5, "FromE"));
            Quest("M_QuestL", [10, 70], 70);
            b.Mod.Quests.Last().VirtualMachineAdapter!.Scripts.Add(new() { Name = "MyMod:OnQuest", Properties = [Names(b.Mod.Quests.Last(), 2, "PrimaryRef")] });
            Quest("M_QuestM", [10, 950], 950);
            void Perk(string name, ushort id, bool scripts, float value = 1)
            {
                var perk = b.Mod.Perks.AddNew(name);
                perk.Ranks.SetTo([new PerkRank { Effects = [new PerkEntryPointModifyValue { Rank = 0, PerkEntryID = id, Value = value }] }]);
                if (scripts) perk.VirtualMachineAdapter = new() { ScriptFragments = new() { Script = new() { Name = $"Fragments:Perks:PRKF_{name}" }, Fragments = [new() { Index = id, ScriptName = $"Fragments:Perks:PRKF_{name}", FragmentName = "Fragment_Entry_00" }] } };
            }
            Perk("M_PerkA", 5, true);
            Perk("M_PerkB", 0, true);
            Perk("M_PerkC", 5, false);
            Perk("M_PerkD", 0, false, 2);
            Perk("M_PerkE", 5, true);
            void Menu(string name, ushort id)
            {
                var menu = b.Mod.TerminalMenus.AddNew(name);
                menu.MenuItems = [new() { ID = id, Text = name, Target = new TerminalMenuItemReturnToPrevious(), UnusedISET2 = new byte[3] }];
                menu.VirtualMachineAdapter = new() { ScriptFragments = new() { Script = new() { Name = $"Fragments:TerminalMenus:TMF_{name}" }, Fragments = [new() { FragmentIndex = id, ScriptName = $"Fragments:TerminalMenus:TMF_{name}", FragmentName = $"Fragment_TerminalMenu_0{id}" }] } };
            }
            Menu("M_MenuA", 5);
            Menu("M_MenuB", 1);
            Menu("M_MenuC", 5);
            void Scene(string name, int phases, bool scripts)
            {
                var scene = new Scene(b.Mod) { EditorID = name, Quest = new FormLinkNullable<IQuestGetter>(b.Mod.Quests.First().FormKey), Phases = [.. Enumerable.Range(0, phases).Select(i => new ScenePhase { Name = $"{name} {i}" })] };
                if (!scripts) scene.Actions = [new TimerSceneAction { Index = 1, StartPhase = 0, EndPhase = (uint)phases - 1 }];
                else scene.VirtualMachineAdapter = new() { ScriptFragments = new() { Script = new() { Name = $"Fragments:Scenes:SF_{name}" }, PhaseFragments = [new() { Index = (byte)(phases - 1), Flags = ScenePhaseFragment.Flag.OnStart, ScriptName = $"Fragments:Scenes:SF_{name}", FragmentName = "Fragment_Phase_03_Begin" }] } };
                b.Mod.Quests.First().Scenes.Add(scene);
            }
            Scene("M_SceneA", 3, true);
            Scene("M_SceneB", 2, false);
            Scene("M_SceneC", 3, true);
            var chair = b.Mod.Furniture.AddNew("M_ChairA");
            (chair.MarkerParameters, chair.MarkerFiles) = ([new(), new()], [new(), new()]);
            b.Mod.Furniture.AddNew("M_ChairB").MarkerParameters = [new()];
            foreach (var (name, faction) in new[] { ("M_FactionA", 1u), ("M_FactionB", 2u) }) b.Mod.Factions.Add(new Faction(b.Mod) { EditorID = name, Ranks = [new() { Number = faction }] });
        });
        return game;
    }

    static string[] Copying(string type, string record, string options) =>
        ["--type", type, "--where", $"EditorID = {record}", .. options.Split("; ").SelectMany(o => o[0] == '-' ? o.Split(' ', 2) : ["--copy-field", o])];

    /// <summary>A copy never leaves a number that names or counts a row wrong: what `--clear` of the list refuses, a copy refuses too, and two fields that go together come together.</summary>
    [Theory]
    [InlineData("FLST", "M_ListB", "Items=M_ListA", "its Items and its ConditionalEntries go together, and only one of the two would come from FLST M_ListA [", "Copy both, one right after the other: --copy-field \"Items=M_ListA\" --copy-field \"ConditionalEntries=M_ListA\".")]
    [InlineData("FLST", "M_ListC", "Items=M_ListA", "its Items and its ConditionalEntries go together", "Copy both, one right after the other")]
    [InlineData("FLST", "M_ListC", "ConditionalEntries=M_ListA", "its ConditionalEntries and its Items go together", "Copy both, one right after the other")]
    [InlineData("FLST", "M_ListA", "Items=M_ListC", "its Items and its ConditionalEntries go together", "Take the old ones out first: --clear \"ConditionalEntries\" --copy-field \"Items=M_ListC\".")]
    [InlineData("FLST", "M_ListC", "Items=M_ListA; ConditionalEntries=M_ListB", "its Items and its ConditionalEntries go together", "Copy both")]
    [InlineData("FLST", "M_ListB", "ConditionalEntries=M_ListA; --remove-row Items[0]; Items=M_ListA", "its ConditionalEntries and its Items go together", "one right after the other")]
    [InlineData("QUST", "M_QuestB", "Stages=M_QuestA", "a script fragment names log entry 0 of stage 20.", "Take the fragment out first: --remove-row \"VirtualMachineAdapter.Fragments[0]\".")]
    [InlineData("QUST", "M_QuestB", "VirtualMachineAdapter=M_QuestA", "] names log entry 0 of stage 950, and this record has none.", "Copy both, without the scripts that it has now: --clear \"VirtualMachineAdapter\" --copy-field \"Stages=M_QuestA\" --copy-field \"VirtualMachineAdapter=M_QuestA\".")]
    [InlineData("QUST", "M_QuestC", "Stages=M_QuestD; VirtualMachineAdapter=M_QuestD", "QUST M_QuestD [", "Copy it in the Creation Kit.")]
    [InlineData("QUST", "M_QuestC", "VirtualMachineAdapter=M_QuestD", "] has scripts on its aliases too, and they name that quest and the numbers of its aliases.", "Copy it in the Creation Kit.")]
    [InlineData("QUST", "M_QuestC", "VirtualMachineAdapter.Fragments=M_QuestA", "] names log entry 0 of stage 950, and this record has none.", "Copy both")]
    [InlineData("QUST", "M_QuestD", "Aliases=M_QuestE", "--copy-field can't change Aliases: a script on alias 3 names it by its number, and that can be another alias or none then.", "Copy them in the Creation Kit.")]
    [InlineData("QUST", "M_QuestF", "Aliases=M_QuestE", "--copy-field can't change Aliases: a script's setting PrimaryRef names alias 4 by its number", "Copy them in the Creation Kit.")]
    [InlineData("QUST", "M_QuestG", "Aliases=M_QuestF", "a script's setting names alias 4 by its number", "Copy them in the Creation Kit.")]
    [InlineData("QUST", "M_QuestH", "Aliases=M_QuestE", "a script's setting InStruct names alias 4 by its number", "Copy them in the Creation Kit.")]
    [InlineData("QUST", "M_QuestE", "VirtualMachineAdapter.Scripts=M_QuestF", "--copy-field can't change VirtualMachineAdapter.Scripts: in QUST M_QuestF [", "Copy it in the Creation Kit.")]
    [InlineData("QUST", "M_QuestB", "VirtualMachineAdapter=M_QuestF", "] a script's setting PrimaryRef names alias 4, and the copy would still name that quest's alias.", "Copy it in the Creation Kit.")]
    [InlineData("QUST", "M_QuestC", "VirtualMachineAdapter=M_QuestG", "] a script's setting names alias 4, and the copy", "Copy it in the Creation Kit.")]
    [InlineData("QUST", "M_QuestC", "VirtualMachineAdapter.Scripts=M_QuestH", "] a script's setting InStruct names alias 4, and the copy", "Copy it in the Creation Kit.")]
    [InlineData("QUST", "M_QuestC", "VirtualMachineAdapter.Fragments=M_QuestL", "] names log entry 0 of stage 70, and this record has none.", "Copy it in the Creation Kit.")]
    [InlineData("QUST", "M_QuestM", "VirtualMachineAdapter.Fragments=M_QuestA", "its script fragments would name Fragments:Quests:QF_M_QuestA, and the script that holds their code would be Fragments:Quests:QF_M_QuestM.", "Copy both: --copy-field \"VirtualMachineAdapter.Script=M_QuestA\" --copy-field \"VirtualMachineAdapter.Fragments=M_QuestA\".")]
    [InlineData("QUST", "M_QuestM", "VirtualMachineAdapter.Script=M_QuestA", "its script fragments would name Fragments:Quests:QF_M_QuestM, and the script that holds their code would be Fragments:Quests:QF_M_QuestA.", "Copy both")]
    [InlineData("QUST", "M_QuestM", "VirtualMachineAdapter.Fragments=M_QuestA; VirtualMachineAdapter.Script=M_QuestM", "its script fragments would name Fragments:Quests:QF_M_QuestA", "Copy both")]
    [InlineData("PERK", "M_PerkE", "VirtualMachineAdapter.ScriptFragments.Script=M_PerkA", "its script fragments would name Fragments:Perks:PRKF_M_PerkE", "Copy the two together: --copy-field \"VirtualMachineAdapter.ScriptFragments=M_PerkA\".")]
    [InlineData("PERK", "M_PerkE", "VirtualMachineAdapter.ScriptFragments.Fragments=M_PerkA", "its script fragments would name Fragments:Perks:PRKF_M_PerkA", "Copy the two together")]
    [InlineData("TMLM", "M_MenuC", "VirtualMachineAdapter.ScriptFragments.Fragments=M_MenuA", "its script fragments would name Fragments:TerminalMenus:TMF_M_MenuA", "Copy the two together")]
    [InlineData("SCEN", "M_SceneC", "VirtualMachineAdapter.ScriptFragments.PhaseFragments=M_SceneA", "its script fragments would name Fragments:Scenes:SF_M_SceneA", "Copy the two together")]
    [InlineData("PERK", "M_PerkB", "Ranks=M_PerkA", "a script fragment names the effect with PerkEntryID 0.", "Take the fragment out first: --remove-row \"VirtualMachineAdapter.ScriptFragments.Fragments[0]\".")]
    [InlineData("PERK", "M_PerkB", "Ranks=M_PerkD", "a script fragment names the effect with PerkEntryID 0.", "Take the fragment out first")]
    [InlineData("PERK", "M_PerkD", "VirtualMachineAdapter=M_PerkA", "] names the effect with PerkEntryID 5, and this record has none.", "--copy-field \"Ranks=M_PerkA\"")]
    [InlineData("TMLM", "M_MenuB", "MenuItems=M_MenuA", "a script fragment names the item with ID 1.", "Take the fragment out first")]
    [InlineData("TMLM", "M_MenuB", "VirtualMachineAdapter=M_MenuA", "] names the item with ID 5, and this record has none.", "--copy-field \"MenuItems=M_MenuA\"")]
    [InlineData("SCEN", "M_SceneA", "Actions=M_SceneB", "the actions name the scene's phases by their numbers, and LastActionIndex is the highest of their own numbers.", "Creation Kit.")]
    [InlineData("SCEN", "M_SceneA", "Phases=M_SceneB", "a script fragment of the scene names phase 2 by its number", "Creation Kit.")]
    [InlineData("SCEN", "M_SceneB", "Phases=M_SceneA", "an action of the scene names phase 1 by its number", "Creation Kit.")]
    [InlineData("SCEN", "M_SceneB", "VirtualMachineAdapter=M_SceneA", "] names phase 2, and this record has none.", "Copy it in the Creation Kit.")]
    [InlineData("FURN", "M_ChairB", "MarkerParameters=M_ChairA", "its MarkerParameters and its MarkerFiles go together", "Copy both, one right after the other: --copy-field \"MarkerParameters=M_ChairA\" --copy-field \"MarkerFiles=M_ChairA\".")]
    [InlineData("FURN", "M_ChairA", "MarkerParameters=M_ChairB", "its MarkerParameters and its MarkerFiles go together", "Copy it in the Creation Kit.")]
    [InlineData("FACT", "M_FactionA", "Ranks=M_FactionB", "each rank has a number, and other records name it by that.", "Creation Kit.")]
    public void A_copy_leaves_no_number_of_a_row_wrong(string type, string record, string options, string why, string fix)
    {
        using var game = Numbered();
        var said = No(game, Copying(type, record, options));
        Assert.Contains(why, said);
        Assert.Contains(fix, said);
    }

    /// <summary>A new number of a row that the record's scripts name by it: refused, unless what names it gets the new number in the same run.</summary>
    [Theory]
    [InlineData("QUST", "M_QuestA", "Stages[Index=950].Index=955", "a script fragment names log entry 0 of stage 950, and the record has none then", "--set \"VirtualMachineAdapter.Fragments[0].Stage=<number>\"")]
    [InlineData("QUST", "M_QuestA", "Stages[Index=950].Index+=5", "a script fragment names log entry 0 of stage 950, and the record has none then", "--set \"VirtualMachineAdapter.Fragments[0].Stage=<number>\"")]
    [InlineData("QUST", "M_QuestA", "VirtualMachineAdapter.Fragments[0].Stage=20", "a script fragment names log entry 0 of stage 20, and", "in the same run")]
    [InlineData("PERK", "M_PerkA", "Ranks[0].Effects[0].PerkEntryID=6", "a script fragment names the effect with PerkEntryID 5, and", "--set \"VirtualMachineAdapter.ScriptFragments.Fragments[0].Index=<number>\"")]
    [InlineData("TMLM", "M_MenuA", "MenuItems[0].ID=6", "a script fragment names the item with ID 5, and", "--set \"VirtualMachineAdapter.ScriptFragments.Fragments[0].FragmentIndex=<number>\"")]
    [InlineData("QUST", "M_QuestF", "Aliases[ID=4].ID=9", "scripts and conditions name alias 4 by its ID, and it would have another one", "Leave its ID as it is, or change it in the Creation Kit.")]
    public void A_new_number_leaves_no_script_behind(string type, string record, string set, string why, string fix)
    {
        using var game = Numbered();
        var said = No(game, "--type", type, "--where", $"EditorID = {record}", "--set", set);
        Assert.Contains(why, said);
        Assert.Contains(fix, said);
    }

    /// <summary>An alias that the quest has keeps its ID, also when another one gets that ID in the same run. A new row can have one.</summary>
    [Fact]
    public void Two_aliases_cant_swap_their_ids()
    {
        using var game = Numbered();
        string[] quest = ["--type", "QUST", "--where", "EditorID = M_QuestE"];   // its aliases are 5 and 3
        Assert.Contains("scripts and conditions name alias 5 by its ID, and it would have another one", No(game, [.. quest, "--set", "Aliases[0].ID=3", "--set", "Aliases[1].ID=5"]));
        Assert.Contains("name alias 3 by its ID", No(game, [.. quest, "--add-row", "Aliases=[1]", "--set", "Aliases[1].ID=9"]));
        EditListFixTests.Ok(game, [.. quest, "--add-row", "Aliases=[1]", "--set", "Aliases[last].ID=9", "--set", "Aliases[last].ID=10"]);
    }

    /// <summary>Real quests have fragments that name another script than the one that holds them. A copy that leaves that as it was is fine.</summary>
    [Fact]
    public void A_fragment_that_named_another_script_before_stops_no_copy()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            foreach (var (name, script) in new[] { ("M_Quest", "QF_Old"), ("M_Same", "QF_Old"), ("M_Other", "QF_Else") })
            {
                var quest = b.Mod.Quests.AddNew(name);
                quest.Stages.Add(new() { Index = 10, LogEntries = [new() { Note = "a note" }] });
                quest.VirtualMachineAdapter = new() { Script = new() { Name = "QF_M" }, Fragments = [new QuestScriptFragment { Stage = 10, ScriptName = script, FragmentName = "Fragment_" + name }] };
            }
        });
        Assert.Contains("its script fragments would name QF_Else", No(game, "--type", "QUST", "--where", "EditorID = M_Quest", "--copy-field", "VirtualMachineAdapter.Fragments=M_Other"));
        EditListFixTests.Ok(game, "--type", "QUST", "--where", "EditorID = M_Quest", "--copy-field", "VirtualMachineAdapter.Fragments=M_Same");
    }

    /// <summary>Some of the game's own fragments name a stage that isn't there. Such a quest can still be changed.</summary>
    [Fact]
    public void A_fragment_that_named_no_row_before_stops_no_edit()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.Stages.Add(new() { Index = 10, LogEntries = [new() { Note = "a note" }] });
            quest.VirtualMachineAdapter = new() { Script = new() { Name = "QF_M" }, Fragments = [new QuestScriptFragment { Stage = 99, ScriptName = "QF_M", FragmentName = "Fragment_0" }] };
        });
        EditListFixTests.Ok(game, "--type", "QUST", "--set", "Stages[0].Index=15");
    }

    [Theory]
    [InlineData("QUST", "M_QuestA", "--set; Stages[Index=950].Index=955; --set; VirtualMachineAdapter.Fragments[0].Stage=955")]
    [InlineData("QUST", "M_QuestA", "--set; VirtualMachineAdapter.Fragments[0].Stage=955; --set; Stages[Index=950].Index=955")]
    [InlineData("QUST", "M_QuestA", "--set; Stages[Index=10].Index=15")]   // no script names it
    [InlineData("PERK", "M_PerkA", "--set; Ranks[0].Effects[0].PerkEntryID=6; --set; VirtualMachineAdapter.ScriptFragments.Fragments[0].Index=6")]
    [InlineData("TMLM", "M_MenuA", "--set; MenuItems[0].ID=6; --set; VirtualMachineAdapter.ScriptFragments.Fragments[0].FragmentIndex=6")]
    [InlineData("QUST", "M_QuestE", "--add-row; Aliases=[0]; --set; Aliases[last].ID=9")]
    [InlineData("QUST", "M_QuestE", "--remove-row; Aliases[0]")]
    public void Both_numbers_change_in_one_run(string type, string record, string options)
    {
        using var game = Numbered();
        Assert.Contains("; 1 record changed; ", EditListFixTests.Ok(game, ["--type", type, "--where", $"EditorID = {record}", .. options.Split("; ")]));
    }

    /// <summary>What the refusals name works, and so does a list that nothing goes by.</summary>
    [Theory]
    [InlineData("FLST", "M_ListB", "Items=M_ListA; ConditionalEntries=M_ListA", "M_ListA", "LNAM INAM CTDA")]
    [InlineData("FLST", "M_ListC", "ConditionalEntries=M_ListA; Items=M_ListA", "M_ListA", "LNAM INAM CTDA")]
    [InlineData("FLST", "M_ListA", "--clear ConditionalEntries; Items=M_ListC", "M_ListC", "LNAM INAM CTDA")]
    [InlineData("FLST", "M_ListC", "Items=M_ListD", "M_ListD", "LNAM INAM CTDA")]
    [InlineData("FURN", "M_ChairB", "MarkerParameters=M_ChairA; MarkerFiles=M_ChairA", "M_ChairA", "SNAM NAM1 ZNAM")]
    [InlineData("QUST", "M_QuestB", "--clear VirtualMachineAdapter; Stages=M_QuestA; VirtualMachineAdapter=M_QuestA", "M_QuestA", "VMAD INDX NAM2")]
    [InlineData("QUST", "M_QuestC", "Stages=M_QuestA; VirtualMachineAdapter=M_QuestA", "M_QuestA", "VMAD INDX NAM2")]
    [InlineData("PERK", "M_PerkC", "VirtualMachineAdapter=M_PerkA", "M_PerkA", "VMAD PRKE PRKR EPFD")]
    [InlineData("PERK", "M_PerkB", "--clear VirtualMachineAdapter; Ranks=M_PerkA; VirtualMachineAdapter=M_PerkA", "M_PerkA", "VMAD PRKE PRKR EPFD")]
    [InlineData("QUST", "M_QuestB", "--clear VirtualMachineAdapter.Fragments; VirtualMachineAdapter.Script=M_QuestA", "M_QuestB", "INDX NAM2")]
    [InlineData("QUST", "M_QuestB", "Aliases=M_QuestF", "M_QuestF", "ALST ALID")]
    [InlineData("QUST", "M_QuestM", "VirtualMachineAdapter.Script=M_QuestA; VirtualMachineAdapter.Fragments=M_QuestA", "M_QuestA", "VMAD")]
    [InlineData("QUST", "M_QuestM", "VirtualMachineAdapter.Fragments=M_QuestA; VirtualMachineAdapter.Script=M_QuestA", "M_QuestA", "VMAD")]
    [InlineData("PERK", "M_PerkE", "VirtualMachineAdapter.ScriptFragments=M_PerkA", "M_PerkA", "VMAD")]
    [InlineData("TMLM", "M_MenuC", "VirtualMachineAdapter.ScriptFragments=M_MenuA", "M_MenuA", "VMAD")]
    [InlineData("SCEN", "M_SceneC", "VirtualMachineAdapter.ScriptFragments=M_SceneA", "M_SceneA", "VMAD")]
    [InlineData("QUST", "M_QuestE", "Aliases=M_QuestF", "M_QuestF", "ALST ALID")]
    [InlineData("QUST", "M_QuestK", "Aliases=M_QuestF", "M_QuestF", "ALST ALID")]
    [InlineData("QUST", "M_QuestB", "VirtualMachineAdapter.Scripts=M_QuestK", "M_QuestB", "INDX NAM2")]
    [InlineData("QUST", "M_QuestC", "VirtualMachineAdapter=M_QuestE", "M_QuestE", "VMAD")]
    [InlineData("QUST", "M_QuestE", "VirtualMachineAdapter=M_QuestK", "M_QuestK", "VMAD")]
    [InlineData("QUST", "M_QuestF", "--clear VirtualMachineAdapter; Aliases=M_QuestE", "M_QuestE", "ALST ALID")]
    [InlineData("TMLM", "M_MenuB", "--clear VirtualMachineAdapter; MenuItems=M_MenuA; VirtualMachineAdapter=M_MenuA", "M_MenuA", "VMAD ITID ITXT")]
    public void A_copy_takes_what_goes_together(string type, string record, string options, string like, string sigs)
    {
        using var game = Numbered();
        EditListFixTests.Ok(game, Copying(type, record, options));
        foreach (var sig in sigs.Split(' ')) Assert.Equal(Field(Input(game), like, sig), Field(New(game), record, sig));
    }

    /// <summary>A list that is the same already is no change, whatever goes by it.</summary>
    [Fact]
    public void A_copy_of_the_same_rows_is_no_change()
    {
        using var game = Numbered();
        Assert.Contains("is so already: --copy-field Ranks would change nothing.", No(game, Copying("PERK", "M_PerkA", "Ranks=M_PerkC")));
    }
}
