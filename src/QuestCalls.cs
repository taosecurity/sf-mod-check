// What a mod does to quests it doesn't add (skips, 0.43.0): every SetStage, SetStageNoWait, Start, Stop and CompleteQuest
// in the scripts it ships or attaches, with the quest and the stage number each call gets.
//
// The quest and the number are followed through the script: local variables on every path (a variable that two paths fill
// holds both values), the script's own functions however many calls deep, CallFunction with a name written in the code,
// script properties as the record fills them, and GetFormFromFile. A call whose quest or number still can't be told is
// listed with the reason, never left out. Names, targets and constants only: no code is shown.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

/// <summary>A script on a record: its name, the record's entry (property values), what "self" is there (the record, or an
/// alias of it) and the quest the record belongs to, if any.</summary>
public sealed record ScriptOn(string Script, IScriptEntryGetter Entry, FormKey Record, int Alias, FormKey? Quest, string Where);

/// <summary>What a value turned out to be: a record (with an alias number for an alias of a quest), a number, a yes or no,
/// or nothing that can be told (Text says what it is in the script).</summary>
public sealed record Told(string Text, FormKey? Form = null, int Alias = -1, double? Number = null, bool? Bool = null);

/// <summary>One side of an if that has an else (or whose first side returns): At says where it is.</summary>
public readonly record struct Side(string At, bool Then);

/// <summary>A call the mod makes on something of the game: the function, what it runs on, its arguments, the place and the
/// sides it is on.</summary>
public sealed record ModCall(string Name, Told? On, IReadOnlyList<Told> Args, string Place, IReadOnlyList<Side> Sides);

/// <summary>A quest call that could be read: SetStage, Start, Stop or CompleteQuest, with its stage (-1 for the others).</summary>
public sealed record QuestAct(string Call, FormKey Quest, int Stage, IReadOnlyList<Side> Sides);

/// <summary>One SetStage, Start, Stop or CompleteQuest instruction of the mod, for the count that none is missing.
/// Outcome: what became of it, one text for each answer.</summary>
public sealed record QuestCallSite(string Place, int Line, string Name, SortedSet<string> Outcome);

/// <summary>What a mod does to one quest that it doesn't add. Sets: the stages, each with the places that set it.</summary>
public sealed class QuestWork
{
    public readonly SortedDictionary<int, SortedSet<string>> Sets = new();
    public bool Starts, Stops, Completes;
}

public sealed class QuestCallsResult
{
    public readonly SortedDictionary<FormKey, QuestWork> Quests = new(ByName);
    /// <summary>In the order of their text. A plugin's name can be written in two ways (Starfield.esm, starfield.esm).</summary>
    internal static readonly Comparer<FormKey> ByName = Comparer<FormKey>.Create((a, b) => string.Compare(a.ToString(), b.ToString(), StringComparison.OrdinalIgnoreCase));
    /// <summary>The quest calls whose quest or stage can't be told, one line each.</summary>
    public readonly SortedSet<string> NotRead = new(StringComparer.Ordinal);
    /// <summary>Scripts of the mod that couldn't be found or read.</summary>
    public readonly SortedDictionary<string, string> Unreadable = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<QuestCallSite> Sites = new();
    /// <summary>Every other call whose target or arguments could be told.</summary>
    public readonly List<ModCall> Others = new();
    /// <summary>What Quests holds, one for each call and each way to it.</summary>
    public readonly List<QuestAct> Acts = new();
    public int Scripts;

    /// <summary>Notes what a call does to a quest. stage: for SetStage.</summary>
    internal void Act(string call, FormKey quest, int stage, IReadOnlyList<Side> sides, string place)
    {
        var w = Quests.TryGetValue(quest, out var had) ? had : Quests[quest] = new();
        if (call == "SetStage") (w.Sets.TryGetValue(stage, out var at) ? at : w.Sets[stage] = new(StringComparer.Ordinal)).Add(place);
        w.Starts |= call == "Start";
        w.Stops |= call == "Stop";
        w.Completes |= call == "CompleteQuest";
        Acts.Add(new(call, quest, stage, sides));
    }
}

public sealed class QuestCalls
{
    const StringComparison NoCase = StringComparison.OrdinalIgnoreCase;
    const int MaxValues = 24, MaxRounds = 24;
    /// <summary>How many of the mod's other calls are kept.</summary>
    internal const int MaxOthers = 200_000;

    enum K { Const, Prop, Variable, Self, Owning, Param, Form, AliasOf, Element, Array, Player, Unknown }

    /// <summary>A value as the code has it, before a record is asked. Name: a property's or variable's name, or the text.
    /// Script: the script it belongs to. Of: what it was taken from; for a form of a file, its number, and File the file.</summary>
    sealed record V(K Kind, string Name = "", string Script = "", double? Number = null, bool? Bool = null, int Index = 0, V? Of = null, V? File = null)
    {
        public bool HasParam => Kind == K.Param || Of?.HasParam == true || File?.HasParam == true;
    }

    sealed class Values : HashSet<V>
    {
        public Values() { }
        public Values(IEnumerable<V> v) : base(v) { }
        public static Values Of(V v) => new() { v };
        public static Values Unknown(string text) => Of(new(K.Unknown, text));
        public bool Take(IEnumerable<V> more)
        {
            var before = Count;
            UnionWith(more);
            if (Count <= MaxValues) return Count != before;
            if (Contains(TooMany) && before == 1) { Clear(); Add(TooMany); return false; }
            Clear();
            Add(TooMany);
            return true;
        }
        static readonly V TooMany = new(K.Unknown, "a value the script works out");
    }

