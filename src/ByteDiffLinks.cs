// The byte compare's link finder (ByteDiff.cs): where the typed links sit in a record's raw bytes. A number that looks
// like a FormID isn't one, so nothing is guessed from values. Mutagen writes the record twice, with a different made-up
// FormID for each link each time; the places where the two outputs differ are the links. A place counts only when the
// raw subrecord has the same size as the written one and its number there names the same record Mutagen read. A subrecord
// that can't be proven this way is compared without mapping, and says why.
using System.Buffers.Binary;
using System.Reflection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;

namespace SfModCheck;

/// <summary>A group or a record of a plugin file, in file order. Label and Type are a group's; Id, Sig, Flags and
/// FormVersion a record's (a type 0 group's Sig is the record type it holds).</summary>
public sealed class ByteNode
{
    public long Offset, End;
    public bool Group;
    public int Type;
    public uint Label, Id, Flags;
    public ushort FormVersion;
    public string Sig = "";
    public ByteNode? Parent;
    public List<ByteNode> Kids = [];
}

/// <summary>One plugin opened for the byte compare: its record index, its groups and records, and its bytes.</summary>
public sealed class ByteFile : IDisposable
{
    public required RecordIndex Index { get; init; }
    public required RawFile Raw { get; init; }
    public ByteNode Root { get; } = new() { Group = true, Type = -1 };
    public Dictionary<long, ByteNode> ByOffset { get; } = [];
    public string Name => Path.GetFileName(Index.Path);
    public long HeaderEnd => 24 + (long)Raw.U32(4);

    /// <summary>Opens a plugin; null and the reason when it can't be read to the end.</summary>
    public static ByteFile? Open(string path, Func<string, RawHeader?> masterHeader, out string? error)
    {
        RecordIndex? ix;
        try { ix = RecordIndex.Build(path, masterHeader, out error); }
        catch (Exception e) when (Fatal.Recoverable(e)) { error = $"{path} can't be read ({e.GetType().Name}: {e.Message})"; return null; }
        if (ix == null) return null;
        var f = new ByteFile { Index = ix, Raw = new RawFile(path) };
        f.Walk(f.Root, f.HeaderEnd, f.Raw.Length);   // Build walked the same bytes to the end, so every size fits
        return f;
    }

    void Walk(ByteNode parent, long at, long end)
    {
        while (at < end)
        {
            var size = Raw.U32(at + 4);
            var n = new ByteNode { Offset = at, Parent = parent, Sig = string.Intern(Raw.Sig(at)) };
            parent.Kids.Add(n);
            if (n.Sig == "GRUP")
            {
                n.Group = true;
                n.End = at + size;
                n.Label = Raw.U32(at + 8);
                n.Type = Raw.I32(at + 12);
                n.Sig = n.Type == 0 ? string.Intern(Raw.Sig(at + 8)) : "";
                Walk(n, at + 24, n.End);
            }
            else
            {
                n.End = at + 24 + size;
                n.Flags = Raw.U32(at + 8);
                n.Id = Raw.U32(at + 12);
                n.FormVersion = Raw.U16(at + 20);
                ByOffset[at] = n;
            }
            at = n.End;
        }
    }

    /// <summary>A record's data, unpacked when compressed; null and the reason when it doesn't unpack.</summary>
    public byte[]? Body(ByteNode r, out string? problem)
    {
        problem = null;
        var size = r.End - r.Offset - 24;
        if (size > int.MaxValue) { problem = $"the record is too big to read ({size} bytes)"; return null; }
        var stored = Raw.Span(r.Offset + 24, (int)size);
        return (r.Flags & Flags.Compressed) != 0 ? Subrecords.Decompress(stored, out problem) : stored.ToArray();
    }

    public void Dispose() => Raw.Dispose();
}

/// <summary>The typed links of one record. At: offsets of 4-byte links from the start of the record's (unpacked) data.
/// NotProven: the subrecords (by offset) whose links couldn't be placed, with the reason.</summary>
public sealed class RecordLinks
{
    public SortedSet<long> At { get; } = [];
    public Dictionary<long, string> NotProven { get; } = [];
    /// <summary>Set when Mutagen couldn't read or write the record at all: no subrecord of it was mapped.</summary>
    public string? Unread;
}

