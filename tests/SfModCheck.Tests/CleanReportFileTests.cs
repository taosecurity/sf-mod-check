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

    // the Markdown escapes what would start markup, and code spans can't be broken by a backtick in a name
    [Fact]
    public void Markdown_EscapesNamesFromThePlugin()
    {
        Assert.Equal("`a'b`", CleanReport.C("a`b"));
        Assert.Equal("`X` (`000800:A.esm`)", CleanReport.Rec("000800:A.esm", "X"));
    }
}
