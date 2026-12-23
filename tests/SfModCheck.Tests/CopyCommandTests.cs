// 0.37.0: `copy` writes records of a plugin as overrides into a new one. Each test builds made-up plugins, runs the built program
// (or the command in process, to force a bad write) and reads the new plugin's numbers by its own master list.
using System.Buffers.Binary;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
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
    [InlineData("B_Ref", "copy can't copy REFR B_Ref [")]
    [InlineData("B_Cell", "copy can't copy CELL B_Cell [")]
    [InlineData("M_Topic", "copy can't copy DIAL M_Topic [")]
    [InlineData("M_Twin", "Mod.esm holds 2 records for EditorID M_Twin")]
    public void A_record_copy_cant_take_is_refused(string record, string reason)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Ref();
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.DialogTopics.Add(new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink<IQuestGetter>() });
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
