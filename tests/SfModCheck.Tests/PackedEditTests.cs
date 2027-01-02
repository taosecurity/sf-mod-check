// Packed data changed by whole edit commands (0.42.0): the options of a bulk edit whose path goes on into a block.
using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using Xunit;
using static SfModCheck.Tests.PackedBlock;

namespace SfModCheck.Tests;

public class PackedEditTests(PackedGame game) : IClassFixture<PackedGame>
{
    readonly string name = $"{Guid.NewGuid():N}";
    string Mod => Path.Combine(game.Data, "Mod.esm");
    string Out(string folder) => Path.Combine(Directory.CreateDirectory(Path.Combine(game.Dir, "edit", name, folder)).FullName, "Mod.esm");

    (int Code, string Out, string Err) Edit(string input, string output, string type, string id, params string[] options)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = EditCommand.Run([input, "--out", output, "--data", game.Data, "--quiet", "--type", type, "--where", $"EditorID = {id}", .. options], "9.9.9", "byline", o, e);
        return (code, o.ToString().ReplaceLineEndings("\n"), e.ToString().ReplaceLineEndings("\n"));
    }

    /// <summary>Changes that must work, in a new file. said: what the report has behind the record.</summary>
    string Ok(string input, string folder, string type, string id, string[] said, params string[] options)
    {
        var (code, o, e) = Edit(input, Out(folder), type, id, options);
        Assert.True(code == 0, o + e);
        Assert.Equal(said, o.Split('\n').Where(l => l.StartsWith("changed ")).Select(l => l[(l.IndexOf("]: ") + 3)..]));
        Assert.DoesNotContain("\nNOTE: ", o);   // until 0.42.0 each report said that nobody had tried packed data in the game
        return Out(folder);
    }

    void Refused(string type, string id, string option, string path, string why)
    {
        var (code, o, e) = Edit(Mod, Out("refused"), type, id, option, path);
        Assert.True(code == 2, o + e);
        Assert.Contains(why, e);
        Assert.False(File.Exists(Out("refused")));
    }

    /// <summary>The stored fields of a record of Mod.esm.</summary>
    static List<(string Type, byte[] Data)> Fields(string file, FormKey key)
    {
        var ids = new IdMap("Mod.esm", Style.Light, [("Base.esm", Style.Full)]);
        List<(string, byte[])>? found = null;
        using var f = new RawFile(file);
        new RawWalker(f, deep: false, (_, _, _) => { })
        {
            OnRecord = r => { if (r.Sig != "TES4" && PluginEdit.KeyFor(ids, r.FormId) == key) found = Subrecords.Parse(PluginEdit.Body(f, r), out _); },
        }.Walk();
        return found!;
    }

    static byte[] Block(string file, FormKey key) => Fields(file, key).Single(x => ReflectionData.IsReflection(x.Data)).Data;
    static void Same(string a, string b) => Assert.True(File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b)));

    [Fact]
    public void A_text_gets_longer_and_back_to_the_same_file()
    {
        var now = Ok(Mod, "a", "LMSW", "P_Swap", ["REFL.Entries[0].OverrideMaterialPath: \"changed.mat\" -> \"a\\much\\longer\\path.mat\""], "--set", "REFL.Entries[0].OverrideMaterialPath=a\\much\\longer\\path.mat");
        Assert.Equal(Swap([game.Keyword.ID], ("a.mat", 0, "a\\much\\longer\\path.mat"), ("c.mat", 0, "d.mat")), Block(now, game.Swap));
        Same(Mod, Ok(now, "b", "LMSW", "P_Swap", ["REFL.Entries[Key=a.mat].OverrideMaterialPath: \"a\\much\\longer\\path.mat\" -> \"changed.mat\""], "--set", "REFL.Entries[Key=a.mat].OverrideMaterialPath=changed.mat"));
    }

    [Fact]
    public void A_block_of_over_65535_bytes_is_changed_whole()
    {
        var now = Ok(Mod, "a", "LMSW", "P_Large", ["REFL.Entries[last].OverrideMaterialPath: \"changed.mat\" -> \"last.mat\""], "--set", "REFL.Entries[last].OverrideMaterialPath=last.mat");
        Assert.Equal(PackedGame.LargeSwap("last.mat"), Block(now, game.Large));
        Same(Mod, Ok(now, "b", "LMSW", "P_Large", ["REFL.Entries[1999].OverrideMaterialPath: \"last.mat\" -> \"changed.mat\""], "--set", "REFL.Entries[1999].OverrideMaterialPath=changed.mat"));
        // one that gets small
        var (code, o, e) = Edit(Mod, Out("d"), "LMSW", "P_Large", "--clear", "REFL.Entries");
        Assert.True(code == 0, o + e);
        Assert.InRange(Block(Out("d"), game.Large).Length, 100, 1000);
        // and one that grows past that size
        var text = new string('x', 60000);
        now = Ok(Mod, "c", "LMSW", "P_Swap", [$"REFL.Entries[0].OverrideMaterialPath: \"changed.mat\" -> \"{text}\"", $"REFL.Entries[1].OverrideMaterialPath: \"d.mat\" -> \"{text}\""],
            "--set", $"REFL.Entries[0].OverrideMaterialPath={text}", "--set", $"REFL.Entries[1].OverrideMaterialPath={text}");
        Assert.Equal(Swap([game.Keyword.ID], ("a.mat", 0, text), ("c.mat", 0, text)), Block(now, game.Swap));
    }

    [Fact]
    public void A_link_gets_the_number_that_the_plugin_stores()
    {
        // Mod.esm is a light plugin, so its own keyword is stored in another way than a full plugin's
        var own = Ok(Mod, "a", "LMSW", "P_Swap", ["REFL.Keywords[0]: [000800:Base.esm] -> P_ModKeyword [000800:Mod.esm]"], "--set", "REFL.Keywords[0]=P_ModKeyword");
        Assert.Contains("P_ModKeyword [000800:Mod.esm]", Shown(own, "P_Swap"));
        Same(Mod, Ok(own, "b", "LMSW", "P_Swap", ["REFL.Keywords[0]: [000800:Mod.esm] -> P_Keyword [000800:Base.esm]"], "--set", "REFL.Keywords[0]=000800:Base.esm"));
        var form = Ok(Mod, "c", "LMSW", "P_Swap", ["REFL.Entries[1].KeyMaterialPathForm: none -> P_Keyword [000800:Base.esm]"], "--set", "REFL.Entries[1].KeyMaterialPathForm=P_Keyword");
        Assert.Equal(Swap([game.Keyword.ID], ("a.mat", 0, "changed.mat"), ("c.mat", game.Keyword.ID, "d.mat")), Block(form, game.Swap));
        Same(Mod, Ok(form, "d", "LMSW", "P_Swap", ["REFL.Entries[1].KeyMaterialPathForm: [000800:Base.esm] -> none"], "--clear", "REFL.Entries[1].KeyMaterialPathForm"));
    }

    /// <summary>What find shows of a record of the new file, with the masters it had.</summary>
    string Shown(string file, string id) => ExeTests.RunSplit("find", id, "--full", "--data", game.Data, "--plugin", file, "--quiet").Stdout;

    [Fact]
    public void Rows_come_move_and_go()
    {
        static string Row(string key, string form, string now) => $"{{Key=\"{key}\", KeyMaterialPathForm={form}, OverrideMaterialPath=\"{now}\", Properties={{Entries=[]}}}}";
        var two = Ok(Mod, "a", "LMSW", "P_Swap", ["REFL.Entries[1]: row 1 -> row 0", $"REFL.Entries: row 2: {Row("c.mat", "none", "d.mat")} added"], "--move-row", "REFL.Entries[1]=0", "--add-row", "REFL.Entries=[0]");
        Assert.Equal(Swap([game.Keyword.ID], ("c.mat", 0, "d.mat"), ("a.mat", 0, "changed.mat"), ("c.mat", 0, "d.mat")), Block(two, game.Swap));
        Same(Mod, Ok(two, "b", "LMSW", "P_Swap", [$"REFL.Entries[0]: {Row("c.mat", "none", "d.mat")} -> (removed)"], "--remove-row", "REFL.Entries[0]"));
        // the first row of an empty list, whose class comes from another record
        var first = Ok(Mod, "c", "LMSW", "P_Empty", [$"REFL.Entries: row 0: {Row("", "none", "")} added", "REFL.Entries[0].Key: \"\" -> \"new.mat\""], "--add-row", "REFL.Entries", "--set", "REFL.Entries[0].Key=new.mat");
        Assert.Contains("Key: \"new.mat\"", Shown(first, "P_Empty"));
    }

    [Fact]
    public void A_block_in_a_component_and_a_part_that_only_the_parent_has()
    {
        var now = Ok(Mod, "a", "MISC", "P_Inside", ["Components[0].PCCC.Entries[0].OverrideMaterialPath: \"outside.mat\" -> \"longer\\than.mat\""], "--set", "Components[0].PCCC.Entries[0].OverrideMaterialPath=longer\\than.mat");
        Assert.Equal(Swap([], ("in.mat", 0, "longer\\than.mat")), Block(now, game.Inside));
        Assert.Equal(Fields(Mod, game.Inside).Where(f => !ReflectionData.IsReflection(f.Data)), Fields(now, game.Inside).Where(f => !ReflectionData.IsReflection(f.Data)));
        Ok(Mod, "b", "ATMO", "P_Atmo", ["ReflectionDiff.Settings.Height: 5 -> (not held)"], "--clear", "ReflectionDiff.Settings.Height");
        Ok(Mod, "c", "ATMO", "P_Middle", ["ReflectionDiff.Settings.Width: 12 (the parent's) -> 9"], "--set", "ReflectionDiff.Settings.Width=9");
    }

    [Fact]
    public void Refusals_name_the_record_the_field_and_what_to_do()
    {
        Refused("LMSW", "P_Swap", "--set", "REFL=01 02", "LMSW's REFL is packed data, and --set changes one part of it.");
        Refused("LMSW", "P_Swap", "--add-to", "REFL.Keywords=P_ModKeyword", "LMSW's REFL is packed data, and --add-to doesn't change a part of it.");
        Refused("LMSW", "P_Swap", "--set", "REFL.Entries[7].Key=x", "--set can't change REFL.Entries[7].Key: ");
        Refused("LMSW", "P_Swap", "--set", "REFL.Entries.Key=x", "Entries is a list with 2 rows: name one of them, such as Entries[0].Key.\nIn the option, these names go behind \"REFL.\". ");
        Refused("LMSW", "P_Swap", "--set", "REFL.Keywords[0]=P_NoSuch", "P_NoSuch");
        Refused("LMSW", "P_Gone", "--set", "REFL.Entries[0].Key=x", "--set can't change REFL.Entries[0].Key: the record doesn't have it.");
        Refused("MISC", "P_Inside", "--set", "Components.PCCC.Entries[0].Key=x", "is in a list, where a record can have several");
        Refused("MISC", "P_Inside", "--set", "Components[3].PCCC.Entries[0].Key=x", "it has no Components[3]");
        Refused("LMSW", "P_Swap", "--set", "REFL.Entries[0].OverrideMaterialPath=changed.mat", "is so already");
    }

    [Theory]
    [InlineData("LMSW", "P_Swap", "REFL")]
    [InlineData("MISC", "P_Inside", "Components[0].REFL")]
    [InlineData("MISC", "P_Inside", "Components[0].PCCC")]
    public void Set_refuses_a_whole_block_and_names_set_raw(string type, string id, string field)
    {
        Refused(type, id, "--set", $"{field}=01 02", $"{type}'s {field} is packed data, and --set changes one part of it.\nName the part. ");
        Refused(type, id, "--set", $"{field}=01 02", " --set-raw gives a whole subrecord new bytes.\n");
    }

    [Fact]
    public void Json_has_the_old_and_the_new_value_and_no_note()
    {
        var (code, o, e) = Edit(Mod, Out("json"), "LMSW", "P_Swap", "--set", "REFL.Entries[0].Key=new.mat", "--set", "REFL.Keywords[0]=P_ModKeyword", "--json");
        Assert.True(code == 0, o + e);
        using var j = JsonDocument.Parse(o);
        Assert.Empty(j.RootElement.GetProperty("notes").EnumerateArray());
        Assert.False(j.RootElement.TryGetProperty("note", out _));   // one name for notes
        Assert.Equal(["a.mat>new.mat", "000800:Base.esm>000800:Mod.esm"], j.RootElement.GetProperty("edits").EnumerateArray().Select(x => $"{x.GetProperty("oldValue")}>{x.GetProperty("newValue")}"));
    }

    [Fact]
    public void As_overrides_the_link_goes_by_its_FormKey()
    {
        var output = Path.Combine(Path.GetDirectoryName(Out("over"))!, "New.esm");
        var (code, o, e) = Edit(Mod, output, "LMSW", "P_Swap", "--set", "REFL.Keywords[0]=P_ModKeyword", "--as-overrides");
        Assert.True(code == 0, o + e);
        Assert.Contains("masters Base.esm, Mod.esm", o);
        // a new record of the plugin needs no other master until the link comes
        output = output.Replace("New.esm", "Newer.esm");
        (code, o, e) = Edit(Mod, output, "LMSW", "P_New", "--as-overrides", "--set", "REFL.Entries[0].KeyMaterialPathForm=P_Keyword", "--set", "REFL.Entries[KeyMaterialPathForm=P_Keyword].OverrideMaterialPath=by its form.mat");
        Assert.True(code == 0, o + e);
        Assert.Contains("masters Base.esm, Mod.esm", o);
        Assert.True(File.ReadAllBytes(output).AsSpan().IndexOf("by its form.mat"u8) > 0);   // the record that picks the row isn't the value
    }

    [Fact]
    public void A_whole_field_and_a_field_that_isnt_packed_are_left_to_the_other_options()
    {
        Assert.All(new BulkChange[] { new("--clear", "REFL", ""), new("--set-raw", "REFL", "01"), new("--copy-field", "REFL", "P_Swap"), new("--set", "EditorID", "x") }, c => Assert.Null(SetPacked.Read(c, "LMSW")));
        Assert.NotNull(SetPacked.Read(new("--clear", "REFL.Keywords", ""), "LMSW"));
    }

    [Fact]
    public void Json_has_a_value_as_it_is_and_null_for_none()
    {
        string[] Values(string type, string id, params string[] options)
        {
            var (code, o, e) = Edit(Mod, Out(id), type, id, [.. options, "--json"]);
            Assert.True(code == 0, o + e);
            using var j = JsonDocument.Parse(o);
            return [.. j.RootElement.GetProperty("edits").EnumerateArray().Select(x => $"{x.GetProperty("oldValue").GetRawText()}>{x.GetProperty("newValue").GetRawText()}")];
        }
        Assert.Equal(["null>\"000800:Base.esm\"", "\"row 1\">\"row 0\""], Values("LMSW", "P_Swap", "--set", "REFL.Entries[1].KeyMaterialPathForm=P_Keyword", "--move-row", "REFL.Entries[1]=0"));
        Assert.Equal(["\"5\">null"], Values("ATMO", "P_Atmo", "--clear", "ReflectionDiff.Settings.Height"));
        // the parent's value is as plain as the record's own, and a member of its own says whose it was
        var less = Ok(Mod, "less", "ATMO", "P_Middle", ["ReflectionDiff.Settings.Misc.Type: \"Thin\" -> (not held)"], "--clear", "ReflectionDiff.Settings.Misc.Type");
        var (code, o, e) = Edit(less, Out("parent"), "ATMO", "P_Middle", "--set", "ReflectionDiff.Settings.Height=8", "--set", "ReflectionDiff.Settings.Width=9", "--set", "ReflectionDiff.Settings.Misc.Day=P_ModKeyword",
            "--set", "ReflectionDiff.Settings.Misc.Night=P_ModKeyword", "--set", "ReflectionDiff.Settings.Misc.Type=Thin", "--json");
        Assert.True(code == 0, o + e);
        using var j = JsonDocument.Parse(o);
        Assert.Equal(["\"22\" False", "\"12\" True", "\"000800:Base.esm\" True", "null True", "\"Thick\" True"],
            j.RootElement.GetProperty("edits").EnumerateArray().Select(x => $"{x.GetProperty("oldValue").GetRawText()} {x.GetProperty("oldValueFromParent").GetBoolean()}"));
        Assert.Contains("ReflectionDiff.Settings.Width: 12 (the parent's) -> 9", j.RootElement.GetProperty("edits")[1].GetProperty("changed").GetString());
        // it is there for packed data alone
        (code, o, e) = Edit(Mod, Out("plain"), "KYWD", "P_ModKeyword", "--set", "Notes=words", "--json");
        Assert.True(code == 0, o + e);
        Assert.DoesNotContain("oldValueFromParent", o);
        var rows = Values("LMSW", "P_New", "--add-row", "REFL.Entries", "--remove-row", "REFL.Entries[0]");
        Assert.StartsWith("null>\"row 1: {Key=", rows[0]);
        Assert.EndsWith(">null", rows[1]);
    }

    [Fact]
    public void Several_records_change_and_one_that_is_so_already_stays()
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        Assert.Equal(0, EditCommand.Run([Mod, "--out", Out("more"), "--data", game.Data, "--quiet", "--type", "LMSW", "--where", "REFL.Entries.Key exists", "--set", "REFL.Entries[0].OverrideMaterialPath=new0.mat"], "9.9.9", "byline", o, e));
        Assert.Contains("changed LMSW P_Swap", o.ToString());
        Assert.Contains("already so: 2 of the records chosen", o.ToString());
    }

    [Fact]
    public void A_block_that_grows_too_large_is_refused_when_the_record_has_it_twice()
    {
        var text = new string('x', 60000);
        var (code, _, e) = Edit(Path.Combine(game.Data, "Base.esm"), Path.Combine(Path.GetDirectoryName(Out("twice"))!, "Base.esm"), "MISC", "P_Twice",
            "--set", $"Components[1].PCCC.Entries[0].OverrideMaterialPath={text}");
        Assert.True(code == 0, e);
        (code, _, e) = Edit(Path.Combine(game.Data, "Base.esm"), Path.Combine(Path.GetDirectoryName(Out("twice"))!, "Base2.esm"), "MISC", "P_Twice", "--set", $"Components[1].PCCC.Entries[0].OverrideMaterialPath={text}{text[..5500]}");
        Assert.Equal(2, code);
        Assert.Contains("the record has the same block twice", e);
    }

    // ---- several lines of a recipe that write the same file name (0.44.0) ----

    static string[] Entry(string where, string entry, string to) => ["--type", "LMSW", "--where", where, "--set", $"REFL.Entries[{entry}].OverrideMaterialPath={to}"];
    static string[] Last(string from, string to) => Entry($"REFL.Entries.OverrideMaterialPath = {from}", "last", to);

    /// <summary>Runs the edits as lines of a recipe, each of which gives its new file the same name.</summary>
    (int Code, string Said, string File) Recipe(string folder, params string[][] edits)
    {
        var (recipe, to) = (Path.Combine(game.Dir, $"{name}-{folder}.txt"), Path.Combine(game.Dir, $"{name}-{folder}"));
        File.WriteAllLines(recipe, [$"start \"{Mod}\"", .. edits.Select(e => $"edit Mod.esm --out Mod.esm --data \"{game.Data}\" {string.Join(" ", e.Select(w => $"\"{w}\""))}")]);
        var (code, o, e) = RecipeCommandTests.Run(recipe, "--out", to);
        return (code, o + e, Path.Combine(to, "Mod.esm"));
    }

    /// <summary>Until 0.43.0 a line's --where saw a block of over 65,535 bytes as the first line that read a file of this name had found it. The record was then passed
    /// over, or changed although it didn't fit, and the recipe was kept with every proof passed.</summary>
    [Fact]
    public void A_line_of_a_recipe_sees_the_large_block_that_the_line_before_it_wrote()
    {
        string[][] edits = [Last("changed.mat", "one.mat"), Last("one.mat", "two.mat"), Last("two.mat", "three.mat"), Entry("EditorID = P_Large", "0", "first.mat"), Entry("EditorID = P_Large", "1", "second.mat")];
        var byHand = Mod;
        foreach (var (edit, i) in edits.Select((e, i) => (e, i)))
        {
            var (o, e) = (new StringWriter(), new StringWriter());
            Assert.True(EditCommand.Run([byHand, "--out", Out($"hand{i}"), "--data", game.Data, .. edit], "9.9.9", "byline", o, e) == 0, $"{o}{e}");
            byHand = Out($"hand{i}");
        }
        var (code, said, file) = Recipe("same", edits);
        Assert.True(code == 0, said);
        Same(byHand, file);

        // what the line before took away isn't found
        (code, said, file) = Recipe("gone", Last("changed.mat", "one.mat"), Last("one.mat", "two.mat"), Last("one.mat", "three.mat"));
        Assert.True(code == 2, said);
        Assert.Contains("RESULT: NOT KEPT (line 4, ", said);
        Assert.False(File.Exists(file));
    }

    /// <summary>A plugin's large blocks are read once while it is open, and go when it goes.</summary>
    [Fact]
    public void Large_blocks_are_read_once_for_each_open_plugin()
    {
        var file = Out("open");
        File.Copy(Mod, file);
        string? LastOf(Mutagen.Bethesda.Starfield.IStarfieldModDisposableGetter mod)
        {
            var rec = mod.LayeredMaterialSwaps.Single(s => s.FormKey == game.Large);
            var of = new Conflict.PluginInfo(0, "Mod.esm", false, ["Base.esm"], mod) { Path = file };
            return ((PackedData.OpenField((of, rec), "REFL", rec.REFL) as PackedGroup)?.Part("Entries")?.Value as PackedList)?.OfType<PackedGroup>().Last().Part("OverrideMaterialPath")?.Value as string;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        WeakReference Opened()
        {
            using var masters = DataFolder.MastersFor(game.Data);
            masters.Open("Base.esm");
            using var first = masters.OpenPlugin(Mod);
            Assert.Equal("changed.mat", LastOf(first));
            File.Copy(Ok(Mod, "new", "LMSW", "P_Large", ["REFL.Entries[last].OverrideMaterialPath: \"changed.mat\" -> \"new.mat\""], "--set", "REFL.Entries[last].OverrideMaterialPath=new.mat"), file, true);
            Assert.Equal("changed.mat", LastOf(first));
            using var second = masters.OpenPlugin(Mod);
            Assert.Equal("new.mat", LastOf(second));
            var table = typeof(PackedData).GetField("LargeIn", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
            object?[] its = [first, null];
            Assert.True((bool)table.GetType().GetMethod("TryGetValue")!.Invoke(table, its)!);
            return new(its[1]);
        }
        var blocks = Opened();
        for (int i = 0; i < 5 && blocks.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Assert.False(blocks.IsAlive);
    }
}
