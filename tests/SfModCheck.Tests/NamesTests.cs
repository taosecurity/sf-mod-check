// The names that Mutagen 0.55.0 has wrong (Misread.cs, 0.38.1): every command shows the right one and takes it, and refuses the old one, on a
// made-up plugin with one record for each value. The names and numbers were written into these tests by hand from xEdit's public definitions
// (Core/wbDefinitionsSF1.pas, commit 08aa6f98) and the counts in NOTES.md; the tests don't read that file. NamesGameTests counts on the game's own.
using System.Text.RegularExpressions;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

/// <summary>NamAll.esm, and NamAll.esm of a year before in old, where every value is another.</summary>
public sealed class NamesGame : Sandbox
{
    public readonly string Data, Mod, Before;
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>What a record's field holds, and the names of that. Old: Mutagen's name for the same value (null: it has none, or the same).</summary>
    public sealed record Row(string Type, string Record, string Path, string Name, string? Old);

    public static readonly Row[] Rows =
    [
        .. new (string Name, string? Old)[] { ("None", "Loud"), ("Silent", "Normal"), ("Quiet", "Silent"), ("Normal", "VeryLoud"), ("Loud", "Quiet"), ("VeryLoud", null) }
            .Select((x, i) => new Row("DOOR", $"NAM_Door{i}", "SoundLevel", x.Name, x.Old)),
        new("ASPC", "NAM_Space", "DisableFlags", "3", "VeryLoud"), new("ASPC", "NAM_Space", "SoundDetectionLevel", "Quiet", "Silent"),
        new("LIGH", "NAM_Light1", "Flags", "CanBeCarried", null), new("LIGH", "NAM_Light4", "Flags", "OffByDefault", null),
        new("LIGH", "NAM_Light5", "Flags", "DisableSpecular", "OffByDefault"), new("LIGH", "NAM_Light6", "Flags", "DisableDistanceAttenuation", "DisableSpecular"),
        new("LIGH", "NAM_Light7", "Flags", "IsDirectSpotlight", "DisableDistanceAttenuation"), new("LIGH", "NAM_Light8", "Flags", "UsePbrValue", "IsDirectSpotlight"),
        new("LIGH", "NAM_Light9", "Flags", "FocusSpotlightBeam", "UsePbrValue"), new("LIGH", "NAM_Light12", "Flags", "ExternallyControlled", null),
        new("LIGH", "NAM_Light0", "Layer", "All", null),
        new("FACT", "NAM_Faction", "Flags", "IgnorePiracy, IgnoreSmuggling", "ReportCrimesByMembersAgainstMembers"),
        new("PACK", "NAM_Package", "Flags", "WeaponDrawnReady", null),
        new("STAT", "NAM_Static", "Model.Flags", "SupportModelOnlySwap", "HasFirstPersonModel"), new("STAT", "NAM_Static", "ObjectPaletteDefaults.FootprintSize", "None", null),
        .. new (int Slot, string Name, string? Old)[]
        {
            (-1, "None", null), (0, "HideHair", "HairTop"), (1, "1", "HairLong"), (2, "2", "FaceGenHead"), (3, "Body", null), (4, "4", "LeftHand"), (5, "5", "RightHand"),
            (6, "6", "TorsoUnderArmor"), (7, "7", "LeftArmUnderArmor"), (8, "8", "RightArmUnderArmor"), (9, "9", "LeftLegUnderArmor"), (10, "10", "RightLegUnderArmor"),
            (11, "11", "TorsoArmor"), (12, "12", "LeftArmArmor"), (13, "Misc1VisOnly", "RightArmArmor"), (14, "Misc2VisOnly", "LeftLegArmor"), (15, "Misc3VisOnly", "RightLegArmor"),
            (16, "Eyes", "Headband"), (17, "Beard", "Eyes"), (18, "Neuroamp", "Beard"), (19, "HideEar", "Mouth"), (20, "AddonRig", "Neck"), (21, "21", "Ring"),
            (22, "Chronomark", "Scalp"), (23, "Chronomark1", "Decapitation"), (24, "Chronomark2", "Unnamed54"), (25, "Chronomark3", "Unnamed55"), (26, "Eyepatch", "Unnamed56"),
            (27, "MorphBeard", "Unnamed57"), (28, "28", "Unnamed58"), (29, "Shield", null), (30, "30", "Pipboy"), (31, "31", "FX"),
        }.Select(x => new Row("RACE", $"NAM_Race{x.Slot + 1}", "ShieldBipedObject", x.Name, x.Old)),
        new("ARMA", "NAM_Addon59", "FirstPersonFlags", "SSMorphBeard", "FaceLights"), new("ARMA", "NAM_Addon63", "FirstPersonFlags", "FaceLights", null),
        new("ARMA", "NAM_Addon55", "FirstPersonFlags", "36028797018963968", "SSMorphBeard"),
        new("PROJ", "NAM_Projectile", "UpperFlags", "5", null),
        new("QUST", "NAM_Quest", "Aliases[1].Flags", "Optional, 0x800000", null), new("QUST", "NAM_Quest", "Aliases[0].Flags", "Optional, IsCompanion", null),
        new("CELL", "NAM_Cell", "Lighting.GravityScale", "0.38", null),
        new("LCTN", "NAM_Place", "AddedEnablePointReferences[0].Ref", "000A01:NamAll.esm", null), new("LCTN", "NAM_Place", "AddedEnablePointReferences[0].EnableParent", "000A02:NamAll.esm", null),
        new("WEAP", "NAM_Weapon", "ObjectTemplates[1].ParentCombinationIndex", "7", null),
        new("NAVM", "NAM_Mesh", "NavmeshGeometry.GridSquareSize", "12.5, 6.25", null),
        new("REFR", "NAM_Lamp", "Lighting.InnerFOV", "-60", null),
        // 0.43.0, from the boxes seen in the Creation Kit on 2026-12-28
        new("KEYM", "NAM_Key0", "Flags", "0", "AllowQuestItemCrafting"), new("KEYM", "NAM_Key1", "Flags", "AllowQuestItemCrafting", "NonInstancedKey"),
        new("KEYM", "NAM_Key2", "Flags", "NonInstancedKey", null), new("KEYM", "NAM_Key3", "Flags", "AllowQuestItemCrafting, NonInstancedKey", null),
        new("SCEN", "NAM_Scene", "Actors[0].Flags", "NoPlayerActivation", null), new("SCEN", "NAM_Scene", "Actors[1].Flags", "Optional", null),
        new("SCEN", "NAM_Scene", "Actors[2].Flags", "CanBeRemoved", "RunOnlyScenePackages"), new("SCEN", "NAM_Scene", "Actors[3].Flags", "RunOnlyScenePackages", "NoCommandState"),
        new("SCEN", "NAM_Scene", "Actors[4].Flags", "NoCommandState", null),
    ];

