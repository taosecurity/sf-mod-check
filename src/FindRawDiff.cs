// sf-mod-check find --raw-diff (0.31.0, next step 10 part 1; design in NOTES.md, 0.31.0 "Plan step 6"): a copy of a
// record against the copy it overrides, compared byte for byte from the plugins' raw data (no Mutagen). It names the
// subrecords that differ (type, offsets, sizes, where the bytes start to differ and how many differ), the ones added and
// removed, and a header that differs (flags other than Compressed, form version). It never prints the bytes themselves.
// The copy compared: the winning copy of a lookup, or the listed plugin's own copy in a --plugin listing. The copy it
// overrides: the latest earlier copy in load order whose plugin is one of this copy's plugin's masters (--versions'
// "built on" rule). Subrecords pair as a text diff pairs lines: identical ones (same type and bytes) are matched in
// order (longest common subsequence), then in each stretch between two matches the n-th subrecord of a type pairs with
// the n-th of the same type ("changed"); the rest are "added" or "removed". So a condition inserted in a list of
// conditions reads as one added CTDA, not as every later CTDA changed.
using System.Globalization;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One subrecord that differs. Kind: changed, added or removed; offsets count from the start of the record's
/// (decompressed) data, sizes are the data sizes. FirstDifference: the first byte that differs (in a changed one);
/// BytesDiffering: how many bytes differ when both sizes are the same, else null.</summary>
public sealed record RawChange(string Kind, string Sig, long? OldOffset, long? NewOffset, long? OldSize, long? NewSize,
                               long? FirstDifference, long? BytesDiffering);

/// <summary>One copy compared with the copy it overrides. Status: identical, differs, adds (the plugin adds the record),
/// no-base (no earlier copy among its masters) or not-compared (a copy couldn't be read: Problem says why).</summary>
public sealed class RawDiff
{
    public required string Plugin;
    public string? Against;
    public string Status = "";
    public int Subrecords, BaseSubrecords;
    public List<(string Field, string Old, string New)> Header = new();
    public List<RawChange> Changes = new();
    /// <summary>Said beside the result: why bytes may differ for a reason other than an edit (master numbering).</summary>
    public string? Note;
    public string? Problem;
}

public static class RawDiffs
{
    /// <summary>The changes the text output prints per record at most; JSON keeps up to MaxJson. --max 0 lifts both (0.37.1).</summary>
    public const int MaxText = 500, MaxJson = 5000;
    /// <summary>Past this many cells (subrecords of one side times the other, after trimming the common start and end)
    /// the pairing skips the common-subsequence pass and pairs by type alone.</summary>
    public const long MaxLcsCells = 4_000_000;

    readonly record struct Sub(string Sig, long Offset, long Size, int Hash);

    /// <summary>The subrecords of a record's data, each with its offset, size and a hash of its bytes; null and a problem
    /// when the data can't be split to the end.</summary>
    static List<Sub>? Split(byte[] body, out string? problem)
    {
        var (fields, _, why) = RecordLayouts.Parse(body, int.MaxValue);
        problem = why;
        if (why != null) return null;
        return fields.Select(f => new Sub(f.Sig, f.Offset, f.Size, Hash(Data(body, f.Offset, f.Size)))).ToList();
    }

    static ReadOnlySpan<byte> Data(byte[] body, long offset, long size) => body.AsSpan((int)offset + 6, (int)size);

    static int Hash(ReadOnlySpan<byte> s)
    {
        var h = new HashCode();
        h.AddBytes(s);
        return h.ToHashCode();
    }

