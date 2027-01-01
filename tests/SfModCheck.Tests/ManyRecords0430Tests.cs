// `edit --set "<field>*=<number>"`, `--import-table` and `--remove-chosen`, and `find --export` (0.43.0). Made-up plugins only.
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

static class ManyRecords
{
    /// <summary>Four keywords, three misc items (M_Two is compressed), a form list that names M_Three, two globals and an override of the base game's misc item.</summary>
    public static Game Mod(Action<Builder>? also = null)
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            void Misc(string name, string? shown, int value, float weight, bool packed)
            {
                var m = b.Mod.MiscItems.AddNew(name);
                (m.Name, m.Value, m.Weight, m.IsCompressed) = (shown, value, weight, packed);
                m.Keywords = [Keyword("000801:Mod.esm")];
            }
            Misc("M_One", "One", 5, 1.5f, false);
            Misc("M_Two", "Café – 2", 10, 0.1f, true);
            Misc("M_Three", null, 7, 0.0009765625f, false);
            var list = b.Mod.FormLists.AddNew("M_List");
            list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(b.Mod.MiscItems.Single(m => m.EditorID == "M_Three").FormKey));
            foreach (var name in new[] { "M_Old1", "M_Old2" }) b.Mod.Globals.Add(new Global(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = name, Data = 1 });
            b.Top<MiscItem>("B_Misc").Value = 6;
            also?.Invoke(b);
        });
        return game;
    }

    public static string Ok(Game game, params string[] args) => EditListFixTests.Ok(game, args);

    /// <summary>A run that is refused writes nothing and names the reason.</summary>
    public static void No(Game game, string reason, params string[] args)
    {
        var (code, stdout, stderr) = EditListFixTests.Edit(game, args);
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED"), stdout + stderr);
        Assert.True(stderr.Contains(reason), $"no \"{reason}\" in: {stderr}");
        Assert.False(File.Exists(New(game)));
    }

    public static T Read<T>(Game game, string record, Func<IMiscItemGetter, T> what)
    {
        using var g = new GameData(game.Data);
        g.Open("Base.esm");
        using var mod = g.OpenPlugin(New(game));
        return what(mod.MiscItems.Single(m => m.EditorID == record));
    }

    /// <summary>The table that `find --export` writes for the plugin.</summary>
    public static string Table(Game game, string fields, string type = "MISC")
    {
        var path = Path.Combine(game.Dir, "table.tsv");
        File.Delete(path);
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--type", type, "--fields", fields, "--export", path);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("RESULT: FOUND", stdout);
        return path;
    }
}

public class ValueMath0430Tests
{
    [Theory]
    [InlineData("Weight*=3", 0.3f)]   // from 0.1, and not 0.3000000045
    [InlineData("Weight/=4", 0.025f)]
    [InlineData("Weight+=1", 1.1f)]
    [InlineData("Weight-=1", -0.9f)]
    [InlineData("Weight*=1e38", 1e37f)]   // too big for a decimal
    [InlineData("Weight*=1e-20", 1e-21f)]
    [InlineData("Weight*=3e-28", 3e-29f)]   // and too small
    [InlineData("Weight*=25 --round nearest", 3f)]   // 2.5
    [InlineData("Weight*=25 --round down", 2f)]
    [InlineData("Weight*=21 --round up", 3f)]
    [InlineData("Weight*=1e38 --max 5", 5f)]
    [InlineData("Weight*=3 --min 0.5", 0.5f)]
    [InlineData("Weight*=1e32 --min 2e31", 2e31f)]
    [InlineData("Weight*=3 --max 0.2", 0.2f)]
    [InlineData("Weight*=3 --max 1e38", 0.3f)]
    public void The_new_value_is_worked_out_from_the_old_one(string set, float weight)
    {
        using var game = ManyRecords.Mod();
        ManyRecords.Ok(game, ["--type", "MISC", "--where", "EditorID = M_Two", "--set", .. set.Split(' ')]);
        Assert.Equal((weight, 10), ManyRecords.Read(game, "M_Two", m => (m.Weight, m.Value)));
    }

    [Fact]
    public void Each_record_gets_its_own_result_and_the_report_has_it()
    {
        using var game = ManyRecords.Mod();
        var said = ManyRecords.Ok(game, "--type", "MISC", "--where", "EditorID ~ M_", "--set", "Value*=1.5", "--round", "nearest", "--set", "Weight*=2");
        Assert.Contains("MISC M_One [000804:Mod.esm]: Value: 5 -> 8", said);
        Assert.Contains("MISC M_Three [000806:Mod.esm]: Value: 7 -> 11", said);
        Assert.Equal([(8, 3f), (15, 0.2f), (11, 0.001953125f)], new[] { "M_One", "M_Two", "M_Three" }.Select(n => ManyRecords.Read(game, n, m => (m.Value, m.Weight))));
    }

    [Fact]
    public void A_share_can_be_worked_out_too()
    {
        Assert.Contains("\"=0.3\" means 30%", EditCommand.Usage);
        using var game = ManyRecords.Mod(b => b.Mod.LeveledItems.AddNew("M_Loot").Entries = [new LeveledItemEntry { Reference = new FormLink<IItemGetter>(FormKey.Factory("000804:Mod.esm")), Count = 1, ChanceNone = new Percent(0.5) }]);
        ManyRecords.No(game, "50% + 60 is 110%, which is too large for it.", "--type", "LVLI", "--set", "Entries[0].ChanceNone+=60");
        ManyRecords.No(game, "It holds 0% to 100%. Keep the result in that range with --min or --max", "--type", "LVLI", "--set", "Entries[0].ChanceNone+=60");
        var said = ManyRecords.Ok(game, "--type", "LVLI", "--set", "Entries[0].ChanceNone*=0.672");
        Assert.Contains("Entries[0].ChanceNone: 50% -> 34%", said);   // 33.6
        Assert.Contains("NOTE: LVLI's Entries[0].ChanceNone is stored in steps, and where a result is between two of them the record gets the nearest one.", said);
    }

    /// <summary>Whole numbers: --min and --max may be written as 7.0 or 1e3.</summary>
    [Theory]
    [InlineData("Value*=3 --max 12.0", 12)]
    [InlineData("Value*=3 --min 1e3", 1000)]
    [InlineData("Value*=1e300 --max 1e3", 1000)]   // too big for a decimal
    [InlineData("Value*=2.0", 10)]
    public void The_lowest_and_the_highest_are_the_numbers_they_say(string set, int value)
    {
        using var game = ManyRecords.Mod();
        ManyRecords.Ok(game, ["--type", "MISC", "--where", "EditorID = M_One", "--set", .. set.Split(' ')]);
        Assert.Equal(value, ManyRecords.Read(game, "M_One", m => m.Value));
    }

