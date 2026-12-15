// `clean` (0.34.0), plan step B2: fix 1, the ITM passes (Clean.RemoveItms; NOTES.md "## 0.34.0 (unreleased): clean" >
// "(f)" > "The pass loop"). Every plugin is made up by World plus one made-up master with a cell; no game data.
// Clean.RemoveItms is new in 0.34.0, so these tests don't build on the code before it.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class CleanItmTests
{
    const string Base = "CleanBase.esm";
    static readonly string[] Masters = [World.Full, World.Medium, World.Light, Base];
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>CleanBase.esm (full, on TestFull): keyword CB_Keyword, MISC CB_Misc and an interior cell CB_Cell with
    /// two temporary refs.</summary>
    static void BaseMaster(World w)
    {
        var m = Plugin.New(Base, PluginStyle.Full, "test", "made-up master with a cell");
        m.Keywords.AddNew("CB_Keyword");
        var misc = m.MiscItems.AddNew("CB_Misc");
        var cell = new Cell(m) { EditorID = "CB_Cell" };
        cell.Temporary.Add(new PlacedObject(m) { Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(1, 2, 3) });
        cell.Temporary.Add(new PlacedObject(m) { Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(4, 5, 6) });
        m.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }],
        });
        using var g = new GameData(w.Dir);
        g.Open(World.Full);
        PluginWriter.Write(m, w.Dir, g, NoGap);
    }

    /// <summary>The plugin: an own keyword; identical overrides of TM_Keyword (FD) and TL_Keyword (FE); a changed
    /// override of CB_Keyword; CB_Cell overridden unchanged with its first ref unchanged (the second left out), and,
    /// with moveRef, that ref moved instead.</summary>
    static string Build(World w, string file, PluginStyle style, bool moveRef = false)
    {
        BaseMaster(w);
        using var g = new GameData(w.Dir);
        foreach (var name in Masters) g.Open(name);
        var b = g.Open(Base);
        var mod = Plugin.New("SfmItm.esm", style, "test", "clean ITM test plugin");
        mod.Keywords.AddNew("SFM_Keyword");
        mod.Keywords.GetOrAddAsOverride(w.MediumMod.Keywords.Single(k => k.FormKey == w.MediumKw));
        mod.Keywords.GetOrAddAsOverride(w.LightMod.Keywords.Single(k => k.FormKey == w.LightKw));
        mod.Keywords.GetOrAddAsOverride(b.Keywords.Single()).EditorID = "CB_KeywordRenamed";
        var cell = (Cell)b.EnumerateMajorRecords<ICellGetter>().Single().DeepCopy();
        cell.Temporary.RemoveAt(1);
        if (moveRef) ((PlacedObject)cell.Temporary[0]).Position = new P3Float(1, 2, 30);
        mod.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }],
        });
        var dir = w.Sub("build-" + file);
        PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = Masters.Select(m => ModKey.FromFileName(m)).ToList() });
        var final = Path.Combine(w.Dir, file + ".esm");
        File.Move(Path.Combine(dir, "SfmItm.esm"), final);
        return final;
    }

    static ItmPasses Run(World w, byte[] bytes, string name, int cap = Clean.Cap)
    {
        using var masters = DataFolder.MastersFor(w.Dir);
        foreach (var m in Masters) masters.Open(m);
        return Clean.RemoveItms(bytes, name, masters, cap);
    }

    static List<string> Sigs(byte[] b) => Bytes.Items(b).Where(i => !i.Group).Select(i => i.Sig).ToList();

    // 1. the FD and FE keyword ITMs and the unchanged ref go in pass 1, the cell they leave identical in pass 2; the
    // changed keyword and the own keyword stay; a second run finds nothing; full, medium and light plugins
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Passes_RemoveTheCascade(PluginStyle style)
    {
        using var w = new World();
        var path = Build(w, "itm-" + style, style);
        var input = File.ReadAllBytes(path);
        Assert.Equal(["CELL", "KYWD", "KYWD", "KYWD", "KYWD", "REFR"], Sigs(input).Order().ToList());

        var r = Run(w, input, Path.GetFileName(path));
        Assert.Equal(2, r.Passes);
        Assert.False(r.MoreRemain);
        Assert.Empty(r.Unplaced);
        Assert.Equal(["KYWD", "KYWD", "REFR", "CELL"], r.Removed.Select(x => x.Sig).ToList());
        Assert.Equal(["TL_Keyword", "TM_Keyword"], r.Removed.Take(2).Select(x => x.EditorId!).Order().ToList());
        Assert.Equal("CB_Cell", r.Removed[3].EditorId);
        Assert.Equal(["KYWD", "KYWD"], Sigs(r.Output));
        // the CELL top group, its block and subblock went with the cell; only the KYWD group is left
        Assert.Single(Bytes.Items(r.Output), i => i.Group);

        var again = Run(w, r.Output, Path.GetFileName(path));
        Assert.Equal(0, again.Passes);
        Assert.Empty(again.Removed);
        Assert.Equal(r.Output, again.Output);
    }

    // 2. a compressed ITM is found and removed like a plain one (the Compressed flag isn't a change); this failed on
    // the code before 0.34.0 (only the two keywords were found)
    [Fact]
    public void Passes_RemoveACompressedItm()
    {
        using var w = new World();
        var path = Build(w, "itm-packed", PluginStyle.Full);
        var plain = File.ReadAllBytes(path);
        var refr = Bytes.Items(plain).Single(i => !i.Group && i.Sig == "REFR");
        var input = Bytes.Compress(plain, refr, 0);
        var r = Run(w, input, Path.GetFileName(path));
        Assert.Equal(["KYWD", "KYWD", "REFR", "CELL"], r.Removed.Select(x => x.Sig).ToList());
        // check counts it too (before 0.34.0 the Compressed bit was compared through StarfieldMajorRecordFlags, so
        // neither found it: checked 2026-12-14, check reported 2 ITMs)
        var packed = Path.Combine(w.Dir, "itm-packed-in.esm");
        File.WriteAllBytes(packed, input);
        Assert.Equal(3, Checker.Run(new Options { Plugin = packed, DataDir = w.Dir, DataIsOwnFolder = true, MastersDirs = [w.Dir], NoAssets = true }).Itms);
    }

    // 2b. B11 (code-review round 1, finding 3): a compressed CELL is an ITM too. Cell has a typed MajorFlags view of
    // the same header flags that still carried Compressed, so the cell stayed (clean and check alike)
    [Fact]
    public void Passes_RemoveACompressedCellItm()
    {
        using var w = new World();
        var path = Build(w, "itm-packed-cell", PluginStyle.Full);
        var plain = File.ReadAllBytes(path);
        var cell = Bytes.Items(plain).Single(i => !i.Group && i.Sig == "CELL");
        var input = Bytes.Compress(plain, cell, 0);
        Assert.Contains(Bytes.Items(input), i => !i.Group && i.Sig == "CELL");
        var r = Run(w, input, Path.GetFileName(path));
        // the cell is found in pass 2, once its unchanged ref is gone (check's single pass keeps it as a parent)
        Assert.Equal(["KYWD", "KYWD", "REFR", "CELL"], r.Removed.Select(x => x.Sig).ToList());
    }

    // 3. a moved ref is not an ITM, so its cell stays as a parent with a child: one pass, two keywords
    [Fact]
    public void Passes_KeepAChangedRefAndItsCell()
    {
        using var w = new World();
        var path = Build(w, "itm-moved", PluginStyle.Full, moveRef: true);
        var r = Run(w, File.ReadAllBytes(path), Path.GetFileName(path));
        Assert.Equal(1, r.Passes);
        Assert.Equal(["KYWD", "KYWD"], r.Removed.Select(x => x.Sig).ToList());
        Assert.Contains("CELL", Sigs(r.Output));
        Assert.Contains("REFR", Sigs(r.Output));
    }

    // 4. the cap: with one pass allowed, the cell left identical is reported as "more remain" and stays
    [Fact]
    public void Passes_StopAtTheCap()
    {
        using var w = new World();
        var path = Build(w, "itm-cap", PluginStyle.Full);
        var r = Run(w, File.ReadAllBytes(path), Path.GetFileName(path), cap: 1);
        Assert.Equal(1, r.Passes);
        Assert.True(r.MoreRemain);
        Assert.Equal(["KYWD", "KYWD", "REFR"], r.Removed.Select(x => x.Sig).ToList());
        Assert.Contains("CELL", Sigs(r.Output));
    }
}
