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
    [InlineData("B_Spell", "MDOB", "SPEL", "MDOB", "MDOB: changed: 01080000 -> 02080000")]
    [InlineData("B_Hazard", "OPDS", "HAZD", "OPDS", "OPDS: changed: 01080000 -> 02080000")]
    [InlineData("B_Ref", "XTV2", "REFR", "XTV2 traversal flags", "XTV2 traversal flags: changed: 0x0 0x0 -> 0x0 0x2")]
    [InlineData("B_Ref", "XLLD", "REFR", "XLLD", "XLLD: changed: 01000000 -> 0F000000")]
    [InlineData("B_Weather", "REFL", "WTHS", "REFL", "REFL: changed: 76024 bytes, from byte 24: 07070707070707070707070707070707... (75,984 more bytes) -> 76024 bytes, from byte 24: 08080808080808080808080808080808... (75,984 more bytes)")]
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

    /// <summary>A change Mutagen reads doesn't hide one it doesn't.</summary>
    [Fact]
    public void Both_kinds_of_change_in_one_record_are_listed()
    {
        using var game = new Game();
        var old = Version(game, 1, Records, null, bytes: ("B_Spell", "MDOB", _ => Id(0x801)));
        var now = Version(game, 2, b => { Records(b); b.Mod.Spells.First().Name = "Other"; }, null,
            bytes: ("B_Spell", "MDOB", _ => Id(0x802)));
        var (code, _, plugin, text) = Diff(game, old, now);
        Assert.True(code == 1, text);
        Assert.Equal(["Name", "MDOB"], Assert.Single(plugin.GetProperty("changed").EnumerateArray()).GetProperty("fields").EnumerateArray().Select(f => f.GetString()));
    }

    /// <summary>What README calls noise stays noise: another number for the same link after a master was added, and
    /// another place in the record.</summary>
    [Fact]
    public void Another_number_for_the_same_record_and_another_place_stay_noise()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        var old = Version(game, 1, Records, null, bytes: [("B_Spell", "MDOB", own => Id(own | 0x801)), ("B_Ref", "XTV2", _ => Traversal(2)), ("B_Weather", "REFL", _ => Game.Refl(76000, 7))]);
        var now = Version(game, 2, Records, ["Extra.esm"], bytes: [("B_Spell", "MDOB", own => Id(own | 0x801)), ("B_Ref", "XTV2", _ => Traversal(2)), ("B_Weather", "REFL", _ => Game.Refl(76000, 7))]);
        Last(now, "B_Weather", "REFL");
        Last(now, "B_Ref", "XTV2");
        var (_, _, plugin, text) = Diff(game, old, now);
        Assert.Contains("master added: Extra.esm", text);
        Assert.Empty(plugin.GetProperty("changed").EnumerateArray());
        Assert.Contains(", 0 changed, 0 renumbered, ", ExeTests.ResultLine(text));
        Assert.Matches("SPEL .*1 noise", text);
        Assert.Matches("REFR .*1 noise", text);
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

    /// <summary>Two versions with other file names: a link to an own record is the same one.</summary>
    [Fact]
    public void A_link_to_an_own_record_is_the_same_in_a_renamed_plugin()
    {
        using var game = new Game();
        var old = Version(game, 1, Records, null, "Mod-1.esm", ("B_Spell", "MDOB", own => Id(own | 0x801)));
        var now = Version(game, 2, Records, null, "Mod-2.esm", ("B_Spell", "MDOB", own => Id(own | 0x801)));
        Last(now, "B_Spell", "MDOB");
        var (code, result, _, text) = Diff(game, old, now);
        Assert.True(code == 0, text);
        Assert.Contains("1 noise", result);
    }

    /// <summary>diff goes on without a master, and still sees such a change.</summary>
    [Fact]
    public void A_missing_master_doesnt_hide_the_change()
    {
        using var game = new Game();
        var old = Version(game, 1, Records, null, bytes: ("B_Spell", "MDOB", _ => Id(0x801)));
        var now = Version(game, 2, Records, null, bytes: ("B_Spell", "MDOB", _ => Id(0x802)));
        var (code, _, _, text) = Diff(game, old, now, Directory.CreateDirectory(Path.Combine(game.Dir, "empty")).FullName);
        Assert.True(code == 1, text);
        Assert.Contains("MDOB: changed: 01080000 -> 02080000", text);
    }

    /// <summary>A record whose fields can't be read to the end is never called the same.</summary>
    [Fact]
    public void A_damaged_record_is_named_as_not_compared()
    {
        using var game = new Game();
        var old = Version(game, 1, Records, null);
        game.Mod("Mod.esm", PluginStyle.Full, Records);
        game.Damage("Mod.esm", "B_Spell");
        var (code, _, plugin, text) = Diff(game, old, Path.Combine(game.Data, "Mod.esm"));
        Assert.True(code == 1, text);
        Assert.Contains("stored fields can't be read", Assert.Single(plugin.GetProperty("changed").EnumerateArray()).GetProperty("not_compared").GetString());
    }

    [Fact]
    public void Find_versions_shows_a_large_reflection_field_and_a_field_mutagen_doesnt_know()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, Records, null, ("B_Weather", "REFL", _ => Game.Refl(76000, 7)), ("B_Spell", "MDOB", _ => Id(0x801)));
        game.Mod("Late.esm", PluginStyle.Full, b => { Records(b); b.Top<MiscItem>("B_Misc").Keywords = [new FormLink<IKeywordGetter>(new FormKey(ModKey.FromFileName("Early.esm"), 0x800))]; }, ["Early.esm"],
            ("B_Weather", "REFL", _ => Game.Refl(76000, 9)), ("B_Spell", "MDOB", _ => Id(0x801)));
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*Early.esm", "*Late.esm"]);
        string Find(string record, params string[] more)
        {
            var (code, stdout, stderr) = ExeTests.RunSplit(["find", record, "--versions", "--data", game.Data, "--plugins", txt, .. more]);
            Assert.True(code == 0, stdout + stderr);
            return stdout[stdout.IndexOf(more.Length > 0 ? "\"versions\"" : "  versions:", StringComparison.Ordinal)..].Replace("\r", "");
        }

        var weather = Find("B_Weather");
        Assert.True(!weather.Contains("[]"), weather);
        Assert.Contains("    2. Early.esm: built on Base.esm, 1 change\n         REFL: added: 76024 bytes, from byte 0: 42455448", weather);
        Assert.Contains("    3. Late.esm (winner): built on Early.esm, 1 change\n         REFL: changed: 76024 bytes, from byte 24: 07070707070707070707070707070707... (75,984 more bytes) -> 76024 bytes, from byte 24: 09", weather);
        var spell = Find("B_Spell");
        Assert.Contains("    2. Early.esm: built on Base.esm, 1 change\n         MDOB: added: 01080000", spell);
        Assert.Contains("    3. Late.esm (winner): built on Early.esm, no changes (an identical copy)", spell);
        weather = Find("B_Weather", "--json");
        Assert.Contains("\"field\": \"REFL\"", weather);
        Assert.Contains(" more bytes)", weather);
        Assert.DoesNotContain(" more bytes)", Find("B_Weather", "--json", "--max", "0"));
    }

    /// <summary>Moves a field to the end of its record: another order of the same fields.</summary>
    static void Last(string path, string record, string sig)
    {
        var raw = RawPlugin.Read(path);
        var r = raw.Records().Single(r => PatchLinksTests.Edid(r) == record);
        var subs = r.Subrecords();
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r.WithSubrecords([.. subs.Where(s => s.Sig != sig), .. subs.Where(s => s.Sig == sig)]) });
        raw.Write(path);
    }
}
