// text --languages and --string-id (0.37.1): a plugin's text in every language it ships. Reads a localized plugin's three string tables
// (.strings, .dlstrings, .ilstrings), loose or in the plugin's own archives, and reports the strings a language lacks,
// tables whose counts differ, the text each record uses in one language, and where one string ID is. Read only.
// The tables are read by Mutagen (StringsLookupOverlay) with its Starfield encoding for each language.
using System.Text.Json.Nodes;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Strings;
using Mutagen.Bethesda.Strings.DI;
using Noggog;
using SfModCheck.Conflict;

namespace SfModCheck;

public static class Languages
{
    /// <summary>What to read. AssetDir holds the plugin's "Strings" folder and its archives. Records is the opened
    /// plugin whose records say which strings are used (null: tables only). Language is a file code (en, fr, ptbr,
    /// zhhans) or a name (French); null is English. Id looks up one string ID. Types limits the records, and
    /// the missing strings to those that these records use.</summary>
    public sealed record Settings(string PluginPath, string AssetDir, PluginInfo? Records = null, string? Language = null,
        uint? Id = null, IReadOnlySet<string>? Types = null)
    {
        /// <summary>The mod archive the plugin was unpacked from, or null. Its files are then named by their place in it.</summary>
        public string? Archive { get; init; }
        internal string Place(string path) => Archive == null ? path
            : Path.GetRelativePath(AssetDir, path) is var p && p == "." ? Archive : $"{Archive}: {p}";
    }

    /// <summary>The three tables, in the order they are printed.</summary>
    internal static readonly (StringsSource Source, string Ext)[] Kinds =
        [(StringsSource.Normal, "strings"), (StringsSource.DL, "dlstrings"), (StringsSource.IL, "ilstrings")];

    /// <summary>The nine languages the game ships, by file code.</summary>
    internal static readonly string[] GameCodes = ["en", "de", "es", "fr", "it", "ja", "pl", "ptbr", "zhhans"];

    /// <summary>One table file that was read. Also lists the other places that have the same table and weren't read.</summary>
    public sealed record Table(string Language, string Kind, string From, IReadOnlyDictionary<uint, string> Strings, List<string> Also);

    /// <summary>A string that a table of this kind has in some shipped language and not in Lacking.</summary>
    public sealed record Missing(string Kind, uint Id, List<string> Lacking, string ShownIn, string Text, string? UsedBy);

    /// <summary>One string a record uses. Id and Table are null in a plugin that isn't localized. Table is the one the
    /// game reads this field from. A null Text means the chosen language's table lacks the ID, and then Elsewhere says
    /// which languages have it there; with NotRead, that table couldn't be read, so nothing is known.</summary>
    public sealed record Use(string Field, uint? Id, string? Table, string? Text, List<string> Elsewhere, bool NotRead = false);

    public sealed record Rec(string Type, string FormKey, string? EditorId, List<Use> Strings);

    /// <summary>Where the looked-up ID is: one entry per shipped language and kind that holds it.</summary>
    public sealed record Hit(string Language, string Kind, string Text);

    public sealed class Result
    {
        public required string Plugin;
        /// <summary>False when the plugin couldn't be opened, so nothing else here is known.</summary>
        public bool Opened = true;
        public bool Localized;
        /// <summary>The chosen language's file code; "" in a plugin that isn't localized.</summary>
        public string Language = "en";
        /// <summary>Only the records of some types were read (--type), and so only their strings can be missing.</summary>
        public bool SomeTypes;
        public List<Table> Tables = new();
        /// <summary>The languages with at least one table file, read or not.</summary>
        public List<string> Shipped = new();
        /// <summary>Game languages with no table at all.</summary>
        public List<string> NotShipped = new();
        public List<Missing> MissingStrings = new();
        public List<Rec> Records = new();
        public bool RecordsRead;
        public uint? Id;
        public List<Hit> Hits = new();
        public List<string> IdUsedBy = new();
        /// <summary>Everything that could not be read. Anything here means the answer is not complete.</summary>
        public List<string> NotChecked = new();

        /// <summary>Strings with bytes that aren't text in the encoding their language is read in (shown as U+FFFD).</summary>
        public List<(string Language, string Kind, uint Id, string Text)> Undecoded =>
            Tables.SelectMany(t => t.Strings.Where(s => s.Value.Contains('\uFFFD')).OrderBy(s => s.Key).Select(s => (t.Language, t.Kind, s.Key, s.Value))).ToList();

