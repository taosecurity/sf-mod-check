// `clean` (0.34.0), plan step B2: fix 4, the header (Clean.FixHeader: HEDR count and next ID, ONAM), and fix 3, the
// masters left unused (Clean.DropUnusedMasters). NOTES.md "## 0.34.0 (unreleased): clean" > "(f)" > "Fix order" and
// "(b)" > "Our rule". Every plugin is made up by World plus two made-up masters; no game data. Both functions are new in
// 0.34.0, so these tests don't build on the code before it; the ITM tests below also show that fix 1 alone leaves the
// header stale (the count and the ONAM entry), which is what fix 4 is for.
using System.Buffers.Binary;
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class CleanHeaderTests
{
    internal const string Base = "CleanBase.esm", Spare = "CleanSpare.esm";
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>CleanBase.esm (full, no masters): keyword CB_Keyword, MISC CB_Misc and an interior cell CB_Cell with two
    /// temporary refs. CleanSpare.esm (full, no masters): keyword CS_Keyword.</summary>
    internal static void Masters(World w)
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
        var s = Plugin.New(Spare, PluginStyle.Full, "test", "made-up master nothing needs");
        s.Keywords.AddNew("CS_Keyword");
        using var g = new GameData(w.Dir);
        g.Open(World.Full);
        PluginWriter.Write(m, w.Dir, g, NoGap);
        PluginWriter.Write(s, w.Dir, g, NoGap);
    }

    /// <summary>The plugin (as CleanItmTests builds it): own keywords SFM_Keyword and SFM_Keyword2 (and, with linkSpare,
    /// an own MISC whose keyword is CS_Keyword); identical overrides of TM_Keyword (FD) and TL_Keyword (FE); a changed
    /// override of CB_Keyword; CB_Cell overridden unchanged with its first ref unchanged.</summary>
    internal static string Build(World w, string file, PluginStyle style, string[] masters, bool linkSpare = false, bool moveRef = false)
    {
        Masters(w);
        using var g = new GameData(w.Dir);
        foreach (var name in masters) g.Open(name);
        var b = g.Open(Base);
        var mod = Plugin.New("SfmHdr.esm", style, "test", "clean header test plugin");
        mod.Keywords.AddNew("SFM_Keyword");
        mod.Keywords.AddNew("SFM_Keyword2");
        if (linkSpare)
            mod.MiscItems.AddNew("SFM_Misc").Keywords = [g.Open(Spare).Keywords.Single().ToLink<IKeywordGetter>()];
        mod.Keywords.GetOrAddAsOverride(w.MediumMod.Keywords.Single(k => k.FormKey == w.MediumKw));
        mod.Keywords.GetOrAddAsOverride(w.LightMod.Keywords.Single(k => k.FormKey == w.LightKw));
        mod.Keywords.GetOrAddAsOverride(b.Keywords.Single()).EditorID = "CB_KeywordRenamed";
        var cell = (Cell)b.EnumerateMajorRecords<ICellGetter>().Single().DeepCopy();
        cell.Temporary.RemoveAt(1);
        if (moveRef) ((PlacedObject)cell.Temporary[0]).Position = new P3Float(7, 8, 9);
        mod.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }],
        });
        var dir = w.Sub("build-" + file);
        PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = masters.Select(m => ModKey.FromFileName(m)).ToList() });
        var final = Path.Combine(w.Dir, file + ".esm");
        File.Move(Path.Combine(dir, "SfmHdr.esm"), final);
        return final;
    }

    internal static readonly string[] Four = [World.Full, World.Medium, World.Light, Base];
    internal static readonly string[] Five = [World.Full, World.Medium, World.Light, Spare, Base];

    internal static MasterSet Open(World w, string[] masters)
    {
        var set = DataFolder.MastersFor(w.Dir);
        foreach (var m in masters) set.Open(m);
        return set;
    }

    internal static List<(string Type, byte[] Data)> Fields(byte[] b) => Subrecords.Parse(b.AsSpan(24, (int)Bytes.U32(b, 4)), out _);
    static uint Count(byte[] b) => BinaryPrimitives.ReadUInt32LittleEndian(Fields(b).Single(f => f.Type == "HEDR").Data.AsSpan(4));
    internal static uint Next(byte[] b) => BinaryPrimitives.ReadUInt32LittleEndian(Fields(b).Single(f => f.Type == "HEDR").Data.AsSpan(8));
    internal static List<uint> Onam(byte[] b) => Fields(b).Where(f => f.Type == "ONAM")
        .SelectMany(f => Enumerable.Range(0, f.Data.Length / 4).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(f.Data.AsSpan(i * 4)))).ToList();
    static List<string> Mast(byte[] b) => Fields(b).Where(f => f.Type == "MAST").Select(f => Encoding.UTF8.GetString(f.Data).TrimEnd('\0')).ToList();
    internal static uint StoredId(byte[] b, string sig) => Bytes.U32(b, Bytes.Items(b).Single(i => !i.Group && i.Sig == sig).Off + 12);

    /// <summary>The header with its ONAM set to these stored FormIDs (put before INTV/INCC, as the Creation Kit
    /// writes it) and, when given, HEDR's count and next ID.</summary>
    internal static byte[] WithHeader(byte[] b, uint[] onam, uint? count = null, uint? next = null) => Bytes.RewriteHeader(b, fields =>
    {
        fields.RemoveAll(f => f.Type == "ONAM");
        var at = fields.FindIndex(f => f.Type is "INTV" or "INCC");
        var data = onam.SelectMany(BitConverter.GetBytes).ToArray();
        if (onam.Length > 0) fields.Insert(at < 0 ? fields.Count : at, ("ONAM", data));
        var h = fields.FindIndex(f => f.Type == "HEDR");
        var d = (byte[])fields[h].Data.Clone();
        if (count is { } c) BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), c);
        if (next is { } n) BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(8), n);
        fields[h] = ("HEDR", d);
    });

    // 1. after the ITM passes: HEDR's count becomes records + groups again, the removed ref's ONAM entry goes, an entry
    // for a record that was never in the plugin stays; every other header field is byte-identical; a second run
    // changes nothing. Fix 1 alone leaves the count and the entry stale.
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Header_FollowsTheItmPasses(PluginStyle style)
    {
        using var w = new World();
        var path = Build(w, "hdr-" + style, style, Four);
        var built = File.ReadAllBytes(path);
        var refr = StoredId(built, "REFR");
        var stranger = (refr & 0xFF000000) | 0x00ABCDEF;   // a CleanBase.esm ID the plugin never held
        var input = WithHeader(built, [refr, stranger]);
        Assert.Equal((uint)Bytes.Items(input).Count, Count(input));
        using var masters = Open(w, Four);
        var name = Path.GetFileName(path);

        var itm = Clean.RemoveItms(input, name, masters);
        Assert.Contains(itm.Removed, r => r.Sig == "REFR");
        // fix 1 alone: the count still counts what went, the ONAM still lists the removed ref
        Assert.NotEqual((uint)Bytes.Items(itm.Output).Count, Count(itm.Output));
        Assert.Contains(refr, Onam(itm.Output));

        var h = Clean.FixHeader(input, itm.Output, name, masters);
        Assert.True(h.Changed);
        Assert.Equal((uint)Bytes.Items(h.Output).Count, Count(h.Output));
        Assert.Equal(Count(input), h.CountBefore);
        Assert.Equal(Count(h.Output), h.CountAfter);
        Assert.Equal([stranger], Onam(h.Output));
        Assert.Single(h.OnamRemoved);
        Assert.Equal(Next(input), Next(h.Output));
        // the rest of the header and everything after it are untouched
        Assert.Equal(Fields(input).Where(f => f.Type is not ("HEDR" or "ONAM")).Select(f => (f.Type, Convert.ToHexString(f.Data))),
                     Fields(h.Output).Where(f => f.Type is not ("HEDR" or "ONAM")).Select(f => (f.Type, Convert.ToHexString(f.Data))));
        Assert.Equal(itm.Output[(24 + (int)Bytes.U32(itm.Output, 4))..], h.Output[(24 + (int)Bytes.U32(h.Output, 4))..]);

        var again = Clean.FixHeader(input, h.Output, name, masters);
        Assert.False(again.Changed);
        Assert.Same(h.Output, again.Output);
    }

    // 2. an ONAM whose only entries leave the plugin goes with them
    [Fact]
    public void Header_DropsAnOnamLeftEmpty()
    {
        using var w = new World();
        var path = Build(w, "hdr-onam", PluginStyle.Full, Four);
        var input = WithHeader(File.ReadAllBytes(path), [StoredId(File.ReadAllBytes(path), "REFR")]);
        using var masters = Open(w, Four);
        var name = Path.GetFileName(path);
        var h = Clean.FixHeader(input, Clean.RemoveItms(input, name, masters).Output, name, masters);
        Assert.DoesNotContain(Fields(h.Output), f => f.Type == "ONAM");
    }

    // 3. the next object ID: raised past the highest own ID when at or below it (top byte kept), left alone above it
    // and at the Creation Kit placeholders 0 and 000800; a wrong count alone is fixed too
    [Theory]
    [InlineData(0x02000801u, 0x02000802u)]
    [InlineData(0x00000700u, 0x00000802u)]
    [InlineData(0x00000800u, 0x00000800u)]
    [InlineData(0x00000000u, 0x00000000u)]
    [InlineData(0x00000900u, 0x00000900u)]
    public void Header_RaisesALowNextId(uint next, uint expected)
    {
        using var w = new World();
        var path = Build(w, "hdr-next", PluginStyle.Full, Four);
        var built = File.ReadAllBytes(path);
        var input = WithHeader(built, [], count: (uint)Bytes.Items(built).Count + 1, next: next);
        using var masters = Open(w, Four);
        var h = Clean.FixHeader(input, input, Path.GetFileName(path), masters);
        Assert.True(h.Changed);
        Assert.Equal(next, h.NextBefore);
        Assert.Equal(expected, Next(h.Output));
        Assert.Equal((uint)Bytes.Items(h.Output).Count, Count(h.Output));
    }

    // 4. an unused full master between used ones goes; the masters after it and the plugin's own IDs are renumbered
    // (every record keeps its FormKey); TestFull, used by nothing in the plugin, stays as a master of TestMedium and
    // TestLight (xEdit's EnforceAllMasters, on for Starfield)
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Masters_DropAnUnusedOne(PluginStyle style)
    {
        using var w = new World();
        var path = Build(w, "mast-" + style, style, Five);
        var input = File.ReadAllBytes(path);
        using var masters = Open(w, Five);
        var name = Path.GetFileName(path);
        var r = Clean.DropUnusedMasters(input, name, masters);
        Assert.Equal([Spare], r.Dropped);
        Assert.Contains(r.Kept, k => k.Master == World.Full && k.Why.Contains("master of a master"));
        Assert.Equal(Four, Mast(r.Output));
        Assert.Equal(Keys(w, input, name, Five), Keys(w, r.Output, name, Four));
    }

    /// <summary>Every record's FormKey and EditorID, read by Mutagen.</summary>
    static List<string> Keys(World w, byte[] bytes, string name, string[] masters)
    {
        using var set = Open(w, masters);
        using var ms = new MemoryStream(bytes, writable: false);
        using var mod = StarfieldMod.CreateFromBinaryOverlay(ms, StarfieldRelease.Starfield, ModKey.FromFileName(name), set.ReadParams());
        return mod.EnumerateMajorRecords().Select(x => $"{x.FormKey} {x.EditorID}").Order().ToList();
    }

    // 5. a master used only by a link of an own record is kept (the drop-master use check refuses it)
    [Fact]
    public void Masters_KeepOneUsedByALink()
    {
        using var w = new World();
        var path = Build(w, "mast-link", PluginStyle.Full, Five, linkSpare: true);
        var input = File.ReadAllBytes(path);
        using var masters = Open(w, Five);
        var r = Clean.DropUnusedMasters(input, Path.GetFileName(path), masters);
        Assert.Empty(r.Dropped);
        Assert.Contains(r.Kept, k => k.Master == Spare && !k.Why.Contains("master of a master"));
        Assert.Same(input, r.Output);
    }

    // 5b. (beyond step 5) a master used only by raw values Mutagen keeps raw or doesn't read is kept after one
    // unread-value pass: the first counted value settles the refusal. The plugin's MISC holds the master's FormID in a
    // byte array (FLAG) and in a made-up ZZZZ field after it, so the full use check needs two passes; the code before
    // the change made fix 3 run both (UnreadPasses 2). edit --drop-master still runs the full check and refuses the same.
    [Fact]
    public void Masters_KeepARawUseAfterOnePass()
    {
        using var w = new World();
        const string slow = "CleanSlow.esm";
        const uint stored = 0x01414243;   // CleanSlow.esm's keyword 414243 as master index 1
        var m = Plugin.New(slow, PluginStyle.Full, "test", "made-up master used only by raw values");
        m.Keywords.Add(new Keyword(new FormKey(m.ModKey, 0x414243), StarfieldRelease.Starfield) { EditorID = "CS_SlowKeyword" });
        string[] masters = [World.Full, slow];
        byte[] built;
        using (var g = new GameData(w.Dir))
        {
            PluginWriter.Write(m, w.Dir, g, NoGap);
            foreach (var x in masters) g.Open(x);
            var mod = Plugin.New("SfmSlow.esm", PluginStyle.Full, "test", "clean fix 3 raw-use test plugin");
            var misc = mod.MiscItems.AddNew("SFM_SlowMisc");
            misc.Keywords = [w.FullKw.ToLink<IKeywordGetter>()];
            misc.FLAG = new byte[] { 0x00 }.Concat(BitConverter.GetBytes(stored)).ToArray();
            var dir = w.Sub("build-slow");
            PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = masters.Select(n => ModKey.FromFileName(n)).ToList() });
            built = File.ReadAllBytes(Path.Combine(dir, "SfmSlow.esm"));
        }
        var zzzz = "ZZZZ"u8.ToArray().Concat(BitConverter.GetBytes((ushort)4)).Concat(BitConverter.GetBytes(stored)).ToArray();
        var input = PluginEdit.Rewrite(built, built.AsSpan(0, 24 + (int)Bytes.U32(built, 4)).ToArray(),
            (rec, _) => rec.Sig == "MISC" ? new PluginEdit.RecordChange(rec.FormId, b => b.Concat(zzzz).ToArray()) : null);
        var path = Path.Combine(w.Dir, "SfmSlow.esm");
        File.WriteAllBytes(path, input);

        using var set = Open(w, masters);
        var r = Clean.DropUnusedMasters(input, "SfmSlow.esm", set);
        Assert.Empty(r.Dropped);
        Assert.Same(input, r.Output);
        Assert.Contains(r.Kept, k => k.Master == slow && k.Why.Contains("the raw scan finds at least 1"));
        Assert.Equal(1, PluginEdit.UnreadPasses);

        // edit's own use check is unchanged: two passes, both values counted, refused
        var e = Assert.Throws<EditRefusedException>(() => PluginEdit.Apply(input, "SfmSlow.esm",
            n => RawHeader.Read(Path.Combine(w.Dir, n))?.Style, new EditPlan { DropMaster = slow }, path, set.Locate));
        Assert.Contains("the raw scan finds 2.", e.Reason);
        Assert.Equal(2, PluginEdit.UnreadPasses);
    }

    // 6. the three in order (fix 1, fix 3, fix 4): once the ITMs are gone, TestMedium and TestLight are no longer used,
    // and TestFull with them; CleanBase.esm stays. The result reads back with the same own records and override, and
    // check finds no ITM and no error.
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void Fixes_InOrder(PluginStyle style)
    {
        using var w = new World();
        var path = Build(w, "all-" + style, style, Five);
        var input = WithHeader(File.ReadAllBytes(path), [StoredId(File.ReadAllBytes(path), "REFR")]);
        var name = Path.GetFileName(path);
        byte[] output;
        using (var masters = Open(w, Five))
        {
            var itm = Clean.RemoveItms(input, name, masters);
            var mast = Clean.DropUnusedMasters(itm.Output, name, masters);
            Assert.Equal([World.Full, World.Medium, World.Light, Spare], mast.Dropped);
            var h = Clean.FixHeader(input, mast.Output, name, masters);
            output = h.Output;
        }
        Assert.Equal([Base], Mast(output));
        Assert.Equal((uint)Bytes.Items(output).Count, Count(output));
        Assert.Empty(Onam(output));
        string[] expected = [$"000800:{name} SFM_Keyword", $"000801:{name} SFM_Keyword2", $"000800:{Base} CB_KeywordRenamed"];
        Assert.Equal(expected.Order(), Keys(w, output, name, [Base]));
        var outPath = Path.Combine(w.Dir, "all-out-" + style + ".esm");
        File.WriteAllBytes(outPath, output);
        var c = Checker.Run(new Options { Plugin = outPath, DataDir = w.Dir, DataIsOwnFolder = true, MastersDirs = [w.Dir], NoAssets = true });
        Assert.Equal(0, c.Itms);
        Assert.Equal(0, c.Errors);
    }
}
