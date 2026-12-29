// sf-mod-check: a built plugin against its spec (SpecCheck.cs). Every plugin is made up: SpecBase.esm holds three
// keywords, a mug and a quest, SpecMod.esm (built on it) the records the specs describe. No game files are needed.
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public sealed class SpecGame : Sandbox
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    public readonly LoadOrderSetup Order;
    public readonly FormKey KeyA, Coin, Place, Gone;

    public SpecGame()
    {
        var data = Sub("Data");
        var b = Plugin.New("SpecBase.esm", PluginStyle.Full, "test", "made-up base game");
        var a = b.Keywords.AddNew("SP_KeyA");
        var kb = b.Keywords.AddNew("SP_KeyB");
        var c = b.Keywords.AddNew("SP_KeyC");
        var place = b.Locations.AddNew("SP_Place");
        place.Name = "Base Place";
        place.WorldLocationRadius = 7;
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);

        using (var g = new GameData(data))
        {
            var cache = g.Open("SpecBase.esm").ToImmutableLinkCache();
            var m = Plugin.New("SpecMod.esm", PluginStyle.Light, "test", "made-up mod");
            var coin = m.MiscItems.AddNew("SP_Coin");
            coin.Name = "Gold Coin";
            coin.Value = 10;
            coin.Weight = 0.1f;
            coin.Keywords = [a.ToLink<IKeywordGetter>(), kb.ToLink<IKeywordGetter>(), a.ToLink<IKeywordGetter>()];
            // a partial form that changes the radius alone: its EditorID and name are SpecBase.esm's
            var part = (Location)cache.ResolveAllContexts<ILocation, ILocationGetter>(place.FormKey).First().GetOrAddAsOverride(m);
            part.EditorID = null;
            part.Name = null;
            part.WorldLocationRadius = 9;
            part.MajorRecordFlagsRaw |= 0x4000;
            m.Spells.AddNew("SP_Spell").Type = Spell.SpellType.Ability;
            var npc = m.Npcs.AddNew("SP_Npc");
            npc.Flags = Npc.Flag.Unique | Npc.Flag.Essential;
            var msg = m.Messages.AddNew("SP_Menu");
            msg.Description = "Pick  a place.\r\n\r\nThen go.";
            msg.MenuButtons.Add(new MessageButton { Text = "Yes" });
            msg.MenuButtons.Add(new MessageButton { Text = "No" });
            var q = m.Quests.AddNew("SP_Quest");
            var one = new ScriptObjectProperty { Name = "Menu" };
            one.Object.SetTo(msg);
            var first = new ScriptObjectProperty();
            first.Object.SetTo(c);
            var second = new ScriptObjectProperty();
            second.Object.SetTo(coin);
            q.VirtualMachineAdapter = new QuestAdapter
            {
                Scripts =
                [
                    new ScriptEntry { Name = "SP_Other", Properties = [new ScriptIntProperty { Name = "Cooldown", Data = 1 }] },
                    new ScriptEntry
                    {
                        Name = "SP_Script",
                        Properties =
                        [
                            new ScriptIntProperty { Name = "Cooldown", Data = 30 },
                            new ScriptFloatProperty { Name = "Chance", Data = 0.35f },
                            new ScriptBoolProperty { Name = "Ready", Data = true },
                            new ScriptStringListProperty { Name = "Places", Data = ["Here", "", "There"] },
                            new ScriptIntListProperty { Name = "None", Data = [] },
                            one,
                            new ScriptObjectListProperty { Name = "Rewards", Objects = [first, second] },
                        ],
                    },
                ],
            };
            var cell = new Cell(m) { EditorID = "SP_Cell" };
            cell.Temporary.Add(new PlacedObject(m) { EditorID = "SP_Door", Position = new P3Float(1.5f, 2.25f, 3f) });
            m.Cells.Add(new CellBlock { SubBlocks = [new CellSubBlock { Cells = [cell] }] });
            m.Packages.AddNew("SP_Package").Data[1] = new PackageDataFloat { Name = "Radius", Data = 5 };
            m.Layers.AddNew("SP_Layer").LodBehavior = (Layer.LodBehaviorType)(-1);
            m.Weathers.AddNew("SP_Weather").NAM4 = Enumerable.Range(0, 32).Select(i => i + 0.5f).ToArray();
            m.LeveledBaseForms.AddNew("SP_Loot").Entries = [new LeveledBaseFormEntry { ChanceNone = new Percent(0.3) }];
            var gone = m.Globals.AddNew("SP_Gone");
            gone.IsDeleted = true;
            m.Globals.AddNew("SP_Twin");
            m.FormLists.AddNew("SP_Twin");
            PluginWriter.Write(m, data, g, NoGap);
            (KeyA, Coin, Place, Gone) = (a.FormKey, coin.FormKey, place.FormKey, gone.FormKey);
        }
        Order = LoadOrderSetup.Build(data, new LoadOrderSetup.PluginOrder(["SpecBase.esm", "SpecMod.esm"], [], "test", true), []);
    }

    public override void Dispose()
    {
        foreach (var p in Order.Plugins) p.Mod.Dispose();
        base.Dispose();
    }
}

