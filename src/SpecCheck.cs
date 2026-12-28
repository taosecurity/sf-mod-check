// sf-mod-check: check a built plugin against the table that described it (catalog M6-14). A spec file (JSON, or a
// tab-separated table) names records, fields and the value each should have. Every record it names is matching,
// different or missing, and the plugin's records it doesn't name are counted.
//
// Fields have the names find --where uses. A part that is a list may pick entries:
//   VirtualMachineAdapter.Scripts[Name=MyScript].Properties[Name=Cooldown].Data      MenuButtons[0].Text
// ("[0]" is the first entry, as find --full prints it). Text must be equal letter by letter, unless the spec says to
// ignore white space or line breaks. A number is compared as the plugin stores it, so 0.1 matches a stored 0.1.
// The plugin's own copy of a record is compared; what a partial form leaves out comes from the copy before it.
// A field that doesn't exist is an error in the spec, and anything that couldn't be read is said to be not checked:
// neither ever counts as a match.
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

[Flags]
public enum SpecIgnore { Nothing = 0, LineBreaks = 1, WhiteSpace = 2 }

/// <summary>One expected value. Values: the entries of a list, or one value; an empty value is "". Listed: the spec
/// gives a list (an empty one means no entries). Holds: the field needs these entries and may have more. Escaped: the
/// value comes from a table, where a line break in a text is written \n (as find --tsv writes it).</summary>
public sealed record SpecField(string Path, IReadOnlyList<string> Values, bool Listed, bool Holds, SpecIgnore Ignore, bool Escaped)
{
    public bool WantsNothing => Listed ? Values.Count == 0 : Values[0].Length == 0;
}

/// <summary>One record of the spec: an EditorID or a FormKey, and its type when the spec gives one.</summary>
public sealed record SpecRecord(string Record, string? Type, IReadOnlyList<SpecField> Fields);

public sealed record Spec(string Source, IReadOnlyList<SpecRecord> Records);

/// <summary>Plugins: the load order, the plugin's masters included. Plugin: the file name of the one to check.</summary>
public sealed record SpecCheckSettings(IReadOnlyList<PluginInfo> Plugins, string Plugin, Spec Spec);

/// <summary>SpecError: the spec asks for something that doesn't exist. NotChecked: something couldn't be read.</summary>
public enum SpecStatus { Matching, Different, Missing, SpecError, NotChecked }

/// <summary>One field. Actual: what the plugin has (null when it matches or couldn't be read). NotInPlugin and
/// NotInSpec: for two lists, the entries only one of them has.</summary>
public sealed record SpecFieldRow(string Field, SpecStatus Status, bool Holds, IReadOnlyList<string> Expected, IReadOnlyList<string>? Actual,
    IReadOnlyList<string> NotInPlugin, IReadOnlyList<string> NotInSpec, string? Note);

/// <summary>One record of the spec, with the worst status of its fields.</summary>
public sealed record SpecRecordRow(string Record, SpecStatus Status, string? Note, FormKey? Key, string? EditorId, string? Type, IReadOnlyList<SpecFieldRow> Fields);

public sealed record SpecOtherRow(FormKey Key, string? EditorId, string Type);

public sealed class SpecCheckResult
{
    public required string Plugin, Source;
    public List<SpecRecordRow> Records = [];
    /// <summary>The plugin's records that the spec doesn't name.</summary>
    public List<SpecOtherRow> Others = [];
    /// <summary>What couldn't be read, so that the answer isn't complete; one line each.</summary>
    public List<string> NotChecked = [];
    /// <summary>What the reader had to read around (PluginInfo.ReadWarnings), and the partial copies the game may not read.</summary>
    public List<string> Notes = [];

    public int Count(SpecStatus s) => Records.Count(r => r.Status == s);
    /// <summary>0: every record matches. 1: a record is different or missing. 2: an error in the spec, or not all read.</summary>
    public int ExitCode => Count(SpecStatus.SpecError) + Count(SpecStatus.NotChecked) + NotChecked.Count > 0 ? 2
        : Records.Count == 0 ? 2 : Count(SpecStatus.Matching) < Records.Count ? 1 : 0;
}

public static class SpecCheck
{
    // ---- the spec file ----

    /// <summary>Reads a spec file. A file that starts with { or [ is JSON, any other a tab-separated table. Null, with
    /// the reason, when it can't be read or says something this check doesn't know.</summary>
    public static Spec? Load(string path, out string? why)
    {
        string text;
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        why = Directory.Exists(path) ? $"{name} is a folder: give the spec file"
            : ModKey.TryFromNameAndExtension(name, out _) ? $"{name} is a plugin: give the plugin first and then the spec, a JSON or tab-separated file" : null;
        if (why != null) return null;
        try
        {
            using var rd = new StreamReader(path, new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            text = rd.ReadToEnd();
        }
        catch (DecoderFallbackException) { why = $"{Path.GetFileName(path)} isn't UTF-8 text: save it as UTF-8"; return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = $"{Path.GetFileName(path)} can't be read ({SafeText.OneLine(e.Message)})"; return null; }
        return Parse(text, Path.GetFileName(path), out why);
    }

    sealed class BadSpec(string why) : Exception(why);

    public static Spec? Parse(string text, string source, out string? why)
    {
        why = null;
        try
        {
            var records = text.TrimStart() is ['{' or '[', ..] ? FromJson(text) : FromTable(text);
            if (records.Count == 0) throw new BadSpec("it names no record");
            return new Spec(source, records);
        }
        catch (BadSpec e) { why = $"{source}: {SafeText.OneLine(e.Message)}"; }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { why = $"{source} isn't valid JSON: {SafeText.OneLine(e.Message)}"; }
        return null;
    }

    static SpecIgnore IgnoreWord(string s) => s.Trim().ToLowerInvariant() switch
    {
        "" => SpecIgnore.Nothing,
        "whitespace" => SpecIgnore.WhiteSpace,
        "linebreaks" => SpecIgnore.LineBreaks,
        _ => throw new BadSpec($"ignore takes whitespace or linebreaks, not \"{s}\""),
    };

    static List<SpecRecord> FromJson(string text)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var list = doc.RootElement;
        var ignore = SpecIgnore.Nothing;
        if (list.ValueKind == JsonValueKind.Object)
        {
            Keys(list, "the spec", "records", "ignore");
            if (list.TryGetProperty("ignore", out var ig)) ignore = Ignore(ig, "the spec");
            if (!list.TryGetProperty("records", out list)) throw new BadSpec("it has no \"records\" list");
        }
        if (list.ValueKind != JsonValueKind.Array) throw new BadSpec("\"records\" must be a list");
        var records = new List<SpecRecord>();
        foreach (var r in list.EnumerateArray())
        {
            var at = $"record {records.Count + 1}";
            if (r.ValueKind != JsonValueKind.Object) throw new BadSpec($"{at} must be an object with \"record\" and \"fields\"");
            Keys(r, at, "record", "type", "fields");
            var name = Text(r, "record", at)?.Trim();
            if (string.IsNullOrEmpty(name)) throw new BadSpec($"{at} has no \"record\" (an EditorID or a FormKey)");
            at = $"record {records.Count + 1} ({name})";
            var fields = new List<SpecField>();
            if (r.TryGetProperty("fields", out var fs))
            {
                if (fs.ValueKind != JsonValueKind.Object) throw new BadSpec($"{at}: \"fields\" must be an object of field names and values");
                foreach (var f in fs.EnumerateObject()) fields.Add(Field(f.Name, f.Value, ignore, $"{at}, {f.Name}"));
            }
            records.Add(new SpecRecord(name, TypeWord(Text(r, "type", at)), fields));
        }
        return records;
    }

    static SpecField Field(string path, JsonElement v, SpecIgnore ignore, string at)
    {
        var holds = false;
        if (v.ValueKind == JsonValueKind.Object)
        {
            Keys(v, at, "is", "holds", "ignore");
            if (v.TryGetProperty("ignore", out var ig)) ignore = Ignore(ig, at);
            holds = v.TryGetProperty("holds", out var h);
            var hasIs = v.TryGetProperty("is", out var i);
            if (holds == hasIs) throw new BadSpec($"{at} needs either \"is\" or \"holds\"");
            v = holds ? h : i;
        }
        var listed = v.ValueKind == JsonValueKind.Array;
        var values = listed ? v.EnumerateArray().Select(x => Scalar(x, at)).ToList() : [Scalar(v, at)];
        return Made(path, values, listed, holds, ignore, false, at);
    }

