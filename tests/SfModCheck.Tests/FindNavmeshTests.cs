// sf-mod-check find --navmesh (0.31.0, next step 10 part 2) on made-up plugins and made-up bytes: a navmesh's NVNM and a
// navmesh info map's NVMI entries read raw, in a load order and in a --plugin listing, text and JSON; values only when a
// subrecord fits the known layout to its last byte; no coordinates or raw bytes printed. The made-up plugins are written
// by Mutagen 0.54.4, so the NVNM test also checks that its writer and the xEdit layout agree up to the grid bounds. Each
// fails on 0.30.0, where --navmesh is an unknown option and Navmeshes doesn't exist.
using System.Buffers.Binary;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class FindNavmeshTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>NvBase.esm (full, no masters): interior cell NV_Cell with navmesh NV_Navm (3 vertices, 1 triangle, an edge
    /// link to itself, a door link to a made-up door 000900, a 1 x 1 grid), misc item NV_Misc, and navmesh info map
    /// NV_Navi (version 17) with three entries for NV_Navm: one interior entry with one traversal, one exterior entry
    /// with island data (2 triangles, 3 vertices) in made-up world 000A00 at grid X 3, Y -2, and one whose island byte is
    /// 2 (doesn't fit).</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data, PluginsTxt, BasePath;
        public readonly FormKey Navm, Navi, Cell;

        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("NvBase.esm", PluginStyle.Full, "test", "made-up navmeshes");
            var cell = new Cell(b) { EditorID = "NV_Cell" };
            Cell = cell.FormKey;
            var navm = new NavigationMesh(b) { EditorID = "NV_Navm" };
            Navm = navm.FormKey;
            var door = new FormKey(b.ModKey, 0x900);
            navm.NavmeshGeometry = new NavmeshGeometry
            {
                Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell.FormKey) },
                Vertices = new ExtendedList<NavmeshVertex>
                {
                    new() { Point = new P3Float(0, 0, 0) }, new() { Point = new P3Float(1, 0, 0) }, new() { Point = new P3Float(0, 1, 0) },
                },
                Triangles = new ExtendedList<NavmeshTriangle> { new() { Vertices = new P3Int16(0, 1, 2), EdgeLink_0_1 = -1, EdgeLink_1_2 = -1, EdgeLink_2_0 = 0 } },
                EdgeLinks = new ExtendedList<EdgeLink> { new() { Mesh = new FormLink<INavigationMeshGetter>(navm.FormKey), TriangleIndex = 0 } },
                DoorTriangles = new ExtendedList<DoorTriangle> { new() { TriangleBeforeDoor = 0, Door = new FormLink<IPlacedObjectGetter>(door) } },
                GridSize = 1,
                // Mutagen 0.54.4 writes the grid cells as plain 16-bit values with no counts, so the one cell is given
                // as the xEdit layout's bytes (count 1 as two values, then triangle 0); its Unknown3 is the 4 end bytes
                GridArrays = new ExtendedList<NavmeshGridArray> { new() { GridCell = new ExtendedList<short> { 1, 0, 0 } } },
            };
            cell.NavigationMeshes.Add(navm);
            b.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
            b.MiscItems.AddNew("NV_Misc");
            var navi = b.NavigationMeshInfoMaps.AddNew("NV_Navi");
            Navi = navi.FormKey;
            navi.NavMeshVersion = 17;
            navi.PreferredPathing = new PreferredPathing
            {
                NavmeshSets = new ExtendedList<NavmeshSet> { new() { Navmeshes = new ExtendedList<IFormLinkGetter<INavigationMeshGetter>> { navm.ToLink<INavigationMeshGetter>() } } },
                NavmeshTree = new ExtendedList<NavmeshNode> { new() { NavMesh = navm.ToLink<INavigationMeshGetter>(), NodeIndex = 0 } },
            };
            var stored = Navm.ID;   // no masters: the plugin's own records are stored with index 0
            navi.MapInfos.Add(new NavigationMapInfo { NavigationMesh = navm.ToLink<INavigationMeshGetter>(), Data = new byte[20], Unknown = Bytes.Traversal(stored, stored) });
            navi.MapInfos.Add(new NavigationMapInfo { NavigationMesh = navm.ToLink<INavigationMeshGetter>(), Data = Flags(0x20), Unknown = Island(0x000A00, 3, -2) });
            var bad = Island(0x000A00, 3, -2);
            bad[4] = 2;
            navi.MapInfos.Add(new NavigationMapInfo { NavigationMesh = navm.ToLink<INavigationMeshGetter>(), Data = new byte[20], Unknown = bad });
            using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);
            BasePath = Path.Combine(Data, "NvBase.esm");
            PluginsTxt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(PluginsTxt, ["*NvBase.esm"]);
        }

        static byte[] Flags(uint f)
        {
            var d = new byte[20];
            BinaryPrimitives.WriteUInt32LittleEndian(d, f);
            return d;
        }

        public (int Code, string Stdout, string Stderr) Find(params string[] args) =>
            ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--data", Data, "--plugins", PluginsTxt]).ToArray());

        public (int Code, string Stdout, string Stderr) FindPlugin(params string[] args) =>
            ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--plugin", BasePath, "--data", Data]).ToArray());
    }

    /// <summary>NVMI bytes after the head and the edge, preferred and door lists (Mutagen's Unknown): no traversals,
    /// island data with 2 triangles and 3 vertices, pathing cell CRC, the world and grid, the unknown byte, no values.</summary>
    static byte[] Island(uint world, short x, short y)
    {
        var l = new List<byte>();
        void U32(uint v) { var t = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(t, v); l.AddRange(t); }
        void S16(short v) { var t = new byte[2]; BinaryPrimitives.WriteInt16LittleEndian(t, v); l.AddRange(t); }
        U32(0);              // traversals
        l.Add(1);            // has island data
        l.AddRange(new byte[24]);
        U32(2); l.AddRange(new byte[12]);
        U32(3); l.AddRange(new byte[36]);
        U32(0xA5E9A03C);     // pathing cell CRC
        U32(world);
        S16(y); S16(x);
        l.Add(5);            // unknown byte
        U32(0);
        return l.ToArray();
    }

    /// <summary>NVNM data by hand: exterior (world, grid) or interior (world 0, cell), the arrays with their counts, the
    /// grid divisor and each grid cell's triangle count, then 4 end bytes.</summary>
    static byte[] Nvnm(uint world, uint cellOrGrid, int verts, int tris, uint[] edgeNavmeshes, uint[] doors, int cover, int maps, int waypoints,
                       uint divisor, int[] gridCells, int extra = 0)
    {
        var l = new List<byte>();
        void U32(uint v) { var t = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(t, v); l.AddRange(t); }
        U32(17); U32(0xA5E9A03C); U32(world); U32(cellOrGrid);
        U32((uint)verts); l.AddRange(new byte[16 * verts]);
        U32((uint)tris); l.AddRange(new byte[21 * tris]);
        U32((uint)edgeNavmeshes.Length);
        foreach (var e in edgeNavmeshes) { U32(0); U32(e); l.AddRange(new byte[3]); }
        U32((uint)doors.Length);
        foreach (var d in doors) { l.AddRange(new byte[2]); U32(0x1234); U32(d); }
        U32((uint)cover); l.AddRange(new byte[12 * cover]);
        U32((uint)maps); l.AddRange(new byte[4 * maps]);
        U32((uint)waypoints); l.AddRange(new byte[18 * waypoints]);
        U32(divisor); l.AddRange(new byte[32]);
        foreach (var c in gridCells) { U32((uint)c); l.AddRange(new byte[2 * c]); }
        l.AddRange(new byte[4 + extra]);
        return l.ToArray();
    }

    /// <summary>NvMod.esm (full, master NvBase.esm (full) and Other.esm (light)).</summary>
    static Navmeshes.Ids Ids() => new(new IdMap("NvMod.esm", Style.Full, [("NvBase.esm", Style.Full), ("Other.esm", Style.Light)]),
        new Dictionary<string, (ModKey Key, Style Style)>(StringComparer.OrdinalIgnoreCase)
        {
            ["NvBase.esm"] = (ModKey.FromFileName("NvBase.esm"), Style.Full),
            ["Other.esm"] = (ModKey.FromFileName("Other.esm"), Style.Light),
            ["NvMod.esm"] = (ModKey.FromFileName("NvMod.esm"), Style.Full),
        });

    [Fact]
    public void Navmesh_reads_the_winning_navmeshs_geometry_as_mutagen_writes_it()
    {
        using var game = new Game();
        var (code, stdout, stderr) = game.Find(game.Navm.ToString(), "--navmesh");
        Assert.True(code == 0, stdout + stderr);
        Assert.Matches(@"  navmesh \(NvBase\.esm, NVNM \d+ bytes\): version 17, pathing cell CRC 0x[0-9A-F]{8}, parent cell " + game.Cell.ID.ToString("X6") + @":NvBase\.esm\r?\n", stdout);
        Assert.Contains("    vertices 3, triangles 1, edge links 1, door links 1, cover 0, cover triangle maps 0, waypoints 0, grid 1 x 1 (1 triangle slot)", stdout);
        Assert.Contains("    by file: edge links to navmeshes in NvBase.esm 1; door links to doors in NvBase.esm 1", stdout);
        Assert.Matches(@"    parts \(offset, bytes\): head 0 16, vertices 16 52, triangles 68 25, edge links 93 15, door links 108 14, cover 122 4, " +
                       @"cover triangle maps 126 4, waypoints 130 4, grid 134 42, end 176 4\r?\n", stdout);
        Assert.DoesNotContain("doesn't fit", stdout);

        (code, stdout, stderr) = game.Find(game.Navm.ToString(), "--navmesh", "--json");
        Assert.True(code == 0, stdout + stderr);
        var nv = Assert.Single(JsonDocument.Parse(stdout).RootElement.GetProperty("matches").EnumerateArray()).GetProperty("navmesh");
        Assert.Equal("NVNM", nv.GetProperty("kind").GetString());
        Assert.True(nv.GetProperty("fits").GetBoolean());
        Assert.Equal(180, nv.GetProperty("size").GetInt32());
        Assert.Equal(JsonValueKind.Null, nv.GetProperty("parentWorld").ValueKind);
        Assert.Equal($"{game.Cell.ID:X6}:NvBase.esm", nv.GetProperty("parentCell").GetProperty("formKey").GetString());
        Assert.Equal(3, nv.GetProperty("counts").GetProperty("vertices").GetInt32());
        Assert.Equal(1, nv.GetProperty("edgeLinksByFile").GetProperty("NvBase.esm").GetInt32());
        Assert.Equal(10, nv.GetProperty("parts").GetArrayLength());

        // without the option, nothing new
        (code, stdout, _) = game.Find(game.Navm.ToString());
        Assert.Equal(0, code);
        Assert.DoesNotContain("  navmesh (", stdout);
    }

    [Fact]
    public void Navmesh_reads_a_navmesh_info_maps_entries_and_says_which_dont_fit()
    {
        using var game = new Game();
        var (code, stdout, stderr) = game.Find("NV_Navi", "--navmesh");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("  navmesh info map (NvBase.esm): version 17, 3 entries (NVMI), 2 fit the known layout, precomputed paths 1 (1 navmesh ID), road markers 1\n", stdout.ReplaceLineEndings("\n"));
        Assert.Contains($"    entries by the file of their navmesh: NvBase.esm 3", stdout);
        Assert.Contains("    entries with island data 1, interior (parent cell) 1, exterior (parent world) 1; traversals 1 in 1 entry; " +
                        "edge links 0, preferred edge links 0, door links 0 (entries that fit)", stdout);
        Assert.Contains($"    note: 1 navmesh has more than one entry: {game.Navm.ID:X6}:NvBase.esm", stdout);
        Assert.Matches(@"    problem: 1 entry doesn't fit the known layout; the first is entry 2 \(subrecord at \d+, \d+ bytes\): the island byte is 2, not 0 or 1 \(at byte \d+ of \d+\)", stdout);

        (code, stdout, stderr) = game.Find("NV_Navi", "--navmesh", "--json");
        Assert.True(code == 0, stdout + stderr);
        var nv = Assert.Single(JsonDocument.Parse(stdout).RootElement.GetProperty("matches").EnumerateArray()).GetProperty("navmesh");
        Assert.Equal("NAVI", nv.GetProperty("kind").GetString());
        Assert.Equal(3, nv.GetProperty("entryCount").GetInt32());
        Assert.Equal(2, nv.GetProperty("entriesFit").GetInt32());
        var e = nv.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal(1, e[0].GetProperty("traversals").GetInt32());
        Assert.Equal("none", e[0].GetProperty("parentCell").GetProperty("formKey").GetString());
        Assert.Equal("00000020", e[1].GetProperty("flags").GetString());
        Assert.Equal(2, e[1].GetProperty("island").GetProperty("triangles").GetInt32());
        Assert.Equal(3, e[1].GetProperty("island").GetProperty("vertices").GetInt32());
        Assert.Equal("000A00:NvBase.esm", e[1].GetProperty("parentWorld").GetProperty("formKey").GetString());
        Assert.Equal(3, e[1].GetProperty("gridX").GetInt32());
        Assert.Equal(-2, e[1].GetProperty("gridY").GetInt32());
        Assert.False(e[2].GetProperty("fits").GetBoolean());
        Assert.False(e[2].TryGetProperty("traversals", out _));
        Assert.Contains("island byte is 2", e[2].GetProperty("problem").GetString());
    }

    [Fact]
    public void Navmesh_with_plugin_listing_reads_only_navmesh_records_and_counts_them()
    {
        using var game = new Game();
        var (code, stdout, stderr) = game.FindPlugin("--navmesh");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("  navmesh (NvBase.esm, NVNM 180 bytes): version 17", stdout);
        Assert.Contains("  navmesh info map (NvBase.esm): version 17, 3 entries (NVMI)", stdout);
        Assert.DoesNotContain("not shown:", stdout);   // the misc item and the cell get no navmesh block in a listing
        Assert.Contains("navmesh: 1 navmesh read (1 fit the known layout; 3 vertices, 1 triangle); 1 navmesh info map (3 entries, 2 fit)", stdout);

        (code, stdout, stderr) = game.FindPlugin("--navmesh", "--json");
        Assert.True(code == 0, stdout + stderr);
        var sum = JsonDocument.Parse(stdout).RootElement.GetProperty("navmeshSummary");
        Assert.Equal(1, sum.GetProperty("navmeshes").GetInt32());
        Assert.Equal(3, sum.GetProperty("entries").GetInt32());
        Assert.Equal(2, sum.GetProperty("entriesFit").GetInt32());

        // another record type in a lookup: one line, exit 0
        (code, stdout, _) = game.Find("NV_Misc", "--navmesh");
        Assert.Equal(0, code);
        Assert.Contains("  navmesh (NvBase.esm): not shown: a MISC record is not a navmesh (NAVM) or a navmesh info map (NAVI)", stdout);

        // refused with --where, as the other views are
        (code, _, stderr) = game.Find("--type", "MISC", "--where", "EditorID exists", "--navmesh");
        Assert.Equal(2, code);
        Assert.Contains("--navmesh doesn't go with --where", stderr);
    }

    [Fact]
    public void A_deleted_navmesh_is_counted_as_deleted_not_as_unreadable()
    {
        // a plugin that removes a master's navmesh holds it flagged deleted with no data (real-data run, 2026-12-10)
        var gone = Navmeshes.View(new RecordLayout { Plugin = "NvMod.esm", Sig = "NAVM", Flags = Flags.Deleted, Body = [] }, Ids());
        Assert.True(gone.Deleted);
        Assert.Null(gone.Problem);
        Assert.Equal(["  navmesh (NvMod.esm): deleted (the record is marked deleted, so it has no navmesh data)"], Navmeshes.Lines(gone).ToArray());
        Assert.True(Navmeshes.Json(gone)["deleted"]!.GetValue<bool>());

        var empty = Navmeshes.View(new RecordLayout { Plugin = "NvMod.esm", Sig = "NAVM", Flags = 0, Body = [] }, Ids());
        Assert.False(empty.Deleted);
        Assert.Equal("the record has no NVNM subrecord", empty.Problem);

        var s = Navmeshes.Summarize([gone, empty]);
        Assert.Equal((1, 1), (s.Unread, s.Deleted));
        Assert.EndsWith("; 1 couldn't be read; 1 deleted (no data)", Navmeshes.SummaryLine(s));
        Assert.Equal(1, Navmeshes.SummaryJson(s)["deleted"]!.GetValue<int>());
    }

    [Fact]
    public void Nvnm_exterior_with_every_part_counts_each_and_names_the_files_its_links_point_into()
    {
        // world 0x00000800 (NvBase.esm), grid Y -3 X 2; edge links into NvBase.esm, NvMod.esm itself and Other.esm (light)
        uint grid = 0xFFFDu | (2u << 16);   // grid Y -3 (s16), then grid X 2
        // full index 1 is past NvMod.esm's one full master, so it is NvMod.esm itself; light index 0 is Other.esm
        var d = Nvnm(0x00000800, grid, 4, 2, [0x00000801, 0x01000810, 0xFE000800], [0x00000900], 1, 2, 3, 2, [1, 0, 2, 0]);
        var n = Navmeshes.ReadNvnm(d, Ids());
        Assert.True(n.Fits, n.Problem);
        Assert.Equal("000800:NvBase.esm", n.ParentWorld!.Value.Text);
        Assert.Null(n.ParentCell);
        Assert.Equal((short)2, n.GridX);
        Assert.Equal((short)-3, n.GridY);
        Assert.Equal((4L, 2L, 3L, 1L, 1L, 2L, 3L), (n.Vertices!.Value, n.Triangles!.Value, n.EdgeLinks!.Value, n.DoorLinks!.Value, n.Cover!.Value, n.CoverTriangleMaps!.Value, n.Waypoints!.Value));
        Assert.Equal(2u, n.GridDivisor);
        Assert.Equal(3L, n.GridTriangleSlots);
        Assert.Equal(1, n.EdgeLinkFiles["NvBase.esm"]);
        Assert.Equal(1, n.EdgeLinkFiles["NvMod.esm"]);
        Assert.Equal(1, n.EdgeLinkFiles["Other.esm"]);
        Assert.Equal(1, n.DoorFiles["NvBase.esm"]);
        Assert.Equal(d.Length, n.Parts.Sum(p => p.Size));
        var lines = Navmeshes.Lines(new NavmeshView { Plugin = "NvMod.esm", Sig = "NAVM", Nvnm = n }).ToList();
        Assert.Contains("parent world 000800:NvBase.esm, grid X 2, Y -3", lines[0]);
        Assert.Contains("edge links to navmeshes in NvBase.esm 1, NvMod.esm 1, Other.esm 1", lines[2]);
        Assert.DoesNotContain(lines, l => l.Contains("0x00000800"));   // FormIDs as FormKeys, no raw values
    }

    [Fact]
    public void Nvnm_that_doesnt_fit_says_where_it_stops_and_shows_no_values()
    {
        var ids = Ids();
        // bytes left over at the end
        var n = Navmeshes.ReadNvnm(Nvnm(0, 0x00000800, 1, 1, [], [], 0, 0, 0, 1, [0], extra: 3), ids);
        Assert.False(n.Fits);
        Assert.Equal("3 bytes are left after the last part", n.Problem);
        var text = string.Join("\n", Navmeshes.Lines(new NavmeshView { Plugin = "NvMod.esm", Sig = "NAVM", Nvnm = n }));
        Assert.Contains("doesn't fit the known layout: 3 bytes are left after the last part", text);
        Assert.DoesNotContain("vertices 1,", text);
        Assert.DoesNotContain("version 17", text);

        // the 4 end bytes are needed
        var full = Nvnm(0, 0x00000800, 1, 1, [], [], 0, 0, 0, 1, [0]);
        Assert.True(Navmeshes.ReadNvnm(full, ids).Fits);
        Assert.False(Navmeshes.ReadNvnm(full.AsSpan(0, full.Length - 4), ids).Fits);
        n = Navmeshes.ReadNvnm(full.AsSpan(0, full.Length - 2), ids);
        Assert.Equal("the end bytes: 4 bytes needed, 2 left", n.Problem);

        // a count that runs past the end: the parts before it are listed, no allocation by the count
        var d = Nvnm(0, 0x00000800, 2, 0, [], [], 0, 0, 0, 0, []);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(16 + 4 + 32), 0xFFFFFFFF);   // the triangle count
        n = Navmeshes.ReadNvnm(d, ids);
        Assert.False(n.Fits);
        Assert.StartsWith("4,294,967,295 triangles of 21 bytes need", n.Problem);
        Assert.Equal(["head", "vertices"], n.Parts.Select(p => p.Name));
        Assert.Equal(52, n.StopsAt);   // the triangle count, where the bad part starts

        // a grid divisor over 12, and a record cut short
        n = Navmeshes.ReadNvnm(Nvnm(0, 0x00000800, 0, 0, [], [], 0, 0, 0, 13, []), ids);
        Assert.Equal("the grid divisor 13 is over 12, the most the layout allows", n.Problem);
        n = Navmeshes.ReadNvnm(new byte[10], ids);
        Assert.False(n.Fits);
        Assert.Contains("runs past the end", n.Problem);
        Assert.Empty(n.Parts);
    }

    [Fact]
    public void Navmeshes_with_two_entries_are_all_named_with_max_0()
    {
        var body = new List<byte>();
        foreach (var id in Enumerable.Range(0, 8).Concat(Enumerable.Range(0, 8)))
        {
            var entry = new byte[24].Concat(new byte[12]).Concat(Bytes.Traversal(0x800, 0x800)).ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(entry, 0x01000805 + (uint)id);
            body.AddRange([.. "NVMI"u8, .. BitConverter.GetBytes((ushort)entry.Length), .. entry]);
        }
        var view = new NavmeshView { Plugin = "NvMod.esm", Sig = "NAVI", Navi = Navmeshes.ReadNavi(body.ToArray(), Ids(), out _) };
        Assert.Contains("000809:NvMod.esm and 3 more (--max 0 shows them all)", string.Join("\n", Navmeshes.Lines(view)));
        Assert.EndsWith("00080B:NvMod.esm, 00080C:NvMod.esm", Navmeshes.Lines(view, new(true)).Single(l => l.Contains("more than one entry")));
    }

    [Fact]
    public void Navi_pathing_and_a_damaged_record_are_reported_not_guessed()
    {
        var ids = Ids();
        // NVER 17, NVPP with 2 paths (1 and 2 navmesh IDs) and 1 road marker, one NVMI that fits
        var body = new List<byte>();
        void Sub(string sig, byte[] data)
        {
            body.AddRange(System.Text.Encoding.ASCII.GetBytes(sig));
            body.AddRange(BitConverter.GetBytes((ushort)data.Length));
            body.AddRange(data);
        }
        static byte[] U32s(params uint[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();
        Sub("EDID", "NV_Navi\0"u8.ToArray());
        Sub("NVER", U32s(17));
        Sub("NVPP", U32s(2, 1, 0x800, 2, 0x801, 0x802, 1, 0x800, 7));
        var entry = new byte[24].Concat(U32s(0, 0, 0)).Concat(Bytes.Traversal(0x800, 0x800)).ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(entry, 0x01000805);   // the navmesh: full index 1, past the one full master
        Sub("NVMI", entry);
        var info = Navmeshes.ReadNavi(body.ToArray(), ids, out var problem);
        Assert.Null(problem);
        Assert.Equal(17u, info.Version);
        Assert.True(info.PathingFits, info.PathingProblem);
        Assert.Equal((2L, 3L, 1L), (info.Paths!.Value, info.PathNavmeshes!.Value, info.RoadMarkers!.Value));
        var e = Assert.Single(info.Entries);
        Assert.True(e.Fits, e.Problem);
        Assert.Equal("000805:NvMod.esm", e.Navmesh!.Value.Text);   // full index 1 = the plugin itself (one full master)
        Assert.Equal(1, info.Other["EDID"]);

        // NVPP with a byte too many, and a record whose last subrecord is cut short
        body.Clear();
        Sub("NVER", U32s(17));
        Sub("NVPP", U32s(0, 0).Append((byte)0).ToArray());
        Sub("NVMI", entry);
        body.AddRange("NVMI"u8.ToArray());
        body.AddRange(BitConverter.GetBytes((ushort)200));
        body.AddRange(new byte[10]);
        info = Navmeshes.ReadNavi(body.ToArray(), ids, out problem);
        Assert.False(info.PathingFits);
        Assert.Contains("NVPP (9 bytes) doesn't fit the known layout: 1 byte is left after the last part", info.PathingProblem);
        Assert.Single(info.Entries);
        Assert.Contains("can't be split into subrecords past a point", problem);
        var text = string.Join("\n", Navmeshes.Lines(new NavmeshView { Plugin = "NvMod.esm", Sig = "NAVI", Navi = info, Problem = problem }));
        Assert.Contains("navmesh info map (NvMod.esm): version 17, 1 entry (NVMI)", text);
        Assert.DoesNotContain("precomputed paths", text);
        Assert.Contains("problem: NVPP (9 bytes) doesn't fit", text);
    }
}
