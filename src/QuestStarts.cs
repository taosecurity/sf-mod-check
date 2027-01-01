// Two quest checks (0.43.0): part of `check`.
//   waits-for-alias    WARNING: a quest that starts with the game has a required alias that it takes from another quest (External), and that other
//                      quest's alias is optional. It can be empty when the game starts, and a quest with an empty required alias doesn't start.
//                      Nothing starts it again later.
//   never-completed    WARNING: a script of the plugin asks whether a quest is completed (IsCompleted), and nothing completes that quest: no stage of
//                      it has the flag "Complete Quest", and no script calls CompleteQuest on it. The answer is always no.
//                      A function that also asks for the quest's stage (GetStage, GetStageDone, IsStageDone) is left out: it has another way to tell.
// Scripts are read as the quest-stage check reads them. When the quest behind a call can't be told, or a script that could complete it can't be read,
// nothing is said. What a master's copy of the record has already is left out of both: it is that master's and not the plugin's. For an official plugin the findings go to the log only.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

public static class QuestStarts
{
    /// <summary>waits-for-alias.</summary>
    /// <param name="questOf">a quest as the game builds it, or null</param>
    /// <param name="earlier">the masters' copies of a record</param>
    /// <param name="mastersQuestOf">a quest as the masters alone build it, or null</param>
    public static void Aliases(IEnumerable<IQuestGetter> quests, Func<FormKey, IQuestGetter?> questOf, Func<IMajorRecordGetter, IEnumerable<IMajorRecordGetter>> earlier,
        Func<FormKey, IQuestGetter?> mastersQuestOf, Func<IMajorRecordGetter, string> name, Action<string, string, string> add)
    {
        int started = 0, external = 0;
        static bool Starts(IQuestGetter q) => !q.IsDeleted && q.Data?.Flags.HasFlag(Quest.Flag.StartGameEnabled) == true;
        static (IQuestGetter Quest, Alias Theirs)? Waits(Alias mine, Func<FormKey, IQuestGetter?> questOf) =>
            mine is { From: { } from, FromId: { } id } && !mine.Flags.HasFlag(AQuestAlias.Flag.Optional) && questOf(from) is { } other
            && AliasesOf(other).FirstOrDefault(a => a.Id == id) is { } theirs && theirs.Flags.HasFlag(AQuestAlias.Flag.Optional) ? (other, theirs) : null;
        foreach (var q in quests.Where(Starts))
        {
            started++;
            foreach (var mine in AliasesOf(q))
            {
                if (mine is not { From: not null, FromId: not null }) continue;
                external++;
                if (Waits(mine, questOf) is not var (other, theirs)) continue;
                if (earlier(q).OfType<IQuestGetter>().Where(Starts).Any(c => AliasesOf(c).Any(a => a.Id == mine.Id && a.From == mine.From && a.FromId == mine.FromId && Waits(a, mastersQuestOf) != null)))
                {
                    Log.Write($"waits for alias: {name(q)}: its alias {mine.Id} waits in a master's copy too");
                    continue;
                }
                add("WARNING", "waits-for-alias", SafeText.OneLine($"{name(q)} starts with the game, and its alias {mine.Id} ({mine.Name}) has to be filled from alias {theirs.Id} ({theirs.Name}) of {name(other)}, " +
                    "which is optional: when that one is empty at the start of a game, the quest doesn't start, and nothing tries again"));
            }
        }
        Log.Write($"waits for alias: {started} quest(s) start with the game, {external} alias(es) of theirs come from another quest");
    }

    /// <summary>An alias for a reference or a location, and the other quest's alias that it is filled from.</summary>
    sealed record Alias(uint Id, string Name, AQuestAlias.Flag Flags, FormKey? From, int? FromId);

    static IEnumerable<Alias> AliasesOf(IQuestGetter q)
    {
        foreach (var a in q.Aliases ?? [])
        {
            if (a is IQuestReferenceAliasGetter r) yield return new(r.ID, r.Name ?? "", r.Flags ?? 0, r.External is { Quest.IsNull: false } x ? x.Quest.FormKey : null, r.External?.AliasID);
            if (a is IQuestLocationAliasGetter l) yield return new(l.ID, l.Name ?? "", l.Flags ?? 0, l.ExternalAliasLocation is { Quest.IsNull: false } y ? y.Quest.FormKey : null, l.ExternalAliasLocation?.AliasID);
        }
    }