public class SpecCheckTests(SpecGame game) : IClassFixture<SpecGame>
{
    const string Script = "VirtualMachineAdapter.Scripts[Name=SP_Script].Properties";

    SpecCheckResult Run(string text)
    {
        var spec = SpecCheck.Parse(text, "spec", out var why);
        Assert.True(spec != null, why);
        return SpecCheck.Run(new SpecCheckSettings(game.Order.Plugins, "SpecMod.esm", spec!));
    }

    static string One(string record, string field, string value) =>
        $$"""{ "records": [ { "record": "{{record}}", "fields": { "{{field}}": {{value}} } } ] }""";

    /// <summary>One field of one record; the record's status is the field's.</summary>
    SpecFieldRow Field(string record, string field, string value)
    {
        var rec = Run(One(record, field, value)).Records.Single();
        var row = rec.Fields.Single();
        Assert.Equal(row.Status, rec.Status);
        return row;
    }

    void Is(SpecStatus want, string record, string field, string value)
    {
        var row = Field(record, field, value);
        Assert.True(want == row.Status, $"{field} {value}: {row.Status}, {row.Note}, has {string.Join("|", row.Actual ?? [])}");
    }

    static string Report(SpecCheckResult r, int max = 0) => string.Join("\n", SpecCheck.Lines(r, max));

    [Fact]
    public void Records_are_matching_different_or_missing_and_the_others_are_counted()
    {
        var r = Run("""
            { "records": [
              { "record": "sp_coin", "type": "misc", "fields": { "Name": "Gold Coin", "Value": 10 } },
              { "record": "SP_Npc", "fields": { "Flags": "Unique", "EditorID": "SP_Npc" } },
              { "record": "SP_KeyA" },
              { "record": "SP_Menu" } ] }
            """);
        Assert.Equal([SpecStatus.Matching, SpecStatus.Different, SpecStatus.Missing, SpecStatus.Matching], r.Records.Select(x => x.Status));
        Assert.Equal(1, r.ExitCode);
        Assert.Equal(["CELL SP_Cell", "FLST SP_Twin", "GLOB ", "GLOB SP_Twin", "LAYR SP_Layer", "LCTN SP_Place", "LVLB SP_Loot", "PACK SP_Package", "QUST SP_Quest", "REFR SP_Door", "SPEL SP_Spell", "WTHR SP_Weather"], r.Others.Select(o => $"{o.Type} {o.EditorId}"));   // the deleted one has no EditorID
        Assert.Equal("4 records in the spec: 2 matching, 1 different, 1 missing; 12 other records in the plugin", SpecCheck.Summary(r));
        var text = Report(r);
        Assert.Contains("MISSING: SP_KeyA: the plugin has no record with this EditorID", text);
        Assert.Contains("DIFFERENT: NPC_ SP_Npc [", text);
        Assert.Contains("  Flags:\n    spec:   Unique\n    plugin: Essential, Unique\n  1 other field matches", text);
        Assert.Contains("SP_Menu [", text);
        Assert.Contains("the plugin has it, and the spec names no field", text);
        Assert.Contains("... and 11 more (--max 0 lists them all)", Report(r, 1));
        Assert.Equal(0, Run(One("SP_Coin", "Value", "10")).ExitCode);
    }

