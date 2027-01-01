// sf-mod-check: the records whose conditions test a quest's stages (catalog M4-15). One scan of the load order: every
// record that links the quest, or a condition form (CNDF) that tests it, has its conditions read, and GetStageDone and
// GetStage conditions on the quest are kept with the place in the record that holds them. Winners are layered as the
// game does it: a later copy replaces an earlier one, and a partial form (flag 0x4000) replaces only the fields it holds.
// Condition forms are followed one level: a record that uses a form whose own conditions test the quest is listed as
// using it, by a condition (IsTrueForConditionForm) or by any other link (a sound, an explosion, a script property).
// Nothing is guessed: a GetStage or GetStageDone whose quest is an alias or a package's data is listed as one whose quest
// can't be told, a value that is a global is named and not worked out, and what couldn't be read is listed as not checked.
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using static SfModCheck.RecordRefs;   // CheckMemory, Name

namespace SfModCheck;

/// <summary>What to look up. Stage null: every tested stage, with counts. Link names a link ("EditorID [FormKey]").</summary>
public sealed record StageUsersSettings(FormKey Quest, int? Stage, IReadOnlyList<PluginInfo> Plugins, Func<IFormLinkGetter, string> Link,
    Action<string>? Progress = null);

/// <summary>One GetStageDone or GetStage condition on the quest. Stage: the stage GetStageDone asks about, or the
/// number GetStage is compared with (null when that number is a global or not a whole number). Global: the global the
/// result is compared with, by name. Words: the condition in words.</summary>
public sealed record StageTest(bool Done, int? Stage, CompareOperator Op, float? Value, string? Global, string Words)
{
    /// <summary>Whether the test belongs in the list for this stage: a GetStageDone of that stage, and any GetStage
    /// (its answer depends on whichever stage the quest is at).</summary>
    public bool Concerns(int? stage) => stage == null || !Done || Stage == stage;

    internal static bool? Compare(CompareOperator op, float a, float b) => op switch
    {
        CompareOperator.EqualTo => a == b,
        CompareOperator.NotEqualTo => a != b,
        CompareOperator.GreaterThan => a > b,
        CompareOperator.GreaterThanOrEqualTo => a >= b,
        CompareOperator.LessThan => a < b,
        CompareOperator.LessThanOrEqualTo => a <= b,
        _ => null,
    };

    /// <summary>What the asked stage does to the test: for GetStage, true or false while the quest is at it.
    /// Holds: true or false for a GetStage that can be worked out, else null.</summary>
    public (string Text, bool? Holds) Verdict(int stage)
    {
        if (Global != null || Value is not { } v) return ($"can't be told: it is compared with the global {Global}", null);
        if (!Done)
            return Compare(Op, stage, v) is { } h ? ($"{(h ? "true" : "false")} while the quest is at stage {stage}", h) : ("can't be told", null);
        return (Compare(Op, 1, v), Compare(Op, 0, v)) switch
        {
            (true, false) => ($"true once stage {stage} is done", null),
            (false, true) => ($"true until stage {stage} is done", null),
            (true, true) => ("always true", null),
            (false, false) => ("never true", null),
            _ => ("can't be told", null),
        };
    }
}

/// <summary>One place in a record that tests the quest. Where: the place in the record. Words: the whole OR group the
/// test sits in. Form: the condition form it goes through, by name (null for a condition of its own); Tests are the
/// form's then.</summary>
public sealed record StageUse(string Where, string Words, IReadOnlyList<StageTest> Tests, string? Form = null);

/// <summary>A record whose winning copy tests the quest's stages. In: the topic and quest a line sits in, or the quest
/// of a scene. Text: a dialogue line's first words, or a message's text.</summary>
public sealed record StageUser(FormKey FormKey, string Type, string? EditorId, string Winner, string? In, string? Text, IReadOnlyList<StageUse> Uses);

/// <summary>A condition whose quest can't be told from the record: the record, the place and the condition. Stage: the
/// stage a GetStageDone asks about, null for GetStage.</summary>
public sealed record StageUnknown(FormKey FormKey, string Type, string? EditorId, string Where, string Words, int? Stage);

/// <summary>What the scan found. Problem: why there is no answer (no such quest), or null.</summary>
public sealed class StageUsersResult
{
    public string? Problem;
    public required FormKey Quest;
    public string? QuestName;
    public int? Stage;
    /// <summary>The quest's own stages, from the copy the game reads them from.</summary>
    public HashSet<int> QuestStages = new();
    /// <summary>False when some copy's stages couldn't be read, so a stage missing from QuestStages proves nothing.</summary>
    public bool QuestStagesKnown = true;
    /// <summary>Whether the quest has the stage; null when that isn't known.</summary>
    public bool? QuestHas(int stage) => QuestStages.Contains(stage) ? true : QuestStagesKnown ? false : null;
    public List<StageUser> Users = new();
    public List<StageUnknown> Unknown = new();
    /// <summary>Records that test the quest (or the stage) only in a copy a later plugin overrides.</summary>
    public int OnlyInOverridden;
    /// <summary>What couldn't be read, one line each: a plugin, a record or a part of one.</summary>
    public List<string> NotChecked = new();
    public int PluginsRead, PluginsLeftOut;
    /// <summary>The condition forms that test the quest, by name.</summary>
    public List<string> Forms = new();
}

