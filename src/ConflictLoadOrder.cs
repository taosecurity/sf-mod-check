// Moved from an older private tool (LoadOrderSetup.cs) into sfmodcheck on 2026-11-16.
// Builds the load order: official files first, then Plugins.txt order, with every plugin after its masters, then the
// official BlueprintShips-*.esm files, oldest first, as the game loads them (0.12.0).
using System.Text;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck.Conflict;


// Path: the file read (raw record headers are read from it for record types, 0.5.2).
public record PluginInfo(int Index, string FileName, bool Official, List<string> Masters, IStarfieldModDisposableGetter Mod)
{
    public string Path { get; init; } = "";
    /// <summary>0.29.0: what Mutagen read differently from the file because of a layout it can't read (ReadRepair);
    /// one WARNING text each, empty for almost every plugin.</summary>
    public IReadOnlyList<string> ReadWarnings { get; init; } = [];
}

public class LoadOrderSetup
{
    // The files the game loads without Plugins.txt, in the game's own order, before every other plugin (0.35.1: the
    // running game's load-order slots, 2026-11-18, and SFSearch 2.6.3's list give this order; 0.35.0 and earlier had
    // the SFBGS files in another order and SFBGS00D, SFBGS047 and SFBGS050 after them by name).
    // BlueprintShips-*.esm files aren't here: the game loads them after every plugin (0.12.0; see BlueprintShipsLast).
    internal static readonly string[] OfficialOrder =
    [
        "Starfield.esm", "Constellation.esm", "OldMars.esm", "ShatteredSpace.esm", "SFBGS00D.esm", "SFBGS050.esm",
        "SFBGS003.esm", "SFBGS004.esm", "SFBGS006.esm", "SFBGS007.esm", "SFBGS008.esm", "SFBGS047.esm",
    ];

    // The files of that list that a Plugins.txt line marked off still leaves out, as 0.35.0 did when they loaded by name
    // with the other Bethesda files (0.35.1 code review round 2: whether the game honors such a line isn't proven, so
    // 0.35.1 changes only the order).
    static readonly HashSet<string> TurnedOffLineHonored = new(["SFBGS00D.esm", "SFBGS047.esm", "SFBGS050.esm"], StringComparer.OrdinalIgnoreCase);

