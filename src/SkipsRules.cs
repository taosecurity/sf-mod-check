// The checks of skips (0.43.0) that read more than a quest's own stages: the player moved or the screen faded, a scene that
// makes the player choose lines, what a stage pays, and records outside a quest that ask for a stage that never runs.
//
// A scene is read one step: its own actions, its script's fragments, and the scenes its actions start.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>A line of dialogue, scene or package and the conditions it has. Scene: the scene that it is or that it starts.</summary>
public sealed record Asker(FormKey Record, FormKey Quest, IReadOnlyList<IConditionGetter> Conditions, FormKey? Scene = null);

public sealed partial class StageReach
{
    const string PlayerBase = "the actor 000007:Starfield.esm";

    void Checks()
    {
        var movedBy = Mine().Where(c => c.Call.On?.Key is { } on && IsPlayer(on) && Moves(c.Call.Name)).Select(c => c.Place).Distinct().Order(StringComparer.Ordinal).ToList();
        foreach (var q in result.Quests)
        {
            foreach (var s in q.Run!.Stages) Scenes(q, s, movedBy);
            Pays(q);
        }
        Waited();
    }

    /// <summary>takes-player and talks-to-player for one stage.</summary>
    void Scenes(SkippedQuest q, StageEffectsStage s, List<string> movedBy)
    {
        var moved = new List<(bool Sure, string Text)>();
        foreach (var e in s.Effects)
            foreach (var w in Whole(e).Where(w => w.Call != null))
            {
                var sure = e.When != EffectWhen.OnlyIf && w.When != EffectWhen.OnlyIf;
                if (TakesPlayer(w.Call!)) moved.Add((sure, Say(e, w.Call!)));
                if (w.Kind != EffectKind.Scene || !w.Call!.Name.EndsWith("Start", NoCase)) continue;
                if (w.Call.On?.Key is { } key && FormKey.TryFactory(key, out var scene))
                {
                    if (look.Scene(scene) == null)
                    {
                        Add(SkipList.TalksToPlayer, q, [s.Index], Words(w, false) + If(sure), "the load order has no scene with this FormID, so nothing starts");
                        continue;
                    }
                    var (talks, moves) = Scene(scene, $"starts {w.Call.On.Text}", new());
                    if (talks != null) Add(SkipList.TalksToPlayer, q, [s.Index], talks + If(sure), "the player chooses lines in it");
                    if (moves != null) moved.Add((sure, moves));
                }
                else if (w.Call.On?.Empty == true)
                    Add(SkipList.TalksToPlayer, q, [s.Index], Words(w, false) + If(sure), "the record names no scene there");
            }
        // one line for a stage, with the first that isn't behind an if
        moved = moved.Distinct().OrderByDescending(m => m.Sure).ToList();
        if (moved.Count == 0) return;
        var more = new List<string>();
        if (moved.Count > 1) more.Add($"and {moved.Count - 1} more in this stage");
        if (movedBy.Count > 0) more.Add($"the mod moves the player too, in {string.Join(", ", movedBy)}");
        Add(SkipList.TakesPlayer, q, [s.Index], moved[0].Text + If(moved[0].Sure), more.Count == 0 ? null : string.Join("; ", more));

        static string If(bool sure) => sure ? "" : " [only if]";
    }

    /// <summary>The first scene, of this one and those its actions start, that has the player choose lines, and the first that
    /// moves the player or fades the screen. how: the way to this one.</summary>
    (string? Talks, string? Moves) Scene(FormKey key, string how, HashSet<FormKey> seen)
    {
        if (!seen.Add(key) || look.Scene(key) is not { } scene) return (null, null);
        var actions = scene.Actions ?? [];   // a scene can have none
        var talks = actions.Any(a => a is IPlayerDialogueSceneActionGetter) ? how : null;
        var script = StageEffects.OfScene(new([], look.Link, look.Scripts) { Alias = AliasOf, Others = ScriptsOf, CanBeDone = Can }, scene);
        foreach (var p in script.Problems) result.NotRead.Add($"scene {look.Link(new FormLink<ISceneGetter>(key))}: {p}");
        // the scene's own move actions name the player as -2
        var moves = actions.OfType<IMoveSceneActionGetter>().Any(a => a.AliasID == -2) ? $"{how}, which moves the player"
            : script.Effects.SelectMany(Whole).FirstOrDefault(w => w.Call != null && TakesPlayer(w.Call)) is { } effect ? $"{how}, whose script does {Say(effect.Call!)}" : null;
        foreach (var next in actions.OfType<IStartSceneActionGetter>().SelectMany(a => a.StartScenes).Select(x => x.STSCScene.IsNull ? x.LCEPScene : x.STSCScene).Where(x => !x.IsNull))
        {
            if (talks != null && moves != null) break;
            var then = Scene(next.FormKey, $"{how}, which starts {look.Link(next)}", seen);
            (talks, moves) = (talks ?? then.Talks, moves ?? then.Moves);
        }
        return (talks, moves);
    }