    [Fact]
    public void A_record_is_named_by_EditorID_or_FormKey_and_a_shared_EditorID_needs_its_type()
    {
        Is(SpecStatus.Matching, game.Coin.ToString(), "Value", "10");
        var twin = Run("""[ { "record": "SP_Twin" } ]""");
        Assert.Equal(SpecStatus.SpecError, twin.Records[0].Status);
        Assert.Contains("2 records have this EditorID", twin.Records[0].Note);
        Assert.Equal(2, twin.ExitCode);
        Assert.Equal("FLST", Run("""[ { "record": "SP_Twin", "type": "FLST" } ]""").Records[0].Type);
        var wrong = Run("""[ { "record": "SP_Coin", "type": "WEAP" } ]""").Records[0];
        Assert.Equal((SpecStatus.Missing, "the plugin has it as MISC, not WEAP"), (wrong.Status, wrong.Note));
        Assert.Equal(SpecStatus.SpecError, Run("""[ { "record": "SP_Coin", "type": "MISK" } ]""").Records[0].Status);
        Assert.Equal(SpecStatus.Different, Run($$"""[ { "record": "{{game.Gone}}" } ]""").Records[0].Status);   // marked deleted
    }

    [Fact]
    public void Numbers_compare_as_the_plugin_stores_them()
    {
        Is(SpecStatus.Matching, "SP_Coin", "Weight", "0.1");
        Is(SpecStatus.Matching, "SP_Coin", "Weight", "\"0.10\"");
        Is(SpecStatus.Different, "SP_Coin", "Weight", "0.1001");
        Is(SpecStatus.Matching, "SP_Coin", "Value", "10.0");
        Is(SpecStatus.Different, "SP_Coin", "Value", "10.4");
        Is(SpecStatus.Different, "SP_Coin", "Value", "null");
        Is(SpecStatus.Matching, "SP_Quest", Script + "[Name=Chance].Data", "0.35");
        Assert.Equal(["0.1"], Field("SP_Coin", "Weight", "2").Actual);
        Is(SpecStatus.Matching, "SP_Loot", "Entries[0].ChanceNone", "0.3");
        Is(SpecStatus.Matching, "SP_Loot", "Entries[0].ChanceNone", "\"30%\"");   // as find prints it
        Is(SpecStatus.Different, "SP_Loot", "Entries[0].ChanceNone", "\"3%\"");
        Is(SpecStatus.Different, "SP_Loot", "Entries[0].ChanceNone", "30");
    }

    [Fact]
    public void Text_ignores_only_what_the_spec_says()
    {
        Is(SpecStatus.Different, "SP_Coin", "Name", "\"gold coin\"");
        Is(SpecStatus.Different, "SP_Coin", "Name", "\"Gold Coin \"");
        Is(SpecStatus.Matching, "SP_Menu", "Description", """ "Pick  a place.\r\n\r\nThen go." """);
        Is(SpecStatus.Different, "SP_Menu", "Description", """ "Pick  a place.\n\nThen go." """);
        Is(SpecStatus.Matching, "SP_Menu", "Description", """ { "is": "Pick  a place.\nThen go.", "ignore": "linebreaks" } """);
        Is(SpecStatus.Different, "SP_Menu", "Description", """ { "is": "Pick a place. Then go.", "ignore": "linebreaks" } """);
        Is(SpecStatus.Different, "SP_Coin", "Name", """ { "is": " Gold Coin ", "ignore": "linebreaks" } """);
        Is(SpecStatus.Matching, "SP_Menu", "Description", """ { "is": " Pick a place. Then go.", "ignore": ["whitespace"] } """);
        Is(SpecStatus.Different, "SP_Menu", "Description", """ { "is": "Pick aplace. Then go.", "ignore": "whitespace" } """);
        // the word for the whole spec, and a field that takes it back
        var r = Run("""
            { "ignore": "whitespace", "records": [ { "record": "SP_Menu", "fields": { "Description": "Pick a place. Then go." } },
              { "record": "SP_Menu", "fields": { "Description": { "is": "Pick a place. Then go.", "ignore": [] } } } ] }
            """);
        Assert.Equal([SpecStatus.Matching, SpecStatus.Different], r.Records.Select(x => x.Status));
        Assert.Contains("    plugin: Pick  a place.\\r\\n\\r\\nThen go.", Report(r));
    }

