// Where a plugin's records name some records (0.37.0): what `edit --remove` must not leave behind (RecordRemoval) and what
// `edit --redirect` changes (LinkRedirect).
// Every use is looked for in the stored bytes (each place that holds one of the records' numbers), and then LinkPlaces and Mutagen
// say what each place is: a link, data, or bytes nobody reads.
// Design: NOTES.md, "0.37.0", "Step 12".
using System.Text;
using BuildKit;
using Mutagen.Bethesda.Plugins;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>What a use is. Link: Mutagen reads it as a link. Unlisted: a link Mutagen doesn't know. Unsure: a number that may be one. Text: a form in
/// the text of a perk's activity (ATAV). Name: an AVMD record's link by EditorID (VNAM).</summary>
enum UseKind { Link, Unlisted, Unsure, Text, Name }

/// <summary>A place where a record names one of the wanted records.</summary>
/// <param name="Field">the field's type, or null when nothing shows where the link is</param>
/// <param name="Place">where a stored number is</param>
sealed record RecordUse(RawRecord By, FormKey Of, UseKind Kind, string? Field, LinkPlaces.Place Place = default);

sealed class RecordUses
{
    readonly byte[] input;
    readonly IdMap ids;
    readonly IReadOnlyDictionary<FormKey, (string Sig, string? EditorId)> wanted;
    readonly bool[] ends = new bool[0x1000];
    readonly HashSet<uint> ownFirsts;
    List<(RawRecord Rec, int Field, int At)> hits = [];

    public List<RecordUse> Uses { get; } = [];
    /// <summary>The places that hold a wanted number and are neither a link nor a possible one.</summary>
    public int Rest => hits.Count;

    /// <param name="all">every record of the plugin</param>
    /// <param name="wanted">the records to look for, with their types and EditorIDs</param>
    public RecordUses(byte[] input, IdMap ids, IEnumerable<RawRecord> all, IReadOnlyDictionary<FormKey, (string Sig, string? EditorId)> wanted)
    {
        (this.input, this.ids, this.wanted) = (input, ids, wanted);
        // every form a number is stored in keeps the last 12 bits of the ID, so most places need no further look
        foreach (var key in wanted.Keys) ends[key.ID & 0xFFF] = true;
        // an index past the master list counts only when the plugin stores its own records so, and an own ID only when it fits the
        // plugin's style: nearly every float would be a record otherwise
        ownFirsts = all.Where(r => ids.DecodeAsRead(r.FormId).File == ids.Self).Select(r => LinkPlaces.Source.FirstOf(r.FormId)).ToHashSet();
    }

    /// <summary>The wanted record a stored number names, or null.</summary>
    public FormKey? Named(uint number)
    {
        if (!ends[number & 0xFFF]) return null;
        var (file, local, _, pastEnd) = ids.DecodeAsRead(number);
        if (pastEnd && !ownFirsts.Contains(LinkPlaces.Source.FirstOf(number)) || file == ids.Self && local != IdMap.Mask(local, ids.SelfStyle)) return null;
        return PluginEdit.KeyFor(ids, number) is var key && wanted.ContainsKey(key) ? key : null;
    }

    /// <summary>Finds the uses in these records.</summary>
    /// <param name="skip">fields that are left out, by the record's type and the field's</param>
    /// <param name="target">what a use names, for the message about a damaged record</param>
    /// <param name="folders">where the plugin's masters are, the Data folder last</param>
    public void Find(IEnumerable<RawRecord> records, string inputPath, IReadOnlyList<string> folders, string target, Func<string, string, bool>? skip = null)
    {
        // AVMD records link to each other by EditorID
        var colors = wanted.Where(w => w.Value is { Sig: "AVMD", EditorId: not null }).ToLookup(w => w.Value.EditorId!, w => w.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var r in records)
        {
            var fields = Subrecords.Parse(PluginEdit.Body(input, r), out var why);
            if (why != null) throw new EditRefusedException($"{r.Sig} {r.FormId:X8}'s fields don't add up ({why}), so it can't be told whether it links to {target}.", "Run `sf-mod-check check` on the plugin; the record is damaged.");
            for (int f = 0; f < fields.Count; f++)
            {
                var (type, data) = fields[f];
                if (skip?.Invoke(r.Sig, type) == true) continue;
                for (int at = 0; at + 4 <= data.Length; at++)
                    if (Named(LinkPlaces.U32(data, at)) != null) hits.Add((r, f, at));
                if (type == PerkActivityLinks.Field)
                    foreach (var (_, _, id) in PerkActivityLinks.Places(data))
                        if (Named(id) is { } form) Uses.Add(new(r, form, UseKind.Text, type));
                if (r.Sig == "AVMD" && type == "VNAM")
                    foreach (var color in colors[Encoding.UTF8.GetString(data).TrimEnd('\0')])
                        Uses.Add(new(r, color, UseKind.Name, type));
            }
        }
        Log.Write($"edit: uses: {hits.Count} places in {hits.Select(h => h.Rec.Offset).Distinct().Count()} records hold a number of {wanted.Count} records");
        if (hits.Count > 0) Place(inputPath, folders, skip);
    }