    static bool IsPlayer(string key) => key.Equals(StageEffects.PlayerKey, NoCase) || key.Equals(PlayerBase, NoCase);

    static bool Moves(string fn)
    {
        if (fn.StartsWith("TryTo", NoCase)) fn = fn[5..];
        return fn.StartsWith("MoveTo", NoCase) || fn.Equals("MoveNear", NoCase) || fn.Equals("SetPosition", NoCase) || fn.StartsWith("SnapInto", NoCase);
    }

    /// <summary>A call that moves the player or fades the screen out.</summary>
    static bool TakesPlayer(EffectCall c) =>
        c.On?.Key is { } on && IsPlayer(on) && Moves(c.Name) ||
        "Game".Equals(c.Engine, NoCase) && (c.Name.Equals("FadeOutGame", NoCase) && c.Args is [{ Number: not 0 }, ..] || c.Name.Equals("FastTravel", NoCase)) ||
        "ImageSpaceModifier".Equals(c.Engine, NoCase) && c.Name.StartsWith("Apply", NoCase) && c.On?.Text is { } t && t.Contains("fade", NoCase) && !t.Contains("fadein", NoCase) && !t.Contains("fadefrom", NoCase);

    /// <summary>What the record pays for a stage that runs.</summary>
    void Pays(SkippedQuest q)
    {
        if (look.Copies(q.Key).Where(c => c.Plugin.FileName == q.Info.StagesFrom).Select(c => c.Rec).OfType<IQuestGetter>().LastOrDefault() is not { } quest) return;
        foreach (var s in quest.Stages.Where(s => q.Reached.Contains(s.Index)))
            foreach (var (entry, r) in s.LogEntries.SelectMany(l => l.StageCompleteDatas.SelectMany(d => d.RewardDatas).Select(r => (l, r))))
            {
                string Amount(IFormLinkGetter<IGlobalGetter> l, string of) => look.Global(l.FormKey) is { } n ? $"{n.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} {of} ({look.Link(l)})" : $"{of} by {look.Link(l)}";
                var parts = new List<string>();
                if (!r.XpAwarded.IsNull) parts.Add(Amount(r.XpAwarded, "experience"));
                if (!r.BonusCredits.IsNull) parts.Add(Amount(r.BonusCredits, "credits"));
                parts.AddRange(r.Rewards.Where(x => !x.Item.IsNull).Select(x => $"{x.Count} x {look.Link(x.Item)}"));
                if (parts.Count > 0) Add(SkipList.PaysReward, q, [s.Index], "pays " + string.Join(", ", parts), r.Conditions.Count + entry.Conditions.Count > 0 ? "when its conditions hold" : null);
            }
    }

    /// <summary>So many records that are never used are more than a line here and there.</summary>
    const int Many = 10;