    /// <summary>Compares two record bodies (the overridden copy's, then this copy's) and fills d's counts and changes.
    /// Returns false (with d.Problem set) when either can't be split into subrecords.</summary>
    public static bool Compare(RawDiff d, byte[] oldBody, byte[] newBody)
    {
        var a = Split(oldBody, out var pa);
        var b = Split(newBody, out var pb);
        if (a == null || b == null)
        {
            d.Problem = a == null ? $"{SafeText.OneLine(d.Against ?? "")}'s copy can't be split into subrecords ({pa})"
                                  : $"{SafeText.OneLine(d.Plugin)}'s copy can't be split into subrecords ({pb})";
            return false;
        }
        d.BaseSubrecords = a.Count;
        d.Subrecords = b.Count;
        bool Eq(int i, int j) => a[i].Sig == b[j].Sig && a[i].Hash == b[j].Hash && a[i].Size == b[j].Size
                                 && Data(oldBody, a[i].Offset, a[i].Size).SequenceEqual(Data(newBody, b[j].Offset, b[j].Size));
        // identical pairs (i, j) in order: the common start and end, then a longest common subsequence of the middle
        int pre = 0;
        while (pre < a.Count && pre < b.Count && Eq(pre, pre)) pre++;
        int suf = 0;
        while (suf < a.Count - pre && suf < b.Count - pre && Eq(a.Count - 1 - suf, b.Count - 1 - suf)) suf++;
        var same = new List<(int I, int J)>();
        for (int k = 0; k < pre; k++) same.Add((k, k));
        int n = a.Count - pre - suf, m = b.Count - pre - suf;
        if (n > 0 && m > 0 && (long)n * m <= MaxLcsCells)
        {
            var len = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    len[i, j] = Eq(pre + i, pre + j) ? len[i + 1, j + 1] + 1 : Math.Max(len[i + 1, j], len[i, j + 1]);
            for (int i = 0, j = 0; i < n && j < m;)
            {
                if (Eq(pre + i, pre + j)) { same.Add((pre + i, pre + j)); i++; j++; }
                else if (len[i + 1, j] >= len[i, j + 1]) i++;
                else j++;
            }
        }
        for (int k = suf; k > 0; k--) same.Add((a.Count - k, b.Count - k));
        // each stretch between two identical pairs (and before the first, after the last): pair by type, in order
        int ai = 0, bj = 0;
        foreach (var (si, sj) in same.Append((a.Count, b.Count)))
        {
            Stretch(d, a, b, oldBody, newBody, ai, si, bj, sj);
            ai = si + 1;
            bj = sj + 1;
        }
        return true;
    }

    static void Stretch(RawDiff d, List<Sub> a, List<Sub> b, byte[] oldBody, byte[] newBody, int a0, int a1, int b0, int b1)
    {
        if (a0 >= a1 && b0 >= b1) return;
        var used = new bool[Math.Max(0, a1 - a0)];
        foreach (var j in Enumerable.Range(b0, Math.Max(0, b1 - b0)))
        {
            int pair = -1;
            for (int i = a0; i < a1 && pair < 0; i++)
                if (!used[i - a0] && a[i].Sig == b[j].Sig) pair = i;
            var nw = b[j];
            if (pair < 0) { d.Changes.Add(new("added", nw.Sig, null, nw.Offset, null, nw.Size, null, null)); continue; }
            used[pair - a0] = true;
            var old = a[pair];
            var x = Data(oldBody, old.Offset, old.Size);
            var y = Data(newBody, nw.Offset, nw.Size);
            // past MaxLcsCells the middle pairs by type alone, so a pair can be identical; it is not a change
            // (with the common-subsequence pass a stretch never holds an identical pair: the pass would have taken it)
            if (x.SequenceEqual(y)) continue;
            int common = Math.Min(x.Length, y.Length);
            long first = common;
            for (int k = 0; k < common; k++) if (x[k] != y[k]) { first = k; break; }
            long? differ = null;
            if (x.Length == y.Length)
            {
                long c = 0;
                for (int k = 0; k < common; k++) if (x[k] != y[k]) c++;
                differ = c;
            }
            d.Changes.Add(new("changed", nw.Sig, old.Offset, nw.Offset, old.Size, nw.Size, first, differ));
        }
        for (int i = a0; i < a1; i++)
            if (!used[i - a0]) d.Changes.Add(new("removed", a[i].Sig, a[i].Offset, null, a[i].Size, null, null, null));
    }

    /// <summary>Header differences that matter to the game: flags other than Compressed (a compressed copy is compared
    /// unpacked), and the form version.</summary>
    public static void CompareHeader(RawDiff d, RecordLayout oldL, RecordLayout newL)
    {
        uint fo = oldL.Flags & ~Flags.Compressed, fn = newL.Flags & ~Flags.Compressed;
        if (fo != fn) d.Header.Add(("flags", $"0x{fo:X8}", $"0x{fn:X8}"));
        if (oldL.FormVersion != newL.FormVersion)
            d.Header.Add(("form version", oldL.FormVersion.ToString(CultureInfo.InvariantCulture), newL.FormVersion.ToString(CultureInfo.InvariantCulture)));
        if (oldL.Sig != newL.Sig) d.Header.Add(("type", oldL.Sig, newL.Sig));
    }

