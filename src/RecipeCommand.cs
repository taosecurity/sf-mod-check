// `sf-mod-check recipe` (0.39.0): runs the commands of a text file, one on each line, into a new folder, and says later
// whether what they were made from has changed. 0.41.0: also clean and check lines, a start line, blanks to fill in (FixPlan.cs
// writes them), and --list, --add and --remove for the lines themselves (RecipeLines.cs).
//   sf-mod-check recipe <file> --out <new folder> [--quiet] [--verbose] [--log <file>]
//   sf-mod-check recipe <file> --check <folder> [--quiet] [--verbose] [--log <file>]
//   sf-mod-check recipe <file> --list [--json] | --add "<line>" | --remove <number> --stamp <stamp>
// A line goes to the command's own Run in this process and never to a shell. The command table (CommandTable.cs)
// says which options name files, so an option that a command gets later works here without a change.
// Exit 0 = every file was kept, or nothing has changed; 1 = a proof failed, or something has changed; 2 = refused or couldn't run.
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuildKit;

namespace SfModCheck;

/// <summary>A recipe, read and checked before any line runs.</summary>
public sealed class Recipe
{
    /// <summary>One line that runs: its number, its text, and the command with its arguments, whose paths are full ones.</summary>
    /// <param name="Input">the full path of the plugin it reads</param>
    /// <param name="Out">what its --out names: a plugin, clean's folder, or "" for check</param>
    /// <param name="Makes">the name of the plugin it makes; null for check</param>
    /// <param name="Made">where the command leaves that plugin: in the recipe's folder, or in a folder of its own in there</param>
    public sealed record Line(int Number, string Text, string Command, string[] Args, string Input, string Out, string? Makes, string? Made);

    /// <summary>A file a line reads: the path as the line has it, and the full one.</summary>
    public sealed record Input(string Path, string Full);

    /// <summary>A line that isn't blank or a comment, with the reason why --add wouldn't save it (null: none). A run can still stop at it.</summary>
    public sealed record Entry(int Number, string Text, EditRefusedException? Problem)
    {
        /// <summary>Throws the problem, with the line's number, when there is one.</summary>
        public void Require()
        {
            if (Problem != null) throw new EditRefusedException($"line {Number}: {Problem.Reason}", Problem.Fix);
        }
    }

    public List<Entry> Entries { get; } = [];
    public List<Line> Lines { get; } = [];
    public List<Input> Inputs { get; } = [];
    /// <summary>The plugins of the start lines. The lines after one name it without its folder.</summary>
    readonly List<string> starts = [];

    /// <summary>The last line so far that makes a file of this name, or null. A later line can read the file by its name.</summary>
    Line? Maker(string name) => Lines.FindLast(l => name.Equals(l.Makes, StringComparison.OrdinalIgnoreCase));
    string? Started(string name) => starts.Find(s => name.Equals(Path.GetFileName(s), StringComparison.OrdinalIgnoreCase));

    static readonly Accepts[] Files = [Accepts.Plugin, Accepts.Archive, Accepts.File, Accepts.LoadOrder];
    static readonly Accepts[] Folders = [Accepts.Folder, Accepts.DataFolder, Accepts.Mo2Folder];

    /// <summary>The word of the line that names the plugin the lines after it change.</summary>
    internal const string Start = "start";
    static readonly CommandSpec[] Commands = [EditCommand.Spec, CopyCommand.Spec, CleanCommand.Spec, CheckCli.Spec];

    internal static bool IsCommand(string line) => line.Split(' ', '\t')[0] is var word && (word == Start || Array.Exists(Commands, c => c.Name == word));