    /// <summary>One call of IsCompleted or CompleteQuest in a script on a record: the quest it goes to, null when that can't be told.</summary>
    readonly record struct QuestCall(string Script, string Function, FormKey? Quest, bool Completes);

    /// <summary>never-completed.</summary>
    /// <param name="earlier">the masters' copies of a record</param>
    /// <param name="copies">every copy of a quest, in the plugin and its masters</param>
    /// <param name="others">every quest of the masters that can name a quest, read only when nothing in the plugin and in the quest itself completes it</param>
    /// <param name="questOfLine">the quest of each line of the plugin</param>
    public static void Completed(IReadOnlyList<IMajorRecordGetter> records, Func<IMajorRecordGetter, IEnumerable<IMajorRecordGetter>> earlier, Func<FormKey, IEnumerable<IQuestGetter>> copies, Func<FormKey, IEnumerable<IQuestGetter>> others,
        Dictionary<FormKey, FormKey> questOfLine, Func<string, (PexFile? Pex, string? Problem)> scripts,
        Func<IMajorRecordGetter, string> name, Action<string, string, string> add)
    {
        var asked = new Dictionary<FormKey, List<QuestCall>>();
        var completed = new HashSet<FormKey>();
        int unknown = 0, unread = 0;
        foreach (var r in records)
        {
            List<QuestCall>? before = null;
            // the same question in a script that a master's copy of the record has too
            bool Before(QuestCall call) => (before ??= earlier(r).SelectMany(c => ScriptStructLinks.Entries(c).SelectMany(e => { Calls(c, e.Entry, e.Place, questOfLine, scripts, out var its); return its; })).ToList())
                .Any(b => !b.Completes && b.Quest == call.Quest && b.Script.Equals(call.Script, StringComparison.OrdinalIgnoreCase));
            foreach (var (entry, place) in ScriptStructLinks.Entries(r))
            {
                if (!Calls(r, entry, place, questOfLine, scripts, out var calls)) unread++;
                foreach (var call in calls)
                    if (call.Quest is not { } quest) { if (call.Completes) unknown++; }
                    else if (call.Completes) completed.Add(quest);
                    else if (!Before(call)) (asked.TryGetValue(quest, out var l) ? l : asked[quest] = []).Add(call);
            }
        }
        int found = 0;
        foreach (var (quest, calls) in asked)
        {
            if (completed.Contains(quest) || copies(quest).ToList() is not { Count: > 0 } all) continue;
            if (all.SelectMany(q => q.Stages).SelectMany(s => s.LogEntries).Any(l => l.Flags?.HasFlag(QuestLogEntry.Flag.CompleteQuest) == true)) continue;
            bool own = false, missing = unknown > 0 || unread > 0;
            void Look(IQuestGetter q, Func<IScriptEntryGetter, bool> wanted)
            {
                foreach (var (entry, place) in ScriptStructLinks.Entries(q).Where(e => wanted(e.Entry)))
                {
                    missing |= !Calls(q, entry, place, questOfLine, scripts, out var its);
                    own |= its.Any(c => c.Completes && (c.Quest is null || c.Quest == quest));
                }
            }
            // the quest's own scripts, in every copy, and the scripts of the game's other quests that have this one in a property (MQ103 completes MQ102 so)
            foreach (var q in all) Look(q, _ => true);
            if (!own && !missing)
                foreach (var q in others(quest).Where(q => q.FormKey != quest)) Look(q, e => e.Properties.OfType<IScriptObjectPropertyGetter>().Any(p => p.Object.FormKey == quest));
            Log.Write($"never completed: {name(all[0])} has no stage that completes it; its own scripts and those of the quests that name it {(own ? "do" : "don't")}{(missing ? ", and not all could be read" : "")}; {unknown} call(s) of CompleteQuest on an unknown quest, {unread} script(s) not read");
            if (own || missing) continue;
            found++;
            add("WARNING", "never-completed", SafeText.OneLine($"script {string.Join(", ", calls.Select(c => $"{c.Script} ({c.Function})").Distinct())} asks whether {name(all[0])} is completed, but nothing completes that quest: " +
                $"none of its {all.SelectMany(q => q.Stages).Select(s => s.Index).Distinct().Count()} stages has the flag \"Complete Quest\", and no script read calls CompleteQuest on it. So the answer is always no"));
        }
        Log.Write($"never completed: {asked.Count} quest(s) asked about, {found} never completed");
    }

    /// <summary>The calls of IsCompleted and CompleteQuest in a script on a record and in the scripts it extends. False when one of them can't be read.</summary>
    static bool Calls(IMajorRecordGetter on, IScriptEntryGetter entry, string place, Dictionary<FormKey, FormKey> questOfLine, Func<string, (PexFile? Pex, string? Problem)> scripts,
        out List<QuestCall> found)
    {
        found = [];
        var filled = ScriptStructLinks.Filled(entry);
        FormKey? self = on is IQuestGetter && !place.StartsWith("alias", StringComparison.Ordinal) ? on.FormKey : null;
        FormKey? owner = on switch
        {
            IQuestGetter => on.FormKey,
            IDialogResponsesGetter => questOfLine.TryGetValue(on.FormKey, out var q) ? q : null,
            ISceneGetter s => s.Quest.FormKeyNullable,
            IPackageGetter p => p.OwnerQuest.FormKeyNullable,
            _ => null,
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var script = entry.Name?.Trim() ?? ""; script != "" && seen.Add(script);)
        {
            if (scripts(script).Pex?.Objects.FirstOrDefault() is not { } o) return false;
            foreach (var f in o.Functions().Where(f => f.Code.Any(i => i.Name is "callmethod" or "callparent" && i.Args[0].Text.ToLowerInvariant() is "completequest" or "iscompleted")))
            {
                // the quest that each variable of the function holds
                var holds = new Dictionary<string, FormKey?>(StringComparer.OrdinalIgnoreCase);
                FormKey? Quest(PexValue v) => !v.IsIdent ? null : v.Text.Equals("self", StringComparison.OrdinalIgnoreCase) ? self
                    : holds.TryGetValue(v.Text, out var q) ? q : ScriptStructLinks.Held(o, v.Text, filled);
                var asks = new List<QuestCall>();
                var staged = new HashSet<FormKey>();
                foreach (var i in f.Code)
                {
                    if (i.Name is "assign" or "cast") { holds[i.Args[0].Text] = Quest(i.Args[1]); continue; }
                    if (i.Name == "propget") { holds[i.Args[2].Text] = i.Args[1].Text.Equals("self", StringComparison.OrdinalIgnoreCase) && filled.TryGetValue(i.Args[0].Text, out var fk) ? fk : null; continue; }
                    if (i.Name is "callmethod" or "callparent")
                    {
                        var method = i.Args[0].Text;
                        var target = i.Name == "callparent" ? self : Quest(i.Args[1]);
                        switch (method.ToLowerInvariant())
                        {
                            case "completequest": found.Add(new(script, f.Name, target, true)); break;
                            case "iscompleted": asks.Add(new(script, f.Name, target, false)); break;
                            case "getstage" or "getstagedone" or "isstagedone" when target is { } quest: staged.Add(quest); break;
                        }
                        holds[i.Args[^1].Text] = method.Equals("GetOwningQuest", StringComparison.OrdinalIgnoreCase) ? owner : null;
                        continue;
                    }
                    if (i.Name == "callstatic") holds[i.Args[2].Text] = null;
                    else if (i.Args.Count > 0 && i.Args[0].IsIdent && i.Name is not ("jmpt" or "jmpf" or "return")) holds[i.Args[0].Text] = null;
                }
                found.AddRange(asks.Where(a => a.Quest is not { } quest || !staged.Contains(quest)));
            }
            script = o.Parent;
        }
        return true;
    }
}
