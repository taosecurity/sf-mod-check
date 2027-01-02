// `clean` (0.34.0), plan step B5 follow-up part 3 (relay-0.34.0-beyond step 7): fix 2's two real causes of a failed diff
// proof in a real 157-plugin load order. Every plugin is made up.
//   1. The plugin keeps its deleted copy of a ref in another cell than its master (two real city mods:
//      exterior refs moved to a neighbouring cell, then deleted). Fix 2, as xEdit, undeletes it where it is; the proof
//      looked for the master version only in the plugin's cell and failed ("no master holds a version of it that isn't
//      deleted"). Now it looks in the cell the masters hold it in.
//   2. A light or medium master writes its own records with a full index in its own file (01000D87 in a real light master,
//      for one), which the plugin reads as another file (its own, or its second full master). Fix 2 copied such a body
//      unchanged (in two real plugins); 0.34.0 left the ref deleted ("would need its FormIDs renumbered"), and 0.35.0
//      (fix 25) renumbers the values Mutagen reads as links (tests 2 to 2d).
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class CleanUdrMastersTests
{
    const string Base = CleanUdrTests.Base;
    const string Second = "UdrSecond.esm";
    const string Self = "SfmUdrM.esm";
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    static CellBlock Block(params Cell[] cells) => new()
    {
        BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
        SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [.. cells] }],
    };

    /// <summary>The made-up Starfield.esm: MISC M_Misc and two interior cells, M_CellA with M_Moved and M_Stay
    /// (temporary REFRs) and M_CellB with M_Other.</summary>
    static void BaseMaster(World w)
    {
        var m = Plugin.New(Base, PluginStyle.Full, "test", "made-up master with two cells");
        var misc = m.MiscItems.AddNew("M_Misc");
        var a = new Cell(m) { EditorID = "M_CellA" };
        var b = new Cell(m) { EditorID = "M_CellB" };
        a.Temporary.Add(new PlacedObject(m) { EditorID = "M_Moved", Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(1, 2, 3) });
        a.Temporary.Add(new PlacedObject(m) { EditorID = "M_Stay", Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(4, 5, 6) });
        b.Temporary.Add(new PlacedObject(m) { EditorID = "M_Other", Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(7, 8, 9) });
        m.Cells.Add(Block(a, b));
        using var g = new GameData(w.Dir);
        PluginWriter.Write(m, w.Dir, g, NoGap);
    }

    /// <summary>A second master on Starfield.esm in the given style: its own MISC S_Misc and its own cell S_Cell with
    /// S_Ref (base S_Misc, so the ref's NAME is one of the master's own FormIDs). Mutagen writes a light or medium
    /// plugin's own IDs FE or FD style; the Creation Kit writes them with a full index (01000D87 and 010061B2
    /// in two real masters), so S_Ref's NAME is rewritten that way, as the real files have it.</summary>
    static void SecondMaster(World w, PluginStyle style, bool cellIdInX = false, uint ownIndex = 1, bool miscPastEnd = false)
    {
        using (var g = new GameData(w.Dir))
        {
            g.Open(Base);
            var m = Plugin.New(Second, style, "test", "made-up second master with its own ref");
            var misc = m.MiscItems.AddNew("S_Misc");
            var c = new Cell(m) { EditorID = "S_Cell" };
            // cellIdInX: position X holds the bits of S_Cell's FormID as the Creation Kit writes it in a light or medium
            // master (index 01): a number Mutagen reads as a float, which names a real record
            var x = cellIdInX ? BitConverter.Int32BitsToSingle((int)(0x01000000u | c.FormKey.ID)) : 1;
            c.Temporary.Add(new PlacedObject(m) { EditorID = "S_Ref", Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(x, 1, 1) });
            m.Cells.Add(Block(c));
            PluginWriter.Write(m, w.Dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base)] });
        }
        if (style == PluginStyle.Full) return;
        var path = Path.Combine(w.Dir, Second);
        var bytes = File.ReadAllBytes(path);
        int changed = 0;
        bytes = PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, stored) =>
        {
            // miscPastEnd: S_Misc's own FormID stored at ownIndex too, as fix 12's real plugin stores its own records
            if (miscPastEnd && rec.Sig == "MISC") return new PluginEdit.RecordChange((ownIndex << 24) | (rec.FormId >> 24 == 0xFE ? rec.FormId & 0xFFF : rec.FormId & 0xFFFF), null);
            if (rec.Sig != "REFR") return null;
            var fields = Subrecords.Parse(PluginEdit.Body(bytes, rec), out _);
            var i = fields.FindIndex(f => f.Type == "NAME");
            var v = BitConverter.ToUInt32(fields[i].Data);
            var local = v >> 24 == 0xFE ? v & 0xFFF : v >> 24 == 0xFD ? v & 0xFFFF : throw new InvalidOperationException($"S_Ref's NAME is {v:X8}, not FE or FD style");
            // index 1: past its one full master, itself; ownIndex 2: past the end of its list (a HITME, as fix 12's real
            // plugin writes its own records), which xEdit and Mutagen also read as the master itself
            fields[i] = ("NAME", BitConverter.GetBytes((ownIndex << 24) | local));
            changed++;
            return new PluginEdit.RecordChange(rec.FormId, null) { Replace = PluginEdit.PackFields(fields) };
        });
        Assert.Equal(1, changed);
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>The test plugin from its cells (copies of the masters' cells, changed by build), with every ref deleted
    /// as the Creation Kit stores it (Deleted set, NAME the only field) and every temporary ref in ONAM.</summary>
    static (string Path, Dictionary<string, uint> Ids) MakePlugin(World w, string file, string[] masters, Func<GameData, StarfieldMod, Cell[]> build)
    {
        using var g = new GameData(w.Dir);
        foreach (var m in masters) g.Open(m);
        var mod = Plugin.New(Self, PluginStyle.Full, "test", "clean undelete masters test plugin");
        mod.Cells.Add(Block(build(g, mod)));
        var dir = w.Sub("build-" + file);
        PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = masters.Select(m => ModKey.FromFileName(m)).ToList() });
        var bytes = File.ReadAllBytes(Path.Combine(dir, Self));
        var ids = new Dictionary<string, uint>();
        bytes = PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, stored) =>
        {
            if (!Clean.RefSigs.Contains(rec.Sig)) return null;
            var fields = Subrecords.Parse(PluginEdit.Body(bytes, rec), out _);
            ids[Encoding.UTF8.GetString(fields.Single(f => f.Type == "EDID").Data).TrimEnd('\0')] = rec.FormId;
            return new PluginEdit.RecordChange(rec.FormId, null) { Replace = PluginEdit.PackFields(fields.Where(f => f.Type == "NAME")), Flags = rec.Flags | Flags.Deleted };
        });
        bytes = CleanHeaderTests.WithHeader(bytes, ids.Values.Order().ToArray());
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

    /// <summary>Fix 2, the ITM passes, fix 3 and fix 4, then the three proofs (as CleanUdrTests.CleanAndProve).</summary>
    static (CleanProofOutcome Outcome, UdrFix Udr, string Keep) CleanAndProve(World w, string path, string[] masters)
    {
        var input = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        using var set = Open(w, masters);
        var udr = Clean.UndeleteRefs(input, name, set);
        var itm = Clean.RemoveItms(udr.Output, name, set);
        var mast = Clean.DropUnusedMasters(itm.Output, name, set);
        var h = Clean.FixHeader(input, mast.Output, name, set);
        var claims = CleanProof.Claims(path, itm, mast, set, udr);
        var keep = Path.Combine(w.Sub("out-" + name), name);
        return (CleanProof.Prove(path, h.Output, claims, w.Dir, [w.Dir], dataIsOwnFolder: true, keep), udr, keep);
    }

    static string Shown(CleanProofOutcome o) => string.Join("\n", o.Proof.Select(p => $"{p.Name}: {p.Passed} {p.Reason}"));

    // 1. M_Moved's deleted copy sits in M_CellB in the plugin, in M_CellA in the master. Fix 2 undeletes it in M_CellB
    // (as xEdit) from the master's version; the diff proof finds that version in M_CellA and passes; the file is kept.
    // On the code before this step the proof failed: "PlacedObject [...] was undeleted, but no master holds a version of
    // it that isn't deleted".
    [Fact]
    public void Proof_FindsTheMasterVersionInAnotherCell()
    {
        using var w = new World();
        BaseMaster(w);
        string[] one = [Base];
        var (path, _) = MakePlugin(w, "moved", one, (g, mod) =>
        {
            var cells = g.Open(Base).EnumerateMajorRecords<ICellGetter>().ToList();
            var a = (Cell)cells.Single(c => c.EditorID == "M_CellA").DeepCopy();
            var b = (Cell)cells.Single(c => c.EditorID == "M_CellB").DeepCopy();
            var moved = a.Temporary.Single(r => r.EditorID == "M_Moved");
            a.Temporary.Remove(moved);
            b.Temporary.Add(moved);
            return [a, b];
        });
        var (o, udr, keep) = CleanAndProve(w, path, one);
        Assert.Equal(["M_Moved", "M_Other", "M_Stay"], udr.Undeleted.Select(u => u.EditorId!).Order());
        Assert.True(o.Failed == null, Shown(o));
        Assert.True(o.Kept);
        Assert.True(File.Exists(keep));

        // the undeleted M_Moved is in M_CellB, with the master's X and Y
        using var set = Open(w, one);
        using var outMod = StarfieldMod.CreateFromBinaryOverlay(keep, StarfieldRelease.Starfield, set.ReadParams());
        var cellB = outMod.EnumerateMajorRecords<ICellGetter>().Single(c => c.EditorID == "M_CellB");
        var r = cellB.Temporary.OfType<IPlacedObjectGetter>().Single(x => x.EditorID == "M_Moved");
        Assert.False(r.IsDeleted);
        Assert.Equal(new P3Float(1, 2, Clean.HiddenZ), r.Position);
    }

    /// <summary>0.37.0: Mutagen takes a snap link's count for a link into the first master, and doesn't list a snap link in the full form or a
    /// navmesh spline's references. With the masters the other way round in the plugin every number of S_Ref moves, and the counts stay.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Undelete_RenumbersTheLinksMutagenMissesAndNoCount(PluginStyle style)
    {
        using var w = new World();
        BaseMaster(w);
        SecondMaster(w, style);
        var second = Path.Combine(w.Dir, Second);
        var raw = RawPlugin.Read(second);
        var of = raw.Records().Single(r => r.Type == "REFR");
        var misc = 0x01000000u | raw.Records().Single(r => r.Type == "MISC").FormId & 0xFFF;
        var subs = of.Subrecords();
        subs.Insert(1, ("XSL1", [.. BitConverter.GetBytes(1), .. BitConverter.GetBytes(misc), .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(9), .. BitConverter.GetBytes(8)]));
        subs.Insert(1, ("XNSE", HiddenLinksTests.Spline(("Start", misc), ("End", 0x800))));
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [of.FormId] = of.WithSubrecords(subs) });
        raw.Write(second);
        string[] two = [Second, Base];
        var (path, ids) = MakePlugin(w, "hidden-" + style, two, (g, mod) => [(Cell)g.Open(Second).EnumerateMajorRecords<ICellGetter>().Single().DeepCopy()]);
        var (o, udr, keep) = CleanAndProve(w, path, two);
        Assert.True(o.Failed == null, Shown(o) + string.Join("\n", udr.Skipped));
        var bytes = File.ReadAllBytes(keep);
        var fields = Subrecords.Parse(PluginEdit.Body(bytes, PluginEdit.Layout(bytes).Records.Single(x => x.FormId == ids["S_Ref"])), out _);
        var (now, master) = (misc & 0xFFF | style switch { PluginStyle.Light => 0xFE000000u, PluginStyle.Medium => 0xFD000000u, _ => 0u }, style == PluginStyle.Full ? 0x01000800u : 0x800u);
        Assert.Equal([1, now, 1, 9, 8], Enumerable.Range(0, 5).Select(i => BitConverter.ToUInt32(fields.Single(f => f.Type == "XSL1").Data, i * 4)));
        Assert.Equal(HiddenLinksTests.Spline(("Start", now), ("End", master)), fields.Single(f => f.Type == "XNSE").Data);
    }

    /// <summary>0.37.0: a line's voice file number has its plugin's place in the master list, which moves when an unused master goes.</summary>
    [Fact]
    public void A_dropped_master_moves_the_place_in_a_voice_file_number()
    {
        using var w = new World();
        BaseMaster(w);
        SecondMaster(w, PluginStyle.Full);
        using (var g = new GameData(w.Dir))
        {
            foreach (var m in new[] { Base, Second }) g.Open(m);
            var mod = Plugin.New(Self, PluginStyle.Full, "test", "a line and an unused master");
            var quest = mod.Quests.AddNew("Q");
            var topic = new DialogTopic(mod) { EditorID = "T", Quest = quest.ToLink<IQuestGetter>() };
            quest.DialogTopics.Add(topic);
            topic.Responses.Add(new DialogResponses(mod) { EditorID = "L", Responses = { new DialogResponse { ResponseText = "Words.", WEMFile = 0x02ABCDEF } } });
            PluginWriter.Write(mod, w.Sub("in"), g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base), ModKey.FromFileName(Second)] });
        }
        var path = Path.Combine(w.Dir, Self);
        File.Copy(Path.Combine(w.Dir, "in", Self), path);
        var (o, _, keep) = CleanAndProve(w, path, [Base, Second]);
        Assert.True(o.Failed == null, Shown(o));
        Assert.Empty(GameData.HeaderMasters(keep));   // it uses neither
        Assert.Equal(0x00ABCDEFu, BitConverter.ToUInt32(RawPlugin.Read(keep).Records().Single(r => r.Type == "INFO").Subrecords().Single(f => f.Sig == "TRDA").Data, 4));
    }

    // 2. a deleted ref of the second master, whose NAME is one of that master's own records. A full second master writes
    // its IDs as the plugin does (index 1 here and there): S_Ref is undeleted with S_Misc as its base, and kept. A light or
    // medium one writes its own records as index 01 in its own file, which the plugin reads as itself. 0.34.0 left S_Ref
    // deleted ("would need its FormIDs renumbered"); 0.35.0 (fix 25) renumbers its NAME to the plugin's FE or FD style,
    // undeletes it with S_Misc as its base, and every proof passes. On the code before fix 25 the light and medium cases
    // failed: S_Ref wasn't undeleted.
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Undelete_RenumbersALightOrMediumMastersOwnIds(PluginStyle style)
    {
        using var w = new World();
        BaseMaster(w);
        SecondMaster(w, style);
        string[] two = [Base, Second];
        var (path, ids) = MakePlugin(w, "second-" + style, two, (g, mod) =>
        [
            (Cell)g.Open(Second).EnumerateMajorRecords<ICellGetter>().Single().DeepCopy(),
            (Cell)g.Open(Base).EnumerateMajorRecords<ICellGetter>().Single(c => c.EditorID == "M_CellA").DeepCopy(),
        ]);
        var (o, udr, keep) = CleanAndProve(w, path, two);
        Assert.True(o.Failed == null, Shown(o));
        Assert.True(o.Kept);
        Assert.Contains(udr.Undeleted, u => u.EditorId == "M_Stay");   // Starfield.esm is index 0 everywhere
        Assert.Contains(udr.Undeleted, u => u.EditorId == "S_Ref");
        Assert.DoesNotContain(udr.Skipped, s => s.FormKey.Contains(Second, StringComparison.OrdinalIgnoreCase));
        using var set = Open(w, two);
        using var outMod = StarfieldMod.CreateFromBinaryOverlay(keep, StarfieldRelease.Starfield, set.ReadParams());
        var misc = set.Open(Second).MiscItems.Single().FormKey;
        var r = outMod.EnumerateMajorRecords<IPlacedObjectGetter>().Single(x => x.EditorID == "S_Ref");
        Assert.Equal(misc, r.Base.FormKey);
        Assert.False(r.IsDeleted);

        // stored: the base as the plugin writes Second (its index 1 full, or index 0 of its medium or light list)
        var bytes = File.ReadAllBytes(keep);
        var rec = PluginEdit.Layout(bytes).Records.Single(x => x.FormId == ids["S_Ref"]);
        var name = BitConverter.ToUInt32(Subrecords.Parse(PluginEdit.Body(bytes, rec), out _).Single(f => f.Type == "NAME").Data);
        var local = misc.ID;
        Assert.Equal(style switch { PluginStyle.Light => 0xFE000000u | local, PluginStyle.Medium => 0xFD000000u | local, _ => 0x01000000u | local }, name);
        if (style == PluginStyle.Full) Assert.Empty(udr.Renumbered);
        else Assert.Single(udr.Renumbered);
    }

    // 2e. code review round 1 (0.35.0 public): a light or medium master that writes its own record past the end of its
    // master list (02xxxxxx with one full master; a HITME, which xEdit and Mutagen read as the master itself). Fix 25
    // took such a value for "names no file" and copied it unchanged, so the plugin read it as itself: the diff proof
    // failed and nothing was kept. Now it is renumbered as the master's own record, S_Ref is undeleted with S_Misc as its
    // base, and the run is kept.
    // miscPastEnd (code review round 2): S_Misc itself is stored past the end too. The check for a real record of the
    // master read its records with the plain decode, so S_Misc wasn't one, the body was copied unchanged and nothing
    // was kept (failed before the fix).
    [Theory]
    [InlineData(PluginStyle.Medium, false)]
    [InlineData(PluginStyle.Light, false)]
    [InlineData(PluginStyle.Medium, true)]
    [InlineData(PluginStyle.Light, true)]
    public void Undelete_RenumbersAMastersIdPastItsMasterList(PluginStyle style, bool miscPastEnd)
    {
        using var w = new World();
        BaseMaster(w);
        SecondMaster(w, style, ownIndex: 2, miscPastEnd: miscPastEnd);
        string[] two = [Base, Second];
        var (path, ids) = MakePlugin(w, "hitme-" + style, two, (g, mod) =>
            [(Cell)g.Open(Second).EnumerateMajorRecords<ICellGetter>().Single().DeepCopy()]);
        var (o, udr, keep) = CleanAndProve(w, path, two);
        Assert.True(o.Failed == null, Shown(o));
        Assert.True(o.Kept);
        Assert.Contains(udr.Undeleted, u => u.EditorId == "S_Ref");
        Assert.Single(udr.Renumbered);
        using var set = Open(w, two);
        using var outMod = StarfieldMod.CreateFromBinaryOverlay(keep, StarfieldRelease.Starfield, set.ReadParams());
        var misc = set.Open(Second).MiscItems.Single().FormKey;
        Assert.Equal(misc, outMod.EnumerateMajorRecords<IPlacedObjectGetter>().Single(x => x.EditorID == "S_Ref").Base.FormKey);
        var bytes = File.ReadAllBytes(keep);
        var rec = PluginEdit.Layout(bytes).Records.Single(x => x.FormId == ids["S_Ref"]);
        var name = BitConverter.ToUInt32(Subrecords.Parse(PluginEdit.Body(bytes, rec), out _).Single(f => f.Type == "NAME").Data);
        Assert.Equal(style == PluginStyle.Light ? 0xFE000000u | misc.ID : 0xFD000000u | misc.ID, name);
    }

    // 2b. fix 25: a light second master's version of a Starfield.esm ref (an identical override) names only Starfield.esm,
    // index 0 in both files, so its body is copied as it is: M_Stay and M_Moved are undeleted from it, none renumbered.
    // On the code before fix 25 both were left deleted ("would need its FormIDs renumbered").
    [Fact]
    public void Undelete_CopiesALightMastersBodyThatNeedsNoRenumbering()
    {
        using var w = new World();
        BaseMaster(w);
        using (var g = new GameData(w.Dir))
        {
            var m = Plugin.New(Second, PluginStyle.Light, "test", "made-up light master that overrides a Starfield.esm cell");
            m.Cells.Add(Block((Cell)g.Open(Base).EnumerateMajorRecords<ICellGetter>().Single(c => c.EditorID == "M_CellA").DeepCopy()));
            PluginWriter.Write(m, w.Dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base)] });
        }
        string[] two = [Base, Second];
        var (path, _) = MakePlugin(w, "lightover", two, (g, mod) =>
            [(Cell)g.Open(Base).EnumerateMajorRecords<ICellGetter>().Single(c => c.EditorID == "M_CellA").DeepCopy()]);
        var (o, udr, _) = CleanAndProve(w, path, two);
        Assert.True(o.Failed == null, Shown(o));
        Assert.True(o.Kept);
        Assert.Equal(["M_Moved", "M_Stay"], udr.Undeleted.Select(u => u.EditorId!).Order());
        Assert.All(udr.Undeleted, u => Assert.Equal(Second, u.Source));
        Assert.Empty(udr.Renumbered);
        Assert.Empty(udr.Skipped);
    }

    // 2c. fix 25's refusal: S_Ref's position X holds the bits of a real record's FormID of the light master (S_Cell,
    // written 01xxxxxx), which the plugin would write another way, and Mutagen reads it as a float, not a link. It can't be
    // told whether it is a FormID, so S_Ref stays deleted with why, and the rest of the run is kept.
    [Fact]
    public void Undelete_LeavesARefWithAnUnreadIdLookalike()
    {
        using var w = new World();
        BaseMaster(w);
        SecondMaster(w, PluginStyle.Light, cellIdInX: true);
        string[] two = [Base, Second];
        var (path, ids) = MakePlugin(w, "lookalike", two, (g, mod) =>
            [(Cell)g.Open(Second).EnumerateMajorRecords<ICellGetter>().Single().DeepCopy()]);
        var (o, udr, keep) = CleanAndProve(w, path, two);
        Assert.True(o.Failed == null, Shown(o));
        Assert.DoesNotContain(udr.Undeleted, u => u.EditorId == "S_Ref");
        Assert.Contains(udr.Skipped, s => s.Reason.Contains("doesn't read it as a link") && s.Reason.Contains("DATA"));
        var stored = PluginEdit.Layout(udr.Output).Records.Single(r => r.FormId == ids["S_Ref"]);
        Assert.NotEqual(0u, stored.Flags & Flags.Deleted);
    }

    // 2d. the proof's rule (fix 25): a field may differ from the master's only in values re-encoded for the plugin.
    [Fact]
    public void Proof_AcceptsOnlyRenumberedIds()
    {
        var plugin = new IdMap(Self, Style.Full, [(Base, Style.Full), (Second, Style.Light)]);
        var styles = (string f) => f == Second ? Style.Light : Style.Full;
        var recode = new IdRecode(new IdMap(Second, Style.Light, [(Base, Style.Full)]), plugin, styles);
        Assert.Equal(0xFE000D87u, recode.Recode(0x01000D87));   // the light master's own record, full index in its own file
        Assert.Equal(0x00012345u, recode.Recode(0x00012345));   // Starfield.esm, index 0 in both
        Assert.Null(recode.Recode(0x01001D87));                 // doesn't fit a light file's 12 bits
        Assert.Equal(0xFE000D87u, recode.Recode(0x02000D87));   // past the end of its list: the master itself, as Mutagen reads it
        var mediumPlugin = new IdMap(Self, Style.Full, [(Base, Style.Full), (Second, Style.Medium)]);
        Assert.Equal(0xFD00A6BEu, new IdRecode(new IdMap(Second, Style.Medium, [(Base, Style.Full)]), mediumPlugin, f => f == Second ? Style.Medium : Style.Full).Recode(0x0100A6BE));

        byte[] F(params uint[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();
        Assert.True(CleanRenumber.OnlyRenumbered(F(7, 0x01000D87), F(7, 0xFE000D87), recode));
        Assert.False(CleanRenumber.OnlyRenumbered(F(7, 0x01000D87), F(7, 0xFE000D88), recode));   // another record
        Assert.False(CleanRenumber.OnlyRenumbered(F(7, 0x01000D87), F(8, 0xFE000D87), recode));   // a value changed too
        Assert.False(CleanRenumber.OnlyRenumbered(F(7, 0x01000D87), F(7, 0xFE000D87), null));
        Assert.False(CleanRenumber.OnlyRenumbered(F(0x00012345), F(0x00012346), recode));
        // the whole raw rule: the NAME renumbered passes only with the proof's re-encoding
        Assert.Null(CleanProof.RawUndeleteProblem("REFR", Body(0xFE000D87), Body(0x01000D87), true, recode));
        Assert.Equal("its NAME field changed", CleanProof.RawUndeleteProblem("REFR", Body(0xFE000D87), Body(0x01000D87), true));
        Assert.StartsWith("its NAME field changed", CleanProof.RawUndeleteProblem("REFR", Body(0xFE000D88), Body(0x01000D87), true, recode));
    }

    // 2f. code review round 2 (0.35.0 public): a value past the end of the master's list that Mutagen doesn't read as a
    // link is a number (bytes inside a position's floats, such as 6000C2E1 at byte 6 of a real ref's DATA), not a
    // FormID: Mutagen reads a real past-end FormID as the master itself, so it would be one of the links. Round 1 made
    // such values name the master, and nine and eleven refs of two real plugins were left deleted ("Mutagen doesn't read
    // it as a link"). Now they stay as they are and the link is renumbered (failed before the fix: null with that why).
    [Fact]
    public void Fields_PastEndNumberThatIsNoLink_Stays()
    {
        var plugin = new IdMap(Self, Style.Full, [(Base, Style.Full), (Second, Style.Light)]);
        var recode = new IdRecode(new IdMap(Second, Style.Light, [(Base, Style.Full)]), plugin, f => f == Second ? Style.Light : Style.Full);
        byte[] F(params uint[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();
        var links = new HashSet<(string, uint)> { (Second.ToLowerInvariant(), 0xD87) };
        List<(string, byte[])> fields = [("NAME", F(0x01000D87)), ("DATA", F(0x60000D88, 0))];
        var got = CleanRenumber.Fields("REFR", fields, recode, links, (file, _) => file.Equals(Second, StringComparison.OrdinalIgnoreCase), CleanRenumber.Rewritten, out var count, out var why);
        Assert.True(got != null, why);
        Assert.Equal(1, count);
        Assert.Equal(F(0xFE000D87), got![0].Item2);
        Assert.Equal(F(0x60000D88, 0), got[1].Item2);
        // a value inside the list that names a real record and isn't a link is still a refusal
        Assert.Null(CleanRenumber.Fields("REFR", [("NAME", F(0x01000D87)), ("DATA", F(0x01000D88))], recode, links, (file, _) => file.Equals(Second, StringComparison.OrdinalIgnoreCase), CleanRenumber.Rewritten, out _, out var why2));
        Assert.Contains("Mutagen doesn't read it as a link", why2);
    }

    static byte[] Body(uint name) => PluginEdit.PackFields([("NAME", BitConverter.GetBytes(name)), ("XESP", new byte[8] { 0x14, 0, 0, 0, 1, 0, 0, 0 })]);

    // 4. B11 (code-review round 1, finding 4): a plugin without Starfield.esm among its masters can't name the player,
    // XESP's enable parent. The code before wrote 00000014, which that plugin reads as its first master's 000014 (here
    // UdrNoGame.esm), and the proof checked only the local ID, so the ref was undeleted with a wrong parent and kept.
    // Now it stays deleted with why.
    [Fact]
    public void Undelete_NeedsStarfieldEsmForThePlayer()
    {
        using var w = new World();
        const string other = "UdrNoGame.esm";
        var m = Plugin.New(other, PluginStyle.Full, "test", "made-up master that isn't Starfield.esm");
        var misc = m.MiscItems.AddNew("N_Misc");
        var c = new Cell(m) { EditorID = "N_Cell" };
        c.Temporary.Add(new PlacedObject(m) { EditorID = "N_Ref", Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(1, 2, 3) });
        m.Cells.Add(Block(c));
        using (var g = new GameData(w.Dir)) PluginWriter.Write(m, w.Dir, g, NoGap);
        string[] one = [other];
        var (path, ids) = MakePlugin(w, "nogame", one, (g, mod) => [(Cell)g.Open(other).EnumerateMajorRecords<ICellGetter>().Single().DeepCopy()]);
        var (o, udr, _) = CleanAndProve(w, path, one);
        Assert.True(o.Failed == null, Shown(o));
        Assert.Empty(udr.Undeleted);
        Assert.Contains(udr.Skipped, s => s.Reason.Contains("Starfield.esm"));
        var stored = PluginEdit.Layout(udr.Output).Records.Single(r => r.FormId == ids["N_Ref"]);
        Assert.NotEqual(0u, stored.Flags & Flags.Deleted);
    }

    // 5. Code review round 4 (finding 1): a master that was cleaned before (xEdit's QAC or clean) already holds the
    // vanilla refs undeleted and disabled. A plugin on it that deletes the same refs gets them rebuilt by fix 2 from that
    // master's copy, which gives the same bytes and flags, so the ITM passes remove them. The code before claimed each both
    // as "undeleted" and as an ITM: the ITM proof read the deleted stub ("its record flags differ") and nothing was kept.
    // Now the stub's removal is claimed as a deleted record whose master version comes back: the run is kept, the refs
    // are gone from the plugin (the master's disabled copies stand) and none is counted as undeleted.
    [Fact]
    public void Command_KeepsAPluginWhoseMasterAlreadyDisablesTheRefs()
    {
        using var w = new World();
        using var outs = new World();   // the made-up Starfield.esm makes w.Dir a game folder, which clean never writes to
        BaseMaster(w);
        string[] one = [Base];
        const string cleaned = "UdrCleaned.esm";
        var cellA = (GameData g) => (Cell)g.Open(Base).EnumerateMajorRecords<ICellGetter>().Single(c => c.EditorID == "M_CellA").DeepCopy();
        var (masterPath, _) = MakePlugin(w, "UdrCleaned", one, (g, mod) => [cellA(g)]);
        using (var set = Open(w, one))
        {
            var u = Clean.UndeleteRefs(File.ReadAllBytes(masterPath), cleaned, set);
            Assert.Equal(["M_Moved", "M_Stay"], u.Undeleted.Select(x => x.EditorId!).Order());
            File.WriteAllBytes(masterPath, u.Output);
        }
        var (path, ids) = MakePlugin(w, "onclean", [Base, cleaned], (g, mod) => [cellA(g)]);

        var o = new StringWriter(); var e = new StringWriter();
        var x = CleanCommand.Run([path, "--data", w.Dir, "--quiet", "--out", outs.Sub("o")], "0.0.0", "", o, e);
        Assert.True(x == 0, o.ToString() + e.ToString());
        Assert.DoesNotContain("FAILED", o.ToString());
        var kept = Path.Combine(outs.Dir, "o", "onclean.esm");
        Assert.True(File.Exists(kept), o.ToString());
        var stored = PluginEdit.Layout(File.ReadAllBytes(kept)).Records.Select(r => r.FormId).ToHashSet();
        Assert.DoesNotContain(ids["M_Moved"], stored);
        Assert.DoesNotContain(ids["M_Stay"], stored);
        Assert.DoesNotContain("deleted refs undeleted and disabled: 2", o.ToString());
    }

    // 3. SameWriting itself: a light or medium master never writes its IDs the plugin's way (its own records carry a full
    // index in its own file); a full one does when its masters start the plugin's list.
    [Fact]
    public void SameWriting_NeedsAFullMaster()
    {
        var plugin = new IdMap(Self, Style.Full, [(Base, Style.Full), (Second, Style.Light)]);
        Assert.False(Clean.SameWriting(new IdMap(Second, Style.Light, [(Base, Style.Full)]), Second, Style.Light, plugin));
        var pluginM = new IdMap(Self, Style.Full, [(Base, Style.Full), (Second, Style.Medium)]);
        Assert.False(Clean.SameWriting(new IdMap(Second, Style.Medium, [(Base, Style.Full)]), Second, Style.Medium, pluginM));
        var pluginF = new IdMap(Self, Style.Full, [(Base, Style.Full), (Second, Style.Full)]);
        Assert.True(Clean.SameWriting(new IdMap(Second, Style.Full, [(Base, Style.Full)]), Second, Style.Full, pluginF));
        Assert.True(Clean.SameWriting(new IdMap(Base, Style.Full, []), Base, Style.Full, pluginF));
    }
}
