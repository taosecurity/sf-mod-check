// `sf-mod-check copy --into` (0.37.0): the plugin the copies go into (CopyTarget), and the merge of the two (CopyMerge).
// The plugin is only read; the result is the new file at --out. Its master list stays, and the masters the copies need go at
// its end. That can move the numbers of its own records, which are then renumbered through LinkPlaces, as the copies are.
// The merge goes by the records and not by the groups' places: what belongs to a cell, worldspace, quest or topic that the
// plugin holds goes under that one, wherever it is, and that one stays as the plugin has it.
// Design: NOTES.md, "0.37.0", "Step 5, design of `copy`" and "Step 8, second part".
using System.Buffers.Binary;
using System.Text;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

/// <summary>The plugin of --into.</summary>
sealed class CopyTarget
{
    readonly Dictionary<FormKey, RawRecord> byKey = [];
    readonly HashSet<uint> ownIds = [];
    readonly uint headerSize;
    readonly Dictionary<string, Style> styles = new(StringComparer.OrdinalIgnoreCase);
    readonly Func<string, string?> find;
    List<string> added = [];

    public string FilePath { get; }
    public string Name { get; }
    public byte[] Bytes { get; }
    public Style Style { get; }
    /// <summary>The form its own records' numbers have; a light plugin can store them in the full form.</summary>
    public Style OwnForm { get; }
    public List<string> Masters { get; }
    public List<RawRecord> Records { get; }
    public LinkPlaces.Source Source { get; }
    /// <summary>The links of its records, by their numbers in it; empty when its own numbers stay.</summary>
    public Dictionary<FormKey, LinkPlaces.Found> Links { get; private set; } = [];
    /// <summary>Whether its own records get new numbers.</summary>
    public bool Renumbered => added.Any(m => StyleOf(m) == OwnForm);
    /// <summary>Whether the new masters can move a number of its own: that of a record, or one in the full form, which a light plugin can have too.</summary>
    public bool Moves => added.Any(m => StyleOf(m) is var s && (s == Style.Full || s == Style));

    /// <param name="folders">where its masters are, all of them found before</param>
    public CopyTarget(string path, IReadOnlyList<string> folders, Func<string, string?> find)
    {
        (FilePath, Name, Bytes) = (path, Path.GetFileName(path), File.ReadAllBytes(path));
        (Style, Masters, headerSize, Records) = PluginEdit.Layout(Bytes);
        this.find = find;
        Source = LinkPlaces.Open(path, [Path.GetDirectoryName(path)!, .. folders]);
        OwnForm = Source.OwnRecord is { } own ? Source.Ids.Decode(own).Written : Style;
        foreach (var r in Records)
        {
            byKey.TryAdd(KeyOf(r), r);
            if (Source.Decode(r.FormId) is var (file, local) && file == Name) ownIds.Add(local);
        }
    }

    Style StyleOf(string master) => styles.TryGetValue(master, out var s) ? s : styles[master] = RawHeader.Read(find(master)!)!.Style;

    /// <summary>What a number of the new file means.</summary>
    public Func<uint, FormKey> Reader(string outName)
    {
        var ids = new IdMap(outName, Style, Masters.Concat(added).Select(m => (m, StyleOf(m))));
        return number => ids.DecodeAsRead(number) is var (file, local, _, _) ? new(ModKey.FromFileName(file), IdMap.Mask(local, file == outName ? Style : StyleOf(file))) : default;
    }

