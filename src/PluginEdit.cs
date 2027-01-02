// The raw writer behind `sf-mod-check edit` (0.25.0). It copies a plugin group by group: an untouched record,
// compressed or not, is copied byte for byte; a changed record gets its new size, and so does every GRUP around it; a
// changed compressed record is decompressed, edited and recompressed with its 4-byte size first. Mutagen never writes.
// Design: NOTES.md, "## 0.25.0 (SmcDialogue)", "Step 1 design".
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;

namespace SfModCheck;

/// <summary>An edit that can't be made: what is wrong and how to fix it. The command prints both and exits 2.</summary>
public sealed class EditRefusedException(string reason, string fix) : Exception(reason + " " + fix)
{
    public string Reason { get; } = reason;
    public string Fix { get; } = fix;
}

/// <summary>One `--set-text`: the record as given on the command line (EditorID, FormKey or console FormID), the
/// response number (from 1, as `find --full` and `lines` show them) and the new text.</summary>
public sealed record TextEdit(string Record, int Response, string Text);

/// <summary>The edits of one run (they can be combined).</summary>
public sealed class EditPlan
{
    /// <summary>`--drop-master`: the master's file name, or null.</summary>
    public string? DropMaster;
    /// <summary>clean's fix 3 (0.34.0): --drop-master's use check stops counting raw uses once the drop is refused
    /// either way (a raw use when Mutagen finds none), so a plainly used master costs no long run of unread-value
    /// passes. The keep or drop answer is the same; the refusal then names the uses found so far as "at least".</summary>
    public bool StopAtFirstUse;
    public bool SetLight;
    /// <summary>`--set-medium` and `--clear-medium` (0.41.0; FormIdChange.cs), and `--rebuild-onam` (OnamList.cs).</summary>
    public bool SetMedium, ClearMedium, RebuildOnam;
    /// <summary>The type the new file gets, or null when it keeps the one it has.</summary>
    internal Style? NewStyle => SetLight ? Style.Light : SetMedium ? Style.Medium : ClearMedium || ClearLight ? Style.Full : null;
    /// <summary>`--clear-light`, `--set-esm`, `--clear-esm`, `--set-author` and `--set-description` (0.43.0; HeaderEdit.cs).</summary>
    public bool ClearLight, SetEsm, ClearEsm;
    public string? Author, Description;
    /// <summary>`--new-record` (0.43.0; NewRecord.cs).</summary>
    public List<NewRecordName> NewRecords = new();
    /// <summary>`--change-id <record>=<new ID>` (0.41.0; ChangeId.cs).</summary>
    public List<ChangeId> ChangeIds = new();
    public List<TextEdit> Texts = new();
    /// <summary>`--rename-editorids` (0.37.0; EditorIdRename.cs), or null.</summary>
    public EditorIdRename? Rename;
    /// <summary>`--remove` (0.37.0; RecordRemoval.cs): the records as named, and whether what belongs to them goes too.</summary>
    public List<string> Remove = new();
    public bool WithChildren;
    /// <summary>`--add-master` and `--sort-masters` (0.37.0; MasterList.cs).</summary>
    public List<string> AddMasters = new();
    public bool SortMasters;
    /// <summary>`--compact light|medium` and `--renumber <from>` (0.37.0; FormIdChange.cs), or null.</summary>
    public Style? Compact;
    public uint? RenumberFrom;
    /// <summary>`--redirect <old>=<new>` (0.37.0; LinkRedirect.cs).</summary>
    public List<RedirectNames> Redirects = new();
    /// <summary>`--unlink-injected <plugin>` (0.41.0; InjectedLinks.cs), or null.</summary>
    public string? UnlinkInjected;
    /// <summary>`--make-partial` (0.44.0; MakePartial.cs): the overrides as named.</summary>
    public List<string> MakePartial = new();
    /// <summary>`--fix-lists` (0.37.0; FormListFix.cs) and `--restore-names` (NameRestore.cs).</summary>
    public bool FixLists, RestoreNames;
    /// <summary>`--persistent on|off <reference>` (0.37.0; PersistentFlag.cs).</summary>
    public List<PersistentEdit> Persistent = new();
    /// <summary>`--import-text <table>` (0.37.0; TextImport.cs), or null.</summary>
    public string? ImportText;
    /// <summary>The options that change fields and rows (BulkEdit.Options), or null.</summary>
    public BulkPlan? Bulk;
    /// <summary>For FixPlan.cs, which asks whether edit takes a change: stop before anything is written.</summary>
    public bool OnlyAsk;
}

/// <summary>What one edit changed, for the report: the edit ("set-light", "set-text"), the record it touched (a
/// FormKey, or null for the header) and a short description.</summary>
public sealed record EditChange(string Edit, string? Record, string What)
{
    /// <summary>--rename-editorids: the record's type and its two names.</summary>
    public (string Type, string Old, string New)? Renamed { get; init; }
    /// <summary>--remove: the record's type and name, and whether it is an override whose master keeps the record.</summary>
    public (string Type, string? EditorId, bool Override)? Removed { get; init; }
    /// <summary>--new-record: the new record's type and name.</summary>
    public (string Type, string EditorId)? Made { get; init; }
    /// <summary>--compact, --renumber and --change-id: the record's type and name, and its new FormKey (Record has the old one).</summary>
    public (string Type, string? EditorId, string NewRecord)? Moved { get; init; }
    /// <summary>--redirect: the type and name of the record that links, the field, how many links in it change, and the FormKeys they name before and after.</summary>
    public (string Type, string? EditorId, string Field, int Links, string From, string To)? Redirected { get; init; }
    /// <summary>--fix-lists: the record's type and name, which entry goes (from 1; null when it is no list) and the FormKey it named. Property: the place in a script, where the entry became none.</summary>
    public (string Type, string? EditorId, int? Entry, string Target, string? Property)? Dropped { get; init; }
    /// <summary>--restore-names: the record's type and EditorID, its two names, and the master the new one comes from.</summary>
    public (string Type, string? EditorId, string Old, string New, string Master)? Named { get; init; }
    /// <summary>--persistent: the reference's type and name, its new flag, and the FormKeys of the cells it stands under before and after.</summary>
    public (string Type, string? EditorId, bool Persistent, string OldCell, string NewCell)? Placed { get; init; }
    /// <summary>--make-partial: the record's type and name, the fields it changes, and how many subrecords it leaves to its master now.</summary>
    public (string Type, string? EditorId, List<string> Sets, int LeftOut)? Partial { get; init; }
    /// <summary>--import-text: the record's type and name, the field, which of them (from 1), and its two texts.</summary>
    public (string Type, string? EditorId, string Field, int Number, string Old, string New)? Translated { get; init; }
    /// <summary>--set, --add-to and --remove-from: the record's type and name, the field, and its two values. An entry of a list is New when it is added and Old
    /// when it is taken out, and the other one is null.</summary>
    public (string Type, string? EditorId, string Field, string? Old, string? New)? Bulk { get; init; }
    /// <summary>For a value in packed data: whether Old is the one of the record's parent.</summary>
    public bool? FromParent { get; init; }
}

/// <summary>One --set-text or new EditorID as made, for the proof: the record's stored FormID in the output, its type, the
/// field (NAM1, DESC, EDID or FULL) and which of them (from 0), and the bytes written there. --remove adds a topic's list of lines
/// (TIFL) and its count (TIFC).</summary>
public sealed record TextTarget(uint OutFormId, string Sig, string Field, int Index, byte[] Bytes)
{
    /// <summary>(--import-text) What Mutagen calls the parts of the record that can hold this field; null for the fields EditProof.MutagenName knows.</summary>
    public IReadOnlyCollection<string>? Members { get; init; }
}

public sealed record EditResult(byte[] Output, List<EditChange> Changes)
{
    /// <summary>The --set-text, --rename-editorids and --restore-names edits as made (empty without them).</summary>
    public List<TextTarget> Texts { get; init; } = [];
    /// <summary>A stored FormID of the input as the output stores it (null when the master list stays). The
    /// proof uses it to match the input's gap and check messages, which name stored FormIDs, to the output's.</summary>
    public Func<uint, uint>? Remap { get; init; }
    /// <summary>--rename-editorids: the records among them that something finds by EditorID, each a WARNING.</summary>
    public List<NameLink> Links { get; init; } = [];
    /// <summary>--rename-editorids, --compact, --renumber and --change-id: a gap or check message of the input with the new names and IDs in it (null without them).</summary>
    public Func<string, string>? NewNames { get; init; }
    /// <summary>--remove: what goes, or null.</summary>
    internal RecordRemoval? Removal { get; init; }
    /// <summary>--compact, --renumber and --change-id: what uses the old IDs and isn't changed, each a WARNING.</summary>
    public List<string> IdWarnings { get; init; } = [];
    /// <summary>--set-medium and --clear-medium: what the new type does to plugins that have this one as a master, a WARNING.</summary>
    public string? TypeWarning { get; init; }
    /// <summary>Set when new texts are stored as UTF-8 (--set-text, --import-text).</summary>
    public string? StoredWarning { get; init; }
    /// <summary>--add-master, --sort-masters, --compact, --renumber, --change-id and --clear-medium: the plugin under its new master list or with its new IDs, or null.</summary>
    internal RemasteredPlugin? Masters { get; init; }
    /// <summary>--redirect: the links that change, or null.</summary>
    internal LinkRedirect? Redirect { get; init; }
    /// <summary>--fix-lists: the lists that change, or null.</summary>
    internal FormListFix? Lists { get; init; }
    /// <summary>--restore-names: the names that change, or null.</summary>
    internal NameRestore? Names { get; init; }
    /// <summary>--persistent: the references that change, or null.</summary>
    internal PersistentFlag? Persistent { get; init; }
    /// <summary>--make-partial: the overrides that become partial forms, or null.</summary>
    internal MakePartial? Partial { get; init; }
    /// <summary>--import-text: the texts that change, or null.</summary>
    internal TextImport? Import { get; init; }
    /// <summary>--set, --add-to and --remove-from: the records that change, or null.</summary>
    internal BulkEdit? Bulk { get; init; }
    /// <summary>--rebuild-onam: the new list, or null.</summary>
    internal OnamList? Onam { get; init; }
    /// <summary>--set-esm, --clear-esm, --set-author and --set-description: what changes in the header, or null.</summary>
    internal HeaderEdit? Header { get; init; }
    /// <summary>--remove-chosen: what the filters chose, or null.</summary>
    internal RemoveChosen? Chosen { get; init; }
    /// <summary>--new-record: the new records, or null.</summary>
    internal NewRecord? New { get; init; }
    /// <summary>--drop-master: the records with a new number in a link that Mutagen doesn't list. The diff proof compares them in the files.</summary>
    public IReadOnlySet<RecKey> HiddenLinks { get; init; } = new HashSet<RecKey>();
}

public static class PluginEdit
{
    internal static readonly HashSet<int> FormIdGroups = [1, 6, 7, 8, 9, 10];

    /// <summary>A change to one record: its new stored FormID and, if the body changes, a function from the old
    /// (decompressed) body to the new one. Since 0.34.0 (`clean`, NOTES "(f) Writer additions"): Drop leaves the
    /// record out (its child group must come out empty and goes too); Flags writes new record-header flags (null keeps
    /// them); Replace is a new decompressed body in place of the old one (it wins over Body). A body is stored
    /// compressed exactly when the written flags have Compressed.</summary>
    public readonly record struct RecordChange(uint FormId, Func<byte[], byte[]>? Body)
    {
        public bool Drop { get; init; }
        public uint? Flags { get; init; }
        public byte[]? Replace { get; init; }

        /// <summary>A change that leaves the record out.</summary>
        public static RecordChange Dropped(uint formId) => new(formId, null) { Drop = true };
    }

    /// <summary>A group the writer found that a dropped record's child group was not empty after its copy: a planning
    /// error inside sf-mod-check (a parent with live children is never planned for removal), not a problem with the
    /// plugin.</summary>
    public sealed class WriterPlanException(string message) : InvalidOperationException(message);

