// 0.38.1: a link is renumbered by its place, never because its four bytes are the number of another link of the record. Each record here is one the
// audit of 2026-12-25 found: a hidden link whose number also stands elsewhere, a plain number that is the same as a link, and the places neither
// writer moved. Where the place can't be told, the edit is refused and names the record.
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.HiddenLinksTests;

namespace SfModCheck.Tests;

public class LinksByPlaceTests
{
    public static TheoryData<PluginStyle, uint> Styles() => HiddenMembersTests.Styles();

    /// <summary>Reflection data with a link after its type, as the game stores one.</summary>
    static byte[] Reflection(uint link) => [.. "BETH"u8, .. Id(8), .. Id(4), .. Id(1), .. "OBJT"u8, .. Id(12), .. Id(0xFFFFFF0D), .. Id(link), .. Id(0)];
    const int InReflection = 28;

    /// <summary>An object's bounds, with one of the six numbers given.</summary>
    static byte[] Bounds(uint number) => [.. Id(0), .. Id(0), .. Id(number), .. Id(0), .. Id(0), .. Id(0)];

    static byte[] Text(string text) => [.. Id((uint)text.Length + 1), .. Encoding.ASCII.GetBytes(text), 0];
    /// <summary>The block editor's list with these numbers.</summary>
    static byte[] Blocks(int end, params uint[] numbers) =>
        [.. Text("Mon Jan 01 00:00:00 2024"), 1, .. Text("Mon Jan 01 00:00:00 2024"), .. Text("Block"), .. Id((uint)numbers.Length), .. numbers.SelectMany(n => (byte[])[.. Id(n), 0]), .. Id(5), .. Id(7), .. new byte[end - 8]];

    /// <summary>One entry of a legendary item's costs, or of its keywords.</summary>
    static byte[] Entry(uint first, uint second, uint link) => [.. Id(first), .. Id(second), .. Id(link)];

