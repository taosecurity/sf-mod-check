// `clean` (0.34.0), plan step B3: fix 2, deleted refs undeleted and disabled (Clean.UndeleteRefs). NOTES.md "## 0.34.0
// (unreleased): clean" > "### Design" (a) to (c). Every plugin is made up: a made-up Starfield.esm holds a cell with refs of three
// placed types, and the test plugin deletes its copies of them as the Creation Kit stores a deleted ref (Deleted set,
// the base NAME the only field). Clean.UndeleteRefs is new in 0.34.0, so these tests don't build on the code before it.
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

public class CleanUdrTests
{
    internal const string Base = "Starfield.esm";   // made up; named so the player (000014, an engine form) resolves as in real plugins
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Starfield.esm (made up: full, no masters): MISC U_Misc, NPC U_Npc, HAZD U_Hazard, and an interior cell U_Cell with
    /// U_Pop (temporary REFR at 1,2,3 with an enable parent U_Keep, Pop In), U_Door (temporary REFR at 4,5,6 with a
    /// teleport to U_Keep), U_Keep (persistent REFR at 7,8,9), U_Actor (temporary ACHR), U_Haz (temporary PHZD), U_Gone
    /// (a REFR deleted in the master too) and a navmesh.</summary>
    internal static void BaseMaster(World w)
    {
        var m = Plugin.New(Base, PluginStyle.Full, "test", "made-up master with refs to delete");
        var misc = m.MiscItems.AddNew("U_Misc");
        var npc = m.Npcs.AddNew("U_Npc");
        var haz = m.Hazards.AddNew("U_Hazard");
        var cell = new Cell(m) { EditorID = "U_Cell" };
        var keep = new PlacedObject(m) { EditorID = "U_Keep", Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(7, 8, 9), MajorRecordFlagsRaw = (int)Clean.PersistentFlag };
        cell.Persistent.Add(keep);
        cell.Temporary.Add(new PlacedObject(m)
        {
            EditorID = "U_Pop", Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(1, 2, 3),
            EnableParent = new EnableParent { Reference = keep.ToLink<IPlacedGetter>(), Flags = EnableParent.Flag.PopIn },
        });
        cell.Temporary.Add(new PlacedObject(m)
        {
            EditorID = "U_Door", Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(4, 5, 6),
            TeleportDestination = new TeleportDestination { Door = keep.ToLink<IPlacedObjectGetter>(), Position = new P3Float(10, 11, 12) },
        });
        cell.Temporary.Add(new PlacedNpc(m) { EditorID = "U_Actor", Base = npc.ToNullableLink<INpcGetter>(), Position = new P3Float(13, 14, 15) });
        cell.Temporary.Add(new PlacedHazard(m) { EditorID = "U_Haz", Hazard = haz.ToNullableLink<IHazardGetter>(), Position = new P3Float(16, 17, 18) });
        cell.Temporary.Add(new PlacedObject(m) { EditorID = "U_Gone", Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(19, 20, 21), IsDeleted = true });
        cell.NavigationMeshes.Add(new NavigationMesh(m));
        m.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }],
        });
        using var g = new GameData(w.Dir);
        g.Open(World.Full);
        PluginWriter.Write(m, w.Dir, g, NoGap);
    }

    /// <summary>The test plugin: U_Cell overridden with every ref and the navmesh deleted (Deleted set, NAME the only
    /// field; the navmesh emptied), and an own REFR U_Own deleted. Its ONAM lists U_Pop only. Returns the path and each
    /// ref's stored FormID by EditorID.</summary>
    internal static (string Path, Dictionary<string, uint> Ids) Build(World w, string file, PluginStyle style, string[] masters)
    {
        BaseMaster(w);
        using var g = new GameData(w.Dir);
        foreach (var name in masters) g.Open(name);
        var b = g.Open(Base);
        var mod = Plugin.New("SfmUdr.esm", style, "test", "clean undelete test plugin");
        var cell = (Cell)b.EnumerateMajorRecords<ICellGetter>().Single().DeepCopy();
        cell.Temporary.Add(new PlacedObject(mod) { EditorID = "U_Own", Base = b.MiscItems.Single().ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(1, 1, 1) });
        mod.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }],
        });
        var dir = w.Sub("build-" + file);
        PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = masters.Select(m => ModKey.FromFileName(m)).ToList() });
        var bytes = File.ReadAllBytes(Path.Combine(dir, "SfmUdr.esm"));

        // delete every ref and the navmesh as the Creation Kit stores them
        var ids = new Dictionary<string, uint>();
        bytes = PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, stored) =>
        {
            if (rec.Sig != "NAVM" && !Clean.RefSigs.Contains(rec.Sig)) return null;
            var fields = Subrecords.Parse(PluginEdit.Body(bytes, rec), out _);
            // (U_Gone, deleted in the master, has no EDID: Mutagen copies a deleted record without its fields)
            ids[rec.Sig == "NAVM" ? "NAVM" : fields.FirstOrDefault(f => f.Type == "EDID").Data is { } e ? Encoding.UTF8.GetString(e).TrimEnd('\0') : $"{rec.FormId:X8}"] = rec.FormId;
            var body = rec.Sig == "NAVM" ? [] : PluginEdit.PackFields(fields.Where(f => f.Type == "NAME"));
            return new PluginEdit.RecordChange(rec.FormId, null) { Replace = body, Flags = rec.Flags | Flags.Deleted };
        });
        bytes = CleanHeaderTests.WithHeader(bytes, [ids["U_Pop"]]);
        var final = Path.Combine(w.Dir, file + ".esm");
        File.WriteAllBytes(final, bytes);
        return (final, ids);
    }

    static MasterSet Open(World w, string[] masters)
    {
        var set = DataFolder.MastersFor(w.Dir);
        foreach (var m in masters) set.Open(m);
        return set;
    }

    static IStarfieldModDisposableGetter Read(byte[] bytes, string name, MasterSet set) =>
        StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(bytes, writable: false), StarfieldRelease.Starfield, ModKey.FromFileName(name), set.ReadParams());

    static readonly string[] One = [Base];

    /// <summary>A placed ref's enable parent and position, for the three types the tests place.</summary>
    internal static (IEnableParentGetter? EnableParent, P3Float Position) Placed(IMajorRecordGetter r) => r switch
    {
        IPlacedObjectGetter o => (o.EnableParent, o.Position),
        IPlacedNpcGetter n => (n.EnableParent, n.Position),
        IPlacedHazardGetter h => (h.EnableParent, h.Position),
        _ => throw new InvalidOperationException($"{r.GetType().Name} isn't placed by these tests"),
    };

    // 1. a deleted REFR (temporary with an enable parent, temporary with a teleport, persistent), ACHR and PHZD are
    // rebuilt from the master and disabled: Deleted cleared, Initially Disabled set, XESP the player with "opposite of
    // parent" only, XTEL gone, a temporary ref's Z -30000 (X and Y the master's), the persistent one's Z kept. The ONAM
    // entry of U_Pop is kept, the other temporary refs gain one (sorted), the persistent ref doesn't. The navmesh, the
    // own ref and the ref deleted in the master too are left deleted, with why. check then finds no deleted ref left.
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Undelete_RebuildsAndDisables(PluginStyle style)
    {
        using var w = new World();
        var (path, ids) = Build(w, "udr-" + style, style, One);
        var input = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        using var masters = Open(w, One);
        var r = Clean.UndeleteRefs(input, name, masters);

        Assert.Equal(["U_Actor", "U_Door", "U_Haz", "U_Keep", "U_Pop"], r.Undeleted.Select(u => u.EditorId!).Order());
        Assert.Equal(["ACHR", "PHZD", "REFR", "REFR", "REFR"], r.Undeleted.Select(u => u.Sig).Order());
        Assert.All(r.Undeleted, u => Assert.Equal(Base, u.Source));
        Assert.Equal([true], r.Undeleted.Where(u => u.Persistent).Select(u => u.EditorId == "U_Keep"));
        Assert.Contains(r.Skipped, s => s.Sig == "NAVM" && s.Reason.Contains("navmesh"));
        Assert.Contains(r.Skipped, s => s.Sig == "REFR" && s.Reason.Contains("own record"));
        Assert.Contains(r.Skipped, s => s.Sig == "REFR" && s.Reason.Contains("deleted too"));
        Assert.Equal(3, r.Skipped.Count);
        Assert.Empty(r.BaseDiffers);

        // ONAM: U_Pop kept, U_Door, U_Actor and U_Haz added, sorted; U_Keep (persistent) not
        var onam = CleanHeaderTests.Onam(r.Output);
        Assert.Equal(new[] { ids["U_Pop"], ids["U_Door"], ids["U_Actor"], ids["U_Haz"] }.Order(), onam);
        Assert.Equal(3, r.OnamAdded.Count);
        Assert.Equal(Bytes.Items(input).Count, Bytes.Items(r.Output).Count);

        using var outMod = Read(r.Output, name, masters);
        var baseMod = masters.Open(Base);
        var player = new FormKey(ModKey.FromFileName(Base), Clean.PlayerLocal);
        foreach (var e in new[] { "U_Pop", "U_Door", "U_Keep", "U_Actor", "U_Haz" })
        {
            var o = outMod.EnumerateMajorRecords().Single(x => x.EditorID == e);
            var m = baseMod.EnumerateMajorRecords().Single(x => x.EditorID == e);
            var (oEp, oPos) = Placed(o);
            var (_, mPos) = Placed(m);
            Assert.False(o.IsDeleted, e);
            Assert.Equal(Clean.DisabledFlag, (uint)o.MajorRecordFlagsRaw & Clean.DisabledFlag);
            Assert.Equal((uint)m.MajorRecordFlagsRaw & Clean.PersistentFlag, (uint)o.MajorRecordFlagsRaw & Clean.PersistentFlag);
            Assert.Equal(player, oEp!.Reference.FormKey);
            Assert.Equal(EnableParent.Flag.SetEnableStateToOppositeOfParent, oEp.Flags);
            Assert.Equal(mPos.X, oPos.X);
            Assert.Equal(mPos.Y, oPos.Y);
            Assert.Equal(e == "U_Keep" ? mPos.Z : Clean.HiddenZ, oPos.Z);
        }
        Assert.Null(outMod.EnumerateMajorRecords<IPlacedObjectGetter>().Single(x => x.EditorID == "U_Door").TeleportDestination);
        Assert.Equal(baseMod.EnumerateMajorRecords<IPlacedObjectGetter>().Single(x => x.EditorID == "U_Pop").Base.FormKey,
                     outMod.EnumerateMajorRecords<IPlacedObjectGetter>().Single(x => x.EditorID == "U_Pop").Base.FormKey);

        var outPath = Path.Combine(w.Dir, "udr-out-" + style + ".esm");
        File.WriteAllBytes(outPath, r.Output);
        var before = Checker.Run(new Options { Plugin = path, DataDir = w.Dir, DataIsOwnFolder = true, MastersDirs = [w.Dir], NoAssets = true, MaxPerCheck = int.MaxValue });
        var after = Checker.Run(new Options { Plugin = outPath, DataDir = w.Dir, DataIsOwnFolder = true, MastersDirs = [w.Dir], NoAssets = true, MaxPerCheck = int.MaxValue });
        Assert.Contains(before.Findings, f => f.Text.StartsWith("5 deleted REFR"));
        Assert.Contains(after.Findings, f => f.Text.StartsWith("2 deleted REFR"));   // the own ref and U_Gone
        Assert.DoesNotContain(after.Findings, f => f.Text.Contains("deleted ACHR") || f.Text.Contains("deleted PHZD"));
        Assert.Contains(after.Findings, f => f.Text.StartsWith("1 deleted NAVM"));
        Assert.True(before.Errors == after.Errors, string.Join(" | ", after.Findings.Where(f => f.Severity == "ERROR").Select(f => f.Check + ": " + f.Text)) + " || before: " + string.Join(" | ", before.Findings.Where(f => f.Severity == "ERROR").Select(f => f.Check + ": " + f.Text)));

        // a second run changes nothing; the ITM passes don't take the undeleted refs
        var again = Clean.UndeleteRefs(r.Output, name, masters);
        Assert.Empty(again.Undeleted);
        Assert.Same(r.Output, again.Output);
        // (U_Gone, deleted in the master as in the plugin, is an ITM and goes)
        var itms = Clean.RemoveItms(r.Output, name, masters).Removed.Select(x => x.FormKey).ToList();
        Assert.Empty(itms.Intersect(r.Undeleted.Select(u => u.FormKey)));
        Assert.Contains(itms, k => r.Skipped.Any(s => s.FormKey == k && s.Reason.Contains("deleted too")));
    }

    // 2. a master whose FormIDs the plugin writes another way (Starfield.esm is index 1 here, but writes itself as index 0).
    // 0.34.0 left every ref deleted ("would need its FormIDs renumbered"); 0.35.0 (fix 25) renumbers the links of each
    // master version (NAME; XESP and XTEL are rewritten or removed anyway): all 5 are undeleted with the master's bases,
    // and the whole run passes the three proofs.
    [Fact]
    public void Undelete_RenumbersAMasterWrittenAnotherWay()
    {
        using var w = new World();
        string[] two = [World.Full, Base];
        var (path, ids) = Build(w, "udr-renum", PluginStyle.Full, two);
        var input = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        using var set = Open(w, two);
        var udr = Clean.UndeleteRefs(input, name, set);
        Assert.Equal(["U_Actor", "U_Door", "U_Haz", "U_Keep", "U_Pop"], udr.Undeleted.Select(u => u.EditorId!).Order());
        Assert.Equal(5, udr.Renumbered.Count);
        Assert.DoesNotContain(udr.Skipped, s => s.Reason.Contains("renumbered"));

        // the bases as Mutagen reads them are the master's
        using (var outMod = Read(udr.Output, name, set))
        {
            var baseMod = set.Open(Base);
            foreach (var e in new[] { "U_Pop", "U_Door", "U_Keep" })
                Assert.Equal(baseMod.EnumerateMajorRecords<IPlacedObjectGetter>().Single(x => x.EditorID == e).Base.FormKey,
                             outMod.EnumerateMajorRecords<IPlacedObjectGetter>().Single(x => x.EditorID == e).Base.FormKey);
            Assert.Equal(baseMod.EnumerateMajorRecords<IPlacedNpcGetter>().Single().Base.FormKey, outMod.EnumerateMajorRecords<IPlacedNpcGetter>().Single().Base.FormKey);
            Assert.Equal(baseMod.EnumerateMajorRecords<IPlacedHazardGetter>().Single().Hazard.FormKey, outMod.EnumerateMajorRecords<IPlacedHazardGetter>().Single().Hazard.FormKey);
        }
        // stored: U_Pop's NAME at index 1 (Starfield.esm's place in this plugin)
        var rec = PluginEdit.Layout(udr.Output).Records.Single(x => x.FormId == ids["U_Pop"]);
        Assert.Equal(0x01u, BitConverter.ToUInt32(Subrecords.Parse(PluginEdit.Body(udr.Output, rec), out _).Single(f => f.Type == "NAME").Data) >> 24);

        // the whole run, proved
        var itm = Clean.RemoveItms(udr.Output, name, set);
        var mast = Clean.DropUnusedMasters(itm.Output, name, set);
        var h = Clean.FixHeader(input, mast.Output, name, set);
        var claims = CleanProof.Claims(path, itm, mast, set, udr);
        var o = CleanProof.Prove(path, h.Output, claims, w.Dir, [w.Dir], dataIsOwnFolder: true, Path.Combine(w.Sub("out-renum"), name));
        Assert.True(o.Failed == null, Shown(o));
        Assert.True(o.Kept);
    }

    // 3. a compressed deleted ref stays compressed (Choices made overnight: the input's Compressed flag is kept), and an
    // ONAM that didn't exist is made, right after the master list
    [Fact]
    public void Undelete_KeepsCompressedAndMakesAnOnam()
    {
        using var w = new World();
        var (path, ids) = Build(w, "udr-packed", PluginStyle.Full, One);
        var input = CleanHeaderTests.WithHeader(File.ReadAllBytes(path), []);
        input = PluginEdit.Rewrite(input, input[..(24 + (int)Bytes.U32(input, 4))], (rec, _) =>
            rec.FormId == ids["U_Pop"] ? new PluginEdit.RecordChange(rec.FormId, null) { Flags = rec.Flags | Flags.Compressed } : null);
        var name = Path.GetFileName(path);
        using var masters = Open(w, One);
        var r = Clean.UndeleteRefs(input, name, masters);
        var pop = Bytes.Items(r.Output).Single(i => !i.Group && Bytes.U32(r.Output, i.Off + 12) == ids["U_Pop"]);
        var flags = Bytes.U32(r.Output, pop.Off + 8);
        Assert.Equal(Flags.Compressed, flags & Flags.Compressed);
        Assert.Equal(0u, flags & Flags.Deleted);
        var fields = CleanHeaderTests.Fields(r.Output);
        var at = fields.FindIndex(f => f.Type == "ONAM");
        Assert.Equal(fields.FindLastIndex(f => f.Type == "MAST") is var last && last + 1 < fields.Count && fields[last + 1].Type == "DATA" ? last + 2 : last + 1, at);
        Assert.Equal(4, CleanHeaderTests.Onam(r.Output).Count);
        using var outMod = Read(r.Output, name, masters);
        Assert.Equal(Clean.HiddenZ, outMod.EnumerateMajorRecords<IPlacedObjectGetter>().Single(x => x.EditorID == "U_Pop").Position.Z);
    }

    // ---- the proofs (NOTES "(f)" > Proofs > Changed, and check's deleted counts) ----

    /// <summary>The four fixes in order on the test plugin, then the three proofs into out-&lt;file&gt;\ (corrupt, when
    /// given, changes the bytes before they are written). Returns the outcome and the refs' stored FormIDs.</summary>
    static (CleanProofOutcome Outcome, Dictionary<string, uint> Ids, string Keep, UdrFix Udr) CleanAndProve(World w, string file, PluginStyle style, Func<byte[], byte[]>? corrupt = null)
    {
        var (path, ids) = Build(w, file, style, One);
        var input = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        using var set = Open(w, One);
        var udr = Clean.UndeleteRefs(input, name, set);
        var itm = Clean.RemoveItms(udr.Output, name, set);
        var mast = Clean.DropUnusedMasters(itm.Output, name, set);
        var h = Clean.FixHeader(input, mast.Output, name, set);
        var claims = CleanProof.Claims(path, itm, mast, set, udr);
        var keep = Path.Combine(w.Sub("out-" + file), name);
        EditProof.CorruptForTest = corrupt;
        try { return (CleanProof.Prove(path, h.Output, claims, w.Dir, [w.Dir], dataIsOwnFolder: true, keep), ids, keep, udr); }
        finally { EditProof.CorruptForTest = null; }
    }

    static string Shown(CleanProofOutcome o) => string.Join("\n", o.Proof.Select(p => $"{p.Name}: {p.Passed} {p.Reason}"));

    /// <summary>The offset of a record's stored header in the bytes, by its stored FormID.</summary>
    static long At(byte[] b, uint stored) => Bytes.Items(b).Single(i => !i.Group && Bytes.U32(b, i.Off + 12) == stored).Off;

    /// <summary>The offset of a field's data inside an uncompressed record at off.</summary>
    static int FieldData(byte[] b, long off, string type)
    {
        int p = (int)off + 24, end = p + (int)Bytes.U32(b, off + 4);
        while (p + 6 <= end)
        {
            var t = Encoding.ASCII.GetString(b, p, 4);
            int size = Bytes.U16(b, p + 4);
            if (t == type) return p + 6;
            p += 6 + size;
        }
        throw new InvalidOperationException($"no {type} in the record at {off}");
    }

    static byte[] Patch(byte[] b, Action<byte[]> edit) { var c = (byte[])b.Clone(); edit(c); return c; }

    // 4. the whole run (undelete, ITMs, masters, header) passes all three proofs and is kept; check's deleted counts
    // dropped by exactly what was fixed (the diff proof's line names the undeleted refs)
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Proofs_PassOnAnUndeletedPlugin(PluginStyle style)
    {
        using var w = new World();
        var (o, _, keep, udr) = CleanAndProve(w, "proof-" + style, style);
        Assert.True(o.Failed == null, Shown(o));
        Assert.True(o.Kept);
        Assert.True(File.Exists(keep));
        Assert.Equal(5, udr.Undeleted.Count);
        Assert.Contains("5 records undeleted (each re-proved)", o.Proof.Single(p => p.Name == "diff").Reason);
    }

    // 5. each new rule fails on a deliberate bad write, and nothing is kept: Z left at the master's, the enable parent's
    // flags, Initially Disabled not set, an added ONAM entry lost, an XESP unused byte changed (only the raw rule sees
    // it), and an undeleted ref written back as the deleted stub (diff and check's deleted count both catch it)
    [Theory]
    [InlineData("z")]
    [InlineData("xesp-flags")]
    [InlineData("not-disabled")]
    [InlineData("onam")]
    [InlineData("xesp-unused")]
    [InlineData("still-deleted")]
    public void Proofs_FailOnABadUndelete(string how)
    {
        using var w = new World();
        Dictionary<string, uint>? ids = null;
        byte[]? stub = null;
        byte[] Corrupt(byte[] b) => how switch
        {
            "z" => Patch(b, c => BinaryPrimitives.WriteSingleLittleEndian(c.AsSpan(FieldData(c, At(c, ids!["U_Door"]), "DATA") + 8), 6f)),
            "xesp-flags" => Patch(b, c => c[FieldData(c, At(c, ids!["U_Actor"]), "XESP") + 4] = 3),
            "not-disabled" => Patch(b, c => Bytes.SetU32(c, At(c, ids!["U_Haz"]) + 8, Bytes.U32(c, At(c, ids!["U_Haz"]) + 8) & ~Clean.DisabledFlag)),
            "onam" => CleanHeaderTests.WithHeader(b, CleanHeaderTests.Onam(b).Where(v => v != ids!["U_Door"]).ToArray()),
            "xesp-unused" => Patch(b, c => c[FieldData(c, At(c, ids!["U_Pop"]), "XESP") + 6] = 7),
            _ => PluginEdit.Rewrite(b, b[..(24 + (int)Bytes.U32(b, 4))], (rec, _) =>
                rec.FormId == ids!["U_Keep"] ? new PluginEdit.RecordChange(rec.FormId, null) { Replace = stub, Flags = (rec.Flags | Flags.Deleted) & ~Clean.DisabledFlag } : null),
        };
        // the stored IDs are known once the plugin is built; Build is deterministic, so a first build gives them
        using (var w0 = new World())
        {
            var (p0, i0) = Build(w0, "ids", PluginStyle.Full, One);
            ids = i0;
            var b0 = File.ReadAllBytes(p0);
            stub = PluginEdit.Body(b0, PluginEdit.Layout(b0).Records.Single(r => r.FormId == i0["U_Keep"]));
        }
        var (o, _, keep, _) = CleanAndProve(w, "bad-" + how, PluginStyle.Full, Corrupt);
        Assert.False(o.Kept);
        Assert.False(File.Exists(keep));
        var diff = o.Proof.Single(p => p.Name == "diff");
        Assert.False(diff.Passed, Shown(o));
        var expected = how switch
        {
            "z" => "Z is 6",
            "xesp-flags" => "enable parent",
            "not-disabled" => "record flags",
            "onam" => "ONAM lacks",
            "xesp-unused" => "XESP's unused bytes",
            _ => "reads the same as the input",
        };
        Assert.Contains(expected, diff.Reason);
        if (how == "still-deleted")
            Assert.Contains("deleted REFR", o.Proof.Single(p => p.Name == "check").Reason);
    }
}
