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

    /// <summary>0.41.0: a choice for the whole record that names a partial copy could never take a field that copy doesn't set, so a choice for
    /// that field isn't the reason.</summary>
    [Fact]
    public void A_choice_for_a_field_a_partial_copy_lacks_isnt_why_that_copy_wasnt_used()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => { q.Name = "A"; });
        game.Mod("ModB.esm", false, q => { q.Name = "B"; });
        game.Mod("ModC.esm", true, q => q.VirtualMachineAdapter!.Scripts.Add(Script("SFM:Extra")));
        var (_, stdout, stderr) = game.Run("patch", "--out", Path.Combine(game.Dir, "patch"), "--pick", $"{game.Quest}=ModC.esm", "--pick", $"{game.Quest}:Name=ModA.esm");
        var warning = $"WARNING: --pick {game.Quest}=ModC.esm was not used: that record has no Choice field that ModC.esm supplies, or the record isn't patched";
        Assert.True(stderr.Contains(warning), stdout + stderr);
    }

    /// <summary>A pick of a field that its plugin can't supply says why.</summary>
    [Fact]
    public void A_field_pick_that_cant_be_used_says_why()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => { q.Name = "A"; });
        game.Mod("ModB.esm", false, q => { q.Name = "B"; });
        game.Mod("ModC.esm", true, q => Count(q, 2));
        game.Write("Other.esm", PluginStyle.Light, "Base.esm", (m, _) => m.Keywords.AddNew("O_Key"));
        var (_, stdout, stderr) = game.Run("patch", "--out", Path.Combine(game.Dir, "patch"),
            "--pick", $"{game.Quest}:Name=ModC.esm", "--pick", $"{game.Quest}:VirtualMachineAdapter=ModC.esm", "--pick", $"{game.Quest}:Summary=Other.esm", "--pick", $"{game.Quest}:Sumary=ModA.esm");
        foreach (var (pick, why) in new[]
        {
            ("Name=ModC.esm", "ModC.esm's copy of that record is partial and doesn't set Name"),
            ("VirtualMachineAdapter=ModC.esm", $"ModC.esm's copy of that record is partial and changes only script property values there, and {SfModCheck.Conflict.PartialQuest.Fact}"),
            ("Summary=Other.esm", "Other.esm doesn't hold that record"),
            ("Sumary=ModA.esm", "Quest records have no field Sumary (the patch report and conflict's report name the fields)"),
        })
            Assert.True(stderr.Contains($"WARNING: --pick {game.Quest}:{pick} was not used: {why}"), pick + stdout + stderr);
    }

    /// <summary>0.41.0: patch-decisions.json shows a partial copy's script data as the game uses it. This copy leaves the property Key out, and the game keeps it.</summary>
    [Fact]
    public void The_decisions_show_a_partial_quests_scripts_as_the_game_has_them()
    {
        using var game = new PartialQuestGame();
        game.Mod("ModA.esm", false, q => { q.Name = "A"; });
        game.Mod("ModB.esm", false, q => { q.Summary = "B"; });
        game.Mod("ModC.esm", true, q =>
        {
            q.VirtualMachineAdapter!.Scripts[0].Properties.RemoveAll(p => p.Name == "Key");
            q.VirtualMachineAdapter.Scripts.Add(Script("SFM:Extra"));
        });
        game.Patch(out _);
        var data = PatchChoicesTests.Field(JsonDocument.Parse(File.ReadAllText(Path.Combine(game.Dir, "patch", "patch-decisions.json"))).RootElement, game.Quest.ToString(), "VirtualMachineAdapter");
        var mine = data.GetProperty("values").EnumerateArray().Single(v => v.GetProperty("plugin").GetString() == "ModC.esm").GetProperty("value").GetString()!;
        Assert.True(mine.Contains("SFM:Extra") && mine.Contains("ScriptObjectProperty"), data.ToString());
        Assert.Equal(mine, data.GetProperty("patchValue").GetString());
        // it doesn't set the name, so there is no value to show and no line that takes it
        var name = PatchChoicesTests.Field(JsonDocument.Parse(File.ReadAllText(Path.Combine(game.Dir, "patch", "patch-decisions.json"))).RootElement, game.Quest.ToString(), "Name").GetProperty("values").EnumerateArray().Last();
        Assert.Equal(("ModC.esm", null, false, null), (name.GetProperty("plugin").GetString(), name.GetProperty("value").GetString(), name.GetProperty("sameAsPatch").GetBoolean(), name.GetProperty("choicesLine").GetString()));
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