    /// <summary>A call as a function makes it; its values may still name the function's parameters. From: the function that
    /// gave those values last, when it isn't the one that calls. Into: the function of a script that isn't the mod's.</summary>
    sealed record Made(string Name, string Base, Values? On, List<Values> Args, string Place, int Line, IReadOnlyList<Side> Sides, string? From = null, string? Into = null)
    {
        public string Where => From ?? Place;
        public string Key => $"{Place}|{Line}|{From}|{string.Concat(Sides.Select(s => $"{s.At}{(s.Then ? "+" : "-")}"))}|{Name}|{Text(On)}|{string.Join(";", Args.Select(Text))}";
        static string Text(Values? v) => v == null ? "" : string.Join(",", v.Select(x => x.ToString()).Order(StringComparer.Ordinal));
        public bool HasParam => On?.Any(v => v.HasParam) == true || Args.Any(a => a.Any(v => v.HasParam));
    }

    sealed class Summary
    {
        public readonly Dictionary<string, Made> Calls = new(StringComparer.Ordinal);
        public readonly Values Returns = new();
    }

    /// <summary>One script as it runs: its own functions, and those of its parents that it doesn't replace.</summary>
    sealed class Table(string name)
    {
        public readonly string Name = name;
        public readonly List<PexObject> Chain = new();
        public readonly Dictionary<string, List<(PexObject Obj, PexFunction Fn)>> Functions = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>A parent's functions that the script replaces: they run only when it calls them as Parent.</summary>
        public readonly List<(PexObject Obj, PexFunction Fn)> Replaced = new();
        public readonly Dictionary<PexFunction, Summary> Done = new();
        public readonly Dictionary<string, Values> Written = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Called = new(StringComparer.OrdinalIgnoreCase);
    }

    readonly Func<string, (PexFile? Pex, string? Problem)> scripts;
    readonly IReadOnlyList<ScriptOn> on;
    readonly Func<FormKey, bool> isOwn;
    readonly Func<FormKey, string> nameOf;
    readonly Dictionary<string, Table> tables = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Dictionary<(string State, string Function), List<ushort>>> lines = new(StringComparer.OrdinalIgnoreCase);
    readonly QuestCallsResult result = new();
    readonly Dictionary<(string, int), QuestCallSite> sites = new();

    QuestCalls(Func<string, (PexFile? Pex, string? Problem)> scripts, IReadOnlyList<ScriptOn> on, Func<FormKey, bool> isOwn, Func<FormKey, string> nameOf) =>
        (this.scripts, this.on, this.isOwn, this.nameOf) = (scripts, on, isOwn, nameOf);

    /// <summary>The names of the calls this file is about.</summary>
    internal static string? QuestCall(string fn) => fn.ToLowerInvariant() switch
    {
        "setstage" or "setstagenowait" => "SetStage", "start" => "Start", "stop" => "Stop", "completequest" => "CompleteQuest", _ => null,
    };

    /// <summary>Reads the scripts. names: the scripts the mod ships; those on its records are read too. scripts: finds a script by name. on: the scripts on the mod's
    /// records. isOwn: whether the mod adds a record itself. nameOf: a record in words.</summary>
    public static QuestCallsResult Read(IEnumerable<string> names, Func<string, (PexFile? Pex, string? Problem)> scripts, IReadOnlyList<ScriptOn> on,
        Func<FormKey, bool> isOwn, Func<FormKey, string> nameOf) => new QuestCalls(scripts, on, isOwn, nameOf).Run(names);

    QuestCallsResult Run(IEnumerable<string> names)
    {
        shipped.UnionWith(names);
        var all = shipped.Concat(on.Select(x => x.Script)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var n in all)
        {
            var (pex, problem) = scripts(n);
            if (pex == null) { result.Unreadable[SafeText.OneLine(n)] = SafeText.OneLine(problem ?? "not found"); continue; }
            result.Scripts++;
            foreach (var o in pex.Objects) Build(o);
            foreach (var d in pex.DebugFunctions)
                (lines.TryGetValue(d.Object, out var l) ? l : lines[d.Object] = new()).TryAdd((d.State.ToLowerInvariant(), d.Function.ToLowerInvariant()), d.Lines);
        }
        // a script that only others extend runs as those
        var parents = tables.Values.SelectMany(t => t.Chain.Skip(1)).Select(o => o.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in parents.Where(p => !on.Any(x => x.Script.Equals(p, NoCase)))) tables.Remove(name);

        // each round reads every function with what the functions it calls did in the round before, until nothing is new
        var round = 0;
        for (var more = true; more && round < MaxRounds; round++)
        {
            more = false;
            foreach (var t in tables.Values)
                foreach (var (obj, fn) in t.Functions.Values.SelectMany(f => f).Concat(t.Replaced)) more |= Walk(t, obj, fn);
        }
        Log.Write($"skips: {result.Scripts} script(s) read, {tables.Count} that run, {round} round(s)");
        if (round == MaxRounds) result.NotRead.Add($"functions that call each other more than {MaxRounds} deep: what the deeper ones are given");
        // what a function does is reported from the functions that nothing in the mod calls, or that are called through a
        // base script, and from events, with everything that leads there; then what that left out (functions that only call each other)
        foreach (var roots in new[] { true, false })
            foreach (var t in tables.Values)
                foreach (var (fns, name) in t.Functions.Select(f => (f.Value, f.Key)).Where(f => roots == (!t.Called.Contains(f.Key) || f.Key.StartsWith("On", NoCase) ||
                             t.Chain.Any(o => byBase.Contains($"{o.Name}.{f.Key}")))))
                    foreach (var (obj, fn) in fns)
                        foreach (var c in t.Done[fn].Calls.Values.Where(c => roots || !reported.Contains((c.Place, c.Line)))) Report(t, c);
        foreach (var (at, called) in byName) result.NotRead.Add($"CallFunction in {at}: what it runs isn't followed ({string.Join(", ", called)})");
        foreach (var (into, (canSet, places)) in others.Where(x => x.Value.Sets && x.Value.Places.Count > 0))
            result.NotRead.Add($"{into}, a function of a script that the mod doesn't ship: it can set a stage, and {string.Join(", ", places)} {(places.Count == 1 ? "calls" : "call")} it");
        if (others.Values.Count(x => !x.Sets && x.Places.Count > 0) is > 0 and var rest)
            result.NotRead.Add($"what {rest} {(rest == 1 ? "function" : "functions")} of scripts that the mod doesn't ship {(rest == 1 ? "does" : "do")}, which the mod calls and which {(rest == 1 ? "sets no stage itself" : "set no stage themselves")}");
        result.Sites.AddRange(sites.Values.OrderBy(s => s.Place, StringComparer.Ordinal).ThenBy(s => s.Line));
        return result;
    }