    /// <summary>Records outside a quest that is over, whose conditions ask for a stage of it that never runs.</summary>
    void Waited()
    {
        // a quest that is over, and one that the mod takes past some of its stages
        var over = result.Quests.Where(q => q.Ended || q.Set.Count > 0).ToDictionary(q => q.Key);
        if (over.Count == 0) return;
        var found = new List<(FormKey Quest, int Stage, bool Done, Asker Asker)>();
        foreach (var a in look.Askers())
        {
            var (can, asks) = Judge(a, null);
            foreach (var (q, stage, done) in asks.Where(x => x.Quest != a.Quest && x.Done != can && (x.Done || over[x.Quest].Ended) && Judge(a, x).Can != can).Distinct())
                found.Add((q, stage, done, a));
        }
        const string rest = "records that ask for a stage that never runs";
        var asked = found.ToLookup(x => (x.Quest, x.Stage, x.Done), x => x.Asker);
        foreach (var at in asked.OrderBy(x => x.Key.Done).ThenBy(x => x.Key.Quest, QuestCallsResult.ByName).ThenBy(x => x.Key.Stage))
        {
            if (at.Key.Done)
                // a stage that other lines ask not to be done is a choice of the game, which has lines for both
                Line(at.Key.Quest, at.Key.Stage, at.ToList(), "outside the quest can never be used, because the stage is never done",
                    at.Count() >= Many && 5 * asked[at.Key with { Done = false }].Count() <= at.Count() ? null : rest);
            else foreach (var g in at.GroupBy(Holds))
                Line(at.Key.Quest, at.Key.Stage, g.ToList(), g.Key ? "outside the quest can still hold the player in a scene, because the stage is never done" : "can still be used", g.Key ? null : rest);
        }

        bool Holds(Asker a) => a.Scene is { } s && ((Misread.SceneFlag)(uint)(look.Scene(s)?.Flags ?? 0)).HasFlag(Misread.SceneFlag.PreventPlayerExitDialogue);

        void Line(FormKey quest, int stage, List<Asker> records, string what, string? counted) =>
            Add(SkipList.StillWaitedFor, over[quest], [stage], $"{records.Count} {(records.Count == 1 ? "record" : "records")} {what}",
                string.Join(", ", records.Take(3).Select(r => $"[{r.Record}]")) + (records.Count > 3 ? " and more" : ""), counted);

        // whether the record can be used. as if this stage were done, and with it the others that the record needs done; what
        // the record needs not done stays so
        (bool Can, List<(FormKey Quest, int Stage, bool Done)> Asks) Judge(Asker a, (FormKey Quest, int Stage, bool Done)? given)
        {
            var asks = new List<(FormKey, int, bool)>();
            var (can, any) = (true, false);   // any: the block of ORs so far holds or may hold
            foreach (var c in a.Conditions)
            {
                var (answer, ask) = Answer(c);
                if (ask is { } x) asks.Add(x);
                any |= (ask is not { } y || given is not { } g ? answer : (y.Item1, y.Item2) == (g.Quest, g.Stage) ? y.Item3 : y.Item3 && g.Done ? true : answer) != false;
                if (c.Flags.HasFlag(Condition.Flag.OR)) continue;
                can &= any;
                any = false;
            }
            return (can, asks);
        }

        // what a condition comes to at the end of the mod's work, null when it can't be told; and the never-run stage it asks for
        (bool? Answer, (FormKey, int, bool)? Ask) Answer(IConditionGetter c)
        {
            if (c is not IConditionFloatGetter { ComparisonValue: var v } || c.Data.UseAliases || c.Data.UsePackageData) return (null, null);
            bool? Is(bool value) => StageTest.Compare(c.CompareOperator, value ? 1 : 0, v);
            switch (c.Data)
            {
                case IGetStageDoneConditionDataGetter d when over.TryGetValue(d.FirstParameter.Link.FormKey, out var q):
                    if (q.Reached.Contains(d.SecondParameter)) return (Is(true), null);
                    return !q.Never.Contains(d.SecondParameter) || !q.Ended && d.SecondParameter > q.Set.Max ? (null, null) : (Is(false), Is(true) == Is(false) ? null : (q.Key, d.SecondParameter, Is(true) == true));
                case IGetQuestRunningConditionDataGetter r when over.ContainsKey(r.FirstParameter.Link.FormKey): return (over[r.FirstParameter.Link.FormKey].Ended ? Is(false) : null, null);
                case IGetQuestCompletedConditionDataGetter k when over.TryGetValue(k.FirstParameter.Link.FormKey, out var q): return (q.Ended ? Is(q.Completed) : null, null);
                default: return (null, null);
            }
        }
    }
}
