// `clean` (0.34.0), plan step B6, part 2: the receipt beside each kept plugin, the second-run messages, the author note.
// NOTES.md "### B6 progress". Made-up plugins only (CleanCliTests' kind). On the code before this step no receipt was
// written, a second run said only "already clean: nothing to fix", and a report had no author note, so these fail.
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuildKit;
using Xunit;

namespace SfModCheck.Tests;

public class CleanReceiptTests
{
    static (int Exit, string Out, string Err) R(params string[] a)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var x = CleanCommand.Run(a, "0.0.0", "", o, e);
        return (x, o.ToString(), e.ToString());
    }

    static string Made(World w, string file, PluginStyle style = PluginStyle.Full)
    {
        var path = CleanHeaderTests.Build(w, file, style, CleanHeaderTests.Five);
        var b = File.ReadAllBytes(path);
        File.WriteAllBytes(path, CleanHeaderTests.WithHeader(b, [CleanHeaderTests.StoredId(b, "REFR")]));
        return path;
    }

    static string Hex(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    // the receipt: input and output SHA-256, version, date and the fixes' counts, beside the kept plugin
    [Fact]
    public void Receipt_SitsBesideTheKeptPlugin()
    {
        using var w = new World();
        var path = Made(w, "run");
        var inSha = Hex(path);
        var r = R(path, "--data", w.Dir, "--quiet");
        Assert.True(r.Exit == 0, r.Out + r.Err);
        var kept = Path.Combine(w.Dir, "run-cleaned", "run.esm");
        var receipt = kept + CleanReceipt.Suffix;
        Assert.True(File.Exists(receipt));
        Assert.Contains($", receipt run.esm{CleanReceipt.Suffix}", r.Out);
        using var doc = JsonDocument.Parse(File.ReadAllText(receipt));
        var j = doc.RootElement;
        Assert.Equal("0.0.0", j.GetProperty("version").GetString());
        Assert.Equal("run.esm", j.GetProperty("plugin").GetString());
        Assert.Equal(DateTime.Now.ToString("yyyy-MM-dd"), j.GetProperty("date").GetString());
        Assert.Equal(inSha, j.GetProperty("inputSha256").GetString());
        Assert.Equal(Hex(kept), j.GetProperty("outputSha256").GetString());
        Assert.NotEqual(inSha, Hex(kept));
        Assert.True(j.GetProperty("fixes").GetProperty("itmsRemoved").GetInt32() > 0);
        Assert.True(j.GetProperty("fixes").GetProperty("mastersDropped").GetInt32() > 0);
        // the report names it, and --json carries its path
        var md = File.ReadAllText(Path.Combine(w.Dir, "run-cleaned", CleanReport.MdName));
        Assert.Contains($"run.esm{CleanReport.MdName.Replace("clean-report.md", "")}{CleanReceipt.Suffix}", md.Replace("`", ""));
    }

    // a second run on the kept copy, its receipt beside it: "already cleaned by <version> on <date>"
    [Fact]
    public void SecondRun_OnTheKeptCopySaysAlreadyCleaned()
    {
        using var w = new World();
        var path = Made(w, "run");
        Assert.Equal(0, R(path, "--data", w.Dir, "--quiet").Exit);
        var kept = Path.Combine(w.Dir, "run-cleaned", "run.esm");
        var again = R(kept, "--data", w.Dir, "--quiet");
        Assert.True(again.Exit == 0, again.Out + again.Err);
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        Assert.Contains($"already clean: nothing to fix (already cleaned by sf-mod-check 0.0.0 on {today}), not written", again.Out);
        var j = R(kept, "--data", w.Dir, "--json");
        using var doc = JsonDocument.Parse(j.Out);
        var p = doc.RootElement.GetProperty("plugins")[0];
        Assert.Equal("already clean", p.GetProperty("result").GetString());
        Assert.Equal($"already cleaned by sf-mod-check 0.0.0 on {today}", p.GetProperty("previous").GetString());
        Assert.Equal(Hex(kept), p.GetProperty("inputSha256").GetString());
        // a second run never writes a receipt of its own (nothing was kept)
        Assert.False(File.Exists(Path.Combine(w.Dir, "run-cleaned-2", "run.esm" + CleanReceipt.Suffix)));
    }

    // a receipt beside a plugin that is neither its output nor its input: the mod changed since, so clean again
    [Fact]
    public void SecondRun_AChangedPluginBesideAReceiptSaysCleanAgain()
    {
        using var w = new World();
        var path = Made(w, "run");
        Assert.Equal(0, R(path, "--data", w.Dir, "--quiet").Exit);
        var receipt = Path.Combine(w.Dir, "run-cleaned", "run.esm" + CleanReceipt.Suffix);
        // a different plugin (another style) saved over the name, with the old receipt beside it
        var other = Made(w, "other", PluginStyle.Light);
        var box = w.Sub("box");
        File.Copy(other, Path.Combine(box, "run.esm"));
        File.Copy(receipt, Path.Combine(box, "run.esm" + CleanReceipt.Suffix));
        var r = R(Path.Combine(box, "run.esm"), "--data", w.Dir, "--quiet");
        Assert.True(r.Exit == 0, r.Out + r.Err);
        Assert.Contains("note: the mod changed since: clean again", r.Out);
        Assert.Contains("RESULT: CLEANED", r.Out);
        var md = File.ReadAllText(Path.Combine(box, "run-cleaned", CleanReport.MdName));
        Assert.Contains("he mod changed since: clean again", md);
    }

    // a receipt whose input is this plugin, with no cleaned copy beside it, is nothing new; a damaged receipt is ignored
    [Fact]
    public void SecondRun_ReceiptForThisInputOrADamagedOneChangesNothing()
    {
        using var w = new World();
        var path = Made(w, "run");
        Assert.Equal(0, R(path, "--data", w.Dir, "--quiet").Exit);
        var receipt = Path.Combine(w.Dir, "run-cleaned", "run.esm" + CleanReceipt.Suffix);
        File.Copy(receipt, path + CleanReceipt.Suffix);   // the receipt beside the ORIGINAL (its input matches)
        var r = R(path, "--data", w.Dir, "--quiet", "--out", Path.Combine(w.Dir, "again"));
        Assert.True(r.Exit == 0, r.Out + r.Err);
        Assert.DoesNotContain("note:", r.Out);
        Assert.Contains("RESULT: CLEANED", r.Out);
        File.WriteAllText(path + CleanReceipt.Suffix, "{ not json");
        var r2 = R(path, "--data", w.Dir, "--quiet", "--out", Path.Combine(w.Dir, "again2"));
        Assert.True(r2.Exit == 0, r2.Out + r2.Err);
        Assert.DoesNotContain("note:", r2.Out);
    }

    // the author note: in the JSON, the Markdown and the HTML text, with counts, examples and the reproduce command
    [Fact]
    public void AuthorNote_IsInTheJsonAndBothReports()
    {
        using var w = new World();
        var path = Made(w, "run");
        var r = R(path, "--data", w.Dir, "--json");
        Assert.True(r.Exit == 0, r.Out + r.Err);
        using var doc = JsonDocument.Parse(r.Out);
        var note = doc.RootElement.GetProperty("plugins")[0].GetProperty("authorNote").GetString()!;
        Assert.Contains("run.esm", note);
        Assert.Contains("ITM", note);
        Assert.Contains("sf-mod-check clean run.esm --preview", note);
        Assert.Contains("I haven't uploaded anything", note);
        var outDir = Path.Combine(w.Dir, "run-cleaned");
        var md = File.ReadAllText(Path.Combine(outDir, CleanReport.MdName)).Replace("`", "");
        var html = WebUtility.HtmlDecode(Regex.Replace(File.ReadAllText(Path.Combine(outDir, CleanReport.HtmlName)), "<[^>]+>", "")).Replace("`", "");
        var plain = note.Replace("`", "");
        Assert.Contains(plain.Replace("*", "\\*"), md);
        Assert.Contains(plain, html);
        Assert.Contains("Note for the mod's page (ready to paste)", md);
        // an already clean plugin has nothing to send
        var again = R(Path.Combine(outDir, "run.esm"), "--data", w.Dir, "--json");
        using var d2 = JsonDocument.Parse(again.Out);
        Assert.Equal(JsonValueKind.Null, d2.RootElement.GetProperty("plugins")[0].GetProperty("authorNote").ValueKind);
    }
}
