// `sf-mod-check clean` (0.34.0), plan step B6: the report model. One model (CleanReport: the run and its PluginRun
// list) feeds `--json`, clean-report.md and clean-report.html, so the three always say the same thing. The two reports
// are built from one document (sections of paragraphs, lists, tables and a flow diagram) that is only drawn twice, as
// Markdown and as a self-contained HTML page in the house style (the CSS and scripts in CleanReportStyle.cs; nothing
// is loaded from the network). They explain, in plain words for a player who isn't a modder, what was done plugin by
// plugin with before and after counts, each fix (what it was, why it matters in game, what was done, with examples by
// EditorID and FormKey), what was left as it was and what to do about it, the opt-in fixes recommended for this load
// order, what cleaning gives back, and how to install and undo the cleaned copy. Design: NOTES.md "## 0.34.0
// (unreleased): clean" > "(e) The CLI" > "Report model"; progress in "### B6 progress".
using System.Globalization;
using System.Text;
using static System.Net.WebUtility;

namespace SfModCheck;

/// <summary>One piece of a report section, drawn the same way in Markdown and HTML. Text may hold `code` spans (a
/// FormKey, an EditorID, a file name); everything else is plain text, escaped by each renderer.</summary>
public abstract record ReportBlock;
public sealed record ReportPara(string Text) : ReportBlock;
public sealed record ReportList(List<string> Items) : ReportBlock;
public sealed record ReportTable(List<string> Head, List<List<string>> Rows) : ReportBlock;
/// <summary>A process as boxes joined by arrows (the page-style rule: a diagram for each key process).</summary>
public sealed record ReportFlow(string Title, List<string> Steps) : ReportBlock;
/// <summary>A heading inside a section, with its own blocks.</summary>
public sealed record ReportSub(string Title, List<ReportBlock> Blocks) : ReportBlock;

/// <summary>One section of the report: its anchor, heading, menu count, hue (an explainer panel when Panel), a group
/// label shown in the menu before it, and its blocks.</summary>
public sealed record ReportSection(string Id, string Title, List<ReportBlock> Blocks)
{
    public string? Count { get; init; }
    public int Hue { get; init; } = 215;
    public bool Panel { get; init; }
    public string? GroupBefore { get; init; }
}

/// <summary>The report model of one clean run: what was cleaned, where it went, and each plugin's run.</summary>
public sealed class CleanReport
{
    public const string MdName = "clean-report.md", HtmlName = "clean-report.html";
    /// <summary>How many examples a report list shows (the JSON's examples are the same ones).</summary>
    public const int Show = 5;

    public required string Version { get; init; }
    public required CleanInput Input { get; init; }
    public required string OutDir { get; init; }
    public required bool Preview { get; init; }
    public required int Exit { get; init; }
    public required List<CleanCommand.PluginRun> Runs { get; init; }
    public string? LoadOrder { get; init; }
    public DateTime Started { get; init; } = DateTime.Now;
    /// <summary>The two reports' paths once written (null in a preview, or when they couldn't be written).</summary>
    public string? MdPath { get; private set; }
    public string? HtmlPath { get; private set; }
    public string? WriteProblem { get; private set; }

    public bool AnyKept => Runs.Any(r => r.KeptAt != null);
    bool Batch => Input.Kind == CleanInputKind.LoadOrder;
    string InputName => Batch ? SafeText.OneLine(LoadOrder ?? Input.Path) : SafeText.OneLine(Path.GetFileName(Path.TrimEndingDirectorySeparator(Input.Path)));

