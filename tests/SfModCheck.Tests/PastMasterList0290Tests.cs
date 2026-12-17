// sf-mod-check 0.29.0 (PMTW6 row 19): a record whose FormID names a master index past the end of the plugin's master
// list (index 03 in a plugin with one full master). xEdit reads such an index as the plugin itself and calls the FormID
// a HITME; the game's handling is not proven. Before 0.29.0, `summary` counted such a record as an override and
// `check` gave one ERROR per record plus an "injected record" WARNING (Mutagen gives the record to a master). Now both
// give one WARNING that says what sf-mod-check counts, and the records count as the plugin's own. All plugins are made up.
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.Bytes;

namespace SfModCheck.Tests;

public class PastMasterList0290Tests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>The layout of the real case (two masters, one full and one light, in a light plugin).
    /// data\Starfield.esm (made up, full): keyword S_A. data\Base.esm (light): keyword B_Kw. data\Mod.esm (light, masters
    /// Starfield.esm and Base.esm): new keywords M_New and M_Keep, a form list M_List holding M_New, and an override of
    /// S_A. Then M_New's FormID, and the form list's link to it, are rewritten from the plugin's own FE form to the full
    /// index 03, past both the one-entry full master list and the two-entry master list.</summary>
    sealed class Set : Sandbox
    {
        public readonly string Data, Mod;
        public readonly uint Own, Stored;

        public Set()
        {
            Data = Sub("data");
            var s = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
            s.Keywords.AddNew("S_A");
            using (var g = new GameData(Data)) PluginWriter.Write(s, Data, g, NoGap);
            var bs = Plugin.New("Base.esm", PluginStyle.Light, "test", "made-up light master");
            bs.Keywords.AddNew("B_Kw");
            using (var g = new GameData(Data)) PluginWriter.Write(bs, Data, g, NoGap);
            FormKey mNew;
            using (var g = new GameData(Data))
            {
                var sf = g.Open("Starfield.esm");
                var bm = g.Open("Base.esm");
                var m = Plugin.New("Mod.esm", PluginStyle.Light, "test", "made-up mod");
                mNew = m.Keywords.AddNew("M_New").FormKey;
                m.Keywords.AddNew("M_Keep");
                var list = m.FormLists.AddNew("M_List");
                list.Items.Add(mNew.ToLink<IStarfieldMajorRecordGetter>());
                list.Items.Add(bm.Keywords.First().FormKey.ToLink<IStarfieldMajorRecordGetter>());   // makes Base.esm a master
                m.Keywords.GetOrAddAsOverride(sf.Keywords.First());
                PluginWriter.Write(m, Data, g, NoGap);
            }
            Mod = Path.Combine(Data, "Mod.esm");
            var b = File.ReadAllBytes(Mod);
            var head = RawHeader.Read(Mod)!;
            Assert.Equal(new[] { "Starfield.esm", "Base.esm" }, head.Masters.ToArray());
            var kws = Items(b).Where(i => i.Sig == "KYWD").ToList();
            Own = kws.Select(i => U32(b, i.Off + 12)).Single(f => f >> 24 == 0xFE && (f & 0xFFF) == mNew.ID);
            Stored = 0x03000000u | mNew.ID;
            SetU32(b, kws.Single(i => U32(b, i.Off + 12) == Own).Off + 12, Stored);
            var fl = Items(b).Single(i => i.Sig == "FLST");
            int hits = 0;
            for (long o = fl.Off + 24; o + 4 <= fl.Off + 24 + U32(b, fl.Off + 4); o++)
                if (U32(b, o) == Own) { SetU32(b, o, Stored); hits++; }
            Assert.Equal(1, hits);
            File.WriteAllBytes(Mod, b);
        }
    }

    static List<string> Lines(string s) => s.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

    [Fact]
    public void Summary_counts_the_record_as_new_and_warns_that_its_index_is_past_the_master_list()
    {
        using var s = new Set();
        var (code, stdout, stderr) = ExeTests.RunSplit("summary", s.Mod, "--data", s.Data);
        var all = stdout + stderr;
        Assert.True(code == 0, all);
        var lines = Lines(stdout);
        Assert.Contains("  Records: 4 records (3 new, 1 override, 0 of them deleted)", lines);
        Assert.Contains("    KYWD: 2 new, 1 override, 1 ITM", lines);
        Assert.Contains(lines, l => l.StartsWith("  WARNING: 1 record has a FormID whose master index is past the end of the plugin's master list")
                                    && l.Contains($"KYWD {s.Stored:X8}") && l.Contains("counts it as a new record of this plugin")
                                    && l.Contains("HITME") && l.Contains("not proven")
                                    // 0.35.0 (fix 12): says the full masters are counted apart from the light one
                                    && l.Contains("Starfield numbers full, medium and light masters separately: a full FormID's index counts only the full masters"));
        Assert.DoesNotContain("no master version", all);
        Assert.Contains("RESULT: Mod.esm: 4 records (3 new, 1 override, 0 deleted), 1 ITM", stdout);
        Assert.Contains("1 record past the master list", ExeTests.ResultLine(stdout));

        var (cj, oj, ej) = ExeTests.RunSplit("summary", s.Mod, "--data", s.Data, "--json");
        Assert.True(cj == 0, oj + ej);
        var past = JsonDocument.Parse(oj).RootElement.GetProperty("plugins")[0].GetProperty("pastMasterList");
        Assert.Equal(1, past.GetProperty("count").GetInt32());
        var ex = past.GetProperty("examples")[0];
        Assert.Equal($"{s.Stored:X8}", ex.GetProperty("formId").GetString());
        Assert.Equal("KYWD", ex.GetProperty("type").GetString());
        Assert.Equal("M_New", ex.GetProperty("editorId").GetString());
    }

    [Fact]
    public void Check_gives_one_warning_and_no_error_or_injected_record_for_it()
    {
        using var s = new Set();
        var (code, stdout, stderr) = ExeTests.RunSplit("check", s.Mod, "--data", s.Data, "--no-assets");
        var all = stdout + stderr;
        var past = Lines(all).Where(l => l.Contains("past the end of the plugin's master list")).ToList();
        Assert.True(past.Count == 1, all);
        Assert.StartsWith("WARNING", past[0].TrimStart());
        Assert.Contains($"KYWD {s.Stored:X8}", past[0]);
        Assert.Contains("not proven", past[0]);
        Assert.DoesNotContain("injected record", all);
        Assert.DoesNotContain("ERROR", all);
        Assert.True(code == 0, all);
        Assert.StartsWith("RESULT: OK", ExeTests.ResultLine(all));
    }

    /// <summary>The index past the list is read as the plugin itself, so an own record with the same local ID (M_Keep
    /// given M_New's FormID in the plugin's own FE form) is the same record: a duplicate FormID.</summary>
    [Fact]
    public void Check_reads_the_index_as_the_plugin_itself_so_a_clash_with_an_own_record_is_a_duplicate()
    {
        using var s = new Set();
        var b = File.ReadAllBytes(s.Mod);
        var keep = Items(b).Single(i => i.Sig == "KYWD" && U32(b, i.Off + 12) >> 24 == 0xFE);   // M_Keep (S_A's override is 00, M_New is 03)
        SetU32(b, keep.Off + 12, s.Own);
        var clash = Path.Combine(s.Data, "Clash.esm");
        File.WriteAllBytes(clash, b);
        var (_, stdout, stderr) = ExeTests.RunSplit("check", clash, "--data", s.Data, "--no-assets");
        Assert.Contains("duplicate FormID", stdout + stderr);
    }
}
