// 0.44.0: a field whose links are known by their place (HiddenNumbers) can hold a 0, which is no link. Two plugins with other first masters have the same
// value then, where the files are compared (ItmFields). 0.43.0 had that right, and the new comparison of an actor's links to its pack-in must not change it.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.HiddenLinksTests;

namespace SfModCheck.Tests;

public class EmptyLinkTests
{
    static byte[] Id(uint id) => BitConverter.GetBytes(id);
    static byte[] Entry(uint first, uint second, uint link) => [.. Id(first), .. Id(second), .. Id(link)];
    static byte[] Text(string s) => [.. Id((uint)s.Length + 1), .. System.Text.Encoding.Latin1.GetBytes(s), 0];

    /// <summary>A value of a field with two links, one of them to this number.</summary>
    static byte[] Value(string field, uint link) => field switch
    {
        "XNSE" => Spline(("Start", link), ("End", 0)),
        "XSL1" => [.. Id(1), .. Id(link), .. Id(1), .. Id(7), .. Id(6)],   // not 8: read one byte earlier that is 000800, a record
        "DAT2" => [.. Text("Mon Jan 01 00:00:00 2024"), 1, .. Text("Mon Jan 01 00:00:00 2024"), .. Text("Block"), .. Id(2), .. Id(link), 0, .. Id(0), 0, .. Id(5), .. Id(7), .. new byte[24]],
        _ => [.. Entry(0, 3, link), .. Entry(1, 4, 0)],
    };

    static void Add(StarfieldMod mod, string type, string edid)
    {
        if (type == "LGDI") mod.LegendaryItems.AddNew(edid);
        else if (type == "SFBK") mod.SurfaceBlocks.AddNew(edid);
        else
        {
            var cell = new Cell(mod) { EditorID = edid + "_Cell", Flags = Cell.Flag.IsInteriorCell };
            cell.Temporary.Add(new PlacedObject(mod) { EditorID = edid, Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")), Scale = 1 });
            mod.Cells.Add(new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { cell } } } });
        }
    }

    static void Make(Game game, string name, string type, string field, string edid, Func<uint, uint> link)
    {
        List<(string, string, Func<uint, byte[]>)> bytes = [(edid, field, own => Value(field, link(own)))];
        if (type == "SFBK") bytes = [(edid, "BFCE", _ => []), .. bytes, (edid, "BFCB", _ => [.. "BGSBlockEditorMetaData_Component\0"u8])];
        game.Mod(name, PluginStyle.Full, b => Add(b.Mod, type, edid), ["Starfield.esm"], [.. bytes]);
    }

    /// <summary>The comparison of the files itself. diff, copy and find --compare ask it only about a field that Mutagen doesn't write whole.</summary>
    [Theory]
    [InlineData("REFR", "XNSE")]
    [InlineData("REFR", "XSL1")]
    [InlineData("LGDI", "CNAM")]
    [InlineData("LGDI", "KNAM")]
    [InlineData("SFBK", "DAT2")]
    public void The_files_comparison_takes_a_zero_for_no_link(string type, string field)
    {
        using var game = WithMasters();
        Make(game, "Mod.esm", "LGDI", "KNAM", "M_Record", _ => 0);
        var mod = Path.Combine(game.Data, "Mod.esm");
        Kept(mod, game, "--sort-masters");
        var sorted = Path.Combine(game.Data, "Sorted.esm");
        File.Move(New(game), sorted);
        var (a, b) = (LinkPlaces.Open(mod, [game.Data]), LinkPlaces.Open(sorted, [game.Data]));
        Assert.NotEqual(a.Decode(0).File, b.Decode(0).File);
        Assert.True(ItmFields.SameField(type, field, Value(field, 0), a, Value(field, 0), b), "a 0 was taken for a link");
        Assert.False(ItmFields.SameField(type, field, Value(field, 0), a, Value(field, 0x800), b));
    }

    /// <summary>What the three commands say of a record with this field, whose other plugin has Starfield.esm and not Base.esm as its first master.</summary>
    internal static List<(string Command, int Code, string Text)> Outputs(Game game, string type, string field, Func<uint, uint> link)
    {
        Make(game, "Mod.esm", type, field, "M_Record", link);
        Make(game, "Into.esm", type, field, "I_Record", link);
        var (mod, into) = (Path.Combine(game.Data, "Mod.esm"), Path.Combine(game.Data, "Into.esm"));
        List<(string, int, string)> said = [];
        void Run(params string[] args)
        {
            var (code, stdout, stderr) = ExeTests.RunSplit(args);
            said.Add((args[0], code, (stdout + stderr).Replace(game.Dir, "DIR")));
        }
        Run("edit", into, "--data", game.Data, "--out", New(game), "--sort-masters");
        Assert.True(File.Exists(New(game)), said[0].Item3);
        Assert.Equal("Starfield.esm", GameData.HeaderMasters(New(game))[0]);
        Run("diff", into, New(game), "--data", game.Data);
        File.Move(New(game), into, overwrite: true);
        Run("copy", mod, "--record", "M_Record", "--into", into, "--data", game.Data, "--out", New(game));
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Starfield.esm", "*Base.esm", "*Mod.esm", "*Into.esm"]);
        Run("find", "M_Record", "--compare", "I_Record", "--every-field", "--data", game.Data, "--plugins", txt);
        return said;
    }

    [Theory]
    [InlineData("REFR", "XNSE")]
    [InlineData("REFR", "XSL1")]
    [InlineData("LGDI", "KNAM")]
    [InlineData("SFBK", "DAT2")]
    public void A_zero_is_the_same_value_under_another_first_master(string type, string field)
    {
        using var game = WithMasters();
        var said = Outputs(game, type, field, _ => 0);
        Assert.All(said.Where(s => s.Command is "edit" or "copy"), s => Assert.True(s.Code == 0, $"{s.Command} {s.Code}\n{s.Text}"));
        Assert.All(said.Where(s => s.Command == "diff"), s => Assert.False(s.Text.Contains(field), s.Text));
        // of a placed object find --compare shows what Mutagen reads, and that takes a 0 (and a snap link's count) for a record of the first master
        if (type != "REFR") Assert.All(said.Where(s => s.Command == "find"), s => Assert.True(s.Text.Contains("FIELDS THE SAME"), s.Text));
    }
}
