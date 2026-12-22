// Moved persistent references (0.31.0; the design is in NOTES.md, 0.31.0 "Plan step 5").
// A save that has seen a persistent reference keeps the place the reference had in the build the save was made with, so
// a later build that moves it (and keeps its FormID) has no effect on that save. This compares a plugin's own placed
// references with an older build of the same plugin and lists each persistent one that kept its FormID but moved:
// its position by more than 0.01, a rotation axis by more than 0.01 radians (angles wrap at 2 pi), or to another cell
// (except when the persistent flag differs, both builds put it in the same world and one has it under that world's
// persistent cell: the flag alone moves an exterior reference to the world's persistent cell).
// Read only: one header walk per plugin; only the placed records' bodies (and own cells' EditorIDs) are read.
// Used by diff (always on) and by release --moved-since (WARNING, or PROBLEM with --moved-as-problem).
using System.Text.Json.Nodes;

namespace SfModCheck;

/// <summary>Where one placed reference is in one build: header flags, the cell it sits under (null = none), its
/// DATA position and rotation (null when DATA couldn't be read), and the world it sits under (null for an interior
/// reference; 0.32.0 code review).</summary>
public sealed record RefPlace(string Sig, uint Flags, RecKey? Cell, float[]? Position, float[]? Rotation, string? EditorId, RecKey? World = null)
{
    public bool Persistent => (Flags & MovedRefs.PersistentFlag) != 0;
    public bool Deleted => (Flags & SfModCheck.Flags.Deleted) != 0;
}

/// <summary>The placed references of one plugin, by local ID (masked as Mutagen's FormKey has it), and its own cells' EditorIDs.</summary>
public sealed class RefPlaces
{
    public required string Path { get; init; }
    public Dictionary<uint, RefPlace> Refs { get; } = [];
    public Dictionary<uint, string> CellNames { get; } = [];
    /// <summary>0.32.0: the worlds' persistent cells the plugin holds (its own or a master's, each a CELL directly in a
    /// world-children group).</summary>
    public HashSet<RecKey> WorldPersistentCells { get; } = [];
}

/// <summary>One reference that moved between two builds.</summary>
public sealed record MovedRef(uint Local, string Sig, string? EditorId, RefPlace Old, RefPlace New, double Distance, bool RotationChanged, bool CellChanged);

/// <summary>What the compare found for one plugin: the moved references, how many persistent references were compared,
/// and how many couldn't be compared because a build's DATA couldn't be read.</summary>
public sealed record MovedResult(List<MovedRef> Moved, int Compared, int NotRead);

public static class MovedRefs
{
    public const string Rule = "moved-ref";
    public const uint PersistentFlag = 0x400;
    /// <summary>The fixed tolerances (NOTES "Plan step 5"): a rebuilt plugin writes the same floats, so more than this is a real move.</summary>
    public const double PositionTolerance = 0.01, RotationTolerance = 0.01;

    /// <summary>The record types of placed objects (each has a DATA field of position and rotation).</summary>
    public static readonly HashSet<string> PlacedTypes = ["REFR", "ACHR", "PGRE", "PMIS", "PARW", "PBAR", "PBEA", "PCON", "PFLA", "PHZD"];

