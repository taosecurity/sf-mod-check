// What the plugins of a list share (0.44.0, PluginList.cs): what is read from Bethesda's own plugins and archives in the Data folder, each read
// once for the run. Nothing else is kept, so a long list needs no more memory than a short one: another mod's plugins and archives are read
// again for each plugin. Nothing of this is on in any other run. What a plugin's own run prints mustn't depend on it, so:
//   - only files in the one Data folder count; a mod folder's own copy of Starfield.esm is never taken for the game's
//   - a file is known by its path, size and time, and what is kept is never changed by who reads it
//   - after a run that stopped with an error (out of memory for one) everything is let go, because it may be half made (Fatal.ResultLine)
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

public sealed class SharedReads : IDisposable
{
    const int CachesKept = 2;   // link caches over several masters: a list mostly has mods of Starfield.esm alone and of one or two more

    [ThreadStatic] static SharedReads? now;

    /// <summary>What the list that is running shares; null in every other run.</summary>
    public static SharedReads? Now => now;

    string pluginDir = "", dataDir = "";
    readonly Dictionary<(string Path, long Size, DateTime Time, string What), object?> kept = [];
    readonly Dictionary<(string Path, long Size, DateTime Time), IStarfieldModDisposableGetter> opened = [];
    readonly List<(List<IStarfieldModGetter> Of, ILinkCache Cache)> caches = [];
    readonly Dictionary<IStarfieldModGetter, ILinkCache> single = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<object> mine = new(ReferenceEqualityComparer.Instance);
    readonly List<MasterSet> masters = [];   // see Master

    SharedReads() { }

    /// <summary>Starts sharing; dispose it when the list ends.</summary>
    public static SharedReads Start() => now = new();

    public void Dispose()
    {
        Clear();
        now = null;
    }

    /// <summary>How much is kept, for the log.</summary>
    public string Kept => $"{kept.Count} readings, {masters.Sum(m => m.LoadOrder.Count)} masters, {caches.Count} and {single.Count} link caches, {opened.Count} plugins of a load order";

    /// <summary>Lets everything go.</summary>
    public void Clear()
    {
        kept.Clear();
        caches.Clear();
        single.Clear();
        mine.Clear();
        foreach (var m in opened.Values) m.Dispose();
        opened.Clear();
        foreach (var m in masters) m.Dispose();
        masters.Clear();
    }

