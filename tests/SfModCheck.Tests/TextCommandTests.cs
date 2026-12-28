// sf-mod-check 0.28.0: the text command (TextCommand.cs), tests 1 to 8 of NOTES.md "0.28.0 (Followups)", part (a).
// All plugins are made up: a made-up Starfield.esm stands in for the official file.
using System.IO.Compression;
using System.Text.Json.Nodes;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class TextCommandTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Data\Starfield.esm: ingestibles S_Drink (named "Water") and S_Food (named "Bread", weight 1).
    /// mods\Mod.esm: a new BOOK, MESG (text and two buttons), TMLM (body text and a menu item) and MISC; overrides
    /// S_Drink renamed "Clean Water" and S_Food with only its weight changed.</summary>
    sealed class Set : Sandbox
    {
        public readonly string Data, ModDir;
        public readonly FormKey Drink, Food;

        public Set(Action<StarfieldMod>? more = null, Action<StarfieldMod>? baseMore = null)
        {
            Data = Sub("Data");
            ModDir = Sub("mods");
            var s = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
            baseMore?.Invoke(s);
            var drink = s.Ingestibles.AddNew("S_Drink");
            drink.Name = "Water";
            Drink = drink.FormKey;
            var food = s.Ingestibles.AddNew("S_Food");
            food.Name = "Bread";
            food.Weight = 1;
            Food = food.FormKey;
            using (var g = new GameData(Data)) PluginWriter.Write(s, Data, g, NoGap);
            using (var g = new GameData(Data, [ModDir]))
            {
                var sf = g.Open("Starfield.esm");
                var m = Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod");
                var book = m.Books.AddNew("M_Book");
                book.Name = "Field Guide";
                book.Text = "Page one.";
                var msg = m.Messages.AddNew("M_Msg");
                msg.Description = "Proceed?";
                msg.MenuButtons.Add(new MessageButton { Text = "Yes" });
                msg.MenuButtons.Add(new MessageButton { Text = "No" });
                var term = m.TerminalMenus.AddNew("M_Term");
                term.BodyTexts = new ExtendedList<TerminalMenuBodyText> { new() { Text = "Welcome aboard" } };
                term.MenuItems = new ExtendedList<TerminalMenuItem> { new() { Text = "Crew logs", Target = new TerminalMenuItemForceRedraw() } };
                m.MiscItems.AddNew("M_Rock").Name = "Lucky Rock";
                m.Ingestibles.GetOrAddAsOverride(sf.Ingestibles.First(k => k.EditorID == "S_Drink")).Name = "Clean Water";
                m.Ingestibles.GetOrAddAsOverride(sf.Ingestibles.First(k => k.EditorID == "S_Food")).Weight = 2;
                more?.Invoke(m);
                PluginWriter.Write(m, ModDir, g, NoGap);
            }
        }

        public string Mod => Path.Combine(ModDir, "Mod.esm");

        public (int Code, string Stdout, string Stderr) Text(string target, params string[] extra) =>
            ExeTests.RunSplit(new[] { "text", target, "--data", Data }.Concat(extra).ToArray());
    }

    static List<string> Lines(string stdout) => stdout.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

    /// <summary>The lines from the plugin's heading to the RESULT line (the byline and the "text of" line left out).</summary>
    static List<string> Listing(string stdout) =>
        Lines(stdout).SkipWhile(l => !l.StartsWith("Mod.esm (", StringComparison.Ordinal)).TakeWhile(l => !l.StartsWith("RESULT:", StringComparison.Ordinal)).ToList();

    /// <summary>0.40.0, seen on real mods: an official add-on holds a location as a partial form without its name, and the mod's whole
    /// override has the name the game shows. Only the location it renames is listed. Nor is a name listed as cleared that the mod's own
    /// partial form leaves out.</summary>
    [Fact]
    public void A_name_that_a_masters_partial_location_leaves_out_is_the_earlier_ones()
    {
        using var s = new Set(baseMore: b =>
        {
            b.Locations.AddNew("S_Mile").Name = "Red Mile";
            b.Locations.AddNew("S_Clinic").Name = "Clinic";
        });
        Location Over(StarfieldMod mod, IStarfieldModGetter from, string edid) => mod.Locations.GetOrAddAsOverride(from.Locations.First(l => l.EditorID == edid));
        void Partial(string name, string master, params string[] edids)
        {
            using var g = new GameData(s.Data, [s.ModDir]);
            var from = g.Open("Starfield.esm");
            var m = Plugin.New(name, PluginStyle.Full, "test", "made-up add-on");
            m.Keywords.AddNew("P_Key");
            foreach (var edid in edids)
            {
                var l = Over(m, master == "Starfield.esm" ? from : g.Open(master), edid);
                l.Name = null;
                l.MajorRecordFlagsRaw |= 0x4000;
            }
            PluginWriter.Write(m, s.ModDir, g, NoGap);
        }
        Partial("Addon.esm", "Starfield.esm", "S_Mile", "S_Clinic");
        using (var g = new GameData(s.Data, [s.ModDir]))
        {
            var (sf, addon) = (g.Open("Starfield.esm"), g.Open("Addon.esm"));
            var m = Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod");
            Over(m, sf, "S_Mile");
            Over(m, sf, "S_Clinic").Name = "The Clinic";
            m.MiscItems.AddNew("M_Rock").Keywords = [addon.Keywords.First().ToLink<IKeywordGetter>()];   // makes Addon.esm a master
            PluginWriter.Write(m, s.ModDir, g, NoGap);
        }
        var (code, stdout, stderr) = s.Text(s.Mod);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("The Clinic", stdout);
        Assert.Contains("        was: Clinic", stdout);
        Assert.DoesNotContain("Red Mile", stdout);

        Partial("Own.esm", "Addon.esm", "S_Mile");
        (code, stdout, stderr) = s.Text(Path.Combine(s.ModDir, "Own.esm"));
        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain("Red Mile", stdout);
    }

    [Fact]
    public void Test1_new_book_message_terminal_and_misc_strings_are_listed_with_their_paths_by_type()
    {
        using var s = new Set();
        var (code, stdout, stderr) = s.Text(s.Mod);
        Assert.True(code == 0, stdout + stderr);
        var l = Lines(stdout);
        Assert.Contains("  BOOK (1 record, 2 strings)", l);
        Assert.Contains(l, x => x.StartsWith("    BOOK M_Book [", StringComparison.Ordinal) && x.EndsWith(":Mod.esm] new", StringComparison.Ordinal));
        Assert.Contains("      Name: Field Guide", l);
        Assert.Contains("      Text: Page one.", l);
        Assert.Contains("  MESG (1 record, 3 strings)", l);
        Assert.Contains("      Description: Proceed?", l);
        Assert.Contains("      MenuButtons[0].Text: Yes", l);
        Assert.Contains("      MenuButtons[1].Text: No", l);
        Assert.Contains("  TMLM (1 record, 2 strings)", l);
        Assert.Contains("      BodyTexts[0].Text: Welcome aboard", l);
        Assert.Contains("      MenuItems[0].Text: Crew logs", l);
        Assert.Contains("  MISC (1 record, 1 string)", l);
        Assert.Contains("      Name: Lucky Rock", l);
        // grouped by type in signature order
        var heads = l.Where(x => x.Length > 2 && x.StartsWith("  ", StringComparison.Ordinal) && x[2] != ' ').Select(x => x[2..6]).ToList();
        Assert.Equal(["ALCH", "BOOK", "MESG", "MISC", "TMLM"], heads);
        Assert.Contains("RESULT: text: 9 strings in 5 records (4 new, 1 changed) in Mod.esm", stdout);
    }

    // 0.28.0 step 5 (bug hunt: a real override drops its master's quest name and objectives, and text listed nothing):
    // an override that clears a string its master has is listed, with "(no text)" and the master's text as "was"
    [Fact]
    public void Test9_an_override_that_clears_a_master_string_is_listed_as_no_text_with_was()
    {
        using var s = new Set(m => m.Ingestibles.First(x => x.EditorID == "S_Food").Name = null);
        var (code, stdout, stderr) = s.Text(s.Mod);
        Assert.True(code == 0, stdout + stderr);
        var l = Listing(stdout);
        var at = l.FindIndex(x => x == $"    ALCH S_Food [{s.Food}] changed");
        Assert.True(at >= 0, stdout);
        Assert.Equal("      Name: (no text)", l[at + 1]);
        Assert.Equal("        was: Bread", l[at + 2]);
        Assert.Contains("  ALCH (2 records, 2 strings)", l);
        Assert.Contains("RESULT: text: 10 strings in 6 records (4 new, 2 changed) in Mod.esm", stdout);

        var (jcode, json, jerr) = s.Text(s.Mod, "--json");
        Assert.True(jcode == 0, json + jerr);
        var food = System.Text.Json.Nodes.JsonNode.Parse(json)!["plugins"]![0]!["records"]!.AsArray()
            .Single(r => (string?)r!["editorId"] == "S_Food")!;
        Assert.Equal("changed", (string?)food["kind"]);
        var str = food["strings"]!.AsArray().Single()!;
        Assert.Equal("Name", (string?)str["field"]);
        Assert.Equal("", (string?)str["text"]);
        Assert.Equal("Bread", (string?)str["was"]);
    }

    // 0.28.0 code review round 2: a string at its master entry's place keeps it, so a later exact match isn't taken by
    // an earlier text-only one (["Accept", "Decline"] to ["Decline", "Decline"] listed [1] as changed from Accept)
    [Fact]
    public void Test14_an_exact_match_is_paired_before_a_text_match()
    {
        var master = new List<TextCommand.Str> { new("MenuButtons[0].Text", "Accept", null), new("MenuButtons[1].Text", "Decline", null) };
        var ov = new List<TextCommand.Str> { new("MenuButtons[0].Text", "Decline", null), new("MenuButtons[1].Text", "Decline", null) };
        var c = Assert.Single(TextCommand.Changes(master, ov, cleared: true));
        Assert.Equal(new TextCommand.Str("MenuButtons[0].Text", "Decline", "Accept"), c);
    }

    [Fact]
    public void Test7_a_control_character_and_a_line_break_are_printed_safely()
    {
        using var s = new Set(m =>
        {
            var b = m.Books.AddNew("M_Note");
            b.Name = "Note";
            b.Text = "First line\nSecond\u001b[2Jline\r\nThird\u0007line";
        });
        var (code, stdout, stderr) = s.Text(s.Mod, "--type", "BOOK");
        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain('\u001b', stdout);
        Assert.DoesNotContain('\u0007', stdout);
        var l = Lines(stdout);
        var at = l.FindIndex(x => x == "      Text: First line");
        Assert.True(at >= 0, stdout);
        Assert.Equal("        Second\\u001b[2Jline", l[at + 1]);
        Assert.Equal("        Third\\u0007line", l[at + 2]);
    }

    // ---- --lint (0.36.1, TextLint.cs) ----

    static Set Slips() => new(m =>
    {
        m.Books.First().Text = "They took thier maps to the the cove.";
        m.Messages.First().Description = "Beacon On/Off";
        m.Ingestibles.First(x => x.EditorID == "S_Drink").Name = "Clean Watter Bottel";   // no slip the list knows
    });

    [Fact]
    public void Lint_takes_a_rules_file_that_no_output_goes_over()
    {
        using var s = Slips();
        var rules = Path.Combine(s.Dir, "words.txt");
        File.WriteAllLines(rules, ["# our wording", "word: On/Off | say Enable or Disable", "allow: thier"]);
        var (code, stdout, stderr) = s.Text(s.Mod, "--lint", "--lint-rules", rules, "--max", "1");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("\"On/Off\": say Enable or Disable; text: \"Beacon On/Off\"", stdout);
        Assert.DoesNotContain("thier\":", stdout);
        var report = Path.Combine(s.Dir, "report.txt");
        (code, stdout, _) = s.Text(s.Mod, "--lint", "--lint-rules", rules, "--out", report);
        Assert.Equal(0, code);
        Assert.Contains("RESULT: WARNINGS (2 findings in 9 strings)", stdout);
        Assert.Contains("rules-file (1):", File.ReadAllText(report));
        var before = File.ReadAllText(rules);
        foreach (var option in new[] { "--out", "--log" })
        {
            (code, stdout, stderr) = s.Text(s.Mod, "--lint", "--lint-rules", rules, option, rules);
            Assert.True(code == 2, stdout + stderr);
            Assert.Contains("the --lint-rules file", stderr);
        }
        Assert.Equal(before, File.ReadAllText(rules));
        File.WriteAllText(rules, "On/Off\n");
        (code, stdout, _) = s.Text(s.Mod, "--lint", "--lint-rules", rules);
        Assert.Equal(2, code);
        Assert.Contains("RESULT: CANNOT CHECK (words.txt, line 1: this isn't a rule.", stdout);
    }

}
