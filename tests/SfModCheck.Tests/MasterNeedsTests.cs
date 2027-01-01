// sf-mod-check find --plugin X --needs M (MasterNeeds.cs, 0.43.0). Made-up plugins only; each test runs the program, and checks
// the answer against what edit --drop-master does with the same file.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class MasterNeedsTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>MnBase.esm, MnExtra.esm and MnLater.esm (full), each with a keyword, a misc item and a cell, and MnMod.esm with all three as masters.</summary>
    sealed class Game : Sandbox
    {
        public readonly Dictionary<string, (FormKey Keyword, FormKey Item, FormKey Cell)> Of = [];
        public string Mod => Path.Combine(Dir, "MnMod.esm");

        /// <param name="between">MnLater.esm has MnBetween.esm as its master, and that one has MnExtra.esm</param>
        public Game(Action<StarfieldMod, Game> fill, Action<StarfieldMod, Game>? later = null, string first = "MnBase", bool between = false)
        {
            foreach (var name in new[] { first, "MnExtra", "MnLater" })
            {
                var m = Plugin.New(name + ".esm", PluginStyle.Full, "test", "made-up master");
                var cell = new Cell(m) { EditorID = name + "_Cell", Flags = Cell.Flag.IsInteriorCell };
                m.Cells.Add(new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }] });
                Of[name] = (m.Keywords.AddNew(name + "_Keyword").FormKey, m.MiscItems.AddNew(name + "_Item").FormKey, cell.FormKey);
                if (name == "MnLater") later?.Invoke(m, this);
                if (name == "MnLater" && between) Write(Plugin.New("MnBetween.esm", PluginStyle.Full, "test", "made-up master"), ["MnExtra.esm"], Dir);
                Write(m, name == "MnLater" && later != null ? ["MnExtra.esm"] : name == "MnLater" && between ? ["MnBetween.esm"] : [], Dir);
            }
            var mod = Plugin.New("MnMod.esm", PluginStyle.Full, "test", "made-up mod");
            fill(mod, this);
            Write(mod, [first + ".esm", "MnExtra.esm", "MnLater.esm"], Dir);
        }

        internal void Write(StarfieldMod m, string[] masters, string to)
        {
            using var g = new GameData(Dir);
            foreach (var x in masters) g.Open(x);
            PluginWriter.Write(m, to, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = masters.Select(x => ModKey.FromFileName(x)).ToList() });
        }

        public (int Code, string Out, string Err) Find(params string[] args)
        {
            var (code, stdout, stderr) = ExeTests.RunSplit([.. new[] { "find", "--plugin", Mod }, .. args, "--data", Dir]);
            return (code, stdout.Replace("\r", ""), stderr);
        }

        /// <summary>Whether edit drops the master.</summary>
        public (bool Dropped, string Out) Drop(string master)
        {
            var (code, stdout, stderr) = ExeTests.RunSplit(["edit", Mod, "--out", Path.Combine(Sub("out"), "MnMod.esm"), "--drop-master", master, "--data", Dir]);
            return (code == 0, stdout + stderr);
        }
    }

    static void Item(StarfieldMod m, string id, params FormKey[] keywords) => m.MiscItems.AddNew(id).Keywords = [.. keywords.Select(k => k.ToLink<IKeywordGetter>())];

    /// <summary>An item with a number in data that Mutagen keeps as bytes.</summary>
    static void Lamp(StarfieldMod m, uint number) => m.MiscItems.AddNew("MN_Lamp").Components.Add(new LightAttachmentFormComponent { REFL = new byte[] { 66 }.Concat(BitConverter.GetBytes(number)).ToArray() });

    [Fact]
    public void Overrides_and_links_are_listed_with_their_places()
    {
        using var g = new Game((m, g) =>
        {
            Item(m, "MN_Own", g.Of["MnBase"].Keyword, g.Of["MnExtra"].Keyword);
            m.MiscItems.Add(new MiscItem(g.Of["MnExtra"].Item, StarfieldRelease.Starfield) { EditorID = "MnExtra_Item", Value = 4 });
            var list = m.LeveledItems.AddNew("MN_List");
            list.Entries = [new LeveledItemEntry { Reference = g.Of["MnBase"].Item.ToLink<IItemGetter>() }, new LeveledItemEntry { Reference = g.Of["MnExtra"].Item.ToLink<IItemGetter>() }];
        });
        var (code, o, _) = g.Find("--needs", "mnextra.esm");   // letter case doesn't matter
        Assert.Equal(0, code);
        Assert.Contains("records of MnExtra.esm that MnMod.esm overrides (1):\n  MISC MnExtra_Item [000801:MnExtra.esm]\n", o.Replace(g.Of["MnExtra"].Item.ToString(), "000801:MnExtra.esm"));
        Assert.Contains($"links to records of MnExtra.esm (2):\n", o);
        Assert.Matches(@"  MISC MN_Own \[\w{6}:MnMod\.esm\]: KWDA, byte 4 \(MISC\.Keywords\) -> KYWD MnExtra_Keyword \[\w{6}:MnExtra\.esm\]\n", o);
        Assert.Matches(@"  LVLI MN_List \[\w{6}:MnMod\.esm\]: LVLO 2, byte 4 \(LeveledItemEntry\.Reference\) -> MISC MnExtra_Item \[\w{6}:MnExtra\.esm\]\n", o);
        Assert.DoesNotContain("MnBase", o);
        Assert.Contains("RESULT: NEEDED: MnMod.esm uses MnExtra.esm (1 override, 2 links, 0 numbers that may be links) (", o);
        Assert.False(g.Drop("MnExtra.esm").Dropped);
        // --max, and the JSON
        o = g.Find("--needs", "MnExtra.esm", "--max", "1").Out;
        Assert.Contains("  ... and 1 more (--max 0 lists them all)\n", o);
        Assert.DoesNotContain("LVLI", o);
        Assert.Contains("2 links", o);
        Assert.Equal(1, JsonDocument.Parse(g.Find("--needs", "MnExtra.esm", "--json", "--max", "1").Out).RootElement.GetProperty("needs").GetProperty("links").GetArrayLength());
        using var j = JsonDocument.Parse(g.Find("--needs", "MnExtra.esm", "--json").Out);
        var needs = j.RootElement.GetProperty("needs");
        Assert.True(needs.GetProperty("needed").GetBoolean());
        var link = needs.GetProperty("links").EnumerateArray().Single(l => l.GetProperty("record").GetProperty("type").GetString() == "LVLI");
        Assert.Equal(("LVLO", 2, 4, g.Of["MnExtra"].Item.ToString()), (link.GetProperty("subrecord").GetString(), link.GetProperty("number").GetInt32(), link.GetProperty("offset").GetInt32(), link.GetProperty("target").GetProperty("formKey").GetString()));
    }

    [Fact]
    public void A_master_that_nothing_uses_is_not_needed_and_edit_drops_it()
    {
        using var g = new Game((m, g) => { Item(m, "MN_Own", g.Of["MnBase"].Keyword, g.Of["MnLater"].Keyword); Lamp(m, 0x01ABCDEF); });   // the number is no record's
        var (code, o, _) = g.Find("--needs", "MnExtra.esm");
        Assert.Equal(1, code);
        Assert.Contains("RESULT: NOT NEEDED: nothing in MnMod.esm uses MnExtra.esm (", o);
        var (dropped, why) = g.Drop("MnExtra.esm");
        Assert.True(dropped, why);
    }

    [Fact]
    public void A_perks_activity_text_is_a_link()
    {
        static void Perk(StarfieldMod m, uint number) => m.Perks.AddNew("MN_Perk").Ranks.Add(new PerkRank { Activities = [new Activity { ATAN = "x", Configuration = $"{{\"Stream\":[\"{number}\"]}}" }] });
        using var g = new Game((m, g) => Perk(m, 0x01000000 | g.Of["MnExtra"].Keyword.ID));
        var (code, o, _) = g.Find("--needs", "MnExtra.esm");
        Assert.Equal(0, code);
        Assert.Matches(@"  PERK MN_Perk \[\w{6}:MnMod\.esm\]: ATAV, byte 12 -> KYWD MnExtra_Keyword ", o);
        // a number of a later master: nothing uses MnExtra.esm, but dropping it would make that number another file's
        using var later = new Game((m, g) => Perk(m, 0x02000000 | g.Of["MnLater"].Keyword.ID));
        (code, o, _) = later.Find("--needs", "MnExtra.esm");
        Assert.Equal(2, code);
        Assert.Contains("edit --drop-master refuses to drop MnExtra.esm: The perk MN_Perk names a form of MnLater.esm", o);
        Assert.Contains("RESULT: NOT SETTLED: nothing was found in MnMod.esm that uses MnExtra.esm, but edit --drop-master refuses to drop it", o);
        Assert.False(later.Drop("MnExtra.esm").Dropped);
        var json = JsonDocument.Parse(later.Find("--needs", "MnExtra.esm", "--json").Out).RootElement;
        Assert.Equal("not settled", json.GetProperty("result").GetString());
    }

    /// <summary>The second and the third of four activities hold a number of the master.</summary>
    [Fact]
    public void Each_activity_of_a_perk_has_its_own_place()
    {
        using var g = new Game((m, g) =>
        {
            uint extra = 0x01000000 | g.Of["MnExtra"].Keyword.ID, later = 0x02000000 | g.Of["MnLater"].Keyword.ID;
            static Activity Act(string stream) => new() { ATAN = "x", Configuration = $"{{\"Stream\":[{stream}]}}" };
            m.Perks.AddNew("MN_Perk").Ranks.Add(new PerkRank { Activities = [Act($"\"{later}\""), Act($"\"{extra}\""), Act($"\"{later}\",\"{extra}\""), Act("")] });
        });
        var o = g.Find("--needs", "MnExtra.esm").Out;
        Assert.Contains($"links to records of MnExtra.esm (2):\n  PERK MN_Perk [000800:MnMod.esm]: ATAV 2, byte 12 -> KYWD MnExtra_Keyword [000801:MnExtra.esm]\n  PERK MN_Perk [000800:MnMod.esm]: ATAV 3, byte {12 + "33556481\",\"".Length} -> KYWD MnExtra_Keyword [", o);
    }

    [Fact]
    public void A_number_that_may_be_a_link_is_listed_apart()
    {
        using var g = new Game((m, g) => Lamp(m, 0x01000000 | g.Of["MnExtra"].Keyword.ID));
        var (code, o, _) = g.Find("--needs", "MnExtra.esm");
        Assert.Equal(0, code);
        Assert.DoesNotContain("links to records of MnExtra.esm (", o.Replace("may be links to records", ""));
        Assert.Matches(@"numbers that may be links to records of MnExtra\.esm; edit --drop-master keeps the master for them \(1\):\n  MISC MN_Lamp \[\w{6}:MnMod\.esm\]: REFL, byte 1 -> KYWD MnExtra_Keyword ", o);
        Assert.Contains("RESULT: MAY BE NEEDED: 0 overrides, 0 links, 1 number that may be a link (", o);
        // a script that reads only "needed" must not take it for no
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(g.Find("--needs", "MnExtra.esm", "--json").Out).RootElement.GetProperty("needs").GetProperty("needed").ValueKind);
        Assert.False(g.Drop("MnExtra.esm").Dropped);
    }

    /// <summary>The first master's numbers have no digits in front, so beside a real use every count would be listed.</summary>
    [Fact]
    public void A_number_of_the_first_master_is_listed_only_when_nothing_else_uses_it()
    {
        using var alone = new Game((m, g) => Lamp(m, g.Of["MnBase"].Keyword.ID));
        Assert.Contains("RESULT: MAY BE NEEDED: 0 overrides, 0 links, 1 number that may be a link (", alone.Find("--needs", "MnBase.esm").Out);
        using var used = new Game((m, g) => { Lamp(m, g.Of["MnBase"].Keyword.ID); Item(m, "MN_Own", g.Of["MnBase"].Keyword); });
        Assert.Contains("RESULT: NEEDED: MnMod.esm uses MnBase.esm (0 overrides, 1 link; numbers that may be links not looked for, because small counts look like numbers of MnBase.esm's records) (", used.Find("--needs", "MnBase.esm").Out);
        var needs = JsonDocument.Parse(used.Find("--needs", "MnBase.esm", "--json").Out).RootElement.GetProperty("needs");
        Assert.Equal(JsonValueKind.Null, needs.GetProperty("mayBeLinkCount").ValueKind);
        // with no number that looks like one, there is nothing to say
        using var none = new Game((m, g) => Item(m, "MN_Own", g.Of["MnExtra"].Keyword));
        Assert.Contains("(0 overrides, 1 link, 0 numbers that may be links) (", none.Find("--needs", "MnExtra.esm").Out);
    }

    [Fact]
    public void A_record_the_master_lacks_is_said_and_the_player_has_a_name()
    {
        using var g = new Game((m, g) => m.FormLists.AddNew("MN_List").Items.AddRange([FormKey.Factory("000014:Starfield.esm").ToLink<IStarfieldMajorRecordGetter>(), FormKey.Factory("0ABCDE:Starfield.esm").ToLink<IStarfieldMajorRecordGetter>()]), first: "Starfield");
        var (_, o, _) = g.Find("--needs", "Starfield.esm");
        Assert.Matches(@": LNAM 1, byte 0 \(.*\) -> ACHR PlayerRef \[000014:Starfield\.esm\]\n", o);
        Assert.Contains("[0ABCDE:Starfield.esm], which the master doesn't have\n", o);
    }

    /// <summary>Mutagen stops at a list that the plugin holds twice. The links before it are there all the same.</summary>
    [Fact]
    public void A_plugin_that_cant_be_read_to_its_end_has_its_links_listed()
    {
        using var g = new Game((m, g) => { Item(m, "MN_Own", g.Of["MnExtra"].Keyword); m.FormLists.AddNew("MN_Twice"); });
        Twice(g.Mod, "FLST");
        var (code, o, _) = g.Find("--needs", "MnExtra.esm");
        Assert.Equal(2, code);
        Assert.Contains("links to records of MnExtra.esm (1):\n  MISC MN_Own [", o);
        Assert.Contains("not checked: Mutagen can't read MnMod.esm to its end (RecordException: Two records with the same FormKey ", o);
    }

    /// <summary>Where a link is comes from a second reading, which refuses a record the plugin holds twice.</summary>
    [Fact]
    public void A_link_is_listed_when_its_place_cant_be_told()
    {
        using var g = new Game((m, g) => Room(m, g.Of["MnExtra"].Item));
        Twice(g.Mod, "REFR");
        var (code, o, _) = g.Find("--needs", "MnExtra.esm");
        Assert.Equal(2, code);
        Assert.True(o.Contains(": REFR.Base -> MISC MnExtra_Item ["), o);
        Assert.Contains("not checked: only the links Mutagen lists are here, without their places: MnMod.esm holds the record ", o);
    }

    /// <summary>A light plugin whose one master is a medium one: the search for the places is sure of none, and each link is still listed once.</summary>
    [Fact]
    public void A_link_of_a_script_to_a_medium_master_is_listed_once_with_its_place()
    {
        using var g = new Game((_, _) => { });
        var medium = Plugin.New("MnMedium.esm", PluginStyle.Medium, "test", "made-up master");
        var quest = medium.Quests.AddNew("MN_Quest");
        g.Write(medium, ["MnBase.esm"], g.Dir);
        var mod = Plugin.New("MnLight.esm", PluginStyle.Light, "test", "made-up mod");
        var q = mod.Quests.AddNew("MN_Own");
        q.VirtualMachineAdapter = new QuestAdapter();
        q.VirtualMachineAdapter.Scripts.Add(new ScriptEntry { Name = "MN:Script", Properties = [new ScriptObjectProperty { Name = "TheQuest", Object = quest.ToLink<IStarfieldMajorRecordGetter>() }] });
        g.Write(mod, ["MnMedium.esm"], g.Dir);
        var (code, o, e) = ExeTests.RunSplit("find", "--plugin", Path.Combine(g.Dir, "MnLight.esm"), "--needs", "MnMedium.esm", "--data", g.Dir);
        Assert.True(code == 0, o + e);
        Assert.True(o.Replace("\r", "").Contains("links to records of MnMedium.esm (1):\n  QUST MN_Own [000800:MnLight.esm]: VMAD, byte 36 (ScriptObjectProperty.Object) -> QUST MN_Quest ["), o + e);
        Assert.False(o.Contains("numbers that may be links to"), o);
    }

    static byte[] Id(uint number) => BitConverter.GetBytes(number);

    /// <summary>A legendary item's links that Mutagen keeps as bytes, in a plugin where neither reading can tell the places: they are listed all the same.</summary>
    [Fact]
    public void A_link_in_a_field_of_a_known_layout_is_listed_when_nothing_else_finds_it()
    {
        using var g = new Game((m, g) => m.LegendaryItems.AddNew("MN_Legend").KNAM = (byte[])[.. Id(0), .. Id(1), .. Id(0x01000000 | g.Of["MnExtra"].Keyword.ID)]);
        Twice(g.Mod, "LGDI");
        var (code, o, _) = g.Find("--needs", "MnExtra.esm");
        Assert.Equal(2, code);
        Assert.Contains("links to records of MnExtra.esm (2):\n  LGDI MN_Legend [000800:MnMod.esm]: KNAM, byte 8 -> KYWD MnExtra_Keyword [", o);
    }

    /// <summary>A link that Mutagen keeps as bytes is a number that names a record, too: it isn't listed once more as one that may be a link.</summary>
    [Fact]
    public void A_link_that_mutagen_keeps_as_bytes_is_listed_once()
    {
        using var g = new Game((m, g) =>
        {
            var quest = m.Quests.AddNew("MN_Own");
            quest.DialogTopics.Add(new DialogTopic(m) { EditorID = "MN_Topic", Quest = quest.ToLink<IQuestGetter>(), Responses = [new DialogResponses(m) { EditorID = "MN_Line", TPIC = Id(0x01000000 | g.Of["MnExtra"].Keyword.ID) }] });
        });
        var o = g.Find("--needs", "MnExtra.esm").Out;
        Assert.Contains("]: TPIC, byte 0 -> KYWD MnExtra_Keyword [", o);
        Assert.Contains("RESULT: NEEDED: MnMod.esm uses MnExtra.esm (0 overrides, 1 link, 0 numbers that may be links) (", o);
    }

    /// <summary>A number in a script that is a record's of the first master, beside a link to it: the one is a link, the other may be.</summary>
    [Fact]
    public void A_number_in_a_script_that_may_be_a_link_is_listed_beside_one()
    {
        using var g = new Game((m, g) =>
        {
            var key = g.Of["MnBase"].Keyword;
            var q = m.Quests.AddNew("MN_Own");
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(new ScriptEntry { Name = "MN:Script", Properties = [new ScriptIntProperty { Name = "Number", Data = (int)key.ID }, new ScriptObjectProperty { Name = "TheLink", Object = key.ToLink<IStarfieldMajorRecordGetter>() }] });
            Lamp(m, key.ID);   // a number that isn't looked for
        });
        var o = g.Find("--needs", "MnBase.esm").Out;
        Assert.Contains("links to records of MnBase.esm (1):\n  QUST MN_Own [000800:MnMod.esm]: VMAD, byte 49 (ScriptObjectProperty.Object) -> KYWD MnBase_Keyword [", o);
        Assert.Contains("keeps the master for them (1):\n  QUST MN_Own [000800:MnMod.esm]: VMAD, byte 30 -> KYWD MnBase_Keyword [", o);
        // the list has its count, although other such numbers weren't looked for
        Assert.Contains("1 number that may be a link; more such numbers not looked for", o);
        Assert.Equal(1, JsonDocument.Parse(g.Find("--needs", "MnBase.esm", "--json").Out).RootElement.GetProperty("needs").GetProperty("mayBeLinkCount").GetInt32());
    }

    /// <summary>An owner's second number that is a record's of the first master: Mutagen lists a link, but the number can be a rank, so the link isn't put there.</summary>
    [Fact]
    public void A_link_to_the_first_master_isnt_put_where_a_count_can_be()
    {
        using var g = new Game((m, g) => m.Containers.AddNew("MN_Box").Items = [new ContainerEntry
        {
            Item = new ContainerItem { Item = g.Of["MnLater"].Item.ToLink<IItemGetter>(), Count = 1 },
            Data = new ExtraData { Owner = new FactionOwner { Faction = new FormLink<IFactionGetter>(FormKey.Factory("0ABCDE:MnExtra.esm")), RequiredRank = (int)g.Of["MnBase"].Keyword.ID } },
        }]);
        var o = g.Find("--needs", "MnBase.esm").Out;
        Assert.Contains("]: UntypedOwner.VariableData -> KYWD MnBase_Keyword [", o);
        Assert.Contains("keeps the master for them (1):\n  CONT MN_Box [000800:MnMod.esm]: COED, byte 4 -> KYWD MnBase_Keyword [", o);
    }

    /// <summary>The records are read for their links, and once more for a number that may be one. That they can't be read is said once.</summary>
    [Fact]
    public void A_part_that_cant_be_read_is_said_once()
    {
        using var g = new Game((m, g) => { m.Perks.AddNew("MN_Perk"); Lamp(m, 0x01000000 | g.Of["MnExtra"].Keyword.ID); });
        Twice(g.Mod, "PERK");
        var o = g.Find("--needs", "MnExtra.esm").Out;
        Assert.Single(o.Split('\n'), l => l.StartsWith("not checked: Mutagen can't read MnMod.esm to its end ("));
    }

    /// <summary>The notes have no count beside them, so --max doesn't cut them.</summary>
    [Fact]
    public void Max_leaves_the_notes_whole()
    {
        using var g = new Game((m, g) => Item(m, "MN_Own", g.Of["MnExtra"].Keyword, g.Of["MnLater"].Keyword), between: true);
        g.Write(Plugin.New("MnLast.esm", PluginStyle.Full, "test", "made-up master"), ["MnExtra.esm"], g.Dir);
        var mod = Plugin.New("MnMod.esm", PluginStyle.Full, "test", "made-up mod");
        Item(mod, "MN_Own", g.Of["MnExtra"].Keyword);
        g.Write(mod, ["MnExtra.esm", "MnLater.esm", "MnLast.esm"], g.Dir);
        var needs = JsonDocument.Parse(g.Find("--needs", "MnExtra.esm", "--json", "--max", "1").Out).RootElement.GetProperty("needs");
        Assert.Equal(2, needs.GetProperty("notes").GetArrayLength());
    }

    [Fact]
    public void A_damaged_record_type_stays_on_its_line() =>
        Assert.Equal(@"A\nBC [000800:MnMod.esm]", new MasterNeeds.Rec("A\nBC", FormKey.Factory("000800:MnMod.esm"), null).ToString());

    /// <summary>A cell with one object.</summary>
    static void Room(StarfieldMod m, FormKey item)
    {
        var cell = new Cell(m) { EditorID = "MN_Cell", Flags = Cell.Flag.IsInteriorCell, Temporary = [new PlacedObject(m) { Base = item.ToLink<IPlaceableObjectGetter>() }] };
        m.Cells.Add(new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }] });
    }

    /// <summary>Puts a copy of the only record of a type beside it.</summary>
    static void Twice(string path, string sig)
    {
        var b = File.ReadAllBytes(path).ToList();
        var item = Bytes.Items([.. b]).Single(i => i.Sig == sig);
        var copy = b.GetRange((int)item.Off, 24 + (int)Bytes.U32([.. b], item.Off + 4));
        b.InsertRange((int)item.Off, copy);
        var bytes = b.ToArray();
        foreach (var group in item.Parents) Bytes.SetU32(bytes, group + 4, Bytes.U32(bytes, group + 4) + (uint)copy.Count);
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>The second number of an owner is a global or a rank: which one isn't known when the master doesn't have the owner.</summary>
    [Fact]
    public void A_number_beside_a_link_that_may_be_one_is_listed_too()
    {
        using var g = new Game((m, g) => m.Containers.AddNew("MN_Box").Items = [new ContainerEntry
        {
            Item = new ContainerItem { Item = g.Of["MnBase"].Item.ToLink<IItemGetter>(), Count = 1 },
            Data = new ExtraData { Owner = new FactionOwner { Faction = new FormLink<IFactionGetter>(FormKey.Factory("0ABCDE:MnExtra.esm")), RequiredRank = 0x01000000 | (int)g.Of["MnExtra"].Keyword.ID } },
        }]);
        var o = g.Find("--needs", "MnExtra.esm").Out;
        Assert.Contains("COED, byte 4", o);
    }

    [Fact]
    public void A_group_under_one_of_its_records_is_said()
    {
        using var g = new Game((m, g) => Room(m, g.Of["MnBase"].Item));
        var b = File.ReadAllBytes(g.Mod);
        foreach (var i in Bytes.Items(b).Where(i => i.Sig == "GRUP" && Bytes.U32(b, i.Off + 12) is 6 or 9)) Bytes.SetU32(b, i.Off + 8, 0x01000000 | g.Of["MnExtra"].Cell.ID);
        File.WriteAllBytes(g.Mod, b);
        var (code, o, e) = g.Find("--needs", "MnExtra.esm");
        Assert.True(code == 2, o + e);   // Mutagen stops at such a group, so links may be missing
        Assert.Contains("not checked: Mutagen can't read MnMod.esm to its end (", o);
        Assert.Contains("other places (1):\n  a group of records is under CELL MnExtra_Cell [", o);
        Assert.False(g.Drop("MnExtra.esm").Dropped);
    }

    [Fact]
    public void Another_master_that_needs_it_through_a_third_one_is_said()
    {
        using var g = new Game((m, g) => Item(m, "MN_Own", g.Of["MnLater"].Keyword), between: true);
        Assert.Contains("note: MnLater.esm, another master, needs MnExtra.esm through MnBetween.esm, so MnExtra.esm has to be installed as long as MnLater.esm is a master", g.Find("--needs", "MnExtra.esm").Out);
    }

    [Fact]
    public void An_archive_of_two_plugins_is_refused()
    {
        using var g = new Game((m, g) => { });
        var zip = Path.Combine(g.Sub("zip"), "Two.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            foreach (var n in new[] { "MnMod.esm", "MnLater.esm" }) System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(z, Path.Combine(g.Dir, n), n);
        var (code, _, e) = ExeTests.RunSplit(["find", "--plugin", zip, "--needs", "MnExtra.esm", "--data", g.Dir]);
        Assert.Equal(2, code);
        Assert.Contains("--needs looks at one plugin, and the archive holds 2: ", e);
    }

    [Fact]
    public void Another_master_that_has_it_and_an_injected_record_are_said()
    {
        using var g = new Game((m, g) =>
        {
            Item(m, "MN_Own", g.Of["MnLater"].Keyword);
            m.MiscItems.Add(new MiscItem(FormKey.Factory("000FF0:MnExtra.esm"), StarfieldRelease.Starfield) { EditorID = "MN_Injected" });
        }, later: (m, g) => Item(m, "MnLater_Own", g.Of["MnExtra"].Keyword));
        var (code, o, _) = g.Find("--needs", "MnExtra.esm");
        Assert.Equal(0, code);
        Assert.Contains("MISC MN_Injected [000FF0:MnExtra.esm]", o);
        Assert.Contains("note: 1 of the overrides is of a record that MnExtra.esm doesn't have", o);
        Assert.Contains("note: MnLater.esm, another master, has MnExtra.esm as a master itself", o);
    }

    [Fact]
    public void A_record_only_the_header_lists_is_said()
    {
        using var g = new Game((m, g) => m.Keywords.Add(new Keyword(g.Of["MnExtra"].Keyword, StarfieldRelease.Starfield) { EditorID = "MnExtra_Keyword" }));
        // the second number is the override's, which is in the first part
        File.WriteAllBytes(g.Mod, Bytes.RewriteHeader(File.ReadAllBytes(g.Mod), f => f.Add(("ONAM", [.. BitConverter.GetBytes(0x01000000 | g.Of["MnExtra"].Item.ID), .. BitConverter.GetBytes(0x01000000 | g.Of["MnExtra"].Keyword.ID)]))));
        var (code, o, _) = g.Find("--needs", "MnExtra.esm");
        Assert.Equal(0, code);
        Assert.Contains("other places (1):\n  the header's list of changed records names MISC MnExtra_Item [", o);
        Assert.False(g.Drop("MnExtra.esm").Dropped);
    }

    [Theory]
    [InlineData("Nope.esm isn't a master of MnMod.esm; its masters: MnBase.esm, MnExtra.esm, MnLater.esm", "--needs", "Nope.esm")]
    [InlineData("and not with a record (MN_Own)", "MN_Own", "--needs", "MnExtra.esm")]
    [InlineData("and not with --full", "--needs", "MnExtra.esm", "--full")]
    [InlineData("and not with --type", "--needs", "MnExtra.esm", "--type", "MISC")]
    public void What_needs_cant_answer_is_refused(string say, params string[] args)
    {
        using var g = new Game((m, g) => Item(m, "MN_Own", g.Of["MnBase"].Keyword));
        var (code, o, e) = g.Find(args);
        Assert.Equal(2, code);
        Assert.Contains(say, o + e);
        Assert.Contains("RESULT: CANNOT CHECK (", o);
    }

    [Fact]
    public void Needs_goes_with_a_plugin()
    {
        var (code, o, e) = ExeTests.RunSplit(["find", "--needs", "MnExtra.esm"]);
        Assert.Equal(2, code);
        Assert.Contains("so it goes with --plugin", e);
        Assert.Contains("--needs without --plugin", o);
    }
}