    [Theory]
    [InlineData("Value*=1e300", "is 5E+300, which is too large for it.")]
    [InlineData("Value*=-1e300", "is -5E+300, which is too small for it.")]
    [InlineData("Value*=-1e12", "is -5000000000000, which is too small for it.")]
    public void A_result_out_of_range_isnt_one_to_round(string set, string reason)
    {
        using var game = ManyRecords.Mod();
        string[] args = ["--type", "MISC", "--where", "EditorID = M_One", "--set", set];
        ManyRecords.No(game, reason, args);
        Assert.DoesNotContain("--round", EditListFixTests.Edit(game, args).Stderr);
    }

    /// <summary>A fraction too small for a decimal is still one.</summary>
    [Fact]
    public void A_tiny_result_is_no_whole_number()
    {
        using var game = ManyRecords.Mod();
        ManyRecords.No(game, "5 * 1e-40 is 5E-40, and it holds whole numbers.", "--type", "MISC", "--where", "EditorID = M_One", "--set", "Value*=1e-40");
    }

    [Theory]
    [InlineData("*=-0.001", "nearest")]
    [InlineData("*=-1e-20", "up")]   // worked out as a double
    public void Nothing_is_never_shown_as_minus_0(string sign, string round)
    {
        using var game = ManyRecords.Mod(b => b.Mod.LeveledItems.AddNew("M_Loot").Entries = [new LeveledItemEntry { Reference = new FormLink<IItemGetter>(FormKey.Factory("000804:Mod.esm")), Count = 1, ChanceNone = new Percent(0.5) }]);
        Assert.Contains("Entries[0].ChanceNone: 50% -> 0%", ManyRecords.Ok(game, "--type", "LVLI", "--set", "Entries[0].ChanceNone" + sign, "--round", round));
    }

    /// <summary>The record's flags have options of their own, whatever sign stands before the =.</summary>
    [Theory]
    [InlineData("MajorRecordFlagsRaw*=2")]
    [InlineData("majorrecordflagsraw+=1")]
    public void The_records_flags_are_no_number_to_work_with(string set)
    {
        using var game = ManyRecords.Mod();
        ManyRecords.No(game, "Use --add-to \"MajorRecordFlagsRaw=<flag>\" or --remove-from \"MajorRecordFlagsRaw=<flag>\", which change one flag each.", "--type", "MISC", "--set", set);
    }

    [Fact]
    public void A_record_without_the_field_is_left_out_and_counted()
    {
        using var game = ManyRecords.Mod(b => b.Mod.MiscItems.First().Destructible = new() { Data = new() { Health = 100 } });
        var said = ManyRecords.Ok(game, "--type", "MISC", "--set", "Destructible.Data.Health/=3", "--round", "down");
        Assert.Contains("Destructible.Data.Health: 100 -> 33", said);
        Assert.Contains("NOTE: 3 of the 4 MISC records chosen don't have Destructible.Data.Health, so they were left as they are.", said);
        Assert.DoesNotContain("already so", said);
        using var plain = ManyRecords.Mod();
        ManyRecords.No(plain, "none of the 4 MISC records chosen would change: --set Destructible.Data.Health would change nothing", "--type", "MISC", "--set", "Destructible.Data.Health/=3");
    }

    [Fact]
    public void As_overrides_works_it_out_once()
    {
        using var game = ManyRecords.Mod();
        ManyRecords.Ok(game, "--type", "MISC", "--where", "EditorID = M_One", "--set", "Value*=3", "--max", "12", "--as-overrides");
        using var g = new GameData(game.Data);
        g.Open("Base.esm");
        g.Open("Mod.esm");
        using var mod = g.OpenPlugin(New(game));
        Assert.Equal(12, mod.MiscItems.Single().Value);
    }

    [Theory]
    [InlineData("Value*=1.5", "MISC M_One [000804:Mod.esm]: --set can't change Value: 5 * 1.5 is 7.5, and it holds whole numbers.", "Add --round nearest, --round down or --round up after that --set.")]
    [InlineData("Value*=1.5 --round up --max 7.5", "5 * 1.5 with --round up is 7.5, and it holds whole numbers", "Give --min and --max a whole number.")]
    [InlineData("Value*=1000000000", "5 * 1000000000 is 5000000000, which is too large for it.", "It holds numbers from -2147483648 to 2147483647. Keep the result in that range with --min or --max after that --set")]
    [InlineData("Value/=0", "--set \"Value/=0\" would divide by 0.", "Give another number.")]
    [InlineData("Value*=two", "--set \"Value*=two\" needs a number after the =.", "for example --set \"Value*=1.5\"")]
    [InlineData("Value*=2 --min 9 --max 3", "--min 9 is higher than --max 3.", "Give the lower number to --min.")]
    [InlineData("IsDeleted*=2", "MISC's IsDeleted is a true/false value and no number.", "Give the new value itself: --set \"IsDeleted=<value>\".")]
    [InlineData("Name*=2", "MISC's Name is text and no number.", "Give the new value itself: --set \"Name=<value>\".")]
    [InlineData("PickupSound*=2", "MISC's PickupSound is a group of fields and no number.", "Name the part that holds the number.")]
    [InlineData("Keywords*=2", "MISC's Keywords is a list, and --set changes one value.", "Name one row and the part of it that changes, for example Keywords[0].")]
    [InlineData("Keywords[0]*=2", "MISC's Keywords[0] is a link and no number.", "Give the new value itself: --set \"Keywords[0]=<value>\".")]
    [InlineData("Nope*=2", "MISC has no field \"Nope\"", "find <record> --full")]
    public void What_has_no_right_result_is_refused(string set, string reason, string fix)
    {
        using var game = ManyRecords.Mod();
        ManyRecords.No(game, reason, ["--type", "MISC", "--set", .. set.Split(' ')]);
        ManyRecords.No(game, fix, ["--type", "MISC", "--set", .. set.Split(' ')]);
    }

    /// <summary>Two rows fit, so the record isn't one without the field.</summary>
    [Fact]
    public void A_row_that_two_rows_fit_is_refused()
    {
        using var game = ManyRecords.Mod(b => b.Mod.LeveledItems.AddNew("M_Loot").Entries = [new() { Level = 1, Count = 2 }, new() { Level = 1, Count = 3 }]);
        ManyRecords.No(game, "2 rows of Entries have Level = 1", "--type", "LVLI", "--set", "Entries[Level=1].Count*=2");
    }

    [Fact]
    public void Nothing_is_worked_out_from_a_value_that_is_no_number()
    {
        using var game = ManyRecords.Mod(b => b.Mod.MiscItems.AddNew("M_Odd").Weight = float.NaN);
        ManyRecords.No(game, "it holds NaN, which nothing can be worked out from", "--type", "MISC", "--where", "EditorID = M_Odd", "--set", "Weight*=2");
    }

