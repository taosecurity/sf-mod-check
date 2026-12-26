// What a quest's stage fragments do beyond the quest's own stages and objectives (find --stage-effects): quests started,
// stopped or completed, scenes started or stopped, things moved, enabled or disabled, globals and actor values set, items
// added or removed, other quests' stages and objectives, and every other call that isn't a plain read. Each call names its
// target through the script property the record fills, and says whether it always runs. The combined list is what a run
// that skips the chosen stages misses.
//
// FindStages.Build finds the stages, the fragments and the copy each comes from. The calls are read from the compiled
// script's call list through Pex.cs: names, targets and constants only, never the condition of an if or any other code.
// A call of a function of the quest's own scripts is followed one level. A target the code works out while the game runs
// (a function's result, an array's element) is shown as written, never resolved.
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using static SfModCheck.FindStages;   // Writes, JumpForgets

namespace SfModCheck;

/// <summary>What to read. Copies: every copy of the quest in load order (the last one wins). Link: a link as
/// "EditorID [FormKey]", given the record type to look it up as. Scripts: finds a compiled script by name (QuestStages.ScriptSource.Get), or null when scripts
/// can't be looked up. Ranges: the stages to read, first and last included (StageEffects.ParseStages); null reads all.</summary>
public sealed record StageEffectsSettings(IReadOnlyList<(PluginInfo Plugin, IMajorRecordGetter Rec)> Copies, Func<IFormLinkGetter, string> Link,
    Func<string, (PexFile? Pex, string? Problem)>? Scripts = null, IReadOnlyList<(int From, int To)>? Ranges = null);

/// <summary>What an effect is about, in the order the lists show them.</summary>
public enum EffectKind { Quest, Scene, OtherStage, OtherObjective, Move, Enable, Global, ActorValue, Item, Other, OwnStage }

/// <summary>Whether the call runs whenever the stage's fragment is due: always, only on one side of an if (or when an
/// earlier return or the log entry's conditions let it), in a loop, or not known. A later value wins over an earlier
/// one when two apply.</summary>
public enum EffectWhen { Always, OnlyIf, Loop, CantTell }

/// <summary>One thing a stage does. Action: the call as written, with the records its arguments name. Target: what it
/// runs on, as written (null for a call on no object). Record: what the record fills the target's property with.
/// Property: that property's name. Direct: the target is the property itself, not something worked out from it.
/// Via: the followed function the call is in, or the log entry flag it comes from. Note: what isn't known. OwnStage:
/// the stage number an OwnStage effect sets, when it is a constant.</summary>
public sealed record StageEffect(EffectKind Kind, string Action, string? Target, string? Record, string? Property, bool Direct,
    EffectWhen When, string? Via, string? Note, int? OwnStage = null)
{
    /// <summary>The effect in words, without When.</summary>
    public string Text()
    {
        var on = Target == null ? ""
            : Record == null ? $" on {Target}"
            : Direct ? $" on {Record}" + (Property != null ? $" (property {Property})" : "")
            : $" on {Target} ({Property} is {Record})";
        return Action + on + (Via != null ? $", in {Via}" : "") + (Note != null ? $" ({Note})" : "");
    }
}

/// <summary>One stage that was read. Conditions: the log entries that have conditions and a fragment or flag.
/// Fragments: how many it has. Followed: the functions followed one level. OwnObjectiveCalls: calls on this quest's
/// objectives, which find --stages lists. Problems: the fragments that couldn't be read.</summary>
public sealed class StageEffectsStage
{
    public required int Index;
    public int Fragments, OwnObjectiveCalls;
    public List<int> ConditionedEntries = new();
    public List<StageEffect> Effects = new();
    public List<string> Followed = new();
    public List<string> Problems = new();
}

/// <summary>One line of the combined list: an effect and the stages that have it.</summary>
public sealed record CombinedEffect(EffectKind Kind, string Text, List<(int Stage, EffectWhen When)> Stages);

public sealed class StageEffectsResult
{
    public required QuestStagesInfo Quest;
    /// <summary>The chosen stages, or null for all.</summary>
    public IReadOnlyList<(int From, int To)>? Ranges;
    public List<StageEffectsStage> Stages = new();
    /// <summary>The chosen numbers and ranges that match no stage of the quest.</summary>
    public List<string> NoSuchStage = new();
    public List<CombinedEffect> Combined = new();
    /// <summary>Fragments that couldn't be read, so what they do isn't in the lists.</summary>
    public int NotRead => Stages.Sum(s => s.Problems.Count);
    /// <summary>What a skipping run misses: every effect except this quest's own stages that are among the stages read.</summary>
    public int EffectCount => Combined.Count;
}

public static class StageEffects
{
    const StringComparison NoCase = StringComparison.OrdinalIgnoreCase;

    /// <summary>Reads "10-200,300" as ranges, first and last included. Null with an error text when it isn't one.</summary>
    public static List<(int From, int To)>? ParseStages(string text, out string? error)
    {
        var list = new List<(int, int)>();
        error = null;
        foreach (var part in text.Split(','))
        {
            var ends = part.Trim().Split('-');
            int to = 0;
            if (ends.Length > 2 || !Number(ends[0], out var from) || ends.Length == 2 && !Number(ends[1], out to))
            {
                error = $"\"{SafeText.OneLine(part.Trim())}\" isn't a stage number or a range; write stages as 10, 10-200 or 10-200,300";
                return null;
            }
            if (ends.Length == 1) to = from;
            if (to < from) { error = $"the range {from}-{to} runs backwards; write {to}-{from}"; return null; }
            list.Add((from, to));
        }
        return list;

        static bool Number(string s, out int n) =>
            int.TryParse(s.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out n) && n <= ushort.MaxValue;
    }

