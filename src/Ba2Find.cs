// sf-mod-check ba2 find (0.27.0): which loaded archives and loose folders hold a file name (or a glob of them), in
// the order the game loads them, and which copy wins. Design: NOTES.md "0.27.0", part C.
//   sf-mod-check ba2 find <pattern> [--plugins <Plugins.txt> | --mo2 <folder> [--profile <name>]] [--data <Data folder>]
//                         [--extra-data <folder>] [--ini <file>]... [--language <xx>] [--archives <folder>] [--max <n>]
//                         [--json] [--quiet] [--verbose] [--log <file>]
// The archives are found exactly as check and conflict find them (AssetIndex.Build: the INIs' archives, then each
// plugin's "<plugin> - *.ba2" in plugin order, other-language voices and console archives skipped), and each one's name table is read once.
// The winner of a name: a loose file in the first folder that has it beats every archive; else the last archive in
// load order that holds it. A texture (DX10) archive serves only .dds names. --archives adds the .ba2 files of a
// folder that the load order didn't load, listed as "not loaded"; they never win.
// Exit 0 = at least one name matched, 1 = nothing matched, 2 = could not run.
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SfModCheck.Conflict;

namespace SfModCheck;

public static class Ba2Find
{
    public const string Usage =
        "usage: sf-mod-check ba2 find <pattern> [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]] [--data <Data folder>]\n" +
        "                             [--extra-data <folder>] [--ini <file>]... [--language <xx>] [--archives <folder>] [--max <n>]\n" +
        "                             [--json] [--quiet] [--verbose] [--log <file>]\n" +
        LoadOrderInput.VortexUsage +
        "  Lists which archives (.ba2) the game loads and which loose folders hold a file, in load order, and marks the\n" +
        "  copy the game uses: a loose file beats every archive, and a later archive beats an earlier one. A loose file\n" +
        "  replaces an archived copy only when an INI's [Archive] section sets bInvalidateOlderFiles=1 and has an empty\n" +
        "  sResourceDataDirsFinal= line. Without both, a note says the game may use the archived copy.\n" +
        "  <pattern>     a file name as the game sees it (\"sound\\voice\\mymod.esm\\npcmguard\\0001a2b3_1.wem\"), or a glob:\n" +
        "                * matches any characters (folders included) and ? one character. Case doesn't matter, and / is\n" +
        "                the same as \\. A name with no folder that doesn't start with * (\"quest.pex\") is the whole file name\n" +
        "                in any folder. Quote it so the shell doesn't expand it.\n" +
        "  --plugins     the load order (default: the game's own Plugins.txt); --mo2 reads an MO2 profile instead\n" +
        "  --extra-data  a folder searched before Data for archives and loose files\n" +
        "  --ini         another INI whose [Archive] lists and loose-file keys count (after Starfield.ini and StarfieldCustom.ini)\n" +
        "  --language    the voice language whose archives load (default en); other languages' voice archives are skipped,\n" +
        "                and so are Xbox and PlayStation archives\n" +
        "  --archives    also search every .ba2 in this folder that the load order doesn't load (shown as not loaded;\n" +
        "                they never win). Use it to search a mod's archives before it is installed.\n" +
        "  --max         list at most this many file names (default 100; 0 lists them all). The counts stay complete.\n" +
        "A texture (DX10) archive serves only .dds files; another name in one is listed but can't win.\n" +
        "Exit 0 = at least one file matched, 1 = nothing matched, 2 = could not run.";

    public const int DefaultMax = 100;

