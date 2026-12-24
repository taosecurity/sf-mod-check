// The links in a conflict patch that Mutagen doesn't list (0.36.1). Mutagen writes a record's links with the patch's own
// master numbers, but only the links it knows: one it keeps as plain bytes, such as a placed object's Ship Arrival target
// (XSAD), kept the number it had in the plugin it was copied from, and in the patch that number can be another plugin's.
// BuildKit's RecordCopy has the list of those fields and nothing here repeats it. For each plugin whose numbers change in
// the patch, its records are put into a small plugin of the same name and masters, and written again under the patch's
// master list twice: by RecordCopy (every link right) and by Mutagen alone (as in the patch). Where the two differ, the
// patch gets RecordCopy's bytes. A field that can't be matched or renumbered is refused, never written as it is.
using BuildKit;
using Mutagen.Bethesda.Plugins;
using SfModCheck.Conflict;
using static SfModCheck.LinkPlaces;

namespace SfModCheck;

static class PatchLinks
{
    /// <param name="Refused">records with a link that can't be renumbered, and why</param>
    /// <param name="MoreMasters">plugins such a link points into that aren't masters of the patch yet</param>
    /// <param name="Renumbered">fields changed in the file (0 when a record is refused or a master is missing: the file is then as it was)</param>
    internal sealed record Outcome(List<(FormKey FormKey, string Why)> Refused, HashSet<string> MoreMasters, int Renumbered);

    /// <summary>A link whose number differs in the patch: its place in the field, its number in the plugin, and the file it points into.</summary>
    readonly record struct Moved(int At, uint Old, string? File);

    /// <summary>One field of one plugin's copy of a record. Written: as Mutagen writes it into the patch (null when that isn't
    /// known). Right: as it must be there (null when it can't be made). Moved: the links Mutagen left as they were.</summary>
    sealed record Field(string Plugin, string Sig, byte[]? Written, byte[]? Right, List<Moved> Moved);

    internal static Outcome Fix(string path, IReadOnlyList<PatchCommand.PatchRecord> records, LoadOrderSetup lo, string dataDir,
        IReadOnlyList<string> overDirs, IReadOnlyList<string> masters, string work)
    {
        using var game = new GameData(dataDir, overDirs.Count > 0 ? overDirs : null);
        foreach (var m in masters) game.Open(m);
        var plugins = records.SelectMany(r => r.Plugins).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(n => lo.Plugins.First(p => p.FileName.Equals(n, StringComparison.OrdinalIgnoreCase))).OrderBy(p => p.Index).ToList();
        var inPatch = Numbers(path, game);
        var held = new Dictionary<FormKey, List<Field>>();
        void Hold(FormKey k, IEnumerable<Field> fields)
        {
            if (!held.TryGetValue(k, out var list)) held[k] = list = new();
            list.AddRange(fields);
        }
        List<FormKey> Of(string plugin, IEnumerable<PatchCommand.PatchRecord> of) =>
            of.Where(r => r.Plugins.Contains(plugin, StringComparer.OrdinalIgnoreCase)).Select(r => r.FormKey).ToList();
        // a copy that can't be read is one the patch takes nothing from: PatchFields refused the records made from such a copy
        static void Load(Source source, List<FormKey> keys)
        {
            source.Load(keys);
            foreach (var k in keys.Where(source.Records.ContainsKey))
                try { _ = source.Records[k].Fields; }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    source.Records.Remove(k);
                    Log.Write($"patch: {source.Name}'s copy of {k} can't be read, so its links aren't checked: {SafeText.OneLine(e.Message)}");
                }
        }

        var unmoved = new List<Source>();
        foreach (var p in plugins)
        {
            var source = new Source(p, lo, game);
            Load(source, Of(source.Name, records));
            // a link in the full form to a record of a light or medium plugin's own is always another number in the patch, and so is the place
            // such a plugin has in its own lines' voice file numbers
            if (!source.MovesIn(inPatch) && !source.Records.Values.Any(r => source.InFullForm(r).Count > 0 || source.OwnVoice(r))) { source.Records.Clear(); unmoved.Add(source); continue; }
            var order = masters.Concat(source.Masters.Where(m => !masters.Contains(m, StringComparer.OrdinalIgnoreCase))).ToList();
            foreach (var m in order) game.Open(m);
            Log.Write($"patch: checking the links of {source.Records.Count} record(s) from {source.Name}, whose numbers change in the patch");
            foreach (var (k, fields) in new Reference(source, game, order, Path.Combine(work, "links")).Fields()) Hold(k, fields);
        }
        var need = held.Where(h => h.Value.Any(f => f.Moved.Count > 0)).Select(h => h.Key).ToHashSet();
        var outcome = new Outcome(new(), new(StringComparer.OrdinalIgnoreCase), 0);
        if (need.Count == 0) return outcome;
        // the copies whose numbers stay the same: a field of the patch can be theirs
        foreach (var source in unmoved)
        {
            Load(source, Of(source.Name, records.Where(r => need.Contains(r.FormKey))));
            foreach (var (k, r) in source.Records) Hold(k, r.Fields.Select(f => new Field(source.Name, f.Sig, f.Data, f.Data, [])));
        }