    /// <summary>Asks LinkPlaces what the places are, and keeps those that are neither a link nor a possible one.</summary>
    void Place(string inputPath, IReadOnlyList<string> folders, Func<string, string, bool>? skip)
    {
        var rest = new List<(RawRecord Rec, int Field, int At)>();
        List<string> all = [Path.GetDirectoryName(Path.GetFullPath(inputPath))!, .. folders];
        var source = LinkPlaces.Open(inputPath, all);
        source.Load(hits.Select(h => PluginEdit.KeyFor(ids, h.Rec.FormId)).Distinct().ToList());
        var work = Directory.CreateTempSubdirectory("sf-mod-check-edit-").FullName;
        try
        {
            var found = PatchCommand.Quietly(() => LinkPlaces.Find(source, all, work, "edit"));
            foreach (var g in hits.GroupBy(h => h.Rec.Offset))
            {
                var r = g.First().Rec;
                var types = Subrecords.Parse(PluginEdit.Body(input, r), out _).Select(f => f.Type).ToList();
                var at = Enumerable.Range(0, types.Count).Where(i => types[i] != "EDID").ToList();   // LinkPlaces doesn't count the EDID
                var (links, unsure) = found[PluginEdit.KeyFor(ids, r.FormId)];
                foreach (var (p, sure) in links.Select(p => (p, true)).Concat(unsure.Select(p => (p, false))))
                {
                    var type = p.Field >= 0 ? types[at[p.Field]] : null;
                    if (p.Text == 0 && !p.Voice && Named(p.Number) is { } key && (type == null || skip?.Invoke(r.Sig, type) != true))
                        Uses.Add(new(r, key, !sure ? UseKind.Unsure : p.Unlisted ? UseKind.Unlisted : UseKind.Link, type, p));
                }
                var taken = links.Concat(unsure).Where(p => p.Field >= 0).Select(p => (at[p.Field], p.At)).ToHashSet();
                rest.AddRange(g.Where(h => !Enumerable.Range(h.At - 3, 7).Any(near => taken.Contains((h.Field, near)))));
            }
        }
        finally
        {
            try { Directory.Delete(work, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"edit: {work} can't be deleted: {e.Message}"); }
        }
        hits = rest;
    }

    /// <summary>The places among the rest that are in bytes neither Mutagen nor RecordCopy reads, so they may still be links.</summary>
    public IEnumerable<(RawRecord By, string Field, int At, FormKey Of)> Unread(Func<string, Style?> masterStyle)
    {
        if (hits.Count == 0) yield break;
        var header = input.AsSpan(0, 24 + (int)LinkPlaces.U32(input, 4)).ToArray();
        foreach (var (r, field, at) in PluginEdit.UnreadHits(input, header, hits, r => ids.Decode(r.FormId) is var d && d.File != null ? (d.File.ToLowerInvariant(), d.Local) : null,
                     ids.Self, PluginEdit.MutagenStyles(PluginEdit.Layout(input).Masters, masterStyle), false, out _))
        {
            var (type, data) = Subrecords.Parse(PluginEdit.Body(input, r), out _)[field];
            yield return (r, type, at, Named(LinkPlaces.U32(data, at))!.Value);
        }
    }
}
