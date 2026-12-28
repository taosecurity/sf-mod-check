// `sf-mod-check clean` (0.34.0), plan step B5: the reported-only items 8 and 10 (item 9, accidental edits, is filled by
// fix 7's scan in Clean.RemoveNoise as NoiseFix.Moved) and the opt-in recommendations. Design: NOTES.md
// "## 0.34.0 (unreleased): clean (2026-12-14)" > "(e) The CLI" > "Report model" (givesBack, lightSlot, recommended),
// and "Choices made overnight" (the "B5" lines).
//   8. What cleaning gives back: with a load order (--plugins or --mo2), each removed record the plugin was the last
//      to override, where an earlier mod that isn't one of its masters had changed it: that mod's change wins again.
//      Records outside cells go through ConflictAnalyzer's lost-change logic (field by field); records in cells and
//      deleted records through a raw walk of the load order, as triage does (TriagePlugins.CellBound).
//  10. The light-slot chance: a full plugin whose own records all sit in 000800 to 000FFF can be made light with
//      `edit --set-light`; one with 2,048 own records or fewer outside that range needs compacting first.
using Mutagen.Bethesda.Plugins;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>Report 8, one record: a record the run removed (Removed: "ITM", "near-ITM" or "restored"), and the earlier
/// mod in the load order whose version or change wins again now (Plugin). Fields names the fields that mod changed
/// and the plugin was undoing (records outside cells; empty for the raw comparison). Note says more, for example when
/// that mod deletes the record.</summary>
public sealed record CleanGiveBack(string Sig, string FormKey, string? EditorId, string Removed, string Plugin, List<string> Fields, string? Note);

/// <summary>Report 8 for one plugin: the load order it was worked out in, whether the plugin is active there, what
/// cleaning gives back, how many removed records a later plugin overrides anyway (no change in game), and why it
/// couldn't be worked out (Problem), if so.</summary>
public sealed class GivesBackReport
{
    public string? LoadOrder { get; set; }
    public bool Active { get; set; }
    public List<CleanGiveBack> Items { get; } = [];
    public int LaterWins { get; set; }
    public string? Problem { get; set; }
}

/// <summary>Report 10. Verdict: "set-light" (every own record is in 000800 to 000FFF, so `edit --set-light` makes it
/// light), "compact" (it would fit, but some own IDs are outside that range), "too many" (more own records than a
/// light plugin holds), "light" or "medium" (it uses no full slot already).</summary>
public sealed record LightSlot(string Verdict, int OwnRecords, int Outside, string? FirstOutside)
{
    /// <summary>Some own records are below 000800, where `edit --compact` refuses.</summary>
    public bool Low { get; init; }

    /// <summary>The most own records a light plugin can hold with `edit --set-light`'s range, 000800 to 000FFF.</summary>
    public const int Capacity = 0x800;

    public string Text => Verdict switch
    {
        "set-light" => $"this plugin could be light: its {OwnRecords} own record{(OwnRecords == 1 ? "" : "s")} all have IDs in 000800 to 000FFF, so `sf-mod-check edit <cleaned plugin> --out <new file> --set-light` frees a full plugin slot. A plugin that has this one as a master must then be saved again in the Creation Kit.",
        "compact" => $"this plugin could be light, but compacting is needed first: {Outside} of its {OwnRecords} own records have IDs outside 000800 to 000FFF (the first is {FirstOutside}). {(Low ? "sf-mod-check can't compact this plugin yet, because some are below 000800 and `edit --compact` doesn't take those. In the Creation Kit: File > Compact Active File Form IDs for..." : "`sf-mod-check edit <cleaned plugin> --out <new file> --compact light --set-light` does both.")} Saves and plugins that use the old IDs lose those records, so it suits a mod that isn't in use yet.",
        "too many" => $"this plugin can't be light: it has {OwnRecords.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} own records, and a light plugin holds up to {Capacity.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}.",
        "light" => "already a light plugin.",
        _ => "a medium plugin: it uses no full plugin slot already.",
    };
}

/// <summary>An opt-in fix the run recommends for this plugin: the option, how many records it would change, and why
/// (or, for an option it doesn't recommend, why not).</summary>
public sealed record CleanRecommend(string Option, int Count, bool Recommended, string Why);

