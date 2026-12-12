// Triage, Replaces vanilla (0.32.0): what each replaced game file changes and what in the game names it. Design:
// NOTES.md "0.32.0 (unreleased): what replaced game files change and reach".
// For each file the mod replaces, the game's copy is read from the official archive VanillaIndex names (Ba2Command)
// and compared with the mod's copy: same bytes, same text, the lines added and removed (files that read as plain text),
// or only the sizes (binary). Then the records of the game's official masters (Starfield.esm, the DLC and Creations
// masters, not the BlueprintShips-*.esm blueprint files) and of the mod's own plugins are searched raw for the path
// (without its first folder, as records store it; a script by its script name), and so are the game's animation text
// files (meshes\animtextdata\) and the mod's own files. An animation list, which the game finds by the number in its
// name, is traced through the graphs it names. What triage can't trace (sound IDs, textures through materials) is
// named, never guessed. Read-only: nothing is written but the report. It is evidence for a person to read.
using System.Buffers;
using System.Diagnostics;
using System.Text;

namespace SfModCheck;

public static class TriageReach
{
    /// <summary>Each file's added and removed lines are cut at this many rows; one more row counts the rest.</summary>
    public const int MaxDiffLines = 200;
    /// <summary>Records and files listed per replaced file; one more row counts the rest.</summary>
    public const int MaxNamesPerFile = 50;
    /// <summary>Text files that differ get a NOTE each up to this many; one more NOTE counts the rest.</summary>
    public const int MaxTextNotes = 25;
    /// <summary>Replaced files compared with the game's copy; the rest are listed as not compared.</summary>
    public const int MaxCompared = 2000;
    /// <summary>A file larger than this (either copy) is compared by size only.</summary>
    public const long MaxCompareBytes = 512L << 20;
    /// <summary>A file larger than this isn't read as text.</summary>
    public const long MaxTextBytes = 16L << 20;
    /// <summary>The line diff stops after this many added and removed lines and compares the lines as sets.</summary>
    public const int MaxDiffEdits = 2000;
    /// <summary>A line's text in the table is cut at this many characters.</summary>
    public const int MaxLineChars = 300;
    /// <summary>One file searched for names (the game's animation files, the mod's own files) at most this size.</summary>
    public const long MaxSearchFileBytes = 64L << 20;
    /// <summary>The mod's own files searched for names, in all.</summary>
    public const long MaxSearchTotalBytes = 1L << 30;
    /// <summary>The graphs taken from one animation list.</summary>
    const int MaxGraphsPerList = 10;

    public const string CompareTable = "Replaced files compared with the game's copy";
    public const string LinesTable = "Lines the mod adds and removes";
    public const string NamesTable = "Records and files that name the replaced files";

    /// <summary>Files that can't name a path, skipped in the search of the mod's own files.</summary>
    static readonly HashSet<string> MediaExts = new(StringComparer.Ordinal)
    {
        ".dds", ".wem", ".bnk", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".tga", ".wav", ".ogg", ".mp3", ".xwm", ".bk2",
        ".dll", ".exe", ".asi", ".pdf", ".zip", ".7z", ".rar", ".esm", ".esp", ".esl", ".ba2",
    };

    public enum Kind { Path, Script, Graph, AgxName }

    /// <summary>One thing searched for: the text (lower case, backslashes), what it stands for, and the replaced file it
    /// belongs to. Via is the graph an animation list names (Kind.Graph).</summary>
    public sealed record Needle(string Text, Kind Kind, string Owner, string? Via);

    /// <summary>Something that names a replaced file: a record (Plugin, Record, Field) or a file (In, File).</summary>
    public sealed record Name(string Owner, string NamedBy, string In, string How, bool IsRecord, string Plugin, string Sig);

    /// <summary>The outcome of comparing one replaced file with the game's copy.</summary>
    public sealed class Comparison
    {
        public required TriageFiles.Replaced Hit { get; init; }
        public long? ModSize, GameSize;
        public string Outcome = "";
        public bool Compared, Same, TextDiffers;
        public int Added, Removed;
        public bool AsSets;
        public List<(bool Added, int Line, string Text)> Lines = new();
        /// <summary>The game's copy, kept for an animation list (its graphs are read from it).</summary>
        public byte[]? GameBytes;
    }

    // ---------------------------------------------------------------- entry

    /// <summary>Adds the three tables and the NOTEs for the replaced files (hits) to the Replaces vanilla section.</summary>
    public static void Run(TriageContext c, List<TriageFiles.Replaced> hits, VanillaIndex index, Action<string, string> note)
    {
        var sw = Stopwatch.StartNew();
        var archives = new ArchiveCache(c);
        try
        {
            var comps = Compare(c, hits, archives);
            var needles = Needles(comps);
            var names = new List<Name>();
            var unread = new List<string>();
            var searched = SearchPlugins(c, needles.Where(n => n.Kind != Kind.AgxName).ToList(), names, unread);
            var gameFiles = hits.Any(h => h.Path.StartsWith("meshes\\", StringComparison.Ordinal))
                ? SearchGameFiles(c, index, archives, needles.Where(n => n.Kind is Kind.Path or Kind.AgxName).ToList(), names, unread) : 0;
            var modFiles = SearchModFiles(c, archives, needles.Where(n => n.Kind is Kind.Path or Kind.AgxName).ToList(), names, unread);
            Log.Write($"triage reach: {comps.Count} compared, {needles.Count} names searched, {names.Count} found, {sw.Elapsed.TotalSeconds:F1} s");
            Report(c, comps, needles, names, searched, gameFiles, modFiles, unread, sw.Elapsed, note);
        }
        finally { archives.Dispose(); }
    }

    // ---------------------------------------------------------------- archives

    /// <summary>The archives read in this run (the game's and the mod's), each opened once, with its entries by name.</summary>
    sealed class ArchiveCache(TriageContext c) : IDisposable
    {
        readonly Dictionary<string, (Ba2Command.Index? Index, Dictionary<string, Ba2Command.Item>? Items, FileStream? Stream, string? Error)> open = new(StringComparer.Ordinal);

