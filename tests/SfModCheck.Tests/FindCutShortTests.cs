// find never cuts a list or a value without saying so, and --max 0 shows all of it (0.37.1), on made-up plugins whose
// records go past every limit. Each test fails on 0.37.0.
using System.Text.Json.Nodes;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public sealed class CutShortGame : IDisposable
{
    sealed class Box : Sandbox { public string Folder(string name) => Sub(name); public string Root => Dir; }

    /// <summary>The words at the end of a long text show that all of it was printed.</summary>
    public const string End = "the very end";
    public const int Links = 20_050;
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    readonly Box box = new();
    readonly string data, order;
    public string Mod => Path.Combine(data, "CutMod.esm");

    static string Long(int length) => string.Concat(Enumerable.Repeat("words ", length / 6)) + End;

    public CutShortGame()
    {
        data = box.Folder("Data");
        var b = Plugin.New("CutBase.esm", PluginStyle.Full, "test", "made-up base");
        var (red, blue) = (b.Keywords.AddNew("CUT_Red").FormKey, b.Keywords.AddNew("CUT_Blue").FormKey);
        var list = b.FormLists.AddNew("CUT_List");
        for (int i = 0; i < Links; i++) list.Items.Add(red.ToLink<IStarfieldMajorRecordGetter>());
        var message = b.Messages.AddNew("CUT_Message");
        message.Description = "short";
        message.MenuButtons.Add(new MessageButton { Text = Long(400) });
        var few = b.FormLists.AddNew("CUT_Few");
        few.Items.Add(red.ToLink<IStarfieldMajorRecordGetter>());
        // a value with a list of its own, longer than the 20 entries such a list was cut at
        var button = new MessageButton { Text = "many" };
        for (int i = 0; i < 25; i++) button.Conditions.Add(new ConditionFloat { Data = new GetIsIDConditionData(), ComparisonValue = 7000 + i });
        b.Messages.AddNew("CUT_Buttons").MenuButtons.Add(button);
        b.Quests.AddNew("CUT_Quest").Aliases = new() { new QuestReferenceAlias { ID = 0, Name = "two\nlines" } };
        Write(b);
        var mod = Plugin.New("CutMod.esm", PluginStyle.Light, "test", "made-up mod");
        using (var g = new GameData(data))
        {
            var from = g.Open("CutBase.esm");
            var changed = mod.FormLists.GetOrAddAsOverride(from.FormLists.First(l => l.EditorID == "CUT_List"));
            for (int i = 0; i < 250; i++) changed.Items[i] = blue.ToLink<IStarfieldMajorRecordGetter>();
            mod.Messages.GetOrAddAsOverride(from.Messages.First(m => m.EditorID == "CUT_Message")).Description = Long(2500);
            PluginWriter.Write(mod, data, g, NoGap);
        }
        order = Path.Combine(box.Root, "Plugins.txt");
        File.WriteAllLines(order, ["*CutBase.esm", "*CutMod.esm"]);
    }

    void Write(StarfieldMod mod) { using var g = new GameData(data); PluginWriter.Write(mod, data, g, NoGap); }

    public string Names(params string[] names)
    {
        var path = Path.Combine(box.Root, "names.txt");
        File.WriteAllLines(path, names);
        return path;
    }

    public string Find(params string[] args) => Run([.. args, "--data", data, "--plugins", order]);
    public string FindIn(params string[] args) => Run([.. args, "--data", data, "--plugin", Mod]);

    static string Run(string[] args)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit(["find", .. args]);
        Assert.True(code == 0, stdout[..Math.Min(stdout.Length, 2000)] + stderr);
        return stdout.ReplaceLineEndings("\n");
    }

    /// <summary>The one record of a JSON answer.</summary>
    public static JsonNode Only(string json) => Assert.Single(JsonNode.Parse(json)!["matches"]!.AsArray())!;

    public void Dispose() => box.Dispose();
}

