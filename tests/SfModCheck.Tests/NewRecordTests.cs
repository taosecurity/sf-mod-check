// `edit --new-record` (0.43.0): records from nothing. Their fields were first compared with every official record of the eight types, and with records of
// published mods that were made again; made-up plugins only here (CopyCommandTests.World and the light plugin below).
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.EditFormIdsTests;
using static SfModCheck.Tests.HeaderEditTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class NewRecordTests
{
    static readonly string[] Plain = ["MESG", "FLST", "GLOB", "KYWD", "COBJ", "MISC", "LVLI"];
    static string[] Make(params string[] types) => [.. types.SelectMany(t => new[] { "--new-record", $"{t}=N_{t}" })];

    static List<(string Sig, byte[] Data)> Fields(string plugin, string record) => [.. Record(plugin, record).Subrecords().Select(s => (s.Sig, s.Data.ToArray()))];
    static string[] Groups(string plugin)
    {
        var b = File.ReadAllBytes(plugin);
        return [.. Bytes.Items(b).Where(i => i.Group && i.Parents.Count == 0).Select(i => Encoding.ASCII.GetString(b, (int)i.Off + 8, 4))];
    }

    static Dictionary<string, Dictionary<string, long>> Official()
    {
        using var s = typeof(RequiredFields).Assembly.GetManifestResourceStream("required-fields-seen.txt")!;
        return RequiredFields.Parse(new StreamReader(s));
    }

    /// <summary>Every field that all official records of the type have, and no other. Only a MISC lacks one, its model, and a NOTE names it.</summary>
    [Fact]
    public void Each_type_has_the_fields_that_every_official_record_has()
    {
        using var game = World();
        var stdout = Ok(game, Make(Plain));
        var official = Official();
        foreach (var type in Plain)
            Assert.Equal(official[type].Keys.Append("EDID").Except(["MODL"]).Distinct().Order(), Fields(New(game), $"N_{type}").Select(f => f.Sig).Order());
        Assert.Contains("edit new-record 000", stdout);
        Assert.Contains("; 7 records made; ", stdout);
        Assert.Contains("NOTE: MESG N_MESG has no text, which only you can choose: --set Description=... with --type MESG --where \"EditorID = N_MESG\".", stdout);
        Assert.Contains("NOTE: COBJ N_COBJ has no workbench and no object that it makes, which only you can choose: --set WorkbenchKeyword=... and --set CreatedObject=... with --type COBJ", stdout);
        Assert.Contains("NOTE: MISC N_MISC has no model, which only you can choose: --set Model.File=...", stdout);
        Assert.Equal(4, stdout.Split("NOTE: ").Length - 1);
    }

    /// <summary>The bytes, as the official records without anything to say have them.</summary>
    [Fact]
    public void The_values_are_those_of_official_records()
    {
        using var game = World();
        Ok(game, Make(Plain));
        string Of(string type) => string.Join(" ", Fields(New(game), $"N_{type}").Skip(1).Select(f => $"{f.Sig}:{Convert.ToHexString(f.Data)}"));
        var none = new string('0', 48);
        Assert.Equal("DESC:00 INAM:00000000 DNAM:00000000 BNAM:FFFFFFFF", Of("MESG"));
        Assert.Equal("ANAM:00000000", Of("FLST"));
        Assert.Equal("FLTV:00000000", Of("GLOB"));
        Assert.Equal("CNAM:FFFFFF00 TNAM:00000000 FNAM:00000000", Of("KYWD"));
        Assert.Equal("DESC:00 BNAM:00000000 CNAM:00000000 NNAM:0100 SNAM:00000000 TNAM:00 LRNM:03 DATA:00000000 RECF:0000000000000000", Of("COBJ"));
        Assert.Equal($"OBND:{none} ODTY:00000000 FLLD:01000000 DATA:0000000000000000", Of("MISC"));
        Assert.Equal($"OBND:{none} ODTY:00000000 LVLD:00000000 LVLM:00 LVLF:0000 FLLD:01000000", Of("LVLI"));
        var head = Record(New(game), "N_GLOB");
        Assert.Equal((0u, "N_GLOB\0"), (head.Flags, Encoding.ASCII.GetString(Fields(New(game), "N_GLOB")[0].Data)));
        var bytes = File.ReadAllBytes(New(game));
        Assert.Equal(582, BitConverter.ToUInt16(bytes, bytes.AsSpan().IndexOf("N_GLOB\0"u8) - 6 - 4));
    }

    /// <summary>The rest of the plugin stays byte for byte, and the header counts on.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void The_plugin_keeps_what_it_has(PluginStyle style)
    {
        using var game = World(style);
        var (before, next) = (CopyCommandTests.Records(Input(game)), NextId(Input(game)));
        Ok(game, Make("FLST", "KYWD"));
        var after = CopyCommandTests.Records(New(game));
        Assert.Equal(before.Select(r => Convert.ToHexString(r.Bytes)), after.Where(r => !PatchLinksTests.Edid(r)!.StartsWith("N_")).Select(r => Convert.ToHexString(r.Bytes)));
        var own = before.Max(r => Local(r.FormId) & (r.FormId >> 24 is 0 or 1 ? 0 : 0xFFFFFFFF));
        Assert.Equal([own + 1, own + 2], new[] { "N_FLST", "N_KYWD" }.Select(n => Local(Record(New(game), n).FormId)));
        var cell = before.First(r => PatchLinksTests.Edid(r) == "M_Cell").FormId;
        Assert.Equal(cell - Local(cell), Record(New(game), "N_FLST").FormId - (own + 1));
        Assert.Equal(next & 0xFF000000 | own + 3, NextId(New(game)));
        using var f = new RawFile(New(game));
        Assert.Equal(Clean.CountItems(File.ReadAllBytes(New(game)), 24 + f.U32(4)), (int)f.U32(24 + 6 + 4));
    }

    [Fact]
    public void New_groups_stand_in_their_place()
    {
        using var game = World();
        var groups = Groups(Input(game));
        Assert.Equal(["KYWD", "CELL", "WRLD", "QUST"], groups.Where(g => g is "KYWD" or "CELL" or "WRLD" or "QUST"));
        Ok(game, Make("MESG", "FLST", "GLOB", "MISC"));
        var now = Groups(New(game)).ToList();
        Assert.Equal(groups, now.Except(["MESG", "FLST", "GLOB", "MISC"]));
        Assert.True(now.IndexOf("KYWD") < now.IndexOf("GLOB") && now.IndexOf("GLOB") < now.IndexOf("MISC") && now.IndexOf("MISC") < now.IndexOf("CELL"), string.Join(" ", now));
        Assert.True(now.IndexOf("QUST") < now.IndexOf("FLST") && now.IndexOf("FLST") < now.IndexOf("MESG"), string.Join(" ", now));
    }

    static Game Light(params uint[] ids)
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b => { foreach (var id in ids) b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = $"K{id:X}" }); });
        return game;
    }

    [Fact]
    public void A_light_plugin_gives_its_last_free_ID()
    {
        using var game = Light([.. Enumerable.Range(0x800, 0x800).Where(i => i != 0x923).Select(i => (uint)i)]);
        Refused(game, "Mod.esm is a light plugin with 1 free ID, and the 2 new records need one each.", "Make the record in another plugin.", Make("GLOB", "FLST"));
        File.WriteAllBytes(Input(game), Bytes.RewriteHeader(File.ReadAllBytes(Input(game)), f => BitConverter.GetBytes(0x800).CopyTo(f.First(x => x.Type == "HEDR").Data, 8)));
        var stdout = Ok(game, Make("GLOB"));
        Assert.Contains("edit new-record 000923:Mod.esm: GLOB N_GLOB", stdout);
        Assert.Equal(0x1000u, NextId(New(game)) & 0xFFFFFF);   // above the plugin's last record, not only above the new one
        File.Move(New(game), Input(game), overwrite: true);
        Refused(game, "Mod.esm is a light plugin with no free ID, and the new record needs one.", "Make the record in another plugin.", Make("MESG"));
    }

    [Theory]
    [InlineData("GLOB=m_cell", "the EditorID m_cell is taken: Mod.esm has a record with that name.", "Give another one.")]
    [InlineData("GLOB=B_Misc", "the EditorID B_Misc is taken: Base.esm has a record with that name.", "Give another one.")]
    [InlineData("GLOB=My Mod", "My Mod isn't an EditorID: it can have the letters A to Z, digits, _ and -.", "for example --new-record \"GLOB=MyMod_Hello\".")]
    [InlineData("WEAP=M_Gun", "--new-record doesn't make a WEAP: it makes MESG, FLST, GLOB, KYWD, COBJ, MISC, LVLI and LMSW.", "--as-new --prefix <prefix> --into <your plugin> --out <new file>`, then change it with --set.")]
    [InlineData("LMSW=M_Swap", "a new LMSW needs the packed data of another one as a pattern, and neither the plugin nor a master has an LMSW.", "--add-master Starfield.esm.")]
    public void What_it_cant_make(string wish, string reason, string fix)
    {
        using var game = World();
        Refused(game, reason, fix, "--new-record", wish);
    }

    /// <summary>Where the entries stand in a form list is learned from another one.</summary>
    [Fact]
    public void The_first_entry_of_a_form_list_needs_another_list()
    {
        using var game = World();
        string[] args = ["--new-record", "FLST=N_List", "--type", "FLST", "--where", "EditorID = N_List", "--add-to", "Items=B_Misc"];
        Refused(game, "FLST N_List [", "Add a plugin that has some as a master first: --add-master Starfield.esm.", args);
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.FormLists.AddNew("M_List").Items.Add(b.Top<MiscItem>("B_Misc")));
        Assert.Contains("added, 1 in all", Ok(game, args));
    }

    /// <summary>Another type's list has the advice it had.</summary>
    [Fact]
    public void The_first_entry_of_another_list_names_the_filter()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Fill(1));
        Refused(game, "MISC N_Item [", "Leave the record out with --where, for example --where \"Keywords exists\", or add the first entry in the Creation Kit.",
            "--new-record", "MISC=N_Item", "--type", "MISC", "--where", "EditorID = N_Item", "--add-to", "Keywords=B_Keyword");
    }

    [Fact]
    public void Two_records_need_two_names()
    {
        using var game = World();
        Refused(game, "2 new records would have the EditorID M_New.", "Give each one its own.", "--new-record", "GLOB=M_New", "--new-record", "FLST=M_NEW");
    }

    [Fact]
    public void A_localized_plugin_and_a_missing_master_are_refused()
    {
        using var game = World();
        File.Delete(Path.Combine(game.Data, "Extra.esm"));
        Refused(game, "Mod.esm's master Extra.esm isn't found, so the new records can't get numbers.", "--masters-dir", Make("GLOB"));
        var bytes = File.ReadAllBytes(Input(game));
        bytes[8] |= 0x80;
        File.WriteAllBytes(Input(game), bytes);
        Refused(game, "Mod.esm is localized: its texts are in string files, which a new record's text can't go into.", "Make the record in a plugin that holds its own texts.", Make("GLOB"));
    }

    /// <summary>In the same run --set fills the record in, and then the NOTE has nothing to ask for.</summary>
    [Fact]
    public void The_same_run_fills_it_in()
    {
        using var game = World();
        var stdout = Ok(game, "--new-record", "MISC=N_Item", "--new-record", "MESG=N_Text", "--type", "MISC", "--where", "EditorID = N_Item", "--set", "Model.File=a\\b.nif", "--set", "Value=7");
        Assert.Contains("Value: 0 -> 7", stdout);
        Assert.DoesNotContain("NOTE: MISC", stdout);
        Assert.Contains("NOTE: MESG N_Text has no text", stdout);
        Assert.Contains("; 2 records made; 1 record changed; ", stdout);
        Assert.Equal(["EDID", "OBND", "ODTY", "MODL", "FLLD", "DATA"], Fields(New(game), "N_Item").Select(f => f.Sig));
    }

    /// <summary>The command of a NOTE finds the record, also when the run gives it another EditorID.</summary>
    [Fact]
    public void A_note_has_the_name_that_the_record_ends_with()
    {
        using var game = World();
        string[] args = ["--new-record", "MESG=N_Old", "--type", "MESG", "--where", "EditorID = N_Old", "--set", "EditorID=N_New"];
        Assert.Contains("NOTE: MESG N_New has no text, which only you can choose: --set Description=... with --type MESG --where \"EditorID = N_New\".", Ok(game, args));
        File.Delete(New(game));
        Assert.Contains("NOTE: MESG N_New starts with no text", Edit(game, [.. args, "--preview"]).Stdout);
    }

    /// <summary>A preview has nothing to ask for either when --set fills the field in.</summary>
    [Fact]
    public void A_preview_asks_for_nothing_that_the_command_sets()
    {
        using var game = World();
        var (_, stdout, _) = Edit(game, "--new-record", "MESG=N_Text", "--new-record", "MESG=N_Blank", "--type", "MESG", "--where", "EditorID = N_Text", "--set", "Description=Hi", "--preview");
        Assert.DoesNotContain("NOTE: MESG N_Text", stdout);
        Assert.Contains("NOTE: MESG N_Blank starts with no text", stdout);
    }

    [Fact]
    public void A_preview_gives_the_warning_about_the_new_type()
    {
        using var game = World();
        var (code, stdout, _) = Edit(game, [.. Make("GLOB"), "--set-medium", "--preview"]);
        Assert.Equal(0, code);
        Assert.Contains("WARNING: the game counts full, medium and light masters apart, so in a plugin that has Mod.esm as a master, FormIDs name other records once Mod.esm is a medium plugin", stdout);
    }

    /// <summary>The report, a preview, --json and the help all say that nobody has tried one.</summary>
    [Fact]
    public void Nobody_has_tried_one_in_the_game()
    {
        Assert.Equal("Nobody has yet tried a record that sf-mod-check made from nothing in the game: look at it in the game before you share the mod.", NewRecord.NotTried);
        using var game = World();
        Assert.Contains("NOTE: " + NewRecord.NotTried, Ok(game, Make("GLOB")));
        File.Delete(New(game));
        var (code, stdout, _) = Edit(game, [.. Make("COBJ"), "--preview"]);
        Assert.Equal(0, code);
        Assert.Contains("NOTE: COBJ N_COBJ starts with no workbench and no object that it makes", stdout);
        Assert.Contains("NOTE: " + NewRecord.NotTried, stdout);
        Assert.False(File.Exists(New(game)));
        (_, stdout, _) = Edit(game, [.. Make("GLOB"), "--json"]);
        Assert.Equal([NewRecord.NotTried], JsonDocument.Parse(stdout).RootElement.GetProperty("notes").EnumerateArray().Select(n => n.GetString()));
        Assert.Contains(NewRecord.NotTried, EditCommand.Usage);
    }

    /// <summary>The new file is kept before the work folder goes, so a folder that is in use for a moment is no fault of the run.</summary>
    [Fact]
    public void A_work_folder_that_is_in_use_is_no_error()
    {
        using var game = World();
        var find = EditProof.MasterFinder([game.Data]);
        var made = NewRecord.Make(File.ReadAllBytes(Input(game)), Input(game), [new("GLOB", "N_GLOB")], find, m => RawHeader.Read(find(m)!)!.Style, [game.Data]);
        using (File.Open(made.Path, FileMode.Open, FileAccess.Read, FileShare.Read)) made.Dispose();
        if (File.Exists(made.Path)) made.Dispose();
        Assert.False(Directory.Exists(Path.GetDirectoryName(made.Path)));
    }

    /// <summary>A new record that was written wrong isn't kept, and its file goes.</summary>
    [Theory]
    [InlineData("value", "GLOB N_GLOB [000")]
    [InlineData("group", "isn't in the new file's GLOB group")]
    [InlineData("next", "the header's next free ID isn't above those of the new records")]
    public void A_bad_write_is_not_kept(string what, string reason)
    {
        using var game = World();
        EditProof.CorruptForTest = bytes =>
        {
            var at = bytes.AsSpan().IndexOf("N_GLOB\0"u8);
            if (what == "value") bytes[at + 7 + 6]++;
            if (what == "group") "KYWD"u8.CopyTo(bytes.AsSpan(at - 6 - 24 - 24 + 8));
            if (what == "next") bytes[24 + 6 + 8]--;
            return bytes;
        };
        try
        {
            var (code, stdout, _) = Edit(game, Make("GLOB"));
            Assert.Equal(1, code);
            Assert.Contains("FAILED: ", stdout);
            Assert.True(stdout.Contains(reason), stdout);
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }
}

