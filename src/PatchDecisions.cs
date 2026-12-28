// patch-decisions.json (0.41.0): what one `patch` run decided, as data, so that a program can show it. Written with patch-report.md,
// from the same plan, so their numbers are the same. For each record with a change to decide on: every field in which the plugins' copies
// differ, each plugin's value, the value the patch has and why, and for each other value the --choices line that takes it.
//
// decision, for a field:
//   forwarded     a lost change is brought back
//   merged        the plugins' lists (or a quest's scripts) are merged entry by entry
//   winner-kept   two plugins changed it, and the value the game uses today stays
//   picked        a --pick or a line of the --choices file decided
//   today         this run brings back no change in it, so the value the game uses today stays
//   taken-along   it isn't today's value, though no lost change is brought back in it: why names the rule and the plugin
using Mutagen.Bethesda.Plugins;
using SfModCheck.Conflict;

namespace SfModCheck;

public static class PatchDecisions
{
    public const int Schema = 1;
    public const string FileName = "patch-decisions.json";

    /// <summary>One plugin's value of a field. Text: null when its copy is partial and doesn't set the field. Line: the choice that takes it, null when the patch has this value.</summary>
    public sealed record Value(string Plugin, string? Text, bool SameAsPatch, string? Line);
    /// <summary>A field in which the copies differ. Name is Mutagen's, as in the plan. Along: why the patch has another value than today's when nothing in the plan says so.</summary>
    public sealed record Field(string Name, string InPatch, List<Value> Values, bool Picked, string? Along = null);
    /// <summary>A record the run worked out, in the patch or not. Taken: what came from other plugins' copies.</summary>
    public sealed record Record(FormKey FormKey, string RecordType, string? EditorID, List<Field> Fields, List<PatchCommand.ForwardedField> Taken);

    static string Kind(PatchCommand.ChoiceField c) => c.Merged ? "merged" : c.Picked ? "picked" : c.Forward ? "later-change-used" : "winner-kept";

    public static void Write(string path, string version, PatchCommand.Plan plan, LoadOrderSetup lo, string? patchName, IReadOnlyList<string> masters, string? choicesFile, IEnumerable<UnusedChoice> unused)
    {
        var inPatch = plan.Records.ToDictionary(r => r.FormKey);
        var left = plan.NotBuilt.Select(n => n.FormKey).ToHashSet();
        var rows = plan.Choices.ToLookup(c => (c.FormKey, c.Field));
        // in the patch unchanged, as a parent of patched records: nothing of it was decided
        bool ParentOnly(Record r) => inPatch.GetValueOrDefault(r.FormKey) is { Parent: true };

        object FieldJson(Record r, Field f)
        {
            var taken = r.Taken.Where(t => t.Field == f.Name).ToList();
            var its = rows[(r.FormKey, f.Name)].ToList();
            var decision = f.Picked || taken.Any(t => t.Picked) || its.Any(c => c.Picked && !c.Merged) ? "picked"
                : taken.Any(t => t.Merged) || its.Any(c => c.Merged) ? "merged"
                : taken.Count > 0 ? "forwarded" : its.Count > 0 ? "winner-kept" : f.Along is not null ? "taken-along" : "today";
            var why = its.Select(c => c.Text).Distinct().Concat(taken.Where(t => !t.Picked).Select(t => $"from {t.From}{(t.Text.Length > 0 ? $": {t.Text}" : "")}")).ToList();
            if (why.Count == 0) why.Add(f.Along ?? (decision == "picked" ? "picked, and it is the value the game uses today" : "this run brings back no change in this field, so the value the game uses today stays"));
            return new
            {
                field = Misread.NameOf(r.RecordType, f.Name), decision, choice = its.Count > 0, why = SafeText.OneLine(string.Join("; ", why)), patchValue = SafeText.OneLine(f.InPatch),
                takenFrom = inPatch.GetValueOrDefault(r.FormKey) is { Parent: false } ? taken.Select(t => new { plugin = t.From, what = SafeText.OneLine(t.Text), picked = t.Picked }).ToList() : [],
                choices = its.Select(c => new { kind = Kind(c), winner = c.Winner, other = c.Other, text = SafeText.OneLine(c.Text) }),
                values = f.Values.Select(v => new { plugin = v.Plugin, value = SafeText.OneLine(v.Text), sameAsPatch = v.SameAsPatch, choicesLine = v.Line }),
            };
        }

        // a record that was worked out and then refused has its row in notBuilt; one that is in the patch only as a parent has no fields
        var worked = plan.Decided.Where(r => inPatch.ContainsKey(r.FormKey) || !left.Contains(r.FormKey)).ToList();
        worked.AddRange(plan.Records.ExceptBy(worked.Select(r => r.FormKey), r => r.FormKey).Select(r => new Record(r.FormKey, r.RecordType, r.EditorID, [], [])));
        var n = plan.Count;
        PatchSources.Write(path, new
        {
            schema = Schema, tool = $"sf-mod-check {version}", made = PatchSources.Utc(DateTime.UtcNow), patch = patchName, includeOfficial = plan.IncludeOfficial, masters,
            counts = new
            {
                records = n.Records, fieldsForwarded = n.Forwarded, picksUsed = n.Picks, listsMerged = n.ListsMerged, choicesKeptWinner = n.WinnerKept, choices = plan.Choices.Count,
                recordsNotBuilt = n.NotBuilt, toDoByHand = n.ByHand, recordsLeftAlone = n.LeftAlone, pluginsNotFullyCompared = plan.NotFullyCompared,
            },
            choicesFile,
            choicesNotUsed = unused.Select(u => new { source = u.Source, line = u.Line, why = SafeText.OneLine(u.Why) }),
            records = worked.Select(r => new
            {
                formKey = r.FormKey.ToString(), recordType = r.RecordType, editorID = r.EditorID, inPatch = inPatch.ContainsKey(r.FormKey),
                parentOnly = ParentOnly(r), leaveAloneLine = ParentOnly(r) ? null : PatchChoices.LeaveAloneLine(r.FormKey), fields = r.Fields.Select(f => FieldJson(r, f)),
            }),
            leftAlone = plan.LeftAlone.Select(x => new
            {
                formKey = x.FormKey.ToString(), recordType = x.RecordType, editorID = x.EditorID, fields = x.ShownFields, why = SafeText.OneLine(x.Why), leftAloneBy = x.LeftAloneBy,
            }),
            notBuilt = plan.Refused.Select(x => new
            {
                formKey = x.FormKey.ToString(), recordType = x.RecordType, editorID = x.EditorID, fields = x.ShownFields, why = SafeText.OneLine(x.Why), toDoByHand = x.ByHand,
            }),
            notCompared = plan.NotCompared.Select(x => new { plugin = x.Plugin, why = SafeText.OneLine(x.Why) }),
            loadOrderProblems = lo.Problems,
            notes = plan.Notes.Select(SafeText.OneLine),
        });
    }
}