    /// <summary>Whether a FormID stored in base means the same record when stored in plugin: base's master list (and base
    /// itself) is, style by style, the start of plugin's master list. Null when it is; otherwise the note to print.</summary>
    public static string? NumberingNote(string baseName, string plugin, IReadOnlyDictionary<string, (ModKey Key, Style Style)> files,
                                        IReadOnlyDictionary<string, List<string>> masterLists)
    {
        List<string> Of(string name, Style s, bool withSelf)
        {
            var l = (masterLists.GetValueOrDefault(name) ?? []).Where(m => (files.TryGetValue(m, out var x) ? x.Style : Style.Full) == s).ToList();
            if (withSelf && files.TryGetValue(name, out var me) && me.Style == s) l.Add(name);
            return l;
        }
        foreach (var s in new[] { Style.Full, Style.Medium, Style.Light })
        {
            var bl = Of(baseName, s, true);
            var pl = Of(plugin, s, false);
            if (bl.Count > pl.Count || bl.Where((x, i) => !x.Equals(pl[i], StringComparison.OrdinalIgnoreCase)).Any())
                return $"{SafeText.OneLine(plugin)} numbers its masters differently from {SafeText.OneLine(baseName)}, so a FormID inside a subrecord can differ " +
                       "in bytes and still name the same record; check a changed subrecord with find --full or --versions";
        }
        return null;
    }

    internal static IEnumerable<string> Lines(RawDiff d, CutShort? cut = null)
    {
        cut ??= new();
        var head = $"  raw diff ({SafeText.OneLine(d.Plugin)}" + (d.Against != null ? $" against {SafeText.OneLine(d.Against)}" : "") + "): ";
        switch (d.Status)
        {
            case "adds":
                yield return head + $"{SafeText.OneLine(d.Plugin)} adds this record; there is no copy it overrides";
                yield break;
            case "no-base":
                yield return head + $"no earlier copy among {SafeText.OneLine(d.Plugin)}'s masters is loaded, so there is nothing to compare with";
                yield break;
            case "not-compared":
                yield return head + $"can't be compared: {d.Problem}";
                yield break;
        }
        if (d.Status == "identical")
            yield return head + $"identical byte for byte ({d.Subrecords:N0} subrecord{(d.Subrecords == 1 ? "" : "s")})";
        else
        {
            // 0.31.1 (next step 9): every tag the text prints goes through SafeText.OneLine. Subrecord tags are already
            // Printable ('?' for odd bytes); the record type on the header line came raw. JSON keeps the tag (its writer escapes it)
            var sigs = d.Changes.Select(c => SafeText.OneLine(c.Sig)).Distinct().ToList();
            yield return head + $"{d.Changes.Count:N0} subrecord change{(d.Changes.Count == 1 ? "" : "s")}" +
                         (d.Header.Count > 0 ? $" and {d.Header.Count} header change{(d.Header.Count == 1 ? "" : "s")}" : "") +
                         $" ({d.BaseSubrecords:N0} subrecord{(d.BaseSubrecords == 1 ? "" : "s")} -> {d.Subrecords:N0})" +
                         (sigs.Count > 0 ? $": {string.Join(", ", cut.All ? sigs : sigs.Take(12))}{(!cut.All && sigs.Count > 12 ? $" and {sigs.Count - 12} more types ({cut.Shows} them all)" : "")}" : "");
        }
        foreach (var (f, o, n) in d.Header) yield return $"    header   {f} {SafeText.OneLine(o)} -> {SafeText.OneLine(n)}";
        foreach (var c in cut.All ? d.Changes : d.Changes.Take(MaxText)) yield return "    " + ChangeText(c);
        if (!cut.All && d.Changes.Count > MaxText) yield return $"    ... and {d.Changes.Count - MaxText:N0} more changes ({cut.Shows} them all)";
        if (d.Note != null) yield return $"    note: {d.Note}";
    }

