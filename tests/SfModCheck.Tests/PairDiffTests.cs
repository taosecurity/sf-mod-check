// sf-mod-check find --compare, find --layout --template and find --versions --real-only (M15) on made-up plugins.
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class PairDiffTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>PairBase.esm holds four keywords and what the test adds; PairMod.esm, when asked for, overrides it.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data;
        public readonly List<FormKey> Kw = [];
        LoadOrderSetup? lo;
        readonly List<string> names = ["PairBase.esm"];

        public Game(Action<Game, StarfieldMod> fill)
        {
            Data = Sub("Data");
            var b = Plugin.New("PairBase.esm", PluginStyle.Full, "test", "made-up base");
            foreach (var n in new[] { "PB_Red", "PB_Green", "PB_Blue", "PB_Gray" }) Kw.Add(b.Keywords.AddNew(n).FormKey);
            fill(this, b);
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        public void Mod(string name, Action<StarfieldMod, IStarfieldModGetter> fill)
        {
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            fill(mod, g.Open("PairBase.esm"));
            PluginWriter.Write(mod, Data, g, NoGap);
            names.Add(name);
        }

        public LoadOrderSetup Load()
        {
            if (lo != null) return lo;
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, names.Select(n => "*" + n));
            return lo = LoadOrderSetup.Build(Data, txt);
        }

        public PairSide Side(string editorId)
        {
            var m = Assert.Single(FindCommand.ByEditorId(editorId, null, Load().Plugins, []));
            return new(m.Key, m.Copies);
        }

        public (int Code, string Stdout, string Stderr) Find(params string[] args)
        {
            Load();   // writes Plugins.txt
            return ExeTests.RunSplit([.. new[] { "find" }, .. args, "--data", Data, "--plugins", Path.Combine(Dir, "Plugins.txt")]);
        }

        public PairResult Pair(string first, string second) =>
            PairDiff.Compare(new(Side(first), Side(second), l => $"[{l.FormKey}]"));

        public List<RealVersion> Real(string editorId)
        {
            var s = Side(editorId);
            return RealChanges.Apply(RecordVersions.Compare(s.Key, s.Copies, Load().Plugins, out _), s.Copies);
        }

        public ExtendedList<IFormLinkGetter<IKeywordGetter>> Keywords(params int[] which) => new(which.Select(i => Kw[i].ToLink<IKeywordGetter>()));

        public override void Dispose()
        {
            foreach (var p in lo?.Plugins ?? []) p.Mod.Dispose();
            base.Dispose();
        }
    }

    static List<PairChange> All(PairResult r) => r.Differ.SelectMany(d => d.Changes).ToList();
    static string Text(PairResult r, int max = 0) => string.Join("\n", PairDiff.Lines(r, max));

    static ConditionFloat StageOf(FormKey quest, ushort stage, float value = 1)
    {
        var d = new GetStageDoneConditionData { SecondParameter = stage };
        d.FirstParameter.Link.SetTo(quest);
        return new ConditionFloat { Data = d, ComparisonValue = value };
    }

    static ConditionFloat Alias(int alias, float value = 1) => new() { Data = new GetIsAliasRefConditionData { FirstParameter = alias }, ComparisonValue = value };

    static ScriptEntry Script(string name, params ScriptProperty[] ps) => new() { Name = name, Properties = [.. ps] };
    static ScriptIntProperty Int(string name, int v) => new() { Name = name, Data = v };
    static ScriptObjectProperty Obj(string name, FormKey k) => new() { Name = name, Object = k.ToLink<IStarfieldMajorRecordGetter>(), Alias = -1 };

    // ---- compare ----

    [Fact]
    public void Two_records_with_the_same_values_are_the_same_apart_from_the_EditorID()
    {
        using var game = new Game((_, m) =>
        {
            foreach (var n in new[] { "PB_One", "PB_Two" }) { var x = m.MiscItems.AddNew(n); x.Name = "Widget"; x.Value = 5; }
        });
        var r = game.Pair("PB_One", "PB_Two");
        Assert.True(r.Equal, Text(r));
        Assert.True(r.Same >= 2 && r.Empty > 0);
        Assert.StartsWith("THE SAME: no field differs apart from the EditorID", PairDiff.Summary(r));
    }

    [Fact]
    public void Each_field_that_differs_is_named_with_both_values()
    {
        using var game = new Game((_, m) =>
        {
            var a = m.MiscItems.AddNew("PB_One"); a.Name = "Widget"; a.Value = 5;
            var b = m.MiscItems.AddNew("PB_Two"); b.Name = "Gadget"; b.Value = 7;
        });
        var r = game.Pair("PB_One", "PB_Two");
        Assert.Equal(["Name", "Value"], r.Differ.Select(d => d.Field).Order());
        Assert.Contains("    Value: 5 -> 7", Text(r));
        Assert.Contains("    Name: \"Widget\" -> \"Gadget\"", Text(r));
        Assert.StartsWith("DIFFERENT: 2 fields differ", PairDiff.Summary(r));
    }

    [Fact]
    public void Rounded_text_never_hides_a_difference_and_leftovers_near_zero_are_none()
    {
        // real data: a combat style's percents 0.25 and 0.2549 both print as 25%, a rotation holds -7.7E-15 for 0, and
        // one model path is written with other slashes and letter case
        using var game = new Game((_, m) =>
        {
            foreach (var (n, p) in new[] { ("PB_One", 0.25), ("PB_Two", 0.2549) }) m.CombatStyles.AddNew(n).OffensiveMult = new Percent(p);
            foreach (var (n, path, z) in new[] { ("PB_M1", @"Items\Slate.nif", 0f), ("PB_M2", "items/slate.nif", -7.7E-15f), ("PB_M3", "items/slate.nif", 1f) })
            {
                var x = m.MiscItems.AddNew(n);
                x.Model = new Model { File = path };
                x.ObjectBounds = new ObjectBounds { First = new P3Float(0, 0, z) };
            }
        });
        // a sound's ID is told apart too
        using var sounds = new Game((_, m) =>
        {
            foreach (var (n, id) in new[] { ("PB_S1", "6df345b9-e59b-52ad-e3d8-5407cd354e88"), ("PB_S2", "3ec44bd8-eba4-52f4-edb1-451b0ae1a297") })
                m.Impacts.AddNew(n).ImpactSoundDefault = new SoundReference { Start = Guid.Parse(id) };
        });
        Assert.Equal("ImpactSoundDefault.Start", Assert.Single(All(sounds.Pair("PB_S1", "PB_S2"))).Path);
        Assert.True(game.Pair("PB_M1", "PB_M2").Equal, Text(game.Pair("PB_M1", "PB_M2")));
        Assert.Equal("ObjectBounds.First", Assert.Single(All(game.Pair("PB_M1", "PB_M3"))).Path);
        var c = Assert.Single(All(game.Pair("PB_One", "PB_Two")));
        Assert.Equal("OffensiveMult", c.Path);
        Assert.NotEqual(c.First, c.Second);
    }

    [Fact]
    public void Records_of_two_types_are_not_compared()
    {
        using var game = new Game((_, m) => m.MiscItems.AddNew("PB_One"));
        var r = game.Pair("PB_One", "PB_Red");
        Assert.True(r.TypesDiffer);
        Assert.False(r.Complete);
        Assert.Equal("NOT COMPARED: the first record is MISC and the second is KYWD", PairDiff.Summary(r));
    }

    [Fact]
    public void A_link_to_itself_is_the_same_on_both_sides_and_a_copy_that_still_points_at_the_original_is_not()
    {
        using var game = new Game((_, m) =>
        {
            var one = m.Quests.AddNew("PB_One");
            var good = m.Quests.AddNew("PB_Good");
            var bad = m.Quests.AddNew("PB_Bad");
            one.DialogConditions.Add(StageOf(one.FormKey, 10));
            good.DialogConditions.Add(StageOf(good.FormKey, 10));
            bad.DialogConditions.Add(StageOf(one.FormKey, 10));
        });
        Assert.True(game.Pair("PB_One", "PB_Good").Equal, Text(game.Pair("PB_One", "PB_Good")));
        var c = Assert.Single(All(game.Pair("PB_One", "PB_Bad")));
        Assert.Contains("this record", c.First);
        Assert.DoesNotContain("this record", c.Second);
        Assert.Contains(":PairBase.esm", c.Second);
    }

    [Fact]
    public void A_copied_quest_with_a_new_script_gives_the_property_counts()
    {
        // the case the module was asked for: a quest copied under a new FormID with a new script (13 the same, 3 added)
        using var game = new Game((g, m) =>
        {
            Quest Make(string name, string script, bool more)
            {
                var q = m.Quests.AddNew(name);
                var ps = Enumerable.Range(0, 12).Select(i => (ScriptProperty)Int($"P{i:00}", i)).Append(Obj("Me", q.FormKey)).ToList();
                if (more) { ps.Reverse(); ps.InsertRange(0, [Int("New1", 1), Int("New2", 2), Obj("New3", g.Kw[0])]); }
                q.VirtualMachineAdapter = new QuestAdapter { Scripts = [Script(script, [.. ps])] };
                return q;
            }
            Make("PB_One", "PB:Recovery", false);
            Make("PB_Two", "PB:RecoveryPatch", true);
        });
        var r = game.Pair("PB_One", "PB_Two");
        var s = Assert.Single(r.Scripts);
        Assert.Equal(("PB:Recovery", "PB:RecoveryPatch", 13, 0, 0, 3), (s.First, s.Second, s.Same, s.Differ.Count, s.OnlyFirst.Count, s.OnlySecond.Count));
        Assert.Contains("  script PB:Recovery and PB:RecoveryPatch: 13 properties the same, 0 different, 0 only in the first, 3 only in the second", Text(r));
        Assert.Contains(".Properties[New3]: only in the second: ", Text(r));
        Assert.Contains("VirtualMachineAdapter.Scripts[PB:Recovery / PB:RecoveryPatch].Properties", r.OrderOnly);
    }

    [Fact]
    public void Scripts_and_properties_match_by_name_and_a_changed_or_missing_one_is_named()
    {
        using var game = new Game((_, m) =>
        {
            m.MiscItems.AddNew("PB_One").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [Script("A", Int("x", 1), Int("y", 2)), Script("B", Int("z", 3))] };
            m.MiscItems.AddNew("PB_Two").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [Script("B", Int("z", 3)), Script("A", Int("x", 9))] };
            m.MiscItems.AddNew("PB_None");
        });
        var r = game.Pair("PB_One", "PB_Two");
        var a = Assert.Single(r.Scripts, s => s.First == "A");
        Assert.Equal((0, "x", "y"), (a.Same, Assert.Single(a.Differ), Assert.Single(a.OnlyFirst)));
        Assert.Equal(1, Assert.Single(r.Scripts, s => s.First == "B").Same);
        Assert.Contains("VirtualMachineAdapter.Scripts", r.OrderOnly);
        Assert.Contains("Scripts[A].Properties[x].Data: 1 -> 9", Text(r));

        r = game.Pair("PB_One", "PB_None");   // no scripts at all on one side
        Assert.Equal(["A", "B"], r.Scripts.Select(s => s.First));
        Assert.All(r.Scripts, s => Assert.Null(s.Second));
        Assert.Equal("VirtualMachineAdapter", Assert.Single(r.Differ).Field);
    }

    [Fact]
    public void A_property_of_another_type_says_so_and_letter_case_alone_does_not_split_a_property()
    {
        using var game = new Game((_, m) =>
        {
            m.MiscItems.AddNew("PB_One").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [Script("A", Int("Wait", 5), Int("PlayerRef", 1)), Script("B", Int("z", 3))] };
            m.MiscItems.AddNew("PB_Two").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [Script("a", new ScriptFloatProperty { Name = "Wait", Data = 5 }, Int("playerRef", 1)), Script("b", Int("z", 3))] };
        });
        var r = game.Pair("PB_One", "PB_Two");
        Assert.Contains("(ScriptIntProperty -> ScriptFloatProperty)", Text(r));
        Assert.Equal(["Wait", "PlayerRef"], r.Scripts.Single(s => s.First == "A").Differ);
        Assert.All(r.Scripts, s => Assert.Empty(s.OnlyFirst.Concat(s.OnlySecond)));
        Assert.Equal(1, r.Scripts.Single(s => s.First == "B").Same);
        Assert.Contains("Properties[PlayerRef].Name: \"PlayerRef\" -> \"playerRef\"", Text(r));
    }

    [Fact]
    public void Struct_members_are_part_of_their_property_and_never_a_script()
    {
        ScriptStructListProperty List(params (int A, int B)[] v) => new()
        {
            Name = "Rows",
            Structs = [.. v.Select((x, i) => new ScriptEntryStructs { Members = i % 2 == 0 ? [Int("a", x.A), Int("b", x.B)] : [Int("b", x.B), Int("a", x.A)] })],
        };
        using var game = new Game((_, m) =>
        {
            m.MiscItems.AddNew("PB_One").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [Script("A", List((1, 2), (3, 4)))] };
            m.MiscItems.AddNew("PB_Two").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [Script("A", List((1, 2), (3, 5)))] };
            m.MiscItems.AddNew("PB_Swap").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [Script("A", List((3, 4), (1, 2)))] };
        });
        var r = game.Pair("PB_One", "PB_Two");
        Assert.Equal("Rows", Assert.Single(Assert.Single(r.Scripts).Differ));
        Assert.Equal(("4", "5"), (Assert.Single(All(r)).First, All(r)[0].Second));
        // the array's own order counts
        Assert.Equal(PairDiff.OtherOrder, Assert.Single(All(game.Pair("PB_One", "PB_Swap"))).Kind);
    }

    [Fact]
    public void Order_counts_in_conditions_and_not_in_keywords()
    {
        using var game = new Game((g, m) =>
        {
            var a = m.Quests.AddNew("PB_One"); a.DialogConditions.AddRange([Alias(1), Alias(2), Alias(3)]);
            var b = m.Quests.AddNew("PB_Two"); b.DialogConditions.AddRange([Alias(3), Alias(1), Alias(2)]);
            // a list with one more entry whose others also moved: both are said
            var c = m.Quests.AddNew("PB_More"); c.DialogConditions.AddRange([Alias(3), Alias(1), Alias(2), Alias(4)]);
            m.MiscItems.AddNew("PB_M1").Keywords = g.Keywords(0, 1, 2);
            m.MiscItems.AddNew("PB_M2").Keywords = g.Keywords(2, 0, 1);
            m.MiscItems.AddNew("PB_M3").Keywords = g.Keywords(1, 2, 3);
        });
        var r = game.Pair("PB_One", "PB_Two");
        Assert.Equal(("DialogConditions", PairDiff.OtherOrder), (Assert.Single(All(r)).Path, All(r)[0].Kind));
        Assert.False(r.Equal);

        r = game.Pair("PB_One", "PB_More");
        Assert.Equal([PairDiff.Moved, PairDiff.OnlySecond], All(r).Select(c => c.Kind));

        r = game.Pair("PB_M1", "PB_M2");
        Assert.True(r.Equal, Text(r));
        Assert.Equal(["Keywords"], r.OrderOnly);
        Assert.Contains("in another order, which the game doesn't mind: Keywords", Text(r));

        r = game.Pair("PB_M1", "PB_M3");   // one keyword out, one in
        Assert.Equal([(PairDiff.OnlyFirst, $"[{game.Kw[0]}]", ""), (PairDiff.OnlySecond, "", $"[{game.Kw[3]}]")], All(r).Select(c => (c.Kind, c.First, c.Second)));
    }

    [Fact]
    public void An_entry_put_in_the_middle_of_a_list_is_one_difference_and_a_changed_one_shows_both()
    {
        using var game = new Game((_, m) =>
        {
            m.Quests.AddNew("PB_One").DialogConditions.AddRange([Alias(1), Alias(2), Alias(3)]);
            m.Quests.AddNew("PB_Two").DialogConditions.AddRange([Alias(1), Alias(7), Alias(2), Alias(3, 0)]);
        });
        var c = All(game.Pair("PB_One", "PB_Two"));
        Assert.Equal(2, c.Count);
        Assert.Contains(c, x => x.Kind == PairDiff.OnlySecond && x.Path == "DialogConditions[1]" && x.Second.Contains("(7)"));
        Assert.Contains(c, x => x.Kind == PairDiff.Differs && x.Path == "DialogConditions[2 -> 3]" && x.First.Contains("== 1") && x.Second.Contains("== 0"));
    }

    [Fact]
    public void Stages_match_by_their_number()
    {
        using var game = new Game((_, m) =>
        {
            m.Quests.AddNew("PB_One").Stages.AddRange([new QuestStage { Index = 10 }, new QuestStage { Index = 20 }]);
            m.Quests.AddNew("PB_Two").Stages.AddRange([new QuestStage { Index = 5 }, new QuestStage { Index = 10, Flags = QuestStage.Flag.RunOnStart }, new QuestStage { Index = 20 }]);
        });
        var c = All(game.Pair("PB_One", "PB_Two"));
        Assert.Equal(["Stages[Index 10].Flags", "Stages[Index 5]"], c.Select(x => x.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Long_bytes_that_differ_past_the_part_shown_are_still_different()
    {
        using var game = new Game((_, m) =>
        {
            foreach (var (n, last) in new[] { ("PB_One", (byte)1), ("PB_Two", (byte)2) })
            {
                var data = new byte[200];
                data[199] = last;
                var navi = m.NavigationMeshInfoMaps.AddNew(n);
                navi.NavMeshVersion = 15;
                navi.MapInfos.Add(new NavigationMapInfo { Data = data, Unknown = Bytes.Traversal(0, 0) });
            }
        });
        var r = game.Pair("PB_One", "PB_Two");
        Assert.True(r.Differ.Count > 0, Text(r));
        var c = Assert.Single(All(r));
        Assert.NotEqual(c.First, c.Second);   // max 0: every byte, so the two texts differ too
        Assert.Contains($"{c.First} -> {c.Second}", Text(r));
        Assert.DoesNotContain("...", Text(r));
        Assert.Matches(@"\.\.\. \(\d+ more characters\) -> ", Text(r, 20));
        Assert.Contains("--max 0 shows them in full", Text(r, 20));
        Assert.Contains("first different at byte 167", c.Note);   // Mutagen keeps the first bytes in fields of their own
    }

    [Fact]
    public void A_partial_winning_copy_takes_the_fields_it_leaves_out_from_the_earlier_copy()
    {
        using var game = new Game((_, m) =>
        {
            foreach (var n in new[] { "PB_One", "PB_Two" }) { var x = m.MiscItems.AddNew(n); x.Name = "Widget"; x.Value = 5; }
        });
        game.Mod("PairMod.esm", (mod, b) =>
        {
            var x = mod.MiscItems.GetOrAddAsOverride(b.MiscItems.First(i => i.EditorID == "PB_Two"));
            x.Name = null;
            x.MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag;
        });
        var r = game.Pair("PB_One", "PB_Two");
        Assert.Equal("PairMod.esm", r.SecondPlugin);
        Assert.True(r.Equal, Text(r));
    }

    [Fact]
    public void A_cut_list_says_so_and_JSON_has_it_all()
    {
        using var game = new Game((g, m) =>
        {
            var a = m.MiscItems.AddNew("PB_One"); a.Name = "Widget"; a.Value = 5;
            var b = m.MiscItems.AddNew("PB_Two"); b.Value = 7; b.Keywords = g.Keywords(0);
        });
        var r = game.Pair("PB_One", "PB_Two");
        int n = All(r).Count;
        Assert.True(n >= 3);
        Assert.Contains($"... and {n - 1} more differences (--max 0 or --json lists them all)", Text(r, 1));
        Assert.DoesNotContain("more difference", Text(r));
        using var doc = JsonDocument.Parse(PairDiff.Json(r).ToJsonString());
        var o = JsonShape.Exactly(doc.RootElement, "compare", "first:object", "second:object", "compared:bool", "complete:bool", "equal:bool", "fieldsSame:number",
            "fieldsEmpty:number", "fieldsDiffer:array", "changes:array", "scripts:array", "orderOnly:array", "notCompared:array", "childRecords:bool");
        Assert.Equal(n, o.GetProperty("changes").GetArrayLength());
    }

    // ---- layout ----

    static RecordLayout Layout(params (string Sig, int Size)[] fields) => new()
    {
        Plugin = "PairBase.esm", Sig = "MISC", FileOffset = 1, Total = fields.Length,
        Fields = fields.Select((f, i) => new LayoutField(f.Sig, f.Size, i, false, "")).ToList(),
    };

    [Fact]
    public void A_layout_is_compared_with_a_template_by_place_and_size()
    {
        var template = Layout(("EDID", 8), ("OBND", 12), ("FULL", 4), ("DATA", 8));
        var r = PairDiff.CompareLayout(Layout(("EDID", 8), ("OBND", 12), ("FULL", 4), ("DATA", 8)), template);
        Assert.True(r.Same);

        r = PairDiff.CompareLayout(Layout(("EDID", 20), ("OBND", 12), ("FULL", 4), ("DATA", 8)), template);
        Assert.True(r.SameShape && !r.Same);
        Assert.Contains("    size     EDID  subrecord 1: 20 bytes, the template has 8", PairDiff.LayoutLines(r, 0));

        r = PairDiff.CompareLayout(Layout(("EDID", 8), ("FULL", 4), ("OBND", 12), ("KSIZ", 4)), template);
        Assert.False(r.SameShape);
        Assert.Equal(["added KSIZ", "missing DATA", "moved OBND"], r.Changes.Select(c => $"{c.Kind} {c.Sig}").Order());
        Assert.Contains("... and 2 more (--max 0 or --json lists them all)", string.Join("\n", PairDiff.LayoutLines(r, 1)));
        Assert.Equal(3, PairDiff.LayoutJson(r)["changes"]!.AsArray().Count);
    }

    [Fact]
    public void A_layout_that_was_not_read_to_the_end_is_not_the_same()
    {
        var whole = Layout(("EDID", 8), ("DATA", 8));
        var damaged = Layout(("EDID", 8), ("DATA", 8));
        damaged.Problem = "3 stray bytes at offset 28";
        var cut = Layout(("EDID", 8), ("DATA", 8));
        cut.Total = 9;
        foreach (var l in new[] { damaged, cut })
            foreach (var r in new[] { PairDiff.CompareLayout(l, whole), PairDiff.CompareLayout(whole, l) })
            {
                Assert.False(r.Same || r.SameShape);
                Assert.Contains("not compared", Assert.Single(PairDiff.LayoutLines(r, 0)));
            }
    }

    // ---- versions, real changes only ----

    [Fact]
    public void Keywords_in_another_order_are_hidden_and_counted_and_conditions_are_not()
    {
        using var game = new Game((g, m) =>
        {
            m.MiscItems.AddNew("PB_One").Keywords = g.Keywords(0, 1, 2);
            m.Quests.AddNew("PB_Quest").DialogConditions.AddRange([Alias(1), Alias(2)]);
        });
        game.Mod("PairMod.esm", (mod, b) =>
        {
            mod.MiscItems.GetOrAddAsOverride(b.MiscItems.First()).Keywords = game.Keywords(2, 0, 1);
            var q = mod.Quests.GetOrAddAsOverride(b.Quests.First());
            q.DialogConditions.Clear();
            q.DialogConditions.AddRange([Alias(2), Alias(1)]);
        });
        var v = game.Real("PB_One")[^1];
        Assert.Empty(v.Info.Changes);
        Assert.Equal(1, v.Count(RealChanges.Order));
        var lines = RealChanges.Lines(game.Real("PB_One"), false, "PairBase.esm", true, null);
        Assert.Contains(lines, l => l.EndsWith("built on PairBase.esm, no real changes"));
        Assert.Contains("         (1 change hidden: 1 order only)", lines);

        v = game.Real("PB_Quest")[^1];
        Assert.Equal(TriageDetail.Reordered, Assert.Single(v.Info.Changes).Kind);
        Assert.Empty(v.Hidden);
    }

    [Fact]
    public void A_keyword_swapped_at_the_front_is_one_removed_and_one_added()
    {
        using var game = new Game((g, m) => m.MiscItems.AddNew("PB_One").Keywords = g.Keywords(0, 1, 2));
        game.Mod("PairMod.esm", (mod, b) => mod.MiscItems.GetOrAddAsOverride(b.MiscItems.First()).Keywords = game.Keywords(1, 2, 3));
        var v = game.Real("PB_One")[^1];
        Assert.Equal([(TriageDetail.Removed, game.Kw[0].ToString()), (TriageDetail.Added, game.Kw[3].ToString())],
            v.Info.Changes.Select(c => (c.Kind, c.Kind == TriageDetail.Removed ? c.Before : c.After)));
        Assert.Equal(1, v.Count(RealChanges.Order));
    }

    [Fact]
    public void A_faction_swapped_at_the_front_is_one_removed_and_one_added_and_a_rank_counts()
    {
        var f = new List<FormKey>();
        ExtendedList<RankPlacement> F(params (int Which, sbyte Rank)[] v) => new(v.Select(x => new RankPlacement { Faction = f[x.Which].ToLink<IFactionGetter>(), Rank = x.Rank }));
        using var game = new Game((_, m) =>
        {
            for (int i = 0; i < 4; i++) f.Add(m.Factions.AddNew($"PB_F{i}").FormKey);
            m.Npcs.AddNew("PB_Swap").Factions.AddRange(F((0, 0), (1, 1), (2, 0)));
            m.Npcs.AddNew("PB_Rank").Factions.AddRange(F((0, 0), (1, 1)));
        });
        game.Mod("PairMod.esm", (mod, b) =>
        {
            void Set(string n, ExtendedList<RankPlacement> l) { var x = mod.Npcs.GetOrAddAsOverride(b.Npcs.First(i => i.EditorID == n)); x.Factions.Clear(); x.Factions.AddRange(l); }
            Set("PB_Swap", F((1, 1), (2, 0), (3, 0)));
            Set("PB_Rank", F((1, 0), (0, 0)));   // moved, and the second faction's rank changed
        });
        Assert.Equal([(TriageDetail.Removed, $"{f[0]} rank 0"), (TriageDetail.Added, $"{f[3]} rank 0")],
            game.Real("PB_Swap")[^1].Info.Changes.Select(c => (c.Kind, c.Kind == TriageDetail.Removed ? c.Before : c.After)));
        // place 1 is the only one whose two entries both stayed: its faction line and its rank line
        Assert.Equal(["Factions[1].Faction", "Factions[1].Rank"], game.Real("PB_Swap")[^1].Hidden.Select(h => h.Change.Path).Order());
        Assert.Equal([(TriageDetail.Removed, $"{f[1]} rank 1"), (TriageDetail.Added, $"{f[1]} rank 0")],
            game.Real("PB_Rank")[^1].Info.Changes.Select(c => (c.Kind, c.Kind == TriageDetail.Removed ? c.Before : c.After)));
    }

    static VersionInfo Copy(int notShown, params VersionChange[] changes) =>
        new() { Plugin = "PairMod.esm", Index = 1, Winner = true, BuiltOn = "PairBase.esm", Changes = [.. changes], NotShown = notShown };

    [Fact]
    public void Padding_translations_and_a_repeated_number_are_hidden_and_a_real_change_beside_them_stays()
    {
        const string b = "PairBase.esm";
        var v = RealChanges.Apply([Copy(0,
            new("Stages", "Stages", TriageDetail.Changed, "[...]", "[...]" + TriageDetail.PaddingOnly, b),
            new("Name", "Name", TriageDetail.TranslationsDropped, "\"Widget\"", "\"Widget\"", b),
            new("C", "C[0].Data.FirstParameter.Link", TriageDetail.Changed, "01C179:Starfield.esm", "01C075:Starfield.esm", b),
            new("C", "C[0].Data.FirstParameter.Index", TriageDetail.Changed, "115065", "114805", b),
            // a number that isn't its link's, and one with no link beside it, are changes of their own
            new("C", "C[1].Data.FirstParameter.Link", TriageDetail.Changed, "Null", "01C075:Starfield.esm", b),
            new("C", "C[1].Data.FirstParameter.Index", TriageDetail.Changed, "3", "114805", b),
            new("C", "C[2].Index", TriageDetail.Changed, "3", "4", b),
            new("P", "Packages", TriageDetail.Reordered, "[a; b]", "[b; a]", b),
            new("P", "Properties", TriageDetail.Reordered, "[a; b]", "[b; a]", b))], [])[0];   // not a script's
        Assert.Equal((1, 1, 1, 0), (v.Count(RealChanges.Padding), v.Count(RealChanges.Translation), v.Count(RealChanges.Repeated), v.Count(RealChanges.Order)));
        Assert.Equal(["C[0].Data.FirstParameter.Link", "C[1].Data.FirstParameter.Link", "C[1].Data.FirstParameter.Index", "C[2].Index", "Packages", "Properties"],
            v.Info.Changes.Select(c => c.Path));
        Assert.Equal("3 changes hidden: 1 padding only, 1 translations only, 1 repeating another line", RealChanges.HiddenText([v]));
    }

    [Fact]
    public void A_text_empty_on_both_sides_is_hidden_unless_the_plugin_is_localized()
    {
        // real data: Starfield.esm holds no description for a weapon and a patch stores an empty one. In a localized
        // plugin the same line can mean a text its strings file lacks, so it stays.
        foreach (var localized in new[] { false, true })
        {
            using var game = new Game((_, m) => m.MiscItems.AddNew("PB_One"));
            game.Mod("PairMod.esm", (mod, b) => mod.MiscItems.GetOrAddAsOverride(b.MiscItems.First()));
            if (localized)
            {
                var path = Path.Combine(game.Data, "PairMod.esm");
                var bytes = File.ReadAllBytes(path);
                Bytes.SetU32(bytes, 8, Bytes.U32(bytes, 8) | Flags.Localized);
                File.WriteAllBytes(path, bytes);
            }
            var line = new VersionChange("Description", "Description", TriageDetail.Changed, "\"\"", "\"\"", "PairBase.esm");
            var v = Assert.Single(RealChanges.Apply([Copy(0, line)], game.Side("PB_One").Copies));
            Assert.Equal(localized ? 1 : 0, v.Info.Changes.Count);
            Assert.Equal(localized ? null : "1 change hidden: 1 with no text on either side", RealChanges.HiddenText([v]));
        }
    }

    [Fact]
    public void Two_entries_of_one_name_pair_with_their_equals_first()
    {
        using var game = new Game((_, m) =>
        {
            m.MiscItems.AddNew("PB_One").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [Script("door", Int("P", 1), Int("P", 2)), Script("Door")] };
            m.MiscItems.AddNew("PB_Two").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [Script("Door")] };
            m.MiscItems.AddNew("PB_P").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [Script("door", Int("P", 2), Int("P", 3))] };
        });
        var r = game.Pair("PB_One", "PB_Two");
        Assert.Equal([("Door", "Door"), ("door", null)], r.Scripts.Select(s => (s.First, s.Second)));
        r = game.Pair("PB_One", "PB_P");
        Assert.Equal(1, r.Scripts.Single(s => s.First == "door").Same);
    }

    [Fact]
    public void Changes_past_the_limit_are_said_to_be_unsorted_and_JSON_names_what_was_hidden()
    {
        var all = RealChanges.Apply([Copy(4, new VersionChange("Name", "Name", TriageDetail.TranslationsAdded, "a", "a", "PairBase.esm"))], []);
        var lines = RealChanges.Lines(all, false, "PairBase.esm", true, null);
        Assert.Contains(lines, l => l.Contains("weren't looked at"));
        Assert.DoesNotContain(lines, l => l.Contains("no real changes"));
        var h = RealChanges.Json(all, false)[0]!["hidden"]!.AsObject();
        Assert.Equal(["order", "padding", "translation", "empty", "repeated", "paths"], h.Select(k => k.Key));
        Assert.Equal("Name", (string?)h["paths"]![0]);
    }

    /// <summary>0.37.1: the new kind "kept entries, other order" (TriageDetail.Moved) is hidden where the order means nothing.</summary>
    [Fact]
    public void A_moved_list_that_also_gained_an_entry_is_hidden_only_where_order_means_nothing()
    {
        using var game = new Game((g, m) =>
        {
            m.MiscItems.AddNew("PB_One").Keywords = g.Keywords(0, 1, 2);
            m.Quests.AddNew("PB_Quest").DialogConditions.AddRange([Alias(1), Alias(2), Alias(3)]);
        });
        game.Mod("PairMod.esm", (mod, b) =>
        {
            mod.MiscItems.GetOrAddAsOverride(b.MiscItems.First()).Keywords = game.Keywords(2, 0, 1, 3);
            var q = mod.Quests.GetOrAddAsOverride(b.Quests.First());
            q.DialogConditions.Clear();
            q.DialogConditions.AddRange([Alias(3), Alias(1), Alias(2), Alias(4)]);
        });
        var v = game.Real("PB_One")[^1];
        Assert.Equal((TriageDetail.Added, game.Kw[3].ToString()), Assert.Single(v.Info.Changes) is var c ? (c.Kind, c.After) : default);
        Assert.Equal(TriageDetail.Moved, Assert.Single(v.Hidden).Change.Kind);
        v = game.Real("PB_Quest")[^1];
        Assert.Equal([TriageDetail.Moved, TriageDetail.Added], v.Info.Changes.Select(x => x.Kind));
        Assert.Empty(v.Hidden);
    }

    // ---- through the command line (0.37.1) ----

    static Game Items() => new((g, m) =>
    {
        var a = m.MiscItems.AddNew("PB_One"); a.Name = "Widget"; a.Value = 5;
        var b = m.MiscItems.AddNew("PB_Two"); b.Value = 7; b.Keywords = g.Keywords(0);
        var c = m.MiscItems.AddNew("PB_Same"); c.Name = "Widget"; c.Value = 5;
        m.Quests.AddNew("PB_Quest");
        m.MiscItems.AddNew("PB_Twin"); m.Quests.AddNew("PB_Twin");
    });

    [Fact]
    public void Exe_compare_shows_two_records_in_place_of_the_fields()
    {
        using var game = Items();
        var (code, stdout, stderr) = game.Find("PB_One", "--compare", "PB_Two");
        Assert.True(code == 0, stdout + stderr);
        var t = stdout.Replace("\r", "");
        Assert.Contains("\n  compare (first -> second):\n    first:  MISC PB_One [", t);
        Assert.Contains("\n      Value: 5 -> 7\n", t);
        Assert.Contains("RESULT: FOUND 1 record; DIFFERENT: 3 fields differ, ", ExeTests.ResultLine(stdout));
        Assert.DoesNotContain("  fields:\n", t);

        (_, stdout, _) = game.Find("PB_One", "--compare", "PB_Two", "--max", "1");
        Assert.Contains("... and 2 more differences (--max 0 or --json lists them all)", stdout);
        Assert.Contains("DIFFERENT: 3 fields differ", ExeTests.ResultLine(stdout));

        (code, stdout, _) = game.Find("PB_One", "--compare", "PB_Same");
        Assert.Equal(0, code);
        Assert.Contains("RESULT: FOUND 1 record; THE SAME: no field differs apart from the EditorID", ExeTests.ResultLine(stdout));

        (code, stdout, stderr) = game.Find("PB_One", "--compare", game.Side("PB_Two").Key.ToString(), "--max", "1", "--json");
        Assert.True(code == 0, stdout + stderr);
        var pair = Assert.Single(JsonDocument.Parse(stdout).RootElement.GetProperty("matches").EnumerateArray()).GetProperty("compare");
        Assert.Equal((3, "PB_Two"), (pair.GetProperty("changes").GetArrayLength(), pair.GetProperty("second").GetProperty("editorId").GetString()));

        // two types, or a record that isn't there: no answer, and the exit code says so
        (code, stdout, _) = game.Find("PB_One", "--compare", "PB_Quest");
        Assert.Equal(2, code);
        Assert.Contains("NOT COMPARED: the first record is MISC and the second is QUST", ExeTests.ResultLine(stdout));
        (code, stdout, _) = game.Find("PB_One", "--compare", "PB_Gone");
        Assert.Equal(1, code);
        Assert.Contains("RESULT: NOT FOUND (--compare: no record with EditorID PB_Gone in 1 plugins)", ExeTests.ResultLine(stdout));
        (code, stdout, _) = game.Find("PB_One", "--compare", "PB_Gone", "--json");
        Assert.Equal(1, code);
        var root = JsonDocument.Parse(stdout).RootElement;
        Assert.Equal(("not found", 0), (root.GetProperty("result").GetString(), root.GetProperty("matches").GetArrayLength()));
        Assert.StartsWith("--compare: no record with EditorID PB_Gone", root.GetProperty("hint").GetString());
    }

    [Fact]
    public void Exe_compare_needs_one_record_on_each_side()
    {
        using var game = Items();
        foreach (var args in new[] { new[] { "PB_One", "--compare", "PB_Twin" }, ["PB_Twin", "--compare", "PB_One"] })
        {
            var (code, stdout, stderr) = game.Find(args);
            Assert.Equal(2, code);
            Assert.Contains("PB_Twin names 2 records: ", stderr);
            Assert.Contains("RESULT: CANNOT CHECK (PB_Twin names 2 records)", stdout);
            (code, stdout, stderr) = game.Find([.. args, "--type", "MISC"]);
            Assert.True(code == 0, stdout + stderr);
        }
    }

    // What Mutagen doesn't read of a record (a spell's MDOB, a REFL over 65,535 bytes) is compared as the files store it. "Itself":
    // each record names itself, which is no difference, and the original, which is one.
    [Theory]
    [InlineData("MDOB", 0x800u, 0x801u, "MDOB: 00080001 -> 01080001")]
    [InlineData("MDOB", 0x800u, 0x800u, null)]
    [InlineData("MDOB", 0x802u, 0x803u, null)]
    [InlineData("MDOB", 0x802u, 0x802u, "MDOB: 02080001 -> 02080001")]
    [InlineData("REFL", 7u, 8u, "REFL: 76024 bytes, from byte 24: 07070707070707070707070707070707... (75,984 more bytes) -> 76024 bytes, from byte 24: 08080808080808080808080808080808... (75,984 more bytes)")]
    [InlineData("REFL", 7u, 7u, null)]
    public void Exe_compare_sees_what_mutagen_does_not_read(string sig, uint first, uint second, string? line)
    {
        using var game = new PatchLinksTests.Game();
        Func<uint, byte[]> Data(uint v) => own => sig == "REFL" ? PatchLinksTests.Game.Refl(76000, (byte)v) : BitConverter.GetBytes(own | v);
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            foreach (var n in new[] { "M_A", "M_B" }) if (sig == "MDOB") b.Mod.Spells.AddNew(n); else b.Mod.WeatherSettings.AddNew(n);
        }, null, ("M_A", sig, Data(first)), ("M_B", sig, Data(second)));
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "M_A", "--compare", "M_B", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data);
        Assert.True(code == 0, stdout + stderr);
        if (line == null) Assert.Contains("; THE SAME: ", ExeTests.ResultLine(stdout));
        else
        {
            Assert.Contains("; DIFFERENT: 1 field differs, ", ExeTests.ResultLine(stdout));
            Assert.Contains("      " + line, stdout.Replace("\r", "").Split('\n'));
            if (sig != "REFL") return;
            stdout = ExeTests.RunSplit("find", "M_A", "--compare", "M_B", "--max", "0", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data).Stdout;
            Assert.Contains($"from byte 24: {string.Concat(Enumerable.Repeat("07", 76000))} -> ", stdout);
            Assert.DoesNotContain("more bytes", stdout);
        }
    }

    /// <summary>Two plugins, each with its own records at number 01: the same bytes in a link Mutagen keeps as bytes name two records.
    /// Each record's own number, a base game record's and a link Mutagen reads itself add nothing.</summary>
    [Theory]
    [InlineData("DSDL", 0x01000800u, "DSDL: 000800:ModA.esm -> 000800:ModB.esm")]
    [InlineData("DSDL", 0x01000802u, null)]
    [InlineData("DSDL", 0x00000801u, null)]
    [InlineData("KWDA", 0x01000800u, "Keywords[0]: ")]
    public void Exe_compare_sees_one_number_that_names_two_records(string sig, uint number, string? line)
    {
        using var game = new PatchLinksTests.Game();
        foreach (var n in new[] { "A", "B" })
            game.Mod($"Mod{n}.esm", PluginStyle.Full, b =>
            {
                b.Fill(2);
                var misc = b.Mod.MiscItems.AddNew("M_" + n);
                if (sig == "KWDA") misc.Keywords = [b.Mod.Keywords.First().ToLink<IKeywordGetter>()];
            }, null, sig == "KWDA" ? [] : [("M_" + n, sig, _ => BitConverter.GetBytes(number))]);
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*ModA.esm", "*ModB.esm"]);
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "M_A", "--compare", "M_B", "--plugins", txt, "--data", game.Data);
        Assert.True(code == 0, stdout + stderr);
        if (line == null) { Assert.Contains("; THE SAME: ", ExeTests.ResultLine(stdout)); return; }
        Assert.Contains("; DIFFERENT: 1 field differs, ", ExeTests.ResultLine(stdout));
        Assert.Contains("      " + line, stdout);
    }

    [Fact]
    public void Exe_compare_is_not_complete_when_a_partial_form_holds_what_mutagen_does_not_read()
    {
        using var game = new PatchLinksTests.Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.Spells.AddNew("M_A"));
        game.Mod("Upd.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<Spell>("B_Spell").MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag; }, null,
            ("B_Spell", "MDOB", own => BitConverter.GetBytes(own | 0x800)));
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*Mod.esm", "*Upd.esm"]);
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "M_A", "--compare", "B_Spell", "--plugins", txt, "--data", game.Data);
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("  not compared: the second record's MDOB, which the partial form in Upd.esm holds and Mutagen doesn't read", stdout);
        Assert.Contains("1 field couldn't be read in full", ExeTests.ResultLine(stdout));
    }

    [Fact]
    public void Exe_template_compares_the_layout_of_a_record_or_of_a_plugins_records()
    {
        using var game = Items();
        var (code, stdout, stderr) = game.Find("PB_Two", "--layout", "--template", "PB_One");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("  layout against the template MISC ", stdout);
        Assert.Contains("    missing  FULL  (the template's subrecord ", stdout);
        Assert.Contains("; against the template: 1 with other subrecords or another order (", ExeTests.ResultLine(stdout));
        (_, stdout, _) = game.Find("PB_Two", "--layout", "--template", "PB_One", "--max", "1");
        Assert.Contains("(--max 0 or --json lists them all)", stdout);

        var plugin = Path.Combine(game.Data, "PairBase.esm");
        (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", plugin, "--data", game.Data, "--type", "MISC", "--layout", "--template", "PB_One");
        Assert.True(code == 0, stdout + stderr);
        // PB_One itself, PB_Same (a longer EditorID), and the two others
        Assert.Contains("RESULT: FOUND 4 records of type MISC in PairBase.esm; against the template: 1 the same, 1 with other sizes only, 2 with other subrecords or another order (", ExeTests.ResultLine(stdout));
        (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", plugin, "--data", game.Data, "--type", "MISC", "--layout", "--template", "PB_One", "--json");
        Assert.True(code == 0, stdout + stderr);
        var all = JsonDocument.Parse(stdout).RootElement.GetProperty("matches").EnumerateArray().Select(m => m.GetProperty("layoutTemplate")).ToList();
        Assert.Equal((4, 1, 2), (all.Count, all.Count(x => x.GetProperty("same").GetBoolean()), all.Count(x => x.GetProperty("sameShape").GetBoolean())));
        Assert.All(all, x => Assert.Equal(game.Side("PB_One").Key.ToString(), x.GetProperty("formKey").GetString()));

        (code, stdout, _) = game.Find("PB_One", "--layout", "--template", "PB_Quest");
        Assert.Equal(2, code);
        Assert.Contains("not compared: the record is MISC and the template is QUST", stdout);
        Assert.Contains("; against the template: 1 NOT COMPARED (", ExeTests.ResultLine(stdout));
        (code, stdout, _) = ExeTests.RunSplit("find", "--plugin", plugin, "--data", game.Data, "--type", "MISC", "--layout", "--template", "PB_Quest");
        Assert.Equal(1, code);
        Assert.Contains("RESULT: NOT FOUND (--template: no record with EditorID PB_Quest of type MISC in 1 plugins)", ExeTests.ResultLine(stdout));
    }

    [Fact]
    public void Exe_real_only_hides_and_counts()
    {
        using var game = new Game((g, m) => m.MiscItems.AddNew("PB_One").Keywords = g.Keywords(0, 1, 2));
        game.Mod("PairMod.esm", (mod, b) => { var x = mod.MiscItems.GetOrAddAsOverride(b.MiscItems.First()); x.Keywords = game.Keywords(2, 0, 1); x.Value = 9; });
        var (code, stdout, stderr) = game.Find("PB_One", "--versions", "--real-only");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("    2. PairMod.esm (winner): built on PairBase.esm, 1 change", stdout);
        Assert.Contains("         (1 change hidden: 1 order only)", stdout);
        Assert.Contains("RESULT: FOUND 1 record, 2 copies; 1 change hidden: 1 order only (", ExeTests.ResultLine(stdout));
        (code, stdout, _) = game.Find("PB_One", "--versions", "--real-only", "--json");
        Assert.Equal(0, code);
        var last = JsonDocument.Parse(stdout).RootElement.GetProperty("matches")[0].GetProperty("versions")[1];
        Assert.Equal((1, 1), (last.GetProperty("changes").GetArrayLength(), last.GetProperty("hidden").GetProperty("order").GetInt32()));
        // without it nothing is hidden and nothing new is said
        (_, stdout, _) = game.Find("PB_One", "--versions");
        Assert.Contains("built on PairBase.esm, 2 changes", stdout);
        Assert.DoesNotContain("hidden", stdout);
    }

    [Fact]
    public void Exe_the_three_options_refuse_what_they_do_not_go_with()
    {
        using var game = Items();
        void Refused(string message, params string[] args)
        {
            var (code, stdout, stderr) = game.Find(args);
            Assert.True(code == 2, $"{string.Join(' ', args)}: exit {code}\n{stdout}{stderr}");
            Assert.Contains(message, stderr);
            Assert.Contains("RESULT: CANNOT CHECK (", stdout);
        }
        Refused("--real-only works on what --versions lists: add --versions", "PB_One", "--real-only");
        Refused("--field works on what --compare lists: add --compare, or leave --field out. To print fields of many records, use --fields.", "PB_One", "--field", "Keywords");
        Refused("--template works on what --layout lists: add --layout", "PB_One", "--template", "PB_Two");
        foreach (var o in FindCommand.Spec.Option("--compare")!.Excludes)
            Refused($"--compare shows two records side by side, so it doesn't go with {o}",
                ["PB_One", "--compare", "PB_Two", o, .. FindCommand.Spec.Option(o)!.IsSwitch ? Array.Empty<string>() : [o == "--odds" ? "5" : "all"]]);
        Refused("--compare doesn't go with --editorid-match", "--editorid-match", "PB_", "--compare", "PB_Two");
        Refused("find needs the record to look up", "--compare", "PB_Two");
        Refused("12:PairBase.esm isn't a FormKey", "PB_One", "--compare", "12:PairBase.esm");
        Refused("or the differences --compare and --template print", "PB_One", "--max", "5");
        var plugin = Path.Combine(game.Data, "PairBase.esm");
        foreach (var (message, args) in new (string, string[])[] {
            ("--compare looks at one record", ["--compare", "PB_Two"]), ("--template fits one record type", ["--layout", "--template", "PB_One"]),
            ("00000801 is a console FormID", ["PB_One", "--compare", "00000801"]) })
        {
            var (code, _, stderr) = ExeTests.RunSplit([.. new[] { "find", "--plugin", plugin, "--data", game.Data }, .. args]);
            Assert.Equal(2, code);
            Assert.Contains(message, stderr);
        }
    }
}
