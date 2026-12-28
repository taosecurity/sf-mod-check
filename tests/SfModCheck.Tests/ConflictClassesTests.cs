// conflict's classes (0.41.0, ConflictClasses.cs): one for each record that several plugins hold and one for each copy, in
// conflicts.json and in find --versions --json. Made-up load orders, as in ConflictTests.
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
    /// <summary>"clash: original, clash-loses, clash-wins" for the first record of a type in conflicts.json.</summary>
    internal static string Classes(JsonElement json, string type = "MiscItem") => json.GetProperty("records").EnumerateArray().Where(r => S(r, "recordType") == type)
        .Select(r => $"{S(r, "class")}: {string.Join(", ", r.GetProperty("copies").EnumerateArray().Select(c => S(c, "class")))}").Single();

    /// <summary>The same from find --versions --json.</summary>
    static string FoundClasses(Game game, FormKey record)
    {
        var (_, o, _) = ExeTests.RunSplit("find", record.ToString(), "--versions", "--json", "--data", game.Data, "--plugins", Path.Combine(game.Dir, "Plugins.txt"));
        var v = JsonDocument.Parse(o).RootElement.GetProperty("matches")[0].GetProperty("versions").EnumerateArray().ToList();
        Assert.Single(v.Select(x => S(x, "recordClass")).Distinct());
        return $"{S(v[0], "recordClass")}: {string.Join(", ", v.Select(x => S(x, "class")))}";
    }

    /// <summary>conflicts.json for any made-up Data folder.</summary>
    internal static JsonElement ConflictJson(string dir, string data, params string[] active)
    {
        var (txt, report) = (Path.Combine(dir, "Classes.txt"), Path.Combine(dir, "classes"));
        File.WriteAllLines(txt, active.Select(a => "*" + a));
        var (code, o, e) = ExeTests.RunSplit("conflict", "--data", data, "--plugins", txt, "--out", report, "--no-assets");
        Assert.True(code == 0, o + e);
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(report, "conflicts.json"))).RootElement.Clone();
    }

    static FormKey BaseMisc(Game game) { using var g = new GameData(game.Data); return g.Open("Base.esm").MiscItems.First().FormKey; }

    /// <summary>Sets what the text names: "Value=10 EditorID=B_New", or nothing.</summary>
    static void Set(MiscItem misc, string changes)
    {
        foreach (var c in changes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(c => c.Split('=')))
            if (c[0] == "Value") misc.Value = int.Parse(c[1]);
            else if (c[0] == "Weight") misc.Weight = int.Parse(c[1]);
            else misc.EditorID = c[1];
    }

    // What ModA and ModB, neither of which has the other as a master, change in Base.esm's item.
    [Theory]
    [InlineData("Value=10", "Value=20", "clash: original, clash-loses, clash-wins")]
    [InlineData("Value=10", "", "clash: original, clash-loses, undoes")]   // ModB carries the old value
    [InlineData("Value=10", "Weight=2", "clash: original, clash-loses, undoes")]
    [InlineData("Value=10", "Value=10", "changed: original, kept, kept")]
    [InlineData("", "Value=20", "changed: original, unchanged, kept")]
    [InlineData("", "", "same: original, unchanged, unchanged")]
    [InlineData("EditorID=B_MiscA", "EditorID=B_MiscB", "harmless: original, harmless, harmless")]   // a benign field
    [InlineData("EditorID=B_MiscA Value=10", "", "clash: original, clash-loses, undoes")]
    public void Every_record_and_copy_gets_a_class_and_find_gives_the_same(string a, string b, string expected)
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, open) => Set(Misc(m, open("Base.esm")), a));
        game.Mod("ModB.esm", (m, open) => Set(Misc(m, open("Base.esm")), b));
        var (code, _, json) = game.Conflict(["Base.esm", "ModA.esm", "ModB.esm"]);
        Assert.Equal(0, code);
        Assert.Equal(expected, Classes(json));
        Assert.Equal(expected, FoundClasses(game, BaseMisc(game)));
        // a record is a clash exactly when a lost change counts
        Assert.Equal(Lost(json).Any(), expected.StartsWith("clash"));
        Assert.Equal(1, json.GetProperty("recordClasses").GetProperty(expected.Split(':')[0]).GetInt32());
        Assert.Contains($"| {expected.Split(':')[0]} | 1 | ", Page(game, "report.md"));
        Assert.Contains($"<td>{expected.Split(':')[0]}</td><td class=\"num\">1</td>", Page(game, "report.html"));
    }

    [Fact]
    public void A_mod_with_the_other_as_a_master_replaces_its_change_and_there_is_no_clash()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, open) => { Misc(m, open("Base.esm")).Value = 10; m.Keywords.AddNew("A_Keyword"); });
        game.Mod("ModB.esm", (m, open) =>
        {
            var misc = Misc(m, open("Base.esm"));
            misc.Value = 20;
            misc.Keywords = [open("ModA.esm").Keywords.First().ToLink<IKeywordGetter>()];   // which makes ModA.esm a master
        });
        var (_, _, json) = game.Conflict(["Base.esm", "ModA.esm", "ModB.esm"]);
        Assert.Empty(Lost(json));
        Assert.Equal("changed: original, replaced, kept", Classes(json));
        Assert.Equal("changed: original, replaced, kept", FoundClasses(game, BaseMisc(game)));
    }

    [Fact]
    public void A_lost_change_in_a_record_put_into_a_masters_range_is_a_critical_clash_unless_priorities_are_off()
    {
        using var game = new Game();
        var injected = new FormKey(ModKey.FromFileName("Base.esm"), 0xFFFFF0);
        void Add(string name, int value) => game.Mod(name, (m, open) =>
        {
            open("Base.esm");   // the FormID is in its range, so it is a master
            m.MiscItems.Add(new MiscItem(injected, StarfieldRelease.Starfield) { EditorID = "I_Misc", Value = value });
        });
        Add("ModA.esm", 5);
        Add("ModB.esm", 10);
        Add("ModC.esm", 20);
        string[] active = ["Base.esm", "ModA.esm", "ModB.esm", "ModC.esm"];
        var (_, _, json) = game.Conflict(active);
        Assert.Equal("critical-clash: original, clash-loses, clash-wins", Classes(json));
        Assert.Equal("critical-clash: original, clash-loses, clash-wins", FoundClasses(game, injected));
        Assert.Equal("clash: original, clash-loses, clash-wins", Classes(game.Conflict(active, "--no-priorities").Json));
    }

    [Fact]
    public void A_partial_quests_unused_value_is_harmless_and_what_a_full_copy_takes_away_is_a_clash()
    {
        static void Count(Quest q, int value) => ((ScriptIntProperty)q.VirtualMachineAdapter!.Scripts[0].Properties.Single(p => p.Name == "Count")).Data = value;
        using var game = new PartialQuestGame();
        void Is(string expected, int lost)
        {
            game.Conflict(out _, out var json);
            Assert.Equal(expected, Classes(json, "Quest"));
            Assert.Equal(lost, Lost(json).Count());
            var v = JsonDocument.Parse(game.Ok("find", game.Quest.ToString(), "--versions", "--json")).RootElement.GetProperty("matches")[0].GetProperty("versions").EnumerateArray();
            Assert.Equal(expected, $"{S(v.First(), "recordClass")}: {string.Join(", ", v.Select(x => S(x, "class")))}");
        }
        game.Mod("ModA.esm", false, q => Count(q, 5));
        game.Mod("ModB.esm", true, q => Count(q, 2));   // the game doesn't use it, and ModA's 5 stays
        Is("changed: original, kept, harmless", 0);
        game.Mod("ModC.esm", false, q => Count(q, 7));
        Is("clash: original, clash-loses, harmless, clash-wins", 1);
    }

    [Fact]
    public void Without_priorities_no_difference_is_harmless()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, open) => Misc(m, open("Base.esm")).EditorID = "B_MiscA");
        game.Mod("ModB.esm", (m, open) => Misc(m, open("Base.esm")));
        var (_, _, json) = game.Conflict(["Base.esm", "ModA.esm", "ModB.esm"], "--no-priorities");
        Assert.Equal("clash: original, clash-loses, undoes", Classes(json));
    }

    [Fact]
    public void A_record_that_only_one_plugin_holds_is_the_only_copy()
    {
        using var game = new Game();
        game.Conflict(["Base.esm"]);   // writes Plugins.txt
        Assert.Equal("only-copy: original", FoundClasses(game, BaseMisc(game)));
    }

    [Fact]
    public void A_record_of_two_types_and_a_copy_that_could_not_be_read_are_unclear()
    {
        using var game = new Game();
        var key = BaseMisc(game);
        game.Mod("ModA.esm", (m, open) => Misc(m, open("Base.esm")).Value = 10);
        game.Mod("ModB.esm", (m, open) =>
        {
            open("Base.esm");
            m.Keywords.Add(new Keyword(key, StarfieldRelease.Starfield) { EditorID = "B_NowAKeyword" });
        });
        game.Conflict(["Base.esm", "ModA.esm", "ModB.esm"]);
        Assert.Equal("unclear: original, unclear, unclear", FoundClasses(game, key));

        // one field that nobody changes, and copy 1 has a part that can't be read
        var (record, copies) = ConflictClasses.Rate(new(3, 1, 0, (_, _) => true, (_, _) => false, (_, _, _) => true, (_, _) => false, [false, true, false]), _ => FieldPriority.Normal);
        Assert.Equal((RecordClass.Unclear, "Original, Unclear, Unchanged"), (record, string.Join(", ", copies)));
        // a clash that was seen stays a clash
        (record, _) = ConflictClasses.Rate(new(3, 1, 0, (_, _) => true, (i, _) => i > 0, (_, _, _) => false, (_, _) => false, [false, true, false]), _ => FieldPriority.Normal);
        Assert.Equal(RecordClass.Clash, record);
    }

    // The three ways to unclear that conflict has of its own, read from conflicts.json.
    [Fact]
    public void Conflict_calls_a_copy_that_differs_only_in_the_file_kept_or_unclear()
    {
        using var game = new PatchLinksTests.Game();
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<Spell>("B_Spell"); }, null, ("B_Spell", "MDOB", own => BitConverter.GetBytes(own | 0x801)));
        game.Mod("Late.esm", PluginStyle.Full, b => b.Top<Spell>("B_Spell"));
        Assert.Equal("changed: original, kept", Classes(ConflictJson(game.Dir, game.Data, "Base.esm", "Early.esm"), "Spell"));
        Assert.Equal("unclear: original, unclear, unchanged", Classes(ConflictJson(game.Dir, game.Data, "Base.esm", "Early.esm", "Late.esm"), "Spell"));
    }

    [Fact]
    public void Conflict_lists_a_record_it_could_not_compare_as_unclear()
    {
        using var game = new Game();
        var key = BaseMisc(game);
        game.Mod("ModA.esm", (m, open) => { open("Base.esm"); m.Keywords.Add(new Keyword(key, StarfieldRelease.Starfield) { EditorID = "B_NowAKeyword" }); });
        game.Mod("ModB.esm", (m, open) => { open("Base.esm"); m.Keywords.Add(new Keyword(key, StarfieldRelease.Starfield) { EditorID = "B_NowAKeyword" }); });
        var (_, _, json) = game.Conflict(["Base.esm", "ModA.esm", "ModB.esm"]);
        Assert.Equal(2, json.GetProperty("typeChanges").GetArrayLength());
        Assert.Contains(json.GetProperty("records").EnumerateArray(), r => S(r, "formKey") == key.ToString() && S(r, "class") == "unclear");
    }

    [Fact]
    public void A_difference_that_only_the_file_shows_makes_an_unchanged_copy_kept_or_unclear()
    {
        Assert.Equal(CopyClass.Kept, ConflictClasses.WithStored(CopyClass.Unchanged, last: true, notCompared: false));
        Assert.Equal(CopyClass.Unclear, ConflictClasses.WithStored(CopyClass.Unchanged, last: false, notCompared: false));
        Assert.Equal(CopyClass.Unclear, ConflictClasses.WithStored(CopyClass.Harmless, last: true, notCompared: true));
        Assert.Equal(CopyClass.ClashLoses, ConflictClasses.WithStored(CopyClass.ClashLoses, last: true, notCompared: true));
        Assert.Equal(RecordClass.Changed, ConflictClasses.WithStored(RecordClass.Same, CopyClass.Kept));
        Assert.Equal(RecordClass.Clash, ConflictClasses.WithStored(RecordClass.Clash, CopyClass.Unclear));
    }

    [Fact]
    public void Each_class_has_a_name_of_its_own_and_a_meaning()
    {
        var records = Enum.GetValues<RecordClass>();
        Assert.Equal(records.Length, records.Select(ConflictClasses.Name).Distinct().Count());
        Assert.Equal(records.Length, records.Select(ConflictClasses.Meaning).Distinct().Count());
        var copies = Enum.GetValues<CopyClass>();
        Assert.Equal(copies.Length, copies.Select(ConflictClasses.Name).Distinct().Count());
    }

    /// <summary>patch, triage and clean call the same analyzer without the classes: what they get is what it gave before
    /// (0.40.0), and asking for the classes changes nothing else for conflict either.</summary>
    [Theory]
    [InlineData(null)]          // patch
    [InlineData("ModB.esm")]    // triage and clean ask about their own plugins only
    public void The_classes_change_nothing_else_that_the_analysis_finds(string? only)
    {
        using var game = new Game(cellGrid: true);
        game.Mod("ModA.esm", (m, open) => { Misc(m, open("Base.esm")).Value = 10; m.FormLists.GetOrAddAsOverride(open("Base.esm").FormLists.First()).Items.RemoveAt(0); });
        game.Mod("ModB.esm", (m, open) => { Misc(m, open("Base.esm")).Weight = 2; m.FormLists.GetOrAddAsOverride(open("Base.esm").FormLists.First()); });
        game.Mod("ModC.esm", (m, open) => Misc(m, open("Base.esm")).EditorID = "B_MiscC");
        game.Conflict(["Base.esm", "ModA.esm", "ModB.esm", "ModC.esm"]);
        var lo = LoadOrderSetup.Build(game.Data, Path.Combine(game.Dir, "Plugins.txt"));
        try
        {
            string All(ClassRules? classes, out int records)
            {
                var a = Analyzer.Run(lo.Plugins, only is null ? null : new HashSet<string> { only }, classes: classes);
                records = a.Records.Count;
                return JsonSerializer.Serialize(new
                {
                    a.RecordsOverriddenByMods, a.Lost, a.Itms, a.Unused, a.UnreadableFields, a.Errors, a.RuleNotApplied, a.NotCompared, a.Changes,
                    a.ChangesNotListed, a.TranslationChanges, a.TypeChanges, NoMove = a.NoMoveAdvice.Select(x => $"{x.Key} {x.Value}"),
                    Cost = a.ReorderCost.Select(x => $"{x.Key} {string.Join("; ", x.Value)}"), a.PrioritiesOn, a.Benign, Critical = a.CriticalFields.Count,
                }, new JsonSerializerOptions { IncludeFields = true });
            }
            var before = All(null, out var none);
            var after = All(new(FieldPriorityTable.Load()), out var some);
            Assert.Equal(before, after);
            Assert.Contains("ModB.esm", before);
            Assert.Equal((0, 2), (none, some));
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }
}
