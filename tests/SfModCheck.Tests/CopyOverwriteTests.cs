// 0.43.0: `copy --into --overwrite` puts the other plugin's version in the place of a record the target (Mine.esm here) changes too. Each test builds
// made-up plugins, runs the built program (or the command in process, to force a bad write) and reads the new plugin.
using System.Text.Json.Nodes;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class CopyOverwriteTests
{
    static string Mine(Game game) => Path.Combine(game.Data, "Mine.esm");
    static string Mod(Game game) => Path.Combine(game.Data, "Mod.esm");
    static (int Code, string Stdout, string Stderr) Over(Game game, params string[] rest) => Copy(game, ["--into", Mine(game), "--overwrite", .. rest]);

    static void Says(string expected, string text) => Assert.True(text.ReplaceLineEndings("\n").Contains(expected), text);

    static string Kept(Game game, params string[] rest)
    {
        var (code, stdout, stderr) = Over(game, rest);
        Assert.True(code == 0, stdout + stderr);
        return stdout.ReplaceLineEndings("\n");
    }

    static Dictionary<string, byte[]> Bytes(string path) => Records(path).ToDictionary(PatchLinksTests.Edid, r => r.Bytes);

    /// <summary>Mod.esm and Mine.esm change the same records of the base game, each in its own way, and Mine.esm has more of its own.</summary>
    static Game Both(string[]? masters = null, PluginStyle style = PluginStyle.Full)
    {
        var game = Made();
        game.Mod("Mine.esm", style, b =>
        {
            b.Fill(2);
            b.Top<MiscItem>("B_Misc").Value = 9;
            b.Mod.MiscItems.AddNew("T_Misc").Keywords = [Keyword("000801:Mine.esm")];
            b.Top<Spell>("B_Spell").Name = "Mine";
        }, masters);
        return game;
    }

    /// <summary>The copy takes the old version's place, and everything else stays byte for byte when the masters are there already.</summary>
    [Fact]
    public void A_record_is_replaced_in_its_place()
    {
        using var game = Both(["Small2.esm", "Mod.esm"]);
        var stdout = Kept(game, "--record", "B_Misc");
        var (was, now) = (Records(Mine(game)).Select(PatchLinksTests.Edid).ToList(), Records(New(game)).Select(PatchLinksTests.Edid).ToList());
        Assert.Equal(was, now);
        var (old, made) = (Bytes(Mine(game)), Bytes(New(game)));
        Assert.All(old.Where(r => r.Key != "B_Misc"), r => Assert.Equal(r.Value, made[r.Key]));
        Assert.Equal("Base.esm 000801, Small2.esm 000802, Mod.esm 000801", Links(game, "B_Misc", "KWDA"));
        Says("\nreplaced MISC B_Misc [000800:Base.esm]: fields that changed: Destructible, Keywords, Value", stdout);
        Says("\nfrom Mine.esm: 4 other records\n", stdout);
        Says("\nRESULT: KEPT (1 record copied, 1 of them in place of Mine.esm's; 4 proofs passed; ", stdout);
    }

    /// <summary>New masters at the end of the target's list move its own numbers, and the replaced record is still the other plugin's.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void A_record_is_replaced_while_the_numbers_move(PluginStyle style)
    {
        using var game = Both(style: style);
        // the new masters are a light and a full one, so a medium plugin's own numbers stay
        Assert.Equal(style != PluginStyle.Medium, Kept(game, "--record", "B_Misc", "--record", "B_Spell").Contains("with new numbers for its own ones"));
        Assert.Equal("Base.esm 000801, Small2.esm 000802, Mod.esm 000801", Links(game, "B_Misc", "KWDA"));
        Assert.Equal("New.esm 000801", Links(game, "T_Misc", "KWDA"));
    }

    [Fact]
    public void Json_tells_what_was_replaced()
    {
        using var game = Both();
        var copied = JsonNode.Parse(Kept(game, "--record", "B_Misc", "--record", "M_Sword", "--json"))!["copied"]!.AsArray();
        var (misc, sword) = (copied.Single(c => (string)c!["editorId"]! == "B_Misc")!, copied.Single(c => (string)c!["editorId"]! == "M_Sword")!);
        Assert.Equal("true [\"Destructible\",\"Keywords\",\"Value\"] 0 []", $"{misc["replaces"]} {misc["changedFields"]!.ToJsonString()} {misc["staysUnderIt"]} {misc["namedByNumber"]!.ToJsonString()}");
        Assert.Equal("false ", $"{sword["replaces"]} {sword["changedFields"]}");
    }

    static Cell Room(Builder b) => b.Mod.Cells.SelectMany(x => x.SubBlocks).SelectMany(x => x.Cells).Single();

    /// <summary>A record that is the same in both plugins is replaced too, and the report says that nothing changed.</summary>
    [Fact]
    public void The_same_version_changes_nothing()
    {
        using var game = Made();
        game.Mod("Mine.esm", PluginStyle.Full, b => b.Top<Spell>("B_Spell").Name = "Changed");
        Says("replaced SPEL B_Spell [000802:Base.esm]: its fields are the same as Mine.esm's\n", Kept(game, "--record", "B_Spell"));
        Assert.Equal(Bytes(Mine(game))["B_Spell"], Bytes(New(game))["B_Spell"]);
    }

    /// <summary>The same bytes name a record of Mine.esm in the old version and one of Mod.esm in the new one, because Mod.esm gets Mine.esm's old number.</summary>
    [Theory]
    [InlineData(5, "field that changed: Destructible")]
    [InlineData(6, "fields that changed: Destructible, Value")]
    public void The_same_number_for_another_record_is_a_change(int value, string changed)
    {
        using var game = new Game();
        foreach (var name in new[] { "Mod.esm", "Mine.esm" })
            game.Mod(name, PluginStyle.Full, b => { b.Fill(2); b.Top<MiscItem>("B_Misc").Value = name == "Mod.esm" ? 5 : value; }, null, ("B_Misc", "DSDL", own => Id(own | 0x802)));
        Says("replaced MISC B_Misc [000800:Base.esm]: " + changed, Kept(game, "--record", "B_Misc"));
    }

    /// <summary>Mutagen can't read the --into plugin's version (a component without a name), so nothing proves what changed.</summary>
    [Fact]
    public void An_old_version_that_cant_be_read_is_refused()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Top<MiscItem>("B_Misc").Value = 4);
        game.Mod("Mine.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc").Value = 5; }, null, ("B_Misc", "BFCB", _ => [0]));
        var (code, stdout, stderr) = Over(game, "--record", "B_Misc");
        Assert.Equal(1, code);
        Says("replaced MISC B_Misc [000800:Base.esm]: its fields can't be compared\n", stdout);
        Says("not kept: the diff proof failed: the fields couldn't be compared: the old version: Mutagen stopped reading Mine.esm", stdout + stderr);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>More records than the report names one by one: it counts the replaced ones apart from the others.</summary>
    [Fact]
    public void A_long_report_counts_the_replaced_ones()
    {
        using var game = new Game();
        void Ores(Builder b, int value, int n) { for (var i = 0; i < n; i++) b.Mod.MiscItems.Add(new MiscItem(new FormKey(ModKey.FromFileName("Big.esm"), 0x800u + (uint)i), StarfieldRelease.Starfield) { EditorID = $"G_{i}", Value = value }); }
        game.Mod("Big.esm", PluginStyle.Full, b => Ores(b, 1, 30));
        game.Mod("Mod.esm", PluginStyle.Full, b => Ores(b, 2, 30), ["Big.esm"]);
        game.Mod("Mine.esm", PluginStyle.Full, b => Ores(b, 3, 25), ["Big.esm"]);
        var list = Path.Combine(game.Dir, "records.txt");
        File.WriteAllLines(list, Enumerable.Range(0, 30).Select(i => $"{0x800 + i:X6}:Big.esm"));
        var stdout = Kept(game, "--records-from", list);
        Says("\nreplaced 25 MISC: ", stdout);
        Says("\ncopied MISC G_25 [000819:Big.esm]\n", stdout);   // only five of those

        // and many copies don't cut what the one replaced record says
        game.Mod("One.esm", PluginStyle.Full, b => Ores(b, 3, 1), ["Big.esm"]);
        File.Delete(New(game));
        var (code, one, stderr) = Copy(game, "--into", Path.Combine(game.Data, "One.esm"), "--overwrite", "--records-from", list, "--log", Path.Combine(game.Dir, "log.txt"));
        Assert.True(code == 0, one + stderr);
        Says("\nreplaced MISC G_0 [000800:Big.esm]: field that changed: Value\ncopied 29 MISC: ", one);
        Assert.Single(File.ReadAllLines(Path.Combine(game.Dir, "log.txt")), l => l.EndsWith("copy: replaced MISC G_0 [000800:Big.esm]: field that changed: Value"));
        // a --json run prints no such line, and its log has them all the same, however many
        foreach (var (into, n) in new[] { ("One.esm", 1), ("Mine.esm", 25) })
        {
            var log = Path.Combine(game.Dir, $"json{n}.txt");
            File.Delete(New(game));
            Assert.Equal(0, Copy(game, "--into", Path.Combine(game.Data, into), "--overwrite", "--records-from", list, "--json", "--log", log).Code);
            Assert.Equal(n, File.ReadAllLines(log).Count(l => l.Contains("copy: replaced MISC G_") && l.EndsWith(": field that changed: Value")));
        }
    }

    [Fact]
    public void Without_the_option_nothing_is_replaced()
    {
        using var game = Both();
        var run = Copy(game, "--into", Mine(game), "--record", "000802:Base.esm");
        Refused(game, "Mine.esm already holds SPEL B_Spell [000802:Base.esm].", run);
        Assert.Contains("Add --overwrite to replace Mine.esm's version of it, or name only records it doesn't hold.", run.Stderr);
        Kept(game, "--record", "000802:Base.esm");   // the advice, as printed
    }

    /// <summary>The option isn't advised for a record that it can't replace.</summary>
    [Fact]
    public void Without_the_option_the_reason_is_given_at_once()
    {
        using var game = World();
        game.Mod("Mine.esm", PluginStyle.Full, b => { b.Navm(); b.Ref().Scale = 3; });
        const string Navmesh = "--overwrite can't replace NAVM B_Navm [00080C:Base.esm]: Mine.esm holds this navmesh too, and the game's navmesh map goes with the version it has; replace it in the Creation Kit.";
        Assert.Contains("\nName only records it doesn't hold. " + Navmesh, Copy(game, "--into", Mine(game), "--record", "B_Navm").Stderr.ReplaceLineEndings("\n"));
        Assert.Contains("\nAdd --overwrite to replace Mine.esm's version of 2 of them, or name only records it doesn't hold. " + Navmesh,
            Copy(game, "--into", Mine(game), "--record", "B_Cell", "--with-children").Stderr.ReplaceLineEndings("\n"));
    }

    /// <summary>Two mods can hold a record of the base game's that the base game doesn't have: there it is the target's own.</summary>
    [Fact]
    public void A_record_that_no_master_holds_is_left_out()
    {
        using var game = new Game();
        foreach (var (mod, value) in new[] { ("Mod.esm", 1), ("Mine.esm", 2) })
            game.Mod(mod, PluginStyle.Full, b => { b.Top<MiscItem>("B_Misc").Value = value; b.Mod.MiscItems.Add(new MiscItem(FormKey.Factory("0ABCDE:Base.esm"), StarfieldRelease.Starfield) { EditorID = "B_Injected", Value = value }); });
        var (code, stdout, stderr) = Over(game, "--record", "B_Misc", "--record", "B_Injected");
        Assert.True(code == 2, stdout + stderr);
        Says("NOT COPIED: MISC B_Injected [0ABCDE:Base.esm]: no master holds it, so Mine.esm adds it itself, and --overwrite replaces only a record that Mine.esm changes", stdout);
        Says("RESULT: INCOMPLETE (1 of 2 records copied, 1 of them in place of Mine.esm's, 1 left out; ", stdout);
        Assert.Equal(Bytes(Mine(game))["B_Injected"], Bytes(New(game))["B_Injected"]);
    }

    /// <summary>A master can hold a record in another master's range, and then the target changes it as any other.</summary>
    [Fact]
    public void A_record_that_a_master_adds_to_anothers_range_is_replaced()
    {
        using var game = new Game();
        foreach (var (mod, value) in new[] { ("Frame.esm", 1), ("Mod.esm", 2), ("Mine.esm", 3) })
            game.Mod(mod, PluginStyle.Full, b => { b.Fill(1); b.Mod.MiscItems.Add(new MiscItem(FormKey.Factory("0ABCDE:Base.esm"), StarfieldRelease.Starfield) { EditorID = "B_Injected", Value = value }); }, mod == "Frame.esm" ? null : ["Frame.esm"]);
        Says("replaced MISC B_Injected [0ABCDE:Base.esm]: field that changed: Value\n", Kept(game, "--record", "B_Injected"));
        Assert.Equal(Bytes(Mod(game))["B_Injected"], Bytes(New(game))["B_Injected"]);
    }

    [Fact]
    public void A_navmesh_is_left_out()
    {
        using var game = World();
        game.Mod("Mine.esm", PluginStyle.Full, b => b.Navm());
        Says("NOT COPIED: NAVM B_Navm [00080C:Base.esm]: Mine.esm holds this navmesh too, and the game's navmesh map goes with the version it has; replace it in the Creation Kit",
            Over(game, "--record", "B_Navm").Stdout);
    }

    /// <summary>The target has the record under another parent, where a copy would be a second one.</summary>
    [Theory]
    [InlineData("B_Ref", "cell")]
    [InlineData("B_FarRef", "cell")]
    [InlineData("B_Outside", "worldspace")]
    [InlineData("B_Cell", "block of cells")]
    [InlineData("Q_Line", "topic")]
    [InlineData("Q_Topic", "quest")]
    public void A_record_in_another_place_is_left_out(string record, string place)
    {
        using var game = Parted();
        var (code, stdout, stderr) = Over(game, "--record", record);
        Assert.True(code == 2, stdout + stderr);
        Says($": Mine.esm has it in another {place}, and copy doesn't move a record; move it in the Creation Kit", stdout);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>Mod.esm changes records where the base game and Quest.esm have them, and Mine.esm has the same ones elsewhere.</summary>
    static Game Parted()
    {
        var game = new Game();
        static FormKey Q(uint id) => new(ModKey.FromFileName("Quest.esm"), id);
        static void Talk(Builder b, uint quest, uint topic, params uint[] lines)
        {
            var q = new Quest(Q(quest), StarfieldRelease.Starfield) { EditorID = $"Q_Quest{quest:X}" };
            var t = new DialogTopic(Q(topic), StarfieldRelease.Starfield) { EditorID = topic == 0x902 ? "Q_Topic" : $"Q_Topic{topic:X}", Quest = q.ToLink<IQuestGetter>() };
            foreach (var line in lines) t.Responses.Add(new DialogResponses(Q(line), StarfieldRelease.Starfield) { EditorID = "Q_Line" });
            q.DialogTopics.Add(t);
            b.Mod.Quests.Add(q);
        }
        game.Mod("Quest.esm", PluginStyle.Full, b => { Talk(b, 0x900, 0x902, 0x904); Talk(b, 0x901, 0x903); });
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            Talk(b, 0x900, 0x902, 0x904);
            b.Ref().Scale = 2;
            b.Ref("B_FarRef").Scale = 3;
        }, ["Quest.esm"]);
        game.Mod("Mine.esm", PluginStyle.Full, b =>
        {
            Talk(b, 0x901, 0x902);
            Talk(b, 0x900, 0x903, 0x904);
            static FormKey B(Builder b, string edid) { b.Ref(); return b.Mod.EnumerateMajorRecords().First(r => r.EditorID == edid).FormKey; }
            var (cell, near) = (B(b, "B_Cell"), b.Ref().FormKey);
            var (far, outside) = (b.Ref("B_FarRef").FormKey, b.Mod.EnumerateMajorRecords().First(r => r.EditorID == "B_Outside").FormKey);
            b.Mod.Cells.Clear();
            b.Mod.Worldspaces.Clear();
            PlacedObject Placed(FormKey key, string edid) => new(key, StarfieldRelease.Starfield) { EditorID = edid, Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")) };
            var inside = new Cell(cell, StarfieldRelease.Starfield) { EditorID = "B_Cell", Flags = Cell.Flag.IsInteriorCell };
            inside.Temporary.Add(Placed(far, "B_FarRef"));
            b.Mod.Cells.Add(new CellBlock { BlockNumber = 7, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 7, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { inside } } } });
            var there = new Cell(outside, StarfieldRelease.Starfield) { EditorID = "B_Outside", Grid = new CellGrid { Point = new P2Int(0, 0) } };
            there.Temporary.Add(Placed(near, "B_Ref"));
            b.Mod.Worldspaces.AddNew("T_World").SubCells.Add(new WorldspaceBlock { GroupType = GroupTypeEnum.ExteriorCellBlock, Items = new ExtendedList<WorldspaceSubBlock> {
                new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = new ExtendedList<Cell> { there } } } });
        }, ["Quest.esm"]);
        return game;
    }

    /// <summary>An object that is persistent in one plugin and temporary in the other goes to its cell's other group, and ONAM lists the temporary one. A group
    /// that is empty by that goes.</summary>
    [Theory]
    [InlineData(true, false, "B_Cell 3 2 0|B_Ref 8:B_Cell 6:B_Cell 3 2 0", "")]
    [InlineData(false, false, "B_Cell 3 2 0|B_Ref 9:B_Cell 6:B_Cell 3 2 0", "B_Ref")]
    [InlineData(false, true, "B_Cell 3 2 0|T_Ref 8:B_Cell 6:B_Cell 3 2 0|B_Ref 9:B_Cell 6:B_Cell 3 2 0", "B_Ref")]
    public void An_object_goes_to_the_group_of_its_persistent_flag(bool persistent, bool another, string layout, string onam)
    {
        using var game = new Game();
        static void Has(Builder b, bool stays, bool another)
        {
            var r = b.Ref();
            r.Scale = stays ? 2 : 3;
            if (!stays) return;
            r.MajorRecordFlagsRaw |= 0x400;
            var cell = Room(b);
            cell.Temporary.Clear();
            cell.Persistent.Add(r);
            if (another) cell.Persistent.Add(new PlacedObject(b.Mod) { EditorID = "T_Ref", Base = r.Base, MajorRecordFlagsRaw = 0x400 });
        }
        game.Mod("Mod.esm", PluginStyle.Full, b => Has(b, persistent, false));
        game.Mod("Mine.esm", PluginStyle.Full, b => Has(b, !persistent, another));
        Kept(game, "--record", "B_Ref");
        Assert.Equal(layout.Split('|'), Layout(game));
        Assert.Equal((onam, 1u), Header(game));
        Assert.DoesNotContain("GRUP\u0018\0\0\0", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(New(game))), StringComparison.Ordinal);   // a group of 24 bytes is empty
    }

    /// <summary>A cell with what belongs to it: what both plugins hold is replaced, and the target's own objects stay and are counted.</summary>
    [Theory]
    [InlineData(false, 1, "2 records of Mine.esm under it stay")]
    [InlineData(true, 2, "1 record of Mine.esm under it stays")]
    public void What_belongs_to_it_is_replaced_only_with_its_option(bool children, int replaced, string stays)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Ref().Scale = 2; Room(b).Name = "Changed"; });
        game.Mod("Mine.esm", PluginStyle.Full, b =>
        {
            b.Ref().Scale = 3;
            Room(b).Temporary.Add(new PlacedObject(b.Mod) { EditorID = "T_Ref", Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")) });
        });
        var stdout = Kept(game, ["--record", "B_Cell", .. children ? ["--with-children"] : Array.Empty<string>()]);
        Says(children ? "other record, 1 of them under replaced ones\n" : "other records, 2 of them under the replaced one\n", stdout);
        Says($"replaced CELL B_Cell [00080A:Base.esm]: field that changed: Name; {stays}\n", stdout);
        Says($" {replaced} of them in place of Mine.esm's; ", stdout);
        Assert.Equal(["B_Cell", "B_Ref", "T_Ref"], Records(New(game)).Select(PatchLinksTests.Edid));
        var (mine, mod, now) = (Bytes(Mine(game)), Bytes(Mod(game)), Bytes(New(game)));
        Assert.Equal((children ? mod : mine)["B_Ref"], now["B_Ref"]);
        Assert.Equal(mod["B_Cell"], now["B_Cell"]);
        Assert.Equal(1u, Header(game).Interiors);
    }

    /// <summary>A worldspace keeps the target's three lists, which are about the cells and objects of the target, with their new numbers.</summary>
    [Fact]
    public void A_worldspace_keeps_the_targets_lists()
    {
        using var game = new Game();
        void World(string mod, float height, string[]? masters, params string[] lists)
        {
            game.Mod(mod, PluginStyle.Full, b => { b.Ref("B_FarRef"); b.Fill(1); var w = b.Mod.Worldspaces.Single(); w.Name = mod; w.Climate.SetTo(b.Mod.Climates.AddNew(mod[..^4] + "_Sky")); }, masters, [.. lists.Select(s => ("B_World", s, (Func<uint, byte[]>)(own => s == "RNAM" ? [0, 0, 0, 0, 1, 0, 0, 0, .. Id(own | 0x800), 0, 0, 0, 0] : [(byte)height, 0, 0, 0])))]);
        }
        World("Mod.esm", 1, null, "CLSZ", "OFST");
        World("Mine.esm", 2, ["Mod.esm"], "CLSZ", "OFST", "RNAM");
        static List<string> Fields(string path, bool lists) => Record(path, "B_World").Subrecords().Where(f => (f.Sig is "RNAM" or "OFST" or "CLSZ") == lists).Select(f => f.Sig + Convert.ToHexString(f.Data)).ToList();
        Says("replaced WRLD B_World [00080F:Base.esm]: fields that changed: Name, Climate", Kept(game, "--record", "B_World"));
        Assert.Equal(Fields(Mine(game), true).Order(), Fields(New(game), true).Order());
        Assert.Equal(Fields(Mod(game), false), Fields(New(game), false));
        var fields = Record(New(game), "B_World").Subrecords().Select(f => f.Sig).ToList();
        Assert.Equal((1, fields.Count - 1), (fields.IndexOf("RNAM"), Math.Max(fields.IndexOf("OFST"), fields.IndexOf("CLSZ"))));
        File.Delete(New(game));
        Bad(game, "B_World", "OFST", "diff", "WRLD B_World [00080F:Base.esm]'s OFST field changed in more than the numbers of its links", "--record", "B_World");
    }

    /// <summary>The list of objects stands behind the components, and its links get their new numbers when a master is added.</summary>
    [Fact]
    public void A_worldspaces_list_is_renumbered()
    {
        using var game = new Game();
        foreach (var name in new[] { "Mod.esm", "Mine.esm" })
            game.Mod(name, PluginStyle.Full, b =>
            {
                b.Ref("B_FarRef");
                b.Fill(1);
                var w = b.Mod.Worldspaces.Single();
                w.Name = name;
                w.Climate.SetTo(b.Mod.Climates.AddNew(name[..^4] + "_Sky"));
                w.Components.Add(new FullNameComponent { Name = name });
            }, null, name == "Mine.esm" ? [("B_World", "RNAM", own => [0, 0, 0, 0, 1, 0, 0, 0, .. Id(own | 0x800), 0, 0, 0, 0])] : []);
        Kept(game, "--record", "B_World");
        var fields = Record(New(game), "B_World").Subrecords().ToList();
        Assert.Equal("BFCE", fields[fields.FindIndex(f => f.Sig == "RNAM") - 1].Sig);
        Assert.Equal(0x02000800u, BitConverter.ToUInt32(fields.Single(f => f.Sig == "RNAM").Data, 8));
        File.Delete(New(game));
        Bad(game, "B_World", "RNAM", "diff", "WRLD B_World [00080F:Base.esm]'s RNAM field links to another record in the new file", "--record", "B_World");
    }

    /// <summary>A compressed worldspace of the other plugin stays compressed with the target's lists in it.</summary>
    [Fact]
    public void A_compressed_worldspace_gets_the_targets_lists()
    {
        using var game = new Game();
        foreach (var (name, flag) in new[] { ("Mod.esm", 0x40000), ("Mine.esm", 0) })
            game.Mod(name, PluginStyle.Full, b => { b.Ref("B_FarRef"); b.Fill(1); var w = b.Mod.Worldspaces.Single(); w.Name = name; w.MajorRecordFlagsRaw |= flag; }, null, name == "Mine.esm" ? [("B_World", "OFST", _ => [1, 2, 3, 4])] : []);
        static (bool Packed, byte[]? List) Of(string path) => Record(path, "B_World") is var r ? ((BitConverter.ToUInt32(r.Bytes, 8) & 0x40000) != 0, r.Subrecords().Where(f => f.Sig == "OFST").Select(f => f.Data).FirstOrDefault()) : default;
        Assert.Equal((true, null), Of(Mod(game)));
        Says("replaced WRLD B_World [00080F:Base.esm]: field that changed: Name; ", Kept(game, "--record", "B_World"));
        var (packed, list) = Of(New(game));
        Assert.True(packed);
        Assert.Equal<byte>([1, 2, 3, 4], list!);
    }

    /// <summary>A plugin that holds a record twice: a copy could take the place of only one.</summary>
    [Fact]
    public void A_record_that_the_target_holds_twice_is_left_out()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Top<MiscItem>("B_Misc").Value = 4);
        game.Mod("Mine.esm", PluginStyle.Full, b => { b.Top<MiscItem>("B_Misc").Value = 5; b.Mod.MiscItems.AddNew("T_Second"); });
        game.Restore("Mine.esm", 0x01000800, 0x800);
        var (code, stdout, _) = Over(game, "--record", "B_Misc");
        Assert.Equal(2, code);
        Says("NOT COPIED: MISC B_Misc [000800:Base.esm]: Mine.esm holds it more than once; run `sf-mod-check check` on Mine.esm, and leave only one of them in it\n", stdout);
    }

    /// <summary>The header counts the interior cells again when a record is added, and a replaced cell is one of the target's.</summary>
    [Fact]
    public void A_replaced_cell_is_counted_once()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Ref().Scale = 2; b.Mod.MiscItems.AddNew("M_Sword"); });
        game.Mod("Mine.esm", PluginStyle.Full, b => b.Ref().Scale = 3);
        Kept(game, "--record", "B_Cell", "--record", "M_Sword");
        Assert.Equal(1u, Header(game).Item2);
    }

    /// <summary>An object that stays under a replaced cell and so under its replaced worldspace is one record that stays.</summary>
    [Fact]
    public void What_stays_is_counted_once()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Ref("B_FarRef"));
        game.Mod("Mine.esm", PluginStyle.Full, b =>
        {
            b.Ref("B_FarRef");
            b.Mod.Worldspaces.Single().SubCells[0].Items[0].Items[0].Temporary.Add(new PlacedObject(b.Mod) { EditorID = "T_Ref", Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")) });
        });
        var stdout = Kept(game, "--record", "B_World", "--with-children");
        Says("from Mine.esm: 1 other record, 1 of them under replaced ones\n", stdout);
        File.Delete(New(game));
        var copied = JsonNode.Parse(Kept(game, "--record", "B_World", "--with-children", "--json"))!["copied"]!.AsArray();
        Assert.Equal(["CELL 1", "REFR 0", "WRLD 1"], copied.Select(c => $"{c!["type"]} {c["staysUnderIt"]}").Order());
    }

    static FormKey Big(uint id) => new(ModKey.FromFileName("Big.esm"), id);
    static readonly FormKey TheQuest = Big(0x900), TheScene = Big(0x901), ThePerk = Big(0x902);

    /// <summary>A quest with two aliases and two stages, a scene with two phases and an action, and a perk with two ranks. The smaller form of each lacks a part,
    /// and its aliases 2, 4 and 5 are others.</summary>
    static (Quest Quest, Scene Scene) Parts(Builder b, bool all)
    {
        var quest = new Quest(TheQuest, StarfieldRelease.Starfield) { EditorID = "G_Quest" };
        quest.Aliases = [.. all ? [new QuestReferenceAlias { ID = 1, Name = "One" }] : Array.Empty<AQuestAlias>(), new QuestLocationAlias { ID = 2, Name = all ? "Two" : "Other" }, new QuestReferenceAlias { ID = 3, Name = "Three" }, new QuestReferenceAlias { ID = 4, Name = all ? "Four" : "Other" },
            new QuestCollectionAlias { Collection = { new CollectionAlias { ID = 6, ReferenceAlias = new QuestReferenceAlias { ID = 5, Name = all ? "Five" : "Other" } } } }];
        quest.Stages.Add(new QuestStage { Index = 10 });
        if (all) quest.Stages.Add(new QuestStage { Index = 20 });
        var scene = new Scene(TheScene, StarfieldRelease.Starfield) { EditorID = "G_Scene", Quest = quest.ToNullableLink<IQuestGetter>(), Phases = [new ScenePhase { Name = "a" }, .. all ? [new ScenePhase { Name = "b" }] : Array.Empty<ScenePhase>()] };
        if (all)
        {
            scene.Actions = [new StartSceneAction { Index = 5 }];
            scene.Actors.Add(new SceneActor { ID = 1 });   // replaced together with the quest, so it isn't named
        }
        quest.Scenes.Add(scene);
        b.Mod.Quests.Add(quest);
        var perk = new Perk(ThePerk, StarfieldRelease.Starfield) { EditorID = "G_Perk" };
        for (var i = 0; i < (all ? 2 : 1); i++) perk.Ranks.Add(new PerkRank());
        b.Mod.Perks.Add(perk);
        return (quest, scene);
    }

    static ConditionFloat If(ConditionData data, CompareOperator by = CompareOperator.EqualTo, float value = 1) => new() { Data = data, CompareOperator = by, ComparisonValue = value };

    static ConditionData On<T>(FormKey record, int number = 0) where T : ConditionData, new()
    {
        var data = new T();
        switch (data)
        {
            case GetStageConditionData s: s.FirstParameter.Link.SetTo(record); break;
            case GetStageDoneConditionData s: s.FirstParameter.Link.SetTo(record); s.SecondParameter = number; break;
            case IsSceneActionCompleteConditionData s: s.FirstParameter.Link.SetTo(record); s.SecondParameter = number; break;
            case GetSceneActionPercentConditionData s: s.FirstParameter.Link.SetTo(record); s.SecondParameter = number; break;
            case GetIsAliasRefConditionData s: s.FirstParameter = number; break;
        }
        return data;
    }

    /// <summary>Each way in which a record names a part of another one by its number. The record of the name is in Mine.esm, which has the larger forms, and the smaller
    /// ones of Mod.esm take their place.</summary>
    static readonly (string Name, string Parts, Action<Builder, Quest, Scene> Make)[] Ways =
    [
        ("script", "alias 1", (b, _, _) => b.Mod.MiscItems.AddNew("script").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [new ScriptEntry { Name = "MyMod:Box", Properties = [new ScriptObjectProperty { Name = "Who", Object = TheQuest.ToLink<IStarfieldMajorRecordGetter>(), Alias = 1 }] }] }),
        ("same", "", (b, _, _) => b.Mod.MiscItems.AddNew("same").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [new ScriptEntry { Name = "MyMod:Box", Properties = [new ScriptObjectProperty { Name = "Who", Object = TheQuest.ToLink<IStarfieldMajorRecordGetter>(), Alias = 3 }] }] }),
        ("other", "alias 4", (b, _, _) => b.Mod.MiscItems.AddNew("other").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [new ScriptEntry { Name = "MyMod:Box", Properties = [new ScriptObjectProperty { Name = "Who", Object = TheQuest.ToLink<IStarfieldMajorRecordGetter>(), Alias = 4 }] }] }),
        ("stage", "stage 20", (b, _, _) => b.Mod.ConstructibleObjects.AddNew("stage").Conditions.Add(If(On<GetStageConditionData>(TheQuest), value: 20))),
        ("after", "", (b, _, _) => b.Mod.ConstructibleObjects.AddNew("after").Conditions.Add(If(On<GetStageConditionData>(TheQuest), CompareOperator.GreaterThanOrEqualTo, 20))),
        ("done", "stage 20", (b, _, _) => b.Mod.ConstructibleObjects.AddNew("done").Conditions.Add(If(On<GetStageDoneConditionData>(TheQuest, 20)))),
        ("complete", "action 5", (b, _, _) => b.Mod.ConstructibleObjects.AddNew("complete").Conditions.Add(If(On<IsSceneActionCompleteConditionData>(TheScene, 5)))),
        ("percent", "action 5", (b, _, _) => b.Mod.ConstructibleObjects.AddNew("percent").Conditions.Add(If(On<GetSceneActionPercentConditionData>(TheScene, 5)))),
        ("recipe", "rank 2", (b, _, _) => b.Mod.ConstructibleObjects.AddNew("recipe").RequiredPerks = [new ConstructibleRequiredPerk { Perk = ThePerk.ToLink<IPerkGetter>(), Rank = 2 }]),
        ("person", "rank 2", (b, _, _) => b.Mod.Npcs.AddNew("person").Perks = [new PerkPlacement { Perk = ThePerk.ToLink<IPerkGetter>(), Rank = 2 }]),
        ("effect", "stage 20", (b, _, _) => b.Mod.Perks.AddNew("effect").Ranks.Add(new PerkRank { Effects = [new PerkQuestEffect { Quest = TheQuest.ToLink<IQuestGetter>(), Stage = 20 }] })),
        ("speech", "stage 20", (b, _, _) => { var s = b.Mod.SpeechChallenges.AddNew("speech"); s.Quest.SetTo(TheQuest); s.QuestStageOnWin = 20; s.QuestStageOnLoss = 10; }),
        ("lost speech", "stage 20", (b, _, _) => { var s = b.Mod.SpeechChallenges.AddNew("lost speech"); s.Quest.SetTo(TheQuest); s.QuestStageOnWin = 10; s.QuestStageOnLoss = 20; }),
        ("package", "alias 1", (b, _, _) => { var p = b.Mod.Packages.AddNew("package"); p.OwnerQuest.SetTo(TheQuest); p.Data[0] = new PackageDataTarget { Target = new PackageTargetAlias { Alias = 1 } }; }),
        ("place", "alias 2", (b, _, _) => { var p = b.Mod.Packages.AddNew("place"); p.OwnerQuest.SetTo(TheQuest); p.Data[0] = new PackageDataLocation { Location = new LocationTargetRadius { Target = new LocationFallback { Type = LocationTargetRadius.LocationType.AliasForLocation, Data = 2 } } }; }),
        ("external", "alias 1, alias 2", (b, _, _) => b.Mod.Quests.AddNew("external").Aliases = [new QuestReferenceAlias { ID = 1, Name = "a", External = new ExternalAliasReference { Quest = TheQuest.ToNullableLink<IQuestGetter>(), AliasID = 1 } },
            new QuestLocationAlias { ID = 2, Name = "b", ExternalAliasLocation = new ExternalAliasLocation { Quest = TheQuest.ToNullableLink<IQuestGetter>(), AliasID = 2 } }]),
        ("line", "alias 1, stage 20", (b, q, _) => Topic(b, q, new DialogResponses(b.Mod) { EditorID = "line", Conditions = [If(On<GetIsAliasRefConditionData>(default, 1)), If(On<GetIsAliasRefConditionData>(default, 1))], SetParentQuestStage = new DialogSetParentQuestStage { OnBegin = -1, OnEnd = 20 } })),
        ("partial topic", "stage 20", (b, q, _) => { Topic(b, q, new DialogResponses(b.Mod) { EditorID = "partial topic", SetParentQuestStage = new DialogSetParentQuestStage { OnBegin = 20, OnEnd = -1 } }); q.DialogTopics[^1].Quest.Clear(); q.DialogTopics[^1].MajorRecordFlagsRaw |= 0x4000; }),
        ("collection", "alias 5", (b, _, _) => b.Mod.MiscItems.AddNew("collection").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [new ScriptEntry { Name = "MyMod:Box", Properties = [new ScriptObjectProperty { Name = "Who", Object = TheQuest.ToLink<IStarfieldMajorRecordGetter>(), Alias = 5 }] }] }),
        ("begin", "stage 20", (b, q, _) => Topic(b, q, new DialogResponses(b.Mod) { EditorID = "begin", SetParentQuestStage = new DialogSetParentQuestStage { OnBegin = 20, OnEnd = -1 } })),
        ("look", "alias 1", (b, q, _) => Topic(b, q, new DialogResponses(b.Mod) { EditorID = "look", Responses = [new DialogResponse { HeadTracking = new HeadTracking { Aliases = [1] } }] })),
        ("actor", "alias 1", (b, q, _) => Scene(b, q, "actor").Actors.Add(new SceneActor { ID = 1 })),
        ("action", "alias 1", (b, q, _) => Scene(b, q, "action").Actions = [new DialogueSceneAction { Index = 1, AliasID = 1 }]),
        ("says", "alias 1", (b, q, _) => Scene(b, q, "says").Actions = [new DialogueSceneAction { Index = 1, AliasID = 3, HNAM = new HeadTracking { Aliases = [1] } }]),
        ("talk", "alias 1", (b, q, _) => Scene(b, q, "talk").Actions = [new PlayerDialogueSceneAction { Index = 1, AliasID = 3, DialogueTargetActor = 1 }]),
        ("talk look", "alias 1", (b, q, _) => Scene(b, q, "talk look").Actions = [new PlayerDialogueSceneAction { Index = 1, AliasID = 3, HNAM = new HeadTracking { Aliases = [1] } }]),
        ("choice", "phase 1", (b, q, _) => Scene(b, q, "choice").Actions = [new PlayerDialogueSceneAction { Index = 1, AliasID = 3, DialogueList = [new() { StartScene = TheScene.ToNullableLink<ISceneGetter>(), PhaseIndex = 1 }] }]),
        ("start", "phase 1", (b, q, _) => Scene(b, q, "start").Actions = [new StartSceneAction { Index = 1, StartScenes = [new() { LCEPScene = TheScene.ToNullableLink<ISceneGetter>(), INTTPhaseIndex = 1 }] }]),
        ("active", "phase 1", (b, q, _) => Scene(b, q, "active").Actions = [new StartSceneAction { Index = 1, StartScenes = [new() { STSCScene = TheScene.ToNullableLink<ISceneGetter>(), ACTVPhaseIndex = 1 }] }]),
        ("scene end", "stage 20", (b, q, _) => Scene(b, q, "scene end").SetParentQuestStage = new SceneSetParentQuestStage { OnBegin = -1, OnEnd = 20 }),
        ("phase begin", "stage 20", (b, q, _) => Scene(b, q, "phase begin").Phases!.Add(new ScenePhase { Name = "x", PhaseSetParentQuestStage = new SceneSetParentQuestStage { OnBegin = 20, OnEnd = -1 } })),
    ];

    static void Topic(Builder b, Quest quest, DialogResponses line)
    {
        var topic = new DialogTopic(b.Mod) { EditorID = "of " + line.EditorID, Quest = quest.ToLink<IQuestGetter>() };
        topic.Responses.Add(line);
        EditRemoveTests.ListLines(topic);
        quest.DialogTopics.Add(topic);
    }

    static Scene Scene(Builder b, Quest quest, string name)
    {
        var scene = new Scene(b.Mod) { EditorID = name, Quest = quest.ToNullableLink<IQuestGetter>(), Phases = [] };
        quest.Scenes.Add(scene);
        return scene;
    }

    static Game Named(bool partial = false)
    {
        var game = new Game();
        game.Mod("Big.esm", PluginStyle.Full, b => Parts(b, true));
        game.Mod("Mod.esm", PluginStyle.Full, b => { if (Parts(b, false).Quest is var q && partial) q.MajorRecordFlagsRaw |= 0x4000; }, ["Big.esm"]);
        game.Mod("Mine.esm", PluginStyle.Full, b =>
        {
            var (quest, scene) = Parts(b, true);
            foreach (var (_, _, make) in Ways) make(b, quest, scene);
        }, ["Big.esm"]);
        return game;
    }

    /// <summary>The records are replaced, as asked, and each other record that names a lost part is named with that part.</summary>
    [Fact]
    public void Records_that_name_a_lost_part_by_number_are_named()
    {
        using var game = Named();
        string[] args = ["--record", "G_Quest", "--record", "G_Scene", "--record", "G_Perk"];
        var copied = JsonNode.Parse(Kept(game, [.. args, "--json"]))!["copied"]!.AsArray();
        var named = copied.SelectMany(c => c!["namedByNumber"]!.AsArray()).GroupBy(n => (string)n!["editorId"]!).ToDictionary(g => g.Key, g => string.Join(", ", g.SelectMany(n => n!["parts"]!.AsArray()).Select(p => (string)p!).Order()));
        Assert.Equal(Ways.Where(w => w.Parts != "").Select(w => $"{w.Name}: {w.Parts}").Order(), named.Select(n => $"{n.Key}: {n.Value}").Order());
        File.Delete(New(game));
        var stdout = Kept(game, args);
        Says("WARNING: PERK G_Perk [000902:Big.esm] is Mod.esm's version now, and 2 records of Mine.esm name a part by a number that this version doesn't have, or has for another part: ", stdout);
        Says("COBJ recipe [", stdout);
        Says("] (rank 2)", stdout);
        Says("(3 in all, each in the input too but 3 that a WARNING names)", stdout);   // the scenes actor, action and talk
    }

    /// <summary>The warning names 20 records and counts the others; --json has every one.</summary>
    [Fact]
    public void A_long_list_of_records_that_name_a_part_is_cut()
    {
        using var game = new Game();
        game.Mod("Big.esm", PluginStyle.Full, b => Parts(b, true));
        game.Mod("Mod.esm", PluginStyle.Full, b => Parts(b, false), ["Big.esm"]);
        game.Mod("Mine.esm", PluginStyle.Full, b =>
        {
            Parts(b, true);
            for (var i = 0; i < 21; i++) b.Mod.ConstructibleObjects.AddNew("recipe" + i).RequiredPerks = [new ConstructibleRequiredPerk { Perk = ThePerk.ToLink<IPerkGetter>(), Rank = 2 }];
        }, ["Big.esm"]);
        Says("; and 1 more, which --json and --log name. Give them another number", Kept(game, "--record", "G_Perk"));
        File.Delete(New(game));
        Assert.Equal(21, JsonNode.Parse(Kept(game, "--record", "G_Perk", "--json"))!["copied"]![0]!["namedByNumber"]!.AsArray().Count);
    }

    /// <summary>The check proof passes over an ERROR about a scene only when the warning names the same alias of the same quest.</summary>
    [Theory]
    [InlineData(1, "000900", true)]
    [InlineData(2, "000900", false)]
    [InlineData(1, "000904", false)]
    public void Only_an_error_that_the_warning_covers_is_passed_over(int alias, string quest, bool covered)
    {
        var copy = new CopiedRecord(TheQuest, default, "the quest", null, false, "G_Quest", null, true);
        copy.Lost.Add(new("SCEN", "G_Scene", TheScene, ["alias 1"]));
        Assert.Equal(covered, CopyReplace.IsLost($"scenes: G_Scene [SCEN:000901:Big.esm]: actor slot uses alias {alias}, which its quest G_Quest [QUST:{quest}:Big.esm] doesn't have", [copy], k => k));
    }

    /// <summary>A record of the target gets the new file's name also when the target's extension is in capital letters.</summary>
    [Theory]
    [InlineData("Mine.esm")]
    [InlineData("Mine.ESM")]
    public void A_record_of_the_target_gets_the_new_files_name(string target)
    {
        var key = new FormKey(ModKey.FromFileName(target), 0x800);
        Assert.Equal(new FormKey(ModKey.FromFileName("New.esm"), 0x800), CopyReplace.InNew(key, target, "New.esm"));
        Assert.Equal(TheQuest, CopyReplace.InNew(TheQuest, target, "New.esm"));
    }

    /// <summary>A partial form of the quest has the aliases and stages of its master's version too, so only the aliases that it has itself under the same numbers are others.</summary>
    [Fact]
    public void A_partial_form_keeps_the_parts_of_its_master()
    {
        using var game = Named(partial: true);
        var quest = JsonNode.Parse(Kept(game, "--record", "G_Quest", "--json"))!["copied"]![0]!;
        Assert.Equal(["collection: alias 5", "external: alias 2", "other: alias 4", "place: alias 2"], quest["namedByNumber"]!.AsArray().Select(n => $"{n!["editorId"]}: {string.Join(", ", n["parts"]!.AsArray())}").Order());
    }

    /// <summary>A partial form has the parts of the last full version among the masters, in the target's old version as in the new one.</summary>
    /// <param name="later">the aliases in a later master than the quest's own; null for no such master</param>
    /// <param name="mine">those in the target's version; null for a partial form with none</param>
    [Theory]
    [InlineData(new[] { 1 }, null, null, new int[0], 1, true)]
    [InlineData(new[] { 1 }, new[] { 1, 2 }, new[] { 1, 2 }, null, 2, false)]
    [InlineData(new[] { 1, 2 }, new[] { 2 }, new[] { 1, 2 }, null, 1, true)]
    public void A_partial_form_has_the_parts_of_the_last_full_version(int[] big, int[]? later, int[]? mine, int[]? mod, int uses, bool named)
    {
        using var game = new Game();
        static void Quest(Builder b, int[]? aliases)
        {
            var quest = new Quest(TheQuest, StarfieldRelease.Starfield) { EditorID = "G_Quest", Aliases = [.. (aliases ?? []).Select(n => new QuestReferenceAlias { ID = (uint)n, Name = $"A{n}" })] };
            if (aliases == null) quest.MajorRecordFlagsRaw |= 0x4000;
            b.Mod.Quests.Add(quest);
        }
        game.Mod("Big.esm", PluginStyle.Full, b => Quest(b, big));
        if (later != null) game.Mod("Later.esm", PluginStyle.Full, b => Quest(b, later), ["Big.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b => Quest(b, mod), ["Big.esm"]);
        game.Mod("Mine.esm", PluginStyle.Full, b =>
        {
            Quest(b, mine);
            b.Mod.MiscItems.AddNew("T_Box").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [new ScriptEntry { Name = "MyMod:Box", Properties = [new ScriptObjectProperty { Name = "Who", Object = TheQuest.ToLink<IStarfieldMajorRecordGetter>(), Alias = (short)uses }] }] };
        }, later != null ? ["Big.esm", "Later.esm"] : ["Big.esm"]);
        var quest = JsonNode.Parse(Kept(game, "--record", "G_Quest", "--json"))!["copied"]![0]!;
        Assert.Equal(named ? [$"T_Box: alias {uses}"] : [], (quest["namedByNumber"]?.AsArray() ?? []).Select(n => $"{n!["editorId"]}: {string.Join(", ", n["parts"]!.AsArray())}"));
    }

    /// <summary>The list of the replaced topic is the other plugin's, and the target's own line under it isn't in it.</summary>
    [Fact]
    public void A_line_that_a_replaced_topic_doesnt_list_is_named()
    {
        using var game = new Game();
        static FormKey Q(uint id) => new(ModKey.FromFileName("Quest.esm"), id);
        static void Talk(Builder b, string name, bool own)
        {
            var q = new Quest(Q(0x900), StarfieldRelease.Starfield) { EditorID = "Q_Quest" };
            var t = new DialogTopic(Q(0x901), StarfieldRelease.Starfield) { EditorID = "Q_Topic", Quest = q.ToLink<IQuestGetter>(), Name = name };
            t.Responses.Add(new DialogResponses(Q(0x902), StarfieldRelease.Starfield) { EditorID = "Q_Line" });
            if (own) t.Responses.Add(new DialogResponses(b.Mod) { EditorID = "T_Line" });
            EditRemoveTests.ListLines(t);
            q.DialogTopics.Add(t);
            b.Mod.Quests.Add(q);
        }
        game.Mod("Quest.esm", PluginStyle.Full, b => Talk(b, "a", false));
        game.Mod("Mod.esm", PluginStyle.Full, b => Talk(b, "b", false), ["Quest.esm"]);
        game.Mod("Mine.esm", PluginStyle.Full, b => Talk(b, "c", true), ["Quest.esm"]);
        var stdout = Kept(game, "--record", "Q_Topic");
        Says("WARNING: DIAL Q_Topic [000901:Quest.esm] doesn't list a line of Mine.esm under it (INFO T_Line [000800:New.esm]), because copy leaves its list as the other plugin has it, so the game may not play it: add it to", stdout);
        // the command of the warning, with the line as the warning names it
        var edit = ExeTests.RunSplit(["edit", New(game), "--data", game.Data, "--out", Path.Combine(game.Dir, "Listed.esm"), "--type", "DIAL", "--where", "FormKey = 000901:Quest.esm",
            "--add-row", "TopicInfoList", "--set", "TopicInfoList[last]=000800:New.esm"]);
        Assert.True(edit.Code == 0, edit.Stdout + edit.Stderr);
        File.Delete(New(game));
        Says("doesn't list a line of Mine.esm under it", Kept(game, "--record", "Q_Topic", "--with-children"));
        // a line of the other plugin that its own list lacks is named with them
        File.Delete(New(game));
        game.Mod("Mod.esm", PluginStyle.Full, b => { Talk(b, "b", false); b.Mod.Quests.Single().DialogTopics[0].Responses.Add(new DialogResponses(Q(0x903), StarfieldRelease.Starfield) { EditorID = "Q_Second" }); }, ["Quest.esm"]);
        Says("doesn't list 2 lines copied or left under it (INFO Q_Second [000903:Quest.esm], INFO T_Line [000800:New.esm])", Kept(game, "--record", "Q_Topic", "--with-children"));
    }

    /// <summary>A write that goes wrong in a replaced record, or in the lists a worldspace keeps, is found.</summary>
    [Theory]
    [InlineData("B_Misc", "copies", "MISC B_Misc [000800:Base.esm]'s DATA field differs from the original in more than the numbers of its links")]
    [InlineData("T_Misc", "diff", "MISC T_Misc [000802:Mine.esm] changed in Value, and no copied record touches it")]
    public void A_bad_write_is_not_kept(string record, string proof, string reason)
    {
        using var game = Both(["Small2.esm", "Mod.esm"]);
        Bad(game, record, "DATA", proof, reason, "--record", "B_Misc");
    }

    static void Bad(Game game, string record, string field, string proof, string reason, params string[] rest)
    {
        EditProof.CorruptForTest = bytes =>
        {
            var path = Path.Combine(game.Dir, "bad.esm");
            File.WriteAllBytes(path, bytes);
            var raw = RawPlugin.Read(path);
            var r = raw.Records().Single(r => PatchLinksTests.Edid(r) == record);
            var fields = r.Subrecords();
            var data = fields.First(f => f.Sig == field).Data;
            if (field == "RNAM") data[11]--; else data[0]++;   // the number in RNAM as it was before the new master
            raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r.WithSubrecords(fields) });
            raw.Write(path);
            return File.ReadAllBytes(path);
        };
        try
        {
            using var stdout = new StringWriter();
            var code = CopyCommand.Run(Args(game, ["--into", Mine(game), "--overwrite", .. rest]), "0", "", stdout, TextWriter.Null);
            Assert.True(code == 1, stdout.ToString());
            Says($"proof {proof}: FAILED: {reason}", stdout.ToString());
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>A wrong count of interior cells in the target's header, as in a real mod, stays as it is: no cell comes or goes.</summary>
    [Fact]
    public void A_wrong_count_of_cells_stays_as_it_is()
    {
        using var game = Both(["Small2.esm", "Mod.esm"]);
        var bytes = File.ReadAllBytes(Mine(game));
        bytes[bytes.AsSpan().IndexOf("INCC"u8) + 6] = 9;
        File.WriteAllBytes(Mine(game), bytes);
        Kept(game, "--record", "B_Misc");
        Assert.Equal(9u, Header(game).Interiors);
        File.Delete(New(game));
        Kept(game, "--record", "B_Misc", "--record", "M_Sword");   // a record more: the count is put right, as without the option
        Assert.Equal(0u, Header(game).Interiors);
    }

    /// <summary>A later master adds fields to the record, and the other plugin's version is an older one without them: it is what the user asked for, and is said, also when
    /// the other plugin has that later master and lacks the fields itself.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_older_version_than_a_masters_is_named(bool knows)
    {
        using var game = new Game();
        static void Tagged(Builder b) { var m = b.Top<MiscItem>("B_Misc"); m.Keywords = [Keyword("000801:Base.esm")]; m.Value = 3; }
        game.Mod("Later.esm", PluginStyle.Full, Tagged);
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Top<MiscItem>("B_Misc").Value = 4, knows ? ["Later.esm"] : null);
        game.Mod("Mine.esm", PluginStyle.Full, b => { b.Fill(1); Tagged(b); }, ["Later.esm"]);
        Says("WARNING: MISC B_Misc [000800:Base.esm] is Mod.esm's version now, which lacks fields that the version of Later.esm has: KSIZ, KWDA. If that isn't on purpose, copy the record from Later.esm.", Kept(game, "--record", "B_Misc", "--log", Path.Combine(game.Dir, "log.txt")));
        Assert.Contains(", all in the input too but 1 that a WARNING names)", File.ReadAllText(Path.Combine(game.Dir, "log.txt")));
        File.Delete(New(game));
        var (code, stdout, _) = ExeTests.RunSplit("copy", Path.Combine(game.Data, "Later.esm"), "--data", game.Data, "--out", New(game), "--into", Mine(game), "--overwrite", "--record", "B_Misc");   // the advice
        Assert.True(code == 0 && !stdout.Contains("WARNING"), stdout);
    }

    /// <summary>The same holds for a record that is only copied: a child that the --into plugin doesn't hold, and a record copied without --overwrite. Many of them are
    /// named in one warning, up to 20.</summary>
    [Fact]
    public void An_older_version_that_is_only_copied_is_named()
    {
        using var game = new Game();
        game.Mod("Later.esm", PluginStyle.Full, b =>
        {
            b.Ref().Comments = "Later";
            b.Top<MiscItem>("B_Misc").Keywords = [Keyword("000801:Base.esm")];
        });
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Ref().Scale = 2; b.Top<MiscItem>("B_Misc").Value = 4; });
        game.Mod("Mine.esm", PluginStyle.Full, b => { b.Ref(); var cell = Room(b); cell.Temporary.Clear(); cell.Name = "Mine"; }, ["Later.esm"]);
        Says("WARNING: REFR B_Ref [00080B:Base.esm] is Mod.esm's version now, which lacks fields that the version of Later.esm has: ", Kept(game, "--record", "B_Cell", "--with-children"));
        File.Delete(New(game));
        var (code, stdout, stderr) = Copy(game, "--into", Mine(game), "--record", "B_Misc", "--record", "B_Ref");   // without the option
        Assert.True(code == 0, stdout + stderr);
        Says("WARNING: 2 records are Mod.esm's versions now, which lack fields that the versions of Later.esm have: MISC B_Misc [000800:Base.esm] (KSIZ, KWDA); REFR B_Ref [", stdout);
        Says(". If that isn't on purpose, copy the records from Later.esm.\n", stdout);
    }

    [Fact]
    public void A_long_list_of_older_versions_is_cut()
    {
        using var game = new Game();
        FormKey Of(int i) => new(ModKey.FromFileName("Many.esm"), (uint)(0x800 + i));
        void Items(Builder b, bool tagged)
        {
            for (var i = 0; i < 21; i++) b.Mod.MiscItems.Add(new MiscItem(Of(i), StarfieldRelease.Starfield) { EditorID = $"Many_{i}", Keywords = tagged ? [Keyword("000801:Base.esm")] : null });
        }
        game.Mod("Many.esm", PluginStyle.Full, b => Items(b, false));
        game.Mod("Later.esm", PluginStyle.Full, b => Items(b, true), ["Many.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b => Items(b, false), ["Many.esm"]);
        game.Mod("Mine.esm", PluginStyle.Full, b => b.Fill(1), ["Many.esm", "Later.esm"]);
        var log = Path.Combine(game.Dir, "log.txt");
        Says("(KSIZ, KWDA); and 1 more, which --log names. If that isn't on purpose, copy the records from Later.esm.", Kept(game, [.. Enumerable.Range(0, 21).SelectMany(i => new[] { "--record", $"Many_{i}" }), "--log", log]));
        Assert.Equal(21, File.ReadAllLines(log).Count(l => l.Contains(" lacks fields that the version of Later.esm has: KSIZ, KWDA")));
    }

    /// <summary>An old fault of the target isn't a new one, and the donor isn't checked for it: as Starfield.esm that would take many minutes.</summary>
    [Fact]
    public void An_old_fault_of_the_target_is_known_without_the_donor()
    {
        using var game = new Game();
        static void Lost(Builder b, string name) => b.Mod.MiscItems.AddNew(name).Keywords = [Keyword("000FFF:Base.esm")];
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Top<MiscItem>("B_Misc").Value = 4; Lost(b, "M_Lost"); });
        game.Mod("Mine.esm", PluginStyle.Full, b => { b.Top<MiscItem>("B_Misc").Value = 5; Lost(b, "T_Lost"); });
        var log = Path.Combine(game.Dir, "log.txt");
        Says("no new ERROR (1 in all", Kept(game, "--record", "B_Misc", "--log", log));
        Assert.DoesNotContain("M_Lost", File.ReadAllText(log));
    }
}
