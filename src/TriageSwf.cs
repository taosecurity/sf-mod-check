// Triage section "Menu files (SWF)" (0.32.0): each .swf and .gfx menu file the mod ships, loose or in its own general
// archives, read with our own reader (Swf.cs). Design: NOTES.md "0.32.0 (unreleased): menu files (SWF) in triage".
// For each one: how it is stored, its version, unpacked size and frame rate; the game's copy at the same path (found
// through VanillaIndex and read from the game's archive, as TriageReach does) and whether the two are the same, how
// many bytes differ, and which class, symbol, imported-file and string names one copy has and the other lacks; and the
// network names it holds (URLLoader, Socket, navigateToURL, web addresses ...), each with whether the game's copy has it
// too. The section is shown only when the mod ships a menu file. Read-only: evidence for a person to read, not a
// verdict. A LOOK only for network names the game's copy lacks and for a file that can't be read as a menu file.
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SfModCheck;

public static class TriageSwf
{
    /// <summary>Menu files read; the rest are counted in the summary NOTE.</summary>
    public const int MaxFiles = 200;
    /// <summary>A menu file larger than this (stored) isn't read.</summary>
    public const long MaxFileBytes = 64L << 20;
    /// <summary>A menu file that unpacks to more than this isn't read.</summary>
    public const long MaxUnpackedBytes = 64L << 20;
    /// <summary>Names listed per file and side (only in the mod's copy, only in the game's); one more row counts the rest.</summary>
    public const int MaxNamesPerSide = 200;
    /// <summary>A name's text in the table is cut at this many characters.</summary>
    public const int MaxNameChars = 300;
    /// <summary>Examples per side in a file's NOTE.</summary>
    const int NoteExamples = 5;

    public const string FilesTable = "Menu files read";
    public const string NamesTable = "Names only one copy has";
    public const string NetworkTable = "Network names in menu files";

    public const string OnlyMod = "only in the mod's copy";
    public const string OnlyGame = "only in the game's copy";
    public const string NewMenu = "in the mod's copy (no game copy)";

    static readonly HashSet<string> Exts = new(StringComparer.Ordinal) { ".swf", ".gfx" };
    static readonly Regex Identifier = new(@"^[A-Za-z_$][A-Za-z0-9_$]*$", RegexOptions.CultureInvariant);

    /// <summary>One menu file of the mod: the mod's file (a loose path, or the archive it is in) and its path in the game.</summary>
    sealed record Source(string ModFile, bool Loose, string Path);

    /// <summary>The game's copy of one path: the archive it is in, the file read (null when it couldn't be), and why not.</summary>
    sealed record GameCopy(string? Archive, SwfFile? Swf, long StoredSize, byte[]? Raw, string? Why);

