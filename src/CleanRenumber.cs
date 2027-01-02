// `clean` fix 2's renumbering (0.35.0, next step 25): a master whose FormIDs the plugin writes another way (a light or
// medium master's own records, which it writes with a full index in its own file; a master whose master list doesn't
// start the plugin's) gives a body whose FormIDs must be re-encoded for the plugin's master list before it is copied.
// Fix 2 renumbers only the values Mutagen reads as links of that record; the raw proof accepts only those changes.
using System.Buffers.Binary;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

/// <summary>Re-encodes FormIDs stored in one file (a master) for another file's master list (the plugin).</summary>
/// <param name="newKeys">the new keys of records of the file, which can be in another file's range (edit --compact, --renumber and --change-id)</param>
/// <param name="ownForm">the form of a record that comes from another file's range to the plugin's own</param>
/// <param name="copies">copy --as-new: the new number of each record (its file in lower case, its local ID) whose copy a link must name</param>
internal sealed class IdRecode(IdMap from, IdMap to, Func<string, Style> fileStyle, IReadOnlyDictionary<(string File, uint Local), uint>? copies = null,
    IReadOnlyDictionary<FormKey, FormKey>? newKeys = null, Style ownForm = Style.Full)
{
    readonly HashSet<uint>? newIds = newKeys?.Select(k => k.Key.ID).ToHashSet();   // most numbers can be passed over by their ID alone

    /// <summary>The plugin's style list a file is in (null when the plugin doesn't list it). A file in more than one, which only the plugin itself
    /// can be (CopyProof.Renumbered), keeps the form its number is written in.</summary>
    Style? ListOf(string file, Style written)
    {
        foreach (var s in new[] { written, Style.Full, Style.Medium, Style.Light })
            if (to.List(s).Any(m => m.Equals(file, StringComparison.OrdinalIgnoreCase))) return s;
        return null;
    }

    /// <summary>The file and local ID a value names in the master, or null when its local ID doesn't fit the file's
    /// style (a light file's IDs have 12 bits, a medium file's 16), so it can't be one of that file's FormIDs. An index
    /// past the end of the master's list names the master itself, as Mutagen reads it (IdMap.DecodeAsRead;
    /// code review round 1 of 0.35.0: fix 12's real plugin writes its own records that way).</summary>
    public (string File, uint Local)? Names(uint v)
    {
        var d = from.DecodeAsRead(v);
        var style = d.File.Equals(from.Self, StringComparison.OrdinalIgnoreCase) ? from.SelfStyle : fileStyle(d.File);
        return IdMap.Mask(d.Local, style) == d.Local ? (d.File, d.Local) : null;
    }

    /// <summary>The value as the plugin stores the same FormID: the same number when the plugin writes it the same way;
    /// null when the plugin can't write it (the file isn't one of its masters, or the local ID doesn't fit the file's
    /// style).</summary>
    public uint? Recode(uint v)
    {
        if (Names(v) is not var (file, local)) return null;
        if (copies != null && copies.TryGetValue((file.ToLowerInvariant(), local), out var copy)) return copy;
        var form = from.Decode(v).Written;
        if (newIds?.Contains(local) == true && new FormKey(ModKey.FromFileName(file), local) is var old && newKeys!.TryGetValue(old, out var key))
        {
            if (key.ModKey != old.ModKey && key.ModKey == ModKey.FromFileName(from.Self)) form = ownForm;   // from a master's range to the plugin's own
            (file, local) = (key.ModKey.FileName, key.ID);
        }
        if (ListOf(file, form) is not { } written) return null;
        var list = to.List(written);
        int idx = -1;
        for (int i = 0; i < list.Count; i++)
            if (list[i].Equals(file, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
        return written switch
        {
            Style.Light => 0xFE000000u | ((uint)idx << 12) | local,
            Style.Medium => 0xFD000000u | ((uint)idx << 16) | local,
            _ => ((uint)idx << 24) | local,
        };
    }

    /// <summary>Whether a value's index is past the end of the master's list (a HITME, read as the master itself).</summary>
    public bool PastEnd(uint v) => from.Decode(v).File == null;

    /// <summary>Whether a value changes when the plugin writes it (or can't be written by the plugin at all).</summary>
    public bool Moves(uint v) => Recode(v) is not { } n || n != v;
}

internal static class CleanRenumber
{
    /// <summary>XESP and XTEL: fix 2 sets the first to the player and removes the second, so neither is renumbered.</summary>
    public static readonly HashSet<string> Rewritten = new(StringComparer.Ordinal) { "XESP", "XTEL" };

    /// <summary>Whether a master body holds a value that moves for the plugin and names a FormID of the master's files
    /// (outside skip): only such a body needs the renumbering and its Mutagen read; any other is copied as it is. A
    /// value past the end of the master's list counts only when it names a real record of the master (namesRecord), so
    /// numbers such as the float 2.0 (40000000), which name the master's local ID 0 that way, don't ask for the read.</summary>
    public static bool Needed(List<(string Type, byte[] Data)> fields, IdRecode recode, Func<string, uint, bool> namesRecord, IReadOnlySet<string> skip)
    {
        foreach (var (type, d) in fields)
        {
            if (skip.Contains(type)) continue;
            for (int j = 0; j + 4 <= d.Length; j++)
            {
                var v = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(j));
                if (recode.Moves(v) && recode.Names(v) is { } n && (!recode.PastEnd(v) || namesRecord(n.File, n.Local))) return true;
            }
        }
        return false;
    }

    /// <summary>A master version's fields renumbered for the plugin (fix 2, 0.35.0). links are the (file, local) keys
    /// Mutagen reads as this record's links, files in lower case; namesRecord says whether a (file, local) is a real
    /// record of that file. Each 4-byte window, at every byte, whose value moves is looked at: a link value is
    /// renumbered; one the plugin can't write, or two overlapping link windows where one moves, is a refusal; a value
    /// that isn't a link but names a real record is a refusal (it can't be told whether it is a FormID), unless it
    /// overlaps a link window or its index is past the end of the master's list (Mutagen reads a real such FormID as a
    /// link, so it is a number); any other value is a number that only looks like a FormID and stays. Fields in skip
    /// (XESP and XTEL: fix 2 rewrites or removes them) aren't looked at. Returns the fields (the same list when nothing
    /// moved) and the number of values renumbered, or null with why. record: the record's type.</summary>
    public static List<(string Type, byte[] Data)>? Fields(string record, List<(string Type, byte[] Data)> fields, IdRecode recode, IReadOnlySet<(string, uint)> links,
        Func<string, uint, bool> namesRecord, IReadOnlySet<string> skip, out int renumbered, out string? why)
    {
        renumbered = 0;
        why = null;
        var result = fields;
        for (int f = 0; f < fields.Count; f++)
        {
            if (skip.Contains(fields[f].Type)) continue;
            var d = fields[f].Data;
            if (d.Length < 4) continue;
            // of snap links, a spline's references, a water count and an actor's pack-in, the links are known, whatever Mutagen says
            var only = HiddenNumbers.InPlaced(record, fields[f].Type, d);
            bool IsLink(int j) => recode.Names(BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(j))) is { } n
                && (only != null ? only.Contains(j) && n.Local != 0 : links.Contains((n.File.ToLowerInvariant(), n.Local)));
            var isLink = new bool[d.Length - 3];
            for (int j = 0; j < isLink.Length; j++) isLink[j] = IsLink(j);
            bool OverlapsLink(int j)
            {
                for (int k = Math.Max(0, j - 3); k <= Math.Min(isLink.Length - 1, j + 3); k++)
                    if (k != j && isLink[k]) return true;
                return false;
            }
            byte[]? copy = null;
            int lastEnd = -1;
            bool lastMoves = false;
            for (int j = 0; j < isLink.Length; j++)
            {
                var v = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(j));
                if (!recode.Moves(v) && !isLink[j] || only?.Contains(j) == false) continue;
                if (!isLink[j])
                {
                    // a value past the end of the master's list that isn't a link is a number (code review round 2):
                    // Mutagen reads a real one as the master itself, so it would be among the links
                    if (!OverlapsLink(j) && !recode.PastEnd(v) && recode.Names(v) is { } u && namesRecord(u.File, u.Local))
                    {
                        why = $"its {fields[f].Type} field holds {v:X8} at byte {j}, which names a record of {u.File} ({u.Local:X6}) that would need renumbering, but Mutagen doesn't read it as a link";
                        return null;
                    }
                    continue;
                }
                bool moves = recode.Moves(v);
                if (j < lastEnd && (moves || lastMoves))
                {
                    why = $"its {fields[f].Type} field holds two overlapping values that both look like FormIDs (at byte {j}), so it can't be told which one to renumber";
                    return null;
                }
                lastEnd = j + 4;
                lastMoves = moves;
                if (!moves) continue;
                if (recode.Recode(v) is not { } n)
                {
                    var u = recode.Names(v)!.Value;
                    why = $"its {fields[f].Type} field links to {u.Local:X6}:{u.File}, which the plugin can't name (that file isn't one of its masters)";
                    return null;
                }
                copy ??= (byte[])d.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(j), n);
                renumbered++;
            }
            if (copy != null)
            {
                if (ReferenceEquals(result, fields)) result = [.. fields];
                result[f] = (fields[f].Type, copy);
            }
        }
        return result;
    }

    /// <summary>The raw proof's rule for one field (0.35.0): the new bytes are the master's, apart from 4-byte windows
    /// that hold the master's value re-encoded for the plugin (a value that moves). Recode is the proof's own, built
    /// from the two files' headers.</summary>
    public static bool OnlyRenumbered(byte[] master, byte[] now, IdRecode? recode)
    {
        if (master.Length != now.Length) return false;
        if (master.AsSpan().SequenceEqual(now)) return true;
        if (recode == null) return false;
        // from the end: whether what follows byte i can be explained. Two windows can explain one byte, and only one of them the next.
        var fine = new bool[master.Length + 1];
        fine[master.Length] = true;
        for (int i = master.Length - 1; i >= 0; i--)
        {
            fine[i] = master[i] == now[i] && fine[i + 1];
            if (fine[i] || i + 4 > master.Length || !fine[i + 4]) continue;
            var (v, n) = (BinaryPrimitives.ReadUInt32LittleEndian(master.AsSpan(i)), BinaryPrimitives.ReadUInt32LittleEndian(now.AsSpan(i)));
            fine[i] = v != n && recode.Recode(v) == n;
        }
        return fine[0];
    }
}