    static string RangeText((int From, int To) r) => r.From == r.To ? $"{r.From}" : $"{r.From}-{r.To}";

    public static StageEffectsResult Build(StageEffectsSettings s)
    {
        var info = FindStages.Build(s.Copies, s.Link, s.Scripts);
        var res = new StageEffectsResult { Quest = info, Ranges = s.Ranges };
        bool Chosen(int stage) => s.Ranges == null || s.Ranges.Any(r => stage >= r.From && stage <= r.To);
        if (s.Ranges != null)
            res.NoSuchStage.AddRange(s.Ranges.Where(r => !info.Stages.Any(st => st.Index >= r.From && st.Index <= r.To)).Select(RangeText));
        var reader = new Reader(s, info);
        foreach (var st in info.Stages.Where(x => Chosen(x.Index)).OrderBy(x => x.Index))
        {
            var stage = new StageEffectsStage { Index = st.Index };
            foreach (var e in st.LogEntries)
            {
                var when = e.Conditions.Count > 0 ? EffectWhen.OnlyIf : EffectWhen.Always;
                var flags = e.Flags.Where(f => f is "CompleteQuest" or "FailQuest").ToList();
                foreach (var f in flags)
                    stage.Effects.Add(new(EffectKind.Quest, f == "CompleteQuest" ? "completes the quest" : "fails the quest", null, null, null, false,
                        when, $"log entry {e.Number}'s {f} flag", null));
                if (e.Fragment != null) reader.Read(e.Fragment, stage, when);
                if (e.Conditions.Count > 0 && (flags.Count > 0 || e.Fragment != null)) stage.ConditionedEntries.Add(e.Number);
            }
            // a fragment that no log entry claims: whether the game runs it isn't known
            foreach (var f in st.OtherFragments) reader.Read(f, stage, EffectWhen.CantTell);
            res.Stages.Add(stage);
            Log.Write($"stage effects: stage {st.Index}: {stage.Fragments} fragment(s), {stage.Effects.Count} effect(s), " +
                      $"{stage.Followed.Count} function(s) followed, {stage.Problems.Count} not read");
        }
        var read = res.Stages.Select(x => x.Index).ToHashSet();
        res.Combined = res.Stages
            .SelectMany(x => x.Effects.Select(e => (Stage: x.Index, E: e)))
            // a stage set inside the stages read is listed there itself; one outside them is something the run misses
            .Where(x => x.E.OwnStage is not { } n || !read.Contains(n))
            .GroupBy(x => (x.E.Kind, Text: x.E.Text()))
            .Select(g => new CombinedEffect(g.Key.Kind, g.Key.Text,
                g.GroupBy(x => x.Stage).Select(b => (b.Key, b.Min(x => x.E.When))).ToList()))
            .OrderBy(c => c.Kind).ToList();   // a stable sort: stage order within a kind
        return res;
    }

    // ---- reading one fragment ----

    /// <summary>What a variable or an argument holds. Text: as written. Self: this quest, seen as a script of type Type.
    /// Prop, Record: the script property it starts from and what the record fills it with; Direct: it is that property.
    /// Const: a number, when the code holds it as a constant. Kept: an array or struct that a script or a property holds,
    /// so a change to it outlives the function.</summary>
    sealed record Val(string Text, string? Type = null, bool Self = false, string? Prop = null, string? Record = null, bool Direct = false,
        string? Note = null, int? Const = null, bool Kept = false);

    sealed class Reader
    {
        readonly Func<IFormLinkGetter, string> link;
        readonly Func<string, (PexFile? Pex, string? Problem)> scripts;
        readonly IQuestGetter? quest;
        readonly IQuestAdapterGetter? data;   // the quest's script data, without the values of a partial copy that the game doesn't use (0.38.0)
        readonly IReadOnlyList<IQuestGetter> copies;
        readonly Dictionary<PexObject, HashSet<string>> written = new();

        public Reader(StageEffectsSettings s, QuestStagesInfo info)
        {
            link = s.Link;
            scripts = s.Scripts ?? (_ => (null, "scripts weren't looked up"));
            copies = s.Copies.Select(c => c.Rec).OfType<IQuestGetter>().ToList();
            quest = s.Copies.Where(c => c.Plugin.FileName == info.ScriptsFrom).Select(c => c.Rec).OfType<IQuestGetter>().LastOrDefault();
            var all = s.Copies.Select(c => c.Rec).ToList();
            data = quest != null && Conflict.PartialQuest.Of(s.Copies, Conflict.PartialQuest.Say) is { } used ? used.Used(all.FindLastIndex(c => ReferenceEquals(c, quest))) : quest?.VirtualMachineAdapter;
        }

