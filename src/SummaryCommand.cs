// sf-mod-check summary (0.26.0): what one plugin adds and changes. Read only.
//   sf-mod-check summary <plugin or archive> [--data <Data folder>] [--masters-dir <folder>]... [--max <n>] [--json]
//                        [--quiet] [--verbose] [--log <file>]
// The input goes through --plugin's path (LoadOrderInput, A.7), so the masters are found the same way; an archive with
// several plugins gets one summary per plugin, in the archive's load order. Per plugin: its header and masters, the
// records per type from one raw walk (new, override, deleted overrides), the ITMs (Overrides.FindItms with the masters'
// link cache, as check builds it), and the top-level fields the overrides change, from the same master lookup
// (FindItms' compared callback), and the cells touched and placed references per worldspace and in the interiors (from
// the same raw walk, with each base's type from a header-only walk of the master it comes from). NOTES.md "0.26.0 (SmcLookups)", part C, has the design.
// Exit 0 = summary made, 2 = could not run. Text ends with one RESULT line; --json prints one object.
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

public static class SummaryCommand
{
    public const string Usage =
        "usage: sf-mod-check summary <plugin or archive> [--data <Data folder>] [--masters-dir <folder>]... [--max <n>]\n" +
        "                            [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "  Says what one plugin adds and changes: its masters, its records by type (new, override, deleted), the overrides\n" +
        "  identical to their master version (ITM), and the fields its overrides change, with the master's value and the\n" +
        "  plugin's; then the cells it touches in each worldspace and in the interiors, and its placed references there\n" +
        "  (new, override, deleted) by the record type of their base. A record whose master index is past the end of\n" +
        "  the master list counts as new, as Mutagen reads it, with a WARNING line. A layout the Creation Kit\n" +
        "  never writes and Mutagen can't read (a stored-traversals component with no STRD, interior cells outside a\n" +
        "  block group) is read anyway, with a WARNING line naming the records.\n" +
        "  <plugin or archive>  a plugin (.esm, .esp or .esl) or a mod archive (.zip, .7z or .rar). An archive with several\n" +
        "               plugins gets one summary per plugin, in load order; a plugin left out (its master isn't found) is named\n" +
        "               in a \"left out:\" line, the RESULT line and --json's leftOut. The masters are looked up in the plugin's own\n" +
        "               folder, then each --masters-dir, then the game's Data folder.\n" +
        "  --max        examples listed per type and per field (default 5), and cells listed per worldspace (default 20);\n" +
        "               0 lists them all. --json always lists every cell.\n" +
        "Exit 0 = summary made, 2 = could not run.";