    /// <summary>Writes clean-report.md and clean-report.html into the output folder (made when needed), in a preview
    /// too: a preview writes only these two files. A folder or file that can't be written leaves WriteProblem set, and
    /// the run goes on.</summary>
    public void Write()
    {
        var md = Path.Combine(OutDir, MdName);
        var html = Path.Combine(OutDir, HtmlName);
        try
        {
            Directory.CreateDirectory(OutDir);
            MdPath = md; HtmlPath = html;   // set first, so both reports name themselves
            var doc = Document();
            File.WriteAllText(md, Markdown(doc), new UTF8Encoding(false));
            File.WriteAllText(html, Html(doc), new UTF8Encoding(false));
            Log.Write($"clean: reports written: {md}, {html}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MdPath = HtmlPath = null;
            WriteProblem = $"the reports couldn't be written to {SafeText.OneLine(OutDir)} ({SafeText.OneLine(e.Message)})";
            Log.Write($"clean: {WriteProblem}");
        }
    }

    // ---- the words -------------------------------------------------------------------------------------------------

    /// <summary>Text as a `code` span (a backtick inside becomes a quote, so the span can't be broken).</summary>
    internal static string C(string? s) => "`" + (SafeText.OneLine(s) ?? "").Replace('`', '\'') + "`";
    /// <summary>A record by EditorID and FormKey.</summary>
    internal static string Rec(string formKey, string? editorId) => editorId is { Length: > 0 } e ? $"{C(e)} ({C(formKey)})" : C(formKey);
    static string N(int n, string one, string many) => $"{n.ToString("N0", CultureInfo.InvariantCulture)} {(n == 1 ? one : many)}";
    static string Num(double d) => d.ToString("G3", CultureInfo.InvariantCulture);
    static string Types<T>(IEnumerable<T> l, Func<T, string> sig) =>
        string.Join(", ", l.GroupBy(sig).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count().ToString("N0", CultureInfo.InvariantCulture)} {SafeText.OneLine(g.Key)}"));
    static string Listed(IEnumerable<string> shown, int total) =>
        total == 0 ? "" : total == 1 ? $" The record is {shown.First()}." : total <= Show ? $" The records are {Join(shown)}."
        : $" For example: {Join(shown.Take(Show).Append($"{(total - Show).ToString("N0", CultureInfo.InvariantCulture)} more"))}.";
    static string Join(IEnumerable<string> parts)
    {
        var l = parts.ToList();
        return l.Count switch { 0 => "", 1 => l[0], 2 => $"{l[0]} and {l[1]}", _ => string.Join(", ", l.Take(l.Count - 1)) + ", and " + l[^1] };
    }

    static string ResultWords(CleanCommand.PluginRun r) => r.Result switch
    {
        "cleaned" => "cleaned",
        "preview" => "would be cleaned (preview)",
        "already clean" => "already clean",
        "not kept" => "not kept (a proof failed)",
        "skipped" => "skipped",
        _ => "refused",
    };

    /// <summary>A short line of what changed, for the summary table.</summary>
    static string Changes(CleanCommand.PluginRun r)
    {
        var p = new List<string>();
        if (r.Itm is { Removed.Count: > 0 } i) p.Add(N(i.Removed.Count, "ITM removed", "ITMs removed"));
        if (r.Udr is { Undeleted.Count: > 0 } u) p.Add(N(u.Undeleted.Count, "deleted reference undeleted", "deleted references undeleted"));
        if (r.Restore is { Restored.Count: > 0 } rs) p.Add(N(rs.Restored.Count, "deleted record restored", "deleted records restored"));
        if (r.Noise is { Removed.Count: > 0 } n) p.Add(N(n.Removed.Count, "near-ITM removed", "near-ITMs removed"));
        if (r.Masters is { Dropped.Count: > 0 } m) p.Add(N(m.Dropped.Count, "master dropped", "masters dropped"));
        if (p.Count == 0 && r.Header is { Changed: true }) p.Add("header fixed");
        if (p.Count > 0) return Join(p);
        return r.Result is "refused" or "skipped" or "not kept" ? SafeText.OneLine(r.Reason ?? "") : "nothing to fix";
    }

    /// <summary>Whether a plugin gets its own section: anything was done, looked at, left or suggested.</summary>
    static bool HasSection(CleanCommand.PluginRun r) =>
        r.Result is "cleaned" or "preview" or "not kept" or "refused"
        || (r.Result == "already clean" && (r.Recommended.Count > 0 || r.Noise is { Moved.Count: > 0 } || r.Light is { Verdict: not ("light" or "medium") }
            || r.Itm is { Unreadable.Count: > 0 } or { Partly.Count: > 0 } || UdrLeft(r).Count > 0 || r.Restore is { Skipped.Count: > 0 }));

    /// <summary>The refs and navmeshes fix 2 left deleted, less the navmeshes fix 6 then restored.</summary>
    internal static List<CleanSkip> UdrLeft(CleanCommand.PluginRun r)
    {
        var restored = (r.Restore?.Restored ?? []).Select(x => x.FormKey).ToHashSet(StringComparer.Ordinal);
        return (r.Udr?.Skipped ?? []).Where(s => !restored.Contains(s.FormKey)).ToList();
    }

    /// <summary>The report's sections, drawn by Markdown() and Html().</summary>
    public List<ReportSection> Document()
    {
        var s = new List<ReportSection> { Summary(), HowItWorks() };
        var withSection = Runs.Where(HasSection).ToList();
        for (int i = 0; i < withSection.Count; i++)
        {
            var sec = PluginSection(withSection[i], i + 1);
            s.Add(i == 0 ? sec with { GroupBefore = "Plugins" } : sec);
        }
        s.Add(Install());
        return s;
    }

    string Title => Batch ? $"Clean report: the load order {InputName}" : $"Clean report: {InputName}";

    ReportSection Summary()
    {
        int Count(string result) => Runs.Count(r => r.Result == result);
        var b = new List<ReportBlock>();
        var counts = new List<string>();
        if (Count("cleaned") > 0) counts.Add($"{N(Count("cleaned"), "plugin was", "plugins were")} cleaned and written");
        if (Count("preview") > 0) counts.Add($"{N(Count("preview"), "plugin", "plugins")} would be cleaned");
        if (Count("already clean") > 0) counts.Add($"{N(Count("already clean"), "plugin was", "plugins were")} already clean");
        if (Count("not kept") > 0) counts.Add($"{N(Count("not kept"), "plugin was", "plugins were")} not written because a proof failed");
        if (Count("refused") > 0) counts.Add($"{N(Count("refused"), "plugin was", "plugins were")} refused");
        if (Count("skipped") > 0) counts.Add($"{N(Count("skipped"), "plugin was", "plugins were")} skipped");
        b.Add(new ReportPara($"sf-mod-check {SafeText.OneLine(Version)} looked at {N(Runs.Count, "plugin", "plugins")} on {Started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}. " +
                             (counts.Count > 0 ? $"In all, {Join(counts)}." : "")));
        b.Add(new ReportPara(Preview
            ? $"This was a preview: no cleaned plugin and no receipt was written, only this report and its web page, in {C(OutDir)}. Without --preview, the cleaned copies are written there too."
            : AnyKept ? $"The cleaned copies are in {C(OutDir)}. The original plugins are never changed."
            : $"No cleaned copy was written, so the folder {C(OutDir)} holds only this report. The original plugins are never changed."));
        if (AnyKept && !Preview)
            b.Add(new ReportPara("What to do: nothing is required. Using a cleaned copy is your choice: to use it, install it as \"How to install and undo\" at the end says, and to go back, remove it. The sections below explain each fix; an ITM is a record the plugin copies unchanged from one of its masters."));
        if (MdPath != null) b.Add(new ReportPara($"This report is {C(MdPath)}, and the same report as a web page is {C(HtmlPath)}."));
        if (LoadOrder != null && !Batch) b.Add(new ReportPara($"The load order used for \"what cleaning gives back\" is {C(LoadOrder)}."));
        var official = Runs.Where(r => r.Reason == CleanCommand.OfficialSkip).ToList();
        if (official.Count > 0)
            b.Add(new ReportPara($"{N(official.Count, "official plugin was", "official plugins were")} skipped, because clean never changes those: {Join(official.Take(Show).Select(r => C(r.Name)))}{(official.Count > Show ? $" and {official.Count - Show} more" : "")}."));
        var rows = Runs.Where(r => r.Reason != CleanCommand.OfficialSkip).Select(r => new List<string>
        {
            C(r.Name), ResultWords(r), Changes(r), r.Seconds.ToString("F1", CultureInfo.InvariantCulture),
        }).ToList();
        if (rows.Count > 0) b.Add(new ReportTable(["Plugin", "Result", "What changed", "Seconds"], rows));
        return new ReportSection("summary", "Summary", b) { Hue = 215, Panel = true };
    }

    static ReportSection HowItWorks() => new("how", "How cleaning works",
    [
        new ReportFlow("How a plugin is cleaned, step by step.",
        [
            "The plugin is read. The original file is never changed.",
            "Deleted references are undeleted and disabled, and the opt-in fixes run if you asked for them.",
            "Records identical to their master (ITMs) are removed, then masters no longer used, then the header is set right.",
            "Three proofs check the new copy against the original (diff, gap, and check).",
            "The copy is written to the output folder only when all three proofs pass.",
        ]),
        new ReportPara("The safe fixes run every time: ITMs are removed, deleted references are undeleted and disabled, and the header's counts are set right. Unused masters are dropped too. None of them changes the mod's own content. What you see in game changes only where the plugin was undoing another mod's change, as \"What cleaning gives back\" lists."),
        new ReportPara("Three more fixes run only when you ask for them: --restore-deleted brings back records the mod deleted that aren't placed references, --restore-navmesh brings back deleted navmeshes, and --remove-noise removes placed references nudged by less than 0.001. The report recommends each one only when it is safe for the plugin."),
    ]) { Hue = 265, Panel = true };

    ReportSection PluginSection(CleanCommand.PluginRun r, int n)
    {
        var b = new List<ReportBlock>();
        b.Add(new ReportPara(r.Result switch
        {
            "cleaned" => $"Cleaned. Every proof passed, and the cleaned copy is {C(r.KeptAt)}.",
            "preview" => "This plugin would be cleaned. Every proof passed, but nothing was written, because this was a preview.",
            "already clean" => $"This plugin is already clean, so no copy was written{(r.Reason != null ? $" ({SafeText.OneLine(r.Reason)})" : "")}.",
            "not kept" => $"No cleaned copy was written, because a proof failed: {SafeText.OneLine(r.Reason)}. Your original is fine. Please send this report and the log (--log) as a bug report.",
            "skipped" => $"Skipped: {SafeText.OneLine(r.Reason)}.",
            _ => $"Refused: {SafeText.OneLine(r.Reason)}.{(r.Fix != null ? $" What to do: {SafeText.OneLine(r.Fix)}" : "")}",
        }));
        if (r.Input != null) b.Add(new ReportPara($"The plugin was read from {C(r.Input)}."));
        if (r.Previous != null && r.Result is "cleaned" or "preview") b.Add(new ReportPara($"Note: {Sentence(SafeText.OneLine(r.Previous))}"));
        if (r.Result == "cleaned" && r.KeptAt != null)
            b.Add(new ReportPara(r.ReceiptProblem == null
                ? $"A receipt, {C(Path.GetFileName(r.KeptAt) + CleanReceipt.Suffix)}, sits beside the cleaned copy. It holds the SHA-256 of the original and of the copy, this tool's version, the date and the fixes' counts, so a later run can tell the copy is already cleaned."
                : $"The receipt beside the cleaned copy couldn't be written ({SafeText.OneLine(r.ReceiptProblem)}). The cleaned copy is fine."));
        if (BeforeAfter(r) is { } t) b.Add(t);
        b.AddRange(Fixes(r));
        if (Left(r) is { Count: > 0 } left) b.Add(new ReportSub("Left as it was, and what to do", left));
        if (Recommended(r) is { Count: > 0 } rec) b.Add(new ReportSub("Opt-in fixes for this plugin", rec));
        if (GivesBack(r) is { Count: > 0 } gb) b.Add(new ReportSub("What cleaning gives back", gb));
        if (ForTheAuthor(r) is { Count: > 0 } fa) b.Add(new ReportSub("For the mod's author", fa));
        if (AuthorNote(r) is { } note)
            b.Add(new ReportSub("Note for the mod's page (ready to paste)",
            [
                new ReportPara("If you like, send this to the mod's author, with this report. " + PathsNote + " Please don't upload the cleaned copy yourself: the author can fix the plugin once, and every player gets the fix."),
                new ReportPara(note),
            ]));
        if (r.Proof is { } p)
            b.Add(new ReportSub("Proofs", [new ReportList(p.Proof.Select(x => $"The {SafeText.OneLine(x.Name)} proof {(x.Passed ? "passed" : "FAILED")}: {SafeText.OneLine(x.Reason)}.").ToList())]));
        return new ReportSection($"plugin-{n}", SafeText.OneLine(r.Name), b) { Hue = r.Result switch { "not kept" or "refused" => 0, "already clean" or "skipped" => 200, _ => 150 }, Count = ShortCount(r) };
    }

    static string? ShortCount(CleanCommand.PluginRun r)
    {
        int c = (r.Itm?.Removed.Count ?? 0) + (r.Udr?.Undeleted.Count ?? 0) + (r.Restore?.Restored.Count ?? 0) + (r.Noise?.Removed.Count ?? 0);
        return c > 0 ? c.ToString(CultureInfo.InvariantCulture) : null;
    }

    /// <summary>The before and after counts: records in the header, ITMs, deleted references, masters.</summary>
    static ReportTable? BeforeAfter(CleanCommand.PluginRun r)
    {
        if (r.Itm == null || r.Udr == null) return null;
        var rows = new List<List<string>>();
        static string U(uint? v) => v?.ToString("N0", CultureInfo.InvariantCulture) ?? "not set";
        if (r.Header is { } h) rows.Add(["Records and groups (the header's count)", U(h.CountBefore), U(h.CountAfter)]);
        var itmLeft = r.Itm.Unplaced.Count;
        rows.Add(["Records identical to their master (ITMs)", (r.Itm.Removed.Count + itmLeft).ToString("N0", CultureInfo.InvariantCulture) + (r.Itm.MoreRemain ? " or more" : ""),
                  itmLeft.ToString("N0", CultureInfo.InvariantCulture) + (r.Itm.MoreRemain ? " or more" : "")]);
        var left = UdrLeft(r).Count;
        rows.Add(["Deleted placed references and navmeshes", (r.Udr.Undeleted.Count + r.Udr.Skipped.Count).ToString("N0", CultureInfo.InvariantCulture), left.ToString("N0", CultureInfo.InvariantCulture)]);
        if (r.Restore is { } rs && rs.Restored.Count + rs.Available.Count + rs.Skipped.Count > 0)
        {
            var recs = rs.Restored.Count(x => !x.Navmesh) + rs.Available.Count(x => !x.Navmesh) + rs.Skipped.Count(x => x.Sig != "NAVM");
            if (recs > 0) rows.Add(["Other deleted records", recs.ToString("N0", CultureInfo.InvariantCulture), (recs - rs.Restored.Count(x => !x.Navmesh)).ToString("N0", CultureInfo.InvariantCulture)]);
        }
        if (r.MastersBefore is { } mb)
            rows.Add(["Masters", mb.Count.ToString(CultureInfo.InvariantCulture), (mb.Count - (r.Masters?.Dropped.Count ?? 0)).ToString(CultureInfo.InvariantCulture)]);
        return new ReportTable(["Count", "Before", "After"], rows);
    }

    /// <summary>Each fix that ran: what it was, why it matters in game, and what was done.</summary>
    static IEnumerable<ReportBlock> Fixes(CleanCommand.PluginRun r)
    {
        static ReportSub Fix(string title, string what, string why, List<string> done) =>
            new(title, [new ReportList([$"What it is: {what}", $"Why it matters in game: {why}", .. done.Select((d, i) => i == 0 ? $"What was done: {d}" : d)])]);
        static string Examples(IEnumerable<(string Fk, string? Eid)> l, int total) =>
            Listed(l.Take(Show).Select(x => Rec(x.Fk, x.Eid)), total);

        if (r.Itm is { } i)
        {
            var done = i.Removed.Count == 0
                ? "none were found."
                : $"{N(i.Removed.Count, "ITM was", "ITMs were")} removed ({Types(i.Removed, x => x.Sig)}) in {N(i.Passes, "pass", "passes")}.{Examples(i.Removed.Select(x => (x.FormKey, x.EditorId)), i.Removed.Count)}";
            var extra = new List<string>();
            if (i.MoreRemain) extra.Add($"More ITMs remain after the cap of {SfModCheck.Clean.Cap} passes. Run clean again on the cleaned copy to remove them.");
            yield return Fix("Records identical to their master (ITMs)",
                "an ITM is a record the plugin copies from one of its masters without changing anything.",
                "an ITM changes nothing by itself, but the plugin loads after other mods, so it puts the master's version back over any earlier mod that changed the same record. That quietly undoes the other mod's change.",
                [done, .. extra]);
        }
        if (r.Udr is { } u)
        {
            var persistent = u.Undeleted.Count(x => x.Persistent);
            var done = u.Undeleted.Count == 0
                ? "none needed it."
                : $"{N(u.Undeleted.Count, "reference was", "references were")} undeleted and marked Initially Disabled ({Types(u.Undeleted, x => x.Sig)}), each rebuilt from its master's version." +
                  (persistent > 0 ? $" {N(persistent, "of them is persistent and keeps", "of them are persistent and keep")} its position; the others were moved far below the world." : " They were also moved far below the world.") +
                  Examples(u.Undeleted.Select(x => (x.FormKey, x.EditorId)), u.Undeleted.Count);
            var extra = new List<string>();
            if (u.OnamAdded.Count > 0) extra.Add($"{N(u.OnamAdded.Count, "entry was", "entries were")} added to the header's ONAM list, so the game applies the change to those temporary references.");
            if (u.BaseDiffers.Count > 0) extra.Add($"{N(u.BaseDiffers.Count, "deleted copy named", "deleted copies named")} another base object than the master's version, and the master's was used. For example: {C(u.BaseDiffers[0])}.");
            yield return Fix("Deleted placed references",
                "a placed reference is an object put in the world, such as a rock, a light, a door, or a character. Some mods delete one outright instead of disabling it.",
                "when a quest, a script, or another mod still points at a deleted reference, the game can crash. A reference that is undeleted and disabled is just as hidden, without that risk.",
                [done, .. extra]);
        }
        if (r.Restore is { Restored.Count: > 0 } rs)
        {
            var used = rs.Restored.Where(x => x.Users > 0).ToList();
            var done = $"{N(rs.Restored.Count, "deleted record was", "deleted records were")} restored ({Types(rs.Restored, x => x.Sig)}): the master's version comes back." +
                       Examples(rs.Restored.Select(x => (x.FormKey, x.EditorId)), rs.Restored.Count);
            var extra = new List<string>();
            if (used.Count > 0) extra.Add($"{N(used.Count, "of them is", "of them are")} used by other records, for example {C(used[0].FormKey)} by {C(used[0].UsedBy.FirstOrDefault() ?? "?")}.");
            var warned = rs.Restored.Where(x => x.Warning != null).ToList();
            if (warned.Count > 0) extra.Add($"Warning: {N(warned.Count, "restored navmesh is", "restored navmeshes are")} in a cell where the plugin adds its own navmesh, so both are there now. Check those cells in the Creation Kit, for example {C(warned[0].FormKey)}.");
            yield return Fix("Deleted records restored (opt-in)",
                "a record that isn't a placed reference (dialogue, a quest, a scene, a recipe, or a navmesh) that the plugin deletes.",
                "the game can crash when something still uses a deleted record.",
                [done, .. extra]);
        }
        if (r.Noise is { Removed.Count: > 0 } n)
            yield return Fix("Near-ITMs removed (opt-in)",
                $"a near-ITM is a placed reference whose only change from its master is a nudge in position or rotation under {Num(SfModCheck.Clean.NoiseThreshold)}, too small to see.",
                "like an ITM, it puts the master's version back over any earlier mod that changed the same reference.",
                [$"{N(n.Removed.Count, "near-ITM was", "near-ITMs were")} removed ({Types(n.Removed, x => x.Sig)}).{Listed(n.Removed.Take(Show).Select(x => $"{Rec(x.FormKey, x.EditorId)} ({SafeText.OneLine(x.Field)} off by {Num(x.Largest)})"), n.Removed.Count)}"]);
        if (r.Masters is { } m)
            yield return Fix("Masters no longer used",
                "a master is a plugin this one needs to be installed. After cleaning, some masters may not be used by any record.",
                "an unused master still has to be installed and loaded, so it costs a requirement and a plugin slot for nothing.",
                [m.Dropped.Count == 0 ? m.Undone.Count > 0 ? "no master was dropped." : "no master was dropped; every master is still used. `sf-mod-check find --plugin <plugin> --needs <master>` lists what uses one." : $"{N(m.Dropped.Count, "master was", "masters were")} dropped: {Join(m.Dropped.Select(x => C(x)))}.",
                 .. m.Undone.Select(x => $"{C(x.Master)} was kept: {x.Why}.")]);
        if (r.Header is { } h)
        {
            var parts = new List<string>();
            if (h.CountBefore != h.CountAfter) parts.Add($"the record count went from {h.CountBefore?.ToString("N0", CultureInfo.InvariantCulture)} to {h.CountAfter?.ToString("N0", CultureInfo.InvariantCulture)}");
            if (h.NextBefore != h.NextAfter) parts.Add($"the next object ID went from {h.NextBefore:X8} to {h.NextAfter:X8}");
            if (h.OnamRemoved.Count > 0) parts.Add($"{N(h.OnamRemoved.Count, "ONAM entry was", "ONAM entries were")} removed for records no longer in the plugin");
            if (h.TnamRemoved > 0) parts.Add($"{N(h.TnamRemoved, "entry was", "entries were")} removed from the lists of scenes and topics (TNAM) for the same reason");
            yield return Fix("The plugin's header",
                "the header counts the plugin's records, holds the next free ID for new records, and lists (in ONAM) the temporary references of a master that the plugin changes.",
                "the game reads the ONAM list: a change to a temporary reference that isn't listed is ignored. Tools read the count and the next ID.",
                [parts.Count == 0 ? "nothing needed changing." : Join(parts) + "."]);
        }
    }

    /// <summary>What was left as it was, grouped by why, with what to do.</summary>
    static List<ReportBlock> Left(CleanCommand.PluginRun r)
    {
        var b = new List<ReportBlock>();
        var udr = UdrLeft(r);
        if (udr.Count > 0)
        {
            // the option is named only where the recommendation below is for it
            var nav = udr.Any(x => x.Sig == "NAVM") ? r.Recommended.FirstOrDefault(x => x.Option == "--restore-navmesh") : null;
            var next = nav == null ? "sf-mod-check can't undelete them yet"
                : (nav.Recommended ? "The mod's author can bring back a navmesh that a master has with --restore-navmesh (see the opt-in fixes below)"
                                   : "Whether to bring a navmesh back is covered by the opt-in fixes below")
                  + (udr.Any(x => x.Sig != "NAVM") ? "; sf-mod-check can't undelete the others yet" : "");
            b.Add(new ReportPara($"{N(udr.Count, "deleted reference or navmesh was", "deleted references and navmeshes were")} left deleted ({Types(udr, x => x.Sig)}). They stay exactly as the mod has them, which is how the mod has always worked in your game, so you don't need to do anything. {next}, and the list below says why each was left."));
            b.Add(Grouped(udr));
        }
        if (r.Restore is { Skipped.Count: > 0 } rs)
        {
            b.Add(new ReportPara($"{N(rs.Skipped.Count, "deleted record", "deleted records")} you asked to restore couldn't be restored safely, so they stay deleted. Nothing needs doing."));
            b.Add(Grouped(rs.Skipped));
        }
        if (r.Itm is { Unreadable.Count: > 0 } ui)
        {
            var x = ui.Unreadable[0];
            b.Add(new ReportPara($"{N(ui.Unreadable.Count, "record", "records")} ({Types(ui.Unreadable, y => y.Sig)}) couldn't be read by Mutagen, the library this tool uses, so they were left exactly as they are, and no master was dropped while they are there. Nothing needs doing; the author may want to save the plugin again in the Creation Kit. For example: {Rec(x.FormKey, x.EditorId)}, where Mutagen said: {SafeText.OneLine(x.Why)}."));
        }
        if (r.Itm is { Partly.Count: > 0 } pi)
        {
            var x = pi.Partly[0];
            b.Add(new ReportPara($"{N(pi.Partly.Count, "record has", "records have")} a field Mutagen, the library this tool uses, couldn't read ({Types(pi.Partly, y => y.Sig)}). {(pi.Partly.Count == 1 ? "It stays" : "They stay")} in the plugin. Nothing needs doing. For example: {Rec(x.FormKey.ToString(), x.EditorId)}, field {SafeText.OneLine(x.Fields)}, where Mutagen said: {SafeText.OneLine(x.Why)}."));
        }
        if (r.Itm is { Unplaced.Count: > 0 } up)
            b.Add(new ReportPara($"{N(up.Unplaced.Count, "ITM was", "ITMs were")} left in, because the record is stored twice in the plugin or couldn't be found in the file, for example {C(up.Unplaced[0])}. Nothing needs doing."));
        return b;
    }

    static ReportTable Grouped(List<CleanSkip> l) =>
        new(["Why", "How many", "For example"], l.GroupBy(x => x.Reason, StringComparer.Ordinal).OrderByDescending(g => g.Count())
            .Select(g => new List<string> { SafeText.OneLine(g.Key), g.Count().ToString("N0", CultureInfo.InvariantCulture), Join(g.Take(3).Select(x => $"{C(x.FormKey)} ({SafeText.OneLine(x.Sig)})")) }).ToList());

    static List<ReportBlock> Recommended(CleanCommand.PluginRun r)
    {
        var b = new List<ReportBlock>();
        var yes = r.Recommended.Where(x => x.Recommended).ToList();
        var no = r.Recommended.Where(x => !x.Recommended).ToList();
        if (yes.Count > 0) b.Add(new ReportList(yes.Select(x => $"Recommended: {x.Option} would change {N(x.Count, "record", "records")}. {SafeText.OneLine(Sentence(x.Why))}").ToList()));
        if (no.Count > 0) b.Add(new ReportList(no.Select(x => $"Not recommended: {x.Option} ({N(x.Count, "record", "records")}). {SafeText.OneLine(Sentence(x.Why))}").ToList()));
        if (yes.Count > 0) b.Add(new ReportPara("To use a recommended fix, run clean again with that option added."));
        return b;
    }

    /// <summary>The short, factual message a player can paste on the mod's page: what was found (counts, a few
    /// examples by EditorID and FormKey) and how to see it for yourself. Null when nothing was cleaned or found.</summary>
    internal static string? AuthorNote(CleanCommand.PluginRun r)
    {
        if (r.Result is not ("cleaned" or "preview")) return null;
        var found = Changes(r);
        var ex = new List<string>();
        void Add(IEnumerable<(string Fk, string? Eid)> l) { foreach (var x in l) if (ex.Count < 3) ex.Add(Rec(x.Fk, x.Eid)); }
        if (r.Itm != null) Add(r.Itm.Removed.Take(3).Select(x => (x.FormKey, x.EditorId)));
        if (r.Udr != null) Add(r.Udr.Undeleted.Take(3).Select(x => (x.FormKey, x.EditorId)));
        if (r.Restore != null) Add(r.Restore.Restored.Take(3).Select(x => (x.FormKey, x.EditorId)));
        if (r.Noise != null) Add(r.Noise.Removed.Take(3).Select(x => (x.FormKey, x.EditorId)));
        var opts = (r.Restore is { Restored.Count: > 0 } rs ? (rs.Restored.Any(x => !x.Navmesh) ? " --restore-deleted" : "") + (rs.Restored.Any(x => x.Navmesh) ? " --restore-navmesh" : "") : "")
                   + (r.Noise is { Removed.Count: > 0 } ? " --remove-noise" : "");
        var name = SafeText.OneLine(r.Name);
        return $"I ran {C(name)} through sf-mod-check (https://github.com/taosecurity/sf-mod-check), a free tool that checks plugins and never changes the original. It found: {found}." +
               (ex.Count > 0 ? $" For example: {Join(ex)}." : "") +
               $" You can see the same list by running: {C($"sf-mod-check clean {name}{opts} --preview")}. I haven't uploaded anything. Cleaning these with sf-mod-check clean and uploading the cleaned plugin would fix them for everyone.";
    }

    static string Sentence(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..] + (s.EndsWith('.') ? "" : ".");

    static List<ReportBlock> GivesBack(CleanCommand.PluginRun r)
    {
        var b = new List<ReportBlock>();
        if (r.GivesBack is not { } g)
        {
            if (r.Result is "cleaned" or "preview")
                b.Add(new ReportPara("Not worked out, because no load order was given. Add --plugins with your Plugins.txt, or --mo2 with your Mod Organizer 2 folder, to see which of your other mods' changes this plugin was undoing."));
            return b;
        }
        if (g.Problem != null) b.Add(new ReportPara($"Not fully known: {SafeText.OneLine(g.Problem)}."));
        if (!g.Active) { b.Add(new ReportPara($"Nothing in the load order {C(g.LoadOrder)}, where this plugin isn't active.")); return b; }
        if (g.Items.Count == 0)
        {
            b.Add(new ReportPara($"No other mod's change was being undone in the load order {C(g.LoadOrder)}." +
                                 (g.LaterWins > 0 ? $" {N(g.LaterWins, "of the removed records is", "of the removed records are")} overridden by a later plugin anyway, so nothing changes in game for {(g.LaterWins == 1 ? "it" : "them")}." : "")));
            return b;
        }
        var recs = g.Items.Select(x => x.FormKey).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var by = g.Items.GroupBy(x => x.Plugin, StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x.Count()).ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x => $"{C(x.Key)} ({x.Count()})");
        b.Add(new ReportPara($"In the load order {C(g.LoadOrder)}, this plugin was undoing other mods' changes to {N(recs, "record", "records")}. Once the cleaned copy is installed, these mods' changes show in game again: {Join(by)}."));
        b.Add(new ReportTable(["Record", "Removed as", "Its change wins again", "Fields"], g.Items.Select(x => new List<string>
        {
            $"{Rec(x.FormKey, x.EditorId)} {SafeText.OneLine(x.Sig)}", SafeText.OneLine(x.Removed), C(x.Plugin),
            (x.Fields.Count > 0 ? string.Join(", ", x.Fields.Select(f => SafeText.OneLine(f))) : "the whole record") + (x.Note != null ? $" ({SafeText.OneLine(x.Note)})" : ""),
        }).ToList()));
        if (g.LaterWins > 0) b.Add(new ReportPara($"{N(g.LaterWins, "more removed record is", "more removed records are")} overridden by a later plugin anyway, so nothing changes in game for {(g.LaterWins == 1 ? "it" : "them")}."));
        return b;
    }

