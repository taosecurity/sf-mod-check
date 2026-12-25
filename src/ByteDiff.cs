// The byte compare: two builds of one plugin, or records copied under new FormIDs against their originals, compared
// subrecord by subrecord from the raw bytes. A typed link (ByteDiffLinks finds them) is compared by the record it names,
// through each plugin's own master list, and an original's link to a copied record is expected to name the copy, so a
// renumbered link isn't a difference. What isn't content is reported apart: compression, group and record order, form
// versions and version control bytes. RawDiffs does the subrecord compare, on data whose links are replaced by one number
// per record named. No value of a field is ever printed, only FormIDs, sizes and offsets.
using System.Text;
using System.Text.Json.Nodes;

namespace SfModCheck;

/// <summary>What to compare. MasterHeader finds a master's header by file name (null = not found), for both plugins unless
/// OldMasterHeader is given: a master can have another type beside each of them.
/// Copies false: Old and New are two builds; records pair by FormID, then by type and EditorID as `diff` pairs them.
/// Copies true: New's own records are paired with the records of Old they were copied from: Pairs first (EditorID or
/// FormKey on each side), then the same type and an EditorID that is Prefix plus the original's.</summary>
public sealed record ByteDiffSettings(string Old, string New, Func<string, RawHeader?> MasterHeader)
{
    public Func<string, RawHeader?>? OldMasterHeader { get; init; }
    public bool Copies { get; init; }
    public string Prefix { get; init; } = "";
    public IReadOnlyList<(string Old, string New)> Pairs { get; init; } = [];
    /// <summary>Compare only Pairs; the prefix rule still says which links are renumbered.</summary>
    public bool OnlyPairs { get; init; }
    /// <summary>Compare only this record type, or null for all.</summary>
    public string? Type { get; init; }
}

/// <summary>A link that names another record. Expected: the copy of (or the new FormID of) Old, when it has one.</summary>
public sealed record ByteLink(long Offset, string Old, string? Expected, string New);

/// <summary>One subrecord that differs. Raw.Kind is changed, added, removed or moved (the same data at another place in
/// the record). OtherBytes: the bytes that differ outside links (same size only). LookAlikes: numbers there that would be
/// a renumbered FormID but aren't in a link field Mutagen knows. NotMapped: why its links weren't mapped, or null.</summary>
public sealed record ByteChange(RawChange Raw, List<ByteLink> Links, long? OtherBytes, int LookAlikes, string? NotMapped);

/// <summary>A record compared, kept when it differs or when some of it was compared without mapping.</summary>
public sealed class ByteRecord
{
    public required string Sig, Old, New;
    public string? OldEditorId, NewEditorId;
    public List<(string Field, string Old, string New)> Header = [];
    public List<ByteChange> Changes = [];
    public List<(string Sig, long Offset, string Why)> NotMapped = [];
    public bool Differs => Header.Count > 0 || Changes.Count > 0;
}

public sealed class ByteDiffResult
{
    public required string Old, New;
    public bool Copies;
    /// <summary>Why nothing was compared, or null.</summary>
    public string? Error;
    public bool FilesIdentical;
    /// <summary>Builds: the masters with another type beside each file, so the same number can name another record.</summary>
    public List<(string Name, Style Old, Style New)> MasterTypes = [];
    /// <summary>Two builds with the same bytes and the same master types: nothing can differ.</summary>
    public bool Same => FilesIdentical && !Copies && MasterTypes.Count == 0;
    /// <summary>The plugin header (builds only): its changes in words, and its subrecords that differ.</summary>
    public List<HeaderChange> Header = [];
    public List<RawChange> HeaderBytes = [];
    public int Compared, Differ;
    public List<ByteRecord> Records = [];
    /// <summary>Builds: records only in the new and only in the old build. Copies: New's own records with no original
    /// found, and Old's own records with no copy found.</summary>
    public List<(string Sig, string Key, string? EditorId)> OnlyNew = [], OnlyOld = [];
    public List<(string Sig, string Old, string New, string? EditorId)> Renumbered = [];
    /// <summary>Links stored as different numbers that name the same record (or the original's copy).</summary>
    public int MappedLinks;
    public SortedDictionary<string, int> FormVersions = new(StringComparer.Ordinal);
    public int VersionControl, OnlyOldCompressed, OnlyNewCompressed, PackedDifferently, OtherSizeField, StoredIdDiffers;
    /// <summary>Builds: the top-level groups in each build when their order differs, else null.</summary>
    public (string Old, string New)? TopGroups;
    public int OutOfOrder, OtherBlock, GroupsOnlyOld, GroupsOnlyNew, GroupStamps;
    public bool HeaderStamp;
    /// <summary>What wasn't compared, and why. Complete is false when there is any.</summary>
    public List<string> Problems = [];

    /// <summary>How a line names each side: its file name, or old and new when both files have the same name.</summary>
    public string OldSide => Old.Equals(New, StringComparison.OrdinalIgnoreCase) ? "the old file" : Old;
    public string NewSide => Old.Equals(New, StringComparison.OrdinalIgnoreCase) ? "the new file" : New;

    public bool Complete => Error == null && Problems.Count == 0;
    public int NotMapped => Records.Sum(r => r.NotMapped.Count);
    /// <summary>Whether content differs: a record, the records there are, or the plugin header (not its counts).</summary>
    public bool ContentDiffers => Differ > 0 || !Copies && (OnlyNew.Count > 0 || OnlyOld.Count > 0 || Renumbered.Count > 0 || Header.Any(h => h.Real)
        || HeaderBytes.Any(c => c.Sig is not ("HEDR" or "MAST")));
    public bool LayoutDiffers => TopGroups != null || OutOfOrder + OtherBlock + GroupsOnlyOld + GroupsOnlyNew > 0;
}

