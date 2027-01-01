// The options that `edit` has since 0.43.0: how they are read, and which go together. Nothing here reads a plugin.
using Xunit;

namespace SfModCheck.Tests;

public class EditPairs0430Tests
{
    static string Refused(string args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = EditCommand.Run(["Mod.esm", "--out", "New.esm", .. args.Split('|', StringSplitOptions.RemoveEmptyEntries)], "9.9.9", "byline", o, e);
        Assert.True(code == 2, o.ToString() + e);
        Assert.DoesNotContain("isn't built yet", e.ToString());
        return e.ToString();
    }

    [Theory]
    [InlineData("--clear-light|--set-light", "--set-light and --clear-light don't go in one run: a plugin has one type")]
    [InlineData("--clear-light|--clear-medium", "--clear-medium and --clear-light don't go in one run: a plugin has one type")]
    [InlineData("--clear-light|--set-medium", "run edit with --clear-light first, then again on the new file with --set-medium.")]
    [InlineData("--clear-light|--compact|light", "--compact and --clear-light don't go in one run")]
    [InlineData("--set-esm|--clear-esm", "--clear-esm and --set-esm don't go in one run: a plugin has the flag or doesn't")]
    [InlineData("--set-esm|--rebuild-onam", "--set-esm and --clear-esm bring the ONAM list up to date themselves.")]
    [InlineData("--clear-esm|--rebuild-onam", "--set-esm and --clear-esm bring the ONAM list up to date themselves.")]
    [InlineData("--set-esm|--remove|A", "run edit with --remove first, then again on the new file with --set-esm.")]
    [InlineData("--type|GLOB|--remove-chosen|--set|Data=1", "--remove-chosen takes the chosen records out")]
    [InlineData("--type|GLOB|--remove-chosen|--import-table|a.tsv", "--remove-chosen takes the chosen records out")]
    [InlineData("--type|GLOB|--remove-chosen|--as-overrides", "--remove-chosen takes the chosen records out")]
    [InlineData("--type|GLOB|--remove-chosen|--new-record|GLOB=A", "--remove-chosen takes the chosen records out")]
    [InlineData("--type|GLOB|--remove-chosen|--add-master|A.esm", "run edit with --remove-chosen first")]
    [InlineData("--type|WEAP|--import-table|a.tsv|--set|Value=1", "a table gives each record its own values")]
    [InlineData("--type|WEAP|--import-table|a.tsv|--import-text|t.tsv", "--import-text and --import-table don't go in one run")]
    [InlineData("--new-record|GLOB=A|--type|GLOB|--set|Data=1|--as-overrides", "--as-overrides and --new-record don't go in one run")]
    [InlineData("--type|GLOB|--remove-chosen|--preview|--rename-editorids|A=B", "--rename-editorids and --preview don't go in one run: --preview shows what changes in the records that --type and --where choose, and nothing else.")]
    [InlineData("--type|GLOB|--remove-chosen|--preview|--set-text|A|--text|B", "--set-text and --preview don't go in one run")]
    [InlineData("--new-record|GLOB=A|--rename-editorids|A=B", "--rename-editorids and --new-record don't go in one run")]
    public void Two_options_that_dont_go_together_are_refused(string args, string reason) => Assert.Contains(reason, Refused(args));

    /// <summary>`commands` says the same as the refusals.</summary>
    [Fact]
    public void A_preview_goes_only_with_the_options_it_shows()
    {
        Assert.Contains("--remove and --with-children go with", EditCommand.Usage);
        var not = EditPairs.Excludes(BulkEdit.Preview);
        Assert.DoesNotContain("--remove", not);
        Assert.DoesNotContain("--set", not);
        Assert.Contains("--unlink-injected", not);
        Assert.Contains("--set-text", not);
        Assert.Equal(not, EditCommand.Spec.Options.Single(o => o.Name == BulkEdit.Preview).Excludes);
    }

    [Theory]
    [InlineData("--import-table|a.tsv", "--import-table needs --type, the type of the records to change, for example: --type WEAP --import-table weapons.tsv")]
    [InlineData("--remove-chosen", "--remove-chosen needs --type, the type of the records to remove, for example: --type GLOB --where \"EditorID ~ MyMod_Old\" --remove-chosen")]
    [InlineData("--type|WEAP|--import-table|a.tsv|--import-table|b.tsv", "give --import-table once per run (got a.tsv and b.tsv)")]
    [InlineData("--set-author|A|--set-author|B", "give --set-author once: a plugin has one author text.")]
    [InlineData("--set-description|A|--set-description|B", "give --set-description once: a plugin has one description.")]
    [InlineData("--set-author|--set-light", "--set-author needs the author's name after it, but the next argument is the option --set-light")]
    [InlineData("--set-description|--quiet", "--set-description needs the description in quotes after it, but the next argument is the option --quiet")]
    [InlineData("--set-description", "--set-description needs the description in quotes after it, for example:")]
    [InlineData("--new-record|MESG", "--new-record needs <type>=<EditorID>, for example --new-record \"MESG=MyMod_Hello\", not \"MESG\".")]
    [InlineData("--new-record|MESG=", "--new-record needs <type>=<EditorID>")]
    [InlineData("--type|WEAP|--round|up", "--round belongs to a --set with a sign before its =: give it after that")]
    [InlineData("--type|WEAP|--set|Value=2|--min|1", "--min belongs to a --set with a sign before its =")]
    [InlineData("--type|WEAP|--set|Value*=2|--max|high", "--max needs a number, written with a point, for example --max 2.5, not \"high\".")]
    [InlineData("--type|WEAP|--set|Value*=2|--round|even", "--round takes nearest, down or up, not \"even\".")]
    [InlineData("--type|WEAP|--set|Value*=2|--max|4|--max|5", "give --max once for each --set.")]
    public void A_wrong_use_is_refused(string args, string reason) => Assert.Contains(reason, Refused(args));

    [Theory]
    [InlineData("Value*=1.2", "Value", '*', "1.2")]
    [InlineData("Value -= 3", "Value", '-', " 3")]
    [InlineData("Value=-3", "Value", null, "-3")]
    [InlineData("Conditions[Data.Function=GetDead].ComparisonValue/=2", "Conditions[Data.Function=GetDead].ComparisonValue", '/', "2")]
    public void The_sign_before_the_equals_is_no_part_of_the_field(string text, string field, char? sign, string value)
    {
        var c = BulkChange.Parse(BulkEdit.Set, text, out _)!;
        Assert.Equal((field, sign, value), (c.Field, c.Sign, c.Value));
    }
}
