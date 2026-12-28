// How bad a conflict is, as data (0.41.0): one class for a record that several plugins hold, and one for each plugin's
// copy, so that a program can color them. conflict puts them in conflicts.json (`records`), find --versions --json in
// each copy. Both ask Rate below, so the two can't disagree about what a class means.
//
// The classes follow what conflict already counts as lost (ConflictAnalyzer.cs, this file's sibling): a record is a clash
// exactly when a change is lost in it. Two cases where a value differs and nothing is lost have a class of their own
// (CopyClass.Replaced): the later plugin has the earlier one as a master, so its author saw the value and chose another,
// or both plugins are Bethesda's.
//
// Field priorities (FieldPriorities.cs) decide what is harmless and what is critical. With --no-priorities there is no
// table, so no difference is harmless and none is critical.
using System.Reflection;
using System.Text.Json;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck.Conflict;

/// <summary>A record's class. The order is the ranking: a record has the highest class that any of its fields gives it.</summary>
public enum RecordClass { OnlyCopy, Same, Harmless, Changed, Unclear, Clash, CriticalClash }

/// <summary>A copy's class, ranked the same way. The copy a record starts from is always Original.</summary>
public enum CopyClass { Original, Unchanged, Harmless, Replaced, Kept, Unclear, Undoes, ClashWins, ClashLoses }

public sealed record ClassedCopy(string Plugin, CopyClass Class);

/// <summary>One record that several plugins hold. Copies: in load order.</summary>
public sealed record ClassedRecord(FormKey FormKey, string RecordType, string? EditorID, RecordClass Class, List<ClassedCopy> Copies)
{
    /// <summary>--accept-file: a change is lost in it, and every such change is accepted.</summary>
    public bool Accepted { get; init; }
}

/// <summary>What Analyzer.Run needs to give the classes. Priorities: null with --no-priorities.</summary>
public sealed record ClassRules(FieldPriorityTable? Priorities);

public static class ConflictClasses
{
    /// <summary>The names in the JSON: critical-clash, clash-loses.</summary>
    public static string Name(RecordClass c) => JsonNamingPolicy.KebabCaseLower.ConvertName(c.ToString());
    public static string Name(CopyClass c) => JsonNamingPolicy.KebabCaseLower.ConvertName(c.ToString());

    /// <summary>What the reports say beside a record class.</summary>
    public static string Meaning(RecordClass c) => c switch
    {
        RecordClass.OnlyCopy => "only one plugin has the record",
        RecordClass.Same => "every copy holds the same values",
        RecordClass.Harmless => "the copies differ only in what does no harm",
        RecordClass.Changed => "a plugin changes it, and no change counts as lost",
        RecordClass.Unclear => "part of a copy could not be read or compared, and the rest shows no clash",
        RecordClass.Clash => "a plugin's change is lost, because a later plugin has another value",
        _ => "a change is lost in a field that ranks as critical",
    };

    /// <summary>The copies of one record, as the comparison of its fields has them. n copies in load order, nf fields.
    /// Gives: copy i supplies field f. Meant: copy i changed field f on purpose, against the copy it was built on. Same:
    /// copies i and k hold the same value of f (it may throw on a field that can't be read). Knows: the plugin of copy k
    /// saw the one of copy i (it has it as a master), or both are official. Unclear: part of copy i couldn't be read.
    /// Quest, Scripts and Change: a quest whose partial copies set script values (PartialQuest); Scripts is its field.</summary>
    internal sealed record Copies(int N, int Nf, int Origin, Func<int, int, bool> Gives, Func<int, int, bool> Meant,
        Func<int, int, int, bool> Same, Func<int, int, bool> Knows, bool[] Unclear)
    {
        public PartialQuest? Quest { get; init; }
        public int Scripts { get; init; } = -1;
        public IReadOnlyList<QuestChange?> Change { get; init; } = [];
    }

    /// <summary>What Rate needs, from what the analyzer and find --versions both work out for a record: its copies and their
    /// fields (vals: the values; prov: the copy supplies the field).</summary>
    internal static Copies Compared(List<PluginInfo> plugins, PropertyInfo[] fields, object?[,] vals, bool[,] prov, int origin,
        Func<PluginInfo, HashSet<ModKey>> mastersOf, Func<int, int, bool> meant, bool[] unclear, PartialQuest? quest, IReadOnlyList<QuestChange?>? change) =>
        new(plugins.Count, fields.Length, origin, (i, f) => prov[i, f], meant, (f, i, k) => FieldCompare.DeepEq(vals[i, f], vals[k, f], 0),
            (k, i) => plugins[i].Official && plugins[k].Official || mastersOf(plugins[k]).Contains(plugins[i].Mod.ModKey), unclear)
        { Quest = quest, Scripts = Array.FindIndex(fields, x => x.Name == PartialQuest.Field), Change = change ?? [] };

    enum Fate { None, Kept, Replaced, Lost }