public static class ByteDiff
{
    const int Batch = 2000;

    public static ByteDiffResult Run(ByteDiffSettings s)
    {
        var r = new ByteDiffResult { Old = Path.GetFileName(s.Old), New = Path.GetFileName(s.New), Copies = s.Copies };
        using var a = ByteFile.Open(s.Old, s.OldMasterHeader ?? s.MasterHeader, out var error);
        if (a == null) { r.Error = error; return r; }
        using var b = ByteFile.Open(s.New, s.MasterHeader, out error);
        if (b == null) { r.Error = error; return r; }
        new Work(s, r, a, b).Run();
        return r;
    }

    sealed class Work(ByteDiffSettings s, ByteDiffResult r, ByteFile a, ByteFile b)
    {
        readonly Dictionary<RecKey, RecKey> renumbered = [];
        readonly Dictionary<RecKey, uint> tokens = [];
        List<(RecInfo Old, RecInfo New, RecKey OldKey, RecKey NewKey)> pairs = [];
        /// <summary>Whether the same stored FormID can name different records in the two plugins.</summary>
        bool mapping;

        public void Run()
        {
            r.FilesIdentical = SameBytes();
            if (!s.Copies)
                foreach (var (m, old) in a.Index.MasterStyles)
                    if (b.Index.MasterStyles.TryGetValue(m, out var now) && now != old) r.MasterTypes.Add((m, old, now));
            foreach (var f in new[] { a, b }.DistinctBy(f => f.Index.Path))
                if (!r.Same && f.Index.Duplicates > 0) r.Problems.Add($"{Side(f)} stores {f.Index.Duplicates:N0} record(s) more than once; only the first copy of each was compared");
            if (s.Copies) PairCopies(); else PairBuilds();
            if (s.Type != null) pairs = pairs.Where(p => p.Old.Sig == s.Type).ToList();
            r.Compared = pairs.Count;
            if (r.Same) return;

            mapping = renumbered.Count > 0 || s.Copies || a.Index.Header.Style != b.Index.Header.Style
                      || !a.Index.Header.Masters.SequenceEqual(b.Index.Header.Masters, StringComparer.OrdinalIgnoreCase)
                      || r.MasterTypes.Count > 0;   // a master of another type now moves the numbers of the others
            if (mapping)
                foreach (var f in new[] { a, b }.DistinctBy(f => f.Index.Path))
                    foreach (var m in f.Index.UnknownMasters)
                        r.Problems.Add($"{Side(f)}'s master {m} wasn't found, so it was taken as a full master; links to it may be mapped wrongly");
            var todo = new List<(RecInfo Old, RecInfo New, RecKey OldKey, RecKey NewKey)>();
            foreach (var p in pairs)
            {
                Apart(a.ByOffset[p.Old.Offset], b.ByOffset[p.New.Offset]);
                if (mapping || !Unchanged(p.Old, p.New)) todo.Add(p);
            }
            foreach (var part in todo.Chunk(Batch))
            {
                var la = ByteDiffLinks.Find(a, part.Select(p => a.ByOffset[p.Old.Offset]).Distinct());
                var lb = ByteDiffLinks.Find(b, part.Select(p => b.ByOffset[p.New.Offset]));
                foreach (var p in part) Record(p.Old, p.New, p.OldKey, p.NewKey, la[p.Old.Offset], lb[p.New.Offset]);
            }
            if (s.Copies) return;
            if (s.Type == null) Header();
            Layout();
            if (s.Type == null && !Named()) r.Problems.Add("the files differ in bytes this compare can't name");
        }

        string Side(ByteFile f) => f == a ? r.OldSide : r.NewSide;

        bool Named() => r.ContentDiffers || r.LayoutDiffers || r.Header.Count + r.HeaderBytes.Count + r.FormVersions.Count + r.MappedLinks + r.VersionControl
            + r.OnlyOldCompressed + r.OnlyNewCompressed + r.PackedDifferently + r.OtherSizeField + r.StoredIdDiffers + r.GroupStamps + r.MasterTypes.Count + r.Problems.Count > 0 || r.HeaderStamp;

        bool SameBytes()
        {
            if (a.Raw.Length != b.Raw.Length) return false;
            const int Step = 1 << 24;
            for (long i = 0; i < a.Raw.Length; i += Step)
            {
                var n = (int)Math.Min(Step, a.Raw.Length - i);
                if (!a.Raw.Span(i, n).SequenceEqual(b.Raw.Span(i, n))) return false;
            }
            return true;
        }

        // ---- which records are compared ----

        void PairBuilds()
        {
            var d = PluginDiff.Compare(a.Index, b.Index);
            if (s.Type == null) r.Header = d.Header;
            foreach (var x in d.Renumbered)
            {
                renumbered[x.OldKey] = x.NewKey;
                pairs.Add((x.Old, x.New, x.OldKey, x.NewKey));
                if (Wanted(x.Old)) r.Renumbered.Add((x.Old.Sig, x.OldKey.Show(a.Name), x.NewKey.Show(b.Name), x.New.EditorId));
            }
            foreach (var (k, o) in a.Index.Records)
                if (b.Index.Records.TryGetValue(k, out var n) && n.Sig == o.Sig) pairs.Add((o, n, k, k));
            r.OnlyNew.AddRange(d.Added.Where(x => Wanted(x.Rec)).Select(x => (x.Rec.Sig, x.Key.Show(b.Name), x.Rec.EditorId)));
            r.OnlyOld.AddRange(d.Removed.Where(x => Wanted(x.Rec)).Select(x => (x.Rec.Sig, x.Key.Show(a.Name), x.Rec.EditorId)));
            pairs.Sort((x, y) => x.Old.Offset.CompareTo(y.Old.Offset));
        }

