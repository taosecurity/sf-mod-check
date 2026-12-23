// sf-mod-check near-ref (NearRef.cs). All plugins are made up: Base.esm holds an interior room (N_Room) with a trigger at
// its center, a second interior cell and a worldspace; Late.esm moves, deletes and partly changes references and bases.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

/// <summary>The made-up game, built once (the runs only read it).</summary>
public sealed class NearRefGame : Sandbox
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    public readonly FormKey Room, Hall, Ext, Trigger, Keyword;
    public readonly Dictionary<string, FormKey> Keys = new();
    public readonly List<PluginInfo> Plugins;

    static VirtualMachineAdapter Scripts(string name) => new() { Scripts = [new ScriptEntry { Name = name }] };

    public NearRefGame()
    {
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        var misc = b.MiscItems.AddNew("N_Misc");
        var tagged = b.MiscItems.AddNew("N_Tagged");
        var marker = b.Statics.AddNew("N_XMarker");
        marker.ObjectBounds = new ObjectBounds { First = new P3Float(-1, -1, 0), Second = new P3Float(1, 1, 2) };
        var kw = b.Keywords.AddNew("N_Vendor");
        Keyword = kw.FormKey;
        tagged.Keywords = [kw.ToLink<IKeywordGetter>()];
        var changedLater = b.MiscItems.AddNew("N_ChangedLater");
        changedLater.Keywords = [kw.ToLink<IKeywordGetter>()];
        var part = b.PackIns.AddNew("N_PackIn");

        var template = b.Npcs.AddNew("N_Template");
        template.Keywords = [kw.ToLink<IKeywordGetter>()];
        template.VirtualMachineAdapter = Scripts("N_VendorScript");
        var categoryTemplate = b.Npcs.AddNew("N_NoScriptTemplate");
        var leveled = b.LeveledNpcs.AddNew("N_LeveledNpc");
        Npc Actor(string id, Npc.TemplateActorType uses, FormKey? from)
        {
            var n = b.Npcs.AddNew(id);
            n.UseTemplateActors = uses;
            if (from is { } f) n.DefaultTemplate.SetTo(f);
            return n;
        }
        var uses = Actor("N_UsesTemplate", Npc.TemplateActorType.Keywords | Npc.TemplateActorType.Script, template.FormKey);
        var twice = Actor("N_UsesTwice", Npc.TemplateActorType.Keywords | Npc.TemplateActorType.Script, uses.FormKey);
        var ignores = Actor("N_IgnoresTemplate", Npc.TemplateActorType.Stats, template.FormKey);
        var spawned = Actor("N_FromList", Npc.TemplateActorType.Keywords, leveled.FormKey);
        var category = Actor("N_OwnCategory", Npc.TemplateActorType.Script, template.FormKey);
        category.TemplateActors = new TemplateActors();
        category.TemplateActors.ScriptTemplate.SetTo(categoryTemplate.FormKey);

        // its own leftover keyword and script don't count: both categories come from a template without them
        var leftover = Actor("N_Leftover", Npc.TemplateActorType.Keywords | Npc.TemplateActorType.Script, categoryTemplate.FormKey);
        leftover.Keywords = [kw.ToLink<IKeywordGetter>()];
        leftover.VirtualMachineAdapter = Scripts("N_VendorScript");
        var raceKw = b.Keywords.AddNew("N_RaceKeyword");
        var race = b.Races.AddNew("N_Race");
        race.Keywords = [raceKw.ToLink<IKeywordGetter>()];
        leftover.Race.SetTo(race);
        var ofRace = Actor("N_RaceFromTemplate", Npc.TemplateActorType.Traits, leftover.FormKey);
        var scripted = b.Activators.AddNew("N_ScriptedBase");
        scripted.VirtualMachineAdapter = Scripts("N_VendorScript");

        var removed = b.Activators.AddNew("N_RemovedBase");
        removed.VirtualMachineAdapter = Scripts("N_VendorScript");
        removed.VirtualMachineAdapter.Scripts[0].Flags = ScriptEntry.Flag.Removed;

        var room = new Cell(b) { EditorID = "N_Room", Flags = Cell.Flag.IsInteriorCell };
        var key = b.Keys.AddNew("N_Key");
        key.Keywords = [kw.ToLink<IKeywordGetter>()];
        var hall = new Cell(b) { EditorID = "N_Hall", Flags = Cell.Flag.IsInteriorCell };
        PlacedObject Put(Cell c, string id, IMajorRecordGetter what, float x, float y, float z, int flags = 0)
        {
            var r = new PlacedObject(b) { EditorID = id, Position = new P3Float(x, y, z), MajorRecordFlagsRaw = flags };
            r.Base.SetTo(what.FormKey);
            ((flags & 0x400) != 0 ? c.Persistent : c.Temporary).Add(r);
            Keys[id] = r.FormKey;
            return r;
        }
        PlacedNpc PutNpc(string id, INpcGetter what, float x)
        {
            var r = new PlacedNpc(b) { EditorID = id, Position = new P3Float(x, 0, 10) };
            r.Base.SetTo(what.FormKey);
            room.Temporary.Add(r);
            Keys[id] = r.FormKey;
            return r;
        }
        var trigger = Put(room, "N_Trigger", marker, 0, 0, 10, 0x400);
        trigger.Primitive = new PlacedPrimitive { Type = PlacedPrimitive.TypeEnum.Box, Bounds = new P3Float(4, 2, 3) };
        trigger.Rotation = new P3Float(0, 0, (float)(Math.PI / 2));
        Trigger = trigger.FormKey;
        Put(room, "N_Edge", misc, 3, 4, 10);          // exactly 5 away
        Put(room, "N_Above", misc, 1, 0, 13);         // 3.16 away in three dimensions, 3 up
        Put(room, "N_Below", misc, 1, 0, 8);          // 2 down
        Put(room, "N_FarAbove", misc, 0, 0, 16);      // 6 up: outside a radius of 5, though 0 away seen from above
        Put(room, "N_Marker", marker, 2, 0, 10, 0x400);
        Put(room, "N_TaggedRef", tagged, 0, 1, 10);
        Put(room, "N_LaterRef", changedLater, 0, 1.5f, 10);
        Put(room, "N_PackInRef", part, 0, 2, 10);
        Put(room, "N_ScriptedRef", misc, 0, 2.5f, 10).VirtualMachineAdapter = Scripts("N_VendorScript");
        Put(room, "N_MovedAway", misc, 1, 1, 10);     // Late.esm moves it out of range, in the same room
        Put(room, "N_MovedNear", misc, 90, 90, 10);   // Late.esm moves it into range
        Put(room, "N_MovedOut", misc, 1, 2, 10);      // Late.esm moves it to N_Hall
        Put(room, "N_Deleted", misc, 1, 3, 10);
        Put(room, "N_PartRef", tagged, 0, 3, 10);     // Late.esm changes only its flags, as a partial copy
        Put(room, "N_KeyRef", key, 0, 3.5f, 10);      // a key isn't one of Mutagen's base object types
        Put(hall, "N_InHall", misc, 0, 0, 10);
        PutNpc("N_A_Uses", uses, 0.1f);
        PutNpc("N_A_Twice", twice, 0.2f);
        PutNpc("N_A_Ignores", ignores, 0.3f);
        PutNpc("N_A_List", spawned, 0.4f);
        PutNpc("N_A_Category", category, 0.5f);
        PutNpc("N_A_Leftover", leftover, 0.6f);
        PutNpc("N_A_Race", ofRace, 0.7f);
        var takesAway = Put(room, "N_TakesScriptAway", scripted, 0, 0.5f, 10);
        takesAway.VirtualMachineAdapter = Scripts("N_VendorScript");
        takesAway.VirtualMachineAdapter.Scripts[0].Flags = ScriptEntry.Flag.InheritedAndRemoved;
        Put(room, "N_RemovedOnBase", removed, 0, 0.6f, 10);
        Put(room, "N_MovedAndDeleted", misc, 2, 2, 10);   // Late.esm moves it to N_Hall and deletes it there
        Put(room, "N_NeverLived", misc, 0, 0, 0).IsDeleted = true;
        Put(room, "N_Scaled", marker, 2, 1, 10).Scale = 2;   // Late.esm's full copy has no scale
        Put(hall, "N_PartMovedIn", misc, 60, 0, 10);      // Late.esm's partial copy sits in N_Room

        var off = Put(room, "N_OffParent", marker, 50, 0, 10, 0xC00);
        var hallParent = Put(hall, "N_HallParent", marker, 0, 0, 0, 0xC00);
        var goneParent = Put(room, "N_GoneParent", marker, 50, 1, 10, 0xC00);
        void Child(string id, float y, FormKey parent, bool opposite) => Put(room, id, misc, 0, y, 10).EnableParent =
            new EnableParent { Reference = parent.ToLink<IPlacedGetter>(), Flags = opposite ? EnableParent.Flag.SetEnableStateToOppositeOfParent : 0 };
        Child("N_Child", -1, off.FormKey, false);
        Child("N_Opposite", -2, off.FormKey, true);
        Child("N_HallChild", -3, hallParent.FormKey, false);
        Child("N_GoneChild", -3.5f, goneParent.FormKey, false);

        b.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [room, hall] }],
        });
        var world = b.Worldspaces.AddNew("N_World");
        var top = new Cell(b) { EditorID = "N_Top" };
        Put(top, "N_TopRef", marker, 100, 0, 0, 0x400);
        world.TopCell = top;
        var ext = new Cell(b) { EditorID = "N_Ext", Grid = new CellGrid { Point = new P2Int(1, 2) } };
        Put(ext, "N_ExtRef", misc, 103, 4, 500);
        world.SubCells.Add(new WorldspaceBlock
        {
            BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock,
            Items = [new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = [ext] }],
        });
        (Room, Hall, Ext) = (room.FormKey, hall.FormKey, ext.FormKey);
        using (var g = new GameData(Dir)) PluginWriter.Write(b, Dir, g, NoGap);

        using (var g = new GameData(Dir))
        {
            var cache = g.Open("Base.esm").ToImmutableLinkCache();
            var late = Plugin.New("Late.esm", PluginStyle.Light, "test", "made-up later mod");
            PlacedObject Over(string id) => (PlacedObject)cache.ResolveAllContexts<IPlacedObject, IPlacedObjectGetter>(Keys[id]).First().GetOrAddAsOverride(late);
            Over("N_MovedAway").Position = new P3Float(80, 0, 10);
            Over("N_MovedNear").Position = new P3Float(-1, 0, 10);
            Over("N_Deleted").IsDeleted = true;
            Over("N_GoneParent").IsDeleted = true;
            Over("N_Scaled").Scale = null;
            var p = Over("N_PartRef");
            p.EditorID = null;
            p.Base.SetToNull();
            (p.Position, p.Rotation) = (default, default);
            p.MajorRecordFlagsRaw = 0x4000;
            var hallLate = (Cell)cache.ResolveAllContexts<ICell, ICellGetter>(Hall).First().GetOrAddAsOverride(late);
            hallLate.Temporary.Add((PlacedObject)cache.Resolve<IPlacedObjectGetter>(Keys["N_MovedOut"]).DeepCopy());
            var both = (PlacedObject)cache.Resolve<IPlacedObjectGetter>(Keys["N_MovedAndDeleted"]).DeepCopy();
            both.IsDeleted = true;
            hallLate.Temporary.Add(both);
            var roomLate = (Cell)cache.ResolveAllContexts<ICell, ICellGetter>(Room).First().GetOrAddAsOverride(late);
            var partMoved = (PlacedObject)cache.Resolve<IPlacedObjectGetter>(Keys["N_PartMovedIn"]).DeepCopy();
            partMoved.Base.SetToNull();
            partMoved.MajorRecordFlagsRaw = 0x4000;
            roomLate.Temporary.Add(partMoved);
            var m = late.MiscItems.GetOrAddAsOverride(changedLater);
            m.Keywords = null;
            m.MajorRecordFlagsRaw |= 0x4000;
            PluginWriter.Write(late, Dir, g, NoGap);
        }
        var txt = Path.Combine(Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*Late.esm"]);
        Plugins = LoadOrderSetup.Build(Dir, txt).Plugins;
    }

    public override void Dispose()
    {
        foreach (var p in Plugins) p.Mod.Dispose();
        base.Dispose();
    }
}

