// `clean` (0.34.0), plan step B6, part 1: the report model and the two report files. NOTES.md "## 0.34.0
// (unreleased): clean" > "### B6 progress". One model (CleanReport) feeds --json, clean-report.md and
// clean-report.html; these tests prove the three carry the same facts. Every plugin is made up (CleanReportTests'
// load order). On the code before this step no report file was written and --json had no "reports", so they fail.
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace SfModCheck.Tests;

public class CleanReportFileTests
{
    static (int Exit, string Out, string Err) Run(params string[] a)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var x = CleanCommand.Run(a, "0.0.0", "", o, e);
        return (x, o.ToString(), e.ToString());
    }

    /// <summary>The facts a report must carry, taken from the JSON: the paths, and per plugin its name, result, counts,
    /// example records, dropped masters, restored records, proofs, what cleaning gives back and the opt-in fixes.</summary>
    static List<string> Facts(JsonElement root)
    {
        var f = new List<string> { root.GetProperty("outFolder").GetString()! };
        var rep = root.GetProperty("reports");
        f.Add(rep.GetProperty("md").GetString()!);
        f.Add(rep.GetProperty("html").GetString()!);
        foreach (var p in root.GetProperty("plugins").EnumerateArray())
        {
            f.Add(p.GetProperty("name").GetString()!);
            if (p.GetProperty("keptAt").GetString() is { } kept) f.Add(kept);
            var itm = p.GetProperty("itm");
            var n = itm.GetProperty("removed").GetInt32();
            f.Add($"{n} ITM");
            foreach (var x in itm.GetProperty("examples").EnumerateArray())
            {
                f.Add(x.GetProperty("formKey").GetString()!);
                if (x.GetProperty("editorId").GetString() is { Length: > 0 } eid) f.Add(eid);
            }
            foreach (var (k, v) in itm.GetProperty("byType").EnumerateObject().Select(x => (x.Name, x.Value.GetInt32()))) f.Add($"{v} {k}");
            foreach (var m in p.GetProperty("mastersDropped").EnumerateArray()) f.Add(m.GetString()!);
            foreach (var r in p.GetProperty("restore").GetProperty("restored").EnumerateArray()) f.Add(r.GetProperty("formKey").GetString()!);
            foreach (var pr in p.GetProperty("proofs").EnumerateArray())
                f.Add($"The {pr.GetProperty("name").GetString()} proof {(pr.GetProperty("passed").GetBoolean() ? "passed" : "FAILED")}");
            var g = p.GetProperty("givesBack");
            foreach (var x in g.GetProperty("items").EnumerateArray())
            {
                f.Add(x.GetProperty("formKey").GetString()!);
                f.Add(x.GetProperty("plugin").GetString()!);
            }
            foreach (var r in p.GetProperty("recommended").EnumerateArray()) f.Add(r.GetProperty("option").GetString()!);
            var h = p.GetProperty("header");
            if (h.GetProperty("hedrBefore").GetUInt32() != h.GetProperty("hedrAfter").GetUInt32())
                f.Add($"from {h.GetProperty("hedrBefore").GetUInt32().ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} to {h.GetProperty("hedrAfter").GetUInt32().ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}");
        }
        return f;
    }

    static string HtmlText(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", ""));

    // the three agree: every fact the JSON carries is in the MD and in the HTML's text; the HTML is self-contained
    // (no link to another file, no network), and the console names the report
    [Fact]
    public void Reports_CarryTheSameFactsAsTheJson()
    {
        using var w = new World();
        var (txt, clean, keys) = CleanReportTests.LoadOrder(w);
        using var outs = new World();   // w.Dir holds the made-up Starfield.esm, a game folder clean never writes to
        var outDir = Path.Combine(outs.Dir, "out");
        var (exit, json, err) = Run(clean, "--data", w.Dir, "--plugins", txt, "--restore-deleted", "--out", outDir, "--json");
        Assert.True(exit == 0, json + err);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(outDir, root.GetProperty("outFolder").GetString());
        var md = File.ReadAllText(Path.Combine(outDir, CleanReport.MdName));
        var html = File.ReadAllText(Path.Combine(outDir, CleanReport.HtmlName));
        Assert.Equal(Path.Combine(outDir, CleanReport.MdName), root.GetProperty("reports").GetProperty("md").GetString());
        var mdText = md.Replace("`", "");
        var htmlText = HtmlText(html);
        var facts = Facts(root);
        Assert.Contains(keys["G_Misc"], facts);   // the gives-back record is among the facts
        Assert.Contains("GbModX.esm", facts);
        foreach (var fact in facts)
        {
            Assert.True(mdText.Contains(fact, StringComparison.Ordinal), $"the MD lacks \"{fact}\"");
            Assert.True(htmlText.Contains(fact, StringComparison.Ordinal), $"the HTML lacks \"{fact}\"");
        }
        // the parts a player needs, in both
        foreach (var part in new[] { "What it is:", "Why it matters in game:", "What was done:", "How to install and undo", "What cleaning gives back", "To undo:" })
        {
            Assert.Contains(part, mdText);
            Assert.Contains(part, htmlText);
        }
        // self-contained: no stylesheet, script or image from elsewhere
        Assert.DoesNotMatch("<link |<script src=|<img |@import|url\\(", html);
        Assert.Contains("<style>", html);
        Assert.Contains("id=\"top\"", html);

        // the console run of the same input names the report, and writes the same facts
        var outDir2 = Path.Combine(outs.Dir, "out2");
        var (exit2, text, err2) = Run(clean, "--data", w.Dir, "--plugins", txt, "--restore-deleted", "--out", outDir2);
        Assert.True(exit2 == 0, text + err2);
        Assert.Contains($"report: {Path.Combine(outDir2, CleanReport.HtmlName)} (and {CleanReport.MdName} beside it)", text);
        var md2 = File.ReadAllText(Path.Combine(outDir2, CleanReport.MdName)).Replace("`", "");
        foreach (var fact in facts.Where(x => !x.StartsWith(outDir, StringComparison.Ordinal))) Assert.Contains(fact, md2);
    }

    // GbModX keeps its changes, so its master stays, and the report names the command that says why
    [Fact]
    public void A_report_whose_masters_all_stay_says_how_to_see_what_uses_one()
    {
        using var w = new World();
        var (txt, clean, _) = CleanReportTests.LoadOrder(w);
        using var outs = new World();
        var outDir = Path.Combine(outs.Dir, "out");
        var (exit, o, err) = Run(Path.Combine(Path.GetDirectoryName(clean)!, "GbModX.esm"), "--data", w.Dir, "--plugins", txt, "--out", outDir);
        Assert.True(exit == 0, o + err);
        Assert.Contains("every master is still used. `sf-mod-check find --plugin <plugin> --needs <master>` lists what uses one.", File.ReadAllText(Path.Combine(outDir, CleanReport.MdName)));
    }

    // a preview writes the two reports and nothing else (no plugin, no receipt), and says so
    [Fact]
    public void Preview_WritesOnlyTheReports()
    {
        using var w = new World();
        var (txt, clean, _) = CleanReportTests.LoadOrder(w);
        using var outs = new World();
        var outDir = Path.Combine(outs.Dir, "pv");
        var (exit, text, err) = Run(clean, "--data", w.Dir, "--plugins", txt, "--out", outDir, "--preview");
        Assert.True(exit == 0, text + err);
        Assert.Equal([CleanReport.HtmlName, CleanReport.MdName], Directory.EnumerateFileSystemEntries(outDir).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray());
        Assert.Contains($"report: {Path.Combine(outDir, CleanReport.HtmlName)} (and {CleanReport.MdName} beside it); a preview writes only the reports, no plugin and no receipt", text);
        Directory.Delete(outDir, true);
        var (_, json, _) = Run(clean, "--data", w.Dir, "--plugins", txt, "--out", outDir, "--preview", "--json");
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(Path.Combine(outDir, CleanReport.MdName), doc.RootElement.GetProperty("reports").GetProperty("md").GetString());
        Assert.True(doc.RootElement.GetProperty("preview").GetBoolean());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("plugins")[0].GetProperty("receipt").ValueKind);
        var md = File.ReadAllText(Path.Combine(outDir, CleanReport.MdName));
        Assert.Contains("This was a preview: no cleaned plugin and no receipt was written", md);
        Assert.Contains("Note for the mod's page (ready to paste)", md);
    }

    // B9 report checks (relay-0.34.0-proof step 8): a plain reader asked for a bottom line near the top, no claim that
    // contradicts "what cleaning gives back", author-only notes marked as such, and a count label that explains why the
    // header's count drops by more than the ITMs; the page check found long plugin names in section headings running
    // off a 375px screen, and the agreement check found the license only in the MD. Fails on the code before step 8.
    [Fact]
    public void Reports_TellThePlayerWhatToDo()
    {
        using var w = new World();
        var (txt, clean, _) = CleanReportTests.LoadOrder(w);
        using var outs = new World();
        var outDir = Path.Combine(outs.Dir, "out");
        var (exit, text, err) = Run(clean, "--data", w.Dir, "--plugins", txt, "--out", outDir);
        Assert.True(exit == 0, text + err);
        var md = File.ReadAllText(Path.Combine(outDir, CleanReport.MdName));
        var html = File.ReadAllText(Path.Combine(outDir, CleanReport.HtmlName));
        foreach (var t in new[] { md.Replace("`", ""), HtmlText(html) })
        {
            Assert.Contains("What to do: nothing is required.", t);
            Assert.Contains("an ITM is a record the plugin copies unchanged from one of its masters", t);
            Assert.DoesNotContain("None of them changes what the mod does", t);
            Assert.Contains("None of them changes the mod's own content", t);
            Assert.Contains("The safe fixes run every time", t);
            Assert.Contains("Records and groups (the header's count)", t);
            Assert.Contains("If you like, send this to the mod's author", t);
            // code-review round 5: both places that suggest sending the report warn that it shows local folders
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(t, "which can include your Windows user name; check them before you send it").Count);
            Assert.Contains("a lightning-bolt icon", t);
            Assert.Contains("GPL-3.0", t);
        }
        // headings and paragraphs inside sections wrap a long plugin name instead of widening the page
        Assert.Matches(@"section h2, section h3, section h4, section p, section li \{ overflow-wrap: anywhere; \}", html);
    }

    // the For the mod's author part says it holds nothing for the player to do
    [Fact]
    public void ForTheAuthor_SaysItIsForTheAuthor()
    {
        var r = new CleanCommand.PluginRun { Name = "Big.esm", Result = "cleaned", Light = new LightSlot("too many", 3000, 0, null) };
        var paras = CleanReport.ForTheAuthor(r).OfType<ReportPara>().Select(p => p.Text).ToList();
        Assert.Equal("These notes are for the mod's author. There is nothing here for you to do.", paras[0]);
        Assert.Equal("Light slot (for the author; the cleaned copy is fine): this plugin can't be light: it has 3,000 own records, and a light plugin holds up to 2,048.", paras[1]);
    }

    // the Markdown escapes what would start markup, and code spans can't be broken by a backtick in a name
    [Fact]
    public void Markdown_EscapesNamesFromThePlugin()
    {
        Assert.Equal("`a'b`", CleanReport.C("a`b"));
        Assert.Equal("`X` (`000800:A.esm`)", CleanReport.Rec("000800:A.esm", "X"));
    }
}
