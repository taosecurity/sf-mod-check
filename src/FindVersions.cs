// sf-mod-check find --versions (0.20.0): every copy of one record in load order, and what each copy changes against
// the copy it was built on. The base for each field is picked as conflict picks it (ConflictAnalyzer.cs, the base loop
// after "The version the record starts from"); that loop is copied here, not shared, so conflict's output can't change.
// A test (FindVersionsTests) checks both pick the same base. Text and JSON both print from VersionInfo.
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One changed value of a copy. Base: the plugin whose copy the field was compared with ("" when none had it).</summary>
public sealed record VersionChange(string Field, string Path, string Kind, string Before, string After, string Base)
{
    /// <summary>(0.37.1) The end of After that is no part of the value (DetailLine.Note).</summary>
    public string Note { get; init; } = "";
}

/// <summary>One copy of the record, in load order.</summary>
public sealed class VersionInfo
{
    public required string Plugin;
    public required int Index;
    public bool Winner, Partial;
    /// <summary>"defines" (the record's own plugin, or the BlueprintShips file that adds it), "first" (the first copy
    /// here, with no base), or null for an override.</summary>
    public string? Role;
    /// <summary>The latest earlier copy among this copy's masters (record level), or null.</summary>
    public string? BuiltOn;
    /// <summary>"official", "parent" or "identical" when the copy changes nothing; "unused" when it changes only what the
    /// game doesn't use (0.38.0, PartialQuest); null otherwise.</summary>
    public string? NoChanges;
    public List<VersionChange> Changes = new();
    public int NotShown;
    public List<string> Unreadable = new();
    /// <summary>(0.38.0) The script property values this copy, a partial quest, sets and the game doesn't use.</summary>
    public List<UnusedValue> Unused = new();
    /// <summary>Earlier mod copies that changed something and whose plugin isn't among this copy's masters.</summary>
    public List<string> MissingMasters = new();
    /// <summary>(0.41.0) How bad the record's conflict is, and this copy's part in it (ConflictClasses). RecordClass is the
    /// same in every copy of the record.</summary>
    public CopyClass Class;
    public RecordClass RecordClass;
}

public static class RecordVersions
{
    /// <summary>Each value in a text change line is cut at this many characters (JSON keeps TriageDetail's 2000).</summary>
    public const int MaxTextValue = 300;

    /// <summary>(0.37.0) What the copies of these records change in fields Mutagen doesn't know or reads as empty, compared in the
    /// plugin files with the copy each is built on. All records at once: every plugin is read through once.</summary>
    /// <param name="whole">no value is cut (--max 0)</param>
    internal static Dictionary<IMajorRecordGetter, ItmFields.Change> Stored(IEnumerable<List<(PluginInfo Plugin, IMajorRecordGetter Rec)>> records, LoadOrderSetup lo, bool whole = false)
    {
        var candidates = new List<ItmFields.Candidate>();
        var holders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // by name: Mutagen compares two plugins by what they hold
        foreach (var copies in records.Where(c => c.Select(v => v.Rec.GetType()).Distinct().Count() == 1))
            foreach (var (plugin, rec) in copies)
            {
                var masters = SummaryCommand.MasterClosure(plugin, lo).Select(m => ModKey.FromFileName(m)).ToHashSet();
                if (copies.LastOrDefault(v => !ReferenceEquals(v.Plugin, plugin) && masters.Contains(v.Plugin.Mod.ModKey)) is not { Rec: { } master }) continue;
                candidates.Add(new(plugin.FileName, rec, master, masters));
                holders.UnionWith(copies.Select(v => v.Plugin.FileName));
            }
        var found = new Dictionary<IMajorRecordGetter, ItmFields.Change>(ReferenceEqualityComparer.Instance);
        if (candidates.Count > 0)
            foreach (var c in ItmFields.Find(candidates, ItmFields.Sources(lo.Plugins, p => holders.Contains(p.FileName)), whole)) found[c.Of.Copy] = c;
        return found;
    }

    internal static bool Localized(PluginInfo p) => (Convert.ToInt64(p.Mod.ModHeader.Flags) & 0x80) != 0;

