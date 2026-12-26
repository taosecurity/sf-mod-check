// The fields a conflict patch would lose (0.36.1). Mutagen doesn't know every field of every record: it reads past one it
// doesn't know (a spell's MDOB, a load screen's NNAM) and never writes it, so the patch, which loads last, would undo it.
// It also reads a reflection field (REFL) over 65,535 bytes as empty, and writes it empty.
// Each plugin's copy that a patched record is made from is written here on its own, as the patch writes it, and its fields
// are counted against the ones in the plugin file. That needs no list of fields. The copies are compared and not the
// finished record, because a change the patch brings back can take a field away on purpose.
// 0.37.0: two fields of a placed object or cell come back changed in part (ItmFields.ReadInPart): Mutagen clears flags 1 and 2
// of a traversal (XTV2) and makes any light layer but 0 a 1 (XLLD). The patch gets the plugin's own values back (PutBack).
using System.Reflection;
using BuildKit;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

static class PatchFields
{
    /// <summary>What patch and copy leave out of a worldspace on purpose (PatchCommand.CopyOf).</summary>
    internal static readonly HashSet<string> NotCopied = ["RNAM", "OFST", "CLSZ"];

    /// <summary>A field of the patch that Mutagen may write with other values than the plugin it comes from.</summary>
    /// <param name="Data">the field as the plugin file has it</param>
    internal sealed record Kept(FormKey FormKey, string Sig, byte[] Data, string Plugin);

    /// <summary>The planned records with a field that can't be written, and why, in the plan's order; and the fields PutBack looks at.</summary>
    /// <param name="own">the plugin's own copy of a record, for a copy of the plan (PatchLinks.Own)</param>
    internal static (List<(FormKey FormKey, string Why)> Lost, List<Kept> Kept) Look(PatchCommand.Plan plan, LoadOrderSetup lo, string dataDir, IReadOnlyList<string> overDirs, Func<IMajorRecordGetter, IMajorRecordGetter> own)
    {
        var inPart = new Dictionary<(IMajorRecordGetter Copy, string Sig), (string Plugin, byte[] Data)>();   // each copy is one object
        var why = new Dictionary<FormKey, List<string>>();
        using var game = new GameData(dataDir, overDirs.Count > 0 ? overDirs : null);
        foreach (var from in plan.Records.SelectMany(r => r.MadeFrom).GroupBy(m => m.Plugin.Index).OrderBy(g => g.Key))
        {
            var plugin = from.First().Plugin;
            var source = new LinkPlaces.Source(plugin, lo, game);
            source.Load(from.Select(m => m.Copy.FormKey).ToList());
            foreach (var (_, copy) in from)
                if (Problem(own(copy), source) is { } text) Add(copy.FormKey, text);
                else
                    foreach (var sig in ItmFields.ReadInPart)
                        if (ItmFields.Of(source.Records[copy.FormKey], sig) is [var data])
                            inPart[(copy, sig)] = (source.Name, data);
        }
        var kept = new List<Kept>();
        foreach (var r in plan.Records.Where(r => !why.ContainsKey(r.FormKey)))
            foreach (var sig in ItmFields.ReadInPart)
            {
                var name = sig == "XTV2" ? nameof(IPlacedObjectGetter.Traversals) : nameof(IPlacedObjectGetter.LightLayerData);
                if (!r.Sources.TryGetValue(name, out var from) || !inPart.TryGetValue((from, sig), out var mine)) continue;
                object? Read(IMajorRecordGetter copy) => copy.GetType().GetProperty(name)!.GetValue(copy);
                // Mutagen sees no difference between these two copies, so nothing chose between them
                var other = r.MadeFrom.FirstOrDefault(m => inPart.TryGetValue((m.Copy, sig), out var o) && ItmFields.PartDiffers(sig, o.Data, mine.Data)
                    && FieldCompare.DeepEq(Read(m.Copy), Read(from), 0)).Plugin;
                if (other is not null)
                    Add(r.FormKey, $"{(sig == "XTV2" ? ItmFields.TraversalFlags : "XLLD light layer")}: {other.FileName} and {mine.Plugin} have different values, and patch can't tell which one to keep");
                else kept.Add(new(r.FormKey, sig, mine.Data, mine.Plugin));
            }
        // 0.38.0: a component Mutagen doesn't know is no field, so nothing above sees that the patch takes it out again when the record is
        // made from no copy that has one. A record that is there only as a parent changes nothing.
        var components = FindCommand.UnknownComponents(lo.Plugins);
        foreach (var r in plan.Records.Where(r => !r.Parent && !why.ContainsKey(r.FormKey)))
            foreach (var p in lo.Plugins.Where(p => p.Mod.ModKey != r.FormKey.ModKey))
                if (components.GetValueOrDefault(p.FileName)?[r.FormKey].ToList() is { Count: > 0 } its)
                    Add(r.FormKey, $"fields {string.Join(", ", its.SelectMany(u => u.Fields).Prepend("BFCB").Append("BFCE").Distinct().Select(f => SafeText.OneLine(f)))} from {p.FileName} can't be written");
        return (plan.Records.Where(r => why.ContainsKey(r.FormKey)).Select(r => (r.FormKey, string.Join("; ", why[r.FormKey]))).ToList(), kept);

        void Add(FormKey key, string text)
        {
            if (!why.TryGetValue(key, out var list)) why[key] = list = new();
            list.Add(text);
        }
    }

