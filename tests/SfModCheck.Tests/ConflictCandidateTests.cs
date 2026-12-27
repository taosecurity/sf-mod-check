// conflict --candidate (0.39.0): a mod that isn't installed is added to the load order, and only what involves it is
// reported. Made-up plugins only.
using System.IO.Compression;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class ConflictCandidateTests
{
    /// <summary>Data holds Base.esm, ModA.esm and ModB.esm (B loses A's changes, and has an ITM and a missing model of its
    /// own). The candidate folder holds Cand.esm, which loses their changes and has an ITM and a missing model.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data, Candidate, Txt;
        internal static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

        public Game()
        {
            (Data, Candidate) = (Sub("Data"), Sub("MyCandidate"));
            var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
            foreach (var id in new[] { "B_One", "B_Two", "B_Three" })
            {
                var misc = b.MiscItems.AddNew(id);
                misc.Value = 5;
                misc.Weight = 1;
            }
            Write(Data, b);
            Mod(Data, "ModA.esm", (m, o) => { o("B_One").Value = 10; o("B_Two").Value = 20; });
            Mod(Data, "ModB.esm", (m, o) => { o("B_One").Weight = 2; o("B_Two"); Static(m, "ModB_Static"); });
            Mod(Candidate, "Cand.esm", (m, o) => { o("B_Two").Weight = 3; o("B_Three"); Static(m, "Cand_Static"); });
            Txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(Txt, ["*Base.esm", "*ModA.esm", "*ModB.esm"]);
        }

        static void Static(StarfieldMod m, string id) => m.Statics.AddNew(id).Model = new Model { File = $"made\\{id}.nif" };

        void Write(string dir, StarfieldMod mod) { using var g = new GameData(Data); PluginWriter.Write(mod, dir, g, NoGap); }

        /// <summary>A mod built on Base.esm; o gives its override of one of Base's items.</summary>
        public void Mod(string dir, string name, Action<StarfieldMod, Func<string, MiscItem>> build)
        {
            var mod = Plugin.New(name, PluginStyle.Full, "test", "made-up mod");
            using var g = new GameData(Data);
            var b = g.Open("Base.esm");
            build(mod, id => mod.MiscItems.GetOrAddAsOverride(b.MiscItems.First(x => x.EditorID == id)));
            PluginWriter.Write(mod, dir, g, NoGap);
        }

        public (int Code, string Stdout, string Stderr, string Out) Conflict(string outName, params string[] extra)
        {
            var report = Path.Combine(Dir, outName);
            var (code, o, e) = ExeTests.RunSplit(["conflict", "--data", Data, "--plugins", Txt, "--out", report, "--quiet", .. extra]);
            return (code, o, e, report);
        }
    }

    static JsonElement Json(string report) => JsonDocument.Parse(File.ReadAllText(Path.Combine(report, "conflicts.json"))).RootElement.Clone();
    static string[] Rows(JsonElement json, string list, Func<JsonElement, bool> keep) =>
        json.GetProperty(list).EnumerateArray().Where(keep).Select(e => e.GetRawText()).ToArray();
    static bool Mine(JsonElement e, params string[] keys) => keys.Any(k => e.GetProperty(k).GetString() == "Cand.esm");

    static string[] Files(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .Select(f => $"{f} {new FileInfo(f).Length} {File.GetLastWriteTimeUtc(f).Ticks}").Order().ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_what_involves_the_candidate_is_reported_and_counted(bool zipped)
    {
        using var g = new Game();
        var candidate = g.Candidate;
        if (zipped) ZipFile.CreateFromDirectory(g.Candidate, candidate = Path.Combine(g.Dir, "MyCandidate.zip"));
        var (dataBefore, txtBefore) = (Files(g.Data), File.ReadAllText(g.Txt));

        var run = g.Conflict("only", "--candidate", candidate);
        Assert.True(run.Code == 0, run.Stdout + run.Stderr);
        Assert.Equal(dataBefore, Files(g.Data));
        Assert.Equal(txtBefore, File.ReadAllText(g.Txt));

        // the same entries as a run with the candidate installed last has for it
        File.Copy(Path.Combine(g.Candidate, "Cand.esm"), Path.Combine(g.Data, "Cand.esm"));
        File.AppendAllLines(g.Txt, ["*Cand.esm"]);
        var (full, only) = (Json(g.Conflict("full").Out), Json(run.Out));
        Assert.Equal(Rows(full, "lost", e => Mine(e, "Winner", "Loser")), Rows(only, "lost", _ => true));
        Assert.Equal(Rows(full, "itms", e => Mine(e, "Plugin")), Rows(only, "itms", _ => true));
        Assert.Equal(Rows(full, "missingAssets", e => Mine(e, "plugin")), Rows(only, "missingAssets", _ => true));
        // and the full run has others, so the filter had something to leave out
        Assert.NotEmpty(Rows(full, "lost", e => !Mine(e, "Winner", "Loser")));
        Assert.NotEmpty(Rows(full, "itms", e => !Mine(e, "Plugin")));
        Assert.NotEmpty(Rows(full, "missingAssets", e => !Mine(e, "plugin")));
        Assert.Equal("Cand.esm", only.GetProperty("candidate").GetProperty("plugins")[0].GetString());

        var lost = Rows(only, "lost", _ => true).Length;
        Assert.True(lost > 0);
        Assert.Contains($"RESULT: OK, {lost} lost-change entr", run.Stdout);
        Assert.Contains("1 ITMs, 0 load-order problems", run.Stdout);
        Assert.Contains("1 missing asset (", run.Stdout);
        Assert.Contains("counting only what involves Cand.esm", run.Stdout);
        Assert.DoesNotContain("not compared", run.Stdout);
        var prompt = File.ReadAllText(Path.Combine(run.Out, "report.md"));
        Assert.Contains($"- Except Cand.esm: read it from {candidate} (the mod given with --candidate)", prompt);
        Assert.Contains("- Add Cand.esm and then the patch to the end of a copy of my load order", prompt);
        foreach (var name in new[] { "report.md", "report.html" })
        {
            var text = File.ReadAllText(Path.Combine(run.Out, name));
            Assert.Contains("Only what involves Cand.esm", text.Replace("\\", ""));
            Assert.DoesNotContain("ModB_Static", text);
        }
    }

    [Fact]
    public void A_missing_master_of_the_candidate_is_reported_and_other_problems_are_left_out()
    {
        using var g = new Game();
        var other = g.Sub("needs");
        var gone = Plugin.New("Gone.esm", PluginStyle.Full, "test", "made-up master");
        var keyword = gone.Keywords.AddNew("Gone_Keyword");
        var needy = Plugin.New("Needy.esm", PluginStyle.Full, "test", "made-up mod");
        needy.FormLists.AddNew("Needy_List").Items.Add(keyword.ToLink<IStarfieldMajorRecordGetter>());
        var made = g.Sub("masters");
        using (var data = new GameData(made))
        {
            PluginWriter.Write(gone, made, data, Game.NoGap);
            data.Open("Gone.esm");
            PluginWriter.Write(needy, other, data, Game.NoGap);
            // and an active mod of the load order's own that is skipped for the same reason
            var broke = Plugin.New("Broke.esm", PluginStyle.Full, "test", "made-up mod");
            broke.FormLists.AddNew("Broke_List").Items.Add(keyword.ToLink<IStarfieldMajorRecordGetter>());
            PluginWriter.Write(broke, g.Data, data, Game.NoGap);
        }
        File.AppendAllLines(g.Txt, ["*Broke.esm"]);
        File.AppendAllLines(g.Txt, ["*NotHere.esm"]);   // a problem that isn't about the candidate

        var run = g.Conflict("needs", "--candidate", other);
        Assert.True(run.Code == 0, run.Stdout + run.Stderr);
        Assert.Contains("1 load-order problems", run.Stdout);
        Assert.Contains("(Needy.esm not loaded, so not compared)", run.Stdout);
        // the listed mod that isn't there was never compared, so it is counted and named (T2)
        Assert.Contains("2 other active mods not compared with it in full (named in the report)", run.Stdout);
        Assert.Contains("NotHere.esm: listed but not found", File.ReadAllText(Path.Combine(run.Out, "report.md")).Replace("\\", ""));
        Assert.Contains("<li>NotHere.esm: listed but not found", File.ReadAllText(Path.Combine(run.Out, "report.html")));
        Assert.Contains("<li>Broke.esm: master Gone.esm is missing", File.ReadAllText(Path.Combine(run.Out, "report.html")));
        Assert.Equal("NotHere.esm", Json(run.Out).GetProperty("candidate").GetProperty("notCompared")[1].GetProperty("plugin").GetString());
        var problem = Assert.Single(Json(run.Out).GetProperty("loadOrderProblems").EnumerateArray()).GetString()!;
        Assert.StartsWith("Needy.esm: master Gone.esm is missing", problem);
    }

    [Fact]
    public void A_load_order_whose_mods_are_nowhere_is_not_OK_because_the_candidate_was_read()
    {
        using var g = new Game();
        File.WriteAllLines(g.Txt, ["*Gone1.esm", "*Gone2.esm"]);
        var run = g.Conflict("none", "--candidate", g.Candidate);
        Assert.Contains("RESULT: CANNOT CHECK (none of the load order's 2 mods was read)", run.Stdout);
        Assert.Equal(2, run.Code);
        Assert.Contains("[--candidate <mod archive or folder>]", ExeTests.RunSplit("--help").Stdout);
    }

    [Fact]
    public void A_candidate_that_cant_be_used_is_refused_with_the_reason()
    {
        using var g = new Game();
        var both = g.Conflict("a", "--candidate", g.Candidate, "--extra-data", g.Candidate);
        Assert.Equal(2, both.Code);
        Assert.Contains("RESULT: CANNOT CHECK (--candidate with --extra-data: give one)", both.Stdout);
        var file = g.Conflict("b", "--candidate", Path.Combine(g.Candidate, "Cand.esm"));
        Assert.Contains("RESULT: CANNOT CHECK (--candidate needs a mod archive or folder)", file.Stdout);
        var empty = g.Conflict("c", "--candidate", g.Sub("empty"));
        Assert.Contains("it holds no plugin", empty.Stderr);
        Assert.Equal(2, empty.Code);
    }
}
