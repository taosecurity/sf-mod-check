// Moved from an older private tool (Report.cs) into sfmodcheck on 2026-11-16.
// Writes report.md (for reading) and conflicts.json (for the next steps: load-order advice and patch rules).
using System.Text;
using System.Text.Json;

namespace SfModCheck.Conflict;


public static class Report
{
    const int RowsPerGroup = 100;

    public static void Write(string outDir, LoadOrderSetup lo, Analysis a)
    {
        Directory.CreateDirectory(outDir);
        var md = new StringBuilder();
        var official = a.Lost.Where(l => l.LoserOfficial).ToList();
        var modVsMod = a.Lost.Where(l => !l.LoserOfficial).ToList();

        md.AppendLine("# Starfield conflict report");
        md.AppendLine();
        md.AppendLine($"Generated {DateTime.Now:yyyy-MM-dd HH:mm}. Load order: {Md(lo.OrderSource)}.");
        md.AppendLine();
        if (a.Candidate is { } only)
        {
            md.AppendLine(Md(only.Note)).AppendLine();
            if (only.NotCompared.Count > 0)
            {
                md.AppendLine($"## {CandidateFilter.NotComparedHeading}").AppendLine();
                foreach (var n in only.NotCompared) md.AppendLine($"- {Md(SafeText.OneLine(n.Plugin))}: {Md(n.Why)}");
                md.AppendLine();
            }
        }
        md.AppendLine("## Summary");
        md.AppendLine();
        md.AppendLine("| | Count |");
        md.AppendLine("|---|---|");
        md.AppendLine($"| Plugins loaded | {lo.Plugins.Count} ({lo.Plugins.Count(p => p.Official)} official, {lo.Plugins.Count(p => !p.Official)} mods) |");
        md.AppendLine($"| Records overridden by mods | {a.RecordsOverriddenByMods} |");
        md.AppendLine($"| Records where an official change is lost | {official.Select(l => l.FormKey).Distinct().Count()} |");
        md.AppendLine($"| Records where one mod's change is lost to another mod | {modVsMod.Select(l => l.FormKey).Distinct().Count()} |");
        if (a.Accepted is { } ac) md.AppendLine($"| {AcceptedLabel} | {ac.Changes.Count} |");
        if (a.PrioritiesOn) md.AppendLine($"| Benign differences shown apart (field priorities) | {BenignCount(a)} |");
        md.AppendLine($"| Overrides that change nothing (ITM) | {a.Itms.Count} |");
        if (a.Unused.Count > 0) md.AppendLine($"| {UnusedHeading} | {a.Unused.Count} |");
        md.AppendLine($"| Load-order problems | {lo.Problems.Count} |");
        if (lo.RecordsNotRead > 0) md.AppendLine($"| Records not read in full | {lo.RecordsNotRead} |");
        md.AppendLine($"| Overrides that change a record's type | {a.TypeChanges.Count} |");
        md.AppendLine($"| Missing assets | {AssetsCount(a)} |");
        if (a.ArchivesCounted) md.AppendLine($"| Archives loaded (general / texture; {AssetIndex.ArchiveSlots} slots each) | {ArchiveCountText(a)} |");
        md.AppendLine();
        if (a.Records.Count > 0)
        {
            md.AppendLine(Md(ClassesIntro));
            md.AppendLine();
            md.AppendLine("| Class | Records | Meaning |");
            md.AppendLine("|---|---|---|");
            foreach (var (name, count, meaning) in ClassRows(a)) md.AppendLine($"| {name} | {count} | {meaning} |");
            md.AppendLine();
        }
        md.AppendLine("How to read the tables: **Forwardable** means the winning plugin did not mean to change that field; it just carries an older value, so a patch can copy the lost value forward safely. **Choice** means both plugins changed the same field, so someone has to pick. **No effect** means the versions differ only in list order, letter case or undocumented fields. **Lost** means an official BlueprintShips file wins: the game loads it after every mod, so no load order or patch brings the change back, and there is nothing to choose.");
        md.AppendLine();

        var allGroups = a.Lost.GroupBy(l => (l.Winner, l.Loser)).ToList();
        var recs = allGroups.SelectMany(g => Recommend.ForGroup(g, lo, a)).OrderBy(r => r.Priority).ToList();
        if (Recommend.Combined(allGroups, lo, a) is { } combined) recs.Insert(0, combined);
        md.AppendLine("## Recommended actions");
        md.AppendLine();
        var assetActions = AssetActions(a);
        if (recs.Count == 0 && a.TypeChanges.Count == 0 && assetActions.Count == 0) md.AppendLine("Nothing needs doing.");
        if (Assets.ArchiveLimitNote(a) is { } note) md.AppendLine($"- **Info** — Archive limit: {Md(note)} (\"Missing assets\" below).");
        // the archive limit (High: a crash risk) comes first, the other asset actions after the conflicts (code review 2026-11-18)
        foreach (var r in assetActions.Where(IsArchiveLimit))
            md.AppendLine($"- **{r.Level}** — {Md(r.Winner)}: {Md(r.Text)} (\"Missing assets\" below).");
        foreach (var r in recs)
        {
            md.AppendLine($"- **{r.Level}** — {(r.Winner.Length > 0 ? $"{Md(LoadOrderSetup.Display(r.Winner))} over {Md(LoadOrderSetup.Display(r.Loser))}" : "All patchable conflicts")}: {Md(r.Text)}");
            if (r.Prompt is not null)
            {
                // Indented fenced block so it stays inside the list item.
                md.AppendLine().AppendLine("  Prompt for an AI assistant:").AppendLine().AppendLine("  ```text");
                foreach (var line in r.Prompt.Replace("\r", "").Split('\n')) md.AppendLine("  " + line);
                md.AppendLine("  ```").AppendLine();
            }
        }
        foreach (var g in TypeChangesByPlugin(a))
            md.AppendLine($"- **Medium** — {Md(g.Key)}: {g.Count()} override{(g.Count() == 1 ? "" : "s")} change{(g.Count() == 1 ? "s" : "")} a record's type, so the game drops one of the two records (\"Overrides that change a record's type\" below).");
        foreach (var r in assetActions.Where(r => !IsArchiveLimit(r)))
            md.AppendLine($"- **{r.Level}** — {(r.Winner.Length > 0 ? Md(r.Winner) + ": " : "")}{Md(r.Text)} (\"Missing assets\" below).");
        if (a.Itms.Count > 0) md.AppendLine($"- **Low** — Optional: {a.Itms.Count} ITM override(s) in {Md(string.Join(", ", a.Itms.Select(i => i.Plugin).Distinct()))}. Harmless here; `sf-mod-check clean <plugin>` writes a copy without them.");
        md.AppendLine();

        if (lo.Problems.Count > 0)
        {
            md.AppendLine("## Load-order problems");
            md.AppendLine();
            foreach (var p in lo.Problems) md.AppendLine($"- {Md(p)}");   // one line already (LoadOrderSetup.AddProblem)
            md.AppendLine();
        }

        if (lo.RecordsNotRead > 0)
        {
            md.AppendLine("## Records not read in full");
            md.AppendLine();
            foreach (var p in lo.NotRead) md.AppendLine($"- {Md(p)}");
            md.AppendLine();
        }

        if (a.TypeChanges.Count > 0)
        {
            md.AppendLine("## Overrides that change a record's type");
            md.AppendLine();
            md.AppendLine($"A plugin has a record whose FormID belongs to an earlier record of another type. {Md(TypeChanges.Hint)}");
            md.AppendLine();
            md.AppendLine("| Record | Plugin | Finding |");
            md.AppendLine("|---|---|---|");
            foreach (var t in a.TypeChanges)
                md.AppendLine($"| {Code(t.FormKey.ToString())} {Md(t.EditorID)} | {Md(t.Plugin)} | {Md(t.Text)} |");
            md.AppendLine();
        }

        md.AppendLine("## Missing assets");
        md.AppendLine();
        md.AppendLine(Md(AssetsIntro(a)));
        md.AppendLine();
        if (a.ArchivesCounted)
        {
            md.AppendLine(Md(ArchiveCountIntro(a)));
            md.AppendLine();
            foreach (var w in Assets.ArchiveLimitWarnings(a)) md.AppendLine($"- **WARNING** {Md(w)}.");
            if (Assets.ArchiveLimitNote(a) is { } info) md.AppendLine($"- **Info** {Md(info)}.");
            if (Assets.ArchiveLimitWarnings(a).Count > 0 || Assets.ArchiveLimitNote(a) != null) md.AppendLine();
        }
        if (a.AssetsChecked)
        {
            md.AppendLine(Md(Hints.For("assets")));
            md.AppendLine();
            foreach (var (archive, why) in a.UnreadableArchives)
                md.AppendLine($"- **WARNING** archive {Md(archive)} can't be read ({Md(SafeText.OneLine(why))}), so its files count as missing.");
            if (a.UnreadableArchives.Count > 0) md.AppendLine();
            if (a.MissingAssets.Count == 0) { md.AppendLine(a.AssetsFailed != null ? "None found before the check stopped." : "None found."); md.AppendLine(); }
            foreach (var g in AssetsByPlugin(a))
            {
                md.AppendLine($"### {Md(g.Key)}");
                md.AppendLine();
                md.AppendLine("| Severity | Kind | File | Used by |");
                md.AppendLine("|---|---|---|---|");
                foreach (var f in g.Take(RowsPerGroup))
                    md.AppendLine($"| {f.Severity} | {f.Kind} | {(f.Script is null ? "" : Md(f.Script) + " ")}{Code(f.Path)}{(f.Console is null ? "" : $" ({Md(f.Console)})")} | {Md(Assets.Users(f.Users))} |");
                if (g.Count() > RowsPerGroup) md.AppendLine($"\n… {g.Count() - RowsPerGroup} more in conflicts.json");
                md.AppendLine();
            }
        }

        md.AppendLine("## Official changes lost to mods");
        md.AppendLine();
        md.AppendLine("A mod built without a DLC or update as a master overrides a record that the DLC or update also changed. Where the mod wins, the official change is undone in game.");
        md.AppendLine();
        WriteGroups(md, official, lo, a);

        md.AppendLine("## Mod changes lost to other mods");
        md.AppendLine();
        WriteGroups(md, modVsMod, lo, a);

        if (a.Accepted is { } accepted)
        {
            md.AppendLine($"## {AcceptedHeading}");
            md.AppendLine();
            md.AppendLine(Md(AcceptedIntro));
            md.AppendLine();
            foreach (var w in accepted.Warnings) md.AppendLine($"- **WARNING** {Md(w)}");
            foreach (var line in accepted.GroupLines) md.AppendLine($"- {Md(line)}.");
            if (accepted.Warnings.Count + accepted.GroupLines.Count > 0) md.AppendLine();
            if (accepted.Changes.Count == 0) { md.AppendLine("None."); md.AppendLine(); }
            else
            {
                md.AppendLine("| Record | Winning plugin | Loses changes from | Field | Kind | Accepted by | Lost value | Winning value |");
                md.AppendLine("|---|---|---|---|---|---|---|---|");
                foreach (var x in accepted.Changes)
                    foreach (var (l, f) in x.Change.Fields.Select(f => (x.Change, f)))
                        md.AppendLine($"| {Md(l.RecordType)} {Md(SafeText.OneLine(l.EditorID))} {Code(l.FormKey.ToString())} | {Md(LoadOrderSetup.Display(l.Winner))} | {Md(LoadOrderSetup.Display(l.Loser))} | {(a.CriticalFields.Contains(f) ? CriticalNote : "")}{Md(f.Name)} | {Impact.Kind(l, f)} | {Md(string.Join(", ", x.By))} | {Cut(f.LoserValue)} | {Cut(f.WinnerValue)} |");
                md.AppendLine();
            }
        }

        if (a.PrioritiesOn)
        {
            md.AppendLine("## Benign differences (not counted as lost)");
            md.AppendLine();
            md.AppendLine(Md(BenignIntro));
            md.AppendLine();
            if (a.Benign.Count == 0) { md.AppendLine("None found."); md.AppendLine(); }
            else
            {
                var table = FieldPriorityTable.Load();
                md.AppendLine("| Record | Winning plugin | Loses changes from | Field | Priority | Lost value | Winning value |");
                md.AppendLine("|---|---|---|---|---|---|---|");
                var rows = a.Benign.SelectMany(l => l.Fields.Select(f => (l, f))).ToList();
                foreach (var (l, f) in rows.Take(BenignRows))
                    md.AppendLine($"| {Md(l.RecordType)} {Md(SafeText.OneLine(l.EditorID))} {Code(l.FormKey.ToString())} | {Md(LoadOrderSetup.Display(l.Winner))} | {Md(LoadOrderSetup.Display(l.Loser))} | {Md(f.Name)} | {table.NameOf(l, f)} | {Cut(f.LoserValue)} | {Cut(f.WinnerValue)} |");
                if (rows.Count > BenignRows) md.AppendLine($"\n… {rows.Count - BenignRows} more fields in conflicts.json");
                md.AppendLine();
            }
        }

        md.AppendLine("## Overrides that change nothing (ITM)");
        md.AppendLine();
        md.AppendLine("Harmless on their own, but they can undo another plugin's change if they load later. Often a sign of an outdated or carelessly saved plugin.");
        md.AppendLine();
        md.AppendLine("| Plugin | ITM records | Examples |");
        md.AppendLine("|---|---|---|");
        foreach (var g in a.Itms.GroupBy(i => i.Plugin).OrderByDescending(g => g.Count()))
            md.AppendLine($"| {Md(g.Key)} | {g.Count()} | {string.Join(", ", g.Take(5).Select(i => $"{Md(i.RecordType)} {Md(SafeText.OneLine(i.EditorID ?? i.FormKey.ToString()))}"))} |");
        md.AppendLine();

        if (a.Unused.Count > 0)
        {
            md.AppendLine($"## {UnusedHeading}");
            md.AppendLine();
            md.AppendLine(UnusedText);
            md.AppendLine();
            md.AppendLine("| Plugin | Quest | Script property | Value it sets | Value that counts instead |");
            md.AppendLine("|---|---|---|---|---|");
            foreach (var u in a.Unused)
                md.AppendLine($"| {Md(u.Plugin)} | {Md(u.EditorID)} {Code(u.FormKey.ToString())} | {Md($"{u.Value.Script}.{u.Value.Property}")} | {Cut(u.Value.Held)} | {(u.Value.Used is { } used ? $"{Cut(used)} (from {Md(u.Value.From)})" : Md(u.Value.Without))} |");
            md.AppendLine();
        }

        var partials = a.PartialForms();
        if (partials.Count > 0)
        {
            md.AppendLine($"## {PartialHeading}");
            md.AppendLine();
            md.AppendLine(PartialText);
            md.AppendLine();
            md.AppendLine("| Plugin | Record | Fields it sets |");
            md.AppendLine("|---|---|---|");
            foreach (var p in partials) md.AppendLine($"| {Md(p.Plugin)} | {Md(p.RecordType)} {Md(p.EditorID)} {Code(p.FormKey.ToString())} | {Md(p.Sets.Text)} |");
            md.AppendLine();
        }

        md.AppendLine("## Load order used");
        md.AppendLine();
        md.AppendLine("| # | Plugin | Official | Masters |");
        md.AppendLine("|---|---|---|---|");
        foreach (var p in lo.Plugins)
            md.AppendLine($"| {p.Index} | {Md(p.FileName)} | {(p.Official ? "yes: " + LoadOrderSetup.OfficialName(p.FileName) : "")} | {Md(SafeText.OneLine(string.Join(", ", p.Masters)))} |");
        md.AppendLine();

        md.AppendLine("## What this report does not check");
        md.AppendLine();
        md.AppendLine($"- Fields ignored as bookkeeping or engine-generated: {string.Join(", ", FieldCompare.IgnoredFields.Order())}; also the 3 unused bytes after a cell grid's land flags (XCLC), which hold junk in the official files.");
        md.AppendLine("- Child records (cell references, quest dialogue, navmeshes) are checked as records of their own, not as part of their parent.");
        md.AppendLine($"- {Md(AssetsNotChecked(a))}");
        if (a.PrioritiesOn) md.AppendLine($"- {Md(PrioritiesNote)}");
        md.AppendLine();

        if (a.UnreadableFields.Count > 0 || a.Errors.Count > 0)
        {
            md.AppendLine("## Tool limits hit");
            md.AppendLine();
            md.AppendLine("Fields Mutagen could not read were skipped, so conflicts in them are not reported.");
            md.AppendLine();
            foreach (var (k, v) in a.UnreadableFields.OrderByDescending(kv => kv.Value)) md.AppendLine($"- {Md(k)}: {v} times");
            foreach (var e in a.Errors.Take(50)) md.AppendLine($"- {Md(SafeText.OneLine(e))}");
            if (a.Errors.Count > 50) md.AppendLine($"- … and {a.Errors.Count - 50} more errors (see conflicts.json)");
            md.AppendLine();
        }

        File.WriteAllText(Path.Combine(outDir, "report.md"), md.ToString());
        HtmlReport.Write(Path.Combine(outDir, "report.html"), lo, a);
        var json = new
        {
            generated = DateTime.Now,
            loadOrder = lo.Plugins.Select(p => new { p.Index, p.FileName, p.Official, p.Masters }),
            loadOrderSource = lo.OrderSource,
            loadOrderProblems = lo.Problems,
            recordsNotRead = lo.NotRead,
            a.RecordsOverriddenByMods,
            lost = a.Lost.Select(LostJson),
            itms = a.Itms.Select(i => new { i.Plugin, formKey = i.FormKey.ToString(), i.RecordType, i.EditorID }),
            a.UnreadableFields,
            a.Errors,
            typeChanges = a.TypeChanges.Select(t => new { formKey = t.FormKey.ToString(), t.EditorID, t.Plugin, t.PluginType, t.First, t.FirstType, finding = t.Text }),
            // 0.6.0: assetsChecked is false with --no-assets (then the lists are empty because nothing was checked)
            assetsChecked = a.AssetsChecked,
            archivesRead = a.ArchivesRead,
            inheritedAssetUses = a.AssetsInherited,
            // why the assets step or the archive count stopped part way, else null (also in errors)
            assetsFailed = a.AssetsFailed,
            // missingAssets keeps the 0.13.0 kinds (script, model): sf-load-order 0.1.3 counts every non-script entry
            // there as a model. The 0.14.0 kinds (material, texture, sound) go to missingFiles, with the same keys.
            missingAssets = AssetsByPlugin(a).SelectMany(g => g).Where(f => IsOldKind(f.Kind)).Select(AssetJson),
            missingFiles = AssetsByPlugin(a).SelectMany(g => g).Where(f => !IsOldKind(f.Kind)).Select(AssetJson),
            unreadableArchives = a.UnreadableArchives.Select(u => new { archive = u.Archive, why = u.Why }),
            // 0.6.0: the archives the game would load per registry (null when not counted); slots is the game's limit
            archiveCounts = a.ArchivesCounted ? new { gnrl = a.GnrlArchives, dx10 = a.Dx10Archives, slots = AssetIndex.ArchiveSlots } : null,
            archiveLimitWarnings = Assets.ArchiveLimitWarnings(a),
            // 0.40.0: only when a count is over the slots; else null
            archiveLimitFix = a.LimitFix is { } lf ? new
            {
                state = lf.State switch { Ba2LimitFix.Status.NotFound => "notFound", Ba2LimitFix.Status.Unconfirmed => "unconfirmed", Ba2LimitFix.Status.Failed => "failed", Ba2LimitFix.Status.OtherVersion => "otherVersion", _ => "confirmed" },
                why = lf.Why.Length > 0 ? lf.Why : null, log = lf.LogPath, gameVersion = lf.GameVersion,
                inGame = lf.InGame is { } lt ? new { gnrl = lt.Gnrl, gnrlOverflow = lt.GnrlOverflow, dx10 = lt.Dx10, dx10Overflow = lt.Dx10Overflow } : null,
                note = Assets.ArchiveLimitNote(a),
            } : null,
            // 0.41.0: the class of every record a mod overrides that two or more plugins hold, and of each plugin's copy
            // (ConflictClasses.cs); recordClasses counts them
            recordClasses = ConflictClasses.Counts(a.Records).ToDictionary(c => ConflictClasses.Name(c.Class), c => c.Count),
            records = a.Records.Select(r => new
            {
                formKey = r.FormKey.ToString(), recordType = r.RecordType, editorID = r.EditorID, @class = ConflictClasses.Name(r.Class), accepted = r.Accepted,
                copies = r.Copies.Select(c => new { plugin = c.Plugin, @class = ConflictClasses.Name(c.Class) }),
            }),
        };
        var options = new JsonSerializerOptions { WriteIndented = true };
        // --no-priorities writes 0.9.1's `lost` entries; with priorities on, each lost entry and field gets its priority
        // and a "benign" array (the same shape as "lost") holds the differences shown apart.
        var root = a.PrioritiesOn || a.Unused.Count > 0 || a.Candidate != null || a.Accepted != null || partials.Count > 0 ? JsonSerializer.SerializeToNode(json, options)! : null;
        if (a.Unused.Count > 0)   // 0.38.0: only when there is one
            root!["unusedScriptProperties"] = JsonSerializer.SerializeToNode(a.Unused.Select(u => new
            {
                u.Plugin, formKey = u.FormKey.ToString(), u.EditorID, script = u.Value.Script, property = u.Value.Property,
                value = u.Value.Held, gameUses = u.Value.Used, gameUsesFrom = u.Value.Used is null ? null : u.Value.From,
            }), options);
        if (partials.Count > 0)   // 0.44.0: only when there is one
            root!["partialForms"] = JsonSerializer.SerializeToNode(partials.Select(p => new { plugin = p.Plugin, formKey = p.FormKey.ToString(), recordType = p.RecordType, editorID = p.EditorID, sets = p.Sets.Names, unreadable = p.Sets.Unread, inDoubt = p.Sets.Unsure }), options);
        if (a.Candidate is { } c)   // 0.39.0: only with --candidate
            root!["candidate"] = JsonSerializer.SerializeToNode(new { name = c.Name, plugins = c.Plugins, notCompared = c.NotCompared.Select(n => new { plugin = n.Plugin, why = n.Why }) }, options);
        if (a.Accepted is { } acc)   // 0.41.0: only with --accept-file
        {
            // the entries in the shape of "lost"
            var entries = JsonSerializer.SerializeToNode(acc.Changes.Select(c => LostJson(c.Change)), options)!.AsArray();
            for (int i = 0; i < acc.Changes.Count; i++) entries[i]!["acceptedBy"] = JsonSerializer.SerializeToNode(acc.Changes[i].By, options);
            root!["accepted"] = entries;
            root["acceptFiles"] = JsonSerializer.SerializeToNode(new
            {
                files = acc.Files, warnings = acc.Warnings,
                groups = acc.Groups.Select(g => new { name = g.Name, source = g.Source, leftOut = g.LeftOut, hidden = acc.HiddenBy(g).Count }),
            }, options);
        }
        File.WriteAllText(Path.Combine(outDir, "conflicts.json"),
            a.PrioritiesOn ? WithPriorities(root!, a, options) : root?.ToJsonString(options) ?? JsonSerializer.Serialize(json, options));
    }

