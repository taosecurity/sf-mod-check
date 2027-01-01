// `edit --fix-lists` (0.37.0): takes out of the plugin's form lists (FLST) each entry that `check` reports as a broken link, and no other. check's
// own answer is used (Result.BrokenLinks), so the two can't disagree.
// A list stores one LNAM for each entry, with no count. An entry can have conditions: an INAM with the entry's place in the list (from 0), then the
// conditions. So the conditions of a dropped entry go with it, and the places after it move up.
// Problem is the second reader: it compares the lists raw, and through Mutagen, which knows nothing of the places.
// Design: NOTES.md, "0.37.0", "Step 16 (b)".
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>A link that `check` reports as broken: To doesn't exist.</summary>
public sealed record BrokenLink(FormKey From, FormKey To);

sealed class FormListFix
{
    public const string Option = "--fix-lists";
    internal const string List = "FLST", Entry = "LNAM", Place = "INAM";
    static readonly HashSet<string> OfPlace = ["CITC", "CTDA", "CIS1", "CIS2"];

    readonly byte[] input;
    readonly IdMap ids;
    /// <summary>The lists that get shorter, by offset, with the places (from 0) of the entries that go.</summary>
    readonly Dictionary<long, (RawRecord Rec, HashSet<int> Gone)> lists = [];
    readonly HashSet<(FormKey List, FormKey Target)> broken;

    /// <summary>What --fix-lists repairs beside the form lists.</summary>
    ListFix others = null!;

    public List<EditChange> Changes { get; } = [];
    /// <summary>How many entries go, and from how many lists.</summary>
    public (int Entries, int Lists) Count => (lists.Values.Sum(l => l.Gone.Count) + others.Count.Entries, lists.Count + others.Count.Lists);
    /// <summary>How many places in scripts became none, in how many records.</summary>
    public (int Places, int Records) Emptied => others.Emptied;

    FormListFix(byte[] input, IdMap ids, IEnumerable<BrokenLink> links) =>
        (this.input, this.ids, broken) = (input, ids, links.Select(l => (l.From, l.To)).ToHashSet());

    /// <summary>Finds the entries that go. Throws EditRefusedException when there are none.</summary>
    /// <param name="links">what `check` reports for this plugin</param>
    public static FormListFix Plan(EditRun run, IReadOnlyList<BrokenLink> links)
    {
        var plan = new FormListFix(run.Input, run.Ids, links);
        foreach (var r in run.Records.Where(r => r.Sig == List)) plan.Look(r);
        plan.others = ListFix.Plan(run, links);
        plan.Changes.AddRange(plan.others.Changes);
        if (plan.Changes.Count == 0)
            throw new EditRefusedException($"{Option} finds no entry in {SafeText.OneLine(run.Ids.Self)} whose record doesn't exist. It looks at {ListFix.What}.", $"Leave out {Option}. `sf-mod-check check` lists every broken link of the plugin.");
        return plan;
    }

    void Look(RawRecord rec)
    {
        var key = PluginEdit.KeyFor(ids, rec.FormId);
        var fields = Subrecords.Parse(PluginEdit.Body(input, rec), out _);
        var entries = fields.Where(f => f.Type == Entry && f.Data.Length == 4).Select(f => PluginEdit.KeyFor(ids, LinkPlaces.U32(f.Data, 0))).ToList();
        var gone = Enumerable.Range(0, entries.Count).Where(i => broken.Contains((key, entries[i]))).ToHashSet();
        if (gone.Count == 0) return;
        var edid = RecordIndex.EditorId(PluginEdit.Body(input, rec)) is { Length: > 0 } name ? name : null;
        var shown = CopyRecords.Shown(List, edid, key);
        if (fields.Any(f => f.Type is Entry or Place && f.Data.Length != 4))
            throw new EditRefusedException($"{shown} has an entry or a condition of an unknown size, so its broken entries can't be taken out.", "sf-mod-check can't repair that entry yet: look at the list in the Creation Kit, or leave out " + Option + ".");
        var withConditions = fields.Where(f => f.Type == Place).Select(f => (int)LinkPlaces.U32(f.Data, 0)).ToHashSet();
        lists[rec.Offset] = (rec, gone);
        foreach (var i in gone.Order())
            Changes.Add(new(Option[2..], key.ToString(), $"{shown}: entry {i + 1} of {entries.Count} dropped, {entries[i]}, which doesn't exist" + (withConditions.Contains(i) ? "; its conditions went with it" : "")
                + (gone.Count == entries.Count && i == entries.Count - 1 ? "; the list is empty now" : "")) { Dropped = (List, edid, i + 1, entries[i].ToString(), null) });
        Log.Write($"edit: fix-lists: {shown}: {gone.Count} of {entries.Count} entries go");
    }

