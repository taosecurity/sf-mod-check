// sf-mod-check asset-use: what one plugin names and has, and whether it uses a file. The plugin on the command line and
// every other plugin that is asked about its files go through this one class, so a rule added here counts for both.
// Nothing is read before it is needed: a plugin that isn't asked costs nothing.
using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>Why a file counts as used.</summary>
public enum AssetRule
{
    /// <summary>A record names the model in a field of its own.</summary>
    Record,
    /// <summary>Text in a record, mesh, script, material or data file names it.</summary>
    Text,
    /// <summary>A mesh that is used itself names the geometry.</summary>
    MeshGeometry,
    /// <summary>A line of the plugin has the voice file's number.</summary>
    VoiceLine,
    /// <summary>A line of a master has it.</summary>
    MastersVoiceLine,
    /// <summary>The face of an NPC in the plugin.</summary>
    Face,
    /// <summary>The face of a master's NPC.</summary>
    MastersFace,
    /// <summary>hat_facebones.nif of a hat.nif that is used.</summary>
    Facebones,
    /// <summary>A distance or terrain mesh.</summary>
    Lod,
    /// <summary>It replaces a file of the game or of another mod.</summary>
    Replaces,
}

/// <summary>One plugin's answer about one file. Rule: why it uses the file; null when it doesn't, and Why then says why
/// not. Gap: what isn't known of this plugin and could still name the file.</summary>
internal sealed record AssetAnswer(AssetRule? Rule, string Why = "")
{
    public string? Gap { get; init; }
    /// <summary>For geometry: the mesh that names it, and the plugin that uses that mesh.</summary>
    public string? Mesh { get; init; }
    public PluginAssets? By { get; init; }
    /// <summary>The file's folder carries this plugin's own name, so the file replaces nothing.</summary>
    public bool OwnFolder { get; init; }
    /// <summary>The file's folder is named for a plugin that this one doesn't know: why it can't say more.</summary>
    public string? Unknown { get; init; }
}

/// <summary>One file: its data-relative name, where it is, and how to read it. Doubt: a different copy of a file of the
/// mod's in a shared folder, so nobody knows whose it is.</summary>
internal sealed record ModFile(string Rel, string Where, Func<byte[]> Bytes)
{
    public bool Doubt { get; init; }
    public bool Loose => !Where.EndsWith(".ba2", StringComparison.OrdinalIgnoreCase);
    /// <summary>Whether a loose file has the same bytes (a link to this one reads the same).</summary>
    public bool IsSameAs(string path)
    {
        using var a = File.OpenRead(path);
        using Stream b = Loose ? File.OpenRead(Where) : new MemoryStream(Bytes());
        return AssetUse.SameBytes(a, b);
    }
}

/// <summary>What every plugin of one run shares: the folders, the open masters and the archives' names.</summary>
internal sealed class AssetUseRun(AssetUseSettings settings, string data, string pluginDir, string own, List<string> dirs, List<string> modFolders, List<string> masterDirs) : IDisposable
{
    public AssetUseSettings Settings => settings;
    public string Data => data;
    /// <summary>Where Data's plugins are read from (the copy, with the mirror).</summary>
    public string PluginDir => pluginDir;
    public List<string> Dirs => dirs;
    public MasterSet Pool { get; } = DataFolder.MastersFor(pluginDir, masterDirs);
    public List<string> MasterDirs => masterDirs;
    public readonly List<string> Inis = AssetIndex.DefaultInis(data, settings.Inis).ToList();
    /// <summary>The folders for archives and loose files. The plugin's folder comes last, so an old archive beside the plugin doesn't
    /// win over an installed one. A mod folder's loose files are found too, so a file it holds doesn't show as missing.</summary>
    public readonly List<string> SearchDirs = dirs.Concat(modFolders).Append(data).Append(own).ToList();
    public readonly List<string> Officials = Directory.Exists(data)
        ? Directory.EnumerateFiles(data, "*.esm").Select(f => Path.GetFileName(f)!).Where(LoadOrderSetup.IsOfficial).Order(StringComparer.OrdinalIgnoreCase).ToList()
        : [];
    ArchiveOwners? owners;
    public ArchiveOwners Owners => owners ??= new(SearchDirs.Append(pluginDir).SelectMany(AssetUse.PluginsIn).Select(p => Path.GetFileName(p)!)
        .Concat(Pool.LoadOrder.Select(m => m.ModKey.FileName.String)).Append(Path.GetFileName(settings.Plugin)));

    readonly Dictionary<string, HashSet<string>> names = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The names in an archive, read once.</summary>
    public HashSet<string> Names(string archive) => names.TryGetValue(archive, out var set) ? set : names[archive] = Ba2Names.Read(archive).ToHashSet(StringComparer.Ordinal);

    readonly Dictionary<string, FileNames> looseNames = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What a file names. A loose one is read once, also when several plugins have it.</summary>
    public FileNames NamesIn(ModFile f)
    {
        if (!f.Loose) return FileNames.Read(f.Rel, f.Bytes());
        return looseNames.TryGetValue(f.Where, out var n) ? n : looseNames[f.Where] = FileNames.Read(f.Rel, f.Bytes());
    }

    public void Dispose() => Pool.Dispose();
}