    /// <summary>Applies the plan to a plugin's bytes. selfName is the plugin's file name (what FormKeys name it by);
    /// masterStyle gives a master's style by name (null = not found, taken as full). --drop-master also needs
    /// inputPath (the same bytes on disk, which Mutagen reads for the FormLink use check) and masterPath (a master's
    /// file by name, null = not found). --remove, --redirect and the edits that renumber need both too, and the folders with the masters. Throws EditRefusedException.</summary>
    /// <param name="broken">--fix-lists: the broken links `check` reports for the plugin</param>
    public static EditResult Apply(byte[] input, string selfName, Func<string, Style?> masterStyle, EditPlan plan,
        string? inputPath = null, Func<string, string?>? masterPath = null, IReadOnlyList<string>? folders = null, IReadOnlyList<BrokenLink>? broken = null)
    {
        if (plan.Bulk == null && !EditPairs.Any(plan))
            throw new EditRefusedException("No edit was given.", "Name at least one of --drop-master, --add-master, --sort-masters, --compact, --renumber, --change-id, --set-light, --set-medium, --clear-light, --clear-medium, --set-esm, --clear-esm, --set-author, --set-description, --set-text, --import-text, --rename-editorids, --restore-names, --fix-lists, --rebuild-onam, --persistent, --make-partial, --redirect, --unlink-injected, --set, --add-to, --remove-from, --import-table, --new-record, --remove or --remove-chosen.");
        var h = ReadHeader(input);
        var ids = new IdMap(selfName, h.Style, h.Masters.Select(m => (m, masterStyle(m) ?? Style.Full)));
        var records = Index(input, h.Size);
        Log.Write($"edit: {selfName} is {h.Style}, {h.Masters.Count} masters, {records.Count} records");
        var changes = new List<EditChange>();
        var recordEdits = new Dictionary<long, RecordChange>();
        var texts = new List<TextTarget>();
        var flags = h.Flags;

        // the other edits see only the records that stay
        var chosen = plan.Bulk is not { RemoveChosen: true } ? null : BulkEdit.Chosen(input, 24 + (int)h.Size, h.Masters, records, ids, plan.Bulk, inputPath!, masterPath!, masterStyle, folders!);
        var removal = plan.Remove.Count == 0 && chosen == null ? null : RecordRemoval.Plan(input, records, ids, plan.Remove, chosen?.Records ?? [], plan.WithChildren, inputPath!, masterPath!, masterStyle, folders!);
        if (removal != null)
        {
            records = removal.Staying;
            foreach (var r in removal.Removed)
                changes.Add(new(RecordRemoval.Option[2..], SafeText.OneLine(r.Key.ToString()), $"{r.Shown} removed") { Removed = (r.Rec.Sig, r.EditorId, r.MasterStays) });
            if (removal.ShorterTopics.Count is > 0 and var n)
                changes.Add(new(RecordRemoval.Option[2..], null, $"removed lines taken out of the list of lines (TIFL) of {n} topic{(n == 1 ? "" : "s")}"));
        }

        Drop? drop = plan.DropMaster == null ? null : PrepareDrop(input, h, ids, records, selfName, masterStyle, plan.DropMaster, inputPath, masterPath, plan.StopAtFirstUse);
        var idOption = plan.ChangeIds.Count > 0 ? ChangeId.Option : plan.Compact != null ? FormIdChange.Compact : plan.RenumberFrom != null ? FormIdChange.Renumber : null;
        var newIds = idOption != null;
        var remastered = plan.ChangeIds.Count > 0 ? ChangeId.Plan(inputPath!, input, h.Masters, records, ids, plan.ChangeIds, masterPath!, masterStyle, folders!)
            : plan.ClearLight ? HeaderEdit.PlanFull(inputPath!, h.Style, h.Masters, masterPath!, folders!)
            : plan.ClearMedium ? FormIdChange.PlanFull(inputPath!, h.Style, h.Masters, masterPath!, folders!)
            : newIds ? FormIdChange.Plan(inputPath!, h.Masters, plan.Compact, plan.RenumberFrom, masterPath!, folders!)
            : plan.AddMasters.Count == 0 && !plan.SortMasters ? null : MasterList.Plan(inputPath!, plan.AddMasters, plan.SortMasters, masterPath!, folders!);
        var redirect = plan.Redirects.Count == 0 ? null : LinkRedirect.Plan(input, records, ids, plan.Redirects, inputPath!, masterPath!, masterStyle, folders!);
        if (plan.UnlinkInjected != null) redirect = InjectedLinks.Plan(input, 24 + (int)h.Size, h.Masters, records, ids, plan.UnlinkInjected, inputPath!, masterPath!, masterStyle, folders!);
        if (redirect != null) changes.AddRange(redirect.Changes);
        var lists = !plan.FixLists ? null : FormListFix.Plan(new("", new(ids, h.Masters, masterStyle, records), input, records, ids, masterPath!, masterStyle, null), broken!);
        if (lists != null) changes.AddRange(lists.Changes);
        var persistent = plan.Persistent.Count == 0 ? null : PersistentFlag.Plan(input, records, ids, plan.Persistent, h.Masters, inputPath!, masterPath!, masterStyle, folders!);
        if (persistent != null) changes.AddRange(persistent.Changes);
        var partial = plan.MakePartial.Count == 0 ? null : SfModCheck.MakePartial.Plan(input, records, ids, plan.MakePartial, h.Masters, inputPath!, masterPath!, folders!);
        if (partial != null) changes.AddRange(partial.Changes);
        var bulk = plan.Bulk is not { RemoveChosen: false } ? null : BulkEdit.Plan(input, 24 + (int)h.Size, h.Masters, records, ids, plan.Bulk,
            () => RefuseLocalized(h, selfName, $"Use {BulkEdit.Overrides}, which puts the changed records in a new plugin with their English texts, or change the texts"), inputPath!, masterPath!, masterStyle, folders!);
        if (bulk != null) changes.AddRange(bulk.Changes);
        var onam = !plan.RebuildOnam ? null : OnamList.Plan(input.AsSpan(0, 24 + (int)h.Size).ToArray(), records, ids, h.Masters, masterPath!);
        if (onam != null) changes.Add(onam.Change);
        var header = HeaderEdit.Plan(plan, input.AsSpan(0, 24 + (int)h.Size).ToArray(), records, ids, h.Masters, masterPath!);
        if (header != null) changes.AddRange(header.Changes);
        Func<uint, uint>? remap = drop != null ? drop.Remap : remastered != null ? remastered.Move : null;
        uint Remapped(uint number) => remap?.Invoke(number) ?? number;

        if (plan.NewStyle is { } to && to != Style.Full)
        {
            var (option, type, last) = (FormIdChange.SetOption(to), FormIdChange.Named(to), FormIdChange.Last(to));
            if (h.Style != Style.Full)
                throw new EditRefusedException($"{selfName} is already a {FormIdChange.Named(h.Style)} plugin.",
                    $"{option} only turns a full plugin into a {type} one{(h.Style == to ? "; leave it out." : $": run edit with {FormIdChange.ClearOption(h.Style)} first, then again on the new file with {option}.")}");
            // 0.36.0 (Round 6 A1): a record stored past the end of the master list is the plugin's own too (DecodeAsRead)
            (bool Own, uint Local) New(uint number) => remastered != null ? remastered.NewKey(KeyFor(ids, number)) is var key ? (remastered.Own(key), key.ID) : default
                : DecodeFor(ids, number) is var (file, local) ? (file == selfName, local) : default;
            var own = records.Select(r => (Rec: r, New: New(r.FormId))).Where(r => r.New.Own).ToList();
            var outside = own.Where(r => r.New.Local < LinkPlaces.FirstModId || r.New.Local > last).Select(r => r.Rec).ToList();
            if (outside.Count > 0)
            {
                var first = outside[0];
                var room = FormIdChange.Room(to);
                throw new EditRefusedException(
                    $"{selfName} has {outside.Count} own record{(outside.Count == 1 ? "" : "s")} with an ID outside {FormIdChange.Range(to)} (the first is {first.Sig} {ids.DecodeAsRead(first.FormId).Local:X6}), and a {type} plugin can only hold those.",
                    own.Count > room ? $"Keep it a full plugin: it has {FormIdChange.Many(own.Count)} records of its own, and a {type} one holds up to {FormIdChange.Many(room)}."
                        : own.Any(r => r.New.Local < LinkPlaces.FirstModId) ? $"Keep it a full plugin. sf-mod-check can't compact records below 000800 yet ({FormIdChange.Compact} doesn't take them); in the Creation Kit, File > Compact Active File Form IDs for... fits a plugin into a small or medium master."
                        : newIds ? $"Keep it a full plugin, or use {FormIdChange.Compact} {type}, which puts every own record there." : $"Keep it a full plugin, or add {FormIdChange.Compact} {type}, which renumbers those records in the same run.");
            }
            flags |= to == Style.Light ? Flags.Light : Flags.Medium;
            changes.Add(FormIdChange.ChangeFromFull(to));
            Log.Write($"edit: {option[2..]}, {own.Count} own records all inside {FormIdChange.Range(to)}");
        }

        if (plan.ClearMedium) flags &= ~Flags.Medium;
        if (plan.ClearLight) flags &= ~Flags.Light;

        int asUtf8 = 0;   // texts that aren't stored as the Creation Kit stores them
        if (plan.Texts.Count > 0)
        {
            RefuseLocalized(h, selfName, "Edit the line");
            foreach (var t in plan.Texts)
            {
                var rec = FindTarget(input, records, ids, selfName, t.Record);
                if (recordEdits.ContainsKey(rec.Offset))
                    throw new EditRefusedException($"{SafeText.OneLine(t.Record)} is named by more than one --set-text.", "Give each record once per run; for a second response of the same INFO, run edit again on the new file.");
                var body = Body(input, rec);
                var (field, index, count) = TextField(rec, body, t.Response);
                if (index < 0)
                    throw new EditRefusedException(
                        rec.Sig == "MESG" ? $"MESG {SafeText.OneLine(t.Record)} has no description (DESC) to replace."
                            : $"INFO {SafeText.OneLine(t.Record)} has {count} response{(count == 1 ? "" : "s")}, so it has no response {t.Response}.",
                        rec.Sig == "MESG" ? "Add the description in the Creation Kit first, or pick another record."
                            : count == 0 ? "This INFO has no response text (NAM1) to replace: add the response in the Creation Kit first, or pick another INFO."
                            : $"Give --response 1{(count > 1 ? $" to {count}" : "")} (numbered as `sf-mod-check find --full` and `lines` show them).");
                var key = KeyOf(ids, rec.FormId);
                var newBytes = TextImport.Stored(t.Text, out var windows);
                if (!windows) asUtf8++;
                recordEdits[rec.Offset] = new(rec.FormId, b => ReplaceField(b, field, index, newBytes));
                texts.Add(new(Remapped(rec.FormId), rec.Sig, field, index, newBytes));
                changes.Add(new("set-text", key, rec.Sig == "INFO" ? $"response {t.Response} text (NAM1)" : "description (DESC)"));
                Log.Write($"edit: set-text on {rec.Sig} {key} at offset {rec.Offset}, {field} #{index + 1}, {newBytes.Length - 1} bytes of {(windows ? "Windows-1252" : "UTF-8")}");
            }
        }

        var (renamed, nameLinks) = plan.Rename == null ? ([], [])
            : EditorIdRenamer.Plan(input, selfName, records, ids, plan.Rename, AllMasters((remastered?.NewMasters ?? h.Masters).Where(m => !m.Equals(plan.DropMaster, StringComparison.OrdinalIgnoreCase)), masterPath));
        foreach (var r in renamed)
        {
            var before = recordEdits.TryGetValue(r.Rec.Offset, out var c) ? c.Body : null;
            recordEdits[r.Rec.Offset] = new(r.Rec.FormId, b => ReplaceField(before == null ? b : before(b), "EDID", 0, r.Bytes));
            texts.Add(new(Remapped(r.Rec.FormId), r.Rec.Sig, "EDID", 0, r.Bytes));
            changes.Add(new(EditorIdRename.Option[2..], r.Key, $"{r.Rec.Sig} {r.Old} -> {r.New}") { Renamed = (r.Rec.Sig, r.Old, r.New) });
        }
        if (plan.Rename != null) Log.Write($"edit: rename-editorids {plan.Rename}: {renamed.Count} records");

        if (plan.RestoreNames) RefuseLocalized(h, selfName, "Change the names");
        var names = !plan.RestoreNames ? null : NameRestore.Plan(input, records, ids, h.Masters, masterPath!, masterStyle);
        if (plan.ImportText != null) RefuseLocalized(h, selfName, "Change the texts");
        var import = plan.ImportText == null ? null : TextImport.Plan(plan.ImportText, input, records, ids, h.Masters, inputPath!, masterPath!, masterStyle, folders!);
        foreach (var (rec, t) in (names?.Records.Zip(names.Targets) ?? []).Concat(import?.Records.Zip(import.Targets) ?? []))
        {
            var before = recordEdits.TryGetValue(rec.Offset, out var c) ? c.Body : null;
            recordEdits[rec.Offset] = new(rec.FormId, b => ReplaceField(before == null ? b : before(b), t.Field, t.Index, t.Bytes));
            texts.Add(t);
        }
        if (names != null) changes.AddRange(names.Changes);
        if (import != null) changes.AddRange(import.Changes);

        foreach (var (topic, lines) in removal?.ShorterTopics ?? [])
        {
            var before = recordEdits.TryGetValue(topic.Offset, out var c) ? c.Body : null;
            recordEdits[topic.Offset] = new(topic.FormId, b => RecordRemoval.WithLines(before == null ? b : before(b), lines));
            texts.AddRange(RecordRemoval.LineTargets(topic.FormId, lines));
        }
        foreach (var r in removal?.Removed ?? []) recordEdits[r.Rec.Offset] = RecordChange.Dropped(r.Rec.FormId);

        byte[] outHeader;
        if (drop == null) outHeader = removal?.NewHeader() ?? remastered?.Header() ?? persistent?.Header() ?? onam?.Header ?? input.AsSpan(0, 24 + (int)h.Size).ToArray();
        else
        {
            // the header without the dropped MAST (and the DATA right after it), its ONAM and TNAM renumbered
            var fields = Subrecords.Parse(input.AsSpan(24, (int)h.Size), out _);
            var kept = new List<(string Type, byte[] Data)>();
            int mast = -1;
            for (int i = 0; i < fields.Count; i++)
            {
                var (t, d) = fields[i];
                if (t == "MAST" && ++mast == drop.MastIndex)
                {
                    if (i + 1 < fields.Count && fields[i + 1].Type == "DATA") i++;
                    continue;
                }
                if (t is "ONAM" or "TNAM")
                {
                    d = (byte[])d.Clone();
                    for (int j = t == "TNAM" ? 4 : 0; j + 4 <= d.Length; j += 4)   // TNAM: a record type, then FormIDs
                    {
                        var v = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(j));
                        var n = drop.Remap(v);
                        if (n != v) { BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(j), n); if (t == "ONAM") drop.Onam++; else drop.Tnam++; }
                    }
                }
                kept.Add((t, d));
            }
            var body = PackFields(kept);
            outHeader = new byte[24 + body.Length];
            input.AsSpan(0, 24).CopyTo(outHeader);
            BinaryPrimitives.WriteUInt32LittleEndian(outHeader.AsSpan(4), (uint)body.Length);
            body.CopyTo(outHeader, 24);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(outHeader.AsSpan(8), flags);
        if (header != null) outHeader = header.Header(outHeader);

