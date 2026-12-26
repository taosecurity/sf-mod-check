// 0.38.1: patch finds the links that Mutagen doesn't list by their place, and writes each from the record it names (PatchLinks). Before, it looked for
// them by the bytes that change, so one mod's link could be written as another's, a link to a plugin that isn't a master of the patch
// stayed as it was, and ordinary changes were refused. Every plugin here is made up, and the patch is read as bytes.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using Activator = Mutagen.Bethesda.Starfield.Activator;
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.HiddenLinksTests;

namespace SfModCheck.Tests;

public class PatchPlacesTests
{
    /// <summary>Lib.esm (its master is Base.esm) has the records that the mods change.</summary>
    static Game Start(params (string Record, string Sig, Func<uint, byte[]> Data)[] bytes)
    {
        var game = new Game();
        game.Mod("Lib.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            b.Mod.Activators.AddNew("L_Acti").Name = "Door";
            b.Mod.Npcs.AddNew("L_Npc");
            var shot = b.Mod.Projectiles.AddNew("L_Shot");
            shot.Name = "Shot";
            b.Mod.Factions.AddNew("L_Faction");
            b.Mod.Containers.AddNew("L_Box").Name = "Box";
            b.Mod.Worldspaces.AddNew("L_World").Name = "Ridge";
        }, null, bytes);
        return game;
    }

    /// <summary>A mod with copies of Lib.esm's records.</summary>
    /// <param name="bytes">fields put in after the EDID, or in the place of the first with that name; every one of several with one name is put in</param>
    static void Mod(Game game, string name, PluginStyle style, string[] masters, Action<Builder> change, params (string Record, string Sig, Func<uint, byte[]> Data)[] bytes)
    {
        using var data = new GameData(game.Data);
        data.Open("Base.esm");
        var lib = data.Open("Lib.esm");
        game.Mod(name, style, b => { b.Fill(4); change(new(b.Mod, lib)); }, masters, bytes);
    }

    /// <summary>Gives a record these fields at its end.</summary>
    static void Append(Game game, string name, string record, params (string Sig, byte[] Data)[] fields)
    {
        var path = Path.Combine(game.Data, name);
        var raw = RawPlugin.Read(path);
        var r = raw.Records().Single(r => PatchLinksTests.Edid(r) == record);
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r.WithSubrecords([.. r.Subrecords(), .. fields]) });
        raw.Write(path);
    }

    static (int Code, string Text) Patch(Game game, params string[] active)
    {
        var (code, stdout, stderr) = game.Patch(["Base.esm", "Lib.esm", .. active]);
        return (code, stdout + stderr + game.Report);
    }

    static List<(string Sig, byte[] Data)> Fields(Game game, string record) => RawPlugin.Read(game.PatchFile).Records().Single(r => PatchLinksTests.Edid(r) == record).Subrecords();

    static string Record(Game game, byte[] data, int at) =>
        game.Map(game.PatchFile, "ConflictPatch.esm").DecodeAsRead(LinkPlaces.U32(data, at)) is var (file, local, _, _) ? $"{Path.GetFileNameWithoutExtension(file)} {local:X}" : "";

    /// <summary>The records that the conditions of a patched record name.</summary>
    static List<string> Conditions(Game game, string record) => [.. Fields(game, record).Where(f => f.Sig == "CTDA").Select(f => Record(game, f.Data, 12))];

    static byte[] Has(uint link, float value = 1)
    {
        var data = Condition(961, 0, link, 0);
        BitConverter.GetBytes(value).CopyTo(data, 4);
        return data;
    }

    /// <summary>The first number of a plugin whose masters are full, but for `light` and `medium` ones among them.</summary>
    static uint Own(PluginStyle style, int full, int light = 0, int medium = 0) =>
        style switch { PluginStyle.Light => 0xFE000000u + ((uint)light << 12), PluginStyle.Medium => 0xFD000000u + ((uint)medium << 16), _ => (uint)full << 24 };

    // ---- a link to a plugin that isn't a master of the patch ----

    /// <summary>Addon.esm puts a condition on an option of Main.esm on Lib.esm's activator, and Other.esm renames that. Main.esm doesn't have the activator, so nothing but
    /// this link makes it a master of the patch. The number is the same in Addon.esm and in a patch without that master, where it names nothing.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, PluginStyle.Light)]
    [InlineData(PluginStyle.Medium, PluginStyle.Light)]
    [InlineData(PluginStyle.Light, PluginStyle.Full)]
    [InlineData(PluginStyle.Full, PluginStyle.Full)]
    public void A_condition_on_another_mods_option_makes_that_mod_a_master(PluginStyle main, PluginStyle small)
    {
        using var game = Start();
        game.Mod("Main.esm", main, b => b.Fill(4));
        Mod(game, "Addon.esm", small, ["Lib.esm", "Main.esm"], b => b.Top<Activator>("L_Acti"));
        Append(game, "Addon.esm", "L_Acti", ("CTDA", Has(Own(main, 2) | 0x801)));
        Mod(game, "Other.esm", small, ["Lib.esm"], b => b.Top<Activator>("L_Acti").Name = "Gate");
        var (code, text) = Patch(game, "Main.esm", "Addon.esm", "Other.esm");
        Assert.True(code == 0, text);
        Assert.Equal(["Main 801"], Conditions(game, "L_Acti"));
        Assert.Contains("Main.esm", GameData.HeaderMasters(game.PatchFile));
    }

    // ---- merged lists ----

    /// <summary>Four mods add a condition to one activator: three have one number for three records, and the fourth names the first one's record with another number, so
    /// that condition is there once.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    [InlineData(PluginStyle.Medium)]
    public void A_merged_list_has_every_mods_own_record_and_one_record_once(PluginStyle style)
    {
        using var game = Start();
        foreach (var name in new[] { "A.esm", "B.esm", "C.esm" })
        {
            Mod(game, name, style, ["Lib.esm"], b => b.Top<Activator>("L_Acti"));
            Append(game, name, "L_Acti", ("CTDA", Has(Own(style, 2) | 0x801)));
        }
        game.Mod("Other.esm", style, b => b.Fill(1));
        Mod(game, "D.esm", style, ["Other.esm", "Lib.esm", "A.esm"], b => b.Top<Activator>("L_Acti").Name = "Gate");
        Append(game, "D.esm", "L_Acti", ("CTDA", Has(Own(style, 3, 1, 1) | 0x801)), ("CTDA", Has(Own(style, 4, 2, 2) | 0x802)));
        var (code, text) = Patch(game, "Other.esm", "A.esm", "B.esm", "C.esm", "D.esm");
        Assert.True(code == 0, text);
        Assert.Equal(["A 801", "B 801", "C 801", "D 802"], Conditions(game, "L_Acti").Order());
    }

    // ---- numbers that aren't links ----

    /// <summary>Last.esm's masters start with Lib.esm, so its first full master isn't the patch's. Mutagen takes a rank for a record of that one: a rank of 256 or more
    /// ended the run, a count equal to the rank was renumbered, and an entry both mods have was there twice.</summary>
    [Theory, InlineData(-1), InlineData(0), InlineData(1), InlineData(2), InlineData(255), InlineData(256), InlineData(3000)]
    public void An_owners_rank_stays_under_any_order_of_masters(int rank)
    {
        using var game = Start();
        (string, byte[])[] Entry(uint item, int count, uint owner) => [("CNTO", [.. Id(item), .. BitConverter.GetBytes(count)]), ("COED", [.. Id(owner), .. BitConverter.GetBytes(rank), .. BitConverter.GetBytes(1f)])];
        int count = Math.Max(rank, 1);
        Mod(game, "Early.esm", PluginStyle.Light, ["Lib.esm"], b => b.Top<Container>("L_Box"));
        Swap(game, "Early.esm");
        Append(game, "Early.esm", "L_Box", [("COCT", Id(2)), .. Entry(0x01000800, count, 0x00000807), ("CNTO", [.. Id(0x01000800), .. BitConverter.GetBytes(count)])]);
        Mod(game, "Late.esm", PluginStyle.Light, ["Lib.esm"], b => b.Top<Container>("L_Box").Name = "Chest");
        Append(game, "Late.esm", "L_Box", [("COCT", Id(1)), .. Entry(0x00000800, count, 0x01000807)]);
        var (code, text) = Patch(game, "Early.esm", "Late.esm");
        Assert.True(code == 0, text);
        var fields = Fields(game, "L_Box");
        Assert.Equal([count, count], fields.Where(f => f.Sig == "CNTO").Select(f => BitConverter.ToInt32(f.Data, 4)));
        Assert.All(fields.Where(f => f.Sig == "CNTO"), f => Assert.Equal("Base 800", Record(game, f.Data, 0)));
        var owner = fields.Single(f => f.Sig == "COED").Data;
        Assert.Equal((rank, "Lib 807"), (BitConverter.ToInt32(owner, 4), Record(game, owner, 0)));
    }

    /// <summary>Puts Lib.esm before Base.esm in a plugin's master list. Only its container's own number has to follow.</summary>
    static void Swap(Game game, string name)
    {
        var path = Path.Combine(game.Data, name);
        var raw = RawPlugin.Read(path);
        var box = raw.Records().Single(r => PatchLinksTests.Edid(r) == "L_Box");
        var bytes = File.ReadAllBytes(path);
        int at = Enumerable.Range(24, bytes.Length - 48).Single(i => bytes.AsSpan(i).StartsWith("CONT"u8) && LinkPlaces.U32(bytes, i + 12) == box.FormId);
        Id(box.FormId & 0xFFFFFF).CopyTo(bytes, at + 12);
        byte[] Master(string file) => [.. "MAST"u8, (byte)(file.Length + 1), 0, .. System.Text.Encoding.ASCII.GetBytes(file), 0];
        byte[] both = [.. Master("Base.esm"), .. Master("Lib.esm")], other = [.. Master("Lib.esm"), .. Master("Base.esm")];
        int list = bytes.AsSpan().IndexOf(both);
        Assert.True(list > 0);
        other.CopyTo(bytes, list);
        File.WriteAllBytes(path, bytes);
    }

    // ---- a place is a link's because a list says so, whatever stands there (review round 4) ----

    /// <summary>patch asks BuildKit's own list, which is private there. This fails when a new BuildKit has it no longer, or says something else.</summary>
    [Fact]
    public void BuildKits_list_says_where_links_sit()
    {
        Assert.Equal([77], Enumerable.Range(0, 111).Where(at => PatchLinks.LinkSits("PROJ", "PROD", new byte[114], at)));
        Assert.Equal([60, 140], Enumerable.Range(0, 157).Where(at => PatchLinks.LinkSits("NPC_", "RDSA", new byte[160], at)));
        Assert.Equal([8], Enumerable.Range(0, 9).Where(at => PatchLinks.LinkSits("NPC_", "ONA2", [.. Id(8), .. new byte[8]], at)));
        Assert.Equal([4], Enumerable.Range(0, 13).Where(at => PatchLinks.LinkSits("BGSDisplayCase", "DCSD", new byte[16], at)));
        Assert.DoesNotContain(Enumerable.Range(0, 40), at => PatchLinks.LinkSits("WRLD", "FULL", new byte[44], at));
    }

}
