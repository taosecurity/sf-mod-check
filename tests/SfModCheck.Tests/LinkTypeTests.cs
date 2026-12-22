// The links rule's test of a link's record type (0.36.0, CRIT of 2026-12-22). Up to 0.35.1 a link whose Mutagen group
// holds a type without a record type of its own (every object mod, every placed trap) wasn't tested, and `check` didn't
// say so: a recipe that makes a quest passed. Made-up plugins only; no game data.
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
            default:
                var r = new PlacedObject(m) { EditorID = "SFM_From" };
                if (kind == "placed base") r.Base = target.ToLink<IPlaceableObjectGetter>();
                else r.LinkedReferences.Add(kind == "linked reference"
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

    // A WARNING where the official masters use types that Mutagen's list for the link lacks, as for every other such
    // link. A placed object's base was tested before 0.36.0 too.
    [Theory]
    [InlineData("recipe", "WARNING", "ConstructibleObjectTarget")]
    [InlineData("embedded mod", "ERROR", "AObjectModification")]
    [InlineData("included mod", "ERROR", "AObjectModification")]
    [InlineData("story manager parent", "ERROR", "AStoryManagerNode")]
    [InlineData("linked reference", "ERROR", "Placed")]
    [InlineData("linked reference keyword", "ERROR", "KeywordLinkedReference")]
    [InlineData("placed base", "WARNING", "PlaceableObject")]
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
