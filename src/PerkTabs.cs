// The perk-tab-count check (0.40.0): part of `check`. A perk effect of the kind "entry point" stores how many tabs of
// conditions its entry point has (PerkConditionTabCount, the last byte of the effect's DATA). Starfield compares it with
// the count in its own entry point table and skips the effect when they differ (read in Starfield.exe 1.16.244.0, 2026-12-25).
// So the perk is there, and does nothing.
//   What the game's files hold (2026-12-27): Starfield.esm has 1,915 such effects on 136 entry points, and each entry point
//   has one count. No other official plugin has another count for any of them.
// The counts come from the official plugins among the plugin's masters each time, so a game update can't make them stale. An
// entry point that no official master uses isn't judged; the log counts those effects.
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

public static class PerkTabs
{
    /// <summary>One entry point effect of a perk; Rank and Effect count from 1.</summary>
    readonly record struct Use(int Rank, int Effect, APerkEntryPointEffect.EntryType EntryPoint, byte Tabs);

    static IEnumerable<Use> Of(IPerkGetter perk)
    {
        int rank = 0;
        foreach (var r in perk.Ranks)
        {
            rank++;
            int effect = 0;
            foreach (var e in r.Effects)
            {
                effect++;
                if (e is IAPerkEntryPointEffectGetter ep) yield return new(rank, effect, ep.EntryPoint, ep.PerkConditionTabCount);
            }
        }
    }

    /// <summary>One WARNING for each effect with a count the game doesn't have. official: the official plugins to learn from.</summary>
    public static void Check(IEnumerable<IMajorRecordGetter> records, IEnumerable<IStarfieldModGetter> official,
        Func<IMajorRecordGetter, string> name, Action<string, string, string> add)
    {
        var uses = records.OfType<IPerkGetter>().SelectMany(p => Of(p).Select(u => (Perk: p, Use: u))).ToList();
        if (uses.Count == 0) return;
        var seen = new Dictionary<APerkEntryPointEffect.EntryType, Dictionary<byte, int>>();   // entry point -> count -> effects that have it
        foreach (var perk in official.SelectMany(m => m.Perks))
            foreach (var u in Of(perk))
            {
                if (!seen.TryGetValue(u.EntryPoint, out var counts)) seen[u.EntryPoint] = counts = [];
                counts[u.Tabs] = counts.GetValueOrDefault(u.Tabs) + 1;
            }
        int notJudged = 0;
        foreach (var (perk, u) in uses)
        {
            if (!seen.TryGetValue(u.EntryPoint, out var counts) || counts.Count != 1) { notJudged++; continue; }
            var (tabs, effects) = counts.First();
            if (u.Tabs != tabs)
                add("WARNING", "perk-tab-count", $"{name(perk)}: rank {u.Rank}, effect {u.Effect} (entry point {(int)u.EntryPoint}, {u.EntryPoint}) stores a condition tab count of {u.Tabs}, " +
                    $"where the game has {tabs} for this entry point ({effects} official effect{(effects == 1 ? "" : "s")}), so the game skips the effect");
        }
        Log.Write($"perk tabs: {uses.Count} entry point effect(s) checked against {seen.Count} entry points of the official masters; {notJudged} not judged (an entry point they don't use)");
    }
}
