// sf-mod-check spec-check: links go by the record they name (SpecLinks.cs), also where Mutagen gives a stored number, and a
// condition's text says all of the condition. One made-up mod is built four times: its base plugin full or light, and
// another master in front of it or not, so that every stored number differs. The same spec must give the same answer each time.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;

namespace SfModCheck.Tests;

public sealed class SpecLinksGame : Sandbox
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    readonly Dictionary<(bool Light, bool Front), LoadOrderSetup> orders = [];

    public IReadOnlyList<PluginInfo> Plugins(bool light, bool front) => orders[(light, front)].Plugins;

    public SpecLinksGame()
    {
        foreach (var light in new[] { false, true })
            foreach (var front in new[] { false, true })
                orders[(light, front)] = Make(light, front);
    }

    internal static ConditionFloat Cond(ConditionData d) => new() { ComparisonValue = 1, Data = d };

    LoadOrderSetup Make(bool light, bool front)
    {
        var data = Sub($"{(light ? "light" : "full")}{(front ? "-front" : "")}");
        var style = light ? PluginStyle.Light : PluginStyle.Full;
        FormKey spare, kw, other;
        using (var g = new GameData(data))
        {
            var o = Plugin.New("SlOther.esm", style, "test", "made-up plugin in front");
            spare = o.MiscItems.AddNew("SL_Spare").FormKey;
            o.Keywords.AddNew("SL_NotThis");
            PluginWriter.Write(o, data, g, NoGap);
            var b = Plugin.New("SlBase.esm", style, "test", "made-up base");
            kw = b.Keywords.AddNew("SL_Key").FormKey;
            other = b.Keywords.AddNew("SL_Other").FormKey;
            PluginWriter.Write(b, data, g, NoGap);
        }
        // the number SL_Key has in SlMod.esm
        var n = (light ? front ? 0xFE001000u : 0xFE000000u : front ? 0x01000000u : 0u) | kw.ID;
        using (var g = new GameData(data))
        {
            g.Open("SlOther.esm");
            g.Open("SlBase.esm");
            var m = Plugin.New("SlMod.esm", PluginStyle.Full, "test", "made-up mod");
            if (front) m.FormLists.AddNew("SL_First").Items.Add(spare.ToLink<IStarfieldMajorRecordGetter>());
            var item = m.MiscItems.AddNew("SL_Item");
            item.Keywords = [kw.ToLink<IKeywordGetter>()];
            void Recipe(string id, ConditionFloat c) => m.ConstructibleObjects.AddNew(id).Conditions.Add(c);
            var has = new HasKeywordConditionData();
            has.FirstParameter.Link.SetTo(kw);
            Recipe("SL_Plain", Cond(has));
            Recipe("SL_Option", Cond(new UnknownConditionData { Function = (Condition.Function)967, ParameterOne = (int)n, ParameterTwo = 1 }));
            Recipe("SL_EquipType", Cond(new GetIsUsedItemEquipTypeConditionData { FirstParameter = (EquipTypeFlag)n }));
            Recipe("SL_Linked", Cond(new GetDeadConditionData { RunOnType = Condition.RunOnType.LinkedReference, Unknown3 = (int)n }));
            Recipe("SL_OnAlias", Cond(new GetDeadConditionData { RunOnType = Condition.RunOnType.QuestAlias, Unknown3 = 3 }));
            var viaAlias = new HasKeywordConditionData { UseAliases = true };
            viaAlias.FirstParameter.Index = n;
            Recipe("SL_Aliases", Cond(viaAlias));
            var swapped = Cond(new GetDeadConditionData());
            swapped.Flags = Condition.Flag.SwapSubjectAndTarget;
            Recipe("SL_Swapped", swapped);
            var voice = new GetIsVoiceTypeConditionData();
            voice.VoiceTypeOrList.Link.SetTo(kw);   // any record will do
            Recipe("SL_Voice", Cond(voice));
            var voiceViaAlias = new GetIsVoiceTypeConditionData { UseAliases = true };
            voiceViaAlias.VoiceTypeOrList.Index = n;
            Recipe("SL_VoiceAliases", Cond(voiceViaAlias));
            var id = new GetIsIDConditionData();   // takes a record of any type
            id.FirstParameter.Link.SetTo(kw);
            Recipe("SL_AnyType", Cond(id));
            var mod = new WeaponModification(m) { EditorID = "SL_Mod" };
            mod.Properties.Add(new ObjectModIntProperty<Weapon.Property> { Value = 30, FunctionType = ObjectModProperty.FloatFunctionType.Add });
            m.ObjectModifications.Add(mod);
            m.Npcs.AddNew("SL_Npc").RDSAs = [new NpcRDSA { UnknownInt4 = (int)n }];
            m.Npcs.AddNew("SL_NoLink").RDSAs = [new NpcRDSA { UnknownInt4 = 0 }];
            m.MiscItems.AddNew("SL_Broken").Components.SetTo([new DestructibleObjectComponent { Destructible = new Destructible
            {
                Data = new DestructableData { Health = 10 }, Resistances = [new ResistanceDestructible { Value = 5, Unknown = n }], DSDL = BitConverter.GetBytes(n),
                Stages = [new DestructionStage { UnusedMaterialSwap = (int)n }],
            } }]);
            m.MiscItems.AddNew("SL_Planet").Components.SetTo([new PlanetContentManagerContentPropertiesComponent { UNAM = n, NAM5 = n, NAM6 = n, NAM7 = n }]);
            m.MiscItems.AddNew("SL_Case").Components.SetTo([new DisplayCaseComponent { Items = [new DisplayCaseComponentItem { Unknown1 = n }] }]);
            var proj = m.Projectiles.AddNew("SL_Proj");
            (proj.UnknownPROD1, proj.UnknownPROD3) = (n, 7);
            var both = m.Projectiles.AddNew("SL_Both");
            (both.UnknownPROD1, both.UnknownPROD3) = (n, n);
            m.Packages.AddNew("SL_Pack").Data[1] = new PackageDataLocation { Name = "Place", Location = new LocationTargetRadius { Radius = 500, Target = new LocationFallback { Type = (LocationTargetRadius.LocationType)16, Data = (int)n } } };
            m.Perks.AddNew("SL_Perk").Ranks.Add(new PerkRank { Activities = [new Activity { ATAN = "a", Configuration = $"{{\"Stream\": [{n}, \"{n + 1}\"], \"Count\": 5}}" }] });
            m.Weathers.AddNew("SL_Weather").CLDC = BitConverter.GetBytes(n);
            m.Npcs.AddNew("SL_Race").ONA2 = (byte[])[8, 0, 0, 0, 1, 2, 3, 4, .. BitConverter.GetBytes(n)];   // an unarmed weapon alone
            var line = new DialogResponses(m) { EditorID = "SL_Line", Responses = { new DialogResponse { ResponseText = "Words.", WEMFile = (light ? 0u : front ? 2u : 1u) << 24 | 0xABCDEF } } };
            var talk = m.Quests.AddNew("SL_Talk");
            talk.DialogTopics.Add(new DialogTopic(m) { EditorID = "SL_Topic", Quest = talk.ToNullableLink<IQuestGetter>(), Responses = { line } });
            PluginWriter.Write(m, data, g, new WriteOptions { GapCheck = false, FixEffects = false, MasterOrder = front ? [ModKey.FromFileName("SlOther.esm"), ModKey.FromFileName("SlBase.esm")] : null });
        }
        string[] masters = front ? ["SlOther.esm", "SlBase.esm"] : ["SlBase.esm"];
        Assert.Equal(masters, GameData.HeaderMasters(Path.Combine(data, "SlMod.esm")));
        string[] order = [.. masters, "SlMod.esm"];
        return LoadOrderSetup.Build(data, new LoadOrderSetup.PluginOrder([.. order], [], "test", true), []);
    }

    public override void Dispose()
    {
        foreach (var p in orders.Values.SelectMany(o => o.Plugins)) p.Mod.Dispose();
        base.Dispose();
    }
}

