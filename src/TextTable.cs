// The table of texts for translation (0.37.0): `text --export` writes it, and `edit --import-text` or, for a localized plugin, `localize --import-text` reads it back.
// TextPlaces says where each text a player can see is stored: the record, the field and which of those fields it is. TextTable is the file.
// Design: NOTES.md, "0.37.0", "Step 18".
using System.Globalization;
using System.Text;
using BuildKit;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One text of a plugin and the field that holds it.</summary>
/// <param name="Number">which field of this type in the record, from 1</param>
/// <param name="Data">the field as stored</param>
/// <param name="Members">what Mutagen calls the parts of the record that hold this text (Name, Responses)</param>
sealed record TextPlace(RawRecord Rec, FormKey Key, string? EditorId, string Field, int Number, byte[] Data, IReadOnlyCollection<string> Members)
{
    public string Text { get; } = TextPlaces.Decode(Data);
    public (FormKey Key, string Field, int Number) Id => (Key, Field, Number);
    public string Shown => CopyRecords.Shown(Rec.Sig, EditorId, Key);
}

/// <summary>A field of a record that holds a text (0.41.0).</summary>
/// <param name="At">where it is among the record's fields</param>
/// <param name="Number">which field of this type in the record, from 1</param>
/// <param name="Table">which string file has its text in a localized plugin</param>
sealed record TextField(int At, string Type, int Number, StringsSource Table);

/// <summary>One text field of a plugin, as stored.</summary>
sealed record HeldText(RawRecord Rec, FormKey Key, string? EditorId, TextField Field, byte[] Data)
{
    public string Shown => CopyRecords.Shown(Rec.Sig, EditorId, Key);

    /// <summary>In a localized plugin: which text it is. Each kind of string file has numbers of its own.</summary>
    public (StringsSource Table, uint Number) Id => (Field.Table, StringNumber);

    /// <summary>In a localized plugin: the number of its text.</summary>
    public uint StringNumber => Data.Length == 4 ? LinkPlaces.U32(Data, 0)
        : throw new EditRefusedException($"The {Field.Type} of {Shown} has {Data.Length} bytes, and a localized plugin has a 4-byte number there.", "Make its string files again in the Creation Kit.");
}

static class TextPlaces
{
    /// <summary>The fields that hold a text the game translates, and the record types where they do ("" = every type). Each was found by the string ID of an
    /// official plugin's text, or by the text itself in a mod. Others can hold the same words (a quest alias's name, a note): those aren't texts.</summary>
    static readonly Dictionary<string, string> Fields = new(StringComparer.Ordinal)
    {
        ["FULL"] = "", ["DESC"] = "", ["ATTX"] = "",
        ["ANAM"] = "AVIF", ["BPTN"] = "BPTD", ["BTXT"] = "TMLM", ["CNAM"] = "BOOK DOOR QUST", ["DATA"] = "GMST", ["DNAM"] = "ALCH GPOF MGEF", ["ENAM"] = "BOOK",
        ["EPF2"] = "PERK", ["EPFD"] = "PERK", ["FDSL"] = "RACE", ["FMRN"] = "RACE", ["FNAM"] = "BOOK FACT", ["HULL"] = "GBFM", ["INAM"] = "TMLM", ["ISTX"] = "TMLM",
        ["ITXT"] = "MESG TMLM", ["LNAM"] = "NPC_", ["MNAM"] = "FACT", ["NAM1"] = "INFO", ["NNAM"] = "GPOF GPOG IRES MESG MISC QUST", ["ONAM"] = "AMMO DOOR LVLI LVLN",
        ["QMDP"] = "QUST", ["QMDS"] = "QUST", ["QMDT"] = "QUST", ["QMSU"] = "QUST", ["RESN"] = "GPOF", ["RNAM"] = "INFO", ["SHRT"] = "NPC_", ["SNAM"] = "RACE",
        ["UNAM"] = "REFR TMLM", ["VOVS"] = "GPOF", ["WABB"] = "WEAP", ["WNAM"] = "INNR",
    };

