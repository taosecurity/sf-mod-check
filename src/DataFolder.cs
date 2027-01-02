// 0.33.0: the one place that decides where plugins are read from. Every command keeps its Data folder (the default
// below, --data, or MO2's gamePath) for archives, loose files, INIs and text strings, and asks Plugins() for the folder
// its plugins come from: with SFMODCHECK_MIRROR set, the copy DataMirror keeps up to date (made the first time a run
// asks); without it, the Data folder itself. A plugin given by hand that sits in the Data folder is read from its
// copy (PluginPath). The plugin's-own-folder fallback (no Data folder found) is never mirrored: callers pass that
// folder straight on.
// A plugin read from the copy still needs its text from the Data folder: Mutagen looks for a localized plugin's
// Strings folder and archives next to the plugin, so every open of a copy goes through ReadParams / Open, which point
// them at the Data folder.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;

namespace SfModCheck;

public static class DataFolder
{
    /// <summary>Steam's usual Data folder: the Data folder when no --data (or MO2 gamePath) names one.</summary>
    public static string Default => Cli.SteamData;

    /// <summary>The mirror folder (SFMODCHECK_MIRROR, full path), or null when the mirror is off. Program.cs sets it.</summary>
    public static string? MirrorRoot { get; internal set; }

    /// <summary>--quiet was given: the sync prints no progress and no summary (warnings still show), and a Vortex export's
    /// findings aren't printed. Program.cs sets it.</summary>
    public static bool Quiet { get; internal set; }

    static readonly object gate = new();
    internal static StringComparer PathCase => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    // Data folder -> its copy's folder, and back, for the Data folders synced in this process
    static readonly Dictionary<string, string> copyOf = new(PathCase);
    static readonly Dictionary<string, string> realOf = new(PathCase);
    static readonly List<MirrorResult> results = new();
    // Data folder -> why its sync failed: later asks throw the same error instead of trying again
    static readonly Dictionary<string, MirrorException> failed = new(PathCase);

    /// <summary>The syncs this process made (one per Data folder), for the tests.</summary>
    internal static IReadOnlyList<MirrorResult> Results { get { lock (gate) return results.ToList(); } }

    /// <summary>Turns the mirror off and forgets the syncs (tests).</summary>
    internal static void Reset(string? mirrorRoot = null, bool quiet = false)
    {
        lock (gate)
        {
            MirrorRoot = mirrorRoot == null ? null : Path.GetFullPath(mirrorRoot);
            Quiet = quiet;
            copyOf.Clear();
            realOf.Clear();
            results.Clear();
            failed.Clear();
        }
    }

    /// <summary>The folder plugins are read from for the Data folder dataDir: its copy when the mirror is on (brought
    /// up to date the first time this process asks), else dataDir itself. A Data folder that doesn't exist is given
    /// back as it is, so the caller's own "doesn't exist" message stays.</summary>
    public static string Plugins(string dataDir)
    {
        if (MirrorRoot is not { } root || string.IsNullOrEmpty(dataDir)) return dataDir;
        string real;
        try { real = DataMirror.Normalize(dataDir); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return dataDir; }
        if (!Directory.Exists(real)) return dataDir;
        lock (gate)
        {
            if (copyOf.TryGetValue(real, out var known)) return known;
            if (realOf.ContainsKey(real)) return real;   // already a copy's folder
            if (failed.TryGetValue(real, out var why)) throw new MirrorException(why.Message, why);
            MirrorResult r;
            try { r = DataMirror.Sync(real, root, Quiet, DataMirror.Settings); }
            catch (MirrorException e)
            {
                failed[real] = e;
                Log.Write($"mirror: {e.Message}");
                throw;
            }
            copyOf[real] = r.Folder;
            realOf[r.Folder] = real;
            results.Add(r);
            KeptFilesCommand.NoteMirror(root);
            var err = DataMirror.Settings.Err ?? Console.Error;
            if (!Quiet) err.WriteLine(r.Summary);
            Log.Write(r.Summary);
            Log.Write($"plugins are read from the copy {r.Folder} (SFMODCHECK_MIRROR); archives, loose files, INIs and text strings from the Data folder {real}");
            return r.Folder;
        }
    }

