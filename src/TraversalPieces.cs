// Long traversal fields (XTV2) of cells and placed objects, for LinkPlaces (0.38.1). BuildKit's RecordCopy walks such a field from its front again for
// each of its bytes, so its time grows with the square of the field's length: a cell with 800 KB took 14 seconds, and one with 1.9 MB over a minute.
// So RecordCopy gets a long field as many short ones, each from the start of an entry, and its answers are put together again. It still decides what a
// link is; nothing here does.
//   An entry is 40 bytes, a number of flags, a link (not there when flag 4 is set) and 8 bytes.
//   A number that isn't in a link's place but is the same as one of the record's links is changed too, and it can lie across the border of two
//   entries. So each piece goes on 6 bytes into the next one, and the first 3 bytes of a piece are taken from the piece before: every number that
//   has a part in a byte is then in the piece that byte is taken from.
//   Mutagen keeps only the last field of the name, and RecordCopy asks it for the record's links. So the last piece has an entry for each of them.
namespace SfModCheck;

static class TraversalPieces
{
    const int Long = 4096, Size = 2048;   // bytes: a field longer than the first is cut into pieces of about the second
    const int Into = 6, FromBefore = 3;
    const int FlagsAt = 40, LinkAt = 44, WithLink = 56, WithoutLink = 52;

    static bool IsLong(string record, string sig, byte[] data) => sig == "XTV2" && record is "CELL" or "REFR" && data.Length > Long;

    public static bool HasLong(LinkPlaces.Stored record) => record.Fields.Any(f => IsLong(record.Sig, f.Sig, f.Data));

    static int EntryLength(byte[] data, int at) => (data[at + FlagsAt] & 4) != 0 ? WithoutLink : WithLink;

    /// <summary>The fields with each long one as its pieces.</summary>
    public static List<(string Sig, byte[] Data)> Split(string record, List<(string Sig, byte[] Data)> fields) =>
        fields.SelectMany(f => IsLong(record, f.Sig, f.Data) ? Pieces(f.Data).Select(p => (f.Sig, p.Data)).Append((f.Sig, Links(f.Data))) : [f]).ToList();

    /// <summary>The fields that Split was given, with what RecordCopy wrote for the pieces.</summary>
    /// <param name="fields">the fields before Split</param>
    public static List<(string Sig, byte[] Data)> Join(string record, List<(string Sig, byte[] Data)> fields, List<(string Sig, byte[] Data)> written)
    {
        var (joined, next) = (new List<(string, byte[])>(), 0);
        foreach (var (sig, data) in fields)
        {
            if (!IsLong(record, sig, data))
            {
                joined.Add(written.ElementAtOrDefault(next++));
                continue;
            }
            var whole = new byte[data.Length];
            foreach (var (start, piece) in Pieces(data))
            {
                if (written.ElementAtOrDefault(next).Data?.Length != piece.Length) throw new InvalidOperationException($"a piece of the {sig} field came back with another length");
                int from = start == 0 ? 0 : FromBefore;
                written[next++].Data.AsSpan(from).CopyTo(whole.AsSpan(start + from));   // the next piece writes over the end
            }
            next++;   // the links
            joined.Add((sig, whole));
        }
        if (next != written.Count) throw new InvalidOperationException($"the copy has {written.Count} fields");
        return joined;
    }

    static List<(int Start, byte[] Data)> Pieces(byte[] data)
    {
        var pieces = new List<(int, byte[])>();
        int start = 0;
        for (int at = 0; at + FlagsAt < data.Length; at += EntryLength(data, at))
        {
            if (at - start < Size) continue;
            pieces.Add((start, data[start..Math.Min(data.Length, at + Into)]));
            start = at;
        }
        pieces.Add((start, data[start..]));
        return pieces;
    }

    /// <summary>A field in which Mutagen finds the links it finds in the whole one: an entry for each, and what is left at the end when that is
    /// shorter than an entry. Mutagen reads up to the first entry that starts with 16 zero bytes.</summary>
    static byte[] Links(byte[] data)
    {
        var links = new HashSet<uint>();
        int at = 0;
        for (; at + WithoutLink <= data.Length && at + EntryLength(data, at) <= data.Length && data.AsSpan(at, 16).ContainsAnyExcept((byte)0); at += EntryLength(data, at))
            if (EntryLength(data, at) == WithLink) links.Add(LinkPlaces.U32(data, at + LinkAt));
        var entries = links.SelectMany(link => (byte[])[1, .. new byte[LinkAt - 1], .. BitConverter.GetBytes(link), .. new byte[WithLink - LinkAt - 4]]);
        return [.. entries, .. data.Length - at < WithLink ? data[at..] : []];
    }
}
