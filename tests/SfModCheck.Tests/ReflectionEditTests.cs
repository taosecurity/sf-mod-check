// Changes inside a block of packed data (0.42.0, ReflectionEdit).
using Xunit;
using static SfModCheck.Tests.PackedBlock;

namespace SfModCheck.Tests;

public class ReflectionEditTests
{
    const string NoRecord = "NoSuchRecord";

    static List<(string, int?, string?, string?)> Path(string path) =>
        [.. path == "" ? [] : FieldPath.Read(path, out _)!.Select(p => (p.Name, p.Last ? -1 : p.Index, p.MemberShown, p.Value))];

    static uint? Link(string name) => name == NoRecord ? null : name == "MyRecord" ? 0x01000802u : Convert.ToUInt32(name, 16);

    internal static (byte[]? Block, string Old, string New, string? Refusal) Do(byte[] block, ReflectionWish wish, string path, string? value = null, PackedSources.Of? from = null) =>
        ReflectionEdit.Apply(block, Path(path), wish, value, Link, n => $"[{n:X}]", from);

    /// <summary>The block after a change that must work; said: "old -> new".</summary>
    static byte[] Make(byte[] block, ReflectionWish wish, string path, string? value, string? said = null, PackedSources.Of? from = null)
    {
        var (now, old, new_, refusal) = Do(block, wish, path, value, from);
        Assert.True(now != null, $"{path}: {refusal}");
        if (said != null) Assert.Equal(said, $"{old} -> {new_}");
        return now;
    }

    static void Refuses(byte[] block, ReflectionWish wish, string path, string? value, string why, PackedSources.Of? from = null)
    {
        var (now, _, _, refusal) = Do(block, wish, path, value, from);
        Assert.Null(now);
        Assert.Contains(why, refusal);
    }

    static readonly (string, uint, string)[] Two = [("a.mat", 0, "b.mat"), ("c.mat", 0x801, "d.mat")];

    [Fact]
    public void An_empty_row_cant_have_a_named_value()
    {
        var b = new PackedBlock();
        b.Class("Test::Loudness", 0, ("Rows", List, 16)).Class("Test::Level", 0, ("Mode", Text, 1)).Chunk("OBJT", b.Name("Test::Loudness")).Chunk("LIST", b.Name("Test::Level"), 1u, "Loud");
        var block = b.Done();
        Refuses(block, ReflectionWish.AddRow, "Rows", null, "an empty row can't be added to Rows, because its Mode, a named value, can't be empty: add a copy of a row instead, such as Rows=[0]");
        Make(block, ReflectionWish.AddRow, "Rows", "[0]");
    }

    [Fact]
    public void An_empty_row_in_a_map_cant_have_a_named_value_and_no_copy_is_named()
    {
        byte[] Named(string key)
        {
            var b = new PackedBlock();
            b.Class("Test::Loudness", 0, ("Rows", Map, 32)).Class("Test::Level", 0, ("Mode", Text, 1));
            return b.Chunk("OBJT", b.Name("Test::Loudness")).Chunk("MAPC", Text, b.Name("Test::Level"), 1u, key, "Loud").Done();
        }
        foreach (var row in new[] { null, "[0]" })
            Refuses(Named("a"), ReflectionWish.AddRow, "Rows", row, "an empty row can't be added to Rows, because its Mode, a named value, can't be empty, and a copy can't either, because each row needs its own Key: change a row that is there instead");
        Assert.Equal(Named("b"), Make(Named("a"), ReflectionWish.Set, "Rows[0].Key", "b"));
    }

    [Fact]
    public void A_text_can_get_longer_and_goes_back_to_the_same_bytes()
    {
        var block = Swap([0x801], Two);
        var now = Make(block, ReflectionWish.Set, "Entries[0].OverrideMaterialPath", "a\\much\\longer\\path.mat", "\"b.mat\" -> \"a\\much\\longer\\path.mat\"");
        Assert.Equal(Swap([0x801], ("a.mat", 0, "a\\much\\longer\\path.mat"), Two[1]), now);
        Assert.Equal(block, Make(now, ReflectionWish.Set, "entries[key=A.mat].overridematerialpath", "b.mat"));
    }