/// <summary>The names in one mesh, script, material or data file: its text that names a file or a folder, and for a mesh the geometry
/// files it names. Problem: why those couldn't all be read.</summary>
internal sealed record FileNames(List<string> Text, List<string> Geometry, string? Problem)
{
    public static FileNames Read(string rel, byte[] d)
    {
        var text = new List<string>();
        AssetUse.Mentions.Runs(d, t => { if (AssetUse.Mentions.Counts(t)) text.Add(t); });   // a script's string table is plain text too
        if (!rel.EndsWith(".nif", StringComparison.Ordinal)) return new(text, [], null);
        try
        {
            var (_, meshes, problem) = AssetFiles.NifLinks(d);
            return new(text, meshes.ToList(), problem);
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { return new(text, [], AssetUse.Why(e)); }
    }
}

/// <summary>The plugin an archive belongs to: the one with the longest name that the archive's name starts with, so "MyMod - Addon -
/// Main.ba2" is MyMod - Addon's and not MyMod's. MyMod.esm and MyMod.esp both have MyMod's archives: the game goes by the name
/// before the extension.</summary>
internal sealed class ArchiveOwners(IEnumerable<string> plugins)
{
    readonly List<string> stems = plugins.Select(p => Path.GetFileNameWithoutExtension(p).ToLowerInvariant()).Distinct().OrderByDescending(s => s.Length).ToList();

