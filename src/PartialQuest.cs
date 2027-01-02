// A partial quest's script property values (0.38.0). This file is the one home of what the game does with them, and every
// command that reads, compares or merges the copies of a quest asks here which value counts and which copy it comes from.
//
// What was tested: an in-game test on 2026-12-25 with two builds of one mod that differed in one quest record only. Both
// set one whole-number property of a script on the quest to 2. No earlier copy of the quest sets that property, and the
// script's own default is 10. With a partial copy of the quest (record flag 0x4000) the script read 10, with a full copy it
// read 2. So: a partial copy's value for one whole-number property that no earlier copy sets was not used, and the
// script's default stayed. One quest, one property, one game build, the start of a new game.
// What is reasoning from that test, not tested: that the same goes for properties of other types, and that a property an
// earlier full copy sets has that copy's value.
// What isn't tested and is read as before (the partial copy's value counts): anything else a partial quest holds (its
// stages, objectives, aliases, name, flags, which scripts it attaches, and the properties of its fragment script and its
// alias scripts), and partial forms of other record types. A property that a partial copy leaves out has the earlier value.
//
// So a quest's script data (VMAD) has two parts, and each comes from its own copy:
// - the values: the properties of the scripts attached to the quest itself (VMAD, Scripts). Only a full copy gives them (or
//   the quest's first copy, when that is a partial one). A later full copy replaces them all.
// - the rest: which scripts are attached, the fragments and the aliases' scripts. Every copy that holds script data gives it.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck.Conflict;

/// <summary>A value in a partial quest that the game doesn't use. Used: the value the game has with all the copies loaded, null
/// for the script's own default. From: the plugin whose copy decides that (the last one that gives the values, so it can be a
/// later one than the partial copy). Older: when that copy doesn't set the property, the plugin of an older full copy that
/// does (its value is gone). LeftOutBy: the plugin whose copy leaves the whole script out, so there is no value at all.</summary>
public sealed record UnusedValue(string Script, string Property, string Held, string? Used, string From, string? Older, string? LeftOutBy)
{
    /// <summary>"Script.Property = 2": the value as the partial copy holds it.</summary>
    public string Holds => $"{Script}.{Property} = {Held}";

    /// <summary>What the game has instead.</summary>
    public string Instead => Used != null ? $"the game has {Used} from {SafeText.OneLine(From)}"
        : LeftOutBy != null ? $"{NoScript}, so the script isn't on the quest" : $"{WhyDefault}, so the script's own default stays";

    /// <summary>The same for a table's cell, when Used is null.</summary>
    public string Without => LeftOutBy != null ? $"none ({NoScript})" : $"the script's own default ({WhyDefault})";

    string NoScript => $"{SafeText.OneLine(LeftOutBy)}'s copy leaves the script out";

    string WhyDefault => Older == null ? "no full copy sets it"
        : $"{SafeText.OneLine(From)}'s full copy doesn't set it and replaces {SafeText.OneLine(Older)}'s, which does";
}

/// <summary>What one copy changes in the quest's script data, against the copies its author saw. Base: the copy to name for
/// it (-1: none). Values and Rest: Before with only that part of the change (this file's header has the two parts).</summary>
public sealed record QuestChange(int Copy, int Base, int ValuesBase, QuestAdapter? Before, QuestAdapter? After, QuestAdapter Values, QuestAdapter Rest,
    bool Any, bool ChangesValues, bool ChangesRest);

/// <summary>A part of a change that a later copy undoes. Winner: the copy whose bytes the game has there. Mine: Before with
/// the lost part of the change, for a merge.</summary>
public sealed record LostPart(int Copy, int Winner, bool Values, bool Rest, QuestAdapter Mine);

/// <summary>The script data (VMAD) of a quest's copies, as the game uses it. Every value given here is a copy in memory,
/// so that two of them can be compared (DeepCompare compares values of one type only).</summary>
public sealed class PartialQuest
{
    public const string Field = nameof(IQuestGetter.VirtualMachineAdapter);
    /// <summary>The rule in one sentence, for every command's text. What was tested is in README, Traps.</summary>
    public const string Fact = "sf-mod-check counts the script property values in a partial copy of a quest as not used by the game (README, Traps, \"Partial forms\", says what was tested)";

    readonly QuestAdapter?[] held, used;
    readonly bool[] partial, provides;
    readonly int[] values;   // the copy that gives the values after copy i
    readonly List<UnusedValue>[] unused;
    readonly Func<int, string> plugin;
    readonly int last;       // the newest copy that gives the rest: the game has the script data as it is after this one

