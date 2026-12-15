// `sf-mod-check clean` (0.34.0), plan step B2: the command line, the inputs and the output folder. Design: NOTES.md
// "## 0.34.0 (unreleased): clean (2026-12-14)" > "### Design" > "(e) The CLI".
//   sf-mod-check clean <plugin | mod archive | folder> [--out <folder>] [--preview] [--data <Data folder>]
//                      [--masters-dir <folder>]... [--json] [--quiet] [--verbose | --log <file>]
//   sf-mod-check clean --plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>] --all [...]
// Exit 0 = every plugin cleaned and kept, or nothing to clean; 1 = a proof failed for at least one plugin; 2 = refused
// or couldn't run. This file holds the arguments, the input kinds, the output folder rules and the run (each plugin:
// fixes 1, 3 and 4 in order, then the proofs, kept only when they pass); the fixes are in Clean.cs, the proofs in
// CleanProof.cs. Fix 2 (undelete) and the reports come in later steps.
using System.Globalization;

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
    public bool Json, Quiet, Verbose;
    public string? Log;
    public bool Batch => PluginsTxt != null || Mo2 != null;
}

/// <summary>What the input is: one plugin (a path, or a bare name found in the Data folder), a mod archive or a folder.</summary>
public enum CleanInputKind { Plugin, Archive, Folder }

/// <summary>The input as resolved: its kind, its full path, and whether it is inside the game's Data folder (any folder
/// above it holds Starfield.esm, or a bare name was found in Data), which decides the default output folder.</summary>
public sealed record CleanInput(CleanInputKind Kind, string Path, bool InData);