    public NamesGame()
    {
        Data = Sub("Data");
        Mod = Write(Data, 0);
        Before = Write(Sub("old"), 1);
    }

    string Write(string dir, int off)
    {
        var m = Plugin.New("NamAll.esm", PluginStyle.Full, "test", "made-up plugin");
        for (int i = 0; i < 6; i++) m.Doors.AddNew($"NAM_Door{i}").SoundLevel = (SoundLevel)((i + off) % 6);
        var space = m.AcousticSpaces.AddNew("NAM_Space");
        (space.SoundDetectionLevel, space.DisableFlags) = ((SoundLevel)(2 + off), (SoundLevel)(3 + off));
        foreach (var bit in new[] { 0, 1, 4, 5, 6, 7, 8, 9, 12 })
        {
            var light = m.Lights.AddNew($"NAM_Light{bit}");
            (light.Flags, light.Layer) = ((Light.Flag)((bit == 0 ? 0 : 1 << bit) | off << 10), (Light.LightLayer)(15 - off));
        }
        m.Factions.AddNew("NAM_Faction").Flags = (Faction.FactionFlag)(off == 0 ? 0x30000 : 0x40000);
        m.Packages.AddNew("NAM_Package").Flags = (Package.Flag)(off == 0 ? 0x20000000 : 0x1312D00);
        var stat = m.Statics.AddNew("NAM_Static");
        stat.Model = new Model { File = "a.nif", Flags = (Model.Flag)(2 >> off) };
        stat.ObjectPaletteDefaults = new ObjectPaletteDefaults { FootprintSize = (ObjectPaletteDefaults.FootprintSizes)(5 - off) };
        for (int slot = -1; slot < 32; slot++)
        {
            var race = m.Races.AddNew($"NAM_Race{slot + 1}");
            race.ShieldBipedObject = (BipedObject)(slot + off);
            if (slot > 0) race.BipedObjects[(BipedObject)slot] = new BipedObjectData { Name = $"slot {slot + off}" };
        }
        foreach (var bit in new[] { 55, 59, 63 }) m.ArmorAddons.AddNew($"NAM_Addon{bit}").FirstPersonFlags = (FirstPersonFlag)(1UL << (bit - off));
        m.Projectiles.AddNew("NAM_Projectile").Type = (Projectile.TypeEnum)(5 + off);
        var quest = m.Quests.AddNew("NAM_Quest");
        quest.Aliases = [new QuestReferenceAlias { ID = 0, Name = "someone", Flags = (AQuestAlias.Flag)(0x800002 + off) }, new QuestLocationAlias { ID = 1, Name = "somewhere", Flags = (AQuestAlias.Flag)(0x800002 + off) }];
        quest.UnusedConditions = [new ConditionFloat { Data = new GetIsIDConditionData(), ComparisonValue = 1 + off }];
        quest.Scenes.Add(new Scene(m)
        {
            EditorID = "NAM_Scene", Quest = quest.ToNullableLink<IQuestGetter>(),
            Actors = [.. Enumerable.Range(0, 5).Select(i => new SceneActor { ID = (uint)i, Flags = (SceneActor.Flag)(1 << i << off) })],
        });
        for (int i = 0; i < 4; i++) m.Keys.AddNew($"NAM_Key{i}").Flags = (Key.Flag)(i ^ off);
        FormLink<IPlacedGetter> Ref(uint id) => new(new FormKey(m.ModKey, id));
        var place = m.Locations.AddNew("NAM_Place");
        place.AddedEnablePointReferences = [new LocationCellEnablePoint { Actor = Ref(0xA01 + (uint)off), Ref = Ref(0xA02 + (uint)off) }];
        var weapon = m.Weapons.AddNew("NAM_Weapon");
        weapon.ObjectTemplates = [new ObjectTemplate<Weapon.Property>(), new ObjectTemplate<Weapon.Property> { AddonIndex = (short)(7 + off) }];
        var bulb = m.Lights.AddNew("NAM_Bulb");
        var cell = new Cell(m) { EditorID = "NAM_Cell", Flags = Cell.Flag.IsInteriorCell, Lighting = new CellLighting { DirectionalFade = 0.38f + off } };
        cell.Temporary.Add(new PlacedObject(new FormKey(m.ModKey, 0xA01), StarfieldRelease.Starfield) { EditorID = "NAM_Lamp", Base = bulb.ToLink<IPlaceableObjectGetter>(), Lighting = new PlacedObjectLighting { NearClip = -60 - off } });
        cell.Temporary.Add(new PlacedObject(new FormKey(m.ModKey, 0xA02), StarfieldRelease.Starfield) { EditorID = "NAM_Other", Base = bulb.ToLink<IPlaceableObjectGetter>() });
        cell.Temporary.Add(new PlacedObject(new FormKey(m.ModKey, 0xA03), StarfieldRelease.Starfield) { EditorID = "NAM_Third", Base = bulb.ToLink<IPlaceableObjectGetter>() });
        cell.NavigationMeshes.Add(new NavigationMesh(m)
        {
            EditorID = "NAM_Mesh",
            NavmeshGeometry = new NavmeshGeometry { Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell.FormKey) }, Vertices = [new NavmeshVertex()], GridMaxDistance = new P2Float(12.5f + off, 6.25f) },
        });
        m.Cells.Add(new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }] });
        using var g = new GameData(dir);
        PluginWriter.Write(m, dir, g, NoGap);
        return Path.Combine(dir, "NamAll.esm");
    }

    public string Find(params string[] args) { var (_, o, e) = ExeTests.RunSplit(["find", .. args, "--plugin", Mod, "--data", Data]); return (o + e).Replace("\r\n", "\n"); }

    /// <summary>A record and a field as --where takes them: a list's entry can't be named there.</summary>
    public string Where(Row r, string op, string value) => Find("--type", r.Type, "--where", $"EditorID = {r.Record}", "--where", $"{Regex.Replace(r.Path, @"\[\d\]", "")} {op} {value}");
}

