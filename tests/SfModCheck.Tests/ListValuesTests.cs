// sf-mod-check: find --compare compares links by the record they name, not by the number a plugin stores
// (ListValues.cs, 0.38.1). A copy that changes nothing must be the same, whatever master list its plugin has.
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

public class ListValuesTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>What the test records link to; all are LvBase.esm's own.</summary>
    sealed class Ids
    {
        public FormKey Item, Other, Keyword, Keyword2, Faction, Person, Global, Curve, Loot, Outfit, Swap, Reference;
    }

    /// <summary>A record with one list. Fill puts the list in, with stored numbers from Raw, which gives a record's number in the plugin
    /// the copy goes into. Changed makes another version of the list, whose link names another record.</summary>
    sealed record Case(string Name, string? Field, Func<StarfieldMod, IMajorRecord> New, Action<IMajorRecord, Ids, Func<FormKey, uint>, bool> Fill);

    static ConditionFloat Cond(ConditionData data) => new() { CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1, Data = data };

    static ConditionFloat Has(FormKey keyword)
    {
        var d = new HasKeywordConditionData();
        d.FirstParameter.Link.SetTo(keyword);
        return Cond(d);
    }

    static ExtraData Owned(FormKey who, FormKey global, int rank)
    {
        if (global.IsNull) { var f = new FactionOwner { RequiredRank = rank }; f.Faction.SetTo(who); return new ExtraData { Owner = f, ItemCondition = 1 }; }
        var n = new NpcOwner();
        n.Npc.SetTo(who);
        n.Global.SetTo(global);
        return new ExtraData { Owner = n, ItemCondition = 1 };
    }

    static ContainerEntry Held(FormKey item, ExtraData? data)
    {
        var e = new ContainerEntry { Item = new ContainerItem { Count = 3 }, Data = data };
        e.Item.Item.SetTo(item);
        return e;
    }

    static LeveledItemEntry Lev(FormKey item, ExtraData? data, params Condition[] conditions)
    {
        var e = new LeveledItemEntry { Level = 1, Count = 1, Data = data };
        e.Reference.SetTo(item);
        e.Conditions.AddRange(conditions);
        return e;
    }

    /// <summary>A recipe with one condition.</summary>
    static Case Recipe(string name, Func<Ids, Func<FormKey, uint>, bool, ConditionData> data) => new(name, "Conditions", m => m.ConstructibleObjects.AddNew(name),
        (r, k, raw, changed) => ((ConstructibleObject)r).Conditions.SetTo([Cond(data(k, raw, changed))]));

    static Case[] Cases() =>
    [
        new("LV_Items", null, m => m.FormLists.AddNew("LV_Items"), (r, k, _, c) =>
            ((FormList)r).Items.SetTo(new[] { k.Item, c ? k.Curve : k.Other }.Select(x => x.ToLink<IStarfieldMajorRecordGetter>()))),
        new("LV_Conditional", "ConditionalEntries", m => m.FormLists.AddNew("LV_Conditional"), (r, k, _, c) =>
        {
            ((FormList)r).Items.SetTo(new[] { k.Item, k.Other }.Select(x => x.ToLink<IStarfieldMajorRecordGetter>()));
            ((FormList)r).ConditionalEntries.SetTo([new FormListConditionalEntry { Index = 1, Conditions = [Has(c ? k.Keyword2 : k.Keyword)] }]);
        }),
        new("LV_Loot", null, m => m.LeveledItems.AddNew("LV_Loot"), (r, k, _, c) =>
            ((LeveledItem)r).Entries = [Lev(k.Item, null, Has(c ? k.Keyword2 : k.Keyword)), Lev(k.Other, Owned(k.Faction, FormKey.Null, 2))]),
        new("LV_LootConditions", "Conditions", m => m.LeveledItems.AddNew("LV_LootConditions"), (r, k, _, c) =>
            ((LeveledItem)r).Conditions.SetTo([Has(k.Keyword), Has(c ? k.Faction : k.Keyword2)])),
        new("LV_Box", null, m => m.Containers.AddNew("LV_Box"), (r, k, _, c) =>
            ((Container)r).Items = [Held(k.Item, Owned(k.Faction, FormKey.Null, c ? 1 : 3)), Held(k.Other, Owned(k.Person, k.Global, 0)), Held(k.Loot, Owned(k.Faction, FormKey.Null, -1))]),
        new("LV_Clothes", null, m => m.Outfits.AddNew("LV_Clothes"), (r, k, _, c) => ((Outfit)r).Items = [(c ? k.Loot : k.Outfit).ToLink<IOutfitTargetGetter>()]),
        new("LV_NpcKeywords", "Keywords", m => m.Npcs.AddNew("LV_NpcKeywords"), (r, k, _, c) => ((Npc)r).Keywords = [k.Keyword.ToLink<IKeywordGetter>(), (c ? k.Faction : k.Keyword2).ToLink<IKeywordGetter>()]),
        new("LV_NpcFactions", "Factions", m => m.Npcs.AddNew("LV_NpcFactions"), (r, k, _, c) =>
        {
            var f = new RankPlacement { Rank = c ? (sbyte)1 : (sbyte)2 };
            f.Faction.SetTo(k.Faction);
            ((Npc)r).Factions.SetTo([f]);
        }),
        new("LV_NpcItems", "Items", m => m.Npcs.AddNew("LV_NpcItems"), (r, k, _, c) => ((Npc)r).Items = [Held(k.Item, Owned(k.Faction, FormKey.Null, c ? 0 : 1))]),
        new("LV_NpcRdsa", "RDSAs", m => m.Npcs.AddNew("LV_NpcRdsa"), (r, k, raw, c) => ((Npc)r).RDSAs = [new NpcRDSA { UnknownInt4 = (int)raw(c ? k.Keyword2 : k.Keyword) }]),
        new("LV_NpcRdsaLinked", "RDSAs", m => m.Npcs.AddNew("LV_NpcRdsaLinked"), (r, k, raw, c) =>
        {
            var e = new NpcRDSA { UnknownInt4 = (int)raw(c ? k.Keyword2 : k.Keyword) };
            e.UnknownLink1.SetTo(k.Item);   // the entry is matched by this link, and the number is one of its values
            ((Npc)r).RDSAs = [e];
        }),
        // an activity's text names its forms by their numbers
        new("LV_Perk", "Ranks", m => m.Perks.AddNew("LV_Perk"), (r, k, raw, c) =>
            ((Perk)r).Ranks.SetTo([new PerkRank { Activities = [new Activity { Configuration = $"{{\"Stream\":[\"{raw(c ? k.Other : k.Item)}\"],\"Goal\":5}}" }] }])),
        Recipe("LV_Keyword", (k, _, c) => Has(c ? k.Keyword2 : k.Keyword).Data),
        // run on a linked reference: the third parameter is the keyword of the link
        Recipe("LV_LinkedRef", (k, raw, c) => new GetDeadConditionData { RunOnType = Condition.RunOnType.LinkedReference, Unknown3 = (int)raw(c ? k.Keyword2 : k.Keyword) }),
        // the condition uses aliases for one parameter, and the other is a record
        Recipe("LV_Alias", (k, raw, c) =>
        {
            var d = new HasKeywordConditionData { UseAliases = true };
            d.FirstParameter.Index = raw(c ? k.Keyword2 : k.Keyword);
            return d;
        }),
        Recipe("LV_AliasNumber", (_, _, c) => { var d = new HasKeywordConditionData { UseAliases = true }; d.FirstParameter.Index = c ? 4u : 5u; return d; }),
        Recipe("LV_EquipType", (k, raw, c) => new GetIsUsedItemEquipTypeConditionData { FirstParameter = (EquipTypeFlag)raw(c ? k.Keyword2 : k.Keyword) }),
        Recipe("LV_Option", (k, raw, c) => new UnknownConditionData { Function = (Condition.Function)967, ParameterOne = (int)raw(c ? k.Keyword2 : k.Keyword), ParameterTwo = 1 }),
        new("LV_Quest", "Aliases", m => m.Quests.AddNew("LV_Quest"), (r, k, _, c) =>
            ((Quest)r).Aliases = [new QuestReferenceAlias { ID = 1, Name = "One", Conditions = [Has(c ? k.Keyword2 : k.Keyword)] }]),
        new("LV_Broken", "Components", m => m.MiscItems.AddNew("LV_Broken"), (r, k, raw, c) =>
        {
            var res = new ResistanceDestructible { Value = 5, Unknown = raw(c ? k.Item : k.Curve) };
            res.DamageType.SetTo(k.Keyword);
            ((MiscItem)r).Components.SetTo([new DestructibleObjectComponent { Destructible = new Destructible
            {
                Data = new DestructableData { Health = 10 }, Resistances = [res], DSDL = BitConverter.GetBytes(raw(k.Loot)),
                Stages = [new DestructionStage { UnusedMaterialSwap = (int)raw(k.Swap) }],
            } }]);
        }),
        new("LV_Planet", "Components", m => m.MiscItems.AddNew("LV_Planet"), (r, k, raw, c) =>
            ((MiscItem)r).Components.SetTo([new PlanetContentManagerContentPropertiesComponent { UNAM = raw(c ? k.Item : k.Global), NAM5 = raw(k.Curve), NAM6 = raw(k.Curve), NAM7 = raw(k.Curve) }])),
        new("LV_Case", "Components", m => m.MiscItems.AddNew("LV_Case"), (r, k, raw, c) =>
            ((MiscItem)r).Components.SetTo([new DisplayCaseComponent { Items = [new DisplayCaseComponentItem { Unknown1 = raw(c ? k.Item : k.Keyword) }] }])),
        new("LV_Scene", "Actions", m => { var q = m.Quests.AddNew("LV_SceneQuest"); var s = new Scene(m) { EditorID = "LV_Scene" }; s.Quest.SetTo(q); q.Scenes.Add(s); return s; }, (r, k, raw, c) =>
            ((Scene)r).Actions = [new CameraSceneAction { Index = 1, CameraShots = [new CameraSceneShot { ALLA = (int)raw(c ? k.Item : k.Reference) }] }]),
    ];

    /// <summary>LvBase.esm with the cases, and LvPatch.esm, whose master list has LvOther.esm in front, with a copy of each.</summary>
    static Dictionary<string, ListCompareResult> Compare(bool light, bool changed, params Case[] cases) => Compare(light, changed, false, cases);

    static Dictionary<string, ListCompareResult> Compare(bool light, bool changed, bool turned, params Case[] cases)
    {
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var style = light ? PluginStyle.Light : PluginStyle.Full;
        var (ownBase, inPatch) = light ? (0xFE000000u, 0xFE001000u) : (0u, 0x01000000u);
        if (cases.Length == 0) cases = Cases();
        using (var g = new GameData(data))
        {
            var other = Plugin.New("LvOther.esm", style, "test", "made-up plugin in front");
            var spare = other.MiscItems.AddNew("LV_Spare").FormKey;
            PluginWriter.Write(other, data, g, NoGap);

            var b = Plugin.New("LvBase.esm", style, "test", "made-up base");
            var k = new Ids
            {
                Item = b.MiscItems.AddNew("LV_Item").FormKey, Other = b.MiscItems.AddNew("LV_Other").FormKey, Keyword = b.Keywords.AddNew("LV_Kw").FormKey, Keyword2 = b.Keywords.AddNew("LV_Kw2").FormKey,
                Faction = b.Factions.AddNew("LV_Fact").FormKey, Person = b.Npcs.AddNew("LV_Person").FormKey, Global = b.Globals.AddNew("LV_Global").FormKey, Curve = b.CurveTables.AddNew("LV_Curve").FormKey,
                Loot = b.LeveledItems.AddNew("LV_AnyLoot").FormKey, Outfit = b.Armors.AddNew("LV_Hat").FormKey, Swap = b.MiscItems.AddNew("LV_Swap").FormKey, Reference = b.MiscItems.AddNew("LV_Ref").FormKey,
            };
            var made = cases.Select(c => (c, Rec: c.New(b))).ToList();
            foreach (var (c, rec) in made) c.Fill(rec, k, f => ownBase | f.ID, false);
            PluginWriter.Write(b, data, g, NoGap);

            var p = Plugin.New("LvPatch.esm", PluginStyle.Light, "test", "made-up patch");
            p.FormLists.AddNew("LV_UsesOther").Items.Add(spare.ToLink<IStarfieldMajorRecordGetter>());
            var cache = g.Open("LvBase.esm").ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>();
            foreach (var (c, rec) in made)
            {
                var copy = cache.ResolveContext(rec.FormKey, rec.Registration.GetterType).GetOrAddAsOverride(p);
                c.Fill((IMajorRecord)copy, k, f => inPatch | f.ID, changed);
            }
            g.Open("LvOther.esm");
            PluginWriter.Write(p, data, g, new WriteOptions { GapCheck = false, FixEffects = false, MasterOrder = [ModKey.FromFileName("LvOther.esm"), ModKey.FromFileName("LvBase.esm")] });
        }
        Assert.Equal(["LvOther.esm", "LvBase.esm"], GameData.HeaderMasters(Path.Combine(data, "LvPatch.esm")));

        return Run(box, data, "LvBase.esm", cases.Select(c => (c.Name, c.Field)), turned, "LvOther.esm", "LvBase.esm", "LvPatch.esm");
    }

    /// <summary>find --compare of the winning copy of each record with the one in the plugin from.</summary>
    static Dictionary<string, ListCompareResult> Run(Sandbox box, string data, string from, IEnumerable<(string Name, string? Field)> records, params string[] plugins) =>
        Run(box, data, from, records, false, plugins);

    /// <param name="turned">the winning copy is the first list</param>
    static Dictionary<string, ListCompareResult> Run(Sandbox box, string data, string from, IEnumerable<(string Name, string? Field)> records, bool turned, params string[] plugins)
    {
        var order = Path.Combine(box.Dir, "Plugins.txt");
        File.WriteAllLines(order, plugins.Select(p => "*" + p));
        var lo = LoadOrderSetup.Build(data, order);
        try
        {
            var ids = lo.Plugins.Select(x => (IStarfieldModGetter)x.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
            return records.ToDictionary(c => c.Name, c =>
            {
                var m = Assert.Single(FindCommand.ByEditorId(c.Name, null, lo.Plugins, []));
                var side = new ListSide(m.Key, m.Copies, lo.Plugins, ids);
                return ListCompare.Run(turned ? new ListCompareSettings(side, side with { Plugin = from }, c.Field) : new ListCompareSettings(side with { Plugin = from }, side, c.Field));
            });
        }
        finally { foreach (var x in lo.Plugins) x.Mod.Dispose(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_copy_that_changes_nothing_is_the_same_whatever_masters_its_plugin_has(bool light)
    {
        var wrong = Compare(light, changed: false).Where(r => !r.Value.Equal || r.Value.Same.Count == 0)
            .Select(r => $"{r.Key}: {ListCompare.ResultText(r.Value)}\n{string.Join("\n", ListCompare.Lines(r.Value))}").ToList();
        Assert.True(wrong.Count == 0, string.Join("\n\n", wrong));
    }

    [Fact]
    public void Data_that_is_only_bytes_is_compared_as_bytes_and_a_note_says_so()
    {
        var bytes = new Case("LV_Bytes", "Components", m => m.MiscItems.AddNew("LV_Bytes"), (r, k, raw, _) =>
            ((MiscItem)r).Components.SetTo([new LightAttachmentFormComponent { REFL = BitConverter.GetBytes(raw(k.Item)) }]));
        const string note = "entries that differ hold data that is only known as bytes or as a number; a link in it has other bytes in a plugin with other masters, so such an entry can differ although it says the same";
        var r = Compare(false, false, bytes)["LV_Bytes"];
        Assert.Equal((1, 1), (r.OnlyFirst.Count, r.OnlySecond.Count));
        Assert.Contains(note, r.Notes);
        Assert.DoesNotContain(note, Compare(false, true, Cases()[0])["LV_Items"].Notes);   // it holds no such data
    }

    /// <summary>The number LvBase.esm stores for a record of its own names one of LvOther.esm's in LvPatch.esm.</summary>
    [Fact]
    public void Equal_bytes_that_can_name_two_records_get_a_note()
    {
        static Case Bytes(string name, Func<Ids, FormKey> of) => new(name, "Components", m => m.MiscItems.AddNew(name), (r, k, _, _) =>
            ((MiscItem)r).Components.SetTo([new LightAttachmentFormComponent { REFL = new byte[] { 66 }.Concat(BitConverter.GetBytes(of(k).ID)).ToArray() }]));
        // LV_Item and LvOther.esm's LV_Spare have the same ID; nothing has the ID 000FF0
        var r = Compare(false, false, Bytes("LV_Trap", k => k.Item), Bytes("LV_Fine", _ => FormKey.Factory("000FF0:LvBase.esm")));
        Assert.True(r["LV_Trap"].Equal && r["LV_Fine"].Equal);
        Assert.Contains("entry 1 of the first list is counted as the same as in the second, but it holds data that is only known as bytes or as a number; if a link is in it, it can name another record there", r["LV_Trap"].Notes);
        Assert.Empty(r["LV_Fine"].Notes);
    }

    /// <summary>A line's voice file number holds the place of the file's plugin among the full masters.</summary>
    [Theory]
    [InlineData(0x01ABCDEFu, true)]    // LvBase.esm is the patch's second full master
    [InlineData(0x01ABCDEEu, false)]
    [InlineData(0x00ABCDEFu, false)]   // the same number, but now LvOther.esm's file
    public void A_voice_file_is_compared_with_its_plugin(uint inPatch, bool same)
    {
        var r = Compare(false, false, Line(true, [0x00ABCDEF], [inPatch]))["LV_Line"];
        Assert.Equal(same, r.Equal);
        Assert.DoesNotContain(r.Notes, n => n.Contains("voice file"));   // a place names one plugin
    }

    /// <summary>A line with these voice file numbers, in LvBase.esm and in the patch; with an emotion a response is known by it, else by its whole value.</summary>
    static Case Line(bool emotion, uint[] inBase, uint[] inPatch) => new("LV_Line", "Responses", m =>
    {
        var q = m.Quests.AddNew("LV_LineQuest");
        var topic = new DialogTopic(m) { EditorID = "LV_Topic" };
        topic.Quest.SetTo(q);
        q.DialogTopics.Add(topic);
        var info = new DialogResponses(m) { EditorID = "LV_Line" };
        topic.Responses.Add(info);
        return info;
    }, (r, k, raw, _) => ((DialogResponses)r).Responses.SetTo((raw(k.Item) is < 0x01000000 or (>= 0xFE000000 and < 0xFE001000) ? inBase : inPatch).Select(n =>
    {
        var one = new DialogResponse { WEMFile = n, ResponseText = "Hello" };
        if (emotion) one.Emotion.SetTo(k.Keyword);
        return one;
    })));

    /// <summary>A light plugin's own line can name its file by a place; a copy in another plugin has FE there, which doesn't say which light plugin.</summary>
    [Theory]
    [InlineData(true, 0x00ABCDEFu, 0xFEABCDEFu, true)]
    [InlineData(false, 0x00ABCDEFu, 0xFEABCDEFu, true)]
    [InlineData(true, 0xFEABCDEFu, 0xFEABCDEFu, true)]
    [InlineData(true, 0x00ABCDEFu, 0xFEABCDEEu, false)]
    [InlineData(true, 0x00ABCDEFu, 0x00ABCDEFu, false)]   // the same number, but now LvPatch.esm's own file
    public void A_light_plugins_voice_file_is_the_same_in_a_copy_and_a_note_says_the_doubt(bool emotion, uint inBase, uint inPatch, bool same)
    {
        var r = Compare(true, false, Line(emotion, [inBase], [inPatch]))["LV_Line"];
        Assert.Equal(same, r.Equal);
        const string Note = "the voice file number (WEMFile) of entry 1 of the first list is counted as the same as in the second, but it doesn't say which light or medium plugin's file it is; it can be another plugin's there";
        if (same) Assert.Contains(Note, r.Notes); else Assert.DoesNotContain(r.Notes, n => n.Contains("voice file"));
    }

    /// <summary>The patch's own file, FE and LvBase.esm's file: the middle one equals both, and those two are not equal.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Voice_files_are_compared_pair_by_pair(bool turned)
    {
        var r = Compare(true, false, turned, Line(false, [0x00ABCDEF], [0x00ABCDEF, 0xFEABCDEF]))["LV_Line"];
        Assert.Equal((1, turned ? 1 : 0, turned ? 0 : 1), (r.Same.Count, r.OnlyFirst.Count, r.OnlySecond.Count));
        var pair = Assert.Single(r.Same);
        Assert.Equal((turned ? 2 : 1, turned ? 1 : 2), (pair.First.Index, pair.Second.Index));
    }

    /// <summary>Mutagen reads a placed object's snap links one number too early, so they are read from the bytes.</summary>
    [Theory]
    [InlineData(0x02000801u, 8u, true)]    // One.esm's record, after Full2.esm in Two.esm's master list
    [InlineData(0x02000802u, 8u, false)]
    [InlineData(0x02000801u, 7u, false)]
    [InlineData(0x01000801u, 8u, false)]   // the same number, but now Full2.esm's record
    [InlineData(0x07000801u, 8u, false)]   // past the end of the masters
    public void Snap_links_are_compared_by_their_records(uint link, uint node, bool same)
    {
        using var game = HiddenLinksTests.WithMasters();
        static byte[] Snaps(params uint[] n) => n.SelectMany(BitConverter.GetBytes).ToArray();
        game.Mod("One.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Scale = 2; }, null, ("B_Ref", "XSL1", own => Snaps(2, own | 0x801, 1, 9, 8, own | 0x802, 0)));
        game.Mod("Two.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Scale = 2; }, ["Full2.esm", "One.esm"], ("B_Ref", "XSL1", _ => Snaps(2, link, 1, 9, node, 0x02000802, 0)));
        File.Delete(Path.Combine(game.Data, "Starfield.esm"));   // WithMasters copies Base.esm there, with the same EditorIDs
        var masters = GameData.HeaderMasters(Path.Combine(game.Data, "Two.esm"));
        Assert.Equal(["Base.esm", "Full2.esm", "One.esm"], masters);
        var r = Run(game, game.Data, "One.esm", [("B_Ref", "SnapLinks")], [.. masters, "Two.esm"])["B_Ref"];
        Assert.Equal((2, 2, same), (r.First!.Entries, r.Second!.Entries, r.Equal));
        Assert.Contains(r.Same, p => p.First.Target?.ToString() == "000802:One.esm");
        Assert.DoesNotContain(r.OnlySecond, e => e.Target is null or { IsNull: true });   // each names something
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_link_to_another_record_is_still_a_difference(bool light)
    {
        var missed = Compare(light, changed: true).Where(r => r.Value.OnlyFirst.Count + r.Value.OnlySecond.Count + r.Value.Changed.Count == 0).Select(r => $"{r.Key}: {ListCompare.ResultText(r.Value)}").ToList();
        Assert.True(missed.Count == 0, string.Join("\n", missed));
    }
}
