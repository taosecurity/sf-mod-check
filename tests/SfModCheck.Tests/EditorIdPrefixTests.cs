// --editorid-prefix and --editorid-exceptions (0.31.0, next step 14): every record a plugin adds starts with the
// prefix, overrides aren't listed, records with no EditorID are only counted, and the exceptions file's format (a
// comment anywhere, Name* prefixes, a BOM, an unused line as a WARNING). Made-up plugins only.
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class EditorIdPrefixTests
{
    static string Exceptions(Sandbox s, string text, bool bom = false)
    {
        var p = Path.Combine(s.Sub("ex"), "names.txt");
        File.WriteAllBytes(p, (bom ? [0xEF, 0xBB, 0xBF] : Array.Empty<byte>()).Concat(Encoding.UTF8.GetBytes(text)).ToArray());
        return p;
    }

    [Fact]
    public void Exceptions_file_format_comments_prefixes_and_blank_lines()
    {
        var ex = EditorIdPrefix.Parse("x.txt", "# whole-line comment\r\nOldName   # kept from another mod\n  Other_*\n\n\t\nPlain#no space before the comment\r");
        Assert.Equal(["OldName", "Plain"], ex.Names.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(["Other_"], ex.Prefixes);
        Assert.Equal(["OldName", "Other_*", "Plain"], ex.Lines);
    }

    [Fact]
    public void Exceptions_file_with_a_bom_reads_the_first_line_and_bad_files_are_refused()
    {
        using var s = new Sandbox();
        var ex = EditorIdPrefix.Read(Exceptions(s, "First\nSecond*\n", bom: true), out var err);
        Assert.NotNull(ex);
        Assert.Equal("", err);
        Assert.Contains("First", ex!.Names);   // not "﻿First"
        Assert.Null(EditorIdPrefix.Read(Path.Combine(s.Dir, "missing.txt"), out err));
        Assert.Contains("no such file", err);
        Assert.Null(EditorIdPrefix.Read(s.Sub("afolder"), out err));
        Assert.Contains("that is a folder", err);
        var latin1 = Path.Combine(s.Dir, "latin1.txt");
        File.WriteAllBytes(latin1, [0x41, 0xE9, 0x0A]);   // "Aé" in Latin-1: not UTF-8
        Assert.Null(EditorIdPrefix.Read(latin1, out err));
        Assert.Contains("isn't UTF-8", err);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ab c")]
    [InlineData("Ab\tc")]
    public void A_prefix_that_no_EditorID_can_start_with_is_refused(string prefix) => Assert.NotNull(EditorIdPrefix.BadPrefix(prefix));

    [Fact]
    public void No_check_without_the_option()
    {
        using var w = new World();
        var r = w.Check(w.Build("noopt", m => m.Keywords.AddNew("Other_Keyword")));
        Expect.No(r, "editorid-prefix");
        Assert.Null(r.EditorIdPrefixSummary);
    }

    [Fact]
    public void New_records_without_the_prefix_are_errors_overrides_are_not_and_no_EditorID_is_counted()
    {
        using var w = new World();
        var p = w.Build("prefix", m =>
        {
            m.Keywords.AddNew("Other_Keyword");
            m.Keywords.AddNew("sfm_LowerCase");                       // letter case counts, as the CK filter is typed
            m.Keywords.AddNew();                                      // no EditorID: counted, not listed
            m.Keywords.GetOrAddAsOverride(w.FullMod.Keywords.First()); // TF_Keyword: an override, never listed
        });
        var r = w.Check(p, o => o.EditorIdPrefix = "SFM_");
        Expect.Finding(r, "ERROR", "editorid-prefix", "Other_Keyword");
        Expect.Finding(r, "ERROR", "editorid-prefix", "sfm_LowerCase");
        Assert.Equal(2, r.Findings.Count(f => f.Check == "editorid-prefix"));
        Assert.DoesNotContain(r.Findings, f => f.Text.Contains("TF_Keyword") && f.Check == "editorid-prefix");
        Assert.NotNull(r.EditorIdPrefixSummary);
        Assert.Contains("to rename", r.EditorIdPrefixSummary);
        Assert.Contains(", 2 to rename, 1 without an EditorID", r.EditorIdPrefixSummary);
        Assert.Contains("(no exceptions file)", r.EditorIdPrefixSummary);
        // the clean plugin: every record it adds starts with SFM_
        var clean = w.Check(w.Build("prefixclean"), o => o.EditorIdPrefix = "SFM_");
        Expect.No(clean, "editorid-prefix");
        Assert.Contains("; 0 excepted (no exceptions file), 0 to rename, 0 without an EditorID", clean.EditorIdPrefixSummary);
    }

    [Fact]
    public void Exceptions_keep_names_and_an_unused_line_is_a_warning()
    {
        using var w = new World();
        using var s = new Sandbox();
        var p = w.Build("excepted", m =>
        {
            m.Keywords.AddNew("Inherited_One");
            m.Keywords.AddNew("Inherited_Two");
            m.Keywords.AddNew("OldName");
            m.Keywords.AddNew("StillBad");
        });
        var ex = EditorIdPrefix.Read(Exceptions(s, "Inherited_*   # another author's records\nOldName\nNeverUsed\nGone_*\n"), out _)!;
        var r = w.Check(p, o => { o.EditorIdPrefix = "SFM_"; o.EditorIdExceptions = ex; });
        Expect.Finding(r, "ERROR", "editorid-prefix", "StillBad");
        Assert.Single(r.Findings, f => f.Severity == "ERROR" && f.Check == "editorid-prefix");
        Expect.Finding(r, "WARNING", "editorid-prefix", "names.txt: NeverUsed matches no record the plugin adds");
        Expect.Finding(r, "WARNING", "editorid-prefix", "names.txt: Gone_* matches no record the plugin adds");
        Assert.Equal(2, r.Findings.Count(f => f.Severity == "WARNING" && f.Check == "editorid-prefix"));
        Assert.Contains("3 excepted (names.txt), 1 to rename", r.EditorIdPrefixSummary);
        Assert.Equal(["Inherited_*", "OldName"], r.EditorIdExceptionsUsed.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void Release_passes_the_options_to_each_plugin_and_reports_an_unused_line_once()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var pkg = s.Sub("RnPrefix");
        ReleaseNeedsTests.Write(pkg, "RnPrefixA.esm", (mod, _) => mod.Keywords.AddNew("Theirs_Keyword"));
        ReleaseNeedsTests.Write(pkg, "RnPrefixB.esm", (mod, _) => mod.Keywords.AddNew("Wrong_Keyword"));
        var ex = EditorIdPrefix.Read(Exceptions(s, "Theirs_*\nUnusedName\n"), out _)!;
        var f = ReleaseNeeds.Run(ReleaseNeedsTests.Context(s, pkg, data, o => { o.EditorIdPrefix = "RN_"; o.EditorIdExceptions = ex; })).ToList();
        var list = ReleaseNeedsTests.List(f);
        Assert.True(f.Any(x => x.Level == Level.Problem && x.Rule == "plugin-check" && x.Text.StartsWith("RnPrefixB.esm: [editorid-prefix]") && x.Text.Contains("Wrong_Keyword")), list);
        Assert.False(f.Any(x => x.Level == Level.Problem && x.Text.Contains("Theirs_Keyword")), list);
        // Theirs_* was used by plugin A, so it isn't unused for the run even though plugin B didn't use it
        Assert.False(f.Any(x => x.Text.Contains("Theirs_* matches no record")), list);
        Assert.Single(f, x => x.Level == Level.Warning && x.Text.Contains("UnusedName matches no record the plugins add"));
        Assert.True(f.Any(x => x.Level == Level.Note && x.Text.StartsWith("RnPrefixA.esm: editorid-prefix: 1 of 2 new records start with RN_; 1 excepted")), list);
        // without the option, release doesn't run the check
        using var s2 = new Sandbox();
        var none = ReleaseNeeds.Run(ReleaseNeedsTests.Context(s2, pkg, data)).ToList();
        Assert.DoesNotContain(none, x => x.Text.Contains("editorid-prefix"));
    }

    [Fact]
    public void Check_and_release_refuse_bad_option_values()
    {
        using var s = new Sandbox();
        var ex = Exceptions(s, "A\n");
        var (code, _, err) = ExeTests.RunSplit("check", "x.esm", "--editorid-exceptions", ex);
        Assert.Equal(2, code);
        Assert.Contains("works only with --editorid-prefix", err);
        (code, _, err) = ExeTests.RunSplit("check", "x.esm", "--editorid-prefix", "Ab c");
        Assert.Equal(2, code);
        Assert.Contains("no spaces", err);
        (code, _, err) = ExeTests.RunSplit("check", "x.esm", "--editorid-prefix", "Ab", "--editorid-exceptions", Path.Combine(s.Dir, "nope.txt"));
        Assert.Equal(2, code);
        Assert.Contains("no such file", err);
        string stdout;
        (code, stdout, err) = ExeTests.RunSplit("release", "x.zip", "--editorid-exceptions", ex);
        Assert.Equal(2, code);
        Assert.Contains("works only with --editorid-prefix", err);
        Assert.Contains("RESULT: CANNOT CHECK (bad arguments", stdout);
    }

    [Fact]
    public void Check_prints_the_counts_line_and_fails_on_a_record_to_rename()
    {
        using var s = new Sandbox();
        var mod = Plugin.New("Pfx.esm", PluginStyle.Light, "test", "no masters");
        mod.Keywords.AddNew("ABC_Keyword");
        mod.Keywords.AddNew("Theirs_Keyword");
        var dir = s.Sub("plugin");
        using (var g = new GameData(dir)) PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false });
        var p = Path.Combine(dir, "Pfx.esm");
        var (code, stdout, _) = ExeTests.RunSplit("check", p, "--data", s.Sub("data"), "--editorid-prefix", "ABC_");
        Assert.Equal(1, code);
        Assert.Contains("ERROR [editorid-prefix] Theirs_Keyword", stdout);
        Assert.Contains("HINT [editorid-prefix]", stdout);
        Assert.Contains("editorid-prefix: 1 of 2 new records start with ABC_; 0 excepted (no exceptions file), 1 to rename, 0 without an EditorID", stdout);
        (code, stdout, _) = ExeTests.RunSplit("check", p, "--data", s.Sub("data"), "--editorid-prefix", "ABC_", "--editorid-exceptions", Exceptions(s, "Theirs_Keyword\n"));
        Assert.Equal(0, code);
        Assert.Contains("1 excepted (names.txt), 0 to rename", stdout);
        Assert.StartsWith("RESULT: OK", ExeTests.ResultLine(stdout));
    }

    // 0.31.0 bug hunt: --log given the exceptions file's path wrote the log over the user's list of names
    [Fact]
    public void Log_never_writes_over_the_exceptions_file()
    {
        using var s = new Sandbox();
        var ex = Exceptions(s, "Theirs_Keyword\n");
        var before = File.ReadAllBytes(ex);
        var mod = Plugin.New("PfxLog.esm", PluginStyle.Light, "test", "no masters");
        mod.Keywords.AddNew("ABC_Keyword");
        var dir = s.Sub("plugin");
        using (var g = new GameData(dir)) PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false });
        var p = Path.Combine(dir, "PfxLog.esm");
        var (code, stdout, err) = ExeTests.RunSplit("check", p, "--data", s.Sub("data"), "--editorid-prefix", "ABC_", "--editorid-exceptions", ex, "--log", ex);
        Assert.Equal(2, code);
        Assert.Contains("the --editorid-exceptions file", err);
        Assert.Contains("RESULT: CANNOT CHECK (--log is the same file as the --editorid-exceptions file)", stdout);
        Assert.Equal(before, File.ReadAllBytes(ex));
        (code, stdout, err) = ExeTests.RunSplit("release", p, "--data", s.Sub("data"), "--editorid-prefix", "ABC_", "--editorid-exceptions", ex, "--log", ex);
        Assert.Equal(2, code);
        Assert.Contains("the --editorid-exceptions file", err);
        Assert.Contains("--log is the same file as the --editorid-exceptions file", stdout);
        Assert.Equal(before, File.ReadAllBytes(ex));
    }

    // 0.31.0 code review round 1: the same guard for release's --accept-file (the log wiped the user's accept list)
    [Fact]
    public void Release_log_never_writes_over_an_accept_file()
    {
        using var s = new Sandbox();
        var accepts = Path.Combine(s.Sub("lists"), "accepts.txt");
        File.WriteAllText(accepts, "# known findings\nscript-missing:PfxAcc.esm:PfxAcc:Toggle\n");
        var before = File.ReadAllBytes(accepts);
        var mod = Plugin.New("PfxAcc.esm", PluginStyle.Light, "test", "no masters");
        mod.Keywords.AddNew("ABC_Keyword");
        var dir = s.Sub("plugin");
        using (var g = new GameData(dir)) PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false });
        var p = Path.Combine(dir, "PfxAcc.esm");
        var (code, stdout, err) = ExeTests.RunSplit("release", p, "--data", s.Sub("data"), "--accept-file", accepts, "--log", accepts);
        Assert.Equal(2, code);
        Assert.Contains("the --accept-file file", err);
        Assert.Contains("--log is the same file as the --accept-file file", stdout);
        Assert.Equal(before, File.ReadAllBytes(accepts));
    }
}
