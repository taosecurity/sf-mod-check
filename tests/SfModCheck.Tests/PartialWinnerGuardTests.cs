// sf-mod-check 0.32.0: the partial-winner guard (next step "Partial-winner guard", user's request via Round 5,
// 2026-12-10). Starfield's update and DLC plugins (and some mods) override records as partial forms (record flag
// 0x4000): such a copy holds only the fields it changes, and the game keeps the earlier copy's value for every field it
// leaves out. 0.31.0's find --stages read only the winning copy, so a partial winner showed "stages: 0" (Round 5 C1,
// fixed in 0.31.1). This guard runs every find option that reads record fields against one made-up load order whose
// winning copies are partial forms, so a new option, or an old one, that reads only the partial copy fails here.
//
// PgBase.esm (full) holds full records; PgPartial.esm (light, master PgBase.esm) overrides each of them with a partial
// form (flag 0x4000) that holds only its EditorID (the quest also its script data, VMAD, as SFBGS050.esm and
// ShatteredSpace.esm do for vanilla companion quests). Every option must show PgBase.esm's values, not empty ones;
// the options meant to show the partial copy as the file stores it (--layout, --raw-diff) assert that instead, and say
// the copy is a partial form. Made-up plugins only; no game files are needed.
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

/// <summary>PgBase.esm (full): keyword PG_Keyword; misc item PG_Misc "Made-up base misc" (value 25, keyword PG_Keyword);
/// form list PG_List (one entry, PG_Misc); quest PG_Quest "Made-up base quest" (stages 10 and 20 with a log entry each,
/// objective 10, script data with a fragment for stage 10); interior cell PG_Cell with navmesh PG_Navm (3 vertices,
/// 1 triangle); navmesh info map PG_Navi (one entry for PG_Navm); misc item PG_Gem "Made-up base gem" (value 7).
/// PgPartial.esm (light) overrides PG_Misc, PG_List, PG_Quest, PG_Navm and PG_Navi with partial forms that hold only
/// their EditorID (PG_Quest also its script data with a second fragment, for stage 20; PG_Navm no geometry; PG_Navi no
/// entries), and PG_Gem with a partial form that holds not even its EditorID. The same for the 0.36.1 options: package
/// PG_Pack (a condition on stage 20 of PG_Quest), leveled item list PG_Drops (one entry, PG_Gem), and NPC PG_Guard,
/// which takes its name from PG_Boss "Made-up base boss".</summary>
public sealed class PartialGame : Sandbox
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    public readonly string Data, PluginsTxt, PartialPath;
    public readonly FormKey Misc, Keyword, List, Quest, Navm, Navi, Gem;

    public PartialGame()
    {
        Data = Sub("Data");
        var b = Plugin.New("PgBase.esm", PluginStyle.Full, "test", "made-up base");
        var kw = b.Keywords.AddNew("PG_Keyword");
        Keyword = kw.FormKey;
        var misc = b.MiscItems.AddNew("PG_Misc");
        misc.Name = "Made-up base misc";
        misc.Value = 25;
        misc.Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { kw.ToLink<IKeywordGetter>() };
        Misc = misc.FormKey;
        var list = b.FormLists.AddNew("PG_List");
        list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(misc.FormKey));
        List = list.FormKey;
        var quest = b.Quests.AddNew("PG_Quest");
        quest.Name = "Made-up base quest";
        foreach (var s in new[] { 10, 20 })
        {
            var st = new QuestStage { Index = (ushort)s };
            st.LogEntries.Add(new QuestLogEntry { Entry = $"Made-up base stage {s}." });
            quest.Stages.Add(st);
        }
        quest.Objectives.Add(new QuestObjective { Index = 10, DisplayText = "Made-up base objective." });
        quest.VirtualMachineAdapter = new QuestAdapter { Script = new ScriptEntry { Name = "PG:QF_Quest" } };
        quest.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = 10, StageIndex = 0, ScriptName = "PG:QF_Quest", FragmentName = "Fragment_Stage_0010_Item_00" });
        Quest = quest.FormKey;
        var cell = new Cell(b) { EditorID = "PG_Cell", Flags = Cell.Flag.IsInteriorCell };
        var navm = new NavigationMesh(b) { EditorID = "PG_Navm" };
        Navm = navm.FormKey;
        navm.NavmeshGeometry = new NavmeshGeometry
        {
            Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell.FormKey) },
            Vertices = new ExtendedList<NavmeshVertex>
            {
                new() { Point = new P3Float(0, 0, 0) }, new() { Point = new P3Float(1, 0, 0) }, new() { Point = new P3Float(0, 1, 0) },
            },
            Triangles = new ExtendedList<NavmeshTriangle> { new() { Vertices = new P3Int16(0, 1, 2), EdgeLink_0_1 = -1, EdgeLink_1_2 = -1, EdgeLink_2_0 = -1 } },
            GridSize = 1,
            GridArrays = new ExtendedList<NavmeshGridArray> { new() { GridCell = new ExtendedList<short> { 1, 0, 0 } } },
        };
        cell.NavigationMeshes.Add(navm);
        b.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { cell } } },
        });
        var navi = b.NavigationMeshInfoMaps.AddNew("PG_Navi");
        Navi = navi.FormKey;
        navi.NavMeshVersion = 17;
        navi.MapInfos.Add(new NavigationMapInfo { NavigationMesh = navm.ToLink<INavigationMeshGetter>(), Data = new byte[20], Unknown = NoTraversals() });
        var gem = b.MiscItems.AddNew("PG_Gem");
        gem.Name = "Made-up base gem";
        gem.Value = 7;
        Gem = gem.FormKey;
        var done = new GetStageDoneConditionData { SecondParameter = 20 };
        done.FirstParameter.Link.SetTo(Quest);
        var pack = b.Packages.AddNew("PG_Pack");
        pack.Conditions.Add(new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1, Data = done });
        var drops = b.LeveledItems.AddNew("PG_Drops");
        var drop = new LeveledItemEntry { Level = 1, Count = 1 };
        drop.Reference.SetTo(Gem);
        drops.Entries = [drop];
        var boss = b.Npcs.AddNew("PG_Boss");
        boss.Name = "Made-up base boss";
        var guard = b.Npcs.AddNew("PG_Guard");
        guard.UseTemplateActors = Npc.TemplateActorType.BaseData;
        guard.DefaultTemplate.SetTo(boss);
        using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);

        using (var g = new GameData(Data))
        {
            var bm = g.Open("PgBase.esm");
            var p = Plugin.New("PgPartial.esm", PluginStyle.Light, "test", "made-up partial update");
            const int Partial = SfModCheck.Conflict.FieldCompare.PartialFormFlag;
            // only the EditorID (Mutagen writes a misc item's DATA as zeros, which a partial form reads as "keep")
            p.MiscItems.Add(new MiscItem(Misc, StarfieldRelease.Starfield) { EditorID = "PG_Misc", MajorRecordFlagsRaw = Partial });
            p.FormLists.Add(new FormList(List, StarfieldRelease.Starfield) { EditorID = "PG_List", MajorRecordFlagsRaw = Partial });
            p.MiscItems.Add(new MiscItem(Gem, StarfieldRelease.Starfield) { MajorRecordFlagsRaw = Partial });   // not even an EditorID
            var q = p.Quests.GetOrAddAsOverride(bm.Quests.First(x => x.EditorID == "PG_Quest"));
            q.Name = null;
            q.DialogTopics.Clear(); q.Scenes.Clear();
            q.Stages.Clear();
            q.Objectives.Clear();
            q.VirtualMachineAdapter!.Fragments.Add(new QuestScriptFragment { Stage = 20, StageIndex = 0, ScriptName = "PG:QF_Quest", FragmentName = "Fragment_Stage_0020_Item_00" });
            q.MajorRecordFlagsRaw |= Partial;
            var cache = bm.ToImmutableLinkCache();
            var nm = (NavigationMesh)cache.ResolveAllContexts<INavigationMesh, INavigationMeshGetter>(Navm).First().GetOrAddAsOverride(p);
            nm.NavmeshGeometry = null;
            nm.MajorRecordFlagsRaw |= Partial;
            p.NavigationMeshInfoMaps.Add(new NavigationMeshInfoMap(Navi, StarfieldRelease.Starfield) { EditorID = "PG_Navi", MajorRecordFlagsRaw = Partial });
            var pk = p.Packages.GetOrAddAsOverride(bm.Packages.First());
            pk.Conditions.Clear();
            pk.MajorRecordFlagsRaw |= Partial;
            var dr = p.LeveledItems.GetOrAddAsOverride(bm.LeveledItems.First());
            dr.Entries!.Clear();
            dr.MajorRecordFlagsRaw |= Partial;
            var gu = p.Npcs.GetOrAddAsOverride(bm.Npcs.First(x => x.EditorID == "PG_Guard"));
            gu.UseTemplateActors = 0;
            gu.DefaultTemplate.Clear();
            gu.MajorRecordFlagsRaw |= Partial;
            PluginWriter.Write(p, Data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("PgBase.esm")] });
        }
        PartialPath = Path.Combine(Data, "PgPartial.esm");
        PluginsTxt = Path.Combine(Dir, "Plugins.txt");
        File.WriteAllLines(PluginsTxt, ["*PgBase.esm", "*PgPartial.esm"]);
    }

    /// <summary>NVMI bytes after the head and the lists (Mutagen's Unknown): no traversals, no island data, the pathing
    /// cell CRC, world 0 and cell grid, the unknown byte, no values (as FindNavmeshTests' interior entry).</summary>
    static byte[] NoTraversals()
    {
        var l = new List<byte>();
        void U32(uint v) { var t = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(t, v); l.AddRange(t); }
        U32(0); l.Add(0); U32(0xA5E9A03C); U32(0); U32(0); l.Add(5); U32(0);
        return l.ToArray();
    }

    public (int Code, string Stdout, string Stderr) Find(params string[] args) =>
        ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--data", Data, "--plugins", PluginsTxt]).ToArray());

    public (int Code, string Stdout, string Stderr) FindPlugin(params string[] args) =>
        ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--plugin", PartialPath, "--data", Data]).ToArray());
}