    /// <summary>A list's fields without these entries and their conditions. The conditions that stay name the new places.</summary>
    internal static List<(string Type, byte[] Data)> Without(List<(string Type, byte[] Data)> fields, HashSet<int> gone)
    {
        var kept = new List<(string Type, byte[] Data)>();
        int entry = -1;
        bool dropping = false;   // the conditions of an entry that goes
        foreach (var (type, data) in fields)
        {
            if (type == Entry && gone.Contains(++entry)) continue;
            if (type != Place)
            {
                dropping &= OfPlace.Contains(type);
                if (!dropping) kept.Add((type, data));
                continue;
            }
            int of = (int)LinkPlaces.U32(data, 0);
            dropping = gone.Contains(of);
            if (!dropping) kept.Add((type, BitConverter.GetBytes((uint)(of - gone.Count(g => g < of)))));
        }
        return kept;
    }

    /// <summary>The list without its broken entries; null for a record that keeps all it has.</summary>
    public PluginEdit.RecordChange? Change(RawRecord rec) =>
        lists.TryGetValue(rec.Offset, out var l) ? new(rec.FormId, body => PluginEdit.PackFields(Without(Subrecords.Parse(body, out _), l.Gone))) : others.Change(rec);

    /// <summary>Tells the diff proof which records change. Problem then reads them again, new names and EditorIDs included.</summary>
    public DiffAllowance Allow(DiffAllowance allow)
    {
        foreach (var rec in lists.Values.Select(l => l.Rec).Concat(others.Changed))
        {
            var key = PluginEdit.DiffKey(ids, rec.FormId);
            allow.Changed[key] = "without their broken entries";
            allow.TextsReproved.Add(key);
        }
        return allow;
    }

    /// <summary>Whether a gap warning only says that a list this edit changes has fewer entries than its master's.</summary>
    /// <param name="before">the input's warnings: what a list lacked already is named in the new warning again</param>
    public bool Intended(string warning, IEnumerable<string> before) =>
        OnlyLacks(warning, before, where => lists.Values.Any(l => where.StartsWith($"{List} {l.Rec.FormId:X8} (", StringComparison.Ordinal)) ? OfEntry : others.Fewer(where) ?? new HashSet<string>());

    /// <summary>The fields of a list's entries.</summary>
    internal static readonly HashSet<string> OfEntry = [Entry, Place, .. OfPlace];

    /// <summary>The field of a model's material swaps. Losing some of them is an error of its own to gap, with their number.</summary>
    internal const string Swaps = "MOLM";
    static readonly Regex SwapsLost = new($@"^(.*): (\d+) {Swaps} material swap\(s\) dropped \(", RegexOptions.CultureInvariant);