    PartialQuest(IReadOnlyList<(string Plugin, IMajorRecordGetter Rec)> copies)
    {
        int n = copies.Count;
        plugin = i => copies[i].Plugin;
        (held, used, partial, provides, values) = (new QuestAdapter?[n], new QuestAdapter?[n], new bool[n], new bool[n], new int[n]);
        unused = Enumerable.Range(0, n).Select(_ => new List<UnusedValue>()).ToArray();
        int source = -1, below = -1;   // the newest copies so far that give the values, and that change something the game uses
        for (int i = 0; i < n; i++)
        {
            // a copy of another record type (a FormKey used again) is no copy of the quest, nor is one before it
            if (copies[i].Rec is not IQuestGetter q) { source = below = -1; values[i] = i; continue; }
            held[i] = q.VirtualMachineAdapter?.DeepCopy();
            partial[i] = FieldCompare.IsPartial(q) && source >= 0;
            if (!partial[i]) source = i;
            values[i] = source;
            used[i] = partial[i] && held[i] is { } mine ? With(mine, held[source]) : held[i];
            provides[i] = !FieldCompare.IsPartial(q) || held[i] is not null && !(partial[i] && below >= 0 && Same(used[i], used[below]));
            if (provides[i]) below = i;
        }
        last = Enumerable.Range(0, n).LastOrDefault(GivesRest);
        int live = values[n - 1];
        for (int i = 0; i < n; i++)
            if (partial[i] && held[i] is { } its)
                unused[i] = Differing(its, held[live]).Select(d =>
                {
                    var gone = Nth(used[last], d.Script, d.Nth) is null ? plugin(last) : null;
                    int older = d.Used != null ? -1 : Enumerable.Range(0, live).LastOrDefault(j => values[j] == j && Sets(held[j], d.Script, d.Nth, d.Property), -1);
                    return new UnusedValue(SafeText.OneLine(d.Script), SafeText.OneLine(d.Property), d.Held, gone is null ? d.Used : null, plugin(live), older < 0 ? null : plugin(older), gone);
                }).ToList();
    }

    /// <summary>All the copies of one record, in load order, each with its plugin's file name. Null when no copy is a partial
    /// quest whose script property values differ from an earlier copy's: every field then counts as each copy holds it. Null
    /// as well when the rule can't be applied (a copy's script data can't be read, or a fault in this file): failed then gets
    /// one line for the user, and it must reach him, because the caller goes on with each copy's own values.</summary>
    public static PartialQuest? Of(IReadOnlyList<(string Plugin, IMajorRecordGetter Rec)> copies, Action<string> failed)
    {
        if (copies.Count < 2 || !copies.Skip(1).Any(c => c.Rec is IQuestGetter && FieldCompare.IsPartial(c.Rec))) return null;
        try
        {
            var q = new PartialQuest(copies);
            for (int i = 1; i < copies.Count; i++)
                for (int j = i - 1; j >= 0 && q.partial[i] && q.held[i] is { } mine && copies[j].Rec is IQuestGetter; j--)
                    if (!Same(With(mine, q.held[j]), mine)) return q;
            return null;
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            failed(NotApplied(copies[^1].Rec, copies.Select(c => c.Plugin), e));
            return null;
        }
    }

    /// <summary>The line for the user when the rule can't be applied to a quest (Of's failed). For a caller whose own lookup of
    /// the earlier copies fails too: Mutagen lists all quests of a plugin for it, and stops at one it can't unpack.</summary>
    public static string NotApplied(IMajorRecordGetter last, IEnumerable<string> plugins, Exception e)
    {
        var text = $"the rule for partial quests (README, Traps, \"Partial forms\") could not be applied to quest {(string.IsNullOrEmpty(last.EditorID) ? "" : SafeText.OneLine(last.EditorID) + " ")}[{last.FormKey}] " +
                   $"({string.Join(", ", plugins.Select(p => SafeText.OneLine(p)))}): {e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0]).TrimEnd('.', ' ')}. " +
                   "A script property value that a partial copy of it sets may be taken as used by the game";
        Log.Write(text);
        return text;
    }

    public static PartialQuest? Of(IReadOnlyList<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, Action<string> failed) =>
        Of(copies.Select(c => (c.Plugin.FileName, c.Rec)).ToList(), failed);

    static readonly HashSet<string> said = new(StringComparer.Ordinal);