    [Theory]
    [InlineData("Small", "-128", "-5 -> -128")]
    [InlineData("Byte", "255", "200 -> 255")]
    [InlineData("Short", "300", "-300 -> 300")]
    [InlineData("Word", "1", "60000 -> 1")]
    [InlineData("Int", "-7", "-70000 -> -7")]
    [InlineData("Count", " 7 ", "4000000000 -> 7")]
    [InlineData("Long", "5000000000", "-5000000000 -> 5000000000")]
    [InlineData("Huge", "1", "18000000000000000000 -> 1")]
    [InlineData("Yes", "false", "True -> False")]
    [InlineData("Float", "2.5", "0.1 -> 2.5")]
    [InlineData("Double", "1e3", "0.2 -> 1000")]
    [InlineData("Shape.Controls[last].y", "9", "4 -> 9")]
    [InlineData("Points[0].x", "9", "1.5 -> 9")]
    [InlineData("ByName[Key=two].Value.x", "9", "2 -> 9")]
    [InlineData("ByName[Value.y=2.0].Value.x", "9", "2 -> 9")]
    [InlineData("ByName[Value.x=2].Key", "three", "\"two\" -> \"three\"")]
    [InlineData("Owner", "MyRecord", "[1000801] -> [1000802]")]
    [InlineData("Any.x", "9", "5 -> 9")]
    [InlineData("Sound.Stop.Low", "9", "4 -> 9")]
    public void Each_kind_of_value_changes_alone(string path, string value, string said)
    {
        var block = Everything();
        var now = Make(block, ReflectionWish.Set, path, value, said);
        var (before, after) = (PackedData.Read(block)!.Value.Root, PackedData.Read(now)!.Value.Root);
        Assert.Single(Values(before).Zip(Values(after)).Where(p => !p.First.Equals(p.Second)));
        var old = said.Split(" -> ")[0].Trim('"', '[', ']');
        Assert.Equal(block, Make(now, ReflectionWish.Set, path.Replace("Value.x=2", "Value.y=2"), old));
    }

    static IEnumerable<object> Values(ReflectionValue v) => v switch
    {
        ReflectionScalar s => [s.Value],
        ReflectionRef { Target: { } to } => Values(to),
        ReflectionUser u => u.Values.SelectMany(Values),
        ReflectionObject o => o.Members.SelectMany(m => Values(m.Value)),
        ReflectionList l => l.Items.SelectMany(Values),
        ReflectionMap m => m.Pairs.SelectMany(p => Values(p.Key).Concat(Values(p.Value))),
        _ => [],
    };

    [Fact]
    public void A_value_that_doesnt_fit_is_refused()
    {
        var all = Everything();
        void No(string path, string value, string why) => Refuses(all, ReflectionWish.Set, path, value, why);
        No("Byte", "256", "Byte is a whole number from 0 to 255, and \"256\" isn't one it can hold");
        No("Int", "1.5", "Int is a whole number from -2147483648 to 2147483647");
        No("Float", "1e99", "Float is a number with a point, such as 2.5, and \"1e99\" isn't one it can hold");
        No("Double", "wide", "Double is a number with a point");
        No("Yes", "1", "Yes is true or false");
        No("Title", "caf\u00E9", "Title is a text of up to 65,534 plain letters, digits and signs (ASCII)");
        No("Title", new string('x', 65535), "Title is a text of up to 65,534");
        No("Owner", NoRecord, "there is no record \"NoSuchRecord\" in the plugin or its masters");
        No("Mode", "Slow", "Mode is a named value, and \"Slow\" isn't one that this type of record has in the plugin or its masters (Fast)");
        No("Nothing", "5", "Nothing holds nothing, and the block doesn't say what kind of value goes there");
        No("Nothing.x", "5", "Nothing holds nothing and has no part \"x\"");
        No("Sound.pForm", "MyRecord", "Sound.pForm is empty in every record of the game, so sf-mod-check doesn't know how one is stored");
        No("ByName[0].Key", "two", "ByName[1] has that Key already, and each row needs its own");
        Assert.Equal(all, Make(all, ReflectionWish.Set, "Mode", "Fast"));
        Assert.Equal(65534, ((string)Values(PackedData.Read(Make(all, ReflectionWish.Set, "Title", new string('x', 65534)))!.Value.Root).ElementAt(11)).Length);
    }

