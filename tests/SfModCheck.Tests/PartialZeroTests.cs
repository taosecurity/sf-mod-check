// A partial copy that sets a field to 0, false, an empty list or no link (0.44.0). `patch` took the earlier copy's value and ended RESULT: OK,
// and find, summary and conflict showed it too. Made-up plugins only; no game data.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class PartialZeroTests
{
    static MiscItem Item(FormKey key, string who) => new(key, StarfieldRelease.Starfield)
    {
        EditorID = "PZ_Item", Name = who == "A" ? "A" : "Base", Value = who == "Thin" ? 0 : 10, Weight = who == "Thin" ? 0 : 2,
        Keywords = who == "Thin" ? [] : [FormKey.Factory("000801:PdBase.esm").ToLink<IKeywordGetter>()],
    };

    static (string Out, string Err) Find(Sandbox s, params string[] args)
    {
        var (code, o, e) = ExeTests.RunSplit([.. args, "--data", Path.Combine(s.Dir, "Data"), "--plugins", Path.Combine(s.Dir, "Plugins.txt"), "--quiet"]);
        Assert.True(code == 0, o + e);
        return (o, e);
    }

    [Fact]
    public void Patch_and_find_take_a_price_of_0_that_a_partial_form_sets()
    {
        using var s = new Sandbox();
        var item = PartialDefaultFieldTests.PatchOf(s, m => m.MiscItems, Item, "EDID", "DATA");
        Assert.Equal((0, 0f, "A", 1), (item.Value, item.Weight, item.Name?.String, item.Keywords?.Count));
        var (o, _) = Find(s, "find", "PZ_Item", "--full");
        Assert.Matches(@"(?m)^ *Value: 0\r?$", o);
        Assert.Contains("PZ_Item", Find(s, "find", "--type", "MISC", "--where", "Value = 0").Out);
        Assert.Matches(@"(?m)^  the partial form in PdThin.esm sets: (?=.*\bValue\b)(?=.*\bWeight\b)(?!.*\bName\b)(?!.*\bKeywords\b).*$", o);
    }

    [Fact]
    public void Patch_keeps_a_price_that_a_partial_form_leaves_out()
    {
        using var s = new Sandbox();
        var item = PartialDefaultFieldTests.PatchOf(s, m => m.MiscItems, Item, "EDID");
        Assert.Equal((10, 2f, "A", 1), (item.Value, item.Weight, item.Name?.String, item.Keywords?.Count));
    }

    [Fact]
    public void Find_and_conflict_say_which_fields_a_partial_form_sets()
    {
        using var s = new Sandbox();
        PartialDefaultFieldTests.PatchOf(s, m => m.MiscItems, Item, "EDID");
        Assert.Contains("  the partial form in PdThin.esm sets: no field but its EditorID", Find(s, "find", "PZ_Item").Out);
        using (var json = JsonDocument.Parse(Find(s, "find", "PZ_Item", "--json").Out))
        {
            var form = Assert.Single(json.RootElement.GetProperty("matches")[0].GetProperty("partialForms").EnumerateArray());
            Assert.Equal(("PdThin.esm", "EditorID"), (form.GetProperty("plugin").GetString(), Assert.Single(form.GetProperty("sets").EnumerateArray()).GetString()));
        }
        var (_, report) = Conflict(s);
        Assert.Contains("## Partial forms of these records", report);
        Assert.Matches(@"\| PdThin\.esm \| MiscItem PZ.?_Item .* \| no field but its EditorID \|", report);
        Assert.Contains("partial-forms", File.ReadAllText(Path.Combine(s.Dir, "conflict", "report.html")));
        using var all = JsonDocument.Parse(File.ReadAllText(Path.Combine(s.Dir, "conflict", "conflicts.json")));
        Assert.Equal("PdThin.esm", Assert.Single(all.RootElement.GetProperty("partialForms").EnumerateArray()).GetProperty("plugin").GetString());
    }

    /// <summary>A model with a light layer and no mesh: the missing mesh isn't shown as an empty one.</summary>
    [Fact]
    public void Conflict_marks_the_parts_of_a_field_that_a_partial_form_leaves_out()
    {
        using var s = new Sandbox();
        PartialDefaultFieldTests.RunPatch(s, m => m.MiscItems, (key, who) => new MiscItem(key, StarfieldRelease.Starfield)
        { EditorID = "PZ_Cup", Name = who == "A" ? "A" : "Base", Model = new() { File = who == "A" ? "pz\\a.nif" : "pz\\base.nif", LightLayer = who == "Thin" ? 9u : 7u } }, "EDID", "FLLD");
        Assert.Contains("(the partial form leaves out Model.File)", Conflict(s).Report);
    }

    static (string Said, string Report) Conflict(Sandbox s)
    {
        var folder = Path.Combine(s.Dir, "conflict");
        var (code, o, e) = ExeTests.RunSplit(["conflict", "--data", Path.Combine(s.Dir, "Data"), "--plugins", Path.Combine(s.Dir, "Plugins.txt"), "--quiet", "--no-assets", "--out", folder]);
        Assert.True(code is 0 or 1, o + e);
        return (o + e, File.ReadAllText(Path.Combine(folder, "report.md")));
    }

    [Fact]
    public void Patch_takes_a_parent_that_a_partial_location_clears()
    {
        using var s = new Sandbox();
        var place = PartialDefaultFieldTests.PatchOf(s, m => m.Locations, (key, who) =>
        {
            var l = new Location(key, StarfieldRelease.Starfield) { EditorID = "PZ_Place", Name = who == "A" ? "A" : "Base" };
            l.ParentLocation.SetTo(who == "Thin" ? FormKey.Null : key);
            return l;
        }, "EDID", "PNAM");
        Assert.True(place.ParentLocation.IsNull);
        Assert.Equal("A", place.Name?.String);
    }

    /// <summary>An idle marker with the number of its animations and none of them: the library doesn't read the number.</summary>
    [Fact]
    public void Patch_leaves_out_a_record_when_the_file_does_not_say_whether_a_list_is_emptied()
    {
        using var s = new Sandbox();
        var (output, said) = PartialDefaultFieldTests.RunPatch(s, m => m.IdleMarkers, (key, who) => new IdleMarker(key, StarfieldRelease.Starfield)
        { EditorID = who == "A" ? "PZ_IdleA" : "PZ_Idle", Animations = [FormKey.Factory("000801:PdBase.esm").ToLink<IIdleAnimationGetter>()] }, "EDID", "IDLC");
        Assert.Contains("1 record not built, 1 to do by hand, 1 plugin not fully compared", said);
        Assert.Contains("it isn't known whether a partial form sets Animations: PdThin.esm has a partial form of this record, which has the list's count (IDLC)",
            File.ReadAllText(Path.Combine(output, "patch-report.md")).Replace("\\", ""));
        Assert.False(File.Exists(Path.Combine(output, "ConflictPatch.esm")));
        var (o, _) = Find(s, "find", "PZ_Idle");
        Assert.Contains("  the partial form in PdThin.esm sets: EditorID; not known whether it sets: Animations", o);
        using var json = JsonDocument.Parse(Find(s, "find", "PZ_Idle", "--json").Out);
        var form = json.RootElement.GetProperty("matches")[0].GetProperty("partialForms")[0];
        Assert.Equal("Animations", Assert.Single(form.GetProperty("inDoubt").EnumerateArray()).GetString());
    }

    /// <summary>One subrecord holds the value and the weight. The mod before the form gave the weight, which is 0 in the master, and the form writes the whole subrecord with a value of its own and the
    /// master's 0: the game has the 0, and the patch brings the mod's weight back.</summary>
    [Fact]
    public void A_0_of_the_masters_in_a_subrecord_with_a_changed_field_is_a_lost_change_that_patch_brings_back()
    {
        using var s = new Sandbox();
        var item = PartialDefaultFieldTests.PatchOf(s, m => m.MiscItems, (key, who) => new MiscItem(key, StarfieldRelease.Starfield)
        { EditorID = "PZ_Item", Value = who == "Thin" ? 20 : 10, Weight = who == "A" ? 5 : 0 }, "EDID", "DATA");
        Assert.Equal((20, 5f), (item.Value, item.Weight));
        Conflict(s);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(s.Dir, "conflict", "conflicts.json")));
        var lost = json.RootElement.GetProperty("lost").EnumerateArray().Single(l => l.GetProperty("Loser").GetString() == "PdA.esm" && l.GetProperty("Winner").GetString() == "PdThin.esm");
        Assert.Equal("Weight", Assert.Single(lost.GetProperty("Fields").EnumerateArray()).GetProperty("Field").GetString());
    }

    /// <summary>A package's PKCU has its template and the number of its data entries, and the library doesn't read the number.</summary>
    [Fact]
    public void Patch_leaves_out_a_package_whose_form_has_no_data_entries()
    {
        using var s = new Sandbox();
        var (output, said) = PartialDefaultFieldTests.RunPatch(s, m => m.Packages, (key, who) =>
        {
            var p = new Package(key, StarfieldRelease.Starfield) { EditorID = who == "A" ? "PZ_PackA" : "PZ_Pack", DataInputVersion = who == "Thin" ? 2 : 1 };
            if (who != "Thin") p.Data[0] = new PackageDataFloat { Name = "Radius", Data = 1.5f };
            return p;
        }, "EDID", "PKCU");
        NotBuilt(output, said, "Data: PdThin.esm has a partial form of this record, which has the list's count (PKCU) and none of its entries");
    }

    static void NotBuilt(string output, string said, string why)
    {
        Assert.Contains("1 record not built, 1 to do by hand, 1 plugin not fully compared", said);
        Assert.Contains("it isn't known whether a partial form sets " + why, File.ReadAllText(Path.Combine(output, "patch-report.md")).Replace("\\", ""));
        Assert.False(File.Exists(Path.Combine(output, "ConflictPatch.esm")));
    }

    /// <summary>A location has two fields that are stored as PRPS. A form with one of them alone may mean either, also when the earlier copies have just the first.</summary>
    [Fact]
    public void Patch_leaves_out_a_location_whose_form_has_one_of_two_property_lists()
    {
        using var s = new Sandbox();
        var (output, said) = PartialDefaultFieldTests.RunPatch(s, m => m.Locations, (key, who) => new Location(key, StarfieldRelease.Starfield)
        { EditorID = "PZ_Place", Name = who == "A" ? "A" : "Base", Properties = [new ObjectProperty { ActorValue = FormKey.Factory("000801:PdBase.esm").ToLink<IActorValueInformationGetter>(), Value = who == "Thin" ? 5 : 1 }] }, "EDID", "PRPS");
        NotBuilt(output, said, "Properties: the library that reads plugins has more than one field stored under the name PRPS");
        Assert.Contains("sets: EditorID; not known whether it sets: Properties, Properties2", Find(s, "find", "PZ_Place").Out);
        Assert.Matches(@"\| PdThin\.esm \| Location PZ.?_Place .* \| EditorID; not known whether it sets: Properties, Properties2 \|", Conflict(s).Report);
    }

    /// <summary>The flags of a world's parent without the parent: the library passes over them, also when the earlier copies have no parent.</summary>
    [Fact]
    public void Patch_leaves_out_a_worldspace_with_a_field_that_the_library_passes_over()
    {
        using var s = new Sandbox();
        var (output, said) = PartialDefaultFieldTests.RunPatch(s, m => m.Worldspaces, (key, who) =>
        {
            var w = new Worldspace(key, StarfieldRelease.Starfield) { EditorID = "PZ_World", Name = who == "A" ? "A" : "Base" };
            if (who == "Thin") w.Parent = new WorldspaceParent { Worldspace = key.ToLink<IWorldspaceGetter>(), Flags = (WorldspaceParent.Flag)1 };
            return w;
        }, "EDID", "PNAM");
        NotBuilt(output, said, "Parent: PdThin.esm has a partial form of this record that sets this field");
        Assert.Contains("sets: EditorID; not known whether it sets: Parent", Find(s, "find", "PZ_World").Out);
    }

    /// <summary>Two forms in doubt under a full copy, and a third case without it: each is named, and none counts as the same as its master's.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Conflict_names_each_form_in_doubt(bool under)
    {
        using var s = new Sandbox();
        PartialDefaultFieldTests.RunPatch(s, m => m.IdleMarkers, (key, who) => new IdleMarker(key, StarfieldRelease.Starfield)
        { EditorID = who == "A" ? "PZ_IdleA" : "PZ_Idle", Animations = [FormKey.Factory("000801:PdBase.esm").ToLink<IIdleAnimationGetter>()] }, "EDID", "IDLC");
        File.Copy(Path.Combine(s.Dir, "Data", "PdThin.esm"), Path.Combine(s.Dir, "Data", "PdThin2.esm"));
        File.WriteAllLines(Path.Combine(s.Dir, "Plugins.txt"), under ? ["*PdBase.esm", "*PdThin.esm", "*PdThin2.esm", "*PdA.esm"] : ["*PdBase.esm", "*PdA.esm", "*PdThin.esm", "*PdThin2.esm"]);
        Conflict(s);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(s.Dir, "conflict", "conflicts.json")));
        var copies = Assert.Single(json.RootElement.GetProperty("records").EnumerateArray()).GetProperty("copies").EnumerateArray();
        Assert.Equal("PdThin.esm PdThin2.esm", string.Join(" ", copies.Where(c => c.GetProperty("class").GetString() == "unclear").Select(c => c.GetProperty("plugin").GetString())));
        Assert.Empty(json.RootElement.GetProperty("itms").EnumerateArray());
    }

    /// <summary>The number in the header of a quest's or a topic's child group is no field of the record.</summary>
    [Fact]
    public void A_group_number_is_not_a_field_that_a_form_sets()
    {
        using var s = new Sandbox();
        static byte[] Rec(string sig, int flags, uint id, byte[] body) =>
            [.. System.Text.Encoding.ASCII.GetBytes(sig), .. BitConverter.GetBytes(body.Length), .. BitConverter.GetBytes(flags), .. BitConverter.GetBytes(id), 0, 0, 0, 0, 0x45, 2, 0, 0, .. body];
        static byte[] Group(int type, byte[] label, byte[] body) => [.. "GRUP"u8, .. BitConverter.GetBytes(24 + body.Length), .. label, .. BitConverter.GetBytes(type), 1, 0, 0, 0, 7, 0, 0, 0, .. body];
        byte[] id = [.. "EDID"u8, 4, 0, .. "X_X"u8, 0];
        const int Partial = SfModCheck.Conflict.FieldCompare.PartialFormFlag;
        var path = Path.Combine(s.Dir, "Pz.esm");
        File.WriteAllBytes(path, [.. Rec("TES4", 1, 0, [.. "HEDR"u8, 12, 0, .. BitConverter.GetBytes(0.96f), 1, 0, 0, 0, 0, 9, 0, 0]), .. Group(0, "QUST"u8.ToArray(), [.. Rec("QUST", Partial, 0x800, id),
            .. Group(10, BitConverter.GetBytes(0x800), [.. Rec("DIAL", Partial, 0x801, id), .. Group(7, BitConverter.GetBytes(0x801), Rec("INFO", 0, 0x802, id))])])]);
        using var mod = StarfieldMod.CreateFromBinaryOverlay(path, StarfieldRelease.Starfield);
        var quest = mod.Quests.Single();
        Assert.NotEqual(0, quest.Unknown + quest.DialogTopics.Single().Unknown);
        foreach (var r in new IMajorRecordGetter[] { quest, quest.DialogTopics.Single() }) Assert.Equal(("EditorID", ""), (string.Join(" ", PartialForm.Sets(r).Names), string.Join(" ", PartialForm.Sets(r).Unread)));
    }
}
