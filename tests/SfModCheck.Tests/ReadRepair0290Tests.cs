// sf-mod-check 0.29.0 (PMTW6 step 2): two layouts the Creation Kit never writes, which Mutagen 0.54.4 can't read: a
// BGSStoredTraversals_Component (BFCB) with no STRD field after it, and interior CELL records straight in the top CELL
// group, outside any block group. Before 0.29.0 either one made `check` say CANNOT CHECK and stopped `summary` and
// `triage` part way. Now Mutagen reads a repaired copy in memory, and each command gives one WARNING (triage: LOOK)
// per kind naming the records. All plugins are made up and broken on purpose here.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.Bytes;

namespace SfModCheck.Tests;

public class ReadRepair0290Tests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Game\Data\Starfield.esm (made up): keyword S_A. Mod\Mod.esm (full, master Starfield.esm): keyword M_Kw,
    /// static M_Stat, ship M_Ship (a GBFM with a stored-traversals component, then a keyword component naming M_Kw),
    /// interior cells M_Room and M_Loose (each with one placed M_Stat), and a form list M_List naming M_Ship, M_Loose
    /// and S_A. noStrd cuts the STRD field after M_Ship's stored-traversals BFCB; loose moves M_Loose and its child
    /// group out of the block group, straight into the CELL group (after the block, as in the real case).</summary>
    sealed class Set : Sandbox
    {
        public readonly string Game, Data, ModDir, Mod;
        public readonly uint Ship, Loose;

        public Set(bool noStrd, bool loose)
        {
            Game = Sub("game");
            Data = Sub(Path.Combine("game", "Data"));
            ModDir = Sub("mod");
            var s = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
            s.Keywords.AddNew("S_A");
            using (var g = new GameData(Data)) PluginWriter.Write(s, Data, g, NoGap);
            using (var g = new GameData(Data))
            {
                var sf = g.Open("Starfield.esm");
                var m = Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod");
                var kw = m.Keywords.AddNew("M_Kw");
                var stat = m.Statics.AddNew("M_Stat");
                var ship = m.GenericBaseForms.AddNew("M_Ship");
                ship.Components.Add(new StoredTraversalsComponent());
                ship.Components.Add(new KeywordFormComponent { Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { kw.ToLink<IKeywordGetter>() } });
                var room = new Cell(m) { EditorID = "M_Room", Flags = Cell.Flag.IsInteriorCell };
                room.Temporary.Add(new PlacedObject(m) { Base = stat.ToLink<IPlaceableObjectGetter>() });
                var lc = new Cell(m) { EditorID = "M_Loose", Flags = Cell.Flag.IsInteriorCell };
                lc.Temporary.Add(new PlacedObject(m) { Base = stat.ToLink<IPlaceableObjectGetter>() });
                m.Cells.Add(new CellBlock
                {
                    BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
                    SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { room, lc } } },
                });
                var list = m.FormLists.AddNew("M_List");
                list.Items.Add(ship.ToLink<IStarfieldMajorRecordGetter>());
                list.Items.Add(lc.ToLink<IStarfieldMajorRecordGetter>());
                list.Items.Add(sf.Keywords.First().ToLink<IStarfieldMajorRecordGetter>());   // makes Starfield.esm a master
                PluginWriter.Write(m, ModDir, g, NoGap);
            }
            Mod = Path.Combine(ModDir, "Mod.esm");
            var b = File.ReadAllBytes(Mod);
            Ship = U32(b, Items(b).Single(i => i.Sig == "GBFM").Off + 12);
            Loose = U32(b, Cells(b).Single(c => EditorId(b, c.Start) == "M_Loose").Start + 12);
            if (noStrd) b = CutStrd(b);
            if (loose) b = MoveOut(b, Loose);
            File.WriteAllBytes(Mod, b);
        }
    }

    static string? EditorId(byte[] b, long rec) =>
        Subrecords.Parse(b.AsSpan((int)rec + 24, (int)U32(b, rec + 4)), out _).Where(f => f.Type == "EDID")
            .Select(f => Encoding.ASCII.GetString(f.Data).TrimEnd('\0')).FirstOrDefault();

    /// <summary>Removes the 8-byte STRD after the GBFM's stored-traversals BFCB (record and group sizes fixed).</summary>
    static byte[] CutStrd(byte[] b)
    {
        var rec = Items(b).Single(i => i.Sig == "GBFM");
        var size = (int)U32(b, rec.Off + 4);
        var body = b.AsSpan((int)rec.Off + 24, size);
        var name = Encoding.ASCII.GetBytes("BGSStoredTraversals_Component");
        var at = body.IndexOf(name);
        Assert.True(at > 6, "the ship has a stored-traversals component");
        var strd = at + name.Length + 1;   // after the BFCB's text and its NUL
        Assert.Equal("STRD", Encoding.ASCII.GetString(body.Slice(strd, 4)));
        Assert.Equal(8, BitConverter.ToUInt16(body.Slice(strd + 4, 2)));   // Mutagen writes the empty lists as two zero counts
        var cut = (int)rec.Off + 24 + strd;
        var outB = b[..cut].Concat(b[(cut + 14)..]).ToArray();
        SetU32(outB, rec.Off + 4, (uint)(size - 14));
        foreach (var g in rec.Parents) SetU32(outB, g + 4, U32(outB, g + 4) - 14);
        return outB;
    }

    /// <summary>The interior cells in the top CELL group: each CELL record with the child group after it.</summary>
    static List<(long Start, long End)> Cells(byte[] b)
    {
        var top = Items(b).Single(i => i.Group && i.GroupType == 0 && Encoding.ASCII.GetString(b, (int)i.Off + 8, 4) == "CELL");
        var units = new List<(long, long)>();
        foreach (var i in Items(b).Where(i => i.Parents.Count == 3 && i.Parents[0] == top.Off))
        {
            var end = i.Group ? i.Off + U32(b, i.Off + 4) : i.Off + 24 + U32(b, i.Off + 4);
            if (!i.Group) units.Add((i.Off, end));
            else units[^1] = (units[^1].Item1, end);
        }
        return units;
    }

    /// <summary>Writes the CELL group again: one block and sub-block with every cell but the one named, then that cell
    /// and its child group straight in the CELL group.</summary>
    static byte[] MoveOut(byte[] b, uint cell)
    {
        var top = Items(b).Single(i => i.Group && i.GroupType == 0 && Encoding.ASCII.GetString(b, (int)i.Off + 8, 4) == "CELL");
        var block = Items(b).First(i => i.Group && i.GroupType == 2);
        var sub = Items(b).First(i => i.Group && i.GroupType == 3);
        var units = Cells(b);
        byte[] Bytes((long Start, long End) u) => b[(int)u.Start..(int)u.End];
        var kept = units.Where(u => U32(b, u.Start + 12) != cell).SelectMany(Bytes).ToArray();
        var moved = units.Where(u => U32(b, u.Start + 12) == cell).SelectMany(Bytes).ToArray();
        Assert.NotEmpty(moved);
        var subH = b[(int)sub.Off..(int)(sub.Off + 24)];
        SetU32(subH, 4, (uint)(24 + kept.Length));
        var blockH = b[(int)block.Off..(int)(block.Off + 24)];
        SetU32(blockH, 4, (uint)(48 + kept.Length));
        var topH = b[(int)top.Off..(int)(top.Off + 24)];
        SetU32(topH, 4, (uint)(72 + kept.Length + moved.Length));
        var topEnd = top.Off + U32(b, top.Off + 4);
        return b[..(int)top.Off].Concat(topH).Concat(blockH).Concat(subH).Concat(kept).Concat(moved).Concat(b[(int)topEnd..]).ToArray();
    }

    static List<string> Lines(string s) => s.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

    string NoStrdText(Set s) => $"1 record (GBFM {s.Ship:X8} M_Ship) has a BGSStoredTraversals_Component with no STRD field";
    string LooseText(Set s) => $"1 interior cell (CELL {s.Loose:X8} M_Loose) sits straight in the CELL group, outside any block group";

    [Fact]
    public void Check_reads_a_stored_traversals_component_with_no_STRD_as_empty_and_warns()
    {
        using var s = new Set(noStrd: true, loose: false);
        var (code, stdout, stderr) = ExeTests.RunSplit("check", s.Mod, "--data", s.Data, "--no-assets");
        var all = stdout + stderr;
        Assert.DoesNotContain("CANNOT CHECK", all);
        Assert.DoesNotContain("ERROR", all);
        var w = Assert.Single(Lines(all), l => l.StartsWith("WARNING [read]"));
        Assert.Contains(NoStrdText(s), w);
        Assert.Contains("read it as an empty list", w);
        Assert.Contains("not proven", w);
        Assert.True(code == 0, all);
    }

    [Fact]
    public void Check_reads_an_interior_cell_outside_a_block_group_and_warns()
    {
        using var s = new Set(noStrd: false, loose: true);
        var (_, stdout, stderr) = ExeTests.RunSplit("check", s.Mod, "--data", s.Data, "--no-assets");
        var all = stdout + stderr;
        var result = ExeTests.ResultLine(all);
        Assert.DoesNotContain("CANNOT CHECK", result);
        Assert.Contains(" links", result);
        var w = Assert.Single(Lines(all), l => l.StartsWith("WARNING [read]"));
        Assert.Contains(LooseText(s), w);
        Assert.DoesNotContain("doesn't exist", all);   // M_List's link to M_Loose is found
    }

    [Fact]
    public void Summary_finishes_with_one_warning_per_kind_in_text_and_json()
    {
        using var s = new Set(noStrd: true, loose: true);
        var (code, stdout, stderr) = ExeTests.RunSplit("summary", s.Mod, "--data", s.Data);
        var all = stdout + stderr;
        Assert.True(code == 0, all);
        var lines = Lines(stdout);
        Assert.DoesNotContain(lines, l => l.StartsWith("  not read:"));
        Assert.Contains(lines, l => l.StartsWith("  WARNING: " + NoStrdText(s)));
        Assert.Contains(lines, l => l.StartsWith("  WARNING: " + LooseText(s)));
        Assert.StartsWith("RESULT: Mod.esm: ", ExeTests.ResultLine(stdout));

        var (cj, oj, ej) = ExeTests.RunSplit("summary", s.Mod, "--data", s.Data, "--json");
        Assert.True(cj == 0, oj + ej);
        var p = JsonDocument.Parse(oj).RootElement.GetProperty("plugins")[0];
        var warnings = p.GetProperty("readWarnings").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.StartsWith(NoStrdText(s), warnings[0]);
        Assert.StartsWith(LooseText(s), warnings[1]);
        Assert.Empty(p.GetProperty("unread").EnumerateArray());
    }

    [Fact]
    public void Triage_finishes_with_a_look_line_per_kind()
    {
        using var s = new Set(noStrd: true, loose: true);
        var out_ = Path.Combine(s.Dir, "triage");
        var (code, stdout, stderr) = ExeTests.RunSplit("triage", s.ModDir, "--game", s.Game, "--out", out_, "--quiet");
        Assert.True(code == 0, stdout + stderr);
        var text = File.ReadAllText(Path.Combine(out_, "mod-triage.txt"));
        Assert.DoesNotContain("stopped early", text);
        Assert.DoesNotContain("not read", text);
        Assert.Contains(NoStrdText(s), text);
        Assert.Contains(LooseText(s), text);
        Assert.DoesNotContain("left out of the comparison", text);
    }

    [Fact]
    public void The_repaired_copy_reads_like_the_plugin_before_it_was_broken_and_the_file_is_not_changed()
    {
        using var s = new Set(noStrd: true, loose: true);
        var before = SHA256.HashData(File.ReadAllBytes(s.Mod));
        using var g = new GameData(s.Data);
        g.Open("Starfield.esm");
        using (var mod = ReadRepair.Open(s.Mod, g.ReadParams(), out var warnings))
        {
            Assert.Equal(2, warnings.Count);
            var ship = mod.GenericBaseForms.Single();
            Assert.Equal(2, ship.Components.Count);
            var st = Assert.IsAssignableFrom<IStoredTraversalsComponentGetter>(ship.Components[0]);
            Assert.Empty(st.Traversals);
            Assert.Empty(st.ActivatorTraversals);
            var kw = Assert.IsAssignableFrom<IKeywordFormComponentGetter>(ship.Components[1]);
            Assert.Equal("M_Kw", mod.Keywords.Single(k => k.FormKey == kw.Keywords!.Single().FormKey).EditorID);
            var cells = mod.Cells.SelectMany(bl => bl.SubBlocks).SelectMany(sb => sb.Cells).ToList();
            Assert.Equal(new[] { "M_Loose", "M_Room" }, cells.Select(c => c.EditorID).Order(StringComparer.Ordinal).ToArray());
            Assert.All(cells, c => Assert.Single(c.Temporary));
        }
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(s.Mod)));
    }

    /// <summary>Mutagen reads any group in the CELL group as a block, whatever its type: a plugin it wrote with no
    /// GroupType set (type 0 there) reads fine, so the scan must leave it alone (first try of the scan called it loose).</summary>
    [Fact]
    public void Blocks_written_with_group_type_0_are_not_loose()
    {
        using var t = new Sandbox();
        var data = t.Sub("data");
        var m = Plugin.New("Zero.esm", PluginStyle.Full, "test", "made-up mod");
        var c = new Cell(m) { EditorID = "Z_Room", Flags = Cell.Flag.IsInteriorCell };
        c.Temporary.Add(new PlacedObject(m) { Base = m.Statics.AddNew("Z_Stat").ToLink<IPlaceableObjectGetter>() });
        m.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { c } } } });
        using (var g = new GameData(data)) PluginWriter.Write(m, data, g, NoGap);
        var path = Path.Combine(data, "Zero.esm");
        var b = File.ReadAllBytes(path);
        Assert.Contains(Items(b), i => i.Group && i.GroupType == 0 && i.Parents.Count == 1);   // the block, type 0
        var plan = ReadRepair.Scan(path)!;
        Assert.Empty(plan.LooseCells);
        Assert.False(plan.Any);
    }

    [Fact]
    public void A_plugin_with_neither_layout_is_opened_from_its_path_with_no_warning()
    {
        using var s = new Set(noStrd: false, loose: false);
        Assert.False(ReadRepair.Scan(s.Mod)!.Any);
        using var g = new GameData(s.Data);
        g.Open("Starfield.esm");
        using var mod = ReadRepair.Open(s.Mod, g.ReadParams(), out var warnings);
        Assert.Empty(warnings);
        Assert.Equal(2, mod.GenericBaseForms.Single().Components.Count);
    }
}
