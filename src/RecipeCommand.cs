// `sf-mod-check recipe` (0.39.0): runs the edit and copy commands of a text file, one on each line, into a new folder, and
// says later whether what they were made from has changed.
//   sf-mod-check recipe <file> --out <new folder> [--quiet] [--verbose] [--log <file>]
//   sf-mod-check recipe <file> --check <folder> [--quiet] [--verbose] [--log <file>]
// A line goes to EditCommand.Run or CopyCommand.Run in this process and never to a shell. The command table (CommandTable.cs)
// says which options name files, so an option that edit or copy gets later works here without a change.
// Exit 0 = every file was kept, or nothing has changed; 1 = a proof failed, or something has changed; 2 = refused or couldn't run.
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BuildKit;

namespace SfModCheck;

/// <summary>A recipe, read and checked before any line runs.</summary>
public sealed class Recipe
{
    /// <summary>One line: its number, its text, and the command with its arguments, whose paths are full ones.</summary>
    public sealed record Line(int Number, string Text, string Command, string[] Args, string Out);

    /// <summary>A file a line reads: the path as the line has it, and the full one.</summary>
    public sealed record Input(string Path, string Full);

    public List<Line> Lines { get; } = [];
    public List<Input> Inputs { get; } = [];
    /// <summary>The line so far that makes a file of this name, or null. A later line can read the file by its name.</summary>
    Line? Maker(string name) => Lines.Find(l => l.Out.Equals(name, StringComparison.OrdinalIgnoreCase));

    static readonly Accepts[] Files = [Accepts.Plugin, Accepts.Archive, Accepts.File, Accepts.LoadOrder];
    static readonly Accepts[] Folders = [Accepts.Folder, Accepts.DataFolder, Accepts.Mo2Folder];

    static EditRefusedException Refused(int line, string why, string fix) => new($"line {line}: {why}", fix);

