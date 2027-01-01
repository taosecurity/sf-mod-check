// sf-mod-check 0.40.0: what `copy` did wrong on records of real mods (the count of 2026-12-27), each made again in a small plugin.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using static SfModCheck.Tests.CopyCommandTests;

namespace SfModCheck.Tests;

public class CopyRealModTests
{
    static void Kept(Game game, string record, params string[] more)
    {
        var (code, stdout, stderr) = Copy(game, ["--record", record, .. more]);
        Assert.True(code == 0, stdout + stderr);
        Assert.True(File.Exists(New(game)));
    }

    /// <summary>Weather mods store a climate's times without the last one, and Mutagen can read that value in neither file.</summary>
    [Fact]
    public void A_value_that_neither_version_holds_is_no_difference()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.Climates.AddNew("M_Sky"), null, ("M_Sky", "TNAM", _ => [36, 48, 108, 120, 0]));
        Kept(game, "M_Sky");
    }

    /// <summary>0.43.0: the same of a climate with a record behind it, as in Starfield.esm. Mutagen reads the last time from that record's first byte there, and the
    /// copy has nothing behind it.</summary>
    [Theory]
    [InlineData]
    [InlineData("--as-new", "--prefix", "Bej_")]
    public void A_climate_is_copied_from_the_middle_of_a_plugin(params string[] more)
    {
        using var game = new Game();
        byte[] times = [36, 48, 108, 120, 0];
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Mod.Climates.AddNew("M_Sky"); b.Mod.Climates.AddNew("M_Sky2"); }, null, ("M_Sky", "TNAM", _ => times), ("M_Sky2", "TNAM", _ => times));
        Kept(game, "M_Sky", more);
        Assert.Equal(times, Records(New(game)).Single().Subrecords().Single(f => f.Sig == "TNAM").Data);
    }

    /// <summary>A weapon mod's aim model that ends early, copied as a new record: it can't be copied in memory with the values it lacks.</summary>
    [Fact]
    public void A_new_record_is_made_from_one_that_ends_early()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.AimModels.AddNew("M_Aim"), null, ("M_Aim", "ANAM", _ => [.. Enumerable.Range(1, 16).SelectMany(i => BitConverter.GetBytes((float)i))]));
        Kept(game, "M_Aim");
        File.Delete(New(game));
        Kept(game, "M_Aim", "--as-new", "--prefix", "Bej_");
        Assert.Equal(["Bej_M_Aim"], Records(New(game)).Select(PatchLinksTests.Edid));
    }

    [Fact]
    public void A_record_with_a_component_mutagen_doesnt_know_is_copied()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.MiscItems.AddNew("M_Part"), null,
            ("M_Part", "BFCE", _ => []), ("M_Part", "BFCB", _ => [.. "BejMadeUp_Component"u8, 0]));
        Kept(game, "M_Part");
    }

    /// <summary>An effect sequence's list of types holds bytes that are the number of one of the mod's own records by chance. The masters
    /// that the copy doesn't need go, so that number would name another plugin's record.</summary>
    [Fact]
    public void A_number_in_reflection_data_that_is_no_link_is_no_difference()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Mod.Keywords.AddNew("X_Keyword"));
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, 0x801), StarfieldRelease.Starfield) { EditorID = "M_Target" });
            b.Mod.WeatherSettings.AddNew("M_Weather");
        }, ["Extra.esm"], ("M_Weather", "REFL", own => [.. Game.Refl(40, 9), .. Id(own | 0x801), .. Game.Refl(76_000, 9)[Game.Refl(44, 9).Length..]]));   // Mutagen reads one this large as empty
        Kept(game, "M_Weather");
        Assert.True(Record(New(game), "M_Weather").Subrecords().Single(s => s.Sig == "REFL").Data.Length > 75_000);
    }

    /// <summary>The check above drops a difference only in a field the record has: other names stand for a difference of their own.</summary>
    [Fact]
    public void A_difference_that_is_no_field_of_the_record_isnt_dropped()
    {
        (string, byte[])[] fields = [("EDID", [0]), ("REFL", Game.Refl(40, 9))];
        Assert.True(CopyProof.LinksKnown("WTHS", fields, "REFL"));
        Assert.False(CopyProof.LinksKnown("WTHS", fields, "XTV2"));
        Assert.False(CopyProof.LinksKnown("REFR", [("XTV2", new byte[28])], ItmFields.TraversalFlags));
    }

    /// <summary>A light plugin whose own records have the place after all its masters as their first two digits, not after the full ones.</summary>
    [Fact]
    public void A_light_plugins_own_records_are_found_when_a_tool_numbered_them_after_all_masters()
    {
        using var game = new Game();
        game.Mod("Small.esm", PluginStyle.Light, b => b.Mod.Keywords.AddNew("S_Keyword"));
        game.Mod("Mod.esm", PluginStyle.Light, b => b.Mod.MiscItems.AddNew("M_Sword").Value = 3, ["Small.esm"]);
        var path = Path.Combine(game.Data, "Mod.esm");
        var (bytes, record) = (File.ReadAllBytes(path), Record(path, "M_Sword"));
        Id(0x02000000 | record.FormId & 0xFFF).CopyTo(bytes, bytes.AsSpan().IndexOf(record.Bytes) + 12);
        File.WriteAllBytes(path, bytes);
        Kept(game, "M_Sword");
    }

    /// <summary>The records that can be copied are, and the other one is named: a script property without its value, and the navmesh map.</summary>
    [Theory]
    [InlineData("ACTI M_Bowl [", "]: Mutagen can't read it (")]
    [InlineData("NAVI M_Map [", "]: it is the game's navmesh map, which no copy can keep right; the Creation Kit makes the map when it saves a navmesh")]
    public void A_record_that_cant_be_copied_is_left_out_and_the_others_are_copied(string record, string why)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Mod.MiscItems.AddNew("M_Sword").Value = 3;
            if (record.StartsWith("ACTI", StringComparison.Ordinal)) b.Mod.Activators.AddNew("M_Bowl"); else b.Mod.NavigationMeshInfoMaps.AddNew("M_Map");
        }, null, record.StartsWith("ACTI", StringComparison.Ordinal) ? [("M_Bowl", "VMAD", _ => [6, 0, 2, 0, 1, 0, 1, 0, (byte)'S', 0, 1, 0, 1, 0, (byte)'p', 5, 1])] : []);
        var (code, stdout, stderr) = Copy(game, "--record", record.Split(' ')[1], "--record", "M_Sword");
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("NOT COPIED: " + record, stdout);
        Assert.Contains(why, stdout);
        Assert.StartsWith("RESULT: INCOMPLETE (1 of 2 records copied, 1 left out; 3 proofs passed", ExeTests.ResultLine(stdout));
        Assert.Equal(["M_Sword"], Records(New(game)).Select(PatchLinksTests.Edid));
    }

    /// <summary>One value longer than System.Text.Json takes (166,666,666 characters), as the raw entries of a navmesh map are.</summary>
    [Fact]
    public void A_result_too_large_for_json_says_what_to_do()
    {
        var e = Assert.ThrowsAny<Exception>(() => FindCommand.Fitting(() => new System.Text.Json.Nodes.JsonObject { ["value"] = new string('x', 170_000_000) }.ToJsonString()));
        Assert.Equal("the result is too large for JSON. Run it again without --json and save the text output, or ask for less with --max or --type", e.Message);
        Assert.Equal("a", FindCommand.Fitting(() => "a"));
    }
}
