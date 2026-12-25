// sf-mod-check find over many records in one run (catalog M1-9): a list of records from a file or standard input
// (--from), or every record whose EditorID matches a pattern (--editorid-match with --full). The plugins are loaded once
// and their EditorIDs read once; each record is then filled, written and let go before the next, so a long list doesn't
// fill the memory. This file finds the records and writes the list; the caller passes find's own way to fill and print
// one record, so a record looks the same here as in a single find.
// A record named twice is written once, and the repeat is listed at the end. An EditorID that several records share
// writes them all. With JSON the output is one object, as a single find's, whose "matches" are written one at a time.
// Exit 0 = every name was found, 1 = at least one wasn't, 2 = a record couldn't be read (or the run couldn't start).
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One line of the list: Text as written, and one of an EditorID, a FormKey or a console FormID.</summary>
internal sealed record BatchEntry(int Line, string Text, string? EditorId, FormKey? Key, uint? FormId);

/// <summary>What to find: Entries (a list), or Pattern (every record whose winning EditorID matches it), never both.</summary>
internal sealed record FindBatchSettings(LoadOrderSetup Lo, string? Type)
{
    /// <summary>The list, and where it came from ("records.txt" or "standard input").</summary>
    public List<BatchEntry>? Entries { get; init; }
    public string? ListName { get; init; }
    public Regex? Pattern { get; init; }
    public string? PatternText { get; init; }
    /// <summary>With Pattern: list at most this many records (0 = all), and only those that one of these plugins holds
    /// (null = any plugin).</summary>
    public int Max { get; init; }
    public IReadOnlyCollection<string>? HeldBy { get; init; }
}

/// <summary>One record to write, and the lines of the list that name it.</summary>
internal sealed record BatchItem(FindCommand.Match Match, List<BatchEntry> Requests);

internal sealed class FindBatchResult(FindBatchSettings settings)
{
    public FindBatchSettings Settings { get; } = settings;
    public List<BatchItem> Items = new();
    /// <summary>The different names in the list (a repeated name counts once).</summary>
    public int Names;
    /// <summary>With Pattern: every match, listed or past Max.</summary>
    public int Total;
    public List<(BatchEntry Entry, string Why)> NotFound = new();
    /// <summary>Lines whose records an earlier line already named.</summary>
    public List<(BatchEntry Entry, int FirstLine)> Repeats = new();
    public List<(BatchEntry Entry, int Records)> Shared = new();
    /// <summary>Plugins that couldn't be read in full.</summary>
    public List<string> Unread = new();
    /// <summary>Records that were found but couldn't be read (set while they are written).</summary>
    public List<(FormKey Key, string Why)> NotRead = new();
    /// <summary>Why the search or the JSON output stopped before its end, or null.</summary>
    public string? Problem;

    public int ExitCode => Problem != null || NotRead.Count > 0 ? 2 : NotFound.Count > 0 || Items.Count == 0 ? 1 : 0;
}

internal static class FindBatch
{
    /// <summary>The lines of a list that a refusal names at most.</summary>
    const int MaxProblemLines = 20;

    // ---- the list ----

