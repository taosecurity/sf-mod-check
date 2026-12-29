// Words that must not appear in a release or a project folder (lane F, module M03): old names after a rename, another
// author's names in a clean-room rebuild, private paths. Read only: nothing in the input is changed.
//
// It looks in file and folder names, text files, plugin fields (every field of every record as stored, so EditorIDs,
// names, texts, script names and property values, and the header's author, description and masters), string files,
// compiled scripts (the string table with its doc strings, and the header's source path, user and machine) and the
// entries of BA2s and of archives inside archives. Everything it can't read is listed as not searched, and Verdict says
// Incomplete when that could hide a word.
//
// The words file and the allow list are plain text, one entry per line, # for a comment. An allow line is a phrase
// (a hit inside that phrase is hidden), or "<file pattern> | <phrase>" for only the files the pattern matches.
// The module takes no arguments, prints nothing and sets no exit code: Lines, Summary and Json write its result.
using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SfModCheck;

/// <summary>What to search and for what. Work is a folder of the run's own that archives are unpacked into; the
/// caller deletes it.</summary>
public sealed record ForbiddenTextSettings(string Input, string WordsFile, string Work)
{
    public string? AllowFile { get; init; }
    /// <summary>Only whole words: no letter or digit right before or after (an underscore ends a word).</summary>
    public bool WholeWord { get; init; }
    public bool MatchCase { get; init; }
    /// <summary>The largest text file read whole.</summary>
    public long MaxFileBytes { get; init; } = 64L * 1024 * 1024;
}

/// <summary>One forbidden word at one place. File is the path inside the input, " > " before a path inside an archive.</summary>
public sealed record ForbiddenHit(string File, string Place, string Word, string Excerpt);

/// <summary>Something that should have been searched and wasn't, with the reason.</summary>
public sealed record ForbiddenGap(string File, string Why);

public enum ForbiddenVerdict { Clean, Found, Incomplete, CannotRun }

public sealed class ForbiddenTextResult
{
    public required string Input { get; init; }
    /// <summary>Why nothing could be searched, or null.</summary>
    public string? Problem { get; set; }
    public List<string> Words { get; } = new();
    public List<ForbiddenHit> Hits { get; } = new();
    /// <summary>The hits the allow list keeps quiet.</summary>
    public List<ForbiddenHit> Allowed { get; } = new();
    /// <summary>Allow lines that hid nothing.</summary>
    public List<string> UnusedAllow { get; } = new();
    public List<ForbiddenGap> NotSearched { get; } = new();
    /// <summary>Files of a kind this check doesn't read (sounds, meshes, textures, programs): only their names were searched.</summary>
    public List<string> NamesOnly { get; } = new();
    /// <summary>Left out on purpose: a .git folder, the words file and the allow list themselves.</summary>
    public List<string> LeftOut { get; } = new();
    public int Names, TextFiles, Plugins, Scripts, StringFiles, Archives;

    public ForbiddenVerdict Verdict => Problem != null ? ForbiddenVerdict.CannotRun : Hits.Count > 0 ? ForbiddenVerdict.Found
        : NotSearched.Count > 0 ? ForbiddenVerdict.Incomplete : ForbiddenVerdict.Clean;
}

public static class ForbiddenText
{
    const int HeadBytes = 64 * 1024, MaxDepth = 4;