public class NearRefTests(NearRefGame game) : IClassFixture<NearRefGame>
{
    NearRef.Settings Around(double radius) => new() { Cell = game.Room, Ref = game.Trigger, Radius = radius };
    NearRef.Result Run(NearRef.Settings s)
    {
        var r = NearRef.Run(s, game.Plugins);
        Assert.Null(r.Problem);
        Assert.Empty(r.Unread);
        return r;
    }
    static List<string?> Ids(NearRef.Result r) => r.Rows.Select(x => x.EditorId).ToList();
    static NearRef.Row Row(NearRef.Result r, string id) => Assert.Single(r.Rows, x => x.EditorId == id);

    [Fact]
    public void Interior_distance_is_three_dimensional_and_nearest_first()
    {
        var r = Run(Around(5));
        Assert.False(r.Flat);
        Assert.Equal(r.Rows.Select(x => x.Distance).Order(), r.Rows.Select(x => x.Distance));
        Assert.Equal(5, Row(r, "N_Edge").Distance, 4);   // exactly at the radius counts
        Assert.Equal(Math.Sqrt(10), Row(r, "N_Above").Distance, 4);
        Assert.Equal(3, Row(r, "N_Above").Height, 4);
        Assert.DoesNotContain("N_FarAbove", Ids(r));     // 6 above
        Assert.DoesNotContain("N_Trigger", Ids(r));      // the center itself
        Assert.DoesNotContain("N_InHall", Ids(r));       // the same coordinates in another cell
        Assert.Contains("  distance: three-dimensional (an interior cell)", NearRef.Text(r, 0));
    }

