// 0.37.0: what `copy` prints: --json has every fact of the text report, and the text report counts the records of a long list
// instead of naming each. Made-up plugins, as in CopyCommandTests.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class CopyReportTests
{
    static readonly string[] Keys = ["tool:string", "version:string", "input:string", "into:string?", "out:string", "asNew:bool", "copied:array", "stays:array", "leftOut:array",
        "masters:array", "proof:object", "warnings:array", "kept:bool", "result:string", "exitCode:number"];
    static readonly string[] CopiedKeys = ["type:string", "editorId:string?", "formKey:string", "newEditorId:string?", "newFormKey:string?", "broughtAlong:bool", "linksRenumbered:number", "linksToCopies:number"];

    /// <summary>The object on stdout, which has exactly the keys every run has and these ones.</summary>
    static JsonElement Parse(string stdout, params string[] more)
    {
        var root = JsonShape.Exactly(JsonDocument.Parse(stdout).RootElement, "copy", [.. Keys, .. more]);
        Assert.Equal("sf-mod-check copy", root.GetProperty("tool").GetString());
        foreach (var r in root.GetProperty("copied").EnumerateArray()) JsonShape.Exactly(r, "copied", CopiedKeys);
        foreach (var r in root.GetProperty("stays").EnumerateArray()) JsonShape.Exactly(r, "stays", "type:string", "editorId:string?", "formKey:string");
        foreach (var r in root.GetProperty("leftOut").EnumerateArray()) JsonShape.Exactly(r, "leftOut", "type:string", "editorId:string?", "formKey:string", "reason:string");
        foreach (var m in root.GetProperty("masters").EnumerateArray()) JsonShape.Exactly(m, "masters", "name:string", "reason:string?");
        foreach (var p in root.GetProperty("proof").EnumerateObject()) JsonShape.Exactly(p.Value, p.Name, "passed:bool", "reason:string");
        return root;
    }
    static (string Result, int Exit, bool Kept) End(JsonElement root) => (root.GetProperty("result").GetString()!, root.GetProperty("exitCode").GetInt32(), root.GetProperty("kept").GetBoolean());
    static JsonElement Of(JsonElement root, string list, string edid) => root.GetProperty(list).EnumerateArray().Single(r => r.GetProperty("editorId").GetString() == edid);
    static string? Text(JsonElement o, string key) => o.GetProperty(key).GetString();
    static string[] Names(JsonElement root, string list, string key) => root.GetProperty(list).EnumerateArray().Select(m => Text(m, key)!).ToArray();

    [Fact]
    public void Json_has_the_copies_the_records_left_out_and_the_masters()
    {
        using var game = Made();
        var (code, stdout, stderr) = Copy(game, "--record", "B_Misc", "--record", "M_Box", "--json");
        Assert.Equal((2, ""), (code, stderr));
        var root = Parse(stdout);
        Assert.Equal(("incomplete", 2, true), End(root));
        Assert.Equal((Path.Combine(game.Data, "Mod.esm"), New(game)), (Text(root, "input"), Text(root, "out")));
        var misc = Assert.Single(root.GetProperty("copied").EnumerateArray());
        Assert.Equal(("MISC", "B_Misc", null, null), (Text(misc, "type"), Text(misc, "editorId"), Text(misc, "newEditorId"), Text(misc, "newFormKey")));
        Assert.EndsWith(":Base.esm", Text(misc, "formKey"));
        Assert.Equal((false, 3, 0), (misc.GetProperty("broughtAlong").GetBoolean(), misc.GetProperty("linksRenumbered").GetInt32(), misc.GetProperty("linksToCopies").GetInt32()));
        Assert.StartsWith("its OBTS field seems to link to 000802:Mod.esm", Text(Of(root, "leftOut", "M_Box"), "reason"));
        Assert.Equal(["Base.esm", "Small2.esm", "Mod.esm"], Names(root, "masters", "name"));
        Assert.All(Names(root, "masters", "reason"), r => Assert.StartsWith("MISC B_Misc [", r));
        Assert.Equal(["copies", "gap", "check"], root.GetProperty("proof").EnumerateObject().Select(p => p.Name));
        Assert.All(root.GetProperty("proof").EnumerateObject(), p => Assert.True(p.Value.GetProperty("passed").GetBoolean()));
    }

    [Fact]
    public void Json_has_the_new_IDs_and_the_parents()
    {
        using var game = World();
        var (code, stdout, stderr) = Copy(game, "--record", "M_Stays", "--as-new", "--prefix", "N_", "--json");
        Assert.Equal((0, ""), (code, stderr));
        var root = Parse(stdout);
        Assert.Equal(("kept", 0, true), End(root));
        Assert.True(root.GetProperty("asNew").GetBoolean());
        var made = Of(root, "copied", "M_Stays");
        Assert.Equal(("N_M_Stays", "000800:New.esm", false), (Text(made, "newEditorId"), Text(made, "newFormKey"), made.GetProperty("broughtAlong").GetBoolean()));
        Assert.Equal(0x800u, Record(New(game), "N_M_Stays").FormId & 0xFFFFFF);
        var cell = Of(root, "copied", "M_Cell");
        Assert.Equal((null, null, true), (Text(cell, "newEditorId"), Text(cell, "newFormKey"), cell.GetProperty("broughtAlong").GetBoolean()));
    }

    [Fact]
    public void Json_has_what_stays_in_the_into_plugin()
    {
        using var game = World();
        var mine = Path.Combine(game.Data, "Mine.esm");
        var (code, stdout, stderr) = Copy(game, "--record", "M_Ref");
        Assert.True(code == 0, stdout + stderr);
        File.Move(New(game), mine);
        (code, stdout, stderr) = Copy(game, "--into", mine, "--record", "M_Stays", "--json");
        Assert.Equal((0, ""), (code, stderr));
        var root = Parse(stdout);
        Assert.Equal(mine, Text(root, "into"));
        Assert.Equal(["M_Cell"], Names(root, "stays", "editorId"));
        Assert.Equal(["M_Stays"], Names(root, "copied", "editorId"));
        Assert.All(root.GetProperty("masters").EnumerateArray(), m => Assert.Null(Text(m, "reason")));   // it has them all already
        Assert.Equal(["copies", "diff", "gap", "check"], root.GetProperty("proof").EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public void Json_says_why_nothing_was_kept()
    {
        using var game = Made();
        var root = Parse(Copy(game, "--record", "M_Box", "--json").Stdout, "error:string");
        Assert.Equal(("not kept", 2, false), End(root));
        Assert.Equal("none of the 1 record can be copied, so no file was written", Text(root, "error"));
        Assert.Equal(["M_Box"], Names(root, "leftOut", "editorId"));

        root = Parse(Copy(game, "--record", "M_Nothing", "--json").Stdout, "error:string", "fix:string");
        Assert.Equal(("refused", 2, false), End(root));
        Assert.StartsWith("Mod.esm holds no ", Text(root, "error"));
        Assert.StartsWith("Check the name with ", Text(root, "fix"));
        Assert.Equal(New(game), Text(root, "out"));

        root = Parse(Copy(game, "--json").Stdout, "error:string");
        Assert.Equal(("cannot run", 2, false), End(root));
        Assert.StartsWith("bad arguments: name at least one record", Text(root, "error"));

        EditProof.CorruptForTest = bytes => { bytes[24 + 6 + 4]++; return bytes; };
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = CopyCommand.Run(Args(game, "--record", "M_Sword", "--json"), "0", "", stdout, stderr);
            Assert.Equal((1, ""), (code, stderr.ToString()));
            root = Parse(stdout.ToString(), "error:string");
        }
        finally { EditProof.CorruptForTest = null; }
        Assert.Equal(("not kept", 1, false), End(root));
        Assert.StartsWith("the copies proof failed: the header counts ", Text(root, "error"));
        Assert.False(root.GetProperty("proof").GetProperty("copies").GetProperty("passed").GetBoolean());
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>Up to 20 copied records are named one by one; more are counted by type, and the log and --json have each.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(21)]
    public void Many_copies_are_counted_by_type(int keywords)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Fill(keywords));
        var log = Path.Combine(game.Dir, "log.txt");
        var (code, stdout, stderr) = Copy(game, [.. Enumerable.Range(0, keywords).SelectMany(i => new[] { "--record", $"Mod_K{i}" }), "--log", log]);
        Assert.True(code == 0, stdout + stderr);
        var copied = stdout.Split('\n').Where(l => l.StartsWith("copied ")).ToList();
        if (keywords == 20)
        {
            Assert.Equal(20, copied.Count);
            Assert.DoesNotContain("names every one", stdout);
            return;
        }
        Assert.Matches(@"^copied 21 KYWD: KYWD Mod_K0 \[000800:Mod\.esm\], KYWD Mod_K1 \[\w{6}:Mod\.esm\], KYWD Mod_K2 \[\w{6}:Mod\.esm\] and 18 more\r?$", Assert.Single(copied));
        Assert.Contains("\n  (--json or --log names every one)", stdout);
        Assert.Equal(21, File.ReadLines(log).Count(l => l.Contains("copied KYWD Mod_K")));
    }

    /// <summary>More than 20 records left out are counted by reason, and what belongs to a left-out record is one reason.</summary>
    [Fact]
    public void Many_left_out_records_are_counted_by_reason()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            var outside = new Cell(b.Mod) { EditorID = "M_Outside", Grid = new CellGrid { Point = new P2Int(0, 0) } };
            for (int i = 0; i < 20; i++) outside.Temporary.Add(new PlacedObject(b.Mod) { EditorID = $"M_Ref{i}", Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")) });
            b.Mod.Worldspaces.AddNew("M_World").SubCells.Add(new WorldspaceBlock { GroupType = GroupTypeEnum.ExteriorCellBlock, Items = new ExtendedList<WorldspaceSubBlock> {
                new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = new ExtendedList<Cell> { outside } } } });
        });
        var (code, stdout, stderr) = Copy(game, "--record", "M_Outside", "--with-children", "--record", "Mod_K0", "--as-new", "--prefix", "N_");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: INCOMPLETE (1 of 22 records copied, 1 of them as new, 21 left out; ", ExeTests.ResultLine(stdout));
        var left = stdout.Split('\n').Where(l => l.StartsWith("NOT COPIED: ")).ToList();
        Assert.Equal(2, left.Count);
        Assert.StartsWith("NOT COPIED: 1 record, because it is an exterior cell, and its place in the worldspace is taken by the cell itself: CELL M_Outside [", left[1]);
        Assert.Matches(@"^NOT COPIED: 20 records, because each belongs to a record that isn't copied: REFR M_Ref0 \[.* and 17 more\r?$", left[0]);   // the largest first
        Assert.Contains("\ncopied KYWD Mod_K0 [", stdout);
    }
}