    internal static List<ReportBlock> ForTheAuthor(CleanCommand.PluginRun r)
    {
        var b = new List<ReportBlock>();
        var light = r.Light is { Verdict: not ("light" or "medium") };
        if (r.Noise is { Moved.Count: > 0 } || light)
            b.Add(new ReportPara("These notes are for the mod's author. There is nothing here for you to do."));
        if (r.Noise is { Moved.Count: > 0 } n)
        {
            b.Add(new ReportPara($"Possible accidental edits: {N(n.Moved.Count, "placed reference is", "placed references are")} only moved or turned from the master, by {Num(SfModCheck.Clean.NoiseThreshold)} or more. They were left as they are. A drag in the Creation Kit's render window is the usual cause, so the author may want to look at them."));
            b.Add(new ReportTable(["Reference", "Largest change"], n.Moved.Take(Show).Select(x => new List<string> { $"{Rec(x.FormKey, x.EditorId)} {SafeText.OneLine(x.Sig)}", $"{SafeText.OneLine(x.Field)} off by {Num(x.Largest)}" }).ToList()));
            if (n.Moved.Count > Show) b.Add(new ReportPara($"{n.Moved.Count - Show} more are listed in the JSON (--json)."));
        }
        if (light && r.Light is { } l)
            b.Add(new ReportPara($"Light slot (for the author; the cleaned copy is fine): {SafeText.OneLine(l.Text.EndsWith('.') ? l.Text : l.Text + ".")}"));
        return b;
    }

