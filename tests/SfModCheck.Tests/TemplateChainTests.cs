// sf-mod-check: the record that supplies each part of an NPC or a ship (TemplateChain.cs, catalog M3-8). Made-up plugins only.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class TemplateChainTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    const Npc.TemplateActorType Traits = Npc.TemplateActorType.Traits, Base = Npc.TemplateActorType.BaseData, Factions = Npc.TemplateActorType.Factions,
        Inventory = Npc.TemplateActorType.Inventory;

    /// <summary>TcBase.esm, filled by change; Mod adds a plugin on it, last in the load order.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data;
        readonly List<string> order = ["*TcBase.esm"];

        public Game(Action<StarfieldMod> change)
        {
            Data = Sub("Data");
            var b = Plugin.New("TcBase.esm", PluginStyle.Full, "test", "made-up base");
            change(b);
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        public Game Mod(string name, Action<StarfieldMod, IStarfieldModGetter> change)
        {
            var m = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            change(m, g.Open("TcBase.esm"));
            PluginWriter.Write(m, Data, g, NoGap);
            order.Add("*" + name);
            return this;
        }

        T With<T>(Func<TemplateChainSettings, T> use)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, order);
            var lo = LoadOrderSetup.Build(Data, txt);
            try { return use(new TemplateChainSettings(lo.Plugins)); }
            finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
        }

        /// <summary>The command line's find over this load order.</summary>
        public (int Code, string Stdout, string Stderr) Find(params string[] args)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, order);
            return ExeTests.RunSplit(["find", .. args, "--data", Data, "--plugins", txt]);
        }

        public TemplateChainResult Run(FormKey k) => With(s => TemplateChain.Run(s, k));
        public TemplateNamesResult Names(string plugin, Action<IReadOnlyList<PluginInfo>>? before = null) => With(s =>
        {
            before?.Invoke(s.Plugins);
            return TemplateChain.NamesOfPlugin(s, plugin);
        });
        public TemplateNamesResult Names(FormKey list, Action<IReadOnlyList<PluginInfo>>? before = null) => With(s =>
        {
            before?.Invoke(s.Plugins);
            return TemplateChain.NamesOfList(s, list);
        });
    }

    static Npc Person(StarfieldMod m, string id, string? name, Npc.TemplateActorType uses = 0, FormKey? template = null)
    {
        var n = m.Npcs.AddNew(id);
        if (name != null) n.Name = name;
        n.UseTemplateActors = uses;
        if (template is { } t) n.DefaultTemplate.SetTo(t);
        return n;
    }

    static LeveledNpc List(StarfieldMod m, string id, params FormKey[] entries)
    {
        var l = m.LeveledNpcs.AddNew(id);
        l.Entries = [];
        foreach (var e in entries) l.Entries.Add(Entry(e));
        return l;
    }

    static LeveledNpcEntry Entry(FormKey k) => new() { Level = 1, Count = 1, Reference = k.ToLink<INpcSpawnGetter>() };

    /// <summary>A ship base form: a name, a base template and the parts it takes from sources.</summary>
    static GenericBaseForm Ship(StarfieldMod m, string id, string? name, FormKey? template = null, params (string Part, FormKey From)[] sources)
    {
        var g = m.GenericBaseForms.AddNew(id);
        g.Components.Add(new BlueprintComponent());
        var full = new FullNameComponent();
        if (name != null) full.Name = name;
        g.Components.Add(full);
        var ext = new ExternalDataSourceComponent();
        if (template is { } t) ext.ExternalBaseTemplate.SetTo(t);
        foreach (var (part, from) in sources) ext.Sources.Add(new ExternalDataSource { Name = part, Source = from.ToLink<IExternalBaseTemplateGetter>() });
        g.Components.Add(ext);
        return g;
    }

    static TemplatePart Part(TemplateChainResult r, string part) => Assert.Single(r.Parts, p => p.Part == part);
    static string Ids(IEnumerable<TemplateRecord> l) => string.Join(" > ", l.Select(x => x.EditorId));
    static string Text(TemplateChainResult r, int max = 0) => string.Join("\n", TemplateChain.Lines(r, max));
    static string Text(TemplateNamesResult r, int max = 0) => string.Join("\n", TemplateChain.Lines(r, max));

    [Fact]
    public void Each_part_is_followed_to_the_record_that_holds_it()
    {
        FormKey asked = default;
        using var game = new Game(m =>
        {
            var far = Person(m, "TC_Far", "Far Name");
            var mid = Person(m, "TC_Mid", "Mid Name", Factions, far.FormKey);
            var other = Person(m, "TC_Other", "Other Name");
            var n = Person(m, "TC_Asked", null, Traits | Factions | Base, mid.FormKey);
            n.TemplateActors = new TemplateActors();
            n.TemplateActors.BaseDataTemplate.SetTo(other.FormKey);
            asked = n.FormKey;
        });
        var r = game.Run(asked);
        Assert.Null(r.Problem);
        Assert.Equal(15, r.Parts.Count);
        Assert.Equal("TC_Asked > TC_Mid", Ids(Assert.Single(Part(r, "Traits").Sources).Chain));               // the default template
        Assert.Equal("TC_Asked > TC_Mid > TC_Far", Ids(Assert.Single(Part(r, "Factions").Sources).Chain));     // passed on
        Assert.Equal("TC_Asked > TC_Other", Ids(Assert.Single(Part(r, "Base Data").Sources).Chain));           // the part's own template
        Assert.True(Part(r, "Inventory").Own);
        Assert.Equal("Other Name", Assert.Single(r.Name!.Sources).End.Name);
        var text = Text(r);
        Assert.Contains($"\"Other Name\", TC_Other [", text);
        Assert.Contains("Factions: from TC_Far [", text);
        Assert.Contains("] -> TC_Mid [", text);
        Assert.Contains("Its own: Stats, Spell List", text);
        Assert.Equal("3 of 15 parts from a template", TemplateChain.Summary(r));
    }

    [Fact]
    public void The_name_comes_with_base_data_and_not_with_traits()
    {
        FormKey traits = default, both = default;
        using var game = new Game(m =>
        {
            var t = Person(m, "TC_Template", "Template Name");
            traits = Person(m, "TC_TraitsOnly", "Own Name", Traits, t.FormKey).FormKey;
            both = Person(m, "TC_BaseData", "Leftover Name", Base, t.FormKey).FormKey;
        });
        Assert.True(game.Run(traits).Name!.Own);
        Assert.Contains("Name: \"Own Name\", the record's own", Text(game.Run(traits)));
        var r = game.Run(both);
        Assert.Equal("Template Name", Assert.Single(r.Name!.Sources).End.Name);
        Assert.Contains("the record's own name \"Leftover Name\" is there too", Text(r));
    }

    [Fact]
    public void Every_part_reads_its_own_flag_and_its_own_template()
    {
        var keys = new List<FormKey>();
        var expected = new List<string>();
        using var game = new Game(m =>
        {
            for (int bit = 0; bit < 15; bit++)
            {
                var to = Person(m, $"TC_For{bit}", null).FormKey;
                var n = Person(m, $"TC_Bit{bit}", null, (Npc.TemplateActorType)(1 << bit));
                var t = n.TemplateActors = new TemplateActors();
                IFormLink<INpcTemplateTargetGetter>[] slots =
                [
                    t.TraitTemplate, t.StatsTemplate, t.FactionsTemplate, t.SpellListTemplate, t.AiDataTemplate, t.AiPackagesTemplate,
                    t.ModelOrAnimationTemplate, t.BaseDataTemplate, t.InventoryTemplate, t.ScriptTemplate, t.DefPackListTemplate,
                    t.AttackDataTemplate, t.KeywordsTemplate, t.Unknown1, t.Unknown2,
                ];
                slots[bit].SetTo(to);
                keys.Add(n.FormKey);
            }
        });
        for (int bit = 0; bit < 15; bit++)
        {
            var r = game.Run(keys[bit]);
            var taken = Assert.Single(r.Parts, p => !p.Own);
            Assert.Equal(TemplateChain.NpcParts[bit], taken.Part);
            Assert.Equal($"TC_For{bit}", Assert.Single(taken.Sources).End.EditorId);
        }
    }

    [Fact]
    public void A_leveled_list_branches_and_nested_lists_are_followed_once()
    {
        FormKey asked = default;
        using var game = new Game(m =>
        {
            var a = Person(m, "TC_A", "Name A");
            var c = Person(m, "TC_C", "Name C");
            var b = Person(m, "TC_B", null, Base, c.FormKey);
            var inner = List(m, "TC_Inner", b.FormKey, a.FormKey);
            var outer = List(m, "TC_Outer", a.FormKey, a.FormKey, inner.FormKey);
            outer.OverrideName = "List Name";
            asked = Person(m, "TC_Asked", null, Base | Factions, outer.FormKey).FormKey;
        });
        var r = game.Run(asked);
        Assert.Equal(["TC_A", "TC_C"], r.Name!.Sources.Select(s => s.End.EditorId));
        Assert.Equal("TC_Asked > TC_Outer > TC_Inner > TC_B > TC_C", Ids(r.Name.Sources[1].Chain));
        Assert.All(r.Name.Sources, s => Assert.Equal("TC_Outer", s.Via!.EditorId));
        Assert.Equal(["TC_A", "TC_B"], Part(r, "Factions").Sources.Select(s => s.End.EditorId));
        var text = Text(r);
        Assert.Contains("one of 2 records, through the leveled list TC_Outer [", text);
        Assert.Contains("has the override name \"List Name\"", text);
        Assert.Contains("Calc For Each Template is off", text);
        var cut = Text(r, 1);
        Assert.Contains("... and 1 more (--max 0 lists all)", cut);
        Assert.DoesNotContain("\"Name C\"", cut);
    }

    [Fact]
    public void A_loop_a_missing_template_and_a_flag_with_no_template_are_named()
    {
        FormKey loop = default, missing = default, unset = default, empty = default;
        using var game = new Game(m =>
        {
            var a = Person(m, "TC_LoopA", null, Base);
            var b = Person(m, "TC_LoopB", null, Base, a.FormKey);
            a.DefaultTemplate.SetTo(b.FormKey);
            loop = a.FormKey;
            missing = Person(m, "TC_Missing", null, Base, new FormKey(m.ModKey, 0xABCDEF)).FormKey;
            unset = Person(m, "TC_Unset", "Own Name", Base).FormKey;
            empty = Person(m, "TC_Empty", null, Base, List(m, "TC_EmptyList").FormKey).FormKey;
        });
        Assert.Contains("comes back to this record", Assert.Single(game.Run(loop).Name!.Sources).Problem);
        Assert.Contains("no loaded plugin has", Assert.Single(game.Run(missing).Name!.Sources).Problem);
        Assert.Contains("names none", Assert.Single(game.Run(unset).Name!.Sources).Problem);
        Assert.Contains("no entries", Assert.Single(game.Run(empty).Name!.Sources).Problem);
        Assert.False(game.Run(unset).Name!.Own);
        Assert.Contains("1 with a chain that doesn't end on a record that holds the part", TemplateChain.Summary(game.Run(loop)));
        var rows = game.Names("TcBase.esm");
        Assert.Contains("5 NPCs, 0 with a name from a template, 0 with no name, 5 with a chain that doesn't end on an NPC", TemplateChain.Summary(rows));
        Assert.Contains("TC_LoopA [", Text(rows));
    }

    [Fact]
    public void A_biome_marker_ends_the_chain_with_its_reason()
    {
        FormKey asked = default, marker = default;
        using var game = new Game(m =>
        {
            marker = m.BiomeMarkers.AddNew("TC_Marker").FormKey;
            asked = Person(m, "TC_Critter", null, Base, marker).FormKey;
        });
        var end = Assert.Single(game.Run(asked).Name!.Sources);
        Assert.Equal("TC_Marker", end.End.EditorId);
        Assert.Contains("a biome marker", end.Problem);
        Assert.StartsWith("TC_Marker [", game.Run(marker).Problem);
    }

    [Fact]
    public void The_winning_copy_counts_and_a_partial_copy_keeps_the_fields_it_leaves_out()
    {
        FormKey full = default, partial = default;
        FormKey first = default, second = default;
        using var game = new Game(m =>
        {
            first = Person(m, "TC_First", "First Name").FormKey;
            second = Person(m, "TC_Second", "Second Name").FormKey;
            full = Person(m, "TC_Full", null, Base, first).FormKey;
            partial = Person(m, "TC_Partial", null, Base, first).FormKey;
        }).Mod("TcMod.esm", (m, b) =>
        {
            var n = m.Npcs.GetOrAddAsOverride(b.Npcs[full]);
            n.DefaultTemplate.SetTo(second);
            var p = m.Npcs.GetOrAddAsOverride(b.Npcs[partial]);
            p.MajorRecordFlagsRaw |= 0x4000;
            p.EditorID = null;
            p.UseTemplateActors = 0;
            p.DefaultTemplate.Clear();
        });
        var r = game.Run(full);
        Assert.Equal("Second Name", Assert.Single(r.Name!.Sources).End.Name);
        Assert.Equal("TcMod.esm", r.Record.Winner);
        var q = game.Run(partial);
        Assert.Equal("First Name", Assert.Single(q.Name!.Sources).End.Name);
        Assert.Equal("TC_Partial", q.Record.EditorId);
        Assert.Equal(["TC_Full", "TC_Partial"], game.Names("TcMod.esm").Rows.Select(x => x.Npc.EditorId));
    }

    [Fact]
    public void A_ship_prints_each_levels_name_and_the_one_its_record_says_to_use()
    {
        FormKey takes = default, keeps = default, listed = default;
        using var game = new Game(m =>
        {
            var root = Ship(m, "TC_Root", "Root Ship");
            var mid = Ship(m, "TC_MidShip", "Mid Ship", root.FormKey, ("TESFullName_Component", root.FormKey));
            takes = Ship(m, "TC_Takes", "Pirate Ship", mid.FormKey, ("TESFullName_Component", mid.FormKey), ("STATS", mid.FormKey)).FormKey;
            keeps = Ship(m, "TC_Keeps", "Kept Ship", mid.FormKey, ("STATS", mid.FormKey)).FormKey;
            var l = m.LeveledBaseForms.AddNew("TC_ShipList");
            l.Entries = [];
            foreach (var k in new[] { root.FormKey, keeps }) l.Entries.Add(new LeveledBaseFormEntry { Level = 1, Count = 1, Reference = k.ToLink<ILeveledBaseFormTargetGetter>() });
            listed = Ship(m, "TC_Listed", null, l.FormKey, ("TESFullName_Component", l.FormKey)).FormKey;
        });
        var r = game.Run(takes);
        Assert.True(r.Ship);
        Assert.Equal("TC_Takes > TC_MidShip > TC_Root", Ids(Assert.Single(r.Levels).Chain));
        Assert.Equal("Root Ship", Assert.Single(r.Name!.Sources).End.Name);
        Assert.Equal("TC_MidShip", Assert.Single(Part(r, "STATS").Sources).End.EditorId);
        var text = Text(r);
        foreach (var name in new[] { "]: \"Pirate Ship\"", "]: \"Mid Ship\"", "]: \"Root Ship\"" }) Assert.Contains(name, text);
        Assert.Contains("isn't proven in every case", text);
        Assert.Contains("Name the record says to use: \"Kept Ship\", the record's own", Text(game.Run(keeps)));
        Assert.Equal(["Root Ship", "Kept Ship"], game.Run(listed).Name!.Sources.Select(s => s.End.Name));
    }

    [Fact]
    public void Names_of_a_list_follow_lists_inside_it_and_name_what_is_no_npc()
    {
        FormKey list = default;
        using var game = new Game(m =>
        {
            var a = Person(m, "TC_A", "Name A");
            var b = Person(m, "TC_B", null, Base, a.FormKey);
            var none = Person(m, "TC_NoName", null);
            var ship = Ship(m, "TC_Ship", "Made-up Ship");
            var f = m.FormLists.AddNew("TC_List");
            foreach (var k in new[] { b.FormKey, List(m, "TC_Inner", none.FormKey, b.FormKey).FormKey, ship.FormKey }) f.Items.Add(k.ToLink<IStarfieldMajorRecordGetter>());
            list = f.FormKey;
        });
        var r = game.Names(list);
        Assert.Equal(["TC_B", "TC_NoName"], r.Rows.Select(x => x.Npc.EditorId));
        Assert.Contains("TC_Ship [", Assert.Single(r.NotNpcs));
        var text = Text(r);
        Assert.Contains("]: \"Name A\", from TC_A [", text);
        Assert.Contains("]: (no name)", text);
        Assert.Equal("2 NPCs, 1 with a name from a template, 1 with no name", TemplateChain.Summary(r));
        Assert.Contains("... and 1 more (--max 0 lists all)", Text(r, 1));
    }

    [Fact]
    public void Entries_another_form_list_adds_are_counted()
    {
        FormKey list = default;
        using var game = new Game(m => list = m.FormLists.AddNew("TC_List").FormKey).Mod("TcMod.esm", (m, b) =>
        {
            var f = m.FormLists.AddNew("TC_Adds");
            f.Items.Add(Person(m, "TC_Added", "Added Name").FormKey.ToLink<IStarfieldMajorRecordGetter>());
            f.AddToList.SetTo(list);
        });
        Assert.Equal("TC_Added", Assert.Single(game.Names(list).Rows).Npc.EditorId);
    }

    [Fact]
    public void A_later_record_of_another_type_and_a_partial_ship_are_left_out_and_named()
    {
        FormKey npc = default, ship = default;
        using var game = new Game(m =>
        {
            npc = Person(m, "TC_Asked", "Own Name").FormKey;
            ship = Ship(m, "TC_Ship", "Whole Ship").FormKey;
        }).Mod("TcMod.esm", (m, b) =>
        {
            m.LeveledNpcs.Add(new LeveledNpc(npc, StarfieldRelease.Starfield) { EditorID = "TC_Wrong" });
            var g = m.GenericBaseForms.GetOrAddAsOverride(b.GenericBaseForms[ship]);
            g.MajorRecordFlagsRaw |= 0x4000;
            g.Components.Clear();
            g.Components.Add(new FullNameComponent { Name = "Part Ship" });
        });
        var r = game.Run(npc);
        Assert.Equal("Own Name", r.Record.Name);
        Assert.Contains(r.NotChecked, x => x.Contains("the game keeps the first"));
        Assert.Contains("1 thing not checked", TemplateChain.Summary(r));   // the ship's copy has nothing to do with this record
        var q = game.Run(ship);
        Assert.Equal("Whole Ship", q.Record.Name);
        Assert.Contains(q.NotChecked, x => x.Contains("partial form"));
        Assert.Contains("Not checked: ", Text(q));
        Assert.Empty(game.Names("TcMod.esm").Rows);
    }

    [Fact]
    public void A_record_that_cant_be_read_is_listed_as_not_checked()
    {
        FormKey list = default, other = default;
        using var game = new Game(m =>
        {
            Person(m, "TC_Good", "Good Name");
            list = m.FormLists.AddNew("TC_List").FormKey;
            other = m.FormLists.AddNew("TC_Other").FormKey;
        });
        var bad = FormKey.Factory("ABCDEF:TcBase.esm");
        var r = game.Names("TcBase.esm", lo => ReadRepair.Remember(lo[0].Mod, [], [bad]));
        Assert.Single(r.Rows);
        Assert.Contains(bad.ToString(), Assert.Single(r.NotChecked));
        Assert.Contains("1 thing not checked", TemplateChain.Summary(r));
        // an unreadable copy of a form list counts too, though another plugin's copy was read
        Assert.Contains("could add entries", Assert.Single(game.Names(list, lo => ReadRepair.Remember(lo[0].Mod, [], [other])).NotChecked));
        Assert.Contains("could add entries", Assert.Single(game.Names(list, lo => ReadRepair.Remember(lo[0].Mod, [], [bad])).NotChecked));
    }

    [Fact]
    public void A_record_that_is_no_npc_or_ship_says_so()
    {
        FormKey list = default, other = default;
        using var game = new Game(m =>
        {
            list = List(m, "TC_List").FormKey;
            other = m.GenericBaseForms.AddNew("TC_NoShip").FormKey;
        });
        Assert.Contains("is a leveled list", game.Run(list).Problem);
        Assert.Contains("no ship", game.Run(other).Problem);
        Assert.Contains("no loaded plugin has", game.Run(new FormKey(list.ModKey, 0xABCDEF)).Problem);
        Assert.Contains("isn't in the load order", game.Names("Nowhere.esm").Problem);
        Assert.NotNull(game.Names(other).Problem);
        Assert.Single(Text(game.Run(list)).Split('\n'));
    }

    [Fact]
    public void Outside_text_is_escaped_and_the_json_holds_the_same_answer()
    {
        FormKey asked = default;
        using var game = new Game(m => asked = Person(m, "TC_Asked", null, Base, Person(m, "TC_Odd", "Odd\nName").FormKey).FormKey);
        var r = game.Run(asked);
        Assert.Contains("\"Odd\\nName\"", Text(r));
        var j = JsonDocument.Parse(TemplateChain.Json(r, 0).ToJsonString()).RootElement;
        Assert.Equal("npc", j.GetProperty("kind").GetString());
        Assert.Equal("Odd\\nName", j.GetProperty("name").GetProperty("sources")[0].GetProperty("source").GetProperty("name").GetString());
        Assert.Equal(2, j.GetProperty("name").GetProperty("sources")[0].GetProperty("chain").GetArrayLength());
        Assert.Equal(15, j.GetProperty("parts").GetArrayLength());
        var n = JsonDocument.Parse(TemplateChain.Json(game.Names("TcBase.esm"), 1).ToJsonString()).RootElement;
        Assert.Equal(2, n.GetProperty("npcCount").GetInt32());
        Assert.Equal(1, n.GetProperty("npcs").GetArrayLength());
    }

    // ---- find --template-chain and --npc-names (FindCommand.cs) ----

    static Game Guards(out FormKey guard)
    {
        FormKey g = default;
        var game = new Game(m => g = Person(m, "TC_Guard", null, Base,
            List(m, "TC_Guards", Person(m, "TC_One", "Dock Guard").FormKey, Person(m, "TC_Two", "Dock Sergeant").FormKey).FormKey).FormKey);
        guard = g;
        return game;
    }

    [Fact]
    public void Find_template_chain_prints_the_sources_in_place_of_the_fields()
    {
        using var game = Guards(out var guard);
        var (code, stdout, stderr) = game.Find("TC_Guard", "--template-chain");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"  template chain: NPC TC_Guard [{guard}], winner TcBase.esm", stdout.ReplaceLineEndings("\n").Split('\n'));
        Assert.Contains("\"Dock Sergeant\", TC_Two [", stdout);
        Assert.Contains("RESULT: FOUND 1 record; 1 of 15 parts from a template (", stdout);
        Assert.DoesNotContain("  fields:", stdout);

        (_, stdout, _) = game.Find("TC_Guard", "--template-chain", "--max", "1");
        Assert.Contains("... and 1 more (--max 0 lists all)", stdout);
        (code, stdout, stderr) = game.Find(guard.ToString(), "--template-chain", "--type", "NPC_", "--json");
        Assert.True(code == 0, stdout + stderr);
        var chain = JsonDocument.Parse(stdout).RootElement.GetProperty("matches")[0].GetProperty("templateChain");
        Assert.Equal(("npc", 2), (chain.GetProperty("kind").GetString(), chain.GetProperty("name").GetProperty("sourceCount").GetInt32()));
    }

    [Fact]
    public void Find_npc_names_lists_a_plugin_or_a_list()
    {
        using var game = Guards(out var guard);
        game.Mod("TcEmpty.esm", (m, b) => m.MiscItems.AddNew("TC_Misc"));
        var plugin = Path.Combine(game.Data, "TcBase.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", plugin, "--data", game.Data, "--npc-names");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"  TC_Guard [{guard}]: \"Dock Guard\" or \"Dock Sergeant\", from one of 2 records through the leveled list TC_Guards [", stdout);
        Assert.Contains("RESULT: FOUND (TcBase.esm: 3 NPCs, 1 with a name from a template, 0 with no name) (", stdout);
        (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", plugin, "--data", game.Data, "--npc-names", "--max", "1", "--json");
        Assert.True(code == 0, stdout + stderr);
        var names = Assert.Single(JsonDocument.Parse(stdout).RootElement.GetProperty("npcNames").EnumerateArray());
        Assert.Equal((3, 1), (names.GetProperty("npcCount").GetInt32(), names.GetProperty("npcs").GetArrayLength()));
        (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", Path.Combine(game.Data, "TcEmpty.esm"), "--data", game.Data, "--npc-names");
        Assert.True(code == 1, stdout + stderr);
        Assert.Contains("RESULT: NOT FOUND (no NPC in TcEmpty.esm: 0 NPCs", stdout);

        (code, stdout, stderr) = game.Find("TC_Guards", "--npc-names");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("  NPC names in TC_Guards [", stdout);
        Assert.Contains("RESULT: FOUND 1 record; 2 NPCs, 0 with a name from a template, 0 with no name (", stdout);
        Assert.DoesNotContain("  fields:", stdout);
        // a list is a record of its own, so its names are in its entry of matches (AGENTS.md, task 37)
        (code, stdout, stderr) = game.Find("TC_Guards", "--npc-names", "--json");
        Assert.True(code == 0, stdout + stderr);
        var root = JsonDocument.Parse(stdout).RootElement;
        Assert.False(root.TryGetProperty("npcNames", out _));
        Assert.Equal(2, Assert.Single(root.GetProperty("matches").EnumerateArray()).GetProperty("npcNames").GetProperty("npcCount").GetInt32());
    }

    [Fact]
    public void Find_template_chain_and_npc_names_refuse_what_they_cannot_read()
    {
        FormKey deleted = default;
        using var game = new Game(m =>
        {
            Person(m, "TC_A", "Name A");
            List(m, "TC_List");
            m.GenericBaseForms.AddNew("TC_NoShip");
            deleted = Person(m, "TC_Gone", "Gone").FormKey;
        }).Mod("TcMod.esm", (m, b) =>
        {
            var gone = m.Npcs.GetOrAddAsOverride(b.Npcs[deleted]);
            gone.IsDeleted = true;
            gone.IsCompressed = false;   // a deleted record is written with no data, which a compressed one can't be
        });
        void Refused(string message, params string[] args)
        {
            var (code, stdout, stderr) = game.Find(args);
            Assert.True(code == 2, $"{string.Join(' ', args)}: exit {code}\n{stdout}{stderr}");
            Assert.Contains(message, stderr);
            Assert.Contains("RESULT: CANNOT CHECK (", stdout);
        }
        Refused("TC_List is a LVLN record, and --template-chain reads only a character or ship (NPC_ or GBFM)", "TC_List", "--template-chain");
        Refused("TC_A is a NPC_ record, and --npc-names reads only a form list or leveled NPC list (FLST or LVLN)", "TC_A", "--npc-names");
        Refused("--npc-names doesn't go with --editorid-match", "--editorid-match", "TC_", "--npc-names");
        Refused("--npc-names lists names only, so it doesn't go with --full", "TC_List", "--npc-names", "--full");
        Refused("the records --template-chain and --npc-names print", "TC_A", "--max", "5");
        var plugin = Path.Combine(game.Data, "TcBase.esm");
        var (listing, _, error) = ExeTests.RunSplit("find", "--plugin", plugin, "--data", game.Data, "--template-chain");
        Assert.Equal(2, listing);
        Assert.Contains("--template-chain looks at one character or ship", error);
        (listing, _, error) = ExeTests.RunSplit("find", "--plugin", plugin, "--data", game.Data, "--npc-names", "--type", "MISC");
        Assert.Equal(2, listing);
        Assert.Contains("--npc-names reads a plugin's NPCs (NPC_)", error);

        // the record is there, but the option has no answer for it
        foreach (var (id, why) in new[] { (deleted.ToString(), "the record is deleted in TcMod.esm"), ("TC_NoShip", "is no ship and names no template") })
        {
            var (code, stdout, stderr) = game.Find(id, "--template-chain");
            Assert.True(code == 1, stdout + stderr);
            Assert.Contains(why, stdout[stdout.IndexOf("RESULT: FOUND 1 record; ", StringComparison.Ordinal)..]);
        }
    }
}
