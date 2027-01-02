// The fields whose numbers neither Mutagen nor BuildKit's RecordCopy reads rightly (0.37.0). LinkPlaces, the proofs, `clean` and `edit
// --drop-master` ask here, so each layout is in one place:
//   REFR XNSE - a navmesh spline's references: FormIDs in reflection data, each after the name of its side. Both readers miss them.
//   REFR XSL1 - snap links: a count, then for each the linked object, a count of node pairs and the pairs. Mutagen takes the count, and some
//               node numbers, for links into the first master.
//   REFR XWCN - a count of water rows, which Mutagen takes for a link.
//   ACHR GNAM, HNAM and JNAM - between two XWPK marks: the pack-in an actor belongs to (GNAM, JNAM) and a placed object of it (HNAM). Mutagen has
//               members for them on a REFR only (0.44.0). The LNAM beside them is 0 in every plugin counted.
//   LGDI CNAM, DNAM, FNAM, KNAM and JNAM - a legendary item's keywords and costs: 12 bytes an entry, the link last. In the first two Mutagen takes the
//               number before it, an index, for a link; the other three it keeps as bytes.
//   SFBK DAT2 - the block editor's list: three texts, a count, then a FormID and a byte for each. Both readers miss them.
//   AVMD GNAM - the body part data of one record in the game. No public definition says that it is a link, so nobody places it (Misfit).
//   INFO TRDA - bytes 4 to 7 are the line's voice file number. Its low 24 bits name the file. The top byte is the place of the plugin the
//               file belongs to among the full masters (after the last: the plugin itself), or FE or FD for a light or medium one, which
//               doesn't say which. The official light and medium plugins have FE or FD in all their own lines; other mods also use the place.
//   CTDA      - a condition's parameters that are links in every plugin (0.38.1): the first of functions 479, 961 and 967, which Mutagen gives as
//               a number, and the third, a keyword, when the condition runs on a linked reference. RecordCopy leaves a number below 000800
//               there as it is.
// HiddenMembers says the same for a record that Mutagen has read.
// Design: NOTES.md, "0.37.0", "Step 16, first part".
using System.Buffers.Binary;
using System.Text;

namespace SfModCheck;

static class HiddenNumbers
{
    /// <summary>The fields of an actor that link it to its pack-in.</summary>
    public static readonly string[] PackIn = ["GNAM", "HNAM", "JNAM"];

    /// <summary>Where a field holds links, when it is one of the fields above: the only places in it that do. Null for any other
    /// field, and for one that isn't laid out as expected (Misfit).</summary>
    public static List<int>? Links(string record, string field, byte[] data) => (record, field) switch
    {
        ("REFR", "XNSE") => Spline(data),
        ("REFR", "XSL1") => Snaps(data),
        ("REFR", "XWCN") => [],
        ("ACHR", _) when PackIn.Contains(field) => data.Length != 4 ? null : LinkPlaces.U32(data, 0) is 0 or uint.MaxValue ? [] : [0],
        ("LGDI", "CNAM" or "DNAM" or "FNAM" or "KNAM" or "JNAM") => data.Length % 12 == 0 ? Enumerable.Range(0, data.Length / 12).Select(i => i * 12 + 8).ToList() : null,
        ("SFBK", "DAT2") => EditorBlocks(data),
        _ => null,
    };

    /// <summary>Links, for a placed record of any type: a field that only a placed object has is read as that one's.</summary>
    public static List<int>? InPlaced(string record, string field, byte[] data) => Links(record, field, data) ?? Links("REFR", field, data);

    /// <summary>The numbers in a record's fields that Mutagen can take for links into the first full master, and that are none.</summary>
    public static HashSet<uint> Counts(string record, IEnumerable<(string Type, byte[] Data)> fields) =>
        fields.SelectMany(f => Links(record, f.Type, f.Data) is { } links ? Enumerable.Range(0, f.Data.Length / 4).Select(i => i * 4).Except(links).Select(at => LinkPlaces.U32(f.Data, at)) : [])
            .Where(n => n is > 0 and < LinkPlaces.FirstModId).ToHashSet();

    /// <summary>Whether nobody knows where a field's links are: a spline or a block editor's list that can't be read, and the body part data of an AVMD.
    /// (RecordCopy still knows snap links.)</summary>
    public static bool Misfit(string record, string field, byte[] data) =>
        (record, field) == ("AVMD", "GNAM") || (record, field) is ("REFR", "XNSE") or ("SFBK", "DAT2") && Links(record, field, data) == null;

    /// <summary>Whether Mutagen lists every link of a record type, so that LinkPlaces has nothing to add: a navmesh, whose geometry is full of numbers
    /// that are some record's by chance.</summary>
    public static bool ReadWhole(string record) => record == "NAVM";