    static object LostJson(LostChange l) => new { formKey = l.FormKey.ToString(), l.RecordType, l.EditorID, l.Loser, l.LoserOfficial, l.Winner, l.Fields };

    // 0.41.0: what report.md and report.html say
    internal const string ClassesIntro = "How bad each conflict is: the class of every record that a mod overrides and two or more plugins hold. " +
        "conflicts.json has each record's class, and one for each plugin's copy, under \"records\".";
    /// <summary>The table of the classes: "clash", "9, 4 of them accepted", what it means.</summary>
    internal static IEnumerable<(string Name, string Records, string Meaning)> ClassRows(Analysis a) => ConflictClasses.Counts(a.Records).Select(c =>
        (ConflictClasses.Name(c.Class), c.Count + (a.Records.Count(r => r.Class == c.Class && r.Accepted) is > 0 and var n ? $", {n} of them accepted" : ""), ConflictClasses.Meaning(c.Class)));

    internal const string AcceptedLabel = "Lost changes you accept (--accept-file)";
    internal const string AcceptedHeading = "Lost changes you accept (not counted)";
    internal const string AcceptedIntro = "A line or a group in a file given with --accept-file accepts these lost changes. They are still lost in the game. " +
        "They are listed here for completeness, and are not in the counts above and get no recommendation.";
    internal const string AcceptLinesIntro = "Lines that accept these lost changes, for a text file given with --accept-file:";

