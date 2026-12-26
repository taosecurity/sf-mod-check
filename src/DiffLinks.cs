// The links of a record that Mutagen gives as a number, as plain bytes or (snap links) shifted, for `diff` and `diff --renamed` (0.38.1).
// Two builds with other masters store one record under two numbers, and one number can be two records, so such a value is compared by the
// record it names. Where the links are is never said here: HiddenMembers knows the members, HiddenNumbers and LinkPlaces the stored fields.
// This file finds the stored field behind a value of Mutagen's, and cuts it into links and the bytes between them.
using System.Buffers.Binary;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

/// <summary>One such link. Voice: no record but a line's voice file (Key is empty then). Two that are equal can have other texts, because a voice file
/// number doesn't always say which plugin it means.</summary>
readonly record struct HiddenLink(FormKey Key, VoiceFile? Voice = null)
{
    public string Text => Voice is { } file ? $"voice file {file}" : Key.ToString();
}

/// <summary>The links of one build of a plugin.</summary>
/// <param name="map">its master list; the name of the plugin itself doesn't count</param>
/// <param name="own">the name its own records get in a link</param>
/// <param name="stored">its records as stored, those that were loaded; null when none were</param>
sealed class DiffLinks(IdMap map, string own, LinkPlaces.Source? stored)
{
    readonly string self = own;
    readonly LinkPlaces.Source? file = stored;
    static readonly Style[] Styles = [Style.Full, Style.Medium, Style.Light];
    readonly IdMap ids = new(own, map.SelfStyle, Styles.SelectMany(s => map.List(s).Select(m => (m, s))));
    Dictionary<FormKey, LinkPlaces.Found> found = [];

    /// <summary>Whether each number means the same in both builds, and each record has one number, as far as their types (full, medium or light) and master lists say.</summary>
    /// <param name="nameOf">the new name of an old master</param>
    public static bool SameNumbers(IdMap old, IdMap now, Func<string, string>? nameOf = null) =>
        old.SelfStyle == now.SelfStyle && Styles.All(s => old.List(s).Select(m => nameOf?.Invoke(m) ?? m).SequenceEqual(now.List(s), StringComparer.OrdinalIgnoreCase));

    /// <summary>Whether four bytes in here are a number that means another record in the new build than in the old one.</summary>
    /// <param name="moved">the record of the new build that an old one is</param>
    /// <param name="orOwn">also when it is one of the plugin's own records and the plugin's type changed, because the other build stores that under another number</param>
    public static bool HasMoved(ReadOnlySpan<byte> bytes, IdMap old, IdMap now, Func<(string File, uint Local), (string File, uint Local)>? moved = null, bool orOwn = false)
    {
        for (int s = 0; s + 4 <= bytes.Length; s++)
            if (HasMoved(BinaryPrimitives.ReadUInt32LittleEndian(bytes[s..]), old, now, moved, orOwn)) return true;
        return false;
    }

