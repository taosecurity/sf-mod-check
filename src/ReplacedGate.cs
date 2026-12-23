// The replaced-files gate (catalog M6-15): which of the game's own files a mod replaces, and whether each one is named in
// a text file the user gives (the mod's description, or a list of the files meant to be replaced).
// It works on triage's TriageContext, with triage's own index of the game's paths (VanillaIndex) and its rule for where a
// loose file lands (TriageFiles.GamePath). It looks further than triage's table in four places, because a gate must not
// call a mod clean by mistake: a loose file two or more folders deep in an installer ("options\red\textures\a.dds"),
// an archive named after an official plugin that the game itself doesn't have ("Starfield - MyMod.ba2"), a material the
// game keeps in a material database (.cdb) and not as a file, and a video, which the game ships loose in Data\Video.
// Anything that couldn't be read is a failure of its own (NotChecked), never a note.
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SfModCheck;

public static class ReplacedGate
{
    /// <summary>Context: triage's, after the mod was gathered. NamesFile: the text file that names the replaced files.</summary>
    public sealed record Settings(TriageContext Context, string NamesFile);

    public enum Outcome
    {
        /// <summary>Everything was read, and the mod replaces nothing or each replaced file is named.</summary>
        Pass,
        /// <summary>At least one replaced file isn't named (NotChecked can hold lines too).</summary>
        NotNamed,
        /// <summary>No unnamed file was found, but something couldn't be checked, so there may be one.</summary>
        NotChecked,
    }

    /// <summary>One game file the mod replaces. Path: its path under Data, lower case. Script: its script name, or null.
    /// GameArchive: the game archive that holds it, or null for a file the game has in Data itself (a plugin, an archive, a video). ModFiles: the
    /// mod's loose files and archives that hold a copy. Line and LineText: where the text file names it first (0 and null
    /// when it doesn't).</summary>
    public sealed record Item(string Path, string? Script, string? GameArchive, List<string> ModFiles, int Line, string? LineText)
    {
        public bool Named => Line > 0;
    }

    /// <summary>Something that couldn't be compared, and why.</summary>
    public sealed record Unread(string What, string Why);

    /// <summary>GameArchives: the game archives the mod was compared with (only those installed on this PC).</summary>
    public sealed record Answer(string Mod, string NamesFile, List<Item> Items, List<Unread> NotChecked, List<string> GameArchives)
    {
        public int NotNamed => Items.Count(i => !i.Named);
        public Outcome Outcome => NotNamed > 0 ? Outcome.NotNamed : NotChecked.Count > 0 ? Outcome.NotChecked : Outcome.Pass;
    }