public class NamesTests(NamesGame game) : IClassFixture<NamesGame>
{
    [Theory, InlineData(0, "NAM_Door0 SoundLevel None"), InlineData(67, "NAM_Key1 Flags"), InlineData(68, "NAM_Key2 Flags")]
    public void Find_takes_the_right_name(int n, string _) => Assert.Contains("RESULT: FOUND 1 ", game.Where(NamesGame.Rows[n], "=", NamesGame.Rows[n].Name));

    [Theory]
    [InlineData("DOOR"), InlineData("KEYM"), InlineData("SCEN")]
    public void Find_shows_the_right_names(string type)
    {
        foreach (var field in NamesGame.Rows.Where(r => r.Type == type).GroupBy(r => Regex.Replace(r.Path, @"\[\d\]", "")))
        {
            var table = game.Find("--type", type, "--fields", field.Key, "--tsv");
            foreach (var r in field) Assert.Matches($@"(?m)\b{r.Record}\t(.*\t)?([^\t]*[\[;] ?)?{Regex.Escape(r.Name)}[\];\t\n]", table);
            // --full gives one plain number when a bit has no name
            var one = field.First();
            var (value, full) = (Regex.Escape(one.Name.Replace("Optional, 0x800000", "8388610")), game.Find(one.Record, "--full"));
            Assert.Matches($@"(?m)^ *{field.Key.Split('.')[^1]}: ({value}|.*\[{value}\])$", full);
        }
    }