public static class StageUsers
{
    const int CheckEvery = 10_000;

    /// <summary>A record as known so far: its uses by top-level field, so that a partial copy replaces only its own.</summary>
    sealed class Known
    {
        public required Type Class;
        public required string Type, Winner;
        public string? EditorId, In, Text;
        public Dictionary<string, List<StageUse>> Uses = new(StringComparer.Ordinal);
        public Dictionary<string, List<StageUnknown>> Unknown = new(StringComparer.Ordinal);
        /// <summary>Whether some copy, overridden or not, tests what was asked.</summary>
        public bool Ever;
    }

    /// <summary>What one copy of a record holds, by top-level field; Failed: the fields that couldn't be read in full.</summary>
    sealed class Found
    {
        public Dictionary<string, List<StageUse>> Uses = new(StringComparer.Ordinal);
        public Dictionary<string, List<StageUnknown>> Unknown = new(StringComparer.Ordinal);
        public Dictionary<string, string> Failed = new(StringComparer.Ordinal);
        /// <summary>Conditions met, for the proof that the walk misses none ConditionWalker finds.</summary>
        public int Conditions;
    }

    static string Sig(IMajorRecordGetter r) => Checker.SigsOf(r.GetType())?.Order(StringComparer.Ordinal).FirstOrDefault() ?? Analyzer.TypeShort(r.GetType());

    /// <summary>Scans the load order. Throws MemoryLimitException past find --refs' limit.</summary>
    public static StageUsersResult Run(StageUsersSettings s)
    {
        var result = new StageUsersResult { Quest = s.Quest, Stage = s.Stage };
        if (!ReadQuest(s, result)) return result;
        var oldLimit = Analyzer.MaxManagedBytes;
        Analyzer.MaxManagedBytes = RecordRefs.MemoryLimit;
        try { Scan(s, result); }
        finally { Analyzer.MaxManagedBytes = oldLimit; }
        return result;
    }

    /// <summary>The quest's name and stages, as find --stages layers them (a partial copy without stages keeps the
    /// earlier ones). False, with the problem said, when the key names no quest.</summary>
    static bool ReadQuest(StageUsersSettings s, StageUsersResult result)
    {
        bool any = false;
        foreach (var p in s.Plugins)
        {
            if (!Related(p, s.Quest.ModKey.FileName.String)) continue;
            if (ReadRepair.LeftOutOf(p.Mod).Contains(s.Quest)) { any = true; result.QuestStagesKnown = false; }   // Scan lists it as not checked
            try
            {
                if (p.Mod.Quests.RecordCache.TryGetValue(s.Quest) is not { } q) continue;
                any = true;
                if (!FieldCompare.IsPartial(q) || q.Stages.Count > 0) result.QuestStages = q.Stages.Select(x => (int)x.Index).ToHashSet();
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { result.NotChecked.Add($"the quest's stages in {p.FileName} ({Why(e)})"); any = true; result.QuestStagesKnown = false; }
        }
        if (!any) { result.Problem = $"{s.Quest} is no quest in this load order"; return false; }
        result.QuestName = s.Link(new FormLink<IQuestGetter>(s.Quest));
        return true;
    }

    static bool Related(PluginInfo p, string file) =>
        p.FileName.Equals(file, StringComparison.OrdinalIgnoreCase) || p.Masters.Contains(file, StringComparer.OrdinalIgnoreCase);

    static string Why(Exception e) => $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}";