    // What Bethesda's files are. Source: Arthmoor, "Starfield ESM modules - what are they?", AFK Mods
    // (https://www.afkmods.com/index.php?/topic/10297-starfield-esm-modules-what-are-they/, read 2026-10-28).
    static readonly Dictionary<string, string> OfficialNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Starfield.esm"] = "base game",
        ["Constellation.esm"] = "Premium Edition skins",
        ["OldMars.esm"] = "preorder bonus skins",
        ["BlueprintShips-Starfield.esm"] = "base game ship blueprints",
        ["ShatteredSpace.esm"] = "Shattered Space DLC",
        ["SFBGS003.esm"] = "Trackers Alliance update",
        ["SFBGS004.esm"] = "REV-8 vehicle",
        ["SFBGS006.esm"] = "empty ship habs",
        ["SFBGS007.esm"] = "gameplay options",
        ["SFBGS008.esm"] = "planet surface maps and city map markers",
        ["SFBGS00D.esm"] = "Free Lanes update",
        ["SFBGS047.esm"] = "Moon Jumper vehicle",
        ["SFBGS050.esm"] = "Terran Armada DLC",
        ["BlueprintShips-SFBGS050.esm"] = "Terran Armada DLC ship blueprints",
        ["sfta01.esm"] = "Trackers Alliance Bounties Creation", ["sfta02.esm"] = "Trackers Alliance Bounties Creation",
        ["sfta03.esm"] = "Trackers Alliance Bounties Creation", ["sfta04.esm"] = "Trackers Alliance Bounties Creation",
        ["sfta05.esm"] = "Trackers Alliance Bounties Creation", ["sfta06.esm"] = "Trackers Alliance Bounties Creation",
        ["BlueprintShips-sfta03.esm"] = "Trackers Alliance Bounties ship blueprints",
        ["BlueprintShips-sfta06.esm"] = "Trackers Alliance Bounties ship blueprints",
        ["sfbgs00b.esm"] = "Escape Creation", ["sfbgs00c.esm"] = "The Perfect Recipe Creation",
        ["sfbgs019.esm"] = "Deimog rover Creation", ["sfbgs021.esm"] = "Observatory Creation",
        ["sfbgs023.esm"] = "Starborn Gravis Suit Creation", ["sfbgs024.esm"] = "Civilian Survival Suit Creation",
        ["sfbgs01c.esm"] = "Water-Cooled Miners' Outfit Creation", ["sfbgs036.esm"] = "Beowulf weapon skin Creation",
    };

    // "SFBGS050.esm (Terran Armada DLC)" for Bethesda files, the plain file name otherwise.
    public static string Display(string name) => OfficialNames.TryGetValue(name, out var n) ? $"{name} ({n})" : name;

    public static string? OfficialName(string name) => OfficialNames.GetValueOrDefault(name);

    // Bethesda's file names exactly (0.5.0): SFBGS + 3 hex digits, sfta + 2 digits, and their BlueprintShips- files.
    // A prefix test also caught mods such as SFBGS003Fixes.esm and hid their conflicts as "Bethesda vs Bethesda".
    // \z, not $, so a name with a trailing newline isn't Bethesda's (0.10.1 code review).
    static readonly System.Text.RegularExpressions.Regex OfficialPattern = new(
        @"^(BlueprintShips-)?(SFBGS[0-9A-F]{3}|sfta[0-9]{2})\.esm\z|^BlueprintShips-Starfield\.esm\z",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static bool IsOfficial(string name) =>
        OfficialOrder.Contains(name, StringComparer.OrdinalIgnoreCase) || OfficialPattern.IsMatch(name);

    /// <summary>An official ship-blueprint file (BlueprintShips-Starfield.esm, BlueprintShips-SFBGS050.esm and the
    /// like). The game loads these after every plugin, oldest file first (0.12.0).</summary>
    public static bool IsBlueprint(string name) =>
        IsOfficial(name) && name.StartsWith("BlueprintShips-", StringComparison.OrdinalIgnoreCase);

    /// <summary>Where a master goes in a sorted master list (0.37.0): the files the game loads before every plugin in their order,
    /// the official BlueprintShips files last, and all others between, since only the load order knows their places.</summary>
    internal static int PlaceOf(string name) => IsBlueprint(name) ? OfficialOrder.Length + 1
        : Array.FindIndex(OfficialOrder, o => o.Equals(name, StringComparison.OrdinalIgnoreCase)) is >= 0 and var at ? at : OfficialOrder.Length;

    /// <summary>The order the game gives the official BlueprintShips files it loads: after every other plugin, oldest
    /// file first by modified time, then by name (LOOT's and libloadorder's rule; sf-load-order uses the same one).
    /// A file whose time can't be read goes after the dated ones, by name.</summary>
    /// <param name="times">if given, gets each file's modified time as used for the order (null: unknown)</param>
    public static List<string> BlueprintShipsLast(IEnumerable<string> names, Func<string, string> pathOf, IDictionary<string, DateTime?>? times = null)
    {
        static (int, DateTime) Age(string path)
        {
            try { return File.Exists(path) ? (0, File.GetLastWriteTimeUtc(path)) : (1, DateTime.MinValue); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (1, DateTime.MinValue); }
        }
        var aged = names.Select(n => (Name: n, Age: Age(pathOf(n)))).ToList();
        if (times is not null) foreach (var x in aged) times[x.Name] = x.Age.Item1 == 0 ? x.Age.Item2 : null;
        return aged
            .OrderBy(x => x.Age.Item1).ThenBy(x => x.Age.Item2).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Name).ToList();
    }

    /// <summary>The words in the load-order problem for a mod with a BlueprintShips master. That mod is still loaded
    /// and compared, so `triage` doesn't call it left out (0.12.0 code review).</summary>
    public const string JudgedInGameOrder = "its records were judged in the game's order";

    public List<PluginInfo> Plugins { get; } = new();
    // Read-only outside: AddProblem is the only writer, so every problem is cleaned to one line (0.5.1).
    readonly List<string> problems = new();
    public IReadOnlyList<string> Problems => problems;

    /// <summary>Adds a load-order problem on one line: it may quote plugin and master names from file headers (0.5.0).</summary>
    public void AddProblem(string text) => problems.Add(SafeText.OneLine(text));

    // 0.36.0: records Mutagen can't read, or can't read in full, are no fault of the load order, so they are listed and
    // counted apart from it. One text per plugin; RecordsNotRead counts the records.
    readonly List<(string Text, int Records)> notRead = new();
    public IReadOnlyList<string> NotRead => notRead.Select(n => n.Text).ToList();
    public int RecordsNotRead => notRead.Sum(n => n.Records);

    public void AddNotRead(string text, int records)
    {
        notRead.Add((SafeText.OneLine(text), records));
    }

    /// <summary>conflict --candidate (0.39.0): leaves in the problems and unread records that are about these plugins, so
    /// the reports and the RESULT line count the same ones.</summary>
    public void KeepOnly(Func<string, bool> about)
    {
        problems.RemoveAll(p => !about(p));
        notRead.RemoveAll(n => !about(n.Text));
    }

    /// <summary>The plugins the game may load that aren't in Plugins, because they (or a master) can't be read or a master
    /// is missing, with the reason (0.36.1: patch says which plugins it was built without).</summary>
    public List<NotCompared> NotLoaded { get; } = new();

    /// <summary>"2 load-order problems", and ", 3 records not read in full" when there are any.</summary>
    public string ProblemCounts => $"{Problems.Count} load-order problems{NotReadPart}";

    /// <summary>", 3 records not read in full", or "" when every record was read.</summary>
    public string NotReadPart => RecordsNotRead == 0 ? "" : $", {RecordsNotRead:N0} record{(RecordsNotRead == 1 ? "" : "s")} not read in full";

    /// <summary>Every problem and unread record as one line, each with what it is.</summary>
    public IEnumerable<string> ProblemLines =>
        problems.Select(p => $"load-order problem: {p}").Concat(NotRead.Select(p => $"records not read in full: {p}"));

    public void LogProblems() { foreach (var l in ProblemLines) Log.Write(l); }

    /// <summary>Reads every field of every record of the mods once (FullRead) and adds the records where that stops to
    /// NotRead. Bethesda's own files are left out: they are far bigger, and ReadRepair reads them as they are too.</summary>
    public void ReadInFull()
    {
        var unknown = SfModCheck.FindCommand.UnknownComponents(Plugins);   // 0.38.0: Open counted these
        foreach (var p in Plugins.Where(p => !p.Official))
        {
            List<PartlyRead> found;
            try { found = FullRead.Of(p.Mod.EnumerateMajorRecords(), p.FileName, SfModCheck.ReadRepair.LeftOutOf(p.Mod)); }
            catch (Exception e) when (Fatal.Recoverable(e))   // the listing itself stops: the command's own read reports it
            {
                Log.Write($"full read: {p.FileName}: stopped ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])})");
                continue;
            }
            if (found.Count > 0) AddNotRead($"{p.FileName}: {FullRead.Text(found)}",
                found.Count(f => unknown.GetValueOrDefault(p.FileName)?[f.FormKey].Any(u => !u.IsMark) != true));
        }
    }
    public string OrderSource { get; private set; } = "";

    public static LoadOrderSetup Build(string dataDir, string? pluginsTxt, string? extraDir = null) =>
        Build(dataDir, pluginsTxt, extraDir is null ? [] : [extraDir]);

    /// <param name="overDirs">folders whose plugins win over Data's, highest priority first (0.16.0: the --extra-data
    /// folder now; an MO2 profile's Overwrite and mod folders plug in here too)</param>
    public static LoadOrderSetup Build(string dataDir, string? pluginsTxt, IReadOnlyList<string> overDirs)
        => Build(dataDir, pluginsTxt is null ? null : ReadPluginsTxt(pluginsTxt), overDirs);

    /// <summary>A load order as a list: the active plugins in order, the plugins turned off, and where it came from
    /// (0.16.0: a Plugins.txt file, or an MO2 profile's loadorder.txt and plugins.txt). Exact (0.16.1, find --plugin):
    /// load only the listed plugins, without the official files the game always loads. Staged (0.38.1): a Vortex load order
    /// whose mods are read from their staging folders.</summary>
    public sealed record PluginOrder(List<string> Listed, HashSet<string> TurnedOff, string Source, bool Exact = false, bool Staged = false);

    /// <summary>Reads a Plugins.txt: active lines start with '*'; '#' lines are comments; any other line is a plugin
    /// turned off.</summary>
    public static PluginOrder ReadPluginsTxt(string pluginsTxt, string? source = null)
    {
        var lines = File.ReadAllLines(pluginsTxt).Select(l => l.Trim()).ToList();
        var listed = lines.Where(l => l.StartsWith('*')).Select(l => l[1..].Trim()).ToList();
        var turnedOff = new HashSet<string>(lines.Where(l => l.Length > 0 && !l.StartsWith('*') && !l.StartsWith('#')), StringComparer.OrdinalIgnoreCase);
        return new(listed, turnedOff, source ?? $"Plugins.txt ({pluginsTxt}), {listed.Count} active entries");
    }

    /// <param name="order">the load order as a list (null: every plugin in Data, alphabetical, as a guess)</param>
    /// <param name="paths">0.26.0 (more than one --plugin): the file each listed name is read from, which wins over
    /// Data and overDirs (a folder given for one input may hold an older copy of another input's plugin)</param>
    /// <param name="pluginDir">0.33.0: the folder Data's plugins are read from (the mirror's copy; null: dataDir)</param>
    public static LoadOrderSetup Build(string dataDir, PluginOrder? order, IReadOnlyList<string> overDirs, IReadOnlyDictionary<string, string>? paths = null,
        string? pluginDir = null)
    {
        dataDir = pluginDir ?? dataDir;   // below, only plugins are read from it
        var setup = new LoadOrderSetup();
        List<string> listed;
        var turnedOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (order is not null)
        {
            listed = order.Listed;
            turnedOff = order.TurnedOff;
            setup.OrderSource = order.Source;
        }
        else
        {
            // No Plugins.txt: every plugin in Data, officials first, then alphabetical. Results depend on this guess.
            listed = Directory.EnumerateFiles(dataDir)
                .Select(Path.GetFileName)
                .Where(f => f!.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".esl", StringComparison.OrdinalIgnoreCase))
                .Select(f => f!)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            setup.OrderSource = "ASSUMED: no Plugins.txt given, so all plugins in Data in alphabetical order (officials first)";
        }

        // Vortex writes names in lower case; use the real file names from Data.
        var onDisk = Directory.EnumerateFiles(dataDir).Select(Path.GetFileName)
            .ToDictionary(f => f!, f => f!, StringComparer.OrdinalIgnoreCase);
        // Optional folders (for example, patches not yet installed); their files win over Data's, and the first folder
        // wins over the later ones (so they are read lowest priority first).
        var fullPath = onDisk.Keys.ToDictionary(f => f, f => Path.Combine(dataDir, f), StringComparer.OrdinalIgnoreCase);
        foreach (var over in overDirs.Reverse())
            foreach (var f in Directory.EnumerateFiles(over))
            {
                var name = Path.GetFileName(f);
                onDisk[name] = name;
                fullPath[name] = f;
            }
        foreach (var (name, path) in paths ?? new Dictionary<string, string>())
        {
            onDisk[name] = name;
            fullPath[name] = path;
        }
        var wanted = new List<string>();
        void Add(string name)
        {
            if (wanted.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
            if (!onDisk.TryGetValue(name, out var real)) { setup.AddProblem($"{name}: listed but not found in Data{(overDirs.Count > 0 ? order?.Staged == true ? " or the extra and Vortex mod folders" : " or the extra and MO2 mod folders" : "")}"); return; }
            wanted.Add(real);
        }
        bool exact = order?.Exact == true;
        // An exact order (find --plugin): the listed plugins only, in the listed order.
        if (exact) foreach (var n in listed) Add(n);
        // The game loads Bethesda's files whether or not Plugins.txt lists them (SFBGS00D etc. usually are not listed).
        else foreach (var o in OfficialOrder) if (onDisk.ContainsKey(o) && !(turnedOff.Contains(o) && TurnedOffLineHonored.Contains(o))) Add(o);
        // A listed BlueprintShips line doesn't move the file: the game places those files itself (below).
        foreach (var n in listed.Where(n => !exact && IsOfficial(n) && !IsBlueprint(n))) Add(n);
        // Other Bethesda files in Data load too, unless Plugins.txt lists them turned off (a Creation switched off in
        // the game's Creations menu keeps its file in Data; 0.5.0).
        foreach (var n in onDisk.Keys.Where(f => !exact && IsOfficial(f) && !IsBlueprint(f) && f.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)
                                               && !turnedOff.Contains(f))
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)) Add(n);
        foreach (var n in listed.Where(n => !exact && !IsOfficial(n))) Add(n);
        // The official BlueprintShips files load after every plugin, oldest file first (0.12.0; C13: 26 DeepScan runs,
        // LOOT, libloadorder). A ship-blueprint file goes with its plugin: left out when Plugins.txt turns that off.
        var blueprintFiles = new List<string>();
        foreach (var f in onDisk.Keys.Where(f => !exact && IsBlueprint(f) && f.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)))
        {
            var owner = f["BlueprintShips-".Length..];
            if (turnedOff.Contains(owner))
                Log.Write($"load order: {f} left out: its plugin {owner} is turned off in Plugins.txt");
            else blueprintFiles.Add(f);
        }
        var blueprintTimes = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
        var blueprintLast = BlueprintShipsLast(blueprintFiles, f => fullPath[f], blueprintTimes);
        foreach (var n in blueprintLast) Add(n);
        for (int i = 0; i < blueprintLast.Count; i++)
        {
            // the time the order was made from (read once, with BlueprintShipsLast's guard; 0.12.0 code review)
            var t = blueprintTimes.GetValueOrDefault(blueprintLast[i]);
            var when = t is { } d ? d.ToString("yyyy-MM-dd HH:mm:ss") + " UTC" : "time unknown";
            Log.Write($"load order: {blueprintLast[i]} goes after every plugin (BlueprintShips file {i + 1} of {blueprintLast.Count}, " +
                      $"modified {when}): the game loads BlueprintShips files last, oldest file first");
        }
        var blueprintSet = new HashSet<string>(blueprintLast, StringComparer.OrdinalIgnoreCase);

        // Open in order, pulling any master forward if it is listed later; plugins with missing masters are skipped.
        var opened = new Dictionary<string, PluginInfo>(StringComparer.OrdinalIgnoreCase);
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Skip(string name, string why)
        {
            setup.AddProblem($"{name}: {why}");
            setup.NotLoaded.Add(new(name, why));
            skipped.Add(name);
        }
        bool Open(string name, Stack<string> chain)
        {
            if (opened.ContainsKey(name)) return true;
            if (skipped.Contains(name) || chain.Contains(name, StringComparer.OrdinalIgnoreCase)) return false;
            var path = fullPath[name];
            List<string> masters;
            try { masters = ModHeaderMasters(path); }
            catch (Exception e) when (Fatal.Recoverable(e))   // unreadable, or a damaged header (sizes past the end): skip it, not the run (0.5.0)
            {
                Skip(name, $"cannot be read ({e.GetType().Name}), plugin skipped; run sf-mod-check check on it for details");
                return false;
            }
            chain.Push(name);
            // Problems about a plugin that still loads are added once it has opened, so a plugin skipped for a later
            // master never gets both "judged" and "skipped" (0.12.0 code review round 2).
            var ifLoaded = new List<string>();
            foreach (var m in masters)
            {
                var inOrder = wanted.Contains(m, StringComparer.OrdinalIgnoreCase);
                if (!inOrder || !Open(m, chain))
                {
                    Skip(name, $"master {m} is {(inOrder ? "unloadable" : "missing or inactive")}, plugin skipped");
                    chain.Pop();
                    return false;
                }
                if (blueprintSet.Contains(m) && !blueprintSet.Contains(name))
                {
                    // Not pulled forward: its records are judged in the game's order, with the BlueprintShips file last.
                    ifLoaded.Add($"{name}: has the master {m}, but the game loads BlueprintShips files after every mod, so this plugin loads before its master; {JudgedInGameOrder}");
                    Log.Write($"load order: {name} has the BlueprintShips master {m}; {m} stays after every plugin");
                }
                else if (blueprintSet.Contains(m))
                {
                    // Two BlueprintShips files: they keep their own order (oldest first, then by name, a file whose time
                    // can't be read last), even when the master comes later in it (0.12.0 code review).
                    if (blueprintLast.FindIndex(b => b.Equals(m, StringComparison.OrdinalIgnoreCase)) > blueprintLast.FindIndex(b => b.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    {
                        ifLoaded.Add($"{name}: has the master {m}, a BlueprintShips file the game loads after it (BlueprintShips files load oldest first, then by name), so this file loads before its master; {JudgedInGameOrder}");
                        Log.Write($"load order: BlueprintShips file {name} has the BlueprintShips master {m}, which loads after it; both keep the BlueprintShips order");
                    }
                }
                else if (wanted.FindIndex(w => w.Equals(m, StringComparison.OrdinalIgnoreCase)) > wanted.FindIndex(w => w.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    ifLoaded.Add($"{name}: listed before its master {m}; the game would fail to load it, so it was analyzed after {m}");
            }
            chain.Pop();
            IStarfieldModDisposableGetter mod;
            var readWarnings = new List<string>();
            string? skippedRecords = null;
            try
            {
                var param = new BinaryReadParameters { MasterFlagsLookup = new LoadOrder<IModMasterStyledGetter>(opened.Values.Select(p => (IModMasterStyledGetter)p.Mod)) };
                // 0.29.0: a mod with a layout Mutagen can't read is read from a repaired copy (ReadRepair); Bethesda's
                // own files are read as they are (they don't have those layouts, and Starfield.esm is too big to scan)
                mod = IsOfficial(name) ? SfModCheck.SharedReads.Plugin(path, masters.Select(m => (IStarfieldModGetter)opened[m].Mod), () => SfModCheck.DataFolder.Open(path, param))
                    : SfModCheck.ReadRepair.Open(path, param, out readWarnings, out skippedRecords);
            }
            catch (Exception e) when (Fatal.Recoverable(e))   // a damaged plugin is skipped, not the whole run (0.5.0)
            {
                Skip(name, $"cannot be opened ({e.GetType().Name}: {e.Message.Split('\n')[0]}), plugin skipped; run sf-mod-check check on it for details");
                return false;
            }
            var info = new PluginInfo(opened.Count, name, IsOfficial(name), masters, mod) { Path = path, ReadWarnings = readWarnings };
            opened[name] = info;
            setup.Plugins.Add(info);
            foreach (var pr in ifLoaded) setup.AddProblem(pr);
            // Fix 21 (0.35.0): records Mutagen can't read were left out of the read (ReadRepair); every load-order
            // command lists them (0.36.0: apart from the load-order problems)
            if (skippedRecords != null) setup.AddNotRead($"{name}: {skippedRecords}", SfModCheck.ReadRepair.LeftOutOf(mod).Count);
            // 0.38.0: a component Mutagen doesn't know was left out of the read, so its values aren't listed. The mark of a
            // ship has none: that record was read in full
            if (SfModCheck.ReadRepair.UnknownIn(mod)?.NotRead() is { Records: > 0 } unknown)
                setup.AddNotRead($"{name}: {string.Join("; ", unknown.Texts)}", unknown.Records);
            return true;
        }
        foreach (var n in wanted) Open(n, new Stack<string>());
        // A mod with a BlueprintShips master opened that file early (Mutagen needs its masters to read it). Put the
        // BlueprintShips files back at the end, in their order, and number the plugins again.
        var ordered = setup.Plugins.Where(p => !blueprintSet.Contains(p.FileName))
            .Concat(blueprintLast.Select(b => setup.Plugins.FirstOrDefault(p => p.FileName.Equals(b, StringComparison.OrdinalIgnoreCase))).OfType<PluginInfo>())
            .Select((p, i) => p.Index == i ? p : p with { Index = i }).ToList();
        setup.Plugins.Clear();
        setup.Plugins.AddRange(ordered);
        return setup;
    }

    // Reads MAST subrecords straight from the TES4 header (same approach as itm-check).
    public static List<string> ModHeaderMasters(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        reader.ReadBytes(4);
        var size = reader.ReadUInt32();
        reader.ReadBytes(16);
        var data = reader.ReadBytes((int)size);
        var masters = new List<string>();
        for (int i = 0; i + 6 <= data.Length; i += 6 + BitConverter.ToUInt16(data, i + 4))
        {
            if (Encoding.ASCII.GetString(data, i, 4) == "MAST")
                masters.Add(Encoding.ASCII.GetString(data, i + 6, BitConverter.ToUInt16(data, i + 4)).TrimEnd('\0'));
        }
        return masters;
    }
}