    [Fact]
    public void A_list_is_compared_whole_and_in_order_or_as_holds_these()
    {
        Is(SpecStatus.Matching, "SP_Coin", "Keywords", """ ["SP_KeyA", "SP_KeyB", "SP_KeyA"] """);
        var order = Field("SP_Coin", "Keywords", """ ["SP_KeyA", "SP_KeyA", "SP_KeyB"] """);
        Assert.Equal((SpecStatus.Different, "the same entries in another order"), (order.Status, order.Note));
        var other = Field("SP_Coin", "Keywords", """ ["SP_KeyA", "SP_KeyC"] """);
        Assert.Equal("3 entries, and the spec has 2", other.Note);
        Assert.Equal(["SP_KeyC"], other.NotInPlugin);
        Assert.Equal(["SP_KeyB", "SP_KeyA"], other.NotInSpec.Select(x => x.Split(' ')[0]));
        Is(SpecStatus.Matching, "SP_Coin", "Keywords", """ { "holds": "SP_KeyB" } """);
        Is(SpecStatus.Matching, "SP_Coin", "Keywords", """ { "holds": ["SP_KeyB", "SP_KeyA", "SP_KeyA"] } """);
        Is(SpecStatus.Different, "SP_Coin", "Keywords", """ { "holds": ["SP_KeyB", "SP_KeyB"] } """);   // it is there once
        Is(SpecStatus.Different, "SP_Coin", "Keywords", "[]");
        Is(SpecStatus.Different, "SP_Coin", "Keywords", "null");
        Is(SpecStatus.Matching, "SP_Npc", "Keywords", "[]");   // the field isn't there
        Is(SpecStatus.Different, "SP_Coin", "Name", """ ["Gold Coin", "Silver Coin"] """);
    }

    [Fact]
    public void A_link_is_an_EditorID_a_FormKey_or_both()
    {
        var at = Script + "[Name=Rewards].Objects[0].Object";
        Is(SpecStatus.Matching, "SP_Quest", Script + "[Name=Rewards].Objects.Object", $"[\"SP_KeyC\", \"{game.Coin}\"]");
        Is(SpecStatus.Matching, "SP_Coin", "Keywords", $"{{ \"holds\": \"SP_KeyA [{game.KeyA}]\" }}");
        Is(SpecStatus.Different, "SP_Coin", "Keywords", $"{{ \"holds\": \"SP_Wrong [{game.KeyA}]\" }}");
        Is(SpecStatus.Different, "SP_Quest", at, "\"SP_Coin\"");
        Is(SpecStatus.Different, "SP_Quest", at, "null");
    }

    [Fact]
    public void Script_properties_are_picked_by_name()
    {
        Is(SpecStatus.Matching, "SP_Quest", Script + "[Name=Cooldown].Data", "30");   // the other script's is 1
        Is(SpecStatus.Matching, "SP_Quest", Script + "[Name=Ready].Data", "true");
        Is(SpecStatus.Matching, "SP_Quest", Script + "[Name=Menu].Object", "\"SP_Menu\"");
        Is(SpecStatus.Matching, "SP_Quest", Script + "[Name=Places].Data", """ ["Here", "", "There"] """);
        Is(SpecStatus.Different, "SP_Quest", Script + "[Name=Places].Data", """ ["Here", "There"] """);
        Is(SpecStatus.Matching, "SP_Quest", Script + "[Name=None].Data", "[]");
        // an entry picked by the record it names, and then a link below it
        Is(SpecStatus.Matching, "SP_Quest", Script + "[Name=Rewards].Objects[Object=SP_Coin].Object", $"\"{game.Coin}\"");
        // a property that isn't there, or is of another kind, never passes, whatever the spec expects of it
        foreach (var value in new[] { "null", "[]", "1" })
        {
            var none = Field("SP_Quest", Script + "[Name=Cooldwn].Data", value);
            Assert.Equal(SpecStatus.Different, none.Status);
            Assert.Contains("there is no VirtualMachineAdapter.Scripts[Name=SP_Script].Properties[Name=Cooldwn]: the list has 7 entries", none.Note);
            var kind = Field("SP_Quest", Script + "[Name=Menu].Data", value);
            Assert.Equal(SpecStatus.Different, kind.Status);
            Assert.Contains("has no Data here (ScriptObjectProperty)", kind.Note);
        }
        Assert.Contains("without Data left out", Field("SP_Quest", Script + ".Data", "[]").Note);
    }

    [Fact]
    public void Message_buttons_compare_as_a_list_or_one_by_one()
    {
        Is(SpecStatus.Matching, "SP_Menu", "MenuButtons.Text", """ ["Yes", "No"] """);
        Is(SpecStatus.Matching, "SP_Menu", "menubuttons[1].text", "\"No\"");
        Is(SpecStatus.Different, "SP_Menu", "MenuButtons[2].Text", "null");
        Is(SpecStatus.Different, "SP_Menu", "MenuButtons.Text", """ ["Yes", "No", "Back"] """);
    }