public class PartialWinnerGuardTests(PartialGame game) : IClassFixture<PartialGame>
{
    static string Norm(string s) => s.Replace("\r", "");

    /// <summary>Every find option (from find's usage text) and the guard case that covers it, or why it reads no
    /// record fields. A new find option fails Every_find_option_is_covered until it gets a line here.</summary>
    public static readonly Dictionary<string, string> Coverage = new()
    {
        // options that read record fields: each has a case in Every_field_reading_option_shows_the_base_copys_values
        ["--full"] = "full", ["--versions"] = "versions", ["--refs"] = "refs", ["--layout"] = "layout",
        ["--raw-diff"] = "raw-diff", ["--navmesh"] = "navmesh", ["--stages"] = "stages", ["--where"] = "where",
        ["--editorid-match"] = "editorid-match", ["--fields"] = "fields", ["--tsv"] = "tsv", ["--json"] = "json",
        ["--plugin"] = "plugin", ["--from"] = "from", ["--stage-effects"] = "stage-effects", ["--stage-checks"] = "stage-checks",
        ["--odds"] = "odds", ["--template-chain"] = "template-chain", ["--npc-names"] = "npc-names",
        ["--compare"] = "compare", ["--field"] = "field", ["--template"] = "template", ["--real-only"] = "real-only",
        // options that read no record fields (they pick the load order, the records or the output's form)
        ["--type"] = "-", ["--plugins"] = "-", ["--mo2"] = "-", ["--profile"] = "-", ["--data"] = "-", ["--extra-data"] = "-",
        ["--masters-dir"] = "-", ["--max"] = "-", ["--quiet"] = "-", ["--verbose"] = "-", ["--log"] = "-",
    };

