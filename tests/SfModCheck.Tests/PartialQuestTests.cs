// sf-mod-check 0.38.0: the game doesn't use a partial quest's script property values (PartialQuest.cs; an in-game test on
// 2026-12-25). Each test builds a tiny game in a sandbox and runs the built program. Made-up plugins only.
using System.Text.Json;
using System.Text.RegularExpressions;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

/// <summary>Base.esm (full): quest B_Quest "Base quest" with stage 10 and the script SFM:Main (Count 10, Key B_KeyOne),
/// keywords B_KeyOne and B_KeyTwo, and misc item B_Misc with the script SFM:Item (Count 10).</summary>
public sealed class PartialQuestGame : Sandbox
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    public const string Main = "SFM:Main";
    public readonly string Data, Txt;
    public readonly FormKey One, Two, Quest, Misc;
    readonly List<string> mods = new();

    public PartialQuestGame(Action<Quest>? baseQuest = null, string? dir = null)
    {
        Data = dir ?? Sub("Data");
        Directory.CreateDirectory(Data);
        Txt = Path.Combine(Path.GetDirectoryName(Data)!, Path.GetFileName(Data) + "-Plugins.txt");
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        One = b.Keywords.AddNew("B_KeyOne").FormKey;
        Two = b.Keywords.AddNew("B_KeyTwo").FormKey;
        var q = b.Quests.AddNew("B_Quest");
        q.Name = "Base quest";
        q.Stages.Add(new QuestStage { Index = 10 });
        q.VirtualMachineAdapter = new QuestAdapter { Scripts = { Script(Main, Int("Count", 10), Obj("Key", One)) } };
        baseQuest?.Invoke(q);
        Quest = q.FormKey;
        var misc = b.MiscItems.AddNew("B_Misc");
        misc.VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { Script("SFM:Item", Int("Count", 10)) } };
        Misc = misc.FormKey;
        using var g = new GameData(Data);
        PluginWriter.Write(b, Data, g, NoGap);
        mods.Add("Base.esm");
    }

    public static ScriptEntry Script(string name, params ScriptProperty[] values)
    {
        var e = new ScriptEntry { Name = name };
        e.Properties.AddRange(values);
        return e;
    }
    public static ScriptIntProperty Int(string name, int value) => new() { Name = name, Data = value, Flags = ScriptProperty.Flag.Edited };
    public static ScriptObjectProperty Obj(string name, FormKey to)
    {
        var p = new ScriptObjectProperty { Name = name, Alias = -1, Flags = ScriptProperty.Flag.Edited };
        p.Object.SetTo(to);
        return p;
    }

    /// <summary>A mod with a copy of the quest: a partial one holds only its EditorID and its script data. builtOn: the plugin whose
    /// copy it starts from, which is one of its masters.</summary>
    public string Mod(string name, bool partial, Action<Quest> change, string builtOn = "Base.esm", PluginStyle style = PluginStyle.Light) =>
        Write(name, style, builtOn, (m, from) =>
        {
            var q = m.Quests.GetOrAddAsOverride(from.Quests.First());
            if (partial)
            {
                q.Name = null;
                q.Stages.Clear();
                q.MajorRecordFlagsRaw |= SfModCheck.Conflict.FieldCompare.PartialFormFlag;
            }
            change(q);
        });

    /// <summary>Makes a move conflict advises: the plugin loads right after the other one.</summary>
    public void Move(string plugin, string after)
    {
        mods.Remove(plugin);
        mods.Insert(mods.IndexOf(after) + 1, plugin);
    }

    /// <summary>A condition form that asks for stage 10 of the quest.</summary>
    public FormKey StageForm(StarfieldMod m, string editorId)
    {
        var f = m.ConditionRecords.AddNew(editorId);
        var data = new GetStageConditionData();
        data.FirstParameter.Link.SetTo(Quest);
        f.Conditions.Add(new ConditionFloat { ComparisonValue = 10, CompareOperator = CompareOperator.EqualTo, Data = data });
        return f.FormKey;
    }

    public string Write(string name, PluginStyle style, string builtOn, Action<StarfieldMod, IStarfieldModGetter> make)
    {
        var mod = Plugin.New(name, style, "test", "made-up mod");
        using var g = new GameData(Data);
        g.Open("Base.esm");
        make(mod, g.Open(builtOn));
        PluginWriter.Write(mod, Data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [.. new[] { "Base.esm", builtOn }.Distinct().Select(m => ModKey.FromFileName(m))] });
        mods.Add(name);
        return Path.Combine(Data, name);
    }

    public (int Code, string Out, string Err) Run(string command, params string[] args)
    {
        File.WriteAllLines(Txt, mods.Select(m => "*" + m));
        var (code, o, e) = ExeTests.RunSplit([command, .. args, "--data", Data, "--plugins", Txt]);
        return (code, o.Replace("\r", ""), e.Replace("\r", ""));
    }

    public string Ok(string command, params string[] args)
    {
        var (code, o, e) = Run(command, args);
        Assert.True(code == 0, o + e);
        return o;
    }

    /// <summary>check's lines of the rule.</summary>
    public string[] Check(string plugin)
    {
        var (_, o, _) = ExeTests.RunSplit("check", Path.Combine(Data, plugin), "--data", Data, "--no-assets");
        return o.Replace("\r", "").Split('\n').Where(l => l.Contains("[partial-quest-property]") && !l.StartsWith("HINT ", StringComparison.Ordinal)).ToArray();
    }

    public string Summary(string plugin)
    {
        var (code, o, e) = ExeTests.RunSplit("summary", Path.Combine(Data, plugin), "--data", Data);
        Assert.True(code == 0, o + e);
        return o.Replace("\r", "");
    }

    public string Conflict(out string report, out JsonElement json, params string[] more)
    {
        var dir = Path.Combine(Dir, "conflict");
        var o = Ok("conflict", ["--out", dir, "--no-assets", .. more]);
        report = File.ReadAllText(Path.Combine(dir, "report.md")).Replace("\r", "");
        json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "conflicts.json"))).RootElement;
        return o;
    }

    public string Patch(out string report, params string[] more)
    {
        var dir = Path.Combine(Dir, "patch");
        var o = Ok("patch", ["--out", dir, .. more]);
        report = File.ReadAllText(Path.Combine(dir, "patch-report.md")).Replace("\r", "");
        return o;
    }

    /// <summary>The value of SFM:Main's Count in the written patch, null when it has none.</summary>
    public int? PatchedCount() => Patched()!.Scripts.First(s => s.Name == Main).Properties.OfType<IScriptIntPropertyGetter>().SingleOrDefault(p => p.Name == "Count")?.Data;

    /// <summary>The script data of the quest in the written patch.</summary>
    public QuestAdapter? Patched()
    {
        using var g = new GameData(Data, [Path.Combine(Dir, "patch")]);
        var q = Assert.Single(g.Open("ConflictPatch.esm").Quests);
        Assert.False(SfModCheck.Conflict.FieldCompare.IsPartial(q));
        return q.VirtualMachineAdapter?.DeepCopy();
    }

    /// <summary>Makes the script data of a plugin's one quest unreadable: a property type nobody knows.</summary>
    public void Damage(string plugin)
    {
        var path = Path.Combine(Data, plugin);
        var b = File.ReadAllBytes(path);
        b[b.AsSpan().LastIndexOf("Count"u8) + 5] = 99;
        File.WriteAllBytes(path, b);
    }
}