    [Fact]
    public void An_expected_empty_field_passes_only_when_nothing_is_there()
    {
        Is(SpecStatus.Different, "SP_Menu", "MenuButtons", "[]");
        Is(SpecStatus.Different, "SP_Quest", "VirtualMachineAdapter", "null");
        Is(SpecStatus.Matching, "SP_Npc", "VirtualMachineAdapter", "null");
        Is(SpecStatus.Different, "SP_Npc", "VirtualMachineAdapter.Scripts[0].Name", "null");   // there is no entry 0
        Assert.Contains("the list has 0 entries", Field("SP_Npc", "VirtualMachineAdapter.Scripts[Name=X].Name", "null").Note);
    }

    [Fact]
    public void An_index_picks_from_each_list_by_itself()
    {
        Is(SpecStatus.Matching, "SP_Quest", "VirtualMachineAdapter.Scripts.Properties[0].Data", "[1, 30]");
        Is(SpecStatus.Different, "SP_Quest", "VirtualMachineAdapter.Scripts.Properties[1].Name", "[\"Chance\"]");   // the first script has one property
        Is(SpecStatus.Matching, "SP_Quest", "VirtualMachineAdapter.Scripts[last].Properties[0].Data", "30");
        Assert.Contains("there is no VirtualMachineAdapter.Scripts[last]", Field("SP_Npc", "VirtualMachineAdapter.Scripts[last].Name", "null").Note);
    }

    [Fact]
    public void Positions_compare_number_by_number_and_keyed_lists_by_their_values()
    {
        Is(SpecStatus.Matching, "SP_Door", "Position", "\"1.50,2.25, 3\"");
        Is(SpecStatus.Different, "SP_Door", "Position", "\"1.5, 2.25, 4\"");
        Assert.Equal(["1.5, 2.25, 3"], Field("SP_Door", "Position", "\"1.5, 2.25\"").Actual);
        Is(SpecStatus.Matching, "SP_Package", "Data.Data", "[5]");
        Is(SpecStatus.Matching, "SP_Weather", "NAM4[1]", "1.5");
        Is(SpecStatus.Matching, "SP_Layer", "LodBehavior", "-1");   // a value without a name
        Is(SpecStatus.Different, "SP_Layer", "LodBehavior", "-2");
        // one name, never a set of them: these would add up to the -1
        Is(SpecStatus.Different, "SP_Layer", "LodBehavior", "\"-1, 1\"");
    }

    /// <summary>A spell's type is one of several, although Mutagen has its names as flags.</summary>
    [Fact]
    public void A_spells_type_is_one_value()
    {
        Is(SpecStatus.Matching, "SP_Spell", "Type", "\"Ability\"");
        Is(SpecStatus.Different, "SP_Spell", "Type", "\"Spell, Ability\"");
        Is(SpecStatus.Different, "SP_Spell", "Type", """ ["Spell", "Ability"] """);
    }

    [Fact]
    public void Flags_compare_as_a_set()
    {
        Is(SpecStatus.Matching, "SP_Npc", "Flags", """ ["Unique", "essential"] """);
        Is(SpecStatus.Matching, "SP_Npc", "Flags", "\"Unique, Essential\"");
        Is(SpecStatus.Matching, "SP_Npc", "Flags", """ { "holds": "Unique" } """);
        Is(SpecStatus.Different, "SP_Npc", "Flags", """ { "holds": ["Unique", "Female"] } """);
        Is(SpecStatus.Different, "SP_Npc", "Flags", "[]");
        Assert.Contains("isn't one of its flags", Field("SP_Npc", "Flags", "\"Uniqe\"").Note);
    }

    [Fact]
    public void A_field_that_does_not_exist_is_an_error_in_the_spec_never_a_pass()
    {
        foreach (var field in new[] { "Valu", "Keywords.Nme", "Name[0]", "Keywords[Nme=x]", "Value.", "Keywords[0", "Name.Text" })
            foreach (var value in new[] { "null", "[]", "10" })
                Is(SpecStatus.SpecError, "SP_Coin", field, value);
        Is(SpecStatus.SpecError, "SP_Menu", "MenuButtons", """ ["Yes", "No"] """);   // a button is a group of fields
        Assert.Contains("MISC has no field \"Valu\"", Field("SP_Coin", "Valu", "1").Note);
        Assert.Contains("name one of its parts (", Field("SP_Menu", "MenuButtons", "\"Yes\"").Note);
        Assert.Equal(2, Run(One("SP_Coin", "Valu", "10")).ExitCode);
    }