        public void Read(FragmentInfo f, StageEffectsStage stage, EffectWhen when)
        {
            stage.Fragments++;
            var name = $"{f.Script}.{f.Function}";
            if (f.Problem != null) { stage.Problems.Add($"{name}: {f.Problem}"); return; }
            var (pex, problem) = scripts(f.Script);
            var found = pex?.Objects.SelectMany(o => o.Functions().Select(fn => (Obj: o, Fn: fn)))
                .FirstOrDefault(x => !x.Fn.IsPropertyAccessor && x.Fn.Name.Equals(f.Function, NoCase));
            if (found is not { Fn: not null } at) { stage.Problems.Add($"{name}: {problem ?? "the function wasn't found"}"); return; }
            Function(at.Obj, at.Fn, null, stage, when, null, at.Obj.Name);
        }

        /// <summary>Lists what a function does. args: the values it is called with (null for a fragment). via: its name
        /// when it is one a fragment calls; a function it calls in turn isn't followed. selfType: the script it runs as
        /// (a child of obj's script when the function is inherited).</summary>
        void Function(PexObject obj, PexFunction func, List<Val>? args, StageEffectsStage stage, EffectWhen outer, string? via, string selfType)
        {
            var code = func.Code;
            var whens = Whens(code);
            var forgetAt = JumpForgets(code);
            var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // a script reads the hidden variables of the properties it inherits by name
            var lineage = Chain(obj.Parent).Scripts.Prepend(obj).ToList();
            foreach (var v in lineage.SelectMany(o => o.Variables)) types.TryAdd(v.Name, v.Type);
            var locals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in func.Params.Concat(func.Locals)) { types[v.Name] = v.Type; locals.Add(v.Name); }
            var origin = new Dictionary<string, Val>(StringComparer.OrdinalIgnoreCase);
            for (var n = 0; args != null && n < func.Params.Count && n < args.Count; n++) origin[func.Params[n].Name] = args[n];

            string? TypeOf(string variable) => types.GetValueOrDefault(variable);
            Val Of(PexValue v)
            {
                if (!v.IsIdent) return new(SafeText.OneLine(v.ToString()), Const: v.Kind == PexValueKind.Int ? v.Int : null);
                if (v.Text.Equals("self", NoCase)) return new("self", selfType, Self: true);
                if (origin.TryGetValue(v.Text, out var o)) return o;
                if (PropertyBehind(lineage, v.Text) is { } prop) return Property(selfType, prop, prop.Name, prop.Type) with { Kept = true };
                return new(Shown(v.Text), TypeOf(v.Text), Kept: !locals.Contains(v.Text));
            }
            void Set(PexValue variable, Val v)
            {
                if (!variable.IsIdent) return;
                // the variable's own type says what may be called on it (kmyQuest: this quest as its script's type)
                origin[variable.Text] = v with { Type = TypeOf(variable.Text) ?? v.Type, Text = Cap(v.Text) };
            }
            void Add(EffectKind kind, string action, Val? on, EffectWhen when, string? note = null, int? ownStage = null)
            {
                note = on?.Note != null && note != null ? $"{on.Note}; {note}" : note ?? on?.Note;
                stage.Effects.Add(on is not { } t ? new(kind, action, null, null, null, false, when, via, note, ownStage)
                    : t.Self ? new(kind, action, "this quest", null, null, false, when, via, note, ownStage)
                    : new(kind, action, t.Text, t.Record, t.Record != null ? t.Prop : null, t.Direct, when, via, note, ownStage));
            }

            for (var k = 0; k < code.Count; k++)
            {
                var i = code[k];
                if (forgetAt.TryGetValue(k, out var lost))
                    foreach (var v in lost)
                        // a variable that more than one path writes holds a value one pass can't tell
                        origin[v] = PropertyBehind(lineage, v) is { } p ? new(SafeText.OneLine(p.Name), p.Type, Prop: SafeText.OneLine(p.Name), Note: $"the script changes property {SafeText.OneLine(p.Name)}", Kept: true)
                            : new(Shown(v), TypeOf(v), Kept: origin.TryGetValue(v, out var last) && last.Kept);
                if (whens[k] is not { } inner) { if (Writes(i) is { } dead) origin[dead] = new(Shown(dead), TypeOf(dead)); continue; }   // never runs
                var when = Max(outer, inner);
                switch (i.Name)
                {
                    case "assign" or "cast":
                        Set(i.Args[0], Of(i.Args[1]));
                        break;
                    case "propget":
                    {
                        var on = Of(i.Args[1]);
                        var name = i.Args[0].Text;
                        Set(i.Args[2], (on.Self && on.Type != null ? Property(on.Type, null, name, TypeOf(i.Args[2].Text))
                            : on with { Text = $"{on.Text}.{SafeText.OneLine(name)}", Direct = false, Const = null, Self = false }) with { Kept = true });
                        break;
                    }
                    case "propset":
                    {
                        var on = Of(i.Args[1]);
                        var action = $"{SafeText.OneLine(i.Args[0].Text)} = {Arg(Of(i.Args[2]))}";
                        if (on.Self) Add(EffectKind.Other, action, null, when, "a variable of the quest's script");
                        else Add(Chain(on.Type).Base is { } b && b.Equals("GlobalVariable", NoCase) ? EffectKind.Global : EffectKind.Other, action, on, when);
                        break;
                    }
                    case "array_getelement":
                    {
                        var array = Of(i.Args[1]);
                        Set(i.Args[0], new($"{array.Text}[{Arg(Of(i.Args[2]))}]", Kept: array.Kept));
                        break;
                    }
                    case "struct_get":
                    {
                        var on = Of(i.Args[1]);
                        Set(i.Args[0], new($"{on.Text}.{SafeText.OneLine(i.Args[2].Text)}", Kept: on.Kept));
                        break;
                    }
                    case "array_setelement" or "array_add" or "array_insert" or "array_remove" or "array_removelast" or "array_clear" or "struct_set":
                        // one that only this function holds is gone when it ends
                        if (Of(i.Args[0]) is { Kept: true } held)
                            Add(EffectKind.Other, i.Name == "struct_set" ? $"{SafeText.OneLine(i.Args[1].Text)} = {Arg(Of(i.Args[2]))}" : "changes the array", held, when);
                        break;
                    case "callmethod":
                    {
                        var on = Of(i.Args[1]);
                        var values = i.Extra.Select(Of).ToList();
                        Method(i.Args[0].Text, on, values, when);
                        var fn = i.Args[0].Text;
                        Set(i.Args[2], on.Self && fn.Equals("GetOwningQuest", NoCase) ? on
                            : new(Written(on.Text + ".", fn, values), Prop: on.Prop, Record: on.Record, Note: on.Note));
                        break;
                    }
                    case "callstatic":
                    {
                        var (type, fn) = (i.Args[0].Text, i.Args[1].Text);
                        var values = i.Extra.Select(Of).ToList();
                        var written = Written(type + ".", fn, values);
                        if (type.Equals(obj.Name, NoCase)) Follow(type, fn, values, when);
                        else if (ToolTypes.Contains(type) ? ToolEffects.Contains(fn) : !(EngineTypes.Contains(type) && IsRead(fn)))
                            Add(EffectKind.Other, written, null, when, EngineTypes.Contains(type) ? null : "a function of another script, not followed");
                        Set(i.Args[2], new(written));
                        break;
                    }
                    case "callparent":
                    {
                        var values = i.Extra.Select(Of).ToList();
                        var written = Written("Parent.", i.Args[0].Text, values);
                        if (!IsRead(i.Args[0].Text) || Find(Chain(obj.Parent).Scripts, i.Args[0].Text).Count > 0) Add(EffectKind.Other, written, null, when, "the parent script's function, not followed");
                        Set(i.Args[1], new(written));
                        break;
                    }
                    default:
                        if (Writes(i) is { } w) origin[w] = new(WorkedOut, TypeOf(w));
                        break;
                }
                // whatever the instruction, a result written into a variable of the script itself outlives the function
                if (Writes(i) is { } kept && !locals.Contains(kept) && types.ContainsKey(kept))
                    Add(EffectKind.Other, $"{Shown(kept)} = {Arg(origin[kept])}", null, when, "a variable of the quest's script");
            }

            void Method(string fn, Val on, List<Val> values, EffectWhen when)
            {
                var (chain, engine, problem) = Chain(on.Self ? RunsAs(on.Type) : on.Type);
                // the quest runs its own function of that name, or the engine's
                if (on.Self && on.Type != null && Find(chain, fn).Count > 0) { Follow(on.Type, fn, values, when); return; }
                if (on.Self) engine ??= "Quest";
                var written = Written("", fn, values);
                if (engine == null || Find(chain, fn).Count > 0)
                {
                    Add(EffectKind.Other, written, on, when, Find(chain, fn).Count > 0 ? "a function of another script, not followed"
                        : on.Type == null ? "what it runs on can't be told" : $"what a {SafeText.OneLine(on.Type)} is can't be told: {problem}");
                    return;
                }
                if (on.Self)
                {
                    if (fn.Equals("SetStage", NoCase) || fn.Equals("SetStageNoWait", NoCase))
                    {
                        var n = values.Count > 0 ? values[0].Const : null;
                        Add(EffectKind.OwnStage, n != null ? $"sets this quest's stage {n}" : written, null, when,
                            n != null ? null : "a stage of this quest, worked out while the game runs", n);
                        return;
                    }
                    if (fn.StartsWith("SetObjective", NoCase)) { stage.OwnObjectiveCalls++; return; }
                    // a function neither the quest's scripts nor the known engine calls explain, with a script unread
                    if (problem != null && Classify("Quest", fn) == EffectKind.Other && !IsRead(fn))
                    {
                        Add(EffectKind.Other, written, on, when, $"what it does can't be told: {problem}");
                        return;
                    }
                }
                if (Classify(engine, fn) is { } kind) Add(kind, written, on, when);
            }

            void Follow(string type, string fn, List<Val> values, EffectWhen when)
            {
                var name = $"{SafeText.OneLine(type)}.{SafeText.OneLine(fn)}";
                var runsAs = RunsAs(type)!;
                var at = Find(Chain(runsAs).Scripts, fn);
                if (at.Count == 1) name = $"{SafeText.OneLine(at[0].Obj.Name)}.{SafeText.OneLine(fn)}";
                if (via != null || at.Count != 1)
                {
                    Add(EffectKind.Other, Written("", fn, values), new("self", type, Self: true), when,
                        via != null ? "a second function down, not followed"
                        : at.Count == 0 ? "not followed: the function wasn't found" : "not followed: the script has one version per state");
                    return;
                }
                if (!stage.Followed.Contains(name)) stage.Followed.Add(name);
                Function(at[0].Obj, at[0].Fn, values, stage, when, name, runsAs);
            }
        }

        // ---- names and types ----

        /// <summary>A property of one of this quest's scripts, with what the record fills it with. prop: the property
        /// when it is at hand.</summary>
        Val Property(string scriptType, PexProperty? prop, string name, string? type)
        {
            var shown = SafeText.OneLine(name);
            var chain = Chain(scriptType).Scripts;
            type = prop?.Type ?? chain.SelectMany(o => o.Properties).FirstOrDefault(p => p.Name.Equals(name, NoCase))?.Type ?? type;
            var changed = chain.Any(o => WrittenIn(o).Contains(name)) || MainScript() is { } main && WrittenIn(main).Contains(name)
                ? $"the script changes property {shown}" : null;
            var entry = Entry(scriptType);
            if (entry == null) return new(shown, type, Prop: shown, Note: changed ?? $"the record attaches no script {SafeText.OneLine(scriptType)}");
            var filled = entry.Properties.FirstOrDefault(p => p.Name.Equals(name, NoCase));
            if (filled is IScriptObjectPropertyGetter op && !op.Object.IsNull)
            {
                var self = quest != null && op.Object.FormKey == quest.FormKey;
                if (self && op.Alias < 0 && changed == null) return new(shown, type, Self: true);
                var record = op.Alias < 0 ? link(Typed(op.Object, Chain(type).Base))
                    : $"alias {op.Alias}" + (self ? AliasName(op.Alias) is { } an ? $" {an}" : "" : $" of {link(new FormLink<IQuestGetter>(op.Object.FormKey))}");
                return new(shown, type, Prop: shown, Record: record, Direct: true, Note: changed);
            }
            return new(shown, type, Prop: shown, Note: changed ?? (filled == null || filled is IScriptObjectPropertyGetter ? $"the record doesn't fill property {shown}" : null));
        }

        /// <summary>The record's entry for a script of the type: the entry itself, or one whose script extends it.</summary>
        IScriptEntryGetter? Entry(string type)
        {
            if (data is not { } vm) return null;
            var all = vm.Scripts.ToList();
            if (vm.Script is { } main) all.Insert(0, main);
            bool Is(string? n) => n != null && n.Trim().Equals(type, NoCase);
            return all.FirstOrDefault(e => Is(e.Name)) ??
                all.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.Name) && Chain(e.Name.Trim()).Scripts.Any(o => Is(o.Name)));
        }

