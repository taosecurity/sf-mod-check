// `edit --import-text <table>` (0.37.0): puts the filled rows of a table that `text --export` wrote into the plugin.
// A row is taken only when its record and field are in the plugin, their text is still the row's original, and it is certain that the field holds that text.
// The new texts are stored as Windows-1252, as the Creation Kit stores them. A letter that it doesn't have makes all of them UTF-8, with a WARNING.
// Problem is the second reader: it makes the table again from the new file.
// Design: NOTES.md, "0.37.0", "Step 18".
using System.Globalization;
using System.Text;
using BuildKit;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

sealed class TextImport
{
    public const string Option = "--import-text";

    /// <summary>The rows without a translation, and those whose translation is the original.</summary>
    int empty, same;
    readonly string file;
    Dictionary<(FormKey, string, int), byte[]> due = [];   // every text of the changed records as it must be stored in the new file

    TextImport(string table) => file = SafeText.OneLine(Path.GetFileName(table));

    public List<EditChange> Changes { get; } = [];
    public List<TextTarget> Targets { get; } = [];
    /// <summary>The records of the targets.</summary>
    public List<RawRecord> Records { get; } = [];
    /// <summary>Set when the texts are stored as UTF-8.</summary>
    public string? Warning { get; private set; }

    /// <summary>Line breaks as a table has them after a spreadsheet or an editor saved it.</summary>
    internal static string Lines(string text) => text.ReplaceLineEndings("\n");

    internal static string Quoted(string text) => $"\"{SafeText.OneLine(text.Length > 60 ? text[..60] + "..." : text)}\"";

    /// <summary>Finds the texts that change. Throws EditRefusedException when a row can't be used or none changes a text.</summary>
    /// <param name="folders">where the masters are, the Data folder last</param>
    public static TextImport Plan(string table, byte[] input, List<RawRecord> records, IdMap ids, List<string> masters, string inputPath, Func<string, string?> masterPath, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var self = SafeText.OneLine(ids.Self);
        var plan = new TextImport(table);
        var rows = TextTable.Read(table);
        plan.empty = rows.Count(r => string.IsNullOrWhiteSpace(r.Translation));
        var changed = rows.Where(r => !string.IsNullOrWhiteSpace(r.Translation) && Lines(r.Translation) != Lines(r.Original)).ToList();
        plan.same = rows.Count - plan.empty - changed.Count;
        var (filled, wrong) = Filled(changed);

        MasterList.RefuseUnreadable(self, masters, masterPath, "the texts in it can't be read");
        var wanted = filled.Select(f => f.Key).ToHashSet();
        Dictionary<(FormKey, string, int), TextPlace> places;
        using (var game = DataFolder.MastersFor(folders[^1], folders.Take(folders.Count - 1)))
            places = wanted.Count == 0 ? [] : TextPlaces.Find(inputPath, input, game, masterStyle, (_, key) => wanted.Contains(key)).Sure.ToDictionary(p => p.Id);
        var byKey = records.Where(r => (r.Flags & Flags.Deleted) == 0).ToLookup(r => PluginEdit.KeyFor(ids, r.FormId));
        var changes = new List<(TextPlace Place, string Text)>();
        foreach (var (row, key, number) in filled)
        {
            var name = $"{SafeText.OneLine(key.ToString())} {SafeText.OneLine(row.Field)} {number}";
            if (places.TryGetValue((key, row.Field, number), out var place))
            {
                if (Lines(place.Text) != Lines(row.Original)) wrong.Add((row.Line, $"the text of {name} is {Quoted(place.Text)} in the plugin, not {Quoted(row.Original)}"));
                else changes.Add((place, WithBreaksOf(place.Text, row.Translation)));
            }
            else if (byKey[key].FirstOrDefault() is not { Sig: not null } rec) wrong.Add((row.Line, $"{self} holds no record {SafeText.OneLine(key.ToString())}"));
            else if (Subrecords.Parse(PluginEdit.Body(input, rec), out _).Count(f => f.Type == row.Field) < number) wrong.Add((row.Line, $"{self} holds no text {name}"));
            else wrong.Add((row.Line, $"it isn't sure that {name} is a text"));
        }
        RefuseWrong(wrong, plan.file);
        if (changes.Count == 0)
            throw new EditRefusedException($"No row of {plan.file} changes a text: {plan.empty} without a translation, {plan.same} with one that is the original.", "Fill in the Translation column of the texts to change.");
        plan.Make(changes, places);
        return plan;
    }