        /// <summary>The archive at this full path: its index, its entries by name and an open stream, or why not.</summary>
        public (Ba2Command.Index? Index, Dictionary<string, Ba2Command.Item>? Items, FileStream? Stream, string? Error) Get(string full)
        {
            if (open.TryGetValue(full, out var have)) return have;
            try
            {
                var idx = Ba2Command.Read(full);
                var items = new Dictionary<string, Ba2Command.Item>(StringComparer.Ordinal);
                foreach (var it in idx.Items) items.TryAdd(it.Name, it);
                var s = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                return open[full] = (idx, items, s, null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Log.Write($"triage reach: {full} can't be read: {e.Message}");
                return open[full] = (null, null, null, e.Message);
            }
        }

        /// <summary>The full path of one of the game's archives in Data (its name matched ignoring case).</summary>
        public string? GameArchive(string name) => c.DataFind(name);

        public void Dispose()
        {
            foreach (var (_, v) in open) v.Stream?.Dispose();
            open.Clear();
        }
    }

    // ---------------------------------------------------------------- compare

    static List<Comparison> Compare(TriageContext c, List<TriageFiles.Replaced> hits, ArchiveCache archives)
    {
        var list = new List<Comparison>();
        foreach (var h in hits)
        {
            var cmp = new Comparison { Hit = h };
            list.Add(cmp);
            if (list.Count > MaxCompared) { cmp.Outcome = $"not compared: more than {MaxCompared:N0} replaced files"; continue; }
            try { CompareOne(c, cmp, archives); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // 0.32.0 code review: a copy that can't be read is not compared, whatever CompareOne had set
                cmp.Compared = cmp.Same = cmp.TextDiffers = false;
                cmp.Outcome = $"not compared: {SafeText.OneLine(e.Message)}";
            }
            Log.Write($"triage reach: {h.Path} ({(h.Loose ? "loose" : h.ModFile)} vs {h.GameArchive}): {cmp.Outcome}");
        }
        return list;
    }

    static void CompareOne(TriageContext c, Comparison cmp, ArchiveCache archives)
    {
        var h = cmp.Hit;
        // the game's copy
        var gamePath = archives.GameArchive(h.GameArchive);
        if (gamePath == null) { cmp.Outcome = $"not compared: {h.GameArchive} isn't in the game's Data folder now"; return; }
        var g = archives.Get(gamePath);
        if (g.Error != null) { cmp.Outcome = $"not compared: the game's archive can't be read ({SafeText.OneLine(g.Error)})"; return; }
        if (!g.Items!.TryGetValue(h.Path, out var gameItem)) { cmp.Outcome = "not compared: the game's archive doesn't list it"; return; }
        bool gameTexture = g.Index!.Type != "GNRL";
        if (!gameTexture) cmp.GameSize = gameItem.Size;

        // the mod's copy
        Func<byte[]>? readMod = null;
        string? modWhy = null;
        if (h.Loose)
        {
            var full = c.Full(h.ModFile);
            if (c.BehindLink(full) || !File.Exists(full)) modWhy = "the mod's copy can't be read";
            else
            {
                cmp.ModSize = new FileInfo(full).Length;
                readMod = () => File.ReadAllBytes(full);
            }
        }
        else
        {
            var m = archives.Get(c.Full(h.ModFile));
            if (m.Error != null) modWhy = $"the mod's archive can't be read ({SafeText.OneLine(m.Error)})";
            else if (!m.Items!.TryGetValue(h.Path, out var modItem)) modWhy = "the mod's archive doesn't list it";
            else if (m.Index!.Type != "GNRL") modWhy = "the mod's copy is in a texture archive, which triage doesn't unpack";
            else
            {
                cmp.ModSize = modItem.Size;
                var (mi, ms) = (m.Index, m.Stream!);
                readMod = () => Ba2Command.EntryBytes(ms, mi, modItem, MaxCompareBytes);
            }
        }
        if (gameTexture) { cmp.Outcome = "not compared: the game's copy is in a texture archive, which triage doesn't unpack (its size there leaves out the DDS header)"; return; }
        if (modWhy != null) { cmp.Outcome = "not compared: " + modWhy; return; }
        if (cmp.ModSize > MaxCompareBytes || cmp.GameSize > MaxCompareBytes)
        {
            cmp.Outcome = $"not compared: larger than {MaxCompareBytes >> 20:N0} MB";
            return;
        }
        bool list = IsAnimationList(h.Path);
        cmp.Compared = true;
        // sizes that differ settle a file too large to read as text without reading it
        if (cmp.ModSize != cmp.GameSize && !(cmp.ModSize <= MaxTextBytes && cmp.GameSize <= MaxTextBytes))
        {
            if (list) cmp.GameBytes = Ba2Command.EntryBytes(g.Stream!, g.Index, gameItem, MaxCompareBytes);
            cmp.Outcome = "differs";
            return;
        }
        byte[] gameBytes = Ba2Command.EntryBytes(g.Stream!, g.Index, gameItem, MaxCompareBytes);
        if (list) cmp.GameBytes = gameBytes;
        var modBytes = readMod!();
        if (modBytes.AsSpan().SequenceEqual(gameBytes)) { cmp.Same = true; cmp.Outcome = "same bytes"; return; }
        var a = TextLines(gameBytes);
        var b = a == null ? null : TextLines(modBytes);
        if (a == null || b == null) { cmp.Outcome = "differs"; return; }
        if (a.SequenceEqual(b, StringComparer.Ordinal))
        {
            cmp.Same = true;
            cmp.Outcome = "same text (only line endings or a byte-order mark differ)";
            return;
        }
        cmp.TextDiffers = true;
        var lines = DiffLines(a, b, out cmp.AsSets);
        cmp.Lines = lines;
        cmp.Added = lines.Count(l => l.Added);
        cmp.Removed = lines.Count - cmp.Added;
        cmp.Outcome = cmp.AsSets ? "text differs (too much to line up: lines compared as sets)" : "text differs";
    }

