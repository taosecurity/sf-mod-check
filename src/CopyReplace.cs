// `sf-mod-check copy --into --overwrite` (0.43.0): the copies that take the place of a record the --into plugin has already.
// What can't be replaced is left out and named (CantReplace). CopyMerge puts the others in the places of the old ones, and CopyProof compares each with the
// donor's. What changed is what `diff` says about the two files (Compare). Other records of the plugin can name a part of a replaced record by its number,
// such as an alias of a quest. The record is replaced all the same, and a WARNING names each of them (FindLost).
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

/// <summary>A record of the --into plugin that names parts of a replaced record by numbers which the new version doesn't have, or has for another part.</summary>
/// <param name="Parts">the parts, such as "alias 50"</param>
sealed record LostParts(string Type, string? EditorId, FormKey Key, List<string> Parts)
{
    public override string ToString() => $"{CopyRecords.Shown(Type, EditorId, Key)} ({string.Join(", ", Parts)})";
}

/// <summary>--into: a copied override that lacks fields which the version of a later master has.</summary>
sealed record OlderCopy(CopiedRecord Copy, string Master, string Fields);

static class CopyReplace
{
    public const string Option = "--overwrite";

    /// <summary>The records among these that can't take the place of the --into plugin's version, each with the reason.</summary>
    public static IEnumerable<(CopiedRecord Record, string Why)> CantReplace(List<CopiedRecord> chosen, LinkPlaces.Source donor, CopyTarget target, Func<string, string?> find)
    {
        var into = SafeText.OneLine(target.Name);
        long Old(CopiedRecord r) => target.Find(r.Key)!.Value.Offset;
        var groups = CopyProof.Groups(target.FilePath, chosen.Select(Old).ToHashSet());
        string? Elsewhere(CopiedRecord r) => OtherPlace(r.Groups.Select(g => Place(g, n => PluginEdit.KeyFor(donor.Ids, n))).ToList(), groups[Old(r)].Select(g => Place(g, target.KeyOf)).ToList());
        var twice = target.Records.GroupBy(target.KeyOf).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        // a master can hold a record in another master's range (an injected one)
        var others = chosen.Where(r => !donor.Exists(r.Key.ModKey.FileName, r.Key.ID)).Select(r => r.Key).ToHashSet();
        foreach (var m in target.Masters.TakeWhile(_ => others.Count > 0))
            if (others.Any(k => k.ModKey != ModKey.FromFileName(m)) && Index(find(m)!, find).Records is var held)
                others.RemoveWhere(k => held.ContainsKey(new(k.ModKey.FileName.String.ToLowerInvariant(), k.ID)));
        foreach (var r in chosen)
            if (twice.Contains(r.Key)) yield return (r, $"{into} holds it more than once; run `sf-mod-check check` on {into}, and leave only one of them in it");
            else if (r.Rec.Sig == "NAVM") yield return (r, $"{into} holds this navmesh too, and the game's navmesh map goes with the version it has; replace it in the Creation Kit");
            else if (others.Contains(r.Key)) yield return (r, $"no master holds it, so {into} adds it itself, and {Option} replaces only a record that {into} changes");
            else if (Elsewhere(r) is { } place) yield return (r, $"{into} has it in another {place}, and copy doesn't move a record; move it in the Creation Kit");
    }

    /// <summary>What to do about records that the --into plugin holds, without the option: it is advised only when it can replace one of them.</summary>
    public static string Advice(List<CopiedRecord> held, LinkPlaces.Source donor, CopyTarget target, Func<string, string?> find)
    {
        var cant = CantReplace(held, donor, target, find).GroupBy(c => c.Why, c => c.Record.Shown).Select(g => (Why: g.Key, Records: g.ToList())).ToList();
        int can = held.Count - cant.Sum(c => c.Records.Count);
        var advice = can == 0 ? "Name only records it doesn't hold."
            : $"Add {Option} to replace {SafeText.OneLine(target.Name)}'s version of {(can < held.Count ? $"{can} of them" : can == 1 ? "it" : "them")}, or name only records it doesn't hold.";
        return string.Join(" ", cant.Select(c => $"{Option} can't replace {c.Records[0]}{(c.Records.Count > 1 ? $" and {c.Records.Count - 1} more" : "")}: {c.Why}.").Prepend(advice));
    }