    internal const string PartialHeading = "Partial forms of these records";
    /// <summary>0.44.0: what report.md and report.html say over the list.</summary>
    internal const string PartialText = "A partial form (record flag 0x4000) sets only some fields, and the game keeps the earlier copy's value for the others. " +
        "So a field that isn't named here is not 0 or empty in the game because of this copy.";

    internal const string UnusedHeading = "Script property values that count as not used by the game";
    /// <summary>0.38.0: what report.md and report.html say over the list.</summary>
    internal const string UnusedText = "These plugins set a script property in a partial copy of a quest, and " + PartialQuest.Fact + ". " +
        "So the values are no change that wins, and none that is lost. Set them from a script, or ship a full copy of the quest.";

    static string WithPriorities(System.Text.Json.Nodes.JsonNode root, Analysis a, JsonSerializerOptions options)
    {
        var table = FieldPriorityTable.Load();
        var lost = a.Lost.Select((l, i) => (l, root["lost"]!.AsArray(), i));
        var accepted = (a.Accepted?.Changes ?? []).Select((c, i) => (c.Change, root["accepted"]!.AsArray(), i));   // 0.41.0
        foreach (var (l, entries, i) in lost.Concat(accepted))
        {
            entries[i]!["priority"] = l.Fields.Any(a.CriticalFields.Contains) ? "critical" : "normal";
            var fields = entries[i]!["Fields"]!.AsArray();
            for (int j = 0; j < l.Fields.Count; j++) fields[j]!["priority"] = a.CriticalFields.Contains(l.Fields[j]) ? "critical" : "normal";
        }
        var benign = JsonSerializer.SerializeToNode(a.Benign.Select(LostJson), options)!.AsArray();
        for (int i = 0; i < a.Benign.Count; i++)
        {
            var fields = benign[i]!["Fields"]!.AsArray();
            for (int j = 0; j < a.Benign[i].Fields.Count; j++) fields[j]!["priority"] = table.NameOf(a.Benign[i], a.Benign[i].Fields[j]);
        }
        var obj = root.AsObject();
        obj["benign"] = benign;
        obj["fieldPriorities"] = new System.Text.Json.Nodes.JsonObject
        {
            ["source"] = "the conflict priority table (data\\field-priorities.txt, MPL-2.0, see NOTICE)",
            ["criticalEntries"] = a.Lost.Count(l => l.Fields.Any(a.CriticalFields.Contains)),
            ["benignEntries"] = a.Benign.Count,
        };
        return root.ToJsonString(options);
    }