    /// <summary>The rows that have a translation, each with the text it is for, and what is wrong with any other.</summary>
    internal static (List<(TextTable.Row Row, FormKey Key, int Number)> Filled, List<(int Line, string Why)> Wrong) Filled(IEnumerable<TextTable.Row> rows)
    {
        var (filled, wrong) = (new List<(TextTable.Row Row, FormKey Key, int Number)>(), new List<(int Line, string Why)>());
        foreach (var row in rows)
            if (!FormKey.TryFactory(row.Record, out var key)) wrong.Add((row.Line, $"{Quoted(row.Record)} isn't a FormKey"));
            else if (!int.TryParse(row.Number, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == 0) wrong.Add((row.Line, $"{Quoted(row.Number)} isn't a field number"));
            else if (row.Translation.Contains('\0')) wrong.Add((row.Line, "its translation holds a zero character, which would end the text there"));
            else filled.Add((row, key, number));
        foreach (var twice in filled.GroupBy(f => (f.Key, f.Row.Field, f.Number)).Where(g => g.Count() > 1))
            wrong.Add((twice.Skip(1).First().Row.Line, $"line {twice.First().Row.Line} has a translation for the same text ({twice.Key.Key} {SafeText.OneLine(twice.Key.Field)} {twice.Key.Number})"));
        return (filled, wrong);
    }

    /// <summary>Refuses a table with a row that can't be used.</summary>
    internal static void RefuseWrong(List<(int Line, string Why)> wrong, string file)
    {
        if (wrong.Count == 0) return;
        wrong = [.. wrong.OrderBy(w => w.Line)];
        foreach (var w in wrong) Log.Write($"import-text: line {w.Line}: {w.Why}");
        throw new EditRefusedException($"{wrong.Count} row{(wrong.Count == 1 ? "" : "s")} of {file} can't be used: {string.Join("; ", wrong.Take(5).Select(w => $"line {w.Line}: {w.Why}"))}{(wrong.Count > 5 ? $"; and {wrong.Count - 5} more (--log lists them)" : "")}.",
            "Correct those rows or empty their translation. When the plugin has changed since, write a new table with `sf-mod-check text <plugin> --export <file>`.");
    }

    /// <summary>The translation with the kind of line break the original has.</summary>
    internal static string WithBreaksOf(string original, string translation) =>
        translation.ReplaceLineEndings(original.IndexOf('\n') is > 0 and var at && original[at - 1] == '\r' ? "\r\n" : "\n");

    static readonly Encoding Windows = CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    internal static bool Fits(string text)
    {
        try { Windows.GetByteCount(text); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    /// <summary>A text as a plugin stores it: in Windows-1252, as the Creation Kit does, or in UTF-8 when it has a letter that isn't in there.</summary>
    public static byte[] Stored(string text, out bool windows) => [.. ((windows = Fits(text)) ? Windows : Encoding.UTF8).GetBytes(text), 0];

    /// <summary>The warning about that.</summary>
    /// <param name="count">how many texts have such a letter</param>
    public static string AsUtf8(int count) =>
        $"the new texts are stored as UTF-8, because {count} of them ha{(count == 1 ? "s" : "ve")} letters that Windows-1252, which the Creation Kit uses, doesn't have. " + LookFirst;

    /// <summary>The warning when only the texts with such a letter are stored so (--set-text).</summary>
    public static string SomeAsUtf8(int count) => Some(count, "texts") + LookFirst;

    /// <summary>The same for the paths of files, which no player reads.</summary>
    public static string PathsAsUtf8(int count) => Some(count, "file paths") + "Whether the game finds such a file isn't known: try it in the game first.";

    static string Some(int count, string what) =>
        $"{count} of the new {what} {(count == 1 ? "is" : "are")} stored as UTF-8, because {(count == 1 ? "it has" : "they have")} letters that Windows-1252, which the Creation Kit uses, doesn't have. ";

    const string LookFirst = "Whether the game shows them right in a plugin without string files isn't known: look at one in the game first.";

    void Make(List<(TextPlace Place, string Text)> changes, Dictionary<(FormKey, string, int), TextPlace> places)
    {
        var windows = changes.All(c => Fits(c.Text));
        if (!windows) Warning = AsUtf8(changes.Count(c => !Fits(c.Text)));
        due = places.ToDictionary(p => p.Key, p => p.Value.Data);
        Changes.Add(new(Option[2..], null, $"{changes.Count} text{(changes.Count == 1 ? "" : "s")} from {file}; {empty} row{(empty == 1 ? "" : "s")} without a translation, {same} with one that is the original"));
        foreach (var (place, text) in changes)
        {
            byte[] bytes = [.. (windows ? Windows : Encoding.UTF8).GetBytes(text), 0];
            due[place.Id] = bytes;
            Targets.Add(new(place.Rec.FormId, place.Rec.Sig, place.Field, place.Number - 1, bytes) { Members = place.Members });
            Records.Add(place.Rec);
            Changes.Add(new(Option[2..], place.Key.ToString(), $"{place.Shown} {place.Field} {place.Number}: \"{SafeText.OneLine(place.Text)}\" -> \"{SafeText.OneLine(text)}\"")
                { Translated = (place.Rec.Sig, place.EditorId, place.Field, place.Number, place.Text, text) });
        }
        Log.Write($"edit: import-text: {changes.Count} texts in {Records.Select(r => r.Offset).Distinct().Count()} records, as {(windows ? "Windows-1252" : "UTF-8")}; {empty} rows without a translation, {same} with the original");
    }

    /// <summary>What is wrong with the new file's texts, or null: a table made from it must have the new texts, and the old ones everywhere else.</summary>
    /// <param name="path">the new file, under the input's name</param>
    /// <param name="game">the masters</param>
    public string? Problem(string path, MasterSet game, Func<string, Style?> masterStyle)
    {
        var keys = due.Keys.Select(k => k.Item1).ToHashSet();
        var now = TextPlaces.Find(path, File.ReadAllBytes(path), game, masterStyle, (_, key) => keys.Contains(key)).Sure.ToDictionary(p => p.Id);
        foreach (var (id, bytes) in due)
        {
            var name = $"{SafeText.OneLine(id.Item1.ToString())} {id.Item2} {id.Item3}";
            if (!now.TryGetValue(id, out var its)) return $"the text of {name} isn't found in the new file";
            // the bytes, because some are a text in Windows-1252 and another one in UTF-8 (an accented capital before three dots)
            if (!its.Data.AsSpan().SequenceEqual(bytes)) return $"the text of {name} reads {Quoted(its.Text)} in the new file, not {Quoted(TextPlaces.Decode(bytes))}";
        }
        Log.Write($"edit: import-text: second reader: {due.Count} texts of {keys.Count} records are as they should be");
        return null;
    }
}
