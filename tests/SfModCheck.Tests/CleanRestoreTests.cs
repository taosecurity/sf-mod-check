// `clean` (0.34.0), plan step B4: the opt-in fixes 5 (--restore-deleted) and 6 (--restore-navmesh), Clean.RestoreDeleted.
// Every plugin is made up: a made-up Starfield.esm holds a MISC used by a form list, a keyword, two topics with
// responses, a MISC deleted there too, and an interior cell with a navmesh; the test plugin deletes its copies of them as
// the Creation Kit stores a deleted record (Deleted set, the body emptied). Clean.RestoreDeleted is new in 0.34.0, so
// these tests don't build on the code before it.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class CleanRestoreTests
{
    const string Base = CleanUdrTests.Base;
    static readonly string[] One = [Base];
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Starfield.esm (made up): MISC R_Misc (in the form list R_List), keyword R_Kwd, MISC R_Gone (deleted in the
    /// master), the quest R_Quest with topics R_Topic (responses R_Info1, R_Info2) and R_Topic2 (response R_Info3), and an interior cell R_Cell
    /// with a navmesh.</summary>
    static void Master(World w)
    {
        var m = Plugin.New(Base, PluginStyle.Full, "test", "made-up master with records to delete");
        var misc = m.MiscItems.AddNew("R_Misc");
        var list = m.FormLists.AddNew("R_List");
        list.Items.Add(misc.ToLink<IStarfieldMajorRecordGetter>());
        m.Keywords.AddNew("R_Kwd");
        var gone = m.MiscItems.AddNew("R_Gone");
        gone.IsDeleted = true;
        var quest = m.Quests.AddNew("R_Quest");
        var t1 = new DialogTopic(m) { EditorID = "R_Topic", Quest = quest.ToLink<IQuestGetter>(), Category = DialogTopic.CategoryEnum.Misc, Subtype = DialogTopic.SubtypeEnum.Custom };
        t1.Responses.Add(new DialogResponses(m) { EditorID = "R_Info1" });
        t1.Responses.Add(new DialogResponses(m) { EditorID = "R_Info2" });
        var t2 = new DialogTopic(m) { EditorID = "R_Topic2", Quest = quest.ToLink<IQuestGetter>(), Category = DialogTopic.CategoryEnum.Misc, Subtype = DialogTopic.SubtypeEnum.Custom };
        t2.Responses.Add(new DialogResponses(m) { EditorID = "R_Info3" });
        quest.DialogTopics.Add(t1);
        quest.DialogTopics.Add(t2);
        var cell = new Cell(m) { EditorID = "R_Cell" };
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

    /// <summary>The test plugin: R_Misc, R_Kwd, R_Gone, R_Topic with both responses, R_Topic2 and the cell's navmesh
    /// deleted (Deleted set, body emptied); R_Info3 kept and changed (its EditorID), so R_Topic2 can't go; R_Cell
    /// overridden with its own new navmesh beside the deleted one; an own MISC R_Own deleted. ONAM lists the deleted
    /// navmesh. Returns the path and each record's stored FormID by EditorID ("NAVM" for the deleted navmesh).</summary>
    internal static (string Path, Dictionary<string, uint> Ids) Build(World w, string file, PluginStyle style)
    {
        Master(w);
        using var g = new GameData(w.Dir);
        var b = g.Open(Base);
        var mod = Plugin.New("SfmRestore.esm", style, "test", "clean restore test plugin");
        foreach (var x in b.MiscItems) mod.MiscItems.Add((MiscItem)x.DeepCopy());
        mod.Keywords.Add((Keyword)b.Keywords.Single().DeepCopy());
        var q = (Quest)b.Quests.Single().DeepCopy();   // the quest stays (not deleted): it holds the topics
        foreach (var r in q.DialogTopics.SelectMany(t => t.Responses).Where(r => r.EditorID == "R_Info3")) r.EditorID = "R_Info3Changed";
        mod.Quests.Add(q);
        mod.MiscItems.AddNew("R_Own");
        var cell = (Cell)b.EnumerateMajorRecords<ICellGetter>().Single().DeepCopy();
        cell.NavigationMeshes.Add(new NavigationMesh(mod));
        mod.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }],
        });
        var dir = w.Sub("build-" + file);
        PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base)] });
        var bytes = File.ReadAllBytes(Path.Combine(dir, "SfmRestore.esm"));
        var (_, _, _, records) = PluginEdit.Layout(bytes);
        var masterNavmesh = records.Where(r => r.Sig == "NAVM").Select(r => r.FormId).Min();   // the master's (index 0) sorts first

        // delete as the Creation Kit stores it: Deleted set, the body emptied
        var ids = new Dictionary<string, uint>();
        string[] delete = ["R_Misc", "R_Kwd", "R_Gone", "R_Topic", "R_Info1", "R_Info2", "R_Topic2", "R_Own"];
        bytes = PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, stored) =>
        {
            var eid = Subrecords.Parse(PluginEdit.Body(bytes, rec), out var _p).FirstOrDefault(f => f.Type == "EDID").Data is { } e ? System.Text.Encoding.UTF8.GetString(e).TrimEnd('\0') : null;
            if (eid == null && rec.Sig == "MISC") eid = "R_Gone";   // deleted in the master, so Mutagen copied it without its fields
            if (rec.Sig == "NAVM" && rec.FormId == masterNavmesh) eid = "NAVM";
            else if (rec.Sig == "NAVM") eid = "OwnNAVM";
            if (eid != null) ids[eid] = rec.FormId;
            if (eid == null || !(delete.Contains(eid) || eid == "NAVM")) return null;
            return new PluginEdit.RecordChange(rec.FormId, null) { Replace = [], Flags = rec.Flags | Flags.Deleted };
        });
        bytes = CleanHeaderTests.WithHeader(bytes, [ids["NAVM"]]);
        var final = Path.Combine(w.Dir, file + ".esm");
        File.WriteAllBytes(final, bytes);
        return (final, ids);
    }

    static MasterSet Open(World w)
    {
        var set = DataFolder.MastersFor(w.Dir);
        set.Open(Base);
        return set;
    }

    static IStarfieldModDisposableGetter Read(byte[] bytes, string name, MasterSet set) =>
        StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(bytes, writable: false), StarfieldRelease.Starfield, ModKey.FromFileName(name), set.ReadParams());

    // 1. both options: R_Misc, R_Kwd, the topic R_Topic with both its responses, and the master's navmesh are removed (the
    // navmesh with the own-navmesh warning). R_Topic2 is left deleted because its changed response stays; R_Gone (deleted in
    // the master too) is left to the ITM passes; the own deleted record and everything else are untouched.
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Restore_RemovesTheDeletedOverrides(PluginStyle style)
    {
        using var w = new World();
        var (path, ids) = Build(w, "restore-" + style, style);
        var input = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        using var set = Open(w);
        var r = Clean.RestoreDeleted(input, name, set, restoreRecords: true, restoreNavmesh: true);

        Assert.Equal(["DIAL", "INFO", "INFO", "KYWD", "MISC", "NAVM"], r.Restored.Select(x => x.Sig).Order(StringComparer.Ordinal));
        Assert.Equal(["R_Info1", "R_Info2", "R_Kwd", "R_Misc", "R_Topic"], r.Restored.Where(x => !x.Navmesh).Select(x => x.EditorId!).Order(StringComparer.Ordinal));
        Assert.All(r.Restored, x => Assert.Equal(Base, x.Source));
        var nav = Assert.Single(r.Restored, x => x.Navmesh);
        Assert.Contains("its own navmesh in this cell", nav.Warning);
        Assert.All(r.Restored.Where(x => !x.Navmesh), x => Assert.Null(x.Warning));
        var skip = Assert.Single(r.Skipped);
        Assert.Equal("DIAL", skip.Sig);
        Assert.Contains("1 record inside it in the plugin stays", skip.Reason);
        Assert.Empty(r.Available);

        var left = PluginEdit.Layout(r.Output).Records.Select(x => x.FormId).ToHashSet();
        foreach (var gone in new[] { "R_Misc", "R_Kwd", "R_Topic", "R_Info1", "R_Info2", "NAVM" }) Assert.DoesNotContain(ids[gone], left);
        foreach (var stays in new[] { "R_Topic2", "R_Info3Changed", "R_Gone", "R_Own", "OwnNAVM", "R_Cell" }) Assert.Contains(ids[stays], left);
        using var outMod = Read(r.Output, name, set);
        Assert.Equal(["R_Info3Changed"], outMod.Quests.SelectMany(q => q.DialogTopics).SelectMany(t => t.Responses).Select(x => x.EditorID!));
        Assert.Single(outMod.EnumerateMajorRecords<INavigationMeshGetter>());

        // the ITM passes then take R_Gone (deleted in the master too); a second restore changes nothing
        var itm = Clean.RemoveItms(r.Output, name, set);
        Assert.Contains(itm.Removed, x => x.Sig == "MISC" && x.Deleted);
        var again = Clean.RestoreDeleted(itm.Output, name, set, true, true);
        Assert.Empty(again.Restored);
        Assert.Same(itm.Output, again.Output);
    }

    // 2. without the options nothing changes (a mod may delete on purpose): the bytes are the input's, and what each
    // option would bring back is listed; with --restore-navmesh alone only the navmesh goes
    [Fact]
    public void Restore_OnlyWithItsOption()
    {
        using var w = new World();
        var (path, ids) = Build(w, "restore-off", PluginStyle.Full);
        var input = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        using var set = Open(w);
        var off = Clean.RestoreDeleted(input, name, set, false, false);
        Assert.Same(input, off.Output);
        Assert.Empty(off.Restored);
        Assert.Empty(off.Skipped);
        Assert.Equal(["DIAL", "INFO", "INFO", "KYWD", "MISC", "NAVM"], off.Available.Select(x => x.Sig).Order(StringComparer.Ordinal));

        var nav = Clean.RestoreDeleted(input, name, set, false, true);
        Assert.Equal(["NAVM"], nav.Restored.Select(x => x.Sig));
        Assert.Equal(5, nav.Available.Count);
        Assert.DoesNotContain(ids["NAVM"], PluginEdit.Layout(nav.Output).Records.Select(x => x.FormId));
        Assert.Contains(ids["R_Misc"], PluginEdit.Layout(nav.Output).Records.Select(x => x.FormId));
    }

    // 3. who uses each restored record: R_Misc is in the master's form list R_List
    [Fact]
    public void Restore_ListsWhoUsesEach()
    {
        using var w = new World();
        var (path, _) = Build(w, "restore-users", PluginStyle.Full);
        var name = Path.GetFileName(path);
        using var set = Open(w);
        var r = Clean.RestoreDeleted(File.ReadAllBytes(path), name, set, true, false);
        Clean.FindUsers(r.Restored, r.Output, name, set);
        var misc = r.Restored.Single(x => x.EditorId == "R_Misc");
        Assert.Equal(1, misc.Users);
        Assert.Contains("R_List", Assert.Single(misc.UsedBy));
        Assert.Contains(Base, misc.UsedBy[0]);
        Assert.Equal(0, r.Restored.Single(x => x.EditorId == "R_Kwd").Users);
    }

    // ---- the proofs ----

    static (CleanProofOutcome Outcome, Dictionary<string, uint> Ids, string Keep, RestoreFix Restore) CleanAndProve(World w, string file, PluginStyle style, Func<byte[], byte[]>? corrupt = null)
    {
        var (path, ids) = Build(w, file, style);
        var input = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        using var set = Open(w);
        var udr = Clean.UndeleteRefs(input, name, set);
        var rs = Clean.RestoreDeleted(udr.Output, name, set, true, true);
        var itm = Clean.RemoveItms(rs.Output, name, set);
        var mast = Clean.DropUnusedMasters(itm.Output, name, set);
        var h = Clean.FixHeader(input, mast.Output, name, set);
        var claims = CleanProof.Claims(path, itm, mast, set, udr, rs);
        var keep = Path.Combine(w.Sub("out-" + file), name);
        EditProof.CorruptForTest = corrupt;
        try { return (CleanProof.Prove(path, h.Output, claims, w.Dir, [w.Dir], dataIsOwnFolder: true, keep), ids, keep, rs); }
        finally { EditProof.CorruptForTest = null; }
    }

    static string Shown(CleanProofOutcome o) => string.Join("\n", o.Proof.Select(p => $"{p.Name}: {p.Passed} {p.Reason}"));

    // 4. the whole run with both options passes the three proofs and is kept: the restored records are re-proved, the
    // navmesh's ONAM entry is gone, and check's deleted counts drop by exactly what was restored (plus R_Gone, an ITM)
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Proofs_PassOnARestoredPlugin(PluginStyle style)
    {
        using var w = new World();
        var (o, ids, keep, rs) = CleanAndProve(w, "proof-" + style, style);
        Assert.True(o.Failed == null, Shown(o));
        Assert.True(o.Kept);
        Assert.Equal(6, rs.Restored.Count);
        Assert.DoesNotContain(ids["NAVM"], CleanHeaderTests.Onam(File.ReadAllBytes(keep)));
        var after = Checker.Run(new Options { Plugin = keep, DataDir = w.Dir, DataIsOwnFolder = true, MastersDirs = [w.Dir], NoAssets = true, MaxPerCheck = int.MaxValue });
        Assert.DoesNotContain(after.Findings, f => f.Text.Contains("deleted NAVM") || f.Text.Contains("deleted INFO") || f.Text.Contains("deleted KYWD"));
        Assert.Contains(after.Findings, f => f.Text.StartsWith("1 deleted DIAL"));   // R_Topic2
        Assert.Contains(after.Findings, f => f.Text.StartsWith("1 deleted MISC"));   // R_Own
    }

    // 5. bad writes fail the diff proof and nothing is kept: a deleted record no fix restores is dropped too (R_Topic2's
    // response then has no topic; the diff names the record no fix removes), and a restored record written back
    static byte[] Drop(byte[] b, uint id) => PluginEdit.Rewrite(b, b[..(24 + (int)Bytes.U32(b, 4))], (rec, _) => rec.FormId == id ? PluginEdit.RecordChange.Dropped(rec.FormId) : null);

    [Fact]
    public void Proofs_FailWhenAnotherRecordGoes()
    {
        using var w = new World();
        uint own = 0;
        using (var w0 = new World()) own = Build(w0, "ids", PluginStyle.Full).Ids["R_Own"];
        var (o, _, keep, _) = CleanAndProve(w, "bad-drop", PluginStyle.Full, b => Drop(b, own));
        Assert.False(o.Kept);
        Assert.False(File.Exists(keep));
        var diff = o.Proof.Single(p => p.Name == "diff");
        Assert.False(diff.Passed, Shown(o));
        Assert.Contains("a record is gone from the new file that no fix removes", diff.Reason);
    }

    [Fact]
    public void Proofs_FailWhenARestoredRecordStays()
    {
        using var w = new World();
        var (path, _) = Build(w, "bad-stays", PluginStyle.Full);
        var input = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        byte[] stays;
        using (var set = Open(w)) stays = Clean.FixHeader(input, Clean.RemoveItms(input, name, set).Output, name, set).Output;
        var (o, _, _, _) = CleanAndProve(w, "bad-stays", PluginStyle.Full, _ => stays);
        Assert.False(o.Kept);
        var diff = o.Proof.Single(p => p.Name == "diff");
        Assert.False(diff.Passed, Shown(o));
        Assert.Contains("was to be removed (deleted record restored) but is still in the new file", diff.Reason);
    }

    // 6. the second reader refuses a claim it can't prove: a record that isn't deleted in the input (the changed response),
    // and one whose master version is deleted too (R_Gone)
    [Theory]
    [InlineData("R_Info3Changed", "isn't deleted in the input")]
    [InlineData("R_Gone", "deleted too")]
    public void Reprove_RefusesABadClaim(string eid, string expected)
    {
        using var w = new World();
        var (path, ids) = Build(w, "reprove-" + eid, PluginStyle.Full);
        using var set = Open(w);
        var (_, masters, _, _) = PluginEdit.Layout(File.ReadAllBytes(path));
        // the stored ID's top byte is the master index: Starfield.esm is master 0
        Assert.Equal([Base], masters);
        var key = DiffFields.KeyOf(new FormKey(ModKey.FromFileName(Base), ids[eid] & 0xFFFFFF), ModKey.FromFileName(Path.GetFileName(path)));
        var why = CleanProof.ReproveRestored(path, new Dictionary<RecKey, string> { [key] = CleanProof.Restored }, set);
        Assert.NotNull(why);
        Assert.Contains(expected, why);
    }

    // 7. the command: without the options the deleted records stay and the console says which option would bring them
    // back; with both, they are restored, every proof passes and the plugin is kept
    [Fact]
    public void Command_RestoresOnlyWhenAsked()
    {
        using var w = new World();
        using var outs = new World();   // the made-up Starfield.esm makes w.Dir a game folder, which clean never writes to
        var (path, _) = Build(w, "cmd", PluginStyle.Full);
        var o1 = new StringWriter(); var e1 = new StringWriter();
        var x1 = CleanCommand.Run([path, "--data", w.Dir, "--quiet", "--out", outs.Sub("plain")], "0.0.0", "", o1, e1);
        Assert.True(x1 == 0, o1.ToString() + e1.ToString());
        Assert.Contains("not changed: 5 deleted records (1 DIAL, 2 INFO, 1 KYWD, 1 MISC) the master still has", o1.ToString());
        Assert.Contains("--restore-deleted brings them back", o1.ToString());
        Assert.Contains("1 deleted navmesh the master still has; --restore-navmesh brings it back", o1.ToString());
        var kept1 = File.ReadAllBytes(Path.Combine(outs.Dir, "plain", "cmd.esm"));
        Assert.Equal(8, PluginEdit.Layout(kept1).Records.Count(r => (r.Flags & Flags.Deleted) != 0));   // only R_Gone (an ITM) went

        var o2 = new StringWriter(); var e2 = new StringWriter();
        var x2 = CleanCommand.Run([path, "--data", w.Dir, "--quiet", "--out", outs.Sub("restored"), "--restore-deleted", "--restore-navmesh"], "0.0.0", "", o2, e2);
        Assert.True(x2 == 0, o2.ToString() + e2.ToString());
        Assert.Contains("deleted records restored (the master's version comes back): 6 (1 DIAL, 2 INFO, 1 KYWD, 1 MISC, 1 NAVM); 1 used by other records", o2.ToString());
        Assert.Contains("WARNING: 1 of the restored navmeshes is in cells where the plugin adds its own navmesh", o2.ToString());
        // fix 2's line no longer calls the restored navmesh "left deleted" (without the option it does)
        Assert.Contains("left deleted: 1 (1 NAVM), e.g.", o1.ToString());
        Assert.DoesNotContain("left deleted: 1 (1 NAVM), e.g.", o2.ToString());
        Assert.Contains("deleted records left deleted: 1 (1 DIAL)", o2.ToString());
        Assert.DoesNotContain("FAILED", o2.ToString());
        var kept2 = File.ReadAllBytes(Path.Combine(outs.Dir, "restored", "cmd.esm"));
        Assert.Equal(2, PluginEdit.Layout(kept2).Records.Count(r => (r.Flags & Flags.Deleted) != 0));   // R_Topic2 and R_Own
    }
}
