// Which stages run when a mod does its work on the game's quests, and what that leaves open (skips, 0.43.0).
//
// A stage runs when the mod sets it, when a stage that runs sets it (in the same quest or another one), when its quest starts
// (the record's start flag) or when its quest is stopped (the record's stop flag). What a stage does only after asking for a
// stage that never runs is left out (StageEffects, CanBeDone). Both are worked out together until nothing is new.
//
// The lists: see SkipList. What a stage does is read from the record and the compiled script (StageEffects.cs): what an
// OnStageSet handler does isn't read, nor what a scene or a line of dialogue does unless a stage that runs starts the scene.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>What skips asks of the load order. Copies: every copy of a quest, in load order (none: no such quest). Others:
/// the scripts of another record. Global: the value a global starts with. Askers: the lines of dialogue, scenes and packages.
/// ActorOf: the NPC record that a placed NPC is made from.</summary>
public sealed record SkipsLookup(Func<FormKey, IReadOnlyList<(PluginInfo Plugin, IMajorRecordGetter Rec)>> Copies, Func<IFormLinkGetter, string> Link,
    Func<string, (PexFile? Pex, string? Problem)> Scripts, Func<FormKey, double?> Global, Func<FormKey, ISceneGetter?> Scene, Func<IEnumerable<Asker>> Askers, Func<FormKey, FormKey?> ActorOf);

/// <summary>The lists of the report, in its order. The first ones are short and each of their lines needs an answer of its own.</summary>
public enum SkipList { LeftUndone, NeverOpened, TakesPlayer, TalksToPlayer, StillWaitedFor, AlsoDone, LikeDoes, Twice, Skipped, PaysReward }

/// <summary>One line: the stages it is about, what they do, and why it is listed. Counted: why it is only counted, null
/// for a listed one.</summary>
public sealed record SkipLine(SkipList List, FormKey Quest, string QuestName, IReadOnlyList<int> Stages, string Effect, string? Why, string? Counted = null)
{
    /// <summary>The entries of the answers file for its stages, and the stages that none of them is for.</summary>
    public IReadOnlyList<SkipAnswer> Answers { get; set; } = [];
    public IReadOnlyList<int> Unanswered { get; set; } = [];
    public bool Answered => Answers.Count > 0 && Unanswered.Count == 0;
    /// <summary>Whether it wants an answer: what a stage pays is a fact for the mod's page.</summary>
    public bool Wants => Counted == null && List != SkipList.PaysReward;
}

/// <summary>One quest the mod's work touches.</summary>
public sealed class SkippedQuest
{
    public required FormKey Key;
    public required string Name;
    public required string? EditorId;
    public required QuestStagesInfo Info;
    /// <summary>Everything its stages do, and what those that run do.</summary>
    public required StageEffectsResult All;
    public StageEffectsResult? Run;
    /// <summary>The stages the mod sets itself, and all that run.</summary>
    public readonly SortedSet<int> Set = new(), Reached = new();
    public readonly SortedSet<int> Debug = new();
    /// <summary>CompletedByMod: a quest that the mod completes is over, even when nothing here starts it.</summary>
    public bool Started, Stopped, Completed, CompletedByMod;
    public bool Ended => CompletedByMod || Started && (Stopped || Completed);
    public IEnumerable<int> Flagged(string flag) => Info.Stages.Where(s => s.Flags.Contains(flag)).Select(s => s.Index);
    /// <summary>The stages that never run, without Bethesda's debug stages.</summary>
    public IEnumerable<int> Never => Info.Stages.Select(s => s.Index).Where(n => !Reached.Contains(n) && !Debug.Contains(n));
}

public sealed class SkipsResult
{
    public required QuestCallsResult Calls;
    public readonly List<SkippedQuest> Quests = new();
    public SkippedQuest? Like;
    public readonly List<SkipLine> Lines = new();
    /// <summary>Quests that the mod works on and the load order doesn't have, and stages whose script can't be read.</summary>
    public readonly SortedSet<string> NotRead = new(StringComparer.Ordinal);
    /// <summary>Everything that couldn't be told, the calls first.</summary>
    public IEnumerable<string> AllNotRead => Calls.NotRead.Concat(NotRead).Concat(Calls.Unreadable.Select(u => $"script {u.Key}: {u.Value}"));
}

public sealed partial class StageReach
{
    const StringComparison NoCase = StringComparison.OrdinalIgnoreCase;

    readonly QuestCallsResult calls;
    readonly SkipsLookup look;
    readonly bool partway, objectives;
    readonly SortedDictionary<FormKey, SkippedQuest> quests = new(QuestCallsResult.ByName);
    /// <summary>What is read once for all the ways the mod can go: quests, aliases, and the object that an alias is made from.</summary>
    readonly Dictionary<FormKey, SkippedQuest?> opened;
    readonly Dictionary<FormKey, Dictionary<int, string>> aliases;
    readonly Dictionary<string, string> madeFrom;
    /// <summary>What a stage that runs does, with the answers about other stages it was read with.</summary>
    readonly Dictionary<(FormKey, int), List<(List<(FormKey Quest, int Stage, bool Can)> Asked, StageEffectsStage Stage)>> read;
    /// <summary>The NPCs that an alias is for.</summary>
    readonly HashSet<FormKey> unique;
    readonly SkipsResult result;
    /// <summary>The side of an if that this way doesn't take, null for all that the mod can do.</summary>
    readonly Side? without;

