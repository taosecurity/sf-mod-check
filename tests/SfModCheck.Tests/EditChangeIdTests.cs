// `edit --change-id <record>=<new ID>` (0.41.0): a new FormID for one record, of the plugin's own or in a master's range, and back. First shown on
// released mods; made-up plugins only here (EditFormIdsTests.Mod and CopyCommandTests.World).
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.EditFormIdsTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class EditChangeIdTests
{
    static uint[] Onam(string path) => [.. RawPlugin.Read(path).Header.Subrecords().Where(s => s.Sig == "ONAM").SelectMany(s => Enumerable.Range(0, s.Data.Length / 4).Select(i => BitConverter.ToUInt32(s.Data, i * 4)))];

    static int Count(string path, uint number)
    {
        var (bytes, id, n) = (File.ReadAllBytes(path), Id(number), 0);
        for (int at = 0; at + 4 <= bytes.Length; at++) if (bytes.AsSpan(at, 4).SequenceEqual(id)) n++;
        return n;
    }

    /// <summary>The new file becomes the input of the next edit. Gives the bytes the input had.</summary>
    static byte[] Next(Game game)
    {
        var before = File.ReadAllBytes(Input(game));
        File.Move(New(game), Input(game), overwrite: true);
        return before;
    }

    static Game Mod(PluginStyle style) => EditFormIdsTests.Mod(style, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);

    /// <summary>One record moves with every kind of link to it, the others stay, and the old ID gives the same file again.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void One_record_gets_another_ID_and_its_old_one_back(PluginStyle style)
    {
        using var game = Mod(style);
        var stdout = Ok(game, "--change-id", "K4=0x850");
        Assert.Equal(new[] { 0x800u, 0x801u, 0x802u, 0x803u, 0x850u, 0x805u }.Select((id, i) => $"K{i} {First(style) | id:X8}"), Keywords(New(game)));
        Assert.Equal(All, Links(New(game)));
        Assert.Contains("edit change-id: 1 of the plugin's own records has a new ID; 6 links renumbered", stdout);
        Assert.Contains("edit new ID: KYWD K4 000804 -> 000850", stdout);
        Assert.Contains("1 record renumbered; 1 warning about the old IDs; ", stdout);
        var first = Next(game);
        Ok(game, "--change-id", "000850:Mod.esm=000804");
        Assert.Equal(first, File.ReadAllBytes(New(game)));
    }

    /// <summary>Into a master's range and back. The number has the master's form there, and gap's word that no master has the record is no new loss.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, PluginStyle.Full)]
    [InlineData(PluginStyle.Medium, PluginStyle.Full)]
    [InlineData(PluginStyle.Light, PluginStyle.Full)]
    [InlineData(PluginStyle.Full, PluginStyle.Medium)]
    [InlineData(PluginStyle.Light, PluginStyle.Light)]
    public void A_record_goes_into_a_masters_range_and_back(PluginStyle style, PluginStyle master)
    {
        using var game = new Game();
        game.Mod("Extra.esm", master, b => b.Fill(4));
        var extra = File.ReadAllBytes(Path.Combine(game.Data, "Extra.esm"));
        game.Mod("Mod.esm", style, b =>
        {
            var target = b.Mod.Keywords.AddNew("M_Target");
            b.Mod.Keywords.AddNew("M_Other");
            b.Top<MiscItem>("B_Misc").Keywords = [target.ToLink<IKeywordGetter>()];
        }, ["Extra.esm"]);
        uint old = Record(Input(game), "M_Target").FormId, now = (master == PluginStyle.Full ? 0x01000000u : First(master)) | 0xABC;
        var stdout = Ok(game, "--change-id", "M_Target=000ABC:extra.esm");
        Assert.Equal(now, Record(New(game), "M_Target").FormId);
        Assert.Equal((2, 0, 2), (Count(Input(game), old), Count(New(game), old), Count(New(game), now)));
        Assert.Equal(Record(Input(game), "M_Other").FormId, Record(New(game), "M_Other").FormId);
        Assert.Contains($"edit new ID: KYWD M_Target {Local(old):X6}:Mod.esm -> 000ABC:Extra.esm", stdout);
        Assert.Contains("proof gap: passed: no new loss (0 error(s) and 1 warning(s), all in the input too but 1 the fixes make on purpose)", stdout);
        Assert.Contains("WARNING: a record has an ID in the range of Extra.esm now. Only the plugin's masters were searched for that ID", stdout);
        var first = Next(game);
        Assert.DoesNotContain("in the range of", Ok(game, "--change-id", $"000ABC:Extra.esm={Local(old):X6}"));
        Assert.Equal(first, File.ReadAllBytes(New(game)));
        Assert.Equal(extra, File.ReadAllBytes(Path.Combine(game.Data, "Extra.esm")));
    }

    /// <summary>The game ignores a temporary record in a master's range that the header's ONAM doesn't list, so the list gets it and loses it again.</summary>
    [Theory]
    [InlineData("M_Ref", true)]
    [InlineData("M_Line", true)]
    [InlineData("M_Scene", true)]
    [InlineData("M_Stays", false)]
    [InlineData("M_Quest", false)]
    public void The_headers_ONAM_follows(string record, bool listed)
    {
        using var game = World();
        var (old, before) = (Record(Input(game), record).FormId, Onam(Input(game)));
        Assert.Equal(3, before.Length);
        Ok(game, "--change-id", $"{record}=0ABCDE:Base.esm");
        Assert.Equal(listed ? [.. before, 0x0ABCDEu] : before, Onam(New(game)));
        var first = Next(game);
        Ok(game, "--change-id", $"{record}={Local(old):X6}");
        Assert.Equal(first, File.ReadAllBytes(New(game)));
    }

    /// <summary>Without the master flag too: gap asks for every one.</summary>
    [Fact]
    public void ONAM_follows_without_the_master_flag()
    {
        using var game = World();
        var bytes = File.ReadAllBytes(Input(game));
        bytes[8] &= 0xFE;
        File.WriteAllBytes(Input(game), bytes);
        Ok(game, "--change-id", "M_Ref=0ABCDE:Base.esm");
        Assert.Equal([.. Onam(Input(game)), 0x0ABCDEu], Onam(New(game)));
    }

    /// <summary>An interior cell goes to the block of its new ID with all that belongs to it, and the group labels follow.</summary>
    [Theory]
    [InlineData("000ABC")]
    [InlineData("0ABCDE:Base.esm")]
    public void An_interior_cell_moves_to_its_new_block(string to)
    {
        using var game = World();
        Ok(game, "--change-id", $"M_Cell={to}");
        var id = Local(Record(New(game), "M_Cell").FormId);
        Assert.Equal(Convert.ToUInt32(to[..6], 16), id);
        foreach (var held in new[] { "M_Cell", "M_Ref", "M_Stays" }) Assert.Equal((id % 10, id / 10 % 10), Blocks(New(game), held));
        Assert.Contains("M_Ref 9:M_Cell 6:M_Cell 3 2 0", Layout(game));
    }

    /// <summary>More than one in a run; one can take the ID another one leaves only in a second run.</summary>
    [Fact]
    public void Two_records_in_one_run()
    {
        using var game = Mod(PluginStyle.Full);
        Assert.Contains("2 records renumbered; ", Ok(game, "--change-id", "K1=000910", "--change-id", "K4=0ABCDE:Base.esm", "--rename-editorids", "K=New_K"));
        Assert.Equal(["New_K0 01000800", "New_K1 01000910", "New_K2 01000802", "New_K3 01000803", "New_K4 000ABCDE", "New_K5 01000805"], Keywords(New(game)));
    }

    /// <summary>The next free ID in the header is raised only when it has to be, and the record count stays, right or not.</summary>
    [Theory]
    [InlineData(0x950, 0x850, 0x950)]
    [InlineData(0x950, 0x950, 0x951)]
    [InlineData(0x950, 0xA00, 0xA01)]
    [InlineData(0x800, 0xA00, 0x800)]
    [InlineData(0, 0xA00, 0)]
    public void The_headers_counts_stay(uint next, uint id, uint after)
    {
        using var game = Mod(PluginStyle.Full);
        var bytes = File.ReadAllBytes(Input(game));
        Id(777).CopyTo(bytes, 24 + 6 + 4);
        Id(0xFF000000 | next).CopyTo(bytes, 24 + 6 + 8);
        File.WriteAllBytes(Input(game), bytes);
        Ok(game, "--change-id", $"K4={id:X6}");
        Assert.Equal((777u, 0xFF000000 | after), (BitConverter.ToUInt32(File.ReadAllBytes(New(game)), 24 + 6 + 4), NextId(New(game))));
    }

    [Theory]
    [InlineData("K1=000804", "Mod.esm holds a record 000804:Mod.esm already (KYWD K4 [000804:Mod.esm]).", "Give an ID that no record has.")]
    [InlineData("K1=000802:Base.esm", "Base.esm holds a record 000802:Base.esm already.", "`sf-mod-check find <ID>` shows whether one does.")]
    [InlineData("K1=000ABC:Base.esm", "Late.esm holds a record 000ABC:Base.esm already.", "Give an ID that no record has")]
    [InlineData("B_Misc=000900", "000800:Base.esm is a record of Base.esm, and Mod.esm only changes it", "`sf-mod-check copy --as-new`")]
    [InlineData("M_Clash=000900", "000801:Base.esm is a MISC in Mod.esm and a KYWD in Base.esm, so it can't be told which of the two a link means.", "--remove <record>` takes the record out.")]
    [InlineData("K1=001000:Small.esm", "Small.esm is a light plugin, and its records have IDs from 000800 to 000FFF, so 001000 can't be one.", "Give an ID up to 000FFF.")]
    [InlineData("K1=FFFFFF", "Mod.esm is a full plugin, and its records have IDs from 000800 to FFFFFE", "Give an ID up to FFFFFE.")]
    [InlineData("K1=000900:Other.esm", "Other.esm isn't a master of Mod.esm", "run edit with --add-master Other.esm first.")]
    [InlineData("K1=000801", "K1 has the ID 000801:Mod.esm already", "Leave out that --change-id.")]
    [InlineData("K1=000900 K1=000901", "000801:Mod.esm is named by --change-id twice", "Give one --change-id for it.")]
    [InlineData("K1=000900 K4=000900", "--change-id gives 000900:Mod.esm to two records", "Give each record an ID of its own.")]
    [InlineData("M_Low=000900", "000123:Mod.esm has an ID below 000800", "Leave out that --change-id.")]
    public void What_cant_be_done_is_refused(string changes, string reason, string fix)
    {
        using var game = new Game();
        game.Mod("Small.esm", PluginStyle.Light, b => b.Fill(1));
        game.Mod("Late.esm", PluginStyle.Full, b => b.Mod.Keywords.Add(new Keyword(FormKey.Factory("000ABC:Base.esm"), StarfieldRelease.Starfield) { EditorID = "L_Injected" }));
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            foreach (var (id, name) in new[] { (0x123u, "M_Low"), (0x801u, "K1"), (0x804u, "K4") }) b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = name });
            b.Top<MiscItem>("B_Misc").Value = 7;
            b.Mod.MiscItems.Add(new MiscItem(FormKey.Factory("000801:Base.esm"), StarfieldRelease.Starfield) { EditorID = "M_Clash" });
        }, ["Small.esm", "Late.esm"]);
        var (code, stdout, stderr) = Edit(game, [.. changes.Split(' ').SelectMany(c => new[] { "--change-id", c })]);
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: REFUSED (" + reason, stdout);
        Assert.Contains(fix, stderr);
        Assert.False(File.Exists(New(game)));
    }

    [Theory]
    [InlineData("K1", "--change-id takes <record>=<new ID>, for example --change-id MyMod_Sword=000900")]
    [InlineData("=000900", "--change-id takes <record>=<new ID>")]
    [InlineData("K1=01000900", "--change-id takes <record>=<new ID>")]
    [InlineData("K1=000900:..\\A.esm", "--change-id takes <record>=<new ID>")]
    [InlineData("K1=0007FF", "--change-id \"K1=0007FF\" gives an ID below 000800, which the game keeps for itself.")]
    [InlineData("K1=900 --compact light", "--compact and --change-id don't go in one run: run edit with --compact first, then again on the new file with --change-id.")]
    [InlineData("K1=900 --remove K4", "--remove and --change-id don't go in one run: run edit with --remove first")]
    [InlineData("K1=900 --redirect K1=K4", "--change-id and --redirect don't go in one run")]
    [InlineData("K1=900 --fix-lists", "--change-id and --fix-lists don't go in one run")]
    public void What_cant_be_asked_for(string args, string message)
    {
        Assert.Null(EditCommand.Parse(["Mod.esm", "--out", "New.esm", "--change-id", .. args.Split(' ')], out var error, out _));
        Assert.StartsWith(message, error);
    }

    /// <summary>A write that goes wrong isn't kept: the record or a link on its old number, a link to a neighbor, the header's ONAM without the record.</summary>
    [Theory]
    [InlineData("record", "M_Ref")]
    [InlineData("neighbor", "M_List")]
    [InlineData("onam", "the header's ONAM lacks")]
    [InlineData("count", "the header's HEDR record count is")]
    public void A_bad_write_is_not_kept(string what, string reason)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            var cell = new Cell(b.Mod) { EditorID = "M_Cell", Flags = Cell.Flag.IsInteriorCell };
            var placed = new PlacedObject(b.Mod) { EditorID = "M_Ref", Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")) };
            cell.Temporary.Add(placed);
            b.Mod.Cells.Add(new CellBlock { GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = [new CellSubBlock { GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }] });
            b.Mod.FormLists.AddNew("M_List").Items.Add(placed.ToLink<IStarfieldMajorRecordGetter>());
        });
        EditProof.CorruptForTest = bytes =>
        {
            int list = bytes.AsSpan().IndexOf("M_List"u8), at = what switch
            {
                "record" => bytes.AsSpan().IndexOf("M_Ref"u8) - 6 - 24 + 12,
                "neighbor" => list + bytes.AsSpan(list).IndexOf("LNAM"u8) + 6,
                "onam" => bytes.AsSpan().IndexOf("ONAM"u8) + 6,
                _ => 24 + 6 + 4,
            };
            bytes[at]++;
            return bytes;
        };
        try
        {
            var (code, stdout, stderr) = Edit(game, "--change-id", "M_Ref=0ABCDE:Base.esm");
            Assert.True(code == 1, stdout + stderr);
            Assert.Contains(reason, stdout.Split('\n').Single(l => l.StartsWith("proof diff: FAILED: ")));
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>Face files and icons are in the folder of the file whose range the ID is in.</summary>
    [Fact]
    public void A_warning_says_where_face_files_go()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.Npcs.AddNew("M_Npc"));
        var old = Local(Record(Input(game), "M_Npc").FormId);
        Assert.Contains($"if the mod has such files, rename {old:x8} to 000abcde in their names, and move them to the folder of Base.esm.", Ok(game, "--change-id", "M_Npc=0ABCDE:Base.esm"));
    }

    [Fact]
    public void Json_has_both_keys()
    {
        using var game = Mod(PluginStyle.Full);
        var (code, stdout, stderr) = Edit(game, "--change-id", "K4=0ABCDE:Base.esm", "--json");
        Assert.True(code == 0, stdout + stderr);
        var edit = JsonDocument.Parse(stdout).RootElement.GetProperty("edits").EnumerateArray().Last();
        Assert.Equal(["change-id", "000804:Mod.esm", "0ABCDE:Base.esm", "KYWD", "K4"], new[] { "edit", "record", "newRecord", "type", "editorId" }.Select(k => edit.GetProperty(k).GetString()));
    }
}
