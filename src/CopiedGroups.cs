// `copy --as-new` and dialogue groups (0.43.0). A dialogue line can name a group (GNAM), which is another line of the same topic that has no words
// and holds conditions and play flags for all lines of the group. A line that goes into a new topic leaves its group behind when the group's line
// isn't copied into that topic too: it can be a master's, which copy can't take from there. Such a copy gets no group and the report says so, because a
// group of another topic is check's line-group ERROR.
//   What the game's files hold (2027-01-01): 47,783 of Starfield.esm's 126,347 lines name a group and the others have no GNAM at all (none has an
//   empty one). 5,719 of its 8,614 group lines have conditions, and all but one have no words.
// A line copied as new under the topic it is in keeps its group.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

static class CopiedGroups
{
    const string Group = "GNAM";
    internal static readonly IReadOnlySet<string> Field = new HashSet<string> { Group };

    /// <summary>The group that a copied line leaves behind; null when it has none or keeps it. Both the copy and its proof ask this.</summary>
    /// <param name="fields">the line's fields in the donor</param>
    internal static FormKey? Left(CopiedRecord line, IReadOnlyCollection<CopiedRecord> copied, IEnumerable<(string Sig, byte[] Data)> fields, LinkPlaces.Source donor)
    {
        if (line.Rec.Sig != "INFO" || line.Parent is not { NewTopic: true }) return null;
        if (fields.FirstOrDefault(f => f.Sig == Group).Data is not { Length: 4 } data || BitConverter.ToUInt32(data) is var number && number == 0) return null;
        var (file, local) = donor.Decode(number);
        var group = new FormKey(ModKey.FromFileName(file), local);
        return copied.Any(c => c.Key == group && c.Parent == line.Parent) ? null : group;
    }

    /// <summary>Takes the group out of each line that leaves it behind, in the fields and the links that the copies are made from.</summary>
    /// <param name="all">every record of the donor, in file order</param>
    internal static void Leave(CopyOutcome outcome, LinkPlaces.Source donor, Dictionary<FormKey, LinkPlaces.Found> links, List<RawRecord> all)
    {
        // the lines that the donor holds under each topic, its own or a master's: they come right after the topic
        var held = new Lazy<HashSet<(long Topic, FormKey Line)>>(() =>
        {
            var lines = new HashSet<(long, FormKey)>();
            long topic = 0;
            foreach (var r in all)
                if (r.Sig != "INFO") topic = r.Offset;
                else lines.Add((topic, KeyOf(r.FormId)));
            return lines;
        });
        FormKey KeyOf(uint number) => donor.Decode(number) is var (file, local) ? new(ModKey.FromFileName(file), local) : default;
        foreach (var line in outcome.Copied)
        {
            var record = donor.Records[line.Key];
            if (Left(line, outcome.Copied, record.Fields, donor) is not { } group) continue;
            // one that was named and refused is no help
            outcome.Ungrouped[line] = (group, held.Value.Contains((line.Parent!.Rec.Offset, group)) && !outcome.LeftOut.Any(l => l.Record.Key == group));
            int at = record.Fields.FindIndex(f => f.Sig == Group);
            List<LinkPlaces.Place> Without(List<LinkPlaces.Place> places) =>
                places.Where(p => p.Field != at).Select(p => p.Field > at ? p with { Field = p.Field - 1 } : p).ToList();
            links[line.Key] = links[line.Key] with { Links = Without(links[line.Key].Links), Unplaced = Without(links[line.Key].Unplaced) };
            donor.Records[line.Key] = record.Without(Field);
            Log.Write($"copy: {line.Shown}: its dialogue group {group} isn't copied into the new topic, so the copy has none");
        }
    }

    /// <summary>A line as its copy must read: without a group.</summary>
    internal static IMajorRecordGetter Ungrouped(IMajorRecordGetter line)
    {
        var copy = (DialogResponses)PatchCommand.CopyOf(line);
        copy.DialogGroup.Clear();
        return copy;
    }

    /// <summary>The most groups that the report names one by one.</summary>
    const int Listed = 5;

    /// <summary>One sentence for each group that copied lines left behind, and where its conditions are; for the groups after the first five, one with their number.</summary>
    internal static IEnumerable<string> Notes(CopyOutcome outcome)
    {
        var groups = outcome.Copied.Where(outcome.Ungrouped.ContainsKey).GroupBy(r => (outcome.Ungrouped[r].Group, outcome.Ungrouped[r].Held, r.Parent)).ToList();
        foreach (var some in groups.Take(Listed))
        {
            var lines = some.ToList();
            var (one, group) = (lines.Count == 1, some.Key.Group);
            var named = LinesCommand.Quoted(group.ToString());
            yield return SafeText.OneLine($"the {(one ? "copy" : "copies")} of {string.Join(", ", lines.Take(3).Select(l => l.Shown))}{(lines.Count > 3 ? $" and {lines.Count - 3} more" : "")} {(one ? "has" : "have")} no dialogue group, " +
                $"because the group {group} isn't copied into the new topic. The group's conditions and flags (who says its lines and when, and whether they play at random) don't count for {(one ? "it" : "them")}: " +
                $"`sf-mod-check find {named} --plugin {LinesCommand.Quoted(outcome.Input)} --full` shows them, so that you can give {(one ? "the new line" : "the new lines")} the ones you want." +
                (some.Key.Held ? $" To keep the group, copy it too: --record {named}." : ""));
        }
        if (groups.Skip(Listed).ToList() is { Count: > 0 } more && more.Sum(g => g.Count()) is var n)
            yield return $"{n} {(n == 1 ? "line" : "lines")} of {more.Count} more {(more.Count == 1 ? "group" : "groups")} {(n == 1 ? "has" : "have")} no dialogue group either: with --json, withoutGroup names each line and its group.";
    }
}
