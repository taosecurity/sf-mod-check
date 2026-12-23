// Fix 21 (0.35.0, next step 21): records Mutagen 0.55.0 can't read (an FLLD out of place in an armor, an empty BFCB
// name, a PAQO in a scene) stopped check ("Mutagen stopped reading the plugin") and made conflict and the other read
// commands skip the plugin's whole record group. As clean does since 0.34.0, ReadRepair.Open now finds each such record
// (Clean.FindUnreadable), leaves it out of the copy Mutagen reads, and names it in a WARNING (check, summary, triage)
// and in the load order's NotRead list (conflict, find, cell, lines, overrides; a load-order problem until 0.36.0). Every plugin is made up (CleanUnreadableTests'
// fixture: two armors with their FLLD fields moved to the end, as in the real plugins).
// Tests 1 and 2 use only APIs that existed before the change; on the old code (src changes stashed, 2026-12-16) test 1
// failed with check's ERROR "Mutagen stopped reading the plugin" and test 2 with no load-order problem for the plugin
// and an armor read error.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class ReadSkipTests
{
    const string Extra = "UnrExtra.esm";

    // 1. check reads the rest of the plugin: no "stopped reading" ERROR, one WARNING naming the two armors, and the two
    // keyword ITMs are still found (the armor override, an ITM too, was left out with its record)
    [Fact]
    public void Check_UnreadableArmors_LeftOutNamedAndTheRestChecked()
    {
        using var w = new World();
        var (path, _) = CleanUnreadableTests.Build(w, "stray", stray: true);
        var r = Checker.Run(new Options { Plugin = path, DataDir = w.Dir, DataIsOwnFolder = true, MastersDirs = [w.Dir], NoAssets = true });
        var all = string.Join("\n", r.Findings.Select(f => $"{f.Severity} {f.Check}: {f.Text}"));
        Assert.DoesNotContain(r.Findings, f => f.Text.Contains("stopped reading", StringComparison.Ordinal));
        var skip = Assert.Single(r.Findings, f => f.Severity == "WARNING" && f.Check == "read" && f.Text.StartsWith("Mutagen can't read 2 records of this plugin (2 ARMO)", StringComparison.Ordinal));
        Assert.Contains("A_Armor", skip.Text);
        Assert.Contains("U_Armor", skip.Text);
        Assert.Contains("Expected things to be read", skip.Text);
        Assert.False(r.ItmsNotChecked, all);
        Assert.Equal(2, r.Itms);
    }

    // 2. the load order (conflict and the other read commands): the plugin reads whole without the two armors, its
    // keywords are there, and NotRead and the plugin's read warnings name the skipped records
    [Fact]
    public void LoadOrder_UnreadableArmors_LeftOutAndListedAsNotRead()
    {
        using var w = new World();
        var (path, ids) = CleanUnreadableTests.Build(w, "stray", stray: true);
        var txt = Path.Combine(w.Sub("profile"), "Plugins.txt");
        File.WriteAllLines(txt, ["*" + Extra, "*stray.esm"]);
        var lo = LoadOrderSetup.Build(w.Dir, txt);
        try
        {
            var p = Assert.Single(lo.Plugins, x => x.FileName.Equals("stray.esm", StringComparison.OrdinalIgnoreCase));
            var recs = p.Mod.EnumerateMajorRecords().ToList();   // threw "Expected things to be read" before
            Assert.DoesNotContain(recs, x => x is IArmorGetter);
            Assert.Equal(2, recs.Count(x => x is IKeywordGetter));
            var problem = Assert.Single(lo.NotRead, x => x.StartsWith("stray.esm: Mutagen can't read 2 records of this plugin (2 ARMO)", StringComparison.Ordinal));
            Assert.Contains($"ARMO {ids["U_Armor"]:X8} U_Armor", problem);
            Assert.Contains(p.ReadWarnings, x => x.StartsWith("Mutagen can't read 2 records", StringComparison.Ordinal));
            // 0.36.0: no fault of the load order, so listed and counted apart
            Assert.Empty(lo.Problems);
            Assert.Equal("0 load-order problems, 2 records not read in full", lo.ProblemCounts);
            // a plugin Mutagen reads whole gets neither
            Assert.DoesNotContain(lo.NotRead, x => x.StartsWith(Extra, StringComparison.OrdinalIgnoreCase));
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    // code review round 2: triage and clean log the records left out of their load order too (0.35.1 did)
    [Fact]
    public void Triage_and_clean_log_the_records_left_out_of_their_load_order()
    {
        using var w = new World();
        var (path, _) = CleanUnreadableTests.Build(w, "stray", stray: true);
        var txt = Path.Combine(w.Sub("profile"), "Plugins.txt");
        File.WriteAllLines(txt, ["*" + Extra, "*stray.esm"]);
        using var game = new Sandbox();
        using var reports = new Sandbox();
        var data = game.Sub("Data");
        foreach (var f in Directory.GetFiles(w.Dir, "*.esm")) File.Copy(f, Path.Combine(data, Path.GetFileName(f)));
        const string left = "stray.esm: Mutagen can't read 2 records of this plugin (2 ARMO)";
        string Logged(string name, params string[] args)
        {
            var log = Path.Combine(w.Dir, name + ".log");
            var (_, o, e) = ExeTests.RunSplit([.. args, "--log", log]);
            Assert.True(File.Exists(log), o + e);
            return File.ReadAllText(log);
        }
        Assert.Contains("triage plugins: load order: " + left, Logged("triage", "triage", path, "--game", game.Dir, "--out", Path.Combine(reports.Dir, "report")));
        var clean = Logged("clean", "clean", path, "--preview", "--plugins", txt, "--data", w.Dir).Split('\n');
        Assert.Contains("records not read in full: " + left, Assert.Single(clean, x => x.Contains("clean: load order for what cleaning gives back")));
    }

    // 3. LeftOut: a skipped record without children is dropped whole (no empty override that would look like it
    // removes the master's fields); a skipped parent (a CELL) keeps only its EditorID, so its child ref still reads
    [Fact]
    public void LeftOut_DropsARecordAndKeepsAParentsChildren()
    {
        using var w = new World();
        var (path, ids) = CleanUnreadableTests.Build(w, "plain", stray: false, deleteRef: false);
        var bytes = File.ReadAllBytes(path);
        var layout = PluginEdit.Layout(bytes).Records;
        var armor = layout.Single(r => r.FormId == ids["U_Armor"]);
        var cell = layout.Single(r => r.Sig == "CELL");
        var view = ReadRepair.LeftOut(bytes, new HashSet<(string, uint)> { (armor.Sig, armor.FormId), (cell.Sig, cell.FormId) });

        using var set = DataFolder.MastersFor(w.Dir);
        set.Open(CleanUnreadableTests_Base);
        set.Open(Extra);
        using var mod = StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(view, writable: false), StarfieldRelease.Starfield, ModKey.FromFileName("plain.esm"), set.ReadParams());
        var recs = mod.EnumerateMajorRecords().ToList();
        Assert.DoesNotContain(recs, x => x.EditorID == "U_Armor");
        Assert.Contains(recs, x => x.EditorID == "A_Armor");   // not skipped: still there
        var c = Assert.Single(recs.OfType<ICellGetter>());
        Assert.Equal("A_Cell", c.EditorID);
        Assert.Single(c.Temporary);   // the child ref still reads
        Assert.False(FieldCompare.IsPartial(c));
        Assert.Equal(PluginEdit.Layout(bytes).Records.Count - 1, PluginEdit.Layout(view).Records.Count);
    }

    // 4. a localized plugin with skipped records: the copy Mutagen reads from memory still takes its text from the
    // string tables beside the plugin (the unchanged MISC override is named "Lucky Rock" there only)
    [Fact]
    public void Localized_LeftOutCopyStillReadsItsText()
    {
        using var w = new World();
        var (path, _) = CleanUnreadableTests.Build(w, "loc", stray: true, localized: true);
        using var set = DataFolder.MastersFor(w.Dir);
        set.Open(CleanUnreadableTests_Base);
        set.Open(Extra);
        using var mod = ReadRepair.Open(path, set.ReadParams(), out var warnings, out var skipped);
        Assert.NotNull(skipped);
        Assert.Contains(skipped, warnings);
        var misc = Assert.Single(mod.EnumerateMajorRecords().OfType<IMiscItemGetter>());
        Assert.Equal("Lucky Rock", misc.Name?.String);
    }

    // 4b. 0.36.0: a skipped quest keeps only its EditorID, marked a partial form, so check takes its aliases from an
    // earlier copy instead of reading a quest with none
    [Fact]
    public void LeftOut_MarksAQuestsEditorIdOnlyCopyAPartialForm()
    {
        using var w = new World();
        var bytes = File.ReadAllBytes(w.Build("quest"));
        var quest = PluginEdit.Layout(bytes).Records.Single(r => r.Sig == "QUST");
        var view = ReadRepair.LeftOut(bytes, new HashSet<(string, uint)> { (quest.Sig, quest.FormId) });

        using var set = DataFolder.MastersFor(w.Dir);
        foreach (var master in new[] { World.Full, World.Medium, World.Light }) set.Open(master);
        using var mod = StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(view, writable: false), StarfieldRelease.Starfield, ModKey.FromFileName("quest.esm"), set.ReadParams());
        var q = Assert.Single(mod.Quests);
        Assert.Equal("SFM_Quest", q.EditorID);
        Assert.Empty(q.Aliases ?? []);
        Assert.True(FieldCompare.IsPartial(q));
    }

    // 4c. 0.36.0: when the copy without the skipped records can't be made (here the temporary folder for a localized
    // plugin can't be), the plugin is read as before instead of stopping the command
    [Fact]
    public void Open_ReadsAsBeforeWhenTheCopyCannotBeMade()
    {
        using var w = new World();
        var (path, _) = CleanUnreadableTests.Build(w, "loc", stray: true, localized: true);
        using var set = DataFolder.MastersFor(w.Dir);
        set.Open(CleanUnreadableTests_Base);
        set.Open(Extra);
        var notAFolder = Path.Combine(w.Dir, "not-a-folder");
        File.WriteAllText(notAFolder, "x");
        string[] names = ["TMP", "TEMP", "TMPDIR"];
        var old = names.Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            foreach (var n in names) Environment.SetEnvironmentVariable(n, notAFolder);
            using var mod = ReadRepair.Open(path, set.ReadParams(), out _, out var skipped);
            Assert.Null(skipped);
        }
        finally { for (int i = 0; i < names.Length; i++) Environment.SetEnvironmentVariable(names[i], old[i]); }
    }

    // 5. the WARNING names at most ten records and counts the rest; every one goes to the log
    [Fact]
    public void SkippedText_NamesTenAndCountsTheRest()
    {
        var list = Enumerable.Range(0, 12).Select(i => new UnreadableRecord(i < 11 ? "ARMO" : "SCEN", 0x01000800u + (uint)i, $"{0x800 + i:X6}:Made.esm", $"Made_{i}", "FLLD: Expected things to be read.")).ToList();
        var t = ReadRepair.SkippedText(list);
        Assert.StartsWith("Mutagen can't read 12 records of this plugin (11 ARMO, 1 SCEN)", t);
        Assert.Contains("Made_9", t);
        Assert.DoesNotContain("Made_10", t);
        Assert.Contains("and 2 more (the log lists every one)", t);
        Assert.EndsWith("xEdit and the Creation Kit may read them; the game's handling is not proven", t);
        var one = ReadRepair.SkippedText(list.Take(1).ToList());
        Assert.StartsWith("Mutagen can't read 1 record of this plugin (1 ARMO), so sf-mod-check left it out and didn't check its", one);
        // 0.35.0 bug hunt: one record is "it", not "them"
        Assert.EndsWith("xEdit and the Creation Kit may read it; the game's handling is not proven", one);
    }

    // 6. code review round 2 of 0.35.0: a record left out of one plugin's read hides that plugin's version from every
    // later plugin too. A later patch that copies the master's armor unchanged undoes stray.esm's change, so it is not an
    // ITM; conflict compared it with the master alone and called it one. Now a record left out of any plugin's read
    // isn't compared and is counted under that plugin, as a record a partly read plugin may change (failed before the
    // fix: UnrPatch.esm's A_Armor listed as an ITM, no "not compared" line).
    [Fact]
    public void Conflict_RecordLeftOutOfAnEarlierPlugin_NotComparedNotAnItm()
    {
        using var w = new World();
        CleanUnreadableTests.Build(w, "stray", stray: true);
        using (var g = new GameData(w.Dir))
        {
            var b = g.Open(CleanUnreadableTests_Base);
            var patch = Plugin.New("UnrPatch.esm", PluginStyle.Full, "test", "made-up patch that copies the master's armor");
            patch.Armors.GetOrAddAsOverride(b.Armors.Single());
            PluginWriter.Write(patch, w.Dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(CleanUnreadableTests_Base)] });
        }
        var txt = Path.Combine(w.Sub("profile"), "Plugins.txt");
        File.WriteAllLines(txt, ["*" + Extra, "*stray.esm", "*UnrPatch.esm"]);
        var lo = LoadOrderSetup.Build(w.Dir, txt);
        try
        {
            var result = Analyzer.Run(lo.Plugins);
            Assert.DoesNotContain(result.Itms, i => i.Plugin.Equals("UnrPatch.esm", StringComparison.OrdinalIgnoreCase) && i.EditorID == "A_Armor");
            Assert.Contains(result.Errors, e => e.StartsWith("stray.esm: 1 other ", StringComparison.OrdinalIgnoreCase) && e.Contains("was not compared", StringComparison.Ordinal));
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    // 7. code review round 3 of 0.35.0: a parent left out of the read (a CELL, WRLD, DIAL or QUST keeps only its EditorID)
    // was handed to summary's and text's field compare as the plugin's version, so they listed every master field as
    // cleared. FindItms now counts it as not compared and never hands it over (failed before the fix: the cell was
    // handed over and nothing counted as not compared).
    [Fact]
    public void FindItms_LeftOutParent_NotHandedOverAndCountedNotCompared()
    {
        static Cell AddCell(StarfieldMod m, Cell c)
        {
            m.Cells.Add(new CellBlock { SubBlocks = new Noggog.ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new Noggog.ExtendedList<Cell> { c } } } });
            return c;
        }
        var b = new StarfieldMod(ModKey.FromFileName("SfmSkipBase.esm"), StarfieldRelease.Starfield);
        var misc = b.MiscItems.AddNew("SfmSkip_Misc");
        var holder = AddCell(b, new Cell(b) { EditorID = "SfmSkip_Holder" });
        holder.Temporary.Add(new PlacedObject(b) { Base = misc.ToLink<IPlaceableObjectGetter>() });
        var changed = AddCell(b, new Cell(b) { EditorID = "SfmSkip_Changed" });
        var mod = new StarfieldMod(ModKey.FromFileName("SfmSkipMod.esm"), StarfieldRelease.Starfield);
        AddCell(mod, holder.DeepCopy());   // as LeftOut leaves a parent: its child still there
        var c2 = changed.DeepCopy(); c2.EditorID = "SfmSkip_Changed_ByMod";
        AddCell(mod, c2);                  // read whole: still compared
        ReadRepair.Remember(mod, [], [holder.FormKey]);
        var cache = new IStarfieldModGetter[] { b }.ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>();
        var handed = new List<FormKey>();
        var (itms, notCompared) = Overrides.FindItms(mod, mod.EnumerateMajorRecords<ICellGetter>().ToList(), cache, stored: null, (ov, _) => handed.Add(ov.FormKey));
        Assert.Empty(itms);
        Assert.Equal([changed.FormKey], handed);
        Assert.Equal(1, notCompared);
    }

    // 8. code review round 3 of 0.35.0: find --versions copies conflict's ITM rule, but a quest whose only child (a scene
    // Mutagen can't read) was left out of the read was called an identical copy; conflict keeps it as a parent. Now find
    // keeps it too (failed before the fix: "identical").
    [Fact]
    public void FindVersions_QuestThatLostItsChild_IsAParent()
    {
        using var w = new World();
        var dir = w.Sub("q");
        var bm = Plugin.New("SfmQBase.esm", PluginStyle.Full, "test", "made-up master with a quest");
        bm.Quests.AddNew("SfmQ_Quest");
        using (var g = new GameData(dir)) PluginWriter.Write(bm, dir, g, new WriteOptions { GapCheck = false, FixEffects = false });
        using (var g = new GameData(dir))
        {
            var m = Plugin.New("SfmQMod.esm", PluginStyle.Full, "test", "made-up plugin that copies the quest");
            m.Quests.GetOrAddAsOverride(g.Open("SfmQBase.esm").Quests.Single());
            PluginWriter.Write(m, dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("SfmQBase.esm")] });
        }
        using var set = DataFolder.MastersFor(dir);
        set.Open("SfmQBase.esm");
        using var baseRead = StarfieldMod.CreateFromBinaryOverlay(new ModPath(Path.Combine(dir, "SfmQBase.esm")), StarfieldRelease.Starfield, set.ReadParams());
        using var modRead = StarfieldMod.CreateFromBinaryOverlay(new ModPath(Path.Combine(dir, "SfmQMod.esm")), StarfieldRelease.Starfield, set.ReadParams());
        var plugins = new List<PluginInfo>
        {
            new(0, "SfmQBase.esm", false, [], baseRead),
            new(1, "SfmQMod.esm", false, ["SfmQBase.esm"], modRead),
        };
        var q0 = baseRead.Quests.Single();
        var copies = new List<(PluginInfo, IMajorRecordGetter)> { (plugins[0], q0), (plugins[1], modRead.Quests.Single()) };
        Assert.Equal("identical", RecordVersions.Compare(q0.FormKey, copies, plugins, out _)[1].NoChanges);   // read whole: an ITM
        ReadRepair.Remember(modRead, [q0.FormKey], []);
        Assert.Equal("parent", RecordVersions.Compare(q0.FormKey, copies, plugins, out _)[1].NoChanges);
    }

    // 9. code review round 3 of 0.35.0: triage's unused-master note reads the links of every record Mutagen reads, so a
    // master used only by a record left out of the read was called unused (dropping it would break that record). Now a
    // plugin with records left out gets the note that unused masters weren't looked for (failed before the fix:
    // "lists UnrExtra.esm as a master, but none of its records or links uses that file").
    [Fact]
    public void Triage_MasterUsedOnlyByALeftOutRecord_NotCalledUnused()
    {
        using var w = new World();
        var (built, _) = CleanUnreadableTests.Build(w, "kwonly", stray: true, armorKeyword: true);
        var modDir = w.Sub("mod");
        File.Move(built, Path.Combine(modDir, "kwonly.esm"));
        var (root, files) = TriageCommand.Gather(TriageInputKind.Folder, modDir, "unused");
        var report = new TriageReport { InputName = "Mod", HasGame = true, DataDir = w.Dir };
        var c = new TriageContext
        {
            Options = new TriageOptions { DataDir = w.Dir }, Kind = TriageInputKind.Folder, InputPath = modDir, Root = root, Files = files,
            DataPrefix = "", DataDir = w.Dir, Work = w.Sub("work"), Report = report,
        };
        VanillaIndex.ForgetLoaded();
        var f = TriagePlugins.Run(c).ToList();
        var all = string.Join("\n", f.Select(x => $"{x.Level} {x.File}: {x.Text}"));
        Assert.DoesNotContain(f, x => x.Text.Contains("UnrExtra.esm as a master, but none", StringComparison.Ordinal));
        Assert.True(f.Any(x => x.Text.Contains("unused masters weren't looked for", StringComparison.Ordinal)), all);
    }

    const string CleanUnreadableTests_Base = CleanUdrTests.Base;
}
