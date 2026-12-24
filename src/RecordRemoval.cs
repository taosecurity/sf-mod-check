// `edit --remove <record>...` (0.37.0): takes records out of the plugin, new ones and overrides. Refused while a record that stays
// links to one that would be lost: a new record, or an override of a record its master doesn't have. An override whose
// master has the record can always go, because links to it then find the master's.
// Every use is looked for in the stored bytes (each place that holds a lost record's number), and then LinkPlaces and Mutagen
// say what each place is: a link refuses the edit, data is left alone, and bytes nobody reads give a WARNING.
// Design: NOTES.md, "0.37.0", "Step 12".
using System.Text;
using BuildKit;
using Mutagen.Bethesda.Plugins;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One record that goes.</summary>
/// <param name="stays">whether it is an override, so that its master's record stays</param>
sealed class RemovedRecord(RawRecord rec, FormKey key, string? edid, bool stays)
{
    public RawRecord Rec => rec;
    public FormKey Key => key;
    public string? EditorId => edid;
    public bool MasterStays => stays;
    public string Shown => CopyRecords.Shown(rec.Sig, edid, key);
}

/// <summary>A place that holds a removed record's number in bytes no reader knows, for the report.</summary>
public sealed record UnreadPlace(string Sig, string Name, string Detail)
{
    public const string Why = "it may still link to a removed record, because a field holds that number in bytes sf-mod-check can't read; look at it in xEdit";
    public override string ToString() => $"{Name}: {Why} ({Detail})";
}

/// <summary>What --remove takes out, and what has to change with it.</summary>
sealed class RecordRemoval
{
    public const string Option = "--remove", WithChildren = "--with-children";
    const string Topics = "DIAL", LineList = "TIFL", LineCount = "TIFC";

    readonly IdMap ids;
    readonly byte[] input;
    readonly HashSet<(string File, uint Local)> gone = [];
    int interiorsGone, interiorsLeft;

    public List<RemovedRecord> Removed { get; } = [];
    /// <summary>The records that stay, in the plugin's order.</summary>
    public List<RawRecord> Staying { get; private set; } = [];
    /// <summary>The topics whose list of lines names a removed one, each with the numbers left in it.</summary>
    public List<(RawRecord Topic, uint[] Lines)> ShorterTopics { get; } = [];
    public List<UnreadPlace> Unread { get; } = [];
    public bool TakesInteriors => interiorsGone > 0;

    RecordRemoval(byte[] input, IdMap ids) => (this.input, this.ids) = (input, ids);

    (string File, uint Local) Decode(uint number) =>
        ids.DecodeAsRead(number) is var (file, local, _, _) ? (file, IdMap.Mask(local, file == ids.Self ? ids.SelfStyle : PluginEdit.StyleOf(ids, file))) : default;

    FormKey KeyOf(uint number) => Decode(number) is var (file, local) ? new(ModKey.FromFileName(file), local) : default;

    string? EditorId(RawRecord r)
    {
        try { return RecordIndex.EditorId(PluginEdit.Body(input, r)) is { Length: > 0 } name ? name : null; }
        catch (EditRefusedException) { return null; }   // a damaged record can go too; its key names it
    }

    string Shown(RawRecord r) => CopyRecords.Shown(r.Sig, EditorId(r), KeyOf(r.FormId));

    /// <summary>The key the diff proof knows a record by.</summary>
    public RecKey DiffKey(RawRecord r) =>
        ids.Decode(r.FormId) is var (file, _, written) && file == null ? RecordIndex.PastEndKey(written, r.FormId)
        : Decode(r.FormId) is var (name, local) && name == ids.Self ? new("", local) : new(name.ToLowerInvariant(), local);

    /// <summary>What the names mean. Throws EditRefusedException when a record can't go.</summary>
    /// <param name="names">EditorIDs, FormKeys or console FormIDs</param>
    /// <param name="withChildren">also everything under a named cell, worldspace, quest or topic</param>
    /// <param name="folders">where the plugin's masters are, the Data folder last</param>
    public static RecordRemoval Plan(byte[] input, List<RawRecord> records, IdMap ids, IReadOnlyList<string> names, bool withChildren,
        string inputPath, Func<string, string?> masterPath, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var plan = new RecordRemoval(input, ids);
        plan.Choose(records, names, withChildren, masterPath, masterStyle);
        plan.LookForUses(inputPath, masterStyle, folders);
        return plan;
    }

