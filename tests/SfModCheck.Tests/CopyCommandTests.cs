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

    /// <summary>Two of the four masters aren't needed, so the numbers of a light one and of the mod itself change. DSDL is a
    /// link Mutagen keeps as bytes.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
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

    /// <summary>0.40.0: this account may read the plugin and not a folder above it, as with another account's Steam folder. The
    /// refusal blamed --out.</summary>
    [WindowsFact("on Linux and macOS nothing below such a folder can be read")]
    public void An_input_below_a_folder_that_cant_be_read_is_refused_by_that_folder()
    {
        using var game = Made();
        var outer = Path.Combine(game.Dir, "outer");
        var inner = Path.Combine(outer, "common");
        var plugin = Path.Combine(Directory.CreateDirectory(Path.Combine(inner, "Data")).FullName, "Mod.esm");
        File.Copy(Path.Combine(game.Data, "Mod.esm"), plugin);
        void Deny(string dir, System.Security.AccessControl.FileSystemRights rights, bool on)
        {
            var acl = new DirectoryInfo(dir).GetAccessControl();
            var rule = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!, rights, System.Security.AccessControl.AccessControlType.Deny);
            if (on) acl.AddAccessRule(rule); else acl.RemoveAccessRule(rule);
            new DirectoryInfo(dir).SetAccessControl(acl);
        }
        Deny(inner, System.Security.AccessControl.FileSystemRights.ReadAttributes, true);
        Deny(outer, System.Security.AccessControl.FileSystemRights.ListDirectory, true);
        try
        {
            foreach (var args in new[] { new[] { "copy", plugin, "--record", "B_Misc" }, ["edit", plugin, "--set-light"] })
            {
                var (code, stdout, stderr) = ExeTests.RunSplit([.. args, "--data", game.Data, "--out", New(game), "--quiet"]);
                Assert.Equal(2, code);
                Assert.Contains($"The input {plugin} can't be checked ({inner} on the way can't be read (access denied)", stdout);
                Assert.Contains("Make sure this account can read every folder on the path for the input, or use another path, such as a copy of the plugin", stderr);
                Assert.DoesNotContain("is the input (through a link)", stdout);
            }
        }
        finally
        {
            Deny(outer, System.Security.AccessControl.FileSystemRights.ListDirectory, false);
            Deny(inner, System.Security.AccessControl.FileSystemRights.ReadAttributes, false);
        }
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

    /// <summary>The command list says which options don't go together, as the refusal below does.</summary>
    [Fact]
    public void The_command_list_says_that_overwrite_excludes_as_new() => Assert.Equal(["--as-new"], CopyCommand.Spec.Options.Single(o => o.Name == "--overwrite").Excludes);

    [Theory]
    [InlineData("name at least one record with --record or --records-from")]
    [InlineData("copy takes one plugin per run", "Other.esm", "--record", "x")]
    [InlineData("give --out once", "--out", "Other.esm", "--record", "x")]
    [InlineData("--as-new needs --prefix", "--as-new", "--record", "x")]
    [InlineData("--prefix works only with --as-new", "--prefix", "N_", "--record", "x")]
    [InlineData("--prefix takes a prefix with no spaces or control characters", "--as-new", "--prefix", "N _", "--record", "x")]
    [InlineData("--prefix needs the start of the new EditorIDs", "--as-new", "--prefix", "", "--record", "x")]
    [InlineData("is neither a FormKey (000801:MyMod.esm) nor a console FormID", "--records-from", "<list>")]
    [InlineData("--overwrite needs --into, the plugin whose records are replaced", "--overwrite", "--record", "x")]
    [InlineData("give --overwrite or --as-new, not both", "--overwrite", "--into", "Mine.esm", "--as-new", "--prefix", "N_", "--record", "x")]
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
    [InlineData("M_Topic", true, 2, "N_M_Line N_M_Line2")]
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

    /// <summary>A new line under a topic that is copied as it is: the warning's command puts it into the topic's list.</summary>
    [Fact]
    public void A_line_that_its_topic_does_not_list_gets_into_the_list()
    {
        using var game = Talk();
        var (code, stdout, stderr) = Copy(game, "--record", "M_Line", "--as-new", "--prefix", "N_");
        Assert.Contains("add it to the topic's list of lines (TIFL) with `sf-mod-check edit <new file> --out <another file> --type DIAL --where \"FormKey = <topic>\" --add-row TopicInfoList --set \"TopicInfoList[last]=<line>\"`.", stdout + stderr);
        Assert.Contains("doesn't list a line copied under it (INFO N_M_Line [000800:New.esm])", stdout + stderr);
        var next = Path.Combine(game.Dir, "next", "New.esm");
        Directory.CreateDirectory(Path.GetDirectoryName(next)!);
        var made = ExeTests.RunSplit(["edit", New(game), "--data", game.Data, "--out", next, "--quiet", "--type", "DIAL", "--where", "EditorID = M_Topic", "--add-row", "TopicInfoList", "--set", "TopicInfoList[last]=N_M_Line"]);
        Assert.True(code != 1 && made.Code == 0, stdout + stderr + made.Stdout + made.Stderr);
        var fields = Record(next, "M_Topic").Subrecords().ToList();
        Assert.Equal((4, Record(next, "N_M_Line").FormId), (BitConverter.ToInt32(fields.Single(f => f.Sig == "TIFC").Data), BitConverter.ToUInt32(fields.Single(f => f.Sig == "TIFL").Data, 12)));
    }
}
