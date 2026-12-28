// The work of `sf-mod-check localize` (0.41.0): a plugin's texts go out into string files, one set for each language, or back into the plugin in one
// language, or the string files of one language are written again with the translations of a table.
// Which fields hold a text is TextPlaces.FieldsIn's rule. Before anything is written, Mutagen lists the texts of the input too: one that the rule doesn't know
// would stay behind, so it is refused. The other way round a text only gets a warning: Mutagen doesn't read a type of record that it doesn't know (a talking
// activator), nor a line of dialogue after a field that it doesn't expect, and the rule held for every such field of the game's own plugins.
// Everything is written to a temporary folder beside the new one, and kept there only when both proofs pass:
//   texts  each text is in the new files, in each language, as it should be, and Mutagen reads it so too;
//   rest   every record and group is as it was, but for the fields that hold a text and the header's localized flag.
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

enum LocalizeWork { ToStringFiles, IntoPlugin, ImportText }

/// <summary>What a run is asked to do.</summary>
/// <param name="Languages">the languages to write, the one to keep, or the one the translations are in; empty when none was given</param>
/// <param name="Table">the table to import, or null</param>
sealed record LocalizeRequest(string Input, string Out, LocalizeWork Work, IReadOnlyList<string> Languages, string? Table, string DataDir, IReadOnlyList<string> MastersDirs, bool DataIsOwnFolder, string? Log);

sealed class LocalizeOutcome
{
    public required string Input { get; init; }
    public required string Out { get; init; }
    public required LocalizeWork Work { get; init; }
    /// <summary>The languages of the new files, or the one that went into the plugin.</summary>
    public required IReadOnlyList<string> Languages { get; init; }
    /// <summary>The texts that aren't empty, and the records that have them.</summary>
    public int Texts, Records;
    /// <summary>--into-plugin: the languages whose texts the new plugin doesn't have.</summary>
    public List<string> LeftOut = [];
    /// <summary>--import-text: the texts that are new in the language, the rows without a translation, and the texts the language had none for, which are now in the table's language.</summary>
    public int Changed, Empty, Filled;
    /// <summary>--import-text: the language of the table's originals.</summary>
    public string? From;
    public List<string> Files = [], Warnings = [];
    public List<ProofResult> Proof = [];
    public bool Kept;
    public ProofResult? Failed => Proof.Find(p => !p.Passed);
}

static class Localize
{
    /// <summary>A test hook: changes a file before it is written, so that a test sees a proof catch it. Never set outside the tests.</summary>
    [ThreadStatic] internal static Func<string, byte[], byte[]>? ChangeForTest;

    /// <summary>One text as Mutagen lists it: the number of the text (0 in a plugin that isn't localized), and the text in each language that was asked for, with a letter for each stored byte.</summary>
    sealed record Listed(uint Number, string[] Texts);