    public FormKey KeyOf(RawRecord r) => KeyOf(r.FormId);
    public FormKey KeyOf(uint number) => Source.Decode(number) is var (file, local) ? new(ModKey.FromFileName(file), local) : default;
    public bool Holds(FormKey key) => byKey.ContainsKey(key);
    uint Last => ownIds.Count > 0 ? ownIds.Max() : 0;
    uint NextId => BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(24 + 6 + 8));

    /// <summary>The IDs new records can take: from the header's next free one, or after the last record when the header's is behind it, and
    /// then what is free below.</summary>
    public IEnumerable<uint> FreeIds()
    {
        uint max = Style switch { Style.Light => 0xFFF, Style.Medium => 0xFFFF, _ => 0xFFFFFF };
        uint next = NextId & 0xFFFFFF;
        if (next <= Last || next > max) next = Math.Max(Last + 1, LinkPlaces.FirstModId);
        for (var id = next; id <= max; id++) yield return id;
        for (var id = LinkPlaces.FirstModId; id < next && id <= max; id++)
            if (!ownIds.Contains(id)) yield return id;
    }

    /// <summary>The first number of a file: its style, and its place among the masters of that style.</summary>
    internal static uint First(Style form, int index) => form switch
    {
        Style.Light => 0xFE000000u | (uint)index << 12,
        Style.Medium => 0xFD000000u | (uint)index << 16,
        _ => (uint)index << 24,
    };

    /// <summary>The master list with what the copies need at its end.</summary>
    public List<string> Add(IEnumerable<string> needed)
    {
        added = needed.Where(m => !Masters.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
        return [.. Masters, .. added];
    }

    int Count(Style s) => Source.Ids.List(s).Count + added.Count(m => StyleOf(m) == s);

    /// <summary>The number of a record of its own in the new file.</summary>
    public uint Own(uint local) => First(OwnForm, Count(OwnForm)) | local;

    /// <summary>A number of this plugin as the new file has it. Only its own can change, and they keep their form.</summary>
    public uint Move(uint number)
    {
        var (file, local, form) = Source.Ids.Decode(number);
        return file == Name ? First(form, Count(form)) | local : number;
    }

    public string Shown(RawRecord r)
    {
        string? edid = null;
        try { edid = RecordIndex.EditorId(PluginEdit.Body(Bytes, r)); }
        catch (Exception e) when (Fatal.Recoverable(e)) { }   // the key names a damaged record
        return CopyRecords.Shown(r.Sig, edid, KeyOf(r));
    }

    /// <summary>Finds the links that have to be renumbered. Refuses when a record can't be.</summary>
    public void FindLinks(IReadOnlyList<string> folders, string work)
    {
        if (!Moves) return;
        const string fix = "Leave out --into and copy into a new plugin, or add the masters to the plugin in the Creation Kit or xEdit first.";
        var why = $"the copies need {string.Join(", ", added.Select(SafeText.OneLine))} as new master(s) of {SafeText.OneLine(Name)}, which changes the numbers of its own records";
        if (Records.Find(r => Source.Ids.Decode(r.FormId).File == null) is { Sig: not null } past)
            throw new EditRefusedException($"{why}, and {Shown(past)} has a number past the end of the master list.", fix);
        if (byKey.Count != Records.Count)
            throw new EditRefusedException($"{why}, and it holds a record twice.", $"Run `sf-mod-check check` on {SafeText.OneLine(Name)}, and take one of the two out.");
        Source.Load(byKey.Keys.ToList());
        foreach (var (key, r) in byKey)
            try { _ = Source.Records[key].Fields; }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                throw new EditRefusedException($"{why}, and {Shown(r)} is damaged ({SafeText.OneLine(e.Message)}).", $"Run `sf-mod-check check` on {SafeText.OneLine(Name)}.");
            }
        Links = PatchCommand.Quietly(() => LinkPlaces.Find(Source, [Path.GetDirectoryName(FilePath)!, .. folders], work, "copy"));
        foreach (var (key, r) in byKey)
            if (Links[key].Unplaced.FirstOrDefault(p => Move(p.Number) != p.Number) is { File: not null } stuck)
                throw new EditRefusedException($"{why}, and {Shown(r)} {(stuck.Field < 0 ? "links to one of them where copy can't tell the place"
                    : $"seems to link to one of them in its {SafeText.OneLine(Source.Records[key].Fields[stuck.Field].Sig)} field, where copy can't renumber links")}.", fix);
        Log.Write($"copy: {Name}: its own numbers change, {Links.Values.Sum(l => l.Links.Count(p => Move(p.Number) != p.Number))} links to renumber");
    }

    /// <summary>The header with the new masters, and with the ONAM entries and the next free ID as the new file has them.</summary>
    /// <param name="lastNew">the highest ID of a new record, or 0</param>
    public byte[] Header(uint lastNew)
    {
        var fields = Subrecords.Parse(Bytes.AsSpan(24, (int)headerSize), out _);
        // the master list comes after the author and the description
        int at = fields.FindLastIndex(f => f.Type is "HEDR" or "CNAM" or "SNAM" or "MAST");
        if (fields[at].Type == "MAST" && at + 1 < fields.Count && fields[at + 1].Type == "DATA") at++;
        fields.InsertRange(at + 1, added.Select(m => ("MAST", (byte[])[.. Encoding.UTF8.GetBytes(m), 0])));
        for (int i = 0; i < fields.Count; i++)
            if (fields[i].Type == "ONAM")
                fields[i] = ("ONAM", Enumerable.Range(0, fields[i].Data.Length / 4).SelectMany(n => BitConverter.GetBytes(Move(LinkPlaces.U32(fields[i].Data, n * 4)))).ToArray());
        var header = Clean.PackHeader(Bytes.AsSpan(0, 24).ToArray(), fields);
        var last = Math.Max(Last, lastNew);
        if (last > 0 && (NextId & 0xFFFFFF) <= last) BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24 + 6 + 8), NextId & 0xFF000000 | last + 1);
        return header;
    }

    /// <summary>The plugin under this header, with its own numbers as the new file has them.</summary>
    public byte[] Rewritten(byte[] header) => PluginEdit.Rewrite(Bytes, header, (rec, _) =>
    {
        if (!Moves) return null;
        var moved = Links[KeyOf(rec)].Links.Select(p => (Place: p, New: Move(p.Number))).Where(p => p.New != p.Place.Number).ToList();
        return new(Move(rec.FormId), moved.Count == 0 ? null : body => CopyRecords.Renumber(body, moved, null, null));
    }, (label, _) => Move(label));

    /// <summary>How many interior cells it holds.</summary>
    public int Interiors()
    {
        int n = 0;
        using var f = new RawFile(FilePath);
        var walker = new RawWalker(f, deep: false, (_, _, _) => { });
        walker.OnRecord = r => { if (r.Sig == "CELL" && walker.CurrentGroupType == 3) n++; };
        walker.Walk();
        return n;
    }
}