    /// <summary>Reads the recipe for a run into the folder (a full path). Throws EditRefusedException, which names the line.</summary>
    public static Recipe Read(string file, string folder)
    {
        var name = SafeText.OneLine(Path.GetFileName(file));
        string text;
        try
        {
            using var rd = new StreamReader(file, new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            text = rd.ReadToEnd();
        }
        catch (DecoderFallbackException) { throw new EditRefusedException($"{name} isn't UTF-8 text.", "Give a text file with one edit or copy command on each line, saved as UTF-8."); }
        var recipe = new Recipe();
        var from = Path.GetDirectoryName(file)!;
        var number = 0;
        foreach (var raw in text.Split('\n'))
        {
            number++;
            var line = raw.Trim();
            if (line.Length > 0 && !line.StartsWith('#')) recipe.Add(number, line, from, folder);
        }
        if (recipe.Lines.Count == 0) throw new EditRefusedException($"{name} has no command (only blank and # lines).", $"Write one edit or copy command on each line, for example: {RecipeCommand.LineExample}");
        return recipe;
    }

    void Add(int number, string text, string from, string folder)
    {
        var words = Words(text) ?? throw Refused(number, "a quote mark isn't closed.", "Put a quote mark at both ends of a text or path with spaces.");
        var spec = words[0] switch { "edit" => EditCommand.Spec, "copy" => CopyCommand.Spec, _ => null }
            ?? throw Refused(number, $"\"{SafeText.OneLine(words[0])}\" isn't edit or copy, the two commands a recipe takes.", $"Start the line with edit or copy, for example: {RecipeCommand.LineExample}");
        string? output = null;
        var readsEarlier = false;
        (string Path, Line Maker)? twin = null;   // a file from outside with the name of a new one
        string Value(Param p, string v)
        {
            if (p.Output)
            {
                if (output != null) throw Refused(number, $"{p.Name} is given twice.", "Give each line one new file.");
                if (!GameData.IsPlainPluginName(v)) throw Refused(number, $"{p.Name} {SafeText.OneLine(v)} isn't a plain plugin file name.", $"Give only a name, such as {p.Example}: the new file goes into the recipe's --out folder.");
                if (Maker(v) != null) throw Refused(number, $"an earlier line makes {SafeText.OneLine(v)} already.", "Give each line's new file its own name.");
                return Path.Combine(folder, output = v);
            }
            var isFile = p.Accepts.Any(Files.Contains);
            if (v.Trim().Length == 0 || !isFile && !p.Accepts.Any(Folders.Contains)) return v;
            if (isFile && Maker(v) is { } earlier)
            {
                readsEarlier = true;
                return Path.Combine(folder, earlier.Out);
            }
            string full;
            try { full = Path.GetFullPath(v, from); }
            catch (ArgumentException e) { throw Refused(number, $"{SafeText.OneLine(v)} isn't a usable path ({SafeText.OneLine(e.Message)}).", "Correct the path."); }
            if (!isFile) return full;
            if (!File.Exists(full)) throw Refused(number, $"there is no file {SafeText.OneLine(full)}, and no earlier line makes a {SafeText.OneLine(v)}.", "Check the path. It counts from the recipe's own folder, and a path with spaces needs quotes around it.");
            if (!Inputs.Exists(i => i.Full.Equals(full, StringComparison.Ordinal))) Inputs.Add(new(v, full));
            if (Maker(Path.GetFileName(full)) is { } maker) twin ??= (v, maker);
            return full;
        }

        var args = new List<string> { "--quiet" };   // the recipe's own version line is enough
        // one report and one log for the whole recipe, and no file outside its folder
        var taken = spec.Options.ToLookup(o => !(o.Name is "--json" or "--verbose" || o.Output && o.Name != spec.WritesTo));
        var reader = new OptionReader(spec with { Options = [.. taken[true]] });
        reader.Refuse(name => throw Refused(number, $"{name} isn't taken on a line.", "Leave it out. --verbose and --log go after the recipe file's name."), [.. taken[false].Select(o => o.Name)]);
        foreach (var o in taken[true])
        {
            if (o.IsSwitch) reader.Switch(o.Name, () => args.Add(o.Name));
            else if (o.Parts.Length > 0)
                reader.Group(o.Name, v => { args.Add(o.Name); args.AddRange(v.Select((x, i) => Value(o.Parts[i], x))); return null; }, tooFew: new($"{o.Name} needs {o.What}, for example: {o.Name} {o.Example}"));
            else reader.AsIs(o.Name, v => { args.Add(o.Name); args.Add(Value(o, v)); return null; });
        }
        reader.Argument(v => { args.Add(Value(spec.Arguments[0], v)); return null; });
        if (reader.Read([.. words.Skip(1)], out var help) is { } problem) throw Refused(number, problem.Message.TrimEnd('.') + ".", $"See sf-mod-check {spec.Name} --help.");
        if (help) throw Refused(number, "--help isn't taken on a line.", $"Run sf-mod-check {spec.Name} --help by itself.");
        if (output == null) throw Refused(number, $"{spec.WritesTo} is missing.", $"Give the new file's name, for example: {RecipeCommand.LineExample}");
        if (readsEarlier)
        {
            if (twin is var (path, by)) throw Refused(number, $"{SafeText.OneLine(path)} has the name of the file that line {by.Number} makes, and this line reads new files too, so the name would mean two plugins.", $"Give line {by.Number}'s {spec.WritesTo} another name.");
            args.InsertRange(1, [CommonOptions.MastersDir.Name, folder]);   // the new files come before older ones of the same name
        }
        Lines.Add(new(number, text, spec.Name, [.. args], output));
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
        "  Runs the edit and copy commands in a text file, so that you can make the same plugins again, and says later whether what\n" +
        "  they were made from has changed. A recipe looks like this:\n" +
        "    # the sword from MyMod, in a light plugin\n" +
        "    copy MyMod.esm --record MyMod_Sword --out Sword.esm\n" +
        "    edit Sword.esm --out Sword-light.esm --set-light\n" +
        "  Each line is one edit or copy command as you would type it, without the program's name. Lines that start with # and blank\n" +
        "  lines are left out. Nothing else is accepted, and nothing goes to a shell, so a variable such as %APPDATA% isn't filled in.\n" +
        "  A line's --out is a file name without a folder: every new file goes into the recipe's --out folder. A later line can read\n" +
        "  that file by the same name. Every other path counts from the folder the recipe is in. --json, --verbose and --log aren't\n" +
        "  taken on a line.\n" +
        "  When a line reads an earlier line's file, masters are looked for in the new folder first, then in the line's own\n" +
        "  --masters-dir folders, then, for copy, in the folders of the plugins it reads, then in the Data folder.\n" +
        "  --out          the folder to make. It must not exist yet, so nothing is ever written over. When a line is refused, fails or\n" +
        "                 leaves a record out, the recipe stops there, the folder is deleted, and the RESULT line names the line.\n" +
        "                 Beside the new files, recipe-sources.json has a SHA-256 of the recipe and of each file its lines name.\n" +
        "  --check        a folder that this recipe made: say whether the recipe or a file its lines name has changed since. It writes\n" +
        "                 nothing. It compares whole files, not records, and it doesn't look at masters that no line names or at the\n" +
        "                 new files themselves.\n" +
        "  --quiet        leave out the tool's name and version line\n" +
        "  --verbose      also print the log (each line's steps and proofs in detail) to stderr\n" +
        "  --log <file>   write that log to a file, for a bug report\n" +
        "Exit 0 = every new file was kept, or nothing has changed, 1 = a proof failed, or something has changed, 2 = refused or could not run.";

    public static readonly CommandSpec Spec = new("recipe", "Run a text file of edit and copy commands into a new folder.")
    {
        Help = "Each line of the recipe is one edit or copy command, and # starts a comment. Every new file goes into one new folder, so nothing is written over, and it is all or nothing: " +
               "one line that is refused or fails stops the recipe, and the folder is deleted. With --check it says whether the recipe or a file its lines name has changed since.",
        Arguments = [new("recipe", "The text file with the commands. Paths in it count from the folder it is in.", Accepts.File) { Required = true }],
        Options =
        [
            new("--out", "The folder to make for the new files. It must not exist yet.", Accepts.Folder)
                { What = "a new folder", Example = "MyPatch-build", ValueName = "new folder", Output = true, Excludes = ["--check"] },
            new("--check", "A folder that this recipe made. Says whether the recipe or a file its lines name has changed since, and writes nothing.", Accepts.Folder)
                { What = "a folder that the recipe made", Example = "MyPatch-build", Excludes = ["--out"] },
            CommonOptions.Quiet,
            CommonOptions.Verbose,
            CommonOptions.Log with { Example = "recipe-log.txt" },
        ],
        OneOf = [["--out", "--check"]],
        Writes = WriteKind.Folder,
        WritesTo = "--out",
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Files, "--out"), new(OutputKind.Json, "--out") { File = RecipeSources.FileName }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "Every new file was kept, or with --check nothing has changed."),
            new(1, ExitResult.Attention, "A proof failed, so nothing was kept, or with --check something has changed."),
            new(2, ExitResult.Failed, "It refused or could not run, so nothing was kept."),
        ],
    };

    sealed class Args
    {
        public string? Recipe, Out, Check, Log;
        public bool Quiet, Verbose;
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
        reader.Value("--log", v => { o.Log = v; });
        reader.Switch("--quiet", () => o.Quiet = true);
        reader.Switch("--verbose", () => o.Verbose = true);
        reader.Argument(v => Once(ref o.Recipe, v, "the recipe file"));
        if (reader.Read(a, out var help) is { } problem) return (null, problem, false);
        if (help) return (null, null, true);
        if (string.IsNullOrWhiteSpace(o.Recipe)) return (null, new($"give the recipe file, for example: {Example}"), false);
        if (o.Out == null == (o.Check == null)) return (null, new($"give --out with a new folder to run the recipe, or --check with a folder it made, for example: {Example}"), false);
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
        if (!File.Exists(file)) throw new EditRefusedException($"there is no recipe file {file}.", "Check the path (a path with spaces needs quotes around it).");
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

    static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    /// <summary>A path's last part, for a message.</summary>
    static string Name(string path) => SafeText.OneLine(Path.GetFileName(path));

    static int Make(string[] a, Args o, string file, string folder, string version, TextWriter stdout, TextWriter stderr)
    {
        if (Directory.Exists(folder) || File.Exists(folder)) throw new EditRefusedException($"--out {folder} exists already, and a recipe only writes into a new folder.", "Give a new folder name, or move the old folder away first.");
        if (!Directory.Exists(Path.GetDirectoryName(folder))) throw new EditRefusedException($"the folder for --out {folder} doesn't exist.", "Make that folder first, or check the path.");
        var recipe = Recipe.Read(file, folder);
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
        var kept = false;
        try
        {
            foreach (var line in recipe.Lines)
            {
                stdout.WriteLine($"line {line.Number}: {SafeText.OneLine(line.Text)}");
                Log.Write($"recipe: line {line.Number}: {line.Text}");
                using var report = new StringWriter();
                var code = line.Command == "edit" ? EditCommand.Run(line.Args, version, "", report, stderr) : CopyCommand.Run(line.Args, version, "", report, stderr);
                var lines = report.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();
                foreach (var l in lines) stdout.WriteLine($"  {l}");   // the only RESULT line at the start of a line is the recipe's
                if (code == 0 && File.Exists(Path.Combine(folder, line.Out))) continue;
                var why = code == 0 ? "it wrote no file" : lines[^1].Replace("RESULT: ", "");
                Log.Write($"recipe: line {line.Number} stopped the recipe: {why}");
                stdout.WriteLine($"RESULT: NOT KEPT (line {line.Number}, {line.Command} to {SafeText.OneLine(line.Out)}: {why}; nothing was kept)");
                return code == 1 ? 1 : 2;
            }
            PatchSources.Write(Path.Combine(folder, RecipeSources.FileName), sources);
            kept = true;
        }
        finally
        {
            if (!kept) Delete(folder, recipe.Lines.Select(l => l.Out).Append(RecipeSources.FileName), stderr);
        }
        Log.Write($"recipe: kept {folder}, {clock.Elapsed.TotalSeconds:F1} s");
        stdout.WriteLine($"RESULT: KEPT ({Count(recipe.Lines.Count, "new file")} in {Name(folder)}, made from {Count(sources.Inputs.Count, "input file")}; {clock.Elapsed.TotalSeconds:F1} s)");
        return 0;
    }

    /// <summary>Takes away the folder this run made: its own files, and then the folder when nothing else is in it.</summary>
    static void Delete(string folder, IEnumerable<string> names, TextWriter stderr)
    {
        try
        {
            foreach (var name in names) File.Delete(Path.Combine(folder, name));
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
