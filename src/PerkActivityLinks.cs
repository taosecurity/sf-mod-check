using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>The links a perk's activities hold in the ATAV text (0.34.0). An activity's configuration is JSON text whose
/// "Stream" array names forms as decimal FormIDs (Skill_BoostPackTraining 146C2C names BoostpackFuel 024021). Mutagen keeps
/// it as a string, so EnumerateFormLinks and RemapLinks skip it and `find --refs` reads it here. An ID is decoded as every
/// plugin FormID is (IdMap: a master list per style, full, medium FD and light FE; an index past the end of its list is
/// the plugin itself). B11 (code-review round 1): the top byte was read as an index into the whole master list, so with a
/// light or medium master the links named the wrong file.</summary>
static class PerkActivityLinks
{
    /// <summary>Every form named in the Stream of an activity of the perk's ranks. ids: the plugin's masters and their styles
    /// (the plugin the record sits in is ids.Self). Text that isn't JSON, or entries that aren't numbers, are skipped.</summary>
    public static IEnumerable<IFormLinkGetter> Of(IMajorRecordGetter rec, IdMap ids)
    {
        foreach (var id in Stored(rec))
        {
            var d = ids.DecodeAsRead(id);
            var style = d.File.Equals(ids.Self, StringComparison.OrdinalIgnoreCase) ? ids.SelfStyle : d.Written;
            yield return new FormLinkInformation(new FormKey(ModKey.FromFileName(d.File), IdMap.Mask(d.Local, style)), typeof(IMajorRecordGetter));
        }
    }

    /// <summary>The Stream IDs of every activity of the perk's ranks as stored (not decoded); none for other records.</summary>
    public static IEnumerable<uint> Stored(IMajorRecordGetter rec)
    {
        if (rec is not IPerkGetter perk) yield break;
        // a rank with no activities has no list (null) in a real plugin (code-review round 5's rerun)
        foreach (var rank in perk.Ranks ?? [])
            foreach (var a in rank.Activities ?? [])
                foreach (var id in StreamIds(a.Configuration))
                    yield return id;
    }

    /// <summary>The IdMap for a plugin of the load order: its masters in header order with each one's style, read from the
    /// loaded plugins (a master not loaded counts as full).</summary>
    public static IdMap IdsFor(PluginInfo p, IReadOnlyDictionary<string, Style> styles) =>
        new(p.FileName, StyleOf(p.Mod), p.Mod.ModHeader.MasterReferences.Select(m => m.Master.FileName.String)
            .Select(n => (n, styles.TryGetValue(n, out var s) ? s : Style.Full)));

    public static Style StyleOf(IStarfieldModGetter mod)
    {
        var f = (uint)Convert.ToInt64(mod.ModHeader.Flags);
        return (f & Flags.Light) != 0 ? Style.Light : (f & Flags.Medium) != 0 ? Style.Medium : Style.Full;
    }

    internal static List<uint> StreamIds(string? text)
    {
        var ids = new List<uint>();
        if (string.IsNullOrWhiteSpace(text)) return ids;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("Stream", out var stream)
                || stream.ValueKind != JsonValueKind.Array) return ids;
            foreach (var e in stream.EnumerateArray())
            {
                uint id = 0;
                bool ok = e.ValueKind == JsonValueKind.String ? uint.TryParse(e.GetString(), out id)
                        : e.ValueKind == JsonValueKind.Number && e.TryGetUInt32(out id);
                if (ok && (id & 0x00FFFFFF) != 0) ids.Add(id);
            }
        }
        catch (JsonException) { }
        return ids;
    }
}
