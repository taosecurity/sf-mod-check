// The part of the ITM test that Mutagen can't do (0.36.1). Mutagen reads past a field it doesn't know (a spell's MDOB, a
// hazard's OPDS), so an override that changes only such a field looked identical to its master version, and clean removed
// it. The fields it doesn't know are found as `patch` finds the ones it can't write (PatchFields.NotWritten) and compared in
// the plugin files. Only those: two plugins can store the same value of a known field in different bytes.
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
    /// <param name="Fields">the fields that differ, with the master's and the plugin's bytes as hex</param>
    internal sealed record Change(Candidate Of, string Why, List<(string Sig, string From, string To)> Fields)
    {
        /// <summary>It couldn't be compared, so it isn't called an ITM.</summary>
        public bool NotCompared => Fields.Count == 0;
    }

    /// <summary>The candidates that differ after all.</summary>
    /// <param name="lastFirst">the plugins with the candidates and their masters, the last to load first</param>
    internal static List<Change> Find(IReadOnlyList<Candidate> candidates, IReadOnlyList<PatchLinks.Source> lastFirst)
    {
        var found = candidates.ToDictionary(c => c, _ => new List<PatchLinks.Source>());   // its master versions, down to a full one
        var selves = new Dictionary<string, PatchLinks.Source>(StringComparer.OrdinalIgnoreCase);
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
                fields = Differs(c, selves[c.Plugin], found[c]);
                if (fields.Count == 0) continue;
                why = $"field{(fields.Count == 1 ? "" : "s")} {string.Join(", ", fields.Select(f => SafeText.OneLine(f.Sig)))} changed";
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { why = $"its stored fields can't be compared ({e.GetType().Name}: {SafeText.OneLine(e.Message)})"; }
            changes.Add(new(c, why, fields));
            Log.Write($"itm: {c.Plugin}: {c.Copy.Registration.ClassType.Name} {SafeText.OneLine(c.Copy.EditorID)} [{c.Copy.FormKey}] is no ITM: {why}");
        }
        return changes;
    }

    static bool IsPartial(PatchLinks.Stored r) => (r.Flags & FieldCompare.PartialFormFlag) != 0;

    static List<(string Sig, string From, string To)> Differs(Candidate c, PatchLinks.Source self, List<PatchLinks.Source> versions)
    {
        var fk = c.Copy.FormKey;
        if (versions.Count == 0) throw new InvalidDataException("no master's file holds a version of it");
        var mine = self.Records[fk];
        var unknown = Unknown(c.Copy, self).Union(Unknown(c.Master, versions[0])).ToHashSet();
        // a partial version leaves fields to the ones before it, which Mutagen's view of the nearest one doesn't show
        if (!IsPartial(mine))
            foreach (var v in versions.Skip(1))
                unknown.UnionWith(v.Records[fk].Fields.Select(f => f.Sig).Where(s => mine.Fields.All(f => f.Sig != s)));
        var changed = new List<(string Sig, string From, string To)>();
        foreach (var sig in unknown)
        {
            var a = Of(mine, sig);
            if (a.Count == 0 && IsPartial(mine)) continue;   // left to the earlier versions
            var from = versions.FirstOrDefault(v => Of(v.Records[fk], sig).Count > 0) ?? versions[^1];
            var b = Of(from.Records[fk], sig);
            if (a.Count != b.Count || !a.Zip(b).All(p => Same(p.First, self, p.Second, from))) changed.Add((sig, Hex(b), Hex(a)));
        }
        return changed;
    }

    static string Hex(List<byte[]> fields) => fields.Count == 0 ? "null" : string.Join(" ", fields.Select(Convert.ToHexString));

    static List<byte[]> Of(PatchLinks.Stored r, string sig) => r.Fields.Where(f => f.Sig == sig).Select(f => f.Data).ToList();

    /// <summary>The fields Mutagen doesn't know; every field when it can't write the record.</summary>
    static List<string> Unknown(IMajorRecordGetter copy, PatchLinks.Source source)
    {
        try { return PatchFields.NotWritten(copy, source); }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"itm: {source.Name}'s copy of {copy.FormKey} can't be written, so all its fields are compared as stored ({SafeText.OneLine((e.InnerException ?? e).Message)})");
            return source.Records[copy.FormKey].Fields.Select(f => f.Sig).Distinct().ToList();
        }
    }

    /// <summary>Whether two fields hold the same value. A link has the number its own plugin's master list gives it, so
    /// two numbers can be one record, and one number two.</summary>
    static bool Same(byte[] a, PatchLinks.Source from, byte[] b, PatchLinks.Source other)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (i + 4 <= a.Length)
            {
                var (x, y) = (BitConverter.ToUInt32(a, i), BitConverter.ToUInt32(b, i));
                var (p, q) = (from.Decode(x), other.Decode(y));
                bool one = p.Local == q.Local && p.File.Equals(q.File, StringComparison.OrdinalIgnoreCase);
                if (x != y && one && from.MayBeLink(x)) { i += 3; continue; }
                if (x == y && !one && (from.MayBeLink(x) || other.MayBeLink(y))) return false;
            }
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    /// <summary>A plugin and its open masters, for Find.</summary>
    internal static List<PatchLinks.Source> Sources(MasterSet masters, Func<Func<string, string>, IReadOnlyCache<IModMasterStyledGetter, ModKey>, PatchLinks.Source> self)
    {
        string PathOf(string file) => masters.Locate(file) ?? throw new FileNotFoundException($"{SafeText.OneLine(file)} isn't found");
        var styles = masters.ReadParams().MasterFlagsLookup!;
        return masters.LoadOrder.Reverse().Select(m => Source(m.ModKey.FileName.String, PathOf, styles)).Prepend(self(PathOf, styles)).ToList();
    }

    internal static PatchLinks.Source Source(string name, Func<string, string> pathOf, IReadOnlyCache<IModMasterStyledGetter, ModKey> styles, string? path = null) =>
        new(name, path ?? pathOf(name), SeparatedMasterPackage.Factory(GameRelease.Starfield, new ModPath(ModKey.FromFileName(name), path ?? pathOf(name)), styles), pathOf);

    /// <summary>These plugins of a load order, for Find.</summary>
    internal static List<PatchLinks.Source> Sources(IReadOnlyList<PluginInfo> plugins, Func<PluginInfo, bool> which)
    {
        var styles = new LoadOrder<IModMasterStyledGetter>(plugins.Select(p => (IModMasterStyledGetter)p.Mod));
        return plugins.Where(which).OrderByDescending(p => p.Index).Select(p => Source(p.FileName, PatchLinks.Source.PathIn(plugins), styles)).ToList();
    }
}
