// Moved from an older private tool (Analyzer.cs) into sfmodcheck on 2026-11-16.
// For every record a mod overrides, works out what each plugin meant to change and which of those changes the winner loses.
//
// A plugin's intended changes = fields that differ from the version it was built on, which is the latest earlier
// version from one of its own (transitive) masters. A change is lost when the winning version has a different value
// for that field and the winner does not have the loser as a master (if it does, the winner chose its value knowingly).
using System.Text.Json.Serialization;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck.Conflict;


// Original: the base game value, described. LoserChanges/WinnerChanges: what each plugin did to it. Differences: lost vs in game.
// Field is Mutagen's name, which patch and the priority table read by; Name is the one that is shown (0.38.1, Misread.NameOf).
public record LostField([property: JsonIgnore] string Field, bool WinnerChangedToo, string LoserValue, string WinnerValue, List<Difference> Differences,
    string Original, List<Difference> LoserChanges, List<Difference> WinnerChanges)
{
    [JsonPropertyName("Field"), JsonPropertyOrder(-1)] public string Name { get; init; } = Field;
}

// Origin: the plugin that defines the record (usually Starfield.esm). RecordName: its in-game name, if any.
public record LostChange(
    FormKey FormKey, string RecordType, string? EditorID, string? RecordName, string Origin,
    string Loser, bool LoserOfficial, string Winner, bool WinnerOfficial,
    List<LostField> Fields)
{
    /// <summary>Set by the analyzer (0.10.0 code review): true when the record's own plugin was read in full and holds
    /// no version of it, or isn't loaded at all; false when it holds one. Null when it was read only partly (and in
    /// tests and older callers): judged from Origin, so a possible injection counts as one.</summary>
    public bool? Injected { get; init; }

    /// <summary>0.38.0: a quest with a partial copy that sets script property values (PartialQuest). No copy's script data can be
    /// taken whole for it, so patch builds the record, and the advice names neither a hand edit nor the AI prompt.</summary>
    public bool OnlyPatch { get; init; }
}

public record ItmRecord(string Plugin, FormKey FormKey, string RecordType, string? EditorID);

/// <summary>A script property value that a mod's partial quest sets and the game doesn't use (0.38.0, PartialQuest).</summary>
public record UnusedScriptValue(string Plugin, FormKey FormKey, string? EditorID, UnusedValue Value);

/// <summary>What a partial copy of a record with a lost change sets (0.44.0, PartialForm.Sets).</summary>
internal sealed record PartialCopy(string Plugin, FormKey FormKey, string RecordType, string? EditorID, PartialForm.SetFields Sets);

// triage (0.8.0): a field one of the `only` plugins changed on purpose, against the version it was built on (Base: the
// latest earlier version from one of its own masters, "" when none supplies the field). Values are short texts.
public record FieldChange(string Plugin, FormKey FormKey, string RecordType, string? EditorID, string Origin, string Base,
    string Field, string BaseValue, string NewValue)
{
    /// <summary>0.17.0: the field's full difference, one line per changed value or list entry (TriageDetail.cs), within
    /// the record's limit of TriageDetail.MaxPerRecord lines; DetailNotShown counts this field's lines past it.</summary>
    public List<DetailLine> Detail { get; init; } = new();
    public int DetailNotShown { get; init; }
    /// <summary>0.17.0: the field's only difference is a translation kind (the English text is equal). It isn't one of
    /// the plugin's intended changes (conflict, patch and check never see it); triage lists it in both tables, counts it
    /// apart in the plugin's NOTE, and keeps it within its own MaxChanges.</summary>
    public bool TranslationsOnly { get; init; }
}

/// <summary>Something of one plugin that couldn't be compared, so a conflict with it may be missing from the results.</summary>
public record NotCompared(string Plugin, string Why);

public class Analysis
{
    /// <summary>conflict --candidate (0.39.0): the mod the lists were narrowed to (CandidateFilter); null without it.</summary>
    public CandidateFilter? Candidate;
    public int RecordsOverriddenByMods;
    public List<LostChange> Lost { get; } = new();
    // patch (0.13.0): the record type (getter) of each record Run's wantTypes named that a mod overrides.
    public Dictionary<FormKey, Type> WantedTypes { get; } = new();
    public List<ItmRecord> Itms { get; } = new();
    // 0.38.0: what mods set in a partial quest and the game doesn't use: no change that wins and none that is lost
    public List<UnusedScriptValue> Unused { get; } = new();
    /// <summary>The partial copies of every record with a lost change; PartialForms gives those that the report shows.</summary>
    internal List<PartialCopy> Partials { get; } = new();
    internal List<PartialCopy> PartialForms()
    {
        var shown = Lost.Concat(Benign).Concat(Accepted?.Changes.Select(c => c.Change) ?? []).Select(l => l.FormKey).ToHashSet();
        return Partials.Where(p => shown.Contains(p.FormKey)).ToList();
    }
    // (earlier, later) -> "Type EditorID: Field" entries the later mod changed on purpose that the earlier one would undo if moved after it.
    public Dictionary<(string Earlier, string Later), List<string>> ReorderCost { get; } = new();
    // 0.38.0: (earlier, later) -> a quest both hold script data of, where a partial copy sets values the game doesn't use: what
    // moving one after the other does to its scripts isn't worked out, so there is no advice to move them.
    public Dictionary<(string Earlier, string Later), string> NoMoveAdvice { get; } = new();
    public Dictionary<string, int> UnreadableFields { get; } = new();
    public List<string> Errors { get; } = new();
    // 0.43.0: the lines of Errors that name a plugin whose string files weren't found, so that its texts weren't compared (MissingTexts)
    public List<string> MissingTexts { get; } = new();
    // 0.38.0: the lines of Errors that say the rule for partial quests could not be applied: patch and clean, which don't show
    // Errors, say these (PartialQuest.Say)
    public List<string> RuleNotApplied { get; } = new();
    // patch (0.36.1): what could hide a lost change in this run, by plugin. Errors says most of it too, but it also lists
    // problems that hide nothing here, and it doesn't name the plugin of a field that can't be read.
    public List<NotCompared> NotCompared { get; } = new();
    // triage (0.8.0): with Run's `only` set, the fields those plugins changed on purpose (at most MaxChanges; the rest
    // are counted in ChangesNotListed). Empty without it. 0.17.0: translation-only fields have a MaxChanges of their own
    // (TranslationChanges counts them, TranslationChangesNotListed the ones past it).
    public List<FieldChange> Changes { get; } = new();
    public int ChangesNotListed, TranslationChanges, TranslationChangesNotListed;
    public const int MaxChanges = 20000;
    // Overrides whose record type differs from the first record with that FormID (0.5.2), in load order.
    public List<TypeChange> TypeChanges { get; } = new();
    // The assets check (0.6.0 part 2): each mod plugin's missing scripts, models, materials, textures and sounds, in load order. AssetsChecked is
    // false with --no-assets.
    public bool AssetsChecked;
    public int ArchivesRead, AssetScriptUses, AssetModelUses, AssetTextureUses, AssetMaterialUses, AssetMeshUses, AssetSoundUses, AssetSoundEventUses;
    // Missing path uses not reported because the version the override replaces (in the last of its masters that has
    // the record) names the same path: inherited, often from Bethesda's own records (a hand check of a large load order, 2026-11-18).
    public int AssetsInherited;
    // Why the assets step (or the archive count) stopped part way, else null (code review 2026-11-18: a folder that
    // can't be listed no longer costs the whole report). Also in Errors.
    public string? AssetsFailed;
    // How many of Errors are the assets step's own notes (it stopped, or passed --max-memory in its lookups): the
    // RESULT line counts them apart from read problems, since every record was still compared (code review 0.6.0).
    public int AssetNotes;
    public List<AssetFinding> MissingAssets { get; } = new();
    public List<(string Archive, string Why)> UnreadableArchives { get; } = new();
    // The archive counts per registry (0.6.0 part 2): made with or without --no-assets; ArchivesCounted is false only
    // when the run stopped before them.
    public bool ArchivesCounted;
    public int GnrlArchives, Dx10Archives;
    // BA2 Limit Fix (0.40.0): looked for only when a count is over the game's 256 slots; else null
    public Ba2LimitFix? LimitFix;
    // Field priorities (0.10.0, conflict only; FieldPriorities.cs): PrioritiesOn is false with --no-priorities and in
    // patch and triage. When on, Lost keeps the normal and critical fields (entries with a critical field first),
    // Benign holds the ignore and benign fields as entries of their own, and CriticalFields marks the critical ones.
    public bool PrioritiesOn;
    public List<LostChange> Benign { get; } = new();
    public HashSet<LostField> CriticalFields { get; } = new(ReferenceEqualityComparer.Instance);
    // Conflict classes (0.41.0, conflict only; ConflictClasses.cs): the records mods override that two or more plugins
    // hold. Empty without Run's `classes`.
    public List<ClassedRecord> Records { get; } = new();
    // conflict --accept-file (0.41.0, AcceptedConflicts.cs): the lost changes taken out of Lost because the user accepts
    // them, and what the files said. Null without the option.
    public AcceptedConflicts? Accepted;
}

/// <summary>A missing script or model, and the plugin whose records use it.</summary>
public record AssetFinding(string Plugin, MissingAsset Asset);

public static class Analyzer
{
    /// <summary>A lost change's Injected answer: false when the owning plugin holds a version, unknown (null) when it
    /// doesn't but the owner (or its version) wasn't read in full, true otherwise (0.10.0 code review rounds 2 and 3).</summary>
    internal static bool? Injection(bool ownerHoldsAVersion, bool ownerNotReadInFull) =>
        ownerHoldsAVersion ? false : ownerNotReadInFull ? null : true;