public static class ByteDiffLinks
{
    /// <summary>The links of the wanted records (by offset in the file), read from a small plugin in memory that holds only
    /// those records and the records above them. When Mutagen can't read that plugin, it is split until the record that
    /// can't be read stands alone, so one bad record never hides the rest.</summary>
    public static Dictionary<long, RecordLinks> Find(ByteFile f, IEnumerable<ByteNode> wanted)
    {
        var result = new Dictionary<long, RecordLinks>();
        Find(f, wanted.OrderBy(n => n.Offset).ToArray(), result);
        return result;
    }

    static void Find(ByteFile f, ByteNode[] wanted, Dictionary<long, RecordLinks> result)
    {
        if (wanted.Length == 0) return;
        string why = "Mutagen didn't find the record";
        var left = new Dictionary<RecKey, ByteNode>();
        foreach (var g in wanted.GroupBy(n => MutagenKey(f, n.Id)))
            if (g.Count() == 1) left[g.Key] = g.First();
            else foreach (var n in g) result[n.Offset] = new RecordLinks { Unread = "Mutagen reads two records under its FormID" };
        try
        {
            using var view = new BytesView(Small(f, wanted), f.Name, new BinaryReadParameters { MasterFlagsLookup = DiffFields.Styles(f.Index) }, stringsFrom: null, owners: false);
            foreach (var rec in view.Mod.EnumerateMajorRecords())
                if (left.Remove(DiffFields.KeyOf(rec.FormKey, view.Mod.ModKey), out var n)) result[n.Offset] = Of(f, n, rec);
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            why = $"Mutagen can't read the record ({e.GetType().Name})";
            Log.Write($"byte diff: {SafeText.OneLine(f.Name)}: {wanted.Length} record(s): {e.GetType().Name}: {SafeText.OneLine(e.Message)}");
            var rest = left.Values.OrderBy(n => n.Offset).ToArray();
            if (rest.Length > 1)
            {
                Find(f, rest[..(rest.Length / 2)], result);
                Find(f, rest[(rest.Length / 2)..], result);
                return;
            }
        }
        foreach (var n in left.Values) result[n.Offset] = new RecordLinks { Unread = why };
    }

    /// <summary>The key Mutagen gives a stored FormID: a master index past the end of the list reads as the plugin's own.</summary>
    static RecKey MutagenKey(ByteFile f, uint id)
    {
        var k = f.Index.KeyOf(id, out var pastEnd);
        return pastEnd ? new RecKey("", f.Index.OwnLocal(id)) : k;
    }

    /// <summary>The plugin's header, the wanted records (sorted by offset), and the groups and records they sit under.</summary>
    static byte[] Small(ByteFile f, ByteNode[] wanted)
    {
        var offsets = wanted.Select(n => n.Offset).ToArray();
        bool Holds(ByteNode g)
        {
            int i = Array.BinarySearch(offsets, g.Offset);
            if (i < 0) i = ~i;
            return i < offsets.Length && offsets[i] < g.End;
        }
        var s = new MemoryStream();
        s.Write(f.Raw.Span(0, (int)f.HeaderEnd));
        void Emit(ByteNode parent)
        {
            for (int i = 0; i < parent.Kids.Count; i++)
            {
                var n = parent.Kids[i];
                if (n.Group)
                {
                    if (!Holds(n)) continue;
                    var at = s.Position;
                    s.Write(f.Raw.Span(n.Offset, 24));
                    Emit(n);
                    var end = s.Position;
                    s.Position = at + 4;
                    s.Write(BitConverter.GetBytes((uint)(end - at)));
                    s.Position = end;
                    continue;
                }
                // a record is kept when it is wanted, or when the group after it holds its children and one of those is
                bool above = i + 1 < parent.Kids.Count && parent.Kids[i + 1] is { Group: true, Type: 1 or 6 or 7 or 10 } g && Holds(g);
                if (above || Array.BinarySearch(offsets, n.Offset) >= 0)
                {
                    s.Write(f.Raw.Span(n.Offset, 8));
                    s.Write(BitConverter.GetBytes(n.Flags & ~Flags.Deleted));   // Mutagen writes no data for a deleted record
                    s.Write(f.Raw.Span(n.Offset + 12, checked((int)(n.End - n.Offset - 12))));
                }
            }
        }
        Emit(f.Root);
        return s.ToArray();
    }