    /// <summary>Two copies' values of a packed field (PackedData.IsField) opened, where one of them can be; else as they are.</summary>
    /// <param name="ofA">the copy that holds a</param>
    internal static (object? A, object? B, bool Opened) OpenPacked(System.Reflection.PropertyInfo field, object? a, object? b, Func<(PluginInfo Plugin, IMajorRecordGetter Rec)> ofA, Func<(PluginInfo Plugin, IMajorRecordGetter Rec)> ofB)
    {
        object? Stored(object? v, Func<(PluginInfo Plugin, IMajorRecordGetter Rec)> of) => v is HiddenCompare.Named ? field.GetValue(of().Rec) : v;
        var (x, y) = PackedData.OpenBoth(Stored(a, ofA), Stored(b, ofB), v => PackedData.OpenField(ofA(), field.Name, v), v => PackedData.OpenField(ofB(), field.Name, v));
        return x is PackedGroup || y is PackedGroup ? (x, y, true) : (a, b, false);
    }

    /// <summary>The copies' versions. plugins: the whole load order read (for the masters at any depth).
    /// typesDiffer: the copies have different record types, so nothing is compared.</summary>
    /// <param name="stored">what differs only in the plugin files, by copy (Stored)</param>
    /// <param name="all">keep every change (--max 0), not only TriageDetail.MaxPerRecord of each copy</param>
    internal static List<VersionInfo> Compare(FormKey formKey, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> versions,
                                            IReadOnlyList<PluginInfo> plugins, out bool typesDiffer,
                                            IReadOnlyDictionary<IMajorRecordGetter, ItmFields.Change>? stored = null, bool all = false)
    {
        var byName = new Dictionary<string, PluginInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in plugins) byName.TryAdd(p.FileName, p);
        var allMasters = new Dictionary<ModKey, HashSet<ModKey>>();
        HashSet<ModKey> MastersOf(PluginInfo p)
        {
            if (allMasters.TryGetValue(p.Mod.ModKey, out var set)) return set;
            set = new HashSet<ModKey>();
            allMasters[p.Mod.ModKey] = set;   // set before the walk, so a master loop can't recurse forever
            foreach (var m in p.Masters)
                if (byName.TryGetValue(m, out var mp) && mp.Mod.ModKey != p.Mod.ModKey) { set.Add(mp.Mod.ModKey); set.UnionWith(MastersOf(mp)); }
            return set;
        }

        int n = versions.Count;
        var infos = versions.Select((v, i) => new VersionInfo
        {
            Plugin = v.Plugin.FileName, Index = v.Plugin.Index, Winner = i == n - 1, Partial = FieldCompare.IsPartial(v.Rec),
        }).ToList();
        typesDiffer = false;
        if (n == 0) return infos;
        var recType = versions[0].Rec.GetType();
        if (versions.Any(v => v.Rec.GetType() != recType))
        {
            typesDiffer = true;
            for (int i = 0; i < n; i++) (infos[i].RecordClass, infos[i].Class) = (RecordClass.Unclear, i == 0 ? CopyClass.Original : CopyClass.Unclear);
            return infos;
        }

        // the copy the record starts from: 0, or the BlueprintShips file that adds it when a mod's copy loads before it
        // (ConflictAnalyzer's `origin`, 0.12.0)
        int origin = 0;
        for (int j = 1; j < n && origin == 0; j++)
            if (versions[j].Plugin.Mod.ModKey == formKey.ModKey && versions[0].Plugin.Mod.ModKey != formKey.ModKey
                && LoadOrderSetup.IsBlueprint(versions[j].Plugin.FileName)) origin = j;
        bool firstHasNoBase = versions[origin].Plugin.Mod.ModKey != formKey.ModKey;
        infos[origin].Role = firstHasNoBase ? "first" : "defines";

        var fields = FieldCompare.Fields(recType);
        int nf = fields.Length;
        var quest = PartialQuest.Of(versions, PartialQuest.Say);   // 0.38.0, as conflict has it
        var vals = new object?[n, nf];
        var prov = new bool[n, nf];
        var unreadable = new HashSet<int>[n];
        for (int i = 0; i < n; i++)
        {
            unreadable[i] = new();
            for (int f = 0; f < nf; f++)
            {
                try { prov[i, f] = FieldCompare.Compared(quest, i, versions[i].Rec, fields[f], out vals[i, f]); }
                catch (Exception e) when (Fatal.Recoverable(e)) { unreadable[i].Add(f); infos[i].Unreadable.Add($"{Misread.NameOf(fields[f])} (couldn't be compared: {e.GetType().Name})"); }
            }
        }

