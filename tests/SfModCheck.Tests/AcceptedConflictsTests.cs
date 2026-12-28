// conflict --accept-file (0.41.0, AcceptedConflicts.cs): lost changes the user accepts, by a line of a text file or by a
// group of plugins. Made-up load orders, as in ConflictTests.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public partial class ConflictTests
{
    static readonly string[] AB = ["Base.esm", "ModA.esm", "ModB.esm"], ABC = [.. AB, "ModC.esm"];

    /// <summary>ModA changes the value and the weight and ModB another value, so ModA loses both.</summary>
    static Game Clash()
    {
        var game = new Game();
        game.Mod("ModA.esm", (m, open) => { var x = Misc(m, open("Base.esm")); (x.Value, x.Weight) = (10, 3); });
        game.Mod("ModB.esm", (m, open) => Misc(m, open("Base.esm")).Value = 20);
        return game;
    }

    /// <summary>ModC, a patch that keeps ModB's value.</summary>
    static void Settle(Game game) => game.Mod("ModC.esm", (m, open) => { var x = Misc(m, open("Base.esm")); (x.Value, x.Weight) = (20, 1); });

    static string Write(Game game, string name, params string[] lines)
    {
        var path = Path.Combine(game.Dir, name);
        File.WriteAllLines(path, lines);
        return path;
    }

    static (int Code, string Out, string Err, JsonElement Json) Accept(Game game, string[] active, params string[] files)
    {
        var (outDir, txt) = (Path.Combine(game.Dir, "report"), Path.Combine(game.Dir, "Plugins.txt"));
        File.WriteAllLines(txt, active.Select(a => "*" + a));
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        var (code, o, e) = ExeTests.RunSplit(["conflict", "--data", game.Data, "--plugins", txt, "--out", outDir, "--quiet", .. files.SelectMany(f => new[] { "--accept-file", f })]);
        var json = Path.Combine(outDir, "conflicts.json");
        return (code, o, e, File.Exists(json) ? JsonDocument.Parse(File.ReadAllText(json)).RootElement.Clone() : default);
    }

    static string[] AcceptedRows(JsonElement json) => json.GetProperty("accepted").EnumerateArray()
        .Select(l => $"{S(l, "Loser")} {string.Join("+", Fields(l))} by {string.Join(" and ", l.GetProperty("acceptedBy").EnumerateArray().Select(b => b.GetString()))}").ToArray();
    static bool Settled(JsonElement json) => json.GetProperty("records").EnumerateArray().Single(r => S(r, "recordType") == "MiscItem").GetProperty("accepted").GetBoolean();
    static string Crc(Game game, string plugin) => AcceptedConflicts.Crc32(Path.Combine(game.Data, plugin)).ToString("X8");

    [Fact]
    public void The_line_the_report_prints_accepts_the_change_which_stays_in_the_report_and_no_longer_counts()
    {
        using var game = Clash();
        var plain = Accept(game, AB);
        Assert.StartsWith("RESULT: OK, 1 lost-change entries (0 official, 1 mod vs mod), 0 benign", ExeTests.ResultLine(plain.Out));
        Assert.False(plain.Json.TryGetProperty("accepted", out _));
        var line = Page(game, "report.md").Split('\n').Single(l => l.Contains(":ModA.esm:ModB.esm:")).Trim();
        Assert.EndsWith(":Base.esm:ModA.esm:ModB.esm:Value, Weight  # MiscItem B_Misc", line);
        Assert.Contains(line, Page(game, "report.html"));

        var (code, o, e, json) = Accept(game, AB, Write(game, "ok.txt", "# looked at", "", line));
        Assert.Equal(0, code);
        Assert.DoesNotContain("WARNING", e);
        Assert.StartsWith("RESULT: OK, 0 lost-change entries (0 official, 0 mod vs mod), 1 accepted entry shown apart, 0 benign", ExeTests.ResultLine(o));
        Assert.Empty(Lost(json));
        Assert.Equal(["ModA.esm Value+Weight by ok.txt line 3"], AcceptedRows(json));
        Assert.Equal("clash: original, clash-loses, clash-wins", Classes(json));   // it is still a clash, marked as accepted
        Assert.True(Settled(json));
        Assert.Contains("| Lost changes you accept (--accept-file) | 1 |", Page(game, "report.md"));
        Assert.Contains("| clash | 1, 1 of them accepted | ", Page(game, "report.md"));
        Assert.Contains("| Value | Choice | ok.txt line 3 | ", Page(game, "report.md"));
        Assert.Contains("<td>ok.txt line 3</td>", Page(game, "report.html"));
        // no group and no warning: no empty list, and one empty line
        Assert.DoesNotContain("<ul class=\"problems\"></ul>", Page(game, "report.html"));
        Assert.Matches(@"[^\r\n]\r?\n\r?\n\| Record \| Winning plugin \| Loses changes from \| Field \| Kind \| Accepted by", Page(game, "report.md"));
    }

    [Fact]
    public void A_field_that_is_not_named_still_counts()
    {
        using var game = Clash();
        var id = BaseMisc(game);
        var (_, o, _, json) = Accept(game, AB, Write(game, "part.txt", $"{id}:moda.ESM:ModB.esm:value"));   // names in any letter case
        Assert.Equal(["Weight"], Fields(Assert.Single(Lost(json))));
        Assert.Equal(["ModA.esm Value by part.txt line 1"], AcceptedRows(json));
        Assert.False(Settled(json));
        Assert.StartsWith("RESULT: OK, 1 lost-change entries (0 official, 1 mod vs mod), 1 accepted entry shown apart, ", ExeTests.ResultLine(o));
    }

    [Fact]
    public void A_line_or_a_field_that_matches_nothing_gets_a_warning()
    {
        using var game = Clash();
        var id = BaseMisc(game);
        var (code, o, e, json) = Accept(game, AB, Write(game, "old.txt", $"{id}:ModB.esm:ModA.esm:Value", $"{id}:ModA.esm:ModB.esm:Value, Name"));
        Assert.Equal(0, code);
        Assert.Contains($"WARNING: old.txt line 1 matched no lost change: {id}:ModB.esm:ModA.esm:Value. ", e);
        Assert.Contains($"WARNING: old.txt line 2 matched no lost change: {id}:ModA.esm:ModB.esm:Name. ", e);
        Assert.Contains("1 accepted entry shown apart (2 WARNINGs about --accept-file), ", ExeTests.ResultLine(o));
        Assert.Equal(2, json.GetProperty("acceptFiles").GetProperty("warnings").GetArrayLength());
        Assert.Equal(2, Page(game, "report.md").Split("- **WARNING** old.txt line").Length - 1);
        Assert.Matches(@"- \*\*WARNING\*\* old.txt line 2 [^\r\n]+\r?\n\r?\n\| Record", Page(game, "report.md"));   // an empty line, or the table isn't one
        Assert.Contains("WARNING</span> old.txt line 2 matched", Page(game, "report.html"));
    }

    [Theory]
    [InlineData("a.txt", "00000A:Base.esm:ModA.esm:ModB.esm", "a.txt line 2: \"00000A:Base.esm:ModA.esm:ModB.esm\" doesn't have its five parts")]
    [InlineData("a.txt", "00000A:Base.esm:ModA.esm:ModB.esm: # all of it", "names no field")]
    [InlineData("a.txt", "00000A:Base.esm:ModA.esm:ModB.esm:*", "holds a wildcard")]
    [InlineData("a.txt", "nothing:Base.esm:ModA.esm:ModB.esm:Value", "doesn't start with a record")]
    [InlineData("a.txt", "00000A:Base.esm:..\\ModA.esm:ModB.esm:Value", "where a plugin's file name goes")]
    [InlineData("a.modgroups", "ModA.esm", "stands before the first group")]
    [InlineData("a.MODGROUPS", "[]", "names no group")]
    [InlineData("a.modgroups", "[Two]\n@ModA.esm:12345", "has the checksum \"12345\"")]
    [InlineData("a.modgroups", "[Two]\n@#", "doesn't name a plugin")]
    public void A_line_that_can_not_be_read_stops_the_run(string file, string text, string why)
    {
        using var game = Clash();
        var (code, o, e, json) = Accept(game, AB, Write(game, file, file.EndsWith("txt") ? "# a comment" : "; a comment", text));
        Assert.Equal(2, code);
        Assert.Contains(why, o + e);
        Assert.StartsWith("RESULT: CANNOT CHECK", ExeTests.ResultLine(o));
        Assert.Equal(JsonValueKind.Undefined, json.ValueKind);
        (code, o, e, _) = Accept(game, AB, Path.Combine(game.Dir, "none.txt"));
        Assert.Equal(2, code);
        Assert.Contains("none.txt: no such file. A path with spaces needs quotes around it.", o + e);
    }

    [Fact]
    public void A_group_hides_the_middle_copy_and_says_how_much_it_hides()
    {
        using var game = Clash();
        Settle(game);
        var file = Write(game, "patch.modgroups", "; checked together", "[My patch]", $"@ModA.esm:{Crc(game, "ModA.esm")}", $"@ModB.esm:00000000,{Crc(game, "ModB.esm").ToLowerInvariant()}", "#ModC.esm");
        var (code, o, e, json) = Accept(game, ABC, file);
        Assert.Equal(0, code);
        Assert.DoesNotContain("WARNING", e);
        Assert.Empty(Lost(json));
        Assert.Equal(["ModA.esm Value+Weight by group \"My patch\" (patch.modgroups line 2)"], AcceptedRows(json));
        Assert.Contains("1 accepted entry shown apart (1 of them hidden by a group), ", ExeTests.ResultLine(o));
        Assert.Contains("- group \"My patch\" (patch.modgroups line 2) hides 1 lost change in 1 record.", Page(game, "report.md"));
        Assert.Contains("hides 1 lost change in 1 record.</li>", Page(game, "report.html"));
        Assert.Equal(1, json.GetProperty("acceptFiles").GetProperty("groups")[0].GetProperty("hidden").GetInt32());
    }

    [Fact]
    public void A_group_never_hides_a_clash_that_nobody_solved_without_saying_so()
    {
        // no patch at all: ModB, both hidden and hiding, hides what ModA loses to it
        using var game = Clash();
        var (_, o, _, json) = Accept(game, AB, Write(game, "trap.modgroups", "[Both]", "ModA.esm", "ModB.esm"));
        Assert.Equal(["ModA.esm Value+Weight by group \"Both\" (trap.modgroups line 1)"], AcceptedRows(json));
        Assert.Contains("(1 of them hidden by a group)", ExeTests.ResultLine(o));
        Assert.Contains("| Value | Choice | group \"Both\"", Page(game, "report.md"));
    }

    // The group is left out, or hides nothing, and the lost change counts. {A} and {B}: the checksums of ModA and ModB.
    [Theory]
    [InlineData("ModA.esm:00000000|ModB.esm", "the checksum of ModA.esm is {A}, and the group has 00000000")]
    [InlineData("+ModA.esm:00000000|ModB.esm", "the checksum of ModA.esm is {A}, and the group has 00000000")]
    [InlineData("ModA.esm|ModB.esm|ModC.esm", "ModC.esm isn't in the load order")]
    [InlineData("ModA.esm|-ModC.esm|ModB.esm", "ModC.esm isn't in the load order")]
    [InlineData("ModB.esm|ModA.esm", "ModA.esm loads before ModB.esm, and the group has them the other way round")]
    [InlineData("{ModB.esm|ModA.esm", "ModA.esm loads before ModB.esm, and the group has them the other way round")]
    [InlineData("ModA.esm|@ModB.esm", "no plugin in it can hide one above it")]
    [InlineData("#ModA.esm|ModB.esm", "no plugin in it can hide one above it")]
    [InlineData("!Base.esm|ModA.esm|ModB.esm", "Base.esm is in the load order, and the group is only for a load order without it")]
    [InlineData("!ModA.esm:{A}|Base.esm|ModB.esm", "ModA.esm is in the load order, and the group is only for a load order without it")]
    [InlineData("Base.esm|ModA.esm:{A}|-ModB.esm", "\"G\" (g.modgroups line 1) hides no lost change")]   // Base.esm loses nothing
    public void A_group_that_does_not_fit_is_left_out_with_a_warning(string group, string why)
    {
        using var game = Clash();
        string Sums(string s) => s.Replace("{A}", Crc(game, "ModA.esm"));
        var (code, o, e, json) = Accept(game, AB, Write(game, "g.modgroups", ["[G]", .. Sums(group).Split('|')]));
        Assert.Equal(0, code);
        Assert.Contains("WARNING: ", e);
        Assert.Contains(Sums(why), e);
        Assert.Single(Lost(json));
        Assert.Empty(AcceptedRows(json));
        Assert.Contains("0 accepted entries shown apart (1 WARNING about --accept-file), ", ExeTests.ResultLine(o));
    }

    // Signs that let the group through
    [Theory]
    [InlineData("ModA.esm|+ModC.esm|ModB.esm")]                 // may be missing
    [InlineData("!ModC.esm|ModA.esm|ModB.esm")]                 // must be missing, and is
    [InlineData("!ModB.esm:00000000|ModA.esm|ModB.esm")]        // only another version of it is unwanted
    [InlineData("@{ModA.esm|#{ModB.esm")]
    [InlineData("}Base.esm|ModA.esm|ModB.esm")]
    [InlineData("  ModA.esm : {A} , 00000000 |ModB.esm")]
    [InlineData("}ModB.esm|ModA.esm|}ModB.esm")]   // named twice: one line below the loser is enough
    public void The_signs_of_a_group_are_read(string group)
    {
        using var game = Clash();
        var (_, _, e, json) = Accept(game, AB, Write(game, "g.modgroups", ["[G]", .. group.Replace("{A}", Crc(game, "ModA.esm")).Split('|')]));
        Assert.DoesNotContain("WARNING", e);
        Assert.Single(AcceptedRows(json));
    }

    [Fact]
    public void A_change_lost_to_a_plugin_outside_the_group_still_counts_and_the_report_names_that_plugin()
    {
        using var game = Clash();
        game.Mod("ModC.esm", (m, open) => { var x = Misc(m, open("Base.esm")); (x.Value, x.Weight) = (30, 1); });   // installed later, in no group
        var file = Write(game, "g.modgroups", "[G]", "@ModA.esm", "#ModB.esm");
        var (_, o, e, json) = Accept(game, ABC, file);
        Assert.Equal(["ModA.esm", "ModB.esm"], Lost(json).Select(l => S(l, "Loser")).Order());
        Assert.Empty(AcceptedRows(json));
        Assert.False(Settled(json));
        Assert.StartsWith("RESULT: OK, 2 lost-change entries (0 official, 2 mod vs mod), 0 accepted entries shown apart", ExeTests.ResultLine(o));
        const string why = "group \"G\" (g.modgroups line 1) does not hide 1 lost change in 1 record, because a plugin that isn't in the group wins: ModC.esm";
        Assert.Contains($"- {why}.", Page(game, "report.md"));
        Assert.Contains($"{System.Net.WebUtility.HtmlEncode(why)}.</li>", Page(game, "report.html"));
        // neither report says that it "hides 0 lost changes"
        Assert.DoesNotContain("hides 0", Page(game, "report.md") + Page(game, "report.html"));

        // once a line accepts the change, it doesn't count, and nothing says that it does
        (_, _, _, json) = Accept(game, ABC, file, Write(game, "ok.txt", $"{BaseMisc(game)}:ModA.esm:ModC.esm:Value,Weight"));
        Assert.Equal(["ModA.esm Value+Weight by ok.txt line 1"], AcceptedRows(json));
        Assert.DoesNotContain("does not hide", Page(game, "report.md"));

        // with the winner in the group too, the group is about all three
        (_, _, _, json) = Accept(game, ABC, Write(game, "g.modgroups", "[G]", "@ModA.esm", "#ModB.esm", "#ModC.esm"));
        Assert.Equal(["ModA.esm Value+Weight by group \"G\" (g.modgroups line 1)"], AcceptedRows(json));
        Assert.Equal("ModB.esm", S(Assert.Single(Lost(json)), "Loser"));
        Assert.DoesNotContain("does not hide", Page(game, "report.md"));
    }

    [Fact]
    public void Accepted_entries_have_the_priorities_that_lost_ones_have()
    {
        using var game = new Game();
        var injected = new FormKey(ModKey.FromFileName("Base.esm"), 0xFFFFF0);   // every field of it that counts is critical
        void Add(string name, int value) => game.Mod(name, (m, open) =>
        {
            Misc(m, open("Base.esm")).Value = value;
            m.MiscItems.Add(new MiscItem(injected, StarfieldRelease.Starfield) { EditorID = "I_Misc", Value = value });
        });
        Add("ModA.esm", 10); Add("ModB.esm", 20); Add("ModC.esm", 30);
        static string[] Priorities(JsonElement json, string list) => json.GetProperty(list).EnumerateArray()
            .Select(l => $"{S(l, "formKey")} {S(l, "Loser")} {S(l, "priority")}: {string.Join(", ", l.GetProperty("Fields").EnumerateArray().Select(f => S(f, "priority")))}").Order().ToArray();
        var lost = Priorities(Accept(game, ABC).Json, "lost");
        Assert.Contains($"{injected} ModB.esm critical: critical", lost);
        Assert.Contains($"{BaseMisc(game)} ModA.esm normal: normal", lost);
        var (_, _, _, json) = Accept(game, ABC, Write(game, "g.modgroups", "[G]", "ModA.esm", "ModB.esm", "ModC.esm"));
        Assert.Empty(Lost(json));
        Assert.Equal(lost, Priorities(json, "accepted"));
    }

    const string PatchBringsBack = "sf-mod-check patch doesn't read --accept-file: it also brings back forwardable changes you accepted, and it merges most lists that both plugins changed, accepted ones too. " +
        "To keep an accepted change out of the patch, put <FormKey>=leave-alone in a file for patch --choices: that leaves out the whole record, while an accept line can name single fields.";

    static FormList TheList(StarfieldMod m, Func<string, IStarfieldModGetter> open) => m.FormLists.GetOrAddAsOverride(open("Base.esm").FormLists.First());

    /// <summary>ModA's value and weight are lost to ModB, which carries the old ones. ModB's and ModC's changes to a list are
    /// lost to the mod after them: ModD is the last. ModC's value of a second item is lost to ModD, which carries the old one.</summary>
    static Game Advised()
    {
        var game = new Game();
        game.Mod("Own.esm", (m, open) => { open("Base.esm"); m.MiscItems.AddNew("O_Misc").Value = 5; });
        game.Mod("ModA.esm", (m, open) => { var x = Misc(m, open("Base.esm")); (x.Value, x.Weight) = (10, 3); });
        game.Mod("ModB.esm", (m, open) => { Misc(m, open("Base.esm")).EditorID = "B_MiscB"; TheList(m, open).Items.RemoveAt(0); });
        game.Mod("ModC.esm", (m, open) => { TheList(m, open).Items.RemoveAt(1); Misc(m, open("Own.esm")).Value = 10; });
        game.Mod("ModD.esm", (m, open) => { TheList(m, open).Items.RemoveAt(2); Misc(m, open("Own.esm")).EditorID = "O_MiscD"; });
        return game;
    }
    static readonly string[] AdvisedOrder = ["Base.esm", "Own.esm", "ModA.esm", "ModB.esm", "ModC.esm", "ModD.esm"];

    [Theory]
    [InlineData("MiscItem:ModA.esm:ModB.esm:Value")]   // forwardable
    [InlineData("FormList:ModB.esm:ModD.esm:Items")]   // a list both changed
    public void The_advice_to_run_patch_says_that_it_brings_accepted_changes_back(string accepted)
    {
        using var game = Advised();
        // each kind of advice that sends the user to patch, in report.md: under Recommended actions, and in the pair's section
        List<string> Advice(string says) => Page(game, "report.md").Split('\n').Where(l => l.StartsWith("- ") && l.Contains(says)).ToList();
        string[] kinds = ["Build it with sf-mod-check patch", "sf-mod-check patch --pick", "Build one local patch that restores all"];
        var (_, _, _, json) = Accept(game, AdvisedOrder);
        Assert.All(kinds, k => Assert.NotEmpty(Advice(k)));
        Assert.DoesNotContain("doesn't read --accept-file", Page(game, "report.md") + Page(game, "report.html"));

        var parts = accepted.Split(':', 2);
        var id = Lost(json).First(l => S(l, "RecordType") == parts[0] && S(l, "Loser") == parts[1].Split(':')[0]).GetProperty("formKey").GetString();
        (_, _, var e, json) = Accept(game, AdvisedOrder, Write(game, "ok.txt", $"{id}:{parts[1]}"));
        Assert.DoesNotContain("WARNING", e);
        Assert.Single(AcceptedRows(json));
        Assert.All(kinds, k => { Assert.NotEmpty(Advice(k)); Assert.All(Advice(k), l => Assert.Contains(Report.Md(PatchBringsBack), l)); });
        Assert.Contains(System.Net.WebUtility.HtmlEncode(PatchBringsBack), Page(game, "report.html"));
        var others = Page(game, "report.md").Split('\n').Where(l => l.StartsWith("- **") && !l.Contains("sf-mod-check patch") && !l.Contains("Build one local patch")).ToList();
        Assert.Contains(others, l => l.Contains("would not help"));
        Assert.All(others, l => Assert.DoesNotContain("--accept-file", l));   // only advice about patch says it

        // and it is so: the patch has ModA's value, and the list without what ModB, ModC and ModD each took out
        var (_, o, _) = ExeTests.RunSplit("patch", "--data", game.Data, "--plugins", Path.Combine(game.Dir, "Plugins.txt"), "--out", Path.Combine(game.Dir, "patch"), "--name", "P.esm");
        Assert.StartsWith("RESULT: OK, ", ExeTests.ResultLine(o));
        using var g = new GameData(game.Data, [Path.Combine(game.Dir, "patch")]);
        Assert.Equal(10, g.Open("P.esm").MiscItems.Single(x => x.FormKey == BaseMisc(game)).Value);
        Assert.Equal(597, g.Open("P.esm").FormLists.Single().Items.Count);
    }

    [Fact]
    public void The_advice_is_silent_when_patch_builds_none_of_the_accepted_changes()
    {
        using var game = new Game();
        game.Mod("Own.esm", (m, open) =>
        {
            open("Base.esm");
            var quest = m.Quests.AddNew("O_Quest");
            quest.Scenes.Add(new Scene(m) { EditorID = "O_Scene", Quest = quest.ToNullableLink<IQuestGetter>(), Notes = "old" });
        });
        static void Scene(StarfieldMod m, Func<string, IStarfieldModGetter> open, string notes)
        {
            var quest = open("Own.esm").Quests.First();
            var copy = quest.Scenes[0].DeepCopy();
            copy.Notes = notes;
            m.Quests.GetOrAddAsOverride(quest).Scenes.Add(copy);
        }
        game.Mod("ModA.esm", (m, open) => { Misc(m, open("Base.esm")).Value = 10; Scene(m, open, "A"); TheList(m, open).Items.RemoveAt(0); });
        game.Mod("ModB.esm", (m, open) => { Misc(m, open("Base.esm")).EditorID = "B_MiscB"; Scene(m, open, "B"); });
        game.Mod("ModC.esm", (m, open) => TheList(m, open).Items.RemoveAt(1));   // no move of ModA helps
        string[] order = ["Base.esm", "Own.esm", "ModA.esm", "ModB.esm", "ModC.esm"];
        var scene = Lost(Accept(game, order).Json).Single(l => S(l, "RecordType") == "Scene");
        var (_, _, _, json) = Accept(game, order, Write(game, "ok.txt", $"{S(scene, "formKey")}:ModA.esm:ModB.esm:{string.Join(",", Fields(scene))}"));
        Assert.Equal(["ModA.esm Notes by ok.txt line 1"], AcceptedRows(json));
        Assert.Contains("Build it with sf-mod-check patch", Page(game, "report.md"));
        Assert.DoesNotContain("doesn't read --accept-file", Page(game, "report.md") + Page(game, "report.html"));
    }

    static LostChange Change(string type, string loser, string winner, bool both, bool minor) =>
        new(FormKey.Factory("000801:Base.esm"), type, "B_Any", null, "Base.esm", loser, false, winner, false,
            [new("Any", both, "", "", [new("differs", minor)], "", [new("changes", minor)], [])]);

    [Theory]
    [InlineData("MiscItem", "ModB.esm", false, false, true)]
    [InlineData("MiscItem", "ModB.esm", true, false, true)]
    [InlineData("Cell", "ModB.esm", true, false, true)]
    [InlineData("DialogTopic", "ModB.esm", false, false, true)]
    [InlineData("Scene", "ModB.esm", false, false, false)]
    [InlineData("DialogBranch", "ModB.esm", true, false, false)]
    [InlineData("NavigationMeshInfoMap", "ModB.esm", false, false, false)]
    [InlineData("NoSuchRecord", "ModB.esm", false, false, false)]
    [InlineData("MiscItem", "ModB.esm", false, true, false)]   // no effect
    [InlineData("MiscItem", "BlueprintShips-Starfield.esm", false, false, false)]   // nothing brings it back
    public void Only_what_patch_builds_could_go_into_a_patch(string type, string winner, bool both, bool minor, bool goes)
    {
        var l = Change(type, "ModA.esm", winner, both, minor);
        Assert.Equal(goes, AcceptedConflicts.PatchTakes(l, l.Fields[0]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_a_group_hides_and_what_it_does_not_is_on_the_screen_and_in_the_log(bool quiet)
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, open) => { Misc(m, open("Base.esm")).Value = 10; TheList(m, open).Items.RemoveAt(0); });
        game.Mod("ModB.esm", (m, open) => { Misc(m, open("Base.esm")).Value = 20; TheList(m, open).Items.RemoveAt(1); });
        game.Mod("ModC.esm", (m, open) => Misc(m, open("Base.esm")).Value = 30);
        var file = Write(game, "g.modgroups", "[G]", "@ModA.esm", "#ModB.esm");
        var (txt, log) = (Path.Combine(game.Dir, "Plugins.txt"), Path.Combine(game.Dir, "run.log"));
        File.WriteAllLines(txt, ABC.Select(a => "*" + a));
        var (code, _, e) = ExeTests.RunSplit(["conflict", "--data", game.Data, "--plugins", txt, "--out", Path.Combine(game.Dir, "report"), "--accept-file", file, "--log", log, .. quiet ? new[] { "--quiet" } : []]);
        Assert.Equal(0, code);
        const string hides = "group \"G\" (g.modgroups line 1) hides 1 lost change in 1 record; the report lists them as accepted",
            doesNot = "group \"G\" (g.modgroups line 1) does not hide 1 lost change in 1 record, because a plugin that isn't in the group wins: ModC.esm";
        var screen = e.Split('\n').Select(l => l.Trim()).ToList();
        foreach (var line in new[] { hides, doesNot })
        {
            Assert.Equal(quiet ? 0 : 1, screen.Count(l => l == $"note: {line}"));
            Assert.Single(File.ReadLines(log), l => l.EndsWith($"accept file: {line}"));
        }
        // report.md has both, then an empty line, without which the table would not be one
        Assert.Matches("hides 1 lost change in 1 record\\.\r?\n- group .* wins: ModC\\.esm\\.\r?\n\r?\n\\| Record", Page(game, "report.md"));
    }

    [Fact]
    public void The_line_about_an_outside_plugin_counts_and_names_each_plugin_once()
    {
        var accepts = new AcceptedConflicts();
        var group = new PluginGroup("G", "g.modgroups line 1", []);
        accepts.OutsideWins.Add((group, Change("MiscItem", "ModA.esm", "Bad\u202EName.esm", false, false)));
        accepts.OutsideWins.Add((group, Change("Keyword", "ModB.esm", "Bad\u202EName.esm", false, false) with { FormKey = FormKey.Factory("000802:Base.esm") }));
        accepts.OutsideWins.Add((group, Change("Keyword", "ModC.esm", "Bad\u202EName.esm", false, false) with { FormKey = FormKey.Factory("000802:Base.esm") }));
        accepts.OutsideWins.Add((new PluginGroup("G", "other.modgroups line 1", []), Change("MiscItem", "ModA.esm", "Other.esm", false, false)));
        Assert.Equal($"{group.Label} does not hide 3 lost changes in 2 records, because a plugin that isn't in the group wins: {SafeText.OneLine("Bad\u202EName.esm")}", accepts.NotHiding(group));
        Assert.DoesNotContain("\u202E", accepts.NotHiding(group), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@ModA.esm|#ModB.esm|!ModC.esm:00000001", true)]     // another version of ModC.esm than the group forbids
    [InlineData("{ModC.esm|{ModA.esm|{ModB.esm", false)]             // the winner is above the loser
    [InlineData("#ModA.esm|ModB.esm|#ModC.esm", false)]              // the loser is never hidden
    [InlineData("@ModA.esm|#Other.esm|@ModB.esm|@ModC.esm", false)]  // Other.esm hides, but doesn't hold the record
    [InlineData("@ModA.esm|}#Base.esm|@ModC.esm", false)]            // Base.esm hides and holds it, and loads before the loser
    public void A_change_still_counts_in_every_other_case(string group, bool outside)
    {
        using var game = Clash();
        Settle(game);
        game.Mod("Other.esm", (m, _) => m.Keywords.AddNew("O_Kw"));
        var (_, _, e, json) = Accept(game, ["Base.esm", "ModA.esm", "Other.esm", "ModB.esm", "ModC.esm"], Write(game, "g.modgroups", ["[G]", .. group.Split('|')]));
        Assert.DoesNotContain("left out", e);   // the group is used
        Assert.Contains("ModA.esm", Lost(json).Select(l => S(l, "Loser")));
        Assert.DoesNotContain(AcceptedRows(json), r => r.StartsWith("ModA.esm"));
        Assert.Equal(outside, Page(game, "report.md").Contains("does not hide"));
    }

    [Fact]
    public void A_plugin_that_makes_the_record_another_type_hides_nothing_of_it()
    {
        // ModB and ModB2 hold the FormID as a keyword, so neither of them holds the item that ModA changed
        using var game = Clash();
        var key = BaseMisc(game);
        void Keyword(string name) => game.Mod(name, (m, open) => { open("Base.esm"); m.Keywords.Add(new Keyword(key, StarfieldRelease.Starfield) { EditorID = "B_NowAKeyword" }); });
        Keyword("ModB.esm"); Keyword("ModB2.esm");
        Settle(game);
        string[] order = [.. AB, "ModB2.esm", "ModC.esm"];
        var (_, _, _, json) = Accept(game, order, Write(game, "g.modgroups", "[G]", "@ModA.esm", "#ModB.esm", "#ModB2.esm", "@ModC.esm"));
        Assert.Contains("ModA.esm", Lost(json).Select(l => S(l, "Loser")));
        Assert.Empty(AcceptedRows(json));
    }

    [Fact]
    public void A_group_name_adds_no_markup_to_the_reports()
    {
        using var game = Clash();
        Accept(game, AB, Write(game, "g.modgroups", "[a <b>bold</b> *name*]", "@ModA.esm", "#ModB.esm"));
        Assert.Contains("- group \"a \\<b\\>bold\\</b\\> \\*name\\*\" (g.modgroups line 1) hides 1 lost change in 1 record.", Page(game, "report.md"));
        Assert.Contains($"{System.Net.WebUtility.HtmlEncode("group \"a <b>bold</b> *name*\" (g.modgroups line 1) hides 1 lost change")} in 1 record.</li>", Page(game, "report.html"));
    }

    [Fact]
    public void Two_group_files_of_the_same_name_do_not_share_a_count()
    {
        using var game = Clash();
        game.Sub("one"); game.Sub("two");
        var (_, _, e, json) = Accept(game, AB, Write(game, @"one/g.modgroups", "[G]", "ModA.esm", "ModB.esm"), Write(game, @"two/g.modgroups", "[G]", "Base.esm", "ModB.esm"));
        Assert.Equal([1, 0], json.GetProperty("acceptFiles").GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("hidden").GetInt32()));
        Assert.Contains("hides no lost change", e);
    }

    [Fact]
    public void The_checksum_is_the_one_zip_files_use()
    {
        using var box = new Sandbox();
        var path = Path.Combine(box.Dir, "nine.bin");
        File.WriteAllText(path, "123456789");
        Assert.Equal(0xCBF43926, AcceptedConflicts.Crc32(path));   // the standard check value of CRC-32
    }

    [Fact]
    public void The_log_is_not_written_over_an_accept_file()
    {
        using var game = Clash();
        var file = Write(game, "ok.txt", $"{BaseMisc(game)}:ModA.esm:ModB.esm:Value");
        var before = File.ReadAllText(file);
        File.WriteAllLines(Path.Combine(game.Dir, "Plugins.txt"), AB.Select(a => "*" + a));
        var (code, o, e) = ExeTests.RunSplit("conflict", "--data", game.Data, "--plugins", Path.Combine(game.Dir, "Plugins.txt"), "--out", Path.Combine(game.Dir, "report"), "--accept-file", file, "--log", file);
        Assert.Equal(2, code);
        Assert.Contains("the --accept-file file", o + e);
        Assert.Equal(before, File.ReadAllText(file));
    }
}