    internal static bool HoldsText(string sig, string field) => Fields.TryGetValue(field, out var types) && (types == "" || types.Split(' ').Contains(sig));
    /// <summary>Whether the field holds a text in every record type, and never a number.</summary>
    internal static bool AlwaysText(string field) => Fields.GetValueOrDefault(field) == "";

    /// <summary>The text fields of a record, empty ones too, and the string file that has the text of each in a localized plugin (0.41.0). In 15 official localized plugins,
    /// Starfield.esm with them, each field of the list above always holds a text or its number, but for three that hold one only sometimes.</summary>
    public static List<TextField> FieldsIn(string sig, List<(string Type, byte[] Data)> fields)
    {
        var found = new List<TextField>();
        var count = new Dictionary<string, int>(StringComparer.Ordinal);
        byte effect = 0;
        bool words = false;
        for (int at = 0; at < fields.Count; at++)
        {
            var (type, data) = fields[at];
            int number = count[type] = count.GetValueOrDefault(type) + 1;
            if (type == "EPFT" && data.Length > 0) effect = data[0];
            if (type == "EDID" && data.Length > 0) words = data[0] is (byte)'s' or (byte)'S';
            if (HoldsText(sig, type) && (sig, type) switch
            {
                ("GMST", "DATA") => words,   // the first letter of a game setting's name says what it holds
                ("PERK", "EPFD") => effect == 7,   // the kind of value in the EPFT before it
                ("DOOR", "CNAM") => count.ContainsKey("FNAM"),   // before the flags it is the folder of its animations
                _ => true,
            })
                found.Add(new(at, type, number, type == "NAM1" ? StringsSource.IL : type == "DESC" && sig != "LSCR" || (sig, type) == ("QUST", "CNAM") ? StringsSource.DL : StringsSource.Normal));
        }
        return found;
    }

    /// <summary>Every text field of a plugin, in its own order, those of deleted records too.</summary>
    public static IEnumerable<HeldText> Held(byte[] file, IdMap ids)
    {
        foreach (var r in PluginEdit.Layout(file).Records)
        {
            var fields = Subrecords.Parse(PluginEdit.Body(file, r), out var why);
            if (why != null) throw new EditRefusedException($"{r.Sig} {r.FormId:X8}'s fields don't add up ({why}).", "Run `sf-mod-check check` on the plugin; the record is damaged.");
            foreach (var f in FieldsIn(r.Sig, fields)) yield return new(r, PluginEdit.KeyFor(ids, r.FormId), EditorId(fields), f, fields[f.At].Data);
        }
    }

    static string? EditorId(List<(string Type, byte[] Data)> fields) => fields.Find(f => f.Type == "EDID").Data is { Length: > 1 } e ? Encoding.UTF8.GetString(e).TrimEnd('\0') : null;


    // Which encoding a stored text has, in a plugin's own field and in the string files of every language:
    //   UTF-8          when its bytes are valid UTF-8 (the game's files of every language but English; some tools write it elsewhere too);
    //   Windows-1252   when they aren't, and Windows-1252 has a letter for each byte (the Creation Kit's plugins, the game's English files, and some mods' other files).
    // Any other bytes aren't Readable, and localize refuses to write such a text in another encoding: nobody can say what it is.
    // Some bytes are a text in both, and are read as UTF-8: DF A0 is a sharp s before a no-break space, or one letter of an African script. So localize reads a text only
    // to write it in another encoding (StringFiles.Moved). Any other goes on byte for byte, and the proof compares bytes, never what they are read as.

    /// <summary>A stored text, by the rule above.</summary>
    public static string Decode(byte[] data)
    {
        var text = data.AsSpan().TrimEnd((byte)0);
        return (System.Text.Unicode.Utf8.IsValid(text) ? Encoding.UTF8 : ForbiddenText.Cp1252).GetString(text);
    }

    /// <summary>Whether a stored text is read as UTF-8 and Windows-1252 would give another one.</summary>
    public static bool IsUtf8(byte[] data) => !Ascii.IsValid(data) && System.Text.Unicode.Utf8.IsValid(data);

    /// <summary>Whether a stored text is UTF-8 or Windows-1252.</summary>
    public static bool Readable(byte[] data) => System.Text.Unicode.Utf8.IsValid(data) || !data.Any(b => b is 0x81 or 0x8D or 0x8F or 0x90 or 0x9D);