    public static IEnumerable<TriageFinding> Run(TriageContext c)
    {
        const string S = TriageSections.MenuFiles;
        var findings = new List<TriageFinding>();
        void Note(string file, string text) => findings.Add(new TriageFinding(TriageLevel.Note, S, file, text));
        void Look(string file, string text) => findings.Add(new TriageFinding(TriageLevel.Look, S, file, text));
        var sw = Stopwatch.StartNew();
        var open = new Dictionary<string, (Ba2Command.Index Index, Dictionary<string, Ba2Command.Item> Items, FileStream Stream)?>(StringComparer.Ordinal);
        try
        {
            var sources = Sources(c, open);
            if (sources.Count == 0) { Log.Write("triage swf: no menu files"); return findings; }
            VanillaIndex? index = null;
            if (c.HasGame)
            {
                index = VanillaIndex.Get(c.DataDir);
                if (index.Archives.Count == 0) index = null;
            }
            var games = new Dictionary<string, GameCopy>(StringComparer.Ordinal);

            var files = c.Report.Table(S, FilesTable, "Path in the game", "Mod file", "Stored", "Version", "Unpacked size", "Frame rate", "Game archive",
                                       "Game's unpacked size", "Game's frame rate", "Compared", "Bytes that differ", "Names only in the mod", "Names only in the game", "Network names");
            var namesTable = c.Report.Table(S, NamesTable, "Path in the game", "Mod file", "Where", "Kind", "Name");
            var netTable = c.Report.Table(S, NetworkTable, "Path in the game", "Mod file", "Name", "Kind", "In the game's copy");
            int read = 0, same = 0, differ = 0, isNew = 0, unread = 0, notCompared = 0;
            foreach (var src in sources.Take(MaxFiles))
            {
                var one = Stopwatch.StartNew();
                var prefix = src.Loose ? "" : $"{src.Path}: ";
                byte[] raw;
                SwfFile mod;
                try
                {
                    raw = ModBytes(c, src, open);
                    mod = SwfFile.Read(raw, MaxUnpackedBytes);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    unread++;
                    var why = SafeText.OneLine(e.Message) ?? "";
                    files.Add(src.Path, src.ModFile, "?", "", "", "", "", "", "", $"not read: {why}", "", "", "", "");
                    // over triage's own size limit (0.32.0 code review): still a LOOK, since its names and network calls
                    // weren't checked (a header can claim any size), but without the claim that the game may not load it
                    if (SwfLimit.Is(e)) Look(src.ModFile, $"{prefix}wasn't read as a menu file ({why}, triage's own limit), so its names and network calls weren't checked");
                    else Look(src.ModFile, $"{prefix}couldn't be read as a menu file ({why}); the game may not load it either");
                    Log.Write($"triage swf: {src.Path} ({(src.Loose ? "loose" : src.ModFile)}): not read: {why}");
                    continue;
                }
                read++;
                GameCopy? game = null;
                if (index?.ArchiveOf(src.Path) is { } ga)
                {
                    if (!games.TryGetValue(src.Path, out game)) games[src.Path] = game = ReadGame(c, src.Path, ga, open);
                }
                var modNet = mod.NetworkUse();
                var gameNet = game?.Swf?.NetworkUse();

                // compare
                string compared, bytesDiffer = "";
                List<(string Where, string Kind, string Name)> names = new();
                if (index == null) { compared = c.HasGame ? "not compared: the game's archives couldn't be read" : "not compared: no game found"; notCompared++; }
                else if (game == null) { compared = "new: no game file has this path"; isNew++; }
                else if (game.Swf == null) { compared = $"not compared: {game.Why}"; notCompared++; }
                else
                {
                    var g = game.Swf;
                    if (raw.AsSpan().SequenceEqual(game.Raw)) { compared = "same bytes"; same++; }
                    else if (mod.Unpacked.AsSpan().SequenceEqual(g.Unpacked)) { compared = $"same when unpacked (stored {mod.Stored}, the game's {g.Stored})"; same++; }
                    else { compared = "differs"; differ++; bytesDiffer = BytesDiffer(mod.Unpacked, g.Unpacked); }
                    var mn = mod.Names();
                    var gn = g.Names();
                    foreach (var k in SwfFile.NameKinds)
                    {
                        foreach (var n in Ordered(mn[k].Except(gn[k]))) names.Add((OnlyMod, k, n));
                        foreach (var n in Ordered(gn[k].Except(mn[k]))) names.Add((OnlyGame, k, n));
                    }
                }
                if (game == null && index != null)
                {
                    var mn = mod.Names();
                    foreach (var k in SwfFile.NameKinds.Where(k => k != "string"))
                        foreach (var n in Ordered(mn[k])) names.Add((NewMenu, k, n));
                }

                // tables
                var onlyMod = names.Where(n => n.Where == OnlyMod).ToList();
                var onlyGame = names.Where(n => n.Where == OnlyGame).ToList();
                var g2 = game?.Swf;
                files.Add(src.Path, src.ModFile, mod.Signature + " (" + mod.Stored + ")", mod.Version.ToString(CultureInfo.InvariantCulture), mod.Unpacked.Length.ToString("N0"),
                          Rate(mod.FrameRate), game?.Archive ?? "", g2?.Unpacked.Length.ToString("N0") ?? "", g2 != null ? Rate(g2.FrameRate) : "", compared, bytesDiffer,
                          g2 != null ? Counted(onlyMod) : "", g2 != null ? Counted(onlyGame) : "", string.Join(", ", modNet.Select(n => Short(n.Name))));
                foreach (var side in names.GroupBy(n => n.Where))
                {
                    var list = side.ToList();
                    foreach (var (where, kind, name) in list.Take(MaxNamesPerSide))
                        namesTable.Add(src.Path, src.ModFile, where, kind, Cut(name, MaxNameChars));
                    if (list.Count > MaxNamesPerSide)
                        namesTable.Add(src.Path, src.ModFile, side.Key, "", $"and {list.Count - MaxNamesPerSide:N0} more not listed ({Counted(list.Skip(MaxNamesPerSide).ToList())})");
                }
                var newNet = new List<string>();
                foreach (var (name, kind) in modNet)
                {
                    var inGame = gameNet == null ? (game == null && index != null ? "no game copy" : "not compared") : gameNet.Contains((name, kind)) ? "yes" : "no";
                    if (inGame != "yes") newNet.Add(name);
                    netTable.Add(src.Path, src.ModFile, Cut(name, MaxNameChars), kind, inGame);
                }

                // findings
                if (newNet.Count > 0)
                    Look(src.ModFile, $"{prefix}names network calls " +
                                      (gameNet != null ? "the game's copy doesn't" : game == null && index != null ? "(a new menu: no game copy to compare with)" : "(not compared with the game's copy)") +
                                      $": {string.Join(", ", newNet.Take(10).Select(Short))}{(newNet.Count > 10 ? $" and {newNet.Count - 10} more" : "")}. " +
                                      "A menu can use them to reach the internet or other programs; read what calls them (triage doesn't decompile the code)");
                Note(src.ModFile, prefix + FileNote(mod, game, index != null, compared, bytesDiffer, onlyMod, onlyGame, names.Where(n => n.Where == NewMenu).ToList(), modNet, gameNet));
                Log.Write($"triage swf: {src.Path} ({(src.Loose ? "loose" : src.ModFile)}): {mod.Signature} v{mod.Version}, {raw.Length:N0} bytes stored, {mod.Unpacked.Length:N0} unpacked, " +
                          $"{mod.Tags} tags, {mod.AbcBlocks} code blocks, {mod.Classes.Count} classes, {mod.Symbols.Count} symbols, {mod.Strings.Count} strings, " +
                          $"{modNet.Count} network names; game copy: {game?.Archive ?? "none"}; {compared}{(bytesDiffer != "" ? $" ({bytesDiffer})" : "")}; " +
                          $"{onlyMod.Count} names only in the mod, {onlyGame.Count} only in the game; {one.Elapsed.TotalMilliseconds:F0} ms" +
                          (mod.Problems.Count > 0 ? $"; problems: {string.Join("; ", mod.Problems)}" : ""));
            }

            // summary
            var parts = new List<string>();
            if (same + differ > 0) parts.Add($"{same + differ:N0} compared with the game's copies ({same:N0} the same, {differ:N0} different)");
            if (isNew > 0) parts.Add($"{isNew:N0} new (no game file has the path)");
            if (notCompared > 0) parts.Add($"{notCompared:N0} not compared");
            if (unread > 0) parts.Add($"{unread:N0} couldn't be read");
            // first among the section's NOTEs, as in Replaces vanilla
            findings.Insert(0, new TriageFinding(TriageLevel.Note, S, "",
                     $"read {read:N0} of the mod's {sources.Count:N0} menu file{(sources.Count == 1 ? "" : "s")} (.swf and .gfx) in {sw.Elapsed.TotalSeconds:F2} s" +
                     (parts.Count > 0 ? ": " + Join(parts) : "") +
                     (sources.Count > MaxFiles ? $"; only the first {MaxFiles} were read" : "") +
                     $". The tables \"{FilesTable}\", \"{NamesTable}\" and \"{NetworkTable}\" have the details. This is evidence to read, not a verdict."));
            Log.Write($"triage swf: {sources.Count} menu files, {read} read, {sw.Elapsed.TotalSeconds:F2} s");
            return findings;
        }
        finally
        {
            foreach (var (_, v) in open) v?.Stream.Dispose();
        }
    }