    static bool IsAnimationList(string path) =>
        path.StartsWith("meshes\\animtextdata\\animationfiledata\\", StringComparison.Ordinal) ||
        path.StartsWith("meshes\\animtextdata\\animationoffsets\\", StringComparison.Ordinal);

    static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>The file's lines when it reads as plain text (valid UTF-8, a BOM allowed, no NUL or other control
    /// character but tab, CR, LF and form feed, at most MaxTextBytes), without their CR; null otherwise. A final
    /// line ending doesn't make an empty last line.</summary>
    public static string[]? TextLines(byte[] bytes)
    {
        if (bytes.Length > MaxTextBytes) return null;
        foreach (var x in bytes)
            if (x < 0x20 && x is not ((byte)'\t' or (byte)'\r' or (byte)'\n' or 0x0C) || x == 0x7F) return null;
        string s;
        try { s = StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return null; }
        if (s.Length > 0 && s[0] == (char)0xFEFF) s = s[1..];
        var lines = s.Split('\n');
        for (int i = 0; i < lines.Length; i++) if (lines[i].EndsWith('\r')) lines[i] = lines[i][..^1];
        if (lines.Length > 0 && lines[^1].Length == 0) lines = lines[..^1];
        return lines;
    }

    /// <summary>The lines removed from a (the game's copy) and added in b (the mod's), in order, each with its line
    /// number (1-based; in b for an added line, in a for a removed one). Myers' diff on the part between the common
    /// start and end; past MaxDiffEdits edits the lines are compared as sets (asSets true): each line in one copy more
    /// often than in the other, at its first unmatched places.</summary>
    public static List<(bool Added, int Line, string Text)> DiffLines(string[] a, string[] b, out bool asSets)
    {
        asSets = false;
        int pre = 0;
        while (pre < a.Length && pre < b.Length && a[pre] == b[pre]) pre++;
        int post = 0;
        while (post < a.Length - pre && post < b.Length - pre && a[^(post + 1)] == b[^(post + 1)]) post++;
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int Id(string s) { if (!ids.TryGetValue(s, out var v)) ids[s] = v = ids.Count; return v; }
        var x = new int[a.Length - pre - post];
        var y = new int[b.Length - pre - post];
        for (int i = 0; i < x.Length; i++) x[i] = Id(a[pre + i]);
        for (int i = 0; i < y.Length; i++) y[i] = Id(b[pre + i]);
        var ops = Myers(x, y, MaxDiffEdits);
        var result = new List<(bool, int, string)>();
        if (ops != null)
        {
            foreach (var (added, i) in ops)
                result.Add(added ? (true, pre + i + 1, b[pre + i]) : (false, pre + i + 1, a[pre + i]));
            return result;
        }
        asSets = true;
        var left = new Dictionary<int, int>();
        foreach (var v in y) left[v] = left.GetValueOrDefault(v) + 1;
        var removed = new List<int>();
        for (int i = 0; i < x.Length; i++)
            if (left.GetValueOrDefault(x[i]) > 0) left[x[i]]--; else removed.Add(i);
        left.Clear();
        foreach (var v in x) left[v] = left.GetValueOrDefault(v) + 1;
        var added2 = new List<int>();
        for (int i = 0; i < y.Length; i++)
            if (left.GetValueOrDefault(y[i]) > 0) left[y[i]]--; else added2.Add(i);
        foreach (var i in removed) result.Add((false, pre + i + 1, a[pre + i]));
        foreach (var i in added2) result.Add((true, pre + i + 1, b[pre + i]));
        return result;
    }

    /// <summary>Myers' O(ND) diff: the edits turning a into b, in order, as (added, index): an added line's index in b,
    /// a removed line's in a. Null when it needs more than maxD edits.</summary>
    static List<(bool Added, int Index)>? Myers(int[] a, int[] b, int maxD)
    {
        int n = a.Length, m = b.Length;
        if (n == 0 || m == 0)
        {
            if (n + m > maxD) return null;
            return n == 0 ? Enumerable.Range(0, m).Select(i => (true, i)).ToList() : Enumerable.Range(0, n).Select(i => (false, i)).ToList();
        }
        int max = Math.Min(n + m, maxD);
        int off = max + 1;
        var v = new int[2 * max + 3];
        var trace = new List<int[]>();
        int found = -1;
        for (int d = 0; d <= max && found < 0; d++)
        {
            // V as it was before this step, for k in -d..d (what the walk back reads)
            var snap = new int[2 * d + 1];
            Array.Copy(v, off - d, snap, 0, 2 * d + 1);
            trace.Add(snap);
            for (int k = -d; k <= d; k += 2)
            {
                int xx = k == -d || (k != d && v[off + k - 1] < v[off + k + 1]) ? v[off + k + 1] : v[off + k - 1] + 1;
                int yy = xx - k;
                while (xx < n && yy < m && a[xx] == b[yy]) { xx++; yy++; }
                v[off + k] = xx;
                if (xx >= n && yy >= m) { found = d; break; }
            }
        }
        if (found < 0) return null;
        var ops = new List<(bool, int)>();
        int x = n, y = m;
        for (int d = found; d > 0; d--)
        {
            var s = trace[d];
            int at(int k) => s[k + d];
            int k = x - y;
            int pk = k == -d || (k != d && at(k - 1) < at(k + 1)) ? k + 1 : k - 1;
            int px = at(pk), py = px - pk;
            while (x > px && y > py) { x--; y--; }
            if (x == px) ops.Add((true, py)); else ops.Add((false, px));
            x = px; y = py;
        }
        ops.Reverse();
        return ops;
    }

    // ---------------------------------------------------------------- what to search for

