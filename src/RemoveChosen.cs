// `edit --type <type> [--where "<filter>"]... --remove-chosen` (0.43.0): takes out every record that the filters choose. BulkEdit chooses them as for --set, and
// RecordRemoval does the rest, as for --remove.
namespace SfModCheck;

/// <param name="Records">the records that go</param>
/// <param name="Deleted">how many records of the type are marked as deleted: no filter finds those, and they stay</param>
sealed record RemoveChosen(string Type, IReadOnlyList<RawRecord> Records, int Deleted)
{
    public const string Option = "--remove-chosen";

    public IEnumerable<string> Notes
    {
        get
        {
            if (Deleted > 0) yield return $"{FormIdChange.Many(Deleted)} {Type} record{(Deleted == 1 ? " is" : "s are")} marked as deleted in the plugin and {(Deleted == 1 ? "stays" : "stay")}, because {BulkEdit.Type} and {BulkEdit.Where} don't find {(Deleted == 1 ? "it" : "them")}. {RecordRemoval.Option} takes one out by its FormKey.";
        }
    }
}
