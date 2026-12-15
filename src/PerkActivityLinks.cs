using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

/// <summary>The links a perk's activities hold in the ATAV text (0.34.0). An activity's configuration is JSON text whose
/// "Stream" array names forms as decimal FormIDs (Skill_BoostPackTraining 146C2C names BoostpackFuel 024021). Mutagen keeps
/// it as a string, so EnumerateFormLinks and RemapLinks skip it and `find --refs` reads it here. The top byte of an ID picks
/// the plugin's master (a number past the last master is the plugin itself), as in every plugin FormID.</summary>
static class PerkActivityLinks
{
    /// <summary>Every form named in the Stream of an activity of the perk's ranks. masters: the plugin's masters in header order;
    /// self: the plugin the record sits in. Text that isn't JSON, or entries that aren't numbers, are skipped.</summary>
    public static IEnumerable<IFormLinkGetter> Of(IMajorRecordGetter rec, IReadOnlyList<ModKey> masters, ModKey self)
    {
        if (rec is not IPerkGetter perk) yield break;
        foreach (var rank in perk.Ranks)
        {
            foreach (var a in rank.Activities)
            {
                foreach (var id in StreamIds(a.Configuration))
                {
                    int index = (int)(id >> 24);
                    var mod = index < masters.Count ? masters[index] : self;
                    yield return new FormLinkInformation(new FormKey(mod, id & 0x00FFFFFF), typeof(IMajorRecordGetter));
                }
            }
        }
    }

    static List<uint> StreamIds(string? text)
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