    /// <summary>Whether a gap warning only says that a record has fewer of some fields than its master's (also for edit's --remove-from), or no fewer than the input had.</summary>
    /// <param name="warning">also the error for a loss of material swaps</param>
    /// <param name="fewer">the fields a record may have fewer of, by how the warning names it; none for a record the edit doesn't change</param>
    internal static bool OnlyLacks(string warning, IEnumerable<string> before, Func<string, IReadOnlySet<string>> fewer)
    {
        static (string Where, (string Type, int Count)[] Fields) Parts(string w) => w.Split(": fields the master has but this plugin lacks: ") is [var where, var fields]
            ? (where, [.. fields.Split(", ").Select(f => f.Split(" x") is [var type, var n] ? (type, int.Parse(n, System.Globalization.CultureInfo.InvariantCulture)) : (f, 1))])
            : SwapsLost.Match(w) is { Success: true } m ? (m.Groups[1].Value, [(Swaps, int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture))]) : (w, []);
        var (list, lacks) = Parts(warning);
        var had = before.Select(Parts).Where(b => b.Where == list).SelectMany(b => b.Fields).ToList();
        var those = fewer(list);
        return lacks.Length > 0 && lacks.All(f => those.Contains(f.Type) || had.Any(h => h.Type == f.Type && h.Count >= f.Count));
    }

    /// <summary>What is wrong with the new file's lists, or null.</summary>
    /// <param name="file">the new file, under the input's name</param>
    /// <param name="edited">fields that other edits of the run change</param>
    public string? Problem(string file, IReadOnlyList<TextTarget> edited, Func<string, Style?> masterStyle)
    {
        var now = File.ReadAllBytes(file);
        var made = PluginEdit.Layout(now).Records.ToLookup(r => (r.Sig, r.FormId));
        foreach (var (rec, gone) in lists.Values)
        {
            var shown = PluginEdit.KeyFor(ids, rec.FormId).ToString();
            if (made[(rec.Sig, rec.FormId)].ToList() is not [var r]) return $"the list {shown} isn't in the new file once";
            if (!input.AsSpan((int)rec.Offset + 8, 16).SequenceEqual(now.AsSpan((int)r.Offset + 8, 16))) return $"the list {shown}'s record header changed";
            if (!PluginEdit.Holds(now, r, Without(Subrecords.Parse(PluginEdit.Body(input, rec), out _), gone), edited)) return $"the list {shown} differs in more than its broken entries";
        }

        if (others.Problem(now, made, edited) is { } why) return why;
        if (lists.Count == 0) return null;
        var read = new BinaryReadParameters { MasterFlagsLookup = PluginEdit.MutagenStyles(PluginEdit.Layout(input).Masters, masterStyle) };
        Dictionary<FormKey, IFormListGetter> Lists(IStarfieldModGetter mod) => mod.FormLists.Where(l => lists.Values.Any(x => PluginEdit.KeyFor(ids, x.Rec.FormId) == l.FormKey)).ToDictionary(l => l.FormKey);
        IStarfieldModDisposableGetter Open(byte[] bytes) => StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(ReadRepair.PluginWithoutUnknown(bytes), writable: false), StarfieldRelease.Starfield, ModKey.FromFileName(ids.Self), read);
        using var was = Open(input);
        using var has2 = Open(now);
        var (before, after) = (Lists(was), Lists(has2));
        foreach (var (key, old) in before)
        {
            if (!after.TryGetValue(key, out var its)) return $"Mutagen doesn't find the list {key} in the new file";
            bool Stays(FormKey entry) => !broken.Contains((key, entry));
            if (!old.Items.Select(i => i.FormKey).Where(Stays).SequenceEqual(its.Items.Select(i => i.FormKey))) return $"the list {key} doesn't have just the entries that exist";
            static List<(FormKey Entry, int Conditions)> Conditions(IFormListGetter l) => l.ConditionalEntries.Select(c => (l.Items[(int)(c.Index ?? 0)].FormKey, c.Conditions?.Count ?? 0)).ToList();
            if (!Conditions(old).Where(c => Stays(c.Entry)).SequenceEqual(Conditions(its))) return $"the list {key} has its conditions on other entries";
            var texts = edited.Where(t => PluginEdit.KeyFor(ids, t.OutFormId) == key).Select(EditProof.MutagenName);
            if (DiffFields.Differ(old, its).Except([nameof(old.Items), nameof(old.ConditionalEntries), .. texts]).ToList() is { Count: > 0 } other) return $"the list {key} reads otherwise in {string.Join(", ", other)}";
        }
        Log.Write($"edit: fix-lists: second reader: {before.Count} lists of the new file are right");
        return before.Count == lists.Count ? null : $"Mutagen finds {before.Count} of the {lists.Count} changed lists";
    }
}
