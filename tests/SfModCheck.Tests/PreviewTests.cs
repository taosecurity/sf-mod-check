// A preview says what the run does (0.44.0): the same records, values and counts, in words that say nothing is done yet. The bug hunts compared
// the two by hand until then. Each test runs a command twice on one made-up plugin, first as a preview. Every command that has a preview in
// the command table needs a test here, and every option that goes with edit's needs a case.
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BuildKit;
using Xunit;
using Xunit.Abstractions;
using static SfModCheck.Tests.CopyCommandTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class PreviewTests(ITestOutputHelper output)
{
    [Fact]
    public void Every_command_with_a_preview_has_a_test_here() =>
        Assert.Equal(["clean", "edit"], CommandTable.All.Where(c => c.Preview != null).Select(c => c.Name));   // KeptFilesTests has the one of kept-files --remove, which needs no option

    /// <summary>The lines of a report without the times, and without those that only one of the two can have.</summary>
    static List<string> Lines(string text, string without) =>
        [.. text.Split('\n').Select(l => Regex.Replace(l.TrimEnd('\r'), @"[0-9]+[.,][0-9] s\b", "0.0 s")).Where(l => l.Length > 0 && !Regex.IsMatch(l, without))];

    static List<string> Files(string dir) => [.. Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).Where(f => !Path.GetRelativePath(dir, f).StartsWith("cache")).Order(StringComparer.Ordinal).Select(f => $"{Path.GetRelativePath(dir, f)} {(File.Exists(f) ? Convert.ToHexString(File.ReadAllBytes(f)) : "")}")];

    // ---- edit

    static readonly string[] MiscOne = ["--type", "MISC", "--where", "EditorID = M_One"], Misc = ["--type", "MISC", "--where", "EditorID ~ M_T"];

    public static TheoryData<string, string[]> Edits => new()
    {
        { "set", [.. Misc, "--set", "Weight=3", "--set", "Value=7"] },
        { "a number worked out", [.. Misc, "--set", "Value*=1.5", "--round", "up", "--min", "1", "--max", "10"] },
        { "bytes", [.. MiscOne, "--set-raw", "DATA=0500000000000040"] },
        { "clear", [.. MiscOne, "--clear", "Name"] },
        { "a row added", [.. MiscOne, "--add-row", "Keywords=[0]"] },
        { "a row taken out", [.. MiscOne, "--remove-row", "Keywords[0]"] },
        { "a row moved", [.. MiscOne, "--move-row", "Keywords[0]=1"] },
        { "a field of another", [.. Misc, "--copy-field", "Keywords=M_One"] },
        { "added to a list", [.. Misc, "--add-to", "Keywords=Mod_K2"] },
        { "taken from a list", [.. Misc, "--remove-from", "Keywords=Mod_K1"] },
        { "a table", ["--type", "MISC", "--import-table", "{table}"] },
        { "records taken out", [.. Misc, "--remove-chosen", "--with-children"] },
        { "a new record", ["--new-record", "GLOB=N_One", "--new-record", "MISC=N_Two"] },
        { "a new record with a value", ["--new-record", "GLOB=N_One", "--type", "GLOB", "--where", "EditorID = N_One", "--set", "Data=4"] },
        { "overrides of another type", [.. Misc, "--as-overrides", "--set-medium", "--set", "Weight=3"] },
        { "another type", [.. Misc, "--set-light", "--set", "Weight=3"] },
        { "overrides", [.. Misc, "--as-overrides", "--set-light", "--set-author", "Me", "--set-description", "Two values", "--set", "Weight=3"] },
    };

    static (int Code, JsonNode Json, string Text) Edit(Game game, string[] args, bool preview, bool named = true)
    {
        string[] all = [Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--quiet", .. named ? ["--out", New(game)] : new string[0], .. args, .. preview ? ["--preview"] : new string[0]];
        var (json, text, e) = (new StringWriter(), new StringWriter(), new StringWriter());
        var code = EditCommand.Run([.. all, "--json"], "9.9.9", "byline", json, e);
        Assert.True(code == 0, json.ToString() + e);
        if (!preview) File.Delete(New(game));
        Assert.Equal(code, EditCommand.Run(all, "9.9.9", "byline", text, e));
        return (code, JsonNode.Parse(json.ToString())!, text.ToString());
    }

    [Theory]
    [MemberData(nameof(Edits))]
    public void An_edit_does_what_its_preview_says(string what, string[] args)
    {
        using var game = BulkEditTests.Mod();
        Same(game, what, WithTable(game, args));
    }

    /// <summary>The words of a case, with the path of a table that gives each misc item of the mod a value.</summary>
    static string[] WithTable(Game game, string[] args)
    {
        var table = Path.Combine(game.Dir, "table.tsv");
        File.WriteAllText(table, "FormKey\tValue\n" + string.Join("\n", Records(Path.Combine(game.Data, "Mod.esm")).Where(r => PatchLinksTests.Edid(r)?.StartsWith("M_") == true).Select(r => $"{r.FormId & 0xFFFFFF:X6}:Mod.esm\t21")));
        return [.. args.Select(a => a.Replace("{table}", table))];
    }

    /// <summary>A preview needs no --out, and says the same without it, but for the new file's name.</summary>
    [Theory]
    [MemberData(nameof(Edits))]
    public void A_preview_of_edit_without_out_says_the_same(string what, string[] args)
    {
        using var game = BulkEditTests.Mod();
        args = WithTable(game, args);
        var (with, without) = (Edit(game, args, preview: true), Edit(game, args, preview: true, named: false));
        output.WriteLine($"{what}\n{without.Text}");
        static string Unnamed(string text) => text.Replace(" -> New.esm", "").Replace("New.esm", "the new plugin");
        Assert.Equal(Lines(Unnamed(with.Text), "^$"), Lines(without.Text, "^$"));
        with.Json["out"] = "";
        Assert.Equal(Unnamed(with.Json.ToJsonString()), without.Json.ToJsonString());
    }

    /// <summary>The new file's name loses the string files and the archives that go by the old one. A plugin of overrides has lost nothing.</summary>
    [Theory]
    [InlineData(true, 2, "--set-light")]
    [InlineData(false, 1, "--set-light")]
    [InlineData(false, 0, "--as-overrides")]
    public void A_preview_of_edit_warns_of_what_the_new_name_loses(bool localized, int warnings, string option)
    {
        using var game = BulkEditTests.Mod();
        var mod = Path.Combine(game.Data, "Mod.esm");
        var bytes = File.ReadAllBytes(mod);
        if (localized) Bytes.SetU32(bytes, 8, Bytes.U32(bytes, 8) | Flags.Localized);
        File.WriteAllBytes(mod, bytes);
        File.WriteAllBytes(Path.Combine(game.Data, "Mod - Main.ba2"), [1, 2, 3]);
        Assert.Equal(warnings, Same(game, option, [.. Misc, option, "--set", "Weight=3"])["warnings"]!.AsArray().Count);
    }

    /// <summary>--as-overrides: a name that the run refuses for the new plugin is refused by the preview, in the same words.</summary>
    [Theory]
    [InlineData("Patch.esl", "ends in .esl")]
    [InlineData("Patch.esl", "ends in .esl", "--set-light")]
    [InlineData("Mod.esm", "has the name of the plugin the records come from")]
    [InlineData("Base.esm", "has the name of one of that plugin's masters")]
    public void A_preview_of_overrides_refuses_the_name_that_the_run_refuses(string name, string why, params string[] more)
    {
        using var game = BulkEditTests.Mod();
        var to = Path.Combine(game.Sub("new"), name);
        string Refused(params string[] last)
        {
            var (o, e) = (new StringWriter(), new StringWriter());
            Assert.Equal(2, EditCommand.Run([Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--quiet", "--out", to, .. Misc, "--as-overrides", "--set", "Weight=3", .. more, .. last], "9.9.9", "byline", o, e));
            return o.ToString() + e;
        }
        var run = Refused();
        Assert.Contains(why, run);
        Assert.Equal(run, Refused("--preview"));
        Assert.False(File.Exists(to));
    }

    /// <summary>Runs an edit as a preview and then for real, and compares the two. Returns the --json of the preview.</summary>
    JsonNode Same(Game game, string what, string[] args)
    {
        var before = Files(game.Dir);
        var preview = Edit(game, args, preview: true);
        Assert.Equal(before, Files(game.Dir));
        var run = Edit(game, args, preview: false);
        output.WriteLine($"{what}\n{preview.Text}\n{run.Text}");

        // the same changes with the same values, the same warnings and notes (a new record "starts with no model" until the run has made it)
        static string? Has(string? text) => text?.Replace(" starts with no ", " has no ");
        Assert.Equal(("preview", false, "kept", true), ((string?)preview.Json["result"], (bool?)preview.Json["kept"], (string?)run.Json["result"], (bool?)run.Json["kept"]));
        foreach (var part in new[] { "edits", "alreadySo", "warnings", "notes" }) Assert.Equal(run.Json[part]?.ToJsonString(), Has(preview.Json[part]?.ToJsonString()));
        Assert.NotEmpty(preview.Json["edits"]!.AsArray());

        // the same lines, but "would"
        static string Will(string line) => Regex.Replace(Regex.Replace(line, "^would change ", "changed "), "^would remove (.*)$", "$1 removed");
        const string Ends = "^(sf-mod-check |proof |kept |overrides: |RESULT: )";
        Assert.Equal(Lines(run.Text, Ends).Order(StringComparer.Ordinal), Lines(Has(preview.Text)!, Ends).Select(Will).Order(StringComparer.Ordinal));
        // the same counts in the RESULT line
        static List<string> Counts(string text, string words) => [.. Regex.Matches(ExeTests.ResultLine(text), words).Select(m => $"{m.Groups["n"].Value} {m.Groups["did"].Value}").Order(StringComparer.Ordinal)];
        Assert.Equal(Counts(run.Text, "(?<n>[0-9]+) records? (?<did>made|changed|removed)"),
            Counts(Regex.Replace(Regex.Replace(Regex.Replace(preview.Text, "would be made", "made"), "would go", "removed"), "would change", "changed"), "(?<n>[0-9]+) records? (?<did>made|changed|removed)"));
        // and nothing is said to be done: a line says "would", names an edit as it was asked for, or says what stays as it is
        Assert.StartsWith("RESULT: PREVIEW (", ExeTests.ResultLine(preview.Text));
        Assert.Contains("nothing was written; ", ExeTests.ResultLine(preview.Text));
        Assert.DoesNotMatch("records? (made|changed|removed)", ExeTests.ResultLine(preview.Text));
        Assert.All(Lines(preview.Text, "^(NOTE|WARNING|RESULT): "), l => Assert.Matches("^(sf-mod-check 9.9.9 edit: Mod.esm -> New.esm, preview$|would (change|remove) |edit (new-record|set-[a-z]+)|already so: )", l));
        return preview.Json;
    }

    [Fact]
    public void Every_option_that_goes_with_the_preview_of_edit_has_a_case()
    {
        string[] general = [RecordRemoval.Option, "--out", "--data", "--masters-dir", "--json", "--quiet", "--verbose", "--log", "--preview"];
        var used = Edits.SelectMany(row => (string[])row[1]).Where(w => w.StartsWith("--")).ToHashSet();
        Assert.Equal([], EditCommand.Spec.Options.Where(o => !o.NotBuilt && o.BelongsTo != "--set-text").Select(o => o.Name).Except(EditPairs.Excludes(BulkEdit.Preview)).Except(general).Except(used));
    }

    // ---- clean

    public static TheoryData<string, string[]> Cleans => new()
    {
        { "noise", ["--remove-noise"] }, { "noise", [] },
        { "deleted", ["--restore-deleted", "--restore-navmesh"] }, { "deleted", [] },
        { "references", [] }, { "masters", [] }, { "load order", [] }, { "load order", ["--all"] },
    };

    static (string[] Input, World World) Cleanable(string what, bool all)
    {
        var w = new World();
        switch (what)
        {
            case "noise": return ([CleanNoiseTests.Build(w, "Mod", PluginStyle.Full).Path], w);
            case "deleted": return ([CleanRestoreTests.Build(w, "Mod", PluginStyle.Full).Path], w);
            case "references":
                CleanUdrTests.BaseMaster(w);
                return ([CleanUdrTests.Build(w, "Mod", PluginStyle.Full, ["Starfield.esm"]).Path], w);
            case "masters":
                CleanHeaderTests.Masters(w);
                return ([CleanHeaderTests.Build(w, "Mod", PluginStyle.Full, CleanHeaderTests.Five)], w);
            default:
                var (txt, clean, _) = CleanReportTests.LoadOrder(w);
                return (all ? ["--plugins", txt] : [clean, "--plugins", txt], w);
        }
    }

    [Theory]
    [MemberData(nameof(Cleans))]
    public void A_clean_does_what_its_preview_says(string what, string[] more)
    {
        var (input, w) = Cleanable(what, more.Contains("--all"));
        using var _ = w;
        using var outs = new Sandbox();
        (JsonNode Json, string Text, string Dir) Clean(string folder, params string[] last)
        {
            var (json, text, e) = (new StringWriter(), new StringWriter(), new StringWriter());
            string[] args = [.. input, "--data", w.Dir, "--quiet", .. more, .. last];
            Assert.True(CleanCommand.Run([.. args, "--json", "--out", Path.Combine(outs.Dir, folder + "-json")], "0.0.0", "", json, e) == 0, json.ToString() + e);
            Assert.Equal(0, CleanCommand.Run([.. args, "--out", Path.Combine(outs.Dir, folder)], "0.0.0", "", text, e));
            return (JsonNode.Parse(json.ToString())!, text.ToString(), Path.Combine(outs.Dir, folder));
        }
        var before = Files(w.Dir);
        var preview = Clean("preview", "--preview");
        var run = Clean("run");
        Assert.Equal(before, Files(w.Dir));
        output.WriteLine($"{what} {string.Join(" ", more)}\n{preview.Text}\n{run.Text}");
        Assert.Equal(["clean-report.html", "clean-report.md"], Directory.EnumerateFiles(preview.Dir, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        // the preview's own words: nothing is cleaned or kept
        Assert.Equal((true, false), ((bool?)preview.Json["preview"], (bool?)run.Json["preview"]));
        Assert.All(preview.Json["plugins"]!.AsArray(), p => Assert.True((string?)p!["result"] != "cleaned" && p["keptAt"] == null && p["receipt"] == null, p.ToJsonString()));
        // for each plugin the same records, masters, header, proofs and warnings
        static List<string> Plugins(JsonNode json, string from, string to) => [.. json["plugins"]!.AsArray().Select(p =>
        {
            foreach (var own in new[] { "keptAt", "receipt", "seconds" }) p!.AsObject().Remove(own);
            if ((string?)p!["result"] == from) p["result"] = to;
            return p.ToJsonString();
        })];
        Assert.Equal(Plugins(run.Json, "cleaned", "cleaned"), Plugins(preview.Json, "preview", "cleaned"));

        // the same lines and the same counts
        const string Ends = "^(sf-mod-check |report: |  kept |  preview: |RESULT: )";
        Assert.Equal(Lines(run.Text, Ends), Lines(preview.Text, Ends));
        static string Count(string text, string words) => Regex.Match(ExeTests.ResultLine(text), words).Groups[1].Value;
        Assert.NotEqual("", Count(run.Text, "([0-9]+) cleaned"));
        Assert.Equal(Count(run.Text, "([0-9]+) cleaned"), Count(preview.Text, "([0-9]+) would be cleaned"));
        // and nothing is said to be kept. The lines of the fixes themselves ("ITMs removed: 2") are the same in both
        Assert.StartsWith("RESULT: PREVIEW (", ExeTests.ResultLine(preview.Text));
        Assert.Contains(", preview", preview.Text.Split('\n')[0]);
        Assert.Equal(preview.Json["plugins"]!.AsArray().Count(p => (string?)p!["result"] == "cleaned"), Regex.Count(preview.Text, @"(?m)^  preview: every proof passed, not written \("));
        Assert.DoesNotMatch(@"(?m)^  kept |[0-9] cleaned\b", preview.Text);
    }
}
