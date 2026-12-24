// sf-mod-check find --versions --real-only (M15): hides the changes in a --versions report that change nothing in the
// game, and counts what it hid. It works on RecordVersions.Compare's result and the copies that made it. What it hides:
//   order        the same entries in another order, only in the lists PairDiff.Unordered names. Any other list whose
//                order changed (conditions, packages, stages, form lists, leveled entries ...) stays in the report.
//   padding      only Mutagen's padding members differ
//   translation  the same English text, with the other languages dropped or added
//   empty        a text that reads as empty in both copies. Only when the copy's plugin stores its own texts: in a localized
//                plugin a text its strings file lacks also reads as empty, and that is a fault worth seeing
//   repeated     a condition parameter's number, on a line beside the line that shows the same change as a link
// A copy's changes past TriageDetail's limit were never listed, so they can't be sorted, and the report says so.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One copy with only its real changes (Info), and the changes that were hidden, each with its reason.</summary>
public sealed record RealVersion(VersionInfo Info, List<(string Reason, VersionChange Change)> Hidden)
{
    public int Count(string reason) => Hidden.Count(h => h.Reason == reason);
}

public static class RealChanges
{
    public const string Order = "order", Padding = "padding", Translation = "translation", Empty = "empty", Repeated = "repeated";
    static readonly (string Reason, string Text)[] Reasons =
        [(Order, "order only"), (Padding, "padding only"), (Translation, "translations only"), (Empty, "with no text on either side"), (Repeated, "repeating another line")];

    /// <summary>copies: the list RecordVersions.Compare was given (an NPC's factions are compared again as a set).</summary>
    public static List<RealVersion> Apply(IEnumerable<VersionInfo> versions, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies) => versions.Select(v =>
    {
        var hidden = new List<(string, VersionChange)>();
        var kept = new List<VersionChange>();
        bool localized = copies.Find(c => c.Plugin.FileName.Equals(v.Plugin, StringComparison.OrdinalIgnoreCase)).Plugin is not { } own
                         || (Convert.ToInt64(own.Mod.ModHeader.Flags) & Flags.Localized) != 0;
        var links = v.Changes.Where(c => c.Path.EndsWith(".Link", StringComparison.Ordinal)).GroupBy(c => c.Path).ToDictionary(g => g.Key, g => g.First());
        foreach (var c in v.Changes)
        {
            var why = c.Kind switch
            {
                TriageDetail.Reordered or TriageDetail.Moved => IsUnordered(c.Path) ? Order : null,
                TriageDetail.TranslationsDropped or TriageDetail.TranslationsAdded => Translation,
                _ when c.After.EndsWith(TriageDetail.PaddingOnly, StringComparison.Ordinal) => Padding,
                TriageDetail.Changed when !localized && c.Before == "\"\"" && c.After == "\"\"" => Empty,
                _ when RepeatsLink(c, links) => Repeated,
                _ => null,
            };
            if (why != null) hidden.Add((why, c)); else kept.Add(c);
        }
        if (v.NotShown == 0) kept = Factions(Sets(kept, hidden), hidden, v.Plugin, copies);
        return new RealVersion(new VersionInfo
        {
            Plugin = v.Plugin, Index = v.Index, Winner = v.Winner, Partial = v.Partial, Role = v.Role, BuiltOn = v.BuiltOn, NoChanges = v.NoChanges,
            Changes = kept, NotShown = v.NotShown, Unreadable = v.Unreadable, MissingMasters = v.MissingMasters,
        }, hidden);
    }).ToList();

    static readonly Regex Place = new(@"\[\d+\]\z", RegexOptions.CultureInvariant);

    /// <summary>Whether a path names one of the lists PairDiff.Unordered names.</summary>
    static bool IsUnordered(string path)
    {
        var last = path[(path.LastIndexOf('.') + 1)..];
        bool script = path.StartsWith("VirtualMachineAdapter.", StringComparison.Ordinal);
        return last is "Keywords" or "Factions"
            || script && last is "Scripts" or "Properties"
            || script && last == "Members" && path.Contains(".Structs[", StringComparison.Ordinal);
    }