    /// <summary>The text of the names file; null and why when it can't be used. The command calls this before it unpacks the
    /// mod, so a wrong path is told at once.</summary>
    public static string? ReadNames(string path, out string why)
    {
        why = "";
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            why = $"can't read {path}: {e.Message} Give a text file that names the game files the mod replaces.";
            return null;
        }
        if (!text.Contains('\0')) return text;
        why = $"can't use {path}: it isn't plain text. Save the description as a .txt or .md file and give that.";
        return null;
    }

    /// <summary>Compares the mod with the game and the names file. Throws InvalidDataException with the message for the
    /// user when the names file can't be used.</summary>
    public static Answer Check(Settings s)
    {
        var c = s.Context;
        var text = ReadNames(s.NamesFile, out var why) ?? throw new InvalidDataException(why);
        var unread = new List<Unread>();
        var found = new SortedDictionary<string, (string? Archive, SortedSet<string> ModFiles)>(StringComparer.Ordinal);
        void Add(string path, string? archive, string modFile)
        {
            if (!found.TryGetValue(path, out var f)) found[path] = f = (archive, new(StringComparer.Ordinal));
            f.ModFiles.Add(modFile);
        }

        GameFiles? game = null;
        if (!c.HasGame) unread.Add(new("the game", $"no Starfield.esm in {c.DataDir}, so nothing was compared with the game's own archives. Give the game's folder."));
        else
        {
            var index = VanillaIndex.Get(c.DataDir);
            game = new GameFiles(index, c.DataDir, unread);
            foreach (var (a, w) in index.Unreadable)
                unread.Add(new(a, $"this game archive couldn't be read ({w}), so files that replace ones in it aren't found. Make it readable for your account, or repair the game's files, and run again."));
            if (index.Archives.Count == 0 && index.Unreadable.Count == 0)
                unread.Add(new("the game", $"no official archives (Starfield - *.ba2 and the like) in {c.DataDir}, so nothing was compared. Give the folder of a full game install."));
        }

        if (c.Kind == TriageInputKind.Plugin)
            unread.Add(new("loose files", "only the plugin and the archives named after it were read, so the mod's loose files weren't compared. Give the mod's download or folder."));
        foreach (var (file, w) in c.Skipped) unread.Add(new(file, w));
        foreach (var rel in c.Files)
        {
            var name = RelPath.FileName(rel) ?? "";
            var ext = RelPath.Extension(rel);
            if (ext is ".esm" or ".esp" or ".esl")
            {
                if (Checker.IsOfficial(name)) Add(name, null, c.Shown(rel));
            }
            else if (ext == ".ba2")
            {
                // the game's own archive replaced whole: its contents are the game's own names
                if (game != null && VanillaIndex.IsOfficialArchive(name) && c.DataHas(name)) { Add(name, null, c.Shown(rel)); continue; }
                List<string> entries;
                try { entries = Ba2Names.Read(c.Full(rel)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    unread.Add(new(c.Shown(rel), $"this archive of the mod couldn't be read ({e.Message}), so the files in it weren't compared"));
                    continue;
                }
                foreach (var e in entries)
                    if (game?.HolderOf(e) is { } ga) Add(e, ga, c.Shown(rel));
            }
            else if (ext is ".zip" or ".7z" or ".rar")
                unread.Add(new(c.Shown(rel), "this archive inside the mod isn't opened. Take it out of the mod, or run this check on it by itself too."));
            else if (game != null && Landing(c, game, rel) is var (path, ga)) Add(path, ga, c.Shown(rel));
        }

        var items = found.Select(f =>
        {
            var script = f.Key.StartsWith("scripts\\", StringComparison.Ordinal) && f.Key.EndsWith(".pex", StringComparison.Ordinal) ? TriageFiles.ScriptName(f.Key) : null;
            var at = NamedAt(text, f.Key, script);
            return new Item(f.Key, script, f.Value.Archive, f.Value.ModFiles.ToList(), at < 0 ? 0 : text.AsSpan(0, at).Count('\n') + 1, at < 0 ? null : LineAt(text, at));
        }).ToList();
        var answer = new Answer(c.Report.InputName, s.NamesFile, items, unread, game?.Index.Archives ?? []);
        Log.Write($"replaced gate: {items.Count} game files replaced, {answer.NotNamed} not named in {s.NamesFile}, {unread.Count} not checked: {answer.Outcome}");
        return answer;
    }

    /// <summary>The game's own files, and what holds each.</summary>
    sealed class GameFiles(VanillaIndex index, string dataDir, List<Unread> unread)
    {
        public VanillaIndex Index => index;
        List<(string Holder, HashSet<ulong> Ids)>? materials;

        /// <summary>The game archive that holds this path as a file or, for a .mat, in a material database; or null.</summary>
        public string? HolderOf(string path)
        {
            if (index.ArchiveOf(path) is { } a) return a;
            if (!path.EndsWith(".mat", StringComparison.Ordinal)) return null;
            var id = AssetFiles.MaterialId(path);
            return (materials ??= Materials()).FirstOrDefault(m => m.Ids.Contains(id)).Holder;
        }

        /// <summary>True for a video the game ships loose in Data\Video. By name, because that folder also holds the videos
        /// of installed mods, so what is in it on this PC proves nothing.</summary>
        public static bool HasVideo(string path) =>
            path.StartsWith("video\\", StringComparison.Ordinal) && path.EndsWith(".bk2", StringComparison.Ordinal) && Videos.Contains(path[6..^4]);

        // Data\Video of game version 1.16.244.0
        static readonly HashSet<string> Videos = new(StringComparer.Ordinal)
        {
            "artifactvision01", "artifactvision02", "artifactvision03", "artifactvision04", "artifactvision05",
            "artifactvision06", "artifactvision07", "artifactvision08", "artifactvision09", "bgs_logo_1080p_binkversion",
            "endingvision", "mainmenuloop", "powervision_alien", "powervision_antigravfield", "powervision_createvac",
            "powervision_creatorspeace", "powervision_earthbound", "powervision_elemental", "powervision_eternal",
            "powervision_gravdash", "powervision_gravitywave", "powervision_gravitywell", "powervision_innerdemon",
            "powervision_lifeforced", "powervision_moonform", "powervision_parallelself", "powervision_particlebeam",
            "powervision_personalatmosphere", "powervision_phasedtime", "powervision_precognition",
            "powervision_reactiveshield", "powervision_sensestar", "powervision_solarflare", "powervision_sunlessspace",
            "powervision_supernova", "powervision_voidform",
        };

        // the game's own database, and one per official plugin (materials\creations\<plugin>\materialsbeta.cdb)
        List<(string, HashSet<ulong>)> Materials()
        {
            var list = new List<(string, HashSet<ulong>)>();
            var paths = index.Archives.Select(n => n[..n.IndexOf(" - ", StringComparison.Ordinal)].ToLowerInvariant()).Distinct()
                .Select(plugin => $@"materials\creations\{plugin}\materialsbeta.cdb").Prepend(AssetFiles.CdbPath);
            foreach (var cdb in paths)
            {
                if (index.ArchiveOf(cdb) is not { } archive)
                {
                    // a DLC or Creation without a database is normal; the game without its own is not
                    if (cdb == AssetFiles.CdbPath) unread.Add(new(cdb, "none of the game's archives read here holds this material database, so the mod's .mat files weren't compared with it"));
                    continue;
                }
                try
                {
                    var bytes = AssetFiles.FromArchive(Path.Combine(dataDir, archive), cdb) ?? throw new InvalidDataException("the archive's reader doesn't find it");
                    var ids = AssetFiles.CdbIds(bytes);
                    if (ids.Count == 0) throw new InvalidDataException("no material was found in it");
                    list.Add(($"{archive} ({cdb})", ids));
                }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    unread.Add(new($"{archive} ({cdb})", $"this material database of the game couldn't be read ({e.Message}), so the mod's .mat files weren't compared with it"));
                }
            }
            return list;
        }
    }

    /// <summary>The game path a loose file replaces and what holds it, or null. First where triage puts the file; then, for
    /// a file in an installer's folders, from each later folder the game reads. An option folder can have a game folder's
    /// name ("interface\textures\a.dds"), so one is passed over when the next folder is Data or one the game reads too.</summary>
    static (string Path, string? Holder)? Landing(TriageContext c, GameFiles game, string rel)
    {
        var p = TriageFiles.GamePath(c, rel);
        while (true)
        {
            if (game.HolderOf(p) is { } a) return (p, a);
            if (GameFiles.HasVideo(p)) return (p, null);
            var slash = p.IndexOf('\\');
            if (slash < 0) return null;
            var rest = p[(slash + 1)..];
            if (TriageFiles.DataFolders.Contains(p[..slash]) && !(rest.IndexOf('\\') is > 0 and var next && (rest[..next] == "data" || TriageFiles.DataFolders.Contains(rest[..next])))) return null;
            p = rest;
        }
    }

    // ---------------------------------------------------------------- naming

    static bool WordChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

    /// <summary>Where the text first names the file, in any case, or -1. A script counts by its own name or its full name
    /// ("qf_foo", "fragments:quests:qf_foo", "QF_Foo.pex"), as package-check's names_script does; a slash before it is fine
    /// ("DoorScript/LockScript", "Scripts/Source/DoorScript.psc"). Any other file counts by its file name with the
    /// extension; folders written in front of it must be the file's own.</summary>
    internal static int NamedAt(string text, string path, string? script)
    {
        if (script == null) return FindWord(text, path[(path.LastIndexOf('\\') + 1)..], at => FileStart(text, at, path));
        bool Start(int at) => at == 0 || !WordChar(text[at - 1]) && text[at - 1] != ':';
        var own = FindWord(text, script[(script.LastIndexOf(':') + 1)..], Start);
        var full = FindWord(text, script, Start);
        return own < 0 ? full : full < 0 ? own : Math.Min(own, full);
    }

    static int FindWord(string text, string word, Func<int, bool> startsWell)
    {
        for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
            if ((at + word.Length == text.Length || !WordChar(text[at + word.Length])) && startsWell(at)) return at;
        return -1;
    }

    /// <summary>Whether a file name found at this place is the whole name ("helmet-color.dds" doesn't name "color.dds"), and
    /// whether the folders in front of it, if any, are the end of the file's own path.</summary>
    static bool FileStart(string text, int at, string path)
    {
        static bool Slash(char ch) => ch is '\\' or '/';
        if (at == 0) return true;
        var i = at - 1;
        if (!Slash(text[i])) return !WordChar(text[i]) && !(text[i] is '-' or '.' && i > 0 && WordChar(text[i - 1]));
        // back from the slash, as long as the text and the path agree
        var j = path.LastIndexOf('\\');
        while (i >= 0 && j >= 0 && (path[j] == '\\' ? Slash(text[i]) : char.ToLowerInvariant(text[i]) == path[j])) { i--; j--; }
        if (i < 0) return j < 0 || path[j] == '\\' || path[j + 1] == '\\';
        if (j < 0)
        {
            // the whole path: at the start of a word, or in any folder that isn't one of the game's own
            // ("Data\misc\list.txt" and "Red\misc\list.txt", not "textures\misc\list.txt")
            if (!Slash(text[i])) return !WordChar(text[i]);
            var from = i;
            while (from > 0 && WordChar(text[from - 1])) from--;
            return !TriageFiles.DataFolders.Contains(text[from..i].ToLowerInvariant());
        }
        return (path[j] == '\\' || path[j + 1] == '\\') && !WordChar(text[i]) && !Slash(text[i]) && text[i] != '-';
    }

    static string LineAt(string text, int at)
    {
        var from = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
        var to = text.IndexOf('\n', at);
        return text[from..(to < 0 ? text.Length : to)].Trim();
    }

    // ---------------------------------------------------------------- writers

    static string Count(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";

    /// <summary>The verdict in one line, from the same rows the writers print.</summary>
    public static string Verdict(Answer a)
    {
        var unread = a.NotChecked.Count == 0 ? "" : $"; {Count(a.NotChecked.Count, "thing", "things")} couldn't be checked";
        return a.Outcome switch
        {
            Outcome.NotNamed => $"{Count(a.NotNamed, "replaced game file isn't", "replaced game files aren't")} named in {SafeText.OneLine(Path.GetFileName(a.NamesFile))}{unread}",
            Outcome.NotChecked => $"can't tell which game files the mod replaces{unread}",
            _ => a.Items.Count == 0 ? "the mod replaces no game file" : $"{Count(a.Items.Count, "replaced game file, and it is", "replaced game files, and each is")} named in {SafeText.OneLine(Path.GetFileName(a.NamesFile))}",
        };
    }

    /// <summary>The answer as text: what wasn't checked, the files not named, then the named ones with the line that names
    /// each. max: the most lines of each kind; a cut list says so.</summary>
    public static string Text(Answer a, int max = 25)
    {
        var b = new StringBuilder();
        void List(string label, List<string> lines)
        {
            foreach (var l in lines.Take(max)) b.AppendLine($"{label,-12} {SafeText.OneLine(l)}");
            if (lines.Count > max) b.AppendLine($"{label,-12} and {lines.Count - max:N0} more (the JSON report lists every one)");
        }
        static string Of(Item i) => i.Path + (i.Script == null ? "" : $" (script {i.Script})") + (i.GameArchive == null ? " (the game's own file in Data)" : $", in the game's {i.GameArchive}") +
            $", replaced by {string.Join(", ", i.ModFiles.Take(3))}{(i.ModFiles.Count > 3 ? $" and {i.ModFiles.Count - 3} more" : "")}";
        // the part of the line around the name, so a word that only looks like the file's name ("door") is easy to spot
        static string Around(Item i)
        {
            const int Side = 50;
            var line = i.LineText!;
            var word = i.Script?[(i.Script.LastIndexOf(':') + 1)..] ?? i.Path[(i.Path.LastIndexOf('\\') + 1)..];
            var at = NamedAt(line, i.Path, i.Script);
            int from = Math.Max(0, at - Side), to = Math.Min(line.Length, at + word.Length + Side);
            return (from > 0 ? "..." : "") + line[from..to] + (to < line.Length ? "..." : "");
        }
        b.AppendLine($"Game files {SafeText.OneLine(a.Mod)} replaces: {a.Items.Count:N0} found, {a.Items.Count - a.NotNamed:N0} named in {SafeText.OneLine(a.NamesFile)}");
        b.AppendLine($"Compared with {Count(a.GameArchives.Count, "game archive", "game archives")} on this PC. Files of a DLC or Creation that isn't installed here aren't compared.");
        List("NOT CHECKED", a.NotChecked.Select(u => $"{u.What}: {u.Why}").ToList());
        List("NOT NAMED", a.Items.Where(i => !i.Named).Select(Of).ToList());
        List("NAMED", a.Items.Where(i => i.Named).Select(i => $"{Of(i)}; line {i.Line}: {Around(i)}").ToList());
        return b.ToString();
    }

    /// <summary>The answer as JSON, with every row.</summary>
    public static string Json(Answer a) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["mod"] = a.Mod,
        ["names_file"] = a.NamesFile,
        ["game_archives"] = a.GameArchives,
        ["outcome"] = a.Outcome switch { Outcome.Pass => "pass", Outcome.NotNamed => "not_named", _ => "not_checked" },
        ["replaced_count"] = a.Items.Count,
        ["not_named_count"] = a.NotNamed,
        ["not_checked_count"] = a.NotChecked.Count,
        ["replaced"] = a.Items.Select(i => new Dictionary<string, object?>
        {
            ["path"] = i.Path, ["script"] = i.Script, ["game_archive"] = i.GameArchive, ["mod_files"] = i.ModFiles,
            ["named"] = i.Named, ["line"] = i.Named ? i.Line : null, ["line_text"] = i.LineText,
        }).ToList(),
        ["not_checked"] = a.NotChecked.Select(u => new Dictionary<string, object?> { ["what"] = u.What, ["why"] = u.Why }).ToList(),
    }, JsonOut);

    static readonly JsonSerializerOptions JsonOut = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };   // a local file or stdout, never put in a web page
}