    /// <summary>What a line has where its author must still decide: &lt;fill in: what goes there&gt;.</summary>
    internal static readonly Regex Blank = new("<fill in[^>]*>?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static EditRefusedException Refused(string why, string fix) => new(why, fix);

    /// <summary>Reads the recipe for a run into the folder (a full path). Throws EditRefusedException, which names the line.</summary>
    public static Recipe Read(string file, string folder)
    {
        var recipe = Of(RecipeLines.Load(file).Text, Path.GetDirectoryName(file)!, folder);
        recipe.Entries.ForEach(e => e.Require());
        if (!recipe.Lines.Exists(l => l.Makes != null)) throw new EditRefusedException($"{SafeText.OneLine(Path.GetFileName(file))} has no command that makes a file.", $"Write one command on each line, for example: {RecipeCommand.LineExample}");
        return recipe;
    }

    /// <summary>Reads every line, also after one that can't run.</summary>
    /// <param name="from">the folder that the lines' paths count from</param>
    internal static Recipe Of(string text, string from, string folder)
    {
        var recipe = new Recipe();
        var number = 0;
        foreach (var raw in text.Split('\n'))
        {
            number++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            EditRefusedException? problem = null;
            if (Blank.Match(line) is { Success: true } blank)
                problem = Refused($"a blank isn't filled in yet: {SafeText.OneLine(blank.Value)}", "Put what it asks for in its place, or delete the line to leave that finding as it is.");
            // a line with a blank still makes its file for the lines after it
            try { recipe.Add(number, problem == null ? line : Blank.Replace(line, ""), from, folder); }
            catch (EditRefusedException r) { problem ??= r; }
            recipe.Entries.Add(new(number, line, problem));
        }
        return recipe;
    }

    void Add(int number, string text, string from, string folder)
    {
        var words = Words(text) ?? throw Refused("a quote mark isn't closed.", "Put a quote mark at both ends of a text or path with spaces.");
        if (words is [Start, ..]) { AddStart(words, from); return; }
        var spec = Array.Find(Commands, c => c.Name == words[0])
            ?? throw Refused($"\"{SafeText.OneLine(words[0])}\" isn't a command that a recipe takes.", $"Start the line with {Start}, {string.Join(", ", Commands.SkipLast(1).Select(c => c.Name))} or {Commands[^1].Name}, for example: {RecipeCommand.LineExample}");
        string? output = null, input = null;
        var outputAt = 0;
        Line? inputMaker = null;
        bool byName = false, readsEarlier = false;
        (string Path, Line Maker)? twin = null;   // a file from outside with the name of a new one
        string Value(Param p, string v)
        {
            if (p.Output)
            {
                if (output != null) throw Refused($"{p.Name} is given twice.", $"Give each line one new {(spec == CleanCommand.Spec ? "folder" : "file")}.");
                if (spec == CleanCommand.Spec) CheckFolderName(p.Name, v);
                else if (!GameData.IsPlainPluginName(v)) throw Refused($"{p.Name} {SafeText.OneLine(v)} isn't a plain plugin file name.", $"Give only a name, such as {p.Example}: the new file goes into the recipe's --out folder.");
                return Path.Combine(folder, output = v);
            }
            var isFile = p.Accepts.Any(Files.Contains);
            if (v.Trim().Length == 0 || !isFile && !p.Accepts.Any(Folders.Contains)) return v;
            if (isFile && Maker(v) is { } earlier)
            {
                byName = readsEarlier = true;
                if (p == spec.Arguments[0]) inputMaker = earlier;
                return Path.Combine(folder, earlier.Makes!);
            }
            if (isFile && Started(v) is { } start)
            {
                byName = true;
                return start;
            }
            var full = FullPath(v, from);
            if (!isFile) return full;
            if (!File.Exists(full)) throw Refused($"there is no file {SafeText.OneLine(full)}, and no earlier line makes a {SafeText.OneLine(v)}.", "Check the path. It counts from the recipe's own folder, and a path with spaces needs quotes around it.");
            Reads(v, full);
            if (Maker(Path.GetFileName(full)) is { } maker) twin ??= (v, maker);
            return full;
        }

        var args = new List<string> { "--quiet" };   // the recipe's own version line is enough
        // one report and one log for the whole recipe, no file outside its folder, and one plugin on each line, which clean writes
        var taken = spec.Options.ToLookup(o => !(o.Name is "--json" or "--verbose" or "--all" or "--no-hints" or "--plugins-from" || o.Name == "--preview" && spec == CleanCommand.Spec || o.Output && o.Name != spec.WritesTo));
        var reader = new OptionReader(spec with { Options = [.. taken[true]] });
        reader.Refuse(name => throw Refused($"{name} isn't taken on a line.", "Leave it out. --verbose and --log go after the recipe file's name."), [.. taken[false].Select(o => o.Name)]);
        foreach (var o in taken[true])
        {
            if (o.IsSwitch) reader.Switch(o.Name, () => args.Add(o.Name));
            else if (o.Parts.Length > 0)
                reader.Group(o.Name, v => { args.Add(o.Name); args.AddRange(v.Select((x, i) => Value(o.Parts[i], x))); return null; }, tooFew: new($"{o.Name} needs {o.What}, for example: {o.Name} {o.Example}"));
            else reader.AsIs(o.Name, v => { args.Add(o.Name); args.Add(Value(o, v)); if (o.Output) outputAt = args.Count - 1; return null; });
        }
        reader.Argument(v => { args.Add(input = Value(spec.Arguments[0], v)); return null; });
        if (reader.Read([.. words.Skip(1)], out var help) is { } problem) throw Refused(problem.Message.TrimEnd('.') + ".", $"See sf-mod-check {spec.Name} --help.");
        if (help) throw Refused("--help isn't taken on a line.", $"Run sf-mod-check {spec.Name} --help by itself.");
        if (output == null && spec.WritesTo != null) throw Refused($"{spec.WritesTo} is missing.", $"Give {(spec == CleanCommand.Spec ? "a name for the new folder, for example: clean MyMod.esm --out cleaned" : $"the new file's name, for example: {RecipeCommand.LineExample}")}");
        string? makes = output, made = output == null ? null : Path.Combine(folder, output);
        if (spec == CleanCommand.Spec)
        {
            makes = Path.GetFileName(input);
            if (makes == null || !GameData.IsPlainPluginName(makes)) throw Refused("clean takes one plugin in a recipe.", "Name an .esm, .esp or .esl file. To clean a mod archive, run clean by itself.");
            made = Path.Combine(made!, makes);
        }
        if (makes != null && Maker(makes) is { } before)
        {
            // edit and clean can change a file that an earlier line made; the new one takes its place when it is proved
            if (inputMaker != before || spec == CopyCommand.Spec) throw Refused($"an earlier line makes {SafeText.OneLine(makes)} already.", $"Give each line's new file its own name{(spec == CopyCommand.Spec ? "" : $", or change that one: {spec.Name} {SafeText.OneLine(makes)}")}.");
            if (spec == EditCommand.Spec) args[outputAt] = made = Path.Combine(folder, StepFolder(number), makes);
        }
        if (readsEarlier)
        {
            if (twin is var (path, by)) throw Refused($"{SafeText.OneLine(path)} has the name of the file that line {by.Number} makes, and this line reads new files too, so the name would mean two plugins.", $"Give line {by.Number}'s {spec.WritesTo ?? "--out"} another name.");
            args.InsertRange(1, [CommonOptions.MastersDir.Name, folder]);   // the new files come before older ones of the same name
        }
        // a changed copy of the plugin still finds the masters that are beside the original, also when that is the game's own folder
        if (byName)
            foreach (var dir in starts.Select(s => Path.GetDirectoryName(s)!).Distinct())
                if (!TriageCommand.HasStarfield(dir)) args.AddRange([CommonOptions.MastersDir.Name, dir]);
                else if (!args.Contains(CommonOptions.Data.Name)) args.AddRange([CommonOptions.Data.Name, dir]);
        Lines.Add(new(number, text, spec.Name, [.. args], input ?? "", output ?? "", makes, made));
        if (Mistake(spec, [.. args]) is { } mistake) throw Refused(mistake.TrimEnd('.') + ".", $"See sf-mod-check {spec.Name} --help.");
    }

    /// <summary>What the command's reader of arguments says against a line; null for nothing. It looks for no folder, field, master or record.</summary>
    static string? Mistake(CommandSpec spec, string[] args)
    {
        if (spec == CopyCommand.Spec) return CopyCommand.Parse(args).Error;
        if (spec == CheckCli.Spec) return CheckCli.LineProblem(args, out _);
        string? error;
        if (spec == CleanCommand.Spec) CleanCommand.Parse(args, out error, out _);
        else if (EditCommand.Parse(args, out error, out _) != null && !args.Any(a => spec.Option(a) is { Output: false } && a != CommonOptions.Quiet.Name && a != CommonOptions.Data.Name && a != CommonOptions.MastersDir.Name))
            error = "the line names no change for edit to make";   // edit says so only when it has read the plugin
        return error;
    }

    void AddStart(List<string> words, string from)
    {
        if (words.Count != 2) throw Refused($"{Start} takes one plugin.", $"Name the plugin that the lines below change, for example: {Start} \"C:\\My Mods\\MyMod.esm\"");
        var full = FullPath(words[1], from);
        var name = Path.GetFileName(full);
        if (!GameData.IsPlainPluginName(name)) throw Refused($"{SafeText.OneLine(words[1])} isn't a plugin.", "Name an .esm, .esp or .esl file.");
        if (!File.Exists(full)) throw Refused($"there is no file {SafeText.OneLine(full)}.", "Check the path. It counts from the recipe's own folder, and a path with spaces needs quotes around it.");
        if (Maker(name) != null || Started(name) != null) throw Refused($"an earlier line has {SafeText.OneLine(name)} already.", "Give one plugin of each name.");
        Reads(words[1], full);
        starts.Add(full);
    }

    void Reads(string path, string full)
    {
        if (!Inputs.Exists(i => i.Full.Equals(full, StringComparison.Ordinal))) Inputs.Add(new(path, full));
    }

    static string FullPath(string path, string from)
    {
        try { return Path.GetFullPath(path, from); }
        catch (ArgumentException e) { throw Refused($"{SafeText.OneLine(path)} isn't a usable path ({SafeText.OneLine(e.Message)}).", "Correct the path."); }
    }

    /// <summary>The folder where a line makes the new version of a file that is there already.</summary>
    static string StepFolder(int number) => $".line-{number}";

    /// <summary>clean's --out: one new folder in the recipe's folder.</summary>
    void CheckFolderName(string option, string name)
    {
        // the rules of a plain file name, without a plugin's ending
        if (name.StartsWith('.') || GameData.IsPlainPluginName(name) || !GameData.IsPlainPluginName(name + ".esm") || name.TrimEnd('.', ' ') != name || name.Equals(RecipeSources.FileName, StringComparison.OrdinalIgnoreCase))
            throw Refused($"{option} {SafeText.OneLine(name)} isn't a plain folder name.", "Give only a name, such as cleaned: the new folder goes into the recipe's --out folder.");
        if (Lines.Exists(l => l.Out.Equals(name, StringComparison.OrdinalIgnoreCase))) throw Refused($"an earlier line makes the folder {SafeText.OneLine(name)} already.", "Give each clean line its own folder name.");
    }

    /// <summary>A line's words, as a Windows command line has them: quotes keep spaces, and \" is a quote mark (so is "" inside
    /// quotes). Null when a quote isn't closed.</summary>
    internal static List<string>? Words(string line)
    {
        var words = new List<string>();
        StringBuilder? word = null;
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (!quoted && char.IsWhiteSpace(c))
            {
                if (word != null) words.Add(word.ToString());
                word = null;
                continue;
            }
            word ??= new();
            var slashes = 0;
            while (i < line.Length && line[i] == '\\') { slashes++; i++; }
            if (i >= line.Length || line[i] != '"')
            {
                word.Append('\\', slashes);
                if (slashes > 0) i--;   // the character after them comes next
                else word.Append(c);
                continue;
            }
            word.Append('\\', slashes / 2);   // before a quote mark, two of them stand for one
            if (slashes % 2 == 1) word.Append('"');
            else if (quoted && i + 1 < line.Length && line[i + 1] == '"') { word.Append('"'); i++; }
            else quoted = !quoted;
        }
        if (quoted) return null;
        if (word != null) words.Add(word.ToString());
        return words;
    }
}

/// <summary>recipe-sources.json: what the files of one folder were made from, with a SHA-256 of each.</summary>
public static class RecipeSources
{
    public const int Schema = 1;
    public const string FileName = "recipe-sources.json";