    /// <summary>The folder a run reads the game's plugins from, and the Data folder (the same one without SFMODCHECK_MIRROR). Another one than
    /// the last run's lets everything go.</summary>
    public void Use(string plugins, string data)
    {
        static string Full(string d) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(d));
        var (p, d) = (Full(plugins), Full(data));
        if (p == pluginDir && d == dataDir) return;
        Clear();
        (pluginDir, dataDir) = (p, d);
    }

    /// <summary>Whether a file is the game's own: one of Bethesda's plugins, or an archive named after one, in the Data folder.</summary>
    bool IsGames(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!DataFolder.PathCase.Equals(dir, dataDir) && !DataFolder.PathCase.Equals(dir, pluginDir)) return false;
        var name = Path.GetFileName(path);
        if (name.EndsWith(".ba2", StringComparison.OrdinalIgnoreCase)) name = name.Split(" - ")[0] + ".esm";
        return Checker.IsOfficial(name);
    }

    /// <summary>A file of the game by its path, size and time; null for any other file, and for one that isn't there.</summary>
    (string Path, long Size, DateTime Time)? Id(string? path) =>
        path != null && IsGames(path) && new FileInfo(path) is { Exists: true } f ? (f.FullName, f.Length, f.LastWriteTimeUtc) : null;

    /// <summary>What read makes of a file. In a list, of a file of the game it is made once, and nobody may change it; an error isn't kept.</summary>
    /// <param name="what">which reading it is: one file can be read in several ways</param>
    public static T Once<T>(string? path, string what, Func<T> read)
    {
        if (now is not { } s || s.Id(path) is not { } id) return read();
        var key = (id.Path, id.Size, id.Time, what);
        if (s.kept.TryGetValue(key, out var have)) return (T)have!;
        var made = read();
        s.kept[key] = made;
        return made;
    }

    /// <summary>Whether what Once makes of this file is kept.</summary>
    public static bool Keeps(string path) => now?.Id(path) != null;

    /// <summary>Whether Once has this reading already.</summary>
    public static bool Has(string? path, string what) =>
        now is { } s && s.Id(path) is { } id && s.kept.ContainsKey((id.Path, id.Size, id.Time, what));

    /// <summary>The masters in a plugin's header. In a list, the header of a plugin of the game is read once.</summary>
    public static IReadOnlyList<string> MastersOf(string path) => Once(path, "masters", () => BuildKit.GameData.HeaderMasters(path).ToList());

    /// <summary>Whether a master can come from here: it and its masters are the game's, and none of them needs itself. locate says where the caller's
    /// own folders have a plugin.</summary>
    public bool HasMaster(string fileName, Func<string, string?> locate)
    {
        // the plugins that fit, and false for the one at hand and those that led to it: met again, they are a loop, which the caller's own way reports
        var fits = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool Fits(string name)
        {
            if (fits.TryGetValue(name, out var known)) return known;
            fits[name] = false;
            return fits[name] = locate(name) is { } path && IsGames(path)
                && DataFolder.PathCase.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), pluginDir) && MastersOf(path).All(Fits);
        }
        try { return Fits(fileName); }
        catch (Exception e) when (Fatal.Recoverable(e)) { return false; }   // the caller meets it and says so
    }

    /// <summary>One of the game's plugins as masters are opened; null when it can't be. An open plugin has the spelling it was asked for, which
    /// findings print, and the headers of the game's own plugins don't spell the names alike: so there is one copy for each spelling.</summary>
    public IStarfieldModGetter? Master(string fileName)
    {
        try
        {
            var spelled = Mutagen.Bethesda.Plugins.ModKey.FromFileName(fileName).FileName.String;   // .ESM becomes .esm
            for (int i = 0; ; i++)
            {
                if (i == masters.Count) masters.Add(new MasterSet(pluginDir));
                if (masters[i].TryOpen(fileName) is not { } mod) return null;
                if (mod.ModKey.FileName.String != spelled) continue;   // that set has it in another spelling
                mine.Add(mod);
                return mod;
            }
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"shared reads: {fileName} is read by itself ({e.GetType().Name}: {e.Message})"); return null; }
    }

    /// <summary>One of the game's plugins as a load order opens it (skips); any other, or one whose masters aren't the game's, is opened by open.</summary>
    public static IStarfieldModDisposableGetter Plugin(string path, IEnumerable<IStarfieldModGetter> itsMasters, Func<IStarfieldModDisposableGetter> open)
    {
        if (now is not { } s || s.Id(path) is not { } id || !itsMasters.All(s.mine.Contains)) return open();
        if (s.opened.TryGetValue(id, out var have)) return have;
        var mod = open();
        s.mine.Add(mod);
        return s.opened[id] = mod;
    }

    /// <summary>Closes a plugin, unless the list keeps it.</summary>
    public static void Close(object mod)
    {
        if (now?.mine.Contains(mod) != true) (mod as IDisposable)?.Dispose();
    }

    /// <summary>A link cache over these plugins. In a list, one over the game's own plugins alone serves every plugin with the same masters.</summary>
    public static ILinkCache LinkCache(IReadOnlyList<IStarfieldModGetter> order)
    {
        if (now is not { } s || order.Count == 0 || !order.All(s.mine.Contains)) return order.ToImmutableLinkCache();
        var at = s.caches.FindIndex(c => c.Of.SequenceEqual(order, ReferenceEqualityComparer.Instance));
        var one = at >= 0 ? s.caches[at] : ([.. order], order.ToImmutableLinkCache());
        if (at >= 0) s.caches.RemoveAt(at);
        else if (s.caches.Count >= CachesKept) s.caches.RemoveAt(0);
        s.caches.Add(one);   // the latest one last
        return one.Cache;
    }

    /// <summary>The same over one plugin.</summary>
    public static ILinkCache LinkCache(IStarfieldModGetter mod)
    {
        if (now is not { } s || !s.mine.Contains(mod)) return mod.ToImmutableLinkCache();
        return s.single.TryGetValue(mod, out var have) ? have : s.single[mod] = mod.ToImmutableLinkCache();
    }
}

/// <summary>The type, number, deleted mark and dialogue topic of each record of a plugin, in the file's order.</summary>
public sealed class RecordNumbers
{
    readonly List<(uint Id, uint Topic, ushort Sig, bool Deleted)> all = [];
    readonly List<string> sigs = [];

    /// <summary>Hands each record of a plugin to take: its type, number, whether it is deleted, and the topic it is under.</summary>
    public static void Each(string path, Action<string, uint, bool, uint?> take)
    {
        if (!SharedReads.Keeps(path)) { Walk(path, take); return; }   // it would be listed for nothing
        var list = SharedReads.Once(path, "records", () => Of(path));
        foreach (var (id, topic, sig, deleted) in list.all) take(list.sigs[sig], id, deleted, topic == 0 ? null : topic);
    }

    static RecordNumbers Of(string path)
    {
        var list = new RecordNumbers();
        var at = new Dictionary<string, ushort>(StringComparer.Ordinal);
        Walk(path, (sig, id, deleted, topic) =>
        {
            if (!at.TryGetValue(sig, out var n)) { at[sig] = n = (ushort)list.sigs.Count; list.sigs.Add(sig); }
            list.all.Add((id, topic ?? 0, n, deleted));
        });
        list.all.TrimExcess();
        return list;
    }

    static void Walk(string path, Action<string, uint, bool, uint?> take)
    {
        using var f = new RawFile(path);
        RawWalker w = null!;
        w = new RawWalker(f, deep: false, (_, _, _) => { }) { OnRecord = rec => take(rec.Sig, rec.FormId, (rec.Flags & Flags.Deleted) != 0, w.CurrentTopic) };
        w.Walk();
    }
}
