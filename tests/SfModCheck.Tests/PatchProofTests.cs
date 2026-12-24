// The patch proof (PatchProof.cs, PatchProofFile.cs) on made-up plugins: what a patch changes against the newest copy
// among its masters, held against an expectation file. New in this module: no released version has any of it.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class PatchProofTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    const string Base = "PpBase.esm", Second = "PpSecond.esm", Patch = "PpPatch.esm";

    /// <summary>PpBase.esm: a misc item (value 5), a form list of one keyword, an unused second keyword and a leveled list
    /// of one entry. PpSecond.esm sets the misc item's value to 7. Each test writes its own patch on both.</summary>
    sealed class Game : Sandbox
    {
        public FormKey Misc, List, Leveled, KwA, KwB;

        public Game(Action<StarfieldMod>? changeBase = null, Action<StarfieldMod>? changeSecond = null) => Masters(changeBase, changeSecond);

        /// <summary>Writes both masters; called again, it is the masters' update.</summary>
        public void Masters(Action<StarfieldMod>? changeBase = null, Action<StarfieldMod>? changeSecond = null)
        {
            var b = Plugin.New(Base, PluginStyle.Full, "test", "made-up base");
            var a = b.Keywords.AddNew("PB_KeyA");
            var c = b.Keywords.AddNew("PB_KeyB");
            var misc = b.MiscItems.AddNew("PB_Misc");
            misc.Name = "Made-up Gadget";
            misc.Value = 5;
            var list = b.FormLists.AddNew("PB_List");
            list.Items.Add(a.ToLink<IStarfieldMajorRecordGetter>());
            var lev = b.LeveledItems.AddNew("PB_Leveled");
            lev.Entries = [Entry(misc.FormKey, 1)];
            (KwA, KwB, Misc, List, Leveled) = (a.FormKey, c.FormKey, misc.FormKey, list.FormKey, lev.FormKey);
            changeBase?.Invoke(b);
            Write(b);
            var s = Plugin.New(Second, PluginStyle.Full, "test", "made-up second master");
            using (var g = new GameData(Dir))
            {
                var bm = g.Open(Base);
                if (bm.MiscItems.FirstOrDefault(m => m.FormKey == Misc) is { } old) s.MiscItems.GetOrAddAsOverride(old).Value = 7;
                s.Keywords.AddNew("PS_Key");
                changeSecond?.Invoke(s);
            }
            Write(s);
        }

        public static LeveledItemEntry Entry(FormKey item, short level) => new() { Level = level, Count = 1, Reference = item.ToLink<IItemGetter>() };

        public void Write(StarfieldMod m, params string[] masters)
        {
            using var g = new GameData(Dir);
            foreach (var master in new[] { Base, "PpAThird.esm", Second })   // the writer needs their styles
                if (master != m.ModKey.FileName.String && File.Exists(Path.Combine(Dir, master)) && !(m.ModKey.FileName.String == Base)) g.Open(master);
            PluginWriter.Write(m, Dir, g, masters.Length == 0 ? NoGap : new() { GapCheck = false, FixEffects = false, Masters = masters.Select(x => ModKey.FromFileName(x)) });
        }

        /// <summary>The patch: overrides made from the masters as they are now.</summary>
        public void WritePatch(Action<StarfieldMod, IStarfieldModGetter, IStarfieldModGetter> fill)
        {
            var p = Plugin.New(Patch, PluginStyle.Light, "test", "made-up patch");
            using (var g = new GameData(Dir)) fill(p, g.Open(Base), g.Open(Second));
            Write(p, Base, Second);
        }

        public T With<T>(Func<LoadOrderSetup, T> use, params string[] order)
        {
            var lo = LoadOrderSetup.Build(Dir, new LoadOrderSetup.PluginOrder(order.Length > 0 ? [.. order] : [Base, Second, Patch], [], "test", Exact: true), []);
            try { return use(lo); }
            finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
        }

        public PatchProofResult Run(PatchExpectations? x = null, string? against = null) => With(lo => PatchProof.Run(new(lo, Patch) { Expect = x, Against = against }));

        /// <summary>The proof against a file with these entries in "records" (and more, as JSON).</summary>
        public PatchProofResult Prove(string records, string more = "")
        {
            var x = PatchExpectations.Parse($$"""{"format": 1, "patch": "{{Patch}}", "records": [{{records}}]{{more}}}""", out var error);
            Assert.True(x != null, error);
            return Run(x);
        }

        /// <summary>Changes the bytes of the patch file.</summary>
        public void Edit(string file, Func<byte[], byte[]> change)
        {
            var p = Path.Combine(Dir, file);
            File.WriteAllBytes(p, change(File.ReadAllBytes(p)));
        }
    }

    static string Show(PatchProofResult r) => string.Join("\n", PatchProof.Lines(r, 0)) + "\nRESULT: " + PatchProof.Summary(r);
    static void Rows(PatchProofResult r, params (ProofKind Kind, string Text)[] want)
    {
        Assert.True(r.Rows.Count == want.Length, Show(r));
        foreach (var (k, t) in want) Assert.True(r.Rows.Any(w => w.Kind == k && $"{w.Where}: {w.Text}".Contains(t)), $"no {k} ~ {t} in\n{Show(r)}");
    }
    static void Clean(PatchProofResult r) => Assert.True(r.Complete && r.AsExpected && r.Rows.Count == 0, Show(r));

    static void MiscTo9(StarfieldMod p, IStarfieldModGetter b, IStarfieldModGetter s) =>
        p.MiscItems.GetOrAddAsOverride(s.MiscItems.Single()).Value = 9;

    // ---- a field and its value ----

    [Fact]
    public void An_expected_field_with_its_value_is_proven()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        var r = g.Prove("""{"record": "PB_Misc", "changes": [{"field": "Value", "value": 9}], "subrecords": ["DATA"]}""");
        Clean(r);
        Assert.Equal(Second, Assert.Single(r.Overrides).Against);
        Assert.StartsWith("AS EXPECTED (1 override, 0 new records)", PatchProof.Summary(r));
    }

    [Fact]
    public void Another_value_is_an_expectation_not_met_and_not_also_an_unexpected_change()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        Rows(g.Prove($$"""{"record": "{{g.Misc}}", "changes": [{"field": "Value", "value": "8"}], "subrecords": ["DATA"]}"""), (ProofKind.NotMet, "Value: expected 8, the patch has 9"));
    }

    [Fact]
    public void A_change_the_file_doesnt_have_is_unexpected()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => { MiscTo9(p, b, s); p.MiscItems.Single().Weight = 3.5f; });
        var r = g.Prove("""{"record": "PB_Misc", "changes": [{"field": "Value"}], "subrecords": ["DATA"]}""");
        Rows(r, (ProofKind.Unexpected, "Weight: changed: 0 -> 3.5"));
        Assert.True(r.Complete);
        Assert.StartsWith("NOT AS EXPECTED", PatchProof.Summary(r));
    }

    [Fact]
    public void An_override_the_file_doesnt_list_is_unexpected_and_one_it_lists_that_isnt_there_is_not_met()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        Rows(g.Prove("""{"record": "PB_List", "changes": [{"field": "Items"}]}"""),
            (ProofKind.Unexpected, "PB_Misc: Value: changed: 7 -> 9"), (ProofKind.Unexpected, "PB_Misc: bytes: DATA differs"), (ProofKind.NotMet, "PB_List: the patch doesn't override this record"));
    }

    [Fact]
    public void An_expected_field_that_is_the_same_as_the_masters_is_not_met()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        Rows(g.Prove("""{"record": "PB_Misc", "changes": [{"field": "Value"}, {"field": "Weight"}], "subrecords": ["DATA"]}"""),
            (ProofKind.NotMet, "Weight: no difference from PpSecond.esm's copy"));
    }

    // ---- entries ----

    [Fact]
    public void Added_entries_are_matched_by_the_record_they_name()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) =>
        {
            p.FormLists.GetOrAddAsOverride(b.FormLists.Single()).Items.Add(g.KwB.ToLink<IStarfieldMajorRecordGetter>());
            p.LeveledItems.GetOrAddAsOverride(b.LeveledItems.Single()).Entries!.Add(Game.Entry(g.Misc, 4));
        });
        var all = g.Run().Overrides.ToDictionary(o => o.EditorId!, o => string.Join(", ", o.Subrecords.Select(x => $"\"{x}\"")));
        string File(FormKey inList, string more = "") => $$"""
            {"record": "PB_List", "changes": [{"field": "Items", "adds": ["{{inList}}"{{more}}]}], "subrecords": [{{all["PB_List"]}}]},
            {"record": "PB_Leveled", "changes": [{"field": "Entries", "adds": ["{{g.Misc}}"]}], "subrecords": [{{all["PB_Leveled"]}}]}
            """;
        Clean(g.Prove(File(g.KwB)));
        Rows(g.Prove(File(g.KwA)), (ProofKind.NotMet, "PB_List: Items: no such entry is added"), (ProofKind.Unexpected, $"PB_List: Items[1]: added: {g.KwB}"));
        // one added entry can't meet two expectations
        Rows(g.Prove(File(g.KwB, $", \"{g.KwB}\"")), (ProofKind.NotMet, "PB_List: Items: no such entry is added"));
    }

    [Fact]
    public void An_entry_given_in_full_must_match_in_full()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => p.LeveledItems.GetOrAddAsOverride(b.LeveledItems.Single()).Entries!.Add(Game.Entry(g.KwB, 4)));
        var c = Assert.Single(Assert.Single(g.Run().Overrides).Changes);
        Assert.Contains("Level=4", c.After);
        var x = g.With(lo => PatchProof.Starter(PatchProof.Run(new(lo, Patch)))).ToJson();
        Clean(g.Run(PatchExpectations.Parse(x, out _)));
        Rows(g.Run(PatchExpectations.Parse(x.Replace("Level=4", "Level=3"), out _)), (ProofKind.NotMet, "no such entry is added"), (ProofKind.Unexpected, "added: "));
    }

    [Fact]
    public void A_removed_entry_is_matched_from_the_masters_copy()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => p.FormLists.GetOrAddAsOverride(b.FormLists.Single()).Items.Clear());
        var subs = string.Join(", ", Assert.Single(g.Run().Overrides).Subrecords.Select(x => $"\"{x}\""));
        Clean(g.Prove($$"""{"record": "PB_List", "changes": [{"field": "Items", "removes": ["{{g.KwA}}"]}], "subrecords": [{{subs}}]}"""));
    }

    [Fact]
    public void Entries_added_to_an_empty_list_are_entries()
    {
        using var g = new Game(changeBase: b => b.FormLists.Single().Items.Clear());
        g.WritePatch((p, b, s) => p.FormLists.GetOrAddAsOverride(b.FormLists.Single()).Items.AddRange([g.KwA.ToLink<IStarfieldMajorRecordGetter>(), g.KwB.ToLink<IStarfieldMajorRecordGetter>()]));
        var r = g.Run();
        Assert.Equal([("added", "Items[0]"), ("added", "Items[1]")], Assert.Single(r.Overrides).Changes.Select(c => (c.Kind, c.Path)));
        var x = PatchProof.Starter(r);
        Assert.Equal(new[] { g.KwA.ToString(), g.KwB.ToString() }, Assert.Single(Assert.Single(x.Records).Changes).Adds);
        Clean(g.Run(x));
    }

    // ---- the starter file, and the check after a master's update ----

    static void ThreeChanges(Game g, StarfieldMod p, IStarfieldModGetter b, IStarfieldModGetter s)
    {
        MiscTo9(p, b, s);
        p.MiscItems.Single().Name = "Say \"hi\"\n" + new string('x', 5000) + "end";
        p.FormLists.GetOrAddAsOverride(b.FormLists.Single()).Items.Add(g.KwB.ToLink<IStarfieldMajorRecordGetter>());
        p.Keywords.AddNew("PP_New");
    }

    [Fact]
    public void The_starter_file_of_a_patch_proves_that_patch()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => ThreeChanges(g, p, b, s));
        var x = g.With(lo => PatchProof.Starter(PatchProof.Run(new(lo, Patch))));
        Assert.Equal(2, x.Records.Count);
        Assert.Equal("PP_New", Assert.Single(x.NewRecords).EditorId);
        var json = x.ToJson();
        Clean(g.Run(PatchExpectations.Parse(json, out _)));
        // a long value is held in full: a difference past any cut is found
        Rows(g.Run(PatchExpectations.Parse(json.Replace("xend", "xEnd"), out _)), (ProofKind.NotMet, "Name: expected"));
    }

    [Fact]
    public void After_a_masters_update_the_same_file_names_what_the_patch_now_undoes()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => ThreeChanges(g, p, b, s));
        var x = g.With(lo => PatchProof.Starter(PatchProof.Run(new(lo, Patch))));
        g.Masters(changeSecond: s => s.MiscItems.Single().Weight = 2f);   // the update the patch doesn't have
        Rows(g.Run(x), (ProofKind.Unexpected, "PB_Misc: Weight: changed: 2 -> 0"));
        g.Masters(changeSecond: s => s.MiscItems.Single().Value = 9);   // the update that makes one change needless
        Rows(g.Run(x), (ProofKind.NotMet, "Value: no difference from PpSecond.esm's copy"), (ProofKind.NotMet, "bytes: DATA doesn't differ"));
    }

    [Fact]
    public void An_override_of_a_record_the_updated_master_dropped_is_named_and_never_expected()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => p.LeveledItems.GetOrAddAsOverride(b.LeveledItems.Single()).Entries!.Add(Game.Entry(g.Misc, 4)));
        var x = g.With(lo => PatchProof.Starter(PatchProof.Run(new(lo, Patch))));
        g.Masters(changeBase: b => b.LeveledItems.Clear());
        var r = g.Run(x);
        Rows(r, (ProofKind.NoMaster, "PB_Leveled: none of the patch's masters has this record; PpBase.esm"));
        Assert.False(r.AsExpected);
        Assert.Contains("1 override with no master copy to compare with", PatchProof.Summary(r));
        Rows(g.Run(), (ProofKind.NoMaster, "PB_Leveled"));   // the starter's run says it too
    }

    [Fact]
    public void Against_names_the_master_to_compare_with()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        Assert.Equal("5", Assert.Single(Assert.Single(g.Run(against: Base).Overrides).Changes).Before);
        Assert.Equal("7", Assert.Single(Assert.Single(g.Run().Overrides).Changes).Before);
        const string One = """{"record": "PB_Misc", "changes": [{"field": "Value"}], "subrecords": ["DATA"]""";
        Assert.Equal(Base, Assert.Single(g.Prove(One + "}", $", \"against\": \"{Base}\"").Overrides).Against);
        Assert.Equal(Base, Assert.Single(g.Prove(One + $", \"against\": \"{Base}\"}}").Overrides).Against);
        Assert.Contains("isn't a master", g.Prove(One + ", \"against\": \"PpOther.esm\"}").Error);
    }

    // ---- bytes ----

    static int IndexOf(byte[] b, byte[] what) => b.AsSpan().IndexOf(what);

    static byte[] WithUnknown(byte[] b) => WithUnknown(b, "MISC", 0);

    /// <summary>The plugin with an unknown subrecord ZZZZ (4 bytes) at the end of a record: the one at this place among sig's.</summary>
    static byte[] WithUnknown(byte[] b, string sig, int place)
    {
        int grup = IndexOf(b, [.. System.Text.Encoding.ASCII.GetBytes(sig), .. new byte[4]]) - 8, rec = grup + 24;   // the group's label, then its type 0
        for (; place > 0; place--) rec += 24 + BitConverter.ToInt32(b, rec + 4);
        int end = rec + 24 + BitConverter.ToInt32(b, rec + 4);
        byte[] sub = [.. "ZZZZ"u8, 4, 0, 1, 2, 3, 4];
        var c = b[..end].Concat(sub).Concat(b[end..]).ToArray();
        BitConverter.TryWriteBytes(c.AsSpan(grup + 4), BitConverter.ToInt32(b, grup + 4) + sub.Length);
        BitConverter.TryWriteBytes(c.AsSpan(rec + 4), BitConverter.ToInt32(b, rec + 4) + sub.Length);
        return c;
    }

    [Fact]
    public void Bytes_that_differ_where_every_field_reads_the_same_are_named_as_bytes_only()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => p.MiscItems.GetOrAddAsOverride(s.MiscItems.Single()));
        g.Edit(Patch, WithUnknown);
        Rows(g.Prove(""), (ProofKind.Unexpected, "PB_Misc: bytes only (every field reads the same): ZZZZ differs from PpSecond.esm's copy"));
        Clean(g.Prove("""{"record": "PB_Misc", "subrecords": ["ZZZZ"]}"""));
    }

    [Fact]
    public void Bytes_beside_an_expected_field_have_to_be_expected_too()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        g.Edit(Patch, WithUnknown);
        const string One = """{"record": "PB_Misc", "changes": [{"field": "Value"}]""";
        Rows(g.Prove(One + ""","subrecords": ["DATA"]}"""), (ProofKind.Unexpected, "bytes: ZZZZ differs"));
        var r = g.Prove(One + "}");   // not said: neither passed nor failed
        Rows(r, (ProofKind.NotChecked, "\"subrecords\": [\"DATA\", \"ZZZZ\"]"));
        Assert.False(r.Complete);
        Assert.StartsWith("NOT PROVEN", PatchProof.Summary(r));
        Rows(g.Prove(One + ""","subrecords": ["DATA", "ZZZZ", "FULL"]}"""), (ProofKind.NotMet, "bytes: FULL doesn't differ"));
    }

    [Fact]
    public void A_link_stored_under_another_number_is_no_difference()
    {
        // PpSecond's list links its own keyword (index 01 there); the patch has PpThird.esm before it, so it stores 02
        using var g = new Game(changeSecond: s =>
        {
            var l = s.FormLists.AddNew("PS_List");
            l.Items.Add(s.Keywords.Single().ToLink<IStarfieldMajorRecordGetter>());
            l.Items.Add(new FormKey(ModKey.FromFileName(Base), 0x800).ToLink<IStarfieldMajorRecordGetter>());
        });
        const string Third = "PpAThird.esm";
        var t = Plugin.New(Third, PluginStyle.Full, "test", "made-up third master");
        var kw = t.Keywords.AddNew("PT_Key");
        g.Write(t);
        var p = Plugin.New(Patch, PluginStyle.Full, "test", "made-up patch");
        using (var d = new GameData(g.Dir))
        {
            p.FormLists.AddNew("PP_List").Items.Add(kw.ToLink<IStarfieldMajorRecordGetter>());
            p.FormLists.GetOrAddAsOverride(d.Open(Second).FormLists.Single());
        }
        g.Write(p);
        var masters = RawHeader.Read(Path.Combine(g.Dir, Patch))!.Masters;
        Assert.True(masters.IndexOf(Third) < masters.IndexOf(Second), string.Join(", ", masters));
        var r = g.With(lo => PatchProof.Run(new(lo, Patch)), Base, Third, Second, Patch);
        var o = Assert.Single(r.Overrides);
        Assert.True(o.Same, Show(r) + string.Join(",", o.Subrecords));
        Assert.Equal(Second, o.BytesAgainst);

        // a new EditorID is a byte difference on this route too, and an unknown subrecord may hold such a link
        p.FormLists.First(l => l.EditorID == "PS_List").EditorID = "PS_Renamed";
        g.Write(p);
        o = Assert.Single(g.With(lo => PatchProof.Run(new(lo, Patch)), Base, Third, Second, Patch).Overrides);
        Assert.Equal(["EDID"], o.Subrecords);
        Assert.Empty(o.NotChecked);
        foreach (var f in new[] { Second, Patch }) g.Edit(f, b => WithUnknown(b, "FLST", f == Patch ? 1 : 0));
        o = Assert.Single(g.With(lo => PatchProof.Run(new(lo, Patch)), Base, Third, Second, Patch).Overrides);
        Assert.Contains("ZZZZ may hold a FormID", Assert.Single(o.NotChecked));

        // a partial form that doesn't hold that subrecord says nothing about it
        p.FormLists.First(l => l.EditorID == "PS_Renamed").MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag;
        g.Write(p);
        Assert.Empty(Assert.Single(g.With(lo => PatchProof.Run(new(lo, Patch)), Base, Third, Second, Patch).Overrides).NotChecked);
    }

    /// <summary>A link that Mutagen keeps as bytes. Early.esm is master 01 in its own file and 02 in the patch, where 01 is Extra.esm: with
    /// the number it has in Early.esm, the patch's link names Extra.esm's record, and neither a field nor a byte differs.</summary>
    [Theory]
    [InlineData("B_Ref", "XSAD", 0x01000801u, 0x01000801u, "XSAD: changed: 000801:Early.esm -> 000801:Extra.esm")]
    [InlineData("B_Misc", "DSDL", 0x01000801u, 0x01000801u, "DSDL: changed: 000801:Early.esm -> 000801:Extra.esm")]
    [InlineData("B_Misc", "DSDL", 0x00000801u, 0x00000801u, null)]   // Base.esm is 00 in both
    [InlineData("B_Misc", "DSDL", 0x01000FFFu, 0x01000FFFu, null)]   // no record has this number
    public void Exe_a_link_kept_as_bytes_that_names_another_record_is_unexpected(string record, string sig, uint inEarly, uint inPatch, string? line)
    {
        using var game = new PatchLinksTests.Game();
        byte[] Link(uint id) => sig == "XSAD" ? [.. BitConverter.GetBytes(id), .. new byte[13]] : BitConverter.GetBytes(id);
        void Record(PatchLinksTests.Builder b) { if (sig == "XSAD") b.Ref(); else b.Top<MiscItem>(record); }
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); Record(b); }, null, (record, sig, _ => Link(inEarly)));
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(1); Record(b); }, ["Extra.esm", "Early.esm"], (record, sig, _ => Link(inPatch)));
        (int Code, string Out, string Err) Proof(params string[] more) => ExeTests.RunSplit(["patch", "proof", Path.Combine(game.Data, "Late.esm"), "--data", game.Data, .. more]);
        var file = Path.Combine(game.Dir, "expect.json");
        File.WriteAllText(file, $$"""{"format": 1, "patch": "Late.esm", "records": [{"record": "{{record}}"}{{(sig == "XSAD" ? ", {\"record\": \"B_Cell\"}" : "")}}], "newRecords": [{"record": "Late_K0"}]}""");
        var (code, stdout, stderr) = Proof("--expect", file);
        Assert.True(code == (line == null ? 0 : 1), stdout + stderr);
        if (line == null) return;
        Assert.Matches(@"UNEXPECTED   \w{4} [0-9A-F]{6}:Base\.esm " + record + ": " + line, stdout);
        Assert.Contains("1 unexpected change)", ExeTests.ResultLine(stdout));

        // the starter file holds the link by the record it names
        var starter = Path.Combine(game.Dir, "starter.json");
        Assert.Equal(0, Proof("--write-expect", starter).Code);
        Assert.Contains("\"000801:Extra.esm\"", File.ReadAllText(starter));
        (code, stdout, stderr) = Proof("--expect", starter);
        Assert.True(code == 0, stdout + stderr);
    }

    // ---- what a review found: ways a wrong patch could pass, or a right one fail ----

    static IEnumerable<IFormLinkGetter<IStarfieldMajorRecordGetter>> Links(params FormKey[] keys) => keys.Select(k => k.ToLink<IStarfieldMajorRecordGetter>());

    /// <summary>A base whose form list holds its keywords A, B, C (D is the last keyword).</summary>
    static Game WithList(out FormKey[] k)
    {
        FormKey[] made = [];
        var g = new Game(changeBase: b =>
        {
            made = [.. b.Keywords.Select(x => x.FormKey), b.Keywords.AddNew("PB_KeyC").FormKey, b.Keywords.AddNew("PB_KeyD").FormKey];
            b.FormLists.Single().Items.SetTo(Links(made[..3]));
        });
        k = made;
        return g;
    }

    static string ListFile(string changes) => $$"""{"record": "PB_List", "changes": [{{changes}}], "subrecords": ["LNAM"]}""";
    static void SetList(Game g, params FormKey[] keys) => g.WritePatch((p, b, s) => p.FormLists.GetOrAddAsOverride(b.FormLists.Single()).Items.SetTo(Links(keys)));

    [Fact]
    public void A_swapped_entry_is_one_removed_and_one_added()
    {
        using var g = WithList(out var k);
        SetList(g, k[0], k[1], k[3]);
        Clean(g.Prove(ListFile($$"""{"field": "Items", "adds": ["{{k[3]}}"], "removes": ["{{k[2]}}"]}""")));
        Clean(g.Run(PatchProof.Starter(g.Run())));
        // the value given for the place is the new entry's; the entry taken out of it still has to be expected
        Rows(g.Prove(ListFile($$"""{"field": "Items[2]", "value": "{{k[3]}}"}""")), (ProofKind.Unexpected, $"Items[2]: removed: {k[2]}"));
        Rows(g.Prove(ListFile($$"""{"field": "Items[2]", "value": "{{k[2]}}"}""")), (ProofKind.NotMet, $"expected {k[2]}, the patch has {k[3]}"), (ProofKind.Unexpected, "removed"));
    }

    [Fact]
    public void The_starter_holds_swapped_entries_to_their_places()
    {
        using var g = WithList(out var k);
        SetList(g, k[3], g.Misc, k[2]);
        var x = PatchProof.Starter(g.Run());
        Clean(g.Run(x));
        SetList(g, g.Misc, k[3], k[2]);
        Rows(g.Run(x), (ProofKind.NotMet, "Items[0]: expected"), (ProofKind.NotMet, "Items[1]: expected"));
    }

    [Fact]
    public void The_starter_holds_a_reordered_list_to_its_order()
    {
        using var g = WithList(out var k);
        SetList(g, k[1], k[0], k[2]);
        var x = PatchProof.Starter(g.Run());
        Assert.Equal("reordered", Assert.Single(Assert.Single(x.Records).Changes).Change);
        Clean(g.Run(x));
        SetList(g, k[2], k[1], k[0]);
        Rows(g.Run(x), (ProofKind.NotMet, "Items: expected"));
    }

    [Fact]
    public void An_entry_given_by_its_record_alone_doesnt_take_one_given_in_full()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => p.LeveledItems.GetOrAddAsOverride(b.LeveledItems.Single()).Entries!.AddRange([Game.Entry(g.Misc, 4), Game.Entry(g.Misc, 5)]));
        var x = PatchProof.Starter(g.Run());
        var adds = Assert.Single(Assert.Single(x.Records).Changes).Adds!;
        Assert.Contains("Level=4", adds[0]);
        adds.Clear();
        adds.AddRange([g.Misc.ToString(), Assert.Single(Assert.Single(g.Run().Overrides).Changes, c => c.After!.Contains("Level=4")).After!]);
        Clean(g.Run(x));
    }

    [Fact]
    public void Two_new_records_of_one_name_dont_pass_as_one()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => { p.Keywords.AddNew("PP_New"); p.Globals.AddNew("PP_New"); });
        Rows(g.Prove("", """, "newRecords": [{"record": "PP_New"}]"""), (ProofKind.NotMet, "2 new records have this name"));
    }

    [Fact]
    public void Values_that_print_alike_have_different_texts()
    {
        Assert.NotEqual(PatchValues.Text(new Percent(0.501)), PatchValues.Text(new Percent(0.504)));
        Assert.Equal("0.501", PatchValues.Text(new Percent(0.501)));
        Assert.Equal("P3Float{x=1.5, y=0, z=1E-05}", PatchValues.Text(new P3Float(1.5f, 0, 0.00001f)));
        Assert.NotEqual(PatchValues.Text(new TimeOnly(1, 2, 3)), PatchValues.Text(new TimeOnly(1, 2, 4)));
    }

    [Fact]
    public void A_master_copy_mutagen_cant_read_is_not_checked_and_no_older_copy_stands_in()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        PatchProofResult Damaged(string plugin, string more = "") => g.With(lo =>
        {
            ReadRepair.Remember(lo.Plugins.Single(p => p.FileName == plugin).Mod, [], [g.Misc]);
            var x = PatchExpectations.Parse($$"""{"format": 1, "patch": "PpPatch.esm"{{more}}, "records": [{"record": "{{g.Misc}}", "changes": [{"field": "Value"}], "subrecords": ["DATA"]}]}""", out _);
            return PatchProof.Run(new(lo, Patch) { Expect = x });
        });
        Rows(Damaged(Second), (ProofKind.NotChecked, "Mutagen can't read PpSecond.esm's copy"));   // and nothing is called not met
        Clean(Damaged(Base));   // an older copy that isn't used
        Clean(Damaged(Second, $", \"against\": \"{Base}\""));   // nor is a newer one than the file asks for
        Rows(Damaged(Second, $", \"against\": \"{Second}\""), (ProofKind.NotChecked, "Mutagen can't read PpSecond.esm's copy"));
    }

    [Fact]
    public void One_half_of_a_male_and_female_pair_is_a_value_not_an_entry()
    {
        using var g = new Game(changeBase: b => b.Races.AddNew("PB_Race").Height = new GenderedItem<float>(1, 1));
        void Write(float male, float female) => g.WritePatch((p, b, s) => p.Races.GetOrAddAsOverride(b.Races.Single()).Height = new GenderedItem<float>(male, female));
        Write(1.1f, 1);
        var x = PatchProof.Starter(g.Run());
        var c = Assert.Single(Assert.Single(x.Records).Changes);
        Assert.Equal(("Height[0]", "1.1"), (c.Field, c.ValueText));
        Clean(g.Run(x));
        Write(1, 1.1f);
        Rows(g.Run(x), (ProofKind.NotMet, "Height[0]: no difference"), (ProofKind.Unexpected, "Height[1]"));
    }

    [Fact]
    public void A_field_mutagen_cant_read_in_a_masters_copy_is_not_checked()
    {
        IStarfieldModGetter? b0 = null;
        using var g = new Game(changeBase: b => { b.Locations.AddNew("PB_Loc").Name = "Made-up Place"; b0 = b; },
            changeSecond: s => s.Locations.GetOrAddAsOverride(b0!.Locations.Single()));
        g.WritePatch((p, b, s) => p.Locations.GetOrAddAsOverride(s.Locations.Single()));
        var good = File.ReadAllBytes(Path.Combine(g.Dir, Second));
        void Damage(string file) => g.Edit(file, b => PluginEdit.Rewrite(b, b[..(24 + (int)Bytes.U32(b, 4))], (rec, stored) => rec.Sig != "LCTN" ? null : new PluginEdit.RecordChange(rec.FormId,
            _ => PluginEdit.PackFields(Subrecords.Parse(PluginEdit.Body(b, rec), out var _).Where(f => f.Type != "YNAM").Append(("YNAM", new byte[] { 1 }))))));
        Damage(Base);
        Assert.Empty(Assert.Single(g.Run().Overrides).NotChecked);   // the patch is compared with PpSecond.esm's copy
        Damage(Second);
        var o = Assert.Single(g.Run().Overrides);
        Assert.Contains(o.NotChecked, n => n.StartsWith("PpSecond.esm's copy, field "));
        var field = Assert.Single(o.UnreadFields);
        var r = g.Prove($$"""{"record": "PB_Loc", "changes": [{"field": "{{field}}"}], "subrecords": ["YNAM"]}""");
        Assert.False(r.Complete, Show(r));
        Assert.Equal(0, r.Count(ProofKind.NotMet));   // it wasn't compared, so it isn't called the same
        // a value that was compared is still held to the file
        g.Edit(Second, _ => good);
        g.WritePatch((p, b, s) => p.Locations.GetOrAddAsOverride(s.Locations.Single()).Name = "Other Place");
        Damage(Second);
        r = g.Prove("""{"record": "PB_Loc", "changes": [{"field": "Name", "value": "Third Place"}]}""");
        Assert.Contains(r.Rows, w => w.Kind == ProofKind.NotMet && w.Text == "Name: expected Third Place, the patch has Other Place");
    }

    // ---- partial forms ----

    /// <summary>An override of keyword A that holds only its EditorID and what set gives it.</summary>
    static void PartialKeyword(StarfieldMod m, IStarfieldModGetter b, Action<Keyword> set)
    {
        var k = m.Keywords.GetOrAddAsOverride(b.Keywords.First(x => x.EditorID == "PB_KeyA"));
        (k.Name, k.Notes) = (null, null);
        k.MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag;
        set(k);
    }

    [Fact]
    public void A_masters_partial_form_is_layered_over_the_copy_before_it()
    {
        IStarfieldModGetter? b0 = null;
        using var g = new Game(changeBase: b => { b.Keywords.First().Notes = "made-up notes"; b0 = b; },
            changeSecond: s => PartialKeyword(s, b0!, k => k.Name = "Second's name"));
        g.WritePatch((p, b, s) =>
        {
            var k = p.Keywords.GetOrAddAsOverride(b.Keywords.First());
            k.Name = "Second's name";
        });
        var o = Assert.Single(g.Run().Overrides);
        Assert.Empty(o.Changes);   // the name is Second's, the notes are Base's
        Assert.Equal((Second, Base), (o.Against, o.BytesAgainst));   // the bytes need a whole record
        Assert.Equal(["FULL"], o.Subrecords);
    }

    [Fact]
    public void A_partial_form_in_the_patch_removes_nothing()
    {
        using var g = new Game(changeBase: b => b.Keywords.First().Notes = "made-up notes");
        g.WritePatch((p, b, s) => PartialKeyword(p, b, k => k.Name = "Patch's name"));
        var o = Assert.Single(g.Run().Overrides);
        Assert.Equal([("Name", "added")], o.Changes.Select(c => (c.Path, c.Kind)));
        Assert.Equal([PatchProof.HeaderFlags, "FULL"], o.Subrecords);
    }

    // ---- deleted, moved, new ----

    [Fact]
    public void A_deleted_override_is_one_change()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => p.MiscItems.GetOrAddAsOverride(s.MiscItems.Single()).IsDeleted = true);
        Rows(g.Prove(""), (ProofKind.Unexpected, "the patch deletes this record"));
        Clean(g.Prove("""{"record": "PB_Misc", "changes": [{"field": "(deleted)"}]}"""));
    }

    [Fact]
    public void A_placed_object_under_another_cell_is_a_change()
    {
        PlacedObject? placed = null;
        static Cell Cell(StarfieldMod m, string name) => new(m) { EditorID = name };
        static void Add(StarfieldMod m, params Cell[] cells) => m.Cells.Add(new CellBlock { SubBlocks = [new CellSubBlock { Cells = [.. cells] }] });
        Cell one = null!, two = null!;
        using var g = new Game(changeBase: b =>
        {
            (one, two) = (Cell(b, "PB_CellOne"), Cell(b, "PB_CellTwo"));
            placed = new PlacedObject(b) { EditorID = "PB_Ref", Base = b.MiscItems.Single().ToNullableLink<IPlaceableObjectGetter>() };
            one.Temporary.Add(placed);
            Add(b, one, two);
        });
        void Write(FormKey cell) => g.WritePatch((p, b, s) =>
        {
            var c = new Cell(cell, p.StarfieldRelease) { EditorID = cell == one.FormKey ? "PB_CellOne" : "PB_CellTwo" };
            c.Temporary.Add(placed!.DeepCopy());
            Add(p, c);
        });
        Write(two.FormKey);
        var r = g.Run();
        var moved = Assert.Single(r.Overrides.Single(o => o.Key == placed!.FormKey).Changes);
        Assert.Equal((PatchProof.ParentCell, "moved", two.FormKey.ToString()), (moved.Path, moved.Kind, moved.After));
        Clean(g.Run(PatchProof.Starter(r)));
        Write(one.FormKey);
        Assert.Empty(g.Run().Overrides.Single(o => o.Key == placed!.FormKey).Changes);
    }

    [Fact]
    public void New_records_are_held_against_the_file_too()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => p.Keywords.AddNew("PP_New"));
        Rows(g.Prove(""), (ProofKind.Unexpected, "PP_New: new record"));
        Clean(g.Prove("", """, "newRecords": [{"record": "PP_New"}]"""));
        Rows(g.Prove("", """, "newRecords": [{"record": "PP_New"}, {"record": "PP_Other"}]"""), (ProofKind.NotMet, "PP_Other: the patch doesn't add this record"));
        Rows(g.Prove("""{"record": "PP_New"}""", """, "newRecords": [{"record": "PP_New"}]"""), (ProofKind.NotMet, "it is a new record of the patch"));
    }

    // ---- what can't be compared ----

    [Fact]
    public void A_patch_that_isnt_loaded_or_a_file_for_another_patch_is_an_error()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        File.Delete(Path.Combine(g.Dir, Second));
        var r = g.With(lo => PatchProof.Run(new(lo, Patch)));
        Assert.Contains($"master {Second} is missing", r.Error);
        Assert.StartsWith("CANNOT CHECK", PatchProof.Summary(r));
        Assert.False(r.Complete || r.AsExpected);
        g.Masters();
        Assert.Contains("is for Other.esm", g.Run(PatchExpectations.Parse("""{"format": 1, "patch": "Other.esm"}""", out _)).Error);
    }

    [Fact]
    public void A_master_record_whose_data_cant_be_split_is_not_checked()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => p.LeveledItems.GetOrAddAsOverride(b.LeveledItems.Single()));
        g.Edit(Base, b =>
        {
            int rec = IndexOf(b, [.. "LVLI"u8, .. new byte[4]]) + 16;
            int edid = IndexOf(b[rec..], "EDID"u8.ToArray()) + rec;
            BitConverter.TryWriteBytes(b.AsSpan(edid + 4), (ushort)60000);
            return b;
        });
        var r = g.Prove("""{"record": "PB_Leveled"}""");
        Assert.False(r.Complete, Show(r));
        Assert.StartsWith("NOT PROVEN", PatchProof.Summary(r));
        Assert.Equal(0, g.Prove("""{"record": "PB_Leveled", "subrecords": ["LLCT"]}""").Count(ProofKind.NotMet));   // it wasn't compared
    }

    // ---- the file ----

    [Theory]
    [InlineData("""{"record": "X", "feild": 1}""", "feild")]
    [InlineData("""{"record": "X", "changes": [{"field": ""}]}""", "no \"field\"")]
    [InlineData("""{"record": "X", "changes": [{"field": "A", "change": "swapped"}]}""", "it can be changed, added")]
    [InlineData("""{"record": "X", "changes": [{"field": "A", "adds": []}]}""", "name no entry")]
    [InlineData("""{"record": "X", "changes": [{"field": "A", "adds": ["B"], "value": 1}]}""", "not both")]
    [InlineData("""{"record": "X", "changes": [{"field": "A", "value": [1]}]}""", "must be text")]
    [InlineData("""null""", "entry 1 of \"records\" in the file is null")]
    [InlineData("""{"record": null}""", "is null")]
    [InlineData("""{"record": ""}""", "is empty")]
    [InlineData("""{"record": "X", "changes": [{"field": "A", "value": null}]}""", "\"change\": \"removed\"")]
    public void A_file_with_a_mistake_is_refused_and_says_where(string record, string why)
    {
        Assert.Null(PatchExpectations.Parse($$"""{"format": 1, "patch": "P.esm", "records": [{{record}}]}""", out var error));
        Assert.Contains(why, error);
    }

    [Fact]
    public void A_file_of_a_later_format_is_refused()
    {
        Assert.Null(PatchExpectations.Parse("""{"format": 2, "patch": "P.esm"}""", out var error));
        Assert.Contains("format 1", error);
    }

    // ---- printing ----

    [Fact]
    public void A_cut_report_says_so_and_the_counts_match_the_rows()
    {
        using var g = new Game();
        g.WritePatch((p, b, s) => { ThreeChanges(g, p, b, s); p.MiscItems.Single().Weight = 3; });
        var r = g.Prove("");
        var lines = PatchProof.Lines(r, 2).ToList();
        Assert.Equal(2, lines.Count(l => l.StartsWith("UNEXPECTED")));
        Assert.Contains($"... and {r.Rows.Count - 2} more rows (--max 0 or --json lists them all)", lines);
        Assert.Contains($"{r.Rows.Count} unexpected changes", PatchProof.Summary(r));
        Assert.All(PatchProof.Lines(r, 0), l => Assert.DoesNotContain('\n', l));
        Assert.Contains("more characters)", Show(r));
        var j = System.Text.Json.JsonDocument.Parse(PatchProof.Json(r).ToJsonString()).RootElement;
        Assert.Equal(r.Rows.Count, j.GetProperty("rows").GetArrayLength());
        Assert.Equal(r.Rows.Count, j.GetProperty("unexpected").GetInt32());
        Assert.EndsWith("xend", j.GetProperty("overrides").EnumerateArray().SelectMany(o => o.GetProperty("changes").EnumerateArray()).Single(c => c.GetProperty("path").GetString() == "Name").GetProperty("after").GetString());
    }

    // ---- the command line (joined in 0.37.1) ----

    static (int Code, string Out, string Err) Proof(Game g, params string[] args) =>
        ExeTests.RunSplit(["patch", "proof", Path.Combine(g.Dir, Patch), "--data", g.Dir, .. args]);

    static string ExpectFile(Game g, string records)
    {
        var p = Path.Combine(g.Dir, "expect.json");
        File.WriteAllText(p, $$"""{"format": 1, "patch": "{{Patch}}", "records": [{{records}}]}""");
        return p;
    }

    [Fact]
    public void A_record_with_more_than_200_changes_is_proven_in_full()
    {
        using var g = new Game(b => { for (int i = 0; i < 250; i++) b.Keywords.AddNew($"PB_Many{i}"); });
        g.WritePatch((p, b, s) => p.FormLists.GetOrAddAsOverride(b.FormLists.Single()).Items.AddRange(
            b.Keywords.Where(k => k.EditorID!.StartsWith("PB_Many")).Select(k => k.ToLink<IStarfieldMajorRecordGetter>())));
        var r = g.Run();
        Assert.Equal(250, Assert.Single(r.Overrides).Changes.Count);
        Clean(g.Run(PatchProof.Starter(r)));
    }

    [Fact]
    public void A_list_that_moved_and_gained_an_entry_is_not_only_an_added_entry()
    {
        using var g = new Game(b => { b.FormLists.Single().Items.Add(b.Keywords.Last().ToLink<IStarfieldMajorRecordGetter>()); });
        g.WritePatch((p, b, s) =>
        {
            var l = p.FormLists.GetOrAddAsOverride(b.FormLists.Single());
            var (first, second) = (l.Items[0], l.Items[1]);
            l.Items.Clear();
            l.Items.AddRange([second, first, g.Misc.ToLink<IStarfieldMajorRecordGetter>()]);
        });
        var adds = $$"""{"field": "Items", "adds": ["{{g.Misc}}"]}""";
        Rows(g.Prove($$"""{"record": "PB_List", "changes": [{{adds}}], "subrecords": ["LNAM"]}"""), (ProofKind.Unexpected, "Items: reordered"));
        Clean(g.Prove($$"""{"record": "PB_List", "changes": [{{adds}}, {"field": "Items", "change": "reordered"}], "subrecords": ["LNAM"]}"""));
        Clean(g.Run(PatchProof.Starter(g.Run())));
    }

    [Fact]
    public void Exe_the_exit_code_says_whether_the_patch_is_as_expected()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        const string misc = """{"record": "PB_Misc", "changes": [{"field": "Value", "value": 9}], "subrecords": ["DATA"]}""";
        var r = Proof(g, "--expect", ExpectFile(g, misc));
        Assert.Equal((0, "RESULT: AS EXPECTED (1 override, 0 new records)"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.Contains($"compared with {Second}: 1 override", r.Out);

        r = Proof(g, "--expect", ExpectFile(g, misc.Replace("9", "8")));
        Assert.Equal((1, "RESULT: NOT AS EXPECTED (1 override, 0 new records; 1 expectation not met)"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.Contains("Value: expected 8, the patch has 9", r.Out);

        r = Proof(g, "--expect", ExpectFile(g, misc.Replace(""", "subrecords": ["DATA"]""", "")));
        Assert.Equal((2, "RESULT: NOT PROVEN (1 override, 0 new records; 1 thing not checked)"), (r.Code, ExeTests.ResultLine(r.Out)));

        r = Proof(g, "--expect", ExpectFile(g, ""), "--json");
        Assert.Equal(1, r.Code);
        using var doc = System.Text.Json.JsonDocument.Parse(r.Out);
        var o = doc.RootElement;
        Assert.Equal((Patch, 1, 2, false, true), (o.GetProperty("patch").GetString(), o.GetProperty("exitCode").GetInt32(), o.GetProperty("unexpected").GetInt32(),
            o.GetProperty("asExpected").GetBoolean(), o.GetProperty("complete").GetBoolean()));
        Assert.StartsWith("NOT AS EXPECTED (", o.GetProperty("result").GetString());
    }

    [Fact]
    public void Exe_max_cuts_the_rows_and_says_so()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        var file = ExpectFile(g, "");
        var r = Proof(g, "--expect", file, "--max", "1");
        Assert.Contains("... and 1 more rows (--max 0 or --json lists them all)", r.Out);
        Assert.Equal("RESULT: NOT AS EXPECTED (1 override, 0 new records; 2 unexpected changes)", ExeTests.ResultLine(r.Out));
        Assert.DoesNotContain("more rows", Proof(g, "--expect", file, "--max", "0").Out);
    }

    [Fact]
    public void Exe_a_written_file_passes_and_then_names_what_a_masters_update_changes()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        var file = Path.Combine(g.Dir, "new.json");
        var r = Proof(g, "--write-expect", file);
        Assert.Equal((0, "RESULT: WRITTEN (new.json: 1 change in 1 override, 0 new records)"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.Equal(0, Proof(g, "--expect", file).Code);

        // the file may have been corrected by hand, so it is never replaced
        File.AppendAllText(file, "\n// mine\n");
        r = Proof(g, "--write-expect", file);
        Assert.Equal((2, "RESULT: CANNOT CHECK (the --write-expect file already exists)"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.EndsWith("// mine\n", File.ReadAllText(file));

        g.Masters(changeSecond: s => s.MiscItems.Single().Weight = 4);
        r = Proof(g, "--expect", file);
        Assert.Equal(1, r.Code);
        Assert.Contains("Weight: changed: 4 -> 0", r.Out);
    }

    [Fact]
    public void Exe_against_compares_with_that_masters_copy_and_the_file_keeps_it()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        var file = Path.Combine(g.Dir, "base.json");
        var r = Proof(g, "--write-expect", file, "--against", Base);
        Assert.Equal(0, r.Code);
        Assert.Contains($"compared with {Base}: 1 override", r.Out);
        r = Proof(g, "--expect", file);
        Assert.Equal(0, r.Code);
        Assert.Contains($"compared with {Base}: 1 override", r.Out);
        r = Proof(g, "--write-expect", Path.Combine(g.Dir, "none.json"), "--against", "Nope.esm");
        Assert.Equal(2, r.Code);
        Assert.Contains("\"against\" names Nope.esm, which isn't a master of", ExeTests.ResultLine(r.Out));
        Assert.False(File.Exists(Path.Combine(g.Dir, "none.json")));
    }

    [Fact]
    public void Exe_a_load_order_is_read_and_another_build_of_the_patch_is_refused()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        var file = ExpectFile(g, """{"record": "PB_Misc", "changes": [{"field": "Value", "value": 9}], "subrecords": ["DATA"]}""");
        var order = Path.Combine(g.Dir, "Plugins.txt");
        File.WriteAllLines(order, new[] { Base, Second, Patch }.Select(p => "*" + p));
        var built = Path.Combine(g.Sub("built"), Patch);
        File.Copy(Path.Combine(g.Dir, Patch), built);
        (int Code, string Out, string Err) InOrder(string patch, params string[] more) =>
            ExeTests.RunSplit(["patch", "proof", patch, "--expect", file, "--plugins", order, "--data", g.Dir, .. more]);
        Assert.Equal(0, InOrder(Patch).Code);
        Assert.Equal(0, InOrder(built).Code);   // the same bytes

        g.WritePatch((p, b, s) => p.MiscItems.GetOrAddAsOverride(s.MiscItems.Single()).Value = 10);
        var r = InOrder(built);
        Assert.Equal((2, "RESULT: CANNOT CHECK (the load order has another build of the patch)"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.Equal(0, InOrder(built, "--extra-data", g.Sub("built")).Code);
        Assert.Equal(1, InOrder(Patch).Code);

        File.WriteAllLines(order, new[] { Base, Patch }.Select(p => "*" + p));   // a master is off: nothing older stands in for it
        r = InOrder(Patch);
        Assert.Equal(2, r.Code);
        Assert.Contains($"master {Second} is missing or inactive", ExeTests.ResultLine(r.Out));
    }

    [Theory]
    [InlineData("no --expect or --write-expect")]
    [InlineData("--expect with --write-expect", "--expect", "a.json", "--write-expect", "b.json")]
    [InlineData("--against with --expect", "--expect", "a.json", "--against", "PpBase.esm")]
    [InlineData("--masters-dir with a load order", "--expect", "a.json", "--plugins", "Plugins.txt", "--masters-dir", ".")]
    [InlineData("--write-expect names a mod file", "--write-expect", "PpBase.esm")]
    [InlineData("--max needs a whole number", "--expect", "a.json", "--max", "many")]
    [InlineData("patch proof doesn't take --plugin", "--plugin", "a.esm")]
    [InlineData("the expectation file can't be used", "--expect", "no-such-file.json")]
    [InlineData("--log is the same file as the --write-expect file", "--write-expect", "new-a.json", "--log", "new-a.json")]
    public void Exe_what_does_not_fit_is_refused_and_named(string why, params string[] args)
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        var r = Proof(g, args);
        Assert.Equal((2, $"RESULT: CANNOT CHECK ({why})"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.NotEqual("", r.Err);
    }

    [Fact]
    public void Exe_a_damaged_expectation_file_is_named_in_clean_sentences()
    {
        using var g = new Game();
        g.WritePatch(MiscTo9);
        var bad = Path.Combine(g.Dir, "bad.json");
        File.WriteAllText(bad, "{bad");
        var r = Proof(g, "--expect", bad);
        Assert.Equal((2, "RESULT: CANNOT CHECK (the expectation file can't be used)"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.Contains("not a usable expectation file", r.Err);
        Assert.Contains(". Correct it, or write a new one with --write-expect.", r.Err);
        Assert.DoesNotContain(".. ", r.Err);
    }
}