    public static LocalizeOutcome Run(LocalizeRequest ask)
    {
        var inFull = EditProof.CheckInput(ask.Input, LocalizeCommand.Name);
        var outFull = CheckOut(ask.Out, ask.Log);
        var (name, stem) = (Path.GetFileName(inFull), Path.GetFileNameWithoutExtension(inFull));
        var shown = SafeText.OneLine(name);
        var pluginDir = ask.DataIsOwnFolder ? ask.DataDir : DataFolder.Plugins(ask.DataDir);
        var readFrom = ask.DataIsOwnFolder ? inFull : DataFolder.CopyPath(inFull, ask.DataDir);
        DataFolder.RefuseOldCopy(readFrom, LocalizeCommand.Name);
        var find = EditProof.MasterFinder(EditProof.MasterDirs(readFrom, ask.MastersDirs, pluginDir));
        Style? StyleOf(string master) => find(master) is { } p ? RawHeader.Read(p)?.Style : null;

        var bytes = File.ReadAllBytes(readFrom);
        var (style, masters, _, _) = PluginEdit.Layout(bytes);
        MasterList.RefuseUnreadable(shown, masters, find, "the texts in it can't be read");
        var localized = OwnTexts.Needed(bytes);
        if (localized && ask.Work == LocalizeWork.ToStringFiles)
            throw new EditRefusedException($"{shown} is localized already: its texts are in string files.", $"Give {LocalizeCommand.IntoPlugin} to put them into the plugin, or {TextImport.Option} for a translation.");
        if (!localized && ask.Work != LocalizeWork.ToStringFiles)
            throw new EditRefusedException($"{shown} isn't localized: it holds its texts itself, and has no string files.", ask.Work == LocalizeWork.IntoPlugin ? $"Leave out {LocalizeCommand.IntoPlugin} to move its texts into string files."
                : $"Move its texts into string files first (sf-mod-check localize <plugin> --out <new folder>), or put the translation into the plugin itself with `sf-mod-check edit <plugin> {TextImport.Option} <table> --out <new plugin>`.");

        var ids = new IdMap(name, style, masters.Select(m => (m, StyleOf(m) ?? Style.Full)));
        var held = TextPlaces.Held(bytes, ids).ToList();
        var read = new BinaryReadParameters { MasterFlagsLookup = PluginEdit.MutagenStyles(masters, StyleOf) };
        var unread = new List<HeldText>();   // the texts that Mutagen doesn't list
        return ask.Work switch
        {
            LocalizeWork.ToStringFiles => ToStringFiles(),
            LocalizeWork.IntoPlugin => IntoPlugin(),
            _ => Import(),
        };

        LocalizeOutcome ToStringFiles()
        {
            var languages = ask.Languages.Count > 0 ? ask.Languages : StringFiles.Languages;
            if (held.Find(h => Unended(h.Data).Contains((byte)0)) is { } cut)
                throw new EditRefusedException($"The {cut.Field.Type} of {cut.Shown} has a zero byte inside its text, and a string file ends a text there.", "Write that text again in the Creation Kit.");
            var texts = held.Select(h => Unended(h.Data)).ToList();
            RefuseUnsure(texts, []);
            var outcome = New(languages, texts);
            if (outcome.Texts == 0) throw new EditRefusedException($"{shown} holds no text, so it needs no string files.", "Give another plugin.");
            var others = languages.FirstOrDefault(l => l != StringFiles.English) is { } any ? Moved(held.Zip(texts), StringFiles.English, any).Texts : texts;   // all but English are written alike
            // each text gets a number of its own, also when two are the same words, so that they can have different translations
            uint last = 0;
            var numbers = texts.Select(t => t.Length == 0 ? 0 : ++last).ToList();
            var strings = new List<(string Name, byte[] Data)>();
            foreach (var table in StringFiles.Tables)
            {
                var its = Enumerable.Range(0, held.Count).Where(i => numbers[i] != 0 && held[i].Field.Table == table).ToList();
                var english = StringFiles.Write(table, its.Select(i => (numbers[i], texts[i])));   // the plugin's own bytes, whatever they are
                var other = StringFiles.Write(table, its.Select(i => (numbers[i], others[i])));
                strings.AddRange(languages.Select(l => (StringFiles.Name(stem, l, table), l == StringFiles.English ? english : other)));
            }
            if (languages.Contains(StringFiles.English) && texts.Count(TextPlaces.IsUtf8) is > 0 and var utf8) outcome.Warnings.Add(EnglishUtf8(utf8));
            return Finish(outcome, Replace(bytes, held, [.. numbers.Select(BitConverter.GetBytes)], localized: true), strings,
                l => l == StringFiles.English ? texts : others, $"the plugin's {Count(outcome.Texts, "text")} are in the new string files, in {Count(languages.Count, "language")}");
        }

        LocalizeOutcome IntoPlugin()
        {
            var strings = new PluginStrings(readFrom);
            var code = ask.Languages.SingleOrDefault() ?? StringFiles.English;
            RefuseMissing(strings, code);
            var texts = held.Select(h => strings.Of(code, h)).ToList();
            if (held.Zip(texts).Where(x => x.Second == null).Select(x => x.First).ToList() is { Count: > 0 } lost)
                throw new EditRefusedException($"{Count(lost.Count, "text")} of {shown} {(lost.Count == 1 ? "isn't" : "aren't")} in its {code} string files: {Names(lost)}.",
                    "Keep another language with --language, or make the string files again.");
            RefuseUnsure(texts!, [code]);
            // an English string file and a plugin's own texts are written alike
            var (own, odd) = Moved(held.Zip(texts.Select(t => t!)), code, StringFiles.English);
            var outcome = New([code], own);
            outcome.LeftOut = [.. strings.Languages.Where(l => l != code)];
            if (odd > 0) outcome.Warnings.Add(code == StringFiles.English ? EnglishUtf8(odd) : TextImport.SomeAsUtf8(odd));
            return Finish(outcome, Replace(bytes, held, [.. own.Select(t => (byte[])[.. t, 0])], localized: false), [], _ => own, $"the {Count(outcome.Texts, "text")} of the {code} string files are in the new plugin itself");
        }

        LocalizeOutcome Import()
        {
            var strings = new PluginStrings(readFrom);
            var code = ask.Languages.Single();
            var file = SafeText.OneLine(Path.GetFileName(ask.Table!));
            var rows = TextTable.Read(ask.Table!);
            var originals = rows.Select(r => r.Language.Length == 0 ? StringFiles.English : r.Language).Distinct(StringComparer.Ordinal).ToList();
            if (originals.Count > 1 || originals.Count == 1 && !StringFiles.Languages.Contains(originals[0]))
                throw new EditRefusedException($"The Language column of {file} has to name one language, that of the originals: {string.Join(", ", StringFiles.Languages)}. It has {string.Join(", ", originals.Take(5).Select(SafeText.OneLine))}.", "Write a new table with `sf-mod-check text <plugin> --export <file>`.");
            var from = originals.Count == 1 ? originals[0] : StringFiles.English;
            RefuseMissing(strings, from);
            var (filled, wrong) = TextImport.Filled(rows.Where(r => !string.IsNullOrWhiteSpace(r.Translation)));
            var places = held.Where(h => (h.Rec.Flags & Flags.Deleted) == 0).ToLookup(h => (h.Key, h.Field.Type, h.Field.Number));
            var translated = new Dictionary<(StringsSource Table, uint Number), string>();
            foreach (var (row, key, number) in filled)
            {
                var place = $"{SafeText.OneLine(key.ToString())} {SafeText.OneLine(row.Field)} {number}";
                if (places[(key, row.Field, number)].FirstOrDefault() is not { } h || strings.Of(from, h) is not { Length: > 0 } its)
                {
                    wrong.Add((row.Line, $"{shown} holds no text {place}"));
                    continue;
                }
                var original = TextPlaces.Decode(its);
                if (TextImport.Lines(original) != TextImport.Lines(row.Original))
                {
                    wrong.Add((row.Line, $"the text of {place} is {TextImport.Quoted(original)} in the {from} string files, not {TextImport.Quoted(row.Original)}"));
                    continue;
                }
                var translation = TextImport.WithBreaksOf(original, row.Translation);
                if (!translated.TryAdd(h.Id, translation) && translated[h.Id] != translation)
                    wrong.Add((row.Line, $"{place} has the same number in the plugin ({h.StringNumber:X8}) as a text above it that has another translation"));
            }
            TextImport.RefuseWrong(wrong, file);

            var fromTexts = held.Select(h => strings.Of(from, h)).ToList();
            RefuseUnsure([.. fromTexts.Select(t => t ?? [])], [from]);
            int changed = 0, odd = 0;   // odd: the texts that are UTF-8 in new English files
            var now = new Dictionary<(StringsSource Table, uint Number), byte[]>();   // what the new files hold
            var fill = new List<(HeldText Held, byte[] Text)>();   // the language has no text for these
            foreach (var (h, original) in held.Zip(fromTexts).Where(x => x.First.StringNumber != 0).DistinctBy(x => x.First.Id))
            {
                var old = strings.Of(code, h);
                if (translated.TryGetValue(h.Id, out var text) && (old == null || TextPlaces.Decode(old) != text))
                {
                    now[h.Id] = StringFiles.Stored(code, text, out var isOdd);
                    changed++;
                    if (isOdd) odd++;
                }
                else if (old != null)
                {
                    now[h.Id] = StringFiles.Moved(code, code, old, out var isOdd);
                    if (isOdd) odd++;
                }
                else if (original != null) fill.Add((h, original));
            }
            var (filledIn, more) = Moved(fill, from, code);
            foreach (var ((h, _), text) in fill.Zip(filledIn)) now[h.Id] = text;
            odd += more;
            var empty = rows.Count - filled.Count;
            if (changed == 0)
                throw new EditRefusedException($"No row of {file} changes a text of the {code} string files: {empty} without a translation, {filled.Count} with one that is there already.", "Fill in the Translation column of the texts to change.");
            var due = held.Select(h => now.GetValueOrDefault(h.Id, [])).ToList();
            var outcome = New([code], due);
            (outcome.From, outcome.Changed, outcome.Empty, outcome.Filled) = (from, changed, empty, fill.Count);
            if (odd > 0) outcome.Warnings.Add(EnglishUtf8(odd));
            return Finish(outcome, null, StringFiles.Tables.Select(t => (StringFiles.Name(stem, code, t), StringFiles.Write(t, now.Where(d => d.Key.Table == t).Select(d => (d.Key.Number, d.Value))))),
                _ => due, $"the {Count(outcome.Texts, "text")} are in the new {code} string files as they should be");
        }

        // the texts as the files of another language hold them, and how many are odd; one that can't be read is refused by name
        (List<byte[]> Texts, int Odd) Moved(IEnumerable<(HeldText Held, byte[] Text)> its, string from, string to)
        {
            if (from != to && its.Where(x => !TextPlaces.Readable(x.Text)).Select(x => x.Held).ToList() is { Count: > 0 } unreadable)
                throw new EditRefusedException($"{Count(unreadable.Count, "text")} of {shown}{(localized ? $" in its {from} string files" : "")} can't be read, being neither UTF-8 nor Windows-1252: {Names(unreadable)}.",
                    localized ? "Make the string files of that language again, or keep another language with --language." : "Write those texts again in the Creation Kit, or write only the English files with --language en.");
            int odd = 0;
            var made = its.Select(x => { var text = StringFiles.Moved(from, to, x.Text, out var isOdd); if (isOdd) odd++; return text; }).ToList();
            return (made, odd);
        }

        string Names(List<HeldText> list) => string.Join("; ", list.Take(3).Select(h => $"{h.Shown} {h.Field.Type} {h.Field.Number}{(localized ? $" (number {h.StringNumber:X8})" : "")}")) + (list.Count > 3 ? $"; and {list.Count - 3} more" : "");

        void RefuseUnsure(List<byte[]> due, string[] languages)
        {
            if (Compare(held, due, languages.Length > 0, List(readFrom, masters, read, languages), 0, unread) is { } wrong)
                throw new EditRefusedException($"It isn't sure which fields of {shown} hold a text: {wrong}.", "The Creation Kit can move the texts of this plugin.");
        }

        // each text field of the new files has the text that is due, byte for byte, read here and by Mutagen
        ProofResult TextsProof(string file, byte[] made, IReadOnlyList<string> languages, Func<string, List<byte[]>> due, string passed)
        {
            var now = TextPlaces.Held(made, ids).ToList();
            if (now.Count != held.Count) return new("texts", false, $"the new plugin has {now.Count} text fields, and the input has {held.Count}");
            var strings = OwnTexts.Needed(made) ? new PluginStrings(file) : null;
            var listed = List(file, masters, read, strings == null ? [] : [.. languages]);
            for (int l = 0; l < languages.Count; l++)
            {
                var texts = due(languages[l]);
                foreach (var (h, text) in now.Zip(texts))
                    if ((strings == null ? Unended(h.Data) : strings.Of(languages[l], h) ?? []) is var its && !its.AsSpan().SequenceEqual(text))
                        return new("texts", false, $"the {h.Field.Type} of {h.Shown} is {TextImport.Quoted(TextPlaces.Decode(its))} in the new files ({languages[l]}), not {TextImport.Quoted(TextPlaces.Decode(text))}");
                var still = new List<HeldText>();
                if (Compare(now, texts, strings != null, listed, l, still) is { } wrong) return new("texts", false, $"{wrong} ({languages[l]})");
                if (still.Count > unread.Count) return new("texts", false, $"Mutagen doesn't read the {still[0].Field.Type} of {still[0].Shown} in the new files ({languages[l]})");
            }
            return new("texts", true, $"{passed}, and Mutagen reads {(unread.Count == 0 ? "the same" : $"all but {unread.Count} of them")}");
        }

        void RefuseMissing(PluginStrings strings, string code)
        {
            if (strings.Has(code)) return;
            var has = strings.Languages;
            throw new EditRefusedException($"{shown} is localized, and its {code} string files (Strings\\{SafeText.OneLine(stem)}_{code}.strings, .dlstrings and .ilstrings) aren't {StringFiles.Searched} ({SafeText.OneLine(DataFolder.AssetDirOf(readFrom))}).",
                has.Count == 0 ? StringFiles.Extract : $"It has string files for: {string.Join(", ", has)}.");
        }

        LocalizeOutcome New(IReadOnlyList<string> languages, List<byte[]> due) => new()
        {
            Input = inFull, Out = outFull, Work = ask.Work, Languages = languages,
            Texts = due.Count(t => t.Length > 0), Records = held.Zip(due).Where(x => x.Second.Length > 0).Select(x => x.First.Rec.Offset).Distinct().Count(),
        };

        // writes the files beside the new folder, proves them there, and moves them into it when every proof passes
        LocalizeOutcome Finish(LocalizeOutcome outcome, byte[]? plugin, IEnumerable<(string Name, byte[] Data)> strings, Func<string, List<byte[]>> due, string passed)
        {
            foreach (var h in unread) Log.Write($"localize: Mutagen doesn't read the {h.Field.Type} {h.Field.Number} of {h.Shown}");
            if (unread.Count > 0)
                outcome.Warnings.Add($"Mutagen doesn't read {Count(unread.Count, "text")} that {(unread.Count == 1 ? "is" : "are")} moved too, because the same field holds a text in the game's own plugins: {string.Join(", ", unread.Take(3).Select(h => $"{h.Shown} {h.Field.Type}"))}{(unread.Count > 3 ? $" and {unread.Count - 3} more (--log lists them)" : "")}. Look at one in the game.");
            foreach (var w in outcome.Warnings) Log.Write($"localize: WARNING: {w}");
            var temp = $"{outFull}.tmp-{Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant()}";
            var file = Path.Combine(temp, name);
            Directory.CreateDirectory(temp);
            try
            {
                void Write(string relative, byte[] data)
                {
                    var path = Path.Combine(temp, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, ChangeForTest?.Invoke(relative, data) ?? data);
                }
                Write(name, plugin ?? bytes);   // after an import the input itself, to be read with the new string files, which are all that is kept
                if (plugin != null) outcome.Files.Add(name);
                foreach (var (n, data) in strings)
                {
                    Write(Path.Combine(StringFiles.Folder, n), data);
                    outcome.Files.Add(Path.Combine(StringFiles.Folder, n));
                }
                var written = File.ReadAllBytes(file);
                outcome.Proof.Add(EditProof.Guard("texts", () => TextsProof(file, written, outcome.Languages, due, passed)));
                outcome.Proof.Add(EditProof.Guard("rest", () => RestProof(bytes, written, flag: plugin != null)));
                foreach (var p in outcome.Proof) Log.Write($"localize: proof {p.Name}: {(p.Passed ? "passed" : "FAILED")}: {p.Reason}");
                if (outcome.Failed != null) return outcome;
                Directory.CreateDirectory(outFull);
                foreach (var made in outcome.Files)
                {
                    var to = Path.Combine(outFull, made);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Move(Path.Combine(temp, made), to, overwrite: false);
                }
                outcome.Kept = true;
                Log.Write($"localize: kept {outcome.Files.Count} files in {outFull}");
                return outcome;
            }
            finally
            {
                try { Directory.Delete(temp, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"localize: the temporary folder {temp} couldn't be deleted: {e.Message}"); }
            }
        }
    }

