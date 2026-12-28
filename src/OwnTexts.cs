// The texts of a localized plugin's records, as a plugin that isn't localized holds them: in the record itself, in English.
// A localized plugin, such as Starfield.esm, stores a number where another one has the text, and the text is in its string
// tables (Strings\<name>_en.STRINGS and so on, loose or in an archive). copy and edit --as-overrides put the text in place of the number.
// English only: its official tables are Windows-1252, as a plugin's own texts are. Those of the other languages are UTF-8, and nobody
// has seen whether the game shows that right in a plugin without string tables.
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Strings;
using Mutagen.Bethesda.Strings.DI;

namespace SfModCheck;

sealed class OwnTexts
{
    /// <summary>The new bytes of each record's text fields, by the field's number (the EDID not counted).</summary>
    readonly Dictionary<FormKey, Dictionary<int, byte[]>> texts = [];
    readonly Dictionary<FormKey, string> wrong = [];

    /// <summary>Why a record's texts can't be put into it, or null.</summary>
    public string? Problem(FormKey key) => wrong.GetValueOrDefault(key);
    /// <summary>How many texts a record has, empty ones not counted.</summary>
    public int Count(FormKey key) => texts.TryGetValue(key, out var its) ? its.Values.Count(t => t.Length > 1) : 0;

    /// <summary>What the reports say about them.</summary>
    /// <param name="count">how many the new plugin has</param>
    public static string Line(int count, string plugin) =>
        $"texts: {count} English text{(count == 1 ? "" : "s")} of {SafeText.OneLine(plugin)} {(count == 1 ? "is" : "are")} in the new plugin itself, which has no string files. A game in another language shows {(count == 1 ? "it" : "them")} in English too.";
    public static System.Text.Json.Nodes.JsonObject Json(int count) => new() { ["language"] = "en", ["count"] = count };

    public static bool Needed(byte[] plugin) => (LinkPlaces.U32(plugin, 8) & Flags.Localized) != 0;

    /// <summary>The record's fields with the texts in place of their numbers.</summary>
    public List<(string Type, byte[] Data)> In(FormKey key, IEnumerable<(string Type, byte[] Data)> fields)
    {
        var its = texts.GetValueOrDefault(key);
        int at = 0;
        return fields.Select(f => f.Type != "EDID" && its?.GetValueOrDefault(at++) is { } text ? (f.Type, text) : f).ToList();
    }

    public byte[] In(FormKey key, byte[] body) => texts.GetValueOrDefault(key) is { Count: > 0 } ? PluginEdit.PackFields(In(key, Subrecords.Parse(body, out _))) : body;

    /// <summary>The string tables of a localized plugin: loose files in the Strings folder, or in the archives beside the plugin that are named after it.</summary>
    public static StringsFolderLookupOverlay Tables(string path) =>
        StringsFolderLookupOverlay.TypicalFactory(GameRelease.Starfield, ModKey.FromFileName(Path.GetFileName(path)), DataFolder.AssetDirOf(path), StringsOf(path));

    /// <summary>Where Mutagen finds the string tables of a plugin. It reads those of every language as Windows-1252, whatever they are: back in that code page (ForbiddenText.Cp1252) a text's
    /// bytes are the file's own. Read as UTF-8, a letter that isn't would be lost.</summary>
    public static StringsReadParameters StringsOf(string path) => new()
    {
        StringsFolderOverride = Path.Combine(DataFolder.AssetDirOf(path), StringFiles.Folder), BsaFolderOverride = DataFolder.AssetDirOf(path),
        EncodingProvider = new Windows1252(),
    };

    sealed class Windows1252 : IMutagenEncodingProvider
    {
        public IMutagenEncoding GetEncoding(GameRelease release, Language language) => MutagenEncoding._1252;
    }

