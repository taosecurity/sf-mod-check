// sf-mod-check find --navmesh (0.31.0, next step 10 part 2; design in NOTES.md, 0.31.0 "Plan step 7"): what a
// navmesh's geometry (NAVM NVNM) and a navmesh info map (NAVI: NVER, NVPP and its NVMI entries) hold, read from the
// plugin's raw bytes. The layouts are from public definitions (see NOTICE). Mutagen 0.54.4 agrees with them for NVNM up
// to the grid bounds (it doesn't parse the grid cells or the end bytes), for NVMI's typed head and for NVPP; the NVMI
// layout parsed every entry of Starfield.esm with no byte left over (an earlier raw survey). A
// subrecord's values are shown only when it parses under that layout to its last byte; otherwise it "doesn't fit the
// known layout", with the reason and the parts read before it. Only counts, header values (version, CRC, flags,
// FormIDs) and the parts' offsets and sizes are shown: never floats, triangle or grid contents, or raw bytes.
using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>A FormID as the plugin stores it, and what it names through the plugin's own master list: "000800:Mod.esm",
/// "none" for 0, or "stored 0x.. (no such master)".</summary>
public readonly record struct NavId(uint Stored, string? File, string Text);

/// <summary>One part of a subrecord: its name, offset from the start of the subrecord's data and size.</summary>
public readonly record struct NavPart(string Name, long Offset, long Size);

/// <summary>A navmesh's NVNM. Fits: the whole subrecord parsed under the layout; Problem: why not, and StopsAt where.
/// Counts and parent are filled as far as the parse got.</summary>
public sealed class NvnmInfo
{
    public long Size;
    public bool Fits;
    public string? Problem;
    public long StopsAt;
    public uint? Version, CellCrc;
    public NavId? ParentWorld, ParentCell;
    public short? GridX, GridY;
    public long? Vertices, Triangles, EdgeLinks, DoorLinks, Cover, CoverTriangleMaps, Waypoints;
    public uint? GridDivisor;
    public long? GridTriangleSlots;
    public Dictionary<string, int> EdgeLinkFiles = new(StringComparer.OrdinalIgnoreCase), DoorFiles = new(StringComparer.OrdinalIgnoreCase);
    public List<NavPart> Parts = new();
}

/// <summary>One NVMI entry of a navmesh info map.</summary>
public sealed class NvmiEntry
{
    public int Index;
    public long Offset, Size;
    public bool Fits;
    public string? Problem;
    public NavId? Navmesh;
    public uint? Flags;
    public long? EdgeLinks, PreferredEdgeLinks, DoorLinks, Traversals, IslandTriangles, IslandVertices;
    public bool? Island;
    public NavId? ParentWorld, ParentCell;
    public short? GridX, GridY;
}

/// <summary>A navmesh info map (NAVI).</summary>
public sealed class NaviInfo
{
    public uint? Version;
    /// <summary>False only when an NVPP is there and doesn't fit; Paths stays null with no NVPP.</summary>
    public bool PathingFits = true;
    public string? PathingProblem;
    public long? Paths, PathNavmeshes, RoadMarkers;
    public List<NvmiEntry> Entries = new();
    public Dictionary<string, int> Other = new(StringComparer.Ordinal);
}

/// <summary>The --navmesh view of one copy: Nvnm or Navi, or NotNavmesh (another record type), or Deleted (the record
/// is marked deleted, so the game reads no data from it), or Problem (the record or its NVNM couldn't be read).</summary>
public sealed class NavmeshView
{
    public required string Plugin;
    public string Sig = "";
    public NvnmInfo? Nvnm;
    public NaviInfo? Navi;
    public string? NotNavmesh;
    /// <summary>The copy has the Deleted flag (0x20): a plugin that removes a master's navmesh holds it with no data
    /// (real-data run, plan step 10: 169 of one Creation's 1,102 navmeshes).</summary>
    public bool Deleted;
    public string? Problem;
    /// <summary>0.32.0 (partial-winner guard): the plugin whose partial winning copy (flag 0x4000) holds no NVNM (or no
    /// NVMI entries), so this earlier copy, which the game keeps, was read instead; null when the copy read is the winner.</summary>
    public string? PartialWinner;
    /// <summary>0.32.0: a navmesh whose record was read in full and holds no NVNM.</summary>
    public bool NoNvnm;
}

