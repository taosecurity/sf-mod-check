// 0.37.0: diff said NO DIFFERENCES (1 noise) when two versions of a record differ only in something Mutagen doesn't read (a
// spell's MDOB, traversal flags 1 and 2, light layer bits, a REFL over 65,535 bytes), and find --versions showed such a REFL
// as empty. Each test runs the built program.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class DiffStoredTests
{
    internal static byte[] Id(uint id) => BitConverter.GetBytes(id);

    static byte[] Traversal(uint flags) => Game.Traversal(flags, 0x801);

    internal static byte[] Field(string sig, int version) => (sig, version) switch
    {
        ("MDOB" or "OPDS", 1) => Id(0x00000801),
        ("MDOB" or "OPDS", _) => Id(0x00000802),
        ("XTV2", 1) => [.. Traversal(0), .. Traversal(0)],
        ("XTV2", _) => [.. Traversal(0), .. Traversal(2)],
        ("XLLD", 1) => Id(1),
        ("XLLD", _) => Id(15),
        _ => Game.Refl(76000, (byte)(version + 6)),
    };

    internal static void Records(PatchLinksTests.Builder b)
    {
        b.Mod.Keywords.AddNew("K0"); b.Mod.Keywords.AddNew("K1");
        b.Top<Spell>("B_Spell"); b.Top<Hazard>("B_Hazard"); b.Top<WeatherSetting>("B_Weather");
        b.Ref();
    }

    /// <summary>Builds a version of the mod in the Data folder and moves it out, under this name.</summary>
    internal static string Version(Game game, int version, Action<PatchLinksTests.Builder> build, string[]? masters, string name = "Mod.esm", params (string Record, string Sig, Func<uint, byte[]> Data)[] bytes)
    {
        game.Mod(name, PluginStyle.Full, build, masters, bytes);
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(game.Dir, $"v{version}")).FullName, name);
        File.Move(Path.Combine(game.Data, name), path);
        return path;
    }

    static (int Code, string Result, JsonElement Plugin, string Text) Diff(Game game, string old, string now, string? data = null)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit(["diff", old, now, "--data", data ?? game.Data]);
        var json = Path.Combine(game.Dir, "diff.json");
        ExeTests.RunSplit(["diff", old, now, "--data", data ?? game.Data, "--json", "--out", json]);
        Assert.True(File.Exists(json), stdout + stderr);
        return (code, ExeTests.ResultLine(stdout), JsonDocument.Parse(File.ReadAllText(json)).RootElement.GetProperty("plugins")[0].Clone(), stdout);
    }

    [Theory]
    [InlineData("B_Hazard", "OPDS", "HAZD", "OPDS", "OPDS: changed: 01080000 -> 02080000")]
    public void A_change_mutagen_doesnt_read_is_a_difference(string record, string sig, string type, string field, string detail)
    {
        using var game = new Game();
        var old = Version(game, 1, Records, null, bytes: (record, sig, _ => Field(sig, 1)));
        var now = Version(game, 2, Records, null, bytes: (record, sig, _ => Field(sig, 2)));
        var (code, result, plugin, text) = Diff(game, old, now);
        Assert.True(code == 1, text);
        Assert.Contains("RESULT: DIFFERENCES", result);
        Assert.Contains("1 changed, 0 renumbered, 0 noise", result);
        var changed = Assert.Single(plugin.GetProperty("changed").EnumerateArray());
        Assert.Equal(type, changed.GetProperty("type").GetString());
        Assert.Equal([field], changed.GetProperty("fields").EnumerateArray().Select(f => f.GetString()));
        Assert.Contains("      " + detail, text.Replace("\r", "").Split('\n'));
    }

    [Fact]
    public void A_field_mutagen_doesnt_know_that_came_or_went_is_a_difference()
    {
        using var game = new Game();
        var without = Version(game, 1, Records, null);
        var with = Version(game, 2, Records, null, bytes: [("B_Spell", "MDOB", _ => Id(0x801)), ("B_Weather", "REFL", _ => Game.Refl(76000, 7))]);
        var (code, _, _, text) = Diff(game, without, with);
        Assert.True(code == 1, text);
        Assert.Contains("MDOB: added: 01080000", text);
        Assert.Contains("REFL: added: 76024 bytes, from byte 0: 42455448", text);
        Assert.DoesNotContain("[]", text);
        (code, _, _, text) = Diff(game, with, without);
        Assert.True(code == 1, text);
        Assert.Contains("MDOB: removed: 01080000", text);
        Assert.Contains("REFL: removed: 76024 bytes", text);
        Assert.DoesNotContain("[]", text);
    }

    /// <summary>The same number that is another record is a change, though the bytes of the field are equal.</summary>
    [Fact]
    public void The_same_number_for_another_record_is_a_difference()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        void Build(PatchLinksTests.Builder b) { Records(b); b.Mod.Spells.First().Description = "x"; }
        var old = Version(game, 1, Build, null, bytes: ("B_Spell", "MDOB", _ => Id(0x01000801)));   // its own record
        var now = Version(game, 2, Records, ["Extra.esm"], bytes: ("B_Spell", "MDOB", _ => Id(0x01000801)));   // Extra.esm's
        var (code, _, plugin, text) = Diff(game, old, now);
        Assert.True(code == 1, text);
        Assert.Contains("MDOB", Assert.Single(plugin.GetProperty("changed").EnumerateArray()).GetProperty("fields").EnumerateArray().Select(f => f.GetString()));
    }

}