    /// <summary>Finds the texts of the wanted records that Mutagen lists, each with its field, in the plugin's own order. A text whose field isn't sure is
    /// in Unsure, as words for the report: another number of the record's text fields hold it than Mutagen lists, or Mutagen can't read it.</summary>
    /// <param name="file">the plugin's bytes</param>
    /// <param name="plugin">the same plugin, opened</param>
    public static (List<TextPlace> Sure, List<string> Unsure) Find(byte[] file, IdMap ids, PluginInfo plugin, Func<RawRecord, FormKey, bool> wanted)
    {
        var (sure, unsure) = (new List<(int At, TextPlace Place)>(), new List<string>());
        var records = new Dictionary<FormKey, RawRecord>();
        foreach (var r in PluginEdit.Layout(file).Records.Where(r => (r.Flags & Flags.Deleted) == 0))
            if (PluginEdit.KeyFor(ids, r.FormId) is var key && wanted(r, key)) records[key] = r;
        var read = new HashSet<FormKey>();
        List<(string Type, byte[] Data)> FieldsOf(RawRecord r) => Subrecords.Parse(PluginEdit.Body(file, r), out _);
        RecordWalk.Each(plugin, rec =>
        {
            if (!records.TryGetValue(rec.FormKey, out var r) || !read.Add(rec.FormKey)) return;
            int seen = 0, nonEmpty = 0;
            var texts = TextCommand.Strings(rec, ref seen, ref nonEmpty, unsure.Add);
            if (texts.Count == 0) return;
            var fields = FieldsOf(r);
            var edid = EditorId(fields);
            var count = new Dictionary<string, int>(StringComparer.Ordinal);
            // Mutagen reads every text of a plugin as Windows-1252, so the fields are read that way to compare them
            var held = fields.Select((f, at) => (f.Type, f.Data, At: at, Number: count[f.Type] = count.GetValueOrDefault(f.Type) + 1)).Where(f => HoldsText(r.Sig, f.Type))
                .ToLookup(f => ForbiddenText.Cp1252.GetString(f.Data).TrimEnd('\0'), StringComparer.Ordinal);
            foreach (var same in texts.GroupBy(t => t.Text, StringComparer.Ordinal))
            {
                var its = held[same.Key].ToList();
                if (its.Count != same.Count()) { unsure.AddRange(same.Select(t => $"{CopyRecords.Shown(r.Sig, edid, rec.FormKey)} {t.Field}: it isn't sure which field holds this text")); continue; }
                var members = same.Select(t => TextCommand.TopField(t.Field)).ToHashSet(StringComparer.Ordinal);
                sure.AddRange(its.Select(f => (f.At, new TextPlace(r, rec.FormKey, edid, f.Type, f.Number, f.Data, members))));
            }
        }, (what, e) => Log.Write($"text table: {what} records can't be read: {e.Message}"));
        foreach (var (key, r) in records.Where(r => !read.Contains(r.Key)))
            if (FieldsOf(r) is var fields && fields.Count(f => f.Data.Length > 1 && HoldsText(r.Sig, f.Type)) is > 0 and var n)
                unsure.Add($"{CopyRecords.Shown(r.Sig, EditorId(fields), key)}: Mutagen can't read this record, which has {n} text field{(n == 1 ? "" : "s")}");
        // 0.38.0: a component Mutagen doesn't know is left out of the read, so the walk above didn't list its texts
        var stored = records.Where(r => read.Contains(r.Key)).ToDictionary(r => (r.Value.Sig, r.Value.FormId), r => r.Key);
        foreach (var u in ReadRepair.UnknownIn(plugin.Mod)?.Unknown ?? [])
            if (stored.TryGetValue((u.Sig, u.FormId), out var key) && Subrecords.Parse(u.Data, out _).Count(f => f.Data.Length > 1 && HoldsText(u.Sig, f.Type)) is > 0 and var n)
                unsure.Add($"{CopyRecords.Shown(u.Sig, u.EditorId, key)}: the component {SafeText.OneLine(u.Name)}, which Mutagen doesn't know, has {n} text field{(n == 1 ? "" : "s")}");
        return ([.. sure.OrderBy(p => p.Place.Rec.Offset).ThenBy(p => p.At).Select(p => p.Place)], unsure);
    }