    [Fact]
    public void Every_find_option_is_covered()
    {
        var used = Regex.Matches(SfModCheck.FindCommand.Usage, @"--[a-z][a-z0-9-]*").Select(m => m.Value).ToHashSet();
        var missing = used.Where(o => !Coverage.ContainsKey(o)).Order().ToList();
        Assert.True(missing.Count == 0, "find options with no partial-winner guard case: " + string.Join(", ", missing));
        foreach (var (opt, c) in Coverage.Where(c => c.Value != "-"))
            Assert.Contains(new object[] { c }, Cases(), new ArrayComparer());
    }

    sealed class ArrayComparer : IEqualityComparer<object[]>
    {
        public bool Equals(object[]? a, object[]? b) => a != null && b != null && a.SequenceEqual(b);
        public int GetHashCode(object[] o) => 0;
    }

    // The bugs the guard found (0.32.0), each with its own test that fails on 0.31.1's code.

    /// <summary>Bug 1: find's heading, fields block and JSON read only the winning copy, so a partial winner showed no
    /// name, "(no EditorID)" when it holds none, and none of the fields it leaves out.</summary>
    [Fact]
    public void Heading_and_fields_of_a_partial_winner_come_from_the_earlier_copy()
    {
        var (code, o, e) = game.Find(game.Gem.ToString());
        Assert.True(code == 0, o + e);
        var t = Norm(o);
        Assert.Contains($"PG_Gem [{game.Gem}] MISC \"Made-up base gem\"\n", t);
        Assert.Contains("  fields:\n", t);
        Assert.Contains("    Value: 7\n", t);
        (code, o, e) = game.Find(game.Gem.ToString(), "--json");
        Assert.True(code == 0, o + e);
        var m = JsonDocument.Parse(o).RootElement.GetProperty("matches")[0];
        Assert.Equal("PG_Gem", m.GetProperty("editorId").GetString());
        Assert.Equal("Made-up base gem", m.GetProperty("name").GetString());
        Assert.Equal("7", m.GetProperty("fields").GetProperty("Value").GetString());
    }

