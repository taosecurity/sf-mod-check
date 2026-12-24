// The fields whose numbers neither Mutagen nor BuildKit's RecordCopy reads rightly (0.37.0). LinkPlaces, the proofs, `clean` and `edit
// --drop-master` ask here, so each layout is in one place:
//   REFR XNSE - a navmesh spline's references: FormIDs in reflection data, each after the name of its side. Both readers miss them.
//   REFR XSL1 - snap links: a count, then for each the linked object, a count of node pairs and the pairs. Mutagen takes the count, and some
//               node numbers, for links into the first master.
//   REFR XWCN - a count of water rows, which Mutagen takes for a link.
//   INFO TRDA - bytes 4 to 7 are the line's voice file number. Its low 24 bits name the file. The top byte is the place of the plugin the
//               file belongs to among the full masters (after the last: the plugin itself), or FE or FD for a light or medium one.
// Design: NOTES.md, "0.37.0", "Step 16, first part".
using System.Buffers.Binary;
using System.Text;

namespace SfModCheck;

static class HiddenNumbers
{
    /// <summary>Where a placed object's field holds links, when it is one of the fields above: the only places in it that do. Null for any other
    /// field, and for one that isn't laid out as expected (Misfit).</summary>
    public static List<int>? Links(string record, string field, byte[] data) => (record, field) switch
    {
        ("REFR", "XNSE") => Spline(data),
        ("REFR", "XSL1") => Snaps(data),
        ("REFR", "XWCN") => [],
        _ => null,
    };

    /// <summary>The numbers in a record's fields that Mutagen can take for links into the first full master, and that are none.</summary>
    public static HashSet<uint> Counts(string record, IEnumerable<(string Type, byte[] Data)> fields) =>
        fields.SelectMany(f => Links(record, f.Type, f.Data) is { } links ? Enumerable.Range(0, f.Data.Length / 4).Select(i => i * 4).Except(links).Select(at => LinkPlaces.U32(f.Data, at)) : [])
            .Where(n => n is > 0 and < LinkPlaces.FirstModId).ToHashSet();

    /// <summary>Whether a spline can't be read, so nobody knows where its links are. (RecordCopy still knows snap links.)</summary>
    public static bool Misfit(string record, string field, byte[] data) => (record, field) == ("REFR", "XNSE") && Spline(data) == null;

    /// <summary>Whether Mutagen lists every link of a record type, so that LinkPlaces has nothing to add: a navmesh, whose geometry is full of numbers
    /// that are some record's by chance.</summary>
    public static bool ReadWhole(string record) => record == "NAVM";

    /// <summary>Whether LinkPlaces finds every link in a field that Mutagen keeps as bytes, so that any other number in it is none: the navmesh map's entries
    /// (it reads them itself, or is unsure about each number), traversals and reflection data (BuildKit knows their layouts).</summary>
    public static bool LinksKnown(string record, string field, byte[] data) =>
        (record, field) is ("NAVI", "NVMI") or ("CELL" or "REFR", "XTV2") || data.AsSpan().StartsWith("BETH"u8);

    static List<int>? Snaps(byte[] d)
    {
        var found = new List<int>();
        long at = 4;
        for (; at + 8 <= d.Length; at += 8 + 8L * LinkPlaces.U32(d, (int)at + 4)) found.Add((int)at);
        return at == d.Length && d.Length >= 4 && LinkPlaces.U32(d, 0) == found.Count ? found : null;
    }

    /// <summary>Reflection data is chunks: four letters, a size, that many bytes. The references are a LIST of ChunkDataRef: a side (a length
    /// and a text) and a FormID each. All 11,390 splines of six official plugins read so.</summary>
    static List<int>? Spline(byte[] d)
    {
        var found = new List<int>();
        byte[]? names = null;
        for (long next, at = 0; at < d.Length; at = next)
        {
            if (at + 8 > d.Length || (next = at + 8 + LinkPlaces.U32(d, (int)at + 4)) > d.Length) return null;
            var chunk = d.AsSpan((int)at + 8, (int)(next - at) - 8);
            if (at == 0 && !d.AsSpan().StartsWith("BETH"u8)) return null;
            if (d.AsSpan((int)at).StartsWith("STRT"u8)) names = chunk.ToArray();
            if (!d.AsSpan((int)at).StartsWith("LIST"u8)) continue;
            if (names == null || chunk.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(chunk) is var name && (name >= names.Length || !names.AsSpan((int)name).StartsWith("NavMeshSplineExtraData::ChunkDataRef\0"u8))) return null;
            int i = 8;
            for (uint n = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]); n > 0; n--)
            {
                if (i + 2 > chunk.Length || (i += 2 + BinaryPrimitives.ReadUInt16LittleEndian(chunk[i..])) + 4 > chunk.Length) return null;
                found.Add((int)at + 8 + i);
                i += 4;
            }
            if (i != chunk.Length) return null;
        }
        return names == null ? null : found;
    }

    /// <summary>Where the voice file number is in a line's TRDA.</summary>
    public const int VoiceAt = 4;

    /// <summary>Whether a field holds a voice file number. One without a file is 0.</summary>
    public static bool HasVoice(string record, string field, byte[] data) =>
        (record, field) == ("INFO", "TRDA") && data.Length >= VoiceAt + 4 && (LinkPlaces.U32(data, VoiceAt) & 0xFFFFFF) != 0;

    /// <summary>The plugin a voice file number names by its place, or null: FE and FD don't say which plugin, and another number can be past the end
    /// of the masters.</summary>
    public static string? VoiceOf(uint number, IdMap ids) =>
        number >> 24 is var place && place >= 0xFD ? null : place == ids.List(Style.Full).Count ? ids.Self : ids.List(Style.Full).ElementAtOrDefault((int)place);

    /// <summary>A voice file number with the place that a FormID of the same plugin has.</summary>
    /// <param name="formId">any FormID of that plugin</param>
    public static uint Voice(uint number, uint formId) => number & 0xFFFFFF | formId & 0xFF000000;
}