    /// <summary>The same for a plugin on disk, with its masters opened by game.</summary>
    public static (List<TextPlace> Sure, List<string> Unsure) Find(string path, byte[] file, MasterSet game, Func<string, Style?> masterStyle, Func<RawRecord, FormKey, bool> wanted)
    {
        var (style, masters, _, _) = PluginEdit.Layout(file);
        foreach (var m in masters) game.Open(m);   // Mutagen reads a plugin only with all of its masters open
        using var mod = ReadRepair.OpenPastUnknown(path, game.ReadParams());   // 0.38.0: the export reads past the same components
        var name = Path.GetFileName(path);
        return Find(file, new IdMap(name, style, masters.Select(m => (m, masterStyle(m) ?? Style.Full))), new PluginInfo(0, name, false, masters, mod) { Path = path }, wanted);
    }
}

/// <summary>The file: one row for each text, tab-separated, UTF-8 with a BOM, quoted as in a CSV file, so a text with a tab, a quote or a line break stays in its cell.
/// The table of a localized plugin has one more column, the language of the original (0.41.0).</summary>
static class TextTable
{
    const string Key = "FormKey", Field = "Field", Number = "Number", Original = "Original", Translation = "Translation", Language = "Language";
    static readonly string[] Columns = [Key, "Type", "EditorID", Field, Number, Original, Translation];
    static readonly string[] Needed = [Key, Field, Number, Original, Translation];

    /// <summary>One row as read.</summary>
    /// <param name="Line">the line of the file it starts on, from 1</param>
    /// <param name="Language">the language of the original, in a table from a localized plugin; empty in any other</param>
    public sealed record Row(int Line, string Record, string Field, string Number, string Original, string Translation, string Language);

    /// <summary>Writes a new file. An existing one is never replaced: it can hold a translation.</summary>
    /// <param name="language">of a localized plugin: the language of the texts, which gets a column of its own</param>
    public static void Write(string path, IEnumerable<TextPlace> texts, string? language = null)
    {
        var rows = texts.Select(t => new[] { t.Key.ToString(), t.Rec.Sig, t.EditorId ?? "", t.Field, t.Number.ToString(CultureInfo.InvariantCulture), t.Text, "" }).Prepend(Columns);
        if (language != null) rows = rows.Select((r, i) => (string[])[.. r, i == 0 ? Language : language]);
        Write(path, rows);
    }

    /// <summary>The same for any table (find's --export): its column names, then its rows.</summary>
    public static void Write(string path, IEnumerable<string[]> rows)
    {
        var bytes = Encoding.UTF8.GetBytes("\uFEFF" + string.Concat(rows.Select(r => string.Join('\t', r.Select(Quote)) + "\r\n")));
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        file.Write(bytes);
    }

    static string Quote(string text) =>
        text.IndexOfAny(['\t', '"', '\r', '\n']) >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;

    /// <summary>Reads a table back, also as a spreadsheet saves it: with tabs, commas or semicolons, in UTF-8 or UTF-16. Throws EditRefusedException.</summary>
    public static List<Row> Read(string path)
    {
        var (names, separator, text) = Open(path, Needed, "a table of texts", "Write one with `sf-mod-check text <plugin> --export <file>`, and fill in its last column.");
        var at = Needed.Append(Language).Select(n => names.IndexOf(n)).ToArray();
        return Parse(text, separator, SafeText.OneLine(path)).Skip(1).Where(r => r.Cells.Any(c => c.Length > 0)).Select(r =>
        {
            string At(int i) => at[i] >= 0 && at[i] < r.Cells.Count ? r.Cells[at[i]] : "";
            return new Row(r.Line, At(0).Trim(), At(1).Trim(), At(2).Trim(), At(3), At(4), At(5).Trim());
        }).ToList();
    }

    /// <param name="Number">the line of the file it starts on, from 1</param>
    public sealed record Line(int Number, List<string> Cells);

