// sf-mod-check find --compare --every-field (FindPair.cs, 0.43.0). Made-up plugins only; each test runs the program.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class FindPairTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    const int Partial = SfModCheck.Conflict.FieldCompare.PartialFormFlag;

    /// <summary>FpBase.esm with what fill adds, and light plugins on it.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data;
        readonly List<string> order = ["*FpBase.esm"];

        public Game(Action<StarfieldMod> fill)
        {
            Data = Sub("Data");
            var b = Plugin.New("FpBase.esm", PluginStyle.Full, "test", "made-up base");
            fill(b);
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        public Game Mod(string name, Action<StarfieldMod, IStarfieldModGetter> change, PluginStyle style = PluginStyle.Light)
        {
            var m = Plugin.New(name, style, "test", "made-up mod");
            using var g = new GameData(Data);
            foreach (var o in order) g.Open(o[1..]);   // the masters are written in this order
            change(m, g.Open("FpBase.esm"));
            PluginWriter.Write(m, Data, g, NoGap);
            order.Add("*" + name);
            return this;
        }

        public (int Code, string Out, string Err) Find(params string[] args) => Run(Data, Dir, order, args);
    }

    static (int Code, string Out, string Err) Run(string data, string dir, IEnumerable<string> order, string[] args)
    {
        var txt = Path.Combine(dir, "Plugins.txt");
        File.WriteAllLines(txt, order);
        var (code, stdout, stderr) = ExeTests.RunSplit([.. new[] { "find" }, .. args, "--data", data, "--plugins", txt]);
        return (code, stdout.Replace("\r", ""), stderr.Replace("\r", ""));
    }

    static List<string> Lines(string stdout) => [.. stdout.Split('\n').Where(l => l.StartsWith("      ", StringComparison.Ordinal)).Select(l => l.Trim())];

    /// <summary>Two items: FP_One with keywords A, B, C and FP_Two with D, A, C; the name and the value differ, the weight doesn't.</summary>
    static void TwoItems(StarfieldMod m)
    {
        var k = new[] { "A", "B", "C", "D" }.ToDictionary(n => n, n => m.Keywords.AddNew("FP_" + n));
        MiscItem Item(string id, string name, int value, string keys)
        {
            var i = m.MiscItems.AddNew(id);
            (i.Name, i.Value, i.Weight) = (name, value, 2.5f);
            i.Keywords = [.. keys.Select(c => k[c.ToString()].ToLink<IKeywordGetter>())];
            return i;
        }
        Item("FP_One", "Coin", 5, "ABC");
        Item("FP_Two", "Coin 2", 7, "DAC");
    }

    [Fact]
    public void Each_value_that_differs_is_a_line_and_the_same_ones_are_named()
    {
        using var g = new Game(TwoItems);
        var (code, o, _) = g.Find("FP_One", "--compare", "FP_Two", "--every-field");
        Assert.Equal(0, code);
        Assert.Equal(["Name: \"Coin\" -> \"Coin 2\"", "Value: 5 -> 7", "Keywords[1]: only in the first: FP_B [000801:FpBase.esm]", "Keywords[0]: only in the second: FP_D [000803:FpBase.esm]"],
            Lines(o).OrderBy(l => l.StartsWith("Name") ? 0 : l.StartsWith("Value") ? 1 : 2));
        Assert.Matches(@"(?m)^    the same in both \(\d+\): .*\bWeight\b", o);
        Assert.Matches(@"RESULT: FOUND 1 record; FIELDS DIFFERENT: 4 differences in 3 fields, \d+ fields the same \(", o);
        Assert.DoesNotContain("EditorID:", o);
        // the other way round, and --max
        Assert.Contains("Value: 7 -> 5\n", g.Find("FP_Two", "--compare", "FP_One", "--every-field").Out);
        o = g.Find("FP_One", "--compare", "FP_Two", "--every-field", "--max", "1").Out;
        Assert.Contains("... and 3 more (--max 0 or --json lists them all)", o);
        Assert.Contains("4 differences in 3 fields", o);
    }

    [Fact]
    public void Full_shows_the_values_that_are_the_same_and_json_has_both_values()
    {
        using var g = new Game(TwoItems);
        Assert.Contains("\n      Weight: 2.5\n", g.Find("FP_One", "--compare", "FP_Two", "--every-field", "--full").Out);
        using var j = JsonDocument.Parse(g.Find("FP_One", "--compare", "FP_Two", "--every-field", "--full", "--json").Out);
        var c = j.RootElement.GetProperty("matches")[0].GetProperty("compare");
        Assert.False(c.GetProperty("equal").GetBoolean());
        Assert.True(c.GetProperty("complete").GetBoolean());
        var value = c.GetProperty("fields").GetProperty("differences").EnumerateArray().Single(d => d.GetProperty("field").GetString() == "Value");
        Assert.Equal(("Value", "5", "7"), (value.GetProperty("path").GetString(), value.GetProperty("first").GetString(), value.GetProperty("second").GetString()));
        Assert.Equal("2.5", c.GetProperty("fields").GetProperty("sameValues").GetProperty("Weight").ToString());
    }

    [Fact]
    public void Entries_are_matched_by_what_names_them()
    {
        static void List(StarfieldMod m, string id, params (string Key, short Level)[] entries)
        {
            var l = m.LeveledItems.AddNew(id);
            l.Entries = [.. entries.Select(e => new LeveledItemEntry { Count = 1, Level = e.Level, Reference = m.MiscItems.First(i => i.EditorID == "FP_" + e.Key).ToLink<IItemGetter>() })];
        }
        using var g = new Game(m =>
        {
            foreach (var n in "ABCD") m.MiscItems.AddNew("FP_" + n);
            List(m, "FP_Old", ("A", 1), ("B", 1), ("C", 1));
            List(m, "FP_New", ("D", 1), ("C", 1), ("A", 1), ("B", 9));
        });
        var (_, o, _) = g.Find("FP_Old", "--compare", "FP_New", "--every-field");
        var lines = Lines(o);
        Assert.Contains("Entries[1 -> 3].Level: 1 -> 9", lines);
        Assert.Contains("Entries: moved from [2] to [1]: FP_C [000802:FpBase.esm]", lines);
        Assert.Contains("Entries[0].Reference: only in the second: FP_D [000803:FpBase.esm]", lines);
        Assert.DoesNotContain(lines, l => l.Contains("FP_A "));
    }

    /// <summary>Two entries with one name: the one that is the same in both is matched with itself, whatever stands before it.</summary>
    [Fact]
    public void An_entry_that_is_the_same_is_matched_before_one_of_the_same_name()
    {
        static void List(StarfieldMod m, string id, params (MiscItem Item, short Level)[] entries) =>
            m.LeveledItems.AddNew(id).Entries = [.. entries.Select(e => new LeveledItemEntry { Count = 1, Level = e.Level, Reference = e.Item.ToLink<IItemGetter>() })];
        using var g = new Game(m =>
        {
            var (a, b) = (m.MiscItems.AddNew("FP_A"), m.MiscItems.AddNew("FP_B"));
            List(m, "FP_Old", (a, 1), (a, 9));
            List(m, "FP_New", (a, 9), (b, 1));
        });
        var lines = Lines(g.Find("FP_Old", "--compare", "FP_New", "--every-field").Out);
        Assert.Contains("Entries[0].Level: only in the first: 1", lines);
        Assert.Contains("Entries[1].Reference: only in the second: FP_B [000801:FpBase.esm]", lines);
        Assert.DoesNotContain(lines, l => l.Contains(" -> "));
    }

    /// <summary>A number in packed data means another record in each plugin: the same bytes aren't the same value.</summary>
    [Fact]
    public void The_same_packed_bytes_in_two_plugins_can_name_two_records()
    {
        static void Fill(StarfieldMod m, string n)
        {
            var key = m.Keywords.AddNew($"FP_Key{n}");
            m.LayeredMaterialSwaps.AddNew($"FP_Swap{n}").REFL = PackedBlock.Swap([key.FormKey.ID]);
        }
        using var g = new Game(m => Fill(m, "One"));
        var other = Plugin.New("FpOther.esm", PluginStyle.Full, "test", "made-up mod");
        Fill(other, "Two");
        using (var d = new GameData(g.Data)) PluginWriter.Write(other, g.Data, d, NoGap);
        var (_, o, _) = Run(g.Data, g.Dir, ["*FpBase.esm", "*FpOther.esm"], ["FP_SwapOne", "--compare", "FP_SwapTwo", "--every-field"]);
        Assert.Equal(["REFL.Keywords[0]: only in the first: FP_KeyOne [000800:FpBase.esm]", "REFL.Keywords[0]: only in the second: FP_KeyTwo [000800:FpOther.esm]"], Lines(o));
    }

    /// <summary>Packed data that is shown value by value isn't listed once more as the bytes in the files.</summary>
    [Fact]
    public void Opened_packed_data_is_listed_once()
    {
        using var g = new Game(m =>
        {
            m.LayeredMaterialSwaps.AddNew("FP_One").REFL = PackedBlock.Swap([], ("a.mat", 0, "b.mat"));
            m.LayeredMaterialSwaps.AddNew("FP_Two").REFL = PackedBlock.Swap([], ("a.mat", 0, "c.mat"));
        });
        var o = g.Find("FP_One", "--compare", "FP_Two", "--every-field").Out;
        Assert.Equal(["REFL.Entries[0].OverrideMaterialPath: \"b.mat\" -> \"c.mat\""], Lines(o));
    }

    /// <summary>A tab is printed as the two characters that the other text really has: the two differ, and no line can show how.</summary>
    [Fact]
    public void Two_texts_that_print_alike_are_not_the_same()
    {
        using var g = new Game(m => { m.Books.AddNew("FP_One").Description = "a\tb"; m.Books.AddNew("FP_Two").Description = "a\\tb"; });
        var o = g.Find("FP_One", "--compare", "FP_Two", "--every-field").Out;
        Assert.Equal(["Description: (differs in a part that isn't shown) -> (differs in a part that isn't shown)"], Lines(o));
        Assert.Contains("FIELDS DIFFERENT: 1 difference in 1 field", o);
    }

    /// <summary>In a list of plain numbers the place says what a number is, so nothing is moved.</summary>
    [Fact]
    public void Numbers_are_compared_by_their_place()
    {
        static void Track(StarfieldMod m, string id, params float[] points) => m.MusicTracks.AddNew(id).CuePoints = [.. points];
        using var g = new Game(m => { Track(m, "FP_One", 1, 2, 3); Track(m, "FP_Two", 2, 1, 3); });
        Assert.Equal(["CuePoints[0]: 1 -> 2", "CuePoints[1]: 2 -> 1"], Lines(g.Find("FP_One", "--compare", "FP_Two", "--every-field").Out));
    }

    /// <summary>The male and the female value of a field are no list in which an entry can move.</summary>
    [Fact]
    public void The_male_and_the_female_value_are_compared_by_their_place()
    {
        static void Rank(StarfieldMod m, string id, string male, string female) => m.Factions.AddNew(id).Ranks.Add(new Rank { Number = 1, Title = new GenderedItem<TranslatedString?>(male, female) });
        using var g = new Game(m => { Rank(m, "FP_One", "King", "Queen"); Rank(m, "FP_Two", "Queen", "King"); });
        Assert.Equal(["Ranks[0].Title[0]: \"King\" -> \"Queen\"", "Ranks[0].Title[1]: \"Queen\" -> \"King\""], Lines(g.Find("FP_One", "--compare", "FP_Two", "--every-field").Out));
        // one of the two only
        static void Addon(StarfieldMod m, string id, Model? male, Model? female) => m.ArmorAddons.AddNew(id).WorldModel = new GenderedItem<Model?>(male, female);
        using var one = new Game(m => { Addon(m, "FP_Him", new() { File = "a.nif" }, null); Addon(m, "FP_Her", null, new() { File = "a.nif" }); });
        var lines = Lines(one.Find("FP_Him", "--compare", "FP_Her", "--every-field").Out);
        Assert.Contains(lines, l => l.StartsWith("WorldModel[0].File: only in the first: ") || l.StartsWith("WorldModel[0].File.DataRelativePath: only in the first: "));
        Assert.All(lines, l => Assert.Matches(@"^WorldModel\[(0\]\..*: only in the first|1\]\..*: only in the second): ", l));
    }

    [Fact]
    public void Two_types_are_refused_and_the_advised_option_works()
    {
        using var g = new Game(m => { TwoItems(m); m.Books.AddNew("FP_Book").Keywords = [m.Keywords.First().ToLink<IKeywordGetter>()]; });
        var (code, o, _) = g.Find("FP_One", "--compare", "FP_Book", "--every-field");
        Assert.Equal(2, code);
        Assert.Contains("of type MISC and ", o);
        Assert.Contains("of type BOOK, and --every-field compares two records of one type; to compare one list of these two, such as Keywords, give --field Keywords in place of --every-field", o);
        Assert.Contains("FIELDS NOT COMPARED: ", o);
        Assert.Contains("LISTS DIFFERENT: ", g.Find("FP_One", "--compare", "FP_Book", "--field", "Keywords").Out);
    }

    [Theory]
    [InlineData("--every-field compares every field of two records: name the second one with --compare", "FP_One", "--every-field")]
    [InlineData("give one of them", "FP_One", "--compare", "FP_Two", "--every-field", "--field", "Keywords")]
    [InlineData("To compare every field of the two records, add --every-field.", "FP_One", "--compare", "FP_Two", "--full")]
    public void Options_that_dont_go_together_are_refused(string say, params string[] args)
    {
        using var g = new Game(TwoItems);
        var (code, o, e) = g.Find(args);
        Assert.Equal(2, code);
        Assert.Contains(say, e);
        Assert.Contains("RESULT: CANNOT CHECK (", o);
    }

    [Fact]
    public void A_plugins_copy_is_compared_with_the_winning_one()
    {
        using var g = new Game(TwoItems)
            .Mod("FpA.esm", (m, b) => m.MiscItems.GetOrAddAsOverride(b.MiscItems.First()).Value = 6)
            .Mod("FpB.esm", (m, b) => { var i = m.MiscItems.GetOrAddAsOverride(b.MiscItems.First()); (i.Value, i.EditorID) = (9, "FP_Uno"); });
        var (code, o, _) = g.Find("FP_Uno", "--compare", "FpA.esm", "--every-field");
        Assert.Equal(0, code);
        Assert.Equal(["EditorID: \"FP_One\" -> \"FP_Uno\"", "Value: 6 -> 9"], Lines(o));
        // the winning plugin's copy is the same record
        (code, o, _) = g.Find("FP_Uno", "--compare", "FpB.esm", "--every-field");
        Assert.Equal(0, code);
        Assert.Contains("FIELDS THE SAME: no difference found", o);
        Assert.Contains("FpB.esm has the winning copy, so the record was compared with itself; give the name of an earlier plugin that has the record to see what changed: FpBase.esm, FpA.esm", o);
        // one that isn't there
        (code, o, _) = g.Find("FP_Uno", "--compare", "Nope.esm", "--every-field");
        Assert.Equal(2, code);
        Assert.Contains("Nope.esm isn't in this load order", o);
        Assert.Contains("--compare FpBase.esm --every-field)", o);
    }

    [Fact]
    public void A_partial_forms_fields_come_from_the_earlier_copy()
    {
        using var g = new Game(TwoItems).Mod("FpA.esm", (m, b) =>
            m.MiscItems.Add(new MiscItem(b.MiscItems.First().FormKey, StarfieldRelease.Starfield) { EditorID = "FP_One", Value = 8, MajorRecordFlagsRaw = Partial }));
        var (code, o, _) = g.Find("FP_One", "--compare", "FP_Two", "--every-field");
        Assert.Contains("a partial form; the fields it leaves out are from FpBase.esm", o);
        Assert.Contains("Name: \"Coin\" -> ", o);   // the earlier copy's name
        Assert.Contains("Weight: 0 -> ", o);   // the form's own: it is stored in one field of the file with the value
        Assert.Equal(0, code);
    }

    [Fact]
    public void A_deleted_copy_isnt_compared()
    {
        using var g = new Game(TwoItems).Mod("FpA.esm", (m, b) => m.MiscItems.GetOrAddAsOverride(b.MiscItems.First()).IsDeleted = true);
        var (code, o, _) = g.Find("000804:FpBase.esm", "--compare", "FP_Two", "--every-field");
        Assert.Equal(2, code);
        Assert.Contains("is marked deleted in FpA.esm", o);
    }

    [Fact]
    public void A_text_that_isnt_in_the_string_files_is_never_the_same()
    {
        using var g = new Game(m =>
        {
            m.ModHeader.Flags |= StarfieldModHeader.HeaderFlag.Localized;
            foreach (var (id, text) in new[] { ("FP_Go", "Go"), ("FP_Stay", "Stay") }) m.Quests.AddNew(id).Objectives.Add(new QuestObjective { Index = 10, DisplayText = Localized.Text(text) });
        }).Mod("FpOwn.esm", (m, _) => { m.Quests.AddNew("FP_Plain").Objectives.Add(new QuestObjective { Index = 10, DisplayText = "Plain" }); m.Quests.AddNew("FP_Empty"); m.Quests.AddNew("FP_Short").Objectives.Add(new QuestObjective { Index = 10 }); });
        Assert.Equal(["Objectives[0].DisplayText: only in the second: \"Plain\""], Lines(g.Find("FP_Short", "--compare", "FP_Plain", "--every-field").Out));
        var found = g.Find("FP_Go", "--compare", "FP_Stay", "--every-field").Out;
        Assert.Contains("Objectives[0].DisplayText: \"Go\" -> \"Stay\"", found);
        Assert.Contains("note: the topics, branches and scenes in the two are records of their own and aren't compared here", found);
        foreach (var f in Directory.GetFiles(g.Data, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".esm"))) File.Delete(f);
        var (code, o, _) = g.Find("FP_Go", "--compare", "FP_Stay", "--every-field");
        Assert.Equal(2, code);
        Assert.Contains("not checked: Objectives[0].DisplayText of the first: (a text that isn't in the plugin's string files)", o);
        Assert.DoesNotMatch(@"the same in both .*\bObjectives\b", o);
        Assert.Contains("FIELDS NOT COMPARED IN FULL: no difference found", o);
        Assert.Contains("DisplayText: (a text that isn't in the plugin's string files)", g.Find("FP_Go", "--full").Out);
        // nor is it a difference from a text that is there, or from a record without one
        Assert.DoesNotContain(Lines(g.Find("FP_Go", "--compare", "FP_Plain", "--every-field").Out), l => l.Contains("DisplayText"));
        Assert.DoesNotContain(Lines(g.Find("FP_Go", "--compare", "FP_Empty", "--every-field").Out), l => l.Contains("DisplayText"));
    }

    [Fact]
    public void A_packages_data_has_its_values()
    {
        static void Pack(StarfieldMod m, string id, bool on)
        {
            var p = m.Packages.AddNew(id);
            p.Data.Add(3, new PackageDataBool { Data = on });
            p.Data.Add(5, new PackageDataFloat { Data = 1.5f });
        }
        using var g = new Game(m => { Pack(m, "FP_On", true); Pack(m, "FP_Off", false); });
        Assert.Equal(["Data[0].Value.Data: True -> False"], Lines(g.Find("FP_On", "--compare", "FP_Off", "--every-field").Out));
        Assert.Contains("      [1]:\n        Key: 5\n        Type: \"PackageDataFloat\"\n        Value:\n          Data: 1.5\n", g.Find("FP_On", "--full").Out);
    }

    [Fact]
    public void Two_numbers_that_are_nearly_equal_differ()
    {
        static void Recipe(StarfieldMod m, string id, float value) =>
            m.ConstructibleObjects.AddNew(id).Conditions.Add(new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = value, Data = new GetRandomPercentConditionData() });
        using var g = new Game(m => { Recipe(m, "FP_One", 0); Recipe(m, "FP_Near", 1e-10f); });
        var (_, o, _) = g.Find("FP_One", "--compare", "FP_Near", "--every-field");
        Assert.Equal(["Conditions[0]: GetRandomPercent() == 0 (run on Subject) -> GetRandomPercent() == 1E-10 (run on Subject)"], Lines(o));
        Assert.Contains("FIELDS DIFFERENT: 1 difference in 1 field", o);
    }

    /// <summary>Mutagen's own compare of an entry with a key takes two nearly equal numbers for one.</summary>
    [Fact]
    public void Nearly_equal_numbers_differ_in_a_package_too()
    {
        static void Pack(StarfieldMod m, string id, float value) => m.Packages.AddNew(id).Data.Add(3, new PackageDataFloat { Data = value });
        using var g = new Game(m => { Pack(m, "FP_One", 0); Pack(m, "FP_Near", 1e-10f); });
        Assert.Contains("FIELDS DIFFERENT: 1 difference in 1 field", g.Find("FP_One", "--compare", "FP_Near", "--every-field").Out);
    }

    /// <summary>The Creation Kit leaves junk in three bytes of a cell's grid, which Mutagen reads as flags.</summary>
    [Fact]
    public void Junk_in_a_cells_grid_is_no_difference()
    {
        using var g = new Game(m =>
        {
            var w = m.Worldspaces.AddNew("FP_World");
            Cell At(string id, int junk) => new(m) { EditorID = id, Grid = new CellGrid { Point = new P2Int(1, 2), Flags = (CellGrid.Flag)junk } };
            w.SubCells.Add(new WorldspaceBlock { Items = [new WorldspaceSubBlock { Items = [At("FP_Clean", 0), At("FP_Junk", 0x56849800)] }] });
        });
        var (code, o, _) = g.Find("FP_Clean", "--compare", "FP_Junk", "--every-field");
        Assert.Equal(0, code);
        Assert.Contains("FIELDS THE SAME: no difference found", o);
        Assert.Contains("Grid", o);
    }

    /// <summary>Two plugins can write one master's name in two ways, and a record can store a link to nothing where another stores none.</summary>
    [Fact]
    public void What_is_only_written_in_another_way_is_no_difference()
    {
        using var g = new Game(TwoItems).Mod("FpA.esm", (m, b) => { m.Books.AddNew("FP_BookA").Keywords = [b.Keywords.First().ToLink<IKeywordGetter>()]; One(m, b, "FP_WeaponA"); })
            .Mod("FpB.esm", (m, b) => { One(m, b, "FP_WeaponB"); m.Books.AddNew("FP_BookB").Keywords = [b.Keywords.First().ToLink<IKeywordGetter>()]; m.Books.AddNew("FP_BookC").Keywords = [b.Keywords.Last().ToLink<IKeywordGetter>(), b.Keywords.First().ToLink<IKeywordGetter>()]; });
        var path = Path.Combine(g.Data, "FpB.esm");
        var bytes = File.ReadAllBytes(path);
        "fpbase.esm"u8.CopyTo(bytes.AsSpan(bytes.AsSpan().IndexOf("FpBase.esm"u8)));
        File.WriteAllBytes(path, bytes);
        var (code, o, err) = g.Find("FP_BookA", "--compare", "FP_BookB", "--every-field");
        Assert.True(code == 0, o + err);
        Assert.Contains("FIELDS THE SAME: no difference found", o);
        Assert.DoesNotContain("note: ", o);
        Assert.Equal("Keywords[0]: only in the second: FP_D [000803:fpbase.esm]", string.Join(" | ", Lines(g.Find("FP_BookA", "--compare", "FP_BookC", "--every-field").Out)));
        o = g.Find("FP_WeaponA", "--compare", "FP_WeaponB", "--every-field").Out;
        Assert.Contains("FIELDS THE SAME: no difference found", o);
        Assert.DoesNotContain("note: ", o);

        static void One(StarfieldMod m, IStarfieldModGetter b, string id) => m.Weapons.AddNew(id).EquipmentType.SetTo(new FormKey(b.ModKey, 0xFFF));   // a record that isn't there, so each plugin's own spelling shows

        static void Case(StarfieldMod m, string id, bool swap)
        {
            var model = new FirstPersonModel { LightLayer = 1 };
            if (swap) model.MaterialSwap.SetTo(FormKey.Null);
            m.Weapons.AddNew(id).FirstPersonModel = model;
        }
        using var n = new Game(m => { Case(m, "FP_One", false); Case(m, "FP_Two", true); });
        o = n.Find("FP_One", "--compare", "FP_Two", "--every-field").Out;
        Assert.True(o.Contains("FIELDS THE SAME: no difference found"), o);
        Assert.Contains("note: counted as the same, because the game takes both for one value: FirstPersonModel (stored in two ways that show alike)", o);
    }

    /// <summary>The game's own plugins store "no text" as string number 0, and a plugin without string files as an empty text.</summary>
    [Fact]
    public void An_empty_text_beside_none_is_no_difference()
    {
        using var g = new Game(m => { m.UsingLocalization = true; m.MiscItems.AddNew("FP_Rock").Name = Localized.Text("Rock"); })
            .Mod("FpMod.esm", (m, b) => m.MiscItems.GetOrAddAsOverride(b.MiscItems.First()).Name = "");
        var path = Path.Combine(g.Data, "FpBase.esm");
        var bytes = File.ReadAllBytes(path);
        bytes.AsSpan(bytes.AsSpan().IndexOf("FULL"u8) + 6, 4).Clear();
        File.WriteAllBytes(path, bytes);
        var (code, o, err) = g.Find("FP_Rock", "--compare", "FpBase.esm", "--every-field");
        Assert.True(code == 0, o + err);
        Assert.Contains("FIELDS THE SAME: no difference found", o);
    }

    /// <summary>A plugin without string files replaces a name in every language: no value that the game takes for the same.</summary>
    [Theory]
    [InlineData("Rock", 1)]
    [InlineData("", 0)]
    public void A_text_without_its_translations_is_a_difference(string text, int differences)
    {
        using var g = new Game(m => { m.UsingLocalization = true; m.MiscItems.AddNew("FP_Rock").Name = Localized.Text(text); })
            .Mod("FpMod.esm", (m, b) => m.MiscItems.GetOrAddAsOverride(b.MiscItems.First()).Name = text);
        var (code, o, err) = g.Find("FP_Rock", "--compare", "FpBase.esm", "--every-field");
        Assert.True(code == 0, o + err);
        Assert.Equal(differences == 0 ? [] : ["Name: \"Rock\" (localized) -> \"Rock\" (one text for every language)"], Lines(o));
        if (differences > 0) Assert.DoesNotContain("takes both for one value", o);
        Assert.Contains(differences == 0 ? "FIELDS THE SAME: " : "FIELDS DIFFERENT: 1 difference in 1 field", o);
    }

    /// <summary>A rank gains a condition in front of its texts' difference: the lines of --versions for lost translations are all there, each with its text.</summary>
    [Fact]
    public void Lost_translations_are_listed_beside_other_differences_of_the_field()
    {
        static Activity Goal(string n, Func<string, TranslatedString> text) => new() { ATAN = n, Name = text("Goal " + n), Description = text("Do " + n), Configuration = "{}" };
        static List<PerkRank> Ranks(Func<string, TranslatedString> text, float value) =>
        [
            new() { Description = text("First rank"), Activities = [Goal("A", text), Goal("B", text)] },
            new() { Description = text("Second rank"), Activities = [Goal("C", text)], Conditions = [new ConditionFloat { ComparisonValue = value, Data = new GetDeadConditionData() }] },
        ];
        using var g = new Game(m => { m.UsingLocalization = true; var p = m.Perks.AddNew("FP_Perk"); p.Name = Localized.Text("Perk"); p.Ranks.SetTo(Ranks(Localized.Text, 1)); })
            .Mod("FpMod.esm", (m, b) => { var p = m.Perks.GetOrAddAsOverride(b.Perks.First()); p.Name = "Perk"; p.Ranks.SetTo(Ranks(t => t, 2)); });
        static List<string> Quoted(IEnumerable<string> lines) => [.. lines.Select(l => System.Text.RegularExpressions.Regex.Match(l, "\"[^\"]*\"").Value).Order()];
        var versions = Quoted(g.Find("FP_Perk", "--versions").Out.Split('\n').Where(l => l.Contains("same English text, translations dropped")));
        var lines = Lines(g.Find("FP_Perk", "--compare", "FpBase.esm", "--every-field").Out);
        Assert.Equal(9, versions.Count);
        Assert.Equal(versions, Quoted(lines.Where(l => l.EndsWith(" (one text for every language)"))));
        Assert.Contains("Ranks[1].Activities[0].Name: \"Goal C\" (localized) -> \"Goal C\" (one text for every language)", lines);
        Assert.Contains(lines, l => l.StartsWith("Ranks[1].Conditions[0]: "));
        Assert.Equal(10, lines.Count);
    }

    /// <summary>A share is shown with the decimals that tell it from the other, also in find --every-field --full.</summary>
    [Fact]
    public void Two_shares_in_one_percent_are_shown_apart()
    {
        using var g = new Game(m =>
        {
            m.Grasses.AddNew("FP_One").DirtinessMin = new Percent(32 / 255.0);
            m.Grasses.AddNew("FP_Two").DirtinessMin = new Percent(33 / 255.0);
            CombatStyle Style(string id, double a, double b) { var s = m.CombatStyles.AddNew(id); (s.OffensiveMult, s.DefensiveMult) = (new Percent(a), new Percent(b)); return s; }
            Style("FP_Hit", 0.505, 0.25);
            Style("FP_Run", 0.5, 0.25);
            Style("FP_Near", 0.50500001, 0.25);
        });
        Assert.Equal(["DirtinessMin: 12.549% -> 12.9412%"], Lines(g.Find("FP_One", "--compare", "FP_Two", "--every-field").Out));
        var o = g.Find("FP_Hit", "--compare", "FP_Run", "--every-field", "--full").Out;
        Assert.Contains("OffensiveMult: 50.5% -> 50%", Lines(o));
        Assert.Contains("DefensiveMult: 25%\n", o);
        // with four decimals these two would look alike
        var near = Assert.Single(Lines(g.Find("FP_Hit", "--compare", "FP_Near", "--every-field").Out));
        Assert.Matches(@"^OffensiveMult: 50\.49999\d+% -> 50\.50000\d+%$", near);
        // find --full goes on giving a whole percentage
        Assert.DoesNotContain("50.5", g.Find("FP_Hit", "--full").Out);
    }

    /// <summary>What a condition's one line doesn't show is listed beside another difference of the field.</summary>
    [Fact]
    public void A_part_that_isnt_shown_is_listed_beside_another_difference()
    {
        static void Recipe(StarfieldMod m, string id, float value, int junk) => m.ConstructibleObjects.AddNew(id).Conditions.AddRange(
            [new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData { Unknown3 = junk } }, new ConditionFloat { ComparisonValue = value, Data = new GetDeadConditionData() },
             new ConditionFloat { ComparisonValue = 3, Unknown1 = (byte[])[(byte)junk, 0, 0], Data = new GetDeadConditionData() }]);
        static void List(StarfieldMod m, string id, short level, byte junk) => m.LeveledItems.AddNew(id).Entries = [new LeveledItemEntry { Level = level, Count = 1, Unused = junk, Reference = m.MiscItems.First().ToLink<IItemGetter>() }];
        using var g = new Game(m =>
        {
            Recipe(m, "FP_One", 1, 0);
            Recipe(m, "FP_Two", 2, 77);
            m.MiscItems.AddNew("FP_Item");
            List(m, "FP_ListOne", 1, 0);
            List(m, "FP_ListTwo", 2, 77);
            List(m, "FP_ListJunk", 1, 77);
        });
        var o = g.Find("FP_One", "--compare", "FP_Two", "--every-field").Out;
        var lines = Lines(o);
        Assert.Equal(2, lines.Count);
        Assert.Contains("Conditions[0].Data.Unknown3: 0 -> 77", lines);
        Assert.Contains(lines, l => l.StartsWith("Conditions[1]: "));
        // padding beside a real difference is only counted, and alone it is a difference
        const string note = ": also differs in 1 place only in padding";
        Assert.Contains("note: Conditions" + note, o);
        o = g.Find("FP_ListOne", "--compare", "FP_ListTwo", "--every-field").Out;
        Assert.Equal(["Entries[0].Level: 1 -> 2"], Lines(o));
        Assert.Contains("note: Entries" + note, o);
        o = g.Find("FP_ListOne", "--compare", "FP_ListJunk", "--every-field").Out;
        Assert.Contains("only padding differs", Assert.Single(Lines(o)));
        Assert.DoesNotContain(note, o);
    }

    /// <summary>The words that say why two values look the same stay whole behind a value that is cut short (seen on a long list of effects).</summary>
    [Fact]
    public void Only_padding_differs_is_said_behind_a_long_value()
    {
        static void List(StarfieldMod m, string id, byte junk) => m.LeveledItems.AddNew(id).Entries =
            [.. Enumerable.Range(1, 30).Select(i => new LeveledItemEntry { Level = (short)i, Count = 1, Unused = i == 1 ? junk : (byte)0, Reference = m.MiscItems.First().ToLink<IItemGetter>() })];
        using var g = new Game(m =>
        {
            m.MiscItems.AddNew("FP_Item");
            List(m, "FP_One", 0);
            List(m, "FP_Two", 77);
        });
        var line = Assert.Single(Lines(g.Find("FP_One", "--compare", "FP_Two", "--every-field").Out));
        Assert.Matches(@"^Entries: .* more characters\) -> .* more characters\).*\(only padding differs: ", line);
    }

    sealed class Damaged { public int Part => throw new InvalidOperationException("damaged"); }
    sealed class DamagedWorld(FormKey key) : Worldspace(key, StarfieldRelease.Starfield)
    {
        public new Noggog.MemorySlice<byte>? OffsetData => throw new InvalidOperationException("damaged");
    }

    /// <summary>A value that can't be read is one line among what wasn't checked, and everything else is compared.</summary>
    [Fact]
    public void A_value_that_cant_be_read_is_not_checked_and_the_rest_is_compared()
    {
        using var g = new Game(m => { m.MiscItems.AddNew("FP_One").Value = 1; m.MiscItems.AddNew("FP_Two").Value = 2; });
        var txt = Path.Combine(g.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*FpBase.esm"]);
        var lo = LoadOrderSetup.Build(g.Data, txt);
        var plugin = Assert.Single(lo.Plugins);
        using var mod = plugin.Mod;
        var ids = new[] { (IStarfieldModGetter)mod }.ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>();
        FieldPairs Pair(IMajorRecordGetter a, IMajorRecordGetter b, params TreeNode[] tree)
        {
            ListSide Side(IMajorRecordGetter r) => new(r.FormKey, [(plugin, r)], [plugin], ids);
            return FindPair.Run(Side(a), Side(b), lo, m => m.Tree = [.. tree.Select(n => new TreeNode { Name = n.Name, Text = n.Text, Value = n.Name == "Weight" ? new Damaged() : ((IMiscItemGetter)m.Winner.Rec).Value }),]);
        }
        var items = mod.MiscItems.ToList();
        var r = Pair(items[0], items[1], new TreeNode { Name = "Weight", Text = "1" }, new TreeNode { Name = "Value", Text = "5" });
        Assert.Equal("Weight couldn't be compared (InvalidOperationException)", Assert.Single(r.NotChecked));
        Assert.Null(r.Problem);
        Assert.Contains(r.Differ, f => f.Name == "Value");

        r = Pair(new DamagedWorld(new FormKey(mod.ModKey, 0x900)), new DamagedWorld(new FormKey(mod.ModKey, 0x901)));
        Assert.Equal("OffsetData couldn't be read (InvalidOperationException)", Assert.Single(r.NotChecked, n => n.StartsWith("OffsetData")));
        Assert.Empty(r.LeftOut);
    }

    /// <summary>A number in a field that Mutagen gives as a number names another record in each plugin, and the field differs elsewhere too.</summary>
    [Fact]
    public void A_number_that_names_two_records_is_listed_beside_another_difference()
    {
        static void Fill(StarfieldMod m, string n, uint health)
        {
            var key = m.Keywords.AddNew("FP_Key" + n);
            m.MiscItems.AddNew("FP_Item" + n).Destructible = new Destructible { Data = new DestructableData { Health = (int)health }, DSDL = (byte[])BitConverter.GetBytes(key.FormKey.ID) };
        }
        using var g = new Game(m => Fill(m, "One", 5));
        var other = Plugin.New("FpOther.esm", PluginStyle.Full, "test", "made-up mod");
        Fill(other, "Two", 6);
        using (var d = new GameData(g.Data)) PluginWriter.Write(other, g.Data, d, NoGap);
        var (_, o, _) = Run(g.Data, g.Dir, ["*FpBase.esm", "*FpOther.esm"], ["FP_ItemOne", "--compare", "FP_ItemTwo", "--every-field"]);
        Assert.Contains("Destructible.Data.Health: 5 -> 6", Lines(o));
        Assert.Contains(Lines(o), l => l.StartsWith("Destructible.DSDL: 000800:FpBase.esm") && l.Contains(" -> 000800:FpOther.esm"));
    }

    /// <summary>The note on values cut short is about the lines of this report.</summary>
    [Fact]
    public void Nothing_is_said_to_be_cut_when_no_line_is()
    {
        using var g = new Game(m =>
        {
            foreach (var (id, text) in new[] { ("FP_One", 'x'), ("FP_Two", 'x'), ("FP_Three", 'y') })
            {
                var p = m.Perks.AddNew(id);
                p.Name = id;
                p.Ranks.Add(new PerkRank { Description = new string(text, 3000) });
            }
        });
        Assert.DoesNotContain("cut short", g.Find("FP_One", "--compare", "FP_Two", "--every-field").Out);
        Assert.Contains("cut short", g.Find("FP_One", "--compare", "FP_Three", "--every-field").Out);
    }

    [Fact]
    public void Two_kinds_of_number_are_never_the_same()
    {
        using var g = new Game(m =>
        {
            m.GameSettings.Add(new GameSettingInt(m, "iFpOne") { Data = 1 });
            m.GameSettings.Add(new GameSettingFloat(m, "fFpOne") { Data = 1 });
            m.GameSettings.Add(new GameSettingUInt(m, "uFpOne") { Data = 1 });
            m.GameSettings.Add(new GameSettingBool(m, "bFpOne") { Data = true });
            m.GameSettings.Add(new GameSettingString(m, "sFpOne") { Data = "1" });
            m.ObjectModifications.Add(new WeaponModification(m) { EditorID = "FP_Weapon", Properties = [new ObjectModIntProperty<Weapon.Property> { Property = Weapon.Property.ModCount, Value = 1 }] });
            m.ObjectModifications.Add(new ArmorModification(m) { EditorID = "FP_Armor", Properties = [new ObjectModIntProperty<Armor.Property> { Property = Armor.Property.ModCount, Value = 1 }] });
        });
        string One(string a, string b) => Assert.Single(Lines(g.Find(a, "--compare", b, "--every-field").Out));
        Assert.Equal("Data: 1 (a whole number) -> 1 (a decimal number)", One("iFpOne", "fFpOne"));
        Assert.Equal("Data: 1 (a whole number without a sign) -> 1 (a whole number)", One("uFpOne", "iFpOne"));
        Assert.Equal("Data: True (true or false) -> \"1\" (a text)", One("bFpOne", "sFpOne"));
        // two lists whose values look alike, of a weapon's and of an armor's properties
        Assert.Contains("Properties: IReadOnlyList of IAObjectModPropertyGetter of Weapon.Property -> IReadOnlyList of IAObjectModPropertyGetter of Armor.Property", Lines(g.Find("FP_Weapon", "--compare", "FP_Armor", "--every-field").Out));
    }

    /// <summary>What the Creation Kit makes anew in a worldspace isn't compared, and the report says so where there is some.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_worldspaces_left_out_fields_are_named(bool there)
    {
        using var g = new Game(m => m.Worldspaces.AddNew("FP_World"))
            .Mod("FpMod.esm", (m, b) => { var w = m.Worldspaces.AddNew("FP_Other"); if (there) { w.OffsetData = (byte[])[1, 2, 3, 4]; w.CellSizeData = (byte[])[4, 3, 2, 1]; } });
        var (code, o, _) = g.Find("FP_World", "--compare", "FP_Other", "--every-field");
        Assert.Equal(0, code);
        Assert.Equal(there, o.Contains("note: left out: OffsetData, CellSizeData, which the Creation Kit makes anew"));
        Assert.Equal(there, o.Contains("FIELDS THE SAME: no difference found") && o.Contains(" the same; 2 fields left out ("));
        Assert.Contains("FIELDS THE SAME: ", o);
        Assert.Contains(there ? "\"leftOut\": [\n" : "\"leftOut\": []", g.Find("FP_World", "--compare", "FP_Other", "--every-field", "--json").Out);
    }

    /// <summary>A material type's name is a plain text: the heading shows it, as it does a translated one.</summary>
    [Fact]
    public void A_name_that_is_a_plain_text_is_shown()
    {
        using var g = new Game(m => { m.MaterialTypes.AddNew("FP_One").Name = "FP Stone"; m.MaterialTypes.AddNew("FP_Two").Name = "FP Sand"; });
        Assert.Contains("FP_One [000800:FpBase.esm] MATT \"FP Stone\"", g.Find("FP_One", "--full").Out);
        Assert.Contains("\"name\": \"FP Sand\"", g.Find("FP_Two", "--full", "--json").Out);
        Assert.Contains("Name: \"FP Stone\" -> \"FP Sand\"", string.Join("\n", Lines(g.Find("FP_One", "--compare", "FP_Two", "--every-field").Out)));
    }

    /// <summary>A perk's activity names a record by its number, which is another one in a plugin with other masters.</summary>
    [Fact]
    public void One_record_with_two_numbers_is_the_same_and_a_note_says_so()
    {
        static Perk Perk(StarfieldMod m, Perk p, uint number)
        {
            p.Ranks.SetTo([new PerkRank { Activities = [new Activity { Configuration = $"{{\"Stream\":[\"{number}\"],\"Goal\":5}}" }] }]);
            return p;
        }
        FormKey perk = default, item = default;
        using var g = new Game(TwoItems)
            .Mod("FpOwn.esm", (m, _) => { item = m.MiscItems.AddNew("FP_Own").FormKey; perk = Perk(m, m.Perks.AddNew("FP_Perk"), item.ID).FormKey; }, PluginStyle.Full)
            .Mod("FpPatch.esm", (m, b) =>
            {
                m.Books.AddNew("FP_Book").Keywords = [b.Keywords.First().ToLink<IKeywordGetter>()];   // keeps FpBase.esm the first master
                m.Perks.Add(Perk(m, new Perk(perk, StarfieldRelease.Starfield) { EditorID = "FP_Perk" }, 0x01000000 | item.ID));
            });
        var (code, o, _) = g.Find("FP_Perk", "--compare", "FpOwn.esm", "--every-field");
        Assert.Equal(0, code);
        Assert.True(o.Contains("FIELDS THE SAME: no difference found"), o);
        Assert.Contains("note: counted as the same, because the game takes both for one value: Ranks (", o);
    }

    /// <summary>A field Mutagen doesn't know (a spell's MDOB) is in neither record's tree.</summary>
    [Fact]
    public void A_field_only_the_plugin_file_shows_is_compared()
    {
        using var game = new PatchLinksTests.Game();
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<Spell>("B_Spell"); }, null, ("B_Spell", "MDOB", own => BitConverter.GetBytes(own | 0x801)));
        var (code, o, _) = Run(game.Data, game.Dir, ["*Base.esm", "*Early.esm"], ["B_Spell", "--compare", "Base.esm", "--every-field"]);
        Assert.Equal(0, code);
        Assert.Equal(["MDOB: only in the second: 01080001"], Lines(o));
        // a partial form leaves most fields out, so nothing says what its copy of such a field is for
        using var part = new PatchLinksTests.Game();
        part.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<Spell>("B_Spell").MajorRecordFlagsRaw |= Partial; }, null, ("B_Spell", "MDOB", own => BitConverter.GetBytes(own | 0x801)));
        (code, o, _) = Run(part.Data, part.Dir, ["*Base.esm", "*Early.esm"], ["B_Spell", "--compare", "Base.esm", "--every-field"]);
        Assert.Equal(2, code);
        Assert.Contains("not checked: the partial form in Early.esm holds MDOB, which Mutagen doesn't know in full, so that part wasn't compared", o);
    }

    /// <summary>One number in two plugins is two records, where nothing says that it is a link.</summary>
    [Fact]
    public void Bytes_that_can_name_another_record_are_said()
    {
        static void Lamp(StarfieldMod m, string id, uint number) =>
            m.MiscItems.AddNew(id).Components.Add(new LightAttachmentFormComponent { REFL = new byte[] { 66 }.Concat(BitConverter.GetBytes(number)).ToArray() });
        const string note = "Components: counted as the same, but it holds data that is only known as bytes or as a number; if a link is in it, it can name another record in the other plugin";
        using var g = new Game(m => { Lamp(m, "FP_Lamp", 0x800); Lamp(m, "FP_Fine", 0xFF0); })
            .Mod("FpFull.esm", (m, _) => { Lamp(m, "FP_Lamp2", 0x800); Lamp(m, "FP_Fine2", 0xFF0); }, PluginStyle.Full);
        var o = g.Find("FP_Lamp", "--compare", "FP_Lamp2", "--every-field").Out;
        Assert.Contains("FIELDS THE SAME", o);
        Assert.Contains(note, o);
        Assert.DoesNotContain("note: ", g.Find("FP_Fine", "--compare", "FP_Fine2", "--every-field").Out);   // no record has that number
    }
}
