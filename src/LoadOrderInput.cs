// The load order a read-only command looks at (0.16.0, used by find, conflict and patch): the options --plugins,
// --data, --extra-data, --mo2 and --profile, their defaults (Steam's Data folder, the game's own Plugins.txt) and the
// checks on them, in one place. With --mo2 the order comes from an MO2 profile (Mo2Profile.cs) and the plugins,
// archives and loose files are looked up in --extra-data, then MO2's Overwrite, then the enabled mods from the top of
// modlist.txt down, then Data. patch check and triage still read their own options.
// 0.26.0: --plugin and --extra-data also take a mod archive (.zip, .7z or .rar; ArchiveInput.cs), unpacked into one
// temp folder per run that Dispose deletes, so each command holds its LoadOrderInput in a using.
// 0.38.1: with --vortex-loadorder the order comes from a Vortex export, and with --vortex-modlist too each plugin comes
// from its mod's staging folder (VortexOrder.cs), for every command here but clean.
using SfModCheck.Conflict;

namespace SfModCheck;

public sealed class LoadOrderInput : IDisposable
{
    /// <summary>The Plugins.txt the order comes from (with --mo2: the profile's plugins.txt; with --vortex-loadorder: the export).</summary>
    public string? PluginsTxt { get; private set; }
    public string DataDir { get; private set; } = "";
    /// <summary>0.33.0: the folder Data's plugins are read from: the mirror's copy (SFMODCHECK_MIRROR), else DataDir.
    /// DataDir stays the real folder, for archives, loose files, INIs and text strings.</summary>
    public string PluginDir { get; private set; } = "";
    /// <summary>The --extra-data folder (after Resolve, for an archive: the folder its plugins were unpacked to).</summary>
    public string? ExtraDir { get; private set; }
    /// <summary>0.18.0: the --data and --extra-data the user gave, as text to add to a rerun command line (empty when neither was given).</summary>
    public string RerunOptions() => (vortexStaging != null ? $" --vortex-staging {QuotedPath(Path.GetFullPath(vortexStaging))}" : "") +
        (dataOption != null ? $" --data {QuotedPath(DataDir)}" : "") +
        (Candidate != null ? $" --candidate {QuotedPath(Path.GetFullPath(Candidate))}"
            : (extraArchive?.Archive ?? ExtraDir) is { } extra ? $" --extra-data {QuotedPath(Path.GetFullPath(extra))}" : "");
    /// <summary>0.39.0 (conflict --candidate): a mod archive or folder, read as --extra-data reads an archive: its files
    /// win over the Data folder's, and each of its plugins that isn't active is added at the end.</summary>
    public string? Candidate { get; set; }
    /// <summary>The candidate's plugins (file names, sorted), after Resolve; empty without --candidate.</summary>
    public IReadOnlyList<string> CandidatePlugins => Candidate != null ? extraArchive?.Plugins ?? [] : [];
    /// <summary>The candidate archive's or folder's file name, after Resolve; null without --candidate.</summary>
    public string? CandidateName => Candidate != null && extraArchive != null ? Path.GetFileName(extraArchive.Archive) : null;
    /// <summary>0.26.0: with --plugin &lt;archive&gt;, the archive's plugins (file names, sorted); empty otherwise.</summary>
    public IReadOnlyList<string> ArchivePlugins => pluginArchive?.Plugins ?? [];
    /// <summary>0.26.0: the archive --plugin named (its full path), or null.</summary>
    public string? PluginArchive => pluginArchive?.Archive;
    /// <summary>0.26.0 (overrides): an input given to a repeated --plugin that was left out, and why.</summary>
    public sealed record LeftOutInput(string Input, string Why);
    /// <summary>0.26.0 (overrides, more than one --plugin): the inputs left out (a name clash with a later input, a
    /// master not found, a header or archive that can't be read), in the order given.</summary>
    public List<LeftOutInput> LeftOut { get; } = new();
    /// <summary>0.26.0: every --plugin given, in order (more than one only with manyPlugins).</summary>
    readonly List<string> pluginInputs = new();
    readonly bool manyPlugins;
    /// <summary>With more than one --plugin: each kept input's plugin folder and its plugins (file names), in order.</summary>
    readonly List<(string Input, string Folder, List<string> Plugins)> manyInputs = new();
    /// <summary>With more than one --plugin: the file each plugin of the load order is read from, as ResolveMany found it
    /// (code review round 2: by folder alone, a plain plugin's folder could hand over an older copy of an archive's plugin).</summary>
    readonly Dictionary<string, string> manyPaths = new(StringComparer.OrdinalIgnoreCase);
    readonly ArchiveInput.Use archives;
    readonly string command;
    ArchiveInput.Unpacked? pluginArchive, extraArchive;
    string? tempDir;
    int tempCount;
    /// <summary>The plugins --extra-data &lt;archive&gt; adds at the end of the order (not active in it).</summary>
    readonly List<string> appended = new();
    readonly List<LoadOrderSetup> built = new();

    /// <summary>A folder in double quotes for a command line to paste: a trailing separator is dropped (a backslash
    /// before the closing quote would escape it), and a drive root's backslash is doubled ("D:\\").</summary>
    public static string QuotedPath(string dir)
    {
        var p = SafeText.OneLine(Path.TrimEndingDirectorySeparator(dir));
        // a Windows-style path pasted on Linux/macOS keeps its backslash after the trim above: drop it too (not a drive root such as D:\)
        while (p.Length > 1 && p.EndsWith('\\') && !(p.Length == 3 && p[1] == ':')) p = p[..^1];
        return p.EndsWith('\\') ? $"\"{p}\\\"" : $"\"{p}\"";
    }
    /// <summary>The MO2 profile, with --mo2 (after Resolve).</summary>
    public Mo2Profile? Mo2 { get; private set; }
    /// <summary>The Vortex export, with --vortex-loadorder (after Resolve).</summary>
    public VortexOrder? Vortex { get; private set; }
    /// <summary>The order isn't the lines of a Plugins.txt: it comes from an MO2 profile or a Vortex export.</summary>
    public bool FromManager => Mo2 != null || Vortex != null;
    /// <summary>The usage line of the Vortex options, for the commands that take them.</summary>
    public const string VortexUsage =
        "       (instead of --plugins or --mo2: --vortex-loadorder <export.json> [--vortex-modlist <export.json> [--vortex-staging <folder>]])\n";
    /// <summary>With --plugin (0.16.1, find only): the plugin's full path (after Resolve); the load order is then its
    /// masters (each master's own masters first) and the plugin, with no Plugins.txt.</summary>
    public string? Plugin { get; private set; }
    /// <summary>--masters-dir folders, in the order given (full paths after Resolve).</summary>
    public List<string> MastersDirs { get; } = new();
    string? dataOption, mo2Option, profileOption, vortexOption, vortexModlist, vortexStaging;
    PluginOrderOfOne? single;
    /// <summary>The options this command takes (Options below).</summary>
    readonly Param[] options;