    [Fact]
    public void A_text_of_a_setting_and_a_part_of_a_condition_are_refused()
    {
        using var game = ManyRecords.Mod(b =>
        {
            b.Mod.GameSettings.Add(new GameSettingString(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "sM_Text", Data = "12" });
            b.Mod.GameSettings.Add(new GameSettingFloat(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "fM_Number", Data = 12 });
        });
        ManyRecords.No(game, "GMST sM_Text [00080A:Mod.esm]: --set can't change Data: it holds \"12\" there, which is no number.", "--type", "GMST", "--set", "Data*=2");
        ManyRecords.No(game, "is a part of a condition, where a value can't be worked out from the old one yet.", "--type", "INFO", "--set", "Conditions[0].Value*=2");
        ManyRecords.No(game, "is in a block of packed data, where a value can't be worked out from the old one yet.", "--type", "LMSW", "--set", "REFL.Entries[0].Index*=2");
        Assert.Contains("Data: 12 -> 24", ManyRecords.Ok(game, "--type", "GMST", "--where", "EditorID ~ fM_", "--set", "Data*=2"));
    }
}

public class TableImport0430Tests
{
    const string Head = "FormKey\tEditorID\tName\tType\tWinner\tValue\tWeight\n";
    const string One = "000804:Mod.esm\tM_One\tOne\tMISC\tMod.esm\t", Two = "000805:Mod.esm\tM_Two\tCafé – 2\tMISC\tMod.esm\t";

    static string Write(Game game, string text, Encoding? how = null)
    {
        var path = Path.Combine(game.Dir, "mine.tsv");
        File.WriteAllText(path, text, how ?? new UTF8Encoding(false));
        return path;
    }

    static string[] With(string table, params string[] more) => ["--type", "MISC", "--import-table", table, .. more];

    [Fact]
    public void The_table_of_find_changes_nothing_when_it_comes_back()
    {
        using var game = ManyRecords.Mod();
        ManyRecords.No(game, "has nothing to change: every value in it is the one that Mod.esm holds.", With(ManyRecords.Table(game, "Name,Value,Weight,Keywords,FLAG,MajorRecordFlagsRaw,IsDeleted,ObjectBounds,TitleString")));
    }

    [Theory]
    [InlineData("tabs")]
    [InlineData("unicode")]
    [InlineData("commas")]
    [InlineData("semicolons")]
    public void A_changed_cell_changes_its_record_and_no_other(string how)
    {
        using var game = ManyRecords.Mod();
        var text = File.ReadAllText(ManyRecords.Table(game, "Value,Weight,Keywords")).Replace("MISC\tMod.esm\t5\t1.5", "MISC\tMod.esm\t55\t1.5").Replace("MISC\tMod.esm\t10\t0.1", "MISC\tMod.esm\t10\t0.25");
        if (how is "commas" or "semicolons") text = text.Replace('\t', how == "commas" ? ',' : ';').Replace("Café – 2", "\"Café – 2\"");
        var said = ManyRecords.Ok(game, With(Write(game, text, how == "unicode" ? Encoding.Unicode : null)));
        Assert.Contains("changed MISC M_One [000804:Mod.esm]: Value: 5 -> 55", said);
        Assert.Contains("changed MISC M_Two [000805:Mod.esm]: Weight: 0.1 -> 0.25", said);
        Assert.Contains("already so: 2 of the records chosen", said);
        Assert.Contains("2 records changed", said);
        Assert.Equal([(55, 1.5f), (10, 0.25f), (7, 0.0009765625f)], new[] { "M_One", "M_Two", "M_Three" }.Select(n => ManyRecords.Read(game, n, m => (m.Value, m.Weight))));
    }

    [Fact]
    public void A_link_a_text_and_a_formula_go_in_as_they_are_meant()
    {
        using var game = ManyRecords.Mod(b => b.Mod.Books.AddNew("M_Book").Text = "=Line 1\r\n\tLine \"2\"");
        var table = ManyRecords.Table(game, "Text", "BOOK");
        ManyRecords.No(game, "nothing to change", "--type", "BOOK", "--import-table", table);
        var text = File.ReadAllText(table);
        Assert.Contains("\"'=Line 1\r\n\tLine \"\"2\"\"\"", text);   // as a spreadsheet writes it
        ManyRecords.No(game, "nothing to change", "--type", "BOOK", "--import-table", Write(game, text.Replace("1\r\n", "1\n").Replace("'=", "=")));   // and as another one saves it
        ManyRecords.Ok(game, "--type", "BOOK", "--import-table", Write(game, text.Replace("Line 1\r\n", "Line 3\n")));
        Assert.Equal("=Line 3\r\n\tLine \"2\"", TextOf(game));
    }

    static string? TextOf(Game game, string? path = null)
    {
        using var g = new GameData(game.Data);
        g.Open("Base.esm");
        using var mod = g.OpenPlugin(path ?? New(game));
        return mod.Books.Single().Text.String;
    }

    /// <summary>Paths have \n and \t in them that are no line break and no tab.</summary>
    [Fact]
    public void A_backslash_in_a_cell_is_one()
    {
        using var game = ManyRecords.Mod(b => b.Mod.Books.AddNew("M_Book").Text = @"Data\textures\new.dds");
        var text = File.ReadAllText(ManyRecords.Table(game, "Text", "BOOK"));
        Assert.Contains(@"Data\textures\new.dds", text);
        ManyRecords.Ok(game, "--type", "BOOK", "--import-table", Write(game, text.Replace(@"\new.dds", @"\night\red.dds")));
        Assert.Equal(@"Data\textures\night\red.dds", TextOf(game));
    }