public static class Navmeshes
{
    /// <summary>NVMI entries JSON lists per record at most, unless --max 0 is given (0.37.1).</summary>
    public const int MaxJsonEntries = 5000;
    /// <summary>The largest grid divisor both layouts allow (the public layout's counter, Mutagen's max).</summary>
    public const uint MaxDivisor = 12;

    /// <summary>Reads stored FormIDs as FormKeys through the plugin's own master list.</summary>
    public sealed class Ids(IdMap map, IReadOnlyDictionary<string, (ModKey Key, Style Style)> files)
    {
        public NavId Name(uint fid)
        {
            if (fid == 0) return new(0, null, "none");
            var (file, local, _) = map.Decode(fid);
            if (file == null) return new(fid, null, $"stored 0x{fid:X8} (no such master)");
            var style = files.TryGetValue(file, out var x) ? x.Style : map.SelfStyle;
            return new(fid, file, $"{IdMap.Mask(local, style):X6}:{file}");
        }
    }

    /// <summary>A cursor over one subrecord's data that never reads past its end and never allocates by a count.</summary>
    ref struct Cur(ReadOnlySpan<byte> d)
    {
        readonly ReadOnlySpan<byte> d = d;
        public int O;
        public string? Why;
        public readonly int Left => d.Length - O;
        public readonly int Length => d.Length;

        public bool U32(string what, out uint v)
        {
            v = 0;
            if (Left < 4) { Why = $"{what} runs past the end ({Left} bytes left)"; return false; }
            v = BinaryPrimitives.ReadUInt32LittleEndian(d[O..]);
            O += 4;
            return true;
        }

        public bool U8(string what, out byte v)
        {
            v = 0;
            if (Left < 1) { Why = $"{what} runs past the end (no bytes left)"; return false; }
            v = d[O++];
            return true;
        }

        public bool Skip(string what, long n)
        {
            if (n > Left) { Why = $"{what}: {n:N0} bytes needed, {Left:N0} left"; return false; }
            O += (int)n;
            return true;
        }

        public readonly uint U32At(int at) => BinaryPrimitives.ReadUInt32LittleEndian(d[at..]);
        public readonly short S16At(int at) => BinaryPrimitives.ReadInt16LittleEndian(d[at..]);

        /// <summary>A u32 count, then count elements of size bytes; start = where the elements begin. On failure O stays
        /// at the count, so "at byte" names where the bad part starts.</summary>
        public bool Array(string what, int size, out long count, out int start)
        {
            count = 0;
            start = O;
            int at = O;
            if (!U32($"the {what} count", out var n)) return false;
            count = n;
            start = O;
            if ((long)n * size > Left)
            {
                Why = $"{n:N0} {what} of {size} bytes need {(long)n * size:N0} bytes, {Left:N0} are left";
                O = at;
                return false;
            }
            O += (int)(n * size);
            return true;
        }

        /// <summary>The reason for bytes left after the last part.</summary>
        public readonly string LeftOver => $"{Left:N0} byte{(Left == 1 ? " is" : "s are")} left after the last part";
    }

