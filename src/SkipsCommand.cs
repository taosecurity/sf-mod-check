// `sf-mod-check skips` (0.43.0): what the quest stages that a mod sets or skips do.
//   sf-mod-check skips <mod> [--like <quest>] [--answers <file>] [--strict] [--objectives] [--partway]
//                      [--data <folder>] [--masters-dir <folder>] [--json] [--quiet] [--verbose] [--log <file>]
// QuestCalls.cs reads what the mod's scripts do to the game's quests, StageReach.cs works out which stages run and makes the
// lists, and this file reads the input and the answers and prints the report. Exit 0 = listed, 1 = with --strict an effect
// has no answer, 2 = could not run.
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One line of the answers file. List: the short list it answers, null for the long ones.</summary>
public sealed record SkipAnswer(SkipList? List, string Quest, IReadOnlyList<(int From, int To)> Stages, string Reason, string Source, string Text)
{
    const string Form = "An answer is a quest, its stages and a reason, for example: MQ102 10-820 the player never boards the ship. " +
                        "For a line of a short list, put the list's name first: left-undone RI01 500 the door stays open on purpose";

    /// <summary>The name a list has in the report and the answers file.</summary>
    public static string NameOf(SkipList l) => l switch
    {
        SkipList.LeftUndone => "left-undone", SkipList.NeverOpened => "never-opened", SkipList.TakesPlayer => "takes-player",
        SkipList.TalksToPlayer => "talks-to-player", SkipList.StillWaitedFor => "still-waited-for", SkipList.PaysReward => "pays-reward", SkipList.AlsoDone => "also-done",
        SkipList.LikeDoes => "like-does", SkipList.Twice => "done-twice", _ => "skipped",
    };

    /// <summary>The lists whose lines need an answer of their own.</summary>
    public static bool IsShort(SkipList l) => l < SkipList.AlsoDone;

