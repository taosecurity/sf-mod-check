// `edit --unlink-injected` (0.41.0): the links to records that another plugin put into a master's range go, everything else stays, and a link that
// can't be taken out refuses the run. Made-up plugins only: no plugin of the game's Data folder has such a link.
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

public class EditUnlinkInjectedTests
{
    const string Injected = "0ABCDE:Base.esm", Outfit = "0ABCDF:Base.esm";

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
        var (code, stdout, stderr) = Edit(game, ["--unlink-injected", "Other.esm", .. args]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("RESULT: KEPT (3 proofs passed; New.esm; ", stdout);
        Assert.Equal(before, File.ReadAllBytes(Input(game)));
        return stdout;
    }

    static string Refused(Game game, string from = "Other.esm")
    {
        var (code, stdout, stderr) = Edit(game, "--unlink-injected", from);
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: REFUSED (", stdout);
        Assert.False(File.Exists(New(game)));
        return stdout + stderr;
    }

    /// <summary>Other.esm puts a keyword and an outfit into Base.esm's range. Mod.esm doesn't have it as a master.</summary>
    static Game Mod(Action<Builder> build, Action<Builder>? other = null, PluginStyle style = PluginStyle.Full, params (string, string, Func<uint, byte[]>)[] bytes)
    {
        var game = new Game();
        game.Mod("Other.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            b.Top<Keyword>("B_Keyword");   // an override, which is no injected record
            b.Mod.Keywords.Add(new Keyword(FormKey.Factory(Injected), StarfieldRelease.Starfield) { EditorID = "O_Injected" });
            b.Mod.Outfits.Add(new Outfit(FormKey.Factory(Outfit), StarfieldRelease.Starfield) { EditorID = "O_Outfit" });
            other?.Invoke(b);
        });
        game.Mod("Mod.esm", style, b => { b.Fill(4); build(b); }, null, bytes);
        return game;
    }