    /// <summary>Reads a navmesh's NVNM data (the subrecord's data, without its 6-byte header).</summary>
    public static NvnmInfo ReadNvnm(ReadOnlySpan<byte> d, Ids ids)
    {
        var r = new NvnmInfo { Size = d.Length };
        var c = new Cur(d);
        bool Part(string name, int from, ref Cur cur) { r.Parts.Add(new(name, from, cur.O - from)); return true; }
        bool ok = Read(ref c);
        r.Fits = ok && c.Left == 0;
        if (ok && c.Left > 0) c.Why = c.LeftOver;
        r.Problem = r.Fits ? null : c.Why;
        r.StopsAt = c.O;
        return r;

        bool Read(ref Cur c)
        {
            if (!c.U32("the version", out var v)) return false;
            r.Version = v;
            if (!c.U32("the pathing cell CRC", out var crc)) return false;
            r.CellCrc = crc;
            if (!c.U32("the parent world", out var world)) return false;
            if (c.Left < 4) { c.Why = $"the parent runs past the end ({c.Left} bytes left)"; return false; }
            if (world == 0) r.ParentCell = ids.Name(c.U32At(c.O));
            else
            {
                r.ParentWorld = ids.Name(world);
                r.GridY = c.S16At(c.O);
                r.GridX = c.S16At(c.O + 2);
            }
            c.O += 4;
            Part("head", 0, ref c);
            int at = c.O;
            if (!c.Array("vertices", 16, out var n, out _)) return false;
            r.Vertices = n; Part("vertices", at, ref c); at = c.O;
            if (!c.Array("triangles", 21, out n, out _)) return false;
            r.Triangles = n; Part("triangles", at, ref c); at = c.O;
            if (!c.Array("edge links", 11, out n, out var s)) return false;
            r.EdgeLinks = n;
            for (long k = 0; k < n; k++) Tally(r.EdgeLinkFiles, ids.Name(c.U32At(s + (int)k * 11 + 4)));
            Part("edge links", at, ref c); at = c.O;
            if (!c.Array("door links", 10, out n, out s)) return false;
            r.DoorLinks = n;
            for (long k = 0; k < n; k++) Tally(r.DoorFiles, ids.Name(c.U32At(s + (int)k * 10 + 6)));
            Part("door links", at, ref c); at = c.O;
            if (!c.Array("cover entries", 12, out n, out _)) return false;
            r.Cover = n; Part("cover", at, ref c); at = c.O;
            if (!c.Array("cover triangle maps", 4, out n, out _)) return false;
            r.CoverTriangleMaps = n; Part("cover triangle maps", at, ref c); at = c.O;
            if (!c.Array("waypoints", 18, out n, out _)) return false;
            r.Waypoints = n; Part("waypoints", at, ref c); at = c.O;
            if (!c.U32("the grid divisor", out var div)) return false;
            r.GridDivisor = div;
            if (div > MaxDivisor) { c.Why = $"the grid divisor {div} is over {MaxDivisor}, the most the layout allows"; return false; }
            if (!c.Skip("the grid size and bounds", 32)) return false;
            long slots = 0;
            for (int k = 0; k < div * div; k++)
            {
                if (!c.Array($"grid cell {k}'s triangles", 2, out n, out _)) return false;
                slots += n;
            }
            r.GridTriangleSlots = slots;
            Part("grid", at, ref c); at = c.O;
            // the grid cells and the 4 end bytes follow the public layout only: Mutagen 0.54.4 reads everything after the grid bounds
            // as plain 16-bit values with no counts, so it says nothing about them (the real-data survey checks them)
            if (!c.Skip("the end bytes", 4)) return false;
            Part("end", at, ref c);
            return true;
        }
    }

    static void Tally(Dictionary<string, int> by, NavId id)
    {
        var k = id.File ?? "(no such master)";
        by[k] = by.GetValueOrDefault(k) + 1;
    }