    /// <summary>A group by what its label means. The two groups of a cell's objects count as one: an object goes into the one for its persistent flag.</summary>
    static (int Type, FormKey Of, uint Label) Place((int Type, uint Label) group, Func<uint, FormKey> key) =>
        PluginEdit.FormIdGroups.Contains(group.Type) ? (group.Type == 9 ? 8 : group.Type, key(group.Label), 0) : (group.Type, default, group.Label);

    /// <summary>What differs between the places of a record in two plugins, or null.</summary>
    static string? OtherPlace(List<(int Type, FormKey Of, uint Label)> a, List<(int Type, FormKey Of, uint Label)> b) => a.SequenceEqual(b) ? null
        : a.Except(b).Concat(b.Except(a)).FirstOrDefault(g => g.Type is 1 or 6 or 7 or 10).Type switch { 1 => "worldspace", 6 => "cell", 7 => "topic", 10 => "quest", _ => "block of cells" };

    public static RecordIndex Index(string path, Func<string, string?> find) =>
        RecordIndex.Build(path, m => find(m) is { } p ? RawHeader.Read(p) : null, out var error) ?? throw new InvalidDataException(error);

    /// <summary>Tells each copy that replaces a record which fields changed by that, as `diff` names them. Returns the records whose stored bytes changed.</summary>
    /// <param name="has">the new file, under the --into plugin's name; only the replaced records stay in it</param>
    public static HashSet<RecKey> Compare(CopyTarget target, List<CopiedRecord> replacing, RecordIndex has, Func<string, string?> find, Func<CopiedRecord, uint> newId)
    {
        var was = Index(target.FilePath, find);
        var byKey = replacing.ToDictionary(c => has.KeyOf(newId(c), out _));
        foreach (var index in new[] { was, has })
            foreach (var other in index.Records.Keys.Where(k => !byKey.ContainsKey(k)).ToList()) index.Records.Remove(other);
        var d = PluginDiff.Compare(was, has);
        var changed = d.Changed.Select(c => c.Key).ToHashSet();
        DiffFields.Apply(d, target.Name, newMaster: find, links: true);
        foreach (var c in replacing) c.Changes = [];
        foreach (var c in d.Changed) byKey[c.Key].Changes = c.NotCompared != null ? null : c.FieldNames.ToList();
        return changed;
    }

    /// <summary>Counts what stays under each replaced record: the records of the --into plugin that aren't replaced with it.</summary>
    public static void CountStaying(CopyTarget target, List<CopiedRecord> replacing)
    {
        if (!replacing.Exists(c => c.Rec.Sig is "WRLD" or "CELL" or "DIAL" or "QUST")) return;
        var above = replacing.ToDictionary(c => c.Key);
        var groups = CopyProof.Groups(target.FilePath);
        foreach (var rec in target.Records.Where(r => !above.ContainsKey(target.KeyOf(r))))
            foreach (var of in groups[rec.Offset].Where(g => PluginEdit.ChildGroups.Contains(g.Type)).Select(g => target.KeyOf(g.Label)))
                if (above.TryGetValue(of, out var parent)) parent.Staying.Add(rec);
    }

    // ---- numbers that name a part of a replaced record ----

    /// <summary>The parts of a record that others name by number, each with its name when it has one that counts: another alias under the same number is another part.</summary>
    static Dictionary<(string Kind, long Number), string?> PartsOf(IMajorRecordGetter? r)
    {
        var parts = new Dictionary<(string, long), string?>();
        switch (r)
        {
            case IQuestGetter q:
                foreach (var id in Rules.AliasIds(q)) parts.TryAdd(("alias", id), null);
                foreach (var a in q.Aliases ?? [])
                    if (a is IQuestReferenceAliasGetter f) parts[("alias", f.ID)] = f.Name;
                    else if (a is IQuestLocationAliasGetter l) parts[("alias", l.ID)] = l.Name;
                    else if (a is IQuestCollectionAliasGetter c) foreach (var e in c.Collection) parts[("alias", e.ReferenceAlias.ID)] = e.ReferenceAlias.Name;
                foreach (var s in q.Stages) parts.TryAdd(("stage", s.Index), null);
                break;
            case ISceneGetter s:
                for (int i = 0; i < (s.Phases?.Count ?? 0); i++) parts.Add(("phase", i), null);
                foreach (var a in s.Actions ?? []) if (a.Index is { } index) parts.TryAdd(("action", index), null);
                break;
            case IPerkGetter p:
                for (int i = 1; i <= (p.Ranks?.Count ?? 0); i++) parts.Add(("rank", i), null);
                break;
        }
        return parts;
    }