public static class CleanReports
{
    /// <summary>Report 10, on the cleaned bytes (cleaning never adds or removes the plugin's own records). Own records
    /// are found as `edit --set-light` finds them: the stored ID decodes to the plugin itself, one past the end of the
    /// master list included (DecodeAsRead, 0.36.0), which needs the masters' styles (styleOf; Starfield numbers full,
    /// medium and light masters apart).</summary>
    public static LightSlot JudgeLight(byte[] bytes, string selfName, Func<string, Style> styleOf)
    {
        var (style, masters, _, records) = PluginEdit.Layout(bytes);
        if (style == Style.Light) return new("light", 0, 0, null);
        if (style == Style.Medium) return new("medium", 0, 0, null);
        var ids = new IdMap(selfName, style, masters.Select(m => (m, styleOf(m))));
        var own = records.Select(r => (r.Sig, D: ids.DecodeAsRead(r.FormId))).Where(x => x.D.File == selfName).ToList();
        var outside = own.Where(x => x.D.Local is < 0x800 or > 0xFFF).ToList();
        string? first = outside.Count > 0 ? $"{outside[0].Sig} {outside[0].D.Local:X6}" : null;
        var verdict = outside.Count == 0 ? "set-light" : own.Count <= LightSlot.Capacity ? "compact" : "too many";
        return new(verdict, own.Count, outside.Count, first) { Low = own.Any(x => x.D.Local < LinkPlaces.FirstModId) };
    }

    /// <summary>The opt-in fixes for this plugin (NOTES "Choices made overnight", B5): --remove-noise whenever near-ITMs
    /// were found (too small to see, so removing them never changes the game); --restore-navmesh only for the
    /// navmeshes in cells where the plugin doesn't add its own (with one there, both would be in the cell); and
    /// --restore-deleted is named but not recommended, because a mod may delete records on purpose.</summary>
    public static List<CleanRecommend> Recommend(RestoreFix? restore, NoiseFix? noise)
    {
        var list = new List<CleanRecommend>();
        if (noise is { Available.Count: > 0 } n)
            list.Add(new("--remove-noise", n.Available.Count, true, $"{n.Available.Count} near-ITM{(n.Available.Count == 1 ? "" : "s")} only nudge position or rotation by under {Clean.NoiseThreshold}, too little to see, and each blocks other mods' changes to that object"));
        if (restore != null)
        {
            var navs = restore.Available.Where(x => x.Navmesh).ToList();
            var own = navs.Count(x => x.Warning != null);
            if (navs.Count > 0 && own < navs.Count)
                list.Add(new("--restore-navmesh", navs.Count - own, true, $"{navs.Count - own} deleted navmesh{(navs.Count - own == 1 ? "" : "es")} in cells where the plugin adds no navmesh of its own, so actors there may have no navmesh to walk on{(own > 0 ? $"; {own} other{(own == 1 ? "" : "s")} sit in cells where it adds its own, and restoring those would put two navmeshes in one cell" : "")}"));
            else if (navs.Count > 0)
                list.Add(new("--restore-navmesh", navs.Count, false, $"every one of the {navs.Count} deleted navmesh{(navs.Count == 1 ? "" : "es")} sits in a cell where the plugin adds its own navmesh, so restoring them would put two navmeshes in one cell"));
            var recs = restore.Available.Count(x => !x.Navmesh);
            if (recs > 0)
                list.Add(new("--restore-deleted", recs, false, $"{recs} deleted record{(recs == 1 ? "" : "s")} the master still has; the game can crash when something uses a deleted record, but a mod may delete records on purpose, so ask its author or test it before restoring them"));
        }
        return list;
    }

    /// <summary>What the run removed, as report 8 looks at it: (sig, FormKey text, EditorID, kind, deleted in the
    /// plugin).</summary>
    public static List<(string Sig, string FormKey, string? EditorId, string Kind, bool Deleted)> Removed(ItmPasses? itm, NoiseFix? noise, RestoreFix? restore)
    {
        var list = new List<(string, string, string?, string, bool)>();
        foreach (var x in itm?.Removed ?? []) list.Add((x.Sig, x.FormKey, x.EditorId, "ITM", x.Deleted));
        foreach (var x in noise?.Removed ?? []) list.Add((x.Sig, x.FormKey, x.EditorId, "near-ITM", false));
        foreach (var x in restore?.Restored ?? []) list.Add((x.Sig, x.FormKey, x.EditorId, "restored", true));
        return list;
    }

