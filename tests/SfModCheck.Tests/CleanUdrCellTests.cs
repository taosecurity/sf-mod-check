// `clean` (0.34.0), B9 part 3d (relay-0.34.0-proof step 7): an undeleted temporary ref goes into the grid cell its
// master version sits in when the mod's deleted copy sits in another cell of the world, as xEdit QAC's undelete does
// (it places the ref by its restored position: wbImplementation.pas UpdateCellChildGroup). NOTES "relay-0.34.0-proof
// step 6", "Rebuilt refs in another cell". Every plugin is made up.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class CleanUdrCellTests
{
    const string Base = CleanUdrTests.Base;
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Starfield.esm (made up): world C_World with grid cells C_A (0,0), C_B (1,0), C_C (2,0), C_D (3,0) and
    /// C_E (4,0); temporary REFRs C_R1 and C_R2 in C_A, C_R3 in C_C, C_R6 in C_E.
    /// The test plugin overrides C_A (holding C_R2), C_B (holding C_R1 and C_R3: the mod moved them there), C_D (holding
    /// only C_R6) and C_E (no refs), all four refs deleted as the Creation Kit stores them. Returns the plugin's path.</summary>
    static string Build(World w, PluginStyle style)
    {
        var m = Plugin.New(Base, PluginStyle.Full, "test", "made-up master with exterior cells");
        var misc = m.MiscItems.AddNew("C_Misc");
        var world = m.Worldspaces.AddNew("C_World");
        Cell Grid(string id, int x) => new(m) { EditorID = id, Grid = new CellGrid { Point = new P2Int(x, 0) } };
        var cells = new[] { Grid("C_A", 0), Grid("C_B", 1), Grid("C_C", 2), Grid("C_D", 3), Grid("C_E", 4) };
        PlacedObject Ref(string id, float x) => new(m) { EditorID = id, Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(x, 10, 5) };
        cells[0].Temporary.Add(Ref("C_R1", 100));
        cells[0].Temporary.Add(Ref("C_R2", 200));
        cells[2].Temporary.Add(Ref("C_R3", 2 * 4096 + 100));
        cells[4].Temporary.Add(Ref("C_R6", 4 * 4096 + 100));
        world.SubCells.Add(new WorldspaceBlock
        {
            BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock,
            Items = [new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = [.. cells] }],
        });
        using (var g = new GameData(w.Dir))
        {
            g.Open(World.Full);
            PluginWriter.Write(m, w.Dir, g, NoGap);
        }

        using var g2 = new GameData(w.Dir);
        var b = g2.Open(Base);
        var mod = Plugin.New("SfmUdrCell.esm", style, "test", "clean undelete cell test plugin");
        var wc = (Worldspace)b.Worldspaces.Single().DeepCopy();
        var sub = wc.SubCells.Single().Items.Single();
        Cell C(string id) => sub.Items.Single(c => c.EditorID == id);
        IPlaced Take(string cell, string id)
        {
            var c = C(cell);
            var r = c.Temporary.Single(x => x.EditorID == id);
            c.Temporary.Remove(r);
            return r;
        }
        var r1 = Take("C_A", "C_R1");
        var r3 = Take("C_C", "C_R3");
        var r6 = Take("C_E", "C_R6");
        C("C_B").Temporary.Add(r1);
        C("C_B").Temporary.Add(r3);
        C("C_D").Temporary.Add(r6);
        sub.Items.Remove(C("C_C"));
        mod.Worldspaces.Add(wc);
        var dir = w.Sub("build-cell-" + style);
        PluginWriter.Write(mod, dir, g2, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base)] });
        var bytes = File.ReadAllBytes(Path.Combine(dir, "SfmUdrCell.esm"));
        bytes = PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, stored) =>
        {
            if (rec.Sig != "REFR") return null;
            var fields = Subrecords.Parse(PluginEdit.Body(bytes, rec), out _);
            return new PluginEdit.RecordChange(rec.FormId, null) { Replace = PluginEdit.PackFields(fields.Where(f => f.Type == "NAME")), Flags = rec.Flags | Flags.Deleted };
        });
        var path = Path.Combine(w.Dir, $"udr-cell-{style}.esm");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>The cell (by EditorID, read with Mutagen) each ref sits in, by the ref's EditorID taken from the master.</summary>
    static Dictionary<string, string> CellsOf(byte[] bytes, string name, MasterSet set)
    {
        using var mod = StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(bytes, writable: false), StarfieldRelease.Starfield, ModKey.FromFileName(name), set.ReadParams());
        var baseMod = set.Open(Base);
        var names = baseMod.EnumerateMajorRecords().Where(r => r.EditorID != null).ToDictionary(r => r.FormKey, r => r.EditorID!);
        var d = new Dictionary<string, string>();
        foreach (var cell in mod.EnumerateMajorRecords<ICellGetter>())
            foreach (var r in cell.Temporary)
                d[names[r.FormKey]] = names[cell.FormKey];
        return d;
    }

    // C_R1 (deleted in C_B, its master version in C_A, which the plugin holds) goes into C_A's temporary group; C_R6 (in
    // C_D, master in C_E, which the plugin holds without refs) goes into C_E, which gets its children groups, and C_D's
    // emptied groups go; C_R2 stays in C_A; C_R3 (master in C_C, which the plugin doesn't hold) stays in C_B. The
    // whole run then passes all three proofs, and check finds no new error.
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void Undelete_MovesARefIntoItsMasterVersionsCell(PluginStyle style)
    {
        using var w = new World();
        var path = Build(w, style);
        var name = Path.GetFileName(path);
        var input = File.ReadAllBytes(path);
        using var set = DataFolder.MastersFor(w.Dir);
        set.Open(Base);
        Assert.Equal(new Dictionary<string, string> { ["C_R1"] = "C_B", ["C_R2"] = "C_A", ["C_R3"] = "C_B", ["C_R6"] = "C_D" }, CellsOf(input, name, set));

        var r = Clean.UndeleteRefs(input, name, set);
        Assert.Equal(4, r.Undeleted.Count);
        Assert.Equal(new Dictionary<string, string> { ["C_R1"] = "C_A", ["C_R2"] = "C_A", ["C_R3"] = "C_B", ["C_R6"] = "C_E" }, CellsOf(r.Output, name, set));
        Assert.Equal(2, r.CellMoved.Count);
        Assert.Single(r.CellKept);

        // raw: the same records, C_D's two children groups (types 6 and 9) gone and C_E's two made, and every ref sits
        // in a type 9 group of a grid cell
        Assert.Equal(Bytes.Items(input).Count(i => !i.Group), Bytes.Items(r.Output).Count(i => !i.Group));
        Assert.Equal(Bytes.Items(input).Count(i => i.Group), Bytes.Items(r.Output).Count(i => i.Group));
        var places = Clean.Places(r.Output, 24 + Bytes.U32(r.Output, 4));
        var refs = places.Records.Where(p => r.Output.AsSpan((int)p.Key, 4).SequenceEqual("REFR"u8)).Select(p => p.Value).ToList();
        Assert.Equal(4, refs.Count);
        Assert.All(refs, p => Assert.True(p.GroupType == 9 && p.Cell is { } c && places.Cells[c].Exterior));
        Assert.Equal(3, refs.Select(p => p.Cell).Distinct().Count());   // C_A, C_B and C_E

        // the whole run keeps the copy, every proof passing; check: no new error, the deleted REFRs all gone
        var itm = Clean.RemoveItms(r.Output, name, set);
        var mast = Clean.DropUnusedMasters(itm.Output, name, set);
        var h = Clean.FixHeader(input, mast.Output, name, set);
        var claims = CleanProof.Claims(path, itm, mast, set, r);
        var keep = Path.Combine(w.Sub("out-cell-" + style), name);
        var o = CleanProof.Prove(path, h.Output, claims, w.Dir, [w.Dir], dataIsOwnFolder: true, keep);
        Assert.True(o.Failed == null, string.Join("\n", o.Proof.Select(p => $"{p.Name}: {p.Passed} {p.Reason}")));
        Assert.True(o.Kept);
        var before = Checker.Run(new Options { Plugin = path, DataDir = w.Dir, DataIsOwnFolder = true, MastersDirs = [w.Dir], NoAssets = true, MaxPerCheck = int.MaxValue });
        var after = Checker.Run(new Options { Plugin = keep, DataDir = w.Dir, DataIsOwnFolder = true, MastersDirs = [w.Dir], NoAssets = true, MaxPerCheck = int.MaxValue });
        Assert.Contains(before.Findings, f => f.Text.StartsWith("4 deleted REFR"));
        Assert.DoesNotContain(after.Findings, f => f.Text.Contains("deleted REFR"));
        Assert.True(after.Errors <= before.Errors, string.Join(" | ", after.Findings.Where(f => f.Severity == "ERROR").Select(f => f.Check + ": " + f.Text)));

        // a second run changes nothing
        var again = Clean.UndeleteRefs(r.Output, name, set);
        Assert.Empty(again.Undeleted);
        Assert.Same(r.Output, again.Output);
    }
}