    /// <summary>A plugin with one record that has these fields, and a keyword with this ID for them to name.</summary>
    static string Make(Game game, PluginStyle style, uint id, Action<PatchLinksTests.Builder> record, string[]? masters, params (string Sig, Func<uint, byte[]> Data)[] fields)
    {
        game.Mod("Mod.esm", style, b =>
        {
            b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = "M_Target" });
            record(b);
        }, masters, [.. fields.Select(f => ("M_Record", f.Sig, (Func<uint, byte[]>)(own => f.Data(own | id))))]);
        return Path.Combine(game.Data, "Mod.esm");
    }

    /// <summary>The masters, with the records 000001, 000002 and 0000FF, which a rank can be, and with 002FFF and 082FFF: the end of a link's type in reflection data and the start of the link read as one.</summary>
    static Game Masters()
    {
        var game = WithMasters();
        foreach (var name in new[] { "Base.esm", "Starfield.esm" })
        {
            var path = Path.Combine(game.Data, name);
            var raw = RawPlugin.Read(path);
            var keyword = raw.Records().Single(r => r.Type == "KYWD");
            var group = File.ReadAllBytes(path).AsSpan().IndexOf([.. "KYWD"u8, .. BitConverter.GetBytes(0)]);
            var bytes = File.ReadAllBytes(path);
            byte[] Copy(uint id) { var c = keyword.Bytes.ToArray(); Id(id).CopyTo(c, 12); return c; }
            byte[] more = [.. Copy(1), .. Copy(2), .. Copy(0xFF), .. Copy(0x2FFF), .. Copy(0x82FFF)];
            BitConverter.GetBytes(BitConverter.ToInt32(bytes, group - 4) + more.Length).CopyTo(bytes, group - 4);
            File.WriteAllBytes(path, [.. bytes[..(group + 16)], .. more, .. bytes[(group + 16)..]]);
        }
        return game;
    }

    static void Misc(PatchLinksTests.Builder b, uint? keyword = null)
    {
        var m = b.Mod.MiscItems.AddNew("M_Record");
        if (keyword is { } id) m.Keywords = [new FormLink<IKeywordGetter>(new FormKey(b.Mod.ModKey, id))];
    }

    static string At(Game game, string path, string sig, int at) => Reader(game, path, "Mod.esm")(BitConverter.ToUInt32(Field(path, "M_Record", sig), at));

    static void Refused(string mod, Game game, string field, params string[] args)
    {
        var (code, stdout, stderr) = Edit(mod, game, args);
        Assert.True(code != 0 && stdout.Contains("RESULT: REFUSED") && $"{stdout}{stderr}".Contains("M_Record") && $"{stdout}{stderr}".Contains($"in its {field} field"), stdout + stderr);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>A hidden link follows although its number also stands in the object's bounds, and those stay as they are.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void A_hidden_link_moves_and_the_same_number_in_the_bounds_stays(PluginStyle style, uint id)
    {
        using var game = Masters();
        var mod = Make(game, style, id, b => Misc(b), null, ("OBND", Bounds), ("REFL", Reflection));
        game.Mod("Same.esm", style, b => b.Fill(2));
        Kept(mod, game, "--add-master", "Same.esm");
        Assert.Equal($"Mod.esm {id:X6}", At(game, New(game), "REFL", InReflection));
        Assert.NotEqual(Field(mod, "M_Record", "REFL"), Field(New(game), "M_Record", "REFL"));
        Assert.Equal(Field(mod, "M_Record", "OBND"), Field(New(game), "M_Record", "OBND"));
    }

    /// <summary>The same when Mutagen lists the link at another place of the record: both links move, and each by its place.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void A_hidden_link_moves_beside_one_that_mutagen_lists(PluginStyle style, uint id)
    {
        using var game = Masters();
        var mod = Make(game, style, id, b => Misc(b, id), null, ("REFL", Reflection));
        game.Mod("Same.esm", style, b => b.Fill(2));
        Kept(mod, game, "--add-master", "Same.esm");
        Assert.Equal($"Mod.esm {id:X6}", At(game, New(game), "REFL", InReflection));
        Assert.Equal($"Mod.esm {id:X6}", At(game, New(game), "KWDA", 0));
        Assert.NotEqual(Field(mod, "M_Record", "KWDA"), Field(New(game), "M_Record", "KWDA"));
    }

    /// <summary>The keyword's number also stands in the bounds. Nobody can tell whether that is a link, so the record is named and nothing is changed.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void A_plain_number_that_is_the_same_as_a_link_is_refused(PluginStyle style, uint id)
    {
        using var game = Masters();
        var mod = Make(game, style, id, b => Misc(b, id), null, ("OBND", Bounds));
        game.Mod("Same.esm", style, b => b.Fill(2));
        Refused(mod, game, "OBND", "--add-master", "Same.esm");
    }

    /// <summary>A link at two real places, and its number once in the bounds, through every way to change the master list.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void A_link_at_two_places_and_its_number_once_more_is_refused(PluginStyle style, uint id)
    {
        using var game = Masters();
        game.Mod("Same.esm", style, b => b.Fill(2));
        var mod = Make(game, style, id, b => Misc(b, id), ["Same.esm"], ("OBND", Bounds), ("REFL", Reflection));
        game.Mod("Same2.esm", style, b => b.Fill(2));
        Refused(mod, game, "OBND", "--add-master", "Same2.esm");
    }

    static void Legendary(PatchLinksTests.Builder b) => b.Mod.LegendaryItems.AddNew("M_Record");

    /// <summary>A legendary item's three costs, each with a link and a count, and its keywords, whose index Mutagen takes for a link.</summary>
    static readonly (string Sig, Func<uint, byte[]> Data)[] Costs =
        [("CNAM", n => Entry(0, 3, n)), ("FNAM", n => [.. Entry(0, 1, n), .. Entry(1, 3, 0x801)]), ("KNAM", n => Entry(0, 3, n)), ("JNAM", n => [.. Entry(1, 6, 0x801), .. Entry(2, 10, n)])];

    [Theory, MemberData(nameof(Styles))]
    public void A_legendary_items_costs_follow(PluginStyle style, uint id)
    {
        using var game = Masters();
        var mod = Make(game, style, id, Legendary, null, Costs);
        game.Mod("Same.esm", style, b => b.Fill(2));
        Kept(mod, game, "--add-master", "Same.esm");
        foreach (var (sig, at) in new[] { ("CNAM", 8), ("FNAM", 8), ("KNAM", 8), ("JNAM", 20) })
        {
            Assert.Equal($"Mod.esm {id:X6}", At(game, New(game), sig, at));
            var (was, now) = (Field(mod, "M_Record", sig), Field(New(game), "M_Record", sig));
            Assert.NotEqual(was, now);
            Assert.Equal(was[..at], now[..at]);   // the ranks, the counts, the index and the other link
        }
    }

    /// <summary>When the first master moves, a cost to one of its records follows, and the index of a keyword stays.</summary>
    [Fact]
    public void A_legendary_items_index_is_no_link()
    {
        using var game = Masters();
        game.Mod("Late.esm", PluginStyle.Full, b => b.Fill(2));
        var mod = Make(game, PluginStyle.Full, 0x82F, Legendary, ["Late.esm"], [("CNAM", n => Entry(0, 3, n)), ("JNAM", _ => Entry(1, 6, 0xF))]);
        var bytes = File.ReadAllBytes(mod);   // Base.esm and Late.esm change places, and with them what the numbers mean
        var (a, b) = (bytes.AsSpan().IndexOf("Base.esm\0"u8), bytes.AsSpan().IndexOf("Late.esm\0"u8));
        "Late.esm\0"u8.CopyTo(bytes.AsSpan(a)); "Base.esm\0"u8.CopyTo(bytes.AsSpan(b));
        File.WriteAllBytes(mod, bytes);
        game.Mod("Third.esm", PluginStyle.Full, b => b.Fill(2));
        var found = LinkPlaces.Find(mod, [game.Data], [new FormKey(ModKey.FromFileName("Mod.esm"), Record(mod, "M_Record").FormId & 0xFFFFFF)], "test").Values.Single();
        Assert.Equal([(0x0200082Fu, 8), (0x0000000Fu, 8)], found.Links.OrderByDescending(p => p.Number).Select(p => (p.Number, p.At)));
        Assert.Empty(found.Unplaced);
    }

    [Theory, MemberData(nameof(Styles))]
    public void The_block_editors_list_follows(PluginStyle style, uint id)
    {
        foreach (var end in new[] { 32, 24 })
        {
            using var game = Masters();
            var mod = Make(game, style, id, b => b.Mod.SurfaceBlocks.AddNew("M_Record"), null, ("BFCE", _ => []), ("DAT2", n => Blocks(end, n, 0x801, n)), ("BFCB", _ => [.. "BGSBlockEditorMetaData_Component\0"u8]));
            game.Mod("Same.esm", style, b => b.Fill(2));
            var at = Field(mod, "M_Record", "DAT2").Length - end - 15;
            Assert.Equal($"Mod.esm {id:X6}", At(game, mod, "DAT2", at));
            Kept(mod, game, "--add-master", "Same.esm");
            Assert.Equal([$"Mod.esm {id:X6}", "Base.esm 000801", $"Mod.esm {id:X6}"], new[] { 0, 5, 10 }.Select(n => At(game, New(game), "DAT2", at + n)));
            Assert.NotEqual(Field(mod, "M_Record", "DAT2"), Field(New(game), "M_Record", "DAT2"));
        }
    }

    /// <summary>A list with another layout: nobody knows where its links are.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void A_block_editors_list_with_another_layout_is_refused(PluginStyle style, uint id)
    {
        using var game = Masters();
        var mod = Make(game, style, id, b => b.Mod.SurfaceBlocks.AddNew("M_Record"), null, ("BFCE", _ => []), ("DAT2", n => Blocks(28, n)), ("BFCB", _ => [.. "BGSBlockEditorMetaData_Component\0"u8]));
        game.Mod("Same.esm", style, b => b.Fill(2));
        Refused(mod, game, "DAT2", "--add-master", "Same.esm");
    }

    /// <summary>No public definition says that an AVMD's body part data is a link.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void The_body_part_data_of_an_avmd_is_refused(PluginStyle style, uint id)
    {
        using var game = Masters();
        var mod = Make(game, style, id, b => b.Mod.ActorValueModulations.AddNew("M_Record"), null, ("BFCE", _ => []), ("GNAM", n => Id(n)), ("BFCB", _ => [.. "BGSBodyPartInfo_Component\0"u8]));
        game.Mod("Same.esm", style, b => b.Fill(2));
        Refused(mod, game, "GNAM", "--add-master", "Same.esm");
    }

    /// <summary>Neither writer can read a talking activator, so each number in one that is a record's stops the edit, small IDs too.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void A_talking_activators_links_are_refused(PluginStyle style, uint id)
    {
        foreach (var (sig, data) in new (string, Func<uint, byte[]>)[] { ("MOLM", n => [1, 0, .. Id(n)]), ("KWDA", n => Id(n)), ("VNAM", n => Id(n)) })
        {
            using var game = Masters();
            var mod = Make(game, style, id, b => b.Mod.Activators.AddNew("M_Record"), null, (sig, data));
            var bytes = File.ReadAllBytes(mod);
            for (int at; (at = bytes.AsSpan().IndexOf("ACTI"u8)) >= 0;) "TACT"u8.CopyTo(bytes.AsSpan(at));
            File.WriteAllBytes(mod, bytes);
            game.Mod("Same.esm", style, b => b.Fill(2));
            Refused(mod, game, sig, "--add-master", "Same.esm");
        }
    }

    /// <summary>The commands that change a master's place in the list, and how the plugin lists its masters before.</summary>
    public static TheoryData<string, PluginStyle, uint> Commands()
    {
        var data = new TheoryData<string, PluginStyle, uint>();
        foreach (var command in new[] { "--sort-masters", "--drop-master", "copy", "clean" })
            foreach (var style in new[] { PluginStyle.Full, PluginStyle.Medium, PluginStyle.Light }) foreach (var id in new[] { 0x2Fu, 0x82Fu }) data.Add(command, style, id);
        return data;
    }

    /// <summary>A plugin whose record names a record of its master Low.esm, a master that gets another place.</summary>
    /// <param name="listed">whether Mutagen lists the link at another place of the record too</param>
    static string MakeFor(string command, Game game, PluginStyle style, uint id, bool listed, Action<PatchLinksTests.Builder>? record, params (string Sig, Func<uint, byte[]> Data)[] fields)
    {
        game.Mod("First.esm", style, b => b.Fill(2));
        game.Mod("Low.esm", style, b => b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = "L_Target" }), command == "--sort-masters" ? ["First.esm"] : null);
        string[] masters = command == "--sort-masters" ? ["Low.esm", "First.esm"] : ["First.esm", "Low.esm"];   // Low.esm needs First.esm in front of it
        var at = (uint)Array.IndexOf(masters, "Low.esm");
        var number = id | style switch { PluginStyle.Light => 0xFE000000 | at << 12, PluginStyle.Medium => 0xFD000000 | at << 16, _ => at + 1 << 24 };
        game.Mod("Mod.esm", style, b =>
        {
            if (record != null)
            {
                record(b);
                return;
            }
            var m = b.Mod.MiscItems.AddNew("M_Record");
            m.Keywords = [new FormLink<IKeywordGetter>(new FormKey(ModKey.FromFileName("Base.esm"), 0x2FFF))];   // Base.esm stays the first master of a copy
            if (listed) m.Keywords.Add(new FormLink<IKeywordGetter>(new FormKey(ModKey.FromFileName("Low.esm"), id)));
        }, masters, [.. fields.Select(f => ("M_Record", f.Sig, (Func<uint, byte[]>)(_ => f.Data(number))))]);
        return Path.Combine(game.Data, "Mod.esm");
    }

    static (int Code, string Text, string Path) Run(string command, string mod, Game game)
    {
        if (command == "copy")
        {
            var (code, stdout, stderr) = Copy(game, "--record", "M_Record");
            return (code, stdout + stderr, New(game));
        }
        if (command == "clean")
        {
            var (o, e, folder) = (new StringWriter(), new StringWriter(), New(game) + "-cleaned");
            var code = CleanCommand.Run([mod, "--out", folder, "--data", game.Data], "9.9.9", "byline", o, e);
            return (code, $"{o}{e}", Path.Combine(folder, "Mod.esm"));
        }
        var (c, text, err) = command == "--drop-master" ? Edit(mod, game, command, "First.esm") : Edit(mod, game, command);
        return (c, text + err, New(game));
    }

    /// <summary>A link that Mutagen doesn't list, with its number also in the bounds.</summary>
    [Theory, MemberData(nameof(Commands))]
    public void Every_command_moves_the_link_and_leaves_the_bounds(string command, PluginStyle style, uint id)
    {
        using var game = Masters();
        var mod = MakeFor(command, game, style, id, false, null, ("OBND", Bounds), ("REFL", Reflection));
        var (code, text, path) = Run(command, mod, game);
        Assert.True(code == 0, text);
        Assert.Equal($"Low.esm {id:X6}", At(game, path, "REFL", InReflection));
        Assert.NotEqual(Field(mod, "M_Record", "REFL"), Field(path, "M_Record", "REFL"));
        Assert.Equal(Field(mod, "M_Record", "OBND"), Field(path, "M_Record", "OBND"));
    }

    /// <summary>The number of a link that Mutagen lists, in the bounds: the plugin stays as it was, and the record is named.</summary>
    [Theory, MemberData(nameof(Commands))]
    public void No_command_changes_a_plain_number_that_is_the_same_as_a_link(string command, PluginStyle style, uint id)
    {
        using var game = Masters();
        var mod = MakeFor(command, game, style, id, true, null, ("OBND", Bounds));
        var (code, text, path) = Run(command, mod, game);
        Assert.True(!File.Exists(path) && (command == "clean" ? text.Contains("masters dropped: none") : code != 0 && text.Contains("OBND")), text);   // clean keeps the master
    }

    /// <summary>The costs of a legendary item and the block editor's list follow in every command.</summary>
    [Theory, MemberData(nameof(Commands))]
    public void Every_command_moves_the_links_at_the_new_places(string command, PluginStyle style, uint id)
    {
        foreach (var block in new[] { false, true })
        {
            using var game = Masters();
            var mod = block
                ? MakeFor(command, game, style, id, false, b => b.Mod.SurfaceBlocks.AddNew("M_Record"), ("BFCE", _ => []), ("DAT2", n => Blocks(32, n)), ("BFCB", _ => [.. "BGSBlockEditorMetaData_Component\0"u8]))
                : MakeFor(command, game, style, id, false, Legendary, [.. Costs.Select(c => (c.Sig, c.Data))]);
            var (code, text, path) = Run(command, mod, game);
            Assert.True(code == 0, text);
            foreach (var (sig, at) in block ? [("DAT2", Field(mod, "M_Record", "DAT2").Length - 32 - 5)] : new[] { ("CNAM", 8), ("FNAM", 8), ("KNAM", 8), ("JNAM", 20) })
            {
                Assert.Equal($"Low.esm {id:X6}", At(game, path, sig, at));
                Assert.NotEqual(Field(mod, "M_Record", sig), Field(path, "M_Record", sig));
            }
        }
    }

    /// <summary>New IDs for the plugin's own records: the links follow, and the same number in the bounds stops it.</summary>
    [Theory]
    [InlineData("--compact", "light")]
    [InlineData("--compact", "medium")]
    [InlineData("--renumber", "000900")]
    public void A_new_id_follows_by_the_place(string option, string value)
    {
        using var game = Masters();
        var mod = Make(game, PluginStyle.Full, 0x1182F, b => Misc(b), null, ("OBND", Bounds), ("REFL", Reflection));
        Kept(mod, game, option, value);
        var (was, now) = (Field(mod, "M_Record", "REFL"), Field(New(game), "M_Record", "REFL"));
        Assert.NotEqual(was, now);
        Assert.Equal(Record(New(game), "M_Target").FormId, BitConverter.ToUInt32(now, InReflection));
        Assert.Equal(Field(mod, "M_Record", "OBND"), Field(New(game), "M_Record", "OBND"));

        File.Delete(New(game));
        mod = Make(game, PluginStyle.Full, 0x1182F, b => Misc(b, 0x1182F), null, ("OBND", Bounds));
        Refused(mod, game, "OBND", option, value);
    }

    /// <summary>A float whose four bytes are a link's number: it stays beside a hidden link, and beside one that Mutagen lists the edit is refused.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void A_float_with_a_links_bytes_is_never_changed(PluginStyle style, uint id)
    {
        foreach (var listed in new[] { false, true })
        {
            using var game = Masters();
            var mod = Make(game, style, id, b => Misc(b, listed ? id : null), null, ("DATA", n => [.. Id(5), .. Id(n)]), ("REFL", Reflection));
            game.Mod("Same.esm", style, b => b.Fill(2));
            if (listed)
            {
                Refused(mod, game, "DATA", "--add-master", "Same.esm");
                continue;
            }
            Kept(mod, game, "--add-master", "Same.esm");
            Assert.Equal($"Mod.esm {id:X6}", At(game, New(game), "REFL", InReflection));
            Assert.Equal(Field(mod, "M_Record", "DATA"), Field(New(game), "M_Record", "DATA"));
        }
    }

    /// <summary>A patch copies the last mod's record: its hidden link follows, and the bounds stay, with the same link listed elsewhere in the record too.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void A_patch_moves_the_link_and_leaves_the_bounds(PluginStyle style, uint id)
    {
        foreach (var listed in new[] { false, true })
        {
            using var game = Masters();
            game.Mod("Early.esm", style, b => { b.Fill(2); b.Top<MiscItem>("B_Misc").Value = 7; });
            game.Mod("Late.esm", style, b =>
            {
                b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = "M_Target" });
                var m = b.Top<MiscItem>("B_Misc");
                m.Weight = 3;
                if (listed) m.Keywords = [new FormLink<IKeywordGetter>(new FormKey(b.Mod.ModKey, id))];
            }, null, [("B_Misc", "OBND", own => Bounds(own | id)), ("B_Misc", "DSDL", own => Id(own | id))]);
            var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
            Assert.True(code == 0, stdout + stderr + game.Report);
            Assert.Equal($"Late.esm {id:X6}", game.Link("B_Misc", "DSDL"));
            if (listed) Assert.Equal($"Late.esm {id:X6}", game.Link("B_Misc", "KWDA"));
            Assert.Equal(Field(Path.Combine(game.Data, "Late.esm"), "B_Misc", "OBND"), Field(game.PatchFile, "B_Misc", "OBND"));
        }
    }

    /// <summary>A light plugin has fewer spare numbers than this list has links.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void A_list_with_more_links_than_marks_is_still_right(PluginStyle style, uint id)
    {
        using var game = Masters();
        const int Many = 3000;
        var mod = Make(game, style, id, b =>
        {
            var list = b.Mod.FormLists.AddNew("M_Record");
            for (uint i = 0; i < Many; i++) list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(new FormKey(b.Mod.ModKey, 0x900 + i % 0x6FF)));
            list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(new FormKey(b.Mod.ModKey, id)));
        }, null);
        game.Mod("Same.esm", style, b => b.Fill(2));
        Kept(mod, game, "--add-master", "Same.esm");
        var (was, now) = (Links(game, mod), Links(game, New(game)));
        Assert.Equal(was, now);
        Assert.Equal($"Mod.esm {id:X6}", now[^1]);
        List<string> Links(Game g, string path) { var read = Reader(g, path, "Mod.esm"); return Record(path, "M_Record").Subrecords().Where(s => s.Sig == "LNAM").Select(s => read(BitConverter.ToUInt32(s.Data))).ToList(); }
    }

    /// <summary>An activator with a navmesh of its own: Mutagen reads that field's links, so another number in it is part of the geometry, whatever it looks like.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void A_number_in_an_activators_navmesh_is_no_link(PluginStyle style, uint id)
    {
        using var game = Masters();
        byte[] Navmesh(uint n) => [.. Id(17), .. Id(0xA5E9A03C), .. Id(0), .. Id(0), .. Id(1), .. Id(0), .. Id(n), .. Id(0), .. Id(0), .. new byte[7 * 4], .. new byte[32], .. new byte[4]];
        var mod = Make(game, style, id, b => b.Mod.Activators.AddNew("M_Record").Keywords = [new FormLink<IKeywordGetter>(new FormKey(b.Mod.ModKey, id))], null, ("NVNM", Navmesh));
        game.Mod("Same.esm", style, b => b.Fill(2));
        Kept(mod, game, "--add-master", "Same.esm");
        Assert.Equal(Field(mod, "M_Record", "NVNM"), Field(New(game), "M_Record", "NVNM"));
        Assert.Equal($"Mod.esm {id:X6}", At(game, New(game), "KWDA", 0));
    }

    /// <summary>`--redirect` sends a link at each of these places to the other record and leaves a plain number with the same bytes, and `--remove` keeps a
    /// record that one of them names. Where the place can't be told, both refuse. Moves: the field with the link; Stays: the one with the plain number.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void Redirect_and_remove_know_a_link_by_its_place(PluginStyle style, uint id)
    {
        byte[] Navmesh(uint n) => [.. Id(17), .. Id(0xA5E9A03C), .. Id(0), .. Id(0), .. Id(1), .. Id(0), .. Id(n), .. Id(0), .. Id(0), .. new byte[7 * 4], .. new byte[32], .. new byte[4]];
        var cases = new (string? Moves, int At, string? Stays, Action<PatchLinksTests.Builder> Record, (string, Func<uint, byte[]>)[] Fields)[]
        {
            ("KNAM", 8, null, Legendary, [("KNAM", n => Entry(0, 3, n))]),
            ("DAT2", Blocks(32, 0).Length - 37, null, b => b.Mod.SurfaceBlocks.AddNew("M_Record"), [("BFCE", _ => []), ("DAT2", n => Blocks(32, n)), ("BFCB", _ => [.. "BGSBlockEditorMetaData_Component\0"u8])]),
            ("REFL", InReflection, "OBND", b => Misc(b), [("OBND", Bounds), ("REFL", Reflection)]),
            ("KWDA", 0, "NVNM", b => b.Mod.Activators.AddNew("M_Record").Keywords = [new FormLink<IKeywordGetter>(new FormKey(b.Mod.ModKey, id))], [("NVNM", Navmesh)]),
            (null, 0, null, b => Misc(b, id), [("OBND", Bounds)]),
            (null, 0, null, b => b.Mod.ActorValueModulations.AddNew("M_Record"), [("BFCE", _ => []), ("GNAM", n => Id(n)), ("BFCB", _ => [.. "BGSBodyPartInfo_Component\0"u8])]),
        };
        foreach (var c in cases)
        {
            using var game = Masters();
            var mod = Make(game, style, id, b =>
            {
                b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id + 1), StarfieldRelease.Starfield) { EditorID = "M_Other" });
                c.Record(b);
            }, null, c.Fields);
            var (code, stdout, stderr) = Edit(mod, game, "--remove", "M_Target");
            Assert.True(code != 0 && stdout.Contains("RESULT: REFUSED") && stdout.Contains("M_Record"), stdout + stderr);
            (code, stdout, stderr) = Edit(mod, game, "--redirect", "M_Target=M_Other");
            Assert.True(c.Moves == null ? stdout.Contains("RESULT: REFUSED") && stdout.Contains("M_Record") : code == 0, stdout + stderr);
            if (c.Moves == null) continue;
            Assert.Equal($"Mod.esm {id + 1:X6}", At(game, New(game), c.Moves, c.At));
            if (c.Stays != null) Assert.Equal(Field(mod, "M_Record", c.Stays), Field(New(game), "M_Record", c.Stays));
        }
    }

    // ---- an owner's rank ----

    static byte[] Owned(uint owner, int second) => [.. Id(owner), .. BitConverter.GetBytes(second), .. BitConverter.GetBytes(1f)];

    /// <summary>A plugin with a box whose one item belongs to a faction or an actor of its master Low.esm. The item's count is the owner's rank too, where it can be.</summary>
    static string Box(string command, Game game, PluginStyle style, uint id, bool actor, Func<uint, int> second)
    {
        game.Mod("First.esm", style, b => b.Fill(2));
        game.Mod("Low.esm", style, b =>
        {
            var key = new FormKey(b.Mod.ModKey, id);
            if (actor) b.Mod.Npcs.Add(new Npc(key, StarfieldRelease.Starfield) { EditorID = "L_Owner" });
            else b.Mod.Factions.Add(new Faction(key, StarfieldRelease.Starfield) { EditorID = "L_Owner" });
            b.Mod.Globals.Add(new Global(new FormKey(b.Mod.ModKey, id + 1), StarfieldRelease.Starfield) { EditorID = "L_Global", Data = 1 });
        }, command == "--sort-masters" ? ["First.esm"] : null);
        string[] masters = command == "--sort-masters" ? ["Low.esm", "First.esm"] : ["First.esm", "Low.esm"];
        var at = (uint)Array.IndexOf(masters, "Low.esm");
        var number = id | style switch { PluginStyle.Light => 0xFE000000 | at << 12, PluginStyle.Medium => 0xFD000000 | at << 16, _ => at + 1 << 24 };
        var with = second(number);
        game.Mod("Mod.esm", style, b =>
        {
            var item = new FormLink<IItemGetter>(new FormKey(ModKey.FromFileName("Base.esm"), 0x800));
            b.Mod.Containers.AddNew("M_Record").Items =
            [
                new ContainerEntry
                {
                    Item = new ContainerItem { Item = item, Count = with is > 0 and < 256 ? with : 3 },
                    Data = new ExtraData { Owner = new FactionOwner { Faction = new FormLink<IFactionGetter>(new FormKey(ModKey.FromFileName("Low.esm"), id)), RequiredRank = 1 }, ItemCondition = 1 },
                },
            ];
        }, masters, ("M_Record", "COED", _ => Owned(number, with)));
        return Path.Combine(game.Data, "Mod.esm");
    }

    /// <summary>The rank of a faction owner is no link, whatever its number, and the count of the item isn't either.</summary>
    [Theory, MemberData(nameof(Commands))]
    public void Every_command_leaves_an_owners_rank_and_moves_its_faction(string command, PluginStyle style, uint id)
    {
        foreach (var rank in new[] { -1, 0, 1, 2, 255 })
        {
            using var game = Masters();
            var mod = Box(command, game, style, id, false, _ => rank);
            var (code, text, path) = Run(command, mod, game);
            Assert.True(code == 0, $"rank {rank}: {text}");
            Assert.Equal($"Low.esm {id:X6}", At(game, path, "COED", 0));
            Assert.NotEqual(Field(mod, "M_Record", "COED")[..4], Field(path, "M_Record", "COED")[..4]);
            Assert.Equal(Field(mod, "M_Record", "COED")[4..], Field(path, "M_Record", "COED")[4..]);
            Assert.Equal(Field(mod, "M_Record", "CNTO"), Field(path, "M_Record", "CNTO"));
        }
    }

    /// <summary>An actor's global variable is a link, and its -1 (the game's data has one) isn't.</summary>
    [Theory, MemberData(nameof(Commands))]
    public void Every_command_moves_an_actor_owners_global(string command, PluginStyle style, uint id)
    {
        foreach (var none in new[] { false, true })
        {
            using var game = Masters();
            var mod = Box(command, game, style, id, true, own => none ? -1 : (int)own + 1);
            var (code, text, path) = Run(command, mod, game);
            Assert.True(code == 0, text);
            Assert.Equal($"Low.esm {id:X6}", At(game, path, "COED", 0));
            if (none) Assert.Equal(Id(0xFFFFFFFF), Field(path, "M_Record", "COED")[4..8]);
            else Assert.Equal($"Low.esm {id + 1:X6}", At(game, path, "COED", 4));
        }
    }

    /// <summary>The first full master gets another place, or isn't in the new plugin: to Mutagen the rank is then a record of another plugin, and it still stays.</summary>
    [Theory]
    [InlineData("--sort-masters", false)]
    [InlineData("copy", false)]
    [InlineData("copy", true)]
    public void A_rank_stays_when_another_master_is_first(string command, bool into)
    {
        foreach (var rank in new[] { -1, 0, 1, 2, 255 })
        {
            using var game = WithMasters();
            game.Mod("Low.esm", PluginStyle.Full, b =>
            {
                b.Mod.Factions.Add(new Faction(new FormKey(b.Mod.ModKey, 0x2F), StarfieldRelease.Starfield) { EditorID = "L_Owner" });
                b.Mod.MiscItems.Add(new MiscItem(new FormKey(b.Mod.ModKey, 0x810), StarfieldRelease.Starfield) { EditorID = "L_Item" });
            });
            FormKey In(uint id) => new(ModKey.FromFileName("Low.esm"), id);
            game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.Containers.AddNew("M_Record").Items =
            [
                new ContainerEntry
                {
                    Item = new ContainerItem { Item = new FormLink<IItemGetter>(In(0x810)), Count = rank > 0 ? rank : 3 },
                    Data = new ExtraData { Owner = new FactionOwner { Faction = new FormLink<IFactionGetter>(In(0x2F)), RequiredRank = 1 }, ItemCondition = 1 },
                },
            ], ["Low.esm"], ("M_Record", "COED", _ => Owned(0x0100002F, rank)));
            var mod = Path.Combine(game.Data, "Mod.esm");
            if (command == "--sort-masters")
            {
                // Low.esm in front of Base.esm, which the sort puts back
                var bytes = File.ReadAllBytes(mod);
                var (a, b) = (bytes.AsSpan().IndexOf("Base.esm\0"u8), bytes.AsSpan().IndexOf("Low.esm\0"u8));
                Assert.True(a < b);
                game.Mod("Mod.esm", PluginStyle.Full, x => x.Fill(1), ["Low.esm"]);
                File.WriteAllBytes(mod, SwapFirstTwo(bytes));
            }
            if (into) game.Mod("Mine.esm", PluginStyle.Full, b => b.Fill(2));
            var (code, stdout, stderr) = command == "copy" ? Copy(game, ["--record", "M_Record", .. into ? new[] { "--into", Path.Combine(game.Data, "Mine.esm") } : []]) : Edit(mod, game, command);
            Assert.True(code == 0, $"rank {rank}: {stdout}{stderr}");
            Assert.Equal("Low.esm 00002F", Reader(game, New(game), null)(BitConverter.ToUInt32(Field(New(game), "M_Record", "COED"))));
            Assert.Equal(BitConverter.GetBytes(rank), Field(New(game), "M_Record", "COED")[4..8]);
            Assert.Equal(BitConverter.GetBytes(rank > 0 ? rank : 3), Field(New(game), "M_Record", "CNTO")[4..8]);
        }
    }

    /// <summary>A plugin whose copy of Low.esm's box has items with these owners. Low.esm has the faction 00082F, the actor 000830 and the global variable 000831, and no master has a record 000002.</summary>
    static string Boxes(Game game, PluginStyle style, params (uint Owner, uint Second)[] owned)
    {
        FormKey In(uint id) => new(ModKey.FromFileName("Low.esm"), id);
        var number = style switch { PluginStyle.Light => 0xFE000000, PluginStyle.Medium => 0xFD000000, _ => 0x01000000u };   // Low.esm, after Base.esm
        Container Of(int items) => new(In(0x820), StarfieldRelease.Starfield)
        {
            EditorID = "M_Record",
            Items = [.. Enumerable.Range(0, items).Select(_ => new ContainerEntry { Item = new ContainerItem { Item = new FormLink<IItemGetter>(In(0x810)), Count = 3 }, Data = new ExtraData { ItemCondition = 1 } })],
        };
        game.Mod("Low.esm", style, b =>
        {
            b.Mod.Factions.Add(new Faction(In(0x82F), StarfieldRelease.Starfield) { EditorID = "L_Faction" });
            b.Mod.Npcs.Add(new Npc(In(0x830), StarfieldRelease.Starfield) { EditorID = "L_Actor" });
            b.Mod.Globals.Add(new Global(In(0x831), StarfieldRelease.Starfield) { EditorID = "L_Global", Data = 1 });
            b.Mod.MiscItems.Add(new MiscItem(In(0x810), StarfieldRelease.Starfield) { EditorID = "L_Item" });
            b.Mod.Containers.Add(Of(0));
        });
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.Containers.Add(Of(owned.Length)), ["Low.esm"]);
        // each item's own owner, at its place
        var mod = Path.Combine(game.Data, "Mod.esm");
        var bytes = File.ReadAllBytes(mod);
        int at = 0;
        foreach (var (owner, second) in owned)
        {
            at += bytes.AsSpan(at).IndexOf((byte[])[.. "COED"u8, 12, 0]) + 6;
            byte[] data = [.. Id(owner == 0 ? 0 : number | owner), .. Id(second < 0x800 || second == uint.MaxValue ? second : number | second)];
            data.CopyTo(bytes, at);
        }
        File.WriteAllBytes(mod, bytes);
        return mod;
    }

    static (int Code, string[] Links, string Text) Checked(string mod, Game game)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit("check", mod, "--data", game.Data);
        return (code, [.. stdout.Split('\n').Where(l => l.StartsWith("ERROR") || l.StartsWith("WARNING")).Select(l => l.Trim())], stdout + stderr);
    }

    /// <summary>To Mutagen the rank 2 is the record 000002 of the first full master.</summary>
    [Theory, InlineData(PluginStyle.Full), InlineData(PluginStyle.Medium), InlineData(PluginStyle.Light)]
    public void Check_takes_no_rank_for_a_link(PluginStyle style)
    {
        using var game = WithMasters();
        var (code, found, text) = Checked(Boxes(game, style, (0x82F, 2), (0x82F, 1), (0x82F, uint.MaxValue), (0x830, 0x831), (0, 2)), game);
        Assert.True(code == 0 && found.Length == 0, text);
    }

    /// <summary>An actor's global variable that no plugin has is still an error, also when its number is the rank of another item's owner.</summary>
    [Theory, InlineData(PluginStyle.Full), InlineData(PluginStyle.Medium), InlineData(PluginStyle.Light)]
    public void Check_still_names_an_actor_owners_missing_global(PluginStyle style)
    {
        using var game = WithMasters();
        var (code, found, text) = Checked(Boxes(game, style, (0x82F, 2), (0x830, 0x832), (0x830, 2), (0x82F, 2)), game);
        Assert.True(code == 1 && found.Length == 2, text);
        Assert.Contains("links to 000832:Low.esm, which doesn't exist", found[0]);
        Assert.Contains("links to 000002:Base.esm, which doesn't exist", found[1]);
    }

    /// <summary>Nobody knows what the number after an owner that isn't there is, so it is still tested as a link.</summary>
    [Fact]
    public void Check_still_tests_the_number_after_an_owner_that_isnt_there()
    {
        using var game = WithMasters();
        var (code, found, text) = Checked(Boxes(game, PluginStyle.Full, (0x840, 2)), game);
        Assert.True(code == 1 && found.Length == 2, text);
        Assert.Contains("links to 000840:Low.esm, which doesn't exist", found[0]);
        Assert.Contains("links to 000002:Base.esm, which doesn't exist", found[1]);
    }

    /// <summary>The copy doesn't need Base.esm, so its first master is Low.esm, which has no record 000002 either.</summary>
    [Theory, InlineData(0x82F, false), InlineData(0x82F, true), InlineData(0, false), InlineData(0, true)]   // 0: the item has no owner
    public void A_copied_box_keeps_the_rank_of_its_owner(uint owner, bool asNew)
    {
        using var game = WithMasters();
        var mod = Boxes(game, PluginStyle.Full, (owner, 2));
        var (code, stdout, stderr) = Copy(game, ["--record", "M_Record", .. asNew ? new[] { "--as-new", "--prefix", "New_" } : []]);
        Assert.True(code == 0 && stdout.Contains("RESULT: KEPT"), stdout + stderr);
        var now = Field(New(game), asNew ? "New_M_Record" : "M_Record", "COED");
        Assert.Equal(["Low.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal([.. Id(owner), .. Field(mod, "M_Record", "COED")[4..]], now);
        Assert.Equal(Id(2), now[4..8]);
    }

    /// <summary>New IDs or a new master in front of the plugin's own records: an own faction follows, and the ranks stay.</summary>
    [Theory]
    [InlineData("--add-master", "Same.esm")]
    [InlineData("--compact", "light")]
    [InlineData("--compact", "medium")]
    [InlineData("--renumber", "000900")]
    public void An_own_factions_rank_stays_under_new_ids(string option, string value)
    {
        foreach (var rank in new[] { -1, 0, 1, 2, 255 })
        {
            using var game = Masters();
            var item = new FormLink<IItemGetter>(new FormKey(ModKey.FromFileName("Base.esm"), 0x800));
            game.Mod("Same.esm", PluginStyle.Full, b => b.Fill(2));
            game.Mod("Mod.esm", PluginStyle.Full, b =>
            {
                var key = new FormKey(b.Mod.ModKey, 0x1182F);
                b.Mod.Factions.Add(new Faction(key, StarfieldRelease.Starfield) { EditorID = "M_Target" });
                b.Mod.Containers.AddNew("M_Record").Items =
                [
                    new ContainerEntry
                    {
                        Item = new ContainerItem { Item = item, Count = rank > 0 ? rank : 3 },
                        Data = new ExtraData { Owner = new FactionOwner { Faction = new FormLink<IFactionGetter>(key), RequiredRank = 1 }, ItemCondition = 1 },
                    },
                ];
            }, null, ("M_Record", "COED", own => Owned(own | 0x1182F, rank)));
            Kept(Path.Combine(game.Data, "Mod.esm"), game, option, value);
            var now = Field(New(game), "M_Record", "COED");
            Assert.Equal(Record(New(game), "M_Target").FormId, BitConverter.ToUInt32(now));
            Assert.NotEqual(Field(Path.Combine(game.Data, "Mod.esm"), "M_Record", "COED")[..4], now[..4]);
            Assert.Equal(BitConverter.GetBytes(rank), now[4..8]);
        }
    }

    /// <summary>The owner is a record of another type, so nobody can say what the number after it is: the edit is refused, and names the field.</summary>
    [Fact]
    public void An_owner_that_is_neither_actor_nor_faction_is_refused()
    {
        using var game = Masters();
        var mod = Box("--sort-masters", game, PluginStyle.Full, 0x82F, true, own => (int)own + 1);
        var bytes = File.ReadAllBytes(Path.Combine(game.Data, "Low.esm"));
        for (int at; (at = bytes.AsSpan().IndexOf("NPC_"u8)) >= 0;) "KYWD"u8.CopyTo(bytes.AsSpan(at));
        File.WriteAllBytes(Path.Combine(game.Data, "Low.esm"), bytes);
        Refused(mod, game, "COED", "--sort-masters");
    }

    /// <summary>Both proofs see a rank that was changed as a link is.</summary>
    [Fact]
    public void The_proofs_see_a_changed_rank()
    {
        using var game = Masters();
        var mod = Box("--sort-masters", game, PluginStyle.Full, 0x2F, false, _ => -1);
        var source = LinkPlaces.Open(mod, [game.Data]);
        var now = new IdMap("", Style.Full, [("Base.esm", Style.Full), ("First.esm", Style.Full), ("Low.esm", Style.Full), ("Mod.esm", Style.Full)]);
        var recode = new IdRecode(source.Ids, now, _ => Style.Full);
        var was = Field(mod, "M_Record", "COED");
        byte[] right = [.. Id(0x0200002F), .. was[4..]], wrong = [.. Id(0x0200002F), .. Id(0x03FFFFFF), .. was[8..]];
        Assert.True(CopyProof.OnlyRenumbered("CONT", ("COED", was), ("COED", right), recode, n => n, source));
        Assert.False(CopyProof.OnlyRenumbered("CONT", ("COED", was), ("COED", wrong), recode, n => n, source));
        Assert.False(EditProof.NoRankChanged([("COED", was)], [("COED", right)]));
        Assert.True(EditProof.NoRankChanged([("COED", was)], [("COED", wrong)]));
    }

    /// <summary>A plugin's first two masters change places in the header; the numbers of a plugin with links to the second only are given for it.</summary>
    static byte[] SwapFirstTwo(byte[] b)
    {
        int size = BitConverter.ToInt32(b, 4), first = -1, second = -1;
        var fields = new List<byte[]>();
        for (int at = 24; at < 24 + size;)
        {
            var length = 6 + BitConverter.ToUInt16(b, at + 4);
            fields.Add(b[at..(at + length)]);
            at += length;
        }
        for (int i = 0; i < fields.Count; i++) if (fields[i].AsSpan().StartsWith("MAST"u8)) { if (first < 0) first = i; else if (second < 0) second = i; }
        (fields[first], fields[second]) = (fields[second], fields[first]);
        byte[] made = [.. b[..24], .. fields.SelectMany(f => f), .. b[(24 + size)..]];
        // the links to Low.esm had the number 01 and have 00 now
        for (int at = 24 + size; at + 4 <= made.Length; at++)
            if (BitConverter.ToUInt32(made, at) is 0x0100002F or 0x01000810) made[at + 3] = 0;
        return made;
    }
}
