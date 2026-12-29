// What a change in packed data takes from other records (0.42.0, PackedSources): a row's class, a value's names and the parent's values.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Xunit;
using static SfModCheck.Tests.PackedBlock;

namespace SfModCheck.Tests;

public class PackedSourcesTests(PackedGame game) : IClassFixture<PackedGame>
{
    /// <summary>A record's block in a plugin of the game, and the sources for it.</summary>
    (byte[] Block, PackedSources.Of From) Of(FormKey key, string file = "Mod.esm")
    {
        var path = System.IO.Path.Combine(game.Data, file);
        var bytes = File.ReadAllBytes(path);
        var records = new List<RawRecord>();
        using (var f = new RawFile(path)) new RawWalker(f, deep: false, (_, _, _) => { }) { OnRecord = records.Add }.Walk();
        Style? StyleOf(string name) => RawHeader.Read(System.IO.Path.Combine(game.Data, name))!.Style;
        var masters = RawHeader.Read(path)!.Masters;
        var ids = new IdMap(file, StyleOf(file)!.Value, masters.Select(m => (m, StyleOf(m)!.Value)));
        var sources = new PackedSources(bytes, records, masters, ids, m => System.IO.Path.Combine(game.Data, m), StyleOf);
        var rec = records.Single(r => r.Sig != "TES4" && PluginEdit.KeyFor(ids, r.FormId) == key);
        return (Subrecords.Parse(PluginEdit.Body(bytes, rec), out _).First(f => ReflectionData.IsReflection(f.Data)).Data, sources.For(rec));
    }

    static (byte[]? Block, string Old, string New, string? Refusal) Do(byte[] block, ReflectionWish wish, string path, string? value, PackedSources.Of from) => ReflectionEditTests.Do(block, wish, path, value, from);

    [Fact]
    public void The_first_row_of_an_empty_list_is_built_like_another_records()
    {
        var (block, from) = Of(game.Empty);
        var (now, _, said, refusal) = Do(block, ReflectionWish.AddRow, "Entries", null, from);
        Assert.True(now != null, refusal);
        Assert.Equal("row 0: {Key=\"\", KeyMaterialPathForm=none, OverrideMaterialPath=\"\", Properties={Entries=[]}}", said);
        Assert.Equal(Swap([], ("", 0, "")), now);
        // and the row can be set then
        now = Do(Do(now, ReflectionWish.Set, "Entries[last].Key", "a.mat", from).Block!, ReflectionWish.Set, "Entries[last].OverrideMaterialPath", "b.mat", from).Block;
        Assert.Equal(Swap([], ("a.mat", 0, "b.mat")), now);
        // a list whose rows have no class of their own needs no other names
        now = Do(Swap([]), ReflectionWish.AddRow, "Keywords", null, from).Block;
        Assert.Equal(Swap([]).Length + 8, now!.Length);
        // a list that was emptied here still has its class
        var emptied = Do(Swap([], ("a", 0, "b")), ReflectionWish.RemoveRow, "Entries[0]", null, from).Block!;
        Assert.Equal(Swap([], ("", 0, "")), Do(emptied, ReflectionWish.AddRow, "Entries", null, from).Block);
        // the rows of another class's list with the same name don't count
        Assert.Contains("Entries[0].Properties.Entries is empty, and no record of this type", Do(Swap([], ("a", 0, "b")), ReflectionWish.AddRow, "Entries[0].Properties.Entries", null, from).Refusal);
        Assert.Contains("SwapsCollection is empty, and no record of this type in the plugin and its masters shows how a row of it is built", Do(block, ReflectionWish.AddRow, "SwapsCollection", null, from).Refusal);
    }