        bool Wanted(RecInfo i) => s.Type == null || i.Sig == s.Type;

        void PairCopies()
        {
            var taken = new HashSet<RecKey>();
            foreach (var (o, n) in s.Pairs)
            {
                if (Resolve(a, o) is not { } ok || Resolve(b, n) is not { } nk) continue;
                var (oi, ni) = (a.Index.Records[ok], b.Index.Records[nk]);
                if (oi.Sig != ni.Sig) { r.Problems.Add($"{o} is a {oi.Sig} and {n} is a {ni.Sig}, so they weren't compared"); continue; }
                if (!taken.Add(nk)) { r.Problems.Add($"{n} is given as the copy of more than one record; only the first pair was compared"); continue; }
                pairs.Add((oi, ni, ok, nk));
                if (!renumbered.TryAdd(ok, nk)) r.Problems.Add($"{o} is given with more than one copy; its links are expected to name the first one");
            }
            var given = pairs.Count;
            var byName = a.Index.Records.Where(x => !string.IsNullOrEmpty(x.Value.EditorId))
                .GroupBy(x => (x.Value.Sig, x.Value.EditorId!)).ToDictionary(g => g.Key, g => g.Select(x => x.Key).ToList());
            // inside one plugin, or when Old has New as a master, a record of Old can be New's record itself: not its original
            bool sameRecord = !SameFile || Path.GetFullPath(a.Index.Path).Equals(Path.GetFullPath(b.Index.Path), StringComparison.OrdinalIgnoreCase);
            foreach (var (nk, ni) in b.Index.Records.Where(x => x.Key.Own && !taken.Contains(x.Key)))
            {
                var name = ni.EditorId;
                List<RecKey> named = string.IsNullOrEmpty(name) || !name.StartsWith(s.Prefix, StringComparison.Ordinal) ? []
                    : (byName.GetValueOrDefault((ni.Sig, name[s.Prefix.Length..])) ?? []).Where(k => !sameRecord || Global(k, true) != nk).ToList();
                var free = named.Where(k => !renumbered.ContainsKey(k)).ToList();
                if (free.Count == 1)
                {
                    renumbered[free[0]] = nk;
                    pairs.Add((a.Index.Records[free[0]], ni, free[0], nk));
                }
                else if (s.OnlyPairs || !Wanted(ni)) continue;
                else if (free.Count > 1) r.Problems.Add($"{ni.Sig} {nk.Show(b.Name)} {name}: {free.Count} records of {Side(a)} have its original's name; give the pair by FormID");
                else if (named.Count > 0) r.Problems.Add($"{ni.Sig} {nk.Show(b.Name)} {name}: its original {named[0].Show(a.Name)} is already paired with {renumbered[named[0]].Show(b.Name)}; compare it by itself");
                else r.OnlyNew.Add((ni.Sig, nk.Show(b.Name), name));
            }
            if (s.OnlyPairs) pairs = pairs.Take(given).ToList();
            else
                foreach (var (k, i) in a.Index.Records)
                    if (k.Own && Wanted(i) && !renumbered.ContainsKey(k)) r.OnlyOld.Add((i.Sig, k.Show(a.Name), i.EditorId));
        }

        bool SameFile => a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase);

        /// <summary>A record named by FormKey (000801:File.esm) or EditorID; null, with a problem added, when it isn't one record.</summary>
        RecKey? Resolve(ByteFile f, string name)
        {
            List<RecKey> hits;
            if (Mutagen.Bethesda.Plugins.FormKey.TryFactory(name, out var fk))
            {
                var file = fk.ModKey.FileName.String;
                var k = file.Equals(f.Name, StringComparison.OrdinalIgnoreCase) ? new RecKey("", fk.ID) : new RecKey(file.ToLowerInvariant(), fk.ID);
                hits = f.Index.Records.ContainsKey(k) ? [k] : [];
            }
            else hits = f.Index.Records.Where(x => name.Equals(x.Value.EditorId, StringComparison.OrdinalIgnoreCase)).Select(x => x.Key).ToList();
            if (hits.Count == 1) return hits[0];
            r.Problems.Add(hits.Count == 0 ? $"{Side(f)} has no record {name}" : $"{Side(f)} has {hits.Count} records named {name}; give the FormID, such as {hits[0].Show(f.Name)}");
            return null;
        }

        // ---- one record ----

        /// <summary>The record a key names, the same for both plugins: "" is New itself, and Old too when they are two builds.</summary>
        RecKey Global(RecKey k, bool old) =>
            old && k.Own && s.Copies && !SameFile ? k with { File = a.Name.ToLowerInvariant() } :
            s.Copies && k.File.Equals(b.Name, StringComparison.OrdinalIgnoreCase) ? k with { File = "" } : k;   // Old may have New as a master

        /// <summary>What a link of the old record should name in the new one.</summary>
        RecKey Expected(RecKey k) => renumbered.TryGetValue(k, out var n) ? Global(n, false) : Global(k, true);

        uint Token(RecKey k)
        {
            if (!tokens.TryGetValue(k, out var t)) tokens[k] = t = 0x80000000u + (uint)tokens.Count;
            return t;
        }

