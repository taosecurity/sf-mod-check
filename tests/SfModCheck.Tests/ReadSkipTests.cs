// Fix 21 (0.35.0, next step 21): records Mutagen 0.55.0 can't read (an FLLD out of place in an armor, an empty BFCB
// name, a PAQO in a scene) stopped check ("Mutagen stopped reading the plugin") and made conflict and the other read
// commands skip the plugin's whole record group. As clean does since 0.34.0, ReadRepair.Open now finds each such record
// (Clean.FindUnreadable), leaves it out of the copy Mutagen reads, and names it in a WARNING (check, summary, triage)
// and a load-order problem (conflict, find, cell, lines, overrides). Every plugin is made up (CleanUnreadableTests'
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
    // keywords are there, and the load-order problems and the plugin's read warnings name the skipped records
    [Fact]
    public void LoadOrder_UnreadableArmors_LeftOutAndListedAsAProblem()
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
            var problem = Assert.Single(lo.Problems, x => x.StartsWith("stray.esm: Mutagen can't read 2 records of this plugin (2 ARMO)", StringComparison.Ordinal));
            Assert.Contains($"ARMO {ids["U_Armor"]:X8} U_Armor", problem);
            Assert.Contains(p.ReadWarnings, x => x.StartsWith("Mutagen can't read 2 records", StringComparison.Ordinal));
            // a plugin Mutagen reads whole gets neither
            Assert.DoesNotContain(lo.Problems, x => x.StartsWith(Extra, StringComparison.OrdinalIgnoreCase));
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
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

    const string CleanUnreadableTests_Base = CleanUdrTests.Base;
}
