// sf-mod-check: what a leveled list can give (ListOdds.cs, catalog M3-9). Made-up plugins only.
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

public class ListOddsTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    const LeveledItem.Flag All = LeveledItem.Flag.CalculateFromAllLevelsLessThanOrEqualPlayer, Each = LeveledItem.Flag.CalculateForEachItemInCount,
        UseAll = LeveledItem.Flag.UseAll, Stack = LeveledItem.Flag.EvalAsStack;

    static ConditionFloat Cond(FormKey perk)
    {
        var d = new HasPerkConditionData();
        d.FirstParameter.Link.SetTo(perk);
        return new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1, Data = d };
    }

    static LeveledItemEntry E(FormKey to, int level = 1, int count = 1, int none = 0, params ConditionFloat[] conds)
    {
        var e = new LeveledItemEntry { Level = (short)level, Count = (short)count, ChanceNone = new Percent(none / 100.0) };
        e.Reference.SetTo(to);
        foreach (var c in conds) e.Conditions.Add(c);
        return e;
    }

    /// <summary>LoBase.esm: items LO_A to LO_D, a perk, and what change adds. Mod adds a plugin on it, last in the load order.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data;
        readonly List<string> order = ["*LoBase.esm"];
        public IReadOnlyList<string> Order => order;
        public readonly FormKey A, B, C, D, Perk;
        public FormKey List;

        public Game(Func<StarfieldMod, Game, FormKey> change)
        {
            Data = Sub("Data");
            var b = Plugin.New("LoBase.esm", PluginStyle.Full, "test", "made-up base");
            (A, B, C, D) = (b.MiscItems.AddNew("LO_A").FormKey, b.MiscItems.AddNew("LO_B").FormKey, b.MiscItems.AddNew("LO_C").FormKey, b.MiscItems.AddNew("LO_D").FormKey);
            Perk = b.Perks.AddNew("LO_Perk").FormKey;
            List = change(b, this);
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        public Game Mod(string name, Action<StarfieldMod, IStarfieldModGetter> change)
        {
            var m = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            change(m, g.Open("LoBase.esm"));
            PluginWriter.Write(m, Data, g, NoGap);
            order.Add("*" + name);
            return this;
        }

        /// <summary>A plugin that changes the asked item list.</summary>
        public Game Edit(string name, Action<LeveledItem> change) =>
            Mod(name, (m, b) => change(m.LeveledItems.GetOrAddAsOverride(b.LeveledItems[List])));

        /// <param name="leftOut">records Mutagen can't read in the last plugin</param>
        public ListOddsResult Run(int level = 1, FormKey? list = null, params FormKey[] leftOut)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, order);
            var lo = LoadOrderSetup.Build(Data, txt);
            try
            {
                Assert.Empty(lo.Problems);
                if (leftOut.Length > 0) ReadRepair.Remember(lo.Plugins[^1].Mod, [], leftOut);
                var ids = lo.Plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
                return ListOdds.Run(new ListOddsSettings(list ?? List, level, lo.Plugins, ids));
            }
            finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
        }
    }

    static LeveledItem Items(StarfieldMod m, string name, LeveledItem.Flag flags, params LeveledItemEntry[] entries)
    {
        var l = m.LeveledItems.AddNew(name);
        l.Flags = flags;
        l.Entries = [.. entries];
        return l;
    }

    static ListOddsResult Roll(Func<StarfieldMod, Game, FormKey> make, int level = 1)
    {
        using var g = new Game(make);
        return g.Run(level);
    }

    static void Chance(ListOddsResult r, string item, double chance, double? average = null)
    {
        var i = Assert.Single(r.Items, x => x.Name.StartsWith(item + " ", StringComparison.Ordinal));
        Assert.Equal(chance, i.Chance, 6);
        if (average is { } a) Assert.Equal(a, i.Average, 6);
    }

    static string Text(ListOddsResult r, int max = 0) => string.Join("\n", ListOdds.Lines(r, max));

    [Fact]
    public void Pick_one_shares_the_chance_and_a_chance_of_none_gives_nothing()
    {
        var r = Roll((m, g) =>
        {
            var l = Items(m, "LO_List", All, E(g.A), E(g.A), E(g.B, none: 50), E(g.C, count: 3));
            l.ChanceNone = 20;
            return l.FormKey;
        });
        Chance(r, "LO_A", 0.4);
        Chance(r, "LO_B", 0.1);
        Chance(r, "LO_C", 0.2, 0.6);
        Assert.Equal(0.3, r.Nothing, 6);
        Assert.Equal([0.2, 0.2, 0.1, 0.2], r.Entries.Select(e => Math.Round(e.Chance, 6)));
        Assert.Contains(r.Assumed, a => a.Contains("same chance"));
        Assert.Empty(r.Never);
        Assert.Empty(r.NotChecked);
    }

    [Fact]
    public void Without_the_all_levels_flag_only_the_closest_level_counts()
    {
        FormKey Make(StarfieldMod m, Game g, LeveledItem.Flag f) => Items(m, "LO_List", f, E(g.A, 1), E(g.B, 10), E(g.C, 10), E(g.D, 30)).FormKey;
        var close = Roll((m, g) => Make(m, g, 0), 20);
        Assert.Equal(["LO_B", "LO_C"], close.Items.Select(i => i.Name.Split(' ')[0]));
        Assert.Contains("the closest to 20", close.Entries[0].Why);
        Assert.Equal("its level 30 is above 20", close.Entries[3].Why);
        Assert.DoesNotContain(close.Entries, e => e.Never);
        Chance(Roll((m, g) => Make(m, g, All), 20), "LO_A", 1 / 3.0);
    }

    [Fact]
    public void Below_every_level_the_list_gives_nothing()
    {
        var r = Roll((m, g) => Items(m, "LO_List", All, E(g.A, 10)).FormKey, 5);
        Assert.Equal(1, r.Nothing);
        Assert.Empty(r.Items);
        Assert.Empty(r.Never);
        Assert.Null(Assert.Single(r.Shares).Share);
    }

    [Fact]
    public void Use_all_gives_each_entry_with_its_own_roll()
    {
        var r = Roll((m, g) => Items(m, "LO_List", UseAll, E(g.A, 1, none: 50), E(g.B, 5, 2, 50), E(g.C, 50)).FormKey, 10);
        Chance(r, "LO_A", 0.5);
        Chance(r, "LO_B", 0.5, 1);
        Assert.Equal(0.25, r.Nothing, 6);
        Assert.Equal(2, r.Items.Count);
        Assert.Null(Assert.Single(r.Shares).Share);
    }

    [Fact]
    public void A_nested_list_is_rolled_once_or_for_each_in_count()
    {
        ListOddsResult Make(LeveledItem.Flag f) => Roll((m, g) =>
        {
            var child = Items(m, "LO_Child", All | f, E(g.A), E(g.B));
            return Items(m, "LO_List", All, E(child.FormKey, count: 2)).FormKey;
        });
        var once = Make(0);
        Chance(once, "LO_A", 0.5, 1);
        Assert.Equal("LO_Child", Assert.Single(once.Nested).List.Split(' ')[0]);
        Chance(Make(Each), "LO_A", 0.75, 1);
    }

    [Fact]
    public void The_chance_of_none_comes_from_the_winning_global()
    {
        using var g = new Game((m, x) =>
        {
            var glob = m.Globals.AddNew("LO_None");
            glob.Data = 25;
            var l = Items(m, "LO_List", All, E(x.A));
            l.ChanceNone = 90;
            l.UseChanceNoneGlobal.SetTo(glob.FormKey);
            return l.FormKey;
        });
        var r = g.Run();
        Assert.Equal(0.25, r.Nothing, 6);
        Assert.Contains(r.Assumed, a => a.Contains("LO_None") && a.Contains("25"));
        g.Mod("LoMod.esm", (m, b) => m.Globals.GetOrAddAsOverride(b.Globals.First()).Data = 100);
        r = g.Run();
        Assert.Equal(1, r.Nothing, 6);
        Assert.Empty(r.Never);   // the game can change a global
    }

    [Fact]
    public void A_stack_goes_on_when_an_entry_gives_nothing()
    {
        var r = Roll((m, g) => Items(m, "LO_List", All | Stack, E(g.A, none: 50), E(g.B, none: 50), E(g.C)).FormKey);
        Chance(r, "LO_A", 0.5);
        Chance(r, "LO_B", 0.25);
        Chance(r, "LO_C", 0.25);
        Assert.Equal(0, r.Nothing, 6);
        Assert.Empty(r.Never);
    }

    [Fact]
    public void An_entry_below_an_unconditioned_one_never_appears_in_a_stack()
    {
        ListOddsResult Make(LeveledItem.Flag f) => Roll((m, g) => Items(m, "LO_List", All | f, E(g.A, conds: Cond(g.Perk)), E(g.B), E(g.C, conds: Cond(g.Perk))).FormKey);
        var r = Make(Stack);
        var never = Assert.Single(r.Never);
        Assert.Equal(3, never.Index);
        Assert.Contains("entry 2 above it has no condition", never.Text);
        Assert.True(r.Entries[2].Never);
        Assert.False(r.Entries[1].Never);   // it appears when the first entry's condition fails
        Assert.Contains("can appear only when they aren't", r.Entries[1].Why);
        Assert.Equal([1, 3], r.Conditional.Select(c => c.Index!.Value));
        Assert.Contains("with the perk LO_Perk", r.Conditional[0].Text);
        Assert.Empty(Make(0).Never);   // a random pick reaches every entry
    }

    [Fact]
    public void A_blocker_that_starts_later_or_can_give_nothing_does_not_block()
    {
        var later = Roll((m, g) => Items(m, "LO_List", All | Stack, E(g.A, 10), E(g.B)).FormKey, 20);
        Assert.Empty(later.Never);
        Assert.Equal("entry 1 above it has no condition and always gives something at this level", later.Entries[1].Why);
        Assert.Empty(Roll((m, g) =>
        {
            var child = Items(m, "LO_Child", All, E(g.A, conds: Cond(g.Perk)));
            return Items(m, "LO_List", All | Stack, E(child.FormKey), E(g.B)).FormKey;
        }).Never);
        // the third entry starts at 10, where the first one always gives something; the second has levels 5 to 9
        var r = Roll((m, g) => Items(m, "LO_List", All | Stack, E(g.A, 10), E(g.C, 5), E(g.B, 10)).FormKey, 20);
        Assert.Equal(3, Assert.Single(r.Never).Index);
    }

    [Fact]
    public void Entries_that_give_nothing_are_named_with_the_reason()
    {
        var r = Roll((m, g) =>
        {
            var empty = Items(m, "LO_Empty", All);
            var off = Items(m, "LO_Off", All, E(g.A));
            off.ChanceNone = 100;
            return Items(m, "LO_List", All, E(g.A), E(g.B, none: 100), E(empty.FormKey), E(off.FormKey), E(FormKey.Null)).FormKey;
        });
        string[] want = ["chance of none is 100%", "LO_Empty", "LO_Off", "points to nothing"];
        for (int i = 0; i < want.Length; i++)
        {
            Assert.True(r.Entries[i + 1].Never);
            Assert.Contains(want[i], r.Entries[i + 1].Why);
        }
        Assert.Equal(6, r.Never.Count);   // the four entries, the empty list and the list turned off
        Assert.Equal(0.8, r.Nothing, 6);
    }

    [Fact]
    public void An_entry_to_a_record_nobody_has_is_named()
    {
        var r = Roll((m, g) => Items(m, "LO_List", All, E(g.A), E(new FormKey(m.ModKey, 0xABCDEF))).FormKey);
        Assert.Contains("isn't in this load order", Assert.Single(r.Never).Text);
        Assert.Equal(0.5, r.Nothing, 6);
    }

    [Fact]
    public void A_list_that_contains_itself_is_cut_and_said()
    {
        var r = Roll((m, g) =>
        {
            var l = Items(m, "LO_List", All, E(g.A));
            var child = Items(m, "LO_Child", All, E(l.FormKey), E(g.B));
            l.Entries!.Add(E(child.FormKey));
            return l.FormKey;
        });
        Assert.Contains("LO_Child", Assert.Single(r.NotChecked));
        Assert.Contains("leads back", r.NotChecked[0]);
        Chance(r, "LO_A", 0.5);
        Chance(r, "LO_B", 0.25);
        Assert.Empty(r.Never);
        Assert.Contains("1 not checked", ListOdds.Summary(r));
    }

    [Fact]
    public void Each_entry_names_the_plugin_that_added_or_changed_it()
    {
        using var g = new Game((m, x) => Items(m, "LO_List", All, E(x.A), E(x.B)).FormKey);
        g.Edit("LoOne.esm", l => { l.Entries!.Insert(0, E(g.C)); l.Entries![2].Level = 2; });
        g.Edit("LoTwo.esm", l => { l.Entries!.Clear(); l.Entries!.AddRange([E(g.D), E(g.C), E(g.A), E(g.B, 2), E(g.B, 3)]); });
        var r = g.Run(5);
        Assert.Equal(["LoTwo.esm", "LoOne.esm", "LoBase.esm", "LoBase.esm", "LoTwo.esm"], r.Entries.Select(e => e.AddedBy));
        Assert.Equal([null, null, null, "LoOne.esm", null], r.Entries.Select(e => e.ChangedBy));
        Assert.Equal(["LoBase.esm", "LoOne.esm", "LoTwo.esm"], r.Copies);
        Assert.Equal([("LoBase.esm", 2, 0.4), ("LoOne.esm", 1, 0.2), ("LoTwo.esm", 2, 0.4)], r.Shares.Select(x => (x.Plugin, x.Entries, Math.Round(x.Share!.Value, 6))));
        Assert.Contains("from LoBase.esm, changed by LoOne.esm", Text(r));
    }

    [Fact]
    public void Npc_ship_and_pack_in_lists_are_read_with_their_own_flags()
    {
        FormKey npcs = default, ships = default, packs = default;
        using var g = new Game((m, x) =>
        {
            var (n1, n2) = (m.Npcs.AddNew("LO_N1").FormKey, m.Npcs.AddNew("LO_N2").FormKey);
            var ln = m.LeveledNpcs.AddNew("LO_Npcs");
            ln.Flags = LeveledNpc.Flag.CalculateAll | LeveledNpc.Flag.CalculateFromAllLevelsLessThanOrEqualPlayer;
            foreach (var n in new[] { n1, n2 }) { var e = new LeveledNpcEntry { Level = 1, Count = 5 }; e.Reference.SetTo(n); (ln.Entries ??= []).Add(e); }
            var (s1, s2) = (m.GenericBaseForms.AddNew("LO_S1").FormKey, m.GenericBaseForms.AddNew("LO_S2").FormKey);
            var lb = m.LeveledBaseForms.AddNew("LO_Ships");
            foreach (var (s, l) in new[] { (s1, 1), (s2, 20) }) { var e = new LeveledBaseFormEntry { Level = (short)l, Count = 1 }; e.Reference.SetTo(s); (lb.Entries ??= []).Add(e); }
            var (p1, p2) = (m.PackIns.AddNew("LO_P1").FormKey, m.PackIns.AddNew("LO_P2").FormKey);
            var lp = m.LeveledPackIns.AddNew("LO_Packs");
            lp.Flags = LeveledPackIn.Flag.EvalAsStack;
            foreach (var p in new[] { p1, p2 }) { var e = new LeveledPackInEntry { Level = 1, Count = 1 }; e.Reference.SetTo(p); (lp.Entries ??= []).Add(e); }
            (npcs, ships, packs) = (ln.FormKey, lb.FormKey, lp.FormKey);
            return ln.FormKey;
        });
        var r = g.Run(1, npcs);
        Assert.Equal("LVLN", r.Type);
        Chance(r, "LO_N1", 0.5, 0.5);   // "Calculate All" still picks one, and the count isn't used
        r = g.Run(30, ships);
        Assert.Equal("LVLB", r.Type);
        Chance(r, "LO_S2", 1);
        Assert.Single(r.Items);
        r = g.Run(1, packs);
        Assert.Equal("LVLP", r.Type);
        Assert.Equal(2, Assert.Single(r.Never).Index);
    }

    [Fact]
    public void A_partial_copy_is_said_and_not_counted()
    {
        using var g = new Game((m, x) => Items(m, "LO_List", All, E(x.A)).FormKey);
        g.Edit("LoPart.esm", l => { l.Entries!.Clear(); l.MajorRecordFlagsRaw |= 0x4000; });
        var r = g.Run();
        Chance(r, "LO_A", 1);
        Assert.Contains("LoPart.esm is a partial form", Assert.Single(r.NotChecked));
        Assert.Equal("LoBase.esm", r.Winner);
    }

    [Fact]
    public void A_max_count_of_one_takes_the_first_that_gives_and_a_higher_one_is_said()
    {
        ListOddsResult Make(int max) => Roll((m, g) =>
        {
            var l = Items(m, "LO_List", UseAll, E(g.A, none: 90), E(g.B, count: 2), E(g.C));
            l.MaxCount = (byte)max;
            return l.FormKey;
        });
        var r = Make(1);
        Chance(r, "LO_A", 0.1);
        Chance(r, "LO_B", 0.9);
        Assert.Equal(2, r.Items.Count);
        Assert.Contains("entry 2 above it", r.Entries[2].Why);
        Assert.Empty(r.Never);   // no page says how a max count is read
        Assert.Contains(r.Assumed, a => a.Contains("max count of 1"));
        r = Make(3);
        Chance(r, "LO_C", 1);
        Assert.Contains("max count is 3 and it can give 4", Assert.Single(r.NotChecked));
        Assert.DoesNotContain(r.Assumed, a => a.Contains("averages"));
        Assert.Empty(Make(4).NotChecked);
        Assert.Contains(Make(1).Assumed, a => a.Contains("averages, which may be too high (1 list)"));
        // one nested list that gives several things: their chances may be too high too
        r = Roll((m, g) =>
        {
            var l = Items(m, "LO_List", UseAll, E(Items(m, "LO_Child", UseAll, E(g.A), E(g.B)).FormKey));
            l.MaxCount = 1;
            return l.FormKey;
        });
        Assert.Contains("a list in it can give 2", Assert.Single(r.NotChecked));
        // what a nested list gives counts too, and an entry above the level doesn't
        ListOddsResult Nested(int level) => Roll((m, g) =>
        {
            var child = Items(m, "LO_Child", UseAll, E(g.A), E(g.B), E(g.C));
            var l = Items(m, "LO_List", UseAll, E(g.D), E(child.FormKey, 5));
            l.MaxCount = 2;
            return l.FormKey;
        }, level);
        Assert.Contains("it can give 4", Assert.Single(Nested(5).NotChecked));
        Assert.Empty(Nested(1).NotChecked);
    }

    [Fact]
    public void What_the_odds_leave_out_is_said()
    {
        using var g = new Game((m, x) =>
        {
            var biome = m.Biomes.AddNew("LO_Biome");
            var child = Items(m, "LO_Child", All | LeveledItem.Flag.GetChanceFromRequiredBiome, E(x.A));
            child.RequiredBiome.SetTo(biome.FormKey);
            var l = Items(m, "LO_List", All | Stack | LeveledItem.Flag.DoAllBeforeRepeating, E(child.FormKey), E(x.B));
            l.FilterKeywordChances = [new FilterKeywordChance()];
            return l.FormKey;
        });
        var r = g.Run();
        Assert.Contains("comes from a biome", Assert.Single(r.NotChecked));
        Assert.Contains("needs LO_Biome", Assert.Single(r.Conditional).Text);
        Assert.Empty(r.Never);   // the nested list may give nothing outside the biome
        Assert.Contains(r.Assumed, a => a.Contains("Do All Before Repeating"));
        Assert.Contains(r.Assumed, a => a.Contains("filter keyword chances"));
    }

    [Fact]
    public void An_npc_list_below_its_levels_may_shift_up()
    {
        using var g = new Game((m, x) =>
        {
            var l = m.LeveledNpcs.AddNew("LO_Npcs");
            l.Flags = LeveledNpc.Flag.AllowShiftUp;
            var e = new LeveledNpcEntry { Level = 10, Count = 1 };
            e.Reference.SetTo(m.Npcs.AddNew("LO_N1").FormKey);
            l.Entries = [e];
            return l.FormKey;
        });
        Assert.Contains("Allow Shift Up", Assert.Single(g.Run(5).NotChecked));
        Assert.Empty(g.Run(10).NotChecked);
    }

    [Fact]
    public void A_nested_list_that_may_shift_up_is_not_called_never()
    {
        using var g = new Game((m, x) =>
        {
            LeveledNpc Npcs(string name, params (FormKey To, short Level)[] to)
            {
                var l = m.LeveledNpcs.AddNew(name);
                l.Entries = [];
                foreach (var (t, lv) in to) { var e = new LeveledNpcEntry { Level = lv, Count = 1 }; e.Reference.SetTo(t); l.Entries.Add(e); }
                return l;
            }
            var (n1, n2) = (m.Npcs.AddNew("LO_N1").FormKey, m.Npcs.AddNew("LO_N2").FormKey);
            var child = Npcs("LO_Child", (n1, 10));
            child.Flags = LeveledNpc.Flag.AllowShiftUp;
            return Npcs("LO_List", (child.FormKey, 1), (n2, 5)).FormKey;
        });
        Assert.Empty(g.Run(20).Never);
    }

    [Fact]
    public void Deleted_targets_and_lists_give_nothing()
    {
        using var g = new Game((m, x) => Items(m, "LO_List", All, E(x.A), E(Items(m, "LO_Child", All, E(x.B)).FormKey), E(x.C)).FormKey);
        g.Mod("LoDel.esm", (m, b) =>
        {
            m.MiscItems.GetOrAddAsOverride(b.MiscItems[g.A]).IsDeleted = true;
            m.LeveledItems.GetOrAddAsOverride(b.LeveledItems.First(l => l.EditorID == "LO_Child")).IsDeleted = true;
        });
        var r = g.Run();
        Assert.Equal([1, 2], r.Never.Select(n => n.Index!.Value));
        Assert.All(r.Never, n => Assert.Contains("is marked deleted in LoDel.esm", n.Text));
        Assert.Equal(2 / 3.0, r.Nothing, 6);
        // a later copy that is a partial form, or can't be read, isn't taken for a restored record
        g.Mod("LoPart.esm", (m, b) => m.MiscItems.GetOrAddAsOverride(b.MiscItems[g.A]).MajorRecordFlagsRaw |= 0x4000);
        Assert.Equal([1, 2], g.Run().Never.Select(n => n.Index!.Value));
        r = g.Run(1, null, g.A);
        Assert.Equal(2, Assert.Single(r.Never).Index);
        Assert.Contains("LoPart.esm", Assert.Single(r.NotChecked));
        g.Edit("LoGone.esm", l => l.IsDeleted = true);
        Assert.Contains("is marked deleted in LoGone.esm", g.Run().Problem);
    }

    [Fact]
    public void Two_later_versions_of_one_entry_are_not_both_the_old_one()
    {
        using var g = new Game((m, x) => Items(m, "LO_List", All, E(x.B, 1)).FormKey);
        g.Edit("LoOne.esm", l => l.Entries![0].Level = 2);
        g.Edit("LoTwo.esm", l => l.Entries = [E(g.B, 3), E(g.B, 4)]);
        Assert.Equal([("LoBase.esm", "LoTwo.esm"), ("LoTwo.esm", null)], g.Run(5).Entries.Select(e => (e.AddedBy, e.ChangedBy)));
        // a merged patch that holds the first and the changed version: each keeps its origin
        g.Edit("LoMerge.esm", l => l.Entries = [E(g.B, 2), E(g.B, 1)]);
        Assert.Equal([("LoBase.esm", "LoOne.esm"), ("LoBase.esm", null)], g.Run(5).Entries.Select(e => (e.AddedBy, e.ChangedBy)));
    }

    [Fact]
    public void Junk_in_an_entrys_unused_bytes_is_no_change()
    {
        using var g = new Game((m, x) => Items(m, "LO_List", All, E(x.A, conds: Cond(x.Perk))).FormKey);
        g.Edit("LoJunk.esm", l => { l.Entries![0].Unused = 95; l.Entries[0].Unused2 = 3; });
        Assert.Null(Assert.Single(g.Run().Entries).ChangedBy);
        g.Edit("LoCond.esm", l => l.Entries![0].Conditions.Clear());
        Assert.Equal("LoCond.esm", Assert.Single(g.Run().Entries).ChangedBy);
    }

    [Fact]
    public void An_entry_that_gives_only_where_it_is_blocked_never_appears()
    {
        var r = Roll((m, g) =>
        {
            var child = Items(m, "LO_Child", All, E(g.B, 10));
            return Items(m, "LO_List", All | Stack, E(g.A, 10), E(child.FormKey, 1)).FormKey;
        }, 20);
        Assert.Equal(2, Assert.Single(r.Never).Index);
        Assert.Contains("entry 1 above it", r.Never[0].Text);
    }

    [Fact]
    public void A_condition_that_cannot_be_read_does_not_stop_the_report()
    {
        using var g = new Game((m, x) => Items(m, "LO_List", All, E(x.A, conds: Cond(x.Perk)), E(x.B)).FormKey);
        g.Edit("LoBad.esm", l => l.Entries!.Add(E(g.C)));
        var path = Path.Combine(g.Data, "LoBad.esm");
        var b = File.ReadAllBytes(path);
        int at = System.Text.Encoding.Latin1.GetString(b).IndexOf("CTDA", StringComparison.Ordinal);
        Assert.Equal(32, Bytes.U16(b, at + 4));
        // the field cut to 8 bytes, with the sizes around it kept right
        var rec = Bytes.Items(b).Last(i => i.Sig == "LVLI" && i.Off < at);
        foreach (var o in rec.Parents.Append(rec.Off)) Bytes.SetU32(b, o + 4, Bytes.U32(b, o + 4) - 24);
        Bytes.SetU16(b, at + 4, 8);
        File.WriteAllBytes(path, [.. b[..(at + 14)], .. b[(at + 38)..]]);
        var r = g.Run();
        Assert.Contains("LoBad.esm", Assert.Single(r.NotChecked));
        Assert.Equal(3, r.Entries.Count);
    }

    [Fact]
    public void Records_mutagen_cannot_read_are_said()
    {
        FormKey none = default, child = default;
        using var g = new Game((m, x) =>
        {
            var glob = m.Globals.AddNew("LO_None");
            glob.Data = 25;
            none = glob.FormKey;
            child = Items(m, "LO_Child", All, E(x.B)).FormKey;
            var l = Items(m, "LO_List", All, E(x.A), E(child));
            l.UseChanceNoneGlobal.SetTo(none);
            return l.FormKey;
        });
        g.Mod("LoMod.esm", (m, b) => m.FormLists.AddNew("LO_Links").Items.Add(g.A.ToLink<IStarfieldMajorRecordGetter>()));   // makes LoBase.esm its master
        Assert.Contains("LO_List", Assert.Single(g.Run(1, null, none).NotChecked));
        Assert.Contains($"[{child}] in LoMod.esm", Assert.Single(g.Run(1, null, child).NotChecked));
        // an item whose later copy can't be read is still an item
        Chance(g.Run(1, null, g.A), "LO_A", 0.375);
    }

    [Fact]
    public void A_count_above_32767_is_no_negative_one()
    {
        var r = Roll((m, g) => Items(m, "LO_List", All, E(g.A, count: 62500 - 65536)).FormKey);
        Chance(r, "LO_A", 1, 62500);
        Assert.Equal(62500, r.Entries[0].Count);
        Assert.Contains("count is 0", Assert.Single(Roll((m, g) => Items(m, "LO_List", All, E(g.A, count: 0)).FormKey).Never).Text);
    }

    [Fact]
    public void Shares_that_add_up_to_one_still_block()
    {
        var r = Roll((m, g) =>
        {
            var child = Items(m, "LO_Child", All, [.. Enumerable.Range(0, 49).Select(_ => E(g.A))]);
            return Items(m, "LO_List", All | Stack, E(child.FormKey), E(g.B)).FormKey;
        });
        Assert.Equal(0, r.Entries[1].Chance);
        Assert.Equal(2, Assert.Single(r.Never).Index);
        Assert.Equal(0, r.Nothing);
    }

    [Fact]
    public void A_record_that_is_no_list_is_a_problem()
    {
        using var g = new Game((m, x) => x.A);
        var r = g.Run();
        Assert.Contains("is no leveled", r.Problem);
        Assert.Equal(r.Problem, ListOdds.Summary(r));
        Assert.Equal([r.Problem!], ListOdds.Lines(r, 0));
        Assert.Throws<ArgumentException>(() => g.Run(0));
    }

    [Fact]
    public void The_text_says_when_it_is_cut_and_the_json_is_whole()
    {
        var r = Roll((m, g) => Items(m, "LO_List", All, E(g.A), E(g.B), E(g.C, none: 100)).FormKey);
        Assert.Contains("... and 2 more (--max 0 lists all)", Text(r, 1));
        Assert.DoesNotContain("--max", Text(r));
        Assert.Contains("1. 33.33%  LO_A", Text(r));
        Assert.Equal("2 results at level 1, 33.33% chance of nothing, 1 that can never appear, 0 with a condition", ListOdds.Summary(r));
        var j = JsonDocument.Parse(ListOdds.Json(r).ToJsonString()).RootElement;
        JsonShape.Exactly(j, "result", "problem:string?", "formKey:string", "name:string", "type:string", "level:number", "winner:string", "copies:array",
            "how:string", "nothing:number", "plugins:array", "entries:array", "results:array", "never:array", "conditional:array", "nested:array", "assumed:array", "notChecked:array");
        Assert.Equal(3, j.GetProperty("entries").GetArrayLength());
        JsonShape.Exactly(j.GetProperty("entries")[0], "entry", "entry:number", "target:string", "isList:bool", "level:number", "count:number", "chanceNone:number",
            "chance:number", "addedBy:string", "changedBy:string?", "conditions:array", "why:string?", "never:bool");
    }

    // ---- find --odds (FindCommand.cs) ----

    static (int Code, string Stdout, string Stderr) Find(Game g, params string[] args)
    {
        var txt = Path.Combine(g.Dir, "Plugins.txt");
        File.WriteAllLines(txt, g.Order);
        return ExeTests.RunSplit(["find", .. args, "--data", g.Data, "--plugins", txt]);
    }

    [Fact]
    public void Find_odds_prints_what_the_list_gives_in_place_of_the_fields()
    {
        using var g = new Game((m, x) => Items(m, "LO_List", All, E(x.A), E(x.B, level: 20), E(x.C, none: 100)).FormKey)
            .Edit("LoMod.esm", l => l.Entries!.RemoveAt(2));
        var (code, stdout, stderr) = Find(g, "LO_List", "--odds", "10");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"  odds: LO_List [{g.List}] LVLI at level 10, winner LoMod.esm (copies: LoBase.esm, LoMod.esm)", stdout.ReplaceLineEndings("\n").Split('\n'));
        Assert.Contains($"100%  LO_A [{g.A}]", stdout);
        Assert.Contains("RESULT: FOUND 1 record; 1 result at level 10, 0% chance of nothing, 0 that can never appear, 0 with a condition (", stdout);
        Assert.DoesNotContain("  fields:", stdout);

        (_, stdout, _) = Find(g, "LO_List", "--odds", "20", "--max", "1");
        Assert.Contains("... and 1 more (--max 0 lists all)", stdout);
        (code, stdout, stderr) = Find(g, "LO_List", "--odds", "20", "--type", "LVLI", "--json");
        Assert.True(code == 0, stdout + stderr);
        var odds = JsonDocument.Parse(stdout).RootElement.GetProperty("matches")[0].GetProperty("odds");
        Assert.Equal((g.List.ToString(), 20, 2), (odds.GetProperty("formKey").GetString(), odds.GetProperty("level").GetInt32(), odds.GetProperty("results").GetArrayLength()));
        // one plugin and its masters, with no Plugins.txt
        (code, stdout, stderr) = ExeTests.RunSplit("find", "LO_List", "--odds", "10", "--plugin", Path.Combine(g.Data, "LoMod.esm"), "--data", g.Data);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("; 1 result at level 10", stdout);
    }

    [Fact]
    public void Find_odds_on_a_deleted_list_ends_with_exit_code_1()
    {
        using var g = new Game((m, x) => Items(m, "LO_List", All, E(x.A)).FormKey).Edit("LoMod.esm", l => l.IsDeleted = true);
        var (code, stdout, stderr) = Find(g, g.List.ToString(), "--odds", "10");
        Assert.True(code == 1, stdout + stderr);
        Assert.Contains("is marked deleted in LoMod.esm, so it gives nothing (", stdout);
    }

    [Fact]
    public void Find_odds_refuses_what_it_cannot_read()
    {
        using var g = new Game((m, x) => Items(m, "LO_List", All, E(x.A)).FormKey);
        void Refused(string message, params string[] args)
        {
            var (code, stdout, stderr) = Find(g, args);
            Assert.True(code == 2, $"{string.Join(' ', args)}: exit {code}\n{stdout}{stderr}");
            Assert.Contains(message, stderr);
            Assert.Contains("RESULT: CANNOT CHECK (", stdout);
        }
        Refused("--odds needs a player level, a whole number of 1 or more, not \"0\"", "LO_List", "--odds", "0");
        Refused("LO_A is a MISC record, and --odds reads only a leveled list (LVLI, LVLN, LVLB or LVLP)", "LO_A", "--odds", "10");
        Refused("--odds reads a leveled list (LVLI, LVLN, LVLB or LVLP), so it doesn't go with --type MISC", "LO_List", "--type", "MISC", "--odds", "10");
        Refused("--odds doesn't go with --editorid-match", "--editorid-match", "LO_", "--odds", "10");
        Refused("the lines --odds prints", "LO_List", "--max", "5");
        var (listing, _, listingError) = ExeTests.RunSplit("find", "--plugin", Path.Combine(g.Data, "LoBase.esm"), "--data", g.Data, "--odds", "10");
        Assert.Equal(2, listing);
        Assert.Contains("--odds looks at one leveled list", listingError);
    }
}