    /// <summary>The parts of other records that a record names by number.</summary>
    /// <param name="questOf">the quest of a line's topic</param>
    static IEnumerable<(FormKey Of, string Kind, long Number)> Named(IMajorRecordGetter rec, Func<FormKey, FormKey> questOf)
    {
        var quest = rec switch { IQuestGetter q => q.FormKey, ISceneGetter s => s.Quest.FormKey, IDialogResponsesGetter i => questOf(i.FormKey), IPackageGetter p => p.OwnerQuest.FormKey, _ => default };
        var found = new List<(FormKey, string, long)>();
        void Add(FormKey of, string kind, long? number) { if (number >= 0) found.Add((of, kind, number.Value)); }
        void Looks(IHeadTrackingGetter? at) { foreach (var alias in at?.Aliases ?? []) Add(quest, "alias", alias); }
        ConditionWalker.ForEach(rec, c =>
        {
            foreach (var (id, _) in Rules.ConditionAliases(c)) Add(quest, "alias", id);
            FormKey Key(object? parameter) => ConditionWalker.Param(parameter) is { Kind: ConditionWalker.Kind.Link, Key: var key } ? key : default;
            if (c.Data is IGetStageDoneConditionDataGetter done) Add(Key(done.FirstParameter), "stage", done.SecondParameter);
            if (c.Data is IGetStageConditionDataGetter at && c is IConditionFloatGetter { CompareOperator: CompareOperator.EqualTo, ComparisonValue: var stage }) Add(Key(at.FirstParameter), "stage", (long)stage);
            if (c.Data is IIsSceneActionCompleteConditionDataGetter complete) Add(Key(complete.FirstParameter), "action", complete.SecondParameter);
            if (c.Data is IGetSceneActionPercentConditionDataGetter percent) Add(Key(percent.FirstParameter), "action", percent.SecondParameter);
        });
        foreach (var (entry, _) in ScriptStructLinks.Entries(rec))
            foreach (var p in CopyField.Inside("", entry).Select(p => p.Value).OfType<IScriptObjectPropertyGetter>()) Add(p.Object.FormKey, "alias", p.Alias);
        switch (rec)
        {
            case ISceneGetter s:
                foreach (var a in s.Actors) Add(quest, "alias", (int)a.ID);
                foreach (var set in (s.Phases ?? []).Select(p => p.PhaseSetParentQuestStage).Append(s.SetParentQuestStage)) { Add(quest, "stage", set?.OnBegin); Add(quest, "stage", set?.OnEnd); }
                foreach (var a in s.Actions ?? [])
                {
                    Add(quest, "alias", a.AliasID);
                    Looks(a is IDialogueSceneActionGetter says ? says.HNAM : (a as IPlayerDialogueSceneActionGetter)?.HNAM);
                    if (a is IPlayerDialogueSceneActionGetter talk)
                    {
                        Add(quest, "alias", talk.DialogueTargetActor);
                        foreach (var x in talk.DialogueList ?? []) if (x.StartScene.FormKeyNullable is { } other) Add(other, "phase", x.PhaseIndex);
                    }
                    if (a is IStartSceneActionGetter starts)
                        foreach (var x in starts.StartScenes ?? []) { Add(x.LCEPScene.FormKey, "phase", x.INTTPhaseIndex); Add(x.STSCScene.FormKey, "phase", x.ACTVPhaseIndex); }
                }
                break;
            case IDialogResponsesGetter i:
                foreach (var line in i.Responses) Looks(line.HeadTracking);
                Add(quest, "stage", i.SetParentQuestStage?.OnBegin);
                Add(quest, "stage", i.SetParentQuestStage?.OnEnd);
                break;
            case IQuestGetter q:
                foreach (var a in q.Aliases ?? [])
                {
                    if (a is IQuestReferenceAliasGetter { External: { } reference }) Add(reference.Quest.FormKey, "alias", reference.AliasID);
                    if (a is IQuestLocationAliasGetter { ExternalAliasLocation: { } location }) Add(location.Quest.FormKey, "alias", location.AliasID);
                }
                break;
            case IPackageGetter p:
                foreach (var data in p.Data.Values)
                {
                    if (data is IPackageDataTargetGetter { Target: IPackageTargetAliasGetter alias }) Add(quest, "alias", alias.Alias);
                    if (data is IPackageDataLocationGetter { Location.Target: ILocationFallbackGetter { Type: LocationTargetRadius.LocationType.AliasForReference or LocationTargetRadius.LocationType.AliasForLocation or LocationTargetRadius.LocationType.AliasForCollection } near }) Add(quest, "alias", near.Data);
                }
                break;
            case ISpeechChallengeGetter c:
                Add(c.Quest.FormKey, "stage", c.QuestStageOnWin);
                Add(c.Quest.FormKey, "stage", c.QuestStageOnLoss);
                break;
            case IPerkGetter p:
                foreach (var e in (p.Ranks ?? []).SelectMany(r => r.Effects).OfType<IPerkQuestEffectGetter>()) Add(e.Quest.FormKey, "stage", e.Stage);
                break;
            case IConstructibleObjectGetter o:
                foreach (var x in o.RequiredPerks ?? []) Add(x.Perk.FormKey, "rank", x.Rank);
                break;
            case INpcGetter n:
                foreach (var x in n.Perks ?? []) Add(x.Perk.FormKey, "rank", x.Rank);
                break;
        }
        return found;
    }