    const int BenignRows = 500;

    /// <summary>The summary cell for the benign differences: "12 fields in 9 records".</summary>
    public static string BenignCount(Analysis a)
    {
        var f = a.Benign.Sum(l => l.Fields.Count);
        var r = a.Benign.Select(l => l.FormKey).Distinct().Count();
        return $"{f} field{(f == 1 ? "" : "s")} in {r} record{(r == 1 ? "" : "s")}";
    }

    public const string BenignIntro =
        "These fields differ between the plugin that lost the change and the winner, but the conflict priority table rates them as harmless " +
        "(benign: most Editor IDs, the Master reference lists a location keeps, and a few tree links) " +
        "or doesn't compare them at all " +
        "(ignore). They are listed here for completeness and are not counted as lost changes, not recommended for a patch " +
        "and not in the counts above. Run with --no-priorities to count them as lost changes, as sf-mod-check 0.9.1 did.";

    // In the Impact cell of a critical field (report.md); report.html shows a badge.
    public const string CriticalNote = "Critical (field priority): ";

    public const string PrioritiesNote =
        "Field priorities come from the table data\\field-priorities.txt (MPL-2.0, see NOTICE): " +
        "fields the table ignores or rates benign are listed under \"Benign differences\" instead of as lost changes, and critical " +
        "fields (the FormID and Game Setting names, and the fields of a record injected into another plugin's FormIDs) are " +
        "marked and listed first. One departure: a location's Added and Removed reference lists stay normal, because quest " +
        "aliases read them. Use --no-priorities to turn this off.";