        bool Unchanged(RecInfo o, RecInfo n)
        {
            var (x, y) = (a.ByOffset[o.Offset], b.ByOffset[n.Offset]);
            if (((x.Flags ^ y.Flags) & ~Flags.Compressed) != 0 || Parents(a, x, true).Path != Parents(b, y, false).Path) return false;
            var (p, q) = (a.Body(x, out _), b.Body(y, out _));
            return p != null && q != null ? p.AsSpan().SequenceEqual(q)
                : x.End - x.Offset == y.End - y.Offset && Stored(a, x).SequenceEqual(Stored(b, y));   // neither unpacks: the packed bytes say it
        }

        static ReadOnlySpan<byte> Stored(ByteFile f, ByteNode n) => f.Raw.Span(n.Offset + 24, checked((int)(n.End - n.Offset - 24)));

        static uint At(byte[] body, long offset) => BitConverter.ToUInt32(body, (int)offset);

        /// <summary>The body with each link replaced by one number per record it names.</summary>
        byte[] Named(ByteFile f, byte[] body, RecordLinks links, bool old)
        {
            var c = (byte[])body.Clone();
            foreach (var at in links.At)
            {
                var k = f.Index.KeyOf(At(body, at), out _);
                BitConverter.TryWriteBytes(c.AsSpan((int)at), Token(old ? Expected(k) : Global(k, false)));
            }
            return c;
        }

        void Record(RecInfo o, RecInfo n, RecKey ok, RecKey nk, RecordLinks la, RecordLinks lb)
        {
            var (x, y) = (a.ByOffset[o.Offset], b.ByOffset[n.Offset]);
            var rec = new ByteRecord { Sig = o.Sig, Old = ok.Show(a.Name), New = nk.Show(b.Name), OldEditorId = o.EditorId, NewEditorId = n.EditorId };
            uint fo = x.Flags & ~Flags.Compressed, fn = y.Flags & ~Flags.Compressed;
            if (fo != fn) rec.Header.Add(("flags", $"0x{fo:X8}", $"0x{fn:X8}"));
            var (pa, pb) = (Parents(a, x, true), Parents(b, y, false));
            if (pa.Path != pb.Path) rec.Header.Add(("sits under", pa.Show, pb.Show));

            var oldBody = a.Body(x, out var whyOld);
            var newBody = b.Body(y, out var whyNew);
            var d = new RawDiff { Plugin = r.NewSide, Against = r.OldSide };
            byte[] na = [], nb = [];
            if (oldBody == null || newBody == null) d.Problem = $"{(oldBody == null ? r.OldSide : r.NewSide)}'s copy can't be read: {whyOld ?? whyNew}";
            else RawDiffs.Compare(d, na = Named(a, oldBody, la, true), nb = Named(b, newBody, lb, false));
            if (d.Problem != null)
            {
                r.Problems.Add($"{rec.Sig} {rec.New}{Edid(rec.NewEditorId)}: {d.Problem}");
                if (rec.Header.Count > 0) Keep(rec); else r.Compared--;
                return;
            }

            string? NotMapped(RawChange c) =>
                c.OldOffset is { } i && Why(la, i) is { } w ? $"{r.OldSide}: {w}" : c.NewOffset is { } j && Why(lb, j) is { } v ? $"{r.NewSide}: {v}" : null;
            var changes = Moved(d.Changes, na, nb).Where(c => !(s.Copies && c.Sig == "EDID")).ToList();   // a copy has its own EditorID
            foreach (var c in changes)
            {
                var why = NotMapped(c);
                if (c.Kind != "changed") { rec.Changes.Add(new(c, [], null, 0, why)); continue; }
                // links placed on one side only: the numbers put in for them aren't a difference by themselves
                if (why != null && Sub(oldBody!, c.OldOffset, c.OldSize).SequenceEqual(Sub(newBody!, c.NewOffset, c.NewSize))) continue;
                rec.Changes.Add(Changed(c, oldBody!, newBody!, la, lb, why));
            }
            if (mapping)
            {
                foreach (var (f, body, links) in new[] { (a, oldBody!, la), (b, newBody!, lb) })
                    foreach (var sub in RecordLayouts.Parse(body, int.MaxValue).Fields)
                        if (sub.Size >= 4 && !(s.Copies && sub.Sig == "EDID") && Why(links, sub.Offset) is { } w) rec.NotMapped.Add((sub.Sig, sub.Offset, $"{Side(f)}: {w}"));
            }
            else
                foreach (var c in rec.Changes)
                    if (c.NotMapped != null) rec.NotMapped.Add((c.Raw.Sig, c.Raw.NewOffset ?? c.Raw.OldOffset ?? 0, c.NotMapped));

            // links that name the same record under another number: with no change left, both copies have the same links in order
            if (rec.Changes.Count == 0 && la.At.Count == lb.At.Count)
                r.MappedLinks += la.At.Zip(lb.At).Count(p => At(oldBody!, p.First) != At(newBody!, p.Second));
            // the same subrecords, but a size is written in the other form (XXXX)
            if (d.Changes.Count == 0 && oldBody!.Length != newBody!.Length) r.OtherSizeField++;
            if (rec.Differs || rec.NotMapped.Count > 0) Keep(rec);
        }

        void Keep(ByteRecord rec)
        {
            r.Records.Add(rec);
            if (rec.Differs) r.Differ++;
        }

        static string? Why(RecordLinks l, long offset) => l.Unread ?? l.NotProven.GetValueOrDefault(offset);

        static ReadOnlySpan<byte> Sub(byte[] body, long? offset, long? size) => body.AsSpan((int)offset! + 6, (int)size!);