        /// <summary>The kinds whose string counts differ between the shipped languages (a language with no file counts 0).</summary>
        public List<(string Kind, List<(string Language, int Count)> Counts)> CountDifferences()
        {
            var list = new List<(string, List<(string, int)>)>();
            if (Incomplete) return list;
            foreach (var (_, kind) in Kinds)
            {
                var counts = Shipped.Where(l => !Unread.Contains((l, kind)))
                    .Select(l => (l, Tables.FirstOrDefault(t => t.Language == l && t.Kind == kind)?.Strings.Count ?? 0)).ToList();
                if (counts.Select(c => c.Item2).Distinct().Count() > 1) list.Add((kind, counts));
            }
            return list;
        }

        /// <summary>Tables that exist and couldn't be read.</summary>
        internal HashSet<(string Language, string Kind)> Unread = new();

        /// <summary>A folder or archive couldn't be read, so which tables there are isn't known.</summary>
        internal bool Incomplete;

        /// <summary>Table files named for no language (a copy such as "Mod_en - Copy.strings").</summary>
        public List<string> Ignored = new();

        /// <summary>Record strings the chosen language lacks.</summary>
        public int Unresolved => Localized ? Records.Sum(r => r.Strings.Count(s => s.Text == null && !s.NotRead)) : 0;

        /// <summary>0 = nothing is missing, 1 = a string is missing somewhere (or the ID wasn't found), 2 = not all was
        /// read. Strings that don't decode are only noted: what the game shows for them isn't tested.</summary>
        public int ExitCode => NotChecked.Count > 0 ? 2
            : Id != null ? (Hits.Count > 0 || (!Localized && IdUsedBy.Count > 0) ? 0 : 1)
            : MissingStrings.Count > 0 || Unresolved > 0 ? 1 : 0;
    }

    /// <summary>A language code or name as the file code, or null when the game's files have no such language.</summary>
    public static string? Code(string name)
    {
        var n = name.Trim();
        foreach (var l in Enum.GetValues<Language>())
        {
            string code;
            try { code = StringsUtility.GetLanguageString(StringsLanguageFormat.Iso, l).ToLowerInvariant(); }
            catch (Exception e) when (Fatal.Recoverable(e)) { continue; }   // a language with no file code
            if (n.Equals(code, StringComparison.OrdinalIgnoreCase) || n.Equals(l.ToString(), StringComparison.OrdinalIgnoreCase)) return code;
        }
        return null;
    }

    static Language? LanguageOf(string code) =>
        StringsUtility.TryGetLanguage(StringsLanguageFormat.Iso, code, out var l) ? l : null;