    static string Cut(string s) => Md(s.Length > 160 ? s[..160] + "…" : s);

    /// <summary>Type-changing overrides by plugin, in load order (one recommendation per plugin, in both reports).</summary>
    public static List<IGrouping<string, TypeChange>> TypeChangesByPlugin(Analysis a) => a.TypeChanges.GroupBy(t => t.Plugin).ToList();

    // The assets check (0.6.0 part 2), shared by report.md, report.html and conflicts.json.

    /// <summary>One missing script or model with its plugin, flattened for the reports.</summary>
    public record AssetRow(string Plugin, string Severity, string Kind, string Path, string? Script, IReadOnlyList<string> Users, string Text, string? Console = null);

    /// <summary>The kinds conflicts.json's missingAssets held up to 0.13.0; the others go to missingFiles.</summary>
    internal static bool IsOldKind(string kind) => kind is "script" or "model";

    static object AssetJson(AssetRow f) =>
        new { plugin = f.Plugin, severity = f.Severity, kind = f.Kind, path = f.Path, script = f.Script, users = f.Users, finding = f.Text };

    /// <summary>Missing assets by plugin in load order; in each plugin the scripts (ERROR) before the models (WARNING),
    /// each kind in path order.</summary>
    public static List<IGrouping<string, AssetRow>> AssetsByPlugin(Analysis a) =>
        a.MissingAssets.GroupBy(f => f.Plugin)
            .SelectMany(g => g.OrderBy(f => KindOrder(f.Asset.Kind)).ThenBy(f => f.Asset.Path, StringComparer.Ordinal))
            .Select(f => new AssetRow(f.Plugin, f.Asset.Severity, f.Asset.Kind, f.Asset.Path, f.Asset.Script, f.Asset.Users, f.Asset.Text, f.Asset.Console))
            .GroupBy(r => r.Plugin).ToList();