    /// <summary>A field as the patch has it, with what Mutagen left out taken from the plugin's own.</summary>
    static byte[] Whole(string sig, byte[] written, byte[] stored)
    {
        if (sig == "XLLD") return stored;
        var whole = written.ToArray();
        int at = 0;
        foreach (var (now, own) in GapCheck.Xtv2Flags(written).Zip(GapCheck.Xtv2Flags(stored)))
        {
            BitConverter.TryWriteBytes(whole.AsSpan(at + 40), (now & 4) | (own & ~4u));
            at += (now & 4) != 0 ? 52 : 56;   // as Xtv2Flags steps
        }
        return whole;
    }

    /// <summary>Gives the finished patch the plugins' own values of these fields back. Its links are right by then, and stay as they are.</summary>
    /// <returns>how many fields were changed</returns>
    internal static int PutBack(string path, IReadOnlyList<Kept> kept, string dataDir, IReadOnlyList<string> overDirs, IReadOnlyList<string> masters)
    {
        if (kept.Count == 0) return 0;
        using var game = new GameData(dataDir, overDirs.Count > 0 ? overDirs : null);
        foreach (var m in masters) game.Open(m);
        var number = LinkPlaces.Numbers(path, game);
        var patch = RawPlugin.Read(path);
        var stored = patch.ByFormId();
        var replace = new Dictionary<uint, BuildKit.RawRecord>();
        int changed = 0;
        foreach (var k in kept)
        {
            var id = number(k.FormKey.ModKey.FileName, k.FormKey.ID)!.Value;
            var record = replace.GetValueOrDefault(id, stored[id]);
            var fields = record.Subrecords();
            var at = fields.FindIndex(f => f.Sig == k.Sig);
            if (!ItmFields.PartDiffers(k.Sig, fields[at].Data, k.Data)) continue;
            fields[at] = (k.Sig, Whole(k.Sig, fields[at].Data, k.Data));
            replace[id] = record.WithSubrecords(fields);
            changed++;
            Log.Write($"patch: {k.FormKey}: {k.Sig} written with {k.Plugin}'s own values");
        }
        if (changed == 0) return 0;
        patch.Splice(replace);
        patch.Write(path);
        return changed;
    }

    static string? Problem(IMajorRecordGetter copy, LinkPlaces.Source source)
    {
        List<string> lost;
        try { lost = NotWritten(copy, source); }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            return $"{source.Name}'s copy of it can't be written ({SafeText.OneLine((e.InnerException ?? e).Message)})";
        }
        return lost.Count == 0 ? null : $"field{(lost.Count == 1 ? "" : "s")} {string.Join(", ", lost.Select(f => SafeText.OneLine(f)))} from {source.Name} can't be written";
    }

    /// <summary>The fields in the plugin file's copy of a record (loaded into source) that Mutagen doesn't know, or reads as
    /// empty: it writes fewer of them than the file has, or fewer that hold data, or it
    /// reads only the front of a traversal list (0.37.1). The patch would lose them, and Mutagen's view of the record lacks them (ItmFields).</summary>
    /// <param name="known">leave out the components Mutagen doesn't know</param>
    internal static List<string> NotWritten(IMajorRecordGetter copy, LinkPlaces.Source source, bool known = false)
    {
        var written = Written(copy, source.Package).ToLookup(f => f.Sig, f => f.Data.Length > 0);
        var stored = source.Records[copy.FormKey];
        return (known ? stored.InUnknown[false] : stored.Fields).GroupBy(f => f.Sig, f => f.Data.Length > 0)
            .Where(f => (written[f.Key].Count() < f.Count() || written[f.Key].Count(full => full) < f.Count(full => full)
                    || f.Key == "XTV2" && !ItmFields.Of(stored, f.Key).All(GapCheck.Xtv2ReadWhole))
                && !(copy is IWorldspaceGetter && NotCopied.Contains(f.Key)))
            .Select(f => f.Key).ToList();
    }

    /// <summary>The fields of a record as Mutagen writes it, with the masters of the plugin it comes from.</summary>
    internal static List<(string Sig, byte[] Data)> Written(IMajorRecordGetter copy, IReadOnlySeparatedMasterPackage package)
    {
        var rec = PatchCommand.CopyOf(copy);
        PatchCommand.ClearChildRecords(rec);
        return Written(rec, package);
    }

    /// <summary>The fields of a record made in memory, as Mutagen writes it with these masters.</summary>
    internal static List<(string Sig, byte[] Data)> Written(IMajorRecord rec, IReadOnlySeparatedMasterPackage package)
    {
        rec.MajorRecordFlagsRaw &= ~(int)BuildKit.RawRecord.Compressed;
        var bundle = new WritingBundle(GameConstants.Starfield) { MasterReferences = package.Raw };
        // Mutagen sets this one itself when it writes a whole plugin; its setter isn't public
        typeof(WritingBundle).GetProperty("SeparatedMasterPackage", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.SetValue(bundle, package);
        using var stream = new MemoryStream();
        using (var writer = new MutagenWriter(stream, bundle, dispose: false)) ((IBinaryItem)rec).WriteToBinary(writer, default);
        var bytes = stream.ToArray();
        return new BuildKit.RawRecord("", 0, 0, bytes[..(24 + BitConverter.ToInt32(bytes, 4))]).Subrecords();   // a parent's empty groups can follow
    }
}