    public static Result Read(Settings s)
    {
        var file = Path.GetFileName(s.PluginPath);
        var r = new Result { Plugin = file, Id = s.Id, SomeTypes = s.Types != null };
        RawHeader? head = null;
        try { head = RawHeader.Read(s.PluginPath); }
        catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"languages: {file}: {e}"); }
        if (head == null) { return NotOpened(file, "can't be read as a plugin"); }
        r.Localized = (head.Flags & Flags.Localized) != 0;
        r.Language = !r.Localized ? "" : Code(s.Language ?? "en") ?? "";
        if (r.Localized)
        {
            if (r.Language.Length == 0) { r.NotChecked.Add($"\"{s.Language}\" isn't a language code the game's files use ({string.Join(", ", GameCodes)})"); return r; }
            ReadTables(r, Path.GetFileNameWithoutExtension(file), s);
            if (r.Shipped.Count == 0 && r.NotChecked.Count == 0)
                r.NotChecked.Add($"{file} is localized and no string table was found: they belong in Strings\\{Path.GetFileNameWithoutExtension(file)}_en.strings " +
                                 $"(and .dlstrings, .ilstrings) under {s.Place(s.AssetDir)}, or in an archive named after the plugin there");
            else if (s.Id == null && r.Shipped.Count > 0 && !r.Shipped.Contains(r.Language) && !r.Incomplete)   // a lookup shows every language
                r.NotChecked.Add($"{file} has no string table for \"{r.Language}\": it has {string.Join(", ", r.Shipped)} (--lang takes one of them)");
            if (!r.Incomplete) r.NotShipped = GameCodes.Where(c => !r.Shipped.Contains(c)).ToList();
        }
        var usedBy = new Dictionary<(string Kind, uint Id), string>();
        if (s.Records is { } info) ReadRecords(r, info, s.Types, usedBy);
        if (r.Localized)
        {
            FindMissing(r, usedBy);
            if (s.Id is { } id)
                foreach (var t in r.Tables)
                    if (t.Strings.TryGetValue(id, out var text)) r.Hits.Add(new(t.Language, t.Kind, text));
        }
        Log.Write($"languages: {file}: {r.Tables.Count} tables, {r.Shipped.Count} languages, {r.MissingStrings.Count} strings missing, " +
                  $"{r.Records.Count} records with text, {r.NotChecked.Count} not checked");
        return r;
    }

    /// <summary>The result for a plugin that couldn't be opened.</summary>
    public static Result NotOpened(string file, string why) => new() { Plugin = file, Opened = false, Language = "", NotChecked = [$"{file} {why}"] };

    // ---- the tables ----

    /// <summary>"mod_fr.dlstrings" of the plugin "mod" as ("fr", "dlstrings"), else null.</summary>
    static (string Code, string Kind)? NameOf(string name, string stem)
    {
        var ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        if (!Kinds.Any(k => k.Ext == ext)) return null;
        var bare = Path.GetFileNameWithoutExtension(name);
        if (!bare.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase)) return null;
        var code = bare[(stem.Length + 1)..].ToLowerInvariant();
        return code.Length == 0 || code.Contains('_') ? null : (code, ext);   // Mod_Extra_en is the plugin Mod_Extra's
    }

    static void ReadTables(Result r, string stem, Settings s)
    {
        var dir = s.AssetDir;
        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0, IgnoreInaccessible = false };
        var found = new Dictionary<(string Code, string Kind), (string From, Func<byte[]> Bytes, List<string> Also)>();
        void Add(string name, string from, Func<byte[]> bytes)
        {
            if (NameOf(name, stem) is not { } key) return;
            if (found.TryGetValue(key, out var first)) first.Also.Add(from);
            else found[key] = (from, bytes, new());
        }
        // loose files first: the game reads them over an archive's
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(dir, "Strings", options))
                foreach (var f in Directory.EnumerateFiles(folder, "*", options).Order(StringComparer.OrdinalIgnoreCase))
                    Add(Path.GetFileName(f), s.Place(f), () => File.ReadAllBytes(f));
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { r.Incomplete = true; r.NotChecked.Add($"the Strings folder under {s.Place(dir)} can't be read ({e.GetType().Name})"); }
        var archives = new List<string>();
        try
        {
            archives = Directory.EnumerateFiles(dir, "*.ba2", options).Where(a =>
            {
                var n = Path.GetFileNameWithoutExtension(a);
                return n.Equals(stem, StringComparison.OrdinalIgnoreCase) || n.StartsWith(stem + " - ", StringComparison.OrdinalIgnoreCase);
            }).Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { r.Incomplete = true; r.NotChecked.Add($"the archives under {s.Place(dir)} can't be listed ({e.GetType().Name})"); }
        foreach (var a in archives)
        {
            try
            {
                if (Ba2Names.Type(a) != "GNRL") continue;   // texture archives hold no strings
                if (!Ba2Names.Read(a).Any(n => NameOf(n[(n.LastIndexOf('\\') + 1)..], stem) != null)) continue;
                foreach (var f in Archive.CreateReader(GameRelease.Starfield, a).Files)
                {
                    var n = Ba2Names.Normalize(f.Path);
                    if (n.StartsWith(@"strings\", StringComparison.Ordinal)) Add(n[8..], $"{Path.GetFileName(a)}: {n}", f.GetBytes);
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                Log.Write($"languages: {a}: {e}");
                r.Incomplete = true;
                r.NotChecked.Add($"{Path.GetFileName(a)} can't be read ({e.GetType().Name}), so any string tables in it are left out");
            }
        }
        var order = found.Keys.Select(k => k.Code).Distinct()
            .OrderBy(c => Array.IndexOf(GameCodes, c) is var i and >= 0 ? i : int.MaxValue).ThenBy(c => c, StringComparer.Ordinal).ToList();
        foreach (var code in order)
        {
            var language = LanguageOf(code);
            if (language == null)
            {
                r.Ignored.AddRange(found.Where(f => f.Key.Code == code).Select(f => f.Value.From));
                continue;
            }
            r.Shipped.Add(code);
            var encoding = MutagenEncoding.Default.GetEncoding(GameRelease.Starfield, language.Value);
            foreach (var (source, kind) in Kinds)
            {
                if (!found.TryGetValue((code, kind), out var f)) continue;
                try { r.Tables.Add(new(code, kind, f.From, Parse(f.Bytes(), source, encoding), f.Also)); }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    Log.Write($"languages: {f.From}: {e}");
                    r.Unread.Add((code, kind));
                    r.NotChecked.Add($"{f.From} can't be read: {(e is InvalidDataException ? e.Message : e.GetType().Name)}");
                }
            }
        }
    }

    /// <summary>One table's strings by ID. A table is a count, a data size, count pairs of ID and offset, then the data.
    /// The sizes are checked first, so a cut file is never read as a short table.</summary>
    static Dictionary<uint, string> Parse(byte[] bytes, StringsSource source, IMutagenEncoding encoding)
    {
        if (bytes.Length < 8) throw new InvalidDataException("it is shorter than a table's header");
        long count = BitConverter.ToUInt32(bytes, 0), size = BitConverter.ToUInt32(bytes, 4);
        if (8 + count * 8 + size > bytes.Length) throw new InvalidDataException($"its header asks for {8 + count * 8 + size} bytes and it has {bytes.Length}, so it is cut or damaged");
        for (long i = 0; i < count; i++)
            if (BitConverter.ToUInt32(bytes, (int)(12 + i * 8)) >= size) throw new InvalidDataException("a string starts past the end of its data");
        var overlay = new StringsLookupOverlay(new ReadOnlyMemorySlice<byte>(bytes), source, encoding);
        var strings = new Dictionary<uint, string>();
        foreach (var kv in overlay) strings[kv.Key] = kv.Value;
        return strings;
    }

    static void FindMissing(Result r, Dictionary<(string Kind, uint Id), string> usedBy)
    {
        if (r.Shipped.Count < 2 || r.Incomplete) return;
        foreach (var (_, kind) in Kinds)
        {
            var languages = r.Shipped.Where(l => !r.Unread.Contains((l, kind))).ToList();
            var tables = r.Tables.Where(t => t.Kind == kind).ToDictionary(t => t.Language, t => t.Strings);
            foreach (var id in tables.Values.SelectMany(t => t.Keys).Distinct().Order())
            {
                var lacking = languages.Where(l => !tables.TryGetValue(l, out var t) || !t.ContainsKey(id)).ToList();
                if (lacking.Count == 0 || (r.SomeTypes && !usedBy.ContainsKey((kind, id)))) continue;
                var shown = new[] { r.Language, "en" }.Concat(languages).First(l => tables.TryGetValue(l, out var t) && t.ContainsKey(id));
                r.MissingStrings.Add(new(kind, id, lacking, shown, tables[shown][id], usedBy.GetValueOrDefault((kind, id))));
            }
        }
    }

    // ---- the records ----

    /// <summary>Mutagen keeps the table a localized field is read from in an internal field of its string (0.55.0,
    /// pinned); a test fails if a later version renames it.</summary>
    static readonly System.Reflection.FieldInfo? SourceField =
        typeof(TranslatedString).GetField("StringsSource", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    static void ReadRecords(Result r, PluginInfo info, IReadOnlySet<string>? types, Dictionary<(string Kind, uint Id), string> usedBy)
    {
        var chosen = r.Tables.Where(t => t.Language == r.Language).ToList();
        var haveChosen = !r.Localized || r.Shipped.Contains(r.Language);
        var seen = new HashSet<FormKey>();
        var reported = new HashSet<string>(StringComparer.Ordinal);
        RecordWalk.Each(info, rec =>
        {
            if (!seen.Add(rec.FormKey) || rec.IsDeleted) return;
            var sig = TextCommand.SigOf(rec);
            if (types != null && !types.Contains(sig)) return;
            var editorId = TextCommand.EditorIdOf(rec);
            var uses = new List<Use>();
            TextCommand.EachString(rec, (field, ts) =>
            {
                var who = $"{sig}{(editorId is { Length: > 0 } ? " " + editorId : "")} [{rec.FormKey}] {field}";
                if (!r.Localized)
                {
                    var text = ts.String;
                    if (!string.IsNullOrEmpty(text)) uses.Add(new(field, null, null, text, new()));
                    if (r.Id != null && ts is TranslatedString { StringsKey: { } k } && k == r.Id) r.IdUsedBy.Add(who);
                    return;
                }
                if (ts is not TranslatedString tr) { r.NotChecked.Add($"{who}: its string ID can't be read"); return; }
                if (tr.StringsKey is not { } id || id == 0) return;   // no text
                if (SourceField?.GetValue(tr) is not StringsSource source) { r.NotChecked.Add($"{who}: which table it is read from can't be told"); return; }
                var kind = Kinds.First(k => k.Source == source).Ext;
                usedBy.TryAdd((kind, id), who);
                if (id == r.Id) r.IdUsedBy.Add($"{who} (read from .{kind})");
                if (!haveChosen) return;
                var text2 = chosen.FirstOrDefault(t => t.Kind == kind)?.Strings.GetValueOrDefault(id);
                var elsewhere = text2 != null ? new List<string>()
                    : r.Tables.Where(t => t.Kind == kind && t.Strings.ContainsKey(id)).Select(t => t.Language).ToList();
                uses.Add(new(field, id, kind, text2, elsewhere, text2 == null && (r.Incomplete || r.Unread.Contains((r.Language, kind)))));
            }, r.NotChecked.Add);
            if (uses.Count > 0) r.Records.Add(new(sig, rec.FormKey.ToString(), editorId, uses));
        }, (what, err) =>
        {
            while (err is System.Reflection.TargetInvocationException { InnerException: { } inner }) err = inner;
            if (reported.Add(what)) r.NotChecked.Add($"its {what} records could not be read ({Impact.Summary(err)})");
        });
        r.Records = r.Records.OrderBy(x => x.Type, StringComparer.Ordinal).ToList();
        r.RecordsRead = true;
    }

    // ---- the output ----

    static string Plural(int n, string one, string many) => n == 1 ? $"{n} {one}" : $"{n} {many}";
    static string Safe(string s) => SafeText.OneLine(s);
    static string Hex(uint id) => $"0x{id:X8}";

    /// <summary>The words after "RESULT: ".</summary>
    public static string Summary(Result r)
    {
        if (r.NotChecked.Count == 0) return Found(r);
        var found = r.Id != null ? r.Hits.Count > 0 : r.MissingStrings.Count > 0 || r.Unresolved > 0;
        return "NOT CHECKED: " + (r.NotChecked.Count == 1 ? Safe(r.NotChecked[0]) : $"{r.NotChecked.Count} things about {Safe(r.Plugin)}; see the \"not checked\" lines") +
               (found ? "; " + Found(r) : "");
    }

    static string Found(Result r)
    {
        var name = Safe(r.Plugin);
        if (r.Id is { } id)
        {
            if (!r.Localized)
                return r.IdUsedBy.Count > 0 ? $"{name} isn't localized; ID {Hex(id)} is used by {Plural(r.IdUsedBy.Count, "string", "strings")}"
                    : $"{name} isn't localized, so it has no string table to hold ID {Hex(id)}";
            return r.Hits.Count == 0 ? $"NOT FOUND: no table of {name} holds ID {Hex(id)}"
                : $"ID {Hex(id)} is in {string.Join(" and ", r.Hits.Select(h => "." + h.Kind).Distinct())} of {name}, {Plural(r.Hits.Select(h => h.Language).Distinct().Count(), "language", "languages")}";
        }
        if (!r.Localized)
            return $"{name} isn't localized: one language, its text is in the plugin" +
                   (r.RecordsRead ? $" ({Plural(r.Records.Sum(x => x.Strings.Count), "string", "strings")} in {Plural(r.Records.Count, "record", "records")})" : "");
        var head = $"{name}: {Plural(r.Shipped.Count, "language", "languages")}, {Plural(r.Tables.Count, "table", "tables")}";
        var parts = new List<string>();
        var undecoded = r.Undecoded.Count;
        if (r.MissingStrings.Count > 0) parts.Add($"{Plural(r.MissingStrings.Count, "string", "strings")} missing in some language");
        if (r.Unresolved > 0) parts.Add($"{Plural(r.Unresolved, "record string", "record strings")} missing in \"{r.Language}\"");
        var bad = undecoded > 0 ? $"; {Plural(undecoded, "string has", "strings have")} bytes that don't decode" : "";
        if (parts.Count > 0) return $"MISSING: {head}; {string.Join(", ", parts)}{bad}";
        return $"{head}; " + (r.Shipped.Count < 2 ? "one language, so there is nothing to compare it with" : r.SomeTypes ? "every language has the strings of the chosen record types" : "every language has the same string IDs") + bad;
    }

    /// <summary>The report. max cuts each list (0 = all).</summary>
    public static List<string> Lines(Result r, int max)
    {
        var l = new List<string>();
        void Cut<T>(IReadOnlyList<T> items, Action<T> print, string what)
        {
            var n = max <= 0 ? items.Count : Math.Min(max, items.Count);
            for (int i = 0; i < n; i++) print(items[i]);
            if (n < items.Count) l.Add($"  ... {items.Count - n} more {what} not shown (--max 0 shows all)");
        }
        if (r.Opened) l.Add($"{Safe(r.Plugin)}: {(r.Localized ? "localized" + (r.Id == null ? $", shown in \"{r.Language}\"" : "") : "not localized, so it has one language and its text is in the plugin")}");
        if (r.Localized && r.Id == null)
        {
            l.Add($"  tables ({string.Join(", ", Kinds.Select(k => "." + k.Ext))}; strings in each, - = no file):");
            foreach (var code in r.Shipped)
                l.Add($"    {code,-7}{string.Join("", Kinds.Select(k => (r.Unread.Contains((code, k.Ext)) ? "not read"
                    : r.Tables.FirstOrDefault(t => t.Language == code && t.Kind == k.Ext)?.Strings.Count.ToString() ?? "-").PadLeft(9)))}");
            foreach (var g in r.Tables.GroupBy(t => Source(t.From))) l.Add($"    {Plural(g.Count(), "table", "tables")} from {Safe(g.Key)}");
            foreach (var t in r.Tables.Where(t => t.Also.Count > 0))
                l.Add($"    {t.Language} .{t.Kind}: read from {Safe(t.From)}; also in {Safe(string.Join(", ", t.Also))}, not read");
            foreach (var f in r.Ignored) l.Add($"    ignored, its name gives no language: {Safe(f)}");
            if (r.NotShipped.Count > 0) l.Add($"  no table for the game's other languages: {string.Join(", ", r.NotShipped)}");
            var differ = r.CountDifferences();
            foreach (var (kind, counts) in differ)
                l.Add($"  .{kind} counts differ: {string.Join(", ", counts.Select(c => $"{c.Language} {c.Count}"))}");
            if (r.MissingStrings.Count > 0)
            {
                l.Add($"  missing strings ({r.MissingStrings.Count}):");
                Cut(r.MissingStrings, m => l.Add($"    {Hex(m.Id)} .{m.Kind} not in {string.Join(", ", m.Lacking)}; {m.ShownIn}: \"{Safe(m.Text)}\"" +
                                                 (m.UsedBy != null ? $" (used by {Safe(m.UsedBy)})" : "")), "missing strings");
            }
            var undecoded = r.Undecoded;
            if (undecoded.Count > 0)
            {
                l.Add($"  bytes that aren't text in the encoding sf-mod-check reads that language in, shown as \uFFFD ({undecoded.Count}; what the game shows isn't tested):");
                Cut(undecoded, u => l.Add($"    {Hex(u.Id)} .{u.Kind} {u.Language}: \"{Safe(u.Text)}\""), "of these strings");
            }
        }
        if (r.Id is { } id)
        {
            l.Add($"  string ID {Hex(id)} ({id}):");
            foreach (var h in r.Hits) l.Add($"    {h.Language,-7}.{h.Kind}: \"{Safe(h.Text)}\"" + (h.Text.Contains('\uFFFD') ? " (has bytes that don't decode)" : ""));
            if (r.Localized)
            {
                var without = r.Shipped.Where(c => !r.Incomplete && r.Hits.All(h => h.Language != c) && !r.Unread.Any(u => u.Language == c)).ToList();
                if (without.Count > 0) l.Add($"    not in: {string.Join(", ", without)}");
            }
            if (r.RecordsRead)
            {
                if (r.IdUsedBy.Count == 0) l.Add($"  no record read in {Safe(r.Plugin)} uses it");
                else { l.Add($"  used by ({r.IdUsedBy.Count}):"); Cut(r.IdUsedBy, u => l.Add($"    {Safe(u)}"), "users"); }
            }
            else l.Add("  records were not read, so this doesn't say which record uses it");
        }
        else if (r.RecordsRead && (!r.Localized || r.Shipped.Contains(r.Language)))
        {
            l.Add($"  records with text: {r.Records.Count}");
            Cut(r.Records, x =>
            {
                l.Add($"  {x.Type}{(x.EditorId is { Length: > 0 } e ? " " + Safe(e) : "")} [{Safe(x.FormKey)}]");
                foreach (var u in x.Strings)
                    l.Add($"    {Safe(u.Field)}" + (u.Id is { } k ? $" {Hex(k)}" : "") +
                          (u.Table != null ? $" .{u.Table}" : "") + ": " +
                          (u.Text != null ? $"\"{Safe(u.Text)}\""
                              : u.NotRead ? "not read"
                              : $"MISSING in \"{r.Language}\"" + (u.Elsewhere.Count > 0 ? $" (in {string.Join(", ", u.Elsewhere)})" : " and in every other language read")));
            }, "records");
        }
        foreach (var n in r.NotChecked) l.Add($"  not checked: {Safe(n)}");
        return l;
    }

    /// <summary>A table's place without its own name: the archive, or the folder.</summary>
    static string Source(string from) => from.IndexOf(": strings\\", StringComparison.Ordinal) is var i and > 0 ? from[..i] : Path.GetDirectoryName(from) ?? from;

    /// <summary>Everything, never cut.</summary>
    public static JsonObject Json(Result r)
    {
        static JsonArray Words(IEnumerable<string> items) => new(items.Select(x => (JsonNode)x).ToArray());
        var o = new JsonObject
        {
            ["plugin"] = r.Plugin,
            ["localized"] = r.Opened ? r.Localized : null,
            ["language"] = r.Localized && r.Id == null ? r.Language : null,
            ["result"] = Summary(r),
            ["languages"] = Words(r.Shipped),
            ["gameLanguagesWithoutTables"] = Words(r.NotShipped),
            ["tables"] = new JsonArray(r.Tables.Select(t => (JsonNode)new JsonObject
            {
                ["language"] = t.Language, ["table"] = t.Kind, ["strings"] = t.Strings.Count, ["from"] = t.From, ["alsoIn"] = Words(t.Also),
            }).ToArray()),
            ["countsDiffer"] = new JsonArray(r.CountDifferences().Select(d => (JsonNode)new JsonObject
            {
                ["table"] = d.Kind,
                ["counts"] = new JsonObject(d.Counts.Select(c => KeyValuePair.Create(c.Language, (JsonNode?)c.Count))),
            }).ToArray()),
            ["missing"] = new JsonArray(r.MissingStrings.Select(m => (JsonNode)new JsonObject
            {
                ["table"] = m.Kind, ["id"] = m.Id, ["notIn"] = Words(m.Lacking), ["shownIn"] = m.ShownIn, ["text"] = m.Text, ["usedBy"] = m.UsedBy,
            }).ToArray()),
            ["undecoded"] = new JsonArray(r.Undecoded.Select(u => (JsonNode)new JsonObject
            {
                ["language"] = u.Language, ["table"] = u.Kind, ["id"] = u.Id, ["text"] = u.Text,
            }).ToArray()),
            ["recordsRead"] = r.RecordsRead,
        };
        if (r.Id is { } id)
        {
            o["id"] = id;
            o["foundIn"] = new JsonArray(r.Hits.Select(h => (JsonNode)new JsonObject { ["language"] = h.Language, ["table"] = h.Kind, ["text"] = h.Text }).ToArray());
            o["usedBy"] = Words(r.IdUsedBy);
        }
        else
            o["records"] = new JsonArray(r.Records.Select(x => (JsonNode)new JsonObject
            {
                ["type"] = x.Type, ["formKey"] = x.FormKey, ["editorId"] = x.EditorId,
                ["strings"] = new JsonArray(x.Strings.Select(u => (JsonNode)new JsonObject
                {
                    ["field"] = u.Field, ["id"] = u.Id, ["table"] = u.Table, ["text"] = u.Text, ["onlyIn"] = Words(u.Elsewhere), ["notRead"] = u.NotRead,
                }).ToArray()),
            }).ToArray());
        o["ignored"] = Words(r.Ignored);
        o["notChecked"] = Words(r.NotChecked);
        return o;
    }
}
