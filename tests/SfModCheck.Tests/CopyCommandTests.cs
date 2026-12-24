// 0.37.0: `copy` writes records of a plugin into a new one, as overrides or as new records (--as-new). Each test builds made-up plugins, runs the built program
// (or the command in process, to force a bad write) and reads the new plugin's numbers by its own master list.
using System.Buffers.Binary;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class CopyCommandTests
{
    internal static byte[] Id(uint id, int size = 4) { var d = new byte[size]; BinaryPrimitives.WriteUInt32LittleEndian(d, id); return d; }
    internal static FormLink<IKeywordGetter> Keyword(string key) => new(FormKey.Factory(key));

    internal static string New(Game game) => Path.Combine(game.Dir, "New.esm");
    internal static string[] Args(Game game, params string[] rest) => [Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--out", New(game), "--quiet", .. rest];
    internal static (int Code, string Stdout, string Stderr) Copy(Game game, params string[] rest) => ExeTests.RunSplit(["copy", .. Args(game, rest)]);

    internal static List<BuildKit.RawRecord> Records(string path) => RawPlugin.Read(path).Records().ToList();
    internal static BuildKit.RawRecord Record(string path, string edid) => Records(path).Single(r => PatchLinksTests.Edid(r) == edid);

    /// <summary>The records a field of the new plugin links to, by its own master list.</summary>
    internal static string Links(Game game, string record, string sig)
    {
        // the new plugin is read beside its masters
        var path = Path.Combine(game.Data, "New.esm");
        File.Copy(New(game), path, true);
        var data = Record(path, record).Subrecords().Single(s => s.Sig == sig).Data;
        var ids = game.Map(path, "New.esm");
        return string.Join(", ", Enumerable.Range(0, data.Length / 4).Select(i => ids.DecodeAsRead(BitConverter.ToUInt32(data, i * 4))).Select(d => $"{d.File} {d.Local:X6}"));
    }

    /// <summary>Mod.esm with three masters: a changed misc item with links to two of them and to the mod's own records, a changed
    /// spell without a link, a new misc item, and a container with a link nobody can place.</summary>
    internal static Game Made(PluginStyle style = PluginStyle.Full)
    {
        var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Small.esm", PluginStyle.Light, b => b.Fill(4));
        game.Mod("Small2.esm", PluginStyle.Light, b => b.Fill(4));
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(4);
            var m = b.Top<MiscItem>("B_Misc");
            m.Value = 77;
            m.Keywords = [Keyword("000801:Base.esm"), Keyword("000802:Small2.esm"), Keyword("000801:Mod.esm")];
            b.Top<Spell>("B_Spell").Name = "Changed";
            b.Mod.MiscItems.AddNew("M_Sword").Value = 3;
            b.Mod.Containers.AddNew("M_Box");
        }, ["Extra.esm", "Small.esm", "Small2.esm"], ("B_Misc", "DSDL", own => Id(own | 0x802)), ("M_Box", "OBTS", own => [1, .. Id(own | 0x802), 7, 7]));
        return game;
    }

    [Fact]
    public void A_record_whose_numbers_stay_is_copied_byte_for_byte()
    {
        using var game = Made();
        var before = File.ReadAllBytes(Path.Combine(game.Data, "Mod.esm"));
        var (code, stdout, stderr) = Copy(game, "--record", "B_Spell");
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: KEPT (1 record copied; 3 proofs passed; New.esm; ", ExeTests.ResultLine(stdout));
        Assert.Equal(["Base.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal(Record(Path.Combine(game.Data, "Mod.esm"), "B_Spell").Bytes, Records(New(game)).Single().Bytes);
        var raw = RawPlugin.Read(New(game));
        Assert.Equal(["SPEL"], raw.Groups.Select(g => g.LabelText));
        Assert.Equal(raw.ItemCount(), BitConverter.ToInt32(raw.Header.Subrecords().Single(s => s.Sig == "HEDR").Data, 4));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(game.Data, "Mod.esm")));
    }

    /// <summary>Two of the four masters aren't needed, so the numbers of a light one and of the mod itself change. DSDL is a
    /// link Mutagen keeps as bytes.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Links_point_at_the_same_records_when_the_masters_move(PluginStyle style)
    {
        using var game = Made(style);
        var (code, stdout, stderr) = Copy(game, "--record", "B_Misc", "--record", "M_Sword");
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: KEPT (2 records copied; ", ExeTests.ResultLine(stdout));
        Assert.Equal(["Base.esm", "Small2.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal("Base.esm 000801, Small2.esm 000802, Mod.esm 000801", Links(game, "B_Misc", "KWDA"));
        Assert.Equal("Mod.esm 000802", Links(game, "B_Misc", "DSDL"));
        Assert.Equal(["B_Misc", "M_Sword"], Records(New(game)).Select(PatchLinksTests.Edid).Order());
        Assert.Matches(@"(?m)^master Small2\.esm: MISC B_Misc \[\w{6}:Base\.esm\] links to it\r?$", stdout);
    }

    /// <summary>A record is named as in edit, and a list file adds more.</summary>
    [Fact]
    public void Records_can_be_named_by_key_and_from_a_file()
    {
        using var game = Made();
        var key = LinkPlaces.Open(Path.Combine(game.Data, "Mod.esm"), [game.Data]).Decode(Record(Path.Combine(game.Data, "Mod.esm"), "M_Sword").FormId);
        var list = Path.Combine(game.Dir, "records.txt");
        File.WriteAllText(list, $"# the sword, twice\n\n{key.Local:X6}:Mod.esm\n01{key.Local:X6}\n");
        var (code, stdout, stderr) = Copy(game, "--records-from", list, "--record", "eid:B_Spell");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["B_Spell", "M_Sword"], Records(New(game)).Select(PatchLinksTests.Edid).Order());
        Assert.Equal(["Base.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
    }

    [Fact]
    public void A_record_that_cant_be_copied_whole_is_left_out_and_named()
    {
        using var game = Made();
        var (code, stdout, stderr) = Copy(game, "--record", "M_Box", "--record", "B_Spell");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: INCOMPLETE (1 of 2 records copied, 1 left out; ", ExeTests.ResultLine(stdout));
        Assert.Matches(@"(?m)^NOT COPIED: CONT M_Box \[\w{6}:Mod\.esm\]: its OBTS field seems to link to 000802:Mod\.esm, whose number changes in the new plugin, and copy can't renumber links in that field\r?$", stdout);
        Assert.Equal(["B_Spell"], Records(New(game)).Select(PatchLinksTests.Edid));
        Assert.Equal(["Base.esm"], GameData.HeaderMasters(New(game)));   // Mod.esm was a master only for the box
    }

    [Fact]
    public void When_every_record_is_left_out_no_file_is_written()
    {
        using var game = Made();
        var (code, stdout, stderr) = Copy(game, "--record", "M_Box");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: NOT KEPT (none of the 1 record can be copied, so no file was written; ", ExeTests.ResultLine(stdout));
        Assert.False(File.Exists(New(game)));
    }

    [Theory]
    [InlineData("M_Nothing", "Mod.esm holds no EditorID M_Nothing")]
    [InlineData("000900:Mod.esm", "Mod.esm holds no record 000900:Mod.esm")]
    [InlineData("eid:", "--record eid: names no EditorID")]
    [InlineData("M_Twin", "Mod.esm holds 2 records for EditorID M_Twin")]
    public void A_record_copy_cant_take_is_refused(string record, string reason)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Mod.MiscItems.AddNew("M_Twin");
            b.Mod.Keywords.AddNew("M_Twin");
        });
        Refused(game, reason, Copy(game, "--record", record));
    }

    internal static void Refused(Game game, string reason, (int Code, string Stdout, string Stderr) run)
    {
        Assert.True(run.Code == 2, run.Stdout + run.Stderr);
        Assert.StartsWith("RESULT: REFUSED (" + reason, ExeTests.ResultLine(run.Stdout));
        Assert.Contains("copy refused: " + reason, run.Stderr);
        Assert.False(File.Exists(New(game)));
    }

    [Fact]
    public void A_localized_plugin_is_refused()
    {
        using var game = Made();
        var path = Path.Combine(game.Data, "Mod.esm");
        var bytes = File.ReadAllBytes(path);
        bytes[8] |= 0x80;
        File.WriteAllBytes(path, bytes);
        Refused(game, "Mod.esm is localized: its text is in string files", Copy(game, "--record", "B_Spell"));
    }

    [Fact]
    public void A_missing_master_is_refused()
    {
        using var game = Made();
        File.Delete(Path.Combine(game.Data, "Small.esm"));
        Refused(game, "Mod.esm's master Small.esm isn't found.", Copy(game, "--record", "B_Spell"));
    }

    [Theory]
    [InlineData("Mod.esm", "has the name of the plugin the records come from")]
    [InlineData("Extra.esm", "has the name of one of that plugin's masters")]
    [InlineData("New.esl", "ends in .esl, which the game always loads as a light plugin, but copy writes a full one")]
    public void A_name_the_new_plugin_cant_have_is_refused(string name, string reason)
    {
        using var game = Made();
        var file = Path.Combine(game.Dir, name);
        var (code, stdout, stderr) = ExeTests.RunSplit("copy", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--record", "B_Spell", "--out", file);
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith($"RESULT: REFUSED (--out {name} {reason}", ExeTests.ResultLine(stdout));
        Assert.False(File.Exists(file));
    }

    /// <summary>copy writes over nothing: not the plugin, not a file that is there, not the list it reads (with --log).</summary>
    [Fact]
    public void No_input_or_older_file_is_written_over()
    {
        using var game = Made();
        var mod = Path.Combine(game.Data, "Mod.esm");
        var before = File.ReadAllBytes(mod);
        Assert.Contains("is the input; copy never changes the input", ExeTests.RunSplit("copy", mod, "--data", game.Data, "--record", "B_Spell", "--out", mod).Stdout);
        Assert.Equal(before, File.ReadAllBytes(mod));
        File.WriteAllText(New(game), "mine");
        Assert.Contains("already exists, and copy never overwrites a file", Copy(game, "--record", "B_Spell").Stdout);
        Assert.Equal("mine", File.ReadAllText(New(game)));
        File.Delete(New(game));
        var list = Path.Combine(game.Dir, "records.txt");
        File.WriteAllText(list, "000800:Mod.esm");
        Assert.Contains("RESULT: CANNOT COPY", Copy(game, "--records-from", list, "--log", list).Stdout);
        Assert.Equal("000800:Mod.esm", File.ReadAllText(list));
    }

    [Theory]
    [InlineData("name at least one record with --record or --records-from")]
    [InlineData("copy takes one plugin per run", "Other.esm", "--record", "x")]
    [InlineData("give --out once", "--out", "Other.esm", "--record", "x")]
    [InlineData("--as-new needs --prefix", "--as-new", "--record", "x")]
    [InlineData("--prefix works only with --as-new", "--prefix", "N_", "--record", "x")]
    [InlineData("--prefix takes a prefix with no spaces or control characters", "--as-new", "--prefix", "N _", "--record", "x")]
    [InlineData("--prefix needs the start of the new EditorIDs", "--as-new", "--prefix", "", "--record", "x")]
    [InlineData("is neither a FormKey (000801:MyMod.esm) nor a console FormID", "--records-from", "<list>")]
    public void Wrong_arguments_are_refused(string message, params string[] rest)
    {
        using var game = Made();
        var list = Path.Combine(game.Dir, "records.txt");
        File.WriteAllText(list, "M_Sword");
        var (code, stdout, stderr) = Copy(game, [.. rest.Select(r => r == "<list>" ? list : r)]);
        Assert.Equal(2, code);
        Assert.Contains(message, stderr);
        Assert.Matches("^RESULT: (CANNOT COPY|REFUSED) ", ExeTests.ResultLine(stdout));
    }

    /// <summary>Mod.esm with a spare master, so that its own numbers change. It changes the base game's placed objects and mesh, and has an interior cell
    /// with two objects of its own, one of them persistent, a worldspace with a cell, and a quest with a topic, a line, a scene and a branch.</summary>
    internal static Game World(PluginStyle style = PluginStyle.Full)
    {
        var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(4);
            b.Ref().Scale = 2;
            b.Ref("B_FarRef").Scale = 3;
            b.Navm();
            PlacedObject Placed(string edid) => new(b.Mod) { EditorID = edid, Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")) };
            var cell = new Cell(b.Mod) { EditorID = "M_Cell", Flags = Cell.Flag.IsInteriorCell };
            cell.Temporary.Add(Placed("M_Ref"));
            var stays = Placed("M_Stays");
            stays.MajorRecordFlagsRaw |= 0x400;
            cell.Persistent.Add(stays);
            b.Mod.Cells.Add(new CellBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { cell } } } });
            var outside = new Cell(b.Mod) { EditorID = "M_Outside", Grid = new CellGrid { Point = new P2Int(0, 0) } };
            outside.Temporary.Add(Placed("M_FarRef"));
            b.Mod.Worldspaces.AddNew("M_World").SubCells.Add(new WorldspaceBlock { GroupType = GroupTypeEnum.ExteriorCellBlock, Items = new ExtendedList<WorldspaceSubBlock> {
                new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = new ExtendedList<Cell> { outside } } } });
            var quest = b.Mod.Quests.AddNew("M_Quest");
            var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink<IQuestGetter>() };
            topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = "M_Line" });
            topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = "M_Line2" });
            quest.DialogTopics.Add(topic);
            quest.Scenes.Add(new Scene(b.Mod) { EditorID = "M_Scene", Quest = quest.ToNullableLink<IQuestGetter>() });
            quest.DialogBranches.Add(new DialogBranch(b.Mod) { EditorID = "M_Branch", Quest = quest.ToLink<IQuestGetter>() });
        }, ["Extra.esm"]);
        return game;
    }

    /// <summary>The new plugin's records, each with its groups from the inside out: "M_Ref 9:M_Cell 6:M_Cell 3 2 0". A group
    /// labelled with a FormID shows the record that has it.</summary>
    internal static string[] Layout(Game game)
    {
        var names = Records(New(game)).ToDictionary(r => r.FormId, PatchLinksTests.Edid);
        var found = new List<string>();
        using var f = new RawFile(New(game));
        var walker = new RawWalker(f, deep: false, (_, _, _) => { });
        walker.OnRecord = r => found.Add(string.Join(" ", walker.CurrentGroups.Select(g => PluginEdit.FormIdGroups.Contains(g.Type) ? $"{g.Type}:{names[g.Label]}" : $"{g.Type}").Prepend(names[r.FormId])));
        walker.Walk();
        return [.. found];
    }

    /// <summary>What the new plugin's header lists in ONAM, by EditorID, and its count of interior cells.</summary>
    internal static (string Onam, uint Interiors) Header(Game game)
    {
        var names = Records(New(game)).ToDictionary(r => r.FormId, PatchLinksTests.Edid);
        var fields = RawPlugin.Read(New(game)).Header.Subrecords();
        var onam = fields.Where(f => f.Sig == "ONAM").SelectMany(f => Enumerable.Range(0, f.Data.Length / 4).Select(i => BitConverter.ToUInt32(f.Data, i * 4))).ToList();
        Assert.Equal(onam.Order(), onam);
        return (string.Join(" ", onam.Select(id => names[id]).Order()), BitConverter.ToUInt32(fields.Single(f => f.Sig == "INCC").Data));
    }

    /// <summary>A record in a group brings its parents along, in the same groups under the new numbers.</summary>
    [Theory]
    [InlineData("B_Ref", "B_Cell 3 2 0|B_Ref 9:B_Cell 6:B_Cell 3 2 0", "B_Ref", 1u)]
    [InlineData("B_FarRef", "B_World 0|B_Outside 5 4 1:B_World 0|B_FarRef 9:B_Outside 6:B_Outside 5 4 1:B_World 0", "B_FarRef", 0u)]
    [InlineData("B_Navm", "B_Cell 3 2 0|B_Navm 9:B_Cell 6:B_Cell 3 2 0", "B_Navm", 1u)]
    [InlineData("M_Ref", "M_Cell 3 2 0|M_Ref 9:M_Cell 6:M_Cell 3 2 0", "M_Ref", 1u)]
    [InlineData("M_Stays", "M_Cell 3 2 0|M_Stays 8:M_Cell 6:M_Cell 3 2 0", "", 1u)]
    [InlineData("M_FarRef", "M_World 0|M_Outside 5 4 1:M_World 0|M_FarRef 9:M_Outside 6:M_Outside 5 4 1:M_World 0", "M_FarRef", 0u)]
    [InlineData("M_Line", "M_Quest 0|M_Topic 10:M_Quest 0|M_Line 7:M_Topic 10:M_Quest 0", "M_Line M_Topic", 0u)]
    [InlineData("M_Scene", "M_Quest 0|M_Scene 10:M_Quest 0", "M_Scene", 0u)]
    [InlineData("M_Cell", "M_Cell 3 2 0", "", 1u)]
    [InlineData("M_World", "M_World 0", "", 0u)]
    public void A_record_in_a_group_brings_its_parents(string record, string layout, string onam, uint interiors)
    {
        using var game = World();
        var (code, stdout, stderr) = Copy(game, "--record", record);
        Assert.True(code == 0, stdout + stderr);
        var expected = layout.Split('|');
        Assert.Equal(expected.Order(), Layout(game).Order());
        Assert.Equal((onam, interiors), Header(game));
        Assert.Equal(record[0] == 'M', GameData.HeaderMasters(New(game)).Contains("Mod.esm"));
        Assert.DoesNotContain("Extra.esm", GameData.HeaderMasters(New(game)));
        var along = expected.Length - 1;
        Assert.StartsWith($"RESULT: KEPT ({expected.Length} record{(along == 0 ? "" : "s")} copied{(along == 0 ? "" : $", {along} of them brought along")}; 3 proofs passed; ", ExeTests.ResultLine(stdout));
        Assert.Equal(along, stdout.Split('\n').Count(l => l.Contains(" (brought along: a record that belongs to it is copied)")));
        Assert.DoesNotContain($" {record} [", string.Join("\n", stdout.Split('\n').Where(l => l.Contains("(brought along"))));
    }

    /// <summary>A light plugin writes its own records in the light form, and the game leaves a light master's out of ONAM.</summary>
    [Theory]
    [InlineData(PluginStyle.Medium, "M_FarRef M_Line M_Topic")]
    [InlineData(PluginStyle.Light, "")]
    public void The_groups_of_a_small_plugins_records_are_right_too(PluginStyle style, string onam)
    {
        using var game = World(style);
        var (code, stdout, stderr) = Copy(game, "--record", "M_FarRef", "--record", "M_Line", "--record", "M_Stays");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["M_Cell 3 2 0", "M_FarRef 9:M_Outside 6:M_Outside 5 4 1:M_World 0", "M_Line 7:M_Topic 10:M_Quest 0", "M_Outside 5 4 1:M_World 0", "M_Quest 0",
            "M_Stays 8:M_Cell 6:M_Cell 3 2 0", "M_Topic 10:M_Quest 0", "M_World 0"], Layout(game).Order(StringComparer.Ordinal));
        Assert.Equal((onam, 1u), Header(game));
    }

    [Theory]
    [InlineData("M_Cell", "M_Cell M_Ref M_Stays")]
    [InlineData("M_World", "M_FarRef M_Outside M_World")]
    [InlineData("M_Quest", "M_Branch M_Line M_Line2 M_Quest M_Scene M_Topic")]
    [InlineData("M_Topic", "M_Line M_Line2 M_Quest M_Topic")]
    public void With_children_copies_what_belongs_to_a_named_record(string record, string all)
    {
        using var game = World();
        var (code, stdout, stderr) = Copy(game, "--record", record, "--with-children");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(all, string.Join(" ", Records(New(game)).Select(PatchLinksTests.Edid).Order(StringComparer.Ordinal)));
        if (record == "M_Quest") Assert.Equal(("M_Branch M_Line M_Line2 M_Scene M_Topic", 0u), Header(game));
        Assert.Equal(record == "M_Topic" ? 1 : 0, stdout.Split('\n').Count(l => l.Contains("(brought along")));
    }

    /// <summary>These three index the plugin that holds them, and a wrong RNAM crashed the game (patch leaves them out too).</summary>
    [Fact]
    public void A_worldspace_is_copied_without_its_lists()
    {
        using var game = World();
        var path = Path.Combine(game.Data, "Mod.esm");
        var raw = RawPlugin.Read(path);
        var world = raw.Records().Single(r => PatchLinksTests.Edid(r) == "M_World");
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [world.FormId] = world.WithSubrecords([.. world.Subrecords(), ("OFST", new byte[12]), ("CLSZ", new byte[12])]) });
        raw.Write(path);
        var fields = Record(path, "M_World").Subrecords();
        var (code, stdout, stderr) = Copy(game, "--record", "M_World");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(fields.SkipLast(2).Select(f => f.Sig), Record(New(game), "M_World").Subrecords().Select(f => f.Sig));
    }

    /// <summary>What stands under a parent that can't be copied is left out with it, and a parent nothing needs any more goes.</summary>
    [Fact]
    public void What_belongs_to_a_parent_that_is_left_out_is_left_out_too()
    {
        using var game = World();
        game.Damage("Mod.esm", "M_Topic");
        var (code, stdout, stderr) = Copy(game, "--record", "M_Line", "--record", "B_Ref");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: INCOMPLETE (2 of 4 records copied, 1 of them brought along, 2 left out; ", ExeTests.ResultLine(stdout));
        Assert.Matches(@"(?m)^NOT COPIED: DIAL M_Topic \[\w{6}:Mod\.esm\]: it is damaged \(", stdout);
        Assert.Matches(@"(?m)^NOT COPIED: INFO M_Line \[\w{6}:Mod\.esm\]: it belongs to DIAL M_Topic \[\w{6}:Mod\.esm\], which isn't copied\r?$", stdout);
        Assert.Equal(["B_Cell", "B_Ref"], Records(New(game)).Select(PatchLinksTests.Edid).Order());   // the quest was needed only for the line
        Assert.Equal(["Base.esm"], GameData.HeaderMasters(New(game)));
    }

    /// <summary>A group label or a header list that goes wrong is found.</summary>
    [Theory]
    [InlineData("label", " isn't in the same groups as in the original")]
    [InlineData("onam", "the header's ONAM lists 1 records, and the file holds 1 that belong in it")]
    [InlineData("incc", "the header counts 2 interior cells, and the file holds 1")]
    public void A_bad_group_or_header_is_not_kept(string what, string reason)
    {
        using var game = World();
        EditProof.CorruptForTest = bytes =>
        {
            if (what == "label")
            {
                var at = Enumerable.Range(0, bytes.Length - 24).Single(i => bytes.AsSpan(i, 4).SequenceEqual("GRUP"u8) && bytes[i + 12] == 9);
                bytes[at + 8]++;
            }
            else
            {
                var at = bytes.AsSpan().IndexOf(what == "onam" ? "ONAM"u8 : "INCC"u8);
                bytes[at + 6]++;
            }
            return bytes;
        };
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = CopyCommand.Run(Args(game, "--record", "M_Ref"), "0", "", stdout, stderr);
            Assert.True(code == 1, stdout.ToString() + stderr);
            Assert.Contains(reason, stdout.ToString().Split('\n').Single(l => l.StartsWith("proof copies: FAILED: ")));
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>A write that goes wrong is found, and the file goes.</summary>
    [Theory]
    [InlineData("value", "B_Misc [", "'s DATA field differs from the original in more than the numbers of its links")]
    [InlineData("link", "B_Misc [", " links to other records in the new file")]
    [InlineData("unlisted link", "B_Misc [", "'s DSDL field links to another record in the new file")]
    [InlineData("count", "the header counts ", "")]
    [InlineData("record", "the new file holds 3 records, not the 2 chosen", "")]
    public void A_bad_write_is_not_kept(string what, string reason, string more)
    {
        using var game = Made();
        EditProof.CorruptForTest = bytes =>
        {
            var path = Path.Combine(game.Dir, "bad.esm");
            File.WriteAllBytes(path, bytes);
            var raw = RawPlugin.Read(path);
            if (what == "count") { bytes[24 + 6 + 4]++; return bytes; }
            if (what == "record") raw.Groups[0].Items.Add(raw.Records().First() with { });
            else
            {
                var r = raw.Records().Single(r => PatchLinksTests.Edid(r) == "B_Misc");
                var fields = r.Subrecords();
                var at = fields.FindIndex(f => f.Sig == what switch { "value" => "DATA", "link" => "KWDA", _ => "DSDL" });
                // the last number of the keywords, and DSDL, name records of Mod.esm: 01 here, 02 in Mod.esm
                if (what == "value") fields[at].Data[0]++; else fields[at].Data[^1]++;
                raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r.WithSubrecords(fields) });
            }
            raw.Write(path);
            var bad = File.ReadAllBytes(path);
            if (what == "record") bad[24 + 6 + 4]++;
            return bad;
        };
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = CopyCommand.Run(Args(game, "--record", "B_Misc", "--record", "M_Sword"), "0", "", stdout, stderr);
            Assert.True(code == 1, stdout.ToString() + stderr);
            Assert.StartsWith("RESULT: NOT KEPT (the copies proof failed; ", ExeTests.ResultLine(stdout.ToString()));
            var line = stdout.ToString().Split('\n').Single(l => l.StartsWith("proof copies: FAILED: "));
            Assert.Contains(reason, line);
            Assert.Contains(more, line);
            Assert.False(File.Exists(New(game)));
            Assert.Empty(Directory.GetDirectories(game.Dir).Where(d => d.Contains(".tmp-")));   // no temporary folder stays
        }
        finally { EditProof.CorruptForTest = null; }
    }

    internal static uint NextId(string path) => BitConverter.ToUInt32(RawPlugin.Read(path).Header.Subrecords().Single(s => s.Sig == "HEDR").Data, 8);

    /// <summary>New records get IDs from 000800 and the prefix. Links between them follow the copies (DSDL is one Mutagen keeps as bytes),
    /// and the others stay, so the plugin itself is no master here.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void As_new_makes_new_records_whose_links_follow_the_copies(PluginStyle style)
    {
        using var game = Made(style);
        var (code, stdout, stderr) = Copy(game, "--record", "B_Misc", "--record", "Mod_K1", "--record", "Mod_K2", "--as-new", "--prefix", "N_");
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: KEPT (3 records copied, 3 of them as new; 3 proofs passed; ", ExeTests.ResultLine(stdout));
        Assert.Equal(["Base.esm", "Small2.esm"], GameData.HeaderMasters(New(game)));
        var records = Records(New(game));
        Assert.Equal(["N_B_Misc", "N_Mod_K1", "N_Mod_K2"], records.Select(PatchLinksTests.Edid).Order());
        Assert.Equal([0x01000800u, 0x01000801u, 0x01000802u], records.Select(r => r.FormId).Order());   // Base.esm is the one full master
        Assert.Equal(0x803u, NextId(New(game)));
        string Is(string edid) => $"New.esm {Record(New(game), edid).FormId & 0xFFFFFF:X6}";
        Assert.Equal($"Base.esm 000801, Small2.esm 000802, {Is("N_Mod_K1")}", Links(game, "N_B_Misc", "KWDA"));
        Assert.Equal(Is("N_Mod_K2"), Links(game, "N_B_Misc", "DSDL"));
        Assert.Matches(@"(?m)^copied MISC B_Misc \[\w{6}:Base\.esm\] as N_B_Misc \[00080\d:New\.esm\]: (1 link renumbered for the new masters, )?2 links to other copies\r?$", stdout);
        Assert.Contains("note: files aren't copied.", stdout);
    }

    /// <summary>A link to a record that isn't copied stays on the original, whatever its number.</summary>
    [Fact]
    public void As_new_leaves_other_links_on_the_original()
    {
        using var game = Made();
        var (code, stdout, stderr) = Copy(game, "--record", "B_Misc", "--as-new", "--prefix", "N_");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["Base.esm", "Small2.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal("Base.esm 000801, Small2.esm 000802, Mod.esm 000801", Links(game, "N_B_Misc", "KWDA"));
        Assert.Equal("Mod.esm 000802", Links(game, "N_B_Misc", "DSDL"));
        Assert.DoesNotContain("to other copies", stdout);
    }

    /// <summary>The parents of a new record are overrides, and only those of a master are in ONAM. A new cell is in the block of its ID:
    /// 000800 is 2048, so block 8 and sub-block 4.</summary>
    [Theory]
    [InlineData("M_Ref", false, "M_Cell 3 2 0|N_M_Ref 9:M_Cell 6:M_Cell 3 2 0", 1u)]
    [InlineData("M_FarRef", false, "M_World 0|M_Outside 5 4 1:M_World 0|N_M_FarRef 9:M_Outside 6:M_Outside 5 4 1:M_World 0", 0u)]
    [InlineData("M_Topic", false, "M_Quest 0|N_M_Topic 10:M_Quest 0", 0u)]
    [InlineData("M_Cell", true, "N_M_Cell 3 2 0|N_M_Ref 9:N_M_Cell 6:N_M_Cell 3 2 0|N_M_Stays 8:N_M_Cell 6:N_M_Cell 3 2 0", 1u)]
    [InlineData("M_Quest", true, "N_M_Quest 0|N_M_Topic 10:N_M_Quest 0|N_M_Line 7:N_M_Topic 10:N_M_Quest 0|N_M_Line2 7:N_M_Topic 10:N_M_Quest 0|N_M_Scene 10:N_M_Quest 0|N_M_Branch 10:N_M_Quest 0", 0u)]
    public void As_new_puts_new_records_in_the_right_groups(string record, bool children, string layout, uint interiors)
    {
        using var game = World();
        var (code, stdout, stderr) = Copy(game, ["--record", record, "--as-new", "--prefix", "N_", .. children ? ["--with-children"] : Array.Empty<string>()]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(layout.Split('|').Order(), Layout(game).Order());
        Assert.Equal(("", interiors), Header(game));
        Assert.Equal(!children, GameData.HeaderMasters(New(game)).Contains("Mod.esm"));   // only a parent needs it
        if (record == "M_Cell")
        {
            Assert.Equal(0x800u, Record(New(game), "N_M_Cell").FormId & 0xFFFFFF);
            Assert.Equal((8u, 4u), Block(New(game), "N_M_Cell"));
        }
        if (record == "M_Quest") Assert.Equal($"New.esm {Record(New(game), "N_M_Quest").FormId & 0xFFFFFF:X6}", Links(game, "N_M_Topic", "QNAM"));
    }

    /// <summary>A topic with three lines, all in its list (TIFL, TIFC), as the Creation Kit writes it. The last one is deleted, so it can't be a new record.</summary>
    internal static Game Talk()
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            var quest = b.Mod.Quests.AddNew("M_Quest");
            var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink<IQuestGetter>() };
            foreach (var line in new[] { "M_Line3", "M_Line", "M_Line2" }) topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = line });
            EditRemoveTests.ListLines(topic);
            topic.Responses.Reverse();
            topic.Responses.Single(l => l.EditorID == "M_Line3").MajorRecordFlagsRaw |= 0x20;
            quest.DialogTopics.Add(topic);
        });
        return game;
    }

    /// <summary>A new topic lists the lines that are copied with it, in the original's order, and no other topic's. (`check` calls those an ERROR.)</summary>
    [Theory]
    [InlineData("M_Topic", false, 0, "")]
    [InlineData("M_Topic", true, 2, "N_M_Line N_M_Line2")]
    [InlineData("M_Topic M_Line2", false, 0, "N_M_Line2")]
    [InlineData("M_Quest", true, 2, "N_M_Line N_M_Line2")]
    public void A_new_topic_lists_only_its_own_lines(string records, bool children, int exit, string lines)
    {
        using var game = Talk();
        var (code, stdout, stderr) = Copy(game, [.. records.Split(' ').SelectMany(r => new[] { "--record", r }), "--as-new", "--prefix", "N_", .. children ? ["--with-children"] : Array.Empty<string>()]);
        Assert.True(code == exit, stdout + stderr);
        Assert.Contains("proof check: passed", stdout);
        var names = Records(New(game)).ToDictionary(r => r.FormId, PatchLinksTests.Edid);
        var fields = Record(New(game), "N_M_Topic").Subrecords().ToList();
        Assert.Equal(lines, string.Join(" ", fields.Single(f => f.Sig == "TIFL").Data.Chunk(4).Select(n => names[BitConverter.ToUInt32(n)])));
        Assert.Equal(lines.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length, BitConverter.ToInt32(fields.Single(f => f.Sig == "TIFC").Data));
        Assert.Equal(records != "M_Quest", GameData.HeaderMasters(New(game)).Contains("Mod.esm"));   // a listed line that isn't copied needs no master
        Assert.DoesNotContain("doesn't list", stdout);
    }

    /// <summary>The copies proof sees a list that names another line.</summary>
    [Fact]
    public void A_new_topics_wrong_list_fails_the_proof()
    {
        using var game = Talk();
        EditProof.CorruptForTest = made => { made[made.AsSpan().IndexOf("TIFL"u8) + 6]++; return made; };
        try
        {
            using var stdout = new StringWriter();
            var code = CopyCommand.Run(Args(game, "--record", "M_Topic", "--with-children", "--as-new", "--prefix", "N_"), "0", "", stdout, TextWriter.Null);
            Assert.True(code == 1 && stdout.ToString().Contains("proof copies: FAILED: "), stdout.ToString());
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>A new line goes under the original topic, which copy leaves as it is, so that topic doesn't list it.</summary>
    [Theory]
    [InlineData("M_Line", true)]
    [InlineData("M_Line", false)]
    public void A_line_its_topic_doesnt_list_gets_a_warning(string line, bool asNew)
    {
        using var game = Talk();
        var (code, stdout, stderr) = Copy(game, ["--record", line, .. asNew ? ["--as-new", "--prefix", "N_"] : Array.Empty<string>()]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(asNew, System.Text.RegularExpressions.Regex.IsMatch(stdout, @"(?m)^WARNING: DIAL M_Topic \[\w{6}:Mod\.esm\] doesn't list a line copied under it \(INFO M_Line \[\w{6}:Mod\.esm\]\), because copy leaves that topic as it is, "));
        Assert.Equal(asNew, stdout.Contains("WARNING: "));
    }

    /// <summary>A --masters-dir folder can hold another version of the plugin (an installed one, for example). copy names it and says what to do,
    /// and doing that works. The same plugin there is no reason to stop.</summary>
    [Fact]
    public void Another_version_in_a_masters_folder_is_refused()
    {
        using var game = Made();
        var (installed, built) = (Path.Combine(game.Data, "Mod.esm"), Path.Combine(game.Sub("Build"), "Mod.esm"));
        File.Copy(installed, built);
        (int Code, string Stdout, string Stderr) Run(params string[] rest) => ExeTests.RunSplit(["copy", built, "--record", "B_Misc", "--record", "M_Sword", "--out", New(game), "--quiet", .. rest]);
        var (code, stdout, stderr) = Run("--data", game.Data, "--masters-dir", game.Data);
        Assert.True(code == 0, stdout + stderr);
        File.Delete(New(game));

        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(2); b.Top<MiscItem>("B_Misc").Value = 1; });
        Refused(game, $"{installed}, in a --masters-dir folder, is another version of the plugin to copy from", Run("--data", game.Data, "--masters-dir", game.Data));

        (code, stdout, stderr) = Run("--data", game.Data);
        Assert.True(code == 0, stdout + stderr);
        File.Copy(built, installed, true);   // Links reads the new plugin beside its masters
        Assert.Equal("Base.esm 000801, Small2.esm 000802, Mod.esm 000801", Links(game, "B_Misc", "KWDA"));
        Assert.Equal("Mod.esm 000802", Links(game, "B_Misc", "DSDL"));
    }

    /// <summary>A master of a master can have the name too, as `edit --rename-editorids` sees it.</summary>
    [Fact]
    public void A_name_a_masters_master_has_is_taken()
    {
        using var game = new Game();
        game.Mod("Deep.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.MiscItems.AddNew("N_M_Sword"); });
        game.Mod("Lib.esm", PluginStyle.Full, b => b.Fill(1), ["Deep.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.MiscItems.AddNew("M_Sword"); }, ["Lib.esm"]);
        var (code, stdout, stderr) = Copy(game, "--record", "M_Sword", "--as-new", "--prefix", "N_");
        Assert.True(code == 2 && stdout.Contains("is taken: Deep.esm has a record with that name"), stdout + stderr);
    }

    internal static (uint Block, uint Sub) Block(string path, string cell)
    {
        (uint, uint) found = default;
        using var f = new RawFile(path);
        var id = Record(path, cell).FormId;
        var walker = new RawWalker(f, deep: false, (_, _, _) => { });
        walker.OnRecord = r => { if (r.FormId == id) found = (walker.CurrentGroups.Single(g => g.Type == 2).Label, walker.CurrentGroups.Single(g => g.Type == 3).Label); };
        walker.Walk();
        return found;
    }

    /// <summary>A parent that is brought along is the original's override, so its links don't follow the copies.</summary>
    [Fact]
    public void As_new_leaves_a_parents_links_on_the_original()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            var place = b.Mod.Locations.AddNew("M_Place");
            var cell = new Cell(b.Mod) { EditorID = "M_Cell", Flags = Cell.Flag.IsInteriorCell };
            cell.Location.SetTo(place);
            cell.Temporary.Add(new PlacedObject(b.Mod) { EditorID = "M_Ref", Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")) });
            b.Mod.Cells.Add(new CellBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { cell } } } });
        });
        var id = Record(Path.Combine(game.Data, "Mod.esm"), "M_Place").FormId & 0xFFFFFF;
        var (code, stdout, stderr) = Copy(game, "--record", "M_Ref", "--record", "M_Place", "--as-new", "--prefix", "N_");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["M_Cell", "N_M_Place", "N_M_Ref"], Records(New(game)).Select(PatchLinksTests.Edid).Order());
        Assert.Equal($"Mod.esm {id:X6}", Links(game, "M_Cell", "XLCN"));
    }

    /// <summary>Mutagen reads an armor addon's bone modifiers but doesn't list them as links.</summary>
    [Fact]
    public void As_new_follows_an_armor_addons_bone_modifiers()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            var bone = b.Mod.BoneModifiers.AddNew("M_Bone");
            b.Mod.ArmorAddons.AddNew("M_Addon").BoneDataModifiers = new Mutagen.Bethesda.Plugins.Records.GenderedItem<ExtendedList<IFormLinkGetter<IBoneModifierGetter>>>(null!, [new FormLink<IBoneModifierGetter>(bone.FormKey)]);
        });
        var (code, stdout, stderr) = Copy(game, "--record", "M_Bone", "--record", "M_Addon", "--as-new", "--prefix", "N_");
        Assert.True(code == 0, stdout + stderr);
        Assert.Matches(@"as N_M_Addon \[\w{6}:New\.esm\]: 1 link to other copies", stdout);
        Assert.DoesNotContain("Mod.esm", GameData.HeaderMasters(New(game)));
    }

    /// <summary>A new cell leaves the block it shared with one that stays an override.</summary>
    [Fact]
    public void As_new_moves_only_the_new_cell_to_another_block()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            Cell Made(string edid)
            {
                var cell = new Cell(b.Mod) { EditorID = edid, Flags = Cell.Flag.IsInteriorCell };
                cell.Temporary.Add(new PlacedObject(b.Mod) { EditorID = edid + "Ref", Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")) });
                return cell;
            }
            b.Mod.Cells.Add(new CellBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { Made("M_One"), Made("M_Two") } } } });
        });
        var (code, stdout, stderr) = Copy(game, "--record", "M_OneRef", "--record", "M_Two", "--as-new", "--prefix", "N_", "--with-children");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["M_One 3 2 0", "N_M_OneRef 9:M_One 6:M_One 3 2 0", "N_M_Two 3 2 0", "N_M_TwoRef 9:N_M_Two 6:N_M_Two 3 2 0"], Layout(game).Order(StringComparer.Ordinal));
        Assert.Equal((1u, 1u), Block(New(game), "M_One"));
        Assert.Equal((9u, 4u), Block(New(game), "N_M_Two"));   // 000801 is 2049
        Assert.Equal(("", 2u), Header(game));
        var raw = RawPlugin.Read(New(game));
        Assert.Equal(raw.ItemCount(), BitConverter.ToInt32(raw.Header.Subrecords().Single(s => s.Sig == "HEDR").Data, 4));
    }

    [Theory]
    [InlineData("B_Navm", "a new navmesh needs its own entries in the game's navmesh map")]
    [InlineData("M_World", "a new worldspace needs cells of its own")]
    [InlineData("M_Outside", "it is an exterior cell, and its place in the worldspace is taken")]
    [InlineData("M_Topic", "it is a partial form", 0x4000u)]
    [InlineData("M_Topic", "it is deleted", 0x20u)]
    public void What_cant_be_a_new_record_is_left_out_and_named(string record, string reason, uint flag = 0)
    {
        using var game = World();
        var path = Path.Combine(game.Data, "Mod.esm");
        if (flag != 0)
        {
            var raw = RawPlugin.Read(path);
            var at = (int)PluginEdit.Layout(File.ReadAllBytes(path)).Records.Single(r => r.FormId == Record(path, record).FormId).Offset;
            var bytes = File.ReadAllBytes(path);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at + 8), BitConverter.ToUInt32(bytes, at + 8) | flag);
            File.WriteAllBytes(path, bytes);
        }
        var (code, stdout, stderr) = Copy(game, "--record", record, "--record", "M_Stays", "--as-new", "--prefix", "N_");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: INCOMPLETE (2 of 3 records copied, 1 of them as new, 1 of them brought along, 1 left out; ", ExeTests.ResultLine(stdout));
        Assert.Matches($@"(?m)^NOT COPIED: \w{{4}} {record} \[\w{{6}}:\w+\.esm\]: {reason}", stdout);
        Assert.Equal(["M_Cell", "N_M_Stays"], Records(New(game)).Select(PatchLinksTests.Edid).Order());
    }

    [Theory]
    [InlineData("the new EditorID N_Sword for MISC Sword [", "is taken: Mod.esm has a record with that name", "Sword")]
    [InlineData("the new EditorID B_Spell for MISC Spell [", "is taken: Base.esm has a record with that name", "Spell")]
    [InlineData("2 of the records would have the new EditorID N_Twin", "", "000802:Mod.esm", "000803:Mod.esm")]
    public void A_new_name_that_is_taken_is_refused(string reason, string more, params string[] records)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            foreach (var edid in new[] { "Sword", "Spell", "Twin", "twin", "n_sword" }) b.Mod.MiscItems.AddNew(edid);
        });
        var run = Copy(game, [.. records.SelectMany(r => new[] { "--record", r }), "--as-new", "--prefix", reason.Contains("B_") ? "B_" : "N_"]);
        Refused(game, reason, run);
        Assert.Contains(more, run.Stderr);
    }

    /// <summary>An ERROR the original has already isn't the copy's, although check names the record by its new name.</summary>
    [Fact]
    public void As_new_keeps_a_copy_with_the_originals_error()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            b.Mod.MiscItems.AddNew("M_Broken").Keywords = [Keyword("000999:Base.esm")];
        });
        Assert.Contains("M_Broken", ExeTests.RunSplit("check", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data).Stdout.Split('\n').Single(l => l.Contains("which doesn't exist")));
        var (code, stdout, stderr) = Copy(game, "--record", "M_Broken", "--as-new", "--prefix", "N_");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("proof check: passed: no new ERROR (1 in all", stdout);
    }

    /// <summary>A new record that goes wrong is found.</summary>
    [Theory]
    [InlineData("edid", " has the EditorID N_B_Misd, not N_B_Misc")]
    [InlineData("link", " links to other records in the new file")]
    [InlineData("unlisted link", "'s DSDL field links to another record in the new file")]
    [InlineData("next", "the header's next free ID is 000802, and the file holds a record 000802 of its own")]
    [InlineData("block", " isn't in the same groups as in the original")]
    public void A_bad_new_record_is_not_kept(string what, string reason)
    {
        using var game = what == "block" ? World() : Made();
        EditProof.CorruptForTest = bytes =>
        {
            if (what == "next") { bytes[24 + 6 + 8]--; return bytes; }
            if (what == "block")
            {
                bytes[Enumerable.Range(0, bytes.Length - 24).Single(i => bytes.AsSpan(i, 4).SequenceEqual("GRUP"u8) && bytes[i + 12] == 2) + 8]++;
                return bytes;
            }
            var path = Path.Combine(game.Dir, "bad.esm");
            File.WriteAllBytes(path, bytes);
            var raw = RawPlugin.Read(path);
            var r = raw.Records().Single(r => PatchLinksTests.Edid(r) == "N_B_Misc");
            var fields = r.Subrecords();
            var data = fields.Single(f => f.Sig == what switch { "edid" => "EDID", "link" => "KWDA", _ => "DSDL" }).Data;
            // the last character, or the number the link has in Mod.esm, as if it hadn't been followed
            if (what == "edid") data[^2]++; else Id(what == "link" ? 0x02000801u : 0x02000802u).CopyTo(data, data.Length - 4);
            raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r.WithSubrecords(fields) });
            raw.Write(path);
            return File.ReadAllBytes(path);
        };
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            string[] records = what == "block" ? ["--record", "M_Cell"] : ["--record", "B_Misc", "--record", "Mod_K1", "--record", "Mod_K2"];
            var code = CopyCommand.Run(Args(game, [.. records, "--as-new", "--prefix", "N_"]), "0", "", stdout, stderr);
            Assert.True(code == 1, stdout.ToString() + stderr);
            Assert.Contains(reason, stdout.ToString().Split('\n').Single(l => l.StartsWith("proof copies: FAILED: ")));
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }
}