    /// <summary>Whether it answers a line for one of its stages.</summary>
    public bool Covers(SkipLine line, int stage, string? editorId) =>
        (List == null ? !IsShort(line.List) : List == line.List) && Stages.Any(r => stage >= r.From && stage <= r.To) &&
        (Quest.Equals(editorId, StringComparison.OrdinalIgnoreCase) || Quest.Equals(line.Quest.ToString(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads the file, as the release command reads its accept file: one entry a line, "#" starts a comment, blank
    /// lines are skipped. Null with the error when it can't be read or an entry isn't one.</summary>
    public static List<SkipAnswer>? ReadFile(string path, out string? error)
    {
        error = null;
        var full = Path.GetFullPath(path);
        string[] lines;
        try { lines = File.ReadAllLines(full); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = File.Exists(full) || Directory.Exists(full) ? $"can't read --answers {SafeText.OneLine(full)}: {SafeText.OneLine(e.Message)} Give a text file with one answer per line."
                : $"can't use --answers {SafeText.OneLine(full)}: no such file. A path with spaces needs quotes around it.";
            return null;
        }
        var answers = new List<SkipAnswer>();
        for (var i = 0; i < lines.Length; i++)
        {
            var text = lines[i].Split('#')[0].Trim();
            if (text.Length == 0) continue;
            var source = $"{SafeText.OneLine(Path.GetFileName(full))} line {i + 1}";
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            SkipList? list = Enum.GetValues<SkipList>().Where(l => NameOf(l).Equals(words[0], StringComparison.OrdinalIgnoreCase)).Cast<SkipList?>().FirstOrDefault();
            var rest = words.Skip(list == null ? 0 : 1).ToList();
            string? why = rest.Count < 2 ? "names no stages" : null;
            var stages = why == null ? StageEffects.ParseStages(rest[1], out why) : null;
            if (why == null && rest.Count < 3) why = "has no reason";
            if (why != null) { error = $"{source}: the answer \"{SafeText.OneLine(text)}\" can't be used: {why}. {Form}."; return null; }
            answers.Add(new(list, rest[0], stages!, string.Join(' ', rest.Skip(2)), source, string.Join(' ', words.Take(list == null ? 2 : 3))));
        }
        return answers;
    }
}

public static class SkipsCommand
{
    public const string Usage =
        "usage: sf-mod-check skips <mod>... [--like <quest>] [--answers <file>] [--strict] [--objectives] [--partway]\n" +
        "                          [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "                          [--plugins-from <file>]\n" +
        "  For a mod that sets or skips the quest stages of the game: what the stages do that the mod sets, and what the player\n" +
        "  misses of those it skips. It reads the mod's compiled scripts and the game's quests. It changes nothing.\n" +
        "  The mod      a plugin, a folder that holds the mod, or a release zip (.zip, .7z or .rar). Several mods are read one after the other,\n" +
        "               each by itself, with a heading for each and one more RESULT line for all\n" +
        "  --like       compare with a quest that does such a skip itself (an EditorID or a FormKey), such as MQ401\n" +
        "  --answers    a file with your answer to each lasting effect (below). With several mods, an answer counts for every mod\n" +
        "               that it fits, and the end of the run names those that fit none\n" +
        "  --strict     end with exit code 1 when a lasting effect has no answer\n" +
        "  --plugins-from  also read the mods that this text file names, one path on each line. Blank lines and # lines are left out.\n" +
        "               A relative path counts from the folder you are in\n" +
        "  --json       print the result as JSON: one object, or for several mods a list of the objects of their own runs\n" +
        "  --objectives also list, in left-undone, the objectives of a quest that is over that only a stage that never runs would end\n" +
        "  --partway    for a mod that can start in the middle of a quest: left-undone also looks at what stages that never run do\n" +
        "The lists. Each line names the quest, its stages and the call, and why it is there:\n" +
        "  left-undone       a door locked, a thing blocked, hidden or shown, a faction joined or left, an item, keyword or perk given,\n" +
        "                    that only a stage that never runs puts right, and a lock that no stage opens; only for quests that are over\n" +
        "  never-opened      what only a stage that never runs unlocks, unblocks or opens, and the factions and perks it gives the player\n" +
        "  takes-player      a stage that runs and moves the player or fades the screen, itself or in a scene that it starts\n" +
        "  talks-to-player   a stage that runs and starts a scene where the player chooses lines, or a scene that isn't there\n" +
        "  still-waited-for  a stage that never runs, and that other quests' dialogue, scenes or packages ask for: a scene that the\n" +
        "                    player can't leave can still start, or ten records or more can never be used and at most a fifth as many ask\n" +
        "                    that the stage not be done\n" +
        "  also-done         everything lasting that the stages do that run\n" +
        "  like-does         what the quest of --like does and the mod doesn't\n" +
        "  done-twice        what adds up when done twice, by the mod and a stage or by two stages\n" +
        "  skipped           for a quest that is over: what its stages that never run would do, unless it is done or undone elsewhere\n" +
        "  pays-reward       what the stages pay that run: a fact for the mod's page, which needs no answer\n" +
        "Scenes, moves, music, tutorials and objectives are counted, not listed.\n" +
        "The answers file has one answer a line: a quest, its stages and your reason. # starts a comment.\n" +
        "  MQ102 10-820 the player never boards the ship\n" +
        "A line of the first five lists needs its own answer, with the list's name first:\n" +
        "  left-undone RI01 500 the door stays locked on purpose\n" +
        "What can't be told is listed as \"not read\", and the RESULT line says how many there are. --strict doesn't fail on those,\n" +
        "so read them yourself.\n" +
        "Not covered: what a quest's other scripts do when a stage is set (OnStageSet), and those scripts are named as \"not read\";\n" +
        "what a scene or a line of dialogue does, unless a stage that runs starts the scene. A call is followed one function into\n" +
        "another script, no further. A stage that a scene or a line of dialogue of the game sets isn't counted as run; one that the\n" +
        "mod's own sets is. A function of a script that the mod doesn't ship is named when it can set a stage; the others, except\n" +
        "those that only read, are counted as \"set no stage themselves\": a timer or a story event that one starts, or a script\n" +
        "that can't be read, may still set one.\n" +
        "Exit 0 = listed, 1 = with --strict: an effect has no answer, 2 = could not run. Of several mods: the worst of theirs.";

    public static readonly CommandSpec Spec = new("skips", "List what the quest stages a mod sets or skips do.")
    {
        Arguments = [new("mod", "The mod to read: a plugin, a folder or a release zip. Repeat it for more.", Accepts.Plugin, Accepts.Archive, Accepts.Folder) { Repeatable = true }],
        Options =
        [
            new("--like", "A quest that does such a skip itself, to compare the mod with.", Accepts.Record) { What = "a quest (EditorID or FormKey)", Example = "MQ401", RecordTypes = ["QUST"] },
            new("--answers", "A file with your answer to each lasting effect. With several mods, an answer counts for every mod that it fits.", Accepts.File) { What = "a file of answers", Example = "stage-answers.txt" },
            new("--strict", "End with exit code 1 when a lasting effect has no answer.", Accepts.Switch),
            new("--objectives", "Also list, in left-undone, the objectives of a quest that is over that only a stage that never runs would end.", Accepts.Switch),
            new("--partway", "For a mod that can start in the middle of a quest: left-undone also looks at what stages that never run do.", Accepts.Switch),
            CommonOptions.PluginsFrom,
            CommonOptions.Data,
            CommonOptions.MastersDirOfPlugin,
            new("--json", "Print one JSON object, or for several mods a list of the objects of their own runs.", Accepts.Switch),
            CommonOptions.QuietHeading,
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        OneOf = [["mod", CommonOptions.PluginsFrom.Name]],
        Returns = [new(OutputKind.Text, "stdout"), new(OutputKind.Json, "stdout") { With = ["--json"] }],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The effects were listed."),
            new(1, ExitResult.Attention, "With --strict: a lasting effect has no answer."),
            new(2, ExitResult.Failed, "It could not run, or one of several mods could not be read."),
        ],
    };

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static int Run(string[] a, string version, string byline)
    {
        try { return RunOne(a, version, byline, null); }
        finally { Log.Close(); }
    }

    /// <summary>What the runs of a list have in common: the answers, and with --json the objects to print, which wait for the end because only then is it
    /// known which answers no mod used. Output: a JsonObject, or the text of a run that stopped.</summary>
    sealed class OfList(List<SkipAnswer> answers)
    {
        public readonly SharedEntries<SkipAnswer> Answers = new(answers);
        public readonly List<object> Output = [];

        public IEnumerable<string> Json()
        {
            foreach (var x in Output)
            {
                if (x is JsonObject o && o.ContainsKey(WithoutMatch)) o[WithoutMatch] = Unmatched(Answers.Unused);
                yield return x is JsonObject json ? json.ToJsonString(Indented) : (string)x;
            }
        }

        public string AtEnd(string file, int mods)
        {
            if (Answers.MayBeNeeded(mods, (Path.GetFileName(file), "answer", "mod", "read")) is { } note) Console.WriteLine($"NOTE {note}");
            else foreach (var u in Answers.Unused) Console.WriteLine(Unmatched(u));
            return "";
        }
    }

    /// <summary>One run, or with only the run of one mod of a list (0.44.0), whose log and first line the list has written.</summary>
    static int RunOne(string[] a, string version, string byline, string? only, OfList? list = null)
    {
        bool json = a.Contains("--json");
        string CannotRun(string why) => json
            ? new JsonObject { ["tool"] = "sf-mod-check skips", ["version"] = version, ["result"] = "cannot run", ["error"] = why }.ToJsonString(Indented)
            : $"RESULT: CANNOT LIST ({why})";
        void Print(string text)
        {
            if (json && list != null) list.Output.Add(text);
            else Console.WriteLine(text);
        }
        try
        {
            var code = RunLogged(a, version, byline, only, list, out var cantWhy);
            if (cantWhy != null) Print(CannotRun(cantWhy));
            return code;
        }
        catch (Exception e)
        {
            Print(Fatal.ResultLine(e, () => CannotRun($"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}")));
            Fatal.AfterResult(() =>
            {
                Console.Error.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log sf-mod-check-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
    }

    /// <summary>cantWhy: why nothing was listed (the caller prints the RESULT line), or null.</summary>
    static int RunLogged(string[] a, string version, string byline, string? only, OfList? list, out string? cantWhy)
    {
        cantWhy = "bad arguments; see the message above";
        string? mod = null, like = null, answersFile = null, logFile = null, from = null;
        var mods = new List<string>();
        bool strict = false, objectives = false, partway = false, json = false, quiet = false, verbose = false;
        using var input = new LoadOrderInput(allowPlugin: true, ArchiveInput.Use.Everything, "skips", positionalPlugin: true) { WholeArchive = true };
        var reader = new OptionReader(Spec);
        input.Register(reader, "--data", "--masters-dir");
        reader.Refuse(o => new($"skips reads one mod and the game's own plugins, so it doesn't take {o}: give the mod (a plugin, a folder or a release zip) as the first argument, and the game's folder with --data.",
            $"skips doesn't take {o}"), "--plugin", "--plugins", "--mo2", "--profile", "--extra-data");
        reader.Value("--like", v => { like = v.Trim(); });
        reader.Value("--answers", v => { answersFile = v; });
        reader.Value("--log", v => { logFile = v; });
        reader.Switch("--strict", () => strict = true);
        reader.Switch("--objectives", () => objectives = true);
        reader.Switch("--partway", () => partway = true);
        reader.Switch("--json", () => json = true);
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Argument(v =>
        {
            mods.Add(v);
            return null;
        });
        PluginList.Option(reader, () => from, v => from = v);
        if (reader.Read(a, out var help) is { } problem) { problem.Print(Usage); cantWhy = problem.Why ?? cantWhy; return 2; }
        if (help) { Console.WriteLine(Usage); cantWhy = null; return 0; }
        if (from != null && only == null)
        {
            if (PluginList.Read(from, out var error) is not { } more) { Console.Error.WriteLine(error); cantWhy = PluginList.CantUse; return 2; }
            mods.AddRange(more);
        }
        if (only == null && mods.Count > 1 && mods.Any(string.IsNullOrWhiteSpace))
        {
            Console.Error.WriteLine("a mod's name is empty: give the path of each mod, for example: sf-mod-check skips MyMod.zip Other.esm");
            return 2;
        }
        mod = only ?? mods.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(mod))
        {
            Console.Error.WriteLine("skips needs the mod to read: a plugin, a folder or a release zip, for example: sf-mod-check skips MyMod.zip");
            Console.Error.WriteLine(Usage);
            cantWhy = "no mod given";
            return 2;
        }
        if (!quiet && !json && only == null) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        if (logFile != null && only == null && Log.ToFile(logFile, [.. answersFile == null ? [] : new[] { (answersFile, "the answers file") }, .. Log.KeepList(from)]) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
        Log.Write($"sf-mod-check {version} skips on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");

        List<SkipAnswer> answers = [.. list?.Answers.All ?? []];
        if (answersFile != null && list == null)
        {
            if (SkipAnswer.ReadFile(answersFile, out var error) is not { } read)
            {
                Console.Error.WriteLine(error);
                Log.Write($"stopped: the answers file: {error}");
                cantWhy = "the answers file can't be used; see the message above";
                return 2;
            }
            answers = read;
        }
        if (only == null && (from != null || mods.Count > 1))
        {
            cantWhy = null;
            var all = new OfList(answers);
            return PluginList.Run(mods, new("mod", "LISTED", "listed", "FAIL", "with an effect that has no answer", "CANNOT LIST"), m => RunOne(a, version, byline, m, all),
                () => all.AtEnd(answersFile ?? "", mods.Count), json ? all.Json : null);
        }

        var name = SafeText.OneLine(Path.GetFileName(Path.TrimEndingDirectorySeparator(mod)));
        // a folder: every plugin it holds is the mod's
        List<string> plugins = [];
        if (Directory.Exists(mod))
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod));
            ArchiveInput.Unpacked? u;
            string folderWhy;
            try { u = ArchiveInput.PluginFolder(full, full, SafeText.OneLine(Path.GetFileName(full)), out folderWhy); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { (u, folderWhy) = (null, SafeText.OneLine(e.Message).TrimEnd('.', ' ')); }
            if (u == null || u.Plugins.Any(Checker.IsOfficial))
            {
                folderWhy = u == null ? folderWhy : "it holds the game's own plugins; give the mod's plugin instead";
                Console.Error.WriteLine($"can't read the folder {SafeText.OneLine(full)}: {folderWhy}.");
                cantWhy = "the mod folder can't be read";
                return 2;
            }
            plugins = u.Plugins;
            mod = Path.Combine(u.Folder, plugins[0]);
        }
        int at = 0;
        if (input.TryOption(["--plugin", mod], ref at, Usage) != true) return 2;
        if (!input.Resolve(out var why)) { cantWhy = why; return 2; }
        if (plugins.Count == 0) plugins = input.ArchivePlugins.Count > 0 ? [.. input.ArchivePlugins] : [Path.GetFileName(input.Plugin!)];
        if (plugins.FirstOrDefault(Checker.IsOfficial) is { } official)
        {
            Console.Error.WriteLine($"{SafeText.OneLine(official)} is one of the game's own plugins. skips reads a mod; find <quest> --stage-effects all shows what a quest's stages do.");
            cantWhy = "one of the game's own plugins";
            return 2;
        }

        var sw = Stopwatch.StartNew();
        LoadOrderSetup lo;
        try
        {
            // the game's own plugins load too: a DLC may change a quest that the mod's masters add
            SharedReads.Now?.Use(input.PluginDir, input.DataDir);
            var order = input.Order();
            lo = input.Build(order with { Listed = order.Listed.Concat(plugins).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), Exact = false });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            cantWhy = $"the plugin or a master can't be read: {e.GetType().Name}";
            Console.Error.WriteLine($"can't read the plugin or a master: {e.Message} Check that this account can read that file or folder, close any program that has a plugin open (such as the Creation Kit), and try again.");
            Log.Write($"stopped: reading the plugins: {e}");
            return 2;
        }
        try
        {
            Log.Write($"loaded {lo.Plugins.Count} plugins, {lo.ProblemCounts}");
            lo.LogProblems();
            var mine = lo.Plugins.Where(p => plugins.Contains(p.FileName, StringComparer.OrdinalIgnoreCase)).ToList();
            if (mine.Count == 0) { cantWhy = FindCommand.Unloaded(lo, input.Plugin!) ?? "the plugin wasn't loaded"; return 2; }
            foreach (var p in lo.NotLoaded.Where(x => plugins.Contains(x.Plugin, StringComparer.OrdinalIgnoreCase))) Console.Error.WriteLine($"note: {SafeText.OneLine(p.Plugin)} left out: {SafeText.OneLine(p.Why)}");

            FormKey? likeKey = null;
            if (like != null && (likeKey = FindQuest(like, lo)) == null)
            {
                Console.Error.WriteLine($"--like {SafeText.OneLine(like)}: no quest with that EditorID or FormKey in the game's plugins or the mod. Give a quest's EditorID, such as MQ401, or its FormKey.");
                cantWhy = $"the --like quest {SafeText.OneLine(like)} isn't found";
                return 2;
            }
            var result = Read(lo, mine, input, likeKey, partway, objectives);
            var editorIds = result.Quests.Append(result.Like).OfType<SkippedQuest>().DistinctBy(q => q.Key).ToDictionary(q => q.Key, q => q.EditorId);
            foreach (var l in result.Lines.Where(l => l.Wants))
            {
                // every stage of a line needs an answer, or the line stays open
                bool Covers(SkipAnswer x, int stage) => x.Covers(l, stage, editorIds.GetValueOrDefault(l.Quest));
                l.Answers = answers.Where(x => l.Stages.Any(n => Covers(x, n))).ToList();
                l.Unanswered = l.Stages.Where(n => !l.Answers.Any(x => Covers(x, n))).ToList();
            }
            var used = result.Lines.SelectMany(l => l.Answers).ToHashSet();
            list?.Answers.Read(used);
            var unused = list != null ? [] : answers.Where(x => !used.Contains(x)).ToList();   // the list says it, of all its mods
            var open = result.Lines.Count(l => l.Wants && !l.Answered);
            var code = strict && open > 0 ? 1 : 0;
            var summary = $"{Count(result.Lines.Count(l => l.Wants), "lasting effect")}, {result.Lines.Count(l => l.Answered)} with an answer, {open} without; " +
                          $"{Count(result.Quests.Count, "quest")}, {Count(result.AllNotRead.Count(), "thing")} not read";
            cantWhy = null;
            if (json && list != null) list.Output.Add(Json(version, name, result, unused, open, strict));
            else if (json) Console.WriteLine(Json(version, name, result, unused, open, strict).ToJsonString(Indented));
            else
            {
                foreach (var l in Lines(name, result, unused, partway)) Console.WriteLine(l);
                // answers say nothing about what couldn't be read
                var unread = result.AllNotRead.Count();
                Console.WriteLine($"RESULT: {(open == 0 ? "ALL ANSWERED" + (unread == 0 ? "" : $", BUT {unread} {(unread == 1 ? "THING" : "THINGS")} NOT READ") : strict ? "FAIL" : "LISTED")} ({summary})");
            }
            Log.Write($"result: {summary}, exit code {code}, {sw.Elapsed.TotalSeconds:F1} s");
            return code;
        }
        finally { foreach (var p in lo.Plugins) SharedReads.Close(p.Mod); }
    }

    static string Count(int n, string what) => RecipeCommand.Count(n, what);

    static FormKey? FindQuest(string text, LoadOrderSetup lo)
    {
        if (FormKey.TryFactory(text, out var key)) return lo.Plugins.Any(p => p.Mod.Quests.RecordCache.ContainsKey(key)) ? key : null;
        return lo.Plugins.SelectMany(p => p.Mod.Quests).FirstOrDefault(q => text.Equals(q.EditorID, StringComparison.OrdinalIgnoreCase))?.FormKey;
    }

    /// <summary>Reads the mod's scripts and works out the lists.</summary>
    static SkipsResult Read(LoadOrderSetup lo, List<PluginInfo> mine, LoadOrderInput input, FormKey? like, bool partway, bool objectives)
    {
        var index = AssetIndex.Build(lo.Plugins.Select(x => x.FileName), input.AssetDirs, AssetIndex.DefaultInis(input.DataDir, []), "en");
        var scripts = new QuestStages.ScriptSource(index, mine.SelectMany(p => index.OwnArchives(p.FileName))
            .Concat(QuestStages.ArchivesFor(index, mine[^1].FileName, lo.Plugins.Select(p => p.FileName), input.DataDir)).Distinct(StringComparer.OrdinalIgnoreCase).ToList());

        // the scripts the mod ships, loose or in its archives; in the Data folder itself only its archives are known to be its own
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static string? Script(string rel) => rel.StartsWith("scripts\\", StringComparison.OrdinalIgnoreCase) && rel.EndsWith(".pex", StringComparison.OrdinalIgnoreCase) ? rel[8..^4].Replace('\\', ':') : null;
        foreach (var archive in mine.SelectMany(p => index.OwnArchives(p.FileName)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (Ba2Names.Type(archive) == "GNRL") names.UnionWith(Ba2Names.Read(archive).Select(Script).OfType<string>());
        var folder = Path.GetDirectoryName(Path.GetFullPath(input.Plugin!))!;
        if (!Path.GetFullPath(input.DataDir).Equals(folder, StringComparison.OrdinalIgnoreCase) && Directory.Exists(folder))
            foreach (var at in Directory.EnumerateDirectories(folder).Where(d => Path.GetFileName(d).Equals("scripts", StringComparison.OrdinalIgnoreCase)))
                names.UnionWith(Directory.EnumerateFiles(at, "*.pex", SearchOption.AllDirectories).Select(f => Script(Path.GetRelativePath(folder, f).Replace('/', '\\'))).OfType<string>());

        var own = mine.Select(p => p.Mod.ModKey).ToHashSet();
        var on = new List<ScriptOn>();
        var said = new List<(FormKey Quest, int Stage, string By)>();   // stages that the mod's dialogue and scenes set
        foreach (var p in mine)
        {
            var quests = p.Mod.EnumerateMajorRecords<IDialogTopicGetter>().Where(t => !t.Quest.IsNull).SelectMany(t => t.Responses.Select(r => (r.FormKey, t.Quest)))
                .GroupBy(x => x.FormKey).ToDictionary(g => g.Key, g => g.First().Quest.FormKey);
            foreach (var r in p.Mod.EnumerateMajorRecords())
            {
                FormKey? quest = r switch
                {
                    IQuestGetter => r.FormKey, ISceneGetter s when !s.Quest.IsNull => s.Quest.FormKey, IPackageGetter k when !k.OwnerQuest.IsNull => k.OwnerQuest.FormKey,
                    IDialogResponsesGetter => quests.TryGetValue(r.FormKey, out var q) ? q : null, _ => null,
                };
                var what = string.IsNullOrEmpty(r.EditorID) ? r.FormKey.ToString() : SafeText.OneLine(r.EditorID)!;
                var isOwn = own.Contains(r.FormKey.ModKey);
                foreach (var (entry, place) in ScriptStructLinks.Entries(r))
                {
                    if (string.IsNullOrWhiteSpace(entry.Name) || !isOwn && !names.Contains(entry.Name.Trim())) continue;   // a script the game's record has anyway
                    on.Add(new(entry.Name.Trim(), entry, r.FormKey, place.StartsWith("alias ", StringComparison.Ordinal) && int.TryParse(place[6..], out var alias) ? alias : -1, quest, place == "" ? what : $"{what} ({place})"));
                }
                if (!isOwn || quest is not { } of || own.Contains(of.ModKey)) continue;
                void Says(int stage, string by) { if (stage >= 0) said.Add((of, stage, by)); }
                if (r is IDialogResponsesGetter { SetParentQuestStage: { } d }) { Says(d.OnBegin, $"line of dialogue {what}"); Says(d.OnEnd, $"line of dialogue {what}"); }
                if (r is ISceneGetter scene)
                    foreach (var s in scene.Phases.Select(x => x.PhaseSetParentQuestStage).Append(scene.SetParentQuestStage).OfType<ISceneSetParentQuestStageGetter>()) { Says(s.OnBegin, $"scene {what}"); Says(s.OnEnd, $"scene {what}"); }
            }
        }

        var idCache = lo.Plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
        var copies = new Dictionary<FormKey, IReadOnlyList<(PluginInfo, IMajorRecordGetter)>>();
        IReadOnlyList<(PluginInfo Plugin, IMajorRecordGetter Rec)> Copies(FormKey k) => copies.TryGetValue(k, out var c) ? c
            : copies[k] = lo.Plugins.Select(p => (p, (IMajorRecordGetter?)p.Mod.Quests.RecordCache.TryGetValue(k))).Where(x => x.Item2 != null).Select(x => (x.p, x.Item2!)).ToList();
        // one walk over the game's cells for what the placed NPCs are made from and for their names
        Dictionary<FormKey, (string? EditorId, FormKey? Base)>? actors = null;
        Dictionary<FormKey, (string? EditorId, FormKey? Base)> Actors()
        {
            if (actors != null) return actors;
            actors = new();
            foreach (var n in lo.Plugins.SelectMany(p => p.Mod.EnumerateMajorRecords<IPlacedNpcGetter>()))
                actors[n.FormKey] = (n.EditorID, n.Base.IsNull ? actors.GetValueOrDefault(n.FormKey).Base : n.Base.FormKey);
            Log.Write($"skips: {actors.Count} placed NPCs read");
            return actors;
        }
        string Link(IFormLinkGetter l) =>
            l.Type != typeof(IPlacedNpcGetter) ? FindCommand.LinkText(l, idCache)
            : Actors().GetValueOrDefault(l.FormKey).EditorId is { Length: > 0 } id ? $"{SafeText.OneLine(id)} [{l.FormKey}]" : $"[{l.FormKey}]";
        string Name(FormKey k) => Copies(k).Count > 0 ? Link(new FormLink<IQuestGetter>(k)) : $"[{k}]";
        double? Global(FormKey k) => lo.Plugins.Select(p => p.Mod.Globals.RecordCache.TryGetValue(k)).LastOrDefault(g => g != null) is { } g ? g.Data ?? 0 : null;
        var calls = QuestCalls.Read(names, scripts.Get, on, k => own.Contains(k.ModKey), Name);
        foreach (var (quest, stage, by) in said) calls.Act("SetStage", quest, stage, [], by);
        var scenes = new Lazy<Dictionary<FormKey, ISceneGetter>>(() =>
        {
            var all = new Dictionary<FormKey, ISceneGetter>();
            foreach (var s in lo.Plugins.SelectMany(p => p.Mod.EnumerateMajorRecords<ISceneGetter>())) DialogueIndex.KeepFull(all, s);
            return all;
        });
        ISceneGetter? Scene(FormKey k) => scenes.Value.GetValueOrDefault(k);
        FormKey? ActorOf(FormKey k) => Actors().GetValueOrDefault(k).Base;
        // the last copy of each line of dialogue, scene and package; a partial one keeps what it leaves out
        IEnumerable<Asker> Askers()
        {
            var last = scenes.Value.Values.ToDictionary(s => s.FormKey, s => new Asker(s.FormKey, s.Quest.FormKey, s.Conditions, s.FormKey));
            void Take(IMajorRecordGetter r, Asker a) => last[r.FormKey] = !Rules.IsPartial(r) || !last.TryGetValue(r.FormKey, out var b) ? a
                : new(a.Record, a.Quest.IsNull ? b.Quest : a.Quest, a.Conditions.Count > 0 ? a.Conditions : b.Conditions, a.Scene ?? b.Scene);
            foreach (var p in lo.Plugins)
            {
                foreach (var t in p.Mod.EnumerateMajorRecords<IDialogTopicGetter>())
                    foreach (var r in t.Responses) Take(r, new(r.FormKey, t.Quest.FormKey, r.Conditions, r.StartScene.IsNull ? null : r.StartScene.FormKey));
                foreach (var k in p.Mod.Packages) Take(k, new(k.FormKey, k.OwnerQuest.FormKey, k.Conditions));
            }
            return last.Values;
        }
        return StageReach.Build(calls, new(Copies, Link, scripts.Get, Global, Scene, Askers, ActorOf), like, partway, objectives);
    }

    // ---- the report ----

    static string Heading(SkipList l) => l switch
    {
        SkipList.LeftUndone => "what a stage that runs does, and only a stage that never runs undoes",
        SkipList.NeverOpened => "what only a stage that never runs unlocks, unblocks or opens, and the factions and perks it gives the player",
        SkipList.TakesPlayer => "what moves the player or fades the screen",
        SkipList.TalksToPlayer => "scenes that wait for the player, or that the record doesn't name",
        SkipList.StillWaitedFor => "stages that never run and that records outside the quest ask for",
        SkipList.PaysReward => "what the stages that run pay, for the mod's page",
        SkipList.AlsoDone => "what the stages that run do",
        SkipList.LikeDoes => "what the quest of --like does and the mod doesn't",
        SkipList.Twice => "what is done twice",
        _ => "what the stages that never run would do",
    };

    static IEnumerable<string> Lines(string mod, SkipsResult r, List<SkipAnswer> unused, bool partway)
    {
        yield return $"skips: {mod}: {Count(r.Calls.Scripts, "script")} read, {Count(r.Calls.Sites.Count, "call")} on quests{(partway ? "; left-undone also looks at what stages that never run do (--partway)" : "")}";
        foreach (var q in r.Quests.Where(q => r.Calls.Quests.ContainsKey(q.Key)))
        {
            var work = r.Calls.Quests[q.Key];
            var does = new List<string>();
            if (work.Starts) does.Add("starts it");
            if (q.Set.Count > 0) does.Add($"sets {StageReach.StagesText([.. q.Set])}");
            if (work.Completes) does.Add("completes it");
            if (work.Stops) does.Add("stops it");
            var also = q.Reached.Except(q.Set).ToList();
            yield return $"  {q.Name}: the mod {string.Join(", ", does)}" + (also.Count > 0 ? $"; then {StageReach.StagesText(also)} run{(also.Count == 1 ? "s" : "")} too" : "") +
                         $"; {q.Never.Count()} of {q.Info.Stages.Count} never run" + (!q.Ended ? "; it is still running" : q.Started ? "" : "; nothing here starts it");
        }
        if (r.Quests.Where(q => !r.Calls.Quests.ContainsKey(q.Key)).ToList() is { Count: > 0 } others)
            yield return $"  these set stages of {Count(others.Count, "more quest")}, or start or stop {(others.Count == 1 ? "it" : "them")}: {string.Join(", ", others.Select(q => q.EditorId ?? q.Name))}";
        foreach (var n in r.AllNotRead) yield return $"  not read: {n}";
        foreach (var l in Enum.GetValues<SkipList>())
        {
            var all = r.Lines.Where(x => x.List == l).ToList();
            var listed = all.Where(x => x.Counted == null).ToList();
            if (l == SkipList.LikeDoes && r.Like == null) continue;
            var of = l == SkipList.LikeDoes ? $" ({r.Like!.Name})" : "";
            yield return $"{SkipAnswer.NameOf(l)}: {Heading(l)}{of}: {listed.Count}" + (listed.Any(x => x.Answered) ? $", {listed.Count(x => x.Answered)} with an answer" : "");
            foreach (var g in listed.Where(x => !x.Answered).GroupBy(x => x.Quest))
                foreach (var x in g)
                    yield return $"  {(x.Wants ? "WARNING" : "NOTE")} {x.QuestName} {StageReach.StagesText(x.Stages)}: {x.Effect}" + (x.Why == null ? "" : $": {x.Why}") +
                                 (x.Answers.Count == 0 ? "" : $" ({StageReach.StagesText(x.Unanswered)} still {(x.Unanswered.Count == 1 ? "has" : "have")} no answer)");
            foreach (var g in listed.Where(x => x.Answered).GroupBy(x => string.Join("; ", x.Answers.Select(y => $"{y.Text}: {SafeText.OneLine(y.Reason)}"))))
                yield return $"  answered: {Count(g.Count(), "line")} by {g.Key}";
            if (all.Count > listed.Count)
                yield return $"  counted, not listed: {string.Join(", ", all.Where(x => x.Counted != null).GroupBy(x => x.Counted).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} ({g.Count()})"))}";
        }
        foreach (var u in unused) yield return "  " + Unmatched(u);
        yield return "not covered: what a quest's other scripts do when a stage is set (OnStageSet; those scripts are named as not read), and what scenes and lines of dialogue do, unless a stage that runs starts the scene";
    }

    static string Unmatched(SkipAnswer u) => $"WARNING answer matched nothing: {SafeText.OneLine(u.Text)} (from {u.Source}). Check the quest, the stages and the list's name, or remove the line.";

    const string WithoutMatch = "answersWithoutMatch";
    static JsonArray Unmatched(List<SkipAnswer> all) => Array(all.Select(x => (JsonNode?)new JsonObject { ["answer"] = x.Text, ["source"] = x.Source }));

    static JsonArray Array(IEnumerable<JsonNode?> items) => StageEffects.Array(items);

    static JsonObject Json(string version, string mod, SkipsResult r, List<SkipAnswer> unused, int open, bool strict) => new()
    {
        ["tool"] = "sf-mod-check skips", ["version"] = version, ["mod"] = mod,
        ["result"] = open == 0 ? "all answered" : strict ? "fail" : "listed",
        ["open"] = open,
        ["like"] = r.Like?.Name,
        ["quests"] = Array(r.Quests.Select(q => (JsonNode?)new JsonObject
        {
            ["quest"] = q.Name, ["formKey"] = q.Key.ToString(), ["stages"] = q.Info.Stages.Count,
            ["set"] = Array(q.Set.Select(n => (JsonNode?)n)), ["run"] = Array(q.Reached.Select(n => (JsonNode?)n)), ["never"] = Array(q.Never.Select(n => (JsonNode?)n)),
            ["debug"] = Array(q.Debug.Select(n => (JsonNode?)n)),
            ["started"] = q.Started, ["stopped"] = q.Stopped, ["completed"] = q.Completed,
            ["setBy"] = new JsonObject((r.Calls.Quests.GetValueOrDefault(q.Key)?.Sets ?? []).Select(x => KeyValuePair.Create(x.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), (JsonNode?)Array(x.Value.Select(y => (JsonNode?)y))))),
        })),
        ["calls"] = Array(r.Calls.Sites.Select(s => (JsonNode?)new JsonObject { ["in"] = s.Place, ["line"] = s.Line, ["call"] = s.Name, ["outcome"] = Array(s.Outcome.Select(x => (JsonNode?)x)) })),
        ["notReadCount"] = r.AllNotRead.Count(),   // "result" says only whether the effects have answers
        ["notRead"] = Array(r.AllNotRead.Select(x => (JsonNode?)x)),
        ["lines"] = Array(r.Lines.Select(l => (JsonNode?)new JsonObject
        {
            ["list"] = SkipAnswer.NameOf(l.List), ["quest"] = l.QuestName, ["formKey"] = l.Quest.ToString(), ["stages"] = Array(l.Stages.Select(n => (JsonNode?)n)),
            ["effect"] = l.Effect, ["why"] = l.Why, ["counted"] = l.Counted, ["answers"] = Array(l.Answers.Select(x => (JsonNode?)new JsonObject { ["answer"] = x.Text, ["reason"] = x.Reason, ["source"] = x.Source })),
            ["unanswered"] = Array(l.Unanswered.Select(n => (JsonNode?)n)),
        })),
        [WithoutMatch] = Unmatched(unused),
    };
}
