// The rename compare (RenameDiff.cs, RenameTree.cs) on made-up plugins: an old build OldMod.esm with names in Om_ and
// script namespace Om:, and a new build NewMod.esm with Nm_ and Nm:. New in 0.38.1.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class RenameDiffTests
{
    const string OneEsm = "RdOne.esm", TwoEsm = "RdTwo.esm";
    static readonly string[] Map = ["Om_=Nm_", "Om:=Nm:", "Old Mod=New Mod"];

    sealed class Files : Sandbox
    {
        readonly GameData game;
        public readonly FormKey One, Two;

        public Files()
        {
            One = Master(OneEsm);
            Two = Master(TwoEsm);
            game = new GameData(Sub("masters"));
            game.Open(OneEsm);
            game.Open(TwoEsm);
        }

        FormKey Master(string name)
        {
            var m = Plugin.New(name, PluginStyle.Full, "test", "made-up master");
            var k = m.Keywords.AddNew(new FormKey(m.ModKey, 0x800));
            k.EditorID = Path.GetFileNameWithoutExtension(name) + "_Kw";
            using var g = new GameData(Sub("masters"));
            PluginWriter.Write(m, Sub("masters"), g, new WriteOptions { GapCheck = false, FixEffects = false });
            return k.FormKey;
        }

        public string Write(string name, Action<StarfieldMod> fill, string[]? masters = null, bool localized = false, string folder = "", PluginStyle style = PluginStyle.Light, string description = "")
        {
            var mod = Plugin.New(name, style, "test", description, localized);
            fill(mod);
            var order = (masters ?? [OneEsm, TwoEsm]).Select(m => ModKey.FromFileName(m)).ToArray();
            PluginWriter.Write(mod, Sub("mods" + folder), game, new WriteOptions { GapCheck = false, FixEffects = false, Masters = order });
            return Path.Combine(Sub("mods" + folder), name);
        }

        public RenameDiffResult Run(string a, string b, params string[] map) => RenameDiff.Run(new(a, b, n => MasterAt(n) is { } p ? RawHeader.Read(p) : null)
        {
            MasterPath = MasterAt, OldMasterPath = MasterAt,
            Map = map.Select(m => RenamePair.Parse(m, out var e) ?? throw new Exception(e)).ToList(),
        });

        string? MasterAt(string name) => Path.Combine(Sub("masters"), name) is var p && File.Exists(p) ? p : null;

        public override void Dispose() { game.Dispose(); base.Dispose(); }
    }

    static string Show(RenameDiffResult r, int max = 0) => string.Join("\n", RenameDiff.Lines(r, max)) + "\nRESULT: " + RenameDiff.Summary(r);

    static MiscItem Misc(StarfieldMod m, uint id, string? name, int value = 5, string? text = null)
    {
        var i = m.MiscItems.AddNew(new FormKey(m.ModKey, id));
        i.EditorID = name; i.Value = value; i.Name = text;
        return i;
    }

    static FormList List(StarfieldMod m, uint id, string name, params FormKey[] items)
    {
        var l = m.FormLists.AddNew(new FormKey(m.ModKey, id));
        l.EditorID = name;
        foreach (var k in items) l.Items.Add(k.ToLink<IStarfieldMajorRecordGetter>());
        return l;
    }

    static FormKey Own(StarfieldMod m, uint id) => new(m.ModKey, id);

    /// <summary>One mod with a name everywhere one can stand: EditorIDs, scripts, property names and values, a condition's
    /// record and text, a player text.</summary>
    static void Mod(StarfieldMod m, string p, string title, FormKey master, bool swap = false, int value = 5)
    {
        var list = List(m, 0x800, p + "_List", master);
        Misc(m, 0x801, p + "_Rock", value, title + " rock");
        List(m, 0x803, "Plain", master);
        var q = m.Quests.AddNew(new FormKey(m.ModKey, 0x802));
        q.EditorID = p + "_Quest";
        var props = new ScriptProperty[]
        {
            new ScriptObjectProperty { Name = p + "_List", Object = list.FormKey.ToLink<IStarfieldMajorRecordGetter>() },
            new ScriptStringProperty { Name = "Lookup", Data = m.ModKey.FileName + "|" + p + "_Rock" },
            new ScriptIntProperty { Name = "Count", Data = 3 },
        };
        if (swap) Array.Reverse(props);
        var script = new ScriptEntry { Name = p + ":MainScript" };
        script.Properties.AddRange(props);
        q.VirtualMachineAdapter = new QuestAdapter();
        q.VirtualMachineAdapter.Scripts.Add(script);
        var inList = new GetInCurrentLocationFormListConditionData();
        inList.FirstParameter.Link.SetTo(list.FormKey);
        var has = new HasKeywordConditionData();
        has.FirstParameter.Link.SetTo(master);
        foreach (var d in new ConditionData[] { inList, has }) q.DialogConditions.Add(new ConditionFloat { Data = d, ComparisonValue = 1 });
    }

    // ---- the name map ----

    [Theory]
    [InlineData("Old.esm=New.esm", RenameKind.Plugin)]
    [InlineData("Om:=Nm:", RenameKind.Namespace)]
    [InlineData("Om_=Nm_", RenameKind.Prefix)]
    [InlineData("[OLD] =[NEW] ", RenameKind.Text)]
    public void The_shape_of_a_rename_tells_its_kind(string pair, RenameKind kind)
    {
        var p = RenamePair.Parse(pair, out var error);
        Assert.Null(error);
        Assert.Equal(kind, p!.Kind);
        Assert.Equal(pair, p.ToString());
    }

    [Theory]
    [InlineData("Om_", "write OLD=NEW")]
    [InlineData("=Nm_", "write OLD=NEW")]
    [InlineData("Om_=", "write OLD=NEW")]
    [InlineData("Old.esm=New", "file extension on both sides")]
    [InlineData("Om:=Nm", "end both sides with a colon")]
    public void A_rename_that_isnt_a_pair_is_refused(string pair, string why)
    {
        Assert.Null(RenamePair.Parse(pair, out var error));
        Assert.Contains(why, error);
    }

    [Theory]
    [InlineData("Om_Rock", "Nm_Rock", false)]
    [InlineData("QF_Om_Rock_01000800", "QF_Nm_Rock_01000800", false)]
    [InlineData("LL_Om_Rock", "LL_Nm_Rock", false)]            // after an underscore, as the README says
    [InlineData("MyOm_Rock", "MyOm_Rock", false)]              // not where a name starts
    [InlineData("Om:Sub:Script", "Nm:Sub:Script", false)]
    [InlineData("say Om_ and Old Mod", "say Om_ and New Mod", true)]   // a player's text: no prefixes
    [InlineData("OLDMOD.esm|x", "NewMod.esm|x", false)]        // file names ignore case
    [InlineData("OldMod.esmx", "OldMod.esmx", false)]
    [InlineData("Patch-OldMod.esm|1", "Patch-OldMod.esm|1", false)]   // another plugin
    [InlineData("A.esm, OldMod.esm", "A.esm, NewMod.esm", false)]
    [InlineData("-OldMod.esm", "-NewMod.esm", true)]
    [InlineData("needs OldMod.esm", "needs NewMod.esm", true)]
    [InlineData("Data\\OldMod.esm", "Data\\NewMod.esm", false)]
    [InlineData("Ab_Ab_", "BejAb_BejAb_", false)]
    [InlineData("BejAb_x", "BejAb_x", false)]                   // already the new name
    [InlineData("First Second", "Second Third", false)]        // one pass: a new name is never renamed again
    public void A_text_is_renamed_once(string old, string now, bool shown)
    {
        var map = new NameMap(new[] { "Om_=Nm_", "Om:=Nm:", "Old Mod=New Mod", "OldMod.esm=NewMod.esm", "Ab_=BejAb_", "First=Second", "Second=Third" }.Select(x => RenamePair.Parse(x, out _)!));
        Assert.Equal(now, map.Apply(old, shown));
    }

    // ---- expected renames ----

    [Fact]
    public void An_expected_rename_is_no_difference()
    {
        using var f = new Files();
        // the new build also lists its masters in another order, so the stored numbers differ, and its script properties
        var r = f.Run(f.Write("OldMod.esm", m => Mod(m, "Om", "Old Mod", f.Two)), f.Write("NewMod.esm", m => Mod(m, "Nm", "New Mod", f.Two, swap: true), [TwoEsm, OneEsm]), Map);
        Assert.True(r is { Complete: true, Same: 1, NamesOnly: 3, Changed: 0, OldNames: 0, Unexpected: 0 }, Show(r));
        Assert.Contains("RESULT: 4 records compared: 1 the same, 3 with only expected renames, 0 changed", Show(r));
        Assert.Contains("MISC 000801:NewMod.esm Om_Rock -> Nm_Rock\n", Show(r));
        Assert.Contains("OldMod.esm=NewMod.esm  (plugin, from the file names): matched 1 name\n", Show(r));
        Assert.All(r.Map, m => Assert.True(m.Used > 0));
        Assert.All(r.Header.Where(h => h.Real), h => Assert.StartsWith("masters reordered", h.Text));
    }

    [Fact]
    public void What_is_left_is_the_real_change()
    {
        using var f = new Files();
        var r = f.Run(f.Write("OldMod.esm", m => Mod(m, "Om", "Old Mod", f.Two)), f.Write("NewMod.esm", m => Mod(m, "Nm", "New Mod", f.Two, value: 9)), Map);
        var rec = Assert.Single(r.Records);
        Assert.Equal(("MISC", "000801:NewMod.esm", "Nm_Rock"), (rec.Sig, rec.Key, rec.EditorId));
        Assert.Equal(new RenameChange("Value", "changed", "5", "9"), Assert.Single(rec.Changes));
        Assert.True(r.Differs);
        Assert.Contains("  MISC 000801:NewMod.esm Nm_Rock\n    Value: 5 -> 9\n", Show(r));
        Assert.Contains("1 the same, 2 with only expected renames, 1 changed", RenameDiff.Summary(r));
    }

    [Fact]
    public void Without_a_map_the_renamed_EditorIDs_are_one_table_and_not_expected()
    {
        using var f = new Files();
        var r = f.Run(f.Write("Mod.esm", m => Misc(m, 0x801, "Om_Rock"), folder: "a"), f.Write("Mod.esm", m => Misc(m, 0x801, "Nm_Rock"), folder: "b"));
        Assert.Equal(new ChangedEditorId("MISC", "000801:Mod.esm", "Om_Rock", "Nm_Rock", false), Assert.Single(r.EditorIds));
        Assert.True(r is { Same: 1, Changed: 0, Unexpected: 1, Differs: true }, Show(r));
        Assert.Contains("Om_Rock -> Nm_Rock  NOT EXPECTED", Show(r));
        Assert.Empty(r.Map);
    }

    [Fact]
    public void An_old_name_that_is_still_there_is_reported()
    {
        using var f = new Files();
        void Fill(StarfieldMod m) => Mod(m, "Om", "Old Mod", f.Two);
        var r = f.Run(f.Write("Mod.esm", Fill, folder: "a"), f.Write("Mod.esm", Fill, folder: "b"), Map);
        Assert.True(r is { Changed: 0, OldNamesOnly: 2, Unexpected: 0, Differs: true }, Show(r));
        Assert.Equal(3, r.EditorIds.Count(e => e.Kept));
        var text = Show(r);
        Assert.Contains("Om_Rock  STILL THE OLD NAME", text);
        Assert.Contains("Name: STILL AN OLD NAME: \"Old Mod rock\"", text);
        Assert.Contains("VirtualMachineAdapter.Scripts[Om:MainScript].Name: STILL AN OLD NAME: \"Om:MainScript\"", text);
        Assert.Contains("VirtualMachineAdapter.Scripts[Om:MainScript].Properties[Lookup].Data: STILL AN OLD NAME: \"Mod.esm|Om_Rock\"", text);
        // three EditorIDs, the text, the script, its property's name and its property's value
        Assert.Contains("7 old names still there", text);
    }

    [Fact]
    public void A_description_is_information_unless_an_old_name_is_left_in_it()
    {
        using var f = new Files();
        var a = f.Write("OldMod.esm", m => Misc(m, 0x801, "X"), description: "Old Mod 1.0");
        var r = f.Run(a, f.Write("NewMod.esm", m => Misc(m, 0x801, "X"), description: "New Mod 1.1"), Map);
        Assert.False(r.Differs, Show(r));
        Assert.Contains("(for information) description: \"Old Mod 1.0\" -> \"New Mod 1.1\"", Show(r));
        r = f.Run(a, f.Write("NewMod2.esm", m => Misc(m, 0x801, "X"), description: "Old Mod 1.0"), Map);
        Assert.True(r.Differs);
        Assert.Contains("description still has an old name: \"Old Mod 1.0\"", Show(r));
        r = f.Run(a, f.Write("NewMod3.esm", m => Misc(m, 0x801, "X"), description: "Old Mod 1.1"), Map);   // a new version number hides nothing
        Assert.True(r.Differs);
        Assert.Contains("description still has an old name: \"Old Mod 1.0\" -> \"Old Mod 1.1\"", Show(r));
    }

    [Fact]
    public void A_new_name_that_is_also_an_old_name_is_not_left_over()
    {
        using var f = new Files();
        var r = f.Run(f.Write("OldMod.esm", m => Misc(m, 0x801, "X", text: "First"), description: "First"), f.Write("NewMod.esm", m => Misc(m, 0x801, "X", text: "Second"), description: "Second"), "First=Second", "Second=Third");
        Assert.True(r is { NamesOnly: 1, Differs: false }, Show(r));
    }

    [Fact]
    public void A_renamed_master_keeps_its_records()
    {
        using var f = new Files();
        // the first master's keyword is the same record under the second master's name
        var a = f.Write("Mod.esm", m => List(m, 0x801, "L", f.One), [OneEsm], folder: "a");
        var b = f.Write("Mod.esm", m => List(m, 0x801, "L", f.Two), [TwoEsm], folder: "b");
        Assert.Equal(1, f.Run(a, b).Changed);
        var r = f.Run(a, b, $"{OneEsm}={TwoEsm}");
        Assert.True(r is { NamesOnly: 1, Changed: 0, Differs: false }, Show(r));
    }

    [Fact]
    public void A_map_that_cannot_be_followed_is_refused()
    {
        using var f = new Files();
        var a = f.Write("OldMod.esm", m => List(m, 0x801, "L", f.One, f.Two));
        var b = f.Write("NewMod.esm", m => List(m, 0x801, "L", f.One, f.Two));
        Assert.Contains("Om_ is renamed twice", f.Run(a, b, "Om_=Nm_", "Om_=Xm_").Error);
        Assert.Contains("is renamed twice", f.Run(a, b, $"{OneEsm}=A.esm", $"{OneEsm.ToLowerInvariant()}=B.esm").Error);   // plugin names have no letter case
        Assert.Contains("two masters of OldMod.esm the name RdTwo.esm", f.Run(a, b, $"{OneEsm}={TwoEsm}").Error);
        var r = f.Run(a, b, $"{OneEsm}=NewMod.esm");
        Assert.Contains("a master of OldMod.esm into NewMod.esm itself", r.Error);
        Assert.StartsWith("RESULT: CANNOT COMPARE (", "RESULT: " + RenameDiff.Summary(r));
        Assert.False(r.Complete);
    }

    [Fact]
    public void A_rename_that_matched_nothing_says_so()
    {
        using var f = new Files();
        var a = f.Write("Mod.esm", m => Misc(m, 0x801, "Om_Rock"));
        Assert.Contains("Xm_=Nm_  (prefix): matched nothing", Show(f.Run(a, a, "Xm_=Nm_")));
    }

    // ---- which records are paired ----

    [Fact]
    public void A_FormID_reused_for_another_type_is_named_and_a_link_to_it_is_a_change()
    {
        using var f = new Files();
        var a = f.Write("Mod.esm", m => { Misc(m, 0x801, "Gone", 77); List(m, 0x802, "L", Own(m, 0x801)); }, folder: "a");
        var b = f.Write("Mod.esm", m => { m.Keywords.AddNew(Own(m, 0x801)).EditorID = "Came"; List(m, 0x802, "L", Own(m, 0x801)); }, folder: "b");
        var r = f.Run(a, b);
        Assert.Equal(("000801:Mod.esm", "MISC", "Gone", "KYWD", "Came"), Assert.Single(r.Reused));
        Assert.Equal(("MISC", "KYWD"), (Assert.Single(r.OnlyOld).Sig, Assert.Single(r.OnlyNew).Sig));
        Assert.Equal(new RenameChange("Items[0]", "changed", "000801:Mod.esm Gone", "000801:Mod.esm Came"), Assert.Single(Assert.Single(r.Records).Changes));
        Assert.Contains("  000801:Mod.esm MISC Gone -> KYWD Came\n", Show(r));
    }

    [Fact]
    public void A_renamed_record_with_a_new_FormID_is_found_by_its_new_name_and_links_follow_it()
    {
        using var f = new Files();
        // both records moved up by one, so 000802 names another record of the same type now
        var a = f.Write("OldMod.esm", m => { Misc(m, 0x801, "Om_A", 1); Misc(m, 0x802, "Om_B", 2); List(m, 0x810, "Om_L", Own(m, 0x801)); });
        void New(StarfieldMod m, uint link) { Misc(m, 0x802, "Nm_A", 1); Misc(m, 0x803, "Nm_B", 2); List(m, 0x810, "Nm_L", Own(m, link)); }
        var r = f.Run(a, f.Write("NewMod.esm", m => New(m, 0x802)), Map);
        Assert.Equal([("000801:OldMod.esm", "000802:NewMod.esm"), ("000802:OldMod.esm", "000803:NewMod.esm")], r.Renumbered.Select(x => (x.OldKey, x.NewKey)).Order());
        Assert.True(r is { NamesOnly: 3, Changed: 0, Unexpected: 0, Differs: true }, Show(r));
        // a link that kept the old number names another record now
        r = f.Run(a, f.Write("NewMod2.esm", m => New(m, 0x801 + 2)), Map);
        Assert.Equal(new RenameChange("Items[0]", "changed", "000801:OldMod.esm Om_A", "000803:NewMod2.esm Nm_B"), Assert.Single(Assert.Single(r.Records).Changes));
    }

    // ---- guesses ----

    [Fact]
    public void The_same_content_under_another_FormID_and_name_is_a_guess()
    {
        using var f = new Files();
        var a = f.Write("Mod.esm", m => { Misc(m, 0x801, "Old1", 71); Misc(m, 0x802, "Other", 72); List(m, 0x810, "L", Own(m, 0x801)); }, folder: "a");
        var b = f.Write("Mod.esm", m => { Misc(m, 0x901, "New1", 71); Misc(m, 0x902, "Another", 73); List(m, 0x810, "L", Own(m, 0x901)); }, folder: "b");
        var r = f.Run(a, b);
        var g = Assert.Single(r.Guesses);
        Assert.Equal(("Old1", "New1"), (Assert.Single(g.Old).EditorId, Assert.Single(g.New).EditorId));
        Assert.Matches(@"GUESSES: .*Check each one:\n  MISC 000801:Mod.esm Old1 -> MISC 000901:Mod.esm New1  \(\d+ set values? agrees?\)", Show(r));
        // a guess settles nothing: both are still left over, and the link to it is still a change
        Assert.Equal((2, 2), (r.OnlyOld.Count, r.OnlyNew.Count));
        Assert.True(Assert.Single(Assert.Single(r.Records).Changes).ToGuess);
        Assert.Contains("(a guessed pair)", Show(r));
    }

    [Fact]
    public void Records_nothing_tells_apart_are_a_group_and_empty_ones_are_no_guess()
    {
        using var f = new Files();
        var a = f.Write("Mod.esm", m => { Misc(m, 0x801, "A1", 71); Misc(m, 0x802, "A2", 71); List(m, 0x803, "E1"); }, folder: "a");
        var b = f.Write("Mod.esm", m => { Misc(m, 0x901, "B1", 71); Misc(m, 0x902, "B2", 71); List(m, 0x903, "E2"); }, folder: "b");
        var r = f.Run(a, b);
        var g = Assert.Single(r.Guesses);
        Assert.Equal((2, 2), (g.Old.Count, g.New.Count));
        Assert.Contains("MISC: 2 old records and 2 new records are all alike, so none is paired: 000801:Mod.esm, 000802:Mod.esm, 000901:Mod.esm, 000902:Mod.esm\n", Show(r));
    }

    [Fact]
    public void A_FormID_with_an_unexpected_name_gives_way_to_the_same_content_elsewhere()
    {
        using var f = new Files();
        var a = f.Write("Mod.esm", m => { Misc(m, 0x801, "A1", 71); Misc(m, 0x802, "A2", 72); }, folder: "a");
        // 000802 holds A1's content now; 000801 is new
        var r = f.Run(a, f.Write("Mod.esm", m => { Misc(m, 0x801, "B0", 70); Misc(m, 0x802, "B1", 71); }, folder: "b"));
        Assert.Equal(("A1", "B1"), (Assert.Single(r.Guesses).Old[0].EditorId, r.Guesses[0].New[0].EditorId));
        Assert.Equal(0, r.Compared);
        // nothing alike elsewhere: the same FormID and type is a renamed record that changed
        r = f.Run(a, f.Write("Mod.esm", m => { Misc(m, 0x801, "B1", 81); Misc(m, 0x802, "B2", 72); }, folder: "c"));
        Assert.True(r is { Changed: 1, Same: 1, Unexpected: 2 } && r.Guesses.Count == 0, Show(r));
    }

    // ---- values ----

    [Fact]
    public void A_list_names_what_was_added_removed_and_moved()
    {
        using var f = new Files();
        string Build(string folder, params uint[] ids) => f.Write("Mod.esm", m =>
        {
            for (uint i = 1; i <= 4; i++) Misc(m, 0x800 + i, "M" + i);
            List(m, 0x810, "L", ids.Select(i => Own(m, 0x800 + i)).ToArray());
        }, folder: folder);
        var a = Build("a", 1, 2, 3);
        List<RenameChange> Changes(string b) => Assert.Single(f.Run(a, b).Records).Changes;
        Assert.Equal(new RenameChange("Items", "same entries, other order", null, null), Assert.Single(Changes(Build("b", 3, 1, 2))));
        Assert.Equal(new RenameChange("Items[0]", "removed", "000801:Mod.esm M1", null), Assert.Single(Changes(Build("c", 2, 3))));
        // the kept entries moved and one came: not "the same entries"
        Assert.Equal([new RenameChange("Items[3]", "added", null, "000804:Mod.esm M4"), new RenameChange("Items", "kept entries, other order", null, null)], Changes(Build("f", 3, 1, 2, 4)));
        Assert.Equal(new RenameChange("Items[3]", "added", null, "000804:Mod.esm M4"), Assert.Single(Changes(Build("d", 1, 2, 3, 4))));
        Assert.Equal(new RenameChange("Items[1]", "changed", "000802:Mod.esm M2", "000804:Mod.esm M4"), Assert.Single(Changes(Build("e", 1, 4, 3))));
    }

    [Fact]
    public void A_changed_script_property_is_named_by_its_new_name()
    {
        using var f = new Files();
        var r = f.Run(f.Write("OldMod.esm", m => Mod(m, "Om", "Old Mod", f.Two)), f.Write("NewMod.esm", m =>
        {
            Mod(m, "Nm", "New Mod", f.Two, swap: true);
            var props = m.Quests.First().VirtualMachineAdapter!.Scripts[0].Properties;
            ((ScriptObjectProperty)props.Single(p => p.Name == "Nm_List")).Object = Own(m, 0x801).ToLink<IStarfieldMajorRecordGetter>();
            props.RemoveAll(p => p.Name == "Count");
        }), Map);
        var c = Assert.Single(r.Records).Changes;
        Assert.Equal(2, c.Count);
        Assert.Contains(new RenameChange("VirtualMachineAdapter.Scripts[Nm:MainScript].Properties[Nm_List].Object", "changed", "000800:OldMod.esm Om_List", "000801:NewMod.esm Nm_Rock"), c);
        Assert.Contains(c, x => x.Path == "VirtualMachineAdapter.Scripts[Nm:MainScript].Properties[Count]" && x.Kind == "removed");
    }

    [Fact]
    public void A_condition_that_names_another_record_is_a_change()
    {
        using var f = new Files();
        var r = f.Run(f.Write("OldMod.esm", m => Mod(m, "Om", "Old Mod", f.Two)), f.Write("NewMod.esm", m =>
        {
            Mod(m, "Nm", "New Mod", f.Two);
            ((HasKeywordConditionData)m.Quests.First().DialogConditions[1].Data).FirstParameter.Link.SetTo(f.One);
        }), Map);
        var c = Assert.Single(Assert.Single(r.Records).Changes);
        Assert.Equal(("DialogConditions[1].Data.FirstParameter", "000800:rdtwo.esm", "000800:rdone.esm"), (c.Path, c.Old, c.New));
    }

    [Fact]
    public void An_object_in_another_cell_is_a_change()
    {
        using var f = new Files();
        string Build(string folder, int cell) => f.Write("Mod.esm", m =>
        {
            var cells = new[] { new Cell(Own(m, 0x801), StarfieldRelease.Starfield) { EditorID = "C1" }, new Cell(Own(m, 0x802), StarfieldRelease.Starfield) { EditorID = "C2" } };
            cells[cell].Temporary.Add(new PlacedObject(Own(m, 0x803), StarfieldRelease.Starfield) { EditorID = "Ref" });
            m.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell>(cells) } } });
        }, folder: folder);
        var r = f.Run(Build("a", 0), Build("b", 1));
        Assert.Equal(new RenameChange("(parent cell)", "changed", "000801:Mod.esm", "000802:Mod.esm"), Assert.Single(Assert.Single(r.Records).Changes));
    }

    [Fact]
    public void An_object_whose_cell_is_gone_moved_even_when_the_FormID_is_a_cell_again()
    {
        using var f = new Files();
        string Build(string folder, params (uint Id, string Name)[] cells) => f.Write("Mod.esm", m =>
        {
            var l = cells.Select(c => new Cell(Own(m, c.Id), StarfieldRelease.Starfield) { EditorID = c.Name }).ToList();
            l[0].Temporary.Add(new PlacedObject(Own(m, 0x803), StarfieldRelease.Starfield) { EditorID = "Ref" });
            m.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell>(l) } } });
        }, folder: folder);
        var r = f.Run(Build("a", (0x801, "C1"), (0x802, "C2")), Build("b", (0x801, "C2")));
        Assert.Equal("(parent cell)", Assert.Single(Assert.Single(r.Records).Changes).Path);
    }

    [Fact]
    public void A_dialogue_line_under_another_topic_is_a_change()
    {
        using var f = new Files();
        string Build(string folder, int topic) => f.Write("Mod.esm", m =>
        {
            var q = m.Quests.AddNew(Own(m, 0x801));
            for (uint i = 0; i < 2; i++) q.DialogTopics.Add(new DialogTopic(Own(m, 0x802 + i), StarfieldRelease.Starfield) { EditorID = "T" + i, Quest = q.ToLink<IQuestGetter>() });
            q.DialogTopics[topic].Responses.Add(new DialogResponses(Own(m, 0x805), StarfieldRelease.Starfield) { EditorID = "Line" });
        }, folder: folder);
        var a = Build("a", 0);
        Assert.False(f.Run(a, a).Differs);
        var rec = Assert.Single(f.Run(a, Build("b", 1)).Records);
        Assert.Equal(("INFO", new RenameChange("(parent topic)", "changed", "000802:Mod.esm", "000803:Mod.esm")), (rec.Sig, Assert.Single(rec.Changes)));
    }

    [Fact]
    public void A_long_text_is_cut_to_where_it_differs()
    {
        using var f = new Files();
        string Build(string folder, string end) => f.Write("Mod.esm", m => Misc(m, 0x801, "M", text: new string('x', 3000) + end + new string('y', 500)), folder: folder);
        var r = f.Run(Build("a", "ONE"), Build("b", "TWO"));
        Assert.Matches(@"    Name: \.\.\.x{40}ONEy+\.\.\. \(3,505 characters\) -> \.\.\.x{40}TWOy+\.\.\. \(3,505 characters\)\n", Show(r, 20));
        Assert.Contains($"    Name: \"{new string('x', 3000)}ONE{new string('y', 500)}\" -> \"", Show(r));   // 0: nothing is cut
    }

    /// <summary>An emoji is two chars; half of one is printed as a broken character.</summary>
    [Fact]
    public void A_cut_text_never_ends_inside_a_character()
    {
        static string Faces(int n) => string.Concat(Enumerable.Repeat("\U0001F600", n));
        foreach (var end in new[] { "", "z" })
            foreach (var at in new[] { Faces(150), Faces(150) + "x" })   // each cut falls on both halves
            {
                var change = new RenameChange("Name", "changed", $"\"{at}a{end}{Faces(150)}\"", $"\"{at}b{end}{Faces(150)}\"");
                var r = new RenameDiffResult { Old = "A.esm", New = "A.esm", Records = { new RenameDiffRecord { Sig = "MISC", Key = "000801:A.esm", Changes = { change } } } };
                var line = Show(r, 20).Split('\n').Single(l => l.StartsWith("    Name: "));
                Assert.Matches(@"^    Name: \.\.\..*\.\.\. \(\d+ characters\) -> \.\.\.", line);
                Assert.Equal(line, System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(line)));
            }
    }

    [Fact]
    public void A_long_object_is_whole_with_max_0_and_in_the_json()
    {
        using var f = new Files();
        string Build(string folder, bool more) => f.Write("Mod.esm", m =>
        {
            var q = m.Quests.AddNew(Own(m, 0x801));
            q.EditorID = "Q";
            q.VirtualMachineAdapter = new QuestAdapter();
            var s = new ScriptEntry { Name = "Added" };
            for (int i = 0; i < 40; i++) s.Properties.Add(new ScriptIntProperty { Name = $"Number{i:00}", Data = i });
            if (more) q.VirtualMachineAdapter.Scripts.Add(s);
        }, folder: folder);
        var r = f.Run(Build("a", false), Build("b", true));
        Assert.Contains("Number39", Show(r));
        Assert.DoesNotContain("...", Show(r));
        Assert.Contains("Number39", RenameDiff.Json(r).ToJsonString());
        Assert.Matches(@"\.\.\. \([\d,]+ characters\)", Show(r, 20));
        Assert.DoesNotContain("Number39", Show(r, 20));
    }

    /// <summary>A link that holds 0 ("Null") and one that holds FFFFFFFF ("None") are two values, as in plain diff.</summary>
    [Fact]
    public void A_link_to_null_and_one_to_none_differ()
    {
        using var f = new Files();
        string Build(string folder, FormKey emotion) => f.Write("Mod.esm", m =>
        {
            var q = m.Quests.AddNew(Own(m, 0x801)); q.EditorID = "Q";
            var t = new DialogTopic(Own(m, 0x802), StarfieldRelease.Starfield) { EditorID = "T" };
            t.Quest.SetTo(q);
            var i = new DialogResponses(Own(m, 0x803), StarfieldRelease.Starfield);
            var line = new DialogResponse { ResponseText = "Hi" };
            line.Emotion.SetTo(emotion);
            i.Responses.Add(line);
            t.Responses.Add(i);
            q.DialogTopics.Add(t);
        }, folder: folder);
        var r = f.Run(Build("a", FormKey.Null), Build("b", FormKey.None));
        var c = Assert.Single(Assert.Single(r.Records).Changes);
        Assert.Equal(("Responses[0].Emotion", "changed", "Null", "None"), (c.Path, c.Kind, c.Old, c.New));
    }

    /// <summary>The same mod with its masters in another order: every stored number differs, and no value does.</summary>
    [Fact]
    public void Masters_in_another_order_are_no_change()
    {
        using var f = new Files();
        var a = f.Write("Mod.esm", m => Mod(m, "Om", "Old Mod", f.Two), [OneEsm, TwoEsm], folder: "a");
        var b = f.Write("Mod.esm", m => Mod(m, "Om", "Old Mod", f.Two), [TwoEsm, OneEsm], folder: "b");
        var r = f.Run(a, b);
        Assert.True(r is { Complete: true, Changed: 0, Same: 4 }, Show(r));
    }

    // ---- what isn't known, and the report ----

    [Fact]
    public void A_master_that_wasnt_found_makes_the_compare_incomplete()
    {
        using var f = new Files();
        var a = f.Write("Mod.esm", m => List(m, 0x801, "L", f.One), [OneEsm]);
        var r = RenameDiff.Run(new(a, a, _ => null));
        Assert.False(r.Complete);
        Assert.Contains("2 things not compared", RenameDiff.Summary(r));
        Assert.Contains("master RdOne.esm wasn't found", Show(r));
    }

    [Fact]
    public void Texts_without_their_string_tables_make_the_compare_incomplete()
    {
        using var f = new Files();
        var a = f.Write("Mod.esm", m => { Misc(m, 0x801, "M"); m.MiscItems.First().Name = Localized.Text("Rock"); }, localized: true, folder: "a");
        Assert.True(f.Run(a, a).Complete, Show(f.Run(a, a)));
        var bare = Path.Combine(f.Sub("bare"), "Mod.esm");
        File.Copy(a, bare);
        var r = f.Run(a, bare);
        Assert.False(r.Complete);
        Assert.Contains("the new file: 1 text(s) couldn't be read", Show(r));
        // neither a change nor the same
        Assert.True(r is { PartlyCompared: 1, Same: 0, Changed: 0, Compared: 1 }, Show(r));
        Assert.Contains("0 changed, 1 only partly compared", RenameDiff.Summary(r));

        // text number 0 is no text, not a missing one
        var bytes = File.ReadAllBytes(a);
        var full = bytes.AsSpan().IndexOf("FULL\u0004\0"u8);
        bytes.AsSpan(full + 6, 4).Clear();
        File.WriteAllBytes(bare, bytes);
        r = f.Run(bare, bare);
        Assert.True(r is { Complete: true, Same: 1 }, Show(r));
    }

    [Fact]
    public void A_list_entry_with_an_unread_text_is_neither_added_nor_removed()
    {
        using var f = new Files();
        string Build(string folder, params int[] levels) => f.Write("Mod.esm", m =>
        {
            var w = m.Weapons.AddNew(Own(m, 0x801));
            w.EditorID = "W";
            foreach (var l in levels) (w.ObjectTemplates ??= []).Add(new ObjectTemplate<Weapon.Property> { Name = Localized.Text("T" + l), LevelMin = (byte)l });
        }, localized: true, folder: folder);
        string Bare(string from, string folder) { var p = Path.Combine(f.Sub(folder), "Mod.esm"); File.Copy(from, p); return p; }
        var (one, two) = (Build("a", 1), Build("b", 1, 2));
        var r = f.Run(one, Bare(one, "x"));   // the key of a list, read on one side only
        Assert.True(r is { Changed: 0, PartlyCompared: 1 }, Show(r));
        r = f.Run(Bare(one, "y"), Bare(two, "z"));   // the list also grew
        Assert.Equal(("ObjectTemplates[1]", "added"), (Assert.Single(Assert.Single(r.Records).Changes).Path, r.Records[0].Changes[0].Kind));
    }

    [Fact]
    public void A_file_that_isnt_a_plugin_is_an_error()
    {
        using var f = new Files();
        var a = f.Write("Mod.esm", m => Misc(m, 0x801, "M"));
        var bad = Path.Combine(f.Dir, "bad.esm");
        File.WriteAllText(bad, "not a plugin, only a line of text");
        var r = f.Run(a, bad);
        Assert.Contains("bad.esm is not a plugin", r.Error);
        Assert.False(r.Complete);
        Assert.Contains("bad.esm is not a plugin", Assert.Single(RenameDiff.Lines(r, 20)));
    }

    [Fact]
    public void An_entry_added_before_equal_ones_is_no_other_order()
    {
        using var f = new Files();
        string Build(string folder, params uint[] ids) => f.Write("Mod.esm", m =>
        {
            for (uint i = 1; i <= 3; i++) Misc(m, 0x800 + i, "M" + i);
            List(m, 0x810, "L", ids.Select(i => Own(m, 0x800 + i)).ToArray());
        }, folder: folder);
        List<string> Kinds(string a, string b) => Assert.Single(f.Run(a, b).Records).Changes.Select(c => c.Kind).ToList();
        Assert.Equal(["added"], Kinds(Build("a", 2, 1), Build("b", 1, 2, 1)));
        Assert.Equal(["added"], Kinds(Build("c", 1, 1, 2), Build("d", 3, 1, 1, 2)));
        Assert.Equal(["removed"], Kinds(Build("e", 3, 1, 1, 2), Build("f", 1, 1, 2)));
        // entries told apart by a key that changed and also changed places
        string Leveled(string folder, params (uint Id, short Count)[] entries) => f.Write("Mod.esm", m =>
        {
            for (uint i = 1; i <= 3; i++) Misc(m, 0x800 + i, "M" + i);
            var l = m.LeveledItems.AddNew(Own(m, 0x810));
            l.EditorID = "Lvl";
            l.Entries = [.. entries.Select(e => new LeveledItemEntry { Level = 1, Count = e.Count, Reference = Own(m, 0x800 + e.Id).ToLink<IItemGetter>() })];
        }, folder: folder);
        Assert.Contains("same entries, other order", Kinds(Leveled("g", (1, 1), (2, 1)), Leveled("h", (2, 5), (1, 5))));
    }

    [Fact]
    public void Records_only_in_one_build_of_the_same_name_say_which()
    {
        using var f = new Files();
        var shown = Show(f.Run(f.Write("Mod.esm", m => { Misc(m, 0x801, "Same"); Misc(m, 0x802, "Gone", 60); }, folder: "a"),
            f.Write("Mod.esm", m => { Misc(m, 0x801, "Same"); List(m, 0x803, "Came", f.Two); }, folder: "b")));
        Assert.Contains("only in the old file (1):\n  MISC 000802:Mod.esm Gone", shown);
        Assert.Contains("only in the new file (1):\n  FLST 000803:Mod.esm Came", shown);
    }

    [Fact]
    public void A_cut_list_says_so_and_control_characters_are_escaped()
    {
        using var f = new Files();
        string Build(string folder, string end) => f.Write("Mod.esm", m => { for (uint i = 0; i < 5; i++) Misc(m, 0x801 + i, $"M{i}", text: "a\r\n" + end); }, folder: folder);
        var r = f.Run(Build("a", "1"), Build("b", "2"));
        var cut = Show(r, 2);
        Assert.Contains("records that differ (5):", cut);
        Assert.Contains("  ... and 3 more; --max 0 shows all", cut);
        Assert.DoesNotContain("Nm", cut);
        Assert.DoesNotContain("... and", Show(r, 0));
        Assert.Contains("Name: \"a\\r\\n1\" -> \"a\\r\\n2\"", cut);
        Assert.DoesNotContain('\r', cut);
    }

    [Fact]
    public void The_json_holds_every_row_with_fixed_keys()
    {
        using var f = new Files();
        var r = f.Run(f.Write("OldMod.esm", m => { Mod(m, "Om", "Old Mod", f.Two); Misc(m, 0x850, "Gone", 60); Misc(m, 0x851, "Was", 61); }),
            f.Write("NewMod.esm", m => { Mod(m, "Nm", "New Mod", f.Two, value: 9); m.Keywords.AddNew(Own(m, 0x850)).EditorID = "Came"; Misc(m, 0x852, "Now", 61); Misc(m, 0x853, "Gone", 60); }), Map);
        using var doc = JsonDocument.Parse(RenameDiff.Json(r).ToJsonString());
        var o = JsonShape.Exactly(doc.RootElement, "root", "old:string", "new:string", "mode:string", "error:string?", "complete:bool", "differs:bool", "renames:array", "header:array", "counts:object",
            "editor_ids:array", "records:array", "renumbered:array", "reused_form_ids:array", "only_old:array", "only_new:array", "guesses:array", "problems:array");
        JsonShape.Exactly(o.GetProperty("counts"), "counts", "compared:number", "same:number", "names_only:number", "changed:number", "old_names_only:number", "partly_compared:number", "unexpected_editor_ids:number", "old_names:number");
        JsonShape.Exactly(o.GetProperty("renames")[0], "rename", "kind:string", "old:string", "new:string", "automatic:bool", "matched:number");
        JsonShape.Exactly(o.GetProperty("editor_ids")[0], "editorId", "type:string", "form_key:string", "old:string?", "new:string?", "status:string");
        var rec = JsonShape.Exactly(Assert.Single(o.GetProperty("records").EnumerateArray()), "record", "type:string", "form_key:string", "old_form_key:string?", "editor_id:string?", "changes:array", "old_names:array");
        JsonShape.Exactly(rec.GetProperty("changes")[0], "change", "path:string", "kind:string", "old:string?", "new:string?", "guessed_pair:bool");
        JsonShape.Exactly(o.GetProperty("renumbered")[0], "renumbered", "type:string", "old:string", "new:string", "editor_id:string?");
        JsonShape.Exactly(o.GetProperty("reused_form_ids")[0], "reused", "form_key:string", "old_type:string", "old_editor_id:string?", "new_type:string", "new_editor_id:string?");
        JsonShape.Exactly(o.GetProperty("only_old")[0], "lone", "type:string", "form_key:string", "editor_id:string?");
        JsonShape.Exactly(o.GetProperty("guesses")[0], "guess", "type:string", "old:array", "new:array", "set_values:number");
        // the result line counts the same rows
        Assert.Equal(o.GetProperty("only_new").GetArrayLength(), r.OnlyNew.Count);
        Assert.Contains($"{r.OnlyNew.Count} only in the new build", RenameDiff.Summary(r));
        Assert.Contains("1 with a new FormID", RenameDiff.Summary(r));
    }

    // ---- the command line ----

    static (int Code, string Out, string Err) Diff(Files f, string a, string b, params string[] more) =>
        ExeTests.RunSplit(["diff", a, b, "--data", f.Sub("masters"), "--quiet", .. more]);

    [Fact]
    public void Exe_renamed_takes_the_map_and_the_exit_code_says_what_is_left()
    {
        using var f = new Files();
        var a = f.Write("OldMod.esm", m => { Misc(m, 0x801, "Om_Rock", 5, "Old Mod rock"); Misc(m, 0x802, "Om_Stone"); });
        var b = f.Write("NewMod.esm", m => { Misc(m, 0x801, "Nm_Rock", 5, "New Mod rock"); Misc(m, 0x802, "Nm_Stone"); });
        var changed = f.Write("NewMod.esm", m => { Misc(m, 0x801, "Nm_Rock", 6, "New Mod rock"); Misc(m, 0x802, "Nm_Stone", 7); }, folder: "2");

        var r = Diff(f, a, b, "--renamed", "--map", "Om_=Nm_", "--map", "Old Mod=New Mod");
        Assert.Equal((0, "RESULT: NO DIFFERENCES (2 records compared: 0 the same, 2 with only expected renames, 0 changed)"), (r.Code, ExeTests.ResultLine(r.Out)));
        r = Diff(f, a, b, "--renamed");
        Assert.Equal((1, true), (r.Code, ExeTests.ResultLine(r.Out).StartsWith("RESULT: DIFFERENCES (2 records compared: ")));
        r = Diff(f, a, changed, "--renamed", "--map", "Om_=Nm_", "--map", "Old Mod=New Mod", "--max", "1");
        Assert.Equal((1, "RESULT: DIFFERENCES (2 records compared: 0 the same, 0 with only expected renames, 2 changed)"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.Contains("Value: 5 -> 6", r.Out);
        Assert.DoesNotContain("Value: 5 -> 7", r.Out);
        Assert.Contains("... and 1 more; --max 0 shows all", r.Out);

        r = Diff(f, a, changed, "--renamed", "--map", "Om_=Nm_", "--map", "Old Mod=New Mod", "--max", "1", "--json");
        using var doc = JsonDocument.Parse(r.Out[..r.Out.LastIndexOf("RESULT:", StringComparison.Ordinal)]);
        Assert.Equal((DiffCommand.JsonSchema, "renamed", 2, 1), (doc.RootElement.GetProperty("schema").GetInt32(), doc.RootElement.GetProperty("mode").GetString(),
            doc.RootElement.GetProperty("records").GetArrayLength(), doc.RootElement.GetProperty("exit_code").GetInt32()));
    }

    [Theory]
    [InlineData("--map goes with --renamed", "--map", "Om_=Nm_")]
    [InlineData("--raw and --renamed are two ways to compare", "--raw", "--renamed")]
    [InlineData("--all doesn't go with --renamed: use --max 0", "--renamed", "--all")]
    [InlineData("--type doesn't go with --renamed: leave it out", "--renamed", "--type", "MISC")]
    [InlineData("--prefix doesn't go with --renamed: leave it out", "--renamed", "--prefix", "Nm_")]
    [InlineData("--map: \"Om_\" isn't a rename: write OLD=NEW", "--renamed", "--map", "Om_")]
    [InlineData("the name Om_ is renamed twice", "--renamed", "--map", "Om_=Nm_", "--map", "Om_=No_")]
    public void Exe_options_that_do_not_go_together_are_refused(string message, params string[] options)
    {
        using var f = new Files();
        var a = f.Write("OldMod.esm", m => Misc(m, 0x801, "Om_Rock"));
        var r = Diff(f, a, a, options);
        Assert.Equal((2, true), (r.Code, ExeTests.ResultLine(r.Out).StartsWith("RESULT: CANNOT DIFF (")));
        Assert.Contains(message, r.Err);
    }
}
