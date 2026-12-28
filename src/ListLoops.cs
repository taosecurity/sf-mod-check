// The leveled-list-loop check (0.40.0): part of `check`. A leveled list that contains itself, straight away or through
// other lists, can send the game round it again: without end when the list gives all its entries or has no other entry, while a
// list that picks one entry can pick another and stop. It covers each kind of leveled list Starfield has: LVLI (items), LVLN (NPCs),
// LVLB (base forms), LVLP (pack-ins) and LVSC (space cells).
//   Searched on 2026-12-27: the 9,157 leveled lists of the 176 plugins in one Data folder (the game's own, and mods).
//   None contains itself; one list of a released mod outside that folder does, as its own second entry. What the game does
//   with one hasn't been tested, so this is a WARNING.
// A list is read as the plugin would leave it: the plugin's own copy, else the last one among its masters.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

public static class ListLoops
{
    /// <summary>The record of each entry of a leveled list, in order; null when the record is no leveled list.</summary>
    static List<FormKey>? Entries(IMajorRecordGetter rec) => rec switch
    {
        ILeveledItemGetter l => (l.Entries ?? []).Select(e => e.Reference.FormKey).ToList(),
        ILeveledNpcGetter l => (l.Entries ?? []).Select(e => e.Reference.FormKey).ToList(),
        ILeveledBaseFormGetter l => (l.Entries ?? []).Select(e => e.Reference.FormKey).ToList(),
        ILeveledPackInGetter l => (l.Entries ?? []).Select(e => e.Reference.FormKey).ToList(),
        ILeveledSpaceCellGetter l => (l.Entries ?? []).Select(e => e.Reference.FormKey).ToList(),
        _ => null,
    };

    static readonly Type[] Kinds = [typeof(ILeveledItemGetter), typeof(ILeveledNpcGetter), typeof(ILeveledBaseFormGetter), typeof(ILeveledPackInGetter), typeof(ILeveledSpaceCellGetter)];

    /// <summary>One WARNING for each loop that goes through a list of the plugin.</summary>
    public static void Check(IEnumerable<IMajorRecordGetter> records, ILinkCache masters, Func<IMajorRecordGetter, string> name, Action<string, string, string> add)
    {
        // a partial form holds only some fields, so the copy before it has the entries (as Rules.FullQuest)
        var own = new Dictionary<FormKey, IMajorRecordGetter>();
        foreach (var r in records) if (Entries(r) != null && !Rules.IsPartial(r)) own.TryAdd(r.FormKey, r);
        var lists = new Dictionary<FormKey, (IMajorRecordGetter Rec, List<FormKey> Entries)?>();
        (IMajorRecordGetter Rec, List<FormKey> Entries)? List(FormKey fk)
        {
            if (lists.TryGetValue(fk, out var known)) return known;
            var rec = own.GetValueOrDefault(fk) ?? Kinds.SelectMany(k => masters.ResolveAll(fk, k)).FirstOrDefault(r => !Rules.IsPartial(r));
            return lists[fk] = rec == null ? null : (rec, rec.IsDeleted ? [] : Entries(rec)!);
        }

        var said = new HashSet<FormKey>();   // the lists of the loops reported so far
        int loops = 0;
        foreach (var start in own.Keys)
        {
            if (said.Contains(start) || Loop(start) is not { } loop) continue;
            said.UnionWith(loop);
            loops++;
            string Step(int i) => $"{name(List(loop[i])!.Value.Rec)} (entry {List(loop[i])!.Value.Entries.IndexOf(loop[(i + 1) % loop.Count]) + 1})";
            add("WARNING", "leveled-list-loop", loop.Count == 1
                ? $"{name(own[start])} contains itself: entry {List(start)!.Value.Entries.IndexOf(start) + 1} is the list itself"
                : $"{name(own[start])} contains itself through {(loop.Count == 2 ? "another list" : $"{loop.Count - 1} other lists")}: {string.Join(" -> ", loop.Select((_, i) => Step(i)))} -> {name(own[start])}");
        }
        if (own.Count > 0) Log.Write($"leveled lists: {own.Count} list(s) checked for loops, {loops} loop(s)");

        // the shortest way from a list back to itself, without the second mention of it; null when there is none
        List<FormKey>? Loop(FormKey start)
        {
            var from = new Dictionary<FormKey, FormKey>();
            var todo = new Queue<FormKey>([start]);
            while (todo.TryDequeue(out var at))
                foreach (var next in List(at)!.Value.Entries)
                {
                    if (next == start)
                    {
                        var loop = new List<FormKey> { at };
                        while (loop[0] != start) loop.Insert(0, from[loop[0]]);
                        return loop;
                    }
                    if (List(next) != null && from.TryAdd(next, at)) todo.Enqueue(next);
                }
            return null;
        }
    }
}
