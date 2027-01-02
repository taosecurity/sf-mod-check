// The part of the ITM test that Mutagen can't do (0.36.1). Mutagen reads past a field it doesn't know (a spell's MDOB, a
// hazard's OPDS), so an override that changes only such a field looked identical to its master version, and clean removed
// it. The fields it doesn't know are found as `patch` finds the ones it can't write (PatchFields.NotWritten) and compared in
// the plugin files. Only those: two plugins can store the same value of a known field in different bytes.
// diff (Between) and find --versions (Find) use the same compare since 0.37.0, and since then it covers the two fields Mutagen
// reads in part (ReadInPart).
// 0.37.1: Mutagen keeps some links as plain bytes (a ship arrival's XSAD, a destructible's DSDL, reflection data), and the same number
// under two master lists can be two records. So an override's known fields are searched for such a number (OtherRecord). It doesn't
// count where it is only part of a link Mutagen does read, or in a field that holds no link kept as bytes (NoBytesLink).
// 0.38.0: the components Mutagen doesn't know are compared apart from the record's other fields (Components), all of them at once.
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;

namespace SfModCheck;

static class ItmFields
{
    /// <summary>An override Mutagen calls identical to its master version.</summary>
    /// <param name="master">that version, as Mutagen reads it</param>
    /// <param name="masters">the plugins its versions are looked for in; null: every other one</param>
    internal sealed class Candidate(string plugin, IMajorRecordGetter copy, IMajorRecordGetter master, IReadOnlySet<ModKey>? masters = null)
    {
        public string Plugin => plugin;
        public IMajorRecordGetter Copy => copy;
        public IMajorRecordGetter Master => master;
        public IReadOnlySet<ModKey>? Masters => masters;
    }

    /// <summary>Why a candidate is no ITM.</summary>
    /// <param name="Fields">the fields that differ, with the master's and the plugin's bytes (Values)</param>
    internal sealed record Change(Candidate Of, string Why, List<(string Sig, string From, string To)> Fields)
    {
        /// <summary>It couldn't be compared, so it isn't called an ITM.</summary>
        public bool NotCompared => Fields.Count == 0;
    }