    /// <summary>For Of's failed, in a command without a list of its own for such lines: a WARNING on stderr, once for each quest.</summary>
    public static void Say(string failure)
    {
        lock (said) if (!said.Add(failure)) return;
        Console.Error.WriteLine($"WARNING: {failure}");
    }

    /// <summary>The next input of a list starts (PluginList.cs): what Say said counts for one input.</summary>
    public static void SaidNothing() { lock (said) said.Clear(); }

    /// <summary>The same for a copy met while the plugins are read one by one: the quest as it is after that copy, which is
    /// the last one here. Null for every record but a partial quest with script data that can be read.</summary>
    public static (PartialQuest Quest, int At)? UpTo(IEnumerable<PluginInfo> plugins, PluginInfo plugin, IMajorRecordGetter rec, Action<string> failed)
    {
        if (rec is not IQuestGetter quest || !FieldCompare.IsPartial(rec)) return null;
        // damaged script data: the caller reads the record's other fields and says which one failed
        try { if (quest.VirtualMachineAdapter is null) return null; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
        List<(PluginInfo, IMajorRecordGetter)> all = [.. Earlier(plugins, plugin, rec.FormKey).Select(c => (c.Plugin, (IMajorRecordGetter)c.Quest)), (plugin, rec)];
        return Of(all, failed) is { } q ? (q, all.Count - 1) : null;
    }

    /// <summary>The copies of a quest in the plugins before one.</summary>
    public static IEnumerable<(PluginInfo Plugin, IQuestGetter Quest)> Earlier(IEnumerable<PluginInfo> plugins, PluginInfo plugin, FormKey quest)
    {
        foreach (var p in plugins.TakeWhile(x => !ReferenceEquals(x, plugin)))
            if (p.Mod.Quests.RecordCache.TryGetValue(quest) is { } q) yield return (p, q);
    }

    /// <summary>The script data of one copy as the game uses it. earlier: the copies of the quest before it, in load order.</summary>
    public static IQuestAdapterGetter? InUse(string plugin, IQuestGetter quest, IEnumerable<(string Plugin, IQuestGetter Quest)> earlier, Action<string> failed)
    {
        if (!FieldCompare.IsPartial(quest)) return quest.VirtualMachineAdapter;
        (string, IMajorRecordGetter)[] all = [.. earlier.Select(c => (c.Plugin, (IMajorRecordGetter)c.Quest)), (plugin, quest)];
        return Of(all, failed) is { } q ? q.Used(all.Length - 1) : quest.VirtualMachineAdapter;
    }

    /// <summary>The quest's script data as the game has it when copy i is the last one that holds any: the rest from copy i,
    /// the values from ValuesFrom(i).</summary>
    public QuestAdapter? Used(int i) => used[i];

    /// <summary>The script data the game has with all the copies loaded.</summary>
    public QuestAdapter? InGame => used[last];

    /// <summary>Copy i's script data for a patch that takes it whole: a partial copy's rest, with the values the game has with
    /// all the copies loaded.</summary>
    public QuestAdapter? Taken(int i) => partial[i] && held[i] is { } mine ? With(mine, held[values[last]]) : held[i];

    /// <summary>The copy whose script property values the game has after copy i.</summary>
    public int ValuesFrom(int i) => values[i];

    public string PluginOf(int i) => plugin(i);

    /// <summary>Whether one copy gives both the values and the rest: then a later copy's change is one change, as for any field.</summary>
    public bool OneSource => values[last] == last;

    /// <summary>Whether copy i gives the script property values: a full copy, or the quest's first one.</summary>
    public bool GivesValues(int i) => values[i] == i;

    /// <summary>Whether copy i gives the rest of the script data: a full copy, or a partial one that holds script data.</summary>
    public bool GivesRest(int i) => !partial[i] || held[i] is not null;

    /// <summary>False for a partial copy without script data, and for one that changes nothing the game uses.</summary>
    public bool Provides(int i) => provides[i];

    /// <summary>The values in copy i that the game doesn't use and that aren't the ones it has with all the copies loaded.</summary>
    public IReadOnlyList<UnusedValue> Unused(int i) => unused[i];

    /// <summary>The same, without those that the copy it was built on has too (c: Meant of this copy): they came from there.</summary>
    public List<UnusedValue> ChangedUnused(QuestChange c)
    {
        if (unused[c.Copy].Count == 0 || c.ValuesBase < 0) return [.. unused[c.Copy]];
        var changed = Differing(held[c.Copy]!, held[c.ValuesBase]).Select(d => (SafeText.OneLine(d.Script), SafeText.OneLine(d.Property))).ToHashSet();
        return unused[c.Copy].Where(u => changed.Contains((u.Script, u.Property))).ToList();
    }

    /// <summary>Whether a partial copy holds other script property values than the copy it was built on, or leaves one out:
    /// it is then no identical copy, although the game sees no change.</summary>
    public bool Altered(QuestChange c) => partial[c.Copy] && held[c.Copy] is { } mine && !Same(With(mine, c.ValuesBase < 0 ? null : held[c.ValuesBase]), mine);

    /// <summary>What copy i changes. baseOf: the newest copy its author saw (among its masters) that a test allows, or -1:
    /// the values and the rest are each judged against the copy that gives them.</summary>
    public QuestChange Meant(int i, Func<Func<int, bool>, int> baseOf)
    {
        var (r, v) = (baseOf(GivesRest), baseOf(GivesValues));
        var theirs = v < 0 ? null : held[v];
        var before = r < 0 ? null : partial[r] ? With(held[r]!, theirs) : held[r];
        var after = !GivesRest(i) ? before : partial[i] ? With(held[i]!, theirs) : held[i];   // a partial copy without script data changes none
        var (b, a, s) = (before ?? new QuestAdapter(), after ?? new QuestAdapter(), used[last] ?? new QuestAdapter());
        var (vals, rest) = (b.DeepCopy(), a.DeepCopy());
        for (int k = 0; k < a.Scripts.Count; k++)
        {
            // a script the game doesn't have attached any more: its values go with the script, so they stay in the rest
            if (Match(a, k, s) is not { } there) continue;
            var (was, its) = (Match(a, k, vals), rest.Scripts[k].Properties);
            if (was is not null)
            {
                its.Clear(); its.AddRange(was.DeepCopy().Properties);
                was.Properties.Clear(); was.Properties.AddRange(a.Scripts[k].DeepCopy().Properties);
            }
            else if (its.Count > 0)   // the script itself is still attached: only its values can be lost
            {
                var e = a.Scripts[k].DeepCopy();
                e.Flags = there.Flags;
                vals.Scripts.Add(e);
                its.Clear();
            }
        }
        var (changesValues, changesRest) = (!Same(vals, b), !Same(rest, b));
        return new(i, changesValues && !changesRest ? v : r, v, before, after, vals, rest, !Same(after, before), changesValues, changesRest);
    }

    /// <summary>What later copies undo of a change: the values are lost to the newest copy that gives values, the rest to the
    /// newest one that gives the rest. A part counts as lost when patch's merge of it would change what the game has, so
    /// conflict and patch go by one rule.</summary>
    public List<LostPart> Lost(QuestChange c)
    {
        int from = values[last];
        bool vals = c.ChangesValues && c.Copy < from && (Undone(c, c.Values) || Reordered(c)), rest = c.ChangesRest && c.Copy < last && Undone(c, c.Rest);
        if (from != last) return [.. vals ? [new LostPart(c.Copy, from, true, false, c.Values)] : Array.Empty<LostPart>(), .. rest ? [new LostPart(c.Copy, last, false, true, c.Rest)] : Array.Empty<LostPart>()];
        return vals || rest ? [new LostPart(c.Copy, last, vals, rest, vals && rest ? c.After ?? new() : vals ? c.Values : c.Rest)] : [];
    }

    /// <summary>The last step of patch's merge of one change, however the merge ended (by entry, or one side's script data
    /// whole). merged: its result. had: the script data the patch had before it, which starts as what the game has. before and
    /// mine: the change. A script property value differs from had's only where the change itself sets, changes or removes it,
    /// and a script with values is gone only when the change removes it and had's values are the ones its author saw. A script
    /// that had lacks doesn't come back with a change that leaves it as it was. stays:
    /// what was put back, for the report ("Script.Property = 5", "script Name with its values"). clashes: the merge's own
    /// lines; one that says such a script is removed goes.</summary>
    public static QuestAdapter Settle(QuestAdapter merged, QuestAdapter had, QuestAdapter? before, QuestAdapter mine, List<string> stays, List<string> clashes)
    {
        var r = merged.DeepCopy();
        static ScriptProperty? Get(ScriptEntry? s, string? name) => s?.Properties.FirstOrDefault(p => NameIs(p.Name, name));
        // a script that had no longer has (an earlier change took it off) comes back only when this change adds it or alters its values
        for (int k = r.Scripts.Count - 1; k >= 0; k--)
        {
            if (Match(r, k, had) is not null || Match(r, k, before) is not { } was || !FieldCompare.DeepEq(was.Properties, Match(r, k, mine)?.Properties, 0)) continue;
            stays.Add($"script {SafeText.OneLine(r.Scripts[k].Name)} left out");
            r.Scripts.RemoveAt(k);
        }
        for (int k = 0; k < had.Scripts.Count; k++)
        {
            var its = had.Scripts[k];
            var (there, was, now) = (Match(had, k, r), Match(had, k, before), Match(had, k, mine));
            if (there is null)
            {
                if (its.Properties.Count == 0 || was is not null && now is null && FieldCompare.DeepEq(was.Properties, its.Properties, 0)) continue;
                r.Scripts.Add(its.DeepCopy());
                stays.Add($"script {SafeText.OneLine(its.Name)} with its values");
                clashes.RemoveAll(c => c.StartsWith($"script {its.Name.Trim()} (one removes it", StringComparison.OrdinalIgnoreCase));
                continue;
            }
            foreach (var name in its.Properties.Concat(there.Properties).Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                var (live, new_) = (Get(its, name), Get(there, name));
                if (FieldCompare.DeepEq(live, new_, 0) || !FieldCompare.DeepEq(Get(was, name), Get(now, name), 0) && FieldCompare.DeepEq(Get(now, name), new_, 0)) continue;
                int at = there.Properties.FindIndex(p => NameIs(p.Name, name));
                if (at < 0) there.Properties.Add(live!.DeepCopy());
                else if (live is null) there.Properties.RemoveAt(at);
                else there.Properties[at] = live.DeepCopy();
                stays.Add($"{SafeText.OneLine(its.Name)}.{SafeText.OneLine(name)} {(live is null ? "not set" : $"= {Text(live)}")}");
            }
        }
        return r;
    }

    bool Undone(QuestChange c, QuestAdapter mine)
    {
        var now = used[last] ?? new QuestAdapter();
        var with = QuestMerge.MergeVmad(now, c.Before?.DeepCopy(), mine.DeepCopy(), false, "", "", "", "", _ => null);
        return with is null ? !Same(mine, now) : with.Whole is not null || !Same(with.Value, now);
    }

    /// <summary>A full copy that only orders a script's properties in another way, which conflict lists as no effect.</summary>
    bool Reordered(QuestChange c)
    {
        static bool Other(ScriptEntry a, ScriptEntry? b) => b is not null && a.Properties.Count == b.Properties.Count
            && !FieldCompare.DeepEq(a.Properties, b.Properties, 0) && a.Properties.All(x => b.Properties.Any(y => FieldCompare.DeepEq(x, y, 0)));
        return Enumerable.Range(0, c.Values.Scripts.Count).Any(k => Other(c.Values.Scripts[k], Match(c.Values, k, c.Before)) && Other(c.Values.Scripts[k], Match(c.Values, k, used[last])));
    }

    /// <summary>The script data x (of any copy) as a report shows it beside a lost part: only that part, so that nothing in it
    /// is put down to a copy it didn't come from. original: the script data the quest started with.</summary>
    public QuestAdapter? Shown(LostPart part, QuestAdapter? x, QuestAdapter? original)
    {
        if (part.Values && part.Rest) return x;
        var now = used[last] ?? new QuestAdapter();
        if (part.Values) return With(new QuestAdapter { Scripts = [.. now.DeepCopy().Scripts] }, x);
        var r = x?.DeepCopy() ?? new QuestAdapter();
        for (int k = 0; k < r.Scripts.Count; k++)
            if (Match(r, k, now) is not null || partial[part.Copy] && Match(r, k, original) is not null) r.Scripts[k].Properties.Clear();
        return r;
    }

    /// <summary>For the commands that show one quest: the values the partial copies from the last full copy on hold and the
    /// game doesn't use, each with the copy that holds it.</summary>
    public IEnumerable<(int Copy, UnusedValue Value)> InTheWinner()
    {
        for (int i = values[^1] + 1; i < unused.Length; i++) foreach (var u in unused[i]) yield return (i, u);
    }

    /// <summary>Whether a path in find --versions' form is in the script property values, not in the rest.</summary>
    public static bool IsValuePath(string path) => path.StartsWith(Field + ".Scripts[", StringComparison.Ordinal) && path.Contains("].Properties", StringComparison.Ordinal);

    /// <summary>For a quest that Of gives null for: whether a partial copy, moved after another copy, would undo nothing in that
    /// copy's script data. It gives no script property values, so only the rest counts.</summary>
    public static bool UndoesNothing(IMajorRecordGetter moved, IMajorRecordGetter other) =>
        moved is IQuestGetter { VirtualMachineAdapter: { } mine } && FieldCompare.IsPartial(moved) && other is IQuestGetter { VirtualMachineAdapter: { } theirs }
        && theirs.DeepCopy() is var its && Same(With(mine.DeepCopy(), its), its);

    static bool NameIs(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static bool Same(QuestAdapter? a, QuestAdapter? b) => FieldCompare.DeepEq(a, b, 0);

    /// <summary>mine with the script property values of theirs: a script that theirs doesn't have, or a property it doesn't
    /// set, gets none. A script attached twice goes by its place among those of its name.</summary>
    static QuestAdapter With(QuestAdapter mine, QuestAdapter? theirs)
    {
        var r = mine.DeepCopy();
        var from = theirs?.DeepCopy();
        for (int i = 0; i < r.Scripts.Count; i++)
        {
            var match = Match(r, i, from);
            r.Scripts[i].Properties.Clear();
            if (match is not null) r.Scripts[i].Properties.AddRange(match.Properties);
        }
        return r;
    }

    static ScriptEntry? Match(QuestAdapter mine, int i, QuestAdapter? theirs)
    {
        var name = mine.Scripts[i].Name;
        return Nth(theirs, name, mine.Scripts.Take(i).Count(s => NameIs(s.Name, name)));
    }

    static ScriptEntry? Nth(QuestAdapter? a, string? name, int nth) => a?.Scripts.Where(s => NameIs(s.Name, name)).ElementAtOrDefault(nth);

    static ScriptProperty? Find(ScriptEntry? script, string? property) =>
        script?.Properties.FirstOrDefault(x => NameIs(x.Name, property) && x.Flags != ScriptProperty.Flag.Removed);

    static bool Sets(QuestAdapter? a, string script, int nth, string property) => Find(Nth(a, script, nth), property) is not null;

    static List<(string Script, int Nth, string Property, string Held, string? Used)> Differing(QuestAdapter mine, QuestAdapter? theirs)
    {
        var l = new List<(string, int, string, string, string?)>();
        for (int i = 0; i < mine.Scripts.Count; i++)
        {
            var match = Match(mine, i, theirs);
            var name = mine.Scripts[i].Name;
            foreach (var p in mine.Scripts[i].Properties)
            {
                var other = Find(match, p.Name);
                bool removed = p.Flags == ScriptProperty.Flag.Removed;
                if (removed ? other is null : other is not null && SameValue(p, other)) continue;
                l.Add((name, mine.Scripts.Take(i).Count(s => NameIs(s.Name, name)), p.Name, removed ? "(removed)" : Text(p), other is null ? null : Text(other)));
            }
        }
        return l;
    }

    static bool SameValue(ScriptProperty a, ScriptProperty b)
    {
        var (x, y) = (a.DeepCopy(), b.DeepCopy());
        (x.Name, x.Flags) = (y.Name, y.Flags);   // only the value counts
        return FieldCompare.DeepEq(x, y, 0);
    }

    /// <summary>The value the patch's record (or any other script data) has for an unused value's property, or null.</summary>
    public static string? ValueIn(IQuestAdapterGetter? data, UnusedValue u) =>
        Find(data?.DeepCopy().Scripts.FirstOrDefault(s => NameIs(SafeText.OneLine(s.Name), u.Script)), u.Property) is { } p ? Text(p) : null;

    static string Text(ScriptProperty p)
    {
        static string Form(IScriptObjectPropertyGetter o) => o.Object.IsNull ? "None" : $"[{o.Object.FormKey}]{(o.Alias >= 0 ? $" alias {o.Alias}" : "")}";
        var s = p switch
        {
            ScriptObjectProperty o => Form(o),
            ScriptObjectListProperty l => $"[{string.Join("; ", l.Objects.Take(20).Select(Form))}]",
            ScriptStringProperty t => $"\"{t.Data}\"",
            _ => FieldCompare.Dump(new[] { "Data", "Members", "Structs" }.Select(n => p.GetType().GetProperty(n)?.GetValue(p)).FirstOrDefault(v => v is not null)),
        };
        s = SafeText.OneLine(s);
        return s.Length > 160 ? s[..157] + "..." : s;
    }
}