    [Fact]
    public void A_point_gives_the_same_list_and_the_reference_there_too()
    {
        var r = Run(new() { Cell = game.Room, Point = new P3Float(0, 0, 10), Radius = 5 });
        Assert.Equal(["N_Trigger", .. Ids(Run(Around(5)))], Ids(r));
    }

    [Fact]
    public void Height_limits_keep_other_floors_out_and_are_counted()
    {
        var r = Run(Around(5) with { Up = 2 });
        Assert.DoesNotContain("N_Above", Ids(r));
        Assert.Contains("N_Below", Ids(r));
        Assert.Equal(1, r.OutsideHeight);
        r = Run(Around(5) with { Up = 3, Down = 1 });    // exactly at the limit counts
        Assert.Contains("N_Above", Ids(r));
        Assert.DoesNotContain("N_Below", Ids(r));
        Assert.Contains("Outside the height limit: 1 more within the radius", NearRef.Text(r, 0));
    }

    [Fact]
    public void Moved_and_deleted_references_follow_the_winning_copy()
    {
        var r = Run(Around(5));
        Assert.DoesNotContain("N_MovedAway", Ids(r));
        Assert.Equal(1, Row(r, "N_MovedNear").Distance, 4);
        Assert.Equal("Late.esm", Row(r, "N_MovedNear").Winner);
        Assert.Equal("Base.esm", Row(r, "N_Edge").Winner);
        var moved = Assert.Single(r.MovedOut);
        Assert.Equal((game.Keys["N_MovedOut"], $"N_Hall [{game.Hall}]", "Late.esm"), (moved.Key, moved.To, moved.By));
        // N_NeverLived, deleted by the plugin that adds it, has no known place, so it isn't put at 0, 0, 0
        Assert.Equal([(game.Keys["N_MovedAndDeleted"], "Late.esm"), (game.Keys["N_Deleted"], "Late.esm")], r.Deleted.Select(d => (d.Row.Key, d.By)));
        Assert.Equal((game.Keys["N_NeverLived"], "Base.esm"), Assert.Single(r.DeletedNoPlace));
        Assert.Contains($"Deleted, and where they were isn't known (1): [{game.Keys["N_NeverLived"]}] by Base.esm", NearRef.Text(r, 0));
        Assert.DoesNotContain("N_Deleted", Ids(r));
        // in its new cell it is an ordinary reference
        Assert.Equal(1, Row(NearRef.Run(new() { Cell = game.Hall, Ref = game.Keys["N_InHall"], Radius = 5 }, game.Plugins), "N_MovedOut").Position.X);
    }

