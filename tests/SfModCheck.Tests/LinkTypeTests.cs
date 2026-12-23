// The links rule's test of a link's record type (0.36.0, CRIT of 2026-12-22). Up to 0.35.1 a link whose Mutagen group
// holds a type without a record type of its own (every object mod, every placed trap) wasn't tested, and `check` didn't
// say so: a recipe that makes a quest passed. And a type the official masters use in one field was accepted in every
// field of the same kind of link: a weapon's quality mod could be an NPC. Made-up plugins only; no game data.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Records.Mapping;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class LinkTypeTests
{
    static List<Finding> Links(Result r) => r.Findings.Where(f => f.Check == "links").ToList();

    /// <summary>A plugin with one record that points at `target` the way `kind` says.</summary>
    static void Add(StarfieldMod m, string kind, FormKey target)
    {
        switch (kind)
        {
            case "recipe":
                m.ConstructibleObjects.AddNew("SFM_From").CreatedObject.SetTo(target);
                break;
            case "embedded mod":
                m.Weapons.AddNew("SFM_From").EmbeddedWeaponMod.SetTo(target);
                break;
            case "included mod":
                var omod = new WeaponModification(m) { EditorID = "SFM_From" };
                omod.Includes.Add(new ObjectModInclude { Mod = target.ToLink<IAObjectModificationGetter>() });
                m.ObjectModifications.Add(omod);
                break;
            case "story manager parent":
                m.StoryManagerQuestNodes.AddNew("SFM_From").Parent.SetTo(target);
                break;
            case "vendor container":
                m.Factions.AddNew("SFM_From").MerchantContainer.SetTo(target);
                break;
            case "quality mod":
                var quality = new QualityUpgradeComponent { QualityMods = new() };
                quality.QualityMods.Add(target.ToLink<IObjectModificationGetter>());
                m.Weapons.AddNew("SFM_From").Components.Add(quality);
                break;
            case "shared line":
            case "dialogue group":
                var line = new DialogResponses(m) { EditorID = "SFM_From" };
                (kind == "shared line" ? line.SharedDialog : line.DialogGroup).SetTo(target);
                m.Quests.First(q => q.EditorID == "SFM_Quest").DialogTopics[0].Responses.Add(line);
                break;
            default:
                var r = new PlacedObject(m) { EditorID = "SFM_From" };
                if (kind == "placed base") r.Base = target.ToLink<IPlaceableObjectGetter>();
                else if (kind == "teleport door") r.TeleportDestination = new TeleportDestination { Door = target.ToLink<IPlacedObjectGetter>() };
                else if (kind.StartsWith("linked reference")) r.LinkedReferences.Add(kind == "linked reference"
                    ? new LinkedReferences { Reference = target.ToLink<IPlacedGetter>() }
                    : new LinkedReferences { KeywordOrReference = target.ToLink<IKeywordLinkedReferenceGetter>() });
                var cell = new Cell(m) { EditorID = "SFM_Cell" };
                cell.Temporary.Add(r);
                m.Cells.Add(new CellBlock
                {
                    BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
                    SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { cell } } },
                });
                break;
        }
    }

    // A recipe and a placed object's base were a WARNING at first, because Mutagen's list for them is incomplete. The
    // official masters fill both fields and never with a quest, so there is no doubt left.
    [Theory]
    [InlineData("recipe", "ERROR", "ConstructibleObjectTarget")]
    [InlineData("embedded mod", "ERROR", "AObjectModification")]
    [InlineData("included mod", "ERROR", "AObjectModification")]
    [InlineData("story manager parent", "ERROR", "AStoryManagerNode")]
    [InlineData("linked reference", "ERROR", "Placed")]
    [InlineData("linked reference keyword", "ERROR", "KeywordLinkedReference")]
    [InlineData("placed base", "ERROR", "PlaceableObject")]
    public void A_link_to_a_quest_where_none_fits_is_reported(string kind, string severity, string expects)
    {
        using var w = new World();
        FormKey quest = default;
        var r = w.Check(w.Build("wrongtype", m => Add(m, kind, quest = m.Quests.AddNew("SFM_WrongTarget").FormKey)));
        var f = Assert.Single(Links(r));
        Assert.Equal(severity, f.Severity);
        Assert.Contains("SFM_From", f.Text);
        Assert.Contains($", a QUST, where it expects {expects} (", f.Text);
    }

    // Each of these types is right in another field of the same kind of link, where the official masters use it. Until this
    // fix that made it right here too (0 findings, exit code 0). The masters fill these fields only with the type expected.
    [Theory]
    [InlineData("quality mod", "NPC_", "OMOD", "QualityUpgradeComponent.QualityMods")]
    [InlineData("teleport door", "DOOR", "REFR", "TeleportDestination.Door")]
    [InlineData("vendor container", "STAT", "REFR", "FACT.MerchantContainer")]
    [InlineData("shared line", "QUST", "INFO", "INFO.SharedDialog")]
    [InlineData("dialogue group", "QUST", "INFO", "INFO.DialogGroup")]
    public void A_type_that_only_another_field_takes_is_an_error(string kind, string type, string expects, string field)
    {
        using var w = new World();
        var r = w.Check(w.Build("otherfield", m => Add(m, kind, type switch
        {
            "NPC_" => m.Npcs.AddNew("SFM_WrongTarget").FormKey,
            "DOOR" => m.Doors.AddNew("SFM_WrongTarget").FormKey,
            "STAT" => m.Statics.AddNew("SFM_WrongTarget").FormKey,
            _ => m.Quests.AddNew("SFM_WrongTarget").FormKey,
        })));
        var f = Assert.Single(Links(r));
        Assert.Equal("ERROR", f.Severity);
        Assert.Contains("SFM_From", f.Text);
        Assert.Contains($" {type}, where it expects ", f.Text);
        Assert.EndsWith($" ({expects}; field {field})", f.Text);
    }

    // The official masters use KEYM, MISC and others with GetItemCount, all past Mutagen's own list (TXST), but never
    // ammo. So ammo gets a WARNING that says why, a type they do use there passes, and a quest is an ERROR.
    [Theory]
    [InlineData("ammo", "WARNING")]
    [InlineData("misc", null)]
    [InlineData("quest", "ERROR")]
    public void A_type_that_may_fit_is_a_warning_that_says_why(string type, string? severity)
    {
        using var w = new World();
        var links = Links(w.Check(w.Build("mayfit", m =>
        {
            var count = new GetItemCountConditionData();
            count.FirstParameter.Link.SetTo(type switch
            {
                "ammo" => m.Ammunitions.AddNew("SFM_Target").FormKey,
                "misc" => m.MiscItems.AddNew("SFM_Target").FormKey,
                _ => m.Quests.AddNew("SFM_Target").FormKey,
            });
            m.ConstructibleObjects.AddNew("SFM_From").Conditions.Add(new ConditionFloat { Data = count, ComparisonValue = 1 });
        })));
        Assert.Equal(severity, links.SingleOrDefault()?.Severity);
        if (severity != null) Assert.Contains("; field GetItemCountConditionData.FirstParameter)", links[0].Text);
        Assert.Equal(severity == "WARNING", links.Any(f => f.Text.EndsWith(". This may be right: Mutagen's list for this field is incomplete, and the official masters just never use an AMMO there")));
    }

    // A link declared as one plain record type is strict, also where the official masters use another type in the field (three
    // recipes require a resource as a perk) or never fill it. Until this fix a base object there was only a WARNING.
    [Theory]
    [InlineData("perk", "WEAP", "ConstructibleRequiredPerk.Perk")]
    [InlineData("perk", "SPEL", "ConstructibleRequiredPerk.Perk")]
    [InlineData("perk", "BOOK", "ConstructibleRequiredPerk.Perk")]
    [InlineData("perk", "MISC", "ConstructibleRequiredPerk.Perk")]
    [InlineData("perk", "FLST", "ConstructibleRequiredPerk.Perk")]
    [InlineData("npc property", "WEAP", "ObjectProperty.ActorValue")]
    [InlineData("npc property", "SPEL", "ObjectProperty.ActorValue")]
    [InlineData("weapon skill", "WEAP", "WEAP.Skill")]
    [InlineData("weapon skill", "SPEL", "WEAP.Skill")]
    [InlineData("weapon resistance", "ARMO", "WEAP.Resistance")]
    [InlineData("book spell", "WEAP", "BookSpell.Spell")]
    public void A_wrong_type_in_a_field_of_one_type_is_an_error(string kind, string type, string field)
    {
        using var w = new World();
        var r = w.Check(w.Build("strict", m =>
        {
            FormKey target = type switch
            {
                "WEAP" => m.Weapons.AddNew("SFM_WrongTarget").FormKey,
                "SPEL" => m.Spells.AddNew("SFM_WrongTarget").FormKey,
                "BOOK" => m.Books.AddNew("SFM_WrongTarget").FormKey,
                "MISC" => m.MiscItems.AddNew("SFM_WrongTarget").FormKey,
                "ARMO" => m.Armors.AddNew("SFM_WrongTarget").FormKey,
                _ => m.FormLists.AddNew("SFM_WrongTarget").FormKey,
            };
            switch (kind)
            {
                case "perk":
                    m.ConstructibleObjects.AddNew("SFM_From").RequiredPerks = [new ConstructibleRequiredPerk { Perk = target.ToLink<IPerkGetter>() }];
                    break;
                case "npc property":
                    m.Npcs.AddNew("SFM_From").Properties = [new ObjectProperty { ActorValue = target.ToLink<IActorValueInformationGetter>() }];
                    break;
                case "weapon skill": m.Weapons.AddNew("SFM_From").Skill.SetTo(target); break;
                case "weapon resistance": m.Weapons.AddNew("SFM_From").Resistance.SetTo(target); break;
                default: m.Books.AddNew("SFM_From").Teaches = new BookSpell { Spell = target.ToLink<ISpellGetter>() }; break;
            }
        }));
        var f = Assert.Single(Links(r), f => f.Text.Contains($" {type}, where it expects "));
        Assert.Equal("ERROR", f.Severity);
        Assert.Contains("SFM_From", f.Text);
        Assert.EndsWith($"; field {field})", f.Text);
    }

    /// <summary>A plugin that links PlayerRef (000014, made by the engine) or its own placed object from the field kind names,
    /// checked beside a made-up Starfield.esm.</summary>
    static List<Finding> PlayerLinks(string kind, bool player)
    {
        using var w = new World();
        var noGap = new WriteOptions { GapCheck = false, FixEffects = false };
        using (var g = new GameData(w.Dir)) PluginWriter.Write(Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), w.Dir, g, noGap);
        w.Game.Open("Starfield.esm");
        return Links(w.Check(w.Build("player", m =>
        {
            var target = FormKey.Factory("000014:Starfield.esm");
            if (!player)
            {
                Add(m, "placed", default);
                target = m.Cells.Records[0].SubBlocks[0].Cells[0].Temporary[0].FormKey;
            }
            if (kind == "unique NPC")
            {
                m.Locations.AddNew("SFM_Location").MasterUniqueNpcs = [new LocationCellUnique { Ref = target.ToLink<IPlacedNpcGetter>() }];
                return;
            }
            if (kind == "message button")
            {
                m.Messages.AddNew("SFM_Message").MenuButtons.Add(new MessageButton { Reference = target.ToNullableLink<IPlacedObjectGetter>() });
                return;
            }
            ConditionData data;
            switch (kind)
            {
                case "SameFaction": var same = new SameFactionConditionData(); same.FirstParameter.Link.SetTo(target); data = same; break;
                case "GetRelationshipRank": var rank = new GetRelationshipRankConditionData(); rank.FirstParameter.Link.SetTo(target); data = rank; break;
                case "HasActorRefOwner": var owner = new HasActorRefOwnerConditionData(); owner.FirstParameter.Link.SetTo(target); data = owner; break;
                case "GetFactionRelation": var relation = new GetFactionRelationConditionData(); relation.FirstParameter.Link.SetTo(target); data = relation; break;
                default: var distance = new GetDistanceConditionData(); distance.FirstParameter.Link.SetTo(target); data = distance; break;
            }
            m.ConstructibleObjects.AddNew("SFM_From").Conditions.Add(new ConditionFloat { Data = data, ComparisonValue = 1 });
        })));
    }

    // The player is an actor. data\engine-forms.txt had it as a placed object (REFR), so a right link to the player was an
    // ERROR in every actor field where the official masters don't use the player.
    [Theory]
    [InlineData("SameFaction")]
    [InlineData("GetRelationshipRank")]
    [InlineData("HasActorRefOwner")]
    [InlineData("GetFactionRelation")]
    [InlineData("GetDistance")]
    [InlineData("unique NPC")]
    [InlineData("message button")]   // a placed object's field, where the official masters use the player
    public void A_link_to_the_player_is_fine_where_an_actor_fits(string kind) => Assert.Empty(PlayerLinks(kind, player: true));

    // The same mistake read the masters' links to the player as proof that a placed object fits these fields.
    [Theory]
    [InlineData("SameFaction", "SameFactionConditionData.FirstParameter")]
    [InlineData("HasActorRefOwner", "HasActorRefOwnerConditionData.FirstParameter")]
    [InlineData("GetFactionRelation", "GetFactionRelationConditionData.FirstParameter")]
    public void A_placed_object_where_only_an_actor_fits_is_an_error(string kind, string field)
    {
        var f = Assert.Single(PlayerLinks(kind, player: false));
        Assert.Equal("ERROR", f.Severity);
        Assert.EndsWith($", a REFR, where it expects PlacedNpc (ACHR; field {field})", f.Text);
    }

    // The field holds a small number, which Mutagen reads as a link to the first master: 12 (0C) was a link to nothing and
    // 20 (14) a link to the player. The same ID in another field, and a real ID in this one, are still tested.
    [Theory]
    [InlineData(0x0C, false, 0)]
    [InlineData(0x14, false, 0)]
    [InlineData(0x0C, true, 2)]    // the door's link and the snap link's are one and the same in Mutagen's list
    [InlineData(0x14, true, 1)]
    [InlineData(0x900, false, 1)]
    public void A_snap_links_number_is_no_link(int number, bool alsoDoor, int errors)
    {
        using var w = new World();
        var noGap = new WriteOptions { GapCheck = false, FixEffects = false };
        using (var g = new GameData(w.Dir)) PluginWriter.Write(Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), w.Dir, g, noGap);
        w.Game.Open("Starfield.esm");
        var target = new FormKey(ModKey.FromFileName("Starfield.esm"), (uint)number);
        var links = Links(w.Check(w.Build("snapnumber", m =>
        {
            Add(m, "placed", default);
            var r = (PlacedObject)m.Cells.Records[0].SubBlocks[0].Cells[0].Temporary[0];
            var snap = new SnapLink();
            snap.LinkedReference.SetTo(target);
            r.SnapLinks = [snap];
            if (alsoDoor) r.TeleportDestination = new TeleportDestination { Door = target.ToLink<IPlacedObjectGetter>() };
        })));
        Assert.Equal(errors, links.Count);
        Assert.All(links, f => Assert.Equal("ERROR", f.Severity));
        Assert.DoesNotContain(links, f => f.Text.Contains("SnapLink"));
    }

    /// <summary>Every field of Mutagen's records, with every record type: where the declared type is one plain type, nothing
    /// leaves a doubt.</summary>
    [Fact]
    public void Only_a_group_of_types_leaves_a_doubt()
    {
        var types = typeof(IStarfieldModGetter).Assembly.GetTypes().Where(t => t.IsInterface && t.Name.EndsWith("Getter") && typeof(IMajorRecordGetter).IsAssignableFrom(t))
            .SelectMany(t => Checker.SigsOf(t) ?? []).ToHashSet();
        var groups = LinkInterfaceMapping.Instance.InterfaceToObjectTypes(GameCategory.Starfield).Keys.ToHashSet();
        var doubts = LinkFields.All().Where(x => Checker.AllowedSigs(x.Kind) is { } allowed && types.Any(s => !allowed.Contains(s) && Checker.Judge(x.Kind, x.Field, s) == "WARNING")).ToList();
        Assert.Contains(doubts, x => x.Field == "GetIsIDConditionData.FirstParameter");
        Assert.Contains(doubts, x => x.Field == "REFR.Base");
        Assert.Empty(doubts.Where(x => !groups.Contains(x.Kind)).Select(x => x.Field));
        Assert.True(types.Count > 150 && LinkFields.All().Count(x => !groups.Contains(x.Kind)) > 500, "this test looks in the wrong place");
    }

    // Mutagen has no talking activator (TACT) at all, but xEdit lists it as a base object, and a released Creation places
    // one. Here an activator, its record and group renamed in the file.
    [Fact]
    public void A_placed_talking_activator_is_only_a_warning()
    {
        using var w = new World();
        var path = w.Build("tact", m => Add(m, "placed base", m.Activators.AddNew("SFM_Target").FormKey));
        var bytes = File.ReadAllBytes(path);
        int renamed = 0;
        for (int i = 0; i + 4 <= bytes.Length; i++)
            if (bytes.AsSpan(i, 4).SequenceEqual("ACTI"u8)) { "TACT"u8.CopyTo(bytes.AsSpan(i)); renamed++; }
        Assert.Equal(2, renamed);
        File.WriteAllBytes(path, bytes);
        var f = Assert.Single(Links(w.Check(path)));
        Assert.Equal("WARNING", f.Severity);
        Assert.EndsWith("the official masters just never use a TACT there", f.Text);
    }

    [Fact]
    public void One_wrong_target_in_two_fields_is_reported_for_each_field_it_does_not_fit()
    {
        using var w = new World();
        var links = Links(w.Check(w.Build("twofields", m =>
        {
            // right as a workbench's item, wrong as its two keywords
            var misc = m.MiscItems.AddNew("SFM_Target").FormKey;
            var recipe = m.ConstructibleObjects.AddNew("SFM_From");
            recipe.CreatedObject.SetTo(misc);
            recipe.WorkbenchKeyword.SetTo(misc);
            recipe.MenuArtObject.SetTo(misc);
        })));
        Assert.Equal(["COBJ.MenuArtObject", "COBJ.WorkbenchKeyword"], links.Select(f => f.Text.Split("; field ")[1].TrimEnd(')')).Order());
    }

    [Theory]
    [InlineData("recipe")]
    [InlineData("embedded mod")]
    [InlineData("included mod")]
    public void A_link_to_an_object_mod_is_fine_where_one_fits(string kind)
    {
        using var w = new World();
        var r = w.Check(w.Build("righttype", m =>
        {
            var mod = new ArmorModification(m) { EditorID = "SFM_Mod" };
            m.ObjectModifications.Add(mod);
            Add(m, kind, mod.FormKey);
        }));
        Assert.Empty(Links(r));
    }

    [Theory]
    [InlineData("linked reference")]
    [InlineData("linked reference keyword")]
    public void A_link_to_a_placed_trap_is_fine_where_a_reference_fits(string kind)
    {
        using var w = new World();
        var r = w.Check(w.Build("righttrap", m =>
        {
            var trap = new PlacedTrap(m) { EditorID = "SFM_Trap" };
            Add(m, kind, trap.FormKey);
            m.Cells.Records[0].SubBlocks[0].Cells[0].Temporary.Add(trap);
        }));
        Assert.Empty(Links(r));
    }

    /// <summary>Every link type in a field of Mutagen's Starfield records, and every group in its interface list. A new
    /// Mutagen version that adds one check can't test fails here.</summary>
    [Fact]
    public void Every_link_group_has_a_type_to_test_except_the_one_for_any_record()
    {
        var types = LinkInterfaceMapping.Instance.InterfaceToObjectTypes(GameCategory.Starfield).Keys.ToHashSet();
        int groups = types.Count;
        foreach (var t in typeof(IStarfieldModGetter).Assembly.GetTypes().Where(t => t.IsInterface && t.Name.EndsWith("Getter")))
            foreach (var p in t.GetProperties()) Collect(p.PropertyType);
        Assert.True(groups >= 80 && types.Count >= groups + 100, $"only {groups} groups and {types.Count} link types were found, so this test looks in the wrong place");
        Assert.Equal([nameof(IStarfieldMajorRecordGetter)], types.Where(t => Checker.AllowedSigs(t) is not { Count: > 0 }).Select(t => t.Name).Order());

        void Collect(Type t)
        {
            foreach (var a in t.IsGenericType ? t.GetGenericArguments() : [])
                if (t.Name.Contains("FormLink") && typeof(IMajorRecordGetter).IsAssignableFrom(a)) types.Add(a);
                else Collect(a);
        }
    }

    [Fact]
    public void Links_that_may_go_to_any_record_are_counted_in_the_summary()
    {
        using var w = new World();
        // the clean plugin's form list holds three entries, and an entry may be any record
        var clean = w.Check(w.Build("untyped"));
        Assert.Equal(3, clean.LinksOfAnyType);
        Assert.EndsWith($", {clean.Links} links, 3 with no type to test", clean.Summary);
    }
}