    public static readonly CommandSpec Spec = new("ba2 find", "Say which archives and loose folders hold a file, and which copy the game uses.")
    {
        Help = "Searches the archives the load order loads and the loose files, lists every copy in load order and marks the one that wins. It changes nothing.",
        Arguments =
        [
            new("pattern", "A file name under Data as the game sees it, such as sound\\voice\\mymod.esm\\npcmguard\\0001a2b3_1.wem, or a pattern in which * stands for any " +
                           "characters (folders included) and ? for one. A name with no folder that doesn't start with * is matched against the whole file name in every folder. " +
                           "Letter case is ignored, and / is the same as \\.", Accepts.Text) { Required = true },
        ],
        Options =
        [
            ..LoadOrderInput.Options(),
            CommonOptions.Ini with { Help = "Also read this INI's [Archive] section, for the archives the game loads and for whether loose files replace archived ones." },
            CommonOptions.Language,
            new("--archives", "Also search every .ba2 in this folder that the load order doesn't load. Those copies are shown as not loaded and never win.", Accepts.Folder)
                { What = "a folder of .ba2 files" },
            new("--max", "List at most this many file names. 0 lists them all. The counts stay complete.", Accepts.Integer)
                { What = "a number of file names (0 = all)", Example = "20", Minimum = 0, Default = $"{DefaultMax}" },
            new("--json", "Print one JSON object.", Accepts.Switch),
            CommonOptions.Quiet with { Help = "Leave out the tool's name and version line and the heading." },
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Json, "stdout") { With = ["--json"] }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "At least one file matched."),
            new(1, ExitResult.Attention, "No file matched."),
            new(2, ExitResult.Failed, "It could not run."),
        ],
    };

    /// <summary>One copy of a matched name: in an archive (Archive set) or loose (Path set).</summary>
    internal sealed record Holder(string Kind, string? Archive, string? Path, string Why, string? Type, bool Loaded, bool Served)
    {
        public bool Winner { get; set; }
        /// <summary>With a Vortex load order: why this archive may not be the one the game loads; else null.</summary>
        public string? Doubt { get; init; }
    }

    /// <summary>An archive to search, in order: loaded ones first (load order), then the --archives ones.</summary>
    sealed record Source(string Path, string Type, string Why, bool Loaded, string? Doubt = null)
    {
        /// <summary>The left-out plugin that would load this archive (WithLeftOut); else null.</summary>
        public string? LeftOut { get; init; }
    }

    /// <summary>The load order with the plugins that were left out (it isn't known which staged copy wins) and those skipped
    /// for want of one of them as a master, each at its own place, so their archives can be told apart from the ones that
    /// load before them. Null when none was left out.</summary>
    static List<string>? WithLeftOut(LoadOrderInput input)
    {
        if (input.Vortex is not { } vortex || !vortex.LeftOut.Any()) return null;
        var order = input.Order();
        var listed = vortex.Plugins.Where(p => p.Enabled).Select(p => p.Name).ToList();
        // any staged copy will do: only the order is wanted
        var lo = input.Build(order with { Listed = [.. listed, .. order.Listed.Except(listed, StringComparer.OrdinalIgnoreCase)] });
        try { return lo.Plugins.Select(p => p.FileName).ToList(); }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    /// <summary>With a Vortex load order, an archive that two staged mods hold with different content is searched in the
    /// winner's copy, or in every copy, each in doubt, when the winner isn't known.</summary>
    static IEnumerable<Source> Copies(Source s, LoadOrderInput input, StringComparison cmp)
    {
        var name = Path.GetFileName(s.Path);
        string TypeOf(string path)
        {
            try { return Ba2Names.Type(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return s.Type; }   // named as unreadable when its names are read
        }
        if (input.Vortex?.CopiesOf(name) is not { } two || !two.All.Any(c => c.Path.Equals(s.Path, cmp)))
            return [s with { Doubt = InData(s.Path, input, cmp) ? input.Vortex?.MayGo(name) : null }];
        if (two.Winner != null) return [s with { Path = two.Winner, Type = TypeOf(two.Winner) }];
        return two.All.Select(c => s with { Path = c.Path, Type = TypeOf(c.Path), Why = $"{s.Why}, the copy of mod {c.Mod}", Doubt = NotKnown(name, two) });
    }

    static bool InData(string path, LoadOrderInput input, StringComparison cmp) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(input.DataDir) + Path.DirectorySeparatorChar, cmp);

    static string NotKnown(string file, VortexOrder.Copies two) => $"{two.In(file)}: {two.Why}";

    /// <summary>Marks the copy the game uses. With a Vortex load order nothing is marked when that isn't known, and the
    /// reason is returned; else null.</summary>
    static string? MarkWinner(string name, List<Holder> holders, string? wouldWin, LoadOrderInput input, StringComparison cmp)
    {
        var win = holders.LastOrDefault(h => h.Kind == "loose");
        if (win == null)
        {
            win = holders.LastOrDefault(h => h.Kind == "archive" && h.Loaded && h.Served);
            if (win != null && (win.Doubt ?? wouldWin) is { } doubt) return doubt;
        }
        else if (input.Vortex?.CopiesOf(name) is { } two && two.All.Any(c => c.Path.Equals(win.Path, cmp)))
        {
            // the mods' folders are in one order, which can't always put each file's own winner first
            win = holders.FirstOrDefault(h => h.Kind == "loose" && two.Winner != null && two.Winner.Equals(h.Path, cmp));
            if (win == null) return NotKnown(name, two);
        }
        else if (InData(win.Path!, input, cmp) && input.Vortex?.MayGo(name) is { } why) return why;
        if (win != null) win.Winner = true;
        return null;
    }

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
        ["tool"] = "sf-mod-check ba2 find", ["version"] = version, ["result"] = "cannot run", ["error"] = why,
    }.ToJsonString(Indented);

    /// <summary>Why a pattern can't be used, or null. A name that leaves Data (rooted, a drive, ..) is never a file the
    /// game loads, and isn't looked up loose.</summary>
    internal static string? BadPattern(string normalized)
    {
        if (normalized.Length == 0) return "it is empty";
        if (normalized.Contains(':') || Path.IsPathRooted(normalized)) return "it names a drive or a rooted path, not a file under Data";
        if (normalized.Split('\\').Any(s => s == "..")) return "it has a .. part, which leaves Data";
        if (normalized.EndsWith('\\')) return "it ends in a folder separator; add a file name or *";
        return null;
    }

    static int RunLogged(string[] a, string version, string byline, out bool resultPrinted, out string cantWhy)
    {
        resultPrinted = false;
        cantWhy = "bad arguments; see the message above";
        string? pattern = null, archivesDir = null, logFile = null;
        var inis = new List<string>();
        string language = "en";
        bool quiet = false, verbose = false, json = false;
        int max = DefaultMax;
        using var input = new LoadOrderInput(command: "ba2 find");
        var reader = new OptionReader(Spec);
        input.Register(reader);
        reader.Value("--ini", inis.Add);
        reader.Value("--language", v =>
        {
            if (v.Length is < 2 or > 6 || !v.All(char.IsAsciiLetter))
                return new($"--language needs a voice language code as in the archive names (en, de, fr, es, it, ja, pl, ptbr, zhhans), not \"{SafeText.OneLine(v)}\"", "--language needs a language code");
            language = v;
            return null;
        });
        reader.Value("--archives", v => { archivesDir = v; });
        reader.Value("--max", v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out max) ? null
            : new ArgProblem($"--max needs a whole number of file names, 0 or more (0 lists them all), not \"{SafeText.OneLine(v)}\".", "--max needs a whole number"));
        reader.Value("--log", v => { logFile = v; });
        reader.Switch("--json", () => json = true);
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Argument(v =>
        {
            if (pattern != null) return new($"ba2 find takes one pattern; got another: {SafeText.OneLine(v)}", ShowUsage: true);
            pattern = v;
            return null;
        });
        if (reader.Read(a, out var help) is { } problem)
        {
            problem.Print(Usage);
            cantWhy = problem.Why ?? cantWhy;
            return 2;
        }
        if (help) { Console.WriteLine(Usage); return 0; }
        if (string.IsNullOrWhiteSpace(pattern))
        {
            Console.Error.WriteLine("ba2 find needs a file name or a glob, for example: sf-mod-check ba2 find \"sound\\voice\\mymod.esm\\*\"");
            Console.Error.WriteLine(Usage);
            cantWhy = "no pattern given";
            return 2;
        }
        var wanted = Ba2Names.Normalize(pattern.Trim());
        if (BadPattern(wanted) is { } bad)
        {
            Console.Error.WriteLine($"ba2 find: the pattern \"{SafeText.OneLine(pattern)}\" can't be used: {bad}. Give a name under Data, such as \"meshes\\mymod\\*.nif\".");
            cantWhy = "the pattern can't be used";
            return 2;
        }
        if (archivesDir != null && !Directory.Exists(archivesDir))
        {
            Console.Error.WriteLine($"ba2 find: there is no folder {SafeText.OneLine(archivesDir)} for --archives. Give the folder that holds the .ba2 files (a path with spaces needs quotes).");
            cantWhy = "the --archives folder doesn't exist";
            return 2;
        }
        bool glob = wanted.IndexOfAny(['*', '?']) >= 0;
        var match = Ba2Command.Glob(wanted);
        // 0.36.0: a name with no folder is the file's name in any folder (a leading * already reaches every folder)
        bool anyFolder = !wanted.Contains('\\') && !wanted.StartsWith('*');
        bool Named(string name)
        {
            var part = anyFolder ? name[(name.LastIndexOf('\\') + 1)..] : name;
            return glob ? match.IsMatch(part) : part == wanted;
        }

        if (!quiet && !json) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        if (logFile != null && Log.ToFile(logFile, Log.KeepInis(inis)) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
        Log.Write($"sf-mod-check {version} ba2 find on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        if (!input.Resolve(out var why)) { cantWhy = why; return 2; }
        if (AssetIndex.IniProblem(inis) is { } badIni) { Console.Error.WriteLine(badIni.Message); cantWhy = badIni.Why; return 2; }

        var sw = Stopwatch.StartNew();
        LoadOrderSetup lo;
        try { lo = input.Build(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            cantWhy = $"the load order can't be read: {e.GetType().Name}";
            Console.Error.WriteLine($"can't read the load order: {e.Message} Check that this account can read that file or folder, and try again.");
            Log.Write($"stopped: reading the load order: {e}");
            return 2;
        }
        List<string> plugins;
        try { plugins = lo.Plugins.Select(p => p.FileName).ToList(); }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
        Log.Write($"loaded {plugins.Count} plugins ({SafeText.OneLine(lo.OrderSource)}), {lo.ProblemCounts}");
        lo.LogProblems();

        // the archives, as check and conflict find them (types only: the names are read once below)
        var iniFiles = AssetIndex.DefaultInis(input.DataDir, inis);
        var index = AssetIndex.Build(plugins, input.AssetDirs, iniFiles, language, names: false);
        var looseReplaces = AssetIndex.LooseFilesReplaceArchives(iniFiles);
        var cmp = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var pathCase = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var loads = new HashSet<string>(index.ArchivesInLoadOrder().Select(x => x.Path), cmp);
        var withLeftOut = WithLeftOut(input);
        string? Without(string archive) => loads.Contains(archive) ? null
            : withLeftOut!.FirstOrDefault(p => Path.GetFileName(archive).StartsWith(Path.GetFileNameWithoutExtension(p) + " - ", StringComparison.OrdinalIgnoreCase));
        var sources = (withLeftOut == null ? index : AssetIndex.Build(withLeftOut, input.AssetDirs, iniFiles, language, names: false))
            .ArchivesInLoadOrder().SelectMany(x => Copies(new Source(x.Path, x.Type, x.Why, true) { LeftOut = Without(x.Path) }, input, pathCase)).ToList();
        var unreadable = index.Unreadable.Select(u => (Archive: u.Archive, Why: u.Why)).ToList();
        if (archivesDir != null)
        {
            var seen = new HashSet<string>(sources.Select(s => Path.GetFullPath(s.Path)), cmp);
            var extra = Directory.EnumerateFiles(archivesDir, "*.ba2", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0, IgnoreInaccessible = true })
                .Where(f => !seen.Contains(Path.GetFullPath(f))).Order(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var f in extra)
            {
                try
                {
                    var type = Ba2Names.Type(f);
                    if (type is not ("GNRL" or "DX10")) { unreadable.Add((Path.GetFileName(f), $"its type \"{SafeText.OneLine(type)}\" is not GNRL or DX10")); continue; }
                    sources.Add(new Source(f, type, $"not loaded: in --archives {Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(archivesDir)))}", false));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { unreadable.Add((Path.GetFileName(f), e.Message)); }
            }
            Log.Write($"--archives {archivesDir}: {extra.Count} archives the load order doesn't load");
        }

        // name -> its holders, archives in order
        var found = new SortedDictionary<string, List<Holder>>(StringComparer.Ordinal);
        int archivesRead = 0;
        var archivesWithMatch = new HashSet<string>(cmp);
        var wouldWin = new Dictionary<string, string>(StringComparer.Ordinal);   // a later archive whose plugin was left out has the file
        foreach (var s in sources)
        {
            var name = Path.GetFileName(s.Path);
            List<string> names;
            try { names = Ba2Names.Read(s.Path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                unreadable.Add((name, e.Message));
                Log.Write($"ba2 find: archive {name} could not be read: {e.Message}");
                continue;
            }
            if (s.LeftOut != null)
            {
                foreach (var n in names.Where(n => Named(n) && (s.Type != "DX10" || n.EndsWith(".dds", StringComparison.Ordinal))))
                    wouldWin[n] = $"{name} has it too and loads later, but its plugin {s.LeftOut} was left out (see the load-order problem)";
                Log.Write($"ba2 find: {name}: its plugin {s.LeftOut} was left out");
                continue;
            }
            archivesRead++;
            int hits = 0;
            foreach (var n in names.Distinct(StringComparer.Ordinal))
            {
                if (!Named(n)) continue;
                hits++;
                bool served = s.Type != "DX10" || n.EndsWith(".dds", StringComparison.Ordinal);
                if (s.Loaded && served) wouldWin.Remove(n);
                if (!found.TryGetValue(n, out var list)) found[n] = list = new();
                list.Add(new Holder("archive", name, null, s.Why, s.Type, s.Loaded, served) { Doubt = s.Doubt });
            }
            if (hits > 0) archivesWithMatch.Add(s.Path);
            Log.Write($"ba2 find: {name} ({s.Type}{(s.Loaded ? "" : ", not loaded")}): {names.Count:N0} names, {hits:N0} matched");
        }

        // loose files: the first folder (--extra-data, MO2's folders) wins over a later one (Data last)
        var looseHits = new Dictionary<string, List<(string Dir, string Path)>>(StringComparer.Ordinal);
        var loosewith = new HashSet<string>(cmp);
        foreach (var dir in index.LooseDirs)
        {
            var t = Stopwatch.StartNew();
            int hits = 0;
            foreach (var (rel, full) in Loose(index, dir, wanted, glob || anyFolder, Named))
            {
                if (!looseHits.TryGetValue(rel, out var l)) looseHits[rel] = l = new();
                if (l.Any(x => cmp.Equals(x.Dir, dir))) continue;   // two spellings of one name (Linux): the first one
                l.Add((dir, full));
                hits++;
            }
            if (hits > 0) loosewith.Add(dir);
            Log.Write($"ba2 find: loose folder {dir}: {hits:N0} matched ({t.Elapsed.TotalSeconds:F1} s)");
        }
        foreach (var (rel, list) in looseHits)
        {
            if (!found.TryGetValue(rel, out var holders)) found[rel] = holders = new();
            // shown lowest priority first, so the winner is the last loose line
            var loose = Enumerable.Reverse(list).Select(x => new Holder("loose", null, x.Path, $"loose file in {x.Dir}", null, true, true)).ToList();
            var at = holders.FindIndex(h => !h.Loaded);
            holders.InsertRange(at < 0 ? holders.Count : at, loose);
        }
        var notSettled = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (n, holders) in found)
            if (MarkWinner(n, holders, wouldWin.GetValueOrDefault(n), input, pathCase) is { } open) notSettled[n] = open;
        // a loose copy wins over a loaded archive's copy only with the loose-file INI setting (see the note below)
        int looseOverArchive = found.Values.Count(hs => hs.Any(h => h.Kind == "loose") && hs.Any(h => h.Kind == "archive" && h.Loaded && h.Served));
        var looseNote = looseReplaces || looseOverArchive == 0 ? null
            : $"note: {looseOverArchive:N0} name{(looseOverArchive == 1 ? " is" : "s are")} both loose and in a loaded archive. A loose file replaces the archived copy only when an INI sets [Archive] bInvalidateOlderFiles=1 and sResourceDataDirsFinal= (the usual setup for loose-file mods), and the INIs read don't, so the game may use the archived copy instead (add yours with --ini{(input.Mo2 != null ? "; an MO2 profile's own INI files aren't read" : "")})";

        // 0.36.1: a file that nothing above holds, but a console archive does
        var consoleNotes = index.ConsoleArchives.SelectMany(a => index.ConsoleNames(a).Where(n => Named(n) && !found.ContainsKey(n)).Select(n => (Name: n, Archive: a)))
            .GroupBy(x => x.Name, x => x.Archive).GroupBy(g => AssetIndex.ConsoleOnly(g)!)
            .Select(g => $"note: {g.Count():N0} matching file{(g.Count() == 1 ? " is" : "s are")} {SafeText.OneLine(g.Key)}").ToList();
        foreach (var n in consoleNotes) Log.Write($"ba2 find: {n}");

        var shown = max == 0 ? found.ToList() : found.Take(max).ToList();
        var total = found.Count;
        resultPrinted = true;
        var summary = $"{total:N0} file{(total == 1 ? "" : "s")} matched in {archivesWithMatch.Count:N0} of {archivesRead:N0} archive{(archivesRead == 1 ? "" : "s")} and {loosewith.Count:N0} loose folder{(loosewith.Count == 1 ? "" : "s")}" +
                      (notSettled.Count == 0 ? "" : $"; {notSettled.Count:N0} not settled (no copy is known to win)");
        if (json)
            Console.WriteLine(Json(version, pattern, lo.OrderSource, shown, total, archivesRead, index.Skipped, unreadable, looseReplaces, lo,
                input.Vortex, notSettled));
        else
        {
            if (!quiet)
                Console.WriteLine($"sf-mod-check {version} ba2 find: {SafeText.OneLine(pattern)} in {plugins.Count} plugins ({SafeText.OneLine(lo.OrderSource)})");
            foreach (var (n, holders) in shown)
            {
                Console.WriteLine(SafeText.OneLine(n));
                for (int k = 0; k < holders.Count; k++) Console.WriteLine($"  {k + 1}. {Line(holders[k])}");
                if (notSettled.TryGetValue(n, out var open)) Console.WriteLine($"  not settled: {SafeText.OneLine(open)}");
            }
            if (total > shown.Count) Console.WriteLine($"... and {total - shown.Count:N0} more (raise --max to see them; --max 0 lists them all)");
            foreach (var (u, w) in unreadable) Console.WriteLine($"unreadable: {SafeText.OneLine(u)}: {SafeText.OneLine(w)}");
            // a plugin that didn't load has its archives left out, so the problems are shown (code review 0.27.0 round 7)
            foreach (var l in lo.ProblemLines) Console.WriteLine(l);
            if (looseNote != null) Console.WriteLine(looseNote);
            foreach (var n in consoleNotes) Console.WriteLine(n);
            foreach (var n in input.Vortex?.Notes ?? []) Console.WriteLine($"note: {SafeText.OneLine(n)}");
            var problems = ProblemSuffix(lo.Problems) + lo.NotReadPart;
            Console.WriteLine(total == 0
                ? $"RESULT: NOT FOUND (no file matches {SafeText.OneLine(pattern)} in {archivesRead:N0} archive{(archivesRead == 1 ? "" : "s")} and {index.LooseDirs.Count:N0} loose folder{(index.LooseDirs.Count == 1 ? "" : "s")}{problems})"
                : $"RESULT: {summary}{problems}");
        }
        Log.Write($"result: {summary}, {unreadable.Count} unreadable, exit code {(total > 0 ? 0 : 1)}, {sw.Elapsed.TotalSeconds:F1} s");
        return total > 0 ? 0 : 1;
    }

    /// <summary>The RESULT line's load-order part: the problem count, and how many plugins didn't load (listed but
    /// not found, or skipped), whose archives are left out. Other problems (a plugin listed before its master, a
    /// BlueprintShips master, an MO2 profile line) don't leave a plugin out (code review 0.27.0 round 8).</summary>
    internal static string ProblemSuffix(IReadOnlyList<string> problems)
    {
        if (problems.Count == 0) return "";
        var text = $"; {problems.Count:N0} load-order problem{(problems.Count == 1 ? "" : "s")}";
        int left = problems.Count(p => p.Contains(": listed but not found in ", StringComparison.Ordinal) || p.Contains(", plugin skipped", StringComparison.Ordinal));
        return left == 0 ? text
            : text + (left == 1 ? ", and 1 plugin that didn't load has its archives left out" : $", and {left:N0} plugins that didn't load have their archives left out");
    }

    static string Line(Holder h)
    {
        var text = h.Kind == "loose"
            ? $"loose: {SafeText.OneLine(h.Path!)}"
            : $"{SafeText.OneLine(h.Archive!)} ({SafeText.OneLine(h.Why)}{(h.Type == "DX10" ? ", texture archive" : "")}{(h.Served ? "" : ", not served from a texture archive")})";
        return h.Winner ? $"{text}   <- wins" : text;
    }

    /// <summary>The loose files under dir that the pattern names, as (normalized name, full path). An exact name is
    /// looked up as the assets check looks it up; a walk (a glob, or a name with no folder) goes only below the
    /// pattern's fixed folder prefix (all of dir when it has none), recursively, linked files and folders included.</summary>
    static IEnumerable<(string Rel, string Full)> Loose(AssetIndex index, string dir, string wanted, bool walked, Func<string, bool> named)
    {
        if (!Directory.Exists(dir)) yield break;
        if (!walked)
        {
            // a part ending in a dot or a space never counts loose, as in the assets check (Windows trims it)
            if (AssetIndex.OddPart(wanted)) yield break;
            string? f = null;
            try { f = index.LooseFile(dir, wanted); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { }
            if (f != null) yield return (wanted, f);
            yield break;
        }
        var parts = wanted.Split('\\');
        var fixedParts = parts.TakeWhile(p => p.IndexOfAny(['*', '?']) < 0).ToList();
        if (fixedParts.Count == parts.Length) fixedParts.RemoveAt(fixedParts.Count - 1);   // a name with no folder: its one part
        var starts = Folders(dir, fixedParts);
        if (fixedParts.Count == 0) Log.Write($"ba2 find: the pattern names no folder, so all of {dir} is walked");
        // Linked files and folders (symlinks, junctions, a mod manager's symlink deployment) count, as they do for an
        // exact name (code review 0.27.0 round 7); a link back to a folder it is inside isn't followed, and the depth
        // cap stops any other loop of links.
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0, MatchCasing = MatchCasing.CaseInsensitive,
            MaxRecursionDepth = 32,
        };
        var results = new List<(string, string)>();
        // the real folders the walk is in: the loose folder's own target, and each link followed (by its path), so a
        // link to one of them, or to a folder above one, isn't followed again (code review 0.27.0 round 8)
        var rootReal = RealFolder(dir);
        var followed = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var start in starts)
        {
            string[] tops = [rootReal, RealFolder(start)];   // a fixed prefix folder may itself be a link
            try
            {
                var walk = new System.IO.Enumeration.FileSystemEnumerable<string>(start, (ref System.IO.Enumeration.FileSystemEntry e) => e.ToFullPath(), opts)
                {
                    ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => !e.IsDirectory && LinkedFileExists(ref e),
                    ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => Follow(dir, tops, followed, ref e),
                };
                foreach (var f in walk)
                {
                    var rel = Ba2Names.Normalize(Path.GetRelativePath(dir, f));
                    if (!AssetIndex.OddPart(rel) && named(rel)) results.Add((rel, f));   // as the exact-name path
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"ba2 find: {start} could not be listed ({e.Message})"); }
        }
        foreach (var r in results.OrderBy(r => r.Item1, StringComparer.Ordinal).ThenBy(r => r.Item2, StringComparer.Ordinal)) yield return r;
    }

    /// <summary>A file the glob walk lists: a linked file counts only when its target exists (a deployment whose
    /// staging folder was moved leaves links to nothing, which the game can't read; code review 0.27.0 round 8).</summary>
    static bool LinkedFileExists(ref System.IO.Enumeration.FileSystemEntry e)
    {
        if ((e.Attributes & FileAttributes.ReparsePoint) == 0) return true;
        var path = e.ToFullPath();
        try
        {
            var target = File.ResolveLinkTarget(path, true);
            if (target == null || target.Exists) return true;   // a reparse point that isn't a link (a OneDrive file) is an ordinary file
            Log.Write($"ba2 find: the link {path} points to {target.FullName}, which doesn't exist, so it isn't listed");
            return false;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log.Write($"ba2 find: the link {path} could not be read ({x.Message})"); return false; }
    }

    /// <summary>A folder's real path: its link target when the folder itself is a link, else the folder.</summary>
    static string RealFolder(string dir)
    {
        string real = dir;
        try { if (Directory.ResolveLinkTarget(dir, true) is { } t) real = t.FullName; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(real));
    }

    /// <summary>Whether the glob walk goes into a folder: yes, unless it is a link to a folder the walk is already in
    /// (or one above it): the folder it sits in, the loose folder or walk start's real folder, or the target of a link
    /// followed on the way to it. That would loop.</summary>
    static bool Follow(string root, string[] tops, Dictionary<string, string> followed, ref System.IO.Enumeration.FileSystemEntry e)
    {
        if ((e.Attributes & FileAttributes.ReparsePoint) == 0) return true;
        var path = Path.TrimEndingDirectorySeparator(e.ToFullPath());
        FileSystemInfo? target;
        try { target = Directory.ResolveLinkTarget(path, true); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log.Write($"ba2 find: the link {path} could not be read ({x.Message})"); return false; }
        if (target == null) return true;   // a reparse point that isn't a link (a OneDrive folder) is an ordinary folder
        if (!target.Exists) { Log.Write($"ba2 find: the link {path} points to {target.FullName}, which doesn't exist"); return false; }
        var real = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.FullName));
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        bool Under(string p, string top) => p.Equals(top, cmp) || p.StartsWith(top + Path.DirectorySeparatorChar, cmp);
        bool Inside(string p) => Under(Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)), real);
        // the links followed on the way here are those whose path this one is under
        bool loops = Inside(path) || Inside(root) || tops.Any(Inside)
                     || followed.Any(f => Under(path, f.Key) && Inside(f.Value));
        if (loops) { Log.Write($"ba2 find: the link {path} points to {real}, a folder the walk is already in, so it isn't followed"); return false; }
        followed[path] = real;
        return true;
    }

    /// <summary>The folders under dir that a fixed folder path names, each part matched without regard to case (several
    /// on Linux when two folders differ only in case). Linked folders count.</summary>
    static List<string> Folders(string dir, List<string> parts)
    {
        var at = new List<string> { dir };
        var ci = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var part in parts)
        {
            if (part is "" or ".") continue;
            var next = new List<string>();
            foreach (var d in at)
            {
                try { next.AddRange(Directory.EnumerateDirectories(d, part, ci).Where(x => string.Equals(Path.GetFileName(x), part, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Log.Write($"ba2 find: {d} could not be listed ({e.Message})"); }
            }
            at = next;
            if (at.Count == 0) break;
        }
        return at;
    }

    static string Json(string version, string pattern, string source, List<KeyValuePair<string, List<Holder>>> shown, int total, int archivesRead,
                       List<(string Archive, string Why)> skipped, List<(string Archive, string Why)> unreadable, bool looseReplaces,
                       LoadOrderSetup lo, VortexOrder? vortex, Dictionary<string, string> notSettled)
    {
        var files = new JsonArray();
        foreach (var (n, holders) in shown)
        {
            var hs = new JsonArray();
            foreach (var h in holders)
            {
                var o = new JsonObject { ["kind"] = h.Kind };
                if (h.Kind == "archive") o["archive"] = h.Archive;
                else o["path"] = h.Path;
                o["why"] = h.Why;
                o["type"] = h.Type;
                o["loaded"] = h.Loaded;
                o["served"] = h.Served;
                o["winner"] = h.Winner;
                hs.Add(o);
            }
            var file = new JsonObject { ["name"] = n, ["holders"] = hs };
            if (vortex?.ModlistFile != null) file["notSettled"] = notSettled.GetValueOrDefault(n);
            files.Add(file);
        }
        var root = new JsonObject
        {
            ["tool"] = "sf-mod-check ba2 find", ["version"] = version, ["pattern"] = pattern, ["loadOrder"] = source,
            ["files"] = files, ["listed"] = shown.Count, ["total"] = total, ["archivesRead"] = archivesRead,
            ["looseFilesReplaceArchives"] = looseReplaces,
            ["skipped"] = new JsonArray(skipped.Select(s => (JsonNode)new JsonObject { ["archive"] = s.Archive, ["why"] = s.Why }).ToArray()),
            ["unreadable"] = new JsonArray(unreadable.Select(s => (JsonNode)new JsonObject { ["archive"] = s.Archive, ["why"] = s.Why }).ToArray()),
            ["loadOrderProblems"] = new JsonArray(lo.Problems.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
            ["recordsNotRead"] = new JsonArray(lo.NotRead.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
        };
        if (vortex?.ModlistFile != null) root["notSettled"] = notSettled.Count;
        if (vortex != null)
        {
            root["notes"] = new JsonArray(vortex.Notes.Select(n => (JsonNode)JsonValue.Create(SafeText.OneLine(n))!).ToArray());
        }
        return root.ToJsonString(Indented);
    }
}
