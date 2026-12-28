// The options of `edit` that can't go in one run (0.41.0). Each pair stands here once: the command table's Excludes and the refusal
// both come from it. A new option gets a line in All, and a rule when there is something it doesn't go with.
namespace SfModCheck;

static class EditPairs
{
    const string DropMaster = "--drop-master", SetText = "--set-text", SetLight = "--set-light";

    /// <summary>Every option that makes an edit, and whether a run has it. The three of a bulk edit count only once the edit is whole: Parse asks for what it lacks first.</summary>
    static readonly (string Option, Func<EditPlan, bool> Given)[] All =
    [
        (DropMaster, p => p.DropMaster != null),
        (MasterList.Add, p => p.AddMasters.Count > 0),
        (MasterList.Sort, p => p.SortMasters),
        (FormIdChange.Compact, p => p.Compact != null),
        (FormIdChange.Renumber, p => p.RenumberFrom != null),
        (ChangeId.Option, p => p.ChangeIds.Count > 0),
        (SetLight, p => p.SetLight),
        (FormIdChange.SetMedium, p => p.SetMedium),
        (FormIdChange.ClearMedium, p => p.ClearMedium),
        (OnamList.Option, p => p.RebuildOnam),
        (SetText, p => p.Texts.Count > 0),
        (RecordRemoval.Option, p => p.Remove.Count > 0),
        (LinkRedirect.Option, p => p.Redirects.Count > 0),
        (InjectedLinks.Option, p => p.UnlinkInjected != null),
        (FormListFix.Option, p => p.FixLists),
        (NameRestore.Option, p => p.RestoreNames),
        (PersistentFlag.Option, p => p.Persistent.Count > 0),
        (TextImport.Option, p => p.ImportText != null),
        (EditorIdRename.Option, p => p.Rename != null),
        .. BulkEdit.Options.Select(o => (o, (Func<EditPlan, bool>)(p => p.Bulk is { Type: not null } bulk && bulk.Changes.Any(c => c.Option == o)))),
    ];

    /// <summary>None of Options goes in one run with one of NotWith. A message names the first of each that a run has, in the order they stand in here.</summary>
    /// <param name="First">those of NotWith to run edit with first; the others come after</param>
    /// <param name="Advice">what to do, when it isn't to run edit twice in that order</param>
    sealed record Rule(string[] Options, string[] NotWith, string[] First, string? Advice = null);

    static readonly string[] MasterChanges = [MasterList.Add, MasterList.Sort];
    static readonly string[] MastersAndRemoval = [DropMaster, RecordRemoval.Option, .. MasterChanges];
    static readonly string[] Numbers = [.. MastersAndRemoval, FormIdChange.Compact, FormIdChange.Renumber, ChangeId.Option, FormIdChange.ClearMedium];
    static readonly string[] Placed = [.. Numbers, LinkRedirect.Option, PersistentFlag.Option];
    static readonly string[] Texts = [.. Placed, FormListFix.Option, NameRestore.Option, OnamList.Option, SetText];

    /// <summary>The first rule that a run breaks gives the message.</summary>
    static readonly Rule[] Rules =
    [
        new([DropMaster], [RecordRemoval.Option], [], $"remove the records first, then run edit again on the new file with {DropMaster}."),
        new(MasterChanges, [DropMaster, RecordRemoval.Option], [DropMaster, RecordRemoval.Option]),
        new([FormIdChange.Renumber], [FormIdChange.Compact], [], "both give new IDs, so use the one you want."),
        new([FormIdChange.Compact, FormIdChange.Renumber, ChangeId.Option, FormIdChange.ClearMedium], MastersAndRemoval, MastersAndRemoval),
        new([ChangeId.Option], [FormIdChange.Compact, FormIdChange.Renumber], [FormIdChange.Compact, FormIdChange.Renumber]),   // those two can give the record another ID again
        new([FormIdChange.ClearMedium], [FormIdChange.Compact, FormIdChange.Renumber, ChangeId.Option], []),
        new([FormIdChange.SetMedium], [SetLight, FormIdChange.ClearMedium], [], "a plugin has one type, so use the one you want."),
        new([SetLight], [FormIdChange.ClearMedium], [FormIdChange.ClearMedium]),
        new([LinkRedirect.Option], Numbers, MasterChanges),   // a new record can need its master first, and an old one can go only when nothing links to it
        new([NameRestore.Option, FormListFix.Option, PersistentFlag.Option], Placed, []),
        new([OnamList.Option], [.. Placed, FormListFix.Option, NameRestore.Option], [.. Placed, FormListFix.Option, NameRestore.Option]),   // the list is written from the records as they are then
        new([TextImport.Option], Texts, []),
        new(BulkEdit.Options, [.. Texts, TextImport.Option, EditorIdRename.Option], MasterChanges),   // a new record can need its master first
        new([InjectedLinks.Option], [.. Texts, TextImport.Option, EditorIdRename.Option, .. BulkEdit.Options], []),
    ];

    /// <summary>Whether a run has any of these options.</summary>
    public static bool Any(EditPlan plan) => All.Any(a => a.Given(plan));

    /// <summary>What an option doesn't go with, for the command table.</summary>
    public static string[] Excludes(string option) => [.. All.Select(a => a.Option).Where(other => other != option && Rules.Any(r =>
        r.Options.Contains(option) && r.NotWith.Contains(other) || r.Options.Contains(other) && r.NotWith.Contains(option)))];

    /// <summary>Why a run's options don't go together, or null.</summary>
    public static string? Problem(EditPlan plan)
    {
        var given = All.Where(a => a.Given(plan)).Select(a => a.Option).ToHashSet();
        foreach (var rule in Rules)
        {
            if (rule.Options.FirstOrDefault(given.Contains) is not { } option || rule.NotWith.FirstOrDefault(o => o != option && given.Contains(o)) is not { } other) continue;
            if (rule.Options == BulkEdit.Options) option = plan.Bulk!.Changes[0].Option;   // the first on the command line
            var (first, then) = rule.First.Contains(other) ? (other, option) : (option, other);
            return $"{other} and {option} don't go in one run: {rule.Advice ?? $"run edit with {first} first, then again on the new file with {then}."}";
        }
        return null;
    }
}
