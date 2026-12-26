// sf-mod-check: compare two item lists entry by entry (ListCompare.cs, catalog M1-12). Made-up plugins only.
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

public class ListCompareTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>LcBase.esm: items LC_A to LC_D (LC_A is called "Coin") and what change adds. Mod adds a plugin on it.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data;
        readonly List<string> order = ["*LcBase.esm"];
        public readonly FormKey A, B, C, D;
        public FormKey List;

        public Game(Action<StarfieldMod, Game> change)
        {
            Data = Sub("Data");
            var b = Plugin.New("LcBase.esm", PluginStyle.Full, "test", "made-up base");
            var a = b.MiscItems.AddNew("LC_A");
            a.Name = "Coin";
            (A, B, C, D) = (a.FormKey, b.MiscItems.AddNew("LC_B").FormKey, b.MiscItems.AddNew("LC_C").FormKey, b.MiscItems.AddNew("LC_D").FormKey);
            change(b, this);
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        public Game Mod(string name, Action<StarfieldMod, IStarfieldModGetter> change)
        {
            var m = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            foreach (var o in order.Skip(1)) g.Open(o[1..]);
            change(m, g.Open("LcBase.esm"));
            PluginWriter.Write(m, Data, g, NoGap);
            order.Add("*" + name);
            return this;
        }

        public void WriteOrder() => File.WriteAllLines(Path.Combine(Dir, "Plugins.txt"), order);

        public LoadOrderSetup Open()
        {
            WriteOrder();
            return LoadOrderSetup.Build(Data, Path.Combine(Dir, "Plugins.txt"));
        }

        /// <summary>Compares two records by EditorID (in the copies of two plugins, when named).</summary>
        public ListCompareResult Run(string first, string second, string? field = null, string? firstIn = null, string? secondIn = null, Action<LoadOrderSetup>? before = null)
        {
            var lo = Open();
            try
            {
                before?.Invoke(lo);
                var ids = Ids(lo);
                return ListCompare.Run(new ListCompareSettings(Side(lo, ids, first, firstIn), Side(lo, ids, second, secondIn), field));
            }
            finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
        }
    }

    static (int Code, string Stdout, string Stderr) Find(Game g, params string[] args)
    {
        g.WriteOrder();
        var (code, stdout, stderr) = ExeTests.RunSplit([.. new[] { "find" }, .. args, "--data", g.Data, "--plugins", Path.Combine(g.Dir, "Plugins.txt")]);
        return (code, stdout.Replace("\r", ""), stderr);
    }

    static ILinkCache Ids(LoadOrderSetup lo) =>
        lo.Plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());

    static ListSide Side(LoadOrderSetup lo, ILinkCache ids, string editorId, string? plugin = null)
    {
        var m = Assert.Single(FindCommand.ByEditorId(editorId, null, lo.Plugins, []));
        return new ListSide(m.Key, m.Copies, lo.Plugins, ids) { Plugin = plugin };
    }

    static FormList Forms(StarfieldMod m, string name, params FormKey[] items)
    {
        var l = m.FormLists.AddNew(name);
        foreach (var i in items) l.Items.Add(i.ToLink<IStarfieldMajorRecordGetter>());
        return l;
    }

    static ContainerEntry Held(FormKey k, int count)
    {
        var e = new ContainerEntry { Item = new ContainerItem { Count = count } };
        e.Item.Item.SetTo(k);
        return e;
    }

    static LeveledItemEntry Lev(FormKey k, int level, int count = 1, int none = 0)
    {
        var e = new LeveledItemEntry { Level = (short)level, Count = (short)count, ChanceNone = new Percent(none / 100.0) };
        e.Reference.SetTo(k);
        return e;
    }

    static LeveledItem Items(StarfieldMod m, string name, params LeveledItemEntry[] entries)
    {
        var l = m.LeveledItems.AddNew(name);
        l.Entries = [.. entries];
        return l;
    }

    static ConditionFloat Cond(float value) => new() { CompareOperator = CompareOperator.EqualTo, ComparisonValue = value, Data = new GetRandomPercentConditionData() };

    static string Text(ListCompareResult r) => string.Join("\n", ListCompare.Lines(r));

    static string Id(ListEntryRow e) => $"{e.Index} {e.Name.Split(' ')[1]}";

    [Fact]
    public void Form_lists_say_what_only_one_has_with_names()
    {
        using var g = new Game((m, g) => { Forms(m, "LC_One", g.A, g.B, g.C); Forms(m, "LC_Two", g.B, g.C, g.D); });
        var r = g.Run("LC_One", "LC_Two");
        Assert.Null(r.Problem);
        Assert.Equal("1 LC_A", Id(Assert.Single(r.OnlyFirst)));
        Assert.Equal($"MISC LC_A [{g.A}] \"Coin\"", r.OnlyFirst[0].Name);
        Assert.Equal("3 LC_D", Id(Assert.Single(r.OnlySecond)));
        Assert.Equal(2, r.Same.Count);
        Assert.Empty(r.Changed);
        Assert.Empty(r.Moved);   // every shared entry sits one place earlier, in the same order
        Assert.False(r.OrderOnly);
        Assert.Equal("1 only in the first list, 1 only in the second, 0 in both with other values, 2 the same", ListCompare.Summary(r));
        Assert.Contains($"only in the first list (1):\n  entry 1: MISC LC_A [{g.A}] \"Coin\"", Text(r));
        Assert.Empty(r.NotChecked);
    }

    [Fact]
    public void The_same_list_has_no_difference()
    {
        using var g = new Game((m, g) => { Forms(m, "LC_One", g.A, g.B); Forms(m, "LC_Two", g.A, g.B); });
        var r = g.Run("LC_One", "LC_Two");
        Assert.True(r.SameEntries);
        Assert.False(r.OrderOnly);
        Assert.Equal("no difference found, 2 entries", ListCompare.Summary(r));
    }

    [Fact]
    public void An_order_only_change_is_named_and_lists_the_fewest_moves()
    {
        using var g = new Game((m, g) => { Forms(m, "LC_One", g.A, g.B, g.C, g.D); Forms(m, "LC_Two", g.B, g.C, g.D, g.A); });
        var r = g.Run("LC_One", "LC_Two");
        Assert.True(r.OrderOnly);
        var moved = Assert.Single(r.Moved);
        Assert.Equal("1 LC_A", Id(moved.First));
        Assert.Equal(4, moved.Second.Index);
        Assert.Contains("only the order differs", Text(r));
        Assert.Contains("entry 1 -> 4: MISC LC_A", Text(r));
        Assert.Equal("the same 4 entries in another order, 1 moved", ListCompare.Summary(r));
    }

    [Fact]
    public void Leveled_lists_say_the_other_level_count_and_chance()
    {
        using var g = new Game((m, g) =>
        {
            Items(m, "LC_One", Lev(g.A, 1, 40000), Lev(g.B, 5), Lev(g.C, 1));
            Items(m, "LC_Two", Lev(g.A, 1, 2), Lev(g.B, 10, none: 25), Lev(g.C, 1));
        });
        var r = g.Run("LC_One", "LC_Two");
        Assert.Equal(["Count 40000 -> 2", "Level 5 -> 10, ChanceNone 0% -> 25%"],
            r.Changed.Select(p => string.Join(", ", p.Changes.Select(c => $"{c.Name} {c.First} -> {c.Second}"))));
        Assert.Equal("Level 10, Count 1, ChanceNone 25%", r.Changed[1].Second.Values);
        Assert.Single(r.Same);
        Assert.Empty(r.OnlyFirst);
        Assert.Empty(r.OnlySecond);
    }

    [Fact]
    public void A_changed_condition_or_owner_is_another_value()
    {
        using var g = new Game((m, g) =>
        {
            var (x, y) = (Lev(g.A, 1), Lev(g.A, 1));
            x.Conditions.Add(Cond(1));
            y.Conditions.Add(Cond(2));
            Items(m, "LC_One", x);
            Items(m, "LC_Two", y);
        });
        var c = Assert.Single(Assert.Single(g.Run("LC_One", "LC_Two").Changed).Changes);
        Assert.Equal("Conditions", c.Name);
        Assert.Contains("GetRandomPercent() == 1", c.First);
        Assert.Contains("GetRandomPercent() == 2", c.Second);
    }

    [Fact]
    public void Repeats_are_matched_by_value_first_and_the_rest_is_left_over()
    {
        using var g = new Game((m, g) =>
        {
            Items(m, "LC_One", Lev(g.A, 1), Lev(g.A, 5), Lev(g.A, 9));
            Items(m, "LC_Two", Lev(g.A, 5), Lev(g.B, 1), Lev(g.B, 1));
            Items(m, "LC_Three", Lev(g.A, 1, 2), Lev(g.A, 5, 2), Lev(g.A, 5));
            Items(m, "LC_Four", Lev(g.A, 5, 3));
        });
        var r = g.Run("LC_One", "LC_Two");
        Assert.Equal([1, 3], r.OnlyFirst.Select(e => e.Index));
        Assert.Equal((2, 1), (r.Same.Single().First.Index, r.Same.Single().Second.Index));
        Assert.Equal([2, 3], r.OnlySecond.Select(e => e.Index));
        Assert.Equal((2, 1), (r.First!.Repeats, r.Second!.Repeats));
        Assert.Contains("(listed 3 times in the first, 1 in the second)", Text(r));
        // entry 1 differs from it in two values, entries 2 and 3 in one: the first of those is its partner
        var c = Assert.Single(g.Run("LC_Three", "LC_Four").Changed);
        Assert.Equal(2, c.First.Index);
        Assert.Equal("Count", Assert.Single(c.Changes).Name);
    }

    [Fact]
    public void A_repeat_in_a_form_list_is_counted()
    {
        using var g = new Game((m, g) => { Forms(m, "LC_One", g.A, g.A, g.B); Forms(m, "LC_Two", g.A, g.B); });
        var r = g.Run("LC_One", "LC_Two");
        Assert.Equal("2 LC_A", Id(Assert.Single(r.OnlyFirst)));
        Assert.Contains("(listed 2 times in the first, 1 in the second)", Text(r));
        Assert.Contains("3 entries, 1 of them a repeat", Text(r));
    }

    [Fact]
    public void Containers_and_outfits_compare_with_other_kinds_of_list()
    {
        using var g = new Game((m, g) =>
        {
            m.Containers.AddNew("LC_Box").Items = [Held(g.A, 3), Held(g.B, 1)];
            m.Containers.AddNew("LC_Box2").Items = [Held(g.A, 4), Held(g.B, 1)];
            Items(m, "LC_Lev", Lev(g.A, 1, 2), Lev(g.B, 7, 1));
            Forms(m, "LC_Forms", g.A);
            var armor = m.Armors.AddNew("LC_Hat").FormKey;
            var o = m.Outfits.AddNew("LC_Outfit");
            (o.Items ??= []).Add(armor.ToLink<IOutfitTargetGetter>());
        });
        Assert.Equal("3", Assert.Single(Assert.Single(g.Run("LC_Box", "LC_Box2").Changed).Changes).First);

        var r = g.Run("LC_Box", "LC_Lev");
        Assert.Equal("Count", Assert.Single(Assert.Single(r.Changed).Changes).Name);
        Assert.Contains("not compared, because only one of the two kinds of list has it: Level, ChanceNone, Conditions", Assert.Single(r.Notes));

        r = g.Run("LC_Forms", "LC_Box");
        Assert.Single(r.Same);
        Assert.Equal("Count 1", Assert.Single(r.OnlySecond).Values);

        r = g.Run("LC_Outfit", "LC_Forms");
        Assert.StartsWith("ARMO LC_Hat [", Assert.Single(r.OnlyFirst).Name);
    }

    [Fact]
    public void One_records_keywords_in_two_plugins()
    {
        FormKey npc = default, k1 = default, k2 = default, k3 = default;
        using var g = new Game((m, g) =>
        {
            (k1, k2, k3) = (m.Keywords.AddNew("LC_K1").FormKey, m.Keywords.AddNew("LC_K2").FormKey, m.Keywords.AddNew("LC_K3").FormKey);
            var n = m.Npcs.AddNew("LC_Npc");
            n.Keywords = [k1.ToLink<IKeywordGetter>(), k2.ToLink<IKeywordGetter>()];
            npc = n.FormKey;
        });
        g.Mod("LcAdd.esm", (m, b) => m.Npcs.GetOrAddAsOverride(b.Npcs[npc]).Keywords!.Add(k3.ToLink<IKeywordGetter>()))
            .Mod("LcTurn.esm", (m, b) => m.Npcs.GetOrAddAsOverride(b.Npcs[npc]).Keywords = [k2.ToLink<IKeywordGetter>(), k1.ToLink<IKeywordGetter>()]);

        var r = g.Run("LC_Npc", "LC_Npc", "keywords", "LcBase.esm", "lcadd.esm");
        Assert.Equal("3 LC_K3", Id(Assert.Single(r.OnlySecond)));
        Assert.Equal(("LcBase.esm", "LcAdd.esm", "Keywords"), (r.First!.Plugin, r.Second!.Plugin, r.Second.Field));
        Assert.True(g.Run("LC_Npc", "LC_Npc", "Keywords", "LcBase.esm").OrderOnly);   // no plugin named: the winning copy

        r = g.Run("LC_Npc", "LC_Npc", null, "LcBase.esm");
        Assert.Contains("name the list field to compare", r.Problem);
        Assert.Contains("Keywords", r.Problem);
        Assert.Contains("has no list field Nope", g.Run("LC_Npc", "LC_Npc", "Nope").Problem);
        r = g.Run("LC_Npc", "LC_Npc", "Keywords", "Other.esm");
        Assert.Equal($"Other.esm isn't in this load order, so its copy of {npc} wasn't looked for", ListCompare.Summary(r));
        Assert.Empty(ListCompare.Lines(r));
    }

    [Fact]
    public void Two_builds_of_one_plugin()
    {
        using var old = new Game((m, g) => Forms(m, "LC_List", g.A, g.B));
        using var now = new Game((m, g) => Forms(m, "LC_List", g.B));
        var (lo, ln) = (old.Open(), now.Open());
        try
        {
            var r = ListCompare.Run(new ListCompareSettings(Side(lo, Ids(lo), "LC_List") with { Source = "old build" }, Side(ln, Ids(ln), "LC_List") with { Source = "new build" }));
            Assert.Equal("1 LC_A", Id(Assert.Single(r.OnlyFirst)));
            Assert.Contains("Items in LcBase.esm (old build): 2 entries", Text(r));
            Assert.Contains("Items in LcBase.esm (new build): 1 entry", Text(r));
        }
        finally { foreach (var p in lo.Plugins.Concat(ln.Plugins)) p.Mod.Dispose(); }
    }

    [Fact]
    public void A_partial_form_without_the_list_keeps_the_earlier_one()
    {
        FormKey list = default;
        using var g = new Game((m, g) => { list = Forms(m, "LC_One", g.A).FormKey; Forms(m, "LC_Two", g.A); });
        g.Mod("LcPart.esm", (m, b) =>
        {
            var o = m.FormLists.GetOrAddAsOverride(b.FormLists[list]);
            o.Items.Clear();
            o.MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag;
        });
        var r = g.Run("LC_One", "LC_Two");
        Assert.True(r.SameEntries);
        Assert.Equal(("LcPart.esm", "LcBase.esm"), (r.First!.Plugin, r.First.From));
        Assert.Contains("is a partial form without Items, so the list comes from LcBase.esm", Assert.Single(r.Notes));
    }

    [Fact]
    public void Entries_the_game_wont_have_say_why()
    {
        FormKey away = default, none = default;
        using var g = new Game((m, g) => none = new FormKey(m.ModKey, 0xABC));
        g.Mod("LcGone.esm", (m, b) => away = m.MiscItems.AddNew("LC_Away").FormKey)
            .Mod("LcLists.esm", (m, b) => { Forms(m, "LC_One", g.A, away, none); Forms(m, "LC_Two", away, g.D); })
            .Mod("LcDel.esm", (m, b) => m.MiscItems.GetOrAddAsOverride(b.MiscItems[g.D]).IsDeleted = true);
        ListCompareResult r;
        var lo = g.Open();
        try
        {
            var without = lo.Plugins.Where(p => p.FileName != "LcGone.esm").ToList();
            var ids = Ids(lo);
            r = ListCompare.Run(new ListCompareSettings(Side(lo, ids, "LC_One") with { Plugins = without }, Side(lo, ids, "LC_Two") with { Plugins = without }));
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
        Assert.Equal(["LcGone.esm isn't loaded", "LcBase.esm has no such record", "marked deleted in LcDel.esm"], r.Gone.Select(x => x.Why));
        Assert.Equal((2, 1), (Assert.Single(r.Gone[0].InFirst), Assert.Single(r.Gone[0].InSecond)));
        Assert.Contains($"[{away}]: LcGone.esm isn't loaded (first list, entry 2; second list, entry 1)", Text(r));
        Assert.Equal($"MISC LC_D [{g.D}] (marked deleted in LcDel.esm)", Assert.Single(r.OnlySecond).Name);
        Assert.Contains($"entry 3: [{none}] (LcBase.esm has no such record)", Text(r));
    }

    [Fact]
    public void An_unreadable_later_copy_is_not_checked()
    {
        FormKey list = default;
        using var g = new Game((m, g) => { list = Forms(m, "LC_One", g.A).FormKey; Forms(m, "LC_Two", g.A); });
        g.Mod("LcMod.esm", (m, b) => m.Keywords.AddNew("LC_Mod"));
        var r = g.Run("LC_One", "LC_Two", before: lo => ReadRepair.Remember(lo.Plugins[^1].Mod, [], [list, g.A]));
        Assert.Contains(r.NotChecked, n => n == "the first list: the copy in LcMod.esm can't be read, so its changes aren't counted");
        Assert.EndsWith("; 1 thing not checked", ListCompare.Summary(r));
        Assert.Equal("its copy in LcMod.esm can't be read", Assert.Single(r.Gone).Why);
        Assert.Equal($"the copy of {list} in LcMod.esm can't be read",
            g.Run("LC_One", "LC_Two", firstIn: "LcMod.esm", before: lo => ReadRepair.Remember(lo.Plugins[^1].Mod, [], [list])).Problem);
    }

    [Fact]
    public void Form_list_notes_name_conditional_entries_and_lists_that_add_to_it()
    {
        using var g = new Game((m, g) =>
        {
            var one = Forms(m, "LC_One", g.A);
            one.ConditionalEntries.Add(new FormListConditionalEntry { Index = 0, Conditions = [Cond(1)] });
            var two = Forms(m, "LC_Two", g.A);
            two.ConditionalEntries.Add(new FormListConditionalEntry { Index = 0, Conditions = [Cond(2)] });
            Forms(m, "LC_Adder", g.B).AddToList.SetTo(two.FormKey);
        });
        var r = g.Run("LC_One", "LC_Two");
        Assert.Contains(r.Notes, n => n.StartsWith("the first list also has 1 conditional entry", StringComparison.Ordinal));
        Assert.Contains(r.Notes, n => n.StartsWith("the second list: 1 other form list adds its entries to it in the game (Add To List), not compared here: LC_Adder [", StringComparison.Ordinal));

        r = g.Run("LC_One", "LC_Two", "ConditionalEntries");   // the same record, another condition
        var change = Assert.Single(Assert.Single(r.Changed).Changes);
        Assert.Contains("== 1", change.First);
        Assert.Contains("== 2", change.Second);
        Assert.True(r is { OnlyFirst.Count: 0, OnlySecond.Count: 0, Same.Count: 0 }, Text(r));
        Assert.True(g.Run("LC_One", "LC_One", "ConditionalEntries").SameEntries);
    }

    [Fact]
    public void A_repeat_added_in_front_moves_nothing()
    {
        using var g = new Game((m, g) =>
        {
            Forms(m, "LC_One", g.B, g.A);
            Forms(m, "LC_Two", g.A, g.B, g.A);
            Forms(m, "LC_Three", g.A, g.B, g.A, g.C);
            Forms(m, "LC_Four", g.B, g.A, g.C, g.A);
        });
        var r = g.Run("LC_One", "LC_Two");
        Assert.Equal("1 LC_A", Id(Assert.Single(r.OnlySecond)));
        Assert.Empty(r.Moved);
        r = g.Run("LC_Three", "LC_Four");
        Assert.True(r.OrderOnly);
        Assert.Single(r.Moved);
    }

    [Fact]
    public void Letter_case_of_a_plugin_name_and_engine_records()
    {
        // Two files can spell a master's name in two ways. 0002BC is an actor value the engine makes, in no plugin.
        FormKey upper = FormKey.Factory("000801:LcGone.esm"), lower = FormKey.Factory("000801:lcgone.esm"), engine = FormKey.Factory("0002BC:Starfield.esm");
        using var g = new Game((m, g) => { Forms(m, "LC_One", g.A); Forms(m, "LC_Two", g.A); });
        var lo = g.Open();
        try
        {
            ListSide With(string id, params FormKey[] items)
            {
                var s = Side(lo, Ids(lo), id);
                var l = (FormList)s.Copies[0].Rec.DeepCopy();
                foreach (var i in items) l.Items.Add(i.ToLink<IStarfieldMajorRecordGetter>());
                return s with { Copies = [(s.Copies[0].Plugin, l)] };
            }
            var r = ListCompare.Run(new ListCompareSettings(With("LC_One", upper, engine), With("LC_Two", lower)));
            Assert.Equal(2, r.Same.Count);
            Assert.Equal($"AVIF Aggression [{engine}]", Assert.Single(r.OnlyFirst).Name);
            Assert.Equal("LcGone.esm isn't loaded", Assert.Single(r.Gone).Why);
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    [Fact]
    public void An_earlier_unreadable_copy_doesnt_hide_the_winner()
    {
        using var g = new Game((m, g) => { Forms(m, "LC_One", g.A); Forms(m, "LC_Two", g.B); });
        g.Mod("LcMod.esm", (m, b) => m.MiscItems.GetOrAddAsOverride(b.MiscItems[g.A]).Value = 5);
        Assert.Empty(g.Run("LC_One", "LC_Two", before: lo => ReadRepair.Remember(lo.Plugins[0].Mod, [], [g.A])).Gone);
    }

    [Fact]
    public void A_later_plugin_can_take_a_list_out_of_the_adders()
    {
        FormKey adder = default;
        using var g = new Game((m, g) => { Forms(m, "LC_One", g.A); Forms(m, "LC_Two", g.A); });
        g.Mod("LcAdd.esm", (m, b) =>
        {
            var f = Forms(m, "LC_Adder");
            f.AddToList.SetTo(b.FormLists.Single(l => l.EditorID == "LC_One").FormKey);
            adder = f.FormKey;
        });
        Assert.Single(g.Run("LC_One", "LC_Two").Notes);
        g.Mod("LcStop.esm", (m, b) => m.FormLists.Add(new FormList(adder, StarfieldRelease.Starfield) { EditorID = "LC_Adder" }));   // LcBase.esm isn't its master
        Assert.Empty(g.Run("LC_One", "LC_Two").Notes);
    }

    [Fact]
    public void An_entry_with_an_empty_first_link_is_known_by_the_next()
    {
        using var g = new Game((m, g) =>
        {
            var curve = m.CurveTables.AddNew("LC_Curve").FormKey;
            foreach (var (name, value) in new[] { ("LC_N1", 1f), ("LC_N2", 2f) })
            {
                var p = new ObjectProperty { Value = value };
                p.CurveTable.SetTo(curve);
                m.Npcs.AddNew(name).Properties = [p];
            }
        });
        var c = Assert.Single(g.Run("LC_N1", "LC_N2", "Properties").Changed);
        Assert.StartsWith("CURV LC_Curve [", c.First.Name);
        Assert.Equal("Value", Assert.Single(c.Changes).Name);
    }

    [Fact]
    public void Aliases_that_only_share_a_voice_list_are_two_aliases()
    {
        using var g = new Game((m, g) =>
        {
            var voices = Forms(m, "LC_Voices").FormKey;
            foreach (var (quest, id, name) in new[] { ("LC_Q1", 5u, "Guard"), ("LC_Q2", 9u, "Merchant") })
            {
                var a = new QuestReferenceAlias { ID = id, Name = name };
                a.VoiceTypes.SetTo(voices);
                m.Quests.AddNew(quest).Aliases = [a];
            }
        });
        var r = g.Run("LC_Q1", "LC_Q2", "Aliases");
        Assert.Empty(r.Changed);
        Assert.Contains("Guard", Assert.Single(r.OnlyFirst).Name);
        Assert.Contains("Merchant", Assert.Single(r.OnlySecond).Name);
    }

    [Fact]
    public void Very_many_repeats()
    {
        using var g = new Game((m, g) =>
        {
            Forms(m, "LC_One", Enumerable.Repeat(g.A, 20000).ToArray());
            Forms(m, "LC_Two", Enumerable.Repeat(g.A, 20001).ToArray());
            Forms(m, "LC_Three", [g.B, .. Enumerable.Repeat(g.A, 20000), g.B]);
        });
        Assert.True(g.Run("LC_One", "LC_One").SameEntries);
        Assert.Equal(20001, Assert.Single(g.Run("LC_One", "LC_Two").OnlySecond).Index);
        Assert.Equal("the lists repeat the same records too often to be compared (20000 and 20002 entries)", ListCompare.Summary(g.Run("LC_One", "LC_Three")));
    }

    [Fact]
    public void Entries_that_read_the_same_but_differ_say_so()
    {
        ConditionFloat On(int alias) { var c = Cond(1); c.Data.RunOnType = Condition.RunOnType.QuestAlias; c.Data.Unknown3 = alias; return c; }
        using var g = new Game((m, g) => { Items(m, "LC_One").Conditions.Add(On(3)); Items(m, "LC_Two").Conditions.Add(On(5)); });
        var r = g.Run("LC_One", "LC_Two", "Conditions");
        Assert.EndsWith("differs in a part that isn't shown)", Assert.Single(r.OnlyFirst).Name);
        Assert.EndsWith("differs in a part that isn't shown)", Assert.Single(r.OnlySecond).Name);
    }

    [Fact]
    public void What_couldnt_be_read_is_never_called_the_same()
    {
        var pair = new ListPair(new(1, null, "x", "", 1, 1), new(1, null, "x", "", 1, 1), []);
        var r = new ListCompareResult { Same = [pair], Skipped = 1, NotChecked = ["the first list: entry 2"] };
        Assert.False(r.SameEntries);
        Assert.Equal("0 only in the first list, 0 only in the second, 0 in both with other values, 1 the same, 1 entry that couldn't be read; 1 thing not checked", ListCompare.Summary(r));
        r = new ListCompareResult { Unsure = [pair], Moved = [pair], NotChecked = ["entry 1"] };
        Assert.False(r.OrderOnly);
        Assert.Contains("1 in both that couldn't be compared in full", ListCompare.Summary(r));
    }

    [Fact]
    public void A_field_looked_up_by_key_is_no_list()
    {
        using var g = new Game((m, g) => m.Packages.AddNew("LC_Pack"));
        var why = g.Run("LC_Pack", "LC_Pack", "Data").Problem;
        Assert.Contains("has no list field Data", why);
        Assert.Contains("Conditions", why);
    }

    [Fact]
    public void Nothing_is_cut()
    {
        using var g = new Game((m, g) =>
        {
            Forms(m, "LC_One", Enumerable.Range(0, 2500).Select(i => m.MiscItems.AddNew("LC_Many" + i).FormKey).ToArray());
            Forms(m, "LC_Two");
            m.Messages.AddNew("LC_Long").MenuButtons.Add(new MessageButton { Text = new string('x', 3000) + " the end" });
            m.Messages.AddNew("LC_Short").MenuButtons.Add(new MessageButton { Text = "y" });
        });
        // a long text in an entry
        Assert.Contains("x the end\"", Text(g.Run("LC_Long", "LC_Short", "MenuButtons")));
        var r = g.Run("LC_One", "LC_Two");
        Assert.Equal(2500, r.OnlyFirst.Count);
        Assert.Contains("  entry 2500: MISC LC_Many2499 [", Text(r));
        Assert.Equal(2500, ListCompare.Json(r)["onlyFirst"]!.AsArray().Count);
    }

    [Fact]
    public void A_deleted_or_missing_list_is_a_problem()
    {
        FormKey list = default;
        using var g = new Game((m, g) => { list = Forms(m, "LC_One", g.A).FormKey; Forms(m, "LC_Two", g.A); });
        g.Mod("LcDel.esm", (m, b) => m.FormLists.GetOrAddAsOverride(b.FormLists[list]).IsDeleted = true);
        Assert.Equal($"FLST LC_One [{list}] is marked deleted in LcDel.esm", g.Run("LC_One", "LC_Two").Problem);
        Assert.True(g.Run("LC_One", "LC_Two", firstIn: "LcBase.esm").SameEntries);
        var lo = g.Open();
        try
        {
            var none = new ListSide(FormKey.Factory("000999:LcBase.esm"), [], lo.Plugins, Ids(lo));
            Assert.Equal("000999:LcBase.esm isn't in this load order", ListCompare.Run(new ListCompareSettings(Side(lo, none.Ids, "LC_Two"), none)).Problem);
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    [Fact]
    public void Json_has_every_part()
    {
        using var g = new Game((m, g) => { Items(m, "LC_One", Lev(g.A, 1), Lev(g.B, 1), Lev(g.C, 1)); Items(m, "LC_Two", Lev(g.B, 2), Lev(g.D, 1), Lev(g.C, 1)); });
        var j = JsonDocument.Parse(ListCompare.Json(g.Run("LC_One", "LC_Two")).ToJsonString()).RootElement;
        JsonShape.Exactly(j, "result", "problem:string?", "first:object", "second:object", "orderOnly:bool", "onlyFirst:array", "onlySecond:array",
            "changed:array", "moved:array", "same:array", "unsure:array", "skipped:number", "gone:array", "notes:array", "notChecked:array");
        JsonShape.Exactly(j.GetProperty("first"), "first", "name:string", "type:string", "plugin:string", "listFrom:string", "source:string?", "field:string", "entries:number", "repeats:number");
        JsonShape.Exactly(j.GetProperty("onlyFirst")[0], "entry", "index:number", "formKey:string?", "name:string", "values:string", "timesInFirst:number", "timesInSecond:number");
        var pair = JsonShape.Exactly(j.GetProperty("changed")[0], "pair", "first:object", "second:object", "changes:array");
        JsonShape.Exactly(pair.GetProperty("changes")[0], "change", "name:string", "first:string", "second:string");
        Assert.Equal(1, j.GetProperty("same").GetArrayLength());
    }

    // ---- through the command line (0.38.1) ----

    [Fact]
    public void Texts_that_arent_in_the_string_files_are_not_checked()
    {
        // the texts of a localized plugin are numbers when its string files aren't there
        using var g = new Game((m, g) =>
        {
            m.ModHeader.Flags |= StarfieldModHeader.HeaderFlag.Localized;
            void Quest(string name, string text, ushort index = 10) => m.Quests.AddNew(name).Objectives.Add(new QuestObjective { Index = index, DisplayText = Localized.Text(text) });
            Quest("LC_Late", "Go", 20);
            Quest("LC_Go", "Go");
            Quest("LC_Stay", "Stay");
            Quest("LC_GoToo", "Go");
        });
        var r = g.Run("LC_Go", "LC_GoToo", "Objectives");
        Assert.True(r.Equal, Text(r));
        Assert.False(g.Run("LC_Go", "LC_Stay", "Objectives").SameEntries);
        foreach (var f in Directory.GetFiles(g.Data, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".esm"))) File.Delete(f);
        r = g.Run("LC_Go", "LC_Stay", "Objectives");
        Assert.False(r.Complete, Text(r));
        Assert.Single(r.Unsure);
        Assert.Contains("a text in it isn't in the plugin's string files", Assert.Single(r.NotChecked));
        Assert.StartsWith("LISTS NOT COMPARED IN FULL: ", ListCompare.ResultText(r));
        // entries that differ anyway: which of them were compared without their text
        r = g.Run("LC_Go", "LC_Late", "Objectives");
        Assert.Equal(["the first list: entry 1: a text isn't in the plugin's string files, so it was compared as no text",
            "the second list: entry 1: a text isn't in the plugin's string files, so it was compared as no text"], r.NotChecked);
        Assert.False(r.Complete);
        Assert.StartsWith("LISTS DIFFERENT: ", ListCompare.ResultText(r));
    }

    static FormListConditionalEntry When(uint place, float value) => new() { Index = place, Conditions = [Cond(value)] };

    [Fact]
    public void Exe_conditional_entries_are_compared_by_the_record_they_belong_to()
    {
        using var g = new Game((m, g) =>
        {
            Forms(m, "LC_One", g.A, g.B).ConditionalEntries.AddRange([When(0, 1), When(1, 2)]);
            Forms(m, "LC_Other", g.C, g.D).ConditionalEntries.AddRange([When(0, 1), When(1, 2)]);
        });
        // the same places and conditions on other records are not the same
        var (code, o, e) = Find(g, "LC_One", "--compare", "LC_Other", "--field", "ConditionalEntries");
        Assert.True(code == 0, o + e);
        Assert.Contains("; LISTS DIFFERENT: 2 only in the first list, 2 only in the second, 0 in both with other values, 0 the same (", ExeTests.ResultLine(o));
        Assert.Contains($"\n      entry 2: MISC LC_B [{g.B}], Conditions [GetRandomPercent() == 2", o);
        Assert.Contains($"\n      entry 1: MISC LC_C [{g.C}], Conditions [GetRandomPercent() == 1", o);

        // a patch that only puts an entry in front changes no condition
        g.Mod("LcFront.esm", (m, b) =>
        {
            var l = m.FormLists.GetOrAddAsOverride(b.FormLists.First());
            l.Items.Insert(0, g.D.ToLink<IStarfieldMajorRecordGetter>());
            foreach (var c in l.ConditionalEntries) c.Index++;
        });
        (code, o, e) = Find(g, "LC_One", "--compare", "LcBase.esm", "--field", "ConditionalEntries");
        Assert.True(code == 0, o + e);
        Assert.Contains("; LISTS THE SAME: no difference found, 2 entries (", ExeTests.ResultLine(o));

        // one that turns the entries around and changes one condition
        g.Mod("LcTurn.esm", (m, b) =>
        {
            var l = m.FormLists.GetOrAddAsOverride(b.FormLists.First());
            l.Items.SetTo(new[] { g.B, g.A }.Select(k => k.ToLink<IStarfieldMajorRecordGetter>()));
            l.ConditionalEntries.SetTo([When(0, 2), When(1, 9)]);
        });
        (code, o, e) = Find(g, "LC_One", "--compare", "LcBase.esm", "--field", "ConditionalEntries");
        Assert.True(code == 0, o + e);
        Assert.Contains("; LISTS DIFFERENT: 0 only in the first list, 0 only in the second, 1 in both with other values, 1 the same (", ExeTests.ResultLine(o));
        Assert.Contains($"\n      entry 1 -> 2: MISC LC_A [{g.A}] \"Coin\": Conditions [GetRandomPercent() == 1", o);
    }

    [Fact]
    public void A_conditional_entry_past_the_lists_end_belongs_to_no_record()
    {
        using var g = new Game((m, g) =>
        {
            Forms(m, "LC_One", g.A).ConditionalEntries.AddRange([When(0, 1), When(7, 1)]);
            Forms(m, "LC_Two", g.A).ConditionalEntries.Add(When(0, 1));
        });
        var r = g.Run("LC_One", "LC_Two", "ConditionalEntries");
        Assert.Equal((8, null), (Assert.Single(r.OnlyFirst).Index, r.OnlyFirst[0].Target));
        Assert.Single(r.Same);
        Assert.Contains("the first list: a conditional entry is for entry 8, but the list has 1 entry, so it belongs to no record", r.Notes);
    }

    [Fact]
    public void Conditional_entries_kept_by_a_partial_form_that_changes_the_items_are_not_checked()
    {
        FormKey list = default;
        using var g = new Game((m, g) => { var l = Forms(m, "LC_One", g.A, g.B); l.ConditionalEntries.Add(When(0, 1)); list = l.FormKey; });
        g.Mod("LcPart.esm", (m, b) =>
        {
            var o = m.FormLists.GetOrAddAsOverride(b.FormLists[list]);
            o.Items.RemoveAt(0);
            o.ConditionalEntries.Clear();
            o.MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag;
        });
        var r = g.Run("LC_One", "LC_One", "ConditionalEntries", "LcBase.esm");
        Assert.Equal(g.A, Assert.Single(r.Same).Second.Target);
        Assert.Contains("the second list: a later partial form changes the items but not the conditional entries of LcBase.esm", Assert.Single(r.NotChecked));
        Assert.False(r.Complete);
    }

    [Fact]
    public void What_only_costs_a_name_leaves_the_compare_complete()
    {
        var pair = new ListPair(new(1, null, "x", "", 1, 1), new(1, null, "x", "", 1, 1), []);
        Assert.True(new ListCompareResult { Same = [pair], NotChecked = ["names: X.esm"], NamesNotRead = 1 }.Equal);
        var r = new ListCompareResult { Same = [pair], NotChecked = ["names: X.esm", "the first list: the copy in X.esm can't be read"], NamesNotRead = 1 };
        Assert.False(r.Complete);
        Assert.StartsWith("LISTS NOT COMPARED IN FULL: ", ListCompare.ResultText(r));
    }
}
