// `clean` (0.34.0), plan step B5: the reported-only items 8 (what cleaning gives back), 9 (accidental edits) and 10
// (the light-slot chance), and the opt-in recommendations. NOTES.md "## 0.34.0 (unreleased): clean" > "### B5
// progress". Every plugin is made up. CleanReports, NoiseFix.Moved, PluginRun.GivesBack and a single input with
// --plugins are new in this step, so these tests don't build on the code before it.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class CleanReportTests
{
    const string Base = CleanUdrTests.Base;
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    internal static CellBlock Block(Cell c) => new()
    {
        BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
        SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [c] }],
    };

    /// <summary>A made-up load order in w.Dir, with its Plugins.txt (returned with the FormKeys by EditorID):
    ///   Starfield.esm  MISC G_Misc, G_Later, G_Del and G_Same (value 10 each); cell G_Cell with REFRs G_Ref (1,2,3)
    ///                  and G_Ref2 (4,5,6)
    ///   GbModX.esm     an earlier mod: G_Misc value 50, G_Del value 60, G_Same unchanged, and G_Ref moved to (9,2,3)
    ///   GbClean.esm    the plugin to clean: G_Misc, G_Later, G_Same, G_Ref and G_Ref2 copied unchanged (ITMs), and
    ///                  G_Del deleted
    ///   GbModY.esm     a later mod: G_Later value 99
    /// So cleaning GbClean gives back GbModX's G_Misc (its Value), G_Ref (its move) and G_Del (with
    /// --restore-deleted); G_Same and G_Ref2 give nothing back (GbModX didn't change them), and G_Later is overridden
    /// by GbModY anyway.</summary>
    internal static (string PluginsTxt, string Clean, Dictionary<string, string> Keys) LoadOrder(World w)
    {
        var m = Plugin.New(Base, PluginStyle.Full, "test", "made-up master");
        var keys = new Dictionary<string, string>();
        foreach (var n in new[] { "G_Misc", "G_Later", "G_Del", "G_Same" })
        {
            var x = m.MiscItems.AddNew(n);
            x.Value = 10;
            keys[n] = x.FormKey.ToString();
        }
        var misc = m.MiscItems.First();
        var cell = new Cell(m) { EditorID = "G_Cell" };
        foreach (var (n, x) in new[] { ("G_Ref", 1f), ("G_Ref2", 4f) })
        {
            var r = new PlacedObject(m) { EditorID = n, Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(x, x + 1, x + 2) };
            cell.Temporary.Add(r);
            keys[n] = r.FormKey.ToString();
        }
        m.Cells.Add(Block(cell));
        using (var g0 = new GameData(w.Dir)) PluginWriter.Write(m, w.Dir, g0, NoGap);

        using var g = new GameData(w.Dir);
        var b = g.Open(Base);
        MiscItem Copy(StarfieldMod mod, string eid) { var x = (MiscItem)b.MiscItems.Single(i => i.EditorID == eid).DeepCopy(); mod.MiscItems.Add(x); return x; }
        Cell CellCopy() => (Cell)b.EnumerateMajorRecords<ICellGetter>().Single().DeepCopy();
        var opts = new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base)] };

        var modX = Plugin.New("GbModX.esm", PluginStyle.Full, "test", "an earlier mod");
        Copy(modX, "G_Misc").Value = 50;
        Copy(modX, "G_Del").Value = 60;
        Copy(modX, "G_Same");
        var xc = CellCopy();
        foreach (var r in xc.Temporary.Where(r => r.EditorID == "G_Ref2").ToList()) xc.Temporary.Remove(r);
        foreach (var r in xc.Temporary.OfType<PlacedObject>()) r.Position = new P3Float(9, 2, 3);
        modX.Cells.Add(Block(xc));
        PluginWriter.Write(modX, w.Dir, g, opts);

        var c = Plugin.New("GbClean.esm", PluginStyle.Full, "test", "the plugin to clean");
        foreach (var n in new[] { "G_Misc", "G_Later", "G_Same", "G_Del" }) Copy(c, n);
        c.Cells.Add(Block(CellCopy()));
        var dir = w.Sub("build-clean");
        PluginWriter.Write(c, dir, g, opts);
        var bytes = File.ReadAllBytes(Path.Combine(dir, "GbClean.esm"));
        bytes = PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, _) =>
        {
            var eid = Subrecords.Parse(PluginEdit.Body(bytes, rec), out var _p).FirstOrDefault(f => f.Type == "EDID").Data is { } e ? System.Text.Encoding.UTF8.GetString(e).TrimEnd('\0') : null;
            return eid == "G_Del" ? new PluginEdit.RecordChange(rec.FormId, null) { Replace = [], Flags = rec.Flags | Flags.Deleted } : null;
        });
        var clean = Path.Combine(w.Dir, "GbClean.esm");
        File.WriteAllBytes(clean, bytes);

        var y = Plugin.New("GbModY.esm", PluginStyle.Full, "test", "a later mod");
        Copy(y, "G_Later").Value = 99;
        PluginWriter.Write(y, w.Dir, g, opts);

        var txt = Path.Combine(w.Dir, "plugins.txt");
        File.WriteAllLines(txt, ["# made up", "*" + Base, "*GbModX.esm", "*GbClean.esm", "*GbModY.esm"]);
        return (txt, clean, keys);
    }

    static (int Exit, JsonElement Plugin, string Err) Json(params string[] a)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var x = CleanCommand.Run(a, "0.0.0", "", o, e);
        using var doc = JsonDocument.Parse(o.ToString());
        return (x, doc.RootElement.GetProperty("plugins")[0].Clone(), e.ToString());
    }

    // 8. with the load order, each removed record the plugin was undoing names the earlier mod whose change wins again:
    // a MISC outside cells through ConflictAnalyzer (with the field), a REFR raw, and a restored deleted record raw. A
    // record the earlier mod didn't change, one only the master holds and one a later mod overrides give nothing back.
    [Fact]
    public void GivesBack_NamesTheEarlierModWhoseChangeWinsAgain()
    {
        using var w = new World();
        var (txt, clean, keys) = LoadOrder(w);
        var (exit, p, err) = Json(clean, "--data", w.Dir, "--plugins", txt, "--preview", "--restore-deleted", "--json");
        Assert.True(exit == 0, err);
        Assert.Equal("preview", p.GetProperty("result").GetString());
        var g = p.GetProperty("givesBack");
        Assert.True(g.GetProperty("active").GetBoolean());
        Assert.Contains("plugins.txt", g.GetProperty("loadOrder").GetString());
        var items = g.GetProperty("items").EnumerateArray().ToList();
        var by = items.ToDictionary(i => i.GetProperty("formKey").GetString()!, StringComparer.OrdinalIgnoreCase);

        Assert.Equal("GbModX.esm", by[keys["G_Misc"]].GetProperty("plugin").GetString());
        Assert.Equal("ITM", by[keys["G_Misc"]].GetProperty("removed").GetString());
        Assert.Contains("Value", by[keys["G_Misc"]].GetProperty("fields").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("GbModX.esm", by[keys["G_Ref"]].GetProperty("plugin").GetString());
        Assert.Equal("ITM", by[keys["G_Ref"]].GetProperty("removed").GetString());
        Assert.Equal("GbModX.esm", by[keys["G_Del"]].GetProperty("plugin").GetString());
        Assert.Equal("restored", by[keys["G_Del"]].GetProperty("removed").GetString());
        foreach (var n in new[] { "G_Same", "G_Ref2", "G_Later" }) Assert.False(by.ContainsKey(keys[n]), n);
        Assert.Equal(3, items.Count);   // the cell, removed in the second pass, is GbModX's cell unchanged: nothing back
        Assert.Equal(1, g.GetProperty("laterWins").GetInt32());   // G_Later: GbModY wins anyway
    }

    // 8. the console names the mods, and without a load order there is no report 8; a plugin that isn't active in the
    // load order gets the "isn't active" line
    [Fact]
    public void GivesBack_ConsoleAndNoLoadOrder()
    {
        using var w = new World();
        var (txt, clean, _) = LoadOrder(w);
        var o = new StringWriter();
        Assert.Equal(0, CleanCommand.Run([clean, "--data", w.Dir, "--plugins", txt, "--preview"], "0.0.0", "", o, new StringWriter()));
        Assert.Contains("what cleaning gives back: 2 records the plugin was undoing now show the earlier mod's change again: GbModX.esm (2)", o.ToString());
        Assert.Contains("GbModX.esm's Value wins again", o.ToString());

        var (_, p, _) = Json(clean, "--data", w.Dir, "--preview", "--json");
        Assert.Equal(JsonValueKind.Null, p.GetProperty("givesBack").ValueKind);

        File.WriteAllLines(txt, ["*" + Base, "*GbModX.esm", "GbClean.esm", "*GbModY.esm"]);
        var o3 = new StringWriter();
        Assert.Equal(0, CleanCommand.Run([clean, "--data", w.Dir, "--plugins", txt, "--preview"], "0.0.0", "", o3, new StringWriter()));
        Assert.Contains("isn't active", o3.ToString());
    }

    // 8. an earlier mod's cell that differs from the master's only in XCLC's three unused bytes (the grid's padding after
    // the land-flags byte) gives nothing back; one whose land-flags byte differs does (a real load order's batch run
    // listed two cells whose earlier mod changed only that padding). Checked: on the code before the fix
    // (CleanReports.GivesBack hashing the whole XCLC) the padding-only cell was listed and this test failed.
    [Fact]
    public void GivesBack_CellGridPaddingIsNotAChange()
    {
        using var w = new World();
        var m = Plugin.New(Base, PluginStyle.Full, "test", "made-up master");
        var keys = new Dictionary<string, string>();
        foreach (var (n, x) in new[] { ("P_Pad", 1), ("P_Flag", 2) })
        {
            var c = new Cell(m) { EditorID = n, Grid = new CellGrid { Point = new P2Int(x, 0), Flags = 0 } };
            m.Cells.Add(Block(c));
            keys[n] = c.FormKey.ToString();
        }
        using (var g0 = new GameData(w.Dir)) PluginWriter.Write(m, w.Dir, g0, NoGap);

        using var g = new GameData(w.Dir);
        var b = g.Open(Base);
        Cell CellCopy(string eid) => (Cell)b.EnumerateMajorRecords<ICellGetter>().Single(c => c.EditorID == eid).DeepCopy();
        var opts = new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base)] };

        var modX = Plugin.New("PdModX.esm", PluginStyle.Full, "test", "an earlier mod");
        var pad = CellCopy("P_Pad");
        pad.Grid!.Flags = (CellGrid.Flag)unchecked((int)0x56849800);   // land flags 0, junk in the unused bytes
        var flag = CellCopy("P_Flag");
        flag.Grid!.Flags = (CellGrid.Flag)unchecked((int)0x56849801);  // land flags 1: a real change
        modX.Cells.Add(Block(pad));
        modX.Cells.Add(Block(flag));
        PluginWriter.Write(modX, w.Dir, g, opts);

        var cm = Plugin.New("PdClean.esm", PluginStyle.Full, "test", "the plugin to clean");
        cm.Cells.Add(Block(CellCopy("P_Pad")));
        cm.Cells.Add(Block(CellCopy("P_Flag")));
        PluginWriter.Write(cm, w.Dir, g, opts);
        var txt = Path.Combine(w.Dir, "plugins.txt");
        File.WriteAllLines(txt, ["*" + Base, "*PdModX.esm", "*PdClean.esm"]);

        using var outs = new World();   // w.Dir holds the made-up Starfield.esm, so clean never writes there
        var (exit, p, err) = Json(Path.Combine(w.Dir, "PdClean.esm"), "--data", w.Dir, "--plugins", txt, "--out", Path.Combine(outs.Dir, "out"), "--preview", "--json");
        Assert.True(exit == 0, err);
        Assert.Equal(2, p.GetProperty("itm").GetProperty("removed").GetInt32());
        var listed = p.GetProperty("givesBack").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("formKey").GetString()).ToList();
        Assert.Contains(keys["P_Flag"], listed, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(keys["P_Pad"], listed, StringComparer.OrdinalIgnoreCase);
    }

    // 8. a --plugins file that doesn't exist stops the run before anything is cleaned (exit 2)
    [Fact]
    public void GivesBack_AMissingPluginsTxtIsRefused()
    {
        using var w = new World();
        var (_, clean, _) = LoadOrder(w);
        var o = new StringWriter();
        Assert.Equal(2, CleanCommand.Run([clean, "--data", w.Dir, "--plugins", Path.Combine(w.Dir, "nope.txt"), "--preview"], "0.0.0", "", o, new StringWriter()));
        Assert.Contains("RESULT: CANNOT CLEAN (the load order can't be used", o.ToString());
    }

    // 9. a placed ref only moved, by the threshold or more, is listed (never changed); a near-ITM, a moved ref with
    // another change and an identical copy aren't
    [Fact]
    public void Accidental_ListsRefsOnlyMoved()
    {
        using var w = new World();
        var (path, _) = CleanNoiseTests.Build(w, "moved", PluginStyle.Full);
        var input = File.ReadAllBytes(path);
        using var set = DataFolder.MastersFor(w.Dir);
        set.Open(Base);
        foreach (var remove in new[] { false, true })
        {
            var r = Clean.RemoveNoise(input, Path.GetFileName(path), set, remove);
            var m = Assert.Single(r.Moved);
            Assert.Equal("N_Big", m.EditorId);
            Assert.Equal("position Y", m.Field);
            Assert.InRange(m.Largest, 0.004, 0.006);
        }
        var (_, p, _) = Json(path, "--data", w.Dir, "--preview", "--json");
        Assert.Equal("N_Big", Assert.Single(p.GetProperty("accidental").EnumerateArray().ToList()).GetProperty("editorId").GetString());
    }

    static Style WorldStyles(string m) => m == World.Medium ? Style.Medium : m == World.Light ? Style.Light : Style.Full;

    // 10. the light-slot chance by style and own IDs (a full plugin numbers its own records after its full masters only)
    [Fact]
    public void LightSlot_JudgesTheOwnIds()
    {
        using var w = new World();
        Assert.Equal("light", CleanReports.JudgeLight(w.CleanBytes, "GbTest.esm", WorldStyles).Verdict);
        var medium = File.ReadAllBytes(w.Patch("medium", b => { Bytes.SetU32(b, 8, (Bytes.U32(b, 8) & ~Flags.Light) | Flags.Medium); return b; }));
        Assert.Equal("medium", CleanReports.JudgeLight(medium, "GbTest.esm", WorldStyles).Verdict);

        var full = File.ReadAllBytes(w.Patch("full", b => { Bytes.SetU32(b, 8, Bytes.U32(b, 8) & ~Flags.Light); return b; }));
        var ok = CleanReports.JudgeLight(full, "GbTest.esm", WorldStyles);
        Assert.Equal("set-light", ok.Verdict);
        Assert.True(ok.OwnRecords > 0);
        Assert.Contains("--set-light", ok.Text);

        var outside = File.ReadAllBytes(w.Patch("outside", b =>
        {
            Bytes.SetU32(b, 8, Bytes.U32(b, 8) & ~Flags.Light);
            var kw = Bytes.Items(b).First(i => !i.Group && i.Sig == "KYWD");
            Bytes.SetU32(b, kw.Off + 12, 0x01001000);   // own, full style: top byte = the 1 master
            return b;
        }));
        var c = CleanReports.JudgeLight(outside, "GbTest.esm", WorldStyles);
        Assert.Equal(("compact", 1, "KYWD 001000"), (c.Verdict, c.Outside, c.FirstOutside));
        Assert.Contains("compacting is needed", c.Text);
        Assert.Contains("--compact light --set-light` does both", c.Text);

        // `edit --compact` refuses a record below 000800, so the report doesn't name it as the way
        Bytes.SetU32(outside, Bytes.Items(outside).First(i => !i.Group && i.Sig == "KYWD").Off + 12, 0x01000700);
        c = CleanReports.JudgeLight(outside, "GbTest.esm", WorldStyles);
        Assert.Equal(("compact", 1, "KYWD 000700"), (c.Verdict, c.Outside, c.FirstOutside));
        Assert.Contains("sf-mod-check can't compact this plugin yet", c.Text);
        Assert.DoesNotContain("--compact light", c.Text);

        var many = Plugin.New("GbMany.esm", PluginStyle.Full, "test", "more own records than a light plugin holds");
        for (int i = 0; i <= LightSlot.Capacity; i++) many.Keywords.AddNew($"GbKw{i}");
        var dir = w.Sub("many");
        using (var g = new GameData(dir)) PluginWriter.Write(many, dir, g, NoGap);
        var t = CleanReports.JudgeLight(File.ReadAllBytes(Path.Combine(dir, "GbMany.esm")), "GbTest.esm", WorldStyles);
        Assert.Equal(("too many", LightSlot.Capacity + 1), (t.Verdict, t.OwnRecords));
    }

    // the paragraph on what was left deleted names --restore-navmesh only where the report recommends it
    [Theory]
    [InlineData("NAVM", true, "The mod's author can bring back a navmesh that a master has with --restore-navmesh (see the opt-in fixes below), and the list below")]
    [InlineData("NAVM", false, "Whether to bring a navmesh back is covered by the opt-in fixes below, and the list below")]
    [InlineData("NAVM REFR", false, "Whether to bring a navmesh back is covered by the opt-in fixes below; sf-mod-check can't undelete the others yet,")]
    [InlineData("NAVM", null, "you don't need to do anything. sf-mod-check can't undelete them yet,")]
    [InlineData("REFR", true, "you don't need to do anything. sf-mod-check can't undelete them yet,")]
    public void LeftDeleted_NamesRestoreNavmeshOnlyWhereRecommended(string sig, bool? recommended, string expected)
    {
        var run = new CleanCommand.PluginRun { Name = "GbClean.esm", Result = "preview", Udr = new UdrFix { Output = [] } };
        foreach (var (s, i) in sig.Split(' ').Select((s, i) => (s, i))) run.Udr.Skipped.Add(new(s, $"00080{i + 1}:" + Base, "made-up reason"));
        if (recommended is { } yes) run.Recommended.Add(new("--restore-navmesh", 1, yes, "made-up why"));
        var report = new CleanReport { Version = "0.0.0", Input = new CleanInput(CleanInputKind.Plugin, "GbClean.esm", false), OutDir = "out", Preview = true, Exit = 0, Runs = [run] };
        var text = report.Markdown(report.Document()).Replace("\\", "");
        Assert.Contains(expected, text);
        if (!expected.Contains("--restore-navmesh (see")) Assert.DoesNotContain("can bring back a navmesh", text);
    }

    // the recommendations: --remove-noise when near-ITMs were found; --restore-navmesh only for navmeshes without the
    // plugin's own in the cell (not at all when every one has one); --restore-deleted named, never
    // recommended
    [Fact]
    public void Recommend_FollowsTheRules()
    {
        CleanRestore Nav(string fk, bool own) => new("NAVM", fk, null, Base) { Warning = own ? "the plugin adds its own navmesh in this cell" : null };
        var noise = new NoiseFix { Output = [] };
        noise.Available.Add(new("REFR", "000801:" + Base, null, Base, "position X", 0.0004));
        var restore = new RestoreFix { Output = [] };
        restore.Available.Add(Nav("000802:" + Base, true));
        restore.Available.Add(Nav("000803:" + Base, false));
        restore.Available.Add(new("DIAL", "000804:" + Base, null, Base));
        var r = CleanReports.Recommend(restore, noise);
        Assert.Equal([("--remove-noise", 1, true), ("--restore-navmesh", 1, true), ("--restore-deleted", 1, false)], r.Select(x => (x.Option, x.Count, x.Recommended)));

        var allOwn = new RestoreFix { Output = [] };
        allOwn.Available.Add(Nav("000802:" + Base, true));
        allOwn.Available.Add(Nav("000803:" + Base, true));
        var n = Assert.Single(CleanReports.Recommend(allOwn, null));
        Assert.Equal(("--restore-navmesh", 2, false), (n.Option, n.Count, n.Recommended));
        Assert.Empty(CleanReports.Recommend(new RestoreFix { Output = [] }, new NoiseFix { Output = [] }));
    }
}
