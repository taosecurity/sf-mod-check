// The one table of commands and options (0.36.0). Each command declares itself once, as a CommandSpec beside its code;
// OptionReader.cs reads the command line from it, and "commands --json" (CommandsCommand.cs) prints it. The fields are those of the PMT
// command list v1 (https://taosecurity.github.io/starfield-pmt-guide/appendix/command-list.html), which says what each
// one means.
namespace SfModCheck;

/// <summary>The types of value an argument or option takes ("accepts" in the list).</summary>
public enum Accepts { Plugin, Archive, Folder, File, LoadOrder, Mo2Folder, DataFolder, Record, RecordType, Text, Integer, Number, Choice, Switch, Group }

/// <summary>What a command writes when it runs with only what it needs.</summary>
public enum WriteKind { Nothing, File, Folder }

public enum OutputKind { Text, Json, Tsv, Html, Markdown, Plugin, Files }

public enum ExitResult { Ok, Attention, Failed }

/// <summary>One value of a Choice.</summary>
public sealed record ParamChoice(string Value, string? Help = null);

/// <summary>An option (its name starts with dashes), an argument (a plain word) or one part of a group.</summary>
public sealed record Param(string Name, string Help, params Accepts[] Accepts)
{
    public bool Required { get; init; }
    public bool Repeatable { get; init; }
    public string? Default { get; init; }
    public string? ValueName { get; init; }
    public char? Separator { get; init; }
    /// <summary>The option names a file or folder the command writes.</summary>
    public bool Output { get; init; }
    public string? BelongsTo { get; init; }
    /// <summary>The option is on the table and OptionReader refuses it: the work on it hasn't ended (0.44.0). No release has one.</summary>
    public bool NotBuilt { get; init; }
    public string[] Needs { get; init; } = [];
    public string[] Excludes { get; init; } = [];
    public string[] RecordTypes { get; init; } = [];
    public string[] Extensions { get; init; } = [];
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public ParamChoice[] Choices { get; init; } = [];
    public Param[] Parts { get; init; } = [];

    /// <summary>For the message when the value is missing, not for the list: "--data needs {What} after it, for example:
    /// --data {Example}".</summary>
    public string What { get; init; } = "a value";
    public string Example { get; init; } = "<value>";

    public bool IsSwitch => Accepts is [SfModCheck.Accepts.Switch];
}

/// <summary>How to try a command first: the switch, and what the preview itself writes.</summary>
public sealed record CommandPreview(string Option, WriteKind Writes);

/// <summary>One thing a run gives back. Where is "stdout" or the option that names the file or folder.</summary>
public sealed record CommandOutput(OutputKind Kind, string Where)
{
    public string[] With { get; init; } = [];
    public string? File { get; init; }
    public string? Records { get; init; }
}

public sealed record CommandExit(int Code, ExitResult Result, string Meaning);

/// <summary>One command: its words, its arguments and options, and what it writes and returns.</summary>
public sealed record CommandSpec(string Name, string Summary)
{
    public string? Help { get; init; }
    /// <summary>The whole command is refused, as Param.NotBuilt says of an option.</summary>
    public bool NotBuilt { get; init; }
    public Param[] Arguments { get; init; } = [];
    public Param[] Options { get; init; } = [];
    public string[][] OneOf { get; init; } = [];
    public WriteKind Writes { get; init; }
    public string? WritesTo { get; init; }
    public CommandPreview? Preview { get; init; }
    public CommandOutput[] Returns { get; init; } = [];
    public CommandExit[] ExitCodes { get; init; } = [];

    /// <summary>The option with this exact name, or null.</summary>
    public Param? Option(string name) => Array.Find(Options, o => o.Name == name);
}

public static class CommandTable
{
    /// <summary>Every command on the table, in the order a menu shows them.</summary>
    public static readonly CommandSpec[] All = [CheckCli.Spec, FindCommand.Spec, CellCommand.Spec, LinesCommand.Spec, ScenesCommand.Spec, SkipsCommand.Spec,
        SummaryCommand.Spec, FlagsCommand.Spec, TextCommand.Spec, OverridesCommand.Spec, VoiceLinesCommand.Spec, VoiceFormatCommand.Spec,
        AssetUseCommand.Spec, SpecCheckCommand.Spec,
        ConflictCommand.Spec, PatchCommand.Spec, PatchCheck.Spec, GapCheck.Spec,
        ReleaseCommand.Spec, ForbiddenTextCommand.Spec, TriageCommand.Spec, DiffCommand.Spec, VersionPatchCommand.Spec, CleanCommand.Spec, NewCommand.Spec, EditCommand.Spec, CopyCommand.Spec, LocalizeCommand.Spec, RecipeCommand.Spec,
        Ba2Command.ListSpec, Ba2Command.ExtractSpec, Ba2Find.Spec, KeptFilesCommand.Spec, CommandsCommand.Spec];
}