    /// <summary>Reads another table (edit's --import-table): its column names, and its rows that aren't empty. `find` writes one with tabs and puts no quote marks around a cell,
    /// so a text that begins with one is no broken cell there: each line of such a table has all of its columns.</summary>
    /// <param name="needed">the columns that it must have</param>
    /// <param name="what">what it is, for the refusal of another file</param>
    public static (List<string> Names, List<Line> Rows) Lines(string path, string[] needed, string what, string make)
    {
        var (names, separator, text) = Open(path, needed, what, make);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var rows = separator == '\t' && lines.All(l => l == "" || l.Count(c => c == '\t') == names.Count - 1)
            ? lines.Select((l, i) => new Line(i + 1, l.Split('\t').Select(c => Quoted.IsMatch(c) ? c[1..^1].Replace("\"\"", "\"") : c).ToList()))
            : Parse(text, separator, SafeText.OneLine(path)).Select(r => new Line(r.Line, r.Cells));
        return (names, rows.Skip(1).Where(r => r.Cells.Any(c => c.Length > 0)).ToList());
    }

    static readonly System.Text.RegularExpressions.Regex Quoted = new("^\"(?:[^\"]|\"\")*\"\\z");

    /// <summary>A table's column names, what stands between its cells, and its text. Throws EditRefusedException.</summary>
    static (List<string> Names, char Separator, string Text) Open(string path, string[] needed, string what, string make)
    {
        var shown = SafeText.OneLine(path);
        byte[] bytes;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            bytes = new byte[file.Length];
            file.ReadExactly(bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new EditRefusedException($"The table {shown} can't be read ({SafeText.OneLine(e.Message)}).", "Check the path, and close the program that has the file open.");
        }
        string text;
        try
        {
            text = bytes is [0xFF, 0xFE, ..] ? new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2)
                : new UTF8Encoding(false, true).GetString(bytes is [0xEF, 0xBB, 0xBF, ..] ? bytes[3..] : bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new EditRefusedException($"The table {shown} isn't UTF-8 or Unicode text, so its letters can't be told for sure.", "Save it again as UTF-8 (in Excel: \"CSV UTF-8\" or \"Unicode Text\").");
        }
        var head = text.Split(['\r', '\n'], 2)[0];
        var names = new List<string>();
        var separator = new[] { '\t', ',', ';' }.FirstOrDefault(c => needed.All((names = head.Split(c).Select(n => n.Trim().Trim('"')).ToList()).Contains));
        if (separator == default)
            throw new EditRefusedException($"{shown} isn't {what}: its first line has to name the column{(needed.Length == 1 ? "" : "s")} {string.Join(", ", needed)}.", make);
        return (names, separator, text);
    }

    static IEnumerable<(int Line, List<string> Cells)> Parse(string text, char separator, string shown)
    {
        int i = 0, line = 1;
        while (i < text.Length)
        {
            var (start, cells) = (line, new List<string>());
            for (; ; i++)   // steps over the separator
            {
                if (i < text.Length && text[i] == '"')
                {
                    var (open, cell) = (line, new StringBuilder());
                    for (i++; ; i++)
                    {
                        if (i >= text.Length) throw Broken(open, "a quote mark opens a cell there and none closes it");
                        if (text[i] == '"' && (++i >= text.Length || text[i] != '"')) break;   // two quote marks are one
                        if (text[i] == '\n' || text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')) line++;
                        cell.Append(text[i]);
                    }
                    if (i < text.Length && text[i] != separator && text[i] is not ('\r' or '\n')) throw Broken(line, "there is text after the quote mark that closes a cell");
                    cells.Add(cell.ToString());
                }
                else
                {
                    var from = i;
                    while (i < text.Length && text[i] != separator && text[i] is not ('\r' or '\n')) i++;
                    cells.Add(text[from..i]);
                }
                if (i >= text.Length || text[i] != separator) break;
            }
            if (i < text.Length) i += text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
            line++;
            yield return (start, cells);
        }

        EditRefusedException Broken(int at, string why) => new($"Line {at} of {shown} can't be read: {why}.", "A cell with a tab, a quote mark or a line break needs quote marks around it, and each quote mark in it is written twice. A spreadsheet does that.");
    }
}
