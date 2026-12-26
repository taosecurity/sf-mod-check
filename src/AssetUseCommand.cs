// sf-mod-check asset-use: the command line of AssetUse.cs. Read only.
//   sf-mod-check asset-use <plugin> [--data <Data folder>] [--masters-dir <folder>]... [--mod-folder <folder>]...
//                          [--ini <file>]... [--language <xx>] [--max <n>] [--json] [--quiet] [--verbose] [--log <file>]
// Exit 0 = nothing missing, nothing unused, everything checked; 1 = a missing file, an unused file or something not
// checked; 2 = could not run. Text ends with one RESULT line; --json prints one object.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SfModCheck;

public static class AssetUseCommand
{
    public const string Usage =
        "usage: sf-mod-check asset-use <plugin> [--data <Data folder>] [--masters-dir <folder>]... [--mod-folder <folder>]...\n" +
        "                              [--ini <file>]... [--language <xx>] [--max <n>] [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "  Lists the model and voice files the plugin names, with their records and where each file is: loose, in a mod's\n" +
        "  archive, in the game's, or MISSING. Then lists the mod's own voice files (sound\\voice), meshes and geometry files\n" +
        "  that nothing found names. The mod's own files are those in the archives named after the plugin (MyMod - *.ba2) and\n" +
        "  in the folder beside it; an archive belongs to the plugin with the longest name that fits, and to MyMod.esm and\n" +
        "  MyMod.esp alike. In the game's Data folder only the voice and face folders named for the plugin count.\n" +
        "  For a file that the plugin doesn't use, other plugins are asked, by the same rules: the plugin's masters, the other\n" +
        "  plugins in its folder and in the --mod-folder and --masters-dir folders, and the installed plugins that have it as a\n" +
        "  master or have its name with another extension. One that uses the file is named. The game's own aren't asked.\n" +
        "  A model is listed when a field of a record is its path. A model named inside a longer block of data (an effect\n" +
        "  sequence, distance models, a furniture's markers) isn't listed or looked for; a note counts those.\n" +
        "  Voice files are listed for the voiced lines that the plugin adds. A * in a missing one stands for the voice type's\n" +
        "  folder: the line's conditions don't name the speaker.\n" +
        "  A file of the mod is \"not judged\", with the reason, when something that could name it couldn't be read, or when\n" +
        "  something isn't known, for example whose a loose file in the Data folder is that names it or has the same name.\n" +
        "  A file that nothing found names isn't always safe to delete: a script can build a path, and a plugin or mod that\n" +
        "  wasn't asked can use the file.\n" +
        "  <plugin>      the plugin file; its masters, with their archives and loose files, are found in its folder, then each\n" +
        "                --masters-dir, then --data\n" +
        "  --mod-folder  a folder whose loose meshes, geometry and voice files are all this mod's; may be given more than once\n" +
        "  --ini         another INI whose [Archive] lists count (after Starfield.ini and StarfieldCustom.ini)\n" +
        "  --language    the voice language whose archives load (default en); other languages' voice archives are skipped\n" +
        "                when a named file is looked for\n" +
        "  --max         rows shown in each list (default 100; 0 shows them all). The counts stay complete.\n" +
        "Exit 0 = every file listed was found and every file of the mod is used, 1 = a file is missing, a file isn't named by\n" +
        "anything found, a file wasn't judged or something couldn't be checked, 2 = could not run.";

