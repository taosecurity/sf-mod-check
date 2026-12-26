// 0.36.0: every field of every record, read once. Mutagen reads a plugin on demand, so a record can be listed and its
// links read while one of its fields throws the first time something asks for it (a location whose component has a
// 1-byte YNAM, which Mutagen takes for the location's own 4-byte YNAM). Until 0.35.1 nothing said so. check, conflict,
// find --refs and clean now copy each record once (Mutagen's own full copy, which reads every field Mutagen knows) and
// name the records where that stops. Those records stay in the read: everything but the named field still works.
// ReadRepair is the other half: a record that stops Mutagen's listing of the plugin is left out of the read.
using System.Collections;
using System.Reflection;
using Loqui;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

/// <summary>A record Mutagen lists but can't read in full: its type, FormKey, EditorID (null when that can't be read),
/// the fields that throw and what Mutagen said.</summary>
public sealed record PartlyRead(string Sig, FormKey FormKey, string? EditorId, string Fields, string Why);

public static class FullRead
{
    // A container is copied without its child records: each of those is a record of its own in the same walk.
    static readonly Cell.TranslationMask CellOnly = new(true) { Persistent = false, Temporary = false, NavigationMeshes = false };
    static readonly Worldspace.TranslationMask WorldOnly = new(true) { SubCells = false, TopCell = false };
    static readonly Quest.TranslationMask QuestOnly = new(true) { DialogBranches = false, DialogTopics = false, Scenes = false };
    static readonly DialogTopic.TranslationMask TopicOnly = new(true) { Responses = false };

    /// <summary>The records Mutagen can't read in full. Records ReadRepair already left out of mod's read (leftOut) are
    /// skipped: they have their own finding.</summary>
    public static List<PartlyRead> Of(IEnumerable<IMajorRecordGetter> records, string plugin, IReadOnlySet<FormKey>? leftOut = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var found = new List<PartlyRead>();
        int n = 0;
        foreach (var rec in records)
        {
            if (leftOut?.Contains(rec.FormKey) == true) continue;
            n++;
            try { Copy(rec); }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                var p = Describe(rec, e);
                found.Add(p);
                Log.Write($"full read: {plugin}: {Name(p)}: {p.Fields}: {p.Why}");
            }
        }
        Log.Write($"full read: {plugin}: {n} records, {found.Count} not read in full, {sw.Elapsed.TotalSeconds:F1} s");
        return found;
    }

    static void Copy(IMajorRecordGetter rec)
    {
        switch (rec)
        {
            case ICellGetter c: c.DeepCopy(CellOnly); break;
            case IWorldspaceGetter w: w.DeepCopy(WorldOnly); break;
            case IQuestGetter q: q.DeepCopy(QuestOnly); break;
            case IDialogTopicGetter t: t.DeepCopy(TopicOnly); break;
            default: rec.DeepCopy(); break;
        }
    }

    static PartlyRead Describe(IMajorRecordGetter rec, Exception e)
    {
        var fields = UnreadFields(rec);
        while (e.InnerException is { } inner) e = inner;
        string? eid;
        try { eid = rec.EditorID; }
        catch (Exception x) when (Fatal.Recoverable(x)) { eid = null; }
        return new(Checker.SigOf(rec) ?? rec.Registration.Name, rec.FormKey, eid,
            fields.Count > 0 ? string.Join(", ", fields) : "a field Mutagen doesn't name", $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}");
    }

    static IEnumerable<PropertyInfo> Readable(Type t) => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && !Overrides.HoldsRecords(p.PropertyType));

    /// <summary>The names of a record's fields that throw when they are read.</summary>
    internal static List<string> UnreadFields(IMajorRecordGetter rec) =>
        Readable(rec.GetType()).Where(p => Fails(() => p.GetValue(rec), 0)).Select(Misread.NameOf).ToList();

    /// <summary>Whether a field's value, or anything inside it, throws when it is read (0.36.1).</summary>
    internal static bool CannotRead(object? value) => Fails(() => value, 0);

    // Whether a value, or anything inside it, throws when it is read.
    static bool Fails(Func<object?> read, int depth)
    {
        try
        {
            var v = read();
            if (depth > 12 || v is null or string or IMajorRecordGetter) return false;
            if (v is ILoquiObject && Readable(v.GetType()).Any(p => Fails(() => p.GetValue(v), depth + 1))) return true;
            if (v is IEnumerable list && v is not IEnumerable<byte>)
                foreach (var x in list) if (x is ILoquiObject && Fails(() => x, depth + 1)) return true;
            return false;
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { return true; }
    }

    static string Name(PartlyRead p) => SafeText.OneLine($"{p.Sig} {p.FormKey}{(string.IsNullOrEmpty(p.EditorId) ? "" : " " + p.EditorId)}");

    /// <summary>"3 records (2 LCTN, 1 NPC_)".</summary>
    static string Count(IReadOnlyList<PartlyRead> list) =>
        $"{(list.Count == 1 ? "1 record" : $"{list.Count} records")} ({string.Join(", ", list.GroupBy(u => u.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"))})";

    /// <summary>One text for a plugin's records: how many, by type, and up to ten of them with the fields.</summary>
    public static string Text(IReadOnlyList<PartlyRead> list) =>
        $"Mutagen can't read every field of {Count(list)} of this plugin: " +
        string.Join("; ", list.Take(10).Select(p => $"{Name(p)} ({p.Fields}: {p.Why})")) +
        (list.Count > 10 ? $"; and {list.Count - 10} more (the log lists every one)" : "") +
        $". The other fields of {(list.Count == 1 ? "that record" : "those records")} were read; a problem in the named ones can't be found. " +
        $"xEdit and the Creation Kit may read {(list.Count == 1 ? "it" : "them")}; the game's handling is not proven";
}