    [Fact]
    public void A_path_that_leads_nowhere_is_refused()
    {
        var (all, swap) = (Everything(), Swap([], Two));
        void No(byte[] block, string path, string why) => Refuses(block, ReflectionWish.Set, path, "x", why);
        No(swap, "Rows", "the block has no part \"Rows\", only Keywords, Entries, SwapsCollection");
        No(swap, "Entries[0].Path", "Entries[0] has no part \"Path\", only Key, KeyMaterialPathForm, OverrideMaterialPath, Properties");
        No(swap, "Entries.Key", "Entries is a list with 2 rows: name one of them, such as Entries[0].Key");
        No(swap, "Entries[2].Key", "Entries has no row 2: its rows are 0 to 1");
        No(swap, "Keywords[last]", "Keywords has no rows");
        No(swap, "Entries[Key=z].Key", "no row of Entries has Key = z, and it must be one: name the row by its number");
        No(swap, "Entries[Properties.Entries=z].Key", "no row of Entries has Properties.Entries = z");
        No(Swap([], Two[0], Two[0]), "Entries[Key=a.mat].Key", "2 rows of Entries have Key = a.mat");
        No(swap, "Entries[0].Key.Part", "Entries[0].Key is a single value and has no part \"Part\"");
        No(swap, "Entries[0].Key[0]", "Entries[0].Key isn't a list, so it has no rows");
        No(swap, "Entries[0]", "Entries[0] is a group of values: name one of them (Key, KeyMaterialPathForm, OverrideMaterialPath, Properties)");
        No(swap, "Entries", "Entries is a list with 2 rows: set a part of one of them, or add, move or remove a row");
        No(swap, "", "the block is a group of values: name one of them (Keywords, Entries, SwapsCollection)");
        No(all, "ByName[0]", "ByName[0] is a group of values: name one of them (Key, Value)");
        No(all, "ByName[0].x", "ByName[0] has no part \"x\", only Key and Value");
        No(all, "ByName.x", "ByName is a list with 2 rows: name one of them, such as ByName[0].x");
        No(all, "Points[0].Class", "Points[0]'s Class says what kind of row it is");
        const string cant = "sf-mod-check can't read the block to its last byte and write it back the same, so nothing in it can be changed by name: --set-raw gives it new bytes whole";
        No([.. "BETH"u8, 1, 2, 3], "Entries", cant);
        var odd = new PackedBlock();
        No(odd.Class("Test::Odd", 0, ("Name", Text, 8)).Chunk("OBJT", odd.Name("Test::Odd"), (ushort)0).Done(), "Name", cant);   // a text without the 0 at its end
        // a row by a link
        Assert.Equal(Swap([], Two[0], ("new", 0x801, "d.mat")), Make(swap, ReflectionWish.Set, "Entries[KeyMaterialPathForm=801].Key", "new"));
    }

    [Fact]
    public void Clear_empties_a_text_a_link_and_a_list_and_nothing_else()
    {
        var swap = Swap([0x801], Two);
        Assert.Equal(Swap([0x801], Two[0], ("c.mat", 0, "d.mat")), Make(swap, ReflectionWish.Clear, "Entries[1].KeyMaterialPathForm", null, "[801] -> none"));
        Assert.Equal(Swap([0x801], ("", 0, "b.mat"), Two[1]), Make(swap, ReflectionWish.Clear, "Entries[0].Key", null, "\"a.mat\" -> \"\""));
        Assert.Equal(Swap([], Two), Make(swap, ReflectionWish.Clear, "Keywords", null, "[[801]] -> []"));
        Refuses(Everything(), ReflectionWish.Clear, "Int", null, "Int always has a value: give it another one with --set");
        Refuses(Everything(), ReflectionWish.Clear, "Mode", null, "Mode always has a value");
        Refuses(swap, ReflectionWish.Clear, "Entries[0]", null, "Entries[0] is a group of values");
    }