    /// <summary>The table of --tsv has the line breaks of a text as \n. Unchanged it is no change, and a changed cell can't be told from a text with a backslash.</summary>
    [Fact]
    public void A_changed_cell_with_the_line_breaks_of_tsv_is_refused()
    {
        using var game = ManyRecords.Mod(b => b.Mod.Books.AddNew("M_Book").Text = "One\r\nTwo in C:\\temp");
        var (code, table, stderr) = ExeTests.RunSplit("find", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--type", "BOOK", "--fields", "Text", "--tsv");
        Assert.True(code == 0, stderr);
        Assert.Contains(@"One\r\nTwo in C:\temp", table);
        ManyRecords.No(game, "has nothing to change", "--type", "BOOK", "--import-table", Write(game, table));
        ManyRecords.No(game, @"has \r, and the record's text has line breaks, tabs or other signs that `find --tsv` writes that way", "--type", "BOOK", "--import-table", Write(game, table.Replace("One", "1")));
        ManyRecords.No(game, "Write the table with `find --export`", "--type", "BOOK", "--import-table", Write(game, table.Replace("One", "1")));
        ManyRecords.Ok(game, "--type", "BOOK", "--import-table", Write(game, $"FormKey\tText\n{FormIdOf(game)}\t\"1\r\nTwo in C:\\temp\""));
        Assert.Equal("1\r\nTwo in C:\\temp", TextOf(game));
        File.Delete(New(game));
        ManyRecords.No(game, @"has \t, and", "--type", "BOOK", "--import-table", Write(game, $"FormKey\tText\n{FormIdOf(game)}\tOne line in C:\\temp"));   // a tab, or the path?
    }

    /// <summary>A spreadsheet can leave out the ' that `find` puts before a text like a formula. It is no part of the text.</summary>
    [Theory]
    [InlineData("'-", "'=2 for 1")]
    [InlineData("-", "=2 for 1")]
    public void The_sign_before_a_formula_is_no_part_of_the_text(string name, string text)
    {
        using var game = ManyRecords.Mod(b => (b.Mod.Books.AddNew("M_Book").Name, b.Mod.Books.Single().Text) = ("-", "=2 for 1"));
        var head = $"FormKey\tName\tText\n{FormIdOf(game)}\t";
        Assert.Contains("\t'-\tBOOK\tMod.esm\t'=2 for 1", File.ReadAllText(ManyRecords.Table(game, "Text", "BOOK")));
        ManyRecords.No(game, "has nothing to change", "--type", "BOOK", "--import-table", Write(game, head + $"{name}\t{text}"));
        ManyRecords.No(game, "'s is \"-\".", "--type", "BOOK", "--import-table", Write(game, head + $"+\t{text}"));
        ManyRecords.No(game, "and the record has \"=2 for 1\".", "--type", "BOOK", "--import-table", Write(game, head + $"{name}\t"));
        ManyRecords.Ok(game, "--type", "BOOK", "--import-table", Write(game, head + $"{name}\t{text.Replace('2', '3')}"));
        Assert.Equal("=3 for 1", TextOf(game));
    }

    /// <summary>A text may look like a link, the ' may be its own, and a ? in place of a letter that every program has is one.</summary>
    [Theory]
    [InlineData("Ask Mod_K2 [000803:Mod.esm]", "Ask Mod_K2 [000803:Mod.esm]")]
    [InlineData("'=x", "'=x", "'=y")]
    [InlineData("Ol?", "Ol?")]
    public void A_text_is_taken_as_a_text(string cell, string text, string old = "Old")
    {
        using var game = ManyRecords.Mod(b => b.Mod.Books.AddNew("M_Book").Text = old);
        ManyRecords.Ok(game, "--type", "BOOK", "--import-table", Write(game, $"FormKey\tText\n{FormIdOf(game)}\t{cell}"));
        Assert.Equal(text, TextOf(game));
    }

    [Fact]
    public void A_link_changes_by_its_name_and_number()
    {
        using var game = ManyRecords.Mod(b =>
        {
            foreach (var n in new[] { "M_Say", "M_Other" }) b.Mod.Messages.AddNew(n);
            b.Mod.MiscItems.First().FeaturedItemMessage.SetTo(b.Mod.Messages.First());
            b.Mod.ConditionRecords.AddNew("M_Cond");
        });
        ManyRecords.No(game, "has nothing to change", With(Write(game, "FormKey\tFeaturedItemMessage\n000804:Mod.esm\t[00080A:Mod.esm]")));
        ManyRecords.Ok(game, With(Write(game, File.ReadAllText(ManyRecords.Table(game, "FeaturedItemMessage")).Replace("M_Say [00080A", "M_Other [00080B"))));
        Assert.Equal(0x80Bu, ManyRecords.Read(game, "M_One", m => m.FeaturedItemMessage.FormKey.ID));
        File.Delete(New(game));
        ManyRecords.Ok(game, With(Write(game, "FormKey\tFeaturedItemMessage\n000805:Mod.esm\tM_Other [00080B:Mod.esm]")));   // one that had no link
        Assert.Equal(0x80Bu, ManyRecords.Read(game, "M_Two", m => m.FeaturedItemMessage.FormKey.ID));
        File.Delete(New(game));
        ManyRecords.Ok(game, With(Write(game, "FormKey\tPickupSound.Condition\n000805:Mod.esm\tM_Cond [00080C:Mod.esm]")));   // nor the group that it is in
        Assert.Equal(0x80Cu, ManyRecords.Read(game, "M_Two", m => m.PickupSound!.Condition.FormKey.ID));
    }

    /// <summary>A share has the digits that `edit` shows, in the table of --tsv too.</summary>
    [Fact]
    public void A_share_keeps_its_digits_in_a_table()
    {
        using var game = ManyRecords.Mod(b => b.Mod.EffectShaders.AddNew("M_Shader").EdgeEffectFullAlphaRatio = new Percent(0.246094));
        var table = ManyRecords.Table(game, "EdgeEffectFullAlphaRatio", "EFSH");
        var text = File.ReadAllText(table);
        Assert.Contains("\t24.6094%", text);
        Assert.Contains("\t0%", File.ReadAllText(ManyRecords.Table(game, "EdgeEffectPersistentAlphaRatio", "EFSH")));   // none is a share too
        Assert.Contains("\t24.6094%", ExeTests.RunSplit("find", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--type", "EFSH", "--fields", "EdgeEffectFullAlphaRatio", "--tsv").Item2);
        foreach (var same in new[] { "24.6094%", "24.61%" })   // and as Excel writes it
            ManyRecords.No(game, "has nothing to change", "--type", "EFSH", "--import-table", Write(game, text.Replace("24.6094%", same)));
        foreach (var other in new[] { "25%", "24.62%", "12.50%" })
        {
            Assert.Contains($"24.6094% -> {other.Replace("0%", "%")}", ManyRecords.Ok(game, "--type", "EFSH", "--import-table", Write(game, text.Replace("24.6094%", other))));
            File.Delete(New(game));
        }
    }

    /// <summary>A spreadsheet rounds a half up.</summary>
    [Fact]
    public void A_share_that_a_spreadsheet_rounded_is_no_change()
    {
        using var game = ManyRecords.Mod(b => b.Mod.EffectShaders.AddNew("M_Shader").EdgeEffectFullAlphaRatio = new Percent(0.03125));
        var text = File.ReadAllText(ManyRecords.Table(game, "EdgeEffectFullAlphaRatio", "EFSH"));
        ManyRecords.No(game, "has nothing to change", "--type", "EFSH", "--import-table", Write(game, text.Replace("\t3.125%", "\t3.13%")));
        ManyRecords.Ok(game, "--type", "EFSH", "--import-table", Write(game, text.Replace("\t3.125%", "\t3.12%")));
    }

    /// <summary>A number that is too large is refused with its line, and doesn't count as the record's with fewer digits.</summary>
    [Fact]
    public void A_number_too_large_for_its_field_is_refused_with_its_line()
    {
        using var game = ManyRecords.Mod(b => b.Mod.EffectShaders.AddNew("M_Shader").EdgeEffectFullAlphaRatio = new Percent(0.03125));
        var text = File.ReadAllText(ManyRecords.Table(game, "EdgeEffectFullAlphaRatio", "EFSH"));
        ManyRecords.No(game, "Line 2 of ", "--type", "EFSH", "--import-table", Write(game, text.Replace("\t3.125%", "\t99999999999999999999999999999999.00%")));
        ManyRecords.No(game, "Line 2 of ", With(Write(game, "FormKey\tWeight\n000806:Mod.esm\t123456E400")));
    }

    /// <summary>A number that a spreadsheet shows in full is what somebody typed.</summary>
    [Theory]
    [InlineData("0.33333334", "0.333333", true)]
    [InlineData("0.0009765625", "0.000976563", false)]
    [InlineData("0.0009765625", "9.76563e-4", false)]
    [InlineData("1E-10", "1.00000e-10", false)]
    [InlineData("1234567", "1.23457E+06", true)]
    // Excel shows a number with an exponent with three digits
    [InlineData("1.1920929E-07", "1.19E-07", false)]
    [InlineData("-1.1920929E-07", "-1.19E-07", false)]
    [InlineData("1.5625E-05", "1.56E-05", false)]
    [InlineData("9.9999E-08", "1.00E-07", false)]
    [InlineData("1.2345679E+16", "1.23E+16", false)]
    [InlineData("1.1920929E-07", "1.20E-07", true)]
    [InlineData("1.1920929E-07", "1.19E-06", true)]
    [InlineData("1.1920929E-07", "1.2E-07", true)]
    [InlineData("1.1920929E-07", "-1.19E-07", true)]
    public void A_shorter_number_is_a_change_when_a_spreadsheet_shows_the_old_one_in_full(string held, string cell, bool changes)
    {
        using var game = ManyRecords.Mod(b => b.Mod.MiscItems.AddNew("M_Num").Weight = float.Parse(held, System.Globalization.CultureInfo.InvariantCulture));
        string[] args = ["--type", "MISC", "--import-table", Write(game, $"FormKey\tEditorID\tWeight\n00080A:Mod.esm\tM_Num\t{cell}")];
        if (changes) Assert.Contains("1 record changed", ManyRecords.Ok(game, args));
        else ManyRecords.No(game, "has nothing to change", args);
    }

    [Theory]
    [InlineData("5.0", null)]
    [InlineData("1e1", 10)]
    [InlineData("6.0", 6)]
    public void A_whole_number_may_have_a_point(string cell, int? value)
    {
        using var game = ManyRecords.Mod();
        var args = With(Write(game, $"FormKey\tValue\n000804:Mod.esm\t{cell}"));
        if (value == null) ManyRecords.No(game, "has nothing to change", args);
        else
        {
            ManyRecords.Ok(game, args);
            Assert.Equal(value, ManyRecords.Read(game, "M_One", m => m.Value));
        }
    }

    [Theory]
    [InlineData("1E+99999999999", "Weight")]
    [InlineData("123456E9999999999", "Weight")]
    [InlineData("1E+99999999999", "Value")]
    [InlineData("5.5", "Value")]
    public void A_number_that_the_field_cant_hold_is_refused(string cell, string field)
    {
        using var game = ManyRecords.Mod();
        ManyRecords.No(game, $"\"{cell}\" isn't one it can hold.", With(Write(game, $"FormKey\t{field}\n000806:Mod.esm\t{cell}")));
    }

    /// <summary>A record's own field with the name of a fixed column.</summary>
    [Fact]
    public void A_field_with_the_name_of_a_fixed_column_comes_back()
    {
        using var game = ManyRecords.Mod();
        var table = ManyRecords.Table(game, "Type,Notes", "KYWD");
        Assert.Contains("\tWinner\tType (field)\tNotes", File.ReadAllText(table));
        ManyRecords.No(game, "has nothing to change", "--type", "KYWD", "--import-table", table);
    }

    [Fact]
    public void Columns_of_packed_data_come_back_like_any_other()
    {
        using var game = new PackedGame();
        (int Code, string Out, string Err) Edit(string table, string type = "LMSW")
        {
            var (o, e) = (new StringWriter(), new StringWriter());
            var file = Path.Combine(game.Dir, $"{Guid.NewGuid():N}.tsv");
            File.WriteAllText(file, table);
            return (EditCommand.Run([Path.Combine(game.Data, "Base.esm"), "--preview", "--data", game.Data, "--quiet", "--type", type, "--import-table", file], "9.9.9", "byline", o, e), o.ToString(), e.ToString());
        }
        var export = Path.Combine(game.Dir, "packed.tsv");
        var (code, said, error) = ExeTests.RunSplit("find", "--plugin", Path.Combine(game.Data, "Base.esm"), "--data", game.Data, "--type", "LMSW", "--where", "EditorID = P_Everything", "--fields", "REFL.Title,REFL.Float,REFL.Count,REFL.Yes,REFL.Mode,REFL.Owner,REFL.Points", "--export", export);
        Assert.True(code == 0, said + error);
        var text = File.ReadAllText(export);
        Assert.Contains("has nothing to change", Edit(text).Err);
        (code, said, error) = Edit(text.Replace("\t0.1\t", "\t0.25\t").Replace("\t4000000000\t", "\t12\t"));
        Assert.True(code == 0, said + error);
        Assert.Contains("REFL.Float: 0.1 -> 0.25", said);
        Assert.Contains("REFL.Count: 4000000000 -> 12", said);
        // what --set can't take is refused with its reason
        (code, said, error) = Edit(text.TrimEnd() + "x\r\n");
        Assert.True(code == 2, said);
        Assert.Contains("REFL.Points", error);

        // a link there is a link, as in any other field
        string[] Find(string type, string id) => ["find", "--plugin", Path.Combine(game.Data, "Base.esm"), "--data", game.Data, "--quiet", "--type", type, "--where", "EditorID = " + id];
        File.Delete(export);
        (code, said, error) = ExeTests.RunSplit([.. Find("ATMO", "P_Parent"), "--fields", "REFL.Settings.Misc.Day", "--export", export]);
        Assert.True(code == 0, said + error);
        var other = ExeTests.RunSplit([.. Find("KYWD", "P_OldName"), "--tsv"]).Stdout.Split('\n')[1].Split('\t')[0];
        text = File.ReadAllText(export);
        Assert.Contains($"P_Keyword [{game.Keyword}]", text);
        (code, said, error) = Edit(text.Replace($"P_Keyword [{game.Keyword}]", $"P_OldName [{other}]"), "ATMO");
        Assert.True(code == 0, said + error);
        Assert.Contains("REFL.Settings.Misc.Day: ", said);
    }

    [Theory]
    [InlineData("B_Sound")]
    [InlineData("[000803:Mod.esm]")]
    [InlineData("000803:Mod.esm")]
    public void A_cell_can_name_a_record_by_either_name(string cell)
    {
        using var game = ManyRecords.Mod(b => b.Mod.MiscItems.First().FeaturedItemMessage.SetTo(FormKey.Factory("000800:Mod.esm")));
        if (cell == "B_Sound") cell = "Mod_K3";
        var text = "FormKey\tFeaturedItemMessage\n000804:Mod.esm\t" + cell;
        var (_, _, stderr) = EditListFixTests.Edit(game, With(Write(game, text)));
        Assert.Contains("Line 2 of ", stderr);   // a keyword is no message: the record was found, and --set refuses its type
        Assert.True(stderr.Contains("is a KYWD"), stderr);
    }

    [Fact]
    public void A_cell_whose_name_and_number_are_two_records_is_refused()
    {
        using var game = ManyRecords.Mod(b => b.Mod.MiscItems.First().FeaturedItemMessage.SetTo(FormKey.Factory("000800:Mod.esm")));
        ManyRecords.No(game, "\"Mod_K2 [000803:Mod.esm]\" names two records, because 000803:Mod.esm is Mod_K3.", With(Write(game, "FormKey\tFeaturedItemMessage\n000804:Mod.esm\tMod_K2 [000803:Mod.esm]")));
    }

    [Theory]
    [InlineData(One + "5\t1.5\n000805:Mod.esm\tM_Too\tCafé – 2\tMISC\tMod.esm\t10\t0.1", "Line 3 of ", "its EditorID is \"M_Too\", and 000805:Mod.esm's is \"M_Two\"")]
    [InlineData(One + "5\t1.5\n000805:Mod.esm\tM_Two\tCafe\tMISC\tMod.esm\t10\t0.1", "Line 3 of ", "A table doesn't change a Name: put the old one back, and change it with --set \"Name=<text>\".")]
    [InlineData("000804:Mod.esm\tM_One\tOne\tWEAP\tMod.esm\t5\t1.5", "Line 2 of ", "its Type is \"WEAP\"")]
    [InlineData("000804:Mod.esm\tM_One\tOne\tMISC\tOther.esm\t5\t1.5", "Line 2 of ", "The row has the values of another plugin's copy of the record")]
    [InlineData("000999:Mod.esm\tM_One\tOne\tMISC\tMod.esm\t5\t1.5", "Line 2 of ", "Mod.esm holds no MISC 000999:Mod.esm.")]
    [InlineData("M_One\tM_One\tOne\tMISC\tMod.esm\t5\t1.5", "Line 2 of ", "\"M_One\" in its FormKey column names no record.")]
    [InlineData(One + "5\t1.5\n" + One + "6\t1.5", "Line 3 of ", "000804:Mod.esm has a row already, line 2.")]
    [InlineData(One + "55\t1.5\n" + Two + "x\t0.1", "Line 3 of ", "MISC's Value is a whole number, and \"x\" isn't one it can hold.")]
    [InlineData(One + "\t1.5", "Line 2 of ", "Value of M_One [000804:Mod.esm] is empty, and the record has \"5\".")]
    [InlineData(One + "\t1.5", "Line 2 of ", "--import-table takes no value out: put it back, and use --clear \"Value\".")]
    [InlineData(One + "5\t1,5", "Line 2 of ", "\"1,5\" isn't one it can hold.")]
    public void One_wrong_row_stops_the_run_with_its_line(string rows, string line, string reason)
    {
        using var game = ManyRecords.Mod();
        ManyRecords.No(game, line, With(Write(game, Head + rows)));
        ManyRecords.No(game, reason, With(Write(game, Head + rows)));
    }

    [Theory]
    [InlineData("FormKey\tValue\tNope\n000804:Mod.esm\t5\t1", "MISC has no field \"Nope\"")]
    [InlineData("FormKey\tValue\tvalue\n000804:Mod.esm\t5\t1", "has two columns \"value\".")]
    [InlineData("FormKey\tValue\tValue (field)\n000804:Mod.esm\t5\t6", "has a column \"Value (field)\", which isn't the name of a field.")]
    [InlineData("FormKey\tEditorID (field)\n000804:Mod.esm\tM_New", "has a column \"EditorID (field)\", which isn't the name of a field.")]
    [InlineData("FormKey\tValue\t\n000804:Mod.esm\t5\t1", "has a column \"\", which isn't the name of a field.")]
    [InlineData("EditorID\tValue\nM_One\t5", "isn't a table of records: its first line has to name the column FormKey.")]
    [InlineData("FormKey\tEditorID\n000804:Mod.esm\tM_One", "has no column with a field's values")]
    [InlineData("FormKey\tValue\n", "has no row with a record.")]
    [InlineData("FormKey\tKeywords\n000804:Mod.esm\tK2", "Line 2 of ")]
    public void A_table_that_isnt_one_is_refused(string text, string reason)
    {
        using var game = ManyRecords.Mod();
        ManyRecords.No(game, reason, With(Write(game, text)));
    }

    /// <summary>Excel shows 11 places of a number, writes true as TRUE and a share with two decimals, and adds empty columns and rows.</summary>
    [Fact]
    public void A_spreadsheets_own_way_to_write_a_value_is_no_change()
    {
        using var game = ManyRecords.Mod();
        var text = "FormKey\tValue\tWeight\tIsDeleted\t\n000804:Mod.esm\t5.0\t1.50\tFALSE\t\n000805:Mod.esm\t10\t1E-01\tFALSE\t\n000806:Mod.esm\t7\t0.000976563\tFalse\t\n\t\t\t\t\n";
        ManyRecords.No(game, "has nothing to change", With(Write(game, text)));
        ManyRecords.No(game, "1 number in the table has fewer digits than the record's, as a spreadsheet shows a long one. It counts as unchanged.", With(Write(game, text)));
        Assert.Contains("Weight: 0.0009765625 -> 0.000977", ManyRecords.Ok(game, With(Write(game, text.Replace("0.000976563", "0.000977")))));
    }

    [Fact]
    public void A_text_with_quote_marks_comes_back_as_it_was()
    {
        using var game = ManyRecords.Mod(b => b.Mod.Books.AddNew("M_Book").Text = "\"Go\" she said");
        foreach (var cell in new[] { "\"Go\" she said", "\"\"\"Go\"\" she said\"", "Go she said" })   // `find --tsv`, `find --export`, and what Excel makes of the first
            ManyRecords.No(game, "has nothing to change", "--type", "BOOK", "--import-table", Write(game, $"FormKey\tText\n{FormIdOf(game)}\t{cell}"));
    }

    static string FormIdOf(Game game)
    {
        using var g = new GameData(game.Data);
        g.Open("Base.esm");
        using var mod = g.OpenPlugin(Path.Combine(game.Data, "Mod.esm"));
        return mod.Books.Single().FormKey.ToString();
    }

    [Fact]
    public void Letters_that_another_program_changed_are_refused()
    {
        using var game = ManyRecords.Mod(b => b.Mod.Books.AddNew("M_Book").Text = "Café – 2");
        var (head, key) = ("FormKey\tText\n", FormIdOf(game) + "\t");
        string[] Book(string path) => ["--type", "BOOK", "--import-table", path];
        ManyRecords.No(game, "read in the wrong encoding", Book(Write(game, head + key + ForbiddenText.Cp1252.GetString(Encoding.UTF8.GetBytes("Café – 2")))));
        ManyRecords.No(game, "read in the wrong encoding", Book(Write(game, head + key + CodePagesEncodingProvider.Instance.GetEncoding(437)!.GetString(Encoding.UTF8.GetBytes("Café – 2")))));
        ManyRecords.No(game, "has a letter that was lost when the table was written", Book(Write(game, head + key + "Caf\uFFFD – 2")));
        foreach (var lost in new[] { "Café ? 2", "Café - 2", "Caf? ? 2" })   // the last ones as a console of Windows writes the text
            ManyRecords.No(game, "has a letter that was lost when the table was written", Book(Write(game, head + key + lost)));
        var bytes = Path.Combine(game.Dir, "old.tsv");
        File.WriteAllBytes(bytes, ForbiddenText.Cp1252.GetBytes(head + key + "Café – 2"));
        ManyRecords.No(game, "isn't UTF-8 or Unicode text", Book(bytes));
        Assert.Contains("\"Café – 2\" -> \"Cafè – 2\"", ManyRecords.Ok(game, Book(Write(game, head + key + "Cafè – 2"))));
        File.Delete(New(game));
        ManyRecords.Ok(game, Book(Write(game, head + key + "Caféñüöä – 2")));   // as many more letters as UTF-8 has bytes
    }

    /// <summary>--tsv writes the line breaks as \\n, and the ' stays or goes.</summary>
    [Theory]
    [InlineData("=One\nTwo", @"'=One\nTwo")]
    [InlineData("=One\nTwo", @"=One\nTwo")]
    [InlineData("\"Go\"", "\"Go\"")]
    [InlineData("\"Go\"", "Go")]
    public void A_cell_of_tsv_is_the_text_it_stands_for(string text, string cell)
    {
        using var game = ManyRecords.Mod(b => b.Mod.Books.AddNew("M_Book").Text = text);
        ManyRecords.No(game, "has nothing to change", "--type", "BOOK", "--import-table", Write(game, $"FormKey\tText\n{FormIdOf(game)}\t{cell}"));
    }

    /// <summary>A text of two lines, as --export and as --tsv write it.</summary>
    [Theory]
    [InlineData("\"Café – 2\nTwo\"")]
    [InlineData(@"Café – 2\nTwo")]
    public void Changed_letters_in_a_text_of_two_lines_are_refused_too(string cell)
    {
        using var game = ManyRecords.Mod(b => b.Mod.Books.AddNew("M_Book").Text = "Café – 2\nTwo");
        string[] Book(string its) => ["--type", "BOOK", "--import-table", Write(game, $"FormKey\tText\n{FormIdOf(game)}\t{its}")];
        ManyRecords.No(game, "has nothing to change", Book(cell));
        ManyRecords.No(game, "has a letter that was lost when the table was written", Book(cell.Replace("é –", "? ?")));
        ManyRecords.No(game, "read in the wrong encoding", Book(ForbiddenText.Cp1252.GetString(Encoding.UTF8.GetBytes(cell))));
    }

    [Fact]
    public void Rows_that_the_filters_dont_choose_are_left_out()
    {
        using var game = ManyRecords.Mod();
        var rows = Head + One + "55\t1.5\n" + Two + "100\t0.1";
        var said = ManyRecords.Ok(game, With(Write(game, rows), "--where", "EditorID = M_Two"));
        Assert.Contains("NOTE: 1 row of the table is for a record that --where doesn't choose, and was left out.", said);
        Assert.Equal((5, 100), (ManyRecords.Read(game, "M_One", m => m.Value), ManyRecords.Read(game, "M_Two", m => m.Value)));
        ManyRecords.No(ManyRecords.Mod(), "no row of it is for a record that --where chooses", With(Write(game, rows), "--where", "EditorID = M_Three"));
    }

    [Fact]
    public void As_overrides_gives_the_new_plugin_the_tables_values()
    {
        using var game = ManyRecords.Mod();
        var said = ManyRecords.Ok(game, With(Write(game, Head + One + "55\t1.5\n" + Two + "10\t0.1"), "--as-overrides"));
        Assert.Contains("overrides: 1 record in a new plugin", said);
        using var g = new GameData(game.Data);
        g.Open("Base.esm");
        g.Open("Mod.esm");
        using var mod = g.OpenPlugin(New(game));
        Assert.Equal(55, mod.MiscItems.Single().Value);
    }

    [Fact]
    public void The_json_report_has_each_old_and_new_value()
    {
        using var game = ManyRecords.Mod();
        var root = JsonDocument.Parse(ManyRecordsJson(game, With(Write(game, Head + One + "55\t1.5\n" + Two + "10\t0.1")))).RootElement;
        var edit = root.GetProperty("edits").EnumerateArray().Single();
        Assert.Equal(("import-table", "Value", "5", "55"), (edit.GetProperty("edit").GetString(), edit.GetProperty("field").GetString(), edit.GetProperty("oldValue").GetString(), edit.GetProperty("newValue").GetString()));
        Assert.Equal(1, root.GetProperty("alreadySo").GetInt32());
    }

    static string ManyRecordsJson(Game game, string[] args)
    {
        var (code, stdout, stderr) = EditListFixTests.Edit(game, [.. args, "--json"]);
        Assert.True(code == 0, stdout + stderr);
        return stdout;
    }

    [Fact]
    public void The_log_cant_go_over_the_table()
    {
        using var game = ManyRecords.Mod();
        var table = Write(game, Head + One + "55\t1.5");
        var (code, _, stderr) = EditListFixTests.Edit(game, With(table, "--log", table));
        Assert.Equal(2, code);
        Assert.Contains("the table of --import-table", stderr);
    }
}

public class RemoveChosen0430Tests
{
    /// <summary>A plugin with a navmesh in a cell, and the navmesh map when it has one.</summary>
    static Game Navmesh(bool map) => ManyRecords.Mod(b =>
    {
        var cell = new Cell(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "M_Cell", Flags = Cell.Flag.IsInteriorCell };
        var mesh = new NavigationMesh(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { NavmeshGeometry = new() { Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell.FormKey) } } };
        cell.NavigationMeshes.Add(mesh);
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell);
        var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        block.SubBlocks.Add(sub);
        b.Mod.Cells.Add(block);
        if (!map) return;
        var navi = b.Mod.NavigationMeshInfoMaps.AddNew("M_Navi");
        navi.NavMeshVersion = 15;
        navi.MapInfos.Add(new NavigationMapInfo { NavigationMesh = mesh.ToLink<INavigationMeshGetter>(), Data = new byte[20], Unknown = Bytes.Traversal(mesh.FormKey.ID, mesh.FormKey.ID) });
    });

    /// <summary>Navmeshes go as --remove takes them: with its checks of what links to them.</summary>
    [Fact]
    public void Navmeshes_go_the_way_of_remove()
    {
        Assert.Contains("Navmeshes can only be removed.", EditCommand.Usage);
        using (var game = Navmesh(false))
        {
            Assert.Contains("1 record removed", ManyRecords.Ok(game, "--type", "NAVM", "--remove-chosen"));
            Assert.DoesNotContain(Records(New(game)), r => r.Type == "NAVM");
        }
        using var other = Navmesh(true);
        ManyRecords.No(other, "1 record that stays links to what would be removed: NAVI M_Navi", "--type", "NAVM", "--remove-chosen");
        ManyRecords.No(other, "--remove-chosen doesn't take out the navmesh map (NAVI): the game finds the plugin's navmeshes through it.", "--type", "NAVI", "--remove-chosen");
        ManyRecords.No(other, "--type NAVM isn't one that edit changes", "--type", "NAVM", "--set", "NavmeshGeometry.Version=2");
    }

    static List<string> Names(Game game) => Records(New(game)).Select(r => PatchLinksTests.Edid(r)).ToList();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_chosen_records_go_and_the_others_stay(bool filter)
    {
        using var game = ManyRecords.Mod(b => b.Mod.Keywords.AddNew("M_Older"));
        var said = ManyRecords.Ok(game, ["--type", "GLOB", .. filter ? ["--where", "EditorID ~ M_Old1"] : Array.Empty<string>(), "--remove-chosen"]);
        Assert.Contains(filter ? "1 record removed" : "2 records removed", said);
        Assert.Equal(filter ? ["M_Old2"] : [], Names(game).Where(n => n.StartsWith("M_Old", StringComparison.Ordinal) && n != "M_Older"));
        Assert.Contains("M_Older", Names(game));
        Assert.Contains("M_One", Names(game));
    }

    [Fact]
    public void A_record_that_something_links_to_stays_with_the_reason()
    {
        using var game = ManyRecords.Mod();
        ManyRecords.No(game, "1 record that stays links to what would be removed: FLST M_List", "--type", "MISC", "--remove-chosen");
        Assert.Contains("5 records removed", ManyRecords.Ok(game, "--type", "MISC", "--remove-chosen", "--remove", "M_List"));   // as the refusal says
    }

    [Fact]
    public void A_quest_goes_with_what_belongs_to_it()
    {
        using var game = ManyRecords.Mod(b =>
        {
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.DialogTopics.Add(new DialogTopic(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "M_Topic", Quest = quest.ToLink() });
        });
        ManyRecords.No(game, "can't go alone: 1 record belongs to it (1 DIAL).", "--type", "QUST", "--remove-chosen");
        Assert.Contains("2 records removed", ManyRecords.Ok(game, "--type", "QUST", "--remove-chosen", "--with-children"));
        Assert.DoesNotContain("M_Topic", Names(game));
    }

    [Fact]
    public void A_preview_names_every_one_and_writes_nothing()
    {
        using var game = ManyRecords.Mod();
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = EditCommand.Run([Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--quiet", "--type", "GLOB", "--remove-chosen", "--preview"], "9.9.9", "byline", o, e);
        Assert.True(code == 0, $"{o}{e}");
        Assert.Contains("would remove GLOB M_Old1 [", o.ToString());
        Assert.Contains("would remove GLOB M_Old2 [", o.ToString());
        Assert.Contains("WARNING: 2 of the removed records are in no other plugin", o.ToString());
        Assert.Contains("RESULT: PREVIEW (2 records would go; nothing was written;", o.ToString());
    }

    [Fact]
    public void A_record_marked_as_deleted_stays_and_is_counted()
    {
        using var game = ManyRecords.Mod(b => b.Mod.Globals.Add(new Global(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "M_Gone", IsDeleted = true }));
        Assert.Contains("NOTE: 1 GLOB record is marked as deleted in the plugin and stays, because --type and --where don't find it. --remove takes one out by its FormKey.", ManyRecords.Ok(game, "--type", "GLOB", "--remove-chosen"));
        File.Delete(New(game));
        var (code, json, error) = EditListFixTests.Edit(game, "--type", "GLOB", "--remove-chosen", "--preview", "--json");
        Assert.True(code == 0, json + error);
        Assert.StartsWith("1 GLOB record is marked as deleted", System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("notes").EnumerateArray().Single().GetString());
    }

    [Fact]
    public void A_filter_that_finds_nothing_is_refused()
    {
        using var game = ManyRecords.Mod();
        ManyRecords.No(game, "Mod.esm holds no GLOB record that matches \"EditorID ~ Nope\".", "--type", "GLOB", "--where", "EditorID ~ Nope", "--remove-chosen");
    }
}

public class FindExport0430Tests
{
    [Fact]
    public void The_file_has_every_letter_and_is_never_written_over()
    {
        using var game = ManyRecords.Mod();
        var path = ManyRecords.Table(game, "Value");
        var bytes = File.ReadAllBytes(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.DoesNotContain("# ", Encoding.UTF8.GetString(bytes));
        Assert.Contains("000805:Mod.esm\tM_Two\tCafé – 2\tMISC\tMod.esm\t10\r\n", Encoding.UTF8.GetString(bytes));
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--type", "MISC", "--fields", "Value", "--export", path);
        Assert.Equal(2, code);
        Assert.Contains("exists already, and it can hold your changes", stderr);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("--export and --tsv are two ways to give the same list", "--fields", "Value", "--tsv")]
    [InlineData("--export and --json are two ways to give the same list", "--fields", "Value", "--json")]
    [InlineData("--export writes the records --where, --editorid-match or --fields list")]
    public void It_goes_with_a_list_and_one_form_of_it(string reason, params string[] args)
    {
        using var game = ManyRecords.Mod();
        var path = Path.Combine(game.Dir, "new.tsv");
        var (code, _, stderr) = ExeTests.RunSplit(["find", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--type", "MISC", "--export", path, .. args]);
        Assert.Equal(2, code);
        Assert.Contains(reason, stderr);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void It_says_where_the_table_is_and_how_many_records_are_left_out()
    {
        using var game = ManyRecords.Mod();
        var path = Path.Combine(game.Dir, "new.tsv");
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--type", "MISC", "--fields", "Value", "--export", path, "--max", "1");
        Assert.True(code == 0, stderr);
        Assert.Contains($"table: {path}", stdout);
        Assert.Matches(@"\d+ records match", stdout);
        Assert.Matches(@"\.\.\. and \d+ more \(--max 0 lists them all\)", stdout);
        Assert.Equal(2, File.ReadAllLines(path).Length);
    }

    /// <summary>Log lines go where they go in every command, and nothing is written to where the log goes.</summary>
    [Fact]
    public void Log_lines_go_to_standard_error_and_the_log_cant_go_over_the_table()
    {
        using var game = ManyRecords.Mod();
        var path = Path.Combine(game.Dir, "new.tsv");
        string[] args = ["find", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--type", "MISC", "--fields", "Value", "--export", path];
        var (code, _, stderr) = ExeTests.RunSplit([.. args, "--log", path]);
        Assert.True(code == 2, stderr);
        Assert.False(File.Exists(path));
        (code, var stdout, stderr) = ExeTests.RunSplit([.. args, "--verbose"]);
        Assert.Equal(0, code);
        Assert.Contains("where: 4 record(s) tested", stderr);
        Assert.DoesNotContain("where: ", stdout);
    }

    [Fact]
    public void A_folder_that_isnt_there_gives_exit_code_2()
    {
        using var game = ManyRecords.Mod();
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--type", "MISC", "--fields", "Value", "--export", Path.Combine(game.Dir, "none", "new.tsv"));
        Assert.True(code == 2, stdout);
        Assert.Contains("can't write ", stderr);
        Assert.DoesNotContain("RESULT: FOUND", stdout);
    }

    [Fact]
    public void A_list_with_nothing_in_it_writes_no_file()
    {
        using var game = ManyRecords.Mod();
        var path = Path.Combine(game.Dir, "new.tsv");
        var (code, stdout, _) = ExeTests.RunSplit("find", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--type", "MISC", "--where", "Value = 99", "--export", path);
        Assert.Equal(1, code);
        Assert.Contains("RESULT: NOT FOUND", stdout);
        Assert.False(File.Exists(path));
    }
}