    [Fact]
    public void A_deleted_center_says_so()
    {
        var r = Run(new() { Cell = game.Room, Ref = game.Keys["N_Deleted"], Radius = 1 });
        Assert.Equal("Late.esm", r.CenterDeletedBy);
        Assert.Equal(new P3Float(1, 3, 10), r.Center);
        Assert.Contains("  the center is deleted by Late.esm; its last place is used", NearRef.Text(r, 0));
    }

    [Fact]
    public void A_partial_copy_keeps_the_earlier_place_and_base()
    {
        var row = Row(Run(Around(5)), "N_PartRef");
        Assert.Equal((3.0, "Late.esm", "MISC"), (row.Distance, row.Winner, row.BaseType));
    }

    [Fact]
    public void Start_state_follows_the_enable_parent()
    {
        var r = Run(Around(5));
        Assert.True(Row(r, "N_Child").StartsDisabled);      // its own flag isn't set
        Assert.False(Row(r, "N_Opposite").StartsDisabled);
        Assert.Null(Row(r, "N_HallChild").StartsDisabled);
        Assert.False(Row(r, "N_Edge").StartsDisabled);
        Assert.Null(Row(r, "N_GoneChild").StartsDisabled);
        var text = NearRef.Text(r, 0).ToList();
        Assert.Contains("starts disabled, follows enable parent N_OffParent [", Assert.Single(text, l => l.Contains("N_Child [")));
        Assert.EndsWith("], which Late.esm deletes", Assert.Single(text, l => l.Contains("N_GoneChild [")).Split("; added by")[0]);
        Assert.Contains("whose start state isn't known here", Assert.Single(text, l => l.Contains("N_HallChild [")));
    }

