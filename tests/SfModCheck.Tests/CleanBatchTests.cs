// `clean` (0.34.0), plan step B5, last part: the batch run, `clean --plugins <Plugins.txt> --all` and
// `clean --mo2 <folder> --all`. NOTES.md "## 0.34.0 (unreleased): clean" > "### B5 progress". Every plugin is made up
// (CleanReportTests.LoadOrder). The code before this step stopped every --all run with exit 2 and a plain "isn't built
// yet" line, so each test here fails on it (no JSON to read, or exit 2 where 0 is expected).
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class CleanBatchTests
{
    const string Base = CleanUdrTests.Base;

    static (int Exit, string Out, string Err) Run(params string[] a)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var x = CleanCommand.Run(a, "0.0.0", "", o, e);
        return (x, o.ToString(), e.ToString());
    }

    static Dictionary<string, JsonElement> Plugins(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("plugins").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!, p => p.Clone(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Adds to the made-up load order: GbOff.esm (an ITM, turned off), GbOrphan.esm (active; its master
    /// GbGone.esm isn't in Data) and GbNotThere.esm (active; no file).</summary>
    static string MoreOf(World w, string txt)
    {
        var gone = Plugin.New("GbGone.esm", PluginStyle.Full, "test", "a master that isn't installed");
        gone.MiscItems.AddNew("G_Gone").Value = 1;
        var goneDir = w.Sub("not-installed");
        using (var g0 = new GameData(w.Dir)) PluginWriter.Write(gone, goneDir, g0, new WriteOptions { GapCheck = false, FixEffects = false });
        using (var g = new GameData(w.Dir, [goneDir]))
        {
            g.Open(Base);   // the writer needs every master open
            var orphan = Plugin.New("GbOrphan.esm", PluginStyle.Full, "test", "a mod whose master is missing");
            var x = (MiscItem)g.Open("GbGone.esm").MiscItems.First().DeepCopy();
            x.Value = 2;
            orphan.MiscItems.Add(x);
            PluginWriter.Write(orphan, w.Dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base), ModKey.FromFileName("GbGone.esm")] });

            var off = Plugin.New("GbOff.esm", PluginStyle.Full, "test", "a mod turned off");
            off.MiscItems.Add((MiscItem)g.Open(Base).MiscItems.Single(i => i.EditorID == "G_Same").DeepCopy());
            PluginWriter.Write(off, w.Dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base)] });
        }
        File.AppendAllLines(txt, ["GbOff.esm", "*GbOrphan.esm", "*GbNotThere.esm"]);
        return txt;
    }

    // --plugins --all: every active plugin in load order. The official one is skipped, the two with something to fix
    // are cleaned and kept under their own names (GbModX copies G_Same unchanged; GbClean is CleanReportTests'
    // plugin), the one with nothing to fix is "already clean" and not written, the turned-off one isn't looked at,
    // the one whose master is missing is refused and the missing file skipped. Exit 2, the worst. A progress line per
    // plugin goes to stderr, and each cleaned plugin gets report 8 from the same load order.
    [Fact]
    public void Batch_CleansEveryActiveModPluginAndExitsWithTheWorstCode()
    {
        using var w = new World();
        using var outs = new World();   // the made-up Starfield.esm makes w.Dir a game folder, which clean never writes to
        var (txt, _, _) = CleanReportTests.LoadOrder(w);
        MoreOf(w, txt);
        var outDir = Path.Combine(outs.Dir, "all");
        var (exit, json, err) = Run("--plugins", txt, "--data", w.Dir, "--all", "--out", outDir, "--json");
        Assert.True(exit == 2, err);
        using (var doc = JsonDocument.Parse(json))
        {
            Assert.Equal("loadorder", doc.RootElement.GetProperty("kind").GetString());
            Assert.Contains("plugins.txt", doc.RootElement.GetProperty("loadOrder").GetString());
            Assert.Equal(outDir, doc.RootElement.GetProperty("out").GetString());
        }
        var p = Plugins(json);
        Assert.Equal(["Starfield.esm", "GbModX.esm", "GbClean.esm", "GbModY.esm", "GbOrphan.esm", "GbNotThere.esm"], p.Keys.ToArray());
        string R(string n) => p[n].GetProperty("result").GetString()!;
        Assert.Equal("skipped", R(Base));
        Assert.Equal("cleaned", R("GbModX.esm"));
        Assert.Equal("cleaned", R("GbClean.esm"));
        Assert.Equal("already clean", R("GbModY.esm"));
        Assert.Equal("refused", R("GbOrphan.esm"));
        Assert.Contains("GbGone.esm", p["GbOrphan.esm"].GetProperty("reason").GetString());
        Assert.Equal("skipped", R("GbNotThere.esm"));
        Assert.Equal(1, p["GbModX.esm"].GetProperty("itm").GetProperty("removed").GetInt32());

        Assert.True(File.Exists(Path.Combine(outDir, "GbModX.esm")));
        Assert.True(File.Exists(Path.Combine(outDir, "GbClean.esm")));
        Assert.False(File.Exists(Path.Combine(outDir, "GbModY.esm")));
        Assert.False(File.Exists(Path.Combine(outDir, "GbOff.esm")));
        Assert.Contains("1 of 5: GbModX.esm", err);
        Assert.Contains("5 of 5: GbNotThere.esm", err);

        // report 8 in the batch: GbClean was undoing GbModX's G_Misc and G_Ref (the load order's copy of GbModX, not
        // its cleaned one)
        var g = p["GbClean.esm"].GetProperty("givesBack");
        Assert.True(g.GetProperty("active").GetBoolean());
        Assert.Equal(2, g.GetProperty("items").GetArrayLength());
        Assert.All(g.GetProperty("items").EnumerateArray(), i => Assert.Equal("GbModX.esm", i.GetProperty("plugin").GetString()));
    }

    // the console: one line for the official plugins and one per plugin with nothing to fix; --preview writes nothing.
    // The shared masters change nothing: GbClean's fixes are the same as in a run on GbClean alone.
    [Fact]
    public void Batch_ConsolePreviewAndTheSameFixesAsAlone()
    {
        using var w = new World();
        using var outs = new World();
        var (txt, clean, _) = CleanReportTests.LoadOrder(w);
        var outDir = Path.Combine(outs.Dir, "preview");
        var (exit, text, err) = Run("--plugins", txt, "--data", w.Dir, "--all", "--out", outDir, "--preview");
        Assert.True(exit == 0, err + text);
        Assert.Contains("clean --all: ", text);
        Assert.Contains("official plugins skipped (clean never changes those): 1 (Starfield.esm)", text);
        Assert.Contains("GbModY.esm: already clean", text);
        Assert.Contains("GbClean.esm:\n", text.Replace("\r\n", "\n"));
        Assert.Contains("what cleaning gives back: 2 records", text);
        Assert.Contains($"RESULT: PREVIEW (2 would be cleaned, 1 already clean, 1 skipped; only the reports written, in {outDir})", text);
        Assert.Equal([CleanReport.HtmlName, CleanReport.MdName], Directory.EnumerateFileSystemEntries(outDir).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray());
        Directory.Delete(outDir, true);

        var (_, batch, _) = Run("--plugins", txt, "--data", w.Dir, "--all", "--out", outDir, "--preview", "--json");
        var (_, alone, _) = Run(clean, "--data", w.Dir, "--preview", "--json");
        var b = Plugins(batch)["GbClean.esm"];
        var a = Plugins(alone)["GbClean.esm"];
        foreach (var part in new[] { "udr", "itm", "header", "lightSlot" })
            Assert.Equal(a.GetProperty(part).GetRawText(), b.GetProperty(part).GetRawText());
        Assert.Equal(a.GetProperty("mastersDropped").GetRawText(), b.GetProperty("mastersDropped").GetRawText());

        // the default output folder for a load order: Documents\sf-mod-check cleaned\all-<name>-<date>
        var docs = outs.Sub("docs");
        Assert.Equal(Path.Combine(docs, "sf-mod-check cleaned", "all-plugins-2026-12-15"),
            CleanCommand.DefaultOut(new CleanInput(CleanInputKind.LoadOrder, txt, true) { Name = "all-plugins" }, docs, new DateTime(2026, 12, 15)));
    }

    // --mo2 --all: the plugins are read from their MO2 mod folders, and a plugin's masters are found there too
    [Fact]
    public void Batch_Mo2ReadsEachPluginFromItsModFolder()
    {
        using var w = new World();
        using var outs = new World();
        using var m = new World();
        var (_, _, _) = CleanReportTests.LoadOrder(w);
        var inst = m.Sub("Instance");
        var profile = m.Sub(Path.Combine("Instance", "profiles", "Main"));
        foreach (var (mod, plugin) in new[] { ("ModX", "GbModX.esm"), ("ModC", "GbClean.esm") })
            File.Move(Path.Combine(w.Dir, plugin), Path.Combine(m.Sub(Path.Combine("Instance", "mods", mod)), plugin));
        File.WriteAllLines(Path.Combine(inst, "ModOrganizer.ini"), ["[General]", "selected_profile=@ByteArray(Main)"]);
        File.WriteAllLines(Path.Combine(profile, "modlist.txt"), ["# made-up", "+ModC", "+ModX"]);
        File.WriteAllLines(Path.Combine(profile, "plugins.txt"), ["# made-up", "*GbModX.esm", "*GbClean.esm", "*GbModY.esm"]);
        var outDir = Path.Combine(outs.Dir, "mo2");
        var (exit, json, err) = Run("--mo2", inst, "--data", w.Dir, "--all", "--out", outDir, "--json");
        Assert.True(exit == 0, err + json);
        var p = Plugins(json);
        Assert.Equal("cleaned", p["GbModX.esm"].GetProperty("result").GetString());
        Assert.Equal("cleaned", p["GbClean.esm"].GetProperty("result").GetString());
        Assert.Equal("already clean", p["GbModY.esm"].GetProperty("result").GetString());
        Assert.True(File.Exists(Path.Combine(outDir, "GbClean.esm")));
        Assert.Equal("GbModX.esm", p["GbClean.esm"].GetProperty("givesBack").GetProperty("items")[0].GetProperty("plugin").GetString());
        // the MO2 copies were read, never changed
        Assert.True(File.Exists(Path.Combine(inst, "mods", "ModC", "GbClean.esm")));
    }

    // B5 follow-up part 4 (the batch run's memory): SharedMasters reads each master file once for the whole run. Two
    // plugins with different master lists still get different sets, each holding only its own masters (so its link
    // cache can't let a non-master win), but the master they share is the same open copy, and it stays readable after
    // the set that opened it first is closed. On the code before the change each set opened its own copy of every
    // master (Starfield.esm once per master list: 84 times in a 157-plugin batch), so Assert.Same failed.
    [Fact]
    public void SharedMasters_ReadEachMasterOnceAcrossSets()
    {
        using var w = new World();
        CleanReportTests.LoadOrder(w);
        string[] dirs = [w.Dir];
        static string[] Names(MasterSet s) => s.LoadOrder.Select(m => m.ModKey.FileName.String).ToArray();
        using var shared = new CleanCommand.SharedMasters();

        var a = shared.For(w.Dir, dirs, [Base]);
        var first = a.TryOpen(Base);
        Assert.NotNull(first);
        var b = shared.For(w.Dir, dirs, [Base, "GbModX.esm"]);
        Assert.NotNull(b.TryOpen("GbModX.esm"));
        Assert.Same(first, b.TryOpen(Base));
        Assert.NotSame(a, b);
        Assert.Equal([Base], Names(a));
        Assert.Equal([Base, "GbModX.esm"], Names(b));
        Assert.Same(a, shared.For(w.Dir, dirs, [Base]));   // the same list gets the same set

        // a third list closes the oldest set, b (two are kept); the copies it used stay open for the others
        var modX = b.TryOpen("GbModX.esm");
        var c = shared.For(w.Dir, dirs, ["GbModX.esm"]);
        Assert.Same(modX, c.TryOpen("GbModX.esm"));
        Assert.Equal([Base, "GbModX.esm"], Names(c));   // a master's own master comes with it, as before
        Assert.Same(first, c.TryOpen(Base));
        Assert.Equal(3, shared.Opened);
        Assert.Contains(first!.MiscItems, i => i.EditorID == "G_Same");
        Assert.Contains(modX!.MiscItems, i => i.EditorID == "G_Same");
    }
}