    [Fact]
    public void Rows_are_removed_moved_and_copied()
    {
        var swap = Swap([0x801, 0x802], Two);
        Assert.Equal(Swap([0x801, 0x802], Two[1]), Make(swap, ReflectionWish.RemoveRow, "Entries[0]", null, "{Key=\"a.mat\", KeyMaterialPathForm=none, OverrideMaterialPath=\"b.mat\", Properties={Entries=[]}} -> (removed)"));
        Assert.Equal(Swap([0x801], Two), Make(swap, ReflectionWish.RemoveRow, "Keywords[last]", null));
        Assert.Equal(Swap([0x802, 0x801], Two), Make(swap, ReflectionWish.MoveRow, "Keywords[1]", "0", "row 1 -> row 0"));
        Assert.Equal(Swap([0x802, 0x801], Two), Make(swap, ReflectionWish.MoveRow, "Keywords[0]", "1"));
        Assert.Equal(Swap([0x802, 0x803, 0x801], Two), Make(Swap([0x801, 0x802, 0x803], Two), ReflectionWish.MoveRow, "Keywords[0]", "last", "row 0 -> row 2"));
        Assert.Equal(swap, Make(swap, ReflectionWish.MoveRow, "Keywords[last]", "last", "row 1 -> row 1"));
        Assert.Equal(Swap([0x801, 0x802], Two[0], Two[1], Two[0]), Make(swap, ReflectionWish.AddRow, "Entries", "[0]", " -> row 2: {Key=\"a.mat\", KeyMaterialPathForm=none, OverrideMaterialPath=\"b.mat\", Properties={Entries=[]}}"));
        Assert.Equal(Swap([0x801, 0x802], Two[0], Two[1], Two[1]), Make(swap, ReflectionWish.AddRow, "Entries", "[last]"));
        Assert.Equal(Swap([0x801, 0x802], Two[0], Two[1], Two[1]), Make(swap, ReflectionWish.AddRow, "Entries", "[Key=c.mat]"));
        Assert.Equal(Swap([0x801, 0x802], Two[0], Two[1], ("", 0, "")), Make(swap, ReflectionWish.AddRow, "Entries", null));
        Assert.Equal(Swap([0x801, 0x802, 0], Two), Make(swap, ReflectionWish.AddRow, "Keywords", null));
        // the last row out: the list is stored as an empty one
        var none = PackedData.Read(Make(Swap([0x801], Two), ReflectionWish.RemoveRow, "Keywords[0]", null))!.Value;
        Assert.Equal(None, ((ReflectionList)((ReflectionObject)none.Root).Members[0].Value).ItemTypeId);
    }

    [Fact]
    public void Rows_of_a_map_keep_their_own_keys()
    {
        var all = Everything();
        ReflectionMap Map(byte[] block) => (ReflectionMap)((ReflectionObject)PackedData.Read(block)!.Value.Root).Members[15].Value;
        var more = Make(all, ReflectionWish.AddRow, "ByName", null, " -> row 2: {Key=\"\", Value={x=0, y=0}}");
        Assert.Equal(["one", "two", ""], Map(more).Pairs.Select(p => ((ReflectionScalar)p.Key).Value));
        Refuses(more, ReflectionWish.AddRow, "ByName", null, "ByName[2] has that Key already");
        Refuses(all, ReflectionWish.AddRow, "ByName", "[0]", "each row of ByName needs its own Key, so a copy can't be added: add an empty row and set its parts");
        Assert.Equal(all, Make(more, ReflectionWish.RemoveRow, "ByName[2]", null));
        Assert.Equal(["two", "one"], Map(Make(all, ReflectionWish.MoveRow, "ByName[0]", "1")).Pairs.Select(p => ((ReflectionScalar)p.Key).Value));
        var empty = Map(Make(Make(all, ReflectionWish.RemoveRow, "ByName[0]", null), ReflectionWish.RemoveRow, "ByName[0]", null));
        Assert.Equal((None, None), (empty.KeyTypeId, empty.ValueTypeId));
    }

    [Fact]
    public void A_map_can_have_groups_as_keys()
    {
        byte[] Named(params (float X, float Y, string Text)[] rows)
        {
            var b = new PackedBlock();
            b.Class("Test::Holder", 0, ("Notes", Map, 32)).Class("Test::Point", 0, ("x", Float, 4), ("y", Float, 4));
            return b.Chunk("OBJT", b.Name("Test::Holder")).Chunk("MAPC", [b.Name("Test::Point"), Text, (uint)rows.Length, .. rows.SelectMany(r => (object[])[r.X, r.Y, r.Text])]).Done();
        }
        var block = Named((1, 1, "a"), (1, 2, "b"));
        Assert.Equal(Named((1, 3, "a"), (1, 2, "b")), Make(block, ReflectionWish.Set, "Notes[0].Key.y", "3"));
        Refuses(block, ReflectionWish.Set, "Notes[0].Key.y", "2", "Notes[1] has that Key already");
    }