    [Fact]
    public void Keyword_filter_follows_templates_only_where_the_actor_uses_them()
    {
        foreach (var name in new[] { "n_vendor", game.Keyword.ToString() })
        {
            var r = Run(Around(5) with { Keyword = name });
            // N_LaterRef: its base's winning copy is partial and leaves the keywords out
            Assert.Equal(["N_A_Uses", "N_A_Twice", "N_TaggedRef", "N_LaterRef", "N_PartRef", "N_KeyRef"], Ids(r));
            Assert.Equal("keyword on the base", Row(r, "N_TaggedRef").Match);
            Assert.StartsWith("keyword from template N_Template [", Row(r, "N_A_Twice").Match);
            var (row, why) = Assert.Single(r.FilterUnknown);
            Assert.Equal("N_A_List", row.EditorId);
            Assert.StartsWith("its template is the leveled list N_LeveledNpc [", why);
            Assert.Contains(NearRef.Text(r, 0), l => l.StartsWith("  1 of base N_FromList [") && l.Contains(", the nearest N_A_List [") && l.EndsWith("so what spawns isn't known"));
            Assert.Contains(", 1 the filter can't tell", NearRef.Text(r, 0).Last());
            // the pack-in isn't a match, but the report still says it wasn't looked into
            Assert.Contains("note: 1 pack-in in range; what a pack-in holds isn't listed or filtered", NearRef.Text(r, 0));
        }
    }

