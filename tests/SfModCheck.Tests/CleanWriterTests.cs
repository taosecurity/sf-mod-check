// `clean` (0.34.0), plan step B2: the writer additions of NOTES.md "## 0.34.0 (unreleased): clean" > "(f) Writer
// additions and proofs": RecordChange Drop, Flags and Replace; groups that cleaning empties are left out, with a dropped
// record's child group; groups already empty in the input are kept. Every plugin is made up by World; no game data.
// These tests use the new RecordChange members, so they don't build on the code before the change (checked
// 2026-12-14 by building the test project against the old PluginEdit.cs).
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class CleanWriterTests
{
    const uint InitiallyDisabled = 0x800;
    static readonly string[] Masters = [World.Full, World.Medium, World.Light];

    /// <summary>A plugin of this style on all three masters: an own keyword and MISC, overrides of the medium and
    /// light masters' keywords (stored FD and FE IDs), and three interior cells in one block: SFM_CellA with one
    /// temporary ref, SFM_CellB with two temporary refs and a persistent one, SFM_CellC with none.</summary>
    static string Build(World w, string file, PluginStyle style)
    {
        using var g = new GameData(w.Dir);
        foreach (var m in Masters) g.Open(m);
        var mod = Plugin.New("SfmClean.esm", style, "test", "clean writer test plugin");
        mod.Keywords.AddNew("SFM_Keyword");
        mod.Keywords.GetOrAddAsOverride(w.MediumMod.Keywords.Single(k => k.FormKey == w.MediumKw));
        mod.Keywords.GetOrAddAsOverride(w.LightMod.Keywords.Single(k => k.FormKey == w.LightKw));
        var misc = mod.MiscItems.AddNew("SFM_Misc");
        PlacedObject Ref() => new(mod) { Base = misc.ToNullableLink<IPlaceableObjectGetter>() };
        var a = new Cell(mod) { EditorID = "SFM_CellA" };
        a.Temporary.Add(Ref());
        var b = new Cell(mod) { EditorID = "SFM_CellB" };
        b.Temporary.Add(Ref());
        b.Temporary.Add(Ref());
        var p = Ref();
        p.MajorRecordFlagsRaw |= 0x400;
        b.Persistent.Add(p);
        var c = new Cell(mod) { EditorID = "SFM_CellC" };
        mod.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [a, b, c] }],
        });
        var dir = w.Sub("build-" + file);
        PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = Masters.Select(m => ModKey.FromFileName(m)).ToList() });
        var final = Path.Combine(w.Dir, file + ".esm");
        File.Move(Path.Combine(dir, "SfmClean.esm"), final);
        return final;
    }

    static byte[] Rewrite(byte[] b, Func<RawRecord, PluginEdit.RecordChange?> f) =>
        PluginEdit.Rewrite(b, b[..(24 + (int)Bytes.U32(b, 4))], (r, _) => f(r));

    /// <summary>Every record's bytes by (signature, stored FormID).</summary>
    static Dictionary<(string, uint), byte[]> Records(byte[] b) =>
        Bytes.Items(b).Where(i => !i.Group).ToDictionary(i => (i.Sig, Bytes.U32(b, i.Off + 12)), i => b.AsSpan((int)i.Off, 24 + (int)Bytes.U32(b, i.Off + 4)).ToArray());

    /// <summary>The stored FormID of the CELL with this EditorID.</summary>
    static uint CellId(byte[] b, string edid) => Bytes.Items(b).Where(i => !i.Group && i.Sig == "CELL")
        .Select(i => Bytes.U32(b, i.Off + 12)).Single(id => RecordIndex.EditorId(PluginEdit.Body(b, Rec(b, "CELL", id))) == edid);

    static RawRecord Rec(byte[] b, string sig, uint id)
    {
        var i = Bytes.Items(b).Single(x => !x.Group && x.Sig == sig && Bytes.U32(b, x.Off + 12) == id);
        return new RawRecord(sig, Bytes.U32(b, i.Off + 8), id, i.Off, Bytes.U32(b, i.Off + 4), Bytes.U16(b, (int)i.Off + 20));
    }

    /// <summary>The stored FormIDs of the REFRs in a cell's child group of this type (8 persistent, 9 temporary).</summary>
    static List<uint> RefsIn(byte[] b, uint cell, int type)
    {
        var items = Bytes.Items(b);
        var g = items.SingleOrDefault(i => i.Group && i.GroupType == type && Bytes.U32(b, i.Off + 8) == cell);
        return g == null ? [] : items.Where(i => !i.Group && i.Sig == "REFR" && i.Parents.Contains(g.Off)).Select(i => Bytes.U32(b, i.Off + 12)).ToList();
    }

    static bool HasGroup(byte[] b, int type, uint label) => Bytes.Items(b).Any(i => i.Group && i.GroupType == type && Bytes.U32(b, i.Off + 8) == label);

    /// <summary>The deep raw walk finds no problem, and Mutagen reads every record.</summary>
    static List<IMajorRecordGetter> Reads(World w, string name, byte[] b)
    {
        var path = Path.Combine(w.Dir, name + ".esm");
        File.WriteAllBytes(path, b);
        var problems = new List<string>();
        using (var f = new RawFile(path))
            new RawWalker(f, deep: true, (sev, off, text) => problems.Add($"{sev} {off}: {text}")).Walk();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        using var g = new GameData(w.Dir);
        foreach (var m in Masters) g.Open(m);
        using var r = g.OpenPlugin(path);
        return r.EnumerateMajorRecords().Cast<IMajorRecordGetter>().ToList();
    }

    /// <summary>Inserts bytes at an offset and grows the groups around it (their offsets, all before it).</summary>
    static byte[] Insert(byte[] b, long at, byte[] add, IEnumerable<long> parents)
    {
        var o = b[..(int)at].Concat(add).Concat(b[(int)at..]).ToArray();
        foreach (var p in parents) Bytes.SetU32(o, p + 4, Bytes.U32(o, p + 4) + (uint)add.Length);
        return o;
    }

    static byte[] EmptyGroup(uint label, int type)
    {
        var g = new byte[24];
        "GRUP"u8.CopyTo(g);
        Bytes.SetU32(g, 4, 24);
        Bytes.SetU32(g, 8, label);
        Bytes.SetU32(g, 12, (uint)type);
        return g;
    }

    // 1. Drop: a cell's only temporary ref and the FD and FE keyword overrides; the emptied type 9 and type 6 groups go,
    // everything else is byte-identical, on full, medium and light plugins
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Drop_RecordsAndTheGroupsTheyEmpty(PluginStyle style)
    {
        using var w = new World();
        var input = File.ReadAllBytes(Build(w, "drop-" + style, style));
        uint a = CellId(input, "SFM_CellA"), b = CellId(input, "SFM_CellB");
        var refA = Assert.Single(RefsIn(input, a, 9));
        var kws = Records(input).Keys.Where(k => k.Item1 == "KYWD").Select(k => k.Item2).ToList();
        string Edid(uint id) => RecordIndex.EditorId(PluginEdit.Body(input, Rec(input, "KYWD", id)))!;
        // the masters' keywords as stored: medium master index 0 (FD000xxx), light master index 0 (FE000xxx)
        var fd = Assert.Single(kws, id => Edid(id) == "TM_Keyword");
        var fe = Assert.Single(kws, id => Edid(id) == "TL_Keyword");
        Assert.Equal(0xFD000000u, fd & 0xFFFF0000);
        Assert.Equal(0xFE000000u, fe & 0xFFFFF000);
        var drop = new HashSet<uint> { refA, fd, fe };

        var output = Rewrite(input, r => drop.Contains(r.FormId) ? PluginEdit.RecordChange.Dropped(r.FormId) : null);

        var before = Records(input);
        var after = Records(output);
        Assert.Equal(before.Keys.Where(k => !drop.Contains(k.Item2)).OrderBy(k => k), after.Keys.OrderBy(k => k));
        foreach (var (k, v) in after) Assert.Equal(before[k], v);
        Assert.False(HasGroup(output, 9, a));
        Assert.False(HasGroup(output, 6, a));
        Assert.Equal(RefsIn(input, b, 9), RefsIn(output, b, 9));
        Assert.Single(RefsIn(output, b, 8));
        // the group count falls by exactly the two emptied cell groups
        Assert.Equal(Bytes.Items(input).Count(i => i.Group) - 2, Bytes.Items(output).Count(i => i.Group));
        var read = Reads(w, "drop-" + style + "-out", output);
        Assert.Equal(after.Count, read.Count);
        Assert.Single(read.OfType<IKeywordGetter>());
    }

    // 2. a top-level group whose every record is dropped goes
    [Fact]
    public void Drop_EmptiedTopGroupGoes()
    {
        using var w = new World();
        var input = File.ReadAllBytes(Build(w, "top", PluginStyle.Full));
        var output = Rewrite(input, r => r.Sig == "KYWD" ? PluginEdit.RecordChange.Dropped(r.FormId) : null);
        Assert.DoesNotContain(Bytes.Items(output), i => i.Group && i.GroupType == 0 && Bytes.U32(output, i.Off + 8) == Bytes.U32("KYWD"u8.ToArray(), 0));
        Assert.Equal(Bytes.Items(input).Count(i => i.Group) - 1, Bytes.Items(output).Count(i => i.Group));
        Assert.Empty(Reads(w, "top-out", output).OfType<IKeywordGetter>());
    }

    // 3. a dropped CELL takes its child group, once that group comes out empty; the block and the CELL top group go when
    // the last cell goes; a dropped parent whose child group still holds something is an internal error
    [Fact]
    public void Drop_ParentWithItsChildGroup()
    {
        using var w = new World();
        var input = File.ReadAllBytes(Build(w, "parent", PluginStyle.Full));
        uint a = CellId(input, "SFM_CellA"), b = CellId(input, "SFM_CellB"), c = CellId(input, "SFM_CellC");
        var refA = Assert.Single(RefsIn(input, a, 9));

        var one = Rewrite(input, r => r.FormId == a || r.FormId == refA ? PluginEdit.RecordChange.Dropped(r.FormId) : null);
        Assert.False(HasGroup(one, 6, a));
        Assert.False(Records(one).ContainsKey(("CELL", a)));
        Assert.True(HasGroup(one, 6, b));
        Assert.Equal(2, Reads(w, "parent-one", one).OfType<ICellGetter>().Count());

        var cellIds = new HashSet<uint> { a, b, c };
        var all = Rewrite(input, r => r.Sig == "REFR" || cellIds.Contains(r.FormId) ? PluginEdit.RecordChange.Dropped(r.FormId) : null);
        Assert.DoesNotContain(Bytes.Items(all), i => i.Group && i.GroupType is 0 && Bytes.U32(all, i.Off + 8) == Bytes.U32("CELL"u8.ToArray(), 0));
        Assert.DoesNotContain(Bytes.Items(all), i => i.Group && i.GroupType is 2 or 3 or 6 or 8 or 9);
        Assert.Empty(Reads(w, "parent-all", all).OfType<ICellGetter>());

        var e = Assert.Throws<PluginEdit.WriterPlanException>(() => Rewrite(input, r => r.FormId == a ? PluginEdit.RecordChange.Dropped(r.FormId) : null));
        Assert.Contains($"GRUP type 6 {a:X8}", e.Message);
    }

    // 4. groups already empty in the input are kept byte for byte, unless one is a dropped record's child group
    [Fact]
    public void EmptyInputGroupsAreKept()
    {
        using var w = new World();
        var built = File.ReadAllBytes(Build(w, "empty", PluginStyle.Full));
        uint a = CellId(built, "SFM_CellA"), c = CellId(built, "SFM_CellC");
        // an empty child group after SFM_CellC (which has no refs) and an empty top-level LCTN group at the end
        var cellC = Bytes.Items(built).Single(i => !i.Group && i.Sig == "CELL" && Bytes.U32(built, i.Off + 12) == c);
        var withChild = Insert(built, cellC.Off + 24 + Bytes.U32(built, cellC.Off + 4), EmptyGroup(c, 6), cellC.Parents);
        var lctn = EmptyGroup(Bytes.U32("LCTN"u8.ToArray(), 0), 0);
        var input = withChild.Concat(lctn).ToArray();
        Reads(w, "empty-in", input);

        Assert.Equal(input, Rewrite(input, _ => null));
        var refA = Assert.Single(RefsIn(input, a, 9));
        var dropRef = Rewrite(input, r => r.FormId == refA ? PluginEdit.RecordChange.Dropped(r.FormId) : null);
        Assert.True(HasGroup(dropRef, 6, c));
        Assert.Equal(lctn, dropRef[^24..]);

        var dropC = Rewrite(input, r => r.FormId == c ? PluginEdit.RecordChange.Dropped(r.FormId) : null);
        Assert.False(HasGroup(dropC, 6, c));
        Assert.Equal(lctn, dropC[^24..]);
        Assert.Equal(input.Length - 24 - (24 + (int)Bytes.U32(built, cellC.Off + 4)), dropC.Length);
        Reads(w, "empty-dropc", dropC);
    }

    // 5. Flags: only the four flag bytes change; turning Compressed off stores the plain body, turning it on stores zlib
    [Fact]
    public void Flags_ChangeOnlyTheHeaderAndFollowCompressed()
    {
        using var w = new World();
        var plain = File.ReadAllBytes(Build(w, "flags", PluginStyle.Medium));
        var refB = RefsIn(plain, CellId(plain, "SFM_CellB"), 9)[0];
        var rec = Rec(plain, "REFR", refB);

        var disabled = Rewrite(plain, r => r.FormId == refB ? new PluginEdit.RecordChange(r.FormId, null) { Flags = r.Flags | InitiallyDisabled } : null);
        Assert.Equal(plain.Length, disabled.Length);
        var diff = Enumerable.Range(0, plain.Length).Where(i => plain[i] != disabled[i]).ToList();
        Assert.Equal([(int)rec.Offset + 9], diff);   // 0x800 is bit 3 of the second flag byte
        Assert.Single(Reads(w, "flags-disabled", disabled).OfType<IPlacedObjectGetter>(), p => (p.MajorRecordFlagsRaw & InitiallyDisabled) != 0);

        var item = Bytes.Items(plain).Single(i => i.Off == rec.Offset);
        var packed = Bytes.Compress(plain, item, 0);
        var unpacked = Rewrite(packed, r => r.FormId == refB ? new PluginEdit.RecordChange(r.FormId, null) { Flags = r.Flags & ~Flags.Compressed } : null);
        Assert.Equal(plain, unpacked);

        var repacked = Rewrite(plain, r => r.FormId == refB ? new PluginEdit.RecordChange(r.FormId, null) { Flags = r.Flags | Flags.Compressed } : null);
        var outRec = Rec(repacked, "REFR", refB);
        Assert.NotEqual(0u, outRec.Flags & Flags.Compressed);
        Assert.Equal(PluginEdit.Body(plain, rec), PluginEdit.Body(repacked, outRec));
        Reads(w, "flags-repacked", repacked);
    }

    // 6. Replace: a new body, recompressed for a compressed record; the same body leaves the bytes alone; Replace wins
    // over Body
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Replace_WritesTheNewBody(bool compressed)
    {
        using var w = new World();
        var built = File.ReadAllBytes(Build(w, "replace-" + compressed, PluginStyle.Light));
        var miscItem = Bytes.Items(built).Single(i => !i.Group && i.Sig == "MISC");
        var input = compressed ? Bytes.Compress(built, miscItem, 0) : built;
        var miscId = Bytes.U32(input, miscItem.Off + 12);
        var old = PluginEdit.Body(input, Rec(input, "MISC", miscId));
        var fields = Subrecords.Parse(old, out _);
        var at = fields.FindIndex(f => f.Type == "EDID");
        fields[at] = ("EDID", "SFM_Renamed\0"u8.ToArray());
        var nb = PluginEdit.PackFields(fields);

        var output = Rewrite(input, r => r.FormId == miscId
            ? new PluginEdit.RecordChange(r.FormId, _ => throw new InvalidOperationException("Body must not run")) { Replace = nb }
            : null);
        var outRec = Rec(output, "MISC", miscId);
        Assert.Equal(compressed, (outRec.Flags & Flags.Compressed) != 0);
        Assert.Equal(nb, PluginEdit.Body(output, outRec));
        Assert.Equal("SFM_Renamed", Reads(w, "replace-out-" + compressed, output).OfType<IMiscItemGetter>().Single().EditorID);

        Assert.Equal(input, Rewrite(input, r => r.FormId == miscId ? new PluginEdit.RecordChange(r.FormId, null) { Replace = old } : null));
    }
}