    /// <summary>Tells each copy that replaces a quest, scene or perk which records that stay name a part by a number that is no part of the new version, or another one.</summary>
    /// <param name="into">the --into plugin's file</param>
    /// <param name="made">the new file, under the same name</param>
    public static void FindLost(List<CopiedRecord> copied, string into, string made, List<string> folders)
    {
        var replacing = copied.Where(c => c.Replaces && c.Rec.Sig is "QUST" or "SCEN" or "PERK").ToDictionary(c => c.Key);
        if (replacing.Count == 0) return;
        using var game = new BuildKit.GameData(folders[^1], folders.SkipLast(1));
        foreach (var m in RawHeader.Read(made)!.Masters) game.Open(m);
        using var was = ReadRepair.OpenPastUnknown(into, game.ReadParams());
        using var now = ReadRepair.OpenPastUnknown(made, game.ReadParams());
        var gone = copied.Select(c => c.Key).ToHashSet();
        IEnumerable<IMajorRecordGetter> Replaced(IStarfieldModGetter mod) => mod.EnumerateMajorRecords<IQuestGetter>().Concat<IMajorRecordGetter>(mod.EnumerateMajorRecords<ISceneGetter>()).Concat(mod.EnumerateMajorRecords<IPerkGetter>())
            .Where(r => replacing.ContainsKey(r.FormKey));
        // a partial form has the parts of the last master's version that isn't one too (Rules.FullQuest)
        Dictionary<FormKey, Dictionary<(string Kind, long Number), string?>> PartsIn(IStarfieldModGetter mod, string file)
        {
            var (parts, partial) = (new Dictionary<FormKey, Dictionary<(string, long), string?>>(), new HashSet<FormKey>());
            foreach (var r in Replaced(mod))
            {
                parts[r.FormKey] = PartsOf(r);
                if (Rules.IsPartial(r)) partial.Add(r.FormKey);
            }
            foreach (var m in Enumerable.Reverse(RawHeader.Read(file)!.Masters).TakeWhile(_ => partial.Count > 0))
                foreach (var r in Replaced(game.Open(m)).Where(r => !Rules.IsPartial(r) && partial.Remove(r.FormKey)))
                    foreach (var (part, name) in PartsOf(r)) parts[r.FormKey].TryAdd(part, name);
            return parts;
        }
        var (before, after) = (PartsIn(was, into), PartsIn(now, made));
        var lost = new Dictionary<FormKey, HashSet<(string Kind, long Number)>>();
        foreach (var (key, has) in after)
        {
            var without = before[key].Where(p => !has.TryGetValue(p.Key, out var name) || name != p.Value).Select(p => p.Key).ToHashSet();
            if (without.Count > 0) lost[key] = without;
        }
        if (lost.Count == 0) return;
        var topics = new Dictionary<FormKey, FormKey>();
        foreach (var q in was.EnumerateMajorRecords<IQuestGetter>())
            foreach (var line in q.DialogTopics.SelectMany(t => t.Responses)) topics.TryAdd(line.FormKey, q.FormKey);   // a partial form of a topic may not name its quest
        foreach (var r in was.EnumerateMajorRecords().Where(r => !gone.Contains(r.FormKey)))
            foreach (var of in Named(r, line => topics.GetValueOrDefault(line)).Where(n => lost.GetValueOrDefault(n.Of)?.Contains((n.Kind, n.Number)) == true).Distinct().GroupBy(n => n.Of))
                replacing[of.Key].Lost.Add(new(Checker.SigOf(r)!, r.EditorID, r.FormKey, of.Select(n => $"{n.Kind} {n.Number}").ToList()));
    }