    [Theory, InlineData(0, "NAM_Door0 SoundLevel, the old name means another value"), InlineData(19, "NAM_Static Model.Flags, the old name is refused"),
        InlineData(66, "NAM_Key0 Flags"), InlineData(67, "NAM_Key1 Flags, the old name means another value")]
    public void The_old_name_is_refused_or_means_another_value(int n, string _)
    {
        var r = NamesGame.Rows[n];
        var o = game.Where(r, "=", r.Old!);
        Assert.True(o.Contains("RESULT: NOT FOUND") == Moved.Contains((r.Type, r.Old!)), o);
        if (o.Contains("RESULT: NOT FOUND")) return;
        Assert.Contains(r.Old!, o);
        Assert.Contains("since 0.38.1", o);
        if (r.Type != "FACT" && r.Path != "DisableFlags") Assert.Contains(int.TryParse(r.Name, out int number) ? $"for the value {number}, which is shown as that number" : $"which is {r.Name}", o);
    }

    /// <summary>The names that Mutagen has on one value and the game's own numbers on another: they are taken, and mean the other one.</summary>
    static readonly HashSet<(string, string)> Moved =
    [
        ("DOOR", "Loud"), ("DOOR", "Normal"), ("DOOR", "Silent"), ("DOOR", "VeryLoud"), ("DOOR", "Quiet"), ("ASPC", "Silent"),
        ("LIGH", "OffByDefault"), ("LIGH", "DisableSpecular"), ("LIGH", "DisableDistanceAttenuation"), ("LIGH", "IsDirectSpotlight"), ("LIGH", "UsePbrValue"),
        ("RACE", "Eyes"), ("RACE", "Beard"), ("ARMA", "FaceLights"), ("ARMA", "SSMorphBeard"), ("KEYM", "AllowQuestItemCrafting"), ("KEYM", "NonInstancedKey"),
        ("SCEN", "RunOnlyScenePackages"), ("SCEN", "NoCommandState"),
    ];

    static string Json(string s) => System.Text.Json.JsonSerializer.Serialize(s);

    [Fact]
    public void Spec_check_takes_the_right_names_and_not_the_old_ones()
    {
        string Check(Func<NamesGame.Row, string?> value, string more = "")
        {
            var spec = Path.Combine(game.Dir, $"{Guid.NewGuid():N}.json");
            File.WriteAllText(spec, "{ \"records\": [" + string.Join(",\n", NamesGame.Rows.Where(r => value(r) != null).Select(r => $"{{ \"record\": \"{r.Record}\", \"fields\": {{ {Json(r.Path)}: {Json(value(r)!)} }} }}")) + more + "] }");
            return ExeTests.RunSplit("spec-check", game.Mod, spec, "--data", game.Data, "--json").Stdout;
        }
        static List<string> States(string json) => System.Text.Json.Nodes.JsonNode.Parse(json)!["records"]!.AsArray().Select(r => r!["status"]!.ToString()).ToList();
        var right = Check(r => r.Name);
        Assert.True(States(right).All(s => s == "matching"), right);
        var wrong = Check(r => r.Old);
        Assert.True(States(wrong).All(s => s != "matching"), wrong);
        Assert.Contains("the name HairTop isn", wrong);
        Assert.Contains("which is SupportModelOnlySwap", wrong);
    }

    [Theory]
    [InlineData("FACT", "Flags", "ReportCrimesByMembersAgainstMembers", "The name belongs to 0x40000")]
    [InlineData("PACK", "Flags", "WearSleepOutfit", "0x20000000, is WeaponDrawnReady")]
    [InlineData("STAT", "Model.Flags", "HasFirstPersonModel", "0x2, which is SupportModelOnlySwap")]
    [InlineData("RACE", "BodyBipedObject", "Pipboy", "for the value 30, which is shown as that number")]
    [InlineData("ASPC", "DisableFlags", "Loud", "DisableFlags is a number since 0.38.1")]
    public void A_name_that_is_not_used_any_more_is_refused_with_what_to_use(string type, string field, string old, string say)
    {
        foreach (var op in new[] { "=", "!=", "~" })
        {
            var o = game.Find("--type", type, "--where", $"{field} {op} {old}");
            Assert.Contains(say, o);
            Assert.DoesNotContain("FOUND", o);
        }
    }