    /// <summary>Reads the plugin's own placed references. masterHeader finds a master's header by name (null = not
    /// found, taken as full). Returns null and the reason when the file isn't a plugin or can't be read to the end.</summary>
    public static RefPlaces? Read(string path, Func<string, RawHeader?> masterHeader, out string? error)
    {
        error = null;
        var h = RawHeader.Read(path);
        if (h == null) { error = $"{System.IO.Path.GetFileName(path)} is not a plugin: it doesn't start with a TES4 header"; return null; }
        var styles = new Dictionary<string, Style>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in h.Masters)
            if (!styles.ContainsKey(m)) styles[m] = (BuildKit.GameData.IsPlainPluginName(m) ? masterHeader(m) : null)?.Style ?? Style.Full;
        var ids = new IdMap("", h.Style, h.Masters.Select(m => (m, styles[m])));
        RecKey KeyOf(uint fid)
        {
            var (file, local, _, _) = ids.DecodeAsRead(fid);   // past the end of the master list: the plugin's own (0.36.0)
            return file.Length == 0 ? new RecKey("", IdMap.Mask(local, h.Style)) : new RecKey(file.ToLowerInvariant(), IdMap.Mask(local, styles[file]));
        }
        var places = new RefPlaces { Path = path };
        using var f = new RawFile(path);
        var w = new RawWalker(f, deep: false, (_, _, _) => { });
        w.OnRecord = rec =>
        {
            bool placed = PlacedTypes.Contains(rec.Sig);
            if (!placed && rec.Sig != "CELL") return;
            if (rec.Sig == "CELL" && w.CurrentGroupType == 1) places.WorldPersistentCells.Add(KeyOf(rec.FormId));
            if (KeyOf(rec.FormId) is not { Own: true } key) return;
            byte[]? body = Body(f, rec);
            if (rec.Sig == "CELL")
            {
                if (body != null && RecordIndex.EditorId(body) is { Length: > 0 } cellName) places.CellNames.TryAdd(key.Local, cellName);
                return;
            }
            float[]? pos = null, rot = null;
            string? edid = null;
            if (body != null)
            {
                edid = RecordIndex.EditorId(body);
                foreach (var (type, data) in Subrecords.Parse(body, out _))
                {
                    if (type != "DATA") continue;
                    if (data.Length >= 24)
                    {
                        pos = [BitConverter.ToSingle(data, 0), BitConverter.ToSingle(data, 4), BitConverter.ToSingle(data, 8)];
                        rot = [BitConverter.ToSingle(data, 12), BitConverter.ToSingle(data, 16), BitConverter.ToSingle(data, 20)];
                    }
                    break;
                }
            }
            RecKey? cell = w.CurrentCell is { } c ? KeyOf(c) : null;
            RecKey? world = w.CurrentWorld is { } wf ? KeyOf(wf) : null;
            places.Refs.TryAdd(key.Local, new RefPlace(string.Intern(rec.Sig), rec.Flags, cell, pos, rot, edid, world));
        };
        w.Walk();
        if (w.StoppedEarly != null) { error = $"{System.IO.Path.GetFileName(path)} can't be read to the end ({w.StoppedEarly})"; return null; }
        return places;
    }

    /// <summary>A record's body, unpacked when compressed; null when it can't be read.</summary>
    static byte[]? Body(RawFile f, RawRecord rec)
    {
        if (rec.Size > int.MaxValue) return null;
        ReadOnlySpan<byte> stored = f.Span(rec.Offset + 24, (int)rec.Size);
        if ((rec.Flags & Flags.Compressed) != 0) return Subrecords.Decompress(stored, out _);
        return stored.ToArray();
    }

    /// <summary>The persistent references in both builds (same type, not deleted now) that moved.</summary>
    public static MovedResult Compare(RefPlaces oldB, RefPlaces newB)
    {
        var moved = new List<MovedRef>();
        int compared = 0, notRead = 0;
        foreach (var (local, n) in newB.Refs.OrderBy(x => x.Key))
        {
            if (!oldB.Refs.TryGetValue(local, out var o) || o.Sig != n.Sig || n.Deleted) continue;
            if (!o.Persistent && !n.Persistent) continue;
            if (o.Position == null || n.Position == null || o.Rotation == null || n.Rotation == null) { notRead++; continue; }
            compared++;
            double dist = Math.Sqrt(Enumerable.Range(0, 3).Sum(i => Math.Pow((double)n.Position[i] - o.Position[i], 2)));
            bool rotChanged = Enumerable.Range(0, 3).Any(i => AngleDiff(o.Rotation[i], n.Rotation[i]) > RotationTolerance);
            // A persistent exterior reference sits under the world's persistent cell, so turning the flag on or off changes
            // its cell even when it stays put (Round 5 B3): then only its position and rotation count. 0.32.0 (V review of
            // 0.31.1): only when one side's cell is a world's persistent cell, so a flip plus a move to another cell (an
            // interior one, at the same coordinates) is still listed. 0.32.0 code review: and only when both builds put it
            // in the same world, so a flip plus a move into an interior or another world is listed too.
            bool flipIntoWorld = o.Persistent != n.Persistent && o.World is { } ow && ow == n.World
                && (o.Cell is { } oc && oldB.WorldPersistentCells.Contains(oc) || n.Cell is { } nc && newB.WorldPersistentCells.Contains(nc));
            bool cellChanged = !flipIntoWorld && o.Cell != n.Cell;
            if (dist > PositionTolerance || rotChanged || cellChanged || double.IsNaN(dist))
                moved.Add(new MovedRef(local, n.Sig, n.EditorId ?? o.EditorId, o, n, dist, rotChanged, cellChanged));
        }
        return new MovedResult(moved, compared, notRead);
    }

    /// <summary>release --moved-since: each release plugin against the older build's plugin of the same file name. One
    /// finding per moved reference (WARNING, or PROBLEM with --moved-as-problem) and one NOTE per plugin with the counts.
    /// An older build that can't be read, or one where no release plugin has a same-named partner, is a finding at the
    /// same level: the check was asked for and didn't run.</summary>
    public static IEnumerable<ReleaseFinding> Release(ReleaseContext c)
    {
        if (c.Options.MovedSince is not { } since) return [];
        var level = c.Options.MovedAsProblem ? Level.Problem : Level.Warning;
        var findings = new List<ReleaseFinding>();
        var full = System.IO.Path.GetFullPath(since);
        var oldName = System.IO.Path.GetFileName(full.TrimEnd('\\', '/'));
        if (DiffCommand.KindOf(full) is not { } kind)
        {
            findings.Add(new(level, Rule, $"the older build {SafeText.OneLine(oldName)} is gone or isn't a plugin, archive or folder, so no moved-reference check ran"));
            return findings;
        }
        var input = new DiffInput { Path = full, Kind = kind };
        // 0.33.0 (code review round 2): an older build in the Data folder, and the masters' headers, come from the
        // mirror's copy like every other release step (c.PluginDir is the Data folder itself when the mirror is off)
        try { DiffCommand.Gather(input, System.IO.Path.Combine(c.Work, "moved-since"), c.DataDir, c.PluginDir); }
        catch (Exception e) when (TriageCommand.IsFileSystem(e) || e is InvalidDataException or SharpCompress.Common.InvalidFormatException
                                      or SharpCompress.Common.ArchiveException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"moved-since: {full}: {e}");
            findings.Add(new(level, Rule, $"the older build can't be read, so no moved-reference check ran: {SafeText.OneLine(oldName)}: {SafeText.OneLine(e.Message)} " +
                                          "(give --moved-since the plugin, archive or folder of the build players have now)"));
            return findings;
        }
        var oldPlugins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in input.Files.Where(f => RelPath.Extension(f).ToLowerInvariant() is ".esm" or ".esp" or ".esl").Order(StringComparer.Ordinal))
            oldPlugins.TryAdd(RelPath.FileName(rel)!, input.Full(rel));
        Log.Write($"moved-since: {oldPlugins.Count} plugin(s) in the older build: {string.Join(", ", oldPlugins.Keys)}");
        var oldLook = DiffCommand.MasterLookup(input, c.PluginDir, "older build");
        var cache = new Dictionary<string, RawHeader?>(StringComparer.OrdinalIgnoreCase);
        RawHeader? NewLook(string name)
        {
            if (cache.TryGetValue(name, out var hit)) return hit;
            RawHeader? h = null;
            var here = c.AllPlugins.FirstOrDefault(p => string.Equals(System.IO.Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase));
            try
            {
                if (here != null) h = RawHeader.Read(here);
                foreach (var md in c.Options.MastersDirs)
                    if (h == null && File.Exists(DiffCommand.InFolder(md, name))) h = RawHeader.Read(DiffCommand.InFolder(md, name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"moved-since: master {name} can't be read: {e.Message}"); }
            return cache[name] = h ?? oldLook(name);
        }
        int paired = 0;
        foreach (var plugin in c.AllPlugins)
        {
            var name = System.IO.Path.GetFileName(plugin);
            if (!oldPlugins.TryGetValue(name, out var oldPath))
            {
                findings.Add(new(Level.Note, Rule, $"{name}: not in the older build {SafeText.OneLine(oldName)}, so its references weren't checked for moves"));
                continue;
            }
            paired++;
            RefPlaces? o, n;
            string? err;
            try
            {
                o = Read(oldPath, oldLook, out err);
                n = o == null ? null : Read(plugin, NewLook, out err);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { o = n = null; err = e.Message; }
            if (o == null || n == null)
            {
                findings.Add(new(level, Rule, $"{name}: not checked for moved references: {SafeText.OneLine(err ?? "it can't be read")}") { Plugin = name });
                continue;
            }
            var r = Compare(o, n);
            foreach (var m in r.Moved)
                findings.Add(new(level, Rule, $"{name}: {Line(m, name, oldName, o, n)}") { Plugin = name, Subject = m.Local.ToString("X6") });
            findings.Add(new(Level.Note, Rule, $"{name}: {r.Compared:N0} persistent reference{(r.Compared == 1 ? "" : "s")} compared with {SafeText.OneLine(oldName)}, " +
                                               $"{r.Moved.Count:N0} moved" + (r.NotRead > 0 ? $"; {r.NotRead:N0} not checked (a position couldn't be read)" : "")));
            Log.Write($"moved-since: {name}: {r.Compared} compared, {r.Moved.Count} moved, {r.NotRead} not read");
        }
        // The check was asked for and nothing could be compared (Round 5 B2): say so at the requested level, not only in NOTEs.
        // 0.36.0: a release without a plugin has nothing to compare, which is no fault of the older build.
        if (!c.AllPlugins.Any())
            findings.Add(new(Level.Note, Rule, $"the release has no plugin, so there are no references to compare with {SafeText.OneLine(oldName)}"));
        else if (paired == 0)
        {
            Log.Write("moved-since: no release plugin pairs with the older build, so no moved-reference check ran");
            findings.Add(new(level, Rule, $"no release plugin has a plugin of the same file name in the older build {SafeText.OneLine(oldName)}, so no moved-reference check ran " +
                                          "(--moved-since pairs plugins by file name; give it the build players have now)"));
        }
        return findings;
    }

    /// <summary>diff: reads both versions of a paired plugin and fills d.Moved and d.MovedLines (or d.MovedNote).</summary>
    public static void Fill(PluginDiff d, string plugin, string oldName, Func<string, RawHeader?> oldHeaders, Func<string, RawHeader?> newHeaders)
    {
        var o = Read(d.Old.Path, oldHeaders, out var e1);
        var n = o == null ? null : Read(d.New.Path, newHeaders, out e1);
        if (o == null || n == null) { d.MovedNote = e1; Log.Write($"{plugin}: moved references not checked: {e1}"); return; }
        d.Moved = Compare(o, n);
        foreach (var m in d.Moved.Moved) d.MovedLines.Add(Line(m, plugin, oldName, o, n));
        Log.Write($"{plugin}: moved references: {d.Moved.Compared} persistent references compared, {d.Moved.Moved.Count} moved, {d.Moved.NotRead} not read");
    }

    /// <summary>The smallest difference between two angles in radians (2 pi and 0 are the same angle); NaN counts as a change.</summary>
    public static double AngleDiff(float a, float b)
    {
        double d = Math.Abs(((double)b - a) % (2 * Math.PI));
        if (double.IsNaN(d)) return double.PositiveInfinity;
        return Math.Min(d, 2 * Math.PI - d);
    }

    static string N(float v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
    static string Vec(float[] v) => $"({N(v[0])}, {N(v[1])}, {N(v[2])})";

    static string Cell(RecKey? k, RefPlaces names, string self) =>
        k is not { } key ? "(no cell)"
        : key.Own && names.CellNames.TryGetValue(key.Local, out var n) ? $"{n} [{key.Show(self)}]"
        : key.Show(self);

    /// <summary>The advice every moved-reference line ends with.</summary>
    public const string Advice = "A save that has seen this reference keeps its old place; give it a new FormID, or test on a character that never loaded the mod.";

    /// <summary>One moved reference as a line (without the plugin's name): what moved and how, then what to do.</summary>
    public static string Line(MovedRef m, string plugin, string oldName, RefPlaces oldB, RefPlaces newB)
    {
        var parts = new List<string> { $"{Vec(m.Old.Position!)} -> {Vec(m.New.Position!)}, {m.Distance.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} m" };
        if (m.RotationChanged) parts.Add($"rotation {Vec(m.Old.Rotation!)} -> {Vec(m.New.Rotation!)}");
        if (m.CellChanged) parts.Add($"cell {Cell(m.Old.Cell, oldB, plugin)} -> {Cell(m.New.Cell, newB, plugin)}");
        return $"persistent reference {m.Local:X6} {SafeText.OneLine(m.EditorId ?? "(no EditorID)")} ({m.Sig}) moved since {SafeText.OneLine(oldName)}: " +
               $"{string.Join("; ", parts)}. {Advice}";
    }

    /// <summary>The diff report's JSON for one plugin's moved references (diff's snake_case keys).</summary>
    public static JsonArray Json(MovedResult r, string self)
    {
        static JsonNode? F(float x) => float.IsFinite(x) ? JsonValue.Create(x) : null;   // JSON has no NaN
        static JsonArray V(float[]? v) => v == null ? [] : [F(v[0]), F(v[1]), F(v[2])];
        static string? K(RecKey? k, string self) => k?.Show(self);
        var a = new JsonArray();
        foreach (var m in r.Moved)
            a.Add(new JsonObject
            {
                ["key"] = new RecKey("", m.Local).Show(self), ["type"] = m.Sig, ["editor_id"] = m.EditorId,
                ["old_cell"] = K(m.Old.Cell, self), ["new_cell"] = K(m.New.Cell, self),
                ["old_position"] = V(m.Old.Position), ["new_position"] = V(m.New.Position),
                ["old_rotation"] = V(m.Old.Rotation), ["new_rotation"] = V(m.New.Rotation),
                ["distance"] = double.IsFinite(m.Distance) ? Math.Round(m.Distance, 4) : null,
                ["rotation_changed"] = m.RotationChanged, ["cell_changed"] = m.CellChanged,
            });
        return a;
    }
}