    /// <summary>Whether a plugin is localized (header flag 0x80: its texts are in .strings files, one per language).</summary>
    static bool Localized(PluginInfo p) => (Convert.ToInt64(p.Mod.ModHeader.Flags) & 0x80) != 0;

    // INavigationMeshGetter -> NavigationMesh, IIdleMarkerGetter -> IdleMarker (TrimStart('I') ate every leading I).
    public static string TypeShort(Type t) =>
        t.Name.StartsWith('I') && t.Name.EndsWith("Getter") && t.Name.Length > "IGetter".Length ? t.Name[1..^"Getter".Length] : t.Name;

    // --max-memory: stop with MemoryLimitException when managed memory passes this many bytes (0 = no limit).
    public static long MaxManagedBytes;
    // The managed memory the --max-memory checks compare with it; tests replace it to stop the run at one chosen spot.
    public static Func<long> ManagedBytes = () => GC.GetTotalMemory(false);
    // One guard and one message for every --max-memory check (review 0.5.4: four hand-kept copies).
    static bool OverMemory() => MaxManagedBytes > 0 && ManagedBytes() > MaxManagedBytes;
    // The same test for steps after the analysis (the assets check's lookups, code review 2026-11-18).
    public static bool OverMemoryLimit() => OverMemory();
    static MemoryLimitException MemoryStop(string doing) => new($"memory passed {MaxManagedBytes / 1e9:F1} GB while {doing}");
    // --verbose / --log: one line per record type (records, versions, memory).
    public static Action<string>? Progress;
    // Progress for the person waiting (stderr in sfmodcheck; nothing with --quiet).
    public static Action<string> Info = Console.Error.WriteLine;
    // What the run was doing (plugin, record), for the message when something stops it anyway (0.5.1). The record being
    // compared is kept as its parts and only written out when the message is needed (code review: not once per record).
    public static string Where
    {
        get => whereRecord is { } w ? $"comparing {w.Key} ({TypeShort(w.Type)}) in {string.Join(", ", w.Versions.Select(v => v.Plugin.FileName))}" : where;
        set { where = value; whereRecord = null; }
    }
    static string where = "";
    static (FormKey Key, Type Type, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> Versions)? whereRecord;

    // Which errors a catch may carry on past is one rule for the whole program since 0.5.2: Fatal.Recoverable (Fatal.cs).

    // "CrowdRegion_Cydonia01 [00ABCD:Mod.esm], subrecord BFCB" from Mutagen's record exceptions; "" when it doesn't say.
    public static string RecordOf(Exception e)
    {
        for (var x = e; x is not null; x = x.InnerException)
        {
            if (x is not Mutagen.Bethesda.Plugins.Exceptions.RecordException re || (re.FormKey is null && re.EditorID is null)) continue;
            var s = string.Join(" ", new[] { SafeText.OneLine(re.EditorID), re.FormKey is { } fk ? $"[{fk}]" : null }.Where(t => !string.IsNullOrEmpty(t)));
            if (x is Mutagen.Bethesda.Plugins.Exceptions.SubrecordException se) s += $", subrecord {SafeText.OneLine(se.Subrecord.ToString())}";
            return s;
        }
        return "";
    }

    // SFMODCHECK_DEBUG_RECORD=<FormKey> (for example 064F3C:Starfield.esm) prints the working for that one record.
    static readonly string? DebugRecord = Environment.GetEnvironmentVariable("SFMODCHECK_DEBUG_RECORD");

    // Every Starfield record getter interface that belongs to a real record class (INpcGetter for Npc, and so on).
    internal static readonly Lazy<Type[]> AllConcrete = new(() =>
    {
        var types = typeof(IStarfieldModGetter).Assembly.GetTypes();
        var classes = types.Where(t => t.IsClass && !t.IsAbstract && typeof(IMajorRecord).IsAssignableFrom(t))
            .Select(t => t.FullName).ToHashSet();
        return types.Where(t => t.IsInterface && t.Name.StartsWith('I') && t.Name.EndsWith("Getter")
                && typeof(IMajorRecordGetter).IsAssignableFrom(t)
                && classes.Contains($"{t.Namespace}.{t.Name[1..^"Getter".Length]}"))
            .ToArray();
    });

