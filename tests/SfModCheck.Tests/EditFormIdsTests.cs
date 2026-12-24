// `edit --compact` and `edit --renumber` (0.37.0): new IDs for the plugin's own records, with every link, group label, block, TNAM entry and
// the next free ID that changes with them. Made-up plugins only (CopyCommandTests.World and Mod below).
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class EditFormIdsTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");

    static (int Code, string Stdout, string Stderr) Edit(Game game, params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = EditCommand.Run([Input(game), "--out", New(game), "--data", game.Data, "--quiet", .. args], "9.9.9", "byline", o, e);
        return (code, o.ToString(), e.ToString());
    }

    static string Ok(Game game, params string[] args)
    {
        var before = File.ReadAllBytes(Input(game));
        var (code, stdout, stderr) = Edit(game, args);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("RESULT: KEPT (3 proofs passed; New.esm; ", stdout);
        Assert.Equal(before, File.ReadAllBytes(Input(game)));
        return stdout;
    }

    static uint First(PluginStyle style) => style switch { PluginStyle.Light => 0xFE000000, PluginStyle.Medium => 0xFD000000, _ => 0x01000000 };

    /// <summary>Mod.esm with six keywords, and with links of each kind to K1 and K4: one Mutagen lists, one it keeps as bytes, one in the full
    /// form, one in a script's struct, one in a perk's text and one in a condition.</summary>
    /// <param name="ids">the keywords' IDs, in the plugin's order</param>
    internal static Game Mod(PluginStyle style, params uint[] ids)
    {
        var game = new Game();
        uint own = First(style);
        game.Mod("Mod.esm", style, b =>
        {
            FormKey Key(uint id) => new(b.Mod.ModKey, id);
            for (int i = 0; i < ids.Length; i++) b.Mod.Keywords.Add(new Keyword(Key(ids[i]), StarfieldRelease.Starfield) { EditorID = $"K{i}" });
            FormLink<IKeywordGetter> K(int i) => new(Key(ids[i]));
            var m = b.Top<MiscItem>("B_Misc");
            m.Value = 77;
            m.Keywords = [Keyword("000801:Base.esm"), K(1), K(4)];
            b.Ref().Scale = 2;
            var (has, alias) = (new HasKeywordConditionData(), new HasKeywordConditionData { UseAliases = true });
            has.FirstParameter.Link.SetTo(Key(ids[4]));
            alias.FirstParameter.Index = 3;
            b.Top<ConstructibleObject>("B_Recipe").Conditions.AddRange(new[] { has, alias }.Select(d => new ConditionFloat { ComparisonValue = 1, Data = d }));
            b.Mod.Quests.Add(new Quest(Key(0x900), StarfieldRelease.Starfield) { EditorID = "M_Scripted", VirtualMachineAdapter = new QuestAdapter
            {
                Scripts = { new ScriptEntry { Name = "Test:Holder", Properties = { new ScriptStructProperty { Name = "One", Members = { new ScriptEntry { Properties =
                    { new ScriptObjectProperty { Name = "Target", Object = new FormLink<IStarfieldMajorRecordGetter>(Key(ids[4])) } } } } } } },
                    new ScriptEntry { Name = "Test:Holder", Properties = { new ScriptIntProperty { Name = "Two", Data = 5 } } } },
            } });
            var perk = new Perk(Key(0x901), StarfieldRelease.Starfield) { EditorID = "M_Perk" };
            perk.Ranks.Add(new PerkRank { Activities = new ExtendedList<Activity> { new Activity { ATAN = "Actor Value", Configuration = $"{{\"Stream\":[\"{own | ids[4]}\",2049]}}" } } });
            b.Mod.Perks.Add(perk);
        }, null, ("B_Misc", "DSDL", first => Id(first | ids[4])), ("B_Ref", "XSL1", _ => [.. Id(1), .. Id(0x01000000 | ids[4]), .. Id(1)]));
        return game;
    }

    /// <summary>The own record each of those links names, by its EditorID.</summary>
    internal static string[] Links(string path)
    {
        var own = Records(path).Where(r => r.FormId >> 24 != 0).ToDictionary(r => Local(r.FormId), PatchLinksTests.Edid);
        string Of(uint number) => own.GetValueOrDefault(Local(number), $"{number:X8}");
        uint At(string record, string sig, int at) => BitConverter.ToUInt32(Record(path, record).Subrecords().Single(s => s.Sig == sig).Data, at);
        var script = Record(path, "M_Scripted").Bytes;
        var target = Enumerable.Range(script.AsSpan().IndexOf("Target"u8) + 6, 14).Select(i => BitConverter.ToUInt32(script, i)).First(n => n >> 24 is 1 or 0xFD or 0xFE && own.ContainsKey(Local(n)));
        return [Of(At("B_Misc", "KWDA", 4)), Of(At("B_Misc", "KWDA", 8)), Of(At("B_Misc", "DSDL", 0)), Of(At("B_Ref", "XSL1", 4)), Of(target),
            Of(PerkActivityLinks.Places(Record(path, "M_Perk").Subrecords().Single(s => s.Sig == "ATAV").Data).Select(p => p.Number).First()),
            Of(BitConverter.ToUInt32(Record(path, "B_Recipe").Subrecords().Where(s => s.Sig == "CTDA").ElementAt(1).Data, 12))];
    }

    static uint Local(uint number) => number & ((number >> 24) switch { 0xFE => 0xFFFu, 0xFD => 0xFFFFu, _ => 0xFFFFFFu });

    static string[] Keywords(string path) => [.. Records(path).Where(r => r.Type == "KYWD").Select(r => $"{PatchLinksTests.Edid(r)} {r.FormId:X8}")];

    static readonly string[] All = ["K1", "K4", "K4", "K4", "K4", "K4", "K4"];

    /// <summary>Only what lies outside the range moves, to the lowest free IDs, in the order of the old IDs.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    public void Compact_moves_what_is_outside(PluginStyle style)
    {
        using var game = Mod(style, 0x800, 0x2345, 0x802, 0x804, 0x1000, 0xFFF);
        Assert.Equal(All, Links(Input(game)));
        var stdout = Ok(game, "--compact", "light");
        Assert.Equal(new[] { 0x800u, 0x803u, 0x802u, 0x804u, 0x801u, 0xFFFu }.Select((id, i) => $"K{i} {First(style) | id:X8}"), Keywords(New(game)));
        Assert.Equal(All, Links(New(game)));
        Assert.Equal(NextId(Input(game)) & 0xFF000000 | 0x1000, NextId(New(game)));
        Assert.Contains("edit compact: 2 of the plugin's own records have new IDs, 000801 to 000803; 7 links renumbered", stdout);
        Assert.Contains("new ID: KYWD K4 001000 -> 000801", stdout);
        Assert.Contains("2 records renumbered; 1 warning about the old IDs; ", stdout);
        Assert.Contains("a script (Game.GetFormFromFile) that uses one of the 2 renumbered records by its old ID loses it", stdout);
        Assert.Equal(style == PluginStyle.Full, stdout.Contains("still a full one (--set-light makes it light)"));
        Assert.Equal(style == PluginStyle.Medium, stdout.Contains("still a medium one (--set-light takes only a full plugin)"));
        Assert.Equal(style.ToString(), RawHeader.Read(New(game))!.Style.ToString());
    }

    [Fact]
    public void Compact_medium_has_the_larger_range()
    {
        using var game = Mod(PluginStyle.Full, 0x800, 0x12345, 0x802, 0x1804, 0x10000, 0xFFFF);
        var stdout = Ok(game, "--compact", "medium");
        Assert.Equal(["K0 01000800", "K1 01000803", "K2 01000802", "K3 01001804", "K4 01000801", "K5 0100FFFF"], Keywords(New(game)));
        Assert.Equal(All, Links(New(game)));
        Assert.Contains("still a full one (set the medium flag in the Creation Kit or xEdit)", stdout);
    }

    /// <summary>The whole job in one run, with another edit that goes with it.</summary>
    [Fact]
    public void Compact_with_the_light_flag_makes_a_light_plugin()
    {
        using var game = Mod(PluginStyle.Full, 0x800, 0x2345, 0x802, 0x804, 0x1000, 0xFFF);
        var stdout = Ok(game, "--compact", "light", "--set-light", "--rename-editorids", "K=Much_Longer_K");
        Assert.Equal(Style.Light, RawHeader.Read(New(game))!.Style);
        Assert.Equal(new[] { 0x800, 0x803, 0x802, 0x804, 0x801, 0xFFF }.Select((id, i) => $"Much_Longer_K{i} 01{id:X6}"), Keywords(New(game)));
        Assert.Equal(All.Select(k => "Much_Longer_" + k), Links(New(game)));
        Assert.DoesNotContain("still a full one", stdout);
    }

    /// <summary>Every own record moves, and each new ID but the last was another record's before, so a link that is changed twice or not at all
    /// names the wrong one.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Renumber_shifts_every_record(PluginStyle style)
    {
        using var game = Mod(style, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        Ok(game, "--renumber", "801");
        Assert.Equal(Enumerable.Range(0, 6).Select(i => $"K{i} {First(style) | 0x801u + (uint)i:X8}"), Keywords(New(game)));
        Assert.Equal(All, Links(New(game)));
        Assert.Equal((0x807u, 0x808u, 0x809u), (Local(Record(New(game), "M_Scripted").FormId), Local(Record(New(game), "M_Perk").FormId), NextId(New(game)) & 0xFFFFFF));
        Assert.Equal(0x01000805u, BitConverter.ToUInt32(Record(New(game), "B_Ref").Subrecords().Single(s => s.Sig == "XSL1").Data, 4));   // still in the full form
        Assert.Equal(Record(Input(game), "B_Misc").FormId, Record(New(game), "B_Misc").FormId);   // an override
    }

    /// <summary>The order is that of the IDs, not of the records in the file.</summary>
    [Fact]
    public void Renumber_goes_by_the_old_IDs()
    {
        using var game = Mod(PluginStyle.Full, 0x850, 0x840, 0x830, 0x820, 0x810, 0x800);
        Ok(game, "--renumber", "0x001000");
        Assert.Equal(["K0 01001005", "K1 01001004", "K2 01001003", "K3 01001002", "K4 01001001", "K5 01001000"], Keywords(New(game)));
        Assert.Equal(All, Links(New(game)));
    }

    /// <summary>A package keeps its data in pairs, and so its links.</summary>
    [Fact]
    public void Package_data_follows()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            var target = b.Mod.Keywords.AddNew("M_Target");
            var package = b.Mod.Packages.AddNew("M_Package");
            package.Data[0] = new PackageDataBool { Data = true };
            package.Data[1] = new PackageDataTarget { Target = new PackageTargetKeyword { Keyword = target.ToLink<IKeywordGetter>() } };
        });
        Assert.Contains("1 link renumbered", Ok(game, "--renumber", "900"));
        Assert.True(Record(New(game), "M_Package").Bytes.AsSpan().IndexOf(Id(Record(New(game), "M_Target").FormId)) > 0);
    }

    /// <summary>A full plugin that was a light one can still have links in the light form, which holds three digits.</summary>
    [Fact]
    public void An_ID_a_links_form_cant_hold_is_refused()
    {
        using var game = Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        var bytes = File.ReadAllBytes(Input(game));
        int at = bytes.AsSpan().IndexOf((byte[])[.. "KWDA"u8, 12, 0]) + 6 + 8;
        Assert.Equal(0x01000804u, BitConverter.ToUInt32(bytes, at));
        Id(0xFE000804).CopyTo(bytes, at);
        File.WriteAllBytes(Input(game), bytes);
        var (code, stdout, stderr) = Edit(game, "--renumber", "001000");
        Assert.Equal(2, code);
        Assert.Contains("B_Misc [000800:Base.esm] links to 000804 as FE000804, the light form, which can't hold the new ID 001004.", stdout);
        Assert.Contains("Start at 000FF8 or lower.", stderr);
        Ok(game, "--renumber", "000900");
        Assert.Equal(All, Links(New(game)));
        Assert.Equal(0xFE000904u, BitConverter.ToUInt32(Record(New(game), "B_Misc").Subrecords().Single(s => s.Sig == "KWDA").Data, 8));
    }

    /// <summary>The block and sub-block an interior cell is in come from its ID. Everything under it goes along, the group labels follow, and
    /// what the header counts and lists is right.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Interior_cells_move_to_their_new_block(PluginStyle style)
    {
        using var game = World(style);
        Tnam(Input(game), Record(Input(game), "M_Scene").FormId);
        File.Copy(Input(game), New(game));
        var (layout, header) = (Layout(game), Header(game));
        File.Delete(New(game));
        Ok(game, "--renumber", "A00");
        Assert.Equal(layout.Order(), Layout(game).Order());
        Assert.Equal(header, Header(game));
        var id = Local(Record(New(game), "M_Cell").FormId);
        Assert.Equal((id % 10, id / 10 % 10), Blocks(New(game), "M_Cell"));
        Assert.Equal((id % 10, id / 10 % 10), Blocks(New(game), "M_Ref"));
        foreach (var stays in new[] { "B_Cell", "B_Ref", "M_FarRef" }) Assert.Equal(Blocks(Input(game), stays), Blocks(New(game), stays));
        var raw = File.ReadAllBytes(New(game));
        Assert.Equal((uint)Clean.CountItems(raw, 24 + BitConverter.ToUInt32(raw, 4)), BitConverter.ToUInt32(raw, 24 + 6 + 4));
        Assert.Equal([0x88u, Record(New(game), "M_Scene").FormId], TnamOf(New(game)));
    }

    static (uint Block, uint Sub) Blocks(string path, string record)
    {
        (uint, uint) found = default;
        var id = Record(path, record).FormId;
        using var f = new RawFile(path);
        var walker = new RawWalker(f, deep: false, (_, _, _) => { });
        walker.OnRecord = r =>
        {
            if (r.FormId == id) found = (walker.CurrentGroups.First(g => g.Type is 2 or 4).Label, walker.CurrentGroups.First(g => g.Type is 3 or 5).Label);
        };
        walker.Walk();
        return found;
    }

    /// <summary>Gives a plugin the Creation Kit's list of scenes in the header: a record type, then FormIDs.</summary>
    internal static void Tnam(string path, params uint[] scenes)
    {
        var bytes = File.ReadAllBytes(path);
        var fields = Subrecords.Parse(bytes.AsSpan(24, BitConverter.ToInt32(bytes, 4)), out _).ToList();
        fields.Insert(fields.FindIndex(f => f.Type == "MAST"), ("TNAM", [.. Id(0x88), .. scenes.SelectMany(s => Id(s))]));
        File.WriteAllBytes(path, [.. Clean.PackHeader(bytes.AsSpan(0, 24).ToArray(), fields), .. bytes.AsSpan(24 + BitConverter.ToInt32(bytes, 4))]);
    }

    static uint[] TnamOf(string path) => RawPlugin.Read(path).Header.Subrecords().Single(f => f.Sig == "TNAM").Data is var d ? [BitConverter.ToUInt32(d), BitConverter.ToUInt32(d, 4)] : [];

    /// <summary>--add-master moves the same numbers, so the list has to follow there too.</summary>
    [Fact]
    public void The_headers_list_of_scenes_follows_a_new_master()
    {
        using var game = World();
        game.Mod("Other.esm", PluginStyle.Full, b => b.Fill(1));
        Tnam(Input(game), Record(Input(game), "M_Scene").FormId);
        Ok(game, "--add-master", "Other.esm");
        Assert.Equal([0x88u, Record(New(game), "M_Scene").FormId], TnamOf(New(game)));
        Assert.NotEqual(TnamOf(Input(game)), TnamOf(New(game)));
    }

    /// <summary>So does --drop-master, and an entry that names a record of the master keeps it.</summary>
    [Fact]
    public void The_headers_list_of_scenes_follows_a_removed_master()
    {
        using var game = World();
        game.Mod("Other.esm", PluginStyle.Full, b => b.Fill(1));
        Tnam(Input(game), Record(Input(game), "M_Scene").FormId);
        var was = TnamOf(Input(game));
        Ok(game, "--add-master", "Other.esm");
        File.Move(New(game), Input(game), overwrite: true);
        Assert.Contains("; 1 entry of the header's TNAM list renumbered too", Ok(game, "--drop-master", "Other.esm"));
        Assert.Equal(was, TnamOf(New(game)));

        File.Delete(New(game));
        var bytes = File.ReadAllBytes(Input(game));
        Id((uint)GameData.HeaderMasters(Input(game)).IndexOf("Other.esm") << 24 | 0x800).CopyTo(bytes, bytes.AsSpan().IndexOf("TNAM"u8) + 6 + 4);
        File.WriteAllBytes(Input(game), bytes);
        var (code, stdout, stderr) = Edit(game, "--drop-master", "Other.esm");
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED") && stdout.Contains("Other.esm"), stdout + stderr);
    }

    /// <summary>`clean` takes out the only record that uses a master, and the header's lists (ONAM, TNAM) name that record. The master goes in the same run.</summary>
    [Theory]
    [InlineData("ONAM")]
    [InlineData("TNAM")]
    public void The_headers_lists_dont_keep_a_master_for_a_record_clean_takes_out(string list)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); b.Ref(); });
        var bytes = File.ReadAllBytes(Input(game));
        var id = Id(Record(Input(game), "B_Ref").FormId);
        var fields = Subrecords.Parse(bytes.AsSpan(24, BitConverter.ToInt32(bytes, 4)), out _).Where(f => f.Type != "ONAM").ToList();
        fields.Insert(fields.FindIndex(f => f.Type == "MAST"), (list, list == "TNAM" ? [.. Id(0x88), .. id] : id));
        File.WriteAllBytes(Input(game), [.. Clean.PackHeader(bytes[..24], fields), .. bytes.AsSpan(24 + BitConverter.ToInt32(bytes, 4))]);
        var folder = Path.Combine(game.Dir, "Cleaned");
        var (code, stdout, stderr) = ExeTests.RunSplit(["clean", Input(game), "--data", game.Data, "--out", folder, "--quiet"]);
        Assert.True(code == 0, stdout + stderr);
        var made = Path.Combine(folder, "Mod.esm");
        Assert.True(File.Exists(made), stdout + stderr);
        Assert.Equal(["Mod_K0"], Records(made).Select(PatchLinksTests.Edid));
        Assert.True(GameData.HeaderMasters(made).Count == 0, stdout + stderr);
        Assert.DoesNotContain(RawPlugin.Read(made).Header.Subrecords(), f => f.Sig == list);
    }

    /// <summary>A plugin whose cells are all in a worldspace has no group of interior cells.</summary>
    [Fact]
    public void A_worldspaces_cells_stay_in_their_blocks()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            var outside = new Cell(b.Mod) { EditorID = "M_Outside", Grid = new CellGrid { Point = new P2Int(40, -40) } };
            b.Mod.Worldspaces.AddNew("M_World").SubCells.Add(new WorldspaceBlock { BlockNumberX = 1, BlockNumberY = -2, GroupType = GroupTypeEnum.ExteriorCellBlock, Items = new ExtendedList<WorldspaceSubBlock> {
                new WorldspaceSubBlock { BlockNumberX = 5, BlockNumberY = -5, GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = new ExtendedList<Cell> { outside } } } });
        });
        Ok(game, "--renumber", "900");
        Assert.Equal(Blocks(Input(game), "M_Outside"), Blocks(New(game), "M_Outside"));
        Assert.NotEqual(Record(Input(game), "M_Outside").FormId, Record(New(game), "M_Outside").FormId);
    }

    /// <summary>A navmesh map's own navmeshes and what they lead to, in Mutagen's part of an entry and in the rest, which has the full form.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void A_navmesh_map_follows(PluginStyle style)
    {
        using var game = new Game();
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(4);
            var end = Bytes.Traversal(0x01000800, 0x01000801);
            Id(0x01000802).CopyTo(end, 4 + 4);     // the traversal's cell
            Id(0x00000801).CopyTo(end, 4 + 8);     // its traversal record, a master's
            Id(0x01000803).CopyTo(end, 4 + 60 + 1 + 8);   // the parent cell
            var place = new byte[20];
            Id(0x01000802).CopyTo(place, 6);     // in its position, so no link
            b.Mod.NavigationMeshInfoMaps.AddNew("M_Navi").MapInfos.Add(new NavigationMapInfo { NavigationMesh = new FormLink<INavigationMeshGetter>(FormKey.Factory("000800:Mod.esm")), Data = place, Unknown = end });
        });
        Ok(game, "--renumber", "801");
        var d = Record(New(game), "M_Navi").Subrecords().Single(s => s.Sig == "NVMI").Data;
        Assert.Equal(First(style) | 0x801, BitConverter.ToUInt32(d));
        Assert.Equal(0x01000802u, BitConverter.ToUInt32(d, 10));
        Assert.Equal([0x01000803u, 0x801u, 0x01000801u, 0x01000802u, 0x01000804u], new[] { 44, 48, 92, 96, 109 }.Select(at => BitConverter.ToUInt32(d, at)));
    }

    /// <summary>The files the game finds by a record's ID, named only for records that can have them.</summary>
    [Fact]
    public void Files_named_by_the_ID_get_a_warning()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Mod.Npcs.AddNew("M_Npc"); b.Mod.Books.AddNew("M_Book"); b.Mod.MiscItems.AddNew("M_Misc"); });
        var stdout = Ok(game, "--renumber", "00A000");
        Assert.Contains(@"WARNING: 1 renumbered record is an NPC, and the game finds an NPC's baked face files, in Meshes\Actors\Character\FaceGenData\FaceGeom\<plugin>", stdout);
        Assert.Contains($"rename {Local(Record(Input(game), "M_Npc").FormId):x8} to {Local(Record(New(game), "M_Npc").FormId):x8} in their names", stdout);
        Assert.Contains(@"WARNING: 2 renumbered records are items, and the game finds an item's inventory icon, in Textures\Interface\InventoryIcons\<plugin>", stdout);
        Assert.Contains("3 warnings about the old IDs; ", stdout);
    }

    /// <summary>An ERROR the input has already, which names a record by its FormKey, is no new one under the new ID.</summary>
    [Fact]
    public void An_old_error_with_an_ID_in_it_is_no_new_one()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(2); b.Mod.MiscItems.AddNew("M_Misc").Keywords = [Keyword("000F00:Mod.esm")]; });
        Assert.Contains(EditProof.CheckErrors(Input(game), game.Data, [game.Data], false), e => e.Contains("000802:Mod.esm"));
        Ok(game, "--renumber", "A00");
    }

    /// <summary>The last start --renumber takes leaves room for the header's next free ID.</summary>
    [Fact]
    public void The_highest_ids_leave_a_next_free_one()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Fill(4));
        Ok(game, "--renumber", "FFFFFB");
        Assert.Equal(0xFFFFFFu, CopyCommandTests.NextId(New(game)) & 0xFFFFFF);
    }

    [Theory]
    [InlineData("--compact light", "fits", "Mod.esm's own records are all in 000800 to 000FFF already", "Leave out --compact light; --set-light can set the light flag.")]
    [InlineData("--renumber 800", "fits", "Mod.esm's own records have the IDs from 000800 on already", "Leave out")]
    [InlineData("--renumber FFFFFE", "fits", "Mod.esm has 4 records of its own, so --renumber FFFFFE would end at 1000001, and new IDs in a full plugin can go up to FFFFFE", "Start at FFFFFB or lower.")]
    [InlineData("--renumber FFD", "light", "Mod.esm has 4 records of its own, so --renumber 000FFD would end at 001000, and new IDs in a light plugin can go up to 000FFF", "Start at 000FFC or lower.")]
    [InlineData("--compact light", "many", "Mod.esm has 2,049 records of its own, and a light plugin holds 2,048 (000800 to 000FFF)", "Use --compact medium, or keep the IDs it has.")]
    [InlineData("--renumber 1000 --set-light", "fits", "Mod.esm has 4 own records with an ID outside 000800 to 000FFF", "or use --compact light, which puts every own record there.")]
    [InlineData("--set-light", "far", "Mod.esm has 4 own records with an ID outside 000800 to 000FFF", "or add --compact light, which renumbers those records in the same run.")]
    [InlineData("--set-light", "low", "Mod.esm has 1 own record with an ID outside 000800 to 000FFF (the first is KYWD 000123)", "or compact it in xEdit first (--compact doesn't take records below 000800).")]
    [InlineData("--set-light", "many", "Mod.esm has 1 own record with an ID outside 000800 to 000FFF", "Keep it a full plugin: it has 2,049 records of its own, and a light one holds up to 2,048.")]
    [InlineData("--renumber 1000", "none", "Mod.esm has no records of its own, so --renumber 001000 has nothing to renumber", "Leave out")]
    [InlineData("--renumber 1000", "low", "Mod.esm has 1 of its own records below 000800 (the first is 000123)", "Renumber the plugin in xEdit instead")]
    [InlineData("--compact light", "marked", "Mod.esm is marked as a light plugin, but it has a record 001234 of its own", "Take the type flag off")]
    [InlineData("--renumber 1000", "stuck", "--renumber 001000 changes FormIDs of Mod.esm, and CONT M_Box [", "Renumber the plugin in the Creation Kit or xEdit instead")]
    [InlineData("--renumber 1000", "gone", "Mod.esm's master Gone.esm isn't found", "--masters-dir")]
    public void What_cant_be_done_is_refused(string args, string what, string reason, string fix)
    {
        using var game = new Game();
        if (what == "gone") game.Mod("Gone.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Mod.esm", what == "light" ? PluginStyle.Light : PluginStyle.Full, b =>
        {
            void Own(uint id) => b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = $"M_{id:X}" });
            if (what == "none") { b.Top<MiscItem>("B_Misc").Value = 5; return; }
            if (what == "far") { for (uint id = 0x1000; id < 0x1004; id++) Own(id); return; }
            if (what == "low") Own(0x123);
            if (what == "marked") Own(0x1234);
            b.Fill(what == "many" ? 2049 : 4);
            if (what == "stuck") b.Mod.Containers.AddNew("M_Box");
        }, what == "gone" ? ["Gone.esm"] : null, what == "stuck" ? [("M_Box", "OBTS", own => [1, .. Id(own | 0x802), 7, 7])] : []);
        if (what == "gone") File.Delete(Path.Combine(game.Data, "Gone.esm"));
        if (what == "marked") { var d = File.ReadAllBytes(Input(game)); d[9] |= 1; File.WriteAllBytes(Input(game), d); }
        var (code, stdout, stderr) = Edit(game, args.Split(' '));
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: REFUSED (" + reason, stdout);
        Assert.Contains(fix, stderr);
        Assert.False(File.Exists(New(game)));
    }

    [Theory]
    [InlineData("--compact small", "--compact ")]
    [InlineData("--compact light --compact medium", "give --compact once")]
    [InlineData("--renumber 7FF", "--renumber takes the first new ID in hex, from 000800 to FFFFFF, not \"7FF\"")]
    [InlineData("--renumber 01000800", "--renumber takes the first new ID in hex")]
    [InlineData("--renumber xyz", "--renumber takes the first new ID in hex")]
    [InlineData("--renumber 800 --renumber 900", "give --renumber once")]
    [InlineData("--compact light --renumber 800", "--compact and --renumber don't go in one run")]
    [InlineData("--compact light --add-master A.esm", "--add-master and --compact don't go in one run")]
    [InlineData("--renumber 800 --sort-masters", "--sort-masters and --renumber don't go in one run")]
    [InlineData("--renumber 800 --drop-master A.esm", "--drop-master and --renumber don't go in one run")]
    [InlineData("--compact light --remove K0", "--remove and --compact don't go in one run")]
    public void What_cant_be_asked_for(string args, string message)
    {
        Assert.Null(EditCommand.Parse(["Mod.esm", "--out", "New.esm", .. args.Split(' ')], out var error, out _));
        Assert.StartsWith(message, error);
    }

    /// <summary>A write that goes wrong isn't kept: a link that stays on its old ID (another record's now) or goes to a neighbor, a value beside the
    /// links, a block, the next free ID, the header's list, a record on its old ID.</summary>
    [Theory]
    [InlineData("old link", "KWDA field")]
    [InlineData("neighbor", "KWDA field")]
    [InlineData("script", "M_Scripted [")]
    [InlineData("chance", "M_Scripted [")]
    [InlineData("unlisted link", "DSDL field")]
    [InlineData("value", "DATA field")]
    [InlineData("next", "the header's HEDR next object ID is ")]
    [InlineData("block", "isn't in the same groups")]
    [InlineData("scenes", "the header's TNAM names other records")]
    [InlineData("record", "K0")]
    public void A_bad_write_is_not_kept(string what, string reason)
    {
        bool world = what is "block" or "scenes";
        using var game = world ? World() : Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        if (what == "scenes") Tnam(Input(game), Record(Input(game), "M_Scene").FormId);
        EditProof.CorruptForTest = bytes =>
        {
            int Data(string sig, int from = 0) => from + bytes.AsSpan(from).IndexOf(Encoding.ASCII.GetBytes(sig)) + 6;
            int misc = bytes.AsSpan().IndexOf("B_Misc"u8), keyword = bytes.AsSpan().IndexOf("GRUP"u8);
            switch (what)
            {
                case "next": bytes[24 + 6 + 8]++; break;
                case "scenes": bytes[Data("TNAM") + 4]++; break;
                case "old link": bytes[Data("KWDA", misc) + 8]--; break;
                case "neighbor": bytes[Data("KWDA", misc) + 8]++; break;
                case "script":   // the struct's link, which only Mutagen's view of the record can tell from data
                    int link = bytes.AsSpan(bytes.AsSpan().IndexOf("Target"u8)).IndexOf(Id(0x01000805)) + bytes.AsSpan().IndexOf("Target"u8);
                    bytes[link]++; break;
                case "chance":   // a new number where the input has other data
                    Id(0x01000805).CopyTo(bytes, bytes.AsSpan().IndexOf("Target"u8)); break;
                case "unlisted link": bytes[Data("DSDL", misc)]--; break;
                case "value": bytes[Data("DATA", misc)]++; break;
                case "record":
                    while (!bytes.AsSpan(keyword + 8, 4).SequenceEqual("KYWD"u8)) keyword += BitConverter.ToInt32(bytes, keyword + 4);
                    bytes[keyword + 24 + 12]--;   // the first record in the group
                    break;
                default:
                    while (!bytes.AsSpan(keyword + 8, 4).SequenceEqual("CELL"u8)) keyword += BitConverter.ToInt32(bytes, keyword + 4);
                    for (int block = keyword + 24, end = keyword + BitConverter.ToInt32(bytes, keyword + 4); block < end; block += BitConverter.ToInt32(bytes, block + 4)) bytes[block + 8] += 10;
                    break;
            }
            return bytes;
        };
        try
        {
            var (code, stdout, stderr) = Edit(game, "--renumber", world ? "A00" : "801");
            Assert.True(code == 1, stdout + stderr);
            Assert.Contains(reason, stdout.Split('\n').Single(l => l.StartsWith("proof diff: FAILED: ")));
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>The diff proof by itself, without the second reader: it pairs the records by the table and reads every link through it.</summary>
    [Theory]
    [InlineData(null, "")]
    [InlineData("link", "MISC B_Misc [000800:base.esm] changed in Destructible, Keywords,")]   // DSDL is a number to Mutagen
    [InlineData("condition", "COBJ B_Recipe [000809:base.esm] changed in Description, Conditions,")]
    [InlineData("record", "K0")]
    public void The_diff_proof_goes_by_the_table(string? wrong, string reason)
    {
        using var game = Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        Ok(game, "--renumber", "801");
        var bytes = File.ReadAllBytes(New(game));
        int At(string text) => bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text));
        if (wrong == "link") Id(0x01000804).CopyTo(bytes, At("KWDA") + 6 + 8);   // its ID before
        if (wrong == "condition")
        {
            Id(0x01000804).CopyTo(bytes, At("B_Recipe") + bytes.AsSpan(At("B_Recipe")).IndexOf(Id(0x01000805)));
            bytes[At("Words")]++;   // a record with the bytes it had is the second reader's job
        }
        if (wrong == "record") Id(0x01000800).CopyTo(bytes, At("K0\0") - 6 - 24 + 12);
        var made = Path.Combine(game.Dir, "Mod.esm");
        File.WriteAllBytes(made, bytes);
        var ids = Records(Input(game)).Where(r => r.FormId >> 24 == 1).Select(r => Local(r.FormId)).Order().Select((id, i) => (id, New: 0x801u + (uint)i)).ToDictionary(p => p.id, p => p.New);
        var allow = new DiffAllowance { NewIds = ids, NextId = NextId(New(game)), HeaderCounts = true, NumbersMoved = true, ReproveChanged = (_, _, _) => null };
        foreach (var unlisted in new[] { Record(Input(game), "B_Misc"), Record(Input(game), "B_Ref"), Record(Input(game), "M_Perk") })
            if (wrong != "link" || PatchLinksTests.Edid(unlisted) != "B_Misc")
                allow.Changed[unlisted.FormId >> 24 == 1 ? new("", Local(unlisted.FormId)) : new("base.esm", unlisted.FormId)] = "renumbered";
        var proof = EditProof.DiffProof(Input(game), made, allow, m => File.Exists(Path.Combine(game.Data, m)) ? Path.Combine(game.Data, m) : null);
        Assert.Equal(wrong == null, proof.Passed);
        Assert.True(proof.Reason.Contains(reason), proof.Reason);
    }

    /// <summary>Two cells of one block that go to two make a group more, and the header counts it.</summary>
    [Fact]
    public void The_header_counts_the_blocks_too()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.Cells.Add(new CellBlock { BlockNumber = 8, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = new ExtendedList<CellSubBlock> {
            new CellSubBlock { BlockNumber = 4, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { new(b.Mod) { EditorID = "M_One", Flags = Cell.Flag.IsInteriorCell }, new(b.Mod) { EditorID = "M_Two", Flags = Cell.Flag.IsInteriorCell } } } } }));
        uint Count(string path) => BitConverter.ToUInt32(File.ReadAllBytes(path), 24 + 6 + 4);
        Ok(game, "--renumber", "000900");
        Assert.Equal(((4u, 0u), (5u, 0u)), (Blocks(New(game), "M_One"), Blocks(New(game), "M_Two")));
        Assert.Equal(Blocks(Input(game), "M_One"), Blocks(Input(game), "M_Two"));
        Assert.Equal(Count(Input(game)) + 2, Count(New(game)));
    }

    /// <summary>--json lists each old and new ID, however many there are.</summary>
    [Fact]
    public void Json_lists_every_new_ID()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(30); b.Mod.MiscItems.AddNew(); });
        var (code, stdout, stderr) = Edit(game, "--renumber", "1000", "--json");
        Assert.True(code == 0, stdout + stderr);
        var root = JsonDocument.Parse(stdout).RootElement;
        var edits = root.GetProperty("edits").EnumerateArray().ToList();
        Assert.Equal(32, edits.Count);
        Assert.Equal(JsonValueKind.Null, edits[0].GetProperty("record").ValueKind);
        Assert.Equal(["renumber", "000800:Mod.esm", "001000:Mod.esm", "KYWD", "Mod_K0"], new[] { "edit", "record", "newRecord", "type", "editorId" }.Select(k => edits[1].GetProperty(k).GetString()));
        Assert.Equal(("00101E:Mod.esm", JsonValueKind.Null), (edits[31].GetProperty("newRecord").GetString(), edits[31].GetProperty("editorId").ValueKind));
        Assert.Contains("renumbered records by its old ID", root.GetProperty("warnings")[0].GetString());
    }

    [Fact]
    public void A_long_list_is_counted()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Fill(30));
        Assert.Contains("new IDs for 30 KYWD: Mod_K0 000800 -> 001000, Mod_K1 000801 -> 001001, Mod_K2 000802 -> 001002 and 27 more", Ok(game, "--renumber", "1000"));
    }
}