    public static readonly CommandSpec Spec = new("summary", "Say what one plugin adds and changes.")
    {
        Help = "Lists its masters, its records by type, the overrides identical to their master version, the fields its overrides change, " +
               "and the cells and placed references it touches. An archive with several plugins gets one summary for each. It changes nothing.",
        Arguments = [new("plugin", "The plugin or mod archive to read. Its masters are found in its folder, then each --masters-dir, then the Data folder.", Accepts.Plugin, Accepts.Archive)
            { Required = true, Extensions = [".esm", ".esp", ".esl", ".zip", ".7z", ".rar"] }],
        Options =
        [
            CommonOptions.Data,
            CommonOptions.MastersDirOfPlugin,
            new("--max", $"Examples listed per type and per field. Cells listed per worldspace too, which is {DefaultCellMax} without it. 0 lists them all. " +
                         "--json always lists every cell.", Accepts.Integer)
                { What = "a number of examples (0 = all)", Example = "20", Minimum = 0, Default = $"{DefaultMax}" },
            new("--json", "Print one JSON object.", Accepts.Switch),
            CommonOptions.QuietHeading,
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Json, "stdout") { With = ["--json"] }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The summary was made."),
            new(2, ExitResult.Failed, "It could not run."),
        ],
    };

    public const int DefaultMax = 5;
    /// <summary>How many characters of a field's value an example shows.</summary>
    public const int ValueWidth = 120;

    /// <summary>One record type's counts in one plugin.</summary>
    internal sealed class TypeCounts
    {
        public int New, Override, Deleted, Itm;
        public int Total => New + Override;
    }

    /// <summary>One changed field of one override: the record, and the master's and the plugin's value.</summary>
    internal sealed record FieldExample(string FormKey, string? EditorId, string From, string To);

    /// <summary>One plugin's summary.</summary>
    internal sealed class PluginSummary
    {
        public required string Name;
        public required Style Style;
        public string? FromArchive;
        public List<(string Name, Style? Style, string Where)> Masters = new();
        public int Records, Duplicates;
        public SortedDictionary<string, TypeCounts> Types = new(StringComparer.Ordinal);
        public List<(string Type, string FormKey, string? EditorId)> Itms = new();
        public int NotCompared, NoMaster;
        /// <summary>(type, field) to the overrides that change it.</summary>
        public Dictionary<(string Type, string Field), List<FieldExample>> Fields = new();
        public List<string> Unread = new();
        /// <summary>(0.38.0) The script property values that its partial quests set and the game doesn't use.</summary>
        public List<(string FormKey, string? EditorId, UnusedValue Value)> Unused = new();
        /// <summary>(0.29.0) Records whose FormID names a master index past the end of the master list (counted as new).</summary>
        public List<(string Type, uint FormId, string? EditorId)> PastEnd = new();
        /// <summary>(0.29.0) What Mutagen read from a repaired copy because the file has a layout it can't read (ReadRepair).</summary>
        public List<string> ReadWarnings = new();
        public int New => Types.Values.Sum(t => t.New);
        public int Override => Types.Values.Sum(t => t.Override);
        public int Deleted => Types.Values.Sum(t => t.Deleted);
        public int ChangedOverrides;
        /// <summary>C.5 and C.6: the worldspaces whose cells the plugin touches, and the interior cells.</summary>
        public List<Place> Worlds = new();
        public Place Interiors = new() { FormKey = null };
        public int CellCount => Worlds.Sum(w => w.Cells.Count) + Interiors.Cells.Count;
    }

    /// <summary>One touched cell: the plugin has its CELL record or a record under it. Records counts both.</summary>
    internal sealed class CellTouch
    {
        public required string FormKey;
        public string? EditorId;
        public bool Own;
        public int Records;
    }

    /// <summary>The placed references in a worldspace or in the interiors, counted by their base's record type.</summary>
    internal sealed class PlacedCounts
    {
        public int New, Override, Deleted;
        public Dictionary<string, int> ByBase = new(StringComparer.Ordinal);
    }

    /// <summary>A worldspace (FormKey set) or the interiors (FormKey null): its touched cells and placed references.</summary>
    internal sealed class Place
    {
        public required string? FormKey;
        public string? EditorId;
        public bool Own;
        public List<CellTouch> Cells = new();
        public PlacedCounts Placed = new();
        public int Records => Cells.Sum(c => c.Records);
    }

    /// <summary>The placed record types (the ones RawWalker allows in a cell's refs groups, less navmeshes); the base
    /// is each one's NAME field.</summary>
    internal static readonly HashSet<string> PlacedSigs = new(StringComparer.Ordinal)
        { "REFR", "ACHR", "PGRE", "PHZD", "PMIS", "PARW", "PBAR", "PBEA", "PCON", "PFLA" };
    public const string BaseNotFound = "(base not found)";
    public const string NoBase = "(no base in the record)";
    /// <summary>The cells listed per worldspace in text when --max isn't given (JSON lists them all).</summary>
    public const int DefaultCellMax = 20;

    public static int Run(string[] a, string version, string byline)
    {
        bool json = a.Contains("--json");
        try
        {
            var code = RunLogged(a, version, byline, out var resultPrinted, out var cantWhy);
            if (code == 2 && !resultPrinted) CannotRun(json, version, cantWhy);
            return code;
        }
        catch (Exception e)
        {
            Console.WriteLine(Fatal.ResultLine(e, () => json
                ? CannotRunJson(version, $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}")
                : $"RESULT: CANNOT CHECK ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])})"));
            Fatal.AfterResult(() =>
            {
                Console.Error.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log sf-mod-check-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { Log.Close(); }
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    static void CannotRun(bool json, string version, string why) =>
        Console.WriteLine(json ? CannotRunJson(version, why) : $"RESULT: CANNOT CHECK ({why})");

    static string CannotRunJson(string version, string why) => new JsonObject
    {
        ["tool"] = "sf-mod-check summary", ["version"] = version, ["result"] = "cannot run", ["error"] = why,
    }.ToJsonString(Indented);

    static int RunLogged(string[] a, string version, string byline, out bool resultPrinted, out string cantWhy)
    {
        resultPrinted = false;
        cantWhy = "bad arguments; see the message above";
        string? target = null, logFile = null;
        bool quiet = false, verbose = false, json = false;
        int max = DefaultMax;
        bool maxGiven = false;
        using var input = new LoadOrderInput(allowPlugin: true, ArchiveInput.Use.PluginsOnly, "summary", positionalPlugin: true);
        var reader = new OptionReader(Spec);
        input.Register(reader, "--data", "--masters-dir");
        reader.Refuse(o => new($"summary doesn't take {o}: give the plugin or archive itself as the first argument " +
                               "(sf-mod-check summary MyMod.esm), and say where its masters are with --masters-dir or --data.", $"summary doesn't take {o}"),
            "--plugin", "--plugins", "--mo2", "--profile", "--extra-data");
        reader.Value("--max", v =>
        {
            if (!int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out max))
                return new($"--max needs a whole number of examples, 0 or more (0 lists them all), not \"{SafeText.OneLine(v)}\".", "--max needs a whole number");
            maxGiven = true;
            return null;
        });
        reader.Value("--log", v => { logFile = v; });
        reader.Switch("--json", () => json = true);
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Argument(v =>
        {
            if (target != null) return new($"summary takes one plugin or archive: got {SafeText.OneLine(target)} and {SafeText.OneLine(v)}. Run it once for each.", "more than one plugin or archive given");
            target = v;
            return null;
        });
        if (reader.Read(a, out var help) is { } problem)
        {
            problem.Print(Usage);
            cantWhy = problem.Why ?? cantWhy;
            return 2;
        }
        if (help) { Console.WriteLine(Usage); return 0; }
        if (target == null)
        {
            Console.Error.WriteLine("summary needs a plugin or a mod archive: sf-mod-check summary MyMod.esm");
            Console.Error.WriteLine(Usage);
            cantWhy = "no plugin or archive given";
            return 2;
        }
        var pluginArg = new[] { "--plugin", target };
        int at = 0;
        if (input.TryOption(pluginArg, ref at, Usage) != true) return 2;

        if (!quiet && !json) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        if (logFile != null && Log.ToFile(logFile) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
        Log.Write($"sf-mod-check {version} summary on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");
        if (!input.Resolve(out var why)) { cantWhy = why; return 2; }

        var sw = Stopwatch.StartNew();
        LoadOrderSetup lo;
        try { lo = input.Build(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            cantWhy = $"the plugin and its masters can't be read: {e.GetType().Name}";
            Console.Error.WriteLine($"can't read the plugin and its masters: {e.Message} Check that this account can read them, close any program that has a plugin open (such as the Creation Kit), and try again.");
            Log.Write($"stopped: reading the load order: {e}");
            return 2;
        }
        try
        {
            Log.Write($"loaded {lo.Plugins.Count} plugins, {lo.ProblemCounts}");
            lo.LogProblems();
            // the plugins to summarize: an archive's plugins in load order, else the one plugin
            var wanted = input.ArchivePlugins.Count > 0
                ? new HashSet<string>(input.ArchivePlugins, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>([Path.GetFileName(input.Plugin!)], StringComparer.OrdinalIgnoreCase);
            var targets = lo.Plugins.Where(p => wanted.Contains(p.FileName)).ToList();
            if (targets.Count == 0)
            {
                cantWhy = "the plugin can't be opened";
                Console.Error.WriteLine($"can't open {string.Join(", ", wanted.Select(SafeText.OneLine))}: {string.Join("; ", lo.Problems.Select(SafeText.OneLine))}");
                Log.Write("stopped: no wanted plugin opened");
                return 2;
            }
            var archiveName = input.PluginArchive is { } arc ? Path.GetFileName(arc) : null;
            var summaries = new List<PluginSummary>();
            foreach (var t in targets)
            {
                Analyzer.Where = $"summarizing {t.FileName}";
                if (Summarize(t, lo, archiveName, wanted, out var s, out var err) is false)
                {
                    cantWhy = err!;
                    Console.Error.WriteLine($"can't summarize {SafeText.OneLine(t.FileName)}: {err}");
                    Log.Write($"stopped: {t.FileName}: {err}");
                    return 2;
                }
                summaries.Add(s!);
                Log.Write($"summary: {t.FileName}: {s!.Records} records, {s.Itms.Count} ITM, {s.Fields.Count} changed fields, {sw.Elapsed.TotalSeconds:F1} s");
            }
            foreach (var l in lo.ProblemLines) if (!quiet && !json) Console.Error.WriteLine($"note: {l}");
            resultPrinted = true;
            if (json) Console.WriteLine(Json(version, summaries, max, lo, input.LeftOut));
            else
            {
                if (!quiet) Console.WriteLine($"sf-mod-check {version} summary of {SafeText.OneLine(lo.OrderSource)}");
                foreach (var s in summaries) PrintText(s, max, maxGiven ? max : DefaultCellMax);
                // 0.29.0 (PMTW6 row 6): an archive's plugin that was left out (a master not found) is named, as overrides does
                if (input.LeftOut.Count > 0) Console.WriteLine();
                foreach (var l in input.LeftOut) Console.WriteLine($"left out: {l.Input}: {l.Why}");
                Console.WriteLine("RESULT: " + string.Join("; ", summaries.Select(ResultPart)) +
                                  (input.LeftOut.Count > 0 ? $"; {Plural(input.LeftOut.Count, "plugin", "plugins")} left out ({string.Join(", ", input.LeftOut.Select(l => l.Input))})" : ""));
            }
            Log.Write($"result: {summaries.Count} plugin(s) summarized, exit code 0, {sw.Elapsed.TotalSeconds:F1} s");
            return 0;
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    static string Plural(int n, string one, string many) => n == 1 ? $"{n} {one}" : $"{n} {many}";

    static string ResultPart(PluginSummary s) =>
        $"{SafeText.OneLine(s.Name)}: {Plural(s.Records, "record", "records")} ({s.New} new, {Plural(s.Override, "override", "overrides")}, {s.Deleted} deleted), " +
        $"{s.Itms.Count} ITM, {Plural(s.Fields.Count, "field", "fields")} changed in {Plural(s.ChangedOverrides, "override", "overrides")}" +
        (s.CellCount > 0 ? $", {Plural(s.CellCount, "cell", "cells")} touched" : "") +
        (s.PastEnd.Count > 0 ? $", {Plural(s.PastEnd.Count, "record", "records")} past the master list" : "");

    static string StyleName(Style s) => s switch { Style.Light => "light", Style.Medium => "medium", _ => "full" };

    /// <summary>The master names of p and of their masters, from the load order.</summary>
    internal static HashSet<string> MasterClosure(PluginInfo p, LoadOrderSetup lo)
    {
        var byName = lo.Plugins.ToDictionary(x => x.FileName, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string n)
        {
            if (!seen.Add(n)) return;
            if (byName.TryGetValue(n, out var m)) foreach (var mm in m.Masters) Visit(mm);
        }
        foreach (var m in p.Masters) Visit(m);
        return seen;
    }

    /// <summary>The top-level fields an override changes against its master version: DiffFields' field list (bookkeeping
    /// and child records left out, padding ignored), the record flags without the compressed and partial-form bits, and
    /// for a partial form only the fields it provides (an empty field there keeps the earlier value).</summary>
    /// <param name="masters">the master version, or, when that is a partial form, it and the versions under it (Layers)</param>
    /// <param name="script">0.38.0: what ov changes in its script data when it or a master version is a partial quest (PartialQuest); null for every other record</param>
    internal static List<string> ChangedFields(IMajorRecordGetter ov, IReadOnlyList<IMajorRecordGetter> masters, QuestChange? script = null)
    {
        var l = new List<string>();
        foreach (var p in DiffFields.Compared(ov.GetType()))
        {
            try
            {
                if (script != null && p.Name == PartialQuest.Field)
                {
                    if (!DeepCompare.DiffIgnoringPadding.Eq(script.After, script.Before, 0)) l.Add(p.Name);
                    continue;
                }
                if (!FieldCompare.ProvidesOptional(ov, p, out var vo)) continue;
                var master = Giver(masters, p);
                var vm = FieldCompare.Get(p, master);
                if (!DeepCompare.DiffWithMaster.Eq(HiddenCompare.Field(ov, p.Name, vo), HiddenCompare.Field(master, p.Name, vm), 0)) l.Add(p.Name);
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { l.Add(p.Name + DiffFields.Unreadable); }
        }
        return l;
    }

    /// <summary>Two different values from their first difference on, with up to 40 characters before it: whole list entries where they fit.</summary>
    internal static (string From, string To) FromDifference(string was, string now)
    {
        const int Before = 40;
        var start = Math.Max(0, was.AsSpan().CommonPrefixLength(now) - Before);
        if (start > 0 && was.IndexOf("; ", start, Before, StringComparison.Ordinal) is >= 0 and var entry) start = entry + 2;
        string Text(string v) => Cut((start > 0 ? "..." : "") + v[start..]);
        return (Text(was), Text(now));
    }

    static string Cut(string v) => v.Length > ValueWidth ? v[..(ValueWidth - 3)] + "..." : v;

    /// <summary>The version that gives a field its value in the game: a partial form keeps the earlier version's for a field it
    /// leaves out (rule T2). The newest version when none gives it. One that can't be read counts as giving it: the field is then unreadable.</summary>
    static IMajorRecordGetter Giver(IReadOnlyList<IMajorRecordGetter> masters, System.Reflection.PropertyInfo p)
    {
        return masters.Count == 1 ? masters[0] : masters.FirstOrDefault(Gives) ?? masters[0];

        bool Gives(IMajorRecordGetter m)
        {
            try { return FieldCompare.ProvidesOptional(m, p, out _); }
            catch (Exception e) when (Fatal.Recoverable(e)) { return true; }
        }
    }

    /// <summary>0.40.0: a master version, and, when it is a partial form, the versions under it down to the first whole one, the
    /// newest first. summary compared an override with the partial form alone, so it listed every field that form leaves out
    /// as changed.</summary>
    static List<IMajorRecordGetter> Layers(IMajorRecordGetter master, Mutagen.Bethesda.Plugins.Cache.ILinkCache cache)
    {
        if (!FieldCompare.IsPartial(master)) return [master];
        // a cell the way FindItms asks for it, so that Mutagen builds no second index
        var all = master is ICellGetter ? cache.ResolveAll<ICellGetter>(master.FormKey) : cache.ResolveAll(master.FormKey, master.Registration.GetterType);
        var layers = new List<IMajorRecordGetter>();
        foreach (var v in all.Where(v => v.GetType() == master.GetType()))
        {
            layers.Add(v);
            if (!FieldCompare.IsPartial(v)) break;
        }
        return layers.Count == 0 ? [master] : layers;
    }

    static string? EditorIdOf(IMajorRecordGetter r)
    {
        try { return r.EditorID; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
    }

    /// <summary>One plugin's summary; false with the reason when its file can't be read as a plugin.</summary>
    internal static bool Summarize(PluginInfo t, LoadOrderSetup lo, string? archiveName, HashSet<string> fromArchive, out PluginSummary? s, out string? error)
    {
        s = null;
        var byName = lo.Plugins.ToDictionary(x => x.FileName, StringComparer.OrdinalIgnoreCase);
        RawHeader? HeaderOf(string name) => byName.TryGetValue(name, out var m) ? RawHeader.Read(m.Path) : null;
        // C.2: one raw walk of the plugin, which also counts records Mutagen can't read
        var ix = RecordIndex.Build(t.Path, HeaderOf, out error);
        if (ix == null) return false;
        s = new PluginSummary
        {
            Name = t.FileName, Style = ix.Header.Style, Records = ix.Records.Count, Duplicates = ix.Duplicates,
            FromArchive = archiveName != null && fromArchive.Contains(t.FileName) ? archiveName : null,
            ReadWarnings = t.ReadWarnings.ToList(),
        };
        // C.1: the masters in MAST order, each with its style and where it was found
        foreach (var m in ix.Header.Masters)
        {
            if (!byName.TryGetValue(m, out var mp)) { s.Masters.Add((m, null, "not found")); continue; }
            var where = archiveName != null && fromArchive.Contains(m) ? $"in {archiveName}" : $"in {DataFolder.ForAssets(Path.GetDirectoryName(mp.Path)!)}";   // 0.33.0: the Data folder, not its copy
            s.Masters.Add((m, ix.MasterStyles.TryGetValue(m, out var st) ? st : null, where));
        }
        // 0.29.0 (PMTW6 row 19): a record whose master index is past the end of the master list is counted as new, as
        // Mutagen reads it (it used to count as an override); the WARNING line says the game's handling is not proven
        var pastKeys = ix.PastEndRecords.Select(p => p.Key).ToHashSet();
        foreach (var p in ix.PastEndRecords) s.PastEnd.Add((p.Sig, p.FormId, p.EditorId));
        foreach (var (key, rec) in ix.Records)
        {
            if (!s.Types.TryGetValue(rec.Sig, out var c)) s.Types[rec.Sig] = c = new TypeCounts();
            if (key.Own || pastKeys.Contains(key)) c.New++;
            else
            {
                c.Override++;
                if ((rec.Flags & Flags.Deleted) != 0) c.Deleted++;
            }
        }
        Log.Write($"summary: {t.FileName}: raw walk: {ix.Walked} records, {ix.Duplicates} duplicates, {ix.PastEnd} past the master list");
        Places(t, ix, byName, HeaderOf, s);

        // C.3 and C.4: the overrides as Mutagen reads them, compared with their master versions
        var self = t.Mod.ModKey;
        var overrides = new List<IMajorRecordGetter>();
        var seen = new HashSet<Mutagen.Bethesda.Plugins.FormKey>();
        var reported = new HashSet<string>(StringComparer.Ordinal);
        var summary = s;
        RecordWalk.Each(t, rec =>
        {
            if (rec.FormKey.ModKey != self && seen.Add(rec.FormKey)) overrides.Add(rec);
        }, (what, err) =>
        {
            while (err is System.Reflection.TargetInvocationException { InnerException: { } inner }) err = inner;
            if (reported.Add(what)) summary.Unread.Add($"its {what} records could not be read, so their ITMs and changed fields are not counted ({SfModCheck.Conflict.Impact.Summary(err)})");
        });
        string SigOf(IMajorRecordGetter r) =>
            ix.Records.TryGetValue(DiffFields.KeyOf(r.FormKey, self), out var info) ? info.Sig
            : Checker.SigsOf(r.GetType())?.Order(StringComparer.Ordinal).FirstOrDefault() ?? Analyzer.TypeShort(r.GetType());
        bool IsDeleted(IMajorRecordGetter r) =>
            ix.Records.TryGetValue(DiffFields.KeyOf(r.FormKey, self), out var info) && (info.Flags & Flags.Deleted) != 0;

        var closure = MasterClosure(t, lo);
        var cache = lo.Plugins.Where(p => closure.Contains(p.FileName)).Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache();
        // 0.38.0: a partial quest's script property values, which count as not used by the game, are listed apart; 0.40.0: also
        // for a whole quest over a master's partial one, whose values the game doesn't use either. Worked out before
        // the compare, which gives up on a quest with a copy that can't be read before it gets here.
        var scripts = new Dictionary<Mutagen.Bethesda.Plugins.FormKey, QuestChange>();
        foreach (var ov in overrides.OfType<IQuestGetter>().Where(q => !IsDeleted(q)))
        {
            List<Mutagen.Bethesda.Plugins.Cache.IModContext<IQuestGetter>> theirs;
            try
            {
                // most quests have no partial copy at all, and the resolve below lists every quest of every master
                if (!FieldCompare.IsPartial(ov) && !PartialQuest.Earlier(lo.Plugins.Where(p => closure.Contains(p.FileName)), t, ov.FormKey).Any(c => FieldCompare.IsPartial(c.Quest))) continue;
                theirs = cache.ResolveAllSimpleContexts<IQuestGetter>(ov.FormKey).Reverse().ToList();
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                if (FieldCompare.IsPartial(ov)) s.Unread.Add(PartialQuest.NotApplied(ov, [t.FileName], e));
                continue;
            }
            if (theirs.Count == 0) continue;
            if (PartialQuest.Of([.. theirs.Select(c => (c.ModKey.FileName.String, (IMajorRecordGetter)c.Record)), (t.FileName, ov)], s.Unread.Add) is not { } quest) continue;
            scripts[ov.FormKey] = quest.Meant(theirs.Count, gives => Enumerable.Range(0, theirs.Count).LastOrDefault(gives, -1));
            s.Unused.AddRange(quest.Unused(theirs.Count).Select(u => (ov.FormKey.ToString(), EditorIdOf(ov) ?? EditorIdOf(theirs[^1].Record), u)));
        }
        int pairs = 0;
        void Compared(IMajorRecordGetter ov, IMajorRecordGetter master)
        {
            pairs++;
            if (IsDeleted(ov)) return;   // counted as deleted; its empty fields are not changes
            var script = scripts.GetValueOrDefault(ov.FormKey);
            var masters = Layers(master, cache);
            var changed = ChangedFields(ov, masters, script);
            if (changed.Count == 0) return;
            summary.ChangedOverrides++;
            var sig = SigOf(ov);
            var fk = ov.FormKey.ToString();
            var eid = EditorIdOf(ov) ?? EditorIdOf(master);
            foreach (var f in changed)
            {
                var key = (sig, Misread.NameOf(ov.GetType(), f));
                if (!summary.Fields.TryGetValue(key, out var list)) summary.Fields[key] = list = new();
                var name = f.EndsWith(DiffFields.Unreadable, StringComparison.Ordinal) ? f[..^DiffFields.Unreadable.Length] : f;
                if (script != null && name == PartialQuest.Field)
                {
                    list.Add(new(fk, eid, Cut(SafeText.OneLine(FieldCompare.Show(script.Before, ValueWidth * 2))), Cut(SafeText.OneLine(FieldCompare.Show(script.After, ValueWidth * 2)))));
                    continue;
                }
                var before = Giver(masters, DiffFields.Compared(ov.GetType()).First(x => x.Name == name));
                var (from, to) = (Value(before, name), Value(ov, name));
                if (from == to && name == f)
                {
                    var (was, now) = (Whole(before, name), Whole(ov, name));
                    // two long values that start the same: what is there from the first difference on
                    if (was != now) (from, to) = FromDifference(was, now);
                    // a link with the same number that names another record (HiddenCompare): the records, which only the detail names
                    else if (Links(before, ov, name) is { } links) (from, to) = (Cut(SafeText.OneLine(links.Before)), Cut(SafeText.OneLine(links.After)));
                }
                list.Add(new(fk, eid, from, to));
            }
        }
        // the value cut here, after OneLine (which would turn Show's own ellipsis into a dot)
        static string Value(IMajorRecordGetter r, string field)
        {
            return Cut(SafeText.OneLine(FieldCompare.Show(r, field, ValueWidth * 2)));
        }
        static string Whole(IMajorRecordGetter r, string field) =>
            TriageDetail.Show(Misread.Value(null, field, FieldCompare.Get(DiffFields.Compared(r.GetType()).First(x => x.Name == field), r)), whole: true);
        static DetailLine? Links(IMajorRecordGetter master, IMajorRecordGetter ov, string field)
        {
            var p = DiffFields.Compared(ov.GetType()).First(x => x.Name == field);
            return new TriageDetail().Field(p, HiddenCompare.Field(master, field, FieldCompare.Get(p, master)), HiddenCompare.Field(ov, field, FieldCompare.Get(p, ov)), null).Lines.FirstOrDefault();
        }
        // an override that looked like an ITM and isn't: only fields Mutagen doesn't know differ, or they couldn't be compared
        int notRead = 0;
        void StoredChange(ItmFields.Change c)
        {
            if (c.NotCompared) { notRead++; return; }
            if (IsDeleted(c.Of.Copy)) return;
            summary.ChangedOverrides++;
            foreach (var (field, from, to) in c.Fields)
            {
                var key = (SigOf(c.Of.Copy), SafeText.OneLine(field));
                if (!summary.Fields.TryGetValue(key, out var list)) summary.Fields[key] = list = new();
                list.Add(new(c.Of.Copy.FormKey.ToString(), EditorIdOf(c.Of.Copy) ?? EditorIdOf(c.Of.Master), Cut(from), Cut(to)));
            }
        }
        try
        {
            var (itms, notCompared) = Overrides.FindItms(t.Mod, overrides, cache,
                () => [.. ItmFields.Sources(lo.Plugins, p => p == t), .. ItmFields.Sources(lo.Plugins, p => p != t && closure.Contains(p.FileName))], Compared, StoredChange);
            s.NotCompared = notCompared;
            s.NoMaster = Math.Max(0, overrides.Count - pairs - (notCompared - notRead));   // those had a master version
            foreach (var r in itms)
            {
                var sig = SigOf(r);
                s.Itms.Add((sig, r.FormKey.ToString(), EditorIdOf(r)));
                if (s.Types.TryGetValue(sig, out var c)) c.Itm++;
            }
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"summary: {t.FileName}: the ITM and field compare stopped: {e}");
            s.Unread.Add($"the ITMs and changed fields could not be worked out ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])})");
        }
        Log.Write($"summary: {t.FileName}: {overrides.Count} overrides read by Mutagen, {pairs} with a master version, {s.Itms.Count} ITM, {s.NotCompared} not compared");
        return true;
    }

    /// <summary>The stored FormID in a placed record's NAME field (its base), keyed as the plugin stores it, or null when
    /// the record has no NAME (a deleted reference often keeps none) or its body doesn't unpack.</summary>
    static RecKey? BaseOf(RawFile f, RecInfo rec, RecordIndex ix)
    {
        var size = f.U32(rec.Offset + 4);
        if (size > int.MaxValue || rec.Offset + 24 + size > f.Length) return null;
        ReadOnlySpan<byte> body = f.Span(rec.Offset + 24, (int)size);
        if ((rec.Flags & Flags.Compressed) != 0)
        {
            if (Subrecords.Decompress(body, out _) is not { } d) return null;
            body = d;
        }
        foreach (var (type, data) in Subrecords.Parse(body, out _))
            if (type == "NAME" && data.Length >= 4) return ix.KeyOf(BitConverter.ToUInt32(data, 0), out _);
        return null;
    }

    /// <summary>C.5 and C.6: the cells the plugin touches (its CELL record, or any record under the cell), per worldspace
    /// and in the interiors, with the record count in each; and the placed references in each, new, override and
    /// deleted, counted by their base's record type. Everything comes from the plugin's raw walk (ix), the NAME field of
    /// each placed record, and one header-only walk of each master that is the origin of a base, cell or worldspace the
    /// plugin doesn't hold itself (RecordIndex.FindOwn, which reads only the wanted records). A deleted override with no
    /// NAME is counted by its master version's base, from one walk of its origin master before the others.</summary>
    static void Places(PluginInfo t, RecordIndex ix, Dictionary<string, PluginInfo> byName, Func<string, RawHeader?> headerOf, PluginSummary s)
    {
        var sw = Stopwatch.StartNew();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in ix.Header.Masters) names.TryAdd(m, m);
        // 0.29.0 code-review rounds 1 and 2: a key past the master list (a record's, a cell group label's or a base's) is
        // the plugin's own here too, as in the counts per type (row 19); its key keeps the stored FormID, so it shows
        // with the local ID Mutagen reads from it (RecordIndex.OwnLocal)
        static bool Past(RecKey k) => k.File.StartsWith("(no ", StringComparison.Ordinal);
        bool Mine(RecKey k) => k.Own || Past(k);
        string Show(RecKey k) => k.Own ? $"{k.Local:X6}:{t.FileName}"
            : Past(k) ? $"{ix.OwnLocal(k.Local):X6}:{t.FileName}"
            : $"{k.Local:X6}:{(names.TryGetValue(k.File, out var n) ? n : k.File)}";

        var cells = new Dictionary<RecKey, (RecKey? World, int Records)>();
        var placed = new List<(RecKey Key, RecInfo Info)>();
        foreach (var (key, rec) in ix.Records)
        {
            if (rec.Sig == "CELL") { cells.TryGetValue(key, out var c); cells[key] = (rec.World ?? c.World, c.Records + 1); }
            else if (rec.Cell is { } ck) { cells.TryGetValue(ck, out var c); cells[ck] = (c.World ?? rec.World, c.Records + 1); }
            if (PlacedSigs.Contains(rec.Sig)) placed.Add((key, rec));
        }
        if (cells.Count == 0 && placed.Count == 0) return;

        var bases = new List<(RecKey Ref, RecInfo Info, RecKey? Base)>(placed.Count);
        using (var f = new RawFile(t.Path))
            foreach (var (key, rec) in placed) bases.Add((key, rec, BaseOf(f, rec, ix)));

        // what to look up in the masters: origin file -> local ID -> what to read of it
        var found = new Dictionary<string, Dictionary<uint, (string Sig, string? EditorId, RecKey? Base)>>(StringComparer.OrdinalIgnoreCase);
        var wanted = new Dictionary<string, Dictionary<uint, RecordIndex.Want>>(StringComparer.OrdinalIgnoreCase);
        void Want(RecKey k, RecordIndex.Want what)
        {
            if (Mine(k)) return;
            if (!wanted.TryGetValue(k.File, out var d)) wanted[k.File] = d = new();
            d[k.Local] = d.GetValueOrDefault(k.Local) | what;
        }
        void LookUp()
        {
            foreach (var (file, d) in wanted)
            {
                if (!byName.TryGetValue(file, out var mp))
                {
                    Log.Write($"summary: {t.FileName}: {d.Count} records come from {file}, which isn't in the load order");
                    continue;
                }
                var fsw = Stopwatch.StartNew();
                var r = RecordIndex.FindOwn(mp.Path, headerOf, d, out var err);
                if (r != null)
                {
                    if (!found.TryGetValue(file, out var into)) found[file] = into = new();
                    foreach (var (l, x) in r) into[l] = x;
                }
                if (err != null) s.Unread.Add($"{mp.FileName} was not read to the end, so some bases, cells or worldspaces from it may show as not found ({SafeText.OneLine(err)})");
                Log.Write($"summary: {t.FileName}: looked up {d.Count} records in {mp.FileName}: {r?.Count ?? 0} found, {fsw.Elapsed.TotalSeconds:F1} s");
            }
            wanted.Clear();
        }
        // first, a deleted override usually keeps no NAME (Mutagen writes none): its base is the master version's
        foreach (var b in bases) if (b.Base == null && !Mine(b.Ref)) Want(b.Ref, RecordIndex.Want.Base);
        if (wanted.Count > 0)
        {
            LookUp();
            var selfName = t.FileName.ToLowerInvariant();
            for (int i = 0; i < bases.Count; i++)
                if (bases[i].Base == null && !Mine(bases[i].Ref) && found.TryGetValue(bases[i].Ref.File, out var d) && d.TryGetValue(bases[i].Ref.Local, out var x)
                    && x.Base is { } mb)
                    bases[i] = bases[i] with { Base = mb.File == selfName ? new RecKey("", mb.Local) : mb };
        }
        bool HasEdid(RecKey k) => ix.Records.TryGetValue(k, out var i) && i.EditorId != null;
        foreach (var b in bases) if (b.Base is { } bk) Want(bk, RecordIndex.Want.Type);
        foreach (var (ck, c) in cells)
        {
            if (!HasEdid(ck)) Want(ck, RecordIndex.Want.EditorId);
            if (c.World is { } wk && !HasEdid(wk)) Want(wk, RecordIndex.Want.EditorId);
        }
        LookUp();
        (string Sig, string? EditorId)? Lookup(RecKey k) =>
            Mine(k) ? (ix.Records.TryGetValue(k, out var i) ? (i.Sig, i.EditorId) : null)
            : found.TryGetValue(k.File, out var d) && d.TryGetValue(k.Local, out var x) ? (x.Sig, x.EditorId) : null;
        string? EdidOf(RecKey k) => ix.Records.TryGetValue(k, out var i) && i.EditorId != null ? i.EditorId : Lookup(k)?.EditorId;

        var worlds = new Dictionary<RecKey, Place>();
        Place PlaceOf(RecKey? w)
        {
            if (w is not { } wk) return s.Interiors;
            if (!worlds.TryGetValue(wk, out var p)) worlds[wk] = p = new Place { FormKey = Show(wk), EditorId = EdidOf(wk), Own = Mine(wk) };
            return p;
        }
        foreach (var (ck, c) in cells)
            PlaceOf(c.World).Cells.Add(new CellTouch { FormKey = Show(ck), EditorId = EdidOf(ck), Own = Mine(ck), Records = c.Records });
        foreach (var (rk, info, bk) in bases)
        {
            var pc = PlaceOf(info.Cell is { } ck && cells.TryGetValue(ck, out var c) ? c.World : info.World).Placed;
            if (Mine(rk)) pc.New++;
            else
            {
                pc.Override++;
                if ((info.Flags & Flags.Deleted) != 0) pc.Deleted++;
            }
            var type = bk is not { } b ? NoBase : Lookup(b)?.Sig ?? BaseNotFound;
            pc.ByBase[type] = pc.ByBase.GetValueOrDefault(type) + 1;
        }
        s.Worlds = worlds.Values.OrderByDescending(w => w.Records).ThenBy(w => w.FormKey, StringComparer.Ordinal).ToList();
        foreach (var p in s.Worlds.Append(s.Interiors))
            p.Cells.Sort((a, b) => a.Records != b.Records ? b.Records.CompareTo(a.Records) : string.CompareOrdinal(a.FormKey, b.FormKey));
        Log.Write($"summary: {t.FileName}: {cells.Count} cells touched in {worlds.Count} worldspaces and the interiors, {placed.Count} placed references, " +
                  $"bases looked up in {found.Count} masters, {sw.Elapsed.TotalSeconds:F1} s");
    }

    static string ByBaseText(PlacedCounts p) =>
        string.Join(", ", p.ByBase.OrderByDescending(b => b.Value).ThenBy(b => b.Key, StringComparer.Ordinal).Select(b => $"{b.Key} {b.Value}"));

    static void PrintPlace(Place p, int cellMax)
    {
        var name = p.FormKey == null ? "Interiors" : $"Worldspace {p.FormKey}{(p.EditorId is { Length: > 0 } e ? " " + SafeText.OneLine(e) : "")} ({(p.Own ? "new" : "override")})";
        Console.WriteLine($"    {name}: {Plural(p.Cells.Count, "cell", "cells")}, {Plural(p.Records, "record", "records")}");
        foreach (var c in Cap(p.Cells, cellMax))
            Console.WriteLine($"      {c.FormKey}{(c.EditorId is { Length: > 0 } ce ? " " + SafeText.OneLine(ce) : "")} ({(c.Own ? "new" : "override")}): {Plural(c.Records, "record", "records")}");
        if (cellMax > 0 && p.Cells.Count > cellMax) Console.WriteLine($"      ... and {p.Cells.Count - cellMax} more cells (raise --max to see them; --max 0 lists them all)");
        var pc = p.Placed;
        if (pc.New + pc.Override > 0)
            Console.WriteLine($"      Placed references: {pc.New} new, {Plural(pc.Override, "override", "overrides")}" +
                              (pc.Deleted > 0 ? $" ({pc.Deleted} deleted)" : "") + $"; by base type: {ByBaseText(pc)}");
    }

    /// <summary>The changed fields, most overrides first, then by type and field name.</summary>
    static IEnumerable<KeyValuePair<(string Type, string Field), List<FieldExample>>> FieldsOrdered(PluginSummary s) =>
        s.Fields.OrderByDescending(f => f.Value.Count).ThenBy(f => f.Key.Type, StringComparer.Ordinal).ThenBy(f => f.Key.Field, StringComparer.Ordinal);

    static IEnumerable<T> Cap<T>(IEnumerable<T> items, int max) => max == 0 ? items : items.Take(max);

    static void PrintText(PluginSummary s, int max, int cellMax)
    {
        Console.WriteLine();
        Console.WriteLine($"{SafeText.OneLine(s.Name)} ({StyleName(s.Style)} plugin{(s.FromArchive != null ? $", from {SafeText.OneLine(s.FromArchive)}" : "")})");
        Console.WriteLine(s.Masters.Count == 0 ? "  Masters: none" : $"  Masters ({s.Masters.Count}):");
        foreach (var (name, style, where) in s.Masters)
            Console.WriteLine($"    {SafeText.OneLine(name)} ({(style is { } st ? StyleName(st) : "style unknown")}), {SafeText.OneLine(where)}");
        Console.WriteLine($"  Records: {Plural(s.Records, "record", "records")} ({s.New} new, {Plural(s.Override, "override", "overrides")}, {s.Deleted} of them deleted)" +
                          (s.Duplicates > 0 ? $"; {Plural(s.Duplicates, "record", "records")} more with the FormID of an earlier one" : ""));
        foreach (var (sig, c) in s.Types.OrderByDescending(t => t.Value.Total).ThenBy(t => t.Key, StringComparer.Ordinal))
            Console.WriteLine($"    {sig}: {c.New} new, {Plural(c.Override, "override", "overrides")}" +
                              (c.Deleted > 0 ? $" ({c.Deleted} deleted)" : "") + (c.Itm > 0 ? $", {c.Itm} ITM" : ""));
        if (s.PastEnd.Count > 0)
            Console.WriteLine("  WARNING: " + IdMap.PastEndText(s.PastEnd.Count, s.PastEnd.Select(p => $"{p.Type} {p.FormId:X8}").ToList()));
        foreach (var w in s.ReadWarnings) Console.WriteLine("  WARNING: " + SafeText.OneLine(w));
        Console.WriteLine($"  ITMs (overrides identical to their master version): {s.Itms.Count}");
        foreach (var g in s.Itms.GroupBy(i => i.Type).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            Console.WriteLine($"    {g.Key} ({g.Count()})");
            foreach (var i in Cap(g, max)) Console.WriteLine($"      {i.FormKey}{(i.EditorId is { Length: > 0 } e ? " " + SafeText.OneLine(e) : "")}");
            if (max > 0 && g.Count() > max) Console.WriteLine($"      ... and {g.Count() - max} more (raise --max to see them; --max 0 lists them all)");
        }
        if (s.NoMaster > 0) Console.WriteLine($"  {Plural(s.NoMaster, "override has", "overrides have")} no master version of the same type (a record the masters no longer have, or one of another type)");
        if (s.NotCompared > 0) Console.WriteLine($"  {Plural(s.NotCompared, "override", "overrides")} couldn't be compared with the master version (run with --log for the reason)");
        Console.WriteLine($"  Changed fields: {Plural(s.Fields.Count, "field", "fields")} changed in {Plural(s.ChangedOverrides, "override", "overrides")}");
        foreach (var ((type, field), list) in FieldsOrdered(s))
        {
            Console.WriteLine($"    {type} {field}: {Plural(list.Count, "override", "overrides")}");
            foreach (var x in Cap(list, max))
                Console.WriteLine($"      {x.FormKey}{(x.EditorId is { Length: > 0 } e ? " " + SafeText.OneLine(e) : "")}: {x.From} -> {x.To}");
            if (max > 0 && list.Count > max) Console.WriteLine($"      ... and {list.Count - max} more (raise --max to see them; --max 0 lists them all)");
        }
        if (s.Unused.Count > 0)
        {
            Console.WriteLine($"  Not used by the game: {Plural(s.Unused.Count, "script property value", "script property values")} of partial quests; {PartialQuest.Fact}");
            foreach (var (key, eid, u) in Cap(s.Unused, max))
                Console.WriteLine($"      {key}{(eid is { Length: > 0 } ? " " + SafeText.OneLine(eid) : "")}: {u.Holds}; {u.Instead}");
            if (max > 0 && s.Unused.Count > max) Console.WriteLine($"      ... and {s.Unused.Count - max} more (raise --max to see them; --max 0 lists them all)");
        }
        var interior = s.Interiors.Cells.Count > 0 || s.Interiors.Placed.New + s.Interiors.Placed.Override > 0;
        Console.WriteLine(s.CellCount == 0 && !interior && s.Worlds.Count == 0 ? "  Cells touched: none"
            : $"  Cells touched: {Plural(s.CellCount, "cell", "cells")} ({Plural(s.Worlds.Count, "worldspace", "worldspaces")}, {s.Interiors.Cells.Count} interior)");
        foreach (var w in s.Worlds) PrintPlace(w, cellMax);
        if (interior) PrintPlace(s.Interiors, cellMax);
        foreach (var u in s.Unread) Console.WriteLine($"  not read: {SafeText.OneLine(u)}");
    }

    static string Json(string version, List<PluginSummary> summaries, int max, LoadOrderSetup lo, List<LoadOrderInput.LeftOutInput> leftOut)
    {
        JsonNode Plugin(PluginSummary s)
        {
            var o = Whole(s);
            if (s.Unused.Count > 0)   // 0.38.0: only when there is one
                o["unusedScriptProperties"] = new JsonObject
                {
                    ["count"] = s.Unused.Count,
                    ["examples"] = new JsonArray(Cap(s.Unused, max).Select(x =>
                    {
                        var u = FindCommand.UnusedJson(x.Value, s.Name);
                        (u["formKey"], u["editorId"]) = (x.FormKey, x.EditorId);
                        return (JsonNode)u;
                    }).ToArray()),
                };
            return o;
        }
        JsonObject Whole(PluginSummary s) => new()
        {
            ["name"] = s.Name,
            ["style"] = StyleName(s.Style),
            ["fromArchive"] = s.FromArchive,
            ["masters"] = new JsonArray(s.Masters.Select(m => (JsonNode)new JsonObject
            {
                ["name"] = m.Name, ["style"] = m.Style is { } st ? StyleName(st) : null, ["found"] = m.Where != "not found",
            }).ToArray()),
            ["records"] = s.Records,
            ["types"] = new JsonArray(s.Types.OrderByDescending(t => t.Value.Total).ThenBy(t => t.Key, StringComparer.Ordinal).Select(t => (JsonNode)new JsonObject
            {
                ["type"] = t.Key, ["new"] = t.Value.New, ["override"] = t.Value.Override, ["deleted"] = t.Value.Deleted, ["itm"] = t.Value.Itm,
            }).ToArray()),
            ["itms"] = new JsonObject
            {
                ["count"] = s.Itms.Count,
                ["notCompared"] = s.NotCompared,
                ["noMaster"] = s.NoMaster,
                ["examples"] = new JsonArray(s.Itms.GroupBy(i => i.Type).OrderBy(g => g.Key, StringComparer.Ordinal).SelectMany(g => Cap(g, max))
                    .Select(i => (JsonNode)new JsonObject { ["formKey"] = i.FormKey, ["editorId"] = i.EditorId, ["type"] = i.Type }).ToArray()),
            },
            ["changedOverrides"] = s.ChangedOverrides,
            ["fields"] = new JsonArray(FieldsOrdered(s).Select(f => (JsonNode)new JsonObject
            {
                ["type"] = f.Key.Type, ["field"] = f.Key.Field, ["count"] = f.Value.Count,
                ["examples"] = new JsonArray(Cap(f.Value, max).Select(x => (JsonNode)new JsonObject
                {
                    ["formKey"] = x.FormKey, ["editorId"] = x.EditorId, ["from"] = x.From, ["to"] = x.To,
                }).ToArray()),
            }).ToArray()),
            ["worldspaces"] = new JsonArray(s.Worlds.Select(w => (JsonNode)new JsonObject
            {
                ["formKey"] = w.FormKey, ["editorId"] = w.EditorId, ["own"] = w.Own, ["cells"] = Cells(w), ["placed"] = Placed(w.Placed),
            }).ToArray()),
            ["interiors"] = new JsonObject { ["cells"] = Cells(s.Interiors), ["placed"] = Placed(s.Interiors.Placed) },
            ["unread"] = new JsonArray(s.Unread.Select(u => (JsonNode)u).ToArray()),
            ["pastMasterList"] = new JsonObject
            {
                ["count"] = s.PastEnd.Count,
                ["examples"] = new JsonArray(Cap(s.PastEnd, max).Select(p => (JsonNode)new JsonObject
                {
                    ["formId"] = p.FormId.ToString("X8"), ["type"] = p.Type, ["editorId"] = p.EditorId,
                }).ToArray()),
            },
            ["readWarnings"] = new JsonArray(s.ReadWarnings.Select(w => (JsonNode)SafeText.OneLine(w)).ToArray()),
        };
        static JsonArray Cells(Place p) => new(p.Cells.Select(c => (JsonNode)new JsonObject
        {
            ["formKey"] = c.FormKey, ["editorId"] = c.EditorId, ["own"] = c.Own, ["records"] = c.Records,
        }).ToArray());
        static JsonObject Placed(PlacedCounts p)
        {
            var byBase = new JsonObject();
            foreach (var (k, v) in p.ByBase.OrderByDescending(b => b.Value).ThenBy(b => b.Key, StringComparer.Ordinal)) byBase[k] = v;
            return new JsonObject { ["new"] = p.New, ["override"] = p.Override, ["deleted"] = p.Deleted, ["byBase"] = byBase };
        }
        var root = new JsonObject
        {
            ["tool"] = "sf-mod-check summary",
            ["version"] = version,
            ["plugins"] = new JsonArray(summaries.Select(Plugin).ToArray()),
            ["loadOrderProblems"] = new JsonArray(lo.Problems.Select(p => (JsonNode)p).ToArray()),
            ["recordsNotRead"] = new JsonArray(lo.NotRead.Select(p => (JsonNode)p).ToArray()),
            ["leftOut"] = new JsonArray(leftOut.Select(l => (JsonNode)new JsonObject { ["input"] = l.Input, ["why"] = l.Why }).ToArray()),
            ["result"] = "done",
        };
        return root.ToJsonString(Indented);
    }
}