    void Build(PexObject o)
    {
        var t = new Table(o.Name);
        if (!StageEffects.EngineTypes.Contains(o.Name)) t.Chain.AddRange(StageEffects.Chain(o.Parent, scripts).Scripts.Prepend(o));
        foreach (var at in t.Chain)
            foreach (var g in at.Functions().Where(f => !f.IsNative && !f.IsPropertyAccessor).GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                if (!t.Functions.TryAdd(g.Key, g.Select(f => (at, f)).ToList())) t.Replaced.AddRange(g.Select(f => (at, f)));
        tables[o.Name] = t;
    }

    // ---- one function ----

    bool Walk(Table t, PexObject obj, PexFunction fn)
    {
        var sum = t.Done.TryGetValue(fn, out var had) ? had : t.Done[fn] = new();
        var changed = had == null;
        var code = fn.Code;
        if (code.Count == 0) return changed;
        var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in t.Chain.SelectMany(o => o.Variables)) types.TryAdd(v.Name, v.Type);
        var locals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in fn.Params.Concat(fn.Locals)) { types[v.Name] = v.Type; locals.Add(v.Name); }
        var place = $"{SafeText.OneLine(obj.Name)}.{SafeText.OneLine(fn.Name)}";
        var stored = new Dictionary<(int Array, int Index), Values>();
        var ifs = Ifs(code);
        List<Side> SidesAt(int k) => ifs.Where(x => k > x.At && k < x.End && (k < x.Else - 1 || k >= x.Else)).Select(x => new Side($"{place}@{x.At}", k < x.Else)).ToList();
        var lineOf = lines.GetValueOrDefault(obj.Name)?.GetValueOrDefault((fn.State.ToLowerInvariant(), fn.Name.ToLowerInvariant()));

        Values Of(PexValue v, Dictionary<string, Values> state)
        {
            switch (v.Kind)
            {
                case PexValueKind.Int: return Values.Of(new(K.Const, Number: v.Int));
                case PexValueKind.Float: return Values.Of(new(K.Const, Number: v.Float));
                case PexValueKind.Bool: return Values.Of(new(K.Const, Bool: v.Int != 0));
                case PexValueKind.Str: return Values.Of(new(K.Unknown, "\"" + SafeText.OneLine(v.Text) + "\""));
                case PexValueKind.None: return Values.Of(new(K.Unknown, "None"));
            }
            if (v.Text.Equals("self", NoCase)) return Values.Of(new(K.Self, Script: t.Name));
            if (state.TryGetValue(v.Text, out var got)) return got;
            var p = fn.Params.FindIndex(x => x.Name.Equals(v.Text, NoCase));
            if (p >= 0) return Values.Of(new(K.Param, v.Text, Index: p));
            if (locals.Contains(v.Text)) return Values.Unknown("a variable with no value yet");
            if (StageEffects.PropertyBehind(t.Chain, v.Text) is { } prop) return Values.Of(new(K.Prop, prop.Name, t.Name));
            return Values.Of(new(K.Variable, v.Text, t.Name));
        }