    [Theory]
    [InlineData("CELL", "Lighting.DirectionalFade", "GravityScale")]
    [InlineData("PROJ", "Type", "UpperFlags")]
    [InlineData("REFR", "Lighting.NearClip", "InnerFOV")]
    public void A_field_has_the_right_name_everywhere_and_the_old_one_is_refused(string type, string old, string now)
    {
        var leaf = old.Split('.')[^1];
        var path = old[..^leaf.Length] + now;
        var record = NamesGame.Rows.First(r => r.Type == type).Record;
        var said = $"the field {leaf} is named {now} since 0.38.1";
        Assert.Contains(said, game.Find("--type", type, "--where", $"{old} exists"));
        Assert.Contains(said, game.Find("--type", type, "--fields", old));
        Assert.Contains(path, game.Find("--type", type, "--fields", path, "--tsv").Split('\n')[^4..^1].Concat(game.Find("--type", type, "--fields", path, "--json").Split('\n')).First(l => l.Contains(path)));
        foreach (var o in new[] { game.Find(record, "--full"), game.Find(record, "--full", "--json"), ExeTests.RunSplit("diff", game.Before, game.Mod, "--data", game.Data).Stdout })
        {
            Assert.Matches($@"\b{now}\b", o);
            Assert.DoesNotMatch($@"\b{(leaf == "Type" ? "Type: (Beam|5)" : leaf)}\b", leaf == "NearClip" ? o.Replace("  NearClip", "") : o);
        }
        var spec = Path.Combine(game.Dir, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(spec, $$"""{ "records": [ { "record": "{{record}}", "fields": { "{{old}}": "1" } } ] }""");
        Assert.Contains(said, ExeTests.RunSplit("spec-check", game.Mod, spec, "--data", game.Data).Stdout);
    }

    // the first link's name was the second one's: it is taken, and means the other link
    [Fact]
    public void Ref_is_the_reference_that_has_the_enable_parent()
    {
        Assert.Contains("RESULT: FOUND 1 ", game.Find("--type", "LCTN", "--where", "AddedEnablePointReferences.Ref = NAM_Lamp"));
        Assert.Contains("RESULT: NOT FOUND", game.Find("--type", "LCTN", "--where", "AddedEnablePointReferences.Ref = NAM_Other"));
    }

    // LTMP and LIGH have fields of the same names, which are right there
    [Fact]
    public void The_same_name_in_another_record_stays()
    {
        Assert.Contains("DirectionalFade", game.Find("--type", "LGTM", "--where", "Data.Nothing exists") + game.Find("--type", "LGTM", "--where", "Nothing exists"));
        Assert.Contains("RESULT: ", game.Find("--type", "LIGH", "--where", "NearClip exists"));
        Assert.Contains("RESULT: ", game.Find("--type", "ARMO", "--where", "Armatures.AddonIndex exists"));
    }

    [Fact]
    public void A_companion_flag_is_a_reference_aliass_only()
    {
        Assert.Contains("RESULT: FOUND 1 ", game.Find("--type", "QUST", "--where", "Aliases.Flags has IsCompanion"));
        Assert.Contains("RESULT: FOUND 1 ", game.Find("--type", "QUST", "--where", "Aliases.Flags has Optional"));
        var spec = Path.Combine(game.Dir, "alias.json");
        File.WriteAllText(spec, """{ "records": [ { "record": "NAM_Quest", "fields": { "Aliases[Name=somewhere].Flags": { "holds": ["IsCompanion"] } } } ] }""");
        Assert.Contains("a location alias has no flag IsCompanion", ExeTests.RunSplit("spec-check", game.Mod, spec, "--data", game.Data).Stdout);
    }

    [Fact]
    public void A_races_list_of_slots_has_the_right_names_too()
    {
        var o = game.Find("NAM_Race18", "--full");
        foreach (var (at, slot) in new[] { (0, "HideHair"), (4, "4"), (16, "Eyes"), (17, "Beard"), (18, "Neuroamp") }) Assert.Matches($@"\[{at}\]:\s+Key: {slot}\s", o);
    }

    /// <summary>Right and wrong flag names in one text: the wrong one is the one that is spoken of, and two right ones find the light with both.</summary>
    [Fact]
    public void Several_flags_in_one_text()
    {
        Assert.Contains("HasFirstPersonModel isn't used", game.Find("--type", "STAT", "--where", "Model.Flags = HasFaceBonesModel, HasFirstPersonModel"));
        Assert.Contains("RESULT: FOUND 1 ", game.Find("--type", "FACT", "--where", "Flags = IgnoreSmuggling, IgnorePiracy"));
        Assert.Contains("RESULT: NOT FOUND", game.Find("--type", "LIGH", "--where", "Flags = OffByDefault, DisableSpecular"));
    }

    [Fact]
    public void Diff_has_the_names_of_both_values()
    {
        var o = ExeTests.RunSplit("diff", game.Before, game.Mod, "--data", game.Data).Stdout;
        foreach (var line in new[] { "SoundLevel: changed: Silent -> None", "SoundLevel: changed: None -> VeryLoud", "Layer: changed: 14 -> All", "Flags: changed: 262144 -> IgnorePiracy, IgnoreSmuggling",
                     "Model.Flags: changed: HasFaceBonesModel -> SupportModelOnlySwap", "ObjectPaletteDefaults.FootprintSize: changed: 4 -> None", "ShieldBipedObject: changed: Neuroamp -> Beard",
                     "UpperFlags: changed: 6 -> 5", "Lighting.GravityScale: changed: 1.38 -> 0.38" })
            Assert.Contains(line, o);
    }

    /// <summary>--renamed is from another branch than the names: the paths, a list entry's label and the members of a whole entry.</summary>
    [Fact]
    public void Diff_renamed_has_the_names_of_both_values()
    {
        var o = ExeTests.RunSplit("diff", game.Before, game.Mod, "--data", game.Data, "--renamed", "--max", "0").Stdout.Replace("\r", "");
        foreach (var line in new[] { "SoundLevel: Silent -> None", "Layer: 14 -> All", "Model.Flags: HasFaceBonesModel -> SupportModelOnlySwap", "ShieldBipedObject: Neuroamp -> Beard", "UpperFlags: 6 -> 5",
                     "Lighting.GravityScale: 1.38 -> 0.38", "Lighting.InnerFOV: -61 -> -60", "NavmeshGeometry.GridSquareSize.x: 13.5 -> 12.5", "StoryManagerConditions[0].ComparisonValue: 2 -> 1",
                     "ObjectTemplates[1].ParentCombinationIndex: 8 -> 7", "AddedEnablePointReferences[Ref 000A01:NamAll.esm NAM_Lamp]: added LocationCellEnablePoint{Ref=000A01:NamAll.esm NAM_Lamp, EnableParent=000A02:NamAll.esm NAM_Other, " })
            Assert.Contains("\n    " + line, o);
        Assert.DoesNotMatch(@"\b(DirectionalFade|NearClip|GridMaxDistance|UnusedConditions|AddonIndex|Actor|Type)\b", o);
    }

    [Fact]
    public void Conflict_and_patch_have_the_names_and_a_pick_takes_the_right_one()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        using var g = new GameData(data);
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        var shot = b.Projectiles.AddNew("NAM_Shot");
        var door = b.Doors.AddNew("NAM_Door");
        door.SoundLevel = (SoundLevel)1;
        PluginWriter.Write(b, data, g, new() { GapCheck = false, FixEffects = false });
        foreach (var (name, type, level) in new[] { ("ModA.esm", 1, 2), ("ModB.esm", 4, 4) })
        {
            var m = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            m.Projectiles.GetOrAddAsOverride(g.Open("Base.esm").Projectiles.First()).Type = (Projectile.TypeEnum)type;
            m.Doors.GetOrAddAsOverride(g.Open("Base.esm").Doors.First()).SoundLevel = (SoundLevel)level;
            PluginWriter.Write(m, data, g, new() { GapCheck = false, FixEffects = false });
        }
        var list = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllText(list, "*Base.esm\n*ModA.esm\n*ModB.esm\n");
        string Run(string command, string outDir, params string[] more)
        {
            var (_, o, e) = ExeTests.RunSplit([command, "--plugins", list, "--data", data, "--out", Path.Combine(s.Dir, outDir), .. more]);
            return o + e + string.Concat(Directory.EnumerateFiles(Path.Combine(s.Dir, outDir)).Where(f => !f.EndsWith(".esm")).Select(File.ReadAllText));
        }
        foreach (var text in new[] { Run("conflict", "c", "--no-assets"), Run("patch", "p") })
        {
            Assert.Contains("UpperFlags", text);
            Assert.Contains("from Silent to Quiet", text);
            foreach (var old in new[] { "Missile", "Beam", "Lobber" }) Assert.DoesNotContain(old, text);
        }
        Assert.Contains($"was not used: the field Type is named UpperFlags since 0.38.1", Run("patch", "p", "--pick", $"{shot.FormKey}:Type=ModA.esm").Replace("**", ""));
        Assert.Contains("UpperFlags from ModA.esm: picked with --pick", Run("patch", "p", "--pick", $"{shot.FormKey}:UpperFlags=ModA.esm", "--pick", $"{door.FormKey}:SoundLevel=ModA.esm"));
        using var made = new GameData(data, [Path.Combine(s.Dir, "p")]);
        Assert.Equal((1, 2), ((int)made.Open("ConflictPatch.esm").Projectiles.First().Type, (int)made.Open("ConflictPatch.esm").Doors.First().SoundLevel!));
    }

