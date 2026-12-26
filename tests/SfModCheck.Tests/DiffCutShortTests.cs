// diff never cuts a list, a line or a value without saying so, and --max 0 shows all of it (0.37.1), on made-up plugins and
// mods that go past every limit. Each test fails on 0.37.0, which refuses --max without --raw or --renamed.
using System.Text.Json.Nodes;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public sealed class DiffCutGame : IDisposable
{
    sealed class Box : Sandbox { public string Folder(string name) => Sub(name); }

    /// <summary>The words at the end of a long text show that all of it was printed.</summary>
    public const string End = "the very end";
    public const int Links = 260, Length = 2500 / 6 * 6 + 12;   // Length: the long text's characters
    readonly Box box = new();
    public string Old { get; }
    public string New { get; }
    /// <summary>Two versions of a mod whose one script got 12 variables and 25 functions.</summary>
    public string OldMod { get; }
    public string NewMod { get; }

    public static string Long(string word, int length) => string.Concat(Enumerable.Repeat(word, length / word.Length)) + End;

    public DiffCutGame()
    {
        Old = Build("old", 1);
        New = Build("new", 2);
        (OldMod, NewMod) = (Script("mod1", 0, 0), Script("mod2", 12, 25));
    }

    string Build(string folder, int version)
    {
        var m = Plugin.New("CutMod.esm", PluginStyle.Full, "test", Long(version == 1 ? "older " : "newer ", 400));
        FormKey Own(uint id) => new(m.ModKey, id);
        var (red, blue) = (m.Keywords.AddNew(Own(0x800)), m.Keywords.AddNew(Own(0x801)));
        (red.EditorID, blue.EditorID) = ("CUT_Red", "CUT_Blue");
        // a list with more changed entries than the 200 lines a record gets
        var list = m.FormLists.AddNew(Own(0x810));
        list.EditorID = "CUT_List";
        for (int i = 0; i < Links; i++) list.Items.Add((version == 1 ? red : blue).ToLink<IStarfieldMajorRecordGetter>());
        // a text longer than the 2,000 characters a value gets in the JSON (0x820), and one past only the text report's 300 (0x821)
        foreach (var (id, name, length) in new[] { (0x820u, "CUT_Long", 2500), (0x821u, "CUT_Middle", 600) })
        {
            var message = m.Messages.AddNew(Own(id));
            message.EditorID = name;
            message.Description = version == 1 ? "short" : Long("words ", length);
        }
        var few = m.MiscItems.AddNew(Own(0x830));
        few.EditorID = "CUT_Few";
        few.Value = version;
        // a list too long to match entry by entry gets one line, whose end says why
        var big = m.FormLists.AddNew(Own(0x840));
        big.EditorID = "CUT_Big";
        for (int i = 0; i < 2100 + version; i++) big.Items.Add(red.ToLink<IStarfieldMajorRecordGetter>());
        var dir = box.Folder(folder);
        using var g = new GameData(box.Folder("masters"));
        PluginWriter.Write(m, dir, g, new WriteOptions { GapCheck = false, FixEffects = false });
        return Path.Combine(dir, "CutMod.esm");
    }

    string Script(string folder, int variables, int functions)
    {
        var dir = Directory.CreateDirectory(Path.Combine(box.Folder(folder), "scripts")).FullName;
        File.WriteAllBytes(Path.Combine(dir, "CutScript.pex"), PexBytes.Build([new PObj("CutScript",
            Vars: [("Kept", "Int", PV.Int(1)), .. Enumerable.Range(1, variables).Select(i => ($"Var{i:00}", "Int", PV.Int(i)))],
            States: [("", [new PFn("Kept"), .. Enumerable.Range(1, functions).Select(i => new PFn($"Fn{i:00}"))])])]));
        return box.Folder(folder);
    }

    /// <summary>What diff prints for the two versions (exit code 1: they differ).</summary>
    public string Diff(params string[] options) => Run(Old, New, options);
    public string DiffMods(params string[] options) => Run(OldMod, NewMod, options);

    string Run(string old, string now, string[] options)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit(["diff", old, now, "--data", box.Folder("masters"), "--quiet", .. options]);
        Assert.True(code == 1, stdout[..Math.Min(stdout.Length, 2000)] + stderr);
        return stdout.ReplaceLineEndings("\n");
    }

    public static JsonNode Json(string stdout) => JsonNode.Parse(stdout[..stdout.LastIndexOf("RESULT:", StringComparison.Ordinal)])!;

    /// <summary>A changed record of the JSON report.</summary>
    public JsonNode Record(string editorId, params string[] options) =>
        Json(Diff([.. options, "--json"]))["plugins"]![0]!["changed"]!.AsArray().Single(c => (string?)c!["editor_id"] == editorId)!;

    public void Dispose() => box.Dispose();
}