        /// <summary>A subrecord removed at one place and added with the same data at another is one move.</summary>
        static IEnumerable<RawChange> Moved(List<RawChange> changes, byte[] na, byte[] nb)
        {
            var added = changes.Where(c => c.Kind == "added").ToList();
            foreach (var c in changes.Where(c => c.Kind == "removed").ToList())
            {
                var to = added.FindIndex(x => x.Sig == c.Sig && x.NewSize == c.OldSize && Sub(na, c.OldOffset, c.OldSize).SequenceEqual(Sub(nb, x.NewOffset, x.NewSize)));
                if (to < 0) continue;
                changes[changes.IndexOf(added[to])] = c with { Kind = "moved", NewOffset = added[to].NewOffset, NewSize = added[to].NewSize };
                changes.Remove(c);
                added.RemoveAt(to);
            }
            return changes;
        }

        ByteChange Changed(RawChange c, byte[] oldBody, byte[] newBody, RecordLinks la, RecordLinks lb, string? why)
        {
            var links = new List<ByteLink>();
            if (c.OldSize != c.NewSize) return new(c, links, null, 0, why);
            long from = c.OldOffset!.Value + 6, to = c.NewOffset!.Value + 6, size = c.NewSize!.Value;
            var inLink = new bool[size];
            var places = la.At.GetViewBetween(from, from + size).Select(x => x - from).Union(lb.At.GetViewBetween(to, to + size).Select(x => x - to)).Where(x => x + 4 <= size);
            foreach (var p in places.Order())
            {
                inLink.AsSpan((int)p, 4).Fill(true);
                uint x = At(oldBody, from + p), y = At(newBody, to + p);
                RecKey ko = a.Index.KeyOf(x, out _), kn = b.Index.KeyOf(y, out _);
                if (x == 0 && y == 0 || x != 0 && y != 0 && Expected(ko) == Global(kn, false)) continue;
                links.Add(new(p, x == 0 ? "none" : ko.Show(a.Name), renumbered.TryGetValue(ko, out var e) ? e.Show(b.Name) : null, y == 0 ? "none" : kn.Show(b.Name)));
            }
            long other = 0;
            int alike = 0;
            for (long i = 0; i < size; i++)
                if (!inLink[i] && oldBody[from + i] != newBody[to + i]) other++;
            for (long i = 0; i + 4 <= size; i++)
            {
                uint x = At(oldBody, from + i), y = At(newBody, to + i);
                if (x == y || inLink[i] || inLink[i + 3]) continue;
                var ko = a.Index.KeyOf(x, out _);
                if (!a.Index.Records.ContainsKey(ko) || Expected(ko) != Global(b.Index.KeyOf(y, out _), false)) continue;
                alike++;
                i += 3;
            }
            return new(c, links, other, alike, why);
        }

        // ---- what isn't content ----

        void Apart(ByteNode x, ByteNode y)
        {
            if (x.FormVersion != y.FormVersion)
            {
                var k = $"{x.FormVersion} -> {y.FormVersion}";
                r.FormVersions[k] = r.FormVersions.GetValueOrDefault(k) + 1;
            }
            if (!Stamp(a, x.Offset).SequenceEqual(Stamp(b, y.Offset)) || a.Raw.U16(x.Offset + 22) != b.Raw.U16(y.Offset + 22)) r.VersionControl++;
            bool px = (x.Flags & Flags.Compressed) != 0, py = (y.Flags & Flags.Compressed) != 0;
            if (px && !py) r.OnlyOldCompressed++;
            else if (py && !px) r.OnlyNewCompressed++;
            else if (px && !Stored(a, x).SequenceEqual(Stored(b, y)) && a.Body(x, out _) is { } p && b.Body(y, out _) is { } q && p.AsSpan().SequenceEqual(q)) r.PackedDifferently++;
            if (!s.Copies && x.Id != y.Id) r.StoredIdDiffers++;
        }

        static ReadOnlySpan<byte> Stamp(ByteFile f, long offset) => f.Raw.Span(offset + 16, 4);

        void Header()
        {
            var d = new RawDiff { Plugin = r.NewSide, Against = r.OldSide };
            byte[] Fields(ByteFile f, bool old)
            {
                var body = f.Raw.Span(24, (int)f.HeaderEnd - 24).ToArray();
                return mapping ? Named(f, body, HeaderLinks(body), old) : body;
            }
            if (!RawDiffs.Compare(d, Fields(a, true), Fields(b, false))) r.Problems.Add($"the plugin header: {d.Problem}");
            r.HeaderBytes = d.Changes;
            r.HeaderStamp = !Stamp(a, 0).SequenceEqual(Stamp(b, 0)) || a.Raw.U16(22) != b.Raw.U16(22) || a.Raw.U32(12) != b.Raw.U32(12);
        }

        /// <summary>The header's own links: ONAM lists FormIDs, and TNAM a record type and then FormIDs.</summary>
        static RecordLinks HeaderLinks(byte[] body)
        {
            var links = new RecordLinks();
            foreach (var sub in RecordLayouts.Parse(body, int.MaxValue).Fields)
                if (sub.Sig is "ONAM" or "TNAM" && sub.Size % 4 == 0)
                    for (long at = sub.Sig == "TNAM" ? 4 : 0; at < sub.Size; at += 4) links.At.Add(sub.Offset + 6 + at);
            return links;
        }

        /// <summary>The records a node sits under (world, cell, topic, quest, persistent or temporary): a path to compare,
        /// and one to read.</summary>
        (string Path, string Show) Parents(ByteFile f, ByteNode n, bool old)
        {
            string path = "", show = "";
            for (var g = n.Parent; g is { Type: > 0 }; g = g.Parent)
            {
                var name = g.Type switch { 1 => "world", 6 => "cell", 7 => "topic", 8 => "persistent", 9 => "temporary", 10 => "quest", _ => null };
                if (name == null) continue;
                var k = f.Index.KeyOf(g.Label, out _);
                path = $"{g.Type}:{Token(old ? Expected(k) : Global(k, false))}/{path}";
                show = (g.Type is 8 or 9 ? name : $"{name} {k.Show(f.Name)}") + (show == "" ? "" : ", " + show);
            }
            return (path, show == "" ? "no other record" : show);
        }

