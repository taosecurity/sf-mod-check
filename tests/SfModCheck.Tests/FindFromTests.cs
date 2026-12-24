// sf-mod-check find --from, and --editorid-match with --full (FindBatch.cs), through the built program. Made-up plugins only.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class FindFromTests
{
    sealed class Game : Sandbox
    {
        public readonly string Data, PluginsTxt;

        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("FfBase.esm", PluginStyle.Full, "test", "made-up base");
            var kw = b.Keywords.AddNew("FF_Keyword");
            var misc = b.MiscItems.AddNew("FF_Misc");
            (misc.Name, misc.Value, misc.Keywords) = ("Made-up Widget", 5, [kw.ToLink<IKeywordGetter>()]);
            using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, new WriteOptions { GapCheck = false, FixEffects = false });
            PluginsTxt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(PluginsTxt, ["*FfBase.esm"]);
        }

        public string List(params string[] lines) { var p = Path.Combine(Dir, "records.txt"); File.WriteAllLines(p, lines); return p; }

        public (int Code, string Stdout, string Stderr) Find(params string[] args) =>
            ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--data", Data, "--plugins", PluginsTxt]).ToArray());
    }

    /// <summary>The record's own block: from its heading to the next blank line or the RESULT line.</summary>
    static string Block(string stdout, string editorId)
    {
        var lines = stdout.Replace("\r", "").Split('\n').SkipWhile(l => !l.StartsWith(editorId + " [")).ToList();
        Assert.NotEmpty(lines);
        return string.Join("\n", lines.TakeWhile(l => l != "" && !l.StartsWith("RESULT:")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_listed_record_prints_as_a_single_find_prints_it(bool full)
    {
        using var g = new Game();
        string[] f = full ? ["--full"] : [];
        var (code, stdout, _) = g.Find(["--from", g.List("FF_Misc", "# note", "FF_Keyword"), .. f]);
        Assert.Equal(0, code);
        Assert.Equal(Block(g.Find(["FF_Misc", .. f]).Stdout, "FF_Misc"), Block(stdout, "FF_Misc"));
        Assert.Contains(full ? "  tree:" : "  fields:", Block(stdout, "FF_Misc"));
        Assert.Contains("RESULT: FOUND 2 records for 2 names (", stdout);
        // the JSON record too, beside the lines that asked for it
        var one = JsonDocument.Parse(g.Find(["FF_Misc", "--json", .. f]).Stdout).RootElement.GetProperty("matches")[0];
        var many = JsonDocument.Parse(g.Find(["--from", g.List("FF_Misc"), "--json", .. f]).Stdout).RootElement.GetProperty("matches")[0];
        foreach (var p in one.EnumerateObject()) Assert.True(JsonElement.DeepEquals(p.Value, many.GetProperty(p.Name)), p.Name);
    }

    [Fact]
    public void Editorid_match_goes_with_full()
    {
        using var g = new Game();
        var (code, stdout, _) = g.Find("--editorid-match", "^ff_", "--full");
        Assert.Equal(0, code);
        Assert.Equal(Block(g.Find("FF_Misc", "--full").Stdout, "FF_Misc"), Block(stdout, "FF_Misc"));
        Assert.Contains("RESULT: FOUND 2 records (", stdout);
        (code, _, var err) = g.Find("--editorid-match", "^ff_", "--full", "--tsv");
        Assert.Equal(2, code);
        Assert.Contains("--full doesn't go with --tsv", err);
        Assert.Equal(2, g.Find("--type", "MISC", "--where", "Value = 5", "--full").Code);
    }

    [Fact]
    public void A_missing_name_exits_1_and_a_bad_list_or_option_exits_2()
    {
        using var g = new Game();
        var (code, stdout, _) = g.Find("--from", g.List("FF_Misc", "FF_Nope"));
        Assert.Equal(1, code);
        Assert.Contains("line 2: FF_Nope: no record has this EditorID", stdout);
        (code, stdout, _) = g.Find("--from", g.List("12:Bad"), "--json");
        Assert.Equal(2, code);
        Assert.Equal("cannot run", JsonDocument.Parse(stdout).RootElement.GetProperty("result").GetString());
        var list = g.List("FF_Misc");
        foreach (var extra in new string[][] { ["FF_Misc"], ["--editorid-match", "x"], ["--max", "3"], ["--refs"], ["--versions"], ["--layout"], ["--stages"],
                     ["--stage-effects", "all"], ["--stage-checks", "all"], ["--odds", "5"], ["--template-chain"], ["--npc-names"], ["--compare", "FF_Misc"], ["--compare", "FF_Misc", "--field", "Keywords"], ["--layout", "--template", "FF_Misc"], ["--versions", "--real-only"], ["--from", list] })
            Assert.Equal(2, g.Find(["--from", list, .. extra]).Code);
        // the log never goes over the list
        Assert.Equal(2, g.Find("--from", list, "--log", list).Code);
        Assert.Equal("FF_Misc", File.ReadAllText(list).Trim());
    }
}
