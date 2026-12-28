// The string files of a localized plugin (0.41.0): Strings\<plugin>_<language>.strings, .dlstrings and .ilstrings, which hold its texts.
// The plugin has a number where another plugin has the text. `localize` writes them, and `text --export` reads them in any language.
// The format was read from the files of the game's own plugins: a count, the size of the texts, a number and a place for each text, by number, and
// the texts, each ending in a zero byte. In .dlstrings and .ilstrings each text's length, the zero byte counted, stands before it. A text that comes
// more than once is stored once. All three files are there, also when one has no text.
// The English files are Windows-1252, as a plugin's own texts are; those of the other languages are UTF-8. A mod's files aren't always so: TextPlaces has the rule for
// reading them.
using System.Text;
using Mutagen.Bethesda.Strings;

namespace SfModCheck;

static class StringFiles
{
    public const string Folder = "Strings", English = "en";

    /// <summary>The languages the game has, by the word in the names of its own string files.</summary>
    public static readonly string[] Languages = [English, "de", "es", "fr", "it", "ja", "pl", "ptbr", "zhhans"];
    public static readonly StringsSource[] Tables = [StringsSource.Normal, StringsSource.DL, StringsSource.IL];

    public static Language Of(string code) => StringsUtility.TryGetIsoLanguage(code, out var language) ? language : throw new ArgumentException($"{code} isn't a language");

    /// <summary>The languages that a --language value names, or why it can't be used.</summary>
    public static (List<string> Languages, string? Error) Read(string value)
    {
        var codes = value.Split(',', StringSplitOptions.TrimEntries).Select(c => c.ToLowerInvariant()).ToList();
        return codes.Find(c => !Languages.Contains(c)) is { } other ? ([], $"--language {SafeText.OneLine(value)}: \"{SafeText.OneLine(other)}\" isn't one of the game's languages: {string.Join(", ", Languages)}.")
            : codes.Distinct().Count() < codes.Count ? ([], $"--language {SafeText.OneLine(value)} names a language twice.") : (codes, null);
    }

    public static string Name(string stem, string code, StringsSource table) => $"{stem}_{code}.{StringsUtility.GetSourceString(table).ToLowerInvariant()}";

    /// <summary>A text as the files of a language hold it, without the zero byte. An English one with a letter that Windows-1252 doesn't have is UTF-8.</summary>
    /// <param name="odd">whether it is UTF-8 in an English file or a plugin's own field, where the game's own plugins have Windows-1252</param>
    public static byte[] Stored(string code, string text, out bool odd)
    {
        odd = false;
        if (code != English) return Encoding.UTF8.GetBytes(text);
        var stored = TextImport.Stored(text, out var windows);
        odd = !windows;
        return stored[..^1];
    }

    /// <summary>A text as the files of another language hold it, or as they are when the language is the same. English stands for a plugin's own fields too.</summary>
    /// <param name="text">stored as the files of the language `from` hold it; TextPlaces.Readable when the languages differ</param>
    public static byte[] Moved(string from, string to, byte[] text, out bool odd)
    {
        if (from != to) return Stored(to, TextPlaces.Decode(text), out odd);
        odd = to == English && TextPlaces.IsUtf8(text);
        return text;
    }

    /// <summary>Where the string files of a plugin are looked for, and what to do when they are elsewhere.</summary>
    public const string Searched = "in a Strings folder beside the plugin or in an archive named after it", Extract = "When another archive has them, extract them into a Strings folder beside the plugin.";

    /// <summary>One file.</summary>
    /// <param name="texts">each number once, with its text</param>
    public static byte[] Write(StringsSource table, IEnumerable<(uint Number, byte[] Text)> texts)
    {
        var (list, data) = (new MemoryStream(), new MemoryStream());
        var places = new Dictionary<string, uint>(StringComparer.Ordinal);
        uint count = 0;
        foreach (var (number, text) in texts.OrderBy(t => t.Number))
        {
            if (!places.TryGetValue(Encoding.Latin1.GetString(text), out var place))
            {
                places[Encoding.Latin1.GetString(text)] = place = (uint)data.Length;
                if (table != StringsSource.Normal) data.Write(BitConverter.GetBytes((uint)text.Length + 1));
                data.Write([.. text, 0]);
            }
            list.Write(BitConverter.GetBytes(number));
            list.Write(BitConverter.GetBytes(place));
            count++;
        }
        return [.. BitConverter.GetBytes(count), .. BitConverter.GetBytes((uint)data.Length), .. list.ToArray(), .. data.ToArray()];
    }
}

/// <summary>The string files that a localized plugin has, loose or in an archive beside it that is named after it.</summary>
sealed class PluginStrings(string plugin)
{
    readonly StringsFolderLookupOverlay tables = OwnTexts.Tables(plugin);

    public bool Has(string code) => StringFiles.Tables.Any(t => tables.AvailableLanguages(t).Contains(StringFiles.Of(code)));

    /// <summary>The languages that have a file, the game's own ones first.</summary>
    public List<string> Languages => [.. StringFiles.Languages.Where(Has), .. StringFiles.Tables.SelectMany(t => tables.AvailableLanguages(t)).Distinct().Select(StringsUtility.GetIsoLanguageString).Except(StringFiles.Languages).Order(StringComparer.Ordinal)];

    /// <summary>The text of a field's number, the file's own bytes without the zero byte; null when the language has none. The number 0 is an empty text.</summary>
    public byte[]? Of(string code, HeldText h) =>
        h.StringNumber == 0 ? [] : tables.TryLookup(h.Field.Table, StringFiles.Of(code), h.StringNumber, out var text) ? ForbiddenText.Cp1252.GetBytes(text.TrimEnd('\0')) : null;

    /// <summary>The texts of the wanted records in one language, as TextPlaces.Find gives those of any other plugin, and in Unsure the numbers without a text.</summary>
    public (List<TextPlace> Sure, List<string> Unsure) Find(byte[] file, IdMap ids, string code, Func<RawRecord, bool> wanted)
    {
        var (sure, unsure) = (new List<TextPlace>(), new List<string>());
        foreach (var h in TextPlaces.Held(file, ids).Where(h => (h.Rec.Flags & Flags.Deleted) == 0 && wanted(h.Rec)))
            if (Of(code, h) is not { } text) unsure.Add($"{h.Shown} {h.Field.Type} {h.Field.Number}: the {code} string files have no text with its number ({h.StringNumber:X8})");
            else if (text.Length > 0) sure.Add(new(h.Rec, h.Key, h.EditorId, h.Field.Type, h.Field.Number, text, []));
        return (sure, unsure);
    }
}
