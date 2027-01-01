// `edit --redirect` (0.37.0): links go from one record to another of the same type, everything else stays, and what
// stays although it names the old record is named in a WARNING. Made-up plugins only (EditFormIdsTests.Mod and Mod below).
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class EditRedirectTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");

    static (int Code, string Stdout, string Stderr) Edit(Game game, params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = EditCommand.Run([Input(game), "--out", New(game), "--data", game.Data, "--quiet", .. args], "9.9.9", "byline", o, e);
        return (code, o.ToString(), e.ToString());
    }

    static (int Code, string Stdout, string Stderr) Redirect(Game game, params string[] pairs) => Edit(game, [.. pairs.SelectMany(p => new[] { "--redirect", p })]);

    static string Ok(Game game, params string[] args)
    {
        var before = File.ReadAllBytes(Input(game));
        var (code, stdout, stderr) = Edit(game, args);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("RESULT: KEPT (3 proofs passed; New.esm; ", stdout);
        Assert.Equal(before, File.ReadAllBytes(Input(game)));
        return stdout;
    }

    static Game Mod(Action<Builder> build, params (string, string, Func<uint, byte[]>)[] bytes)
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); build(b); }, null, bytes);
        return game;
    }

    static uint[] Numbers(byte[] data) => Enumerable.Range(0, data.Length / 4).Select(i => BitConverter.ToUInt32(data, i * 4)).ToArray();
    static uint[] Field(string path, string record, string sig) => Numbers(Record(path, record).Subrecords().Single(s => s.Sig == sig).Data);
    static uint Id(string path, string record) => Record(path, record).FormId;

    /// <summary>The records that differ between the input and the new file. Both have the same ones, in the same order, of the same size.</summary>
    static string[] Changed(Game game)
    {
        var (before, after) = (Records(Input(game)), Records(New(game)));
        Assert.Equal(before.Select(r => (r.Type, r.FormId, r.Bytes.Length)), after.Select(r => (r.Type, r.FormId, r.Bytes.Length)));
        Assert.Equal(RawPlugin.Read(Input(game)).Header.Bytes, RawPlugin.Read(New(game)).Header.Bytes);
        return [.. before.Zip(after).Where(p => !p.First.Bytes.AsSpan().SequenceEqual(p.Second.Bytes)).Select(p => PatchLinksTests.Edid(p.First)).Order(StringComparer.Ordinal)];
    }

    static void Script(Quest quest, params string[] targets) => quest.VirtualMachineAdapter = new QuestAdapter
    {
        Scripts = { new ScriptEntry { Name = "Test:Holder", Properties = [.. targets.Select((t, i) => new ScriptObjectProperty { Name = $"P{i}", Object = new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory(t)) })] } },
    };

    /// <summary>Links follow: in a list, in a script's struct and in a condition, and also those Mutagen doesn't list, a link in bytes and a snap link. A
    /// perk's text stays, with a WARNING.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, "K4=K2")]
    [InlineData(PluginStyle.Medium, "K4=K2")]
    [InlineData(PluginStyle.Light, "K4=K2")]
    [InlineData(PluginStyle.Light, "000804:Mod.esm=eid:K2")]
    [InlineData(PluginStyle.Full, " 01000804 = 000802:mod.esm ")]
    public void Links_go_to_the_new_record(PluginStyle style, string pair)
    {
        using var game = EditFormIdsTests.Mod(style, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        Assert.Equal(["K1", "K4", "K4", "K4", "K4", "K4", "K4"], EditFormIdsTests.Links(Input(game)));
        var stdout = Ok(game, "--redirect", pair);
        Assert.Equal(["K1", "K2", "K2", "K2", "K2", "K4", "K2"], EditFormIdsTests.Links(New(game)));
        Assert.Equal(["B_Misc", "B_Recipe", "B_Ref", "M_Scripted"], Changed(game));
        Assert.Equal(Id(New(game), "K2"), Field(New(game), "B_Misc", "KWDA")[2]);   // in the plugin's own form
        Assert.Contains("edit redirect 000804:Mod.esm: KYWD K4 [000804:Mod.esm] -> KYWD K2 [000802:Mod.esm]: 5 links in 4 records changed. Only this plugin's records are changed: ", stdout);
        Assert.Contains("redirected MISC B_Misc [000800:Base.esm] (KWDA, 1 link)", stdout);
        Assert.Contains("redirected MISC B_Misc [000800:Base.esm] (DSDL, 1 link)", stdout);
        Assert.Contains("5 links in 4 records redirected; 1 warning about links that stay; ", stdout);
        Assert.Matches(@"(?m)^WARNING: PERK M_Perk \[000901:Mod\.esm\] still holds KYWD K4 \[000804:Mod\.esm\] \(ATAV\): this is text that names the record", stdout);
    }

    /// <summary>Either record can be a master's that the plugin doesn't hold, named by its FormKey or its EditorID.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, 0x01000801u)]
    [InlineData(PluginStyle.Medium, 0xFD000801u)]
    [InlineData(PluginStyle.Light, 0xFE000801u)]
    public void Records_of_masters_can_be_named(PluginStyle style, uint number)
    {
        using var game = new Game();
        game.Mod("Extra.esm", style, b => b.Fill(4));
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("000801:Base.esm"), Keyword("000800:Mod.esm"), Keyword("000802:Extra.esm")];
        }, ["Extra.esm"]);
        uint own = Id(Input(game), "Mod_K0"), other = Field(Input(game), "M_Sword", "KWDA")[2];
        foreach (var (pair, links) in new (string, uint[])[]
                 {
                     ("B_Keyword=Extra_K1", [number, own, other]), ("000801:Base.esm=000801:Extra.esm", [number, own, other]), ("Mod_K0=B_Keyword", [0x801, 0x801, other]),
                     ("Extra_K2=Mod_K0", [0x801, own, own]),
                 })
        {
            Ok(game, "--redirect", pair);
            Assert.Equal(links, Field(New(game), "M_Sword", "KWDA"));
            Assert.Equal(["M_Sword"], Changed(game));
            File.Delete(New(game));
        }
    }

    [Fact]
    public void Several_redirects_go_in_one_run()
    {
        using var game = Mod(b =>
        {
            b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("000800:Mod.esm"), Keyword("000801:Mod.esm"), Keyword("000800:Mod.esm")];
            b.Mod.MiscItems.AddNew("M_Shield").Keywords = [Keyword("000801:Mod.esm")];
        });
        var stdout = Ok(game, "--redirect", "Mod_K0=Mod_K2", "--redirect", "Mod_K1=Mod_K3");
        Assert.Equal([0x01000802u, 0x01000803u, 0x01000802u], Field(New(game), "M_Sword", "KWDA"));
        Assert.Equal([0x01000803u], Field(New(game), "M_Shield", "KWDA"));
        Assert.Contains("redirected MISC M_Sword [000804:Mod.esm] (KWDA, 2 links)", stdout);
        Assert.Contains("RESULT: KEPT (3 proofs passed; New.esm; 4 links in 2 records redirected; ", stdout);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(stdout, "Only this plugin's records are changed"));
    }

    /// <summary>A quest keeps its topics, scenes and branches, which name it because they stand in its group, and its own script's link to itself.</summary>
    [Fact]
    public void What_belongs_to_the_old_record_stays()
    {
        using var game = Mod(b =>
        {
            var old = b.Mod.Quests.AddNew("M_Old");   // 000804
            Script(old, "000804:Mod.esm");
            b.Mod.Quests.AddNew("M_New");
            old.DialogTopics.Add(new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = old.ToLink<IQuestGetter>() });
            old.Scenes.Add(new Scene(b.Mod) { EditorID = "M_Scene", Quest = old.ToNullableLink<IQuestGetter>() });
            Script(b.Mod.Quests.AddNew("M_User"), "000804:Mod.esm", "000800:Mod.esm");
        });
        var stdout = Ok(game, "--redirect", "M_Old=M_New");
        Assert.Equal(["M_User"], Changed(game));
        Assert.Contains("1 link in 1 record changed; 3 links stay in QUST M_Old itself or in what belongs to it", stdout);
        Assert.DoesNotContain("WARNING", stdout);
    }

    /// <summary>A list that holds the old one can be the new one: its own entry stays, or it would hold itself.</summary>
    [Fact]
    public void The_new_record_doesnt_come_to_link_to_itself()
    {
        using var game = Mod(b =>
        {
            FormList List(string edid, params FormList[] items)
            {
                var list = b.Mod.FormLists.AddNew(edid);
                foreach (var i in items) list.Items.Add(i.ToLink<IStarfieldMajorRecordGetter>());
                return list;
            }
            var old = List("M_Old");
            List("M_New", old);
            List("M_User", old);
        });
        var stdout = Ok(game, "--redirect", "M_Old=M_New");
        Assert.Equal(["M_User"], Changed(game));
        Assert.Equal([Id(New(game), "M_New")], Field(New(game), "M_User", "LNAM"));
        Assert.Matches(@"(?m)^WARNING: FLST M_New \[\w{6}:Mod\.esm\] still holds FLST M_Old \[\w{6}:Mod\.esm\] \(LNAM\): this is the new record itself, and it would link to itself", stdout);
        Assert.Contains("; 1 warning about links that stay; ", stdout);
    }

    /// <summary>A record in which edit can't tell for sure where the link is stays as it is, the sure links in it too.</summary>
    [Fact]
    public void A_record_with_an_unsure_place_stays_whole()
    {
        using var game = Mod(b =>
        {
            b.Mod.Containers.AddNew("M_Box").Keywords = [Keyword("000801:Mod.esm")];
            b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("000801:Mod.esm")];
        }, ("M_Box", "OBTS", own => [1, .. CopyCommandTests.Id(own | 0x801), 7, 7]));
        var stdout = Ok(game, "--redirect", "Mod_K1=Mod_K2");
        Assert.Equal(["M_Sword"], Changed(game));
        Assert.Matches(@"(?m)^WARNING: CONT M_Box .*\(OBTS\): edit can't tell which of its bytes are the link", stdout);
        Assert.Matches(@"(?m)^WARNING: CONT M_Box .*\(KWDA\): edit can't tell", stdout);
        Assert.Contains("; 2 warnings about links that stay; ", stdout);
    }

    /// <summary>A number in bytes nobody reads gives a warning, and one Mutagen reads as data gives none.</summary>
    [Fact]
    public void A_number_in_bytes_nobody_reads_is_warned_about()
    {
        using var game = Mod(b =>
        {
            b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("000801:Mod.esm")];
            b.Mod.MiscItems.AddNew("M_Shield").Value = 0x01000801;
        }, ("M_Sword", "REFL", own => [.. Game.Refl(8, 0), .. CopyCommandTests.Id(own | 0x801)]));
        var stdout = Ok(game, "--redirect", "Mod_K1=Mod_K2");
        Assert.Equal(["M_Sword"], Changed(game));
        Assert.Single(stdout.Split('\n'), l => l.StartsWith("WARNING", StringComparison.Ordinal));
        Assert.Matches(@"(?m)^WARNING: MISC M_Sword .* \(REFL at byte \d+\): it may be a link, in bytes sf-mod-check can't read", stdout);
    }

    /// <summary>An AVMD record names another by its EditorID, which no redirect changes.</summary>
    [Fact]
    public void A_link_by_name_is_warned_about()
    {
        using var game = Mod(b =>
        {
            b.Mod.ActorValueModulations.AddNew("M_Colors");
            b.Mod.ActorValueModulations.AddNew("M_New");
            b.Mod.ActorValueModulations.AddNew("M_Other").Entries = [new ActorValueModulationEntry { Name = "Main", Value = "m_colors" }];
            Script(b.Mod.Quests.AddNew("M_User"), "000804:Mod.esm");
        });
        var stdout = Ok(game, "--redirect", "M_Colors=M_New");
        Assert.Equal(["M_User"], Changed(game));
        Assert.Matches(@"(?m)^WARNING: AVMD M_Other .*\(VNAM\): this names the record by its EditorID", stdout);
    }

    /// <summary>Navmeshes name the cell they were made in.</summary>
    [Fact]
    public void Navmesh_data_stays()
    {
        using var game = Mod(b =>
        {
            var mesh = b.Navm();   // its parent is B_Cell
            b.Mod.Cells.Clear();
            var cell = new Cell(b.Mod) { EditorID = "M_Cell", Flags = Cell.Flag.IsInteriorCell };
            cell.NavigationMeshes.Add(new NavigationMesh(b.Mod) { EditorID = "M_Navm", NavmeshGeometry = mesh.NavmeshGeometry });
            b.Mod.Cells.Add(new CellBlock { BlockNumber = 1, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
            var home = ((IStarfieldModGetter)b.Mod).EnumerateMajorRecords<INavigationMeshGetter>().Single().NavmeshGeometry!.Parent;
            Script(b.Mod.Quests.AddNew("M_User"), ((ICellNavmeshParentGetter)home).Parent.FormKey.ToString());
        });
        var stdout = Ok(game, "--redirect", "B_Cell=M_Cell");
        Assert.Equal(["M_User"], Changed(game));
        Assert.Matches(@"(?m)^WARNING: NAVM M_Navm .*\(NVNM\): this says where things are placed", stdout);
    }

    /// <summary>A changed record can have its text or its name changed in the same run, and the light flag can be set.</summary>
    [Fact]
    public void Redirecting_goes_with_the_other_edits()
    {
        using var game = Mod(b =>
        {
            var message = b.Mod.Messages.AddNew("M_Message");
            (message.Name, message.Description) = ("Title", "Old text");
            var button = new MessageButton { Text = "Yes" };
            button.Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = With(new HasKeywordConditionData(), "000801:Mod.esm") });
            message.MenuButtons.Add(button);
        });
        var stdout = Ok(game, "--redirect", "Mod_K1=B_Keyword", "--set-text", "M_Message", "--text", "A longer new text", "--rename-editorids", "M_=Longer_", "--set-light");
        var made = Record(New(game), "Longer_Message").Subrecords();
        Assert.Equal("A longer new text\0"u8.ToArray(), made.Single(s => s.Sig == "DESC").Data);
        Assert.Equal(0x801u, BitConverter.ToUInt32(made.Single(s => s.Sig == "CTDA").Data, 12));
        Assert.Contains("1 record renamed; 1 link in 1 record redirected; ", stdout);
    }

    static HasKeywordConditionData With(HasKeywordConditionData data, string keyword)
    {
        data.FirstParameter.Link.SetTo(FormKey.Factory(keyword));
        return data;
    }

    static Game Small() => Mod(b =>
    {
        b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("000800:Mod.esm")];
        b.Mod.MiscItems.AddNew("M_Twin");
        b.Mod.MiscItems.AddNew("M_Twin");
        b.Navm();
        b.Mod.Perks.AddNew("M_Perk").Ranks.Add(new PerkRank { Activities = new ExtendedList<Activity> { new Activity { ATAN = "Actor Value", Configuration = "{\"Stream\":[\"16779267\"]}" } } });   // 01000803
    });

    [Theory]
    [InlineData("Mod_K0=M_Sword", "KYWD Mod_K0 [000800:Mod.esm] and MISC M_Sword [000804:Mod.esm] have different types", "Name a new record of the type KYWD.")]
    [InlineData("Mod_K0=B_Misc", "KYWD Mod_K0 [000800:Mod.esm] and MISC B_Misc [000800:Base.esm] have different types", "")]
    [InlineData("Mod_K0=000800:Mod.esm", "names one record twice, KYWD Mod_K0", "Name two records.")]
    [InlineData("Mod_K0=M_Nothing", "neither Mod.esm nor a master of it holds EditorID M_Nothing", "--add-master in an earlier run")]
    [InlineData("Mod_K0=000999:Mod.esm", "neither Mod.esm nor a master of it holds record 000999:Mod.esm", "")]
    [InlineData("Mod_K0=000999:Base.esm", "neither Mod.esm nor a master of it holds record 000999:Base.esm", "")]
    [InlineData("Mod_K0=000801:Other.esm", "Other.esm isn't a master of Mod.esm, so nothing in it can link to 000801:Other.esm", "Run edit with --add-master Other.esm first")]
    [InlineData("000801:Other.esm=Mod_K0", "Other.esm isn't a master of Mod.esm, so nothing in it links to 000801:Other.esm", "Check the FormKey.")]
    [InlineData("Mod_K0=00000999", "neither Mod.esm nor a master of it holds console FormID 00000999", "names only the plugin's own records")]
    [InlineData("M_Twin=M_Sword", "EditorID M_Twin names more than one record (000805:Mod.esm, 000806:Mod.esm)", "by its FormKey")]
    [InlineData("Mod_K1=Mod_K2", "nothing in Mod.esm links to KYWD Mod_K1 [000801:Mod.esm]", "`sf-mod-check find <record> --refs` lists the links in other plugins")]
    [InlineData("Mod_K3=Mod_K2", "Mod.esm has no link to KYWD Mod_K3 [000803:Mod.esm] that can be redirected: PERK M_Perk", "")]
    [InlineData("B_Navm=B_Navm", "names one record twice", "")]
    public void What_cant_be_redirected_is_refused(string pair, string why, string fix)
    {
        using var game = Small();
        var (code, stdout, stderr) = Redirect(game, pair);
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: REFUSED (", stdout);
        Assert.Contains(why, stdout);
        Assert.Contains(fix, stderr);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>0.41.0: the old record can be one that doesn't exist, in the plugin's own range or a master's. Its links are broken ones, and go.</summary>
    [Theory]
    [InlineData("000999:Mod.esm", PluginStyle.Full)]
    [InlineData("000999:Mod.esm", PluginStyle.Light)]
    [InlineData("0ABCDE:Base.esm", PluginStyle.Medium)]
    public void Links_to_a_missing_record_go_to_one_that_exists(string missing, PluginStyle style)
    {
        using var game = new Game();
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(4);
            b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("000801:Mod.esm"), Keyword(missing)];
            var list = b.Mod.FormLists.AddNew("M_List");
            list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory(missing)));
        });
        var stdout = Ok(game, "--redirect", $"{missing}=Mod_K2");
        var id = Id(New(game), "Mod_K2");
        Assert.Equal([id - 1, id], Field(New(game), "M_Sword", "KWDA"));
        Assert.Equal([id], Field(New(game), "M_List", "LNAM"));   // the list takes any type, and the keyword list says which one it was
        Assert.Equal(["M_List", "M_Sword"], Changed(game));
        Assert.Contains($"edit redirect {missing}: the missing record [{missing}] -> KYWD Mod_K2 [000802:Mod.esm]: 2 links in 2 records changed", stdout);
    }

    /// <summary>The fields that name a missing record say which type it had: another one is refused, and so is a guess.</summary>
    [Theory]
    [InlineData("000999:Mod.esm=B_Misc", "M_Sword links to the missing record [000999:Mod.esm] in the field MISC.Keywords, which doesn't take a MISC, and MISC B_Misc [000800:Base.esm] is one.", "Name a new record of a type it takes: KYWD.")]
    [InlineData("000998:Mod.esm=Mod_K0", "no field that names the missing record [000998:Mod.esm] says which type it had", "In a form list, --fix-lists takes out every entry that doesn't exist, and --add-to adds another one. In a script's property, --fix-lists makes such an entry none.")]
    [InlineData("000997:Mod.esm=Mod_K0", "nothing in Mod.esm links to the missing record [000997:Mod.esm].", "`sf-mod-check check` lists each link of the plugin to a record that doesn't exist.")]
    [InlineData("000123:Base.esm=Mod_K0", "neither Mod.esm nor a master of it holds record 000123:Base.esm", "named by its FormKey, as `sf-mod-check check` shows it.")]
    [InlineData("000996:Mod.esm=M_Self", "Mod.esm has no link to the missing record [000996:Mod.esm] that can be redirected: FLST M_Self", "Leave out this --redirect.")]
    [InlineData("000995:Mod.esm=Mod_K0", "in the field ContainerItem.Item, which doesn't take a KYWD", " and others.")]
    [InlineData("000999:Mod.esm=B_Navm", "NAVM B_Navm [", "Change them in the Creation Kit.")]
    [InlineData("M_Gone=Mod_K0", "neither Mod.esm nor a master of it holds EditorID M_Gone", "named by its FormKey")]
    public void A_missing_records_type_must_be_known_and_fit(string pair, string why, string fix)
    {
        using var game = Mod(b =>
        {
            b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("000999:Mod.esm")];
            var list = b.Mod.FormLists.AddNew("M_List");
            list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory("000998:Mod.esm")));
            b.Mod.FormLists.AddNew("M_Self").Items.Add(new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory("000996:Mod.esm")));
            b.Mod.Containers.AddNew("M_Box").Items = [new ContainerEntry { Item = new ContainerItem { Item = new FormLink<IItemGetter>(FormKey.Factory("000995:Mod.esm")), Count = 1 } }];
        });
        var (code, stdout, stderr) = Redirect(game, pair);
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains(why, stdout);
        Assert.Contains(fix, stderr);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>GetItemCount counts misc items in the game's own files, though Mutagen's list for its parameter lacks them. So a misc item can stand in.</summary>
    [Fact]
    public void A_type_the_official_files_use_in_the_field_fits()
    {
        using var game = Mod(b =>
        {
            var counts = new GetItemCountConditionData();
            counts.FirstParameter.Link.SetTo(FormKey.Factory("000999:Mod.esm"));
            b.Mod.ConstructibleObjects.AddNew("M_Recipe").Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = counts });
        });
        Assert.Contains("the missing record [000999:Mod.esm] -> MISC B_Misc [000800:Base.esm]: 1 link in 1 record changed", Ok(game, "--redirect", "000999:Mod.esm=B_Misc"));
    }

    /// <summary>A type in Mutagen's list for the field fits, also one that the official files never use there: a creature as a legendary's template.</summary>
    [Fact]
    public void A_type_in_the_fields_list_fits()
    {
        using var game = Mod(b =>
        {
            b.Mod.Npcs.AddNew("M_Man").LegendaryTemplate.SetTo(FormKey.Factory("000999:Mod.esm"));
            b.Mod.BiomeMarkers.AddNew("M_Creature");
        });
        Assert.Contains("the missing record [000999:Mod.esm] -> BMMO M_Creature [000805:Mod.esm]: 1 link in 1 record changed", Ok(game, "--redirect", "000999:Mod.esm=M_Creature"));
    }

    /// <summary>A record that one master put into another's range exists, so its own type counts. Without the place it came from it would pass for a missing one.</summary>
    [Fact]
    public void A_record_a_master_injected_isnt_missing()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Mod.Keywords.Add(new Keyword(FormKey.Factory("0ABCDE:Base.esm"), StarfieldRelease.Starfield) { EditorID = "E_Injected" }));
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("0ABCDE:Base.esm")]; }, ["Extra.esm"]);
        Assert.Contains("KYWD E_Injected [0ABCDE:Base.esm] and MISC B_Misc [000800:Base.esm] have different types", Redirect(game, "0ABCDE:Base.esm=B_Misc").Stdout);
        Assert.Contains("KYWD E_Injected [0ABCDE:Base.esm] -> KYWD Mod_K2 [000802:Mod.esm]: 1 link", Ok(game, "--redirect", "0ABCDE:Base.esm=Mod_K2"));
        File.Delete(New(game));
        Ok(game, "--redirect", "0ABCDE:Base.esm=Mod_K1");
    }

    /// <summary>A location lists what is placed in it, with the cell. A quest's link to the same object follows.</summary>
    [Fact]
    public void A_locations_list_of_placed_objects_stays()
    {
        using var game = Mod(b =>
        {
            var cell = new Cell(b.Mod) { EditorID = "M_Cell", Flags = Cell.Flag.IsInteriorCell };
            foreach (var name in new[] { "M_Old", "M_New" }) cell.Temporary.Add(new PlacedObject(b.Mod) { EditorID = name, Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")) });
            b.Mod.Cells.Add(new CellBlock { BlockNumber = 1, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
            b.Mod.Locations.AddNew("M_Place");
            Script(b.Mod.Quests.AddNew("M_User"), "000805:Mod.esm");
        }, ("M_Place", "LCID", own => CopyCommandTests.Id(own | 0x805)));
        var stdout = Ok(game, "--redirect", "M_Old=M_New");
        Assert.Equal(["M_User"], Changed(game));
        Assert.Matches(@"(?m)^WARNING: LCTN M_Place .*\(LCID\): this says where things are placed", stdout);
    }

    [Fact]
    public void A_dialogue_line_is_refused()
    {
        using var game = World();
        var (code, stdout, stderr) = Redirect(game, "M_Line=M_Line2");
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("is a dialogue line, and links to one say where it stands in its topic", stdout);
    }

    [Fact]
    public void A_navmesh_is_refused()
    {
        using var game = Mod(b =>
        {
            b.Navm();
            var cell = new Cell(b.Mod) { EditorID = "M_Cell", Flags = Cell.Flag.IsInteriorCell };
            cell.NavigationMeshes.Add(new NavigationMesh(b.Mod) { EditorID = "M_Navm" });
            b.Mod.Cells.Add(new CellBlock { BlockNumber = 1, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
        });
        var (code, stdout, stderr) = Redirect(game, "B_Navm=M_Navm");
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("is a navmesh, and links to one say where it is", stdout);
    }

    /// <summary>A record in two redirects of one run: the old one twice, a chain, a swap. One new record for two old ones is fine.</summary>
    [Theory]
    [InlineData("Mod_K0=Mod_K1", "Mod_K0=Mod_K2", false)]
    [InlineData("Mod_K0=Mod_K1", "Mod_K1=Mod_K2", false)]
    [InlineData("Mod_K0=Mod_K1", "Mod_K1=Mod_K0", false)]
    [InlineData("Mod_K1=Mod_K2", "Mod_K0=Mod_K1", false)]
    [InlineData("Mod_K0=Mod_K2", "Mod_K1=Mod_K2", true)]
    public void Two_redirects_must_not_meet(string first, string second, bool fine)
    {
        using var game = Mod(b => b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("000800:Mod.esm"), Keyword("000801:Mod.esm")]);
        var (code, stdout, stderr) = Redirect(game, first, second);
        Assert.True(code == (fine ? 0 : 2), stdout + stderr);
        if (fine) Assert.Equal([0x01000802u, 0x01000802u], Field(New(game), "M_Sword", "KWDA"));
        else Assert.Contains("is in two --redirect options of one run", stdout);
    }

    [Theory]
    [InlineData("--redirect first, then again on the new file with --drop-master.", "--drop-master", "Base.esm")]
    [InlineData("--redirect first, then again on the new file with --remove.", "--remove", "Mod_K0")]
    [InlineData("--add-master first, then again on the new file with --redirect.", "--add-master", "Other.esm")]
    [InlineData("--sort-masters first, then again on the new file with --redirect.", "--sort-masters")]
    [InlineData("--redirect first, then again on the new file with --compact.", "--compact", "light")]
    [InlineData("--redirect first, then again on the new file with --renumber.", "--renumber", "900")]
    public void Some_options_need_a_run_of_their_own(string why, params string[] other)
    {
        using var game = Small();
        var (code, stdout, stderr) = Edit(game, ["--redirect", "Mod_K0=Mod_K1", .. other]);
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT EDIT (bad arguments", stdout);
        Assert.Contains(why, stderr);
    }

    [Theory]
    [InlineData("Mod_K0")]
    [InlineData("Mod_K0=")]
    [InlineData("=Mod_K0")]
    [InlineData("a=b=c")]
    public void The_value_is_two_names(string value)
    {
        using var game = Small();
        var (code, _, stderr) = Redirect(game, value);
        Assert.Equal(2, code);
        Assert.Contains($"--redirect takes <old>=<new> with one = in it, not \"{value}\"", stderr);
    }

    /// <summary>What replaces a record: its links go to another one, and then it can be removed.</summary>
    [Fact]
    public void A_redirected_record_can_be_removed()
    {
        using var game = Small();
        var (code, stdout, _) = Edit(game, "--remove", "Mod_K0");
        Assert.Equal(2, code);
        Ok(game, "--redirect", "Mod_K0=Mod_K1");
        File.Move(New(game), Input(game), overwrite: true);
        Ok(game, "--remove", "Mod_K0");
        Assert.Equal([0x01000801u], Field(New(game), "M_Sword", "KWDA"));
    }

    [Fact]
    public void Json_lists_each_record_and_field()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        var (code, stdout, stderr) = Edit(game, "--redirect", "K4=B_Keyword", "--json");
        Assert.True(code == 0, stdout + stderr);
        var root = JsonDocument.Parse(stdout).RootElement;
        var edits = root.GetProperty("edits").EnumerateArray().ToList();
        Assert.Equal("redirect 000804:Mod.esm", $"{edits[0].GetProperty("edit")} {edits[0].GetProperty("record")}");
        Assert.False(edits[0].TryGetProperty("field", out _));
        Assert.Equal(["000800:Base.esm MISC B_Misc DSDL 1", "000800:Base.esm MISC B_Misc KWDA 1", "00080B:Base.esm REFR B_Ref XSL1 1", "000900:Mod.esm QUST M_Scripted VMAD 1"], edits.Skip(1).Where(e => e.GetProperty("type").GetString() != "COBJ")
            .Select(e => $"{e.GetProperty("record")} {e.GetProperty("type")} {e.GetProperty("editorId")} {e.GetProperty("field")} {e.GetProperty("links")}").Order(StringComparer.Ordinal));
        Assert.All(edits.Skip(1), e => Assert.Equal("000804:Mod.esm 000801:Base.esm", $"{e.GetProperty("oldTarget")} {e.GetProperty("newTarget")}"));
        Assert.Equal(1, root.GetProperty("warnings").GetArrayLength());
    }

    /// <summary>A wrong new file isn't kept: a link that didn't change, one too many, another value, and a change in a record no redirect touches.</summary>
    [Theory]
    [InlineData("missed", "KWDA field doesn't link to the new record")]
    [InlineData("other link", "KWDA field changed in more than its links to a redirected record")]
    [InlineData("value", "DATA field changed in more than its links to a redirected record")]
    [InlineData("flags", "record header changed")]
    [InlineData("other record", "changed in Keywords, and no edit touches it")]
    public void The_diff_proof_catches_a_wrong_link(string what, string why)
    {
        using var game = Mod(b =>
        {
            var sword = b.Mod.MiscItems.AddNew("M_Sword");
            (sword.Keywords, sword.Value) = ([Keyword("000800:Mod.esm"), Keyword("000801:Mod.esm"), Keyword("000800:Mod.esm")], 0x1234567);
            b.Mod.MiscItems.AddNew("M_Shield").Keywords = [Keyword("000801:Mod.esm")];
        });
        EditProof.CorruptForTest = bytes =>
        {
            int Of(byte[] what, int from = 0) => from + bytes.AsSpan(from).IndexOf(what);
            int sword = Of([.. "M_Sword"u8]), shield = Of([.. "M_Shield"u8]);
            switch (what)
            {
                case "missed": CopyCommandTests.Id(0x01000800).CopyTo(bytes, Of(CopyCommandTests.Id(0x01000802), sword)); break;
                case "other link": CopyCommandTests.Id(0x01000803).CopyTo(bytes, Of(CopyCommandTests.Id(0x01000801), sword)); break;
                case "value": bytes[Of(CopyCommandTests.Id(0x1234567), sword)]++; break;
                case "flags": bytes[sword - 6 - 24 + 9] |= 1; break;
                default: CopyCommandTests.Id(0x01000802).CopyTo(bytes, Of(CopyCommandTests.Id(0x01000801), shield)); break;
            }
            return bytes;
        };
        try
        {
            var (code, stdout, _) = Redirect(game, "Mod_K0=Mod_K2");
            Assert.True(code == 1, stdout);
            Assert.Contains(why, stdout);
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>The second reader doesn't go by the plan: it finds a link of any record that still names the old one.</summary>
    [Fact]
    public void The_second_reader_finds_a_link_the_plan_missed()
    {
        using var game = Mod(b =>
        {
            b.Mod.MiscItems.AddNew("M_Sword").Keywords = [Keyword("000800:Mod.esm")];
            b.Mod.MiscItems.AddNew("M_Shield").Keywords = [Keyword("000801:Mod.esm")];
        });
        Ok(game, "--redirect", "Mod_K0=Mod_K2");
        var input = File.ReadAllBytes(Input(game));
        var (_, _, _, records) = PluginEdit.Layout(input);
        Func<string, string?> find = m => Path.Combine(game.Data, m);
        var plan = LinkRedirect.Plan(input, records, game.Map(Input(game), "Mod.esm"), [new("Mod_K0", "Mod_K2")], Input(game), find, m => RawHeader.Read(find(m)!)!.Style, [game.Data]);
        Assert.Null(plan.Problem(New(game), []));
        var bytes = File.ReadAllBytes(New(game));
        CopyCommandTests.Id(0x01000800).CopyTo(bytes, bytes.AsSpan().LastIndexOf(CopyCommandTests.Id(0x01000801)));
        File.WriteAllBytes(New(game), bytes);
        Assert.Matches(@"^MiscItem M_Shield \[000805:Mod\.esm\] still links to KYWD Mod_K0 \[000800:Mod\.esm\]$", plan.Problem(New(game), []));
    }

    /// <summary>More than 20 changed records are counted by type.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(21)]
    public void Many_changed_records_are_counted(int items)
    {
        using var game = Mod(b => { for (int i = 0; i < items; i++) b.Mod.MiscItems.AddNew($"M_Item{i}").Keywords = [Keyword("000800:Mod.esm")]; });
        var stdout = Ok(game, "--redirect", "Mod_K0=Mod_K1");
        Assert.Equal(items == 20 ? 20 : 1, stdout.Split('\n').Count(l => l.StartsWith("redirected ", StringComparison.Ordinal)));
        Assert.Equal(items == 21, stdout.Contains("redirected 21 links in MISC records: M_Item0 (KWDA), M_Item1 (KWDA), M_Item2 (KWDA) and 18 more"));
    }
}