    static void Scan(StageUsersSettings s, StageUsersResult result)
    {
        var forms = FormsOf(s, result);
        result.Forms = forms.Keys.Select(k => s.Link(new FormLink<IConditionRecordGetter>(k))).Order(StringComparer.Ordinal).ToList();
        var known = new Dictionary<FormKey, Known>();
        var unknown = FindCommand.UnknownComponents(s.Plugins);
        // only a plugin that has one of these as a master (or is one) can link the quest or a form, or override a record that does
        var files = forms.Keys.Append(s.Quest).Select(k => k.ModKey.FileName.String).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int i = 0;
        foreach (var p in s.Plugins)
        {
            i++;
            if (!files.Any(f => Related(p, f))) { result.PluginsLeftOut++; continue; }
            result.PluginsRead++;
            s.Progress?.Invoke($"Reading the conditions in {p.FileName} ({i} of {s.Plugins.Count})");
            Analyzer.Where = $"reading the conditions in {p.FileName}";
            // records Mutagen can't read aren't in p.Mod at all
            foreach (var fk in ReadRepair.LeftOutOf(p.Mod).OrderBy(k => k.ToString(), StringComparer.Ordinal))
                result.NotChecked.Add($"[{fk}] in {p.FileName} (Mutagen can't read the record)");
            foreach (var record in unknown.GetValueOrDefault(p.FileName) ?? Enumerable.Empty<IGrouping<FormKey, ReadRepair.UnknownComponent>>())
                foreach (var u in record.Where(u => u.Fields.Count > 0))   // 0.38.0: a condition could be in it
                    result.NotChecked.Add($"{(string.IsNullOrEmpty(u.EditorId) ? "" : SafeText.OneLine(u.EditorId) + " ")}[{record.Key}] {u.Sig} in {p.FileName}, its component {SafeText.OneLine(u.Name)} (Mutagen doesn't know it)");
            var newHits = new HashSet<FormKey>();
            int records = 0;
            try
            {
                foreach (var rec in p.Mod.EnumerateMajorRecords())
                {
                    if (++records % CheckEvery == 0) CheckMemory(p.FileName, "conditions");
                    var fk = rec.FormKey;
                    known.TryGetValue(fk, out var before);
                    Found found;
                    try
                    {
                        if (before == null && !MayTest(rec, s.Quest, forms)) continue;
                        found = Read(rec, s, forms);
                        // 0.38.0: a partial quest's script data as the game has it, with the values of the copy they come from (PartialQuest)
                        if (PartialQuest.UpTo(s.Plugins, p, rec, result.NotChecked.Add) is { } quest)
                        {
                            var data = Read(new Quest(fk, StarfieldRelease.Starfield) { EditorID = rec.EditorID, VirtualMachineAdapter = quest.Quest.Used(quest.At) }, s, forms);
                            found.Uses.Remove(PartialQuest.Field);
                            if (data.Uses.TryGetValue(PartialQuest.Field, out var its)) found.Uses[PartialQuest.Field] = its;
                        }
                    }
                    catch (Exception e) when (Fatal.Recoverable(e))
                    {
                        // a copy that can't be read keeps what the earlier plugins said about the record
                        result.NotChecked.Add($"{Name(rec)} {Sig(rec)} in {p.FileName} ({Why(e)})");
                        continue;
                    }
                    foreach (var (where, why) in found.Failed) result.NotChecked.Add($"{Name(rec)} {Sig(rec)} in {p.FileName}, {where} ({why})");
                    if (before == null && found.Uses.Count == 0 && found.Unknown.Count == 0) continue;
                    known[fk] = Layer(before, rec, found, p.FileName, s.Stage);
                    files.Add(fk.ModKey.FileName.String);
                    newHits.Add(fk);
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                result.NotChecked.Add($"{p.FileName} couldn't be read in full, so its later records weren't checked ({Why(e)})");
            }
            NameParents(p, newHits, known, s, result);
            Log.Write($"stage users: {p.FileName}: {records} records read, {newHits.Count} hold a stage check or override a record that does");
        }
        foreach (var (fk, k) in known)
        {
            var uses = k.Uses.Values.SelectMany(u => u).ToList();
            if (uses.Any(u => u.Tests.Any(t => t.Concerns(s.Stage)))) result.Users.Add(new StageUser(fk, k.Type, k.EditorId, k.Winner, k.In, k.Text, uses));
            else if (k.Ever) result.OnlyInOverridden++;
            result.Unknown.AddRange(k.Unknown.Values.SelectMany(u => u).Where(u => s.Stage == null || u.Stage == null || u.Stage == s.Stage));
        }
        result.Users = result.Users.OrderBy(u => u.Type, StringComparer.Ordinal).ThenBy(u => u.In, StringComparer.Ordinal)
            .ThenBy(u => u.FormKey.ToString(), StringComparer.Ordinal).ToList();
        result.Unknown = result.Unknown.OrderBy(u => u.Type, StringComparer.Ordinal).ThenBy(u => u.FormKey.ToString(), StringComparer.Ordinal).ToList();
    }

    /// <summary>The record as known after this copy: a full copy replaces everything, a partial form only the fields it
    /// holds, and a field that couldn't be read keeps its earlier answer. A deleted copy tests nothing.</summary>
    static Known Layer(Known? before, IMajorRecordGetter rec, Found found, string plugin, int? stage)
    {
        var t = rec.GetType();
        // a FormKey reused as another record type replaces the record whole, as in find
        var partial = before != null && FieldCompare.IsPartial(rec) && before.Class == t;
        var k = new Known { Class = t, Type = Sig(rec), Winner = plugin, Ever = before?.Ever == true };
        k.EditorId = !string.IsNullOrEmpty(rec.EditorID) ? SafeText.OneLine(rec.EditorID) : partial ? before!.EditorId : null;
        k.Text = TextOf(rec) ?? (partial ? before!.Text : null);
        k.In = before?.In;
        if (!rec.IsDeleted)
        {
            if (before != null)
            {
                bool Keeps(string field)
                {
                    if (found.Failed.ContainsKey(field)) return true;
                    return partial && t.GetProperty(field) is { } p && !FieldCompare.ProvidesOptional(rec, p, out _);
                }
                foreach (var (f, u) in before.Uses) if (Keeps(f)) k.Uses[f] = u;
                foreach (var (f, u) in before.Unknown) if (Keeps(f)) k.Unknown[f] = u;
            }
            // a field read only in part: the earlier answer stays, with what was read added to it
            foreach (var (f, u) in found.Uses) k.Uses[f] = found.Failed.ContainsKey(f) && k.Uses.TryGetValue(f, out var had) ? Join(had, u, x => (x.Where, x.Words)) : u;
            foreach (var (f, u) in found.Unknown) k.Unknown[f] = found.Failed.ContainsKey(f) && k.Unknown.TryGetValue(f, out var had) ? Join(had, u, x => (x.Where, x.Words)) : u;
        }
        k.Ever |= k.Uses.Values.Any(l => l.Any(u => u.Tests.Any(x => x.Concerns(stage))));
        return k;
    }

    static List<T> Join<T>(List<T> had, List<T> read, Func<T, (string, string)> key) => had.Concat(read).DistinctBy(key).ToList();

    /// <summary>A dialogue line's first response, or a message's text; null when there is none or it can't be read.</summary>
    static string? TextOf(IMajorRecordGetter rec)
    {
        try
        {
            var t = rec switch
            {
                IDialogResponsesGetter i => i.Responses.Select(r => r.ResponseText?.String).FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? i.Prompt?.String,
                IMessageGetter m => m.Description?.String,
                _ => null,
            };
            if (string.IsNullOrEmpty(t)) return null;
            t = SafeText.OneLine(t);
            return t.Length > 90 ? t[..90] + "..." : t;
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
    }

    /// <summary>The topic and quest of each new line, and the quest of each new topic, scene or branch.</summary>
    static void NameParents(PluginInfo p, HashSet<FormKey> hits, Dictionary<FormKey, Known> known, StageUsersSettings s, StageUsersResult result)
    {
        var left = hits.Where(h => known[h].Type is "INFO" or "DIAL" or "SCEN" or "DLBR").ToHashSet();
        if (left.Count == 0) return;
        try
        {
            foreach (var q in p.Mod.Quests)
            {
                if (left.Count == 0) return;
                var quest = "quest " + s.Link(new FormLink<IQuestGetter>(q.FormKey));
                foreach (var c in q.Scenes.Select(x => x.FormKey).Concat(q.DialogBranches.Select(x => x.FormKey)).Concat(q.DialogTopics.Select(x => x.FormKey)))
                    if (left.Remove(c)) known[c].In = quest;
                foreach (var t in q.DialogTopics)
                    foreach (var r in t.Responses)
                        if (left.Remove(r.FormKey))
                            known[r.FormKey].In = $"topic {s.Link(new FormLink<IDialogTopicGetter>(t.FormKey))}" +
                                                  $"{(t.Subtype == DialogTopic.SubtypeEnum.Custom ? "" : $" ({t.Subtype})")} of {quest}";
            }
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { result.NotChecked.Add($"the topics and quests of some lines in {p.FileName} ({Why(e)})"); }
    }

    // ---- which records to read ----

    /// <summary>Whether a copy can hold a stage check: it links the quest or one of the forms, or has a GetStage or
    /// GetStageDone whose quest is an alias, package data or empty (no link names that). A quest or worldspace is always
    /// read: its links would include those of every record inside it.</summary>
    static bool MayTest(IMajorRecordGetter rec, FormKey quest, Dictionary<FormKey, List<StageTest>> forms)
    {
        if (rec is IQuestGetter or IWorldspaceGetter) return true;
        // topics and cells list their children's links too; their children are read as records
        if (rec is not (IDialogTopicGetter or ICellGetter))
        {
            foreach (var l in rec.EnumerateFormLinks())
                if (l.FormKey == quest || forms.ContainsKey(l.FormKey)) return true;
            if (forms.Count > 0 && ScriptStructLinks.Of(rec).Any(l => forms.ContainsKey(l.FormKey))) return true;
        }
        bool any = false;
        ConditionWalker.ForEach(rec, c => any |= StageCondition(c, out var kind, out var key) && (kind != ConditionWalker.Kind.Link || key.IsNull || key == quest));
        return any;
    }

    /// <summary>Whether a condition is GetStage or GetStageDone, and what names its quest.</summary>
    static bool StageCondition(IConditionGetter c, out ConditionWalker.Kind kind, out FormKey key)
    {
        object? param = c.Data switch
        {
            IGetStageDoneConditionDataGetter d => d.FirstParameter,
            IGetStageConditionDataGetter g => g.FirstParameter,
            _ => null,
        };
        (kind, _, key, _) = ConditionWalker.Param(param);
        return param != null;
    }

    /// <summary>The condition forms whose winning copy tests the quest, with their tests.</summary>
    static Dictionary<FormKey, List<StageTest>> FormsOf(StageUsersSettings s, StageUsersResult result)
    {
        var forms = new Dictionary<FormKey, List<StageTest>>();
        foreach (var p in s.Plugins)
            try
            {
                foreach (var f in p.Mod.ConditionRecords)
                {
                    try
                    {
                        if (FieldCompare.IsPartial(f) && f.Conditions.Count == 0) continue;
                        var tests = f.IsDeleted ? [] : f.Conditions.Select(c => TestOf(c, s)).OfType<StageTest>().ToList();
                        if (tests.Count > 0) forms[f.FormKey] = tests; else forms.Remove(f.FormKey);
                    }
                    // the scan names the form when it links the quest; its users are what would be missed
                    catch (Exception e) when (Fatal.Recoverable(e)) { result.NotChecked.Add($"which records use {Name(f)} CNDF in {p.FileName} ({Why(e)})"); }
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { result.NotChecked.Add($"the condition forms in {p.FileName} ({Why(e)})"); }
        return forms;
    }

    // ---- one copy of a record ----

    /// <summary>The test a condition makes on the quest, or null when it makes none.</summary>
    static StageTest? TestOf(IConditionGetter c, StageUsersSettings s)
    {
        if (!StageCondition(c, out var kind, out var key) || kind != ConditionWalker.Kind.Link || key != s.Quest) return null;
        var value = (c as IConditionFloatGetter)?.ComparisonValue;
        var global = c is IConditionGlobalGetter g ? s.Link(g.ComparisonValue) : null;
        if (c.Data is IGetStageDoneConditionDataGetter d)
            return new StageTest(true, d.SecondParameter, c.CompareOperator, value, global, Words(c, s.Link));
        int? stage = value is { } v && v == MathF.Truncate(v) && Math.Abs(v) < 1e6f ? (int)v : null;
        return new StageTest(false, stage, c.CompareOperator, value, global, Words(c, s.Link));
    }

    /// <summary>A condition in words: SceneWords', and GetStage's own ("SQ_Quest [..] at stage 20 or later").</summary>
    static string Words(IConditionGetter c, Func<IFormLinkGetter, string> link)
    {
        if (c.Data is IGetStageConditionDataGetter && c is IConditionFloatGetter f && StageCondition(c, out var kind, out var key)
            && kind == ConditionWalker.Kind.Link && !key.IsNull)
        {
            var q = link(new FormLink<IQuestGetter>(key));
            var v = f.ComparisonValue.ToString(CultureInfo.InvariantCulture);
            switch (c.CompareOperator)
            {
                case CompareOperator.EqualTo: return $"{q} at stage {v}";
                case CompareOperator.NotEqualTo: return $"{q} not at stage {v}";
                case CompareOperator.GreaterThanOrEqualTo: return $"{q} at stage {v} or later";
                case CompareOperator.GreaterThan: return $"{q} past stage {v}";
                case CompareOperator.LessThanOrEqualTo: return $"{q} at stage {v} or earlier";
                case CompareOperator.LessThan: return $"{q} at a stage before {v}";
            }
        }
        return SceneWords.One(c, link);
    }

    static Found Read(IMajorRecordGetter rec, StageUsersSettings s, Dictionary<FormKey, List<StageTest>> forms)
    {
        var o = new Found();
        var self = (rec.FormKey, Type: Sig(rec), Id: string.IsNullOrEmpty(rec.EditorID) ? null : SafeText.OneLine(rec.EditorID));

        foreach (var p in FieldCompare.Fields(rec.GetType()))
        {
            var (field, shown) = (p.Name, Misread.NameOf(p));
            void Fail(string where, Exception e) => o.Failed.TryAdd(field, where == shown ? Why(e) : $"{where}: {Why(e)}");
            void Add(StageUse u) => (o.Uses.TryGetValue(field, out var l) ? l : o.Uses[field] = []).Add(u);

            void Conditions(IReadOnlyList<IConditionGetter> list, string where)
            {
                o.Conditions += list.Count;
                foreach (var part in DialogueLines.AndParts(list))
                {
                    string Part() => string.Join(" or ", part.Select(c => Words(c, s.Link)));
                    var tests = part.Select(c => TestOf(c, s)).OfType<StageTest>().ToList();
                    if (tests.Count > 0) Add(new StageUse(where, Part(), tests));
                    foreach (var c in part)
                    {
                        if (c.Data is IIsTrueForConditionFormConditionDataGetter && FormOf(c) is { } form && forms.TryGetValue(form, out var ft))
                            Add(new StageUse(where, Part(), ft, s.Link(new FormLink<IConditionRecordGetter>(form))));
                        if (StageCondition(c, out var kind, out var key) && (kind != ConditionWalker.Kind.Link || key.IsNull))
                            (o.Unknown.TryGetValue(field, out var l) ? l : o.Unknown[field] = [])
                                .Add(new StageUnknown(self.FormKey, self.Type, self.Id, where, Words(c, s.Link), (c.Data as IGetStageDoneConditionDataGetter)?.SecondParameter));
                    }
                }
            }

            void Walk(object? v, string where, int depth)
            {
                switch (v)
                {
                    case null or string: return;
                    case IConditionGetter c: Conditions([c], where); return;
                    case IEnumerable<IConditionGetter> cs: Conditions(cs.ToList(), where); return;
                    case IFormLinkGetter l:
                        if (forms.TryGetValue(l.FormKey, out var ft))
                        {
                            var name = s.Link(new FormLink<IConditionRecordGetter>(l.FormKey));
                            Add(new StageUse(where, $"uses the condition form {name}", ft, name));
                        }
                        return;
                    case IMajorRecordGetter: return;
                }
                if (depth > 40) return;
                if (v is IEnumerable e)
                {
                    int n = 0;
                    foreach (var x in e)
                    {
                        if (x == null || x.GetType().IsPrimitive) return;   // a list of numbers or bytes
                        try { Walk(x, Entry(where, x, n), depth + 1); }
                        catch (Exception err) when (Fatal.Recoverable(err)) { Fail(Entry(where, x, n), err); }
                        n++;
                    }
                    return;
                }
                var t = v.GetType();
                if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))   // a package's data inputs
                {
                    Walk(t.GetProperty("Value")!.GetValue(v), where, depth + 1);
                    return;
                }
                if (t.IsPrimitive || t.IsEnum || t.Namespace?.StartsWith("Mutagen.Bethesda.Starfield", StringComparison.Ordinal) != true) return;
                foreach (var np in Nested(t))
                {
                    var at = $"{where}{(where.EndsWith(')') ? " " : ".")}{Misread.NameOf(np)}";
                    try { Walk(np.GetValue(v), at, depth + 1); }
                    catch (Exception err) when (Fatal.Recoverable(err)) { Fail(at, err); }
                }
            }

            try { Walk(FieldCompare.Get(p, rec), shown, 0); }
            catch (Exception e) when (Fatal.Recoverable(e)) { Fail(shown, e); }
        }
        return o;
    }

    static readonly Dictionary<Type, PropertyInfo[]> nested = new();
    static PropertyInfo[] Nested(Type t) => nested.TryGetValue(t, out var ps) ? ps : nested[t] = FieldCompare.NestedProperties(t);

    static FormKey? FormOf(IConditionGetter c)
    {
        var (kind, empty, key, _) = ConditionWalker.Param(((IIsTrueForConditionFormConditionDataGetter)c.Data).FirstParameter);
        return kind == ConditionWalker.Kind.Link && !empty ? key : null;
    }

    /// <summary>A list entry's place: "Effects[2]" as find --full numbers it, with the number the game knows it by.</summary>
    static string Entry(string where, object x, int n)
    {
        var known = x switch
        {
            IQuestStageGetter s => $" (stage {s.Index})",
            IQuestObjectiveGetter o => $" (objective {o.Index})",
            IQuestObjectiveTargetGetter t => $" (alias {t.AliasID})",
            IScenePhaseGetter { Name: { Length: > 0 } name } => $" (\"{SafeText.OneLine(name)}\")",
            _ => "",
        };
        return $"{where}[{n}]{known}";
    }

    /// <summary>For tests and the real-data proof: how many conditions Read meets in a record.</summary>
    internal static int ConditionsMet(IMajorRecordGetter rec, StageUsersSettings s) => Read(rec, s, new()).Conditions;

    // ---- printing: text and JSON from the same result ----

    static string N(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";

    /// <summary>How often one stage is tested. Done: GetStageDone conditions on it. At: GetStage comparisons with it,
    /// by wording. Records: the records those are in. Conditions reached through a form are counted at the form.</summary>
    public sealed record StageCount(int Stage, bool? InQuest, int Done, SortedDictionary<string, int> At, int Records);

    static string OpText(CompareOperator op) => op switch
    {
        CompareOperator.EqualTo => "==", CompareOperator.NotEqualTo => "!=", CompareOperator.GreaterThan => ">",
        CompareOperator.GreaterThanOrEqualTo => ">=", CompareOperator.LessThan => "<", CompareOperator.LessThanOrEqualTo => "<=", _ => op.ToString(),
    };

    /// <summary>Every tested stage in order, with its counts, from the same rows the list prints.</summary>
    public static List<StageCount> Counts(StageUsersResult r)
    {
        var all = r.Users.SelectMany(u => u.Uses.Where(x => x.Form == null).SelectMany(x => x.Tests.Select(t => (User: u.FormKey, Test: t)))).ToList();
        return all.Where(x => x.Test.Stage != null).GroupBy(x => x.Test.Stage!.Value).OrderBy(g => g.Key).Select(g =>
        {
            var at = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var x in g.Where(x => !x.Test.Done)) at[OpText(x.Test.Op)] = at.GetValueOrDefault(OpText(x.Test.Op)) + 1;
            return new StageCount(g.Key, r.QuestHas(g.Key), g.Count(x => x.Test.Done), at, g.Select(x => x.User).Distinct().Count());
        }).ToList();
    }

    /// <summary>GetStage conditions whose compared number isn't a stage: a global, or not a whole number.</summary>
    static int NoStage(StageUsersResult r) => r.Users.Sum(u => u.Uses.Where(x => x.Form == null).Sum(x => x.Tests.Count(t => t.Stage == null)));

    /// <summary>The report. max: the records listed at most, also for the two lists of what isn't known (0: all).</summary>
    public static List<string> Lines(StageUsersResult r, int max)
    {
        if (r.Problem != null) return [r.Problem];
        var lines = new List<string> { $"{r.QuestName}{(r.Stage is { } st ? $", stage {st}" : ", tested stages")}" };
        if (r.Stage is { } asked)
        {
            if (r.QuestHas(asked) == false) lines.Add($"  note: the quest has no stage {asked}");
            var users = Cut(r.Users, max);
            string? type = null;
            foreach (var u in users)
            {
                if (u.Type != type) lines.Add($"  {type = u.Type}: {N(r.Users.Count(x => x.Type == u.Type), "record")}");
                lines.Add($"    {u.EditorId ?? "(no EditorID)"} [{u.FormKey}]{(u.In != null ? $" in {u.In}" : "")}, winner {u.Winner}{(u.Text != null ? $": \"{u.Text}\"" : "")}");
                foreach (var use in u.Uses.Where(x => x.Tests.Any(t => t.Concerns(asked))))
                {
                    var tests = use.Tests.Where(t => t.Concerns(asked)).ToList();
                    if (use.Form == null)
                        lines.Add($"      {use.Where}: {use.Words}: {string.Join("; ", tests.Select(t => t.Verdict(asked).Text))}");
                    else
                    {
                        lines.Add($"      {use.Where}: {use.Words}, a condition form that checks:");
                        foreach (var t in tests) lines.Add($"        {t.Words}: {t.Verdict(asked).Text}");
                    }
                }
                var others = Others(u, asked);
                if (others.Count > 0) lines.Add($"      also checks: {string.Join("; ", others)}");
            }
            More(lines, r.Users.Count, users.Count, "record");
        }
        else
        {
            foreach (var c in Counts(r))
            {
                var parts = new List<string>();
                if (c.Done > 0) parts.Add($"{N(c.Done, "GetStageDone check")}");
                parts.AddRange(c.At.Select(a => $"{N(a.Value, "check")} GetStage {a.Key} {c.Stage}"));
                lines.Add($"  stage {c.Stage}: {string.Join(", ", parts)}, in {N(c.Records, "record")}{(c.InQuest == false ? " (the quest has no such stage)" : "")}");
            }
            if (NoStage(r) is > 0 and var n) lines.Add($"  no stage number: {N(n, "GetStage check")} compared with a global or a number that is no stage");
        }
        if (r.Forms.Count > 0)
        {
            var through = r.Users.Count(u => u.Uses.Any(x => x.Form != null && x.Tests.Any(t => t.Concerns(r.Stage))));
            lines.Add($"  condition forms that check the quest: {string.Join(", ", r.Forms)}; {N(through, "record")} {(through == 1 ? "uses" : "use")} them" +
                      $"{(r.Stage != null ? " for this stage" : "")} (followed one level: a form that uses one of them is listed, its own users aren't)");
        }
        if (r.OnlyInOverridden > 0)
            lines.Add($"  note: {N(r.OnlyInOverridden, "more record")} {(r.OnlyInOverridden == 1 ? "checks" : "check")} it only in a copy a later plugin overrides");
        if (r.Unknown.Count > 0)
        {
            lines.Add($"  quest can't be told (an alias, package data or no quest): {N(r.Unknown.Count, "stage check")}, which may or may not be on this quest");
            var shown = Cut(r.Unknown, max);
            foreach (var u in shown) lines.Add($"    {u.EditorId ?? "(no EditorID)"} [{u.FormKey}] {u.Type}, {u.Where}: {u.Words}");
            More(lines, r.Unknown.Count, shown.Count, "check");
        }
        if (r.NotChecked.Count > 0)
        {
            lines.Add($"  not checked: {r.NotChecked.Count}");
            var shown = Cut(r.NotChecked, max);
            foreach (var x in shown) lines.Add($"    {x}");
            More(lines, r.NotChecked.Count, shown.Count, "item");
        }
        return lines;
    }

    /// <summary>The record's other checks on this quest's stages, in words.</summary>
    static List<string> Others(StageUser u, int asked) =>
        u.Uses.SelectMany(x => x.Tests).Where(t => !t.Concerns(asked)).Select(t => t.Words).Distinct().ToList();

    static List<T> Cut<T>(List<T> l, int max) => max == 0 ? l : l.Take(max).ToList();
    static void More(List<string> lines, int all, int shown, string what)
    {
        if (shown < all) lines.Add($"    ... and {N(all - shown, "more " + what)} (--max 0 lists them all)");
    }

    /// <summary>The RESULT line's text. What wasn't checked is in it, so an empty answer never reads as a sure one.</summary>
    public static string Summary(StageUsersResult r)
    {
        if (r.Problem != null) return r.Problem;
        var open = r.NotChecked.Count > 0 ? $"; {r.NotChecked.Count} not checked" : "";
        if (r.Unknown.Count > 0) open = $"; {N(r.Unknown.Count, "check")} whose quest can't be told{open}";
        return r.Stage is { } s
            ? $"{N(r.Users.Count, "record")} {(r.Users.Count == 1 ? "checks" : "check")} stage {s} of {r.QuestName}{open}"
            : $"{N(Counts(r).Count, "stage")} of {r.QuestName} tested by {N(r.Users.Count, "record")}{open}";
    }

    public static JsonObject Json(StageUsersResult r, int max)
    {
        var o = new JsonObject { ["quest"] = r.Quest.ToString(), ["questName"] = r.QuestName, ["stage"] = r.Stage, ["problem"] = r.Problem };
        if (r.Problem != null) return o;
        JsonArray Arr(IEnumerable<JsonNode> x) => new(x.Cast<JsonNode?>().ToArray());
        JsonObject Test(StageTest t)
        {
            var j = new JsonObject
            {
                ["function"] = t.Done ? "GetStageDone" : "GetStage", ["stage"] = t.Stage, ["operator"] = OpText(t.Op),
                ["value"] = t.Value is { } n && float.IsFinite(n) ? n : null,   // JSON has no NaN
                ["global"] = t.Global, ["words"] = t.Words,
            };
            if (r.Stage is { } s)
            {
                var v = t.Concerns(s) ? t.Verdict(s) : (Text: null, Holds: null);
                j["asked"] = v.Text;
                j["trueAtStage"] = v.Holds;
            }
            return j;
        }
        o["questHasStage"] = r.Stage is { } a ? r.QuestHas(a) : null;
        if (r.Stage == null)
            o["stages"] = Arr(Counts(r).Select(c => new JsonObject
            {
                ["stage"] = c.Stage, ["inQuest"] = c.InQuest, ["getStageDone"] = c.Done,
                ["getStage"] = new JsonObject(c.At.Select(x => KeyValuePair.Create(x.Key, (JsonNode?)x.Value))), ["records"] = c.Records,
            }));
        var users = Cut(r.Users, max);
        o["total"] = r.Users.Count;
        o["listed"] = users.Count;
        o["records"] = Arr(users.Select(u => new JsonObject
        {
            ["formKey"] = u.FormKey.ToString(), ["type"] = u.Type, ["editorId"] = u.EditorId, ["winner"] = u.Winner, ["in"] = u.In, ["text"] = u.Text,
            ["checks"] = Arr(u.Uses.Select(x => new JsonObject
            {
                ["where"] = x.Where, ["words"] = x.Words, ["conditionForm"] = x.Form, ["tests"] = Arr(x.Tests.Select(Test)),
            })),
        }));
        o["conditionForms"] = Arr(r.Forms.Select(f => (JsonNode)f!));
        o["onlyInOverridden"] = r.OnlyInOverridden;
        o["questUnknown"] = Arr(r.Unknown.Select(u => new JsonObject
        {
            ["formKey"] = u.FormKey.ToString(), ["type"] = u.Type, ["editorId"] = u.EditorId, ["where"] = u.Where, ["words"] = u.Words,
        }));
        o["notChecked"] = Arr(r.NotChecked.Select(x => (JsonNode)x!));
        return o;
    }
}