    /// <summary>The candidates that differ after all.</summary>
    /// <param name="lastFirst">the plugins with the candidates and their masters, the last to load first</param>
    /// <param name="whole">every byte of a value from the first that differs, not only the first 16</param>
    internal static List<Change> Find(IReadOnlyList<Candidate> candidates, IReadOnlyList<LinkPlaces.Source> lastFirst, bool whole = false)
    {
        var found = candidates.ToDictionary(c => c, _ => new List<LinkPlaces.Source>());   // its master versions, down to a full one
        var selves = new Dictionary<string, LinkPlaces.Source>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in lastFirst)
        {
            var key = ModKey.FromFileName(source.Name);
            bool Open(Candidate c) => found[c].Count == 0 || IsPartial(found[c][^1].Records[c.Copy.FormKey]);
            var own = candidates.Where(c => c.Plugin.Equals(source.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            var here = candidates.Where(c => !c.Plugin.Equals(source.Name, StringComparison.OrdinalIgnoreCase) && c.Masters?.Contains(key) != false && Open(c)).ToList();
            var keys = own.Concat(here).Select(c => c.Copy.FormKey).Distinct().ToList();
            if (keys.Count == 0) continue;
            source.Load(keys);
            if (own.Count > 0) selves[source.Name] = source;
            foreach (var c in here) if (source.Records.ContainsKey(c.Copy.FormKey)) found[c].Add(source);
        }
        var changes = new List<Change>();
        foreach (var c in candidates)
        {
            string why;
            List<(string Sig, string From, string To)> fields = [];
            try
            {
                fields = Differs(c, selves[c.Plugin], found[c], whole);
                if (fields.Count == 0) continue;
                why = $"field{(fields.Count == 1 ? "" : "s")} {string.Join(", ", fields.Select(f => SafeText.OneLine(f.Sig)))} changed";
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { why = $"its stored fields can't be compared ({e.GetType().Name}: {SafeText.OneLine(e.Message)})"; }
            changes.Add(new(c, why, fields));
            Log.Write($"itm: {c.Plugin}: {c.Copy.Registration.ClassType.Name} {SafeText.OneLine(c.Copy.EditorID)} [{c.Copy.FormKey}] is no ITM: {why}");
        }
        return changes;
    }

    static bool IsPartial(LinkPlaces.Stored r) => (r.Flags & FieldCompare.PartialFormFlag) != 0;

    static List<(string Sig, string From, string To)> Differs(Candidate c, LinkPlaces.Source self, List<LinkPlaces.Source> versions, bool whole)
    {
        var fk = c.Copy.FormKey;
        if (versions.Count == 0) throw new InvalidDataException("no master's file holds a version of it");
        var mine = self.Records[fk];
        var unknown = Unknown(c.Copy, self).Union(Unknown(c.Master, versions[0])).ToHashSet();
        // a partial version leaves fields to the ones before it, which Mutagen's view of the nearest one doesn't show
        if (!IsPartial(mine))
            foreach (var v in versions.Skip(1))
                unknown.UnionWith(v.Records[fk].InUnknown[false].Select(f => f.Sig).Where(s => mine.InUnknown[false].All(f => f.Sig != s)));
        var changed = new List<(string Sig, string From, string To)>();
        foreach (var sig in unknown)
        {
            var a = Of(mine, sig);
            if (a.Count == 0 && IsPartial(mine)) continue;   // left to the earlier versions
            var from = Holder(sig);
            var b = Of(from.Records[fk], sig);
            if (a.Count != b.Count || !a.Zip(b).All(p => SameField(mine.Sig, sig, p.First, self, p.Second, from, outside: true))) changed.Add(Values(sig, b, a, whole));
        }
        // a partial form without such a component leaves them to the earlier versions
        if (!IsPartial(mine) || mine.InUnknown[true].Any())
        {
            var from = versions.FirstOrDefault(v => v.Records[fk].InUnknown[true].Any()) ?? versions[^1];
            changed.AddRange(Components(from.Records[fk], from, mine, self, whole));
        }
        foreach (var sig in ReadInPart.Except(unknown))
            if (InPart(sig, Of(Holder(sig).Records[fk], sig), Of(mine, sig)) is { } part) changed.Add(part);
        var listed = new Lazy<HashSet<(string, uint)>>(() => Listed(c.Master));
        var listedHere = new Lazy<HashSet<(string, uint)>>(() => Listed(c.Copy));
        foreach (var sig in mine.InUnknown[false].Select(f => f.Sig).Distinct().Except(unknown).Except(NoBytesLink))
        {
            if (sig == "MNAM" && mine.Sig == "NAVM") continue;   // triangle numbers, as in NVNM; other records keep something else in an MNAM
            var from = Holder(sig);
            var (a, b) = (Of(from.Records[fk], sig), Of(mine, sig));
            if (a.Count == b.Count && a.Zip(b).Select(p => OtherRecord(p.First, from, p.Second, self, listed, listedHere)).FirstOrDefault(o => o != null) is { } other)
                changed.Add((sig, other.From, other.To));
        }
        return WithoutEnds(changed);

        LinkPlaces.Source Holder(string sig) => versions.FirstOrDefault(v => Of(v.Records[fk], sig).Count > 0) ?? versions[^1];
    }

    /// <summary>What differs between two versions of one plugin's record in the plugin files and not in Mutagen's view (diff,
    /// 0.37.0): the fields Mutagen doesn't know, and the two it reads in part.</summary>
    /// <param name="onePlugin">the two files are versions of one plugin; false for a copy in another one</param>
    /// <param name="moved">the record a link must name in the new file, for the one it names in the old (copy --as-new: its copy; diff --renamed:
    /// the same record under its new name); null: the same</param>
    /// <param name="whole">every byte of a value from the first that differs, not only the first 16</param>
    /// <param name="small">copy (Same); diff looks such links up (DiffLinks) and says so when it can't</param>
    internal static List<(string Sig, string From, string To)> Between(IMajorRecordGetter old, LinkPlaces.Source oldFile, IMajorRecordGetter now, LinkPlaces.Source newFile, bool onePlugin = true,
        Func<(string File, uint Local), (string File, uint Local)>? moved = null, bool whole = false, bool small = false)
    {
        var (was, has) = (oldFile.Records[old.FormKey], newFile.Records[now.FormKey]);
        var unknown = Unknown(old, oldFile).Union(Unknown(now, newFile)).ToList();
        var changed = new List<(string Sig, string From, string To)>();
        foreach (var sig in unknown)
        {
            var (a, b) = (Of(was, sig), Of(has, sig));
            if (a.Count != b.Count || !a.Zip(b).All(p => SameField(was.Sig, sig, p.First, oldFile, p.Second, newFile, onePlugin, moved, small: small))) changed.Add(Values(sig, a, b, whole));
        }
        changed.AddRange(Components(was, oldFile, has, newFile, whole, onePlugin, moved));
        foreach (var sig in ReadInPart.Except(unknown))
            if (InPart(sig, Of(was, sig), Of(has, sig)) is { } part) changed.Add(part);
        return WithoutEnds(changed);
    }

    /// <summary>A component more or less has one end mark (BFCE, always empty) more or less too: that isn't a change of its own.</summary>
    static List<(string Sig, string From, string To)> WithoutEnds(List<(string Sig, string From, string To)> changed)
    {
        changed.RemoveAll(c => c.Sig == "BFCE");
        return changed;
    }

    /// <summary>What differs in the components Mutagen doesn't know. Nothing lists the links in them, so a number that names a record
    /// with an ID below 000800 counts as one.</summary>
    static List<(string Sig, string From, string To)> Components(LinkPlaces.Stored was, LinkPlaces.Source oldFile, LinkPlaces.Stored now, LinkPlaces.Source newFile, bool whole,
        bool onePlugin = false, Func<(string File, uint Local), (string File, uint Local)>? moved = null)
    {
        var (from, to) = (was.InUnknown[true].ToLookup(f => f.Sig, f => f.Data), now.InUnknown[true].ToLookup(f => f.Sig, f => f.Data));
        return from.Concat(to).Select(g => g.Key).Distinct().Select(sig => (Sig: sig, A: from[sig].ToList(), B: to[sig].ToList()))
            .Where(f => f.A.Count != f.B.Count || !f.A.Zip(f.B).All(p => Same(p.First, oldFile, p.Second, newFile, onePlugin, moved, low: true)))
            .Select(f => f.Sig == "BFCB" ? ComponentNames(f.A, f.B) : Values(f.Sig, f.A, f.B, whole)).ToList();
    }

    /// <summary>The names of the components that only one version has; all of them when just their order differs.</summary>
    static (string Sig, string From, string To) ComponentNames(List<byte[]> from, List<byte[]> to)
    {
        static List<string> Names(List<byte[]> fields) => fields.Select(f => SafeText.OneLine(ReadRepair.ComponentName(f))).ToList();
        static string Text(List<string> names) => names.Count == 0 ? None : string.Join(", ", names);
        var (a, b) = (Names(from), Names(to));
        var (gone, added) = (a.ToList(), b.ToList());
        gone.RemoveAll(n => added.Remove(n));
        return gone.Count + added.Count == 0 ? ("BFCB", Text(a), Text(b)) : ("BFCB", Text(gone), Text(added));
    }

    /// <summary>The fields of which Mutagen knows less than the file has: of a traversal (XTV2) one flag, and of a light layer
    /// (XLLD) whether it is 0.</summary>
    internal static readonly string[] ReadInPart = ["XTV2", "XLLD"];

    /// <summary>What differs between two versions of such a field in what Mutagen leaves out; null when nothing does.</summary>
    static (string Sig, string From, string To)? InPart(string sig, List<byte[]> a, List<byte[]> b) =>
        a.Count == b.Count && a.Zip(b).FirstOrDefault(p => PartDiffers(sig, p.First, p.Second)) is { First: not null } p
            ? sig == "XTV2" ? (TraversalFlags, FlagText(p.First), FlagText(p.Second)) : Values(sig, a, b) : null;

    internal const string TraversalFlags = "XTV2 traversal flags";

    /// <summary>Whether two such fields differ in what Mutagen leaves out. The rest of them is in its view.</summary>
    internal static bool PartDiffers(string sig, byte[] a, byte[] b)
    {
        if (sig == "XLLD") return !a.AsSpan().SequenceEqual(b) && a.Any(x => x != 0) && b.Any(x => x != 0);
        var (x, y) = (GapCheck.Xtv2Flags(a), GapCheck.Xtv2Flags(b));
        return x.Count == y.Count && x.Zip(y).Any(p => (p.First & ~4u) != (p.Second & ~4u));
    }

    static string FlagText(byte[] xtv2) => string.Join(" ", GapCheck.Xtv2Flags(xtv2).Select(f => $"0x{f:X}"));

    /// <summary>The bytes of a field in two versions, as hex; of a long one its size and the first 16 bytes (whole: all) from the
    /// first that differs.</summary>
    static (string Sig, string From, string To) Values(string sig, List<byte[]> from, List<byte[]> to, bool whole = false)
    {
        const int Short = 64;
        int shown = whole ? int.MaxValue : 16;
        if (from.Sum(f => f.Length) <= Short && to.Sum(f => f.Length) <= Short) return (sig, Hex(from), Hex(to));
        var (a, b) = (from.SelectMany(f => f).ToArray(), to.SelectMany(f => f).ToArray());
        var at = a.AsSpan().CommonPrefixLength(b);
        string Text(List<byte[]> fields, byte[] all) => fields.Count == 0 ? None
            : $"{all.Length} bytes{(at < all.Length ? $", from byte {at}: {Convert.ToHexString(all.AsSpan(at, Math.Min(shown, all.Length - at)))}{(all.Length - at > shown ? $"... ({all.Length - at - shown:N0}{CutShort.MoreBytes}" : "")}" : "")}";
        return (sig, Text(from, a), Text(to, b));
    }

    /// <summary>How a field that a version doesn't have is shown.</summary>
    internal const string None = "null";

    /// <summary>One changed field as a detail line.</summary>
    internal static DetailLine Line((string Sig, string From, string To) f) =>
        new(f.Sig, f.From == None ? TriageDetail.Added : f.To == None ? TriageDetail.Removed : TriageDetail.Changed, f.From, f.To);

    /// <summary>Whether a detail line shows a large reflection field, which Mutagen reads as empty. The line made from the
    /// plugin files (Line) replaces it.</summary>
    internal static bool ShownEmpty(DetailLine l) => (l.Before == "[]" || l.After == "[]") && l.Path.Split('.')[^1] is "REFL" or "Reflection";

    static string Hex(List<byte[]> fields) => fields.Count == 0 ? None : string.Join(" ", fields.Select(Convert.ToHexString));

    /// <summary>A field's values in the plugin file, without those in a component Mutagen doesn't know (Components). The names of the other
    /// components (BFCB) are in Mutagen's view of the record.</summary>
    internal static List<byte[]> Of(LinkPlaces.Stored r, string sig) =>
        sig == "BFCB" ? [] : r.InUnknown[false].Where(f => f.Sig == sig).Select(f => f.Data).ToList();

    /// <summary>The fields Mutagen doesn't know, but for those in a component it doesn't know; every other field when it can't write the record.</summary>
    static List<string> Unknown(IMajorRecordGetter copy, LinkPlaces.Source source)
    {
        try { return PatchFields.NotWritten(copy, source, known: true); }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"itm: {source.Name}'s copy of {copy.FormKey} can't be written, so all its fields are compared as stored ({SafeText.OneLine((e.InnerException ?? e).Message)})");
            return source.Records[copy.FormKey].InUnknown[false].Select(f => f.Sig).Distinct().ToList();
        }
    }