    /// <summary>Reads one NVMI entry's data.</summary>
    /// <param name="links">(0.37.0) gets the places of the FormIDs Mutagen 0.54.4 keeps as bytes: in each traversal the cell or object,
    /// the traversal record and the two navmeshes, and then the parent world or cell</param>
    public static NvmiEntry ReadNvmi(ReadOnlySpan<byte> d, Ids ids, int index, long offset, List<int>? links = null)
    {
        var e = new NvmiEntry { Index = index, Offset = offset, Size = d.Length };
        var c = new Cur(d);
        bool ok = Read(ref c);
        e.Fits = ok && c.Left == 0;
        if (ok && c.Left > 0) c.Why = c.LeftOver;
        if (!e.Fits) e.Problem = $"{c.Why} (at byte {c.O:N0} of {d.Length:N0})";
        return e;

        bool Read(ref Cur c)
        {
            if (!c.U32("the navmesh", out var nav)) return false;
            e.Navmesh = ids.Name(nav);
            if (!c.U32("the flags", out var flags)) return false;
            e.Flags = flags;
            if (!c.Skip("the location and preferred %", 16)) return false;
            if (!c.Array("edge links", 4, out var n, out _)) return false;
            e.EdgeLinks = n;
            if (!c.Array("preferred edge links", 4, out n, out _)) return false;
            e.PreferredEdgeLinks = n;
            if (!c.Array("door links", 8, out n, out _)) return false;
            e.DoorLinks = n;
            if (!c.Array("traversals", 60, out n, out var first)) return false;
            e.Traversals = n;
            for (int i = 0; links != null && i < n; i++) links.AddRange([first + i * 60 + 4, first + i * 60 + 8, first + i * 60 + 52, first + i * 60 + 56]);
            if (!c.U8("the island byte", out var island)) return false;
            if (island > 1) { c.O--; c.Why = $"the island byte is {island}, not 0 or 1"; return false; }
            e.Island = island == 1;
            if (island == 1)
            {
                if (!c.Skip("the island bounds", 24)) return false;
                if (!c.Array("island triangles", 6, out n, out _)) return false;
                e.IslandTriangles = n;
                if (!c.Array("island vertices", 12, out n, out _)) return false;
                e.IslandVertices = n;
            }
            if (!c.U32("the pathing cell CRC", out _)) return false;
            if (!c.U32("the parent world", out var world)) return false;
            if (c.Left < 4) { c.Why = $"the parent runs past the end ({c.Left} bytes left)"; return false; }
            links?.Add(world == 0 ? c.O : c.O - 4);
            if (world == 0) e.ParentCell = ids.Name(c.U32At(c.O));
            else
            {
                e.ParentWorld = ids.Name(world);
                e.GridY = c.S16At(c.O);
                e.GridX = c.S16At(c.O + 2);
            }
            c.O += 4;
            if (!c.Skip("the unknown byte", 1)) return false;
            return c.Array("unknown values", 4, out _, out _);
        }
    }

    /// <summary>Reads a navmesh info map's record data (decompressed): NVER, NVPP and every NVMI; other subrecords are
    /// only counted (EDID included).</summary>
    public static NaviInfo ReadNavi(byte[] body, Ids ids, out string? problem)
    {
        var info = new NaviInfo();
        var (fields, _, why) = RecordLayouts.Parse(body, int.MaxValue);
        problem = why != null ? $"the record can't be split into subrecords past a point ({why}); the entries before it are shown" : null;
        foreach (var f in fields)
        {
            var d = body.AsSpan((int)f.Offset + 6, (int)f.Size);
            switch (f.Sig)
            {
                case "NVER" when d.Length == 4:
                    info.Version = BinaryPrimitives.ReadUInt32LittleEndian(d);
                    break;
                case "NVPP":
                    ReadNvpp(d, info);
                    break;
                case "NVMI":
                    info.Entries.Add(ReadNvmi(d, ids, info.Entries.Count, f.Offset));
                    break;
                default:
                    info.Other[f.Sig] = info.Other.GetValueOrDefault(f.Sig) + 1;
                    break;
            }
        }
        return info;
    }

    static void ReadNvpp(ReadOnlySpan<byte> d, NaviInfo info)
    {
        var c = new Cur(d);
        long ids = 0;
        bool ok = c.U32("the precomputed path count", out var paths);
        for (uint k = 0; ok && k < paths; k++)
        {
            ok = c.Array($"path {k}'s navmeshes", 4, out var n, out _);
            ids += n;
        }
        long markers = 0;
        ok = ok && c.Array("road markers", 8, out markers, out _);
        info.PathingFits = ok && c.Left == 0;
        if (ok && c.Left > 0) c.Why = c.LeftOver;
        if (info.PathingFits) { info.Paths = paths; info.PathNavmeshes = ids; info.RoadMarkers = markers; }
        else info.PathingProblem = $"NVPP ({d.Length:N0} bytes) doesn't fit the known layout: {c.Why} (at byte {c.O:N0})";
    }

