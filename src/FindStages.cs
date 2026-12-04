// sf-mod-check find --stages (0.30.0): a quest's (QUST) stages as the game reads them from the winning copy. For each
// stage: its index and flags, and its log entries in order (the entry's number in the stage, its flags, its text, its
// note and its conditions through find's condition printer). Then the quest's objectives: index, flags, display text and
// targets (alias and conditions). Everything comes from the record; no decompiler. The fragment part (what each log
// entry's compiled fragment sets) is added in a later step of 0.30.0. Design: NOTES "## 0.30.0 (Spend-2026-12-04)".
using System.Globalization;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One log entry of a stage: its number in the stage (0 up, the order in the record; the fragment's StageIndex
/// names it), flags, text, note and conditions as text.</summary>
public sealed record StageLogEntry(int Number, List<string> Flags, string? Text, string? Note, List<string> Conditions);

/// <summary>One stage: index, flags and log entries.</summary>
public sealed record StageInfo(int Index, List<string> Flags, List<StageLogEntry> LogEntries);

/// <summary>One objective target: the alias it points at, its flags and its conditions.</summary>
public sealed record ObjectiveTarget(int AliasId, List<string> Flags, string? Keyword, List<string> Conditions);

/// <summary>One objective: index, flags, display text and targets.</summary>
public sealed record ObjectiveInfo(int Index, List<string> Flags, string? Text, List<ObjectiveTarget> Targets);

/// <summary>What --stages shows for one quest. Source: the plugin whose copy is shown (the winner); Overrides: the
/// earlier plugins with a copy, in load order (empty when only one plugin has the quest).</summary>
public sealed class QuestStagesInfo
{
    public required string Source;
    public List<string> Overrides = new();
    public List<StageInfo> Stages = new();
    public List<ObjectiveInfo> Objectives = new();
}

public static class FindStages
{
    /// <summary>The view of the winning copy of a quest. copies: every copy in load order (the last one wins).</summary>
    public static QuestStagesInfo Build(IReadOnlyList<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, Func<IFormLinkGetter, string> link)
    {
        var (winner, rec) = copies[^1];
        var q = (IQuestGetter)rec;
        var info = new QuestStagesInfo
        {
            Source = winner.FileName,
            Overrides = copies.Take(copies.Count - 1).Select(c => c.Plugin.FileName).ToList(),
        };
        foreach (var s in q.Stages)
        {
            var entries = new List<StageLogEntry>();
            var n = 0;
            foreach (var e in s.LogEntries)
            {
                var conds = new List<string>();
                foreach (var c in e.Conditions)
                {
                    try { conds.Add(FindCommand.ConditionText(c, link)); }
                    catch (Exception x) when (Fatal.Recoverable(x)) { conds.Add($"(unreadable: {x.GetType().Name})"); }
                }
                entries.Add(new StageLogEntry(n++, FlagNames(e.Flags), Text(() => e.Entry?.String), Text(() => e.Note), conds));
            }
            info.Stages.Add(new StageInfo(s.Index, FlagNames(s.Flags), entries));
        }
        foreach (var o in q.Objectives)
        {
            var targets = new List<ObjectiveTarget>();
            foreach (var t in o.Targets)
            {
                var conds = new List<string>();
                foreach (var c in t.Conditions)
                {
                    try { conds.Add(FindCommand.ConditionText(c, link)); }
                    catch (Exception x) when (Fatal.Recoverable(x)) { conds.Add($"(unreadable: {x.GetType().Name})"); }
                }
                targets.Add(new ObjectiveTarget(t.AliasID, FlagNames(t.Flags), t.Keyword.IsNull ? null : link(t.Keyword), conds));
            }
            info.Objectives.Add(new ObjectiveInfo(o.Index, FlagNames(o.Flags), Text(() => o.DisplayText?.String), targets));
        }
        return info;
    }

    /// <summary>A text value on one line, or null when it is empty or can't be read (a missing strings file).</summary>
    static string? Text(Func<string?> get)
    {
        try { return get() is { Length: > 0 } s ? SafeText.OneLine(s) : null; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return $"(unreadable: {e.GetType().Name})"; }
    }

    /// <summary>A flags field the record may leave out: no flags then.</summary>
    internal static List<string> FlagNames<T>(T? value) where T : struct, Enum => value is { } v ? FlagNames(v) : new();

    /// <summary>The names of the flags set, in bit order; a bit with no name prints as its hex value.</summary>
    internal static List<string> FlagNames<T>(T value) where T : struct, Enum
    {
        var bits = Convert.ToUInt64(value, CultureInfo.InvariantCulture);
        var names = new List<string>();
        foreach (var f in Enum.GetValues<T>())
        {
            var b = Convert.ToUInt64(f, CultureInfo.InvariantCulture);
            if (b != 0 && (b & (b - 1)) == 0 && (bits & b) == b) { names.Add(f.ToString()); bits &= ~b; }
        }
        for (var b = 1UL; bits != 0 && b != 0; b <<= 1)
            if ((bits & b) != 0) { names.Add($"0x{b:X}"); bits &= ~b; }
        return names;
    }

    static string Flags(List<string> f) => f.Count == 0 ? "" : $" [{string.Join(", ", f)}]";
    static string Quote(string s) => "\"" + s + "\"";

    /// <summary>The text view, indented under the record's heading.</summary>
    public static List<string> Lines(QuestStagesInfo info)
    {
        var lines = new List<string>
        {
            $"  stages: {info.Stages.Count} (from the winning copy in {info.Source}" +
            (info.Overrides.Count > 0 ? $", which overrides {string.Join(", ", info.Overrides)})" : ")"),
        };
        foreach (var s in info.Stages)
        {
            lines.Add($"    stage {s.Index}{Flags(s.Flags)}");
            if (s.LogEntries.Count == 0) lines.Add("      (no log entries)");
            foreach (var e in s.LogEntries)
            {
                lines.Add($"      log entry {e.Number}{Flags(e.Flags)}: {(e.Text != null ? Quote(e.Text) : "(no text)")}");
                if (e.Note != null) lines.Add($"        note: {Quote(e.Note)}");
                foreach (var c in e.Conditions) lines.Add($"        condition: {c}");
            }
        }
        lines.Add($"  objectives: {info.Objectives.Count}");
        foreach (var o in info.Objectives)
        {
            lines.Add($"    objective {o.Index}{Flags(o.Flags)}: {(o.Text != null ? Quote(o.Text) : "(no text)")}");
            foreach (var t in o.Targets)
            {
                lines.Add($"      target: alias {t.AliasId}{Flags(t.Flags)}{(t.Keyword != null ? $", keyword {t.Keyword}" : "")}");
                foreach (var c in t.Conditions) lines.Add($"        condition: {c}");
            }
        }
        return lines;
    }

    static JsonArray Strings(IEnumerable<string> s) => new(s.Select(x => (JsonNode)x).ToArray());

    /// <summary>The JSON view ("stages" key of the match).</summary>
    public static JsonObject Json(QuestStagesInfo info) => new()
    {
        ["source"] = info.Source,
        ["overrides"] = Strings(info.Overrides),
        ["stages"] = new JsonArray(info.Stages.Select(s => (JsonNode)new JsonObject
        {
            ["index"] = s.Index,
            ["flags"] = Strings(s.Flags),
            ["logEntries"] = new JsonArray(s.LogEntries.Select(e => (JsonNode)new JsonObject
            {
                ["number"] = e.Number,
                ["flags"] = Strings(e.Flags),
                ["text"] = e.Text,
                ["note"] = e.Note,
                ["conditions"] = Strings(e.Conditions),
            }).ToArray()),
        }).ToArray()),
        ["objectives"] = new JsonArray(info.Objectives.Select(o => (JsonNode)new JsonObject
        {
            ["index"] = o.Index,
            ["flags"] = Strings(o.Flags),
            ["text"] = o.Text,
            ["targets"] = new JsonArray(o.Targets.Select(t => (JsonNode)new JsonObject
            {
                ["alias"] = t.AliasId,
                ["flags"] = Strings(t.Flags),
                ["keyword"] = t.Keyword,
                ["conditions"] = Strings(t.Conditions),
            }).ToArray()),
        }).ToArray()),
    };
}