    [Fact]
    public void A_block_without_the_rows_class_gets_the_classes_of_one_that_has_it()
    {
        // the example has them in another order, so each value is told anew which class it has
        var from = Of(game.More, "Base.esm").From;
        var (now, _, said, refusal) = Do(Everything(), ReflectionWish.AddRow, "More", null, from);
        Assert.True(now != null, refusal);
        Assert.Equal("row 0: {Number=0}", said);
        Assert.Equal(Everything(0), now);
        // a map's first row
        var none = Do(Do(Everything(), ReflectionWish.RemoveRow, "ByName[0]", null, from).Block!, ReflectionWish.RemoveRow, "ByName[0]", null, from).Block!;
        Assert.Equal("row 0: {Key=\"\", Value={x=0, y=0}}", Do(none, ReflectionWish.AddRow, "ByName", null, from).New);
        // the rows' class is there, but with other fields: it isn't the same class
        PackedBlock Older(string field)
        {
            var b = new PackedBlock();
            return b.Class("Test::Swap", 0, ("Keywords", List, 16), ("Entries", List, 16), (field, List, 16)).Class("Test::Swap::Entry", 0, ("Key", Text, 8));
        }
        byte[] Old(string field) => Older(field) is var b ? b.Chunk("OBJT", b.Name("Test::Swap")).Chunk("LIST", None, 0u).Chunk("LIST", None, 0u).Chunk("LIST", None, 0u).Done() : [];
        from = Of(game.Empty).From;
        Assert.Equal(Swap([], ("", 0, "")), Do(Old("SwapsCollection"), ReflectionWish.AddRow, "Entries", null, from).Block);
        // and here the block's own class has other fields, so no other block can lend it its classes
        Assert.Contains("Entries is empty, and no record of this type in the plugin and its masters shows how a row of it is built", Do(Old("Others"), ReflectionWish.AddRow, "Entries", null, from).Refusal);
    }