    /// <summary>A plugin path given by hand: its copy's path when the plugin sits at the top of dataDir and the mirror
    /// is on, else the path as given. Syncs dataDir first if this process hasn't yet.</summary>
    public static string PluginPath(string path, string dataDir)
    {
        if (MirrorRoot == null || string.IsNullOrEmpty(path) || string.IsNullOrEmpty(dataDir)) return path;
        try
        {
            var full = Path.GetFullPath(path);
            if (Path.GetDirectoryName(full) is not { } dir || !PathCase.Equals(Path.TrimEndingDirectorySeparator(dir), DataMirror.Normalize(dataDir))) return path;
            var copies = Plugins(dataDir);
            if (PathCase.Equals(copies, DataMirror.Normalize(dataDir))) return path;
            var mapped = Path.Combine(copies, Path.GetFileName(full));
            Log.Write($"plugin {full} is read from its copy {mapped}");
            return mapped;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }

    /// <summary>As PluginPath, for commands that then read the file: when the plugin's copy couldn't be made (it was
    /// held open during the sync and had no older copy), throws a FileNotFoundException that names the real plugin and
    /// says why, in place of a bare "can't find" for a path in the mirror folder.</summary>
    public static string CopyPath(string path, string dataDir)
    {
        var mapped = PluginPath(path, dataDir);
        if (mapped == path || File.Exists(mapped)) return mapped;
        Log.Write($"{path} has no copy at {mapped}");
        throw new FileNotFoundException($"{Path.GetFileName(path)} couldn't be copied to the SFMODCHECK_MIRROR folder " +
            $"{Path.GetDirectoryName(mapped)} (see the warning above); try again once nothing else is changing the Data folder", path);
    }

    /// <summary>Whether a plugin's copy (a path CopyPath gave) is older than the plugin: this process's sync kept the
    /// older copy because the plugin couldn't be copied, or used the copies as they were while another run held the lock
    /// and this one differs from its plugin in size or time. lockHeld says it was the second. False for a path that
    /// isn't a copy.</summary>
    public static bool CopyIsOld(string copy, out bool lockHeld)
    {
        lockHeld = false;
        if (RealOf(copy) is not { } real) return false;
        var name = Path.GetFileName(copy);
        var sync = Results.First(r => PathCase.Equals(r.Folder, Path.GetDirectoryName(Path.GetFullPath(copy))));
        if (sync.KeptOld.Contains(name, PathCase)) return true;
        if (!sync.UsedAsIs) return false;
        lockHeld = true;
        var (live, mine) = (new FileInfo(Path.Combine(real, name)), new FileInfo(copy));
        return !live.Exists || !mine.Exists || live.Length != mine.Length || live.LastWriteTimeUtc != mine.LastWriteTimeUtc;
    }

    /// <summary>Refuses to write a plugin made from an out-of-date copy, which would lose the plugin's latest changes
    /// (edit since 0.36.1, clean since 0.37.0). The commands that only read go on with the sync's warning.</summary>
    /// <param name="readFrom">the path CopyPath gave</param>
    public static void RefuseOldCopy(string readFrom, string command)
    {
        if (!CopyIsOld(readFrom, out var lockHeld)) return;
        var name = SafeText.OneLine(Path.GetFileName(readFrom));
        throw new EditRefusedException($"The copy of {name} in the SFMODCHECK_MIRROR folder is out of date: " +
            (lockHeld ? "another sf-mod-check run is still updating the copies." : "the plugin couldn't be copied again (see the warning above)."),
            lockHeld ? $"Run {command} again when the mod manager has finished and the other sf-mod-check run has ended."
                : $"Close any program that has {name} open (such as the Creation Kit or the game). Run {command} again when the mod manager has finished.");
    }

    /// <summary>The Data folder a copy's folder was made from; null for any other folder.</summary>
    public static string? RealOfFolder(string? dir)
    {
        if (MirrorRoot == null || string.IsNullOrEmpty(dir)) return null;
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        lock (gate) return realOf.GetValueOrDefault(full);
    }

    /// <summary>The Data folder a plugin's copy was made from; null when the plugin isn't a copy.</summary>
    public static string? RealOf(string pluginPath)
    {
        if (MirrorRoot == null || string.IsNullOrEmpty(pluginPath)) return null;
        try { return RealOfFolder(Path.GetDirectoryName(Path.GetFullPath(pluginPath))); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>The folder to look in for archives, loose files and strings in place of dir: the Data folder for a
    /// copy's folder, else dir itself.</summary>
    public static string ForAssets(string dir) => RealOfFolder(dir) ?? dir;

    /// <summary>The folder a plugin's own archives ("&lt;name&gt; - *.ba2") and Strings folder are in: the Data folder for
    /// a copy, else the plugin's own folder.</summary>
    public static string AssetDirOf(string pluginPath) =>
        RealOf(pluginPath) ?? Path.GetDirectoryName(Path.GetFullPath(pluginPath))!;

    /// <summary>Read settings for a plugin: for a copy, its strings and archives are looked for in the Data folder it
    /// came from; any other plugin gets param unchanged (so a run without the mirror reads exactly as before).</summary>
    public static BinaryReadParameters ReadParams(string path, BinaryReadParameters? param = null)
    {
        param ??= new BinaryReadParameters();
        if (RealOf(path) is not { } real) return param;
        var strings = param.StringsParam ?? new StringsReadParameters();
        return param with { StringsParam = strings with { StringsFolderOverride = Path.Combine(real, "Strings"), BsaFolderOverride = real } };
    }

    /// <summary>Opens a plugin as a read-only overlay (StarfieldMod.CreateFromBinaryOverlay) with ReadParams.</summary>
    public static IStarfieldModDisposableGetter Open(string path, BinaryReadParameters? param = null) =>
        StarfieldMod.CreateFromBinaryOverlay(path, StarfieldRelease.Starfield, ReadParams(path, param));

    /// <summary>As Open, with the ModKey given (the requested spelling of the name).</summary>
    public static IStarfieldModDisposableGetter Open(ModPath path, BinaryReadParameters? param = null) =>
        StarfieldMod.CreateFromBinaryOverlay(path, StarfieldRelease.Starfield, ReadParams(path.Path, param));

    /// <summary>The masters a check reads (BuildKit's GameData), for a Data folder that may be a copy: with the mirror
    /// off, GameData itself; for a copy, masters are located by GameData but opened here, so their text comes from the
    /// Data folder (GameData would look next to the copy and every official name would read empty). shared: in a list of
    /// plugins, the game's own ones come from what the list shares and stay open (0.44.0).</summary>
    public static MasterSet MastersFor(string pluginDir, IEnumerable<string>? extraDirs = null, bool shared = false) => new(pluginDir, extraDirs, shared);

    /// <summary>A set with its own masters only, whose open copies come from pool (a MastersFor set over the same
    /// folders, or a set over one: then that set's pool is used); the pool must stay open while the set is used.</summary>
    public static MasterSet MastersFrom(MasterSet pool) => new(pool);
}

/// <summary>BuildKit's GameData with the masters' text read from the Data folder when they come from the mirror's
/// copy (DataFolder.MastersFor), and with a component Mutagen doesn't know left out of the read (0.38.0). Without the
/// mirror GameData opens every master, and only one with such a component is opened again here. A set made over a pool
/// (DataFolder.MastersFrom; clean's batch run) has its own load order and link cache, exactly its masters, but takes
/// each master's open copy from the pool, so a master is read once for every set (B5 follow-up part 4).</summary>
public sealed class MasterSet : IDisposable
{
    readonly GameData game;
    readonly bool mine;   // a copy's folder is involved: open masters here, with DataFolder.ReadParams
    readonly MasterSet? pool;   // the masters' open copies come from here (not disposed by this set)
    readonly List<IStarfieldModGetter> order = new();
    readonly Dictionary<string, IStarfieldModGetter> opened = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> opening = new(StringComparer.OrdinalIgnoreCase);
    readonly List<IDisposable> toClose = new();   // what this set opened itself; GameData closes its own
    readonly SharedReads? shared;   // the game's own plugins come from here, and stay open
    int taken;   // how many of the plugins that GameData opened are in the load order
    ILinkCache? linkCache;

    public MasterSet(string dataDir, IEnumerable<string>? extraDirs = null, bool shared = false)
    {
        this.shared = shared ? SharedReads.Now : null;
        var extras = extraDirs?.ToList();
        game = new GameData(dataDir, extras);
        mine = DataFolder.RealOfFolder(dataDir) != null || (extras?.Any(d => DataFolder.RealOfFolder(d) != null) ?? false);
    }

    /// <summary>A set over a pool: the same folders as the pool, its own masters only.</summary>
    internal MasterSet(MasterSet pool)
    {
        this.pool = pool = pool.pool ?? pool;
        game = pool.game;
        mine = pool.mine;
    }

    /// <summary>The underlying GameData (for BuildKit's PluginWriter, which writes and needs no text). For a set over a
    /// pool, the pool's (its load order is every master the pool opened).</summary>
    public GameData Game => game;
    public string DataDir => game.DataDir;
    public IReadOnlyList<string> ExtraDirs => game.ExtraDirs;
    public string? Locate(string fileName) => game.Locate(fileName);
    public IReadOnlyList<IStarfieldModGetter> LoadOrder => order;
    public ILinkCache LinkCache => linkCache ??= SharedReads.LinkCache(order);
    public BinaryReadParameters ReadParams() => new() { MasterFlagsLookup = new LoadOrder<IModMasterStyledGetter>(order) };

    /// <summary>Opens another plugin against the open masters (not added to the load order; the caller disposes it).</summary>
    public IStarfieldModDisposableGetter OpenPlugin(string path) => DataFolder.Open(path, ReadParams());

    public IStarfieldModGetter Open(string fileName)
    {
        if (TryOpen(fileName) is { } m) return m;
        if (!mine && pool == null) game.Open(fileName);   // throws, and names the master that is missing
        throw new FileNotFoundException($"{GameData.Printable(fileName)} is not in {string.Join(", ", ExtraDirs.Append(DataDir))} (or one of its masters isn't)");
    }

    /// <summary>As GameData.TryOpen: null when the plugin or one of its masters isn't there; InvalidDataException when
    /// one can't be read.</summary>
    public IStarfieldModGetter? TryOpen(string fileName)
    {
        if (opened.TryGetValue(fileName, out var m)) return m;
        if (shared?.HasMaster(fileName, game.Locate) == true)
        {
            foreach (var master in SharedReads.MastersOf(game.Locate(fileName)!)) TryOpen(master);   // in the order of any other run
            if (shared.Master(fileName) is { } one) { Add(fileName, one); return one; }
        }
        if (!mine && pool == null) return FromGame(fileName);
        var path = game.Locate(fileName);
        if (path == null) return null;
        if (!opening.Add(fileName)) throw new InvalidOperationException($"{GameData.Printable(fileName)} is its own master");
        IStarfieldModGetter mod;
        try
        {
            foreach (var master in GameData.HeaderMasters(path))
                if (TryOpen(master) == null) return null;
            if (pool != null)
            {
                // the pool's copy, opened once per batch; its masters' flags come from the same files as this set's
                if (pool.TryOpen(fileName) is not { } shared) return null;
                mod = shared;
            }
            else
            {
                var key = ModKey.FromFileName(fileName);
                try { mod = PastUnknown(path, key) ?? Closing(DataFolder.Open(new ModPath(key, path), ReadParams())); }
                catch (Exception e) when (e is not (IOException or OutOfMemoryException or OperationCanceledException))
                {
                    throw new InvalidDataException($"{GameData.Printable(path)} can't be read: {GameData.Printable(e.Message)}", e);
                }
            }
        }
        finally { opening.Remove(fileName); }
        Add(fileName, mod);
        return mod;
    }

    /// <summary>GameData opens the master and its masters, with its own rules on spelling, string tables and errors; the
    /// set takes over each one it opened.</summary>
    IStarfieldModGetter? FromGame(string fileName)
    {
        try { if (game.TryOpen(fileName) == null) return null; }
        finally
        {
            foreach (var m in game.LoadOrder.Skip(taken).ToList())
            {
                taken++;
                var name = m.ModKey.FileName.String;
                if (!opened.ContainsKey(name)) Add(name, game.Locate(name) is { } path ? PastUnknown(path, m.ModKey) ?? m : m);
            }
        }
        return opened[fileName];
    }

    /// <summary>A master with a component Mutagen doesn't know, read without it (0.38.0); null for any other. Bethesda's own
    /// files don't have one, and are too big to scan.</summary>
    IStarfieldModGetter? PastUnknown(string path, ModKey key) =>
        !Checker.IsOfficial(key.FileName.String) && ReadRepair.PastUnknown(path, key, ReadParams()) is { } mod ? Closing(mod) : null;

    IStarfieldModGetter Closing(IStarfieldModDisposableGetter mod) { toClose.Add(mod); return mod; }

    void Add(string fileName, IStarfieldModGetter mod)
    {
        order.Add(mod);
        opened[fileName] = mod;
        linkCache = null;
    }

    /// <summary>Closes the masters this set opened; a set over a pool leaves them, and the folders, to the pool.</summary>
    public void Dispose()
    {
        foreach (var m in toClose) m.Dispose();
        toClose.Clear();
        order.Clear();
        opened.Clear();
        linkCache = null;
        if (pool == null) game.Dispose();
    }
}