    static string ChangeText(RawChange c) => c.Kind switch
    {
        "added" => $"added    {SafeText.OneLine(c.Sig)}  at {c.NewOffset}, {c.NewSize:N0} bytes",
        "removed" => $"removed  {SafeText.OneLine(c.Sig)}  at {c.OldOffset}, {c.OldSize:N0} bytes",
        _ => $"changed  {SafeText.OneLine(c.Sig)}  at {c.OldOffset} -> {c.NewOffset}, " +
             (c.OldSize == c.NewSize ? $"{c.NewSize:N0} bytes, {c.BytesDiffering:N0} differ from byte {c.FirstDifference}"
                                     : $"{c.OldSize:N0} -> {c.NewSize:N0} bytes, differ from byte {c.FirstDifference}"),
    };

    internal static JsonObject Json(RawDiff d, CutShort? cut = null)
    {
        int max = cut?.All == true ? int.MaxValue : MaxJson;
        var o = new JsonObject { ["plugin"] = d.Plugin, ["against"] = d.Against, ["status"] = d.Status };
        if (d.Status is "identical" or "differs")
        {
            o["subrecords"] = d.Subrecords;
            o["baseSubrecords"] = d.BaseSubrecords;
            o["header"] = new JsonArray(d.Header.Select(h => (JsonNode)new JsonObject { ["field"] = h.Field, ["old"] = h.Old, ["new"] = h.New }).ToArray());
            o["changes"] = new JsonArray(d.Changes.Take(max).Select(c => (JsonNode)new JsonObject
            {
                ["kind"] = c.Kind, ["signature"] = c.Sig, ["oldOffset"] = c.OldOffset, ["newOffset"] = c.NewOffset,
                ["oldSize"] = c.OldSize, ["newSize"] = c.NewSize, ["firstDifference"] = c.FirstDifference, ["bytesDiffering"] = c.BytesDiffering,
            }).ToArray());
            if (d.Changes.Count > max) o["notShown"] = d.Changes.Count - max;
        }
        if (d.Note != null) o["note"] = d.Note;
        if (d.Problem != null) o["problem"] = d.Problem;
        return o;
    }

    /// <summary>The counts a --plugin listing prints once at the end (the "do these overrides change only what was
    /// planned" view): overrides compared, identical, differing, by subrecord type, and the rest.</summary>
    public sealed record Summary(int Compared, int Identical, int Differ, int Adds, int NoBase, int NotCompared, List<(string Sig, int Records)> BySig);

    public static Summary Summarize(IEnumerable<RawDiff> diffs)
    {
        var l = diffs.ToList();
        var differ = l.Where(d => d.Status == "differs").ToList();
        var bySig = differ.SelectMany(d => d.Changes.Select(c => c.Sig).Concat(d.Header.Count > 0 ? ["(header)"] : []).Distinct())
            .GroupBy(s => s).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, g.Count())).ToList();
        return new(l.Count(d => d.Status is "identical" or "differs"), l.Count(d => d.Status == "identical"), differ.Count,
                   l.Count(d => d.Status == "adds"), l.Count(d => d.Status == "no-base"), l.Count(d => d.Status == "not-compared"), bySig);
    }

    public static string SummaryLine(Summary s) =>
        $"raw diff: {s.Compared:N0} override{(s.Compared == 1 ? "" : "s")} compared, {s.Identical:N0} identical, {s.Differ:N0} differ" +
        (s.BySig.Count > 0 ? $" (records per subrecord type: {string.Join(", ", s.BySig.Select(x => $"{SafeText.OneLine(x.Sig)} {x.Records}"))})" : "") +
        (s.Adds > 0 ? $"; {s.Adds:N0} new record{(s.Adds == 1 ? "" : "s")}" : "") +
        (s.NoBase > 0 ? $"; {s.NoBase:N0} with no earlier copy loaded" : "") +
        (s.NotCompared > 0 ? $"; {s.NotCompared:N0} couldn't be compared" : "");

    public static JsonObject SummaryJson(Summary s)
    {
        var by = new JsonObject();
        foreach (var (sig, n) in s.BySig) by[sig] = n;
        return new JsonObject
        {
            ["compared"] = s.Compared, ["identical"] = s.Identical, ["differ"] = s.Differ, ["bySignature"] = by,
            ["adds"] = s.Adds, ["noBase"] = s.NoBase, ["notCompared"] = s.NotCompared,
        };
    }
}