        /// <summary>A group's place as one text, blocks and top-level types included.</summary>
        string GroupPath(ByteFile f, ByteNode g, bool old, Dictionary<ByteNode, string> seen)
        {
            if (g.Parent == null) return "";
            if (seen.TryGetValue(g, out var p)) return p;
            var k = f.Index.KeyOf(g.Label, out _);
            var label = g.Type is 1 or >= 6 and <= 10 ? Token(old ? Expected(k) : Global(k, false)) : g.Label;
            return seen[g] = $"{GroupPath(f, g.Parent, old, seen)}/{g.Type}:{label:X8}";
        }

        void Layout()
        {
            Dictionary<ByteNode, string> sa = [], sb = [];
            Dictionary<string, ByteNode> Groups(ByteFile f, bool old, Dictionary<ByteNode, string> seen)
            {
                var all = new Dictionary<string, ByteNode>();
                void Go(ByteNode g)
                {
                    foreach (var k in g.Kids.Where(k => k.Group))
                    {
                        var path = GroupPath(f, k, old, seen);
                        for (int i = 2; !all.TryAdd(path, k); i++) path = seen[k] = $"{GroupPath(f, k, old, seen)}#{i}";
                        Go(k);
                    }
                }
                Go(f.Root);
                return all;
            }
            var ga = Groups(a, true, sa);
            var gb = Groups(b, false, sb);
            r.GroupsOnlyOld = ga.Keys.Count(k => !gb.ContainsKey(k));
            r.GroupsOnlyNew = gb.Keys.Count(k => !ga.ContainsKey(k));
            // each item with a place in both builds, by the group it sits in: (old offset, new offset)
            var places = new Dictionary<string, List<(long Old, long New)>>();
            void Item(ByteNode x, ByteNode y)
            {
                string pa = GroupPath(a, x.Parent!, true, sa), pb = GroupPath(b, y.Parent!, false, sb);
                if (pa != pb) { if (!x.Group && Parents(a, x, true).Path == Parents(b, y, false).Path) r.OtherBlock++; return; }
                if (!places.TryGetValue(pa, out var l)) places[pa] = l = [];
                l.Add((x.Offset, y.Offset));
            }
            foreach (var (path, x) in ga)
            {
                if (!gb.TryGetValue(path, out var y)) continue;
                if (!a.Raw.Span(x.Offset + 16, 8).SequenceEqual(b.Raw.Span(y.Offset + 16, 8))) r.GroupStamps++;
                if (x.Type is not (1 or 6 or 7 or 10)) Item(x, y);   // those four go where their record goes
            }
            foreach (var p in pairs) Item(a.ByOffset[p.Old.Offset], b.ByOffset[p.New.Offset]);
            foreach (var (path, l) in places)
            {
                l.Sort();
                var moved = l.Count - Longest(l.Select(x => x.New));
                if (path != "") r.OutOfOrder += moved;
                else if (moved > 0) r.TopGroups = (Tops(a), Tops(b));
            }
        }

        static string Tops(ByteFile f) => string.Join(" ", f.Root.Kids.Select(k => k.Sig));