    [Fact]
    public void A_partial_form_keeps_what_it_leaves_out()
    {
        var r = Run("""[ { "record": "SP_Place", "fields": { "Name": "Base Place", "WorldLocationRadius": 9 } } ]""");
        Assert.True(r.ExitCode == 0, Report(r));
        Assert.Equal(game.Place, r.Records[0].Key);
    }

    [Fact]
    public void Only_the_plugins_own_copy_counts()
    {
        var spec = SpecCheck.Parse(One("SP_Place", "WorldLocationRadius", "7"), "spec", out _)!;
        Assert.Equal(0, SpecCheck.Run(new SpecCheckSettings(game.Order.Plugins, "specbase.esm", spec)).ExitCode);
        Assert.Equal(1, SpecCheck.Run(new SpecCheckSettings(game.Order.Plugins, "SpecMod.esm", spec)).ExitCode);
    }

    [Fact]
    public void A_master_that_loads_after_the_plugin_still_counts()
    {
        // as LoadOrderSetup places a BlueprintShips master: after every other plugin
        var (b, m) = (game.Order.Plugins[0], game.Order.Plugins[1]);
        var spec = SpecCheck.Parse("""[ { "record": "SP_Place", "fields": { "Name": "Base Place", "WorldLocationRadius": 9 } }, { "record": "SP_Coin", "fields": { "Keywords": { "holds": "SP_KeyB" } } } ]""", "spec", out _)!;
        var r = SpecCheck.Run(new SpecCheckSettings([m with { Index = 0 }, b with { Index = 1 }], "SpecMod.esm", spec));
        Assert.True(r.ExitCode == 0, Report(r));
    }

    [Fact]
    public void A_table_gives_one_value_per_line()
    {
        var r = Run(string.Join("\r\n",
            "# made up", "record\tfield\texpected\tcompare\tignore",
            "SP_Coin\tKeywords\tSP_KeyA\t\t", "SP_Coin\tKeywords\tSP_KeyB", "SP_Coin\tKeywords\tSP_KeyA",
            "sp_coin\tWeight\t0.1",
            "",
            "SP_Menu\tDescription\tPick  a place.\\r\\n\\r\\nThen go.",
            $"SP_Quest\t{Script}[Name=Places].Data[1]\t"));
        Assert.True(r.ExitCode == 0, Report(r));
        Assert.Equal(0, Run("record\tfield\texpected\tignore\nSP_Menu\tDescription\tPick a place.\\nThen go.\twhitespace").ExitCode);
        // a type on one line of the record holds for its other lines
        Assert.Equal(0, Run("record\ttype\tfield\texpected\nSP_Coin\tMISC\tKeywords\tSP_KeyA\nSP_Coin\t\tKeywords\tSP_KeyB\nSP_Coin\t\tKeywords\tSP_KeyA").ExitCode);
        Assert.Equal([2, 1, 1], r.Records.Select(x => x.Fields.Count));
        Assert.Equal(1, Run("record\tfield\texpected\nSP_Coin\tName\t").ExitCode);   // empty in the spec, not in the plugin
    }

