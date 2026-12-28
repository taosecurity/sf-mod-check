// The three check rules of 0.40.0. Two are for a fault seen in a real mod: perk-tab-count (Astroneer Reloaded 1.3.3, 20 perk effects that
// the game skips) and leveled-list-loop (none in a Data folder of 176 plugins, one in a released mod outside it). scene-stops-quest is for
// what BuildKit 0.6.0 to 0.12.0 wrote; it was proven on a small test plugin of ours built with 0.12.0, not on a real mod.
// The tests here use made-up plugins only.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class RealFaultTests
{
    const string Tabs = "perk-tab-count", Stops = "scene-stops-quest", Loop = "leveled-list-loop";
    /// <summary>A made-up name of the official pattern, and one of a mod.</summary>
    const string Official = "SFBGSFFF.esm", Mod = "RfMod.esm";
    const Scene.Flag StopQuest = (Scene.Flag)0x2, Start = (Scene.Flag)0x1;
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    static T Master<T>(World w, string file, Func<StarfieldMod, T> fill)
    {
        var m = Plugin.New(file, PluginStyle.Full, "test", "made-up master");
        var made = fill(m);
        PluginWriter.Write(m, w.Dir, w.Game, NoGap);
        w.Game.Open(file);
        return made;
    }

    static List<string> Texts(Result r, string rule)
    {
        Assert.DoesNotContain(r.Findings, f => f.Check == "read");   // a rule that stopped says so there
        Assert.All(r.Findings.Where(f => f.Check == rule), f => Assert.Equal("WARNING", f.Severity));
        return r.Findings.Where(f => f.Check == rule).Select(f => f.Text).ToList();
    }

    // ---- perk-tab-count ----

    static PerkEntryPointModifyValue Effect(int entryPoint, byte tabs) =>
        new() { EntryPoint = (APerkEntryPointEffect.EntryType)entryPoint, PerkConditionTabCount = tabs, Value = 1 };

    static Perk Perk(StarfieldMod m, string id, params APerkEffect[] effects)
    {
        var p = m.Perks.AddNew(id);
        foreach (var e in effects)
        {
            var rank = new PerkRank();
            rank.Effects.Add(e);
            p.Ranks.Add(rank);
        }
        return p;
    }

    [Fact]
    public void A_perk_effect_with_another_tab_count_than_the_games_is_a_warning()
    {
        using var w = new World();
        var theirs = Master(w, Official, m => Perk(m, "RF_Vanilla", Effect(170, 2), Effect(170, 2), Effect(195, 1)).FormKey);
        var r = w.Check(w.Build("tabs", m =>
        {
            Perk(m, "SFM_Wrong", Effect(170, 2), Effect(170, 0), Effect(195, 2));
            Perk(m, "SFM_Right", Effect(170, 2), Effect(195, 1));
            Perk(m, "SFM_NotInTheGame", Effect(39, 0));   // no official effect to compare with
            m.FormLists.AddNew("SFM_OnTheMaster").Items.Add(theirs.ToLink<IStarfieldMajorRecordGetter>());
        }));
        var texts = Texts(r, Tabs);
        Assert.Equal(2, texts.Count);
        Assert.Contains("rank 2, effect 1 (entry point 170, ModShipCargoMax) stores a condition tab count of 0, where the game has 2 for this entry point (2 official effects), so the game skips the effect", texts[0]);
        Assert.Contains("rank 3, effect 1 (entry point 195, ModShipWeaponAccuracy) stores a condition tab count of 2, where the game has 1 for this entry point (1 official effect)", texts[1]);
        Assert.All(texts, t => Assert.StartsWith("SFM_Wrong [PERK:", t));
    }

    [Fact]
    public void A_mods_master_says_nothing_about_the_games_tab_counts()
    {
        using var w = new World();
        var theirs = Master(w, Mod, m => Perk(m, "RF_Perk", Effect(170, 2)).FormKey);
        var r = w.Check(w.Build("tabsmod", m =>
        {
            Perk(m, "SFM_Perk", Effect(170, 0));
            m.FormLists.AddNew("SFM_OnTheMaster").Items.Add(theirs.ToLink<IStarfieldMajorRecordGetter>());
        }));
        Assert.Empty(Texts(r, Tabs));
    }

    // ---- scene-stops-quest ----

    static Scene Scene(StarfieldMod m, Quest q, string id, Scene.Flag flags)
    {
        var s = new Scene(m) { EditorID = id, Quest = q.ToNullableLink<IQuestGetter>(), Flags = flags };
        q.Scenes.Add(s);
        return s;
    }

    [Fact]
    public void A_scene_that_stops_a_quest_with_other_scenes_is_a_warning()
    {
        using var w = new World();
        var r = w.Check(w.Build("stops", m =>
        {
            var two = m.Quests.AddNew("SFM_Two");
            Scene(m, two, "SFM_First", StopQuest | Start);
            Scene(m, two, "SFM_Second", Start);
            Scene(m, m.Quests.AddNew("SFM_One"), "SFM_Only", StopQuest | Start);   // alone in its quest, as the game's are
            var gone = m.Quests.AddNew("SFM_Gone");
            Scene(m, gone, "SFM_Stays", StopQuest);
            Scene(m, gone, "SFM_Deleted", Start).IsDeleted = true;
        }));
        var text = Assert.Single(Texts(r, Stops));
        Assert.StartsWith("SFM_First [SCEN:", text);
        Assert.Contains("has the flag \"Stop quest on end\" (FNAM 0x2), and its quest SFM_Two [QUST:", text);
        Assert.EndsWith("has 2 scenes: the quest stops when this scene ends", text);
    }

    [Theory]
    [InlineData(false, 1)]   // the masters' quest has one scene, and the plugin adds one that stops the quest
    [InlineData(true, 0)]    // the masters have the case already: an override that keeps their flag isn't the plugin's fault
    public void The_masters_scenes_count_too(bool already, int warnings)
    {
        using var w = new World();
        var (quest, scene) = Master(w, Official, m =>
        {
            var q = m.Quests.AddNew("RF_Quest");
            var s = Scene(m, q, "RF_Scene", already ? StopQuest : Start);
            if (already) Scene(m, q, "RF_Scene2", StopQuest);
            return (q.FormKey, s.FormKey);
        });
        var r = w.Check(w.Build("stopsmaster" + already, m =>
        {
            var q = new Quest(quest, StarfieldRelease.Starfield) { EditorID = "RF_Quest" };
            m.Quests.Add(q);
            if (already) q.Scenes.Add(new Scene(scene, StarfieldRelease.Starfield) { EditorID = "RF_Scene", Quest = q.ToNullableLink<IQuestGetter>(), Flags = StopQuest });
            else Scene(m, q, "SFM_Added", StopQuest);
        }));
        Assert.Equal(warnings, Texts(r, Stops).Count);
    }

    // ---- leveled-list-loop ----

    static readonly string[] Kinds = ["LVLI", "LVLN", "LVLB", "LVLP", "LVSC"];

    /// <summary>A leveled list of a kind, and how to add an entry to it.</summary>
    static (FormKey Key, Action<FormKey> Add) List(StarfieldMod m, string kind, string id)
    {
        switch (kind)
        {
            case "LVLI":
                var i = m.LeveledItems.AddNew(id);
                return (i.FormKey, to => { var e = new LeveledItemEntry { Level = 1, Count = 1 }; e.Reference.SetTo(to); (i.Entries ??= []).Add(e); });
            case "LVLN":
                var n = m.LeveledNpcs.AddNew(id);
                return (n.FormKey, to => { var e = new LeveledNpcEntry { Level = 1, Count = 1 }; e.Reference.SetTo(to); (n.Entries ??= []).Add(e); });
            case "LVLB":
                var b = m.LeveledBaseForms.AddNew(id);
                return (b.FormKey, to => { var e = new LeveledBaseFormEntry { Level = 1, Count = 1 }; e.Reference.SetTo(to); (b.Entries ??= []).Add(e); });
            case "LVLP":
                var p = m.LeveledPackIns.AddNew(id);
                return (p.FormKey, to => { var e = new LeveledPackInEntry { Level = 1, Count = 1 }; e.Reference.SetTo(to); (p.Entries ??= []).Add(e); });
            default:
                var c = m.LeveledSpaceCells.AddNew(id);
                return (c.FormKey, to => { var e = new LeveledNpcEntry { Level = 1, Count = 1 }; e.Reference.SetTo(to); (c.Entries ??= []).Add(e); });
        }
    }

    public static IEnumerable<object[]> EachKind() => Kinds.Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(EachKind))]
    public void A_list_that_contains_itself_is_a_warning_in_every_kind(string kind)
    {
        using var w = new World();
        var r = w.Check(w.Build("loop" + kind, m =>
        {
            var (self, addSelf) = List(m, kind, "SFM_Self");
            var (other, _) = List(m, kind, "SFM_Other");
            addSelf(other);
            addSelf(self);
            // three lists in a ring, and one outside that leads into it
            var ring = new[] { "SFM_R1", "SFM_R2", "SFM_R3" }.Select(n => List(m, kind, n)).ToList();
            for (int i = 0; i < 3; i++) ring[i].Add(ring[(i + 1) % 3].Key);
            List(m, kind, "SFM_IntoTheRing").Add(ring[0].Key);
            // the same list twice, by two ways, is no loop
            var (top, addTop) = List(m, kind, "SFM_Top");
            var (mid, addMid) = List(m, kind, "SFM_Mid");
            addTop(mid);
            addTop(other);
            addMid(other);
        }));
        var texts = Texts(r, Loop);
        Assert.Equal(2, texts.Count);
        Assert.Matches($@"^SFM_Self \[{kind}:\S+\] contains itself: entry 2 is the list itself$", texts[0]);
        Assert.Matches($@"^SFM_R1 \[{kind}:\S+\] contains itself through 2 other lists: SFM_R1 \[\S+\] \(entry 1\) -> SFM_R2 \[\S+\] \(entry 1\) -> SFM_R3 \[\S+\] \(entry 1\) -> SFM_R1 \[\S+\]$", texts[1]);
    }

    [Fact]
    public void A_loop_through_a_masters_list_is_found_and_the_plugins_copy_counts()
    {
        using var w = new World();
        // the master's outer list has the inner one; its own loop is not the plugin's to report
        var (outer, inner) = Master(w, Mod, m =>
        {
            var o = List(m, "LVLI", "RF_Outer");
            var i = List(m, "LVLI", "RF_Inner");
            o.Add(i.Key);
            var l = List(m, "LVLI", "RF_MastersLoop");
            l.Add(l.Key);
            return (o.Key, i.Key);
        });
        LeveledItem Inner(params FormKey[] entries)
        {
            var l = new LeveledItem(inner, StarfieldRelease.Starfield) { EditorID = "RF_Inner", Entries = [] };
            foreach (var to in entries) { var e = new LeveledItemEntry { Level = 1, Count = 1 }; e.Reference.SetTo(to); l.Entries.Add(e); }
            return l;
        }
        var text = Assert.Single(Texts(w.Check(w.Build("loopmaster", m => m.LeveledItems.Add(Inner(outer)))), Loop));
        Assert.StartsWith("RF_Inner [LVLI:", text);
        Assert.Contains("contains itself through another list: RF_Inner", text);
        Assert.Contains(" -> RF_Outer [LVLI:", text);
        Assert.Empty(Texts(w.Check(w.Build("nolooptomaster", m => m.LeveledItems.Add(Inner()))), Loop));
    }

    [Fact]
    public void An_official_plugins_scenes_and_lists_go_to_the_log_only()
    {
        // SFBGS050.esm has a quest whose three scenes all stop it
        using var w = new World();
        void Fill(StarfieldMod m)
        {
            var q = m.Quests.AddNew("SFM_Two");
            Scene(m, q, "SFM_First", StopQuest);
            Scene(m, q, "SFM_Second", StopQuest);
            var (self, add) = List(m, "LVLI", "SFM_Self");
            add(self);
        }
        var mods = w.Check(w.Build("notofficial", Fill));
        Assert.Equal((2, 1), (Texts(mods, Stops).Count, Texts(mods, Loop).Count));
        var official = w.Check(w.Build("SFBGSFFE", Fill));
        Assert.Equal((0, 0), (Texts(official, Stops).Count, Texts(official, Loop).Count));
    }
}