    StageReach(QuestCallsResult calls, SkipsLookup look, bool partway, bool objectives, StageReach? of = null, Side? without = null)
    {
        (this.calls, this.look, this.partway, this.objectives, this.without) = (calls, look, partway, objectives, without);
        (opened, aliases, madeFrom, unique, read) = of == null ? (new(), new(), new(StringComparer.OrdinalIgnoreCase), new(), new()) : (of.opened, of.aliases, of.madeFrom, of.unique, of.read);
        result = new() { Calls = calls };
    }

    /// <summary>partway: the mod can start in the middle of a quest, so left-undone also looks at what stages that never run do. objectives: also
    /// the objectives that only such a stage would end. like: a quest that does such a skip itself.</summary>
    public static SkipsResult Build(QuestCallsResult calls, SkipsLookup look, FormKey? like, bool partway, bool objectives) =>
        new StageReach(calls, look, partway, objectives).Run(like);

    SkipsResult Run(FormKey? like)
    {
        Reach();
        foreach (var q in quests.Values.OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase))
        {
            result.Quests.Add(q);
            foreach (var s in q.Run!.Stages)
                foreach (var p in s.Problems) result.NotRead.Add($"{q.Name} stage {s.Index}: {p}");
            if (q.Reached.Count > 0) result.NotRead.UnionWith(Handlers(q.Key).Select(h => $"{q.Name}: {h}"));
            Log.Write($"skips: {q.Name}: {q.Set.Count} stage(s) set by the mod, {q.Reached.Count} of {q.Info.Stages.Count} run, {q.Debug.Count} debug, " +
                      $"{(q.Ended ? "ended" : "still running")}");
        }
        ShortLists();
        var had = result.Lines.Select(l => (l.List, l.Quest, l.Effect)).ToHashSet();
        foreach (var (side, text) in Ways())
        {
            var way = new StageReach(calls, look, partway, objectives, this, side);
            way.Reach();
            way.ShortLists();
            foreach (var l in way.result.Lines.Where(l => had.Add((l.List, l.Quest, l.Effect)))) result.Lines.Add(l with { Why = $"{l.Why}, when the mod {text}" });
        }
        Checks();
        LongLists(like);
        return result;
    }

    /// <summary>The ways the mod can go: where the two sides of an if set different stages of the same quest, each side without
    /// the other.</summary>
    IEnumerable<(Side Without, string Text)> Ways()
    {
        var sets = calls.Acts.Where(a => a.Stage >= 0 && Quest(a.Quest) != null).ToList();
        foreach (var at in sets.SelectMany(a => a.Sides).Select(s => s.At).Distinct().Order(StringComparer.Ordinal).ToList())
        {
            List<(FormKey Quest, int Stage)> Only(bool then) => sets.GroupBy(a => (a.Quest, a.Stage)).Where(g => g.All(a => a.Sides.Contains(new(at, then)) && !a.Sides.Contains(new(at, !then)))).Select(g => g.Key).ToList();
            var (first, second) = (Only(true), Only(false));
            if (first.FirstOrDefault(x => second.Any(y => y.Quest == x.Quest)).Quest is var quest && quest.IsNull) continue;
            string Text(List<(FormKey Quest, int Stage)> of)
            {
                var stages = of.Where(x => x.Quest == quest).Select(x => x.Stage).Order().ToList();
                return stages.Count <= 4 ? StagesText(stages) : $"{StagesText(stages.Take(3).ToList())} and {stages.Count - 3} more";
            }
            Log.Write($"skips: two ways at {at}: {Quest(quest)!.Name} {Text(first)}, or {Text(second)}");
            yield return (new(at, false), $"sets {Text(first)} of {Quest(quest)!.Name} and not {Text(second)}");
            yield return (new(at, true), $"sets {Text(second)} of {Quest(quest)!.Name} and not {Text(first)}");
        }
    }

    bool Here(IReadOnlyList<Side> sides) => without is not { } w || !sides.Contains(w);

    /// <summary>Works out which stages run.</summary>
    void Reach()
    {
        foreach (var a in calls.Acts.Where(a => Here(a.Sides)))
        {
            if (Quest(a.Quest) is not { } q) continue;
            q.Started |= a.Call != "CompleteQuest" || partway;
            q.Stopped |= a.Call == "Stop";
            if (a.Call == "CompleteQuest") q.Completed = q.CompletedByMod = true;
            if (a.Stage < 0) continue;
            if (q.Info.Stages.Any(s => s.Index == a.Stage)) { q.Set.Add(a.Stage); q.Reached.Add(a.Stage); }
            else result.NotRead.Add($"{q.Name} has no stage {a.Stage}, which {string.Join(" and ", calls.Quests[a.Quest].Sets[a.Stage])} sets");
        }
        // everything counted here only grows, so the same sum means that a round found nothing new
        int Found() => quests.Count + quests.Values.Sum(q => q.Reached.Count + (q.Started ? 1 : 0) + (q.Stopped ? 1 : 0) + (q.Completed ? 1 : 0));
        for (var before = -1; before != Found();)
        {
            before = Found();
            foreach (var q in quests.Values.ToList())
            {
                if (q.Started) q.Reached.UnionWith(q.Flagged("RunOnStart"));
                // stopping a quest that hasn't begun does nothing; the mod's own stop may meet one that the player began
                if (q.Stopped && (q.Started || partway || calls.Quests.GetValueOrDefault(q.Key)?.Stops == true)) q.Reached.UnionWith(q.Flagged("RunOnStop"));
                q.Run = new() { Quest = q.Info, Stages = q.Reached.Select(n => Run(q, n)).OfType<StageEffectsStage>().ToList() };
                foreach (var s in q.Run.Stages) foreach (var e in s.Effects.SelectMany(Whole)) Follow(q, s.Index, e);
            }
        }
    }

    /// <summary>What a stage does when it runs, read again only when an answer of Can has changed; null for a stage the quest
    /// doesn't have.</summary>
    StageEffectsStage? Run(SkippedQuest q, int stage)
    {
        var had = read.TryGetValue((q.Key, stage), out var l) ? l : read[(q.Key, stage)] = new();
        if (had.FirstOrDefault(x => x.Asked.All(a => Can(a.Quest, a.Stage) == a.Can)).Stage is { } same) return same;
        var asked = new List<(FormKey, int, bool)>();
        var made = Read(q.Key, q.Info, [(stage, stage)], (k, n) => { var can = Can(k, n); asked.Add((k, n, can)); return can; }).Stages.FirstOrDefault();
        if (made != null) had.Add((asked, made));
        return made;
    }

    bool Can(FormKey quest, int stage) => !quests.TryGetValue(quest, out var q) || q.Reached.Contains(stage);

    /// <summary>An effect and what the function it calls does.</summary>
    static IEnumerable<StageEffect> Whole(StageEffect e) => (e.Inside ?? []).SelectMany(Whole).Prepend(e);

    /// <summary>A flag of a log entry, which ends the quest: not a call, nor a change of an array or struct.</summary>
    static bool IsFlag(StageEffect e) => e.Call == null && e.Kind == EffectKind.Quest;

    /// <summary>What an effect of a stage does to quests: a stage set, a quest started, stopped or completed.</summary>
    void Follow(SkippedQuest from, int stage, StageEffect e)
    {
        if (IsFlag(e)) from.Completed = true;
        if (e.Call == null) return;
        var call = e.Call.Engine == null || e.Kind is not (EffectKind.OwnStage or EffectKind.OtherStage or EffectKind.Quest) ? null : QuestCalls.QuestCall(e.Call.Name);
        var to = call == null ? null : e.Kind == EffectKind.OwnStage ? from : e.Call.On?.Key is { } k && FormKey.TryFactory(k, out var key) && look.Copies(key).Count > 0 ? Quest(key) : null;
        if (call == "SetStage" && (e.Kind == EffectKind.OtherStage && !FormKey.TryFactory(e.Call.On?.Key ?? "", out _) || e.Call.Args is not [{ Number: not null }, ..]))
            result.NotRead.Add($"{Say(e.Call)}, which {from.Name} stage {stage} does: the quest or the stage is worked out while the game runs");
        if (to == null) return;
        if (call == "SetStage" && e.Call.Args is [{ Number: { } n }, ..] && to.Info.Stages.Any(s => s.Index == (int)n)) { to.Reached.Add((int)n); to.Started = true; }
        to.Started |= call == "Start";
        to.Stopped |= call == "Stop";
        to.Completed |= call == "CompleteQuest";
    }

    SkippedQuest? Quest(FormKey key)
    {
        if (quests.TryGetValue(key, out var q)) return q;
        if (!opened.TryGetValue(key, out var made)) made = opened[key] = Open(key);
        if (made == null) { result.NotRead.Add($"{look.Link(new FormLink<IQuestGetter>(key))}: the load order has no quest with this FormID"); return null; }
        q = quests[key] = new() { Key = key, Name = made.Name, EditorId = made.EditorId, Info = made.Info, All = made.All };
        q.Debug.UnionWith(made.Debug);
        return q;
    }

    SkippedQuest? Open(FormKey key)
    {
        if (look.Copies(key) is not { Count: > 0 } copies) return null;
        var info = StageEffects.Info(copies, look.Scripts);
        var q = new SkippedQuest
        {
            Key = key, Name = look.Link(new FormLink<IQuestGetter>(key)), Info = info, All = Read(key, info, null, null),
            EditorId = copies.Select(c => c.Rec.EditorID).LastOrDefault(e => !string.IsNullOrEmpty(e)),
        };
        // the game's own test stages say so in the log entry's note, or use a function or property with Debug in its name
        q.Debug.UnionWith(info.Stages.Where(s => s.LogEntries.Any(e => Test(e.Note))).Select(s => s.Index));
        q.Debug.UnionWith(q.All.Stages.Where(s => s.Followed.Any(Test) || s.Effects.Any(e => Test(e.Action) || Test(e.Property))).Select(s => s.Index));
        static bool Test(string? text) => text != null && (text.Contains("debug", NoCase) || text.Contains("quickstart", NoCase) || text.Contains("quick start", NoCase));
        return q;
    }

    StageEffectsResult Read(FormKey key, QuestStagesInfo info, IReadOnlyList<(int, int)>? stages, Func<FormKey, int, bool>? can) =>
        StageEffects.Build(new(look.Copies(key), look.Link, look.Scripts, stages) { Alias = AliasOf, Others = ScriptsOf, CanBeDone = can }, info);

    /// <summary>What the quest's record puts in an alias: a placed reference, or an NPC there is one of.</summary>
    string? AliasOf(FormKey quest, int alias)
    {
        if (!aliases.TryGetValue(quest, out var of))
        {
            of = aliases[quest] = new();
            if (look.Copies(quest).Select(c => c.Rec).OfType<IQuestGetter>().LastOrDefault(r => r.Aliases is { Count: > 0 }) is { } q)
                foreach (var a in q.Aliases.OfType<IQuestReferenceAliasGetter>())
                    if (!a.ForcedReference.IsNull) of.TryAdd((int)a.ID, a.ForcedReference.FormKey.ToString());
                    else if (!a.UniqueActor.IsNull) { of.TryAdd((int)a.ID, $"the actor {a.UniqueActor.FormKey}"); unique.Add(a.UniqueActor.FormKey); }
                    else if (a.CreateReferenceToObject is { Object.IsNull: false } o) madeFrom.TryAdd($"alias {a.ID} of {quest}", o.Object.FormKey.ToString());
        }
        return of.GetValueOrDefault(alias);
    }

    /// <summary>The scripts of a quest or of one of its aliases; null for any other record.</summary>
    IReadOnlyList<IScriptEntryGetter>? ScriptsOf(FormKey record, int alias) =>
        DataOf(record) is not { } data ? null : alias < 0 ? data.Scripts : data.Aliases.Where(a => a.Property.Alias == alias).SelectMany(a => a.Scripts).ToList();

    IQuestAdapterGetter? DataOf(FormKey quest)
    {
        var copies = look.Copies(quest);
        return copies.Count == 0 ? null : PartialQuest.Of(copies, PartialQuest.Say)?.InGame
               ?? copies.Select(c => c.Rec).OfType<IQuestGetter>().LastOrDefault(r => r.VirtualMachineAdapter != null)?.VirtualMachineAdapter;
    }

    /// <summary>The scripts of a quest and its aliases with code of their own for a stage that is set, which isn't read: some
    /// quests do all their work there. And those that can't be looked into.</summary>
    IEnumerable<string> Handlers(FormKey quest)
    {
        if (DataOf(quest) is not { } data) yield break;
        foreach (var name in data.Scripts.Concat(data.Aliases.SelectMany(a => a.Scripts)).Select(s => s.Name?.Trim() ?? "").Where(n => n != "").Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var (chain, _, problem) = StageEffects.Chain(name, look.Scripts);
            if (StageEffects.Find(chain, "OnStageSet").Count > 0) yield return $"what its script {SafeText.OneLine(name)} does when a stage is set (OnStageSet)";
            else if (problem != null) yield return $"what its script {SafeText.OneLine(name)} does when a stage is set: {problem}";
        }
    }

    // ---- deeds: what an effect does that another one can undo ----

    /// <summary>Verb: what is done. On, What: the keys of what it is done to and with.</summary>
    sealed record Deed(string Verb, string On, string What);

    /// <summary>What undoes each thing.</summary>
    static readonly Dictionary<string, string> Undo = new(StringComparer.Ordinal)
    {
        ["lock"] = "unlock", ["block"] = "unblock", ["ghost"] = "unghost", ["restrain"] = "unrestrain", ["disable"] = "enable", ["enable"] = "disable",
        ["join"] = "leave", ["leave"] = "join", ["give"] = "take", ["mark"] = "unmark", ["perk"] = "unperk", ["move"] = "back",
    };

    /// <summary>One key for a thing that can be named in two ways: an NPC by its placed reference or by an alias for the NPC, and
    /// a plugin's name in capitals or not.</summary>
    string? KeyOf(EffectValue? v) => v?.Key is not { } key ? null
        : (FormKey.TryFactory(key, out var k) && unique.Count > 0 && !IsPlayer(key) && look.ActorOf(k) is { } npc && unique.Contains(npc) ? $"the actor {npc}" : key).ToLowerInvariant();

    Deed? DeedOf(EffectCall c)
    {
        var name = c.Name.ToLowerInvariant();
        if (name.StartsWith("tryto", StringComparison.Ordinal)) name = name[5..];
        if (name.EndsWith("nowait", StringComparison.Ordinal)) name = name[..^6];
        if (KeyOf(c.On) is not { } on) return null;
        // an item given as an alias is taken back as the object the alias is made from
        var what = (c.Args.Count > 0 ? KeyOf(c.Args[0]) is { } key ? madeFrom.GetValueOrDefault(key) ?? key : c.Args[0].Number?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? c.Args[0].Text : "").ToLowerInvariant();
        var no = c.Args.Count > 0 && c.Args[0].Number == 0;
        return name switch
        {
            "addtofaction" => new("join", on, what), "removefromfaction" => new("leave", on, what),
            "addkeyword" => new("mark", on, what), "removekeyword" => new("unmark", on, what),
            "addperk" => new("perk", on, what), "removeperk" => new("unperk", on, what),
            "additem" or "addaliaseditem" => new("give", on, what), "removeitem" => new("take", on, what),
            "enable" or "enableall" => new("enable", on, ""), "disable" or "disableall" => new("disable", on, ""),
            "lock" => new(no ? "unlock" : "lock", on, ""), "unlock" => new("unlock", on, ""),
            "setopen" when !no => new("open", on, ""),
            "setghost" => new(no ? "unghost" : "ghost", on, ""), "setrestrained" => new(no ? "unrestrain" : "restrain", on, ""),
            "blockactivation" => new(no ? "unblock" : "block", on, ""),
            "moveto" when Marker(c.On.Text) => new(c.Args.Count > 0 && c.Args[0].Text.Contains("origin", NoCase) ? "back" : "move", on, ""),
            _ => null,
        };

        static bool Marker(string t) => t.Contains("marker", NoCase) || t.Contains("heading", NoCase) || t.Contains("arrival", NoCase);
    }

    sealed record Done(SkippedQuest Quest, int Stage, StageEffect Effect, EffectCall Call, Deed Deed);

    IEnumerable<Done> DeedsOf(SkippedQuest q, StageEffectsResult r) =>
        from s in r.Stages from e in s.Effects from w in Whole(e) where w.Call != null let d = DeedOf(w.Call) where d != null select new Done(q, s.Index, e, w.Call, d);

    /// <summary>An effect, and the call that is meant when that is in the function it calls.</summary>
    static string Say(StageEffect e, EffectCall c) => ReferenceEquals(e.Call, c) ? Words(e, false) : $"{Words(e, false)}, which does {Say(c)}";
    static string Say(EffectCall c) => $"{c.Name}({string.Join(", ", c.Args.Select(a => a.Text))})" + (c.On == null ? "" : $" on {c.On.Text}");

    // ---- the lists ----

    EffectValue Value(Told t) => new(t.Form is not { } f ? null : t.Alias < 0 ? f.ToString() : AliasOf(f, t.Alias) ?? $"alias {t.Alias} of {f}",
        t.Number ?? (t.Bool is { } b ? b ? 1 : 0 : null), t.Text);

    List<(EffectCall Call, string Place)> Mine() =>
        calls.Others.Where(c => Here(c.Sides)).Select(c => (new EffectCall(c.Name, null, c.On == null ? null : Value(c.On), c.Args.Select(Value).ToList()), c.Place)).ToList();

    void ShortLists()
    {
        var mine = Mine().Select(c => c.Call).ToList();
        var byMod = mine.Select(DeedOf).OfType<Deed>().ToHashSet();
        var run = quests.Values.SelectMany(q => DeedsOf(q, q.Run!)).ToList();
        var runs = run.Select(d => (d.Quest.Key, d.Deed)).ToLookup(x => x.Deed, x => x.Key);
        bool Elsewhere(Deed d, FormKey than) => byMod.Contains(d) || runs[d].Any(q => q != than);
        // what only a test stage opens isn't open in play: the game's own stages set a few of them
        var tests = run.Where(Tests).ToLookup(d => d.Deed);
        var given = run.Where(d => !Tests(d)).Select(d => d.Deed).Concat(byMod).ToHashSet();
        foreach (var q in quests.Values.OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase))
        {
            var all = DeedsOf(q, q.All).Where(d => !q.Debug.Contains(d.Stage)).ToList();
            var here = run.Where(d => d.Quest == q).ToList();
            if (q.Ended) LeftUndone(q, all, here, Elsewhere);
            if (q.Ended || calls.Quests.ContainsKey(q.Key)) NeverOpened(q, all, here, given, tests);
            if (objectives && q.Ended) Objectives(q, mine);
        }
    }

    void LongLists(FormKey? like)
    {
        var mine = Mine();
        // what the mod and the stages that run do, for the lists of what is missing
        var sigs = new HashSet<string>(mine.Select(c => Sig(c.Call)), StringComparer.OrdinalIgnoreCase);
        var effects = quests.Values.SelectMany(q => q.Run!.Stages.SelectMany(s => s.Effects.Select(e => (Quest: q, Stage: s.Index, Effect: e)))).ToList();
        foreach (var w in effects.SelectMany(x => Whole(x.Effect))) if (w.Call != null) sigs.Add(Sig(w.Call));
        bool DoneAnyway(SkippedQuest q, StageEffect e) => IsFlag(e) ? q.Ended : e.Call is { } c && (sigs.Contains(Sig(c)) || Target(q, e) is { } t && (QuestCalls.QuestCall(c.Name) switch
        {
            "SetStage" => c.Args is [{ Number: { } n }, ..] && t.Reached.Contains((int)n),
            "Start" => t.Started, "Stop" => t.Stopped, "CompleteQuest" => t.Completed, _ => false,
        }));

        foreach (var g in effects.GroupBy(x => x.Quest))
            Group(SkipList.AlsoDone, g.Key, g.Select(x => (x.Stage, x.Effect)), _ => null);
        Twice(effects, mine);
        foreach (var q in result.Quests.Where(q => q.Ended))
        {
            var never = q.Never.ToHashSet();
            var skipped = q.All.Stages.Where(s => never.Contains(s.Index)).SelectMany(s => s.Effects.Select(e => (s.Index, e))).ToList();
            var gone = CancelsOut(skipped.Select(x => x.e).ToList());
            Group(SkipList.Skipped, q, skipped, e => e.Kind == EffectKind.OwnStage ? "the quest's own stages" : DoneAnyway(q, e) ? "done by the mod or by a stage that runs" : gone.Contains(e) ? "undone by another skipped stage" : null);
        }
        if (like is { } l && Open(l) is { } example)
        {
            result.Like = example;
            Group(SkipList.LikeDoes, example, example.All.Stages.Where(s => !example.Debug.Contains(s.Index)).SelectMany(s => s.Effects.Select(e => (s.Index, e))),
                e => e.Kind == EffectKind.OwnStage ? "the quest's own stages" : IsFlag(e) ? "the quest's own end" : DoneAnyway(example, e) ? "done by the mod or by a stage that runs" : null);
        }
    }

    SkippedQuest? Target(SkippedQuest from, StageEffect e) =>
        e.Kind == EffectKind.OwnStage ? from : e.Call?.On?.Key is { } k && FormKey.TryFactory(k, out var key) ? quests.GetValueOrDefault(key) : null;

    /// <summary>A call by its name, what it runs on and its first argument: two calls with the same one do the same thing.</summary>
    string Sig(EffectCall c)
    {
        string One(EffectValue v) => KeyOf(v) ?? v.Number?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? v.Text;
        var name = c.Name.EndsWith("NoWait", NoCase) ? c.Name[..^6] : c.Name;
        return $"{name[(name.LastIndexOf('.') + 1)..]}|{(c.On == null ? "" : One(c.On))}|{(c.Args.Count == 0 ? "" : One(c.Args[0]))}";
    }

    void LeftUndone(SkippedQuest q, List<Done> all, List<Done> here, Func<Deed, FormKey, bool> elsewhere)
    {
        var seen = new HashSet<Deed>();
        foreach (var d in (partway ? all : here).OrderBy(d => d.Stage))
        {
            if (!Undo.TryGetValue(d.Deed.Verb, out var verb) || seen.Contains(d.Deed)) continue;
            var undo = d.Deed with { Verb = verb };
            if (elsewhere(undo, q.Key) || here.Any(x => x.Deed == undo && x.Stage >= d.Stage)) continue;
            var later = all.Where(x => x.Deed == undo && x.Stage > d.Stage && !q.Reached.Contains(x.Stage)).Select(x => x.Stage).Distinct().Order().ToList();
            if (later.Count == 0 && (verb != "unlock" || all.Any(x => x.Deed == undo))) continue;
            seen.Add(d.Deed);
            Add(SkipList.LeftUndone, q, [d.Stage], Say(d.Effect, d.Call), later.Count == 0 ? "no stage of the quest unlocks it" : $"only {StagesText(later)} would undo it, and {(later.Count == 1 ? "it never runs" : "they never run")}");
        }
    }

    /// <summary>A deed of one of the game's test stages that the mod doesn't set itself.</summary>
    static bool Tests(Done d) => d.Quest.Debug.Contains(d.Stage) && !d.Quest.Set.Contains(d.Stage);

    void NeverOpened(SkippedQuest q, List<Done> all, List<Done> here, HashSet<Deed> given, ILookup<Deed, Done> tests)
    {
        var never = q.Never.ToHashSet();
        bool Missing(Deed d)
        {
            var shut = d with { Verb = d.Verb switch { "unlock" => "lock", "unblock" => "block", "join" => "leave", "perk" => "unperk", _ => "shut" } };
            return !given.Contains(d) && !here.Any(x => x.Deed == shut) &&
                   // a stage that never runs locks it too, or a later one takes it back: nothing is missing
                   !all.Any(x => x.Deed == shut && (d.Verb is "unlock" or "unblock" ? never.Contains(x.Stage) : x.Stage > all.Where(y => y.Deed == d).Min(y => y.Stage)));
        }
        // one line for a door that is unlocked and opened
        foreach (var g in all.Where(d => never.Contains(d.Stage) && Opens(d.Deed)).Where(d => Missing(d.Deed)).GroupBy(d => d.Deed.Verb is "join" or "perk" ? d.Deed : new Deed("open", d.Deed.On, "")))
            Add(SkipList.NeverOpened, q, g.Select(x => x.Stage).Distinct().Order().ToList(), string.Join("; ", g.Select(x => Say(x.Effect, x.Call)).Distinct()),
                g.SelectMany(x => tests[x.Deed]).FirstOrDefault() is { } t ? $"no stage that runs does it, except stage {t.Stage} of {t.Quest.Name}, one of the game's test stages" : "no stage that runs does it",
                g.Key.Verb == "join" && g.First().Call.Args[0].Text.Contains("enem", NoCase) ? "factions that make the player an enemy" : null);   // which nobody misses

        static bool Opens(Deed d) => d.Verb is "unlock" or "unblock" or "open" || d.Verb is "join" or "perk" && IsPlayer(d.On);
    }

    /// <summary>An objective that a stage that runs shows, and that only a stage that never runs ends. mine: the mod's own
    /// calls.</summary>
    void Objectives(SkippedQuest q, List<EffectCall> mine)
    {
        // Objective null: CompleteAllObjectives and FailAllObjectives end every one
        (int? Objective, bool Shows)? Does(EffectCall c) =>
            c.Name.EndsWith("AllObjectives", NoCase) ? (null, false)
            : c.Name.StartsWith("SetObjective", NoCase) && c.Args is [{ Number: { } n }, ..] ? ((int)n, c.Name.StartsWith("SetObjectiveDisplayed", NoCase) && (c.Args.Count < 2 || c.Args[1].Number != 0))
            : null;
        bool OnIt(EffectCall c) => q.Key.ToString().Equals(c.On?.Key, NoCase);
        IEnumerable<(int Stage, int? Objective, bool Shows)> Of(StageEffectsResult r) =>
            from s in r.Stages from c in s.Objectives.Concat(s.Effects.SelectMany(Whole).Select(w => w.Call).OfType<EffectCall>().Where(OnIt)) let d = Does(c) where d != null select (s.Index, d.Value.Objective, d.Value.Shows);
        var byMod = mine.Where(OnIt).Select(Does).Where(d => d is { Shows: false }).Select(d => d!.Value.Objective).ToList();
        var (all, here) = (Of(q.All).Where(x => !q.Debug.Contains(x.Stage)).ToList(), Of(q.Run!).ToList());
        // a stage that ends the quest comes last, whatever its number
        var last = q.Run!.Stages.Where(s => s.Effects.SelectMany(Whole).Any(e => IsFlag(e) || e.Call is { } c && OnIt(c) && QuestCalls.QuestCall(c.Name) is "Stop" or "CompleteQuest")).Select(s => s.Index).ToHashSet();
        foreach (var g in (partway ? all : here).Where(x => x.Shows).GroupBy(x => x.Objective))
        {
            var from = g.Min(x => x.Stage);
            bool Ends((int Stage, int? Objective, bool Shows) x) => !x.Shows && (x.Objective ?? g.Key) == g.Key;
            if (here.Any(x => Ends(x) && (x.Stage >= from || last.Contains(x.Stage))) || byMod.Any(o => (o ?? g.Key) == g.Key)) continue;
            // the stage that ends it can have a lower number than the one that shows it
            var ends = all.Where(x => Ends(x) && !q.Reached.Contains(x.Stage)).Select(x => x.Stage).Distinct().Order().ToList();
            if (ends.Count > 0) Add(SkipList.LeftUndone, q, [from], $"shows objective {g.Key}", $"only {StagesText(ends)} would complete or hide it, and {(ends.Count == 1 ? "it never runs" : "they never run")}");
        }
    }

    /// <summary>What adds up when it is done twice: items, changed numbers, and functions of a script.</summary>
    void Twice(List<(SkippedQuest Quest, int Stage, StageEffect Effect)> effects, List<(EffectCall Call, string Place)> mine)
    {
        bool AddsUp(StageEffect e) => e.Call is { } c && Lasting(e) == null && (c.Engine == null && !c.Name.StartsWith("set ", NoCase) || c.Name.StartsWith("Mod", NoCase) || DeedOf(c)?.Verb == "give");
        var byMod = mine.ToLookup(c => Sig(c.Call), c => c.Place, StringComparer.OrdinalIgnoreCase);
        foreach (var g in effects.Where(x => AddsUp(x.Effect)).GroupBy(x => Sig(x.Effect.Call!), StringComparer.OrdinalIgnoreCase))
        {
            var (first, places) = (g.First(), byMod[g.Key].Distinct().Order(StringComparer.Ordinal).ToList());
            var stages = g.Select(x => (x.Quest, x.Stage)).Distinct().ToList();
            if (places.Count == 0 && stages.Count < 2) continue;
            Add(SkipList.Twice, first.Quest, stages.Where(s => s.Quest == first.Quest).Select(s => s.Stage).Order().ToList(), Words(first.Effect, false),
                "also done by " + string.Join(", ", places.Concat(stages.Where(s => s.Quest != first.Quest).Select(s => $"{s.Quest.Name} stage {s.Stage}")).DefaultIfEmpty("another of these stages")));
        }
    }

    /// <summary>The effects of skipped stages that leave things as they were: done and then undone, or a global set back to
    /// the value it starts with.</summary>
    HashSet<StageEffect> CancelsOut(List<StageEffect> effects)
    {
        var gone = new HashSet<StageEffect>(ReferenceEqualityComparer.Instance);
        foreach (var g in effects.Where(e => e.Call is { On.Key: not null } && e.Kind == EffectKind.Global && e.Call.Name.StartsWith("SetValue", NoCase)).GroupBy(e => e.Call!.On!.Key!))
            if (g.Last().Call!.Args is [{ Number: { } last }] && FormKey.TryFactory(g.Key, out var key) && look.Global(key) == last) gone.UnionWith(g);
        var deeds = effects.Where(e => e.Call != null).Select(e => (Effect: e, Deed: DeedOf(e.Call!)!)).Where(x => x.Deed != null).ToList();
        foreach (var g in deeds.GroupBy(x => (x.Deed.On, x.Deed.What, Pair: string.CompareOrdinal(x.Deed.Verb, Other(x.Deed.Verb)) < 0 ? x.Deed.Verb : Other(x.Deed.Verb)!)))
            if (Other(g.First().Deed.Verb) == g.Last().Deed.Verb) gone.UnionWith(g.Select(x => x.Effect));
        return gone;

        // null: nothing undoes it, such as a door that is opened
        static string? Other(string verb) => Undo.GetValueOrDefault(verb) ?? Undo.FirstOrDefault(x => x.Value == verb).Key;
    }

    /// <summary>One line for each thing that the stages do, with the stages that do it. skip: why one is only counted.</summary>
    void Group(SkipList list, SkippedQuest q, IEnumerable<(int Stage, StageEffect Effect)> effects, Func<StageEffect, string?> skip)
    {
        foreach (var g in effects.Where(x => list != SkipList.AlsoDone || x.Effect.Kind != EffectKind.OwnStage && !IsFlag(x.Effect))
                     .GroupBy(x => (x.Effect.Kind, Text: Words(x.Effect), Counted: Lasting(x.Effect) ?? skip(x.Effect))))
            result.Lines.Add(new(list, q.Key, q.Name, g.Select(x => x.Stage).Distinct().Order().ToList(), g.Key.Text, null, g.Key.Counted));
    }

    /// <summary>An effect in words. whole: with what the function it calls does, and whether it always runs.</summary>
    static string Words(StageEffect e, bool whole = true)
    {
        var text = e.Call == null || e.Kind == EffectKind.OwnStage ? e.Text() : Say(e.Call) + (e.Via == null ? "" : $", in {e.Via}") + (e.Note == null ? "" : $" ({e.Note})");
        if (!whole) return text;
        var inside = (e.Inside ?? []).Where(x => Lasting(x) == null).Select(x => x.Call == null ? $"a change to {x.Target}" : Say(x.Call)).Distinct().ToList();
        return text + (e.When == EffectWhen.OnlyIf ? " [only if]" : "") + (inside.Count == 0 ? "" : $", which does {string.Join("; ", inside)}");
    }

    void Add(SkipList list, SkippedQuest q, IReadOnlyList<int> stages, string effect, string? why, string? counted = null) =>
        result.Lines.Add(new(list, q.Key, q.Name, stages, effect, why, counted));

    internal static string StagesText(IReadOnlyList<int> stages) => $"stage{(stages.Count == 1 ? "" : "s")} {string.Join(", ", stages)}";

    // ---- what lasts ----

    static readonly string[] Talk = ["Show", "Say", "HelpMessage", "ResetTutorial", "TutorialSeen", "ResetHelpMessage"],
        Moment = ["EvaluatePackage", "StartTimer", "CancelTimer", "RegisterFor", "UnregisterFor", "Wait", "SetLookAt", "ClearLookAt", "Fade", "ApplyCrossFade", "ShakeCamera", "ShakeController",
            "SnapInto", "RequestAutosave", "RequestSave", "ForceFirstPerson", "ForceThirdPerson", "PrecacheCharGen", "StartCombat", "StopCombat", "Activate", "ForceMovement", "ClearForced"];

    /// <summary>Why an effect is counted and not listed, or null when it lasts.</summary>
    static string? Lasting(StageEffect e)
    {
        if (e.Kind == EffectKind.Scene) return "scenes";
        if (e.Kind == EffectKind.Move) return "moves";
        if (e.Kind == EffectKind.OtherObjective) return "objectives";
        if (e.Kind != EffectKind.Other) return null;
        // a change of an array or struct: by the names of the field and of what holds it, not by the value
        if (e.Call is not { } c) return $"{e.Action.Split(" = ")[0]} {e.Target}".Contains("Tutorial", NoCase) ? "messages and tutorials" : null;
        bool Is(string[] starts) => starts.Any(s => c.Name.StartsWith(s, NoCase));
        if (c.Name.Contains("Tutorial", NoCase) || Is(Talk)) return "messages and tutorials";
        if (c.Engine is "MusicType" or "WwiseEvent" or "SoundCategorySnapshot" || c.Name.Contains("Music", NoCase) || c.Name.StartsWith("Play", NoCase)) return "music and sound";
        return Is(Moment) || c.Engine is "InputEnableLayer" ? "things that pass by themselves" : null;
    }
}