    /// <summary>The sources in a plugin whose records hold these blocks, in this order.</summary>
    PackedSources.Of From(params byte[][] examples)
    {
        var mod = Plugin.New("Rows.esm", PluginStyle.Full, "test", "made-up rows");
        for (int i = 0; i < examples.Length; i++) mod.VolumetricLightings.AddNew($"P_Rows{i}").REFL = examples[i];
        var folder = Directory.CreateDirectory(System.IO.Path.Combine(game.Dir, "rows", $"{Guid.NewGuid():N}")).FullName;
        using (var g = new GameData(folder)) PluginWriter.Write(mod, folder, g, PackedGame.NoGap);
        var path = System.IO.Path.Combine(folder, "Rows.esm");
        var records = new List<RawRecord>();
        using (var f = new RawFile(path)) new RawWalker(f, deep: false, (_, _, _) => { }) { OnRecord = records.Add }.Walk();
        return new PackedSources(File.ReadAllBytes(path), records, [], new IdMap("Rows.esm", Style.Full, []), _ => null, _ => null).For(records.First(r => r.Sig == "VOLI"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_first_row_gets_the_form_of_its_block(bool diff)
    {
        // the only example is in a block of the other kind
        var from = From(Rows(!diff, [7]));
        var (now, _, said, refusal) = Do(Rows(diff, []), ReflectionWish.AddRow, "Rows", null, from);
        Assert.True(now != null, refusal);
        Assert.Equal("row 0: {Name=\"\", Own={Low=0}, Sound={High=0, Low=0}, Place={x=0}}", said);
        Assert.Equal(Rows(diff, [0]), now);
        Assert.NotNull(PackedData.Read(now));
        // also when the block gets the classes of the example's
        Assert.Equal(Rows(diff, [0]), Do(Rows(diff, [], classes: false), ReflectionWish.AddRow, "Rows", null, from).Block);
        // a row without all its parts is no example for a whole block
        if (!diff) Assert.Contains("no record of this type in the plugin and its masters shows how a row of it is built", Do(Rows(diff, []), ReflectionWish.AddRow, "Rows", null, From(Rows(true, [7], cut: true))).Refusal);
    }

    [Fact]
    public void A_pointer_in_a_field_of_the_same_name_is_no_example_of_a_row()
    {
        var b = new PackedBlock();
        var pointer = b.Class("Test::Holder", 0, ("Rows", Ref, 8)).Chunk("OBJT", b.Name("Test::Holder"), PackedBlock.UInt32, 5u).Done();
        Assert.Equal(Rows(false, [0]), Do(Rows(false, []), ReflectionWish.AddRow, "Rows", null, From(pointer, Rows(false, [7]))).Block);
        Assert.Contains("Rows is empty, and no record of this type in the plugin and its masters shows how a row of it is built", Do(Rows(false, []), ReflectionWish.AddRow, "Rows", null, From(pointer)).Refusal);
    }

    [Fact]
    public void The_first_row_with_a_named_value_is_refused_without_naming_a_row_to_copy()
    {
        var from = Of(game.More, "Base.esm").From;
        var none = Do(Everything(), ReflectionWish.RemoveRow, "Points[0]", null, from).Block!;
        while (Do(none, ReflectionWish.RemoveRow, "Points[0]", null, from).Block is { } less) none = less;
        const string why = "an empty row can't be added to Points, because a row of several kinds can't be empty, and there is no row to copy: change a record of this type that has a row there instead";
        Assert.Equal(why, Do(none, ReflectionWish.AddRow, "Points", null, from).Refusal);
        // what it says works: a record with a row gets another one
        Assert.Null(Do(Everything(), ReflectionWish.AddRow, "Points", "[0]", from).Refusal);
    }

    [Fact]
    public void A_named_value_takes_the_names_that_other_records_have()
    {
        var (block, from) = Of(game.Child);
        Assert.Equal(("\"Thin\"", "\"Thick\""), Do(block, ReflectionWish.Set, "Settings.Misc.Type", "thick", from) is var r ? (r.Old, r.New) : default);
        Assert.Contains("(Thick, Thin)", Do(block, ReflectionWish.Set, "Settings.Misc.Type", "Dense", from).Refusal);
        // also names that stand deeper: in a row, behind a pointer, in a group that stores itself, in a map
        from = Of(game.More, "Base.esm").From;
        Assert.Equal(["Loud"], from.Names("Test::Level", "Mode"));
        Assert.Equal(("\"Clamp\"", "\"Wrap\""), Do(Everything(), ReflectionWish.Set, "Shape.Edge", "wrap", from) is var deep ? (deep.Old, deep.New) : default);
    }

    [Fact]
    public void A_part_that_the_block_doesnt_hold_has_its_parents_value()
    {
        var (block, from) = Of(game.Child);
        string Old(byte[] b, string path, string value, PackedSources.Of? its = null) => Do(b, ReflectionWish.Set, path, value, its ?? from) is { Refusal: null } r ? $"{r.Old} -> {r.New}" : throw new InvalidOperationException(Do(b, ReflectionWish.Set, path, value, its ?? from).Refusal);
        // not in P_Middle either, so it is P_Parent's
        Assert.Equal("12 (the parent's) -> 9", Old(block, "Settings.Width", "9"));
        Assert.Equal("[000800:Base.esm] (the parent's) -> [1000802]", Old(block, "Settings.Misc.Day", "MyRecord"));
        Assert.Equal("none (the parent's) -> [1000802]", Old(block, "Settings.Misc.Night", "MyRecord"));
        // P_Middle has one: the plugin's own copy of it wins over the master's
        Assert.Equal("22 (the parent's) -> 9", Old(Do(block, ReflectionWish.Clear, "Settings.Height", null, from).Block!, "Settings.Height", "9"));
        // of two masters the later one's copy
        var (late, both) = Of(game.Child, "Late.esm");
        Assert.Equal("22 (the parent's) -> 9", Old(Do(late, ReflectionWish.Clear, "Settings.Height", null, both).Block!, "Settings.Height", "9", both));
        // the master alone
        var (its, only) = Of(game.Child, "Base.esm");
        Assert.Equal("2 (the parent's) -> 9", Old(Do(its, ReflectionWish.Clear, "Settings.Height", null, only).Block!, "Settings.Height", "9", only));
        // a plain number is one, also when a record has that number, and a link that is stored as a plain number is a link
        var (none, counted) = Of(game.Counted, "Base.esm");
        Assert.Equal("1 (the parent's) -> 3", Old(none, "Weight", "3", counted));
        Assert.Equal("7 (the parent's) -> 3", Old(none, "Ref.Count", "3", counted));
        Assert.Equal("[000800:Base.esm] (the parent's) -> [1000802]", Old(none, "Ref.RefID", "MyRecord", counted));
        // a parent that isn't there
        var (lost, nowhere) = Of(game.Lost);
        Assert.Equal("(not held) -> 9", Old(lost, "Settings.Width", "9", nowhere));
        // two parents of each other
        var (loop, around) = Of(game.Loop, "Base.esm");
        Assert.Equal("(not held) -> 9", Old(loop, "Settings.Width", "9", around));
    }
}