        /// <summary>The script on the quest that a call on it as this type reaches: a child script's own version of a
        /// function runs, not its parent's. The type itself when the record attaches none.</summary>
        string? RunsAs(string? type) => type == null ? null : Entry(type)?.Name?.Trim() ?? type;

        PexObject? MainScript() => quest?.VirtualMachineAdapter?.Script?.Name?.Trim() is { Length: > 0 } n ? Chain(n).Scripts.FirstOrDefault() : null;

        /// <summary>The properties a script's own code sets anywhere.</summary>
        HashSet<string> WrittenIn(PexObject o)
        {
            if (written.TryGetValue(o, out var set)) return set;
            set = new(StringComparer.OrdinalIgnoreCase);
            foreach (var i in o.Functions().SelectMany(f => f.Code))
                if (i.Name == "propset") set.Add(i.Args[0].Text);
                else if (Writes(i) is { } w && w.StartsWith("::", StringComparison.Ordinal) && w.EndsWith("_var", NoCase) && w.Length > 6) set.Add(w[2..^4]);
            return written[o] = set;
        }

        string? AliasName(int id)
        {
            foreach (var q in copies.Reverse())
                foreach (var a in q.Aliases ?? [])
                {
                    var (n, name) = a switch
                    {
                        IQuestReferenceAliasGetter r => ((long)r.ID, r.Name),
                        IQuestLocationAliasGetter l => (l.ID, l.Name),
                        IQuestCollectionAliasGetter { Collection.Count: > 0 } c => (c.Collection[0].ID ?? -1L, c.Collection[0].ReferenceAlias?.Name),
                        _ => (-1L, null),
                    };
                    if (n == id && !string.IsNullOrEmpty(name)) return SafeText.OneLine(name);
                }
            return null;
        }

