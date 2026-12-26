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

}