    /// <summary>A file and its hash. An input's path is the one its line has, so it counts from the recipe's folder.</summary>
    public sealed record Source(string Path, string Sha256);
    public sealed record Manifest(int Schema, string Tool, string Made, Source Recipe, List<Source> Inputs);

    /// <summary>Reads a manifest; null when the file isn't one.</summary>
    public static Manifest? Read(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path), PatchSources.Json) is { Schema: Schema, Recipe.Sha256: not null, Inputs: not null } m
                && m.Inputs.TrueForAll(i => i is { Path: not null, Sha256: not null }) ? m : null;
        }
        catch (JsonException) { return null; }
    }
}

public static class RecipeCommand
{
    public const string Example = "sf-mod-check recipe MyPatch.txt --out MyPatch-build";
    public const string LineExample = "edit MyMod.esm --out MyMod-light.esm --set-light";

    public const string Usage =
        "usage: sf-mod-check recipe <recipe file> --out <new folder> [--quiet] [--verbose] [--log <file>]\n" +
        "       sf-mod-check recipe <recipe file> --check <folder> [--quiet] [--verbose] [--log <file>]\n" +
        "       sf-mod-check recipe <recipe file> --list [--json]\n" +
        "       sf-mod-check recipe <recipe file> --add \"<line>\"\n" +
        "       sf-mod-check recipe <recipe file> --remove <line number> --stamp <stamp>\n" +
        "  Runs the edit, copy and clean commands in a text file, so that you can make the same plugins again, and says later whether\n" +
        "  what they were made from has changed. A recipe looks like this:\n" +
        "    # the sword from MyMod, in a light plugin\n" +
        "    copy MyMod.esm --record MyMod_Sword --out Sword.esm\n" +
        "    edit Sword.esm --out Sword-light.esm --set-light\n" +
        "  Each line is one command as you would type it, without the program's name. Lines that start with # and blank\n" +
        "  lines are left out. Nothing else is accepted, and nothing goes to a shell, so a variable such as %APPDATA% isn't filled in.\n" +
        "  A line's --out is a file name without a folder: every new file goes into the recipe's --out folder. A later line can read\n" +
        "  that file by the same name. Every other path counts from the folder the recipe is in. --json, --verbose and --log aren't\n" +
        "  taken on a line, nor are clean's --all and --preview and check's --no-hints, --fix-plan and --plugins-from.\n" +
        "  When a line reads an earlier line's file, masters are looked for in the new folder first, then in the line's own\n" +
        "  --masters-dir folders, then, for copy, in the folders of the plugins it reads, then in the Data folder.\n" +
        "  start          a line such as: start \"C:\\My Mods\\MyMod.esm\". The lines after it name that plugin without its folder, and an edit\n" +
        "                 line can give its new file the same name: edit MyMod.esm --out MyMod.esm --sort-masters. Each such line changes\n" +
        "                 what the line before it made, so you can delete one and the others still work. The original stays as it is.\n" +
        "                 Masters are looked for in its folder too.\n" +
        "  clean          takes one plugin, and its --out is a folder name: clean MyMod.esm --out cleaned. Clean's reports are in that folder,\n" +
        "                 and the cleaned plugin is beside the recipe's other new files too, where a later line can read it. A plugin\n" +
        "                 that is clean already goes there as it is.\n" +
        "  check          a line such as: check MyMod.esm. It lists what check finds in a new file. It makes no file, and\n" +
        "                 findings don't stop the recipe.\n" +
        "  <fill in: ...> a blank that `check --fix-plan` leaves where you must decide. The recipe is refused until every blank is\n" +
        "                 filled in or its line is deleted.\n" +
        "  --out          the folder to make. It must not exist yet, so nothing is ever written over. When a line is refused, fails or\n" +
        "                 leaves a record out, the recipe stops there, the folder is deleted, and the RESULT line names the line.\n" +
        "                 With a clean line, it can't be inside the game's Data folder, because clean writes nothing there.\n" +
        "                 Beside the new files, recipe-sources.json has a SHA-256 of the recipe and of each file its lines name.\n" +
        "  --check        a folder that this recipe made: say whether the recipe or a file its lines name has changed since. It writes\n" +
        "                 nothing. It compares whole files, not records, and it doesn't look at masters that no line names or at the\n" +
        "                 new files themselves.\n" +
        "  --list         list the recipe's lines with their numbers, why --add wouldn't save a line, and the file's stamp\n" +
        "  --json         with --list: print one JSON object\n" +
        "  --add          put a line at the end of the recipe. A line isn't saved when it has an option that its command doesn't take,\n" +
        "                 lacks one that it needs, or reads a file that isn't there. A run can still stop at a saved line, for example\n" +
        "                 for a wrong value, or for a folder, master, field or record that doesn't exist. Without a file of that name,\n" +
        "                 a new recipe is made.\n" +
        "  --remove       take out the line with this number, as --list gives it. It is refused when a later line needs it.\n" +
        "  --stamp        with --remove: the stamp that --list printed. When the file has changed since, nothing is taken out.\n" +
        "                 Comments, blank lines and the other lines stay as they are.\n" +
        "  --quiet        leave out the tool's name and version line\n" +
        "  --verbose      also print the log (each line's steps and proofs in detail) to stderr\n" +
        "  --log <file>   write that log to a file, for a bug report\n" +
        "Exit 0 = every new file was kept, or nothing has changed, or the lines were listed or saved, 1 = a proof failed, or something has changed,\n" +
        "2 = refused or could not run.";