public class PartialQuestTests
{
    const string Main = PartialQuestGame.Main, Field = "unusedScriptProperties";
    static ScriptEntry Script(string name, params ScriptProperty[] values) => PartialQuestGame.Script(name, values);
    static ScriptIntProperty Int(string name, int value) => PartialQuestGame.Int(name, value);
    static void Count(Quest q, int value) => ((ScriptIntProperty)q.VirtualMachineAdapter!.Scripts[0].Properties.Single(p => p.Name == "Count")).Data = value;

    // ---- check ----

    [Theory]
    [InlineData(PluginStyle.Light)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Full)]
    public void Check_warns_about_a_changed_value(PluginStyle style)
    {
        using var game = new PartialQuestGame();
        game.Mod("Mod.esm", true, q => Count(q, 2), style: style);
        var line = Assert.Single(game.Check("Mod.esm"));
        Assert.Contains("WARNING", line);
        Assert.Contains($"B_Quest [QUST:{game.Quest}] is a partial quest and sets a script property value that counts as not used by the game: SFM:Main.Count = 2 (the game has 10 from Base.esm). README (Traps, \"Partial forms\") says what was tested in the game.", line);
        Assert.Contains("Set it from a script, or ship a full copy of the quest", line);
        Assert.DoesNotContain(".Key", line);
    }

    [Fact]
    public void Check_names_an_object_a_second_script_and_a_property_the_earlier_copy_lacks()
    {
        using var game = new PartialQuestGame(q => q.VirtualMachineAdapter!.Scripts.Add(Script("SFM:Other", Int("Step", 1))));
        game.Mod("Mod.esm", true, q =>
        {
            var s = q.VirtualMachineAdapter!.Scripts;
            ((ScriptObjectProperty)s[0].Properties.Single(p => p.Name == "Key")).Object.SetTo(game.Two);
            ((ScriptIntProperty)s[1].Properties[0]).Data = 5;
            s[1].Properties.Add(Int("New", 3));
        });
        var line = Assert.Single(game.Check("Mod.esm"));
        Assert.Contains($"3 script property values that count as not used by the game: SFM:Main.Key = [{game.Two}] (the game has [{game.One}] from Base.esm); " +
                        "SFM:Other.Step = 5 (the game has 1 from Base.esm); SFM:Other.New = 3 (no full copy sets it, so the script's own default stays)", line);
    }

    [Fact]
    public void Check_says_nothing_without_an_unused_value()
    {
        using var game = new PartialQuestGame();
        game.Mod("Same.esm", true, _ => { });                                                                  // the same values
        game.Mod("None.esm", true, q => q.VirtualMachineAdapter = null);                                        // no script data
        game.Mod("Less.esm", true, q => q.VirtualMachineAdapter!.Scripts[0].Properties.RemoveAt(0));            // leaves one out
        game.Mod("Full.esm", false, q => Count(q, 2));                                                          // a full copy
        game.Write("Item.esm", PluginStyle.Light, "Base.esm", (m, b) =>                                         // another record type
        {
            var i = m.MiscItems.GetOrAddAsOverride(b.MiscItems.First());
            ((ScriptIntProperty)i.VirtualMachineAdapter!.Scripts[0].Properties[0]).Data = 2;
            i.MajorRecordFlagsRaw |= SfModCheck.Conflict.FieldCompare.PartialFormFlag;
        });
        game.Mod("SFBGS003.esm", true, q => Count(q, 2), style: PluginStyle.Full);                              // named like a plugin of Bethesda's
        foreach (var p in new[] { "Same.esm", "None.esm", "Less.esm", "Full.esm", "Item.esm", "SFBGS003.esm" }) Assert.Empty(game.Check(p));
    }

    [Fact]
    public void Check_compares_with_the_newest_full_copy_of_the_masters()
    {
        using var game = new PartialQuestGame();
        game.Mod("Mid.esm", false, q => Count(q, 5), style: PluginStyle.Full);
        game.Mod("Low.esm", true, q => Count(q, 3), "Mid.esm", PluginStyle.Full);   // a partial copy between them doesn't count
        game.Mod("Mod.esm", true, q => Count(q, 2), "Mid.esm");
        Assert.Contains("SFM:Main.Count = 2 (the game has 5 from Mid.esm)", Assert.Single(game.Check("Mod.esm")));
        game.Mod("Again.esm", true, q => Count(q, 5), "Mid.esm");
        Assert.Empty(game.Check("Again.esm"));
        game.Mod("OnLow.esm", true, _ => { }, "Low.esm");   // it repeats the partial copy's 3
        Assert.Contains("SFM:Main.Count = 3 (the game has 5 from Mid.esm)", Assert.Single(game.Check("OnLow.esm")));   // Low.esm needs Mid.esm
    }

    [Fact]
    public void Alias_and_fragment_scripts_are_read_as_before()
    {
        // only a script attached to the quest itself was tested in the game
        using var game = new PartialQuestGame(q =>
        {
            q.VirtualMachineAdapter!.Script = Script("SFM:QF_Quest", Int("Step", 1));
            q.VirtualMachineAdapter.Aliases.Add(new QuestFragmentAlias { Property = PartialQuestGame.Obj("", q.FormKey), Scripts = { Script("SFM:Alias", Int("Wait", 1)) } });
        });
        game.Mod("Mod.esm", true, q =>
        {
            ((ScriptIntProperty)q.VirtualMachineAdapter!.Script!.Properties[0]).Data = 4;
            ((ScriptIntProperty)q.VirtualMachineAdapter.Aliases[0].Scripts[0].Properties[0]).Data = 6;
        });
        Assert.Empty(game.Check("Mod.esm"));
        var o = game.Ok("find", game.Quest.ToString(), "--versions");
        Assert.Contains("VirtualMachineAdapter.Script.Properties[Name Step].Data: changed: 1 -> 4", o);
        Assert.Contains("VirtualMachineAdapter.Aliases[0].Scripts[Name SFM:Alias].Properties[Name Wait].Data: changed: 1 -> 6", o);
        Assert.DoesNotContain("not used by the game", o);
        Assert.Contains("Data: 4", game.Ok("find", game.Quest.ToString(), "--full"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_stage_number_the_game_does_not_use_is_no_missing_stage(bool partial, bool missing)
    {
        // SFM:Main sets the stage its property Count names. The quest has stage 10, which Base.esm's copy names, and no stage 40
        using var game = new PartialQuestGame();
        Directory.CreateDirectory(Path.Combine(game.Data, "Scripts", "SFM"));
        File.WriteAllBytes(Path.Combine(game.Data, "Scripts", "SFM", "Main.pex"), PexBytes.Build([new PObj(Main, "Quest", Vars: [("::Count_var", "Int", PV.Int(0))],
            States: [("", [new PFn("OnInit", Locals: [("::temp0", "Bool")], Code: [PIns.CallMethod("SetStage", "self", "::temp0", PV.Id("::Count_var"))])])])]));
        var (_, o, _) = ExeTests.RunSplit("check", game.Mod("Mod.esm", partial, q => Count(q, 40)), "--data", game.Data);
        Assert.Equal(missing, o.Contains("WARNING [quest-stage-missing] script SFM:Main sets stage 40"));
        Assert.Equal(partial, o.Contains("WARNING [partial-quest-property]"));
    }

    // ---- find ----

    [Fact]
    public void Find_shows_the_value_the_game_uses_and_marks_the_other()
    {
        using var game = new PartialQuestGame();
        game.Mod("Mod.esm", true, q => Count(q, 2));
        const string marked = "  not used by the game: SFM:Main.Count = 2, a script property value of the partial form in Mod.esm; the game has 10 from Base.esm, and find shows that\n";
        Assert.Contains(marked, game.Ok("find", game.Quest.ToString()));
        var full = game.Ok("find", game.Quest.ToString(), "--full");
        Assert.Contains(marked, full);
        Assert.Contains("Data: 10", full);
        Assert.DoesNotContain("Data: 2\n", full);
        var m = JsonDocument.Parse(game.Ok("find", game.Quest.ToString(), "--json")).RootElement.GetProperty("matches")[0];
        var u = Assert.Single(m.GetProperty(Field).EnumerateArray());
        Assert.Equal(("Mod.esm", Main, "Count", "2", "10", "Base.esm"), (u.GetProperty("plugin").GetString(), u.GetProperty("script").GetString(), u.GetProperty("property").GetString(),
            u.GetProperty("value").GetString(), u.GetProperty("gameUses").GetString(), u.GetProperty("gameUsesFrom").GetString()));
    }

    [Fact]
    public void Find_where_and_fields_read_the_properties_the_game_uses()
    {
        using var game = new PartialQuestGame();
        game.Mod("Mod.esm", true, q => q.VirtualMachineAdapter!.Scripts[0].Properties.Add(Int("New", 3)));   // the earlier copy doesn't set it
        const string name = "VirtualMachineAdapter.Scripts.Properties.Name";
        Assert.Contains("B_Quest", game.Ok("find", "--type", "QUST", "--where", name + " = Count"));
        Assert.DoesNotContain("B_Quest", game.Run("find", "--type", "QUST", "--where", name + " = New").Out);
        var o = game.Ok("find", "--type", "QUST", "--where", "EditorID = B_Quest", "--fields", name);
        Assert.Contains("Count", o);
        Assert.DoesNotContain("New", o);
        game.Mod("Full.esm", false, q => q.VirtualMachineAdapter!.Scripts[0].Properties.Add(Int("New", 3)));
        Assert.Contains("B_Quest", game.Ok("find", "--type", "QUST", "--where", name + " = New"));
    }

    [Fact]
    public void Find_shows_a_full_copys_value_as_live()
    {
        using var game = new PartialQuestGame();
        game.Mod("Mod.esm", false, q => Count(q, 2));
        var o = game.Ok("find", game.Quest.ToString(), "--full");
        Assert.Contains("Data: 2\n", o);
        Assert.DoesNotContain("not used by the game", o);
        Assert.DoesNotContain(Field, game.Ok("find", game.Quest.ToString(), "--json"));
    }

    [Fact]
    public void Find_versions_marks_the_value_and_does_not_call_the_copy_identical()
    {
        using var game = new PartialQuestGame();
        game.Mod("Mod.esm", true, q => Count(q, 2));
        game.Mod("Same.esm", true, _ => { });
        var o = game.Ok("find", game.Quest.ToString(), "--versions");
        Assert.Contains("2. Mod.esm (partial form): built on Base.esm, no changes the game uses\n" +
                        "         not used by the game: SFM:Main.Count = 2 (a script property value of a partial quest; the game has 10 from Base.esm)\n", o);
        Assert.Contains("3. Same.esm (winner, partial form): built on Base.esm, no changes (an identical copy)", o);
        var v = JsonDocument.Parse(game.Ok("find", game.Quest.ToString(), "--versions", "--json")).RootElement.GetProperty("matches")[0].GetProperty("versions");
        Assert.Equal("unused", v[1].GetProperty("noChanges").GetString());
        Assert.Equal("2", v[1].GetProperty(Field)[0].GetProperty("value").GetString());
        Assert.False(v[2].TryGetProperty(Field, out _));
        // a copy that holds a line of the quest's dialogue as well
        game.Write("Talk.esm", PluginStyle.Light, "Base.esm", (m, b) =>
        {
            var q = m.Quests.GetOrAddAsOverride(b.Quests.First());
            q.MajorRecordFlagsRaw |= SfModCheck.Conflict.FieldCompare.PartialFormFlag;
            Count(q, 2);
            q.DialogTopics.Add(new DialogTopic(m) { EditorID = "T_Topic", Quest = q.ToLink<IQuestGetter>() });
        });
        Assert.Contains("4. Talk.esm (winner, partial form): built on Base.esm, no changes the game uses\n", game.Ok("find", game.Quest.ToString(), "--versions"));
    }

    [Fact]
    public void Find_refs_leaves_the_unused_link_out_and_says_so()
    {
        using var game = new PartialQuestGame();
        game.Mod("Mod.esm", true, q => ((ScriptObjectProperty)q.VirtualMachineAdapter!.Scripts[0].Properties.Single(p => p.Name == "Key")).Object.SetTo(game.Two));
        var o = game.Ok("find", game.Two.ToString(), "--refs");
        Assert.Contains("  referenced by: no records (winning copies)\n", o);
        Assert.Contains("    note: 1 more quest points at it only in a script property value of a partial copy, which counts as not used by the game (--verbose names it)\n", o);
        Assert.Contains("B_Quest", game.Ok("find", game.One.ToString(), "--refs"));   // the earlier copy's link stays
        Assert.Equal(1, JsonDocument.Parse(game.Ok("find", game.Two.ToString(), "--refs", "--json")).RootElement.GetProperty("matches")[0].GetProperty("refs").GetProperty("onlyInUnusedScriptProperties").GetInt32());
        game.Mod("Last.esm", false, _ => { });   // a later full copy without it
        Assert.DoesNotContain("more quest", game.Ok("find", game.Two.ToString(), "--refs"));
    }

    // ---- summary ----

    [Fact]
    public void Summary_lists_the_value_apart()
    {
        using var game = new PartialQuestGame();
        var path = game.Mod("Mod.esm", true, q => Count(q, 2));
        var (code, o, e) = ExeTests.RunSplit("summary", path, "--data", game.Data);
        o = o.Replace("\r", "");
        Assert.True(code == 0, o + e);
        Assert.Contains("  ITMs (overrides identical to their master version): 0\n", o);
        Assert.Contains("  Changed fields: 0 fields changed in 0 overrides\n", o);
        Assert.Contains($"  Not used by the game: 1 script property value of partial quests; {SfModCheck.Conflict.PartialQuest.Fact}\n", o);
        Assert.Contains($"      {game.Quest} B_Quest: SFM:Main.Count = 2; the game has 10 from Base.esm\n", o);
        (_, o, _) = ExeTests.RunSplit("summary", path, "--data", game.Data, "--json");
        var u = JsonDocument.Parse(o).RootElement.GetProperty("plugins")[0].GetProperty(Field);
        Assert.Equal(1, u.GetProperty("count").GetInt32());
        Assert.Equal("10", u.GetProperty("examples")[0].GetProperty("gameUses").GetString());
        path = game.Mod("Full.esm", false, q => Count(q, 2));
        (_, o, _) = ExeTests.RunSplit("summary", path, "--data", game.Data);
        Assert.Contains("QUST VirtualMachineAdapter: 1 override", o);
        Assert.DoesNotContain("Not used by the game", o);
    }

    // ---- conflict, patch ----

    [Fact]
    public void Conflict_does_not_let_the_value_win_or_be_lost()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => Count(q, 5));
        game.Mod("ModB.esm", true, q => Count(q, 2));   // ModA's 5 stays in the game
        var o = game.Conflict(out var report, out var json);
        Assert.Contains("RESULT: OK, 0 lost-change entries (0 official, 0 mod vs mod), ", o);
        Assert.Contains("0 ITMs, ", o);
        Assert.Contains(", 1 script property value of partial quests that counts as not used by the game", o);
        Assert.Contains($"| ModB.esm | B\\_Quest `{game.Quest}` | SFM:Main.Count | 2 | 5 (from ModA.esm) |", report);
        var u = Assert.Single(json.GetProperty(Field).EnumerateArray());
        Assert.Equal(("ModB.esm", "2", "5", "ModA.esm"), (u.GetProperty("Plugin").GetString(), u.GetProperty("value").GetString(), u.GetProperty("gameUses").GetString(), u.GetProperty("gameUsesFrom").GetString()));
        Assert.DoesNotContain("lost-change entries (0 official, 1", game.Conflict(out _, out json, "--no-priorities"));
        Assert.Single(json.GetProperty(Field).EnumerateArray());
        Assert.Contains("Script property values that count as not used by the game", File.ReadAllText(Path.Combine(game.Dir, "conflict", "report.html")));
    }

    [Fact]
    public void Conflict_still_sees_the_changes_of_full_copies_and_of_other_partial_forms()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => Count(q, 5));
        game.Mod("ModB.esm", false, q => Count(q, 2));
        game.Mod("ModC.esm", true, _ => { });           // repeats Base.esm's 10: an identical copy that undoes nothing
        var o = game.Conflict(out _, out var json);
        Assert.Contains("RESULT: OK, 1 lost-change entries (0 official, 1 mod vs mod), ", o);
        Assert.Contains("1 ITMs, ", o);
        Assert.False(json.TryGetProperty(Field, out _));
        var lost = json.GetProperty("lost")[0];
        Assert.Equal(("ModA.esm", "ModB.esm"), (lost.GetProperty("Loser").GetString(), lost.GetProperty("Winner").GetString()));

        using var items = new PartialQuestGame();
        foreach (var (name, value) in new[] { ("ItemA.esm", 5), ("ItemB.esm", 2) })
            items.Write(name, PluginStyle.Light, "Base.esm", (m, b) =>
            {
                var i = m.MiscItems.GetOrAddAsOverride(b.MiscItems.First());
                ((ScriptIntProperty)i.VirtualMachineAdapter!.Scripts[0].Properties[0]).Data = value;
                i.MajorRecordFlagsRaw |= SfModCheck.Conflict.FieldCompare.PartialFormFlag;
            });
        Assert.Contains("RESULT: OK, 1 lost-change entries", items.Conflict(out _, out json));   // as before: nothing is proven for other record types
        Assert.False(json.TryGetProperty(Field, out _));
    }

    [Fact]
    public void Patch_leaves_the_value_out_and_says_so()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => { q.Name = "A"; Count(q, 5); });
        game.Mod("ModB.esm", false, q => { q.Name = "B"; });
        game.Mod("ModC.esm", true, q => Count(q, 2));
        game.Patch(out var report);
        Assert.Equal(5, game.PatchedCount());   // ModA's, which ModB undoes
        Assert.Contains($"- Quest B\\_Quest \\[{game.Quest}\\]: ModC.esm's script property value is left out, because {SfModCheck.Conflict.PartialQuest.Fact}; " +
                        "in parentheses: what the game has without the patch: SFM:Main.Count = 2 (the game has 10 from ModB.esm; the patch has 5)\n", report);
    }

    [Fact]
    public void Patch_keeps_what_else_the_partial_copy_holds()
    {
        // the stage was made up: what the game does with a partial quest's stages isn't tested, so patch goes on as before
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => q.Name = "A");
        game.Mod("ModB.esm", true, q =>
        {
            q.Name = "B";
            Count(q, 2);
            q.VirtualMachineAdapter!.Scripts.Add(Script("SFM:Added", Int("Step", 7)));
        });
        game.Mod("ModC.esm", false, q => q.Stages.Add(new QuestStage { Index = 20 }));
        game.Patch(out var report);
        Assert.Contains("SFM:Main.Count = 2 (the game has 10 from ModC.esm); SFM:Added.Step = 7 (ModC.esm's copy leaves the script out, so the script isn't on the quest)", report);
        Assert.Equal(10, game.PatchedCount());
        using var g = new GameData(game.Data, [Path.Combine(game.Dir, "patch")]);
        var scripts = g.Open("ConflictPatch.esm").Quests.First().VirtualMachineAdapter!.Scripts;
        Assert.Empty(scripts.Single(s => s.Name == "SFM:Added").Properties);
    }

    [Fact]
    public void Patch_refuses_a_pick_of_the_value()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => q.Name = "A");
        game.Mod("ModB.esm", false, q => q.Name = "B");
        game.Mod("ModC.esm", true, q => Count(q, 2));
        var (_, o, e) = game.Run("patch", "--out", Path.Combine(game.Dir, "patch"), "--pick", $"{game.Quest}:VirtualMachineAdapter=ModC.esm");
        Assert.Contains("ModC.esm's copy of that record is partial and changes only script property values there, and " + SfModCheck.Conflict.PartialQuest.Fact, o + e);
    }

    [Fact]
    public void Damaged_script_data_is_named_as_the_field_that_failed()
    {
        using var game = new PartialQuestGame();
        game.Mod("Mod.esm", true, q => Count(q, 2));
        game.Damage("Mod.esm");
        var o = game.Run("find", game.Quest.ToString(), "--stage-checks", "10").Out;
        Assert.Contains($"B_Quest [{game.Quest}] QUST in Mod.esm, VirtualMachineAdapter (", o);
    }

    [Fact]
    public void A_quest_the_rule_cannot_be_applied_to_is_named_by_every_command()
    {
        // an EARLIER copy that can't be read: the plugin's own copy is fine, so nothing else would say that its value was not judged
        using var game = new PartialQuestGame();
        game.Mod("Low.esm", true, q => Count(q, 3), style: PluginStyle.Full);
        game.Mod("Mod.esm", true, q => { Count(q, 2); q.Name = "Mod"; }, "Low.esm");
        game.Mod("Last.esm", true, q => { q.VirtualMachineAdapter = null; q.Name = "Last"; });
        game.Damage("Low.esm");
        var line = $"the rule for partial quests (README, Traps, \"Partial forms\") could not be applied to quest B_Quest [{game.Quest}] (Base.esm, Low.esm, Mod.esm";
        Assert.StartsWith("WARNING", Assert.Single(game.Check("Mod.esm"), l => l.Contains(line)));
        var o = game.Summary("Mod.esm");
        Assert.Contains("  not read: " + line, o);
        var id = game.Quest.ToString();
        foreach (var args in new[] { new[] { id }, [id, "--full"], [id, "--versions"], [id, "--stage-effects", "all"], ["--type", "QUST", "--where", "VirtualMachineAdapter.Scripts.Name = SFM:Main"], [game.One.ToString(), "--refs"] })
        {
            (_, o, var e) = game.Run("find", args);
            Assert.True(e.Split('\n').Count(l => l.StartsWith("WARNING: " + line, StringComparison.Ordinal)) >= 1, string.Join(" ", args) + "\n" + o + e);
        }
        (_, o, var err) = game.Run("find", id, "--stage-checks", "10");
        Assert.Contains(line, o + err);
        game.Conflict(out var report, out _);
        Assert.Contains(line, report.Replace("\\", ""));
        (_, o, err) = game.Run("patch", "--out", Path.Combine(game.Dir, "patch"));
        Assert.Contains("1 records not built", o + err);
        Assert.Contains("WARNING: " + line, err);
        Assert.Contains(line, File.ReadAllText(Path.Combine(game.Dir, "patch", "patch-report.md")).Replace("\\", ""));

        // a quest that loses nothing has no row in the patch, and what clean gives back goes by the same compare
        using var quiet = new PartialQuestGame();
        quiet.Mod("Low.esm", true, q => Count(q, 3), style: PluginStyle.Full);
        quiet.Mod("Mod.esm", true, q => Count(q, 2), "Low.esm");
        quiet.Mod("Same.esm", false, _ => { });
        quiet.Damage("Low.esm");
        Assert.Contains($"WARNING: the rule for partial quests (README, Traps, \"Partial forms\") could not be applied to quest B_Quest [{quiet.Quest}]", quiet.Run("patch", "--out", Path.Combine(quiet.Dir, "patch")).Err);
        (_, o, err) = quiet.Run("clean", Path.Combine(quiet.Data, "Same.esm"), "--out", Path.Combine(quiet.Dir, "clean"));
        Assert.True(err.Contains($"WARNING: the rule for partial quests (README, Traps, \"Partial forms\") could not be applied to quest B_Quest [{quiet.Quest}]"), o + err);
    }

    [Theory]
    [InlineData(true)]    // the master's partial copy attaches a script the plugin's own copy doesn't
    [InlineData(false)]   // and the control: the plugin's copy has it too
    public void A_script_the_own_copy_leaves_out_does_not_hide_the_value(bool leftOut)
    {
        using var game = new PartialQuestGame();
        game.Mod("Addon.esm", true, Add, style: PluginStyle.Full);
        game.Mod("Mod.esm", true, q => { Count(q, 2); if (leftOut) q.VirtualMachineAdapter!.Scripts.RemoveAt(1); }, "Addon.esm");
        Assert.Contains("SFM:Main.Count = 2 (the game has 10 from Base.esm)", Assert.Single(game.Check("Mod.esm")));
        var o = game.Summary("Mod.esm");
        Assert.Contains("Not used by the game: ", o);
        Assert.Contains("SFM:Main.Count = 2; the game has 10 from Base.esm", o);
    }

    // ---- which copy a value or a change comes from ----

    static void Add(Quest q) => q.VirtualMachineAdapter!.Scripts.Add(Script("SFM:Added", Int("Step", 7)));
    static void Key(Quest q, FormKey to) => ((ScriptObjectProperty)q.VirtualMachineAdapter!.Scripts[0].Properties.Single(p => p.Name == "Key")).Object.SetTo(to);
    /// <summary>conflict's lost script data: "loser > winner: what is lost".</summary>
    static string[] Lost(JsonElement json) => [.. json.GetProperty("lost").EnumerateArray().SelectMany(l => l.GetProperty("Fields").EnumerateArray()
        .Where(f => f.GetProperty("Field").GetString() == "VirtualMachineAdapter")
        .Select(f => $"{l.GetProperty("Loser")} > {l.GetProperty("Winner")}: {string.Join("; ", f.GetProperty("LoserChanges").EnumerateArray().Select(c => c.GetProperty("Text")))}"))];

    [Fact]
    public void Find_refs_goes_by_the_live_value_for_a_record_of_the_mods_own()
    {
        using var game = new PartialQuestGame();
        FormKey own = default, other = default;
        game.Write("Mod.esm", PluginStyle.Light, "Base.esm", (m, b) =>
        {
            own = m.Keywords.AddNew("M_Key").FormKey;
            other = m.Keywords.AddNew("M_Other").FormKey;
            var q = m.Quests.GetOrAddAsOverride(b.Quests.First());
            q.MajorRecordFlagsRaw |= SfModCheck.Conflict.FieldCompare.PartialFormFlag;
            Key(q, own);
            q.Keywords = [new FormLink<IKeywordGetter>(other)];   // not a script property value: as before
        });
        JsonElement Refs(FormKey k) => JsonDocument.Parse(game.Ok("find", k.ToString(), "--refs", "--json")).RootElement.GetProperty("matches")[0].GetProperty("refs");
        var o = game.Ok("find", own.ToString(), "--refs");
        Assert.Contains("  referenced by: no records (winning copies)\n", o);
        Assert.Contains("    note: 1 more quest points at it only in a script property value of a partial copy", o);
        Assert.Equal(1, Refs(own).GetProperty("onlyInUnusedScriptProperties").GetInt32());
        o = game.Ok("find", other.ToString(), "--refs");
        Assert.Contains($"    B_Quest [{game.Quest}] QUST, winner Mod.esm\n", o);
        Assert.DoesNotContain("more quest", o);
        Assert.Contains($"    B_Quest [{game.Quest}] QUST, winner Mod.esm\n", game.Ok("find", game.One.ToString(), "--refs"));   // Base.esm's value is the live one
    }

    [Fact]
    public void Find_refs_counts_a_quest_once()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => Key(q, game.Two));
        game.Mod("ModB.esm", false, _ => { });                    // takes ModA's link away
        game.Mod("ModC.esm", true, q => Key(q, game.Two));
        var refs = JsonDocument.Parse(game.Ok("find", game.Two.ToString(), "--refs", "--json")).RootElement.GetProperty("matches")[0].GetProperty("refs");
        Assert.Equal((0, 0, 1), (refs.GetProperty("total").GetInt32(), refs.GetProperty("onlyInOverridden").GetInt32(), refs.GetProperty("onlyInUnusedScriptProperties").GetInt32()));
    }

    [Fact]
    public void Find_stage_checks_goes_by_the_live_value()
    {
        using var game = new PartialQuestGame();
        FormKey form = default;
        game.Write("Lib.esm", PluginStyle.Full, "Base.esm", (m, _) =>
        {
            form = game.StageForm(m, "L_Form");
            var q = m.Quests.AddNew("L_Quest");
            q.VirtualMachineAdapter = new QuestAdapter { Scripts = { Script(Main, PartialQuestGame.Obj("Key", form)) } };
        });
        string Stage() => game.Ok("find", game.Quest.ToString(), "--stage-checks", "10");
        // the live check is in the full copy; the partial one points the property elsewhere
        game.Mod("Off.esm", true, q => Key(q, game.One), "Lib.esm");
        var o = Stage();
        Assert.Matches(@"L_Quest \[[^]]+\], winner Off\.esm\n +VirtualMachineAdapter\.Scripts\[0\]\.Properties\[0\]", o);
        Assert.DoesNotContain("only in a copy", o);

        // the partial copy points it at a form of its own that checks the stage: not used
        using var own = new PartialQuestGame();
        own.Write("Mod.esm", PluginStyle.Light, "Base.esm", (m, b) =>
        {
            var f = own.StageForm(m, "M_Form");
            var q = m.Quests.GetOrAddAsOverride(b.Quests.First());
            q.MajorRecordFlagsRaw |= SfModCheck.Conflict.FieldCompare.PartialFormFlag;
            Key(q, f);
        });
        o = own.Ok("find", own.Quest.ToString(), "--stage-checks", "10");
        Assert.Contains("RESULT: FOUND 1 record; 1 record checks stage 10", o);   // the form, not the quest
        Assert.DoesNotContain("    QUST:", o);
    }

    [Fact]
    public void Conflict_lists_no_value_as_lost_that_a_later_full_copy_keeps()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => Count(q, 5), style: PluginStyle.Full);
        game.Mod("ModD.esm", false, _ => { }, "ModA.esm");   // ModA's 5 is live through it
        game.Mod("ModP.esm", true, Add);
        game.Conflict(out _, out var json);
        Assert.Empty(Lost(json));
        Assert.Contains("RESULT: OK, nothing to patch", game.Patch(out _));
    }

    [Fact]
    public void Conflict_and_patch_give_a_change_to_the_copy_that_made_it()
    {
        const string count = "\"Count\" from data 10, name \"Count\", flags Edited to data 5";
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => Count(q, 5));
        game.Mod("ModP.esm", true, q => { Count(q, 2); Add(q); });
        game.Mod("ModC.esm", false, q => q.Name = "C");
        game.Conflict(out _, out var json);
        var lost = Lost(json);
        Assert.Equal(2, lost.Length);
        Assert.Contains(count, Assert.Single(lost, l => l.StartsWith("ModA.esm > ModC.esm: ")));
        Assert.Equal("ModP.esm > ModC.esm: adds entry \"SFM:Added\" to scripts", Assert.Single(lost, l => l.StartsWith("ModP.esm")));
        game.Patch(out var report);
        Assert.Contains(count, Assert.Single(report.Split('\n'), l => l.Contains("VirtualMachineAdapter from ModA.esm")));
        Assert.DoesNotContain(count, Assert.Single(report.Split('\n'), l => l.Contains("VirtualMachineAdapter from ModP.esm")));

        // a later full copy adds the same script: only ModA's value is lost
        using var same = new PartialQuestGame();
        same.Mod("ModA.esm", false, q => Count(q, 5));
        same.Mod("ModP.esm", true, Add);
        same.Mod("ModC.esm", false, q => { Add(q); q.Name = "C"; });
        same.Conflict(out _, out json);
        Assert.StartsWith("ModA.esm > ModC.esm: ", Assert.Single(Lost(json)));
    }

    [Fact]
    public void A_script_that_two_partial_copies_add_is_a_change_of_both()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", true, q => { Add(q); Count(q, 2); });
        game.Mod("ModB.esm", true, q => q.VirtualMachineAdapter!.Scripts.Add(Script("SFM:Added")));
        var added = game.Ok("find", game.Quest.ToString(), "--versions").Split('\n').Where(l => l.Contains("Scripts[Name SFM:Added]: added")).ToList();
        Assert.Equal(2, added.Count);
        Assert.Contains("0 ITMs, ", game.Conflict(out _, out _));
    }

    [Fact]
    public void Conflict_sends_such_a_quest_to_patch_and_not_to_xEdit_or_a_prompt()
    {
        // ModB's added script is lost to ModD, and ModA's Count to ModC (both changed it). ModB's whole script data would make
        // its Count = 2 live and undo ModC's 6.
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => Count(q, 5));
        game.Mod("ModB.esm", true, q => { Count(q, 2); Add(q); });
        game.Mod("ModC.esm", false, q => Count(q, 6));
        game.Mod("ModD.esm", true, q => Count(q, 3));
        game.Conflict(out var report, out var json);
        Assert.Contains("ModB.esm > ModD.esm: adds entry \"SFM:Added\" to scripts", Lost(json));
        var not = $"Don't copy quest B_Quest [{game.Quest}] by hand in xEdit or with an AI coding assistant";
        report = report.Replace("\\", "");
        Assert.Contains("Build it with sf-mod-check patch. " + not, report);
        // the advice on a choice is for every record of the pair, so it stays, and one sentence more names the quest
        Assert.Contains("build a patch that keeps your choice (in xEdit, or with an AI coding assistant). " +
            $"Don't copy the script property values of quest B_Quest [{game.Quest}] by hand", report);
        Assert.DoesNotContain("--pick)", report);
        Assert.DoesNotContain("in xEdit by copying those values forward", report);
        Assert.DoesNotContain("Build a local Starfield conflict patch", report);
        game.Patch(out _);
        Assert.Equal(6, game.PatchedCount());

        // other records still get the prompt, one for each pair and one for all pairs, and each leaves the quest out with all its
        // fields. ModB loses only the quest to ModD, so its pair has no prompt, and the prompt for all pairs still names the quest.
        using var two = new PartialQuestGame();
        two.Mod("ModB.esm", true, q => { Count(q, 2); Add(q); q.Name = "B"; });
        two.Mod("ModC.esm", false, q => Count(q, 6));
        two.Mod("ModD.esm", true, q => { Count(q, 3); q.Name = "Base quest"; });
        Item(two, "ModE.esm", 1); Item(two, "ModF.esm", 2); Item(two, "ModG.esm", 3);
        two.Conflict(out report, out json);
        report = report.Replace("\\", "");
        Assert.Contains($"from the 2 conflicts below, instead of a patch per conflict. Not counted: quest B_Quest [{two.Quest}], for sf-mod-check patch only.", report);
        Assert.Contains("field Value from ModE.esm (winner: ModG.esm)", report);
        Assert.Contains($"Leave quest B_Quest [{two.Quest}] out of the patch", report);
        Assert.DoesNotContain("- Quest B_Quest", report);

        // a copy of the misc item: each mod changes one field, so no move is advised
        static void Item(PartialQuestGame g, string name, int what) => g.Write(name, PluginStyle.Light, "Base.esm", (m, from) =>
        {
            var i = m.MiscItems.GetOrAddAsOverride(from.MiscItems.First());
            if (what == 1) i.Value = 77;
            if (what == 2) i.Weight = 5;
            if (what == 3) i.Name = "G";
        });
    }

    [Fact]
    public void A_quest_of_a_master_that_cannot_be_unpacked_does_not_stop_check_or_summary()
    {
        using var game = new PartialQuestGame();
        game.Mod("Mod.esm", true, q => Count(q, 2));
        game.Mod("Full.esm", false, _ => { });
        // Base.esm's quest says that it is compressed, and isn't
        var path = Path.Combine(game.Data, "Base.esm");
        var b = File.ReadAllBytes(path);
        var at = b.AsSpan().LastIndexOf("QUST"u8);
        b[at + 10] |= 4;
        File.WriteAllBytes(path, b);
        var line = $"the rule for partial quests (README, Traps, \"Partial forms\") could not be applied to quest B_Quest [{game.Quest}] (Mod.esm): ";
        var (_, o, e) = ExeTests.RunSplit("check", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data);
        Assert.True(o.Contains("RESULT: ") && !o.Contains("CANNOT CHECK"), o + e);
        Assert.Single(o.Split('\n'), l => l.Contains(line));
        Assert.DoesNotContain("check stopped", o);
        Assert.Contains("  not read: " + line, game.Summary("Mod.esm"));

        // a full copy needs no earlier one, so the rule has nothing to say about it
        (_, o, e) = ExeTests.RunSplit("check", Path.Combine(game.Data, "Full.esm"), "--data", game.Data);
        Assert.True(o.Contains("RESULT: ") && !o.Contains("CANNOT CHECK") && !o.Contains("check stopped") && !o.Contains("partial-quest-property"), o + e);
    }

    [Fact]
    public void Conflict_gives_no_move_advice_for_such_a_quest()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModP.esm", true, q => { Count(q, 2); q.Name = "P"; });
        game.Mod("ModQ.esm", false, Add);
        game.Conflict(out var report, out _);
        Assert.DoesNotContain("Move ModP.esm", report);
        Assert.Contains($"There is no advice on moving ModP.esm after ModQ.esm: ModP.esm and ModQ.esm both hold a copy that counts for the script data of quest B_Quest [{game.Quest}]", report.Replace("\\", ""));
        // why: with the move made, the added script would be gone
        game.Move("ModP.esm", "ModQ.esm");
        game.Conflict(out _, out var json);
        Assert.Equal("ModQ.esm > ModP.esm: adds entry \"SFM:Added\" to scripts", Assert.Single(Lost(json)));

        // a partial copy that repeats the script property values undoes none of another mod's when it loads later
        using var same = new PartialQuestGame();
        same.Mod("ModP.esm", true, q => q.Name = "P");
        same.Mod("ModQ.esm", false, q => Count(q, 5));
        same.Conflict(out report, out _);
        Assert.Contains("Move ModP.esm to load right after ModQ.esm", report.Replace("\\", ""));
        same.Move("ModP.esm", "ModQ.esm");
        same.Conflict(out _, out json);
        Assert.Empty(json.GetProperty("lost").EnumerateArray());
        Assert.Contains("Data: 5\n", same.Ok("find", same.Quest.ToString(), "--full"));

        // a partial copy without script data can move, and nothing is lost by it
        using var plain = new PartialQuestGame();
        plain.Mod("ModN.esm", true, q => { q.VirtualMachineAdapter = null; q.Name = "N"; });
        plain.Mod("ModP.esm", true, q => { q.Name = null; Count(q, 2); });
        plain.Mod("ModQ.esm", false, Add);
        plain.Conflict(out report, out json);
        Assert.Contains("Move ModN.esm to load right after ModQ.esm", report.Replace("\\", ""));
        plain.Move("ModN.esm", "ModQ.esm");
        plain.Conflict(out _, out json);
        Assert.Empty(json.GetProperty("lost").EnumerateArray());
    }

    [Fact]
    public void A_full_copy_that_drops_a_property_is_named()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => q.VirtualMachineAdapter!.Scripts[0].Properties.Add(Int("Req", 5)));
        game.Mod("ModB.esm", false, q => q.Name = "B");       // built on Base.esm: it has no Req
        game.Mod("ModP.esm", true, q => q.VirtualMachineAdapter!.Scripts[0].Properties.Add(Int("Req", 2)));
        const string why = "SFM:Main.Req = 2 (ModB.esm's full copy doesn't set it and replaces ModA.esm's, which does, so the script's own default stays";
        game.Patch(out var report);
        Assert.Contains(why + "; the patch has 5)", report);
        Assert.Contains(why[18..], game.Ok("find", game.Quest.ToString()));
        game.Conflict(out report, out _);
        Assert.Contains("the script's own default (ModB.esm's full copy doesn't set it and replaces ModA.esm's, which does)", report);
    }

    [Fact]
    public void Patch_keeps_the_winners_own_value_when_two_mods_lose_a_part()
    {
        // ModA loses its script, ModB its script and its value; ModD set another value on purpose
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", true, Add, style: PluginStyle.Full);
        game.Mod("ModB.esm", false, q => { Add(q); Count(q, 2); });
        game.Mod("ModC.esm", false, q => Count(q, 6), style: PluginStyle.Full);
        game.Mod("ModD.esm", false, q => Count(q, 5), "ModC.esm");
        game.Mod("ModE.esm", true, q => { q.VirtualMachineAdapter = null; q.Name = "E"; });
        game.Patch(out var report);
        Assert.Equal(5, game.PatchedCount());
        Assert.Contains("both changed script SFM:Main property Count; ModD.esm's value is kept", report);
    }

    [Fact]
    public void The_value_the_game_has_is_the_last_full_copys()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModP.esm", true, q => { Count(q, 2); Add(q); });
        game.Mod("ModF.esm", false, q => Count(q, 5));   // loads later: its value is the live one, and it has no SFM:Added
        var o = game.Ok("find", game.Quest.ToString(), "--versions");
        Assert.Contains("SFM:Main.Count = 2 (a script property value of a partial quest; the game has 5 from ModF.esm)", o);
        Assert.Contains("SFM:Added.Step = 7 (a script property value of a partial quest; ModF.esm's copy leaves the script out, so the script isn't on the quest)", o);
        game.Conflict(out var report, out var json);
        Assert.Contains("| SFM:Main.Count | 2 | 5 (from ModF.esm) |", report);
        Assert.Contains("| SFM:Added.Step | 7 | none (ModF.esm's copy leaves the script out) |", report);
        Assert.Equal(["ModF.esm", null], json.GetProperty(Field).EnumerateArray().Select(u => u.GetProperty("gameUsesFrom").GetString()));
        // a later full copy with the same value: the game has it, so there is nothing to say
        game.Mod("ModL.esm", false, q => { Count(q, 2); Add(q); });
        game.Conflict(out _, out json);
        Assert.False(json.TryGetProperty(Field, out _));
    }

    /// <summary>Load orders of up to four copies: f a full one, p a partial one; a number is the value it gives Count, s adds a
    /// script, n renames the quest, e holds no script data. For each: the losses conflict must list, by who really set what (worked out by hand).</summary>
    [Theory]
    [InlineData("f5 p2", "")]
    [InlineData("f5 ps", "")]
    [InlineData("f5 p2 p3", "")]
    [InlineData("p2 p3 f5", "")]
    [InlineData("pe p2", "")]
    [InlineData("f5 fn pe p2", "ModA > ModB")]
    [InlineData("f5 fn p2", "ModA > ModB")]
    [InlineData("f5 p2s fn", "ModA > ModC, ModB > ModC")]
    [InlineData("f5 ps fs", "ModA > ModC")]
    [InlineData("f5s p2", "ModA > ModB")]
    [InlineData("fs f5 p2", "ModA > ModC")]
    [InlineData("f5 fs p2", "ModA > ModB, ModB > ModC")]
    [InlineData("ps p2 f5", "ModA > ModC")]
    [InlineData("f5 p2s f6 p3", "ModA > ModC, ModB > ModD")]
    [InlineData("f5 p2s fs f6", "ModA > ModD, ModB > ModD, ModC > ModD")]
    // round 2: stage fragments (g: a script of its own), a script left out (x), a full copy without script data (fe)
    [InlineData("f5 pg pg p", "ModB > ModD, ModC > ModD")]
    [InlineData("f5 pg p", "ModB > ModC")]
    [InlineData("f5 pg p2s", "ModB > ModC")]
    [InlineData("fe f5 p", "ModA > ModC")]
    [InlineData("f5 px p2", "ModB > ModC")]
    [InlineData("ps px p2", "ModA > ModC, ModB > ModC")]
    public void Conflict_and_patch_agree(string order, string losses)
    {
        using var game = new PartialQuestGame();
        foreach (var (kind, i) in order.Split(' ').Select((k, i) => (k, i)))
            game.Mod($"Mod{(char)('A' + i)}.esm", kind[0] == 'p', q =>
            {
                if (kind.Contains('e')) { q.VirtualMachineAdapter = null; q.Name = "E"; return; }
                if (kind.Contains('g')) Fragment(q, $"SFM:QF_{i}");
                if (kind.Contains('x')) { q.VirtualMachineAdapter!.Scripts.RemoveAt(0); return; }
                if (kind.FirstOrDefault(char.IsDigit) is not '\0' and var c) Count(q, c - '0');
                if (kind.Contains('s')) Add(q);
                if (kind.Contains('n')) q.Name = "N";
            });
        game.Conflict(out _, out var json);
        var lost = Lost(json).Select(l => l.Split(':')[0].Replace(".esm", "")).Order().ToArray();
        Assert.Equal(losses, string.Join(", ", lost));
        var o = game.Patch(out var report);
        var forwarded = report.Split('\n').Where(l => l.Contains("VirtualMachineAdapter from Mod")).Select(l => l.Split("VirtualMachineAdapter from ")[1][..4]);
        var kept = report.Split('\n').Where(l => l.Contains("both changed script SFM:Main property Count; ")).SelectMany(_ => new[] { "ModA" })   // f5 ... f6: ModC's 6 is kept
            .Concat(Regex.Matches(report, @"(Mod.)\.esm and Mod.\.esm attach different stage fragment scripts|(Mod.)\.esm removes what Mod.\.esm changes").Select(m => m.Groups[1].Value + m.Groups[2].Value));
        Assert.True(lost.Select(l => l[..4]).Distinct().SequenceEqual(forwarded.Concat(kept).Distinct().Order()), $"{string.Join(", ", lost)}\n{o}{report}");
        if (losses.Length == 0) Assert.Contains("RESULT: OK, nothing to patch", o);
    }

    static void Fragment(Quest q, string script)
    {
        q.VirtualMachineAdapter!.Script = Script(script);
        q.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = 10, ScriptName = script, FragmentName = "Fragment_Stage_0010" });
    }

    // Every way out of patch's merge of a quest's script data. The live value is ModA's (or ModB's) 5 in each; "-" in place of
    // it: the patch holds no script data; "none": no patch is needed; "off": the patch's quest has no SFM:Main. says: a line of the report.
    [Theory]
    [InlineData("merged by entry", "f5 ps p", "5", "merged by script, property, stage fragment and alias")]
    [InlineData("the later loser's data whole", "f5 pg pg p", "5", "ModC.esm's whole script data is kept. Merge the scripts in the Creation Kit, or use --pick 000802:Base.esm:VirtualMachineAdapter=<plugin>. The script property values that ModC.esm doesn't change stay: SFM:Main.Count = 5")]
    [InlineData("the same, when the last copy changes a value", "f5 pg pg p2", "5", "ModC.esm's whole script data is kept")]
    [InlineData("the same, with a script another mod added", "f5s pg pg p", "5", "script SFM:Added with its values")]
    [InlineData("the same, over a script another mod took off", "f5x pg pg p", "off", "stay: script SFM:Main left out")]
    [InlineData("the winner's data whole", "f5 pg ps pgn", "5", "ModD.esm's whole script data is kept")]
    [InlineData("a script held twice", "f5 pds pn", "5", "holds one script, property, fragment or alias twice")]
    [InlineData("a loser without script data", "fe f5 p", "5", "ModA.esm removes what ModB.esm changes: script SFM:Main with its values (from ModB.esm) stays")]
    [InlineData("a loser without script data, nothing changed since", "fe f0 pn", "-", "VirtualMachineAdapter from ModA.esm")]
    [InlineData("the same, over another mod's change", "f5 ps fe pn", "5", "ModC.esm removes what ModA.esm changes: script SFM:Main with its values (from ModA.esm) stays")]
    [InlineData("a winner without script data", "f5 ps fen pe", "none", "the winner ModC.esm's value is kept")]
    [InlineData("a pick of a partial copy", "f5 pg p", "5", "picked", "ModB.esm")]
    [InlineData("a pick of an older partial copy", "pg f5 p", "5", "picked", "ModA.esm")]
    public void Patch_never_takes_a_live_value_away(string way, string order, string count, string says, string? pick = null)
    {
        using var game = new PartialQuestGame();
        foreach (var (kind, i) in order.Split(' ').Select((k, i) => (k, i)))
            game.Mod($"Mod{(char)('A' + i)}.esm", kind[0] == 'p', q =>
            {
                if (kind.Contains('n')) q.Name = "N";
                if (kind.Contains('e')) { q.VirtualMachineAdapter = null; q.Name = "E"; return; }
                if (kind.FirstOrDefault(char.IsDigit) is not '\0' and var c) Count(q, c == '0' ? 10 : c - '0');
                if (kind.Contains('s')) Add(q);
                if (kind.Contains('g')) Fragment(q, $"SFM:QF_{i}");
                if (kind.Contains('x')) q.VirtualMachineAdapter!.Scripts.RemoveAll(s => s.Name == Main);
                if (kind.Contains('d')) q.VirtualMachineAdapter!.Scripts.Add(Script(Main, Int("Count", 1)));
            });
        var o = game.Patch(out var report, pick is null ? [] : ["--pick", $"{game.Quest}:VirtualMachineAdapter={pick}"]);
        Assert.True(report.Replace("\\", "").Contains(says), way + "\n" + o + report);
        if (count == "none") Assert.Contains("RESULT: OK, nothing to patch", o);
        else if (count == "-") Assert.True(game.Patched() is null or { Scripts.Count: 0 }, way);
        else if (count == "off") Assert.DoesNotContain(game.Patched()!.Scripts, s => s.Name == Main);
        else Assert.Equal(int.Parse(count), game.PatchedCount());
    }

    // ---- the shared code ----

    [Fact]
    public void A_quest_without_such_a_value_is_left_to_the_old_code()
    {
        static Quest Copy(bool partial, int? count)
        {
            var q = new Quest(FormKey.Factory("000800:Base.esm"), StarfieldRelease.Starfield);
            if (partial) q.MajorRecordFlagsRaw |= SfModCheck.Conflict.FieldCompare.PartialFormFlag;
            if (count is { } c) q.VirtualMachineAdapter = new QuestAdapter { Scripts = { Script(Main, Int("Count", c)) } };
            return q;
        }
        static SfModCheck.Conflict.PartialQuest? Of(params IMajorRecordGetter[] copies) =>
            SfModCheck.Conflict.PartialQuest.Of(copies.Select((c, i) => ($"Mod{i}.esm", c)).ToList(), Assert.Fail);
        Assert.Null(Of(Copy(true, 2)));                      // no earlier copy is known
        Assert.Null(Of(Copy(false, 10), Copy(false, 2)));
        Assert.Null(Of(Copy(false, 10), Copy(true, 10)));
        Assert.Null(Of(Copy(false, 10), Copy(true, null)));
        Assert.Null(Of(new Keyword(FormKey.Factory("000800:Base.esm"), StarfieldRelease.Starfield), Copy(true, 2)));
        // a partial copy over a partial one: the first copy's value stays
        var q = Of(Copy(true, 10), Copy(true, 3), Copy(true, 2));
        Assert.NotNull(q);
        Assert.Equal(["10", "10"], new[] { 1, 2 }.Select(i => Assert.Single(q.Unused(i)).Used));
        Assert.Equal([true, false, false], new[] { 0, 1, 2 }.Select(q.Provides));
        // the earlier copy has no script data at all
        q = Of(Copy(false, null), Copy(true, 2));
        Assert.Null(Assert.Single(q!.Unused(1)).Used);
        // which copy the values come from, and which the rest
        q = Of(Copy(false, 10), Copy(false, 5), Copy(true, 2), Copy(true, null))!;
        Assert.Equal([0, 1, 1, 1], new[] { 0, 1, 2, 3 }.Select(q.ValuesFrom));
        Assert.Equal([true, true, true, false], new[] { 0, 1, 2, 3 }.Select(q.GivesRest));
        Assert.Equal(("5", "Mod1.esm"), (Assert.Single(q.Unused(2)).Used, q.Unused(2)[0].From));
        q = Of(Copy(false, null), Copy(true, 2));
        Assert.Empty(Assert.Single(q.Used(1)!.Scripts).Properties);
    }
}