/// <summary>Options that several commands share, declared once. A command that needs another wording or type copies one
/// with "with { ... }".</summary>
public static class CommonOptions
{
    public static readonly Param Plugins = new("--plugins", "The load order to read. Without it, the game's own Plugins.txt is read.", Accepts.LoadOrder)
        { What = "a Plugins.txt file", Example = "\"%LOCALAPPDATA%\\Starfield\\Plugins.txt\"" };
    public static readonly Param Data = new("--data", "The game's Data folder. Without it, Steam's usual folder is used.", Accepts.DataFolder)
        { What = "the game's Data folder", Example = "\"D:\\XboxGames\\Starfield\\Content\\Data\"" };
    public static readonly Param ExtraData = new("--extra-data", "A folder with more plugins, archives and files, which win over the Data folder's.", Accepts.Folder)
        { What = "a folder", Example = "\"C:\\MyBuild\\out\"" };
    public static readonly Param Mo2 = new("--mo2", "Read the load order of a Mod Organizer 2 profile. Give the folder that holds ModOrganizer.ini.", Accepts.Mo2Folder)
        { What = "the MO2 instance folder (the one with ModOrganizer.ini)", Example = "\"C:\\Modding\\MO2\"", Excludes = ["--plugins"] };
    public static readonly Param Profile = new("--profile", "The Mod Organizer 2 profile's name. Without it, the profile selected in ModOrganizer.ini is read.", Accepts.Text)
        { What = "an MO2 profile name", Needs = ["--mo2"] };
    public static readonly Param VortexLoadOrder = new("--vortex-loadorder", "Read the load order from a Vortex export. The files are those in the Data folder. With --vortex-modlist too, each plugin is read from its mod's staging folder, so mods not deployed yet are read too.", Accepts.File)
        { What = "a Vortex load order export (a .json file)", Example = "\"C:\\Exports\\loadorder.json\"", Excludes = ["--plugins", "--mo2", "--profile"] };
    public static readonly Param VortexModlist = new("--vortex-modlist", "The Modlist Backup extension's modlist export, which says which mods are enabled and holds Vortex's conflict rules. The mods in Vortex's staging folder are read only with it.", Accepts.File)
        { What = "a modlist export (a .json file)", Example = "\"C:\\Exports\\modlist.json\"", Needs = ["--vortex-loadorder"] };
    public static readonly Param VortexStaging = new("--vortex-staging", "Vortex's mod staging folder. Without it, the folder that the deployment record in Data names is read, else Vortex's usual one.", Accepts.Folder)
        { What = "Vortex's mod staging folder (in Vortex: Settings, Mods)", Example = "\"D:\\Vortex\\starfield\\mods\"", Needs = ["--vortex-loadorder", "--vortex-modlist"] };
    public static readonly Param Plugin = new("--plugin", "Read only this plugin and its masters, with no Plugins.txt.", Accepts.Plugin)
        { What = "a plugin file (.esm, .esp or .esl)", Excludes = ["--plugins", "--mo2", "--profile", "--vortex-loadorder", "--extra-data"] };
    public static readonly Param MastersDir = new("--masters-dir", "A folder to look for masters in before the Data folder.", Accepts.Folder)
        { What = "a folder", Example = "\"C:\\MyBuild\\out\"", Repeatable = true };
    /// <summary>--masters-dir of the commands whose plugin is their first argument.</summary>
    public static readonly Param MastersDirOfPlugin = MastersDir with { What = "a folder that holds the plugin's masters" };
    /// <summary>Of the commands that read one plugin and can read many in one run (0.44.0).</summary>
    public static readonly Param PluginsFrom = new("--plugins-from", "A text file that names plugins to read in this run, one path on each line. Blank lines and # lines are left out.", Accepts.File)
        { What = "a text file with one plugin on each line", Example = "plugins.txt" };
    public static readonly Param Log = new("--log", "Write a log to this file, for a bug report.", Accepts.File)
        { What = "a file name", Example = "sf-mod-check-log.txt", Output = true };
    public static readonly Param Ini = new("--ini", "Also read this INI's [Archive] lists for the archives the game loads.", Accepts.File)
        { What = "an INI file", Repeatable = true };
    public static readonly Param Language = new("--language", "The voice language whose archives count: en, de, fr, es, it, ja, pl, ptbr or zhhans.", Accepts.Text)
        { What = "a language code such as en or de", Default = "en" };
    public static readonly Param MaxMemory = new("--max-memory", "Stop, with exit code 3, when the run uses more than this many GB of memory. Without it, there is no limit.", Accepts.Number)
        { What = "a number of GB", Example = "8", ValueName = "GB", Minimum = 0.000001, Maximum = 1_000_000 };
    public static readonly Param Verbose = new("--verbose","Also print the log on standard error.", Accepts.Switch);
    public static readonly Param Quiet = new("--quiet", "Leave out the tool's name and version line.", Accepts.Switch);
    /// <summary>--quiet of the commands that read a load order and print a heading.</summary>
    public static readonly Param QuietHeading = Quiet with { Help = "Leave out the tool's name and version line, the heading and the progress lines." };
}
