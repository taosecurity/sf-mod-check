// The corrected names of Misread.cs (0.38.1) on the game's own Starfield.esm: for each set, what the name says is true of the records that have it.
// The whole counts, fits and misfits, are in NOTES.md ("the names in Misread.cs, module N02"). Skipped where the game isn't installed.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public sealed class GamesFile : IDisposable
{
    readonly GameData? data;
    public readonly IStarfieldModGetter? Mod;

    public GamesFile()
    {
        if (!File.Exists(Path.Combine(NeedsStarfieldFactAttribute.Data, "Starfield.esm"))) return;
        data = new GameData(NeedsStarfieldFactAttribute.Data);
        Mod = data.Open("Starfield.esm");
    }

    public void Dispose() => data?.Dispose();
}

public class NamesGameTests(GamesFile file) : IClassFixture<GamesFile>
{
    IStarfieldModGetter Game => file.Mod!;

    /// <summary>The field's value as the commands show it.</summary>
    static string Shown(object holder, string field) => Misread.Value(holder, field, holder.GetType().GetProperty(field)!.GetValue(holder))?.ToString() ?? "";

    static bool Has(object holder, string field, string flag) =>
        Misread.Value(holder, field, holder.GetType().GetProperty(field)!.GetValue(holder)) is Enum e && e.HasFlag((Enum)Enum.Parse(e.GetType(), flag));

    /// <summary>At least this part of them is as the name says, and there are at least as many of them.</summary>
    static void Mostly<T>(IEnumerable<T> all, int least, double part, Func<T, bool> fits)
    {
        var (n, ok) = (0, 0);
        foreach (var x in all) { n++; if (fits(x)) ok++; }
        Assert.True(n >= least && ok >= n * part, $"{ok} of {n}");
    }

    [NeedsStarfieldFact]
    public void Doors_that_make_no_detection_event_have_the_sound_level_None()
    {
        Mostly(Game.Doors.Where(d => d.EditorID?.Contains("NoDetection", StringComparison.OrdinalIgnoreCase) == true), 5, 1, d => Shown(d, "SoundLevel") == "None");
        Mostly(Game.Weapons.Where(w => w.EditorID is { } id && (id.Contains("Knife") || id.Contains("Wakizashi") || id.Contains("Osmium"))), 3, 0.5, w => Shown(w, "SoundLevel") is "Silent");
    }

    // 13,426 of 13,915 scene actors have 0x8, which the Creation Kit shows as "Scene Packages Only"
    [NeedsStarfieldFact]
    public void Most_scene_actors_run_only_the_scenes_packages() =>
        Mostly(Game.Quests.SelectMany(q => q.Scenes).SelectMany(s => s.Actors), 10000, 0.9, a => Shown(a, "Flags").Contains("RunOnlyScenePackages"));

    [NeedsStarfieldFact]
    public void The_spotlight_flags_are_on_spotlights()
    {
        Mostly(Game.Lights.Where(l => Has(l, "Flags", "FocusSpotlightBeam")), 100, 1, l => l.Type != Light.LightType.Omnidirectional);
        Mostly(Game.Lights.Where(l => Has(l, "Flags", "IsDirectSpotlight")), 20, 0.9, l => l.Type != Light.LightType.Omnidirectional);
        Mostly(Game.Lights.Where(l => l.EditorID?.Contains("_ND_") == true), 5, 1, l => Has(l, "Flags", "DisableDistanceAttenuation"));
    }

    [NeedsStarfieldFact]
    public void Most_lights_are_on_all_layers() => Mostly(Game.Lights, 1000, 0.9, l => Shown(l, "Layer") == "All");

    [NeedsStarfieldFact]
    public void Factions_without_the_crimes_bit_dont_show_it()
    {
        Mostly(Game.Factions.Where(f => ((uint)f.Flags & 0x30000) == 0x30000), 10, 1, f => Has(f, "Flags", "IgnorePiracy") && Has(f, "Flags", "IgnoreSmuggling"));
        Assert.DoesNotContain(Game.Factions, f => Shown(f, "Flags").Contains("ReportCrimesByMembersAgainstMembers"));
    }

    [NeedsStarfieldFact]
    public void Weapon_drawn_ready_packages_have_the_weapon_drawn() => Mostly(Game.Packages.Where(p => Has(p, "Flags", "WeaponDrawnReady")), 40, 1, p => Has(p, "Flags", "WeaponDrawn"));

    [NeedsStarfieldFact]
    public void Models_that_support_a_swap_have_one()
    {
        Mostly(Game.MoveableStatics.Where(m => m.Model?.Flags != null && Has(m.Model, "Flags", "SupportModelOnlySwap")), 300, 0.95, m => m.Model!.MaterialSwaps?.Count > 0);
        Mostly(Game.MoveableStatics.Where(m => m.Model?.Flags == null || !Has(m.Model, "Flags", "SupportModelOnlySwap")), 300, 0.95, m => !(m.Model?.MaterialSwaps?.Count > 0));
    }

