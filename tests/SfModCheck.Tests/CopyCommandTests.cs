// 0.37.0: `copy` writes records of a plugin as overrides into a new one. Each test builds made-up plugins, runs the built program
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
    static byte[] Id(uint id, int size = 4) { var d = new byte[size]; BinaryPrimitives.WriteUInt32LittleEndian(d, id); return d; }
    static FormLink<IKeywordGetter> Keyword(string key) => new(FormKey.Factory(key));

    static string New(Game game) => Path.Combine(game.Dir, "New.esm");
    static string[] Args(Game game, params string[] rest) => [Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--out", New(game), "--quiet", .. rest];
    static (int Code, string Stdout, string Stderr) Copy(Game game, params string[] rest) => ExeTests.RunSplit(["copy", .. Args(game, rest)]);

    static List<BuildKit.RawRecord> Records(string path) => RawPlugin.Read(path).Records().ToList();
    static BuildKit.RawRecord Record(string path, string edid) => Records(path).Single(r => PatchLinksTests.Edid(r) == edid);

    /// <summary>The records a field of the new plugin links to, by its own master list.</summary>
    static string Links(Game game, string record, string sig)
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
    static Game Made(PluginStyle style = PluginStyle.Full)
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

    static void Refused(Game game, string reason, (int Code, string Stdout, string Stderr) run)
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
    static Game World(PluginStyle style = PluginStyle.Full)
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
    static string[] Layout(Game game)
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
    static (string Onam, uint Interiors) Header(Game game)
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
}
