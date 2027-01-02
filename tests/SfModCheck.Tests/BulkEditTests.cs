// `edit --set`, `--add-to` and `--remove-from`: one change to every record that --type and --where choose. Made-up plugins only.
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

public class BulkEditTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");

    static (int Code, string Stdout, string Stderr) Edit(Game game, params string[] args) => EditListFixTests.Edit(game, args);
    static string Ok(Game game, params string[] args)
    {
        var stdout = EditListFixTests.Ok(game, args);
        Assert.Empty(Directory.EnumerateFileSystemEntries(game.Dir, "New.esm.tmp-*"));
        return stdout;
    }

    /// <summary>A run that is refused writes nothing and names the reason.</summary>
    static void No(Game game, string reason, params string[] args)
    {
        var (code, stdout, stderr) = Edit(game, args);
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED"), stdout + stderr);
        Assert.Contains(reason, stderr);
        Assert.False(File.Exists(New(game)));
    }

    static readonly string[] Misc = ["--type", "MISC"];

    /// <summary>Four keywords (000800 to 000803), an own race and three misc items (one compressed), and an override of the base game's.</summary>
    internal static Game Mod(PluginStyle style = PluginStyle.Full, Action<Builder>? also = null)
    {
        var game = new Game();
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(4);
            var one = b.Mod.MiscItems.AddNew("M_One");
            (one.Name, one.Value, one.Weight, one.ObjectBounds) = ("One", 5, 1.5f, new ObjectBounds { First = new P3Float(-1, -2, -3), Second = new P3Float(1, 2, 3) });
            one.Keywords = [Keyword("000801:Mod.esm"), Keyword("000801:Base.esm")];
            var two = b.Mod.MiscItems.AddNew("M_Two");
            (two.Name, two.Value, two.Weight, two.IsCompressed) = ("Two", 0, 0, true);
            two.Keywords = [Keyword("000801:Mod.esm")];
            var three = b.Mod.MiscItems.AddNew("M_Three");
            (three.Value, three.Weight) = (7, 0);
            foreach (var m in b.Mod.MiscItems) m.Destructible = new() { Data = new() { Health = 100 } };
            b.Top<MiscItem>("B_Misc").Value = 6;
            also?.Invoke(b);
        });
        return game;
    }

    /// <summary>What Mutagen reads in a misc item of the new file, with its links as FormKeys.</summary>
    static T Read<T>(Game game, string record, Func<IMiscItemGetter, T> what, string? path = null)
    {
        using var g = new GameData(game.Data);
        g.Open("Base.esm");
        if (path != null) g.Open("Mod.esm");
        using var mod = g.OpenPlugin(path ?? New(game));
        return what(mod.MiscItems.Single(m => m.EditorID == record));
    }

    static List<string> Others(string path, params string[] but) => Records(path).Where(r => !but.Contains(PatchLinksTests.Edid(r))).Select(r => Convert.ToHexString(r.Bytes)).ToList();

    static string Keys(IMiscItemGetter m) => string.Join(" ", (m.Keywords ?? []).Select(k => k.FormKey.ToString().Replace("New.esm", "Mod.esm")));

    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void A_number_changes_in_the_records_that_match_and_nowhere_else(PluginStyle style)
    {
        using var game = Mod(style);
        var stdout = Ok(game, [.. Misc, "--where", "Weight = 0", "--set", "Weight=2.5"]);
        Assert.Equal((1.5f, 2.5f, 2.5f, 1f), (Read(game, "M_One", m => m.Weight), Read(game, "M_Two", m => m.Weight), Read(game, "M_Three", m => m.Weight), Read(game, "B_Misc", m => m.Weight)));
        Assert.Equal(Others(Input(game), "M_Two", "M_Three"), Others(New(game), "M_Two", "M_Three"));
        Assert.Contains("changed MISC M_Two [000805:Mod.esm]: Weight: 0 -> 2.5" + Environment.NewLine, stdout);
        Assert.Contains("; 2 records changed; ", stdout);
        Assert.NotEqual(0u, Record(New(game), "M_Two").Flags & Flags.Compressed);
    }

    /// <summary>Whole numbers, a text, a part of a field and two fields that stand side by side, in several records.</summary>
    [Fact]
    public void Several_fields_change_in_every_record_of_a_type()
    {
        using var game = Mod();
        var stdout = Ok(game, [.. Misc, "--set", "value=2000000000", "--set", "Weight=-0.1", "--set", "Destructible.Data.Health=-7", "--where", "EditorID ~ M_"]);
        foreach (var name in new[] { "M_One", "M_Two", "M_Three" })
            Assert.Equal((2000000000, -0.1f, -7), Read(game, name, m => (m.Value, m.Weight, m.Destructible!.Data!.Health)));
        Assert.Contains("; 3 records changed; ", stdout);
    }

    [Fact]
    public void A_text_and_a_link_change()
    {
        using var game = Mod(also: b =>
        {
            foreach (var n in new[] { "M_Enemy", "M_Friend" }) b.Mod.Races.AddNew(n);
            var npc = b.Mod.Npcs.AddNew("M_Npc");
            (npc.Name, npc.Race) = ("Guard", b.Mod.Races.First().ToLink<IRaceGetter>());
        });
        var stdout = Ok(game, "--type", "npc_", "--where", "Race = M_Enemy", "--set", "Race=M_Friend", "--set", "Name=Zoë = the guard ");
        var npc = Record(New(game), "M_Npc").Subrecords();
        Assert.Equal("Zoë = the guard \0", System.Text.Encoding.Latin1.GetString(npc.Single(s => s.Sig == "FULL").Data));
        Assert.Equal(Record(New(game), "M_Friend").FormId, BitConverter.ToUInt32(npc.Single(s => s.Sig == "RNAM").Data));
        Assert.Contains("changed NPC_ M_Npc [000809:Mod.esm]: Race: [000807:Mod.esm] -> M_Friend [000808:Mod.esm]", stdout);
        Assert.Contains("Name: \"Guard\" -> \"Zoë = the guard \"", stdout);
        Assert.Contains("; 1 record changed; ", stdout);
    }

    /// <summary>An entry goes to the end of the list, the count follows, and a record that has it or lacks the list is handled.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void A_keyword_is_added_where_it_is_missing(PluginStyle style)
    {
        using var game = Mod(style);
        var stdout = Ok(game, [.. Misc, "--add-to", "Keywords=000801:Base.esm"]);
        Assert.Equal("000801:Mod.esm 000801:Base.esm", Read(game, "M_One", Keys));
        Assert.Equal("000801:Mod.esm 000801:Base.esm", Read(game, "M_Two", Keys));
        Assert.Equal("000801:Base.esm", Read(game, "M_Three", Keys));
        var subs = Record(New(game), "M_Three").Subrecords().Select(s => s.Sig).ToList();
        Assert.Equal(subs.IndexOf("KSIZ") + 1, subs.IndexOf("KWDA"));
        Assert.Equal(1u, BitConverter.ToUInt32(Record(New(game), "M_Three").Subrecords().Single(s => s.Sig == "KSIZ").Data));
        Assert.Contains("already so: 1 of the records chosen, left as it is", stdout);
        Assert.Contains("changed MISC M_Two [000805:Mod.esm]: Keywords: B_Keyword [000801:Base.esm] added, 2 in all", stdout);
        Assert.Contains("; 3 records changed; ", stdout);
        Assert.Equal(Others(Input(game), "M_Two", "M_Three", "B_Misc"), Others(New(game), "M_Two", "M_Three", "B_Misc"));
    }

    /// <summary>With the last entry the list's fields go, as in the game's own files, and an entry can take another one's place.</summary>
    [Fact]
    public void Entries_are_taken_out_and_replaced()
    {
        using var game = Mod();
        Ok(game, [.. Misc, "--where", "Keywords has Mod_K1", "--remove-from", "Keywords=Mod_K1"]);
        Assert.Equal("000801:Base.esm", Read(game, "M_One", Keys));
        Assert.DoesNotContain(Record(New(game), "M_Two").Subrecords(), s => s.Sig is "KSIZ" or "KWDA");
        File.Delete(New(game));
        Ok(game, [.. Misc, "--where", "Keywords exists", "--remove-from", "Keywords=Mod_K1", "--add-to", "Keywords=Mod_K3"]);
        Assert.Equal("000801:Base.esm 000803:Mod.esm", Read(game, "M_One", Keys));
        Assert.Equal("000803:Mod.esm", Read(game, "M_Two", Keys));
    }

    /// <summary>A record that loses an entry and gets another has one less in between.</summary>
    [Fact]
    public void An_entry_that_is_replaced_is_counted_right()
    {
        using var game = Mod();
        var stdout = Ok(game, [.. Misc, "--where", "EditorID = M_One", "--remove-from", "Keywords=Mod_K1", "--add-to", "Keywords=Mod_K3"]);
        Assert.Contains("[000801:Mod.esm] taken out, 1 left", stdout);
        Assert.Contains("[000803:Mod.esm] added, 2 in all", stdout);
    }

    /// <summary>Spaces around the =, as --where has them, aren't part of the value. One without a space before the = is.</summary>
    [Fact]
    public void Spaces_around_the_equals_sign_are_left_out()
    {
        BulkChange Parsed(string option, string text) => BulkChange.Parse(option, text, out _)!;
        Assert.Equal(("Name", "Big cup "), (Parsed("--set", "Name = Big cup ").Field, Parsed("--set", "Name = Big cup ").Value));
        Assert.Equal((" Big cup", " Big cup"), (Parsed("--set", "Name= Big cup").Value, Parsed("--set", "Name =  Big cup").Value));
        using var game = Mod();
        Ok(game, [.. Misc, "--where", "EditorID = M_One", "--set", "Name = Big cup", "--remove-from", "Keywords = Mod_K1", "--add-to", "Keywords = Mod_K3"]);
        Assert.Equal(("Big cup", "000801:Base.esm 000803:Mod.esm"), Read(game, "M_One", m => (m.Name?.String, Keys(m))));
    }

    static List<string> Entries(Game game, string record, string sig, string? path = null) => Record(path ?? New(game), record).Subrecords().Where(s => s.Sig == sig)
        .SelectMany(s => s.Data.Chunk(4)).Select(d => game.Map(path ?? New(game), "Mod.esm").DecodeAsRead(BitConverter.ToUInt32(d)) is var (file, local, _, _) ? $"{local:X6}:{file}" : "").ToList();

    /// <summary>Lists with a field for each entry, and the conditions of a form list's entries.</summary>
    [Fact]
    public void Lists_with_one_field_each_change()
    {
        using var game = Mod(also: b =>
        {
            foreach (var n in new[] { "M_RaceA", "M_RaceB", "M_RaceC" }) b.Mod.Races.AddNew(n);   // 000807 to 000809
            var addon = b.Mod.ArmorAddons.AddNew("M_Addon");
            addon.Race.SetTo(FormKey.Factory("000807:Mod.esm"));
            addon.AdditionalRaces.Add(FormKey.Factory("000808:Mod.esm").ToLink<IRaceGetter>());
            FormListConditionalEntry When(uint entry, float value) => new() { Index = entry, Conditions = [new ConditionFloat { ComparisonValue = value, Data = new GetDeadConditionData() }] };
            var list = new FormList(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "M_List", ConditionalEntries = [When(0, 1), When(2, 3)] };
            foreach (var k in new[] { "000800", "000801", "000802" }) list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory(k + ":Mod.esm")));
            b.Mod.FormLists.Add(list);
            var outfit = b.Mod.Outfits.AddNew("M_Outfit");
        });
        Ok(game, "--type", "ARMA", "--where", "Race = M_RaceA", "--add-to", "AdditionalRaces=M_RaceC");
        Assert.Equal(["000808:Mod.esm", "000809:Mod.esm"], Entries(game, "M_Addon", "MODL"));
        File.Delete(New(game));
        Ok(game, "--type", "FLST", "--remove-from", "Items=000800:Mod.esm", "--add-to", "Items=M_One");
        Assert.Equal(["000801:Mod.esm", "000802:Mod.esm", "000804:Mod.esm"], Entries(game, "M_List", "LNAM"));
        var subs = Record(New(game), "M_List").Subrecords();
        Assert.Equal([1u], subs.Where(s => s.Sig == "INAM").Select(s => BitConverter.ToUInt32(s.Data)));
        Assert.Equal([3f], subs.Where(s => s.Sig == "CTDA").Select(s => BitConverter.ToSingle(s.Data, 4)));
    }

    /// <summary>A preview names every record with both values, needs no --out and writes nothing.</summary>
    [Fact]
    public void A_preview_writes_nothing()
    {
        using var game = Mod(also: b => { for (int i = 0; i < 30; i++) b.Mod.MiscItems.AddNew($"M_More{i}").Weight = i; });
        var files = Directory.EnumerateFileSystemEntries(game.Dir, "*", SearchOption.AllDirectories).ToList();
        var (o, e) = (new StringWriter(), new StringWriter());
        string[] args = [Input(game), "--data", game.Data, "--quiet", .. Misc, "--where", "EditorID ~ M_More", "--set", "Weight=3", "--preview"];
        Assert.Equal(0, EditCommand.Run(args, "9.9.9", "byline", o, e));
        Assert.Equal(29, o.ToString().Split('\n').Count(l => l.StartsWith("would change MISC M_More")));
        Assert.Contains("M_More29 [000824:Mod.esm]: Weight: 29 -> 3", o.ToString());
        Assert.Contains("already so: 1 of the records chosen", o.ToString());
        Assert.Contains("RESULT: PREVIEW (29 records would change; nothing was written; ", o.ToString());
        Assert.Equal(files, Directory.EnumerateFileSystemEntries(game.Dir, "*", SearchOption.AllDirectories));
        var json = new StringWriter();
        Assert.Equal(0, EditCommand.Run([.. args, "--json"], "9.9.9", "byline", json, e));
        var root = JsonDocument.Parse(json.ToString()).RootElement;
        Assert.Equal(("preview", false, 29, 1), (root.GetProperty("result").GetString(), root.GetProperty("kept").GetBoolean(), root.GetProperty("edits").GetArrayLength(), root.GetProperty("alreadySo").GetInt32()));
        var first = root.GetProperty("edits")[0];
        Assert.Equal(("set", "MISC", "M_More0", "Weight", "0", "3"), (first.GetProperty("edit").GetString(), first.GetProperty("type").GetString(), first.GetProperty("editorId").GetString(),
            first.GetProperty("field").GetString(), first.GetProperty("oldValue").GetString(), first.GetProperty("newValue").GetString()));
        Assert.False(root.TryGetProperty("error", out _));
    }

    /// <summary>--as-overrides: the new plugin holds just the changed records, with the plugin as a master and the values asked for.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void Overrides_go_into_a_plugin_of_their_own(PluginStyle style)
    {
        using var game = Mod(style);
        var stdout = Ok(game, [.. Misc, "--as-overrides", "--set-light", "--set", "Value=9", "--add-to", "Keywords=Mod_K2", "--add-to", "Keywords=B_Keyword", "--where", "EditorID ~ M_T"]);
        Assert.Equal(["M_Two", "M_Three"], Records(New(game)).Select(PatchLinksTests.Edid));
        Assert.Equal(["Base.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal((9, "000801:Mod.esm 000802:Mod.esm 000801:Base.esm"), Read(game, "M_Two", m => ((int)m.Value, Keys(m)), New(game)));
        Assert.Equal((9, "000802:Mod.esm 000801:Base.esm"), Read(game, "M_Three", m => ((int)m.Value, Keys(m)), New(game)));
        Assert.Contains("overrides: 2 records in a new plugin with the masters Base.esm, Mod.esm", stdout);
        Assert.Contains("changed MISC M_Two [000805:Mod.esm]: Value: 0 -> 9", stdout);
        Assert.Contains("type: full -> light", stdout);
        Assert.Contains("; 2 records changed; ", stdout);
    }

    /// <summary>The plugin is a master of the new one also when the records that change are a master's, and a list that is emptied in an override isn't a loss.</summary>
    [Fact]
    public void Overrides_of_overrides_need_the_plugin_too()
    {
        using var game = Mod();
        Ok(game, [.. Misc, "--as-overrides", "--where", "EditorID = B_Misc", "--set", "Weight=4"]);
        Assert.Equal(["Base.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal((6, 4f), Read(game, "B_Misc", m => (m.Value, m.Weight), New(game)));
        File.Delete(New(game));
        var stdout = Ok(game, [.. Misc, "--as-overrides", "--where", "EditorID = M_Two", "--remove-from", "Keywords=000801:Mod.esm"]);
        Assert.DoesNotContain(Record(New(game), "M_Two").Subrecords(), s => s.Sig is "KSIZ" or "KWDA");
        Assert.Contains("[000801:Mod.esm] taken out, 0 left", stdout);
    }

    /// <summary>A game setting's Data is a number, a text or true or false, so each record is looked at.</summary>
    [Fact]
    public void Game_settings_change_by_their_own_type()
    {
        using var game = Mod(also: b =>
        {
            b.Mod.GameSettings.Add(new GameSettingFloat(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "fTestA", Data = 1.5f });
            b.Mod.GameSettings.Add(new GameSettingInt(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "iTestB", Data = 7 });
            b.Mod.GameSettings.Add(new GameSettingString(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "sTestC", Data = "Old" });
            b.Mod.GameSettings.Add(new GameSettingBool(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "bTestD", Data = true });
            b.Mod.GameSettings.Add(new GameSettingUInt(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "uTestE", Data = 2 });
        });
        byte[] Data(string name) => Record(New(game), name).Subrecords().Single(s => s.Sig == "DATA").Data;
        foreach (var (name, value, bytes) in new[] { ("fTestA", "2.5", BitConverter.GetBytes(2.5f)), ("iTestB", "9", BitConverter.GetBytes(9)), ("sTestC", "New text", "New text\0"u8.ToArray()), ("bTestD", "false", new byte[4]), ("uTestE", "6", BitConverter.GetBytes(6)) })
        {
            Ok(game, "--type", "GMST", "--where", "EditorID = " + name, "--set", "Data=" + value);
            Assert.Equal(bytes, Data(name));
            File.Delete(New(game));
        }
        No(game, "GMST's Data is true or false, and \"0\" is neither.", "--type", "GMST", "--where", "EditorID = bTestD", "--set", "Data=0");
    }

    /// <summary>A record that Mutagen can't read any more with a changed byte doesn't stop the search for the right place: the script data before the value has a 0 in most of its bytes.</summary>
    [Fact]
    public void The_place_is_found_past_bytes_that_cant_change()
    {
        using var game = Mod(also: b =>
        {
            var npc = b.Mod.Npcs.AddNew("M_Npc");
            npc.Perks = [new PerkPlacement { Perk = b.Mod.Perks.AddNew("M_Perk").ToLink<IPerkGetter>(), Rank = 1 }];
            npc.FarAwayModelDistance = 0;
        });
        Ok(game, "--type", "NPC_", "--set", "FarAwayModelDistance=300");
        using var g = new GameData(game.Data);
        g.Open("Base.esm");
        using var mod = g.OpenPlugin(New(game));
        Assert.Equal(300, mod.Npcs.Single().FarAwayModelDistance);
    }

    /// <summary>A component that Mutagen doesn't know stays byte for byte, and the record's other fields change (0.38.0's rule for the other edits).</summary>
    [Fact]
    public void A_record_with_an_unknown_component_changes_too()
    {
        using var game = Mod(also: b =>
        {
            var one = b.Mod.MiscItems.Single(m => m.EditorID == "M_One");
            one.Components.Add(new FullNameComponent { Name = "Made up" });
        });
        var path = Input(game);
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, PluginEdit.Rewrite(bytes, bytes[..(24 + (int)BitConverter.ToUInt32(bytes, 4))], (rec, _) => new(rec.FormId, body =>
        {
            var all = Subrecords.Parse(body, out var problem);
            if (all.FindLastIndex(f => f.Type == "BFCE") + 1 is > 0 and var at) all.InsertRange(at, [("BFCB", "BejMadeUp_Component\0"u8.ToArray()), ("BTST", [1, 2, 3, 4]), ("BFCE", [])]);
            return PluginEdit.PackFields(all);
        }) { Flags = rec.Flags }));
        List<(string, string)> Rest(string file) => Record(file, "M_One").Subrecords().Where(s => s.Sig != "DATA").Select(s => (s.Sig, Convert.ToHexString(s.Data))).ToList();
        Assert.Contains(("BTST", "01020304"), Rest(path));
        Ok(game, [.. Misc, "--where", "EditorID ~ M_", "--set", "Weight=2.5"]);
        Assert.Equal(Rest(path), Rest(New(game)));
        Assert.Equal(2.5f, BitConverter.ToSingle(Record(New(game), "M_One").Subrecords().Single(s => s.Sig == "DATA").Data, 4));
    }

    /// <summary>A link that isn't stored yet comes (0.42.0), and the report has the records in the plugin's order, whether they had the field or not.</summary>
    [Fact]
    public void A_field_that_isnt_stored_comes()
    {
        using var game = Mod();
        Assert.Contains("FeaturedItemMessage: none -> B_Msg [000807:Base.esm]", Ok(game, [.. Misc, "--where", "EditorID = M_One", "--set", "FeaturedItemMessage=B_Msg"]));
        File.Delete(New(game));
        var names = Ok(game, [.. Misc, "--set", "Name=Thing"]).Split(Environment.NewLine).Where(l => l.StartsWith("changed ")).Select(l => l.Split(' ')[2] + l[l.IndexOf("Name:", StringComparison.Ordinal)..]);
        Assert.Equal(["M_OneName: \"One\" -> \"Thing\"", "M_TwoName: \"Two\" -> \"Thing\"", "M_ThreeName: none -> \"Thing\"", "B_MiscName: none -> \"Thing\""], names);
    }

    /// <summary>With many changes the report counts records, one line for each entry, and the RESULT line counts a record once.</summary>
    [Fact]
    public void A_long_report_counts_each_record_once_for_an_entry()
    {
        using var game = Mod(also: b =>
        {
            for (var i = 0; i < 12; i++) b.Mod.MiscItems.AddNew($"M_Many{i}").Keywords = [Keyword("000801:Mod.esm"), Keyword("000802:Mod.esm")];
        });
        var stdout = Ok(game, [.. Misc, "--where", "EditorID ~ M_Many", "--remove-from", "Keywords=000801:Mod.esm", "--remove-from", "Keywords=000802:Mod.esm"]);
        Assert.Contains("changed Keywords in 12 MISC (--remove-from Keywords=000801:Mod.esm): M_Many0, M_Many1, M_Many2 and 9 more" + Environment.NewLine, stdout);
        Assert.Contains("changed Keywords in 12 MISC (--remove-from Keywords=000802:Mod.esm): M_Many0, M_Many1, M_Many2 and 9 more" + Environment.NewLine, stdout);
        Assert.Contains("; 12 records changed; ", stdout);
    }

    /// <summary>An object template has a name field of its own, so the field before the list isn't enough to know the list's place by.</summary>
    [Fact]
    public void A_weapon_with_a_named_object_template_gets_its_first_keyword_in_the_right_place()
    {
        using var game = Mod(also: b =>
        {
            foreach (var n in new[] { "M_GunA", "M_GunB" })
            {
                var gun = b.Mod.Weapons.AddNew(n);
                gun.Name = "Gun";
                gun.ObjectTemplates = [new ObjectTemplate<Weapon.Property> { Name = "Template" }];
                if (n == "M_GunA") gun.Keywords = [Keyword("000801:Mod.esm")];
            }
        });
        Ok(game, "--type", "WEAP", "--where", "EditorID = M_GunB", "--add-to", "Keywords=000801:Mod.esm");
        string[] Order(string name) => Record(New(game), name).Subrecords().Select(s => s.Sig).ToArray();
        Assert.Equal(2, Order("M_GunB").Count(s => s == "FULL"));
        Assert.Equal(Order("M_GunA"), Order("M_GunB"));
    }

    [Theory]
    [InlineData("MISC has no field \"Wieght\"", "MISC", "--set", "Wieght=2")]
    [InlineData("MISC's Weight is a number, and \"heavy\" isn't one it can hold.", "MISC", "--set", "Weight=heavy")]
    [InlineData("MISC's Weight is a number, and \"1,5\" isn't one it can hold.", "MISC", "--set", "Weight=1,5")]
    [InlineData("MISC's Weight is a number, and \"1e60\" isn't one it can hold.", "MISC", "--set", "Weight=1e60")]
    [InlineData("MISC's Value is a whole number, and \"2.5\" isn't one it can hold.", "MISC", "--set", "Value=2.5")]
    [InlineData("--set \"EditorID=X\" gives one record a name", "MISC", "--set", "EditorID=X")]
    [InlineData("MISC's Keywords is a list, and --set changes one value.", "MISC", "--set", "Keywords=Mod_K1")]
    [InlineData("MISC's Weight is a number and no list.", "MISC", "--add-to", "Weight=Mod_K1")]
    [InlineData("MISC's MajorRecordFlagsRaw is the record's flags, which --set can't change.", "MISC", "--set", "MajorRecordFlagsRaw=4")]
    [InlineData("M_One [000804:Mod.esm] is a MISC, and MISC's Keywords doesn't take that type.", "MISC", "--add-to", "Keywords=M_One")]
    [InlineData("neither Mod.esm nor a master of it holds EditorID", "MISC", "--add-to", "Keywords=Nothing")]
    [InlineData("--type NAVM isn't one that edit changes", "NAVM", "--set", "NavmeshGeometry.Version=2")]
    [InlineData("--type NAVI isn't one that edit changes", "NAVI", "--set", "NavMapVersion=2")]
    [InlineData("--type XXXX isn't a record type", "XXXX", "--set", "Scale=2")]
    [InlineData("Mod.esm holds no WEAP record.", "WEAP", "--set", "Name=Gun")]
    [InlineData("--set names Weight twice.", "MISC", "--set", "Weight=2", "--set", "weight=3")]
    [InlineData("is named twice for MISC's Keywords.", "MISC", "--add-to", "Keywords=Mod_K1", "--remove-from", "Keywords=Mod_K1")]
    [InlineData("all 4 MISC records chosen are so already: --remove-from Keywords would change nothing.", "MISC", "--remove-from", "Keywords=000803:Mod.esm")]
    public void What_cant_be_done_is_refused(string reason, string type, params string[] args)
    {
        using var game = Mod();
        No(game, reason, ["--type", type, .. args]);
    }

    [Fact]
    public void A_filter_that_finds_nothing_is_refused()
    {
        using var game = Mod();
        No(game, "Mod.esm holds no MISC record that matches \"Weight = 99\".", [.. Misc, "--where", "Weight = 99", "--set", "Weight=1"]);
        No(game, "MISC has no field \"Wieght\"", [.. Misc, "--where", "Wieght = 99", "--set", "Weight=1"]);
    }

    [Theory]
    [InlineData("--set needs --type, the type of the records to change", "--set", "Weight=2")]
    [InlineData("--type goes with --set, --add-to or --remove-from", "--type", "MISC")]
    [InlineData("--preview goes with --set, --add-to or --remove-from", "--preview", "--set-light")]
    [InlineData("--set needs <field>=<value>, for example --set \"Weight=2.5\", not \"Weight\".", "--type", "MISC", "--set", "Weight")]
    [InlineData("--set \"Name=\" has nothing after the =", "--type", "MISC", "--set", "Name=")]
    [InlineData("--remove and --set don't go in one run: run edit with --set first", "--type", "MISC", "--set", "Weight=2", "--remove", "M_One")]
    [InlineData("--add-master and --add-to don't go in one run: run edit with --add-master first", "--type", "MISC", "--add-to", "Keywords=X", "--add-master", "Other.esm")]
    [InlineData("--rename-editorids and --set don't go in one run", "--type", "MISC", "--set", "Weight=2", "--rename-editorids", "=X_")]
    public void Options_that_dont_fit_are_bad_arguments(string message, params string[] args)
    {
        Assert.Null(EditCommand.Parse(["Mod.esm", .. args], out var error, out _));
        Assert.Contains(message, error);
    }

    /// <summary>A write that goes wrong is found by the proof, and nothing is kept.</summary>
    [Fact]
    public void A_bad_write_isnt_kept()
    {
        using var game = Mod();
        EditProof.CorruptForTest = b =>
        {
            var at = b.AsSpan().IndexOf(BitConverter.GetBytes(2.25f));
            b[at + 1] ^= 1;
            return b;
        };
        try
        {
            var (code, stdout, _) = Edit(game, [.. Misc, "--where", "EditorID = M_One", "--set", "Weight=2.25"]);
            Assert.Equal(1, code);
            Assert.Contains("proof diff: FAILED: MISC M_One [000804:Mod.esm] differs in more than its new values", stdout);
        }
        finally { EditProof.CorruptForTest = null; }
        Assert.False(File.Exists(New(game)));
    }
}