public static class CleanCommand
{
    public const string Usage =
        "usage: sf-mod-check clean <plugin | mod archive | folder> [--out <folder>] [--preview]\n" +
        "                          [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "       sf-mod-check clean --plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>] --all [...]\n" +
        "  Cleans a plugin the way xEdit's Quick Auto Clean does, into a NEW folder: overrides identical to their master\n" +
        "  (ITMs) are removed, deleted references are undeleted and disabled, unused masters are dropped and the header's\n" +
        "  counts are set right. The plugin itself is never changed, and nothing is ever written in the game's Data folder.\n" +
        "  Each cleaned plugin is kept only when its proofs pass (diff, gap and check).\n" +
        "  <plugin>       an .esm, .esp or .esl file, or a bare plugin name found in the Data folder\n" +
        "  <mod archive>  a .zip, .7z or .rar: the output copies its layout, with the cleaned plugins in place\n" +
        "  <folder>       every plugin in the folder (not its subfolders)\n" +
        "  --out          the output folder; it must be new or empty and not inside the game's folder. Default: beside the\n" +
        "                 input (<name>-cleaned), or for an input in the Data folder Documents\\sf-mod-check cleaned\\<name>-<date>.\n" +
        "                 A default folder that exists gets -2, -3 and so on; nothing is overwritten.\n" +
        "  --preview      run everything, proofs included, but write only the reports\n" +
        "  --plugins, --mo2 [--profile] with --all: clean every active plugin that isn't official and has something to fix\n" +
        "  --data         the game's Data folder, for the masters (default: Steam's usual folder)\n" +
        "  --masters-dir  look for masters here first (default: the plugin's own folder), then in the Data folder\n" +
        "  --json         print one JSON object\n" +
        "  --quiet        leave out the tool's name and version line\n" +
        "  --verbose      also print the log to stderr\n" +
        "  --log <file>   write that log to a file, for a bug report\n" +
        "Exit 0 = cleaned and kept (or nothing to clean), 1 = a proof failed for a plugin (it isn't written), 2 = refused or could not run.";

    public const string Example = "sf-mod-check clean MyMod.esm";

    /// <summary>The arguments, or null with an error text (exit 2), or null with help set.</summary>
    public static CleanArgs? Parse(string[] a, out string? error, out bool help)
    {
        error = null; help = false;
        var o = new CleanArgs();
        for (int i = 0; i < a.Length; i++)
        {
            string? Value() =>
                i + 1 < a.Length && !a[i + 1].StartsWith("--") && a[i + 1].Trim().Length > 0 ? a[++i] : null;
            string Needs(string what, string example) =>
                $"{a[i]} needs {what} after it{(i + 1 < a.Length && a[i + 1].Trim().Length == 0 ? " (it was given an empty value)" : "")}, for example: {a[i]} {example}";
            string? Once(string? have, string name) => have != null ? $"give {name} once." : null;
            switch (a[i])
            {
                case "--out":
                    if (Once(o.Out, "--out") is { } e1) { error = e1; return null; }
                    if (Value() is not { } of) { error = Needs("the output folder", "D:\\Modding\\Cleaned"); return null; }
                    o.Out = of; break;
                case "--preview": o.Preview = true; break;
                case "--data":
                    if (Value() is not { } d) { error = Needs("the game's Data folder", Cli.Example("--data")); return null; }
                    o.DataDir = d; o.DataGiven = true; break;
                case "--masters-dir":
                    if (Value() is not { } md) { error = Needs("a folder", Cli.Example("--masters-dir")); return null; }
                    o.MastersDirs.Add(md); break;
                case "--plugins":
                    if (Once(o.PluginsTxt, "--plugins") is { } e2) { error = e2; return null; }
                    if (Value() is not { } pt) { error = Needs("the Plugins.txt file", Cli.Example("--plugins")); return null; }
                    o.PluginsTxt = pt; break;
                case "--mo2":
                    if (Once(o.Mo2, "--mo2") is { } e3) { error = e3; return null; }
                    if (Value() is not { } mo) { error = Needs("the Mod Organizer 2 folder", "D:\\Modding\\MO2"); return null; }
                    o.Mo2 = mo; break;
                case "--profile":
                    if (Once(o.Profile, "--profile") is { } e4) { error = e4; return null; }
                    if (Value() is not { } pr) { error = Needs("the MO2 profile's name", "Default"); return null; }
                    o.Profile = pr; break;
                case "--all": o.All = true; break;
                case "--log":
                    if (Value() is not { } lf) { error = Needs("a file name", "clean-log.txt"); return null; }
                    o.Log = lf; break;
                case "--json": o.Json = true; break;
                case "--quiet": o.Quiet = true; break;
                case "--verbose": o.Verbose = true; break;
                case "-h": case "--help": help = true; return null;
                default:
                    if (a[i].StartsWith("--")) { error = $"unknown option {SafeText.OneLine(a[i])}"; return null; }
                    if (a[i].Trim().Length == 0) { error = $"the input is empty: give a plugin, a mod archive or a folder, for example: {Example}"; return null; }
                    if (o.Input != null)
                    {
                        error = $"clean takes one plugin, archive or folder per run: got {SafeText.OneLine(o.Input)} and {SafeText.OneLine(a[i])}. A path with spaces needs quotes around it; for several plugins give their folder.";
                        return null;
                    }
                    o.Input = a[i];
                    break;
            }
        }
        if (o.PluginsTxt != null && o.Mo2 != null) { error = "give --plugins or --mo2, not both."; return null; }
        if (o.Profile != null && o.Mo2 == null) { error = "--profile belongs to --mo2: give the MO2 folder with --mo2."; return null; }
        if (o.Batch)
        {
            if (o.Input != null) { error = $"give a plugin, archive or folder, or --plugins/--mo2 with --all, not both (got {SafeText.OneLine(o.Input)})."; return null; }
            if (!o.All) { error = $"{(o.PluginsTxt != null ? "--plugins" : "--mo2")} cleans a whole load order, so it needs --all to say so: every active plugin that isn't official and has something to fix."; return null; }
        }
        else
        {
            if (o.All) { error = "--all needs a load order: give --plugins <Plugins.txt> or --mo2 <MO2 folder> with it."; return null; }
            if (o.Input == null) { error = $"give the plugin, mod archive or folder to clean, for example: {Example}"; return null; }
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
        var name = input.Kind == CleanInputKind.Folder
            ? System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(input.Path))
            : System.IO.Path.GetFileNameWithoutExtension(input.Path);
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
    /// Starfield.esm (nothing is ever written under Data).</summary>
    public static string? OutProblem(string outPath)
    {
        string full;
        try { full = System.IO.Path.GetFullPath(outPath); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"can't use --out \"{SafeText.OneLine(outPath)}\": {e.Message}";
        }
        var shown = SafeText.OneLine(full);
        if (File.Exists(full)) return $"can't use --out {shown}: that is a file. Give a new or empty folder.";
        if (InsideGameData(full)) return $"won't write to {shown}: it is inside the game's folder (a folder above it holds Starfield.esm). Give a folder outside the game, for example D:\\Modding\\Cleaned.";
        if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any()) return $"won't write to {shown}: that folder isn't empty, and clean never overwrites. Give a new or empty folder.";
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
            if (o.Batch) return Stop("clean --all on a load order isn't built yet in this version.");
            if (Resolve(o.Input!, o.DataDir, out var why, out var fix) is not { } input) return Stop(why!, fix);
            if (input.Kind == CleanInputKind.Plugin && Checker.IsOfficial(System.IO.Path.GetFileName(input.Path)))
                return Stop($"{SafeText.OneLine(System.IO.Path.GetFileName(input.Path))} is an official plugin, and clean never changes those.", "Give a mod's plugin.");
            string outDir;
            if (o.Out != null)
            {
                if (OutProblem(o.Out) is { } op) return Stop(op);
                outDir = System.IO.Path.GetFullPath(o.Out);
            }
            else outDir = DefaultOut(input, Documents(), DateTime.Now);
            SfModCheck.Log.Write($"clean: input {input.Path} ({input.Kind}{(input.InData ? ", in the Data folder" : "")}), output folder {outDir}{(o.Preview ? " (preview: nothing is written)" : "")}");
            if (!o.Json) stderr.WriteLine(o.Preview ? $"preview: nothing is written (the output folder would be {SafeText.OneLine(outDir)})" : $"output folder: {SafeText.OneLine(outDir)}");
            return Clean(o, input, outDir, version, stdout, stderr, Stop);
        }
        finally { SfModCheck.Log.Close(); }
    }

    /// <summary>One plugin's run: what the fixes did, the proofs, and how it ended.</summary>
    public sealed class PluginRun
    {
        public required string Name;
        /// <summary>cleaned (kept), already clean, not kept (a proof failed), preview (proofs passed, nothing written),
        /// refused (it couldn't be cleaned) or skipped (an official plugin in a folder or archive).</summary>
        public string Result = "";
        public string? Reason, Fix;
        public string? KeptAt;
        public UdrFix? Udr;
        public ItmPasses? Itm;
        public MasterFix? Masters;
        public HeaderFix? Header;
        public CleanProofOutcome? Proof;
        public double Seconds;
        /// <summary>0 cleaned, already clean, preview or skipped; 1 a proof failed; 2 refused.</summary>
        public int Exit => Result switch { "not kept" => 1, "refused" => 2, _ => 0 };
    }

    /// <summary>The run itself (NOTES "(e)" and "(f)" > "Fix order"): each plugin of the input gets fixes 1, 3 and 4 in
    /// order, then the proofs, and is written to the output folder only when they pass. Exit 0, 1 or 2, the worst of
    /// the plugins'.</summary>
    static int Clean(CleanArgs o, CleanInput input, string outDir, string version, TextWriter stdout, TextWriter stderr, Func<string, string?, int> stop)
    {
        var runs = new List<PluginRun>();
        bool outExisted = Directory.Exists(outDir);
        string? unpackDir = null;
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

            foreach (var (path, folder) in plugins)
            {
                var run = One(o, path, folder, input.Kind == CleanInputKind.Plugin);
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
            if (unpackDir != null)
                try { Directory.Delete(unpackDir, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SfModCheck.Log.Write($"clean: can't delete {unpackDir}: {e.Message}"); }
            // an output folder this run made and left empty (nothing kept) goes again
            try { if (!outExisted && Directory.Exists(outDir) && !Directory.EnumerateFileSystemEntries(outDir).Any()) Directory.Delete(outDir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SfModCheck.Log.Write($"clean: can't delete {outDir}: {e.Message}"); }
        }

        int exit = runs.Count == 0 ? 0 : runs.Max(r => r.Exit);
        bool anyKept = runs.Any(r => r.KeptAt != null);
        SfModCheck.Log.Write($"clean: exit code {exit}");
        stdout.Write(o.Json ? Json(version, input, outDir, o.Preview, anyKept, exit, runs) : Text(version, input, outDir, o.Preview, anyKept, runs));
        return exit;
    }

    /// <summary>One plugin: refusals, the masters, fixes 1, 3 and 4, the proofs, and keeping it at folder\name.</summary>
    static PluginRun One(CleanArgs o, string path, string folder, bool single)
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
            var bytes = File.ReadAllBytes(readFrom);
            List<string> masterNames;
            try { masterNames = PluginEdit.Layout(bytes).Masters; }
            catch (EditRefusedException e) { return Refuse($"it is damaged: {SafeText.OneLine(e.Reason)}", SafeText.OneLine(e.Fix)); }

            var masterOnly = o.MastersDirs.Count > 0 ? o.MastersDirs.Select(System.IO.Path.GetFullPath).ToList() : [System.IO.Path.GetDirectoryName(readFrom)!];
            using var set = DataFolder.MastersFor(pluginDir, masterOnly);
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

            // the fixes in order (NOTES "(f)" Fix order): deleted refs undeleted (so they aren't ITM candidates), ITMs,
            // masters left unused, the header
            var udr = SfModCheck.Clean.UndeleteRefs(bytes, name, set);
            var itm = SfModCheck.Clean.RemoveItms(udr.Output, name, set);
            var mast = SfModCheck.Clean.DropUnusedMasters(itm.Output, name, set);
            var head = SfModCheck.Clean.FixHeader(bytes, mast.Output, name, set);
            run.Udr = udr; run.Itm = itm; run.Masters = mast; run.Header = head;
            if (udr.Undeleted.Count == 0 && itm.Removed.Count == 0 && mast.Dropped.Count == 0 && !head.Changed)
            {
                run.Result = "already clean";
                run.Reason = itm.MoreRemain || itm.Unplaced.Count > 0 || udr.Skipped.Count > 0 ? "nothing the fixes can change" : null;
                return run;
            }
            var claims = CleanProof.Claims(readFrom, itm, mast, set, udr);
            var keepAt = o.Preview ? null : System.IO.Path.Combine(folder, name);
            try { run.Proof = CleanProof.Prove(readFrom, head.Output, claims, dataDir, o.MastersDirs, own, keepAt); }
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

    static string Plural(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    /// <summary>The fixes' lines for one plugin (empty when it wasn't read that far).</summary>
    static IEnumerable<string> FixLines(PluginRun r)
    {
        if (r.Udr is { } u)
        {
            var types = u.Undeleted.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}");
            var left = u.Skipped.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}");
            var persistent = u.Undeleted.Count(x => x.Persistent);
            yield return $"  deleted refs undeleted and disabled: {u.Undeleted.Count}{(u.Undeleted.Count > 0 ? $" ({string.Join(", ", types)}{(persistent > 0 ? $"; {persistent} persistent, their position kept" : "")})" : "")}" +
                         $"{(u.Skipped.Count > 0 ? $"; left deleted: {u.Skipped.Count} ({string.Join(", ", left)}), e.g. {SafeText.OneLine(u.Skipped[0].FormKey)}: {SafeText.OneLine(u.Skipped[0].Reason)}" : "")}";
        }
        if (r.Itm is { } i)
        {
            var types = i.Removed.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}");
            yield return $"  ITMs removed: {i.Removed.Count}{(i.Removed.Count > 0 ? $" ({string.Join(", ", types)}) in {Plural(i.Passes, "pass", "passes")}" : "")}" +
                         $"{(i.MoreRemain ? $"; more remain after the cap of {SfModCheck.Clean.Cap} passes (run clean again on the result)" : "")}" +
                         $"{(i.Unplaced.Count > 0 ? $"; {i.Unplaced.Count} left in (stored twice, or not found in the file)" : "")}";
        }
        if (r.Masters is { } m)
            yield return $"  masters dropped: {(m.Dropped.Count == 0 ? "none" : string.Join(", ", m.Dropped.Select(SafeText.OneLine)))}";
        if (r.Header is { } h)
        {
            var parts = new List<string>();
            if (h.CountBefore != h.CountAfter) parts.Add($"record count {h.CountBefore} -> {h.CountAfter}");
            if (h.NextBefore != h.NextAfter) parts.Add($"next object ID {h.NextBefore:X8} -> {h.NextAfter:X8}");
            if (h.OnamRemoved.Count > 0) parts.Add($"{Plural(h.OnamRemoved.Count, "ONAM entry", "ONAM entries")} removed");
            if (r.Udr is { OnamAdded.Count: > 0 } ua) parts.Add($"{Plural(ua.OnamAdded.Count, "ONAM entry", "ONAM entries")} added (undeleted temporary refs)");
            yield return $"  header: {(parts.Count == 0 ? "unchanged" : string.Join("; ", parts))}";
        }
        if (r.Proof != null)
            foreach (var p in r.Proof.Proof) yield return $"  proof {p.Name}: {(p.Passed ? "passed" : "FAILED")}: {SafeText.OneLine(p.Reason)}";
    }

    /// <summary>The console summary: each plugin with its fixes, proofs and ending, then one RESULT line.</summary>
    public static string Text(string version, CleanInput input, string outDir, bool preview, bool anyKept, List<PluginRun> runs)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"sf-mod-check {version} clean: {SafeText.OneLine(System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(input.Path)))} ({input.Kind.ToString().ToLowerInvariant()}){(preview ? ", preview" : "")}");
        foreach (var r in runs)
        {
            sb.AppendLine($"{SafeText.OneLine(r.Name)}:");
            foreach (var l in FixLines(r)) sb.AppendLine(l);
            sb.AppendLine(r.Result switch
            {
                "cleaned" => $"  kept {SafeText.OneLine(r.KeptAt!)} ({r.Seconds:F1} s)",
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
        var where = preview ? "nothing written" : anyKept ? $"output folder: {SafeText.OneLine(outDir)}" : "nothing written";
        sb.AppendLine($"RESULT: {verdict} ({string.Join(", ", counts)}; {where})");
        return sb.ToString();
    }

    /// <summary>A minimal JSON summary (the full report model, CleanRun, comes with the reports).</summary>
    public static string Json(string version, CleanInput input, string outDir, bool preview, bool anyKept, int exit, List<PluginRun> runs) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            tool = "sf-mod-check",
            version,
            command = "clean",
            input = input.Path,
            kind = input.Kind.ToString().ToLowerInvariant(),
            @out = anyKept ? outDir : null,
            preview,
            exitCode = exit,
            plugins = runs.Select(r => new
            {
                name = r.Name,
                result = r.Result,
                reason = r.Reason,
                fix = r.Fix,
                keptAt = r.KeptAt,
                seconds = Math.Round(r.Seconds, 1),
                udr = r.Udr is { } u ? new { undeleted = u.Undeleted.Count, persistent = u.Undeleted.Count(x => x.Persistent), leftDeleted = u.Skipped.Count, onamAdded = u.OnamAdded.Count, byType = u.Undeleted.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()) } : null,
                itm = r.Itm is { } i ? new { removed = i.Removed.Count, passes = i.Passes, moreRemain = i.MoreRemain, leftIn = i.Unplaced.Count, byType = i.Removed.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()) } : null,
                mastersDropped = r.Masters?.Dropped,
                header = r.Header is { } h ? new { hedrBefore = h.CountBefore, hedrAfter = h.CountAfter, nextIdBefore = h.NextBefore, nextIdAfter = h.NextAfter, onamRemoved = h.OnamRemoved.Count } : null,
                proofs = r.Proof?.Proof.Select(p => new { name = p.Name, passed = p.Passed, reason = p.Reason }),
            }),
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n";
}
