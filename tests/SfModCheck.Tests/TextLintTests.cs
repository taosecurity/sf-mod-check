// The text lint (TextLint.cs, catalog M6-13). All plugins, names and texts are made up.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class TextLintTests
{
    const string Objective = "Objectives[0].DisplayText";

    static TextCommand.PluginText Plugin(params TextCommand.Rec[] recs) => new() { Name = "Mod.esm", Records = recs.ToList() };
    static TextCommand.Rec Rec(string type, params (string Field, string Text, string? Was)[] s) =>
        new(type, "000801:Mod.esm", "M_Rec", s.Any(x => x.Was != null) ? TextCommand.KindChanged : TextCommand.KindNew, s.Select(x => new TextCommand.Str(x.Field, x.Text, x.Was)).ToList());

    static TextLintResult Lint(string field, string text, TextLintSettings? s = null, params (string Type, string Name)[] names) =>
        TextLint.Run([Plugin(Rec("QUST", (field, text, null)))], _ =>
        {
            var set = new TextLint.NameSet();
            foreach (var (t, n) in names) set.Add(t, n);
            return set;
        }, s ?? new() { Rules = TextLint.AllRules });

    static List<string> Found(TextLintResult r, string rule) => r.Findings.Where(f => f.Rule == rule).Select(f => f.Found).ToList();

    [Fact]
    public void A_finding_names_the_record_the_field_the_text_and_the_right_word()
    {
        var r = Lint("Name", "Aquire thier maps, and thier keys");
        Assert.Equal(["Aquire", "thier"], Found(r, TextLint.Misspelling));   // the same slip once for each text
        var f = r.Findings[1];
        Assert.Equal(("Mod.esm", "QUST", "000801:Mod.esm", "M_Rec", "Name", "Aquire thier maps, and thier keys"), (f.Plugin, f.Type, f.FormKey, f.EditorId, f.Field, f.Text));
        Assert.Contains(TextLint.Lines(r, 0), l => l == "  Mod.esm: QUST M_Rec [000801:Mod.esm] Name: \"thier\": did you mean \"their\"?; text: \"Aquire thier maps, and thier keys\"");
        Assert.Equal(TextLintVerdict.Warnings, r.Verdict);
    }

    [Theory]
    [InlineData("Go to the the ship", "the the")]
    [InlineData("The the ship", "The the")]
    [InlineData("I know that that is true, had had, no no", null)]
    [InlineData("Go to New New Cove", null)]
    [InlineData("safe safe safe", null)]
    [InlineData("run run run run", null)]
    [InlineData("other the theater", null)]
    [InlineData("the <Alias=Ship> the", null)]
    public void Doubled_words(string text, string? found) => Assert.Equal(found == null ? [] : [found], Found(Lint("Text", text), TextLint.DoubledWord));

    [Theory]
    [InlineData("Wait , what", " ,")]
    [InlineData("Really ?", " ?")]
    [InlineData("Stop .", " .")]
    [InlineData("Find <Alias=Target> .", " .")]
    [InlineData("Well ... yes", null)]
    [InlineData("A .50 round", null)]
    [InlineData("Power : 5", null)]
    [InlineData("Area !!!Warning!!!", null)]
    [InlineData("Wait, what?\n.", null)]
    public void Space_before_punctuation(string text, string? found) => Assert.Equal(found == null ? [] : [found], Found(Lint("Text", text), TextLint.SpaceBefore));

    [Theory]
    [InlineData("Go (now", "(")]
    [InlineData("Go now)", ")")]
    [InlineData("Go (now]", "]")]
    [InlineData("Go to <Alias=Target", "<Alias=Target")]
    [InlineData("Go (to [the] ship)", null)]
    [InlineData("1) Go\n2) Stop\na) Wait\n3.) Run", null)]
    [InlineData("Health < 50 and <Alias=Target.Name(x> ok", null)]
    public void Brackets(string text, string? found) => Assert.Equal(found == null ? [] : [found], Found(Lint("Text", text), TextLint.Brackets));

    [Theory]
    [InlineData("\"Go\" and “stop”", 1)]
    [InlineData("don't and won’t", 1)]
    [InlineData("“don't”", 0)]
    [InlineData("<font face=\"x\">“Go”</font>", 0)]
    public void Mixed_quotes(string text, int n) => Assert.Equal(n, Found(Lint("Text", text), TextLint.MixedQuotes).Count);

    [Theory]   // a console without curly marks prints them straight, so words say which mark is curly and where
    [InlineData("don't and won’t.", "(U+2019) is in won’t.")]
    [InlineData("a \"b\" and “see that”", "(U+201C) is in “see")]
    public void Mixed_quotes_say_where_the_curly_mark_is(string text, string where) =>
        Assert.EndsWith(where, Lint("Text", text).Findings.Single(f => f.Rule == TextLint.MixedQuotes).Message);

    [Fact]
    public void Title_case_is_judged_in_objectives_only_and_keeps_names()
    {
        Assert.Equal(["Old, Writings"], Found(Lint(Objective, "Burn the Old Writings"), TextLint.TitleCase));
        Assert.Empty(Found(Lint("Name", "Burn the Old Writings"), TextLint.TitleCase));
        Assert.Empty(Found(Lint(Objective, "(Optional) Find a key. Talk to <Alias=Some One> on the UC ship"), TextLint.TitleCase));
        // a whole name of any record, and one word of a person's name
        Assert.Empty(Found(Lint(Objective, "Burn the Old Writings", null, ("BOOK", "Old Writings")), TextLint.TitleCase));
        Assert.Empty(Found(Lint(Objective, "Take Mira's ship to Port Cove", null, ("NPC_", "Mira Vale"), ("LCTN", "Port Cove")), TextLint.TitleCase));
        // one word of a thing's name is no name
        Assert.Equal(["Writings"], Found(Lint(Objective, "Burn the Writings", null, ("BOOK", "Old Writings")), TextLint.TitleCase));
    }

    [Fact]
    public void Title_case_runs_only_when_asked() => Assert.Empty(Lint(Objective, "Burn the Old Writings", new()).Findings);

    [Fact]
    public void Another_language_is_counted_and_only_the_users_rules_judge_it()
    {
        using var box = new Box();
        var german = Plugin(Rec("BOOK", ("Text", "Der Weg ist lang und das Schiff ist alt .", null), ("Name", "Schiff .", null)));
        var r = TextLint.Run([german], _ => null, new());
        Assert.Empty(r.Findings);
        Assert.Equal(2, r.OtherLanguage["Mod.esm"]);
        Assert.Equal(TextLintVerdict.Incomplete, r.Verdict);
        Assert.Contains("2 strings not in English", TextLint.Summary(r));
        r = TextLint.Run([german], _ => null, new() { RulesFile = box.Rules("word: Schiff | say Boot") });
        Assert.Equal(2, r.Findings.Count);
        Assert.Equal(1, Lint("Text", "Корабль .").OtherLanguage["Mod.esm"]);
    }

    [Fact]
    public void The_rules_file_adds_words_and_patterns_with_messages_and_allows_words()
    {
        using var box = new Box();
        var file = box.Rules("# ours", "word: On/Off | use Enable or Disable", @"pattern: \([^)]*\) | no parentheses", "pattern:  At <Alias= | lower case", "allow: Galdor", "word: alias | tag");
        var r = Lint(Objective, "Turn the on/off switch (now) At <Alias=Ship> in Galdor", new() { RulesFile = file });
        Assert.Equal([("on/off", "use Enable or Disable"), ("(now)", "no parentheses")], r.Findings.Where(f => f.Rule == TextLint.OwnRule).Select(f => (f.Found, f.Message)).Take(2));
        Assert.Contains(r.Findings, f => f.Message == "lower case");      // a pattern sees the tags
        Assert.DoesNotContain(r.Findings, f => f.Message == "tag");       // a word doesn't
        Assert.DoesNotContain(r.Findings, f => f.Found.Contains("Galdor"));
        Assert.Empty(Lint("Text", "neon/offline", new() { RulesFile = file }).Findings);   // whole words only
        Assert.Equal(4, r.OwnRules);
    }

    [Theory]
    [InlineData("colour", "isn't a rule")]
    [InlineData("word: colour", "no message")]
    [InlineData("pattern: ( | x", "can't be read")]
    [InlineData("pattern: a* | x", "empty text")]
    public void A_bad_rules_line_stops_the_run_and_names_the_line(string line, string why)
    {
        using var box = new Box();
        var r = Lint("Text", "ok", new() { RulesFile = box.Rules("# one", line) });
        Assert.Equal(TextLintVerdict.CannotRun, r.Verdict);
        Assert.Contains("rules.txt, line 2", r.Problem);
        Assert.Contains(why, r.Problem);
        Assert.Contains("missing.txt", Lint("Text", "ok", new() { RulesFile = Path.Combine(box.Dir, "missing.txt") }).Problem);
    }

    [Fact]
    public void A_slip_the_master_has_too_is_counted_but_not_reported()
    {
        var r = TextLint.Run([Plugin(Rec("BOOK", ("Text", "thier new wich", "thier old")))], _ => null, new());
        Assert.Equal(["wich"], Found(r, TextLint.Misspelling));
        Assert.Equal(1, r.InMaster);
    }

    [Theory]
    [InlineData(Objective, "Burn the Old Writings", "Burn the old Writings", 1)]      // the capital that stayed
    [InlineData(Objective, "Burn the Old Writings now", "Burn the Old Writings today", 2)]
    [InlineData("Text", "Thier ship left. Take thier maps.", "Take thier maps.", 1)]   // another letter case
    [InlineData("Text", "Wait , what", "Wait , now", 1)]
    [InlineData("Text", "Day one\nWait , what", "Day two\nWait , what", 1)]
    public void Only_what_the_change_brings_in_is_reported(string field, string was, string now, int inMaster)
    {
        var r = TextLint.Run([Plugin(Rec("QUST", (field, now, was)))], _ => null, new() { Rules = TextLint.AllRules });
        Assert.Empty(r.Findings);
        Assert.Equal(inMaster, r.InMaster);
    }

    [Fact]
    public void A_new_mark_in_another_place_is_not_taken_for_the_masters()
    {
        var r = TextLint.Run([Plugin(Rec("BOOK", ("Text", "Go home , now", "Wait , what")))], _ => null, new());
        Assert.Equal([" ,"], Found(r, TextLint.SpaceBefore));
        r = TextLint.Run([Plugin(Rec("BOOK", ("Text", "Press (A) to go (now", "Press (A to go")))], _ => null, new());
        Assert.Equal(["("], Found(r, TextLint.Brackets));
    }

    [Fact]
    public void Short_names_do_not_hide_that_a_plugin_is_in_another_language()
    {
        var recs = Enumerable.Range(0, 40).Select(_ => Rec("MISC", ("Name", "Schwerer Raumanzug", null))).Append(Rec("BOOK", ("Text", "Der Weg ist lang und alt", null)));
        var r = TextLint.Run([Plugin(recs.ToArray())], _ => null, new());
        Assert.Equal(41, r.OtherLanguage["Mod.esm"]);
        Assert.Equal(TextLintVerdict.Incomplete, r.Verdict);
    }

    [Fact]
    public void A_slip_is_found_in_a_possessive_and_in_a_hyphenated_word() =>
        Assert.Equal(["goverment", "recieved"], Found(Lint("Text", "The goverment's well-recieved plan"), TextLint.Misspelling));

    [Fact]
    public void An_allowed_word_covers_its_possessive_and_a_phrase_is_refused()
    {
        using var box = new Box();
        Assert.Empty(Lint(Objective, "Take Galdor's key", new() { Rules = TextLint.AllRules, RulesFile = box.Rules("allow: Galdor") }).Findings);
        var hyphen = box.Rules("allow: Wich-Haven", "allow: Mk2");
        Assert.Equal(["wich"], Found(Lint("Text", "Go to Wich-Haven, wich is far", new() { RulesFile = hyphen }), TextLint.Misspelling));
        Assert.Contains("one word", Lint("Text", "x", new() { RulesFile = box.Rules("allow: Burn Ward") }).Problem);
    }

    [Fact]
    public void One_odd_word_does_not_make_a_plugin_another_language()
    {
        var r = TextLint.Run([Plugin(Rec("MISC", ("Name", "Le Cafe Mug", null), ("Name", "Rusty Sword", null), ("Name", "Recieved Parcel", null)))], _ => null, new());
        Assert.Empty(r.OtherLanguage);
        Assert.Single(r.Findings);
    }

    [Fact]
    public void A_slow_pattern_is_dropped_after_one_text_and_named_as_not_checked()
    {
        using var box = new Box();
        var slow = new string('a', 60) + "!";
        var r = TextLint.Run([Plugin(Rec("BOOK", ("Text", slow, null), ("Name", slow, null)))], _ => null, new() { RulesFile = box.Rules(@"pattern: ^(a+)+$ | x") });
        Assert.Contains("took more than 2 seconds", Assert.Single(r.NotChecked));
        Assert.Equal(TextLintVerdict.Incomplete, r.Verdict);
    }

    [Fact]
    public void Missing_master_text_and_no_rules_are_never_a_clean_result()
    {
        var p = Plugin(Rec("BOOK", ("Text", "Fine.", null)));
        p.MasterWarning = "the master's strings weren't found.";
        Assert.Equal(TextLintVerdict.Incomplete, TextLint.Run([p], _ => null, new()).Verdict);
        Assert.Equal(TextLintVerdict.CannotRun, Lint("Text", "x", new() { Rules = [] }).Verdict);
    }

    [Fact]
    public void Verdicts_say_what_was_not_checked_and_when_a_finding_fails()
    {
        Assert.Equal(TextLintVerdict.Clean, Lint("Text", "Fine.").Verdict);
        Assert.Equal(TextLintVerdict.Failed, Lint("Text", "thier", new() { Fail = true }).Verdict);
        var p = Plugin(Rec("BOOK", ("Text", "Fine.", null)));
        p.Unread.Add("its quest records could not be read");
        var r = TextLint.Run([p], _ => null, new());
        Assert.Equal(TextLintVerdict.Incomplete, r.Verdict);
        Assert.Contains(TextLint.Lines(r, 0), l => l.Contains("its quest records could not be read"));
        Assert.Equal(TextLintVerdict.CannotRun, Lint("Text", "x", new() { Rules = ["spelling"] }).Verdict);
        Assert.Equal("no text to check", TextLint.Summary(TextLint.Run([Plugin()], _ => null, new())));
    }

    [Fact]
    public void A_cut_list_says_so_and_a_control_character_is_escaped()
    {
        var r = Lint("Text", "thier\u001b wich teh");
        var l = TextLint.Lines(r, 1);
        Assert.Contains("  ... and 2 more (--max 0 lists them all)", l);
        Assert.DoesNotContain(l, x => x.Contains('\u001b'));
        Assert.Equal(3, TextLint.Json(r)["findings"]!.AsArray().Count);
    }

    [Fact]
    public void A_real_plugin_is_read_with_the_names_of_its_masters()
    {
        using var box = new Box();
        string data = box.Sub("Data"), mods = box.Sub("mods");
        var opt = new WriteOptions { GapCheck = false, FixEffects = false };
        var s = BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
        s.Npcs.AddNew("S_Mira").Name = "Mira Vale";
        s.Planets.AddNew("S_Planet").Name = "Veyra";
        s.GenericBaseForms.AddNew("S_Ship").Components.Add(new FullNameComponent { Name = "Pale Heron" });
        using (var g = new GameData(data)) PluginWriter.Write(s, data, g, opt);
        using (var g = new GameData(data, [mods]))
        {
            g.Open("Starfield.esm");
            var m = BuildKit.Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod");
            var q = m.Quests.AddNew("M_Quest");
            q.Objectives.Add(new QuestObjective { Index = 10, DisplayText = "Speak to Mira about the Harvest" });
            q.Objectives.Add(new QuestObjective { Index = 20, DisplayText = "Return to Mira on Veyra and board the Pale Heron" });
            PluginWriter.Write(m, mods, g, opt);
        }
        var lo = LoadOrderSetup.Build(data, new LoadOrderSetup.PluginOrder(["Mod.esm"], [], "test"), [mods]);
        try
        {
            var text = TextCommand.Collect(lo.Plugins.Single(p => p.FileName == "Mod.esm"), lo, null);
            var r = TextLint.Run([text], lo, new() { Rules = TextLint.AllRules });
            var f = Assert.Single(r.Findings);
            Assert.Equal(("Harvest", Objective), (f.Found, f.Field));
            Assert.Empty(r.Notes);
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    sealed class Box : Sandbox
    {
        public string Rules(params string[] lines)
        {
            var f = Path.Combine(Dir, "rules.txt");
            File.WriteAllLines(f, lines);
            return f;
        }
    }
}