    // ---------------------------------------------------------------- reading

    /// <summary>The mod's menu files: loose ones at their game path, then the entries of its own general archives
    /// (not the archives named after the game's plugins; an archive that can't be read is the Files section's LOOK).</summary>
    static List<Source> Sources(TriageContext c, Dictionary<string, (Ba2Command.Index, Dictionary<string, Ba2Command.Item>, FileStream)?> open)
    {
        var list = new List<Source>();
        foreach (var rel in c.Files.Where(f => Exts.Contains(RelPath.Extension(f))))
            list.Add(new Source(rel, true, TriageFiles.GamePath(c, rel)));
        foreach (var rel in c.Files.Where(f => RelPath.Extension(f) == ".ba2"))
        {
            if (VanillaIndex.IsOfficialArchive(RelPath.FileName(rel))) continue;
            var full = c.Full(rel);
            try
            {
                // the name table first, so an archive without menu files isn't read further
                if (!Ba2Names.Read(full).Any(n => Exts.Contains(RelPath.Extension(n)))) continue;
                if (Open(full, open) is not { } a || a.Index.Type != "GNRL") continue;
                foreach (var it in a.Index.Items.Where(it => Exts.Contains(RelPath.Extension(it.Name))))
                    list.Add(new Source(rel, false, it.Name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Log.Write($"triage swf: {rel} can't be read: {e.Message}");
            }
        }
        return list;
    }

    static (Ba2Command.Index Index, Dictionary<string, Ba2Command.Item> Items, FileStream Stream)? Open(string full,
        Dictionary<string, (Ba2Command.Index, Dictionary<string, Ba2Command.Item>, FileStream)?> open)
    {
        if (open.TryGetValue(full, out var have)) return have;
        var idx = Ba2Command.Read(full);
        var items = new Dictionary<string, Ba2Command.Item>(StringComparer.Ordinal);
        foreach (var it in idx.Items) items.TryAdd(it.Name, it);
        var s = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return open[full] = (idx, items, s);
    }

    static byte[] ModBytes(TriageContext c, Source src, Dictionary<string, (Ba2Command.Index, Dictionary<string, Ba2Command.Item>, FileStream)?> open)
    {
        if (src.Loose)
        {
            var full = c.Full(src.ModFile);
            var len = new FileInfo(full).Length;
            if (len > MaxFileBytes) throw SwfLimit.Error($"larger than {MaxFileBytes >> 20:N0} MB");
            return File.ReadAllBytes(full);
        }
        var a = Open(c.Full(src.ModFile), open) ?? throw new InvalidDataException("its archive can't be read");
        if (!a.Items.TryGetValue(src.Path, out var it)) throw new InvalidDataException("its archive doesn't list it");
        if (it.Size > MaxFileBytes) throw SwfLimit.Error($"larger than {MaxFileBytes >> 20:N0} MB");
        return Ba2Command.EntryBytes(a.Stream, a.Index, it, MaxFileBytes);
    }

    static GameCopy ReadGame(TriageContext c, string path, string archive, Dictionary<string, (Ba2Command.Index, Dictionary<string, Ba2Command.Item>, FileStream)?> open)
    {
        var sw = Stopwatch.StartNew();
        GameCopy result;
        var full = c.DataFind(archive);
        if (full == null) result = new GameCopy(archive, null, 0, null, $"{archive} isn't in the game's Data folder now");
        else
        {
            try
            {
                var a = Open(full, open) ?? throw new InvalidDataException("can't be read");
                if (a.Index.Type != "GNRL") result = new GameCopy(archive, null, 0, null, "the game's archive is a texture archive");
                else if (!a.Items.TryGetValue(path, out var it)) result = new GameCopy(archive, null, 0, null, "the game's archive doesn't list it");
                else if (it.Size > MaxFileBytes) result = new GameCopy(archive, null, it.Size, null, $"the game's copy is larger than {MaxFileBytes >> 20:N0} MB");
                else
                {
                    var raw = Ba2Command.EntryBytes(a.Stream, a.Index, it, MaxFileBytes);
                    result = new GameCopy(archive, SwfFile.Read(raw, MaxUnpackedBytes), raw.Length, raw, null);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                result = new GameCopy(archive, null, 0, null, $"the game's copy can't be read ({SafeText.OneLine(e.Message)})");
            }
        }
        Log.Write($"triage swf: the game's {path} ({archive}): {(result.Swf != null ? $"{result.Swf.Signature} v{result.Swf.Version}, {result.Swf.Unpacked.Length:N0} bytes unpacked, {result.Swf.Classes.Count} classes, {result.Swf.Strings.Count} strings" : result.Why)}, {sw.Elapsed.TotalMilliseconds:F0} ms");
        return result;
    }

    // ---------------------------------------------------------------- the report

    /// <summary>"8, from offset 1,234 to 1,241" for two copies of one size; otherwise the two sizes and how far they
    /// match from the start and the end.</summary>
    public static string BytesDiffer(byte[] mod, byte[] game)
    {
        if (mod.Length == game.Length)
        {
            int n = 0, first = -1, last = -1;
            for (int i = 0; i < mod.Length; i++)
                if (mod[i] != game[i]) { n++; if (first < 0) first = i; last = i; }
            return n == 1 ? $"1, at offset {first:N0}" : $"{n:N0}, from offset {first:N0} to {last:N0}";
        }
        int pre = 0;
        while (pre < mod.Length && pre < game.Length && mod[pre] == game[pre]) pre++;
        int post = 0;
        while (post < mod.Length - pre && post < game.Length - pre && mod[^(post + 1)] == game[^(post + 1)]) post++;
        return $"other size ({mod.Length:N0} bytes against {game.Length:N0}); the first {pre:N0} bytes and the last {post:N0} match";
    }

    static IEnumerable<string> Ordered(IEnumerable<string> names) =>
        names.OrderBy(n => Identifier.IsMatch(n) ? 0 : 1).ThenBy(n => n, StringComparer.Ordinal);

    static string Rate(double fr) => fr.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>"422 strings", or "59 names (3 classes, 3 symbols, 53 strings)" when there is more than one kind; "0".</summary>
    static string Counted(List<(string Where, string Kind, string Name)> names)
    {
        if (names.Count == 0) return "0";
        var by = SwfFile.NameKinds.Select(k => (k, n: names.Count(x => x.Kind == k))).Where(x => x.n > 0)
            .Select(x => $"{x.n:N0} {(x.n == 1 ? x.k : Plural(x.k))}").ToList();
        return by.Count == 1 ? by[0] : $"{names.Count:N0} names ({string.Join(", ", by)})";
    }

    static string Plural(string kind) => kind switch { "class" => "classes", "imported file" => "imported files", _ => kind + "s" };

    /// <summary>Text from the file for a report cell or a NOTE: control and format characters escaped (SafeText), then
    /// cut at max characters.</summary>
    static string Cut(string s, int max)
    {
        s = SafeText.OneLine(s);
        return s.Length > max ? s[..max] + "..." : s;
    }

    static string Short(string s) => Cut(s, 120);

    static string Join(List<string> parts) =>
        parts.Count <= 1 ? string.Join("", parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];

    /// <summary>"for example A, B, C, D, E": the first distinct names (a class and its symbol often share one).</summary>
    static string Examples(List<(string Where, string Kind, string Name)> names)
    {
        var distinct = names.Select(n => n.Name).Distinct(StringComparer.Ordinal).ToList();
        return "for example " + string.Join(", ", distinct.Take(NoteExamples).Select(Short)) + (distinct.Count > NoteExamples ? " ..." : "");
    }

    static string FileNote(SwfFile mod, GameCopy? game, bool haveIndex, string compared, string bytesDiffer,
                           List<(string Where, string Kind, string Name)> onlyMod, List<(string Where, string Kind, string Name)> onlyGame,
                           List<(string Where, string Kind, string Name)> newNames, List<(string Name, string Kind)> modNet, List<(string Name, string Kind)>? gameNet)
    {
        var said = new List<string>
        {
            $"a menu file (SWF version {mod.Version}, stored {(mod.Stored == "plain" ? "plain" : mod.Stored + "-compressed")}, {mod.Unpacked.Length:N0} bytes unpacked, {Rate(mod.FrameRate)} frames a second).",
        };
        var g = game?.Swf;
        if (!haveIndex) said.Add(compared.Replace("not compared: ", "It wasn't compared with the game's copy: ") + ".");
        else if (game == null) said.Add("No game file has this path, so it is a new menu, not a replacement" +
                                        (newNames.Count > 0 ? $": it has {Counted(newNames)}, {Examples(newNames)}." : "."));
        else if (g == null) said.Add($"The game's copy (in {game.Archive}) wasn't compared: {game.Why}.");
        else
        {
            var head = $"Compared unpacked with the game's copy (in {game.Archive}, {g.Unpacked.Length:N0} bytes unpacked, {Rate(g.FrameRate)} frames a second): ";
            if (compared == "same bytes") said.Add(head + "the same bytes (replacing it changes nothing today, but hides a later game update).");
            else if (compared.StartsWith("same when unpacked", StringComparison.Ordinal)) said.Add(head + "the same once unpacked; only the way it is stored differs.");
            else
            {
                said.Add(head + (mod.Unpacked.Length == g.Unpacked.Length
                                    ? $"the same size, and {bytesDiffer.Replace(", from", " bytes differ, from").Replace("1, at", "1 byte differs, at")}."
                                    : $"a different size ({mod.Unpacked.Length:N0} bytes against the game's {g.Unpacked.Length:N0}).") +
                         (mod.FrameRate != g.FrameRate ? $" The frame rate differs ({Rate(mod.FrameRate)} against the game's {Rate(g.FrameRate)})." : "") +
                         (mod.Version != g.Version ? $" The SWF version differs ({mod.Version} against the game's {g.Version})." : ""));
                if (onlyMod.Count == 0 && onlyGame.Count == 0) said.Add("Its class, symbol and string names are the same as the game's copy's.");
                else
                {
                    var bits = new List<string>();
                    if (onlyMod.Count > 0) bits.Add($"has {Counted(onlyMod)} the game's copy lacks ({Examples(onlyMod)})");
                    if (onlyGame.Count > 0) bits.Add($"lacks {Counted(onlyGame)} the game's copy has ({Examples(onlyGame)})");
                    said.Add($"It {string.Join(" and ", bits)}; the table \"{NamesTable}\" lists them{(onlyMod.Count > MaxNamesPerSide || onlyGame.Count > MaxNamesPerSide ? $", the first {MaxNamesPerSide} of each side" : "")}.");
                }
            }
        }
        if (mod.HasActionScript2) said.Add("It holds ActionScript 2 code (DoAction), which this check doesn't read, so names and network calls in that code aren't listed.");
        if (modNet.Count == 0) said.Add("It names no network calls.");
        else if (gameNet != null && modNet.All(gameNet.Contains))
            said.Add($"Network names: {string.Join(", ", modNet.Select(n => Short(n.Name)))}, which the game's copy has too.");
        else said.Add($"Network names: {string.Join(", ", modNet.Take(10).Select(n => Short(n.Name)))}{(modNet.Count > 10 ? $" and {modNet.Count - 10} more" : "")}.");
        if (mod.Problems.Count > 0)
            said.Add($"Not all of it could be read: {string.Join("; ", mod.Problems.Take(2))}{(mod.Problems.Count > 2 ? $"; and {mod.Problems.Count - 2} more" : "")}.");
        return string.Join(" ", said);
    }
}