        // what each instruction does to the variables; emit: the last pass, which keeps the calls
        void Step(int k, Dictionary<string, Values> state, bool emit)
        {
            var i = code[k];
            void Set(PexValue to, Values v)
            {
                if (!to.IsIdent) return;
                if (locals.Contains(to.Text)) state[to.Text] = v;
                else if (emit) changed |= Keep(t, to.Text, v);
            }
            switch (i.Name)
            {
                case "assign" or "cast":
                    Set(i.Args[0], Of(i.Args[1], state));
                    break;
                case "iadd" or "isub" or "imul":
                {
                    var (a, b) = (Of(i.Args[1], state), Of(i.Args[2], state));
                    Set(i.Args[0], a.All(x => x.Number != null) && b.All(x => x.Number != null)
                        ? Cap(a.SelectMany(x => b.Select(y => new V(K.Const, Number: i.Name == "iadd" ? x.Number + y.Number : i.Name == "isub" ? x.Number - y.Number : x.Number * y.Number))))
                        : Values.Unknown("a number the script works out"));
                    break;
                }
                case "propget":
                {
                    var from = Of(i.Args[1], state);
                    Set(i.Args[2], Cap(from.Select(x => x.Kind == K.Self ? new V(K.Prop, i.Args[0].Text, x.Script) : new V(K.Unknown, $"{Show(x)}.{SafeText.OneLine(i.Args[0].Text)}"))));
                    break;
                }
                case "propset":
                    if (emit && Of(i.Args[1], state).Any(x => x.Kind == K.Self)) changed |= Keep(t, i.Args[0].Text, Of(i.Args[2], state));
                    else if (emit) Call($"set {i.Args[0].Text}", null, Of(i.Args[1], state), [Of(i.Args[2], state)]);
                    break;
                case "array_create":
                    Set(i.Args[0], Values.Of(new(K.Array, Index: k)));
                    break;
                case "array_setelement":
                    if (i.Args[1].Kind == PexValueKind.Int)
                        foreach (var a in Of(i.Args[0], state).Where(a => a.Kind == K.Array))
                            (stored.TryGetValue((a.Index, i.Args[1].Int), out var s) ? s : stored[(a.Index, i.Args[1].Int)] = new()).Take(Of(i.Args[2], state));
                    break;
                case "array_getelement":
                {
                    var index = i.Args[2].Kind == PexValueKind.Int ? i.Args[2].Int : -1;
                    Set(i.Args[0], Cap(Of(i.Args[1], state).SelectMany(a => a.Kind == K.Array && stored.TryGetValue((a.Index, index), out var s) ? s.ToList()
                        : [new V(K.Element, Index: index, Of: a)])));
                    break;
                }
                case "callmethod":
                {
                    var self = Of(i.Args[1], state);
                    var type = i.Args[1].IsIdent && i.Args[1].Text.Equals("self", NoCase) ? t.Name : i.Args[1].IsIdent ? types.GetValueOrDefault(i.Args[1].Text) : null;
                    Set(i.Args[2], Method(i.Args[0].Text, type, self, i.Extra.Select(x => Of(x, state)).ToList()));
                    break;
                }
                case "callparent":
                {
                    var args = i.Extra.Select(x => Of(x, state)).ToList();
                    var above = StageEffects.Find(t.Chain.SkipWhile(o => o != obj).Skip(1).ToList(), i.Args[0].Text);
                    Set(i.Args[1], above.Count == 0 ? Values.Unknown($"Parent.{SafeText.OneLine(i.Args[0].Text)}()") : Inside(t, above, args));
                    break;
                }
                case "callstatic":
                    Set(i.Args[2], Static(i.Args[0].Text, i.Args[1].Text, i.Extra.Select(x => Of(x, state)).ToList()));
                    break;
                case "return":
                    if (emit && Of(i.Args[0], state) is { } back && sum.Returns.Take(back)) changed = true;
                    break;
                default:
                    if (FindStages.Writes(i) is { } w) Set(PexValueOf(w), Values.Unknown("a value the script works out"));
                    break;
            }

            void Call(string name, string? @base, Values? target, List<Values> args, string? into = null)
            {
                if (!emit) return;
                var line = lineOf != null && k < lineOf.Count ? lineOf[k] : 0;
                var made = new Made(name, @base ?? "", target, args, place, line > 0 ? line : -k - 1, SidesAt(k), Into: into);
                if (sum.Calls.TryAdd(made.Key, made)) changed = true;
            }

            // what a function of the mod does with the values it gets here; the calls that use them become this function's own
            Values Inside(Table callee, IEnumerable<(PexObject Obj, PexFunction Fn)> functions, List<Values> args)
            {
                var back = new Values();
                foreach (var (_, f) in functions)
                {
                    if (!callee.Done.TryGetValue(f, out var done)) continue;
                    Values Put(Values v) => Cap(v.SelectMany(x => Given(x, args)));
                    back.Take(done.Returns.SelectMany(x => Given(x, args)).ToList());
                    if (!emit) continue;
                    foreach (var c in done.Calls.Values.ToList())
                    {
                        var made = c with { From = c.HasParam ? place : c.From, Sides = [.. c.Sides.Union(SidesAt(k))], On = c.On == null ? null : Put(c.On), Args = c.Args.Select(Put).ToList() };
                        if (sum.Calls.TryAdd(made.Key, made)) changed = true;
                    }
                }
                return back.Count > 0 ? back : Values.Unknown("a value the script works out");
            }

            Values Method(string name, string? type, Values self, List<Values> args)
            {
                if (name.Equals("CallFunction", NoCase) || name.Equals("CallFunctionNoWait", NoCase))
                {
                    var named = args.Count > 0 && args[0].Count == 1 ? args[0].First().Name : "";
                    var given = args.Count > 1 && args[1].Count == 1 && args[1].First() is { Kind: K.Array } a ? a : null;
                    if (named.StartsWith('"'))
                        return Method(named.Trim('"'), self.All(x => x.Kind == K.Self) ? t.Name : type, self,
                            given == null ? [] : Enumerable.Range(0, stored.Keys.Where(x => x.Array == given.Index).Select(x => x.Index + 1).DefaultIfEmpty(0).Max())
                                .Select(n => stored.GetValueOrDefault((given.Index, n)) ?? Values.Unknown("a value the script works out")).ToList());
                    Call(name, null, self, args);
                    return Values.Unknown($"{SafeText.OneLine(name)}()");
                }
                if (type != null && tables.TryGetValue(type, out var callee) && callee.Functions.TryGetValue(name, out var functions))
                {
                    if (emit) callee.Called.Add(name);
                    return Inside(callee, functions, args);
                }
                var (above, engine, _) = StageEffects.Chain(type, scripts);
                if (name.Equals("GetOwningQuest", NoCase)) return Cap(self.Select(x => new V(x.Kind == K.Self ? K.Owning : K.Unknown, "GetOwningQuest()", x.Script, Of: x)));
                if (name.Equals("GetAlias", NoCase) && args.Count == 1)
                    return Cap(self.SelectMany(q => args[0].Select(n => new V(K.AliasOf, Of: q, Number: n.Number) { Name = n.Number != null ? "" : Show(n) })));
                if (StageEffects.IsSame(name)) return self;   // the thing an alias holds is named by the alias
                var into = IntoScript(above, name);
                if (into != null || QuestCall(name) != null || !StageEffects.IsRead(name)) Call(name, engine, self, args, into);
                return Cap(self.Select(x => new V(K.Unknown, $"{Show(x)}.{SafeText.OneLine(name)}()")));
            }

            Values Static(string type, string name, List<Values> args)
            {
                if (type.Equals("Game", NoCase) && name.Equals("GetPlayer", NoCase)) return Values.Of(new(K.Player));
                if (type.Equals("Game", NoCase) && name.StartsWith("GetForm", NoCase) && args.Count > 0)
                {
                    var files = args.Count > 1 ? args[1] : Values.Of(new(K.Unknown, "\"Starfield.esm\""));
                    return Cap(args[0].SelectMany(x => files.Select(f => new V(K.Form, Of: x, File: f))));
                }
                if (tables.TryGetValue(type, out var callee) && callee.Functions.TryGetValue(name, out var functions))
                {
                    if (emit) callee.Called.Add(name);
                    return Inside(callee, functions, args);
                }
                var into = IntoScript(StageEffects.Chain(type, scripts).Scripts, name);
                if (into != null || !StageEffects.ToolTypes.Contains(type) && !StageEffects.IsRead(name)) Call($"{type}.{name}", null, null, args, into);
                return Values.Unknown($"{SafeText.OneLine(type)}.{SafeText.OneLine(name)}()");
            }
        }

