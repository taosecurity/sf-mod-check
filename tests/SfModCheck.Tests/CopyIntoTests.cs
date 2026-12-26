// 0.37.0: `copy --into` starts the new plugin from an existing one (the target, Mine.esm here). Each test builds made-up plugins, runs the
// built program (or the command in process, to force a bad write) and reads the new plugin's numbers by its own master list.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class CopyIntoTests
{
    static string Mine(Game game) => Path.Combine(game.Data, "Mine.esm");
    static (int Code, string Stdout, string Stderr) Into(Game game, params string[] rest) => Copy(game, ["--into", Mine(game), .. rest]);

    /// <summary>The target: keywords, a misc item with links to the target's own records (DSDL is one Mutagen keeps as bytes), and a changed
    /// record of the base game.</summary>
    static void Target(Game game, PluginStyle style = PluginStyle.Full, string[]? masters = null) => game.Mod("Mine.esm", style, b =>
    {
        b.Fill(3);
        b.Mod.MiscItems.AddNew("T_Misc").Keywords = [Keyword("000801:Base.esm"), Keyword("000801:Mine.esm")];
        b.Top<ObjectEffect>("B_Ench").Name = "Mine";
    }, masters, ("T_Misc", "DSDL", own => Id(own | 0x802)));

    static Dictionary<string, byte[]> Bytes(string path) => Records(path).ToDictionary(PatchLinksTests.Edid, r => r.Bytes);

    /// <summary>With the masters there already, the target's records stay byte for byte.</summary>
    [Fact]
    public void A_target_whose_numbers_stay_keeps_its_bytes()
    {
        using var game = Made();
        Target(game, masters: ["Small2.esm", "Mod.esm"]);
        var (code, stdout, stderr) = Into(game, "--record", "B_Misc", "--record", "B_Spell");
        Assert.True(code == 0, stdout + stderr);
        var (was, now) = (Bytes(Mine(game)), Bytes(New(game)));
        Assert.Equal(was.Count + 2, now.Count);
        Assert.All(was, r => Assert.Equal(r.Value, now[r.Key]));
        Assert.Equal(GameData.HeaderMasters(Mine(game)), GameData.HeaderMasters(New(game)));
        Assert.DoesNotContain("new numbers", stdout);
        Assert.DoesNotContain("\nmaster ", stdout);
    }

    /// <summary>The groups of a plugin in its order, each as its type, label and place.</summary>
    static void GroupsOf(byte[] d, List<string> found, int at, int end, string where)
    {
        while (at < end)
        {
            var size = BitConverter.ToInt32(d, at + 4);
            if (!d.AsSpan(at, 4).SequenceEqual("GRUP"u8)) { at += 24 + size; continue; }
            var name = $"{BitConverter.ToInt32(d, at + 12)} {BitConverter.ToUInt32(d, at + 8):X8}{where}";
            found.Add(name);
            GroupsOf(d, found, at + 24, at + size, " in " + name);
            at += size;
        }
    }

    /// <summary>A write that goes wrong in the target's records or header is found.</summary>
    [Theory]
    [InlineData("value", true, "MISC T_Misc [000803:Mine.esm]'s DATA field changed in more than the numbers of its links")]
    [InlineData("value", false, "MISC T_Misc [000803:Mine.esm] changed in Value, and no copied record touches it")]
    [InlineData("unlisted link", true, "MISC T_Misc [000803:Mine.esm]'s DSDL field links to another record in the new file")]
    [InlineData("author", false, "the header's CNAM field changed")]
    public void A_bad_write_in_the_target_is_not_kept(string what, bool moves, string reason)
    {
        using var game = Made();
        Target(game, masters: moves ? null : ["Mod.esm"]);
        EditProof.CorruptForTest = bytes =>
        {
            if (what == "author") { bytes[bytes.AsSpan().IndexOf("CNAM"u8) + 6]++; return bytes; }
            var path = Path.Combine(game.Dir, "bad.esm");
            File.WriteAllBytes(path, bytes);
            var raw = RawPlugin.Read(path);
            var r = raw.Records().Single(r => PatchLinksTests.Edid(r) == "T_Misc");
            var fields = r.Subrecords();
            // DSDL as it was: 01 is Mod.esm now
            if (what == "value") fields.Single(f => f.Sig == "DATA").Data[0]++; else Id(0x01000802).CopyTo(fields.Single(f => f.Sig == "DSDL").Data, 0);
            raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r.WithSubrecords(fields) });
            raw.Write(path);
            return File.ReadAllBytes(path);
        };
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = CopyCommand.Run(Args(game, "--record", "M_Sword", "--into", Mine(game)), "0", "", stdout, stderr);
            Assert.True(code == 1, stdout.ToString() + stderr);
            Assert.Contains(reason, stdout.ToString().Split('\n').Single(l => l.StartsWith("proof diff: FAILED: ")));
            Assert.Contains("Mod.esm and Mine.esm are unchanged.", stdout.ToString());
            Assert.False(File.Exists(New(game)));
            Assert.DoesNotContain(Directory.GetDirectories(game.Dir), d => d.Contains(".tmp-"));
        }
        finally { EditProof.CorruptForTest = null; }
    }
}