    /// <param name="allowPlugin">take --plugin and --masters-dir (find, 0.16.1); other commands leave them to their own
    /// unknown-option message</param>
    /// <param name="archives">0.26.0: what an archive given to --plugin or --extra-data does (refused, plugins only, or
    /// every file)</param>
    /// <param name="command">the command's name, for the refusal of an archive</param>
    /// <param name="manyPlugins">0.26.0 (overrides): --plugin may be given more than once; each input is a plugin or an
    /// archive, a later input wins a plugin-name clash, and an input that can't be used is left out (LeftOut)</param>
    /// <param name="positionalPlugin">0.26.0 (summary, voice-lines): the plugin is the command's first argument, not a
    /// --plugin option, so the messages name "the plugin" or "the archive" instead (code review round 4)</param>
    public LoadOrderInput(bool allowPlugin = false, ArchiveInput.Use archives = ArchiveInput.Use.Refuse, string command = "this command",
                          bool manyPlugins = false, bool positionalPlugin = false)
    {
        options = Options(allowPlugin, archives, manyPlugins);
        this.archives = archives;
        this.command = command;
        this.manyPlugins = manyPlugins;
        this.positionalPlugin = positionalPlugin;
    }
    readonly bool positionalPlugin;
    /// <summary>0.27.0 (find --where): the command reads every plugin of a --plugin archive, so the archive note leaves
    /// out "the last in load order is the one --plugin names" (code review round 4).</summary>
    public bool WholeArchive { get; set; }
    /// <summary>How the messages name the plugin input: "--plugin", or with positionalPlugin "the plugin" (archive: "the archive").</summary>
    string PluginWord(bool archive = false) => positionalPlugin ? (archive ? "the archive" : "the plugin") : "--plugin";

    /// <summary>True when more than one --plugin was given (overrides only).</summary>
    bool Many => manyPlugins && pluginInputs.Count > 1;

