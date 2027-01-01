// 0.43.0: a localized plugin whose string files aren't there gives no text at all. conflict must not take that for a changed or an emptied text:
// it compares everything else, and says once that the plugin's texts were not compared (MissingTexts.cs). Seen with an official plugin that was read
// without its string files: its names were listed as lost changes.
using System.Text.Json;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public partial class ConflictTests
{
    /// <summary>Own.esm has an item named Cup, which ModA.esm and ModB.esm change. One of the three is localized, and its string files are deleted.</summary>
    static (string Out, string Err, JsonElement Json) WithoutTexts(Game game, Action<MiscItem> a, Action<MiscItem> b, string localized = "ModA.esm", bool delete = true, bool spare = false)
    {
        game.Mod("Own.esm", (m, _) => { m.UsingLocalization = localized == "Own.esm"; var r = m.MiscItems.AddNew("O_Cup"); (r.Name, r.ShortName, r.Value) = ("Cup", "C", 5); });
        void Over(string file, Action<MiscItem> change) => game.Mod(file, (m, open) =>
        {
            m.UsingLocalization = localized == file;
            change(m.MiscItems.GetOrAddAsOverride(open("Own.esm").MiscItems.First()));
            if (spare) m.MiscItems.AddNew("O_Spare").Name = "Spare";
        });
        Over("ModA.esm", a);
        Over("ModB.esm", b);
        var strings = Directory.GetFiles(game.Data, "*STRINGS", SearchOption.AllDirectories);
        Assert.Equal(localized != "", strings.Length > 0);
        if (delete) foreach (var f in strings) File.Delete(f);
        var (txt, report) = (Path.Combine(game.Dir, "Plugins.txt"), Path.Combine(game.Dir, "report"));
        File.WriteAllLines(txt, ["*Own.esm", "*ModA.esm", "*ModB.esm"]);
        var (code, o, e) = ExeTests.RunSplit("conflict", "--data", game.Data, "--plugins", txt, "--out", report, "--no-assets");
        Assert.True(code == 0, o + e);
        return (o, e, JsonDocument.Parse(File.ReadAllText(Path.Combine(report, "conflicts.json"))).RootElement.Clone());
    }

    [Fact]
    public void Texts_that_were_not_found_are_left_out_of_the_compare_and_said_once()
    {
        using var game = new Game();
        var (text, err, json) = WithoutTexts(game, r => r.Value = 10, r => r.Value = 20);
        Assert.Equal("Value", S(Assert.Single(Assert.Single(Lost(json)).GetProperty("Fields").EnumerateArray()), "Field"));
        // the records were compared, so the RESULT line counts no read problem
        Assert.Contains(", 1 plugin whose texts weren't compared (see the report's \"Tool limits hit\") (report: ", ExeTests.ResultLine(text));
        Assert.DoesNotContain("read problem", text);
        Assert.Equal(err.IndexOf("were not compared"), err.LastIndexOf("were not compared"));
        Assert.Contains("WARNING: ModA.esm: its texts were not compared: it is localized and its string files weren't found. They belong in Strings\\ModA_en.STRINGS", err);
        Assert.Contains("ModA.esm: its texts were not compared", Page(game, "report.md"));   // and in the report
        // patch names it among what it didn't compare in full
        var (_, o, e) = ExeTests.RunSplit("patch", "--data", game.Data, "--plugins", Path.Combine(game.Dir, "Plugins.txt"), "--out", Path.Combine(game.Dir, "patch"));
        Assert.Contains("1 plugin not fully compared", o + e);
        Assert.Contains("ModA.esm: its texts were not compared", File.ReadAllText(Path.Combine(game.Dir, "patch", "patch-report.md")));
    }

    /// <summary>find --versions leaves such texts out too, in the localized copy and in the one that is compared with it.</summary>
    [Theory]
    [InlineData("ModA.esm", 10)]
    [InlineData("Own.esm", 10)]
    [InlineData("ModA.esm", 5)]
    public void Find_versions_says_that_texts_were_not_compared(string localized, int value)
    {
        using var game = new Game();
        WithoutTexts(game, r => r.Value = value, r => r.Weight = 2, localized);
        var (_, stdout, stderr) = ExeTests.RunSplit("find", "O_Cup", "--versions", "--data", game.Data, "--plugins", Path.Combine(game.Dir, "Plugins.txt"));
        Assert.True(stdout.Contains($"{localized}: its texts were not compared: it is localized and its string files weren't found."), stdout + stderr);
        Assert.True(value == 5 || stdout.Contains("Value: changed: 5 -> 10"), stdout);
        Assert.DoesNotContain("Name: ", stdout[stdout.IndexOf("  versions")..]);   // the names are the same in all three, as far as is known
    }

    /// <summary>patch can't copy a record whose texts aren't known. It names the plugin and its files, and calls only another difference a fault of its own.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Patch_says_that_texts_that_were_not_found_cant_be_copied(bool another)
    {
        using var game = new Game();
        WithoutTexts(game, r => r.Value = 10, r => r.Weight = 2, "ModB.esm");   // the patch starts from ModB's copy and brings ModA's value back
        var (output, error, said, told) = (Console.Out, Console.Error, new StringWriter(), new StringWriter());
        int code;
        try
        {
            PatchCommand.ReadBackFailsForTest.Value = another;
            Console.SetOut(said);
            Console.SetError(told);
            code = PatchCommand.Run(["--data", game.Data, "--plugins", Path.Combine(game.Dir, "Plugins.txt"), "--out", Path.Combine(game.Dir, "patch"), "--quiet"], "0.0.0", "test");
        }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
            PatchCommand.ReadBackFailsForTest.Value = false;
        }
        Assert.True(code == 1, said.ToString() + told);
        Assert.Contains("field Name reads back differently", said.ToString());
        Assert.Contains("ModB.esm: its texts can't be copied: it is localized and its string files weren't found. They belong in Strings\\ModB_en.STRINGS", told.ToString());
        Assert.DoesNotContain("ModA.esm: its texts can't be copied", told.ToString());
        Assert.Equal(another, told.ToString().Contains("This is a fault in sf-mod-check"));
    }

    [Fact]
    public void Texts_that_are_there_or_really_empty_are_compared()
    {
        using var found = new Game();
        var (_, err, json) = WithoutTexts(found, r => r.Name = "Mug", r => r.Value = 20, delete: false);
        Assert.Equal("Name", S(Assert.Single(Assert.Single(Lost(json)).GetProperty("Fields").EnumerateArray()), "Field"));
        Assert.DoesNotContain("were not compared", err);
        // the string files are there, and the texts of this record are empty: another record of the plugin has one
        using var other = new Game();
        (_, err, json) = WithoutTexts(other, r => (r.Name, r.ShortName) = ("", ""), r => r.Value = 20, delete: false, spare: true);
        Assert.Equal(["Name", "ShortName"], Assert.Single(Lost(json)).GetProperty("Fields").EnumerateArray().Select(f => S(f, "Field")).Order());
        Assert.DoesNotContain("were not compared", err);
        // a plugin that isn't localized has its texts in it, and these are empty
        using var empty = new Game();
        (_, err, json) = WithoutTexts(empty, r => (r.Name, r.ShortName) = ("", ""), r => r.Value = 20, localized: "");
        Assert.Equal(["Name", "ShortName"], Assert.Single(Lost(json)).GetProperty("Fields").EnumerateArray().Select(f => S(f, "Field")).Order());
        Assert.DoesNotContain("were not compared", err);
    }

    [Fact]
    public void A_copy_whose_texts_are_not_known_is_never_called_identical()
    {
        using var game = new Game();
        var (_, _, json) = WithoutTexts(game, _ => { }, r => r.Value = 20);
        Assert.Empty(Itms(json));
        Assert.Empty(Lost(json));
        Assert.StartsWith("unclear: original, unclear, ", Classes(json));
    }

    [Theory]
    [InlineData("Own.esm")]
    [InlineData("ModB.esm")]
    public void Texts_that_are_not_known_in_the_first_or_the_last_copy_are_no_lost_change_either(string localized)
    {
        using var game = new Game();
        // from the first copy it isn't known that ModA keeps the name, and from the last one not that the name is lost
        var (_, _, json) = WithoutTexts(game, r => { if (localized == "ModB.esm") r.Name = "Mug"; }, r => r.Name = "Glass", localized);
        Assert.Empty(Lost(json));
        Assert.Equal(localized == "ModB.esm" ? "unclear: original, kept, unclear" : "unclear: original, unclear, unclear", Classes(json));
    }

    [Fact]
    public void A_reorder_that_would_only_lose_an_unknown_text_has_no_cost()
    {
        using var game = new Game();
        // loading ModA later would undo ModB's value; of ModB's name nothing can be said
        var (_, _, json) = WithoutTexts(game, r => r.Value = 10, r => (r.Name, r.Value) = ("Mug", 20));
        Assert.Equal("Value", S(Assert.Single(Assert.Single(Lost(json)).GetProperty("Fields").EnumerateArray()), "Field"));
        Assert.Contains("ModA.esm would then undo 1 change that ModB.esm made on purpose (for example, MiscItem O_Cup: Value)", Page(game, "report.md").Replace("\\_", "_"));
    }

    [Fact]
    public void The_option_takes_two_texts_as_equal_and_nothing_else()
    {
        var (without, with) = (DeepCompare.Conflict, DeepCompare.ConflictWithoutTexts);
        Book Of(string? text, uint value) => new(new Mutagen.Bethesda.Plugins.FormKey("Any.esm", 0x800), StarfieldRelease.Starfield) { Name = text, Value = value };
        Mutagen.Bethesda.Strings.ITranslatedStringGetter? a = Of("One", 1).Name, b = Of("Two", 1).Name;
        Assert.False(without.Eq(a, b, 0));
        Assert.True(with.Eq(a, b, 0));
        Assert.True(with.Eq(a, null, 0));
        Assert.True(with.Eq(null, b, 0));
        Assert.False(with.Eq("One", "Two", 0));   // a string that isn't a text, such as a path
        Assert.False(with.Eq(1u, 2u, 0));
        Assert.Equal(with.Hash(a, 0), with.Hash(b, 0));   // a list is matched by it
    }
}
