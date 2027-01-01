// `edit --rebuild-onam` (0.41.0): the header's ONAM list, written again from the plugin's records. In a master-flagged plugin the game
// ignores a change to a master's temporary reference that isn't in it. Which records belong in it is Clean.InOnam's rule.
// --set-esm and --clear-esm (HeaderEdit.cs, 0.43.0) write it too.
namespace SfModCheck;

sealed class OnamList
{
    public const string Option = "--rebuild-onam";

    /// <summary>The header with the new list.</summary>
    public byte[] Header { get; }
    public EditChange Change { get; }
    /// <summary>How many records the list names.</summary>
    public int Count { get; }
    readonly HashSet<RecKey> added, taken;
    bool Changed => added.Count + taken.Count > 0;

    OnamList(byte[] header, EditChange change, int count, HashSet<RecKey> added, HashSet<RecKey> taken) => (Header, Change, Count, this.added, this.taken) = (header, change, count, added, taken);

    /// <summary>The list as it should be. Throws EditRefusedException when there is nothing to rebuild.</summary>
    /// <param name="header">the plugin's header record</param>
    /// <param name="masters">the plugin's masters; each one's type decides whether its records belong in the list</param>
    public static OnamList Plan(byte[] header, List<RawRecord> records, IdMap ids, List<string> masters, Func<string, string?> find)
    {
        var self = SafeText.OneLine(ids.Self);
        if ((LinkPlaces.U32(header, 8) & Flags.Master) == 0)
            throw new EditRefusedException($"{self} isn't flagged as a master, and only a master-flagged plugin needs an ONAM list.", $"Leave out {Option}.");
        var list = Write(header, records, ids, masters, find);
        if (list.Changed) return list;
        throw new EditRefusedException(list.Count == 0 ? $"{self} changes no record of a master that belongs in an ONAM list, and it has no list."
            : $"{self}'s ONAM list is right already: it {Names(list.Count)}.", $"Leave out {Option}.");
    }

    static string Names(int n) => $"names the {FormIdChange.Many(n)} record{(n == 1 ? "" : "s")} that belong{(n == 1 ? "s" : "")} in it";

    /// <summary>The header with the list as it should be, also when it is so already.</summary>
    /// <param name="keepOrder">whether the entries that stay keep their places, and new ones go to the end of a list that isn't sorted</param>
    internal static OnamList Write(byte[] header, List<RawRecord> records, IdMap ids, List<string> masters, Func<string, string?> find, bool keepOrder = false)
    {
        MasterList.RefuseUnreadable(SafeText.OneLine(ids.Self), masters, find, "it can't be told which records belong in its ONAM list");
        var needed = records.Where(r => ids.Decode(r.FormId) is ({ } file, _, var style) && file != ids.Self && Clean.InOnam(r, style)).DistinctBy(r => r.FormId).ToList();
        var fields = Subrecords.Parse(header.AsSpan(24), out _);
        var numbers = needed.Select(r => r.FormId).ToHashSet();
        var had = Clean.TakeOutOfOnam(Subrecords.Parse(header.AsSpan(24), out _), _ => true);
        if (had.Count == numbers.Count && numbers.SetEquals(had)) return new(header, new(Option[2..], null, $"the header's ONAM list {(had.Count == 0 ? "isn't needed" : $"{Names(had.Count)} already")}"), had.Count, [], []);
        var added = numbers.Except(had).ToHashSet();
        var twice = had.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();   // taken out and put in again, once
        var fresh = added.Union(numbers.Where(twice.Contains)).ToList();
        bool Goes(uint n) => !numbers.Contains(n) || twice.Contains(n);
        Clean.TakeOutOfOnam(fields, n => !keepOrder || Goes(n));
        if (needed.Count > 0) Clean.AddToOnam(fields, keepOrder ? fresh : [.. numbers]);
        var by = string.Join(", ", needed.GroupBy(r => r.Sig).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{FormIdChange.Many(g.Count())} {g.Key}"));
        var what = needed.Count == 0 ? "the header has no ONAM list any more, because no record of the plugin belongs in one"
            : $"the header's ONAM list {Names(needed.Count)} ({by})";
        HashSet<RecKey> Keys(IEnumerable<uint> of) => of.Select(n => PluginEdit.DiffKey(ids, n)).ToHashSet();
        return new(Clean.PackHeader(header, fields), new(Option[2..], null, $"{what}; {FormIdChange.Many(added.Count)} added, {FormIdChange.Many(had.Count - (numbers.Count - added.Count))} taken out"), numbers.Count,
            Keys(fresh), Keys(had.Where(Goes)));
    }

    /// <summary>Tells the diff proof which entries come and go; every other one must stay.</summary>
    public DiffAllowance Allow(DiffAllowance allow)
    {
        allow.OnamAdded.UnionWith(added);
        allow.OnamRemoved.UnionWith(taken);
        return allow;
    }
}
