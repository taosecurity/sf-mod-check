// A Vortex load order export as a load order (catalog P1-6): Vortex keeps every mod in its own staging folder and only
// a deploy puts the files in Data, so a command that reads Data misses the mods not yet deployed.
// The load order export says nothing about which mods are enabled, so by itself it is only an order: it stands in for a
// Plugins.txt, and the files are Data's, as they are now. The staged mods are read only with the modlist export, the
// second file of the same export, which says which mods are enabled. Everything below is about that. The export format
// and its traps follow sf-load-order's inputs.py (from_vortex, vortex_list) and rules.py:
//   - The file is a bare list of entries (the Modlist Backup extension) or Vortex's own Load Order Export wrapper
//     {"version", "loadOrderId", "entries"}. An entry has name (or id), enabled, and modId when a mod holds the plugin.
//     The order of the list is the load order; Vortex writes mod plugin names in lower case.
//   - A name that no plugin file can have is left out; a plugin listed twice counts once, at its first place.
//   - A mod's folder is staging\<installationPath from the modlist, else its id>. The id is trimmed.
//   - The official files the game loads by itself come from Data (LoadOrderSetup.Build does that).
// Three differences from sf-load-order, on purpose: with none given, the staging folder is the one the deployment record
// in Data names, else Vortex's default (sf-load-order asks for the default first, which can be an old folder left behind
// when the staging folder moved); a plugin is read from its staging folder first (sf-load-order reads
// Data's copy, which is older when the mod isn't deployed), and a chain of rules (A after B, B after C) settles nothing by
// itself, it only stops the last deploy from being believed against it.
// Where two staged mods hold the same file with different content, a winner is named only when it is known (Settle):
//   - A mod's fileOverrides in the modlist are the files of that mod that Vortex does NOT deploy (its conflict dialog puts
//     the file on the list of every mod but the chosen one, by its full path in the game's folder). Such a copy never wins.
//   - Of the copies left, the modlist's before and after rules name the winner.
//   - Else Vortex's deployment record does, when every mod with another copy was in that deploy and no copy was added or
//     changed since. Vortex updates a mod in the same folder under the same id, so being in the record isn't enough.
//   - When an override or a rule and the record disagree, nothing is settled.
// The mod that the export names for a plugin settles nothing: Vortex's Starfield extension writes the first enabled mod
// that holds the file, whatever the rules say. Everything else is "not settled": the file is named, ba2 find marks no
// winner, and a plugin is left out.
// A file that --extra-data holds is taken from there, whatever the staged mods hold (as with --mo2).
// Read only: nothing is written to Vortex's folders or to Data.
using System.Text.Json;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <param name="LoadOrderFile">the Vortex load order export (.json)</param>
/// <param name="DataDir">the game's Data folder</param>
/// <param name="StagingDir">Vortex's mod staging folder (null: the deployment record's, else Vortex's default)</param>
/// <param name="ModlistFile">the Modlist Backup extension's modlist export (null: only the order is read, and no staged mod)</param>
/// <param name="MyGamesData">Documents\My Games\Starfield\Data (null: the real one; tests give their own)</param>
/// <param name="UsualStaging">Vortex's default staging folder (null: the real one; tests give their own)</param>
/// <param name="ExtraDir">the --extra-data folder, whose files win over every staged mod's (null: none)</param>
public sealed record VortexOrderSettings(string LoadOrderFile, string DataDir, string? StagingDir = null,
    string? ModlistFile = null, string? MyGamesData = null, string? ExtraDir = null, string? UsualStaging = null);

public sealed class VortexOrder
{
    /// <summary>How a Vortex load order's source line starts (the report's load-order line).</summary>
    public const string SourcePrefix = "Vortex load order ";
    const string RecordName = "vortex.deployment.starfield-data-folder.json";

    /// <summary>One plugin of the export, with the modlist. Where: "--extra-data", "staging" (its own mod), "another mod", "My Games", "Data",
    /// "not found", or "left out" (two staged copies differ and nothing says which wins). Path is null for the last two.</summary>
    public sealed record Plugin(string Name, bool Enabled, string? Mod, string Where, string? Path, string? Note);

    /// <summary>A file two or more staged mods hold with different content. Winner is null when nothing says. NoCopy: every
    /// enabled mod with the file (it can be one) has a file override for it, so Vortex deploys none.</summary>
    public sealed record FileConflict(string File, IReadOnlyList<string> Mods, string? Winner, string How, bool NoCopy = false);

    /// <summary>The staged copies of a file that differ: the winner's path, or null with the reason it isn't known.</summary>
    public sealed record Copies(IReadOnlyList<(string Mod, string Path)> All, string? Winner, string Why)
    {
        public string In(string file) => $"{file} {(All.Count == 1 ? "is" : "has different copies")} in {string.Join(", ", All.Select(c => c.Mod))}";
    }

    public string LoadOrderFile { get; private init; } = "";
    public string? StagingDir { get; private set; }
    public string? ModlistFile { get; private init; }
    public LoadOrderSetup.PluginOrder Order { get; private set; } = new([], new(StringComparer.OrdinalIgnoreCase), "");
    /// <summary>Folders whose files win over Data's, highest priority first (the staged mods, then My Games Data).</summary>
    public List<string> ModDirs { get; } = new();
    /// <summary>The file each staged plugin is read from (LoadOrderSetup.Build's paths).</summary>
    public Dictionary<string, string> PluginPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Plugin> Plugins { get; } = new();
    public List<FileConflict> Conflicts { get; } = new();
    /// <summary>Plugins in an enabled mod's folder that the export doesn't list (not loaded), as "name (mod)".</summary>
    public List<string> NotInExport { get; } = new();
    /// <summary>Plugins read by their own path, because a circle of winners puts another mod's copy first in ModDirs.</summary>
    public List<string> OutOfPlace { get; } = new();
    /// <summary>Files two staged mods hold with the same content: no conflict.</summary>
    public int SameContent { get; private set; }
    public int ModFolders { get; private set; }
    /// <summary>For the load-order problems: things that make the answer incomplete or unsure.</summary>
    public List<string> Problems { get; } = new();
    public List<string> Notes { get; } = new();