    /// <summary>Finds the texts of these records. Throws EditRefusedException when the plugin has no English string tables.</summary>
    /// <param name="path">the plugin, with its string tables where the game has them</param>
    /// <param name="plugin">its bytes</param>
    /// <param name="masterStyle">the styles of its masters</param>
    public static OwnTexts Read(string path, byte[] plugin, IEnumerable<(FormKey Key, RawRecord Rec)> records, Func<string, Style?> masterStyle)
    {
        var name = SafeText.OneLine(Path.GetFileName(path));
        var found = new OwnTexts();
        var wanted = records.ToDictionary(r => r.Key, r => r.Rec);
        int looked = 0, missing = 0;
        using var mod = DataFolder.Open(path, new BinaryReadParameters { MasterFlagsLookup = PluginEdit.MutagenStyles(RawHeader.Read(path)!.Masters, masterStyle) });
        foreach (var type in wanted.Values.Select(r => r.Sig).Distinct())
            foreach (var rec in FindWhere.Types.Value.TryGetValue(type, out var its) ? mod.EnumerateMajorRecords(its.Getter) : mod.EnumerateMajorRecords())
                if (wanted.TryGetValue(rec.FormKey, out var raw) && raw.Sig == type && !found.texts.ContainsKey(rec.FormKey))
                    found.Add(rec, raw, Subrecords.Parse(PluginEdit.Body(plugin, raw), out _), name, ref looked, ref missing);
        if (looked > 0 && missing == looked && Tables(path) is var tables && !Enum.GetValues<StringsSource>().Any(s => tables.AvailableLanguages(s).Contains(Language.English)))
        {
            var (stem, folder) = (Path.GetFileNameWithoutExtension(name), SafeText.OneLine(DataFolder.AssetDirOf(path)));
            throw new EditRefusedException($"{name} is localized, and its English texts (Strings\\{stem}_en.STRINGS, .DLSTRINGS and .ILSTRINGS) aren't in {folder} or an archive there, so its records can't be copied with their texts.",
                "Put the string files or the archive that holds them beside the plugin.");
        }
        foreach (var (key, raw) in wanted.Where(w => !found.texts.ContainsKey(w.Key)))
            if ((raw.Flags & Flags.Deleted) == 0) found.wrong[key] = $"Mutagen can't read it, so its texts can't be taken from {name}'s string tables";
        Log.Write($"texts: {name}: {looked} English texts for {found.texts.Count(t => t.Value.Count > 0)} of {wanted.Count} records; {found.wrong.Count} records can't be done");
        foreach (var (key, why) in found.wrong) Log.Write($"texts: {key}: {why}");
        return found;
    }

    void Add(IMajorRecordGetter rec, RawRecord raw, List<(string Type, byte[] Data)> fields, string plugin, ref int looked, ref int missing)
    {
        var its = texts[rec.FormKey] = [];
        string? why = null;
        var listed = new List<(string Field, uint Number, ITranslatedStringGetter Text)>();
        // a text whose number is 0 has none in Mutagen
        TextCommand.EachText(rec, (field, text) => listed.Add((field, (text as IOptionalStringsKeyGetter)?.StringsKey ?? 0, text)), what => why ??= SafeText.OneLine(what));
        var held = fields.Where(f => f.Type != "EDID").Select((f, at) => (f.Type, f.Data, At: at)).Where(f => f.Data.Length == 4 && TextPlaces.HoldsText(raw.Sig, f.Type)).ToLookup(f => LinkPlaces.U32(f.Data, 0));
        foreach (var same in listed.GroupBy(t => t.Number))
        {
            var places = held[same.Key].ToList();
            if (same.Key == 0)
            {
                // some of the fields can hold a number (a perk's EPFD); four zero bytes are an empty text too, so those can stay
                foreach (var p in places.Where(p => places.Count == same.Count() || TextPlaces.AlwaysText(p.Type))) its[p.At] = [0];
                continue;
            }
            if (places.Count != same.Count()) { why ??= $"it isn't sure which of its fields holds the text of its {SafeText.OneLine(same.First().Field)}"; continue; }
            var words = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in same)
            {
                looked++;
                if (t.Text.TryLookup(Language.English, out var text)) words.Add(text);
                else
                {
                    missing++;
                    why ??= $"the text of its {SafeText.OneLine(t.Field)} (number {same.Key:X8}) isn't in {plugin}'s English string tables";
                }
            }
            if (words.Count > 1) why ??= $"two of its texts have the same number ({same.Key:X8}) in different string tables";
            // Mutagen reads the English tables as Windows-1252, so back in that code page the bytes are the table's own, whatever they are
            if (words.Count == 1)
                foreach (var p in places) its[p.At] = [.. ForbiddenText.Cp1252.GetBytes(words.Single()), 0];
        }
        // a field that always holds a text, in a part of the record that Mutagen doesn't read
        if (held.Where(g => g.Key != 0 && !listed.Any(t => t.Number == g.Key)).SelectMany(g => g).FirstOrDefault(f => TextPlaces.AlwaysText(f.Type)) is { Type: not null } lost)
            why ??= $"Mutagen doesn't read the text of its {lost.Type} field (number {LinkPlaces.U32(lost.Data, 0):X8})";
        if (why != null) wrong[rec.FormKey] = why;
    }
}