    [Fact]
    public void A_spec_that_is_not_understood_is_refused()
    {
        void Refused(string text, string part)
        {
            Assert.Null(SpecCheck.Parse(text, "my.txt", out var why));
            Assert.Contains(part, why);
            Assert.StartsWith("my.txt", why);
        }
        Refused("", "names no record");
        Refused("{ \"records\": [] }", "names no record");
        Refused("{ \"records\": [ { \"record\": \"A\", \"feilds\": {} } ] }", "unknown key \"feilds\"");
        Refused("[ { \"fields\": {} } ]", "record 1 has no \"record\"");
        Refused("[ { \"record\": \"A\", \"fields\": { \"Keywords\": { \"holds\": [] } } } ]", "needs at least one value");
        Refused("[ { \"record\": \"A\", \"fields\": { \"Name\": { \"is\": 1, \"holds\": 1 } } } ]", "either \"is\" or \"holds\"");
        Refused("[ { \"record\": \"A\", \"fields\": { \"Name\": { \"is\": 1, \"ignore\": \"case\" } } } ]", "not \"case\"");
        Refused("[ { \"record\": ", "isn't valid JSON");
        Refused("[ { \"record\": \"A\", \"fields\": { \"Name\": \"\\ud83d\" } } ]", "isn't valid JSON");
        Refused("[ { \"record\": \"A\", \"fields\": {}, \"fields\": {} } ]", "\"fields\" more than once");
        Refused("record\tfield\texpected\tcompare\nA\tB\tx\tholds\nA\tB\ty", "line 3 has another compare or ignore than line 2");
        Refused("record\ttype\tfield\texpected\nA\tMISC\tB\tx\nA\tWEAP\tB\ty\nA\t\tB\tz", "line 4 needs a type");
        Refused("record\tfield\nA\tName", "line 1 must name the columns");
        Refused("record\tfield\texpected\nA\tName", "line 2 has no \"expected\" column");
        Refused("record\tfield\texpected\nA\tName\tx\ty", "line 2 has 4 columns");
        Refused("record\tfield\texpected\n\tName\tx", "line 2 names no record");
        Refused("record\tfield\texpected\tcompare\nA\tName\tx\thas", "line 2: compare takes is or holds");
        var file = Path.Combine(game.Dir, "ansi.tsv");
        File.WriteAllBytes(file, [.. Encoding.ASCII.GetBytes("record\tfield\texpected\nA\tName\tCaf"), 0xE9]);
        Assert.Null(SpecCheck.Load(file, out var bad));
        Assert.Contains("isn't UTF-8", bad);
        Assert.Null(SpecCheck.Load(file + "x", out bad));
        Assert.Contains("can't be read", bad);
        File.WriteAllText(file, One("SP_Coin", "Value", "1"), Encoding.Unicode);
        Assert.NotNull(SpecCheck.Load(file, out _));
    }

    [Fact]
    public void Records_that_could_not_be_read_are_not_checked_never_missing()
    {
        var mod = game.Order.Plugins[^1].Mod;
        var lost = FormKey.Factory("000FFF:SpecMod.esm");
        SfModCheck.ReadRepair.Remember(mod, [], [lost]);
        try
        {
            var r = Run($$"""[ { "record": "{{lost}}" }, { "record": "SP_Lost" }, { "record": "000FFE:SpecMod.esm" }, { "record": "SP_Coin" } ]""");
            Assert.Equal([SpecStatus.NotChecked, SpecStatus.NotChecked, SpecStatus.Missing, SpecStatus.Matching], r.Records.Select(x => x.Status));
            Assert.Equal(2, r.ExitCode);
            Assert.Contains("not checked: 1 record of SpecMod.esm can't be read: 000FFF:SpecMod.esm", Report(r));
            Assert.Equal(2, Run("""[ { "record": "SP_Coin" } ]""").ExitCode);   // all match, but not all was read
            // the one with this EditorID and type may be the one that couldn't be read
            Assert.Equal(SpecStatus.NotChecked, Run("""[ { "record": "SP_Coin", "type": "WEAP" } ]""").Records[0].Status);
        }
        finally { SfModCheck.ReadRepair.Remember(mod, [], []); }
        // a master's copy that a partial form or a link needs
        var master = game.Order.Plugins[0].Mod;
        SfModCheck.ReadRepair.Remember(master, [], [game.Place, game.KeyA]);
        try
        {
            Assert.Equal(SpecStatus.NotChecked, Run($$"""[ { "record": "{{game.Place}}", "fields": { "Name": null } } ]""").Records[0].Status);
            var r = Run(One("SP_Coin", "Keywords", """ { "holds": "SP_KeyZ" } """));
            Assert.Equal(2, r.ExitCode);
            Assert.Contains($"the EditorID of {game.KeyA}, a record of SpecBase.esm that can't be read", Report(r));
        }
        finally { SfModCheck.ReadRepair.Remember(master, [], []); }
    }

