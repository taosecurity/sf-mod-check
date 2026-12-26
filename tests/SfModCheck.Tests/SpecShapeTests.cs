// sf-mod-check spec-check: the shape the spec asks for (one value, a list, some entries, nothing, one entry by number or by
// key) against the shape the plugin has. A script property's Data is one value in one kind of property and a list in
// another, so a property built with the wrong kind must never match. One case for each cell of the table.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public sealed class SpecShapeGame : Sandbox
{
    public readonly LoadOrderSetup Order;

    public SpecShapeGame()
    {
        var data = Sub("Data");
        var noGap = new WriteOptions { GapCheck = false, FixEffects = false };
        using (var g = new GameData(data))
        {
            var b = Plugin.New("ShBase.esm", PluginStyle.Full, "test", "made-up base game");
            PluginWriter.Write(b, data, g, noGap);
        }
        using (var g = new GameData(data))
        {
            g.Open("ShBase.esm");
            var m = Plugin.New("ShMod.esm", PluginStyle.Full, "test", "made-up mod");
            var kw = m.Keywords.AddNew("SH_Key");
            ScriptObjectProperty Key() { var o = new ScriptObjectProperty(); o.Object.SetTo(kw); return o; }
            var keys = new ScriptObjectListProperty { Name = "Keys", Objects = [Key()] };
            m.Quests.AddNew("SH_Quest").VirtualMachineAdapter = new QuestAdapter
            {
                Scripts =
                [
                    new ScriptEntry
                    {
                        Name = "Main",
                        Properties =
                        [
                            new ScriptStringProperty { Name = "One", Data = "B" }, new ScriptStringProperty { Name = "Empty", Data = "" },
                            new ScriptStringListProperty { Name = "List1", Data = ["B"] }, new ScriptStringListProperty { Name = "List2", Data = ["A", "B"] },
                            new ScriptStringListProperty { Name = "None", Data = [] }, keys,
                        ],
                    },
                    new ScriptEntry { Name = "Side", Properties = [new ScriptStringListProperty { Name = "List1", Data = ["C"] }] },
                    new ScriptEntry { Name = "Bare" },
                ],
            };
            // HNAM is a group of fields in the one action and a number in the other
            m.Quests.First().Scenes.Add(new Scene(m) { EditorID = "SH_Scene", Actions = [new DialogueSceneAction { AliasID = 0 }, new FxSceneAction { AliasID = 0, HNAM = 1.5f }] });
            m.Quests.AddNew("SH_NoScripts").VirtualMachineAdapter = new QuestAdapter();
            m.Spells.AddNew("SH_Spell").Type = Spell.SpellType.Spell;
            m.Npcs.AddNew("SH_Npc").Flags = Npc.Flag.Unique | Npc.Flag.Essential;
            m.Npcs.AddNew("SH_Plain");
            var mug = m.MiscItems.AddNew("SH_Mug");
            (mug.Value, mug.Model) = (9, new Model { File = "Meshes\\sh\\a.nif", LightLayer = 5 });
            PluginWriter.Write(m, data, g, noGap);
        }
        Order = LoadOrderSetup.Build(data, new LoadOrderSetup.PluginOrder(["ShBase.esm", "ShMod.esm"], [], "test", true), []);
    }

    public override void Dispose()
    {
        foreach (var p in Order.Plugins) p.Mod.Dispose();
        base.Dispose();
    }
}

public class SpecShapeTests(SpecShapeGame game) : IClassFixture<SpecShapeGame>
{
    SpecFieldRow Run(string text)
    {
        var spec = SpecCheck.Parse(text, "spec", out var why);
        Assert.True(spec != null, why);
        var rec = Assert.Single(SpecCheck.Run(new SpecCheckSettings(game.Order.Plugins, "ShMod.esm", spec!)).Records);
        var row = Assert.Single(rec.Fields);
        Assert.Equal(row.Status, rec.Status);
        return row;
    }

    SpecFieldRow Json(string record, string field, string value) => Run($$"""{ "records": [ { "record": "{{record}}", "fields": { "{{field}}": {{value}} } } ] }""");
    SpecFieldRow Table(string record, string field, string value) => Run($"record\tfield\texpected\n{record}\t{field}\t{value}\n");

    void Is(SpecStatus want, SpecFieldRow row) => Assert.True(want == row.Status, $"{row.Field} {string.Join("|", row.Expected)}: {row.Status}, {row.Note}, has {string.Join("|", row.Actual ?? [])}");

    static readonly string[] Shapes = ["One", "Empty", "List1", "List2", "None"];

