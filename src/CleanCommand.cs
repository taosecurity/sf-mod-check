// `sf-mod-check clean` (0.34.0), plan step B2: the command line, the inputs and the output folder. Design: NOTES.md
// "## 0.34.0 (unreleased): clean (2026-12-14)" > "### Design" > "(e) The CLI".
//   sf-mod-check clean <plugin | mod archive | folder> [--out <folder>] [--preview] [--data <Data folder>]
//                      [--masters-dir <folder>]... [--json] [--quiet] [--verbose | --log <file>]
//   sf-mod-check clean --plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>] --all [...]
// Exit 0 = every plugin cleaned and kept, or nothing to clean; 1 = a proof failed for at least one plugin; 2 = refused
// or couldn't run. This file holds the arguments, the input kinds, the output folder rules and the run (each plugin:
// fix 2, the opt-in fixes 5 to 7, fixes 1, 3 and 4 in order, then the proofs, kept only when they pass); the fixes are
// in Clean.cs, the proofs in CleanProof.cs. The reports come in later steps.
using System.Globalization;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>The clean command's arguments, as parsed.</summary>
public sealed class CleanArgs
{
    /// <summary>The plugin, archive or folder; null in a batch run (--plugins or --mo2 with --all).</summary>
    public string? Input;
    public string? Out;
    public bool Preview;
    public string DataDir = DataFolder.Default;
    public bool DataGiven;
    public List<string> MastersDirs = [];
    public string? PluginsTxt, Mo2, Profile;
    public bool All;
    /// <summary>The opt-in fixes 5, 6 and 7 (beyond xEdit).</summary>
    public bool RestoreDeleted, RestoreNavmesh, RemoveNoise;
    public bool Json, Quiet, Verbose;
    public string? Log;
    /// <summary>A load order was given (--plugins or --mo2): for a single input it is used for report 8, "what
    /// cleaning gives back"; with --all every active plugin in it is cleaned.</summary>
    public bool LoadOrderGiven => PluginsTxt != null || Mo2 != null;
    public bool Batch => All && LoadOrderGiven;

    /// <summary>A copy for one plugin of a batch run: the load order's Data folder, and its MO2 folders (highest
    /// priority first) after any --masters-dir, so each plugin's masters are found where the load order has them.</summary>
    internal CleanArgs ForLoadOrder(string dataDir, IEnumerable<string> overDirs)
    {
        var c = (CleanArgs)MemberwiseClone();
        c.DataDir = dataDir;
        c.DataGiven = true;
        c.MastersDirs = MastersDirs.Concat(overDirs).ToList();
        return c;
    }
}

/// <summary>What the input is: one plugin (a path, or a bare name found in the Data folder), a mod archive, a folder,
/// or a whole load order (--plugins or --mo2 with --all).</summary>
public enum CleanInputKind { Plugin, Archive, Folder, LoadOrder }

/// <summary>The input as resolved: its kind, its full path, and whether it is inside the game's Data folder (any folder
/// above it holds Starfield.esm, or a bare name was found in Data), which decides the default output folder. Name, when
/// set, is the default output folder's name in place of the input's file name (a batch run's all-&lt;name&gt;).</summary>
public sealed record CleanInput(CleanInputKind Kind, string Path, bool InData)
{
    public string? Name { get; init; }
}

