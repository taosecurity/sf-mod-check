// `edit --rename-editorids` (0.37.0): new EditorIDs for the plugin's own records and nothing else, refused when a name is
// taken, with a warning for each record that something finds by name. Made-up plugins only (World).
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class EditRenameTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    static (int Code, string Stdout, string Stderr) Edit(World w, string input, string outName, params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = EditCommand.Run([input, "--out", Path.Combine(w.Dir, outName), "--data", w.Dir, .. args], "9.9.9", "byline", o, e);
        return (code, o.ToString(), e.ToString());
    }

    static byte[] Out(World w, string outName) => File.ReadAllBytes(Path.Combine(w.Dir, outName));

    /// <summary>Every record's name by its stored FormID.</summary>
    static Dictionary<uint, string?> Names(byte[] b) => PluginEdit.Layout(b).Records.ToDictionary(r => r.FormId, r => RecordIndex.EditorId(PluginEdit.Body(b, r)));

    /// <summary>The names that differ between the two files, sorted. Everything else in them must be the same.</summary>
    static string[] Renamed(byte[] before, byte[] after)
    {
        var (a, b) = (PluginEdit.Layout(before), PluginEdit.Layout(after));
        Assert.Equal(before.AsSpan(0, 24 + (int)a.HeaderSize), after.AsSpan(0, 24 + (int)b.HeaderSize));
        Assert.Equal(a.Records.Select(r => (r.Sig, r.FormId, r.Flags)), b.Records.Select(r => (r.Sig, r.FormId, r.Flags)));
        foreach (var (x, y) in a.Records.Zip(b.Records))
            Assert.Equal(Rest(before, x), Rest(after, y));
        var (old, made) = (Names(before), Names(after));
        return old.Where(n => n.Value != made[n.Key]).Select(n => $"{n.Value} -> {made[n.Key]}").Order(StringComparer.Ordinal).ToArray();

        static string[] Rest(byte[] file, RawRecord r) =>
            Subrecords.Parse(PluginEdit.Body(file, r), out _).Where(f => f.Type != "EDID").Select(f => f.Type + Convert.ToHexString(f.Data)).ToArray();
    }

    [Theory]
    [InlineData("=New_", "Thing", "New_Thing")]
    [InlineData("=New_", "New_Thing", "New_Thing")]
    [InlineData("Old_=New_", "Old_Thing", "New_Thing")]
    [InlineData("Old_=New_", "My_Old_Old_Thing", "My_New_New_Thing")]
    [InlineData("Old_=New_", "old_Thing", "old_Thing")]
    [InlineData("Old_=AbcOld_", "Old_Thing", "AbcOld_Thing")]
    [InlineData("Old_=AbcOld_", "AbcOld_Thing", "AbcOld_Thing")]
    [InlineData("Old_=AbcOld_", "AbcOld_Of_Old_Thing", "AbcOld_Of_AbcOld_Thing")]
    [InlineData("_Old=", "Thing_Old", "Thing")]
    [InlineData("AB=XA", "XAB", "XXA")]
    public void A_name_after_the_rename(string option, string name, string expected)
    {
        var rename = EditorIdRename.Parse(option, out var error);
        Assert.True(rename != null, error);
        Assert.Equal(expected, rename.Apply(name));
    }

    [Theory]
    [InlineData("Old_", "with one = in it")]
    [InlineData("a=b=c", "with one = in it")]
    [InlineData("=", "changes nothing")]
    [InlineData("Old_=Old_", "changes nothing")]
    [InlineData("Old_=New Name", "no spaces or control characters")]
    [InlineData("=New\t", "no spaces or control characters")]
    public void A_bad_value_is_refused_before_anything_is_read(string option, string why)
    {
        Assert.Null(EditCommand.Parse(["a.esm", "--out", "b.esm", "--rename-editorids", option], out var error, out _));
        Assert.StartsWith("--rename-editorids ", error);
        Assert.Contains(why, error);
        Assert.Null(EditCommand.Parse(["a.esm", "--out", "b.esm", "--rename-editorids", "=A_", "--rename-editorids", "=B_"], out error, out _));
        Assert.Contains("once per run", error);
    }

    [Fact]
    public void Only_the_own_records_get_the_prefix_and_nothing_else_changes()
    {
        using var w = new World();
        var input = w.Build("own", mod =>
        {
            mod.Keywords.GetOrAddAsOverride(w.FullMod.Keywords.First(k => k.FormKey == w.FullKw));
            mod.Globals.AddNew("New_Global");   // has the prefix already
        });
        var before = File.ReadAllBytes(input);
        var (code, stdout, stderr) = Edit(w, input, "own-out.esm", "--rename-editorids", "=New_");
        Assert.True(code == 0, stdout + stderr);
        var renamed = Renamed(before, Out(w, "own-out.esm"));
        string[] own = Names(before).Values.OfType<string>().Where(n => n.StartsWith("SFM_")).Order(StringComparer.Ordinal).ToArray();
        Assert.Contains("SFM_Info", own);   // a dialogue line, deep in its quest's groups
        Assert.Equal(own.Select(n => $"{n} -> New_{n}"), renamed);
        foreach (var name in own) Assert.Contains($" {name} -> New_{name} [", stdout);
        Assert.DoesNotContain("TF_Keyword", stdout);
        Assert.Contains($"{own.Length} records renamed; ", stdout.TrimEnd().Split('\n')[^1]);
        Assert.Equal(before, File.ReadAllBytes(input));
    }

    [Fact]
    public void Search_and_replace_changes_only_the_names_that_have_the_text()
    {
        using var w = new World();
        var input = w.Build("some", mod => mod.Globals.AddNew("Other_Global"));
        var (code, stdout, stderr) = Edit(w, input, "some-out.esm", "--rename-editorids", "SFM_Mi=Abc_SFM_Mi");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["SFM_Misc -> Abc_SFM_Misc"], Renamed(File.ReadAllBytes(input), Out(w, "some-out.esm")));
        // again on the new file: it is done already
        (code, stdout, stderr) = Edit(w, Path.Combine(w.Dir, "some-out.esm"), "again.esm", "--rename-editorids", "SFM_Mi=Abc_SFM_Mi");
        Assert.Equal(2, code);
        Assert.Contains("RESULT: REFUSED (None of some-out.esm's own records has an EditorID with SFM_Mi to rename (some have it in other capitals, or renamed already).)", stdout);
    }

    [Fact]
    public void A_compressed_record_is_renamed_and_stays_compressed()
    {
        using var w = new World();
        var input = w.Build("packed");
        var b = File.ReadAllBytes(input);
        var kw = PluginEdit.Layout(b).Records.Single(r => r.Sig == "KYWD");
        b = PluginEdit.Rewrite(b, b.AsSpan(0, 24 + (int)PluginEdit.Layout(b).HeaderSize).ToArray(), (r, _) => r.Offset == kw.Offset ? new(r.FormId, null) { Flags = r.Flags | Flags.Compressed } : null);
        File.WriteAllBytes(input, b);
        var (code, stdout, stderr) = Edit(w, input, "packed-out.esm", "--rename-editorids", "SFM_Key=SFM_NewKey");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["SFM_Keyword -> SFM_NewKeyword"], Renamed(b, Out(w, "packed-out.esm")));
    }

    [Theory]
    [InlineData("SFM_Keyword=sfm_misc", "2 records would have the EditorID ")]                     // the plugin has it, in other capitals
    [InlineData("SFM_Keyword=TF_Global", "is taken: TestFull.esm has a record with that name")]    // a master has it
    [InlineData("SFM_Keyword=Deep_Keyword", "is taken: Deep.esm has a record with that name")]     // a master's master has it
    [InlineData("SFM_Keyword=TF_Emotion", "records would have the EditorID TF_Emotion")]           // an override in the plugin has it
    [InlineData("SFM_Mis=SFM_Lis", null)]                                                          // SFM_Lisc is free
    [InlineData("SFM_Keyword=", "without a name")]
    [InlineData("TF_Emo=New_Emo", "None of taken.esm's own records")]                              // only the override has it
    [InlineData("sfm_=New_", "in other capitals")]
    [InlineData("=SFM_", "starts with SFM_ already")]
    public void A_name_that_is_taken_or_a_rename_of_nothing_is_refused(string option, string? why)
    {
        using var w = new World();
        var deep = Plugin.New("Deep.esm", PluginStyle.Full, "test", "made-up master of a master");
        var deepKw = deep.Keywords.AddNew("Deep_Keyword").FormKey;
        using (var g = new GameData(w.Dir)) PluginWriter.Write(deep, w.Dir, g, NoGap);
        using var game = new GameData(w.Dir);
        foreach (var m in new[] { "Deep.esm", World.Full, World.Medium, World.Light }) game.Open(m);
        var mid = Plugin.New("Mid.esm", PluginStyle.Full, "test", "made-up master");
        mid.FormLists.AddNew("Mid_List").Items.Add(deepKw.ToLink<IStarfieldMajorRecordGetter>());
        PluginWriter.Write(mid, w.Dir, game, NoGap);
        game.Open("Mid.esm");
        var mod = Plugin.New("taken.esm", PluginStyle.Full, "test", "made-up mod");
        mod.Keywords.AddNew("SFM_Keyword");
        mod.MiscItems.AddNew("SFM_Misc");
        mod.Keywords.GetOrAddAsOverride(w.FullMod.Keywords.First(k => k.FormKey == w.FullEmotion));
        PluginWriter.Write(mod, w.Dir, game, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(World.Full), ModKey.FromFileName("Mid.esm")] });
        var input = Path.Combine(w.Dir, "taken.esm");

        var (code, stdout, stderr) = Edit(w, input, "taken-out.esm", "--rename-editorids", option);
        Assert.True(code == (why == null ? 0 : 2), stdout + stderr);
        Assert.Equal(why == null, File.Exists(Path.Combine(w.Dir, "taken-out.esm")));
        if (why == null) return;
        Assert.Contains("RESULT: REFUSED", stdout);
        Assert.Contains(why, stdout);
        Assert.Equal(2, stderr.TrimEnd().Split('\n').Count(l => !l.StartsWith("byline")));   // the reason and the fix
    }

    [Fact]
    public void Two_records_that_shared_a_name_can_still_be_renamed()
    {
        using var w = new World();
        var input = w.Build("twins", mod => { mod.Globals.AddNew("Twin_A"); mod.Keywords.AddNew("Twin_A"); });
        var (code, stdout, stderr) = Edit(w, input, "twins-out.esm", "--rename-editorids", "Twin_=New_");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["Twin_A -> New_A", "Twin_A -> New_A"], Renamed(File.ReadAllBytes(input), Out(w, "twins-out.esm")));
    }

    /// <summary>What the game or another record finds by EditorID is named in a warning, and a game setting keeps its name.</summary>
    [Fact]
    public void Records_found_by_name_are_warned_about()
    {
        using var w = new World();
        var input = w.Build("links", mod =>
        {
            mod.VoiceTypes.AddNew("SFM_Voice");
            mod.Worldspaces.AddNew("SFM_World");
            mod.GameSettings.Add(new GameSettingFloat(mod) { EditorID = "fSFM_Setting", Data = 1f });
            mod.ActorValueModulations.AddNew("SFM_Colors");
            mod.ActorValueModulations.AddNew("SFM_Alone");
            var user = mod.ActorValueModulations.AddNew("SFM_User");
            AddVnam(user, "sfm_colors");
        });
        var (code, stdout, stderr) = Edit(w, input, "links-out.esm", "--rename-editorids", "SFM_=New_");
        Assert.True(code == 0, stdout + stderr);
        var names = Names(Out(w, "links-out.esm")).Values.ToHashSet();
        Assert.Contains("fSFM_Setting", names);
        Assert.Contains("New_Voice", names);
        var warnings = stdout.Split('\n').Select(l => l.TrimEnd()).Where(l => l.StartsWith("WARNING: ") && !l.Contains("localized")).ToList();
        string One(string start) => Assert.Single(warnings, l => l.StartsWith("WARNING: " + start));
        Assert.Contains(@"Sound\Voice\<plugin>\<EditorID>", One("VTYP New_Voice ["));
        Assert.EndsWith("(it was SFM_Voice)", One("VTYP New_Voice ["));
        Assert.Contains(@"Terrain\<EditorID>.btd", One("WRLD New_World ["));
        Assert.Contains("it keeps its name", One("GMST fSFM_Setting ["));
        Assert.Contains("these still have the old name SFM_Colors: New_User [", One("AVMD New_Colors ["));
        Assert.DoesNotContain("Creation Kit", One("AVMD New_Colors ["));
        Assert.Contains("link to it by its EditorID (in VNAM), so change it there too", One("AVMD New_Colors ["));
        const string Advice = "--type AVMD --where \"Entries.Value = SFM_Colors\" --set \"Entries[Value=sfm_colors].Value=New_Colors\"`";
        Assert.EndsWith("On the new file: `sf-mod-check edit <new plugin> --out <another new plugin> " + Advice, One("AVMD New_Colors ["));
        var (then, said, error) = Edit(w, Path.Combine(w.Dir, "links-out.esm"), "links-then.esm", "--type", "AVMD", "--where", "Entries.Value = SFM_Colors", "--set", "Entries[Value=sfm_colors].Value=New_Colors");
        Assert.True(then == 0, said + error);
        Assert.Contains("changed AVMD New_User [", said);
        Assert.Contains(": \"sfm_colors\" -> \"New_Colors\"", said);
        Assert.EndsWith("none in this plugin has the old name SFM_Alone", One("AVMD New_Alone ["));
        Assert.Equal(6, warnings.Count);
        Assert.Contains("6 warnings about records found by their EditorID; ", stdout.TrimEnd().Split('\n')[^1]);

        (code, stdout, _) = Edit(w, input, "links-json.esm", "--rename-editorids", "SFM_=New_", "--json");
        Assert.Equal(0, code);
        Assert.Equal(6, JsonDocument.Parse(stdout).RootElement.GetProperty("warnings").GetArrayLength());

        (code, stdout, _) = Edit(w, input, "links-none.esm", "--rename-editorids", "fSFM_=fNew_");
        Assert.Equal(2, code);
        Assert.Contains("REFUSED (Only game settings have fSFM_ in their EditorID", stdout);
    }

    /// <summary>A command for the user to run holds no name that a shell would read as more than a name.</summary>
    [Fact]
    public void A_name_with_other_signs_comes_without_a_command()
    {
        using var w = new World();
        var input = w.Build("signs", mod =>
        {
            mod.ActorValueModulations.AddNew("SFM_$(Colors)");
            AddVnam(mod.ActorValueModulations.AddNew("SFM_User"), "SFM_$(Colors)");
        });
        var (code, stdout, stderr) = Edit(w, input, "signs-out.esm", "--rename-editorids", "SFM_=New_");
        Assert.True(code == 0, stdout + stderr);
        var warning = Assert.Single(stdout.Split('\n'), l => l.StartsWith("WARNING: AVMD New_$(Colors) ["));
        Assert.Contains("these still have the old name SFM_$(Colors): New_User [", warning);
        Assert.DoesNotContain("sf-mod-check edit", warning);
    }

    static void AddVnam(ActorValueModulation user, string name) => (user.Entries ??= []).Add(new ActorValueModulationEntry { Name = "Main", Value = name });

    /// <summary>A message the input had already may name a record by its old name, and the new file's by its new one.</summary>
    [Fact]
    public void An_error_the_input_had_is_no_new_one_under_the_new_name()
    {
        using var w = new World();
        var missing = new FormKey(ModKey.FromFileName(World.Full), 0xABCDE);
        var input = w.Build("broken", mod => mod.MiscItems.First().Keywords!.Add(missing.ToLink<IKeywordGetter>()));
        Assert.Contains(w.Check(input).Findings, f => f.Severity == "ERROR" && f.Text.Contains("SFM_Misc"));
        var (code, stdout, stderr) = Edit(w, input, "broken-out.esm", "--rename-editorids", "=New_");
        Assert.True(code == 0, stdout + stderr);
    }

    /// <summary>The diff proof takes the new EditorIDs, as written, and no other change.</summary>
    [Theory]
    [InlineData("New_SFM_Misc\0", "New_SFM_Mist\0", "MISC New_SFM_Mist ")]          // a wrong name
    [InlineData("New_SFM_List\0", null, "FLST New_SFM_List ")]                      // something else in a renamed record
    [InlineData("TF_Keyword\0", "TF_Keywurd\0", "KYWD TF_Keywurd ")]                // an override's name
    public void The_diff_proof_catches_any_other_change(string find, string? replace, string named)
    {
        using var w = new World();
        var input = w.Build("proof", mod => mod.Keywords.GetOrAddAsOverride(w.FullMod.Keywords.First(k => k.FormKey == w.FullKw)));
        EditProof.CorruptForTest = bytes =>
        {
            var at = bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(find));
            if (replace != null) Encoding.ASCII.GetBytes(replace).CopyTo(bytes, at);
            else bytes[bytes.AsSpan(at).IndexOf("LNAM"u8) + at + 6] ^= 1;
            return bytes;
        };
        try
        {
            var (code, stdout, stderr) = Edit(w, input, "proof-out.esm", "--rename-editorids", "=New_");
            Assert.True(code == 1, stdout + stderr);
            Assert.Contains("proof diff: FAILED: " + named, stdout);
        }
        finally { EditProof.CorruptForTest = null; }
        Assert.False(File.Exists(Path.Combine(w.Dir, "proof-out.esm")));
    }

    [Fact]
    public void Renaming_goes_with_the_other_edits()
    {
        using var w = new World();
        var spare = Plugin.New("Spare.esm", PluginStyle.Full, "test", "made-up spare master");
        spare.Keywords.AddNew("New_SFM_Keyword");   // taken only while the plugin has this master
        using var game = new GameData(w.Dir);
        PluginWriter.Write(spare, w.Dir, game, NoGap);
        foreach (var m in new[] { "Spare.esm", World.Full }) game.Open(m);
        var mod = Plugin.New("all.esm", PluginStyle.Full, "test", "made-up mod");
        var kw = mod.Keywords.AddNew("SFM_Keyword");
        mod.MiscItems.AddNew("SFM_Misc").Keywords = [kw.ToLink<IKeywordGetter>(), w.FullKw.ToLink<IKeywordGetter>()];
        mod.Messages.Add(new Message(mod) { EditorID = "SFM_Message", Description = "old words" });
        PluginWriter.Write(mod, w.Dir, game, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("Spare.esm"), ModKey.FromFileName(World.Full)] });
        var input = Path.Combine(w.Dir, "all.esm");

        var (code, stdout, _) = Edit(w, input, "all-no.esm", "--rename-editorids", "=New_");
        Assert.True(code == 2 && stdout.Contains("Spare.esm has a record with that name"), stdout);
        (code, stdout, var stderr) = Edit(w, input, "all-out.esm", "--rename-editorids", "=New_", "--drop-master", "Spare.esm", "--set-light", "--set-text", "SFM_Message", "--text", "new words");
        Assert.True(code == 0, stdout + stderr);
        var made = Out(w, "all-out.esm");
        var (style, masters, _, records) = PluginEdit.Layout(made);
        Assert.Equal(Style.Light, style);
        Assert.Equal([World.Full], masters);
        Assert.Equal(["New_SFM_Keyword", "New_SFM_Message", "New_SFM_Misc"], Names(made).Values.Order(StringComparer.Ordinal));
        var text = Subrecords.Parse(PluginEdit.Body(made, records.Single(r => r.Sig == "MESG")), out _).Single(f => f.Type == "DESC").Data;
        Assert.Equal("new words\0", Encoding.UTF8.GetString(text));
    }

    /// <summary>Up to 20 renamed records are named one by one; more are counted by type, and --json has each.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(21)]
    public void Many_renamed_records_are_counted_by_type(int globals)
    {
        using var w = new World();
        var input = w.Build("many", mod => { for (int i = 0; i < globals; i++) mod.Globals.AddNew($"Many_{i:D2}"); });
        var (code, stdout, stderr) = Edit(w, input, "many-out.esm", "--rename-editorids", "Many_=New_");
        Assert.True(code == 0, stdout + stderr);
        var lines = stdout.Split('\n').Where(l => l.StartsWith("renamed ")).ToList();
        if (globals == 20) { Assert.Equal(20, lines.Count); Assert.StartsWith("renamed GLOB Many_00 -> New_00 [", lines[0]); }
        else Assert.Equal("renamed 21 GLOB: Many_00 -> New_00, Many_01 -> New_01, Many_02 -> New_02 and 18 more", Assert.Single(lines).TrimEnd());

        (code, stdout, _) = Edit(w, input, "many-json.esm", "--rename-editorids", "Many_=New_", "--json");
        Assert.Equal(0, code);
        var edits = JsonDocument.Parse(stdout).RootElement.GetProperty("edits").EnumerateArray().ToList();
        Assert.Equal(globals, edits.Count);
        foreach (var e in edits) JsonShape.Exactly(e, "edits", "edit:string", "record:string", "changed:string", "type:string", "oldEditorId:string", "newEditorId:string");
        Assert.Equal(("rename-editorids", "GLOB", "Many_00", "New_00"), (edits[0].GetProperty("edit").GetString(), edits[0].GetProperty("type").GetString(),
            edits[0].GetProperty("oldEditorId").GetString(), edits[0].GetProperty("newEditorId").GetString()));
    }
}