public class SpecLinksTests(SpecLinksGame game) : IClassFixture<SpecLinksGame>
{
    const string Key = "SL_Key [000800:SlBase.esm]", Other = "SL_Other [000801:SlBase.esm]";

    SpecRecordRow Run(bool light, bool front, string record, string field, params string[] values)
    {
        var f = new SpecField(field, values, false, false, SpecIgnore.Nothing, true);   // a line of a table: one value, or a list with one entry
        var spec = new Spec("spec", [new SpecRecord(record, null, [f])]);
        return Assert.Single(SpecCheck.Run(new SpecCheckSettings(game.Plugins(light, front), "SlMod.esm", spec)).Records);
    }

    /// <summary>The right value matches in all four builds, and the wrong one in none.</summary>
    void Check(string record, string field, string right, string wrong)
    {
        foreach (var light in new[] { false, true })
            foreach (var front in new[] { false, true })
            {
                var r = Run(light, front, record, field, right);
                Assert.True(r.Status == SpecStatus.Matching, $"light {light}, front {front}: {r.Status} {r.Note} {r.Fields.FirstOrDefault()?.Note} {string.Join(" | ", r.Fields.FirstOrDefault()?.Actual ?? [])}");
                Assert.Equal(SpecStatus.Different, Run(light, front, record, field, wrong).Status);
            }
    }