    /// <summary>Bug 2: find --full built its tree from the winning copy only, so a partial winner's tree had none of
    /// the fields it leaves out.</summary>
    [Fact]
    public void Full_tree_of_a_partial_winner_comes_from_the_earlier_copy()
    {
        var (code, o, e) = game.Find("PG_Gem", "--full");
        Assert.True(code == 0, o + e);
        var t = Norm(o);
        Assert.Contains("  tree:\n", t);
        Assert.Contains("\n    Value: 7\n", t);
    }

    /// <summary>Bug 3: find --navmesh read the winning copy only, so a partial navmesh with no NVNM (or a partial
    /// navmesh info map with no NVMI entries) said "the record has no NVNM subrecord" (or "0 entries").</summary>
    [Fact]
    public void Navmesh_of_a_partial_winner_with_no_data_reads_the_earlier_copy()
    {
        var (code, o, e) = game.Find(game.Navm.ToString(), "--navmesh");
        Assert.True(code == 0, o + e);
        var t = Norm(o);
        Assert.DoesNotContain("has no NVNM subrecord", t);
        Assert.Contains("    vertices 3, triangles 1,", t);
        Assert.Contains("    note: the winning copy in PgPartial.esm is a partial form with no NVNM, so the game keeps this earlier copy's\n", t);
        (code, o, e) = game.Find("PG_Navi", "--navmesh", "--json");
        Assert.True(code == 0, o + e);
        var nv = JsonDocument.Parse(o).RootElement.GetProperty("matches")[0].GetProperty("navmesh");
        Assert.Equal("PgBase.esm", nv.GetProperty("plugin").GetString());
        Assert.Equal("PgPartial.esm", nv.GetProperty("partialWinner").GetString());
        Assert.Equal(1, nv.GetProperty("entryCount").GetInt32());
    }

