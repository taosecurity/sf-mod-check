// The fields a conflict patch would lose (0.36.1). Mutagen doesn't know every field of every record: it reads past one it
// doesn't know (a spell's MDOB, a load screen's NNAM) and never writes it, so the patch, which loads last, would undo it.
// It also reads a reflection field (REFL) over 65,535 bytes as empty, and writes it empty.
// Each plugin's copy that a patched record is made from is written here on its own, as the patch writes it, and its fields
// are counted against the ones in the plugin file. That needs no list of fields. The copies are compared and not the
// finished record, because a change the patch brings back can take a field away on purpose.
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
    /// <summary>What a patch leaves out of a worldspace on purpose (PatchCommand.CopyOf).</summary>
    static readonly HashSet<string> NotCopied = ["RNAM", "OFST", "CLSZ"];

    /// <summary>The planned records with a field that can't be written, and why, in the plan's order.</summary>
    internal static List<(FormKey FormKey, string Why)> Lost(PatchCommand.Plan plan, LoadOrderSetup lo, string dataDir, IReadOnlyList<string> overDirs)
    {
        var why = new Dictionary<FormKey, List<string>>();
        using var game = new GameData(dataDir, overDirs.Count > 0 ? overDirs : null);
        foreach (var from in plan.Records.SelectMany(r => r.MadeFrom).GroupBy(m => m.Plugin.Index).OrderBy(g => g.Key))
        {
            var plugin = from.First().Plugin;
            var source = new PatchLinks.Source(plugin, lo, game);
            source.Load(from.Select(m => m.Copy.FormKey).ToList());
            foreach (var (_, copy) in from)
                if (Problem(copy, source) is { } text)
                {
                    if (!why.TryGetValue(copy.FormKey, out var list)) why[copy.FormKey] = list = new();
                    list.Add(text);
                }
        }
        return plan.Records.Where(r => why.ContainsKey(r.FormKey)).Select(r => (r.FormKey, string.Join("; ", why[r.FormKey]))).ToList();
    }

    static string? Problem(IMajorRecordGetter copy, PatchLinks.Source source)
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
    /// empty: it writes fewer of them than the file has, or fewer that hold data. The patch would lose them, and Mutagen's
    /// view of the record lacks them (ItmFields).</summary>
    internal static List<string> NotWritten(IMajorRecordGetter copy, PatchLinks.Source source)
    {
        var written = Written(copy, source.Package).ToLookup(f => f.Sig, f => f.Data.Length > 0);
        return source.Records[copy.FormKey].Fields.GroupBy(f => f.Sig, f => f.Data.Length > 0)
            .Where(f => (written[f.Key].Count() < f.Count() || written[f.Key].Count(full => full) < f.Count(full => full))
                && !(copy is IWorldspaceGetter && NotCopied.Contains(f.Key)))
            .Select(f => f.Key).ToList();
    }

    /// <summary>The fields of a record as Mutagen writes it, with the masters of the plugin it comes from.</summary>
    static List<(string Sig, byte[] Data)> Written(IMajorRecordGetter copy, IReadOnlySeparatedMasterPackage package)
    {
        var rec = PatchCommand.CopyOf(copy);
        PatchCommand.ClearChildRecords(rec);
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