    [Fact]
    public void A_text_without_its_string_table_is_not_checked_never_empty()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var b = Plugin.New("LocBase.esm", PluginStyle.Full, "test", "made-up base game");
        var place = b.Locations.AddNew("LB_Place");
        place.Name = "Mug";   // with its end byte as long as a string table's number
        b.MiscItems.AddNew("LB_Empty").Name = "\0\0\0";   // and this one is string number 0
        var noGap = new WriteOptions { GapCheck = false, FixEffects = false };
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, noGap);
        using (var g = new GameData(data))
        {
            var m = Plugin.New("LocMod.esm", PluginStyle.Light, "test", "made-up mod");
            var part = (Location)g.Open("LocBase.esm").ToImmutableLinkCache().ResolveAllContexts<ILocation, ILocationGetter>(place.FormKey).First().GetOrAddAsOverride(m);
            part.Name = null;
            part.MajorRecordFlagsRaw |= 0x4000;
            PluginWriter.Write(m, data, g, noGap);
        }
        var file = Path.Combine(data, "LocBase.esm");
        var bytes = File.ReadAllBytes(file);
        bytes[8] |= 0x80;   // localized, and there is no string table
        File.WriteAllBytes(file, bytes);
        var order = LoadOrderSetup.Build(data, new LoadOrderSetup.PluginOrder(["LocBase.esm", "LocMod.esm"], [], "test", true), []);
        try
        {
            foreach (var plugin in new[] { "LocBase.esm", "LocMod.esm" })   // LocMod.esm's partial form has LocBase.esm's name
                foreach (var value in new[] { "null", "\"Mug\"" })
                {
                    var r = SpecCheck.Run(new SpecCheckSettings(order.Plugins, plugin, SpecCheck.Parse(One("LB_Place", "Name", value), "spec", out _)!));
                    Assert.True(r.Records[0].Status == SpecStatus.NotChecked && r.ExitCode == 2, plugin + " " + value + "\n" + Report(r));
                    Assert.Contains("string tables", r.Records[0].Fields[0].Note);
                }
            // an empty text is number 0: no table has it, and it is a value like any other
            foreach (var (value, want) in new[] { ("null", SpecStatus.Matching), ("\"\"", SpecStatus.Matching), ("\"Mug\"", SpecStatus.Different) })
            {
                var r = SpecCheck.Run(new SpecCheckSettings(order.Plugins, "LocBase.esm", SpecCheck.Parse(One("LB_Empty", "Name", value), "spec", out _)!));
                Assert.True(r.Records[0].Status == want, value + "\n" + Report(r));
            }
        }
        finally { foreach (var p in order.Plugins) p.Mod.Dispose(); }
    }

    [Fact]
    public void Long_texts_show_where_they_part_and_long_lists_say_they_are_cut()
    {
        var text = Report(Run(One("SP_Menu", "Description", "\"Pick  a place.\\r\\n\\r\\nThen " + new string('x', 300) + "\"")));
        Assert.Contains("first difference at character 24 (--json shows both texts whole)", text);
        Assert.Contains("x...", text);
        text = Report(Run(One("SP_Coin", "Keywords", "[" + string.Join(",", Enumerable.Range(0, 9).Select(i => $"\"K{i}\"")) + "]")));
        Assert.Contains("not in the plugin: K0; K1; K2; K3; K4; ... and 4 more (--json lists them all)", text);
    }

    [Fact]
    public void Json_has_every_row()
    {
        var r = Run("""[ { "record": "SP_Coin", "fields": { "Value": 11, "Keywords": ["SP_KeyC"] } }, { "record": "SP_None" } ]""");
        using var doc = JsonDocument.Parse(SpecCheck.Json(r).ToJsonString());
        var root = JsonShape.Exactly(doc.RootElement, "root", "plugin:string", "spec:string", "records:array", "others:array", "matching:number",
            "different:number", "missing:number", "specErrors:number", "recordsNotChecked:number", "notChecked:array", "notes:array");
        var rec = JsonShape.Exactly(root.GetProperty("records")[0], "record", "record:string", "status:string", "note:string?", "formKey:string?", "editorId:string?", "type:string?", "fields:array");
        var field = JsonShape.Exactly(rec.GetProperty("fields")[0], "field", "field:string", "status:string", "compare:string", "expected:array", "actual:array?", "notInPlugin:array", "notInSpec:array", "note:string?");
        Assert.Equal(("different", "11", "10"), (field.GetProperty("status").GetString(), field.GetProperty("expected")[0].GetString(), field.GetProperty("actual")[0].GetString()));
        Assert.Equal("missing", root.GetProperty("records")[1].GetProperty("status").GetString());
        JsonShape.Exactly(root.GetProperty("others")[0], "other", "formKey:string", "editorId:string?", "type:string");
        Assert.Equal(r.Others.Count, root.GetProperty("others").GetArrayLength());
    }
}