    void Choose(List<RawRecord> records, IReadOnlyList<string> names, bool withChildren, Func<string, string?> masterPath, Func<string, Style?> masterStyle)
    {
        var self = SafeText.OneLine(ids.Self);
        var named = new HashSet<long>();
        foreach (var name in names)
        {
            var hits = PluginEdit.Named(input, records, ids, ids.Self, name, Option, out var what);
            if (hits.Count == 0)
                throw new EditRefusedException($"{self} holds no {what}.", $"Check the name with `sf-mod-check find <record> --plugin <plugin>`; {Option} takes only records stored in the plugin itself.");
            if (hits.Count > 1)
                throw new EditRefusedException($"{self} holds {hits.Count} records for {what}.", "Name the record by its FormKey (six hex digits, a colon and the plugin's file name).");
            named.Add(hits[0].Offset);
        }

        var going = new List<RawRecord>();
        var under = new List<(RawRecord Rec, RawRecord Parent)>();   // what stands under a named record and isn't named itself
        using (var f = new RawFile(input, ids.Self))
        {
            var walker = new RawWalker(f, deep: false, (_, _, _) => { });
            walker.OnRecord = r =>
            {
                var parent = walker.CurrentGroups.Where(g => PluginEdit.ChildGroups.Contains(g.Type)).Select(g => g.Before).FirstOrDefault(p => p is { } x && named.Contains(x.Offset));
                bool goes = named.Contains(r.Offset) || parent != null;
                if (goes && !named.Contains(r.Offset)) under.Add((r, parent!.Value));
                (goes ? going : Staying).Add(r);
                if (r.Sig != "CELL" || walker.CurrentGroupType != 3) return;
                if (goes) interiorsGone++; else interiorsLeft++;
            };
            walker.Walk();
        }
        if (under.Count > 0 && !withChildren)
        {
            var parent = under[0].Parent;
            var its = under.Where(u => u.Parent.Offset == parent.Offset).Select(u => u.Rec).ToList();
            throw new EditRefusedException($"{Shown(parent)} can't go alone: {its.Count} record{(its.Count == 1 ? " belongs" : "s belong")} to it ({string.Join(", ", its.GroupBy(r => r.Sig).Select(g => $"{g.Count()} {g.Key}"))}).",
                $"Add {WithChildren} to remove everything that belongs to it too, or leave it out.");
        }
        if (going.Any(r => r.Sig == "NAVI") && Staying.Any(r => r.Sig == "NAVM"))
            throw new EditRefusedException($"{self}'s navmesh map (NAVI) can't go while its navmeshes stay, because the game finds them through it.", "Leave the map in, or remove the navmeshes too.");

        var inMaster = new Dictionary<string, (HashSet<uint> Own, Style Style)>();
        foreach (var r in going)
        {
            var (file, local) = Decode(r.FormId);
            bool stays = false;
            if (file != ids.Self)
            {
                if (!inMaster.TryGetValue(file, out var master))
                    inMaster[file] = master = PluginEdit.MasterRecords(file, masterPath(file) ?? throw new EditRefusedException($"{SafeText.OneLine(file)} can't be found, so it can't be told whether it still has the records {Option} would take out of {self}.",
                        "Put the master in the Data folder or name its folder with --masters-dir, then run the edit again."), masterStyle, asRead: true);
                stays = master.Own.Contains(local);
            }
            Removed.Add(new(r, KeyOf(r.FormId), EditorId(r), stays));
            gone.Add((file, local));
        }
        Log.Write($"edit: remove: {named.Count} records named, {under.Count} more under them, {Removed.Count(r => r.MasterStays)} of all are overrides");
    }