    public static IEnumerable<object[]> Cases() =>
        new[] { "fields-block", "full", "versions", "refs", "layout", "raw-diff", "navmesh", "stages", "where", "editorid-match", "fields", "tsv", "json", "plugin",
                "from", "stage-effects", "stage-checks", "odds", "template-chain", "npc-names", "compare", "field", "template", "real-only" }
            .Select(c => new object[] { c });

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_field_reading_option_shows_the_base_copys_values(string option)
    {
        var misc = $"[{game.Misc}]";
        switch (option)
        {
            case "fields-block":
            {
                // find with no option: the heading's name and the fields block
                var (code, o, e) = game.Find("PG_Misc");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains($"PG_Misc {misc} MISC \"Made-up base misc\"\n", t);
                Assert.Contains("  winner: PgPartial.esm\n", t);
                Assert.Contains("    Value: 25\n", t);
                Assert.Contains($"    Keywords: (1 entry)\n      - PG_Keyword [{game.Keyword}]\n", t);
                Assert.Contains("  partial form: the winning copy in PgPartial.esm is a partial form (flag 0x4000) that holds only the fields it changes; " +
                                "the game keeps the earlier copy's value for the rest, so find shows those from PgBase.esm\n", t);
                break;
            }
            case "json":
            {
                var (code, o, e) = game.Find("PG_Misc", "--json");
                Assert.True(code == 0, o + e);
                var m = JsonDocument.Parse(o).RootElement.GetProperty("matches")[0];
                Assert.Equal("PgPartial.esm", m.GetProperty("winner").GetString());
                Assert.Equal("Made-up base misc", m.GetProperty("name").GetString());
                Assert.Equal("PG_Misc", m.GetProperty("editorId").GetString());
                Assert.Equal("25", m.GetProperty("fields").GetProperty("Value").GetString());
                Assert.Equal($"PG_Keyword [{game.Keyword}]", m.GetProperty("entries").GetProperty("Keywords")[0].GetString());
                Assert.True(m.GetProperty("winnerPartial").GetBoolean());
                Assert.Equal("PgBase.esm", Assert.Single(m.GetProperty("fieldsFrom").EnumerateArray()).GetString());
                break;
            }
            case "plugin":
            {
                // the partial plugin looked at on its own (--plugin loads its master too): still the base values
                var (code, o, e) = game.FindPlugin("PG_Misc");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains($"PG_Misc {misc} MISC \"Made-up base misc\"\n", t);
                Assert.Contains("    Value: 25\n", t);
                // the --plugin listing (no record) prints each record through the same fields block
                (code, o, e) = game.FindPlugin("--type", "MISC");
                Assert.True(code == 0, o + e);
                t = Norm(o);
                Assert.Contains($"PG_Misc {misc} MISC \"Made-up base misc\"\n", t);
                Assert.Contains("    Value: 25\n", t);
                break;
            }
            case "from":
            {
                var list = Path.Combine(game.Dir, "records.txt");
                File.WriteAllLines(list, ["PG_Misc", game.Gem.ToString()]);
                var (code, o, e) = game.Find("--from", list);
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains($"PG_Misc {misc} MISC \"Made-up base misc\"\n", t);
                Assert.Contains("    Value: 25\n", t);
                Assert.Contains("    Value: 7\n", t);
                (code, o, e) = game.Find("--from", list, "--full", "--json");
                Assert.True(code == 0, o + e);
                var m = JsonDocument.Parse(o).RootElement.GetProperty("matches")[0];
                Assert.Equal("PgBase.esm", Assert.Single(m.GetProperty("fieldsFrom").EnumerateArray()).GetString());
                Assert.Contains("\"25\"", m.GetProperty("tree").GetRawText());
                break;
            }
            case "stage-effects":
            {
                // the base copy's stage 10 and the partial copy's own fragment for stage 20
                var (code, o, e) = game.Find("PG_Quest", "--stage-effects", "10-20");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains("PG:QF_Quest.Fragment_Stage_0010_Item_00", t);
                Assert.Contains("PG:QF_Quest.Fragment_Stage_0020_Item_00", t);
                Assert.DoesNotContain("the quest has no stage", t);
                break;
            }
            case "stage-checks":
            {
                var (code, o, e) = game.Find("PG_Quest", "--stage-checks", "20");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains("PG_Pack [", t);
                Assert.DoesNotContain("the quest has no stage", t);
                break;
            }
            case "odds":
            {
                // how the game merges a partial leveled list isn't known, so the base copy counts and the report says so
                var (code, o, e) = game.Find("PG_Drops", "--odds", "1");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains($"1. 100%  [{game.Gem}]", t);   // a link to a partial winner that holds no EditorID prints without one, everywhere in find
                Assert.Contains("in PgPartial.esm is a partial form; its changes aren't counted", t);
                break;
            }
            case "template-chain":
            {
                var (code, o, e) = game.Find("PG_Guard", "--template-chain");
                Assert.True(code == 0, o + e);
                Assert.Contains("Made-up base boss", o);
                break;
            }
            case "npc-names":
            {
                var (code, o, e) = game.FindPlugin("--npc-names");
                Assert.True(code == 0, o + e);
                Assert.Contains("PG_Guard", o);
                Assert.Contains("Made-up base boss", o);
                break;
            }
            case "compare":
            {
                // both winners are partial forms: the values are the base copies'
                var (code, o, e) = game.Find("PG_Misc", "--compare", game.Gem.ToString());
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains("      Value: 25 -> 7\n", t);
                Assert.Contains("      Name: \"Made-up base misc\" -> \"Made-up base gem\"\n", t);
                Assert.Contains($"    second: MISC PG_Gem [{game.Gem}] (from PgPartial.esm)\n", t);
                break;
            }
            case "field":
            {
                // lists of partial winners that leave them out: the base copies' entries, and a note says where they come from
                var (code, o, e) = game.Find("PG_Misc", "--compare", game.Gem.ToString(), "--field", "Keywords");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains($"      entry 1: KYWD PG_Keyword [{game.Keyword}]\n", t);
                Assert.Contains("the first list: the copy in PgPartial.esm is a partial form without Keywords, so the list comes from PgBase.esm", t);
                (code, o, e) = game.Find("PG_List", "--compare", "PG_Drops");
                Assert.True(code == 0, o + e);
                t = Norm(o);
                Assert.Contains($"      entry 1: MISC PG_Misc [{game.Misc}] \"Made-up base misc\"\n", t);
                Assert.Contains($"      entry 1: MISC PG_Gem [{game.Gem}] \"Made-up base gem\", Level ", t);
                break;
            }
            case "template":
            {
                // meant to compare the winning copies as the files store them, and a note says they are partial forms
                var (code, o, e) = game.Find("PG_Misc", "--layout", "--template", game.Gem.ToString());
                Assert.True(code == 0, o + e);
                Assert.Contains("    note: the record's copy here is a partial form, which holds only the fields it changes\n", Norm(o));
                Assert.Contains("    note: the template's copy here is a partial form, which holds only the fields it changes\n", Norm(o));
                break;
            }
            case "real-only":
            {
                var (code, o, e) = game.Find("PG_Misc", "--versions", "--real-only");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains("partial form", t);
                Assert.DoesNotContain("25 ->", t);
                Assert.DoesNotContain("Keywords", t[t.IndexOf("PgPartial.esm (", StringComparison.Ordinal)..]);
                break;
            }
            case "full":
            {
                var (code, o, e) = game.Find("PG_Misc", "--full");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains($"PG_Misc {misc} MISC \"Made-up base misc\"\n", t);
                Assert.Contains("\n    Value: 25\n", t);
                Assert.Contains($"PG_Keyword [{game.Keyword}]", t);
                (code, o, e) = game.Find("PG_Misc", "--full", "--json");
                Assert.True(code == 0, o + e);
                Assert.Contains("\"25\"", JsonDocument.Parse(o).RootElement.GetProperty("matches")[0].GetProperty("tree").GetRawText());
                break;
            }
            case "versions":
            {
                // the partial copy is marked as one, and its left-out fields are not changes
                var (code, o, e) = game.Find("PG_Misc", "--versions");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains("partial form", t);
                Assert.DoesNotContain("Made-up base misc\" ->", t);
                Assert.DoesNotContain("25 ->", t);
                Assert.DoesNotContain("Keywords", t[t.IndexOf("PgPartial.esm (", StringComparison.Ordinal)..]);
                (code, o, e) = game.Find("PG_Misc", "--versions", "--json");
                Assert.True(code == 0, o + e);
                var vs = JsonDocument.Parse(o).RootElement.GetProperty("matches")[0].GetProperty("versions");
                var last = vs[vs.GetArrayLength() - 1];
                Assert.True(last.GetProperty("partial").GetBoolean());
                Assert.Equal(0, last.GetProperty("changes").GetArrayLength());
                break;
            }
            case "refs":
            {
                // PG_List's partial winner holds no entries, so the base copy's entry (PG_Misc) still counts
                var (code, o, e) = game.Find("PG_Misc", "--refs");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains($"PG_Misc {misc} MISC \"Made-up base misc\"\n", t);
                Assert.Contains("  referenced by: 1 record (winning copies)", t);
                Assert.Contains($"    PG_List [{game.List}]", t);
                break;
            }
            case "stages":
            {
                var (code, o, e) = game.Find("PG_Quest", "--stages");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains($"PG_Quest [{game.Quest}] QUST \"Made-up base quest\"\n", t);
                Assert.Contains("  stages: 2 (from PgBase.esm: the winning copy in PgPartial.esm is a partial form that holds no stages; ", t);
                Assert.Contains("    stage 10\n      log entry 0: \"Made-up base stage 10.\"\n", t);
                Assert.Contains("  objectives: 1 (from PgBase.esm: the winning copy holds no objectives)\n", t);
                Assert.Contains("PG:QF_Quest.Fragment_Stage_0020_Item_00", t);   // the partial copy's own script data
                break;
            }
            case "where":
            {
                var (code, o, e) = game.Find("--type", "MISC", "--where", "Value = 25", "--where", "Keywords has PG_Keyword");
                Assert.True(code == 0, o + e);
                Assert.Contains($"PG_Misc {misc} \"Made-up base misc\" (MISC, winner PgPartial.esm)", o);
                break;
            }
            case "editorid-match":
            {
                var (code, o, e) = game.Find("--editorid-match", "^PG_Misc$");
                Assert.True(code == 0, o + e);
                Assert.Contains($"PG_Misc {misc} \"Made-up base misc\" (MISC, winner PgPartial.esm)", o);
                break;
            }
            case "fields":
            {
                var (code, o, e) = game.Find("--type", "MISC", "--fields", "Name,Value,Keywords");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains("  Name: \"Made-up base misc\"\n", t);
                Assert.Contains("  Value: 25\n", t);
                Assert.Contains($"PG_Keyword [{game.Keyword}]", t);
                (code, o, e) = game.Find("--type", "MISC", "--fields", "Name,Value,Keywords", "--json");
                Assert.True(code == 0, o + e);
                var v = JsonDocument.Parse(o).RootElement.GetProperty("matches")[0].GetProperty("values");
                Assert.Equal("25", v.GetProperty("Value").GetString());
                Assert.Equal($"PG_Keyword [{game.Keyword}]", v.GetProperty("Keywords")[0].GetString());
                break;
            }
            case "tsv":
            {
                var (code, o, e) = game.Find("--type", "MISC", "--fields", "Value,Keywords", "--tsv");
                Assert.True(code == 0, o + e);
                var row = Norm(o).Split('\n').Single(l => l.StartsWith(game.Misc.ToString(), StringComparison.Ordinal));
                Assert.Equal([game.Misc.ToString(), "PG_Misc", "Made-up base misc", "MISC", "PgPartial.esm", "25", $"PG_Keyword [{game.Keyword}]"], row.Split('\t'));
                break;
            }
            case "navmesh":
            {
                // the partial navmesh holds no geometry, so the base copy's NVNM is read, and the line says so
                var (code, o, e) = game.Find(game.Navm.ToString(), "--navmesh");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Matches(@"  navmesh \(PgBase\.esm, NVNM \d+ bytes\): version 17", t);
                Assert.Contains("    vertices 3, triangles 1,", t);
                Assert.Contains("the winning copy in PgPartial.esm is a partial form with no NVNM", t);
                (code, o, e) = game.Find("PG_Navi", "--navmesh");
                Assert.True(code == 0, o + e);
                t = Norm(o);
                Assert.Contains("  navmesh info map (PgBase.esm): version 17, 1 entry (NVMI)", t);
                Assert.Contains("the winning copy in PgPartial.esm is a partial form with no NVMI entries", t);
                (code, o, e) = game.Find(game.Navm.ToString(), "--navmesh", "--json");
                Assert.True(code == 0, o + e);
                var nv = JsonDocument.Parse(o).RootElement.GetProperty("matches")[0].GetProperty("navmesh");
                Assert.Equal("PgBase.esm", nv.GetProperty("plugin").GetString());
                Assert.Equal(3, nv.GetProperty("counts").GetProperty("vertices").GetInt32());
                break;
            }
            case "layout":
            {
                // meant to show the winning copy as the file stores it: the partial copy's own subrecords, and a note
                var (code, o, e) = game.Find("PG_Misc", "--layout");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains("PgPartial.esm", t);
                Assert.Contains(" EDID ", t);
                Assert.DoesNotContain(" FULL ", t);
                Assert.DoesNotContain(" KWDA ", t);
                Assert.Contains("is a partial form (flag 0x4000)", t);
                break;
            }
            case "raw-diff":
            {
                // meant to compare the copy byte for byte with the one it overrides: the partial copy as it is, and a note
                var (code, o, e) = game.Find("PG_Misc", "--raw-diff");
                Assert.True(code == 0, o + e);
                var t = Norm(o);
                Assert.Contains("PgPartial.esm", t);
                Assert.Contains("FULL", t);
                Assert.Contains("is a partial form (flag 0x4000)", t);
                break;
            }
            default: throw new ArgumentException(option);
        }
    }
}