        var patch = RawPlugin.Read(path);
        var stored = patch.ByFormId();
        var replace = new Dictionary<uint, BuildKit.RawRecord>();
        int renumbered = 0;
        foreach (var r in records.Where(r => need.Contains(r.FormKey)))
        {
            var id = inPatch(r.FormKey.ModKey.FileName, r.FormKey.ID)!.Value;
            var fields = stored[id].Subrecords();
            int changed = 0;
            var into = new List<string>();   // the plugins its renumbered links point into; they count only if the record stays
            for (int i = 0; i < fields.Count; i++)
            {
                var (sig, data) = fields[i];
                var same = held[r.FormKey].Where(f => f.Sig == sig).ToList();
                var moved = same.Where(f => f.Moved.Count > 0).ToList();
                if (moved.Count == 0) continue;
                var from = same.Where(f => f.Written is { } w && w.AsSpan().SequenceEqual(data)).ToList();
                // a field merged from several copies equals none of them: it is wrong only if such a link is in it
                var bad = from.Count == 0 ? moved.FirstOrDefault(f => f.Moved.Any(m => Holds(data, m.Old)))
                    : from.FirstOrDefault(f => f.Right is null)
                      ?? (from.All(f => f.Right.AsSpan().SequenceEqual(from[0].Right)) ? null : from.Last(f => f.Moved.Count > 0));
                if (bad is not null)
                {
                    outcome.Refused.Add((r.FormKey, $"it has a link in a field that can't be renumbered: {SafeText.OneLine(sig)}, {bad.Plugin}"));
                    changed = 0;
                    break;
                }
                if (from.Count == 0 || from[0].Right.AsSpan().SequenceEqual(data)) continue;
                into.AddRange(from.SelectMany(f => f.Moved).Select(m => m.File).OfType<string>().Where(f => !masters.Contains(f, StringComparer.OrdinalIgnoreCase)));
                fields[i] = (sig, from[0].Right!);
                changed++;
                Log.Write($"patch: {r.RecordType} {r.FormKey}: {SafeText.OneLine(sig)} from {from[^1].Plugin}: {from.Max(f => f.Moved.Count)} link(s) renumbered for the patch's masters");
            }
            if (changed == 0) continue;
            outcome.MoreMasters.UnionWith(into);
            replace[id] = stored[id].WithSubrecords(fields);
            renumbered += changed;
        }
        if (outcome.Refused.Count > 0 || outcome.MoreMasters.Count > 0) return outcome;
        if (replace.Count > 0)
        {
            patch.Splice(replace);
            patch.Write(path);
        }
        return outcome with { Renumbered = renumbered };
    }

    static bool Holds(byte[] data, uint number)
    {
        for (int s = 0; s + 4 <= data.Length; s++) if (U32(data, s) == number) return true;
        return false;
    }

    /// <summary>The records of one plugin, written under the patch's master list by RecordCopy and by Mutagen alone, compared.</summary>
    sealed class Reference(Source source, GameData game, List<string> order, string work)
    {
        public IEnumerable<(FormKey Key, List<Field> Fields)> Fields()
        {
            var written = new Rewritten(source, game, order, work, "patch", withLinks: false);
            var found = written.Run();
            if (found.Count == 0) yield break;
            // the patch has the same numbers, but for the masters added at the end
            var numbers = written.Numbering();
            Log.Write($"patch: {source.Name}: written both ways, comparing");
            foreach (var (k, both) in found)
                yield return (k, source.Records[k].Fields.Select((f, i) =>
                    // Mutagen reads these two of a navmesh number by number, so it knows every link in them; the rest is
                    // corners and triangles, and many of those look like a FormID
                    source.Records[k].Sig == "NAVM" && f.Sig is "NVNM" or "MNAM" ? new Field(source.Name, f.Sig, null, null, [])
                    : Compare(source.Records[k].Sig, f.Sig, f.Data, both.Mutagens, both.Right?[i].Data, both.Unsure, numbers)).ToList());
        }
        /// <summary>Which links of a field Mutagen left as they were, and the field as it must be.</summary>
        Field Compare(string record, string sig, byte[] data, List<(string Sig, byte[] Data)>? mutagens, byte[]? right, HashSet<uint> unsure, Func<string, uint, uint?> numbers)
        {
            var written = mutagens?.Where(m => m.Sig == sig).Select(m => m.Data).ToList();
            if (written is { Count: 0 }) return new(source.Name, sig, null, right, []);   // Mutagen can't write it, so the patch has none
            if (right is not null && HiddenNumbers.Links(record, sig, data) is { } links)
            {
                // Mutagen can miss its links and change its counts
                var its = written?.FirstOrDefault(w => w.Length == data.Length);
                var others = Enumerable.Range(0, data.Length / 4).Select(i => i * 4).Where(p => links.All(at => Math.Abs(at - p) >= 4));
                return new(source.Name, sig, its, right, links.Concat(others).Where(p => U32(its ?? data, p) != U32(right, p))
                    .Select(p => new Moved(p, U32(its ?? data, p), links.Contains(p) ? source.Decode(U32(data, p)).File : null)).ToList());
            }
            // the windows that overlap a voice file number, which isn't a FormID, are looked at by themselves
            bool voiced = HiddenNumbers.HasVoice(record, sig, data);
            bool InVoice(int s) => voiced && s is > HiddenNumbers.VoiceAt - 4 and < HiddenNumbers.VoiceAt + 4;
            var voice = !voiced || HiddenNumbers.VoiceOf(U32(data, HiddenNumbers.VoiceAt), source.Ids) is not { } from ? null
                : numbers(from, 0) is { } first && HiddenNumbers.Voice(U32(data, HiddenNumbers.VoiceAt), first) == U32(data, HiddenNumbers.VoiceAt) ? null
                : (Moved?)new Moved(HiddenNumbers.VoiceAt, U32(data, HiddenNumbers.VoiceAt), from);
            if (right is not null)
            {
                if (right.AsSpan().SequenceEqual(data)) return new(source.Name, sig, data, data, []);
                if (written?.Any(w => w.AsSpan().SequenceEqual(right)) == true) return new(source.Name, sig, right, right, []);
                var moved = Differences(data, right, numbers, InVoice);
                if (voice is { } placed) moved.Add(placed);
                var mine = written?.FirstOrDefault(w => w.Length == data.Length && SameBut(w, data, moved)
                    && moved.All(m => U32(w, m.At) == m.Old || U32(w, m.At) == U32(right, m.At)));
                return new(source.Name, sig, mine, right, mine is null ? moved : moved.Where(m => U32(mine, m.At) == m.Old).ToList());
            }
            // RecordCopy can't say which numbers are links: one of a record that exists, that Mutagen left as it was, may be one
            var suspects = new List<Moved>();
            for (int s = 0; s + 4 <= data.Length; s++)
            {
                if (InVoice(s)) continue;
                var number = U32(data, s);
                var (file, local) = source.Decode(number);
                if (numbers(file, local) != number && (source.MayBeLink(number) || unsure.Contains(number))) suspects.Add(new(s, number, file));
            }
            if (voice is { } unplaced) suspects.Add(unplaced);
            if (suspects.Count == 0) return new(source.Name, sig, null, null, []);
            var kept = written?.FirstOrDefault(w => w.Length == data.Length && SameBut(w, data, suspects));
            return new(source.Name, sig, kept, null, kept is null ? suspects : suspects.Where(m => U32(kept, m.At) == m.Old).ToList());
        }

        List<Moved> Differences(byte[] data, byte[] right, Func<string, uint, uint?> numbers, Func<int, bool> skip)
        {
            var moved = new List<Moved>();
            for (int s = 0; s + 4 <= data.Length; s++)
            {
                if (skip(s) || U32(data, s) == U32(right, s)) continue;
                var (file, local) = source.Decode(U32(data, s));
                if (numbers(file, local) == U32(right, s)) moved.Add(new(s, U32(data, s), file));
            }
            return moved;
        }

        static bool SameBut(byte[] a, byte[] b, List<Moved> places)
        {
            var linked = new bool[a.Length];   // a location's lists have tens of thousands of links
            foreach (var m in places) linked.AsSpan(m.At, 4).Fill(true);
            for (int k = 0; k < a.Length; k++)
                if (a[k] != b[k] && !linked[k]) return false;
            return true;
        }
    }
}
