// conflict --candidate (0.39.0): the load order is read with the candidate's plugins in it (LoadOrderInput), and then
// every list the reports print is narrowed to what involves them, so the reports and the RESULT line count the same rows.
namespace SfModCheck.Conflict;

/// <summary>Name: the archive's or folder's file name. Plugins: its plugins.</summary>
public sealed record CandidateFilter(string Name, IReadOnlyList<string> Plugins)
{
    bool Mine(string plugin) => Plugins.Contains(plugin, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a load-order problem ("Plugin.esm: ... master Other.esm is ...") is about one of the plugins: it
    /// is the plugin with the problem, or the master the problem names.</summary>
    public bool About(string problem) => Plugins.Any(p => problem.StartsWith(p + ":", StringComparison.OrdinalIgnoreCase) ||
        new[] { " ", ",", ";" }.Any(end => problem.Contains($" master {p}{end}", StringComparison.OrdinalIgnoreCase)));

    /// <summary>The load order's other active mods that weren't loaded, or not read in full, so the candidate wasn't compared
    /// with all of them (after Apply).</summary>
    public List<NotCompared> NotCompared { get; } = new();

    /// <param name="listed">the active plugins of the load order that was read</param>
    public void Apply(LoadOrderSetup lo, Analysis a, IEnumerable<string> listed)
    {
        a.Candidate = this;
        // before KeepOnly takes their lines out
        foreach (var mod in listed.Where(n => !LoadOrderSetup.IsOfficial(n) && !Mine(n)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string? Line(IEnumerable<string> lines) => lines.FirstOrDefault(x => x.StartsWith(mod + ":", StringComparison.OrdinalIgnoreCase)) is { } l ? l[(mod.Length + 1)..].Trim() : null;
            if (!lo.Plugins.Any(x => x.FileName.Equals(mod, StringComparison.OrdinalIgnoreCase))) NotCompared.Add(new(mod, Line(lo.Problems) ?? "not loaded"));
            else if (Line(lo.NotRead) is { } part) NotCompared.Add(new(mod, $"records not read in full: {part}"));
        }
        bool Others(LostChange l) => !Mine(l.Winner) && !Mine(l.Loser);
        a.Lost.RemoveAll(Others);
        a.Benign.RemoveAll(Others);
        a.Accepted?.Changes.RemoveAll(c => Others(c.Change));
        a.Accepted?.OutsideWins.RemoveAll(x => Others(x.Change));
        a.Records.RemoveAll(r => !r.Copies.Any(c => Mine(c.Plugin)));
        a.Itms.RemoveAll(i => !Mine(i.Plugin));
        a.TypeChanges.RemoveAll(t => !Mine(t.Plugin) && !Mine(t.First));
        a.Unused.RemoveAll(u => !Mine(u.Plugin));
        a.MissingAssets.RemoveAll(f => !Mine(f.Plugin));
        lo.KeepOnly(About);
    }

    /// <summary>The candidate's plugins that weren't loaded (a missing master, or a damaged file), so nothing about them
    /// was compared.</summary>
    public IEnumerable<string> NotLoaded(LoadOrderSetup lo) => Plugins.Where(p => !lo.Plugins.Any(x => x.FileName.Equals(p, StringComparison.OrdinalIgnoreCase)));

    /// <summary>What the reports say over their counts.</summary>
    public string Note => $"Only what involves {string.Join(", ", Plugins)} (from {Name}) is listed: lost changes it wins or loses, its own " +
        "identical-to-master, type-change and missing-file entries, and the load-order problems that name it. Plugins loaded and records " +
        "overridden by mods count the whole load order. Run without --candidate for every entry.";

    public const string NotComparedHeading = "Mods not compared with it in full";
}