    static FormList List(Builder b, string edid, params string[] items)
    {
        var list = b.Mod.FormLists.AddNew(edid);
        foreach (var i in items) list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory(i)));
        return list;
    }

    static byte[]? Field(string path, string record, string sig) => Record(path, record).Subrecords().Where(s => s.Sig == sig).Select(s => s.Data).SingleOrDefault();
    static uint[] All(string path, string record, string sig) => [.. Record(path, record).Subrecords().Where(s => s.Sig == sig).Select(s => BitConverter.ToUInt32(s.Data))];

    static void Three(Builder b)
    {
        b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("000800:Mod.esm"), Keyword(Injected), Keyword("000801:Base.esm")];
        List(b, "M_List", "000801:Mod.esm", Injected, Outfit);
        b.Mod.Npcs.AddNew("M_Man").DefaultOutfit.SetTo(FormKey.Factory(Outfit));
        b.Mod.MiscItems.AddNew("M_Shield").Keywords = [Keyword("000800:Mod.esm")];
    }

    [Theory]
    [InlineData(PluginStyle.Full, "Other.esm")]
    [InlineData(PluginStyle.Medium, "Other.esm")]
    [InlineData(PluginStyle.Light, "other.ESM")]
    public void Links_to_injected_records_go(PluginStyle style, string from)
    {
        using var game = Mod(Three, null, style);
        var (code, stdout, stderr) = Edit(game, "--unlink-injected", from);
        Assert.True(code == 0, stdout + stderr);
        var (was, now) = (Input(game), New(game));
        var own = Record(was, "Mod_K0").FormId;
        Assert.Equal([.. CopyCommandTests.Id(own), .. CopyCommandTests.Id(0x801)], Field(now, "M_Sword", "KWDA"));
        Assert.Equal(CopyCommandTests.Id(2), Field(now, "M_Sword", "KSIZ"));
        Assert.Equal([own + 1], All(now, "M_List", "LNAM"));
        Assert.NotNull(Field(was, "M_Man", "DOFT"));
        Assert.Null(Field(now, "M_Man", "DOFT"));
        Assert.Equal(["M_List", "M_Man", "M_Sword"], Records(was).Zip(Records(now)).Where(p => !p.First.Bytes.AsSpan().SequenceEqual(p.Second.Bytes)).Select(p => PatchLinksTests.Edid(p.First)).Order(StringComparer.Ordinal));
        Assert.Contains($"4 links to 2 records of {from} taken out of 3 records. To keep those records as before in {from}, which then has to load after Mod.esm: `sf-mod-check copy Mod.esm --into {from} --out <new plugin> --record ", stdout);
        Assert.Contains("with this plugin as it was and not the new one", stdout);
        Assert.Contains("M_Man", stdout);
        Assert.Contains("KYWD O_Injected [0ABCDE:Base.esm]", stdout);
        Assert.Contains("3 records changed", stdout);
        Assert.DoesNotContain("redirected", stdout);
    }

    /// <summary>What the report says to run keeps the record, with its links, in the other plugin.</summary>
    [Fact]
    public void The_copy_command_keeps_the_records_in_the_other_plugin()
    {
        using var game = Mod(Three);
        var stdout = Ok(game);
        var records = System.Text.RegularExpressions.Regex.Matches(stdout.Split('\n').Single(l => l.Contains("sf-mod-check copy")), @"--record (\w{6}:Mod\.esm)").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(3, records.Count);
        var kept = Path.Combine(game.Dir, "Kept.esm");
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = CopyCommand.Run([Input(game), "--data", game.Data, "--into", Path.Combine(game.Data, "Other.esm"), "--out", kept, "--quiet", .. records.SelectMany(r => new[] { "--record", r })], "9.9.9", "byline", o, e);
        Assert.True(code == 0, o.ToString() + e);
        Assert.Equal(3, All(kept, "M_List", "LNAM").Length);
        Assert.NotNull(Field(kept, "M_Man", "DOFT"));
        Assert.Contains(RawPlugin.Read(kept).Header.Subrecords(), s => s.Sig == "MAST" && System.Text.Encoding.ASCII.GetString(s.Data).TrimEnd('\0') == "Mod.esm");
    }

    /// <summary>A record of which the other plugin holds its own version needs no copy.</summary>
    [Fact]
    public void A_record_the_other_plugin_holds_isnt_copied()
    {
        static void Sword(Builder b) => b.Top<MiscItem>("B_Misc").Keywords = [Keyword("000801:Base.esm"), Keyword(Injected)];
        using var game = Mod(Sword, Sword);
        var stdout = Ok(game);
        Assert.Contains("Other.esm holds its own version of that record, so nothing has to be copied", stdout);
        Assert.DoesNotContain("sf-mod-check copy", stdout);
        Assert.Equal(CopyCommandTests.Id(0x801), Field(New(game), "B_Misc", "KWDA"));
    }

    /// <summary>Seen with the official SFBGS050.esm: copy refuses a localized plugin, so the report doesn't name a command for it.</summary>
    [Fact]
    public void A_localized_plugin_gets_no_copy_command()
    {
        using var game = Mod(Three);
        var other = Path.Combine(game.Data, "Other.esm");
        var bytes = File.ReadAllBytes(other);
        bytes[8] |= 0x80;
        File.WriteAllBytes(other, bytes);
        var stdout = Ok(game);
        Assert.Contains("taken out of 3 records. Other.esm is localized, so `sf-mod-check copy` can't put those records as before into it", stdout);
        Assert.DoesNotContain("--into", stdout);
    }

    /// <summary>A form list's AddToList is a link of its own (ANAM), and no entry of the list. A list without one has 0 there, as every list of Starfield.esm does.</summary>
    [Fact]
    public void A_form_lists_AddToList_goes_and_its_entries_stay()
    {
        using var game = Mod(b => List(b, "M_List", "000801:Mod.esm", "000802:Mod.esm").AddToList.SetTo(FormKey.Factory("0ABCD2:Base.esm")),
            b => b.Mod.FormLists.Add(new FormList(FormKey.Factory("0ABCD2:Base.esm"), StarfieldRelease.Starfield) { EditorID = "O_List" }));
        Assert.Contains("FLST M_List [000804:Mod.esm]: AddToList: the link to FLST O_List [0ABCD2:Base.esm] taken out", Ok(game));
        Assert.Equal(CopyCommandTests.Id(0x0ABCD2), Field(Input(game), "M_List", "ANAM"));
        Assert.Equal(new byte[4], Field(New(game), "M_List", "ANAM"));
        Assert.Equal(All(Input(game), "M_List", "LNAM"), All(New(game), "M_List", "LNAM"));
        Assert.Equal(2, All(New(game), "M_List", "LNAM").Length);
    }

    /// <summary>A light's lens is stored in LNAM, the field of a form list's entries. What a form list keeps in INAM (the place of an entry) means nothing
    /// there and stays as it is.</summary>
    [Fact]
    public void A_single_link_stored_like_a_lists_entry_goes()
    {
        using var game = Mod(b => b.Mod.Lights.AddNew("M_Light").Lens.SetTo(FormKey.Factory("0ABCD3:Base.esm")),
            b => b.Mod.LensFlares.Add(new LensFlare(FormKey.Factory("0ABCD3:Base.esm"), StarfieldRelease.Starfield) { EditorID = "O_Lens" }),
            PluginStyle.Full, ("M_Light", "INAM", _ => CopyCommandTests.Id(7)));
        Ok(game);
        Assert.NotNull(Field(Input(game), "M_Light", "LNAM"));
        Assert.Null(Field(New(game), "M_Light", "LNAM"));
        Assert.Equal(CopyCommandTests.Id(7), Field(New(game), "M_Light", "INAM"));
    }

    /// <summary>More than 20 records go in a file for copy, and the ones that the other plugin holds are counted apart.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(21)]
    public void Many_records_go_in_a_file_for_copy(int items)
    {
        using var game = Mod(b =>
        {
            for (int i = 0; i < items; i++) b.Mod.MiscItems.AddNew($"M_Item{i}").Keywords = [Keyword(Injected)];
            b.Top<MiscItem>("B_Misc").Keywords = [Keyword(Injected)];
        }, b => b.Top<MiscItem>("B_Misc"));
        var stdout = Ok(game);
        Assert.Contains($"{items + 1} links to 1 record of Other.esm taken out of {items + 1} records. ", stdout);
        Assert.Contains(". Other.esm holds its own version of 1 more", stdout);
        Assert.Equal(items == 21, stdout.Contains(" --out <new plugin> --records-from <file>`, with this plugin as it was and not the new one. --json names the records for the file."));
        Assert.Equal(items == 20, stdout.Contains("--record 000804:Mod.esm --record 000805:Mod.esm"));
    }

    [Fact]
    public void Every_text_that_lists_the_options_names_it()
    {
        Assert.Contains("[--unlink-injected <plugin>] [--remove <record>]...", EditCommand.Usage);
        Assert.Contains("\n  --unlink-injected\n", EditCommand.Usage);
        Assert.Contains("The old record can be one that doesn't exist, named by its FormKey", EditCommand.Usage);
        var help = EditCommand.Spec.Help;
        Assert.Contains("takes out links to records that another plugin put into a master's range", help);
        Assert.Contains("--redirect, --unlink-injected, --set", help);
        Assert.Contains("The old record can be the FormKey of one that doesn't exist", EditCommand.Spec.Options.Single(o => o.Name == "--redirect").Help);
        using var game = Mod(Three);
        var none = Assert.Throws<EditRefusedException>(() => PluginEdit.Apply(File.ReadAllBytes(Input(game)), "Mod.esm", _ => null, new EditPlan()));
        Assert.Contains("--redirect, --unlink-injected, --set", none.Fix);
        var log = Path.Combine(game.Dir, "log.txt");
        Ok(game, "--log", log);
        Assert.Contains("; unlink-injected Other.esm", File.ReadAllLines(log).Single(l => l.Contains("edits asked for")));
    }

    [Theory]
    [InlineData("--set-light", PluginStyle.Light)]
    [InlineData("--set-medium", PluginStyle.Medium)]
    public void The_type_can_be_set_in_the_same_run(string option, PluginStyle style)
    {
        using var game = Mod(Three);
        Ok(game, option);
        Assert.Equal(style.ToString(), RawHeader.Read(New(game))!.Style.ToString());
    }

    [Fact]
    public void Json_names_each_link()
    {
        using var game = Mod(Three);
        var (code, stdout, stderr) = Edit(game, "--unlink-injected", "Other.esm", "--json");
        Assert.True(code == 0, stdout + stderr);
        var edits = JsonDocument.Parse(stdout).RootElement.GetProperty("edits").EnumerateArray().ToList();
        Assert.Equal(5, edits.Count);
        Assert.All(edits, x => Assert.Equal("unlink-injected", x.GetProperty("edit").GetString()));
        Assert.Contains(edits, x => x.TryGetProperty("field", out var f) && f.GetString() == "DefaultOutfit" && x.GetProperty("type").GetString() == "NPC_");
    }

    // ---- what is refused

    [Theory]
    [InlineData("Mod.esm", "--unlink-injected Mod.esm is the plugin itself.")]
    [InlineData("Base.esm", "Base.esm is a master of Mod.esm, so Mod.esm can link to every record in it.")]
    [InlineData("Nothing.esm", "--unlink-injected Nothing.esm isn't found.")]
    [InlineData("..\\Other.esm", "isn't a plugin's file name.")]
    [InlineData("Other", "isn't a plugin's file name.")]
    [InlineData("Plain.esm", "Plain.esm put no record into the range of Mod.esm or of one of its masters.")]
    [InlineData("Text.esm", "--unlink-injected Text.esm isn't a plugin.")]
    public void The_other_plugin_must_be_one_that_injects(string from, string why)
    {
        using var game = Mod(Three);
        game.Mod("Plain.esm", PluginStyle.Full, b => b.Fill(2));
        File.WriteAllText(Path.Combine(game.Data, "Text.esm"), "no plugin at all, only some words in a file");
        Assert.Contains(why, Refused(game, from));
    }

    [Fact]
    public void A_plugin_without_such_a_link_is_refused()
    {
        using var game = Mod(b => b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("000801:Base.esm")]);
        Assert.Contains("nothing in Mod.esm links to a record that Other.esm put into the range of one of its masters.", Refused(game));
    }

    /// <summary>One link that can't be taken out keeps the others in too, or the new file would still have a broken one.</summary>
    [Fact]
    public void A_link_that_cant_be_taken_out_refuses_the_run()
    {
        using var game = Mod(b =>
        {
            Three(b);
            b.Mod.Quests.AddNew("M_Quest").VirtualMachineAdapter = new QuestAdapter
            {
                Scripts = { new ScriptEntry { Name = "Test:Holder", Properties = [new ScriptObjectProperty { Name = "P", Object = new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory(Injected)) }] } },
            };
        });
        var said = Refused(game);
        Assert.Contains("Mod.esm links to records that Other.esm put into the range of one of its masters in 1 place where edit can't take a link out: QUST M_Quest [", said);
        Assert.Contains("Point the link at another record with --redirect first, or change it in the Creation Kit, and then run edit with --unlink-injected on the new Mod.esm.", said);
    }

    /// <summary>Where a link stands that isn't a list's entry or an optional field of the record: each is named.</summary>
    [Theory]
    [InlineData("script", "MISC M_It [000804:Mod.esm] (")]
    [InlineData("cell", "CELL M_Cell [")]
    [InlineData("race", "NPC_ M_It [000804:Mod.esm] (NPC_.Race)")]
    [InlineData("two fields", "NPC_ M_It [000804:Mod.esm] (NPC_.DefaultOutfit, NPC_.SpaceOutfit)")]
    [InlineData("text", "PERK M_It [000804:Mod.esm] (ATAV)")]
    [InlineData("component", "MISC M_It [000804:Mod.esm] (KeywordFormComponent.Keywords)")]
    [InlineData("five", "in 5 places where edit can't take a link out: NPC_ M_It0 [000804:Mod.esm] (NPC_.Race); NPC_ M_It1 [000805:Mod.esm] (NPC_.Race); NPC_ M_It2 [000806:Mod.esm] (NPC_.Race); and 2 more (--log names them all).")]
    public void Each_other_place_is_named(string what, string shown)
    {
        using var game = Mod(b =>
        {
            void Raced(string edid) => b.Mod.Npcs.AddNew(edid).Race.SetTo(FormKey.Factory("0ABCD0:Base.esm"));
            switch (what)
            {
                case "script":
                    var misc = b.Mod.MiscItems.AddNew("M_It");
                    misc.Keywords = [Keyword(Injected)];
                    misc.VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { new ScriptEntry { Name = "Test:Holder", Properties = [new ScriptObjectProperty { Name = "P", Object = new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory(Injected)) }] } } };
                    break;
                case "cell":
                    var cell = new Cell(b.Mod) { EditorID = "M_Cell", Flags = Cell.Flag.IsInteriorCell };
                    cell.ImageSpace.SetTo(FormKey.Factory("0ABCD4:Base.esm"));
                    b.Mod.Cells.Add(new CellBlock { BlockNumber = 1, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
                    break;
                case "race": Raced("M_It"); break;
                case "component":
                    b.Mod.MiscItems.AddNew("M_It").Components.Add(new KeywordFormComponent { Keywords = [Keyword(Injected)] });
                    break;
                case "two fields":
                    var npc = b.Mod.Npcs.AddNew("M_It");
                    npc.DefaultOutfit.SetTo(FormKey.Factory(Outfit));
                    npc.SpaceOutfit.SetTo(FormKey.Factory(Outfit));
                    break;
                case "text":
                    b.Mod.Perks.AddNew("M_It").Ranks.Add(new PerkRank { Activities = new ExtendedList<Activity> { new Activity { ATAN = "Actor Value", Configuration = $"{{\"Stream\":[\"{0x0ABCDE}\"]}}" } } });
                    break;
                default: for (int i = 0; i < 5; i++) Raced($"M_It{i}"); break;
            }
        }, b =>
        {
            b.Mod.Races.Add(new Race(FormKey.Factory("0ABCD0:Base.esm"), StarfieldRelease.Starfield) { EditorID = "O_Race" });
            b.Mod.ImageSpaces.Add(new ImageSpace(FormKey.Factory("0ABCD4:Base.esm"), StarfieldRelease.Starfield) { EditorID = "O_Space" });
        });
        Assert.Contains(shown, Refused(game));
    }

    /// <summary>A link that Mutagen doesn't list (a legendary item's keyword) would stay in the new file without a word.</summary>
    [Fact]
    public void A_link_mutagen_doesnt_list_refuses_the_run()
    {
        using var game = Mod(Three, null, PluginStyle.Full, ("M_Shield", "DSDL", _ => CopyCommandTests.Id(0x0ABCDE)));
        Assert.Contains("in 1 place where edit can't take a link out: MISC M_Shield [000807:Mod.esm] (DSDL).", Refused(game));
    }

    /// <summary>What isn't an injected record: an ID below 000800 (the game's own), a deleted record, and one that this plugin holds itself.</summary>
    [Theory]
    [InlineData("000123:Base.esm", false, false)]
    [InlineData("0ABCD5:Base.esm", true, false)]
    [InlineData("0ABCD5:Base.esm", false, true)]
    public void Some_records_dont_count_as_injected(string key, bool deleted, bool own)
    {
        Keyword Made() => new(FormKey.Factory(key), StarfieldRelease.Starfield) { EditorID = "O_Other", IsDeleted = deleted };
        using var game = Mod(b =>
        {
            b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword(key)];
            if (own) b.Mod.Keywords.Add(Made());
        }, b => b.Mod.Keywords.Add(Made()));
        Assert.Contains("nothing in Mod.esm links to a record that Other.esm put into the range of one of its masters.", Refused(game));
    }

    /// <summary>A keyword list with a wrong count can't be changed. The advice is this option's, which has no --where.</summary>
    [Fact]
    public void A_list_with_a_wrong_count_refuses_the_run()
    {
        using var game = Mod(b => b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword(Injected), Keyword("000801:Base.esm")], null, PluginStyle.Full, ("M_Sword", "KSIZ", _ => CopyCommandTests.Id(3)));
        var said = Refused(game);
        Assert.Contains("its count (KSIZ) doesn't fit", said);
        Assert.Contains("Point the link at another record with --redirect first", said);
        Assert.DoesNotContain("--where", said);
    }

    /// <summary>Without a master of one of the two plugins its numbers can't be read.</summary>
    [Theory]
    [InlineData(true, "its links can't be read in full")]
    [InlineData(false, "its records can't be named")]
    public void A_missing_master_refuses_the_run(bool own, string why)
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Other.esm", PluginStyle.Full, b => b.Mod.Keywords.Add(new Keyword(FormKey.Factory(Injected), StarfieldRelease.Starfield) { EditorID = "O_Injected" }), own ? null : ["Extra.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword(Injected)], own ? ["Extra.esm"] : null);
        File.Delete(Path.Combine(game.Data, "Extra.esm"));
        Assert.Contains(why, Refused(game));
    }

    /// <summary>A number in bytes nobody reads may be such a link.</summary>
    [Fact]
    public void A_number_that_may_be_a_link_refuses_the_run()
    {
        using var game = Mod(Three, null, PluginStyle.Full, ("M_Shield", "REFL", _ => [.. Game.Refl(8, 0), .. CopyCommandTests.Id(0x0ABCDE)]));
        Assert.Contains("MISC M_Shield [", Refused(game));
    }

    /// <summary>Every official armor names a race, so that field isn't taken out.</summary>
    [Fact]
    public void A_field_that_the_type_always_has_stays()
    {
        using var game = Mod(b => b.Mod.Armors.AddNew("M_Suit").Race.SetTo(FormKey.Factory("0ABCD0:Base.esm")),
            b => b.Mod.Races.Add(new Race(FormKey.Factory("0ABCD0:Base.esm"), StarfieldRelease.Starfield) { EditorID = "O_Race" }));
        Assert.Contains("every official record of its type has it", Refused(game));
    }

    /// <summary>Without the field the record would lose the master's link too.</summary>
    [Fact]
    public void A_field_that_the_masters_version_has_stays()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => { var o = b.Mod.Outfits.AddNew("E_Outfit"); b.Mod.Npcs.AddNew("E_Man").DefaultOutfit.SetTo(o); });
        game.Mod("Other.esm", PluginStyle.Full, b => b.Mod.Outfits.Add(new Outfit(FormKey.Factory(Outfit), StarfieldRelease.Starfield) { EditorID = "O_Outfit" }));
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            b.Mod.Npcs.Add(new Npc(FormKey.Factory("000801:Extra.esm"), StarfieldRelease.Starfield) { EditorID = "E_Man" });
            b.Mod.Npcs.Single().DefaultOutfit.SetTo(FormKey.Factory(Outfit));
        }, ["Extra.esm"]);
        Assert.Contains("(DOFT: the record has that field in Extra.esm, and would lose it)", Refused(game));
    }

    /// <summary>The same for the last entry of a list; a list that keeps an entry is fine.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_last_entry_of_a_list_that_the_masters_version_has_stays(bool last)
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.MiscItems.AddNew("E_Rock").Keywords = [Keyword("000800:Extra.esm")]; });
        game.Mod("Other.esm", PluginStyle.Full, b => b.Mod.Keywords.Add(new Keyword(FormKey.Factory(Injected), StarfieldRelease.Starfield) { EditorID = "O_Injected" }));
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            b.Mod.MiscItems.Add(new MiscItem(FormKey.Factory("000801:Extra.esm"), StarfieldRelease.Starfield) { EditorID = "E_Rock", Keywords = last ? [Keyword(Injected)] : [Keyword(Injected), Keyword("000800:Extra.esm")] });
        }, ["Extra.esm"]);
        if (last) Assert.Contains("KWDA: the record has that field in Extra.esm, and would lose it)", Refused(game));
        else Ok(game);
    }

    [Theory]
    [InlineData("--redirect", "Mod_K0=Mod_K1")]
    [InlineData("--remove", "Mod_K0")]
    [InlineData("--fix-lists")]
    [InlineData("--unlink-injected", "Base.esm")]
    [InlineData("--type", "MISC", "--remove-from", "Keywords=Mod_K0")]
    public void It_goes_with_no_other_change_of_links(params string[] other)
    {
        using var game = Mod(Three);
        var (code, stdout, stderr) = Edit(game, ["--unlink-injected", "Other.esm", .. other]);
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT EDIT (bad arguments", stdout);
        Assert.Contains("--unlink-injected", stderr);
        Assert.False(File.Exists(New(game)));
    }

    // ---- the proofs

    /// <summary>The second reader finds a link to an injected record in any record, also one the plan didn't have.</summary>
    [Fact]
    public void The_second_reader_finds_a_link_the_plan_missed()
    {
        using var game = Mod(b =>
        {
            b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword(Injected)];
            b.Mod.MiscItems.AddNew("M_Shield").Keywords = [Keyword("000801:Base.esm")];
        });
        Ok(game);
        var input = File.ReadAllBytes(Input(game));
        var (_, masters, headerSize, records) = PluginEdit.Layout(input);
        Func<string, string?> find = m => Path.Combine(game.Data, m);
        var plan = InjectedLinks.Plan(input, 24 + (int)headerSize, masters, records, game.Map(Input(game), "Mod.esm"), "Other.esm", Input(game), find, m => RawHeader.Read(find(m)!)!.Style, [game.Data]);
        Assert.Null(plan.Problem(New(game), []));
        var other = File.ReadAllBytes(New(game));
        other[other.AsSpan().IndexOf("M_Sword"u8)] = (byte)'X';   // a changed record that isn't as planned
        File.WriteAllBytes(Path.Combine(game.Dir, "Other.esm"), other);
        Assert.NotNull(plan.Problem(Path.Combine(game.Dir, "Other.esm"), []));
        var bytes = File.ReadAllBytes(New(game));
        CopyCommandTests.Id(0x0ABCDE).CopyTo(bytes, bytes.AsSpan().LastIndexOf(CopyCommandTests.Id(0x801)));
        File.WriteAllBytes(New(game), bytes);
        Assert.Contains("M_Shield still links to KYWD O_Injected [0ABCDE:Base.esm]", plan.Problem(New(game), []));
    }

    /// <summary>A new file with another change isn't kept.</summary>
    [Fact]
    public void The_diff_proof_catches_another_change()
    {
        using var game = Mod(Three);
        EditProof.CorruptForTest = bytes =>
        {
            int shield = bytes.AsSpan().IndexOf("M_Shield"u8);
            CopyCommandTests.Id(0x01000801).CopyTo(bytes, shield + bytes.AsSpan(shield).IndexOf(CopyCommandTests.Id(0x01000800)));
            return bytes;
        };
        try
        {
            var (code, stdout, _) = Edit(game, "--unlink-injected", "Other.esm");
            Assert.True(code == 1, stdout);
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }
}