    /// <summary>Whether LinkPlaces finds every link in a field that Mutagen keeps as bytes, so that any other number in it is none: the navmesh map's entries
    /// (it reads them itself, or is unsure about each number), traversals and reflection data (BuildKit knows their layouts). And a navmesh's geometry (NVNM),
    /// which a building's or a static's record can have too: there is one layout for all, and Mutagen reads its links.</summary>
    public static bool LinksKnown(string record, string field, byte[] data) =>
        (record, field) is ("NAVI", "NVMI") or ("CELL" or "REFR", "XTV2") || field == "NVNM" || data.AsSpan().StartsWith("BETH"u8);

    /// <summary>Whether a condition function's first parameter is a record that Mutagen gives as a number: the equip type of GetIsUsedItemEquipType, the
    /// gameplay option of GetGamePlayOptionCurrentValue and of IsLevelGreaterThanGameplayOption.</summary>
    public static bool FirstIsLink(int function) => function is 479 or 961 or 967;

    /// <summary>Whether a condition's third parameter is a record, a keyword: when it runs on a linked reference.</summary>
    public static bool ThirdIsLink(uint runOn) => runOn == 4;

    /// <summary>Where a condition holds a link that Mutagen doesn't list, whatever its number (a parameter that is a record only sometimes is left to
    /// RecordCopy). Empty for every other field.</summary>
    public static List<int> InCondition(string field, byte[] data)
    {
        if (field != "CTDA" || data.Length < 32) return [];
        var found = new List<int>();
        if (FirstIsLink(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8))) && LinkPlaces.U32(data, 12) is > 0 and < 0xFF000000) found.Add(12);
        if (ThirdIsLink(LinkPlaces.U32(data, 20)) && LinkPlaces.U32(data, 28) is > 0 and < 0xFF000000) found.Add(28);
        return found;
    }

    static List<int>? Snaps(byte[] d)
    {
        var found = new List<int>();
        long at = 4;
        for (; at + 8 <= d.Length; at += 8 + 8L * LinkPlaces.U32(d, (int)at + 4)) found.Add((int)at);
        return at == d.Length && d.Length >= 4 && LinkPlaces.U32(d, 0) == found.Count ? found : null;
    }

    /// <summary>The layout: a text, a byte, two texts, a count, the entries, and 32 bytes (24 in old records). All 730 of Starfield.esm and the
    /// mods read so. Of their 683 numbers 661 name a record, 535 of them a block; they are said to be unused by the game.</summary>
    static List<int>? EditorBlocks(byte[] d)
    {
        long at = 0;
        bool Text() => at + 4 <= d.Length && (at += 4 + LinkPlaces.U32(d, (int)at)) <= d.Length;
        if (!Text() || ++at > d.Length || !Text() || !Text() || at + 4 > d.Length) return null;
        long count = LinkPlaces.U32(d, (int)at), first = at + 4;
        return d.Length - first - 5 * count is 24 or 32 ? Enumerable.Range(0, (int)count).Select(i => (int)first + 5 * i).ToList() : null;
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

/// <summary>A line's voice file, to compare those of two plugins: its number, and the plugins that the stored number can mean. FE and FD say only that
/// it is a light or a medium one, so with more than one in the master list nobody can tell which.</summary>
sealed class VoiceFile(uint file, IReadOnlyList<string> plugins) : IEquatable<VoiceFile>
{
    public uint File => file;
    public IReadOnlyList<string> Plugins => plugins;

    /// <summary>The file of a voice file number; null when there is none, or when the number names no plugin (past the end of the masters).</summary>
    public static VoiceFile? Of(uint number, IdMap ids)
    {
        Style? form = (number >> 24) switch { 0xFE => Style.Light, 0xFD => Style.Medium, _ => null };
        IReadOnlyList<string> named = form is { } style ? ids.SelfStyle == style ? [.. ids.List(style), ids.Self] : ids.List(style)
            : HiddenNumbers.VoiceOf(number, ids) is { } plugin ? [plugin] : [];
        return (number & 0xFFFFFF) == 0 || named.Count == 0 ? null : new(number & 0xFFFFFF, named);
    }

    public VoiceFile Renamed(Func<string, string> fileOf) => new(file, [.. plugins.Select(fileOf)]);

    /// <summary>The same number, and a plugin that both can mean. So A = B and B = C doesn't say A = C.</summary>
    public bool Equals(VoiceFile? o) => o != null && file == o.File && plugins.Any(p => o.Plugins.Contains(p, StringComparer.OrdinalIgnoreCase));
    public override bool Equals(object? o) => Equals(o as VoiceFile);
    public override int GetHashCode() => (int)file;
    public override string ToString() => $"{file:X6}:{string.Join(" or ", plugins)}";
}