    static List<Needle> Needles(List<Comparison> comps)
    {
        var list = new List<Needle>();
        var seen = new HashSet<(string, Kind, string, string?)>();
        void Add(string text, Kind kind, string owner, string? via = null)
        {
            if (text.Length < 3) return;
            if (seen.Add((text, kind, owner, via))) list.Add(new Needle(text, kind, owner, via));
        }
        foreach (var cmp in comps)
        {
            var p = cmp.Hit.Path;
            var ext = RelPath.Extension(p);
            if (ext is ".wem" or ".bnk") continue;
            if (p.StartsWith("scripts\\", StringComparison.Ordinal) && ext == ".pex")
            {
                Add(TriageFiles.ScriptName(p), Kind.Script, p);
                continue;
            }
            var slash = p.IndexOf('\\');
            Add(slash < 0 ? p : p[(slash + 1)..], Kind.Path, p);
            if (ext == ".agx") Add(">" + RelPath.FileNameWithoutExtension(p) + "<", Kind.AgxName, p);
            if (IsAnimationList(p) && cmp.GameBytes != null)
                foreach (var graph in GraphsIn(cmp.GameBytes).Take(MaxGraphsPerList))
                    Add(graph, Kind.Graph, p, graph);
        }
        return list;
    }

    static readonly SearchValues<char> PathChars = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-. \\/");