        Func<RawRecord, ReadOnlyMemory<byte>, RecordChange?> onRecord = drop == null
            ? (rec, _) =>
            {
                RecordChange? edit = recordEdits.TryGetValue(rec.Offset, out var c) ? c : null;
                if ((remastered?.Change(rec) ?? redirect?.Change(rec) ?? lists?.Change(rec) ?? persistent?.Change(rec) ?? partial?.Change(rec) ?? bulk?.Change(rec)) is not { } moved) return edit;
                if (edit?.Body is not { } text) return moved;
                return moved with { Body = b => text(moved.Body?.Invoke(b) ?? b) };   // the links' places are those of the old body
            }
            : (rec, _) =>
            {
                // every record: its ID renumbered, then its payload (link windows), then a --set-text and a new name on top
                var text = recordEdits.TryGetValue(rec.Offset, out var c) ? c.Body : null;
                var nf = drop.Remap(rec.FormId);
                if (nf != rec.FormId) drop.RecordIds++;
                return new RecordChange(nf, b => { var r = drop.Payload(rec, b); return text == null ? r : text(r); });
            };
        Func<uint, int, uint>? onLabel = drop == null ? remastered == null ? null : (label, _) => remastered.Move(label) : (label, _) =>
        {
            var n = drop.Remap(label);
            if (n != label) drop.Labels++;
            return n;
        };
        // a preview and --as-overrides need only the plan, and Starfield.esm is 1.4 GB
        var output = plan.Bulk is { Preview: true } or { Overrides: true } ? [] : Rewrite(input, outHeader, onRecord, onLabel);
        if (newIds) output = remastered!.PlaceCells(output, outHeader.Length);
        // a cell's new block can change the number of groups
        if (output.Length > 0 && removal != null || newIds && (!remastered!.KeepsHeaderCounts || Clean.CountItems(input, 24 + h.Size) != Clean.CountItems(output, outHeader.Length))) RecordRemoval.SetCount(output);
        if (persistent != null) output = persistent.Move(output);
        if (drop != null)
        {
            changes.Insert(0, new("drop-master", null,
                $"master {drop.Name} removed; renumbered {drop.RecordIds} record IDs, {drop.Labels} group labels, {drop.Onam} ONAM entries and {drop.Values} FormIDs in fields" +
                (drop.Voices > 0 ? $"; {drop.Voices} voice file number{(drop.Voices == 1 ? " has" : "s have")} the new place of {(drop.Voices == 1 ? "its" : "their")} plugin" : "") +
                (drop.Tnam > 0 ? $"; {drop.Tnam} entr{(drop.Tnam == 1 ? "y" : "ies")} of the header's TNAM list renumbered too" : "") +
                (drop.LookAlikes > 0 ? $"; left {drop.LookAlikes} look-alike value{(drop.LookAlikes == 1 ? "" : "s")} alone" : "")));
            Log.Write($"edit: drop-master {drop.Name}: {changes[0].What}");
        }
        if (remastered != null) changes.InsertRange(0, plan.ClearLight ? [HeaderEdit.ChangeToFull(remastered)] : plan.ClearMedium ? [FormIdChange.ChangeToFull(remastered)] : newIds ? FormIdChange.Changes(remastered, idOption!, plan.Compact, plan.NewStyle != null) : MasterList.Changes(remastered, plan.SortMasters));
        var newNames = EditorIdRenamer.InMessages(renamed);
        if (newIds) newNames = FormIdChange.InMessages(remastered!) is var withIds && newNames is { } renames ? m => renames(withIds(m)) : withIds;
        return new(output, changes) { Texts = texts, Remap = remap, Links = nameLinks, NewNames = newNames, IdWarnings = newIds ? FormIdChange.Warnings(remastered!) : [], TypeWarning = plan.NewStyle is { } now && now != Style.Light ? FormIdChange.TypeWarning(SafeText.OneLine(selfName), h.Style, now) : null, Removal = removal, Masters = remastered, Redirect = redirect, Lists = lists, Names = names, Persistent = persistent, Partial = partial, Import = import, Bulk = bulk, Onam = onam, Header = header, Chosen = chosen, StoredWarning = import?.Warning ?? AsUtf8(asUtf8 + (bulk?.AsUtf8 ?? 0), bulk?.PathsAsUtf8 ?? 0), HiddenLinks = drop?.Hidden ?? [] };
    }

    /// <summary>The warning about texts and file paths that the Creation Kit would have stored in another way; null when there are none.</summary>
    static string? AsUtf8(int texts, int paths) =>
        string.Join(" ", new[] { texts > 0 ? TextImport.SomeAsUtf8(texts) : null, paths > 0 ? TextImport.PathsAsUtf8(paths) : null }.OfType<string>()) is { Length: > 0 } warning ? warning : null;

    /// <summary>Refuses an edit of text in a localized plugin.</summary>
    static void RefuseLocalized(Header h, string selfName, string what)
    {
        if ((h.Flags & Flags.Localized) == 0) return;
        throw new EditRefusedException($"{selfName} is localized: its text lives in Strings\\{Path.GetFileNameWithoutExtension(selfName)}_<language>.STRINGS, .DLSTRINGS and .ILSTRINGS, not in the plugin.",
            $"{what} in those string files instead, or put the texts into the plugin first with `sf-mod-check localize <plugin> --into-plugin --out <new folder>`.");
    }

    /// <summary>The files of these masters and of their masters, to any depth, each once. One that isn't found is left out: the
    /// gap proof refuses a missing master with its own message.</summary>
    internal static List<string> AllMasters(IEnumerable<string> masters, Func<string, string?>? masterPath)
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var next = new Queue<string>(masters);
        while (next.TryDequeue(out var name))
        {
            if (!seen.Add(name) || masterPath?.Invoke(name) is not { } path) continue;
            paths.Add(path);
            foreach (var m in RawHeader.Read(path)?.Masters ?? []) next.Enqueue(m);
        }
        return paths;
    }

    /// <summary>A test hook (0.28.0): the number of probes one probe pass may use, in place of the dropped master's
    /// local range (4,095, 65,535 or 16,777,215), so a test can force more than one pass. Never set outside the tests.</summary>
    [ThreadStatic] internal static int? ProbeRangeForTest;
    /// <summary>The number of probe passes the last --drop-master on this thread made (for the tests and the log).</summary>
    [ThreadStatic] internal static int ProbePasses;

    /// <summary>The refusal for a master whose records are needed and that isn't found.</summary>
    internal static EditRefusedException MasterMissing(string file) =>
        new($"{file} can't be found, so a stored value that may be one of its FormIDs can't be checked before it is renumbered.",
            "Put the master in the Data folder or name its folder with --masters-dir, then run the edit again.");

    /// <summary>A --drop-master in progress: the old and new ID maps, the plugin's link set (file, local ID as stored)
    /// and the counts for the report. 0.28.0: Probe finds which candidate windows Mutagen reads as links, and Payload
    /// renumbers only those. 0.37.0: Settle asks LinkPlaces about the records with a value in doubt.</summary>
    sealed class Drop(string name, int mastIndex, Style droppedStyle, IdMap oldIds, IdMap newIds, HashSet<(string, uint)> links, Func<string, uint, bool> namesRecord,
        Func<List<RawRecord>, IReadOnlyDictionary<long, LinksInDoubt.Known>> ask)
    {
        public readonly string Name = name;
        public readonly int MastIndex = mastIndex;
        public int RecordIds, Labels, Onam, Tnam, Values, LookAlikes, Voices;
        /// <summary>The candidate windows (record offset in the input, field number, byte) whose probe Mutagen read as a link.</summary>
        readonly HashSet<(long Rec, int Field, int At)> confirmed = [];
        /// <summary>What LinkPlaces says about the records with a value in doubt, by their offsets. Their links are these and no others.</summary>
        readonly Dictionary<long, LinksInDoubt.Known> asked = [];
        /// <summary>Those of them where a link moves that Mutagen doesn't list.</summary>
        public readonly HashSet<RecKey> Hidden = [];
        const string Keep = "Keep the master. sf-mod-check can't remove it safely yet.";
        /// <summary>For a refusal because of something that uses the master, which `find --needs` lists too. (It doesn't list a link to a record that the master doesn't have any more.)</summary>
        public const string Listed = " `sf-mod-check find --plugin <plugin> --needs <master>` lists what uses it.";

        /// <summary>A stored FormID re-encoded for the new master list, in the style it is written in. A value that
        /// names no file, or the dropped master, is left alone (the use check refused the second already).</summary>
        public uint Remap(uint v)
        {
            var (file, local, written) = oldIds.Decode(v);
            if (file == null || file.Equals(Name, StringComparison.OrdinalIgnoreCase)) return v;
            return Encode(newIds, file, local, written) ?? v;
        }

        /// <summary>A line's voice file number with the new place of the plugin it names.</summary>
        uint Voice(RawRecord rec, uint number)
        {
            if (HiddenNumbers.VoiceOf(number, oldIds) is not { } file) return number;
            if (file.Equals(Name, StringComparison.OrdinalIgnoreCase))
                throw new EditRefusedException($"{rec.Sig} {rec.FormId:X8}'s TRDA field names a voice file of {Name} ({number & 0xFFFFFF:X6}).", Keep);
            return Encode(newIds, file, 0, Style.Full) is { } first ? HiddenNumbers.Voice(number, first) : number;
        }

        /// <summary>Whether a 4-byte value is one of the plugin's links as stored (decodes to a linked (file, ID)).</summary>
        public bool IsLink(uint v) => oldIds.Decode(v) is var d && d.File != null && links.Contains((d.File.ToLowerInvariant(), d.Local));

        /// <summary>The record's fields and its candidate windows: each 4-byte window (field number, byte) whose value
        /// is one of the plugin's link values and moves with the drop. Every byte offset is looked at. In doubt (Settle
        /// asks LinkPlaces): a value that would be renumbered and names a real record but isn't one of Mutagen's link
        /// values. In a record that LinkPlaces was asked about, the windows are those of its links.</summary>
        /// <param name="doubt">takes the windows in doubt</param>
        public (List<(string Type, byte[] Data)> Fields, List<(int Field, int At)> Candidates) Scan(RawRecord rec, byte[] body, List<(RawRecord Rec, int Field, int At)>? doubt = null)
        {
            var fields = Subrecords.Parse(body, out var why);
            if (why != null) throw new EditRefusedException($"{rec.Sig} {rec.FormId:X8}'s fields don't add up ({why}).", "Run `sf-mod-check check` on the plugin; the record is damaged.");
            if (asked.TryGetValue(rec.Offset, out var its)) return (fields, its.Links.Where(Moves).Select(p => (p.Field, p.At)).ToList());
            var found = new List<(int Field, int At)>();
            for (int f = 0; f < fields.Count; f++)
            {
                var d = fields[f].Data;
                // snap links and a spline's references: the links are known, whatever Mutagen says, and no other number there is one
                if (HiddenNumbers.Links(rec.Sig, fields[f].Type, d) is { } known)
                {
                    foreach (var at in known.Where(at => Remap(LinkPlaces.U32(d, at)) != LinkPlaces.U32(d, at)))
                    {
                        confirmed.Add((rec.Offset, f, at));
                        found.Add((f, at));
                    }
                    continue;
                }
                // where the link windows start: a window that overlaps one can't be a FormID of its own
                var isLink = new bool[Math.Max(0, d.Length - 3)];
                for (int j = 0; j < isLink.Length; j++) isLink[j] = IsLink(BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(j)));
                bool OverlapsLink(int j)
                {
                    for (int k = Math.Max(0, j - 3); k <= Math.Min(isLink.Length - 1, j + 3); k++)
                        if (k != j && isLink[k]) return true;
                    return false;
                }
                var parameters = HiddenNumbers.InCondition(fields[f].Type, d);   // links, whether or not the record exists
                bool voiced = HiddenNumbers.HasVoice(rec.Sig, fields[f].Type, d);   // a line's voice file number is no FormID: Payload moves it
                for (int j = 0; j + 4 <= d.Length; j++)
                {
                    if (voiced && j is > HiddenNumbers.VoiceAt - 4 and < HiddenNumbers.VoiceAt + 4) continue;
                    var v = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(j));
                    if (!isLink[j])
                    {
                        // a value that isn't a link but would be renumbered and names a real record: in doubt, unless it
                        // overlaps a link window (that window is the FormID) or is the plugin itself written in a style
                        // it never uses for its own IDs (a light or medium style other than its own)
                        if ((parameters.Contains(j) || !OverlapsLink(j)) && oldIds.Decode(v) is var u && u.File != null
                            && !(u.File == oldIds.Self && u.Written != Style.Full && u.Written != oldIds.SelfStyle)
                            && Remap(v) != v && doubt != null && !HiddenNumbers.ReadWhole(rec.Sig) && (parameters.Contains(j) || namesRecord(u.File, u.Local)))
                            doubt.Add((rec, f, j));
                        continue;
                    }
                    var n = Remap(v);
                    if (n != v) found.Add((f, j));
                }
            }
            return (fields, found);
        }

        /// <summary>The refusal for a value that names a real record in a place Mutagen doesn't read as a link.</summary>
        EditRefusedException Unread(RawRecord rec, string field, int at, uint v)
        {
            var u = oldIds.Decode(v);
            var shownStyle = u.File == oldIds.Self ? oldIds.SelfStyle : StyleOf(oldIds, u.File!);
            return new EditRefusedException(
                $"{rec.Sig} {rec.FormId:X8} stores {v:X8} in its {field} field at byte {at}, which names a record of {u.File} ({IdMap.Mask(u.Local, shownStyle):X6}), but Mutagen doesn't read that field as a link, so it can't be told whether it is a FormID to renumber.",
                Keep);
        }

        bool Moves(LinkPlaces.Place p) => Remap(p.Number) != p.Number;

        /// <summary>Asks LinkPlaces about the records with a value in doubt (0.37.0): its links there are renumbered, and nothing else in
        /// them. Refused: a number that would change and may be a link, and one in bytes that nobody reads, so nobody
        /// can say what it is.</summary>
        void Settle(byte[] input, byte[] header, List<(RawRecord Rec, int Field, int At)> doubt, string selfName, LoadOrder<IModMasterStyledGetter> styles)
        {
            if (doubt.Count == 0) return;
            var records = doubt.Select(d => d.Rec).DistinctBy(r => r.Offset).ToList();
            Log.Write($"edit: drop-master {Name}: {records.Count} records with {doubt.Count} values in doubt: {Where(input, doubt)}");
            var answers = ask(records);
            var fields = records.ToDictionary(r => r.Offset, r => Subrecords.Parse(Body(input, r), out _));
            foreach (var r in records)
            {
                var its = asked[r.Offset] = answers[r.Offset];
                foreach (var p in its.Unsure.Where(Moves))
                    throw p.Field >= 0 ? Unread(r, fields[r.Offset][p.Field].Type, p.At, p.Number)
                        : new EditRefusedException($"{r.Sig} {r.FormId:X8} links to a record of {SafeText.OneLine(p.File)} ({p.Local:X6}), but it can't be told where the FormID to renumber is.", Keep);
                foreach (var p in its.Links.Where(p => Name.Equals(oldIds.Decode(p.Number).File, StringComparison.OrdinalIgnoreCase)))
                    throw new EditRefusedException($"{Name} is still used: {r.Sig} {r.FormId:X8} links to {p.Local:X6} of it in its {fields[r.Offset][p.Field].Type} field.", Keep);
                foreach (var p in its.Links.Where(Moves))
                {
                    confirmed.Add((r.Offset, p.Field, p.At));
                    if (p.Unlisted) Hidden.Add(DiffKey(oldIds, r.FormId));
                }
            }
            var left = doubt.Distinct().Where(d => !asked[d.Rec.Offset].Links.Any(p => p.Field == d.Field && Math.Abs(p.At - d.At) < 4)).ToList();
            var open = left.Where(d => !HiddenNumbers.LinksKnown(d.Rec.Sig, fields[d.Rec.Offset][d.Field].Type, fields[d.Rec.Offset][d.Field].Data)).ToList();
            var unread = open.Count == 0 ? [] : UnreadHits(input, header, open, r => oldIds.Decode(r.FormId) is var d && d.File != null ? (d.File.ToLowerInvariant(), d.Local) : null, selfName, styles, false, out _);
            if (unread.Count > 0) Log.Write($"edit: drop-master {Name}: in bytes that Mutagen keeps raw or doesn't read: {Where(input, unread)}");
            foreach (var (r, f, at) in unread)
                throw Unread(r, fields[r.Offset][f].Type, at, LinkPlaces.U32(fields[r.Offset][f].Data, at));
            LookAlikes += left.Count;
            Log.Write($"edit: drop-master {Name}: asked about {records.Count} records with {doubt.Count} values in doubt: {asked.Values.Sum(a => a.Links.Count(Moves))} links to renumber in them, {Hidden.Count} records with one that Mutagen doesn't list, {left.Count} values left alone");
        }

        /// <summary>The body with the link windows renumbered; the same array when nothing changes. Only the candidate
        /// windows whose probe Mutagen read as a link are renumbered (0.28.0), and the links LinkPlaces found (Settle). Any
        /// other candidate is a number that only looks like a link value, and that names no record: left as it is and
        /// counted.</summary>
        public byte[] Payload(RawRecord rec, byte[] body)
        {
            var (fields, candidates) = Scan(rec, body);
            bool changed = false;
            var copies = new Dictionary<int, byte[]>();
            foreach (var (f, j) in candidates)
            {
                var v = BinaryPrimitives.ReadUInt32LittleEndian(fields[f].Data.AsSpan(j));
                if (!confirmed.Contains((rec.Offset, f, j)))
                {
                    LookAlikes++;
                    Log.Write($"edit: drop-master: left {v:X8} alone in {rec.Sig} {rec.FormId:X8}'s {fields[f].Type} field at byte {j}: Mutagen doesn't read it as a link, and it names no record");
                    continue;
                }
                if (!copies.TryGetValue(f, out var copy)) copies[f] = copy = (byte[])fields[f].Data.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(j), Remap(v));
                Values++;
            }
            for (int f = 0; f < fields.Count; f++)
            {
                if (!HiddenNumbers.HasVoice(rec.Sig, fields[f].Type, fields[f].Data)) continue;
                var was = LinkPlaces.U32(fields[f].Data, HiddenNumbers.VoiceAt);
                var now = Voice(rec, was);
                if (now == was) continue;
                if (!copies.TryGetValue(f, out var copy)) copies[f] = copy = (byte[])fields[f].Data.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(HiddenNumbers.VoiceAt), now);
                Voices++;
            }
            foreach (var (f, copy) in copies) { fields[f] = (fields[f].Type, copy); changed = true; }
            return changed ? PackFields(fields) : body;
        }

        /// <summary>The probe read (0.28.0; NOTES.md "## 0.28.0 (Followups)", "(b)"). Every candidate window of every
        /// record gets a probe value, a FormID of the dropped master with a local ID of its own (nothing links to the
        /// dropped master, as the use check proved), in a copy of the plugin made in memory; Mutagen reads that copy, and
        /// each probe it reports as a link of the record it was put in marks its window as a real link. More candidates
        /// than the master's local range holds are probed in passes, and so are two that overlap. Refused: a probe copy that can't be read to the end, and a probe
        /// Mutagen reports only in another record (the links can't be told apart from other values then). A window that Mutagen
        /// doesn't read as a link and that names a real record is in doubt, and so are those of a record it can't read with
        /// the probes in it (one of them took the place of a count or a size).</summary>
        public void Probe(byte[] input, byte[] header, List<RawRecord> records, string selfName, LoadOrder<IModMasterStyledGetter> styles)
        {
            var all = new List<(RawRecord Rec, int Field, int At)>();
            var doubt = new List<(RawRecord Rec, int Field, int At)>();
            foreach (var r in records)
            {
                int before = doubt.Count;
                var candidates = Scan(r, Body(input, r), doubt).Candidates;
                if (doubt.Count == before) all.AddRange(candidates.Where(c => !confirmed.Contains((r.Offset, c.Field, c.At))).Select(c => (r, c.Field, c.At)));
            }
            ProbeAll(input, header, all, doubt, selfName, styles);
            Settle(input, header, doubt, selfName, styles);
        }

        void ProbeAll(byte[] input, byte[] header, List<(RawRecord Rec, int Field, int At)> all, List<(RawRecord Rec, int Field, int At)> doubt, string selfName, LoadOrder<IModMasterStyledGetter> styles)
        {
            int known = confirmed.Count;
            ProbePasses = 0;
            if (all.Count == 0) { Log.Write($"edit: drop-master {Name}: no candidate link windows, no probe read"); return; }
            int range = ProbeRangeForTest ?? droppedStyle switch { Style.Light => 0xFFF, Style.Medium => 0xFFFF, _ => 0xFFFFFF };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // two windows that overlap: at most one of them is a FormID, and each gets a pass where no other overlaps it
            var starts = all.Select(c => (c.Rec.Offset, c.Field, c.At)).ToHashSet();
            bool Overlaps((RawRecord Rec, int Field, int At) c) => Enumerable.Range(1, 3).Any(n => starts.Contains((c.Rec.Offset, c.Field, c.At - n)) || starts.Contains((c.Rec.Offset, c.Field, c.At + n)));
            var others = new List<(RawRecord Rec, int Field, int At)>();   // the windows that Mutagen doesn't read as links
            foreach (var chunk in all.GroupBy(c => Overlaps(c) ? 1 + c.At % 4 : 0).OrderBy(g => g.Key).SelectMany(g => g.Chunk(range)))
            {
                ProbePasses++;
                var pass = chunk.Select((c, i) => (c.Rec, c.Field, c.At, Local: (uint)(i + 1))).ToList();
                var byRec = pass.GroupBy(c => c.Rec.Offset).ToDictionary(g => g.Key, g => g.ToList());
                var probe = Rewrite(input, header, (rec, stored) => byRec.TryGetValue(rec.Offset, out var list)
                    ? new RecordChange(rec.FormId, b =>
                    {
                        var fields = Subrecords.Parse(b, out _);
                        foreach (var g in list.GroupBy(c => c.Field))
                        {
                            var d = (byte[])fields[g.Key].Data.Clone();
                            foreach (var c in g) BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(c.At), Encode(oldIds, Name, c.Local, droppedStyle)!.Value);
                            fields[g.Key] = (fields[g.Key].Type, d);
                        }
                        return PackFields(fields);
                    })
                    : null);

                // which probes Mutagen reads as links, by the record they are reported in
                var seen = new Dictionary<(string, uint), HashSet<uint>>();
                var broken = new HashSet<(string, uint)>();   // records whose links Mutagen can't read with the probes in them
                try
                {
                    using var ms = new MemoryStream(probe, writable: false);
                    using var mod = StarfieldMod.CreateFromBinaryOverlay(ms, StarfieldRelease.Starfield, ModKey.FromFileName(selfName), new BinaryReadParameters { MasterFlagsLookup = styles });
                    foreach (var rec in mod.EnumerateMajorRecords())
                    {
                        var key = ((rec.FormKey.ModKey == mod.ModKey ? selfName : rec.FormKey.ModKey.FileName.String).ToLowerInvariant(), rec.FormKey.ID);
                        try
                        {
                            foreach (var l in rec.EnumerateFormLinks())
                            {
                                if (l.IsNull || !l.FormKey.ModKey.FileName.String.Equals(Name, StringComparison.OrdinalIgnoreCase)) continue;
                                if (!seen.TryGetValue(key, out var set)) seen[key] = set = [];
                                set.Add(l.FormKey.ID);
                            }
                        }
                        catch (Exception e) when (Fatal.Recoverable(e))
                        {
                            Log.Write($"edit: drop-master {Name}: Mutagen can't read {rec.FormKey} with the probes in it ({e.GetType().Name}: {SafeText.OneLine(e.Message)})");
                            broken.Add(key);
                        }
                    }
                }
                catch (Exception e) when (Fatal.Recoverable(e) && e is not EditRefusedException)
                {
                    throw new EditRefusedException(
                        $"The links of the records can't be told apart from other values: Mutagen can't read the probe copy ({e.GetType().Name}: {SafeText.OneLine(e.Message)}).",
                        Keep);
                }
                var anywhere = seen.Values.SelectMany(s => s).ToHashSet();
                int hits = 0;
                foreach (var c in pass)
                {
                    var d = oldIds.Decode(c.Rec.FormId);
                    if (d.File != null && broken.Contains((d.File.ToLowerInvariant(), d.Local))) doubt.Add((c.Rec, c.Field, c.At));
                    else if (d.File != null && seen.TryGetValue((d.File.ToLowerInvariant(), d.Local), out var own) && own.Contains(c.Local))
                    {
                        confirmed.Add((c.Rec.Offset, c.Field, c.At));
                        hits++;
                    }
                    else if (anywhere.Contains(c.Local))
                        throw new EditRefusedException(
                            $"The links of {c.Rec.Sig} {c.Rec.FormId:X8} can't be told apart from other values: Mutagen reads the value at byte {c.At} of its field {c.Field + 1} as a link of another record.",
                            Keep);
                    else others.Add((c.Rec, c.Field, c.At));
                }
                Log.Write($"edit: drop-master {Name}: probe pass {ProbePasses}: {pass.Count} candidate windows, {hits} read by Mutagen as links");
            }
            foreach (var g in others.Where(c => !HiddenNumbers.ReadWhole(c.Rec.Sig)).GroupBy(c => c.Rec.Offset))
            {
                var fields = Subrecords.Parse(Body(input, g.First().Rec), out _);
                doubt.AddRange(g.Where(c => !Enumerable.Range(c.At - 3, 7).Any(at => confirmed.Contains((g.Key, c.Field, at)))
                    && oldIds.Decode(LinkPlaces.U32(fields[c.Field].Data, c.At)) is var u && namesRecord(u.File!, u.Local)));
            }
            Log.Write($"edit: drop-master {Name}: {all.Count} candidate windows in {ProbePasses} probe pass{(ProbePasses == 1 ? "" : "es")}, {confirmed.Count - known} are links, {sw.Elapsed.TotalSeconds:F1} s");
        }
    }

    /// <summary>A FormID in the given written style for the map's file list (null when the file isn't in it).</summary>
    internal static uint? Encode(IdMap ids, string file, uint local, Style written)
    {
        var list = ids.List(written);
        int idx = file.Equals(ids.Self, StringComparison.OrdinalIgnoreCase) ? list.Count
            : list.Select((m, i) => (m, i)).FirstOrDefault(x => x.m.Equals(file, StringComparison.OrdinalIgnoreCase), (null!, -1)).Item2;
        if (idx < 0) return null;
        return written switch
        {
            Style.Light => 0xFE000000u | ((uint)idx << 12) | (local & 0xFFF),
            Style.Medium => 0xFD000000u | ((uint)idx << 16) | (local & 0xFFFF),
            _ => ((uint)idx << 24) | (local & 0xFFFFFF),
        };
    }

    static MasterStyle MutagenStyle(Style s) => s switch { Style.Light => MasterStyle.Small, Style.Medium => MasterStyle.Medium, _ => MasterStyle.Full };

    /// <summary>The masters' styles as Mutagen wants them.</summary>
    internal static LoadOrder<IModMasterStyledGetter> MutagenStyles(IEnumerable<string> masters, Func<string, Style?> masterStyle) => new(masters.Select(m =>
        (IModMasterStyledGetter)new KeyedMasterStyle(ModKey.FromFileName(m), MutagenStyle(masterStyle(m) ?? Style.Full))));

    /// <summary>The --drop-master checks: the name is a master, its file is there, and neither Mutagen (FormLinks and
    /// record keys) nor the raw scan (record IDs, FormID group labels, ONAM, field windows that name a record the
    /// master holds) finds a use. Builds the link set for the renumbering.</summary>
    static Drop PrepareDrop(byte[] input, Header h, IdMap ids, List<RawRecord> records, string selfName, Func<string, Style?> masterStyle,
        string name, string? inputPath, Func<string, string?>? masterPath, bool stopAtFirstUse = false)
    {
        var k = h.Masters.FindIndex(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (k < 0)
            throw new EditRefusedException($"{SafeText.OneLine(name)} isn't a master of {selfName} (its masters: {(h.Masters.Count == 0 ? "none" : string.Join(", ", h.Masters.Select(SafeText.OneLine)))}).",
                "Give the master's file name as the header lists it (`sf-mod-check find --plugin <plugin>` shows them).");
        var master = h.Masters[k];
        var mPath = masterPath?.Invoke(master);
        if (mPath == null || !File.Exists(mPath))
            throw new EditRefusedException($"{master} can't be found, so its records can't be told apart from numbers that only look like its FormIDs.",
                "Put the master in the Data folder or name its folder with --masters-dir, then run the edit again.");
        if (inputPath == null) throw new EditRefusedException("--drop-master needs the plugin's path for its Mutagen check.", "Give the plugin as a file path.");
        var ds = ids.List(Style.Light).Contains(master) ? Style.Light : ids.List(Style.Medium).Contains(master) ? Style.Medium : Style.Full;

        // the master's own record IDs (raw header index), masked to its style
        var (own, mStyle) = MasterRecords(master, mPath, masterStyle);
        Log.Write($"edit: drop-master {master}: {ds} master, index {ids.List(ds).ToList().IndexOf(master)} in its list, {own.Count} records in {mPath}");

        // for the payload scan: whether a stored value names a real record of the plugin or of a master (read when
        // first needed; a master that can't be found is a refusal, since its records can't be told apart)
        var selfOwn = records.Select(r => ids.Decode(r.FormId)).Where(d => d.File == selfName).Select(d => IdMap.Mask(d.Local, h.Style)).ToHashSet();
        var known = new Dictionary<string, (HashSet<uint> Own, Style Style)>(StringComparer.OrdinalIgnoreCase) { [master] = (own, mStyle) };
        bool NamesRecord(string file, uint local)
        {
            if (file == selfName) return selfOwn.Contains(IdMap.Mask(local, h.Style));
            if (!known.TryGetValue(file, out var m))
            {
                var p = masterPath?.Invoke(file);
                if (p == null || !File.Exists(p))
                    throw MasterMissing(file);
                known[file] = m = MasterRecords(file, p, masterStyle);
                Log.Write($"edit: drop-master: read {m.Own.Count} record IDs of {file} ({p}) for the payload scan");
            }
            return m.Own.Contains(IdMap.Mask(local, m.Style));
        }

        // 1. Mutagen: links and record keys of the plugin, and those that point at the master
        var links = new HashSet<(string, uint)>();
        int mutagenUses = 0;
        LoadOrder<IModMasterStyledGetter> styles;
        try
        {
            // inside the try: a master name Mutagen can't take (no plugin extension, listed twice) is a refusal (0.28.0 code review round 1)
            styles = MutagenStyles(h.Masters, masterStyle);
            using var mod = DataFolder.Open(inputPath, new BinaryReadParameters { MasterFlagsLookup = styles });   // 0.33.0: a mirror copy's text from its Data folder
            void Add(FormKey fk)
            {
                var file = fk.ModKey == mod.ModKey ? selfName : fk.ModKey.FileName.String;
                if (file.Equals(master, StringComparison.OrdinalIgnoreCase)) mutagenUses++;
                links.Add((file.ToLowerInvariant(), fk.ID));
            }
            foreach (var rec in mod.EnumerateMajorRecords())
            {
                Add(rec.FormKey);
                foreach (var l in rec.EnumerateFormLinks())
                    if (!l.IsNull) Add(l.FormKey);
                // 0.34.0 code-review round 5: a perk activity's Stream text names forms as decimal FormIDs, which the
                // renumbering can't rewrite. Round 6: the drop shortens only the master's own style list, so an ID written
                // in that style names the master (still used) or, at a higher index (a later master of that style, the
                // plugin itself, or past the end), would be renumbered; either refuses the drop
                foreach (var id in PerkActivityLinks.Stored(rec))
                {
                    var d = ids.Decode(id);
                    if (d.Written != ds) continue;
                    var named = d.File ?? selfName;
                    var list = ids.List(ds).ToList();
                    var isMaster = string.Equals(d.File, master, StringComparison.OrdinalIgnoreCase);
                    var later = d.File == null || d.File == ids.Self || list.IndexOf(d.File) > list.IndexOf(master);
                    if (isMaster || later)
                        throw new EditRefusedException($"The perk {SafeText.OneLine(rec.EditorID ?? rec.FormKey.ToString())} names a form of {SafeText.OneLine(named)} in an activity's Stream text, "
                            + (isMaster ? $"so {master} is still used." : $"as a FormID that dropping {master} would renumber, and text isn't renumbered."),
                            "Keep the master.");
                }
            }
        }
        catch (Exception e) when (Fatal.Recoverable(e) && e is not EditRefusedException)
        {
            throw new EditRefusedException($"Mutagen can't read {selfName} ({e.GetType().Name}: {SafeText.OneLine(e.Message)}), so its links can't be listed.",
                "Run `sf-mod-check check` on it; a plugin Mutagen can't read can't have a master dropped safely.");
        }
        // Mutagen gives a light or medium file's IDs in their short form; the decoded stored local is the same
        // number, since Decode keeps only the style's bits

        // 2. raw: every stored ID that decodes to the master and names one of its records
        int rawUses = 0;
        bool Uses(uint v) => ids.Decode(v) is var d && d.File == master && own.Contains(IdMap.Mask(d.Local, mStyle));
        var hits = new List<(RawRecord Rec, int Field, int At)>();
        var sure = new List<(RawRecord Rec, int Field, int At)>();   // links in the fields whose layout HiddenNumbers knows
        foreach (var r in records)
        {
            if (Uses(r.FormId)) rawUses++;
            var fields = Subrecords.Parse(Body(input, r), out _);
            for (int f = 0; f < fields.Count; f++)
            {
                if (HiddenNumbers.Links(r.Sig, fields[f].Type, fields[f].Data) is { } places)
                {
                    sure.AddRange(places.Where(at => LinkPlaces.U32(fields[f].Data, at) is > 0 and var v && ids.Decode(v).File == master).Select(at => (r, f, at)));
                    continue;
                }
                for (int j = 0; j + 4 <= fields[f].Data.Length; j++)
                    if (Uses(BinaryPrimitives.ReadUInt32LittleEndian(fields[f].Data.AsSpan(j)))) hits.Add((r, f, j));
            }
        }
        Rewrite(input, input.AsSpan(0, 24 + (int)h.Size).ToArray(), (_, _) => null, (label, _) => { if (Uses(label)) rawUses++; return label; });
        foreach (var (t, data) in Subrecords.Parse(input.AsSpan(24, (int)h.Size), out _))
            if (t is "ONAM" or "TNAM")
                for (int j = t == "TNAM" ? 4 : 0; j + 4 <= data.Length; j += 4)
                    if (Uses(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(j)))) rawUses++;
        // 0.31.0 (fix 12): when Mutagen finds no use, a field value counts only when Mutagen doesn't read its bytes as
        // data. Text, numbers and navmesh geometry that only look like the master's FormIDs no longer count; values in
        // bytes Mutagen keeps raw (REFL, unknown fields) or skips still do. With a Mutagen use, the master is used anyway.
        // clean's fix 3 (StopAtFirstUse): with no Mutagen use, any raw use means a refusal, so the count stops at the
        // first one; a record ID, group label or ONAM use already settles it, before any unread-value pass
        bool settled = stopAtFirstUse && mutagenUses == 0 && rawUses + sure.Count > 0, stopped = false;
        var counted = settled ? []
            : mutagenUses == 0 && hits.Count > 0
            ? UnreadHits(input, input.AsSpan(0, 24 + (int)h.Size).ToArray(), hits, r => ids.Decode(r.FormId) is var d && d.File != null ? (d.File.ToLowerInvariant(), d.Local) : null, selfName, styles, stopAtFirstUse, out stopped)
            : hits;
        int asData = hits.Count - counted.Count;
        counted = [.. sure, .. counted];
        rawUses += counted.Count;
        var atLeast = settled || stopped ? "at least " : "";
        Log.Write($"edit: drop-master {master}: Mutagen finds {mutagenUses} uses among {links.Count} linked IDs, the raw scan finds {atLeast}{rawUses}"
            + (settled ? $" (its {hits.Count} field values not looked at: the drop is refused either way)"
                : stopped ? " (the unread-value passes stopped at the first use: the drop is refused either way)"
                : asData == 0 ? "" : $" ({asData} field values that only look like its FormIDs left out: Mutagen reads them as data)"));

        if (mutagenUses > 0 && rawUses > 0)
            throw new EditRefusedException($"{master} is still used: Mutagen finds {mutagenUses} link{(mutagenUses == 1 ? "" : "s")} or records pointing at it, and the raw scan finds {rawUses} stored FormID{(rawUses == 1 ? "" : "s")}.",
                "Keep the master, or remove what points at it first." + Drop.Listed);
        if (mutagenUses != rawUses)
            throw new EditRefusedException($"The two use checks disagree on {master}: Mutagen finds {mutagenUses} use{(mutagenUses == 1 ? "" : "s")}, the raw scan finds {atLeast}{rawUses}."
                + (counted.Count == 0 ? "" : $" {(atLeast != "" ? "At least " : "")}{(counted.Count == 1 ? (atLeast != "" ? "one value sits" : "One value sits") : $"{counted.Count} values sit")} in bytes Mutagen keeps raw or doesn't read: {Where(input, counted)}."),
                "Keep the master: a use one reader can't see is still a use. sf-mod-check can't remove it." + Drop.Listed);

        // 0.37.0: a value that Mutagen reads as data can still be a link (a condition's parameter under the alias flag, for one)
        var answers = new Dictionary<long, LinksInDoubt.Known>();
        IReadOnlyDictionary<long, LinksInDoubt.Known> Ask(List<RawRecord> about)
        {
            if (about.Where(r => !answers.ContainsKey(r.Offset)).ToList() is { Count: > 0 } open)
                foreach (var (offset, its) in LinksInDoubt.Ask(input, inputPath, ids, records, open, h.Masters, masterPath)) answers[offset] = its;
            return answers;
        }
        var alike = hits.Select(x => x.Rec).Where(r => !HiddenNumbers.ReadWhole(r.Sig)).DistinctBy(r => r.Offset).ToList();
        if (alike.Count > 0)
        {
            var its = Ask(alike);
            var named = alike.SelectMany(r => its[r.Offset].Links.Concat(its[r.Offset].Unsure).Where(p => p.Field >= 0 && ids.Decode(p.Number).File == master).Select(p => (Rec: r, p.Field, p.At))).ToList();
            Log.Write($"edit: drop-master {master}: asked about {alike.Count} records with values that look like its FormIDs: {named.Count} links that Mutagen doesn't list");
            if (named.Count > 0)
                throw new EditRefusedException($"{master} is still used: {(named.Count == 1 ? "1 value" : $"{named.Count} values")} that Mutagen doesn't list as a link name{(named.Count == 1 ? "s" : "")} its records: {Where(input, named)}.",
                    "Keep the master, or remove what points at it first in the Creation Kit." + Drop.Listed);
        }

        var newIds = new IdMap(selfName, h.Style, h.Masters.Where((_, i) => i != k).Select(m => (m, masterStyle(m) ?? Style.Full)));
        var drop = new Drop(master, k, ds, ids, newIds, links, NamesRecord, Ask);
        // 3. the probe read (0.28.0): which candidate windows Mutagen reads as links, and LinkPlaces for those in doubt
        drop.Probe(input, input.AsSpan(0, 24 + (int)h.Size).ToArray(), records, selfName, styles);
        return drop;
    }

    /// <summary>The compare behind <see cref="UnreadHits"/>: conflict's walk without child records (check's property
    /// list), byte blobs always equal, so it tells only whether a value Mutagen reads as data changed. An object with
    /// nothing to walk counts as unchanged, so its bytes stay counted.</summary>
    static readonly DeepCompare DataOnly = new()
    {
        EqualsFirst = false, WalkValueTypeLists = true, TypesByEquals = true, EmptyByEquals = false, BlobsAlwaysEqual = true,
        SelectProperties = Overrides.FindCompared,
    };

    /// <summary>The number of probe passes the last UnreadHits on this thread made (for the tests and the log).</summary>
    [ThreadStatic] internal static int UnreadPasses;

    /// <summary>The raw use check's field values (0.31.0, fix 12) that Mutagen doesn't read as data: the ones that may
    /// be FormIDs Mutagen can't see. Each pass changes, in a copy made in memory, the bytes of every value in one field
    /// of each record (each byte inverted), and Mutagen reads the copy. When none of that record's data changes (text,
    /// numbers, flags, links, navmesh geometry), the field's values are in bytes Mutagen keeps raw or skips, and all of
    /// them count. When data changes, Mutagen reads those bytes, and only the values whose 4 bytes all lie inside the
    /// byte blobs Mutagen keeps for the record (found by their bytes in the field) count. A record whose two reads of
    /// the original don't compare equal (a part that can't be read, or past the compare's depth limit), or one that
    /// can't be matched to Mutagen's records, keeps all its values counted; a record whose changed copy Mutagen can't
    /// read is data (its bytes are structure: sizes, counts, types). Only run on values that aren't links Mutagen
    /// reads (--drop-master finds none, and --remove takes them out before).</summary>
    internal static List<(RawRecord Rec, int Field, int At)> UnreadHits(byte[] input, byte[] header, List<(RawRecord Rec, int Field, int At)> hits,
        Func<RawRecord, (string, uint)?> keyOf, string selfName, LoadOrder<IModMasterStyledGetter> styles, bool stopAtFirst, out bool stopped)
    {
        stopped = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var counted = new List<(RawRecord Rec, int Field, int At)>();
        var read = new BinaryReadParameters { MasterFlagsLookup = styles };
        (string, uint) KeyOf(IStarfieldModGetter mod, IMajorRecordGetter rec) =>
            ((rec.FormKey.ModKey == mod.ModKey ? selfName : rec.FormKey.ModKey.FileName.String).ToLowerInvariant(), rec.FormKey.ID);
        // each record's hits, field by field; pass p changes each record's p-th field
        var groups = hits.GroupBy(x => x.Rec.Offset).Select(g => g.GroupBy(x => x.Field).Select(f => f.ToList()).ToList()).ToList();
        UnreadPasses = 0;
        // the original, read twice: a record counts as comparable only when its two reads compare equal. Without the components Mutagen
        // doesn't know (0.38.0), which stop its read: a value in one changes nothing it reads, so it counts
        var known = ReadRepair.PluginWithoutUnknown(input);
        bool unknown = !known.AsSpan().SequenceEqual(input);
        using var origStream = new MemoryStream(known, writable: false);
        using var orig = StarfieldMod.CreateFromBinaryOverlay(origStream, StarfieldRelease.Starfield, ModKey.FromFileName(selfName), read);
        using var againStream = new MemoryStream(known, writable: false);
        using var again = StarfieldMod.CreateFromBinaryOverlay(againStream, StarfieldRelease.Starfield, ModKey.FromFileName(selfName), read);
        var origByKey = new Dictionary<(string, uint), List<(IMajorRecordGetter Rec, IMajorRecordGetter Again)>>();
        foreach (var (rec, rec2) in orig.EnumerateMajorRecords().Zip(again.EnumerateMajorRecords()))
        {
            var k = KeyOf(orig, rec);
            if (!origByKey.TryGetValue(k, out var l)) origByKey[k] = l = [];
            l.Add((rec, rec2));
        }
        // the original records Mutagen reads whole and compares equal to themselves (nothing past the compare's depth
        // limit, no part that can't be read), once each; a record found twice under one key can't be matched
        var readable = new Dictionary<(string, uint), (IMajorRecordGetter Rec, List<byte[]> Blobs)?>();
        (IMajorRecordGetter Rec, List<byte[]> Blobs)? Original((string, uint)? key)
        {
            if (key is not { } k) return null;
            if (readable.TryGetValue(k, out var known)) return known;
            (IMajorRecordGetter, List<byte[]>)? r = null;
            if (origByKey.TryGetValue(k, out var l) && l.Count == 1)
            {
                try
                {
                    var blobs = new List<byte[]>();
                    if (DataOnly.Eq(l[0].Rec, l[0].Again, 0)) { CollectBlobs(l[0].Rec, blobs, 0); r = (l[0].Rec, blobs); }
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { }
            }
            return readable[k] = r;
        }

        for (int p = 0; groups.Any(g => g.Count > p); p++)
        {
            // stopAtFirst (clean's fix 3): one counted value settles the refusal, so no more passes
            if (stopAtFirst && counted.Count > 0) { stopped = true; break; }
            UnreadPasses++;
            var pass = groups.Where(g => g.Count > p).Select(g => g[p]).ToList();
            // records that can't be compared keep every value counted
            var probed = new Dictionary<(string, uint), List<(RawRecord Rec, int Field, int At)>>();
            foreach (var f in pass)
            {
                if (Original(keyOf(f[0].Rec)) is null) counted.AddRange(f);
                else probed[keyOf(f[0].Rec)!.Value] = f;
            }
            if (probed.Count == 0) continue;
            if (stopAtFirst && counted.Count > 0) { stopped = true; break; }
            var byOffset = probed.Values.ToDictionary(f => f[0].Rec.Offset);
            var probe = Rewrite(input, header, (rec, stored) => byOffset.TryGetValue(rec.Offset, out var f)
                ? new RecordChange(rec.FormId, b =>
                {
                    var fields = Subrecords.Parse(b, out _);
                    var d = (byte[])fields[f[0].Field].Data.Clone();
                    var flip = new bool[d.Length];
                    foreach (var x in f) for (int k = 0; k < 4; k++) flip[x.At + k] = true;
                    for (int i = 0; i < d.Length; i++) if (flip[i]) d[i] ^= 0xFF;
                    fields[f[0].Field] = (fields[f[0].Field].Type, d);
                    return PackFields(fields);
                })
                : null);
            var changed = new HashSet<(string, uint)>();
            var seen = new HashSet<(string, uint)>();
            try
            {
                using var ms = new MemoryStream(unknown ? ReadRepair.PluginWithoutUnknown(probe) : probe, writable: false);
                using var mod = StarfieldMod.CreateFromBinaryOverlay(ms, StarfieldRelease.Starfield, ModKey.FromFileName(selfName), read);
                foreach (var rec in mod.EnumerateMajorRecords())
                {
                    var k = KeyOf(mod, rec);
                    if (!probed.ContainsKey(k)) continue;
                    seen.Add(k);
                    bool same;
                    try { same = DataOnly.Eq(Original(k)!.Value.Rec, rec, 0); }
                    catch (Exception e) when (Fatal.Recoverable(e)) { same = false; }   // the changed bytes are structure
                    if (!same) changed.Add(k);
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                Log.Write($"edit: unread-value pass {UnreadPasses}: Mutagen stopped reading the changed copy ({e.GetType().Name}: {SafeText.OneLine(e.Message)}); the records it didn't reach keep their values counted");
            }
            foreach (var (k, f) in probed)
            {
                if (!seen.Contains(k) || !changed.Contains(k)) { counted.AddRange(f); continue; }
                // Mutagen reads the field: only values wholly inside one of the record's byte blobs count
                var data = Subrecords.Parse(Body(input, f[0].Rec), out _)[f[0].Field].Data;
                var inBlob = new bool[data.Length];
                foreach (var blob in Original(k)!.Value.Blobs)
                    for (int from = 0; from + blob.Length <= data.Length;)
                    {
                        int n = data.AsSpan(from).IndexOf(blob);
                        if (n < 0) break;
                        Array.Fill(inBlob, true, from + n, blob.Length);
                        from += n + 1;
                    }
                counted.AddRange(f.Where(x => inBlob[x.At] && inBlob[x.At + 1] && inBlob[x.At + 2] && inBlob[x.At + 3]));
            }
        }
        Log.Write($"edit: {hits.Count} field values look like FormIDs; {UnreadPasses} probe pass{(UnreadPasses == 1 ? "" : "es")}: {counted.Count} sit in bytes Mutagen keeps raw or doesn't read, {sw.Elapsed.TotalSeconds:F1} s");
        return counted.OrderBy(x => x.Rec.Offset).ThenBy(x => x.Field).ThenBy(x => x.At).ToList();
    }

    /// <summary>Every byte blob of 4 bytes or more that Mutagen keeps for a value, walked as <see cref="DataOnly"/>
    /// walks it.</summary>
    static void CollectBlobs(object? v, List<byte[]> into, int depth)
    {
        if (v is null or string or ITranslatedStringGetter || depth > DeepCompare.MaxDepth) return;
        if (Overrides.TryBlob(v, out var bytes)) { if (bytes.Length >= 4) into.Add(bytes.ToArray()); return; }
        var t = v.GetType();
        if (v is Type || (t.IsValueType && v is not System.Collections.IEnumerable)) return;
        if (v is System.Collections.IEnumerable e) { foreach (var x in e) CollectBlobs(x, into, depth + 1); return; }
        foreach (var p in DataOnly.Properties(t)) CollectBlobs(p.GetValue(v), into, depth + 1);
        foreach (var f in DataOnly.Fields(t)) CollectBlobs(f.GetValue(v), into, depth + 1);
    }

    /// <summary>Where the counted raw values sit, for the refusal: the three commonest (record type, field) pairs with
    /// their counts, and the first value's place.</summary>
    static string Where(byte[] input, List<(RawRecord Rec, int Field, int At)> counted)
    {
        var types = new Dictionary<long, List<string>>();
        string TypeOf((RawRecord Rec, int Field, int At) x)
        {
            if (!types.TryGetValue(x.Rec.Offset, out var t))
                types[x.Rec.Offset] = t = Subrecords.Parse(Body(input, x.Rec), out _).Select(f => SafeText.OneLine(f.Type)).ToList();
            return x.Field < t.Count ? t[x.Field] : "?";
        }
        var top = counted.GroupBy(x => (Sig: SafeText.OneLine(x.Rec.Sig), Type: TypeOf(x))).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Sig, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Type, StringComparer.Ordinal).ToList();
        var first = counted[0];
        return string.Join(", ", top.Take(3).Select(g => $"{g.Count()} in {g.Key.Sig} {g.Key.Type} fields"))
            + (top.Count > 3 ? $" and {counted.Count - top.Take(3).Sum(g => g.Count())} more" : "")
            + $"; the first is {SafeText.OneLine(first.Rec.Sig)} {first.Rec.FormId:X8}'s {TypeOf(first)} field at byte {first.At}";
    }

    /// <summary>A master's own record IDs (raw header index), masked to its style, and the style. asRead (clean, code
    /// review round 2 of 0.35.0): a record stored past the end of the master's list counts as its own too, as
    /// Mutagen reads it (IdMap.DecodeAsRead; fix 12's real plugin stores its own records that way).</summary>
    internal static (HashSet<uint> Own, Style Style) MasterRecords(string master, string path, Func<string, Style?> masterStyle, bool asRead = false)
    {
        var head = RawHeader.Read(path) ?? throw new EditRefusedException($"{master} ({path}) is not a plugin.", "Point at the real master file.");
        var own = new HashSet<uint>();
        var mIds = new IdMap(master, head.Style, head.Masters.Select(m => (m, masterStyle(m) ?? Style.Full)));
        using (var mf = new RawFile(path))
            new RawWalker(mf, deep: false, (_, _, _) => { })
            {
                OnRecord = rec =>
                {
                    var d = mIds.Decode(rec.FormId);
                    if (d.File == master || (asRead && d.File == null)) own.Add(IdMap.Mask(d.Local, head.Style));
                },
            }.Walk();
        return (own, head.Style);
    }

    /// <summary>Goes through a master's records, each with the map of its own FormIDs.</summary>
    internal static void WalkMaster(string master, string path, Func<string, Style?> masterStyle, Action<IdMap, RawFile, RawRecord> onRecord) =>
        WalkMaster(master, path, masterStyle, (its, f, r, _) => onRecord(its, f, r));

    /// <summary>The same with the walker, which knows the groups a record stands in.</summary>
    internal static void WalkMaster(string master, string path, Func<string, Style?> masterStyle, Action<IdMap, RawFile, RawRecord, RawWalker> onRecord)
    {
        var head = RawHeader.Read(path)!;
        var its = new IdMap(master, head.Style, head.Masters.Select(m => (m, masterStyle(m) ?? Style.Full)));
        using var f = new RawFile(path);
        var walker = new RawWalker(f, deep: false, (_, _, _) => { });
        walker.OnRecord = r => onRecord(its, f, r, walker);
        walker.Walk();
    }

    /// <summary>Copies every group and record after the header. onRecord returns null to copy the record as is;
    /// onLabel (optional) renumbers the label of a FormID group (types 1, 6, 7, 8, 9 and 10). A group that held
    /// something in the input and holds nothing after the copy is left out; a group that was already empty in the input
    /// is kept byte for byte, unless it is the child group of a dropped record or dropEmptyGroups is set (copy).</summary>
    public static byte[] Rewrite(byte[] buf, byte[] newHeader, Func<RawRecord, ReadOnlyMemory<byte>, RecordChange?> onRecord, Func<uint, int, uint>? onLabel = null, bool dropEmptyGroups = false)
    {
        var hsize = (long)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(4));
        var outS = new MemoryStream(buf.Length + 4096);
        outS.Write(newHeader);
        Copy(buf, 24 + hsize, buf.Length, outS, onRecord, onLabel, "top level", dropEmptyGroups);
        return outS.ToArray();
    }

    /// <summary>Group types that follow their parent record directly, labelled with its FormID (world, cell, topic and
    /// quest children): they go with a dropped parent.</summary>
    internal static readonly HashSet<int> ChildGroups = [1, 6, 7, 10];

    static void Copy(byte[] buf, long pos, long end, MemoryStream o, Func<RawRecord, ReadOnlyMemory<byte>, RecordChange?> onRecord, Func<uint, int, uint>? onLabel, string where, bool dropEmptyGroups)
    {
        uint? dropped = null;   // the stored FormID of the record just dropped, until the next item
        while (pos < end)
        {
            if (end - pos < 24) throw Broken(pos, $"{end - pos} stray bytes at the end of {where}");
            var sig = Encoding.Latin1.GetString(buf, (int)pos, 4);
            var size = (long)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan((int)pos + 4));
            var parentDropped = dropped;
            dropped = null;
            if (sig == "GRUP")
            {
                if (size < 24 || pos + size > end) throw Broken(pos, $"group size {size} does not fit in {where}");
                var hdr = buf.AsSpan((int)pos, 24).ToArray();
                var type = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(12));
                var label = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(8));
                var childOfDropped = parentDropped == label && ChildGroups.Contains(type);
                if (onLabel != null && FormIdGroups.Contains(type)) BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(8), onLabel(label, type));
                var start = o.Position;
                o.Write(hdr);
                var name = type == 0 ? $"GRUP {Encoding.Latin1.GetString(hdr, 8, 4)}" : $"GRUP type {type} {label:X8}";
                Copy(buf, pos + 24, pos + size, o, onRecord, onLabel, name, dropEmptyGroups);
                var written = o.Position - start;
                if (written > uint.MaxValue) throw new EditRefusedException("The edited plugin would be over 4 GB.", "Starfield plugins can't be that big; make a smaller edit.");
                if (childOfDropped && written != 24)
                    throw new WriterPlanException($"internal error: {name} at offset {pos} still holds {written - 24} bytes after its parent record was dropped");
                if (written == 24 && (size > 24 || childOfDropped || dropEmptyGroups))
                {
                    // emptied by this copy, or the child group of a dropped record: leave it out
                    o.Position = start;
                    o.SetLength(start);
                    pos += size;
                    continue;
                }
                var back = o.Position;
                o.Position = start + 4;
                o.Write(BitConverter.GetBytes((uint)written));
                o.Position = back;
                pos += size;
                continue;
            }
            if (pos + 24 + size > end) throw Broken(pos, $"{sig} record size {size} runs past the end of {where}");
            var rec = new RawRecord(sig, BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan((int)pos + 8)), BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan((int)pos + 12)),
                pos, (uint)size, BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan((int)pos + 20)));
            var stored = new ReadOnlyMemory<byte>(buf, (int)pos + 24, (int)size);
            var change = onRecord(rec, stored);
            if (change is not { } c)
            {
                o.Write(buf, (int)pos, 24 + (int)size);
            }
            else if (c.Drop)
            {
                dropped = rec.FormId;
            }
            else
            {
                var hdr = buf.AsSpan((int)pos, 24).ToArray();
                var outFlags = c.Flags ?? rec.Flags;
                bool wasPacked = (rec.Flags & Flags.Compressed) != 0, packed = (outFlags & Flags.Compressed) != 0;
                byte[] data = stored.ToArray();
                byte[]? body = null, nb = null;
                if (c.Replace != null) nb = c.Replace;
                else if (c.Body != null) nb = c.Body(body = Body(buf, rec));
                if (nb == null && packed != wasPacked) nb = body = Body(buf, rec);   // only the Compressed flag changes
                if (nb != null && (packed != wasPacked || !nb.AsSpan().SequenceEqual(body ??= Body(buf, rec))))
                    data = packed ? Compress(nb) : nb;
                BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(4), (uint)data.Length);
                BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(8), outFlags);
                BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(12), c.FormId);
                o.Write(hdr);
                o.Write(data);
            }
            pos += 24 + size;
        }
    }

    static EditRefusedException Broken(long off, string what) =>
        new($"The plugin can't be read to the end: {what} (offset {off}).", "Run `sf-mod-check check` on it; a damaged file has to be fixed or downloaded again before it can be edited.");

    /// <summary>The decompressed body of a record (its stored bytes when it isn't compressed).</summary>
    public static byte[] Body(byte[] buf, RawRecord rec)
    {
        var stored = buf.AsSpan((int)rec.Offset + 24, (int)rec.Size);
        if ((rec.Flags & Flags.Compressed) == 0) return stored.ToArray();
        return Subrecords.Decompress(stored, out var why)
            ?? throw new EditRefusedException($"{rec.Sig} {rec.FormId:X8} is compressed but {why}.", "Run `sf-mod-check check` on the plugin; the record is damaged.");
    }

    /// <summary>The same for a record of an open file; empty when it can't be unpacked.</summary>
    internal static byte[] Body(RawFile f, RawRecord rec)
    {
        var stored = f.Span(rec.Offset + 24, (int)rec.Size);
        return (rec.Flags & Flags.Compressed) == 0 ? stored.ToArray() : Subrecords.Decompress(stored, out _) ?? [];
    }

    /// <summary>zlib with the uncompressed size first, as plugins store compressed records.</summary>
    public static byte[] Compress(byte[] body)
    {
        var z = new MemoryStream();
        z.Write(BitConverter.GetBytes((uint)body.Length));
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) zs.Write(body);
        return z.ToArray();
    }

    /// <summary>Joins fields back into a body; a field over 65535 bytes gets an XXXX field first.</summary>
    public static byte[] PackFields(IEnumerable<(string Type, byte[] Data)> fields)
    {
        var o = new MemoryStream();
        foreach (var (t, d) in fields)
        {
            if (d.Length > 0xFFFF)
            {
                o.Write("XXXX"u8);
                o.Write(BitConverter.GetBytes((ushort)4));
                o.Write(BitConverter.GetBytes((uint)d.Length));
                o.Write(Encoding.Latin1.GetBytes(t));
                o.Write(BitConverter.GetBytes((ushort)0));
            }
            else
            {
                o.Write(Encoding.Latin1.GetBytes(t));
                o.Write(BitConverter.GetBytes((ushort)d.Length));
            }
            o.Write(d);
        }
        return o.ToArray();
    }

    sealed record Header(uint Flags, uint Size, List<string> Masters)
    {
        public Style Style => (Flags & SfModCheck.Flags.Light) != 0 ? Style.Light : (Flags & SfModCheck.Flags.Medium) != 0 ? Style.Medium : Style.Full;
    }

    static Header ReadHeader(byte[] b)
    {
        if (b.Length < 24 || Encoding.Latin1.GetString(b, 0, 4) != "TES4")
            throw new EditRefusedException("The input is not a plugin: it doesn't start with a TES4 header.", "Give a Starfield .esm, .esp or .esl file.");
        var size = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4));
        if (24 + (long)size > b.Length) throw Broken(0, $"the TES4 header ({size} bytes) runs past the end of the file");
        var fields = Subrecords.Parse(b.AsSpan(24, (int)size), out var why);
        if (why != null) throw Broken(0, "TES4 header: " + why);
        return new(BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8)), size,
            fields.Where(f => f.Type == "MAST").Select(f => Encoding.UTF8.GetString(f.Data).TrimEnd('\0')).ToList());
    }

    /// <summary>A plugin's style, master list and records (headers only, in file order), for `clean` (0.34.0). Throws
    /// EditRefusedException for a file that isn't a plugin or can't be read to the end.</summary>
    public static (Style Style, List<string> Masters, uint HeaderSize, List<RawRecord> Records) Layout(byte[] buf)
    {
        var h = ReadHeader(buf);
        return (h.Style, h.Masters, h.Size, Index(buf, h.Size));
    }

    /// <summary>Every record (headers only), in file order; throws on a layout it can't follow.</summary>
    static List<RawRecord> Index(byte[] buf, uint hsize)
    {
        var list = new List<RawRecord>();
        Rewrite(buf, buf.AsSpan(0, 24 + (int)hsize).ToArray(), (rec, _) => { list.Add(rec); return null; });
        return list;
    }

    /// <summary>The FormKey (as text) of a stored FormID.</summary>
    internal static string KeyOf(IdMap ids, uint fid)
    {
        var (file, local, _, _) = ids.DecodeAsRead(fid);
        return $"{local & 0xFFFFFF:X6}:{file}";
    }

    /// <summary>The file and local ID a stored number names, with the ID as that file's own records have it.</summary>
    internal static (string File, uint Local) DecodeFor(IdMap ids, uint number) =>
        ids.DecodeAsRead(number) is var (file, local, _, _) ? (file, IdMap.Mask(local, file == ids.Self ? ids.SelfStyle : StyleOf(ids, file))) : default;

    /// <summary>The same as a FormKey.</summary>
    internal static FormKey KeyFor(IdMap ids, uint number) => DecodeFor(ids, number) is var (file, local) ? new(ModKey.FromFileName(file), local) : default;

    /// <summary>The key the diff proof knows a record by.</summary>
    internal static RecKey DiffKey(IdMap ids, uint formId) =>
        ids.Decode(formId) is var (file, _, written) && file == null ? RecordIndex.PastEndKey(written, formId)
        : DecodeFor(ids, formId) is var (name, local) && name == ids.Self ? new("", local) : new(name.ToLowerInvariant(), local);

    /// <summary>The records stored in this plugin that the user named: an EditorID, a FormKey (000800:MyMod.esm, own record
    /// or override) or a console FormID (8 hex digits; only the local part counts, and it names an own record, since the
    /// load-order index can't be known from one plugin).</summary>
    /// <param name="option">the option the name was given with, for the messages</param>
    /// <param name="what">the name as the messages show it</param>
    internal static List<RawRecord> Named(byte[] buf, List<RawRecord> records, IdMap ids, string selfName, string spec, string option, out string what)
    {
        var q = spec.Trim();
        // "Name", 'Name', eid:Name and editorid:Name are always an EditorID (as in find, lines and scenes)
        var forced = FindCommand.ForcedEditorId(q);
        if (forced != null) q = forced;
        else if (FindCommand.EmptyForcedEditorId(q))
            throw new EditRefusedException($"{option} {SafeText.OneLine(q)} names no EditorID: the EditorID after it is empty.",
                "Give the EditorID after eid: (for example eid:MyMod_GreetingInfo), a FormKey, or a console FormID.");
        if (forced == null && System.Text.RegularExpressions.Regex.IsMatch(q, @"^(0[xX])?[0-9A-Fa-f]{8}\z"))
        {
            var fid = Convert.ToUInt32(q.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? q[2..] : q, 16);
            var local = (fid >> 24) switch { 0xFE => fid & 0xFFF, 0xFD => fid & 0xFFFF, _ => fid & 0xFFFFFF };
            what = $"console FormID {fid:X8}";
            // a console FormID keeps only its local part, so refuse when that part also matches an override this plugin carries
            var overrides = records.Where(r => ids.Decode(r.FormId) is var d && d.File != null && d.File != selfName
                                               && IdMap.Mask(d.Local, StyleOf(ids, d.File)) == IdMap.Mask(local, StyleOf(ids, d.File)))
                                   .Select(r => KeyOf(ids, r.FormId)).Distinct().ToList();
            if (overrides.Count > 0)
                throw new EditRefusedException($"{option} {fid:X8} could mean an override {selfName} carries ({string.Join(", ", overrides.Take(5))}), and a console FormID keeps only its local part.",
                    "Name the record by its FormKey (six hex digits, a colon and the plugin's file name) or its EditorID.");
            return records.Where(r => ids.DecodeAsRead(r.FormId) is var d && d.File == selfName && IdMap.Mask(d.Local, ids.SelfStyle) == IdMap.Mask(local, ids.SelfStyle)).ToList();
        }
        if (forced == null && q.Contains(':'))
        {
            if (!FormKey.TryFactory(q, out var key))
                throw new EditRefusedException($"{SafeText.OneLine(q)} isn't a FormKey.", "Give six hex digits, a colon and the plugin's file name (for example 000800:MyMod.esm), an EditorID, or a console FormID.");
            what = $"record {key}";
            return records.Where(r =>
            {
                var d = ids.DecodeAsRead(r.FormId);   // as check names it (0.36.0)
                if (!d.File.Equals(key.ModKey.FileName.String, StringComparison.OrdinalIgnoreCase)) return false;
                var style = d.File == selfName ? ids.SelfStyle : StyleOf(ids, d.File);
                return IdMap.Mask(d.Local, style) == key.ID;
            }).ToList();
        }
        what = $"EditorID {SafeText.OneLine(q)}";
        return records.Where(r => string.Equals(RecordIndex.EditorId(Body(buf, r)), q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>The one record a name means. Throws EditRefusedException when there is none or more than one.</summary>
    internal static RawRecord TheOne(byte[] buf, List<RawRecord> records, IdMap ids, string spec, string option)
    {
        var self = SafeText.OneLine(ids.Self);
        var hits = Named(buf, records, ids, ids.Self, spec, option, out var what);
        if (hits.Count == 0)
            throw new EditRefusedException($"{self} holds no {what}.", $"Check the name with `sf-mod-check find <record> --plugin <plugin>`; {option} takes only records stored in the plugin itself.");
        if (hits.Count > 1)
            throw new EditRefusedException($"{self} holds {hits.Count} records for {what}.", "Name the record by its FormKey (six hex digits, a colon and the plugin's file name).");
        return hits[0];
    }

    /// <summary>Whether a record of a new file has just these fields, with the new texts that other edits of the run gave it.</summary>
    internal static bool Holds(byte[] file, RawRecord rec, List<(string Type, byte[] Data)> due, IEnumerable<TextTarget> edited)
    {
        foreach (var t in edited.Where(t => t.OutFormId == rec.FormId))   // these records have one EditorID and one name
            if (due.FindIndex(f => f.Type == t.Field) is >= 0 and var i) due[i] = (t.Field, t.Bytes);
        var has = Subrecords.Parse(Body(file, rec), out _);
        return due.Count == has.Count && due.Zip(has).All(p => p.First.Type == p.Second.Type && p.First.Data.AsSpan().SequenceEqual(p.Second.Data));
    }

    /// <summary>The one INFO or MESG a --set-text names.</summary>
    static RawRecord FindTarget(byte[] buf, List<RawRecord> records, IdMap ids, string selfName, string spec)
    {
        var hits = Named(buf, records, ids, selfName, spec, "--set-text", out var what);
        // an INFO or MESG wins over another type with the same EditorID
        if (what.StartsWith("EditorID ", StringComparison.Ordinal) && hits.Any(r => r.Sig is "INFO" or "MESG")) hits = hits.Where(r => r.Sig is "INFO" or "MESG").ToList();
        if (hits.Count == 0)
            throw new EditRefusedException($"{selfName} holds no {what}.",
                "Check the name with `sf-mod-check find <record> --plugin <plugin>`; --set-text edits a record stored in this plugin (its own, or an override it carries).");
        if (hits.Count > 1)
            throw new EditRefusedException($"{selfName} holds {hits.Count} records for {what}.", "Name the record by its FormKey (six hex digits, a colon and the plugin's file name).");
        var rec = hits[0];
        if (rec.Sig is not ("INFO" or "MESG"))
            throw new EditRefusedException($"{what} is a {rec.Sig} record; --set-text changes only a dialogue line (INFO) or a message (MESG).", "Name an INFO or a MESG.");
        return rec;
    }

    internal static Style StyleOf(IdMap ids, string file)
    {
        foreach (var s in new[] { Style.Full, Style.Medium, Style.Light })
            if (ids.List(s).Any(m => m.Equals(file, StringComparison.OrdinalIgnoreCase))) return s;
        return Style.Full;
    }

    /// <summary>The field --set-text replaces: an INFO's NAM1 of response n (each response starts with TRDA; a body
    /// without TRDA is numbered by NAM1), or a MESG's DESC. index = -1 when there is no such field; count = responses.</summary>
    static (string Field, int Index, int Count) TextField(RawRecord rec, byte[] body, int response)
    {
        var fields = Subrecords.Parse(body, out var why);
        if (why != null) throw new EditRefusedException($"{rec.Sig} {rec.FormId:X8}'s fields don't add up ({why}).", "Run `sf-mod-check check` on the plugin; the record is damaged.");
        if (rec.Sig == "MESG")
        {
            var has = fields.Any(f => f.Type == "DESC");
            if (response != 1) throw new EditRefusedException("A message (MESG) has one description, so --response can only be 1.", "Leave out --response.");
            return ("DESC", has ? 0 : -1, has ? 1 : 0);
        }
        int trda = fields.Count(f => f.Type == "TRDA"), nam1 = fields.Count(f => f.Type == "NAM1");
        if (trda > 0 && trda != nam1)
            throw new EditRefusedException($"INFO {rec.FormId:X8} has {trda} responses but {nam1} response texts (NAM1), so response {response} can't be told apart.",
                "Give each response a text in the Creation Kit first, then edit it here.");
        return ("NAM1", response >= 1 && response <= nam1 ? response - 1 : -1, nam1);
    }

    /// <summary>The body with the n-th (from 0) field of this type replaced.</summary>
    static byte[] ReplaceField(byte[] body, string type, int index, byte[] data)
    {
        var fields = Subrecords.Parse(body, out _);
        int seen = 0;
        for (int i = 0; i < fields.Count; i++)
            if (fields[i].Type == type && seen++ == index) { fields[i] = (type, data); break; }
        return PackFields(fields);
    }

    /// <summary>Writes the edited bytes to a new temporary file next to `out`: a new folder &lt;out&gt;.tmp-&lt;random&gt;
    /// holding the file under fileName: --out's file name since 0.28.0, so the proof's gap and check see the plugin by
    /// the name it is kept under, and the input's name for the diff proof's own copy (Mutagen keys own records by the
    /// file name, so the field compare needs the input's name on both sides). The file is created with CreateNew, so nothing is
    /// overwritten. Returns the file's path; the caller proves it, then moves it to out and calls DeleteTemp.</summary>
    public static string WriteTemp(string outPath, string fileName, byte[] data)
    {
        if (!BuildKit.GameData.IsPlainPluginName(fileName)) throw new ArgumentException("not a plain plugin file name", nameof(fileName));
        var full = Path.GetFullPath(outPath);
        string dir;
        int tries = 0;
        do dir = full + ".tmp-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        while ((Directory.Exists(dir) || File.Exists(dir)) && ++tries < 10);
        if (Directory.Exists(dir) || File.Exists(dir)) throw new IOException($"can't find a free temporary name next to {full}");
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, fileName);
        // CreateNew fails if the name exists, so nothing of someone else's is touched; once this run created the file,
        // a failed write deletes it again
        FileStream s;
        try { s = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
        catch { TryDeleteDir(dir); throw; }
        try
        {
            using (s) s.Write(data);
        }
        catch
        {
            DeleteTemp(tmp);
            throw;
        }
        Log.Write($"edit: wrote {data.Length} bytes to {tmp}");
        return tmp;
    }

    /// <summary>Deletes a temporary file WriteTemp made, then its folder if that is empty. Never throws.</summary>
    public static void DeleteTemp(string tmp)
    {
        try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"edit: can't delete {tmp}: {e.Message}"); }
        if (Path.GetDirectoryName(tmp) is { } dir) TryDeleteDir(dir);
    }

    static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"edit: can't delete {dir}: {e.Message}"); }
    }
}
