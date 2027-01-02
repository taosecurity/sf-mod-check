// sf-mod-check patch (0.9.0): builds a local conflict patch for a load order, with no AI and no hand editing.
// It runs the same analysis as `conflict`, then writes one light plugin that loads last and, for every record with a
// lost change:
//   - starts from the record as the game uses it today (each field from the last plugin that supplies it, so partial
//     forms are filled in), written as a full record;
//   - copies every Forwardable field forward from the plugin that lost it (the winner didn't change that field, so
//     nothing the winner meant is undone);
//   - for Choice fields (both plugins changed it) keeps the winner's value unless --pick names another plugin.
// Since 0.13.0 a field --pick works on any field: it keeps the named plugin's value where a change would be forwarded,
// and on a record with no lost change it adds the record as the game uses it today with that one field picked.
// Cells, worldspaces, placed objects and navmeshes are built since 0.13.0 (each record itself only; a placed object's or
// navmesh's cell and an exterior cell's worldspace come along as the game uses them today). The records inside quests or
// dialogue topics are not built in this version: the report lists them to be done by hand. Nor is the navmesh info map (NAVI), whose copies
// each list only one plugin's navmeshes. Records that end up equal to today's winner are
// left out (no ITMs). It reads plugins and writes only its output folder: never the Data folder, never Plugins.txt.
//   sf-mod-check patch [--plugins <Plugins.txt>] [--data <Data folder>] [--extra-data <folder>] [--out <folder>]
//                      [--name <Patch.esm>] [--only <a.esm>[,<b.esm>...]]... [--pick <FormKey>[:<Field>]=<plugin>]...
//                      [--choices <file>] [--include-official] [--max-memory <GB>] [--quiet] [--verbose] [--log <file>]
// --choices (0.41.0) reads such picks from a file, and records to leave out of the patch (PatchChoices.cs). What the run decided for
// each field is written as data too (PatchDecisions.cs).
// --include-official (0.10.0, off by default) also restores changes one official plugin loses to another.
// Exit 0 = patch written (or nothing to patch), 1 = reading it back found a difference, so nothing was written (0.37.1),
// 2 = could not run, or (0.36.1) the patch is good but left out records to do by hand or couldn't compare every plugin in
// full, 3 = stopped at --max-memory.
// Every run ends with one RESULT line.
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Impact = SfModCheck.Conflict.Impact;

namespace SfModCheck;

public static class PatchCommand
{
    public const string Usage =
        "usage: sf-mod-check patch [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]] [--data <Data folder>]\n" +
        "                          [--extra-data <folder>] [--out <folder>]\n" +
        "                          [--name <Patch.esm>] [--only <a.esm>[,<b.esm>...]]... [--pick <FormKey>[:<Field>]=<plugin>]...\n" +
        "                          [--choices <file>] [--include-official] [--max-memory <GB>] [--quiet] [--verbose] [--log <file>]\n" +
        LoadOrderInput.VortexUsage +
        "       sf-mod-check patch check <patch.esm> [...]   (is a patch still up to date? sf-mod-check patch check --help)\n" +
        "  --pick  take one plugin's value, for a record's choices or for one field.\n" +
        "          " + PicksAgree;

    /// <summary>What the help says about two --pick options (0.42.0).</summary>
    const string PicksAgree = "Two for the same field, or two for the same whole record, must name the same plugin, or the run stops.";

    public const string DefaultName = "ConflictPatch.esm";

    public static readonly CommandSpec Spec = new("patch", "Build a conflict patch for a load order.")
    {
        Help = "Writes one light plugin that loads last and brings back the changes that the load order throws away. Where two plugins " +
               "changed the same field, it keeps the winner's value unless --pick names the other. It writes only its output folder.",
        Options =
        [
            ..LoadOrderInput.Options(),
            new("--out", "The folder for the patch and its report. Without it, sf-mod-check-patch in the current folder. The Data folder and " +
                         "the other plugin folders are refused.", Accepts.Folder) { What = "a folder", Example = "\"C:\\MyPatch\"", Output = true },
            new("--name", "The patch's file name, ending in .esm or .esp. Give a name with no folder.", Accepts.Text)
                { What = "a plugin file name such as MyPatch.esm", ValueName = "plugin file name", Default = DefaultName },
            new("--only", "Patch only the changes of these active plugins, given by file name with commas between them.", Accepts.Text)
                { What = "plugin file names, separated by commas", ValueName = "plugin file names", Separator = ',', Repeatable = true },
            new("--pick", "Take one plugin's value: <FormKey>=<plugin> for a record's choices, or <FormKey>:<Field>=<plugin> for one field, " +
                          "for example 064F3C:Starfield.esm:Value=ModA.esm. " + PicksAgree, Accepts.Text)
                { What = "<FormKey>=<plugin> or <FormKey>:<Field>=<plugin>", ValueName = "FormKey=plugin", Repeatable = true },
            new("--choices", "A text file with your choices, one on each line: what --pick takes, or <FormKey>=" + PatchChoices.LeaveAloneWord + " to leave that record out of the patch. " +
                             "Lines that start with # are skipped. A --pick wins over the file.", Accepts.File)
                { What = "a text file with one choice on each line", Example = "choices.txt" },
            new("--include-official", "Also bring back changes that one official plugin loses to another.", Accepts.Switch) { Excludes = ["--only"] },
            CommonOptions.MaxMemory with { Help = "Stop, with exit code 3, when the run uses more than this many GB of memory. Without it, there is no limit." },
            CommonOptions.Quiet with { Help = "Leave out the tool's name and version line and the progress lines." },
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        Writes = WriteKind.Folder,
        WritesTo = "--out",
        Returns =
        [
            new(OutputKind.Text, "stdout"),
            new(OutputKind.Plugin, "--out") { File = "*.es*" },
            new(OutputKind.Markdown, "--out") { File = "patch-report.md" },
            new(OutputKind.Json, "--out") { File = PatchDecisions.FileName },
            new(OutputKind.Json, "--out") { File = PatchSources.FileName },
            new(OutputKind.Files, "--out") { File = "Plugins-with-patch.txt" },
        ],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The patch was written, or there was nothing to patch."),
            new(1, ExitResult.Failed, "Reading the new patch back found a difference, so no patch was written. An old patch is unchanged."),
            new(2, ExitResult.Failed, "It could not run, or it left out records to do by hand or couldn't compare every plugin in full. In those two cases the RESULT line says OK or INCOMPLETE, and the patch holds the rest."),
            new(3, ExitResult.Failed, "It stopped at --max-memory, so no patch was written."),
        ],
    };
    const int PartialFlag = FieldCompare.PartialFormFlag;
    const int CompressedFlag = 0x40000;

    internal static string GamePluginsTxt() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Starfield", "Plugins.txt");

    /// <summary>A --pick: use this plugin's value for one field of a record, or for all its Choice fields (Field null).</summary>
    public record Pick(FormKey FormKey, string? Field, string Plugin)
    {
        /// <summary>The field as the user gave it (0.38.1); Field has Mutagen's name once BuildRecord knows the record (Misread.NameOf).</summary>
        public string? Typed { get; } = Field;
        public string? Field { get; set; } = Field;
        public bool Used { get; set; }
        /// <summary>Why a pick could not be used (its "was not used" warning says this instead of the general text).</summary>
        public string? Why { get; set; }
        /// <summary>The line of the --choices file it comes from ("choices.txt line 3"), null for a --pick (0.41.0).</summary>
        public string? Source { get; init; }
        /// <summary>What it decides, and the whole choice, as the user gave them.</summary>
        public string Target => $"{FormKey}{(Typed is null ? "" : ":" + Typed)}";
        public string Text => $"{Target}={Plugin}";
        /// <summary>What the report says decided, and that with the choice.</summary>
        public string By => Source ?? "--pick";
        public string Label => Source is null ? $"--pick {Text}" : $"{Source} ({Text})";
    }

    /// <summary>The "was not used" warning for a pick nothing took.</summary>
    internal static string NotUsedWarning(Pick pk) => $"WARNING: {pk.Label} was not used: {NotUsedWhy(pk)}";

    internal static string NotUsedWhy(Pick pk) => pk.Why ?? (pk.Field is null
        ? $"that record has no Choice field that {pk.Plugin} supplies, or the record isn't patched"
        : $"that record has no field {pk.Typed} that {pk.Plugin} supplies, or the record isn't patched");

    /// <summary>Field --pick options on the mesh of one navmesh that name two plugins. A navmesh's mesh comes whole from
    /// one plugin, so the run stops with this message rather than choosing one of them (code review 0.13.0, round 7:
    /// the simple rule that replaced the per-part pick ranking of rounds 3 to 6).</summary>
    public sealed class MeshPickConflict(string message) : Exception(message);