    public static readonly CommandSpec Spec = new("asset-use", "List the model and voice files a plugin names, and the mod's files that nothing names.")
    {
        Help = "Says for each named file whether it is loose, in a mod's archive, in the game's or missing. A model named inside a longer block of data (an effect sequence, distance models) isn't listed; a note counts those. Then lists the voice, mesh and geometry files of the " +
               "plugin's own archives and folder that nothing found names. The plugin's masters, the other plugins in its folders and the installed plugins that have it as a master are asked by the same rules; the game's own aren't. " +
               "Such a file isn't always safe to delete: a script can build a path, and a plugin or mod that wasn't asked can use it. It changes nothing.",
        Arguments = [new("plugin", "The plugin to read. Its own archives and loose files are looked for beside it, and its masters, with their archives and loose files, in its folder, then each --masters-dir, then the Data folder.", Accepts.Plugin) { Required = true }],
        Options =
        [
            CommonOptions.Data,
            CommonOptions.MastersDirOfPlugin,
            new("--mod-folder", "A folder whose loose meshes, geometry and voice files are all this mod's.", Accepts.Folder)
                { What = "a folder", Example = "\"C:\\MyBuild\\out\"", Repeatable = true },
            CommonOptions.Ini,
            CommonOptions.Language,
            new("--max", "List at most this many rows in each list. 0 lists them all. The counts stay complete.", Accepts.Integer)
                { What = "a number of rows (0 = all)", Example = "20", Minimum = 0, Default = $"{AssetUse.DefaultMax}" },
            new("--json", "Print one JSON object.", Accepts.Switch),
            CommonOptions.Quiet with { Help = "Leave out the tool's name and version line and the heading." },
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Json, "stdout") { With = ["--json"] }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "Every file listed was found, and every file of the mod is used."),
            new(1, ExitResult.Attention, "A named file is missing, nothing found names a file of the mod, a file wasn't judged, or something couldn't be checked."),
            new(2, ExitResult.Failed, "It could not run."),
        ],
    };

    static string CannotRun(bool json, string version, string why) => json
        ? new JsonObject { ["tool"] = "sf-mod-check asset-use", ["version"] = version, ["result"] = "cannot run", ["error"] = why }
            .ToJsonString(new JsonSerializerOptions { WriteIndented = true })
        : $"RESULT: CANNOT CHECK ({why})";

    public static int Run(string[] a, string version, string byline)
    {
        bool json = a.Contains("--json");
        try
        {
            var code = RunLogged(a, version, byline, out var resultPrinted, out var cantWhy);
            if (code == 2 && !resultPrinted) Console.WriteLine(CannotRun(json, version, cantWhy));
            return code;
        }
        catch (Exception e)
        {
            Console.WriteLine(Fatal.ResultLine(e, () => CannotRun(json, version, $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}")));
            Fatal.AfterResult(() =>
            {
                Console.Error.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log sf-mod-check-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { Log.Close(); }
    }

    static int RunLogged(string[] a, string version, string byline, out bool resultPrinted, out string cantWhy)
    {
        resultPrinted = false;
        cantWhy = "bad arguments; see the message above";
        string? plugin = null, logFile = null;
        var inis = new List<string>();
        var modFolders = new List<string>();
        string language = "en";
        bool quiet = false, verbose = false, json = false;
        int max = AssetUse.DefaultMax;
        using var input = new LoadOrderInput(allowPlugin: true, command: "asset-use", positionalPlugin: true);
        var reader = new OptionReader(Spec);
        input.Register(reader, "--data", "--masters-dir");
        reader.Refuse(o => new($"asset-use reads one plugin and its masters, so it doesn't take {o}: give the plugin file as the first argument, and its masters' folder with --masters-dir or --data.",
                $"asset-use doesn't take {o}"),
            "--plugin", "--plugins", "--mo2", "--profile", "--extra-data");
        reader.Value("--mod-folder", modFolders.Add);
        reader.Value("--ini", inis.Add);
        reader.Value("--language", v =>
        {
            if (v.Length is < 2 or > 6 || !v.All(char.IsAsciiLetter))
                return new($"--language needs a voice language code as in the archive names (en, de, fr, es, it, ja, pl, ptbr, zhhans), not \"{SafeText.OneLine(v)}\"", "--language needs a language code");
            language = v;
            return null;
        });
        reader.Value("--max", v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out max) ? null
            : new ArgProblem($"--max needs a whole number of rows, 0 or more (0 lists them all), not \"{SafeText.OneLine(v)}\".", "--max needs a whole number"));
        reader.Value("--log", v => { logFile = v; });
        reader.Switch("--json", () => json = true);
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Argument(v =>
        {
            if (plugin != null) return new($"asset-use reads one plugin per run: got {SafeText.OneLine(plugin)} and {SafeText.OneLine(v)}. Run it once for each plugin.", "more than one plugin given");
            plugin = v;
            return null;
        });
        if (reader.Read(a, out var help) is { } problem)
        {
            problem.Print(Usage);
            cantWhy = problem.Why ?? cantWhy;
            return 2;
        }
        if (help) { Console.WriteLine(Usage); return 0; }
        if (string.IsNullOrWhiteSpace(plugin))
        {
            Console.Error.WriteLine("asset-use needs the plugin file to read, for example: sf-mod-check asset-use MyMod\\MyMod.esm");
            Console.Error.WriteLine(Usage);
            cantWhy = "no plugin given";
            return 2;
        }
        int at = 0;
        if (input.TryOption(["--plugin", plugin], ref at, Usage) != true) return 2;

        if (!quiet && !json) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        if (logFile != null && Log.ToFile(logFile, Log.KeepInis(inis)) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
        Log.Write($"sf-mod-check {version} asset-use on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");
        if (!input.Resolve(out var why)) { cantWhy = why; return 2; }
        if (AssetIndex.IniProblem(inis) is { } badIni) { Console.Error.WriteLine(badIni.Message); cantWhy = badIni.Why; return 2; }

        var r = AssetUse.Run(new AssetUseSettings(input.Plugin!, input.DataDir) { MastersDirs = input.MastersDirs, Inis = inis, Language = language, ModFolders = modFolders });
        resultPrinted = true;
        if (json) Console.WriteLine(AssetUse.Json(r, version, max));
        else
        {
            if (!quiet && r.Error == null) Console.WriteLine($"sf-mod-check {version} asset-use of {SafeText.OneLine(r.Plugin)}\n");
            AssetUse.WriteText(Console.Out, r, max);
        }
        return r.ExitCode;
    }
}