    /// <summary>The warning about them.</summary>
    public static IEnumerable<string> LostWarnings(List<CopiedRecord> copied, string donor, string into) => copied.Where(c => c.Lost.Count > 0).Select(c =>
    {
        foreach (var l in c.Lost) Log.Write($"copy: {c.Shown}: named by {l}");
        bool one = c.Lost.Count == 1;
        return $"{c.Shown} is {donor}'s version now, and {(one ? "a record" : $"{c.Lost.Count} records")} of {into} {(one ? "names" : "name")} a part by a number that this version doesn't have, or has for another part: "
            + $"{string.Join("; ", c.Lost.Take(LongList.Listed))}{(c.Lost.Count > LongList.Listed ? $"; and {c.Lost.Count - LongList.Listed} more, which --json and --log name" : "")}. Give {(one ? "it" : "them")} another number, or copy again without {CopyRecords.Shown(c.Rec.Sig, c.EditorId, c.Key)}.";
    });

    /// <summary>The copied override that is an older version than a master's, from the gap proof's message about it; null for any other message.</summary>
    /// <param name="copied">the copied overrides by their numbers in the new file</param>
    public static OlderCopy? Older(string message, IReadOnlyDictionary<uint, CopiedRecord> copied) =>
        Regex.Match(message, @"^\w{4} ([0-9A-F]{8}) \((.+?\.es[mpl])( .*)?\): fields the master has but this plugin lacks: (.+)$", RegexOptions.IgnoreCase) is { Success: true } m
        && copied.TryGetValue(Convert.ToUInt32(m.Groups[1].Value, 16), out var r) ? new(r, m.Groups[2].Value, m.Groups[4].Value) : null;

    /// <summary>The warnings about them, one for each master.</summary>
    public static IEnumerable<string> OlderWarnings(List<OlderCopy> older, string donor) => older.GroupBy(o => o.Master).Select(g =>
    {
        var some = g.ToList();
        if (some is [var one]) return $"{one.Copy.Shown} is {donor}'s version now, which lacks fields that the version of {g.Key} has: {one.Fields}. If that isn't on purpose, copy the record from {g.Key}.";
        foreach (var o in some) Log.Write($"copy: {o.Copy.Shown} lacks fields that the version of {g.Key} has: {o.Fields}");
        return $"{some.Count} records are {donor}'s versions now, which lack fields that the versions of {g.Key} have: {string.Join("; ", some.Take(LongList.Listed).Select(o => $"{o.Copy.Shown} ({o.Fields})"))}"
            + $"{(some.Count > LongList.Listed ? $"; and {some.Count - LongList.Listed} more, which --log names" : "")}. If that isn't on purpose, copy the records from {g.Key}.";
    });

    /// <summary>The key that a record of the --into plugin has in the new file: one of its own gets the new file's name.</summary>
    /// <param name="into">its name; a key has the extension in small letters, whatever the file has</param>
    public static FormKey InNew(FormKey key, string into, string outName) => key.ModKey == ModKey.FromFileName(into) ? new(ModKey.FromFileName(outName), key.ID) : key;

    /// <summary>Whether a check ERROR only says what such a warning says: a scene uses an alias that the replaced quest had.</summary>
    /// <param name="inNew">a record's key under the new file's name, which the error has</param>
    public static bool IsLost(string error, List<CopiedRecord> copied, Func<FormKey, FormKey> inNew) =>
        Regex.Match(error, @"^scenes: .* alias (\d+), which its quest .*\[QUST:([^\]]+)\] doesn't have$") is { Success: true } m
        && copied.Any(c => inNew(c.Key).ToString().Equals(m.Groups[2].Value, StringComparison.OrdinalIgnoreCase) && c.Lost.Any(l => l.Type == "SCEN" && error.Contains(inNew(l.Key).ToString(), StringComparison.OrdinalIgnoreCase) && l.Parts.Contains("alias " + m.Groups[1].Value)));
}
