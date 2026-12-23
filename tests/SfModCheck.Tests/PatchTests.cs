// sf-mod-check patch (0.9.0) on made-up load orders: each test builds a tiny game in a sandbox, runs the built program
// and reads the patch it writes. No game files are needed.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class PatchTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Base.esm (full) with two misc items, a quest with one dialogue topic, and an interior cell with a
    /// placed object.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data;
        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
            var misc = b.MiscItems.AddNew("B_Misc");
            misc.Value = 5;
            misc.Weight = 1;
            var misc2 = b.MiscItems.AddNew("B_Misc2");
            misc2.Value = 7;
            misc2.Weight = 3;
            var quest = b.Quests.AddNew("B_Quest");

            quest.DialogTopics.Add(new DialogTopic(b) { EditorID = "B_Topic", Quest = quest.ToLink<IQuestGetter>(), Priority = 50 });
            var cell = new Cell(b) { EditorID = "B_Cell" };
            cell.Temporary.Add(new PlacedObject(b) { Base = misc.ToLink<IPlaceableObjectGetter>() });
            b.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
            misc.Keywords = [b.Keywords.AddNew("B_K0").ToLink<IKeywordGetter>()];
            b.Keywords.AddNew("B_K1");   // spare keywords two mods can both add (merged-list report text)
            b.Keywords.AddNew("B_K2");
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        public void Mod(string name, Action<StarfieldMod, IStarfieldModGetter> build, string author = "test")
        {
            var mod = Plugin.New(name, PluginStyle.Light, author, "made-up mod");
            using var g = new GameData(Data);
            build(mod, g.Open("Base.esm"));
            PluginWriter.Write(mod, Data, g, NoGap);
        }

        public string Txt(params string[] active)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, active.Select(a => "*" + a));
            return txt;
        }

        public string Out => Path.Combine(Dir, "patch");

        public (int Code, string Stdout, string Stderr) Patch(string[] active, params string[] extra) =>
            ExeTests.RunSplit(new[] { "patch", "--data", Data, "--plugins", Txt(active), "--out", Out, "--quiet" }.Concat(extra).ToArray());

        readonly List<GameData> opened = new();

        /// <summary>Opens the written patch (from the patch folder) with its masters' flags known; closed with the game.</summary>
        public IStarfieldModGetter Open(string file)
        {
            var g = new GameData(Data, [Path.GetDirectoryName(file)!]);
            opened.Add(g);
            return g.Open(Path.GetFileName(file));
        }

        public override void Dispose()
        {
            foreach (var g in opened) g.Dispose();
            base.Dispose();
        }
    }

    static MiscItem Misc(StarfieldMod mod, IStarfieldModGetter b, string edid = "B_Misc") =>
        mod.MiscItems.GetOrAddAsOverride(b.MiscItems.First(m => m.EditorID == edid));

    [Fact]
    public void Forwardable_changes_from_two_mods_end_up_in_one_patch()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModA.esm", "ModB.esm" });
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: OK, patch ", ExeTests.ResultLine(stdout));
        Assert.Contains("1 records, 1 fields forwarded", ExeTests.ResultLine(stdout));
        var patch = game.Open(Path.Combine(game.Out, "ConflictPatch.esm"));
        var misc = Assert.Single(patch.MiscItems);
        Assert.Equal((10, 2f), (misc.Value, misc.Weight));
        Assert.Equal(new[] { "Base.esm", "ModA.esm", "ModB.esm" }, patch.ModHeader.MasterReferences.Select(r => r.Master.FileName.String));
        Assert.True(patch.ModHeader.Flags.HasFlag(StarfieldModHeader.HeaderFlag.Light));
        Assert.Equal(1, patch.EnumerateMajorRecords().Count());
        // the load order with the patch at the end, ready for a conflict run
        var withPatch = File.ReadAllLines(Path.Combine(game.Out, "Plugins-with-patch.txt"));
        Assert.Equal("*ConflictPatch.esm", withPatch[^1]);
        Assert.Contains("Value from ModA.esm", File.ReadAllText(Path.Combine(game.Out, "patch-report.md")));
    }

    [Fact]
    public void Two_mods_that_add_to_one_list_both_keep_their_entries()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Keywords!.Add(m.Keywords.AddNew("A_K").ToLink<IKeywordGetter>()));
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Keywords!.Add(m.Keywords.AddNew("B_K").ToLink<IKeywordGetter>()));
        game.Mod("ModC.esm", (m, b) => Misc(m, b).Value = 99);   // wins the record, didn't touch the keywords
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModA.esm", "ModB.esm", "ModC.esm" });
        Assert.True(code == 0, stdout + stderr);
        var misc = Assert.Single(game.Open(Path.Combine(game.Out, "ConflictPatch.esm")).MiscItems);
        Assert.Equal(99, misc.Value);
        var kws = misc.Keywords!.Select(k => k.FormKey.ModKey.FileName.String).ToList();
        Assert.Equal(new[] { "Base.esm", "ModA.esm", "ModB.esm" }, kws.Order());
        Assert.DoesNotContain("kept neither", File.ReadAllText(Path.Combine(game.Out, "patch-report.md")));
    }

    static IFormLinkGetter<IKeywordGetter> BaseKeyword(IStarfieldModGetter b, string edid) =>
        b.Keywords.First(k => k.EditorID == edid).ToLink<IKeywordGetter>();

    [Fact]
    public void A_merged_list_line_says_what_the_merge_really_added()
    {
        using var game = new Game();
        // ModA adds B_K1, which the winner ModD's list already has: the merge adds nothing for ModA.
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Keywords!.Add(BaseKeyword(b, "B_K1")));
        // ModC adds a keyword of its own: the merge adds that one entry.
        game.Mod("ModC.esm", (m, b) => Misc(m, b).Keywords!.Add(m.Keywords.AddNew("C_K").ToLink<IKeywordGetter>()));
        game.Mod("ModD.esm", (m, b) => { var x = Misc(m, b); x.Keywords!.Add(BaseKeyword(b, "B_K1")); x.Keywords!.Add(BaseKeyword(b, "B_K2")); });
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModA.esm", "ModC.esm", "ModD.esm" });
        Assert.True(code == 0, stdout + stderr);
        var misc = Assert.Single(game.Open(Path.Combine(game.Out, "ConflictPatch.esm")).MiscItems);
        Assert.Equal(4, misc.Keywords!.Count);
        var report = File.ReadAllLines(Path.Combine(game.Out, "patch-report.md"));
        var a = report.Where(l => l.Contains("ModA.esm") && l.Contains("eyword")).ToList();
        var c = report.Where(l => l.Contains("ModC.esm") && l.Contains("eyword")).ToList();
        Assert.True(a.Any(l => l.Contains("nothing new over ModD.esm's list")), string.Join("\n", report));
        Assert.DoesNotContain(a, l => l.Contains("adds"));
        Assert.True(c.Any(l => l.Contains("adds 1 entry") && l.Contains("C\\_K")), string.Join("\n", report));
    }

    // Relay step 8 /code-review (2026-11-20): the Choices heading counts merged lists and says how to take one
    // plugin's whole list instead, and that --pick really does it.
    [Fact]
    public void Merged_lists_are_counted_in_the_Choices_heading_and_a_pick_takes_one_whole_list()
    {
        using var game = new Game();
        game.Mod("ModC.esm", (m, b) => Misc(m, b).Keywords!.Add(m.Keywords.AddNew("C_K").ToLink<IKeywordGetter>()));
        game.Mod("ModD.esm", (m, b) => Misc(m, b).Keywords!.Add(BaseKeyword(b, "B_K1")));
        var order = new[] { "Base.esm", "ModC.esm", "ModD.esm" };
        var (code, stdout, stderr) = game.Patch(order);
        Assert.True(code == 0, stdout + stderr);
        using (var g = new GameData(game.Data, [game.Out]))   // closed again before the second run rewrites the patch
            Assert.Equal(3, Assert.Single(g.Open("ConflictPatch.esm").MiscItems).Keywords!.Count);
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        Assert.Contains("0 kept the winner's value, 1 lists merged entry by entry)", report);
        Assert.Contains("to use one plugin's whole list instead, add `--pick <FormKey>:<Field>=<plugin>`", report);

        (code, stdout, stderr) = game.Patch(order, "--pick", "000800:Base.esm:Keywords=ModC.esm");
        Assert.True(code == 0, stdout + stderr);
        var kw = Assert.Single(game.Open(Path.Combine(game.Out, "ConflictPatch.esm")).MiscItems).Keywords!;
        Assert.Equal(2, kw.Count);   // B_K0 and C_K: ModC's whole list, not the merge
        report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        Assert.DoesNotContain("lists merged entry by entry", report);
    }

    [Fact]
    public void Plugin_text_in_the_report_cannot_make_links_images_or_html()
    {
        // /security-review 0.9.0: a downloaded mod's EditorID like ![x](url) must not become an image or link when
        // patch-report.md is opened in a Markdown viewer; same escaping as conflict's report.md.
        using var game = new Game();
        const string evil = "![x](https://e.example/p.png)<b>[y](https://e.example/)";
        game.Mod("ModC.esm", (m, b) => Misc(m, b).Keywords!.Add(m.Keywords.AddNew(evil).ToLink<IKeywordGetter>()));
        game.Mod("ModD.esm", (m, b) => Misc(m, b).Keywords!.Add(BaseKeyword(b, "B_K1")));
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModC.esm", "ModD.esm" });
        Assert.True(code == 0, stdout + stderr);
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        Assert.Contains("!\\[x\\](https://e.example/p.png)\\<b\\>\\[y\\](https://e.example/)", report);
        Assert.DoesNotContain("[x](", report);
        Assert.DoesNotContain("<b>", report);
    }

    [Fact]
    public void After_the_patch_conflict_finds_no_lost_change()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        Assert.Equal(0, game.Patch(new[] { "Base.esm", "ModA.esm", "ModB.esm" }).Code);
        var report = Path.Combine(game.Dir, "report");
        var (code, stdout, _) = ExeTests.RunSplit("conflict", "--data", game.Data, "--plugins", Path.Combine(game.Out, "Plugins-with-patch.txt"),
            "--extra-data", game.Out, "--out", report, "--quiet");
        Assert.Equal(0, code);
        Assert.StartsWith("RESULT: OK, 0 lost-change entries", ExeTests.ResultLine(stdout));
        // and the patch passes check
        var (checkCode, checkOut, checkErr) = ExeTests.RunSplit("check", Path.Combine(game.Out, "ConflictPatch.esm"), "--data", game.Data, "--quiet", "--no-assets");
        Assert.True(checkCode == 0, checkOut + checkErr);
    }

    [Fact]
    public void A_choice_keeps_the_winner_unless_picked()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Value = 20);
        var active = new[] { "Base.esm", "ModA.esm", "ModB.esm" };
        var (code, stdout, _) = game.Patch(active);
        Assert.Equal(0, code);
        Assert.StartsWith("RESULT: OK, nothing to patch", ExeTests.ResultLine(stdout));
        Assert.False(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")));
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        var fk = "000800:Base.esm";
        Assert.Contains($"--pick {fk}:Value=ModA.esm", report);

        (code, stdout, _) = game.Patch(active, "--pick", $"{fk}:Value=ModA.esm");
        Assert.Equal(0, code);
        Assert.Contains("1 picks used", ExeTests.ResultLine(stdout));
        var patch = game.Open(Path.Combine(game.Out, "ConflictPatch.esm"));
        Assert.Equal(10, Assert.Single(patch.MiscItems).Value);
    }

    // 0.36.0, code review round 7: ModC's copy, which the game uses, is one Mutagen can't read. The pick built the item
    // from ModB's copy, so the patch undid everything ModC changed on it.
    [Fact]
    public void A_pick_on_a_record_with_a_copy_mutagen_cant_read_is_not_used()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Value = 20);
        game.Mod("ModC.esm", (m, b) => Misc(m, b).Weight = 7);
        PatchCellsTests.MakeUnreadable(Path.Combine(game.Data, "ModC.esm"), "MISC");
        var (code, stdout, stderr) = game.Patch(["Base.esm", "ModA.esm", "ModB.esm", "ModC.esm"], "--pick", "000800:Base.esm:Value=ModA.esm");
        Assert.True(code == 2, stdout + stderr);   // 0.36.1: ModC is not fully compared
        Assert.False(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")), stdout + stderr);
        Assert.Contains("Mutagen can't read ModC.esm's copy", stdout + stderr);
    }

    // 0.36.1: a pick of the whole record got the general text ("no planned change of the patch ...") in
    // place of the reason. With a copy that can be read, the pick is used.
    [Theory]
    [InlineData("")]
    [InlineData(":Value")]
    public void A_pick_that_an_unreadable_copy_stops_says_so(string field)
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Value = 20);
        var pick = $"000800:Base.esm{field}=ModA.esm";
        var (code, stdout, stderr) = game.Patch(["Base.esm", "ModA.esm", "ModB.esm"], "--pick", pick);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("1 picks used", ExeTests.ResultLine(stdout));
        game.Mod("ModC.esm", (m, b) => Misc(m, b).Weight = 7);
        PatchCellsTests.MakeUnreadable(Path.Combine(game.Data, "ModC.esm"), "MISC");
        (_, _, stderr) = game.Patch(["Base.esm", "ModA.esm", "ModB.esm", "ModC.esm"], "--pick", pick);
        Assert.Contains($"WARNING: --pick {pick} was not used: Mutagen can't read ModC.esm's copy of it, so a patch could undo that copy", stderr);
        Assert.False(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")));
    }

    // 0.36.1: the last copy of the item is cut short in one field (XALG), so the record can't be built.
    // The "Not built" row gave Mutagen's error alone, which names neither the plugin nor the field.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_record_with_an_unreadable_field_names_the_plugin_and_the_field(bool unreadable)
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        if (unreadable) CutXalg(Path.Combine(game.Data, "ModB.esm"));
        var (code, stdout, stderr) = game.Patch(["Base.esm", "ModA.esm", "ModB.esm"]);
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        if (unreadable) Assert.Contains("it could not be built (Mutagen can't read XALG in ModB.esm's copy of it: ", report);
        else Assert.DoesNotContain("Mutagen can't read", report);
        Assert.Equal(!unreadable, File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")));
        Assert.True(code == (unreadable ? 2 : 0), stdout + stderr);
    }

    /// <summary>Gives the plugin's misc item an XALG field one byte long, which Mutagen lists but can't read.</summary>
    static void CutXalg(string path)
    {
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, stored) => rec.Sig != "MISC" ? null
            : new PluginEdit.RecordChange(rec.FormId, body => PluginEdit.PackFields(Subrecords.Parse(body, out _).Where(f => f.Type != "XALG").Append(("XALG", new byte[] { 1 }))))));
    }

    // 0.36.0, code review round 9: ModM's full copy sits between the master and the two mods, and one of its fields
    // (XALG, a byte long here) can't be read. No partial form is involved, and nothing is taken from ModM, so the item is
    // built as 0.35.1 built it.
    [Fact]
    public void An_unreadable_field_in_a_full_copy_in_the_middle_does_not_stop_the_record()
    {
        using var game = new Game();
        game.Mod("ModM.esm", (m, b) => Misc(m, b).Weight = 1.5f);
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        var path = Path.Combine(game.Data, "ModM.esm");
        CutXalg(path);
        Assert.ThrowsAny<Exception>(() => Assert.Single(game.Open(path).MiscItems).XALG);

        Compared(game, game.Patch(["Base.esm", "ModM.esm"]));   // nobody else changes the item: no conflict can be missing
        var (code, stdout, stderr) = game.Patch(["Base.esm", "ModM.esm", "ModA.esm", "ModB.esm"]);
        Assert.True(code == 2, stdout + stderr);   // 0.36.1: what ModM did to that field, and may have lost, can't be seen
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        Assert.Contains("- ModM.esm: MiscItem.XALG could not be read or compared in 1 record (000800:Base.esm)", report);
        Assert.True(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")), report);
        var misc = Assert.Single(game.Open(Path.Combine(game.Out, "ConflictPatch.esm")).MiscItems);
        Assert.Equal((10, 2f), (misc.Value, misc.Weight));
    }

    /// <summary>0.36.1: the run missed something, and the RESULT line, the report and the exit code say so.</summary>
    static void NotFullyCompared(Game game, (int Code, string Stdout, string Stderr) run, string plugin, string why)
    {
        Assert.StartsWith("RESULT: OK, ", ExeTests.ResultLine(run.Stdout));
        Assert.Contains(", 1 plugin not fully compared", ExeTests.ResultLine(run.Stdout));
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        Assert.Contains("## Not fully compared (1 plugin)", report);
        Assert.Contains($"- {plugin}: {why}", report);
        Assert.Equal(2, run.Code);
    }

    static void Compared(Game game, (int Code, string Stdout, string Stderr) run)
    {
        Assert.True(run.Code == 0, run.Stdout + run.Stderr);
        Assert.StartsWith("RESULT: OK, ", ExeTests.ResultLine(run.Stdout));
        Assert.DoesNotContain("ully compared", run.Stdout + File.ReadAllText(Path.Combine(game.Out, "patch-report.md")));
    }

    // 0.36.1: an ordinary conflict on an item whose copy in ModC can't be read was left out, and with --quiet
    // nothing said so. A run that this copy can't touch still ends with exit code 0.
    [Fact]
    public void A_conflict_left_out_because_of_an_unreadable_copy_is_named()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("ModC.esm", (m, b) => Misc(m, b).Value = 7);
        game.Mod("ModD.esm", (m, b) => Misc(m, b, "B_Misc2").Value = 70);
        game.Mod("ModE.esm", (m, b) => Misc(m, b, "B_Misc2").Weight = 30);
        PatchCellsTests.MakeUnreadable(Path.Combine(game.Data, "ModC.esm"), "MISC");
        string[] all = ["Base.esm", "ModA.esm", "ModB.esm", "ModC.esm", "ModD.esm", "ModE.esm"];
        NotFullyCompared(game, game.Patch(all, "--only", "ModA.esm"), "ModC.esm", "1 other misc item record was not compared");
        NotFullyCompared(game, game.Patch(all, "--only", "ModC.esm"), "ModC.esm", "1 record that another plugin changes too was not compared");
        Compared(game, game.Patch(all, "--only", "ModD.esm"));
        Compared(game, game.Patch(["Base.esm", "ModC.esm", "ModD.esm", "ModE.esm"]));   // nobody else changes that item
        NotFullyCompared(game, game.Patch(all), "ModC.esm", "1 other misc item record was not compared");
        var misc = Assert.Single(game.Open(Path.Combine(game.Out, "ConflictPatch.esm")).MiscItems);   // the rest is patched
        Assert.Equal(("B_Misc2", 70, 30f), (misc.EditorID, misc.Value, misc.Weight));
    }

    [Fact]
    public void An_unreadable_record_of_a_mods_own_does_not_count()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("ModOwn.esm", (m, b) => m.MiscItems.AddNew("Own_Misc").Value = 3);
        PatchCellsTests.MakeUnreadable(Path.Combine(game.Data, "ModOwn.esm"), "MISC");
        Compared(game, game.Patch(["Base.esm", "ModA.esm", "ModB.esm", "ModOwn.esm"]));
    }

    [Fact]
    public void A_plugin_that_cant_be_opened_is_named_and_the_rest_is_patched()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        File.WriteAllBytes(Path.Combine(game.Data, "ModC.esm"), [1, 2, 3]);
        using (var g = new GameData(game.Data))
        {
            var needsA = Plugin.New("ModNeedsA.esm", PluginStyle.Light, "test", "made-up mod");
            Misc(needsA, g.Open("Base.esm")).Keywords!.Add(new FormKey(g.Open("ModA.esm").ModKey, 0x800).ToLink<IKeywordGetter>());
            PluginWriter.Write(needsA, game.Data, g, NoGap);
        }
        NotFullyCompared(game, game.Patch(["Base.esm", "ModB.esm", "ModNeedsA.esm"]), "ModNeedsA.esm", "master ModA.esm is missing or inactive");
        // a line for a plugin that isn't there: the game loads nothing for it either
        Compared(game, game.Patch(["Base.esm", "ModA.esm", "ModB.esm", "ModGone.esm"]));
        NotFullyCompared(game, game.Patch(["Base.esm", "ModA.esm", "ModB.esm", "ModC.esm"]), "ModC.esm", "cannot be read");
        var misc = Assert.Single(game.Open(Path.Combine(game.Out, "ConflictPatch.esm")).MiscItems);
        Assert.Equal((10, 2f), (misc.Value, misc.Weight));
    }

    [Fact]
    public void Two_losers_on_one_field_use_the_later_one_and_the_pick_line_works()
    {
        // /code-review 0.9.0: the report printed a --pick for this case that was never applied
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Value = 20);
        game.Mod("ModC.esm", (m, b) => Misc(m, b).Weight = 2);   // the winner leaves Value alone
        var active = new[] { "Base.esm", "ModA.esm", "ModB.esm", "ModC.esm" };
        var (code, stdout, stderr) = game.Patch(active);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("0 picks used", ExeTests.ResultLine(stdout));
        Assert.Contains("0 choices kept the winner's value", ExeTests.ResultLine(stdout));
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        Assert.Contains("Value from ModB.esm", report);   // (the patch file stays closed: the second run rewrites it)
        Assert.Contains("0 kept the winner's value, 1 used the later of two losing plugins' values", report);
        var fk = "000800:Base.esm";
        Assert.Contains($"--pick {fk}:Value=ModA.esm", report);

        (code, stdout, stderr) = game.Patch(active, "--pick", $"{fk}:Value=ModA.esm");
        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain("was not used", stderr);
        Assert.Contains("1 records, 0 fields forwarded, 1 picks used", ExeTests.ResultLine(stdout));
        var misc = Assert.Single(game.Open(Path.Combine(game.Out, "ConflictPatch.esm")).MiscItems);
        Assert.Equal(10, misc.Value);
        Assert.Equal(2f, misc.Weight);   // the winner's own Weight, nothing else changed
    }

    [Fact]
    public void Two_losers_with_one_value_count_as_one_forwarded_field()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("ModC.esm", (m, b) => Misc(m, b).Value = 99);
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModA.esm", "ModB.esm", "ModC.esm" });
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("1 records, 1 fields forwarded", ExeTests.ResultLine(stdout));
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        Assert.Single(report.Split('\n'), l => l.Contains("Weight from "));
    }

    [Fact]
    public void A_pick_of_the_last_of_three_is_credited_to_it()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Value = 20);
        game.Mod("ModC.esm", (m, b) => Misc(m, b).Value = 30);
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModA.esm", "ModB.esm", "ModC.esm" }, "--pick", "000800:Base.esm:Value=modb.esm");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(20, Assert.Single(game.Open(Path.Combine(game.Out, "ConflictPatch.esm")).MiscItems).Value);
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        Assert.Contains("## Choices (1; 0 kept the winner's value)", report);
        Assert.DoesNotContain("--pick 000800:Base.esm:Value=ModA.esm", report);
    }

    [Fact]
    public void Nothing_to_patch_also_removes_the_old_load_order_with_the_patch()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModA.esm", "ModB.esm" });
        Assert.True(code == 0, stdout + stderr);
        Assert.True(File.Exists(Path.Combine(game.Out, "Plugins-with-patch.txt")));
        (code, stdout, _) = game.Patch(new[] { "Base.esm", "ModA.esm" });
        Assert.Equal(0, code);
        Assert.StartsWith("RESULT: OK, nothing to patch", ExeTests.ResultLine(stdout));
        Assert.False(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")));
        Assert.False(File.Exists(Path.Combine(game.Out, "Plugins-with-patch.txt")));
    }

    [Fact]
    public void Only_limits_the_patch_to_the_named_mods()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("ModC.esm", (m, b) => Misc(m, b, "B_Misc2").Value = 70);
        game.Mod("ModD.esm", (m, b) => Misc(m, b, "B_Misc2").Weight = 30);
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModA.esm", "ModB.esm", "ModC.esm", "ModD.esm" }, "--only", "ModD.esm");
        Assert.True(code == 0, stdout + stderr);
        var patch = game.Open(Path.Combine(game.Out, "ConflictPatch.esm"));
        var misc = Assert.Single(patch.MiscItems);
        Assert.Equal("B_Misc2", misc.EditorID);
        Assert.Equal((70, 30f), (misc.Value, misc.Weight));
        Assert.DoesNotContain(patch.ModHeader.MasterReferences, r => r.Master.FileName == "ModA.esm");
    }

    // 0.10.0 item 4: two "official" plugins (official by name, as sfta02 and sfta06 are), neither a master of the other,
    // each changing one field of B_Misc, so sfta06 (loading later, a full copy) drops sfta02's change.
    static void TwoOfficialEdits(Game game)
    {
        game.Mod("sfta02.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("sfta06.esm", (m, b) => Misc(m, b).Weight = 2);
    }

    [Fact]
    public void Official_vs_official_losses_are_left_alone_by_default()
    {
        using var game = new Game();
        TwoOfficialEdits(game);
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm" });
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: OK, nothing to patch", ExeTests.ResultLine(stdout));
        Assert.False(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")));
        Assert.DoesNotContain("--include-official", File.ReadAllText(Path.Combine(game.Out, "patch-report.md")));
    }

    [Fact]
    public void Include_official_restores_a_change_one_official_plugin_loses_to_another()
    {
        using var game = new Game();
        TwoOfficialEdits(game);
        game.Mod("ModA.esm", (m, b) => Misc(m, b, "B_Misc2").Value = 70);
        game.Mod("ModB.esm", (m, b) => Misc(m, b, "B_Misc2").Weight = 30);
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModA.esm", "ModB.esm" }, "--include-official");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("2 records, 2 fields forwarded", ExeTests.ResultLine(stdout));
        var patch = game.Open(Path.Combine(game.Out, "ConflictPatch.esm"));
        var byId = patch.MiscItems.ToDictionary(m => m.EditorID!);
        Assert.Equal((10, 2f), (byId["B_Misc"].Value, byId["B_Misc"].Weight));     // sfta02's Value back under sfta06's Weight
        Assert.Equal((70, 30f), (byId["B_Misc2"].Value, byId["B_Misc2"].Weight));  // the mods' conflict, as without the option
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        Assert.Contains("Value from sfta02.esm", report);
        Assert.Contains("Made with --include-official", report);
        // the patch reads back and checks clean, and conflict (which ignores official-vs-official) finds nothing left
        var (checkCode, checkOut, checkErr) = ExeTests.RunSplit("check", Path.Combine(game.Out, "ConflictPatch.esm"), "--data", game.Data, "--quiet", "--no-assets");
        Assert.True(checkCode == 0, checkOut + checkErr);
        var (cCode, cOut, _) = ExeTests.RunSplit("conflict", "--data", game.Data, "--plugins", Path.Combine(game.Out, "Plugins-with-patch.txt"),
            "--extra-data", game.Out, "--out", Path.Combine(game.Dir, "report"), "--quiet");
        Assert.Equal(0, cCode);
        Assert.StartsWith("RESULT: OK, 0 lost-change entries", ExeTests.ResultLine(cOut));
    }

    [Fact]
    public void Include_official_with_only_is_refused()
    {
        using var game = new Game();
        TwoOfficialEdits(game);
        game.Mod("ModA.esm", (m, b) => Misc(m, b, "B_Misc2").Value = 70);
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModA.esm" }, "--include-official", "--only", "ModA.esm");
        Assert.Equal(2, code);
        Assert.Contains("--include-official can't be used with --only", stderr);
        Assert.StartsWith("RESULT: CANNOT BUILD", ExeTests.ResultLine(stdout));
    }

    [Fact]
    public void A_patched_quest_carries_no_dialogue()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) =>
        {
            var kw = m.Keywords.AddNew("A_Keyword");
            var q = m.Quests.GetOrAddAsOverride(b.Quests.First());
            q.Keywords = [kw.ToLink<IKeywordGetter>()];
        });
        game.Mod("ModB.esm", (m, b) =>
        {
            var q = m.Quests.GetOrAddAsOverride(b.Quests.First());
            q.Name = "Renamed";
        });
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModA.esm", "ModB.esm" });
        Assert.True(code == 0, stdout + stderr);
        var patch = game.Open(Path.Combine(game.Out, "ConflictPatch.esm"));
        var quest = Assert.Single(patch.Quests);
        Assert.Equal("A_Keyword", Assert.Single(quest.Keywords!).FormKey.ModKey.FileName == "ModA.esm" ? "A_Keyword" : "?");
        Assert.Equal("Renamed", quest.Name?.String);
        Assert.Empty(quest.DialogTopics);
    }

    // Found by the 0.9.0 clean-folder test (2026-11-20): a quest's Unknown sits in the header of its dialogue group,
    // which the patch never writes, so the read-back must not compare it (a winner with dialogue made exit 1).
    [Fact]
    public void A_patched_quest_whose_winner_has_dialogue_reads_back_clean()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) =>
        {
            var q = m.Quests.GetOrAddAsOverride(b.Quests.First());
            q.Keywords = [m.Keywords.AddNew("A_Keyword").ToLink<IKeywordGetter>()];
        });
        game.Mod("ModB.esm", (m, b) =>
        {
            var q = m.Quests.GetOrAddAsOverride(b.Quests.First());
            q.Name = "Renamed";
            q.DialogTopics.Clear();
            q.DialogTopics.Add(new DialogTopic(m) { EditorID = "B2_Topic", Quest = q.ToLink<IQuestGetter>(), Priority = 40 });
        });
        // Mutagen 0.54.4 writes 0 there whatever Unknown holds, so set the quest-children group header's last 4 bytes
        // (GRUP, size, label, type 10, stamp, unknown) the way the game's own plugins hold them.
        var modB = Path.Combine(game.Data, "ModB.esm");
        var bytes = File.ReadAllBytes(modB);
        int at = -1;
        for (int i = 0; i + 24 <= bytes.Length; i++)
            if (bytes[i] == 'G' && bytes[i + 1] == 'R' && bytes[i + 2] == 'U' && bytes[i + 3] == 'P' && BitConverter.ToInt32(bytes, i + 12) == 10) { at = i; break; }
        Assert.True(at >= 0, "no quest-children group in ModB.esm");
        BitConverter.GetBytes(9).CopyTo(bytes, at + 20);
        File.WriteAllBytes(modB, bytes);
        using (var g = new GameData(game.Data))
        {
            var bq = g.Open("ModB.esm").Quests.First();
            Assert.Equal((1, 9), (bq.DialogTopics.Count, bq.Unknown));   // the source really holds it
        }
        var (code, stdout, stderr) = game.Patch(new[] { "Base.esm", "ModA.esm", "ModB.esm" });
        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain("reads back differently", stdout);
        var quest = Assert.Single(game.Open(Path.Combine(game.Out, "ConflictPatch.esm")).Quests);
        Assert.Equal("Renamed", quest.Name?.String);
        Assert.Empty(quest.DialogTopics);
    }

    [Fact]
    public void An_older_copy_of_the_patch_in_the_load_order_is_left_out()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        // an old patch (its header's author is the patch's) that sets something else, installed at the end
        game.Mod("ConflictPatch.esm", (m, b) => Misc(m, b).Weight = 99, PatchCommand.PatchAuthor);
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", game.Data, "--plugins", game.Txt("Base.esm", "ModA.esm", "ModB.esm", "ConflictPatch.esm"), "--out", game.Out);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("already has ConflictPatch.esm", stderr);
        var patch = game.Open(Path.Combine(game.Out, "ConflictPatch.esm"));
        Assert.Equal((10, 2f), (Assert.Single(patch.MiscItems).Value, patch.MiscItems.First().Weight));
        Assert.DoesNotContain(patch.ModHeader.MasterReferences, r => r.Master.FileName == "ConflictPatch.esm");
    }

    // 0.30.0 (Round 4 A2): v0.29.0 dropped any listed plugin named like --name from the analysis and wrote the patch
    // under its name. Now a plugin of that name that isn't an sf-mod-check patch refuses --name.
    [Fact]
    public void A_name_shared_with_another_mod_in_the_load_order_is_refused()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("MyMod.esm", (m, b) => Misc(m, b).Weight = 99);   // someone else's mod, made by "test"
        var before = File.ReadAllBytes(Path.Combine(game.Data, "MyMod.esm"));
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", game.Data, "--plugins", game.Txt("Base.esm", "ModA.esm", "ModB.esm", "MyMod.esm"),
            "--out", game.Out, "--name", "MyMod.esm");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: CANNOT BUILD (--name MyMod.esm is another mod in the load order)", ExeTests.ResultLine(stdout));
        Assert.Contains("not a patch made by sf-mod-check", stderr);
        Assert.False(File.Exists(Path.Combine(game.Out, "MyMod.esm")));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(game.Data, "MyMod.esm")));
    }

    // code review 0.30.0: with no --name, another mod called ConflictPatch.esm is refused too, and the message neither
    // claims the user typed --name nor suggests the name it just refused
    [Fact]
    public void The_default_name_shared_with_another_mod_is_refused_with_a_different_suggestion()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("ConflictPatch.esm", (m, b) => Misc(m, b).Weight = 99);   // someone else's mod of that name
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", game.Data, "--plugins", game.Txt("Base.esm", "ModA.esm", "ModB.esm", "ConflictPatch.esm"),
            "--out", game.Out);
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("The patch's default name ConflictPatch.esm: your load order already has a plugin of that name", stderr);
        Assert.Contains("for example --name ConflictPatch-MyLoadOrder.esm.", stderr);
        Assert.DoesNotContain("--name ConflictPatch.esm", stderr);
        // code review 0.30.0 round 2: nor does the RESULT line
        Assert.StartsWith("RESULT: CANNOT BUILD (the patch's default name ConflictPatch.esm is another mod in the load order)", ExeTests.ResultLine(stdout));
        Assert.False(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")));
    }

    // 0.31.0 (0.30.0 review leftovers): the suggested name is one the load order doesn't already hold (0.30.0 suggested
    // ConflictPatch-MyLoadOrder.esm although another mod had that name too), and the refusal says what to do when the
    // plugin is the user's own patch saved again in another program
    [Fact]
    public void The_refusal_suggests_a_free_name_and_says_what_to_do_with_a_resaved_patch()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("ConflictPatch.esm", (m, b) => Misc(m, b).Weight = 99);              // someone else's mods of both names
        game.Mod("ConflictPatch-MyLoadOrder.esm", (m, b) => Misc(m, b).Weight = 98);
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", game.Data,
            "--plugins", game.Txt("Base.esm", "ModA.esm", "ModB.esm", "ConflictPatch.esm", "ConflictPatch-MyLoadOrder.esm"), "--out", game.Out);
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("for example --name ConflictPatch-MyLoadOrder2.esm.", stderr);
        Assert.DoesNotContain("--name ConflictPatch-MyLoadOrder.esm", stderr);
        Assert.Contains("If it is your own patch saved again in another program (the Creation Kit can rewrite the author), delete or move that file and run again.", stderr);
        Assert.False(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")));

        // a free name is never one a plugin file in the Data folder holds, listed or not
        Assert.Equal("ConflictPatch-MyLoadOrder2.esm", PatchCommand.FreeName("ConflictPatch.esm", [], [game.Data]));
        Assert.Equal("ConflictPatch.esm", PatchCommand.FreeName("MyMod.esm", ["ModA.esm"], [game.Out]));
    }

    // code review 0.30.0 round 3: a plugin of that name whose header can't be read (another program holds it locked) is
    // not called another mod's: the run stops and says the file can't be read
    [Fact]
    public void A_same_named_plugin_that_cant_be_read_is_reported_as_unreadable_not_as_another_mod()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("MyPatch.esm", (m, b) => Misc(m, b).Weight = 99);
        var txt = game.Txt("Base.esm", "ModA.esm", "ModB.esm", "MyPatch.esm");
        int code; string stdout, stderr;
        using (new FileStream(Path.Combine(game.Data, "MyPatch.esm"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", game.Data, "--plugins", txt, "--out", game.Out, "--name", "MyPatch.esm");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: CANNOT BUILD (the plugin MyPatch.esm in the load order can't be read)", ExeTests.ResultLine(stdout));
        Assert.Contains("can't read its header", stderr);
        Assert.DoesNotContain("not a patch made by sf-mod-check", stderr);
        Assert.False(File.Exists(Path.Combine(game.Out, "MyPatch.esm")));
    }

    // code review 0.30.0 round 4: a same-named file cut short (a broken copy) is reported as damaged, not as another
    // author's mod, and a refused run leaves no output folder behind
    [Fact]
    public void A_same_named_plugin_cut_short_is_called_damaged_and_a_refused_run_makes_no_folder()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("MyPatch.esm", (m, b) => Misc(m, b).Weight = 99, PatchCommand.PatchAuthor);
        var path = Path.Combine(game.Data, "MyPatch.esm");
        File.WriteAllBytes(path, File.ReadAllBytes(path).Take(30).ToArray());   // the header cut off after 30 bytes
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", game.Data, "--plugins", game.Txt("Base.esm", "ModA.esm", "ModB.esm", "MyPatch.esm"),
            "--out", game.Out, "--name", "MyPatch.esm");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: CANNOT BUILD (the plugin MyPatch.esm in the load order can't be read)", ExeTests.ResultLine(stdout));
        Assert.Contains("the file may be damaged", stderr);
        Assert.DoesNotContain("not a patch made by sf-mod-check", stderr);
        Assert.False(Directory.Exists(game.Out), "a refused run made the output folder");
    }

    // code review 0.30.0 round 3: --name in another letter case than the listed plugin's file still finds that file (on
    // Linux File.Exists did not, so the other mod was dropped and its name taken)
    [Fact]
    public void A_name_in_another_letter_case_is_still_refused_for_another_mod()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("MyMod.esm", (m, b) => Misc(m, b).Weight = 99);
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", game.Data, "--plugins", game.Txt("Base.esm", "ModA.esm", "ModB.esm", "MyMod.esm"),
            "--out", game.Out, "--name", "mymod.esm");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: CANNOT BUILD (--name mymod.esm is another mod in the load order)", ExeTests.ResultLine(stdout));
    }

    // code review 0.30.0 round 5: a patch-sources.json left beside the file from an older patch no longer vouches for
    // another author's plugin of that name (before, the mod was left out of the analysis and lost its name)
    [Fact]
    public void A_left_over_patch_sources_file_does_not_make_another_mod_an_older_patch()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        game.Mod("OldPatch.esm", (m, b) => Misc(m, b).Weight = 99);   // author "test": another mod of that name
        var manifest = new PatchSources.Manifest(PatchSources.Schema, "sf-mod-check 0.29.0", "2026-12-01T00:00:00Z",
            new PatchSources.PatchFacts("OldPatch.esm", 1, "00"), new PatchSources.LoadOrderFacts([]), [], []);
        PatchSources.Write(Path.Combine(game.Data, PatchSources.FileName), manifest);
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", game.Data, "--plugins", game.Txt("Base.esm", "ModA.esm", "ModB.esm", "OldPatch.esm"),
            "--out", game.Out, "--name", "OldPatch.esm");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: CANNOT BUILD (--name OldPatch.esm is another mod in the load order)", ExeTests.ResultLine(stdout));
        Assert.False(Directory.Exists(game.Out), "a refused run made the output folder");
    }

    [Fact]
    public void Nothing_to_patch_without_conflicts()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        var (code, stdout, _) = game.Patch(new[] { "Base.esm", "ModA.esm" });
        Assert.Equal(0, code);
        Assert.StartsWith("RESULT: OK, nothing to patch", ExeTests.ResultLine(stdout));
    }

    [Theory]
    [InlineData("Patch-ShatteredSpace.esm")]
    [InlineData("BlueprintShips-Patch.esm")]
    [InlineData("..\\Patch.esm")]
    [InlineData("Patch.txt")]
    public void A_bad_patch_name_is_refused(string name)
    {
        using var game = new Game();
        var (code, stdout, _) = game.Patch(new[] { "Base.esm" }, "--name", name);
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT BUILD", ExeTests.ResultLine(stdout));
    }

    [Fact]
    public void The_patch_is_never_written_into_the_Data_folder()
    {
        using var game = new Game();
        var (code, _, stderr) = ExeTests.RunSplit("patch", "--data", game.Data, "--plugins", game.Txt("Base.esm"), "--out", game.Data, "--quiet");
        Assert.Equal(2, code);
        Assert.Contains("is the Data folder", stderr);
    }

    [Theory]
    [InlineData("064F3C:Starfield.esm=ModA.esm", "064F3C:Starfield.esm", null, "ModA.esm")]
    [InlineData("064F3C:Starfield.esm:Value=ModA.esm", "064F3C:Starfield.esm", "Value", "ModA.esm")]
    [InlineData(" 000800:Base.esm:Keywords = My Mod.esp", "000800:Base.esm", "Keywords", "My Mod.esp")]
    public void Picks_are_read(string text, string fk, string? field, string plugin)
    {
        var p = PatchCommand.ParsePick(text);
        Assert.NotNull(p);
        Assert.Equal((FormKey.Factory(fk), field, plugin), (p!.FormKey, p.Field, p.Plugin));
    }

    [Theory]
    [InlineData("064F3C:Starfield.esm")]
    [InlineData("064F3C:Starfield.esm=")]
    [InlineData("nonsense=ModA.esm")]
    [InlineData("064F3C:Starfield.esm:Va lue=ModA.esm")]
    [InlineData("064F3C:Starfield.esm=..\\ModA.esm")]
    public void Bad_picks_are_refused(string text) => Assert.Null(PatchCommand.ParsePick(text));

    [Fact]
    public void Scenes_and_branches_are_left_to_xEdit()
    {
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(INavigationMeshGetter)));   // built since 0.13.0 (PatchCellsTests)
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(IPlacedObjectGetter)));   // built since 0.13.0 (PatchCellsTests)
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(ICellGetter)));   // built since 0.13.0 (PatchCellsTests)
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(IDialogResponsesGetter)));   // built since 0.19.0 (PatchQuestTests)
        Assert.NotNull(PatchCommand.WhyNotBuilt(typeof(ISceneGetter)));
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(IMiscItemGetter)));
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(IQuestGetter)));
    }

    // Relay step 1 (2026-11-20): on a large load order the patch merged the navmesh info map from 22 plugins and the result
    // held fewer navmeshes than Starfield.esm's own copy. NAVI is never built.
    [Fact]
    public void The_navmesh_info_map_is_not_built()
    {
        var why = PatchCommand.WhyNotBuilt(typeof(INavigationMeshInfoMapGetter));
        Assert.NotNull(why);
        Assert.Contains("navmesh info map", why);
        Assert.NotNull(PatchCommand.WhyNotBuilt(typeof(NavigationMeshInfoMap)));
    }

    // 0.37.0: a patch run that is stopped leaves its patch-tmp-* folder in --out; the next run there removes it

    static string Leftover(Game game, string name, params string[] files)
    {
        var dir = Directory.CreateDirectory(Path.Combine(game.Out, name)).FullName;
        foreach (var f in files) File.WriteAllText(Path.Combine(dir, f), "left over");
        return dir;
    }

    [Fact]
    public void A_patch_run_removes_the_work_folders_of_stopped_runs_and_no_other_folder()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        Leftover(game, "patch-tmp-0a1b2c3d", PatchCommand.InUseName, "ConflictPatch.esm");
        Leftover(game, "patch-tmp-11111111", "ConflictPatch.esm");   // 0.36.1 and older made no in-use file
        var running = Leftover(game, "patch-tmp-22222222", PatchCommand.InUseName, "ConflictPatch.esm");
        var starting = Leftover(game, "patch-tmp-33333333");          // made a moment ago by a run that is starting
        string[] others = [Leftover(game, "patch-tmp-mine", "a.txt"), Leftover(game, "patch-tmp-0a1b2c3d4", "a.txt"), Leftover(game, "my patch-tmp-0a1b2c3d", "a.txt")];
        using (new FileStream(Path.Combine(running, PatchCommand.InUseName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var (code, stdout, stderr) = game.Patch(["Base.esm", "ModA.esm", "ModB.esm"]);
            Assert.True(code == 0, stdout + stderr);
            Assert.StartsWith("RESULT: OK, patch ", ExeTests.ResultLine(stdout));
        }
        Assert.Equal(others.Append(running).Append(starting).Order(StringComparer.Ordinal), Directory.GetDirectories(game.Out).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(Path.Combine(running, "ConflictPatch.esm")), "the running patch's file is gone");
    }

    [WindowsFact("elsewhere an open file can be replaced, so the run doesn't wait at the old patch")]
    public void A_running_patch_keeps_its_work_folder_until_it_is_killed()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b) => Misc(m, b).Value = 10);
        game.Mod("ModB.esm", (m, b) => Misc(m, b).Weight = 2);
        var txt = game.Txt("Base.esm", "ModA.esm", "ModB.esm");
        Directory.CreateDirectory(game.Out);
        var target = Path.Combine(game.Out, "ConflictPatch.esm");
        File.WriteAllText(target, "the old patch");
        using var held = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);   // the run waits 2 s for it at its last step
        var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "sf-mod-check.exe")) { UseShellExecute = false };
        foreach (var a in new[] { "patch", "--data", game.Data, "--plugins", txt, "--out", game.Out, "--quiet" }) psi.ArgumentList.Add(a);
        psi.Environment["SFMODCHECK_CACHE_DIR"] = Path.Combine(TestSetup.RunDir, "exe-cache");
        psi.Environment.Remove("SFMODCHECK_MIRROR");
        using var p = System.Diagnostics.Process.Start(psi)!;
        string? Work() => Directory.GetDirectories(game.Out, "patch-tmp-*").FirstOrDefault(d => File.Exists(Path.Combine(d, "ConflictPatch.esm")));
        try
        {
            Assert.True(SpinWait.SpinUntil(() => p.HasExited || Work() != null, 60_000) && !p.HasExited, "the run ended before its work folder was seen");
            PatchCommand.ClearLeftovers(game.Out);
            Assert.NotNull(Work());
        }
        finally { p.Kill(); p.WaitForExit(); }
        Assert.NotNull(Work());   // what a killed run leaves
        PatchCommand.ClearLeftovers(game.Out);
        Assert.Empty(Directory.GetDirectories(game.Out));
    }
}