    /// <summary>Refuses when a record that stays links to one that would be lost, and notes the topics that list one as a line.</summary>
    void LookForUses(string inputPath, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var lost = Removed.Where(r => !r.MasterStays).ToList();
        if (lost.Count == 0) return;
        var byKey = lost.DistinctBy(r => Decode(r.Rec.FormId)).ToDictionary(r => Decode(r.Rec.FormId));
        // every form a number is stored in keeps the last 12 bits of the ID, so most places need no further look
        var ends = new bool[0x1000];
        foreach (var (_, local) in byKey.Keys) ends[local & 0xFFF] = true;
        // an index past the master list counts only when the plugin stores its own records so, and an own ID only when it fits the
        // plugin's style: nearly every float would be a record otherwise
        var ownFirsts = Staying.Concat(Removed.Select(r => r.Rec)).Where(r => ids.DecodeAsRead(r.FormId).File == ids.Self).Select(r => LinkPlaces.Source.FirstOf(r.FormId)).ToHashSet();
        RemovedRecord? Lost(uint number)
        {
            if (!ends[number & 0xFFF]) return null;
            var (file, local, _, pastEnd) = ids.DecodeAsRead(number);
            if (pastEnd && !ownFirsts.Contains(LinkPlaces.Source.FirstOf(number)) || file == ids.Self && local != IdMap.Mask(local, ids.SelfStyle)) return null;
            return byKey.GetValueOrDefault(Decode(number));
        }
        // AVMD records link to each other by EditorID
        var colors = lost.Where(r => r.Rec.Sig == "AVMD" && r.EditorId != null).ToLookup(r => r.EditorId!, StringComparer.OrdinalIgnoreCase);

        var uses = new HashSet<(long By, string Text)>();   // a record can link to another in many places
        var hits = new List<(RawRecord Rec, int Field, int At)>();
        foreach (var r in Staying)
        {
            var fields = Subrecords.Parse(PluginEdit.Body(input, r), out var why);
            if (why != null) throw new EditRefusedException($"{r.Sig} {r.FormId:X8}'s fields don't add up ({why}), so it can't be told whether it links to a removed record.", "Run `sf-mod-check check` on the plugin; the record is damaged.");
            for (int f = 0; f < fields.Count; f++)
            {
                var (type, data) = fields[f];
                if (r.Sig == Topics && type == LineList)
                {
                    var lines = Enumerable.Range(0, data.Length / 4).Select(i => LinkPlaces.U32(data, i * 4)).ToList();
                    var left = lines.Where(l => Lost(l) == null).ToArray();
                    if (left.Length < lines.Count) ShorterTopics.Add((r, left));
                    continue;
                }
                for (int at = 0; at + 4 <= data.Length; at++)
                    if (Lost(LinkPlaces.U32(data, at)) != null) hits.Add((r, f, at));
                if (type == "ATAV")
                    foreach (var id in PerkActivityLinks.StreamIds(Encoding.UTF8.GetString(data).TrimEnd('\0')))
                        if (Lost(id) is { } form) uses.Add((r.Offset, $"{Shown(r)} names {form.Shown} in an activity's Stream text (ATAV)"));
                if (r.Sig == "AVMD" && type == "VNAM")
                    foreach (var named in colors[Encoding.UTF8.GetString(data).TrimEnd('\0')])
                        uses.Add((r.Offset, $"{Shown(r)} links to {named.Shown} by its EditorID (VNAM)"));
            }
        }
        Log.Write($"edit: remove: {lost.Count} records would be lost, {hits.Count} places in {hits.Select(h => h.Rec.Offset).Distinct().Count()} staying records hold one of their numbers");
        if (hits.Count > 0) hits = NotLinks(hits, Lost, uses, inputPath, folders);
        if (uses.Count > 0)
        {
            foreach (var (_, u) in uses) Log.Write($"edit: remove: {u}");
            int by = uses.Select(u => u.By).Distinct().Count();
            throw new EditRefusedException($"{by} record{(by == 1 ? " that stays links" : "s that stay link")} to what would be removed: {string.Join("; ", uses.Take(5).Select(u => u.Text))}{(uses.Count > 5 ? $"; and {uses.Count - 5} more links" : "")}.",
                $"Remove the records that link too (another {Option} in the same run), or change their links in the Creation Kit or xEdit first.{(uses.Count > 5 ? " --log lists every link." : "")}");
        }
        if (hits.Count == 0) return;
        foreach (var (r, field, at) in PluginEdit.UnreadHits(input, Header(), hits, r => ids.Decode(r.FormId) is var d && d.File != null ? (d.File.ToLowerInvariant(), d.Local) : null,
                     ids.Self, PluginEdit.MutagenStyles(PluginEdit.Layout(input).Masters, masterStyle), false, out _))
        {
            var (type, data) = Subrecords.Parse(PluginEdit.Body(input, r), out _)[field];
            Unread.Add(new(r.Sig, Shown(r), $"{SafeText.OneLine(type)} at byte {at}: {Lost(LinkPlaces.U32(data, at))!.Shown}"));
        }
    }

    byte[] Header() => input.AsSpan(0, 24 + (int)LinkPlaces.U32(input, 4)).ToArray();