    public IEnumerable<Plugin> NotFound => Plugins.Where(p => p.Where is "not found" or "left out");
    /// <summary>The enabled plugins left out because two staged copies differ and nothing says which wins.</summary>
    public IEnumerable<Plugin> LeftOut => Plugins.Where(p => p.Enabled && p.Where == "left out");
    public IEnumerable<FileConflict> Unresolved => Conflicts.Where(c => c.Winner == null);

    // every file with different staged copies, readmes and installer files too (Conflicts holds only what the game reads)
    readonly Dictionary<string, Copies> copies = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, Deploy> deployed = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Mod> searched = new(StringComparer.OrdinalIgnoreCase);   // by id and by folder name

    /// <summary>The differing staged copies of a Data-relative name, or null when there is one copy or they are the same.</summary>
    public Copies? CopiesOf(string rel) => copies.GetValueOrDefault(rel);

    /// <summary>Why Data's own copy of a file may not stay: Vortex deployed it from a mod that isn't one of the staged mods
    /// searched, or that no longer holds it. Null when that isn't so. Only for a file no staged mod holds.</summary>
    public string? MayGo(string rel)
    {
        if (StagingDir == null || !deployed.TryGetValue(rel, out var at)) return null;
        var from = $"Data's copy was deployed from mod {at.Mod}, which ";
        if (!searched.TryGetValue(at.Mod, out var mod)) return from + "this export doesn't enable or which has no staging folder, so a deploy may take it away";
        return mod.Files.ContainsKey(rel) ? null : from + "no longer holds it, so a deploy takes it away";
    }

    /// <summary>What the deployment record says of a file: its mod's folder name, the staged file's modification time then,
    /// and when the deploy was (both in Unix milliseconds; null when the record doesn't say).</summary>
    sealed record Deploy(string Mod, long? Time, long? When);