    [Fact]
    public void A_link_that_is_stored_as_a_plain_number_is_a_link()
    {
        Assert.Equal(PlainLink(0x01000802), Make(PlainLink(0x01000801), ReflectionWish.Set, "RefID", "MyRecord", "[1000801] -> [1000802]"));
        Assert.Equal(PlainLink(0), Make(PlainLink(0x01000801), ReflectionWish.Clear, "RefID", null, "[1000801] -> none"));
        Refuses(PlainLink(1), ReflectionWish.Clear, "Count", null, "Count always has a value");
        // also in a row: to pick the row by, and where a whole row is shown
        var rows = PlainLinks((0x01000801, 7), (0x01000802, 8));
        Assert.Equal(PlainLinks((0x01000801, 7), (0x01000802, 9)), Make(rows, ReflectionWish.Set, "References[RefID=MyRecord].Count", "9", "8 -> 9"));
        Assert.Equal(PlainLinks((0x01000801, 9), (0x01000802, 8)), Make(rows, ReflectionWish.Set, "References[Count=7].Count", "9"));
        Assert.Equal(PlainLinks((0x01000802, 8)), Make(rows, ReflectionWish.RemoveRow, "References[0]", null, "{RefID=[1000801], Count=7} -> (removed)"));
        Make(rows, ReflectionWish.AddRow, "References", null, " -> row 2: {RefID=none, Count=0}");
    }

    [Fact]
    public void Rows_can_hold_values_of_several_kinds_and_groups_that_store_themselves()
    {
        static byte[] Block(float any, params ulong[] own)
        {
            var b = new PackedBlock();
            b.Class("Test::Holder", 0, ("Rows", List, 16), ("Owns", List, 16)).Class("Test::Row", 0, ("Name", Text, 8), ("Any", Ref, 8)).Class("Test::Own", 4, ("Low", PackedBlock.UInt64, 8));
            b.Chunk("OBJT", b.Name("Test::Holder")).Chunk("LIST", b.Name("Test::Row"), 2u, "one", Float, any, "two", None).Chunk("LIST", b.Name("Test::Own"), (uint)own.Length);
            foreach (var n in own) b.Chunk("USER", b.Name("Test::Own"), b.Name("Test::Own"), n, 0u);
            return b.Done();
        }
        var block = Block(1.5f, 5);
        Assert.Equal(Block(2.5f, 5), Make(block, ReflectionWish.Set, "Rows[Any=1.5].Any", "2.5", "1.5 -> 2.5"));
        Assert.Equal(Block(1.5f, 5, 0), Make(block, ReflectionWish.AddRow, "Owns", null, " -> row 1: {Low=0}"));
        Assert.Equal("{Name=\"two\", Any=none}", Do(block, ReflectionWish.RemoveRow, "Rows[1]").Old);
        Refuses(block, ReflectionWish.AddRow, "Rows", null, "an empty row can't be added to Rows, because its Any, a value of several kinds, can't be empty: add a copy of a row instead, such as Rows=[0]");
        Refuses(block, ReflectionWish.Set, "Rows[1].Any", "5", "Rows[1].Any holds nothing, and the block doesn't say what kind of value goes there");
        // a difference block that leaves out a group that stores itself
        var d = new PackedBlock();
        d.Class("Test::Change", 0, ("Height", Float, 4), ("Own", d.Name("Test::Own"), 8)).Class("Test::Own", 4, ("Low", PackedBlock.UInt64, 8)).Chunk("DIFF", d.Name("Test::Change"), (ushort)0, 5f, (ushort)0xFFFF);
        Refuses(d.Done(), ReflectionWish.Set, "Own.Low", "5", "the block doesn't hold Own, and only a number, a text, a named value or a link can be put into it from here");
    }

    [Fact]
    public void A_block_that_cant_be_read_after_the_change_is_refused()
    {
        // each row holds 12 values in one byte, so one row more is more than ReflectionData reads
        static byte[] Block(int rows)
        {
            var b = new PackedBlock();
            b.Class("Test::Holder", 0, ("Rows", List, 16));
            for (int i = 0; i < 10; i++) b.Class($"Test::In{i}", 0, ("In", b.Name($"Test::In{i + 1}"), 1));
            b.Class("Test::In10", 0, ("Yes", PackedBlock.Bool, 1)).Chunk("OBJT", b.Name("Test::Holder")).Chunk("LIST", [b.Name("Test::In0"), (uint)rows, .. Enumerable.Repeat<object>(true, rows)]);
            return b.Done();
        }
        var most = Enumerable.Range(1, 2000).First(n => PackedData.Read(Block(n + 1)) == null);
        Assert.Equal(Block(most), Make(Block(most - 1), ReflectionWish.AddRow, "Rows", "[0]"));
        Refuses(Block(most), ReflectionWish.AddRow, "Rows", "[0]", "sf-mod-check couldn't read the block to its last byte with this change in it, so it leaves the block alone");
    }