    /// <summary>The view of one record copy read raw (lay.Body kept): its NVNM, or its NAVI entries.</summary>
    public static NavmeshView View(RecordLayout lay, Ids ids)
    {
        var v = new NavmeshView { Plugin = lay.Plugin, Sig = lay.Sig };
        if (lay.Sig is "NAVM" or "NAVI" && (lay.Flags & Flags.Deleted) != 0) { v.Deleted = true; return v; }
        if (lay.Body == null) { v.Problem = $"can't be read: {lay.Problem ?? "not read"}"; return v; }
        if (lay.Sig == "NAVI")
        {
            v.Navi = ReadNavi(lay.Body, ids, out v.Problem);
            return v;
        }
        if (lay.Sig != "NAVM") { v.NotNavmesh = NotNavmeshText(lay.Sig); return v; }
        var (fields, _, why) = RecordLayouts.Parse(lay.Body, int.MaxValue);
        var nvnm = fields.FirstOrDefault(f => f.Sig == "NVNM");
        if (nvnm == null)
        {
            v.Problem = why != null ? $"no NVNM subrecord was found before a bad spot ({why})" : "the record has no NVNM subrecord";
            v.NoNvnm = why == null;
            return v;
        }
        v.Nvnm = ReadNvnm(lay.Body.AsSpan((int)nvnm.Offset + 6, (int)nvnm.Size), ids);
        return v;
    }

    public const string DeletedText = "deleted (the record is marked deleted, so it has no navmesh data)";

    public static string NotNavmeshText(string sig) =>
        $"not shown: {Impact.WithArticle(SafeText.OneLine(sig))} record is not a navmesh (NAVM) or a navmesh info map (NAVI)";