public static class CleanCommand
{
    public const string Usage =
        "usage: sf-mod-check clean <plugin | mod archive | folder> [--out <folder>] [--preview] [--restore-deleted] [--restore-navmesh] [--remove-noise]\n" +
        "                          [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "       sf-mod-check clean --plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>] --all [...]\n" +
        "  Cleans a plugin the way xEdit's Quick Auto Clean does, into a NEW folder: overrides identical to their master\n" +
        "  (ITMs) are removed, deleted references are undeleted and disabled, and the header's counts are set right. On top\n" +
        "  of that, unused masters are dropped, which xEdit does with its separate Clean Masters command. The plugin itself\n" +
        "  is never changed, and nothing is ever written in the game's Data folder.\n" +
        "  Each cleaned plugin is kept only when its proofs pass (diff, gap and check).\n" +
        "  <plugin>       an .esm, .esp or .esl file, or a bare plugin name found in the Data folder\n" +
        "  <mod archive>  a .zip, .7z or .rar: the output copies its layout, with the cleaned plugins in place\n" +
        "  <folder>       every plugin in the folder (not its subfolders)\n" +
        "  --out          the output folder; it must be new or empty and not inside the game's folder. Default: beside the\n" +
        "                 input (<name>-cleaned), or for an input in the Data folder Documents\\sf-mod-check cleaned\\<name>-<date>.\n" +
        "                 A default folder that exists gets -2, -3 and so on; nothing is overwritten.\n" +
        "  --preview      run everything, proofs included, but write only the reports\n" +
        "  --restore-deleted  also bring back the master's version of records the mod deleted that aren't placed refs\n" +
        "                 (dialogue, quests, scenes, recipes and more), listing what uses each. Off by default: some mods\n" +
        "                 delete records on purpose, and restoring those undoes what the mod is for.\n" +
        "  --restore-navmesh  also bring back the master's version of navmeshes the mod deleted (warns when the mod adds\n" +
        "                 its own navmesh in that cell)\n" +
        "  --remove-noise  also remove placed references whose only change from the master is a nudge in position or\n" +
        "                 rotation under 0.001 (too small to see), listing each with its largest difference\n" +
        "  --plugins, --mo2 [--profile]  your load order: with a plugin, archive or folder, the report says what cleaning\n" +
        "                 gives back (another mod's change the plugin was undoing); with --all, clean every active plugin\n" +
        "                 that isn't official and has something to fix\n" +
        "  --data         the game's Data folder, for the masters (default: Steam's usual folder)\n" +
        "  --masters-dir  look for masters here first (default: the plugin's own folder), then in the Data folder\n" +
        "  --json         print one JSON object\n" +
        "  --quiet        leave out the tool's name and version line\n" +
        "  --verbose      also print the log to stderr\n" +
        "  --log <file>   write that log to a file, for a bug report\n" +
        "Exit 0 = cleaned and kept (or nothing to clean), 1 = a proof failed for a plugin (it isn't written), 2 = refused or could not run.";

    public const string Example = "sf-mod-check clean MyMod.esm";

    public static readonly CommandSpec Spec = new("clean", "Clean a plugin the way xEdit's Quick Auto Clean does, into a new folder.")
    {
        Help = "Removes overrides identical to their master, undeletes and disables deleted references and sets the header's counts right. " +
               "On top of what Quick Auto Clean does, it drops unused masters (xEdit's separate Clean Masters command). Each cleaned plugin is kept only when its proofs pass. The input is never changed, and nothing is written in the game's Data folder.",
        Arguments =
        [
            new("input", "The plugin to clean, a mod archive, or a folder whose plugins are cleaned (not its subfolders). A plugin's bare file name is looked for in the Data folder.",
                Accepts.Plugin, Accepts.Archive, Accepts.Folder) { Extensions = TriageCommand.InputExtensions },
        ],
        Options =
        [
            new("--out", "The output folder. It must be new or empty, and not inside the game's Data folder. Without it, a new folder beside the input, " +
                         "or in Documents\\sf-mod-check cleaned for an input in the Data folder and for --all.", Accepts.Folder)
                { What = "the output folder", Example = "D:\\Modding\\Cleaned", Output = true },
            new("--preview", "Run everything, proofs included, but write only the two reports.", Accepts.Switch),
            new("--restore-deleted", "Also bring back the master's version of deleted records that aren't placed references, such as dialogue, quests and recipes. " +
                                     "Some mods delete records on purpose, and this undoes that.", Accepts.Switch),
            new("--restore-navmesh", "Also bring back the master's version of deleted navmeshes.", Accepts.Switch),
            new("--remove-noise", "Also remove placed references whose only change is a nudge in position or rotation under 0.001.", Accepts.Switch),
            CommonOptions.Plugins with { Help = "Your load order. With an input, the report says what cleaning gives back to other mods. With --all, its plugins are cleaned.", What = "the Plugins.txt file" },
            CommonOptions.Mo2 with { Help = "A Mod Organizer 2 profile's load order, used as --plugins is. Give the folder that holds ModOrganizer.ini.",
                What = "the Mod Organizer 2 folder", Example = "D:\\Modding\\MO2" },
            CommonOptions.Profile with { What = "the MO2 profile's name", Example = "Default" },
            new("--all", "Clean every active plugin of the load order that isn't official and has something to fix.", Accepts.Switch) { Needs = ["--plugins", "--mo2"] },
            CommonOptions.Data with { Help = "The game's Data folder, for the masters. Without it, Steam's usual folder is used, or the plugin's own folder when Steam's has no Starfield.esm." },
            CommonOptions.MastersDir with { Help = "A folder to look for masters in before the Data folder. Without it, the plugin's own folder is searched first." },
            new("--json", "Print one JSON object.", Accepts.Switch),
            CommonOptions.Quiet,
            CommonOptions.Verbose,
            CommonOptions.Log with { Example = "clean-log.txt" },
        ],
        OneOf = [["input", "--all"]],
        Writes = WriteKind.Folder,
        WritesTo = "--out",
        Preview = new("--preview", WriteKind.Folder),
        Returns =
        [
            new(OutputKind.Text, "stdout"),
            new(OutputKind.Json, "stdout") { With = ["--json"] },
            new(OutputKind.Html, "--out") { File = CleanReport.HtmlName },
            new(OutputKind.Markdown, "--out") { File = CleanReport.MdName },
            new(OutputKind.Plugin, "--out") { File = "*.es*" },
            new(OutputKind.Json, "--out") { File = "*" + CleanReceipt.Suffix },
        ],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "Every plugin was cleaned and kept, or had nothing to clean."),
            new(1, ExitResult.Failed, "A proof failed for at least one plugin, so that plugin wasn't written."),
            new(2, ExitResult.Failed, "It refused at least one plugin, or could not run."),
        ],
    };

    /// <summary>The arguments, or null with an error text (exit 2), or null with help set.</summary>
    public static CleanArgs? Parse(string[] a, out string? error, out bool help)
    {
        var o = new CleanArgs();
        static ArgProblem? Once(string? have, string name) => have != null ? new($"give {name} once.") : null;
        static Func<string, ArgProblem?> Keep(Action<string> keep) => v => { keep(v); return null; };
        var reader = new OptionReader(Spec);
        reader.Value("--out", Keep(v => o.Out = v), before: () => Once(o.Out, "--out"));
        reader.Switch("--preview", () => o.Preview = true);
        reader.Switch("--restore-deleted", () => o.RestoreDeleted = true);
        reader.Switch("--restore-navmesh", () => o.RestoreNavmesh = true);
        reader.Switch("--remove-noise", () => o.RemoveNoise = true);
        reader.Value("--data", v => { o.DataDir = v; o.DataGiven = true; });
        reader.Value("--masters-dir", o.MastersDirs.Add);
        reader.Value("--plugins", Keep(v => o.PluginsTxt = v), before: () => Once(o.PluginsTxt, "--plugins"));
        reader.Value("--mo2", Keep(v => o.Mo2 = v), before: () => Once(o.Mo2, "--mo2"));
        reader.Value("--profile", Keep(v => o.Profile = v), before: () => Once(o.Profile, "--profile"));
        reader.Switch("--all", () => o.All = true);
        reader.Value("--log", v => { o.Log = v; });
        reader.Switch("--json", () => o.Json = true);
        reader.Switch("--quiet", () => o.Quiet = true);
        reader.Switch("--verbose", () => o.Verbose = true);
        reader.Argument(v =>
        {
            if (v.Trim().Length == 0) return new($"the input is empty: give a plugin, a mod archive or a folder, for example: {Example}");
            if (o.Input != null)
                return new($"clean takes one plugin, archive or folder per run: got {SafeText.OneLine(o.Input)} and {SafeText.OneLine(v)}. A path with spaces needs quotes around it; for several plugins give their folder.");
            o.Input = v;
            return null;
        });
        error = reader.Read(a, out help)?.Message;
        if (help || error != null) return null;
        if (o.PluginsTxt != null && o.Mo2 != null) { error = "give --plugins or --mo2, not both."; return null; }
        if (o.Profile != null && o.Mo2 == null) { error = "--profile belongs to --mo2: give the MO2 folder with --mo2."; return null; }
        // --plugins or --mo2 with a plugin, archive or folder: the load order for "what cleaning gives back" (B5);
        // without one and with --all: clean the whole load order
        if (o.All)
        {
            if (!o.LoadOrderGiven) { error = "--all needs a load order: give --plugins <Plugins.txt> or --mo2 <MO2 folder> with it."; return null; }
            if (o.Input != null) { error = $"give a plugin, archive or folder, or --plugins/--mo2 with --all, not both (got {SafeText.OneLine(o.Input)})."; return null; }
        }
        else if (o.Input == null)
        {
            error = o.LoadOrderGiven
                ? $"{(o.PluginsTxt != null ? "--plugins" : "--mo2")} alone gives only a load order: add --all to clean every active plugin that isn't official and has something to fix, or give the plugin to clean (the load order then shows what cleaning gives back)."
                : $"give the plugin, mod archive or folder to clean, for example: {Example}";
            return null;
        }
        return o;
    }

    /// <summary>Whether a folder or one above it holds Starfield.esm (the game's Data folder or inside it).</summary>
    public static bool InsideGameData(string fullPath)
    {
        for (var d = fullPath; !string.IsNullOrEmpty(d); d = System.IO.Path.GetDirectoryName(d))
            if (Directory.Exists(d) && TriageCommand.HasStarfield(d)) return true;
        return false;
    }

    /// <summary>Resolves the input: an existing folder, an archive, a plugin file, or a bare plugin name (no folder part,
    /// not in the working folder) looked for in dataDir. Null with a reason (and a fix) when it is none of these.</summary>
    public static CleanInput? Resolve(string input, string dataDir, out string? why, out string? fix)
    {
        why = null; fix = null;
        string full;
        try { full = System.IO.Path.GetFullPath(input); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            why = $"{SafeText.OneLine(input)} isn't a path that can be used ({e.Message})"; fix = $"Give a plugin, a mod archive or a folder, for example: {Example}";
            return null;
        }
        if (Directory.Exists(full)) return new(CleanInputKind.Folder, full, InsideGameData(full));
        var kind = TriageCommand.KindOf(full);
        if (File.Exists(full))
        {
            if (kind == TriageInputKind.Plugin) return new(CleanInputKind.Plugin, full, InsideGameData(System.IO.Path.GetDirectoryName(full)!));
            if (kind is TriageInputKind.Zip or TriageInputKind.SevenZip or TriageInputKind.Rar) return new(CleanInputKind.Archive, full, InsideGameData(System.IO.Path.GetDirectoryName(full)!));
            why = $"{SafeText.OneLine(full)} isn't a plugin, a mod archive or a folder"; fix = "Give an .esm, .esp or .esl file, a .zip, .7z or .rar, or a folder of plugins.";
            return null;
        }
        // a bare plugin name: looked for in the Data folder
        if (kind == TriageInputKind.Plugin && System.IO.Path.GetFileName(input) == input && Directory.Exists(dataDir))
        {
            var inData = System.IO.Path.Combine(System.IO.Path.GetFullPath(dataDir), input);
            if (File.Exists(inData)) return new(CleanInputKind.Plugin, inData, true);
        }
        why = $"{SafeText.OneLine(full)} doesn't exist{(kind == TriageInputKind.Plugin && System.IO.Path.GetFileName(input) == input ? $", and the Data folder {SafeText.OneLine(dataDir)} has no {SafeText.OneLine(input)}" : "")}";
        fix = "Check the path (a path with spaces needs quotes around it), or give --data for another Data folder.";
        return null;
    }

    /// <summary>The default output folder (NOTES "(e)" > "Default output"): for an input in the Data folder,
    /// &lt;documents&gt;\sf-mod-check cleaned\&lt;name&gt;-&lt;yyyy-MM-dd&gt;; otherwise beside the input,
    /// &lt;name&gt;-cleaned (a plugin or archive keeps no extension in it; a folder is &lt;folder&gt;-cleaned). A folder that
    /// exists gets -2, -3 and so on. documents is the user's Documents folder (a parameter for the tests).</summary>
    public static string DefaultOut(CleanInput input, string documents, DateTime today)
    {
        var name = input.Name ?? (input.Kind == CleanInputKind.Folder
            ? System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(input.Path))
            : System.IO.Path.GetFileNameWithoutExtension(input.Path));
        if (string.IsNullOrEmpty(name)) name = "plugins";   // a drive's root folder
        var first = input.InData
            ? System.IO.Path.Combine(documents, "sf-mod-check cleaned", $"{name}-{today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}")
            : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(input.Path)) ?? "", $"{name}-cleaned");
        var path = first;
        for (int n = 2; Directory.Exists(path) || File.Exists(path); n++) path = $"{first}-{n}";
        return path;
    }

    /// <summary>The user's Documents folder as the default output uses it: %USERPROFILE%\Documents (on Linux, ~/Documents).</summary>
    public static string Documents() => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");

    /// <summary>Why --out can't be used, or null: it is a file, a folder that isn't empty, or inside a folder holding
    /// Starfield.esm (nothing is ever written under Data). The run's own --log file, opened before this check, doesn't
    /// count as the folder being used (review round 6).</summary>
    public static string? OutProblem(string outPath, string? log = null)
    {
        string? logFull = null;
        if (log != null)
            try { logFull = System.IO.Path.GetFullPath(log); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { /* LogProblem refused it already */ }
        string full;
        try { full = System.IO.Path.GetFullPath(outPath); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"can't use --out \"{SafeText.OneLine(outPath)}\": {e.Message}";
        }
        var shown = SafeText.OneLine(full);
        if (File.Exists(full)) return $"can't use --out {shown}: that is a file. Give a new or empty folder.";
        if (InsideGameData(full)) return $"won't write to {shown}: it is inside the game's folder (a folder above it holds Starfield.esm). Give a folder outside the game, for example D:\\Modding\\Cleaned.";
        if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any(e => !string.Equals(e, logFull, StringComparison.OrdinalIgnoreCase))) return $"won't write to {shown}: that folder isn't empty, and clean never overwrites. Give a new or empty folder.";
        return null;
    }

    public static int Run(string[] a, string version, string byline) => Run(a, version, byline, Console.Out, Console.Error);

    /// <summary>The command, writing to the given streams.</summary>
    public static int Run(string[] a, string version, string byline, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            var o = Parse(a, out var error, out var help);
            if (help) { stdout.WriteLine(Usage); return 0; }
            if (o == null)
            {
                stderr.WriteLine(error);
                stderr.WriteLine(Usage);
                stdout.WriteLine("RESULT: CANNOT CLEAN (bad arguments; see the message above)");
                return 2;
            }
            int Stop(string why, string? fix = null)
            {
                stderr.WriteLine(why);
                if (fix != null) stderr.WriteLine(fix);
                SfModCheck.Log.Write($"stopped: {why}{(fix != null ? " " + fix : "")}");
                stdout.WriteLine($"RESULT: CANNOT CLEAN ({SafeText.OneLine(why)})");
                return 2;
            }
            if (!o.Quiet && !o.Json) stderr.WriteLine(byline);
            if (o.Verbose) SfModCheck.Log.ToStderr();
            if (o.Log != null)
            {
                if (EditCommand.LogProblem(o.Log, o.Input ?? "", o.Out) is { } lp) return Stop(lp);
                if (SfModCheck.Log.ToFile(o.Log) is { } le) return Stop(le);
            }
            SfModCheck.Log.Write($"sf-mod-check {version} clean on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
            SfModCheck.Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
            if (o.DataGiven && !Directory.Exists(o.DataDir))
                return Stop($"can't use --data {SafeText.OneLine(o.DataDir)}: that folder doesn't exist.", "Give the game's Data folder, the one that holds Starfield.esm.");
            foreach (var md in o.MastersDirs)
                if (!Directory.Exists(md)) return Stop($"can't use --masters-dir {SafeText.OneLine(md)}: that folder doesn't exist.");
            if (o.Batch) return Batch(o, version, stdout, stderr, Stop);
            if (Resolve(o.Input!, o.DataDir, out var why, out var fix) is not { } input) return Stop(why!, fix);
            if (input.Kind == CleanInputKind.Plugin && Checker.IsOfficial(System.IO.Path.GetFileName(input.Path)))
                return Stop($"{SafeText.OneLine(System.IO.Path.GetFileName(input.Path))} is an official plugin, and clean never changes those.", "Give a mod's plugin.");
            string outDir;
            if (o.Out != null)
            {
                if (OutProblem(o.Out, o.Log) is { } op) return Stop(op);
                outDir = System.IO.Path.GetFullPath(o.Out);
            }
            else outDir = DefaultOut(input, Documents(), DateTime.Now);
            SfModCheck.Log.Write($"clean: input {input.Path} ({input.Kind}{(input.InData ? ", in the Data folder" : "")}), output folder {outDir}{(o.Preview ? " (preview: only the reports are written)" : "")}");
            if (!o.Json) stderr.WriteLine(o.Preview ? $"preview: only the two reports are written, to {SafeText.OneLine(outDir)}" : $"output folder: {SafeText.OneLine(outDir)}");
            return Clean(o, input, outDir, version, stdout, stderr, Stop);
        }
        catch (Exception e)
        {
            // anything no plugin's run caught (a full disk while copying an archive's files, a folder that can't be
            // listed, running out of memory): one RESULT line and exit 2, as every other command (review round 6)
            stdout.WriteLine(Fatal.ResultLine(e, () => $"RESULT: CANNOT CLEAN ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])})"));
            Fatal.AfterResult(() =>
            {
                stderr.WriteLine(SfModCheck.Log.On ? "The log has the full error." : "For the full error, run again with --log clean-log.txt and look at that file.");
                SfModCheck.Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { SfModCheck.Log.Close(); }
    }

    /// <summary>One plugin's run: what the fixes did, the proofs, and how it ended.</summary>
    public sealed class PluginRun
    {
        public required string Name;
        /// <summary>Where the plugin was read from, and its masters before cleaning (null when it wasn't read that far).</summary>
        public string? Input;
        public List<string>? MastersBefore;
        /// <summary>The input's SHA-256, and what a receipt beside the input said about it (B6 part 2): Previous is
        /// "already cleaned by ..." (Already) or "the mod changed since: clean again" (Changed); null without a receipt.</summary>
        public string? InputSha256, Previous, PreviousKind;
        /// <summary>Why the receipt beside the kept plugin wasn't written, or null.</summary>
        public string? ReceiptProblem;
        /// <summary>cleaned (kept), already clean, not kept (a proof failed), preview (proofs passed, nothing written),
        /// refused (it couldn't be cleaned) or skipped (an official plugin in a folder or archive).</summary>
        public string Result = "";
        public string? Reason, Fix;
        /// <summary>Refused because the mirror's copy of it is older than the plugin (DataFolder.RefuseOldCopy).</summary>
        public bool OldCopy;
        public string? KeptAt;
        public UdrFix? Udr;
        public RestoreFix? Restore;
        public NoiseFix? Noise;
        public ItmPasses? Itm;
        public MasterFix? Masters;
        public HeaderFix? Header;
        public CleanProofOutcome? Proof;
        /// <summary>Report 8 (with a load order), report 10 and the opt-in recommendations (B5); report 9 is Noise.Moved.</summary>
        public GivesBackReport? GivesBack;
        public LightSlot? Light;
        public List<CleanRecommend> Recommended = [];
        public double Seconds;
        /// <summary>0 cleaned, already clean, preview or skipped; 1 a proof failed; 2 refused.</summary>
        public int Exit => Result switch { "not kept" => 1, "refused" => 2, _ => 0 };

        /// <summary>Lets go of the fixes' copies of the plugin's bytes and fix 3's FormID map once the plugin is done
        /// (proved, kept and given report 8): the console and JSON use only the lists, and a folder or batch run keeps
        /// every plugin's run to the end (B5 follow-up part 4).</summary>
        public void DropBytes()
        {
            if (Udr != null) Udr.Output = [];
            if (Restore != null) Restore.Output = [];
            if (Noise != null) Noise.Output = [];
            if (Itm != null) Itm.Output = [];
            if (Masters != null) { Masters.Output = []; Masters.Remap = null; }
            if (Header != null) Header.Output = [];
        }
    }

    /// <summary>The run itself (NOTES "(e)" and "(f)" > "Fix order"): each plugin of the input gets fixes 1, 3 and 4 in
    /// order, then the proofs, and is written to the output folder only when they pass. Exit 0, 1 or 2, the worst of
    /// the plugins'.</summary>
    static int Clean(CleanArgs o, CleanInput input, string outDir, string version, TextWriter stdout, TextWriter stderr, Func<string, string?, int> stop)
    {
        var started = DateTime.Now;
        var runs = new List<PluginRun>();
        bool outExisted = Directory.Exists(outDir);
        string? unpackDir = null;
        LoadOrderInput? loadOrder = null;
        LoadOrderSetup? lo = null;
        try
        {
            // the plugins and where each is kept: (path, folder in the output)
            var plugins = new List<(string Path, string OutFolder)>();
            string? layoutRoot = null;   // an archive's unpacked top folder, copied to the output with the plugins in place
            switch (input.Kind)
            {
                case CleanInputKind.Plugin:
                    plugins.Add((input.Path, outDir));
                    break;
                case CleanInputKind.Folder:
                    foreach (var f in Directory.EnumerateFiles(input.Path).Where(f => ArchiveInput.IsPluginName(System.IO.Path.GetFileName(f)))
                                 .OrderBy(f => System.IO.Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                        plugins.Add((f, outDir));
                    if (plugins.Count == 0) return stop($"the folder {SafeText.OneLine(input.Path)} holds no plugin (.esm, .esp or .esl); clean doesn't look in its subfolders.", "Give the folder the plugins are in, or one plugin.");
                    break;
                case CleanInputKind.Archive:
                    unpackDir = Directory.CreateTempSubdirectory("sf-mod-check-clean-").FullName;
                    if (ArchiveInput.Open(input.Path, unpackDir, ArchiveInput.Use.Everything, out var why) is not { } u)
                        return stop($"{SafeText.OneLine(System.IO.Path.GetFileName(input.Path))} can't be cleaned: {why}.", null);
                    layoutRoot = unpackDir;
                    var rel = System.IO.Path.GetRelativePath(unpackDir, u.Folder);
                    foreach (var n in u.Plugins) plugins.Add((System.IO.Path.Combine(u.Folder, n), rel == "." ? outDir : System.IO.Path.Combine(outDir, rel)));
                    break;
            }

            // report 8's load order (--plugins or --mo2 with a single input): the input's plugins win over Data's copies
            if (o.LoadOrderGiven)
            {
                var extra = input.Kind switch
                {
                    CleanInputKind.Archive => plugins.Count > 0 ? System.IO.Path.GetDirectoryName(plugins[0].Path) : null,
                    _ when input.InData => null,
                    CleanInputKind.Folder => input.Path,
                    _ => System.IO.Path.GetDirectoryName(input.Path),
                };
                if (OpenLoadOrder(o, extra, out var cant) is not { } opened) return stop($"the load order can't be used: {cant}", null);
                (loadOrder, lo) = opened;
            }

            foreach (var (path, folder) in plugins)
            {
                var run = One(o, path, folder, input.Kind == CleanInputKind.Plugin);
                // nothing is written, reports included, so the same command works once the plugin is free
                if (run.OldCopy && input.Kind == CleanInputKind.Plugin) return stop(run.Reason!, run.Fix);
                if (lo != null) GiveBack(lo, run);
                run.DropBytes();
                runs.Add(run);
                SfModCheck.Log.Write($"clean: {run.Name}: {run.Result}{(run.Reason != null ? ": " + run.Reason : "")} ({run.Seconds:F1} s)");
            }

            // an archive: everything else byte for byte, beside the kept plugins (only when something was kept)
            if (layoutRoot != null && !o.Preview && runs.Any(r => r.KeptAt != null))
            {
                int copied = 0;
                foreach (var f in Directory.EnumerateFiles(layoutRoot, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                {
                    var dest = System.IO.Path.Combine(outDir, System.IO.Path.GetRelativePath(layoutRoot, f));
                    if (File.Exists(dest)) continue;   // a kept plugin
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
                    File.Copy(f, dest, overwrite: false);
                    copied++;
                }
                SfModCheck.Log.Write($"clean: copied the archive's other {copied} file(s) to {outDir}");
            }
        }
        finally
        {
            loadOrder?.Dispose();   // closes the load order's plugins before the archive's folder is deleted
            if (unpackDir != null)
                try { Directory.Delete(unpackDir, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SfModCheck.Log.Write($"clean: can't delete {unpackDir}: {e.Message}"); }
            // an output folder this run made and left empty (nothing kept) goes again
            try { if (!outExisted && Directory.Exists(outDir) && !Directory.EnumerateFileSystemEntries(outDir).Any()) Directory.Delete(outDir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SfModCheck.Log.Write($"clean: can't delete {outDir}: {e.Message}"); }
        }

        return Finish(o, version, input, outDir, runs, null, stdout, started);
    }

    /// <summary>The end of a run: the report model, its two report files (not in a preview), then the console summary
    /// or the JSON, both from the same model. Exit: the worst of the plugins'.</summary>
    static int Finish(CleanArgs o, string version, CleanInput input, string outDir, List<PluginRun> runs, string? loadOrder, TextWriter stdout, DateTime started)
    {
        int exit = runs.Count == 0 ? 0 : runs.Max(r => r.Exit);
        // the receipt beside each kept plugin (never in a preview: no plugin is kept there)
        foreach (var r in runs.Where(r => r.KeptAt != null))
        {
            r.ReceiptProblem = CleanReceipt.Write(r, version, started);
            SfModCheck.Log.Write(r.ReceiptProblem == null ? $"clean: {r.Name}: receipt written: {r.KeptAt}{CleanReceipt.Suffix}" : $"clean: {r.Name}: the receipt wasn't written: {r.ReceiptProblem}");
        }
        var report = new CleanReport { Version = version, Input = input, OutDir = outDir, Preview = o.Preview, Exit = exit, Runs = runs, LoadOrder = loadOrder, Started = started };
        report.Write();
        SfModCheck.Log.Write($"clean: exit code {exit}");
        stdout.Write(o.Json ? report.Json() : Text(report));
        return exit;
    }

    /// <summary>One plugin: refusals, the masters, fixes 1, 3 and 4, the proofs, and keeping it at folder\name.</summary>
    static PluginRun One(CleanArgs o, string path, string folder, bool single, SharedMasters? shared = null)
    {
        var name = System.IO.Path.GetFileName(path);
        var run = new PluginRun { Name = name };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        PluginRun Refuse(string why, string? fix = null) { run.Result = "refused"; run.Reason = why; run.Fix = fix; return run; }
        try
        {
            if (!single && Checker.IsOfficial(name)) { run.Result = "skipped"; run.Reason = "an official plugin; clean never changes those"; return run; }
            // the Data folder as edit has it: --data, else Steam's usual folder, else the plugin's own folder
            var dataDir = o.DataGiven || TriageCommand.HasStarfield(o.DataDir) ? o.DataDir : System.IO.Path.GetDirectoryName(path)!;
            bool own = dataDir != o.DataDir;
            var pluginDir = own ? dataDir : DataFolder.Plugins(dataDir);
            string readFrom;
            try { readFrom = own ? path : DataFolder.CopyPath(path, dataDir); }
            catch (FileNotFoundException e) { return Refuse(SafeText.OneLine(e.Message)); }
            try { DataFolder.RefuseOldCopy(readFrom, "clean"); }
            catch (EditRefusedException e) { run.OldCopy = true; return Refuse(e.Reason, e.Fix); }
            var bytes = File.ReadAllBytes(readFrom);
            List<string> masterNames;
            try { masterNames = PluginEdit.Layout(bytes).Masters; }
            catch (EditRefusedException e) { return Refuse($"it is damaged: {SafeText.OneLine(e.Reason)}", SafeText.OneLine(e.Fix)); }
            run.Input = path;
            run.MastersBefore = masterNames;
            run.InputSha256 = CleanReceipt.Sha256(bytes);
            (run.PreviousKind, run.Previous) = CleanReceipt.Check(path, run.InputSha256);

            var masterOnly = o.MastersDirs.Count > 0 ? o.MastersDirs.Select(System.IO.Path.GetFullPath).ToList() : [System.IO.Path.GetDirectoryName(readFrom)!];
            // a batch run shares the open masters between plugins with the same master list (SharedMasters)
            using var mine = shared == null ? DataFolder.MastersFor(pluginDir, masterOnly) : null;
            var set = mine ?? shared!.For(pluginDir, masterOnly, masterNames);
            foreach (var m in masterNames)
            {
                try
                {
                    if (set.TryOpen(m) == null)
                        return Refuse($"its master {SafeText.OneLine(m)} (or one of that master's own masters) isn't found in {string.Join(", ", masterOnly.Append(pluginDir).Distinct(StringComparer.OrdinalIgnoreCase).Select(SafeText.OneLine))}",
                            "Give the folder that holds it with --masters-dir, or --data for the game's Data folder.");
                }
                catch (InvalidDataException e) { return Refuse($"its master {SafeText.OneLine(m)} can't be read: {SafeText.OneLine(e.Message)}"); }
            }

            // the fixes in order (NOTES "(f)" Fix order): deleted refs undeleted (so they aren't ITM candidates), ITMs, the
            // header, masters left unused (last, so the header's lists keep no master for a removed record); the opt-in fixes 5 and 6 (restores) and 7 (near-ITMs) after fix 2 and
            // before the ITM passes, so a cell or topic they leave identical goes in those
            var udr = SfModCheck.Clean.UndeleteRefs(bytes, name, set);
            var restore = SfModCheck.Clean.RestoreDeleted(udr.Output, name, set, o.RestoreDeleted, o.RestoreNavmesh);
            var noise = SfModCheck.Clean.RemoveNoise(restore.Output, name, set, o.RemoveNoise);
            var itm = SfModCheck.Clean.RemoveItms(noise.Output, name, set, stringsFrom: readFrom);
            itm.Partly = SfModCheck.Clean.PartlyReadIn(itm.Output, name, set, itm.Masked);
            SfModCheck.Clean.SettleUndeleted(udr, itm);
            var head = SfModCheck.Clean.FixHeader(bytes, itm.Output, name, set);
            var mast = SfModCheck.Clean.DropUnusedMasters(head.Output, name, set, itm.Unreadable.Count, stringsFrom: readFrom);
            run.Udr = udr; run.Restore = restore; run.Noise = noise; run.Itm = itm; run.Masters = mast; run.Header = head;
            run.Light = CleanReports.JudgeLight(mast.Output, name, SfModCheck.Clean.Styles(set));
            run.Recommended = CleanReports.Recommend(restore, noise);
            if (restore.Restored.Count > 0) SfModCheck.Clean.FindUsers(restore.Restored, mast.Output, name, set, masked: itm.Masked);
            if (udr.Undeleted.Count == 0 && restore.Restored.Count == 0 && noise.Removed.Count == 0 && itm.Removed.Count == 0 && mast.Dropped.Count == 0 && !head.Changed)
            {
                run.Result = "already clean";
                var optIn = new List<string>();
                if (restore.Available.Count > 0) optIn.Add(Plural(restore.Available.Count, "deleted record", "deleted records"));
                if (noise.Available.Count > 0) optIn.Add(Plural(noise.Available.Count, "near-ITM", "near-ITMs"));
                run.Reason = itm.MoreRemain || itm.Unplaced.Count > 0 || udr.Skipped.Count > 0 || restore.Skipped.Count > 0 ? "nothing the fixes can change"
                    : optIn.Count > 0 ? $"{string.Join(" and ", optIn)} left for {(optIn.Count == 1 ? "an opt-in fix" : "opt-in fixes")}" : null;
                if (itm.Unreadable.Count > 0) run.Reason = (run.Reason != null ? run.Reason + "; " : "") + UnreadableText(itm.Unreadable);
                if (itm.Partly.Count > 0) run.Reason = (run.Reason != null ? run.Reason + "; " : "") + PartlyText(itm.Partly);
                if (run.PreviousKind == "Already") run.Reason = run.Previous + (run.Reason != null ? "; " + run.Reason : "");
                return run;
            }
            // B11: the records Mutagen can't read in the input itself, for the proofs' reads of it (the ITM passes found
            // theirs on the bytes fixes 2, 5, 6 and 7 left; the same set when those changed nothing)
            var inMasked = noise.Output.AsSpan().SequenceEqual(bytes) ? itm.Masked : SfModCheck.Clean.UnreadableIn(bytes, name, set);
            var claims = CleanProof.Claims(readFrom, itm, mast, set, udr, restore, noise, inMasked);
            var keepAt = o.Preview ? null : System.IO.Path.Combine(folder, name);
            try { run.Proof = CleanProof.Prove(readFrom, mast.Output, claims, dataDir, o.MastersDirs, own, keepAt); }
            catch (EditRefusedException e) { return Refuse(SafeText.OneLine(e.Reason), SafeText.OneLine(e.Fix)); }
            if (run.Proof.Failed is { } failed) { run.Result = "not kept"; run.Reason = $"the {failed.Name} proof failed: {SafeText.OneLine(failed.Reason)}"; }
            else if (run.Proof.Kept) { run.Result = "cleaned"; run.KeptAt = keepAt; }
            else run.Result = "preview";
            return run;
        }
        catch (EditRefusedException e) { return Refuse(SafeText.OneLine(e.Reason), SafeText.OneLine(e.Fix)); }
        catch (Exception e) when (Fatal.Recoverable(e) && e is not (UnauthorizedAccessException or IOException))
        {
            SfModCheck.Log.Write($"clean: {name}: {e}");
            return Refuse($"it can't be read ({e.GetType().Name}: {SafeText.OneLine(e.Message)})", "Check the plugin in xEdit or the Creation Kit; a damaged plugin isn't cleaned.");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            SfModCheck.Log.Write($"clean: {name}: {e}");
            return Refuse($"a file couldn't be read or written ({SafeText.OneLine(e.Message)})", "Close any program that has it open (xEdit, the Creation Kit) and try again.");
        }
        finally { run.Seconds = sw.Elapsed.TotalSeconds; }
    }

    internal const string OfficialSkip ="an official plugin; clean never changes those";

    /// <summary>The batch run (--plugins or --mo2 with --all; NOTES "(e)"): every active plugin of the load order, in
    /// load order, read from the load order's own path (an MO2 mod folder included). Official plugins are listed as
    /// skipped; an active plugin that didn't load is refused (a missing master, a damaged file) or skipped (its file
    /// isn't there). Masters are opened once per master list and shared (SharedMasters), so Starfield.esm is read once
    /// for most plugins. Each plugin that is cleaned gets report 8 from the same load order. A progress line goes to
    /// stderr. Exit: the worst of the plugins'.</summary>
    static int Batch(CleanArgs o, string version, TextWriter stdout, TextWriter stderr, Func<string, string?, int> stop)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var started = DateTime.Now;
        if (OpenLoadOrder(o, null, out var cant) is not { } opened) return stop($"the load order can't be used: {cant}", null);
        var (loadOrder, lo) = opened;
        var runs = new List<PluginRun>();
        string outDir;
        CleanInput input;
        bool outExisted;
        try
        {
            // the default output folder's name (pick and log, beyond step 4): all-<profile> for MO2, all-<file name> for a
            // Plugins.txt, in Documents\sf-mod-check cleaned\ with the date (a load order's plugins are the game's)
            var name = loadOrder.Mo2 is { } mo ? $"all-{mo.Profile}" : $"all-{System.IO.Path.GetFileNameWithoutExtension(o.PluginsTxt)}";
            name = string.Concat(name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            input = new CleanInput(CleanInputKind.LoadOrder, System.IO.Path.GetFullPath(loadOrder.Mo2?.Instance ?? o.PluginsTxt!), true) { Name = name };
            if (o.Out != null)
            {
                if (OutProblem(o.Out, o.Log) is { } op) return stop(op, null);
                outDir = System.IO.Path.GetFullPath(o.Out);
            }
            else outDir = DefaultOut(input, Documents(), DateTime.Now);
            outExisted = Directory.Exists(outDir);
            SfModCheck.Log.Write($"clean --all: load order {lo.OrderSource}, {lo.Plugins.Count} plugins loaded, output folder {outDir}{(o.Preview ? " (preview: only the reports are written)" : "")}");
            if (!o.Json) stderr.WriteLine(o.Preview ? $"preview: only the two reports are written, to {SafeText.OneLine(outDir)}" : $"output folder: {SafeText.OneLine(outDir)}");

            // what to go through: the loaded plugins in load order, then the active ones that didn't load
            var loaded = lo.Plugins.Select(p => p.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var notLoaded = loadOrder.Order().Listed.Where(n => !loaded.Contains(n) && !Checker.IsOfficial(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var toClean = lo.Plugins.Where(p => !Checker.IsOfficial(p.FileName)).ToList();
            var each = o.ForLoadOrder(loadOrder.DataDir, loadOrder.OverDirs);
            using var shared = new SharedMasters();
            int n = 0, total = toClean.Count + notLoaded.Count;
            foreach (var p in lo.Plugins)
            {
                if (Checker.IsOfficial(p.FileName)) { runs.Add(new PluginRun { Name = p.FileName, Result = "skipped", Reason = OfficialSkip }); continue; }
                stderr.WriteLine($"{++n} of {total}: {SafeText.OneLine(p.FileName)}");
                var run = One(each, p.Path, outDir, single: false, shared);
                GiveBack(lo, run);
                run.DropBytes();
                runs.Add(run);
                // memory after each plugin (B5 follow-up part 4): each plugin reads its masters again for the check
                // proof and leaves gigabytes of large arrays behind; with the load order and the master pool held open
                // the collector would let them pile up across plugins (up to 3 times a plugin's own peak in a
                // 157-plugin run), so a full collection runs here, and the log names what is still held and the working set
                var gcWatch = System.Diagnostics.Stopwatch.StartNew();
                GC.Collect(2, GCCollectionMode.Forced, blocking: true);
                SfModCheck.Log.Write($"clean: {run.Name} ({p.Path}): {run.Result}{(run.Reason != null ? ": " + run.Reason : "")} ({run.Seconds:F1} s; " +
                                     $"held after a collection {GC.GetTotalMemory(false) >> 20} MB ({gcWatch.Elapsed.TotalSeconds:F1} s), working set {Environment.WorkingSet >> 20} MB)");
            }
            foreach (var p in notLoaded)
            {
                stderr.WriteLine($"{++n} of {total}: {SafeText.OneLine(p)}");
                // LoadOrderSetup's problem for it: "<name>: listed but not found ...", "<name>: master X is missing or
                // inactive, plugin skipped", "<name>: cannot be read ..."
                var problem = lo.Problems.FirstOrDefault(x => x.StartsWith(p + ":", StringComparison.OrdinalIgnoreCase));
                var why = problem?[(p.Length + 1)..].Trim();
                var run = new PluginRun { Name = p };
                if (why == null || why.StartsWith("listed but not found", StringComparison.Ordinal))
                {
                    run.Result = "skipped";
                    run.Reason = "active in the load order, but its file isn't in the Data folder or the mod folders (the game doesn't load it either)";
                }
                else
                {
                    run.Result = "refused";
                    run.Reason = $"it didn't load: {why}";
                    run.Fix = why.Contains("master", StringComparison.Ordinal) ? "Install or turn on its master, or turn the plugin off." : "Check the plugin in xEdit or the Creation Kit; a damaged plugin isn't cleaned.";
                }
                runs.Add(run);
                SfModCheck.Log.Write($"clean: {p}: {run.Result}: {run.Reason}");
            }
        }
        finally { loadOrder.Dispose(); }
        // an output folder this run made and left empty (nothing kept) goes again
        try { if (!outExisted && Directory.Exists(outDir) && !Directory.EnumerateFileSystemEntries(outDir).Any()) Directory.Delete(outDir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SfModCheck.Log.Write($"clean: can't delete {outDir}: {e.Message}"); }

        SfModCheck.Log.Write($"clean --all: {sw.Elapsed.TotalSeconds:F0} s");
        return Finish(o, version, input, outDir, runs, lo.OrderSource, stdout, started);
    }

    /// <summary>The open masters of a batch run, shared between plugins with the same master list (and the same
    /// folders). A MasterSet opens exactly a plugin's masters and their own, so its state, and with it every fix and
    /// proof, depends only on that list: plugins with the same list get the same set, and plugins with another list
    /// another set (a set holding more plugins would let a non-master win in its link cache). The two most recent sets
    /// stay open; an older one is closed. Each master file is read once for the whole run (B5 follow-up part 4): the
    /// sets take their masters' open copies from one pool per folder list (DataFolder.MastersFrom), so a new set costs
    /// a load order and a link cache, not another read of Starfield.esm.</summary>
    internal sealed class SharedMasters : IDisposable
    {
        const int Keep = 2;
        readonly List<(string Key, MasterSet Set)> open = [];
        readonly Dictionary<string, MasterSet> pools = new(StringComparer.Ordinal);
        public int Opened { get; private set; }

        public MasterSet For(string pluginDir, IReadOnlyList<string> masterOnly, IEnumerable<string> masters)
        {
            var dirs = string.Join("\n", masterOnly.Append(pluginDir)).ToLowerInvariant();
            var key = dirs + "\n|\n" + string.Join("\n", masters).ToLowerInvariant();
            var i = open.FindIndex(x => x.Key == key);
            if (i >= 0)
            {
                var hit = open[i];
                open.RemoveAt(i);
                open.Add(hit);
                return hit.Set;
            }
            if (open.Count >= Keep) { open[0].Set.Dispose(); open.RemoveAt(0); }
            if (!pools.TryGetValue(dirs, out var pool)) pools[dirs] = pool = DataFolder.MastersFor(pluginDir, masterOnly);
            var set = DataFolder.MastersFrom(pool);
            open.Add((key, set));
            Opened++;
            return set;
        }

        public void Dispose()
        {
            foreach (var (_, s) in open) s.Dispose();
            open.Clear();
            SfModCheck.Log.Write($"clean --all: {Opened} master set(s) opened, {pools.Values.Sum(p => p.LoadOrder.Count)} master file(s) read");
            foreach (var p in pools.Values) p.Dispose();
            pools.Clear();
        }
    }

    /// <summary>Opens the load order of --plugins or --mo2 [--profile] (with --data when given) through LoadOrderInput, as
    /// conflict does; extra is a folder whose plugins win over Data's (the input's own folder, so the plugin as given is
    /// the one judged). Null with why when it can't be used (the details are printed to stderr by LoadOrderInput).</summary>
    static (LoadOrderInput Input, LoadOrderSetup Setup)? OpenLoadOrder(CleanArgs o, string? extra, out string cant)
    {
        var la = new List<string>();
        if (o.PluginsTxt != null) la.AddRange(["--plugins", o.PluginsTxt]);
        if (o.Mo2 != null) la.AddRange(["--mo2", o.Mo2]);
        if (o.Profile != null) la.AddRange(["--profile", o.Profile]);
        if (o.DataGiven) la.AddRange(["--data", o.DataDir]);
        if (extra != null) la.AddRange(["--extra-data", extra]);
        var a = la.ToArray();
        var input = new LoadOrderInput(command: "clean");
        for (int i = 0; i < a.Length; i++) input.TryOption(a, ref i, Usage);
        try
        {
            if (!input.Resolve(out cant)) { input.Dispose(); return null; }
            var setup = input.Build();
            SfModCheck.Log.Write($"clean: load order for what cleaning gives back: {setup.OrderSource}, {setup.Plugins.Count} plugins" +
                                 (setup.Problems.Count > 0 ? $"; problems: {string.Join("; ", setup.Problems)}" : "") +
                                 (setup.NotRead.Count > 0 ? $"; records not read in full: {string.Join("; ", setup.NotRead)}" : ""));
            return (input, setup);
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            input.Dispose();
            SfModCheck.Log.Write($"clean: load order: {e}");
            cant = $"{e.GetType().Name}: {SafeText.OneLine(e.Message)}";
            return null;
        }
    }

    /// <summary>Report 8 for one plugin's run, when it removed something and wasn't refused (a failed proof keeps
    /// nothing, so it gives nothing back either). A comparison that stops is noted, not fatal.</summary>
    static void GiveBack(LoadOrderSetup lo, PluginRun run)
    {
        if (run.Result is not ("cleaned" or "preview")) return;
        var removed = CleanReports.Removed(run.Itm, run.Noise, run.Restore);
        try { run.GivesBack = CleanReports.GivesBack(lo, run.Name, removed); }
        catch (Exception e) when (Fatal.Recoverable(e) && e is not MemoryLimitException)
        {
            SfModCheck.Log.Write($"clean: gives back: {run.Name}: {e}");
            run.GivesBack = new GivesBackReport { LoadOrder = lo.OrderSource, Problem = $"it couldn't be worked out ({e.GetType().Name}: {SafeText.OneLine(e.Message)})" };
        }
    }

    /// <summary>The refs and navmeshes fix 2 left deleted, less the navmeshes fix 6 then restored.</summary>
    static List<CleanSkip> UdrLeft(PluginRun r) => CleanReport.UdrLeft(r);

    static string Plural(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    /// <summary>The fixes' lines for one plugin (empty when it wasn't read that far).</summary>
    static IEnumerable<string> FixLines(PluginRun r)
    {
        if (r.Udr is { } u)
        {
            var skipped = UdrLeft(r);
            var types = u.Undeleted.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}");
            var left = skipped.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}");
            var persistent = u.Undeleted.Count(x => x.Persistent);
            yield return $"  deleted refs undeleted and disabled: {u.Undeleted.Count}{(u.Undeleted.Count > 0 ? $" ({string.Join(", ", types)}{(persistent > 0 ? $"; {persistent} persistent, their position kept" : "")})" : "")}" +
                         $"{(skipped.Count > 0 ? $"; left deleted: {skipped.Count} ({string.Join(", ", left)}), e.g. {SafeText.OneLine(skipped[0].FormKey)}: {SafeText.OneLine(skipped[0].Reason)}" : "")}";
            if (u.CellMoved.Count > 0 || u.CellKept.Count > 0)
                yield return $"  undeleted refs the plugin kept in another cell than their master version: {u.CellMoved.Count} moved into the master version's cell" +
                             (u.CellKept.Count > 0 ? $", {u.CellKept.Count} left where they are (the plugin doesn't hold that cell), e.g. {SafeText.OneLine(u.CellKept[0])}" : "");
        }
        if (r.Restore is { } rs)
        {
            static string Types(IEnumerable<CleanRestore> l) => string.Join(", ", l.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"));
            if (rs.Restored.Count > 0)
            {
                var used = rs.Restored.Where(x => x.Users > 0).ToList();
                yield return $"  deleted records restored (the master's version comes back): {rs.Restored.Count} ({Types(rs.Restored)})" +
                             (used.Count > 0 ? $"; {used.Count} used by other records, e.g. {SafeText.OneLine(used[0].FormKey)} by {SafeText.OneLine(used[0].UsedBy.FirstOrDefault() ?? "?")}" : "");
                var warned = rs.Restored.Where(x => x.Warning != null).ToList();
                if (warned.Count > 0)
                    yield return $"  WARNING: {warned.Count} of the restored navmeshes {(warned.Count == 1 ? "is" : "are")} in cells where the plugin adds its own navmesh, so both are there now (check those cells in the Creation Kit), e.g. {SafeText.OneLine(warned[0].FormKey)}";
            }
            if (rs.Skipped.Count > 0)
                yield return $"  deleted records left deleted: {rs.Skipped.Count} ({string.Join(", ", rs.Skipped.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"))}), e.g. {SafeText.OneLine(rs.Skipped[0].FormKey)}: {SafeText.OneLine(rs.Skipped[0].Reason)}";
            var navs = rs.Available.Where(x => x.Navmesh).ToList();
            var recs = rs.Available.Where(x => !x.Navmesh).ToList();
            if (recs.Count > 0) yield return $"  not changed: {recs.Count} deleted record{(recs.Count == 1 ? "" : "s")} ({Types(recs)}) the master still has; --restore-deleted brings {(recs.Count == 1 ? "it" : "them")} back (only if the mod didn't delete {(recs.Count == 1 ? "it" : "them")} on purpose)";
            if (navs.Count > 0) yield return $"  not changed: {Plural(navs.Count, "deleted navmesh", "deleted navmeshes")} the master still has; --restore-navmesh brings {(navs.Count == 1 ? "it" : "them")} back";
        }
        if (r.Noise is { } n)
        {
            static string Types(IEnumerable<CleanNoise> l) => string.Join(", ", l.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"));
            static string Diff(CleanNoise x) => $"{SafeText.OneLine(x.FormKey)}{(x.EditorId is { Length: > 0 } e ? $" ({SafeText.OneLine(e)})" : "")}: {x.Field} off by {x.Largest.ToString("G3", CultureInfo.InvariantCulture)}";
            const int show = 5;
            if (n.Removed.Count > 0)
            {
                yield return $"  near-ITMs removed (position or rotation off by under {SfModCheck.Clean.NoiseThreshold.ToString(CultureInfo.InvariantCulture)}; the master's version wins again): {n.Removed.Count} ({Types(n.Removed)})";
                foreach (var x in n.Removed.Take(show)) yield return $"    {Diff(x)}";
                if (n.Removed.Count > show) yield return $"    and {n.Removed.Count - show} more (the log lists each)";
            }
            if (n.Available.Count > 0)
                yield return $"  not changed: {Plural(n.Available.Count, "near-ITM", "near-ITMs")} ({Types(n.Available)}) whose position or rotation is off by under {SfModCheck.Clean.NoiseThreshold.ToString(CultureInfo.InvariantCulture)} from the master; --remove-noise removes {(n.Available.Count == 1 ? "it" : "them")}, e.g. {Diff(n.Available[0])}";
        }
        if (r.Itm is { } i)
        {
            var types = i.Removed.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}");
            yield return $"  ITMs removed: {i.Removed.Count}{(i.Removed.Count > 0 ? $" ({string.Join(", ", types)}) in {Plural(i.Passes, "pass", "passes")}" : "")}" +
                         $"{(i.MoreRemain ? $"; more remain after the cap of {SfModCheck.Clean.Cap} passes (run clean again on the result)" : "")}" +
                         $"{(i.Unplaced.Count > 0 ? $"; {i.Unplaced.Count} left in (stored twice, or not found in the file)" : "")}";
        }
        if (r.Itm is { Unreadable.Count: > 0 } ui) yield return $"  {UnreadableText(ui.Unreadable)}";
        if (r.Itm is { Partly.Count: > 0 } pi) yield return $"  {PartlyText(pi.Partly)}";
        if (r.Masters is { } m)
        {
            yield return $"  masters dropped: {(m.Dropped.Count == 0 ? "none" : string.Join(", ", m.Dropped.Select(SafeText.OneLine)))}";
            foreach (var (master, why) in m.Undone) yield return $"  master kept: {SafeText.OneLine(master)}: {why}";
        }
        if (r.Header is { } h)
        {
            var parts = new List<string>();
            if (h.CountBefore != h.CountAfter) parts.Add($"record count {h.CountBefore} -> {h.CountAfter}");
            if (h.NextBefore != h.NextAfter) parts.Add($"next object ID {h.NextBefore:X8} -> {h.NextAfter:X8}");
            if (h.OnamRemoved.Count > 0) parts.Add($"{Plural(h.OnamRemoved.Count, "ONAM entry", "ONAM entries")} removed");
            if (h.TnamRemoved > 0) parts.Add($"{Plural(h.TnamRemoved, "TNAM entry", "TNAM entries")} removed");
            if (r.Udr is { OnamAdded.Count: > 0 } ua) parts.Add($"{Plural(ua.OnamAdded.Count, "ONAM entry", "ONAM entries")} added (undeleted temporary refs)");
            yield return $"  header: {(parts.Count == 0 ? "unchanged" : string.Join("; ", parts))}";
        }
        foreach (var l in ReportLines(r)) yield return l;
        if (r.Proof != null)
            foreach (var p in r.Proof.Proof) yield return $"  proof {p.Name}: {(p.Passed ? "passed" : "FAILED")}: {SafeText.OneLine(p.Reason)}";
    }

    /// <summary>The line for the records Mutagen can't read (Clean.FindUnreadable): how many, by type, the first
    /// with what Mutagen said, and what that means.</summary>
    static string UnreadableText(List<UnreadableRecord> u) =>
        $"not checked: {Plural(u.Count, "record", "records")} ({string.Join(", ", u.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"))}) " +
        $"Mutagen can't read, left exactly as {(u.Count == 1 ? "it is" : "they are")} (not checked for ITMs, and no master is dropped while {(u.Count == 1 ? "it is" : "they are")} there), e.g. {SafeText.OneLine(u[0].FormKey)}" +
        $"{(u[0].EditorId is { Length: > 0 } e ? $" ({SafeText.OneLine(e)})" : "")}: {SafeText.OneLine(u[0].Why)}" +
        $"{(u.Count > 1 ? " (--json lists each)" : "")}";

    /// <summary>The line for the records Mutagen can't read in full (Clean.PartlyReadIn, 0.36.0).</summary>
    static string PartlyText(List<PartlyRead> u) =>
        $"read in part: {Plural(u.Count, "record", "records")} ({string.Join(", ", u.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"))}) " +
        $"with a field Mutagen can't read, kept in the plugin, e.g. {SafeText.OneLine(u[0].FormKey.ToString())}" +
        $"{(u[0].EditorId is { Length: > 0 } e ? $" ({SafeText.OneLine(e)})" : "")}: {u[0].Fields}: {u[0].Why}{(u.Count > 1 ? " (--json lists each)" : "")}";

    /// <summary>Reports 8 to 10 and the recommendations for one plugin (B5).</summary>
    static IEnumerable<string> ReportLines(PluginRun r)
    {
        const int show = 5;
        static string Rec(string fk, string? eid) => $"{SafeText.OneLine(fk)}{(eid is { Length: > 0 } e ? $" ({SafeText.OneLine(e)})" : "")}";
        if (r.GivesBack is { } g)
        {
            if (g.Problem != null) yield return $"  what cleaning gives back: not known: {SafeText.OneLine(g.Problem)}";
            if (!g.Active) yield return $"  what cleaning gives back: nothing in this load order, where {SafeText.OneLine(r.Name)} isn't active";
            else if (g.Items.Count == 0)
                yield return $"  what cleaning gives back: no other mod's change was being undone{(g.LaterWins > 0 ? $" ({g.LaterWins} of the removed records are overridden by a later plugin anyway)" : "")}";
            else
            {
                var recs = g.Items.Select(x => x.FormKey).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                var by = g.Items.GroupBy(x => x.Plugin, StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x.Count()).ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(x => $"{SafeText.OneLine(x.Key)} ({x.Count()})");
                yield return $"  what cleaning gives back: {Plural(recs, "record", "records")} the plugin was undoing now show the earlier mod's change again: {string.Join(", ", by)}";
                foreach (var x in g.Items.Take(show))
                    yield return $"    {Rec(x.FormKey, x.EditorId)}, {x.Removed}: {SafeText.OneLine(x.Plugin)}'s {(x.Fields.Count > 0 ? string.Join(", ", x.Fields.Take(4).Select(SafeText.OneLine)) + (x.Fields.Count > 4 ? " and more" : "") : "version")} wins again{(x.Note != null ? $" ({SafeText.OneLine(x.Note)})" : "")}";
                if (g.Items.Count > show) yield return $"    and {g.Items.Count - show} more (--json lists each)";
            }
        }
        if (r.Noise is { Moved.Count: > 0 } n)
        {
            yield return $"  accidental edits? {Plural(n.Moved.Count, "placed ref", "placed refs")} only moved or turned from the master, by {SfModCheck.Clean.NoiseThreshold.ToString(CultureInfo.InvariantCulture)} or more (left as they are; a drag in the Creation Kit is the usual cause, so the author may want to look):";
            foreach (var x in n.Moved.Take(show)) yield return $"    {Rec(x.FormKey, x.EditorId)}: {x.Field} off by {x.Largest.ToString("G3", CultureInfo.InvariantCulture)}";
            if (n.Moved.Count > show) yield return $"    and {n.Moved.Count - show} more (--json lists each)";
        }
        if (r.Light is { Verdict: not ("light" or "medium") } l) yield return $"  light slot: {l.Text}";
        foreach (var x in r.Recommended.Where(x => x.Recommended || x.Option != "--restore-deleted"))   // the "not changed" line already says what --restore-deleted would do
            yield return $"  {(x.Recommended ? "recommended" : "not recommended")}: {x.Option}: {SafeText.OneLine(x.Why)}";
    }

    /// <summary>The console summary: each plugin with its fixes, proofs and ending, then one RESULT line.</summary>
    public static string Text(CleanReport report)
    {
        var (version, input, outDir, preview, anyKept, runs, loadOrder) = (report.Version, report.Input, report.OutDir, report.Preview, report.AnyKept, report.Runs, report.LoadOrder);
        var sb = new System.Text.StringBuilder();
        bool batch = input.Kind == CleanInputKind.LoadOrder;
        if (batch)
        {
            // a load order: one line for the official plugins, and one line for each plugin with nothing to clean
            sb.AppendLine($"sf-mod-check {version} clean --all: {SafeText.OneLine(loadOrder ?? input.Path)}{(preview ? ", preview" : "")}");
            var official = runs.Where(r => r.Reason == OfficialSkip).Select(r => SafeText.OneLine(r.Name)).ToList();
            if (official.Count > 0)
                sb.AppendLine($"official plugins skipped (clean never changes those): {official.Count} ({string.Join(", ", official.Take(5))}{(official.Count > 5 ? " and more" : "")})");
        }
        else sb.AppendLine($"sf-mod-check {version} clean: {SafeText.OneLine(System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(input.Path)))} ({input.Kind.ToString().ToLowerInvariant()}){(preview ? ", preview" : "")}");
        foreach (var r in runs)
        {
            if (batch && r.Reason == OfficialSkip) continue;
            if (batch && r.Result == "already clean")
            {
                sb.AppendLine($"{SafeText.OneLine(r.Name)}: already clean{(r.Reason != null ? $" ({r.Reason})" : "")}, not written");
                foreach (var l in ReportLines(r)) sb.AppendLine(l);
                continue;
            }
            sb.AppendLine($"{SafeText.OneLine(r.Name)}:");
            foreach (var l in FixLines(r)) sb.AppendLine(l);
            if (r.Previous != null && r.Result is "cleaned" or "preview") sb.AppendLine($"  note: {r.Previous}");
            sb.AppendLine(r.Result switch
            {
                "cleaned" => $"  kept {SafeText.OneLine(r.KeptAt!)} ({r.Seconds:F1} s){(r.ReceiptProblem == null ? $", receipt {System.IO.Path.GetFileName(r.KeptAt!)}{CleanReceipt.Suffix}" : $", NO RECEIPT ({r.ReceiptProblem})")}",
                "already clean" => $"  already clean: nothing to fix{(r.Reason != null ? $" ({r.Reason})" : "")}, not written",
                "preview" => $"  preview: every proof passed, not written ({r.Seconds:F1} s)",
                "not kept" => $"  NOT KEPT: {r.Reason}",
                "skipped" => $"  skipped: {r.Reason}",
                _ => $"  REFUSED: {r.Reason}{(r.Fix != null ? " " + r.Fix : "")}",
            });
        }
        int Count(string result) => runs.Count(r => r.Result == result);
        var counts = new List<string>();
        if (Count("cleaned") > 0) counts.Add($"{Count("cleaned")} cleaned");
        if (Count("preview") > 0) counts.Add($"{Count("preview")} would be cleaned");
        if (Count("already clean") > 0) counts.Add($"{Count("already clean")} already clean");
        if (Count("not kept") > 0) counts.Add($"{Count("not kept")} not kept (a proof failed)");
        if (Count("refused") > 0) counts.Add($"{Count("refused")} refused");
        if (Count("skipped") > 0) counts.Add($"{Count("skipped")} skipped");
        var verdict = runs.Count > 0 && Count("refused") == runs.Count ? "CANNOT CLEAN" : Count("refused") > 0 ? "NOT ALL CLEANED" : Count("not kept") > 0 ? "PROOF FAILED" : preview ? "PREVIEW" : Count("cleaned") > 0 ? "CLEANED" : "ALREADY CLEAN";
        // the reports (B6): where they are, or in a preview where they would go
        if (report.MdPath != null) sb.AppendLine($"report: {SafeText.OneLine(report.HtmlPath)} (and {CleanReport.MdName} beside it){(preview ? "; a preview writes only the reports, no plugin and no receipt" : "")}");
        else if (report.WriteProblem != null) sb.AppendLine($"reports: NOT WRITTEN: {report.WriteProblem}");
        var where = preview ? (report.MdPath != null ? $"only the reports written, in {SafeText.OneLine(outDir)}" : "nothing written") : anyKept ? $"output folder: {SafeText.OneLine(outDir)}" : report.MdPath != null ? $"only the reports written, in {SafeText.OneLine(outDir)}" : "nothing written";
        sb.AppendLine($"RESULT: {verdict} ({string.Join(", ", counts)}; {where})");
        return sb.ToString();
    }
}
