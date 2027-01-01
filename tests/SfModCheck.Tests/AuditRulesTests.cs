// The five check rules of 0.43.0 (line-group, undoes-official, listens-after-end, waits-for-alias, never-completed). Each is for a fault that was
// found in a mod by reading it. The tests use made-up plugins and made-up scripts built byte by byte (PexBytes), in the shape of those.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class AuditRulesTests
{
    /// <summary>Made-up names of the official pattern: the plugin that has the records, and a later one that changes them.</summary>
    internal const string First = "SFBGSFFE.esm", Later = "SFBGSFFF.esm";
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    internal static T Master<T>(World w, string file, Func<StarfieldMod, T> fill, Action<StarfieldMod>? header = null)
    {
        var m = Plugin.New(file, PluginStyle.Full, "test", "made-up master");
        var made = fill(m);
        header?.Invoke(m);
        PluginWriter.Write(m, w.Dir, w.Game, NoGap);
        w.Game.Open(file);
        return made;
    }

    internal static List<string> Texts(Result r, string rule, string severity = "WARNING")
    {
        Assert.DoesNotContain(r.Findings, f => f.Check == "read");   // a rule that stopped says so there
        Assert.False(r.CannotCheckLinks);
        return r.Findings.Where(f => f.Check == rule && f.Severity == severity).Select(f => f.Text).ToList();
    }

    internal static void Write(World w, string name, string parent, PFn[] fns, (string, string, PV)[]? vars = null, PProp[]? props = null)
    {
        var path = Path.Combine([w.Dir, "Scripts", .. name.Split(':')]) + ".pex";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, PexBytes.Build([new PObj(name, parent, Vars: vars, Props: props, States: [("", fns)])]));
    }

    internal static ScriptEntry Script(string name, params (string Name, FormKey To)[] props)
    {
        var e = new ScriptEntry { Name = name };
        foreach (var (p, to) in props) e.Properties.Add(new ScriptObjectProperty { Name = p, Object = to.ToLink<IStarfieldMajorRecordGetter>(), Alias = -1 });
        return e;
    }

    internal static PIns Op(string name, params PV[] args) => new((byte)Array.FindIndex(Pex.Opcodes, o => o.Name == name), args);
    internal static PIns CallOn(string on, string function, string into = "::temp0", params PV[] args) => PIns.CallMethod(function, on, into, args);

    // ---- line-group ----

    const string Group = "line-group";

    static DialogTopic Topic(StarfieldMod m, Quest q, string id)
    {
        var t = new DialogTopic(m) { EditorID = id, Quest = q.ToLink<IQuestGetter>() };
        q.DialogTopics.Add(t);
        return t;
    }

    static DialogResponses Line(StarfieldMod m, DialogTopic t, string id, FormKey? group = null)
    {
        var l = new DialogResponses(m) { EditorID = id };
        if (group is { } g) l.DialogGroup.SetTo(g);
        t.Responses.Add(l);
        return l;
    }

    [Fact]
    public void A_line_whose_group_is_in_another_topic_is_an_error()
    {
        using var w = new World();
        var r = w.Check(w.Build("group", m =>
        {
            var q = m.Quests.AddNew("AR_Quest");
            var (here, there) = (Topic(m, q, "AR_Here"), Topic(m, q, "AR_There"));
            var (near, far) = (Line(m, here, "AR_Near"), Line(m, there, "AR_Far"));
            Line(m, here, "AR_Good", near.FormKey);
            near.DialogGroup.SetTo(near.FormKey);   // the line that heads the group may name itself
            Line(m, here, "AR_Bad", far.FormKey);
        }));
        var text = Assert.Single(Texts(r, Group, "ERROR"));
        Assert.StartsWith("AR_Bad ", text);
        Assert.Contains("in topic AR_Here ", text);
        Assert.Contains("belongs to another topic (", text);
    }

    [Fact]
    public void A_group_in_a_master_counts_by_the_topic_it_has_there()
    {
        using var w = new World();
        var (quest, topic, other, head) = Master(w, "ArMaster.esm", m =>
        {
            var q = m.Quests.AddNew("AM_Quest");
            var (t, o) = (Topic(m, q, "AM_Topic"), Topic(m, q, "AM_Other"));
            return (q.FormKey, t.FormKey, o.FormKey, Line(m, t, "AM_Head").FormKey);
        });
        var r = w.Check(w.Build("masters", m =>
        {
            var q = new Quest(quest, StarfieldRelease.Starfield) { EditorID = "AM_Quest" };
            m.Quests.Add(q);
            foreach (var (key, id) in new[] { (topic, "AM_Topic"), (other, "AM_Other") })
            {
                var t = new DialogTopic(key, StarfieldRelease.Starfield) { EditorID = id, Quest = quest.ToLink<IQuestGetter>() };
                q.DialogTopics.Add(t);
                Line(m, t, "AR_In_" + id, head);
            }
        }));
        Assert.StartsWith("AR_In_AM_Other ", Assert.Single(Texts(r, Group, "ERROR")));
    }

    [Fact]
    public void A_group_that_does_not_exist_is_the_links_error_only()
    {
        using var w = new World();
        var r = w.Check(w.Build("nogroup", m => Line(m, Topic(m, m.Quests.AddNew("AR_Quest"), "AR_Topic"), "AR_Line", new FormKey(m.ModKey, 0xFF0))));
        Expect.Finding(r, "ERROR", "links", "000FF0");
        Assert.Empty(Texts(r, Group, "ERROR"));
    }

    // ---- undoes-official ----

    const string Undoes = "undoes-official";

    static MiscItem Misc(FormKey key, string id, float weight, string? name = null) => new(key, StarfieldRelease.Starfield) { EditorID = id, Weight = weight, Name = name };

    /// <summary>A record with weight 1 in the first plugin and weight 2 in the later one, and what check says of a mod's copy.</summary>
    static Result Undoing(World w, Action<MiscItem> mine, Action<MiscItem>? first = null, Action<MiscItem>? later = null, string firstName = First, string laterName = Later, bool laterIsMaster = true, Action<StarfieldMod>? laterHeader = null)
    {
        var key = Master(w, firstName, m => { var r = m.MiscItems.AddNew("AR_Cup"); r.Weight = 1; first?.Invoke(r); return r.FormKey; });
        var theirs = Master(w, laterName, m =>
        {
            var r = Misc(key, "AR_Cup", 2);
            later?.Invoke(r);
            m.MiscItems.Add(r);
            return m.Keywords.AddNew("AL_Keyword").FormKey;
        }, laterHeader);
        foreach (var f in Directory.GetFiles(w.Dir, "*STRINGS", SearchOption.AllDirectories)) File.Delete(f);
        return w.Check(w.Build("undoes", m =>
        {
            var r = Misc(key, "AR_Cup", 1);
            mine(r);
            m.MiscItems.Add(r);
            if (laterIsMaster) m.FormLists.AddNew("AR_List").Items.Add(theirs.ToLink<IStarfieldMajorRecordGetter>());
        }));
    }

    [Fact]
    public void An_override_with_the_value_from_before_an_official_change_is_warned()
    {
        using var w = new World();
        var text = Assert.Single(Texts(Undoing(w, _ => { }), Undoes));
        Assert.StartsWith("AR_Cup ", text);
        Assert.Contains($"puts back a value that a later plugin of the game changed: Weight is 1 here, and 2 in {Later}", text);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void An_override_with_the_latest_value_or_its_own_is_fine(float weight)
    {
        using var w = new World();
        Assert.Empty(Texts(Undoing(w, r => r.Weight = weight), Undoes));
    }

    [Fact]
    public void An_official_plugin_that_is_no_master_is_read_from_the_Data_folder()
    {
        using var w = new World();
        var r = Undoing(w, _ => { }, firstName: "Starfield.esm", laterName: "SFBGS003.esm", laterIsMaster: false);
        Assert.Contains("Weight is 1 here, and 2 in SFBGS003.esm", Assert.Single(Texts(r, Undoes)));
        // and the ones that aren't there are named, without that one
        var note = Assert.Single(Texts(r, Undoes, "NOTE"));
        Assert.Contains("overrides not compared with ShatteredSpace.esm", note);
        Assert.DoesNotContain("SFBGS003.esm", note);
    }

    [Fact]
    public void A_plugin_without_an_override_of_an_official_record_gets_no_note()
    {
        using var w = new World();
        Expect.No(w.Check(w.Build("none")), Undoes);
        // nor does one that only changes another mod's record
        Expect.No(w.Check(w.Build("mods", m => m.Keywords.Add(new Keyword(w.FullKw, StarfieldRelease.Starfield) { EditorID = "TF_Keyword", Notes = "x" }))), Undoes);
    }

    [Theory]
    [InlineData(2, "Weight is 3 here, and 2 in SFBGS003.esm")]
    [InlineData(1, "Weight is 3 here, and 1 in SFBGS003.esm")]   // the last one puts the first value back, so a mod with that one is right
    public void Official_plugins_count_in_the_games_order_whether_masters_or_not(float last, string older)
    {
        using var w = new World();
        var key = Master(w, "Starfield.esm", m => { var r = m.MiscItems.AddNew("AR_Cup"); r.Weight = 1; return r.FormKey; });
        void Later(string file, float weight, bool open)
        {
            var m = Plugin.New(file, PluginStyle.Full, "test", "made-up update");
            m.MiscItems.Add(Misc(key, "AR_Cup", weight));
            m.Keywords.AddNew("AL_Keyword");
            PluginWriter.Write(m, w.Dir, w.Game, NoGap);
            if (open) w.Game.Open(file);
        }
        Later("SFBGS050.esm", 3, false);   // the game loads it first, and the mod doesn't have it as a master
        Later("SFBGS003.esm", last, true);
        string Mod(string file, float weight) => w.Build(file, m =>
        {
            m.MiscItems.Add(Misc(key, "AR_Cup", weight));
            m.FormLists.AddNew("AR_List").Items.Add(new FormKey("SFBGS003.esm", 0x800).ToLink<IStarfieldMajorRecordGetter>());
        });
        Assert.Empty(Texts(w.Check(Mod("latest", last)), Undoes));
        Assert.Contains(older, Assert.Single(Texts(w.Check(Mod("older", 3)), Undoes)));
    }

    [Fact]
    public void A_harmless_field_is_left_out_and_a_change_of_order_is_none()
    {
        using var w = new World();
        FormKey a = w.FullKw, b = w.FullEmotion;
        ExtendedList<IFormLinkGetter<IKeywordGetter>> Keywords(params FormKey[] keys) => [.. keys.Select(k => k.ToLink<IKeywordGetter>())];
        Assert.Empty(Texts(Undoing(w, r => { r.Weight = 2; r.EditorID = "AR_Cup"; r.Keywords = Keywords(a, b); },
            first: r => r.Keywords = Keywords(a, b), later: r => { r.EditorID = "AR_CupNew"; r.Keywords = Keywords(b, a); }), Undoes));
    }

    [Fact]
    public void A_list_says_what_was_changed_in_it()
    {
        using var w = new World();
        FormKey a = w.FullKw, b = w.FullEmotion;
        var text = Assert.Single(Texts(Undoing(w, r => { r.Weight = 2; r.Keywords = [a.ToLink<IKeywordGetter>()]; },
            first: r => r.Keywords = [a.ToLink<IKeywordGetter>()], later: r => r.Keywords = [a.ToLink<IKeywordGetter>(), b.ToLink<IKeywordGetter>()]), Undoes));
        Assert.Contains($"Keywords is as it was before {Later}, which adds an entry ({b})", text);
    }

    [Theory]
    [InlineData(false, "Components is nothing here, and CityMapsUsageComponent in ")]
    [InlineData(true, "Components is KeywordFormComponent here, and KeywordFormComponent, CityMapsUsageComponent in ")]
    public void Components_are_shown_by_their_names(bool keywords, string says)
    {
        using var w = new World();
        void Fill(MiscItem r, bool maps)
        {
            r.Weight = 1;
            if (keywords) r.Components.Add(new KeywordFormComponent());
            if (maps) r.Components.Add(new CityMapsUsageComponent { MOD2 = new byte[] { 67, 105, 116, 121 } });
        }
        Assert.Contains(says, Assert.Single(Texts(Undoing(w, r => Fill(r, false), r => Fill(r, false), r => Fill(r, true)), Undoes)));
    }

    [Fact]
    public void Components_that_only_changed_places_are_no_change()
    {
        using var w = new World();
        void Fill(MiscItem r, bool mapsFirst)
        {
            r.Weight = 2;
            AComponent[] parts = [new KeywordFormComponent(), new CityMapsUsageComponent { MOD2 = new byte[] { 67, 105, 116, 121 } }];
            r.Components.AddRange(mapsFirst ? parts.Reverse() : parts);
        }
        Assert.Empty(Texts(Undoing(w, r => Fill(r, false), r => Fill(r, false), r => Fill(r, true)), Undoes));
    }

    [Fact]
    public void Two_long_values_that_look_the_same_when_cut_are_not_printed_twice()
    {
        using var w = new World();
        var start = new string('a', 120);
        var text = Assert.Single(Texts(Undoing(w, r => { r.Weight = 2; r.Name = start + "1"; }, first: r => r.Name = start + "1", later: r => r.Name = start + "2"), Undoes));
        Assert.Contains($"changed: Name is as it was before {Later}, which changes it", text);
    }

    [Fact]
    public void Flags_are_shown_by_their_number_and_a_cells_own_bookkeeping_is_left_out()
    {
        using var w = new World();
        static Cell Cell(FormKey key, Cell.Flag flags) => new(key, StarfieldRelease.Starfield) { EditorID = "AR_Cell", Flags = flags };
        static void Add(StarfieldMod m, Cell c) => m.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { c } } } });
        var inside = Mutagen.Bethesda.Starfield.Cell.Flag.IsInteriorCell;
        var (cell, placed) = Master(w, First, m =>
        {
            var c = new Cell(m) { EditorID = "AR_Cell", Flags = inside };
            var p = new PlacedObject(m) { EditorID = "AR_Ref", Scale = 1.5f };
            c.Temporary.Add(p);
            Add(m, c);
            return (c.FormKey, p.FormKey);
        });
        var kw = Master(w, Later, m =>
        {
            var c = Cell(cell, inside | (Cell.Flag)0x80000);
            c.Temporary.Add(new PlacedObject(placed, StarfieldRelease.Starfield) { EditorID = "AR_Ref", Scale = 2.5f, Layer = m.Layers.AddNew("AL_Layer").ToNullableLink<ILayerGetter>() });
            Add(m, c);
            return m.Keywords.AddNew("AL_Keyword").FormKey;
        });
        var texts = Texts(w.Check(w.Build("cell", m =>
        {
            var c = Cell(cell, inside);
            c.Temporary.Add(new PlacedObject(placed, StarfieldRelease.Starfield) { EditorID = "AR_Ref", Scale = 1.5f });
            Add(m, c);
            m.FormLists.AddNew("AR_List").Items.Add(kw.ToLink<IStarfieldMajorRecordGetter>());
        })), Undoes);
        Assert.Equal(2, texts.Count);
        Assert.Contains($"Flags is 0x00000001 (IsInteriorCell) here, and 0x00080001 in {Later}", Assert.Single(texts, t => t.StartsWith("AR_Cell ")));
        // what stands in the cell is found through it; its layer isn't counted
        Assert.Contains($"puts back a value that a later plugin of the game changed: Scale is 1.5 here, and 2.5 in {Later}", Assert.Single(texts, t => t.StartsWith("AR_Ref ")));
    }

    [Fact]
    public void A_locations_own_lists_are_left_out()
    {
        using var w = new World();
        var key = Master(w, First, m => m.Locations.AddNew("AR_Town").FormKey);
        var kw = Master(w, Later, m =>
        {
            m.Locations.Add(new Location(key, StarfieldRelease.Starfield) { EditorID = "AR_Town", AddedInitiallyDisabledReferences = [key.ToLink<IPlacedGetter>()] });
            return m.Keywords.AddNew("AL_Keyword").FormKey;
        });
        Assert.Empty(Texts(w.Check(w.Build("town", m =>
        {
            m.Locations.Add(new Location(key, StarfieldRelease.Starfield) { EditorID = "AR_Town" });
            m.FormLists.AddNew("AR_List").Items.Add(kw.ToLink<IStarfieldMajorRecordGetter>());
        })), Undoes));
    }

    [Fact]
    public void Texts_whose_files_are_missing_are_left_out_and_said_once()
    {
        using var w = new World();
        // the later plugin says it is localized, and has no string files: the name reads as no text at all
        var r = Undoing(w, r => { r.Weight = 1; r.Name = "Cup"; }, first: r => r.Name = "Cup", later: r => r.Name = "Cup", laterHeader: m => m.UsingLocalization = true);
        var texts = Texts(r, Undoes);
        Assert.Contains("changed: Weight is 1 here, and 2 in", Assert.Single(texts, t => t.StartsWith("AR_Cup ")));
        Assert.StartsWith($"{Later}: its texts were not compared: it is localized and its string files weren't found. They belong in Strings\\SFBGSFFF_en.STRINGS", Assert.Single(texts, t => !t.StartsWith("AR_Cup ")));
    }

    /// <summary>A hint says how to put a finding right. A NOTE only says what wasn't checked, so a check with nothing but NOTEs gets none.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_check_with_only_notes_gets_no_hint(bool undone)
    {
        using var game = new PatchLinksTests.Game();
        game.Mod("Starfield.esm", PluginStyle.Full, b => { b.Fill(1); var r = b.Mod.MiscItems.AddNew("AR_Cup"); r.Weight = 1; });
        var key = new FormKey("Starfield.esm", 0x801);
        if (undone) game.Mod("SFBGS003.esm", PluginStyle.Full, b => b.Mod.MiscItems.Add(Misc(key, "AR_Cup", 2)), ["Starfield.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b => { var r = Misc(key, "AR_Cup", 1); r.Value = 5; b.Mod.MiscItems.Add(r); }, ["Starfield.esm"]);
        var (_, stdout, stderr) = ExeTests.RunSplit("check", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--no-assets");
        Assert.True(stdout.Contains("NOTE [undoes-official] overrides not compared with "), stdout + stderr);
        Assert.Equal(undone, stdout.Contains("WARNING [undoes-official] AR_Cup "));
        Assert.Equal(undone, stdout.Contains("HINT [undoes-official] If a finding says that a record puts a value back, "));
        Assert.Equal(undone, stdout.Contains("HINT [undoes-official]"));
    }

    [Fact]
    public void The_updates_are_in_the_games_order_and_load_before_every_mod()
    {
        Assert.All(UndoesOfficial.Updates, u => Assert.True(LoadOrderSetup.PlaceOf(u) < LoadOrderSetup.PlaceOf("MyMod.esm"), u));
        Assert.Equal(UndoesOfficial.Updates, UndoesOfficial.Updates.OrderBy(LoadOrderSetup.PlaceOf));
    }

    // ---- listens-after-end ----

    const string Listens = "listens-after-end";

    static PFn Remote(string type, string ev, params PIns[] code) => new($"::remote_{type}_{ev}", Params: [("akSender", type)], Locals: [("::temp0", "Bool"), ("::temp1", "Bool")], Code: code);
    static PIns Register(string ev, string call = "RegisterForRemoteEvent") => CallOn("self", call, "::temp0", PV.Id("Ship"), PV.Str(ev));
    static readonly PFn Begin = new("Begin", Locals: [("::temp0", "Bool")], Code: [PIns.Assign("StandIn", PV.Id("Ship")), Register("OnUndock")]);
    static readonly PFn End = new("End", Code: [PIns.Assign("StandIn", PV.None)]);
    /// <summary>"If StandIn == None, Return"</summary>
    static readonly PIns[] IfGone = [Op("cmp_eq", PV.Id("::temp1"), PV.Id("StandIn"), PV.None), Op("jmpf", PV.Id("::temp1"), PV.Int(3)), PIns.Return(PV.None), Op("jmp", PV.Int(1))];
    static readonly PIns Work = CallOn("Ship", "Enable");
    static readonly PFn Handler = Remote("ObjectReference", "OnUndock", [.. IfGone, Work]);

    static List<string> Kept(PFn[] fns, string parent = "Quest", PFn[]? parentHas = null, bool parentThere = true)
    {
        using var w = new World();
        if (parentThere) Write(w, parent, "", parentHas ?? []);
        Write(w, "SFM:Ends", parent, fns, [("StandIn", "ObjectReference", PV.None), ("Ship", "ObjectReference", PV.None)]);
        return Texts(w.Check(w.Build("ends", m => m.Quests.AddNew("AR_EndsQuest").VirtualMachineAdapter = new QuestAdapter { Scripts = [Script("SFM:Ends")] })), Listens);
    }

    [Fact]
    public void A_script_that_keeps_its_event_after_it_ended_is_warned()
    {
        var text = Assert.Single(Kept([Begin, End, Handler]));
        Assert.StartsWith("script SFM:Ends (on AR_EndsQuest ", text);
        Assert.Contains("Begin registers for OnUndock and nothing unregisters it, but its handler returns at once when StandIn is empty, and End empties it", text);
    }

    [Fact]
    public void The_test_may_be_in_a_function_that_the_handler_calls_and_may_ask_another_one()
    {
        // Function LetFollow(): If !Active() Return; and Bool Function Active(): Return StandIn != None
        PFn active = new("Active", "Bool", Locals: [("::temp1", "Bool")], Code: [Op("cmp_eq", PV.Id("::temp1"), PV.Id("StandIn"), PV.None), Op("not", PV.Id("::temp1"), PV.Id("::temp1")), PIns.Return(PV.Id("::temp1"))]);
        PFn follow = new("LetFollow", Locals: [("::temp0", "Bool"), ("::temp1", "Bool")],
            Code: [CallOn("self", "Active", "::temp1"), Op("jmpt", PV.Id("::temp1"), PV.Int(3)), PIns.Return(PV.None), Op("jmp", PV.Int(1)), Work]);
        Assert.Contains("but LetFollow returns at once when StandIn is empty", Assert.Single(Kept([Begin, End, active, follow, Remote("ObjectReference", "OnUndock", CallOn("self", "LetFollow", "::NoneVar"))])));
    }

    [Fact]
    public void A_custom_event_is_named_without_its_script()
    {
        PFn begin = new("Begin", Locals: [("::temp0", "Bool")], Code: [PIns.Assign("StandIn", PV.Id("Ship")), Register("sq_ships_ShipChanged", "RegisterForCustomEvent")]);
        Assert.Contains("registers for ShipChanged and", Assert.Single(Kept([begin, End, Remote("SQ_Ships", "ShipChanged", [.. IfGone, Work])])));
    }

    /// <summary>Each script that is right, by the reason. The theory gets the reason only, because a test runner can't list a case by its script.</summary>
    static IEnumerable<(string Why, PFn[] Script)> RightScripts()
    {
        PFn unregister = new("End", Locals: [("::temp0", "Bool")], Code: [PIns.Assign("StandIn", PV.None), Register("OnUndock", "UnregisterForRemoteEvent")]);
        PFn unregisterAll = new("End", Locals: [("::temp0", "Bool")], Code: [PIns.Assign("StandIn", PV.None), CallOn("self", "UnregisterForAllEvents")]);
        yield return ("it unregisters", [Begin, unregister, Handler]);
        yield return ("it unregisters everything", [Begin, unregisterAll, Handler]);
        yield return ("the handler does nothing at all", [Begin, End, Remote("ObjectReference", "OnUndock", IfGone)]);
        yield return ("nothing empties the variable", [Begin, Handler]);
        yield return ("the handler works first", [Begin, End, Remote("ObjectReference", "OnUndock", [Work, .. IfGone, Work])]);
        yield return ("the handler also works without it", [Begin, End, Remote("ObjectReference", "OnUndock", Op("cmp_eq", PV.Id("::temp1"), PV.Id("StandIn"), PV.None), Op("jmpf", PV.Id("::temp1"), PV.Int(2)), Work, Work)]);
        yield return ("it only pauses", [Begin, End, new PFn("Resume", Code: [PIns.Assign("StandIn", PV.Id("Ship"))]), Handler]);
        // the variable is a state of the work, filled while the script listens
        yield return ("it is filled later", [new PFn("Begin", Locals: [("::temp0", "Bool")], Code: [Register("OnUndock")]), new PFn("Later", Code: [PIns.Assign("StandIn", PV.Id("Ship"))]), End, Handler]);
    }

    public static TheoryData<string> Reasons => [.. RightScripts().Select(s => s.Why)];

    [Theory]
    [MemberData(nameof(Reasons))]
    public void A_script_that_listens_for_a_reason_is_fine(string why) => Assert.Empty(Kept(RightScripts().Single(s => s.Why == why).Script));

    [Fact]
    public void A_parent_may_unregister_and_one_that_cannot_be_read_says_nothing()
    {
        PFn cleanup = new("Cleanup", Locals: [("::temp0", "Bool")], Code: [Register("OnUndock", "UnregisterForRemoteEvent")]);
        Assert.Empty(Kept([Begin, End, Handler], "SFM:EndsParent", [cleanup]));
        Assert.Empty(Kept([Begin, End, Handler], "SFM:EndsParent", parentThere: false));
        Assert.Single(Kept([Begin, End, Handler], "SFM:EndsParent", []));
    }

    // ---- waits-for-alias ----

    const string Waits = "waits-for-alias";
    const AQuestAlias.Flag Optional = AQuestAlias.Flag.Optional;

    static List<string> Waiting(AQuestAlias.Flag theirs, AQuestAlias.Flag mine, Quest.Flag starts = Quest.Flag.StartGameEnabled, int asked = 4, bool location = false)
    {
        using var w = new World();
        var ships = Master(w, First, m =>
        {
            var q = m.Quests.AddNew("AR_Ships");
            (q.Aliases ??= []).Add(location ? new QuestLocationAlias { ID = 4, Name = "HomeShip", Flags = theirs } : new QuestReferenceAlias { ID = 4, Name = "HomeShip", Flags = theirs });
            return q.FormKey;
        });
        return Texts(w.Check(w.Build("waits", m =>
        {
            var q = m.Quests.AddNew("AR_Traffic");
            q.Data = new QuestData { Flags = starts };
            (q.Aliases ??= []).Add(location
                ? new QuestLocationAlias { ID = 7, Name = "Ship", Flags = mine, ExternalAliasLocation = new ExternalAliasLocation { Quest = ships.ToNullableLink<IQuestGetter>(), AliasID = asked } }
                : new QuestReferenceAlias { ID = 7, Name = "Ship", Flags = mine, External = new ExternalAliasReference { Quest = ships.ToNullableLink<IQuestGetter>(), AliasID = asked } });
        })), Waits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_quest_that_starts_with_the_game_and_needs_an_optional_alias_is_warned(bool location)
    {
        var text = Assert.Single(Waiting(Optional, 0, location: location));
        Assert.StartsWith("AR_Traffic ", text);
        Assert.Contains("its alias 7 (Ship) has to be filled from alias 4 (HomeShip) of AR_Ships ", text);
    }

    [Fact]
    public void An_alias_that_can_wait_is_fine()
    {
        Assert.Empty(Waiting(Optional, Optional));
        Assert.Empty(Waiting(0, 0));
        Assert.Empty(Waiting(Optional, 0, starts: 0));
        Assert.Empty(Waiting(Optional, 0, asked: 5));   // no such alias: the alias check's matter
    }

    /// <summary>The game's own quest waits like this, and a mod's copy of it isn't to blame; a copy that made the alias required, or that starts with the game only now, is.</summary>
    [Theory]
    [InlineData(false, Quest.Flag.StartGameEnabled, 4, 0)]
    [InlineData(true, Quest.Flag.StartGameEnabled, 4, 1)]
    [InlineData(false, default(Quest.Flag), 4, 1)]
    [InlineData(false, Quest.Flag.StartGameEnabled, 5, 1)]
    [InlineData(false, Quest.Flag.StartGameEnabled, 4, 1, 8)]
    [InlineData(false, Quest.Flag.StartGameEnabled, 4, 1, 7, "AR_Others")]
    public void An_alias_that_waits_in_the_masters_copy_too_is_left_out(bool optional, Quest.Flag started, int from, int hits, uint id = 7, string of = "AR_Ships")
    {
        using var w = new World();
        static void Fill(Quest q, FormKey ships, AQuestAlias.Flag flags, Quest.Flag starts, int from, uint id = 7)
        {
            q.Data = new QuestData { Flags = starts };
            (q.Aliases ??= []).Add(new QuestReferenceAlias { ID = id, Name = "Ship", Flags = flags, External = new ExternalAliasReference { Quest = ships.ToNullableLink<IQuestGetter>(), AliasID = from } });
        }
        var (ships, traffic) = Master(w, First, m =>
        {
            var (q, others) = (m.Quests.AddNew("AR_Ships"), m.Quests.AddNew("AR_Others"));
            foreach (var s in new[] { q, others })
                (s.Aliases ??= []).AddRange([new QuestReferenceAlias { ID = 4, Name = "HomeShip", Flags = Optional }, new QuestReferenceAlias { ID = 5, Name = "OtherShip", Flags = Optional }]);
            var t = m.Quests.AddNew("AR_Traffic");
            Fill(t, (of == "AR_Ships" ? q : others).FormKey, optional ? Optional : 0, started, from, id);
            return (q.FormKey, t.FormKey);
        });
        Assert.Equal(hits, Texts(w.Check(w.Build("waits", m =>
        {
            var q = new Quest(traffic, StarfieldRelease.Starfield) { EditorID = "AR_Traffic" };
            Fill(q, ships, 0, Quest.Flag.StartGameEnabled, 4);
            m.Quests.Add(q);
        })), Waits).Count);
    }

    [Fact]
    public void A_quest_without_any_alias_does_not_stop_the_check()
    {
        using var w = new World();
        Assert.Empty(Texts(w.Check(w.Build("noaliases", m => m.Quests.AddNew("AR_Plain").Data = new QuestData { Flags = Quest.Flag.StartGameEnabled })), Waits));
    }

    // ---- never-completed ----

    const string Never = "never-completed";

    static readonly (string, string, PV)[] QVar = [("::Q_var", "Quest", PV.None)];
    static readonly PProp[] QProp = [new PProp("Q", "Quest", AutoVar: "::Q_var")];
    static readonly PFn Ask = new("HasBegun", "Bool", Locals: [("::temp0", "Bool")], Code: [CallOn("::Q_var", "IsCompleted"), PIns.Return(PV.Id("::temp0"))]);

    /// <summary>A quest in a master, and a script of the plugin on its own quest that has the functions given and the master's quest in its property Q.</summary>
    static List<string> Asking(PFn[] fns, bool completes = false, PFn[]? own = null, PFn[]? other = null, bool othersScript = true, bool unreadScript = false)
    {
        using var w = new World();
        Write(w, "Quest", "", []);
        var asked = Master(w, "ArMaster.esm", m =>
        {
            var q = m.Quests.AddNew("AM_Ship");
            q.Stages.Add(new QuestStage { Index = 10 });
            q.Stages.Add(new QuestStage { Index = 90, LogEntries = [new QuestLogEntry { Flags = completes ? QuestLogEntry.Flag.CompleteQuest : 0 }] });
            if (own != null) q.VirtualMachineAdapter = new QuestAdapter { Scripts = [Script("SFM:Own")] };
            if (other != null) m.Quests.AddNew("AM_Next").VirtualMachineAdapter = new QuestAdapter { Script = Script("SFM:Next", ("Q", q.FormKey)) };
            return q.FormKey;
        });
        if (own != null) Write(w, "SFM:Own", "Quest", own);
        if (other != null && othersScript) Write(w, "SFM:Next", "Quest", other, QVar, QProp);
        Write(w, "SFM:Asks", "Quest", fns, QVar, QProp);
        return Texts(w.Check(w.Build("asks", m => m.Quests.AddNew("AR_Control").VirtualMachineAdapter = new QuestAdapter { Scripts = [Script("SFM:Asks", ("Q", asked)), .. unreadScript ? [Script("SFM:NotThere")] : Array.Empty<ScriptEntry>()] })), Never);
    }

    static PFn Complete(string on) => new("Finish", Code: [CallOn(on, "CompleteQuest", "::NoneVar")]);

    [Fact]
    public void A_question_about_a_quest_that_nothing_completes_is_warned()
    {
        var text = Assert.Single(Asking([Ask]));
        Assert.StartsWith("script SFM:Asks (HasBegun) asks whether AM_Ship ", text);
        Assert.Contains("none of its 2 stages has the flag \"Complete Quest\"", text);
    }

    [Fact]
    public void A_quest_that_something_completes_is_fine()
    {
        Assert.Empty(Asking([Ask], completes: true));
        Assert.Empty(Asking([Ask, Complete("::Q_var")]));
        Assert.Empty(Asking([Ask], own: [Complete("self")]));
        Assert.Empty(Asking([Ask], other: [Complete("::Q_var")]));
    }

    [Fact]
    public void Nothing_is_said_when_it_cannot_be_told()
    {
        // CompleteQuest on a quest that isn't known, a script that can't be read, and a function that has another way to tell
        Assert.Empty(Asking([Ask, new PFn("Finish", Params: [("akQuest", "Quest")], Code: [CallOn("akQuest", "CompleteQuest", "::NoneVar")])]));
        Assert.Empty(Asking([Ask], other: [], othersScript: false));
        Assert.Empty(Asking([Ask], unreadScript: true));   // the plugin's own
        Assert.Empty(Asking([new PFn("HasBegun", "Bool", Locals: [("::temp0", "Bool"), ("::temp1", "Int")],
            Code: [CallOn("::Q_var", "IsCompleted"), CallOn("::Q_var", "GetStage", "::temp1"), PIns.Return(PV.Id("::temp0"))])]));
        // a quest that completes itself is not that
        Assert.Single(Asking([Ask, Complete("self")]));
        // and both sides of it: another function's stage says nothing for this one, and another quest's script that is read and doesn't complete it
        Assert.Single(Asking([Ask, new PFn("Other", Locals: [("::temp1", "Int")], Code: [CallOn("::Q_var", "GetStage", "::temp1")])], other: []));
    }

    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "script SFM:AsksMore (HasBegun) asks")]
    [InlineData(true, "script SFM:Asks (HasBegun) asks", "AM_Other")]   // the plugin makes the same script ask about another quest
    public void A_question_that_the_masters_copy_of_the_record_asks_too_is_left_out(bool same, string starts, string about = "AM_Ship")
    {
        using var w = new World();
        Write(w, "Quest", "", []);
        foreach (var script in new[] { "SFM:Asks", "SFM:AsksMore" }) Write(w, script, "Quest", [Ask], QVar, QProp);
        var (asked, control) = Master(w, "ArMaster.esm", m =>
        {
            var (ship, other, asks) = (m.Quests.AddNew("AM_Ship"), m.Quests.AddNew("AM_Other"), m.Quests.AddNew("AM_Control"));
            asks.VirtualMachineAdapter = new QuestAdapter { Scripts = [Script("sfm:asks", ("Q", ship.FormKey))] };
            return ((about == "AM_Ship" ? ship : other).FormKey, asks.FormKey);
        });
        var texts = Texts(w.Check(w.Build("asks", m => m.Quests.Add(new Quest(control, StarfieldRelease.Starfield)
            { EditorID = "AM_Control", VirtualMachineAdapter = new QuestAdapter { Scripts = [Script("SFM:Asks", ("Q", asked)), .. same ? Array.Empty<ScriptEntry>() : [Script("SFM:AsksMore", ("Q", asked))]] } }))), Never);
        Assert.Equal(starts == "" ? 0 : 1, texts.Count);
        Assert.All(texts, t => Assert.StartsWith(starts, t));
    }

    [Fact]
    public void The_quest_is_followed_through_variables_and_GetOwningQuest()
    {
        using var w = new World();
        Write(w, "Quest", "", []);
        Write(w, "TopicInfo", "", []);
        // Quest q = GetOwningQuest(); q.IsCompleted()
        Write(w, "SFM:TIF_Ask", "TopicInfo", [new PFn("Fragment_End", Locals: [("::temp0", "Bool"), ("::temp1", "Quest"), ("q", "Quest")],
            Code: [CallOn("self", "GetOwningQuest", "::temp1"), PIns.Assign("q", PV.Id("::temp1")), CallOn("q", "IsCompleted")])]);
        var r = w.Check(w.Build("owning", m =>
        {
            var q = m.Quests.AddNew("AR_Owner");
            Line(m, Topic(m, q, "AR_Topic"), "AR_Line").VirtualMachineAdapter = new DialogResponsesAdapter { ScriptFragments = new ScriptFragments { Script = Script("SFM:TIF_Ask") } };
        }));
        Assert.Contains("asks whether AR_Owner ", Assert.Single(Texts(r, Never)));
    }
}
