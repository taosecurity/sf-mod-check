// 0.36.0: records Mutagen lists but can't read in full are named by check, conflict, find --refs and clean (FullRead).
// Mutagen reads a field only when something asks for it, so 0.35.1 passed a real plugin without a word although one
// location's PlanetID throws: its component has a 1-byte YNAM, which Mutagen takes for the location's own 4-byte one.
// Every plugin is made up: the same 1-byte YNAM in a location, a 1-byte scale in a placed object and a 1-byte priority
// in a dialogue topic. Every test uses only the commands and APIs that existed before the change.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class FullReadTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Base.esm with the keyword FB_Kw, and FrMod.esm on it: the locations FR_Bad and FR_Good (both hold
    /// FB_Kw), the cell FR_Cell with the placed object FR_Ref, and the quest FR_Quest with the topic FR_Topic. bad
    /// names the records that get a field one byte long.</summary>
    internal static string Build(Sandbox s, params string[] bad)
    {
        var data = s.Sub("Data");
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        var kw = b.Keywords.AddNew("FB_Kw");
        var misc = b.MiscItems.AddNew("FB_Misc");
        using (var g0 = new GameData(data)) PluginWriter.Write(b, data, g0, NoGap);

        var m = Plugin.New("FrMod.esm", PluginStyle.Full, "test", "made-up mod");
        m.Locations.AddNew("FR_Bad").Keywords = [kw.ToLink<IKeywordGetter>()];
        m.Locations.AddNew("FR_Good").Keywords = [kw.ToLink<IKeywordGetter>()];
        var cell = new Cell(m) { EditorID = "FR_Cell" };
        cell.Temporary.Add(new PlacedObject(m) { EditorID = "FR_Ref", Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(1, 2, 3) });
        m.Cells.Add(CleanReportTests.Block(cell));
        var q = m.Quests.AddNew("FR_Quest");
        q.DialogTopics.Add(new DialogTopic(m) { EditorID = "FR_Topic", Quest = q.ToLink<IQuestGetter>() });
        using (var g = new GameData(data))
        {
            g.Open("Base.esm");
            PluginWriter.Write(m, data, g, NoGap);
        }
        var path = Path.Combine(data, "FrMod.esm");
        var bytes = File.ReadAllBytes(path);
        foreach (var (eid, field) in new[] { ("FR_Bad", "YNAM"), ("FR_Ref", "XSCL"), ("FR_Topic", "PNAM") })
        {
            if (!bad.Contains(eid)) continue;
            int cut = 0;
            bytes = PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, stored) =>
            {
                var f = Subrecords.Parse(PluginEdit.Body(bytes, rec), out _);
                if (System.Text.Encoding.UTF8.GetString(f.FirstOrDefault(x => x.Type == "EDID").Data ?? []).TrimEnd('\0') != eid) return null;
                cut++;
                return new PluginEdit.RecordChange(rec.FormId, _ => PluginEdit.PackFields(f.Where(x => x.Type != field).Append((field, new byte[] { 1 }))));
            });
            Assert.Equal(1, cut);
        }
        File.WriteAllBytes(path, bytes);
        return path;
    }

    static string PluginsTxt(Sandbox s)
    {
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*FrMod.esm"]);
        return txt;
    }

    static List<Finding> Reads(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var r = Checker.Run(new Options { Plugin = path, DataDir = dir, DataIsOwnFolder = true, MastersDirs = [dir], NoAssets = true });
        return r.Findings.Where(f => f.Check == "read").ToList();
    }

    static (int Exit, string Out, string Err) Clean(params string[] a)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var x = CleanCommand.Run(a, "0.0.0", "", o, e);
        return (x, o.ToString(), e.ToString());
    }

    [Fact]
    public void Check_names_a_record_with_a_field_Mutagen_cannot_read()
    {
        using var s = new Sandbox();
        var f = Assert.Single(Reads(Build(s, "FR_Bad")));
        Assert.Equal("WARNING", f.Severity);
        Assert.StartsWith("Mutagen can't read every field of 1 record (1 LCTN) of this plugin: LCTN ", f.Text);
        Assert.Contains("FR_Bad (PlanetID: ", f.Text);
        Assert.DoesNotContain("FR_Good", f.Text);
    }

    // a child record is named once, on itself, not on the cell, quest or topic that holds it
    [Fact]
    public void Check_names_a_child_record_and_not_its_parent()
    {
        using var s = new Sandbox();
        var f = Assert.Single(Reads(Build(s, "FR_Ref", "FR_Topic")));
        Assert.StartsWith("Mutagen can't read every field of 2 records (1 DIAL, 1 REFR) of this plugin: ", f.Text);
        Assert.Contains("FR_Ref (Scale: ", f.Text);
        Assert.Contains("FR_Topic (Priority: ", f.Text);
        Assert.DoesNotContain("FR_Cell", f.Text);
        Assert.DoesNotContain("FR_Quest", f.Text);
    }

    // counted and listed apart from the load-order problems, in the RESULT line and all three reports
    [Fact]
    public void Conflict_counts_it_apart_from_the_load_order_problems()
    {
        using var s = new Sandbox();
        var data = Path.GetDirectoryName(Build(s, "FR_Bad"))!;
        var outDir = Path.Combine(s.Dir, "report");
        var (code, stdout, stderr) = ExeTests.RunSplit("conflict", "--data", data, "--plugins", PluginsTxt(s), "--out", outDir, "--no-assets");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains(", 0 load-order problems, 1 record not read in full (report: ", stdout);
        var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "conflicts.json"))).RootElement;
        Assert.Equal(0, json.GetProperty("loadOrderProblems").GetArrayLength());
        Assert.StartsWith("FrMod.esm: Mutagen can't read every field of 1 record (1 LCTN)", Assert.Single(json.GetProperty("recordsNotRead").EnumerateArray()).GetString());
        var md = File.ReadAllText(Path.Combine(outDir, "report.md"));
        Assert.Contains("| Records not read in full | 1 |", md);
        Assert.Contains("## Records not read in full", md);
        Assert.DoesNotContain("## Load-order problems", md);
        Assert.Contains("<h2 id=\"not-read\">Records not read in full</h2>", File.ReadAllText(Path.Combine(outDir, "report.html")));
    }

    // the link the record holds is still found, and the unread field is named
    [Fact]
    public void Find_refs_lists_the_record_and_notes_what_it_could_not_read()
    {
        using var s = new Sandbox();
        var path = Build(s, "FR_Bad");
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "FB_Kw", "--plugin", path, "--data", Path.GetDirectoryName(path)!, "--refs");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("FR_Bad [", stdout);
        Assert.Contains("FR_Good [", stdout);
        Assert.Contains("note: records not read in full: FrMod.esm: Mutagen can't read every field of 1 record (1 LCTN)", stderr);
    }

    [Fact]
    public void Clean_names_it()
    {
        using var s = new Sandbox();
        var path = Build(s, "FR_Bad");
        var data = Path.GetDirectoryName(path)!;
        var (_, text, err) = Clean(path, "--data", data, "--preview");
        Assert.True(text.Contains("read in part: 1 record (1 LCTN) with a field Mutagen can't read, kept in the plugin, e.g. ", StringComparison.Ordinal), text + err);
        Assert.Contains("(FR_Bad): PlanetID: ", text);
        var (_, json, _) = Clean(path, "--data", data, "--preview", "--json");
        Assert.Contains("\"partlyRead\"", json);
        Assert.Contains("FR_Bad", json);
    }

    // a plugin Mutagen reads whole gets nothing new (this one passes on the old code too)
    [Fact]
    public void A_plugin_read_whole_gets_no_new_line()
    {
        using var s = new Sandbox();
        var path = Build(s);
        var data = Path.GetDirectoryName(path)!;
        Assert.Empty(Reads(path));
        var (code, stdout, stderr) = ExeTests.RunSplit("conflict", "--data", data, "--plugins", PluginsTxt(s), "--out", Path.Combine(s.Dir, "report"), "--no-assets");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains(", 0 load-order problems (report: ", stdout);
        Assert.DoesNotContain("not read in full", File.ReadAllText(Path.Combine(s.Dir, "report", "report.md")), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("read in part", Clean(path, "--data", data, "--preview").Out);
    }
}