    /// <summary>The summary count: "3 (1 script, 2 models)", "0" or "not checked (--no-assets)".</summary>
    public static string AssetsCount(Analysis a)
    {
        if (!a.AssetsChecked) return a.AssetsFailed != null ? "not checked (the step stopped)" : "not checked (--no-assets)";
        if (a.MissingAssets.Count == 0) return "0";
        return $"{a.MissingAssets.Count} ({Kinds(a)})";
    }

    /// <summary>"1 script, 2 models", with textures, materials, sounds and any other kind added only when there are
    /// some (0.14.0), so a run with none reads as before.</summary>
    public static string Kinds(Analysis a)
    {
        int N(string k) => a.MissingAssets.Count(f => f.Asset.Kind == k);
        string One(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
        var s = N("script");
        var parts = new List<string> { One(s, "script"), One(N("model"), "model") };
        if (N("texture") is var t and > 0) parts.Add(One(t, "texture"));
        if (N("material") is var m and > 0) parts.Add(One(m, "material"));
        if (N("mesh") is var me and > 0) parts.Add($"{me} mesh{(me == 1 ? "" : "es")}");
        if (N("sound") is var so and > 0) parts.Add(One(so, "sound"));
        if (N("sound-event") is var se and > 0) parts.Add(One(se, "sound event"));
        // any other kind still counts, so the parts add up to the total (as AssetActions does); a guard only:
        // conflict makes no kind beyond these seven today (face data is looked for only in release)
        var other = a.MissingAssets.Count(f => KindOrder(f.Asset.Kind) == 7);
        if (other > 0) parts.Add($"{other} other");
        return string.Join(", ", parts);
    }

    static int KindOrder(string kind) => kind switch { "script" => 0, "model" => 1, "mesh" => 2, "material" => 3, "texture" => 4, "sound" => 5, "sound-event" => 6, _ => 7 };

    /// <summary>The section's first paragraph: what was checked, or that the check was off.</summary>
    public static string AssetsIntro(Analysis a) => !a.AssetsChecked
        ? (a.AssetsFailed != null ? $"Not checked: the step stopped ({a.AssetsFailed}); \"Tool limits hit\" below has the details." : "Not checked: the run used --no-assets.")
        : (a.AssetsFailed != null ? $"The check stopped part way ({a.AssetsFailed}), so this list may be incomplete. " : "") +
          "Every script a mod plugin's records attach needs its .pex, and every model a record names needs its file, as a " +
          "loose file under Data or inside an archive the game loads (the archives of every active plugin and those the " +
          $"game's INI lists). Checked {a.AssetScriptUses} script use{(a.AssetScriptUses == 1 ? "" : "s")} and {a.AssetModelUses} " +
          $"model use{(a.AssetModelUses == 1 ? "" : "s")}, and {a.AssetMaterialUses} material and {a.AssetTextureUses} texture path{(a.AssetTextureUses == 1 ? "" : "s")} " +
          "(named by records, by the mods' own .nif files and by their .mat files), " +
          (a.AssetMeshUses > 0 ? $"{a.AssetMeshUses} geometry (.mesh) file{(a.AssetMeshUses == 1 ? "" : "s")} named by the mods' own .nif files, " : "") +
          (a.AssetSoundUses > 0 ? $"{(a.AssetSoundEventUses > 0 ? "" : "and ")}{a.AssetSoundUses} streamed sound{(a.AssetSoundUses == 1 ? "" : "s")} of the mods' own sound banks, " : "") +
          (a.AssetSoundEventUses > 0 ? $"and {a.AssetSoundEventUses} Wwise sound event{(a.AssetSoundEventUses == 1 ? "" : "s")} named by records (each must be in a loaded bank's manifest and bank), " : "") +
          $"in the mod plugins against {a.ArchivesRead} archive{(a.ArchivesRead == 1 ? "" : "s")} " +
          "and the loose files; a material also counts when a loaded material database (the game's or a plugin's own .cdb) holds it. A missing script is an ERROR (that record's script never runs); a missing model, mesh, material, texture or sound is a WARNING " +
          "(an empty or error mesh, a missing part of a model, a wrong-looking surface, or silence, in game). Official plugins are not checked, and neither is a missing path an override " +
          "inherits: when the version it overrides names the same path, the mistake isn't the override's" +
          (a.AssetsInherited > 0 ? $" ({a.AssetsInherited} such use{(a.AssetsInherited == 1 ? "" : "s")} left out; --verbose lists them)." : ".");

    /// <summary>The summary cell: "102 / 151", with "(over the limit)" when either is over 256.</summary>
    public static string ArchiveCountText(Analysis a) =>
        $"{a.GnrlArchives} / {a.Dx10Archives}{(Assets.ArchiveLimitWarnings(a).Count > 0 ? " (over the limit)" : Assets.ArchiveLimitNote(a) != null ? " (over 256, handled by BA2 Limit Fix)" : "")}";

    /// <summary>The archive-count paragraph of the "Missing assets" section (shown with --no-assets too).</summary>
    public static string ArchiveCountIntro(Analysis a) =>
        $"Archives the game loads for this load order: {a.GnrlArchives} general (GNRL) and {a.Dx10Archives} texture (DX10). " +
        $"The game has {AssetIndex.ArchiveSlots} slots for each kind; {(a.LimitFix?.State == Ba2LimitFix.Status.Confirmed ? "without BA2 Limit Fix, " : "")}more than that leads to memory damage, wrong textures or crashes. " +
        "Counted: the archives named after each active plugin and those the game's INI lists (other languages' voice archives don't load and aren't counted). " +
        "Each archive is counted by its header type (GNRL general, DX10 texture), as the game does, so a GNRL archive named \"- Textures.ba2\" counts as general." +
        (a.UnreadableArchives.Count is var u and > 0
            ? $" {u} archive{(u == 1 ? "" : "s")} couldn't be read and {(u == 1 ? "isn't" : "aren't")} in either count, so the true counts may be higher: " +
              string.Join(", ", a.UnreadableArchives.Take(3).Select(x => x.Archive)) + (u > 3 ? $" and {u - 3} more" : "") + "."
            : "");

    /// <summary>The "What this report does not check" line about assets.</summary>
    public static string AssetsNotChecked(Analysis a) => a.AssetsChecked
        ? "Voice and animation files, .mesh geometry that only other mods' or the game's .nif files name, the streamed sounds of banks other than the mods' own, and script parents are not checked, and neither are official plugins' assets."
        : a.AssetsFailed != null
            ? $"Scripts, models and other assets are not checked: the step stopped ({a.AssetsFailed})."
            : "Scripts, models and other assets are not checked (--no-assets); only plugin records.";

    /// <summary>Recommended actions for the assets check: one per plugin (Medium when a script is missing, Low when
    /// none is), one per archive that can't be read (Medium), and first one per archive registry over the game's
    /// 256 slots (High, Winner "Archive limit"). Winner holds the plugin or archive name.</summary>
    public static bool IsArchiveLimit(Recommendation r) => r.Winner == "Archive limit" && r.Loser.Length == 0;

    /// <summary>"a", "a and b", "a, b and c".</summary>
    static string Join(List<string> items) =>
        items.Count <= 1 ? string.Join("", items) : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];

