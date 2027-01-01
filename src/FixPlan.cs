// `check --fix-plan <file>` (0.41.0): writes a recipe (RecipeCommand.cs) of the fixes for what check found. Table says which
// finding leads to which step. A fix with one right answer is a line that runs as it is. One that its author must decide has a
// blank (Recipe.Blank), and recipe refuses the file until it is filled in or the line is deleted. What has no step is named at the end.
// The steps change one plugin, one after the other, under its own name, so any of them can be deleted.
//
// To add a row: a FixStep in Steps (their order is the order in the plan) and a FixRow in Table, whose pattern matches the finding's
// text and whose Options give the words of the line, or null when the command can't fix this one. Each row needs a test that
// runs its line on a finding of check.
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>What --fix-plan asks for: the file to write, and the plugin as given (check may read a copy of it).</summary>
public sealed record FixPlanArgs(string File, string Plugin, bool DataGiven);

/// <summary>One kind of line in a plan.</summary>
/// <param name="Command">edit or clean</param>
/// <param name="Does">what the line does, for the comment above it</param>
sealed record FixStep(string Command, string Does)
{
    /// <summary>Words the line always has.</summary>
    public string[] Always { get; init; } = [];
    /// <summary>clean's folder.</summary>
    public string? Folder { get; init; }
    /// <summary>A line for each fix, instead of one line for all of them.</summary>
    public bool Each { get; init; }
    /// <summary>The author must say whether it is done at all.</summary>
    public bool Decide { get; init; }
}

/// <summary>Findings of one check whose text matches the pattern lead to this step.</summary>
/// <param name="Options">the words that fix a finding, one list for each line or each part of the line; null or none when the step can't fix it</param>
sealed record FixRow(string Check, string Finding, FixStep Step, Func<FixPlan, Match, List<string[]>?> Options);

sealed class FixPlan
{
    // ---- the table

    static readonly FixStep
        Sort = new("edit", "Puts the master list in order.") { Always = ["--sort-masters"] },
        SetMedium = new("edit", "Sets the medium flag, because the plugin has records of its own whose FormIDs are written as a medium plugin's. Don't, if it is meant to be a full one. A plugin that has this one as a master must be saved again after it.") { Always = [FormIdChange.SetMedium], Decide = true },
        CleanUp = new("clean", "Takes out records that change nothing (ITMs), undeletes and disables deleted placed objects, and sets the header's numbers right. It also drops masters that nothing uses.") { Folder = "cleaned" },
        Restore = new("clean", "Brings back the master's version of records that this plugin deletes. Some mods delete records on purpose, and this undoes that.") { Folder = "restored", Always = ["--restore-deleted"], Decide = true },
        RestoreNavmesh = new("clean", "Brings back the master's version of navmeshes that this plugin deletes. Don't, if the plugin has its own navmesh in that place.") { Folder = "restored-navmesh", Always = ["--restore-navmesh"], Decide = true },
        FixLists = new("edit", "Takes each entry whose record doesn't exist out of form lists, leveled lists, containers and the items of NPCs. In the properties of scripts such an entry becomes none. To point an entry of a leveled list, a container or an NPC's items at another record instead, delete this line and use edit --redirect. That doesn't work for an entry of a form list or a script's property: a form list takes another entry with edit --add-to after this step, and a script's property is set in the Creation Kit.") { Always = ["--fix-lists"] },
        TakeOut = new("edit", "Takes an entry whose record doesn't exist out of a list.") { Each = true },
        RemoveNodes = new("edit", "Takes the plugin's changes to official nodes out, so the game uses its own again. Do it once your own node does the job. To keep one, delete its --remove and the record after it.") { Decide = true },
        RemoveClash = new("edit", "Takes out a record that has the number of a master's record of another type.") { Each = true, Decide = true },
        SetLink = new("edit", "Points a link at another record.") { Each = true },
        SetPath = new("edit", "Gives a record the path of a model that exists.") { Each = true },
        Redirect = new("edit", "Points every link to a deleted record at another record of the same type.") { Each = true },
        Repair = new("edit", "Points every link to a record that doesn't exist at one that does.") { Each = true },
        BringBack = new("edit", "Gives a record that is in a master's range, but not in that master, an ID of this plugin's own. Don't, if you put it there on purpose, or if it changes a record that another mod puts there. A save, another plugin or a script that uses the old ID loses the record.") { Each = true },
        Rename = new("edit", "Gives a record an EditorID of its own. Every EditorID of the plugin that holds the old name changes, and scripts that use it need the new one.") { Each = true },
        Prefix = new("edit", "Puts the prefix in front of every EditorID of the plugin's own that doesn't have it. Scripts that use an old name need the new one."),
        PrefixAll = Prefix with { Does = Prefix.Does + " That includes the names your exceptions file keeps.", Decide = true };