        // the blocks of the function, each with what its variables hold when it starts
        var starts = new Dictionary<int, Dictionary<string, Values>> { [0] = new(StringComparer.OrdinalIgnoreCase) };
        var heads = new HashSet<int> { 0 };
        for (var k = 0; k < code.Count; k++)
            if (StageEffects.Jump(code, k) is { } to) { heads.Add(to); heads.Add(k + 1); }
        void Pass(int head, bool emit, Action<int, Dictionary<string, Values>> next)
        {
            var state = starts[head].ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
            for (var k = head; k < code.Count; k++)
            {
                Step(k, state, emit);
                if (StageEffects.Jump(code, k) is { } to && to >= 0) next(to, state);
                if (code[k].Name is "jmp" or "return") return;
                if (heads.Contains(k + 1)) { next(k + 1, state); return; }
            }
        }
        var todo = new Queue<int>([0]);
        for (var steps = 0; todo.TryDequeue(out var head) && steps < 20_000; steps++)
            Pass(head, false, (to, state) =>
            {
                if (to >= code.Count) return;
                if (!starts.TryGetValue(to, out var at)) { starts[to] = state.ToDictionary(x => x.Key, x => new Values(x.Value), StringComparer.OrdinalIgnoreCase); todo.Enqueue(to); return; }
                var grown = false;
                foreach (var (name, v) in state)
                    if (at.TryGetValue(name, out var have)) grown |= have.Take(v);
                    else { at[name] = new(v); grown = true; }
                if (grown && !todo.Contains(to)) todo.Enqueue(to);
            });
        foreach (var head in starts.Keys.Order().ToList()) Pass(head, true, (_, _) => { });
        return changed;
    }

    /// <summary>The ifs of a function that have two sides: the jump, where the second side starts and where it ends.</summary>
    static List<(int At, int Else, int End)> Ifs(List<PexInstruction> code)
    {
        var ifs = new List<(int, int, int)>();
        for (var k = 0; k < code.Count; k++)
            if (code[k].Name == "jmpf" && StageEffects.Jump(code, k) is { } to && to > k + 1 && to < code.Count)
                if (code[to - 1].Name == "return") ifs.Add((k, to, code.Count));
                else if (code[to - 1].Name == "jmp" && StageEffects.Jump(code, to - 1) is { } end && end > to) ifs.Add((k, to, end));
        return ifs;
    }

    static PexValue PexValueOf(string variable) => new(PexValueKind.Ident, variable, 0, 0);

    static Values Cap(IEnumerable<V> v)
    {
        var s = new Values();
        s.Take(v.ToList());
        return s;
    }

    /// <summary>What a variable or property of the script gets somewhere in its code.</summary>
    static bool Keep(Table t, string name, Values v)
    {
        name = StageEffects.PropertyBehind(t.Chain, name)?.Name ?? name;
        var at = t.Written.TryGetValue(name, out var had) ? had : t.Written[name] = new();
        return at.Take(v.Select(x => x.HasParam ? new V(K.Unknown, "a value a function was given") : x).ToList());
    }

    static IEnumerable<V> Given(V v, List<Values> args)
    {
        if (v.Kind == K.Param) return v.Index < args.Count ? args[v.Index] : [new V(K.Unknown, "a value the call leaves out")];
        if (!v.HasParam) return [v];
        var files = v.File == null ? [null] : Given(v.File, args).ToList<V?>();
        return v.Of == null ? files.Select(f => v with { File = f }) : Given(v.Of, args).SelectMany(x => files.Select(f => v with { Of = x, File = f }));
    }

    static string Show(V v) => v.Kind switch
    {
        K.Const => v.Bool is { } b ? b.ToString() : v.Number?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
        K.Prop => $"property {SafeText.OneLine(v.Name)}",
        K.Variable => $"variable {SafeText.OneLine(v.Name)}",
        K.Self => "the script's own record",
        K.Owning => "the quest the script belongs to",
        K.Param => $"{SafeText.OneLine(v.Name)}, given by the caller",
        K.Player => "the player",
        K.Form => $"a form of {(v.File == null ? "a file" : Show(v.File))}",
        K.Element => $"an entry of {(v.Of == null ? "a list" : Show(v.Of))}",
        K.AliasOf => $"alias {(v.Name != "" ? v.Name : v.Number)} of {(v.Of == null ? "a quest" : Show(v.Of))}",
        K.Array => "a list",
        _ => v.Name == "" ? "a value the script works out" : v.Name,
    };

    // ---- functions of scripts that the mod doesn't ship ----

    /// <summary>The functions of other scripts that the mod calls, each with whether it can set a stage, and where.</summary>
    readonly SortedDictionary<string, (bool Sets, SortedSet<string> Places)> others = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The scripts the mod ships, also those that only others extend.</summary>
    readonly HashSet<string> shipped = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The functions of those that are called through a script that isn't read by itself. They are read in the
    /// scripts that extend it, without the values that such a call gives.</summary>
    readonly HashSet<string> byBase = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The functions that CallFunction runs by a name that isn't written there, by the place that gives it.</summary>
    readonly SortedDictionary<string, SortedSet<string>> byName = new(StringComparer.Ordinal);

    /// <summary>The function in words when one of the scripts has it, and a note of whether it can set a stage. None for one
    /// that only reads, or that a script of the mod holds.</summary>
    string? IntoScript(List<PexObject> chain, string name)
    {
        var found = StageEffects.Find(chain, name);
        if (found.Count == 0) return null;
        if (shipped.Contains(found[0].Obj.Name)) { byBase.Add($"{found[0].Obj.Name}.{name}"); return null; }
        var into = $"{SafeText.OneLine(found[0].Obj.Name)}.{SafeText.OneLine(found[0].Fn.Name)}";
        if (!others.ContainsKey(into)) others[into] = (CanSet(chain, found), new(StringComparer.Ordinal));
        return others[into].Sets || !StageEffects.IsRead(name) ? into : null;
    }

    /// <summary>Whether a function sets a stage, or starts, stops or completes a quest, itself or in what it calls. A
    /// CallFunction can be anything.</summary>
    bool CanSet(List<PexObject> of, List<(PexObject Obj, PexFunction Fn)> functions)
    {
        var (todo, seen) = (new Queue<(List<PexObject>, PexObject, PexFunction)>(), new HashSet<(string, PexFunction)>());
        void Into(List<PexObject> scripts, IEnumerable<(PexObject Obj, PexFunction Fn)> found)
        {
            foreach (var (obj, fn) in found) if (seen.Add((scripts[0].Name, fn))) todo.Enqueue((scripts, obj, fn));
        }
        Into(of, functions);
        while (todo.TryDequeue(out var next))
        {
            var (chain, obj, fn) = next;
            string? TypeOf(string v) => v.Equals("self", NoCase) ? chain[0].Name : fn.Params.Concat(fn.Locals).FirstOrDefault(x => x.Name.Equals(v, NoCase))?.Type
                ?? chain.SelectMany(o => o.Variables).FirstOrDefault(x => x.Name.Equals(v, NoCase))?.Type;
            foreach (var i in fn.Code)
                if (i.Name == "callparent") Into(chain, StageEffects.Find(chain.SkipWhile(o => o != obj).Skip(1).ToList(), i.Args[0].Text));
                else if (i.Name == "callstatic")
                {
                    var (scripts, _, _) = StageEffects.Chain(i.Args[0].Text, this.scripts);
                    Into(scripts, StageEffects.Find(scripts, i.Args[1].Text));
                }
                else if (i.Name == "callmethod")
                {
                    var (name, (scripts, type, _)) = (i.Args[0].Text, StageEffects.Chain(TypeOf(i.Args[1].Text), this.scripts));
                    if (name.StartsWith("CallFunction", NoCase) || QuestCall(name) is { } q && (q is "SetStage" or "CompleteQuest" || type == null || type.Equals("Quest", NoCase))) return true;
                    Into(scripts, StageEffects.Find(scripts, name));
                }
        }
        return false;
    }

    // ---- what the records fill in ----

    readonly HashSet<(string, int)> reported = new();

    void Report(Table t, Made c)
    {
        reported.Add((c.Place, c.Line));
        var quest = QuestCall(c.Name) is { } q && c.Base.Equals("Quest", NoCase) ? q : null;
        if (quest == null && QuestCall(c.Name) is "SetStage" or "CompleteQuest") quest = QuestCall(c.Name);   // no other type has these
        if (quest == null)
        {
            if (c.Into != null) others[c.Into].Places.Add(c.Where);
            if (c.Name.StartsWith("CallFunction", NoCase))
                (byName.TryGetValue(c.Where, out var names) ? names : byName[c.Where] = new(StringComparer.Ordinal))
                    .UnionWith((c.Args.Count == 0 ? [] : c.Args[0]).SelectMany(v => Places(t, c).SelectMany(at => Tell(v, t, at))).Select(x => x.Text));
            if (result.Others.Count > MaxOthers)
            {
                result.NotRead.Add($"the mod's calls on things other than quests, after the first {MaxOthers}: what they do doesn't count as done by the mod");
                return;
            }
            foreach (var at in Places(t, c))
            {
                var onThis = c.On == null ? [null] : c.On.SelectMany(v => Tell(v, t, at)).ToList<Told?>();
                var args = c.Args.Select(a => a.SelectMany(v => Tell(v, t, at)).ToList()).ToList();
                if (onThis.Count == 0) onThis.Add(null);
                foreach (var o in onThis)
                    for (var n = 0; n < Math.Max(1, args.Select(a => a.Count).DefaultIfEmpty(1).Max()); n++)
                        result.Others.Add(new(SafeText.OneLine(c.Name), o, args.Select(a => a.Count == 0 ? new Told("") : a[Math.Min(n, a.Count - 1)]).ToList(), c.Where, c.Sides));
            }
            return;
        }
        var site = sites.TryGetValue((c.Place, c.Line), out var s) ? s : sites[(c.Place, c.Line)] = new(c.Place, Math.Max(0, c.Line), SafeText.OneLine(c.Name), new(StringComparer.Ordinal));
        foreach (var at in Places(t, c))
            foreach (var target in c.On!.SelectMany(v => Tell(v, t, at)).Distinct())
            {
                if (target.Text == "None") { site.Outcome.Add("None, on which a call does nothing"); continue; }
                if (target.Form is not { } key || target.Alias >= 0) { NotRead(site, quest, target.Text, c, "the quest it runs on can't be told"); continue; }
                if (isOwn(key)) { site.Outcome.Add("a quest the mod adds"); continue; }
                if (quest != "SetStage")
                {
                    result.Act(quest, key, -1, c.Sides, c.Where);
                    site.Outcome.Add($"{quest} {nameOf(key)}");
                    continue;
                }
                foreach (var n in c.Args.Count == 0 ? [] : c.Args[0].SelectMany(v => Tell(v, t, at)).Distinct())
                    if (n.Number is not { } stage) NotRead(site, quest, nameOf(key), c, $"the stage is {n.Text}");
                    else if (stage < 0) site.Outcome.Add("no stage (a number below 0)");
                    else
                    {
                        result.Act(quest, key, (int)stage, c.Sides, c.Where);
                        site.Outcome.Add($"{nameOf(key)} stage {(int)stage}");
                    }
            }
    }

    void NotRead(QuestCallSite site, string call, string target, Made c, string why)
    {
        site.Outcome.Add($"not read: {why}");
        result.NotRead.Add($"{call} on {target}, in {c.Place}{(c.Line > 0 ? $" (line {c.Line})" : "")}{(c.From == null || c.From == c.Place ? "" : $", called from {c.From}")}: {why}");
    }

    /// <summary>The records that carry the script, one at a time, so that a quest and a number of one record stay together;
    /// one null when none does.</summary>
    IEnumerable<ScriptOn?> Places(Table t, Made c)
    {
        // a variable asks for the record when a value that the script gives it does
        bool Asks(V v, int depth = 0) => v.Kind is K.Prop or K.Self or K.Owning && v.Script.Equals(t.Name, NoCase) || v.Of != null && Asks(v.Of, depth) || v.File != null && Asks(v.File, depth) ||
            v.Kind == K.Variable && v.Script.Equals(t.Name, NoCase) && depth < 8 && t.Written.TryGetValue(v.Name, out var w) && w.Any(x => Asks(x, depth + 1));
        if (!(c.On?.Any(v => Asks(v)) == true || c.Args.Any(a => a.Any(v => Asks(v))))) return [null];
        var mine = on.Where(x => x.Script.Equals(t.Name, NoCase)).ToList<ScriptOn?>();
        return mine.Count > 0 ? mine : [null];
    }

    IEnumerable<Told> Tell(V v, Table t, ScriptOn? at, int depth = 0)
    {
        if (depth > 8) return [new("a value the script works out")];
        var owner = v.Script == "" || v.Script.Equals(t.Name, NoCase) ? t : tables.GetValueOrDefault(v.Script) ?? t;
        // a value of another script of the mod: every record that carries that one
        if (owner != t) return on.Where(x => x.Script.Equals(owner.Name, NoCase)).ToList<ScriptOn?>() is { Count: > 0 } other
            ? other.SelectMany(x => Tell(v, owner, x, depth + 1)) : Tell(v, owner, null, depth + 1);
        switch (v.Kind)
        {
            case K.Const: return [new(Show(v), Number: v.Number, Bool: v.Bool)];
            case K.Form when v.Of != null && v.File != null:
                return Tell(v.Of, t, at, depth + 1).SelectMany(n => Tell(v.File, t, at, depth + 1).Select(f => FormOf(n, f)));
            case K.Player: return [new("the player", Player)];
            case K.Self when at != null: return [new(nameOf(at.Record), at.Record, at.Alias)];
            case K.Owning when at?.Quest is { } q: return [new(nameOf(q), q)];
            case K.AliasOf when v.Of != null && v.Number is { } n:
                return Tell(v.Of, t, at, depth + 1).Select(x => x.Form != null && x.Alias < 0 ? x with { Alias = (int)n, Text = $"alias {n} of {x.Text}" } : new(Show(v)));
            case K.Element when v.Of is { Kind: K.Prop } list:
                return List(list, t, at, v.Index) is { Count: > 0 } entries ? entries : [new(Show(v))];
            case K.Variable:
            {
                // the value it starts with, and those that the script gives it
                var told = t.Written.TryGetValue(v.Name, out var w) ? w.SelectMany(x => Tell(x, t, at, depth + 1)).ToList() : [];
                if (Default(t, v.Name) is { } first) told.Add(first);
                return told.Count > 0 ? told : [new(Show(v))];
            }
            case K.Prop:
            {
                var told = new List<Told>();
                if (t.Written.TryGetValue(v.Name, out var set)) told.AddRange(set.SelectMany(x => Tell(x, t, at, depth + 1)));
                var filled = at?.Entry.Properties.FirstOrDefault(p => p.Name.Equals(v.Name, NoCase));
                if (Filled(filled) is { } f) told.Add(f);
                else
                {
                    var prop = t.Chain.SelectMany(o => o.Properties).FirstOrDefault(p => p.Name.Equals(v.Name, NoCase));
                    if (prop?.Get?.Code is [{ Name: "return" } only] && Constant(only.Args[0]) is { } fixedValue) told.Add(fixedValue);
                    else if (prop?.AutoVar != null && Default(t, prop.AutoVar) is { } initial) told.Add(initial);
                }
                if (told.Count == 0) told.Add(new($"property {SafeText.OneLine(v.Name)}, which {(at == null ? "no record of the mod fills: none carries the script" : $"{at.Where} doesn't fill")}"));
                return told;
            }
            default: return [new(Show(v))];
        }
    }

    Told FormOf(Told number, Told file)
    {
        if (number.Number is not { } n || !ModKey.TryFromFileName(file.Text.Trim('"'), out var mod)) return new($"a form of {file.Text}, whose number is {number.Text}");
        var key = new FormKey(mod, (uint)(long)n & 0xFFFFFF);
        return new(nameOf(key), key);
    }

    /// <summary>The player, as the placed reference that a property or alias names.</summary>
    internal static readonly FormKey Player = FormKey.Factory(StageEffects.PlayerKey);

    Told? Filled(IScriptPropertyGetter? p) => p switch
    {
        IScriptObjectPropertyGetter { Object.IsNull: false } o => Thing(o),
        IScriptIntPropertyGetter i => new(i.Data.ToString(System.Globalization.CultureInfo.InvariantCulture), Number: i.Data),
        IScriptFloatPropertyGetter f => new(f.Data.ToString(System.Globalization.CultureInfo.InvariantCulture), Number: f.Data),
        IScriptBoolPropertyGetter b => new(b.Data.ToString(), Bool: b.Data),
        IScriptStringPropertyGetter t => new("\"" + SafeText.OneLine(t.Data) + "\""),
        _ => null,
    };

    Told Thing(IScriptObjectPropertyGetter o) =>
        new(o.Alias < 0 ? nameOf(o.Object.FormKey) : $"alias {o.Alias} of {nameOf(o.Object.FormKey)}", o.Object.FormKey, Math.Max(-1, (int)o.Alias));

    List<Told> List(V property, Table t, ScriptOn? at, int index)
    {
        // an entry by its place in the record, empty ones counted
        List<Told?> all = at?.Entry.Properties.FirstOrDefault(p => p.Name.Equals(property.Name, NoCase)) switch
        {
            IScriptObjectListPropertyGetter o => o.Objects.Select(x => x.Object.IsNull ? null : Thing(x)).ToList(),
            IScriptIntListPropertyGetter i => i.Data.Select(x => (Told?)new Told(x.ToString(System.Globalization.CultureInfo.InvariantCulture), Number: x)).ToList(),
            _ => [],
        };
        return t.Written.ContainsKey(property.Name) ? [] : index < 0 ? all.OfType<Told>().ToList() : index < all.Count ? [all[index] ?? new("None")] : [];
    }

    static Told? Default(Table t, string variable) => t.Chain.SelectMany(o => o.Variables).FirstOrDefault(x => x.Name.Equals(variable, NoCase)) is { } v ? Constant(v.Value) : null;

    static Told? Constant(PexValue v) => v.Kind switch
    {
        PexValueKind.Int => new(v.ToString(), Number: v.Int),
        PexValueKind.Float => new(v.ToString(), Number: v.Float),
        PexValueKind.Bool => new(v.ToString(), Bool: v.Int != 0),
        PexValueKind.Str => new("\"" + SafeText.OneLine(v.Text) + "\""),
        _ => null,
    };
}