    static RecordLinks Of(ByteFile f, ByteNode node, IMajorRecordGetter rec)
    {
        var links = new RecordLinks();
        var body = f.Body(node, out var bad);
        if (body == null) { links.Unread = bad; return links; }
        try
        {
            var marks = new Markers(rec.FormKey.ModKey, 0);
            var one = Written(rec, marks);
            var two = Written(rec, new Markers(rec.FormKey.ModKey, uint.MaxValue));
            Compare(f, body, one, two, marks, links);
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            links.Unread = $"Mutagen can't write the record in a way that shows its links ({e.GetType().Name})";
            Log.Write($"byte diff: {SafeText.OneLine(f.Name)} {node.Sig} {node.Id:X8}: {e.GetType().Name}: {SafeText.OneLine(e.Message)}");
        }
        return links;
    }

    /// <summary>Fills links from the record's raw data and Mutagen's two copies of it.</summary>
    static void Compare(ByteFile f, byte[] body, byte[] one, byte[] two, Markers marks, RecordLinks links)
    {
        var (raw, _, rawBad) = RecordLayouts.Parse(body, int.MaxValue);
        var (written, _, writtenBad) = RecordLayouts.Parse(one, int.MaxValue);
        if (rawBad != null || writtenBad != null || one.Length != two.Length)
        {
            links.Unread = rawBad ?? "Mutagen's copy of the record can't be split into subrecords";
            return;
        }
        var bySig = written.GroupBy(x => x.Sig).ToDictionary(g => g.Key, g => g.Select(w => (Data: one.AsMemory((int)w.Offset + 6, (int)w.Size), Links: Places(one, two, w, marks))).ToList());
        foreach (var g in raw.GroupBy(x => x.Sig))
        {
            var rs = g.ToList();
            var ws = bySig.GetValueOrDefault(g.Key) ?? [];
            bool anyLinks = ws.Any(w => w.Links.Count > 0);
            int next = 0;
            for (int i = 0; i < rs.Count; i++)
            {
                var r = rs[i];
                string? why = ws.Count == 0 ? "Mutagen doesn't keep it" : $"Mutagen keeps {ws.Count} of {rs.Count}";
                if (ws.Count == rs.Count) why = Place(f, body, r, ws[i].Data.Span, ws[i].Links, anyLinks, links);
                else
                    // Mutagen keeps another number of them: take the next written one that fits this one
                    for (int k = next; k < ws.Count; k++)
                        if (ws[k].Data.Length == r.Size && Place(f, body, r, ws[k].Data.Span, ws[k].Links, true, links) == null) { why = null; next = k + 1; break; }
                if (why != null && r.Size >= 4) links.NotProven[r.Offset] = why;   // under 4 bytes there is no room for a link
            }
        }
    }