    /// <param name="only">triage (0.8.0): when given (plugin file names), only the records these plugins override are
    /// compared, and the fields they changed on purpose are listed in Analysis.Changes. Null: every mod's overrides, as
    /// before, and no Changes.</param>
    /// <param name="onlyRecords">triage: when given, of those overrides only these records are compared (triage reads
    /// records that live in cells and worldspaces raw instead: their Mutagen reads kept gigabytes on a test mod).</param>
    /// <param name="officialTypes">patch --include-official (0.10.0): when given, a change one official plugin loses to
    /// another is kept too (normally "Bethesda vs Bethesda is not our business"), and records that only official plugins
    /// override are compared as well, for the record types this accepts (the ones patch can build). Ignored with `only`.
    /// Null (conflict, triage, a default patch): exactly the 0.9.1 analysis.</param>
    /// <param name="wantTypes">patch (0.13.0): records whose type to note in Analysis.WantedTypes when a mod overrides
    /// them, so a field --pick can add a record that has no lost change. Changes nothing else.</param>
    /// <param name="classes">conflict (0.41.0): when given, every compared record gets its class in Analysis.Records.
    /// Changes nothing else, so patch, triage and clean, which leave it out, are as before.</param>
    public static Analysis Run(List<PluginInfo> plugins, ISet<string>? only = null, ISet<FormKey>? onlyRecords = null,
        Func<Type, bool>? officialTypes = null, ISet<FormKey>? wantTypes = null, ClassRules? classes = null)
    {
        bool withOfficial = officialTypes is not null && only is null;
        var result = new Analysis();
        var allItms = new List<(ItmRecord Itm, ItmFields.Candidate? Stored)>();
        var onlySet = only is null ? null : new HashSet<string>(only, StringComparer.OrdinalIgnoreCase);
        var byName = plugins.ToDictionary(p => p.FileName, StringComparer.OrdinalIgnoreCase);

        // Transitive masters per plugin.
        var allMasters = new Dictionary<ModKey, HashSet<ModKey>>();
        HashSet<ModKey> MastersOf(PluginInfo p)
        {
            if (allMasters.TryGetValue(p.Mod.ModKey, out var set)) return set;
            set = new HashSet<ModKey>();
            foreach (var m in p.Masters)
                if (byName.TryGetValue(m, out var mp)) { set.Add(mp.Mod.ModKey); set.UnionWith(MastersOf(mp)); }
            return allMasters[p.Mod.ModKey] = set;
        }
        // A plugin's direct masters and itself: a record's FormID can only name one of these.
        static HashSet<ModKey> DirectAndSelf(PluginInfo p) => p.Masters.Select(m => ModKey.TryFromFileName(m, out var mk) ? mk : (ModKey?)null)
            .OfType<ModKey>().Append(p.Mod.ModKey).ToHashSet();

        // 0.43.0: whether a plugin's string files are missing, asked only for the plugins of the records that are compared
        var noTexts = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool LacksTexts(PluginInfo p) => noTexts.TryGetValue(p.FileName, out var lacks) ? lacks : noTexts[p.FileName] = MissingTexts.Of(p.Mod);
        var textsNotCompared = new SortedDictionary<int, string>();   // load index -> plugin

        // Every record that at least one mod overrides.
        var targets = new Dictionary<FormKey, Type>();
        // The other record types later mods give the same FormID (0.5.2; rare). Until 0.5.1 only the first override's type
        // was kept, so an ordinary override after a type-changing one was never compared either.
        var otherTypes = new Dictionary<FormKey, HashSet<Type>>();
        // The mods whose records Mutagen could not all read (0.5.3: tells the record-type pass's unread plugins that
        // can't hold a record apart from those that may).
        var collectFailed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddTargets(PluginInfo p, IMajorRecordGetter rec)
        {
            if (rec.FormKey.ModKey == p.Mod.ModKey) return;
            if (onlyRecords is not null && !onlyRecords.Contains(rec.FormKey)) return;
            var type = rec.Registration.GetterType;
            if (!targets.TryAdd(rec.FormKey, type) && targets[rec.FormKey] != type)
            {
                if (!otherTypes.TryGetValue(rec.FormKey, out var more)) otherTypes[rec.FormKey] = more = new();
                more.Add(type);
            }
        }
        // One line per unreadable spot (0.5.1): both passes below meet the same bad record (a 157-plugin load order: 14 lines
        // for 7 groups), so a read problem is listed once per plugin, record and error.
        // Seen means the same plugin and record type (the usual repeat), or the same plugin, named record and error (a
        // quest group that fails in the first pass fails again as its scenes in the second). Without a record name the
        // error text alone can't tell two groups apart, so it isn't used (code review).
        var reported = new HashSet<(string Plugin, string Record, string Why)>();
        var reportedTypes = new HashSet<(string Plugin, string What)>();
        void ReadProblem(PluginInfo p, string what, Exception e, bool mayHide = false)
        {
            while (e is System.Reflection.TargetInvocationException { InnerException: { } inner }) e = inner;   // a group property's getter
            var why = Impact.Summary(e);
            var at = RecordOf(e);
            var plugin = p.FileName.ToLowerInvariant();
            if (!reportedTypes.Add((plugin, what)) | (at.Length > 0 && !reported.Add((plugin, at, why)))) return;
            var text = $"could not read its {what} records{(at.Length > 0 ? $" (at {at})" : "")}, so its changes to them were not checked ({why})";
            result.Errors.Add($"{p.FileName}: {text}");
            if (mayHide) result.NotCompared.Add(new(p.FileName, text));
        }
        foreach (var p in plugins.Where(p => !p.Official && (onlySet is null || onlySet.Contains(p.FileName))))
        {
            // One unreadable record used to stop the whole run (2026-11-17, a 157-plugin load order: a generic base form
            // with a component type Mutagen 0.54.4 can't parse). Plugins that read cleanly take the single
            // pass as before; otherwise each top-level group is read on its own and only the unreadable group is skipped,
            // listed under "Tool limits hit". Records read before the failure stay (TryAdd keeps them once).
            // 0.26.0: the read with its per-group fallback is RecordWalk.Each, shared with overrides
            Where = $"reading {p.FileName}";
            if (!RecordWalk.Each(p, rec => AddTargets(p, rec), (what, e) => ReadProblem(p, what, e, mayHide: true)))
                collectFailed.Add(p.FileName);
        }
        result.RecordsOverriddenByMods = targets.Count;
        if (wantTypes is not null)
            foreach (var fk in wantTypes)
                if (targets.TryGetValue(fk, out var wt)) result.WantedTypes[fk] = wt;
        Info($"{targets.Count} records overridden by mods");
        Progress?.Invoke($"{targets.Count} records overridden by mods, in {targets.Values.Concat(otherTypes.Values.SelectMany(t => t)).Distinct().Count()} record types");

        // Overrides that give a record another type (0.5.2): the passes below read one record type at a time, so they
        // can't see them; read the record headers raw instead.
        Where = "comparing record types";
        var typeWatch = System.Diagnostics.Stopwatch.StartNew();
        // A plugin's record-type problem is kept aside and placed after both passes: merged into that plugin's own
        // "could not read" line when there is one (one line per plugin, as 0.5.1 lists read problems), else on its own
        // (code review 0.5.2, rounds 1-2).
        var typeProblems = new List<(PluginInfo Plugin, string Text, string Short)>();
        result.TypeChanges.AddRange(TypeChanges.Find(plugins, targets, (p, text, shortText) => typeProblems.Add((p, text, shortText))));
        // the first record with each type-changed FormID: its plugin and its record type, as the raw pass read them
        var firstHolder = new Dictionary<FormKey, (PluginInfo Plugin, string Sig)>();
        foreach (var tc in result.TypeChanges) if (byName.TryGetValue(tc.First, out var fp)) firstHolder.TryAdd(tc.FormKey, (fp, tc.FirstType));
        // Plugins the record-type pass read only partly or not at all (0.5.3): one of them may hold, with another type, the
        // first record of a FormID, which the game keeps, so later versions would be compared against the wrong base.
        var typeUnread = typeProblems.Select(t => t.Plugin).DistinctBy(p => p.FileName, StringComparer.OrdinalIgnoreCase)
            .Select(p => (Plugin: p, Holds: DirectAndSelf(p))).ToList();
        // Whether an unread plugin may hold this record: Mutagen saw it hold it, or Mutagen couldn't read it all either,
        // or it's an official file or the record's own plugin (code review 0.5.3). The overrides it holds are read
        // through Mutagen once, the first time it's asked, so only these few plugins cost anything (review round 2).
        var heldBy = new Dictionary<string, HashSet<FormKey>?>(StringComparer.OrdinalIgnoreCase);
        bool MayHold(PluginInfo p, FormKey fk)
        {
            if (p.Official || collectFailed.Contains(p.FileName) || p.Mod.ModKey == fk.ModKey) return true;
            if (!heldBy.TryGetValue(p.FileName, out var held))
            {
                // A whole-plugin read: named for a run stopped here, and held to --max-memory like the other reads,
                // during the read too (0.5.4 item 6; review: a check only after it came too late for a big plugin). The
                // caller's label comes back afterwards; a stop leaves this one in place.
                var (wasWhere, wasRecord) = (where, whereRecord);
                Where = $"reading {p.FileName} to see which records it overrides";
                void CheckMemory()
                {
                    if (OverMemory()) throw MemoryStop($"reading {p.FileName} to see which records it overrides");
                }
                try
                {
                    held = new HashSet<FormKey>();
                    int n = 0;
                    foreach (var r in p.Mod.EnumerateMajorRecords())
                    {
                        if (r.FormKey.ModKey != p.Mod.ModKey) held.Add(r.FormKey);
                        if (++n % 4096 == 0) CheckMemory();   // MemoryLimitException isn't recoverable: it passes the catch
                    }
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { held = null; }   // can't tell: it may hold it
                heldBy[p.FileName] = held;
                CheckMemory();
                (where, whereRecord) = (wasWhere, wasRecord);
            }
            return held is null || held.Contains(fk);
        }
        Progress?.Invoke($"record types compared in {typeWatch.Elapsed.TotalSeconds:F1} s: {result.TypeChanges.Count} overrides change a record's type");

        // patch --include-official: records that only official plugins override, where a later official version doesn't
        // have an earlier overriding one among its masters (so it may drop that one's change: the 0.9.0 example is
        // SFBGS003TrackersAllianceHQLocation, sfta06 vs sfta02). Added after the record-type pass, which is about mods.
        if (withOfficial)
        {
            Where = "finding records official plugins override";
            var officialOverrides = new Dictionary<FormKey, (Type Type, List<PluginInfo> By)>();
            foreach (var p in plugins.Where(p => p.Official && p.Masters.Count > 0))
            {
                try
                {
                    foreach (var rec in p.Mod.EnumerateMajorRecords())
                    {
                        if (rec.FormKey.ModKey == p.Mod.ModKey || targets.ContainsKey(rec.FormKey)) continue;
                        var type = rec.Registration.GetterType;
                        if (!officialTypes!(type)) continue;
                        if (!officialOverrides.TryGetValue(rec.FormKey, out var e)) officialOverrides[rec.FormKey] = e = (type, new());
                        else if (e.Type != type) continue;   // a type change between official files: left alone
                        if (e.By.Count == 0 || e.By[^1] != p) e.By.Add(p);
                    }
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { ReadProblem(p, "official override", e, mayHide: true); }
                if (OverMemory()) throw MemoryStop($"finding the records {p.FileName} overrides");
            }
            int added = 0;
            foreach (var (fk, (type, by)) in officialOverrides)
            {
                bool mayLose = false;
                for (int b = 1; b < by.Count && !mayLose; b++)
                    for (int a = 0; a < b && !mayLose; a++)
                        mayLose = !MastersOf(by[b]).Contains(by[a].Mod.ModKey);
                if (mayLose && targets.TryAdd(fk, type)) added++;
            }
            Info($"--include-official: {added} records only official plugins override, where one may drop another's change");
            Progress?.Invoke($"--include-official: {officialOverrides.Count} records only official plugins override, {added} compared");
        }

        // Record references in impact text read as "EditorID (type)" rather than raw FormKeys. The cache keeps EditorIDs
        // only and is asked for the link's own record type: a whole-record, any-type lookup made Mutagen index and keep
        // every record of every type it searched (CHANGELOG.md, 0.5.0).
        var ids = plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
        // Keyed on the FormKey's text: FormKeys compare without letter case, but the text keeps each plugin's own spelling.
        var names = new Dictionary<(string, Type), string>();
        var concreteFor = new Dictionary<Type, Type[]>();
        var inCells = new Lazy<CellRecordNames?>(() => CellRecordNames.Read(plugins));   // read only when a report names such a record
        string Name(IFormLinkGetter link)
        {
            var key = (link.FormKey.ToString(), link.Type);
            if (names.TryGetValue(key, out var already)) return already;
            string text;
            try
            {
                // A link to a kind of record (IPlacedGetter) is looked up as each concrete record type it covers, so the
                // text names the real type ("placed NPC"), as the whole-record lookup did.
                var types = Concrete(link.Type);
                string? editorId; Type? found;
                bool? known = null;
                (editorId, found) = (null, null);
                if (CellRecordNames.Covers(types)) known = inCells.Value?.Find(link.FormKey, types, out editorId, out found);
                text = known ?? ids.TryResolveIdentifier(link.FormKey, types, out editorId, out found)
                    ? $"{editorId ?? link.FormKey.ToString()} ({Impact.TypeName(RecordName(found ?? link.Type))})"
                    : link.FormKey.ToString();
            }
            catch (Exception err) when (Fatal.Recoverable(err)) { text = link.FormKey.ToString(); }
            return names[key] = text;
        }
        // INavigationMeshGetter -> NavigationMesh, the record class name the type table uses.
        static string RecordName(Type t) => TypeShort(t);

        // The concrete record getter types (INpcGetter, IPlacedNpcGetter, ...) a link type covers.
        Type[] Concrete(Type linkType)
        {
            if (concreteFor.TryGetValue(linkType, out var known)) return known;
            var result = AllConcrete.Value.Where(linkType.IsAssignableFrom).ToArray();
            return concreteFor[linkType] = result.Length > 0 ? result : new[] { linkType };
        }

        // Versions of each target are found by reading every plugin once per target record type and keeping only the
        // target records, one record type at a time. Mutagen's link cache (used before 2026-11-16) indexes and keeps every
        // record of a type in every plugin: over 10 GB for placed objects, and it still returned only the mod's copy of most
        // placed objects, so they were never compared (CHANGELOG.md, 0.5.0).
        int done = 0;
        var order = new Dictionary<FormKey, int>();
        foreach (var fk in targets.Keys) order[fk] = order.Count;
        var costAt = new Dictionary<(string Earlier, string Later), List<int>>();
        // (record, type) pairs: a record that mods give two types is compared once as each
        var pairs = targets.Select(t => (t.Key, t.Value)).Concat(otherTypes.SelectMany(o => o.Value.Select(t => (o.Key, t)))).ToList();
        bool IsTarget(FormKey fk, Type type) => targets.TryGetValue(fk, out var t) && (t == type || (otherTypes.TryGetValue(fk, out var more) && more.Contains(type)));
        // Code review round 2 of 0.35.0: a record left out of a plugin's read (fix 21, ReadRepair) hides that version from
        // the plugins after it too, which then looked like ITMs or like their own changes. Such a record isn't compared
        // and is counted under each plugin that left it out, as a record a partly read plugin may change.
        var leftOut = new Dictionary<FormKey, List<PluginInfo>>();
        foreach (var p in plugins)
            foreach (var fk in ReadRepair.LeftOutOf(p.Mod))
            {
                if (!leftOut.TryGetValue(fk, out var by)) leftOut[fk] = by = new();
                by.Add(p);
            }
        // 0.36.1: a record that a compared plugin changes, in a copy Mutagen can't read, is no target when no other
        // compared plugin changes it, so no pass below counts it. It can hide a conflict only when another plugin
        // changes the record too: an official one, or with `only` any other mod.
        var unseen = plugins.Where(p => !p.Official && (onlySet is null || onlySet.Contains(p.FileName)))
            .Select(p => (Plugin: p, Keys: ReadRepair.LeftOutOf(p.Mod).Where(fk => fk.ModKey != p.Mod.ModKey && !targets.ContainsKey(fk)).ToHashSet()))
            .Where(u => u.Keys.Count > 0).ToList();
        if (unseen.Count > 0)
        {
            var changedBy = unseen.SelectMany(u => u.Keys).Distinct().ToDictionary(fk => fk, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            foreach (var p in plugins.Where(p => p.Masters.Count > 0))
            {
                Where = $"reading {p.FileName} to see which unreadable records it changes too";
                try
                {
                    foreach (var fk in p.Mod.EnumerateMajorRecords().Select(r => r.FormKey).Concat(ReadRepair.LeftOutOf(p.Mod)))
                        if (fk.ModKey != p.Mod.ModKey && changedBy.TryGetValue(fk, out var by)) by.Add(p.FileName);
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { foreach (var by in changedBy.Values) by.Add(p.FileName); }   // can't tell: it may
                if (OverMemory()) throw MemoryStop(Where);
            }
            foreach (var (p, keys) in unseen)
                if (keys.Count(fk => changedBy[fk].Any(q => !q.Equals(p.FileName, StringComparison.OrdinalIgnoreCase))) is > 0 and var both)
                    result.NotCompared.Add(new(p.FileName, $"{both} record{(both == 1 ? "" : "s")} that another plugin changes too {(both == 1 ? "was" : "were")} not compared, because Mutagen can't read its {(both == 1 ? "copy" : "copies")}"));
        }
        var unknown = SfModCheck.FindCommand.UnknownComponents(plugins);   // 0.38.0
        var storedIn = new Dictionary<string, LinkPlaces.Source>(StringComparer.OrdinalIgnoreCase);   // the plugins with such a component, for their links
        // fields that couldn't be read or compared, by plugin and field (0.36.1): the records they are in
        var unreadFields = new Dictionary<(string Plugin, string Field), List<FormKey>>();
        void FieldNotCompared(string plugin, string field, FormKey record)
        {
            if (!unreadFields.TryGetValue((plugin, field), out var list)) unreadFields[(plugin, field)] = list = new();
            if (!list.Contains(record)) list.Add(record);
        }
        foreach (var group in pairs.GroupBy(t => t.Item2).OrderBy(g => g.Key.Name, StringComparer.Ordinal))
        {
            var type = group.Key;
            var found = new Dictionary<FormKey, List<(PluginInfo Plugin, IMajorRecordGetter Rec)>>();
            var partly = new List<PluginInfo>();   // plugins whose records of this type could not all be read
            foreach (var p in plugins)  // load order: origin first, winner last
            {
                Where = $"reading {TypeShort(type)} records from {p.FileName}";
                try
                {
                    foreach (var rec in p.Mod.EnumerateMajorRecords(type))
                    {
                        if (!IsTarget(rec.FormKey, type)) continue;
                        if (!found.TryGetValue(rec.FormKey, out var list)) found[rec.FormKey] = list = new();
                        if (list.Count == 0 || list[^1].Plugin != p) list.Add((p, rec));  // one version per plugin
                    }
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { ReadProblem(p, Impact.TypeName(TypeShort(type)), e); partly.Add(p); }
                // also between plugins while a record type is read, so --max-memory holds during the read itself (0.5.0)
                if (OverMemory()) throw MemoryStop($"reading {TypeShort(type)} records from {p.FileName} ({done} of {pairs.Count} done)");
            }
            Progress?.Invoke($"  {TypeShort(type)}: {group.Count()} records, {found.Values.Sum(l => l.Count)} versions, managed memory {GC.GetTotalMemory(false) / 1e9:F1} GB");
            // A plugin read only partly may hold an unread version of a record (code review). A plugin can only override
            // records of its own masters, so it matters only for those. Those records are skipped and counted, or compared
            // with the plugin named (MayHoldUnread below), never reported wrongly.
            var notCompared = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // by file name: hashing a PluginInfo record hashes its whole plugin through Mutagen
            var notComparedType = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // the same, for the record-type pass
            var comparedWithout = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // compared, but a partly-read plugin's own change can't be checked (0.5.4 item 2)
            // direct masters only: a record's FormID can only name the plugin itself or one of its own masters
            var partlyMasters = partly.Select(DirectAndSelf).ToList();
            // This pass's record type(s), e.g. KYWD. Mutagen gives every record type a signature (0.5.4 item 5:
            // ConflictUnreadTests checks every Starfield record type), so the no-signature branch of 0.5.3 was dead code
            // and is gone; a Mutagen update that breaks this stops the run with a clear message instead of guessing.
            var groupSigs = Checker.SigsOf(type) ?? throw new InvalidOperationException(
                $"sf-mod-check does not know the record signature of {TypeShort(type)} (a Mutagen change?), so it can't tell which of its versions the game drops");
            // A partly-read plugin that may override this record (the record's FormID names it or one of its direct
            // masters) and whose version wasn't read. Where its version would win, or be the base of a later version (a
            // master of it), the record's results would be wrong: skip and count it (Skip). The same when only partial
            // forms load after it: a partial form supplies only some fields, so the unread version may still win the
            // others (review round 2). Elsewhere, with a full version after it and nothing later depending on it, the
            // read versions' results stand (a later full version beats it on every field), but
            // its own entries (a change lost to a later plugin, an ITM, a reorder cost) can't be seen. Before 0.5.4 that
            // went unsaid (item 2); now the record is compared and each such plugin is named (Middle). Skipping these too
            // hid other plugins' real findings (review round 1).
            // Round 3: the test is whether a full version loads after it (that one beats it on every field, whatever
            // partial forms sit between), and every plugin that forces a skip is named, not only the first. Lists are
            // made only when needed: nearly every record matches no partly-read plugin.
            (List<PluginInfo>? Skip, List<PluginInfo>? Middle) MayHoldUnread(FormKey fk, List<(PluginInfo Plugin, IMajorRecordGetter Rec)>? vs)
            {
                List<PluginInfo>? skip = null, middle = null;
                for (int u = 0; u < partly.Count; u++)
                {
                    var p = partly[u];
                    if (!partlyMasters[u].Contains(fk.ModKey)) continue;   // it can't override this record
                    // one pass over the read versions: p's own read version, a full version after it, a later one built on it
                    bool read = false, beaten = false, builtOn = false;
                    if (vs is not null)
                        foreach (var v in vs)
                        {
                            if (ReferenceEquals(v.Plugin, p)) { read = true; break; }
                            if (v.Plugin.Index <= p.Index) continue;
                            if (!beaten) beaten = !FieldCompare.IsPartial(v.Rec);
                            if (!builtOn) builtOn = MastersOf(v.Plugin).Contains(p.Mod.ModKey);
                        }
                    if (read) continue;   // its version was read before the failure
                    if (!beaten || builtOn)
                        (skip ??= new()).Add(p);
                    else
                        (middle ??= new()).Add(p);
                }
                return (skip, middle);
            }
            Where = $"comparing {TypeShort(type)} records";
            var classedBefore = result.Records.Count;   // this type's records come after these
        foreach (var (formKey, _) in group)
        {
            whereRecord = null;   // a skipped record must not leave the previous one named (code review)
            if (++done % 5000 == 0) Info($"  {done}/{pairs.Count}");
            if (OverMemory()) throw MemoryStop($"comparing {TypeShort(type)} records ({done} of {pairs.Count} done)");
            found.TryGetValue(formKey, out var versions);
            if (leftOut.TryGetValue(formKey, out var leftBy))
            {
                foreach (var s in leftBy) notCompared[s.FileName] = notCompared.GetValueOrDefault(s.FileName) + 1;
                continue;
            }
            if (versions is { Count: > 0 })
            {
                // The first record with this FormID is the earlier of the record-type pass's first holder and this
                // type's first version (Mutagen may see a plugin the raw pass could not read).
                var hasKeeper = firstHolder.TryGetValue(formKey, out var keeper);
                var first = hasKeeper && keeper.Plugin.Index < versions[0].Plugin.Index ? keeper.Plugin : versions[0].Plugin;
                // Unless that is the record's own plugin, an earlier plugin the record-type pass couldn't read may hold
                // the first record (of this type or another), so the base is unknown: counted, not compared (0.5.3).
                // Only records with two or more versions are compared, so only those are counted (review round 2: a
                // record's single version was counted too).
                if (versions.Count > 1 && typeUnread.Count > 0 && first.Mod.ModKey != formKey.ModKey
                    && typeUnread.FirstOrDefault(t => t.Plugin.Index < first.Index && t.Holds.Contains(formKey.ModKey) && MayHold(t.Plugin, formKey)).Plugin is { } maybeFirst)
                {
                    notComparedType[maybeFirst.FileName] = notComparedType.GetValueOrDefault(maybeFirst.FileName) + 1;
                    continue;
                }
                // A record given another type: the game keeps the first record and drops the others, so versions of
                // another type are not compared (code review 0.5.2: the first type-changing mod was taken as the base,
                // giving ITMs and lost changes against the wrong record). Dropped when the first record's type, as the
                // raw pass read it, isn't this pass's type (review rounds 1-2: judged from the type, not from which
                // plugins the raw pass happened to read). The game drops every version of this type, unread ones too,
                // so nothing is counted either. Armor and armor addon may replace each other: not dropped.
                if (hasKeeper && ReferenceEquals(first, keeper.Plugin) && !ReferenceEquals(first, versions[0].Plugin))
                {
                    if (!groupSigs.Contains(keeper.Sig) && !groupSigs.Any(g => TypeChanges.ArmorPair(g, keeper.Sig))) continue;
                }
            }
            // A version that may be unread is counted, never dropped silently (code review 0.5.2 round 3).
            List<PluginInfo>? middles = null;   // counted once the record's results are kept (review round 2)
            if (partly.Count > 0)
            {
                var (skip, middle) = MayHoldUnread(formKey, versions);
                // Counted even with fewer than two read versions (0.5.3's rule; review round 4): the unread versions may
                // themselves be the ones that clash, so the record can't be called conflict-free.
                // Nothing to compare: not compared. Rare (a middle needs a read full version after it, so this takes a base
                // that is itself partly read), but then nothing else would name the plugin.
                if (skip is null && middle is not null && versions is not { Count: > 1 }) skip = middle;
                if (skip is not null)
                {
                    foreach (var s in skip) notCompared[s.FileName] = notCompared.GetValueOrDefault(s.FileName) + 1;
                    continue;
                }
                middles = middle;
            }
            if (versions is null || versions.Count < 2) continue;
            whereRecord = (formKey, type, versions);
            // This record's results are kept only once all of it is worked out (code review): a failure part way used to
            // leave some entries behind, and a reorder-cost key without its position, which stopped the final sort.
            var recLost = new List<LostChange>();
            var recItms = new List<(ItmRecord Itm, ItmFields.Candidate? Stored)>();
            var recUnused = new List<UnusedScriptValue>();
            var recPartials = new List<PartialCopy>();
            var recCost = new List<((string Earlier, string Later) Pair, string Text)>();
            var recNoMove = new List<((string Earlier, string Later) Pair, string Text)>();
            var recUnreadable = new List<string>();
            var recChanges = new List<FieldChange>();   // only with `only` (triage)
            // 0.36.1: the whole record was skipped, so each mod that changes it is named (official plugins only when
            // no mod does). With fewer than two changed copies there was nothing to lose.
            void RecordNotCompared(string why)
            {
                if (versions.Count < 3) return;
                var changers = versions.Any(v => !v.Plugin.Official) ? versions.Where(v => !v.Plugin.Official) : versions.Skip(1);
                foreach (var v in changers)
                    result.NotCompared.Add(new(v.Plugin.FileName, $"{formKey} ({Impact.TypeName(TypeShort(type))}) was not compared ({why})"));
            }
            // A record whose versions can't be compared is skipped and listed, not the whole run (0.5.1; reads are lazy,
            // so a damaged field can throw anywhere below).
            try
            {

            var recType = versions[0].Rec.GetType();
            if (versions.Any(v => v.Rec.GetType() != recType))
            {
                result.Errors.Add($"{formKey}: record type differs between plugins, skipped");
                RecordNotCompared("its record type differs between plugins");
                continue;
            }
            var fields = FieldCompare.Fields(recType);
            int n = versions.Count, nf = fields.Length;
            // 0.38.0: a partial quest's script property values, which the game doesn't use, are no version's value (null: there are none)
            var quest = PartialQuest.Of(versions, why => { result.Errors.Add(why); result.RuleNotApplied.Add(why); });

            // Each version's value per field, and whether it supplies one (partial forms skip fields they leave alone).
            var vals = new object?[n, nf];
            var prov = new bool[n, nf];
            var unsure = new bool[n];   // a field couldn't be read or compared: never call this version an ITM (0.5.0)
            var untold = versions.Select(v => LacksTexts(v.Plugin) && MissingTexts.In(v.Rec)).ToArray();   // 0.43.0: has texts that aren't known
            foreach (var v in versions.Where((_, i) => untold[i])) textsNotCompared[v.Plugin.Index] = v.Plugin.FileName;
            // whether copies i and j have the same value of a field
            bool Same(object? a, int i, object? b, int j) => (untold[i] || j >= 0 && untold[j] ? DeepCompare.ConflictWithoutTexts : DeepCompare.Conflict).Eq(a, b, 0);
            var unknownLost = new bool[n];   // `classes`: a component Mutagen doesn't know isn't as the last version has it
            void Unreadable(IMajorRecordGetter r, string field)
            {
                recUnreadable.Add($"{r.Registration.ClassType.Name}.{Misread.NameOf(r.GetType(), field)}");
            }
            // 0.36.1: names the plugin whose value of field f can't be read, of the versions just compared (the first of
            // them when neither fails on its own)
            void NotComparedField(int f, int i, int other)
            {
                if (versions.Count < 3) return;   // one changed copy and the original: nothing to lose
                var bad = new[] { i, other }.Where(v => v >= 0 && FullRead.CannotRead(vals[v, f])).DefaultIfEmpty(i);
                foreach (var v in bad) FieldNotCompared(versions[v].Plugin.FileName, $"{TypeShort(type)}.{Misread.NameOf(fields[f])}", formKey);
            }
            for (int i = 0; i < n; i++)
                for (int f = 0; f < nf; f++)
                {
                    try { prov[i, f] = FieldCompare.Compared(quest, i, versions[i].Rec, fields[f], out vals[i, f]); }
                    catch (Exception err) when (Fatal.Recoverable(err))
                    {
                        unsure[i] = true;
                        Unreadable(versions[i].Rec, fields[f].Name);
                        if (n > 2) FieldNotCompared(versions[i].Plugin.FileName, $"{TypeShort(type)}.{Misread.NameOf(fields[f])}", formKey);
                    }
                }
            // 0.44.0: the partial copies whose file doesn't show what they set a field to (PartialForm.Doubt)
            for (int f = 0; f < nf; f++)
            {
                List<(int At, string Why)> doubts;
                try { doubts = FieldCompare.InDoubt(versions, fields[f], olderToo: true).ToList(); }
                catch (Exception err) when (Fatal.Recoverable(err)) { continue; }   // a field that can't be read is counted above
                foreach (var (at, why) in doubts)
                {
                    (unsure[at], prov[at, f]) = (true, false);
                    Log.Write($"{formKey}: {Misread.NameOf(fields[f])}: {why}");
                    if (n > 2) FieldNotCompared(versions[at].Plugin.FileName, $"{TypeShort(type)}.{Misread.NameOf(fields[f])}", formKey);
                }
            }
            // A middle plugin is safe to leave out only if a later full version beats it on every field; one whose field
            // couldn't be read may not (the field's winner falls back to an earlier version). Then the record is not
            // compared after all, and counted as such (review round 4).
            if (middles is not null)
            {
                int lastSure = -1;   // the load index of the last full version whose fields all read
                for (int i = n - 1; i >= 0 && lastSure < 0; i--)
                    if (!FieldCompare.IsPartial(versions[i].Rec) && !unsure[i]) lastSure = versions[i].Plugin.Index;
                if (middles.Any(p => p.Index > lastSure))
                {
                    // every middle plugin is named: the record isn't compared, and each of them may change it (round 5)
                    foreach (var s in middles) notCompared[s.FileName] = notCompared.GetValueOrDefault(s.FileName) + 1;
                    continue;   // nothing of this record is kept (its results are added only at the end)
                }
            }

            // The version the record starts from: its own plugin's, normally versions[0]. A record that a BlueprintShips
            // file adds loads after the mods that edit it (they have that file as a master, but the game loads it after
            // every mod; 0.12.0), so the earliest copy is a mod's. Then the BlueprintShips file's version is the base,
            // and the mods before it are judged against it (0.12.0 step 3). Elsewhere a master always loads before its
            // plugin, so `origin` is 0 and nothing changes.
            int origin = 0;
            for (int j = 1; j < n && origin == 0; j++)
                if (versions[j].Plugin.Mod.ModKey == formKey.ModKey && versions[0].Plugin.Mod.ModKey != formKey.ModKey
                    && LoadOrderSetup.IsBlueprint(versions[j].Plugin.FileName)) origin = j;
            // the version that field f of version i is judged against (-1: none), as told below
            int BaseAt(int i, int f, HashSet<ModKey> masters) => BaseIn(i, j => prov[j, f], masters);
            int BaseIn(int i, Func<int, bool> gives, HashSet<ModKey> masters)
            {
                // A version whose master is a BlueprintShips file that loads after it (it overrides a record that file
                // also overrides, or one that file adds): its author saw that file's value, so it is the base (0.12.0
                // code review). Of several such masters, the one that loads last.
                for (int j = n - 1; j > i; j--)
                    if (gives(j) && LoadOrderSetup.IsBlueprint(versions[j].Plugin.FileName) && masters.Contains(versions[j].Plugin.Mod.ModKey)) return j;
                if (i < origin) return gives(origin) ? origin : -1;
                for (int j = i - 1; j >= 0; j--)
                    if (gives(j) && masters.Contains(versions[j].Plugin.Mod.ModKey)) return j;
                return -1;
            }
            // 0.38.0: what each copy of such a quest changes in its script data, and against which copy, is PartialQuest's answer
            bool Scripts(int f) => quest is not null && fields[f].Name == PartialQuest.Field;
            var meant = quest is null ? null : Enumerable.Range(0, n).Select(i => i == origin ? null : quest.Meant(i, gives => BaseIn(i, gives, MastersOf(versions[i].Plugin)))).ToArray();
            // What each version meant to change: fields that differ from the latest earlier value among its own masters
            // (for a version before `origin`, the origin's value; for a version with a BlueprintShips master that loads
            // after it, that master's value).
            var intended = new HashSet<int>[n];
            for (int i = 0; i < n; i++)
            {
                intended[i] = new();
                if (i == origin) continue;
                var masters = MastersOf(versions[i].Plugin);
                // triage: this version's detail lines (one walker per record and plugin, with its own limit for the
                // translation kinds, so those never crowd out a real change: TriageDetail.MaxPerRecord)
                TriageDetail? detail = null;
                for (int f = 0; f < nf; f++)
                {
                    if (Scripts(f) ? !quest!.GivesRest(i) : !prov[i, f]) continue;   // a script that an earlier mod adds too is still this copy's change
                    int b = Scripts(f) ? meant![i]!.Base : BaseAt(i, f, masters);
                    var baseVal = Scripts(f) ? meant![i]!.Before : b >= 0 ? vals[b, f] : null;
                    var value = Scripts(f) ? meant![i]!.After : vals[i, f];
                    bool same, failed = false;
                    try { same = Same(value, i, baseVal, b); }
                    catch (Exception err) when (Fatal.Recoverable(err)) { same = true; failed = true; unsure[i] = true; Unreadable(versions[i].Rec, fields[f].Name); NotComparedField(f, i, b); }
                    if (!same) intended[i].Add(f);
                    if (untold[i] || b >= 0 && untold[b]) unsure[i] = true;   // whether it changes a text isn't known
                    // a field the comparison couldn't read is counted once above and gets no detail (code review 0.17.0)
                    if (!failed && onlySet is not null && onlySet.Contains(versions[i].Plugin.FileName))
                    {
                        // triage (0.17.0): the field's full difference; for an equal field only when the two plugins
                        // differ in localization (the English text may be equal while the translations are gone)
                        var translations = b >= 0 ? TriageDetail.TranslationKind(Localized(versions[b].Plugin), Localized(versions[i].Plugin)) : null;
                        if (!same || translations is not null)
                        {
                            var r = versions[i].Rec;
                            var d = detail ??= new();
                            List<DetailLine> lines; int hidden;
                            try { (lines, hidden) = d.Field(fields[f], baseVal, value, translations, knownEqual: same); }
                            // a failed walk of an equal field (looking for translations only) is not an unreadable field:
                            // the comparison above read it (code review 0.17.0)
                            catch (Exception err) when (Fatal.Recoverable(err)) { (lines, hidden) = (new(), 0); if (!same) Unreadable(r, fields[f].Name); }
                            if (!same || lines.Count + hidden > 0)
                                recChanges.Add(new(versions[i].Plugin.FileName, formKey, r.Registration.ClassType.Name, SafeText.OneLine(r.EditorID),
                                    versions[origin].Plugin.FileName, b >= 0 ? versions[b].Plugin.FileName : "", Misread.NameOf(fields[f]),
                                    Scripts(f) && baseVal is not null ? FieldCompare.Show(baseVal, 160) : b >= 0 ? FieldCompare.Show(versions[b].Rec, fields[f].Name, 160) : "(not set)",
                                    Scripts(f) ? FieldCompare.Show(value, 160) : FieldCompare.Show(r, fields[f].Name, 160))
                                    { Detail = lines, DetailNotShown = hidden, TranslationsOnly = same });
                        }
                    }
                }
                // 0.38.0: what a partial quest sets for its scripts' properties changes nothing in the game, but the copy isn't identical
                bool altered = false;
                if (quest is not null)
                {
                    altered = quest.Altered(meant![i]!);
                    if (!versions[i].Plugin.Official)
                        recUnused.AddRange(quest.ChangedUnused(meant[i]!).Select(u => new UnusedScriptValue(versions[i].Plugin.FileName, formKey,
                            SafeText.OneLine(versions.Select(v => v.Rec.EditorID).LastOrDefault(e => !string.IsNullOrEmpty(e))), u)));
                }
                // Parents (cells, worldspaces, topics) must be copied unchanged to hold child records, so they are not ITMs.
                // A quest is such a parent only when this plugin's copy holds child records (its topics and dialogue lines);
                // a quest copied with nothing under it is still an ITM (2026-11-16; matches sfmodcheck check's itm rule).
                if (intended[i].Count == 0 && !altered && !unsure[i] && !versions[i].Plugin.Official && versions[i].Rec is not (ICellGetter or IWorldspaceGetter or IDialogTopicGetter)
                    && !(versions[i].Rec is IQuestGetter && versions[i].Rec is IMajorRecordGetterEnumerable kids && kids.EnumerateMajorRecords().Any())
                    && !ReadRepair.LostChildren(versions[i].Plugin.Mod, formKey))   // fix 21: its child was left out of the read
                {
                    var r = versions[i].Rec;
                    // the version it is compared with in the files: its last master's, or the one the record starts from
                    int b = i < origin ? origin : -1;
                    for (int j = n - 1; j >= 0; j--)
                        if (j != i && masters.Contains(versions[j].Plugin.Mod.ModKey) && (j < i || LoadOrderSetup.IsBlueprint(versions[j].Plugin.FileName))) { b = j; break; }
                    recItms.Add((new(versions[i].Plugin.FileName, formKey, r.Registration.ClassType.Name, SafeText.OneLine(r.EditorID)),
                        b < 0 ? null : new(versions[i].Plugin.FileName, r, versions[b].Rec, new HashSet<ModKey>(masters) { versions[b].Plugin.Mod.ModKey })));
                }
            }

            if (DebugRecord is not null && DebugRecord.Equals(formKey.ToString(), StringComparison.OrdinalIgnoreCase))
                for (int i = 0; i < n; i++)
                    Console.Error.WriteLine($"DEBUG {versions[i].Plugin.FileName}: intended=[{string.Join(",", intended[i].Select(f => Misread.NameOf(fields[f])))}] " +
                        string.Join(" ", Enumerable.Range(0, nf).Select(f => $"{Misread.NameOf(fields[f])}{(prov[i, f] ? "" : "(none)")}={(Scripts(f) ? FieldCompare.Show(vals[i, f], 40) : FieldCompare.Show(versions[i].Rec, fields[f].Name, 40))}")));

            // 0.38.0: a component Mutagen doesn't know is in no field. One that a mod added, changed or dropped (against the version
            // its author saw, as for a field above) is said when the last version has it otherwise. A partial form without one says nothing of it.
            if (unknown.Values.Any(u => u.Contains(formKey)))
            {
                List<ReadRepair.UnknownComponent> Of(int i) => (unknown.GetValueOrDefault(versions[i].Plugin.FileName)?[formKey] ?? []).ToList();
                // a link has the number its plugin's master list gives it
                bool One(ReadRepair.UnknownComponent a, int i, ReadRepair.UnknownComponent b, int j) =>
                    a.Name == b.Name && ItmFields.Same(a.Data, StoredIn(i), b.Data, StoredIn(j), low: true);
                LinkPlaces.Source StoredIn(int i) => storedIn.TryGetValue(versions[i].Plugin.FileName, out var s) ? s
                    : storedIn[versions[i].Plugin.FileName] = ItmFields.Sources(plugins, p => p.Index == versions[i].Plugin.Index).Single();
                bool Alike(int i, int j) => Of(i) is var a && Of(j) is var b && a.Count == b.Count && a.Zip(b).All(p => One(p.First, i, p.Second, j));
                bool Silent(int i) => FieldCompare.IsPartial(versions[i].Rec) && Of(i).Count == 0;
                OutsideFields(Silent, (i, last, from) =>
                {
                    if (Alike(i, last) || Alike(i, from)) return null;
                    var (own, its) = (Of(i), Of(last));
                    var other = own.Where(a => !its.Any(b => One(a, i, b, last))).Concat(its.Where(b => !own.Any(a => One(a, i, b, last)))).Select(c => SafeText.OneLine(c.Name)).Distinct().ToList();
                    if (other.Count == 0) other = own.Select(c => SafeText.OneLine(c.Name)).Distinct().ToList();
                    return $"the component {string.Join(", ", other)}, which Mutagen doesn't know, was not compared";
                });
            }
            // 0.44.0: nor is an actor's link to its pack-in
            if ((n > 2 || origin != 0) && versions[0].Rec is IPlacedNpcGetter)
            {
                var links = versions.Select(v => HiddenMembers.PackIns(v.Rec).DistinctBy(l => l.Field).ToDictionary(l => l.Field, l => l.Key)).ToList();
                OutsideFields(i => FieldCompare.IsPartial(versions[i].Rec) && !HiddenMembers.HasPackIn(versions[i].Rec), (i, last, from) =>
                    HiddenNumbers.PackIn.Where(f => links[i].GetValueOrDefault(f) is var own && own != links[last].GetValueOrDefault(f) && own != links[from].GetValueOrDefault(f)).ToList() is { Count: > 0 } changed
                        ? $"the change of {string.Join(", ", changed)}, which links it to its pack-in and which Mutagen doesn't read, was not compared" : null);
            }
            // Says each change outside the fields that the last version doesn't have. silent: whether a version says nothing of it; lost: what the version
            // (the first number) changed, against the one its author saw (the third), and the last one (the second) has otherwise; null for nothing
            void OutsideFields(Func<int, bool> silent, Func<int, int, int, string?> lost)
            {
                int last = n - 1;
                while (last > 0 && silent(last)) last--;
                var winner = versions[last].Plugin;
                for (int i = 0; i < last; i++)
                {
                    var loser = versions[i].Plugin;
                    if (i == origin || silent(i)) continue;
                    var seen = MastersOf(loser);
                    int from = -1;
                    for (int j = last; j >= 0 && from < 0; j--)
                        if (j != i && seen.Contains(versions[j].Plugin.Mod.ModKey) && !silent(j)
                            && (j < i && i > origin || LoadOrderSetup.IsBlueprint(versions[j].Plugin.FileName))) from = j;
                    if (loser.Official && winner.Official && !withOfficial || MastersOf(winner).Contains(loser.Mod.ModKey)) continue;
                    if (lost(i, last, from < 0 ? origin : from) is not { } what) continue;
                    var text = $"{formKey} ({Impact.TypeName(TypeShort(type))}): {what}, and {winner.FileName}, which loads later, doesn't have it as {loser.FileName} does";
                    result.Errors.Add($"{loser.FileName}: {text}");
                    result.NotCompared.Add(new(loser.FileName, text));
                    unknownLost[i] = true;
                }
            }

            // Changes thrown away: the game uses the last version that supplies each field.
            var lostByPair = new Dictionary<(int Loser, int Winner), List<LostField>>();
            for (int f = 0; f < nf; f++)
            {
                if (Scripts(f)) continue;   // below
                int k = -1;
                for (int j = n - 1; j >= 0 && k < 0; j--) if (prov[j, f]) k = j;
                if (k < 0) continue;
                var winner = versions[k].Plugin;
                var winnerMasters = MastersOf(winner);
                for (int i = 0; i < k; i++)
                {
                    var loser = versions[i].Plugin;
                    if (!intended[i].Contains(f)) continue;
                    if (loser.Official && winner.Official && !withOfficial) continue;   // Bethesda vs Bethesda is not our business (unless patch --include-official)
                    if (winnerMasters.Contains(loser.Mod.ModKey)) continue;   // winner saw this plugin and decided
                    bool same;
                    try { same = Same(vals[i, f], i, vals[k, f], k); }
                    catch (Exception err) when (Fatal.Recoverable(err)) { same = true; Unreadable(versions[i].Rec, fields[f].Name); NotComparedField(f, i, k); }   // counted in Tool limits (0.5.0)
                    if (same) continue;
                    Lose(f, i, k, intended[k].Contains(f), null);
                }
            }
            // 0.38.0: a quest whose partial copies set script property values: its values and the rest of its script data can each
            // be lost, and to two different copies
            for (int i = 0; quest is not null && i < n; i++)
            {
                if (meant![i] is not { Any: true } change) continue;
                foreach (var part in quest.Lost(change))
                {
                    var (loser, winner, its) = (versions[i].Plugin, versions[part.Winner].Plugin, meant[part.Winner]);
                    if (loser.Official && winner.Official && !withOfficial || MastersOf(winner).Contains(loser.Mod.ModKey)) continue;
                    Lose(Array.FindIndex(fields, x => x.Name == PartialQuest.Field), i, part.Winner, its is not null && (quest.OneSource ? its.Any : part.Values ? its.ChangesValues : its.ChangesRest), part);
                }
            }
            void Lose(int f, int i, int k, bool winnerChanged, LostPart? part)
            {
                lostByPair.TryAdd((i, k), new());
                // The base game value: the first version that supplies this field (normally the defining plugin).
                // A record a BlueprintShips file adds: that file's own value (0.12.0).
                int o = 0;
                if (origin > 0 && prov[origin, f]) o = origin;
                else while (o < n - 1 && !prov[o, f]) o++;
                var (field, shown) = (fields[f].Name, Misread.NameOf(fields[f]));
                var (first, mine, its) = (vals[o, f], vals[i, f], vals[k, f]);
                if (part is not null)
                    (first, mine, its) = (quest!.Shown(part, quest.Used(o), quest.Used(o)), quest.Shown(part, meant![i]!.After, quest.Used(o)), quest.Shown(part, quest.InGame, quest.Used(o)));
                // 0.44.0: the parts of a field that a partial copy leaves out read as empty or 0 in its value
                string LeftOut(int of)
                {
                    try { return FieldCompare.HeldInPart(versions.Take(of + 1).Select(v => v.Rec).ToList(), fields[f]) is { } h && h.At == of ? $"(the partial form leaves out {h.Text}) " : ""; }
                    catch (Exception err) when (Fatal.Recoverable(err)) { return ""; }
                }
                // A part of the value that can't be read while it is described is counted once in Tool limits
                // (0.5.1), not dropped silently.
                bool partUnreadable = false;
                void Mark() => partUnreadable = true;
                List<Difference> Safe(Func<List<Difference>> make) { try { return make(); } catch (Exception err) when (Fatal.Recoverable(err)) { Mark(); return new(); } }
                var outerMark = Overrides.OnUnreadable;
                Overrides.OnUnreadable = Mark;   // also land flags shown as "unreadable" in the values (code review)
                try
                {
                    string original;
                    try { original = Impact.Describe(Misread.Value(null, field, first), Name); } catch (Exception err) when (Fatal.Recoverable(err)) { Mark(); original = "(could not describe)"; }
                    lostByPair[(i, k)].Add(new(field, winnerChanged,
                        part is null ? LeftOut(i) + FieldCompare.Show(versions[i].Rec, field) : FieldCompare.Show(mine, 600), part is null ? LeftOut(k) + FieldCompare.Show(versions[k].Rec, field) : FieldCompare.Show(its, 600),
                        Safe(() => Impact.Differences(field, mine, its, Name, Mark, shown)),
                        original,
                        Safe(() => Impact.Changes(field, first, mine, Name, Mark, shown)),
                        Safe(() => Impact.Changes(field, first, its, Name, Mark, shown))) { Name = shown });
                }
                finally { Overrides.OnUnreadable = outerMark; }
                if (partUnreadable) Unreadable(versions[i].Rec, field);
            }
            // Injected (field priorities make every field critical): the owning plugin holds no version. False when the
            // owner holds a version (of this type or, as the first holder, another one; 0.10.0 code review round 1).
            // Unknown (null) when the owner was read only partly or the raw pass couldn't read it: then the first
            // version decides, so a possible injection stays critical and is never shown apart as benign (round 2).
            bool? injected = null;
            if (lostByPair.Count > 0)
            {
                var owner = formKey.ModKey;
                injected = Injection(
                    origin > 0 || versions[0].Plugin.Mod.ModKey == owner || (firstHolder.TryGetValue(formKey, out var holder) && holder.Plugin.Mod.ModKey == owner),
                    partly.Any(p => p.Mod.ModKey == owner) || typeUnread.Any(t => t.Plugin.Mod.ModKey == owner));
            }
            foreach (var ((i, k), lost) in lostByPair)
            {
                var (loseRec, winRec) = (versions[i].Rec, versions[k].Rec);
                string? recName = null;
                try { recName = versions.Select(v => (v.Rec as ITranslatedNamedGetter)?.Name?.String).LastOrDefault(s => !string.IsNullOrEmpty(s)); recName = recName is null ? null : SafeText.OneLine(recName); } catch (Exception err) when (Fatal.Recoverable(err)) { }
                recLost.Add(new(formKey, loseRec.Registration.ClassType.Name, SafeText.OneLine(winRec.EditorID ?? loseRec.EditorID), recName,
                    versions[origin].Plugin.FileName, versions[i].Plugin.FileName, versions[i].Plugin.Official,
                    versions[k].Plugin.FileName, versions[k].Plugin.Official, lost) { Injected = injected, OnlyPatch = quest is not null });
            }

            if (recLost.Count > 0)
                recPartials.AddRange(versions.Where(v => FieldCompare.IsPartial(v.Rec)).Select(v =>
                    new PartialCopy(v.Plugin.FileName, formKey, v.Rec.Registration.ClassType.Name, SafeText.OneLine(versions.Select(x => x.Rec.EditorID).LastOrDefault(s => !string.IsNullOrEmpty(s))), PartialForm.Sets(v.Rec))));

            // Cost of reordering: for every pair of mods on this record (earlier e, later l, neither a master of the other),
            // which changes l made on purpose would e undo if e loaded after l instead.
            for (int e = 0; e < n; e++)
                for (int lt = e + 1; lt < n; lt++)
                {
                    var (pe, pl) = (versions[e].Plugin, versions[lt].Plugin);
                    if (pe.Official || pl.Official || MastersOf(pl).Contains(pe.Mod.ModKey)) continue;
                    // 0.38.0: whose script property values such a quest has after a move depends on every copy of it, so there is no advice
                    if (quest is not null && quest.GivesRest(e) && quest.GivesRest(lt))
                        recNoMove.Add(((pe.FileName, pl.FileName), $"{SafeText.OneLine(versions[lt].Rec.EditorID ?? versions[e].Rec.EditorID)} [{formKey}]"));
                    for (int f = 0; f < nf; f++)
                    {
                        if (!intended[lt].Contains(f) || !prov[e, f] || Scripts(f)) continue;
                        if (untold[e] || untold[lt]) try { if (Same(vals[lt, f], lt, vals[e, f], e)) continue; } catch (Exception err) when (Fatal.Recoverable(err)) { }   // said below
                        List<Difference> d;
                        try
                        {
                            if (fields[f].Name == PartialQuest.Field && PartialQuest.UndoesNothing(versions[e].Rec, versions[lt].Rec)) continue;   // 0.38.0
                            d = Impact.Differences(fields[f].Name, vals[lt, f], vals[e, f], Name);
                        } catch (Exception err) when (Fatal.Recoverable(err)) { d = new() { new("?", false) }; }
                        if (d.Count == 0 || d.All(x => x.Minor)) continue;
                        recCost.Add(((pe.FileName, pl.FileName), $"{versions[lt].Rec.Registration.ClassType.Name} {SafeText.OneLine(versions[lt].Rec.EditorID ?? formKey.ToString())}: {Misread.NameOf(fields[f])}"));
                    }
                }

            if (classes is not null)
            {
                var name = versions[0].Rec.Registration.ClassType.Name;
                var injectedHere = recLost.Count > 0 && FieldPriorityTable.IsInjected(recLost[0]);   // it ranks lost changes only
                var (cls, copies) = ConflictClasses.Rate(ConflictClasses.Compared(versions.Select(v => v.Plugin).ToList(), fields, vals, prov, origin, MastersOf,
                        (i, f) => intended[i].Contains(f), Enumerable.Range(0, n).Select(i => unsure[i] || unknownLost[i]).ToArray(), quest, meant) with { Same = (f, i, k) => Same(vals[i, f], i, vals[k, f], k) },
                    f => classes.Priorities?.Of(name, fields[f].Name, injectedHere) ?? FieldPriority.Normal);
                result.Records.Add(new(formKey, name, EditorIdOf(versions), cls, versions.Select((v, i) => new ClassedCopy(v.Plugin.FileName, copies[i])).ToList()));
            }

            result.Lost.AddRange(recLost);
            allItms.AddRange(recItms);
            result.Unused.AddRange(recUnused);
            result.Partials.AddRange(recPartials);
            foreach (var (pair, text) in recNoMove) result.NoMoveAdvice.TryAdd(pair, text);
            // translation-only fields have their own MaxChanges, so they never push a real change out (code review 0.17.0)
            foreach (var ch in recChanges)
                if ((ch.TranslationsOnly ? result.TranslationChanges : result.Changes.Count - result.TranslationChanges) < Analysis.MaxChanges)
                {
                    result.Changes.Add(ch);
                    if (ch.TranslationsOnly) result.TranslationChanges++;
                }
                else if (ch.TranslationsOnly) result.TranslationChangesNotListed++;
                else result.ChangesNotListed++;
            if (middles is not null)
                foreach (var m in middles) comparedWithout[m.FileName] = comparedWithout.GetValueOrDefault(m.FileName) + 1;
            foreach (var (pair, text) in recCost)
            {
                result.ReorderCost.TryAdd(pair, new());
                result.ReorderCost[pair].Add(text);
                costAt.TryAdd(pair, new());
                costAt[pair].Add(order[formKey]);
            }
            }
            // --max-memory and running out of memory still stop the run (Fatal.Recoverable), as they did before this catch existed
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                result.Errors.Add($"{formKey} ({Impact.TypeName(TypeShort(type))}): could not compare its versions in {string.Join(", ", versions.Select(v => v.Plugin.FileName))}, " +
                                  $"so it was skipped ({Impact.Summary(e)})");
                RecordNotCompared(Impact.Summary(e));
            }
            finally
            {
                // The fields it couldn't read are counted even when the record was skipped: they are the best clue to
                // why (code review round 3). Its findings are kept only on success (above).
                foreach (var key in recUnreadable) result.UnreadableFields[key] = result.UnreadableFields.GetValueOrDefault(key) + 1;
                // whereRecord stays set here, so a run stopped by an error from this record still names it; the next
                // record clears it at the top of the loop
            }
        }
            // A record of this type that several plugins hold and none of the paths above compared (its reason is in Errors or
            // TypeChanges) is listed as unclear, never left out silently.
            var classed = result.Records.Skip(classedBefore).Select(r => r.FormKey).ToHashSet();
            if (classes is not null)
                foreach (var (fk, _) in group)
                    if (!classed.Contains(fk) && found.TryGetValue(fk, out var copies) && copies.Count > 1)
                        result.Records.Add(ConflictClasses.NotCompared(fk, copies[0].Rec.Registration.ClassType.Name, EditorIdOf(copies), copies.Select(c => c.Plugin.FileName)));
            void Counted(string p, string text)
            {
                result.Errors.Add($"{p}: {text}");
                result.NotCompared.Add(new(p, text));
            }
            foreach (var (p, count) in notCompared)
                Counted(p, $"{count} other {Impact.TypeName(TypeShort(type))} record{(count == 1 ? " was" : "s were")} not compared, " +
                                  $"because {p} may change {(count == 1 ? "it" : "them")} too but its {Impact.TypeName(TypeShort(type))} records could not all be read");
            foreach (var (p, count) in comparedWithout)
                Counted(p, $"{count} other {Impact.TypeName(TypeShort(type))} record{(count == 1 ? " was" : "s were")} compared without its version: " +
                                  $"{p} may change {(count == 1 ? "it" : "them")} too, but its {Impact.TypeName(TypeShort(type))} records could not all be read, " +
                                  $"so its own entries (a change a later plugin overrides, an ITM, a reorder cost) are not listed");
            foreach (var (p, count) in notComparedType)
                Counted(p, $"{count} other {Impact.TypeName(TypeShort(type))} record{(count == 1 ? " was" : "s were")} not compared, " +
                                  $"because {p} may hold the first version of {(count == 1 ? "it" : "them")} as another record type, but its records' types could not all be read");
        }
        foreach (var ((plugin, field), records) in unreadFields)
            result.NotCompared.Add(new(plugin, $"{field} could not be read or compared in {records.Count} record{(records.Count == 1 ? "" : "s")} ({string.Join(", ", records.Take(5))}{(records.Count > 5 ? $" and {records.Count - 5} more" : "")})"));
        foreach (var p in textsNotCompared.Values)
        {
            var text = MissingTexts.NotCompared(p);
            result.NotCompared.Add(new(p, text));
            result.MissingTexts.Add($"{p}: {text}");
        }
        result.Errors.AddRange(result.MissingTexts);
        foreach (var (p, text, shortText) in typeProblems)
        {
            var own = result.Errors.FindIndex(e => e.StartsWith($"{p.FileName}: could not read its ", StringComparison.Ordinal));
            if (own >= 0) result.Errors[own] += $"; {shortText}";
            else result.Errors.Add(text);
        }

        // 0.36.1: an ITM whose fields Mutagen doesn't know differ in the files is none (ItmFields)
        Where = "comparing the ITMs' stored fields";
        var candidates = allItms.Select(i => i.Stored).OfType<ItmFields.Candidate>().ToList();
        var storedChanges = candidates.Count == 0 ? [] : ItmFields.Find(candidates, ItmFields.Sources(plugins,
            p => candidates.Any(c => c.Plugin.Equals(p.FileName, StringComparison.OrdinalIgnoreCase) || c.Masters!.Contains(p.Mod.ModKey))));
        foreach (var c in storedChanges.Where(c => c.NotCompared))
            result.Errors.Add($"{c.Of.Plugin}: {Impact.TypeName(c.Of.Copy.Registration.ClassType.Name)} {SafeText.OneLine(c.Of.Copy.EditorID)} [{c.Of.Copy.FormKey}] may be an ITM, but {c.Why}");
        var changedItms = storedChanges.Select(c => c.Of).ToHashSet();
        result.Itms.AddRange(allItms.Where(i => i.Stored == null || !changedItms.Contains(i.Stored)).Select(i => i.Itm));
        if (classes is not null) StoredClasses(result.Records, storedChanges);
        Where = "sorting the results";   // the command sets the next step

        // Records were worked through one type at a time; put the results back in the order the records were found,
        // so reports list them (and their first examples) as before.
        var lostInOrder = result.Lost.OrderBy(l => order[l.FormKey]).ToList();
        result.Lost.Clear(); result.Lost.AddRange(lostInOrder);
        var itms = result.Itms.OrderBy(t => order[t.FormKey]).ToList();
        result.Itms.Clear(); result.Itms.AddRange(itms);
        var classedRecords = result.Records.OrderBy(r => order[r.FormKey]).ToList();
        result.Records.Clear(); result.Records.AddRange(classedRecords);
        var unused = result.Unused.OrderBy(t => order[t.FormKey]).ToList();
        result.Unused.Clear(); result.Unused.AddRange(unused);
        var partials = result.Partials.OrderBy(t => order[t.FormKey]).ToList();
        result.Partials.Clear(); result.Partials.AddRange(partials);
        if (result.Changes.Count > 0)
        {
            var changes = result.Changes.OrderBy(t => order[t.FormKey]).ToList();   // stable: a record's fields keep their order
            result.Changes.Clear(); result.Changes.AddRange(changes);
        }
        var costs = result.ReorderCost.Select(kv => (kv.Key, Entries: kv.Value.Zip(costAt[kv.Key]).OrderBy(z => z.Second).Select(z => z.First).ToList(), First: costAt[kv.Key].Min()))
            .OrderBy(c => c.First).ToList();
        result.ReorderCost.Clear();
        foreach (var c in costs) result.ReorderCost[c.Key] = c.Entries;
        return result;
    }

    /// <summary>The EditorID of the last copy that has one that can be read, or null.</summary>
    static string? EditorIdOf(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies) =>
        SafeText.OneLine(copies.Select(c => CellCommand.EditorIdOf(c.Rec)).LastOrDefault(e => !string.IsNullOrEmpty(e)));

    /// <summary>The classes of the copies that looked identical and differ in a field Mutagen doesn't read (ItmFields).</summary>
    static void StoredClasses(List<ClassedRecord> records, IEnumerable<ItmFields.Change> changes)
    {
        var places = new Dictionary<(FormKey, string), int>();
        for (int i = 0; i < records.Count; i++) places.TryAdd((records[i].FormKey, records[i].RecordType), i);
        foreach (var c in changes)
        {
            if (!places.TryGetValue((c.Of.Copy.FormKey, c.Of.Copy.Registration.ClassType.Name), out var at)) continue;
            var (r, copies) = (records[at], records[at].Copies.ToList());
            var i = copies.FindIndex(x => x.Plugin.Equals(c.Of.Plugin, StringComparison.OrdinalIgnoreCase));
            if (i < 0) continue;
            copies[i] = copies[i] with { Class = ConflictClasses.WithStored(copies[i].Class, i == copies.Count - 1, c.NotCompared) };
            records[at] = r with { Copies = copies, Class = ConflictClasses.WithStored(r.Class, copies[i].Class) };
        }
    }
}

public class MemoryLimitException(string message) : Exception(message);