    sealed record Entry(string Name, bool Enabled, string? ModId);
    sealed class Mod(string id, string dirName)
    {
        public string Id = id;
        public string DirName = dirName;   // the staging folder's name; the deployment record names mods by it
        public string Folder = "";
        public bool Deployed;     // the deployment record names it
        public Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase);   // Data-relative, backslashes
    }

    static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;
    static bool IsPlugin(string name) => System.IO.Path.GetExtension(name).ToLowerInvariant() is ".esm" or ".esp" or ".esl";

    /// <summary>%APPDATA%\Vortex\starfield\mods, or null when there is none.</summary>
    public static string? DefaultStaging()
    {
        var app = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (app.Length == 0) return null;
        var dir = System.IO.Path.Combine(app, "Vortex", "starfield", "mods");
        return Directory.Exists(dir) ? dir : null;
    }

    /// <summary>Reads the export and finds its files. Null (with the message for the user in error) when it can't be used.</summary>
    public static VortexOrder? Read(VortexOrderSettings s, out string error)
    {
        var file = System.IO.Path.GetFullPath(s.LoadOrderFile);
        var shown = SafeText.OneLine(file);
        var vo = new VortexOrder { LoadOrderFile = file, ModlistFile = s.ModlistFile is { } m ? System.IO.Path.GetFullPath(m) : null };

        if (ReadEntries(file, vo, out error) is not { } entries) return null;
        if (vo.ModlistFile == null)
        {
            var active = entries.Where(e => e.Enabled).Select(e => e.Name).ToList();
            vo.Order = new(active, new(entries.Where(e => !e.Enabled).Select(e => e.Name), Ci), $"{SourcePrefix}{shown}, {active.Count} active entries");
            vo.Notes.Add("the plugins, archives and loose files are those in the Data folder as it is now; give the modlist of the same export with --vortex-modlist " +
                         "to read the staged mods and see which of them wins a file");
            return vo;
        }
        if (ReadModlist(vo.ModlistFile, out error) is not { } modlist) return null;
        if (!Directory.Exists(s.DataDir))
        {
            error = $"the Data folder {SafeText.OneLine(System.IO.Path.GetFullPath(s.DataDir))} doesn't exist. Give the game's Data folder.";
            return null;
        }
        if (s.StagingDir != null && !Directory.Exists(s.StagingDir))
        {
            error = $"there is no Vortex mods folder at {SafeText.OneLine(System.IO.Path.GetFullPath(s.StagingDir))}. Give the staging folder Vortex shows under Settings, Mods, Mod Staging Folder.";
            return null;
        }
        var record = ReadRecord(s.DataDir, vo, out var recordStaging, out var recordFile);
        if (s.StagingDir == null && recordStaging != null && IsNetworkPath(recordStaging))
        {
            error = $"{SafeText.OneLine(recordFile!)} names a network folder ({SafeText.OneLine(recordStaging)}) as Vortex's staging folder, and a network folder is read only " +
                    "when you name it yourself. If it is yours, give it with --vortex-staging.";
            return null;
        }
        var staging = s.StagingDir ?? (Directory.Exists(recordStaging) ? recordStaging : s.UsualStaging ?? DefaultStaging());
        if (!Directory.Exists(staging))
        {
            error = "Vortex's mod staging folder wasn't found. Give the folder Vortex shows under Settings, Mods, Mod Staging Folder with --vortex-staging.";
            return null;
        }
        vo.StagingDir = System.IO.Path.GetFullPath(staging);

        vo.deployed = record;
        var mods = StagedMods(vo, modlist, record);
        foreach (var x in mods)
            foreach (var name in new[] { x.Id, x.DirName }) vo.searched.TryAdd(name, x);
        vo.ModFolders = mods.Count;
        NamesDeployedStrangers(vo, modlist, record);
        var (overrides, beats) = Rules(modlist);
        Compare(vo, mods, overrides, beats, record, s.ExtraDir);
        var order = Priority(vo, mods);
        vo.ModDirs.AddRange(order.Select(x => x.Folder));
        var myGames = s.MyGamesData ?? Mo2Profile.MyGamesData();
        if (myGames != null && Directory.Exists(myGames)) vo.ModDirs.Add(System.IO.Path.GetFullPath(myGames));

        Find(vo, entries, order, System.IO.Path.GetFullPath(s.DataDir), myGames, s.ExtraDir);
        NamesPluginsInDoubt(vo, modlist);

        var leftOut = new HashSet<string>(vo.Plugins.Where(p => p.Where == "left out").Select(p => p.Name), Ci);
        var listed = vo.Plugins.Where(p => p.Enabled && !leftOut.Contains(p.Name)).Select(p => p.Name).ToList();
        var off = new HashSet<string>(vo.Plugins.Where(p => !p.Enabled).Select(p => p.Name), Ci);
        vo.Order = new(listed, off, $"{SourcePrefix}{shown}, {listed.Count} active entries", Staged: true);

        static string First(List<FileConflict> files) => $"({string.Join(", ", files.Take(3).Select(c => c.File))}{(files.Count > 3 ? ", ..." : "")})";
        var unresolved = vo.Unresolved.Count();
        if (vo.Unresolved.Where(c => c.NoCopy).ToList() is { Count: > 0 } none)
            vo.Problems.Add($"{none.Count} file{(none.Count == 1 ? " has" : "s have")} a file override in Vortex in every enabled mod that holds {(none.Count == 1 ? "it" : "them")}, " +
                            $"so Vortex deploys no copy {First(none)}; choose the mod for {(none.Count == 1 ? "it" : "each")} in Vortex, deploy, and export again");
        if (vo.Unresolved.Where(c => !c.NoCopy).ToList() is { Count: > 0 } open)
            vo.Problems.Add($"{open.Count} file{(open.Count == 1 ? " is" : "s are")} in two or more staged mods with different content and it isn't known which wins " +
                            $"{First(open)}, so the copy used may be the wrong one " +
                            "(ba2 find marks each of them as not settled); set a rule for the conflict in Vortex, deploy, and export again");
        Log.Write($"Vortex: {file}: {vo.Plugins.Count} plugins ({vo.NotFound.Count()} not found or left out), {vo.ModFolders} mod folders in {vo.StagingDir}, " +
                  $"{vo.Conflicts.Count} conflicting files ({unresolved} unresolved), {vo.SameContent} shared with the same content");
        error = "";
        return vo;
    }

    /// <summary>Two leading slashes of either kind (\\host\share, \\?\UNC\host\share) or \??\. A mod can put a deployment record in
    /// Data, and Windows would contact the server that it names.</summary>
    internal static bool IsNetworkPath(string path) =>
        OperatingSystem.IsWindows() && path.Length > 1 && path[0] is '\\' or '/' && path[1] is '\\' or '/' or '?';

    /// <summary>A text value, or null for one that holds half a character (\ud800 alone), which .NET can't give as text.</summary>
    static string? Text(JsonElement v)
    {
        try { return v.GetString(); }
        catch (InvalidOperationException) { return null; }
    }

    static string? Str(JsonElement o, string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? Text(v) : null;

    /// <summary>A modId or vortexId: a string or a number, trimmed; blank or anything else is no mod.</summary>
    static string? Id(JsonElement o, string key)
    {
        if (!o.TryGetProperty(key, out var v)) return null;
        var t = v.ValueKind == JsonValueKind.String ? Text(v) : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null;
        return string.IsNullOrWhiteSpace(t) ? null : t.Trim();
    }

    /// <summary>Reads every property name once: a broken one (see Text) would stop any later look for a property.</summary>
    static void Names(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) { _ = p.Name; Names(p.Value); }
        else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) Names(x);
    }

    static JsonDocument? Json(string path, out string why)
    {
        why = "";
        if (!File.Exists(path)) { why = Directory.Exists(path) ? "it is a folder" : "there is no such file"; return null; }
        JsonDocument? doc = null;
        try { doc = JsonDocument.Parse(File.ReadAllText(path)); Names(doc.RootElement); return doc; }
        catch (JsonException) { why = "it isn't valid JSON"; }
        catch (InvalidOperationException) { why = "the name of a value in it holds half a character"; doc?.Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = SafeText.OneLine(e.Message); }
        return null;
    }

    static string? EntryName(JsonElement e) =>
        Str(e, "name") is { Length: > 0 } name ? name : Str(e, "id") is { Length: > 0 } id ? id : null;

    static List<Entry>? ReadEntries(string file, VortexOrder vo, out string error)
    {
        var fix = "Give a load order file: Vortex's own Load Order Export, or one the Modlist Backup extension wrote.";
        using var doc = Json(file, out var why);
        if (doc == null) { error = $"can't read {SafeText.OneLine(file)}: {why}. {fix}"; return null; }
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("entries", out var inner) &&
            (root.TryGetProperty("loadOrderId", out _) || root.TryGetProperty("version", out _))) root = inner;
        if (root.ValueKind != JsonValueKind.Array ||
            root.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.Object || EntryName(e) == null))
        {
            error = $"{SafeText.OneLine(file)} isn't a Vortex load order export (a list of entries, each with a name). {fix}";
            return null;
        }
        if (!root.EnumerateArray().Any(e => IsPlugin(EntryName(e)!)))   // even an export with no mods lists the official files
        {
            error = $"{SafeText.OneLine(file)} lists no plugin" +
                    (root.EnumerateArray().Any(e => Id(e, "vortexId") != null) ? ": it is a modlist export, which goes with --vortex-modlist. " : ". ") + fix;
            return null;
        }
        var entries = new List<Entry>();
        var seen = new HashSet<string>(Ci);
        foreach (var e in root.EnumerateArray())
        {
            var name = EntryName(e)!;
            if (!Mo2Profile.IsFolderName(name) || name[0] == '#' || name.Any(char.IsControl) || !IsPlugin(name))
            {
                vo.Problems.Add($"the export lists \"{name}\", which can't be a plugin file name, so it was left out");
                continue;
            }
            if (!seen.Add(name)) { vo.Notes.Add($"{SafeText.OneLine(name)} is listed twice in the export; the first entry counts"); continue; }
            entries.Add(new(name, e.TryGetProperty("enabled", out var on) && on.ValueKind == JsonValueKind.True, Id(e, "modId")));
        }
        error = "";
        return entries;
    }

    static List<JsonElement>? ReadModlist(string file, out string error)
    {
        error = "";
        using var doc = Json(file, out var why);
        if (doc != null && doc.RootElement.ValueKind == JsonValueKind.Array &&
            doc.RootElement.EnumerateArray().All(m => m.ValueKind == JsonValueKind.Object && (Str(m, "name") != null || Id(m, "vortexId") != null)))
        {
            // a load order's entries have names too, so the two files swapped or one given twice would pass as mods
            if (!doc.RootElement.EnumerateArray().Any(m => Id(m, "vortexId") == null && IsPlugin(Str(m, "name")!)))
                return doc.RootElement.EnumerateArray().Select(m => m.Clone()).ToList();
            why = "it lists plugins, so it is a load order export";
        }
        error = $"{SafeText.OneLine(file)} isn't a Modlist Backup modlist export{(why.Length > 0 ? $" ({why})" : "")}. " +
                "Give the vortex-starfield-<profile>-modlist file.";
        return null;
    }

    /// <summary>True for an existing file that is a Vortex load order or modlist export, by its entries (OutGuard: an
    /// output never goes over one).</summary>
    internal static bool IsExport(string path)
    {
        try { if (new FileInfo(path) is not { Exists: true, Length: > 2 and < 50_000_000 }) return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        using var doc = Json(path, out _);
        if (doc == null) return false;
        var root = doc.RootElement;
        // every shape ReadEntries and ReadModlist take, but not a file sf-mod-check wrote (those name the tool)
        if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("tool", out _) && root.TryGetProperty("entries", out var inner) &&
            (root.TryGetProperty("loadOrderId", out _) || root.TryGetProperty("version", out _))) root = inner;
        return root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root.EnumerateArray().All(e => e.ValueKind == JsonValueKind.Object &&
            (Id(e, "vortexId") != null || EntryName(e) != null));
    }

    static string? ModId(JsonElement m) => Id(m, "vortexId") ?? Id(m, "installationPath") ?? Id(m, "name");
    static bool Enabled(JsonElement m) => m.TryGetProperty("enabled", out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Data-relative path to where it was deployed from, from Vortex's deployment record(s) in Data.</summary>
    static Dictionary<string, Deploy> ReadRecord(string data, VortexOrder vo, out string? stagingPath, out string? stagingFrom)
    {
        stagingPath = stagingFrom = null;
        var map = new Dictionary<string, Deploy>(Ci);
        static long? Time(JsonElement o, string key) =>
            o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && d is > 0 and < 1e15 ? (long)d : null;
        var records = Directory.EnumerateFiles(data, "vortex.deployment*.json")
            .OrderBy(f => !Ci.Equals(System.IO.Path.GetFileName(f), RecordName)).ThenBy(f => f, Ci);
        foreach (var path in records)
        {
            using var doc = Json(path, out var why);
            if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            {
                vo.Notes.Add($"{SafeText.OneLine(path)} wasn't read ({(why.Length > 0 ? why : "no list of files")}), so it settles no conflict");
                continue;
            }
            if (stagingPath == null && Str(doc.RootElement, "stagingPath") is { } named) (stagingPath, stagingFrom) = (named, path);
            var when = Time(doc.RootElement, "deploymentTime");
            foreach (var f in files.EnumerateArray())
                if (f.ValueKind == JsonValueKind.Object && Str(f, "relPath") is { Length: > 0 } rel && Id(f, "source") is { } src)
                    map.TryAdd(rel.Replace('/', '\\').TrimStart('\\'), new(src, Time(f, "time"), when));
        }
        return map;
    }

    /// <summary>Another profile (or an older state of this one) is deployed: the files of mods this export doesn't enable
    /// are in Data, and Data is searched after the staged mods, so they count as there.</summary>
    static void NamesDeployedStrangers(VortexOrder vo, List<JsonElement> modlist, Dictionary<string, Deploy> record)
    {
        var known = new HashSet<string>(modlist.Where(Enabled).SelectMany(m => new[] { ModId(m), Id(m, "installationPath") }).OfType<string>(), Ci);
        var strangers = record.Values.Select(d => d.Mod).Distinct(Ci).Where(src => !known.Contains(src)).Order(Ci).ToList();
        if (strangers.Count > 0)
            vo.Problems.Add($"{strangers.Count} mod{(strangers.Count == 1 ? " that this export doesn't enable is" : "s that this export doesn't enable are")} deployed in Data " +
                            $"({string.Join(", ", strangers.Take(3))}{(strangers.Count > 3 ? ", ..." : "")}), so a file only they have still counts as there; " +
                            "deploy this profile in Vortex, or export again, for a sure answer about missing files");
    }

    /// <summary>The staging folders of the modlist's enabled mods, in its order.</summary>
    static List<Mod> StagedMods(VortexOrder vo, List<JsonElement> modlist, Dictionary<string, Deploy> record)
    {
        var ids = new List<string>();
        var dirNames = new Dictionary<string, string>(Ci);
        foreach (var m in modlist.Where(Enabled))
        {
            if (ModId(m) is not { } id) continue;
            if (Id(m, "installationPath") is { } dir) dirNames[id] = dir;
            ids.Add(id);
        }
        var inDeploy = new HashSet<string>(record.Values.Select(d => d.Mod), Ci);

        var mods = new List<Mod>();
        foreach (var id in ids.Distinct(Ci))
        {
            // the name is data from a file: one folder name only, so it can't point outside the staging folder
            var dirName = dirNames.GetValueOrDefault(id, id);
            if (!Mo2Profile.IsFolderName(dirName.Trim(' ', '.')) || dirName.Any(char.IsControl))
            {
                vo.Problems.Add($"Vortex mod \"{id}\" isn't a single folder name, so its folder wasn't read");
                continue;
            }
            var folder = System.IO.Path.Combine(vo.StagingDir!, dirName);
            if (!Directory.Exists(folder))
            {
                vo.Problems.Add($"Vortex mod {id} is enabled but has no folder in {vo.StagingDir}; reinstall it in Vortex, or export again if you removed or updated it");
                continue;
            }
            var mod = new Mod(id, dirName) { Folder = System.IO.Path.GetFullPath(folder), Deployed = inDeploy.Contains(dirName) || inDeploy.Contains(id) };
            try { List(mod); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                vo.Problems.Add($"Vortex mod {id} can't be read ({e.Message}), so it was left out");
                continue;
            }
            mods.Add(mod);
        }
        return mods;
    }

    static void List(Mod mod)
    {
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var f in Directory.EnumerateFiles(mod.Folder, "*", all))
            mod.Files[System.IO.Path.GetRelativePath(mod.Folder, f).Replace('/', '\\')] = f;
    }

    /// <summary>Three load-order problems: a plugin read from Data whose mod the modlist doesn't enable, one whose mod no longer
    /// holds it, and enabled mods' plugins that the export doesn't list.</summary>
    static void NamesPluginsInDoubt(VortexOrder vo, List<JsonElement> modlist)
    {
        var on = new HashSet<string>(modlist.Where(Enabled).Select(ModId).OfType<string>(), Ci);
        foreach (var p in vo.Plugins.Where(p => p.Enabled && p.Where == "Data" && p.Mod != null && !on.Contains(p.Mod)))
            vo.Problems.Add($"{p.Name} is enabled in the load order, but the modlist doesn't enable its mod {p.Mod}, so it was read from the last deploy in Data; " +
                            "deploy in Vortex and export both files again");
        foreach (var p in vo.Plugins.Where(p => p.Enabled && p.Where == "Data" && vo.deployed.TryGetValue(p.Name, out var at) && vo.searched.ContainsKey(at.Mod)))
            vo.Problems.Add($"{p.Name} is enabled in the load order, but mod {vo.deployed[p.Name].Mod}, which it was deployed from, no longer holds it, " +
                            "so it was read from the last deploy in Data; deploy in Vortex and export again");
        if (vo.NotInExport.Count is var n and > 0)
            vo.Problems.Add($"{n} plugin{(n == 1 ? " of an enabled mod isn't" : "s of enabled mods aren't")} in the load order export, so {(n == 1 ? "it wasn't" : "they weren't")} loaded " +
                            $"({string.Join(", ", vo.NotInExport.Take(3))}{(n > 3 ? ", ..." : "")}); deploy in Vortex and export the load order again");
    }

    /// <summary>The modlist's file overrides ({mod: its files that Vortex doesn't deploy}) and before/after rules ((winner,
    /// loser) pairs), as sf-load-order's rules.py resolves the rules: the reference's id or idHint, else its file expression
    /// or logical name.</summary>
    static (Dictionary<string, HashSet<string>>, HashSet<(string, string)>) Rules(List<JsonElement> modlist)
    {
        var overrides = new Dictionary<string, HashSet<string>>(Ci);
        var beats = new HashSet<(string, string)>();
        var enabled = modlist.Where(m => Enabled(m) && ModId(m) != null).ToList();
        foreach (var mod in enabled)
        {
            var me = ModId(mod)!;
            if (mod.TryGetProperty("fileOverrides", out var fo) && fo.ValueKind == JsonValueKind.Array)
                overrides[me] = new(fo.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.String).Select(Text).OfType<string>().SelectMany(InData), Ci);
            if (!mod.TryGetProperty("rules", out var rules) || rules.ValueKind != JsonValueKind.Array) continue;
            foreach (var r in rules.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object || Str(r, "type") is not ("before" or "after") ||
                    !r.TryGetProperty("reference", out var reference) || reference.ValueKind != JsonValueKind.Object) continue;
                foreach (var other in Referenced(reference, enabled).Where(o => !Ci.Equals(o, me)))
                {
                    var (win, lose) = Str(r, "type") == "after" ? (me, other) : (other, me);
                    beats.Add((win.ToLowerInvariant(), lose.ToLowerInvariant()));
                }
            }
        }
        return (overrides, beats);
    }

    /// <summary>The Data-relative names a file override can mean. Vortex writes the full path in the game's folder, so that is
    /// what follows a "Data" folder; the path itself when it is relative.</summary>
    static IEnumerable<string> InData(string path)
    {
        const string data = @"\data\";
        var p = path.Replace('/', '\\');
        if (!(p.StartsWith('\\') || p.Length > 1 && p[1] == ':'))
        {
            yield return p;
            p = '\\' + p;
        }
        for (var at = p.IndexOf(data, StringComparison.OrdinalIgnoreCase); at >= 0; at = p.IndexOf(data, at + 1, StringComparison.OrdinalIgnoreCase))
            yield return p[(at + data.Length)..];
    }

    static IEnumerable<string> Referenced(JsonElement reference, List<JsonElement> enabled)
    {
        foreach (var key in new[] { "id", "idHint" })
            if (Id(reference, key) is { } id && enabled.FirstOrDefault(m => Ci.Equals(ModId(m), id) || Ci.Equals(Id(m, "installationPath"), id))
                    is { ValueKind: JsonValueKind.Object } hit)
                return [ModId(hit)!];
        var expr = Id(reference, "fileExpression");
        var logical = Id(reference, "logicalFileName");
        return enabled.Where(m =>
        {
            var archive = Str(m, "archive");
            var stem = archive != null && ArchiveInput.IsArchive(archive) ? System.IO.Path.GetFileNameWithoutExtension(archive) : archive;
            var names = new[] { stem, archive, ModId(m) }.OfType<string>().ToList();
            return expr != null && names.Any(n => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(expr, n)) ||
                   logical != null && names.Append(Str(m, "name") ?? "").Any(n => Ci.Equals(n, logical));
        }).Select(m => ModId(m)!);
    }

    /// <summary>Files that matter to the game: plugins and archives at the top, and everything in subfolders but fomod.
    /// A mod's readme or licence at the top isn't a conflict.</summary>
    static bool GameFile(string rel) => rel.Contains('\\')
        ? !rel.StartsWith("fomod\\", StringComparison.OrdinalIgnoreCase)
        : IsPlugin(rel) || rel.EndsWith(".ba2", StringComparison.OrdinalIgnoreCase);

    static bool SameBytes(string a, string b)
    {
        using var x = File.OpenRead(a);
        using var y = File.OpenRead(b);
        if (x.Length != y.Length) return false;
        var bx = new byte[1 << 16];
        var by = new byte[1 << 16];
        int n;
        while ((n = x.ReadAtLeast(bx, bx.Length, false)) > 0)
            if (y.ReadAtLeast(by, by.Length, false) != n || !bx.AsSpan(0, n).SequenceEqual(by.AsSpan(0, n))) return false;
        return true;
    }

    static void Compare(VortexOrder vo, List<Mod> mods, Dictionary<string, HashSet<string>> overrides,
        HashSet<(string, string)> beats, Dictionary<string, Deploy> record, string? extraDir)
    {
        bool InExtra(string rel) => extraDir != null && (rel.Contains('\\')
            ? File.Exists(System.IO.Path.Combine(extraDir, rel.Replace('\\', System.IO.Path.DirectorySeparatorChar))) : InFolder(extraDir, rel) != null);
        bool Kept(Mod m, string rel) => overrides.TryGetValue(m.Id, out var files) && files.Contains(rel);   // not deployed
        var shared = mods.SelectMany(m => m.Files.Keys.Select(rel => (rel, m)))
            .GroupBy(x => x.rel, x => x.m, Ci).Where(g => (g.Count() > 1 || Kept(g.First(), g.Key)) && !InExtra(g.Key)).OrderBy(g => g.Key, Ci);
        foreach (var g in shared)
        {
            var game = GameFile(g.Key);
            var unreadable = false;
            bool Same(Mod a, Mod b)
            {
                try { return SameBytes(a.Files[g.Key], b.Files[g.Key]); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (game && !unreadable) vo.Problems.Add($"{g.Key}: its copies can't be compared ({e.Message})");
                    unreadable = true;
                    return false;
                }
            }
            var all = g.ToList();
            var none = all.All(h => Kept(h, g.Key));
            if (!none && all.Skip(1).All(h => Same(all[0], h))) { if (game) vo.SameContent++; continue; }
            var (winner, how) = none ? (null, "a file override in Vortex keeps every enabled mod that holds it from deploying it")
                : Settle(g.Key, all, all.Where(h => !Kept(h, g.Key)).ToList(), beats, record, Same);
            vo.copies[g.Key] = new(all.Select(h => (h.Id, h.Files[g.Key])).ToList(), winner?.Files[g.Key], how);
            if (game) vo.Conflicts.Add(new(g.Key, all.Select(h => h.Id).ToList(), winner?.Id, how, none));
        }
    }

    /// <summary>Whether this mod's copy of a file was added or changed after the deploy; null when the record can't tell.
    /// A file the record lists for the mod must have the time it had then. Any other file lost in the deploy or came later:
    /// an update keeps the dates the files have in the archive, so the file's creation counts too, and the folders it is in
    /// (Linux gives no creation time).</summary>
    static bool? ChangedSince(Mod mod, string file, Deploy at)
    {
        if (at.When is not { } when) return null;
        static long Ms(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();
        try
        {
            var f = new FileInfo(mod.Files[file]);
            if (Ci.Equals(mod.DirName, at.Mod) || Ci.Equals(mod.Id, at.Mod))
                return at.Time is { } time ? Math.Abs(Ms(f.LastWriteTimeUtc) - time) >= 2000 : null;   // the record holds whole seconds
            if (Ms(f.CreationTimeUtc) > when || Ms(f.LastWriteTimeUtc) > when) return true;
            for (var dir = f.Directory; dir != null && dir.FullName.Length >= mod.Folder.Length; dir = dir.Parent)
                if (Ms(dir.LastWriteTimeUtc) > when) return true;
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Which of the enabled mods wins a file they hold with different content, and what says so; or null, with the
    /// reason it isn't known. One source is enough, but two that disagree settle nothing. all: every enabled mod with the
    /// file; holders: those with no file override for it.</summary>
    static (Mod? Winner, string How) Settle(string file, List<Mod> all, List<Mod> holders,
        HashSet<(string, string)> beats, Dictionary<string, Deploy> record, Func<Mod, Mod, bool> same)
    {
        bool Direct(Mod a, Mod b) => beats.Contains((a.Id.ToLowerInvariant(), b.Id.ToLowerInvariant()));
        // a rule, or a chain of rules through any enabled mods, that puts another holder above this one
        Mod? Above(Mod m)
        {
            var seen = new HashSet<string>();
            var todo = new Stack<string>([m.Id.ToLowerInvariant()]);
            while (todo.Count > 0)
            {
                var low = todo.Pop();
                foreach (var (win, lose) in beats)
                    if (lose == low && seen.Add(win)) todo.Push(win);
            }
            return holders.FirstOrDefault(h => h != m && seen.Contains(h.Id.ToLowerInvariant()) && !same(h, m));
        }

        var at = record.GetValueOrDefault(file);
        var last = at == null ? null : all.FirstOrDefault(h => Ci.Equals(h.DirName, at.Mod) || Ci.Equals(h.Id, at.Mod));
        Mod? set = null;
        var how = "";
        if (holders.Skip(1).All(h => same(holders[0], h)))
            (set, how) = (holders[0], "the modlist's file override");   // not all of them are the same, so one was kept out
        else if (holders.FirstOrDefault(h => holders.All(o => o == h || Direct(h, o))) is { } ruled)
        {
            if (Above(ruled) != null) return (null, "the modlist's rules go in a circle");
            (set, how) = (ruled, "the modlist's mod rules");
        }
        if (set != null)   // a deploy that didn't have the winner's copy says nothing against it
            return last != null && !same(last, set) && set.Deployed && ChangedSince(set, file, at!) != true
                ? (null, $"{how} {(how.EndsWith('s') ? "say" : "says")} {set.Id}, but the last deploy used {last.Id}") : (set, how);
        if (last == null) return (null, "nothing says which wins");
        if (!holders.Contains(last)) return (null, $"the last deploy used {last.Id}, but the modlist has a file override that keeps its copy out");
        if (Above(last) is { } higher) return (null, $"the last deploy used {last.Id}, but the modlist's rules put {higher.Id} above it");
        if (holders.FirstOrDefault(h => !h.Deployed && !same(h, last)) is { } late) return (null, $"the last deploy used {last.Id}, but {late.Id} wasn't in it");
        foreach (var h in holders.Where(h => h == last || !same(h, last)))
            if (ChangedSince(h, file, at!) is not false and var changed)
                return (null, $"the last deploy used {last.Id}, but " + (changed == true ? $"the copy in {h.Id} was added or changed after it"
                    : $"Vortex's record doesn't say whether the copy in {h.Id} is older"));
        return (last, "Vortex's deployment record");
    }

    /// <summary>The mods, highest priority first: every settled conflict's winner before its losers. When the winners
    /// go in a circle (one list of folders can't give them all), the files it gets wrong are named.</summary>
    static List<Mod> Priority(VortexOrder vo, List<Mod> mods)
    {
        var above = mods.ToDictionary(m => m.Id, _ => new HashSet<string>(Ci), Ci);   // id -> the ids that must come first
        foreach (var c in vo.Conflicts.Where(c => c.Winner != null))
            foreach (var loser in c.Mods.Where(x => !Ci.Equals(x, c.Winner)))
                above[loser].Add(c.Winner!);
        var order = new List<Mod>();
        var placed = new HashSet<string>(Ci);
        var left = mods.ToList();
        while (left.Count > 0)
        {
            var next = left.FirstOrDefault(m => above[m.Id].All(placed.Contains))
                       // a circle: take one whose waiting predecessors all wait on it too, so nothing outside is jumped
                       ?? left.First(m => Before(m.Id).All(p => Before(p).Contains(m.Id)));
            left.Remove(next);
            placed.Add(next.Id);
            order.Add(next);
        }
        // every unplaced id that must come before this one, directly or through others
        HashSet<string> Before(string id)
        {
            var seen = new HashSet<string>(Ci);
            var todo = new Stack<string>([id]);
            while (todo.Count > 0)
                foreach (var p in above[todo.Pop()])
                    if (!placed.Contains(p) && seen.Add(p)) todo.Push(p);
            return seen;
        }
        var at = order.Select((m, i) => (m.Id, i)).ToDictionary(x => x.Id, x => x.i, Ci);
        // a plugin is read by its path (PluginPaths), so only the other files depend on the folder order
        var wrong = vo.Conflicts.Where(c => c.Winner != null && c.Mods.Any(x => at[x] < at[c.Winner])).ToList();
        vo.OutOfPlace.AddRange(wrong.Where(c => !c.File.Contains('\\') && IsPlugin(c.File)).Select(c => c.File));
        wrong.RemoveAll(c => vo.OutOfPlace.Contains(c.File));
        if (wrong.Count > 0)
            vo.Problems.Add($"{wrong.Count} file{(wrong.Count == 1 ? "" : "s")} can't be read from the winning mod, because the winners go in a circle " +
                            $"(first: {wrong[0].File}, which {wrong[0].Winner} wins)");
        return order;
    }

    static string? InFolder(string? dir, string name) =>
        dir != null && Directory.Exists(dir) ? Directory.EnumerateFiles(dir).FirstOrDefault(f => Ci.Equals(System.IO.Path.GetFileName(f), name)) : null;

    static void Find(VortexOrder vo, List<Entry> entries, List<Mod> order, string data, string? myGames, string? extraDir)
    {
        var listed = new HashSet<string>(entries.Select(e => e.Name), Ci);
        var unresolved = vo.Unresolved.ToDictionary(c => c.File, c => c.NoCopy ? c.How : $"two or more staged mods hold it with different content and it isn't known which wins ({c.How})", Ci);
        var winners = vo.Conflicts.Where(c => c.Winner != null).ToDictionary(c => c.File, c => c.Winner!, Ci);
        foreach (var e in entries)
        {
            if (InFolder(extraDir, e.Name) is { } given)
            {
                vo.Plugins.Add(new(System.IO.Path.GetFileName(given), e.Enabled, e.ModId, "--extra-data", given, null));
                continue;
            }
            var open = unresolved.TryGetValue(e.Name, out var why);
            var own = order.FirstOrDefault(m => Ci.Equals(m.Id, e.ModId) && m.Files.ContainsKey(e.Name));
            var mod = winners.TryGetValue(e.Name, out var won) ? order.First(m => Ci.Equals(m.Id, won))
                : own ?? order.FirstOrDefault(m => m.Files.ContainsKey(e.Name));
            string where;
            string? path, note = null, used = mod?.Id ?? e.ModId;
            var name = mod != null ? System.IO.Path.GetFileName(mod.Files[e.Name]) : e.Name;   // the export is in lower case
            if (open && mod != null)
            {
                (where, path) = ("left out", null);
                note = why;
                if (e.Enabled) vo.Problems.Add($"{name}: {note}, plugin skipped");
                used = e.ModId;
            }
            else if (mod != null)
            {
                (where, path) = (mod == own ? "staging" : "another mod", mod.Files[e.Name]);
                if (mod != own && e.ModId != null) note = $"the export names mod {e.ModId}, but {(own == null ? "the file is in" : "the copy that wins is in")} {mod.Id}";
                var deployed = InFolder(data, e.Name);
                try
                {
                    if (deployed != null && !SameBytes(path, deployed)) note = (note == null ? "" : note + "; ") + "Data holds a different copy (the staged one isn't deployed)";
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { note = (note == null ? "" : note + "; ") + $"Data's copy can't be compared ({x.Message})"; }
            }
            else if (InFolder(myGames, e.Name) is { } mine) (where, path) = ("My Games", mine);
            else if (InFolder(data, e.Name) is { } inData) (where, path) = ("Data", inData);
            else
            {
                (where, path) = ("not found", null);
                note = e.ModId == null ? "it isn't in Data, and the export names no mod for it"
                    : $"it isn't in Data or in an enabled mod's folder (the export names mod {e.ModId})";
            }
            if (mod == null && path != null) name = System.IO.Path.GetFileName(path);
            vo.Plugins.Add(new(name, e.Enabled, used, where, path, note));
            if (mod != null && path != null) vo.PluginPaths[name] = path;
        }
        foreach (var m in order)
            foreach (var f in m.Files.Keys.Where(f => !f.Contains('\\') && IsPlugin(f) && !listed.Contains(f)).OrderBy(f => f, Ci))
                vo.NotInExport.Add($"{f} ({m.Id})");
    }

    /// <summary>For a record that wasn't found, after "check that it was enabled in Vortex when the load order was exported".</summary>
    public string AndDeployed => ModlistFile == null ? " and that it is deployed (only --vortex-modlist reads mods that aren't)" : "";

    /// <summary>The conflict command that checks this load order again from new exports, for the reports.</summary>
    public string RerunCommand(string options) => "sf-mod-check conflict --vortex-loadorder <the new load order export>" +
        (ModlistFile != null ? " --vortex-modlist <the new modlist export>" : "") + options;

    /// <summary>The findings as text lines, each list cut at max with the way to see the rest.</summary>
    public static string Text(VortexOrder vo, int max = 20)
    {
        var sb = new System.Text.StringBuilder();
        void Line(string s) => sb.Append(SafeText.OneLine(s)).Append('\n');
        void List<T>(string head, IReadOnlyList<T> items, Func<T, string> text)
        {
            if (items.Count == 0) return;
            Line($"{head} ({items.Count}):");
            foreach (var i in items.Take(max)) Line("  " + text(i));
            if (items.Count > max) Line($"  and {items.Count - max} more (--verbose lists them all)");
        }
        if (vo.ModlistFile == null)
        {
            Line(vo.Order.Source);
            Line($"plugins: {vo.Order.Listed.Count + vo.Order.TurnedOff.Count} listed, {vo.Order.TurnedOff.Count} disabled");
            List("problems", vo.Problems, x => x);
            List("notes", vo.Notes, x => x);
            return sb.ToString();
        }
        var by = vo.Plugins.GroupBy(p => p.Where).ToDictionary(g => g.Key, g => g.Count());
        Line(vo.Order.Source);
        Line($"plugins: {vo.Plugins.Count} listed, {vo.Plugins.Count(p => !p.Enabled)} disabled; read from: " +
             string.Join(", ", new[] { "--extra-data", "staging", "another mod", "Data", "My Games", "not found", "left out" }.Where(by.ContainsKey).Select(k => $"{k} {by[k]}")));
        Line($"mod folders searched: {vo.ModFolders} in {vo.StagingDir}; files two mods share: {vo.Conflicts.Count} differ, {vo.SameContent} are the same");
        List("not found or left out", vo.NotFound.ToList(), p => $"{p.Name}{(p.Enabled ? "" : " (disabled)")}: {p.Note}");
        List("conflicts not settled", vo.Unresolved.ToList(), c => $"{c.File}: {string.Join(", ", c.Mods)} ({c.How})");
        List("conflicts settled", vo.Conflicts.Where(c => c.Winner != null).ToList(), c => $"{c.File}: {c.Winner} wins ({c.How}), over {string.Join(", ", c.Mods.Where(m => !Ci.Equals(m, c.Winner)))}");
        List("notes on plugins", vo.Plugins.Where(p => p.Path != null && p.Note != null).ToList(), p => $"{p.Name}: {p.Note}");
        List("in an enabled mod but not in the export, so not loaded", vo.NotInExport, x => x);
        List("problems", vo.Problems, x => x);
        List("notes", vo.Notes, x => x);
        return sb.ToString();
    }
}