public class DiffCutShortTests(DiffCutGame g) : IClassFixture<DiffCutGame>
{
    const string Note = "\n  note: long values are cut short (\"...\"); --max 0 shows them in full\n";
    static int Count(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public void The_lines_of_a_record_say_how_to_see_the_rest_and_max_0_shows_them()
    {
        int past = DiffCutGame.Links - TriageDetail.MaxPerRecord, hidden = TriageDetail.MaxPerRecord - DiffReport.DetailShown;
        Assert.Contains($"      ... and {past + hidden} more detail lines (--max 0 lists them all; --all or --json lists {hidden} of them)\n", g.Diff());
        Assert.Contains($"      ... and {past} more detail lines (--max 0 lists them all)\n", g.Diff("--all"));
        var all = g.Diff("--max", "0");
        Assert.Equal(DiffCutGame.Links, Count(all, "\n      Items["));
        Assert.DoesNotContain("more detail line", all);
        Assert.DoesNotContain("--max 0", all);
        Assert.DoesNotContain("--all", all);
    }

    [Fact]
    public void Json_names_what_it_leaves_out_and_max_0_leaves_out_nothing()
    {
        var list = g.Record("CUT_List");
        Assert.Equal((TriageDetail.MaxPerRecord, 60), (list["detail"]!.AsArray().Count, (int)list["detail_not_shown"]!));
        Assert.Equal("""{"values":0,"detail_lines":60,"see_all":"--max 0 shows everything"}""", list["cut_short"]!.ToJsonString());
        list = g.Record("CUT_List", "--max", "0");
        Assert.Equal((DiffCutGame.Links, 0), (list["detail"]!.AsArray().Count, (int)list["detail_not_shown"]!));
        Assert.Null(list["cut_short"]);

        var text = g.Record("CUT_Long");
        Assert.EndsWith($"... ({DiffCutGame.Length + 2 - TriageDetail.MaxValue:N0} more characters)", (string)text["detail"]![0]!["after"]!);
        Assert.Equal("""{"values":1,"detail_lines":0,"see_all":"--max 0 shows everything"}""", text["cut_short"]!.ToJsonString());
        text = g.Record("CUT_Long", "--max", "0");
        Assert.EndsWith(DiffCutGame.End + "\"", (string)text["detail"]![0]!["after"]!);
        Assert.Null(text["cut_short"]);

        // a record that is whole has the key, with null, as every key of this report that doesn't apply
        foreach (var name in new[] { "CUT_Middle", "CUT_Few" })
        {
            var whole = g.Record(name).AsObject();
            Assert.True(whole.ContainsKey("cut_short"));
            Assert.Null(whole["cut_short"]);
        }
    }

    [Fact]
    public void A_scripts_names_say_how_to_see_the_rest_and_the_json_has_them_all()
    {
        var o = g.DiffMods();
        Assert.Contains("      functions added (25): Fn01, ", o);
        Assert.Contains("Fn20, and 5 more (--all or --json lists them all)\n", o);
        Assert.Contains("Var10, and 2 more; --all or --json lists them all)\n", o);
        foreach (var option in new[] { new[] { "--all" }, ["--max", "0"] })
        {
            o = g.DiffMods(option);
            Assert.Contains("Var11, Var12)\n", o);
            Assert.Contains("Fn24, Fn25\n", o);
            Assert.DoesNotContain(" more", o);
        }
        var script = DiffCutGame.Json(g.DiffMods("--json"))["scripts"]![0]!["objects"]![0]!;
        Assert.EndsWith("Var11, Var12)", (string)script["other"]![0]!);
        Assert.Equal(25, script["functions_added"]!.AsArray().Count);
    }

    [Fact]
    public void Max_above_0_needs_raw_or_renamed()
    {
        var (code, stdout, stderr) = ExeTests.RunSplit("diff", g.Old, g.New, "--max", "5");
        Assert.Equal((2, "RESULT: CANNOT DIFF (bad arguments; see the message above)"), (code, ExeTests.ResultLine(stdout)));
        Assert.Contains("--max 5 goes with --raw or --renamed: leave it out, or use --max 0 to list everything.", stderr);
    }
}