    [Theory]
    [InlineData("SL_Item", "Keywords")]
    [InlineData("SL_Npc", "RDSAs.UnknownInt4")]
    [InlineData("SL_Broken", "Components.Destructible.DSDL")]
    [InlineData("SL_Broken", "Components.Destructible.Resistances.Unknown")]
    [InlineData("SL_Broken", "Components.Destructible.Stages.UnusedMaterialSwap")]
    [InlineData("SL_Planet", "Components.UNAM")]
    [InlineData("SL_Planet", "Components.NAM7")]
    [InlineData("SL_Case", "Components.Items.Unknown1")]
    public void A_link_is_the_record_it_names_whatever_the_master_list(string record, string field)
    {
        Check(record, field, "SL_Key", "SL_Other");
        Check(record, field, "000800:SlBase.esm", "000801:SlBase.esm");
        Check(record, field, Key, Other);
        // the record at the same place in the other master, which one of the builds would call the same by its number
        Check(record, field, "SL_Key", "000800:SlOther.esm");
    }

    const string Stream = "Ranks[0].Activities[0].Configuration";

    /// <summary>Links that the module's own list lacked before it asked HiddenMembers and LinkPlaces.</summary>
    [Theory]
    [InlineData("SL_Proj", "UnknownPROD1")]
    [InlineData("SL_Pack", "Data[0].Location.Target.Data")]
    [InlineData("SL_Weather", "CLDC")]
    public void A_link_that_only_the_stored_bytes_tell_goes_by_its_record_too(string record, string field)
    {
        A_link_is_the_record_it_names_whatever_the_master_list(record, field);
        foreach (var front in new[] { false, true })
        {
            var row = Assert.Single(Run(false, front, record, field, front ? "16779264" : "2048").Fields);   // the stored number
            Assert.Equal(SpecStatus.Different, row.Status);
            Assert.Equal([Key], row.Actual!);
        }
        Assert.Contains("a number there names a record", Run(false, false, "SL_Proj", "UnknownPROD1", "2048").Fields[0].Note);
        Check("SL_Proj", "UnknownPROD3", "7", "8");   // a plain number stays one
    }

    [Fact]
    public void The_records_in_a_perk_activitys_text_go_by_their_names()
    {
        const string text = "{{\"Stream\": [{0}, \"{1}\"], \"Count\": 5}}";
        Check("SL_Perk", Stream, string.Format(text, "SL_Key", "SL_Other"), string.Format(text, "SL_Other", "SL_Key"));
        Check("SL_Perk", Stream, string.Format(text, Key, Other), string.Format(text, Key, "SL_Other [000800:SlBase.esm]"));
        Check("SL_Perk", Stream, string.Format(text, "000800:SlBase.esm", "000801:SlBase.esm"), string.Format(text, "000800:SlOther.esm", "000801:SlBase.esm"));
        Check("SL_Perk", Stream, string.Format(text, "\"SL_Key\"", "SL_Other"), string.Format(text, "SL_Key", "SL_Other").Replace("5", "6"));
        foreach (var no in new[] { string.Format(text, "SL_Key", "SL_Other") + " ", string.Format(text, "SL_Key", "SL_Other")[..^1], "{\"Stream\": [", "x" })
            Assert.Equal(SpecStatus.Different, Run(false, false, "SL_Perk", Stream, no).Status);
        var row = Assert.Single(Run(false, false, "SL_Perk", Stream, string.Format(text, 2048, 2049)).Fields);
        Assert.Equal((SpecStatus.Different, string.Format(text, Key, Other)), (row.Status, row.Actual![0]));
        Assert.Contains("a number there names a record", row.Note);
        SpecStatus Loose(string t) => SpecCheck.Run(new SpecCheckSettings(game.Plugins(false, true), "SlMod.esm", new Spec("spec", [new SpecRecord("SL_Perk", null, [new SpecField(Stream, [t], false, false, SpecIgnore.WhiteSpace, false)])]))).Records[0].Status;
        Assert.Equal(SpecStatus.Matching, Loose(string.Format(text, " SL_Key ", "SL_Other").Replace(": ", ":  ")));
        Assert.Equal(SpecStatus.Different, Loose(string.Format(text, "SL_Other", "SL_Other")));
    }