    /// <summary>The owner's name without its extension, in lower case, or null when no plugin found has the archive.</summary>
    public string? Of(string archive)
    {
        var name = Path.GetFileName(archive);
        return stems.FirstOrDefault(s => name.StartsWith(s + " - ", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>One plugin: the files it names and has, and whether it uses a file. Also the loose files of a shared folder that no plugin is
/// known to own (Installed), which have no records.</summary>
internal sealed class PluginAssets
{
    readonly AssetUseRun run;
    readonly string read;
    readonly PluginAssets? asker;
    readonly List<string> modFolders;
    readonly bool unowned;
    /// <summary>The loose files of the shared folders, which aren't a plugin.</summary>
    public bool Unowned => unowned;

    public string Name { get; }
    /// <summary>The plugin's file name in lower case, and without its extension.</summary>
    public string Lower { get; }
    public string Stem { get; }
    /// <summary>The folder its archives and loose files are beside it in.</summary>
    public string Own { get; }
    public bool IsMaster { get; init; }
    /// <summary>What couldn't be read, notes and the folders looked at. The one that is printed is the asker's.</summary>
    public AssetUseResult R { get; }

    bool IsAsker => asker == null;
    /// <summary>"the plugin" for the one on the command line, else the name.</summary>
    string Who => IsAsker ? "the plugin" : Name;
    string OfWho => IsAsker ? "" : $" of {Name}";

    /// <param name="read">the plugin file to read (with the mirror, the copy)</param>
    /// <param name="asker">the plugin whose files this one is asked about; null: this is that plugin</param>
    public PluginAssets(AssetUseRun run, string read, List<string> modFolders, PluginAssets? asker, AssetUseResult r)
    {
        (this.run, this.read, this.modFolders, this.asker, R) = (run, read, modFolders, asker, r);
        Name = Path.GetFileName(read);
        Lower = Name.ToLowerInvariant();
        Stem = Path.GetFileNameWithoutExtension(Lower);
        Own = DataFolder.AssetDirOf(read);
    }

    PluginAssets(PluginAssets asker, IEnumerable<PluginAssets> others)
    {
        (run, read, modFolders, this.asker, R, unowned) = (asker.run, "", [], asker, new(), true);
        (Name, Lower, Stem, Own) = ("a loose file", "", "", asker.Own);
        recordsRead = filesRead = true;
        Index = asker.Index;
        masterNames = asker.masterNames;
        var known = others.SelectMany(o => o.Files).Where(f => f.Loose).Select(f => f.Where).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in asker.Elsewhere)
            foreach (var top in new[] { "meshes", "scripts", "materials", "particles", "sfse" })
                foreach (var (rel, path) in AssetUse.Loose(R, gaps, dir, top))
                {
                    if (!AssetUse.HoldsNames(rel) || known.Contains(path)) continue;
                    var file = new ModFile(rel, path, () => AssetUse.Capped(path));
                    if (asker.Owns(rel))
                    {
                        // the mod's own file, put there by a mod manager, says nothing new. A different one can be an older copy
                        bool same = false;
                        try { same = asker.files[rel].Any(f => f.IsSameAs(path)); }
                        catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"asset-use: {path} couldn't be compared with the mod's ({e.Message})"); }
                        if (same) continue;
                        file = file with { Doubt = true };
                    }
                    list.Add(file);
                }
        files = list.ToLookup(f => f.Rel, StringComparer.Ordinal);
    }

    /// <summary>A plugin that should be asked and isn't there: only its archive is, among the asker's.</summary>
    public static PluginAssets NotFound(AssetUseRun run, PluginAssets asker, string name, string archive)
    {
        var p = new PluginAssets(run, Path.Combine(asker.Own, name), [], asker, new()) { recordsRead = true, filesRead = true, textRead = true, linesRead = true, Index = asker.Index };
        p.broken = $"no plugin named \"{name}\" was found for {archive}, and it may name it";
        return p;
    }

    /// <summary>The loose files in the shared folders that aren't the mod's and that no plugin asked is known to have.</summary>
    public static PluginAssets Installed(PluginAssets asker, IEnumerable<PluginAssets> others) => new(asker, others);

    // ---- what it reads, each part once ----

    /// <summary>What wasn't read, each as the end of "not judged: ...". Records: scripts that unread records attach. Files: a file of the
    /// plugin's own or an attached script. Geometry: a mesh's geometry names. Others: archives a file could replace one of.</summary>
    internal sealed class Gaps
    {
        public string? Text, Records, Lines, Files, Geometry, Others;

        /// <summary>The actor folders whose animations a race of the plugin names ("meshes\actors\mymod\human\").</summary>
        public readonly HashSet<string> RaceFolders = new(StringComparer.Ordinal);
    }

    readonly Gaps gaps = new();
    string? broken;   // a plugin that couldn't be read at all, as a gap
    bool recordsRead, filesRead, textRead, linesRead;

    MasterSet? game;
    IStarfieldModDisposableGetter? mod;
    public IStarfieldModGetter? Mod => mod;
    List<string> masters = [], masterNames = [];
    public IReadOnlyList<string> MasterNames => masterNames;

    /// <summary>The models the records name in a field of their own, with the records.</summary>
    public readonly SortedDictionary<string, List<string>> Models = new(StringComparer.Ordinal);
    /// <summary>Models named inside a longer field.</summary>
    public readonly SortedSet<string> InBlocks = new(StringComparer.Ordinal);
    readonly HashSet<string> scripts = new(StringComparer.Ordinal), textFiles = new(StringComparer.Ordinal);
    readonly HashSet<(string File, uint Id)> npcs = new();
    ILookup<string, uint> npcsOf = Array.Empty<uint>().ToLookup(_ => "");
    readonly Dictionary<string, HashSet<uint>> faces = new(StringComparer.Ordinal);   // a plugin's name -> the numbers its NPCs' faces can have
    readonly AssetUse.Mentions mentions = new();

    AssetIndex? index;
    public AssetIndex Index { get { if (index == null) Records(); return index ??= BuildIndex(); } private init => index = value; }

    /// <summary>Runs one part. The asker's own errors stop the run; another plugin that can't be read is a gap.</summary>
    void Once(ref bool done, string what, Action part)
    {
        if (done) return;
        done = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try { part(); }
        catch (Exception e) when (!IsAsker && Fatal.Recoverable(e)) { Fail(AssetUse.Why(e)); }
        Log.Write($"asset-use: {Name}: {what} read in {sw.Elapsed.TotalSeconds:F1} s");
    }

    /// <summary>Nothing can be said about a file that this plugin isn't known to use.</summary>
    public void Fail(string why)
    {
        if (broken != null) return;
        broken = $"{Name} couldn't be read ({why}), and it may name it";
        R.NotChecked.Add($"{Name} couldn't be read ({why})");
    }

    void Records() => Once(ref recordsRead, "records", ReadRecords);

    /// <summary>Everything, for the plugin on the command line.</summary>
    public void ReadAll() { Records(); _ = Index; OwnFiles(); Lines(); Text(); }

    /// <summary>The loose files under a folder's sub-folder. One that can't be listed is a gap.</summary>
    public IEnumerable<(string Rel, string Full)> LooseIn(string dir, params string[] parts) => AssetUse.Loose(R, gaps, dir, parts);

    void ReadRecords()
    {
        masters = BuildKit.GameData.HeaderMasters(read).ToList();
        // a plugin of a --mod-folder can have its masters beside it, where the asker's aren't looked for
        var home = Path.GetDirectoryName(read)!;
        game = IsAsker || run.MasterDirs.Append(run.PluginDir).Contains(home, StringComparer.OrdinalIgnoreCase) ? DataFolder.MastersFrom(run.Pool) : DataFolder.MastersFor(run.PluginDir, run.MasterDirs.Prepend(home));
        var missing = masters.Where(m => game.TryOpen(m) == null).Select(m => AssetUse.MissingMaster(game, m, []) ?? m).FirstOrDefault();
        masterNames = game.LoadOrder.Select(m => m.ModKey.FileName.String).ToList();
        if (missing == null) mod = ReadRepair.OpenPastUnknown(read, game.ReadParams());   // what such a component names, the stored text below has
        else Fail($"its master {missing} wasn't found");   // the asker's masters were all found, or it wouldn't run
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var script = $"{Who}'s records couldn't all be read, and a script that one of them attaches may name it";
        try
        {
            foreach (var rec in mod?.EnumerateMajorRecords() ?? [])
            {
                try
                {
                    foreach (var p in Assets.Models(rec))
                    {
                        if (!Models.TryGetValue(p, out var users)) Models[p] = users = new();
                        users.Add(Checker.Name(rec));
                    }
                    foreach (var x in Assets.Scripts(rec)) scripts.Add(Assets.PexPath(x));
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { R.NotChecked.Add($"the files named by {Checker.Name(rec)} may not all be listed ({AssetUse.Why(e)})"); gaps.Records ??= script; }
            }
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            R.NotChecked.Add($"{Who}'s records couldn't all be read ({AssetUse.Why(e)}), so meshes and geometry files that nothing found names aren't judged");
            gaps.Records ??= script;
        }
        var objects = sw.Elapsed;
        try
        {
            Style StyleOf(string file) => game.Locate(file) is { } at && RawHeader.Read(at) is { } h ? h.Style : Style.Full;
            var styles = masters.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(m => m, StyleOf, StringComparer.OrdinalIgnoreCase);
            styles[Name] = RawHeader.Read(read)?.Style ?? Style.Full;
            var ids = new IdMap(Name, styles[Name], masters.Select(m => (m, styles[m])));
            var problem = AssetUse.WalkFields(read, (rec, fields) =>
                {
                    string? id = null;
                    var (file, local, _, _) = ids.DecodeAsRead(rec.FormId);
                    if (rec.Sig == "NPC_") npcs.Add((file.ToLowerInvariant(), IdMap.Mask(local, styles[file])));
                    foreach (var (sig, bytes) in fields)
                    {
                        var path = AssetUse.WholeModel(bytes);
                        AssetUse.Mentions.Runs(bytes, t =>
                        {
                            if (AssetUse.Mentions.Counts(t)) mentions.Add(t, $"{Who}'s {rec.Sig} record", path == null ? n => InBlocks.Add(n) : null);
                            else TextFile(t);
                        });
                        if (rec.Sig == "RACE" && sig == "SAPT" && AssetUse.ActorFolder(bytes) is { } actor) gaps.RaceFolders.Add(actor);
                        if (sig == "EDID") id = Encoding.ASCII.GetString(bytes).TrimEnd('\0');
                        // a field that is one .nif path and nothing else: model paths that Mutagen has no asset link for (a marker
                        // model, a body part's skeleton, a cell's map), and those of a record it can't read
                        if (path == null) continue;
                        if (!Models.TryGetValue(path, out var users)) Models[path] = users = new();
                        users.Add($"{id ?? "(no EditorID)"} [{rec.Sig}:{IdMap.Mask(local, styles[file]):X6}:{file}]");
                    }
                });
            if (problem != null) TextGap("may not all have been read", problem);
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { TextGap("couldn't be read", AssetUse.Why(e)); }
        void TextGap(string what, string why)
        {
            R.NotChecked.Add($"{Who}'s stored text {what} ({why}), so meshes and geometry files that nothing found names aren't judged");
            gaps.Text = $"{Who}'s stored text couldn't all be read, and a record may name it";
        }
        InBlocks.ExceptWith(Models.Keys);
        Log.Write($"asset-use: {Name}: records' models and scripts {objects.TotalSeconds:F1} s, stored text {(sw.Elapsed - objects).TotalSeconds:F1} s");
        npcsOf = npcs.ToLookup(n => n.File, n => n.Id, StringComparer.Ordinal);
    }

    /// <summary>The materials and particle files that a record names: their own text can name a mesh.</summary>
    void TextFile(string text)
    {
        if (text.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)) textFiles.Add(AssetFiles.DataRel(text, "materials"));
        else if (text.EndsWith(".psfx", StringComparison.OrdinalIgnoreCase)) textFiles.Add(AssetFiles.DataRel(text, "particles"));
    }

    // ---- the archives the game loads for it, with the official ones ----

    /// <summary>The general archives in the order the game loads them, and which are the game's or can be replaced.</summary>
    readonly List<(string Path, bool Game, bool Replaceable)> archives = new();
    public IEnumerable<string> GeneralArchives => archives.Select(a => a.Path);

    AssetIndex BuildIndex()
    {
        // every master that was opened (a master's own masters too, as check does), its archives from the folder it was found in first
        var opened = masterNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stems = masterNames.Select(m => Path.GetFileNameWithoutExtension(m).ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var made = AssetIndex.Build(run.Officials.Concat(masterNames).Append(Name).Distinct(StringComparer.OrdinalIgnoreCase), run.SearchDirs, run.Inis, run.Settings.Language,
            names: false, own: (Name, Own), foundIn: p => opened.Contains(p) && game!.Locate(p) is { } at ? DataFolder.AssetDirOf(at) : null);
        foreach (var (a, why) in made.Unreadable) Unread(a, why);
        int gameArchives = 0;
        foreach (var a in made.ArchivesInLoadOrder())
        {
            var own = IsOwnArchive(a.Path);
            // an official archive beside the plugin is the game's, unless the plugin itself is the official one
            var isGame = AssetUse.IsGameArchive(a.Path, run.Data, run.Dirs) || !own && AssetUse.IsGameArchive(a.Path, Own, []);
            if (a.Type != "DX10")
                try { run.Names(a.Path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Unread(Path.GetFileName(a.Path), e.Message); continue; }
            if (isGame) gameArchives++;
            // an archive named after this plugin is the mod itself, also when it is an installed copy elsewhere
            if (IsAsker && own && a.Type != "DX10" && !Path.GetDirectoryName(Path.GetFullPath(a.Path))!.Equals(Own, StringComparison.OrdinalIgnoreCase))
                R.Notes.Add($"{a.Path} is loaded for this plugin too (an installed copy?), so a file the plugin names may be shown as found there");
            if (a.Type == "DX10") continue;
            // an add-on's archive that is named after this plugin first ("MyMod - Addon"): the plugin replaces nothing of it.
            // The asker's archives hold the files that are asked about: a copy of one doesn't make it used
            var owner = run.Owners.Of(a.Path);
            var addOn = owner != null && owner.StartsWith(Stem + " - ", StringComparison.Ordinal) && !stems.Contains(owner);
            archives.Add((a.Path, isGame, isGame || !own && !addOn && (asker == null || owner != asker.Stem)));
        }
        if (gameArchives == 0)
        {
            R.NotChecked.Add($"none of the game's archives were found in {run.Data}, so a file that replaces a game file can't be told apart (give the game's Data folder with --data)");
            gaps.Others = "the game's archives weren't found, and one of them may hold the file that this one replaces";
        }
        return made;
        void Unread(string archive, string why)
        {
            R.NotChecked.Add($"archive {archive} couldn't be read ({why})");
            gaps.Others ??= $"archive {archive} couldn't be read, and it may hold the file that this one replaces";
        }
    }

    bool IsOwnArchive(string path) => run.Owners.Of(path) == Stem;

    /// <summary>The loaded archive that a file comes from: the last one that has it.</summary>
    public (string Path, bool Game)? InArchive(string rel)
    {
        _ = Index;
        for (int i = archives.Count - 1; i >= 0; i--)
            if (run.Names(archives[i].Path).Contains(rel)) return (archives[i].Path, archives[i].Game);
        return null;
    }

    /// <summary>Whether a loaded archive of the game or of another mod has this file.</summary>
    bool InAnotherArchive(string rel)
    {
        _ = Index;
        return (unowned ? asker!.archives : archives).Any(a => a.Replaceable && run.Names(a.Path).Contains(rel));
    }

    // ---- its own files ----

    List<ModFile> list = new();
    ILookup<string, ModFile> files = Array.Empty<ModFile>().ToLookup(f => f.Rel);
    List<string> mine = [];

    /// <summary>The plugin's own files: those of its archives, and the loose ones that are known to be its own.</summary>
    public IReadOnlyList<ModFile> Files { get { OwnFiles(); return list; } }
    /// <summary>The folders that are this plugin's alone.</summary>
    public IReadOnlyList<string> Mine { get { OwnFiles(); return mine; } }
    public bool Owns(string rel) { OwnFiles(); return files[rel].Any(f => !f.Doubt); }

    void OwnFiles() => Once(ref filesRead, "own file names", () =>
    {
        list = AssetUse.ModFiles(R, modFolders, Path.Combine(Own, Name), run.Data, gaps, OfWho, IsOwnArchive, out mine);
        files = list.ToLookup(f => f.Rel, StringComparer.Ordinal);
    });

    List<string>? elsewhere;
    /// <summary>The folders searched for loose files that aren't this plugin's or the asker's alone.</summary>
    public IReadOnlyList<string> Elsewhere => elsewhere ??= Index.LooseDirs.Select(d => Path.TrimEndingDirectorySeparator(Path.GetFullPath(d))).Distinct(StringComparer.OrdinalIgnoreCase)
        .Where(d => !Mine.Contains(d, StringComparer.OrdinalIgnoreCase) && asker?.Mine.Contains(d, StringComparer.OrdinalIgnoreCase) != true).ToList();

    /// <summary>Whether a folder also holds this plugin, or the asker: an installed copy, or its own Data folder.</summary>
    public bool IsInstalledIn(string dir) => Index.LooseFile(dir, Name) != null || asker?.IsInstalledIn(dir) == true;

    /// <summary>Whether a file of the plugin's own replaces a loose file elsewhere, or why that isn't known. Beside an installed copy of the
    /// plugin, a file with the same bytes is the plugin's own too, put there by a mod manager (a link reads the same), so it says
    /// nothing. Asked only for a file that no plugin names.</summary>
    public (bool Replaces, string Why)? LooseElsewhere(string rel)
    {
        if (unowned || !Owns(rel)) return null;
        string? unsure = null;
        foreach (var dir in Elsewhere)
        {
            if (Index.LooseFile(dir, rel) is not { } there) continue;
            if (!IsInstalledIn(dir)) return (true, "");
            try
            {
                if (!files[rel].Concat(asker?.files[rel] ?? []).Any(f => f.IsSameAs(there)))
                    unsure ??= $"{dir} holds a different loose file with this name, and it isn't known whether that is this mod's or another's";
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { unsure ??= $"{dir} holds a loose file with this name too, and the two couldn't be compared ({AssetUse.Why(e)})"; }
        }
        return unsure == null ? null : (false, unsure);
    }

    /// <summary>An archive that couldn't be read and may hold the file that this one of the plugin's own replaces.</summary>
    public string? ReplacesGap(string rel) { if (unowned || !Owns(rel)) return null; _ = Index; return gaps.Others; }

    /// <summary>Who holds the text of a folder that the file is in, so its name could be built while the game runs.</summary>
    public string? FolderNote(string rel) { Text(); return mentions.FolderNote(rel); }
    public IEnumerable<string> FolderText { get { Text(); return mentions.Folders.Keys; } }

    // ---- text in its meshes, materials, data files and scripts, and the geometry each mesh names ----

    readonly Dictionary<string, List<(string Mesh, string Where, bool Doubt)>> geometryOf = new(StringComparer.Ordinal);

    void Text() => Once(ref textRead, "meshes, scripts and data files", ReadText);

    void ReadText()
    {
        Records();
        OwnFiles();
        // every copy: a newer loose file may name other files than the archived one
        foreach (var f in list) if (AssetUse.HoldsNames(f.Rel)) Open(f);
        // the scripts the records attach, and the meshes, materials and particle files they name, when they aren't its own files
        foreach (var rel in scripts.Concat(Models.Keys.Where(k => k.EndsWith(".nif", StringComparison.Ordinal))).Concat(textFiles))
        {
            // a file of the asker's own was read there: a different loose copy can be an older one of the same mod
            if (Owns(rel) || asker?.Owns(rel) == true) continue;
            if (Index.LoosePath(rel) is { } loose) Open(new ModFile(rel, loose, () => AssetUse.Capped(loose)));
            else if (InArchive(rel) is { Game: false } a)
                Open(new ModFile(rel, Path.GetFileName(a.Path), () => AssetFiles.FromArchive(a.Path, rel) ?? throw new InvalidDataException("the archive lists it but it wasn't found")));
        }
    }

    void Open(ModFile f)
    {
        FileNames n;
        try { n = run.NamesIn(f); }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            R.NotChecked.Add($"{f.Rel}{OfWho} couldn't be read ({AssetUse.Why(e)}), so meshes and geometry files that nothing found names aren't judged");
            gaps.Files ??= $"{f.Rel}{OfWho} couldn't be read, and it may name it";
            return;
        }
        // a mesh's own name inside it doesn't count, so the text is noted under the file's name
        foreach (var t in n.Text) mentions.Add(t, f.Rel);
        foreach (var m in n.Geometry)
        {
            if (!geometryOf.TryGetValue(m, out var l)) geometryOf[m] = l = new();
            l.Add((f.Rel, f.Where, f.Doubt));
        }
        if (n.Problem == null) return;
        R.NotChecked.Add($"the geometry names in {f.Rel}{OfWho} couldn't be read ({n.Problem})");
        gaps.Geometry ??= $"the geometry names in {f.Rel}{OfWho} couldn't be read, and it may be one of them";
    }

    // ---- the voice files its lines name ----

    public List<ReleaseVoice.Line> VoiceLines { get { Lines(); return voiceLines; } }
    List<ReleaseVoice.Line> voiceLines = [];
    readonly HashSet<(string File, string Hex)> numbers = new();
    Dictionary<string, HashSet<string>> limits = new(StringComparer.Ordinal);   // the voice types a number's lines are limited to; absent: any

    void Lines() => Once(ref linesRead, "dialogue lines", ReadLines);

    void ReadLines()
    {
        Records();
        if (mod == null) return;
        try { voiceLines = ReleaseVoice.Lines(mod, game!, Name); }
        catch (Exception e) when (Fatal.Recoverable(e)) { R.NotChecked.Add($"the voice files {Who}'s lines name couldn't be listed ({AssetUse.Why(e)})"); }
        var openHex = new HashSet<string>(StringComparer.Ordinal);   // any voice type may use these
        try
        {
            var infos = mod.EnumerateMajorRecords<IDialogResponsesGetter>().ToList();
            var shared = infos.Where(i => !i.SharedDialog.IsNull).Select(i => i.SharedDialog.FormKey).ToHashSet();
            var playerTopics = AssetUse.PlayerTopics(mod);
            var playerInfos = mod.EnumerateMajorRecords<IDialogTopicGetter>().Where(t => playerTopics.Contains(t.FormKey))
                .SelectMany(t => t.Responses).Select(i => i.FormKey).ToHashSet();
            foreach (var i in infos)
                foreach (var resp in i.Responses)
                {
                    if (resp.WEMFile == 0) continue;
                    var hex = Hex(resp.WEMFile);
                    numbers.Add((i.FormKey.ModKey.FileName.String.ToLowerInvariant(), hex));
                    // an OR in the conditions, another line that shares this one, or a player line: no sure voice type
                    if (i.FormKey.ModKey != mod.ModKey || shared.Contains(i.FormKey) || playerInfos.Contains(i.FormKey) ||
                        i.Conditions.Any(c => c.Flags.HasFlag(Condition.Flag.OR)))
                        openHex.Add(hex);
                }
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            R.NotChecked.Add($"{Who}'s dialogue lines couldn't all be read ({AssetUse.Why(e)}), so voice files that nothing found names aren't judged");
            gaps.Lines = $"{Who}'s dialogue lines couldn't all be read, and one of them may have this file number";
        }
        limits = voiceLines.GroupBy(l => l.Hex, StringComparer.Ordinal)
            .Where(g => !openHex.Contains(g.Key) && g.All(l => l.VoiceTypes.Count > 0 && !l.UnknownSpeaker))
            .ToDictionary(g => g.Key, g => g.SelectMany(l => l.VoiceTypes.Concat(l.InnerListVoices)).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    static string Hex(uint wem) => (wem & 0xFFFFFF).ToString("x8");

    // ---- whether it uses a file ----

    /// <summary>Whether this plugin uses a voice, mesh or geometry file: the one answer for the plugin on the command line and for every
    /// other. mesh: whether any plugin of the run uses a mesh, for the geometry that the mesh names.</summary>
    public AssetAnswer Ask(string rel, Func<string, AssetVerdict> mesh)
    {
        var a = AssetUse.Kind(rel) switch { "voice" => AskVoice(rel), "mesh" => AskMesh(rel), _ => AskGeometry(rel, mesh) };
        return a.Rule == null ? a with { Gap = a.Gap ?? broken } : a;
    }

    static AssetAnswer Used(AssetRule rule) => new(rule);

    /// <summary>The names in the records alone, of a file or of its folder's plugin.</summary>
    public bool NamesInRecords(string rel) { Records(); return Models.ContainsKey(rel) || InBlocks.Contains(rel); }

    /// <summary>Whether a voice or face folder is one that this plugin's records can name a file in.</summary>
    bool Knows(string file) => IsAsker || file == Lower || masters.Contains(file, StringComparer.OrdinalIgnoreCase);

    AssetAnswer AskVoice(string rel)
    {
        if (Owns(rel) && InAnotherArchive(rel)) return Used(AssetRule.Replaces);
        // sound\voice\<plugin>\<voice type>\<number>.<ext>
        var parts = rel.Split('\\');
        if (parts.Length != 5) return new(null, "the game looks for voice files only as sound\\voice\\<plugin>\\<voice type>\\<number>");
        if (unowned) return new(null);
        var (file, vt, hex) = (parts[2], parts[3], Path.GetFileNameWithoutExtension(parts[4]));
        Lines();
        if (file == Lower)
        {
            if (!numbers.Contains((file, hex))) return new(null, "no line of the plugin has this file number") { Gap = gaps.Lines, OwnFolder = true };
            if (limits.TryGetValue(hex, out var vts) && !vts.Contains(vt))
                return new(null, $"the conditions of the line with this number name only {string.Join(", ", vts.Order(StringComparer.Ordinal))}") { OwnFolder = true };
            return Used(AssetRule.VoiceLine);
        }
        if (numbers.Contains((file, hex))) return Used(AssetRule.VoiceLine);
        var none = $"no line of {file} or of the plugin has this file number";
        if (file == asker?.Lower) return new(null, none) { Gap = gaps.Lines };   // the asker answers for its own lines
        if (FromMaster(masterNumbers, file, m => m.EnumerateMajorRecords<IDialogResponsesGetter>().Where(i => i.FormKey.ModKey == m.ModKey)
                .SelectMany(i => i.Responses).Select(x => Hex(x.WEMFile)).ToHashSet(StringComparer.Ordinal)) is { } theirs)
            return theirs.Contains(hex) ? Used(AssetRule.MastersVoiceLine) : new(null, none) { Gap = gaps.Lines };
        return new(null, none) { Unknown = NoMaster(file), Gap = Knows(file) ? gaps.Lines : null };
    }

    AssetAnswer AskMesh(string rel)
    {
        var owns = Owns(rel);
        if (owns && InAnotherArchive(rel)) return Used(AssetRule.Replaces);
        Records();
        if (Models.ContainsKey(rel)) return Used(AssetRule.Record);
        string? gap = null;
        if (mentions.Names(rel, rel) || TextNames(rel)) { if (!unowned) return Used(AssetRule.Text); gap = Holder(rel); }
        gap ??= gaps.Text ?? gaps.Records ?? gaps.Files;
        if (AssetUse.Hat(rel) is { } hat)
        {
            var its = AskMesh(hat);
            if (its.Rule != null) return Used(AssetRule.Facebones);
            var with = $"it goes with {hat}, which nothing found names";
            if (LooseElsewhere(hat) is { Replaces: true }) return Used(AssetRule.Facebones);
            if (Owns(hat)) return new(null, with) { Gap = its.Gap != null ? $"it goes with {hat}, which wasn't judged" : LooseElsewhere(hat) is { Replaces: false } ? $"it goes with {hat}, which wasn't judged" : gap };
            // a hat of the game's or a master's
            if (owns && (InAnotherArchive(hat) || Elsewhere.Any(d => Index.LooseFile(d, hat) != null))) return Used(AssetRule.Facebones);
            return new(null, with) { Gap = owns ? $"it goes with {hat}, which isn't in the mod, the game or a master" : gap };
        }
        // a race's animations are in the same actor folder: whether the game reads the skeleton there isn't known
        if (gaps.RaceFolders.FirstOrDefault(d => AssetUse.IsRaceSkeleton(rel, d)) is { } actor)
            return new(null) { Gap = $"a race of {Who} has its animations in {actor}, and the game may use the skeleton there with them" };
        if (AssetUse.IsLod(rel)) return Used(AssetRule.Lod);
        var parts = rel.Split('\\');
        if (!unowned && rel.StartsWith(AssetUse.Faces, StringComparison.Ordinal) && parts.Length == 7 &&
            uint.TryParse(Path.GetFileNameWithoutExtension(parts[6]), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var id))
        {
            var file = parts[5];
            if (!faces.TryGetValue(file, out var own)) faces[file] = own = npcsOf[file].SelectMany(Assets.FaceNifIds).ToHashSet();
            if (own.Contains(id)) return Used(AssetRule.Face);
            var none = $"neither {file} nor the plugin has an NPC with this FormID";
            if (file == Lower) return new(null, "the plugin has no NPC with this FormID, so no face uses it") { Gap = gaps.Text, OwnFolder = true };
            if (file == asker?.Lower) return new(null, none) { Gap = gaps.Text };
            if (FromMaster(masterFaces, file, m => m.EnumerateMajorRecords<INpcGetter>().Where(n => n.FormKey.ModKey == m.ModKey).SelectMany(n => Assets.FaceNifIds(n.FormKey.ID)).ToHashSet()) is { } theirs)
                return theirs.Contains(id) ? Used(AssetRule.MastersFace) : new(null, none) { Gap = gaps.Text };
            return new(null, none) { Unknown = NoMaster(file), Gap = Knows(file) ? gaps.Text : null };
        }
        return new(null, "no record, mesh, material, data file or script of the mod names it") { Gap = gap };
    }

    bool TextNames(string rel) { Text(); return mentions.Names(rel, rel); }

    /// <summary>For a loose file in a shared folder that names a file: that nobody knows whose it is.</summary>
    string Holder(string rel) => $"{mentions.Who(rel, rel)} in a folder that mods share names it, and it isn't known whose file that is";

    AssetAnswer AskGeometry(string rel, Func<string, AssetVerdict> mesh)
    {
        if (Owns(rel) && InAnotherArchive(rel)) return Used(AssetRule.Replaces);
        Text();
        string? gap = null;
        if (mentions.Names(rel, rel)) { if (!unowned) return Used(AssetRule.Text); gap = Holder(rel); }
        var by = geometryOf.GetValueOrDefault(rel) ?? [];
        // the asker's use of a mesh first, then another plugin's
        var uses = by.Where(m => !m.Doubt).Select(m => (m.Mesh, m.Where, Verdict: mesh(m.Mesh))).OrderBy(m => m.Verdict.By?.IsAsker == true ? 0 : 1).ToList();
        if (uses.FirstOrDefault(m => m.Verdict.Rule != null) is { Mesh: not null } use)
            return new(AssetRule.MeshGeometry) { Mesh = use.Mesh, By = use.Verdict.By };
        foreach (var m in uses)
            if (m.Verdict.Gap != null) gap ??= $"{m.Mesh}{OfWho} names it, and that mesh wasn't judged";
        if (unowned && by.Count > 0)
            gap ??= by[0].Doubt ? $"{by[0].Where} names it, and it isn't known whether that different copy of {by[0].Mesh} is an older one of this mod's or another mod's"
                : $"{by[0].Where} names it, and it isn't known whose that mesh is";
        return new(null, by.Count > 0 ? $"only {by[0].Mesh} names it, and nothing found names that mesh" : "no mesh of the mod names it, and no record, material, data file or script")
            { Gap = gap ?? gaps.Text ?? gaps.Records ?? gaps.Files ?? gaps.Geometry ?? LostMeshes() };
    }

    string? lost;
    bool lostKnown;
    /// <summary>For another plugin: a mesh that its records name and that is nowhere, so what it names isn't known. Not one that only
    /// overrides of the game's records name (some of those are missing in the game too).</summary>
    string? LostMeshes()
    {
        if (IsAsker || lostKnown) return lost;
        lostKnown = true;
        var gone = Models.Where(m => m.Key.EndsWith(".nif", StringComparison.Ordinal) && m.Value.Any(u => !AssetUse.IsOfficialsRecord(u)) &&
            !Owns(m.Key) && !asker!.Owns(m.Key) && Index.LoosePath(m.Key) == null && InArchive(m.Key) == null).Select(m => m.Key).FirstOrDefault();
        return lost = gone == null ? null : $"{Name} names meshes that weren't found ({gone}), and one of them may name it";
    }

    // ---- what a master's lines and NPCs need ----

    readonly Dictionary<string, HashSet<string>?> masterNumbers = new(StringComparer.Ordinal);
    readonly Dictionary<string, HashSet<uint>?> masterFaces = new(StringComparer.Ordinal);

    IStarfieldModGetter? Master(string file) => game?.LoadOrder.FirstOrDefault(m => m.ModKey.FileName.String.Equals(file, StringComparison.OrdinalIgnoreCase));

    T? FromMaster<T>(Dictionary<string, T?> cache, string file, Func<IStarfieldModGetter, T> make) where T : class
    {
        if (cache.TryGetValue(file, out var v)) return v;
        if (Master(file) is not { } m) return cache[file] = null;
        try { return cache[file] = make(m); }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            R.NotChecked.Add($"{file} couldn't be read ({AssetUse.Why(e)}), so the mod's files for its records weren't judged");
            return cache[file] = null;
        }
    }

    string NoMaster(string file) => Master(file) == null ? $"its folder is named for {file}, which isn't a master of the plugin" : $"{file} couldn't be read";

    public void Close()
    {
        mod?.Dispose();
        game?.Dispose();
    }
}