    static ReportSection Install() => new("install", "How to install and undo",
    [
        new ReportList(
        [
            "The original plugin is never changed. Each cleaned copy has the same name as the original, in the output folder.",
            "With Vortex: zip the cleaned plugin (or the output folder), drag it onto Vortex's Mods page, and enable it as a new mod. When Vortex reports a file conflict (a lightning-bolt icon on the Mods page), click it and set the cleaned mod to load after the original mod, so the cleaned plugin is the one deployed.",
            "With Mod Organizer 2: make a new mod from the cleaned plugin and put it below the original mod in the left pane, so its plugin wins.",
            "By hand: back up the original plugin, then copy the cleaned plugin into the game's Data folder over it.",
            "To undo: disable or remove the cleaned mod in your mod manager, or copy your backup back. The original comes back exactly as it was.",
            "Please don't upload a cleaned copy of someone else's mod. If you like, send this report to the mod's author instead, so every player gets the fix. " + PathsNote,
        ]),
    ]) { Hue = 150, Panel = true };

    /// <summary>0.34.0 code-review round 5: the report names the input, output, report and load-order paths, which can hold
    /// the user's Windows user name, and it suggests sending the report to the mod's author (as conflict's PRIVACY note).</summary>
    internal const string PathsNote = "The report shows the folders on your computer that it read and wrote, which can include your Windows user name; check them before you send it.";