    /// <summary>The record's class and each copy's. priority: a field's rank, by its number.</summary>
    internal static (RecordClass Record, CopyClass[] Copies) Rate(Copies r, Func<int, FieldPriority> priority)
    {
        var copies = Enumerable.Repeat(CopyClass.Unchanged, r.N).ToArray();
        var record = r.N == 1 ? RecordClass.OnlyCopy : RecordClass.Same;
        void Copy(int i, CopyClass c) { if (c > copies[i]) copies[i] = c; }
        void Record(RecordClass c) { if (c > record) record = c; }

        for (int f = 0; f < r.Nf; f++)
        {
            var fate = new Fate[r.N];
            var winners = new List<int>();   // one, or two for a quest whose script data comes from two copies
            if (r.Quest is { } quest && f == r.Scripts)
            {
                for (int i = 0; i < r.N; i++)
                {
                    if (i == r.Origin || r.Change[i] is not { Any: true } change) continue;
                    fate[i] = Fate.Kept;
                    foreach (var part in quest.Lost(change))
                    {
                        winners.Add(part.Winner);
                        fate[i] = (Fate)Math.Max((int)fate[i], (int)(r.Knows(part.Winner, i) ? Fate.Replaced : Fate.Lost));
                    }
                }
            }
            else
            {
                int k = r.N - 1;
                while (k >= 0 && !r.Gives(k, f)) k--;
                if (k < 0) continue;
                winners.Add(k);
                for (int i = 0; i < r.N; i++)
                {
                    if (i == r.Origin || !r.Meant(i, f)) continue;
                    if (i >= k) { fate[i] = Fate.Kept; continue; }
                    bool same;
                    try { same = r.Same(f, i, k); }
                    catch (Exception e) when (Fatal.Recoverable(e)) { Copy(i, CopyClass.Unclear); continue; }
                    fate[i] = same ? Fate.Kept : r.Knows(k, i) ? Fate.Replaced : Fate.Lost;
                }
            }
            if (fate.All(x => x == Fate.None)) continue;
            var rank = priority(f);
            bool harmless = rank < FieldPriority.Normal, clash = !harmless && fate.Contains(Fate.Lost);
            Record(harmless ? RecordClass.Harmless : !clash ? RecordClass.Changed : rank == FieldPriority.Critical ? RecordClass.CriticalClash : RecordClass.Clash);
            for (int i = 0; i < r.N; i++)
                if (fate[i] != Fate.None)
                    Copy(i, harmless ? CopyClass.Harmless : fate[i] switch
                    {
                        Fate.Lost => CopyClass.ClashLoses, Fate.Replaced => CopyClass.Replaced, _ => clash ? CopyClass.ClashWins : CopyClass.Kept,
                    });
            if (clash)
                foreach (var k in winners.Where(k => fate[k] == Fate.None)) Copy(k, CopyClass.Undoes);
        }
        for (int i = 0; i < r.N; i++)
        {
            // a partial quest whose only changes are values the game doesn't use
            if (r.Quest is { } q && r.Change[i] is { } c && q.Altered(c)) { Copy(i, CopyClass.Harmless); Record(RecordClass.Harmless); }
            if (r.Unclear[i]) Copy(i, CopyClass.Unclear);
            if (copies[i] == CopyClass.Unclear || r.Unclear[i]) Record(RecordClass.Unclear);
        }
        if (r.N > 0) copies[r.Origin] = CopyClass.Original;
        return (record, copies);
    }

    /// <summary>A record none of whose fields were compared.</summary>
    internal static ClassedRecord NotCompared(FormKey record, string type, string? editorId, IEnumerable<string> plugins) =>
        new(record, type, editorId, RecordClass.Unclear, plugins.Select((p, i) => new ClassedCopy(p, i == 0 ? CopyClass.Original : CopyClass.Unclear)).ToList());

    /// <summary>What a copy differs in only in its file (ItmFields: a field Mutagen doesn't read): the copies' classes with
    /// it. The last copy's difference is in the game. For an earlier one it isn't worked out whether a later copy has it
    /// too. A copy that also changes a field that was compared keeps its class.</summary>
    internal static CopyClass WithStored(CopyClass c, bool last, bool notCompared) =>
        c is not (CopyClass.Unchanged or CopyClass.Harmless) ? c : last && !notCompared ? CopyClass.Kept : CopyClass.Unclear;

    /// <summary>The class of a record after WithStored: at least what that copy's class says.</summary>
    internal static RecordClass WithStored(RecordClass record, CopyClass copy) =>
        copy switch
        {
            CopyClass.Unclear => (RecordClass)Math.Max((int)record, (int)RecordClass.Unclear),
            CopyClass.Kept => (RecordClass)Math.Max((int)record, (int)RecordClass.Changed),
            _ => record,
        };

    /// <summary>How many records have each class, the worst class first, without the classes no record has.</summary>
    public static List<(RecordClass Class, int Count)> Counts(IEnumerable<ClassedRecord> records) =>
        records.GroupBy(r => r.Class).OrderByDescending(g => g.Key).Select(g => (g.Key, g.Count())).ToList();
}
