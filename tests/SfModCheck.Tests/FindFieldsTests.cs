// sf-mod-check 0.31.0: find --fields and --tsv, the bulk field export (FindWhere.cs). All plugins are made up: the
// --where game (WhereGame in FindWhereTests.cs) and, for the row cap, a plugin of 120 misc items. No game files are needed.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class FindFieldsTests(WhereGame game) : IClassFixture<WhereGame>
{
    static string[] Lines(string s) => s.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();

    [Fact]
    public void Tsv_keeps_a_records_own_Type_field_as_a_column_of_its_own()
    {
        // a keyword's Type is its own field, not the record type the fixed Type column holds (real-data run, 2026-12-10)
        var (code, stdout, stderr) = game.Run("--type", "KYWD", "--fields", "Name,Type,EditorID", "--tsv");
        Assert.True(code == 0, stdout + stderr);
        var rows = Lines(stdout);
        Assert.Equal("FormKey\tEditorID\tName\tType\tWinner\tType (field)", rows[0]);
        var one = rows.Single(r => r.StartsWith($"{game.KOne}\t", StringComparison.Ordinal)).Split('\t');
        Assert.Equal(6, one.Length);
        Assert.Equal("W_KeyOne", one[1]);
        Assert.Equal("KYWD", one[3]);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a\tb\nc", "a\\tb\\nc")]
    [InlineData("=HYPERLINK(\"x\")", "'=HYPERLINK(\"x\")")]
    [InlineData("+cmd", "'+cmd")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("-1.5", "-1.5")]
    [InlineData("-x", "'-x")]
    [InlineData("a‮b", "a\\u202eb")]
    [InlineData("", "")]
    public void A_tsv_cell_cant_add_a_column_a_row_or_a_formula(string value, string cell) =>
        Assert.Equal(cell, FindWhere.TsvCell(value));
}

/// <summary>More records than find's default list of 100: an export lists them all unless --max says otherwise.</summary>
public class FindFieldsCapTests
{
}