    /// <summary>Asks LinkPlaces what the places are: adds the links, sure or not, to uses, and returns the places that are neither.</summary>
    List<(RawRecord Rec, int Field, int At)> NotLinks(List<(RawRecord Rec, int Field, int At)> hits, Func<uint, RemovedRecord?> lost, HashSet<(long By, string Text)> uses, string inputPath, IReadOnlyList<string> folders)
    {
        var rest = new List<(RawRecord Rec, int Field, int At)>();
        List<string> all = [Path.GetDirectoryName(Path.GetFullPath(inputPath))!, .. folders];
        var source = LinkPlaces.Open(inputPath, all);
        source.Load(hits.Select(h => KeyOf(h.Rec.FormId)).Distinct().ToList());
        var work = Directory.CreateTempSubdirectory("sf-mod-check-edit-").FullName;
        try
        {
            var found = PatchCommand.Quietly(() => LinkPlaces.Find(source, all, work, "edit"));
            foreach (var g in hits.GroupBy(h => h.Rec.Offset))
            {
                var r = g.First().Rec;
                var types = Subrecords.Parse(PluginEdit.Body(input, r), out _).Select(f => f.Type).ToList();
                var at = Enumerable.Range(0, types.Count).Where(i => types[i] != "EDID").ToList();   // LinkPlaces doesn't count the EDID
                var (links, unsure) = found[KeyOf(r.FormId)];
                foreach (var (p, sure) in links.Select(p => (p, true)).Concat(unsure.Select(p => (p, false))))
                    if (lost(p.Number) is { } target && !(r.Sig == Topics && p.Field >= 0 && types[at[p.Field]] == LineList))
                        uses.Add((r.Offset, $"{Shown(r)} {(sure ? "links" : "seems to link")} to {target.Shown}{(p.Field >= 0 ? $" ({SafeText.OneLine(types[at[p.Field]])})" : "")}"));
                var taken = links.Concat(unsure).Where(p => p.Field >= 0).Select(p => (at[p.Field], p.At)).ToHashSet();
                rest.AddRange(g.Where(h => !Enumerable.Range(h.At - 3, 7).Any(near => taken.Contains((h.Field, near)))));
            }
        }
        finally
        {
            try { Directory.Delete(work, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"edit: {work} can't be deleted: {e.Message}"); }
        }
        return rest;
    }

    /// <summary>The header without the removed records: its ONAM entries for them go, and INCC counts the interior cells that stay. The
    /// record count comes after the writing (SetCount).</summary>
    public byte[] NewHeader()
    {
        var old = Header();
        var fields = Subrecords.Parse(old.AsSpan(24), out _);
        var taken = Clean.TakeOutOfOnam(fields, number => gone.Contains(Decode(number)));
        if (TakesInteriors && fields.FindIndex(f => f.Type == "INCC") is >= 0 and var i) fields[i] = ("INCC", BitConverter.GetBytes((uint)interiorsLeft));
        Log.Write($"edit: remove: {taken.Count} ONAM entries removed, {interiorsGone} of {interiorsGone + interiorsLeft} interior cells removed");
        return Clean.PackHeader(old, fields);
    }

    /// <summary>Sets HEDR's count to the records and groups the new file has.</summary>
    public static void SetCount(byte[] output) =>
        BitConverter.GetBytes((uint)Clean.CountItems(output, 24 + LinkPlaces.U32(output, 4))).CopyTo(output, 24 + 6 + 4);   // HEDR comes first

    /// <summary>A topic's fields with a shorter list of lines. A topic without lines keeps an empty list and the count 0, as in the
    /// plugins the Creation Kit wrote.</summary>
    public static byte[] WithLines(byte[] body, uint[] lines)
    {
        var fields = Subrecords.Parse(body, out _);
        foreach (var t in LineTargets(0, lines))
        {
            int i = fields.FindIndex(f => f.Type == t.Field);
            if (i >= 0) fields[i] = (t.Field, t.Bytes);
        }
        return PluginEdit.PackFields(fields);
    }

    /// <summary>The same two fields, for the diff proof.</summary>
    public static TextTarget[] LineTargets(uint topic, uint[] lines) =>
    [
        new(topic, Topics, LineCount, 0, BitConverter.GetBytes((uint)lines.Length)),
        new(topic, Topics, LineList, 0, lines.SelectMany(BitConverter.GetBytes).ToArray()),
    ];

    /// <summary>The warning about what the plugin can't see: saves and other plugins; null when every master keeps its record.</summary>
    public string? LossWarning()
    {
        var lost = Removed.Where(r => !r.MasterStays).ToList();
        if (lost.Count == 0) return null;
        bool one = lost.Count == 1;
        return $"{(one ? $"{lost[0].Shown} is" : $"{lost.Count} of the removed records are")} in no other plugin, so a save or a plugin that uses {(one ? "it loses it" : "one of them loses it")}. "
            + "`sf-mod-check find <record> --refs` shows which plugins of your load order link to a record; run it before you replace the old plugin.";
    }
}
