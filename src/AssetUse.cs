// sf-mod-check asset-use: every model and voice file a plugin names, with where the game finds it, and the files in the
// mod's own archives and loose folders that nothing found names (voice, meshes and geometry).
// Two questions, each answered in one place. Is a file the mod's? An archive is the plugin's with the longest name that
// fits (ArchiveOwners); a loose file is the mod's in the mod's own folder (ModFiles). Does anything name it? This plugin
// first, then every other plugin of the run, each through the same class (PluginAssets.Ask in AssetUsePlugin.cs), then the
// loose files of the shared folders; where a copy lies or whose bytes it has never makes a file used.
// "Nothing found that names it" is never "safe to delete": scripts can build paths, and other plugins can use a file.
// Names that count:
//   records       model paths (the plugin's own records and overrides), and any stored text ending in .nif or .mesh
//   meshes        the geometry files a .nif names, and .nif or .mesh text in the mod's .nif, .mat, .json, .psfx, .blob and
//                 .pex files (particle files name the meshes they throw)
//   game rules    voice files by a line's file number (the lip file beside it too), face geometry by NPC FormID,
//                 LOD and terrain meshes by name, hat_facebones.nif beside a hat.nif that counts (none of the 280 in the
//                 game is named by a record, and each one has its hat.nif)
//   other plugins the same rules, for the masters, the plugins in the same folders and the installed add-ons, but not the game's
//   replacing     a file that replaces one of the game's, a master's or another loaded archive's under the same path is
//                 used by definition
// Not judged, with the reason, and never "unused": a file that nothing found names while something that could name it
// wasn't read, or isn't known (see PluginAssets.Gaps).
// Read only: nothing here writes anything.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>What AssetUse.Run reads. Plugin: the plugin file. DataDir: the game's Data folder (its archives are "the
/// game's"). MastersDirs: more folders with masters, archives and loose files. ModFolders: folders whose loose meshes,
/// geometries and voice files are all this mod's (the plugin's own folder is one when it isn't a Data folder).</summary>
public sealed record AssetUseSettings(string Plugin, string DataDir)
{
    public IReadOnlyList<string> MastersDirs { get; init; } = [];
    public IReadOnlyList<string> Inis { get; init; } = [];
    public string Language { get; init; } = "en";
    public IReadOnlyList<string> ModFolders { get; init; } = [];
}

/// <summary>A file the plugin names. Kind "model" or "voice". Place "loose", "archive", "game" or "missing"; Where is
/// the loose path or the archive's file name. NoLip: a voice file with no .ffxanim.</summary>
public sealed record NamedAsset(string Kind, string Path, string Place, string? Where, IReadOnlyList<string> Users)
{
    public bool NoLip { get; init; }
}

/// <summary>A file of the mod's that nothing found names. Kind "voice", "mesh" or "geometry". Where: the archive's file
/// name, or the loose file's full path. Also a file that couldn't be judged; Why then says what isn't known.</summary>
public sealed record UnusedAsset(string Kind, string Path, string Where, string Why);

/// <summary>A file of the mod's that is used, by which rule, and by which plugin.</summary>
public sealed record UsedAsset(string Path, AssetRule Rule, string By);

/// <summary>What the run knows of one file. Rule: why it is used, null when nothing found uses it. By: the plugin that uses it (or its
/// mesh), or whose Gap it is. Has: the plugin whose file names it.</summary>
internal sealed record AssetVerdict(AssetRule? Rule)
{
    public PluginAssets? By { get; init; }
    public PluginAssets? Has { get; init; }
    public string? Mesh { get; init; }
    public string? Gap { get; init; }
    public string Why { get; init; } = "";
}

public sealed class AssetUseResult
{
    public string Plugin = "";
    /// <summary>Why it couldn't run; null when it did.</summary>
    public string? Error;
    public readonly List<NamedAsset> Named = new();
    public readonly List<UnusedAsset> Unused = new();
    /// <summary>The mod's own voice, mesh and geometry files looked at, and why the used ones count.</summary>
    public int ModFiles, UsedByName, UsedByGameRule, Replaces;
    /// <summary>Every file of the mod's that is used, with the rule.</summary>
    public readonly List<UsedAsset> Used = new();
    /// <summary>Files of the mod's that another plugin uses and this one doesn't. Why says which.</summary>
    public readonly List<UnusedAsset> UsedByOthers = new();
    /// <summary>The other plugins asked; empty when this plugin names every file itself.</summary>
    public readonly List<string> Asked = new();
    /// <summary>Files of the mod's that nothing found names, while something that may use them isn't known.</summary>
    public readonly List<UnusedAsset> NotJudged = new();
    /// <summary>The mod's archives and loose folders whose files were looked at.</summary>
    public readonly List<string> Searched = new();
    /// <summary>What couldn't be read or judged: with any of these the lists may be wrong or incomplete.</summary>
    public readonly List<string> NotChecked = new();
    public readonly List<string> Notes = new();
    public int Missing => Named.Count(n => n.Place == "missing");
    public int ExitCode => Error != null ? 2 : Missing > 0 || Unused.Count > 0 || NotJudged.Count > 0 || NotChecked.Count > 0 ? 1 : 0;
}

public static class AssetUse
{
    public const int DefaultMax = 100;

