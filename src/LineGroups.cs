// The line-group check (0.43.0): part of `check`. A dialogue line can name a dialogue group (DialogGroup), which is another line that
// heads the group and sits under the same topic. A line copied or moved to another topic can keep the group of the topic it came from.
//   ERROR    the line's group sits under another topic
// A group that doesn't exist is the links check's ERROR, so it isn't said twice.
//   What the game's files hold (2026-12-30): 61,464 lines in the 12 official plugins name a group, and each one sits under the line's own topic.
// Which topic holds a line comes from the files' own group layout, as for CopiedTopics. For an official plugin the findings go to the log only.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

public static class LineGroups
{
    /// <summary>The groups that lines name.</summary>
    public static IEnumerable<FormKey> Named(IEnumerable<IMajorRecordGetter> records) =>
        records.OfType<IDialogResponsesGetter>().Where(i => !i.DialogGroup.IsNull).Select(i => i.DialogGroup.FormKey);

    /// <summary>One ERROR for each line whose group sits under another topic. topicsOf gives the topics a line sits under, in any file (none for a
    /// line that doesn't exist).</summary>
    public static void Check(IEnumerable<IMajorRecordGetter> records, Func<FormKey, IReadOnlyCollection<FormKey>> topicsOf,
        Func<IMajorRecordGetter, string> name, Action<string, string, string> add)
    {
        int lines = 0, wrong = 0;
        foreach (var topic in records.OfType<IDialogTopicGetter>())
            foreach (var line in topic.Responses.Where(l => !l.DialogGroup.IsNull))
            {
                lines++;
                if (topicsOf(line.DialogGroup.FormKey) is not { Count: > 0 } at || at.Contains(topic.FormKey)) continue;
                wrong++;
                var text = SafeText.OneLine($"{name(line)} in topic {name(topic)}: its dialogue group {line.DialogGroup.FormKey} belongs to another topic ({at.First()}). " +
                                            "In the game's own plugins a line and its group always have the same topic");
                add("ERROR", "line-group", text);
            }
        Log.Write($"line groups: {lines} line(s) name a dialogue group, {wrong} of them another topic's");
    }
}