    /// <summary>The same for one number.</summary>
    public static bool HasMoved(uint number, IdMap old, IdMap now, Func<(string File, uint Local), (string File, uint Local)>? moved = null, bool orOwn = false)
    {
        var (was, has) = (old.DecodeAsRead(number), now.DecodeAsRead(number));
        if (was.Local == 0) return false;
        if (orOwn && old.SelfStyle != now.SelfStyle && (was.File == old.Self || has.File == now.Self)) return true;
        var to = moved?.Invoke((was.File, was.Local)) ?? (was.File, was.Local);
        return to.Local != has.Local || !to.File.Equals(has.File, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The same for a stored field, which can have such numbers as text (a perk's).</summary>
    public static bool HasMoved((string Sig, byte[] Data) field, IdMap old, IdMap now, Func<(string File, uint Local), (string File, uint Local)>? moved = null, bool orOwn = false) =>
        HasMoved(field.Data, old, now, moved, orOwn)
        || field.Sig == PerkActivityLinks.Field && PerkActivityLinks.Places(field.Data).Any(p => HasMoved(p.Number, old, now, moved, orOwn));

    /// <summary>What the user sees before Find starts.</summary>
    public static string Asking(int records) => $"comparing the links of {records:N0} record{(records == 1 ? "" : "s")} against the new master list and FormIDs...";

    /// <summary>Asks LinkPlaces for the links of these records. Returns why when it can't say; then only the links that HiddenMembers knows are
    /// compared by record.</summary>
    /// <param name="master">the file of a master, by its name</param>
    /// <param name="known">the links of a record that are known already; it isn't looked up then</param>
    public string? Find(string path, List<FormKey> keys, Func<string, string?> master, Func<FormKey, LinkPlaces.Found?>? known = null)
    {
        if (keys.Count == 0) return null;
        var work = Directory.CreateTempSubdirectory("sf-mod-check-diff-").FullName;
        try
        {
            var folders = new List<string> { Path.GetDirectoryName(Path.GetFullPath(path))! };
            foreach (var m in BuildKit.GameData.HeaderMasters(path))
            {
                if (master(m) is not { } at) return $"its master {m} wasn't found";
                // LinkPlaces finds a master by its name; a renamed one was found under its other name
                if (!Path.GetFileName(at).Equals(m, StringComparison.OrdinalIgnoreCase)) File.Copy(at, at = Path.Combine(work, m), true);
                folders.Add(Path.GetDirectoryName(Path.GetFullPath(at))!);
            }
            if (known != null) found = keys.Select(k => (Key: k, Its: known(k))).Where(k => k.Its != null).ToDictionary(k => k.Key, k => k.Its!);
            var ask = keys.Where(k => !found.ContainsKey(k)).ToList();
            Log.Write($"diff: {Path.GetFileName(path)}: the links of {ask.Count} record(s) are looked up" + (found.Count == 0 ? "" : $"; {found.Count} are the old records with their links followed"));
            if (ask.Count > 0) foreach (var (key, its) in LinkPlaces.Find(path, folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), ask, "diff")) found[key] = its;
            return null;
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"diff: the links of {keys.Count} record(s) of {path} can't be looked up: {e.GetType().Name}: {SafeText.OneLine(e.Message)}");
            return SafeText.OneLine(e.Message);
        }
        finally
        {
            try { Directory.Delete(work, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"diff: {work} can't be deleted: {e.Message}"); }
        }
    }

    /// <summary>The links of a record that is the old build's but for its links' numbers, and each of those is the right one now: then they are in the same
    /// places, and the slow lookup isn't needed a second time. Null for any other record.</summary>
    /// <param name="old">the old build, whose links were looked up</param>
    /// <param name="moved">the link of this build that an old one is</param>
    /// <param name="names">whether a number names another record here than in the old build</param>
    public LinkPlaces.Found? Followed(DiffLinks old, FormKey was, FormKey now, Func<HiddenLink, HiddenLink> moved, Func<uint, bool> names)
    {
        if (old.found.GetValueOrDefault(was) is not { Unplaced.Count: 0 } places || Readable(now) is not { } record) return null;
        if (places.Links.Any(p => p.Text > 0 || p.Field >= record.Fields.Count || p.At + 4 > record.Fields[p.Field].Data.Length)) return null;
        var its = new LinkPlaces.Found(places.Links.ConvertAll(p => Read(p, LinkPlaces.U32(record.Fields[p.Field].Data, p.At))), []);
        if (View.Same(old.Of(was), new(this, record, its), moved) != true) return null;
        // a number that was no link, or a broken one, can name a record under this master list. Only the lookup can tell
        var at = its.Links.Select(p => (p.Field, p.At)).ToHashSet();
        for (int i = 0; i < record.Fields.Count; i++)
            for (int s = 0; s + 4 <= record.Fields[i].Data.Length; s++)
                if (LinkPlaces.U32(record.Fields[i].Data, s) is var number && names(number) && !at.Contains((i, s)) && file!.Decode(number) is var (name, local) && file.Exists(name, local)) return null;
        return its;

        LinkPlaces.Place Read(LinkPlaces.Place p, uint number)
        {
            if (p.Voice) return p with { Number = number, File = HiddenNumbers.VoiceOf(number, ids) ?? "", Local = number & 0xFFFFFF, Sound = VoiceFile.Of(number, ids) };
            var (name, local) = file!.Decode(number);
            return p with { Number = number, File = name, Local = local };
        }
    }

    /// <summary>Forgets them, when the other build's links can't be told: both are then compared alike.</summary>
    public void Forget() => found = [];

    public View Of(FormKey key) => new(this, Readable(key), found.GetValueOrDefault(key));

    /// <summary>Whether one of the record's stored fields is so. Null for a record whose fields can't be read: comparing them says why.</summary>
    public bool? Any(FormKey key, Func<(string Sig, byte[] Data), bool> field) => Readable(key)?.Fields.Any(field);

    LinkPlaces.Stored? Readable(FormKey key)
    {
        if (file?.Records.GetValueOrDefault(key) is not { } record) return null;
        try { return record.Fields != null ? record : null; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
    }

    HiddenLink Link(LinkPlaces.Place p) => p.Voice ? new(default, Voice(p.Number))
        : new(new(ModKey.FromFileName(p.File.Equals(file!.Name, StringComparison.OrdinalIgnoreCase) ? self : p.File), p.Local));

    /// <summary>The voice file of a number; null when it names no plugin. A place past the end of the masters is read as the plugin itself, as such a
    /// FormID is (IdMap.DecodeAsRead).</summary>
    VoiceFile? Voice(uint number) => VoiceFile.Of(number, ids) ?? ((number & 0xFFFFFF) != 0 && number >> 24 < 0xFD ? new(number & 0xFFFFFF, [self]) : null);

    /// <summary>Whether a place says which record or voice file it means.</summary>
    bool Named(LinkPlaces.Place p) => !p.Voice || Voice(p.Number) != null;

    /// <summary>One record of the build.</summary>
    internal sealed class View(DiffLinks links, LinkPlaces.Stored? record, LinkPlaces.Found? found)
    {
        readonly DiffLinks build = links;
        readonly LinkPlaces.Stored? stored = record;
        readonly LinkPlaces.Found? places = found;
        List<object>?[]? cut;
        Dictionary<ulong, List<int>>? byEnd;

        /// <summary>What a value holds: links, and between them its other bytes as hex or, from a text, the text. Null for a value that means what
        /// Mutagen says.</summary>
        /// <param name="holder">the object that has the member; null for an entry of a list</param>
        public IReadOnlyList<object>? Parts(object? holder, string member, object? value)
        {
            if (holder != null && HiddenMembers.Parts(holder, member, value, build.ids) is { } parts)
                return parts.Select(p => p switch { FormKey k => new HiddenLink(k), VoiceFile v => new HiddenLink(default, v), _ => p }).ToList();
            if (holder is IDialogResponseGetter && member == nameof(IDialogResponseGetter.WEMFile) && value is uint number && build.Voice(number) is { } voice) return [new HiddenLink(default, voice)];
            if (holder is IMajorRecordGetter && stored != null)
            {
                // a member that Mutagen has no name for has its field's
                var sig = holder is IPlacedObjectGetter && member == nameof(IPlacedObjectGetter.SnapLinks) ? "XSL1" : member;
                var at = Enumerable.Range(0, stored.Fields.Count).Where(i => stored.Fields[i].Sig == sig).ToList();
                if (at.Count == 1 && Field(at[0]) is { } its) return its;
            }
            return value != null && Overrides.TryBlob(value, out var bytes) ? In(bytes) : null;
        }

        /// <summary>A stored field with links that Mutagen doesn't list, cut at its links; null for any other.</summary>
        List<object>? Field(int i)
        {
            if (cut == null)
            {
                cut = new List<object>?[stored!.Fields.Count];
                var byField = places?.Links.ToLookup(p => p.Field);
                for (int f = 0; f < cut.Length; f++)
                    if (LinksOf(stored.Fields[f], f, byField) is { } links) cut[f] = Cut(stored.Fields[f].Data, links);
            }
            return cut[i];
        }

        List<LinkPlaces.Place>? LinksOf((string Sig, byte[] Data) field, int i, ILookup<int, LinkPlaces.Place>? byField)
        {
            if (HiddenNumbers.Links(stored!.Sig, field.Sig, field.Data) is { } only)
                return only.Where(at => LinkPlaces.U32(field.Data, at) != 0).Select(at => build.file!.Decode(LinkPlaces.U32(field.Data, at)) is var (file, local) ? new LinkPlaces.Place(i, at, 0, file, local) : default).ToList();
            var its = byField?[i].Where(build.Named).OrderBy(p => p.At).ToList();
            return its?.Any(p => p.Unlisted) == true ? its : null;
        }

        List<object> Cut(ReadOnlySpan<byte> data, IEnumerable<LinkPlaces.Place> links, int from = 0)
        {
            var (parts, end) = (new List<object>(), 0);
            void Bytes(ReadOnlySpan<byte> between) { if (between.Length > 0) parts.Add(Convert.ToHexString(between)); }
            foreach (var p in links)
            {
                Bytes(data[end..(p.At - from)]);
                parts.Add(build.Link(p));
                end = p.At - from + (p.Text > 0 ? p.Text : 4);
            }
            Bytes(data[end..]);
            return parts;
        }

        /// <summary>The parts of bytes that are a stored field, or its end (the navmesh map's entries). Short ones can be anything's bytes. Null too when
        /// two fields end so and their links differ.</summary>
        List<object>? In(ReadOnlySpan<byte> bytes)
        {
            if (stored == null || places == null || bytes.Length < 8) return null;
            if (byEnd == null)
            {
                byEnd = [];
                foreach (var i in places.Links.Where(p => p.Unlisted && p.Field >= 0).Select(p => p.Field).Distinct())
                    if (stored.Fields[i].Data is { Length: >= 8 } data) (byEnd.TryGetValue(End(data), out var l) ? l : byEnd[End(data)] = []).Add(i);
            }
            List<object>? parts = null;
            foreach (var i in byEnd.GetValueOrDefault(End(bytes)) ?? [])
            {
                var data = stored.Fields[i].Data;
                int from = data.Length - bytes.Length;
                if (from < 0 || !data.AsSpan(from).SequenceEqual(bytes)) continue;
                var its = Cut(bytes, places.Links.Where(p => p.Field == i && p.At >= from && build.Named(p)).OrderBy(p => p.At), from);
                if (parts != null && !parts.SequenceEqual(its)) return null;
                parts = its;
            }
            return parts?.Any(p => p is HiddenLink) == true ? parts : null;

            static ulong End(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt64LittleEndian(b[^8..]);
        }

        /// <summary>Whether two builds' records are the same as stored, but for the numbers of their links; null when LinkPlaces wasn't asked or can't say.
        /// The record's type, flags and EditorID aren't looked at.</summary>
        /// <param name="moved">the link of the new build that an old one is</param>
        public static bool? Same(View old, View now, Func<HiddenLink, HiddenLink> moved)
        {
            if (old.stored == null || now.stored == null || old.places == null || now.places == null) return null;
            var links = old.places.Links.Select(p => To(p, old.build.Named(p) ? moved(old.build.Link(p)) : default)).ToList();
            var its = now.places.Links.Select(p => To(p, now.build.Link(p))).ToList();
            return LinkPlaces.Same(old.stored, new(links, old.places.Unplaced), now.stored, new(its, now.places.Unplaced));

            static LinkPlaces.Place To(LinkPlaces.Place p, HiddenLink link) =>
                p.Voice ? p with { File = link.Voice?.Plugins is [var plugin] ? plugin : "", Sound = link.Voice } : p with { File = link.Key.ModKey.FileName.String, Local = link.Key.ID };
        }

        /// <summary>Whether two values that Mutagen gives as plain numbers are links that LinkPlaces found in the records, and the new one is what the old one
        /// should be. Never asked about equal numbers: one could be a count that a link's number happens to equal.</summary>
        public static bool Renumbered(View old, uint a, View now, uint b, Func<HiddenLink, HiddenLink> moved) =>
            old.Numbered(a) is { } was && now.Numbered(b) is { } has && moved(was) == has;

        HiddenLink? Numbered(uint number) =>
            places?.Links.Where(p => p.Unlisted && !p.Voice && p.Number == number).Select(p => (HiddenLink?)build.Link(p)).FirstOrDefault();

        /// <summary>Whether the record holds a number that may be a link, names another record in the other build, and isn't known to be one: then it was
        /// compared as a plain number.</summary>
        /// <param name="read">the record as Mutagen reads it</param>
        /// <param name="names">whether a number names another record there</param>
        public bool Unsure(IMajorRecordGetter read, Func<uint, bool> names)
        {
            if (stored == null) return false;
            if (places != null) return places.Unplaced.Any(p => p.Field >= 0 && names(p.Number));
            HashSet<FormKey> known = [];
            try { known = read.EnumerateFormLinks(iterateNestedRecords: false).Select(l => l.FormKey).Concat(HiddenMembers.Links(read, build.ids).Select(l => l.Key)).ToHashSet(); }
            catch (Exception e) when (Fatal.Recoverable(e)) { }   // Mutagen can't read it whole, so none is known
            foreach (var (_, data) in stored.Fields)
                for (int s = 0; s + 4 <= data.Length; s++)
                    if (LinkPlaces.U32(data, s) is var number && names(number) && build.file!.MayBeLink(number) && build.file.Decode(number) is var (file, local) && !known.Contains(build.Link(new(0, 0, number, file, local)).Key)) return true;
            return false;
        }

        /// <summary>The fields that hold the same but for a link Mutagen doesn't list.</summary>
        public static IEnumerable<(string Sig, List<(HiddenLink From, HiddenLink To)> Links)> Others(View old, View now, Func<HiddenLink, HiddenLink> moved)
        {
            if (old.stored == null || now.stored == null || old.places == null || now.places == null) yield break;
            var nth = Enumerable.Range(0, now.stored.Fields.Count).ToLookup(i => now.stored.Fields[i].Sig);
            foreach (var sig in Enumerable.Range(0, old.stored.Fields.Count).GroupBy(i => old.stored.Fields[i].Sig))
            {
                if (nth[sig.Key].Count() != sig.Count()) continue;
                foreach (var (i, j) in sig.Zip(nth[sig.Key]))
                    if (old.Field(i) is { } a && now.Field(j) is { } b && a.Count == b.Count && a.Zip(b).All(p => p.First is HiddenLink ? p.Second is HiddenLink : p.First.Equals(p.Second))
                        && a.OfType<HiddenLink>().Zip(b.OfType<HiddenLink>()).Where(p => moved(p.First) != p.Second).ToList() is { Count: > 0 } other) yield return (sig.Key, other);
            }
        }

        /// <summary>The stored fields of one type, cut at their links: null when one of them has none that Mutagen doesn't list.</summary>
        public List<IReadOnlyList<object>>? All(string sig)
        {
            if (stored == null) return null;
            var all = Enumerable.Range(0, stored.Fields.Count).Where(i => stored.Fields[i].Sig == sig).Select(Field).ToList();
            return all.Count == 0 || all.Contains(null) ? null : all.ConvertAll(f => (IReadOnlyList<object>)f!);
        }
    }

    /// <summary>The changed fields that ItmFields.Between found, less those that hold the same but for the numbers of their links. In the others the
    /// links are named.</summary>
    public static List<(string Sig, string From, string To)> Named(List<(string Sig, string From, string To)> fields, View old, View now, Func<HiddenLink, HiddenLink> moved)
    {
        var kept = new List<(string Sig, string From, string To)>();
        foreach (var f in fields)
        {
            if (old.All(f.Sig) is not { } a || now.All(f.Sig) is not { } b) { kept.Add(f); continue; }
            if (a.Count == b.Count)
            {
                var differ = a.Zip(b).Where(p => !p.First.Select(x => x is HiddenLink l ? moved(l) : x).SequenceEqual(p.Second)).Select(p => Show(p.First, p.Second, moved)).ToList();
                if (differ.Count > 0) kept.Add((f.Sig, string.Join(" ", differ.Select(d => d.From)), string.Join(" ", differ.Select(d => d.To))));
            }
            else kept.Add((f.Sig, string.Join(" ", a.Select(Whole)), string.Join(" ", b.Select(Whole))));
        }
        return kept;
    }

    /// <summary>The parts of two values as text; when only links differ, only those.</summary>
    public static (string From, string To) Show(IReadOnlyList<object> a, IReadOnlyList<object> b, Func<HiddenLink, HiddenLink> moved)
    {
        if (a.Count != b.Count || !a.Zip(b).All(p => p.First is HiddenLink ? p.Second is HiddenLink : p.First.Equals(p.Second))) return (Whole(a), Whole(b));
        var differ = a.Zip(b).Where(p => p.First is HiddenLink l && moved(l) != (HiddenLink)p.Second).ToList();
        return (Whole(differ.Select(p => p.First)), Whole(differ.Select(p => p.Second)));
    }

    public static string Whole(IEnumerable<object> parts) => string.Join(" ", parts.Select(p => p is HiddenLink l ? l.Text : (string)p));
}