    static readonly (string Kind, string Effect)[] KindEffects =
    {
        ("script", "those records' scripts never run"), ("model", "those records show an empty or error mesh"),
        ("mesh", "parts of those models don't show"),
        ("material", "those surfaces look wrong"), ("texture", "those surfaces look wrong"), ("sound", "those sounds are silent"),
        ("sound-event", "those sounds are silent"),
    };

    public static List<Recommendation> AssetActions(Analysis a)
    {
        var list = new List<Recommendation>();
        foreach (var w in Assets.ArchiveLimitWarnings(a))
            list.Add(new Recommendation(a.LimitFix?.State == Ba2LimitFix.Status.Unconfirmed ? 2 : 1, "Archive limit", "", w));
        foreach (var g in AssetsByPlugin(a))
        {
            // each kind counted and its effect named (code review 0.14.0: textures, materials and sounds aren't models)
            var parts = new List<string>();
            var effects = new List<string>();
            foreach (var (kind, effect) in KindEffects)
            {
                var n = g.Count(f => f.Kind == kind);
                if (n == 0) continue;
                parts.Add($"{n} missing {(kind == "sound-event" ? "sound event" : kind)}{(n == 1 ? "" : kind == "mesh" ? "es" : "s")}");
                if (!effects.Contains(effect)) effects.Add(effect);
            }
            // any other kind still gets a count and an effect, never a blank action
            var other = g.Count(f => !KindEffects.Any(k => k.Kind == f.Kind));
            if (other > 0)
            {
                parts.Add($"{other} other missing file{(other == 1 ? "" : "s")}");
                effects.Add("the game can't find those files");
            }
            var s = g.Count(f => f.Kind == "script");
            list.Add(new Recommendation(s > 0 ? 2 : 3, g.Key, "",
                $"{Join(parts)}; {Join(effects)}. Reinstall the mod or ask its author for the missing files"));
        }
        foreach (var (archive, _) in a.UnreadableArchives)
            list.Add(new Recommendation(2, archive, "", "this archive can't be read, so its files count as missing. Check the file (reinstall the mod that brings it)"));
        return list;
    }