    /// <summary>--compare is from another branch than the names: the list field, an entry's values and the parts of a whole entry.</summary>
    [Fact]
    public void Find_compare_has_the_names_and_refuses_an_old_one()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var m = Plugin.New("NamTwo.esm", PluginStyle.Full, "test", "made-up plugin");
        FormLink<IPlacedGetter> Ref(uint id) => new(new FormKey(m.ModKey, id));
        for (int i = 0; i < 2; i++)
        {
            m.Quests.AddNew($"NAM_Quest{i}").UnusedConditions = [new ConditionFloat { Data = new GetIsIDConditionData(), ComparisonValue = 1 + i }];
            m.Weapons.AddNew($"NAM_Weapon{i}").ObjectTemplates = [new ObjectTemplate<Weapon.Property> { AddonIndex = (short)(7 + i) }];
            m.Locations.AddNew($"NAM_Place{i}").AddedEnablePointReferences = [new LocationCellEnablePoint { Actor = Ref(0xA01), Ref = Ref(0xA02 + (uint)i) }];
        }
        using (var g = new GameData(data)) PluginWriter.Write(m, data, g, new() { GapCheck = false, FixEffects = false });
        string Compare(string record, string field)
        {
            var (_, o, e) = ExeTests.RunSplit("find", $"NAM_{record}0", "--compare", $"NAM_{record}1", "--field", field, "--plugin", Path.Combine(data, "NamTwo.esm"), "--data", data);
            return o + e;
        }
        Assert.Contains("NAM_Quest0 [000800:NamTwo.esm], StoryManagerConditions in NamTwo.esm", Compare("Quest", "storymanagerconditions"));
        var old = Compare("Quest", "UnusedConditions");
        Assert.Contains("the field UnusedConditions is named StoryManagerConditions since 0.38.1", old);
        Assert.Matches("its list fields are .*StoryManagerConditions", old);
        var (weapons, places) = (Compare("Weapon", "ObjectTemplates"), Compare("Place", "AddedEnablePointReferences"));
        Assert.Contains("ParentCombinationIndex 7", weapons);
        Assert.Contains("ParentCombinationIndex 8", weapons);
        Assert.DoesNotContain("AddonIndex", weapons);
        Assert.Contains("EnableParent [000A02:NamTwo.esm]", places);
        Assert.DoesNotMatch(@"\bRef\b", places);
    }

    // ---- the correction tables ----

    static readonly Dictionary<Type, string> Changed = new()
    {
        // every name whose number differs between Mutagen's set and ours: "name old new", - where a set has no such name
        [typeof(Scene.Flag)] = "",
        [typeof(DialogResponses.SubtitlePriorityLevel)] = "",
        [typeof(LockData.Flag)] = "",
        [typeof(SoundLevel)] = "Loud 0 4, None - 0, Normal 1 3, Quiet 4 2, Silent 2 1, VeryLoud 3 5",
        [typeof(Light.Flag)] = "DisableDistanceAttenuation 128 64, DisableSpecular 64 32, ExternallyControlled 8192 4096, FocusSpotlightBeam 1024 512, IsDirectSpotlight 256 128, OffByDefault 32 16, UsePbrValue 512 256",
        [typeof(Light.LightLayer)] = "All 16 15",
        [typeof(Faction.FactionFlag)] = "ReportCrimesByMembersAgainstMembers 196608 -",
        [typeof(Package.Flag)] = "WeaponDrawnReady - 536870912, WearSleepOutfit 20000000 -",
        [typeof(Model.Flag)] = "HasFirstPersonModel 2 -, SupportModelOnlySwap - 2",
        [typeof(BipedObject)] = "AddonRig - 20, Beard 18 17, Chronomark - 22, Chronomark1 - 23, Chronomark2 - 24, Chronomark3 - 25, Decapitation 23 -, Eyepatch - 26, Eyes 17 16, FX 31 -, FaceGenHead 2 -, HairLong 1 -, HairTop 0 -, "
            + "Headband 16 -, HideEar - 19, HideHair - 0, LeftArmArmor 12 -, LeftArmUnderArmor 7 -, LeftHand 4 -, LeftLegArmor 14 -, LeftLegUnderArmor 9 -, Misc1VisOnly - 13, Misc2VisOnly - 14, Misc3VisOnly - 15, "
            + "MorphBeard - 27, Mouth 19 -, Neck 20 -, Neuroamp - 18, Pipboy 30 -, RightArmArmor 13 -, RightArmUnderArmor 8 -, RightHand 5 -, RightLegArmor 15 -, RightLegUnderArmor 10 -, Ring 21 -, Scalp 22 -, "
            + "TorsoArmor 11 -, TorsoUnderArmor 6 -, Unnamed54 24 -, Unnamed55 25 -, Unnamed56 26 -, Unnamed57 27 -, Unnamed58 28 -",
        [typeof(FirstPersonFlag)] = "FaceLights 576460752303423488 9223372036854775808, SSMorphBeard 36028797018963968 576460752303423488",
        [typeof(ObjectPaletteDefaults.FootprintSizes)] = "None 4 5",
        [typeof(SceneActor.Flag)] = "CanBeRemoved - 4, NoCommandState 8 16, RunOnlyScenePackages 4 8", [typeof(Key.Flag)] = "AllowQuestItemCrafting 0 1, NonInstancedKey 1 2",
    };

    static Dictionary<string, string> Numbers(Type t) => Enum.GetNames(t).ToDictionary(n => n, n => ((Enum)Enum.Parse(t, n)).ToString("D"), StringComparer.Ordinal);

    /// <summary>Every name of Mutagen's that isn't corrected here is the same in both sets, so a new Mutagen that renames or renumbers one of them,
    /// or corrects it, fails this test.</summary>
    [Fact]
    public void Each_set_differs_from_Mutagens_only_by_the_corrections_listed_here()
    {
        Assert.Equal(Changed.Keys.Select(t => t.FullName).Order(), Misread.Sets.Keys.Select(t => t.FullName).Order());
        foreach (var (theirs, ours) in Misread.Sets)
        {
            if (Changed[theirs].Length == 0) continue;   // the three sets of module M20, which MisreadTests has
            var (a, b) = (Numbers(theirs), Numbers(ours));
            var differ = a.Keys.Union(b.Keys).Where(n => a.GetValueOrDefault(n) != b.GetValueOrDefault(n)).Order(StringComparer.Ordinal).Select(n => $"{n} {a.GetValueOrDefault(n, "-")} {b.GetValueOrDefault(n, "-")}");
            Assert.Equal(string.Join(", ", Changed[theirs].Split(", ").Order(StringComparer.Ordinal)), string.Join(", ", differ));
            Assert.Equal(Enum.GetUnderlyingType(theirs), Enum.GetUnderlyingType(ours));
            Assert.Equal(theirs.IsDefined(typeof(FlagsAttribute), false), ours.IsDefined(typeof(FlagsAttribute), false));
        }
        var (all, place) = (Numbers(typeof(AQuestAlias.Flag)), Numbers(typeof(Misread.LocationAliasFlag)));
        Assert.Equal("8388608", all["IsCompanion"]);
        all.Remove("IsCompanion");
        Assert.Equal(all.OrderBy(x => x.Key), place.OrderBy(x => x.Key));
    }

    /// <summary>Every corrected field is still Mutagen's, on the classes the commands read, and its new name isn't another field's there.</summary>
    [Fact]
    public void Each_corrected_field_is_a_field_of_Mutagens()
    {
        var asm = typeof(IStarfieldModGetter).Assembly;
        foreach (var f in Misread.Fields)
        {
            var holders = asm.GetTypes().Where(t => t.IsClass && !t.IsAbstract && t.GetInterfaces().Any(i => i.Name == f.Holder)).ToList();
            Assert.True(holders.Count >= 2, f.Holder);   // the class and the reader's
            foreach (var t in holders)
            {
                Assert.True(t.GetProperty(f.Field) != null, $"{t.Name}.{f.Field}");
                Assert.Equal(f.Name, Misread.NameOf(t.GetProperty(f.Field)!));
                Assert.Single(t.GetProperties(), p => Misread.NameOf(p) == f.Name);
            }
        }
        Assert.Equal("Ref", Misread.NameOf("LocationCellEnablePoint", "Actor"));
        Assert.Equal("UpperFlags (unreadable)", Misread.NameOf("PROJ", "Type (unreadable)"));
        Assert.Equal("Type", Misread.NameOf("LIGH", "Type"));
        Assert.Equal("LocationCellEnablePoint.EnableParent", LinkFields.Shown("LocationCellEnablePoint.Ref"));
    }
}