    public static AssetUseResult Run(AssetUseSettings s)
    {
        try { return Read(s); }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"asset-use: stopped: {e}");
            return new AssetUseResult
            {
                Plugin = Path.GetFileName(s.Plugin),
                Error = $"{Path.GetFileName(s.Plugin)}, a master or a folder given can't be read ({Why(e)}). Check this account can read it and no other program has it open",
            };
        }
    }

    static AssetUseResult Read(AssetUseSettings s)
    {
        var r = new AssetUseResult { Plugin = Path.GetFileName(s.Plugin) };
        var full = Path.GetFullPath(s.Plugin);
        // the command line gives the mirror's copy of a plugin in the Data folder; its archives and loose files are in Data
        if (DataFolder.RealOf(full) is { } real) full = Path.Combine(real, r.Plugin);
        if (!File.Exists(full)) { r.Error = $"there is no plugin file {full}"; return r; }
        var data = Path.GetFullPath(s.DataDir);
        var dirs = s.MastersDirs.Select(Path.GetFullPath).ToList();
        // "MyMod\" and "MyMod" are one folder
        var modFolders = s.ModFolders.Select(m => Path.TrimEndingDirectorySeparator(Path.GetFullPath(m))).ToList();
        foreach (var m in modFolders)
            if (!Directory.Exists(m)) { r.Error = $"there is no mod folder {m}"; return r; }
        var pluginDir = DataFolder.Plugins(data);
        var read = DataFolder.CopyPath(full, data);
        // the copy's folder, not the live Data folder
        using var run = new AssetUseRun(s, data, pluginDir, Path.GetDirectoryName(full)!, dirs, modFolders, dirs.Prepend(Path.GetDirectoryName(read)!).ToList());
        foreach (var m in BuildKit.GameData.HeaderMasters(read))
            if (run.Pool.TryOpen(m) == null)
            {
                var gone = MissingMaster(run.Pool, m, []) ?? m;
                r.Error = $"the master {gone}{(gone == m ? "" : $", which {m} needs,")} isn't installed, so the plugin's records can't be read. Install it, or give its folder with --masters-dir";
                return r;
            }
        var plugin = new PluginAssets(run, read, modFolders, null, r);
        var others = new List<PluginAssets>();
        try { Lists(r, run, plugin, others); }
        finally { foreach (var p in others.Append(plugin)) p.Close(); }
        return r;
    }

    /// <summary>The two lists: the files that the plugin names, and the mod's own files that no plugin of the run uses.</summary>
    static void Lists(AssetUseResult r, AssetUseRun run, PluginAssets plugin, List<PluginAssets> others)
    {
        plugin.ReadAll();
        var judged = plugin.Files.Where(f => Kind(f.Rel) != null).ToList();
        r.ModFiles = judged.Count;
        NamedFiles(r, run, plugin);

        // ---- the other plugins, listed and read only when a question needs them ----
        bool listed = false;
        List<PluginAssets> Others()
        {
            if (listed) return others;
            listed = true;
            foreach (var (path, isMaster, problem) in OtherPlugins(run, plugin))
            {
                var o = new PluginAssets(run, path, [], plugin, new AssetUseResult()) { IsMaster = isMaster };
                if (problem != null) o.Fail(problem);
                others.Add(o);
            }
            r.Asked.AddRange(others.Select(o => o.Name));
            // an add-on that can't be asked, because only its archive is here
            foreach (var (archive, owner) in NoPlugin(plugin)) others.Add(PluginAssets.NotFound(run, plugin, owner, archive));
            return others;
        }
        PluginAssets? installed = null;
        PluginAssets Installed() => installed ??= PluginAssets.Installed(plugin, Others());

        // a build that lacks a file can look complete because an installed copy of the mod has it. A file that a master names is the master's
        foreach (var dir in plugin.Elsewhere)
        {
            if (!plugin.IsInstalledIn(dir) || dir.Equals(Path.TrimEndingDirectorySeparator(plugin.Own), StringComparison.OrdinalIgnoreCase)) continue;
            var there = r.Named.Where(n => n.Place == "loose" && !plugin.Owns(n.Path) && plugin.InArchive(n.Path) == null && plugin.Index.LooseFile(dir, n.Path) == n.Where)
                .Select(n => n.Path).Where(p => !Others().Any(o => o.IsMaster && o.NamesInRecords(p))).ToList();
            if (there.Count > 0)
                r.Notes.Add($"{there.Count:N0} named file{(there.Count == 1 ? " is" : "s are")} loose in {dir} beside an installed copy of this plugin, and not among the mod's own files looked at, so " +
                            $"{(there.Count == 1 ? "it" : "they")} may be missing from this copy of the mod: {string.Join(", ", there.Take(5))}{(there.Count > 5 ? $" and {there.Count - 5:N0} more" : "")}");
        }

        // ---- does anything use the file? ----
        var known = new Dictionary<string, AssetVerdict>(StringComparer.Ordinal);
        AssetVerdict Decide(string rel) => known.TryGetValue(rel, out var v) ? v : known[rel] = Ask(rel);
        AssetVerdict Ask(string rel)
        {
            var answers = new List<(PluginAssets By, AssetAnswer A)>();
            AssetVerdict? AskOne(PluginAssets p)
            {
                var a = p.Ask(rel, Decide);
                answers.Add((p, a));
                return a.Rule == null ? null : new AssetVerdict(a.Rule) { By = a.By ?? p, Has = p, Mesh = a.Mesh };
            }
            if (AskOne(plugin) is { } own) return own;
            foreach (var o in Others()) if (AskOne(o) is { } theirs) return theirs;
            var voice = Kind(rel) == "voice";
            if (!voice && AskOne(Installed()) is { } loose) return loose;

            // no plugin names it. It can still replace a file of another mod's
            var first = answers[0].A;
            var ownFolder = answers.Any(a => a.A.OwnFolder);
            string? unsure = null;
            if (!ownFolder)
                foreach (var (p, _) in answers)
                {
                    if (p.LooseElsewhere(rel) is not { } there) continue;
                    if (there.Replaces) return new AssetVerdict(AssetRule.Replaces) { By = p, Has = p };
                    unsure ??= there.Why;
                }
            // what isn't known and could still use it, so that it isn't called unused
            if (first.Unknown != null && answers.All(a => a.A.Unknown != null || a.By == installed)) return new AssetVerdict(null) { Gap = first.Unknown };
            if (answers.FirstOrDefault(a => a.A.Gap != null) is { A: not null } open) return new AssetVerdict(null) { Gap = open.A.Gap, By = open.By };
            var gap = unsure ?? (ownFolder ? null : answers.Select(a => a.By.ReplacesGap(rel)).FirstOrDefault(g => g != null));
            foreach (var (p, _) in answers) gap ??= voice && p != plugin ? null : p.FolderNote(rel);
            return new AssetVerdict(null) { Gap = gap, Why = first.Why };
        }

        var decisive = new HashSet<PluginAssets>();
        // meshes first, as the lists show them
        foreach (var f in judged.OrderBy(f => Kind(f.Rel) == "geometry" ? 1 : 0).ThenBy(f => f.Rel, StringComparer.Ordinal))
        {
            var (kind, v) = (Kind(f.Rel)!, Decide(f.Rel));
            if (v.Rule is { } rule)
            {
                r.Used.Add(new UsedAsset(f.Rel, rule, v.By!.Name));
                if (v.By == plugin && v.Has == plugin)
                {
                    if (rule == AssetRule.Replaces) r.Replaces++;
                    else if (rule is AssetRule.Record or AssetRule.Text or AssetRule.MeshGeometry) r.UsedByName++;
                    else r.UsedByGameRule++;
                }
                else r.UsedByOthers.Add(new UnusedAsset(kind, f.Rel, f.Where, How(v, plugin)));
            }
            else if (v.Gap != null)
            {
                r.NotJudged.Add(new UnusedAsset(kind, f.Rel, f.Where, v.Gap));
                if (v.By != null) decisive.Add(v.By);
            }
            else r.Unused.Add(new UnusedAsset(kind, f.Rel, f.Where, v.Why));
        }
        // an archive that the first list couldn't read either is said once
        foreach (var line in decisive.Where(p => p != plugin).SelectMany(p => p.R.NotChecked).Distinct().ToList())
            if (!r.NotChecked.Contains(line) && !plugin.Index.Unreadable.Any(u => line.Contains(u.Archive + " ", StringComparison.OrdinalIgnoreCase)))
                r.NotChecked.Add($"{line}{(line.Contains("aren't judged") ? "" : ", so files of the mod that nothing found names aren't judged")}");

        // ---- whose files the archives hold ----
        var stem = Path.GetFileNameWithoutExtension(plugin.Name);
        var archives = plugin.Files.Where(f => !f.Loose).Select(f => f.Where).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (archives.Count > 0 && run.SearchDirs.SelectMany(PluginsIn).Select(p => Path.GetFileName(p)!).FirstOrDefault(p => Path.GetFileNameWithoutExtension(p).Equals(stem, StringComparison.OrdinalIgnoreCase) && !p.Equals(plugin.Name, StringComparison.OrdinalIgnoreCase)) is { } twin)
            r.Notes.Add($"{twin} has the same name before the extension, so the archives beside {plugin.Name} are both plugins' and their files are looked at as the mod's here too. {twin} is asked about them");
        foreach (var (archive, owner) in NoPlugin(plugin))
            r.Notes.Add($"{archive} is looked at as this mod's, because no plugin named \"{owner}\" was found in the folders searched. When it is an add-on's, give the add-on's folder with --masters-dir");

        if (plugin.FolderText.Any())
            r.Notes.Add($"a script or record can build a path while the game runs; folder text found: {string.Join(", ", plugin.FolderText.Order(StringComparer.Ordinal).Take(5))}");
        Log.Write($"asset-use: {plugin.Lower}: {r.Named.Count} named, {r.Missing} missing; {r.ModFiles} mod files, {r.Unused.Count} unused, " +
                  $"{r.UsedByName} by name, {r.UsedByGameRule} by a game rule, {r.UsedByOthers.Count} by another plugin, {r.Replaces} replace another file, {r.NotJudged.Count} not judged, {r.NotChecked.Count} not checked; {r.Asked.Count} other plugins asked");
        foreach (var x in r.NotChecked) Log.Write($"asset-use: not checked: {x}");
    }

    /// <summary>The mod's archives with a name between the plugin's and the last part ("MyMod - Addon - Main.ba2"), and that name: an add-on's
    /// whose plugin isn't in the folders searched, or the mod's own.</summary>
    static IEnumerable<(string Archive, string Owner)> NoPlugin(PluginAssets plugin) => plugin.Files.Where(f => !f.Loose).Select(f => f.Where).Distinct(StringComparer.OrdinalIgnoreCase)
        .Where(a => a.LastIndexOf(" - ", StringComparison.Ordinal) > plugin.Stem.Length).Select(a => (a, a[..a.LastIndexOf(" - ", StringComparison.Ordinal)]));

    /// <summary>How another plugin uses a file, for the list.</summary>
    static string How(AssetVerdict v, PluginAssets plugin)
    {
        var (by, has) = (v.By!.Name, v.Has!.Name);
        if (v.Mesh == null) return v.Rule == AssetRule.Replaces ? $"{by} has it too, and it replaces another mod's file" : $"{by} uses it";
        if (v.By.Unowned) return $"the installed loose {v.Mesh} replaces a file of the game or of another mod, and names it";
        return v.By != plugin ? $"{by} uses {v.Mesh}, which names it" : v.Has.Unowned ? $"{by} uses {v.Mesh}, and the installed loose copy names it" : $"{has} has {v.Mesh}, which names it";
    }

    /// <summary>The first list: the models the plugin's records name and the voice files of its lines, with where each is.</summary>
    static void NamedFiles(AssetUseResult r, AssetUseRun run, PluginAssets p)
    {
        (string Place, string? Where) Find(string rel) =>
            p.Index.LoosePath(rel) is { } loose ? ("loose", loose) : p.InArchive(rel) is { } a ? (a.Game ? "game" : "archive", Path.GetFileName(a.Path)) : ("missing", null);
        foreach (var (path, users) in p.Models)
        {
            var (place, where) = Find(path);
            r.Named.Add(new NamedAsset("model", path, place, where, users.Distinct().ToList()));
        }
        var inherited = r.Named.Count(n => n.Place == "missing" && n.Users.All(u => !u.EndsWith($":{p.Name}]", StringComparison.OrdinalIgnoreCase)));
        if (inherited > 0)
            r.Notes.Add($"{inherited:N0} missing model{(inherited == 1 ? " is" : "s are")} named only by the plugin's overrides of a master's records. The master's own copy may name {(inherited == 1 ? "it" : "them")} too: " +
                        "some records of the game name a model it doesn't have");

        var anyVoice = new Dictionary<string, List<string>>(StringComparer.Ordinal);   // number with no voice type -> lines
        var voice = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var l in p.VoiceLines)
            foreach (var key in l.VoiceTypes.Count == 0 ? [l.Hex] : l.VoiceTypes.Select(vt => $@"sound\voice\{p.Lower}\{vt}\{l.Hex}.wem"))
            {
                IDictionary<string, List<string>> map = l.VoiceTypes.Count == 0 ? anyVoice : voice;
                if (!map.TryGetValue(key, out var u)) map[key] = u = new();
                u.Add(l.Info);
            }
        void Voice(string path, List<string> users)
        {
            var (place, where) = Find(path);
            r.Named.Add(new NamedAsset("voice", path, place, where, users.Distinct().ToList()) { NoLip = place != "missing" && Find(Lip(path)).Place == "missing" });
        }
        foreach (var (path, users) in voice) Voice(path, users);
        if (anyVoice.Count > 0)
        {
            // only where the game looks: a voice type's folder, then the file
            var prefix = $@"sound\voice\{p.Lower}\";
            var found = p.GeneralArchives.SelectMany(run.Names).Concat(p.Files.Where(f => f.Loose).Select(f => f.Rel))
                .Concat(p.Index.LooseDirs.SelectMany(d => p.LooseIn(d, "sound", "voice", p.Lower)).Select(x => x.Rel))
                .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".wem", StringComparison.Ordinal) && n.Count(c => c == '\\') == 4)
                .Distinct().ToLookup(n => Path.GetFileNameWithoutExtension(n[(n.LastIndexOf('\\') + 1)..]), StringComparer.Ordinal);
            foreach (var (hex, users) in anyVoice.OrderBy(x => x.Key, StringComparer.Ordinal))
                if (found.Contains(hex))
                    foreach (var f in found[hex].Order(StringComparer.Ordinal)) Voice(f, users);
                else
                    r.Named.Add(new NamedAsset("voice", $@"{prefix}*\{hex}.wem", "missing", null, users.Distinct().ToList()));
        }
        // as ba2 find says it
        var both = r.Named.Count(n => n.Place == "loose" && p.InArchive(n.Path) != null);
        if (both > 0 && !AssetIndex.LooseFilesReplaceArchives(run.Inis))
            r.Notes.Add($"{both:N0} named file{(both == 1 ? " is" : "s are")} both loose and in a loaded archive. A loose file replaces the archived copy only when an INI sets [Archive] bInvalidateOlderFiles=1 and " +
                        "sResourceDataDirsFinal= (the usual setup for loose-file mods), and the INIs read don't, so the game may use the archived copy instead (add yours with --ini)");
        if (p.VoiceLines.Count > 0 && r.Named.Where(n => n.Kind == "voice").All(n => n.Place == "missing"))
            r.Notes.Add("none of the voice files the plugin's lines name was found, so its dialogue is silent, subtitles only");
        if (p.InBlocks.Count > 0)
            r.Notes.Add($"{p.InBlocks.Count:N0} model{(p.InBlocks.Count == 1 ? " is" : "s are")} named only inside a longer block of data (an effect sequence, distance models, a furniture's markers, a script property), so " +
                        $"{(p.InBlocks.Count == 1 ? "it isn't in the list and wasn't" : "they aren't in the list and weren't")} looked for: {string.Join(", ", p.InBlocks.Take(5))}{(p.InBlocks.Count > 5 ? $" and {p.InBlocks.Count - 5:N0} more" : "")}");
        if (p.Models.Count == 0 && p.VoiceLines.Count == 0) r.Notes.Add("the plugin has no model field and no voiced line");
    }

    /// <summary>Whether a "NAME [SIG:000000:plugin.esm]" is a record of one of the game's own plugins.</summary>
    internal static bool IsOfficialsRecord(string user) => LoadOrderSetup.IsOfficial(user[(user.LastIndexOf(':') + 1)..].TrimEnd(']'));

    internal static bool IsLod(string rel) => rel.StartsWith(@"meshes\lod\", StringComparison.Ordinal) || rel.StartsWith(@"meshes\terrain\", StringComparison.Ordinal);

    internal const string Faces = @"meshes\actors\character\facegendata\facegeom\";

    /// <summary>Whether a mesh is a skeleton in the actor folder of a race's animations.</summary>
    internal static bool IsRaceSkeleton(string rel, string actor) => rel.StartsWith(actor, StringComparison.Ordinal) && rel.EndsWith(@"\skeleton.nif", StringComparison.Ordinal)
        && rel[actor.Length..].Replace(@"_1stperson\", "").StartsWith(@"characterassets\", StringComparison.Ordinal);

    /// <summary>The files whose text can name a mesh or a geometry file.</summary>
    internal static bool HoldsNames(string rel) => Path.GetExtension(rel) is ".nif" or ".mat" or ".json" or ".psfx" or ".blob" or ".pex";

    /// <summary>Gives on the fields of every record of a plugin file. Returns why some may not have been read, or null. An
    /// error in the group layout hides no field, so it isn't one of the reasons.</summary>
    internal static string? WalkFields(string plugin, Action<RawRecord, IEnumerable<(string Sig, byte[] Bytes)>> on)
    {
        using var raw = new RawFile(plugin);
        string? problem = null;
        bool reading = false;
        var walker = new RawWalker(raw, deep: true, (severity, _, text) => { if (reading && severity == "ERROR") problem ??= text; })
        {
            OnRecord = _ => reading = true,
            OnFields = (rec, fields) => { reading = false; on(rec, fields); },
        };
        walker.Walk();
        return (walker.StoppedEarly ?? problem) is { } why ? SafeText.OneLine(why) : null;
    }

    /// <summary>The other plugins that are asked whether they name a file: the masters, the plugins in the mod's folders and
    /// the --masters-dir folders, and the installed ones that have this plugin as a master or its name before the extension. The game's own aren't: they are
    /// big, and a file that replaces one of the game's is found by the game's archives. One of each name.</summary>
    static List<(string Path, bool IsMaster, string? Problem)> OtherPlugins(AssetUseRun run, PluginAssets plugin)
    {
        var found = new List<(string Path, bool IsMaster, string? Problem)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { plugin.Name };
        foreach (var m in plugin.MasterNames)
            if (!LoadOrderSetup.IsOfficial(m) && run.Pool.Locate(m) is { } at && names.Add(m)) found.Add((at, true, null));
        void Folder(string dir, bool shared)
        {
            foreach (var path in PluginsIn(dir))
            {
                var name = Path.GetFileName(path);
                if (LoadOrderSetup.IsOfficial(name) || names.Contains(name)) continue;
                string? problem = null;
                if (shared && !Path.GetFileNameWithoutExtension(name).Equals(plugin.Stem, StringComparison.OrdinalIgnoreCase))
                    try
                    {
                        // one that can't be read may be an add-on
                        if (RawHeader.Read(path) is not { } h) problem = "it has no plugin header";
                        else if (!h.Masters.Contains(plugin.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    }
                    catch (Exception e) when (Fatal.Recoverable(e)) { problem = Why(e); }
                names.Add(name);
                found.Add((path, false, problem));
            }
        }
        foreach (var d in plugin.Mine.Concat(run.Dirs)) Folder(d, IsShared(d, run.Data));
        if (IsShared(plugin.Own, run.Data)) Folder(run.MasterDirs[0], true);   // where the plugin is read from
        Folder(run.PluginDir, true);
        return found;
    }

    /// <summary>The mesh that a "hat_facebones.nif" goes with ("hat.nif"), or null for any other name.</summary>
    internal static string? Hat(string rel)
    {
        const string face = "_facebones.nif";
        return rel.StartsWith(@"meshes\", StringComparison.Ordinal) && rel.EndsWith(face, StringComparison.Ordinal) ? rel[..^face.Length] + ".nif" : null;
    }

    internal static string? Kind(string rel) =>
        rel.StartsWith(@"sound\voice\", StringComparison.Ordinal) && Path.GetExtension(rel) is ".wem" or ".ffxanim" or ".lip" ? "voice"
        : rel.StartsWith(@"meshes\", StringComparison.Ordinal) && rel.EndsWith(".nif", StringComparison.Ordinal) ? "mesh"
        : rel.StartsWith(@"geometries\", StringComparison.Ordinal) && rel.EndsWith(".mesh", StringComparison.Ordinal) ? "geometry"
        : null;

    /// <summary>The data-relative path when the field's bytes are the text of one .nif path, else null.</summary>
    internal static string? WholeModel(byte[] field)
    {
        var text = field.AsSpan().TrimEnd((byte)0);
        if (text.Length <= 4 || text.ContainsAnyExceptInRange((byte)0x20, (byte)0x7E)) return null;
        var path = AssetFiles.DataRel(Encoding.ASCII.GetString(text), "meshes");
        // a body part's node name ("BASE meshes\\a\\b.nif") isn't a file's path
        return path.EndsWith(".nif", StringComparison.Ordinal) && !path.Contains(@" meshes\") ? path : null;
    }

    /// <summary>The actor folder of a race's animation path ("Actors\MyMod\Human\Animations\Gun" gives
    /// "meshes\actors\mymod\human\"), or null when the path has no Animations folder.</summary>
    internal static string? ActorFolder(byte[] field)
    {
        var path = AssetFiles.DataRel(Encoding.ASCII.GetString(field).TrimEnd('\0'), "meshes") + @"\";
        var cut = path.IndexOf(@"\animations\", StringComparison.Ordinal);
        return cut < 0 ? null : (path[..cut] + @"\").Replace(@"\_1stperson\", @"\");
    }

    /// <summary>The first plugin that isn't there: the master itself, or one that it needs. null: none is missing.</summary>
    internal static string? MissingMaster(MasterSet game, string name, HashSet<string> seen) =>
        !seen.Add(name.ToLowerInvariant()) ? null
        : game.Locate(name) is not { } at ? name
        : BuildKit.GameData.HeaderMasters(at).Select(m => MissingMaster(game, m, seen)).FirstOrDefault(m => m != null);

    internal static bool SameBytes(Stream a, Stream b)
    {
        if (a.Length != b.Length) return false;
        var (x, y) = (new byte[1 << 16], new byte[1 << 16]);
        while (true)
        {
            var n = a.ReadAtLeast(x, x.Length, throwOnEndOfStream: false);
            if (b.ReadAtLeast(y, y.Length, throwOnEndOfStream: false) != n || !x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, n))) return false;
            if (n == 0) return true;
        }
    }

    static string Lip(string wem) => wem[..^4] + ".ffxanim";

    internal static string Why(Exception e) => $"{e.GetType().Name}: {SafeText.OneLine(e.Message)}";

    internal static byte[] Capped(string path)
    {
        if (new FileInfo(path).Length > AssetFiles.MaxFileBytes) throw new InvalidDataException($"it is larger than {AssetFiles.MaxFileBytes / (1024 * 1024)} MB");
        return File.ReadAllBytes(path);
    }

    /// <summary>An archive named after an official plugin, in the Data folder or a masters folder.</summary>
    internal static bool IsGameArchive(string path, string data, IReadOnlyList<string> mastersDirs)
    {
        var name = Path.GetFileName(path);
        var cut = name.IndexOf(" - ", StringComparison.Ordinal);
        if (cut < 0 || !LoadOrderSetup.IsOfficial(name[..cut] + ".esm")) return false;
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return mastersDirs.Append(data).Any(d => Path.TrimEndingDirectorySeparator(d).Equals(dir, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The scenes' player topics, as ReleaseVoice.Lines finds them.</summary>
    internal static HashSet<FormKey> PlayerTopics(IStarfieldModGetter mod)
    {
        var set = new HashSet<FormKey>();
        foreach (var s in mod.EnumerateMajorRecords<ISceneGetter>())
            foreach (var a in s.Actions ?? [])
            {
                if (a is IDialogueSceneActionGetter da && a.AliasID == -2) set.Add(da.Topic.FormKey);
                if (a is IPlayerDialogueSceneActionGetter pd) foreach (var d in pd.DialogueList) set.Add(d.PlayerChoice.FormKey);
            }
        return set;
    }

    /// <summary>The loose files under dir\parts, as (data-relative name, full path).</summary>
    internal static IEnumerable<(string Rel, string Full)> Loose(AssetUseResult r, PluginAssets.Gaps gaps, string dir, params string[] parts)
    {
        var list = new List<(string, string)>();
        try
        {
            if (VoiceFileIndex.CiDir(dir, parts) is not { } start) return list;
            var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
            foreach (var f in Directory.EnumerateFiles(start, "*", opts))
                list.Add((Ba2Names.Normalize(Path.GetRelativePath(dir, f)), f));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            r.NotChecked.Add($"the loose files under {Path.Combine([dir, .. parts])} couldn't all be listed ({e.Message})");
            gaps.Files ??= $"the loose files under {Path.Combine([dir, .. parts])} couldn't all be listed, and one of them may name this one";
        }
        return list;
    }

    /// <summary>A folder with the game's own master, or the Data folder itself, is shared by every installed mod.</summary>
    internal static bool IsShared(string dir, string data) =>
        Path.TrimEndingDirectorySeparator(dir).Equals(Path.TrimEndingDirectorySeparator(data), StringComparison.OrdinalIgnoreCase) || File.Exists(Path.Combine(dir, "Starfield.esm"));

    /// <summary>The plugin files in a folder, by name; none when there is no such folder.</summary>
    internal static IEnumerable<string> PluginsIn(string dir) => !Directory.Exists(dir) ? [] :
        Directory.EnumerateFiles(dir).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".esm" or ".esp" or ".esl").Order(StringComparer.OrdinalIgnoreCase);

    /// <summary>The mod's own files: every file of the archives named after the plugin (all languages), and its loose
    /// files. In a folder that is the mod's alone, all its meshes, geometries, voice files and scripts; in a Data
    /// folder, only the voice and face folders that carry the plugin's name.</summary>
    internal static List<ModFile> ModFiles(AssetUseResult r, List<string> modFolders, string full, string data, PluginAssets.Gaps gaps, string of, Func<string, bool> isOwn, out List<string> mine)
    {
        var files = new List<ModFile>();
        var folder = Path.GetDirectoryName(full)!;
        var stem = Path.GetFileNameWithoutExtension(full);
        var plugin = Path.GetFileName(full).ToLowerInvariant();
        var anyCase = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 };
        foreach (var ba2 in Directory.EnumerateFiles(folder, stem + " - *.ba2", anyCase).Where(isOwn).Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(ba2);
            try
            {
                if (Ba2Names.Type(ba2) != "GNRL") continue;
                foreach (var e in Archive.CreateReader(GameRelease.Starfield, ba2).Files)
                    files.Add(new ModFile(Ba2Names.Normalize(e.Path), name, e.GetBytes));
                r.Searched.Add(name);
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                r.NotChecked.Add($"the mod's archive {name}{of} couldn't be read ({Why(e)}), so its files weren't looked at");
                gaps.Files ??= $"{name}{of} couldn't be read, and a file in it may name this one";
            }
        }
        void Add(string dir, params string[] parts)
        {
            foreach (var (rel, path) in Loose(r, gaps, dir, parts)) files.Add(new ModFile(rel, path, () => Capped(path)));
        }
        bool Shared(string dir) => IsShared(dir, data);
        bool SameBeside(string archive)
        {
            if (Directory.EnumerateFiles(folder, Path.GetFileName(archive), anyCase).FirstOrDefault() is not { } beside) return false;
            try
            {
                using var a = File.OpenRead(archive);
                using var b = File.OpenRead(beside);
                return SameBytes(a, b);
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { return false; }   // said to be unread
        }
        mine = modFolders.ToList();
        if (!Shared(folder)) mine.Add(folder);
        mine = mine.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var dir in mine)
        {
            foreach (var top in new[] { "meshes", "geometries", "scripts", "materials", "particles", "sfse" }) Add(dir, top);
            Add(dir, "sound", "voice");
            r.Searched.Add(dir);
            // the same archive in both places (the mod's folder and where a mod manager put it) was read beside the plugin
            if (!dir.Equals(folder, StringComparison.OrdinalIgnoreCase) && Directory.EnumerateFiles(dir, stem + " - *.ba2", anyCase).Any(f => isOwn(f) && !SameBeside(f)))
                r.NotChecked.Add($"the plugin's archives in {dir} weren't read: only those beside the plugin are. Put the plugin and its archives in one folder");
        }
        if (Shared(folder) && !mine.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            // a file that a mod manager put here from the mod folder given is one file, not two
            var given = files.Where(f => f.Loose).ToLookup(f => f.Rel, StringComparer.Ordinal);
            void AddOther(params string[] parts)
            {
                foreach (var (rel, path) in Loose(r, gaps, folder, parts))
                {
                    bool same = false;
                    try { same = given[rel].Any(f => f.IsSameAs(path)); }
                    catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"asset-use: {path} couldn't be compared with the mod folder's ({e.Message})"); }
                    if (!same) files.Add(new ModFile(rel, path, () => Capped(path)));
                }
            }
            AddOther("sound", "voice", plugin);
            AddOther("meshes", "actors", "character", "facegendata", "facegeom", plugin);
            r.Notes.Add($"{folder} holds every installed mod's loose files, so only its voice and face folders named for {plugin} were looked at as this mod's." +
                        (modFolders.Count > 0 ? "" : " Give the mod's own folder to look at the rest (--mod-folder)"));
        }
        // an archived and a loose copy of one name are two files, both listed
        return files.DistinctBy(f => (f.Rel, f.Where.ToLowerInvariant())).ToList();
    }

    /// <summary>File names found as text: ".nif" and ".mesh" paths, and folder text a path could be built from.</summary>
    internal sealed class Mentions
    {
        readonly Dictionary<string, List<string>> paths = new(StringComparer.Ordinal);   // path -> who
        readonly Dictionary<string, List<string>> names = new(StringComparer.Ordinal);   // a name with no folder -> who
        public readonly Dictionary<string, string> Folders = new(StringComparer.Ordinal);   // folder text -> who

        /// <summary>Every run of printable bytes that ends in .nif or .mesh. model: told each .nif path.</summary>
        public void Scan(ReadOnlySpan<byte> d, string who, Action<string>? model = null) => Runs(d, t => Add(t, who, model));

        /// <summary>Every run of 5 or more printable bytes that has a dot or a slash, as every file and folder name does.</summary>
        public static void Runs(ReadOnlySpan<byte> d, Action<string> on)
        {
            if (d.IndexOfAny((byte)'.', (byte)'\\', (byte)'/') < 0) return;
            int start = -1;
            for (int i = 0; i <= d.Length; i++)
            {
                var text = i < d.Length && d[i] >= 0x20 && d[i] < 0x7F && d[i] != '"';
                if (text) { if (start < 0) start = i; continue; }
                if (start >= 0 && i - start > 4 && d[start..i].IndexOfAny((byte)'.', (byte)'\\', (byte)'/') >= 0) on(Encoding.ASCII.GetString(d[start..i]));
                start = -1;
            }
        }

        /// <summary>Whether Add can take something from a text.</summary>
        public static bool Counts(string text) => text.Contains(".nif", StringComparison.OrdinalIgnoreCase) || text.Contains(".mesh", StringComparison.OrdinalIgnoreCase) || text.TrimEnd() is [.., '\\' or '/'];

        public void Add(string text, string who, Action<string>? model = null)
        {
            var t = Ba2Names.Normalize(text.Trim());
            while (t.Contains(@"\\")) t = t.Replace(@"\\", @"\");   // JSON writes each backslash twice
            if (t.StartsWith(@"data\", StringComparison.Ordinal)) t = t[5..];
            if (t.EndsWith(@"\", StringComparison.Ordinal) &&
                (t.StartsWith(@"meshes\", StringComparison.Ordinal) || t.StartsWith(@"geometries\", StringComparison.Ordinal) || t.StartsWith(@"sound\voice\", StringComparison.Ordinal)))
            {
                Folders.TryAdd(t, who);
                return;
            }
            var nif = t.IndexOf(".nif", StringComparison.Ordinal);
            var mesh = t.IndexOf(".mesh", StringComparison.Ordinal);
            var (at, ext, top) = nif >= 0 ? (nif, 4, "meshes") : (mesh, 5, "geometries");
            if (at < 0 || at + ext != t.Length) return;
            if (!t.Contains('\\')) Note(names, t, who);
            Note(paths, AssetFiles.DataRel(t, top), who);
            // a printable byte before the path (a length byte), or a full drive path: from the top folder on as well
            var from = t.IndexOf(top + @"\", StringComparison.Ordinal);
            if (from > 0) Note(paths, t[from..], who);
            // a body part's node name ("BASE meshes\\a\\b.nif") isn't a file's path
            if (nif >= 0 && !t.Contains(@" meshes\")) model?.Invoke(from > 0 ? t[from..] : AssetFiles.DataRel(t, top));
        }

        static void Note(Dictionary<string, List<string>> map, string key, string who)
        {
            if (!map.TryGetValue(key, out var l)) map[key] = l = new();
            if (l.Count < 2 && !l.Contains(who)) l.Add(who);   // two are enough to know someone else names it
        }

        /// <summary>Whether text names this data-relative file: by its path, or by its file name alone. self: text
        /// inside the file itself doesn't count.</summary>
        public bool Names(string rel, string self) => Who(rel, self) != null;

        /// <summary>The first one whose text names it, or null.</summary>
        public string? Who(string rel, string self) => (paths.GetValueOrDefault(rel) ?? []).Concat(names.GetValueOrDefault(rel[(rel.LastIndexOf('\\') + 1)..]) ?? []).FirstOrDefault(w => w != self);

        /// <summary>Who holds the text of a folder this file is in, so its name could be built while the game runs; else null.</summary>
        public string? FolderNote(string rel)
        {
            var hit = Folders.FirstOrDefault(f => rel.StartsWith(f.Key, StringComparison.Ordinal));
            return hit.Key == null ? null : $"{hit.Value} holds the folder text {hit.Key}, so it could build this name";
        }
    }

    // ---- writers ----

    /// <summary>The report. max: rows shown per list (0: all). Every string from a file goes through SafeText.</summary>
    public static void WriteText(TextWriter w, AssetUseResult r, int max = DefaultMax)
    {
        if (r.Error != null) { w.WriteLine($"RESULT: CANNOT CHECK ({SafeText.OneLine(r.Error)})"); return; }
        static string N(int n, string one) => $"{n:N0} {one}{(n == 1 ? "" : "s")}";
        void Cut<T>(List<T> rows, Func<T, string> line)
        {
            foreach (var x in max > 0 ? rows.Take(max) : rows) w.WriteLine("  " + SafeText.OneLine(line(x)));
            if (max > 0 && rows.Count > max) w.WriteLine($"  ... and {rows.Count - max:N0} more (--max 0 lists them all)");
        }
        var places = string.Join(", ", new[] { "loose", "archive", "game", "missing" }.Select(p => $"{r.Named.Count(n => n.Place == p):N0} {p}"));
        w.WriteLine($"Files the plugin names ({r.Named.Count:N0}: {places})");
        // missing first, so a cut list keeps them
        Cut(r.Named.OrderBy(n => n.Place == "missing" ? 0 : 1).ThenBy(n => n.Path, StringComparer.Ordinal).ToList(), n =>
            $"{(n.Place == "missing" ? "MISSING" : n.Place),-8}{n.Path}{(n.Where != null && n.Place != "loose" ? $" [{n.Where}]" : "")}{(n.NoLip ? " (no .ffxanim)" : "")}; {Assets.Users(n.Users)}");
        w.WriteLine();
        w.WriteLine($"Files of the mod with nothing found that names them ({r.Unused.Count:N0} of {N(r.ModFiles, "voice, mesh and geometry file")}; " +
                    $"{r.UsedByName:N0} named, {r.UsedByGameRule:N0} found by a game rule, {r.UsedByOthers.Count:N0} used by another plugin, {r.Replaces:N0} replace a file of the game or of another mod, {r.NotJudged.Count:N0} not judged)");
        Cut(r.Unused, u => $"{u.Path} [{u.Where}]: {u.Why}");
        if (r.ModFiles == 0) w.WriteLine("  (no voice, mesh or geometry file of the mod's own was found to look at)");
        if (r.NotJudged.Count > 0)
        {
            w.WriteLine($"Not judged ({r.NotJudged.Count:N0}): nothing found names them either, but it isn't known whether something uses them");
            Cut(r.NotJudged, u => $"{u.Path} [{u.Where}]: {u.Why}");
        }
        if (r.UsedByOthers.Count > 0)
        {
            w.WriteLine($"Used by another plugin ({r.UsedByOthers.Count:N0}): {Path.GetFileName(r.Plugin)} doesn't name them");
            Cut(r.UsedByOthers, u => $"{u.Path} [{u.Where}]: {u.Why}");
        }
        if (r.Asked.Count > 0) w.WriteLine($"Also asked: {N(r.Asked.Count, "other plugin")}: {SafeText.OneLine(string.Join(", ", r.Asked.Take(10)))}{(r.Asked.Count > 10 ? $" and {r.Asked.Count - 10:N0} more" : "")}");
        w.WriteLine($"Looked in: {(r.Searched.Count == 0 ? "no archive or folder of the mod's own" : SafeText.OneLine(string.Join(", ", r.Searched)))}");
        if (r.NotChecked.Count > 0)
        {
            w.WriteLine();
            w.WriteLine($"Not checked ({r.NotChecked.Count:N0})");
            Cut(r.NotChecked, x => x);
        }
        foreach (var n in r.Notes) w.WriteLine("note: " + SafeText.OneLine(n));
        if (r.Unused.Count > 0)
            w.WriteLine("note: \"nothing found that names it\" doesn't mean a file is safe to delete: a script can build a path, and a plugin or mod that wasn't asked can use it. " +
                        (r.Asked.Count > 0 ? "" : "No other plugin was asked. ") +
                        "The game's own plugins aren't asked");
        w.WriteLine($"RESULT: {N(r.Named.Count, "named file")} ({r.Missing:N0} missing); {N(r.Unused.Count, "file")} of the mod with nothing found that names {(r.Unused.Count == 1 ? "it" : "them")}" +
                    (r.NotJudged.Count > 0 ? $"; {N(r.NotJudged.Count, "file")} not judged" : "") +
                    (r.NotChecked.Count > 0 ? $"; {N(r.NotChecked.Count, "thing")} not checked, so the lists may be incomplete" : ""));
    }

    public static string Json(AssetUseResult r, string version, int max = DefaultMax)
    {
        var o = new JsonObject { ["tool"] = "sf-mod-check asset-use", ["version"] = version, ["plugin"] = r.Plugin };
        if (r.Error != null)
        {
            o["result"] = "cannot run";
            o["error"] = r.Error;
            return o.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        static JsonArray Strings(IEnumerable<string> x) => new(x.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray());
        var named = r.Named.OrderBy(n => n.Place == "missing" ? 0 : 1).ThenBy(n => n.Path, StringComparer.Ordinal).ToList();
        o["result"] = r.ExitCode == 0 ? "ok" : "attention";
        o["named"] = new JsonArray((max > 0 ? named.Take(max) : named).Select(n => (JsonNode)new JsonObject
        {
            ["kind"] = n.Kind, ["path"] = n.Path, ["place"] = n.Place, ["where"] = n.Where, ["noLip"] = n.NoLip, ["users"] = Strings(n.Users),
        }).ToArray());
        o["namedTotal"] = named.Count;
        o["missing"] = r.Missing;
        JsonArray Rows(List<UnusedAsset> l) => new((max > 0 ? l.Take(max) : l).Select(u => (JsonNode)new JsonObject
        {
            ["kind"] = u.Kind, ["path"] = u.Path, ["where"] = u.Where, ["why"] = u.Why,
        }).ToArray());
        o["unused"] = Rows(r.Unused);
        o["unusedTotal"] = r.Unused.Count;
        o["modFiles"] = r.ModFiles;
        o["usedByName"] = r.UsedByName;
        o["usedByGameRule"] = r.UsedByGameRule;
        o["usedByOthers"] = Rows(r.UsedByOthers);
        o["usedByOthersTotal"] = r.UsedByOthers.Count;
        o["replacesFile"] = r.Replaces;
        o["notJudged"] = Rows(r.NotJudged);
        o["notJudgedTotal"] = r.NotJudged.Count;
        o["alsoAsked"] = Strings(r.Asked);
        o["lookedIn"] = Strings(r.Searched);
        o["notChecked"] = Strings(r.NotChecked);
        o["notes"] = Strings(r.Notes);
        return o.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