    [Fact]
    public void A_voice_file_goes_by_its_number_and_plugin()
    {
        Check("SL_Line", "Responses[0].WEMFile", "ABCDEF:SlMod.esm", "ABCDEF:SlBase.esm");
        Assert.Equal(["ABCDEF:SlMod.esm"], Run(false, false, "SL_Line", "Responses[0].WEMFile", "x").Fields[0].Actual!);   // a record would stand in brackets
    }

    /// <summary>FE and FD say light or medium and not which plugin, so any one that it can be is right.</summary>
    [Theory]
    [InlineData(0xFEu, false, "SlMod.esm")]
    [InlineData(0xFDu, false, null)]
    [InlineData(0xFEu, true, "SlMod.esm or VfLight.esm")]
    [InlineData(0xFDu, true, "VfMedium.esm")]
    public void A_voice_file_of_a_light_or_medium_plugin_matches_by_number_and_plugin(uint top, bool masters, string? means)
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var noGap = new WriteOptions { GapCheck = false, FixEffects = false };
        string[] before = masters ? ["VfFull.esm", "VfMedium.esm", "VfLight.esm"] : ["VfFull.esm"];
        foreach (var (name, style) in new[] { ("VfFull.esm", PluginStyle.Full), ("VfMedium.esm", PluginStyle.Medium), ("VfLight.esm", PluginStyle.Light) })
        {
            using var g = new GameData(data);
            var b = Plugin.New(name, style, "test", "made-up base");
            b.Keywords.AddNew("VF_" + style);
            PluginWriter.Write(b, data, g, noGap);
        }
        using (var g = new GameData(data))
        {
            var m = Plugin.New("SlMod.esm", PluginStyle.Light, "test", "made-up mod");
            m.MiscItems.AddNew("VF_Item").Keywords = [.. before.Select(n => g.Open(n).Keywords.First().ToLink<IKeywordGetter>())];
            var talk = m.Quests.AddNew("VF_Talk");
            talk.DialogTopics.Add(new DialogTopic(m) { EditorID = "VF_Topic", Quest = talk.ToNullableLink<IQuestGetter>(),
                Responses = { new DialogResponses(m) { EditorID = "VF_Line", Responses = { new DialogResponse { ResponseText = "Words.", WEMFile = top << 24 | 0xABCDEF } } } } });
            PluginWriter.Write(m, data, g, noGap);
        }
        SpecFieldRow Voice(string value) => Lone(data, [.. before, "SlMod.esm"], "VF_Line", "Responses[0].WEMFile", value);
        var number = (top << 24 | 0xABCDEF).ToString();
        if (means == null) { Assert.Equal(SpecStatus.Matching, Voice(number).Status); return; }   // no medium plugin there: only a number
        var names = means.Split(" or ");
        foreach (var right in names.Append(means).Append(string.Join(" or ", names.Reverse())))
        {
            var row = Voice("ABCDEF:" + right);
            Assert.Equal((right, SpecStatus.Matching), (right, row.Status));
            // a match says so when the number can mean another plugin too
            if (names.Length == 1) { Assert.Null(row.Note); continue; }
            Assert.StartsWith("the stored number doesn't say which plugin's file it is: ABCDEF:", row.Note);
            Assert.All(names, n => Assert.Contains(n, row.Note));
        }
        if (names.Length > 1)
        {
            var order = LoadOrderSetup.Build(data, new LoadOrderSetup.PluginOrder([.. before, "SlMod.esm"], [], "test", true), []);
            try
            {
                foreach (var text in new[] { "Words.", "Other words." })
                {
                    var spec = SpecCheck.Parse($$"""{ "records": [ { "record": "VF_Line", "fields": { "Responses[0].WEMFile": "ABCDEF:SlMod.esm", "Responses[0].ResponseText": "{{text}}" } } ] }""", "spec", out _);
                    Assert.Contains(SpecCheck.Lines(SpecCheck.Run(new SpecCheckSettings(order.Plugins, "SlMod.esm", spec!)), 0), l => l.Contains("; Responses[0].WEMFile: the stored number doesn't say which plugin's file it is"));
                }
            }
            finally { foreach (var p in order.Plugins) p.Mod.Dispose(); }
        }
        foreach (var wrong in new[] { number, "ABCDEE:SlMod.esm", "ABCDEE:VfLight.esm", "ABCDEF:VfFull.esm", "ABCDEF:SlMod.esm or VfFull.esm", "ABCDEF:", "ABCDEF" }.Append(names.Contains("VfMedium.esm") ? "ABCDEF:SlMod.esm" : "ABCDEF:VfMedium.esm"))
        {
            var row = Voice(wrong);
            Assert.Equal((wrong, SpecStatus.Different), (wrong, row.Status));
            Assert.Equal(names.Order(), row.Actual![0]["ABCDEF:".Length..].Split(" or ").Order());
        }
        Assert.Contains("a number there names a record or a file", Voice(number).Note);
    }

    /// <summary>What nobody can read as a record is said and never compared by its digits.</summary>
    [Theory]
    [InlineData("SL_Both", "UnknownPROD1", "SL_Key", "as a link and as a plain number")]
    [InlineData("SL_Both", "UnknownPROD3", "2048", "as a link and as a plain number")]
    [InlineData("SL_Race", "ONA2", "080000000102030400080000", "these bytes hold a link (000800:SlBase.esm at byte 8)")]
    public void A_value_that_may_be_a_link_is_not_compared(string record, string field, string value, string why)
    {
        foreach (var front in new[] { false, true })
        {
            var row = Assert.Single(Run(false, front, record, field, value).Fields);
            Assert.Equal(SpecStatus.NotChecked, row.Status);
            Assert.StartsWith("not compared as a link: ", row.Note);
            Assert.EndsWith("leave this field out, and look at it with find --full", row.Note);
            Assert.Contains(why, row.Note);
        }
    }

    [Fact]
    public void A_count_that_Mutagen_reads_as_a_snap_link_is_not_compared()
    {
        using var g = new PatchLinksTests.Game();
        g.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Scale = 2; }, null, ("B_Ref", "XSL1", own => [.. Id(1), .. Id(own | 0x801), .. Id(1), .. Id(9), .. Id(8)]));
        var row = Lone(g.Data, ["Base.esm", "Mod.esm"], "B_Ref", "SnapLinks[0].LinkedReference", "000001:Base.esm");
        Assert.Equal(SpecStatus.NotChecked, row.Status);
        Assert.Contains("it can be a count", row.Note);
        Assert.Equal(SpecStatus.Matching, Lone(g.Data, ["Base.esm", "Mod.esm"], "B_Ref", "Scale", "2").Status);
    }

    /// <summary>LinkPlaces can't look into a light plugin with no full master. A number that could name a record is then not compared, others are.</summary>
    [Fact]
    public void Without_a_full_master_only_numbers_that_can_name_no_record_are_compared()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var noGap = new WriteOptions { GapCheck = false, FixEffects = false };
        using (var g = new GameData(data))
        {
            var b = Plugin.New("SlBase.esm", PluginStyle.Light, "test", "made-up base");
            b.Keywords.AddNew("SL_Key");
            PluginWriter.Write(b, data, g, noGap);
        }
        using (var g = new GameData(data))
        {
            var from = g.Open("SlBase.esm");
            var m = Plugin.New("SlMod.esm", PluginStyle.Light, "test", "made-up mod");
            m.MiscItems.AddNew("SL_Item").Keywords = [from.Keywords.First().ToLink<IKeywordGetter>()];
            var p = m.Projectiles.AddNew("SL_Proj");
            (p.UnknownPROD1, p.UnknownPROD3) = (0xFE000800, 4000);
            PluginWriter.Write(m, data, g, noGap);
        }
        string[] order = ["SlBase.esm", "SlMod.esm"];
        foreach (var value in new[] { "SL_Key", "4261414912" }) Assert.Equal(SpecStatus.NotChecked, Lone(data, order, "SL_Proj", "UnknownPROD1", value).Status);
        Assert.Contains("may name a record", Lone(data, order, "SL_Proj", "UnknownPROD1", "SL_Key").Note);
        Assert.Equal(SpecStatus.Matching, Lone(data, order, "SL_Proj", "UnknownPROD3", "4000").Status);
        Assert.Equal(SpecStatus.Different, Lone(data, order, "SL_Proj", "UnknownPROD3", "4001").Status);
        Assert.Equal(SpecStatus.Matching, Lone(data, order, "SL_Item", "Keywords", "SL_Key").Status);
    }

    [Fact]
    public void When_the_links_cant_be_looked_for_only_small_numbers_are_compared()
    {
        var plugins = game.Plugins(false, false);
        var mod = plugins[^1];
        var record = mod.Mod.EnumerateMajorRecords().First(r => r.EditorID == "SL_Proj").FormKey;
        var places = new SpecPlaces(plugins, _ => throw new InvalidOperationException("made-up reason"));
        Assert.Null(places.Link(mod, record, 0x7FF));
        Assert.Contains("(made-up reason)", Assert.Throws<LinkInDoubt>(() => places.Link(mod, record, 0x800)).Message);
        places.Bytes(mod, record, [7, 0, 0, 0]);
        Assert.Contains("(made-up reason)", Assert.Throws<LinkInDoubt>(() => places.Bytes(mod, record, [0, 8, 0, 0])).Message);
    }

    static SpecFieldRow Lone(string data, string[] order, string record, string field, string value)
    {
        var lo = LoadOrderSetup.Build(data, new LoadOrderSetup.PluginOrder([.. order], [], "test", true), []);
        try
        {
            return Assert.Single(Assert.Single(SpecCheck.Run(new SpecCheckSettings(lo.Plugins, order[^1], new Spec("spec", [new SpecRecord(record, null, [new SpecField(field, [value], false, false, SpecIgnore.Nothing, true)])]))).Records).Fields);
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    [Fact]
    public void A_stored_0_is_no_link_and_matches_the_0_that_find_prints() => Check("SL_NoLink", "RDSAs.UnknownInt4", "0", "000000:SlBase.esm");

    [Theory]
    [InlineData("SL_Plain", "HasKeyword({0}) == 1 (run on Subject)")]
    [InlineData("SL_EquipType", "GetIsUsedItemEquipType({0}) == 1 (run on Subject)")]
    [InlineData("SL_Aliases", "HasKeyword({0}) == 1 (run on Subject)")]
    [InlineData("SL_Option", "967() == 1 (run on Subject) {{ParameterOne: {0}; ParameterTwo: 1}}")]
    [InlineData("SL_Linked", "GetDead() == 1 (run on LinkedReference) {{linked by: {0}}}")]
    [InlineData("SL_Voice", "GetIsVoiceType() == 1 (run on Subject) {{VoiceTypeOrList: {0}}}")]
    [InlineData("SL_VoiceAliases", "GetIsVoiceType() == 1 (run on Subject) {{VoiceTypeOrList: {0}}}")]   // HiddenMembers doesn't know this member, LinkPlaces does
    public void A_conditions_records_go_by_the_record_too(string record, string text) => Check(record, "Conditions", string.Format(text, Key), string.Format(text, Other));

    [Fact]
    public void A_link_that_a_partial_form_leaves_to_a_master_is_read_by_that_masters_own_list()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var noGap = new WriteOptions { GapCheck = false, FixEffects = false };
        FormKey quest, kw;
        MiscItem spare;
        using (var g = new GameData(data))
        {
            var front = Plugin.New("SlOther.esm", PluginStyle.Full, "test", "made-up plugin in front");
            spare = front.MiscItems.AddNew("SL_Spare");
            PluginWriter.Write(front, data, g, noGap);
            var b = Plugin.New("SlBase.esm", PluginStyle.Full, "test", "made-up base");
            kw = b.Keywords.AddNew("SL_Key").FormKey;
            PluginWriter.Write(b, data, g, noGap);
        }
        using (var g = new GameData(data))
        {
            g.Open("SlBase.esm");
            var mid = Plugin.New("SlMid.esm", PluginStyle.Full, "test", "made-up master");
            var q = mid.Quests.AddNew("SL_Quest");
            q.Keywords = [kw.ToLink<IKeywordGetter>()];
            q.DialogConditions.Add(SpecLinksGame.Cond(new UnknownConditionData { Function = (Condition.Function)967, ParameterOne = (int)kw.ID, ParameterTwo = 1 }));   // SlBase.esm is its first master
            quest = q.FormKey;
            PluginWriter.Write(mid, data, g, noGap);
        }
        string[] masters = ["SlOther.esm", "SlBase.esm", "SlMid.esm"];
        using (var g = new GameData(data))
        {
            foreach (var x in masters) g.Open(x);
            var m = Plugin.New("SlTop.esm", PluginStyle.Full, "test", "made-up mod");
            m.FormLists.AddNew("SL_Uses").Items.SetTo([spare.ToLink<IStarfieldMajorRecordGetter>(), kw.ToLink<IStarfieldMajorRecordGetter>()]);
            m.Quests.Add(new Quest(quest, StarfieldRelease.Starfield) { Name = "New name", MajorRecordFlagsRaw = 0x4000 });
            PluginWriter.Write(m, data, g, new WriteOptions { GapCheck = false, FixEffects = false, MasterOrder = [.. masters.Select(x => ModKey.FromFileName(x))] });
        }
        Assert.Equal(masters, GameData.HeaderMasters(Path.Combine(data, "SlTop.esm")));   // here the same number is SL_Spare
        var order = LoadOrderSetup.Build(data, new LoadOrderSetup.PluginOrder([.. masters, "SlTop.esm"], [], "test", true), []);
        try
        {
            SpecFieldRow Of(string value) => SpecCheck.Run(new SpecCheckSettings(order.Plugins, "SlTop.esm", new Spec("spec",
                [new SpecRecord(quest.ToString(), null, [new SpecField("DialogConditions", [value], true, false, SpecIgnore.Nothing, false)])]))).Records[0].Fields[0];
            var text = Assert.Single(Of("x").Actual!);
            Assert.Contains($"SL_Key [{kw}]", text);
            Assert.DoesNotContain("SL_Spare", text);
            Assert.Equal(SpecStatus.Matching, Of(text).Status);
            Assert.Equal(SpecStatus.Different, Of(text.Replace($"SL_Key [{kw}]", $"SL_Spare [{spare.FormKey}]")).Status);
        }
        finally { foreach (var x in order.Plugins) x.Mod.Dispose(); }
    }

    [Fact]
    public void A_record_in_a_conditions_text_has_its_EditorID_or_not()
    {
        // find prints this one without it, because the parameter takes records of every type
        Check("SL_AnyType", "Conditions", "GetIsID([000800:SlBase.esm]) == 1 (run on Subject)", "GetIsID([000801:SlBase.esm]) == 1 (run on Subject)");
        Check("SL_AnyType", "Conditions", $"GetIsID({Key}) == 1 (run on Subject)", "GetIsID(SL_Other [000800:SlBase.esm]) == 1 (run on Subject)");
        Check("SL_Plain", "Conditions", "HasKeyword([000800:slbase.esm]) == 1 (run on Subject)", "HasKeyword([000800:SlOther.esm]) == 1 (run on Subject)");
        Assert.Contains("GetIsID(" + Key, Assert.Single(Run(false, false, "SL_AnyType", "Conditions", "x").Fields).Actual![0]);
    }

    [Fact]
    public void An_object_mods_property_has_the_parts_of_every_kind_of_property()
    {
        Check("SL_Mod", "Properties[0].Value", "30", "31");
        Check("SL_Mod", "Properties[0].FunctionType", "Add", "MultAndAdd");
        Assert.Equal(SpecStatus.SpecError, Run(false, false, "SL_Mod", "Properties[0].Valu", "30").Status);
    }

    [Theory]
    [InlineData("SL_Swapped", "GetDead() == 1 (run on Subject)", "{subject and target swapped}")]
    [InlineData("SL_OnAlias", "GetDead() == 1 (run on QuestAlias)", "{QuestAlias 3}")]
    [InlineData("SL_Linked", "GetDead() == 1 (run on LinkedReference)", "{linked by: " + Key + "}")]
    public void What_find_leaves_out_of_a_condition_is_never_passed_over(string record, string shown, string rest)
    {
        var f = Assert.Single(Run(false, true, record, "Conditions", shown).Fields);
        Assert.Equal(SpecStatus.Different, f.Status);
        Assert.Equal([$"{shown} {rest}"], f.Actual!);
        Assert.Contains("find leaves out what stands in { }", f.Note);
        Assert.Equal(SpecStatus.Matching, Run(false, true, record, "Conditions", $"{shown} {rest}").Status);
    }
}
