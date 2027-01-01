// A localized plugin keeps its texts in string files (Strings\*.STRINGS, or a Main or Localization BA2). When those aren't there, Mutagen gives no text
// for every one of them, which looks the same as an empty text. Since 0.43.0 conflict, patch, triage's comparison with the game, find --versions and
// check's undoes-official leave the plugin's texts out and say so once (text has said it since 0.28.0).
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

internal static class MissingTexts
{
    /// <summary>The test: texts seen, and not one of them holds anything.</summary>
    internal static bool Missing(int seen, int nonEmpty) => seen > 0 && nonEmpty == 0;

    /// <summary>Whether a plugin's string files weren't found. Reading stops at the first record with a text.</summary>
    internal static bool Of(IStarfieldModGetter mod)
    {
        if ((Convert.ToInt64(mod.ModHeader.Flags) & Flags.Localized) == 0) return false;
        int seen = 0;
        try
        {
            foreach (var rec in mod.EnumerateMajorRecords())
            {
                var (texts, nonEmpty) = Count(rec);
                if (nonEmpty > 0) return false;
                seen += texts;
            }
        }
        // records that can't be read are said elsewhere; the texts before them are enough to go on
        catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"missing texts: {mod.ModKey}: not all records could be read ({e.GetType().Name})"); }
        Log.Write($"missing texts: {mod.ModKey}: {seen} texts, all of them empty");
        return Missing(seen, 0);
    }

    /// <summary>Whether a record of such a plugin has a text, so one that isn't known.</summary>
    internal static bool In(IMajorRecordGetter rec) => Count(rec) is var (seen, nonEmpty) && Missing(seen, nonEmpty);

    static (int Seen, int NonEmpty) Count(IMajorRecordGetter rec)
    {
        int seen = 0, nonEmpty = 0;
        TextCommand.EachText(rec, (_, text) => { seen++; if (!string.IsNullOrEmpty(text.String)) nonEmpty++; });
        return (seen, nonEmpty);
    }

    /// <summary>"string files weren't found", and where they belong.</summary>
    internal static string NotFound(string plugin) =>
        $"its string files weren't found. They belong in Strings\\{Path.GetFileNameWithoutExtension(plugin)}_en.STRINGS (and .DLSTRINGS, .ILSTRINGS) next to the plugin, or in its Main BA2";

    /// <summary>What a compare says of such a plugin.</summary>
    internal static string NotCompared(string plugin) => $"its texts were not compared: it is localized and {NotFound(plugin)}";
}