    /// <summary>Parses "064F3C:Starfield.esm=ModA.esm" (whole record) or "064F3C:Starfield.esm:Value=ModA.esm" (one
    /// field). Null when it can't be read.</summary>
    public static Pick? ParsePick(string text)
    {
        var eq = text.LastIndexOf('=');
        if (eq <= 0 || eq == text.Length - 1) return null;
        var left = text[..eq].Trim();
        var plugin = text[(eq + 1)..].Trim();
        if (!GameData.IsPlainPluginName(plugin)) return null;
        if (FormKey.TryFactory(left, out var whole)) return new(whole, null, plugin);
        var colon = left.LastIndexOf(':');
        if (colon <= 0) return null;
        var field = left[(colon + 1)..].Trim();
        if (field.Length == 0 || !field.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
        return FormKey.TryFactory(left.AsSpan(0, colon), out var fk) ? new(fk, field, plugin) : null;
    }

    // Record kinds that live inside another record's group and aren't built yet: scenes and dialogue branches (inside a
    // quest). 0.19.0 builds dialogue topics and lines (DIAL inside its quest, INFO inside its topic; see DialogParents
    // and the parent step in Build). Cells and worldspaces are built since 0.13.0 (only the record itself, never its placed objects, navmeshes
    // or blocks; see CellOnly and WorldOnly below), and so are placed objects and navmeshes: each one goes into its
    // cell's Persistent, Temporary or NavigationMeshes list, with the cell as the game uses it today when the cell isn't
    // a patch record of its own. A navmesh's mesh (geometry, NNAM, pre-cut entries) is one value: see NavmeshUnit.
    static readonly Type[] NotBuilt =
    [
        typeof(ISceneGetter), typeof(IDialogBranchGetter),
    ];

    // 0.13.0: a cell goes into the patch without its placed objects and navmeshes (records of their own), and a
    // worldspace without its cells, its persistent cell, its large-reference table (RNAM) and its cell offsets (OFST,
    // CLSZ). RNAM, OFST and CLSZ index the objects and cells of the plugin that holds them; a patch has none of those,
    // and Creation Kit overrides carry none either. A winning worldspace with a few RNAM entries made every landing at
    // one city crash in the game's cell loader (2026-11-07, the in-game-proven cells builder's notes), so they're
    // always left out. The compare already ignores all three (FieldCompare's Ignored list).
    static readonly Cell.TranslationMask CellOnly = new(true) { Persistent = false, Temporary = false, NavigationMeshes = false };
    static readonly Worldspace.TranslationMask WorldOnly = new(true)
        { SubCells = false, TopCell = false, LargeReferences = false, OffsetData = false, CellSizeData = false };

    /// <summary>A copy of one version of a record, holding only the record itself (0.13.0: a cell without its child
    /// records, a worldspace without its cells and RNAM/OFST/CLSZ).</summary>
    public static IMajorRecord CopyOf(IMajorRecordGetter r) => r switch
    {
        ICellGetter c => c.DeepCopy(CellOnly),
        IWorldspaceGetter w => w.DeepCopy(WorldOnly),
        _ => (IMajorRecord)r.DeepCopy(),
    };

    /// <summary>Where a cell sits in the plugin that holds it: an interior cell block and sub-block, or a worldspace's
    /// persistent cell, or an exterior block and sub-block of a worldspace (0.13.0).</summary>
    public sealed record CellPlace(FormKey? World, bool Persistent, int Block, int SubBlock, short X, short Y, short SubX, short SubY)
    {
        public override string ToString() => World is null ? $"interior block {Block}, sub-block {SubBlock}"
            : Persistent ? $"the persistent cell of worldspace {World}" : $"worldspace {World}, block {X},{Y}, sub-block {SubX},{SubY}";
    }

    /// <summary>Where a placed object or navmesh sits in the plugin that holds it: its cell, and that cell's persistent
    /// or temporary list, or its navmeshes (0.13.0).</summary>
    public sealed record RefPlace(FormKey Cell, bool Persistent, bool Navmesh = false)
    {
        public override string ToString() => $"cell {Cell}, {(Navmesh ? "navmeshes" : Persistent ? "persistent references" : "temporary references")}";
    }

    /// <summary>A record that is written inside a cell: a placed object or a navmesh (0.13.0).</summary>
    public static bool IsCellChild(IMajorRecordGetter r) => r is IPlacedGetter or INavigationMeshGetter;

    /// <summary>A navmesh's mesh: its geometry (NVNM), its NNAM data and its pre-cut map entries. They describe one mesh
    /// as the Creation Kit finalized it, so the patch takes all three from one version, never field by field or entry
    /// by entry (0.13.0).</summary>
    public static readonly string[] NavmeshUnit = ["NavmeshGeometry", "NNAM", "PreCutMapEntries"];

    /// <summary>A record in a log line: its type, its EditorID when it has one (one line, escaped), and its FormKey.</summary>
    static string LogName(string recordType, string? editorId, FormKey fk) =>
        string.IsNullOrEmpty(editorId) ? $"{recordType} [{fk}]" : $"{recordType} {SafeText.OneLine(editorId)} [{fk}]";

    // 0.22.0 (B) NOTE text, after "<key>'s <list>: ". When the remover also dropped entries the changer left alone
    // (base [A, B, C], remover [A], changer [A, B', C] gives [A, B']), the patch holds fewer entries than the changer's
    // list, and the NOTE says so (0.24.0).
    internal static string RemovalNoteText(string remover, string changer, int removed, int kept, int changerTotal)
    {
        var head = $"{remover} removed {removed} entr{(removed == 1 ? "y" : "ies")} and {changer} changed the list; ";
        if (kept >= changerTotal) return head + $"the patch kept {changer}'s entries. Check it in-game.";
        int lost = changerTotal - kept;
        return head + $"the patch has {kept} of {changer}'s {changerTotal} entries: {changer}'s new entries and {remover}'s " +
               $"removals, so {lost} entr{(lost == 1 ? "y" : "ies")} {changer} kept {(lost == 1 ? "is" : "are")} gone too. Check it in-game.";
    }

    /// <summary>Why a record type can't be built, or null when it can.</summary>
    public static string? WhyNotBuilt(Type getter)
    {
        // The navmesh info map (NAVI): each plugin's copy lists only the navmeshes that plugin adds or changes (on
        // a large load order, 2026-11-20: Starfield.esm 56,631 entries, sfta03.esm 515, a mod 16), so it is not a record
        // one plugin wins whole. A merged copy built here came out with fewer navmeshes than Starfield.esm's own.
        if (typeof(INavigationMeshInfoMapGetter).IsAssignableFrom(getter))
            return "the navmesh info map isn't patched: each plugin's copy lists only its own navmeshes, so a merged copy would hide entries; " +
                   "don't copy it by hand either (the Creation Kit rebuilds it when a navmesh is finalized)";
        var hit = NotBuilt.FirstOrDefault(t => t.IsAssignableFrom(getter));
        if (hit is null) return null;
        return "scenes and dialogue branches are not built by this version: sf-mod-check can't merge their fields yet, so make that change in the Creation Kit";
    }

    /// <summary>Why a record that loses to an official BlueprintShips file isn't built (0.12.0).</summary>
    public static string BlueprintNotBuilt(string blueprint) =>
        $"{LoadOrderSetup.Display(blueprint)} loads after every mod, this patch too, so no patch or load order brings this change back; " +
        "nothing to do by hand either";

    static Type? GetterOf(string className)
    {
        var asm = typeof(StarfieldMod).Assembly;
        return asm.GetType($"Mutagen.Bethesda.Starfield.I{className}Getter");
    }

    public static int Run(string[] a, string version, string byline)
    {
        // `patch check <patch>` (0.15.0): is a patch still up to date? Read only (PatchCheck.cs).
        if (a.Length > 0 && a[0] == "check") return PatchCheck.Run(a[1..], version, byline);
        try
        {
            var code = RunLogged(a, version, byline, out var resultPrinted, out var cantWhy);
            if (code == 2 && !resultPrinted) Console.WriteLine($"RESULT: CANNOT BUILD ({cantWhy})");
            return code;
        }
        catch (Exception e)
        {
            Console.WriteLine(Fatal.ResultLine(e, () =>
            {
                var where = Analyzer.Where.Length > 0 ? $" while {Analyzer.Where}" : "";
                var rec = Analyzer.RecordOf(e) is { Length: > 0 } r ? $" at {r}" : "";
                return $"RESULT: CANNOT BUILD ({e.GetType().Name}{rec}{where}: {SafeText.OneLine(e.Message.Split('\n')[0])})";
            }));
            Fatal.AfterResult(() =>
            {
                Console.Error.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log sf-mod-check-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { Log.Close(); }
    }

    static bool SamePath(string x, string y) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(x)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(y)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    static int RunLogged(string[] a, string version, string byline, out bool resultPrinted, out string cantWhy)
    {
        Analyzer.MaxManagedBytes = 0; Analyzer.Progress = null; Analyzer.Where = "";
        resultPrinted = false;
        cantWhy = "bad arguments; see the message above";
        string? outDir = null, logFile = null, choicesFile = null;
        using var input = new LoadOrderInput(command: "patch");
        var name = DefaultName;
        var named = false;   // --name given
        double maxGb = 0;
        bool quiet = false, verbose = false, includeOfficial = false;
        var only = new List<string>();
        var picks = new List<Pick>();
        var reader = new OptionReader(Spec);
        input.Register(reader);
        reader.Value("--out", v => { outDir = v; });
        reader.Value("--name", v => { name = v; named = true; });
        reader.Value("--only", v => only.AddRange(v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
        reader.Value("--pick", pk =>
        {
            if (ParsePick(pk) is not { } pick)
                return new($"--pick needs <FormKey>=<plugin> or <FormKey>:<Field>=<plugin>, for example --pick 064F3C:Starfield.esm=ModA.esm " +
                           $"or --pick 064F3C:Starfield.esm:Value=ModA.esm (the patch report prints ready-made lines), not \"{SafeText.OneLine(pk)}\"");
            // 0.42.0: as two lines of the choices file that decide the same thing; the same option twice is one choice
            var same = picks.FindAll(p => p.FormKey == pick.FormKey && string.Equals(p.Field, pick.Field, StringComparison.OrdinalIgnoreCase));
            if (same.Find(p => !p.Plugin.Equals(pick.Plugin, StringComparison.OrdinalIgnoreCase)) is { } before)
                return new($"{SafeText.OneLine(before.Label)} and {SafeText.OneLine(pick.Label)} name two plugins for the same {(pick.Field is null ? "record" : "field")}. Keep one of the two options, and run again.");
            // the build uses only a field's exact name, which isn't known here, so another spelling stays: the right one works and the other gets its WARNING
            if (!same.Exists(p => p.Field == pick.Field)) picks.Add(pick);
            return null;
        });
        reader.Value("--choices", v => { choicesFile = v; return null; }, () => choicesFile == null ? null : new("--choices is given twice: put every choice in one file."));
        reader.Value("--max-memory", m => double.TryParse(m, NumberStyles.Float, CultureInfo.InvariantCulture, out maxGb) && double.IsFinite(maxGb) && maxGb >= 0.000001 && maxGb <= 1_000_000
            ? null
            : new($"--max-memory needs a number of GB from 0.000001 to 1000000, not \"{m}\", for example: --max-memory 8"));
        reader.Value("--log", v => { logFile = v; });
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--include-official", () => includeOfficial = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Argument(v => new($"unexpected argument {v} (patch reads the whole load order; give its Plugins.txt with --plugins, or with MO2 the instance folder with --mo2)", ShowUsage: true));
        if (reader.Read(a, out var help) is { } problem) { problem.Print(Usage); return 2; }
        // help that was asked for: stdout, exit 0, no RESULT line (0.13.0)
        if (help) { Console.WriteLine(Usage); return 0; }
        if (!quiet) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        if (logFile != null && Log.ToFile(logFile, choicesFile == null ? [] : [(choicesFile, "the --choices file")]) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
        Log.Write($"sf-mod-check {version} patch on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");

        if (includeOfficial && only.Count > 0)
        {
            cantWhy = "--include-official with --only";
            Console.Error.WriteLine("--include-official can't be used with --only: --only patches only the named plugins' changes, and --include-official " +
                                    "adds changes one official plugin loses to another. Use one or the other.");
            return 2;
        }

        var choices = new PatchChoices();
        List<UnusedChoice> overruled = [];
        if (choicesFile != null)
        {
            choicesFile = Path.GetFullPath(choicesFile);
            if (choices.Read(choicesFile) is { } badChoices) { cantWhy = "the --choices file can't be used; see the message above"; Console.Error.WriteLine(badChoices); return 2; }
            Log.Write($"choices: {choicesFile}: {choices.Picks.Count} picks, {choices.LeaveAlone.Count} records to leave alone");
            overruled = choices.GiveWay(picks);
            foreach (var u in overruled) Console.Error.WriteLine($"note: {u.Source} ({u.Line}) is not used: {u.Why}");
        }

        // The patch's name: a plain plugin file name the game keeps in Plugins.txt.
        if (!GameData.IsPlainPluginName(name) || !name.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".esp", StringComparison.OrdinalIgnoreCase))
        {
            cantWhy = "bad --name";
            Console.Error.WriteLine($"--name needs a plain plugin file name ending in .esm or .esp, with no folder, for example --name MyPatch.esm (not \"{SafeText.OneLine(name)}\")");
            return 2;
        }
        if (ReleaseRules.IsDroppedPluginName(name))
        {
            cantWhy = "bad --name";
            Console.Error.WriteLine($"--name {name} ends in an official plugin's name (or starts with BlueprintShips-): Starfield removes such names from Plugins.txt " +
                                    "and the patch would never load. Pick another name, for example ConflictPatch.esm.");
            return 2;
        }

        // The load order (LoadOrderInput, 0.16.0): --plugins, else the game's own Plugins.txt, or an MO2 profile with --mo2.
        if (!input.Resolve(out var why)) { cantWhy = why; return 2; }
        if (input.PluginNotSettled(out var open)) { cantWhy = open; return 2; }
        // the patch writer finds each master by the order of the folders, so a plugin that order gives another copy of stops it
        if (input.Vortex?.OutOfPlace is { Count: > 0 } outOfPlace)
        {
            cantWhy = "the staged mods win over each other in a circle";
            Console.Error.WriteLine($"can't build a patch: {SafeText.OneLine(outOfPlace[0])} is in two staged mods that each win some of the other's files, so no one order of the mods gives every winner. " +
                                    "In Vortex, set one rule for the two mods (Mods, the lightning bolt), or disable the one you don't use, then deploy and export again.");
            return 2;
        }
        var dataDir = input.DataDir;
        var pluginsTxt = input.PluginsTxt!;
        var overDirs = input.OverDirs;
        outDir = Path.GetFullPath(outDir ?? "sf-mod-check-patch");
        if (input.OutInStaging(outDir) is { } inStaging) { Console.Error.WriteLine(inStaging.Message); cantWhy = inStaging.Why; return 2; }
        // Never into the game's folders: the patch goes in with the mod manager, like any other mod.
        if (SamePath(outDir, dataDir) || overDirs.Any(d => SamePath(outDir, d)))
        {
            cantWhy = "--out is a plugin folder";
            Console.Error.WriteLine($"--out {outDir} is the Data folder (or the --extra-data folder, or an MO2 mod or Overwrite folder). Give --out a folder of its own; then install the patch with your mod manager " +
                                    "(in MO2: Create empty mod, then copy the patch into it).");
            return 2;
        }
        Log.Write($"output folder: {outDir}");
        if (choicesFile is { } own && new[] { ReportName, PatchDecisions.FileName, PatchSources.FileName, WithPatchName, WithoutPatchName }.FirstOrDefault(n => OutGuard.SameFile(own, Path.Combine(outDir, n))) is { } overIt)
        {
            cantWhy = $"the --choices file is the {overIt} that the run writes";
            Console.Error.WriteLine($"--choices {SafeText.OneLine(own)} is the file that this run writes as {overIt}, so your choices would be lost. Give the choices file another name or place.");
            return 2;
        }
        // 0.41.0: a run replaces the plugin of the patch's name there, or deletes it when nothing is left to patch, so it must be an
        // older patch (seen with a real mod's plugin: 0.40.0 and older replaced and deleted it without a word)
        var patchPath = Path.Combine(outDir, name);
        if (File.Exists(patchPath) && OldPatchEvidence(patchPath, out var notRead) is null)
        {
            var isnt = notRead is null ? "isn't a patch made by sf-mod-check" : "can't be read";
            cantWhy = $"the plugin {name} in the --out folder {isnt}";
            Console.Error.WriteLine($"{SafeText.OneLine(patchPath)} is already there, and it {isnt} ({notRead ?? $"its header's author is not \"{PatchAuthor}\""}), so patch doesn't replace it. " +
                                    "Give another folder with --out or another name with --name. If it is your own patch, saved again in another program or damaged, delete or move that file. Then run again.");
            Log.Write($"stopped: {patchPath} {isnt}{(notRead is null ? "" : $": {notRead}")}");
            return 2;
        }
        if (maxGb > 0) { Analyzer.MaxManagedBytes = (long)(maxGb * 1e9); Log.Write($"memory limit: {maxGb.ToString(CultureInfo.InvariantCulture)} GB"); }

        // The load order without an older copy of this patch: the new patch replaces it, and must not be built on it.
        // The output folder is made only after the --name checks, so a refused run writes nothing (code review 0.30.0 round 4).
        var orderTxt = pluginsTxt;
        LoadOrderSetup.PluginOrder order;
        try { order = input.Order(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            cantWhy = $"the load order can't be read: {e.GetType().Name}";
            Console.Error.WriteLine($"can't read the load order: {e.Message}");
            return 2;
        }
        bool IsPatch(string n) => string.Equals(n.Trim(), name, StringComparison.OrdinalIgnoreCase);
        if (order.Listed.Any(IsPatch) || order.TurnedOff.Any(IsPatch))
        {
            // 0.30.0 (Round 4 A2): only an older patch is left out and replaced. A listed plugin of that name made by
            // anything else is another mod, so --name is refused rather than dropping that mod from the analysis.
            // code review 0.30.0 round 3: found the way Plugins.txt matches it, ignoring letter case on every system
            var oldPath = GapCheck.Find(name, input.OverDirs.Append(input.PluginDir).ToList());   // 0.33.0: plugins from the mirror's copy when on
            string? unreadable = null;
            var evidence = oldPath == null ? null : OldPatchEvidence(oldPath, out unreadable);
            if (oldPath != null && evidence is null && unreadable != null)
            {
                // a header that can't be read says nothing about who made the plugin: say so, don't call it another mod
                cantWhy = $"the plugin {name} in the load order can't be read";
                Console.Error.WriteLine($"{(named ? "--name " + name : $"The patch's default name {name}")}: your load order already has a plugin of that name ({oldPath}), " +
                                        $"and sf-mod-check can't read its header ({unreadable}), so it can't tell whether it is an older patch. " +
                                        "Close any program that has it open (such as the Creation Kit), fix this account's read access to it or replace a damaged copy, then run again.");
                Log.Write($"--name {name} stopped: {oldPath} can't be read: {unreadable}");
                return 2;
            }
            if (oldPath != null && evidence is null)
            {
                cantWhy = $"{(named ? "--name " + name : $"the patch's default name {name}")} is another mod in the load order";
                // code review 0.30.0: never suggest the name just refused, and say when it is the default name;
                // 0.31.0 (0.30.0 review leftover): nor a name the load order or the Data folders already hold
                var other = FreeName(name, order.Listed.Concat(order.TurnedOff), input.AssetDirs.ToList());
                Console.Error.WriteLine($"{(named ? "--name " + name : $"The patch's default name {name}")}: your load order already has a plugin of that name ({oldPath}), " +
                                        $"and it is not a patch made by sf-mod-check (its header's author is not \"{PatchAuthor}\"). " +
                                        $"The patch would leave that mod out and take its name. Pick another name{(other != null ? $", for example --name {other}" : "")}. " +
                                        "If it is your own patch saved again in another program (the Creation Kit can rewrite the author), delete or move that file and run again.");
                Log.Write($"--name {name} refused: {oldPath} is not an sf-mod-check patch");
                return 2;
            }
            if (oldPath != null) Log.Write($"{oldPath} is an older patch: {evidence}");
            if (!input.FromManager)
            {
                // a Plugins.txt copy without it, kept beside the patch (as before 0.16.0)
                var lines = File.ReadAllLines(pluginsTxt);
                Directory.CreateDirectory(outDir);
                orderTxt = Path.Combine(outDir, WithoutPatchName);
                File.WriteAllLines(orderTxt, lines.Where(l => !IsPatch(l.Trim().TrimStart('*'))));
                order = LoadOrderSetup.ReadPluginsTxt(orderTxt);
            }
            else
            {
                var kept = order.Listed.Where(n => !IsPatch(n)).ToList();
                order = order with
                {
                    Listed = kept,
                    TurnedOff = new HashSet<string>(order.TurnedOff.Where(n => !IsPatch(n)), StringComparer.OrdinalIgnoreCase),
                    Source = order.Source.Replace($", {order.Listed.Count} active entries", $", {kept.Count} active entries"),
                };
            }
            if (!quiet) Console.Error.WriteLine($"note: your load order already has {name}; it is left out while the new one is built (the new one replaces it)");
            Log.Write($"{name} is in the load order: analyzed without it ({(!input.FromManager ? orderTxt : "the mod manager's order, in memory")})");
        }
        Directory.CreateDirectory(outDir);
        // Plugins-with-patch.txt is this plus the patch: the Plugins.txt lines, or with --mo2 or --vortex-loadorder the active order
        // (turned-off plugins kept as unstarred lines, so a later --plugins run doesn't load a turned-off official Creation)
        IEnumerable<string> withoutPatch = !input.FromManager ? File.ReadAllLines(orderTxt)
            : order.Listed.Select(n => "*" + n).Concat(order.TurnedOff.Where(n => !order.Listed.Contains(n, StringComparer.OrdinalIgnoreCase))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)).ToList();

        var sw = Stopwatch.StartNew();
        Analyzer.Info = quiet ? _ => { } : Console.Error.WriteLine;
        if (Log.On) Analyzer.Progress = Log.Write;
        LoadOrderSetup lo;
        try { lo = input.Build(order); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            cantWhy = $"the load order can't be read: {e.GetType().Name}";
            Console.Error.WriteLine($"can't read the load order: {e.Message} Check that this account can read that file or folder, close any program that has a plugin open (such as the Creation Kit), and try again.");
            return 2;
        }
        try
        {
            if (!quiet) Console.Error.WriteLine($"Loaded {lo.Plugins.Count} plugins ({lo.ProblemCounts}) in {sw.Elapsed.TotalSeconds:F0} s");
            lo.LogProblems();
            if (LoadOrderInput.NoneRead(lo, order.Listed, LoadOrderInput.WhereToLook, out var none)) { cantWhy = none; return 2; }
            var byName = lo.Plugins.ToDictionary(p => p.FileName, StringComparer.OrdinalIgnoreCase);
            // --only names must be loaded plugins (spelled any way)
            var onlySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in only)
            {
                if (!byName.TryGetValue(o, out var op))
                {
                    cantWhy = $"--only {SafeText.OneLine(o)} is not in the load order";
                    Console.Error.WriteLine($"--only {SafeText.OneLine(o)}: that plugin isn't active in {(input.Mo2 is null ? orderTxt : $"the MO2 profile {input.Mo2.Profile}")} (or it couldn't be loaded; see the load-order problems with --verbose). " +
                                            "Give the file names of active plugins, separated by commas.");
                    return 2;
                }
                onlySet.Add(op.FileName);
            }
            foreach (var pk in picks.Where(pk => !byName.ContainsKey(pk.Plugin)))
            {
                cantWhy = $"--pick names {SafeText.OneLine(pk.Plugin)}, which is not in the load order";
                Console.Error.WriteLine($"{SafeText.OneLine(pk.Label)}: that plugin isn't active in the load order.");
                return 2;
            }

            // a line of the file may name a mod that is gone since: it matches nothing, as a line for a record that is gone does
            var unused = choices.LeaveOutInactive(byName.ContainsKey);
            picks.AddRange(choices.Picks);

            Analysis analysis;
            // --include-official (0.10.0): also restore changes one official plugin loses to another, for the record types
            // a patch can build (the rest would only fill the "Not built" list).
            Func<Type, bool>? officialTypes = includeOfficial ? t => WhyNotBuilt(t) is null : null;
            if (includeOfficial) Log.Write("patch: --include-official: changes one official plugin loses to another are restored too");
            // a field pick may name a record with no lost change (0.13.0): the analysis notes its type
            var pickKeys = picks.Where(pk => pk.Field is not null).Select(pk => pk.FormKey).ToHashSet();
            try { analysis = Analyzer.Run(lo.Plugins, onlySet.Count > 0 ? onlySet : null, officialTypes: officialTypes, wantTypes: pickKeys); }
            catch (MemoryLimitException e)
            {
                resultPrinted = true;
                Console.WriteLine($"RESULT: STOPPED ({SafeText.OneLine(e.Message)}; no patch written)");
                Console.Error.WriteLine("Try a smaller load order, use --only, or raise --max-memory if this computer has the memory.");
                return 3;
            }
            analysis.RuleNotApplied.ForEach(PartialQuest.Say);   // such a quest may have no lost change, and then nothing below names it
            Analyzer.Where = "working out the patch";
            using var links = new PatchLinks(lo, input.PluginDir, overDirs);   // 0.33.0: from the mirror's copy when on
            var functions = FragmentFunctionsFor(lo, dataDir, overDirs, input.CopyDoubt);
            Plan plan;
            Ready ready;
            try { (plan, ready) = MakePlan(() => Build(lo, analysis, onlySet, picks, functions, links.Of, choices.LeaveAlone), links, lo, picks, input.PluginDir, overDirs); }
            catch (MeshPickConflict e)
            {
                cantWhy = $"{(choicesFile is null ? "two --pick options" : "two choices")} name different plugins for one navmesh's mesh";
                Console.Error.WriteLine(e.Message);
                return 2;
            }
            plan.IncludeOfficial = includeOfficial;
            plan.NotCompared.AddRange(lo.NotLoaded.Concat(analysis.NotCompared));
            foreach (var n in plan.NotCompared) Log.Write($"patch: not fully compared: {n.Plugin}: {SafeText.OneLine(n.Why)}");
            var masters = ready.Masters;
            var mismatches = MakePatch(plan, ready, lo, input.PluginDir, overDirs, outDir, name);
            UnusePicksOfLeftOut(plan, picks);   // a record refused while writing
            foreach (var pk in picks.Where(pk => !pk.Used && pk.Why is null))
                if (plan.NotBuilt.FirstOrDefault(r => r.FormKey == pk.FormKey) is { } nb) pk.Why = $"that record isn't built: {nb.Why}";
            unused.AddRange(choices.LeaveAlone.Where(l => !plan.NotBuilt.Any(n => n.FormKey == l.Key))
                .Select(l => new UnusedChoice(l.Value, PatchChoices.LeaveAloneLine(l.Key), "this patch changes nothing in that record, so there is nothing to leave out")));
            foreach (var u in unused) Console.Error.WriteLine($"WARNING: {u.Source} ({SafeText.OneLine(u.Line)}) was not used: {u.Why}");
            var idle = picks.Where(pk => !pk.Used).ToList();
            foreach (var pk in idle) Console.Error.WriteLine(NotUsedWarning(pk));
            foreach (var line in plan.NotKept) Console.WriteLine($"NOT KEPT: {line}");

            // 0.36.0: said in the RESULT line, because such a record would have gone in with a wrong value before
            int inPart = plan.NotBuilt.Count(n => n.Why.Contains(InPartWords, StringComparison.Ordinal));
            var inPartText = inPart == 0 ? "" : $" ({inPart} because {InPartWords} a field)";
            // 0.36.1 (the user's answer of 2026-12-22): a run that refused records says how many and ends with exit code 2
            var count = plan.Count;
            int byHand = count.ByHand;
            var byHandText = byHand == 0 ? "" : $", {byHand} to do by hand";
            // and so does a run that couldn't compare some plugins in full: a lost change may be missing from the patch
            var incomplete = plan.NotFullyCompared;
            if (incomplete > 0) byHandText += $", {PluginCount(incomplete)} not fully compared";
            if (count.LeftAlone > 0) byHandText += $", {count.LeftAlone} record{(count.LeftAlone == 1 ? "" : "s")} left alone";   // 0.41.0
            var notBuilt = $"{count.NotBuilt} record{(count.NotBuilt == 1 ? "" : "s")} not built{inPartText}{byHandText}";
            var problems = lo.Problems.Count == 0 ? "" : $", {lo.Problems.Count} load-order problem{(lo.Problems.Count == 1 ? "" : "s")}";
            int okCode = byHand == 0 && incomplete == 0 ? 0 : 2;
            var reportPath = Path.Combine(outDir, ReportName);
            var withPatchTxt = Path.Combine(outDir, WithPatchName);
            var sourcesPath = Path.Combine(outDir, PatchSources.FileName);
            void WriteReports(List<string>? of)
            {
                WriteReport(reportPath, plan, lo, name, of, version, input.Mo2, input.RerunOptions(), input.Vortex, choicesFile);
                PatchDecisions.Write(Path.Combine(outDir, PatchDecisions.FileName), version, plan, lo, of is null ? null : name, of ?? [], choicesFile,
                    overruled.Concat(unused).Concat(idle.Select(pk => new UnusedChoice(pk.By, pk.Text, NotUsedWhy(pk)))));
            }
            if (plan.Records.Count == 0)
            {
                // nothing to build: remove an old patch file from an earlier run, so nobody installs it by mistake
                if (File.Exists(patchPath)) File.Delete(patchPath);
                // and its load order with the patch line, which would name a plugin that is gone
                if (File.Exists(withPatchTxt)) File.Delete(withPatchTxt);
                // and its manifest, which would describe that patch (0.15.0)
                if (File.Exists(sourcesPath)) File.Delete(sourcesPath);
                WriteReports(null);
                resultPrinted = true;
                Console.WriteLine($"RESULT: {(plan.NotKept.Count == 0 ? "OK, nothing to patch" : "INCOMPLETE, no patch written")}: {plan.Forwarded} forwardable fields, {notBuilt}{problems} " +
                                  $"(report: {reportPath}; {sw.Elapsed.TotalSeconds:F0} s)");
                return okCode;
            }

            // 0.37.1: a patch that isn't what was built doesn't replace the last one, and the files beside that one stay too
            if (mismatches.Count > 0)
            {
                foreach (var m in mismatches) Log.Write($"patch: read-back difference: {SafeText.OneLine(m)}");
                foreach (var m in mismatches.Take(10)) Console.WriteLine($"ERROR [patch] {m}");
                // 0.43.0: a text whose string files weren't found can't be copied, and then the fault is in the plugin's files
                var lacks = lo.Plugins.Where(p => MissingTexts.Of(p.Mod)).Select(p => p.FileName).ToHashSet();
                var without = mismatches.Select(m => plan.Records.Where(r => m.Contains($"[{r.FormKey}]: ", StringComparison.Ordinal)).SelectMany(r => r.MadeFrom)
                    .Where(c => MissingTexts.In(c.Copy) && lacks.Contains(c.Plugin.FileName)).Select(c => SafeText.OneLine(c.Plugin.FileName)).ToList()).ToList();
                foreach (var p in without.SelectMany(p => p).Distinct()) Console.Error.WriteLine($"{p}: its texts can't be copied: it is localized and {MissingTexts.NotFound(p)}");
                if (without.Any(p => p.Count == 0))
                    Console.Error.WriteLine("This is a fault in sf-mod-check and not in your mods. Run again with --log and report the log.");
                resultPrinted = true;
                Console.WriteLine($"RESULT: FAILED, {mismatches.Count} read-back difference{(mismatches.Count == 1 ? "" : "s")}, no patch written" +
                                  $"{(File.Exists(patchPath) ? $"; the old patch {patchPath} is unchanged" : "")} ({sw.Elapsed.TotalSeconds:F0} s)");
                return 1;
            }

            File.WriteAllLines(withPatchTxt, withoutPatch.Append("*" + name));
            // what the patch was built from, for `patch check` (0.15.0)
            Analyzer.Where = $"writing {sourcesPath}";
            var sources = PatchSources.Build(version, patchPath, lo, masters,
                plan.Records.Select(r => (r.FormKey, r.RecordType, r.EditorID, (IReadOnlyList<string>)r.Plugins)), DateTime.UtcNow);
            PatchSources.Write(sourcesPath, sources);
            Log.Write($"patch-sources: {sourcesPath}: {sources.Masters.Count} masters, {sources.Records.Count} records, " +
                      $"{sources.Records.Sum(r => r.Editors.Count(e => e.Hash is null))} editor copies without a hash");
            WriteReports(masters);
            resultPrinted = true;
            var head = plan.NotKept.Count == 0 ? "RESULT: OK" : "RESULT: INCOMPLETE";
            Console.WriteLine($"{head}, patch {patchPath}: {count.Records} records, {count.Forwarded} fields forwarded, {count.Picks} picks used, {count.ListsMerged} shared lists merged, " +
                              $"{count.WinnerKept} choice{(count.WinnerKept == 1 ? "" : "s")} kept the winner's value, {notBuilt}, " +
                              $"{masters.Count} masters{problems} (report: {reportPath}; {sw.Elapsed.TotalSeconds:F0} s)");
            Fatal.AfterResult(() => Log.Write($"result: {plan.Records.Count} records, {plan.Forwarded} forwarded, {sw.Elapsed.TotalSeconds:F1} s"));
            return okCode;
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    // ---------- the plan ----------

    /// <param name="Picked">set by a --pick (counted as a pick, not as a forwarded field)</param>
    /// <param name="Merged">merged entry by entry into what the patch had, with no Choice row that says so (0.41.0)</param>
    public sealed record ForwardedField(string Field, string From, string Text, bool Picked = false, bool Merged = false);
    /// <param name="Forward">two losing plugins changed a field the winner left alone: the later one's value is used
    /// (not the winner's), unless a --pick names the other</param>
    public sealed record ChoiceField(FormKey FormKey, string RecordType, string? EditorID, string Field, string Winner, string Other, bool Picked, string Text, bool Merged = false, bool Forward = false);
    /// <summary>0.19.0: a script's function names as the game loads it (loose files, then the archives in the game's
    /// order, last-loaded first), for the stage fragment rule of a quest's script data. The archive index is built on
    /// the first call only, so a patch with no quest fragments to merge reads no archive.</summary>
    static Func<string, ISet<string>?> FragmentFunctionsFor(LoadOrderSetup lo, string dataDir, IReadOnlyList<string> overDirs, Func<string, string, string?>? doubt = null)
    {
        QuestStages.ScriptSource? src = null;
        bool failed = false;
        return script =>
        {
            if (failed) return null;
            if (src is null)
            {
                var names = lo.Plugins.Select(p => p.FileName).ToList();
                try
                {
                    var index = AssetIndex.Build(names, overDirs.Append(dataDir).ToList(), AssetIndex.DefaultInis(dataDir, []), "en");
                    src = new QuestStages.ScriptSource(index, names.Count == 0 ? [] : QuestStages.ArchivesFor(index, names[^1], names.SkipLast(1), dataDir), doubt);
                    Log.Write($"patch: script index for stage fragments built ({index.Loaded.Count} archives)");
                }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    // no script can be read: each quest whose fragments both sides changed keeps the winner's script data
                    failed = true;
                    Log.Write($"patch: the script index for stage fragments couldn't be built ({e.GetType().Name}: {SafeText.OneLine(e.Message)}); fragment scripts count as unreadable");
                    return null;
                }
            }
            var (pex, problem) = src.Get(script);
            if (pex is null) { Log.Write($"patch: fragment script {script}: {problem}"); return null; }
            return pex.Objects.SelectMany(o => o.Functions()).Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        };
    }

    /// <summary>0.20.0 (F2): the changed fields a planned record carried, for the "Not built" row made when it is dropped.</summary>
    static List<string> FieldsOf(PatchRecord r) => r.Fields.Select(f => f.Field).Distinct().ToList();

    public sealed record NotBuiltRecord(FormKey FormKey, string RecordType, string? EditorID, string Why, List<string> Fields)
    {
        /// <summary>It loses to an official BlueprintShips file, so no patch can bring it back (0.12.0).</summary>
        public bool Blueprint { get; init; }
        /// <summary>The line of the --choices file that leaves the record out of the patch, null for any other reason (0.41.0).</summary>
        public string? LeftAloneBy { get; init; }
        /// <summary>The user has something to do for it (0.36.1). Not so for a change lost to a BlueprintShips file or for
        /// the navmesh info map, which nobody can or should copy: nearly every load order has one of those.</summary>
        public IEnumerable<string> ShownFields => Fields.Select(f => Misread.NameOf(RecordType, f));
        public bool ByHand => LeftAloneBy is null && !Blueprint && !Impact.IsNavi(RecordType);
    }
    /// <param name="Sources">for each field copied whole, the plugin's version of the record its value came from</param>
    /// <param name="Merged">for each list field merged entry by entry, its entries as the plugins hold them</param>
    public sealed record PatchRecord(FormKey FormKey, string RecordType, string? EditorID, IMajorRecord Record, List<ForwardedField> Fields, List<string> Plugins,
        Dictionary<string, IMajorRecordGetter> Sources, Dictionary<string, List<object?>> Merged)
    {
        /// <summary>A worldspace that is in the patch only because a patched exterior cell sits in it, or a cell only
        /// because a patched placed object sits in it: the record as the game uses it today, with no field changed
        /// (0.13.0).</summary>
        public bool Parent { get; init; }
        /// <summary>Fields whose value the patch built in memory from several versions (0.19.0: a quest's merged script
        /// data), with that value: the read-back compares the written field with it.</summary>
        public Dictionary<string, object> Built { get; init; } = new();
        /// <summary>For each entry in Merged, the plugin it was taken from; null for one made of several plugins' versions of it (0.38.1).</summary>
        public Dictionary<string, List<string?>> MergedFrom { get; init; } = new();
        /// <summary>Every copy of the record that was read for it, in load order (0.38.1).</summary>
        public required List<IMajorRecordGetter> Versions { get; init; }
        /// <summary>The copies the record is made from: the ones that make it up in the game today, and those of the plugins
        /// whose changes are brought back (0.36.1).</summary>
        public required List<(PluginInfo Plugin, IMajorRecordGetter Copy)> MadeFrom { get; init; }
    }

    /// <param name="forwarded">the fields taken from other plugins' copies (none for a record that is in the patch as a parent)</param>
    static List<(PluginInfo, IMajorRecordGetter)> MadeFromOf(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> vs, List<ForwardedField> forwarded) =>
        vs.Where((v, i) => i >= BaseOf(vs) || forwarded.Any(f => f.From.Equals(v.Plugin.FileName, StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>The numbers of the RESULT line, patch-report.md and patch-decisions.json (0.41.0).</summary>
    public sealed record Counts(int Records, int Forwarded, int Picks, int ListsMerged, int WinnerKept, int NotBuilt, int ByHand, int LeftAlone);

    public sealed class Plan
    {
        public Counts Count => new(Records.Count, Forwarded, Choices.Count(c => c.Picked && !c.Merged), Choices.Count(c => c.Merged), Choices.Count(c => !c.Picked && !c.Forward),
            Refused.Count(), NotBuilt.Count(x => x.ByHand), LeftAlone.Count());
        /// <summary>Every record that was worked out, with the values it could have (0.41.0, patch-decisions.json).</summary>
        public List<PatchDecisions.Record> Decided { get; } = new();
        public List<PatchRecord> Records { get; } = new();
        /// <summary>Where each patched cell goes (0.13.0).</summary>
        public Dictionary<FormKey, CellPlace> Places { get; } = new();
        /// <summary>Which cell (and which of its lists) each patched placed object goes in (0.13.0).</summary>
        public Dictionary<FormKey, RefPlace> RefPlaces { get; } = new();
        /// <summary>0.19.0: the parent each patched dialogue record is written inside: a topic's quest, a line's (INFO's)
        /// topic, from the last plugin that holds the record.</summary>
        public Dictionary<FormKey, FormKey> DialogParents { get; } = new();
        public List<ChoiceField> Choices { get; } = new();
        public List<NotBuiltRecord> NotBuilt { get; } = new();
        /// <summary>NotBuilt in its two parts (0.41.0): what the user left out, and what patch could not build.</summary>
        public IEnumerable<NotBuiltRecord> LeftAlone => NotBuilt.Where(x => x.LeftAloneBy is not null);
        public IEnumerable<NotBuiltRecord> Refused => NotBuilt.Where(x => x.LeftAloneBy is null);
        /// <summary>0.36.1: a line for each record that was built and then left out, because the patch would hold a wrong link
        /// (PatchLinks) or lose a field (PatchFields).</summary>
        public List<string> NotKept { get; } = new();
        public List<string> Notes { get; } = new();
        /// <summary>0.36.1: what couldn't be compared, by plugin, so a lost change may be missing from this plan.</summary>
        public List<NotCompared> NotCompared { get; } = new();
        /// <summary>How many plugins NotCompared names.</summary>
        public int NotFullyCompared => NotCompared.Select(n => n.Plugin).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        // made with --include-official: some records restore a change one official plugin loses to another
        public bool IncludeOfficial { get; set; }
        public int Forwarded => Records.Sum(r => r.Fields.Count(f => !f.Picked));
        /// <summary>0.19.0: a script's function names as the game loads it (null when it can't be found or read), for the
        /// stage fragment rule of a quest's script data.</summary>
        public Func<string, ISet<string>?> FragmentFunctions { get; set; } = _ => null;
    }

    /// <summary>Works out every patch record from the analysis. Reads only the records it needs, one record type at a
    /// time (as the analyzer does), so memory stays near the analysis's own.</summary>
    /// <param name="copyOf">gives the copy to use for a plugin's copy of a record (PatchLinks.Of); null for the plugin's own</param>
    /// <param name="leaveAlone">the records the user leaves out, each with the line that says so (PatchChoices)</param>
    public static Plan Build(LoadOrderSetup lo, Analysis analysis, ISet<string> only, List<Pick> picks, Func<string, ISet<string>?>? fragmentFunctions = null,
        Func<PluginInfo, IMajorRecordGetter, IMajorRecordGetter>? copyOf = null, IReadOnlyDictionary<FormKey, string>? leaveAlone = null)
    {
        copyOf ??= (_, copy) => copy;
        var plan = new Plan();
        if (fragmentFunctions is not null) plan.FragmentFunctions = fragmentFunctions;
        var relevant = analysis.Lost
            .Where(l => only.Count == 0 || only.Contains(l.Loser) || only.Contains(l.Winner))
            .Where(l => l.Fields.Any(f => !Impact.IsMinor(f)))
            .ToList();
        // records with a lost change are patched; a field --pick may add another record (below), and a whole-record
        // --pick on any other record is reported as unused
        var byRecord = relevant.GroupBy(l => l.FormKey).ToList();
        var targets = new Dictionary<FormKey, (Type Getter, string ClassName)>();
        foreach (var g in byRecord)
        {
            var cls = g.First().RecordType;
            var getter = GetterOf(cls);
            var fwdFields = g.SelectMany(l => l.Fields.Where(f => !Impact.IsMinor(f)).Select(f => f.Field)).Distinct().ToList();
            if (leaveAlone?.GetValueOrDefault(g.Key) is { } line)
            {
                plan.NotBuilt.Add(new(g.Key, cls, g.First().EditorID, $"{line} leaves it alone", fwdFields) { LeftAloneBy = line });
                Log.Write($"patch: {LogName(cls, g.First().EditorID, g.Key)} left alone: {line}");
                continue;
            }
            // 0.12.0: a change lost to an official BlueprintShips file can't be patched. The game loads those files
            // after every plugin, the patch too, so their version would still win. The navmesh info map keeps its own
            // reason (WhyNotBuilt below), as it always has (step 4b).
            if (!Impact.IsNavi(cls) && g.Select(l => l.Winner).FirstOrDefault(LoadOrderSetup.IsBlueprint) is { } blueprint)
            {
                plan.NotBuilt.Add(new(g.Key, cls, g.First().EditorID, BlueprintNotBuilt(blueprint), fwdFields) { Blueprint = true });
                Log.Write($"patch: {g.Key} not built: it loses to {blueprint}, which the game loads after every plugin");
                continue;
            }
            if (getter is null)
            {
                plan.NotBuilt.Add(new(g.Key, cls, g.First().EditorID, $"sf-mod-check doesn't know the record type {cls}", fwdFields));
                Log.Write($"patch: {LogName(cls, g.First().EditorID, g.Key)} not built: sf-mod-check doesn't know the record type");
                continue;
            }
            if (WhyNotBuilt(getter) is { } why)
            {
                plan.NotBuilt.Add(new(g.Key, cls, g.First().EditorID, why, fwdFields));
                Log.Write($"patch: {LogName(cls, g.First().EditorID, g.Key)} not built: {why}");
                continue;
            }
            targets[g.Key] = (getter, cls);
        }
        // 0.13.0: a field --pick may name a record with no lost change, to keep one plugin's value of a field the winner
        // took from another mod (three city worldspaces where one mod filled an empty water field). The record then goes
        // in as the game uses it today, with that one field from the plugin picked.
        var lostKeys = byRecord.Select(g => g.Key).ToHashSet();
        var pickOnly = new HashSet<FormKey>();
        foreach (var fk in picks.Where(pk => pk.Field is not null).Select(pk => pk.FormKey).Distinct())
        {
            if (lostKeys.Contains(fk)) continue;
            string? whyNot = null;
            if (!analysis.WantedTypes.TryGetValue(fk, out var t))
                whyNot = only.Count > 0 ? "none of the --only plugins overrides that record" : "no mod in the load order overrides that record";
            else if (WhyNotBuilt(t) is { } why) whyNot = why;
            if (whyNot is not null)
            {
                foreach (var pk in picks.Where(pk => pk.FormKey == fk && pk.Field is not null)) pk.Why = whyNot;
                Log.Write($"patch: --pick on {fk}: {whyNot}");
                continue;
            }
            targets[fk] = (t!, Analyzer.TypeShort(t!));
            pickOnly.Add(fk);
        }

        // Each plugin's masters, transitively (file names), as the analyzer works them out.
        var byFile = lo.Plugins.ToDictionary(p => p.FileName, StringComparer.OrdinalIgnoreCase);
        var masterMemo = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> MastersOf(PluginInfo p)
        {
            if (masterMemo.TryGetValue(p.FileName, out var set)) return set;
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in p.Masters)
                if (byFile.TryGetValue(m, out var mp)) { set.Add(mp.FileName); set.UnionWith(MastersOf(mp)); }
            return masterMemo[p.FileName] = set;
        }

        // A record reference in report text, as its EditorID (else its FormKey). The EditorID-only cache is made only
        // when a merged list's first new entry is worded, so a patch with no merged lists never builds it.
        ILinkCache? idCache = null;
        string Name(IFormLinkGetter link)
        {
            try
            {
                idCache ??= lo.Plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
                if (idCache.TryResolveIdentifier(link.FormKey, link.Type, out var editorId) && !string.IsNullOrEmpty(editorId)) return editorId;
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"patch: no EditorID for {link.FormKey}: {e.Message}"); }
            return link.FormKey.ToString();
        }

        // Every version of each target, in load order.
        var versions = new Dictionary<FormKey, List<(PluginInfo Plugin, IMajorRecordGetter Rec)>>();
        foreach (var byType in targets.GroupBy(t => t.Value.Getter))
        {
            var want = byType.Select(t => t.Key).ToHashSet();
            foreach (var p in lo.Plugins)
            {
                Analyzer.Where = $"reading {byType.First().Value.ClassName} records from {p.FileName} for the patch";
                foreach (var rec in p.Mod.EnumerateMajorRecords(byType.Key))
                {
                    if (!want.Contains(rec.FormKey)) continue;
                    if (!versions.TryGetValue(rec.FormKey, out var list)) versions[rec.FormKey] = list = new();
                    if (list.Count == 0 || list[^1].Plugin != p) list.Add((p, copyOf(p, rec)));
                }
            }
        }

        // 0.13.0: where each cell sits (interior block, or which worldspace and exterior block), from the last plugin
        // that holds it.
        var cellTargets = targets.Where(t => t.Value.Getter == typeof(ICellGetter)).Select(t => t.Key).ToHashSet();
        if (cellTargets.Count > 0)
            foreach (var p in lo.Plugins)
            {
                Analyzer.Where = $"finding where cells sit in {p.FileName} for the patch";
                FindPlaces(p.Mod, cellTargets, plan.Places);
            }
        // 0.13.0: which cell (persistent or temporary list, or its navmeshes) each placed object and navmesh sits in, from
        // the last plugin that holds it.
        var refTargets = targets.Where(t => typeof(IPlacedGetter).IsAssignableFrom(t.Value.Getter) || t.Value.Getter == typeof(INavigationMeshGetter))
            .Select(t => t.Key).ToHashSet();
        if (refTargets.Count > 0)
            foreach (var p in lo.Plugins)
            {
                Analyzer.Where = $"finding the cells of placed objects and navmeshes in {p.FileName} for the patch";
                foreach (var c in AllCells(p.Mod))
                {
                    foreach (var r in c.Persistent) if (refTargets.Contains(r.FormKey)) plan.RefPlaces[r.FormKey] = new(c.FormKey, true);
                    foreach (var r in c.Temporary) if (refTargets.Contains(r.FormKey)) plan.RefPlaces[r.FormKey] = new(c.FormKey, false);
                    foreach (var n in c.NavigationMeshes) if (refTargets.Contains(n.FormKey)) plan.RefPlaces[n.FormKey] = new(c.FormKey, false, true);
                }
            }
        // 0.19.0: which quest each dialogue topic sits in, and which topic each dialogue line (INFO) sits in, in every
        // plugin that holds it. A record is written inside its parent, so one held under two parents is refused; the last
        // plugin's parent is used (StarfieldPluginCheck NOTES.md, "0.19.0 (GapFix)", Step 4, "DIAL and INFO").
        var dialTargets = targets.Where(t => IsDialog(t.Value.Getter)).Select(t => t.Key).ToHashSet();
        var dialSeen = new Dictionary<FormKey, List<(string Plugin, FormKey Parent)>>();
        if (dialTargets.Count > 0)
            foreach (var p in lo.Plugins)
            {
                Analyzer.Where = $"finding the quests and topics of dialogue in {p.FileName} for the patch";
                FindDialogParents(p, dialTargets, dialSeen);
            }
        foreach (var (k, seen) in dialSeen) plan.DialogParents[k] = seen[^1].Parent;
        string? DialogWhyNot(FormKey k)
        {
            bool isInfo = targets.TryGetValue(k, out var tt) ? tt.Getter == typeof(IDialogResponsesGetter) : false;
            return DialogParentRefusal(isInfo, dialSeen.GetValueOrDefault(k), f => Name(new FormLink<IMajorRecordGetter>(f)));
        }

        foreach (var g in byRecord)
        {
            if (!targets.ContainsKey(g.Key)) continue;
            // 0.20.0 (F2): the changed fields a "Not built" row lists, as on the rows above
            var fwd = g.SelectMany(l => l.Fields.Where(f => !Impact.IsMinor(f)).Select(f => f.Field)).Distinct().ToList();
            if (!versions.TryGetValue(g.Key, out var vs) || vs.Count == 0)
            {
                plan.NotBuilt.Add(new(g.Key, g.First().RecordType, g.First().EditorID, "its versions could not be read again", fwd));
                Log.Write($"patch: {g.First().RecordType} {g.Key} not built: its versions could not be read again");
                continue;
            }
            if (cellTargets.Contains(g.Key) && !plan.Places.ContainsKey(g.Key))
            {
                plan.NotBuilt.Add(new(g.Key, g.First().RecordType, g.First().EditorID, "the cell's place (an interior block or a worldspace) could not be found", fwd));
                Log.Write($"patch: cell {g.Key} not built: no interior block or worldspace holds it");
                continue;
            }
            if (refTargets.Contains(g.Key) && !plan.RefPlaces.ContainsKey(g.Key))
            {
                var kind = targets[g.Key].Getter == typeof(INavigationMeshGetter) ? "navmesh" : "placed object";
                plan.NotBuilt.Add(new(g.Key, g.First().RecordType, g.First().EditorID, $"the {kind}'s cell could not be found", fwd));
                Log.Write($"patch: {kind} {g.Key} not built: no cell holds it");
                continue;
            }
            if (dialTargets.Contains(g.Key) && DialogWhyNot(g.Key) is { } dwhy)
            {
                plan.NotBuilt.Add(new(g.Key, g.First().RecordType, g.First().EditorID, dwhy, fwd));
                Log.Write($"patch: {LogName(g.First().RecordType, g.First().EditorID, g.Key)} not built: {dwhy}");
                continue;
            }
            try { BuildRecord(g.Key, g.ToList(), vs, picks, plan, MastersOf, Name, g.First().RecordType, g.First().EditorID); }
            catch (Exception e) when (Fatal.Recoverable(e) && e is not MeshPickConflict)
            {
                plan.NotBuilt.Add(new(g.Key, g.First().RecordType, g.First().EditorID, $"it could not be built ({WhyText(e, vs)})", fwd));
                Log.Write($"patch: {g.Key} not built: {e}");
            }
        }
        // the records only a field --pick names (above): built the same way, with no lost change to forward
        foreach (var fk in pickOnly)
        {
            string? whyNot = null;
            // code review round 7 of 0.36.0: most records Mutagen can't read aren't among the versions at all
            if (UnreadCopy(lo, fk) is { } unread) whyNot = unread;
            else if (!versions.TryGetValue(fk, out var vs) || vs.Count == 0) whyNot = "its versions could not be read again";
            else if (LoadOrderSetup.IsBlueprint(vs[^1].Plugin.FileName))
                whyNot = $"{LoadOrderSetup.Display(vs[^1].Plugin.FileName)} has its last copy and loads after every plugin, this patch too";
            else if (cellTargets.Contains(fk) && !plan.Places.ContainsKey(fk)) whyNot = "the cell's place (an interior block or a worldspace) could not be found";
            else if (refTargets.Contains(fk) && !plan.RefPlaces.ContainsKey(fk)) whyNot = "the cell that holds it could not be found";
            else if (dialTargets.Contains(fk) && DialogWhyNot(fk) is { } dwhy) whyNot = dwhy;
            else
                try { BuildRecord(fk, new(), vs, picks, plan, MastersOf, Name, targets[fk].ClassName, SafeText.OneLine(vs[^1].Rec.EditorID)); }
                catch (Exception e) when (Fatal.Recoverable(e) && e is not MeshPickConflict)
                {
                    whyNot = $"the record could not be built ({WhyText(e, vs)})";
                    Log.Write($"patch: {fk} (named by --pick) not built: {e}");
                }
            if (whyNot is null) continue;
            // nothing of this record was built, so none of its picks was used
            foreach (var pk in picks.Where(pk => pk.FormKey == fk && pk.Field is not null)) { pk.Used = false; pk.Why = whyNot; }
            Log.Write($"patch: --pick on {fk}: {whyNot}");
        }

        // 0.13.0: a placed object or navmesh can only be written inside its cell, so a cell the patch doesn't hold yet goes
        // in as the game uses it today (the same rule as a worldspace below): no other mod's change to the cell is undone.
        foreach (var r in plan.Records.Where(r => IsCellChild(r.Record)))
            Log.Write($"patch: {(r.Record is INavigationMeshGetter ? "navmesh" : "placed object")} {r.EditorID} [{r.FormKey}] goes in {PlaceOf(plan, r)}");
        var planKeys = plan.Records.Select(r => r.FormKey).ToHashSet();
        var cellsNeeded = plan.Records.Where(r => IsCellChild(r.Record)).Select(r => PlaceOf(plan, r).Cell)
            .Where(c => !planKeys.Contains(c)).ToHashSet();
        if (cellsNeeded.Count > 0)
        {
            var cv = new Dictionary<FormKey, List<(PluginInfo Plugin, IMajorRecordGetter Rec)>>();
            foreach (var p in lo.Plugins)
            {
                Analyzer.Where = $"reading the parent cells of placed objects from {p.FileName} for the patch";
                foreach (var c in AllCells(p.Mod))
                    if (cellsNeeded.Contains(c.FormKey))
                    {
                        if (!cv.TryGetValue(c.FormKey, out var list)) cv[c.FormKey] = list = new();
                        if (list.Count == 0 || list[^1].Plugin != p) list.Add((p, copyOf(p, c)));
                    }
                FindPlaces(p.Mod, cellsNeeded, plan.Places);
            }
            foreach (var c in cellsNeeded)
            {
                var refs = plan.Records.Where(r => IsCellChild(r.Record) && PlaceOf(plan, r).Cell == c).ToList();
                // A cell that can't go in (its versions can't be read again, no plugin places it, or composing today's
                // record fails) takes its objects out with it, each with a row that says which, so one bad cell never
                // stops the whole patch (code review 0.13.0, round 7).
                string? whyNot = !cv.TryGetValue(c, out var vs) || vs.Count == 0 ? $"its cell {c} could not be read again"
                    : !plan.Places.ContainsKey(c) ? $"its cell {c} sits in no interior block or worldspace that a plugin lists"
                    : null;
                IMajorRecord? rec = null;
                Dictionary<string, int>? source = null;
                if (whyNot is null)
                    try { (rec, source, _) = Compose(vs!, new Copies(vs!)); }
                    catch (Exception e) when (Fatal.Recoverable(e))
                    {
                        whyNot = $"its cell {c} could not be built ({WhyText(e, vs!)})";
                        Log.Write($"patch: parent cell {c} could not be built: {e}");
                    }
                if (whyNot is not null)
                {
                    foreach (var o in refs)
                    {
                        plan.Records.Remove(o);
                        plan.NotBuilt.Add(new(o.FormKey, o.RecordType, o.EditorID, whyNot, FieldsOf(o)));
                        Log.Write($"patch: {o.RecordType} {o.FormKey} not built: {whyNot}");
                    }
                    continue;
                }
                var cvs = vs!;
                var edid = cvs[^1].Rec.EditorID;
                plan.Records.Add(new(c, "Cell", edid, rec!, new(), cvs.Select(v => v.Plugin.FileName).ToList(),
                    source!.ToDictionary(s => s.Key, s => cvs[s.Value].Rec), new()) { Parent = true, Versions = cvs.Select(v => v.Rec).ToList(), MadeFrom = MadeFromOf(cvs, []) });
                plan.Notes.RemoveAll(n => n.Contains($"[{c}]") && n.EndsWith("so it is left out"));
                NoteNotBuiltParent(plan, c, ChildrenText(refs.Select(r => r.Record)));
                plan.Notes.Add($"Cell {edid} [{c}] is in the patch as the parent of {ChildrenText(refs.Select(r => r.Record))}: " +
                               "the record as the game uses it today, with no field changed");
                Log.Write($"patch: cell {edid} [{c}] added as the parent of {ChildrenText(refs.Select(r => r.Record))}, as the game uses it today (from {cvs.Count} versions), in {plan.Places[c]}");
            }
        }

        // 0.13.0: an exterior cell can only be written inside its worldspace, so a worldspace the patch doesn't hold yet
        // goes in as the game uses it today (each field from the last plugin that supplies it): no other mod's change to
        // the worldspace is undone, and nothing of its own is changed.
        foreach (var r in plan.Records.Where(r => r.Record is ICellGetter).ToList())
            Log.Write($"patch: cell {r.EditorID} [{r.FormKey}] goes in {plan.Places[r.FormKey]}");
        planKeys = plan.Records.Select(r => r.FormKey).ToHashSet();
        var worldsNeeded = plan.Records.Where(r => r.Record is ICellGetter).Select(r => plan.Places[r.FormKey].World).OfType<FormKey>()
            .Where(w => !planKeys.Contains(w)).ToHashSet();
        if (worldsNeeded.Count > 0)
        {
            var wv = new Dictionary<FormKey, List<(PluginInfo Plugin, IMajorRecordGetter Rec)>>();
            foreach (var p in lo.Plugins)
            {
                Analyzer.Where = $"reading the worldspaces of patched cells from {p.FileName} for the patch";
                foreach (var w in p.Mod.Worldspaces)
                    if (worldsNeeded.Contains(w.FormKey))
                    {
                        if (!wv.TryGetValue(w.FormKey, out var list)) wv[w.FormKey] = list = new();
                        list.Add((p, copyOf(p, w)));
                    }
            }
            foreach (var w in worldsNeeded)
            {
                var cells = plan.Records.Where(r => r.Record is ICellGetter && plan.Places[r.FormKey].World == w).ToList();
                if (!wv.TryGetValue(w, out var vs) || vs.Count == 0)
                {
                    // can't happen when the cell was found in it; keep the patch writable by leaving its cells out
                    DropCellsOfLostWorld(plan, w, cells);
                    continue;
                }
                IMajorRecord rec;
                Dictionary<string, int> source;
                // composing today's worldspace can fail as a record's own build can: its cells then leave the patch, each
                // explained, and the rest of the patch is still written (code review 0.13.0, round 7)
                try { (rec, source, _) = Compose(vs, new Copies(vs)); }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    Log.Write($"patch: parent worldspace {w} could not be built: {e}");
                    DropCellsOfLostWorld(plan, w, cells, $"could not be built ({WhyText(e, vs)})");
                    continue;
                }
                var edid = vs[^1].Rec.EditorID;
                plan.Records.Add(new(w, "Worldspace", edid, rec, new(), vs.Select(v => v.Plugin.FileName).ToList(),
                    source.ToDictionary(s => s.Key, s => vs[s.Value].Rec), new()) { Parent = true, Versions = vs.Select(v => v.Rec).ToList(), MadeFrom = MadeFromOf(vs, []) });
                // it may have been left out above as equal to today's record; it is in now, as the cells' parent
                plan.Notes.RemoveAll(n => n.Contains($"[{w}]") && n.EndsWith("so it is left out"));
                // a worldspace whose own build failed keeps its "Not built" row, which now says it is in only as a parent
                NoteNotBuiltParent(plan, w, $"{cells.Count} patched cell{(cells.Count == 1 ? "" : "s")}");
                plan.Notes.Add($"Worldspace {edid} [{w}] is in the patch as the parent of {cells.Count} patched cell{(cells.Count == 1 ? "" : "s")}: " +
                               "the record as the game uses it today, with no field changed");
                Log.Write($"patch: worldspace {edid} [{w}] added as the parent of {cells.Count} cell(s), as the game uses it today (from {vs.Count} versions)");
            }
        }
        // 0.19.0: a dialogue line (INFO) can only be written inside its topic, and a topic inside its quest, so a parent the
        // patch doesn't hold yet goes in as the game uses it today (as a parent cell does), its own child lists emptied:
        // the patch writes only its own topics and lines inside it. Lines first, so a topic added for them gets its quest.
        AddDialogParents(plan, lo, typeof(IDialogResponsesGetter), typeof(IDialogTopicGetter), "topic", dialSeen, Name, copyOf);
        AddDialogParents(plan, lo, typeof(IDialogTopicGetter), typeof(IQuestGetter), "quest", dialSeen, Name, copyOf);
        if (plan.Records.Any(r => r.Record is IWorldspaceGetter))
            plan.Notes.Add("Worldspaces go in without their large-reference table (RNAM) and cell offsets (OFST, CLSZ), as Creation Kit overrides do: " +
                           "they index objects and cells of the plugin that holds them, which a patch doesn't have");
        // a record built first and then left out with its parent cell or worldspace takes its picks' rows with it: those
        // picks weren't used after all (code review 0.13.0, round 8)
        UnusePicksOfLeftOut(plan, picks);
        // a pick on a record that isn't built (dialogue, NAVI, a BlueprintShips winner, a cell with no place) says so in
        // its "was not used" warning, rather than the general text (code review 0.13.0, round 7)
        foreach (var pk in picks.Where(pk => !pk.Used && pk.Why is null))
            if (plan.NotBuilt.FirstOrDefault(r => r.FormKey == pk.FormKey) is { } nb)
                pk.Why = $"that record isn't built: {nb.Why}";
            else pk.Why = UnreadCopy(lo, pk.FormKey);   // 0.36.1: a whole-record pick too, when a copy can't be read
        return plan;
    }

    /// <summary>Nothing of a refused record is in the patch, so no choice for it was used, and none for a field ranked above one for the whole record.</summary>
    internal static void UnusePicksOfLeftOut(Plan plan, List<Pick> picks)
    {
        var inPatch = plan.Records.Where(r => !r.Parent).Select(r => r.FormKey).ToHashSet();   // a refused record can be in only as a parent
        var leftOut = plan.NotBuilt.Select(r => r.FormKey).Where(k => !inPatch.Contains(k)).ToHashSet();
        plan.Choices.RemoveAll(c => leftOut.Contains(c.FormKey));
        foreach (var pk in picks.Where(pk => (pk.Used || pk.Field is null) && leftOut.Contains(pk.FormKey)))
        {
            pk.Used = false;
            pk.Why = null;
        }
    }

    /// <summary>0.36.1: takes a planned record out because it has a link that can't be renumbered for the patch (PatchLinks) or
    /// a field that can't be written (PatchFields), and with it every record that is written inside it.</summary>
    internal static void DropRefused(Plan plan, FormKey key, string why)
    {
        if (plan.Records.FirstOrDefault(r => r.FormKey == key) is not { } r) return;   // it went with its parent
        plan.Records.Remove(r);
        plan.NotKept.Add($"{LogName(r.RecordType, r.EditorID, key)}: {why}");
        Log.Write($"patch: {LogName(r.RecordType, r.EditorID, key)} not built: {why}");
        if (r.Parent)
        {
            ForgetParent(plan, key);
            plan.Notes.Add($"{r.RecordType} {r.EditorID} [{key}] was needed only as the parent of patched records, but {why}, so it is left out with them");
        }
        else plan.NotBuilt.Add(new(key, r.RecordType, r.EditorID, why, FieldsOf(r)));
        if (r.Record is IWorldspaceGetter)
            DropCellsOfLostWorld(plan, key, plan.Records.Where(c => c.Record is ICellGetter && plan.Places[c.FormKey].World == key).ToList(), $"can't go in the patch ({why})");
        else if (r.Record is ICellGetter)
            foreach (var o in plan.Records.Where(o => IsCellChild(o.Record) && PlaceOf(plan, o).Cell == key).ToList())
            {
                plan.Records.Remove(o);
                plan.NotBuilt.Add(new(o.FormKey, o.RecordType, o.EditorID, $"its cell {key} can't go in the patch ({why})", FieldsOf(o)));
            }
        else if (r.Record is IQuestGetter)
            DropDialogChildren(plan, plan.Records.Where(t => t.Record is IDialogTopicGetter && DialogParentOf(plan, t) == key).ToList(), $"its quest {key} can't go in the patch ({why})");
        else if (r.Record is IDialogTopicGetter)
            DropDialogChildren(plan, plan.Records.Where(l => l.Record is IDialogResponsesGetter && DialogParentOf(plan, l) == key).ToList(), $"its topic {key} can't go in the patch ({why})");

        // a parent that is in the patch only for records that have now left it leaves too, and then its own parent
        while (plan.Records.FirstOrDefault(p => p.Parent && !plan.Records.Any(c => ParentOf(plan, c) == p.FormKey)) is { } empty)
        {
            plan.Records.Remove(empty);
            ForgetParent(plan, empty.FormKey);
            Log.Write($"patch: {LogName(empty.RecordType, empty.EditorID, empty.FormKey)} left out: no record inside it is patched any more");
        }
    }

    /// <summary>Takes back what the report says of a record that was in the patch only as a parent: its note, and the end of
    /// its "Not built" row when it has one.</summary>
    static void ForgetParent(Plan plan, FormKey key)
    {
        plan.Notes.RemoveAll(n => n.Contains($"[{key}] is in the patch as the parent of "));
        for (int k = 0; k < plan.NotBuilt.Count; k++)
            if (plan.NotBuilt[k].FormKey == key && plan.NotBuilt[k].Why.IndexOf(ParentNoteMid, StringComparison.Ordinal) is >= 0 and var at)
                plan.NotBuilt[k] = plan.NotBuilt[k] with { Why = plan.NotBuilt[k].Why[..at] };
    }

    /// <summary>The record a planned one is written inside, or null at the top level or for an interior cell.</summary>
    static FormKey? ParentOf(Plan plan, PatchRecord r) =>
        IsCellChild(r.Record) ? PlaceOf(plan, r).Cell
        : r.Record is ICellGetter ? plan.Places[r.FormKey].World
        : r.Record is IDialogTopicGetter or IDialogResponsesGetter ? DialogParentOf(plan, r) : null;

    /// <summary>Why a pick on a record can't be used when Mutagen can't read a plugin's copy of it (the last such plugin
    /// is named), or null when every copy was read.</summary>
    static string? UnreadCopy(LoadOrderSetup lo, FormKey fk) =>
        lo.Plugins.LastOrDefault(p => SfModCheck.ReadRepair.LeftOutOf(p.Mod).Contains(fk)) is { } unread
            ? $"Mutagen can't read {unread.FileName}'s copy of it, so a patch could undo that copy" : null;

    /// <summary>A cell (or worldspace) whose own build failed (a "Not built" row) can still be needed as the parent of
    /// patched placed objects or navmeshes (or of patched cells). It then goes in as the game uses it today, and its row
    /// says so, so the report doesn't seem to list it twice for no reason: its own lost changes still need redoing (code
    /// review 0.13.0, rounds 1 and 7).</summary>
    internal static void NoteNotBuiltParent(Plan plan, FormKey cell, string children)
    {
        for (int k = 0; k < plan.NotBuilt.Count; k++)
            if (plan.NotBuilt[k].FormKey == cell)
                plan.NotBuilt[k] = plan.NotBuilt[k] with { Why = plan.NotBuilt[k].Why + ParentNoteMid + $"{children}, " +
                    "as the game uses it today, so its own lost changes are still not patched" };
    }

    const string ParentNoteMid = "; it is in the patch only as the parent of ";

    /// <summary>The place of a planned placed object or navmesh. Every one gets its place when it is planned, so a missing
    /// one is a bug in sf-mod-check: it stops the run with a message that names the record and says to report it, rather
    /// than a bare KeyNotFoundException or an object written without its cell (code review 0.13.0, round 5).</summary>
    internal static RefPlace PlaceOf(Plan plan, PatchRecord r) =>
        plan.RefPlaces.TryGetValue(r.FormKey, out var at) ? at
        : throw new InvalidOperationException($"{r.RecordType} {(r.EditorID is { Length: > 0 } id ? SafeText.OneLine(id) + " " : "")}[{r.FormKey}] has no planned place in a cell. " +
                                              "This is a bug in sf-mod-check: please report it with the --log file");

    /// <summary>The version that brought in the value version <paramref name="at"/> holds: the earliest of the versions
    /// before it that hold the same value without a break (0 when it is the record's first version's value), so a plugin
    /// that only carried another plugin's value forward isn't credited with the change; a field --pick's row uses it to
    /// name whose change it drops (code review 0.13.0, round 5).</summary>
    internal static int IntroducedAt(Func<int, object?> held, int at)
    {
        var v = held(at);
        // the first version's value, held again after a plugin changed it, is nobody's change (code review 0.13.0, round 6)
        if (FieldCompare.DeepEq(held(0), v, 0)) return 0;
        while (at > 0 && FieldCompare.DeepEq(held(at - 1), v, 0)) at--;
        return at;
    }

    /// <summary>The worldspace of these patched cells could not be read again: the cells and their placed objects and
    /// navmeshes leave the patch, each explained once. A cell with lost changes of its own gets a "Not built" row (or its
    /// existing row corrected); a cell that was there only as a parent gets a note instead, since it had no changes of
    /// its own to redo and its objects' rows say what was lost (code review 0.13.0, rounds 2 and 3).</summary>
    internal static void DropCellsOfLostWorld(Plan plan, FormKey world, List<PatchRecord> cells, string failed = "could not be read again")
    {
        foreach (var c in cells)
        {
            plan.Records.Remove(c);
            // every planned placed object and navmesh has its place (set when it was planned), as in the parent-cell step:
            // a missing one is a bug and fails loudly rather than leaving an object without its cell (round 4)
            var objs = plan.Records.Where(o => IsCellChild(o.Record) && PlaceOf(plan, o).Cell == c.FormKey).ToList();
            // a parent cell noted earlier as "in the patch only as the parent" gets its one row corrected
            if (!NoteParentDropped(plan, c.FormKey, world, failed))
            {
                if (c.Parent)
                    plan.Notes.Add($"Cell {c.EditorID} [{c.FormKey}] was needed only as the parent of {ChildrenText(objs.Select(o => o.Record))}, " +
                                   $"but its worldspace {world} {failed}, so it is left out with them (it has no changes of its own)");
                else
                    plan.NotBuilt.Add(new(c.FormKey, c.RecordType, c.EditorID, $"its worldspace {world} {failed}", FieldsOf(c)));
            }
            Log.Write($"patch: cell {c.EditorID} [{c.FormKey}] left out: its worldspace {world} {failed}");
            foreach (var o in objs)
            {
                plan.Records.Remove(o);
                plan.NotBuilt.Add(new(o.FormKey, o.RecordType, o.EditorID, $"the worldspace {world} of its cell {failed}", FieldsOf(o)));
                Log.Write($"patch: {o.RecordType} {o.FormKey} not built: the worldspace {world} of its cell {failed}");
            }
        }
    }

    /// <summary>A parent cell left out after all, because its worldspace could not be read again (or built, <paramref
    /// name="failed"/>): its note in Notes goes, and a "Not built" row NoteNotBuiltParent marked is corrected instead of a
    /// second row being added. True when such a row was there (code review 0.13.0, rounds 2 and 7).</summary>
    internal static bool NoteParentDropped(Plan plan, FormKey cell, FormKey world, string failed = "could not be read again")
    {
        plan.Notes.RemoveAll(n => n.StartsWith("Cell ") && n.Contains($"[{cell}] is in the patch as the parent of "));
        bool had = false;
        for (int k = 0; k < plan.NotBuilt.Count; k++)
            if (plan.NotBuilt[k].FormKey == cell)
            {
                var why = plan.NotBuilt[k].Why;
                var at = why.IndexOf(ParentNoteMid, StringComparison.Ordinal);
                if (at >= 0) why = why[..at];
                plan.NotBuilt[k] = plan.NotBuilt[k] with { Why = why + $"; it was needed as the parent of patched objects, but its worldspace {world} {failed}, so it isn't in the patch" };
                had = true;
            }
        return had;
    }

    /// <summary>A dialogue topic or line (INFO): a record written inside a quest's or topic's group (0.19.0).</summary>
    static bool IsDialog(Type getter) => getter == typeof(IDialogTopicGetter) || getter == typeof(IDialogResponsesGetter);

    /// <summary>Records, for each wanted topic, the quest it sits in, and for each wanted dialogue line (INFO), the topic
    /// it sits in, in one plugin (once per plugin, in load order).</summary>
    static void FindDialogParents(PluginInfo p, HashSet<FormKey> want, Dictionary<FormKey, List<(string Plugin, FormKey Parent)>> seen)
    {
        void Add(FormKey k, FormKey parent)
        {
            if (!seen.TryGetValue(k, out var list)) seen[k] = list = new();
            if (list.Count == 0 || list[^1].Plugin != p.FileName) list.Add((p.FileName, parent));
        }
        foreach (var q in p.Mod.Quests)
            foreach (var t in q.DialogTopics)
            {
                if (want.Contains(t.FormKey)) Add(t.FormKey, q.FormKey);
                foreach (var i in t.Responses) if (want.Contains(i.FormKey)) Add(i.FormKey, t.FormKey);
            }
    }

    /// <summary>Why a dialogue line (INFO) or topic can't be written inside one parent: no plugin holds it under one, or
    /// two plugins hold it under different ones (the Step 4 texts). Null when it has one parent.</summary>
    internal static string? DialogParentRefusal(bool isInfo, List<(string Plugin, FormKey Parent)>? seen, Func<FormKey, string> name)
    {
        if (seen is null || seen.Count == 0)
            return isInfo ? "no topic holds this dialogue line in any plugin" : "no quest holds this topic in any plugin";
        var a = seen[0];
        var bi = seen.FindIndex(s => s.Parent != a.Parent);
        if (bi < 0) return null;
        var b = seen[bi];
        return isInfo
            ? $"this dialogue line sits under topic {name(a.Parent)} in {a.Plugin} and topic {name(b.Parent)} in {b.Plugin}; a line can't be in two topics, so it is not patched: sf-mod-check can't move a line to another topic yet"
            : $"this topic belongs to quest {name(a.Parent)} in {a.Plugin} and quest {name(b.Parent)} in {b.Plugin}; a topic can't be in two quests, so it is not patched";
    }

    /// <summary>The parent a planned topic or dialogue line is written inside. Every one gets it when it is planned, so a
    /// missing one is a bug (as PlaceOf).</summary>
    internal static FormKey DialogParentOf(Plan plan, PatchRecord r) =>
        plan.DialogParents.TryGetValue(r.FormKey, out var at) ? at
        : throw new InvalidOperationException($"{r.RecordType} {(r.EditorID is { Length: > 0 } id ? SafeText.OneLine(id) + " " : "")}[{r.FormKey}] has no planned quest or topic. " +
                                              "This is a bug in sf-mod-check: please report it with the --log file");

    /// <summary>"2 patched dialogue lines" or "1 patched topic": what a parent topic or quest is in the patch for.</summary>
    internal static string DialogChildrenText(IEnumerable<PatchRecord> children)
    {
        var list = children.ToList();
        int lines = list.Count(x => x.Record is IDialogResponsesGetter), topics = list.Count - lines;
        var parts = new List<string>();
        if (topics > 0) parts.Add($"{topics} patched topic{(topics == 1 ? "" : "s")}");
        if (lines > 0) parts.Add($"{lines} patched dialogue line{(lines == 1 ? "" : "s")}");
        return parts.Count > 0 ? string.Join(" and ", parts) : "patched dialogue";
    }

    /// <summary>0.19.0: adds the parent (a topic for dialogue lines, a quest for topics) of each planned child the patch
    /// doesn't hold yet, as the game uses it today with its own child lists emptied, like a parent cell. A parent that
    /// can't be found or built takes its children out with it, each explained, and a topic taken out takes its lines.</summary>
    static void AddDialogParents(Plan plan, LoadOrderSetup lo, Type childType, Type parentType, string parentWord,
        Dictionary<FormKey, List<(string Plugin, FormKey Parent)>> dialSeen, Func<IFormLinkGetter, string> name, Func<PluginInfo, IMajorRecordGetter, IMajorRecordGetter> copyOf)
    {
        var planKeys = plan.Records.Select(r => r.FormKey).ToHashSet();
        var children = plan.Records.Where(r => childType.IsInstanceOfType(r.Record)).ToList();
        foreach (var r in children) Log.Write($"patch: {LogName(r.RecordType, r.EditorID, r.FormKey)} goes in {parentWord} {DialogParentOf(plan, r)}");
        var needed = children.Select(r => DialogParentOf(plan, r)).Where(k => !planKeys.Contains(k)).ToHashSet();
        if (needed.Count == 0) return;
        bool topics = parentType == typeof(IDialogTopicGetter);
        var pv = new Dictionary<FormKey, List<(PluginInfo Plugin, IMajorRecordGetter Rec)>>();
        var questsWanted = topics ? needed.Where(k => !dialSeen.ContainsKey(k)).ToHashSet() : new();
        foreach (var p in lo.Plugins)
        {
            Analyzer.Where = $"reading the parent {parentWord}s of patched dialogue from {p.FileName} for the patch";
            foreach (var rec in p.Mod.EnumerateMajorRecords(parentType))
                if (needed.Contains(rec.FormKey))
                {
                    if (!pv.TryGetValue(rec.FormKey, out var list)) pv[rec.FormKey] = list = new();
                    if (list.Count == 0 || list[^1].Plugin != p) list.Add((p, copyOf(p, rec)));
                }
            // a parent topic's own quest, for the quest pass
            if (questsWanted.Count > 0) FindDialogParents(p, questsWanted, dialSeen);
        }
        foreach (var k in needed)
        {
            var kids = children.Where(r => DialogParentOf(plan, r) == k).ToList();
            var kidsText = DialogChildrenText(kids);
            string? whyNot = !pv.TryGetValue(k, out var vs) || vs.Count == 0 ? $"its {parentWord} {k} could not be found" : null;
            if (whyNot is null && topics)
            {
                if (DialogParentRefusal(false, dialSeen.GetValueOrDefault(k), f => name(new FormLink<IQuestGetter>(f))) is { } refusal)
                    whyNot = $"its topic {k} can't be written: {refusal}";
                else plan.DialogParents[k] = dialSeen[k][^1].Parent;
            }
            IMajorRecord? rec = null;
            Dictionary<string, int>? source = null;
            Copies? copies = null;
            if (whyNot is null)
                try
                {
                    if (ComposeFailsForTest.Value?.Invoke(k) == true) throw new InvalidOperationException("test: compose fails");
                    (rec, source, _) = Compose(vs!, copies = new Copies(vs!));
                    ClearChildRecords(rec);
                }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    whyNot = $"its {parentWord} {k} could not be built ({WhyText(e, vs!)})";
                    Log.Write($"patch: parent {parentWord} {k} could not be built: {e}");
                }
            if (whyNot is not null) { DropDialogChildren(plan, kids, whyNot); continue; }
            var pvs = vs!;
            var edid = pvs[^1].Rec.EditorID;
            var type = Analyzer.TypeShort(parentType);
            var built = copies!.BuiltFrom(source!, new Dictionary<string, object>());
            plan.Records.Add(new(k, type, edid, rec!, new(), pvs.Select(v => v.Plugin.FileName).ToList(),
                source!.Where(s => !built.ContainsKey(s.Key)).ToDictionary(s => s.Key, s => pvs[s.Value].Rec), new()) { Parent = true, Built = built, Versions = pvs.Select(v => v.Rec).ToList(), MadeFrom = MadeFromOf(pvs, []) });
            plan.Notes.AddRange(copies.LeftOut(edid, rec!));
            plan.Notes.RemoveAll(n => n.Contains($"[{k}]") && n.EndsWith("so it is left out"));
            NoteNotBuiltParent(plan, k, kidsText);
            plan.Notes.Add($"{type} {edid} [{k}] is in the patch as the parent of {kidsText}: the record as the game uses it today, with no field changed");
            Log.Write($"patch: {parentWord} {edid} [{k}] added as the parent of {kidsText}, as the game uses it today (from {pvs.Count} versions)");
        }
    }

    /// <summary>Takes planned topics or dialogue lines out with a parent that can't go in: a record with changes of its
    /// own gets a "Not built" row, one that was only a parent gets a note, and a topic's lines go with it.</summary>
    static void DropDialogChildren(Plan plan, List<PatchRecord> kids, string why)
    {
        foreach (var o in kids)
        {
            if (!plan.Records.Remove(o)) continue;
            if (o.Parent)
            {
                // a topic added as a parent in the line pass and dropped in the quest pass: its "is in the patch" note
                // goes, and a "Not built" row NoteNotBuiltParent marked is corrected (code review 0.19.0, round 3)
                plan.Notes.RemoveAll(n => n.Contains($"[{o.FormKey}] is in the patch as the parent of "));
                bool had = false;
                for (int k = 0; k < plan.NotBuilt.Count; k++)
                    if (plan.NotBuilt[k].FormKey == o.FormKey)
                    {
                        var w = plan.NotBuilt[k].Why;
                        var at = w.IndexOf(ParentNoteMid, StringComparison.Ordinal);
                        if (at >= 0) w = w[..at];
                        plan.NotBuilt[k] = plan.NotBuilt[k] with { Why = w + $"; it was needed as the parent of patched dialogue, but {why}, so it isn't in the patch" };
                        had = true;
                    }
                if (!had)
                    plan.Notes.Add($"{o.RecordType} {o.EditorID} [{o.FormKey}] was needed only as the parent of patched dialogue, but {why}, so it is left out with it");
            }
            else
                plan.NotBuilt.Add(new(o.FormKey, o.RecordType, o.EditorID, why, FieldsOf(o)));
            Log.Write($"patch: {LogName(o.RecordType, o.EditorID, o.FormKey)} left out: {why}");
            if (o.Record is IDialogTopicGetter)
            {
                var lines = plan.Records.Where(r => r.Record is IDialogResponsesGetter && DialogParentOf(plan, r) == o.FormKey).ToList();
                DropDialogChildren(plan, lines, $"its topic {o.FormKey} is not in the patch ({why})");
            }
        }
    }

    /// <summary>"2 patched placed objects and 1 patched navmesh": what a parent cell is in the patch for.</summary>
    internal static string ChildrenText(IEnumerable<IMajorRecordGetter> children)
    {
        var list = children.ToList();
        int navs = list.Count(x => x is INavigationMeshGetter), refs = list.Count - navs;
        var parts = new List<string>();
        if (refs > 0) parts.Add($"{refs} patched placed object{(refs == 1 ? "" : "s")}");
        if (navs > 0) parts.Add($"{navs} patched navmesh{(navs == 1 ? "" : "es")}");
        // a parent whose children already left the plan (round 4): never an empty "the parent of , ..."
        return parts.Count > 0 ? string.Join(" and ", parts) : "patched objects";
    }

    /// <summary>Every cell one plugin holds: interior cells, and each worldspace's persistent cell and exterior cells.</summary>
    internal static IEnumerable<ICellGetter> AllCells(IStarfieldModGetter mod) => AllCellsWithWorld(mod).Select(c => c.Cell);

    /// <summary>0.27.0 (cell): every cell one plugin holds with the worldspace it sits in (null for an interior cell) and
    /// whether it is the worldspace's persistent cell, in the same order as AllCells.</summary>
    internal static IEnumerable<(ICellGetter Cell, IWorldspaceGetter? World, bool Top)> AllCellsWithWorld(IStarfieldModGetter mod)
    {
        foreach (var b in mod.Cells)
            foreach (var s in b.SubBlocks)
                foreach (var c in s.Cells) yield return (c, null, false);
        foreach (var w in mod.Worldspaces)
        {
            if (w.TopCell is { } tc) yield return (tc, w, true);
            foreach (var b in w.SubCells)
                foreach (var s in b.Items)
                    foreach (var c in s.Items) yield return (c, w, false);
        }
    }

    /// <summary>Records where each wanted cell sits in one plugin (an interior block, a worldspace's persistent cell or
    /// an exterior block). A later plugin's place replaces an earlier one's.</summary>
    static void FindPlaces(IStarfieldModGetter mod, HashSet<FormKey> want, Dictionary<FormKey, CellPlace> places)
    {
        foreach (var b in mod.Cells)
            foreach (var s in b.SubBlocks)
                foreach (var c in s.Cells)
                    if (want.Contains(c.FormKey)) places[c.FormKey] = new(null, false, b.BlockNumber, s.BlockNumber, 0, 0, 0, 0);
        foreach (var w in mod.Worldspaces)
        {
            if (w.TopCell is { } tc && want.Contains(tc.FormKey)) places[tc.FormKey] = new(w.FormKey, true, 0, 0, 0, 0, 0, 0);
            foreach (var b in w.SubCells)
                foreach (var s in b.Items)
                    foreach (var c in s.Items)
                        if (want.Contains(c.FormKey))
                            places[c.FormKey] = new(w.FormKey, false, 0, 0, b.BlockNumberX, b.BlockNumberY, s.BlockNumberX, s.BlockNumberY);
        }
    }

    // A deep copy per version, made only when one of its fields is needed.
    // 0.38.0: a partial quest's copy has the script property values the game uses, not its own (PartialQuest).
    sealed class Copies(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> versions)
    {
        readonly Dictionary<int, IMajorRecord> made = new();
        /// <summary>Null for every record that isn't a quest with such a copy.</summary>
        public PartialQuest? Quest { get; } = PartialQuest.Of(versions, why => throw new InvalidOperationException(why));   // the record isn't built, and its row says why
        public IMajorRecord Of(int i)
        {
            if (made.TryGetValue(i, out var c)) return c;
            c = CopyOf(versions[i].Rec);
            if (Quest is not null && FieldCompare.IsPartial(versions[i].Rec) && c is Quest q) q.VirtualMachineAdapter = Quest.Used(i)?.DeepCopy();
            return made[i] = c;
        }
        /// <summary>What the read-back compares: a value that is in no plugin as it stands, so it can't be compared with one.</summary>
        public Dictionary<string, object> BuiltFrom(Dictionary<string, int> source, IReadOnlyDictionary<string, object> built)
        {
            var all = new Dictionary<string, object>(built);
            if (Quest is not null && !all.ContainsKey(PartialQuest.Field) && source.TryGetValue(PartialQuest.Field, out var at) && FieldCompare.IsPartial(versions[at].Rec)
                && Quest.Used(at) is { } used) all[PartialQuest.Field] = used;
            return all;
        }
        /// <summary>The report's lines on the values that are left out: one for each partial copy, with what the game has
        /// today and, when the patch's record rec has something else there, that too.</summary>
        public IEnumerable<string> LeftOut(string? editorId, IMajorRecordGetter rec)
        {
            string Then(UnusedValue u) => PartialQuest.ValueIn((rec as IQuestGetter)?.VirtualMachineAdapter, u) is { } v && v != u.Used ? $"; the patch has {v}" : "";
            for (int i = 0; Quest is not null && i < versions.Count; i++)
                if (Quest.Unused(i) is { Count: > 0 } l)
                    yield return $"Quest {editorId} [{versions[i].Rec.FormKey}]: {versions[i].Plugin.FileName}'s script property value{(l.Count == 1 ? " is" : "s are")} left out, because {PartialQuest.Fact}; in parentheses: what the game has without the patch: " +
                                 string.Join("; ", l.Take(5).Select(u => $"{u.Holds} ({u.Instead}{Then(u)})")) + (l.Count > 5 ? $"; and {l.Count - 5} more" : "");
        }
    }

    /// <summary>Tests only: makes Compose fail for the records it returns true for, in the calling test's own flow
    /// (AsyncLocal), so the paths that keep the patch writable when a record can't be built can be run (code review
    /// 0.13.0, round 7). Always null in a real run.</summary>
    internal static readonly AsyncLocal<Func<FormKey, bool>?> ComposeFailsForTest = new();

    /// <summary>For a test: the written patch reads back with a difference (no plugin is known to cause one).</summary>
    internal static readonly AsyncLocal<bool> ReadBackFailsForTest = new();

    const string InPartWords = "a partial form holds only part of";

    /// <summary>0.36.0: a partial form holds only part of a field that several subrecords make up (a model's light layer
    /// without its mesh). Taking the field from it would lose the earlier copy's parts, so the record is not built.
    /// The same goes for a copy Mutagen can't read (RefuseUnread). The message is the whole reason.</summary>
    sealed class RefusedException(string message) : Exception(message);

    /// <summary>Why a record of these versions couldn't be built. 0.36.1: Mutagen's error on a field it
    /// can't read names neither the plugin nor the field, so every such copy is named before the error.</summary>
    static string WhyText(Exception e, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> vs)
    {
        if (e is RefusedException) return SafeText.OneLine(e.Message);
        var unread = vs.Select(v => (v.Plugin.FileName, Fields: FullRead.UnreadFields(v.Rec))).Where(v => v.Fields.Count > 0)
            .Select(v => $"{string.Join(", ", v.Fields)} in {v.FileName}'s copy of it").ToList();
        return $"{(unread.Count > 0 ? $"Mutagen can't read {string.Join(" and ", unread)}: " : "")}{e.GetType().Name}: {SafeText.OneLine(e.Message)}";
    }

    static void RefuseHeldInPart(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> vs, PropertyInfo[] fields, int after, bool olderToo = false)
    {
        var copies = vs.Select(v => v.Rec).ToList();
        foreach (var p in fields)
            if (FieldCompare.HeldInPart(copies, p, after, olderToo) is { } h)
                throw new RefusedException($"{InPartWords} {h.Field}: the copy in {vs[h.At].Plugin.FileName} leaves out {h.Text}, which {vs[h.From].Plugin.FileName}'s copy has");
        foreach (var p in fields)
            foreach (var (_, why) in FieldCompare.InDoubt(vs, p, after, olderToo))
                throw new RefusedException($"it isn't known whether a partial form sets {Misread.NameOf(p)}: {why}");
    }

    /// <summary>Code review round 6 of 0.36.0: a cell, worldspace, topic or quest that Mutagen can't read stays in the read
    /// with only its EditorID (ReadRepair.LeftOut), so a patch made from that copy would undo what the plugin does.</summary>
    static void RefuseUnread(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> vs, int from)
    {
        foreach (var v in vs.Skip(from))
            if (SfModCheck.ReadRepair.LeftOutOf(v.Plugin.Mod).Contains(v.Rec.FormKey))
                throw new RefusedException($"Mutagen can't read {v.Plugin.FileName}'s copy of it, so a patch would undo that copy");
    }

    /// <summary>The last full version, which the later (partial) ones are laid over.</summary>
    static int BaseOf(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> vs) => Math.Max(0, vs.FindLastIndex(v => !FieldCompare.IsPartial(v.Rec)));

    /// <summary>The record as the game uses it today: the last full version, with each later (partial) version's own
    /// fields laid over it. Source says which version each field's value comes from (an index into vs).</summary>
    static (IMajorRecord Rec, Dictionary<string, int> Source, PropertyInfo[] Fields) Compose(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> vs, Copies copies)
    {
        if (ComposeFailsForTest.Value is { } fails && fails(vs[^1].Rec.FormKey))
            throw new InvalidOperationException("made to fail by a test");
        int baseIdx = BaseOf(vs);
        RefuseUnread(vs, baseIdx);
        var rec = CopyOf(vs[baseIdx].Rec);
        // Only fields the record really stores: a reader's own bookkeeping (QuestBinaryOverlay.QuestSubGroupTriggerSpecs,
        // where in the file a group starts) has no counterpart in the record and is never copied.
        var getterFields = FieldCompare.Fields(vs[^1].Rec.GetType())
            .Where(p => p.Name == "MajorRecordFlagsRaw" || rec.GetType().GetProperty(p.Name) is not null).ToArray();
        RefuseHeldInPart(vs, getterFields, baseIdx);
        // Values are compared as the plugins hold them, the way conflict compares them, never as Mutagen's in-memory
        // copies (an empty list and no list read back the same).
        var source = getterFields.ToDictionary(p => p.Name, _ => baseIdx);
        for (int j = baseIdx + 1; j < vs.Count; j++)
            foreach (var p in getterFields)
                if (FieldCompare.Provides(copies.Quest, j, vs[j].Rec, p, out _))
                {
                    if (!SetField(rec, p.Name, copies.Of(j))) throw new InvalidOperationException($"field {Misread.NameOf(p)} can't be set");
                    source[p.Name] = j;
                }
        rec.MajorRecordFlagsRaw &= ~PartialFlag;
        return (rec, source, getterFields);
    }

    static void BuildRecord(FormKey fk, List<LostChange> lost, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> vs, List<Pick> picks, Plan plan,
        Func<PluginInfo, HashSet<string>> mastersOf, Func<IFormLinkGetter, string> name, string recordType, string? editorId)
    {
        var copies = new Copies(vs);
        var (rec, source, getterFields) = Compose(vs, copies);
        // an older partial copy too: its value of the field may be the one to forward
        RefuseHeldInPart(vs, getterFields, -1, olderToo: true);
        RefuseUnread(vs, 0);   // --pick may name an older copy
        var byName = getterFields.ToDictionary(p => p.Name);
        // the fields go by Mutagen's names here; what is typed or shown has the names of Misread.NameOf (0.38.1)
        string Shown(string field) => Misread.NameOf(rec.GetType(), field);
        foreach (var pk in picks.Where(pk => pk.FormKey == fk && pk.Typed is not null))
            if (getterFields.FirstOrDefault(p => Shown(p.Name) != p.Name && Shown(p.Name) == pk.Typed) is { } renamed) pk.Field = renamed.Name;
            else if (Misread.NoSuchField(getterFields, pk.Typed!) is { } old) (pk.Field, pk.Why) = ("", old);
        var today = new Dictionary<string, int>(source);
        object? Held(string field, int i) => HiddenCompare.Field(vs[i].Rec, field, FieldCompare.Get(copies.Quest, i, byName[field], vs[i].Rec));
        bool Gives(int i, PropertyInfo p) => FieldCompare.Provides(copies.Quest, i, vs[i].Rec, p, out _);

        int IndexOf(string plugin) => vs.FindIndex(v => v.Plugin.FileName.Equals(plugin, StringComparison.OrdinalIgnoreCase));
        var forwarded = new List<ForwardedField>();
        var setBy = new Dictionary<string, string>(StringComparer.Ordinal);
        // the record's type and EditorID for report lines (a record only a field --pick names has no lost change)
        var first = (RecordType: recordType, EditorID: editorId);
        // List fields are merged entry by entry (the rule of the author's in-game-proven merge builder, 2026-11-06):
        // each plugin's own additions are added and its own removals removed, against the version it was built on, so
        // two plugins that both add entries (a DLC and a mod adding references to one location) both keep them.
        // A cell's traversals (XTV2) are one value and are never merged: each entry carries data Mutagen calls Unknown*,
        // and merging entry by entry kept the game's version of entries a DLC had changed (the cells builder, 2026-11-10).
        // A placed object's snap links (XSL1) are one stored field too, and Mutagen reads back only the first when a patch has two (0.38.1).
        var merged = new Dictionary<string, List<(object? Held, object? Mut, int Origin)>>(StringComparer.Ordinal);
        bool isNavmesh = vs[^1].Rec is INavigationMeshGetter;
        // 0.19.0: a quest's condition lists (DialogConditions, UnusedConditions) are one value: conditions chain with
        // AND/OR by position, so merging them entry by entry could break a chain. Only quests here, so the output for
        // other record types stays as 0.18.0 wrote it.
        bool isQuest = vs[^1].Rec is IQuestGetter;
        // 0.19.0: a dialogue line's (INFO's) conditions and its spoken responses are one value too: the responses are
        // tied to their voice files by position (Step 4). A topic's TopicInfoList merges by FormKey, a loser's new line
        // going right after the line before it in that loser's list.
        bool isInfo = vs[^1].Rec is IDialogResponsesGetter;
        bool isTopic = vs[^1].Rec is IDialogTopicGetter;
        bool Mergeable(string field) => field is not ("Traversals" or "SnapLinks") && !(isNavmesh && NavmeshUnit.Contains(field)) && rec.GetType().GetProperty(field) is { } mp
            && mp.PropertyType != typeof(byte[]) && typeof(IList).IsAssignableFrom(mp.PropertyType)
            && !((isQuest || isInfo) && QuestMerge.IsConditionList(mp.PropertyType))
            && !(isInfo && field == nameof(IDialogResponsesGetter.Responses));
        static List<object?> Items(object? v) => v is IEnumerable e and not string ? e.Cast<object?>().ToList() : new();
        List<object?> MutItems(int i, string field) => Items(copies.Of(i).GetType().GetProperty(field)!.GetValue(copies.Of(i)));
        // City locations hold thousands of entries: each entry's hash is worked out once, and lookups go through Bags
        // (hash buckets), so a merge stays near linear (the first try, comparing every pair, ran for over 10 minutes).
        var hashes = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        int H(object? x) => x is null ? 0 : hashes.TryGetValue(x, out var h) ? h : hashes[x] = FieldCompare.DeepHash(x, 0);
        bool Same(object? x, object? y) => H(x) == H(y) && FieldCompare.DeepEq(x, y, 0);
        Bag BagOf(IEnumerable<object?> items) { var b = new Bag(H); foreach (var x in items) b.Add(x); return b; }
        // Entries that stand for one thing, so a list holds one of them: a companion reaction per actor. Location lists
        // can name one reference twice (a marker with two reference types), so they have no identity.
        // 0.13.0: a record holds one component of each kind (the city cells on 2026-11-22: every version had exactly one
        // CityMapsUsageComponent), so a component's kind is its identity. Without it, two versions of one component
        // whose file name differs only in letter case both went in, a duplicate. A kind Mutagen doesn't know gets none.
        // Code review 0.13.0, round 1: only while no version's list holds two components of that kind (multiKinds, set
        // per field by Merge, round 2); a kind that appears twice anywhere has no identity, so a second one is added, not swapped in.
        var multiKinds = new HashSet<string>();
        var multiByField = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        string? Identity(object? x) => x switch
        {
            IActorReactionGetter ar => "Actor:" + ar.Actor.FormKey,
            IAComponentGetter c when ComponentKind(c) is { } kind && !multiKinds.Contains(kind) => "Component:" + kind,
            _ => null,
        };
        static void AddMultiKinds(HashSet<string> into, IEnumerable<object?> list)
        {
            foreach (var g in list.OfType<IAComponentGetter>().Select(ComponentKind).OfType<string>().GroupBy(k => k))
                if (g.Count() > 1) into.Add(g.Key);
        }
        // why a field has another value than today's when no lost change was brought back in it (0.41.0, patch-decisions.json)
        var along = new Dictionary<string, string>(StringComparer.Ordinal);
        bool isLocation = vs[^1].Rec is ILocationGetter;
        // A location's Master* lists hold the base game's own entries, and full-copy mods leave them empty: the patch
        // takes them from the last official version that has them, as the in-game-proven builder does.
        if (isLocation)
            foreach (var p in getterFields.Where(p => p.Name.StartsWith("Master") && Mergeable(p.Name)))
            {
                var o = Enumerable.Range(0, vs.Count).LastOrDefault(j => vs[j].Plugin.Official && FieldCompare.Provides(vs[j].Rec, p, out _), -1);
                if (o < 0 || o == source[p.Name]) continue;
                if (!SetField(rec, p.Name, copies.Of(o))) throw new InvalidOperationException($"field {Misread.NameOf(p)} can't be set");
                source[p.Name] = o;
                along[p.Name] = $"a location's base game list comes from the last official plugin that has it, {vs[o].Plugin.FileName}";
            }
        PropertyInfo? MasterTwin(string field) => isLocation && field.StartsWith("Added") && byName.TryGetValue("Master" + field[5..], out var t) ? t : null;
        // The versions plugin li was built on that hold field (its own masters, transitively), latest last.
        List<int> MasterVersions(int li, PropertyInfo p) => Enumerable.Range(0, li)
            .Where(j => mastersOf(vs[li].Plugin).Contains(vs[j].Plugin.FileName) && Gives(j, p)).ToList();
        // What one plugin's merge really did to the list the patch held before it: report lines are written from this,
        // not from the plugin's change against its master (an entry the winner or the Master list already has adds nothing).
        (int Added, int Changed, int Removed, object? FirstAdded) did = default;
        var seeded = new List<(string Field, int Origin, object? Held)>();
        bool Merge(string field, int li)
        {
            did = default;
            // Every way to fail is checked before anything is changed, so a false leaves merged and seeded as they were
            // (the caller then replaces the list whole, or keeps the winner's).
            var lHeld = Items(Held(field, li));
            var lMut = MutItems(li, field);
            if (lHeld.Count != lMut.Count) return false;
            var twin = MasterTwin(field);
            var inTwin = BagOf(twin is null ? new List<object?>() : Items(FieldCompare.Get(twin, vs[source[twin.Name]].Rec)));
            if (!merged.TryGetValue(field, out var state))
            {
                var s = source[field];
                var held = Items(Held(field, s));
                var mut = MutItems(s, field);
                if (held.Count != mut.Count) return false;   // can't line the two up: replace the list whole instead
                state = held.Zip(mut, (h, m) => (h, m, s)).ToList();
                var newSeeds = new List<(string Field, int Origin, object? Held)>();
                // A location's Added* lists: the official files store them as partial copies, and the last one doesn't
                // repeat the others' entries, so start from every official version's own entries.
                if (twin is not null)
                {
                    var have = BagOf(state.Select(x => x.Held));
                    for (int j = 0; j < vs.Count; j++)
                    {
                        if (!vs[j].Plugin.Official || !FieldCompare.Provides(vs[j].Rec, byName[field], out _)) continue;
                        var oh = Items(Held(field, j));
                        var om = MutItems(j, field);
                        if (oh.Count != om.Count) return false;
                        for (int k = 0; k < oh.Count; k++)
                            if (!have.Contains(oh[k]) && !inTwin.Contains(oh[k])) { state.Add((oh[k], om[k], j)); have.Add(oh[k]); newSeeds.Add((field, j, oh[k])); }
                    }
                }
                seeded.RemoveAll(x => x.Field == field);   // a list replaced whole and merged again starts over
                seeded.AddRange(newSeeds);
                merged[field] = state;
            }
            // entries the seeding above took from this plugin count as its own additions (worded once, in its line)
            var mine = seeded.Where(x => x.Field == field && x.Origin == li).ToList();
            if (mine.Count > 0)
            {
                seeded.RemoveAll(x => x.Field == field && x.Origin == li);
                did = (mine.Count, 0, 0, mine[0].Held);
            }
            var mv = MasterVersions(li, byName[field]);
            var mvBags = mv.Select(j => BagOf(Items(Held(field, j)))).ToList();
            var baseHeld = mv.Count > 0 ? Items(Held(field, mv[^1])) : new();
            var baseBag = mv.Count > 0 ? mvBags[^1] : new Bag(H);
            var lBag = BagOf(lHeld);
            var stateBag = BagOf(state.Select(x => x.Held));
            // round 2: worked out once per field over every version, so the rule can't change between one plugin's
            // merge and the next (an earlier swap would then stand while a later plugin's merge added a second one)
            if (!multiByField.TryGetValue(field, out var mk))
            {
                mk = new HashSet<string>();
                for (int j = 0; j < vs.Count; j++) AddMultiKinds(mk, Items(Held(field, j)));
                multiByField[field] = mk;
            }
            multiKinds.Clear();
            multiKinds.UnionWith(mk);
            for (int k = 0; k < lHeld.Count; k++)
            {
                if (baseBag.Contains(lHeld[k]) || stateBag.Contains(lHeld[k])) continue;
                if (inTwin.Contains(lHeld[k])) continue;   // a full copy listing a base-game entry again
                var id = Identity(lHeld[k]);
                var at = id is null ? -1 : state.FindIndex(x => Identity(x.Held) == id);
                if (at < 0)
                {
                    // 0.19.0: a topic's new line goes right after the line before it in this plugin's list (first when it
                    // is first there, at the end when the line before it isn't in the merged list)
                    var pos = state.Count;
                    if (isTopic && field == nameof(IDialogTopicGetter.TopicInfoList))
                    {
                        var prev = k == 0 ? -1 : state.FindIndex(x => Same(x.Held, lHeld[k - 1]));
                        pos = k == 0 ? 0 : prev >= 0 ? prev + 1 : state.Count;
                    }
                    state.Insert(pos, (lHeld[k], lMut[k], li)); stateBag.Add(lHeld[k]);
                    did = (did.Added + 1, did.Changed, did.Removed, did.FirstAdded ?? lHeld[k]);
                }
                // the later plugin's version of that entry, or this one's when the entry there is still the one it changed
                else if (state[at].Origin < li || baseBag.Contains(state[at].Held))
                {
                    stateBag.Remove(state[at].Held);
                    state[at] = (lHeld[k], lMut[k], li);
                    stateBag.Add(lHeld[k]);
                    did.Changed++;
                }
            }
            // an entry counts as removed only when every version the plugin was built on has it
            foreach (var b in baseHeld)
                if (!lBag.Contains(b) && mvBags.All(m => m.Contains(b)))
                {
                    // a removed entry replaced by its own new version (same identity) was handled as a change above
                    if (Identity(b) is { } bid && lHeld.Any(x => Identity(x) == bid)) continue;
                    if (!stateBag.Contains(b)) continue;
                    var at = state.FindIndex(x => Same(x.Held, b));
                    if (at >= 0) { stateBag.Remove(state[at].Held); state.RemoveAt(at); did.Removed++; }
                }
            return true;
        }
        // 0.19.0: a quest's Stages, Objectives and Aliases merge by key (stage Index, objective Index, alias ID), never
        // by whole value: two mods that both change stage 10 give one stage 10. A stage or objective both changed is
        // merged one level down (its scalars by the field rule, its log entries or targets by whole value); an alias is
        // one value. Entries kept from one side where both changed get a Choice row (StarfieldPluginCheck NOTES.md,
        // "0.19.0 (GapFix)", Step 4). False when a list can't be keyed (an entry with no key, or a key held twice in one
        // version), and the caller then replaces the list whole as before.
        var subMerged = new HashSet<object>(ReferenceEqualityComparer.Instance);
        // 0.22.0 (B): a stage's log entries or an objective's targets where one plugin only removed entries and the
        // other changed the list: the merge keeps the changer's entries, and an edit can't be told from a remove plus
        // an add, so the report gets a NOTE (the merge itself is F1's, unchanged)
        // 0.24.0: each NOTE belongs to the merged entry it describes, and goes in only when the patch's final list still
        // holds that entry (a third plugin's change, a --pick or a whole-value replace can throw it away)
        var removalNotes = new List<(string Field, object Entry, string Note)>();
        // who removed a keyed entry from the merged list (the list's own plugin when it never had it)
        var removedBy = new Dictionary<(string Field, string Key), int>();
        var stateOrigin = new Dictionary<string, int>();
        bool Keyed(string field) => isQuest && QuestMerge.KeyedFields.Contains(field);
        bool KeyedMerge(string field, int li, LostChange l, bool forward)
        {
            did = default;
            var lHeld = Items(Held(field, li));
            var lMut = MutItems(li, field);
            if (lHeld.Count != lMut.Count) return false;
            var mv = MasterVersions(li, byName[field]);
            var bHeld = mv.Count > 0 ? Items(Held(field, mv[^1])) : new();
            var lKeys = QuestMerge.Keys(lHeld);
            var bKeys = QuestMerge.Keys(bHeld);
            if (lKeys is null || bKeys is null) { Log.Write($"patch: {fk} {field}: an entry has no key or a key twice in {l.Loser} or its master; the list is replaced whole"); return false; }
            if (!merged.TryGetValue(field, out var state))
            {
                var s = source[field];
                var held = Items(Held(field, s));
                var mut = MutItems(s, field);
                if (held.Count != mut.Count || QuestMerge.Keys(held) is null) { Log.Write($"patch: {fk} {field}: {vs[s].Plugin.FileName}'s list can't be keyed; replaced whole"); return false; }
                state = held.Zip(mut, (h, m) => (h, m, s)).ToList();
                stateOrigin[field] = s;
                // a list started again (after a whole-value replace or a --pick): earlier removals no longer apply
                foreach (var rk in removedBy.Keys.Where(x => x.Field == field).ToList()) removedBy.Remove(rk);
            }
            else if (QuestMerge.Keys(state.Select(x => x.Held).ToList()) is null) return false;
            var loser = l.Loser;
            int Find(string key) => state.FindIndex(x => QuestMerge.KeyOf(x.Held) == key);
            string From(int origin) => vs[origin].Plugin.FileName;
            // the row names the plugin whose entry was kept and the one dropped: with three plugins the kept one can be
            // the current loser, so its --pick line names the dropped one (code review 0.19.0, round 5)
            void Row(string key, string kept, string dropped, string text)
            {
                plan.Choices.Add(new(fk, l.RecordType, l.EditorID, field, kept, dropped, false, text, Forward: forward));
                Log.Write($"patch: {LogName(l.RecordType, l.EditorID, fk)} {field}, {key}: {text}");
            }
            foreach (var (key, k) in lKeys.OrderBy(x => x.Value))
            {
                var L = lHeld[k];
                bool inBase = bKeys.TryGetValue(key, out var bk);
                var B = inBase ? bHeld[bk] : null;
                if (inBase && Same(L, B)) continue;   // this plugin left the entry alone
                var at = Find(key);
                if (at < 0)
                {
                    if (inBase)
                    {
                        // this plugin changed an entry the merged list removed: the side that removed it decides as a
                        // whole field would (the later plugin)
                        int remover = removedBy.TryGetValue((field, key), out var rb) ? rb : stateOrigin.GetValueOrDefault(field, source[field]);
                        bool removerKept = remover > li;
                        var (rk, rd) = removerKept ? (From(remover), loser) : (loser, From(remover));
                        Row(key, rk, rd, $"{(removerKept ? rk : rd)} removes {key} and {(removerKept ? rd : rk)} changes it; {rk}'s is kept");
                        if (removerKept) continue;
                    }
                    state.Add((L, lMut[k], li));
                    did = (did.Added + 1, did.Changed, did.Removed, did.FirstAdded ?? L);
                    continue;
                }
                var S = state[at];
                bool sMerged = S.Held is not null && subMerged.Contains(S.Held);
                if (!sMerged && Same(S.Held, L)) continue;
                if (inBase && !sMerged && Same(S.Held, B))
                {
                    state[at] = (L, lMut[k], li);
                    did.Changed++;
                    continue;
                }
                // Both sides changed the entry (or both added it). The winner's entry stays; an earlier loser's gives way
                // to this later one's, as a whole field does.
                bool keepS = S.Origin > li;
                var (kept, dropped) = keepS ? (From(S.Origin), loser) : (loser, From(S.Origin));
                string? text = null;
                if (field == "Aliases" && QuestMerge.AliasKind(S.Held) != QuestMerge.AliasKind(L))
                {
                    var (kk, dk) = keepS ? (QuestMerge.AliasKind(S.Held), QuestMerge.AliasKind(L)) : (QuestMerge.AliasKind(L), QuestMerge.AliasKind(S.Held));
                    text = $"{dropped} makes {key} a {dk} alias and {kept} a {kk} alias; one alias can't be both, so {kept}'s is kept";
                }
                else if (!inBase)
                    text = $"{dropped} and {kept} both add {key} with different contents; {kept}'s is kept, so {dropped}'s scripts, " +
                           "log entries or objective targets that use it may act on the wrong one";
                else if (field == "Aliases" || sMerged)
                    text = field == "Aliases"
                        ? $"both changed {key}; an alias is kept whole (its fill settings belong together), so {kept}'s is kept " +
                          $"(--pick {fk}:Aliases=<plugin> takes one plugin's whole Aliases list)"
                        : $"three or more plugins changed {key}; {kept}'s whole entry is kept";
                if (text is not null)
                {
                    if (!keepS) { state[at] = (L, lMut[k], li); did.Changed++; }
                    Row(key, kept, dropped, text);
                    continue;
                }
                // a stage or objective both changed: one level down
                var (entry, clash, removals) = SubMerge(S.Held!, S.Mut!, B!, L!, lMut[k]!, keepS);
                state[at] = (entry, entry, keepS ? S.Origin : li);
                subMerged.Add(entry);
                did.Changed++;
                Log.Write($"patch: {LogName(l.RecordType, l.EditorID, fk)} {field}, {key}: merged one level down with {From(S.Origin)}'s version");
                foreach (var r in removals)
                {
                    var (remover, changer) = r.RemoverIsS ? (From(S.Origin), loser) : (loser, From(S.Origin));
                    var qn = string.IsNullOrEmpty(l.EditorID) ? "" : SafeText.OneLine(l.EditorID) + " ";
                    var note = $"Quest {qn}[{fk}] {key}'s {r.List}: {RemovalNoteText(remover, changer, r.Count, r.Kept, r.ChangerTotal)}";
                    if (!removalNotes.Any(x => x.Note == note)) removalNotes.Add((field, entry, note));
                    Log.Write($"patch: {LogName(l.RecordType, l.EditorID, fk)} {field}, {key}'s {r.List}: {remover} removed {r.Count} entr{(r.Count == 1 ? "y" : "ies")} and {changer} changed the list; the patch has {r.Kept} of {changer}'s {r.ChangerTotal} entries (a NOTE)");
                }
                if (clash.Count > 0)
                    Row(key, kept, dropped, $"both changed {key}'s {string.Join(" and ", clash)}; {kept}'s value is kept");
            }
            // an entry this plugin removed goes, unless the other side changed it
            foreach (var (key, bk) in bKeys)
            {
                if (lKeys.ContainsKey(key)) continue;
                var at = Find(key);
                if (at < 0) continue;
                bool changedThere = (state[at].Held is { } h && subMerged.Contains(h)) || !Same(state[at].Held, bHeld[bk]);
                if (changedThere)
                {
                    // the other side changed the entry this plugin removed: the later plugin decides
                    bool changerKept = state[at].Origin > li;
                    var (ck, cd) = changerKept ? (From(state[at].Origin), loser) : (loser, From(state[at].Origin));
                    Row(key, ck, cd, $"{(changerKept ? cd : ck)} removes {key} and {(changerKept ? ck : cd)} changes it; {ck}'s is kept");
                    if (changerKept) continue;
                }
                state.RemoveAt(at);
                removedBy[(field, key)] = li;
                did.Removed++;
            }
            // stages and objectives in Index order (the Creation Kit's own); aliases keep the winner's order, new ones
            // at the end
            if (field != "Aliases")
            {
                var sorted = state.OrderBy(x => QuestMerge.IndexOf(x.Held)).ToList();
                state.Clear();
                state.AddRange(sorted);
            }
            // a guard that should never fire
            if (state.GroupBy(x => QuestMerge.KeyOf(x.Held)).FirstOrDefault(g => g.Count() > 1) is { } twice)
                throw new InvalidOperationException($"the merged {field} would hold {twice.Key} twice; the quest is not patched (please report this)");
            merged[field] = state;
            return true;
        }
        // One stage or objective both sides changed: a new entry from the kept side's copy, with each field the other
        // side changed alone taken from it, and each list (log entries, targets) merged entry by entry (an entry is
        // compared whole). When both sides removed or edited one base entry, that list is one value.
        (object Entry, List<string> Clash, List<(string List, bool RemoverIsS, int Count, int Kept, int ChangerTotal)> Removals) SubMerge(object sHeld, object sMut, object bHeld, object lHeld, object lMut, bool keepS)
        {
            var result = QuestMerge.CopyEntry(sMut);
            var clash = new List<string>();
            var removals = new List<(string, bool, int, int, int)>();
            foreach (var p in FieldCompare.NestedProperties(lHeld.GetType()))
            {
                if (p.Name == "Index") continue;
                var rp = result.GetType().GetProperty(p.Name);
                var lmp = lMut.GetType().GetProperty(p.Name);
                if (rp is null || lmp is null) continue;
                object? lv = p.GetValue(lHeld), bv = bHeld.GetType().GetProperty(p.Name)?.GetValue(bHeld), sv = sHeld.GetType().GetProperty(p.Name)?.GetValue(sHeld);
                if (Same(lv, bv)) continue;
                if (Same(lv, sv)) continue;   // both made the same change: nothing to take, and no clash
                // a list only this side changed is taken whole (below), keeping its order: an entry appended after the
                // kept side's would change which log entry the game shows first (code review 0.19.0, round 5)
                if (!Same(sv, bv) && typeof(IList).IsAssignableFrom(rp.PropertyType) && rp.PropertyType != typeof(byte[]))
                {
                    var li2 = Items(lv); var bi = Items(bv); var si = Items(sv);
                    var sMutItems = Items(rp.GetValue(result));
                    var lMutItems = Items(lmp.GetValue(lMut));
                    var bBag = BagOf(bi); var lBag = BagOf(li2); var sBag = BagOf(si);
                    // both sides removed or edited one base entry (an edit reads as remove plus add): merging by entry
                    // would keep both edits, so the list is one value (code review 0.19.0, round 4). A removal both
                    // agree on is no clash unless both sides also added an entry (0.20.0 F1): base [A, B], one side [A],
                    // the other [A, C] gives [A, C]
                    bool bothEdited = bi.Any(x => !sBag.Contains(x) && !lBag.Contains(x))
                        && si.Any(x => !bBag.Contains(x)) && li2.Any(x => !bBag.Contains(x));
                    if (!bothEdited && si.Count == sMutItems.Count && li2.Count == lMutItems.Count)
                    {
                        var keep = new List<object?>();
                        for (int i = 0; i < si.Count; i++) if (!(bBag.Contains(si[i]) && !lBag.Contains(si[i]))) keep.Add(sMutItems[i]);
                        for (int i = 0; i < li2.Count; i++) if (!bBag.Contains(li2[i]) && !sBag.Contains(li2[i])) keep.Add(lMutItems[i]);
                        var target = rp.GetValue(result) as IList;
                        if (target is null && rp.SetMethod is { IsPublic: true }) { target = (IList)System.Activator.CreateInstance(rp.PropertyType)!; rp.SetValue(result, target); }
                        if (target is not null)
                        {
                            target.Clear();
                            foreach (var x in keep) target.Add(x);
                            // 0.22.0 (B): one side only removed entries, the other added some, and an entry the remover
                            // dropped is gone from the changer's list too (it may be the one the changer edited)
                            bool sAdds = si.Any(x => !bBag.Contains(x)), lAdds = li2.Any(x => !bBag.Contains(x));
                            var sGone = bi.Where(x => !sBag.Contains(x)).ToList();
                            var lGone = bi.Where(x => !lBag.Contains(x)).ToList();
                            // the kept list is always a part of the changer's list: Kept against ChangerTotal says
                            // whether the remover also dropped entries the changer left alone
                            if (sGone.Count > 0 && !sAdds && lAdds && sGone.Any(x => !lBag.Contains(x))) removals.Add((p.Name, true, sGone.Count, keep.Count, li2.Count));
                            else if (lGone.Count > 0 && !lAdds && sAdds && lGone.Any(x => !sBag.Contains(x))) removals.Add((p.Name, false, lGone.Count, keep.Count, si.Count));
                            continue;
                        }
                    }
                    // lists that can't be lined up fall through to the whole-value rule below
                }
                bool sChanged = !Same(sv, bv);
                if (!sChanged || !keepS)
                {
                    if (rp.SetMethod is { IsPublic: true }) rp.SetValue(result, lmp.GetValue(lMut));
                    else if (rp.GetValue(result) is IList t2) { t2.Clear(); foreach (var x in Items(lmp.GetValue(lMut))) t2.Add(x); }
                    if (sChanged) clash.Add(p.Name);
                }
                else clash.Add(p.Name);
            }
            return (result, clash, removals);
        }
        bool MergeAny(string field, int li, LostChange l, bool forward) => Keyed(field) ? KeyedMerge(field, li, l, forward) : Merge(field, li);
        // 0.19.0 (step 5b): a quest's script data (VMAD) merges by key: attached scripts and their properties by name,
        // stage fragments by (stage, index) when both sides use one fragment script whose functions hold every fragment
        // kept, fragment aliases by alias. Otherwise the kept side's whole script data stays, with a Choice row. The
        // merged value is built in memory (built), and the read-back compares the written field with it.
        var built = new Dictionary<string, object>(StringComparer.Ordinal);
        var builtOrigin = new Dictionary<string, int>(StringComparer.Ordinal);
        var mergedOver = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // 0.38.0: winner -> the last loser merged against it
        string? valuesBy = null;   // 0.38.0: the last loser whose script property values were merged
        string? putBack = null;    // 0.38.0: what the last merge took from the loser's change again (Settle)
        const string Vmad = "VirtualMachineAdapter";
        bool IsVmad(string field) => isQuest && field == Vmad && byName.ContainsKey(Vmad);
        // Handled false: the whole-value rule applies. Whole: one side's whole script data was used (its row is added).
        // 0.38.0: for a quest that PartialQuest answers for, every merge that changes the record's script data ends in Settle.
        (bool Handled, bool Whole) VmadMerge(int li, LostChange l, bool forward)
        {
            var lv = Held(Vmad, li) as IQuestAdapterGetter;
            int origin = builtOrigin.TryGetValue(Vmad, out var o) ? o : source[Vmad];
            var sCopy = built.TryGetValue(Vmad, out var bo) ? ((QuestAdapter)bo).DeepCopy() : (Held(Vmad, origin) as IQuestAdapterGetter)?.DeepCopy();
            // no script data on one side: nothing to merge by entry, except for such a quest, where only a part of it may be gone
            if ((copies.Quest is null || !forward) && (lv is null || sCopy is null)) return (false, false);
            sCopy ??= new QuestAdapter();
            putBack = null;
            var mv = MasterVersions(li, byName[Vmad]);
            var bCopy = mv.Count > 0 ? (Held(Vmad, mv[^1]) as IQuestAdapterGetter)?.DeepCopy() : null;
            // 0.38.0: of such a quest, the part of the loser's change that this winner undoes, as conflict has it (PartialQuest)
            // A part can be lost to each of two winners, so a clash is with that winner, or with the loser merged against it before.
            var (own, winner, setsValues) = (lv ?? new QuestAdapter(), vs[origin].Plugin.FileName, false);
            if (copies.Quest is { } quest)
            {
                var meant = quest.Meant(li, gives => Enumerable.Range(0, li).LastOrDefault(j => gives(j) && mastersOf(vs[li].Plugin).Contains(vs[j].Plugin.FileName), -1));
                (own, bCopy) = (quest.Lost(meant).FirstOrDefault(p => vs[p.Winner].Plugin.FileName == l.Winner)?.Mine ?? meant.After ?? new(), meant.Before?.DeepCopy());
                winner = forward && mergedOver.TryGetValue(l.Winner, out var earlier) ? earlier : l.Winner;
                if (forward) mergedOver[l.Winner] = l.Loser;
                setsValues = meant.ChangesValues;
            }
            // the forward path takes losers in load order, so this one is later than any merged before it (the winner
            // didn't change the field there)
            bool keepS = !forward && (copies.Quest is not null || origin > li);
            var loser = l.Loser;
            var (kept, dropped) = keepS ? (winner, loser) : (loser, winner);
            var questName = string.IsNullOrEmpty(l.EditorID) ? fk.ToString() : SafeText.OneLine(l.EditorID);
            var res = QuestMerge.MergeVmad(sCopy, bCopy, own.DeepCopy(), keepS, kept, dropped, questName, fk.ToString(), plan.FragmentFunctions);
            if (res is null)
            {
                Log.Write($"patch: {LogName(l.RecordType, l.EditorID, fk)} {Vmad}: a script, property, fragment or alias is held twice in {loser} or its master; the script data is {(copies.Quest is null ? "replaced" : "kept")} whole");
                if (copies.Quest is null) return (false, false);
                res = new(keepS ? sCopy : own.DeepCopy(), [], $"a copy of quest {questName} holds one script, property, fragment or alias twice, so {dropped}'s and {kept}'s script data can't be merged: {kept}'s whole script data is kept");
            }
            if (copies.Quest is { } settled)
            {
                var stays = new List<string>();
                res = res with { Value = PartialQuest.Settle(res.Value, sCopy, bCopy, own.DeepCopy(), stays, res.Clashes) };
                // the loser takes all the script data off, and nothing in it has changed since: the field goes, as for any record
                if (lv is null && FieldCompare.DeepEq(res.Value, new QuestAdapter { Version = res.Value.Version, ObjectFormat = res.Value.ObjectFormat, ExtraBindDataVersion = res.Value.ExtraBindDataVersion }, 0)) return (false, false);
                if (stays.Count > 0)
                {
                    var what = $"{string.Join(", ", stays.Take(4))}{(stays.Count > 4 ? $" and {stays.Count - 4} more" : "")}";
                    if (res.Whole is { } whole) res = res with { Whole = $"{whole}. The script property values that {kept} doesn't change stay: {what}" };
                    else
                    {
                        // the values are another mod's: the row names it, not the plugin whose copy the change was lost to
                        var ofGame = FieldCompare.DeepEq(sCopy.Scripts, settled.InGame?.Scripts, 0);
                        var of = !ofGame && valuesBy is not null ? valuesBy : settled.PluginOf(settled.ValuesFrom(vs.Count - 1));
                        putBack = $"{what} stays, see Choices";
                        plan.Choices.Add(new(fk, l.RecordType, l.EditorID, Vmad, of, loser, false, $"{loser} removes what {of} changes: {what} (from {of}) stays", Forward: forward));
                        Log.Write($"patch: {LogName(l.RecordType, l.EditorID, fk)} {Vmad}: {loser} removes what {of} changes: {what} stays");
                    }
                }
            }
            void Row(string text)
            {
                plan.Choices.Add(new(fk, l.RecordType, l.EditorID, Vmad, kept, dropped, false, text, Forward: forward));
                Log.Write($"patch: {LogName(l.RecordType, l.EditorID, fk)} {Vmad}: {text}");
            }
            if (setsValues) valuesBy = l.Loser;
            built[Vmad] = res.Value;
            builtOrigin[Vmad] = keepS ? origin : li;
            if (res.Whole is { } why) { Row(why); return (true, true); }
            Log.Write($"patch: {LogName(l.RecordType, l.EditorID, fk)} {Vmad}: merged {loser}'s script data by script, property, fragment and alias");
            if (res.Clashes.Count > 0)
                Row($"both changed {string.Join(", ", res.Clashes.Take(4))}{(res.Clashes.Count > 4 ? $" and {res.Clashes.Count - 4} more" : "")}; {kept}'s value is kept");
            return (true, false);
        }
        // One line for the report: what the merge added and removed for this plugin, over the list the patch already had.
        string MergedText(string field, string winner)
        {
            if (did.Added == 0 && did.Changed == 0 && did.Removed == 0) return SafeText.OneLine($"nothing new over {winner}'s list");
            var parts = new List<string>();
            if (did.Added > 0)
            {
                var first = Impact.Changes(field, new List<object?>(), new List<object?> { did.FirstAdded }, name).FirstOrDefault()?.Text ?? "";
                first = first.StartsWith("adds ") ? first[5..] : first;
                parts.Add($"adds {did.Added} {(did.Added == 1 ? "entry" : "entries")}{(first.Length > 0 ? $" (first: {first})" : "")}");
            }
            if (did.Changed > 0) parts.Add($"changes {did.Changed} {(did.Changed == 1 ? "entry" : "entries")}");
            if (did.Removed > 0) parts.Add($"removes {did.Removed} {(did.Removed == 1 ? "entry" : "entries")}");
            return SafeText.OneLine(string.Join(" and ", parts));
        }
        // Forwardable fields, earlier losers first, so a later loser's value wins a field two of them changed.
        foreach (var l in lost.OrderBy(l => IndexOf(l.Loser)))
        {
            var li = IndexOf(l.Loser);
            if (li < 0) continue;
            foreach (var f in l.Fields.Where(f => !f.WinnerChangedToo && !Impact.IsMinor(f)))
            {
                if (!byName.ContainsKey(f.Field)) { Log.Write($"patch: {fk} field {Shown(f.Field)} is not stored in the record; not copied"); continue; }
                if (IsVmad(f.Field) && VmadMerge(li, l, true) is { Handled: true } vr)
                {
                    setBy[f.Field] = l.Loser;
                    var vchange = SafeText.OneLine(f.LoserChanges.Where(d => !d.Minor).Select(d => d.Text).FirstOrDefault() ?? "");
                    if (vr.Whole)
                    {
                        // one side's whole script data: only the kept plugin's line stays
                        forwarded.RemoveAll(x => x.Field == f.Field);
                        if (builtOrigin[Vmad] == li) forwarded.Add(new(f.Field, l.Loser, vchange));
                    }
                    else forwarded.Add(new(f.Field, l.Loser, SafeText.OneLine($"merged by script, property, stage fragment and alias{(putBack is not null ? $" ({putBack})" : vchange.Length > 0 ? $" ({vchange})" : "")}"), Merged: true));
                    continue;
                }
                if (Mergeable(f.Field) && MergeAny(f.Field, li, l, true))
                {
                    setBy[f.Field] = l.Loser;
                    forwarded.Add(new(f.Field, l.Loser, MergedText(f.Field, l.Winner), Merged: true));
                    continue;
                }
                // an earlier loser's merge is thrown away here, so its additions are gone even when the lists held look alike
                var hadMerge = merged.Remove(f.Field) | built.Remove(f.Field);
                builtOrigin.Remove(f.Field);
                if (setBy.TryGetValue(f.Field, out var prev) && (hadMerge || !FieldCompare.DeepEq(Held(f.Field, source[f.Field]), Held(f.Field, li), 0)))
                    plan.Choices.Add(new(fk, l.RecordType, l.EditorID, f.Field, l.Loser, prev, false,
                        $"{prev} and {l.Loser} both changed {Shown(f.Field)} and the winner {l.Winner} kept neither; the patch uses {l.Loser}'s (it loads later)", Forward: true));
                // the whole value is replaced: only this plugin's line stays (two losers with one value count once)
                forwarded.RemoveAll(x => x.Field == f.Field);
                if (!SetField(rec, f.Field, copies.Of(li))) throw new InvalidOperationException($"field {Shown(f.Field)} can't be set");
                source[f.Field] = li;
                setBy[f.Field] = l.Loser;
                var change = f.LoserChanges.Where(d => !d.Minor).Select(d => d.Text).FirstOrDefault() ?? "";
                forwarded.Add(new(f.Field, l.Loser, SafeText.OneLine(change)));
            }
        }
        // A navmesh's mesh fields take no pick here or in the loops below: the navmesh step at the end applies the one
        // mesh pick rule (code review 0.13.0, round 7).
        bool MeshField(string field) => isNavmesh && NavmeshUnit.Contains(field);
        // the whole mesh is copied from the picked plugin, so its copy must hold every part (a partial copy holding only
        // NNAM would leave the geometry empty; code review 0.13.0, round 8)
        bool HoldsMesh(int i) => i >= 0 && NavmeshUnit.Where(byName.ContainsKey).All(f => Gives(i, byName[f]));
        // A --pick takes plugin i's whole value of a field. 0.38.0: of a partial quest, its script data with the script property
        // values the game has, as Settle keeps them.
        void Take(string field, int i)
        {
            merged.Remove(field); built.Remove(field); builtOrigin.Remove(field);
            if (!SetField(rec, field, copies.Of(i))) throw new InvalidOperationException($"field {Shown(field)} can't be set");
            source[field] = i;
            if (IsVmad(field) && FieldCompare.IsPartial(vs[i].Rec) && copies.Quest?.Taken(i) is { } taken) (built[field], builtOrigin[field]) = (taken, i);
        }
        // A --pick on a field two losers both changed: the named plugin's whole value is used instead of the later one's.
        foreach (var field in plan.Choices.Where(c => c.FormKey == fk && c.Forward && !c.Picked).Select(c => c.Field).Distinct().ToList())
        {
            if (MeshField(field)) continue;
            var fp = byName[field];
            var pick = picks.Where(pk => pk.FormKey == fk && (pk.Field is null || pk.Field == field))
                .Where(pk => IndexOf(pk.Plugin) is var pi && pi >= 0 && Gives(pi, fp))
                .OrderBy(pk => pk.Field is null ? 0 : 1).LastOrDefault();
            if (pick is null) continue;
            pick.Used = true;
            var pIdx = IndexOf(pick.Plugin);
            Take(field, pIdx);
            setBy[field] = pick.Plugin;
            forwarded.RemoveAll(x => x.Field == field);
            forwarded.Add(new(field, pick.Plugin, $"picked with {pick.By}", Picked: true));
            var rows = plan.Choices.Where(c => c.FormKey == fk && c.Field == field && c.Forward).ToList();
            plan.Choices.RemoveAll(rows.Contains);
            var r0 = rows[0];
            plan.Choices.Add(new(fk, r0.RecordType, r0.EditorID, field, rows[^1].Winner, pick.Plugin, true, $"{pick.By}: {pick.Plugin}'s value is used", Forward: true));
        }
        // Choice fields: the winner's value stays unless a --pick names another plugin. A list both changed is merged
        // entry by entry instead (each one's additions and removals), unless a --pick takes one plugin's whole list.
        foreach (var l in lost.OrderBy(l => IndexOf(l.Loser)))
            foreach (var f in l.Fields.Where(f => f.WinnerChangedToo && !Impact.IsMinor(f)))
            {
                if (plan.Choices.Any(c => c.FormKey == fk && c.Field == f.Field && !c.Forward
                    && ((c.Picked && !c.Merged) || c.Other.Equals(l.Loser, StringComparison.OrdinalIgnoreCase)
                        // 0.38.0: such a quest's script data can be lost to two plugins, a part to each
                        && (copies.Quest is null || !IsVmad(f.Field) || c.Winner.Equals(l.Winner, StringComparison.OrdinalIgnoreCase))))) continue;
                // a field pick wins over a whole-record pick
                if (!byName.TryGetValue(f.Field, out var field)) { Log.Write($"patch: {fk} field {Shown(f.Field)} is not stored in the record; not copied"); continue; }
                var pick = MeshField(f.Field) ? null : picks.Where(pk => pk.FormKey == fk && (pk.Field is null || pk.Field == f.Field))
                    .Where(pk => IndexOf(pk.Plugin) is var pi && pi >= 0 && Gives(pi, field))
                    .OrderBy(pk => pk.Field is null ? 0 : 1).LastOrDefault();
                var change = SafeText.OneLine(f.LoserChanges.Where(d => !d.Minor).Select(d => d.Text).FirstOrDefault() ?? "");
                if (pick is not null)
                {
                    pick.Used = true;
                    Take(f.Field, IndexOf(pick.Plugin));
                    setBy[f.Field] = pick.Plugin;
                    forwarded.RemoveAll(x => x.Field == f.Field);
                    var pickedWinner = pick.Plugin.Equals(l.Winner, StringComparison.OrdinalIgnoreCase);
                    if (!pickedWinner) forwarded.Add(new(f.Field, pick.Plugin, $"picked with {pick.By}", Picked: true));
                    // the row names the plugin picked (with three versions, a pick of the last loser is credited to it)
                    plan.Choices.Add(new(fk, l.RecordType, l.EditorID, f.Field, l.Winner, pickedWinner ? l.Loser : pick.Plugin, true, $"{pick.By}: {pick.Plugin}'s value is used"));
                    continue;
                }
                var li = IndexOf(l.Loser);
                if (li >= 0 && IsVmad(f.Field) && VmadMerge(li, l, false) is { Handled: true } vr)
                {
                    if (vr.Whole) continue;   // the winner's whole script data stays; its row is added
                    setBy[f.Field] = l.Loser;
                    forwarded.Add(new(f.Field, l.Loser, $"merged with {l.Winner}'s script data (both changed it) by script, property, stage fragment and alias"));
                    plan.Choices.Add(new(fk, l.RecordType, l.EditorID, f.Field, l.Winner, l.Loser, true,
                        "both changed the quest's script data; merged by script and property name, stage fragment and alias (an entry both changed is named in its own row)", Merged: true));
                    continue;
                }
                if (li >= 0 && Mergeable(f.Field) && MergeAny(f.Field, li, l, false))
                {
                    setBy[f.Field] = l.Loser;
                    forwarded.Add(new(f.Field, l.Loser, $"merged entry by entry with {l.Winner}'s list (both changed it): {MergedText(f.Field, l.Winner)}"));
                    plan.Choices.Add(new(fk, l.RecordType, l.EditorID, f.Field, l.Winner, l.Loser, true,
                        Keyed(f.Field)
                            ? $"both changed the list; merged by {QuestMerge.KeyName(f.Field)} (an entry both changed is named in its own row)"
                            : $"both changed the list; merged entry by entry (an entry both changed keeps the later plugin's version)", Merged: true));
                    continue;
                }
                plan.Choices.Add(new(fk, l.RecordType, l.EditorID, f.Field, l.Winner, l.Loser, false,
                    $"both changed it; the winner {l.Winner}'s value is kept{(change.Length > 0 ? $" ({l.Loser} {change})" : "")}"));
            }
        // the field choices that a choice for the whole record gives way to: those on its Choice fields. The ones used below are on other fields
        var ranksAbove = picks.Where(by => by.FormKey == fk && by.Field is not null && by.Used).ToList();

        // 0.13.0: a field --pick the loops above didn't take keeps the named plugin's value on any field: one a loser's
        // change was forwarded into, one nobody lost, or one of a record only the pick names. This is how a patch keeps a
        // field as the game ships it when the winner took another mod's value there (a mod that filled three city
        // worldspaces' empty water field). A navmesh's mesh fields keep their own rule below.
        foreach (var pick in picks.Where(pk => pk.FormKey == fk && pk.Field is not null && !pk.Used && pk.Why is null
                     && !(isNavmesh && NavmeshUnit.Contains(pk.Field))).ToList())
        {
            var field = pick.Field!;
            if (!byName.TryGetValue(field, out var fp))
            {
                pick.Why = $"{first.RecordType} records have no field {field} (the patch report and conflict's report name the fields)";
                continue;
            }
            var pIdx = IndexOf(pick.Plugin);
            pick.Why = pIdx < 0 ? $"{pick.Plugin} doesn't hold that record"
                : !Gives(pIdx, fp) && copies.Quest is { } partly && field == PartialQuest.Field && partly.Unused(pIdx).Count > 0
                    ? $"{pick.Plugin}'s copy of that record is partial and changes only script property values there, and {PartialQuest.Fact}"
                : !Gives(pIdx, fp) ? $"{pick.Plugin}'s copy of that record is partial and doesn't set {Shown(field)}" : null;
            if (pick.Why is not null) continue;
            pick.Used = true;
            var winner = vs[^1].Plugin.FileName;
            var rowsGone = plan.Choices.Where(c => c.FormKey == fk && c.Field == field && !c.Picked).ToList();
            var dropped = forwarded.Where(x => x.Field == field && !x.Picked).Select(x => x.From).Concat(rowsGone.Select(c => c.Other))
                .Where(x => !x.Equals(pick.Plugin, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            plan.Choices.RemoveAll(rowsGone.Contains);
            Take(field, pIdx);
            setBy[field] = pick.Plugin;
            forwarded.RemoveAll(x => x.Field == field);
            var asToday = FieldCompare.DeepEq(built.TryGetValue(field, out var took) ? took : VmadCopy(Held(field, pIdx)), VmadCopy(Held(field, today[field])), 0);
            // the pick replaces today's value: the plugin that brought that value in is named too (none when it is the
            // first version's value)
            if (!asToday && IntroducedAt(i => Held(field, i), today[field]) is var by && by > 0
                && !vs[by].Plugin.FileName.Equals(pick.Plugin, StringComparison.OrdinalIgnoreCase)
                && !dropped.Contains(vs[by].Plugin.FileName, StringComparer.OrdinalIgnoreCase))
                dropped.Add(vs[by].Plugin.FileName);
            if (!asToday) forwarded.Add(new(field, pick.Plugin, $"picked with {pick.By}", Picked: true));
            var gone = dropped.Count > 0 ? $"; {string.Join(" and ", dropped)}'s change to {Shown(field)} is dropped" : "";
            // a pick that changes nothing counts as taken but adds no row (as on Choice fields)
            if (!asToday || dropped.Count > 0)
                plan.Choices.Add(new(fk, first.RecordType, first.EditorID, field, winner, asToday ? dropped[^1] : pick.Plugin, true, $"{pick.By}: {pick.Plugin}'s value is used{gone}"));
            Log.Write($"patch: {LogName(first.RecordType, first.EditorID, fk)}: {pick.By} keeps {pick.Plugin}'s {Shown(field)}{(asToday ? " (today's value)" : "")}{gone}");
        }

        // 0.13.0: a navmesh's mesh (NavmeshUnit: geometry, NNAM, pre-cut entries) is one value, taken whole from one
        // version: the pre-cut entries index the geometry's triangles, so a mix would be a mesh no one made. The --pick
        // rule is kept simple (code review 0.13.0, round 7, which replaced the per-part pick ranking of rounds 3 to 6):
        // - a field --pick on any mesh field takes that plugin's whole mesh;
        // - field picks on the mesh that name two plugins stop the run with one error naming both (MeshPickConflict);
        // - a whole-record --pick takes the whole mesh only when the mesh is one of its Choice fields (the winner changed
        //   a mesh field a loser changed too) and no field pick names the mesh;
        // - with no pick the mesh follows its geometry's version, unless the other parts there differ from where they'd
        //   come from: then today's mesh is kept and the report says so.
        if (isNavmesh)
        {
            var unit = NavmeshUnit.Where(byName.ContainsKey).ToList();
            var fieldPicks = picks.Where(pk => pk.FormKey == fk && pk.Field is not null && NavmeshUnit.Contains(pk.Field)).ToList();
            foreach (var pk in fieldPicks.Where(pk => !HoldsMesh(IndexOf(pk.Plugin))))
                pk.Why = IndexOf(pk.Plugin) < 0 ? $"{pk.Plugin} doesn't hold that navmesh" : $"{pk.Plugin}'s copy of that navmesh is partial and doesn't hold its whole mesh (geometry, NNAM and pre-cut entries)";
            var usable = fieldPicks.Where(pk => HoldsMesh(IndexOf(pk.Plugin))).ToList();
            var named = usable.GroupBy(pk => vs[IndexOf(pk.Plugin)].Plugin.FileName, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (named.Count > 1)
                throw new MeshPickConflict(
                    $"{named[0].Label} and {named[1].Label} name two plugins for the mesh of navmesh " +
                    $"{(string.IsNullOrEmpty(first.EditorID) ? "" : SafeText.OneLine(first.EditorID) + " ")}[{fk}]. A navmesh's geometry, NNAM and pre-cut entries come whole " +
                    $"from one plugin: keep only the {(named.Any(pk => pk.Source is not null) ? "choice" : "--pick")} that names the plugin whose mesh you want, and run again.");
            bool meshIsChoice = lost.Any(l => l.Fields.Any(f => f.WinnerChangedToo && !Impact.IsMinor(f) && unit.Contains(f.Field)));
            var wholePicks = picks.Where(pk => pk.FormKey == fk && pk.Field is null && HoldsMesh(IndexOf(pk.Plugin))).ToList();
            var decides = usable.LastOrDefault() ?? (meshIsChoice ? wholePicks.LastOrDefault() : null);
            // a whole-record pick left with nothing to take, on a navmesh whose mesh isn't a Choice field, says why (code
            // review 0.13.0, round 8)
            if (decides is null)
                foreach (var pk in wholePicks.Where(pk => !pk.Used))
                    pk.Why ??= $"that navmesh's mesh isn't a field the winner and another plugin both changed, so a whole-record {(pk.Source is null ? "--pick" : "choice")} leaves it alone; " +
                               $"to take {pk.Plugin}'s mesh, use {(pk.Source is null ? "--pick" : "the line")} {fk}:NavmeshGeometry={pk.Plugin}";
            if (decides is not null)
            {
                var di = IndexOf(decides.Plugin);
                var picked = vs[di].Plugin.FileName;
                foreach (var pk in usable) pk.Used = true;
                decides.Used = true;
                // a whole-record pick that took nothing else gives way to the field pick, and its warning says why; one that
                // names the same plugin got the mesh it asked for (code review 0.13.0, round 8)
                if (usable.Count > 0 && meshIsChoice)
                    foreach (var pk in wholePicks.Where(pk => !pk.Used))
                        if (vs[IndexOf(pk.Plugin)].Plugin.FileName.Equals(picked, StringComparison.OrdinalIgnoreCase)) pk.Used = true;
                        else pk.Why = $"{(decides.Source is null ? "the --pick" : decides.Source)} on {decides.Field} ({picked}) decides that navmesh's whole mesh, and a choice for a field ranks above one for the whole record";
                // the plugins whose change to the mesh goes: the row names one of them when the winner itself is picked
                var meshGone = forwarded.Where(x => unit.Contains(x.Field)).Select(x => x.From)
                    .Concat(plan.Choices.Where(c => c.FormKey == fk && unit.Contains(c.Field)).Select(c => c.Other))
                    .Where(n => !n.Equals(picked, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                forwarded.RemoveAll(x => unit.Contains(x.Field));
                plan.Choices.RemoveAll(c => c.FormKey == fk && unit.Contains(c.Field));
                foreach (var f in unit)
                {
                    if (source[f] != di && !SetField(rec, f, copies.Of(di))) throw new InvalidOperationException($"field {f} can't be set");
                    source[f] = di;
                    if (di != today[f] && !FieldCompare.DeepEq(Held(f, di), Held(f, today[f]), 0))
                        forwarded.Add(new(f, picked, $"picked with {decides.By} (part of the navmesh's mesh)", Picked: true));
                }
                // a pick that changes nothing counts as taken but adds no row, as on every other field (code review 0.13.0, round 8)
                bool meshChanged = forwarded.Any(x => unit.Contains(x.Field) && x.Picked);
                if (meshChanged || meshGone.Count > 0)
                    plan.Choices.Add(new(fk, first.RecordType, first.EditorID, unit[0], vs[^1].Plugin.FileName,
                        (!meshChanged || picked.Equals(vs[^1].Plugin.FileName, StringComparison.OrdinalIgnoreCase)) && meshGone.Count > 0 ? meshGone[^1] : picked, true,
                        $"{decides.By}: {picked}'s whole mesh is used (a navmesh's geometry, NNAM and pre-cut entries come from one plugin, so other plugins' changes to them are dropped)"));
                Log.Write($"patch: navmesh {fk}: {decides.By} takes {picked}'s whole mesh (geometry, NNAM, pre-cut entries){(meshChanged || meshGone.Count > 0 ? "" : ", which is today's mesh")}");
            }
            else
            {
                int u0 = unit.Contains("NavmeshGeometry") ? source["NavmeshGeometry"] : -1;
                bool mixed = u0 >= 0 && unit.Any(f => source[f] != u0 && !FieldCompare.DeepEq(Held(f, source[f]), Held(f, u0), 0));
                if (mixed)
                {
                    var who = forwarded.Where(x => unit.Contains(x.Field)).Select(x => x.From).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    foreach (var f in unit)
                    {
                        if (source[f] != today[f] && !SetField(rec, f, copies.Of(today[f]))) throw new InvalidOperationException($"field {f} can't be set");
                        source[f] = today[f];
                    }
                    forwarded.RemoveAll(x => unit.Contains(x.Field));
                    if (who.Count > 0)
                        plan.Choices.Add(new(fk, first.RecordType, first.EditorID, "NavmeshGeometry", vs[^1].Plugin.FileName, who[^1], false,
                            $"the navmesh's geometry, NNAM and pre-cut entries are one mesh, and {string.Join(" and ", who)} changed only part of it while " +
                            $"another plugin's copy differs in the rest; today's mesh is kept (a mix would be a mesh no one made; redo the change in the Creation Kit if it is needed)"));
                    Log.Write($"patch: navmesh {fk}: its mesh would mix versions ({string.Join(", ", unit.Select(f => $"{f} from {vs[source[f]].Plugin.FileName}"))}); today's mesh is kept");
                }
                else if (u0 >= 0)
                {
                    foreach (var f in unit.Where(f => source[f] != u0))
                    {
                        if (!SetField(rec, f, copies.Of(u0))) throw new InvalidOperationException($"field {f} can't be set");
                        source[f] = u0;
                    }
                    Log.Write($"patch: navmesh {fk}: its mesh (geometry, NNAM, pre-cut entries) comes whole from {vs[u0].Plugin.FileName}");
                }
            }
        }

        // 0.41.0: a choice for the whole record that took nothing, because choices for its fields rank above it, says so. One that names
        // the same plugin as they do got what it asked for. The navmesh step above has its own reasons.
        foreach (var pk in picks.Where(pk => pk.FormKey == fk && pk.Field is null && !pk.Used && pk.Why is null && IndexOf(pk.Plugin) >= 0))
        {
            var above = ranksAbove.Where(by => Gives(IndexOf(pk.Plugin), byName[by.Field!])).ToList();
            if (above.Count == 0) continue;
            if (above.All(by => IndexOf(by.Plugin) == IndexOf(pk.Plugin))) pk.Used = true;
            else pk.Why = $"{string.Join(" and ", above.Select(by => $"{by.Label} decides {by.Typed}"))}, and a choice for a field ranks above one for the whole record";
        }

        // The merged lists go into the record (same order as their entries were collected).
        foreach (var (field, state) in merged)
        {
            if (state.Count == 0 && rec.GetType().GetProperty(field)!.GetValue(rec) is null) continue;
            var target = ListOf(rec, field);
            target.Clear();
            foreach (var x in state) target.Add(x.Mut);
        }
        foreach (var (field, value) in built)
        {
            var p = rec.GetType().GetProperty(field)!;
            if (p.SetMethod is not { IsPublic: true }) throw new InvalidOperationException($"field {Shown(field)} can't be set");
            p.SetValue(rec, value);
        }
        static object? VmadCopy(object? v) => v is IQuestAdapterGetter a ? a.DeepCopy() : v;
        // 0.41.0, for patch-decisions.json: the fields in which the copies differ, and those that something decided. A value that can't be
        // read is said so and never stops the record, which didn't need it.
        List<PatchDecisions.Field> DecidedFields()
        {
            var picked = picks.Where(pk => pk.FormKey == fk && pk.Used && pk.Field is not null).Select(pk => pk.Field!).ToHashSet();
            var decided = forwarded.Select(f => f.Field).Concat(plan.Choices.Where(c => c.FormKey == fk).Select(c => c.Field)).Concat(picked).ToHashSet();
            var fields = new List<PatchDecisions.Field>();
            foreach (var p in getterFields)
                try
                {
                    var held = new Dictionary<int, object?>();
                    for (int i = 0; i < vs.Count; i++)
                        if (FieldCompare.Compared(copies.Quest, i, vs[i].Rec, p, out var v)) held[i] = VmadCopy(v);
                    if (!decided.Contains(p.Name) && held.Values.All(v => FieldCompare.DeepEq(held.Values.First(), v, 0))) continue;
                    string Shows(int i) => IsVmad(p.Name) && copies.Quest is not null ? FieldCompare.Show(VmadCopy(Held(p.Name, i)), 600) : FieldCompare.Show(vs[i].Rec, p.Name);
                    PatchDecisions.Value ValueOf(int i)
                    {
                        var plugin = vs[i].Plugin.FileName;
                        if (!held.ContainsKey(i)) return new(plugin, null, false, null);
                        var same = PatchHas(p.Name, i);
                        return new(plugin, Shows(i), same, same || MeshField(p.Name) && !HoldsMesh(i) ? null : $"{fk}:{Shown(p.Name)}={plugin}");
                    }
                    var made = built.GetValueOrDefault(p.Name) ?? merged.GetValueOrDefault(p.Name)?.Select(x => x.Held).ToList();
                    fields.Add(new(p.Name, made is null ? Shows(source[p.Name]) : FieldCompare.Show(made, 600), Enumerable.Range(0, vs.Count).Select(ValueOf).ToList(), picked.Contains(p.Name),
                        decided.Contains(p.Name) || PatchHas(p.Name, today[p.Name]) ? null : along.GetValueOrDefault(p.Name)));
                }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    Log.Write($"patch: {LogName(first.RecordType, first.EditorID, fk)}: the values of {Shown(p.Name)} can't be shown: {e.GetType().Name}: {e.Message}");
                    if (decided.Contains(p.Name)) fields.Add(new(p.Name, $"(unreadable: {e.GetType().Name})", [], picked.Contains(p.Name)));
                }
            return fields;
        }
        bool ListSame(List<object?> a, List<object?> b)
        {
            if (a.Count != b.Count) return false;
            // as multisets: each entry of a takes one matching entry of b ([x,x,y] is not [x,y,y])
            var bb = BagOf(b);
            foreach (var x in a)
            {
                if (!bb.Contains(x)) return false;
                bb.Remove(x);
            }
            return true;
        }
        // stages and objectives are compared as in-memory copies when one was merged one level down, so built in memory. Else as the plugins have them:
        // a copy no longer knows its plugin's master list
        bool Unchanged(List<object?> now, List<object?> was) => now.Concat(was).Select(x => x?.GetType()).Distinct().Count() <= 1 ? ListSame(now, was)
            : ListSame(now.Select(QuestMerge.Plain).ToList(), was.Select(QuestMerge.Plain).ToList());
        // the patch's value of the field is the one plugin i's copy has
        bool PatchHas(string field, int i) => built.TryGetValue(field, out var bv) ? FieldCompare.DeepEq(bv, VmadCopy(Held(field, i)), 0)
            : merged.TryGetValue(field, out var st) ? Unchanged(st.Select(x => x.Held).ToList(), Items(Held(field, i)))
            : source[field] == i || FieldCompare.DeepEq(Held(field, source[field]), Held(field, i), 0);
        // Nothing differs from today's record: leave it out (an ITM would only add risk).
        var changed = getterFields.Any(p => !PatchHas(p.Name, today[p.Name]));
        // the B notes go in only for a record that got this far (a refused record has its own row); a record left out
        // because it equals today's says the game keeps those entries
        // (only the notes whose merged entry is still in the patch's final list)
        foreach (var (nf, entry, n) in removalNotes)
        {
            if (!merged.TryGetValue(nf, out var final) || !final.Any(x => ReferenceEquals(x.Held, entry)))
            {
                Log.Write($"patch: {fk} {nf}: a removal NOTE is dropped, a later plugin replaced the entry it was about");
                continue;
            }
            plan.Notes.Add(changed ? n : n.Replace("; the patch kept ", "; the game keeps ").Replace("; the patch has ", "; the game has "));
        }
        plan.Decided.Add(new(fk, first.RecordType, first.EditorID, DecidedFields(), forwarded));
        if (!changed)
        {
            plan.Notes.Add($"{first.RecordType} {first.EditorID} [{fk}]: the patched record would equal today's, so it is left out");
            Log.Write($"patch: {LogName(first.RecordType, first.EditorID, fk)} left out: the patched record would equal today's");
            return;
        }
        // A quest's topics and scenes and a topic's lines are records of their own: only the record itself goes in here,
        // and WritePatch puts the patch's own topics and lines inside it (0.19.0).
        ClearChildRecords(rec);
        plan.Notes.AddRange(copies.LeftOut(first.EditorID, rec));
        var asBuilt = copies.BuiltFrom(source, built);
        var plugins = vs.Select(v => v.Plugin.FileName).ToList();
        Log.Write($"patch: {LogName(first.RecordType, first.EditorID, fk)} built: {forwarded.Count} field(s) forwarded" +
                  (forwarded.Count > 0 ? $" ({string.Join(", ", forwarded.Select(f => $"{Shown(f.Field)} from {f.From}").Distinct())})" : "") +
                  (merged.Count > 0 ? $", {merged.Count} list(s) merged ({string.Join(", ", merged.Keys)})" : "") +
                  (built.Count > 0 ? $", built in memory: {string.Join(", ", built.Keys)}" : ""));
        // 0.19.0: an objective target or fragment alias the merge kept may name an alias another version's was kept
        // over: a Notes line, not a refusal (StarfieldPluginCheck NOTES, "0.19.0 (GapFix)", Step 4, checks after the build)
        // A failure of this check only loses the note, never the record.
        if (rec is IQuestGetter pq)
            try
            {
                foreach (var miss in QuestMerge.MissingAliasRefs(pq, vs.Select(v => v.Rec).OfType<IQuestGetter>().ToList()))
                {
                    plan.Notes.Add($"Quest {first.EditorID} [{fk}]: {miss}, because another plugin's version of the quest removes or replaces that alias; check it in the Creation Kit");
                    Log.Write($"patch: {LogName(first.RecordType, first.EditorID, fk)}: {miss}");
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                Log.Write($"patch: {LogName(first.RecordType, first.EditorID, fk)}: the alias reference check failed, so it is skipped: {e}");
            }
        plan.Records.Add(new(fk, first.RecordType, first.EditorID, rec, forwarded, plugins,
            source.Where(s => !merged.ContainsKey(s.Key) && !asBuilt.ContainsKey(s.Key)).ToDictionary(s => s.Key, s => vs[s.Value].Rec),
            merged.ToDictionary(m => m.Key, m => m.Value.Select(x => x.Held).ToList()))
        {
            Built = asBuilt, Versions = vs.Select(v => v.Rec).ToList(), MadeFrom = MadeFromOf(vs, forwarded),
            MergedFrom = merged.ToDictionary(m => m.Key, m => m.Value.Select(x => x.Held is not null && subMerged.Contains(x.Held) ? null : vs[x.Origin].Plugin.FileName).ToList()),
        });
    }

    /// <summary>List entries in hash buckets: Contains is a bucket lookup plus a deep compare (FieldCompare.DeepEq) on
    /// the few entries with the same hash.</summary>
    sealed class Bag(Func<object?, int> hash)
    {
        readonly Dictionary<int, List<object?>> buckets = new();
        public void Add(object? x)
        {
            var h = hash(x);
            if (!buckets.TryGetValue(h, out var list)) buckets[h] = list = new();
            list.Add(x);
        }
        public bool Contains(object? x) => buckets.TryGetValue(hash(x), out var list) && list.Any(y => ReferenceEquals(x, y) || FieldCompare.DeepEq(x, y, 0));
        public void Remove(object? x)
        {
            if (!buckets.TryGetValue(hash(x), out var list)) return;
            var at = list.FindIndex(y => ReferenceEquals(x, y) || FieldCompare.DeepEq(x, y, 0));
            if (at >= 0) list.RemoveAt(at);
        }
    }

    /// <summary>Sets rec.field to src's value (src is a deep copy, so nothing is shared with a plugin). False when the
    /// field can't be set.</summary>
    internal static bool SetField(IMajorRecord rec, string field, IMajorRecord src)
    {
        if (field == "MajorRecordFlagsRaw")
        {
            rec.MajorRecordFlagsRaw = (rec.MajorRecordFlagsRaw & CompressedFlag) | (src.MajorRecordFlagsRaw & ~(CompressedFlag | PartialFlag));
            return true;
        }
        var p = rec.GetType().GetProperty(field);
        var sp = src.GetType().GetProperty(field);
        if (p is null || sp is null) return false;
        var v = sp.GetValue(src);
        if (p.SetMethod is { IsPublic: true }) { p.SetValue(rec, v); return true; }
        if (p.GetValue(rec) is IList target)
        {
            target.Clear();
            if (v is IEnumerable items) foreach (var x in items) target.Add(x);
            return true;
        }
        return false;
    }

    /// <summary>A record's list, made when it has none.</summary>
    internal static IList ListOf(IMajorRecord rec, string field)
    {
        var p = rec.GetType().GetProperty(field)!;
        if (p.GetValue(rec) is IList list) return list;
        if (p.SetMethod is not { IsPublic: true }) throw new InvalidOperationException($"field {Misread.NameOf(p)} can't be set");
        list = (IList)System.Activator.CreateInstance(p.PropertyType)!;
        p.SetValue(rec, list);
        return list;
    }

    internal static void ClearChildRecords(IMajorRecord rec)
    {
        foreach (var p in rec.GetType().GetProperties())
        {
            if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
            var t = p.PropertyType;
            var elem = t.IsGenericType && typeof(IEnumerable).IsAssignableFrom(t) ? t.GetGenericArguments().LastOrDefault() : null;
            if (elem is not null && typeof(IMajorRecordGetter).IsAssignableFrom(elem) && p.GetValue(rec) is IList list) list.Clear();
        }
    }

    // ---------- writing ----------

    /// <summary>The TES4 author (CNAM) every patch is written with.</summary>
    public const string PatchAuthor = "sf-mod-check patch";

    /// <summary>A patch name to suggest instead of the refused one (0.31.0): ConflictPatch.esm, then
    /// ConflictPatch-MyLoadOrder.esm, -MyLoadOrder2.esm and so on, the first that is neither refused, nor in the load
    /// order (listed or turned off), nor a plugin file in the searched folders; null when none of the first 100 is free.</summary>
    internal static string? FreeName(string refused, IEnumerable<string> inOrder, IReadOnlyList<string> dirs)
    {
        var taken = new HashSet<string>(inOrder.Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase) { refused };
        var candidates = new[] { DefaultName, "ConflictPatch-MyLoadOrder.esm" }
            .Concat(Enumerable.Range(2, 98).Select(i => $"ConflictPatch-MyLoadOrder{i}.esm"));
        return candidates.FirstOrDefault(c => !taken.Contains(c) && GapCheck.Find(c, dirs) == null);
    }

    /// <summary>Why the plugin at path is an older sf-mod-check patch (its header's author is
    /// <see cref="PatchAuthor"/>), or null when it is not (0.30.0, A2).
    /// unreadable: why the header couldn't be read (null when it could), so null evidence then proves nothing.</summary>
    internal static string? OldPatchEvidence(string path, out string? unreadable)
    {
        unreadable = null;
        try
        {
            using var s = File.OpenRead(path);
            var head = new byte[24];
            // code review 0.30.0 round 4: a file with no whole plugin header (cut short by a broken copy, say) is
            // unreadable, never "another author's mod"
            if (s.Read(head, 0, 24) != 24 || Encoding.Latin1.GetString(head, 0, 4) != "TES4")
                unreadable = "it doesn't start with a plugin header; the file may be damaged";
            else
            {
                var size = BitConverter.ToUInt32(head, 4);
                if (size > s.Length - 24 || size > 16 * 1024 * 1024)
                    unreadable = "its header is cut short or too big; the file may be damaged";
                else
                {
                    var body = new byte[size];
                    s.ReadExactly(body);
                    foreach (var (t, d) in Subrecords.Parse(body, out _))
                        if (t == "CNAM" && Encoding.UTF8.GetString(d).TrimEnd('\0') == PatchAuthor)
                            return $"its header's author is \"{PatchAuthor}\"";
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            unreadable = SafeText.OneLine(e.Message);
            Log.Write($"can't read the header of {path}: {e.Message}");
        }
        // code review 0.30.0 round 5: a patch-sources.json beside the file is not evidence: one left over from an older
        // patch vouched for whatever plugin of that name is there now. Every patch since 0.9.0 has the author.
        return null;
    }

    /// <param name="Masters">the patch's master list</param>
    /// <param name="More">the masters it has for links that Mutagen doesn't list</param>
    /// <param name="Kept">the fields PatchFields.PutBack looks at</param>
    sealed record Ready(List<string> Masters, IReadOnlySet<string> More, List<PatchFields.Kept> Kept);

    /// <summary>Works out the plan with every copy under the patch's own master list (0.38.1, PatchLinks). That list comes from the plan, so the first
    /// plan is made from the plugins' own copies, and the next from the ones PatchLinks gives, until the list stays the same. Mostly no copy
    /// needs that, and the first plan stays. A record with a link that can't be renumbered, or a field that can't be written (PatchFields), leaves the plan.</summary>
    static (Plan Plan, Ready Ready) MakePlan(Func<Plan> build, PatchLinks links, LoadOrderSetup lo, List<Pick> picks, string dataDir, IReadOnlyList<string> overDirs)
    {
        var refused = new List<(FormKey FormKey, string Why)>();
        var more = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int round = 1; round <= 20; round++)
        {
            foreach (var pk in picks) { pk.Used = false; pk.Why = null; }
            Analyzer.Where = "working out the patch";
            var plan = build();
            // a number that may be a link stays as it is, and Mutagen can read it as another plugin's record under each list, so that the list never settles
            if (round > 5) refused.AddRange(Quietly(() => links.Check(plan)).Refused.ExceptBy(refused.Select(x => x.FormKey), x => x.FormKey));
            foreach (var (key, why) in refused) DropRefused(plan, key, why);
            while (true)
            {
                Analyzer.Where = "renumbering links for the patch";
                var masters = MastersOf(plan, lo, more);
                if (links.Renumber(masters, MastersOf(plan, lo, new HashSet<string>()))) break;
                var (cant, into) = Quietly(() => links.Check(plan));
                List<PatchFields.Kept> kept = [];
                if (cant.Count == 0 && into.SetEquals(more))
                {
                    Analyzer.Where = "looking for fields the patch can't hold";
                    (cant, kept) = Quietly(() => PatchFields.Look(plan, lo, dataDir, overDirs, links.Own));
                    if (cant.Count == 0) return (plan, new(masters, more, kept));
                }
                // a number that must change under this master list may stay under the next one
                if (into.SetEquals(more))
                {
                    refused.AddRange(cant);
                    foreach (var (key, why) in cant) DropRefused(plan, key, why);
                }
                more = into;
            }
            Log.Write($"patch: copies were renumbered, so the patch is worked out again (round {round + 1})");
        }
        throw new InvalidOperationException("the patch's master list changes every time the patch is worked out");
    }

    /// <summary>Writes the patch in a folder of its own, reads it back, puts back the values Mutagen changes (0.37.0,
    /// PatchFields.PutBack) and only then moves it into place, so a run that stops leaves the last patch as it was, and so does one
    /// whose patch reads back differently (0.37.1). Nothing is written for an empty plan.</summary>
    /// <returns>what reads back differently</returns>
    static List<string> MakePatch(Plan plan, Ready ready, LoadOrderSetup lo, string dataDir, IReadOnlyList<string> overDirs, string outDir, string name)
    {
        var target = Path.Combine(outDir, name);
        ClearLeftovers(outDir);
        if (plan.Records.Count == 0) return [];
        var work = Path.Combine(outDir, $"{WorkPrefix}{Guid.NewGuid():N}"[..18]);
        FileStream? inUse = null;
        try
        {
            Directory.CreateDirectory(work);
            inUse = new FileStream(Path.Combine(work, InUseName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            Analyzer.Where = $"writing {target}";
            WritePatch(plan, ready, dataDir, overDirs, work, name);
            var file = Path.Combine(work, name);
            Analyzer.Where = $"reading {target} back";
            var mismatches = ReadBack(file, plan, lo);
            if (mismatches.Count > 0) return mismatches;
            Analyzer.Where = $"writing {target}";
            var back = Quietly(() => PatchFields.PutBack(file, ready.Kept, dataDir, overDirs, ready.Masters));
            Log.Write($"patch: {back} field(s) that Mutagen changes written with the plugin's own values");
            Replace(file, target, work);
            return [];
        }
        finally
        {
            inUse?.Dispose();
            try { if (Directory.Exists(work)) Directory.Delete(work, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"note: the temporary folder {work} couldn't be deleted ({SafeText.OneLine(e.Message)}); delete it yourself");
            }
        }
    }

    /// <summary>MakePatch's folder is this and 8 hex digits, and holds InUseName, which the run keeps open.</summary>
    internal const string WorkPrefix = "patch-tmp-", InUseName = "in-use";

    /// <summary>Deletes the work folders that stopped runs left in outDir (0.37.0). A folder whose InUseName file is open
    /// belongs to a run that is still going and stays. A folder without that file is an older version's leftover, or, when
    /// it is empty, one that another run is just making, so an empty one stays.</summary>
    internal static void ClearLeftovers(string outDir)
    {
        foreach (var dir in Directory.EnumerateDirectories(outDir, WorkPrefix + "*").ToList())
        {
            var id = Path.GetFileName(dir)[WorkPrefix.Length..];
            if (id.Length != 8 || !id.All(char.IsAsciiHexDigitLower)) continue;
            try
            {
                var mark = Path.Combine(dir, InUseName);
                if (File.Exists(mark))
                    try { new FileStream(mark, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose(); }
                    catch (IOException) { Log.Write($"patch: {dir} belongs to a patch run that is still going; left alone"); continue; }
                else if (!Directory.EnumerateFileSystemEntries(dir).Any()) continue;
                Directory.Delete(dir, true);
                Log.Write($"patch: deleted {dir}, left by a run that was stopped");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"note: the temporary folder {dir}, left by a patch run that was stopped, couldn't be deleted ({SafeText.OneLine(e.Message)}); delete it yourself");
            }
        }
    }

    const string ReportName = "patch-report.md", WithPatchName = "Plugins-with-patch.txt", WithoutPatchName = "Plugins-without-patch.txt";

    /// <summary>Replaces the old patch. Its report, decisions and load order go first, into the work folder: a run stopped before it writes its own
    /// would leave them beside the new patch (0.37.1). They come back when the patch can't be replaced. The old patch-sources.json
    /// stays, because `patch check` sees that it describes another build.</summary>
    static void Replace(string file, string target, string work)
    {
        var old = new[] { ReportName, PatchDecisions.FileName, WithPatchName }.Select(n => (Here: Path.Combine(Path.GetDirectoryName(target)!, n), Aside: Path.Combine(work, n)))
            .Where(f => File.Exists(f.Here)).ToList();
        try
        {
            foreach (var (here, aside) in old) MoveOver(here, aside, here);
            MoveOver(file, target, target);
        }
        catch
        {
            foreach (var (here, aside) in old.Where(f => File.Exists(f.Aside))) File.Move(aside, here);
            throw;
        }
    }

    /// <summary>Moves a file. A virus scanner often opens a new file for a moment, so it waits up to 2 seconds, as BuildKit does.</summary>
    /// <param name="old">the file of the last run that the message names</param>
    static void MoveOver(string file, string target, string old)
    {
        for (var since = Stopwatch.StartNew(); ; Thread.Sleep(50))
            try { File.Move(file, target, true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (since.ElapsedMilliseconds > 2000)
                    throw new IOException($"{old} can't be replaced, so it is still the old one: {e.Message} If another program has it open (such as the Creation Kit or the game), close that program and run again", e);
            }
    }

    /// <summary>BuildKit reports on standard output and standard error; that goes to the log, so the RESULT line stays the program's own.</summary>
    internal static T Quietly<T>(Func<T> action)
    {
        var (output, error) = (Console.Out, Console.Error);
        var captured = new StringWriter();
        Console.SetOut(captured);
        Console.SetError(captured);
        try { return action(); }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
            foreach (var line in captured.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)) Log.Write("writer: " + line.TrimEnd());
        }
    }

    /// <summary>The masters of the patch: every plugin that has a version of a patched record (so the patch loads after all of them), and
    /// every plugin a copied value points into, in load order.</summary>
    /// <param name="more">the plugins that links Mutagen doesn't list point into</param>
    static List<string> MastersOf(Plan plan, LoadOrderSetup lo, IReadOnlySet<string> more)
    {
        foreach (var r in plan.Records)
            Owned.ForEach(r.Record, x => KeepRank((ExtraData)x, key => lo.Plugins.Any(p => p.FileName.Equals(key.ModKey.FileName, StringComparison.OrdinalIgnoreCase) && p.Mod.Factions.ContainsKey(key))));
        var index = lo.Plugins.ToDictionary(p => p.FileName, p => p.Index, StringComparer.OrdinalIgnoreCase);
        var masters = new HashSet<string>(plan.Records.SelectMany(r => r.Plugins), StringComparer.OrdinalIgnoreCase);
        foreach (var r in plan.Records)
        {
            masters.Add(r.FormKey.ModKey.FileName);
            // (a number that may be a link stays as it is in a copy PatchLinks made, and can name that small plugin itself: PatchLinks.Check refuses the record)
            foreach (var l in r.Record.EnumerateFormLinks()) if (!l.IsNull && l.FormKey.ModKey.FileName != PatchLinks.SmallName) masters.Add(l.FormKey.ModKey.FileName);
        }
        masters.UnionWith(more);
        var missing = masters.Where(m => !index.ContainsKey(m)).ToList();
        if (missing.Count > 0) throw new InvalidOperationException($"the patch would need masters that aren't loaded: {string.Join(", ", missing.Select(m => SafeText.OneLine(m)))}");
        return masters.OrderBy(m => index[m]).Select(m => lo.Plugins[index[m]].FileName).ToList();
    }

    static void WritePatch(Plan plan, Ready ready, string dataDir, IReadOnlyList<string> overDirs, string outDir, string name)
    {
        var patch = Plugin.New(name, PluginStyle.Light, PatchAuthor,"Local conflict patch for one load order. For your own game only: it holds other authors' data.");
        if (name.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)) patch.ModHeader.Flags &= ~StarfieldModHeader.HeaderFlag.Master;
        // Worldspaces go in before the cells: an exterior cell is written inside its worldspace's block (0.13.0).
        foreach (var r in plan.Records.Where(r => r.Record is not Cell and not IPlaced and not NavigationMesh and not DialogTopic and not DialogResponses))
        {
            var group = ((IMod)patch).TryGetTopLevelGroup(r.Record.GetType())
                ?? throw new InvalidOperationException($"no top-level group for {r.RecordType}");
            group.AddUntyped(r.Record);
        }
        foreach (var r in plan.Records.Where(r => r.Record is Cell))
            Place(patch, (Cell)r.Record, plan.Places[r.FormKey]);
        // and each placed object into its cell's persistent or temporary list, each navmesh into its cell's navmeshes
        // (the cell is in the patch by now)
        var cellsIn = plan.Records.Where(r => r.Record is Cell).ToDictionary(r => r.FormKey, r => (Cell)r.Record);
        foreach (var r in plan.Records.Where(r => r.Record is IPlaced or NavigationMesh))
        {
            var at = PlaceOf(plan, r);
            var cell = cellsIn.GetValueOrDefault(at.Cell)
                ?? throw new InvalidOperationException($"{r.RecordType} {r.FormKey} sits in cell {at.Cell}, which isn't in the patch");
            if (r.Record is NavigationMesh n) cell.NavigationMeshes.Add(n);
            else (at.Persistent ? cell.Persistent : cell.Temporary).Add((IPlaced)r.Record);
        }
        // 0.19.0: each topic into its quest's topics, then each dialogue line into its topic's lines, in the order of the
        // topic's TopicInfoList (lines it doesn't list at the end). The quest or topic is in the patch by now.
        var questsIn = plan.Records.Where(r => r.Record is Quest).ToDictionary(r => r.FormKey, r => (Quest)r.Record);
        foreach (var r in plan.Records.Where(r => r.Record is DialogTopic))
        {
            var q = DialogParentOf(plan, r);
            (questsIn.GetValueOrDefault(q) ?? throw new InvalidOperationException($"topic {r.FormKey} sits in quest {q}, which isn't in the patch"))
                .DialogTopics.Add((DialogTopic)r.Record);
        }
        var topicsIn = plan.Records.Where(r => r.Record is DialogTopic).ToDictionary(r => r.FormKey, r => (DialogTopic)r.Record);
        foreach (var byTopic in plan.Records.Where(r => r.Record is DialogResponses).GroupBy(r => DialogParentOf(plan, r)))
        {
            var topic = topicsIn.GetValueOrDefault(byTopic.Key)
                ?? throw new InvalidOperationException($"dialogue line {byTopic.First().FormKey} sits in topic {byTopic.Key}, which isn't in the patch");
            var order = (topic.TopicInfoList ?? []).Select((l, i) => (l.FormKey, i)).GroupBy(x => x.FormKey).ToDictionary(g => g.Key, g => g.First().i);
            foreach (var r in byTopic.OrderBy(r => order.TryGetValue(r.FormKey, out var i) ? i : int.MaxValue))
                topic.Responses.Add((DialogResponses)r.Record);
        }
        // A BlueprintShips file can become a master (a copied value points at a record it defines, or it holds a
        // version of a patched record). That file still loads after the patch, as after every plugin, so say so in
        // the report (0.12.0 code review, rounds 1 and 2).
        foreach (var m in ready.Masters.Where(LoadOrderSetup.IsBlueprint))
        {
            var why = new List<string>();
            if (plan.Records.Any(r => r.Plugins.Contains(m, StringComparer.OrdinalIgnoreCase) || r.FormKey.ModKey.FileName.String.Equals(m, StringComparison.OrdinalIgnoreCase)))
                why.Add("it has a version of a patched record");
            if (ready.More.Contains(m) || patch.EnumerateFormLinks().Any(l => !l.IsNull && l.FormKey.ModKey.FileName.String.Equals(m, StringComparison.OrdinalIgnoreCase)))
                why.Add("a value the patch copies points at a record that file defines");
            plan.Notes.Add($"the patch has the master {m}, because {string.Join(" and ", why)}; " +
                           "the game loads BlueprintShips files after every plugin, so the patch loads before this master, " +
                           "as a mod with such a master does");
            Log.Write($"patch: master {m} is a BlueprintShips file, which loads after the patch");
        }

        using var game = new GameData(dataDir, overDirs.Count > 0 ? overDirs : null);
        foreach (var m in ready.Masters) game.Open(m);
        Quietly(() => PluginWriter.Write(patch, outDir, game, new WriteOptions
        {
            Masters = ready.Masters.Select(m => ModKey.FromFileName(m)).ToList(),
            GapCheck = false,   // the gap check is a separate script; sf-mod-check check covers the plugin instead
        }));
    }

    static readonly PartWalker Owned = new(typeof(IExtraDataGetter));

    /// <summary>After an entry's owner comes a faction's rank or an actor's global variable. Mutagen gives that number as a link when another plugin has the faction, and
    /// always for an actor: -1 (no rank, no variable) is record FFFFFF of the plugin it read, and a rank a record of its first full master. Under the patch's
    /// masters it can write another number. As a faction owner, whose fields are the same bytes, both are written as they were (0.38.1).</summary>
    static void KeepRank(ExtraData x, Func<FormKey, bool> isFaction)
    {
        var (owner, number) = x.Owner switch
        {
            NpcOwner n => (n.Npc.FormKey, n.Global.FormKey.ID),
            UntypedOwner u => (u.OwnerData.FormKey, u.VariableData.FormKey.ID),
            _ => default,
        };
        if (number == DeepCompare.NoRank || x.Owner is UntypedOwner && isFaction(owner))
            x.Owner = new FactionOwner { Faction = new FormLink<IFactionGetter>(owner), RequiredRank = number == DeepCompare.NoRank ? -1 : (int)number };
    }

    /// <summary>A component's kind (its class, the same for a plugin's copy and an in-memory one), or null for a kind
    /// Mutagen reads only as unknown data.</summary>
    static string? ComponentKind(IAComponentGetter c)
    {
        var n = c.GetType().Name;
        if (n.EndsWith("BinaryOverlay", StringComparison.Ordinal)) n = n[..^"BinaryOverlay".Length];
        return n.Contains("Unknown", StringComparison.OrdinalIgnoreCase) ? null : n;
    }

    /// <summary>Puts a patched cell where the plugin it comes from has it: an interior block and sub-block, a
    /// worldspace's persistent cell, or an exterior block and sub-block of its worldspace (already in the patch).</summary>
    static void Place(StarfieldMod patch, Cell cell, CellPlace at)
    {
        if (at.World is not { } wk)
        {
            var block = patch.Cells.FirstOrDefault(b => b.BlockNumber == at.Block);
            if (block is null) patch.Cells.Add(block = new CellBlock { BlockNumber = at.Block, GroupType = GroupTypeEnum.InteriorCellBlock });
            var sub = block.SubBlocks.FirstOrDefault(s => s.BlockNumber == at.SubBlock);
            if (sub is null) block.SubBlocks.Add(sub = new CellSubBlock { BlockNumber = at.SubBlock, GroupType = GroupTypeEnum.InteriorCellSubBlock });
            sub.Cells.Add(cell);
            return;
        }
        var world = patch.Worldspaces.FirstOrDefault(w => w.FormKey == wk)
            ?? throw new InvalidOperationException($"cell {cell.FormKey} sits in worldspace {wk}, which isn't in the patch");
        if (at.Persistent) { world.TopCell = cell; return; }
        var wb = world.SubCells.FirstOrDefault(b => b.BlockNumberX == at.X && b.BlockNumberY == at.Y);
        if (wb is null) world.SubCells.Add(wb = new WorldspaceBlock { BlockNumberX = at.X, BlockNumberY = at.Y, GroupType = GroupTypeEnum.ExteriorCellBlock });
        var ws = wb.Items.FirstOrDefault(s => s.BlockNumberX == at.SubX && s.BlockNumberY == at.SubY);
        if (ws is null) wb.Items.Add(ws = new WorldspaceSubBlock { BlockNumberX = at.SubX, BlockNumberY = at.SubY, GroupType = GroupTypeEnum.ExteriorCellSubBlock });
        ws.Items.Add(cell);
    }

    /// <summary>Opens the written patch and compares every field of every record with what was meant. Returns one line
    /// per difference. Those are the copies under the patch's master list (PatchLinks), so a number that is a link must be the same too.</summary>
    static List<string> ReadBack(string path, Plan plan, LoadOrderSetup lo)
    {
        var diffs = new List<string>();
        if (ReadBackFailsForTest.Value) diffs.Add("made to differ by a test");
        using var written = StarfieldMod.CreateFromBinaryOverlay(path, StarfieldRelease.Starfield,
            new BinaryReadParameters { MasterFlagsLookup = new LoadOrder<IModMasterStyledGetter>(lo.Plugins.Select(p => (IModMasterStyledGetter)p.Mod)) });
        var got = written.EnumerateMajorRecords().ToDictionary(r => r.FormKey);
        foreach (var r in plan.Records)
        {
            if (!got.TryGetValue(r.FormKey, out var w)) { diffs.Add($"{r.RecordType} {r.EditorID} [{r.FormKey}] is missing from the written patch"); continue; }
            foreach (var p in FieldCompare.Fields(w.GetType()))
            {
                // a merged list: the written entries, in order, against the entries collected from the plugins
                if (r.Merged.TryGetValue(p.Name, out var want))
                {
                    var have = FieldCompare.Get(p, w) is IEnumerable e ? e.Cast<object?>().ToList() : new();
                    // 0.19.0: a stage or objective merged one level down was built in memory, so it is compared with an
                    // in-memory copy of the written one (DeepEq compares values of one type)
                    // (only stages and objectives are copied, so any other mismatch is reported, not thrown)
                    if (have.Count != want.Count || have.Zip(want).Any(x => !(x.First is not null && x.Second is not null && x.First.GetType() != x.Second.GetType()
                            ? DeepCompare.AsStored.Eq(QuestMerge.Plain(x.First), QuestMerge.Plain(x.Second), 0)
                            : DeepCompare.AsStored.Eq(x.First, x.Second, 0))))
                        diffs.Add($"{r.RecordType} {r.EditorID} [{r.FormKey}]: merged list {Misread.NameOf(p)} reads back differently ({have.Count} entries, {want.Count} meant){HighRank(r)}");
                    continue;
                }
                // 0.19.0: a value built in memory (a quest's merged script data), against an in-memory copy of the written one
                if (r.Built.TryGetValue(p.Name, out var wantBuilt))
                {
                    var haveBuilt = FieldCompare.Get(p, w) is IQuestAdapterGetter qa ? qa.DeepCopy() : FieldCompare.Get(p, w);
                    if (!DeepCompare.AsStored.Eq(haveBuilt, wantBuilt, 0))
                        diffs.Add($"{r.RecordType} {r.EditorID} [{r.FormKey}]: merged field {Misread.NameOf(p)} reads back differently from the value built");
                    continue;
                }
                // the written value against the plugin version it was copied from (both read from files)
                if (!r.Sources.TryGetValue(p.Name, out var src)) continue;   // a reader's bookkeeping, not a stored field (see BuildRecord)
                // A quest's Unknown is read from the header of its dialogue group, which the patch never writes (child
                // records aren't built), so it always reads back 0 (0.9.0 clean-folder test, 2026-11-20). Nothing is lost:
                // with no dialogue group in the patch there is no header to hold it, and the quest's dialogue (and its
                // group) still comes from the plugins that have one. Mutagen 0.54.4 writes 0 there for every quest it
                // writes, so the in-game-proven mergepatch patches did the same. Skipped only in that case: a written
                // quest with no dialogue and Unknown 0; any other mismatch is still reported.
                if (w is IQuestGetter wq && p.Name == nameof(IQuestGetter.Unknown) && wq.Unknown == 0 && wq.DialogTopics.Count == 0) continue;
                var sp = src.GetType() == w.GetType() ? p : src.GetType().GetProperty(p.Name);
                if (sp is null || !DeepCompare.AsStored.Eq(FieldCompare.Get(p, w), FieldCompare.Get(sp, src), 0))
                    diffs.Add($"{r.RecordType} {r.EditorID} [{r.FormKey}]: field {Misread.NameOf(p)} reads back differently from the plugin it was copied from{HighRank(r)}");
            }
        }
        if (got.Count != plan.Records.Count) diffs.Add($"the written patch holds {got.Count} records, not {plan.Records.Count}");
        return diffs;

        // Mutagen reads a rank as a record of the first full master, and as one of the patch itself when it has none; DeepCompare tells ranks from records only below 256
        string HighRank(PatchRecord r)
        {
            int rank = 0;
            Owned.ForEach(r.Record, x => { if (((ExtraData)x).Owner is FactionOwner { RequiredRank: >= 256 } f) rank = f.RequiredRank; });
            return rank == 0 || GameData.HeaderMasters(path).Any(m => RawHeader.Read(lo.Plugins.First(p => p.FileName.Equals(m, StringComparison.OrdinalIgnoreCase)).Path)!.Style == Style.Full) ? ""
                : $": the owner of one of its items has the faction rank {rank}, and a rank of 256 or more can't be checked in a patch without a full master";
        }
    }

    // ---------- the report ----------

    // Plugin text (EditorIDs, field values, plugin file names) in patch-report.md: one line, then the same escaping as
    // conflict's report.md (Report.Md in ConflictReport.cs: \ | < > [ ] ` * _), so a mod's text can't make a link, an image or HTML
    // when the report is opened in a Markdown viewer (/security-review 0.9.0).
    static string Md(string? s) => SfModCheck.Conflict.Report.Md(SafeText.OneLine(s ?? ""));
    static string Md(FormKey k) => Md(k.ToString());
    static string PluginCount(int n) => $"{n} plugin{(n == 1 ? "" : "s")}";

    static void WriteReport(string path, Plan plan, LoadOrderSetup lo, string name, List<string>? masters, string version, Mo2Profile? mo2 = null, string rerunOptions = "", VortexOrder? vortex = null, string? choicesFile = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Conflict patch: {name}");
        sb.AppendLine();
        sb.AppendLine($"Made by sf-mod-check {version} patch on {DateTime.Now:yyyy-MM-dd HH:mm}, for this load order only ({lo.OrderSource}).");
        if (choicesFile is not null) sb.AppendLine($"Made with the choices in {Md(Path.GetFileName(choicesFile))}.");
        sb.AppendLine("For your own game only: the patch holds other authors' data, so don't publish it.");
        sb.AppendLine();
        if (plan.Records.Count == 0)
        {
            // one clause for each reason the run has. A choice still counted as used is on a record that would equal today's
            static string The(int n) => n == 1 ? "the record" : $"the {n} records";
            var why = new List<string>();
            if (plan.Count.LeftAlone > 0) why.Add($"your choices file leaves out {The(plan.Count.LeftAlone)} under Left alone");
            if (plan.Count.Picks > 0) why.Add("your choices keep the values the game uses today");
            if (why.Count > 0 && plan.Count.NotBuilt > 0) why.Add($"{The(plan.Count.NotBuilt)} under Not built could not be built");
            sb.AppendLine(why.Count == 0 ? "Nothing to patch: no lost change could be brought back by a patch built here."
                : $"Nothing to patch: {string.Join(", ", why)}, and this run brings back no other change.");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("## Next steps");
            sb.AppendLine();
            if (mo2 != null)
            {
                // MO2 (0.16.0): the patch goes in as a mod of its own; the check runs on the profile again
                sb.AppendLine($"1. In MO2, use Create empty mod, copy `{name}` from this folder into the new mod's folder, enable the mod, and put `{name}` at the end of the plugin list.");
                sb.AppendLine($"2. Check it: run `sf-mod-check conflict --mo2 {LoadOrderInput.QuotedPath(mo2.Instance)} --profile \"{SafeText.OneLine(mo2.Profile)}\"{rerunOptions}` again: these lost changes should be gone. (`sf-mod-check check` doesn't read MO2 profiles yet, so it would report the masters kept in MO2 mod folders as not installed.)");
            }
            else if (vortex != null)
            {
                sb.AppendLine($"1. Install `{name}` from this folder in Vortex (zip it and drop the zip on Vortex's Mods page), enable it, and put it at the end of the load order.");
                sb.AppendLine($"2. Check it: {(vortex.ModlistFile == null ? "deploy, " : "")}export the load order again and run `{vortex.RerunCommand(rerunOptions)}`: these lost changes should be gone.");
            }
            else
            {
                sb.AppendLine($"1. Install `{name}` from this folder with your mod manager (zip it, or add it as a mod), and put it at the end of the load order.");
                sb.AppendLine("2. Check it: `sf-mod-check check " + name + "` (with --data if your game isn't Steam's), then run `sf-mod-check conflict` again: these lost changes should be gone.");
                sb.AppendLine("   Before installing, `sf-mod-check conflict --plugins Plugins-with-patch.txt --extra-data <this folder>` does the same check.");
            }
            if (plan.IncludeOfficial)
                sb.AppendLine("   Made with --include-official: it also restores changes one official plugin loses to another. `conflict` never lists those, so it can't show them restored.");
            sb.AppendLine("3. Try the affected places in game. Build the patch again whenever you add, remove or update a mod it lists as a master.");
            sb.AppendLine($"4. To change what the patch does and keep it so, put one choice on each line of a text file and build the patch again with `--choices <file>`. `<FormKey>:<Field>=<plugin>` takes that plugin's value, and `<FormKey>={PatchChoices.LeaveAloneWord}` leaves the record out. {PatchDecisions.FileName} has a ready-made line for every value that the patch didn't take.");
            sb.AppendLine();
            sb.AppendLine($"Masters ({masters?.Count ?? 0}, in load order): {string.Join(", ", (masters ?? new()).Select(m => Md(m)))}");
            sb.AppendLine();
            sb.AppendLine($"## Records in the patch ({plan.Records.Count})");
            sb.AppendLine();
            foreach (var r in plan.Records)
            {
                sb.AppendLine($"- {Md(r.RecordType)} {Md(r.EditorID)} [{Md(r.FormKey)}]");
                if (r.Parent)
                {
                    var kids = r.Record is ICellGetter
                        ? plan.Records.Where(o => IsCellChild(o.Record) && PlaceOf(plan, o).Cell == r.FormKey).ToList()
                        : new();
                    var what = r.Record is not ICellGetter ? "cells"
                        : kids.Any(k => k.Record is INavigationMeshGetter) && kids.Any(k => k.Record is not INavigationMeshGetter) ? "placed objects and navmeshes"
                        : kids.Any(k => k.Record is INavigationMeshGetter) ? "navmeshes" : "placed objects";
                    sb.AppendLine($"  - the parent of patched {what}, as the game uses it today (no field changed)");
                }
                foreach (var f in r.Fields) sb.AppendLine($"  - {Md(Misread.NameOf(r.RecordType, f.Field))} from {Md(f.From)}{(f.Text.Length > 0 ? $": {Md(f.Text)}" : "")}");
            }
            sb.AppendLine();
        }
        if (lo.Problems.Count > 0)
        {
            sb.AppendLine($"## Load-order problems ({lo.Problems.Count})");
            sb.AppendLine();
            sb.AppendLine("The patch was built without the plugins named here as not found or skipped.");
            sb.AppendLine();
            foreach (var p in lo.Problems) sb.AppendLine($"- {Md(p)}");
            sb.AppendLine();
        }
        var (kept, mergedLists) = (plan.Count.WinnerKept, plan.Count.ListsMerged);
        var later = plan.Choices.Count(c => !c.Picked && c.Forward);
        if (plan.Choices.Count > 0)
        {
            sb.AppendLine($"## Choices ({plan.Choices.Count}; {kept} kept the winner's value{(later > 0 ? $", {later} used the later of two losing plugins' values" : "")}{(mergedLists > 0 ? $", {mergedLists} lists merged entry by entry" : "")})");
            sb.AppendLine();
            sb.AppendLine("Both plugins changed these fields, so there is no safe automatic answer. To use the other plugin's value, run the same command again with the --pick line shown.");
            if (mergedLists > 0)
                sb.AppendLine("A list marked \"merged entry by entry\" keeps both plugins' entries and has no --pick line; to use one plugin's whole list instead, add `--pick <FormKey>:<Field>=<plugin>`.");
            sb.AppendLine();
            foreach (var c in plan.Choices)
            {
                sb.AppendLine($"- {Md(c.RecordType)} {Md(c.EditorID)} [{Md(c.FormKey)}], {Md(Misread.NameOf(c.RecordType, c.Field))}: {Md(c.Text)}");
                // the ready-to-copy option sits in a code span, which shows its text as is (no escapes to strip)
                if (!c.Picked) sb.AppendLine($"  - to use {Md(c.Other)}'s: {SfModCheck.Conflict.Report.Code(SafeText.OneLine($"--pick {c.FormKey}:{Misread.NameOf(c.RecordType, c.Field)}={c.Other}"))}");
            }
            sb.AppendLine();
        }
        var (notBuilt, leftAlone) = (plan.Refused.ToList(), plan.LeftAlone.ToList());
        string Row(NotBuiltRecord n) => $"- {Md(n.RecordType)} {Md(n.EditorID)} [{Md(n.FormKey)}]{(n.Fields.Count > 0 ? $" ({string.Join(", ", n.ShownFields.Select(f => Md(f)))})" : "")}: {Md(n.Why)}";
        if (leftAlone.Count > 0)
        {
            sb.AppendLine($"## Left alone ({leftAlone.Count})");
            sb.AppendLine();
            sb.AppendLine("Your choices file leaves these records out of the patch, so the changes named here stay lost. To have a record patched again, take its line out of the file.");
            sb.AppendLine();
            foreach (var n in leftAlone) sb.AppendLine(Row(n));
            sb.AppendLine();
        }
        if (notBuilt.Count > 0)
        {
            // 0.12.0: records lost to a BlueprintShips file can't be done by hand either; their reason says so
            sb.AppendLine(notBuilt.All(n => n.Blueprint)
                ? $"## Not built ({notBuilt.Count}): no patch can restore these"
                : $"## Not built ({notBuilt.Count}): do these by hand in the Creation Kit, except where the reason says otherwise");
            sb.AppendLine();
            foreach (var n in notBuilt) sb.AppendLine(Row(n));
            sb.AppendLine();
        }
        if (plan.NotCompared.Count > 0)
        {
            sb.AppendLine($"## Not fully compared ({PluginCount(plan.NotFullyCompared)}): a lost change may be missing here");
            sb.AppendLine();
            sb.AppendLine("sf-mod-check couldn't read or load all of these plugins, so this patch and the lists above may lack a conflict with them. `sf-mod-check check` on each says what can't be read.");
            sb.AppendLine();
            foreach (var n in plan.NotCompared) sb.AppendLine($"- {Md(n.Plugin)}: {Md(n.Why)}");
            sb.AppendLine();
        }
        if (plan.Notes.Count > 0)
        {
            sb.AppendLine("## Notes");
            sb.AppendLine();
            foreach (var n in plan.Notes) sb.AppendLine($"- {Md(n)}");
        }
        File.WriteAllText(path, sb.ToString());
    }
}