        /// <summary>A type's scripts, itself first, up to the engine type they extend. Base is null, with the reason,
        /// when a script on the way can't be read.</summary>
        (List<PexObject> Scripts, string? Base, string? Problem) Chain(string? type)
        {
            var list = new List<PexObject>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (!string.IsNullOrWhiteSpace(type) && seen.Add(type))
            {
                if (EngineTypes.Contains(type)) return (list, type, null);
                var (pex, problem) = scripts(type);
                if (pex?.Objects.FirstOrDefault(o => o.Name.Equals(type, NoCase)) is not { } obj)
                    return (list, null, $"the script {SafeText.OneLine(type)} was {(problem is null || problem.StartsWith("not found", StringComparison.Ordinal) ? "not found" : $"not read ({SafeText.OneLine(problem)})")}");
                list.Add(obj);
                type = obj.Parent;
            }
            return (list, null, "its scripts name no type of the game's");
        }

        /// <summary>The nearest script's function of that name: one per state that has it.</summary>
        static List<(PexObject Obj, PexFunction Fn)> Find(List<PexObject> chain, string fn) =>
            chain.Select(o => o.Functions().Where(f => !f.IsPropertyAccessor && !f.IsNative && f.Name.Equals(fn, NoCase)).Select(f => (o, f)).ToList())
                .FirstOrDefault(l => l.Count > 0) ?? [];
    }

    static PexProperty? PropertyBehind(List<PexObject> scripts, string variable) =>
        variable.StartsWith("::", StringComparison.Ordinal) ? scripts.SelectMany(o => o.Properties).FirstOrDefault(p => variable.Equals(p.AutoVar, NoCase)) : null;

    static EffectWhen Max(EffectWhen a, EffectWhen b) => a > b ? a : b;

    /// <summary>A variable from the code as a reader sees it: a property's hidden variable "::X_var" as X, and the
    /// compiler's own temporary variables in words.</summary>
    static string Shown(string v) =>
        !v.StartsWith("::", StringComparison.Ordinal) ? SafeText.OneLine(v)
        : v.EndsWith("_var", NoCase) && v.Length > 6 ? SafeText.OneLine(v[2..^4])
        : WorkedOut;

    const string WorkedOut = "(worked out while the game runs)";

    /// <summary>A value as an argument: the record behind a property, else as written.</summary>
    static string Arg(Val v) => v.Self ? "this quest" : v.Direct && v.Record != null ? v.Record : v.Text;

    static string Written(string head, string fn, List<Val> values) =>
        $"{SafeText.OneLine(head)}{SafeText.OneLine(fn)}({string.Join(", ", values.Select(Arg))})";

    const int MaxText = 300;
    /// <summary>Calls nested in calls repeat their text, so it is cut, with "...".</summary>
    static string Cap(string s) => s.Length <= MaxText ? s : s[..MaxText] + "...";

    /// <summary>The link as the record type the property's script type holds: a script property's own link names no
    /// record type, and a name can only be looked up for one.</summary>
    static IFormLinkGetter Typed(IFormLinkGetter l, string? type) => type?.ToLowerInvariant() switch
    {
        "quest" => new FormLink<IQuestGetter>(l.FormKey),
        "scene" => new FormLink<ISceneGetter>(l.FormKey),
        "globalvariable" => new FormLink<IGlobalGetter>(l.FormKey),
        "objectreference" => new FormLink<IPlacedObjectGetter>(l.FormKey),
        "actor" => new FormLink<IPlacedNpcGetter>(l.FormKey),
        "actorvalue" => new FormLink<IActorValueInformationGetter>(l.FormKey),
        "actorbase" => new FormLink<INpcGetter>(l.FormKey),
        "faction" => new FormLink<IFactionGetter>(l.FormKey),
        "keyword" => new FormLink<IKeywordGetter>(l.FormKey),
        "perk" => new FormLink<IPerkGetter>(l.FormKey),
        "spell" => new FormLink<ISpellGetter>(l.FormKey),
        "message" => new FormLink<IMessageGetter>(l.FormKey),
        "formlist" => new FormLink<IFormListGetter>(l.FormKey),
        "location" => new FormLink<ILocationGetter>(l.FormKey),
        "miscobject" => new FormLink<IMiscItemGetter>(l.FormKey),
        "weapon" => new FormLink<IWeaponGetter>(l.FormKey),
        "armor" => new FormLink<IArmorGetter>(l.FormKey),
        "ammo" => new FormLink<IAmmunitionGetter>(l.FormKey),
        "potion" => new FormLink<IIngestibleGetter>(l.FormKey),
        "book" => new FormLink<IBookGetter>(l.FormKey),
        "key" => new FormLink<IKeyGetter>(l.FormKey),
        "leveleditem" => new FormLink<ILeveledItemGetter>(l.FormKey),
        "outfit" => new FormLink<IOutfitGetter>(l.FormKey),
        "activator" => new FormLink<IActivatorGetter>(l.FormKey),
        "package" => new FormLink<IPackageGetter>(l.FormKey),
        "musictype" => new FormLink<IMusicTypeGetter>(l.FormKey),
        "topic" => new FormLink<IDialogTopicGetter>(l.FormKey),
        _ => l,
    };

    // ---- what a call is ----

    /// <summary>The game's own script types that stage fragments call.</summary>
    static readonly HashSet<string> EngineTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ScriptObject", "Form", "Quest", "Scene", "ObjectReference", "Actor", "SpaceshipReference", "Alias", "ReferenceAlias", "RefCollectionAlias",
        "LocationAlias", "GlobalVariable", "ActorValue", "ActorBase", "Location", "Faction", "Keyword", "FormList", "Message", "Cell", "WorldSpace",
        "Planet", "Weather", "Topic", "TopicInfo", "Package", "Perk", "Spell", "Potion", "MagicEffect", "ActiveMagicEffect", "Weapon", "Armor", "Ammo",
        "MiscObject", "Book", "Key", "Activator", "Container", "Door", "Flora", "Furniture", "Light", "Static", "Terminal", "TerminalMenu",
        "LeveledItem", "LeveledActor", "LeveledSpaceshipBase", "SpaceshipBase", "ObjectMod", "ConstructibleObject", "Resource", "ResearchProject",
        "Challenge", "Curve", "EffectShader", "VisualEffect", "Explosion", "Hazard", "Projectile", "ImageSpaceModifier", "Idle", "Outfit", "Race",
        "Class", "VoiceType", "MusicType", "WwiseEvent", "SoundCategorySnapshot", "ReverbType", "CameraShot", "CombatStyle", "Component",
        "AffinityEvent", "ConditionForm", "LocationRefType", "EquipSlot", "ShaderParticleGeometry", "SpeechChallengeObject", "Enchantment", "Scroll",
        "Ingredient", "Action", "InputEnableLayer", "Game", "Debug", "Utility", "Math",
    };

    /// <summary>Types whose static functions only log, wait or calculate, apart from ToolEffects.</summary>
    static readonly HashSet<string> ToolTypes = new(StringComparer.OrdinalIgnoreCase) { "Debug", "Utility", "Math" };
    static readonly HashSet<string> ToolEffects = new(StringComparer.OrdinalIgnoreCase)
    {
        "CallGlobalFunction", "CallGlobalFunctionNoWait", "SetINIBool", "SetINIFloat", "SetINIInt", "SetINIString", "CenterOnCell",
        "CenterOnCellAndWait", "EnableAI", "EnableCollisions", "EnableDetection", "EnableMenus", "ExecuteConsole", "PlayerMoveToAndWait",
        "QuitGame", "SetGodMode",
    };

    static readonly HashSet<string> QuestCalls = new(StringComparer.OrdinalIgnoreCase)
        { "Start", "Stop", "Reset", "CompleteQuest", "SetActive", "CompleteAllObjectives", "FailAllObjectives" };
    static readonly HashSet<string> SceneCalls = new(StringComparer.OrdinalIgnoreCase) { "Start", "ForceStart", "Stop", "Pause" };
    static readonly HashSet<string> EnableCalls = new(StringComparer.OrdinalIgnoreCase)
    {
        "Enable", "EnableNoWait", "Disable", "DisableNoWait", "TryToEnable", "TryToEnableNoWait", "TryToDisable", "TryToDisableNoWait",
        "EnableWithGravJump", "DisableWithGravJump", "EnableAll", "EnableAllNoWait", "DisableAll", "DisableAllNoWait", "EnableLinkChain", "DisableLinkChain",
    };
    static readonly HashSet<string> ValueCalls = new(StringComparer.OrdinalIgnoreCase)
        { "SetValue", "ModValue", "RestoreValue", "DamageValue", "TryToSetValue", "TryToModValue", "TryToRestoreValue", "TryToDamageValue" };
    static readonly HashSet<string> References = new(StringComparer.OrdinalIgnoreCase)
        { "ObjectReference", "Actor", "SpaceshipReference", "ReferenceAlias", "RefCollectionAlias" };

    /// <summary>A name the game's scripts give functions that only read or wait: Get, Is, Has, Find, Count or Wait at its
    /// start, in any case (the compiler keeps the case the code was written in). Used for the game's own types only.</summary>
    static bool IsRead(string fn) => new[] { "Get", "Is", "Has", "Find", "Count", "Wait" }.Any(p => fn.StartsWith(p, NoCase));

    /// <summary>The kind of a call on one of the game's types, or null when it only reads.</summary>
    static EffectKind? Classify(string type, string fn)
    {
        if (type.Equals("Quest", NoCase))
        {
            if (QuestCalls.Contains(fn)) return EffectKind.Quest;
            if (fn.Equals("SetStage", NoCase) || fn.Equals("SetStageNoWait", NoCase)) return EffectKind.OtherStage;
            if (fn.StartsWith("SetObjective", NoCase)) return EffectKind.OtherObjective;
            if (fn.Equals("ModObjectiveGlobal", NoCase)) return EffectKind.Global;
        }
        else if (type.Equals("Scene", NoCase) && SceneCalls.Contains(fn)) return EffectKind.Scene;
        else if (type.Equals("GlobalVariable", NoCase) && (fn.StartsWith("SetValue", NoCase) || fn.StartsWith("Mod", NoCase))) return EffectKind.Global;
        else if (References.Contains(type))
        {
            if (EnableCalls.Contains(fn)) return EffectKind.Enable;
            if (fn.Contains("MoveTo", NoCase) || fn.StartsWith("MoveAllTo", NoCase) || fn.Equals("SetPosition", NoCase)) return EffectKind.Move;
            if (fn.EndsWith("Item", NoCase) || fn.EndsWith("Items", NoCase) || fn.StartsWith("AddAliasedItem", NoCase)) return IsRead(fn) ? null : EffectKind.Item;
        }
        if (ValueCalls.Contains(fn) && !type.Equals("GlobalVariable", NoCase)) return EffectKind.ActorValue;   // a location holds them too
        return IsRead(fn) ? null : EffectKind.Other;
    }

    // ---- the jumps ----

    /// <summary>Whether each instruction always runs; null for one no path reaches. A forward jump (an if, an else, the
    /// second half of an "and" or "or") may skip what it jumps over, and a return what follows it. A jump back is a
    /// loop when a jump inside it leads just past its end (a while); any other jump back can't be told.</summary>
    static EffectWhen?[] Whens(List<PexInstruction> code)
    {
        var when = new EffectWhen?[code.Count];
        var reached = new bool[code.Count];
        var todo = new Stack<int>();
        if (code.Count > 0) todo.Push(0);
        var badJump = false;
        while (todo.TryPop(out var k))
        {
            if (k >= code.Count || reached[k]) continue;
            reached[k] = true;
            var to = Jump(code, k);
            if (to is < 0 || to > code.Count) { badJump = true; to = null; }
            if (to is { } t) todo.Push(t);
            if (code[k].Name is not ("jmp" or "return")) todo.Push(k + 1);
        }
        for (var k = 0; k < code.Count; k++) if (reached[k]) when[k] = badJump ? EffectWhen.CantTell : EffectWhen.Always;
        void Mark(int from, int end, EffectWhen w)
        {
            for (var k = from; k < end; k++) if (when[k] is { } old) when[k] = Max(old, w);
        }
        var skippedTo = 0;      // everything before this index is already marked as skippable
        for (var k = 0; k < code.Count && !badJump; k++)
        {
            if (!reached[k]) continue;
            var end = code[k].Name == "return" ? code.Count : Jump(code, k) is { } t && t > k ? t : 0;
            if (end > skippedTo) { Mark(Math.Max(k + 1, skippedTo), end, EffectWhen.OnlyIf); skippedTo = end; }
        }
        for (var k = 0; k < code.Count && !badJump; k++)
            if (reached[k] && Jump(code, k) is { } back && back <= k)
            {
                var exit = Enumerable.Range(back, k - back).Where(x => code[x].Name == "jmpf" && Jump(code, x) == k + 1).Cast<int?>().FirstOrDefault();
                if (exit is { } x) Mark(x + 1, k, EffectWhen.Loop); else Mark(back, k + 1, EffectWhen.CantTell);
            }
        return when;
    }

    /// <summary>Where a jump leads (its offset counts from the jump itself), or null for any other instruction.</summary>
    static int? Jump(List<PexInstruction> code, int k)
    {
        var at = code[k].Name switch { "jmp" => 0, "jmpt" or "jmpf" => 1, _ => -1 };
        return at < 0 || code[k].Args[at].Kind != PexValueKind.Int ? null : k + code[k].Args[at].Int;
    }

    // ---- the reports ----

    static string Heading(EffectKind k) => k switch
    {
        EffectKind.Quest => "quests started, stopped or completed",
        EffectKind.Scene => "scenes started or stopped",
        EffectKind.OtherStage => "other quests' stages",
        EffectKind.OtherObjective => "other quests' objectives",
        EffectKind.Move => "things moved",
        EffectKind.Enable => "things enabled or disabled",
        EffectKind.Global => "globals set",
        EffectKind.ActorValue => "actor values set",
        EffectKind.Item => "items added, removed or equipped",
        EffectKind.OwnStage => "this quest's own stages",
        _ => "other calls",
    };

    static string WhenText(EffectWhen w) => w switch
    {
        EffectWhen.OnlyIf => "only if",
        EffectWhen.Loop => "in a loop: no times, once or more",
        EffectWhen.CantTell => "can't tell whether it always runs",
        _ => "",
    };

    static string Mark(EffectWhen w) => w == EffectWhen.Always ? "" : $" [{WhenText(w)}]";

    /// <summary>The text view, indented under the record's heading: each stage, then the combined list and what isn't
    /// in it.</summary>
    public static List<string> Lines(StageEffectsResult r)
    {
        var lines = new List<string>
        {
            $"  stage effects: {r.Stages.Count} of {r.Quest.Stages.Count} stage(s) read" +
            (r.Ranges != null ? $" (stages {string.Join(", ", r.Ranges.Select(RangeText))})" : "") +
            $", stages from {r.Quest.StagesFrom}, fragments from {r.Quest.ScriptsFrom ?? "no copy (the quest has no script data)"}",
        };
        foreach (var n in r.NoSuchStage) lines.Add($"    the quest has no stage {n}");
        foreach (var s in r.Stages)
        {
            lines.Add($"    stage {s.Index}" + (s.Fragments == 0 ? " (no fragment)" : ""));
            foreach (var n in s.ConditionedEntries) lines.Add($"      log entry {n} has conditions, so what it does is marked \"only if\" (--stages shows them)");
            foreach (var e in s.Effects.OrderBy(e => e.Kind)) lines.Add($"      {e.Text()}{Mark(e.When)}");
            foreach (var p in s.Problems) lines.Add($"      NOT READ: {p}");
            if (s.Followed.Count > 0) lines.Add($"      followed one level: {string.Join(", ", s.Followed)}");
            if (s.OwnObjectiveCalls > 0) lines.Add($"      not listed: {s.OwnObjectiveCalls} call(s) on this quest's own objectives");
            if (s.Fragments > 0 && s.Effects.Count == 0 && s.Problems.Count == 0 && s.OwnObjectiveCalls == 0) lines.Add("      nothing found");
        }
        lines.Add($"  a run that skips {(r.Ranges != null ? "these stages" : "every stage")} misses {r.EffectCount} effect(s)" +
                  (r.NotRead > 0 ? $", and what {r.NotRead} fragment(s) that couldn't be read do" : ""));
        foreach (var g in r.Combined.GroupBy(c => c.Kind))
        {
            lines.Add($"    {Heading(g.Key)}:");
            foreach (var c in g) lines.Add($"      {c.Text}: stage {string.Join(", ", c.Stages.Select(x => $"{x.Stage}{Mark(x.When)}"))}");
        }
        lines.Add("  not covered: what the quest's other scripts do when a stage is set (OnStageSet), and scenes, dialogue and packages that set or test a stage");
        return lines;
    }

    static string Name<T>(T v) where T : struct, Enum => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(v.ToString());
    static JsonArray Array(IEnumerable<JsonNode?> items) => new(items.ToArray());

    /// <summary>The JSON view ("stageEffects" key of the match).</summary>
    public static JsonObject Json(StageEffectsResult r) => new()
    {
        ["stagesFrom"] = r.Quest.StagesFrom,
        ["scriptsFrom"] = r.Quest.ScriptsFrom,
        ["stagesInQuest"] = r.Quest.Stages.Count,
        ["ranges"] = r.Ranges == null ? null : Array(r.Ranges.Select(x => (JsonNode?)new JsonObject { ["from"] = x.From, ["to"] = x.To })),
        ["noSuchStage"] = Array(r.NoSuchStage.Select(x => (JsonNode?)x)),
        ["notRead"] = r.NotRead,
        ["stages"] = Array(r.Stages.Select(s => (JsonNode?)new JsonObject
        {
            ["index"] = s.Index,
            ["fragments"] = s.Fragments,
            ["entriesWithConditions"] = Array(s.ConditionedEntries.Select(x => (JsonNode?)x)),
            ["effects"] = Array(s.Effects.Select(e => (JsonNode?)new JsonObject
            {
                ["kind"] = Name(e.Kind), ["action"] = e.Action, ["target"] = e.Target, ["record"] = e.Record, ["property"] = e.Property,
                ["direct"] = e.Direct, ["when"] = Name(e.When), ["via"] = e.Via, ["note"] = e.Note, ["ownStage"] = e.OwnStage,
            })),
            ["followed"] = Array(s.Followed.Select(x => (JsonNode?)x)),
            ["ownObjectiveCalls"] = s.OwnObjectiveCalls,
            ["problems"] = Array(s.Problems.Select(x => (JsonNode?)x)),
        })),
        ["combined"] = Array(r.Combined.Select(c => (JsonNode?)new JsonObject
        {
            ["kind"] = Name(c.Kind),
            ["text"] = c.Text,
            ["stages"] = Array(c.Stages.Select(x => (JsonNode?)new JsonObject { ["stage"] = x.Stage, ["when"] = Name(x.When) })),
        })),
    };
}
