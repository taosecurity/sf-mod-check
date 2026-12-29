// How a field is named in `edit` and spec-check (FieldPath), and how edit's options are read with it.
using Xunit;

namespace SfModCheck.Tests;

public class FieldPathTests
{
    [Fact]
    public void A_path_has_parts_and_rows()
    {
        var path = FieldPath.Read("Scripts[Name=My=[1]].Properties[last].Data[2]", out var why)!;
        Assert.Null(why);
        Assert.Equal(["Scripts", "Properties", "Data"], path.Select(p => p.Name));
        Assert.Equal("My=[1]", path[0].Value);
        Assert.Equal((null, true, true), (path[1].Index, path[1].Last, path[1].Picks));
        Assert.Equal((2, false), (path[2].Index, path[2].Last));
        Assert.Equal("Properties[last]", path[1].Text);
        Assert.Null(FieldPath.Read("Entries[first]", out why));
        Assert.Contains("isn't a field name", why);
    }

    [Theory]
    [InlineData("--set", "Weight=2.5", "Weight", "2.5")]
    [InlineData("--set", "Name = Big = cup", "Name", "Big = cup")]
    [InlineData("--set", "Scripts[Name=A].Properties[Name=B].Data=5", "Scripts[Name=A].Properties[Name=B].Data", "5")]
    [InlineData("--set-raw", "DNAM[1]=01 02", "DNAM[1]", "01 02")]
    [InlineData("--clear", "SharedDialog", "SharedDialog", "")]
    [InlineData("--add-row", "Entries", "Entries", "")]
    [InlineData("--add-row", "Scripts[Name=A].Properties=[0]", "Scripts[Name=A].Properties", "[0]")]
    [InlineData("--remove-row", "Aliases[2].Conditions[last]", "Aliases[2].Conditions[last]", "")]
    [InlineData("--move-row", "Conditions[3]=0", "Conditions[3]", "0")]
    [InlineData("--copy-field", "Keywords=MyMod_Door", "Keywords", "MyMod_Door")]
    public void An_option_is_split_at_the_first_equals_sign_outside_brackets(string option, string text, string field, string value)
    {
        var args = EditCommand.Parse(["Mod.esm", "--out", "New.esm", "--type", "MISC", option, text], out var error, out _);
        Assert.Null(error);
        Assert.Equal((option, field, value), args!.Plan.Bulk!.Changes.ConvertAll(c => (c.Option, c.Field, c.Value)).Single());
    }

    [Theory]
    [InlineData("--clear needs <field>, for example --clear \"SharedDialog\", not \"A=1\".", "--clear", "A=1")]
    [InlineData("--clear needs <field>", "--clear", "Entries[2]")]
    [InlineData("--add-row needs <list> or <list>=<row>", "--add-row", "Entries[2]")]
    [InlineData("--add-row \"Entries=\" has nothing after the =. It needs <list> or <list>=<row>, for example", "--add-row", "Entries=")]
    [InlineData("--remove-row needs <list>[<row>]", "--remove-row", "Entries")]
    [InlineData("--move-row needs <list>[<row>]=<place>", "--move-row", "Entries=2")]
    [InlineData("--move-row needs <list>[<row>]=<place>", "--move-row", "Entries[2]")]
    [InlineData("--set-raw needs <subrecord>=<hex>", "--set-raw", "Weight=01")]
    [InlineData("--set-raw needs <subrecord>=<hex>", "--set-raw", "DNAM[last]=01")]
    [InlineData("--copy-field needs <field>=<record>", "--copy-field", "Keywords")]
    [InlineData("--clear needs --type", "--clear", "Name")]
    public void An_option_that_isnt_written_right_is_refused(string message, string option, string text)
    {
        string[] type = message.Contains("--type") ? [] : ["--type", "MISC"];
        Assert.Null(EditCommand.Parse(["Mod.esm", "--out", "New.esm", .. type, option, text], out var error, out _));
        Assert.Contains(message, error);
    }
}
