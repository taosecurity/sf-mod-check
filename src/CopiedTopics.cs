// The copied-topic checks (0.36.0): part of `check`. A dialogue topic copied from another quest can keep two things of
// the original that still resolve, so the links check passes them:
//   topic-info-list      ERROR: the topic's list of lines (TIFL) names lines that sit under another topic. None of
//                        Starfield.esm's 63,460 topics with a list does (2026-12-21).
//   topic-group-shared   WARNING: a group header (an INFO other lines name as their dialogue group) that has lines of its own but
//                        still links a master's shared line (SharedDialog), as a header copied from one that plays
//                        another NPC's shared group does. One of Starfield.esm's 8,614 headers with lines does it too,
//                        and what the game plays then is not proven, so it is not an ERROR.
// Which topic holds a line comes from the files' own group layout (Checker.LinkPass, RawWalker.CurrentTopic), in the
// plugin and in every master. For an official plugin the findings go to the log only.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

public static class CopiedTopics
{
    /// <summary>The lines the topics list, as Checker keys them: the raw pass over the files looks up their topics.</summary>
    public static HashSet<(string, uint)> Listed(IEnumerable<IMajorRecordGetter> records, Func<FormKey, (string, uint)> key) =>
        records.OfType<IDialogTopicGetter>().SelectMany(t => t.TopicInfoList ?? []).Where(l => !l.IsNull).Select(l => key(l.FormKey)).ToHashSet();

    /// <summary>Runs both checks on the plugin's records. topicsOf gives the topics a line sits under, in any file
    /// (none for a line that doesn't exist: the links check reports it).</summary>
    public static void Check(ModKey self, IReadOnlyList<IMajorRecordGetter> records, Func<FormKey, IReadOnlyCollection<FormKey>> topicsOf,
        Func<IMajorRecordGetter, string> name, Action<string, string, string> add)
    {
        var official = Checker.IsOfficial(self.FileName.String);
        int topics = 0, badTopics = 0, headers = 0, badHeaders = 0;
        void Report(string text, Action<string> say)
        {
            text = SafeText.OneLine(text);
            if (official) Log.Write($"copied topics: {text} (official plugin: log only)");
            else say(text);
        }

        foreach (var t in records.OfType<IDialogTopicGetter>())
        {
            var listed = (t.TopicInfoList ?? []).Where(l => !l.IsNull).Select(l => l.FormKey).Distinct().ToList();
            if (listed.Count == 0) continue;
            topics++;
            var foreign = listed.Where(l => topicsOf(l) is { Count: > 0 } at && !at.Contains(t.FormKey)).ToList();
            if (foreign.Count == 0) continue;
            badTopics++;
            // the topic's own lines go to the log only: `clean` can remove one, and its check proof takes a changed ERROR for a new one
            Log.Write($"copied topics: {SafeText.OneLine(name(t))}: {t.Responses.Count(i => !listed.Contains(i.FormKey))} of its own {Lines(t.Responses.Count)} not in its list");
            Report($"{name(t)}: its list of lines (TIFL) names {Lines(foreign.Count)} that {(foreign.Count == 1 ? "belongs" : "belong")} to another topic: " +
                   string.Join(", ", foreign.Take(3).Select(l => $"{l} (in topic {topicsOf(l).First()})")) + (foreign.Count > 3 ? $" and {foreign.Count - 3} more" : ""),
                   text => add("ERROR", "topic-info-list", text));
        }

        var infos = records.OfType<IDialogResponsesGetter>().ToList();
        var members = infos.Where(i => !i.DialogGroup.IsNull && i.DialogGroup.FormKey != i.FormKey).ToLookup(i => i.DialogGroup.FormKey);
        foreach (var h in infos)
        {
            var own = members[h.FormKey].Count();
            if (own == 0) continue;
            headers++;
            if (h.FormKey.ModKey != self || h.SharedDialog.IsNull || h.SharedDialog.FormKey.ModKey == self) continue;
            badHeaders++;
            Report($"{name(h)}: the header of a dialogue group with {Lines(own)} of its own still links the shared line {h.SharedDialog.FormKey}" +
                   (topicsOf(h.SharedDialog.FormKey).Select(k => $" (in topic {k})").FirstOrDefault() ?? ""),
                   text => add("WARNING", "topic-group-shared", text));
        }
        Log.Write($"copied topics: {topics} topic(s) with a list of lines, {badTopics} with another topic's line; " +
                  $"{headers} group header(s) with lines of their own, {badHeaders} with a master's shared line");
    }

    static string Lines(int n) => n == 1 ? "1 line" : $"{n} lines";
}
