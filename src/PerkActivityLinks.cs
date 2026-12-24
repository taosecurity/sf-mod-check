using System.Globalization;
using System.Text;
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

    /// <summary>The field that holds an activity's text.</summary>
    internal const string Field = "ATAV";

    internal static List<uint> StreamIds(string? text) => string.IsNullOrWhiteSpace(text) ? [] : Places(Encoding.UTF8.GetBytes(text)).Select(p => p.Number).ToList();

    /// <summary>(0.37.0) Where the field's bytes hold those numbers: each one's first byte and its length as text.</summary>
    internal static List<(int At, int Length, uint Number)> Places(byte[] data)
    {
        var found = new List<(int At, int Length, uint Number)>();
        try
        {
            var json = new Utf8JsonReader(data.AsSpan().TrimEnd((byte)0));
            bool stream = false;
            while (json.Read())
            {
                if (json.CurrentDepth == 1 && json.TokenType == JsonTokenType.PropertyName) stream = json.ValueTextEquals("Stream");
                if (!stream || json.CurrentDepth != 2 || json.TokenType is not (JsonTokenType.String or JsonTokenType.Number)) continue;
                if (uint.TryParse(json.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && (id & 0x00FFFFFF) != 0)
                    found.Add(((int)json.TokenStartIndex + (json.TokenType == JsonTokenType.String ? 1 : 0), json.ValueSpan.Length, id));
            }
            return found;
        }
        catch (JsonException) { return []; }
    }

    /// <summary>The field with another number at one of those places.</summary>
    internal static byte[] With(byte[] data, int at, int length, uint number) =>
        [.. data.AsSpan(0, at), .. Encoding.UTF8.GetBytes(number.ToString(CultureInfo.InvariantCulture)), .. data.AsSpan(at + length)];

    /// <summary>The field with each number as recode gives it.</summary>
    internal static byte[] Recoded(byte[] data, IdRecode recode)
    {
        foreach (var (at, length, number) in Places(data).OrderByDescending(p => p.At))
            if (recode.Recode(number) is { } now && now != number) data = With(data, at, length, now);
        return data;
    }
}