    /// <summary>What the spec says, where (after Data), and for each shape of the plugin whether that matches.</summary>
    static readonly (string Name, string Value, string Pick, string Matches)[] Asks =
    [
        ("one value", "\"B\"", "", "One"),
        ("a line of a table", "B", "", "One List1"),
        ("an empty line of a table", "", "", "Empty None"),
        ("null", "null", "", "Empty None"),
        ("a list with one entry", "[\"B\"]", "", "List1"),
        ("a list with one empty entry", "[\"\"]", "", ""),
        ("a list with two entries", "[\"A\", \"B\"]", "", "List2"),
        ("a list with no entries", "[]", "", "None"),
        ("entries to hold", "{ \"holds\": [\"B\"] }", "", "List1 List2"),
        ("one entry to hold", "{ \"holds\": \"B\" }", "", "List1 List2"),
        ("the first entry", "\"B\"", "[0]", "List1"),
        ("the second entry", "\"B\"", "[1]", "List2"),
        ("an entry past the end", "\"B\"", "[999]", ""),
        ("an entry that is null", "null", "[0]", ""),
        ("an entry, as a list", "[\"B\"]", "[0]", ""),
        ("an entry, as entries to hold", "{ \"holds\": [\"B\"] }", "[0]", ""),
    ];

    public static TheoryData<string, string> Cells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var a in Asks) foreach (var s in Shapes) cells.Add(a.Name, s);
        return cells;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void What_the_spec_asks_for_matches_only_the_shape_it_names(string ask, string shape)
    {
        var (_, value, pick, matches) = Asks.Single(a => a.Name == ask);
        var field = $"VirtualMachineAdapter.Scripts[0].Properties[Name={shape}].Data{pick}";
        Is(matches.Split(' ').Contains(shape) ? SpecStatus.Matching : SpecStatus.Different, ask.Contains("table") ? Table("SH_Quest", field, value) : Json("SH_Quest", field, value));
    }

    const string P = "VirtualMachineAdapter.Scripts[0].Properties";

    [Theory]
    [InlineData(P + "[Name=One].Data[1]", "\"B\"", P + "[Name=One].Data is one value here, not a list, so there is no Data[1]")]
    [InlineData(P + "[Name=Empty].Data[1]", "\"B\"", "Data is one empty value here, not a list, so there is no Data[1]")]
    [InlineData(P + "[Name=One].Data", "[\"B\"]", "the field is one value here, not a list, and the spec has a list with 1 entry")]
    [InlineData(P + "[Name=One].Data", "{ \"holds\": [\"B\"] }", "the field is one value here, not a list, and the spec has entries that a list must hold")]
    [InlineData(P + "[Name=Empty].Data", "[]", "the field is one empty value here, not a list, and the spec has a list with 0 entries")]
    [InlineData(P + "[Name=List1].Data", "\"B\"", "the field is a list with 1 entry here, and the spec has one value")]
    [InlineData(P + "[Name=List1].Data[1]", "\"B\"", "the list has 1 entry")]
    [InlineData(P + "[Name=One].Objects[0].Object", "\"SH_Key\"", "has no Objects here (ScriptStringProperty)")]
    [InlineData(P + "[Name=Keys].Object", "\"SH_Key\"", "has no Object here (ScriptObjectListProperty)")]
    [InlineData("VirtualMachineAdapter.Scripts.Properties[1].Name", "[\"Empty\"]", "there is no VirtualMachineAdapter.Scripts.Properties[1] in 2 of the 3 lists")]
    [InlineData("VirtualMachineAdapter.Scripts.Properties[Name=Nope].Name", "[\"Nope\"]", "none of the 3 lists has it")]
    public void A_mismatch_of_shape_says_both_shapes(string field, string value, string note)
    {
        var row = Json("SH_Quest", field, value);
        Is(SpecStatus.Different, row);
        Assert.Contains(note, row.Note);
    }

    [Fact]
    public void A_pick_by_key_reaches_the_entries_that_have_the_value()
    {
        Is(SpecStatus.Matching, Json("SH_Quest", P + "[Name=Keys].Objects[Object=SH_Key].Alias", "-1"));
        Is(SpecStatus.Different, Json("SH_Quest", P + "[Name=Keys].Objects[Object=SH_Nope].Alias", "-1"));
        Is(SpecStatus.Different, Json("SH_Quest", P + "[Name=Keys].Objects[Object=SH_Key].Alias", "[-1]"));
        Is(SpecStatus.Different, Json("SH_Quest", "VirtualMachineAdapter.Scripts[Name=Nope].Name", "null"));
        // two entries have it, one in each script: together they are a list
        const string both = "VirtualMachineAdapter.Scripts.Properties[Name=List1].Name";
        Is(SpecStatus.Matching, Json("SH_Quest", both, "[\"List1\", \"List1\"]"));
        Is(SpecStatus.Different, Json("SH_Quest", both, "\"List1\""));
        Assert.EndsWith("there is no VirtualMachineAdapter.Scripts.Properties[0]", Json("SH_NoScripts", "VirtualMachineAdapter.Scripts.Properties[0].Name", "null").Note);
        // a key needs entries with parts
        Is(SpecStatus.SpecError, Json("SH_Quest", P + "[Name=List2].Data[Name=B]", "\"B\""));
    }

    [Fact]
    public void Several_lists_are_never_taken_for_one()
    {
        const string data = "VirtualMachineAdapter.Scripts.Properties[Name=List1].Data";
        var row = Json("SH_Quest", data, "[\"B\", \"C\"]");   // the same if both entries stood in the first list
        Is(SpecStatus.Different, row);
        Assert.Contains("is 2 lists in 2 entries of", row.Note);
        Is(SpecStatus.Matching, Json("SH_Quest", data, "{ \"holds\": [\"B\", \"C\"] }"));
        Is(SpecStatus.Different, Json("SH_Quest", data, "{ \"holds\": [\"D\"] }"));
        Is(SpecStatus.Matching, Json("SH_Quest", data + "[0]", "[\"B\", \"C\"]"));   // one entry of each
        Is(SpecStatus.Different, Json("SH_Quest", "VirtualMachineAdapter.Scripts.Properties.Name", "[\"One\", \"Empty\", \"List1\", \"List2\", \"None\", \"Keys\", \"List1\"]"));
        Is(SpecStatus.Matching, Json("SH_Quest", "VirtualMachineAdapter.Scripts.Name", "[\"Main\", \"Side\", \"Bare\"]"));
        Is(SpecStatus.Matching, Json("SH_Quest", "VirtualMachineAdapter.Scripts[Name=Bare].Properties.Name", "[]"));
    }

    [Theory]
    [InlineData("\"x\"", SpecStatus.SpecError)]
    [InlineData("[\"x\"]", SpecStatus.SpecError)]
    [InlineData("{ \"holds\": \"x\" }", SpecStatus.SpecError)]
    [InlineData("null", SpecStatus.Different)]
    [InlineData("[]", SpecStatus.Different)]
    public void A_group_of_fields_never_matches(string value, SpecStatus want)
    {
        Is(want, Json("SH_Mug", "Model", value));
        Is(want, Json("SH_Quest", "VirtualMachineAdapter.Scripts", value));
        Is(SpecStatus.SpecError, Json("SH_Mug", "Model[0].File", value));   // never a list
        Is(SpecStatus.SpecError, Json("SH_Mug", "Value[0]", value));
    }

    [Fact]
    public void A_group_where_another_kind_of_entry_has_one_value_is_different()
    {
        Is(SpecStatus.Matching, Json("SH_Scene", "Actions[1].HNAM", "1.5"));
        foreach (var value in new[] { "1.5", "[1.5]", "{ \"holds\": 1.5 }", "null", "[]" }) Is(SpecStatus.Different, Json("SH_Scene", "Actions[0].HNAM", value));
        Assert.Contains("is a group of fields here, and the spec has one value", Json("SH_Scene", "Actions[0].HNAM", "1.5").Note);
    }

    [Theory]
    [InlineData("\"Essential, Unique\"", true)]
    [InlineData("[\"Unique\", \"Essential\"]", true)]
    [InlineData("{ \"holds\": \"Unique\" }", true)]
    [InlineData("\"Unique\"", false)]
    [InlineData("[\"Unique\"]", false)]
    [InlineData("null", false)]
    [InlineData("[]", false)]
    public void Flags_are_one_value_and_a_list_of_names(string value, bool matches)
    {
        Is(matches ? SpecStatus.Matching : SpecStatus.Different, Json("SH_Npc", "Flags", value));
        Is(value is "null" or "[]" ? SpecStatus.Matching : SpecStatus.Different, Json("SH_Plain", "Flags", value));
    }

    [Fact]
    public void A_type_with_the_number_0_is_a_value()
    {
        Is(SpecStatus.Matching, Json("SH_Spell", "Type", "\"Spell\""));
        Is(SpecStatus.Matching, Json("SH_Spell", "Type", "0"));
        foreach (var no in new[] { "null", "[]", "\" \"", "\"Ability\"" }) Is(SpecStatus.Different, Json("SH_Spell", "Type", no));
        Assert.Equal(["Spell"], Json("SH_Spell", "Type", "null").Actual!);
    }
}