    [NeedsStarfieldFact]
    public void Races_call_the_beard_slot_Beard_themselves()
    {
        var slots = Game.Races.SelectMany(r => ((System.Collections.IEnumerable)Misread.Value(r, "BipedObjects", r.BipedObjects)!).Cast<KeyValuePair<Misread.BipedSlot, IBipedObjectDataGetter>>())
            .Where(s => s.Value.Name.Length > 0).ToList();
        Mostly(slots.Where(s => s.Key.ToString() == "Beard"), 3, 1, s => s.Value.Name.Contains("Beard", StringComparison.OrdinalIgnoreCase));
        Mostly(slots.Where(s => s.Key.ToString() == "Body"), 10, 1, s => s.Value.Name.Contains("Body", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Every name of BipedSlot, on every race: a race that names the slot itself has the same name (HumanCrowdRace's slot 1 is "Hat/Hair", where others have "Morph Hair").</summary>
    [NeedsStarfieldFact]
    public void No_race_calls_a_named_slot_anything_else()
    {
        static string Letters(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        var own = Game.Races.SelectMany(r => r.BipedObjects.Where(s => s.Value.Name.Length > 0).Select(s => (Race: r.EditorID, Slot: (Misread.BipedSlot)(int)s.Key, s.Value.Name))).ToList();
        Assert.Empty(own.Where(s => Enum.IsDefined(s.Slot) && Letters(s.Name) != Letters(s.Slot.ToString())).Select(s => $"{s.Race} calls {s.Slot} \"{s.Name}\""));
        Assert.Empty(Enum.GetValues<Misread.BipedSlot>().Where(n => n != Misread.BipedSlot.None && !own.Any(s => s.Slot == n)));
    }

    [NeedsStarfieldFact]
    public void Face_light_addons_are_called_that() => Mostly(Game.ArmorAddons.Where(a => a.FirstPersonFlags != null && Has(a, "FirstPersonFlags", "FaceLights")), 5, 1, a => a.EditorID!.Contains("FaceLight", StringComparison.OrdinalIgnoreCase));

    [NeedsStarfieldFact]
    public void Every_footprint_size_has_a_name() =>
        Mostly(Game.Statics.Where(s => s.ObjectPaletteDefaults != null), 1000, 1, s => !int.TryParse(Shown(s.ObjectPaletteDefaults!, "FootprintSize"), out _));

    [NeedsStarfieldFact]
    public void Projectiles_with_the_upper_flag_2_have_an_explosion() => Mostly(Game.Projectiles.Where(p => (int.Parse(Shown(p, "Type")) & 2) != 0), 10, 1, p => !p.Explosion.IsNull);

    [NeedsStarfieldFact]
    public void Interior_gravity_is_1_nearly_everywhere() =>
        Mostly(Game.Cells.SelectMany(b => b.SubBlocks).SelectMany(b => b.Cells).Where(c => c.Lighting != null), 1000, 0.95, c => c.Lighting!.DirectionalFade == 1f);

    [NeedsStarfieldFact]
    public void Quests_with_story_manager_conditions_are_in_a_story_manager_node()
    {
        var nodes = Game.EnumerateMajorRecords<IStoryManagerQuestNodeGetter>().SelectMany(n => n.Quests).Select(q => q.Quest.FormKey).ToHashSet();
        Mostly(Game.Quests.Where(q => q.UnusedConditions?.Count > 0), 300, 0.9, q => nodes.Contains(q.FormKey));
    }

    [NeedsStarfieldFact]
    public void A_parent_combination_index_is_another_entry_of_the_same_list() =>
        Mostly(Game.Weapons.Where(w => w.ObjectTemplates != null).SelectMany(w => w.ObjectTemplates!.Select((t, i) => (t, i, n: w.ObjectTemplates!.Count))).Where(x => x.t.AddonIndex != -1), 100, 1,
            x => x.t.AddonIndex >= 0 && x.t.AddonIndex < x.n && x.t.AddonIndex != x.i);

    [NeedsStarfieldFact]
    public void A_navmeshs_grid_square_is_its_width_through_the_number_of_squares() =>
        Mostly(Game.EnumerateMajorRecords<INavigationMeshGetter>().Select(n => n.NavmeshGeometry).Where(g => g is { GridSize: > 1 }).Take(500), 500, 1,
            g => Math.Abs(g!.GridMaxDistance.X * g.GridSize - (g.GridMax.X - g.GridMin.X)) < 0.5 && Math.Abs(g.GridMaxDistance.Y * g.GridSize - (g.GridMax.Y - g.GridMin.Y)) < 0.5);

    [NeedsStarfieldFact]
    public void An_enable_points_reference_has_that_enable_parent()
    {
        var points = Game.Locations.SelectMany(l => (l.MasterEnablePointReferences ?? []).Concat(l.AddedEnablePointReferences ?? [])).Where(p => p.Actor.FormKey.ModKey == Game.ModKey).GroupBy(p => p.Actor.FormKey).ToDictionary(p => p.Key, p => p.First().Ref.FormKey);
        var placed = Game.Cells.SelectMany(b => b.SubBlocks).SelectMany(b => b.Cells).SelectMany(c => c.Persistent.Concat(c.Temporary)).OfType<IPlacedObjectGetter>().Where(r => points.ContainsKey(r.FormKey)).Take(100);
        Mostly(placed, 20, 1, r => r.EnableParent?.Reference.FormKey == points[r.FormKey]);
    }

    /// <summary>Added to its light's own inner angle, a placed light's InnerFOV is an angle again.</summary>
    [NeedsStarfieldFact]
    public void A_placed_lights_inner_angle_is_one_on_its_light()
    {
        var spots = Game.Lights.Where(l => l.Type == Light.LightType.ShadowSpotlight).ToDictionary(l => l.FormKey, l => l.InnerFOV);
        var lamps = Game.Cells.SelectMany(b => b.SubBlocks).SelectMany(b => b.Cells).SelectMany(c => c.Persistent.Concat(c.Temporary)).OfType<IPlacedObjectGetter>()
            .Where(r => r.Lighting is { } x && x.NearClip != 0 && spots.ContainsKey(r.Base.FormKey)).Take(300);
        Mostly(lamps, 100, 0.95, r => spots[r.Base.FormKey] + r.Lighting!.NearClip is >= 0 and <= 180);
    }
}
