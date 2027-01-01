// `sf-mod-check new` (0.43.0): writes a new plugin with nothing in it.
namespace SfModCheck;

public static class NewCommand
{
    /// <summary>The author that the Creation Kit gives a plugin.</summary>
    const string NoAuthor = "DEFAULT";

    /// <summary>The newest form version in the official plugins.</summary>
    internal const ushort FormVersion = 582;

    public const string Usage =
        "usage: sf-mod-check new <plugin> [--light | --medium] [--author \"<name>\"] [--description \"<text>\"]\n" +
        "  Writes a new plugin with nothing in it: no records and no masters. It never writes over a file. The name must end in\n" +
        "  .esm or .esp, and the game must accept it in Plugins.txt. copy --into and edit --new-record put the first records in it, and\n" +
        "  copy --into and edit --add-master add its masters.\n" +
        "  --light        a light plugin, which holds up to 2,048 records of its own\n" +
        "  --medium       a medium plugin, which holds up to 63,488\n" +
        "  --author       the author's name, in the plugin's header (without it, DEFAULT, as the Creation Kit writes)\n" +
        "  --description  what the plugin is, in the plugin's header\n" +
        "Exit 0 = written, 2 = refused or could not run.";

    public static readonly CommandSpec Spec = new("new", "Start a new plugin with nothing in it.")
    {
        Arguments = [new("plugin", "The new plugin file. It must not exist yet, and its folder must exist.", Accepts.Plugin) { Required = true }],
        Options =
        [
            new("--light", "Make a light plugin, which holds up to 2,048 records of its own.", Accepts.Switch) { Excludes = ["--medium"] },
            new("--medium", "Make a medium plugin, which holds up to 63,488 records of its own.", Accepts.Switch) { Excludes = ["--light"] },
            new("--author", "The author's name, in the plugin's header. Without it, the author is DEFAULT, as the Creation Kit writes.", Accepts.Text) { What = "the author's name", Example = "\"My Name\"" },
            new("--description", "What the plugin is, in the plugin's header.", Accepts.Text) { What = "the description in quotes", Example = "\"Adds one rifle.\"" },
        ],
        Writes = WriteKind.File,
        Returns = [new(OutputKind.Text, "stdout")],
        ExitCodes = [new(0, ExitResult.Ok, "The plugin was written."), new(2, ExitResult.Failed, "It refused or could not run.")],
    };

    public static int Run(string[] a, string version, string byline)
    {
        var plan = new Asked();
        var reader = new OptionReader(Spec);
        reader.Switch("--light", () => plan.Light = true);
        reader.Switch("--medium", () => plan.Medium = true);
        reader.Value("--author", v => { plan.Author = v; return null; }, before: () => plan.Author != null ? new("give --author once: a plugin has one author text.") : null);
        reader.Value("--description", v => { plan.Description = v; return null; }, before: () => plan.Description != null ? new("give --description once: a plugin has one description.") : null);
        reader.Argument(v =>
        {
            if (plan.Path != null) return new($"new makes one plugin per run: got {SafeText.OneLine(plan.Path)} and {SafeText.OneLine(v)}. A path with spaces needs quotes around it.", ShowUsage: true);
            plan.Path = v;
            return null;
        });
        if (reader.Read(a, out var help) is { } problem) { problem.Print(Usage); return Cannot("bad arguments; see the message above"); }
        if (help) { Console.WriteLine(Usage); return 0; }
        if (plan.Path == null) { Console.Error.WriteLine("new needs the plugin to make, for example: sf-mod-check new MyMod.esm\n" + Usage); return Cannot("no plugin name given"); }
        if (plan.Light && plan.Medium) { Console.Error.WriteLine("--light and --medium don't go in one run: a plugin has one type, so use the one you want."); return Cannot("--light with --medium"); }
        try
        {
            var full = CheckPath(plan.Path);
            var warnings = new List<string>();
            var bytes = Bytes(plan, warnings);
            // CreateNew: a file that is there since the check isn't written over
            using (var f = new FileStream(full, FileMode.CreateNew, FileAccess.Write)) f.Write(bytes);
            Console.WriteLine(byline);
            Console.WriteLine($"new plugin: {SafeText.OneLine(full)}, a {FormIdChange.Named(plan.Style)} plugin with the master flag, no records and no masters");
            foreach (var w in warnings) Console.WriteLine($"WARNING: {w}");
            Console.WriteLine($"RESULT: MADE ({SafeText.OneLine(Path.GetFileName(full))}{(warnings.Count == 0 ? "" : $"; {RecipeCommand.Count(warnings.Count, "warning")} about the texts")})");
            return 0;
        }
        catch (EditRefusedException e)
        {
            Console.Error.WriteLine($"new refused: {e.Reason}\n{e.Fix}");
            return Cannot(e.Reason, "REFUSED");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{SafeText.OneLine(plan.Path)} can't be written: {SafeText.OneLine(e.Message)}");
            return Cannot("the plugin can't be written; see the message above");
        }
    }