    static readonly string[] Ways = ["--out", "--check", "--list", "--add", "--remove"];
    static string[] NotWith(string way) => [.. Ways.Where(w => w != way)];

    public static readonly CommandSpec Spec = new("recipe", "Run a text file of edit, copy and clean commands into a new folder.")
    {
        Help = "Each line of the recipe is one command, and # starts a comment. Every new file goes into one new folder, so nothing is written over, and it is all or nothing: " +
               "one line that is refused or fails stops the recipe, and the folder is deleted. With --check it says whether the recipe or a file its lines name has changed since. " +
               "--list, --add and --remove list and change the lines of the recipe file itself.",
        Arguments = [new("recipe", "The text file with the commands. Paths in it count from the folder it is in.", Accepts.File) { Required = true }],
        Options =
        [
            new("--out", "The folder to make for the new files. It must not exist yet, and with a clean line in the recipe it can't be inside the game's Data folder.", Accepts.Folder)
                { What = "a new folder", Example = "MyPatch-build", ValueName = "new folder", Output = true, Excludes = NotWith("--out") },
            new("--check", "A folder that this recipe made. Says whether the recipe or a file its lines name has changed since, and writes nothing.", Accepts.Folder)
                { What = "a folder that the recipe made", Example = "MyPatch-build", Excludes = NotWith("--check") },
            new("--list", "List the recipe's lines with their numbers, why --add wouldn't save a line, and the file's stamp.", Accepts.Switch) { Excludes = NotWith("--list") },
            new("--add", "Put this line at the end of the recipe file. A line isn't saved when it has an option that its command doesn't take, lacks one that it needs, or reads a file that isn't there. A run can still stop at a saved line, for example for a wrong value, or for a folder, master, field or record that doesn't exist. Without a file of that name, a new recipe is made.", Accepts.Text)
                { What = "one line in quotes", Example = $"\"{LineExample}\"", ValueName = "line", Excludes = NotWith("--add") },
            new("--remove", "Take the line with this number out of the recipe file. Refused when a later line needs it, or when the file has changed since it was listed.", Accepts.Integer)
                { What = "a line number from --list", Example = "3", ValueName = "line number", Minimum = 1, Needs = ["--stamp"], Excludes = NotWith("--remove") },
            new("--stamp", "The stamp that --list printed, which says that the file is still the one listed.", Accepts.Text)
                { What = "the stamp that --list printed", Example = "1f2e3d4c5b6a", Needs = ["--remove"] },
            new("--json", "Print the list as one JSON object.", Accepts.Switch) { Needs = ["--list"] },
            CommonOptions.Quiet,
            CommonOptions.Verbose,
            CommonOptions.Log with { Example = "recipe-log.txt" },
        ],
        OneOf = [Ways],
        Writes = WriteKind.Folder,
        WritesTo = "--out",
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Files, "--out"), new(OutputKind.Json, "--out") { File = RecipeSources.FileName }, new(OutputKind.Json, "stdout") { With = ["--list", "--json"] }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "Every new file was kept, or with --check nothing has changed. With --list, --add and --remove: it was done."),
            new(1, ExitResult.Attention, "A proof failed, so nothing was kept, or with --check something has changed."),
            new(2, ExitResult.Failed, "It refused or could not run, so nothing was kept or changed."),
        ],
    };

    sealed class Args
    {
        public string? Recipe, Out, Check, Add, Stamp, Log;
        public int? Remove;
        public bool List, Json, Quiet, Verbose;
    }

    static (Args? Args, ArgProblem? Problem, bool Help) Parse(string[] a)
    {
        var o = new Args();
        static ArgProblem? Once(ref string? into, string v, string what)
        {
            if (into != null) return new($"give {what} once: got {SafeText.OneLine(into)} and {SafeText.OneLine(v)}. A path with spaces needs quotes around it.");
            into = v;
            return null;
        }
        var reader = new OptionReader(Spec);
        reader.Value("--out", v => Once(ref o.Out, v, "--out"));
        reader.Value("--check", v => Once(ref o.Check, v, "--check"));
        reader.Switch("--list", () => o.List = true);
        reader.AsIs("--add", v => Once(ref o.Add, v, "--add"));
        reader.Value("--remove", v =>
        {
            if (o.Remove != null) return new("give --remove once: the numbers of the lines after it change. List the recipe again for the next one.");
            if (!int.TryParse(v, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) || n < 1) return new($"--remove needs a line number from --list, not \"{SafeText.OneLine(v)}\".");
            o.Remove = n;
            return null;
        });
        reader.Value("--stamp", v => Once(ref o.Stamp, v, "--stamp"));
        reader.Switch("--json", () => o.Json = true);
        reader.Value("--log", v => { o.Log = v; });
        reader.Switch("--quiet", () => o.Quiet = true);
        reader.Switch("--verbose", () => o.Verbose = true);
        reader.Argument(v => Once(ref o.Recipe, v, "the recipe file"));
        if (reader.Read(a, out var help) is { } problem) return (null, problem, false);
        if (help) return (null, null, true);
        if (string.IsNullOrWhiteSpace(o.Recipe)) return (null, new($"give the recipe file, for example: {Example}"), false);
        if (new[] { o.Out != null, o.Check != null, o.List, o.Add != null, o.Remove != null }.Count(x => x) != 1)
            return (null, new($"give --out with a new folder to run the recipe, or --check with a folder it made, or one of --list, --add and --remove for its lines, for example: {Example}"), false);
        if (o.Json && !o.List) return (null, new("--json goes with --list."), false);
        if (o.Remove == null != (o.Stamp == null)) return (null, new(o.Stamp == null ? "--remove needs --stamp with the stamp that --list printed, so that an old line number can't take out another line." : "--stamp goes with --remove."), false);
        return (o, null, false);
    }

    public static int Run(string[] a, string version, string byline) => Run(a, version, byline, Console.Out, Console.Error);

    /// <summary>The command, writing to the given streams (the tests run it in process, for EditProof.CorruptForTest).</summary>
    public static int Run(string[] a, string version, string byline, TextWriter stdout, TextWriter stderr)
    {
        try { return RunLogged(a, version, byline, stdout, stderr); }
        catch (EditRefusedException r)
        {
            var (reason, fix) = (SafeText.OneLine(r.Reason), SafeText.OneLine(r.Fix));
            stderr.WriteLine($"recipe refused: {reason}");
            stderr.WriteLine(fix);
            Log.Write($"stopped: {reason} {fix}");
            stdout.WriteLine($"RESULT: REFUSED ({reason.TrimEnd('.')})");
            return 2;
        }
        catch (Exception e)
        {
            stdout.WriteLine(Fatal.ResultLine(e, () => $"RESULT: CANNOT RUN ({SafeText.OneLine(Fatal.Why(e))})"));
            Fatal.AfterResult(() =>
            {
                stderr.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log recipe-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { Log.Release(); }
    }

    static int RunLogged(string[] a, string version, string byline, TextWriter stdout, TextWriter stderr)
    {
        var (o, problem, help) = Parse(a);
        if (help) { stdout.WriteLine(Usage); return 0; }
        if (o == null)
        {
            stderr.WriteLine(problem!.Message);
            stderr.WriteLine(Usage);
            stdout.WriteLine("RESULT: CANNOT RUN (bad arguments; see the message above)");
            return 2;
        }
        if (!o.Quiet) stderr.WriteLine(byline);
        if (o.Verbose) Log.ToStderr();
        var file = FullPath(o.Recipe!, "the recipe");
        if (o.Add == null && !File.Exists(file)) throw new EditRefusedException($"there is no recipe file {file}.", "Check the path (a path with spaces needs quotes around it).");
        if (o.List || o.Add != null || o.Remove != null)
        {
            if (!OpenLog(a, o.Log, version, [(file, "the recipe")], stdout, stderr)) return 2;
            return o.List ? RecipeLines.List(file, o.Json, version, stdout) : o.Add != null ? RecipeLines.Add(file, o.Add, stdout) : RecipeLines.Remove(file, o.Remove!.Value, o.Stamp!, stdout);
        }
        var folder = Path.TrimEndingDirectorySeparator(FullPath(o.Out ?? o.Check!, o.Out != null ? "--out" : "--check"));
        return o.Out != null ? Make(a, o, file, folder, version, stdout, stderr) : Check(a, o, file, folder, version, stdout, stderr);
    }

    static string FullPath(string path, string what)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { throw new EditRefusedException($"{what} {path} isn't a usable path ({e.Message}).", "Correct the path."); }
    }

    /// <summary>Opens the --log file, which can't be a file the run reads; false, with the reason printed, when it can't be used.
    /// The lines' commands write into it too.</summary>
    static bool OpenLog(string[] a, string? log, string version, IEnumerable<(string Path, string What)> reads, TextWriter stdout, TextWriter stderr)
    {
        if (log != null)
        {
            if (Log.ToFile(log, [.. reads]) is { } error)
            {
                stderr.WriteLine(error);
                stdout.WriteLine($"RESULT: CANNOT RUN ({Log.FailWhy})");
                return false;
            }
            Log.Hold();
        }
        Log.Write($"sf-mod-check {version} recipe on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");
        return true;
    }

    /// <summary>A place for a recipe's new folder that isn't inside the game.</summary>
    internal static string Outside(string name) => Path.Combine(CleanCommand.Documents(), name);

    internal static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    /// <summary>A path's last part, for a message.</summary>
    internal static string Name(string path) => SafeText.OneLine(Path.GetFileName(path));

    static int Make(string[] a, Args o, string file, string folder, string version, TextWriter stdout, TextWriter stderr)
    {
        if (Directory.Exists(folder) || File.Exists(folder)) throw new EditRefusedException($"--out {folder} exists already, and a recipe only writes into a new folder.", "Give a new folder name, or move the old folder away first.");
        if (!Directory.Exists(Path.GetDirectoryName(folder))) throw new EditRefusedException($"the folder for --out {folder} doesn't exist.", "Make that folder first, or check the path.");
        var recipe = Recipe.Read(file, folder);
        if (recipe.Lines.Find(l => l.Command == CleanCommand.Spec.Name) is { } cleans && CleanCommand.InsideGameData(folder))
            throw new EditRefusedException($"--out {folder} is inside the game's folder (a folder above it holds Starfield.esm), and the clean of line {cleans.Number} writes nothing there.", $"Give --out a folder outside the game, for example \"{Outside(Path.GetFileName(folder))}\".");
        if (!OpenLog(a, o.Log, version, recipe.Inputs.Select(i => (i.Full, "a file the recipe reads")).Prepend((file, "the recipe")), stdout, stderr)) return 2;
        stdout.WriteLine($"sf-mod-check {version} recipe: {Name(file)} -> {SafeText.OneLine(folder)}");
        var clock = Stopwatch.StartNew();
        // hashed before the first line runs, so a file that changes meanwhile counts as changed
        RecipeSources.Source Hashed(string path, string full)
        {
            var hash = PatchSources.Sha256Of(full);
            Log.Write($"recipe: reads {Log.Describe(full)}, SHA-256 {hash}");
            return new(path, hash);
        }
        var sources = new RecipeSources.Manifest(RecipeSources.Schema, $"sf-mod-check {version}", PatchSources.Utc(DateTime.UtcNow),
            Hashed(Path.GetFileName(file), file), recipe.Inputs.ConvertAll(i => Hashed(i.Path, i.Full)));
        Directory.CreateDirectory(folder);
        var (kept, checks) = (false, "");
        List<string> Show(StringWriter report)
        {
            var lines = report.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();
            foreach (var l in lines) stdout.WriteLine($"  {l}");   // the only RESULT line at the start of a line is the recipe's
            return lines;
        }
        try
        {
            foreach (var line in recipe.Lines)
            {
                stdout.WriteLine($"line {line.Number}: {SafeText.OneLine(line.Text)}");
                Log.Write($"recipe: line {line.Number}: {line.Text}");
                using var report = new StringWriter();
                if (line.Makes == null)
                {
                    try { checks += $"check of {CheckCli.OnLine(line.Args, report)}; "; }
                    catch (EditRefusedException r) { throw new EditRefusedException($"line {line.Number}: {r.Reason}", r.Fix); }
                    Show(report);
                    continue;
                }
                var final = Path.Combine(folder, line.Makes);
                if (line.Command != "clean") Directory.CreateDirectory(Path.GetDirectoryName(line.Made)!);   // clean makes its own
                Func<string[], string, string, TextWriter, TextWriter, int> run = line.Command switch { "edit" => EditCommand.Run, "copy" => CopyCommand.Run, _ => CleanCommand.Run };
                var code = run(line.Args, version, "", report, stderr);
                var lines = Show(report);
                if (code == 0 && line.Command == "clean")
                {
                    // a plugin that is clean already goes on as it is
                    var from = File.Exists(line.Made) ? line.Made : line.Input;
                    if (from != final) File.Copy(from, final, overwrite: true);
                    continue;
                }
                if (code == 0 && File.Exists(line.Made))
                {
                    if (line.Made != final)
                    {
                        File.Move(line.Made, final, overwrite: true);
                        Directory.Delete(Path.GetDirectoryName(line.Made)!);
                    }
                    continue;
                }
                var why = code != 0 ? lines[^1].Replace("RESULT: ", "") : "it wrote no file";
                Log.Write($"recipe: line {line.Number} stopped the recipe: {why}");
                stdout.WriteLine($"RESULT: NOT KEPT (line {line.Number}, {line.Command} to {SafeText.OneLine(line.Out)}: {why}; nothing was kept)");
                return code == 1 ? 1 : 2;
            }
            PatchSources.Write(Path.Combine(folder, RecipeSources.FileName), sources);
            kept = true;
        }
        finally
        {
            if (!kept) Delete(folder, recipe.Lines, stderr);
        }
        Log.Write($"recipe: kept {folder}, {clock.Elapsed.TotalSeconds:F1} s");
        var made = recipe.Lines.Select(l => l.Makes).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count();
        stdout.WriteLine($"RESULT: KEPT ({Count(made, "new file")} in {Name(folder)}, made from {Count(sources.Inputs.Count, "input file")}; {checks}{clock.Elapsed.TotalSeconds:F1} s)");
        return 0;
    }

    /// <summary>Takes away the folder this run made: its own files, and then the folder when nothing else is in it.</summary>
    static void Delete(string folder, List<Recipe.Line> lines, TextWriter stderr)
    {
        try
        {
            foreach (var own in lines.Select(l => Path.GetDirectoryName(l.Made)).Where(d => d != null && d != folder && Directory.Exists(d))) Directory.Delete(own!, recursive: true);
            foreach (var name in lines.Select(l => l.Makes).OfType<string>().Append(RecipeSources.FileName)) File.Delete(Path.Combine(folder, name));
            Directory.Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"WARNING: {SafeText.OneLine(folder)} couldn't be deleted ({SafeText.OneLine(e.Message)}). It isn't a finished build: delete it yourself.");
            Log.Write($"recipe: can't delete {folder}: {e.Message}");
        }
    }

    static int Check(string[] a, Args o, string file, string folder, string version, TextWriter stdout, TextWriter stderr)
    {
        var path = Path.Combine(folder, RecipeSources.FileName);
        if (!File.Exists(path)) throw new EditRefusedException($"{folder} has no {RecipeSources.FileName}, so it isn't a folder that a recipe made.", "Give --check the folder that --out named when the recipe ran.");
        var made = RecipeSources.Read(path) ?? throw new EditRefusedException($"{path} can't be read: it isn't a list this version of sf-mod-check wrote.", "Run the recipe again into a new folder.");
        var from = Path.GetDirectoryName(file)!;
        var sources = made.Inputs.Select(i => (Source: i, Full: Path.GetFullPath(i.Path, from))).Prepend((Source: made.Recipe, Full: file)).ToList();
        if (!OpenLog(a, o.Log, version, sources.Select(s => (s.Full, "a file the recipe reads")).Append((path, "the folder's " + RecipeSources.FileName)), stdout, stderr)) return 2;
        stdout.WriteLine($"sf-mod-check {version} recipe: {Name(folder)}, made {SafeText.OneLine(made.Made)} by {SafeText.OneLine(made.Tool)}");
        var changed = new List<string>();
        foreach (var (source, full) in sources)
        {
            var now = File.Exists(full) ? PatchSources.Sha256Of(full) : null;
            var state = now == null ? "missing" : now == source.Sha256 ? "unchanged" : "changed";
            stdout.WriteLine($"{state}: {(full == file ? $"the recipe {Name(file)}" : SafeText.OneLine(source.Path))}");
            Log.Write($"recipe: {state}: {Log.Describe(full)}, SHA-256 {now ?? "(none)"}, was {source.Sha256}");
            if (state != "unchanged") changed.Add($"{Name(full)} {(now == null ? "is missing" : "has changed")}");
        }
        stdout.WriteLine(changed.Count == 0 ? $"RESULT: UP TO DATE (the recipe and its {Count(made.Inputs.Count, "input file")} are unchanged)" : $"RESULT: REBUILD ({string.Join(", ", changed)})");
        return changed.Count == 0 ? 0 : 1;
    }
}