/// <summary>A material swap's packed data: its classes come from a swap of the user's own files.</summary>
public class NewSwapTests(PackedGame game) : IClassFixture<PackedGame>
{
    [Fact]
    public void A_swap_from_nothing_is_an_empty_one()
    {
        var output = Path.Combine(Directory.CreateTempSubdirectory("smc-newswap-").FullName, "New.esm");
        try
        {
            var (o, e) = (new StringWriter(), new StringWriter());
            var code = EditCommand.Run([Path.Combine(game.Data, "Mod.esm"), "--out", output, "--data", game.Data, "--quiet", "--new-record", "LMSW=N_Swap"], "9.9.9", "byline", o, e);
            Assert.True(code == 0, o.ToString() + e);
            var block = Record(output, "N_Swap").Subrecords().Single(s => s.Sig == "REFL").Data.ToArray();
            Assert.Equal(PackedBlock.Swap([]), block);
        }
        finally { Directory.Delete(Path.GetDirectoryName(output)!, true); }
    }

    /// <summary>The only swap to take the classes from has a keyword, which the new one doesn't get.</summary>
    [Fact]
    public void A_swap_from_nothing_takes_nothing_of_the_one_it_is_made_from()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.LayeredMaterialSwaps.AddNew("M_Swap").REFL = PackedBlock.Swap([b.Mod.Keywords.AddNew("M_Keyword").FormKey.ID]));
        Ok(game, "--new-record", "LMSW=N_Swap");
        Assert.Equal(PackedBlock.Swap([]), Record(New(game), "N_Swap").Subrecords().Single(s => s.Sig == "REFL").Data.ToArray());
    }
}
