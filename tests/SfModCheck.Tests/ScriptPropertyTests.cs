// The script-property rule (0.37.0): the values a record gives its scripts' properties, against the compiled scripts.
// Made-up records and made-up scripts built byte by byte (PexBytes). No game data.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class ScriptPropertyTests
{
    const string Rule = ScriptProperties.Rule, Main = "SFM:Main";

    static PProp Auto(string name, string type, bool mandatory = false) => new(name, type, AutoVar: $"::{name}_var", Mandatory: mandatory);

    /// <summary>A script with the properties given. Its one function reads each of them, unless it is told not to.</summary>
    static byte[] Script(string name, string parent, PProp[] props, bool uses = true, PV? value = null, (string, (string, string, string)[])[]? structs = null) =>
        PexBytes.Build([new PObj(name, parent, Props: props, Structs: structs,
            Vars: props.Where(p => p.AutoVar != null).Select(p => (p.AutoVar!, p.Type, value ?? PV.None)).ToArray(),
            States: [("", [new PFn("Run", Code: uses ? props.Where(p => p.AutoVar != null).Select(p => PIns.Return(PV.Id(p.AutoVar!))).ToArray() : [])])])]);

    static void Write(string dir, string name, byte[] bytes)
    {
        var path = Path.Combine([dir, "Scripts", .. name.Split(':')]) + ".pex";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }
    static void Write(World w, string name, string parent, params PProp[] props) => Write(w.Dir, name, Script(name, parent, props));

    static ScriptEntry Entry(string script, params ScriptProperty[] values)
    {
        var e = new ScriptEntry { Name = script };
        e.Properties.AddRange(values);
        return e;
    }

    static ScriptObjectProperty Obj(string name, FormKey to, short alias = -1)
    {
        var p = new ScriptObjectProperty { Name = name, Alias = alias };
        p.Object.SetTo(to);
        return p;
    }

    static MiscItem AddItem(StarfieldMod m, string editorId, params ScriptEntry[] scripts)
    {
        var r = m.MiscItems.AddNew(editorId);
        r.VirtualMachineAdapter = new VirtualMachineAdapter();
        r.VirtualMachineAdapter.Scripts.AddRange(scripts);
        return r;
    }

    static List<Finding> Of(Result r) => r.Findings.Where(f => f.Check == Rule).ToList();

    [Fact]
    public void Values_that_fit_are_fine()
    {
        using var w = new World();
        Write(w, "SFM:Base", "MiscObject", Auto("Count", "Int"));
        Write(w, "SFM:QuestScript", "SFM:QuestBase");
        Write(w, "SFM:QuestBase", "Quest");
        Write(w, Main, "SFM:Base", Auto("Key", "Keyword"), Auto("Any", "Form"), Auto("Q", "sfm:questbase"), Auto("Name", "String"), Auto("Keys", "Keyword[]"),
            Auto("Al", "ReferenceAlias"), Auto("Empty", "Quest"));
        string Build(string file, bool goneToo) => w.Build(file, m =>
        {
            var q = m.Quests.First();
            q.VirtualMachineAdapter = new QuestAdapter();
            q.VirtualMachineAdapter.Scripts.Add(Entry("SFM:QuestScript"));
            if (goneToo) q.VirtualMachineAdapter.Scripts.Insert(0, Entry("SFM:GoneScript"));
            var keys = new ScriptObjectListProperty { Name = "Keys" };
            keys.Objects.Add(Obj("", w.FullKw));
            AddItem(m, "SFM_Fits", Entry(Main, new ScriptIntProperty { Name = "count", Data = 3 }, Obj("Key", w.FullKw), Obj("Any", w.FullGlob), Obj("Q", q.FormKey),
                new ScriptStringProperty { Name = "Name", Data = "x" }, keys, Obj("Al", q.FormKey, 0), Obj("Empty", FormKey.Null)));
        });
        Expect.No(w.Check(Build("fits", false)), Rule);
        // a script that isn't found beside the one asked for doesn't matter to the property: only the quest is named
        var f = Assert.Single(Of(w.Check(Build("fits2", true))));
        Assert.Contains("on 1 record(s)", f.Text);
        Assert.EndsWith("(SFM:GoneScript: not found): " + f.Text[f.Text.IndexOf("SFM_Quest", StringComparison.Ordinal)..], f.Text);
    }

    [Fact]
    public void A_value_for_a_property_the_script_does_not_have_is_a_warning()
    {
        using var w = new World();
        Write(w, "SFM:Base", "MiscObject", Auto("Count", "Int"));
        Write(w, Main, "SFM:Base");
        var r = w.Check(w.Build("gone", m =>
        {
            foreach (var n in new[] { "SFM_One", "SFM_Two" })
                AddItem(m, n, Entry(Main, new ScriptIntProperty { Name = "Count", Data = 3 }, new ScriptIntProperty { Name = "Gone", Data = 3 }, new ScriptBoolProperty { Name = "Gone2" }));
        }));
        var f = Assert.Single(Of(r));
        Assert.Equal("WARNING", f.Severity);
        Assert.StartsWith("SFM:Main on SFM_One [MISC:", f.Text);
        Assert.Contains("SFM_Two [MISC:", f.Text);
        Assert.EndsWith("no such property in the script or its parents, so the game leaves the value out: Gone, Gone2", f.Text);
    }

    public static TheoryData<string, string, string> Wrong => new()
    {
        { "Keyword", "glob", "(GLOB)" },
        { "ReferenceAlias", "quest", "(QUST)" },
        { "LocationAlias", "alias0", "alias 0 of " },
        { "ReferenceAlias", "alias7", "alias 7 of " },
        { "SFM:Other", "quest", "which has no script of that type" },
        { "Int", "float", "a Float value" },
        { "Keyword[]", "glob", "an object value" },
        { "Keyword[]", "globs", "(GLOB)" },
    };

    static ScriptProperty Value(World w, StarfieldMod m, string what)
    {
        var quest = m.Quests.First().FormKey;
        var list = new ScriptObjectListProperty { Name = "Prop" };
        list.Objects.Add(Obj("", w.FullKw));
        list.Objects.Add(Obj("", w.FullGlob));
        return what switch
        {
            "glob" => Obj("Prop", w.FullGlob),
            "globs" => list,
            "quest" => Obj("Prop", quest),
            "alias0" => Obj("Prop", quest, 0),
            "alias7" => Obj("Prop", quest, 7),
            _ => new ScriptFloatProperty { Name = "Prop", Data = 1 },
        };
    }

    [Theory]
    [MemberData(nameof(Wrong))]
    public void A_value_of_the_wrong_type_is_an_error_if_the_script_uses_it(string type, string value, string got)
    {
        using var w = new World();
        Write(w, "SFM:Other", "Quest");
        Write(w, Main, "MiscObject", Auto("Prop", type));
        var p = w.Build("wrong", m => AddItem(m, "SFM_Wrong", Entry(Main, Value(w, m, value))));
        var f = Assert.Single(Of(w.Check(p)));
        Assert.Equal("ERROR", f.Severity);
        Assert.Contains($"Prop is declared {type}, but the value is ", f.Text);
        Assert.Contains(got, f.Text);
        Assert.EndsWith("so it stays empty", f.Text);
        Write(w.Dir, Main, Script(Main, "MiscObject", [Auto("Prop", type)], uses: false));
        f = Assert.Single(Of(w.Check(p)));
        Assert.Equal("WARNING", f.Severity);
        Assert.EndsWith("(nothing in the script uses it)", f.Text);
    }

    [Fact]
    public void A_child_script_that_uses_a_parents_property_makes_it_an_error()
    {
        using var w = new World();
        Write(w.Dir, "SFM:Base", Script("SFM:Base", "MiscObject", [Auto("Prop", "Keyword")], uses: false));
        Write(w.Dir, Main, PexBytes.Build([new PObj(Main, "SFM:Base", States: [("", [new PFn("Run", Code: [new PIns(0x1C, [PV.Id("Prop"), PV.Id("self"), PV.Id("::temp0")])])])])]));
        var r = w.Check(w.Build("child", m => AddItem(m, "SFM_Child", Entry(Main, Obj("Prop", w.FullGlob)))));
        Assert.Equal("ERROR", Assert.Single(Of(r)).Severity);
    }

    [Fact]
    public void A_mandatory_property_with_no_value_is_a_warning()
    {
        using var w = new World();
        Write(w, "SFM:Base", "MiscObject", Auto("FromBase", "Keyword", mandatory: true));
        Write(w, Main, "SFM:Base", Auto("Set", "Keyword", mandatory: true), Auto("Unset", "Keyword", mandatory: true), Auto("Null", "Keyword", mandatory: true), Auto("Free", "Keyword"));
        var f = Assert.Single(Of(w.Check(w.Build("mand", m => AddItem(m, "SFM_Mand", Entry(Main, Obj("Set", w.FullKw), Obj("Null", FormKey.Null)))))));
        Assert.Equal("WARNING", f.Severity);
        Assert.StartsWith("SFM:Main on SFM_Mand [MISC:", f.Text);
        Assert.EndsWith("Mandatory, but with no value: Unset, Null, FromBase", f.Text);
        // a script marked as inherited gets its values from a copy that isn't read here (an actor's template)
        var inherited = Entry(Main);
        inherited.Flags = ScriptEntry.Flag.Inherited;
        Expect.No(w.Check(w.Build("mand1", m => AddItem(m, "SFM_Mand", inherited))), Rule);
        // a value the script itself gives counts
        Write(w.Dir, Main, Script(Main, "MiscObject", [Auto("Unset", "Int", mandatory: true)], value: PV.Int(5)));
        Expect.No(w.Check(w.Build("mand2", m => AddItem(m, "SFM_Mand", Entry(Main)))), Rule);
    }

    [Fact]
    public void Alias_scripts_and_fragment_scripts_are_checked_too()
    {
        using var w = new World();
        Write(w, "SFM:OnAlias", "ReferenceAlias");
        Write(w, "SFM:QF_Frag", "Quest");
        var f = Of(w.Check(w.Build("places", m =>
        {
            var a = new QuestAdapter { Script = Entry("SFM:QF_Frag", new ScriptIntProperty { Name = "InFragment" }) };
            var q = m.Quests.First();
            var alias = new QuestFragmentAlias { Property = Obj("", q.FormKey, 0) };
            alias.Scripts.Add(Entry("SFM:OnAlias", new ScriptIntProperty { Name = "OnAlias" }));
            a.Aliases.Add(alias);
            q.VirtualMachineAdapter = a;
        })));
        Assert.Equal(2, f.Count);
        Assert.Contains(f, x => x.Text.StartsWith("SFM:QF_Frag on SFM_Quest [") && x.Text.Contains("(fragments)") && x.Text.EndsWith("value out: InFragment"));
        Assert.Contains(f, x => x.Text.StartsWith("SFM:OnAlias on SFM_Quest [") && x.Text.Contains("(alias 0)") && x.Text.EndsWith("value out: OnAlias"));
    }

    [Fact]
    public void Struct_members_are_checked()
    {
        using var w = new World();
        (string, (string, string, string)[])[] structs = [("Pair", [("K", "Keyword", ""), ("N", "Int", "")])];
        Write(w.Dir, Main, Script(Main, "MiscObject", [Auto("One", "SFM:Main#Pair"), Auto("Many", "SFM:Main#Pair[]")], structs: structs));
        static ScriptStructProperty One(params ScriptProperty[] members)
        {
            var p = new ScriptStructProperty { Name = "One" };
            p.Members.Add(Entry("", members));
            return p;
        }
        var many = new ScriptStructListProperty { Name = "Many" };
        var row = new ScriptEntryStructs();
        row.Members.Add(Obj("K", w.FullGlob));
        many.Structs.Add(row);
        List<Finding> Run(string file, ScriptProperty p) => Of(w.Check(w.Build(file, m => AddItem(m, "SFM_Struct", Entry(Main, p)))));
        Assert.Empty(Run("st1", One(Obj("k", w.FullKw), new ScriptIntProperty { Name = "N", Data = 1 })));
        Assert.Contains("a struct value with a member Gone, which Pair doesn't have", Assert.Single(Run("st2", One(new ScriptIntProperty { Name = "Gone" }))).Text);
        Assert.Contains("a struct value whose N, declared Int, is a Float value", Assert.Single(Run("st3", One(new ScriptFloatProperty { Name = "N" }))).Text);
        Assert.Contains("a struct value whose K, declared Keyword, is ", Assert.Single(Run("st4", many)).Text);
        Assert.Contains("which doesn't exist", Assert.Single(Run("st5", One(Obj("K", new FormKey(w.FullKw.ModKey, 0xABCDE))))).Text);
    }

    [Fact]
    public void A_script_or_parent_that_is_not_found_is_reported_as_not_checked()
    {
        using var w = new World();
        Write(w, Main, "SFM:GoneParent", Auto("Here", "Keyword"), Auto("Typed", "SFM:GoneType"));
        ScriptIntProperty Maybe() => new() { Name = "MaybeInParent" };
        var f = Assert.Single(Of(w.Check(w.Build("nf", m =>
        {
            AddItem(m, "SFM_NoParent", Entry(Main, Obj("Here", w.FullKw), Maybe()));
            AddItem(m, "SFM_NoScript", Entry("SFM:GoneScript", Maybe()));
            AddItem(m, "SFM_NoType", Entry(Main, Obj("Typed", m.Quests.First().FormKey)));
        }))));
        Assert.Equal("NOTE", f.Severity);
        Assert.Contains("not checked, or only partly, on 3 record(s)", f.Text);
        foreach (var s in new[] { "SFM:GoneParent: not found", "SFM:GoneScript: not found", "SFM:GoneType: not found", "SFM_NoParent", "SFM_NoScript", "SFM_NoType" })
            Assert.Contains(s, f.Text, StringComparison.OrdinalIgnoreCase);
        // what the script itself has is checked all the same
        Expect.Finding(w.Check(w.Build("nf2", m => AddItem(m, "SFM_Wrong", Entry(Main, Obj("Here", w.FullGlob))))), "ERROR", Rule, "Here is declared Keyword");
    }

    // ---- an override and a placed object: a master with the script data, a plugin on top ----

    /// <summary>A master with an item and a placed activator, and a plugin that overrides them.</summary>
    static List<Finding> OnMaster(Sandbox s, Action<StarfieldMod> master, Action<StarfieldMod, IStarfieldModGetter> top)
    {
        var data = s.Sub("Data");
        ReleaseNeedsTests.Write(data, "SfmBase.esm", (m, _) => master(m));
        using (var g = new GameData(data))
        {
            var mod = Plugin.New("SfmTop.esm", PluginStyle.Light, "test", "made-up plugin");
            var under = g.Open("SfmBase.esm");
            mod.FormLists.AddNew("SfmTop_List").Items.Add(under.MiscItems.First().FormKey.ToLink<IStarfieldMajorRecordGetter>());
            top(mod, under);
            PluginWriter.Write(mod, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        }
        return Of(Checker.Run(new Options { Plugin = Path.Combine(data, "SfmTop.esm"), DataDir = data, MastersDirs = [data] }));
    }

    [Fact]
    public void What_the_masters_copy_has_too_is_not_reported()
    {
        using var s = new Sandbox();
        Write(s.Sub("Data"), Main, Script(Main, "MiscObject", [Auto("Need", "Keyword", mandatory: true), Auto("Prop", "Keyword")]));
        void Under(StarfieldMod m)
        {
            var glob = m.Globals.AddNew("SFM_Glob");
            AddItem(m, "SFM_Item", Entry(Main, new ScriptIntProperty { Name = "Gone", Data = 1 }, Obj("Prop", glob.FormKey)));
        }
        static MiscItem Copy(StarfieldMod m, IStarfieldModGetter under) => m.MiscItems.GetOrAddAsOverride(under.MiscItems.Single(i => i.EditorID == "SFM_Item"));
        Assert.Empty(OnMaster(s, Under, (m, under) => Copy(m, under).Value = 7));
        // a problem the override adds is reported, and only that one
        var f = Assert.Single(OnMaster(s, Under, (m, under) => Copy(m, under).VirtualMachineAdapter!.Scripts[0].Properties.Add(new ScriptIntProperty { Name = "New" })));
        Assert.EndsWith("value out: New", f.Text);
    }

    // Finding a placed object in the masters makes Mutagen index every one of the game's (2 GB more memory on a large mod).
    [Fact]
    public void The_masters_are_not_asked_for_a_copy_of_the_plugins_own_record()
    {
        var pex = Pex.Read(Script(Main, "MiscObject", [Auto("Needed", "Keyword", mandatory: true)]), Main);
        var m = new StarfieldMod(ModKey.FromFileName("own.esm"), StarfieldRelease.Starfield);
        var asked = new List<FormKey>();
        List<string> Run(IMajorRecordGetter rec)
        {
            var lines = new List<string>();
            new ScriptProperties(new(m.ModKey, _ => null, _ => null, r => { asked.Add(r.FormKey); return []; }, _ => null),
                s => s == Main ? (pex, null) : (null, "not found")).Check([rec], false, r => r.EditorID!, (severity, rule, text) => lines.Add($"{severity} {text}"));
            return lines;
        }
        var own = AddItem(m, "SFM_Own", Entry(Main));
        Assert.Contains("Mandatory, but with no value: Needed", Assert.Single(Run(own)));
        Assert.Empty(asked);
        var theirs = new MiscItem(new FormKey(ModKey.FromFileName("master.esm"), 0x801), StarfieldRelease.Starfield) { EditorID = "SFM_Theirs", VirtualMachineAdapter = new VirtualMachineAdapter() };
        theirs.VirtualMachineAdapter.Scripts.Add(Entry(Main));
        Assert.Single(Run(theirs));
        Assert.Equal([theirs.FormKey], asked);
    }

    [Fact]
    public void A_placed_object_has_its_base_objects_values_and_scripts()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        Write(data, Main, Script(Main, "ObjectReference", [Auto("Need", "Keyword", mandatory: true), Auto("Other", Main)]));
        FormKey door = default, bare = default;
        void Under(StarfieldMod m)
        {
            Mutagen.Bethesda.Starfield.Activator Add(string name, params ScriptEntry[] scripts)
            {
                var a = m.Activators.AddNew(name);
                a.VirtualMachineAdapter = new VirtualMachineAdapter();
                a.VirtualMachineAdapter.Scripts.AddRange(scripts);
                return a;
            }
            door = Add("SFM_Door", Entry(Main, Obj("Need", m.Keywords.AddNew("SFM_Key").FormKey))).FormKey;
            bare = Add("SFM_Bare").FormKey;
        }
        List<Finding> Place(Func<FormKey> other) => OnMaster(s, Under, (m, _) =>
        {
            PlacedObject At(FormKey b)
            {
                var o = new PlacedObject(m);
                o.Base.SetTo(b);
                return o;
            }
            var target = At(other());
            var one = At(door);
            one.VirtualMachineAdapter = new VirtualMachineAdapter();
            one.VirtualMachineAdapter.Scripts.Add(Entry(Main, Obj("Other", target.FormKey)));
            var cell = new Cell(m) { EditorID = "SFM_Cell" };
            cell.Temporary.Add(one);
            cell.Temporary.Add(target);
            m.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
        });
        Assert.Empty(Place(() => door));
        var f = Assert.Single(Place(() => bare));
        Assert.Equal("ERROR", f.Severity);
        Assert.Contains("(REFR), which has no script of that type", f.Text);
    }

    // ---- release and triage run it too; --no-assets skips it ----

    [Fact]
    public void Release_reports_it_and_no_assets_skips_it()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        ReleaseNeedsTests.Write(data, "Starfield.esm", (_, _) => { });
        var pkg = s.Sub("RnProp");
        ReleaseNeedsTests.Write(pkg, "RnProp.esm", (m, _) => AddItem(m, "SFM_Item", Entry(Main, Obj("Prop", m.Globals.AddNew("SFM_Glob").FormKey), new ScriptIntProperty { Name = "Gone" })));
        Write(pkg, Main, Script(Main, "MiscObject", [Auto("Prop", "Keyword")]));
        var f = ReleaseNeeds.Run(ReleaseNeedsTests.Context(s, pkg, data, null)).Where(x => x.Text.Contains($"[{Rule}]")).ToList();
        Assert.Equal(Level.Problem, Assert.Single(f, x => x.Text.Contains("Prop is declared Keyword")).Level);
        Assert.Single(f, x => x.Text.Contains("value out: Gone"));

        var o = new Options { Plugin = Path.Combine(pkg, "RnProp.esm"), DataDir = data, MastersDirs = [pkg] };
        Assert.Equal(2, Of(Checker.Run(o)).Count);
        o.NoAssets = true;
        Assert.Empty(Of(Checker.Run(o)));
    }
}