        /// <summary>The length of the longest rising run (not next to each other) of the numbers.</summary>
        static int Longest(IEnumerable<long> numbers)
        {
            var tails = new List<long>();
            foreach (var n in numbers)
            {
                var i = tails.BinarySearch(n);
                if (i < 0) i = ~i;
                if (i == tails.Count) tails.Add(n); else tails[i] = n;
            }
            return tails.Count;
        }
    }

    // ---- output ----

    static string Edid(string? e) => string.IsNullOrEmpty(e) ? "" : " " + e;
    static string N(int n, string one) => $"{n:N0} {one}{(n == 1 ? "" : "s")}";

    /// <summary>The report as text; at most max records, and max of each list (0 = all).</summary>
    public static IEnumerable<string> Lines(ByteDiffResult r, int max) => Text(r, max == 0 ? int.MaxValue : max).Select(l => SafeText.OneLine(l));

    static IEnumerable<string> Text(ByteDiffResult r, int max)
    {
        yield return r.Copies ? $"copies in {r.New} against their originals in {r.Old}" : $"{r.Old} -> {r.New}";
        if (r.Error != null) { yield return $"  can't be compared: {r.Error}"; yield break; }
        foreach (var p in r.Problems.Take(max)) yield return $"  NOT COMPARED  {p}";
        if (r.Problems.Count > max) yield return More(r.Problems.Count - max);
        if (r.FilesIdentical && !r.Copies) yield return "  the files are identical byte for byte";
        if (r.Same) yield break;
        foreach (var (m, old, now) in r.MasterTypes)
            yield return $"  master {m} is {old.ToString().ToLowerInvariant()} beside {r.OldSide} and {now.ToString().ToLowerInvariant()} beside {r.NewSide}, so the same number can name another record";

        foreach (var h in r.Header) yield return $"  plugin header: {h.Text}";
        foreach (var c in r.HeaderBytes) yield return $"  plugin header: {Change(c)}";
        foreach (var x in r.Renumbered.Take(max)) yield return $"  RENUMBERED  {x.Sig} {x.Old} -> {x.New}{Edid(x.EditorId)}";
        if (r.Renumbered.Count > max) yield return More(r.Renumbered.Count - max);
        foreach (var (what, list) in new[] { (r.Copies ? "NO ORIGINAL" : "ADDED", r.OnlyNew), (r.Copies ? "NO COPY" : "REMOVED", r.OnlyOld) })
        {
            foreach (var x in list.Take(max)) yield return $"  {what}  {x.Sig} {x.Key}{Edid(x.EditorId)}";
            if (list.Count > max) yield return More(list.Count - max);
        }
        var differ = r.Records.Where(x => x.Differs).ToList();
        foreach (var x in differ.Take(max))
        {
            yield return $"  DIFFERS  {x.Sig} {x.Old}{Edid(x.OldEditorId)}" + (x.Old == x.New && x.OldEditorId == x.NewEditorId ? "" : $" -> {x.New}{Edid(x.NewEditorId)}");
            foreach (var (f, o, n) in x.Header) yield return $"    {f}: {o} -> {n}";
            foreach (var c in x.Changes.Take(max))
            {
                yield return $"    {Change(c.Raw)}" + (c.OtherBytes is > 0 && c.Links.Count > 0 ? $"; {c.OtherBytes:N0} of them outside its links" : "")
                             + (c.NotMapped != null ? $"; links not mapped ({c.NotMapped})" : "");
                foreach (var l in c.Links.Take(max))
                    yield return $"      link at byte {l.Offset}: {l.Old} -> {l.New}" + (l.Expected != null ? $" (expected {l.Expected})" : "");
                if (c.Links.Count > max) yield return $"      ... and {c.Links.Count - max:N0} more links (--max 0 lists all)";
                if (c.LookAlikes > 0)
                    yield return $"      {(c.LookAlikes == 1 ? "1 number here looks" : $"{c.LookAlikes:N0} numbers here look")} like a renumbered FormID, but not in a link field Mutagen knows; check it by hand";
            }
            if (x.Changes.Count > max) yield return $"    ... and {x.Changes.Count - max:N0} more changes (--max 0 lists all)";
        }
        if (differ.Count > max) yield return More(differ.Count - max);

        if (r.MappedLinks > 0) yield return $"  {N(r.MappedLinks, "link")} in records with no difference stored as another number, naming the same record{(r.Copies ? " or its copy" : "")}";
        if (r.NotMapped > 0)
        {
            yield return $"  compared without mapping links: {N(r.NotMapped, "subrecord")}. A renumbered link there reads as a difference, and an equal number may name another record:";
            var kinds = r.Records.SelectMany(x => x.NotMapped.Select(m => $"{x.Sig} {m.Sig}  {m.Why}")).GroupBy(k => k).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
            foreach (var g in kinds.Take(max)) yield return $"    {g.Count(),6:N0}  {g.Key}";
            if (kinds.Count > max) yield return "  " + More(kinds.Count - max);
        }
        foreach (var (k, n) in r.FormVersions) yield return $"  apart from content: form version {k} in {N(n, "record")}";
        if (r.VersionControl > 0) yield return $"  apart from content: version control bytes differ in {N(r.VersionControl, "record")}";
        if (r.OnlyOldCompressed > 0) yield return $"  apart from content: {N(r.OnlyOldCompressed, "record")} compressed only in {r.OldSide}";
        if (r.OnlyNewCompressed > 0) yield return $"  apart from content: {N(r.OnlyNewCompressed, "record")} compressed only in {r.NewSide}";
        if (r.PackedDifferently > 0) yield return $"  apart from content: {N(r.PackedDifferently, "record")} compressed to other bytes with the same data";
        if (r.OtherSizeField > 0) yield return $"  apart from content: {N(r.OtherSizeField, "record")} with a size written in another form (XXXX)";
        if (r.StoredIdDiffers > 0) yield return $"  apart from content: {N(r.StoredIdDiffers, "record")} stored under another number";
        if (r.TopGroups is { } t)
        {
            yield return $"  apart from content: top-level groups in another order: {t.Old}";
            yield return $"                                                     -> {t.New}";
        }
        if (r.OutOfOrder > 0) yield return $"  apart from content: {N(r.OutOfOrder, "record or block")} in another order inside a group";
        if (r.OtherBlock > 0) yield return $"  apart from content: {N(r.OtherBlock, "record")} in another cell block";
        if (r.GroupsOnlyOld > 0) yield return $"  apart from content: {N(r.GroupsOnlyOld, "group")} only in {r.OldSide}";
        if (r.GroupsOnlyNew > 0) yield return $"  apart from content: {N(r.GroupsOnlyNew, "group")} only in {r.NewSide}";
        if (r.GroupStamps > 0) yield return $"  apart from content: version control bytes differ in {N(r.GroupStamps, "group")}";
        if (r.HeaderStamp) yield return "  apart from content: version control bytes differ in the plugin header";

        string More(int n) => $"  ... and {n:N0} more (--max 0 lists all)";
    }

    static string Change(RawChange c) => c.Kind switch
    {
        "added" => $"added    {c.Sig}  at {c.NewOffset}, {c.NewSize:N0} bytes",
        "removed" => $"removed  {c.Sig}  at {c.OldOffset}, {c.OldSize:N0} bytes",
        "moved" => $"moved    {c.Sig}  at {c.OldOffset} -> {c.NewOffset}, {c.NewSize:N0} bytes, the same data",
        _ => $"changed  {c.Sig}  at {c.OldOffset} -> {c.NewOffset}, " + (c.OldSize == c.NewSize ? $"{c.NewSize:N0} bytes" : $"{c.OldSize:N0} -> {c.NewSize:N0} bytes") + $", from byte {c.FirstDifference}",
    };

    /// <summary>The result in one line, for RESULT.</summary>
    public static string Summary(ByteDiffResult r)
    {
        if (r.Error != null) return $"CANNOT CHECK ({SafeText.OneLine(r.Error)})";
        var s = new StringBuilder();
        if (r.Same) s.Append($"identical files, {N(r.Compared, "record")}");
        else
        {
            s.Append($"{N(r.Compared, r.Copies ? "copied record" : "record")} compared, {r.Compared - r.Differ:N0} with no difference found, {r.Differ:N0} differ{(r.Differ == 1 ? "s" : "")}");
            if (r.OnlyNew.Count > 0) s.Append($"; {r.OnlyNew.Count:N0} {(r.Copies ? "with no original found" : "added")}");
            if (r.OnlyOld.Count > 0) s.Append($"; {r.OnlyOld.Count:N0} {(r.Copies ? "with no copy found" : "removed")}");
            if (r.Renumbered.Count > 0) s.Append($"; {r.Renumbered.Count:N0} renumbered");
            if (!r.Copies && (r.Header.Count > 0 || r.HeaderBytes.Count > 0)) s.Append("; the plugin header differs");
            if (r.LayoutDiffers) s.Append("; group or record order differs");
            if (r.NotMapped > 0) s.Append($"; {N(r.NotMapped, "subrecord")} compared without mapping links");
        }
        if (r.Problems.Count > 0) s.Append($"; {N(r.Problems.Count, "thing")} not compared");
        return s.ToString();
    }

    /// <summary>The whole report as JSON; no list is cut.</summary>
    public static JsonObject Json(ByteDiffResult r)
    {
        static JsonArray List<T>(IEnumerable<T> l, Func<T, JsonNode?> f) => new(l.Select(f).ToArray());
        static JsonObject Raw(RawChange c) => new()
        {
            ["kind"] = c.Kind, ["signature"] = c.Sig, ["old_offset"] = c.OldOffset, ["new_offset"] = c.NewOffset, ["old_size"] = c.OldSize, ["new_size"] = c.NewSize,
            ["first_difference"] = c.Kind == "changed" ? c.FirstDifference : null,
        };
        static JsonObject Rec((string Sig, string Key, string? EditorId) x) => new() { ["type"] = x.Sig, ["form_key"] = x.Key, ["editor_id"] = x.EditorId };
        var o = new JsonObject { ["old"] = r.Old, ["new"] = r.New, ["mode"] = r.Copies ? "copies" : "builds", ["complete"] = r.Complete, ["error"] = r.Error };
        if (r.Error != null) return o;
        o["files_identical"] = r.FilesIdentical;
        o["content_differs"] = r.ContentDiffers;
        o["layout_differs"] = r.LayoutDiffers;
        o["problems"] = List(r.Problems, p => p);
        o["compared"] = r.Compared;
        o["differ"] = r.Differ;
        o["master_types"] = List(r.MasterTypes, m => new JsonObject { ["name"] = m.Name, ["old"] = m.Old.ToString().ToLowerInvariant(), ["new"] = m.New.ToString().ToLowerInvariant() });
        o["header"] = List(r.Header, h => new JsonObject { ["text"] = h.Text, ["real"] = h.Real });
        o["header_bytes"] = List(r.HeaderBytes, Raw);
        o[r.Copies ? "no_original" : "added"] = List(r.OnlyNew, Rec);
        o[r.Copies ? "no_copy" : "removed"] = List(r.OnlyOld, Rec);
        o["renumbered"] = List(r.Renumbered, x => new JsonObject { ["type"] = x.Sig, ["old"] = x.Old, ["new"] = x.New, ["editor_id"] = x.EditorId });
        o["records"] = List(r.Records, x => new JsonObject
        {
            ["type"] = x.Sig, ["old"] = x.Old, ["new"] = x.New, ["old_editor_id"] = x.OldEditorId, ["new_editor_id"] = x.NewEditorId, ["differs"] = x.Differs,
            ["header"] = List(x.Header, h => new JsonObject { ["field"] = h.Field, ["old"] = h.Old, ["new"] = h.New }),
            ["changes"] = List(x.Changes, c =>
            {
                var j = Raw(c.Raw);
                j["links"] = List(c.Links, l => new JsonObject { ["offset"] = l.Offset, ["old"] = l.Old, ["expected"] = l.Expected, ["new"] = l.New });
                j["other_bytes"] = c.OtherBytes;
                j["look_alikes"] = c.LookAlikes;
                j["not_mapped"] = c.NotMapped;
                return j;
            }),
            ["not_mapped"] = List(x.NotMapped, m => new JsonObject { ["signature"] = m.Sig, ["offset"] = m.Offset, ["why"] = m.Why }),
        });
        o["mapped_links"] = r.MappedLinks;
        var fv = new JsonObject();
        foreach (var (k, n) in r.FormVersions) fv[k] = n;
        o["apart"] = new JsonObject
        {
            ["form_versions"] = fv, ["version_control"] = r.VersionControl, ["compressed_only_in_old"] = r.OnlyOldCompressed, ["compressed_only_in_new"] = r.OnlyNewCompressed,
            ["packed_differently"] = r.PackedDifferently, ["other_size_field"] = r.OtherSizeField, ["stored_id_differs"] = r.StoredIdDiffers,
            ["top_groups_old"] = r.TopGroups?.Old, ["top_groups_new"] = r.TopGroups?.New, ["out_of_order"] = r.OutOfOrder, ["other_block"] = r.OtherBlock,
            ["groups_only_in_old"] = r.GroupsOnlyOld, ["groups_only_in_new"] = r.GroupsOnlyNew, ["group_stamps"] = r.GroupStamps, ["header_stamp"] = r.HeaderStamp,
        };
        return o;
    }
}