    /// <summary>Same, and for an actor's link to its pack-in (HiddenNumbers.PackIn) whether it names the same record, existing or not. 0 and FFFFFFFF are no link (0.44.0).</summary>
    internal static bool SameField(string record, string sig, byte[] a, LinkPlaces.Source from, byte[] b, LinkPlaces.Source other, bool onePlugin = false,
        Func<(string File, uint Local), (string File, uint Local)>? moved = null, bool outside = false, bool small = false)
    {
        if (record != "ACHR" || HiddenNumbers.Links(record, sig, a) is not { } its || HiddenNumbers.Links(record, sig, b) is not { } others)
            return Same(a, from, b, other, onePlugin, moved, outside: outside, small: small);
        var (x, y) = (LinkPlaces.U32(a, 0), LinkPlaces.U32(b, 0));
        return its.Count == 0 || others.Count == 0 ? x == y : OneRecord(x, from, y, other, onePlugin, moved);
    }

    /// <summary>Whether two stored numbers name one record.</summary>
    static bool OneRecord(uint x, LinkPlaces.Source from, uint y, LinkPlaces.Source other, bool onePlugin, Func<(string File, uint Local), (string File, uint Local)>? moved)
    {
        var (p, q) = (from.Decode(x), other.Decode(y));
        if (moved != null) p = moved(p);
        return p.Local == q.Local && (onePlugin && (p.File == from.Name || q.File == other.Name) ? p.File == from.Name && q.File == other.Name : p.File.Equals(q.File, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether two fields hold the same value. A link has the number its own plugin's master list gives it, so
    /// two numbers can be one record, and one number two.</summary>
    /// <param name="low">a link to a record with an ID below 000800 counts too (LinkPlaces.Source.MayBeLink)</param>
    /// <param name="onePlugin">the two are versions of one plugin, so a link to a record of its own is the same one, whatever the files' names</param>
    /// <param name="outside">check, clean and conflict: a link to a record below 000800 counts too, but not into the first master (IsLink)</param>
    /// <param name="small">copy: a link to an ID below 000800 of a full plugin is one too, when that plugin's digits stand in front of it</param>
    internal static bool Same(byte[] a, LinkPlaces.Source from, byte[] b, LinkPlaces.Source other, bool onePlugin = false, Func<(string File, uint Local), (string File, uint Local)>? moved = null,
        bool low = false, bool outside = false, bool small = false)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (i + 4 <= a.Length)
            {
                var (x, y) = (BitConverter.ToUInt32(a, i), BitConverter.ToUInt32(b, i));
                bool one = OneRecord(x, from, y, other, onePlugin, moved);
                if (x != y && one && Link(from, x, small)) { i += 3; continue; }
                if (x == y && !one && (Link(from, x) || Link(other, y))) return false;
            }
            if (a[i] != b[i]) return false;
        }
        return true;

        bool Link(LinkPlaces.Source plugin, uint number, bool small = false) => outside && IsLink(plugin, number) || plugin.MayBeLink(number, low: low, small: small);
    }

    /// <summary>Whether a stored number can be a link. Also one to a record below 000800, when it isn't into the first master: a count or an index is
    /// never that big, and one into the first master would be a small number.</summary>
    static bool IsLink(LinkPlaces.Source plugin, uint number) => plugin.MayBeLink(number)
        || number >> 24 is > 0 and < 0xFD && plugin.Decode(number) is { Local: > 0 and < LinkPlaces.FirstModId } r
            && (r.File != plugin.Name || plugin.OwnFirsts.Contains(LinkPlaces.Source.FirstOf(number))) && plugin.Exists(r.File, r.Local);

    /// <summary>The records that the first link stored as the same number in two plugins means in each, when they aren't the same one.
    /// The number has to be an existing record's in the master version, or a value that is no link would count.</summary>
    /// <param name="listed">the links Mutagen reads in the master version. A number that overlaps one is made of its bytes and the next value's</param>
    /// <param name="listedHere">the links Mutagen reads in the other version</param>
    static (string From, string To)? OtherRecord(byte[] a, LinkPlaces.Source from, byte[] b, LinkPlaces.Source other, Lazy<HashSet<(string, uint)>> listed, Lazy<HashSet<(string, uint)>> listedHere)
    {
        if (a.Length != b.Length) return null;
        for (int i = 0; i + 4 <= a.Length; i++)
        {
            var number = LinkPlaces.U32(a, i);
            if (number != LinkPlaces.U32(b, i)) continue;
            var (p, q) = (from.Decode(number), other.Decode(number));
            if (!p.File.Equals(q.File, StringComparison.OrdinalIgnoreCase) && IsLink(from, number) && !InListed(i) && !Seen(Key(p), Key(q))) return (Shown(p), Shown(q));
        }
        return null;

        bool InListed(int at) => Enumerable.Range(at - 3, 7).Any(s => s != at && s >= 0 && s + 4 <= a.Length
            && from.Decode(LinkPlaces.U32(a, s)) is { Local: >= LinkPlaces.FirstModId } r && listed.Value.Contains(Key(r)));

        // Mutagen's own compare shows this change (find --versions). Never so for an ITM, whose two versions have the same links to Mutagen.
        bool Seen((string, uint) was, (string, uint) now) => listed.Value.Contains(was) && listedHere.Value.Contains(now)
            && (!listedHere.Value.Contains(was) || !listed.Value.Contains(now));

        static (string, uint) Key((string File, uint Local) record) => (record.File.ToUpperInvariant(), record.Local);

        static string Shown((string File, uint Local) record) => $"{record.Local:X6}:{SafeText.OneLine(record.File)}";
    }

    /// <summary>Fields whose links Mutagen reads (VMAD, a navmesh's NVNM) or that have none (ACBS). Text, levels, flags, corners and triangles
    /// in them can look like a FormID.</summary>
    static readonly string[] NoBytesLink = ["VMAD", "ACBS", "NVNM"];

    /// <summary>The links Mutagen reads in a record, and those it gives as numbers and DeepCompare reads as links; none when it can't list them, and then every
    /// number counts.</summary>
    static HashSet<(string, uint)> Listed(IMajorRecordGetter r)
    {
        try { return r.EnumerateFormLinks(iterateNestedRecords: false).Where(l => !l.IsNull).Select(l => l.FormKey).Concat(HiddenCompare.LinksOf(r)).Select(k => (k.ModKey.FileName.String.ToUpperInvariant(), k.ID)).ToHashSet(); }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"itm: the links of {r.FormKey} can't be listed: {SafeText.OneLine(e.Message)}");
            return [];
        }
    }

    /// <summary>A plugin and its open masters, for Find.</summary>
    internal static List<LinkPlaces.Source> Sources(MasterSet masters, Func<Func<string, string>, IReadOnlyCache<IModMasterStyledGetter, ModKey>, LinkPlaces.Source> self)
    {
        string PathOf(string file) => masters.Locate(file) ?? throw new FileNotFoundException($"{SafeText.OneLine(file)} isn't found");
        var styles = masters.ReadParams().MasterFlagsLookup!;
        return masters.LoadOrder.Reverse().Select(m => Source(m.ModKey.FileName.String, PathOf, styles)).Prepend(self(PathOf, styles)).ToList();
    }

    internal static LinkPlaces.Source Source(string name, Func<string, string> pathOf, IReadOnlyCache<IModMasterStyledGetter, ModKey> styles, string? path = null) =>
        new(name, path ?? pathOf(name), SeparatedMasterPackage.Factory(GameRelease.Starfield, new ModPath(ModKey.FromFileName(name), path ?? pathOf(name)), styles), pathOf);

    /// <summary>These plugins of a load order, for Find.</summary>
    internal static List<LinkPlaces.Source> Sources(IReadOnlyList<PluginInfo> plugins, Func<PluginInfo, bool> which)
    {
        var styles = new LoadOrder<IModMasterStyledGetter>(plugins.Select(p => (IModMasterStyledGetter)p.Mod));
        return plugins.Where(which).OrderByDescending(p => p.Index).Select(p => Source(p.FileName, LinkPlaces.Source.PathIn(plugins), styles)).ToList();
    }
}
