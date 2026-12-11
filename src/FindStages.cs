// sf-mod-check find --stages (0.30.0): a quest's (QUST) stages as the game reads them from the winning copy (0.31.1: or,
// when the winner is a partial form, from the newest copy that holds them; see Build). For each
// stage: its index and flags, and its log entries in order (the entry's number in the stage, its flags, its text, its
// note and its conditions through find's condition printer). Then the quest's objectives: index, flags, display text and
// targets (alias and conditions). Everything comes from the record and, for a log entry with a stage fragment, from the
// compiled fragment function's call list (no decompiler): the stages it sets (SetStage, SetStageNoWait) and the
// objectives it shows, completes or fails (SetObjectiveDisplayed, SetObjectiveCompleted, SetObjectiveFailed) when the
// numbers are constants in the code (the quest a call runs on may be a quest property the record fills); any other
// such call, one whose number comes from a property included, is listed as one whose value
// sf-mod-check can't read, never guessed. Every other objective call (CompleteAllObjectives, FailAllObjectives and any
// other SetObjective... call) is shown as written, not worked out. Each objective then lists the stages whose fragment
// changes it through the three calls above.
using System.Globalization;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One log entry of a stage: its number in the stage (0 up, the order in the record; the fragment's StageIndex
/// names it), flags, text, note, conditions as text, and its stage fragment (null when it has none).</summary>
public sealed record StageLogEntry(int Number, List<string> Flags, string? Text, string? Note, List<string> Conditions)
{
    public FragmentInfo? Fragment;
}

/// <summary>A SetStage or SetStageNoWait call of a fragment: the quest (null: this quest) and the stage.</summary>
public sealed record StageCall(string? Quest, int Stage);

/// <summary>A SetObjective* call of a fragment: the call's name, the quest (null: this quest), the objective and the
/// value (abDisplayed, abCompleted or abFailed; true when the call leaves it out).</summary>
public sealed record ObjectiveCall(string Call, string? Quest, int Objective, bool Value);

/// <summary>What a stage fragment does: its script and function, a problem when it couldn't be read (said plainly),
/// the stages it sets, the objective calls, the calls whose quest or value sf-mod-check can't read, and the other
/// objective calls, shown as written (OtherCalls: CompleteAllObjectives, FailAllObjectives, SetObjectiveSkipped and
/// the like). LogEntry: the fragment's StageIndex (the log entry it belongs to).</summary>
public sealed class FragmentInfo
{
    public required string Script, Function;
    public int LogEntry;
    public string? Problem;
    public List<StageCall> SetsStages = new();
    public List<ObjectiveCall> ObjectiveCalls = new();
    public List<string> Unread = new();
    public List<string> OtherCalls = new();
}

/// <summary>One stage: index, flags and log entries; OtherFragments: fragments whose StageIndex names no log entry of
/// the stage, or a log entry that already has one (shown so none is lost).</summary>
public sealed record StageInfo(int Index, List<string> Flags, List<StageLogEntry> LogEntries)
{
    public List<FragmentInfo> OtherFragments = new();
}

/// <summary>One objective target: the alias it points at, its flags and its conditions.</summary>
public sealed record ObjectiveTarget(int AliasId, List<string> Flags, string? Keyword, List<string> Conditions);

/// <summary>A stage whose fragment changes an objective: the stage, the log entry, the call and its value.</summary>
public sealed record ObjectiveSetter(int Stage, int LogEntry, string Call, bool Value);

/// <summary>One objective: index, flags, display text, targets, and the stages whose fragment changes it.</summary>
public sealed record ObjectiveInfo(int Index, List<string> Flags, string? Text, List<ObjectiveTarget> Targets)
{
    public List<ObjectiveSetter> SetBy = new();
}

/// <summary>What --stages shows for one quest. Source: the winning copy's plugin; Overrides: the earlier plugins with a
/// copy of the quest (0.32.0: a copy of another record type left out), in load order (empty when only one plugin has the quest). 0.31.1 (Round 5 C1): a partial form (flag 0x4000)
/// holds only some fields and the game takes the rest from the copy before it, so StagesFrom, ObjectivesFrom and
/// ScriptsFrom name the plugin each part was read from (the newest copy that is not partial or holds that part;
/// ScriptsFrom is null when no copy has script data). WinnerPartial: the winning copy is a partial form;
/// NoFullCopy: every loaded copy is a partial form (so a part none of them holds reads as empty).</summary>
public sealed class QuestStagesInfo
{
    public required string Source;
    public List<string> Overrides = new();
    public bool WinnerPartial;
    public string StagesFrom = "", ObjectivesFrom = "";
    public string? ScriptsFrom;
    public bool NoFullCopy;
    public List<StageInfo> Stages = new();
    public List<ObjectiveInfo> Objectives = new();
}

public static class FindStages
{
    /// <summary>The quest as the game reads it. copies: every copy in load order (the last one wins). scripts: finds a
    /// compiled script by name (QuestStages.ScriptSource.Get), or null when scripts can't be looked up. 0.31.1 (Round 5
    /// C1): the stages, the objectives and the script data each come from the newest copy that is not a partial form
    /// or holds that part. 0.31.0 read them from the winning copy only, so a partial winner (SFBGS050.esm and
    /// ShatteredSpace.esm hold partial copies of vanilla companion quests with only the EditorID and script data) showed
    /// 0 stages and 0 objectives, and the log said the real stages' fragments never run.</summary>
    public static QuestStagesInfo Build(IReadOnlyList<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, Func<IFormLinkGetter, string> link,
        Func<string, (PexFile? Pex, string? Problem)>? scripts = null)
    {
        var winner = copies[^1].Plugin;
        var info = new QuestStagesInfo
        {
            Source = winner.FileName,
            // 0.32.0: quest copies only (a FormKey reused as another record type is no copy of the quest)
            Overrides = copies.Take(copies.Count - 1).Where(c => c.Rec is IQuestGetter).Select(c => c.Plugin.FileName).ToList(),
            WinnerPartial = FieldCompare.IsPartial(copies[^1].Rec),
        };
        // the newest copy that is not partial or holds the part; with none, the winner (the part then reads as empty).
        // 0.32.0: a copy of another record type (a FormKey reused as another type under a partial quest winner) stops the
        // walk, as it does for find's fields (FindCommand.GameValue, code review); 0.31.1 cast it to a quest and the run
        // stopped with an InvalidCastException.
        int start = 0;
        for (var i = copies.Count - 1; i >= 0; i--)
            if (copies[i].Rec is not IQuestGetter) { start = i + 1; break; }
        info.NoFullCopy = copies.Skip(start).All(c => FieldCompare.IsPartial(c.Rec));
        if (start > 0) Log.Write($"stages: {copies[start - 1].Plugin.FileName}'s copy is not a quest, so the copies before it are not read");
        IQuestGetter From(Func<IQuestGetter, bool> holds, out string plugin)
        {
            for (var i = copies.Count - 1; i >= start; i--)
            {
                var c = (IQuestGetter)copies[i].Rec;
                if (!FieldCompare.IsPartial(c) || holds(c)) { plugin = copies[i].Plugin.FileName; return c; }
            }
            plugin = winner.FileName;
            return (IQuestGetter)copies[^1].Rec;
        }
        var q = From(c => c.Stages.Count > 0, out info.StagesFrom);
        var qo = From(c => c.Objectives.Count > 0, out info.ObjectivesFrom);
        var qs = From(c => c.VirtualMachineAdapter != null, out var scriptsFrom);
        if (qs.VirtualMachineAdapter != null) info.ScriptsFrom = scriptsFrom;
        if (info.StagesFrom != winner.FileName || info.ObjectivesFrom != winner.FileName || info.ScriptsFrom is { } sf && sf != winner.FileName)
            Log.Write($"stages: the winning copy in {winner.FileName} is a partial form: stages from {info.StagesFrom}, objectives from " +
                      $"{info.ObjectivesFrom}, script data from {info.ScriptsFrom ?? "no copy"}");
        foreach (var s in q.Stages)
        {
            var entries = new List<StageLogEntry>();
            var n = 0;
            foreach (var e in s.LogEntries)
            {
                var conds = new List<string>();
                foreach (var c in e.Conditions)
                {
                    try { conds.Add(FindCommand.ConditionText(c, link)); }
                    catch (Exception x) when (Fatal.Recoverable(x)) { conds.Add($"(unreadable: {x.GetType().Name})"); }
                }
                entries.Add(new StageLogEntry(n++, FlagNames(e.Flags), Text(() => e.Entry?.String), Text(() => e.Note), conds));
            }
            info.Stages.Add(new StageInfo(s.Index, FlagNames(s.Flags), entries));
        }
        foreach (var o in qo.Objectives)
        {
            var targets = new List<ObjectiveTarget>();
            foreach (var t in o.Targets)
            {
                var conds = new List<string>();
                foreach (var c in t.Conditions)
                {
                    try { conds.Add(FindCommand.ConditionText(c, link)); }
                    catch (Exception x) when (Fatal.Recoverable(x)) { conds.Add($"(unreadable: {x.GetType().Name})"); }
                }
                targets.Add(new ObjectiveTarget(t.AliasID, FlagNames(t.Flags), t.Keyword.IsNull ? null : link(t.Keyword), conds));
            }
            info.Objectives.Add(new ObjectiveInfo(o.Index, FlagNames(o.Flags), Text(() => o.DisplayText?.String), targets));
        }
        if (qs.VirtualMachineAdapter is { Fragments.Count: > 0 } qa)
            ReadFragments(info, qs, qa, scripts ?? (_ => (null, "scripts weren't looked up")), link);
        return info;
    }

    const StringComparison NoCase = StringComparison.OrdinalIgnoreCase;

    /// <summary>Hangs each stage fragment on its log entry (the fragment's StageIndex is the entry's number) and reads
    /// what it does; a fragment of a stage the quest doesn't have never runs and is left out (logged).</summary>
    static void ReadFragments(QuestStagesInfo info, IQuestGetter q, IQuestAdapterGetter qa, Func<string, (PexFile? Pex, string? Problem)> scripts,
        Func<IFormLinkGetter, string> link)
    {
        var mainName = qa.Script?.Name?.Trim() ?? "";
        foreach (var f in qa.Fragments)
        {
            var stage = info.Stages.FirstOrDefault(s => s.Index == f.Stage);
            var fn = f.FragmentName?.Trim() ?? "";
            if (stage == null)
            {
                Log.Write($"stages: fragment {SafeText.OneLine(fn)} belongs to stage {f.Stage}, which the quest doesn't have, so it never runs: left out");
                continue;
            }
            var script = !string.IsNullOrWhiteSpace(f.ScriptName) ? f.ScriptName.Trim() : mainName;
            var frag = new FragmentInfo { Script = SafeText.OneLine(script), Function = SafeText.OneLine(fn), LogEntry = f.StageIndex };
            if (script == "") frag.Problem = "the quest names no fragment script";
            else if (fn == "") frag.Problem = "the fragment names no function";
            else
            {
                var (pex, problem) = scripts(script);
                if (pex == null)
                    frag.Problem = problem == null || problem.StartsWith("not found", StringComparison.Ordinal)
                        ? $"the script {frag.Script} was {problem ?? "not found"}"
                        : $"the script {frag.Script} couldn't be read ({SafeText.OneLine(problem)})";
                else if (pex.Objects.SelectMany(o => o.Functions()).FirstOrDefault(x => !x.IsPropertyAccessor && x.Name.Equals(fn, NoCase)) is not { } func)
                    frag.Problem = $"the script {frag.Script} has no function {frag.Function}";
                else
                {
                    // the record's property values belong to the quest's fragment script; another script named by a
                    // fragment gets none
                    var props = script.Equals(mainName, NoCase) && qa.Script != null ? qa.Script.Properties : (IReadOnlyList<IScriptPropertyGetter>)[];
                    ReadCalls(func, frag, props, q.FormKey, link);
                }
            }
            Log.Write($"stages: stage {stage.Index} log entry {frag.LogEntry}: fragment {frag.Script}.{frag.Function}: " +
                      (frag.Problem ?? $"{frag.SetsStages.Count} stage call(s), {frag.ObjectiveCalls.Count} objective call(s), " +
                          $"{frag.OtherCalls.Count} other objective call(s), {frag.Unread.Count} unread"));
            var entry = stage.LogEntries.FirstOrDefault(e => e.Number == f.StageIndex);
            if (entry is { Fragment: null }) entry.Fragment = frag;
            else stage.OtherFragments.Add(frag);
            foreach (var c in frag.ObjectiveCalls.Where(c => c.Quest == null))
                info.Objectives.FirstOrDefault(o => o.Index == c.Objective)?.SetBy.Add(new ObjectiveSetter(stage.Index, frag.LogEntry, c.Call, c.Value));
        }
        // the record lists its fragments in no set order: show each objective's changes in stage order (a stable sort,
        // so one fragment's calls keep their order in the code)
        foreach (var o in info.Objectives)
            o.SetBy = o.SetBy.OrderBy(b => b.Stage).ThenBy(b => b.LogEntry).ToList();
    }

    // What a variable holds, as far as one pass over the fragment's code can tell (as QuestStages reads stage calls).
    enum VKind { Unknown, Self, Quest, Int, Bool }
    readonly record struct Val(VKind Kind, int Int = 0, FormKey Quest = default);

    static readonly string[] ObjectiveCallNames = ["SetObjectiveDisplayed", "SetObjectiveCompleted", "SetObjectiveFailed"];

    /// <summary>A quest call that changes objectives but isn't one of ObjectiveCallNames (code review 0.30.0 round 3:
    /// CompleteAllObjectives, FailAllObjectives and every other SetObjective... call). It is shown as written, never
    /// worked out.</summary>
    static bool IsOtherObjectiveCall(string fn) =>
        fn.Equals("CompleteAllObjectives", NoCase) || fn.Equals("FailAllObjectives", NoCase) ||
        fn.StartsWith("SetObjective", NoCase) && !ObjectiveCallNames.Any(n => n.Equals(fn, NoCase));

    /// <summary>A name from the code as a reader sees it, on one line: a property's hidden variable "::X_var" as X.</summary>
    static string Shown(PexValue v) =>
        SafeText.OneLine(v.IsIdent && v.Text.StartsWith("::", StringComparison.Ordinal) && v.Text.EndsWith("_var", NoCase) ? v.Text[2..^4] : v.ToString());

    /// <summary>Lists the fragment function's stage and objective calls. Numbers and true/false values are read only when
    /// they are constants in the code; the quest a call runs on may also be a quest property the record fills. Every
    /// other such call goes to
    /// Unread with the reason.</summary>
    static void ReadCalls(PexFunction func, FragmentInfo frag, IReadOnlyList<IScriptPropertyGetter> props, FormKey self, Func<IFormLinkGetter, string> link)
    {
        // code review 0.30.0 round 6: only an object property (the quest a call runs on) reads as the value the record
        // fills. A number or true/false property is never read: any fragment of the script can change it before this
        // one runs, so such a call is listed as one sf-mod-check can't read
        var filled = new Dictionary<string, Val>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in props)
            if (p is IScriptObjectPropertyGetter op && !op.Object.IsNull) filled[p.Name] = new(VKind.Quest, Quest: op.Object.FormKey);
        // (property, object, value): code review 0.30.0 rounds 4 and 5: a property the fragment writes anywhere (propset,
        // on self or on an object that may be self, such as kmyQuest) never reads as its filled value in this function,
        // before or after the write, in a loop too (propget and ::X_var both fall back to "can't read")
        var setAnywhere = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in func.Code)
            if (w.Name == "propset" && w.Args.Count > 0 && setAnywhere.Add(w.Args[0].Text)) filled.Remove(w.Args[0].Text);
        var origin = new Dictionary<string, Val>(StringComparer.OrdinalIgnoreCase);
        Val Of(PexValue v)
        {
            if (v.Kind == PexValueKind.Int) return new(VKind.Int, v.Int);
            if (v.Kind == PexValueKind.Bool) return new(VKind.Bool, v.Int);
            if (!v.IsIdent) return default;
            if (v.Text.Equals("self", NoCase)) return new(VKind.Self);
            if (v.Text.StartsWith("::", StringComparison.Ordinal) && v.Text.EndsWith("_var", NoCase) && setAnywhere.Contains(v.Text[2..^4])) return default;
            if (origin.TryGetValue(v.Text, out var o)) return o;
            if (v.Text.StartsWith("::", StringComparison.Ordinal) && v.Text.EndsWith("_var", NoCase) && filled.TryGetValue(v.Text[2..^4], out var pv)) return pv;
            return default;
        }
        var code = func.Code;
        var forgetAt = JumpForgets(code);
        for (var k = 0; k < code.Count; k++)
        {
            var i = code[k];
            // code review 0.30.0: a jump target is reached on more than one path, so a variable that one of them writes
            // holds a value the pass can't tell there
            // (kept as unknown, not removed: a removed property variable would read as the record's value again)
            if (forgetAt.TryGetValue(k, out var lost)) foreach (var v in lost) origin[v] = default;
            switch (i.Name)
            {
                case "assign" or "cast":
                    origin[i.Args[0].Text] = Of(i.Args[1]);
                    break;
                case "propget":
                    // (property, object, result): a property of the fragment script itself (on the literal self) reads as
                    // its filled value; on a cast of self (kmyQuest) the property is the quest script's, so it isn't read
                    origin[i.Args[2].Text] = i.Args[1].IsIdent && i.Args[1].Text.Equals("self", NoCase) && filled.TryGetValue(i.Args[0].Text, out var pv) ? pv : default;
                    break;
                case "callmethod":
                {
                    var fn = i.Args[0].Text;
                    var on = Of(i.Args[1]);
                    if (i.Args[2].IsIdent) origin[i.Args[2].Text] = fn.Equals("GetOwningQuest", NoCase) && on.Kind == VKind.Self ? on : default;
                    var isStage = fn.Equals("SetStage", NoCase) || fn.Equals("SetStageNoWait", NoCase);
                    var objCall = ObjectiveCallNames.FirstOrDefault(n => n.Equals(fn, NoCase));
                    if (!isStage && objCall == null && IsOtherObjectiveCall(fn))
                    {
                        var written = $"{SafeText.OneLine(fn)}({string.Join(", ", i.Extra.Select(Shown))})";
                        frag.OtherCalls.Add(on.Kind == VKind.Self || on.Kind == VKind.Quest && on.Quest == self ? written
                            : on.Kind == VKind.Quest ? $"{written} on {link(new FormLink<IQuestGetter>(on.Quest))}"
                            : $"{written} on {Shown(i.Args[1])} (the quest it runs on can't be told)");
                        break;
                    }
                    if (!isStage && objCall == null || i.Extra.Count == 0) break;
                    var callText = $"{(objCall ?? fn)}({string.Join(", ", i.Extra.Select(Shown))}) on {Shown(i.Args[1])}";
                    string? quest = null;
                    if (on.Kind == VKind.Quest && on.Quest != self) quest = link(new FormLink<IQuestGetter>(on.Quest));
                    else if (on.Kind is not (VKind.Self or VKind.Quest)) { frag.Unread.Add($"{callText} (the quest it runs on can't be told)"); break; }
                    var n = Of(i.Extra[0]);
                    if (n.Kind != VKind.Int)
                    {
                        frag.Unread.Add($"{callText} (the {(isStage ? "stage" : "objective")} number is worked out while the game runs)");
                        break;
                    }
                    if (isStage) { frag.SetsStages.Add(new StageCall(quest, n.Int)); break; }
                    var value = i.Extra.Count > 1 ? Of(i.Extra[1]) : new Val(VKind.Bool, 1);
                    if (value.Kind != VKind.Bool) { frag.Unread.Add($"{callText} (the true or false value is worked out while the game runs)"); break; }
                    frag.ObjectiveCalls.Add(new ObjectiveCall(objCall!, quest, n.Int, value.Int != 0));
                    break;
                }
                default:
                    // any other instruction that writes a variable leaves it unknown (never the record's value again)
                    if (Writes(i) is { } w) origin[w] = default;
                    break;
            }
        }
    }

    /// <summary>The variable an instruction writes, or null. Most write their first argument; the calls and propget
    /// write their result argument, the array find forms their second (the first is the array), and the jumps, return
    /// and the setters write none.</summary>
    static string? Writes(PexInstruction i)
    {
        var at = i.Name switch
        {
            "callmethod" or "callstatic" or "propget" => 2,
            "callparent" or "array_findelement" or "array_rfindelement" or "array_findstruct" or "array_rfindstruct" => 1,
            "jmp" or "jmpt" or "jmpf" or "return" or "propset" or "array_setelement" or "struct_set" or "array_add"
                or "array_insert" or "array_removelast" or "array_remove" or "array_clear" or "lock_guards" or "unlock_guards" or "nop" => -1,
            _ => 0,
        };
        return at >= 0 && i.Args.Count > at && i.Args[at].IsIdent ? i.Args[at].Text : null;
    }

    /// <summary>For each jump target, the variables written on a path that the jump skips or repeats: for a forward jump
    /// the instructions it skips, for a backward one (a loop) the instructions it runs again. One pass can't tell their
    /// value there.</summary>
    static Dictionary<int, HashSet<string>> JumpForgets(List<PexInstruction> code)
    {
        var forget = new Dictionary<int, HashSet<string>>();
        for (var s = 0; s < code.Count; s++)
        {
            var i = code[s];
            var at = i.Name switch { "jmp" => 0, "jmpt" or "jmpf" => 1, _ => -1 };
            if (at < 0 || i.Args.Count <= at || i.Args[at].Kind != PexValueKind.Int) continue;
            var t = s + i.Args[at].Int;   // a jump's offset counts from the jump itself
            if (t < 0 || t > code.Count || t == s) continue;
            var (from, to) = t > s ? (s + 1, t) : (t, s + 1);
            if (!forget.TryGetValue(t, out var set)) forget[t] = set = new(StringComparer.OrdinalIgnoreCase);
            for (var k = from; k < to; k++)
                if (Writes(code[k]) is { } w) set.Add(w);
        }
        return forget;
    }

    /// <summary>What an objective call does, in words.</summary>
    static string Verb(string call, bool value) => (call, value) switch
    {
        ("SetObjectiveDisplayed", true) => "shows",
        ("SetObjectiveDisplayed", false) => "hides",
        ("SetObjectiveCompleted", true) => "completes",
        ("SetObjectiveCompleted", false) => "sets back to not completed",
        ("SetObjectiveFailed", true) => "fails",
        _ => "clears the failure of",
    };

    static string FragmentText(FragmentInfo f, IReadOnlyCollection<int> objectives)
    {
        if (f.Problem != null) return $"can't be read: {f.Problem}";
        var parts = f.SetsStages.Select(s => $"sets stage {s.Stage}{(s.Quest != null ? $" of {s.Quest}" : "")}")
            .Concat(f.ObjectiveCalls.Select(c => $"{Verb(c.Call, c.Value)} objective {c.Objective}" +
                (c.Quest != null ? $" of {c.Quest}" : objectives.Contains(c.Objective) ? "" : " (the quest has no such objective)")))
            .Concat(f.OtherCalls.Select(c => $"calls {c}"))
            .ToList();
        return parts.Count > 0 ? string.Join("; ", parts) : f.Unread.Count > 0 ? "no call sf-mod-check can read" : "no stage or objective calls";
    }

    static void FragmentLines(List<string> lines, string head, FragmentInfo f, IReadOnlyCollection<int> objectives, string indent)
    {
        lines.Add($"{indent}{head}: {FragmentText(f, objectives)}");
        foreach (var u in f.Unread) lines.Add($"{indent}  a call sf-mod-check can't read the value of: {u}");
    }

    /// <summary>A text value on one line, or null when it is empty or can't be read (a missing strings file).</summary>
    static string? Text(Func<string?> get)
    {
        try { return get() is { Length: > 0 } s ? SafeText.OneLine(s) : null; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return $"(unreadable: {e.GetType().Name})"; }
    }

    /// <summary>A flags field the record may leave out: no flags then.</summary>
    internal static List<string> FlagNames<T>(T? value) where T : struct, Enum => value is { } v ? FlagNames(v) : new();

    /// <summary>The names of the flags set, in bit order; a bit with no name prints as its hex value.</summary>
    internal static List<string> FlagNames<T>(T value) where T : struct, Enum
    {
        var bits = Bits(value);
        var names = new List<string>();
        foreach (var f in Enum.GetValues<T>())
        {
            var b = Bits(f);
            if (b != 0 && (b & (b - 1)) == 0 && (bits & b) == b) { names.Add(f.ToString()); bits &= ~b; }
        }
        for (var b = 1UL; bits != 0 && b != 0; b <<= 1)
            if ((bits & b) != 0) { names.Add($"0x{b:X}"); bits &= ~b; }
        return names;
    }

    /// <summary>A flags value's bits at the enum's own width (code review 0.30.0: Mutagen's int-backed flags are negative
    /// when bit 31 is set, which Convert.ToUInt64 refuses).</summary>
    static ulong Bits<T>(T value) where T : struct, Enum
    {
        var size = System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
        var raw = Type.GetTypeCode(Enum.GetUnderlyingType(typeof(T))) is TypeCode.UInt64
            ? Convert.ToUInt64(value, CultureInfo.InvariantCulture)
            : unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture));
        return size >= 8 ? raw : raw & ((1UL << (size * 8)) - 1);
    }

    static string Flags(List<string> f) => f.Count == 0 ? "" : $" [{string.Join(", ", f)}]";
    // 0.31.0 (0.30.0 review leftover): Text's "(unreadable: X)" marker is printed bare, not in quotes like real text
    static string Quote(string s) => IsUnreadableMark(s) ? s : "\"" + s + "\"";
    static bool IsUnreadableMark(string s) =>
        s.StartsWith("(unreadable: ", StringComparison.Ordinal) && s.EndsWith(')') && s[13..^1].All(char.IsAsciiLetter) && s.Length > 14;

    /// <summary>The text view, indented under the record's heading.</summary>
    public static List<string> Lines(QuestStagesInfo info)
    {
        var overrides = string.Join(", ", info.Overrides);
        var lines = new List<string>
        {
            // 0.31.1 (Round 5 C1): name the copy the stages were read from when the partial winner doesn't hold them
            info.StagesFrom == "" || info.StagesFrom == info.Source && !(info.WinnerPartial && info.Stages.Count == 0)
                ? $"  stages: {info.Stages.Count} (from the winning copy in {info.Source}" + (info.Overrides.Count > 0 ? $", which overrides {overrides})" : ")")
                : info.StagesFrom != info.Source
                    ? $"  stages: {info.Stages.Count} (from {info.StagesFrom}: the winning copy in {info.Source} is a partial form that holds no stages; " +
                      $"{info.Source} overrides {overrides})"
                    : $"  stages: 0 (the winning copy in {info.Source} is a partial form that holds no stages, and " +
                      (info.Overrides.Count > 0 ? $"the copies it overrides ({overrides}) are partial forms too)" : "no full copy of the quest is loaded)"),
        };
        // the script data came from another copy than the stages (a partial winner that holds only script data)
        if (info.ScriptsFrom is { } sf && info.StagesFrom != "" && sf != info.StagesFrom)
            lines.Add($"  stage fragments: from the script data in {sf}{(sf == info.Source ? " (the winning copy)" : "")}");
        var objectives = info.Objectives.Select(o => o.Index).ToHashSet();
        foreach (var s in info.Stages)
        {
            lines.Add($"    stage {s.Index}{Flags(s.Flags)}");
            if (s.LogEntries.Count == 0) lines.Add("      (no log entries)");
            foreach (var e in s.LogEntries)
            {
                lines.Add($"      log entry {e.Number}{Flags(e.Flags)}: {(e.Text != null ? Quote(e.Text) : "(no text)")}");
                if (e.Note != null) lines.Add($"        note: {Quote(e.Note)}");
                foreach (var c in e.Conditions) lines.Add($"        condition: {c}");
                if (e.Fragment is { } f) FragmentLines(lines, $"fragment {f.Script}.{f.Function}", f, objectives, "        ");
            }
            foreach (var f in s.OtherFragments)
                FragmentLines(lines, $"fragment {f.Script}.{f.Function} " +
                    (s.LogEntries.Any(e => e.Number == f.LogEntry)
                        ? $"(a second fragment for log entry {f.LogEntry})"   // code review 0.30.0: the entry exists
                        : $"(for log entry {f.LogEntry}, which stage {s.Index} doesn't have)"), f, objectives, "      ");
        }
        lines.Add($"  objectives: {info.Objectives.Count}" +
            (info.ObjectivesFrom != "" && info.ObjectivesFrom != info.Source ? $" (from {info.ObjectivesFrom}: the winning copy holds no objectives)" : ""));
        foreach (var o in info.Objectives)
        {
            lines.Add($"    objective {o.Index}{Flags(o.Flags)}: {(o.Text != null ? Quote(o.Text) : "(no text)")}");
            foreach (var t in o.Targets)
            {
                lines.Add($"      target: alias {t.AliasId}{Flags(t.Flags)}{(t.Keyword != null ? $", keyword {t.Keyword}" : "")}");
                foreach (var c in t.Conditions) lines.Add($"        condition: {c}");
            }
            foreach (var b in o.SetBy) lines.Add($"      changed by stage {b.Stage} (log entry {b.LogEntry}): {Verb(b.Call, b.Value)} it");
        }
        return lines;
    }

    static JsonArray Strings(IEnumerable<string> s) => new(s.Select(x => (JsonNode)x).ToArray());

    static JsonObject FragmentJson(FragmentInfo f) => new()
    {
        ["script"] = f.Script,
        ["function"] = f.Function,
        ["logEntry"] = f.LogEntry,
        ["problem"] = f.Problem,
        ["setsStages"] = new JsonArray(f.SetsStages.Select(s => (JsonNode)new JsonObject { ["quest"] = s.Quest, ["stage"] = s.Stage }).ToArray()),
        ["objectiveCalls"] = new JsonArray(f.ObjectiveCalls.Select(c => (JsonNode)new JsonObject
        {
            ["call"] = c.Call, ["quest"] = c.Quest, ["objective"] = c.Objective, ["value"] = c.Value,
        }).ToArray()),
        ["unread"] = Strings(f.Unread),
        ["otherCalls"] = Strings(f.OtherCalls),
    };

    /// <summary>The JSON view ("stages" key of the match).</summary>
    public static JsonObject Json(QuestStagesInfo info) => new()
    {
        ["source"] = info.Source,
        ["overrides"] = Strings(info.Overrides),
        // 0.31.1 (Round 5 C1): where each part was read from when the winner is a partial form
        ["winnerPartial"] = info.WinnerPartial,
        ["stagesFrom"] = info.StagesFrom,
        ["objectivesFrom"] = info.ObjectivesFrom,
        ["scriptsFrom"] = info.ScriptsFrom,
        ["stages"] = new JsonArray(info.Stages.Select(s => (JsonNode)new JsonObject
        {
            ["index"] = s.Index,
            ["flags"] = Strings(s.Flags),
            ["logEntries"] = new JsonArray(s.LogEntries.Select(e => (JsonNode)new JsonObject
            {
                ["number"] = e.Number,
                ["flags"] = Strings(e.Flags),
                ["text"] = e.Text,
                ["note"] = e.Note,
                ["conditions"] = Strings(e.Conditions),
                ["fragment"] = e.Fragment != null ? FragmentJson(e.Fragment) : null,
            }).ToArray()),
            ["otherFragments"] = new JsonArray(s.OtherFragments.Select(f => (JsonNode)FragmentJson(f)).ToArray()),
        }).ToArray()),
        ["objectives"] = new JsonArray(info.Objectives.Select(o => (JsonNode)new JsonObject
        {
            ["index"] = o.Index,
            ["flags"] = Strings(o.Flags),
            ["text"] = o.Text,
            ["targets"] = new JsonArray(o.Targets.Select(t => (JsonNode)new JsonObject
            {
                ["alias"] = t.AliasId,
                ["flags"] = Strings(t.Flags),
                ["keyword"] = t.Keyword,
                ["conditions"] = Strings(t.Conditions),
            }).ToArray()),
            ["setBy"] = new JsonArray(o.SetBy.Select(b => (JsonNode)new JsonObject
            {
                ["stage"] = b.Stage, ["logEntry"] = b.LogEntry, ["call"] = b.Call, ["value"] = b.Value,
            }).ToArray()),
        }).ToArray()),
    };
}