        var untold = versions.Select(v => MissingTexts.In(v.Rec) && MissingTexts.Of(v.Plugin.Mod)).ToArray();   // 0.43.0: a copy whose plugin's string files weren't found
        int BaseAt(int i, int f, HashSet<ModKey> masters) => BaseIn(i, j => prov[j, f], masters);
        int BaseIn(int i, Func<int, bool> gives, HashSet<ModKey> masters)   // the base loop as conflict has it
        {
            for (int j = n - 1; j > i; j--)
                if (gives(j) && LoadOrderSetup.IsBlueprint(versions[j].Plugin.FileName) && masters.Contains(versions[j].Plugin.Mod.ModKey)) return j;
            if (i < origin) return gives(origin) ? origin : -1;
            for (int j = i - 1; j >= 0; j--)
                if (gives(j) && masters.Contains(versions[j].Plugin.Mod.ModKey)) return j;
            return -1;
        }
        var changed = new bool[n];   // the copy changed some field on purpose (not only translations)
        var meantTo = new bool[n, nf];   // which ones, and what is needed beside them for the classes (0.41.0)
        var (scripts, unread) = (new QuestChange?[n], new bool[n]);
        unread[origin] = infos[origin].Unreadable.Count > 0;
        for (int i = 0; i < n; i++)
        {
            if (i == origin) continue;
            var masters = MastersOf(versions[i].Plugin);
            // record level "built on": a later BlueprintShips master, else the origin for a copy before it, else the
            // latest earlier copy among its masters
            int rb = -1;
            for (int j = n - 1; j > i && rb < 0; j--)
                if (LoadOrderSetup.IsBlueprint(versions[j].Plugin.FileName) && masters.Contains(versions[j].Plugin.Mod.ModKey)) rb = j;
            if (rb < 0 && i < origin) rb = origin;
            for (int j = i - 1; j >= 0 && rb < 0; j--)
                if (masters.Contains(versions[j].Plugin.Mod.ModKey)) rb = j;
            infos[i].BuiltOn = rb >= 0 ? versions[rb].Plugin.FileName : null;

            var detail = new TriageDetail { WholeValues = true, Limit = all ? int.MaxValue : TriageDetail.MaxPerRecord, Packed = true };   // Lines and Json cut the values
            var opened = false;   // whether the values in its REFL are shown (0.42.0)
            var meant = scripts[i] = quest?.Meant(i, gives => BaseIn(i, gives, masters));   // 0.38.0: what the copy changes in such a quest's script data
            for (int f = 0; f < nf; f++)
            {
                var script = fields[f].Name == PartialQuest.Field ? meant : null;
                if (!(script != null ? quest!.GivesRest(i) : prov[i, f]) || unreadable[i].Contains(f)) continue;
                int b = script?.Base ?? BaseAt(i, f, masters);
                var baseVal = script != null ? script.Before : b >= 0 ? vals[b, f] : null;
                var value = script != null ? script.After : vals[i, f];
                if (PackedData.IsField(fields[f].Name, fields[f].PropertyType))
                {
                    (baseVal, value, var shown) = OpenPacked(fields[f], baseVal, value, () => versions[b], () => versions[i]);
                    opened |= shown;
                }
                int unknown = untold[i] ? i : b >= 0 && untold[b] ? b : -1;   // a copy whose texts aren't known: they are left out, and the copy says so
                if (unknown >= 0 && MissingTexts.NotCompared(versions[unknown].Plugin.FileName) is var said && !infos[i].Unreadable.Contains($"{versions[unknown].Plugin.FileName}: {said}"))
                    infos[i].Unreadable.Add($"{versions[unknown].Plugin.FileName}: {said}");
                bool same;
                try { same = (unknown >= 0 ? DeepCompare.ConflictWithoutTexts : DeepCompare.Conflict).Eq(value, baseVal, 0); }
                catch (Exception e) when (Fatal.Recoverable(e)) { infos[i].Unreadable.Add($"{Misread.NameOf(fields[f])} (couldn't be compared: {e.GetType().Name})"); continue; }
                if (!same) changed[i] = meantTo[i, f] = true;
                var translations = b >= 0 ? TriageDetail.TranslationKind(Localized(versions[b].Plugin), Localized(versions[i].Plugin)) : null;
                if (same && (translations is null || unknown >= 0)) continue;
                List<DetailLine> lines;
                try { (lines, _) = detail.Field(fields[f], baseVal, value, translations, knownEqual: same); }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    if (!same) infos[i].Unreadable.Add($"{Misread.NameOf(fields[f])} (couldn't be compared: {e.GetType().Name})");
                    continue;
                }
                var basePlugin = b >= 0 ? versions[b].Plugin.FileName : "";
                var valuesPlugin = script is { ValuesBase: >= 0 and var vb } ? versions[vb].Plugin.FileName : basePlugin;   // the copy the script property values came from
                foreach (var l in lines)
                    infos[i].Changes.Add(new(Misread.NameOf(fields[f]), l.Path, l.Kind, l.Before, l.After, PartialQuest.IsValuePath(l.Path) ? valuesPlugin : basePlugin) { Note = l.Note });
            }
            infos[i].NotShown = detail.NotShown;
            unread[i] = infos[i].Unreadable.Count > 0;   // before what only the files show, which WithStored rates
            if (stored?.GetValueOrDefault(versions[i].Rec) is { } st)
            {
                changed[i] |= !st.NotCompared;
                if (st.NotCompared) infos[i].Unreadable.Add(st.Why);
                if (st.Fields.Any(f => f.Sig == "REFL")) infos[i].Changes.RemoveAll(c => ItmFields.ShownEmpty(new(c.Path, c.Kind, c.Before, c.After)));
                infos[i].Changes.AddRange(st.Fields.Where(f => !(opened && f.Sig == "REFL")).Select(f => (f.Sig, Line: ItmFields.Line(f)))
                    .Select(f => new VersionChange(f.Sig, f.Line.Path, f.Line.Kind, f.Line.Before, f.Line.After, infos[i].BuiltOn ?? "")));
            }
            if (meant != null) infos[i].Unused.AddRange(quest!.ChangedUnused(meant));
            if (infos[i].Changes.Count + infos[i].NotShown == 0 && infos[i].Unreadable.Count == 0)
            {
                var r = versions[i].Rec;
                // conflict's ITM rule: official copies, and parents that hold child records, aren't called identical copies
                // (0.35.0 code review round 3: a quest whose child record was left out of the read too, fix 21)
                infos[i].NoChanges = versions[i].Plugin.Official ? "official"
                    : meant != null && quest!.Altered(meant) ? "unused"   // 0.38.0; a parent of child records too, because its own fields do hold a change
                    : r is ICellGetter or IWorldspaceGetter or IDialogTopicGetter
                      || (r is IQuestGetter && r is IMajorRecordGetterEnumerable kids && kids.EnumerateMajorRecords().Any())
                      || ReadRepair.LostChildren(versions[i].Plugin.Mod, r.FormKey) ? "parent"
                    : "identical";
            }
        }
        for (int i = 0; i < n; i++)
        {
            if (i == origin) continue;
            var masters = MastersOf(versions[i].Plugin);
            for (int j = 0; j < i; j++)
                if (changed[j] && !versions[j].Plugin.Official && versions[j].Plugin.Mod.ModKey != versions[i].Plugin.Mod.ModKey
                    && !masters.Contains(versions[j].Plugin.Mod.ModKey))
                    infos[i].MissingMasters.Add(versions[j].Plugin.FileName);
        }
        var (table, type) = (FieldPriorityTable.Load(), versions[0].Rec.Registration.ClassType.Name);
        // as conflict has it: injected when the plugin that owns the FormID holds no copy
        var (record, classes) = ConflictClasses.Rate(ConflictClasses.Compared(versions.Select(v => v.Plugin).ToList(), fields, vals, prov, origin, MastersOf,
                (i, f) => meantTo[i, f], unread, quest, scripts),
            f => table.Of(type, fields[f].Name, injected: firstHasNoBase));
        for (int i = 0; i < n; i++)
        {
            infos[i].Class = classes[i];
            if (stored?.GetValueOrDefault(versions[i].Rec) is not { } st) continue;
            infos[i].Class = ConflictClasses.WithStored(classes[i], infos[i].Winner, st.NotCompared);
            record = ConflictClasses.WithStored(record, infos[i].Class);
        }
        foreach (var v in infos) v.RecordClass = record;
        return infos;
    }

    /// <summary>One change as a text line: "Path: kind: Before -> After" (added shows After only, removed Before only).</summary>
    internal static string ChangeText(VersionChange c, string? builtOn, CutShort? cut = null)
    {
        cut ??= new();
        string Before() => cut.Text(c.Before, MaxTextValue);
        string After() => cut.Text(c.After, MaxTextValue, c.Note);
        var text = c.Kind switch
        {
            TriageDetail.Added => $"{c.Path}: added: {After()}",
            TriageDetail.Removed => $"{c.Path}: removed: {Before()}",
            TriageDetail.Reordered or TriageDetail.Moved => $"{c.Path}: {c.Kind}",
            _ => $"{c.Path}: {c.Kind}: {Before()} -> {After()}",
        };
        if (c.Base != (builtOn ?? "")) text += c.Base.Length > 0 ? $" (against {c.Base})" : " (no earlier copy among its masters has it)";
        return SafeText.OneLine(text);
    }

    /// <summary>The text block under a match: "  versions: ..." and one numbered line per copy.</summary>
    internal static List<string> Lines(List<VersionInfo> vs, bool typesDiffer, string definer, bool definerLoaded, string? pluginMode, CutShort? cut = null)
    {
        cut ??= new();
        var o = new List<string>();
        var where = pluginMode != null ? $" (in {pluginMode} and its masters)" : "";
        o.Add(vs.Count == 1 ? $"  versions: 1 copy{where}" : $"  versions: {vs.Count} copies, the last one wins{where}");
        if (typesDiffer) o.Add("    the copies have different record types, so they aren't compared");
        for (int i = 0; i < vs.Count; i++)
        {
            var v = vs[i];
            var tags = new List<string>();
            if (v.Winner) tags.Add("winner");
            if (v.Partial) tags.Add("partial form");
            var head = $"    {i + 1}. {v.Plugin}{(tags.Count > 0 ? $" ({string.Join(", ", tags)})" : "")}: ";
            if (typesDiffer) { o.Add(head.TrimEnd(' ', ':')); continue; }
            string what;
            if (v.Role == "defines") what = "defines it";
            else if (v.Role == "first")
                what = definerLoaded ? $"first copy here; {definer}, which defines it, doesn't hold it"
                                     : $"first copy here; {definer}, which defines it, isn't loaded";
            else
            {
                var built = v.BuiltOn != null ? $"built on {v.BuiltOn}" : "built on no earlier copy (none of its masters has one)";
                int count = v.Changes.Count + v.NotShown;
                what = built + ", " + v.NoChanges switch
                {
                    "official" => "no changes",
                    "parent" => "no changes to its own fields (it holds child records)",
                    "identical" => "no changes (an identical copy)",
                    "unused" => "no changes the game uses",
                    _ => count == 0 ? "no changes it could compare" : $"{count} change{(count == 1 ? "" : "s")}",
                };
            }
            o.Add(head + what);
            foreach (var c in v.Changes) o.Add("         " + ChangeText(c, v.BuiltOn, cut));
            if (v.NotShown > 0) o.Add($"         ... and {v.NotShown} more change{(v.NotShown == 1 ? "" : "s")} not shown ({cut.Shows} them all)");
            foreach (var u in v.Unused) o.Add($"         not used by the game: {u.Holds} (a script property value of a partial quest; {u.Instead})");
            foreach (var u in v.Unreadable) o.Add($"         {SafeText.OneLine(u)}");
            foreach (var m in v.MissingMasters)
                o.Add($"         note: {v.Plugin} doesn't have {m} as a master, so it may undo {m}'s changes (sf-mod-check conflict says which)");
        }
        return o;
    }

    /// <summary>The JSON view. cut: each value has at most TriageDetail.MaxValue characters, unless --max 0 lifts it.</summary>
    internal static JsonArray Json(List<VersionInfo> vs, bool typesDiffer, CutShort? cut = null) => new(vs.Select(v =>
    {
        cut ??= new();
        var o = new JsonObject
        {
            ["plugin"] = v.Plugin,
            ["index"] = v.Index,
            ["winner"] = v.Winner,
            ["partial"] = v.Partial,
            ["class"] = ConflictClasses.Name(v.Class),   // 0.41.0
            ["recordClass"] = ConflictClasses.Name(v.RecordClass),
            ["role"] = v.Role,
            ["builtOn"] = v.BuiltOn,
            ["noChanges"] = v.NoChanges,
            ["changes"] = new JsonArray(v.Changes.Select(c => (JsonNode)new JsonObject
            {
                ["field"] = c.Field, ["path"] = c.Path, ["kind"] = c.Kind, ["before"] = cut.Text(c.Before, TriageDetail.MaxValue), ["after"] = cut.Text(c.After, TriageDetail.MaxValue, c.Note),
                ["against"] = c.Base != (v.BuiltOn ?? "") ? c.Base : null,
            }).ToArray()),
            ["notShown"] = v.NotShown,
            ["unreadable"] = new JsonArray(v.Unreadable.Select(u => (JsonNode)u).ToArray()),
            ["missingMasters"] = new JsonArray(v.MissingMasters.Select(m => (JsonNode)m).ToArray()),
        };
        if (typesDiffer) o["typesDiffer"] = true;
        if (v.Unused.Count > 0)   // 0.38.0: only when there is one
            o["unusedScriptProperties"] = new JsonArray(v.Unused.Select(u => (JsonNode)FindCommand.UnusedJson(u, v.Plugin)).ToArray());
        return (JsonNode)o;
    }).ToArray());
}