    [Fact]
    public void Script_filter_reads_the_reference_the_base_and_the_category_template()
    {
        var r = Run(Around(5) with { Script = "n_vendorscript" });
        Assert.Equal(["N_A_Uses", "N_A_Twice", "N_ScriptedRef"], Ids(r));   // N_A_Category's own script template has none
        Assert.Equal("script on the reference itself", Row(r, "N_ScriptedRef").Match);
        Assert.Empty(r.FilterUnknown);
        r = Run(Around(5) with { Script = "N_VendorScript", Keyword = "N_Vendor" });
        Assert.Equal(["N_A_Uses", "N_A_Twice"], Ids(r));
        Assert.Empty(r.FilterUnknown);   // the leveled one has no such script, so both can't hold
    }

    [Fact]
    public void Keyword_filter_reads_the_race()
    {
        var r = Run(Around(5) with { Keyword = "N_RaceKeyword" });
        Assert.Equal(["N_A_Leftover", "N_A_Race"], Ids(r));   // the second takes its race from the first
        Assert.StartsWith("keyword from race N_Race [", Row(r, "N_A_Race").Match);
    }

    [Fact]
    public void A_partial_copy_moved_in_without_its_full_copy_is_named_as_not_read()
    {
        var r = NearRef.Run(new() { Cell = game.Room, Point = new P3Float(60, 0, 10), Radius = 1 }, game.Plugins);
        Assert.Null(Row(r, "N_PartMovedIn").StartsDisabled);
        Assert.Contains(r.Unread, u => u.StartsWith($"[{game.Keys["N_PartMovedIn"]}]: only partial copies of it were read"));
    }

