// `clean` (0.34.0), plan step B5 follow-up part 2 (2026-12-15): records Mutagen can't read. NOTES.md "## 0.34.0
// (unreleased): clean" > "### B5 progress". A real load order had 14 plugins that clean refused as "it can't be read":
// armor records ending in a stray pair of FLLD fields, an empty BFCB component and a PAQO field in a scene. One such
// record stopped Mutagen's read of the whole plugin, so nothing was cleaned. Now each one is hidden from Mutagen's
// reads (Clean.MutagenView), left exactly as it is, never removed and listed; every master is kept while one is there.
// Every plugin is made up here: the made-up armors have their FLLD fields at the end, as the real ones do, and
// Mutagen stops on them with the same error. Test 1 uses only the command and the API that existed before the change:
// on the old code (src changes stashed, test 2 left out, 2026-12-15) it failed, the plugin refused with "it can't be
// read (SubrecordException: Expected things to be read.)". Test 2 is on Clean.MutagenView, which is new.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class CleanUnreadableTests
{
    const string Base = CleanUdrTests.Base;   // a made-up Starfield.esm
    const string Extra = "UnrExtra.esm";
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Starfield.esm (made up): ARMO A_Armor (with male and female models), KYWD A_Kw, MISC A_Misc, interior
    /// cell A_Cell with the temporary REFR A_Ref. UnrExtra.esm (full, master Starfield.esm): KYWD X_Kw. The plugin
    /// (masters both): A_Armor, A_Kw and X_Kw overridden unchanged, A_Cell with A_Ref deleted (so fix 2 changes it),
    /// and its own ARMO U_Armor. With stray, the FLLD fields of A_Armor's override and U_Armor move to the end, as in
    /// the real armors. Returns the path and each record's stored FormID by EditorID. With localized (C1, round 3), the
    /// master and the plugin are localized, A_Misc is named "Lucky Rock" and the plugin overrides it unchanged (one more
    /// ITM, its name only in the string tables). Without deleteRef, A_Ref is overridden with all its fields kept (the
    /// stray fields added at the end), so no fix changes it. With armorKeyword (0.35.0 code review round 3), X_Kw is not
    /// overridden and U_Armor holds it as a keyword instead: the plugin's only use of UnrExtra.esm.</summary>
    internal static (string Path, Dictionary<string, uint> Ids) Build(World w, string file, bool stray, (string Type, byte[] Data)[]? refStray = null, bool localized = false, bool deleteRef = true, bool armorKeyword = false)
    {
        var m = Plugin.New(Base, PluginStyle.Full, "test", "made-up master with an armor", localized: localized);
        m.Armors.AddNew("A_Armor").WorldModel = Models();
        m.Keywords.AddNew("A_Kw");
        var misc = m.MiscItems.AddNew("A_Misc");
        if (localized) misc.Name = Localized.Text("Lucky Rock");
        var cell = new Cell(m) { EditorID = "A_Cell" };
        cell.Temporary.Add(new PlacedObject(m) { EditorID = "A_Ref", Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(1, 2, 3) });
        m.Cells.Add(CleanReportTests.Block(cell));
        using (var g0 = new GameData(w.Dir))
        {
            g0.Open(World.Full);
            PluginWriter.Write(m, w.Dir, g0, NoGap);
        }
        var x = Plugin.New(Extra, PluginStyle.Full, "test", "made-up second master");
        x.Keywords.AddNew("X_Kw");
        using (var g1 = new GameData(w.Dir))
        {
            g1.Open(Base);
            PluginWriter.Write(x, w.Dir, g1, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base)] });
        }

        using var g = new GameData(w.Dir);
        var b = g.Open(Base);
        var e = g.Open(Extra);
        var mod = Plugin.New("SfmUnread.esm", PluginStyle.Full, "test", "clean unreadable-record test plugin", localized: localized);
        mod.Armors.GetOrAddAsOverride(b.Armors.Single());
        mod.Keywords.GetOrAddAsOverride(b.Keywords.Single());
        if (!armorKeyword) mod.Keywords.GetOrAddAsOverride(e.Keywords.Single());
        if (localized) mod.MiscItems.GetOrAddAsOverride(b.MiscItems.Single());
        var uArmor = mod.Armors.AddNew("U_Armor");
        uArmor.WorldModel = Models();
        if (armorKeyword) uArmor.Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { e.Keywords.Single().ToLinkGetter() };
        mod.Cells.Add(CleanReportTests.Block((Cell)b.EnumerateMajorRecords<ICellGetter>().Single().DeepCopy()));
        var dir = w.Sub("build-" + file);
        PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base), ModKey.FromFileName(Extra)] });
        var bytes = File.ReadAllBytes(Path.Combine(dir, "SfmUnread.esm"));
        if (localized)
        {
            // the string tables go beside the plugin under its new name
            Directory.CreateDirectory(Path.Combine(w.Dir, "Strings"));
            foreach (var s in Directory.GetFiles(Path.Combine(dir, "Strings"), "SfmUnread_*"))
                File.Copy(s, Path.Combine(w.Dir, "Strings", file + Path.GetFileName(s)["SfmUnread".Length..]));
        }
        // A_Ref deleted as the Creation Kit stores it (Deleted set, NAME the only field), so fix 2 changes it; or, without
        // deleteRef, kept whole with the stray fields at the end
        bytes = PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, stored) => rec.Sig != "REFR" ? null
            : new PluginEdit.RecordChange(rec.FormId, null) { Replace = PluginEdit.PackFields(Subrecords.Parse(PluginEdit.Body(bytes, rec), out _).Where(f => !deleteRef || f.Type == "NAME").Concat(refStray ?? [])), Flags = deleteRef ? rec.Flags | Flags.Deleted : rec.Flags });
        if (stray)
        {
            // as in the real armors: the model's FLLD fields moved to the end of the record (two added if Mutagen
            // wrote none), the models themselves left where they are
            bytes = PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, stored) => rec.Sig != "ARMO" ? null : new PluginEdit.RecordChange(rec.FormId, body =>
            {
                var f = Subrecords.Parse(body, out _);
                var flld = f.Where(x => x.Type == "FLLD").ToList();
                if (flld.Count == 0) flld = [("FLLD", BitConverter.GetBytes(1u)), ("FLLD", BitConverter.GetBytes(1u))];
                return PluginEdit.PackFields(f.Where(x => x.Type != "FLLD").Concat(flld));
            }));
        }
        var ids = new Dictionary<string, uint>();
        foreach (var r in PluginEdit.Layout(bytes).Records)
            if (Subrecords.Parse(PluginEdit.Body(bytes, r), out _).FirstOrDefault(f => f.Type == "EDID").Data is { } eid)
                ids[System.Text.Encoding.UTF8.GetString(eid).TrimEnd('\0')] = r.FormId;
        var path = Path.Combine(w.Dir, file + ".esm");
        File.WriteAllBytes(path, bytes);
        return (path, ids);
    }

    /// <summary>A male and a female world model, as a real armor has.</summary>
    static GenderedItem<Model> Models() => new(
        new Model { File = @"Clothes\Made\UpMale.nif" },
        new Model { File = @"Clothes\Made\UpFemale.nif" });

    /// <summary>Reads bytes (the plugin named name) through Mutagen, every record, with w's masters.</summary>
    static int ReadAll(World w, byte[] bytes, string name)
    {
        using var set = DataFolder.MastersFor(w.Dir);
        set.Open(Base);
        set.Open(Extra);
        using var mod = StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(bytes, writable: false), StarfieldRelease.Starfield, ModKey.FromFileName(name), set.ReadParams());
        return mod.EnumerateMajorRecords().Count();
    }

    static byte[] Raw(byte[] b, uint formId) =>
        PluginEdit.Layout(b).Records.Single(r => r.FormId == formId) is var r ? b.AsSpan((int)r.Offset, 24 + (int)r.Size).ToArray() : [];

    static (int Exit, string Out, string Err) Run(params string[] a)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var x = CleanCommand.Run(a, "0.0.0", "", o, e);
        return (x, o.ToString(), e.ToString());
    }

    // 1. the FLLD fields at the end stop Mutagen's read of the plugin (the real fault); clean still cleans it: the two
    // keyword ITMs go, the deleted ref is undeleted (a changed record, so the diff proof compares fields, which it
    // couldn't for three real plugins before the field compare hid them too), the two armors stay byte for byte (the
    // override is identical apart from the moved fields, and is never removed), every master is kept, every proof passes
    // and the file is kept; --json and the console list them. Without the moved fields, the same plugin also loses its
    // armor ITM and UnrExtra.esm, so the test sees a change.
    [Fact]
    public void Unreadable_LeftAsTheyAreAndTheRestCleaned()
    {
        using var w = new World();
        using var outs = new World();   // the made-up Starfield.esm makes w.Dir a game folder, which clean never writes to
        var (plain, _) = Build(w, "plain", stray: false);
        var p = Run(plain, "--data", w.Dir, "--json", "--preview", "--out", outs.Sub("plain"));
        Assert.True(p.Exit == 0, p.Out + p.Err);
        using (var doc = JsonDocument.Parse(p.Out))
        {
            var r = doc.RootElement.GetProperty("plugins")[0];
            Assert.Equal(3, r.GetProperty("itm").GetProperty("removed").GetInt32());   // both keywords and the armor
            Assert.Equal([Extra], r.GetProperty("mastersDropped").EnumerateArray().Select(x => x.GetString()).ToList());   // nothing of it is left
            Assert.Equal(1, r.GetProperty("udr").GetProperty("undeleted").GetInt32());
        }

        var (path, ids) = Build(w, "stray", stray: true);
        var input = File.ReadAllBytes(path);
        // the fault is real: Mutagen reads the plain plugin, and stops at an armor of this one with the real error
        Assert.Equal(6, ReadAll(w, File.ReadAllBytes(plain), "plain.esm"));
        var thrown = Assert.ThrowsAny<Exception>(() => ReadAll(w, input, "stray.esm"));
        Assert.Contains("Expected things to be read", thrown.ToString());

        var j = Run(path, "--data", w.Dir, "--json", "--preview", "--out", outs.Sub("json"));
        Assert.True(j.Exit == 0, j.Out + j.Err);
        using (var doc = JsonDocument.Parse(j.Out))
        {
            var r = doc.RootElement.GetProperty("plugins")[0];
            Assert.Equal("preview", r.GetProperty("result").GetString());
            var itm = r.GetProperty("itm");
            Assert.Equal(2, itm.GetProperty("removed").GetInt32());
            Assert.Equal(2, itm.GetProperty("byType").GetProperty("KYWD").GetInt32());
            var unread = itm.GetProperty("unreadable").EnumerateArray().ToList();
            Assert.Equal(["A_Armor", "U_Armor"], unread.Select(u => u.GetProperty("editorId").GetString()).Order().ToList());
            Assert.All(unread, u => Assert.Equal("ARMO", u.GetProperty("sig").GetString()));
            Assert.All(unread, u => Assert.StartsWith("FLLD: ", u.GetProperty("why").GetString()));
            Assert.Empty(r.GetProperty("mastersDropped").EnumerateArray());
            Assert.Equal(1, r.GetProperty("udr").GetProperty("undeleted").GetInt32());
            Assert.All(r.GetProperty("proofs").EnumerateArray(), x => Assert.True(x.GetProperty("passed").GetBoolean(), x.GetProperty("reason").GetString()));
        }

        var c = Run(path, "--data", w.Dir, "--out", outs.Sub("kept"));
        Assert.True(c.Exit == 0, c.Out + c.Err);
        Assert.Contains("not checked: 2 records (2 ARMO) Mutagen can't read, left exactly as they are (not checked for ITMs, and no master is dropped while they are there)", c.Out);
        Assert.Contains("FLLD: ", c.Out);
        Assert.Contains("masters dropped: none", c.Out);
        Assert.DoesNotContain("FAILED", c.Out);
        var kept = File.ReadAllBytes(Path.Combine(outs.Dir, "kept", "stray.esm"));
        Assert.Equal(Raw(input, ids["A_Armor"]), Raw(kept, ids["A_Armor"]));
        Assert.Equal(Raw(input, ids["U_Armor"]), Raw(kept, ids["U_Armor"]));
        var left = PluginEdit.Layout(kept).Records.Select(r => r.FormId).ToHashSet();
        Assert.DoesNotContain(ids["A_Kw"], left);
        Assert.DoesNotContain(ids["X_Kw"], left);
        Assert.Equal(2, PluginEdit.Layout(kept).Masters.Count);
    }

    // 3. (B11, code review round 1, finding 5) a record Mutagen can't read only in the input: the deleted ref's stub
    // carries an empty BFCB component (one of the real faults), and fix 2 rebuilds it from its master version, so the
    // version the ITM passes read has nothing unreadable. The proofs read the input with the records unreadable there
    // (found on the original bytes) and the new file with its own: the ref is undeleted, every proof passes and the
    // file is kept. On the old code the proofs read the input with the ITM passes' (empty) set, Mutagen stopped on the
    // stub, and the diff proof failed ("the fields couldn't be compared"): not kept.
    [Fact]
    public void UnreadableOnlyInTheInput_ProofsReadEachSideWithItsOwnSet()
    {
        using var w = new World();
        using var outs = new World();
        var (path, _) = Build(w, "stub", stray: false, refStray: [("BFCB", [])]);
        var input = File.ReadAllBytes(path);
        var thrown = Assert.ThrowsAny<Exception>(() => ReadAll(w, input, "stub.esm"));
        Assert.Contains("BFCB", thrown.ToString());

        var j = Run(path, "--data", w.Dir, "--json", "--preview", "--out", outs.Sub("json"));
        Assert.True(j.Exit == 0, j.Out + j.Err);
        using (var doc = JsonDocument.Parse(j.Out))
        {
            var r = doc.RootElement.GetProperty("plugins")[0];
            Assert.All(r.GetProperty("proofs").EnumerateArray(), x => Assert.True(x.GetProperty("passed").GetBoolean(), x.GetProperty("reason").GetString()));
            Assert.Equal("preview", r.GetProperty("result").GetString());
            Assert.Equal(1, r.GetProperty("udr").GetProperty("undeleted").GetInt32());
            Assert.Equal(3, r.GetProperty("itm").GetProperty("removed").GetInt32());   // the new file has nothing unreadable
        }

        var c = Run(path, "--data", w.Dir, "--out", outs.Sub("kept"));
        Assert.True(c.Exit == 0, c.Out + c.Err);
        Assert.DoesNotContain("FAILED", c.Out);
        var kept = File.ReadAllBytes(Path.Combine(outs.Dir, "kept", "stub.esm"));
        Assert.Equal(6 - 3, ReadAll(w, kept, "stub.esm"));   // Mutagen reads every record of the new file
        var rebuilt = PluginEdit.Layout(kept).Records.Single(x => x.Sig == "REFR");
        Assert.Equal(0u, rebuilt.Flags & Flags.Deleted);
        Assert.DoesNotContain(Subrecords.Parse(PluginEdit.Body(kept, rebuilt), out _), f => f.Type == "BFCB");
    }

    // 4. (B11, found with test 3) check on the same input: its ITM step reads the cells' children again and stopped
    // the whole check at the stub (on the old code Checker.Run threw); 0.34.0 reported an ERROR and finished. Fix 21
    // (0.35.0): check leaves the stub out of its read (ReadRepair), names it in a WARNING and counts the three ITMs.
    [Fact]
    public void Check_UnreadableRefInACell_ItmStepReportsAndFinishes()
    {
        using var w = new World();
        var (path, _) = Build(w, "stubcheck", stray: false, refStray: [("BFCB", [])]);
        var r = Checker.Run(new Options { Plugin = path, DataDir = w.Dir, DataIsOwnFolder = true, MastersDirs = [w.Dir], NoAssets = true });
        Assert.DoesNotContain(r.Findings, f => f.Text.Contains("stopped reading", StringComparison.Ordinal));
        Assert.Contains(r.Findings, f => f.Severity == "WARNING" && f.Check == "read" && f.Text.StartsWith("Mutagen can't read 1 record of this plugin (1 REFR)", StringComparison.Ordinal));
        Assert.False(r.ItmsNotChecked);
        Assert.Equal(3, r.Itms);
    }

    // 5. (C1, code review round 3, finding 1) a localized plugin with records Mutagen can't read and a localized ITM:
    // the ITM pass reads the text from the string tables and removes the unchanged named MISC; the proofs read the
    // input with those records hidden, and that read must take the string tables too. On the old code (a masked read
    // from memory, text empty) ReproveItms compared an empty name with the master's "Lucky Rock" and the proof failed:
    // not kept (checked 2026-12-15, src change stashed).
    [Fact]
    public void Localized_UnreadableAndALocalizedItm_ProofsReadTheText()
    {
        using var w = new World();
        using var outs = new World();
        var (path, _) = Build(w, "loc", stray: true, localized: true);
        Assert.True(File.Exists(Path.Combine(w.Dir, "Strings", "loc_en.STRINGS")), "the test plugin's string files weren't copied");
        var j = Run(path, "--data", w.Dir, "--json", "--preview", "--out", outs.Sub("json"));
        Assert.True(j.Exit == 0, j.Out + j.Err);
        using var doc = JsonDocument.Parse(j.Out);
        var r = doc.RootElement.GetProperty("plugins")[0];
        Assert.All(r.GetProperty("proofs").EnumerateArray(), x => Assert.True(x.GetProperty("passed").GetBoolean(), x.GetProperty("reason").GetString()));
        Assert.Equal("preview", r.GetProperty("result").GetString());
        var itm = r.GetProperty("itm");
        Assert.Equal(3, itm.GetProperty("removed").GetInt32());   // both keywords and the named MISC
        Assert.Equal(1, itm.GetProperty("byType").GetProperty("MISC").GetInt32());
        Assert.Equal(2, itm.GetProperty("unreadable").GetArrayLength());
    }

    // 6. (C1, code review round 3, finding 3) finding the records Mutagen can't read never reads text, so it writes no
    // temporary copy of a localized plugin: only the ITM passes' own reads do (the pass 1 read that stops, its read
    // again, and pass 2's). On the old code each try of the search wrote one too (6 copies here; checked 2026-12-15
    // with the src change stashed and the counter kept), a whole-plugin write per unreadable record.
    [Fact]
    public void Localized_FindingUnreadableRecordsWritesNoTemporaryCopy()
    {
        using var w = new World();
        var (path, _) = Build(w, "loccopies", stray: true, localized: true);
        using var set = DataFolder.MastersFor(w.Dir);
        set.Open(Base);
        set.Open(Extra);
        var before = BytesView.CopiesOnThisThread;
        var itm = Clean.RemoveItms(File.ReadAllBytes(path), "loccopies.esm", set, stringsFrom: path);
        var copies = BytesView.CopiesOnThisThread - before;
        Assert.Equal(2, itm.Unreadable.Count);
        Assert.Equal(3, itm.Removed.Count);
        Assert.Equal(3, copies);
        before = BytesView.CopiesOnThisThread;
        Assert.Equal(2, Clean.UnreadableIn(File.ReadAllBytes(path), "loccopies.esm", set).Count);
        Assert.Equal(0, BytesView.CopiesOnThisThread - before);
    }

    // 7. (C1, code review round 3, finding 2) a ref Mutagen can't read that no fix changes: check's ITM step stops in
    // the input and in the new file alike. check marks the ITMs as not checked (its summary says so, not "0 ITM"), and
    // clean's check proof says check couldn't count them instead of "0 ITM(s) left". On the old code the proof read
    // "... 0 ITM(s) left, 0 in the input" (checked 2026-12-15, src change stashed). Fix 21 (0.35.0): check now leaves
    // that ref out of its read and counts the ITMs, so the proof counts them too; the "couldn't count" wording stays
    // for a read that still stops (a record FindUnreadable can't place).
    [Fact]
    public void Check_ItmStepStopped_ProofSaysTheItmsWerentCounted()
    {
        using var w = new World();
        using var outs = new World();
        var (path, _) = Build(w, "notcounted", stray: false, refStray: [("BFCB", [])], deleteRef: false);
        var c = Checker.Run(new Options { Plugin = path, DataDir = w.Dir, DataIsOwnFolder = true, MastersDirs = [w.Dir], NoAssets = true });
        Assert.False(c.ItmsNotChecked);
        Assert.DoesNotContain("(ITMs not checked)", c.Summary);
        Assert.Contains("(3 ITM)", c.Summary);

        var j = Run(path, "--data", w.Dir, "--json", "--preview", "--out", outs.Sub("json"));
        Assert.True(j.Exit == 0, j.Out + j.Err);
        using var doc = JsonDocument.Parse(j.Out);
        var r = doc.RootElement.GetProperty("plugins")[0];
        var check = r.GetProperty("proofs").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "check");
        var why = check.GetProperty("reason").GetString()!;
        Assert.DoesNotContain("check couldn't count the ITMs", why);
        Assert.Contains("ITM(s) left", why);
    }

    // 2. the view Mutagen reads hides only the named records: they keep their header (type, flags, FormID) and EDID,
    // and every other byte of the plugin is the same
    [Fact]
    public void MutagenView_HidesOnlyTheNamedRecords()
    {
        using var w = new World();
        var (path, ids) = Build(w, "view", stray: true);
        var input = File.ReadAllBytes(path);
        var view = Clean.MutagenView(input, new HashSet<(string, uint)> { ("ARMO", ids["A_Armor"]), ("ARMO", ids["U_Armor"]) });
        var a = PluginEdit.Layout(input).Records;
        var v = PluginEdit.Layout(view).Records;
        Assert.Equal(a.Select(r => (r.Sig, r.FormId)), v.Select(r => (r.Sig, r.FormId)));
        foreach (var (x, y) in a.Zip(v))
        {
            if (x.Sig == "ARMO") Assert.Equal(["EDID"], Subrecords.Parse(PluginEdit.Body(view, y), out _).Select(f => f.Type).ToList());
            else Assert.Equal(PluginEdit.Body(input, x), PluginEdit.Body(view, y));
        }
        Assert.Equal(6, ReadAll(w, view, "view.esm"));
        Assert.Same(input, Clean.MutagenView(input, new HashSet<(string, uint)>()));
    }
}
