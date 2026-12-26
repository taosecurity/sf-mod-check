// diff --renamed and what Mutagen doesn't read of a record: it is compared in the plugin files, as plain diff does (DiffStoredTests).
// Before, --renamed said NO DIFFERENCES to each of these changes. Each test runs the built program.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using static SfModCheck.Tests.DiffStoredTests;

namespace SfModCheck.Tests;

public class RenameDiffStoredTests
{
    static (int Code, string Text) Renamed(Game game, string old, string now, params string[] more)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit(["diff", old, now, "--data", game.Data, "--renamed", .. more]);
        return (code, stdout.Replace("\r", "") + stderr);
    }

    [Theory]
    [InlineData("B_Spell", "MDOB", "MDOB: 01080000 -> 02080000")]
    [InlineData("B_Hazard", "OPDS", "OPDS: 01080000 -> 02080000")]
    [InlineData("B_Ref", "XTV2", "XTV2 traversal flags: 0x0 0x0 -> 0x0 0x2")]
    [InlineData("B_Ref", "XLLD", "XLLD: 01000000 -> 0F000000")]
    [InlineData("B_Weather", "REFL", "REFL: 76024 bytes, from byte 24: 0707")]
    public void A_change_mutagen_doesnt_read_is_a_difference(string record, string sig, string detail)
    {
        using var game = new Game();
        var old = Version(game, 1, Records, null, "OldMod.esm", (record, sig, _ => Field(sig, 1)));
        var now = Version(game, 2, Records, null, "NewMod.esm", (record, sig, _ => Field(sig, 2)));
        var (code, text) = Renamed(game, old, now);
        Assert.True(code == 1, text);
        Assert.Contains(" the same, 0 with only expected renames, 1 changed", ExeTests.ResultLine(text));
        Assert.Contains("\n    " + detail, text);
        Assert.Equal(0, Renamed(game, old, old).Code);
    }

    [Fact]
    public void A_field_mutagen_doesnt_know_that_came_or_went_is_a_difference()
    {
        using var game = new Game();
        var without = Version(game, 1, Records, null);
        var with = Version(game, 2, Records, null, bytes: [("B_Spell", "MDOB", _ => Id(0x801)), ("B_Weather", "REFL", _ => Game.Refl(76000, 7))]);
        var (code, text) = Renamed(game, without, with);
        Assert.True(code == 1, text);
        Assert.Contains("\n    MDOB: added 01080000\n", text);
        Assert.Contains("\n    REFL: added 76024 bytes, from byte 0: 42455448", text);
        Assert.DoesNotContain("(0 bytes)", text);
        Assert.DoesNotContain("[]", text);
        (code, text) = Renamed(game, with, without);
        Assert.True(code == 1, text);
        Assert.Contains("\n    MDOB: removed 01080000\n", text);
        Assert.Contains("\n    REFL: removed 76024 bytes", text);
        Assert.DoesNotContain("(0 bytes)", text);
        Assert.DoesNotContain("[]", text);
    }

    /// <summary>A link in such a field follows the plugin's new name, a master's new name and a record's new FormID.</summary>
    [Fact]
    public void A_link_in_such_a_field_is_compared_by_the_record_it_names()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Other.esm", PluginStyle.Full, b => b.Fill(4));
        // K1 is 000801 in the old build and 000802 in this one
        void Moved(PatchLinksTests.Builder b) { b.Mod.Keywords.AddNew("K0"); b.Mod.Keywords.AddNew("Between"); b.Mod.Keywords.AddNew("K1"); b.Top<Spell>("B_Spell"); }

        var old = Version(game, 1, Few, null, "OldMod.esm", ("B_Spell", "MDOB", own => Id(own | 0x801)));
        // a master more, so the plugin's own records have other numbers
        var same = Version(game, 2, Few, ["Extra.esm"], "NewMod.esm", ("B_Spell", "MDOB", own => Id(own | 0x801)));
        var (_, text) = Renamed(game, old, same);
        Assert.Contains(", 0 changed; 1 plugin header change", ExeTests.ResultLine(text));

        var moved = Version(game, 3, Moved, null, "NewMod.esm", ("B_Spell", "MDOB", own => Id(own | 0x802)));
        (_, text) = Renamed(game, old, moved);
        Assert.Contains(", 0 changed; 1 with a new FormID", ExeTests.ResultLine(text));
        var kept = Version(game, 4, Moved, null, "NewMod.esm", ("B_Spell", "MDOB", own => Id(own | 0x801)));   // names Between now
        (_, text) = Renamed(game, old, kept);
        Assert.Contains(", 1 changed; 1 with a new FormID", ExeTests.ResultLine(text));

        var before = Version(game, 5, Few, ["Extra.esm"], "Mod.esm", ("B_Spell", "MDOB", _ => Id(0x01000801)));
        var after = Version(game, 6, Few, ["Other.esm"], "Mod.esm", ("B_Spell", "MDOB", _ => Id(0x01000801)));
        (var code, text) = Renamed(game, before, after, "--map", "Extra.esm=Other.esm");
        Assert.True(code == 0, text);
        (_, text) = Renamed(game, before, after);
        Assert.Contains(", 1 changed; 2 plugin header changes", ExeTests.ResultLine(text));
    }

    static void Few(PatchLinksTests.Builder b) { b.Mod.Keywords.AddNew("K0"); b.Mod.Keywords.AddNew("K1"); b.Top<Spell>("B_Spell"); }

    /// <summary>After a rename often only one of a master's two files is left. Its type decides what each FormID means, so it is read from that one.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, 0x01000000u)]
    [InlineData(PluginStyle.Medium, 0xFD000000u)]
    [InlineData(PluginStyle.Light, 0xFE000000u)]
    public void A_renamed_master_is_found_by_either_name(PluginStyle style, uint first)
    {
        using var game = new Game();
        game.Mod("Extra.esm", style, b => b.Fill(4));
        game.Mod("Other.esm", style, b => b.Fill(4));
        var old = Version(game, 1, Few, ["Extra.esm"], "Mod.esm", ("B_Spell", "MDOB", _ => Id(first | 0x801)));
        var now = Version(game, 2, Few, ["Other.esm"], "Mod.esm", ("B_Spell", "MDOB", _ => Id(first | 0x801)));
        var other = Version(game, 3, Few, ["Other.esm"], "Mod.esm", ("B_Spell", "MDOB", _ => Id(first | 0x802)));
        string Data(string name) => Path.Combine(game.Data, name);
        string Away(string name) => Path.Combine(game.Dir, name);
        (int Code, string Text) Run(string build) => Renamed(game, old, build, "--map", "Extra.esm=Other.esm");
        void Right(string? note)
        {
            var (code, text) = Run(now);
            Assert.True(code == 0, text);
            Assert.Contains("(3 records compared: ", text);
            if (note == null) Assert.DoesNotContain("wasn't found", text); else Assert.Contains(note, text);
            (code, text) = Run(other);   // a real change of the link is still seen
            Assert.True(code == 1, text);
            Assert.Contains(", 1 changed", ExeTests.ResultLine(text));
        }

        Right(null);
        File.Move(Data("Extra.esm"), Away("Extra.esm"));
        var type = style.ToString().ToLowerInvariant();
        Right($"the old file's master Extra.esm wasn't found, so its type ({type}) was read from Other.esm, its name in the other build");
        File.Move(Data("Other.esm"), Away("Other.esm"));
        var (code, text) = Run(now);
        Assert.True(code == 2, text);
        Assert.Contains("the old file's master Extra.esm wasn't found, and neither was Other.esm, its name in the other build. A master's type (full, medium or light) decides which record a FormID means", text);
        Assert.Contains("Put one of the two files beside the new file or in the Data folder", text);
        File.Copy(Away("Other.esm"), Path.Combine(Path.GetDirectoryName(now)!, "Other.esm"));   // beside one of the two plugins only
        File.Copy(Away("Other.esm"), Path.Combine(Path.GetDirectoryName(other)!, "Other.esm"));
        Right("was read from Other.esm");
        File.Delete(Path.Combine(Path.GetDirectoryName(now)!, "Other.esm"));
        File.Delete(Path.Combine(Path.GetDirectoryName(other)!, "Other.esm"));
        File.Move(Away("Extra.esm"), Data("Extra.esm"));
        Right($"the new file's master Other.esm wasn't found, so its type ({type}) was read from Extra.esm, its name in the other build");
    }

    [Theory]
    [InlineData(PluginStyle.Full, PluginStyle.Light)]
    [InlineData(PluginStyle.Light, PluginStyle.Full)]
    public void A_renamed_master_with_another_type_is_said_not_to_fit(PluginStyle was, PluginStyle has)
    {
        using var game = new Game();
        game.Mod("Extra.esm", was, b => b.Fill(4));
        game.Mod("Other.esm", has, b => b.Fill(4));
        var old = Version(game, 1, Few, ["Extra.esm"]);
        var now = Version(game, 2, Few, ["Other.esm"]);
        Assert.Equal(0, Renamed(game, old, now, "--map", "Extra.esm=Other.esm").Code);
        File.Delete(Path.Combine(game.Data, "Extra.esm"));
        var (code, text) = Renamed(game, old, now, "--map", "Extra.esm=Other.esm");
        Assert.True(code == 2, text);
        Assert.Contains("the old file's FormIDs don't fit: Extra.esm may have had another type (full, medium or light) than Other.esm", text);
        Assert.Contains("Put Extra.esm beside the old file", text);
    }

    /// <summary>A text that no string file has keeps its record from being called the same, but doesn't hide a change beside it.</summary>
    [Fact]
    public void A_missing_text_doesnt_hide_such_a_change()
    {
        using var game = new Game();
        void Spell(PatchLinksTests.Builder b) { b.Mod.Keywords.AddNew("K0"); b.Top<Spell>("B_Spell"); }
        // FULL and DESC are text numbers in a localized plugin; the header flag alone makes this one localized, and it has no string files
        string Build(int version, uint keyword)
        {
            var path = Version(game, version, Spell, null, "Mod.esm", ("B_Spell", "FULL", _ => Id(77)), ("B_Spell", "DESC", _ => Id(78)), ("B_Spell", "MDOB", _ => Id(keyword)));
            var bytes = File.ReadAllBytes(path);
            bytes[8] |= 0x80;
            File.WriteAllBytes(path, bytes);
            return path;
        }
        var (code, text) = Renamed(game, Build(1, 0x801), Build(2, 0x802));
        Assert.True(code == 2, text);
        Assert.Contains("2 text(s) couldn't be read", text);
        Assert.True(text.Contains("\n    MDOB: 01080000 -> 02080000"), text);
        Assert.Contains(", 1 changed", ExeTests.ResultLine(text));
    }

    [Fact]
    public void Records_mutagen_didnt_read_are_counted_by_type()
    {
        using var game = new Game();
        void Pack(PatchLinksTests.Builder b) { b.Mod.Keywords.AddNew("K0"); b.Mod.Packages.AddNew("B_Pack"); }
        var old = Version(game, 1, Pack, null);
        var now = Version(game, 2, Pack, null, "Mod.esm", ("B_Pack", "PKCU", _ => [1]));
        var (code, text) = Renamed(game, old, now);
        Assert.True(code == 2, text);
        Assert.Contains("\n  1 record(s) weren't compared, because Mutagen didn't read them: 1 PACK\n", text);
        Assert.Contains("RESULT: NOT COMPLETE (1 record compared: 1 the same", text);
    }

    [Fact]
    public void A_damaged_record_is_named_as_not_compared()
    {
        using var game = new Game();
        var old = Version(game, 1, Records, null);
        game.Mod("Mod.esm", PluginStyle.Full, Records);
        game.Damage("Mod.esm", "B_Spell");
        var (code, text) = Renamed(game, old, Path.Combine(game.Data, "Mod.esm"));
        Assert.True(code == 2, text);
        Assert.Contains("RESULT: NOT COMPLETE", text);
        Assert.Contains("B_Spell: its stored fields can't be read", text);
    }
}