    static SpecField Made(string path, List<string> values, bool listed, bool holds, SpecIgnore ignore, bool escaped, string at)
    {
        var f = new SpecField(path.Trim(), values, listed, holds, ignore, escaped);
        if (holds && f.WantsNothing) throw new BadSpec($"{at}: \"holds\" needs at least one value");
        return f;
    }

    static string Scalar(JsonElement v, string at) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString()!,
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "",
        _ => throw new BadSpec($"{at}: a value must be a text, a number, true, false, null or a list of those"),
    };

    static SpecIgnore Ignore(JsonElement v, string at)
    {
        if (v.ValueKind == JsonValueKind.String) return IgnoreWord(v.GetString()!);
        if (v.ValueKind != JsonValueKind.Array || v.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String)) throw new BadSpec($"{at}: \"ignore\" must be a word or a list of words");
        return v.EnumerateArray().Aggregate(SpecIgnore.Nothing, (a, x) => a | IgnoreWord(x.GetString()!));
    }

    static string? Text(JsonElement o, string key, string at) =>
        !o.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null ? null
        : v.ValueKind == JsonValueKind.String ? v.GetString() : throw new BadSpec($"{at}: \"{key}\" must be a text");

    static void Keys(JsonElement o, string at, params string[] known)
    {
        foreach (var p in o.EnumerateObject().GroupBy(p => p.Name).Where(g => g.Count() > 1)) throw new BadSpec($"{at} has the key \"{p.Key}\" more than once");
        foreach (var p in o.EnumerateObject())
            if (!known.Contains(p.Name)) throw new BadSpec($"{at} has an unknown key \"{p.Name}\"; the keys are {string.Join(", ", known)}");
    }

    static string? TypeWord(string? t) => string.IsNullOrWhiteSpace(t) ? null : t.Trim().ToUpperInvariant();

    static readonly string[] Needed = ["record", "field", "expected"], Optional = ["type", "compare", "ignore"];

    /// <summary>A table: a heading line (record, field, expected, and optionally type, compare and ignore), then one
    /// value per line. Several lines for one record and field are the entries of a list, in order.</summary>
    static List<SpecRecord> FromTable(string text)
    {
        var lines = text.Split('\n').Select((l, i) => (Text: l.TrimEnd('\r'), Line: i + 1)).Where(l => l.Text.Trim().Length > 0 && l.Text[0] != '#').ToList();
        if (lines.Count == 0) return [];
        var head = lines[0].Text.Split('\t').Select(h => h.Trim().ToLowerInvariant()).ToList();
        if (Needed.Any(n => !head.Contains(n)) || head.Any(h => !Needed.Contains(h) && !Optional.Contains(h)) || head.Distinct().Count() != head.Count)
            throw new BadSpec($"line {lines[0].Line} must name the columns, separated by tabs: {string.Join(", ", Needed)}, and optionally {string.Join(", ", Optional)}");
        var rows = new List<(string Record, string? Type, string Field, bool Holds, SpecIgnore Ignore, string Value, int Line)>();
        foreach (var (l, line) in lines.Skip(1))
        {
            var cells = l.Split('\t');
            string Cell(string name) => head.IndexOf(name) is >= 0 and var i && i < cells.Length ? cells[i] : "";
            if (cells.Length > head.Count) throw new BadSpec($"line {line} has {cells.Length} columns and the heading names {head.Count}");
            // an editor that trims line ends would turn "expected" into "expected to be empty"
            if (cells.Length <= head.IndexOf("expected")) throw new BadSpec($"line {line} has no \"expected\" column (for a field that must be empty, end the line with the tab)");
            var (record, field) = (Cell("record").Trim(), Cell("field").Trim());
            if (record.Length == 0 || field.Length == 0) throw new BadSpec($"line {line} names no {(record.Length == 0 ? "record" : "field")}");
            var holds = Cell("compare").Trim().ToLowerInvariant() switch
            {
                "" or "is" => false,
                "holds" => true,
                var c => throw new BadSpec($"line {line}: compare takes is or holds, not \"{c}\""),
            };
            SpecIgnore ignore;
            try { ignore = Cell("ignore").Split(',').Aggregate(SpecIgnore.Nothing, (a, x) => a | IgnoreWord(x)); }
            catch (BadSpec e) { throw new BadSpec($"line {line}: {e.Message}"); }
            rows.Add((record, TypeWord(Cell("type")), field, holds, ignore, Cell("expected"), line));
        }
        for (int i = 0; i < rows.Count; i++)
        {
            // a type given on some of a record's lines holds for all of them
            if (rows[i].Type != null) continue;
            var types = rows.Where(r => Is(r.Record, rows[i].Record)).Select(r => r.Type).OfType<string>().Distinct().ToList();
            if (types.Count > 1) throw new BadSpec($"line {rows[i].Line} needs a type: other lines name {rows[i].Record} as {string.Join(" and ", types)}");
            rows[i] = rows[i] with { Type = types.FirstOrDefault() };
        }
        return rows.GroupBy(r => (Record: r.Record.ToLowerInvariant(), r.Type)).Select(g => new SpecRecord(g.First().Record, g.Key.Type,
            g.GroupBy(r => r.Field.ToLowerInvariant()).Select(f =>
            {
                var first = f.First();
                foreach (var x in f.Where(x => x.Holds != first.Holds || x.Ignore != first.Ignore))
                    throw new BadSpec($"line {x.Line} has another compare or ignore than line {first.Line}, and both are entries of {first.Record}'s {first.Field}");
                return Made(first.Field, f.Select(r => r.Value).ToList(), f.Count() > 1, first.Holds, first.Ignore, true, $"line {first.Line}");
            }).ToList())).ToList();
    }

    static bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    // ---- the check ----

    sealed class Found
    {
        public required SpecRecord Spec;
        public SpecStatus Status;
        public string? Note;
        public FindCommand.Match? Match;
    }

    public static SpecCheckResult Run(SpecCheckSettings s)
    {
        var plugin = s.Plugins.FirstOrDefault(p => p.FileName.Equals(s.Plugin, StringComparison.OrdinalIgnoreCase))
                     ?? throw new ArgumentException($"{s.Plugin} isn't in the load order");
        var r = new SpecCheckResult { Plugin = plugin.FileName, Source = s.Spec.Source };
        r.Notes.AddRange(plugin.ReadWarnings);
        // what comes after the plugin doesn't change its own copy (a BlueprintShips master comes after it, and still counts)
        var order = s.Plugins.Where(p => p.Index <= plugin.Index || plugin.Masters.Contains(p.FileName, StringComparer.OrdinalIgnoreCase)).ToList();

        var held = new Dictionary<FormKey, IMajorRecordGetter>();
        var whole = true;
        Analyzer.Where = $"reading the records in {plugin.FileName}";
        try { foreach (var rec in plugin.Mod.EnumerateMajorRecords()) held.TryAdd(rec.FormKey, rec); }
        catch (Exception e) when (Fatal.Recoverable(e)) { whole = false; r.NotChecked.Add($"{plugin.FileName} couldn't be read in full ({Why(e)}); its later records weren't searched or counted"); }
        var leftOut = ReadRepair.LeftOutOf(plugin.Mod);
        if (leftOut.Count > 0) r.NotChecked.Add($"{S(leftOut.Count, "record", "records")} of {plugin.FileName} can't be read: {string.Join(", ", leftOut.Order(ByKey))}");

        // a partial form keeps what it leaves out, its EditorID included, from the copies before it
        var partial = held.Values.Where(FieldCompare.IsPartial).Select(x => x.FormKey).ToHashSet();
        var copies = partial.Count == 0 ? [] : FindCommand.Copies(partial, [], order, r.NotChecked).ToDictionary(m => m.Key,
            m => new FindCommand.Match { Key = m.Key, Copies = m.Copies.OrderBy(c => c.Plugin == plugin).ToList() });
        string? CantRead(FormKey k) => order.FirstOrDefault(p => p != plugin && ReadRepair.LeftOutOf(p.Mod).Contains(k))?.FileName;
        FindCommand.Match MatchOf(IMajorRecordGetter x) => copies.TryGetValue(x.FormKey, out var m) ? m : new FindCommand.Match { Key = x.FormKey, Copies = [(plugin, x)] };
        string? Id(IMajorRecordGetter x) => PartialForm.EditorId(MatchOf(x).Copies);

        var byId = held.Values.Select(x => (Id: Id(x), Rec: x)).Where(x => !string.IsNullOrEmpty(x.Id)).ToLookup(x => x.Id!, x => x.Rec, StringComparer.OrdinalIgnoreCase);
        var found = s.Spec.Records.Select(Look).ToList();
        Found Look(SpecRecord spec)
        {
            var isKey = FormKey.TryFactory(spec.Record, out var key);
            var hits = isKey ? held.TryGetValue(key, out var one) ? [one] : [] : byId[spec.Record].ToList();
            var typed = hits.Where(x => spec.Type == null || Checker.SigsOf(x.GetType())?.Contains(spec.Type) == true).ToList();
            var f = new Found { Spec = spec };
            if (spec.Type != null && !FindWhere.Types.Value.ContainsKey(spec.Type)) (f.Status, f.Note) = (SpecStatus.SpecError, $"there is no record type {spec.Type}");
            else if (typed.Count > 1) (f.Status, f.Note) = (SpecStatus.SpecError, $"{S(typed.Count, "record has", "records have")} this EditorID: name one by its FormKey ({string.Join(", ", typed.Select(x => x.FormKey).Order(ByKey))})");
            else if (typed.Count == 0 && !isKey && (spec.Record.Contains(':') || FindCommand.ConsoleId.IsMatch(spec.Record)))   // no EditorID that the plugin has
                (f.Status, f.Note) = (SpecStatus.SpecError, "this isn't a FormKey: give six hex digits, a colon and the plugin's file name, for example 000800:MyMod.esm");
            else if (typed.Count == 0)
            {
                var unsure = isKey ? hits.Count == 0 && (!whole || leftOut.Contains(key)) : !whole || leftOut.Count > 0;
                f.Status = unsure ? SpecStatus.NotChecked : SpecStatus.Missing;
                f.Note = hits.Count > 0 && !unsure ? $"the plugin has it as {string.Join(" and ", hits.Select(TypeOf).Distinct())}, not {spec.Type}"
                    : unsure ? "not found, but part of the plugin couldn't be read"
                    : $"the plugin has no record with this {(isKey ? "FormKey" : "EditorID")}";
            }
            else
            {
                f.Match = MatchOf(typed[0]);
                if (typed[0].IsDeleted) (f.Status, f.Note) = (SpecStatus.Different, "the plugin has it marked deleted");
                else if (FieldCompare.IsPartial(typed[0]) && !PartialForm.IsKnown(typed[0]))
                    (f.Status, f.Note) = (SpecStatus.NotChecked, "the plugin has a partial form of it, and this record type isn't one of those known to have partial forms (cells, topics, locations, quests and worldspaces), so spec-check doesn't judge which fields it holds: look at the record in the Creation Kit");
                else if (FieldCompare.IsPartial(typed[0]) && CantRead(f.Match.Key) is { } master)
                    (f.Status, f.Note) = (SpecStatus.NotChecked, $"the plugin has a partial form of it, and the copy in {master}, which has the rest, can't be read");
            }
            return f;
        }

        // The first pass finds out which linked records' EditorIDs the comparison or the report needs, if any; reading
        // them can mean reading a master from end to end, so they are all read at once.
        var names = new Dictionary<FormKey, string?>();
        var needed = new HashSet<FormKey>();
        string? NameOf(FormKey k) { if (names.TryGetValue(k, out var n)) return n; needed.Add(k); return null; }
        var places = new SpecPlaces(order, p => found.Where(f => f.Match?.Copies.Exists(c => ReferenceEquals(c.Plugin, p)) == true).Select(f => f.Match!.Key).Distinct().ToList());
        List<SpecRecordRow> Rows() => found.Select(f => RowOf(f, NameOf, places)).ToList();
        r.Records = Rows();
        while (needed.Count > 0)   // an entry picked by a name may lead to more links
        {
            var now = needed.ToHashSet();
            needed.Clear();
            foreach (var k in now)
            {
                names[k] = null;
                if (CantRead(k) is { } master) r.NotChecked.Add($"the EditorID of {k}, a record of {master} that can't be read");
            }
            foreach (var m in FindCommand.Copies(now, [], order, r.NotChecked)) names[m.Key] = PartialForm.EditorId(m.Copies);
            r.Records = Rows();
        }
        r.NotChecked = r.NotChecked.Distinct().ToList();
        r.Notes.AddRange(found.Zip(r.Records, InDoubt).SelectMany(x => x).Distinct());

        var named = found.Where(f => f.Match != null).Select(f => f.Match!.Key).ToHashSet();
        r.Others = held.Values.Where(x => !named.Contains(x.FormKey)).Select(x => new SpecOtherRow(x.FormKey, Id(x), TypeOf(x)))
            .OrderBy(o => o.Type, StringComparer.Ordinal).ThenBy(o => o.Key, ByKey).ToList();
        return r;
    }

    static readonly Comparer<FormKey> ByKey = Comparer<FormKey>.Create((a, b) => StringComparer.Ordinal.Compare(a.ToString(), b.ToString()));

    static string TypeOf(IMajorRecordGetter r) => Checker.SigOf(r) ?? Analyzer.TypeShort(r.GetType());

    static string Why(Exception e) => $"{(e.InnerException ?? e).GetType().Name}: {SafeText.OneLine((e.InnerException ?? e).Message.Split('\n')[0])}";

    static SpecRecordRow RowOf(Found f, Func<FormKey, string?> nameOf, SpecPlaces places)
    {
        if (f.Match is not { } m) return new(f.Spec.Record, f.Status, f.Note, null, null, null, []);
        var rec = m.Winner.Rec;
        // a text without its string table reads empty; a partial form's may be a master's
        var localized = m.Copies.Any(c => (Convert.ToInt64(c.Plugin.Mod.ModHeader.Flags) & 0x80) != 0);
        var rows = f.Note != null ? [] : f.Spec.Fields.Select(x => CheckField(x, m, nameOf, localized, places)).ToList();
        var status = f.Status;
        foreach (var worse in new[] { SpecStatus.Different, SpecStatus.NotChecked, SpecStatus.SpecError })
            if (rows.Any(x => x.Status == worse)) status = worse;
        return new(f.Spec.Record, status, f.Note, m.Key, PartialForm.EditorId(m.Copies), TypeOf(rec), rows);
    }

    /// <summary>The notes for the partial copies of a quest, cell or topic that a compared field's value comes from, the plugin's own or one before
    /// it: official plugins have such copies, and they change nothing, so they don't show whether the game reads them. None for any other record.</summary>
    static IEnumerable<string> InDoubt(Found f, SpecRecordRow row)
    {
        if (f.Match is not { } m || (m.Winner.Rec is IQuestGetter ? "quest" : m.Winner.Rec is ICellGetter ? "cell" : m.Winner.Rec is IDialogTopicGetter ? "topic" : null) is not { } what) yield break;
        var props = FieldCompare.Fields(m.Winner.Rec.GetType());
        int? From(string field)
        {
            // the record's header is always its own
            if (props.First(p => Is(p, field.Split('.', '[')[0])) is not { Name: not ("MajorRecordFlagsRaw" or "IsDeleted") } top) return null;
            var at = PartialForm.Value(m.Copies, top).From;
            return FieldCompare.IsPartial(m.Copies[at].Rec) && PartialForm.Holds(m.Copies[at].Rec, top) == true ? at : null;
        }
        foreach (var copy in row.Fields.Where(x => x.Status is SpecStatus.Matching or SpecStatus.Different).Select(x => x.Field).GroupBy(From).Where(g => g.Key != null).OrderByDescending(g => g.Key))
            yield return $"{Name(row)} {(copy.Key == m.Copies.Count - 1 ? "is a partial copy of a" : $"has, in {m.Copies[copy.Key!.Value].Plugin.FileName}, a partial copy of the")} {what}, and it isn't proven that the game reads such a copy. " +
                $"If it doesn't, the game uses the earlier copy's value for {string.Join(", ", copy)}" +
                // the one thing that is known: a mod built with a full and with a partial copy of one quest, played on 2026-12-25
                (what == "quest" && copy.Any(x => x.Contains(".Properties", StringComparison.OrdinalIgnoreCase)) ? ". In an in-game test the game didn't use a script property's value from such a quest" : "");
    }

    // ---- reaching a field ----

    /// <summary>One part of a path: a member's name, and which entries of its list are meant: Index, or the entries whose
    /// Member has the value Value. All of them when neither is set.</summary>
    sealed record Part(string Name, int? Index, string[]? Member, string? Value)
    {
        /// <summary>Set by PathOf: the member is a list.</summary>
        public bool List { get; init; }
        /// <summary>Set by PathOf: the member is one value, in at least one kind of what holds it.</summary>
        public bool Single { get; init; }
        public bool Picks => Index != null || Member != null;
        /// <summary>The name as the spec has it and the report shows it; Name is Mutagen's once PathOf has read the path (Misread.NameOf).</summary>
        public string Shown { get; init; } = Name;
        public string Text => Shown + (Index != null ? $"[{Index}]" : Member != null ? $"[{MemberShown}={Value}]" : "");
        /// <summary>Member as the report shows it; Member has Mutagen's names once PathOf has read the path.</summary>
        public string? MemberShown { get; init; } = Member == null ? null : string.Join(".", Member);
    }

    // a picked value ends at the bracket that ends the part
    static readonly Regex PartText = new(@"\G(?:^|\.)(?<name>[A-Za-z0-9_]+)(?:\[(?:(?<index>[0-9]{1,6})|(?<member>[A-Za-z0-9_.]+)=(?<value>.*?))\])?(?=\.|\z)", RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>Reads a path and checks it against the record's class. Null with the reason when a part of it doesn't
    /// exist. FindWhere.Check can't do this alone: it doesn't know the parts that only some kinds of an entry have, such as
    /// the value of a script property.</summary>
    static List<Part>? PathOf(string path, FindCommand.Match m, out string? why)
    {
        var parts = new List<Part>();
        var end = 0;
        foreach (Match x in PartText.Matches(path))
        {
            parts.Add(new(x.Groups["name"].Value, x.Groups["index"].Success ? int.Parse(x.Groups["index"].Value, CultureInfo.InvariantCulture) : null,
                x.Groups["member"].Success ? x.Groups["member"].Value.Split('.') : null, x.Groups["value"].Success ? x.Groups["value"].Value : null));
            end = x.Index + x.Length;
        }
        why = parts.Count == 0 || end != path.Length ? $"\"{path}\" isn't a field name: write Field, Field.Part, Field[0].Part or Field[Part=value].Part" : null;
        if (why != null) return null;
        var rec = PartialForm.ClassOf(m.Copies);
        var props = FieldCompare.Fields(rec).Where(p => !DeepCompare.IsPadding(rec, p.Name)).ToList();
        if (!props.Any(p => Is(p, parts[0].Name)))
        {
            var top = new FindWhere.Filter { Text = path, Path = [parts[0].Name], Op = FindWhere.Op.Exists, OpText = "" };
            why = FindWhere.Check(m.Type, [top], "a spec") ?? $"this kind of {m.Type} record has no {parts[0].Shown}";
            return null;
        }
        for (int i = 0; i < parts.Count; i++)
        {
            var here = string.Join(".", parts.Take(i).Select(p => p.Text));
            if (Step(ref props, parts[i].Name, here, out var list, out var single, ref why) is not { } name) return null;
            parts[i] = parts[i] with { Name = name.Name, Shown = Misread.NameOf(name), List = list, Single = single };
            if (!parts[i].Picks) continue;
            if (!list) { why = $"{(here.Length > 0 ? here + "." : "")}{parts[i].Shown} isn't a list, so \"{parts[i].Text}\" can't pick an entry"; return null; }
            if (parts[i].Member is not { } member) continue;
            var inside = props;
            var shown = new List<string>();
            for (int k = 0; k < member.Length; k++)
            {
                if (Step(ref inside, member[k], string.Join(".", parts.Take(i + 1).Select(p => p.Shown).Concat(shown)), out _, out _, ref why) is not { } known) return null;
                member[k] = known.Name;
                shown.Add(Misread.NameOf(known));
            }
            parts[i] = parts[i] with { MemberShown = string.Join(".", shown) };
        }
        return parts;
    }

    static bool Is(PropertyInfo p, string name) => Misread.Is(p, name);

    /// <summary>One part down: props becomes the parts of that member, or of its entries when it is a list. Returns the
    /// member, or null with the reason.</summary>
    static PropertyInfo? Step(ref List<PropertyInfo> props, string name, string of, out bool list, out bool single, ref string? why)
    {
        // several kinds of an entry can have a part of one name (a script property's Data is a number, a text, a list)
        var hits = props.Where(p => Is(p, name)).ToList();
        list = hits.Any(p => IsListType(p.PropertyType));
        single = hits.Any(p => !IsListType(p.PropertyType) && PartsOf(p.PropertyType).Count == 0);
        if (hits.Count == 0)
        {
            why = props.Count == 0 ? $"{of} is a single value and has no parts" : Misread.NoSuchField(props, name)
                ?? $"{of} has no part \"{name}\". Its parts: {string.Join(", ", props.Select(Misread.NameOf).Distinct().Order(StringComparer.OrdinalIgnoreCase))}";
            return null;
        }
        props = hits.Select(p => p.PropertyType).Select(t => IsListType(t) ? EntryType(t) : t).Distinct().SelectMany(PartsOf).ToList();
        return hits[0];
    }

    static Type EntryType(Type declared)
    {
        var t = Bare(declared);
        return (t.IsArray ? t.GetElementType() : t.IsGenericType ? t.GetGenericArguments().LastOrDefault() : null) ?? typeof(object);
    }

    static readonly Dictionary<Type, List<PropertyInfo>> PartCache = [];

    /// <summary>The parts of a declared type and of every class built on it; none for a single value.</summary>
    static List<PropertyInfo> PartsOf(Type t)
    {
        t = Bare(t);
        lock (PartCache)
        {
            if (PartCache.TryGetValue(t, out var known)) return known;
            var single = t.IsEnum || t.Namespace?.StartsWith("Mutagen") != true || typeof(ITranslatedStringGetter).IsAssignableFrom(t)
                || typeof(IFormLinkGetter).IsAssignableFrom(t) || typeof(IAssetLinkGetter).IsAssignableFrom(t) || typeof(IConditionGetter).IsAssignableFrom(t);
            return PartCache[t] = single ? [] : KindsOf(t).Prepend(t)
                .SelectMany(x => FieldCompare.NestedProperties(x).Where(p => !DeepCompare.IsPadding(x, p.Name))).DistinctBy(p => (p.Name, p.PropertyType)).ToList();
        }
    }

    /// <summary>The classes built on a declared type. Those of an object mod's or a template's property are generic, like the type.</summary>
    static IEnumerable<Type> KindsOf(Type t)
    {
        foreach (var x in t.Assembly.GetTypes().Where(x => x.IsClass && !x.IsAbstract && !x.Name.Contains("BinaryOverlay")))
        {
            var kind = x;
            if (x.IsGenericTypeDefinition)
            {
                if (!t.IsGenericType || x.GetGenericArguments().Length != t.GetGenericArguments().Length) continue;
                try { kind = x.MakeGenericType(t.GetGenericArguments()); }
                catch (ArgumentException) { continue; }   // a class for other arguments
            }
            if (t.IsAssignableFrom(kind)) yield return kind;
        }
    }

    /// <summary>What a path reaches. Many: a list, so Values are its entries. Lists: more than one list was reached, one in
    /// each entry of a list before it, and Values has the entries of all of them. Stop: why nothing could be reached.
    /// Note: what was left out.</summary>
    sealed record Reached(List<object?> Values, bool Many, string? Stop = null, string? Note = null, string? Lists = null);

    /// <summary>A value on the way. List: its class has a list there. Way: the names that lead to it, as PartialForm.LeftOut
    /// writes them. Copy: which of the record's copies the value is from.</summary>
    sealed record Node(object? Value, bool List, string Way, int Copy)
    {
        public bool IsList => Value == null ? List : SpecCheck.IsList(Value);
    }

    static bool IsList(object? v) => FindWhere.IsList(v);

    static Type Bare(Type t) => Nullable.GetUnderlyingType(t) ?? t;

    static bool IsListType(Type declared) => Bare(declared) is var t && t != typeof(string) && typeof(IEnumerable).IsAssignableFrom(t) && !typeof(ITranslatedStringGetter).IsAssignableFrom(t)
        && !typeof(IAssetLinkGetter).IsAssignableFrom(t) && !typeof(IFormLinkGetter).IsAssignableFrom(t) && !typeof(IEnumerable<byte>).IsAssignableFrom(t);

    /// <summary>A list entry; for a list that is looked up by a key (a package's Data), its value.</summary>
    static object? ValueOf(object? entry) =>
        entry?.GetType() is { IsGenericType: true } t && t.GetGenericTypeDefinition() == typeof(KeyValuePair<,>) ? t.GetProperty("Value")!.GetValue(entry) : entry;

    static PropertyInfo? Member(object x, string name) => FieldCompare.NestedProperties(x.GetType()).FirstOrDefault(p => p.Name == name);

    /// <summary>A member's value as the plugin holds it (Misread), with a link where Mutagen gives a link's number.</summary>
    static object? Get(PropertyInfo p, object x, SpecLinks links) => links.Member(x, p.Name, Misread.Get(p, x));

    /// <summary>The way to an entry. A male and female pair is a list to the spec, and PartialForm.LeftOut names its two parts.</summary>
    static string EntryWay(Node list, int at) => list.Way + (!FieldCompare.IsGendered(list.Value!.GetType()) ? $"[{at}]" : at == 0 ? ".Male" : ".Female");

    static string WayOf(string[] names) => string.Concat(names.Select((n, i) => i > 0 && n[0] != '[' ? "." + n : n));

    /// <summary>The parts that a partial copy leaves out of the field it holds, each with the nearest earlier copy that has the part: the game
    /// keeps that one's.</summary>
    static Dictionary<string, (int From, string[] Names)> LeftOut(FindCommand.Match m, PropertyInfo top, int at)
    {
        var left = new Dictionary<string, (int, string[])>();
        if (!FieldCompare.IsPartial(m.Copies[at].Rec)) return left;
        if (PartialForm.In(m.Copies[at].Rec, top) is not { } own) return left;
        var part = FieldCompare.Get(own, m.Copies[at].Rec);
        for (int i = at - 1; i >= 0 && PartialForm.Same(m.Copies[i].Rec, m.Copies[at].Rec); i--)
        {
            if (PartialForm.In(m.Copies[i].Rec, top) is { } old)
                foreach (var names in PartialForm.LeftOut(part, PartialForm.Part(m.Copies[i], old), top.Name)) left.TryAdd(WayOf(names), (i, names));
            if (!FieldCompare.IsPartial(m.Copies[i].Rec)) break;
        }
        return left;
    }

    /// <summary>Follows the path from the record. Unlike find --where's walk it keeps empty entries, so a list keeps its
    /// order and length, and it lets a read error through, so an unreadable value is never taken for an empty one. A pick is
    /// for a list: where the plugin has one value, there is nothing to pick.</summary>
    static Reached Reach(List<Part> path, FindCommand.Match m, Func<FormKey, string?> nameOf, bool localized, SpecPlaces places)
    {
        var top = FieldCompare.Fields(PartialForm.ClassOf(m.Copies)).First(p => p.Name == path[0].Name);
        var (value, from) = PartialForm.Value(m.Copies, top);
        value = Misread.Value(null, top.Name, value);
        value = LinksOf(from).Member(m.Copies[from].Rec, top.Name, value);
        var left = new Dictionary<int, Dictionary<string, (int From, string[] Names)>>();
        // a stored number is read by the master list of the plugin it is from (a partial form's field may be a master's)
        SpecLinks LinksOf(int copy) => new(m.Copies[copy].Plugin, m.Key, places);
        Node Made(object? v, bool list, string way, int copy)
        {
            if (!left.TryGetValue(copy, out var parts)) left[copy] = parts = LeftOut(m, top, copy);
            if (!parts.TryGetValue(way, out var old)) return new(v, list, way, copy);
            v = FieldCompare.Get(PartialForm.In(m.Copies[old.From].Rec, top)!, m.Copies[old.From].Rec);
            foreach (var n in old.Names.Skip(1))
                v = v == null ? null : n[0] == '[' ? ((IEnumerable)v).Cast<object?>().ElementAt(int.Parse(n[1..^1], CultureInfo.InvariantCulture)) : Get(Member(v, n)!, v, LinksOf(old.From));
            return new(v, list, way, old.From);
        }
        var now = new List<Node> { Made(value, IsListType(top.PropertyType), top.Name, from) };
        var many = false;
        string? note = null, several = null;
        for (int i = 0; i < path.Count; i++)
        {
            var before = string.Join(".", path.Take(i).Select(p => p.Text));
            var bare = before.Length > 0 ? $"{before}.{path[i].Shown}" : path[i].Shown;
            var name = string.Join(".", path.Take(i + 1).Select(p => p.Text));
            var open = new List<Node>();
            var (lists, lacking, entries) = (now.Count(n => n.IsList), 0, 0);
            if (path[i].Picks && now.Find(n => !n.IsList) is { } one)
                return new([], many, $"{bare} is {ShapeOf(one.Value)} here{(now.Count > 1 ? $", in {now.Count - lists} of {now.Count} places" : "")}, not a list, so there is no {path[i].Text}");
            foreach (var n in now)
            {
                if (!n.IsList) { open.Add(n); continue; }
                var all = n.Value == null ? [] : ((IEnumerable)n.Value).Cast<object?>().Select((x, k) => Made(LinksOf(n.Copy).Value(ValueOf(x)), false, EntryWay(n, k), n.Copy)).ToList();
                entries += all.Count;
                // an entry is picked from each list by itself
                var mine = path[i].Index is { } at ? all.Skip(at).Take(1).ToList() : path[i].Member != null ? all.Where(x => Picked(x.Value, path[i], nameOf, localized, LinksOf(x.Copy))).ToList() : all;
                if (path[i].Index != null && mine.Count == 0) lacking++;
                open.AddRange(mine);
            }
            open = open.Select(n => n.Value is IConditionGetter c ? n with { Value = new SpecCondition(c, LinksOf(n.Copy)) } : n).ToList();
            if (path[i].Picks && open.Count == 0) return new([], many, $"there is no {name}{(lists == 0 ? "" : lists == 1 ? $": the list has {S(entries, "entry", "entries")}" : $": none of the {lists} lists has it")}");
            if (lacking > 0) return new([], many, $"there is no {name} in {lacking} of the {lists} lists");
            if (!path[i].Picks && lists > 0)
            {
                many = true;
                if (now.Count > 1 && entries > 0) several = $"{bare} is {S(lists, "list", "lists")} in {now.Count} entries of {before}, and the spec has one list: pick the entry of {path[i - 1].Shown} that is meant, such as {path[i - 1].Shown}[0]";
            }
            many |= open.Count > 1;
            if (i == path.Count - 1) return new(open.Select(n => n.Value).ToList(), many, null, note, several);
            var part = path[i + 1].Name;
            now = [];
            var without = new List<object>();
            foreach (var n in open)
            {
                var way = $"{n.Way}.{part}";
                if (n.Value == null) now.Add(Made(null, path[i + 1].List, way, n.Copy));
                else if (Member(n.Value, part) is { } p) now.Add(Made(Get(p, n.Value, LinksOf(n.Copy)), IsListType(p.PropertyType), way, n.Copy));
                else without.Add(n.Value);
            }
            if (without.Count == 0) continue;
            var kinds = string.Join(", ", without.Select(x => Analyzer.TypeShort(x.GetType())).Distinct());
            if (now.Count == 0) return new([], many, $"{name} has no {path[i + 1].Shown} here ({kinds})");
            note = $"{S(without.Count, "entry", "entries")} of {name} without {path[i + 1].Shown} left out ({kinds})";
        }
        throw new InvalidOperationException("a path has at least one part");
    }

    /// <summary>What the plugin has, in the words of the report.</summary>
    static string ShapeOf(object? v) => IsList(v) ? "a list" : IsGroup(v) ? "a group of fields" : Blank(v) ? "one empty value" : "one value";

    const string NoTableText = "isn't in the plugin's string tables";

    /// <summary>A text that is only a number, which no string table has. An empty one is stored as number 0, and Mutagen gives that without a number.</summary>
    static bool NoTable(object? v) => v is ITranslatedStringGetter { String: null } and IOptionalStringsKeyGetter { StringsKey: not null };

    static bool Picked(object? x, Part p, Func<FormKey, string?> nameOf, bool localized, SpecLinks links)
    {
        foreach (var name in p.Member!)
        {
            if (x == null || Member(x, name) is not { } m) return false;
            x = Get(m, x, links);
        }
        if (localized && NoTable(x)) throw new InvalidDataException($"a {p.MemberShown} {NoTableText}");
        return Same(p.Value!, x, SpecIgnore.Nothing, false, nameOf);
    }

    // ---- comparing ----

    static SpecFieldRow CheckField(SpecField f, FindCommand.Match m, Func<FormKey, string?> nameOf, bool localized, SpecPlaces places)
    {
        SpecFieldRow Row(SpecStatus s, string? note, IReadOnlyList<string>? actual = null, IReadOnlyList<string>? notInPlugin = null, IReadOnlyList<string>? notInSpec = null) =>
            new(f.Path, s, f.Holds, f.Values, actual, notInPlugin ?? [], notInSpec ?? [], note);
        if (PathOf(f.Path, m, out var why) is not { } path) return Row(SpecStatus.SpecError, why);
        try
        {
            var got = Reach(path, m, nameOf, localized, places);
            if (got.Stop != null) return Row(SpecStatus.Different, got.Stop);
            var have = got.Values;
            if (f.WantsNothing && have.Any(IsGroup)) return Row(SpecStatus.Different, $"the spec has it empty, and the plugin has {(got.Many ? S(have.Count, "entry", "entries") : "something there")}");
            if (have.FirstOrDefault(IsGroup) is { } group && path[^1].Single && !IsList(group))
                return Row(SpecStatus.Different, $"the field is a group of fields here, and the spec has {Asked(f)}");
            if (have.FirstOrDefault(IsGroup) is { } parts)
                return Row(SpecStatus.SpecError, $"{f.Path} is {(IsList(parts) ? "a list of lists" : "a group of fields")}: name one of its parts" +
                    (IsList(parts) ? "" : $" ({string.Join(", ", FieldCompare.NestedProperties(parts.GetType()).Where(p => !DeepCompare.IsPadding(parts.GetType(), p.Name)).Select(Misread.NameOf))})"));
            if (localized && have.Any(NoTable)) return Row(SpecStatus.NotChecked, "its text " + NoTableText);
            string Shown(object? v) => Text(v, nameOf);
            string? And(string? say) => say == null ? got.Note : got.Note == null ? say : $"{say}; {got.Note}";

            if (!got.Many && have[0] is Enum e && IsFlags(e))
            {
                // a set of flags is one value and a list of names at once, so the spec may give either
                if (f.Values.All(string.IsNullOrWhiteSpace)) return Blank(e) ? Row(SpecStatus.Matching, null) : Row(SpecStatus.Different, "the spec has it empty", [Shown(e)]);
                ulong want = 0;
                foreach (var w in f.Values) { if (BitsOf(w, e.GetType()) is not { } b) return Row(SpecStatus.Different, Misread.NoSuchName(e.GetType(), w) ?? $"\"{SafeText.OneLine(w)}\" isn't one of its flags ({string.Join(", ", Enum.GetNames(e.GetType()))})", [Shown(e)]); want |= b; }
                return (f.Holds && want != 0 ? (Bits(e) & want) == want : Bits(e) == want) ? Row(SpecStatus.Matching, null) : Row(SpecStatus.Different, null, [Shown(e)]);
            }
            // one line of a table stands for one value and for a list with one entry
            if (!got.Many && (f.Listed || f.Holds)) return Row(SpecStatus.Different, And($"the field is {ShapeOf(have[0])} here, not a list, and the spec has {Asked(f)}"), have.Select(Shown).ToList());
            if (got.Many && !f.Listed && !f.Holds && !f.WantsNothing && !(f.Escaped && have.Count == 1))
                return Row(SpecStatus.Different, And($"the field is a list with {S(have.Count, "entry", "entries")} here, and the spec has one value"), have.Select(Shown).ToList());
            if (got.Lists != null && !f.Holds) return Row(SpecStatus.Different, And(got.Lists), have.Select(Shown).ToList());
            if (f.WantsNothing)
                return (got.Many ? have.Count == 0 : Blank(have[0])) ? Row(SpecStatus.Matching, got.Note) : Row(SpecStatus.Different, And("the spec has it empty"), have.Select(Shown).ToList());
            bool Equal(string want, object? v) => Same(want, v, f.Ignore, f.Escaped, nameOf);
            SpecFieldRow Match() => Row(SpecStatus.Matching, And(have.OfType<VoiceFile>().Where(x => x.Plugins.Count > 1).Select(Shown).Distinct().ToList() is { Count: > 0 } any
                ? $"the stored number doesn't say which plugin's file it is: {string.Join("; ", any)}" : null));
            if (!f.Holds && have.Count == f.Values.Count && f.Values.Zip(have).All(p => Equal(p.First, p.Second))) return Match();

            // each expected value takes one entry, so a value named twice must be there twice
            var rest = have.ToList();
            var lacking = new List<string>();
            foreach (var w in f.Values)
                if (rest.FindIndex(v => Equal(w, v)) is >= 0 and var at) rest.RemoveAt(at); else lacking.Add(w);
            if (f.Holds && lacking.Count == 0) return Match();
            var say = f.Values.SelectMany(w => have.OfType<Enum>().Select(e => Misread.NoSuchName(e.GetType(), w))).FirstOrDefault(x => x != null);
            if (say != null) { }
            else if (!f.Holds && lacking.Count + rest.Count == 0) say = "the same entries in another order";
            else if (!f.Holds && have.Count != f.Values.Count) say = $"{S(have.Count, "entry", "entries")}, and the spec has {f.Values.Count}";
            else if (f.Values.Any(w => have.Any(v => v is SpecCondition c && c.IsWithout(w.Trim(), nameOf)))) say = "find leaves out what stands in { } here: put it in the spec too";
            else if (f.Values.Any(w => have.Any(v => IsStoredNumber(w, v)))) say = "a number there names a record or a file, and depends on the order of the masters: give what the plugin has as the report shows it";
            else if (!got.Many && have[0] is IFormLinkGetter { IsNull: false } l && !FormKey.TryFactory(f.Values[0], out _) && nameOf(l.FormKey) == null) say = "the record it names has no EditorID in the plugins read";
            var lists = got.Many || f.Values.Count > 1;
            return Row(SpecStatus.Different, And(say), have.Select(Shown).ToList(),
                lists ? lacking : null, lists && !f.Holds ? rest.Select(Shown).ToList() : null);
        }
        catch (Exception x) when (x is LinkInDoubt or PartialInDoubt) { return Row(SpecStatus.NotChecked, x.Message); }
        catch (Exception x) when (Fatal.Recoverable(x)) { return Row(SpecStatus.NotChecked, $"it can't be read ({Why(x)})"); }
    }

    /// <summary>The spec has a stored number where the plugin names a record.</summary>
    static bool IsStoredNumber(string want, object? v) => v is IFormLinkGetter { IsNull: false } or VoiceFile && uint.TryParse(want.Trim(), out uint _)
        || v is SpecParts p && (uint.TryParse(want.Trim(), out uint _) || p.Is(want, (piece, _) => uint.TryParse(piece, out uint _), s => s));

    /// <summary>What the spec asks for, in the words of the report.</summary>
    static string Asked(SpecField f) => f.Holds ? "entries that a list must hold" : f.Listed ? $"a list with {S(f.Values.Count, "entry", "entries")}" : "one value";

    static bool IsFlags(Enum e) => e.GetType().IsDefined(typeof(FlagsAttribute), false);

    static ulong Bits(Enum e) => FindWhere.Bits(e);

    /// <summary>The bits a text names: names, numbers and 0x numbers separated by commas; null when one of them is
    /// neither. An empty text is 0.</summary>
    internal static ulong? BitsOf(string want, Type names)
    {
        ulong bits = 0;
        foreach (var w in want.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (Enum.GetNames(names).FirstOrDefault(n => n.Equals(w, StringComparison.OrdinalIgnoreCase)) is { } name) bits |= Bits((Enum)Enum.Parse(names, name));
            else if (w.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && ulong.TryParse(w[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex)) bits |= hex;
            else if (ulong.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) bits |= n;
            else if (long.TryParse(w, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var below)) bits |= unchecked((ulong)below) & FindWhere.AllBits(names);
            else return null;
        }
        return bits;
    }

    /// <summary>An object with parts, or a list, where a single value is needed.</summary>
    static bool IsGroup(object? v) => v is not (null or SpecCondition or SpecParts or VoiceFile) && FindTree.LeafText(v, null, out var empty) == null && !empty;

    /// <summary>No value: 0 and false are values.</summary>
    static bool Blank(object? v) => v switch
    {
        null => true,
        string s => s.Length == 0,
        ITranslatedStringGetter t => string.IsNullOrEmpty(t.String),
        IAssetLinkGetter a => string.IsNullOrEmpty(a.GivenPath),
        IFormLinkGetter l => l.IsNull,
        IEnumerable<byte> b => !b.Any(),
        Enum e => IsFlags(e) && Bits(e) == 0 && Enum.GetName(e.GetType(), e) is null or "None",   // number 0 can be a type with a name (a spell's)
        _ => false,
    };

    static readonly Regex Linked = new(@"\A(?:(?<id>.*\S)\s*)?\[(?<key>[0-9A-Fa-f]{6}:[^\]]+)\]\z", RegexOptions.CultureInvariant);

    static bool Same(string want, object? v, SpecIgnore ignore, bool escaped, Func<FormKey, string?> nameOf)
    {
        if (Blank(v) || want.Length == 0) return Blank(v) && want.Length == 0;
        const NumberStyles Number = NumberStyles.Float;
        var inv = CultureInfo.InvariantCulture;
        switch (v)
        {
            case ITranslatedStringGetter t: return SameText(want, t.String!, ignore, escaped);
            case string s: return SameText(want, s, ignore, escaped);
            case IAssetLinkGetter a: return SameText(want, a.GivenPath, ignore, escaped);
            case IFormLinkGetter l: return SameLink(want, l.FormKey, nameOf);
            case VoiceFile f: return SameFile(want.Trim(), f);
            case SpecParts p: return p.Is(ignore == SpecIgnore.Nothing ? want : Plain(want, ignore, escaped), (piece, k) => SameLink(piece, k, nameOf), PlainPart);
            case SpecCondition c: return c.Is(want.Trim(), nameOf);
            case bool b: return string.Equals(want.Trim(), b ? "true" : "false", StringComparison.OrdinalIgnoreCase);
            case Enum e: return (IsFlags(e) || want.Trim().Length > 0 && !want.Contains(',')) && BitsOf(want, e.GetType()) == Bits(e);   // one name, or a set of flags
            case float x: return float.TryParse(want, Number, inv, out var fl) && fl.Equals(x);
            case double x: return double.TryParse(want, Number, inv, out var d) && d.Equals(x);
            case Noggog.Percent p when want.TrimEnd().EndsWith('%'):   // find prints whole percents
                return decimal.TryParse(want.TrimEnd().TrimEnd('%'), Number, inv, out var whole) && ((float)(whole / 100)).Equals((float)p.Value);
            case Noggog.Percent p: return float.TryParse(want, Number, inv, out var part) && part.Equals((float)p.Value);
            case sbyte or byte or short or ushort or int or uint or long or ulong or decimal:
                return decimal.TryParse(want, Number, inv, out var n) && n == Convert.ToDecimal(v, inv);
            case IEnumerable<byte> bytes: return string.Equals(want.Replace(" ", ""), Convert.ToHexString(bytes.ToArray()), StringComparison.OrdinalIgnoreCase);
            case Noggog.P2Float or Noggog.P3Float:
                var parts = want.Split(',');
                var stored = Numbers(v);
                return parts.Length == stored.Length && parts.Zip(stored).All(p => float.TryParse(p.First, Number, inv, out var one) && one.Equals(p.Second));
            case TimeOnly time: return TimeOnly.TryParse(want, inv, out var at) && at == time;
            default: return want.Trim() == Text(v, nameOf);
        }
        string PlainPart(string s) => ignore == SpecIgnore.Nothing ? escaped ? SafeText.OneLine(s) : s : Plain(s, ignore, false);
    }

    /// <summary>A line's voice file as the report shows it: its number, and the plugin. FE and FD don't say which light or medium plugin, so
    /// there any one that it can be will do, or all of them.</summary>
    static bool SameFile(string want, VoiceFile file)
    {
        if (want.Length < 8 || want[6] != ':' || !uint.TryParse(want[..6], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number) || number != file.File) return false;
        return file.Plugins.Contains(want[7..], StringComparer.OrdinalIgnoreCase)
            || new HashSet<string>(want[7..].Split(" or "), StringComparer.OrdinalIgnoreCase).SetEquals(file.Plugins);
    }

    static bool SameLink(string want, FormKey link, Func<FormKey, string?> nameOf)
    {
        want = want.Trim();
        if (FormKey.TryFactory(want, out var key)) return key == link;
        if (Linked.Match(want) is { Success: true } m)   // as find prints a link; when both are given, both must fit
            return FormKey.TryFactory(m.Groups["key"].Value, out var k) && k == link
                   && (!m.Groups["id"].Success || string.Equals(m.Groups["id"].Value, nameOf(k), StringComparison.OrdinalIgnoreCase));
        return string.Equals(want, nameOf(link), StringComparison.OrdinalIgnoreCase);
    }

    static float[] Numbers(object v) => v switch { Noggog.P2Float p => [p.X, p.Y], Noggog.P3Float p => [p.X, p.Y, p.Z], _ => [] };

    static bool SameText(string want, string have, SpecIgnore ignore, bool escaped)
    {
        // in a table a line break is written \n; the plugin's text is put in that form too, so a path such as
        // Meshes\new.nif is never taken for one with a line break
        if (ignore == SpecIgnore.Nothing) return want == have || escaped && want == SafeText.OneLine(have);
        return Plain(want, ignore, escaped) == Plain(have, ignore, escaped);
    }

    static string Plain(string s, SpecIgnore ignore, bool escaped)
    {
        if (escaped) s = s.Replace("\\r", "\r").Replace("\\n", "\n").Replace("\\t", "\t");
        return ignore.HasFlag(SpecIgnore.WhiteSpace) ? Regex.Replace(s, @"\s+", " ").Trim(' ') : Regex.Replace(s.Trim('\r', '\n'), @"[\r\n]+", " ");
    }

    /// <summary>A value as the report shows it, uncut. It is escaped only when it is printed.</summary>
    static string Text(object? v, Func<FormKey, string?> nameOf) => v switch
    {
        _ when Blank(v) => "",
        ITranslatedStringGetter t => t.String!,
        string s => s,
        IAssetLinkGetter a => a.GivenPath,
        IFormLinkGetter l => Link(l, nameOf),
        VoiceFile f => f.ToString(),
        SpecParts p => p.Text(k => Link(new FormLink<IStarfieldMajorRecordGetter>(k), nameOf)),
        SpecCondition c => c.Text(x => Link(x, nameOf)),
        bool b => b ? "true" : "false",
        Enum e => FindWhere.EnumText(e),
        Noggog.Percent p => ((float)p.Value).ToString(CultureInfo.InvariantCulture),
        IEnumerable<byte> bytes => Convert.ToHexString(bytes.ToArray()),
        Noggog.P2Float or Noggog.P3Float => string.Join(", ", Numbers(v).Select(x => x.ToString(CultureInfo.InvariantCulture))),
        TimeOnly time => time.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        _ => FindTree.LeafText(v, x => Link(x, nameOf), out _) ?? "",
    };

    static string Link(IFormLinkGetter l, Func<FormKey, string?> nameOf) => nameOf(l.FormKey) is { Length: > 0 } id ? $"{id} [{l.FormKey}]" : $"[{l.FormKey}]";

    // ---- output ----

    static string S(int n, string one, string many) => $"{n.ToString(CultureInfo.InvariantCulture)} {(n == 1 ? one : many)}";

    public static string Summary(SpecCheckResult r)
    {
        var parts = new List<string> { $"{r.Count(SpecStatus.Matching)} matching", $"{r.Count(SpecStatus.Different)} different", $"{r.Count(SpecStatus.Missing)} missing" };
        if (r.Count(SpecStatus.SpecError) is > 0 and var bad) parts.Add($"{bad} with an error in the spec");
        if (r.Count(SpecStatus.NotChecked) is > 0 and var un) parts.Add($"{un} not checked");
        return $"{S(r.Records.Count, "record", "records")} in the spec: {string.Join(", ", parts)}; {S(r.Others.Count, "other record", "other records")} in the plugin"
            + (r.NotChecked.Count > 0 ? "; part of the plugins couldn't be read" : "");
    }

    const int EntriesShown = 5, TextShown = 160;

    /// <summary>The report. What isn't right is always listed in full; max (0: no limit) is how many matching records and
    /// how many records outside the spec are listed.</summary>
    public static List<string> Lines(SpecCheckResult r, int max)
    {
        var o = new List<string> { $"{SafeText.OneLine(r.Plugin)} against {SafeText.OneLine(r.Source)}" };
        foreach (var n in r.Notes) o.Add("note: " + SafeText.OneLine(n));
        foreach (var n in r.NotChecked) o.Add("not checked: " + SafeText.OneLine(n));
        foreach (var (status, word) in new[] { (SpecStatus.SpecError, "ERROR IN THE SPEC"), (SpecStatus.NotChecked, "NOT CHECKED"), (SpecStatus.Missing, "MISSING"), (SpecStatus.Different, "DIFFERENT") })
            foreach (var rec in r.Records.Where(x => x.Status == status))
            {
                o.Add($"{word}: {Name(rec)}{(rec.Note != null ? ": " + SafeText.OneLine(rec.Note) : "")}");
                foreach (var f in rec.Fields.Where(f => f.Status != SpecStatus.Matching)) FieldLines(o, f);
                if (rec.Fields.Count(f => f.Status == SpecStatus.Matching) is > 0 and var ok) o.Add($"  {S(ok, "other field matches", "other fields match")}{Notes(rec)}");
            }
        void Capped<T>(string title, List<T> all, Func<T, string> line)
        {
            if (all.Count == 0) return;
            o.Add($"{title} ({all.Count}):");
            o.AddRange((max == 0 ? all : all.Take(max)).Select(x => "  " + line(x)));
            if (max > 0 && all.Count > max) o.Add($"  ... and {all.Count - max} more (--max 0 lists them all)");
        }
        Capped("matching", r.Records.Where(x => x.Status == SpecStatus.Matching).ToList(), x =>
            $"{Name(x)}: {(x.Fields.Count == 0 ? "the plugin has it, and the spec names no field" : S(x.Fields.Count, "field", "fields"))}{Notes(x)}");
        Capped($"in the plugin, not in the spec, {string.Join(", ", r.Others.GroupBy(x => x.Type).Select(g => $"{g.Key} {g.Count()}"))}", r.Others,
            x => $"{x.Type} {(string.IsNullOrEmpty(x.EditorId) ? "(no EditorID)" : SafeText.OneLine(x.EditorId))} [{x.Key}]");
        return o;
    }

    /// <summary>What there is to say about the fields that match.</summary>
    static string Notes(SpecRecordRow r) => string.Concat(r.Fields.Where(f => f.Status == SpecStatus.Matching && f.Note != null).Select(f => $"; {SafeText.OneLine(f.Field)}: {SafeText.OneLine(f.Note)}"));

    static string Name(SpecRecordRow r) => r.Key == null ? SafeText.OneLine(r.Record) : $"{r.Type} {(string.IsNullOrEmpty(r.EditorId) ? "(no EditorID)" : SafeText.OneLine(r.EditorId))} [{r.Key}]";

    static void FieldLines(List<string> o, SpecFieldRow f)
    {
        var name = SafeText.OneLine(f.Field);
        if (f.Status != SpecStatus.Different || f.Actual == null) { o.Add($"  {name}: {SafeText.OneLine(f.Note)}"); return; }
        if (f.NotInPlugin.Count + f.NotInSpec.Count > 0 || f.Expected.Count > 1 || f.Actual.Count != 1)
        {
            o.Add($"  {name}:{(f.Note != null ? " " + SafeText.OneLine(f.Note) : "")}");
            if (f.NotInPlugin.Count + f.NotInSpec.Count == 0) { o.Add($"    spec:   {Entries(f.Expected)}"); o.Add($"    plugin: {Entries(f.Actual)}"); }
            if (f.NotInPlugin.Count > 0) o.Add($"    not in the plugin: {Entries(f.NotInPlugin)}");
            if (f.NotInSpec.Count > 0) o.Add($"    not in the spec: {Entries(f.NotInSpec)}");
            return;
        }
        var (want, have) = (f.Expected.Count == 0 ? "" : f.Expected[0], f.Actual[0]);
        var at = 0;
        while (at < want.Length && at < have.Length && want[at] == have[at]) at++;
        var from = Math.Max(want.Length, have.Length) <= TextShown ? 0 : Math.Max(0, at - 40);
        o.Add($"  {name}:{(f.Holds ? " must hold the spec's" : "")}{(f.Note != null ? (f.Holds ? "; " : " ") + SafeText.OneLine(f.Note) : "")}{(from > 0 || Math.Max(want.Length, have.Length) > TextShown ? $" first difference at character {at + 1} (--json shows both texts whole)" : "")}");
        o.Add($"    spec:   {Cut(want, from)}");
        o.Add($"    plugin: {Cut(have, from)}");
    }

    static string Cut(string s, int from) => s.Length == 0 ? "(empty)" : from >= s.Length ? "(ends before this)"
        : (from > 0 ? "..." : "") + SafeText.OneLine(s.Substring(from, Math.Min(TextShown, s.Length - from))) + (s.Length - from > TextShown ? "..." : "");

    static string Entries(IReadOnlyList<string> all) => all.Count == 0 ? "(empty)"
        : string.Join("; ", all.Take(EntriesShown).Select(x => Cut(x, 0))) + (all.Count > EntriesShown ? $"; ... and {all.Count - EntriesShown} more (--json lists them all)" : "");

    static string Word(SpecStatus s) => s switch
    {
        SpecStatus.Matching => "matching", SpecStatus.Different => "different", SpecStatus.Missing => "missing", SpecStatus.SpecError => "spec error", _ => "not checked",
    };

    public static JsonObject Json(SpecCheckResult r)
    {
        static JsonArray Texts(IEnumerable<string> x) => new(x.Select(t => (JsonNode)t).ToArray());
        return new JsonObject
        {
            ["plugin"] = r.Plugin,
            ["spec"] = r.Source,
            ["records"] = new JsonArray(r.Records.Select(x => (JsonNode)new JsonObject
            {
                ["record"] = x.Record,
                ["status"] = Word(x.Status),
                ["note"] = x.Note,
                ["formKey"] = x.Key?.ToString(),
                ["editorId"] = x.EditorId,
                ["type"] = x.Type,
                ["fields"] = new JsonArray(x.Fields.Select(f => (JsonNode)new JsonObject
                {
                    ["field"] = f.Field,
                    ["status"] = Word(f.Status),
                    ["compare"] = f.Holds ? "holds" : "is",
                    ["expected"] = Texts(f.Expected),
                    ["actual"] = f.Actual == null ? null : Texts(f.Actual),
                    ["notInPlugin"] = Texts(f.NotInPlugin),
                    ["notInSpec"] = Texts(f.NotInSpec),
                    ["note"] = f.Note,
                }).ToArray()),
            }).ToArray()),
            ["others"] = new JsonArray(r.Others.Select(x => (JsonNode)new JsonObject { ["formKey"] = x.Key.ToString(), ["editorId"] = x.EditorId, ["type"] = x.Type }).ToArray()),
            ["matching"] = r.Count(SpecStatus.Matching),
            ["different"] = r.Count(SpecStatus.Different),
            ["missing"] = r.Count(SpecStatus.Missing),
            ["specErrors"] = r.Count(SpecStatus.SpecError),
            ["recordsNotChecked"] = r.Count(SpecStatus.NotChecked),
            ["notChecked"] = Texts(r.NotChecked),
            ["notes"] = Texts(r.Notes),
        };
    }
}