    // Plugin text in report.md, in table cells, list items and headings (0.5.1: everywhere): "|" would end a cell early,
    // < > could start HTML, [ ] a link, and ` * _ a code span or emphasis (an EditorID with a backtick paired with the
    // FormKey's code span). Each character is escaped once, so an escape never gets escaped again.
    public static string Md(string? s)
    {
        var sb = new StringBuilder((s ?? "").Length);
        foreach (var c in s ?? "")
        {
            if (c is '\\' or '|' or '<' or '>' or '[' or ']' or '`' or '*' or '_') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    // A code span that holds any text (a FormKey's file name may contain backticks): the fence is one backtick longer
    // than the longest run inside, padded with spaces when the text starts or ends with one (CommonMark). Backslashes
    // are literal in a code span, but GitHub's tables still split on "|", so that one is escaped.
    public static string Code(string s)
    {
        int run = 0, longest = 0;
        foreach (var c in s) { run = c == '`' ? run + 1 : 0; longest = Math.Max(longest, run); }
        var fence = new string('`', longest + 1);
        var pad = s.StartsWith('`') || s.EndsWith('`') ? " " : "";
        return fence + pad + s.Replace("|", "\\|") + pad + fence;
    }

    static void WriteGroups(StringBuilder md, List<LostChange> items, LoadOrderSetup lo, Analysis a)
    {
        if (items.Count == 0) { md.AppendLine("None found."); md.AppendLine(); return; }
        // 0.15.0: a Lost column (fields lost to an official BlueprintShips file, Impact.Kind "Lost"), which before
        // counted in none of the columns
        md.AppendLine("| Winning plugin | Loses changes from | Records | Forwardable fields | Choice fields | Lost fields | No effect |");
        md.AppendLine("|---|---|---|---|---|---|---|");
        var groups = items.GroupBy(l => (l.Winner, l.Loser)).OrderByDescending(g => g.Count()).ToList();
        foreach (var g in groups)
            md.AppendLine($"| {Md(LoadOrderSetup.Display(g.Key.Winner))} | {Md(LoadOrderSetup.Display(g.Key.Loser))} | {g.Count()} | {Impact.CountKind(g, "Forwardable")} | {Impact.CountKind(g, "Choice")} | {Impact.CountKind(g, "Lost")} | {Impact.CountKind(g, "No effect")} |");
        md.AppendLine();
        foreach (var g in groups)
        {
            md.AppendLine($"### {Md(LoadOrderSetup.Display(g.Key.Winner))} over {Md(LoadOrderSetup.Display(g.Key.Loser))}");
            md.AppendLine();
            md.AppendLine("**Impact:**");
            md.AppendLine();
            foreach (var line in Impact.ForGroup(g)) md.AppendLine($"- {Md(line)}");
            var recs = Recommend.ForGroup(g, lo, a);
            if (recs.Count > 0)
            {
                md.AppendLine();
                md.AppendLine("**Recommendation:**");
                md.AppendLine();
                foreach (var r in recs.OrderBy(r => r.Priority)) md.AppendLine($"- **{r.Level}** — {Md(r.Text)}");
            }
            md.AppendLine();
            md.AppendLine("| Record | Field | Kind | Impact | Lost value | Winning value |");
            md.AppendLine("|---|---|---|---|---|---|");
            foreach (var l in g.Take(RowsPerGroup))
                foreach (var f in l.Fields)
                    md.AppendLine($"| {Md(l.RecordType)} {Md(SafeText.OneLine(l.EditorID))} {Code(l.FormKey.ToString())} | {Md(f.Name)} | {Impact.Kind(l, f)} | {(a.CriticalFields.Contains(f) ? CriticalNote : "")}{Md(Impact.Flat(Impact.ForField(l, f)))} | {Cut(f.LoserValue)} | {Cut(f.WinnerValue)} |");
            if (g.Count() > RowsPerGroup) md.AppendLine($"\n… {g.Count() - RowsPerGroup} more records in conflicts.json");
            md.AppendLine();
            md.AppendLine(AcceptLinesIntro);
            md.AppendLine();
            foreach (var l in g.Take(RowsPerGroup)) md.AppendLine("    " + AcceptedConflicts.LineFor(l));   // indented code, so nothing in it is Markdown
            md.AppendLine();
        }
    }
}