    /// <summary>Adds a written subrecord's links to the raw one's, or says why they can't be placed (none is added then).
    /// exact: another subrecord of the type holds a link, so one written without any must have the same bytes as the raw one.</summary>
    static string? Place(ByteFile f, byte[] body, LayoutField r, ReadOnlySpan<byte> written, List<(long At, FormKey Key)> places, bool exact, RecordLinks links)
    {
        if (places.Count == 0)
        {
            if (exact) return written.SequenceEqual(body.AsSpan((int)r.Offset + 6, (int)r.Size)) ? null : "Mutagen writes it with other bytes";
            // a localized plugin's text is a 4-byte number here and text there; a link is always written as 4 bytes
            bool text = r.Size == 4 && (f.Index.Header.Flags & Flags.Localized) != 0;
            return written.Length >= r.Size || text ? null : $"Mutagen writes only {written.Length} of its {r.Size} bytes";
        }
        if (written.Length != r.Size) return $"Mutagen writes it in another size ({r.Size} bytes here, {written.Length} there)";
        var self = ModKey.FromFileName(f.Name);
        foreach (var (at, key) in places)
        {
            var have = MutagenKey(f, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan((int)(r.Offset + 6 + at))));
            var want = DiffFields.KeyOf(key, self);
            var style = want.Own ? f.Index.Header.Style : f.Index.MasterStyles.GetValueOrDefault(want.File);
            if (have.File != want.File || have.Local != IdMap.Mask(want.Local, style)) return "a link in it doesn't sit where Mutagen writes it";
        }
        foreach (var (at, _) in places) links.At.Add(r.Offset + 6 + at);
        return null;
    }

    static List<(long At, FormKey Key)> Places(byte[] one, byte[] two, LayoutField w, Markers marks)
    {
        var l = new List<(long, FormKey)>();
        int start = (int)w.Offset + 6, end = start + (int)w.Size;
        for (int i = start; i < end; i++)
        {
            if (one[i] == two[i]) continue;
            // every byte of a made-up FormID differs between the two outputs, so i is its first byte
            l.Add((i - start, marks.KeyOf(BinaryPrimitives.ReadUInt32LittleEndian(one.AsSpan(i)))));
            i += 3;
        }
        return l;
    }

    /// <summary>The record's (unpacked) data as Mutagen writes it with made-up FormIDs. Its child records are left out.</summary>
    static byte[] Written(IMajorRecordGetter rec, Markers marks)
    {
        var bundle = new WritingBundle(GameConstants.Get(GameRelease.Starfield)) { CleanNulls = false };
        Package.SetValue(bundle, marks);
        var s = new OneRecord();
        try
        {
            using var w = new MutagenWriter(s, bundle, dispose: false);
            ((IBinaryItem)rec).WriteToBinary(w);
        }
        catch (Exception) when (s.Done) { /* OneRecord stopped the write at the record's end */ }
        var b = s.ToArray();
        var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4));
        var data = b.AsSpan(24, size);
        if ((BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8)) & Flags.Compressed) == 0 || size == 0) return data.ToArray();
        return Subrecords.Decompress(data, out var why) ?? throw new InvalidDataException(why);
    }

    /// <summary>The one part of Mutagen this needs that isn't public (Mutagen is pinned; the tests fail if it goes).</summary>
    static readonly PropertyInfo Package = typeof(WritingBundle).GetProperty("SeparatedMasterPackage", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new MissingMemberException("Mutagen's WritingBundle has no SeparatedMasterPackage");

    /// <summary>A stream that stops the write when a record is finished and its child group would start (a worldspace
    /// would otherwise write every cell in it).</summary>
    sealed class OneRecord : MemoryStream
    {
        public bool Done { get; private set; }

        void Check()
        {
            if (Position < 24 || Position != Length) return;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(GetBuffer().AsSpan(4));
            if (size == 0 || Position != 24 + (long)size) return;   // the size is filled in when the record ends
            Done = true;
            throw new EndOfStreamException("the record is complete");
        }

        public override void Write(byte[] buffer, int offset, int count) { Check(); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Check(); base.Write(buffer); }
        public override void WriteByte(byte value) { Check(); base.WriteByte(value); }
        protected override void Dispose(bool disposing) { }   // Mutagen closes the stream after a compressed record, then goes back to fill in the size
    }

    /// <summary>Hands out a made-up FormID per link: 0x5A000000 plus a count, or with flip every bit of it turned over.</summary>
    sealed class Markers(ModKey self, uint flip) : IReadOnlySeparatedMasterPackage
    {
        const uint First = 0x5A000000;
        readonly List<FormKey> keys = [];
        public ModKey CurrentMod => self;
        public IReadOnlyMasterReferenceCollection Raw => throw new NotSupportedException();
        public bool TryLookupModKey(ModKey modKey, bool reference, out MasterStyle style, out uint index) => throw new NotSupportedException();
        public FormKey GetFormKey(FormID formId, bool reference) => throw new NotSupportedException();

        public FormID GetFormID(FormKey formKey)
        {
            if (formKey == FormKey.Null) return FormID.Null;
            keys.Add(formKey);
            return new FormID((First + (uint)keys.Count - 1) ^ flip);
        }

        public FormKey KeyOf(uint marker) => marker - First < keys.Count ? keys[(int)(marker - First)]
            : throw new InvalidDataException("Mutagen's two copies of the record differ outside its links");
    }
}