    /// <summary>Reads the list from a file, or from standard input when from is "-". Null with the message and the RESULT
    /// line's short reason when it can't be used; nothing is looked up then.</summary>
    public static List<BatchEntry>? Load(string from, Func<Stream> stdin, bool pluginMode, out string message, out string why)
    {
        message = why = "";
        var name = ListName(from);
        try
        {
            using var reader = new StreamReader(from == "-" ? stdin() : File.OpenRead(from), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var entries = Read(reader, pluginMode, out var problems);
            if (problems.Count > 0)
            {
                why = $"{problems.Count} line{(problems.Count == 1 ? "" : "s")} of the --from list can't be used";
                message = $"{name} has {problems.Count} line{(problems.Count == 1 ? "" : "s")} that can't be used, so nothing was looked up:\n" +
                          string.Join("\n", problems.Take(MaxProblemLines).Select(p => "  " + p)) +
                          (problems.Count > MaxProblemLines ? $"\n  ... and {problems.Count - MaxProblemLines} more" : "");
                return null;
            }
            if (entries.Count > 0) return entries;
            why = "the --from list names no record";
            message = $"{name} names no record: give one EditorID, FormKey (01295A:Starfield.esm) or console FormID (0001295A) per line.";
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            why = "the --from list can't be read";
            message = $"can't read {name}: {SafeText.OneLine(e.Message)} Give --from a text file with one record per line, or - for standard input.";
            return null;
        }
    }

    public static string ListName(string from) => from == "-" ? "standard input" : SafeText.OneLine(Path.GetFileName(from));

    /// <summary>One record per line, in the forms find takes. A blank line is skipped, and so is a comment: # at the start
    /// of a line or after a space, to the line's end.</summary>
    internal static List<BatchEntry> Read(TextReader reader, bool pluginMode, out List<string> problems)
    {
        var entries = new List<BatchEntry>();
        problems = new();
        for (int n = 1; reader.ReadLine() is { } raw; n++)
        {
            if (raw.Contains('\0'))
            {
                problems.Add($"line {n}: this isn't a text file (to read a plugin, give it with --plugin)");
                break;
            }
            var text = Comment.Replace(raw, "").Trim();
            if (text.Length == 0) continue;
            var shown = SafeText.OneLine(text);
            if (FindCommand.EmptyForcedEditorId(text)) problems.Add($"line {n}: {shown} {FindCommand.EmptyEditorIdText}");
            else if (FindCommand.ForcedEditorId(text) is { } eid) entries.Add(new(n, text, eid, null, null));
            else if (FindCommand.ConsoleId.IsMatch(text))
            {
                if (pluginMode)
                    problems.Add($"line {n}: {shown} is a console FormID, which depends on the game's whole load order: give the FormKey or the EditorID, or leave out --plugin");
                else entries.Add(new(n, text, null, null, uint.Parse(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            }
            else if (!text.Contains(':')) entries.Add(new(n, text, text, null, null));
            else if (FormKey.TryFactory(text, out var key)) entries.Add(new(n, text, null, key, null));
            // a plugin's file name can hold " #", so a FormKey that the comment rule cut short is read whole
            else if (FormKey.TryFactory(raw.Trim(), out key)) entries.Add(new(n, raw.Trim(), null, key, null));
            else problems.Add($"line {n}: {shown} isn't a FormKey: give six hex digits, a colon and the plugin's file name, for example 01295A:Starfield.esm");
        }
        return entries;
    }

    static readonly Regex Comment = new(@"(^|\s)#.*\z", RegexOptions.CultureInvariant);

    // ---- the search ----

    /// <summary>Finds the records; nothing is filled or written yet.</summary>
    public static FindBatchResult Find(FindBatchSettings s)
    {
        var r = new FindBatchResult(s);
        if (s.Pattern != null) ByPattern(r, s.Pattern);
        else ByList(r, s.Entries ?? []);
        r.Unread = r.Unread.Distinct(StringComparer.Ordinal).ToList();
        Log.Write($"find batch: {r.Items.Count} record(s) to write, {r.NotFound.Count} name(s) not found, {r.Repeats.Count} repeated, {r.Unread.Count} plugin(s) not read in full");
        return r;
    }

    /// <summary>One name of the list: what it asks for, and the records found for it.</summary>
    sealed class Ask(BatchEntry entry)
    {
        public readonly List<BatchEntry> Entries = [entry];
        public BatchEntry Entry => Entries[0];
        public FormKey? Key;
        public string? Why;
        public readonly HashSet<FormKey> Found = new();
        public readonly HashSet<string> OtherTypes = new(StringComparer.Ordinal);
    }

    static void ByList(FindBatchResult r, List<BatchEntry> entries)
    {
        var (lo, type) = (r.Settings.Lo, r.Settings.Type);
        var asks = new List<Ask>();
        var byEid = new Dictionary<string, Ask>(StringComparer.OrdinalIgnoreCase);
        var byKey = new Dictionary<FormKey, Ask>();
        var byBadId = new Dictionary<uint, Ask>();   // console FormIDs that name no place in this load order
        var fromId = ConsoleIds(lo.Plugins);
        foreach (var e in entries)
        {
            var ask = new Ask(e);
            if (e.EditorId == null) ask.Key = e.Key ?? fromId(e.FormId!.Value, out ask.Why);
            if (e.EditorId != null ? byEid.TryGetValue(e.EditorId, out var first)
                : ask.Key is { } at ? byKey.TryGetValue(at, out first) : byBadId.TryGetValue(e.FormId!.Value, out first))
            {
                first!.Entries.Add(e);
                r.Repeats.Add((e, first.Entry.Line));
                continue;
            }
            asks.Add(ask);
            if (e.EditorId != null) byEid[e.EditorId] = ask;
            else if (ask.Key is { } k) byKey[k] = ask;
            else byBadId[e.FormId!.Value] = ask;
        }
        r.Names = asks.Count;

        // every EditorID in one pass; the records asked for by FormKey are picked up on the way
        var known = new Dictionary<FormKey, List<(PluginInfo, IMajorRecordGetter)>>();
        if (byEid.Count > 0)
            EachRecord(r, (p, rec) =>
            {
                bool keep = byKey.ContainsKey(rec.FormKey);
                if (rec.EditorID is { } eid && byEid.TryGetValue(eid, out var ask))
                {
                    if (IsType(rec, type)) { ask.Found.Add(rec.FormKey); keep = true; }
                    else ask.OtherTypes.Add(TypeOf(rec));
                }
                if (keep) Keep(known, p, rec);
            });
        var all = FindCommand.Copies(byKey.Keys.Concat(asks.SelectMany(a => a.Found)).ToHashSet(), known, lo.Plugins, r.Unread);
        var order = all.Select((m, i) => (m, i)).ToDictionary(x => x.m.Key, x => x.i);

        var items = new Dictionary<FormKey, BatchItem>();
        foreach (var ask in asks)
        {
            if (ask.Key is { } k && order.TryGetValue(k, out var at))
            {
                if (IsType(all[at].Winner.Rec, type)) ask.Found.Add(k);
                else ask.OtherTypes.Add(all[at].Type);
            }
            var found = ask.Found.Where(order.ContainsKey).OrderBy(x => order[x]).ToList();
            if (found.Count == 0)
            {
                r.NotFound.Add((ask.Entry, ask.Why ?? NotFoundWhy(ask, lo, type)));
                continue;
            }
            if (found.Count > 1) r.Shared.Add((ask.Entry, found.Count));
            if (found.All(items.ContainsKey)) r.Repeats.Add((ask.Entry, items[found[0]].Requests[0].Line));   // the same record in another form
            foreach (var key in found)
            {
                if (!items.TryGetValue(key, out var item))
                {
                    items[key] = item = new(all[order[key]], new());
                    r.Items.Add(item);
                }
                item.Requests.AddRange(ask.Entries);
            }
        }
        r.Repeats = r.Repeats.OrderBy(x => x.Entry.Line).ToList();
        r.Total = r.Items.Count;
    }

    static string NotFoundWhy(Ask ask, LoadOrderSetup lo, string? type)
    {
        if (ask.OtherTypes.Count > 0) return $"found only as {string.Join(", ", ask.OtherTypes.Order(StringComparer.Ordinal))}, not {type}";
        if (ask.Key is not { } k) return "no record has this EditorID";
        return lo.Plugins.Any(p => p.FileName.Equals(k.ModKey.FileName, StringComparison.OrdinalIgnoreCase))
            ? "no plugin holds this record" : $"{SafeText.OneLine(k.ModKey.FileName.String)} isn't in this load order";
    }

    /// <summary>FindCommand.FromConsoleId reads every plugin's header, so it is asked once per place in the load order: the
    /// digits below the place are the record's own.</summary>
    static ConsoleIdReader ConsoleIds(List<PluginInfo> plugins)
    {
        var places = new Dictionary<uint, (FormKey? Key, string? Why)>();
        return (uint fid, out string? why) =>
        {
            uint own = (fid >> 24) switch { 0xFE => 0xFFF, 0xFD => 0xFFFF, _ => 0xFFFFFF };
            if (!places.TryGetValue(fid & ~own, out var at))
            {
                var key = FindCommand.FromConsoleId(fid, plugins, out var no);
                places[fid & ~own] = at = (key, no);
            }
            why = at.Why;
            return at.Key is { } k ? new FormKey(k.ModKey, fid & own) : null;
        };
    }

    delegate FormKey? ConsoleIdReader(uint fid, out string? why);

    /// <summary>Every record whose winning EditorID matches, as find --editorid-match lists them: a partial form without an
    /// EditorID keeps the earlier copy's, and a record its winner deletes is left out.</summary>
    static void ByPattern(FindBatchResult r, Regex pattern)
    {
        var s = r.Settings;
        try
        {
            var known = new Dictionary<FormKey, List<(PluginInfo, IMajorRecordGetter)>>();
            EachRecord(r, (p, rec) =>
            {
                if (rec.EditorID is { Length: > 0 } eid && pattern.IsMatch(eid)) Keep(known, p, rec);
            });
            var matches = FindCommand.Copies(known.Keys.ToHashSet(), known, s.Lo.Plugins, r.Unread)
                .Where(m => !m.Winner.Rec.IsDeleted && IsType(m.Winner.Rec, s.Type)
                            && FindCommand.GameEditorId(m.Copies) is { } eid && pattern.IsMatch(eid)
                            && (s.HeldBy == null || m.Copies.Any(c => s.HeldBy.Contains(c.Plugin.FileName, StringComparer.OrdinalIgnoreCase))))
                .OrderBy(m => m.Winner.Plugin.Index).ThenBy(m => m.Key.ToString(), StringComparer.Ordinal).ToList();
            r.Total = matches.Count;
            r.Items = (s.Max == 0 ? matches : matches.Take(s.Max)).Select(m => new BatchItem(m, new())).ToList();
        }
        catch (RegexMatchTimeoutException)
        {
            r.Problem = "the --editorid-match regular expression took too long on one EditorID; give a simpler one";
        }
    }

    static void EachRecord(FindBatchResult r, Action<PluginInfo, IMajorRecordGetter> each)
    {
        foreach (var p in r.Settings.Lo.Plugins)
        {
            Analyzer.Where = $"reading the EditorIDs in {p.FileName}";
            try { foreach (var rec in p.Mod.EnumerateMajorRecords()) each(p, rec); }
            catch (Exception e) when (e is not RegexMatchTimeoutException && Fatal.Recoverable(e))
            {
                r.Unread.Add($"{p.FileName} couldn't be read in full ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}); its later records weren't searched");
            }
        }
    }

    static void Keep(Dictionary<FormKey, List<(PluginInfo, IMajorRecordGetter)>> known, PluginInfo p, IMajorRecordGetter rec)
    {
        if (!known.TryGetValue(rec.FormKey, out var list)) known[rec.FormKey] = list = new();
        list.Add((p, rec));
    }

    static bool IsType(IMajorRecordGetter rec, string? type) => type == null || Checker.SigsOf(rec.GetType())?.Contains(type) == true;
    static string TypeOf(IMajorRecordGetter rec) => Checker.SigsOf(rec.GetType())?.FirstOrDefault() ?? Analyzer.TypeShort(rec.GetType());

    // ---- the output ----

    /// <summary>Writes each record with print (after fill), then what wasn't found and the RESULT line.</summary>
    public static void WriteText(FindBatchResult r, TextWriter w, Action<FindCommand.Match> fill, Action<FindCommand.Match> print, Stopwatch sw)
    {
        foreach (var item in r.Items)
        {
            bool printing = false;
            if (Each(r, item.Match, () => { fill(item.Match); printing = true; print(item.Match); }, () => printing) is { } why)
            {
                w.WriteLine();
                w.WriteLine($"[{item.Match.Key}] {item.Match.Type}: couldn't be read ({why})");
            }
        }
        w.WriteLine();
        foreach (var l in Closing(r)) w.WriteLine(l);
        w.WriteLine($"{ResultLine(r)} ({sw.Elapsed.TotalSeconds:F0} s)");
    }

    /// <summary>The lines after the last record: what is past --max, the shared, repeated and missing names, and what
    /// couldn't be read.</summary>
    internal static List<string> Closing(FindBatchResult r)
    {
        var lines = new List<string>();
        if (r.Total > r.Items.Count) lines.Add($"... and {r.Total - r.Items.Count} more (--max 0 lists them all)");
        void Block(string heading, IEnumerable<string> of)
        {
            var all = of.ToList();
            if (all.Count == 0) return;
            lines.Add(heading);
            lines.AddRange(all.Select(l => "  " + l));
        }
        Block("EditorIDs that several records share (all are listed):", r.Shared.Select(x => $"{Name(x.Entry)}: {x.Records} records"));
        Block("Named more than once (listed once):", r.Repeats.Select(x => $"{Name(x.Entry)}: the same as line {x.FirstLine}"));
        Block("Found but couldn't be read:", r.NotRead.Select(x => $"[{x.Key}]: {x.Why}"));
        Block("Not found:", r.NotFound.Select(x => $"{Name(x.Entry)}: {x.Why}"));
        Block("Not searched in full:", r.Unread);
        var problems = r.Settings.Lo.Problems;
        Block("Records that can't be read in full (what isn't read isn't searched):", r.Settings.Lo.NotRead);
        Block("Load-order problems (a plugin that didn't load isn't searched):", problems.Take(MaxProblemLines).Select(p => SafeText.OneLine(p)));
        if (problems.Count > MaxProblemLines) lines.Add($"  ... and {problems.Count - MaxProblemLines} more (--verbose lists them all)");
        return lines;
        static string Name(BatchEntry e) => $"line {e.Line}: {SafeText.OneLine(e.Text)}";
    }

    internal static string ResultLine(FindBatchResult r)
    {
        static string N(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
        int problems = r.Settings.Lo.Problems.Count;
        var searched = (r.Unread.Count > 0 ? $"; {N(r.Unread.Count, "plugin")} not searched in full" : "") + (problems > 0 ? $"; {N(problems, "load-order problem")}, listed above" : "") + r.Settings.Lo.NotReadPart;
        if (r.Problem != null) return $"RESULT: CANNOT CHECK ({r.Problem})";
        if (r.NotRead.Count > 0)
            return $"RESULT: CANNOT CHECK ({r.NotRead.Count} of {N(r.Items.Count, "record")} couldn't be read" +
                   (r.NotFound.Count > 0 ? $", and {r.NotFound.Count} of {N(r.Names, "name")} not found" : "") + searched + ")";
        if (r.Settings.Pattern != null)
            return r.Total == 0
                ? $"RESULT: NOT FOUND (no {r.Settings.Type ?? "record"} with an EditorID matching {SafeText.OneLine(r.Settings.PatternText)}{searched})"
                : $"RESULT: FOUND {N(r.Total, "record")}{(r.Items.Count < r.Total ? $", {r.Items.Count} listed" : "")}{searched}";
        return r.NotFound.Count > 0
            ? $"RESULT: NOT FOUND ({r.NotFound.Count} of {N(r.Names, "name")}; {N(r.Items.Count, "record")} found for the others{searched})"
            : $"RESULT: FOUND {N(r.Items.Count, "record")} for {N(r.Names, "name")}{searched}";
    }

    /// <summary>Writes one JSON object, as a single find's, with its "matches" one at a time (toJson, after fill). A fatal
    /// error (out of memory) on the way still closes the object, with "result": "cannot run".</summary>
    public static void WriteJson(FindBatchResult r, TextWriter w, string version, Action<FindCommand.Match> fill, Func<FindCommand.Match, JsonObject> toJson)
    {
        var s = r.Settings;
        var head = new JsonObject
        {
            ["tool"] = "sf-mod-check find", ["version"] = version, ["query"] = null, ["type"] = s.Type,
            ["from"] = s.ListName, ["editorIdMatch"] = s.PatternText,
            ["loadOrder"] = new JsonObject { ["source"] = s.Lo.OrderSource, ["plugins"] = s.Lo.Plugins.Count },
        };
        var open = head.ToJsonString(Indented);
        w.Write(open[..open.LastIndexOf('}')].TrimEnd());
        w.WriteLine(",");
        w.Write("  \"matches\": [");
        int written = 0;
        try
        {
            foreach (var item in r.Items)
            {
                var text = "";
                if (Each(r, item.Match, () =>
                    {
                        fill(item.Match);
                        var o = toJson(item.Match);
                        if (item.Requests.Count > 0) o["requested"] = new JsonArray(item.Requests.Select(e => (JsonNode)Line(e)).ToArray());
                        text = o.ToJsonString(Indented).Replace("\n", "\n    ");   // a line break inside a value is escaped, so these are only the layout's
                    }) != null) continue;   // listed in "notRead"
                w.WriteLine(written > 0 ? "," : "");
                w.Write("    " + text);
                written++;
            }
        }
        catch (Exception e) when (Fatal.IsFatal(e))
        {
            r.Problem = $"{e.GetType().Name} after part of the list";
            Log.Write($"stopped: {e}");
        }
        w.WriteLine();
        w.WriteLine("  ],");
        var tail = new JsonObject { ["total"] = r.Total, ["listed"] = written };
        if (s.Pattern == null)
        {
            tail["names"] = r.Names;
            tail["shared"] = Array(r.Shared, x => With(Line(x.Entry), "records", x.Records));
            tail["repeated"] = Array(r.Repeats, x => With(Line(x.Entry), "sameAsLine", x.FirstLine));
            tail["notFound"] = Array(r.NotFound, x => With(Line(x.Entry), "why", x.Why));
        }
        tail["notRead"] = Array(r.NotRead, x => new JsonObject { ["formKey"] = x.Key.ToString(), ["why"] = x.Why });
        tail["notSearched"] = Array(r.Unread, x => (JsonNode)x);
        tail["recordsNotRead"] = Array(s.Lo.NotRead, x => (JsonNode)x);
        tail["loadOrderProblems"] = Array(s.Lo.Problems, x => (JsonNode)x);
        tail["result"] = r.ExitCode switch { 2 => "cannot run", 0 => "found", _ => r.Items.Count > 0 ? "some not found" : "not found" };
        if (r.ExitCode == 2) tail["error"] = r.Problem ?? $"{r.NotRead.Count} record{(r.NotRead.Count == 1 ? "" : "s")} couldn't be read";
        w.WriteLine(tail.ToJsonString(Indented).TrimStart('{').TrimStart('\r', '\n'));

        static JsonObject Line(BatchEntry e) => new() { ["line"] = e.Line, ["text"] = e.Text };
        static JsonObject With(JsonObject o, string name, JsonNode value) { o[name] = value; return o; }
        static JsonArray Array<T>(IEnumerable<T> of, Func<T, JsonNode> node) => new(of.Select(node).ToArray());
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Does one record's work and lets go of what it built; a failure lists the record as not read and returns why.
    /// While writing() is true, an output that can't be written (a closed pipe) isn't the record's failure, so it stops the run.</summary>
    static string? Each(FindBatchResult r, FindCommand.Match m, Action work, Func<bool>? writing = null)
    {
        try { work(); return null; }
        catch (Exception e) when (Fatal.Recoverable(e) && !(e is IOException and not EndOfStreamException && writing?.Invoke() == true))
        {
            var why = $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}";
            r.NotRead.Add((m.Key, why));
            Log.Write($"find batch: {m.Key} couldn't be read: {e}");
            return why;
        }
        finally { (m.Fields, m.Entries, m.InPart, m.Tree, m.Lines) = (new(), new(), new(), null, null); }
    }
}