    /// <summary>One version of a record in the load order, raw: its plugin, whether it is deleted, and its body's hash
    /// and size (decompressed).</summary>
    sealed record Version(string Plugin, bool Official, bool Deleted, int Hash, int Size);

    /// <summary>The hash a record body is compared by. For a cell, XCLC's three unused bytes after the land-flags byte
    /// are left out: Bethesda's files and other mods leave junk there, and a version that differs only in them changes
    /// nothing (as Overrides.CellGridEq and TriagePlugins' raw cell compare judge it).</summary>
    static int BodyHash(string sig, byte[] body)
    {
        var hc = new HashCode();
        if (sig != "CELL") { hc.AddBytes(body); return hc.ToHashCode(); }
        var fields = Subrecords.Parse(body, out var why);
        if (why != null) { hc.AddBytes(body); return hc.ToHashCode(); }
        foreach (var (t, d) in fields)
        {
            hc.Add(t);
            hc.AddBytes(t == "XCLC" && d.Length >= 9 ? d.AsSpan(0, 9) : d.AsSpan());
        }
        return hc.ToHashCode();
    }

    /// <summary>Report 8 for one plugin (selfName, the original as the load order holds it) in an opened load order.</summary>
    public static GivesBackReport GivesBack(LoadOrderSetup lo, string selfName, IReadOnlyList<(string Sig, string FormKey, string? EditorId, string Kind, bool Deleted)> removed)
    {
        var report = new GivesBackReport { LoadOrder = lo.OrderSource };
        var self = lo.Plugins.FirstOrDefault(p => p.FileName.Equals(selfName, StringComparison.OrdinalIgnoreCase));
        report.Active = self != null;
        if (self == null || removed.Count == 0) return report;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        // the plugin's masters, all the way down: their versions are what the fixes give back on purpose
        var mastersOf = lo.Plugins.ToDictionary(p => p.FileName, p => p.Masters, StringComparer.OrdinalIgnoreCase);
        var masters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(string n) { foreach (var m in mastersOf.GetValueOrDefault(n) ?? []) if (masters.Add(m)) Walk(m); }
        Walk(self.FileName);

        // the wanted records by (file, local ID), and the files they belong to
        var want = new Dictionary<(string File, uint Local), int>();
        for (int i = 0; i < removed.Count; i++)
            if (FormKey.TryFactory(removed[i].FormKey, out var fk)) want.TryAdd((fk.ModKey.FileName.String.ToLowerInvariant(), fk.ID), i);
        var files = want.Keys.Select(k => k.File).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // every version of them in the load order, raw (records in cells through Mutagen would read every ref of the game)
        var versions = new Dictionary<(string, uint), List<Version>>();
        var styleOf = new Dictionary<string, Style>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in lo.Plugins)
        {
            var h = RawHeader.Read(info.Path);
            if (h == null) continue;
            styleOf[info.FileName] = h.Style;
            if (!files.Contains(info.FileName) && !h.Masters.Any(files.Contains)) continue;   // it can't hold one of them
            var ids = new IdMap(info.FileName, h.Style, h.Masters.Select(m => (m, styleOf.GetValueOrDefault(m, Style.Full))));
            using var f = new RawFile(info.Path);
            new RawWalker(f, deep: false, (_, _, _) => { })
            {
                OnRecord = rec =>
                {
                    var (file, local, _) = ids.Decode(rec.FormId);
                    if (file == null) return;
                    var key = (file.ToLowerInvariant(), IdMap.Mask(local, file.Equals(info.FileName, StringComparison.OrdinalIgnoreCase) ? h.Style : styleOf.GetValueOrDefault(file, Style.Full)));
                    if (!want.ContainsKey(key)) return;
                    if (!versions.TryGetValue(key, out var list)) versions[key] = list = [];
                    if (list.Count > 0 && list[^1].Plugin == info.FileName) return;
                    int hash = 0, size = 0;
                    bool deleted = (rec.Flags & Flags.Deleted) != 0;
                    if (!deleted && rec.Size <= int.MaxValue && rec.Offset + 24 + rec.Size <= f.Length)
                    {
                        var stored = f.Span(rec.Offset + 24, (int)rec.Size);
                        var body = (rec.Flags & Flags.Compressed) == 0 ? stored.ToArray() : Subrecords.Decompress(stored, out _);
                        if (body != null) { hash = BodyHash(rec.Sig, body); size = body.Length; }
                    }
                    list.Add(new(info.FileName, info.Official, deleted, hash, size));
                },
            }.Walk();
        }