    static int Cannot(string why, string result = "CANNOT MAKE") { Console.WriteLine($"RESULT: {result} ({why})"); return 2; }

    sealed class Asked
    {
        public string? Path, Author, Description;
        public bool Light, Medium;
        public Style Style => Light ? Style.Light : Medium ? Style.Medium : Style.Full;
    }

    /// <summary>The full path of the new plugin. Throws EditRefusedException when it can't be one: the name rules are those of `patch --name`.</summary>
    static string CheckPath(string typed)
    {
        const string example = "for example MyMod.esm";
        string full;
        try { full = Path.GetFullPath(typed); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new EditRefusedException($"{SafeText.OneLine(typed)} isn't a usable path ({SafeText.OneLine(e.Message)}).", $"Give a file name, {example}.");
        }
        var (shown, name) = (SafeText.OneLine(full), Path.GetFileName(full));
        if (OperatingSystem.IsWindows() && DiffCommand.HasStreamColon(full))
            throw new EditRefusedException($"{shown} has a ':' after the drive, which writes into another file or folder (an NTFS stream).", $"Give a plain path, {example}.");
        if (name.FirstOrDefault(c => Path.GetInvalidFileNameChars().Contains(c)) is var bad && bad != '\0')
            throw new EditRefusedException($"{shown} has the character {BuildKit.GameData.Printable(bad.ToString())} in its name, which a file's name can't have.", $"Give a plain file name, {example}.");
        if (!BuildKit.GameData.IsPlainPluginName(name) || Path.GetExtension(name).ToLowerInvariant() is not (".esm" or ".esp"))
            throw new EditRefusedException($"{shown} isn't named like a plugin: the name must end in .esm or .esp.", $"Give a plain file name, {example}.");
        if (ReleaseRules.IsDroppedPluginName(name))
            throw new EditRefusedException($"{SafeText.OneLine(name)} ends in an official plugin's name or starts with BlueprintShips-, and Starfield removes such names from Plugins.txt, so the plugin would never load.", "Give another name.");
        if (Checker.IsOfficial(name))
            throw new EditRefusedException($"{SafeText.OneLine(name)} is the name of one of the game's own plugins, and one Data folder can't hold both.", "Give another name.");
        if (DiffCommand.RealPath(full, out var why, out var kind) == null)
            throw new EditRefusedException($"{shown} can't be checked ({SafeText.OneLine(why ?? "")}), so it can't be told where new would write.", $"{DiffCommand.PathHint(kind, "the new plugin")}, {example}.");
        if (File.Exists(full) || Directory.Exists(full)) throw new EditRefusedException($"{shown} already exists, and new never overwrites a file.", "Give a new file name, or move the old file away first.");
        if (!Directory.Exists(Path.GetDirectoryName(full))) throw new EditRefusedException($"The folder for {shown} doesn't exist.", "Make the folder first, or give a file in a folder that exists.");
        return full;
    }

    /// <summary>A plugin that is only a header, with the fields that the Creation Kit and the official plugins have and the numbers of a plugin with no record.</summary>
    static byte[] Bytes(Asked plan, List<string> warnings)
    {
        if (plan.Author is { } author) HeaderEdit.RefusePatchAuthor(author);
        var header = new byte[24];
        "TES4"u8.CopyTo(header);
        BitConverter.GetBytes(Flags.Master | (plan.Light ? Flags.Light : plan.Medium ? Flags.Medium : 0)).CopyTo(header, 8);
        BitConverter.GetBytes(FormVersion).CopyTo(header, 20);
        List<(string Type, byte[] Data)> fields =
        [
            ("HEDR", [.. BitConverter.GetBytes(0.96f), .. BitConverter.GetBytes(0), .. BitConverter.GetBytes(LinkPlaces.FirstModId)]),
            ("CNAM", HeaderEdit.Stored(plan.Author ?? NoAuthor, "author", warnings)),
        ];
        if (plan.Description is { } text) fields.Add(("SNAM", HeaderEdit.Stored(text, "description", warnings)));
        fields.Add(("INCC", new byte[4]));
        return Clean.PackHeader(header, fields);
    }
}
