// patch --choices and patch-decisions.json (0.41.0, PatchChoices.cs and PatchDecisions.cs) on made-up load orders, as in PatchTests.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class PatchChoicesTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    static readonly string[] AB = ["Base.esm", "ModA.esm", "ModB.esm"];
    const string Misc1 = "000800:Base.esm", Misc2 = "000801:Base.esm";

    /// <summary>Two misc items that ModA and ModB both change: ModB wins both values, and ModA's weights are forwardable. In the first
    /// item both also add a keyword.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data;
        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
            foreach (var id in new[] { "B_Misc", "B_Misc2" }) { var m = b.MiscItems.AddNew(id); (m.Value, m.Weight, m.Keywords) = (5, 1, []); }
            foreach (var id in new[] { "B_K1", "B_K2" }) b.Keywords.AddNew(id);
            using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);
            Mod("ModA.esm", (a, c, k) => { (a.Value, a.Weight, c.Value, c.Weight) = (10, 3, 11, 4); a.Keywords!.Add(k[0]); });
            Mod("ModB.esm", (a, c, k) => { (a.Value, c.Value) = (20, 21); a.Keywords!.Add(k[1]); });
        }

        public void Mod(string name, Action<MiscItem, MiscItem, List<IFormLinkGetter<IKeywordGetter>>> change)
        {
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            var b = g.Open("Base.esm");
            var items = b.MiscItems.Select(m => mod.MiscItems.GetOrAddAsOverride(m)).ToList();
            change(items[0], items[1], b.Keywords.Select(k => (IFormLinkGetter<IKeywordGetter>)k.ToLink<IKeywordGetter>()).ToList());
            PluginWriter.Write(mod, Data, g, NoGap);
        }

        public string Out => Path.Combine(Dir, "patch");
        public string PatchFile => Path.Combine(Out, "ConflictPatch.esm");
        public string Report => File.ReadAllText(Path.Combine(Out, "patch-report.md"));
        public JsonElement Decisions => JsonDocument.Parse(File.ReadAllText(Path.Combine(Out, PatchDecisions.FileName))).RootElement.Clone();

        /// <summary>Runs patch with these lines as its choices file (none: no file).</summary>
        public (int Code, string Result, string Err) Patch(string[]? choices = null, string[]? extra = null, string[]? active = null)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, (active ?? AB).Select(a => "*" + a));
            List<string> args = ["patch", "--data", Data, "--plugins", txt, "--out", Out, "--quiet", .. extra ?? []];
            if (choices is not null)
            {
                File.WriteAllLines(Path.Combine(Dir, "choices.txt"), choices);
                args.AddRange(["--choices", Path.Combine(Dir, "choices.txt")]);
            }
            var (code, stdout, stderr) = ExeTests.RunSplit([.. args]);
            // the made-up game has no Starfield.esm, which every run notes
            return (code, ExeTests.ResultLine(stdout), string.Join('\n', stderr.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("note: no Starfield.esm"))));
        }

        /// <summary>The patch's misc items, as "B_Misc 20/3 B_K1+B_K2".</summary>
        public string[] Items()
        {
            using var g = new GameData(Data, [Out]);
            var names = g.Open("Base.esm").Keywords.ToDictionary(k => k.FormKey, k => k.EditorID);
            return g.Open("ConflictPatch.esm").MiscItems.Select(m => $"{m.EditorID} {m.Value}/{m.Weight} {string.Join("+", m.Keywords!.Select(k => names[k.FormKey]).Order())}".Trim()).ToArray();
        }
    }

    static string S(JsonElement e, string name) => e.GetProperty(name).GetString()!;
    internal static JsonElement Field(JsonElement d, string record, string field) =>
        d.GetProperty("records").EnumerateArray().Single(r => S(r, "formKey") == record).GetProperty("fields").EnumerateArray().Single(f => S(f, "field") == field);
    static string[] NotUsed(JsonElement d) => d.GetProperty("choicesNotUsed").EnumerateArray().Select(u => $"{S(u, "source")}|{S(u, "line")}|{S(u, "why")}").ToArray();

    // ---- the file ----

    [Fact]
    public void The_same_choices_in_a_file_and_as_picks_make_the_same_patch()
    {
        using var game = new Game();
        Assert.Equal(0, game.Patch().Code);
        Assert.Equal(["B_Misc 20/3 B_K1+B_K2", "B_Misc2 21/4"], game.Items());
        var plain = File.ReadAllBytes(game.PatchFile);

        var typed = game.Patch(extra: ["--pick", $"{Misc1}:Weight=ModB.esm", "--pick", $"{Misc2}=ModA.esm"]);
        Assert.Equal(["B_Misc 20/1 B_K1+B_K2", "B_Misc2 11/4"], game.Items());
        var (byPick, report) = (File.ReadAllBytes(game.PatchFile), game.Report);
        Assert.NotEqual(plain, byPick);

        var fromFile = game.Patch(["# my choices", "", $"  {Misc1}:Weight=ModB.esm   # ModB's weight", $"{Misc2} = ModA.esm"]);
        Assert.Equal((typed.Code, typed.Result.Split("(report")[0], ""), (fromFile.Code, fromFile.Result.Split("(report")[0], fromFile.Err));
        Assert.Equal(byPick, File.ReadAllBytes(game.PatchFile));
        // the reports say which of the two decided
        Assert.Contains("--pick: ModA.esm's value is used", report);
        Assert.Contains("choices.txt line 4: ModA.esm's value is used", game.Report);
        Assert.DoesNotContain("--pick: ", game.Report);
        Assert.Contains("Made with the choices in choices.txt.", game.Report);
    }

    [Fact]
    public void A_record_left_alone_is_not_in_the_patch_and_nothing_else_changes()
    {
        using var game = new Game();
        game.Patch();
        var before = game.Items();
        var run = game.Patch([$"{Misc1}=leave-alone"]);
        Assert.Equal((0, ""), (run.Code, run.Err));
        Assert.Contains(": 1 records, 1 fields forwarded, 0 picks used, 0 shared lists merged, 1 choice kept the winner's value, 0 records not built, 1 record left alone, ", run.Result);
        Assert.Equal(before.Skip(1), game.Items());
        Assert.Contains("## Left alone (1)", game.Report);
        Assert.Matches(@"- MiscItem B\\_Misc \[000800:Base\.esm\] \((Value|Weight|Keywords|, )+\): choices\.txt line 1 leaves it alone", game.Report);
        Assert.DoesNotContain("## Not built", game.Report);
        var left = Assert.Single(game.Decisions.GetProperty("leftAlone").EnumerateArray());
        Assert.Equal((Misc1, "MiscItem", "B_Misc", "choices.txt line 1"), (S(left, "formKey"), S(left, "recordType"), S(left, "editorID"), S(left, "leftAloneBy")));

        // every record left alone: nothing to patch, and the old patch goes
        run = game.Patch([$"{Misc1}=leave-alone", $"{Misc2}=LEAVE-ALONE"]);
        Assert.Equal(0, run.Code);
        Assert.StartsWith("RESULT: OK, nothing to patch: 0 forwardable fields, 0 records not built, 2 records left alone (report: ", run.Result);
        Assert.False(File.Exists(game.PatchFile));
        Assert.Equal(JsonValueKind.Null, game.Decisions.GetProperty("patch").ValueKind);
        Assert.Contains("Nothing to patch: your choices file leaves out the 2 records under Left alone, and this run brings back no other change.", game.Report);
        Assert.DoesNotContain("could be brought back", game.Report);

        // without a file the sentence is the old one
        Assert.Equal(0, game.Patch(active: ["Base.esm", "ModA.esm"]).Code);
        Assert.Contains("Nothing to patch: no lost change could be brought back by a patch built here.", game.Report);
    }

    /// <summary>With nothing to patch, the report gives each reason the run has: choices that keep today's values are one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Choices_that_keep_todays_values_are_named_when_nothing_is_left_to_patch(bool pick)
    {
        using var game = new Game();
        game.Mod("ModC.esm", (a, _, _) => a.Value = 30);
        game.Mod("ModD.esm", (_, c, _) => c.Value = 40);
        game.Mod("ModE.esm", (a, _, _) => a.Weight = 7);
        (int Code, string Result, string Err) Run(string choice, string[]? alone, params string[] mods) =>
            pick ? game.Patch(alone, ["--pick", choice], ["Base.esm", .. mods, "ModB.esm"]) : game.Patch([choice, .. alone ?? []], active: ["Base.esm", .. mods, "ModB.esm"]);

        // a change that would come back without the choice, and one that would not
        foreach (var (choice, mod) in new[] { ($"{Misc1}:Weight=ModB.esm", "ModE.esm"), ($"{Misc1}:Value=ModB.esm", "ModC.esm") })
        {
            var one = Run(choice, null, mod);
            Assert.StartsWith("RESULT: OK, nothing to patch: ", one.Result);
            Assert.Equal((0, ""), (one.Code, one.Err));
            Assert.Contains("Nothing to patch: your choices keep the values the game uses today, and this run brings back no other change.", game.Report);
        }

        // one with a record left alone beside it
        var run = Run($"{Misc1}:Value=ModB.esm", [$"{Misc2}=leave-alone"], "ModC.esm", "ModD.esm");
        Assert.Equal((0, ""), (run.Code, run.Err));
        Assert.Contains("Nothing to patch: your choices file leaves out the record under Left alone, your choices keep the values the game uses today, and this run brings back no other change.", game.Report);

        // no choice: the old sentence, also when the run keeps the winner's value itself
        Assert.Equal(0, game.Patch(active: ["Base.esm", "ModC.esm", "ModB.esm"]).Code);
        Assert.Contains("Nothing to patch: no lost change could be brought back by a patch built here.", game.Report);
    }

    /// <summary>A line for a whole record that took nothing, because choices for its fields rank above it, says which ones. Before, it said
    /// that the record had no such field.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_line_for_a_record_outranked_by_a_choice_for_a_field_says_so(bool pick)
    {
        using var game = new Game();
        // the second item's one Choice field is Value
        string whole = $"{Misc2}=ModA.esm", field = $"{Misc2}:Value=ModB.esm";
        var run = pick ? game.Patch([whole], ["--pick", field]) : game.Patch([whole, field]);
        Assert.Equal(0, run.Code);
        Assert.Contains("B_Misc2 21/4", game.Items());
        var why = $"{(pick ? "--pick " + field : $"choices.txt line 2 ({field})")} decides Value, and a choice for a field ranks above one for the whole record";
        Assert.Equal($"WARNING: choices.txt line 1 ({whole}) was not used: {why}", run.Err);
        Assert.Equal([$"choices.txt line 1|{whole}|{why}"], NotUsed(game.Decisions));

        // one that names the same plugin got what it asked for, and one that still takes another field is used
        run = game.Patch([whole, $"{Misc2}:Value=ModA.esm", $"{Misc1}=ModA.esm", $"{Misc1}:Value=ModB.esm"]);
        Assert.Equal((0, ""), (run.Code, run.Err));
        Assert.Equal(["B_Misc 20/3 B_K1", "B_Misc2 11/4"], game.Items());
        Assert.Empty(NotUsed(game.Decisions));

        // a choice for the whole record never takes a field in which nothing is lost, so the choice that does take it isn't the reason
        run = game.Patch([$"{Misc1}=ModA.esm", $"{Misc1}:Weight=Base.esm"], active: ["Base.esm", "ModA.esm"]);
        Assert.Equal($"WARNING: choices.txt line 1 ({Misc1}=ModA.esm) was not used: that record has no Choice field that ModA.esm supplies, or the record isn't patched", run.Err);

        // a plugin that doesn't hold the record had nothing to give way with
        using (var g = new GameData(game.Data)) PluginWriter.Write(Plugin.New("ModF.esm", PluginStyle.Light, "test", "made-up mod"), game.Data, g, NoGap);
        run = game.Patch([$"{Misc2}=ModF.esm", $"{Misc2}:Value=ModA.esm"], active: [.. AB, "ModF.esm"]);
        Assert.Equal($"WARNING: choices.txt line 1 ({Misc2}=ModF.esm) was not used: that record has no Choice field that ModF.esm supplies, or the record isn't patched", run.Err);
        Assert.Contains("B_Misc2 11/4", game.Items());

        // two of them are both named
        run = game.Patch([$"{Misc1}=ModA.esm", $"{Misc1}:Value=ModB.esm", $"{Misc1}:Keywords=ModB.esm"]);
        Assert.Contains($"was not used: choices.txt line 2 ({Misc1}:Value=ModB.esm) decides Value and choices.txt line 3 ({Misc1}:Keywords=ModB.esm) decides Keywords, and a choice", run.Err);
    }

    /// <summary>The other fields a line can decide: one that two losing plugins changed, and one in which nothing is lost.</summary>
    [Fact]
    public void A_line_decides_a_field_the_winner_left_alone_and_one_that_nobody_lost()
    {
        using var game = new Game();
        game.Mod("ModB.esm", (a, _, k) => { (a.Value, a.Weight) = (20, 7); a.Keywords!.Add(k[1]); });
        game.Mod("ModC.esm", (_, c, _) => (c.Name, c.EditorID) = ("Two\nlines", "B_\u0001Misc2"));
        string[] active = [.. AB, "ModC.esm"];
        Assert.Equal(0, game.Patch(active: active).Code);
        var d = game.Decisions;
        var weight = Field(d, Misc1, "Weight");
        Assert.Equal(("forwarded", "later-change-used", "7"), (S(weight, "decision"), S(Assert.Single(weight.GetProperty("choices").EnumerateArray()), "kind"), S(weight, "patchValue")));
        // both lists are in the patch, and the winner has neither: merged, with no row under Choices
        var keywords = Field(d, Misc1, "Keywords");
        Assert.Equal(("merged", false), (S(keywords, "decision"), keywords.GetProperty("choice").GetBoolean()));
        var log = Path.Combine(game.Dir, "run.log");

        var run = game.Patch([$"{Misc1}:Weight=ModA.esm", $"{Misc2}:Name=Base.esm"], ["--log", log], active);
        Assert.Equal((0, ""), (run.Code, run.Err));
        weight = Field(game.Decisions, Misc1, "Weight");
        Assert.Equal(("picked", "choices.txt line 1: ModA.esm's value is used", "3"), (S(weight, "decision"), S(weight, "why"), S(weight, "patchValue")));
        Assert.Contains("Weight from ModA.esm: picked with choices.txt line 1", game.Report);
        game.Patch([$"{Misc1}:Value=ModA.esm"]);
        Assert.Contains("Value from ModA.esm: picked with choices.txt line 1", game.Report);
        game.Patch([$"{Misc1}:Weight=ModA.esm", $"{Misc2}:Name=Base.esm"], ["--log", log], active);
        var name = Field(game.Decisions, Misc2, "Name");
        Assert.Equal(("picked", "choices.txt line 2: Base.esm's value is used; ModC.esm's change to Name is dropped"), (S(name, "decision"), S(name, "why")));
        // ModA and ModB have Base's name too: theirs is in the patch as well, and needs no line
        Assert.Equal([true, true, true, false], name.GetProperty("values").EnumerateArray().Select(v => v.GetProperty("sameAsPatch").GetBoolean()));
        Assert.Equal([null, null, null, $"{Misc2}:Name=ModC.esm"], name.GetProperty("values").EnumerateArray().Select(v => S(v, "choicesLine")));
        // text from a plugin is shown in one line, without control characters
        Assert.DoesNotContain(game.Decisions.GetProperty("records").EnumerateArray().SelectMany(r => r.GetProperty("fields").EnumerateArray()).SelectMany(f => f.GetProperty("values").EnumerateArray()),
            v => S(v, "value")?.Any(char.IsControl) == true);
        Assert.Contains("Name from Base.esm: picked with choices.txt line 2", game.Report);
        Assert.Contains("choices.txt line 2 keeps Base.esm's Name", File.ReadAllText(log));
        Assert.Contains("choices.txt: 2 picks, 0 records to leave alone", File.ReadAllText(log));
        Assert.Contains("build the patch again with `--choices <file>`. `<FormKey>:<Field>=<plugin>` takes that plugin's value, and `<FormKey>=leave-alone` leaves the record out. " +
                        "patch-decisions.json has a ready-made line for every value that the patch didn't take.", game.Report);

        // a line for the value the game uses today is taken, and changes nothing
        run = game.Patch([$"{Misc2}:Name=ModC.esm"], active: active);
        Assert.Equal((0, ""), (run.Code, run.Err));
        name = Field(game.Decisions, Misc2, "Name");
        Assert.Equal(("picked", "picked, and it is the value the game uses today"), (S(name, "decision"), S(name, "why")));

        Assert.Equal(0, game.Patch([$"{Misc1}=leave-alone"], ["--log", log], active).Code);
        Assert.Contains("left alone: choices.txt line 1", File.ReadAllText(log));
    }

    [Fact]
    public void A_pick_that_names_a_plugin_that_is_gone_still_stops_the_run()
    {
        using var game = new Game();
        foreach (var gone in new[] { $"{Misc1}:Value=Gone.esm", $"{Misc1}=Gone.esm" })
        {
            var run = game.Patch(extra: ["--pick", gone]);
            Assert.Equal(2, run.Code);
            Assert.Contains($"--pick {gone}: that plugin isn't active in the load order.", run.Err);
        }
    }

    [Fact]
    public void The_command_table_and_the_help_name_the_option_and_the_file()
    {
        var o = PatchCommand.Spec.Option("--choices")!;
        Assert.Equal([Accepts.File], o.Accepts);
        Assert.False(o.Repeatable);
        Assert.Contains("<FormKey>=leave-alone", o.Help);
        Assert.Contains(PatchCommand.Spec.Returns, r => r.File == "patch-decisions.json" && r.Kind == OutputKind.Json);
        var help = ExeTests.RunSplit("patch", "--help").Stdout;
        Assert.Contains("[--choices <file>]", help);
        // 0.42.0: the table and the help say that two picks must agree
        const string agree = "Two for the same field, or two for the same whole record, must name the same plugin, or the run stops.";
        Assert.Matches(@"\n  --pick  .*\r?\n {10}" + agree, help);
        Assert.EndsWith(agree, PatchCommand.Spec.Option("--pick")!.Help);
    }

    [Fact]
    public void A_pick_on_the_command_line_wins_over_the_file_and_says_so()
    {
        using var game = new Game();
        // for the same field, and for a record the file leaves alone
        var run = game.Patch([$"{Misc1}:Value=ModA.esm", $"{Misc1}:Weight=ModB.esm", $"{Misc2}=leave-alone"],
            ["--pick", $"{Misc1}:Value=ModB.esm", "--pick", $"{Misc2}:Value=ModA.esm"]);
        Assert.Equal(["B_Misc 20/1 B_K1+B_K2", "B_Misc2 11/4"], game.Items());
        Assert.Equal([$"note: choices.txt line 1 ({Misc1}:Value=ModA.esm) is not used: --pick {Misc1}:Value=ModB.esm wins over the file",
            $"note: choices.txt line 3 ({Misc2}=leave-alone) is not used: --pick {Misc2}:Value=ModA.esm wins over the file"], run.Err.Split('\n'));
        Assert.Equal([$"choices.txt line 1|{Misc1}:Value=ModA.esm|--pick {Misc1}:Value=ModB.esm wins over the file",
            $"choices.txt line 3|{Misc2}=leave-alone|--pick {Misc2}:Value=ModA.esm wins over the file"], NotUsed(game.Decisions));

        // a whole-record --pick wins over every line for that record, and the same choice twice needs no word
        run = game.Patch([$"{Misc1}:Value=ModB.esm", $"{Misc1}:Weight=ModB.esm", $"{Misc2}=ModA.esm"], ["--pick", $"{Misc1}=ModA.esm", "--pick", $"{Misc2}=ModA.esm"]);
        Assert.Equal(["B_Misc 10/3 B_K1", "B_Misc2 11/4"], game.Items());
        Assert.Equal(2, run.Err.Split("wins over the file").Length - 1);
    }

    // 0.42.0: the last one was reported and the first one built, in a field that both mods changed
    [Theory]
    [InlineData(":Value=ModA.esm", ":Value=ModB.esm", "field")]
    [InlineData(":Weight=ModB.esm", ":weight=ModA.esm", "field")]
    [InlineData("=ModA.esm", "=ModB.esm", "record")]
    public void Two_picks_that_decide_the_same_thing_stop_the_run(string first, string second, string what)
    {
        using var game = new Game();
        var run = game.Patch(extra: ["--pick", Misc1 + first, "--pick", $"{Misc2}=ModA.esm", "--pick", Misc1 + second]);
        Assert.Equal((2, "RESULT: CANNOT BUILD (bad arguments; see the message above)", $"--pick {Misc1}{first} and --pick {Misc1}{second} name two plugins for the same {what}. Keep one of the two options, and run again."),
            (run.Code, run.Result, run.Err));
        Assert.False(Directory.Exists(game.Out));
    }

    [Fact]
    public void The_same_pick_twice_is_one_choice()
    {
        using var game = new Game();
        // a field both mods changed, one that only ModA changed, and a whole record
        string[] once = ["--pick", $"{Misc1}:Value=ModA.esm", "--pick", $"{Misc1}:Weight=ModB.esm", "--pick", $"{Misc2}=ModA.esm"];
        var one = game.Patch(extra: once);
        var bytes = File.ReadAllBytes(game.PatchFile);
        Assert.Equal(["B_Misc 10/1 B_K1+B_K2", "B_Misc2 11/4"], game.Items());
        var two = game.Patch(extra: [.. once, .. once.Select(o => o.Replace("ModA.esm", "moda.esm"))]);
        Assert.Equal((0, "", ""), (two.Code, one.Err, two.Err));
        Assert.Equal(bytes, File.ReadAllBytes(game.PatchFile));
    }

    /// <summary>A field in another letter case isn't used, as before, and it doesn't take the right one out.</summary>
    [Theory]
    [InlineData("value=ModA.esm", "Value=ModA.esm", true)]
    [InlineData("Value=ModA.esm", "value=ModA.esm", false)]
    [InlineData("weight=ModB.esm", "Weight=ModB.esm", true)]
    public void The_same_pick_in_two_spellings_of_the_field_is_the_right_one(string first, string second, bool secondIsRight)
    {
        using var game = new Game();
        var (right, wrong) = secondIsRight ? (second, first) : (first, second);
        Assert.Equal(0, game.Patch(extra: ["--pick", $"{Misc1}:{right}"]).Code);
        var alone = File.ReadAllBytes(game.PatchFile);
        var run = game.Patch(extra: ["--pick", $"{Misc1}:{first}", "--pick", $"{Misc1}:{second}"]);
        Assert.Equal((0, $"WARNING: --pick {Misc1}:{wrong} was not used: MiscItem records have no field {wrong.Split('=')[0]} (the patch report and conflict's report name the fields)"), (run.Code, run.Err));
        Assert.Equal(alone, File.ReadAllBytes(game.PatchFile));
    }

    [Fact]
    public void A_pick_of_a_field_ranks_above_a_pick_of_its_record_in_either_order()
    {
        using var game = new Game();
        string[] record = ["--pick", $"{Misc1}=ModA.esm"], field = ["--pick", $"{Misc1}:Value=ModB.esm", "--pick", $"{Misc2}:Value=ModA.esm"];   // and the same field of another record
        foreach (var picks in new[] { [.. record, .. field], field.Concat(record).ToArray() })
        {
            var run = game.Patch(extra: picks);
            Assert.Equal((0, ""), (run.Code, run.Err));
            Assert.Equal(["B_Misc 20/3 B_K1", "B_Misc2 11/4"], game.Items());
        }
    }

    [Fact]
    public void A_line_that_matches_nothing_gets_a_warning()
    {
        using var game = new Game();
        var run = game.Patch([$"{Misc1}:Value=Gone.esm", "000999:Base.esm=leave-alone", $"{Misc1}:Weigth=ModB.esm", "000998:Base.esm:Value=ModA.esm", "000997:Base.esm=ModA.esm", $"{Misc2}=Gone.esm"]);
        Assert.Equal(0, run.Code);
        Assert.Equal(["B_Misc 20/3 B_K1+B_K2", "B_Misc2 21/4"], game.Items());
        string[] unused =
        [
            $"choices.txt line 1|{Misc1}:Value=Gone.esm|Gone.esm isn't active in the load order",
            $"choices.txt line 6|{Misc2}=Gone.esm|Gone.esm isn't active in the load order",
            "choices.txt line 2|000999:Base.esm=leave-alone|this patch changes nothing in that record, so there is nothing to leave out",
            $"choices.txt line 3|{Misc1}:Weigth=ModB.esm|MiscItem records have no field Weigth (the patch report and conflict's report name the fields)",
            "choices.txt line 4|000998:Base.esm:Value=ModA.esm|no mod in the load order overrides that record",
            "choices.txt line 5|000997:Base.esm=ModA.esm|that record has no Choice field that ModA.esm supplies, or the record isn't patched",
        ];
        Assert.Equal(unused, NotUsed(game.Decisions));
        foreach (var u in unused.Select(u => u.Split('|'))) Assert.Contains($"WARNING: {u[0]} ({u[1]}) was not used: {u[2]}", run.Err);
    }

    [Theory]
    [InlineData("--pick 000800:Base.esm=ModA.esm")]
    [InlineData("000800:Base.esm")]
    [InlineData("000800:Base.esm=")]
    [InlineData("000800:Base.esm=ModA")]
    [InlineData("000800:Base.esm:Value=leave-alone")]
    [InlineData("000800:Base.esm=leave alone")]
    [InlineData("000800:Base.esm=ModA.esm:ModB.esm")]
    [InlineData("000800:Base.esm=ModA.esm extra")]
    [InlineData("800:Base.esm=ModA.esm")]
    [InlineData("000800:Base.esm:Va lue=ModA.esm")]
    [InlineData(@"000800:Base.esm=..\ModA.esm")]
    [InlineData("000800:Base.esm:*=ModA.esm")]
    public void A_line_that_is_not_a_good_one_stops_the_run_before_it_writes(string line)
    {
        using var game = new Game();
        var run = game.Patch(["# first", line]);
        Assert.Equal((2, "RESULT: CANNOT BUILD (the --choices file can't be used; see the message above)"), (run.Code, run.Result));
        Assert.StartsWith($"choices.txt line 2: \"{line}\" can't be read. A line is <FormKey>=<plugin>, ", run.Err);
        Assert.False(Directory.Exists(game.Out));
    }

    [Theory]
    [InlineData("000800:Base.esm:Value=ModA.esm", "000800:Base.esm:value=ModB.esm", "choices.txt line 2: line 1 already decides 000800:Base.esm:value. Keep one of the two lines.")]
    [InlineData("000800:Base.esm=ModA.esm", "000800:BASE.esm=ModA.esm", "line 1 already decides 000800:")]
    [InlineData("000800:Base.esm:Value=ModA.esm", "000800:Base.esm=leave-alone", "line 1 already decides 000800:Base.esm, and a record with leave-alone can have no other line.")]
    [InlineData("000800:Base.esm=leave-alone", "000800:Base.esm:Value=ModA.esm", "line 1 already decides 000800:Base.esm:Value, and a record with leave-alone can have no other line.")]
    [InlineData("000800:Base.esm=ModA.esm", "000800:Base.esm:Value=ModB.esm", null)]   // a field's line ranks above the record's, as with --pick
    public void Two_lines_that_decide_the_same_thing_stop_the_run(string first, string second, string? message)
    {
        using var s = new Sandbox();
        var file = Path.Combine(s.Dir, "choices.txt");
        File.WriteAllLines(file, [first, second]);
        var said = new PatchChoices().Read(file);
        if (message is null) Assert.Null(said);
        else Assert.Contains(message, said);
    }

    /// <summary>Rule T10: made-up lines, good ones and good ones with one character changed. What the reader takes says the same as the line, and it never takes more.</summary>
    [Fact]
    public void The_reader_takes_a_line_only_as_it_is_written()
    {
        Assert.Equal("", PatchChoices.Parse("000800:base.ESM=Leave-Alone", "x")?.Plugin);
        var rnd = new Random(41);
        string Pick(params string[] of) => of[rnd.Next(of.Length)];
        int taken = 0, refused = 0;
        for (int i = 0; i < 20_000; i++)
        {
            var record = $"{rnd.Next(0x1000000):X6}:{Pick("Base.esm", "My Mod.esp", "a-b_c.ESL", "Mod #1.esm")}";
            var field = Pick("", "", "Value", "NNAM", "XTV2");
            var value = field.Length == 0 && rnd.Next(3) == 0 ? "leave-alone" : Pick("ModA.esm", "Mod #1.esm", "Mod.v2.esp", "ModÉ.esl");
            var (space, comment) = (Pick("", " ", "  "), Pick("", "", " # why", "\t#", "  # see Other.esm"));
            var line = $"{record}{(field.Length > 0 ? ":" + field : "")}{space}={space}{value}{comment}";
            var whole = PatchChoices.Parse(line, "x");
            Assert.True(whole is not null, line);
            Assert.Equal((record.ToLowerInvariant(), field, value == "leave-alone" ? "" : value), (whole!.FormKey.ToString().ToLowerInvariant(), whole.Typed ?? "", whole.Plugin));

            var at = rnd.Next(line.Length);
            var bad = line[..at] + Pick("", "=", ":", "#", " ", "\\", "/", "*", "\"", "\0", "\u202E", ",", "x", ".") + line[(at + rnd.Next(2))..];
            if (PatchChoices.Parse(bad, "x") is not { } got) { refused++; continue; }
            taken++;
            // written again from what was read, it is the line without its spaces and its comment
            var again = $"{got.FormKey}{(got.Typed is null ? "" : ":" + got.Typed)}={(got.Plugin.Length == 0 ? "leave-alone" : got.Plugin)}";
            var read = System.Text.RegularExpressions.Regex.Replace(bad, @"\s*=\s*", "=");
            Assert.True(read.StartsWith(again, StringComparison.OrdinalIgnoreCase) && System.Text.RegularExpressions.Regex.IsMatch(read[again.Length..], @"^(\s+#.*)?$"), $"{bad} was read as {again}");
        }
        Assert.True(taken > 1000 && refused > 1000, $"{taken} taken, {refused} refused");
    }

    [Fact]
    public void The_choices_file_is_never_written_over()
    {
        using var game = new Game();
        Directory.CreateDirectory(game.Out);
        foreach (var name in new[] { "patch-report.md", "patch-decisions.json", "patch-sources.json", "Plugins-with-patch.txt", "Plugins-without-patch.txt" })
        {
            var mine = Path.Combine(game.Out, name);
            File.WriteAllText(mine, "# mine");
            var run = game.Patch(extra: ["--choices", mine]);
            Assert.Equal((2, $"RESULT: CANNOT BUILD (the --choices file is the {name} that the run writes)"), (run.Code, run.Result));
            Assert.Equal("# mine", File.ReadAllText(mine));
            File.Delete(mine);
        }
        var file = Path.Combine(game.Dir, "my.txt");
        File.WriteAllText(file, "# mine");
        Assert.Equal(2, game.Patch(extra: ["--choices", file, "--log", file]).Code);
        Assert.Equal("# mine", File.ReadAllText(file));
        Assert.Contains("--choices is given twice", game.Patch(extra: ["--choices", file, "--choices", file]).Err);
        Assert.Contains("no such file", game.Patch(extra: ["--choices", file + "x"]).Err);
        Assert.Contains("can't read --choices", game.Patch(extra: ["--choices", game.Data]).Err);
    }

    // ---- the decisions ----

    [Fact]
    public void The_decisions_give_each_plugins_value_what_the_patch_took_and_why()
    {
        using var game = new Game();
        game.Patch();
        var d = game.Decisions;
        string Values(JsonElement f) => string.Join(" ", f.GetProperty("values").EnumerateArray().Select(v => $"{S(v, "plugin")}={S(v, "value")}{(v.GetProperty("sameAsPatch").GetBoolean() ? "*" : "")}"));
        string Line(JsonElement f, string plugin) => S(f.GetProperty("values").EnumerateArray().Single(v => S(v, "plugin") == plugin), "choicesLine");

        var value = Field(d, Misc1, "Value");
        Assert.Equal(("winner-kept", true, "20"), (S(value, "decision"), value.GetProperty("choice").GetBoolean(), S(value, "patchValue")));
        Assert.Equal("Base.esm=5 ModA.esm=10 ModB.esm=20*", Values(value));
        Assert.StartsWith("both changed it; the winner ModB.esm's value is kept", S(value, "why"));
        Assert.Equal($"{Misc1}:Value=ModA.esm", Line(value, "ModA.esm"));
        Assert.Null(Line(value, "ModB.esm"));

        var weight = Field(d, Misc1, "Weight");
        Assert.Equal(("forwarded", false, "3"), (S(weight, "decision"), weight.GetProperty("choice").GetBoolean(), S(weight, "patchValue")));
        Assert.Equal("ModA.esm", S(Assert.Single(weight.GetProperty("takenFrom").EnumerateArray()), "plugin"));
        Assert.Equal("Base.esm=1 ModA.esm=3* ModB.esm=1", Values(weight));

        var keywords = Field(d, Misc1, "Keywords");
        Assert.Equal(("merged", true), (S(keywords, "decision"), keywords.GetProperty("choice").GetBoolean()));
        Assert.DoesNotContain("*", Values(keywords));   // no plugin has both keywords
        Assert.Contains(";", S(keywords, "patchValue"));

        // a line copied from the file and changed does what it says on the next run
        game.Patch([Line(value, "ModA.esm"), Line(keywords, "ModB.esm"), S(d.GetProperty("records").EnumerateArray().Single(r => S(r, "formKey") == Misc2), "leaveAloneLine")]);
        Assert.Equal(["B_Misc 10/3 B_K2"], game.Items());
        value = Field(game.Decisions, Misc1, "Value");
        Assert.Equal(("picked", "10"), (S(value, "decision"), S(value, "patchValue")));
        Assert.Equal("picked", S(Assert.Single(value.GetProperty("choices").EnumerateArray()), "kind"));
    }

    [Fact]
    public void The_decisions_say_when_a_rule_and_no_lost_change_gave_a_field_its_value()
    {
        // a location whose base game list both mods leave empty: the patch takes the game's own list again
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var b = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
        var place = b.Locations.AddNew("B_Place");
        place.Name = "Old place";
        place.MasterUniqueNpcs = [new LocationCellUnique { Ref = new FormKey(b.ModKey, 0x900).ToLink<IPlacedNpcGetter>() }];
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        foreach (var (name, title) in new[] { ("ModA.esm", "New place"), ("ModB.esm", "Old place") })
        {
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(data);
            var x = mod.Locations.GetOrAddAsOverride(g.Open("Starfield.esm").Locations.Single());
            (x.Name, x.MasterUniqueNpcs) = (title, null);
            PluginWriter.Write(mod, data, g, NoGap);
        }
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*ModA.esm", "*ModB.esm"]);
        var (code, stdout, _) = ExeTests.RunSplit("patch", "--data", data, "--plugins", txt, "--out", Path.Combine(s.Dir, "patch"), "--quiet");
        Assert.True(code == 0, stdout);
        var d = JsonDocument.Parse(File.ReadAllText(Path.Combine(s.Dir, "patch", PatchDecisions.FileName))).RootElement;
        var list = Field(d, "000800:Starfield.esm", "MasterUniqueNpcs");
        Assert.Equal(("taken-along", "a location's base game list comes from the last official plugin that has it, Starfield.esm"), (S(list, "decision"), S(list, "why")));
        Assert.Equal([true, false, false], list.GetProperty("values").EnumerateArray().Select(v => v.GetProperty("sameAsPatch").GetBoolean()));
        Assert.Equal("forwarded", S(Field(d, "000800:Starfield.esm", "Name"), "decision"));
    }

    /// <summary>What the run knows besides its decisions.</summary>
    [Fact]
    public void The_decisions_name_the_run_its_problems_and_what_was_not_compared()
    {
        using var game = new Game();
        game.Mod("ModC.esm", (_, c, _) => c.Weight = 9);
        PatchCellsTests.MakeUnreadable(Path.Combine(game.Data, "ModC.esm"), "MISC", "B_Misc2");
        // B_Misc: the winner's values are picked, so the record is today's and stays out
        var run = game.Patch([$"{Misc1}:Value=ModC.esm", $"{Misc1}:Weight=ModC.esm", $"{Misc1}:Keywords=ModC.esm"], ["--include-official"], ["Base.esm", "ModA.esm", "ModB.esm", "ModC.esm", "Gone.esm"]);
        Assert.Equal(2, run.Code);
        var d = game.Decisions;
        Assert.Equal((1, Path.Combine(game.Dir, "choices.txt"), true), (d.GetProperty("schema").GetInt32(), S(d, "choicesFile"), d.GetProperty("includeOfficial").GetBoolean()));
        Assert.StartsWith("sf-mod-check ", S(d, "tool"));
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", S(d, "made"));
        Assert.Contains("Gone.esm", Assert.Single(d.GetProperty("loadOrderProblems").EnumerateArray()).GetString());
        Assert.Equal("ModC.esm", S(Assert.Single(d.GetProperty("notCompared").EnumerateArray()), "plugin"));
        Assert.Equal(1, d.GetProperty("counts").GetProperty("pluginsNotFullyCompared").GetInt32());
        Assert.Contains(d.GetProperty("notes").EnumerateArray(), n => n.GetString()!.Contains("would equal today's"));
        var item = d.GetProperty("records").EnumerateArray().Single(r => S(r, "formKey") == Misc1);
        Assert.False(item.GetProperty("inPatch").GetBoolean());
        Assert.All(item.GetProperty("fields").EnumerateArray(), f => Assert.Empty(f.GetProperty("takenFrom").EnumerateArray()));

        // the masters are the patch's
        Assert.Equal(0, game.Patch().Code);
        d = game.Decisions;
        Assert.Equal(("ConflictPatch.esm", false), (S(d, "patch"), d.GetProperty("includeOfficial").GetBoolean()));
        Assert.Equal(["Base.esm", "ModA.esm", "ModB.esm"], d.GetProperty("masters").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(JsonValueKind.Null, d.GetProperty("choicesFile").ValueKind);
    }

    /// <summary>What a field says when this run brings back nothing in it: with --only a change that another plugin lost is not known.</summary>
    [Fact]
    public void A_field_the_run_did_not_decide_says_only_what_the_run_did()
    {
        using var game = new Game();
        game.Mod("ModB.esm", (a, _, _) => a.Weight = 7);
        game.Mod("ModC.esm", (_, c, _) => c.Weight = 9);
        Assert.Equal(0, game.Patch(active: [.. AB, "ModC.esm"], extra: ["--only", "ModB.esm"]).Code);
        var value = Field(game.Decisions, Misc1, "Value");   // ModA's 10 is lost, and --only leaves it out
        Assert.Equal(("today", "this run brings back no change in this field, so the value the game uses today stays", "5"), (S(value, "decision"), S(value, "why"), S(value, "patchValue")));
    }

    /// <summary>A plugin's copy can have a field that Mutagen can't read. The patch doesn't need it, so the record is built as before, and the
    /// decisions leave the field out, or say so when the run decided it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_value_that_cant_be_read_never_stops_the_record(bool decided)
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        b.Locations.AddNew("B_Place").Name = "Old place";
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        foreach (var name in new[] { "ModA.esm", "ModB.esm", "ModC.esm" })
        {
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(data);
            var x = mod.Locations.GetOrAddAsOverride(g.Open("Base.esm").Locations.Single());
            if (name == "ModB.esm") { x.Name = "New place"; if (decided) x.PlanetID = 5; }
            PluginWriter.Write(mod, data, g, NoGap);
        }
        // ModA's planet number is one byte long
        var path = Path.Combine(data, "ModA.esm");
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, stored) => rec.Sig != "LCTN" ? null
            : new PluginEdit.RecordChange(rec.FormId, body => PluginEdit.PackFields(Subrecords.Parse(body, out _).Where(f => f.Type != "YNAM").Append(("YNAM", new byte[] { 1 }))))));
        var (txt, log) = (Path.Combine(s.Dir, "Plugins.txt"), Path.Combine(s.Dir, "run.log"));
        File.WriteAllLines(txt, ["*Base.esm", "*ModA.esm", "*ModB.esm", "*ModC.esm"]);
        var (_, stdout, stderr) = ExeTests.RunSplit("patch", "--data", data, "--plugins", txt, "--out", Path.Combine(s.Dir, "patch"), "--quiet", "--log", log);
        Assert.True(ExeTests.ResultLine(stdout).Contains(": 1 records, "), stdout + stderr);
        var d = JsonDocument.Parse(File.ReadAllText(Path.Combine(s.Dir, "patch", PatchDecisions.FileName))).RootElement;
        Assert.Equal("forwarded", S(Field(d, "000800:Base.esm", "Name"), "decision"));
        Assert.Contains("the values of PlanetID can't be shown: ", File.ReadAllText(log));
        var planet = d.GetProperty("records")[0].GetProperty("fields").EnumerateArray().Where(f => S(f, "field") == "PlanetID").ToList();
        if (decided) Assert.StartsWith("(unreadable: ", S(Assert.Single(planet), "patchValue"));
        else Assert.Empty(planet);
    }

    [Fact]
    public void The_numbers_in_the_decisions_are_those_of_the_report_and_the_result_line()
    {
        using var game = new Game();
        // three mods, so that a field changed by two losing plugins is there too, and a record that only a pick names
        game.Mod("ModC.esm", (a, _, _) => a.Weight = 1);
        foreach (var choices in new[] { null, new[] { $"{Misc1}:Weight=Base.esm" }, [$"{Misc2}=leave-alone"] })
        {
            var run = game.Patch(choices, active: [.. AB, "ModC.esm"]);
            Assert.Equal(0, run.Code);
            var d = game.Decisions;
            var n = d.GetProperty("counts");
            int N(string name) => n.GetProperty(name).GetInt32();
            Assert.Contains($": {N("records")} records, {N("fieldsForwarded")} fields forwarded, {N("picksUsed")} picks used, {N("listsMerged")} shared lists merged, {N("choicesKeptWinner")} choice", run.Result);
            var records = d.GetProperty("records").EnumerateArray().ToList();
            var fields = records.SelectMany(r => r.GetProperty("fields").EnumerateArray()).ToList();
            var rows = fields.SelectMany(f => f.GetProperty("choices").EnumerateArray()).ToList();
            Assert.Equal(N("records"), records.Count(r => r.GetProperty("inPatch").GetBoolean()));
            Assert.Equal(N("fieldsForwarded"), fields.SelectMany(f => f.GetProperty("takenFrom").EnumerateArray()).Count(t => !t.GetProperty("picked").GetBoolean()));
            Assert.Equal((N("picksUsed"), N("listsMerged"), N("choicesKeptWinner"), N("choices")),
                (rows.Count(r => S(r, "kind") == "picked"), rows.Count(r => S(r, "kind") == "merged"), rows.Count(r => S(r, "kind") == "winner-kept"), rows.Count));
            Assert.Equal((N("recordsNotBuilt"), N("recordsLeftAlone")), (d.GetProperty("notBuilt").GetArrayLength(), d.GetProperty("leftAlone").GetArrayLength()));
            Assert.Contains($"## Records in the patch ({N("records")})", game.Report);
            if (N("choices") > 0) Assert.Contains($"## Choices ({N("choices")}; {N("choicesKeptWinner")} kept the winner's value", game.Report);
        }
    }
}
