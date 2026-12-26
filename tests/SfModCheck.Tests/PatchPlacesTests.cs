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

    // ---- ordinary changes ----

    static byte[] Rdsa(params uint[] links) => [.. links.SelectMany((l, i) => (byte[])[.. Id((uint)i + 3), .. new byte[56], .. Id(l), .. new byte[16]])];

    /// <summary>One mod adds an entry to an actor's RDSA, which is one stored field, and another changes the actor's level. The added entry keeps its record,
    /// and so does the one that was there.</summary>
    [Theory]
    [InlineData(PluginStyle.Light)]
    [InlineData(PluginStyle.Full)]
    public void An_entry_added_to_a_list_in_one_field_is_patched(PluginStyle style)
    {
        using var game = Start(("L_Npc", "RDSA", own => Rdsa(own | 0x801)));
        Mod(game, "First.esm", style, ["Lib.esm"], b => b.Top<Npc>("L_Npc").HeightMax = 2, ("L_Npc", "RDSA", _ => Rdsa(0x01000801)));
        Mod(game, "Adds.esm", style, ["Lib.esm"], b => b.Top<Npc>("L_Npc"), ("L_Npc", "RDSA", own => Rdsa(0x01000801, own | 0x802)));
        Mod(game, "Last.esm", style, ["Lib.esm"], b => b.Top<Npc>("L_Npc").HeightMax = 3, ("L_Npc", "RDSA", _ => Rdsa(0x01000801)));
        var (code, text) = Patch(game, "First.esm", "Adds.esm", "Last.esm");
        Assert.True(code == 0, text);
        var data = Fields(game, "L_Npc").Single(f => f.Sig == "RDSA").Data;
        Assert.Equal(["Lib 801", "Adds 802"], [Record(game, data, 60), Record(game, data, 140)]);
    }

    /// <summary>One mod changes a projectile's speed and another its name. The link in its data (PROD, byte 77) is one that Mutagen keeps as bytes, and Extra.esm, which
    /// is a master of the patch for another record, moves it.</summary>
    [Fact]
    public void Two_changes_of_a_mods_projectile_are_patched()
    {
        static byte[] Prod(uint link, float speed) { var d = new byte[114]; BitConverter.GetBytes(speed).CopyTo(d, 8); Id(link).CopyTo(d, 77); return d; }
        using var game = Start(("L_Shot", "PROD", own => Prod(own | 0x801, 10)));
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc").Weight = 9; });
        Mod(game, "Speed.esm", PluginStyle.Light, ["Extra.esm", "Lib.esm"], b => b.Top<Projectile>("L_Shot"), ("L_Shot", "PROD", _ => Prod(0x02000801, 20)));
        Mod(game, "Name.esm", PluginStyle.Light, ["Lib.esm"], b => { b.Top<Projectile>("L_Shot").Name = "Bolt"; }, ("L_Shot", "PROD", _ => Prod(0x01000801, 10)));
        game.Mod("Value.esm", PluginStyle.Light, b => { b.Fill(1); b.Top<MiscItem>("B_Misc").Value = 77; });
        var (code, stdout, stderr) = game.Patch("Base.esm", "Extra.esm", "Lib.esm", "Speed.esm", "Name.esm", "Value.esm");
        Assert.True(code == 0, stdout + stderr);
        var data = Fields(game, "L_Shot").Single(f => f.Sig == "PROD").Data;
        Assert.Equal((20f, "Lib 801"), (BitConverter.ToSingle(data, 8), Record(game, data, 77)));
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

    /// <summary>The record takes its name from one mod, a condition from another and its sound level from a third, each with number 801 or 802 of its own.</summary>
    [Fact]
    public void A_record_made_of_three_copies_has_the_links_of_each()
    {
        using var game = Start(("L_Acti", "DSDL", own => Id(own | 0x801)));
        Mod(game, "A.esm", PluginStyle.Light, ["Lib.esm"], b => b.Top<Activator>("L_Acti"), ("L_Acti", "DSDL", _ => Id(0x01000801)));
        Append(game, "A.esm", "L_Acti", ("CTDA", Has(0xFE000801)));
        Mod(game, "B.esm", PluginStyle.Light, ["Lib.esm"], b => b.Top<Activator>("L_Acti"), ("L_Acti", "DSDL", _ => Id(0xFE000801)));
        Mod(game, "C.esm", PluginStyle.Light, ["Lib.esm"], b => b.Top<Activator>("L_Acti").Name = "Gate", ("L_Acti", "DSDL", _ => Id(0x01000801)));
        var (code, text) = Patch(game, "A.esm", "B.esm", "C.esm");
        Assert.True(code == 0, text);
        Assert.Equal(["A 801"], Conditions(game, "L_Acti"));
        Assert.Equal("B.esm 000801", game.Link("L_Acti", "DSDL"));
        Assert.Equal("Gate\0"u8.ToArray(), Fields(game, "L_Acti").Single(f => f.Sig == "FULL").Data);
    }

    // ---- numbers that aren't links ----

    /// <summary>A condition's value and an actor's RDSA number have the same four bytes as the links beside them. The links move and the numbers don't.</summary>
    [Fact]
    public void A_number_with_a_links_bytes_stays()
    {
        const uint number = 0x02000801;   // First.esm's own record
        using var game = Start(("L_Npc", "RDSA", own => Rdsa(own | 0x801)));
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc").Weight = 9; });
        byte[] Twice(uint link) { var d = Rdsa(link); Id(link).CopyTo(d, 0); return d; }
        Mod(game, "First.esm", PluginStyle.Full, ["Lib.esm"], b => { b.Top<Activator>("L_Acti"); b.Top<Npc>("L_Npc"); }, ("L_Npc", "RDSA", _ => Twice(number)));
        Append(game, "First.esm", "L_Acti", ("CTDA", Has(number, BitConverter.UInt32BitsToSingle(number))));
        Mod(game, "Last.esm", PluginStyle.Full, ["Extra.esm", "Lib.esm"], b => { b.Top<Activator>("L_Acti").Name = "Gate"; b.Top<Npc>("L_Npc").HeightMax = 3; b.Mod.MiscItems.GetOrAddAsOverride(Item(game)).Value = 7; },
            ("L_Npc", "RDSA", _ => Rdsa(0x02000801)));
        var (code, stdout, stderr) = game.Patch("Base.esm", "Extra.esm", "Lib.esm", "First.esm", "Last.esm");
        Assert.True(code == 0, stdout + stderr);
        var condition = Fields(game, "L_Acti").Single(f => f.Sig == "CTDA").Data;
        Assert.Equal((number, "First 801"), (LinkPlaces.U32(condition, 4), Record(game, condition, 12)));
        var rdsa = Fields(game, "L_Npc").Single(f => f.Sig == "RDSA").Data;
        Assert.Equal((number, "First 801"), (LinkPlaces.U32(rdsa, 0), Record(game, rdsa, 60)));
    }

    static IMiscItemGetter Item(Game game)
    {
        using var data = new GameData(game.Data);
        return data.Open("Base.esm").MiscItems.Single(m => m.EditorID == "B_Misc").DeepCopy();
    }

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

    // ---- links below 000800 ----

    /// <summary>First.esm's own record 00002F is in a list and in a field Mutagen keeps as bytes, and Last.esm has a record of that ID too.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void A_link_below_000800_is_followed(PluginStyle style)
    {
        using var game = Start(("L_Acti", "DSDL", own => Id(own | 0x801)));
        void Low(Builder b) => b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, 0x2F), StarfieldRelease.Starfield) { EditorID = b.Mod.ModKey.Name + "_Low" });
        Mod(game, "Last.esm", style, ["Lib.esm"], b => { Low(b); b.Top<Activator>("L_Acti").Name = "Gate"; }, ("L_Acti", "DSDL", _ => Id(0x01000801)));
        Append(game, "Last.esm", "L_Acti", ("CTDA", Has(Own(style, 2) | 0x2F)));
        Mod(game, "First.esm", style, ["Lib.esm"], b => { Low(b); (b.Top<Activator>("L_Acti").Keywords ??= []).Add(b.Mod.ModKey.MakeFormKey(0x2F)); }, ("L_Acti", "DSDL", own => Id(own | 0x2F)));
        var (code, text) = Patch(game, "First.esm", "Last.esm");
        Assert.True(code == 0, text);
        Assert.Equal(["Last 2F"], Conditions(game, "L_Acti"));
        Assert.Equal(("First.esm 00002F", "First.esm 00002F"), (game.Link("L_Acti", "DSDL"), game.Link("L_Acti", "KWDA")));
    }

    // ---- the small plugins that patch reads the copies from ----

    /// <summary>A localized plugin's texts are numbers into its string files. The patch has the text and the link.</summary>
    [Fact]
    public void A_localized_mods_text_and_link_are_patched()
    {
        using var game = Start(("L_Acti", "DSDL", own => Id(own | 0x801)));
        using (var data = new GameData(game.Data))
        {
            var (from, mod) = (data.Open("Base.esm"), Plugin.New("First.esm", PluginStyle.Light, "test", "made-up localized mod", localized: true));
            from = data.Open("Lib.esm");
            for (int i = 0; i < 4; i++) mod.Keywords.AddNew($"First_K{i}");
            new Builder(mod, from).Top<Activator>("L_Acti").Name = Localized.Text("Red gate");
            PluginWriter.Write(mod, game.Data, data, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("Base.esm"), ModKey.FromFileName("Lib.esm")] });
        }
        Append(game, "First.esm", "L_Acti", ("CTDA", Has(0xFE000801)));
        Mod(game, "Last.esm", PluginStyle.Light, ["Lib.esm"], b => b.Top<Activator>("L_Acti"), ("L_Acti", "DSDL", own => Id(own | 0x801)));
        var (code, text) = Patch(game, "First.esm", "Last.esm");
        Assert.True(code == 0, text);
        Assert.Equal("Red gate\0"u8.ToArray(), Fields(game, "L_Acti").Single(f => f.Sig == "FULL").Data);
        Assert.Equal(["First 801"], Conditions(game, "L_Acti"));
        Assert.Equal("Last.esm 000801", game.Link("L_Acti", "DSDL"));
    }

    /// <summary>The link is to a plugin that is in the Data folder and not in the load order.</summary>
    [Fact]
    public void A_link_to_a_plugin_that_isnt_active_never_becomes_another_record()
    {
        using var game = Start();
        game.Mod("Off.esm", PluginStyle.Full, b => b.Fill(4));
        Mod(game, "First.esm", PluginStyle.Light, ["Off.esm", "Lib.esm"], b => b.Top<Activator>("L_Acti"));
        Append(game, "First.esm", "L_Acti", ("CTDA", Has(0x01000801)));
        Mod(game, "Last.esm", PluginStyle.Light, ["Lib.esm"], b => b.Top<Activator>("L_Acti").Name = "Gate");
        var (code, text) = Patch(game, "First.esm", "Last.esm");
        Assert.True(code == 2, text);
        Assert.Contains("- First.esm: master Off.esm is missing or inactive, plugin skipped", game.Report);
        Assert.False(File.Exists(game.PatchFile));
    }

    // ---- what patch refuses ----

    /// <summary>The owner of an item is a record that no plugin has, so nobody can say if the number after it is a faction's rank or an actor's global variable.
    /// The record is refused when that number would change, and only when the patch takes the item.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_item_whose_owner_nobody_has_is_refused_when_it_is_taken(bool taken)
    {
        using var game = Start();
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc").Weight = 9; });
        void Box(string name, string[] masters, uint lib, string title)
        {
            Mod(game, name, PluginStyle.Full, masters, b => { b.Top<Container>("L_Box").Name = title; b.Mod.MiscItems.GetOrAddAsOverride(Item(game)).Value = 7; });
            Append(game, name, "L_Box", ("COCT", Id(1)), ("CNTO", [.. Id(0x800), .. Id(1)]), ("COED", [.. Id(lib | 0x999), .. Id(lib | 0x801), .. BitConverter.GetBytes(1f)]));
        }
        Box("Early.esm", ["Lib.esm"], 0x01000000, "Box");
        if (taken) Mod(game, "Late.esm", PluginStyle.Full, ["Lib.esm"], b => { b.Top<Container>("L_Box").Name = "Chest"; });
        else Box("Late.esm", ["Extra.esm", "Lib.esm"], 0x02000000, "Chest");
        var (code, stdout, stderr) = game.Patch("Base.esm", "Extra.esm", "Lib.esm", "Early.esm", "Late.esm");
        Assert.True(code == (taken ? 2 : 0), stdout + stderr);
        if (taken) Assert.Contains("L_Box [000808:Lib.esm]: it has a link in a field that can't be renumbered: Items, Early.esm (no active plugin has the owner of an item, so the number after it can be a faction's rank or a link)", stdout);
    }
    /// <summary>The number that stays reads as a record of Base.esm while Base.esm isn't a master of the patch, and as Early.esm's own once it is, so the
    /// master list would never settle. The record is refused, and the other one is patched.</summary>
    [Fact]
    public void A_number_that_reads_as_another_plugins_under_each_master_list_is_refused()
    {
        using var game = Start();
        Mod(game, "Early.esm", PluginStyle.Full, ["Lib.esm"], b => { b.Top<Container>("L_Box").Name = "Box"; b.Top<Activator>("L_Acti").Name = "Gate"; });
        Append(game, "Early.esm", "L_Box", ("COCT", Id(1)), ("CNTO", [.. Id(0x02000801), .. Id(1)]), ("COED", [.. Id(0x01000999), .. Id(0x02000801), .. BitConverter.GetBytes(1f)]));
        Mod(game, "Late.esm", PluginStyle.Light, ["Lib.esm"], b => { b.Top<Container>("L_Box").Name = "Chest"; b.Top<Activator>("L_Acti"); });
        var (code, text) = Patch(game, "Early.esm", "Late.esm");
        Assert.True(code == 2, text);
        Assert.True(text.Contains("L_Box [000808:Lib.esm]: it has a link in a field that can't be renumbered: Items, Early.esm (no active plugin has the owner of an item, so the number after it can be a faction's rank or a link)"), text);
        Assert.Equal(["L_Acti"], game.Records);
    }

    // ---- a place is a link's because a list says so, whatever stands there (review round 4) ----

    static uint Stored(Game game, string name, string record) => RawPlugin.Read(Path.Combine(game.Data, name)).Records().Single(r => PatchLinksTests.Edid(r) == record).FormId;

    /// <summary>Early.esm adds items owned by its own actor: one with no global variable (-1), one with none (0), one with a global of its own, and with `rank` one owned by a faction. Late.esm
    /// renames the container. A number that says "none" stays, whatever the plugin's style, with and without the game's file as a master of the patch.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, false, false)]
    [InlineData(PluginStyle.Full, true, false)]
    [InlineData(PluginStyle.Full, true, true)]
    [InlineData(PluginStyle.Medium, false, true)]
    [InlineData(PluginStyle.Medium, true, false)]
    [InlineData(PluginStyle.Medium, true, true)]
    [InlineData(PluginStyle.Light, false, true)]
    [InlineData(PluginStyle.Light, true, false)]
    [InlineData(PluginStyle.Light, true, true)]
    public void No_global_variable_behind_an_actor_stays_none(PluginStyle style, bool rank, bool baseIsMaster)
    {
        using var game = Start();
        Mod(game, "Early.esm", style, ["Lib.esm"], b =>
        {
            b.Top<Container>("L_Box");
            b.Mod.Npcs.AddNew("E_Npc");
            b.Mod.Globals.AddNew("E_Global");
        });
        var (npc, global) = (Stored(game, "Early.esm", "E_Npc"), Stored(game, "Early.esm", "E_Global"));
        (uint Owner, uint Second)[] owned = [(npc, uint.MaxValue), (npc, 0), (npc, global), .. rank ? [(0x01000807u, 2u)] : Array.Empty<(uint, uint)>()];
        Append(game, "Early.esm", "L_Box", [("COCT", Id((uint)owned.Length)), .. owned.SelectMany(o => ((string, byte[])[])[("CNTO", [.. Id(baseIsMaster ? 0x800u : 0x01000801u), .. Id(1)]), ("COED", [.. Id(o.Owner), .. Id(o.Second), .. BitConverter.GetBytes(1f)])])]);
        Mod(game, "Late.esm", style, ["Lib.esm"], b => b.Top<Container>("L_Box").Name = "Chest");
        var (code, text) = Patch(game, "Early.esm", "Late.esm");
        Assert.True(code == 0, text);
        Assert.Equal(baseIsMaster, GameData.HeaderMasters(game.PatchFile).Contains("Base.esm"));
        var its = Fields(game, "L_Box").Where(f => f.Sig == "COED").Select(f => f.Data).ToList();
        Assert.Equal(["Early " + (npc & 0xFFF).ToString("X"), "Early " + (npc & 0xFFF).ToString("X"), "Early " + (npc & 0xFFF).ToString("X"), .. rank ? ["Lib 807"] : Array.Empty<string>()], its.Select(d => Record(game, d, 0)));
        Assert.Equal((uint.MaxValue, 0u, "Early " + (global & 0xFFF).ToString("X")), (LinkPlaces.U32(its[0], 4), LinkPlaces.U32(its[1], 4), Record(game, its[2], 4)));
        if (rank) Assert.Equal(2u, LinkPlaces.U32(its[3], 4));
    }

    /// <summary>Lib.esm's own actor owns an item of its container, with no global variable (-1). Mutagen reads that -1 as a record of each plugin that has the actor, so the item was another
    /// one in each: it got lost or was there twice, or the run ended with an error. The mods change the actor or not.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, "")]
    [InlineData(PluginStyle.Full, "Early")]
    [InlineData(PluginStyle.Light, "Early")]
    [InlineData(PluginStyle.Full, "Early Late")]
    [InlineData(PluginStyle.Light, "Early Late")]
    public void An_item_that_an_actor_owns_is_there_once_whoever_changes_the_actor(PluginStyle style, string changes)
    {
        using var game = Start();
        byte[] Owned() => [.. Id(0x01000805), .. Id(uint.MaxValue), .. BitConverter.GetBytes(1f)];   // L_Npc
        (string, byte[])[] Items(params uint[] items) => [("COCT", Id((uint)items.Length)), .. items.SelectMany(i => ((string, byte[])[])[("CNTO", [.. Id(i), .. Id(1)]), ("COED", Owned())])];
        Append(game, "Lib.esm", "L_Box", Items(0x01000801));
        void Change(Builder b, string name) { b.Top<Container>("L_Box").Items = null; if (changes.Contains(name)) b.Top<Npc>("L_Npc").HeightMax = 2; }
        Mod(game, "Early.esm", style, ["Lib.esm"], b => Change(b, "Early"));
        Append(game, "Early.esm", "L_Box", Items(0x01000801, 0x01000802));
        Mod(game, "Late.esm", style, ["Lib.esm"], b => { Change(b, "Late"); b.Mod.Containers.Single().Name = "Chest"; });
        Append(game, "Late.esm", "L_Box", Items(0x01000801));
        var (code, text) = Patch(game, "Early.esm", "Late.esm");
        Assert.True(code == 0, text);
        var fields = Fields(game, "L_Box");
        Assert.Equal(["Lib 801", "Lib 802"], fields.Where(f => f.Sig == "CNTO").Select(f => Record(game, f.Data, 0)));
        Assert.All(fields.Where(f => f.Sig == "COED"), f => Assert.Equal(("Lib 805", uint.MaxValue), (Record(game, f.Data, 0), LinkPlaces.U32(f.Data, 4))));
    }

    /// <summary>A light mod with a record 000874 renames a worldspace to "North Ridge", in which "th R" ends in 874. A name is no link.</summary>
    [Theory]
    [InlineData(PluginStyle.Light)]
    [InlineData(PluginStyle.Full)]
    public void Letters_of_a_worldspaces_name_are_no_link(PluginStyle style)
    {
        using var game = Start();
        Mod(game, "Early.esm", style, ["Lib.esm"], b => { for (int i = 0; i < 0x80; i++) b.Mod.Keywords.AddNew($"E_{i}"); b.Top<Worldspace>("L_World").Name = "North Ridge"; });
        Mod(game, "Late.esm", style, ["Lib.esm"], b => b.Top<Worldspace>("L_World").DistantLodMultiplier = 2);
        var (code, text) = Patch(game, "Early.esm", "Late.esm");
        Assert.True(code == 0, text);
        Assert.Equal("North Ridge\0"u8.ToArray(), Fields(game, "L_World").Single(f => f.Sig == "FULL").Data);
    }

    /// <summary>An actor's race override (ONA2) has flags (8), a number and a weapon, which is in the actor's keywords too. The game's file has a record 000008, and is no master of the patch.
    /// The weapon's number moves and the flags stay.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void A_weapon_behind_flags_that_look_like_a_record_is_followed(PluginStyle style)
    {
        using var game = new Game();
        game.Restore("Base.esm", 0x801, 8);
        game.Mod("Lib.esm", PluginStyle.Full, b => { b.Fill(4); b.Mod.Npcs.AddNew("L_Npc"); });
        game.Mod("Arms.esm", style, b => b.Fill(4));
        var weapon = Own(style, 2) | 0x801;
        Mod(game, "Early.esm", PluginStyle.Light, ["Lib.esm", "Arms.esm"], b => (b.Top<Npc>("L_Npc").Keywords ??= []).Add(ModKey.FromFileName("Arms.esm").MakeFormKey(0x801)), ("L_Npc", "ONA2", _ => [.. Id(8), .. Id(0), .. Id(weapon)]));
        Mod(game, "Late.esm", PluginStyle.Light, ["Lib.esm"], b => b.Top<Npc>("L_Npc").HeightMax = 3);
        var (code, text) = Patch(game, "Arms.esm", "Early.esm", "Late.esm");
        Assert.True(code == 0, text);
        Assert.DoesNotContain("Base.esm", GameData.HeaderMasters(game.PatchFile));
        Assert.Equal("Arms.esm 000801", game.Link("L_Npc", "KWDA"));
        var data = Fields(game, "L_Npc").Single(f => f.Sig == "ONA2").Data;
        Assert.Equal((8u, 0u, "Arms 801"), (LinkPlaces.U32(data, 0), LinkPlaces.U32(data, 4), Record(game, data, 8)));
    }

    /// <summary>A condition that uses aliases has a number where another has a record. The game's file has a record 000008, and Early.esm a record 000801, which 1.0002443 (3F800801) and a
    /// link past the end of the master list would name, cut to a light plugin's three digits.</summary>
    [Theory]
    [InlineData(8, false)]
    [InlineData(8, true)]
    [InlineData(0x3F800801, false)]
    [InlineData(-2, false)]
    public void An_alias_or_another_number_in_a_condition_stays(int number, bool baseIsMaster)
    {
        using var game = Start();
        game.Restore("Base.esm", 0x801, 8);
        Mod(game, "Early.esm", PluginStyle.Light, ["Lib.esm"], b => { if (baseIsMaster) (b.Top<Activator>("L_Acti").Keywords ??= []).Add(ModKey.FromFileName("Base.esm").MakeFormKey(0x800)); else b.Top<Activator>("L_Acti"); });
        Append(game, "Early.esm", "L_Acti", ("CTDA", Condition(682, 2, (uint)number, 0)));
        Mod(game, "Late.esm", PluginStyle.Light, ["Lib.esm"], b => b.Top<Activator>("L_Acti").Name = "Gate");
        var (code, text) = Patch(game, "Early.esm", "Late.esm");
        Assert.True(code == 0, text);
        Assert.Equal(Condition(682, 2, (uint)number, 0), Fields(game, "L_Acti").Single(f => f.Sig == "CTDA").Data);
    }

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

    /// <summary>A patch that has no full master: Mutagen reads a rank there as a record of the patch, so one of 256 or more can't be checked. The error says so, and nothing is written.</summary>
    [Theory]
    [InlineData(255)]
    [InlineData(256)]
    public void A_high_rank_in_a_patch_without_a_full_master_is_named(int rank)
    {
        using var game = new Game();
        game.Mod("Lib.esm", PluginStyle.Light, b => { b.Fill(4); b.Mod.Containers.AddNew("L_Box").Name = "Box"; b.Mod.Factions.AddNew("L_Faction"); });
        var faction = Stored(game, "Lib.esm", "L_Faction");
        Mod(game, "Early.esm", PluginStyle.Light, ["Lib.esm"], b => b.Top<Container>("L_Box"));
        Append(game, "Early.esm", "L_Box", ("COCT", Id(1)), ("CNTO", [.. Id(faction & 0xFFFFF000 | 0x801), .. Id(1)]), ("COED", [.. Id(faction), .. Id((uint)rank), .. BitConverter.GetBytes(1f)]));
        Mod(game, "Late.esm", PluginStyle.Light, ["Lib.esm"], b => b.Top<Container>("L_Box").Name = "Chest");
        var (code, stdout, stderr) = game.Patch("Base.esm", "Lib.esm", "Early.esm", "Late.esm");
        Assert.True(code == (rank < 256 ? 0 : 1), stdout + stderr);
        Assert.Equal(rank < 256, File.Exists(game.PatchFile));
        if (rank >= 256) Assert.Contains("the owner of one of its items has the faction rank 256, and a rank of 256 or more can't be checked in a patch without a full master", stdout + stderr);
    }

    /// <summary>Fields that Mutagen doesn't read on these types, whose links BuildKit's list doesn't have (its RecordCopy refuses the first, and knows a component only there). A patch would lose the
    /// field, so the record is refused for that, and no link in it can go wrong.</summary>
    [Theory]
    [InlineData("L_Box", "OBTS")]
    [InlineData("L_Key", "PRPS")]
    public void A_field_with_links_that_nobody_places_is_never_written(string record, string sig)
    {
        using var game = new Game();
        game.Mod("Lib.esm", PluginStyle.Full, b => { b.Fill(4); b.Mod.Containers.AddNew("L_Box").Name = "Box"; b.Mod.Keys.AddNew("L_Key").Name = "Key"; });
        var own = Own(PluginStyle.Light, 2) | 0x801;
        Mod(game, "Early.esm", PluginStyle.Light, ["Lib.esm"], b => { if (sig == "OBTS") b.Top<Container>("L_Box"); else b.Top<Key>("L_Key"); });
        (string, byte[])[] fields = sig == "OBTS" ? [("OBTS", [.. Id(1), .. Id(own), .. Id(0)])]
            : [("BFCB", "BGSPropertySheet_Component\0"u8.ToArray()), ("PRPS", [.. Id(own), .. Id(0), .. Id(own)]), ("BFCE", [])];
        Append(game, "Early.esm", record, fields);
        Mod(game, "Late.esm", PluginStyle.Light, ["Lib.esm"], b => { if (sig == "OBTS") b.Top<Container>("L_Box").Name = "Chest"; else b.Top<Key>("L_Key").Name = "Old key"; });
        var (code, text) = Patch(game, "Late.esm", "Early.esm");
        Assert.True(code == 2, text);
        Assert.Matches($@"(?m)^NOT KEPT: \w+ {record} .*\b{sig}\b.* from Early.esm can't be written", text);
        Assert.False(File.Exists(game.PatchFile));
    }

    /// <summary>Changes the stored fields of a mod's record.</summary>
    static void Change(Game game, string name, string record, Func<List<(string Sig, byte[] Data)>, IEnumerable<(string Sig, byte[] Data)>> change)
    {
        var path = Path.Combine(game.Data, name);
        var raw = RawPlugin.Read(path);
        var r = raw.Records().Single(r => PatchLinksTests.Edid(r) == record);
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r.WithSubrecords([.. change(r.Subrecords())]) });
        raw.Write(path);
    }

    /// <summary>The Creation Kit's notes on a surface block name its patterns. No list has that place, and 677 of the 730 such notes in real plugins have a link there.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, 1, 32)]
    [InlineData(PluginStyle.Light, 1, 24)]
    [InlineData(PluginStyle.Light, 2, 32)]
    public void The_pattern_in_a_surface_blocks_notes_is_followed(PluginStyle style, int count, int rest)
    {
        using var game = new Game();
        game.Mod("Lib.esm", PluginStyle.Full, b => { b.Fill(4); b.Mod.SurfaceBlocks.AddNew("L_Block").WHGT = 1; });
        Mod(game, "Early.esm", style, ["Lib.esm"], b => b.Top<SurfaceBlock>("L_Block"));
        byte[] Text(string text) => [.. Id((uint)text.Length), .. System.Text.Encoding.ASCII.GetBytes(text)];
        var own = Own(style, 2) | 0x801;
        byte[] notes = [.. Text("Mon Mar 17"), 1, .. Text("Mon Mar 17"), .. Text("Overlay"), .. Id((uint)count), .. Enumerable.Range(0, count).SelectMany(i => (byte[])[.. Id(own + (uint)i), 0]),
            .. Id(1), .. Id(1), .. Id(uint.MaxValue), .. Id(uint.MaxValue), .. new byte[rest - 16]];
        Change(game, "Early.esm", "L_Block", fields => [fields[0], ("BFCB", "BGSBlockEditorMetaData_Component\0"u8.ToArray()), ("DAT2", notes), ("BFCE", []), .. fields.Skip(1)]);
        Mod(game, "Late.esm", style, ["Lib.esm"], b => b.Top<SurfaceBlock>("L_Block").WHGT = 2);
        var (code, text) = Patch(game, "Late.esm", "Early.esm");
        Assert.True(code == 0, text);
        var data = Fields(game, "L_Block").Single(f => f.Sig == "DAT2").Data;
        var first = data.Length - rest - 5 * count;
        Assert.Equal(count, (int)LinkPlaces.U32(data, first - 4));
        Assert.Equal(Enumerable.Range(0, count).Select(i => $"Early {0x801 + i:X}"), Enumerable.Range(0, count).Select(i => Record(game, data, first + 5 * i)));
    }
}
