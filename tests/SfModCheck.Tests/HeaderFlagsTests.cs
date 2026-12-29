// 0.42.0: `edit --add-to` and `--remove-from "MajorRecordFlagsRaw=<flag>"` change a flag in a record's header (HeaderFlags.cs). Made-up plugins; the changes
// were first made again as released mods have them.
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

public class HeaderFlagsTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");

    static Game Mod(Action<PatchLinksTests.Builder>? more = null)
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            b.Ref().Position = new P3Float(1, 2, 3);
            b.Top<LoadScreen>("B_Screen");
            b.Mod.MiscItems.AddNew("M_One").Weight = 1;
            b.Mod.MiscItems.AddNew("M_Two").MajorRecordFlagsRaw = 0x800;
            b.Mod.Globals.Add(new Global(b.Mod) { EditorID = "M_Global", Data = 1, MajorRecordFlagsRaw = 0x40 });
            more?.Invoke(b);
        });
        return game;
    }

    static string No(Game game, params string[] args)
    {
        var (code, stdout, stderr) = EditListFixTests.Edit(game, args);
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED") && !File.Exists(New(game)), stdout + stderr);
        return stderr;
    }

    /// <summary>Only the flag's bit in the record's header changes, and the other way round it comes back.</summary>
    [Theory]
    [InlineData("REFR", "B_Ref", "add-to", "Initially Disabled", 0x800u, "Initially Disabled added, now Initially Disabled")]
    [InlineData("REFR", "B_Ref", "add-to", "0x8000", 0x8000u, "0x8000 added, now 0x8000")]
    [InlineData("MISC", "M_Two", "add-to", "pack-in use only", 0x2800u, "Pack-In Use Only added, now Calc From Components, Pack-In Use Only")]
    [InlineData("MISC", "M_Two", "remove-from", "2048", 0u, "Calc From Components taken out, now none")]
    [InlineData("GLOB", "M_Global", "remove-from", "Constant", 0u, "Constant taken out, now none")]
    [InlineData("LSCR", "B_Screen", "add-to", "Displays In Main Menu", 0x400u, "Displays In Main Menu added, now Displays In Main Menu")]   // the bit is Persistent in a placed object only
    public void Only_the_flag_changes(string type, string record, string option, string flag, uint flags, string said)
    {
        using var game = Mod();
        string[] its = ["--type", type, "--where", $"EditorID = {record}"];
        var stdout = EditListFixTests.Ok(game, [.. its, "--" + option, $"MajorRecordFlagsRaw={flag}"]);
        Assert.Contains($"{record} [", stdout);
        Assert.Contains($"]: MajorRecordFlagsRaw: {said}{Environment.NewLine}", stdout);
        var (old, now) = (File.ReadAllBytes(Input(game)), File.ReadAllBytes(New(game)));
        var at = (int)PluginEdit.Layout(old).Records.Single(r => RecordIndex.EditorId(PluginEdit.Body(old, r)) == record).Offset + 8;
        Assert.NotEqual(flags, BitConverter.ToUInt32(old, at));
        BitConverter.GetBytes(flags).CopyTo(old, at);
        Assert.Equal(old, now);
    }

    /// <summary>A wrong flag in the new file's header is found by the proof, and nothing is kept.</summary>
    [Fact]
    public void A_flag_that_is_written_wrong_isnt_kept()
    {
        using var game = Mod();
        EditProof.CorruptForTest = b =>
        {
            b[PluginEdit.Layout(b).Records.Single(r => RecordIndex.EditorId(PluginEdit.Body(b, r)) == "M_Two").Offset + 9] ^= 8;
            return b;
        };
        try
        {
            var (code, stdout, _) = EditListFixTests.Edit(game, "--type", "MISC", "--where", "EditorID = M_Two", "--add-to", "MajorRecordFlagsRaw=0x2000");
            Assert.Equal(1, code);
            Assert.Contains("proof diff: FAILED: MISC M_Two [", stdout);
            Assert.Contains("'s record header changed", stdout);
        }
        finally { EditProof.CorruptForTest = null; }
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>Several flags and a field of one record change in one run, in any order, and a record that has the flag already stays.</summary>
    [Theory]
    [InlineData("--add-to", "MajorRecordFlagsRaw=0x2000", "--set", "Weight=5", "--add-to", "MajorRecordFlagsRaw=0x4", "--set", "ShortName=Cup")]
    [InlineData("--set", "Weight=5", "--set", "ShortName=Cup", "--add-to", "MajorRecordFlagsRaw=0x4", "--add-to", "MajorRecordFlagsRaw=0x2000")]
    public void Flags_and_fields_change_together(params string[] changes)
    {
        using var game = Mod();
        EditListFixTests.Ok(game, ["--type", "MISC", "--where", "EditorID = M_One", .. changes]);
        using (var g = new GameData(game.Data))
        {
            g.Open("Base.esm");
            using var mod = g.OpenPlugin(New(game));
            var item = mod.MiscItems.Single(m => m.EditorID == "M_One");
            Assert.Equal((0x2004, 5f, "Cup"), (item.MajorRecordFlagsRaw, item.Weight, item.ShortName?.String));
        }
        File.Delete(New(game));
        Assert.Contains("already so: 1 of the records chosen", EditListFixTests.Ok(game, "--type", "MISC", "--add-to", "MajorRecordFlagsRaw=0x800"));
        File.Delete(New(game));
        Assert.Contains("is so already", No(game, "--type", "MISC", "--where", "EditorID = M_One", "--remove-from", "MajorRecordFlagsRaw=0x800"));
    }

    [Fact]
    public void The_report_as_json_has_the_flags_name()
    {
        using var game = Mod();
        var edit = JsonDocument.Parse(EditListFixTests.Edit(game, "--json", "--type", "MISC", "--where", "EditorID = M_Two", "--add-to", "MajorRecordFlagsRaw=0x4", "--remove-from", "MajorRecordFlagsRaw=0x800").Stdout).RootElement.GetProperty("edits");
        Assert.Equal([("add-to", null, "0x4"), ("remove-from", "Calc From Components", null)], edit.EnumerateArray().Select(e => (e.GetProperty("edit").GetString(), e.GetProperty("oldValue").GetString(), e.GetProperty("newValue").GetString())));
    }

    [Fact]
    public void A_flag_goes_into_a_plugin_of_overrides()
    {
        using var game = Mod();
        EditListFixTests.Ok(game, "--type", "REFR", "--as-overrides", "--add-to", "MajorRecordFlagsRaw=Initially Disabled");
        Assert.Equal(0x800u, Record(New(game), "B_Ref").Flags);
    }

    [Theory]
    [InlineData("REFR", "Persistent", "--add-to can't change a record's flag Persistent.", "edit --persistent on|off <reference> changes it")]
    [InlineData("ACHR", "0x400", "--add-to can't change a record's flag Persistent.", "edit --persistent on|off <reference> changes it")]
    [InlineData("CELL", "Persistent", "--add-to can't change a record's flag Persistent.", "the one cell that holds a world's persistent references")]
    [InlineData("MISC", "Deleted", "--add-to can't change a record's flag Deleted.", "edit --remove takes a record out of the plugin, and `sf-mod-check clean`")]
    [InlineData("MISC", "0x40000", "--add-to can't change a record's flag Compressed.", "It says how the record is stored")]
    [InlineData("QUST", "Partial Form", "--add-to can't change a record's flag Partial Form.", "leaves fields to its master")]
    [InlineData("MISC", "0x4000", "--add-to can't change a record's flag Partial Form.", "leaves fields to its master")]
    [InlineData("MISC", "Nice", "\"Nice\" isn't one flag of MISC's MajorRecordFlagsRaw.", "Give one flag, by its number, such as 0x800, or by its name: Calc From Components (0x800), Pack-In Use Only (0x2000).")]
    [InlineData("MISC", "0", "\"0\" isn't one flag of", "Give one flag")]
    [InlineData("MISC", "0x2800", "\"0x2800\" isn't one flag of", "Give one flag")]
    [InlineData("MISC", "0x100000000", "\"0x100000000\" isn't one flag of", "Give one flag")]
    [InlineData("KEYM", "0x", "\"0x\" isn't one flag of", "Give one flag")]
    [InlineData("KYWD", "Nice", "\"Nice\" isn't one flag of KYWD's MajorRecordFlagsRaw.", "Give one flag, by its number, such as 0x800.")]
    public void A_flag_that_cant_change_is_refused(string type, string flag, string why, string fix)
    {
        using var game = Mod();
        var said = No(game, "--type", type, "--add-to", $"MajorRecordFlagsRaw={flag}");
        Assert.Contains(why, said);
        Assert.Contains(fix, said);
    }

    [Fact]
    public void A_flag_named_twice_is_refused()
    {
        using var game = Mod();
        Assert.Contains("Calc From Components is named twice for MISC's MajorRecordFlagsRaw.", No(game, "--type", "MISC", "--add-to", "MajorRecordFlagsRaw=0x800", "--remove-from", "majorrecordflagsraw=Calc From Components"));
    }

    /// <summary>Every type whose flag 0x400 is called Persistent names the option that moves the reference too.</summary>
    [Fact]
    public void Every_placed_type_keeps_its_persistent_flag()
    {
        var types = FindWhere.Types.Value.Keys.Where(t => RecordFlagNames.Of(t, 0x400) == "Persistent").ToList();
        Assert.Equal(Clean.RefSigs.Append("CELL").Order(), types.Order());
    }
}
