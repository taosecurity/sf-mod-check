// `edit --add-master` and `edit --sort-masters` (0.37.0): a new master list, with every number, link, group label and ONAM entry that
// changes with it. Made-up plugins only (CopyCommandTests.Made and World). Numbers are read by each file's own master list.
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class EditMastersTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");

    static (int Code, string Stdout, string Stderr) Edit(Game game, params string[] args) => EditFile(game, Input(game), New(game), args);

    internal static (int Code, string Stdout, string Stderr) EditFile(Game game, string input, string output, params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = EditCommand.Run([input, "--out", output, "--data", game.Data, "--quiet", .. args], "9.9.9", "byline", o, e);
        return (code, o.ToString(), e.ToString());
    }

    static void Ok(Game game, params string[] args)
    {
        var before = File.ReadAllBytes(Input(game));
        var (code, stdout, stderr) = Edit(game, args);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("RESULT: KEPT (3 proofs passed; New.esm; ", stdout);
        Assert.Equal(before, File.ReadAllBytes(Input(game)));
    }

    /// <summary>What a field's numbers mean, by the file's own master list; the plugin itself is "own".</summary>
    static string Meant(Game game, string path, string record, string sig, int at = 0)
    {
        var name = Path.GetFileName(path);
        Style StyleOf(string n) => RawHeader.Read(n == name ? path : Path.Combine(game.Data, n))!.Style;
        var ids = new IdMap(name, StyleOf(name), GameData.HeaderMasters(path).Select(m => (m, StyleOf(m))));
        var data = Record(path, record).Subrecords().Single(s => s.Sig == sig).Data;
        return string.Join(", ", Enumerable.Range(0, (data.Length - at) / 4).Select(i => ids.Decode(BitConverter.ToUInt32(data, at + i * 4))).Select(d => $"{(d.File == name ? "own" : d.File)} {d.Local:X6}"));
    }

    /// <summary>Mod.esm in every style with a link of each kind: to masters and to itself, one Mutagen keeps as bytes, one in a script's struct
    /// and one in a perk's text.</summary>
    static Game Mod(PluginStyle style, params string[] masters)
    {
        var game = new Game();
        game.Mod("Full.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Full2.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Medium.esm", PluginStyle.Medium, b => b.Fill(4));
        game.Mod("Medium2.esm", PluginStyle.Medium, b => b.Fill(4));
        game.Mod("Small.esm", PluginStyle.Light, b => b.Fill(4));
        game.Mod("Small2.esm", PluginStyle.Light, b => b.Fill(4), ["Small.esm"]);
        game.Mod("Late.esm", PluginStyle.Full, b => b.Fill(4), ["Medium2.esm", "Small2.esm"]);
        uint own = style switch { PluginStyle.Light => 0xFE000000 | (uint)masters.Count(m => m.StartsWith("Small")) << 12, PluginStyle.Medium => 0xFD000000 | (uint)masters.Count(m => m.StartsWith("Medium")) << 16,
            _ => (uint)(1 + masters.Count(m => m.StartsWith("Full") || m.StartsWith("Late"))) << 24 };
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(4);
            var m = b.Top<MiscItem>("B_Misc");
            m.Value = 77;
            m.Keywords = [Keyword("000801:Base.esm"), Keyword("000801:Mod.esm"), .. masters.Select(x => Keyword($"000802:{x}"))];
            b.Mod.Quests.AddNew("M_Scripted").VirtualMachineAdapter = new QuestAdapter
            {
                Scripts = { new ScriptEntry { Name = "Test:Holder", Properties = { new ScriptStructProperty { Name = "One", Members = { new ScriptEntry { Properties =
                    { new ScriptObjectProperty { Name = "Target", Object = new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory("000802:Mod.esm")) } } } } } } } },
            };
            b.Mod.Perks.AddNew("M_Perk").Ranks.Add(new PerkRank { Activities = new ExtendedList<Activity> { new Activity { ATAN = "Actor Value",
                Configuration = $"{{\"Count\":[\"{own | 0x803}\"],\"Stream\":[\"{own | 0x803}\",2049,\"{own | 0x801}\"],\"Type\":\"X\"}}" } } });
        }, masters, ("B_Misc", "DSDL", first => Id(first | 0x802)));
        return game;
    }

    /// <summary>A full plugin that was a light one can still have own links in the light form, and a new light master takes the number they have.</summary>
    [Fact]
    public void An_own_link_in_the_light_form_makes_room_for_a_light_master()
    {
        using var game = Mod(PluginStyle.Full, "Small.esm");
        var bytes = File.ReadAllBytes(Input(game));
        int at = bytes.AsSpan().IndexOf((byte[])[.. "KWDA"u8, 12, 0]) + 6 + 4;
        Assert.Equal(0x01000801u, BitConverter.ToUInt32(bytes, at));
        Id(0xFE001801).CopyTo(bytes, at);
        File.WriteAllBytes(Input(game), bytes);
        Ok(game, "--add-master", "Small2.esm");
        Assert.Equal("Base.esm 000801, own 000801, Small.esm 000802", Meant(game, New(game), "B_Misc", "KWDA"));
        Assert.Equal(0xFE002801u, BitConverter.ToUInt32(Record(New(game), "B_Misc").Subrecords().Single(s => s.Sig == "KWDA").Data, 4));
    }

    static uint[] Stream(string path) =>
        [.. PerkActivityLinks.Places(Record(path, "M_Perk").Subrecords().Single(s => s.Sig == "ATAV").Data).Select(p => p.Number)];

    /// <summary>A new master moves only the numbers of its own style's list: here the plugin's own records, in each form. Every link still names
    /// the same record, and dropping the master again gives the input's bytes.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, "Full2.esm", 0x02000800u, 0x03000800u)]
    [InlineData(PluginStyle.Full, "Small2.esm", 0x02000800u, 0x02000800u)]
    [InlineData(PluginStyle.Full, "Medium2.esm", 0x02000800u, 0x02000800u)]
    [InlineData(PluginStyle.Medium, "Medium2.esm", 0xFD010800u, 0xFD020800u)]
    [InlineData(PluginStyle.Medium, "Full2.esm", 0xFD010800u, 0xFD010800u)]
    [InlineData(PluginStyle.Light, "Small2.esm", 0xFE001800u, 0xFE002800u)]
    [InlineData(PluginStyle.Light, "Full2.esm", 0xFE001800u, 0xFE001800u)]
    public void A_new_master_goes_to_the_end_and_every_link_keeps_its_record(PluginStyle style, string master, uint was, uint now)
    {
        string[] masters = ["Full.esm", "Medium.esm", "Small.esm"];
        using var game = Mod(style, masters);
        Ok(game, "--add-master", master);
        Assert.Equal(["Base.esm", .. masters, master], GameData.HeaderMasters(New(game)));
        Assert.Equal((was, now), (Record(Input(game), "Mod_K0").FormId, Record(New(game), "Mod_K0").FormId));
        Assert.Equal("Base.esm 000801, own 000801, Full.esm 000802, Medium.esm 000802, Small.esm 000802", Meant(game, New(game), "B_Misc", "KWDA"));
        Assert.Equal("own 000802", Meant(game, Input(game), "B_Misc", "DSDL"));
        Assert.Equal("own 000802", Meant(game, New(game), "B_Misc", "DSDL"));
        var first = now & 0xFFFFF000;
        Assert.Equal([first | 0x803, 2049u, first | 0x801], Stream(New(game)));
        Assert.Contains($"\"Count\":[\"{was & 0xFFFFF000 | 0x803}\"]", Encoding.UTF8.GetString(Record(New(game), "M_Perk").Bytes));   // only the Stream names forms
        Assert.True(Record(New(game), "M_Scripted").Bytes.AsSpan().IndexOf(Id(first | 0x802)) > 0);
        Assert.Equal(was == now, Records(Input(game)).Zip(Records(New(game))).All(p => p.First.Bytes.AsSpan().SequenceEqual(p.Second.Bytes)));

        if (was != now) return;   // --drop-master refuses numbers in a perk's text
        var back = Path.Combine(game.Dir, "Back.esm");
        var (code, stdout, stderr) = EditFile(game, New(game), back, "--drop-master", master, "--masters-dir", game.Data);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(File.ReadAllBytes(Input(game)), File.ReadAllBytes(back));
    }

    /// <summary>A number in a perk's text gets longer when the plugin's own go from 05 to 06, so the places after it shift.</summary>
    [Fact]
    public void A_number_in_a_perks_text_can_get_longer()
    {
        using var game = new Game();
        string[] fulls = [.. Enumerable.Range(1, 5).Select(i => $"Full{i}.esm")];
        foreach (var m in fulls) game.Mod(m, PluginStyle.Full, b => b.Fill(1));
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            b.Mod.Perks.AddNew("M_Perk").Ranks.Add(new PerkRank { Activities = new ExtendedList<Activity> { new Activity { ATAN = "Actor Value", Configuration = $"{{\"Stream\":[\"{0x05000803}\",\"{0x05000801}\"]}}" } } });
        }, fulls[..4]);
        Ok(game, "--add-master", fulls[4]);
        Assert.Equal([0x06000803u, 0x06000801u], Stream(New(game)));
    }

    [Theory]
    [InlineData("M_Misc")]
    [InlineData("M_Ref")]
    public void Dropping_the_new_master_gives_the_input_back(string what)
    {
        using var game = what == "M_Ref" ? World() : new Game();
        if (what != "M_Ref") game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(3); b.Mod.MiscItems.AddNew(what).Keywords = [Keyword("000801:Base.esm"), Keyword("000801:Mod.esm")]; });
        game.Mod("Other.esm", PluginStyle.Full, b => b.Fill(2));
        Ok(game, "--add-master", "Other.esm");
        Assert.NotEqual(Record(Input(game), what).FormId, Record(New(game), what).FormId);
        var back = Path.Combine(game.Dir, "Back.esm");
        var (code, stdout, stderr) = EditFile(game, New(game), back, "--drop-master", "Other.esm", "--masters-dir", game.Data);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(File.ReadAllBytes(Input(game)), File.ReadAllBytes(back));
    }

    /// <summary>A light plugin can store its own records in the full form, which a full master moves and a light one doesn't.</summary>
    [Theory]
    [InlineData("Full2.esm", 0x02000800u)]
    [InlineData("Small2.esm", 0x01000800u)]
    public void Own_records_in_the_full_form_keep_that_form(string master, uint now)
    {
        using var game = new Game();
        game.Mod("Full2.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Small2.esm", PluginStyle.Light, b => b.Fill(1));
        game.Mod("Mod.esm", PluginStyle.Light, b => { b.Fill(4); b.Mod.MiscItems.AddNew("M_Misc").Keywords = [Keyword("000801:Mod.esm")]; });
        var d = File.ReadAllBytes(Input(game));
        for (int i = 0; i + 4 <= d.Length; i++)
            if (BitConverter.ToUInt32(d, i) is >= 0xFE000800 and < 0xFE000810 and var number) BitConverter.TryWriteBytes(d.AsSpan(i), number & 0xFFF | 0x01000000);
        File.WriteAllBytes(Input(game), d);
        Ok(game, "--add-master", master);
        Assert.Equal(now, Record(New(game), "Mod_K0").FormId);
        Assert.Equal("own 000801", Meant(game, New(game), "M_Misc", "KWDA"));
    }

    /// <summary>The end of a navmesh map's entry holds FormIDs that Mutagen keeps as bytes, and light and medium plugins of the Creation Kit store
    /// their own in the full form there. A new full master takes that number, so each has to move.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void A_navmesh_maps_traversals_follow(PluginStyle style)
    {
        using var game = new Game();
        game.Mod("Full2.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(4);
            var end = Bytes.Traversal(0x01000800, 0x01000801);
            Id(0x01000802).CopyTo(end, 4 + 4);     // the traversal's cell
            Id(0x00000801).CopyTo(end, 4 + 8);     // its traversal record, a master's
            Id(0x01000803).CopyTo(end, 4 + 60 + 1 + 8);   // the parent cell
            b.Mod.NavigationMeshInfoMaps.AddNew("M_Navi").MapInfos.Add(new NavigationMapInfo { NavigationMesh = new FormLink<INavigationMeshGetter>(FormKey.Factory("000800:Mod.esm")), Data = new byte[20], Unknown = end });
        });
        Ok(game, "--add-master", "Full2.esm");
        static uint[] Numbers(string path) => Record(path, "M_Navi").Subrecords().Single(s => s.Sig == "NVMI").Data is var d ? [.. new[] { 44, 48, 92, 96, 109 }.Select(at => BitConverter.ToUInt32(d, at))] : [];
        Assert.Equal([0x01000802u, 0x801u, 0x01000800u, 0x01000801u, 0x01000803u], Numbers(Input(game)));
        Assert.Equal([0x02000802u, 0x801u, 0x02000800u, 0x02000801u, 0x02000803u], Numbers(New(game)));
    }

    /// <summary>A snap link to the plugin's own object can be in the full form (seen in a plugin that a tool converted to medium; the game's own
    /// plugins don't have them). Mutagen doesn't list it, and RecordCopy knows only the form of the plugin's records.</summary>
    [Theory]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void A_snap_link_in_the_full_form_follows(PluginStyle style)
    {
        using var game = new Game();
        game.Mod("Full2.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Mod.esm", style, b => { b.Fill(4); b.Ref().Scale = 2; }, null, ("B_Ref", "XSL1", own => [.. Id(2), .. Id(0x01000802), .. Id(1), .. Id(own | 0x803), .. Id(1)]));
        Ok(game, "--add-master", "Full2.esm");
        Assert.Equal("Base.esm 000002, own 000802, Base.esm 000001, own 000803, Base.esm 000001", Meant(game, New(game), "B_Ref", "XSL1"));
        Assert.Equal(0x02000802u, BitConverter.ToUInt32(Record(New(game), "B_Ref").Subrecords().Single(s => s.Sig == "XSL1").Data, 4));
    }

    /// <summary>Each style is sorted by itself: Small2 needs Small and Late needs Medium2 and Small2, so the light and medium numbers swap and
    /// the full ones stay.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Sorting_puts_each_master_after_its_own(PluginStyle style)
    {
        using var game = Mod(style, "Full.esm", "Late.esm", "Medium.esm", "Small2.esm", "Medium2.esm", "Small.esm");
        Ok(game, "--sort-masters");
        Assert.Equal(["Base.esm", "Full.esm", "Small.esm", "Small2.esm", "Medium2.esm", "Late.esm", "Medium.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal(Meant(game, Input(game), "B_Misc", "KWDA"), Meant(game, New(game), "B_Misc", "KWDA"));
        Assert.Contains("Late.esm 000802, Medium.esm 000802, Small2.esm 000802, Medium2.esm 000802, Small.esm 000802", Meant(game, New(game), "B_Misc", "KWDA"));
        uint[] Numbers(string path) => [.. Enumerable.Range(2, 6).Select(i => BitConverter.ToUInt32(Record(path, "B_Misc").Subrecords().Single(s => s.Sig == "KWDA").Data, i * 4))];
        Assert.Equal([0x01000802u, 0x02000802u, 0xFD000802u, 0xFE000802u, 0xFD010802u, 0xFE001802u], Numbers(Input(game)));
        Assert.Equal([0x01000802u, 0x02000802u, 0xFD010802u, 0xFE001802u, 0xFD000802u, 0xFE000802u], Numbers(New(game)));
        Assert.Equal(Records(Input(game)).Select(r => r.FormId), Records(New(game)).Select(r => r.FormId));   // its own don't move
        var (code, stdout, _) = EditFile(game, New(game), Path.Combine(game.Dir, "Again.esm"), "--sort-masters", "--masters-dir", game.Data);
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: REFUSED (New.esm's masters are in order already (Base.esm, Full.esm, ", stdout);
    }

    /// <summary>The files the game loads first go first, in its order, and the ship blueprints last. The rest stays as it is.</summary>
    [Fact]
    public void Official_files_go_where_the_game_loads_them()
    {
        using var game = new Game();
        foreach (var m in new[] { "SFBGS003.esm", "ShatteredSpace.esm", "BlueprintShips-Starfield.esm", "Zed.esm", "Abc.esm" }) game.Mod(m, PluginStyle.Full, b => b.Fill(1));
        File.Copy(Path.Combine(game.Data, "Base.esm"), Path.Combine(game.Data, "Starfield.esm"));
        Func<string, string?> find = EditProof.MasterFinder([game.Data]);
        // every made-up plugin needs Base.esm, so it goes before the first of them
        Assert.Equal(["Starfield.esm", "Base.esm", "ShatteredSpace.esm", "sfbgs003.esm", "Zed.esm", "Abc.esm", "BlueprintShips-Starfield.esm"],
            MasterList.Sorted(["Base.esm", "BlueprintShips-Starfield.esm", "Zed.esm", "sfbgs003.esm", "Abc.esm", "ShatteredSpace.esm", "Starfield.esm"], find));
    }

    /// <summary>A master whose file is spelled in other letter case than its name in the header is found, on Linux too.</summary>
    [Fact]
    public void A_master_in_other_letter_case_is_found()
    {
        using var game = Mod(PluginStyle.Full, "Full.esm", "Late.esm", "Medium.esm", "Small2.esm", "Medium2.esm", "Small.esm");
        File.Move(Path.Combine(game.Data, "Full.esm"), Path.Combine(game.Data, "full.esm"));
        Ok(game, "--sort-masters");
        Assert.Equal(["Base.esm", "Full.esm", "Small.esm", "Small2.esm", "Medium2.esm", "Late.esm", "Medium.esm"], GameData.HeaderMasters(New(game)));
    }

    /// <summary>The edits that change text and the light flag go in the same run, on records whose numbers and links change.</summary>
    [Fact]
    public void The_other_edits_go_in_the_same_run()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Late.esm", PluginStyle.Full, b => b.Fill(1), ["Early.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            var m = b.Mod.Messages.AddNew("M_Msg");
            m.Name = "Title"; m.Description = "Old words"; m.OwnerQuest = b.Mod.Quests.AddNew("M_Quest").ToNullableLink<IQuestGetter>();
        }, ["Late.esm"]);
        Ok(game, "--add-master", "Early.esm", "--sort-masters", "--set-text", "M_Msg", "--text", "New and longer words", "--rename-editorids", "M_=Much_Longer_", "--set-light");
        Assert.Equal(["Base.esm", "Early.esm", "Late.esm"], GameData.HeaderMasters(New(game)));
        var msg = Record(New(game), "Much_Longer_Msg");
        Assert.Equal(0x03000000u, msg.FormId & 0xFF000000);
        Assert.Equal("New and longer words\0"u8.ToArray(), msg.Subrecords().Single(s => s.Sig == "DESC").Data);
        Assert.Equal(Record(New(game), "Much_Longer_Quest").FormId, BitConverter.ToUInt32(msg.Subrecords().Single(s => s.Sig == "QNAM").Data));
        Assert.Equal(Style.Light, RawHeader.Read(New(game))!.Style);
    }

    /// <summary>Group labels, links between the plugin's records and ONAM follow when the plugin's own numbers move.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    public void Groups_and_ONAM_follow(PluginStyle style)
    {
        using var game = World(style);
        game.Mod("Other.esm", style, b => b.Fill(2));
        Ok(game, "--add-master", "Other.esm");
        var (layout, header) = (Layout(game), Header(game));
        File.Copy(Input(game), New(game), true);
        Assert.Equal(Layout(game), layout);
        Assert.Equal(Header(game), header);
        Assert.Contains("M_Ref 9:M_Cell 6:M_Cell 3 2 0", layout);
        Assert.Contains("B_Ref", header.Onam);
    }

    /// <summary>ONAM's numbers change when full masters are sorted, and a list in order is in order again.</summary>
    [Fact]
    public void ONAM_is_sorted_again()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Late.esm", PluginStyle.Full, b => b.Fill(1), ["Early.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); b.Ref().Scale = 2; }, ["Late.esm", "Early.esm"]);
        var bytes = File.ReadAllBytes(Input(game));
        var fields = Subrecords.Parse(bytes.AsSpan(24, BitConverter.ToInt32(bytes, 4)), out _)
            .Select(f => f.Type == "ONAM" ? (f.Type, [.. f.Data, .. Id(0x01000900), .. Id(0x02000901)]) : f).ToList();
        var header = Clean.PackHeader(bytes.AsSpan(0, 24).ToArray(), fields);
        File.WriteAllBytes(Input(game), [.. header, .. bytes.AsSpan(24 + BitConverter.ToInt32(bytes, 4))]);
        uint[] Onam(string path) => [.. RawPlugin.Read(path).Header.Subrecords().Where(f => f.Sig == "ONAM").SelectMany(f => Enumerable.Range(0, f.Data.Length / 4).Select(i => BitConverter.ToUInt32(f.Data, i * 4)))];
        var before = Onam(Input(game));
        Assert.Equal([0x01000900u, 0x02000901u], before[^2..]);
        Ok(game, "--sort-masters");
        Assert.Equal([.. before[..^2], 0x01000901u, 0x02000900u], Onam(New(game)));   // 01 and 02 changed places, and so did the entries
    }

    /// <summary>An added master can have changed a record the plugin changes too. The plugin isn't worse for it, so gap compares with the masters
    /// the input had.</summary>
    [Fact]
    public void A_new_master_with_another_version_of_a_record_is_no_loss()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Top<MiscItem>("B_Misc").Value = 77);
        game.Mod("Other.esm", PluginStyle.Full, b => b.Top<MiscItem>("B_Misc").Keywords = [Keyword("000801:Base.esm")]);
        Ok(game, "--add-master", "Other.esm");
        Assert.Contains("KWDA", GapCheck.Check(New(game), [game.Data]).Warnings.Single());   // gap by itself says so
    }

    [Theory]
    [InlineData("there", "--add-master Full.esm", "Full.esm is a master of Mod.esm already.")]
    [InlineData("twice", "--add-master Full2.esm --add-master full2.esm", "full2.esm is named by --add-master twice.")]
    [InlineData("self", "--add-master mod.esm", "--add-master mod.esm is the plugin itself.")]
    [InlineData("missing", "--add-master Nowhere.esm", "--add-master Nowhere.esm isn't found.")]
    [InlineData("path", "--add-master sub/Full2.esm", "--add-master sub/Full2.esm isn't a plugin's file name.")]
    [InlineData("needs", "--add-master User.esm", "User.esm has Mod.esm as a master, so Mod.esm can't have User.esm as one")]
    [InlineData("needs deep", "--add-master Deep.esm", "Deep.esm needs User.esm, which has Mod.esm as a master, so Mod.esm can't have Deep.esm as one")]
    [InlineData("sorted", "--sort-masters", "Mod.esm's masters are in order already (Base.esm, Full.esm).")]
    [InlineData("own master gone", "--add-master Full2.esm", "Mod.esm's master Full.esm isn't found")]
    [InlineData("out", "--add-master New.esm", "--out New.esm is the name of one of the new file's masters")]
    [InlineData("stuck in the full form", "--add-master Full2.esm", "the new master list changes FormIDs of Mod.esm, and CONT M_Box [")]
    [InlineData("stuck", "--add-master Full2.esm", "the new master list changes FormIDs of Mod.esm, and CONT M_Box [")]
    public void What_cant_be_done_is_refused(string what, string args, string reason)
    {
        using var game = new Game();
        game.Mod("Full.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Full2.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("New.esm", PluginStyle.Full, b => b.Fill(1));
        bool full = what == "stuck in the full form";   // a light plugin's records keep their numbers, and this link doesn't
        game.Mod("Mod.esm", full ? PluginStyle.Light : PluginStyle.Full, b => { b.Fill(4); b.Mod.Containers.AddNew("M_Box"); }, ["Full.esm"],
            what.StartsWith("stuck") ? [("M_Box", "OBTS", own => [1, .. Id(full ? 0x02000802 : own | 0x802), 7, 7])] : []);
        game.Mod("User.esm", PluginStyle.Full, b => b.Fill(1), ["Full.esm", "Mod.esm"]);
        game.Mod("Deep.esm", PluginStyle.Full, b => b.Fill(1), ["Full.esm", "Mod.esm", "User.esm"]);
        if (what == "needs deep") Rename(Path.Combine(game.Data, "Deep.esm"), "Mod.esm", "New.esm");   // it names only User.esm
        if (what == "own master gone") File.Delete(Path.Combine(game.Data, "Full.esm"));
        var (code, stdout, stderr) = Edit(game, args.Split(' '));
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: REFUSED (" + reason, stdout);
        Assert.False(File.Exists(New(game)));
    }

    static void Rename(string path, string from, string to)
    {
        var d = File.ReadAllBytes(path);
        Encoding.UTF8.GetBytes(to).CopyTo(d, d.AsSpan().IndexOf(Encoding.UTF8.GetBytes("MAST\u0008\0" + from)) + 6);
        File.WriteAllBytes(path, d);
    }

    /// <summary>A write that goes wrong is found, in a field, in a link Mutagen doesn't know, in a perk's text, in a group's label and in the list.</summary>
    [Theory]
    [InlineData("value", "'s DATA field changed in more than the numbers of its links")]
    [InlineData("unlisted link", "'s DSDL field links to another record in the new file")]
    [InlineData("text", "PERK M_Perk [")]
    [InlineData("group", "REFR M_Ref [")]
    [InlineData("order", "the new file's masters are ")]
    public void A_bad_write_is_not_kept(string what, string reason)
    {
        using var game = what == "group" ? World() : Mod(PluginStyle.Full, "Full.esm", "Small.esm", "Medium.esm");
        if (what == "group") game.Mod("Full2.esm", PluginStyle.Full, b => b.Fill(1));
        EditProof.CorruptForTest = bytes =>
        {
            if (what == "order")
            {
                var (a, b) = (bytes.AsSpan().IndexOf("Small.esm"u8), bytes.AsSpan().IndexOf("Full2.esm"u8));
                "Full2.esm"u8.CopyTo(bytes.AsSpan(a)); "Small.esm"u8.CopyTo(bytes.AsSpan(b));
                return bytes;
            }
            if (what == "group")
            {
                var cell = Record(Input(game), "M_Cell").FormId;   // its number before: 01, which is Full2.esm now
                int at = bytes.AsSpan().IndexOf((byte[])[.. Id(cell + 0x01000000), 9, 0, 0, 0]);
                Id(cell).CopyTo(bytes, at);
                return bytes;
            }
            var path = Path.Combine(game.Dir, "bad.esm");
            File.WriteAllBytes(path, bytes);
            var raw = RawPlugin.Read(path);
            var r = raw.Records().Single(r => PatchLinksTests.Edid(r) == (what == "text" ? "M_Perk" : "B_Misc"));
            var fields = r.Subrecords();
            var field = fields.Single(f => f.Sig == (what switch { "value" => "DATA", "text" => "ATAV", _ => "DSDL" })).Data;
            if (what == "value") field[0]++;
            else if (what == "text") field[Encoding.UTF8.GetString(field).IndexOf("Stream") + 11]++;
            else Id(0x02000802).CopyTo(field, 0);   // as it was: 02 is Full2.esm now
            raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r.WithSubrecords(fields) });
            raw.Write(path);
            return File.ReadAllBytes(path);
        };
        try
        {
            var (code, stdout, stderr) = Edit(game, "--add-master", "Full2.esm");
            Assert.True(code == 1, stdout + stderr);
            Assert.Contains(reason, stdout.Split('\n').Single(l => l.StartsWith("proof diff: FAILED: ")));
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }

    [Theory]
    [InlineData("--drop-master Full.esm --add-master Full2.esm", "--drop-master and --add-master don't go in one run")]
    [InlineData("--drop-master Full.esm --sort-masters", "--drop-master and --sort-masters don't go in one run")]
    [InlineData("--remove Mod_K0 --sort-masters", "--remove and --sort-masters don't go in one run")]
    public void Not_in_one_run_with_the_other_ways_to_renumber(string args, string message)
    {
        Assert.Null(EditCommand.Parse(["Mod.esm", "--out", "New.esm", .. args.Split(' ')], out var error, out _));
        Assert.StartsWith(message, error);
    }

    /// <summary>--json names each new master and the sorted list.</summary>
    [Fact]
    public void Json_lists_both_edits()
    {
        using var game = Mod(PluginStyle.Full, "Small.esm");
        var (code, stdout, stderr) = Edit(game, "--add-master", "Late.esm", "--add-master", "Medium2.esm", "--add-master", "Small2.esm", "--sort-masters", "--json");
        Assert.True(code == 0, stdout + stderr);
        var edits = JsonDocument.Parse(stdout).RootElement.GetProperty("edits").EnumerateArray().Select(e => $"{e.GetProperty("edit")}: {e.GetProperty("changed")}").ToList();
        Assert.Equal(["add-master: master Medium2.esm added", "add-master: master Small2.esm added", "add-master: master Late.esm added"], edits[..3]);
        Assert.Equal(4, edits.Count);
        Assert.StartsWith("sort-masters: masters are now Base.esm, Small.esm, Medium2.esm, Small2.esm, Late.esm; renumbered 6 record IDs and ", edits[3]);
        Assert.Equal(["Base.esm", "Small.esm", "Medium2.esm", "Small2.esm", "Late.esm"], GameData.HeaderMasters(New(game)));
    }

    /// <summary>`copy` renumbers the forms a perk's text names too, in the copies and in the plugin they go into.</summary>
    [Fact]
    public void Copy_renumbers_a_perks_text()
    {
        using var game = Mod(PluginStyle.Full, "Full.esm");
        var (code, stdout, stderr) = Copy(game, "--record", "M_Perk");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["Base.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal([0x01000803u, 2049u, 0x01000801u], Stream(New(game)));
    }
}