    // a step that changes a record comes before one that takes records out or gives them another ID: a line whose record is gone would stop the recipe
    static readonly FixStep[] Steps = [Sort, SetMedium, CleanUp, Restore, RestoreNavmesh, FixLists, TakeOut, SetLink, SetPath, Redirect, Repair, RemoveNodes, RemoveClash, BringBack, Rename, Prefix, PrefixAll];

    /// <summary>A record as check names it: MyMod_Sword [WEAP:000800:MyMod.esm].</summary>
    const string Record = @"\[(?<sig>[A-Z0-9_]{4}):(?<key>[0-9A-F]{6}:[^\[\]]*?\.es[mpl])\]", To = @"(?<to>[0-9A-F]{6}:.+?\.es[mpl])";

    internal static readonly FixRow[] Table =
    [
        new("header", "comes before its own master", Sort, (_, _) => [[]]),
        new("header", "^HEDR next FormID", CleanUp, (_, _) => [[]]),
        new("ids", "own record written medium-style in a full plugin", SetMedium, (p, _) => p.records.Value.FitMedium ? [[]] : null),
        new("itm", "is identical to the master version", CleanUp, (_, _) => [[]]),
        new("records", "^[0-9]+ deleted (?<sig>[A-Z0-9_]{4}) ", CleanUp, (p, m) => Clean.RefSigs.Contains(Sig(m)) && p.HasGame ? p.Cleanable(Sig(m)) : null),
        new("records", "^[0-9]+ deleted NAVM ", RestoreNavmesh, (p, _) => p.Cleanable("NAVM")),
        new("records", "^[0-9]+ deleted (?<sig>[A-Z0-9_]{4}) ", Restore, (p, m) => Clean.RefSigs.Contains(Sig(m)) || Sig(m) == "NAVM" ? null : p.Cleanable(Sig(m))),
        new("links", $"{Record} links to {To}, which doesn't exist \\(expects (?<kind>[A-Za-z]+)", FixLists, (p, m) => p.lists.Value.Contains((Key(m), Target(m), m.Groups["kind"].Value == AnyRecord)) ? [[]] : null),
        new("links", $"{Record} links to {To}, which doesn't exist \\(expects ", TakeOut, (p, m) => p.TakeFrom(m)),
        new("links", $"{Record} links to {To}, which doesn't exist \\(expects (?<kind>[A-Za-z]+)", SetLink, (p, m) => p.SetTo(m)),
        new("links", $"{Record} links to {To}, which doesn't exist \\(expects (?<kind>[A-Za-z]+)", Repair, (p, m) => p.RedirectFrom(m)),   // a link that SetTo doesn't find, such as one in a row of a list
        new("links", $"{Record} links to {To}, an? [A-Z0-9_]{{4}}, where it expects (?<kind>[A-Za-z]+)", SetLink, (p, m) => p.SetTo(m)),
        new("links", $"{Record} links to {To} \\((?<target>[A-Z0-9_]{{4}})\\), which is deleted", Redirect,
            (_, m) => m.Groups["target"].Value is "NAVM" or "INFO" ? null : [[LinkRedirect.Option, $"{Target(m)}={Ask($"another {m.Groups["target"].Value} record, as its EditorID or FormKey")}"]]),
        new("links", $"{Record} overrides .+, which is an? [A-Z0-9_]{{4}} in ", RemoveClash, (_, m) => [[RecordRemoval.Option, Key(m)]]),
        new("links", $"{Record} overrides .+ \\(injected record\\)$", BringBack, (_, m) => Convert.ToUInt32(Key(m)[..6], 16) < LinkPlaces.FirstModId ? null : [[ChangeId.Option, $"{Key(m)}={Ask("an ID of the plugin's own that no record has, such as 000900")}"]]),   // edit gives a record below 000800 no other ID
        new("assets", "^model (?<path>.+) is in no loose file or loaded archive", SetPath, (p, m) => p.SetModel(m)),
        new("editorids", $"{Record}: new record with EditorID (?<name>\\S+), which ", Rename, (_, m) => Sig(m) == "GMST" ? null : [[EditorIdRename.Option, $"{m.Groups["name"].Value}={Ask("a new EditorID")}"]]),   // edit keeps a game setting's name
        new("editorid-prefix", $"{Record}: new record whose EditorID doesn't start with", Prefix, (p, m) => Sig(m) != "GMST" && p.o.EditorIdExceptions == null ? [[EditorIdRename.Option, "=" + p.o.EditorIdPrefix]] : null),
        new("editorid-prefix", $"{Record}: new record whose EditorID doesn't start with", PrefixAll, (p, m) => Sig(m) == "GMST" ? null : [[EditorIdRename.Option, "=" + p.o.EditorIdPrefix]]),
        new("trees", $"{Record} overrides an official ", RemoveNodes, (_, m) => [[RecordRemoval.Option, Key(m)]]),
    ];

    static string Sig(Match m) => m.Groups["sig"].Value;
    static string Key(Match m) => m.Groups["key"].Value;
    static string Target(Match m) => m.Groups["to"].Value;

    /// <summary>What a finding says that a link expects in a form list and in a script.</summary>
    static readonly string AnyRecord = Checker.TypeName(typeof(IStarfieldMajorRecordGetter));

    static string Ask(string what) => $"<fill in: {what}>";
    static readonly string Decision = Ask("delete this blank to do this step, or delete the line to leave it out");

    // ---- one plan

    readonly Options o;
    readonly Result r;
    readonly FixPlanArgs args;
    readonly HashSet<string> itms;
    /// <summary>Opened when a row needs one.</summary>
    readonly Lazy<Records> records;
    /// <summary>Whether edit takes a change of this field in this type of record.</summary>
    readonly Dictionary<(string Sig, string Option, string Field), bool> taken = [];
    /// <summary>The line for each missing record that edit can redirect: one, however many records link to it.</summary>
    readonly Dictionary<string, List<string[]>> repairs = [];
    /// <summary>What --fix-lists would put right: the record, the missing one, and whether the link can name any record. Another field of the same record can name the missing one too.</summary>
    readonly Lazy<HashSet<(string Record, string Gone, bool Any)>> lists;
    /// <summary>For each finding with a step that doesn't cover all its records: the file, and the records left.</summary>
    readonly List<string> partly = [];

    FixPlan(Options o, Result r)
    {
        (this.o, this.r, args) = (o, r, o.FixPlan!);
        records = new(() => new Records(o));
        lists = new(() => [.. (Ask(new() { FixLists = true }, FormListFix.Option)?.Edit.Changes ?? []).Select(c => (c.Record!, c.Dropped!.Value.Target, c.Dropped.Value.Property != null || c.Dropped.Value.Type == FormListFix.List))]);
        itms = r.ItmRecords.Select(k => k.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Writes the plan and says what is in it. No file is written when no finding has a step.</summary>
    public static string Write(Options o, Result r)
    {
        var plan = new FixPlan(o, r);
        string? text, said;
        try { (text, said) = plan.Make(); }
        finally { if (plan.records.IsValueCreated) plan.records.Value.Dispose(); }
        if (text != null)
            using (var file = new FileStream(plan.args.File, FileMode.CreateNew, FileAccess.Write)) file.Write(new UTF8Encoding(false).GetBytes(text));
        Log.Write($"fix plan: {said}");
        return said;
    }

    (string? Text, string Said) Make()
    {
        var findings = r.Findings.Where(f => f.Severity != "NOTE").ToList();
        string Of(int n) => $"{n} of {RecipeCommand.Count(findings.Count, "finding")}";
        if (Checker.IsOfficial(Path.GetFileName(args.Plugin))) return (null, "no plan was written: this is one of the game's own plugins, which nobody should replace");
        if (findings.Count == 0) return (null, "check found nothing to fix, so no plan was written");
        // nothing is known of the links then, and every step would be refused for the same reason
        if (r.CannotCheckLinks) return (null, "no plan was written, because the check couldn't finish: put the first ERROR right, then make the plan again");

        var steps = Steps.ToDictionary(s => s, _ => (Findings: new List<Finding>(), Lines: new List<(string[] Words, List<Finding> For)>()));
        var left = new List<Finding>();
        foreach (var f in findings)
        {
            var (step, lines) = StepOf(f);
            if (step == null) { left.Add(f); continue; }
            steps[step].Findings.Add(f);
            foreach (var words in lines!)
                if (steps[step].Lines.Find(l => l.Words.SequenceEqual(words)) is { Words: not null } same) same.For.Add(f);
                else steps[step].Lines.Add((words, [f]));
        }

        var fixable = findings.Count - left.Count;
        if (fixable == 0) return (null, $"no plan was written: it has no step for {(findings.Count == 1 ? "the finding" : $"any of the {findings.Count} findings")}. The HINT lines say what to do");
        var some = partly.Count > 0 ? $" ({partly.Count} of them not for every record)" : "";
        var name = Path.GetFileName(args.Plugin);
        var self = SafeText.OneLine(name);
        var build = Path.GetFileNameWithoutExtension(args.File) + "-build";
        var inGame = CleanCommand.InsideGameData(Path.GetDirectoryName(args.File)!);
        StringBuilder head = new(), rows = new();
        var body = rows;
        var (number, blanks) = (0, 0);
        void Comment(string s) => body.Append("# ").Append(SafeText.OneLine(s)).Append(Environment.NewLine);
        void Line(IEnumerable<string> words, bool decide = false)
        {
            var line = string.Join(" ", words.Select(Quoted)) + (decide ? " " + Decision : "");
            if (Recipe.Blank.IsMatch(line)) blanks++;
            body.Append(line).Append(Environment.NewLine);
        }
        void Findings(List<Finding> of)
        {
            foreach (var f in of.Take(o.MaxPerCheck)) Comment($"  {f.Severity} [{f.Check}] {f.Text}");
            if (of.Count > o.MaxPerCheck) Comment($"  ... and {of.Count - o.MaxPerCheck} more");
        }
        var rest = Shared();
        foreach (var step in Steps)
        {
            var (of, lines) = steps[step];
            if (of.Count == 0) continue;
            foreach (var part in step.Each ? lines.Select(l => (l.Words, Of: l.For)) : [(lines.SelectMany(l => l.Words).ToArray(), of)])
            {
                body.Append(Environment.NewLine);
                Comment($"Step {++number}. {step.Does}");
                Findings(part.Of);
                Line([step.Command, name, "--out", step.Folder ?? name, .. step.Always, .. part.Words, .. rest], step.Decide);
            }
        }
        body.Append(Environment.NewLine);
        Comment("What check finds in the new file.");
        Line(["check", name, .. rest, .. ForCheck()]);
        if (left.Count > 0)
        {
            body.Append(Environment.NewLine);
            Comment($"Not in this plan: {RecipeCommand.Count(left.Count, "finding")}. The HINT lines of check say what to do, and which ones sf-mod-check can't fix yet.");
            Findings(left);
        }
        if (partly.Count > 0)
        {
            body.Append(Environment.NewLine);
            Comment("Not in this plan: these records use a missing file of a step above too, but the plan has no line for them. `find <record> --full` shows where the path is, for edit --set.");
            foreach (var file in partly) Comment($"  {file}");
        }

        body = head;   // last, because it counts the blanks
        Comment($"Fix plan for {self}, written by sf-mod-check {ProgramVersion.Current} on {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.");
        Comment($"check found {RecipeCommand.Count(r.Errors, "error")} and {RecipeCommand.Count(r.Warnings, "warning")}. {Of(fixable)} {(fixable == 1 ? "has" : "have")} a step here{some}.");
        if (blanks > 0) Comment($"{RecipeCommand.Count(blanks, "line")} {(blanks == 1 ? "has" : "have")} a blank that starts with <fill in. Fill it in, or delete the line to leave that finding as it is.");
        Comment("Delete the line of any step you don't want. The others still work.");
        Comment($"To run it from this folder: sf-mod-check recipe {Quoted(Path.GetFileName(args.File))} --out {Quoted(inGame ? RecipeCommand.Outside(build) : build)}");
        if (inGame) Comment("The new folder is in your Documents folder, because this folder is inside the game's, where clean writes nothing.");
        Comment($"The original {self} is never changed. The new one goes into the new folder.");
        body.Append(Environment.NewLine);
        Line([Recipe.Start, Near(args.Plugin)]);
        return ($"{head}{rows}", $"{RecipeCommand.Count(number, "step")} for {Of(fixable)}{some}{(blanks > 0 ? $", {blanks} with a blank to fill in" : "")}, in {SafeText.OneLine(args.File)}");
    }

    (FixStep?, List<string[]>?) StepOf(Finding f)
    {
        // clean takes the record out, and its other findings with it
        if (Regex.Match(f.Text, Record) is { Success: true } rec && itms.Contains(Key(rec))) return (CleanUp, [[]]);
        foreach (var row in Table)
            if (row.Check == f.Check && Regex.Match(f.Text, row.Finding, RegexOptions.CultureInvariant) is { Success: true } m && row.Options(this, m) is { Count: > 0 } lines) return (row.Step, lines);
        return (null, null);
    }

    /// <summary>The words that every line needs to find the masters as this check did.</summary>
    string[] Shared() =>
    [
        .. args.DataGiven ? [CommonOptions.Data.Name, Near(o.DataDir)] : Array.Empty<string>(),
        .. o.MastersDirs.SelectMany(d => new[] { CommonOptions.MastersDir.Name, Near(d) }),
    ];

    /// <summary>The other options of this check, for the check of the new file.</summary>
    string[] ForCheck()
    {
        var words = new List<string>();
        if (o.NoAssets) words.Add("--no-assets");
        foreach (var ini in o.Inis) words.AddRange([CommonOptions.Ini.Name, Near(ini)]);
        if (o.Language != "en") words.AddRange([CommonOptions.Language.Name, o.Language]);
        if (o.EditorIdPrefix != null) words.AddRange(["--editorid-prefix", o.EditorIdPrefix]);
        if (o.EditorIdExceptions != null) words.AddRange(["--editorid-exceptions", Near(o.EditorIdExceptions.Path)]);
        return [.. words];
    }

    /// <summary>A path as the plan gives it: without its folder when that is the plan's own.</summary>
    string Near(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Path.GetDirectoryName(full) == Path.GetDirectoryName(args.File) ? Path.GetFileName(full) : full;
    }

    /// <summary>A word as Recipe.Words reads it back.</summary>
    internal static string Quoted(string word)
    {
        word = SafeText.OneLine(word);
        if (word.Length > 0 && !word.Any(c => char.IsWhiteSpace(c) || c == '"')) return word;
        return "\"" + Regex.Replace(word, @"(\\*)(""|\z)", m => m.Groups[1].Value + m.Groups[1].Value + (m.Groups[2].Length > 0 ? "\\\"" : "")) + "\"";
    }

    // ---- what the rows ask

    /// <summary>A line of the step, when the plugin deletes a master's record of this type: clean can't bring back one of its own.</summary>
    List<string[]>? Cleanable(string deleted) => r.DeletedFromMasters.Contains(deleted) ? [[]] : null;

    /// <summary>clean disables a placed object through the player, a record of the game's own master.</summary>
    bool HasGame => RawHeader.Read(o.Plugin)!.Masters.Contains("Starfield.esm", StringComparer.OrdinalIgnoreCase);

    List<string[]> TakeFrom(Match m)
    {
        var lists = In(m, Target(m), list: true).Where(f => Takes(m, BulkEdit.RemoveFrom, f.Field, Target(m))).ToList();
        return lists.ConvertAll(f => Change(Sig(m), Key(m), BulkEdit.RemoveFrom, f.Field, Target(m)));
    }

    List<string[]> SetTo(Match m)
    {
        var fields = In(m, Target(m), list: false).Where(f => records.Value.StandIn(((IFormLinkGetter)f.Value).Type) is { } any && Takes(m, BulkEdit.Set, f.Field, any)).ToList();
        return fields.ConvertAll(f => Change(Sig(m), Key(m), BulkEdit.Set, f.Field, Ask($"another {m.Groups["kind"].Value} record, as its EditorID or FormKey")));
    }

    List<string[]>? RedirectFrom(Match m)
    {
        var gone = Target(m);
        if (repairs.TryGetValue(gone, out var known)) return known;
        if (records.Value.StandIn(Key(m), gone) is not { } any || !Asks(new() { Redirects = [new(gone, any)] }, $"{LinkRedirect.Option} {gone}")) return null;
        return repairs[gone] = [[LinkRedirect.Option, $"{gone}={Ask($"another {m.Groups["kind"].Value} record, as its EditorID or FormKey")}"]];
    }

    List<string[]> SetModel(Match m)
    {
        List<string[]> lines = [];
        List<string> without = [];
        var path = m.Groups["path"].Value;
        foreach (var user in r.MissingAssets.Find(a => a.Kind == "model" && a.Path == path)!.Users)
        {
            var rec = Regex.Match(user, Record);
            var fields = records.Value.Fields(Key(rec), v => v is IAssetLinkGetter { GivenPath: not null } l && Ba2Names.Normalize(l.DataRelativePath.Path) == path, list: false);
            var set = fields.Where(f => Takes(rec, BulkEdit.Set, f.Field, "MyMod.nif")).ToList();
            lines.AddRange(set.Select(f => Change(Sig(rec), Key(rec), BulkEdit.Set, f.Field, Ask(@"the path of a model, without meshes\ in front, such as MyMod\Cup.nif"))));
            if (set.Count == 0 || set.Count < fields.Count) without.Add(user);
        }
        if (lines.Count > 0 && without.Count > 0) partly.Add($"model {path}: {string.Join(", ", without)}");
        return lines;
    }

    static string[] Change(string sig, string key, string option, string field, string value) =>
        [BulkEdit.Type, sig, BulkEdit.Where, $"FormKey = {key}", option, $"{field}={value}"];

    /// <summary>The record's fields that name the target: lists, or fields of their own.</summary>
    IEnumerable<(string Field, object Value)> In(Match m, string target, bool list) =>
        FormKey.TryFactory(target, out var key) ? records.Value.Fields(Key(m), v => v is IFormLinkGetter l && l.FormKey == key, list) : [];

    bool Takes(Match rec, string option, string field, string value) => taken.TryGetValue((Sig(rec), option, field), out var known) ? known
        : taken[(Sig(rec), option, field)] = Asks(new() { Bulk = new() { Type = Sig(rec), Changes = [new(option, field, value)], Only = [FormKey.Factory(Key(rec))], Preview = true } }, $"{option} {Sig(rec)} {field}");

    /// <summary>Asks edit itself, without writing anything.</summary>
    bool Asks(EditPlan plan, string what) => Ask(plan, what) != null;

    /// <summary>What edit would do; null when it refuses.</summary>
    EditOutcome? Ask(EditPlan plan, string what)
    {
        plan.OnlyAsk = true;
        try { return EditProof.Run(args.Plugin, null, plan, o.DataDir, o.MastersDirs, o.DataIsOwnFolder, r.BrokenLinks); }
        catch (Exception e) when (e is EditRefusedException || Fatal.Recoverable(e))
        {
            Log.Write($"fix plan: edit doesn't take {what}: {e.Message}");
            return null;
        }
    }

    /// <summary>The plugin's records as Mutagen reads them.</summary>
    sealed class Records : IDisposable
    {
        readonly MasterSet game;
        readonly IModGetter mod;
        readonly Dictionary<string, IMajorRecordGetter> byKey = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<Type, List<string>> standIns = [];
        /// <summary>Whether a medium plugin can hold all the plugin's own records.</summary>
        public bool FitMedium { get; }

        public Records(Options o)
        {
            game = DataFolder.MastersFor(Checker.PluginDir(o), Checker.MasterDirs(o));
            foreach (var m in RawHeader.Read(o.Plugin)!.Masters) game.Open(m);
            mod = ReadRepair.Open(o.Plugin, game.ReadParams(), out _);
            foreach (var rec in mod.EnumerateMajorRecords()) byKey.TryAdd(rec.FormKey.ToString(), rec);
            FitMedium = byKey.Values.Where(rec => rec.FormKey.ModKey == mod.ModKey).All(rec => rec.FormKey.ID >= LinkPlaces.FirstModId && rec.FormKey.ID <= FormIdChange.Last(Style.Medium));
        }

        public void Dispose()
        {
            (mod as IDisposable)?.Dispose();
            game.Dispose();
        }

        /// <summary>The fields of a record that hold such a value, named as --set and --remove-from take them.</summary>
        /// <param name="list">whether the field is a list with such an entry, or holds the value itself</param>
        public List<(string Field, object Value)> Fields(string key, Func<object, bool> isIt, bool list)
        {
            var found = new List<(string, object)>();
            if (!byKey.TryGetValue(key, out var rec) || Checker.SigOf(rec) is not { } sig) return found;
            Look(rec, "", 0);
            return found;

            void Look(object part, string under, int depth)
            {
                foreach (var p in part.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
                {
                    object? v;
                    try { v = p.GetValue(part); }
                    catch (Exception e) when (Fatal.Recoverable(e)) { continue; }
                    if (v is null or string or IMajorRecordGetter) continue;
                    if (isIt(v)) { if (!list) Add(under + p.Name, v); }
                    else if (v is System.Collections.IEnumerable all) { if (list && depth == 0 && all.Cast<object>().FirstOrDefault(isIt) is { } entry) Add(p.Name, entry); }
                    else if (!list && depth < 3 && v.GetType().Namespace == "Mutagen.Bethesda.Starfield" && !v.GetType().IsEnum) Look(v, $"{under}{p.Name}.", depth + 1);
                }
            }

            void Add(string path, object v)
            {
                var field = FindWhere.ParseFields([path], out _);
                if (field != null && FindWhere.Check(sig, field, list ? BulkEdit.RemoveFrom : BulkEdit.Set) == null && !found.Exists(f => f.Item1 == field[0].Field)) found.Add((field[0].Field, v));
            }
        }

        /// <summary>Some record that can take the place of the target in this record; null when there is none.</summary>
        public string? StandIn(string key, string target)
        {
            var types = new List<Type>();   // Mutagen's list for a placed object's base has one type of record, so those that the official files use in the field come after it
            if (byKey.TryGetValue(key, out var rec))
                LinkFields.Each(rec, null, (field, link) =>
                {
                    if (link.FormKey.ToString() == target) types.AddRange([link.Type, .. Checker.SeenIn(link.Type, field).Select(Checker.GetterOf).OfType<Type>()]);
                });
            return types.SelectMany(StandIns).FirstOrDefault(any => any != key);   // edit makes no record link to itself
        }

        /// <summary>Some record that a link of this type can name, to ask edit whether it can change such a link; null when there is none.</summary>
        public string? StandIn(Type link) => StandIns(link).FirstOrDefault();

        List<string> StandIns(Type link)
        {
            if (standIns.TryGetValue(link, out var known)) return known;
            List<string> two = [];
            try { two = [.. game.LoadOrder.Reverse().Prepend(mod).SelectMany(m => m.EnumerateMajorRecords(link)).Where(x => !x.IsDeleted).Select(x => x.FormKey.ToString()).Distinct().Take(2)]; }
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"fix plan: no record found for a link to {link.Name}: {e.Message}"); }
            return standIns[link] = two;
        }
    }
}