    /// <summary>Files that are text by their name: searched even when they hold zero bytes (the game's animtextdata .txt files do).</summary>
    static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".ini", ".json", ".xml", ".csv", ".tsv", ".yaml", ".yml", ".toml", ".cfg", ".log", ".html", ".htm", ".css", ".js",
        ".psc", ".ppj", ".py", ".ps1", ".bat", ".cmd", ".sh", ".cs", ".csproj", ".mat", ".rtf", ".svg",
    };

    static readonly Dictionary<string, string> FieldWords = new(StringComparer.Ordinal)
    {
        ["EDID"] = "EditorID", ["FULL"] = "name", ["DESC"] = "description", ["VMAD"] = "scripts",
    };
    static readonly Dictionary<string, string> HeaderWords = new(StringComparer.Ordinal)
    {
        ["CNAM"] = "author", ["SNAM"] = "description", ["MAST"] = "master",
    };

    public static ForbiddenTextResult Run(ForbiddenTextSettings s) => new Search(s).Run();

    // ---- text ----

    internal static readonly Encoding Cp1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    /// <summary>Bytes as text: each valid UTF-8 sequence as its character, any other byte as its Windows-1252 character,
    /// so one text can hold both and no byte is lost.</summary>
    internal static string Decode(ReadOnlySpan<byte> b)
    {
        if (Ascii.IsValid(b)) return Encoding.ASCII.GetString(b);
        var sb = new StringBuilder(b.Length);
        while (b.Length > 0)
        {
            int n = NextChar(b, out var rune);
            if (rune is { } r) sb.Append(r.ToString());
            else sb.Append(Cp1252.GetString(b[..1]));
            b = b[n..];
        }
        return sb.ToString();
    }

    static int NextChar(ReadOnlySpan<byte> b, out Rune? rune)
    {
        if (Rune.DecodeFromUtf8(b, out var r, out var n) == System.Buffers.OperationStatus.Done) { rune = r; return n; }
        rune = null;
        return 1;
    }

    /// <summary>A text file's bytes as text: UTF-16 by its byte order mark, else Decode.</summary>
    static string DecodeFile(byte[] b)
    {
        var text = Marked(b) is { } e ? e.GetString(b) : Decode(b);
        return text.StartsWith('\uFEFF') ? text[1..] : text;   // the byte order mark
    }

    static Encoding? Marked(ReadOnlySpan<byte> b) =>
        b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) ? Encoding.Unicode : b.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]) ? Encoding.BigEndianUnicode : null;

    /// <summary>Whether a file starting with these bytes is read as text: a UTF-16 byte order mark, or no zero byte.</summary>
    static bool IsText(ReadOnlySpan<byte> head) => Marked(head) != null || head[..Math.Min(head.Length, HeadBytes)].IndexOf((byte)0) < 0;

    static List<string> ListLines(string path, string what)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException($"the {what} {Path.GetFileName(path)} is larger than 16 MB");
        var text = DecodeFile(File.ReadAllBytes(path));
        if (text.Contains('\0')) throw new InvalidDataException($"the {what} {Path.GetFileName(path)} holds zero bytes, so it isn't plain text; save it as UTF-8");
        return text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#').ToList();
    }

    static bool IsBreak(char c) => char.IsControl(c) && c != '\t';

    /// <summary>The text around a hit, up to 40 characters each side, not past a line's or a binary string's end.</summary>
    static string Excerpt(string t, int at, int end)
    {
        int a = at, b = end;
        while (a > 0 && at - a < 40 && !IsBreak(t[a - 1])) a--;
        while (b < t.Length && b - end < 40 && !IsBreak(t[b])) b++;
        if (a > 0 && char.IsLowSurrogate(t[a])) a++;
        if (b < t.Length && char.IsLowSurrogate(t[b])) b--;
        return (a > 0 && !IsBreak(t[a - 1]) ? "..." : "") + t[a..b] + (b < t.Length && !IsBreak(t[b]) ? "..." : "");
    }

    sealed class AllowRule(string line, string phrase, Regex? files)
    {
        public readonly string Line = line, Phrase = phrase;
        public readonly Regex? Files = files;
        public bool Used;
    }

    sealed class Search(ForbiddenTextSettings s)
    {
        readonly ForbiddenTextResult r = new() { Input = s.Input };
        readonly StringComparison cmp = s.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        readonly List<AllowRule> allow = new();
        readonly List<(string Label, string Stem)> localized = new();
        readonly List<(string Home, string File)> stringFiles = new();
        int minWord, unpacked, files;

        public ForbiddenTextResult Run()
        {
            try
            {
                r.Words.AddRange(ListLines(s.WordsFile, "words file").Distinct(StringComparer.FromComparison(cmp)));
                if (r.Words.Count == 0) { r.Problem = $"the words file {Path.GetFileName(s.WordsFile)} holds no words; write one word per line"; return r; }
                minWord = r.Words.Min(w => Regex.Replace(w, @"[/\\]+", "/").Length);   // the shortest text a word can match
                if (s.AllowFile != null) foreach (var l in ListLines(s.AllowFile, "allow list")) allow.Add(Rule(l));
                Input();
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                Log.Write($"forbidden text: stopped: {e}");
                r.Problem = Said(e);
                return r;
            }
            foreach (var (label, stem) in localized)
            {
                // its own string files, in the Strings folder or an archive beside it; the CK and Mutagen write all three kinds
                var missing = StringExts.Where(x => !stringFiles.Any(f => f.Home.Equals(FolderOf(label), StringComparison.OrdinalIgnoreCase) && IsStringsOf(f.File, stem, x))).ToList();
                if (missing.Count > 0)
                    r.NotSearched.Add(new(label, $"the plugin is localized and its {string.Join(", ", missing)} files weren't found, so the texts in them weren't searched"));
            }
            r.UnusedAllow.AddRange(allow.Where(a => !a.Used).Select(a => a.Line));
            if (files == 0 && r.Hits.Count == 0 && r.NotSearched.Count == 0) r.Problem = "it holds no files";
            return r;
        }

        static readonly string[] StringExts = [".strings", ".dlstrings", ".ilstrings"];

        /// <summary>New_en.strings is New.esm's; New_Patch_en.strings isn't.</summary>
        static bool IsStringsOf(string file, string stem, string ext) =>
            file.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase) && file.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
            && file.IndexOf('_', stem.Length + 1) < 0;

        /// <summary>A label up to its last folder or archive, "" at the top.</summary>
        static string FolderOf(string label) => label[..(Math.Max(label.LastIndexOf('\\'), label.LastIndexOf("> ", StringComparison.Ordinal) is var i and >= 0 ? i + 1 : -1) + 1)];

        static string Said(Exception e) =>
            e is IOException or UnauthorizedAccessException or InvalidDataException ? e.Message : $"{e.GetType().Name}: {e.Message}";

        AllowRule Rule(string line)
        {
            var bar = line.IndexOf('|');
            var phrase = line[(bar + 1)..].Trim();
            var files = bar < 0 ? null : line[..bar].Trim();
            if (phrase.Length == 0 || files == "")
                throw new InvalidDataException($"the allow list line \"{line}\" needs a phrase, or a file pattern, a | and a phrase");
            return new(line, phrase, files == null ? null : Ba2Command.Glob(files));
        }

        // ---- containers ----

        void Input()
        {
            var full = Path.GetFullPath(s.Input);
            if (Directory.Exists(full)) { Folder("", full); return; }
            if (!File.Exists(full)) throw new FileNotFoundException($"there is no file or folder {s.Input}");
            var name = Path.GetFileName(full);
            if (ArchiveInput.IsArchive(full))
            {
                // the archive's own name counts too; an archive that can't be opened stops the run
                NameHits("", name, new(StringComparer.Ordinal));
                string dest;
                try { dest = Unpack(full); }
                catch (Exception e) when (Fatal.Recoverable(e)) { throw new InvalidDataException($"the archive {name} can't be read: {Said(e)}", e); }
                Folder("", dest, packed: true);
                return;
            }
            var files = new List<string> { full };
            if (ArchiveInput.IsPluginName(name))
            {
                // the plugin's archives and string files beside it, as the game loads them
                var stem = Path.GetFileNameWithoutExtension(name);
                files.AddRange(Beside(Path.GetDirectoryName(full)!, "*.ba2", stem + " - "));
                var strings = Path.Combine(Path.GetDirectoryName(full)!, "Strings");
                if (Directory.Exists(strings)) files.AddRange(Beside(strings, "*strings", stem + "_").Where(x => StringExts.Any(e => IsStringsOf(Path.GetFileName(x), stem, e))));
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in files)
            {
                var rel = Path.GetRelativePath(Path.GetDirectoryName(full)!, f).Replace(Path.DirectorySeparatorChar, '\\');
                NameHits("", rel, seen);
                One(rel, rel, f, 0);
            }
        }

        static IEnumerable<string> Beside(string dir, string pattern, string start) =>
            Directory.EnumerateFiles(dir, pattern, new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 })
                .Where(f => Path.GetFileName(f).StartsWith(start, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase);

        string Unpack(string archive)
        {
            var dest = Path.Combine(s.Work, "forbidden-" + ++unpacked);
            TriageCommand.Gather(TriageCommand.KindOf(archive)!.Value, archive, dest);
            // the unpacker makes no empty folders, and a folder's name can hold a word too (its guards passed every entry)
            if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                using (var z = System.IO.Compression.ZipFile.OpenRead(archive))
                    foreach (var e in z.Entries.Where(e => e.FullName.Replace('\\', '/').EndsWith('/')))
                        Directory.CreateDirectory(Path.Combine(dest, e.FullName.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar)));
            r.Archives++;
            return dest;
        }

        /// <summary>Every file and folder below root, by its own spelling. A link is listed, never followed.</summary>
        /// <param name="packed">root is an unpacked archive: a .git folder in one goes out with it, so it isn't left out on purpose</param>
        void Folder(string prefix, string root, int depth = 0, bool packed = false)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var folders = new Stack<string>([root]);
            while (folders.TryPop(out var dir))
            {
                List<FileSystemInfo> list;
                try
                {
                    list = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })
                        .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
                }
                catch (Exception e) when (dir != root && e is IOException or UnauthorizedAccessException)
                {
                    r.NotSearched.Add(new(prefix + Rel(dir), "the folder can't be read: " + e.Message));
                    continue;
                }
                var sub = new List<string>();
                foreach (var x in list)
                {
                    var rel = Rel(x.FullName);
                    if (x.Name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                    {
                        if (packed) r.NotSearched.Add(new(prefix + rel, "it is a .git folder, and those aren't searched"));
                        else r.LeftOut.Add(prefix + rel);
                        continue;
                    }
                    if (IsList(x.FullName, s.WordsFile) || (s.AllowFile != null && IsList(x.FullName, s.AllowFile))) { r.LeftOut.Add(prefix + rel); continue; }
                    NameHits(prefix, rel, seen);
                    if (TriageCommand.IsRealLink(x.FullName, x.Attributes)) r.NotSearched.Add(new(prefix + rel, "it is a link, and links aren't followed"));
                    else if (x is DirectoryInfo) sub.Add(x.FullName);
                    else One(prefix + rel, rel, x.FullName, depth);
                }
                sub.Reverse();
                foreach (var d in sub) folders.Push(d);
            }
            string Rel(string p) => Path.GetRelativePath(root, p).Replace(Path.DirectorySeparatorChar, '\\');
        }

        static bool IsList(string full, string list) => string.Equals(full, Path.GetFullPath(list), StringComparison.OrdinalIgnoreCase);

        /// <summary>One file on disk by its kind. An error in it is a gap, and the search goes on.</summary>
        void One(string label, string rel, string full, int depth)
        {
            files++;
            try
            {
                if (ArchiveInput.IsArchive(full))
                {
                    if (depth >= MaxDepth) { r.NotSearched.Add(new(label, $"it is an archive more than {MaxDepth} archives deep")); return; }
                    var dest = Unpack(full);
                    try { Folder(label + " > ", dest, depth + 1, packed: true); }
                    finally { try { Directory.Delete(dest, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"forbidden text: can't remove {dest}: {e.Message}"); } }
                }
                else if (rel.EndsWith(".ba2", StringComparison.OrdinalIgnoreCase)) Ba2(label, full);
                else if (ArchiveInput.IsPluginName(rel)) PluginFile(label, full);
                else
                {
                    var len = new FileInfo(full).Length;
                    Content(label, rel, len, () => { using var f = File.OpenRead(full); var b = new byte[Math.Min(len, HeadBytes)]; f.ReadExactly(b); return b; }, () => File.ReadAllBytes(full));
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                Log.Write($"forbidden text: {label}: {e}");
                r.NotSearched.Add(new(label, "it can't be read: " + Said(e)));
            }
        }

        void Ba2(string label, string full)
        {
            var index = Ba2Command.Read(full);
            r.Archives++;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            using var f = File.OpenRead(full);
            foreach (var it in index.Items)
            {
                var name = it.RawName.Replace('/', '\\').TrimStart('\\');
                var inner = label + " > " + name;
                NameHits(label + " > ", name, seen);
                if (name.Contains('\uFFFD')) r.NotSearched.Add(new(inner, "its name isn't stored as UTF-8, so part of it can't be read"));
                if (index.Type != "GNRL") { r.NamesOnly.Add(inner); continue; }
                try
                {
                    if (ArchiveInput.IsPluginName(name) || ArchiveInput.IsArchive(name) || name.EndsWith(".ba2", StringComparison.OrdinalIgnoreCase))
                    {
                        r.NotSearched.Add(new(inner, "a plugin or an archive inside a BA2 isn't read; extract it and check it on its own"));
                        continue;
                    }
                    Content(inner, name, it.Size, () => Ba2Command.EntryHead(f, index, it, HeadBytes, Ba2Command.MaxPackedInMemory), () => Ba2Command.EntryBytes(f, index, it, Math.Max(s.MaxFileBytes, Pex.MaxBytes)));
                }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    Log.Write($"forbidden text: {inner}: {e}");
                    r.NotSearched.Add(new(inner, "it can't be read: " + Said(e)));
                }
            }
        }

        // ---- contents ----

        void Content(string label, string name, long size, Func<byte[]> head, Func<byte[]> all)
        {
            var ext = Path.GetExtension(name.Split('\\')[^1]).ToLowerInvariant();
            bool script = ext == ".pex", strings = ext is ".strings" or ".dlstrings" or ".ilstrings";
            var start = script || strings ? [] : head();
            if (Unopened(start) is { } kind) { r.NotSearched.Add(new(label, $"it is {kind}, which this check doesn't open under this name")); return; }
            if (!script && !strings && !IsText(start) && !TextExts.Contains(ext)) { r.NamesOnly.Add(label); return; }
            var max = script ? Pex.MaxBytes : s.MaxFileBytes;
            if (size > max) { r.NotSearched.Add(new(label, $"it is {size:N0} bytes, larger than the {max:N0} this check reads")); return; }
            var data = all();
            if (script) Script(label, name, data);
            else if (strings) StringFile(label, name, data, ext);
            else TextFile(label, name, data);
        }

        /// <summary>A file that holds text this check can't see, by its first bytes: an archive, a document, or a plugin or
        /// script under another name (a .docx is a zip; New.esm.bak is a plugin).</summary>
        static string? Unopened(ReadOnlySpan<byte> b) =>
            // four plain letters can also start a text ("TES4 is the first word ..."), so those need a zero byte near them
            b.StartsWith("PK\u0003\u0004"u8) ? "a zip or an office document" : b.Length > 3 && b[0] == (byte)'7' && b[1] == (byte)'z' && b[2] == 0xBC && b[3] == 0xAF ? "a 7z archive"
            : b.StartsWith("Rar!"u8) && !IsText(b) ? "a rar archive" : b.Length > 2 && b[0] == 0x1F && b[1] == 0x8B && b[2] == 8 ? "a gzip archive"
            : b.StartsWith("%PDF-"u8) ? "a PDF" : b.StartsWith("BTDX"u8) && !IsText(b) ? "a BA2 archive" : b.StartsWith("TES4"u8) && !IsText(b) ? "a plugin"
            : b.Length > 3 && BinaryPrimitives.ReadUInt32LittleEndian(b) == Pex.Magic ? "a compiled script" : null;

        void TextFile(string label, string name, byte[] data)
        {
            r.TextFiles++;
            Lined(label, name, DecodeFile(data));
            // zero bytes and no byte order mark: binary data, or UTF-16 that doesn't say so. Every reading is searched.
            if (Marked(data) != null || !data.AsSpan().Contains((byte)0)) return;
            Lined(label, name, Encoding.Unicode.GetString(data));
            Lined(label, name, Encoding.BigEndianUnicode.GetString(data));
        }

        void Lined(string label, string name, string text)
        {
            // by position, so the lines are counted once
            int line = 1, lineAt = 0, at = 0;
            foreach (var (from, end, word) in Find(text, null).OrderBy(h => h.At).ToList())
            {
                for (; at < from; at++) if (text[at] == '\n') { line++; lineAt = at + 1; }
                Add(label, name, $"line {line}, column {from - lineAt + 1}", word, text, from, end);
            }
        }

        void Script(string label, string name, byte[] data)
        {
            var pex = Pex.Read(data, name);   // checks every bound; a script it can't read is a gap
            // the same strings from their stored bytes: Pex reads them as UTF-8, and a doc string compiled from a
            // Windows-1252 source isn't
            int p = 16;
            string Str() { int n = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p)); p += 2 + n; return Decode(data.AsSpan(p - n, n)); }
            r.Scripts++;
            foreach (var place in new[] { "script header, source file", "script header, user", "script header, computer" }) Text(label, name, place, Str());
            p += 2;
            var docs = new HashSet<string>(pex.DebugPropertyGroups.Select(g => g.Doc), StringComparer.Ordinal);
            foreach (var o in pex.Objects)
                docs.UnionWith(o.Structs.SelectMany(x => x.Members).Select(m => m.Doc).Concat(o.Properties.Select(x => x.Doc)).Concat(o.Functions().Select(x => x.Doc)).Append(o.Doc));
            var constants = Pex.StringConstants(pex).Select(c => c.Text).ToHashSet(StringComparer.Ordinal);
            foreach (var asRead in pex.Strings)
                Text(label, name, docs.Contains(asRead) ? "doc string" : constants.Contains(asRead) ? "text in the script" : "name in the script", Str());
        }

        /// <summary>A string file: a count, the data's size, then an ID and an offset for each string. A .strings text ends
        /// at a zero byte; the other two kinds store its length first.</summary>
        void StringFile(string label, string name, byte[] d, string ext)
        {
            var count = d.Length < 8 ? uint.MaxValue : BinaryPrimitives.ReadUInt32LittleEndian(d);
            long start = 8 + 8L * count;
            if (start > d.Length) throw new InvalidDataException("its string list runs past the end of the file");
            for (int i = 0; i < count; i++)
            {
                var id = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(8 + 8 * i));
                long at = start + BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(12 + 8 * i)), end = d.Length;
                if (ext != ".strings" && at + 4 <= d.Length) { end = at + 4 + BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan((int)at)); at += 4; }
                if (at > end || end > d.Length) throw new InvalidDataException($"string {id:X8} runs past the end of the file");
                var body = d.AsSpan((int)at, (int)(end - at));
                if (ext == ".strings" && body.IndexOf((byte)0) is var z and >= 0) body = body[..z];
                Text(label, name, $"string {id:X8}", Decode(body));
            }
            r.StringFiles++;
            // home: the folder that holds the Strings folder, or the BA2 it is in
            var ba2 = label.LastIndexOf(".ba2 > ", StringComparison.OrdinalIgnoreCase);
            var home = ba2 >= 0 && ba2 + 7 + name.Length == label.Length ? FolderOf(label[..ba2]) : FolderOf(FolderOf(label).TrimEnd('\\'));
            stringFiles.Add((home, name.Split('\\')[^1]));
        }

        void PluginFile(string label, string full)
        {
            using var f = new RawFile(full);
            if (f.Length >= 24 && f.Sig(0) == "TES4" && 24 + (long)f.U32(4) <= f.Length)
            {
                if ((f.U32(8) & Flags.Localized) != 0) localized.Add((label, Path.GetFileNameWithoutExtension(full)));
                var fields = Subrecords.Parse(f.Span(24, (int)f.U32(4)), out var bad);
                if (bad != null) r.NotSearched.Add(new(label, "part of the plugin's header can't be read: " + bad));
                foreach (var (type, data) in fields) Field(label, full, "plugin header", type, data, HeaderWords);
            }
            var walk = new RawWalker(f, deep: false, (_, _, _) => { });
            walk.OnRecord = rec =>
            {
                var where = $"{rec.Sig} {rec.FormId:X8}";
                void Gap(string why) => r.NotSearched.Add(new(label, $"record {where}: {why}"));
                if (rec.Size > int.MaxValue) { Gap("it is too large to read"); return; }
                var body = f.Span(rec.Offset + 24, (int)rec.Size);
                if ((rec.Flags & Flags.Compressed) != 0)
                {
                    var open = Subrecords.Decompress(body, out var why);
                    if (open == null) { Gap(why!); return; }
                    body = open;
                }
                var fields = Subrecords.Parse(body, out var bad);
                if (bad != null) Gap("part of it can't be read: " + bad);
                if (fields.FirstOrDefault(x => x.Type == "EDID").Data is { } ed) where += " " + Decode(ed).TrimEnd('\0');
                foreach (var (type, data) in fields) Field(label, full, where, type, data, FieldWords);
            };
            walk.Walk();
            if (walk.StoppedEarly != null) r.NotSearched.Add(new(label, "part of the plugin can't be read: " + walk.StoppedEarly));
            r.Plugins++;
        }

        void Field(string label, string full, string where, string type, byte[] data, Dictionary<string, string> words)
        {
            if (data.Length < minWord) return;
            var text = Decode(data);
            foreach (var (at, end, word) in Find(text, data))
                Add(label, Path.GetFileName(full), $"{where}, {type}{(words.TryGetValue(type, out var w) ? $" ({w})" : "")}", word, text, at, end);
        }

        // ---- finding and keeping ----

        /// <summary>A path's hits: each file and folder name is reported once, however many files the folder holds.</summary>
        void NameHits(string prefix, string rel, HashSet<string> seen)
        {
            r.Names++;
            foreach (var (at, end, word) in Find(rel, null))
            {
                var stop = rel.IndexOf('\\', end - 1);
                var part = stop < 0 ? rel : rel[..stop];
                var key = $"{at}|{word}|{part.ToLowerInvariant()}";
                if (seen.Contains(key)) continue;
                // hidden for this file only: an allow phrase can name more of the path than the folder the hit is in
                bool hidden = Hidden(prefix + part, part, rel, at, end);
                if (seen.Add(hidden ? "hidden " + key : key)) Keep(hidden, prefix + part, "its name", word, rel, at, end);
            }
        }

        void Text(string label, string file, string place, string text)
        {
            foreach (var (at, end, word) in Find(text, null)) Add(label, file, place, word, text, at, end);
        }

        /// <summary>Every place a word stands in the text. binary: the field the text was decoded from, where a stored
        /// length can end a string with no zero byte after it.</summary>
        IEnumerable<(int At, int End, string Word)> Find(string text, byte[]? binary)
        {
            foreach (var word in r.Words)
                for (int from = 0; Next(text, word, from) is var (at, end);)
                {
                    bool take = !s.WholeWord || Whole(text, at, end, binary);
                    if (take) yield return (at, end, word);
                    from = take ? end : at + 1;
                }
        }

        readonly Dictionary<string, Regex> slashed = new(StringComparer.Ordinal);

        /// <summary>The next place a word or phrase stands. A slash in it matches either slash, one or two of them, so a
        /// path is found however a file writes it (JSON doubles its backslashes).</summary>
        (int At, int End)? Next(string text, string word, int from)
        {
            if (from > text.Length) return null;
            if (word.AsSpan().IndexOfAny('/', '\\') < 0) return text.IndexOf(word, from, cmp) is var i and >= 0 ? (i, i + word.Length) : null;
            if (!slashed.TryGetValue(word, out var rx))
                slashed[word] = rx = new Regex(string.Join(@"[/\\]{1,2}", Regex.Split(word, @"[/\\]+").Select(Regex.Escape)),
                    RegexOptions.CultureInvariant | (s.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase));
            return rx.Match(text, from) is { Success: true } m ? (m.Index, m.Index + m.Length) : null;
        }

        static bool Whole(string t, int at, int end, byte[]? binary) =>
            (at == 0 || !char.IsLetterOrDigit(t[at]) || !char.IsLetterOrDigit(t[at - 1]))
            && (end == t.Length || !char.IsLetterOrDigit(t[end - 1]) || !char.IsLetterOrDigit(t[end]) || (binary != null && EndsByLength(binary, at, end)));

        /// <summary>Whether a stored string ends right after the hit, by the 2-byte or 4-byte length in front of it: a script
        /// property's text has no zero byte at its end, so the next value's first byte can look like a letter.</summary>
        static bool EndsByLength(byte[] d, int at, int end)
        {
            int from = ByteAt(d, at), to = ByteAt(d, end);
            for (int p = from; p >= 2; p--)
            {
                if (BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p - 2)) == to - p) return true;
                if (p >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p - 4)) == to - p) return true;
                if (d[p - 1] == 0) return false;
            }
            return false;
        }

        /// <summary>The byte a character of Decode's text starts at.</summary>
        static int ByteAt(byte[] d, int ch)
        {
            int b = 0;
            for (int c = 0; c < ch;) { b += NextChar(d.AsSpan(b), out var rune); c += rune?.Utf16SequenceLength ?? 1; }
            return b;
        }

        void Add(string label, string file, string place, string word, string text, int at, int end) =>
            Keep(Hidden(label, file, text, at, end), label, place, word, text, at, end);

        void Keep(bool hidden, string label, string place, string word, string text, int at, int end) =>
            (hidden ? r.Allowed : r.Hits).Add(new(label, place, word, Excerpt(text, at, end)));

        bool Hidden(string label, string file, string text, int at, int end)
        {
            bool hidden = false;
            foreach (var a in allow)   // every rule that fits counts as used
                if (InFiles(a, label, file) && Covers(text, at, end, a.Phrase)) hidden = a.Used = true;
            return hidden;
        }

        static bool InFiles(AllowRule a, string label, string file) =>
            a.Files == null || new[] { label, file, file.Split('\\')[^1] }.Any(x => a.Files.IsMatch(Ba2Names.Normalize(x)));

        bool Covers(string text, int at, int end, string phrase)
        {
            // only the text around the hit; twice the length, because a slash can stand doubled
            if (2 * phrase.Length < end - at) return false;   // too short to hold the hit
            int start = Math.Max(0, end - 2 * phrase.Length);
            text = text[start..Math.Min(text.Length, at + 2 * phrase.Length)];
            at -= start; end -= start;
            for (int from = 0; Next(text, phrase, from) is var (a, b) && a <= at; from = a + 1)
                if (b >= end) return true;
            return false;
        }
    }

    // ---- output ----

    static string N(int n, string one, string? many = null) => $"{n:N0} {(n == 1 ? one : many ?? one + "s")}";

    /// <summary>The report as text lines, without the RESULT line. max: the most rows of each list (0: all).</summary>
    public static List<string> Lines(ForbiddenTextResult r, int max)
    {
        var o = new List<string>();
        if (r.Problem != null) return o;
        void List<T>(string title, IReadOnlyList<T> rows, Func<T, string> line)
        {
            if (rows.Count == 0) return;
            o.Add(title);
            var shown = max <= 0 ? rows.Count : Math.Min(max, rows.Count);
            for (int i = 0; i < shown; i++) o.Add("  " + SafeText.OneLine(line(rows[i])));
            if (shown < rows.Count) o.Add($"  ... and {rows.Count - shown:N0} more (--max 0 lists them all)");
        }
        List($"{N(r.Hits.Count, "hit")}:", r.Hits, h => $"{h.File}: {h.Place}: \"{h.Word}\" in \"{h.Excerpt}\"");
        List($"NOT SEARCHED ({N(r.NotSearched.Count, "item")}), so a word could be hidden there:", r.NotSearched, g => $"{g.File}: {g.Why}");
        List("Names only (contents of these kinds aren't searched):",
            r.NamesOnly.GroupBy(f => Path.GetExtension(f.Split('\\')[^1]).ToLowerInvariant()).OrderBy(g => g.Key, StringComparer.Ordinal).ToList(),
            g => $"{N(g.Count(), "file")} {(g.Key == "" ? "with no extension" : g.Key)}, for example {g.First()}");
        List("Left out on purpose:", r.LeftOut, f => f);
        List("Allow list lines that hid nothing:", r.UnusedAllow, l => l);
        o.Add($"Searched for {N(r.Words.Count, "word")} in {N(r.Names, "file and folder name")}, {N(r.TextFiles, "text file")}, {N(r.Plugins, "plugin")}, " +
              $"{N(r.Scripts, "compiled script")}, {N(r.StringFiles, "string file")} and {N(r.Archives, "archive")}.");
        return o;
    }

    /// <summary>What the RESULT line says after its verdict word.</summary>
    public static string Summary(ForbiddenTextResult r)
    {
        if (r.Problem != null) return SafeText.OneLine(r.Problem);
        var t = r.Hits.Count == 0 ? "no forbidden text found" : $"{N(r.Hits.Count, "hit")} in {N(r.Hits.Select(h => h.File).Distinct(StringComparer.Ordinal).Count(), "file or folder", "files or folders")}";
        if (r.Allowed.Count > 0) t += $", {r.Allowed.Count:N0} hidden by the allow list";
        if (r.NotSearched.Count > 0) t += $", {N(r.NotSearched.Count, "item")} not searched";
        if (r.NamesOnly.Count > 0) t += $", {N(r.NamesOnly.Count, "file")} searched by name only";
        return t;
    }

    /// <summary>The whole result, uncut.</summary>
    public static JsonObject Json(ForbiddenTextResult r)
    {
        static JsonArray Strs(IEnumerable<string> l) => new(l.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        static JsonArray Hits(IEnumerable<ForbiddenHit> l) => new(l.Select(h => (JsonNode?)new JsonObject
        {
            ["file"] = h.File, ["place"] = h.Place, ["word"] = h.Word, ["text"] = h.Excerpt,
        }).ToArray());
        return new JsonObject
        {
            ["input"] = r.Input,
            ["result"] = r.Verdict switch { ForbiddenVerdict.Clean => "clean", ForbiddenVerdict.Found => "found", ForbiddenVerdict.Incomplete => "not all searched", _ => "cannot run" },
            ["error"] = r.Problem,
            ["words"] = Strs(r.Words),
            ["hits"] = Hits(r.Hits),
            ["allowed"] = Hits(r.Allowed),
            ["unusedAllow"] = Strs(r.UnusedAllow),
            ["notSearched"] = new JsonArray(r.NotSearched.Select(g => (JsonNode?)new JsonObject { ["file"] = g.File, ["why"] = g.Why }).ToArray()),
            ["namesOnly"] = Strs(r.NamesOnly),
            ["leftOut"] = Strs(r.LeftOut),
            ["searched"] = new JsonObject
            {
                ["names"] = r.Names, ["textFiles"] = r.TextFiles, ["plugins"] = r.Plugins, ["scripts"] = r.Scripts, ["stringFiles"] = r.StringFiles, ["archives"] = r.Archives,
            },
        };
    }
}