public class FindCutShortTests(CutShortGame g) : IClassFixture<CutShortGame>
{
    const string Note = "note: long values are cut short (\"...\"); --max 0 shows them in full\n";
    static int Count(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public void The_fields_say_how_many_entries_are_left_out_and_max_0_shows_them()
    {
        Assert.Contains($"      ... and {CutShortGame.Links - 50} more (--max 0 shows them all)\n", g.Find("CUT_List"));
        var all = g.Find("CUT_List", "--max", "0");
        Assert.Equal(CutShortGame.Links, Count(all, "      - ["));
        Assert.DoesNotContain("--max 0", all);
    }

    [Fact]
    public void The_fields_say_when_a_value_is_cut_and_max_0_shows_it()
    {
        var o = g.Find("CUT_Message");
        Assert.Matches(@"      - \{Text=""words [a-z ]+\.\.\. \(\d+ more characters\)\n", o);
        Assert.Contains("    " + Note, o);
        var all = g.Find("CUT_Message", "--max", "0");
        Assert.Equal(2, Count(all, CutShortGame.End));   // the description and the button
        Assert.DoesNotContain("more characters", all);
        Assert.DoesNotContain("note:", all);
    }

    [Fact]
    public void Json_names_what_it_leaves_out_and_max_0_leaves_out_nothing()
    {
        var list = CutShortGame.Only(g.Find("CUT_List", "--json"));
        Assert.Equal(50, list["entries"]!["Items"]!.AsArray().Count);
        Assert.Equal("""{"values":0,"entriesNotShown":{"Items":20000},"seeAll":"--max 0 shows everything"}""", list["cutShort"]!.ToJsonString());
        list = CutShortGame.Only(g.Find("CUT_List", "--json", "--max", "0"));
        Assert.Equal(CutShortGame.Links, list["entries"]!["Items"]!.AsArray().Count);
        Assert.Null(list["cutShort"]);

        var message = CutShortGame.Only(g.Find("CUT_Message", "--json"));
        Assert.Equal(1, (int)message["cutShort"]!["values"]!);
        message = CutShortGame.Only(g.Find("CUT_Message", "--json", "--max", "0"));
        Assert.Contains(CutShortGame.End, (string)message["entries"]!["MenuButtons"]![0]!);
        Assert.Null(message["cutShort"]);
        // a record that isn't cut has no such key
        Assert.Null(CutShortGame.Only(g.Find("CUT_Few", "--json"))["cutShort"]);
    }

    [Fact]
    public void Full_shows_the_whole_tree_with_max_0()
    {
        var o = g.Find("CUT_List", "--full");
        Assert.Matches(@"\n    \.\.\. and \d+ more lines not shown \(--max 0 shows them all\)\n", o);
        o = g.Find("CUT_List", "--full", "--max", "0");
        Assert.Contains($"[{CutShortGame.Links - 1}]: [", o);
        Assert.DoesNotContain("not shown", o);

        o = g.Find("CUT_Message", "--full");
        Assert.Contains("...\" (", o);
        Assert.Contains("  " + Note, o);
        o = g.Find("CUT_Message", "--full", "--max", "0");
        Assert.Equal(2, Count(o, CutShortGame.End));
        Assert.DoesNotContain("note:", o);
    }

    [Fact]
    public void Full_json_shows_the_whole_tree_with_max_0()
    {
        var list = CutShortGame.Only(g.Find("CUT_List", "--full", "--json"));
        Assert.True((int)list["treeNotShown"]! > 0);
        Assert.Equal("--max 0 shows everything", (string?)list["cutShort"]!["seeAll"]);
        list = CutShortGame.Only(g.Find("CUT_List", "--full", "--json", "--max", "0"));
        Assert.Null(list["treeNotShown"]);
        Assert.Null(list["cutShort"]);
        Assert.Equal(CutShortGame.Links, list["tree"]!["Items"]!.AsArray().Count);
    }

    [Fact]
    public void Versions_shows_every_change_and_value_with_max_0()
    {
        Assert.Contains("         ... and 50 more changes not shown (--max 0 shows them all)\n", g.Find("CUT_List", "--versions"));
        var o = g.Find("CUT_List", "--versions", "--max", "0");
        Assert.Contains("Items[249]: changed", o);
        Assert.DoesNotContain("not shown", o);

        o = g.Find("CUT_Message", "--versions");
        Assert.Contains("    " + Note, o);
        Assert.Matches(@"Description: changed: ""short"" -> ""words [a-z ]+\.\.\. \([\d,]+ more characters\)\n", o);
        // the count is of the whole value: 300 characters are shown of the text and its two quotes
        Assert.Contains($"... ({2500 / 6 * 6 + CutShortGame.End.Length + 2 - 300:N0} more characters)", o);
        o = g.Find("CUT_Message", "--versions", "--max", "0");
        Assert.DoesNotContain("more characters", o);
        Assert.Contains(CutShortGame.End + "\"\n", o);
    }

    [Fact]
    public void Versions_json_names_what_it_leaves_out()
    {
        var list = CutShortGame.Only(g.Find("CUT_List", "--versions", "--json"));
        Assert.Equal(50, (int)list["versions"]![1]!["notShown"]!);
        Assert.NotNull(list["cutShort"]);
        var message = CutShortGame.Only(g.Find("CUT_Message", "--versions", "--json"));
        Assert.Contains("more characters)", (string)message["versions"]![1]!["changes"]![0]!["after"]!);
        Assert.Equal(2, (int)message["cutShort"]!["values"]!);   // the button in the fields, the description in the change
        message = CutShortGame.Only(g.Find("CUT_Message", "--versions", "--json", "--max", "0"));
        Assert.EndsWith(CutShortGame.End + "\"", (string)message["versions"]![1]!["changes"]![0]!["after"]!);
        Assert.Null(message["cutShort"]);
    }

    [Fact]
    public void A_filter_shows_every_value_with_max_0()
    {
        var o = g.Find("--type", "FLST", "--where", "Items = CUT_Red", "--where", "EditorID = CUT_List");
        Assert.Contains($"; ... ({CutShortGame.Links} in all)", o);
        Assert.Contains("\n" + Note, o);
        o = g.Find("--type", "FLST", "--where", "Items = CUT_Red", "--where", "EditorID = CUT_List", "--max", "0");
        Assert.Equal(CutShortGame.Links - 250, Count(o, "CUT_Red [") );
        Assert.DoesNotContain("in all", o);
        // --fields lists every record without --max, and still cuts what it prints until --max 0 is given
        Assert.Contains("\n" + Note, g.Find("--type", "FLST", "--fields", "Items"));
        Assert.DoesNotContain("note:", g.Find("--type", "FLST", "--fields", "Items", "--max", "0"));

        o = g.Find("--type", "MESG", "--where", "Description ~ words", "--json");
        Assert.Equal("""{"values":1,"seeAll":"--max 0 shows everything"}""", JsonNode.Parse(o)!["cutShort"]!.ToJsonString());
        o = g.Find("--type", "MESG", "--where", "Description ~ words", "--json", "--max", "0");
        Assert.Null(JsonNode.Parse(o)!["cutShort"]);
        Assert.EndsWith(CutShortGame.End + "\"", (string)CutShortGame.Only(o)["fields"]!["Description"]!);
    }

    [Fact]
    public void A_table_keeps_every_entry_of_a_list_inside_a_value()
    {
        var o = g.Find("--type", "MESG", "--editorid-match", "Buttons", "--fields", "MenuButtons", "--tsv");
        Assert.All(Enumerable.Range(7000, 25), n => Assert.Contains($"ComparisonValue={n}", o));
        Assert.Contains("CUT_Buttons", g.Find("--type", "MESG", "--where", "MenuButtons ~ ComparisonValue=7024"));
    }

    [Fact]
    public void Lists_of_records_say_how_to_see_the_rest()
    {
        // --from doesn't go with --max, so it says to look the record up alone
        Assert.Contains($"... and {CutShortGame.Links - 50} more (looking the record up alone with --max 0 shows them all)", g.Find("--from", g.Names("CUT_List", "CUT_Few")));
        // a plugin's listing: a limit on the records leaves the limits of each record, and 0 lifts them too
        Assert.Contains($"... and {CutShortGame.Links - 50} more (--max 0 shows them all)", g.FindIn("--max", "5"));
        Assert.DoesNotContain("--max 0", g.FindIn("--max", "0"));
        Assert.Contains("not shown (--max 0 shows them all)", g.Find("--editorid-match", "^CUT_List$", "--full"));
        Assert.DoesNotContain("not shown", g.Find("--editorid-match", "^CUT_List$", "--full", "--max", "0"));
    }

    [Fact]
    public void Other_views_of_one_record_take_max_0()
    {
        var o = g.Find("CUT_List", "--layout");
        Assert.Matches(@"\.\.\. and [\d,]+ more subrecords \(--max 0 shows them all\)", o);
        Assert.DoesNotContain("more subrecords", g.Find("CUT_List", "--layout", "--max", "0"));
        var layout = CutShortGame.Only(g.Find("CUT_List", "--layout", "--json"));
        Assert.True((int)layout["layout"]!["notShown"]! > 0);
        Assert.NotNull(layout["cutShort"]);
        layout = CutShortGame.Only(g.Find("CUT_List", "--layout", "--json", "--max", "0"));
        Assert.Null(layout["layout"]!["notShown"]);
        Assert.Null(layout["cutShort"]);
    }

    [Fact]
    public void Layout_keeps_its_previews_short_with_max_0_and_the_help_says_so()
    {
        Assert.Matches(@"DESC\s+2\d\d\d  ""words [a-z ]{42}\.\.\.""\n", g.Find("CUT_Message", "--layout", "--max", "0"));
        Assert.Contains(CutShortGame.End, g.Find("CUT_Message", "--full", "--max", "0"));
        Assert.Contains("lists every subrecord, but its values stay short previews", ExeTests.RunSplit(["find", "--help"]).Item2);
    }

    /// <summary>Code review round 10: help and docs said that --max 0 cuts nothing.</summary>
    [Fact]
    public void What_stays_short_with_max_0_is_in_the_help()
    {
        Assert.Contains("Conditions=(25 entries)", g.Find("CUT_Buttons", "--max", "0"));
        Assert.Contains("== 7024", g.Find("CUT_Buttons", "--full", "--max", "0"));
        var find = ExeTests.RunSplit(["find", "--help"]).Item2;
        Assert.Contains("without --full, bytes and a list inside another value show only their number", find);
        var stage = new QuestStage { LogEntries = { new QuestLogEntry { Conditions = { new ConditionFloat { Data = new GetIsIDConditionData() } } } } };
        Assert.Contains("Conditions=[Mutagen.Bethesda.Starfield.ConditionFloat", Conflict.TriageDetail.Show(stage));
        Assert.Contains("name when it is more than three levels deep in another value", find);
        Assert.Contains("as a condition, shows only as its type's name when it is more than three levels deep", ExeTests.RunSplit(["diff", "--help"]).Item2);
    }

    /// <summary>The lists of records have counts of their own and no cutShort, as AGENTS.md says (code review round 10).</summary>
    [Fact]
    public void A_list_of_records_says_how_many_it_leaves_out()
    {
        var m = CutShortGame.Only(g.Find("CUT_Red", "--refs", "--max", "1", "--json"));
        Assert.Equal(2, (int)m["refs"]!["total"]!);
        Assert.Equal(1, (int)m["refs"]!["listed"]!);
        Assert.Null(m["cutShort"]);
    }

    [Fact]
    public void A_number_above_0_still_needs_a_list()
    {
        var (code, _, stderr) = ExeTests.RunSplit(["find", "CUT_List", "--max", "5", "--plugin", g.Mod]);
        Assert.Equal(2, code);
        Assert.Contains("For one record, --max 0 lifts the limits on its lists and values.", stderr);
    }

    /// <summary>A text cut in the middle of a letter that takes two characters keeps neither half.</summary>
    [Fact]
    public void A_cut_text_counts_what_is_left()
    {
        var cut = new CutShort();
        Assert.Equal("abc", cut.Text("abc", 3));
        Assert.Equal("ab... (1 more character)", cut.Text("abc", 2));
        Assert.Equal("\"ab...\" (2 more characters)", cut.Quoted("abcd", 2));
        Assert.Equal("a... (2 more characters)", cut.Text("a\U0001F680", 2));
        Assert.Equal(3, cut.Values);
        Assert.Equal("\"abcd\"", new CutShort(all: true).Quoted("abcd", 2));
    }

    /// <summary>A text inside a nested value can't start a line of its own.</summary>
    [Fact]
    public void Where_prints_a_nested_text_on_one_line()
    {
        var o = g.Find("--type", "QUST", "--where", "Aliases exists");
        Assert.Contains("Name=two\\nlines", o);
        Assert.DoesNotContain("two\nlines", o);
    }

    /// <summary>--where compares every byte of a value, not only the 64 that are shown.</summary>
    [Fact]
    public void A_filter_sees_the_bytes_past_the_part_shown()
    {
        var bytes = new byte[200];
        bytes[150] = 0xDE; bytes[151] = 0xAD;
        Assert.True(FindWhere.Contains(new Noggog.MemorySlice<byte>(bytes), "de ad", _ => null));
        Assert.False(FindWhere.Contains(new Noggog.MemorySlice<byte>(bytes), "be ef", _ => null));
    }

    [Fact]
    public void Bytes_are_whole_with_max_0()
    {
        var bytes = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();
        var cut = new CutShort();
        Assert.EndsWith(" 3F ...", FindTree.LeafText(bytes, null, out _, cut));
        Assert.Equal(1, cut.Values);
        Assert.EndsWith(" 62 63", FindTree.LeafText(bytes, null, out _, new(all: true)));
    }
}