        // the raw judgment: the plugin is the last to hold the record, and the version before it is an earlier mod's
        // that isn't one of its masters (and, for an ITM or near-ITM, isn't the same bytes)
        var viaAnalyzer = new Dictionary<FormKey, int>();   // records outside cells: judged field by field below
        foreach (var ((file, local), i) in want)
        {
            var r = removed[i];
            if (!versions.TryGetValue((file, local), out var vs)) continue;
            int at = vs.FindLastIndex(v => v.Plugin.Equals(self.FileName, StringComparison.OrdinalIgnoreCase));
            if (at < 0) continue;
            if (at < vs.Count - 1) { report.LaterWins++; continue; }
            if (at == 0) continue;
            var prev = vs[at - 1];
            if (prev.Official || masters.Contains(prev.Plugin)) continue;   // the master's version comes back, as the fix means
            var mine = vs[at];
            if (r.Kind != "restored" && !prev.Deleted && !mine.Deleted && prev.Hash == mine.Hash && prev.Size == mine.Size) continue;
            if (r.Kind == "ITM" && !r.Deleted && !prev.Deleted && !TriagePlugins.CellBound.Contains(r.Sig) && FormKey.TryFactory(r.FormKey, out var fk))
            {
                viaAnalyzer[fk] = i;
                continue;
            }
            report.Items.Add(new(r.Sig, r.FormKey, r.EditorId, r.Kind, prev.Plugin, [],
                prev.Deleted ? $"{prev.Plugin} deletes it, so it is deleted again in game" : null));
        }

        // records outside cells: ConflictAnalyzer's lost-change logic names the fields each earlier mod changed and the
        // plugin's ITM was undoing (the plugin is their winner); a record with no lost change gives nothing back
        if (viaAnalyzer.Count > 0)
        {
            var (info, progress) = (Analyzer.Info, Analyzer.Progress);
            Analyzer.Info = s => Log.Write("clean: gives back: " + s);
            Analyzer.Progress = s => Log.Write("clean: gives back: " + s);
            try
            {
                var a = Analyzer.Run(lo.Plugins, new HashSet<string>([self.FileName], StringComparer.OrdinalIgnoreCase), viaAnalyzer.Keys.ToHashSet());
                foreach (var lost in a.Lost.Where(l => l.Winner.Equals(self.FileName, StringComparison.OrdinalIgnoreCase) && viaAnalyzer.ContainsKey(l.FormKey)))
                {
                    var r = removed[viaAnalyzer[lost.FormKey]];
                    report.Items.Add(new(r.Sig, r.FormKey, r.EditorId ?? lost.EditorID, r.Kind, lost.Loser, lost.Fields.Select(x => x.Field).ToList(), null));
                }
                foreach (var e in a.Errors) Log.Write($"clean: gives back: {e}");
                a.RuleNotApplied.ForEach(PartialQuest.Say);
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                Log.Write($"clean: gives back: the field comparison stopped: {e}");
                report.Problem = $"the field comparison stopped while {Analyzer.Where} ({e.GetType().Name}: {SafeText.OneLine(e.Message)}), so {viaAnalyzer.Count} record{(viaAnalyzer.Count == 1 ? "" : "s")} outside cells weren't judged";
            }
            finally { Analyzer.Info = info; Analyzer.Progress = progress; Analyzer.Where = ""; }
        }
        Log.Write($"clean: gives back: {selfName}: {removed.Count} removed record(s) looked up in {lo.Plugins.Count} plugins in {sw.Elapsed.TotalSeconds:F1} s: " +
                  $"{report.Items.Count} give an earlier mod's change back ({string.Join(", ", report.Items.GroupBy(x => x.Plugin, StringComparer.OrdinalIgnoreCase).Select(g => $"{g.Key} {g.Count()}"))}); {report.LaterWins} overridden by a later plugin anyway");
        return report;
    }
}