    // ---- Markdown --------------------------------------------------------------------------------------------------

    /// <summary>Plain text for Markdown: code spans kept, characters that would start markup elsewhere escaped.</summary>
    static string MdText(string t, bool cell = false)
    {
        var sb = new StringBuilder();
        var parts = t.Split('`');
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (i % 2 == 1) { sb.Append('`').Append(cell ? p.Replace("|", "\\|") : p).Append('`'); continue; }
            foreach (var ch in p)
                sb.Append(ch switch { '<' => "&lt;", '>' => "&gt;", '*' => "\\*", '[' => "\\[", ']' => "\\]", '|' when cell => "\\|", _ => ch.ToString() });
        }
        return sb.ToString();
    }

    public string Markdown(List<ReportSection> doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {MdText(Title)}").AppendLine();
        sb.AppendLine($"Made by sf-mod-check {MdText(Version)} on {Started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}. sf-mod-check is by Richard Bejtlich (https://github.com/taosecurity/sf-mod-check), GPL-3.0.").AppendLine();
        foreach (var s in doc)
        {
            sb.AppendLine($"## {MdText(s.Title)}").AppendLine();
            foreach (var bl in s.Blocks) MdBlock(sb, bl, 3);
        }
        sb.AppendLine("---").AppendLine();
        sb.AppendLine("Richard Bejtlich of Richard Presents Starfield Essentials made sf-mod-check, the tool that made this report: https://www.youtube.com/@RichardBejtlich. This report is unofficial, not made or endorsed by Bethesda. Starfield is a trademark of ZeniMax Media. The source is at https://github.com/taosecurity/sf-mod-check.");
        return sb.ToString();
    }

    static void MdBlock(StringBuilder sb, ReportBlock bl, int level)
    {
        switch (bl)
        {
            case ReportPara p: sb.AppendLine(MdText(p.Text)).AppendLine(); break;
            case ReportList l:
                foreach (var i in l.Items) sb.AppendLine($"- {MdText(i)}");
                sb.AppendLine();
                break;
            case ReportTable t:
                sb.AppendLine("| " + string.Join(" | ", t.Head.Select(h => MdText(h, true))) + " |");
                sb.AppendLine("|" + string.Concat(t.Head.Select(_ => " --- |")));
                foreach (var row in t.Rows) sb.AppendLine("| " + string.Join(" | ", row.Select(c => MdText(c, true))) + " |");
                sb.AppendLine();
                break;
            case ReportFlow f:
                sb.AppendLine($"{MdText(f.Title)}").AppendLine();
                sb.AppendLine("```");
                for (int i = 0; i < f.Steps.Count; i++)
                {
                    sb.AppendLine($"{i + 1}. {f.Steps[i].Replace("`", "")}");
                    if (i < f.Steps.Count - 1) sb.AppendLine("      |").AppendLine("      v");
                }
                sb.AppendLine("```").AppendLine();
                break;
            case ReportSub sub:
                sb.AppendLine($"{new string('#', level)} {MdText(sub.Title)}").AppendLine();
                foreach (var x in sub.Blocks) MdBlock(sb, x, level + 1);
                break;
        }
    }

    // ---- HTML ------------------------------------------------------------------------------------------------------

    /// <summary>Text for HTML: every character encoded, and `code` spans as code elements.</summary>
    static string H(string t)
    {
        var parts = t.Split('`');
        var sb = new StringBuilder();
        for (int i = 0; i < parts.Length; i++)
            sb.Append(i % 2 == 1 ? $"<code>{HtmlEncode(parts[i])}</code>" : HtmlEncode(parts[i]));
        return sb.ToString();
    }

    const string PageCss = """
        .frame { overflow-x: auto; border: 1px solid var(--line); border-radius: 10px; background: var(--surface); }
        table { width: 100%; border-collapse: collapse; }
        th, td { text-align: left; vertical-align: top; padding: 7px 10px; border-bottom: 1px solid var(--line); overflow-wrap: anywhere; }
        th { font-size: 13px; color: var(--muted); font-weight: 600; }
        tr:last-child td { border-bottom: none; }
        code { font: 13px var(--mono); background: var(--panel2); border-radius: 4px; padding: 0 4px; overflow-wrap: anywhere; }
        h3 { font-size: 17px; font-weight: 650; margin-top: 6px; }
        h4 { font-size: 15px; font-weight: 650; margin: 0; }
        section.plugin { background: var(--surface); border: 1px solid var(--line); border-top: 5px solid hsl(var(--h) 55% 55%); border-radius: 12px; padding: 16px 18px 18px; }
        section ul { margin: 0; padding-left: 1.25em; display: grid; gap: 6px; }
        .flow { display: flex; flex-wrap: wrap; align-items: stretch; gap: 8px; margin: 0; padding: 0; list-style: none; }
        .flow li { flex: 1 1 160px; background: var(--surface); border: 1px solid var(--line); border-radius: 10px; padding: 10px 12px; position: relative; }
        .flow li:not(:last-child)::after { content: "\2192"; position: absolute; right: -8px; top: 50%; transform: translate(50%, -50%); color: var(--muted); }
        .flow-title { font-weight: 600; }
        header h1, header p { overflow-wrap: anywhere; }
        section h2, section h3, section h4, section p, section li { overflow-wrap: anywhere; }
        """;

    public string Html(List<ReportSection> doc)
    {
        var h = new StringBuilder();
        h.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1, viewport-fit=cover\">\n");
        h.Append($"<title>{H(Title.Replace("`", ""))}</title>\n<style>\n{CleanReportStyle.Css}\n{PageCss}\n</style>\n</head>\n<body>\n<div class=\"layout\">\n");
        h.Append("<nav class=\"toc\" aria-label=\"Sections\" data-spy=\"a.sec\"><ul>\n<li><a class=\"sec\" href=\"#top\">Top</a></li>\n");
        bool first = true;
        foreach (var s in doc)
        {
            if (s.GroupBefore != null) h.Append($"<li class=\"grp\">{H(s.GroupBefore)}</li>\n");
            h.Append($"<li{(first ? " class=\"gap\"" : "")}><a class=\"sec edge\" style=\"--h: {s.Hue}\" href=\"#{s.Id}\">{HtmlEncode(s.Title)}{(s.Count != null ? $" <span>{HtmlEncode(s.Count)}</span>" : "")}</a></li>\n");
            first = false;
        }
        h.Append("</ul></nav>\n<main>\n<header id=\"top\">\n");
        h.Append($"<p class=\"eyebrow\">sf-mod-check {HtmlEncode(Version)} &middot; {Started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}{(Preview ? " &middot; preview" : "")}</p>\n");
        h.Append($"<h1>{H(Title)}</h1>\n");
        h.Append("<p class=\"lede\">This report says what sf-mod-check's clean command did to each plugin, why it matters in your game, and how to install or undo the cleaned copy.</p>\n");
        h.Append("<p class=\"byline\">sf-mod-check is by <a href=\"https://github.com/taosecurity\">Richard Bejtlich</a> &middot; <a href=\"https://www.youtube.com/@RichardBejtlich\">Richard Presents Starfield Essentials</a> on YouTube &middot; GPL-3.0</p>\n");
        h.Append("</header>\n");
        foreach (var s in doc)
        {
            var cls = s.Panel ? "cat" : "plugin";
            h.Append($"<section id=\"{s.Id}\" class=\"{cls}\" style=\"--h: {s.Hue}\">\n<h2>{HtmlEncode(s.Title)}</h2>\n");
            foreach (var bl in s.Blocks) HtmlBlock(h, bl, 3);
            h.Append("</section>\n");
        }
        h.Append("<footer>\n<p><a href=\"https://github.com/taosecurity\">Richard Bejtlich</a> of Richard Presents Starfield Essentials made sf-mod-check, the tool that made this page: <a href=\"https://www.youtube.com/@RichardBejtlich\">youtube.com/@RichardBejtlich</a>.</p>\n");
        h.Append("<p>This is an unofficial report, not made or endorsed by Bethesda. Starfield is a trademark of ZeniMax Media.</p>\n");
        h.Append("<p>The source is at <a href=\"https://github.com/taosecurity/sf-mod-check\">github.com/taosecurity/sf-mod-check</a>.</p>\n</footer>\n");
        h.Append("</main>\n</div>\n");
        h.Append($"<script>\n{CleanReportStyle.Spy}\n</script>\n<script>\n{CleanReportStyle.MenuToggle}\n</script>\n</body>\n</html>\n");
        return h.ToString();
    }

    static void HtmlBlock(StringBuilder h, ReportBlock bl, int level)
    {
        switch (bl)
        {
            case ReportPara p: h.Append($"<p>{H(p.Text)}</p>\n"); break;
            case ReportList l: h.Append("<ul>\n").Append(string.Concat(l.Items.Select(i => $"<li>{H(i)}</li>\n"))).Append("</ul>\n"); break;
            case ReportTable t:
                h.Append("<div class=\"frame\"><table>\n<thead><tr>").Append(string.Concat(t.Head.Select(x => $"<th>{H(x)}</th>"))).Append("</tr></thead>\n<tbody>\n");
                foreach (var row in t.Rows) h.Append("<tr>").Append(string.Concat(row.Select(c => $"<td>{H(c)}</td>"))).Append("</tr>\n");
                h.Append("</tbody></table></div>\n");
                break;
            case ReportFlow f:
                h.Append($"<figure style=\"margin:0\"><figcaption class=\"flow-title\">{H(f.Title)}</figcaption>\n<ol class=\"flow\">\n");
                h.Append(string.Concat(f.Steps.Select(x => $"<li>{H(x)}</li>\n"))).Append("</ol></figure>\n");
                break;
            case ReportSub sub:
                var tag = level <= 3 ? "h3" : "h4";
                h.Append($"<{tag}>{H(sub.Title)}</{tag}>\n");
                foreach (var x in sub.Blocks) HtmlBlock(h, x, level + 1);
                break;
        }
    }

    // ---- JSON ------------------------------------------------------------------------------------------------------

    /// <summary>The model for tools: the fields --json always had, plus when the run started, the output folder (also
    /// in a preview), the two reports' paths, and per plugin where it was read from, its masters before cleaning, and
    /// the examples the reports show.</summary>
    public string Json() =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            tool = "sf-mod-check",
            version = Version,
            command = "clean",
            input = Input.Path,
            kind = Input.Kind.ToString().ToLowerInvariant(),
            loadOrder = LoadOrder,
            @out = AnyKept ? OutDir : null,
            preview = Preview,
            exitCode = Exit,
            started = Started.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            outFolder = OutDir,
            reports = new { md = MdPath, html = HtmlPath, problem = WriteProblem },
            plugins = Runs.Select(r => new
            {
                name = r.Name,
                result = r.Result,
                reason = r.Reason,
                fix = r.Fix,
                keptAt = r.KeptAt,
                receipt = r.KeptAt != null && r.ReceiptProblem == null ? r.KeptAt + CleanReceipt.Suffix : null,
                receiptProblem = r.ReceiptProblem,
                inputSha256 = r.InputSha256,
                previous = r.Previous,
                authorNote = AuthorNote(r),
                seconds = Math.Round(r.Seconds, 1),
                input = r.Input,
                mastersBefore = r.MastersBefore,
                udr = r.Udr is { } u ? new
                {
                    undeleted = u.Undeleted.Count, persistent = u.Undeleted.Count(x => x.Persistent), leftDeleted = UdrLeft(r).Count, onamAdded = u.OnamAdded.Count,
                    byType = u.Undeleted.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
                    examples = u.Undeleted.Take(Show).Select(x => new { sig = x.Sig, formKey = x.FormKey, editorId = x.EditorId, source = x.Source }),
                    left = UdrLeft(r).GroupBy(x => x.Reason, StringComparer.Ordinal).OrderByDescending(g => g.Count())
                        .Select(g => new { reason = g.Key, count = g.Count(), examples = g.Take(3).Select(x => new { sig = x.Sig, formKey = x.FormKey }) }),
                } : null,
                restore = r.Restore is { } rs ? new
                {
                    restored = rs.Restored.Select(x => new { sig = x.Sig, formKey = x.FormKey, editorId = x.EditorId, source = x.Source, warning = x.Warning, users = x.Users, usedBy = x.UsedBy }),
                    leftDeleted = rs.Skipped.Select(x => new { sig = x.Sig, formKey = x.FormKey, reason = x.Reason }),
                    available = rs.Available.GroupBy(x => x.Navmesh ? "--restore-navmesh" : "--restore-deleted").ToDictionary(g => g.Key, g => g.GroupBy(x => x.Sig).OrderBy(t => t.Key, StringComparer.Ordinal).ToDictionary(t => t.Key, t => t.Count())),
                } : null,
                noise = r.Noise is { } n ? new
                {
                    threshold = SfModCheck.Clean.NoiseThreshold,
                    removed = n.Removed.Select(x => new { sig = x.Sig, formKey = x.FormKey, editorId = x.EditorId, source = x.Source, largest = x.Largest, field = x.Field }),
                    available = n.Available.Select(x => new { sig = x.Sig, formKey = x.FormKey, editorId = x.EditorId, source = x.Source, largest = x.Largest, field = x.Field }),
                } : null,
                itm = r.Itm is { } i ? new
                {
                    removed = i.Removed.Count, passes = i.Passes, moreRemain = i.MoreRemain, leftIn = i.Unplaced.Count,
                    byType = i.Removed.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
                    examples = i.Removed.Take(Show).Select(x => new { sig = x.Sig, formKey = x.FormKey, editorId = x.EditorId }),
                    unreadable = i.Unreadable.Select(x => new { sig = x.Sig, formKey = x.FormKey, editorId = x.EditorId, why = x.Why }),
                    partlyRead = i.Partly.Select(x => new { sig = x.Sig, formKey = x.FormKey.ToString(), editorId = x.EditorId, fields = x.Fields, why = x.Why }),
                } : null,
                mastersDropped = r.Masters?.Dropped,
                mastersKept = r.Masters?.Undone.Select(x => new { master = x.Master, why = x.Why }),
                header = r.Header is { } h ? new { hedrBefore = h.CountBefore, hedrAfter = h.CountAfter, nextIdBefore = h.NextBefore, nextIdAfter = h.NextAfter, onamRemoved = h.OnamRemoved.Count, tnamRemoved = h.TnamRemoved } : null,
                proofs = r.Proof?.Proof.Select(p => new { name = p.Name, passed = p.Passed, reason = p.Reason }),
                givesBack = r.GivesBack is { } g ? new
                {
                    loadOrder = g.LoadOrder,
                    active = g.Active,
                    laterWins = g.LaterWins,
                    problem = g.Problem,
                    items = g.Items.Select(x => new { sig = x.Sig, formKey = x.FormKey, editorId = x.EditorId, removed = x.Removed, plugin = x.Plugin, fields = x.Fields, note = x.Note }),
                } : null,
                accidental = r.Noise?.Moved.Select(x => new { sig = x.Sig, formKey = x.FormKey, editorId = x.EditorId, source = x.Source, largest = x.Largest, field = x.Field }),
                lightSlot = r.Light is { } l ? new { verdict = l.Verdict, ownRecords = l.OwnRecords, outside = l.Outside, firstOutside = l.FirstOutside, text = l.Text } : null,
                recommended = r.Recommended.Select(x => new { option = x.Option, count = x.Count, recommended = x.Recommended, why = x.Why }),
            }),
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n";
}