    /// <summary>Closes the plugins Build opened and deletes the run's temp folder (0.26.0, archive input). A folder
    /// that can't be deleted is logged with its path.</summary>
    public void Dispose()
    {
        foreach (var lo in built)
            foreach (var p in lo.Plugins)
                try { (p.Mod as IDisposable)?.Dispose(); }
                catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"closing {p.FileName} failed: {e.Message}"); }
        built.Clear();
        if (tempDir == null || !Directory.Exists(tempDir)) return;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(tempDir, true);
                Log.Write($"archive input: temp folder {tempDir} removed");
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a file still mapped by a reader nobody closed: let the finalizers run once, then try again
                if (attempt == 0) { GC.Collect(); GC.WaitForPendingFinalizers(); continue; }
                Log.Write($"archive input: couldn't remove the temp folder {tempDir}: {e.Message}");
                break;
            }
        }
        tempDir = null;
    }

    /// <summary>A new, empty folder for one archive in the run's temp folder (made on first use).</summary>
    string NewArchiveDir()
    {
        tempDir ??= Directory.CreateTempSubdirectory("sf-mod-check-input-").FullName;
        if (tempCount == 0) Log.Write($"archive input: temp folder {tempDir}");
        return Path.Combine(tempDir, (++tempCount).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Unpacks an archive given to option (--plugin or --extra-data); null with the message printed when it
    /// can't be used.</summary>
    ArchiveInput.Unpacked? OpenArchive(string option, string path, out string cantWhy)
    {
        var full = Path.GetFullPath(path);
        var shown = SafeText.OneLine(Path.GetFileName(full));
        if (!File.Exists(full))
        {
            Stop(out cantWhy, $"the archive {SafeText.OneLine(full)} doesn't exist",
                $"can't read {option} {SafeText.OneLine(full)}: that file doesn't exist. Check the path (a path with spaces needs quotes).", $"{option} {full} doesn't exist");
            return null;
        }
        string dir;
        try { dir = NewArchiveDir(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Stop(out cantWhy, "the temp folder can't be made",
                $"can't unpack {option} {shown}: the temp folder can't be made ({SafeText.OneLine(e.Message)}). Check the TEMP folder has room and this account may write there.",
                $"temp folder for {full}: {e}");
            return null;
        }
        if (ArchiveInput.Open(full, dir, archives, out var why) is not { } u)
        {
            Stop(out cantWhy, $"{option} {shown} can't be read", $"can't read {option} {shown}: {why}.", $"{option} {full}: {why}");
            return null;
        }
        cantWhy = "";
        return u;
    }

    sealed record PluginOrderOfOne(LoadOrderSetup.PluginOrder Order, List<string> Dirs);

    /// <summary>The game's own load order file (the game writes it; Vortex and the in-game Creations menu update it).</summary>
    public static string GamePluginsTxt() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Starfield", "Plugins.txt");

    /// <summary>The load-order options as this command takes them, for its place in the command table (0.36.0).</summary>
    public static Param[] Options(bool allowPlugin = false, ArchiveInput.Use archives = ArchiveInput.Use.Refuse, bool manyPlugins = false)
    {
        var archive = archives != ArchiveInput.Use.Refuse;
        var options = new List<Param>
        {
            CommonOptions.Plugins, CommonOptions.Mo2, CommonOptions.Profile,
            CommonOptions.VortexLoadOrder, CommonOptions.VortexModlist, CommonOptions.VortexStaging, CommonOptions.Data,
            archive ? CommonOptions.ExtraData with { Help = "A folder or a mod archive with more plugins, archives and files, which win over the Data folder's.",
                Accepts = [Accepts.Folder, Accepts.Archive], What = "a folder or a mod archive (.zip, .7z or .rar)" } : CommonOptions.ExtraData,
        };
        if (allowPlugin)
        {
            var plugin = archive ? CommonOptions.Plugin with { Help = "Read only this plugin, or the plugins of this mod archive, and their masters, with no Plugins.txt.",
                Accepts = [Accepts.Plugin, Accepts.Archive], What = "a plugin file (.esm, .esp or .esl) or a mod archive (.zip, .7z or .rar)" } : CommonOptions.Plugin;
            options.Add(plugin with { Repeatable = manyPlugins });
            options.Add(CommonOptions.MastersDir with { What = "a folder that holds the plugin's masters", Needs = ["--plugin"] });
        }
        return options.ToArray();
    }

    /// <summary>Lets the reader of a command on the option table take these options (the command's Spec has the same
    /// Options). A command that takes only some of them names those in <paramref name="only"/>.</summary>
    public void Register(OptionReader reader, params string[] only)
    {
        foreach (var o in options)
            if (only.Length == 0 || only.Contains(o.Name)) reader.Value(o.Name, v => Take(o.Name, v));
    }

    /// <summary>For a command that hands over load-order options it has already read (summary, clean). Takes a[i] if it
    /// is one: true when taken (i is moved past its value), false when its value is missing or refused (the error is printed), null when
    /// a[i] isn't a load-order option.</summary>
    public bool? TryOption(string[] a, ref int i, string usage)
    {
        var name = a[i];
        if (Array.Find(options, o => o.Name == name) is not { } option) return null;
        var problem = OptionReader.TakeValue(a, ref i) is { } v ? Take(option.Name, v) : OptionReader.Missing(a, i, option);
        problem?.Print(usage);
        return problem == null;
    }

    /// <summary>Keeps the value of one of Options, or says why it can't be used.</summary>
    ArgProblem? Take(string option, string value)
    {
        if (option == CommonOptions.Plugins.Name) PluginsTxt = value;
        else if (option == CommonOptions.Data.Name) dataOption = value;
        else if (option == CommonOptions.ExtraData.Name) ExtraDir = value;
        else if (option == CommonOptions.Mo2.Name) mo2Option = value;
        else if (option == CommonOptions.Profile.Name) profileOption = value;
        else if (option == CommonOptions.VortexLoadOrder.Name) vortexOption = value;
        else if (option == CommonOptions.VortexModlist.Name) vortexModlist = value;
        else if (option == CommonOptions.VortexStaging.Name) vortexStaging = value;
        else if (option == CommonOptions.MastersDir.Name) MastersDirs.Add(value);
        else if (option == CommonOptions.Plugin.Name)
        {
            if (!manyPlugins && pluginInputs.Count > 0)
                return new($"--plugin was given twice ({SafeText.OneLine(pluginInputs[0])} and {SafeText.OneLine(value)}), and {command} takes one --plugin ({(archives == ArchiveInput.Use.Refuse ? "one plugin" : "one plugin or one mod archive")}): run it once for each.");
            Plugin = value;
            pluginInputs.Add(value);
        }
        else throw new InvalidOperationException($"{option} is a load-order option, but nothing keeps its value");
        return null;
    }

    static bool Stop(out string cantWhy, string why, string message, string log)
    {
        cantWhy = why;
        Console.Error.WriteLine(message);
        Log.Write($"stopped: {log}");
        return false;
    }

    /// <summary>Fills in the defaults and checks that the folders and files are there. False (with the message
    /// printed to stderr and logged, and the RESULT line's reason in cantWhy) when the command can't run.</summary>
    public bool Resolve(out string cantWhy)
    {
        cantWhy = "";
        // Option mixes that would quietly ignore one of the options.
        if (Plugin != null && (PluginsTxt != null || mo2Option != null || profileOption != null))
            return Stop(out cantWhy, "--plugin with --plugins or --mo2: give one load order",
                "--plugin and --plugins (or --mo2) both give a load order: give one of them. --plugin reads the plugin and its masters only, " +
                "with no Plugins.txt; --plugins or --mo2 read your whole load order.", "--plugin with --plugins, --mo2 or --profile");
        if (vortexOption != null && (Plugin != null || PluginsTxt != null || mo2Option != null || profileOption != null))
        {
            var other = Plugin != null ? "--plugin" : PluginsTxt != null ? "--plugins" : mo2Option != null ? "--mo2" : "--profile";
            return Stop(out cantWhy, $"--vortex-loadorder with {other}: give one load order",
                $"--vortex-loadorder reads a Vortex export as the load order, so it doesn't go with {other}: give one of them.", $"--vortex-loadorder with {other}");
        }
        if (vortexOption == null && (vortexModlist ?? vortexStaging) != null)
        {
            var alone = vortexModlist != null ? "--vortex-modlist" : "--vortex-staging";
            return Stop(out cantWhy, $"{alone} without --vortex-loadorder",
                $"{alone} belongs to a Vortex load order, so it needs --vortex-loadorder \"<the load order export>\" too.", $"{alone} without --vortex-loadorder");
        }
        if (vortexStaging != null && vortexModlist == null)
            return Stop(out cantWhy, "--vortex-staging without --vortex-modlist",
                "--vortex-staging needs --vortex-modlist \"<the modlist export>\" too, the mod list of the same export: without it sf-mod-check can't know which of the staged mods are enabled.",
                "--vortex-staging without --vortex-modlist");
        if (Plugin != null && ExtraDir != null)
            return Stop(out cantWhy, "--plugin with --extra-data: use --masters-dir",
                "--extra-data adds a folder to a whole load order, so it doesn't go with --plugin. To say where the plugin's masters are, " +
                "use --masters-dir \"<folder>\" (it can be given more than once).", "--plugin with --extra-data");
        if (MastersDirs.Count > 0 && Plugin == null)
            return Stop(out cantWhy, "--masters-dir without --plugin",
                "--masters-dir says where a --plugin's masters are, so it needs --plugin \"<plugin file>\" too. For a whole load order, " +
                "give --plugins \"<Plugins.txt>\" and the folder that holds the extra plugins with --extra-data.", "--masters-dir without --plugin");
        if (mo2Option != null && PluginsTxt != null)
            return Stop(out cantWhy, "--mo2 with --plugins: give one load order",
                "--mo2 and --plugins both give a load order: give one of them (--mo2 reads the MO2 profile's own plugins.txt).", "--mo2 with --plugins");
        if (profileOption != null && mo2Option == null)
            return Stop(out cantWhy, "--profile without --mo2",
                "--profile names an MO2 profile, so it needs --mo2 \"<the MO2 instance folder>\" too (the folder with ModOrganizer.ini).", "--profile without --mo2");
        if (mo2Option != null)
        {
            string error;
            try { Mo2 = Mo2Profile.Read(mo2Option, profileOption, out error); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Mo2 = null;
                error = $"a file in it can't be read ({e.GetType().Name}: {SafeText.OneLine(e.Message)}). Close MO2 if it is writing the profile, and check you may read the folder.";
            }
            if (Mo2 is null)
                return Stop(out cantWhy, "the MO2 profile can't be used", $"can't use the MO2 profile: {error}", $"MO2: {error}");
        }
        if (Candidate != null && ExtraDir != null)
            return Stop(out cantWhy, "--candidate with --extra-data: give one",
                "--candidate and --extra-data both add files to the load order: give one of them. --candidate reports only what involves that mod.",
                "--candidate with --extra-data");
        // 0.26.0: a mod archive
        foreach (var (option, value) in new[] { ("--plugin", Plugin), ("--extra-data", ExtraDir) })
            if (value != null && archives == ArchiveInput.Use.Refuse && ArchiveInput.IsArchive(value))
                return Stop(out cantWhy, $"{command} needs the mod installed or unpacked",
                    $"{command} needs the mod installed or unpacked: give the {(option == "--plugin" ? "unpacked plugin file" : "folder")}, not the archive " +
                    (option == "--plugin" && positionalPlugin ? $"{SafeText.OneLine(Path.GetFileName(value))}." : $"({option} {SafeText.OneLine(Path.GetFileName(value))})."),
                    $"{option} {value}: an archive, which {command} doesn't take");
        if (Many)
        {
            if (!OpenMany(out cantWhy)) return false;
        }
        else if (Plugin != null && ArchiveInput.IsArchive(Plugin))
        {
            if (OpenArchive(PluginWord(archive: true), Plugin, out cantWhy) is not { } u) return false;
            pluginArchive = u;
            Plugin = Path.Combine(u.Folder, u.Plugins[^1]);   // ResolvePlugin picks the archive's last plugin in load order
        }

        var gameData = Mo2?.GamePath is { } gp ? Path.Combine(gp, "Data") : null;
        string data, dataWhy;
        var ownFolder = false;
        if (dataOption != null) { data = dataOption; dataWhy = "from --data"; }
        else if (gameData != null && Directory.Exists(gameData)) { data = gameData; dataWhy = "MO2's gamePath (no --data given)"; }
        else
        {
            data = DataFolder.Default;
            dataWhy = gameData != null ? $"Steam's usual folder (no --data given; MO2's gamePath has no {gameData})" : "Steam's usual folder (no --data given)";
            // --plugin with every master in the plugin's folder or a --masters-dir needs no game folder.
            if (Plugin != null && !Directory.Exists(data) && Path.GetDirectoryName(Path.GetFullPath(Plugin)) is { } own && Directory.Exists(own))
            {
                data = own;
                ownFolder = true;
                dataWhy = $"the plugin's own folder (no --data given and no {Cli.SteamData})";
            }
        }
        if (!Directory.Exists(data))
            return Stop(out cantWhy, $"the Data folder {Path.GetFullPath(data)} doesn't exist",
                $"can't find the game's Data folder: {Path.GetFullPath(data)} doesn't exist ({dataWhy}). Run again with " +
                "--data \"<the game's Data folder>\" (Game Pass: ...\\Starfield\\Content\\Data; a path with spaces needs quotes).",
                $"no Data folder at {Path.GetFullPath(data)} ({dataWhy})");
        DataDir = Path.GetFullPath(data);
        Log.Write($"Data folder: {DataDir}: {dataWhy}; Starfield.esm {(TriageCommand.HasStarfield(DataDir) ? "found there" : "NOT there")}");
        if (!TriageCommand.HasStarfield(DataDir) && Plugin == null)
            Console.Error.WriteLine($"note: no Starfield.esm in {DataDir}. If that isn't your game's Data folder, run again with --data \"<the game's Data folder>\".");
        // 0.33.0: the mirror's copy is brought up to date here (the plugin's own folder is never mirrored)
        PluginDir = ownFolder ? DataDir : DataFolder.Plugins(DataDir);

        if (Many) return ResolveMany(out cantWhy);
        if (Plugin != null) return ResolvePlugin(out cantWhy);
        if (Mo2 != null)
        {
            PluginsTxt = Mo2.PluginsTxt;
            Log.Write($"load order: {Mo2.Order.Source}");
        }
        else if (vortexOption != null) PluginsTxt = Path.GetFullPath(vortexOption);   // read below: --extra-data's files come first
        else
        {
            // Without --plugins or the game's own Plugins.txt it stops: guessing an order gives wrong answers.
            string pluginsWhy;
            if (PluginsTxt != null) pluginsWhy = "from --plugins";
            else if (File.Exists(GamePluginsTxt())) { PluginsTxt = GamePluginsTxt(); pluginsWhy = "the game's own Plugins.txt (no --plugins given)"; }
            else
                return Stop(out cantWhy, "no load order: give --plugins",
                    $"can't find your load order: no --plugins given and no game Plugins.txt at {GamePluginsTxt()}. Run again with " +
                    "--plugins \"<the Plugins.txt your mod manager uses>\" (with MO2, give --mo2 \"<the MO2 instance folder>\" instead).",
                    $"no --plugins and no {GamePluginsTxt()}");
            if (!File.Exists(PluginsTxt))
                return Stop(out cantWhy, $"the Plugins.txt {Path.GetFullPath(PluginsTxt)} doesn't exist",
                    $"can't read the load order: {Path.GetFullPath(PluginsTxt)} doesn't exist. Give --plugins the Plugins.txt your mod " +
                    "manager uses (the game's is %LOCALAPPDATA%\\Starfield\\Plugins.txt; with MO2, give --mo2 \"<the MO2 instance folder>\" instead).",
                    $"no Plugins.txt at {Path.GetFullPath(PluginsTxt)}");
            PluginsTxt = Path.GetFullPath(PluginsTxt);
            // read as a Plugins.txt it has no active line, so the run would find nothing wrong with no mods
            if (VortexOrder.IsExport(PluginsTxt))
                return Stop(out cantWhy, "--plugins names a Vortex export",
                    $"{SafeText.OneLine(PluginsTxt)} is a Vortex export, not a Plugins.txt. Commands that read a Vortex load order take it with --vortex-loadorder " +
                    "(a modlist export goes with --vortex-modlist).", $"--plugins {PluginsTxt} is a Vortex export");
            Log.Write($"load order: {PluginsTxt}: {pluginsWhy}");
        }
        if (Candidate != null) return OpenCandidate(out cantWhy);
        if (ExtraDir != null && ArchiveInput.IsArchive(ExtraDir))
        {
            return OpenArchive("--extra-data", ExtraDir, out cantWhy) is { } u && AddUnpacked(u, out cantWhy);
        }
        if (ExtraDir != null)
        {
            if (!Directory.Exists(ExtraDir))
                return Stop(out cantWhy, $"the --extra-data folder {Path.GetFullPath(ExtraDir)} doesn't exist",
                    $"can't use --extra-data {Path.GetFullPath(ExtraDir)}: that folder doesn't exist. Check the path (a path with spaces needs quotes).",
                    $"--extra-data {Path.GetFullPath(ExtraDir)} doesn't exist");
            ExtraDir = Path.GetFullPath(ExtraDir);
            Log.Write($"extra plugin folder (its files win over Data's{(Mo2 != null ? " and MO2's" : "")}): {ExtraDir}");
        }
        return ReadVortex(out cantWhy);
    }

    /// <summary>--candidate: unpacks the archive, or finds the plugins of the folder, and adds them as --extra-data
    /// &lt;archive&gt; does.</summary>
    bool OpenCandidate(out string cantWhy)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Candidate!));
        var shown = SafeText.OneLine(Path.GetFileName(full));
        ArchiveInput.Unpacked? u;
        if (ArchiveInput.IsArchive(full))
        {
            if ((u = OpenArchive("--candidate", full, out cantWhy)) == null) return false;
        }
        else if (!Directory.Exists(full))
            return Stop(out cantWhy, "--candidate needs a mod archive or folder",
                $"can't use --candidate {SafeText.OneLine(full)}: give a mod archive (.zip, .7z or .rar) or the folder that holds the mod's plugin, and check the path (a path with spaces needs quotes).",
                $"--candidate {full}: not an archive or folder");
        else
        {
            string why;
            try { u = ArchiveInput.PluginFolder(full, full, shown, out why); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { (u, why) = (null, SafeText.OneLine(e.Message).TrimEnd('.', ' ')); }
            if (u == null)
                return Stop(out cantWhy, $"--candidate {shown} can't be read", $"can't read --candidate {shown}: {why}.", $"--candidate {full}: {why}");
        }
        Log.Write($"candidate {full}: {string.Join(", ", u.Plugins.Select(SafeText.OneLine))}");
        return AddUnpacked(u, out cantWhy);
    }

    /// <summary>Adds an unpacked --extra-data archive, or the --candidate, to the load order.</summary>
    bool AddUnpacked(ArchiveInput.Unpacked u, out string cantWhy)
    {
        extraArchive = u;
        ExtraDir = u.Folder;
        Log.Write($"extra plugin folder (its files win over Data's{(Mo2 != null ? " and MO2's" : "")}): {ExtraDir}, from {Path.GetFullPath(u.Archive)}");
        return ReadVortex(out cantWhy) && AppendInactive(u, out cantWhy);
    }

    /// <summary>--vortex-loadorder: reads the export, once the Data folder and --extra-data are known, and prints what it
    /// found. True when the option wasn't given.</summary>
    bool ReadVortex(out string cantWhy)
    {
        cantWhy = "";
        if (vortexOption == null) return true;
        string error;
        try { Vortex = VortexOrder.Read(new(vortexOption, DataDir, vortexStaging, vortexModlist, ExtraDir: ExtraDir), out error); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = $"a file or folder can't be read ({e.GetType().Name}: {SafeText.OneLine(e.Message)}). Check that this account may read the export, the staging folder and Data.";
        }
        if (Vortex is null)
            return Stop(out cantWhy, "the Vortex load order can't be used", $"can't use the Vortex load order: {error}", $"Vortex: {error}");
        if (!DataFolder.Quiet) Console.Error.Write(VortexOrder.Text(Vortex));
        foreach (var line in VortexOrder.Text(Vortex, int.MaxValue).TrimEnd('\n').Split('\n')) Log.Write($"Vortex: {line}");
        return true;
    }

    /// <summary>The refusal for an --out (a file or a folder) inside Vortex's staging folder, where it would become part of
    /// a mod, or null (after Resolve). Links are followed.</summary>
    public (string Message, string Why)? OutInStaging(string? path)
    {
        if (path == null || Vortex?.StagingDir is not { } staging) return null;
        static string Real(string p) => Path.TrimEndingDirectorySeparator(DiffCommand.RealPath(p) ?? Path.GetFullPath(p));
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var (real, top) = (Real(path), Real(staging));
        if (!real.Equals(top, cmp) && !real.StartsWith(top + Path.DirectorySeparatorChar, cmp)) return null;
        return ($"--out {SafeText.OneLine(Path.GetFullPath(path))} is inside Vortex's staging folder ({SafeText.OneLine(staging)}), whose files belong to your mods. " +
                "Give --out another place.", "--out is inside Vortex's staging folder");
    }

    /// <summary>For the commands that name a record's winner (after Resolve): true, with the message printed, when an enabled
    /// plugin was left out because it isn't known which staged copy wins. Any record's winner could be in it.</summary>
    public bool PluginNotSettled(out string cantWhy)
    {
        cantWhy = "";
        var open = Vortex?.LeftOut.ToList() ?? [];
        if (open.Count == 0) return false;
        foreach (var p in open.Take(5)) Console.Error.WriteLine($"{SafeText.OneLine(p.Name)}: {SafeText.OneLine(p.Note!)}");
        Console.Error.WriteLine("A record's winner may be in it, so nothing is answered. Set a rule for the two mods in Vortex, deploy and export again, " +
                                "or give the folder of the copy you want with --extra-data.");
        cantWhy = $"it isn't known which copy of {SafeText.OneLine(open[0].Name)} wins{(open.Count > 1 ? $", nor of {open.Count - 1} more" : "")}";
        return true;
    }

    /// <summary>Why the copy of a file (its Data-relative name) that was read may not be the one the game uses, with a
    /// Vortex load order; else null.</summary>
    public string? CopyDoubt(string rel, string path)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (Vortex?.CopiesOf(rel) is { } two && two.All.Any(c => c.Path.Equals(path, cmp)))
            return path.Equals(two.Winner, cmp) ? null
                : $"not read: {two.In(rel)}: {(two.Winner == null ? two.Why : "the winners go in a circle")}";
        return path.StartsWith(Path.TrimEndingDirectorySeparator(DataDir) + Path.DirectorySeparatorChar, cmp) && Vortex?.MayGo(rel) is { } why ? $"not read: {why}" : null;
    }

    /// <summary>For conflict, patch and patch check, whose "OK" would say nothing about a load order whose mods aren't where
    /// the run looks: true, with the load-order problems and the advice on stderr, when none of the listed mods was read and at
    /// least one wasn't found. (Mods that were found but skipped, for a missing master or a damaged file, are the report's
    /// load-order problems.)</summary>
    /// <param name="listed">the active plugins of the load order that was read</param>
    /// <param name="patch">patch check: the patch itself, which isn't one of the mods it was made for</param>
    /// <param name="candidate">conflict --candidate: its plugins, which aren't the load order's mods</param>
    public static bool NoneRead(LoadOrderSetup lo, IEnumerable<string> listed, string advice, out string cantWhy, string? patch = null,
        IReadOnlyList<string>? candidate = null)
    {
        cantWhy = "";
        bool Mod(string n) => !LoadOrderSetup.IsOfficial(n) && !n.Equals(patch, StringComparison.OrdinalIgnoreCase) &&
            candidate?.Contains(n, StringComparer.OrdinalIgnoreCase) != true;
        var mods = listed.Where(Mod).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (lo.Plugins.Any(p => !p.Official && Mod(p.FileName)) ||
            mods.All(n => lo.NotLoaded.Any(p => p.Plugin.Equals(n, StringComparison.OrdinalIgnoreCase)))) return false;
        foreach (var l in lo.ProblemLines.Take(10)) Console.Error.WriteLine(l);
        Console.Error.WriteLine(advice);
        cantWhy = mods.Count == 1 ? "the load order's only mod wasn't read" : $"none of the load order's {mods.Count} mods was read";
        return true;
    }

    /// <summary>NoneRead's advice for the commands that take --vortex-loadorder and --mo2.</summary>
    public const string WhereToLook = "Check --data and --extra-data. Mods that Vortex hasn't deployed are read with --vortex-loadorder and --vortex-modlist, and a Mod Organizer 2 profile's with --mo2.";

    /// <summary>--extra-data &lt;archive&gt; (0.26.0): a plugin of the archive that isn't active in the load order is
    /// added at the end, as if installed last: alphabetically, each one after its own masters from the archive. A
    /// plugin already active keeps its place; an official one loads anyway.</summary>
    bool AppendInactive(ArchiveInput.Unpacked u, out string cantWhy)
    {
        cantWhy = "";
        List<string> active;
        try { active = (Mo2?.Order ?? Vortex?.Order ?? LoadOrderSetup.ReadPluginsTxt(PluginsTxt!)).Listed; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Stop(out cantWhy, "the load order can't be read",
                $"can't read the load order {PluginsTxt}: {SafeText.OneLine(e.Message)} Check that this account can read it.", $"reading {PluginsTxt}: {e}");
        }
        var activeSet = new HashSet<string>(active, StringComparer.OrdinalIgnoreCase);
        var inactive = new HashSet<string>(u.Plugins.Where(p => !activeSet.Contains(p) && !LoadOrderSetup.IsOfficial(p)), StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string name)
        {
            if (!inactive.Contains(name) || appended.Contains(name, StringComparer.OrdinalIgnoreCase) || !visiting.Add(name)) return;
            List<string> masters;
            // an unreadable header is added as it is: Build reports the plugin it can't open
            try { masters = LoadOrderSetup.ModHeaderMasters(Path.Combine(u.Folder, name)); }
            catch (Exception e) when (Fatal.Recoverable(e)) { masters = []; Log.Write($"archive input: header of {SafeText.OneLine(name)} unreadable ({e.GetType().Name})"); }
            foreach (var m in masters) Visit(m);
            appended.Add(name);
        }
        foreach (var p in u.Plugins) Visit(p);   // u.Plugins is sorted
        var where = Mo2 != null ? $"the MO2 profile {SafeText.OneLine(Mo2.Profile)}" : Vortex != null ? "the Vortex load order" : "Plugins.txt";
        foreach (var p in appended)
        {
            var note = $"note: {SafeText.OneLine(p)} from {SafeText.OneLine(Path.GetFileName(u.Archive))} isn't active in {where}, so it is read as the last plugin";
            Console.Error.WriteLine(note);
            Log.Write(note);
        }
        return true;
    }

    /// <summary>--plugin (0.16.1): checks the plugin and the --masters-dir folders, and makes the load order: the masters
    /// in MAST order (each master's own masters first), then the plugin. Each master is looked up in the plugin's own
    /// folder, then each --masters-dir in order, then Data (the order check and gap use).</summary>
    bool ResolvePlugin(out string cantWhy)
    {
        cantWhy = "";
        var full = Path.GetFullPath(Plugin!);
        if (Directory.Exists(full))
            return Stop(out cantWhy, $"{PluginWord()} {full} is a folder",
                $"can't read {PluginWord()} {full}: that is a folder. Give the plugin file itself (.esm, .esp or .esl), for example \"{Path.Combine(full, "MyMod.esm")}\".",
                $"--plugin {full} is a folder");
        if (!File.Exists(full))
            return Stop(out cantWhy, $"the plugin {full} doesn't exist",
                $"can't read {PluginWord()} {full}: that file doesn't exist. Check the path (a path with spaces needs quotes).", $"--plugin {full} doesn't exist");
        // 0.33.0: a plugin given in the Data folder is read from the mirror's copy
        if (MapToCopy(full, out cantWhy) is not { } mapped) return false;
        Plugin = full = mapped;
        if (!CheckMastersDirs(out cantWhy)) return false;
        var dirs = new List<string> { Path.GetDirectoryName(full)! };
        foreach (var d in MastersDirs.Append(PluginDir))
            if (!dirs.Contains(d, StringComparer.OrdinalIgnoreCase)) dirs.Add(d);
        string? Locate(string name) => dirs.Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
        // 0.26.0: an archive's plugins are all the input, in alphabetical order, so one that is another's master comes first
        var roots = pluginArchive?.Plugins.Select(p => Path.Combine(pluginArchive.Folder, p)).ToList() ?? [full];

        var order = new List<string>();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? missing = null, missingFor = null, unreadable = null, unreadableType = null;
        void Visit(string name, string path)
        {
            if (missing != null || unreadable != null || order.Contains(name, StringComparer.OrdinalIgnoreCase) || !visiting.Add(name)) return;
            List<string> masters;
            try { masters = LoadOrderSetup.ModHeaderMasters(path); }
            catch (Exception e) when (Fatal.Recoverable(e)) { unreadable = path; unreadableType = e.GetType().Name; return; }
            foreach (var m in masters)
            {
                // a master name is a file name; one with a folder part is never looked up outside the folders above
                if ((Mo2Profile.IsFolderName(m) ? Locate(m) : null) is not { } mp) { missing ??= m; missingFor ??= name; return; }
                Visit(m, mp);
            }
            order.Add(Path.GetFileName(path));
        }
        // code review round 3: of an archive with several plugins, one whose master isn't found or whose header can't be
        // read (an optional patch for a mod not installed) is left out with a note; the run stops only if none is left
        var leftOut = new List<string>();
        string? firstMissing = null, firstMissingFor = null, firstUnreadable = null, firstUnreadableType = null;
        foreach (var r in roots)
        {
            var before = order.Count;
            var seen = new HashSet<string>(visiting, StringComparer.OrdinalIgnoreCase);
            Visit(Path.GetFileName(r), r);
            if (roots.Count == 1 || (missing == null && unreadable == null)) continue;
            var name = Path.GetFileName(r);
            var why = unreadable != null ? $"the plugin header of {Path.GetFileName(unreadable)} can't be read" : $"{missingFor}'s master {missing} wasn't found";
            var fromArchive = SafeText.OneLine(Path.GetFileName(pluginArchive!.Archive));
            var note = $"note: {SafeText.OneLine(name)} from {fromArchive} left out: {SafeText.OneLine(why)}";
            Console.Error.WriteLine(note);
            Log.Write(note);
            // code review round 4: also on stdout and in --json (overrides' `left out:` lines and leftOut)
            LeftOut.Add(new($"{SafeText.OneLine(name)} (from {fromArchive})", SafeText.OneLine(why)));
            leftOut.Add(name);
            order.RemoveRange(before, order.Count - before);
            visiting = seen;
            if (firstMissing == null && firstUnreadable == null) { firstMissing = missing; firstMissingFor = missingFor; firstUnreadable = unreadable; firstUnreadableType = unreadableType; }
            missing = missingFor = unreadable = unreadableType = null;
        }
        if (roots.Count > 1 && leftOut.Count == roots.Count) { missing = firstMissing; missingFor = firstMissingFor; unreadable = firstUnreadable; unreadableType = firstUnreadableType; }
        // code review round 4: an archive's plugins sit in the run's temp folder, deleted when it ends, so the messages
        // name the archive instead of that folder and don't say to put a master there
        bool InArchive(string path) => pluginArchive != null &&
            string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(pluginArchive.Folder), StringComparison.OrdinalIgnoreCase);
        var archiveName = pluginArchive != null ? SafeText.OneLine(Path.GetFileName(pluginArchive.Archive)) : "";
        if (unreadable != null)
            return Stop(out cantWhy, "a plugin header can't be read",
                InArchive(unreadable)
                    ? $"can't read the plugin header of {SafeText.OneLine(Path.GetFileName(unreadable))} from {archiveName} ({unreadableType}). Unpack the archive and run sf-mod-check check on that plugin for details."
                    : $"can't read the plugin header of {unreadable} ({unreadableType}). Run sf-mod-check check on it for details.",
                $"header of {unreadable} unreadable ({unreadableType})");
        if (missing != null)
        {
            var shownDirs = pluginArchive != null ? dirs.Skip(1).Prepend(archiveName).ToList() : dirs;
            return Stop(out cantWhy, $"master {SafeText.OneLine(missing)} not found",
                $"can't find {SafeText.OneLine(missingFor!)}'s master {SafeText.OneLine(missing)} in {string.Join(", ", shownDirs)}. " +
                (pluginArchive != null
                    ? $"Give the folder that holds {SafeText.OneLine(missing)} with --masters-dir, or the game's Data folder with --data."
                    : $"Put {SafeText.OneLine(missing)} in the plugin's folder, or give its folder with --masters-dir, or the game's Data folder with --data."),
                $"master {missing} of {missingFor} not found in {string.Join(", ", dirs)}");
        }
        var loaded = roots.Count - leftOut.Count;
        var n = order.Count - loaded;
        string source;
        if (pluginArchive == null) source = $"{Path.GetFileName(full)} and its {n} master{(n == 1 ? "" : "s")}";
        else
        {
            // the plugin a one-plugin view (find's listing, a FormID's plugin) reads: the archive's last in load order
            var last = order.Last(o => pluginArchive.Plugins.Contains(o, StringComparer.OrdinalIgnoreCase));
            Plugin = Path.Combine(pluginArchive.Folder, last);
            var shownArchive = SafeText.OneLine(Path.GetFileName(pluginArchive.Archive));
            source = roots.Count == 1
                ? $"{SafeText.OneLine(last)} (from {shownArchive}) and its {n} master{(n == 1 ? "" : "s")}"
                : loaded == 1 ? $"{SafeText.OneLine(last)} (from {shownArchive}, {leftOut.Count} of its plugins left out) and its {n} master{(n == 1 ? "" : "s")}"
                : $"the {loaded} plugins of {shownArchive}{(leftOut.Count > 0 ? $" ({leftOut.Count} left out)" : "")} and their {n} master{(n == 1 ? "" : "s")}";
            if (roots.Count > 1)
                Console.Error.WriteLine($"note: {shownArchive} holds {roots.Count} plugins ({string.Join(", ", pluginArchive.Plugins.Select(SafeText.OneLine))}); " +
                                        $"{(leftOut.Count == 0 ? "all of them are" : $"{loaded} of them {(loaded == 1 ? "is" : "are")}")} loaded" +
                                        (positionalPlugin || WholeArchive ? "" : $", and {SafeText.OneLine(last)}, the last in load order, is the one --plugin names"));
        }
        single = new(new(order, new(StringComparer.OrdinalIgnoreCase), source, Exact: true),
                     dirs.Take(dirs.Count - (dirs[^1].Equals(PluginDir, StringComparison.OrdinalIgnoreCase) ? 1 : 0)).ToList());
        Log.Write($"load order (--plugin): {string.Join(", ", order)}; masters looked up in {string.Join(", ", dirs)}");
        return true;
    }

    /// <summary>An input of a repeated --plugin left out (0.26.0, overrides): noted on stderr and in the log.</summary>
    void LeaveOut(string input, string why)
    {
        var shown = SafeText.OneLine(Path.GetFileName(input));
        LeftOut.Add(new(shown, SafeText.OneLine(why)));
        var note = $"note: --plugin {shown} left out: {SafeText.OneLine(why)}";
        Console.Error.WriteLine(note);
        Log.Write(note);
    }

    /// <summary>One plugin of an input with several (an archive) left out while its other plugins are used (code review
    /// round 4): noted on stderr and in the log, and listed in LeftOut as "plugin (from input)".</summary>
    void LeaveOutPlugin(string input, string plugin, string why)
    {
        var shown = $"{SafeText.OneLine(plugin)} (from {SafeText.OneLine(Path.GetFileName(input))})";
        LeftOut.Add(new(shown, SafeText.OneLine(why)));
        var note = $"note: {shown} left out: {SafeText.OneLine(why)}";
        Console.Error.WriteLine(note);
        Log.Write(note);
    }

    /// <summary>--plugin given more than once (0.26.0, overrides), first part, before the Data folder is chosen: each
    /// archive is unpacked and each plugin checked. A path that doesn't exist or is a folder stops the run (a typo);
    /// an archive that can't be used is left out. When two inputs hold a plugin of the same name (two versions of one
    /// mod), the earlier input is left out and the later one is used.</summary>
    bool OpenMany(out string cantWhy)
    {
        cantWhy = "";
        var opened = new List<(string Input, string Folder, List<string> Plugins)>();
        foreach (var input in pluginInputs)
        {
            var full = Path.GetFullPath(input);
            if (Directory.Exists(full))
                return Stop(out cantWhy, $"--plugin {full} is a folder",
                    $"can't read --plugin {SafeText.OneLine(full)}: that is a folder. Give the plugin file itself (.esm, .esp or .esl) or a mod archive (.zip, .7z or .rar).",
                    $"--plugin {full} is a folder");
            if (!File.Exists(full))
                return Stop(out cantWhy, $"the plugin {full} doesn't exist",
                    $"can't read --plugin {SafeText.OneLine(full)}: that file doesn't exist. Check the path (a path with spaces needs quotes).", $"--plugin {full} doesn't exist");
            if (!ArchiveInput.IsArchive(full)) { opened.Add((full, Path.GetDirectoryName(full)!, [Path.GetFileName(full)])); continue; }
            string dir;
            try { dir = NewArchiveDir(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Stop(out cantWhy, "the temp folder can't be made",
                    $"can't unpack --plugin {SafeText.OneLine(Path.GetFileName(full))}: the temp folder can't be made ({SafeText.OneLine(e.Message)}). Check the TEMP folder has room and this account may write there.",
                    $"temp folder for {full}: {e}");
            }
            if (ArchiveInput.Open(full, dir, archives, out var why) is not { } u) { LeaveOut(full, $"it can't be read: {why}"); continue; }
            opened.Add((full, u.Folder, u.Plugins));
        }
        for (int i = 0; i < opened.Count; i++)
        {
            var clash = opened.Skip(i + 1).Select(o => (o.Input, Name: o.Plugins.FirstOrDefault(n => opened[i].Plugins.Contains(n, StringComparer.OrdinalIgnoreCase))))
                .FirstOrDefault(c => c.Name != null);
            if (clash.Name != null)
            {
                LeaveOut(opened[i].Input, $"it holds {clash.Name}, as {Path.GetFileName(clash.Input)} (given later) does, so the later one is used");
                continue;
            }
            manyInputs.Add(opened[i]);
        }
        if (manyInputs.Count == 0)
            return Stop(out cantWhy, "every --plugin input was left out",
                "can't use any of the --plugin inputs: each one was left out (the notes above say why).", "every --plugin input left out");
        Plugin = Path.Combine(manyInputs[0].Folder, manyInputs[0].Plugins[0]);   // for the no-Steam Data fallback
        return true;
    }

    /// <summary>Checks each --masters-dir and makes it a full path.</summary>
    bool CheckMastersDirs(out string cantWhy)
    {
        cantWhy = "";
        for (int i = 0; i < MastersDirs.Count; i++)
        {
            if (!Directory.Exists(MastersDirs[i]))
                return Stop(out cantWhy, $"the --masters-dir folder {Path.GetFullPath(MastersDirs[i])} doesn't exist",
                    $"can't use --masters-dir {Path.GetFullPath(MastersDirs[i])}: that folder doesn't exist. Give a folder that holds the plugin's masters.",
                    $"--masters-dir {Path.GetFullPath(MastersDirs[i])} doesn't exist");
            MastersDirs[i] = Path.GetFullPath(MastersDirs[i]);
        }
        return true;
    }

    /// <summary>--plugin given more than once (0.26.0, overrides), second part: the load order is each input's masters
    /// (each master's own masters first), then the input's plugins, in the order the inputs were given. A master is
    /// looked up in the input's own folder, then the other inputs' folders, then each --masters-dir, then Data. A plugin
    /// whose master isn't found, or whose header can't be read, is left out (the whole input when it was its only one,
    /// or all of its plugins are) and the rest run.</summary>
    bool ResolveMany(out string cantWhy)
    {
        if (!CheckMastersDirs(out cantWhy)) return false;
        // 0.33.0: an input given in the Data folder is read from the mirror's copy
        for (int i = 0; i < manyInputs.Count; i++)
            if (manyInputs[i] is var (inp, fold, ps) && !ArchiveInput.IsArchive(inp) && ps.Count == 1)
            {
                if (MapToCopy(Path.Combine(fold, ps[0]), out cantWhy) is not { } mapped) return false;
                manyInputs[i] = (inp, Path.GetDirectoryName(mapped)!, ps);
            }
        var order = new List<string>();
        var kept = new List<(string Input, string Folder, List<string> Plugins)>();
        // a master that is one of the inputs' own plugins is read from that input (code review round 3): an older copy
        // beside an earlier input must not win over the version given. OpenMany left each name in one input only.
        var given = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, f, ps) in manyInputs) foreach (var p in ps) given[p] = Path.Combine(f, p);
        foreach (var (input, folder, plugins) in manyInputs)
        {
            var dirs = new List<string> { folder };
            foreach (var d in manyInputs.Select(m => m.Folder).Concat(MastersDirs).Append(PluginDir))
                if (!dirs.Contains(d, StringComparer.OrdinalIgnoreCase)) dirs.Add(d);
            string? Locate(string name) => given.TryGetValue(name, out var g) ? g : dirs.Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
            var mine = new List<string>();
            var minePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? problem = null;
            void Visit(string name, string path)
            {
                if (problem != null || order.Contains(name, StringComparer.OrdinalIgnoreCase) || mine.Contains(name, StringComparer.OrdinalIgnoreCase) || !visiting.Add(name)) return;
                List<string> masters;
                try { masters = LoadOrderSetup.ModHeaderMasters(path); }
                catch (Exception e) when (Fatal.Recoverable(e)) { problem = $"the plugin header of {Path.GetFileName(path)} can't be read ({e.GetType().Name})"; return; }
                foreach (var m in masters)
                {
                    // a master name is a file name; one with a folder part is never looked up outside the folders above
                    if ((Mo2Profile.IsFolderName(m) ? Locate(m) : null) is not { } mp)
                    {
                        problem = $"{name}'s master {m} wasn't found (give its folder with --masters-dir, or the game's Data folder with --data)";
                        return;
                    }
                    Visit(m, mp);
                    if (problem != null) return;
                }
                mine.Add(Path.GetFileName(path));
                minePaths[Path.GetFileName(path)] = path;
            }
            // code review round 4: of an input with several plugins (an archive), one whose master isn't found or whose
            // header can't be read is left out alone, as with one --plugin <archive>; the input goes only if all of them do
            var keptPlugins = new List<string>();
            var dropped = new List<(string Plugin, string Why)>();
            foreach (var p in plugins)
            {
                var before = mine.Count;
                var seen = new HashSet<string>(visiting, StringComparer.OrdinalIgnoreCase);
                Visit(p, Path.Combine(folder, p));
                if (problem == null) { keptPlugins.Add(p); continue; }
                dropped.Add((p, problem));
                foreach (var added in mine.Skip(before)) minePaths.Remove(added);
                mine.RemoveRange(before, mine.Count - before);
                visiting = seen;
                problem = null;
            }
            if (keptPlugins.Count == 0 && dropped.Count > 0) { LeaveOut(input, dropped[0].Why); continue; }
            foreach (var (p, why) in dropped) LeaveOutPlugin(input, p, why);
            order.AddRange(mine);
            foreach (var (name, path) in minePaths) manyPaths[name] = path;
            kept.Add((input, folder, keptPlugins));
        }
        if (kept.Count == 0)
            return Stop(out cantWhy, "every --plugin input was left out",
                "can't use any of the --plugin inputs: each one was left out (the notes above say why).", "every --plugin input left out");
        var n = order.Count - kept.Sum(k => k.Plugins.Count);
        var source = $"{kept.Count} --plugin inputs ({string.Join(", ", kept.Select(k => SafeText.OneLine(Path.GetFileName(k.Input))))}) and their {n} master{(n == 1 ? "" : "s")}";
        // Build reads each plugin of the order from manyPaths (the file Visit picked), so a folder that also holds another
        // copy of the name can't hand that over. The folders stay as the run's other folders (OverDirs, AssetDirs).
        var over = manyInputs.Select(k => k.Folder).Reverse().Concat(MastersDirs).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        single = new(new(order, new(StringComparer.OrdinalIgnoreCase), source, Exact: true), over);
        Plugin = Path.Combine(kept[^1].Folder, kept[^1].Plugins[^1]);
        Log.Write($"load order (--plugin x{pluginInputs.Count}): {string.Join(", ", order)}; masters looked up in each input's folder, {string.Join(", ", MastersDirs.Append(DataDir))}");
        return true;
    }

    /// <summary>Folders whose plugins, archives and loose files win over Data's, highest priority first: --extra-data,
    /// then (with --mo2) MO2's Overwrite and the enabled mods from the top of modlist.txt down, or (with
    /// --vortex-modlist) the staged mods; with --plugin, the plugin's own folder and each --masters-dir.</summary>
    public IReadOnlyList<string> OverDirs => single?.Dirs ??
        (ExtraDir is null ? [] : new[] { ExtraDir }).Concat(Mo2?.ModDirs ?? Vortex?.ModDirs ?? []).ToList();

    /// <summary>Folders searched for archives and loose files, first match wins: OverDirs, then Data.</summary>
    public List<string> AssetDirs => OverDirs.Select(DataFolder.ForAssets).Append(DataDir).ToList();   // 0.33.0: a copy's folder stands for Data

    /// <summary>0.33.0: a plugin given by hand: its copy's path when it sits in the mirrored Data folder (null, with the
    /// run stopped, when it couldn't be copied), else full itself.</summary>
    string? MapToCopy(string full, out string cantWhy)
    {
        cantWhy = "";
        if (PluginDir == DataDir) return full;
        var mapped = DataFolder.PluginPath(full, DataDir);
        if (mapped == full || File.Exists(mapped)) return mapped;
        Stop(out cantWhy, $"{Path.GetFileName(full)} has no copy in the SFMODCHECK_MIRROR folder",
            $"can't read {SafeText.OneLine(full)}: it couldn't be copied to {Path.GetDirectoryName(mapped)} (see the warning above). Try again once nothing else is changing the Data folder.",
            $"{full} has no copy at {mapped}");
        return null;
    }

    /// <summary>The load order as a list (after Resolve).</summary>
    public LoadOrderSetup.PluginOrder Order()
    {
        var o = single?.Order ?? Mo2?.Order ?? Vortex?.Order ?? LoadOrderSetup.ReadPluginsTxt(PluginsTxt!);
        if (appended.Count == 0) return o;
        // 0.26.0: --extra-data <archive>'s inactive plugins, at the end
        var turnedOff = new HashSet<string>(o.TurnedOff, StringComparer.OrdinalIgnoreCase);
        turnedOff.ExceptWith(appended);
        return o with
        {
            Listed = o.Listed.Concat(appended).ToList(), TurnedOff = turnedOff,
            Source = $"{o.Source}, then {appended.Count} plugin{(appended.Count == 1 ? "" : "s")} of {SafeText.OneLine(Path.GetFileName(extraArchive!.Archive))} not active in it",
        };
    }

    /// <summary>Opens the load order (after Resolve); order: a changed copy of Order() (patch leaves out its own
    /// older copy). The MO2 profile's or the Vortex export's problems are added to the load-order problems.</summary>
    public LoadOrderSetup Build(LoadOrderSetup.PluginOrder? order = null)
    {
        var lo = LoadOrderSetup.Build(DataDir, order ?? Order(), OverDirs, Vortex?.PluginPaths ?? manyPaths, PluginDir);
        foreach (var p in Mo2?.Problems ?? Vortex?.Problems ?? []) lo.AddProblem(p);
        if (tempDir != null) built.Add(lo);   // closed by Dispose, so the temp folder can be deleted
        return lo;
    }
}