    /// <summary>The .agx graph paths named inside an animation list, in the form records store them
    /// ("animtextdata\tables\graphs\furniture.agx": lower case, backslashes, from "animtextdata\" on).</summary>
    public static List<string> GraphsIn(byte[] bytes)
    {
        var text = Encoding.Latin1.GetString(bytes);
        var found = new List<string>();
        int at = 0;
        while ((at = text.IndexOf(".agx", at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int start = at;
            while (start > 0 && PathChars.Contains(text[start - 1])) start--;
            var path = Ba2Names.Normalize(text[start..(at + 4)].Trim());
            at += 4;
            var i = path.IndexOf("animtextdata\\", StringComparison.Ordinal);
            if (i < 0) continue;
            path = path[i..];
            if (!found.Contains(path)) found.Add(path);
        }
        return found;
    }

    // ---------------------------------------------------------------- the search

    /// <summary>Finds the needles (lower case, backslashes, at least 3 characters) in a text, case ignored, whole names
    /// only, once per needle per text. A name after ':' is another script's (a namespace), so it never counts; a path
    /// (Kind.Path, its top folder left out) after a slash counts only when that folder is the replaced file's own top
    /// folder ("meshes\setdressing\door.nif" for "setdressing\door.nif", not "weapons\door.nif" for "door.nif";
    /// 0.32.0 code review).</summary>
    sealed class Finder
    {
        readonly SearchValues<string>? values;
        readonly Dictionary<string, List<Needle>> byText;
        // the needle texts by their first three characters, so a text that repeats one needle many times costs one
        // short list per match, not every needle
        readonly Dictionary<string, List<string>> byStart = new(StringComparer.Ordinal);
        public readonly List<Needle> Needles;
        // the top folders a path needle may follow ("meshes"), for texts that only path needles have
        readonly Dictionary<string, HashSet<string>> pathTops = new(StringComparer.OrdinalIgnoreCase);

        public Finder(List<Needle> needles)
        {
            Needles = needles;
            byText = needles.GroupBy(n => n.Text, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (var (text, list) in byText)
                if (list.All(n => n.Kind == Kind.Path))
                    pathTops[text] = list.Select(n => n.Owner.IndexOf('\\') is var k and > 0 ? n.Owner[..k] : "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            values = byText.Count == 0 ? null : SearchValues.Create(byText.Keys.ToArray(), StringComparison.OrdinalIgnoreCase);
            foreach (var t in byText.Keys)
            {
                var k = t[..3].ToLowerInvariant();
                if (!byStart.TryGetValue(k, out var l)) byStart[k] = l = new();
                l.Add(t);
            }
        }

        public bool Empty => values == null;

        /// <summary>The needle texts found in s as whole names; null when none is.</summary>
        public HashSet<string>? Find(ReadOnlySpan<char> s)
        {
            if (values == null) return null;
            HashSet<string>? found = null;
            Span<char> start = stackalloc char[3];
            int pos = 0;
            while (pos < s.Length)
            {
                int i = s[pos..].IndexOfAny(values);
                if (i < 0) break;
                i += pos;
                pos = i + 1;
                if (i + 3 > s.Length) break;
                s.Slice(i, 3).ToLowerInvariant(start);
                if (!byStart.TryGetValue(new string(start), out var candidates)) continue;
                foreach (var t in candidates)
                {
                    if (found != null && found.Contains(t) || !s[i..].StartsWith(t, StringComparison.OrdinalIgnoreCase)) continue;
                    if (Whole(s, i, t)) (found ??= new(StringComparer.OrdinalIgnoreCase)).Add(t);
                }
            }
            return found;
        }

        bool Whole(ReadOnlySpan<char> s, int i, string t)
        {
            if (t[0] == '>') return true;   // an XML value: its own < > are the bounds
            if (i > 0 && (char.IsAsciiLetterOrDigit(s[i - 1]) || s[i - 1] is '_' or '-' or '.' or ':')) return false;
            if (i > 0 && s[i - 1] is '\\' or '/' && pathTops.TryGetValue(t, out var tops))
            {
                int start = i - 1;
                while (start > 0 && (char.IsAsciiLetterOrDigit(s[start - 1]) || s[start - 1] is '_' or '-' or '.' or ' ')) start--;
                if (!tops.Contains(s[start..(i - 1)].ToString())) return false;
            }
            int end = i + t.Length;
            if (end < s.Length && (char.IsAsciiLetterOrDigit(s[end]) || s[end] == '_')) return false;
            return true;
        }

        public List<Needle> Of(string text) => byText[text];
    }

    /// <summary>Bytes as the search reads them: Latin-1 characters, / turned into \.</summary>
    static ReadOnlySpan<char> AsText(ReadOnlySpan<byte> bytes, ref char[] buf)
    {
        if (buf.Length < bytes.Length) buf = new char[Math.Max(bytes.Length, buf.Length * 2)];
        var span = buf.AsSpan(0, bytes.Length);
        Encoding.Latin1.GetChars(bytes, span);
        span.Replace('/', '\\');
        return span;
    }

    /// <summary>The plugins searched: the game's official masters (Starfield.esm first, not BlueprintShips-*.esm), then
    /// the mod's own plugins.</summary>
    static List<(string Name, string Full, bool Mod)> Plugins(TriageContext c)
    {
        var list = new List<(string, string, bool)>();
        try
        {
            var pluginDir = c.PluginDir;   // 0.33.0: the mirror's copy when on
            foreach (var n in Checker.OfficialMasters(pluginDir)
                         .Where(n => !n.StartsWith("BlueprintShips-", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(n => n.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(n => n, StringComparer.OrdinalIgnoreCase))
                list.Add((n, Path.Combine(pluginDir, n), false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"triage reach: the game's plugins can't be listed: {e.Message}"); }
        foreach (var rel in c.Files.Where(f => RelPath.Extension(f) is ".esm" or ".esp" or ".esl"))
        {
            var full = c.Full(rel);
            if (!c.BehindLink(full)) list.Add((c.Shown(rel), full, true));
        }
        return list;
    }

    /// <summary>Searches every record of the plugins for the needles; returns how many plugins were read.</summary>
    static int SearchPlugins(TriageContext c, List<Needle> needles, List<Name> names, List<string> unread)
    {
        var finder = new Finder(needles);
        if (finder.Empty) return 0;
        int read = 0;
        var buf = new char[1 << 16];
        foreach (var (name, full, mod) in Plugins(c))
        {
            var sw = Stopwatch.StartNew();
            int records = 0, hits = 0, skipped = 0;
            try
            {
                using var f = new RawFile(full);
                var w = new RawWalker(f, deep: false, (_, _, _) => { });
                w.OnRecord = rec =>
                {
                    records++;
                    // a record larger than MaxSearchFileBytes (none of the game's is near it) is skipped, so a crafted
                    // plugin can't make the search hold a huge buffer
                    if (rec.Size > MaxSearchFileBytes) { skipped++; return; }
                    ReadOnlySpan<byte> body = f.Span(rec.Offset + 24, (int)rec.Size);
                    byte[]? unpacked = null;
                    if ((rec.Flags & Flags.Compressed) != 0)
                    {
                        if (body.Length < 4 || BitConverter.ToUInt32(body[..4]) > MaxSearchFileBytes) { skipped++; return; }
                        unpacked = Subrecords.Decompress(body, out _);
                        if (unpacked == null) { skipped++; return; }
                        body = unpacked;
                    }
                    var found = finder.Find(AsText(body, ref buf));
                    if (found == null) return;
                    var fields = Subrecords.Parse(body, out _);
                    var edid = fields.FirstOrDefault(x => x.Type == "EDID").Data is { } e ? Encoding.UTF8.GetString(e).TrimEnd('\0') : "";
                    var label = (edid != "" ? edid + " " : "") + $"[{rec.Sig}:{rec.FormId:X8}]";
                    foreach (var t in found)
                    {
                        var field = "?";
                        char[] fb = [];
                        // the first subrecord holding it as a whole name (0.32.0 code review: not "bigdoor.nif" for "door.nif")
                        foreach (var (type, data) in fields)
                            if (finder.Find(AsText(data, ref fb)) is { } inField && inField.Contains(t)) { field = type; break; }
                        // a record attaches a script only through its script data (VMAD); a script name elsewhere (a
                        // word such as "Game" or "Debug" in a description) is not an attachment (0.32.0 code review)
                        bool? inVmad = null;
                        foreach (var nd in finder.Of(t))
                        {
                            if (nd.Kind == Kind.Script)
                            {
                                inVmad ??= fields.Any(x => x.Type == "VMAD" && finder.Find(AsText(x.Data, ref fb)) is { } h && h.Contains(t));
                                if (inVmad == false) continue;
                            }
                            hits++;
                            var how = nd.Kind == Kind.Graph ? $"through the graph {nd.Via} ({field})" : nd.Kind == Kind.Script ? "attaches the script (VMAD)" : $"names the path ({field})";
                            names.Add(new Name(nd.Owner, label, name, how, true, name, rec.Sig));
                        }
                    }
                };
                w.Walk();
                if (w.StoppedEarly != null) unread.Add($"{name}: {w.StoppedEarly}{(records > 0 ? $" (the {records:N0} records before that were searched)" : "")}");
                if (w.StoppedEarly == null || records > 0) read++;
                if (skipped > 0) unread.Add($"{name}: {skipped:N0} records that couldn't be unpacked or are over {MaxSearchFileBytes >> 20:N0} MB");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                unread.Add($"{name}: {SafeText.OneLine(e.Message)}");
            }
            Log.Write($"triage reach: searched {name}: {records:N0} records ({skipped:N0} skipped), {hits} hits, {sw.Elapsed.TotalSeconds:F1} s");
        }
        return read;
    }

    /// <summary>Searches the game's animation text files (meshes\animtextdata\ in the official general archives);
    /// returns how many were read.</summary>
    static int SearchGameFiles(TriageContext c, VanillaIndex index, ArchiveCache archives, List<Needle> needles, List<Name> names, List<string> unread)
    {
        var finder = new Finder(needles);
        if (finder.Empty) return 0;
        var sw = Stopwatch.StartNew();
        int read = 0;
        var buf = new char[1 << 16];
        foreach (var a in index.Archives)
        {
            var full = archives.GameArchive(a);
            if (full == null) continue;
            // read here, not kept in the cache: the game has dozens of large archives, and most hold no animation files,
            // so a quick look at the name table comes first (reading every archive's entries took about 700 MB)
            Ba2Command.Index g;
            try
            {
                if (!MayHoldAnimationFiles(full)) continue;
                g = Ba2Command.Read(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Log.Write($"triage reach: {a}: {e.Message}"); continue; }
            if (g.Type != "GNRL") continue;
            var mine = g.Items.Where(it => it.Name.StartsWith("meshes\\animtextdata\\", StringComparison.Ordinal) && it.Size <= MaxSearchFileBytes).ToList();
            if (mine.Count == 0) continue;
            FileStream stream;
            try { stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                unread.Add($"{a}: {SafeText.OneLine(e.Message)}");
                continue;
            }
            using var _ = stream;
            foreach (var it in mine)
            {
                byte[] bytes;
                try { bytes = Ba2Command.EntryBytes(stream, g, it, MaxSearchFileBytes); }
                catch (Exception e) when (e is IOException or InvalidDataException)
                {
                    unread.Add($"{a}: {it.Name}: {SafeText.OneLine(e.Message)}");
                    continue;
                }
                read++;
                AddFileNames(finder, AsText(bytes, ref buf), it.Name, $"the game ({a})", names);
            }
        }
        Log.Write($"triage reach: searched {read:N0} of the game's animation files in {sw.Elapsed.TotalSeconds:F1} s");
        return read;
    }

    /// <summary>False when a game archive surely holds no animation text files: a texture archive, or one whose name
    /// table doesn't contain "animtextdata" (case ignored). Read from the header and the name table only. Throws
    /// IOException when the file can't be read.</summary>
    static bool MayHoldAnimationFiles(string full)
    {
        using var f = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var head = new byte[24];
        if (f.ReadAtLeast(head, 24, throwOnEndOfStream: false) < 24 || Encoding.ASCII.GetString(head, 0, 4) != "BTDX") return true;   // Read says why
        if (Encoding.ASCII.GetString(head, 8, 4) != "GNRL") return false;
        var nameOfs = BitConverter.ToUInt64(head, 16);
        if (nameOfs >= (ulong)f.Length || (ulong)f.Length - nameOfs > int.MaxValue) return true;
        var names = new byte[f.Length - (long)nameOfs];
        f.Seek((long)nameOfs, SeekOrigin.Begin);
        f.ReadExactly(names);
        return Encoding.Latin1.GetString(names).Contains("animtextdata", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Searches the mod's own files (loose, and in its general archives); returns how many were read.</summary>
    static int SearchModFiles(TriageContext c, ArchiveCache archives, List<Needle> needles, List<Name> names, List<string> unread)
    {
        var finder = new Finder(needles);
        if (finder.Empty) return 0;
        int read = 0;
        long total = 0;
        bool capped = false;
        var buf = new char[1 << 16];
        foreach (var rel in c.Files)
        {
            var ext = RelPath.Extension(rel);
            if (ext == ".ba2")
            {
                if (VanillaIndex.IsOfficialArchive(RelPath.FileName(rel))) continue;
                var m = archives.Get(c.Full(rel));
                if (m.Error != null || m.Index!.Type != "GNRL") continue;
                foreach (var it in m.Index.Items)
                {
                    if (MediaExts.Contains(RelPath.Extension(it.Name)) || it.Size > MaxSearchFileBytes) continue;
                    if (total + it.Size > MaxSearchTotalBytes) { capped = true; continue; }
                    byte[] bytes;
                    try { bytes = Ba2Command.EntryBytes(m.Stream!, m.Index, it, MaxSearchFileBytes); }
                    catch (Exception e) when (e is IOException or InvalidDataException) { Log.Write($"triage reach: {rel}: {it.Name}: {e.Message}"); continue; }
                    total += bytes.Length;
                    read++;
                    AddFileNames(finder, AsText(bytes, ref buf), it.Name, $"the mod ({c.Shown(rel)})", names);
                }
                continue;
            }
            if (MediaExts.Contains(ext)) continue;
            var full = c.Full(rel);
            if (c.BehindLink(full)) continue;
            try
            {
                var len = new FileInfo(full).Length;
                if (len > MaxSearchFileBytes) continue;
                if (total + len > MaxSearchTotalBytes) { capped = true; continue; }
                var bytes = File.ReadAllBytes(full);
                total += bytes.Length;
                read++;
                AddFileNames(finder, AsText(bytes, ref buf), TriageFiles.GamePath(c, rel), "the mod", names, c.Shown(rel));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"triage reach: {rel}: {e.Message}"); }
        }
        if (capped) unread.Add($"the mod's own files: only the first {MaxSearchTotalBytes >> 20:N0} MB were searched");
        Log.Write($"triage reach: searched {read:N0} of the mod's own files ({total:N0} bytes)");
        return read;
    }

    /// <summary>Adds a Name for each needle found in one file (gamePath: the file's path as the game sees it; shown: how
    /// the report names it). A file never names itself, and an .agx's bare name counts only inside another .agx.</summary>
    static void AddFileNames(Finder finder, ReadOnlySpan<char> text, string gamePath, string where, List<Name> names, string? shown = null)
    {
        var found = finder.Find(text);
        if (found == null) return;
        foreach (var t in found)
            foreach (var nd in finder.Of(t))
            {
                if (nd.Owner == gamePath) continue;
                if (nd.Kind == Kind.AgxName && RelPath.Extension(gamePath) != ".agx") continue;
                names.Add(new Name(nd.Owner, shown ?? gamePath, where, nd.Kind == Kind.AgxName ? "embeds the graph by name" : "names the path", false, "", ""));
            }
    }

    // ---------------------------------------------------------------- the report

    /// <summary>Why triage can't say what reaches a file of this kind, or null.</summary>
    public static string? Untraced(string path)
    {
        var ext = RelPath.Extension(path);
        if (IsAnimationList(path))
            return "the game finds an animation list by the number in its name, so no record names it; the graphs it names are traced instead";
        return ext switch
        {
            ".wem" or ".bnk" => "a Wwise sound is played through the sound banks by its ID number, which triage doesn't trace",
            ".dds" => "textures are named by materials (.mat files and the game's materials database), which triage doesn't search in the game's archives",
            ".mat" => "materials are named by models and the game's materials database, which triage doesn't search in the game's archives",
            ".mesh" => "a .mesh file is named by .nif models, which triage doesn't search in the game's archives",
            ".nif" => "other models and pack-ins that include a model aren't searched",
            ".swf" or ".gfx" => $"an interface file is loaded by the game's code by name, which triage doesn't trace (the section \"{TriageSections.MenuFiles}\" compares it unpacked)",
            _ => null,
        };
    }

    static void Report(TriageContext c, List<Comparison> comps, List<Needle> needles, List<Name> names, int plugins, int gameFiles, int modFiles,
                       List<string> unread, TimeSpan took, Action<string, string> note)
    {
        // tables
        var cmpTable = c.Report.Table(TriageSections.ReplacesVanilla, CompareTable, "Path in the game", "Mod file", "Game archive", "Mod size", "Game size", "Compared", "Lines added", "Lines removed");
        foreach (var x in comps)
            cmpTable.Add(x.Hit.Path, x.Hit.ModFile, x.Hit.GameArchive, x.ModSize?.ToString("N0") ?? "?", x.GameSize?.ToString("N0") ?? "?", x.Outcome,
                         x.TextDiffers ? x.Added.ToString("N0") : "", x.TextDiffers ? x.Removed.ToString("N0") : "");
        var lineTable = c.Report.Table(TriageSections.ReplacesVanilla, LinesTable, "Path in the game", "Change", "Line", "Text");
        foreach (var x in comps.Where(x => x.TextDiffers))
        {
            foreach (var (added, line, text) in x.Lines.Take(MaxDiffLines))
                lineTable.Add(x.Hit.Path, added ? "added" : "removed", line.ToString(), text.Length > MaxLineChars ? text[..MaxLineChars] + "..." : text);
            if (x.Lines.Count > MaxDiffLines)
            {
                var rest = x.Lines.Skip(MaxDiffLines).ToList();
                lineTable.Add(x.Hit.Path, "cut", "", $"and {rest.Count:N0} more lines not listed ({rest.Count(l => l.Added):N0} added, {rest.Count(l => !l.Added):N0} removed)");
            }
        }
        var byOwner = names.GroupBy(n => n.Owner).ToDictionary(g => g.Key, g => g.Distinct().ToList(), StringComparer.Ordinal);
        var nameTable = c.Report.Table(TriageSections.ReplacesVanilla, NamesTable, "Path in the game", "Named by", "In", "How");
        foreach (var path in comps.Select(x => x.Hit.Path).Distinct())
        {
            if (!byOwner.TryGetValue(path, out var list)) continue;
            foreach (var n in list.Take(MaxNamesPerFile)) nameTable.Add(path, n.NamedBy, n.In, n.How);
            if (list.Count > MaxNamesPerFile) nameTable.Add(path, $"and {list.Count - MaxNamesPerFile:N0} more", "", "");
        }

        // the summary NOTE
        var compared = comps.Count(x => x.Compared);
        var searchedWhat = new List<string>();
        if (plugins > 0) searchedWhat.Add($"the records of {plugins} plugin{(plugins == 1 ? "" : "s")} (the game's official masters and the mod's own)");
        if (gameFiles > 0) searchedWhat.Add($"{gameFiles:N0} of the game's animation files");
        if (modFiles > 0) searchedWhat.Add($"{modFiles:N0} of the mod's own files");
        note("", $"compared {compared:N0} of the {comps.Count:N0} replaced files with the game's copies " +
                 $"({comps.Count(x => x.Same):N0} the same, {comps.Count(x => x.Compared && !x.Same):N0} different, {comps.Count - compared:N0} not compared)" +
                 (searchedWhat.Count > 0 ? $", and searched {Join(searchedWhat)} for what names them" : needles.Count == 0 ? "; nothing to search for (sounds are reached by ID)" : "") +
                 $", in {took.TotalSeconds:F0} s. The tables \"{CompareTable}\", \"{LinesTable}\" and \"{NamesTable}\" have the details. " +
                 "This is evidence to read, not a verdict." +
                 (unread.Count > 0 ? $" Not searched: {string.Join("; ", unread.Take(5))}{(unread.Count > 5 ? $"; and {unread.Count - 5} more" : "")}." : ""));

        // a NOTE per text file that differs
        var differing = comps.Where(x => x.TextDiffers).ToList();
        foreach (var x in differing.Take(MaxTextNotes))
        {
            var lines = $"compared with the game's copy (in {x.Hit.GameArchive}), the mod's copy adds {Lines(x.Added)} and removes {Lines(x.Removed)}" +
                        (x.AsSets ? " (too different to line up, so the lines were compared as sets)" : "") +
                        $" (the table \"{LinesTable}\" lists them{(x.Lines.Count > MaxDiffLines ? $", the first {MaxDiffLines}" : "")}).";
            note(x.Hit.ModFile, (x.Hit.Loose ? "" : $"{x.Hit.Path}: ") + lines + " " + Reach([x.Hit.Path], byOwner));
        }
        if (differing.Count > MaxTextNotes)
            note("", $"and {differing.Count - MaxTextNotes:N0} more text files that differ from the game's copies (every one is in the tables)");

        // a NOTE per group of the other files
        foreach (var g in comps.Except(differing).GroupBy(x => (Source: x.Hit.Loose ? "" : x.Hit.ModFile, Top: Top(x.Hit.Path), Ext: RelPath.Extension(x.Hit.Path)))
                     .OrderBy(g => g.Key.Source, StringComparer.Ordinal).ThenBy(g => g.Key.Top, StringComparer.Ordinal).ThenBy(g => g.Key.Ext, StringComparer.Ordinal))
        {
            var items = g.ToList();
            int n = items.Count, same = items.Count(x => x.Same), diff = items.Count(x => x.Compared && !x.Same), not = n - same - diff;
            var parts = new List<string>();
            if (diff > 0) parts.Add($"{diff:N0} differ{(diff == 1 ? "s" : "")}");
            if (same > 0) parts.Add($"{same:N0} {(same == 1 ? "is" : "are")} the same as the game's (replacing {(same == 1 ? "it" : "them")} changes nothing today, but hides a later game update)");
            if (not > 0) parts.Add($"{not:N0} not compared ({items.First(x => !x.Compared).Outcome.Replace("not compared: ", "")})");
            string file, what;
            if (n == 1)
            {
                var one = items[0];
                file = one.Hit.ModFile;
                what = (one.Hit.Loose ? "" : $"{one.Hit.Path}: ") +
                       (one.Same ? "compared with the game's copy, it is the same (replacing it changes nothing today, but hides a later game update)"
                        : one.Compared ? $"compared with the game's copy, it differs ({Sizes(one)})"
                        : "it wasn't compared with the game's copy (" + one.Outcome.Replace("not compared: ", "") + ")") + ".";
            }
            else
            {
                var type = g.Key.Ext == "" ? "files with no extension" : g.Key.Ext + " files";
                var where = g.Key.Top == "" ? "at the top of Data" : $"under {g.Key.Top}\\";
                file = g.Key.Source != "" ? g.Key.Source : g.Key.Top == "" ? "" : g.Key.Top + "\\";
                what = $"of the {n:N0} {type} {where} that replace the game's own, {Join(parts)}.";
            }
            note(file, what + " " + Reach(items.Select(x => x.Hit.Path).Distinct().ToList(), byOwner));
        }
    }

    static string Lines(int n) => n == 0 ? "none" : $"{n:N0} line{(n == 1 ? "" : "s")}";

    static string Sizes(Comparison x) => x.ModSize == x.GameSize ? $"same size, {x.ModSize:N0} bytes" : $"{x.ModSize:N0} bytes against the game's {x.GameSize:N0}";

    static string Top(string p) { var i = p.IndexOf('\\'); return i < 0 ? "" : p[..i]; }

    static string Join(List<string> parts) =>
        parts.Count <= 1 ? string.Join("", parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];

    /// <summary>What names these replaced files, in one or two sentences, then what can't be traced.</summary>
    static string Reach(List<string> paths, Dictionary<string, List<Name>> byOwner)
    {
        var all = paths.SelectMany(p => byOwner.TryGetValue(p, out var l) ? l : []).ToList();
        var records = all.Where(n => n.IsRecord).ToList();
        var direct = records.Where(n => !n.How.StartsWith("through the graph", StringComparison.Ordinal)).ToList();
        var viaGraph = records.Except(direct).ToList();
        var files = all.Where(n => !n.IsRecord).ToList();
        var said = new List<string>();
        string Counted(List<Name> l)
        {
            var distinct = l.DistinctBy(n => (n.Plugin, n.NamedBy)).ToList();
            var by = distinct.GroupBy(n => n.Plugin).Select(g => $"{string.Join(", ", g.GroupBy(n => n.Sig).OrderByDescending(s => s.Count()).ThenBy(s => s.Key, StringComparer.Ordinal).Select(s => $"{s.Count():N0} {s.Key}"))} in {g.Key}");
            var examples = distinct.Take(3).Select(n => n.NamedBy);
            return $"{distinct.Count:N0} record{(distinct.Count == 1 ? "" : "s")} ({string.Join("; ", by)}), for example {string.Join(", ", examples)}";
        }
        if (direct.Count > 0) said.Add($"Named by {Counted(direct)}.");
        if (viaGraph.Count > 0)
        {
            var graphs = viaGraph.Select(n => n.How["through the graph ".Length..]).Select(h => h[..h.LastIndexOf(" (", StringComparison.Ordinal)]).Distinct().ToList();
            said.Add($"{(paths.Count == 1 ? "It is the animation list" : "They are animation lists")} of the graph{(graphs.Count == 1 ? "" : "s")} {string.Join(", ", graphs)}. {(graphs.Count == 1 ? "That graph is" : "Those graphs are")} named by {Counted(viaGraph)}.");
        }
        if (files.Count > 0)
        {
            var distinct = files.DistinctBy(n => (n.In, n.NamedBy)).ToList();
            var game = distinct.Where(n => n.In.StartsWith("the game", StringComparison.Ordinal)).ToList();
            var mod = distinct.Except(game).ToList();
            if (game.Count > 0) said.Add($"{game.Count:N0} of the game's animation files {(game.Count == 1 ? "names" : "name")} {(paths.Count == 1 ? "it" : "them")} ({string.Join(", ", game.Take(3).Select(n => n.NamedBy))}{(game.Count > 3 ? " and more" : "")}).");
            if (mod.Count > 0) said.Add($"{mod.Count:N0} of the mod's own files {(mod.Count == 1 ? "names" : "name")} {(paths.Count == 1 ? "it" : "them")} ({string.Join(", ", mod.Take(3).Select(n => n.NamedBy))}{(mod.Count > 3 ? " and more" : "")}).");
        }
        var untraced = paths.Select(Untraced).OfType<string>().Distinct().ToList();
        if (said.Count == 0)
            said.Add(paths.Any(p => RelPath.Extension(p) is ".wem" or ".bnk") && paths.All(p => RelPath.Extension(p) is ".wem" or ".bnk")
                ? ""
                : $"No record in the plugins searched and no file searched names {(paths.Count == 1 ? "it" : "them")}; the game may still reach {(paths.Count == 1 ? "it" : "them")} another way (a fixed name in its code, or files triage doesn't search).");
        if (untraced.Count > 0) said.Add("Not traced: " + string.Join("; ", untraced) + ".");
        return string.Join(" ", said.Where(s => s != "")).Trim();
    }
}