    /// <summary>A condition parameter holds a link and the same record's number. When both changed, the number's line says
    /// nothing the link's line doesn't, as long as each number is its link's own.</summary>
    static bool RepeatsLink(VersionChange c, Dictionary<string, VersionChange> links)
    {
        if (c.Kind != TriageDetail.Changed || !c.Path.EndsWith(".Index", StringComparison.Ordinal)) return false;
        return links.TryGetValue(c.Path[..^".Index".Length] + ".Link", out var l) && Same(c.Before, l.Before) && Same(c.After, l.After);

        static bool Same(string number, string link) =>
            uint.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            && link.Length > 7 && link[6] == ':' && uint.TryParse(link.AsSpan(0, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)
            && ((n & 0xFFFFFF) == id || (n & 0xFFFF) == id || (n & 0xFFF) == id);
    }

    /// <summary>--versions compares two lists of one length place by place, so one keyword swapped for another at the
    /// front can read as every later keyword changed. In a list without an order the entries both copies have are taken
    /// out (order), and what is left was removed or added.</summary>
    static List<VersionChange> Sets(List<VersionChange> changes, List<(string, VersionChange)> hidden)
    {
        var result = new List<VersionChange>();
        foreach (var g in changes.GroupBy(c => c.Kind == TriageDetail.Changed && Place.Match(c.Path) is { Success: true } m && IsUnordered(c.Path[..m.Index])
                                               ? c.Path[..m.Index] : null))
        {
            if (g.Key == null) { result.AddRange(g); continue; }
            var after = g.Select(c => c.After).ToList();
            var removed = g.Where(c => !after.Remove(c.Before)).ToList();
            var before = g.Select(c => c.Before).ToList();
            var added = g.Where(c => !before.Remove(c.After)).ToList();
            result.AddRange(removed.Select(c => c with { Kind = TriageDetail.Removed, After = TriageDetail.Show(null) }));
            result.AddRange(added.Select(c => c with { Kind = TriageDetail.Added, Before = TriageDetail.Show(null) }));
            hidden.AddRange(g.Where(c => !removed.Contains(c) && !added.Contains(c)).Select(c => (Order, c)));
        }
        return result;
    }

    /// <summary>The same for an NPC's factions, whose entries hold a faction and a rank: --versions names only the part that
    /// changed at each place, so the two lists are read again and compared as sets.</summary>
    static List<VersionChange> Factions(List<VersionChange> changes, List<(string, VersionChange)> hidden, string plugin, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies)
    {
        var lines = changes.Where(c => c.Kind == TriageDetail.Changed && c.Path.StartsWith("Factions[", StringComparison.Ordinal) && c.Path.Contains("].", StringComparison.Ordinal)).ToList();
        if (lines.Count == 0 || Of(lines[0].Base) is not { } before || Of(plugin) is not { } after) return changes;
        var removed = before.ToList();
        var added = after.Where(x => !removed.Remove(x)).ToList();
        var first = changes.IndexOf(lines[0]);
        var result = changes.Except(lines).ToList();
        result.InsertRange(Math.Min(first, result.Count), removed.Select(x => new VersionChange("Factions", "Factions", TriageDetail.Removed, x, TriageDetail.Show(null), lines[0].Base))
            .Concat(added.Select(x => new VersionChange("Factions", "Factions", TriageDetail.Added, TriageDetail.Show(null), x, lines[0].Base))));
        // a place whose old entry wasn't removed and whose new one wasn't added only holds entries that moved
        hidden.AddRange(lines.Where(c => int.TryParse(c.Path["Factions[".Length..c.Path.IndexOf(']')], out var n) && n < before.Count && n < after.Count
                                         && !removed.Contains(before[n]) && !added.Contains(after[n])).Select(c => (Order, c)));
        return result;

        List<string>? Of(string name) => copies.Where(c => c.Plugin.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(c => c.Rec).FirstOrDefault()
            is INpcGetter { Factions: { } l } ? l.Select(f => $"{f.Faction.FormKey} rank {f.Rank}").ToList() : null;
    }

    /// <summary>"3 changes hidden: 2 translations only, 1 order only", or null when nothing was hidden.</summary>
    public static string? HiddenText(IReadOnlyCollection<RealVersion> versions)
    {
        int n = versions.Sum(v => v.Hidden.Count);
        return n == 0 ? null : $"{n:N0} change{(n == 1 ? "" : "s")} hidden: " +
            string.Join(", ", Reasons.Select(r => (r.Text, N: versions.Sum(v => v.Count(r.Reason)))).Where(x => x.N > 0).Select(x => $"{x.N:N0} {x.Text}"));
    }

    /// <summary>RecordVersions.Lines for the real changes, with a line under each copy for what was hidden.</summary>
    internal static List<string> Lines(List<RealVersion> versions, bool typesDiffer, string definer, bool definerLoaded, string? pluginMode, CutShort? cut = null)
    {
        var o = new List<string>();
        int at = -1;
        void Close()
        {
            if (at < 0) return;
            var v = versions[at];
            if (HiddenText([v]) is { } h) o.Add($"         ({h})");
            if (v.Info.NotShown > 0) o.Add("         (the changes not shown weren't looked at, so real ones and others may be among them)");
        }
        foreach (var line in RecordVersions.Lines(versions.Select(v => v.Info).ToList(), typesDiffer, definer, definerLoaded, pluginMode, cut))
        {
            // a copy's own line is "    <number>. ..."; the lines under it are indented further
            if (at + 1 < versions.Count && line.StartsWith($"    {at + 2}. ", StringComparison.Ordinal)) { Close(); at++; }
            const string none = "no changes it could compare";
            o.Add(at >= 0 && versions[at].Hidden.Count > 0 && line.EndsWith(none, StringComparison.Ordinal)
                ? line[..^none.Length] + (versions[at].Info.Unreadable.Count > 0 ? "no real changes it could compare" : "no real changes") : line);
        }
        Close();
        return o;
    }

    /// <summary>RecordVersions.Json for the real changes; each copy also says how many were hidden, and which.</summary>
    internal static JsonArray Json(List<RealVersion> versions, bool typesDiffer, CutShort? cut = null)
    {
        var a = RecordVersions.Json(versions.Select(v => v.Info).ToList(), typesDiffer, cut);
        for (int i = 0; i < versions.Count; i++)
        {
            var h = new JsonObject();
            foreach (var (reason, _) in Reasons) h[reason] = versions[i].Count(reason);
            h["paths"] = new JsonArray(versions[i].Hidden.Select(x => (JsonNode)x.Change.Path).ToArray());
            a[i]!["hidden"] = h;
        }
        return a;
    }
}