    // "Undelete and disable" points the enable parent at the player (always enabled) with the opposite flag.
    [Fact]
    public void A_reference_set_opposite_to_the_player_starts_disabled()
    {
        using var box = new Sandbox();
        var b = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
        var room = new Cell(b) { EditorID = "N_Room", Flags = Cell.Flag.IsInteriorCell };
        room.Temporary.Add(new PlacedObject(b)
        {
            EditorID = "N_Cleaned", Base = b.MiscItems.AddNew("N_Misc").ToLink<IPlaceableObjectGetter>(), Position = new P3Float(1, 0, 0),
            EnableParent = new EnableParent { Reference = new FormLink<IPlacedGetter>(FormKey.Factory("000014:Starfield.esm")), Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent },
        });
        b.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [room] }],
        });
        using (var g = new GameData(box.Dir)) PluginWriter.Write(b, box.Dir, g, new WriteOptions { GapCheck = false, FixEffects = false });
        var txt = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(txt, []);
        var plugins = LoadOrderSetup.Build(box.Dir, txt).Plugins;
        try
        {
            var r = NearRef.Run(new() { Cell = room.FormKey, Point = default(P3Float), Radius = 5 }, plugins);
            Assert.True(Assert.Single(r.Rows).StartsDisabled);
            Assert.Contains(NearRef.Text(r, 0), l => l.Contains("starts disabled, follows enable parent the player [000014:Starfield.esm] (opposite)"));
        }
        finally { foreach (var p in plugins) p.Mod.Dispose(); }
    }

    [Fact]
    public void Triggers_and_markers_show_their_bounds()
    {
        var r = Run(Around(5));
        Assert.Equal("box 4.00 x 2.00 x 3.00 (full size), turned 90.00 degrees", r.CenterRow!.Bounds);
        Assert.Equal("base bounds (-1.00, -1.00, 0.00) to (1.00, 1.00, 2.00), turned 0.00 degrees", Row(r, "N_Marker").Bounds);
        Assert.Null(Row(r, "N_Edge").Bounds);
        Assert.DoesNotContain("scale", Row(r, "N_Scaled").Bounds);
    }

    [Fact]
    public void In_a_worldspace_the_distance_is_flat_and_covers_its_cells()
    {
        var r = Run(new() { Cell = game.Ext, Ref = game.Keys["N_ExtRef"], Radius = 5 });
        Assert.True(r.Flat);
        var row = Assert.Single(r.Rows);
        Assert.Equal(("N_TopRef", 5.0, -500.0), (row.EditorId, row.Distance, row.Height));
        Assert.Contains(NearRef.Text(r, 0), l => l.StartsWith("  distance: flat (X and Y)"));
        Assert.Contains(" of worldspace N_World [", NearRef.Text(r, 0).First());
        Assert.Empty(Run(new() { Cell = game.Ext, Ref = game.Keys["N_ExtRef"], Radius = 5, Down = 10 }).Rows);
    }

    [Fact]
    public void Nothing_to_list_is_a_problem_not_an_empty_list()
    {
        string? Problem(NearRef.Settings s) => NearRef.Run(s, game.Plugins).Problem;
        Assert.Equal("no keyword N_Typo in 2 plugins", Problem(Around(5) with { Keyword = "N_Typo" }));
        Assert.StartsWith("no placed reference [", Problem(Around(5) with { Ref = game.Keys["N_InHall"] }));
        Assert.StartsWith("no cell [", Problem(Around(5) with { Cell = game.Trigger }));
        Assert.Equal("RESULT: CANNOT CHECK (no keyword N_Typo in 2 plugins)", NearRef.Text(NearRef.Run(Around(5) with { Keyword = "N_Typo" }, game.Plugins), 0).Last());
    }

    [Fact]
    public void A_cut_list_says_so_and_the_counts_match_the_rows()
    {
        var r = Run(Around(5));
        var text = NearRef.Text(r, 2).ToList();
        Assert.Contains($"  ... and {r.Rows.Count - 2} more (--max 0 lists them all)", text);
        Assert.StartsWith($"RESULT: {r.Rows.Count} references within 5.00 of N_Trigger [", text.Last());
        Assert.Equal(r.Rows.Count, NearRef.Text(r, 0).Count(l => l.Contains("  height ")));
        Assert.Contains("note: 1 pack-in in range; what a pack-in holds isn't listed", text);
    }

    [Fact]
    public void Json_has_the_named_keys()
    {
        var r = Run(Around(5) with { Keyword = "N_Vendor", Up = 2 });
        using var doc = JsonDocument.Parse(NearRef.Json(r, 1).ToJsonString());
        var o = JsonShape.Exactly(doc.RootElement, "near", "cell:string", "worldspace:string?", "deletedNoPlace:array", "distanceKind:string", "center:object", "radius:number", "up:number", "down:string?",
            "keyword:string", "script:string?", "references:array", "listed:number", "total:number", "filterUnknown:array", "filterUnknownTotal:number",
            "outsideHeight:number", "movedOut:array", "deleted:array", "packIns:number", "unread:array", "result:string");
        Assert.Equal(("3d", 1, 6), (o.GetProperty("distanceKind").GetString(), o.GetProperty("listed").GetInt32(), o.GetProperty("total").GetInt32()));
        JsonShape.Exactly(o.GetProperty("references")[0], "reference", "formKey:string", "type:string", "editorId:string?", "base:string?", "baseType:string?",
            "distance:number", "height:number", "position:array", "rotation:array", "persistent:bool", "disabledFlag:bool", "startsDisabled:bool",
            "enableParent:string?", "enableParentOpposite:bool", "enableParentDeletedBy:string?", "bounds:string?", "match:string?", "cell:string", "addedBy:string", "winner:string");
    }

    (int Code, string Stdout, string Stderr) RunCell(params string[] args) =>
        ExeTests.RunSplit(["cell", .. args, "--data", game.Dir, "--plugins", Path.Combine(game.Dir, "Plugins.txt")]);

    [Fact]
    public void The_command_lists_what_is_near_a_reference()
    {
        var (code, stdout, stderr) = RunCell("--near-ref", "n_trigger", "5", "--up", "2", "--down", "1", "--script", "N_VendorScript", "--quiet");
        Assert.True(code == 0, stdout + stderr);
        var expected = NearRef.Text(Run(Around(5) with { Up = 2, Down = 1, Script = "N_VendorScript" }), CellCommand.DefaultMax);
        Assert.Equal(expected, stdout.Replace("\r", "").TrimEnd('\n').Split('\n'));
        // the center by FormKey, and --max
        (code, stdout, _) = RunCell("--near-ref", game.Trigger.ToString(), "5", "--max", "2");
        Assert.Equal(0, code);
        Assert.StartsWith("sf-mod-check ", stdout);
        Assert.Contains("more (--max 0 lists them all)", stdout);
        Assert.Equal(0, RunCell("--near-ref", "N_Edge", "0.01").Code);   // nothing in range is still an answer
    }

    [Fact]
    public void The_command_lists_what_is_near_a_point_as_json()
    {
        var (code, stdout, stderr) = RunCell("N_Room", "--at", "-1", "0", "10", "0.5", "--keyword", "N_Vendor", "--json");
        Assert.True(code == 0, stdout + stderr);
        var o = JsonDocument.Parse(stdout).RootElement;
        Assert.Equal(["tool", "version", "loadOrder", "cell"], o.EnumerateObject().Take(4).Select(p => p.Name));
        Assert.Equal(("sf-mod-check cell", 0, "found"), (o.GetProperty("tool").GetString(), o.GetProperty("total").GetInt32(), o.GetProperty("result").GetString()));
        Assert.Equal((0, 0), (o.GetProperty("leftOut").GetArrayLength(), o.GetProperty("unread").GetArrayLength()));
        Assert.Equal(-1, o.GetProperty("center").GetProperty("position")[0].GetDouble());   // a value that starts with a dash
        var all = JsonDocument.Parse(RunCell("N_Room", "--at", "-1", "0", "10", "0.5", "--json").Stdout).RootElement;
        Assert.Equal("N_MovedNear", all.GetProperty("references")[0].GetProperty("editorId").GetString());
    }

    [Fact]
    public void The_command_refuses_what_it_cannot_list()
    {
        void Refused(string message, params string[] args)
        {
            var (code, stdout, stderr) = RunCell(args);
            Assert.True(code == 2, $"{string.Join(' ', args)}: exit {code}\n{stdout}{stderr}");
            Assert.Contains(message, stdout + stderr);
            Assert.Contains("RESULT: ", stdout);
        }
        Refused("--at is a point in a cell, so give the cell too", "--at", "0", "0", "0", "5");
        Refused("not two of them", "N_Room", "--near-ref", "N_Trigger", "5");
        Refused("--up goes with --near-ref or --at only", "N_Room", "--up", "2");
        Refused("--script goes with --near-ref or --at only", "--ref", "N_Trigger", "--script", "X");
        Refused("--near-ref: the radius must be a number above 0", "--near-ref", "N_Trigger", "0");
        Refused("--near-ref needs two values", "--near-ref", "N_Trigger");
        Refused("--at needs four values", "N_Room", "--at", "1", "2", "3");
        Refused("--at: x, y and z must be numbers", "N_Room", "--at", "1", "b", "3", "5");
        Refused("--down needs a number, 0 or more", "--near-ref", "N_Trigger", "5", "--down", "-1");
        Refused("is a CELL, not a placed reference; for a point in a cell give the cell and --at", "--near-ref", "N_Room", "5");
        Refused("is a REFR, not a cell; for what is near a reference use --near-ref", game.Trigger.ToString(), "--at", "0", "0", "0", "5");
        Refused("RESULT: NOT FOUND (no cell FFFFFF:Base.esm in 2 plugins)", "FFFFFF:Base.esm", "--at", "0", "0", "0", "5");
        Refused("RESULT: CANNOT CHECK (no keyword N_Typo in 2 plugins)", "--near-ref", "N_Trigger", "5", "--keyword", "N_Typo");
    }
}
