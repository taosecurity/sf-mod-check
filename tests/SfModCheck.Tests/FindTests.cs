// sf-mod-check find (0.16.0) on a made-up load order: a full base plugin, a medium and a light mod that override its
// misc item, and an extra folder. Each test runs the built program. None of this exists in 0.15.2 (no find command).
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Plugins.Records;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class FindTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>FindBase.esm (full): misc item FB_Misc "Made-up Widget" (value 5) and keyword FB_Keyword.
    /// FindMedium.esm (medium) overrides FB_Misc (value 7) and adds the keyword Dup; FindLight.esm (light) overrides FB_Misc
    /// (value 9) and adds its own keyword Dup, a second record with that EditorID. Plugins.txt lists all three.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data, PluginsTxt;
        public readonly FormKey BaseMisc, BaseKeyword, MediumDup, LightDup;

        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("FindBase.esm", PluginStyle.Full, "test", "made-up base");
            var misc = b.MiscItems.AddNew("FB_Misc");
            misc.Name = "Made-up Widget";
            misc.Value = 5;
            BaseMisc = misc.FormKey;
            BaseKeyword = b.Keywords.AddNew("FB_Keyword").FormKey;
            using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);
            MediumDup = Mod("FindMedium.esm", PluginStyle.Medium, 7);
            LightDup = Mod("FindLight.esm", PluginStyle.Light, 9);
            PluginsTxt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(PluginsTxt, ["*FindBase.esm", "*FindMedium.esm", "*FindLight.esm"]);
        }

        /// <summary>A mod on FindBase.esm that sets FB_Misc's value and adds a keyword with the EditorID Dup.</summary>
        FormKey Mod(string name, PluginStyle style, int value, string? dir = null)
        {
            dir ??= Data;
            var mod = Plugin.New(name, style, "test", "made-up mod");
            using var g = new GameData(Data);
            var baseMod = g.Open("FindBase.esm");
            mod.MiscItems.GetOrAddAsOverride(baseMod.MiscItems.First()).Value = value;
            var dup = mod.Keywords.AddNew("Dup");
            PluginWriter.Write(mod, dir, g, NoGap);
            return dup.FormKey;
        }

        public (int Code, string Stdout, string Stderr) Find(params string[] args) =>
            ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--data", Data, "--plugins", PluginsTxt]).ToArray());
    }

    [Fact]
    public void An_EditorID_finds_the_record_its_definer_its_winner_and_the_other_copies()
    {
        using var game = new Game();
        // The CHANGELOG and README example is a real run on these made-up files: set SFMODCHECK_FIND_EXAMPLE to a
        // folder to keep a copy of them (Data\ and Plugins.txt).
        if (Environment.GetEnvironmentVariable("SFMODCHECK_FIND_EXAMPLE") is { Length: > 0 } keep)
        {
            Directory.CreateDirectory(Path.Combine(keep, "Data"));
            foreach (var f in Directory.EnumerateFiles(game.Data)) File.Copy(f, Path.Combine(keep, "Data", Path.GetFileName(f)), true);
            File.Copy(game.PluginsTxt, Path.Combine(keep, "Plugins.txt"), true);
        }
        var (code, stdout, _) = game.Find("fb_misc");   // letter case ignored
        Assert.Equal(0, code);
        Assert.Contains($"FB_Misc [{game.BaseMisc}] MISC \"Made-up Widget\"", stdout);
        Assert.Contains("  defined in: FindBase.esm", stdout);
        Assert.Contains("  winner: FindLight.esm", stdout);
        Assert.Contains("  also in: FindMedium.esm", stdout);
        Assert.Contains("    Value: 9", stdout);   // the winning copy's fields
        Assert.Contains("RESULT: FOUND 1 record (", stdout);
    }

    // ---- 0.20.0: find --full (each fails on 0.19.0, where --full is an unknown option) ----

    [Fact]
    public void Full_tree_caps_cut_depth_nodes_and_lines_and_count_what_they_left_out()
    {
        var mod = Plugin.New("CapTest.esm", PluginStyle.Full, "test", "made-up");
        var misc = mod.MiscItems.AddNew("CT_Misc");
        var list = mod.LeveledItems.AddNew("CT_List");
        list.Entries = new Noggog.ExtendedList<LeveledItemEntry>(Enumerable.Range(0, 30).Select(i =>
        {
            var e = new LeveledItemEntry { Level = (short)i, Count = 1 };
            e.Reference.SetTo(misc.FormKey);
            return e;
        }));
        static string Link(Mutagen.Bethesda.Plugins.IFormLinkGetter l) => $"[{l.FormKey}]";
        static int Count(List<TreeNode> ns) => ns.Sum(n => 1 + (n.Children != null ? Count(n.Children) : 0));
        var (depth, lines, nodes) = (FindTree.MaxDepth, FindTree.MaxLines, FindTree.MaxNodes);
        try
        {
            var (all, none) = FindTree.Build(list, Link);
            Assert.Equal(0, none);
            int total = Count(all);
            Assert.Equal(total, FindTree.Lines(all, 0, "").Count);   // one line per node, no cut line

            FindTree.MaxNodes = 10;
            var (cut, notShown) = FindTree.Build(list, Link);
            Assert.Equal(10, Count(cut));
            Assert.Equal(total, Count(cut) + notShown);   // every node either shown or counted
            Assert.True(FindTree.Json(cut).ContainsKey("Entries"));   // the JSON prints from the same cut nodes

            FindTree.MaxNodes = nodes;
            FindTree.MaxLines = 5;
            var text = FindTree.Lines(all, 0, "  ");
            Assert.Equal(6, text.Count);
            Assert.Equal($"  ... and {total - 5} more lines not shown (--max 0 shows them all)", text[^1]);
            // 0.30.0: for a quest the cut-off line also names --stages
            Assert.Equal($"  ... and {total - 5} more lines not shown (--max 0 shows them all, " +
                         "and --stages shows its stages, log entries and objectives)", FindTree.Lines(all, 0, "  ", quest: true)[^1]);

            FindTree.MaxLines = lines;
            FindTree.MaxDepth = 1;   // Entries is at level 0, each entry at level 1
            var (shallow, _) = FindTree.Build(list, Link);
            var entries = shallow.Single(n => n.Name == "Entries");
            Assert.Equal(30, entries.Children!.Count);
            Assert.All(entries.Children, e => Assert.Equal("(deeper than 1 levels, not shown)", e.Text));

            // 0.37.1: --max 0 lifts the depth, the nodes and the lines, and nothing counts as cut short
            (FindTree.MaxLines, FindTree.MaxNodes) = (5, 10);
            var whole = new CutShort(all: true);
            var (every, left) = FindTree.Build(list, Link, cut: whole);
            Assert.Equal((total, 0, 0), (Count(every), left, whole.Values));
            Assert.Equal(total, FindTree.Lines(every, left, "", cut: whole).Count);
        }
        finally { (FindTree.MaxDepth, FindTree.MaxLines, FindTree.MaxNodes) = (depth, lines, nodes); }
    }

    // ---- 0.20.0: find --versions (each fails on 0.19.0, where --versions is an unknown option) ----

    /// <summary>Three more copies of FB_Misc after FindLight.esm: FindChild.esm (masters FindBase.esm and
    /// FindMedium.esm) sets value 8 on FindMedium.esm's copy; FindIdent.esm (master FindBase.esm) copies FindBase.esm's
    /// copy unchanged; FindPart.esm (master FindBase.esm) is a partial form that carries only value 12.</summary>
    static void AddVersionMods(Game game)
    {
        using (var g = new GameData(game.Data))
        {
            g.Open("FindBase.esm");
            var medium = g.Open("FindMedium.esm");
            var child = Plugin.New("FindChild.esm", PluginStyle.Full, "test", "made-up child of FindMedium");
            child.MiscItems.GetOrAddAsOverride(medium.MiscItems.First()).Value = 8;
            // the record names only FindBase.esm, so FindMedium.esm is listed as a master by hand
            PluginWriter.Write(child, game.Data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("FindBase.esm"), ModKey.FromFileName("FindMedium.esm")] });
        }
        using (var g = new GameData(game.Data))
        {
            var baseMod = g.Open("FindBase.esm");
            var ident = Plugin.New("FindIdent.esm", PluginStyle.Full, "test", "made-up identical copy");
            ident.MiscItems.GetOrAddAsOverride(baseMod.MiscItems.First());
            PluginWriter.Write(ident, game.Data, g, NoGap);
        }
        using (var g = new GameData(game.Data))
        {
            g.Open("FindBase.esm");
            var part = Plugin.New("FindPart.esm", PluginStyle.Full, "test", "made-up partial form");
            var misc = new MiscItem(game.BaseMisc, StarfieldRelease.Starfield) { Value = 12 };
            misc.MajorRecordFlagsRaw |= SfModCheck.Conflict.FieldCompare.PartialFormFlag;
            part.MiscItems.Add(misc);
            part.ModHeader.MasterReferences.Add(new MasterReference { Master = ModKey.FromFileName("FindBase.esm") });
            PluginWriter.Write(part, game.Data, g, NoGap);
        }
        File.AppendAllLines(game.PluginsTxt, ["*FindChild.esm", "*FindIdent.esm", "*FindPart.esm"]);
    }

    [Fact]
    public void Versions_and_conflict_pick_the_same_base_for_every_field()
    {
        using var game = new Game();
        AddVersionMods(game);
        var lo = LoadOrderSetup.Build(game.Data, game.PluginsTxt);
        try
        {
            var copies = new List<(PluginInfo, Mutagen.Bethesda.Plugins.Records.IMajorRecordGetter)>();
            foreach (var p in lo.Plugins)
                foreach (var r in p.Mod.EnumerateMajorRecords())
                    if (r.FormKey == game.BaseMisc) copies.Add((p, r));
            var vs = RecordVersions.Compare(game.BaseMisc, copies, lo.Plugins, out var differ);
            Assert.False(differ);
            int compared = 0;
            foreach (var v in vs.Skip(1))
            {
                var analysis = SfModCheck.Conflict.Analyzer.Run(lo.Plugins, only: new HashSet<string> { v.Plugin });
                var conflictChanges = analysis.Changes.Where(c => c.FormKey == game.BaseMisc && c.Plugin == v.Plugin).ToList();
                // the same fields changed, each against the same plugin's copy
                Assert.Equal(conflictChanges.Select(c => (c.Field, c.Base)).OrderBy(x => x.Field),
                             v.Changes.Select(c => (c.Field, c.Base)).Distinct().OrderBy(x => x.Field));
                compared += conflictChanges.Count;
            }
            Assert.Equal(4, compared);   // Medium, Light, Child and Part each change Value; Ident changes nothing
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    [Fact]
    public void Refs_finds_a_link_held_in_a_script_struct_member()
    {
        using var game = new Game();
        using (var g = new GameData(game.Data))
        {
            var misc = g.Open("FindBase.esm").MiscItems.First();
            var s = Plugin.New("FindRefS.esm", PluginStyle.Full, "test", "made-up quests with struct properties");
            ScriptObjectProperty Target() => new() { Name = "Target", Object = new FormLink<IStarfieldMajorRecordGetter>(misc.FormKey) };
            var q = s.Quests.AddNew("RS_Quest");
            q.VirtualMachineAdapter = new QuestAdapter
            {
                Scripts = { new ScriptEntry { Name = "SfmTest:Holder", Properties =
                    { new ScriptStructListProperty { Name = "Stages", Structs = { new ScriptEntryStructs { Members = { Target() } } } } } } },
            };
            var p = s.Quests.AddNew("RS_Plain");
            p.VirtualMachineAdapter = new QuestAdapter
            {
                Scripts = { new ScriptEntry { Name = "SfmTest:Holder2", Properties =
                    { new ScriptStructProperty { Name = "One", Members = { new ScriptEntry { Properties = { Target() } } } } } } },
            };
            PluginWriter.Write(s, game.Data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("FindBase.esm")] });
        }
        File.AppendAllLines(game.PluginsTxt, ["*FindRefS.esm"]);
        var (code, stdout, stderr) = game.Find("FB_Misc", "--refs");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("  referenced by: 2 records (winning copies)", stdout);
        Assert.Contains("RS_Quest [", stdout);
        Assert.Contains("RS_Plain [", stdout);
    }

    /// <summary>0.36.1 code review: a snap link's "linked reference" is a small number (7 is common), not a link, so a search
    /// for the player's NPC record (000007) listed placed objects that have nothing to do with it.</summary>
    [Fact]
    public void Refs_doesnt_take_a_snap_links_number_for_a_link()
    {
        using var game = new Game();
        var low = new FormKey(ModKey.FromFileName("FindLow.esm"), 7);
        FormKey owned, cellKey;
        using (var g = new GameData(game.Data))
        {
            var b = Plugin.New("FindLow.esm", PluginStyle.Full, "test", "made-up base with a low FormID");
            b.MiscItems.AddNew("FL_Low");
            PluginWriter.Write(b, game.Data, g, NoGap);
            // Mutagen writes no FormID below 800, so the record gets its number in the file
            var path = Path.Combine(game.Data, "FindLow.esm");
            var bytes = File.ReadAllBytes(path);
            Bytes.SetU32(bytes, Bytes.Items(bytes).First(i => i.Sig == "MISC").Off + 12, low.ID);
            File.WriteAllBytes(path, bytes);
        }
        using (var g = new GameData(game.Data))
        {
            g.Open("FindLow.esm");
            var s = Plugin.New("FindSnap.esm", PluginStyle.Full, "test", "made-up snap links");
            var cell = new Cell(s) { EditorID = "FS_Cell" };
            PlacedObject Placed()
            {
                var r = new PlacedObject(s);
                var snap = new SnapLink();
                snap.LinkedReference.SetTo(low);
                r.SnapLinks = [snap];
                cell.Temporary.Add(r);
                return r;
            }
            Placed();                                                       // the number only: no link
            var real = Placed();
            real.Base = low.ToLink<IPlaceableObjectGetter>();               // the number and a real link
            (owned, cellKey) = (real.FormKey, cell.FormKey);
            s.Cells.Add(new CellBlock { SubBlocks = new Noggog.ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new Noggog.ExtendedList<Cell> { cell } } } });
            PluginWriter.Write(s, game.Data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("FindLow.esm")] });
        }
        File.AppendAllLines(game.PluginsTxt, ["*FindLow.esm", "*FindSnap.esm"]);
        var (code, stdout, stderr) = game.Find("FL_Low", "--refs");
        Assert.True(code == 0, stdout + stderr);
        var lines = stdout.Replace("\r", "").Split('\n');
        int at = Array.IndexOf(lines, "  referenced by: 1 record (winning copies)");
        Assert.True(at > 0, stdout);
        Assert.Equal($"    (no EditorID) [{owned}] REFR in FS_Cell [{cellKey}], winner FindSnap.esm", lines[at + 1]);
    }

    // 0.34.0: a perk activity names forms as decimal FormIDs in the "Stream" array of its ATAV text, which Mutagen keeps as a
    // string (Skill_BoostPackTraining 146C2C names BoostpackFuel 024021), so --refs reads the text itself
    [Fact]
    public void Refs_finds_a_link_held_in_a_perk_activity_stream()
    {
        using var game = new Game();
        using (var g = new GameData(game.Data))
        {
            var misc = g.Open("FindBase.esm").MiscItems.First();
            var s = Plugin.New("FindRefAtav.esm", PluginStyle.Full, "test", "made-up perks with activity streams");
            string Json(params string[] ids) =>
                "{\n\t\"Data\" : \n\t{\n\t\t\"Repetitions\" : \"10\",\n\t\t\"pTrackedActorValue\" : null\n\t},\n\t\"Stream\" : \n\t[\n" +
                string.Join(",\n", ids.Select(i => $"\t\t\"{i}\"")) + "\n\t],\n\t\"Type\" : \"BGSActorValueActivity\"\n}";
            Perk PerkWith(string edid, string cfg)
            {
                var p = s.Perks.AddNew(edid);
                p.Ranks.Add(new PerkRank { Activities = new Noggog.ExtendedList<Activity> { new Activity { ATAN = "Actor Value", Configuration = cfg } } });
                return p;
            }
            // master 0 is FindBase.esm: the top byte of a decimal FormID picks the master, the rest is the record's ID
            PerkWith("RA_Stream", Json("999999", misc.FormKey.ID.ToString()));
            PerkWith("RA_Other", Json("999999"));
            PerkWith("RA_Broken", "{ not json");
            PluginWriter.Write(s, game.Data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("FindBase.esm")] });
        }
        File.AppendAllLines(game.PluginsTxt, ["*FindRefAtav.esm"]);
        var (code, stdout, stderr) = game.Find("FB_Misc", "--refs");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("  referenced by: 1 record (winning copies)", stdout);
        Assert.Contains("RA_Stream [", stdout);
        Assert.DoesNotContain("RA_Other [", stdout);
    }

    // 0.22.0 (D, next step 10): the memory stop gives other advice when the run already used --plugin
    [Fact]
    public void Refs_memory_stop_suggests_plugin_only_when_the_run_did_not_use_it()
    {
        Assert.EndsWith("--plugin reads only one plugin and its masters", FindCommand.MemoryStop(null));
        var withPlugin = FindCommand.MemoryStop("MyMod.esm");
        Assert.DoesNotContain("--plugin reads", withPlugin);
        Assert.Contains("while reading links in MyMod.esm and its masters, which is already the smallest set --refs reads", withPlugin);
    }

    [Fact]
    public void Refs_stops_past_its_memory_limit_and_restores_the_old_limit()
    {
        using var game = new Game();
        var lo = LoadOrderSetup.Build(game.Data, game.PluginsTxt);
        var (maxBefore, bytesBefore) = (Analyzer.MaxManagedBytes, Analyzer.ManagedBytes);
        try
        {
            Analyzer.MaxManagedBytes = 123;
            Analyzer.ManagedBytes = () => Analyzer.Where.Contains("for --refs") ? long.MaxValue : 0;
            var unread = new List<string>();
            var e = Assert.Throws<MemoryLimitException>(() => RecordRefs.Scan([game.BaseMisc], lo.Plugins, unread));
            Assert.StartsWith("memory passed 16.0 GB while reading links in ", e.Message);
            Assert.Equal(123, Analyzer.MaxManagedBytes);
        }
        finally
        {
            (Analyzer.MaxManagedBytes, Analyzer.ManagedBytes) = (maxBefore, bytesBefore);
            foreach (var p in lo.Plugins) p.Mod.Dispose();
        }
    }

    [Fact]
    public void Bad_input_is_exit_2_and_help_is_exit_0()
    {
        using var game = new Game();
        var (code, stdout, _) = ExeTests.RunSplit("find", "--help");
        Assert.Equal(0, code);
        Assert.StartsWith("usage: sf-mod-check find", stdout);
        (code, stdout, _) = ExeTests.RunSplit("find", "FB_Misc", "--data", game.Data, "--plugins", Path.Combine(game.Dir, "missing.txt"));
        Assert.Equal(2, code);
        Assert.Contains("RESULT: CANNOT CHECK (the Plugins.txt", stdout);
        (code, stdout, _) = ExeTests.RunSplit("find", "--data", game.Data, "--plugins", game.PluginsTxt);
        Assert.Equal(2, code);
        Assert.Contains("RESULT: CANNOT CHECK (no record given)", stdout);
        (code, stdout, _) = ExeTests.RunSplit("find", "FB_Misc", "--json", "--data", Path.Combine(game.Dir, "nope"), "--plugins", game.PluginsTxt);
        Assert.Equal(2, code);
        Assert.Equal("cannot run", JsonDocument.Parse(stdout).RootElement.GetProperty("result").GetString());
    }
}