static class CopyMerge
{
    /// <summary>A record with its bytes, or a group with its header and what it holds.</summary>
    sealed class Item(ReadOnlyMemory<byte> bytes, List<Item>? items)
    {
        public ReadOnlyMemory<byte> Bytes => bytes;
        public List<Item>? Items => items;
        uint At(int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.Span[at..]);
        public uint FormId => At(12);
        public int Type => (int)At(12);
        public uint Label => At(8);
        public bool IsChildGroup => items != null && PluginEdit.ChildGroups.Contains(Type);
        public bool IsPlainGroup => items != null && !IsChildGroup;
    }

    /// <summary>Puts the copies' groups into the plugin's. A record the plugin holds stays as it is.</summary>
    /// <param name="into">the plugin, and the copies in the same form, both under the new file's header</param>
    /// <param name="start">where their groups start</param>
    /// <param name="key">the record a number of the new file means</param>
    /// <param name="donor">the plugin the copies come from: a new top group goes where that one has it</param>
    public static byte[] Merge(byte[] into, byte[] copies, int start, Func<uint, FormKey> key, byte[] donor)
    {
        var order = Parse(donor, 24 + BinaryPrimitives.ReadInt32LittleEndian(donor.AsSpan(4)), donor.Length).Select(g => g.Label).ToList();
        var top = Parse(into, start, into.Length);
        var holders = new Dictionary<FormKey, List<Item>>();   // the list each record of the plugin is in
        void Index(List<Item> items)
        {
            foreach (var i in items)
                if (i.Items != null) Index(i.Items); else holders.TryAdd(key(i.FormId), items);
        }
        Index(top);

        void Add(List<Item> to, List<Item> from)
        {
            FormKey parent = default;
            foreach (var item in from)
            {
                if (item.Items == null)
                {
                    parent = key(item.FormId);
                    if (holders.ContainsKey(parent)) continue;
                    // a worldspace's own cell comes before its blocks
                    var before = to.FindIndex(i => i.IsPlainGroup);
                    to.Insert(before < 0 ? to.Count : before, item);
                    holders[parent] = to;
                    continue;
                }
                var (list, at) = item.IsChildGroup ? BesideParent(parent, item) : Place(to, item);
                bool made = at >= list.Count || !Same(list[at], item);
                if (made) list.Insert(at, new(item.Bytes, []));
                var group = list[at];
                Add(group.Items!, item.Items);
                if (made && group.Items!.Count == 0) list.Remove(group);   // all of it went elsewhere
            }
        }
        (List<Item>, int) BesideParent(FormKey parent, Item group)
        {
            var list = holders[parent];
            return (list, list.FindIndex(i => i.Items == null && key(i.FormId) == parent) + 1);
        }
        // the group's place among these, or where a new one goes
        (List<Item>, int) Place(List<Item> to, Item group)
        {
            if (to.FindIndex(i => Same(i, group)) is >= 0 and var found) return (to, found);
            if (group.Type == 0)
            {
                foreach (var label in Enumerable.Reverse(order.TakeWhile(l => l != group.Label)))
                    if (to.FindIndex(i => i.Label == label) is >= 0 and var after) return (to, after + 1);
                return (to, 0);
            }
            var next = to.FindIndex(i => i.IsPlainGroup && (i.Type, i.Label).CompareTo((group.Type, group.Label)) > 0);
            return (to, next < 0 ? to.Count : next);
        }
        Add(top, Parse(copies, start, copies.Length));

        var merged = new MemoryStream(into.Length + copies.Length);
        merged.Write(into, 0, start);
        foreach (var i in top) Write(merged, i);
        return merged.ToArray();
    }

    /// <summary>Whether two groups in one place are the same one. The groups in and beside a cell are told by their type, because a light plugin
    /// can label them in another form.</summary>
    static bool Same(Item a, Item b) => a.Items != null && a.Type == b.Type && (PluginEdit.FormIdGroups.Contains(a.Type) || a.Label == b.Label);

    static List<Item> Parse(byte[] plugin, int at, int end)
    {
        var items = new List<Item>();
        while (at < end)
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(plugin.AsSpan(at + 4));
            bool group = plugin.AsSpan(at, 4).SequenceEqual("GRUP"u8);
            if (!group) size += 24;
            items.Add(group ? new(plugin.AsMemory(at, 24), Parse(plugin, at + 24, at + size)) : new(plugin.AsMemory(at, size), null));
            at += size;
        }
        return items;
    }

    static void Write(MemoryStream to, Item item)
    {
        var start = (int)to.Position;
        to.Write(item.Bytes.Span);
        if (item.Items == null) return;
        foreach (var i in item.Items) Write(to, i);
        BinaryPrimitives.WriteInt32LittleEndian(to.GetBuffer().AsSpan(start + 4), (int)to.Position - start);
    }
}