    [Fact]
    public void A_row_that_cant_be_made_or_moved_is_refused()
    {
        var (all, swap) = (Everything(), Swap([], Two));
        Refuses(swap, ReflectionWish.MoveRow, "Entries[0]", "2", "Entries has no place \"2\": give a number from 0 to 1, or last");
        Refuses(swap, ReflectionWish.MoveRow, "Entries[0]", "first", "Entries has no place \"first\"");
        Refuses(swap, ReflectionWish.AddRow, "Entries", "0", "\"0\" isn't a row of Entries: write its number, such as [0]");
        Refuses(swap, ReflectionWish.AddRow, "Entries[0].Key", null, "Entries[0].Key isn't a list, so it can't get a row");
        Refuses(swap, ReflectionWish.RemoveRow, "Entries", null, "Entries isn't a row of a list");
        Refuses(all, ReflectionWish.AddRow, "Points", null, "an empty row can't be added to Points, because a row of several kinds can't be empty: add a copy of a row instead, such as Points=[0]");
        Refuses(swap, ReflectionWish.AddRow, "Keywords", null, "Keywords is empty, and no record of this type in the plugin and its masters shows how a row of it is built");
    }

    [Fact]
    public void Clear_in_a_row_of_a_difference_block_works_as_in_a_whole_block()
    {
        foreach (var diff in new[] { true, false })
        {
            var block = Rows(diff, [7, 8]);
            Assert.Equal(block, Make(Make(block, ReflectionWish.Clear, "Rows[1].Name", null, "\"8\" -> \"\""), ReflectionWish.Set, "Rows[1].Name", "8"));
            Refuses(block, ReflectionWish.Clear, "Rows[1].Place.x", null, "Rows[1].Place.x always has a value: give it another one with --set");
            Refuses(block, ReflectionWish.Clear, "Rows[1].Own.Low", null, "Rows[1].Own.Low always has a value");
            Refuses(block, ReflectionWish.Clear, "Rows[1].Place", null, "Rows[1].Place is a group of values");
        }
    }

    [Fact]
    public void In_a_difference_block_a_part_goes_back_to_the_parent_and_one_it_doesnt_hold_is_put_in()
    {
        var block = Difference(0x801, 5, "Thin");
        Assert.Equal(Difference(0x801, 7, "Thin"), Make(block, ReflectionWish.Set, "Settings.Height", "7", "5 -> 7"));
        var less = Make(block, ReflectionWish.Clear, "Settings.Height", null, "5 -> (not held)");
        Assert.Equal(["pParent", "Misc"], ((ReflectionObject)((ReflectionObject)PackedData.Read(less)!.Value.Root).Members[0].Value).Members.Select(m => m.Field.Name));
        Assert.Equal(block, Make(less, ReflectionWish.Set, "Settings.Height", "5", "(not held) -> 5"));   // in its own place between the other two
        // a whole group out, and then one value of it in: the group comes back with that value alone
        var one = Make(Make(block, ReflectionWish.Clear, "Settings", null), ReflectionWish.Set, "Settings.Height", "5", "(not held) -> 5");
        Assert.Equal("Height", Assert.Single(((ReflectionObject)((ReflectionObject)PackedData.Read(one)!.Value.Root).Members[0].Value).Members).Field.Name);
        Refuses(block, ReflectionWish.Set, "Settings.pParent", "802", "Settings.pParent says which record this one builds on, and a record names that one a second time outside the block, so it can't be changed here");
        Refuses(block, ReflectionWish.Clear, "Settings.pParent", null, "a second time outside the block");
        Refuses(Whole(1, 2, "Thin", 0x801), ReflectionWish.Set, "Settings.pParent", "802", "Settings.pParent says which record this one builds on");
        Refuses(block, ReflectionWish.Clear, "Settings.Width", null, "the block doesn't hold Settings.Width: it is left out already");
        Refuses(less, ReflectionWish.AddRow, "Settings.Misc.Day", null, "the block doesn't hold Settings.Misc.Day: its rows are the parent's, and they can't be changed from here");
        Refuses(block, ReflectionWish.Set, "Settings.Misc.Day", "802", "the block doesn't hold Settings.Misc.Day, and only a number, a text, a named value or a link can be put into it from here");
    }
}
