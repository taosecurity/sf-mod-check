// The links of a few records of a plugin that loses a master (0.37.0). Mutagen lists most links, and `edit --drop-master` finds those quickly. A
// number it doesn't list as a link, but that is a record's, is in doubt: only LinkPlaces can say whether it is a link, and that takes much
// longer, so it is asked about just the records with such a number. `clean` drops masters the same way, and the diff proof asks again.
// Design: NOTES.md, "0.37.0", "Step 16, last part".
using Mutagen.Bethesda.Plugins;
using SfModCheck.Conflict;

namespace SfModCheck;

static class LinksInDoubt
{
    /// <summary>What LinkPlaces says about a record, with its fields counted as the record has them, the EDID too. Voice file numbers and forms in a
    /// perk's text aren't in it: --drop-master looks at those itself.</summary>
    /// <param name="Unsure">numbers that may be links; the field is -1 when nothing shows where the link is</param>
    internal sealed record Known(List<LinkPlaces.Place> Links, List<LinkPlaces.Place> Unsure);

    /// <summary>Asks about these records. The answers are by the records' places in the file.</summary>
    /// <param name="input">the bytes of the file at path</param>
    /// <param name="all">every record of the plugin</param>
    /// <param name="find">a master's file by its name, or null</param>
    public static Dictionary<long, Known> Ask(byte[] input, string path, IdMap ids, IReadOnlyList<RawRecord> all, IReadOnlyList<RawRecord> records, IReadOnlyList<string> masters, Func<string, string?>? find)
    {
        if (masters.FirstOrDefault(m => find?.Invoke(m) == null) is { } missing) throw PluginEdit.MasterMissing(missing);
        List<string> folders = [Path.GetDirectoryName(Path.GetFullPath(path))!, .. PluginEdit.AllMasters(masters, find).Select(p => Path.GetDirectoryName(Path.GetFullPath(p))!).Distinct(StringComparer.OrdinalIgnoreCase)];
        var keys = records.Select(r => PluginEdit.KeyFor(ids, r.FormId)).ToHashSet();
        if (all.Select(r => PluginEdit.KeyFor(ids, r.FormId)).Where(keys.Contains).GroupBy(k => k).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new EditRefusedException($"{SafeText.OneLine(ids.Self)} holds the record {SafeText.OneLine(twice.Key.ToString())} twice, so its links can't be told apart from other values.", $"Run `sf-mod-check check` on {SafeText.OneLine(ids.Self)}, and take one of the two out.");
        Dictionary<FormKey, LinkPlaces.Found> found;
        try { found = LinkPlaces.Find(path, folders, keys.ToList(), "edit"); }
        catch (Exception e) when (Fatal.Recoverable(e) && e is not EditRefusedException)
        {
            throw new EditRefusedException($"The links of {records[0].Sig} {records[0].FormId:X8}{(records.Count > 1 ? $" and {records.Count - 1} more" : "")} can't be told apart from other values ({e.GetType().Name}: {SafeText.OneLine(e.Message)}).",
                "Keep the master, or remove it in xEdit and check the plugin there.");
        }
        return records.ToDictionary(r => r.Offset, r =>
        {
            var at = LinkPlaces.FieldNumbers(Subrecords.Parse(PluginEdit.Body(input, r), out _).Select(f => f.Type));
            List<LinkPlaces.Place> In(List<LinkPlaces.Place> places) => places.Where(p => p.Text == 0 && !p.Voice).Select(p => p.Field < 0 ? p : p with { Field = at[p.Field] }).ToList();
            var its = found[PluginEdit.KeyFor(ids, r.FormId)];
            return new Known(In(its.Links), In(its.Unplaced));
        });
    }
}