    static string EnglishUtf8(int count) =>
        $"{count} of the texts {(count == 1 ? "is" : "are")} UTF-8 in the English string files, and the game's own English files are Windows-1252. Whether the game shows {(count == 1 ? "it" : "them")} right isn't known: look at one in the game first.";

    internal static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    /// <summary>The new folder's full path. It must not exist, or be empty, and it is never inside the game's Data folder. Throws EditRefusedException.</summary>
    /// <param name="log">the run's own --log file, which is there already and doesn't count</param>
    static string CheckOut(string path, string? log)
    {
        const string give = "Give a new folder outside the game, for example --out D:\\Modding\\MyMod-localized.";
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new EditRefusedException($"--out {SafeText.OneLine(path)} isn't a usable path ({SafeText.OneLine(e.Message)}).", give);
        }
        if (DiffCommand.RealPath(full, out var why) is not { } real) throw new EditRefusedException($"--out {SafeText.OneLine(full)} can't be checked ({SafeText.OneLine(why ?? "")}).", give);
        if (OperatingSystem.IsWindows() && DiffCommand.HasStreamColon(full)) throw new EditRefusedException($"--out {SafeText.OneLine(full)} isn't the name of a folder.", give);
        var logReal = log == null ? null : DiffCommand.RealPath(log);
        if (File.Exists(real) || Directory.Exists(real) && Directory.EnumerateFileSystemEntries(real).Any(e => !string.Equals(e, logReal, StringComparison.OrdinalIgnoreCase))) throw new EditRefusedException($"--out {SafeText.OneLine(full)} isn't a new or empty folder, and localize never writes over anything.", give);
        if (CleanCommand.InsideGameData(real) || CleanCommand.InsideGameData(full)) throw new EditRefusedException($"--out {SafeText.OneLine(full)} is inside the game's Data folder, and localize never writes there.", give);
        return full;
    }

    /// <summary>A text's bytes without the zero byte at the end.</summary>
    static byte[] Unended(byte[] data) => data.AsSpan().TrimEnd((byte)0).ToArray();

    /// <summary>The plugin with new data in every text field, and with the localized flag set or cleared.</summary>
    static byte[] Replace(byte[] plugin, List<HeldText> held, List<byte[]> with, bool localized)
    {
        var header = plugin[..(24 + (int)LinkPlaces.U32(plugin, 4))];
        var flags = LinkPlaces.U32(header, 8);
        BitConverter.GetBytes(localized ? flags | Flags.Localized : flags & ~Flags.Localized).CopyTo(header, 8);
        var byRecord = held.Zip(with).ToLookup(x => x.First.Rec.Offset, x => (x.First.Field, Data: x.Second));
        return PluginEdit.Rewrite(plugin, header, (rec, stored) => !byRecord.Contains(rec.Offset) ? null : new(rec.FormId, body =>
        {
            var fields = Subrecords.Parse(body, out _);
            foreach (var (field, data) in byRecord[rec.Offset]) fields[field.At] = (field.Type, data);
            return PluginEdit.PackFields(fields);
        }));
    }

    /// <summary>Every text that isn't empty, by record, as Mutagen reads the plugin: in these languages, or without one as the plugin itself has it.</summary>
    static Dictionary<FormKey, List<Listed>> List(string path, List<string> masters, BinaryReadParameters read, string[] languages)
    {
        var found = new Dictionary<FormKey, List<Listed>>();
        using var mod = ReadRepair.OpenPastUnknown(path, read with { StringsParam = OwnTexts.StringsOf(path) });
        var name = Path.GetFileName(path);
        Exception? failed = null;
        RecordWalk.Each(new PluginInfo(0, name, false, masters, mod) { Path = path }, rec => TextCommand.EachText(rec, (field, text) =>
        {
            string[] texts = [.. (languages.Length == 0 ? [text.String] : languages.Select(l => text.TryLookup(StringFiles.Of(l), out var its) ? its : null)).Select(t => t?.TrimEnd('\0') ?? "")];
            if (texts.All(t => t.Length == 0)) return;
            if (!found.TryGetValue(rec.FormKey, out var list)) found[rec.FormKey] = list = [];
            list.Add(new((text as IOptionalStringsKeyGetter)?.StringsKey ?? 0, texts));
        }, what => failed ??= new InvalidDataException(what)), (what, e) => failed ??= new InvalidDataException($"{what} records can't be read: {e.Message}", e));
        if (failed != null) throw new EditRefusedException($"Mutagen can't read every text of {SafeText.OneLine(name)}: {SafeText.OneLine(failed.Message)}.", "Run `sf-mod-check check` on the plugin to see what is wrong.");
        return found;
    }

    /// <summary>A text that Mutagen lists and the fields don't have, or null. The texts of the fields that Mutagen doesn't list go into unread.</summary>
    /// <param name="numbered">whether the fields hold numbers</param>
    static string? Compare(List<HeldText> held, List<byte[]> texts, bool numbered, Dictionary<FormKey, List<Listed>> listed, int language, List<HeldText> unread)
    {
        var theirs = listed.ToDictionary(l => l.Key, l => l.Value.Select(t => (t.Number, Text: t.Texts[language])).Where(t => t.Text.Length > 0).ToList());
        foreach (var (h, text) in held.Zip(texts))
            if (text.Length > 0 && theirs.GetValueOrDefault(h.Key)?.Remove((numbered ? h.StringNumber : 0, ForbiddenText.Cp1252.GetString(text))) != true) unread.Add(h);
        return theirs.Where(t => t.Value.Count > 0).Select(t => $"Mutagen reads the text {TextImport.Quoted(TextPlaces.Decode(ForbiddenText.Cp1252.GetBytes(t.Value[0].Text)))} in [{SafeText.OneLine(t.Key.ToString())}], and none of its text fields has it").FirstOrDefault();
    }

    /// <summary>Walks both files side by side: the same groups and records in the same order, and each field the same but for those that hold a text. The header may differ in the localized flag.</summary>
    /// <param name="flag">whether the flag has to differ</param>
    static ProofResult RestProof(byte[] old, byte[] made, bool flag)
    {
        static ProofResult Wrong(string why) => new("rest", false, why);
        int records = 0, texts = 0;
        long a = 0, b = 0;
        while (a < old.Length && b < made.Length)
        {
            var was = old.AsSpan((int)a, 24);
            var now = made.AsSpan((int)b, 24);
            var sig = Encoding.Latin1.GetString(was[..4]);
            var (oldSize, newSize) = (BinaryPrimitives.ReadUInt32LittleEndian(was[4..]), BinaryPrimitives.ReadUInt32LittleEndian(now[4..]));
            var here = sig == "GRUP" ? $"the group at offset {a}" : $"{SafeText.OneLine(sig)} {BinaryPrimitives.ReadUInt32LittleEndian(was[12..]):X8}";
            uint change = a == 0 && flag ? Flags.Localized : 0;
            if (!now[..4].SequenceEqual(was[..4]) || (BinaryPrimitives.ReadUInt32LittleEndian(now[8..]) ^ BinaryPrimitives.ReadUInt32LittleEndian(was[8..])) != change || !now[12..].SequenceEqual(was[12..]))
                return Wrong($"the header of {here} isn't as it was");
            (a, b) = (a + 24, b + 24);
            if (sig == "GRUP") continue;
            if (!made.AsSpan((int)b, (int)newSize).SequenceEqual(old.AsSpan((int)a, (int)oldSize)))
            {
                var rec = new RawRecord(sig, BinaryPrimitives.ReadUInt32LittleEndian(was[8..]), 0, a - 24, oldSize, 0);
                var (before, after) = (Subrecords.Parse(PluginEdit.Body(old, rec), out _), Subrecords.Parse(PluginEdit.Body(made, rec with { Offset = b - 24, Size = newSize }), out var why));
                var may = TextPlaces.FieldsIn(sig, before).Select(f => f.At).ToHashSet();
                if (why != null || !after.Select(f => f.Type).SequenceEqual(before.Select(f => f.Type))) return Wrong($"{here} doesn't have the fields it had");
                for (int i = 0; i < before.Count; i++)
                    if (!after[i].Data.AsSpan().SequenceEqual(before[i].Data))
                        if (may.Contains(i)) texts++;
                        else return Wrong($"the {before[i].Type} of {here} isn't as it was");
            }
            records++;
            (a, b) = (a + oldSize, b + newSize);
        }
        return a != old.Length || b != made.Length ? Wrong("one of the two files has more records")
            : new("rest", true, flag ? $"nothing else changed in {Count(records - 1, "record")}: only {Count(texts, "text field")} and the localized flag" : "the plugin itself is unchanged");
    }
}
