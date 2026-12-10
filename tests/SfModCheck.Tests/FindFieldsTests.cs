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
    public void Fields_with_a_type_alone_list_every_record_with_the_chosen_fields()
    {
        var (code, stdout, stderr) = game.Run("--type", "MISC", "--fields", "Name,Value", "--fields", "Weight");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"W_Coin [{game.Coin}] \"Gold Coin\" (MISC, winner Base.esm)", stdout);
        Assert.Contains("  Name: \"Gold Coin\"", stdout);
        Assert.Contains("  Value: 10", stdout);
        Assert.Contains("  Weight: 0.1", stdout);
        Assert.Contains("  Value: 250", stdout);
        Assert.Contains("2 records match", stdout);
        Assert.Contains("RESULT: FOUND 2 records", stdout);
        Assert.DoesNotContain("  in ", stdout);   // no empty "where" part in the heading or RESULT line
    }

    [Fact]
    public void Fields_go_with_where_and_a_where_field_prints_once()
    {
        var (code, stdout, stderr) = game.Run("--type", "NPC_", "--where", "Flags has Unique", "--fields", "Flags,Race");
        Assert.True(code == 0, stdout + stderr);
        Assert.Single(Lines(stdout), l => l.StartsWith("  Flags: ", StringComparison.Ordinal));
        Assert.Contains($"  Race: W_Race [{game.Race}]", stdout);
        Assert.Contains("1 record matches", stdout);
    }

    [Fact]
    public void Tsv_prints_only_the_table_on_stdout_with_every_value_uncut()
    {
        var (code, stdout, stderr) = game.Run("--type", "NPC_", "--fields", "EditorID,Name,Flags,Keywords,Factions.Faction,Factions.Rank", "--tsv");
        Assert.True(code == 0, stdout + stderr);
        var rows = Lines(stdout);
        Assert.Equal("FormKey\tEditorID\tName\tType\tWinner\tFlags\tKeywords\tFactions.Faction\tFactions.Rank", rows[0]);
        Assert.Equal(4, rows.Length);
        var boss = rows.Single(r => r.Contains("\tW_Boss\t", StringComparison.Ordinal)).Split('\t');
        Assert.Equal(game.Boss.ToString(), boss[0]);
        Assert.Equal("Big Boss", boss[2]);           // the partial form keeps the earlier copy's name
        Assert.Equal("NPC_", boss[3]);
        Assert.Equal("A.esm", boss[4]);
        Assert.Equal("Essential, Unique", boss[5]);
        Assert.Equal($"W_KeyOne [{game.KOne}]", boss[6]);
        Assert.StartsWith($"W_CrimeFaction [{game.Crime}]; W_OtherFaction [", boss[7]);
        Assert.Equal("1; 0", boss[8]);
        var plain = rows.Single(r => r.Contains("\tW_Plain\t", StringComparison.Ordinal)).Split('\t');
        Assert.Equal(9, plain.Length);
        Assert.Equal("", plain[2]);                  // no name: an empty cell
        Assert.DoesNotContain("RESULT", stdout);
        Assert.Contains("RESULT: FOUND 3 records", stderr);
        Assert.Contains("3 records match", stderr);
    }

    [Fact]
    public void Tsv_with_where_adds_the_where_fields_as_columns()
    {
        var (code, stdout, stderr) = game.Run("--type", "MISC", "--where", "Value = 250", "--tsv");
        Assert.True(code == 0, stdout + stderr);
        var rows = Lines(stdout);
        Assert.Equal("FormKey\tEditorID\tName\tType\tWinner\tValue", rows[0]);
        Assert.Equal($"{game.Gem}\tW_Gem\t\tMISC\tBase.esm\t250", rows[1]);
        Assert.Equal(2, rows.Length);
        (code, stdout, stderr) = game.Run("--type", "MISC", "--where", "Value = 7", "--tsv");
        Assert.Equal(1, code);
        Assert.Equal(["FormKey\tEditorID\tName\tType\tWinner\tValue"], Lines(stdout));
        Assert.Contains("RESULT: NOT FOUND (no MISC where Value = 7 in 2 plugins)", stderr);
    }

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

    [Fact]
    public void The_JSON_gives_lists_as_arrays_and_other_fields_as_one_text()
    {
        var (code, stdout, stderr) = game.Run("--type", "NPC_", "--fields", "Name,Keywords,Factions.Faction,Race", "--json");
        Assert.True(code == 0, stdout + stderr);
        using var doc = JsonDocument.Parse(stdout);
        var r = JsonShape.Exactly(doc.RootElement, "find --fields", "tool:string", "version:string", "query:string?",
            "type:string?", "where:array", "editorIdMatch:string?", "loadOrder:object", "matches:array", "listed:number", "total:number",
            "unread:array", "result:string", "exportFields:array");
        foreach (var m in r.GetProperty("matches").EnumerateArray())
            JsonShape.Exactly(m, "matches[]", "formKey:string", "editorId:string?", "name:string?", "type:string", "winner:string", "fields:object", "values:object");
        Assert.Equal(["Name", "Keywords", "Factions.Faction", "Race"], r.GetProperty("exportFields").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(3, r.GetProperty("total").GetInt32());
        Assert.Equal(3, r.GetProperty("listed").GetInt32());
        var boss = r.GetProperty("matches").EnumerateArray().Single(m => m.GetProperty("editorId").GetString() == "W_Boss").GetProperty("values");
        Assert.Equal("Big Boss", boss.GetProperty("Name").GetString());
        Assert.Equal(JsonValueKind.Array, boss.GetProperty("Keywords").ValueKind);
        Assert.Equal($"W_KeyOne [{game.KOne}]", boss.GetProperty("Keywords")[0].GetString());
        Assert.Equal(2, boss.GetProperty("Factions.Faction").GetArrayLength());
        Assert.Equal($"W_Race [{game.Race}]", boss.GetProperty("Race").GetString());
        var later = r.GetProperty("matches").EnumerateArray().Single(m => m.GetProperty("editorId").GetString() == "W_Later").GetProperty("values");
        Assert.Equal(JsonValueKind.Null, later.GetProperty("Race").ValueKind);        // no race: null
        Assert.Equal(0, later.GetProperty("Factions.Faction").GetArrayLength());       // no factions: an empty array
    }

    [Fact]
    public void The_plugin_alone_exports_the_records_it_holds()
    {
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", Path.Combine(game.Data, "A.esm"), "--type", "NPC_", "--fields", "Flags", "--tsv", "--quiet");
        Assert.True(code == 0, stdout + stderr);
        var rows = Lines(stdout);
        Assert.Equal(3, rows.Length);
        Assert.Contains(rows, r => r.StartsWith($"{game.Later}\tW_Later\tLater Boss\tNPC_\tA.esm\t", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, r => r.Contains("W_Plain", StringComparison.Ordinal));
    }

    [Fact]
    public void Bad_fields_and_option_mixes_are_refused_before_any_plugin_is_read()
    {
        var missing = Path.Combine(game.Dir, "no-such-data");
        (int, string, string) Bare(params string[] args) => ExeTests.RunSplit(["find", .. args, "--data", missing, "--quiet"]);
        var (code, _, stderr) = Bare("--fields", "Name");
        Assert.Equal(2, code);
        Assert.Contains("--fields needs --type <SIG>", stderr);
        (code, _, stderr) = Bare("--type", "MISC", "--fields", "Name,,Value");
        Assert.Equal(2, code);
        Assert.Contains("--fields needs field names separated by commas", stderr);
        (code, _, stderr) = Bare("--type", "MISC", "--fields", "Name;Value");
        Assert.Equal(2, code);
        Assert.Contains("--fields needs field names separated by commas", stderr);
        (code, _, stderr) = Bare("--type", "MISC", "--fields", "Nmae");
        Assert.Equal(2, code);
        Assert.Contains("MISC has no field \"Nmae\". Its fields: ", stderr);
        (code, _, stderr) = Bare("--type", "NPC_", "--fields", "Factions.Rnk");
        Assert.Equal(2, code);
        Assert.Contains("Factions has no part \"Rnk\". Its parts: Faction, Rank", stderr);
        (code, _, stderr) = Bare("--type", "MISC", "--fields", "Name", "--tsv", "--json");
        Assert.Equal(2, code);
        Assert.Contains("--tsv and --json", stderr);
        (code, _, stderr) = Bare("W_Coin", "--tsv");
        Assert.Equal(2, code);
        Assert.Contains("--tsv prints the records --where, --editorid-match or --fields list", stderr);
        (code, _, stderr) = Bare("W_Coin", "--type", "MISC", "--fields", "Name");
        Assert.Equal(2, code);
        Assert.Contains("--fields lists every record that matches; leave out the record (W_Coin)", stderr);
        (code, _, stderr) = Bare("--type", "MISC", "--fields", "Name", "--full");
        Assert.Equal(2, code);
        Assert.Contains("--full doesn't go with --fields", stderr);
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
    [Fact]
    public void An_export_lists_every_record_and_max_still_caps_it()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var p = Plugin.New("Many.esm", PluginStyle.Full, "test", "made-up plugin with many items");
        for (int i = 0; i < 120; i++) p.MiscItems.AddNew($"M_Item{i:D3}").Value = i;
        using (var g = new GameData(data)) PluginWriter.Write(p, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        var plugin = Path.Combine(data, "Many.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", plugin, "--type", "MISC", "--fields", "Value", "--tsv", "--quiet");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(121, stdout.Split('\n').Count(l => l.TrimEnd('\r').Length > 0));
        Assert.DoesNotContain("more", stderr);
        (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", plugin, "--type", "MISC", "--fields", "Value", "--quiet");
        Assert.Equal(120, stdout.Split('\n').Count(l => l.StartsWith("M_Item", StringComparison.Ordinal)));
        (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", plugin, "--type", "MISC", "--fields", "Value", "--tsv", "--max", "5", "--quiet");
        Assert.Equal(6, stdout.Split('\n').Count(l => l.TrimEnd('\r').Length > 0));
        Assert.Contains("... and 115 more (--max 0 lists them all)", stderr);
        Assert.Contains("RESULT: FOUND 120 records, 5 listed", stderr);
    }
}