    static string Files(Dictionary<string, int> by) =>
        string.Join(", ", by.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x => $"{SafeText.OneLine(x.Key)} {x.Value:N0}"));

    static string Parent(NavId? world, NavId? cell, short? x, short? y) =>
        world is { } w ? $"parent world {SafeText.OneLine(w.Text)}, grid X {x}, Y {y}" : cell is { } c ? $"parent cell {SafeText.OneLine(c.Text)}" : "";

    static string N(long? n) => n?.ToString("N0", CultureInfo.InvariantCulture) ?? "?";

    /// <summary>0.32.0: the copy holds none of the data --navmesh reads (a navmesh with no NVNM, a navmesh info map with
    /// no NVMI entries), so under a partial form the game keeps an earlier copy's.</summary>
    public static bool LacksData(NavmeshView v) => v.NoNvnm || v.Navi is { Entries.Count: 0 };

    internal static IEnumerable<string> Lines(NavmeshView v, CutShort? cut = null)
    {
        foreach (var l in Body(v, cut ?? new())) yield return l;
        if (v.PartialWinner != null)
            yield return $"    note: the winning copy in {SafeText.OneLine(v.PartialWinner)} is a partial form with no " +
                         $"{(v.Sig == "NAVI" ? "NVMI entries" : "NVNM")}, so the game keeps this earlier copy's";
    }

    static IEnumerable<string> Body(NavmeshView v, CutShort cut)
    {
        var who = SafeText.OneLine(v.Plugin);
        if (v.NotNavmesh != null) { yield return $"  navmesh ({who}): {v.NotNavmesh}"; yield break; }
        if (v.Deleted) { yield return $"  navmesh ({who}): {DeletedText}"; yield break; }
        if (v.Nvnm is { } n)
        {
            var head = $"  navmesh ({who}, NVNM {n.Size:N0} bytes): ";
            if (n.Fits)
            {
                yield return head + $"version {n.Version}, pathing cell CRC 0x{n.CellCrc:X8}, {Parent(n.ParentWorld, n.ParentCell, n.GridX, n.GridY)}";
                yield return $"    vertices {N(n.Vertices)}, triangles {N(n.Triangles)}, edge links {N(n.EdgeLinks)}, door links {N(n.DoorLinks)}, " +
                             $"cover {N(n.Cover)}, cover triangle maps {N(n.CoverTriangleMaps)}, waypoints {N(n.Waypoints)}, " +
                             $"grid {n.GridDivisor} x {n.GridDivisor} ({N(n.GridTriangleSlots)} triangle slot{(n.GridTriangleSlots == 1 ? "" : "s")})";
                if (n.EdgeLinkFiles.Count > 0 || n.DoorFiles.Count > 0)
                    yield return "    by file:" + (n.EdgeLinkFiles.Count > 0 ? $" edge links to navmeshes in {Files(n.EdgeLinkFiles)}" : "") +
                                 (n.EdgeLinkFiles.Count > 0 && n.DoorFiles.Count > 0 ? ";" : "") +
                                 (n.DoorFiles.Count > 0 ? $" door links to doors in {Files(n.DoorFiles)}" : "");
            }
            else
                yield return head + $"doesn't fit the known layout: {n.Problem} (at byte {n.StopsAt:N0}); only its size" +
                             (n.Parts.Count > 0 ? " and the parts read before that point are shown" : " is shown");
            if (n.Parts.Count > 0)
                yield return "    parts (offset, bytes): " + string.Join(", ", n.Parts.Select(p => $"{p.Name} {p.Offset:N0} {p.Size:N0}"));
            yield break;
        }
        if (v.Navi is { } a)
        {
            var e = a.Entries;
            var fit = e.Where(x => x.Fits).ToList();
            yield return $"  navmesh info map ({who}): version {(a.Version is { } ver ? ver.ToString(CultureInfo.InvariantCulture) : "(no NVER)")}, " +
                         $"{e.Count:N0} entr{(e.Count == 1 ? "y" : "ies")} (NVMI)" +
                         (fit.Count < e.Count ? $", {fit.Count:N0} fit the known layout" : "") +
                         (a.Paths != null ? $", precomputed paths {N(a.Paths)} ({N(a.PathNavmeshes)} navmesh ID{(a.PathNavmeshes == 1 ? "" : "s")}), road markers {N(a.RoadMarkers)}" : "");
            if (e.Count > 0)
            {
                var byFile = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var x in e) if (x.Navmesh is { } id) Tally(byFile, id);
                yield return $"    entries by the file of their navmesh: {Files(byFile)}";
                yield return $"    entries with island data {fit.Count(x => x.Island == true):N0}, interior (parent cell) {fit.Count(x => x.ParentCell != null):N0}, " +
                             $"exterior (parent world) {fit.Count(x => x.ParentWorld != null):N0}; traversals {fit.Sum(x => x.Traversals ?? 0):N0} " +
                             $"in {fit.Count(x => x.Traversals > 0):N0} entr{(fit.Count(x => x.Traversals > 0) == 1 ? "y" : "ies")}; " +
                             $"edge links {fit.Sum(x => x.EdgeLinks ?? 0):N0}, preferred edge links {fit.Sum(x => x.PreferredEdgeLinks ?? 0):N0}, " +
                             $"door links {fit.Sum(x => x.DoorLinks ?? 0):N0}" + (fit.Count < e.Count ? " (entries that fit)" : "");
                var dups = Duplicates(e);
                if (dups.Count > 0)
                    yield return $"    note: {dups.Count:N0} navmesh{(dups.Count == 1 ? " has" : "es have")} more than one entry: " +
                                 string.Join(", ", dups.Take(cut.All ? dups.Count : 5).Select(x => SafeText.OneLine(x))) + (!cut.All && dups.Count > 5 ? $" and {dups.Count - 5:N0} more ({cut.Shows} them all)" : "");
                var bad = e.Where(x => !x.Fits).ToList();
                if (bad.Count > 0)
                    yield return $"    problem: {bad.Count:N0} entr{(bad.Count == 1 ? "y doesn't" : "ies don't")} fit the known layout; the first is entry {bad[0].Index} " +
                                 $"(subrecord at {bad[0].Offset:N0}, {bad[0].Size:N0} bytes): {bad[0].Problem}";
            }
            if (!a.PathingFits) yield return $"    problem: {a.PathingProblem}";
            if (a.Other.Count > 0) yield return "    other subrecords: " + string.Join(", ", a.Other.Select(x => $"{SafeText.OneLine(x.Key)} {x.Value}"));
            if (v.Problem != null) yield return $"    problem: {v.Problem}";
            yield break;
        }
        yield return $"  navmesh ({who}): {v.Problem}";
    }

    static List<string> Duplicates(List<NvmiEntry> e) =>
        e.Where(x => x.Navmesh is { Stored: not 0 }).GroupBy(x => x.Navmesh!.Value.Text, StringComparer.OrdinalIgnoreCase)
         .Where(g => g.Count() > 1).Select(g => g.Key).ToList();

    static JsonNode? Id(NavId? id) => id is { } x ? new JsonObject { ["formKey"] = x.Text, ["stored"] = x.Stored.ToString("X8", CultureInfo.InvariantCulture) } : null;

    static JsonObject ByFile(Dictionary<string, int> by)
    {
        var o = new JsonObject();
        foreach (var (k, n) in by) o[k] = n;
        return o;
    }

    internal static JsonObject Json(NavmeshView v, CutShort? cut = null)
    {
        int max = cut?.All == true ? int.MaxValue : MaxJsonEntries;
        var o = new JsonObject { ["plugin"] = v.Plugin, ["signature"] = v.Sig };
        if (v.PartialWinner != null) o["partialWinner"] = v.PartialWinner;   // 0.32.0: only when an earlier copy was read
        if (v.NotNavmesh != null) o["notNavmesh"] = v.NotNavmesh;
        if (v.Deleted) o["deleted"] = true;
        if (v.Nvnm is { } n)
        {
            o["kind"] = "NVNM";
            o["size"] = n.Size;
            o["fits"] = n.Fits;
            if (n.Problem != null) { o["problem"] = n.Problem; o["stopsAt"] = n.StopsAt; }
            if (n.Fits)
            {
                o["version"] = n.Version;
                o["cellCrc"] = n.CellCrc?.ToString("X8", CultureInfo.InvariantCulture);
                o["parentWorld"] = Id(n.ParentWorld);
                o["parentCell"] = Id(n.ParentCell);
                o["gridX"] = n.GridX;
                o["gridY"] = n.GridY;
                o["counts"] = new JsonObject
                {
                    ["vertices"] = n.Vertices, ["triangles"] = n.Triangles, ["edgeLinks"] = n.EdgeLinks, ["doorLinks"] = n.DoorLinks,
                    ["cover"] = n.Cover, ["coverTriangleMaps"] = n.CoverTriangleMaps, ["waypoints"] = n.Waypoints,
                    ["gridDivisor"] = n.GridDivisor, ["gridTriangleSlots"] = n.GridTriangleSlots,
                };
                o["edgeLinksByFile"] = ByFile(n.EdgeLinkFiles);
                o["doorLinksByFile"] = ByFile(n.DoorFiles);
            }
            o["parts"] = new JsonArray(n.Parts.Select(p => (JsonNode)new JsonObject { ["part"] = p.Name, ["offset"] = p.Offset, ["size"] = p.Size }).ToArray());
        }
        if (v.Navi is { } a)
        {
            o["kind"] = "NAVI";
            o["version"] = a.Version;
            o["entryCount"] = a.Entries.Count;
            o["entriesFit"] = a.Entries.Count(x => x.Fits);
            o["pathingFits"] = a.PathingFits;
            if (a.PathingFits)
            {
                o["precomputedPaths"] = a.Paths;
                o["precomputedPathNavmeshes"] = a.PathNavmeshes;
                o["roadMarkers"] = a.RoadMarkers;
            }
            else o["pathingProblem"] = a.PathingProblem;
            var byFile = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in a.Entries) if (x.Navmesh is { } id) Tally(byFile, id);
            o["entriesByFile"] = ByFile(byFile);
            o["duplicateNavmeshes"] = new JsonArray(Duplicates(a.Entries).Select(x => (JsonNode)x).ToArray());
            o["entries"] = new JsonArray(a.Entries.Take(max).Select(e =>
            {
                var j = new JsonObject
                {
                    ["index"] = e.Index, ["offset"] = e.Offset, ["size"] = e.Size, ["fits"] = e.Fits, ["navmesh"] = Id(e.Navmesh),
                };
                if (e.Fits)
                {
                    j["flags"] = e.Flags?.ToString("X8", CultureInfo.InvariantCulture);
                    j["edgeLinks"] = e.EdgeLinks;
                    j["preferredEdgeLinks"] = e.PreferredEdgeLinks;
                    j["doorLinks"] = e.DoorLinks;
                    j["traversals"] = e.Traversals;
                    j["island"] = e.Island == true ? new JsonObject { ["triangles"] = e.IslandTriangles, ["vertices"] = e.IslandVertices } : null;
                    j["parentWorld"] = Id(e.ParentWorld);
                    j["parentCell"] = Id(e.ParentCell);
                    j["gridX"] = e.GridX;
                    j["gridY"] = e.GridY;
                }
                else j["problem"] = e.Problem;
                return (JsonNode)j;
            }).ToArray());
            if (a.Entries.Count > max) o["entriesNotShown"] = a.Entries.Count - max;
            var other = new JsonObject();
            foreach (var (k, c) in a.Other) other[k] = c;
            o["otherSubrecords"] = other;
        }
        if (v.Problem != null) o["problem"] = v.Problem;
        return o;
    }

    /// <summary>The counts a --plugin listing prints once at the end.</summary>
    public sealed record Summary(int Navmeshes, int NavmeshesFit, long Vertices, long Triangles, int Maps, int Entries, int EntriesFit, int Unread, int Deleted);

    public static Summary Summarize(IEnumerable<NavmeshView> views)
    {
        var all = views.Where(v => v.NotNavmesh == null).ToList();
        var l = all.Where(v => !v.Deleted).ToList();
        var nv = l.Where(v => v.Nvnm != null).Select(v => v.Nvnm!).ToList();
        var maps = l.Where(v => v.Navi != null).Select(v => v.Navi!).ToList();
        return new(nv.Count, nv.Count(n => n.Fits), nv.Where(n => n.Fits).Sum(n => n.Vertices ?? 0), nv.Where(n => n.Fits).Sum(n => n.Triangles ?? 0),
                   maps.Count, maps.Sum(m => m.Entries.Count), maps.Sum(m => m.Entries.Count(e => e.Fits)), l.Count(v => v.Nvnm == null && v.Navi == null), all.Count - l.Count);
    }

    public static string SummaryLine(Summary s) =>
        $"navmesh: {s.Navmeshes:N0} navmesh{(s.Navmeshes == 1 ? "" : "es")} read ({s.NavmeshesFit:N0} fit the known layout; " +
        $"{s.Vertices:N0} {(s.Vertices == 1 ? "vertex" : "vertices")}, {s.Triangles:N0} triangle{(s.Triangles == 1 ? "" : "s")}); {s.Maps:N0} navmesh info map{(s.Maps == 1 ? "" : "s")} " +
        $"({s.Entries:N0} entr{(s.Entries == 1 ? "y" : "ies")}, {s.EntriesFit:N0} fit)" +
        (s.Unread > 0 ? $"; {s.Unread:N0} couldn't be read" : "") +
        (s.Deleted > 0 ? $"; {s.Deleted:N0} deleted (no data)" : "");

    public static JsonObject SummaryJson(Summary s) => new()
    {
        ["navmeshes"] = s.Navmeshes, ["navmeshesFit"] = s.NavmeshesFit, ["vertices"] = s.Vertices, ["triangles"] = s.Triangles,
        ["infoMaps"] = s.Maps, ["entries"] = s.Entries, ["entriesFit"] = s.EntriesFit, ["unread"] = s.Unread, ["deleted"] = s.Deleted,
    };
}
