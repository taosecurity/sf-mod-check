// `edit --remove <record>...` (0.37.0): takes records out of the plugin, new ones and overrides. Refused while a record that stays
// links to one that would be lost: a new record, or an override of a record its master doesn't have. An override whose
// master has the record can always go, because links to it then find the master's.
// RecordUses finds what names a lost record: a link refuses the edit, data is left alone, and bytes nobody reads give a WARNING.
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
    public const string Why = "it may still link to a removed record, because a field holds that number in bytes sf-mod-check can't read; it can't check it yet, so look at the record in the Creation Kit";
    public override string ToString() => $"{Name}: {Why} ({Detail})";
}

/// <summary>What --remove takes out, and what has to change with it.</summary>
sealed class RecordRemoval
{
    public const string Option = "--remove", WithChildren = "--with-children";
    internal const string Topics = "DIAL", LineList = "TIFL", LineCount = "TIFC";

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

    (string File, uint Local) Decode(uint number) => PluginEdit.DecodeFor(ids, number);
    FormKey KeyOf(uint number) => PluginEdit.KeyFor(ids, number);

    string? EditorId(RawRecord r)
    {
        try { return RecordIndex.EditorId(PluginEdit.Body(input, r)) is { Length: > 0 } name ? name : null; }
        catch (EditRefusedException) { return null; }   // a damaged record can go too; its key names it
    }

    string Shown(RawRecord r) => CopyRecords.Shown(r.Sig, EditorId(r), KeyOf(r.FormId));

    /// <summary>The key the diff proof knows a record by.</summary>
    public RecKey DiffKey(RawRecord r) => PluginEdit.DiffKey(ids, r.FormId);

    /// <summary>What the names mean. Throws EditRefusedException when a record can't go.</summary>
    /// <param name="names">EditorIDs, FormKeys or console FormIDs</param>
    /// <param name="chosen">the records of --remove-chosen</param>
    /// <param name="withChildren">also everything under a named cell, worldspace, quest or topic</param>
    /// <param name="folders">where the plugin's masters are, the Data folder last</param>
    public static RecordRemoval Plan(byte[] input, List<RawRecord> records, IdMap ids, IReadOnlyList<string> names, IReadOnlyList<RawRecord> chosen, bool withChildren,
        string inputPath, Func<string, string?> masterPath, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var plan = new RecordRemoval(input, ids);
        plan.Choose(records, names, chosen, withChildren, masterPath, masterStyle);
        plan.LookForUses(inputPath, masterStyle, folders);
        return plan;
    }

    void Choose(List<RawRecord> records, IReadOnlyList<string> names, IReadOnlyList<RawRecord> chosen, bool withChildren, Func<string, string?> masterPath, Func<string, Style?> masterStyle)
    {
        var self = SafeText.OneLine(ids.Self);
        var named = chosen.Select(r => r.Offset).ToHashSet();
        foreach (var name in names) named.Add(PluginEdit.TheOne(input, records, ids, name, Option).Offset);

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
        var byKey = lost.DistinctBy(r => r.Key).ToDictionary(r => r.Key);
        var found = new RecordUses(input, ids, Staying.Concat(Removed.Select(r => r.Rec)), byKey.ToDictionary(r => r.Key, r => (r.Value.Rec.Sig, r.Value.EditorId)));
        foreach (var r in Staying.Where(r => r.Sig == Topics))
            foreach (var (_, data) in Subrecords.Parse(PluginEdit.Body(input, r), out _).Where(f => f.Type == LineList))
            {
                var lines = Enumerable.Range(0, data.Length / 4).Select(i => LinkPlaces.U32(data, i * 4)).ToList();
                var left = lines.Where(l => found.Named(l) == null).ToArray();
                if (left.Length < lines.Count) ShorterTopics.Add((r, left));
            }
        found.Find(Staying, inputPath, folders, "a removed record", (sig, field) => sig == Topics && field == LineList);
        if (found.Uses.Count > 0)
        {
            // a record can link to another in many places
            var uses = found.Uses.Select(u => (By: u.By.Offset, Text: (Shown(u.By), byKey[u.Of].Shown) is var (by, target) ? u.Kind switch
            {
                UseKind.Text => $"{by} names {target} in an activity's Stream text (ATAV)",
                UseKind.Name => $"{by} links to {target} by its EditorID (VNAM)",
                _ => $"{by} {(u.Kind == UseKind.Unsure ? "seems to link" : "links")} to {target}{(u.Field != null ? $" ({SafeText.OneLine(u.Field)})" : "")}",
            } : "")).Distinct().ToList();
            foreach (var (_, u) in uses) Log.Write($"edit: remove: {u}");
            int by = uses.Select(u => u.By).Distinct().Count();
            throw new EditRefusedException($"{by} record{(by == 1 ? " that stays links" : "s that stay link")} to what would be removed: {string.Join("; ", uses.Take(5).Select(u => u.Text))}{(uses.Count > 5 ? $"; and {uses.Count - 5} more links" : "")}.",
                $"Remove the records that link too (another {Option} in the same run), or point their links at another record first ({LinkRedirect.Option} in an earlier run).{(uses.Count > 5 ? " --log lists every link." : "")}");
        }
        foreach (var (r, field, at, of) in found.Unread(masterStyle))
            Unread.Add(new(r.Sig, Shown(r), $"{SafeText.OneLine(field)} at byte {at}: {byKey[of].Shown}"));
    }

    byte[] Header() => input.AsSpan(0, 24 + (int)LinkPlaces.U32(input, 4)).ToArray();

    /// <summary>The header without the removed records: its ONAM and TNAM entries for them go, and INCC counts the interior cells that stay. The
    /// record count comes after the writing (SetCount).</summary>
    public byte[] NewHeader()
    {
        var old = Header();
        var fields = Subrecords.Parse(old.AsSpan(24), out _);
        var taken = Clean.TakeOutOfOnam(fields, number => gone.Contains(Decode(number)));
        int listed = TakeOutOfTnam(fields, number => gone.Contains(Decode(number)));
        if (TakesInteriors && fields.FindIndex(f => f.Type == "INCC") is >= 0 and var i) fields[i] = ("INCC", BitConverter.GetBytes((uint)interiorsLeft));
        Log.Write($"edit: remove: {taken.Count} ONAM and {listed} TNAM entries removed, {interiorsGone} of {interiorsGone + interiorsLeft} interior cells removed");
        return Clean.PackHeader(old, fields);
    }

    /// <summary>Takes these numbers out of the header's lists of scenes and topics (TNAM: a record type, then FormIDs), which name only records the
    /// plugin holds. A list that has none left goes. Returns how many went.</summary>
    internal static int TakeOutOfTnam(List<(string Type, byte[] Data)> fields, Func<uint, bool> gone)
    {
        int taken = 0;
        for (int i = fields.Count - 1; i >= 0; i--)
        {
            if (fields[i].Type != "TNAM" || fields[i].Data.Length < 8 || fields[i].Data.Length % 4 != 0) continue;
            var numbers = Enumerable.Range(1, fields[i].Data.Length / 4 - 1).Select(n => LinkPlaces.U32(fields[i].Data, n * 4)).ToList();
            var left = numbers.Where(n => !gone(n)).ToList();
            if (left.Count == numbers.Count) continue;
            taken += numbers.Count - left.Count;
            if (left.Count == 0) fields.RemoveAt(i);
            else fields[i] = ("TNAM", [.. fields[i].Data.AsSpan(0, 4), .. left.SelectMany(BitConverter.GetBytes)]);
        }
        return taken;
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
