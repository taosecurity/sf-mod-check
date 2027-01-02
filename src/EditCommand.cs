// `sf-mod-check edit` (0.25.0), plan step 4: the refusals for the input and --out, and the proof. The edit is written
// to a temporary file (PluginEdit.WriteTemp), and kept at --out only when all three proofs pass:
//   diff  - DiffRecords and DiffFields against the input show only the intended changes;
//   gap   - no gap error or warning that the input doesn't have;
//   check - no check ERROR (assets left out) that the input doesn't have.
// Otherwise the temporary file is deleted and the first unexpected difference is reported. The command line, --json and
// the report come in plan step 5. Design: NOTES.md, "## 0.25.0 (SmcDialogue)", "Step 1 design", "The proof".
using System.Text;
using System.Text.RegularExpressions;
using BuildKit;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

/// <summary>One proof's result: its name (diff, gap, check), whether it passed, and why (the first unexpected
/// difference when it failed, a short summary when it passed).</summary>
public sealed record ProofResult(string Name, bool Passed, string Reason);

/// <summary>What an edit run did: the edit itself, each proof, and whether the file was kept at Out.</summary>
public sealed class EditOutcome
{
    public required string Input { get; init; }
    public required string Out { get; init; }
    public required EditResult Edit { get; init; }
    public List<ProofResult> Proof { get; } = [];
    public bool Kept { get; set; }
    /// <summary>--preview: Edit says what would change, and nothing was written or proved.</summary>
    public bool Preview { get; init; }
    /// <summary>--as-overrides: how many records the new file holds, its masters, and from a localized plugin how many of that one's texts (null for any other plugin).</summary>
    public (int Records, IReadOnlyList<string> Masters, int? Texts)? Overrides { get; init; }
    /// <summary>0.29.0: what the new file's name loses (the input's string tables or archives), one line each; empty
    /// when --out keeps the input's name or the plugin has neither.</summary>
    public List<string> Warnings { get; init; } = [];
    /// <summary>Every warning of the run.</summary>
    public IEnumerable<string> AllWarnings =>
        [.. Warnings, .. Edit.Links.Select(l => l.ToString()), .. Edit.IdWarnings, .. Edit.TypeWarning is { } type ? [type] : Array.Empty<string>(), .. Edit.Header?.Warnings ?? [], .. Edit.Removal?.LossWarning() is { } loss ? [loss] : Array.Empty<string>(), .. Edit.Removal?.Unread.Select(u => u.ToString()) ?? [], .. Edit.Redirect?.Left.Select(l => l.ToString()) ?? [], .. Edit.Names?.Left.Select(l => l.ToString()) ?? [], .. Edit.Persistent?.Left.Select(l => l.ToString()) ?? [], .. Edit.StoredWarning is { } stored ? [stored] : Array.Empty<string>(), .. Edit.Bulk?.RawWarning is { } raw ? [raw] : Array.Empty<string>()];
    /// <summary>Every NOTE of the run.</summary>
    public IEnumerable<string> Notes => [.. Edit.New?.Notes(Kept) ?? [], .. Edit.Bulk?.Notes ?? [], .. Edit.Chosen?.Notes ?? [], .. MadePartial && Kept ? [MakePartial.Note] : Array.Empty<string>()];
    public bool MadePartial => Edit.Changes.Any(c => c.Partial != null);
    /// <summary>The first proof that failed, or null.</summary>
    public ProofResult? Failed => Proof.FirstOrDefault(p => !p.Passed);
}

/// <summary>What the diff proof lets differ between the input and the new file (0.34.0; NOTES "## 0.34.0" > "(f)" >
/// "Proofs"). Everything not named here must stay the same: byte for byte, or field for field with only the
/// renumbering a removed master causes. edit's rules are one allowance (ForEdit); clean builds another from what its
/// fixes did.</summary>
public sealed class DiffAllowance
{
    /// <summary>Masters the new file no longer lists ("master removed: X"); each is required. Records then read the
    /// same by their fields while their stored bytes differ (the renumbering), which is allowed.</summary>
    public HashSet<string> MastersRemoved { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Renumbering => MastersRemoved.Count > 0 || NumbersMoved;
    /// <summary>(copy --into, edit --add-master) Masters the new file has besides the input's; each is required.</summary>
    public HashSet<string> MastersAdded { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>(copy --into, edit --add-master and --sort-masters) The new master list changes numbers. CopyProof.Renumbered then reads each record again.</summary>
    public bool NumbersMoved { get; init; }
    /// <summary>(edit --add-master and --sort-masters) The new file's master list, in its order; null when the order must stay.</summary>
    public IReadOnlyList<string>? MasterOrder { get; init; }
    /// <summary>The type the header changes to: from full to light or medium, or (--clear-medium) from medium to full; required when set.</summary>
    public string? NewType { get; init; }
    /// <summary>(edit --compact, --renumber and --change-id) The new keys of records, and the header's next free ID after them.</summary>
    public IReadOnlyDictionary<FormKey, FormKey>? NewKeys { get; init; }
    public uint? NextId { get; init; }
    /// <summary>(copy --into) Records the new file holds besides the input's: exactly these. The header's count of interior
    /// cells may change with them (the copies proof checks it).</summary>
    public HashSet<RecKey> Added { get; } = [];
    /// <summary>edit --set-text, --import-text, --rename-editorids and --restore-names: the records whose text field, EditorID or name changes, as written.</summary>
    public IReadOnlyList<TextTarget> Texts { get; init; } = [];
    /// <summary>(edit --set-esm and --clear-esm) Whether the new file has the master flag; required when set.</summary>
    public bool? MasterFlag { get; set; }
    /// <summary>(edit --set-author and --set-description) The header's fields that change, by type, each with the bytes the new file must have there (null: no such field).</summary>
    public Dictionary<string, byte[]?> HeaderTexts { get; } = [];
    /// <summary>Records removed, each with why (clean: "ITM", edit: "--remove"). The records the new file lacks must be exactly these.</summary>
    public Dictionary<RecKey, string> Removed { get; } = [];
    /// <summary>(edit --remove) Interior cells are among the removed records, so INCC must count those left.</summary>
    public bool InteriorsRemoved { get; init; }
    /// <summary>HEDR's record count and next object ID may change (clean, fix 4; edit --remove, --compact and --renumber): the count must then be the new
    /// file's records plus groups, and a changed next ID must be raised (its top byte kept).</summary>
    public bool HeaderCounts { get; init; }
    /// <summary>(edit --change-id) HEDR's record count may stay as it was, right or not, when the number of records and groups does.</summary>
    public bool CountKept { get; init; }
    /// <summary>Re-proves the Removed records from the input's own bytes with a second reader (clean: the ITM compare
    /// against the winning master version); returns the first problem, or null. Called only when the new file lacks
    /// exactly the Removed records.</summary>
    public Func<IReadOnlyDictionary<RecKey, string>, string?>? Reprove { get; init; }
    /// <summary>Records whose fields may change, each with why (clean: "undeleted", fix 2). Each must change, and
    /// ReproveChanged must accept them all.</summary>
    public Dictionary<RecKey, string> Changed { get; } = [];
    /// <summary>Re-proves the Changed records with a second reader, given them and the new file's path; returns the first
    /// problem, or null (clean: each undeleted ref against its master version).</summary>
    public Func<IReadOnlyDictionary<RecKey, string>, string, RecordIndex, string?>? ReproveChanged { get; init; }
    /// <summary>(edit --fix-lists) Those among them that get fewer fields: ReproveChanged also looks at their Texts.</summary>
    public HashSet<RecKey> TextsReproved { get; } = [];
    /// <summary>(clean) Records Mutagen can't read, by type and stored FormID: hidden from the field compare's reads
    /// (DiffFields.Apply); one that changed is never compared, so it stays a change no fix makes.</summary>
    public IReadOnlySet<(string Sig, uint FormId)>? Masked { get; init; }
    /// <summary>(clean, B11) The same for the input, by its stored FormIDs, when it differs from the new file's (a record
    /// unreadable only in the input, which a fix rebuilt or removed). Null: Masked hides the input's too.</summary>
    public IReadOnlySet<(string Sig, uint FormId)>? MaskedOld { get; init; }
    /// <summary>Records the new file's ONAM lists and the input's doesn't (clean, fix 2: undeleted temporary refs). Each
    /// must be listed once; the rest of ONAM must read as the input's.</summary>
    public HashSet<RecKey> OnamAdded { get; } = [];
    /// <summary>(edit --persistent) Records the new file's ONAM no longer lists although they stay.</summary>
    public HashSet<RecKey> OnamRemoved { get; } = [];
    /// <summary>(edit --rebuild-onam) The entries may stand in another order.</summary>
    public bool OnamRebuilt { get; init; }
    /// <summary>With a removed master: the records with a new number in a link that Mutagen doesn't list. They are compared in the files (HiddenProblem).</summary>
    public HashSet<RecKey> HiddenLinks { get; } = [];
    /// <summary>What the messages call a change ("edit" or "fix"), as in "no edit touches it".</summary>
    public string Word { get; init; } = "edit";

    /// <summary>edit's rules: --set-light, --drop-master, the --set-text targets, the new EditorIDs, the records of --remove, the new master list, the new IDs, the links of --redirect, the lists of --fix-lists, the references of --persistent, the records of --make-partial and the records of --set, --add-to and --remove-from.</summary>
    public static DiffAllowance ForEdit(EditPlan plan, EditResult result, Func<string, Style?> masterStyle)
    {
        var a = new DiffAllowance { Texts = result.Texts, HeaderCounts = result.Removal != null || result.Masters?.NewNextId != null || result.Persistent != null || result.New != null, NewKeys = result.Masters?.NewKeys, CountKept = result.Masters?.KeepsHeaderCounts == true, NewType = plan.ClearLight ? HeaderEdit.TypeFromLight : plan.NewStyle is { } type ? FormIdChange.TypeChange(type) : null, OnamRebuilt = result.Onam != null, NextId = result.Masters?.NewNextId, InteriorsRemoved = result.Removal?.TakesInteriors == true,
            NumbersMoved = result.Masters?.Moves == true, MasterOrder = result.Masters?.NewMasters, ReproveChanged = result.Redirect is { } redirect ? (_, file, _) => redirect.Problem(file, result.Texts) : result.Lists is { } lists ? (_, file, _) => lists.Problem(file, result.Texts, masterStyle) : result.Bulk is { } bulk ? (_, file, _) => bulk.Problem(file) : result.Masters == null && result.Persistent == null && result.Partial == null ? null : (_, _, _) => null };   // Diff in EditProof.Run looks at those two again
        foreach (var r in result.Removal?.Removed ?? []) a.Removed[result.Removal!.DiffKey(r.Rec)] = RecordRemoval.Option;
        if (plan.DropMaster != null) a.MastersRemoved.Add(plan.DropMaster);
        a.HiddenLinks.UnionWith(result.HiddenLinks);
        a = result.Masters?.Allow(a) ?? result.Redirect?.Allow(a) ?? result.Lists?.Allow(a) ?? result.Persistent?.Allow(a) ?? result.Partial?.Allow(a) ?? result.Bulk?.Allow(a) ?? result.Onam?.Allow(a) ?? a;
        a = result.Header?.Allow(a) ?? a;
        return result.New?.Allow(a) ?? a;
    }
}

public static class EditProof
{
    /// <summary>A test hook: changes the bytes after the edit and before they are written, so a test can force a bad
    /// write and see the proof catch it (design test 11). Never set outside the tests.</summary>
    [ThreadStatic] internal static Func<byte[], byte[]>? CorruptForTest;

    static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar"];
    static bool IsArchiveName(string part) => ArchiveExtensions.Any(e => part.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    static bool HasWildcard(string p) => p.IndexOfAny(['*', '?']) >= 0;
    /// <summary>Any part of the path (folders included) named like an archive: a path "through" a .zip.</summary>
    static bool ThroughArchive(string full) => full.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Any(IsArchiveName);
    const StringComparison PathCase = StringComparison.OrdinalIgnoreCase;

    /// <summary>Why the input can't be used (throws EditRefusedException), or returns its full path.</summary>
    /// <param name="command">the command the messages speak of: edit or copy</param>
    public static string CheckInput(string input, string command = "edit")
    {
        if (string.IsNullOrWhiteSpace(input))
            throw new EditRefusedException("No plugin was given.", $"Give the plugin, for example `{(command == "copy" ? CopyCommand.Example : command == VersionPatchCommand.Name ? VersionPatchCommand.Example : EditCommand.Example)}`.");
        if (HasWildcard(input))
            throw new EditRefusedException($"The input {SafeText.OneLine(input)} has a wildcard; {command} takes one plugin.", "Name one plugin file.");
        string full;
        try { full = Path.GetFullPath(input); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new EditRefusedException($"The input {SafeText.OneLine(input)} isn't a usable path ({e.Message}).", "Give the plugin's path.");
        }
        if (ThroughArchive(full))
            throw new EditRefusedException($"The input {SafeText.OneLine(full)} is an archive or inside one.", "Unpack the archive first, then give the plugin in the unpacked folder.");
        if (Directory.Exists(full))
            throw new EditRefusedException($"The input {SafeText.OneLine(full)} is a folder; {command} takes one plugin.", "Name one plugin file in it.");
        if (!File.Exists(full))
            throw new EditRefusedException($"The input {SafeText.OneLine(full)} doesn't exist.", "Check the path (a path with spaces needs quotes around it).");
        Span<byte> magic = stackalloc byte[4];
        int n;
        using (var f = File.OpenRead(full)) n = f.Read(magic);
        bool zip = n >= 2 && magic[0] == (byte)'P' && magic[1] == (byte)'K';
        bool sevenZip = n >= 4 && magic.SequenceEqual((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF]);
        bool rar = n >= 4 && magic.SequenceEqual("Rar!"u8);
        if (zip || sevenZip || rar)
            throw new EditRefusedException($"The input {SafeText.OneLine(full)} is an archive (a zip, 7z or rar), not a plugin.", "Unpack it first, then give the plugin in the unpacked folder.");
        if (!GameData.IsPlainPluginName(Path.GetFileName(full)))
            throw new EditRefusedException($"The input {SafeText.OneLine(full)} isn't named like a plugin.", "Give a .esm, .esp or .esl file.");
        return full;
    }

    /// <summary>Why --out can't be used (throws EditRefusedException), or returns its full path. They never write over
    /// anything: --out must be a new plugin file name in a folder that exists, and never the input.</summary>
    public static string CheckOut(string? outPath, string inputFull, string command = "edit")
    {
        bool makesNew = command is "copy" or VersionPatchCommand.Name;
        var example = $"for example --out {(makesNew ? "MyPatch.esm" : "MyMod-fixed.esm")}";
        if (string.IsNullOrWhiteSpace(outPath))
            throw new EditRefusedException($"--out is missing; {command} never changes the input, it writes a checked new {(makesNew ? "plugin" : "copy")}.", $"Give --out a new file name, {example}.");
        if (HasWildcard(outPath))
            throw new EditRefusedException($"--out {SafeText.OneLine(outPath)} has a wildcard.", $"Give one new file name, {example}.");
        string full;
        try { full = Path.GetFullPath(outPath); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new EditRefusedException($"--out {SafeText.OneLine(outPath)} isn't a usable path ({e.Message}).", $"Give a new file name, {example}.");
        }
        var shown = SafeText.OneLine(full);
        if (OperatingSystem.IsWindows() && DiffCommand.HasStreamColon(full))
            throw new EditRefusedException($"--out {shown} has a ':' after the drive, which writes into another file or folder (an NTFS stream).", $"Give a plain path, {example}.");
        if (ThroughArchive(full))
            throw new EditRefusedException($"--out {shown} is an archive or inside one; {command} writes a plugin file.", $"Give a plugin file name in a folder, {example}.");
        if (Directory.Exists(full))
            throw new EditRefusedException($"--out {shown} is a folder.", $"Give a file name in it, for example --out \"{SafeText.OneLine(Path.Combine(full, makesNew ? "MyPatch.esm" : "MyMod-fixed.esm"))}\".");
        if (string.Equals(full, inputFull, PathCase))
            throw new EditRefusedException($"--out {shown} is the input; {command} never changes the input.", $"Give a new file name, {example}.");
        if (DiffCommand.RealPath(full, out var why) is not { } real)
            throw new EditRefusedException($"--out {shown} can't be checked ({why}), so {command} can't make sure it isn't the input.", $"Give a plain path, {example}.");
        // 0.40.0: an account can read a plugin and still not the folders above it (another account's Steam folder)
        if (DiffCommand.RealPath(inputFull, out why, out var inKind) is not { } realIn)
            throw new EditRefusedException($"The input {SafeText.OneLine(inputFull)} can't be checked ({SafeText.OneLine(why ?? "")}), so {command} can't make sure that --out isn't the input.",
                $"{DiffCommand.PathHint(inKind, "the input")}, such as a copy of the plugin in a folder of your own.");
        if (string.Equals(real, realIn, PathCase))
            throw new EditRefusedException($"--out {shown} is the input (through a link); {command} never changes the input.", $"Give a new file name in a plain folder, {example}.");
        if (File.Exists(full) || File.Exists(real) || Directory.Exists(real))
            throw new EditRefusedException($"--out {shown} already exists, and {command} never overwrites a file.", "Give a new file name, or move the old file away first.");
        if (!GameData.IsPlainPluginName(Path.GetFileName(full)))
            throw new EditRefusedException($"--out {shown} isn't named like a plugin.", $"Give a .esm, .esp or .esl file name, {example}.");
        var dir = Path.GetDirectoryName(full);
        if (dir == null || !Directory.Exists(dir))
            throw new EditRefusedException($"The folder for --out {shown} doesn't exist.", "Make the folder first, or give --out a file in a folder that exists.");
        return full;
    }

    /// <summary>The first folder holding a master by name: mastersDirs (or the input's folder when none is given), then
    /// the Data folder. Null when it isn't found or the name isn't a plain plugin file name. The gap proof's own search,
    /// so both find the same file, in any letter case on Linux and macOS too.</summary>
    public static Func<string, string?> MasterFinder(IReadOnlyList<string> dirs) => name => GapCheck.Find(name, dirs);

    /// <summary>The folders searched for masters, in order: --masters-dir (else the input's folder), then the Data folder.</summary>
    public static List<string> MasterDirs(string inputFull, IReadOnlyList<string> mastersDirs, string dataDir) =>
        (mastersDirs.Count > 0 ? mastersDirs.Select(Path.GetFullPath) : [Path.GetDirectoryName(inputFull)!])
            .Append(Path.GetFullPath(dataDir)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Refuses or applies the plan, writes the result to a temporary file, proves it and keeps it at --out only
    /// when every proof passes. Throws EditRefusedException for a refusal (nothing is written then).</summary>
    /// <param name="broken">the plugin's broken links, from a check that the caller has made; without it --fix-lists makes one</param>
    public static EditOutcome Run(string input, string? outPath, EditPlan plan, string dataDir, IReadOnlyList<string> mastersDirs, bool dataIsOwnFolder = false, IReadOnlyList<BrokenLink>? broken = null)
    {
        var inFull = CheckInput(input);
        var (preview, overrides) = (plan.OnlyAsk || plan.Bulk?.Preview == true, plan.Bulk?.Overrides == true);
        var outFull = preview && outPath == null ? "" : CheckOut(outPath, inFull);
        var name = Path.GetFileName(inFull);
        var outName = Path.GetFileName(outFull);
        // 0.33.0: an input in the Data folder is read from the mirror's copy, and masters come from the copy (the
        // input and --out checks above keep the real path); the plugin's own folder is never mirrored
        var pluginDir = dataIsOwnFolder ? dataDir : DataFolder.Plugins(dataDir);
        var readFrom = dataIsOwnFolder ? inFull : DataFolder.CopyPath(inFull, dataDir);
        DataFolder.RefuseOldCopy(readFrom, "edit");
        if (outFull != "" && !overrides) CheckOutName(readFrom, outName, plan);   // copy has its own check for a plugin of overrides
        var dirs = MasterDirs(readFrom, mastersDirs, pluginDir);
        var find = MasterFinder(dirs);
        var bytes = File.ReadAllBytes(readFrom);
        Style? StyleOf(string master) => find(master) is { } p ? RawHeader.Read(p)?.Style : null;
        // check searches these before the Data folder (it adds the Data folder itself)
        var masterOnly = mastersDirs.Count > 0 ? mastersDirs.Select(Path.GetFullPath).ToList() : [Path.GetDirectoryName(readFrom)!];
        var found = plan.FixLists && broken == null ? CheckRun(readFrom, dataDir, masterOnly, dataIsOwnFolder, outName) : null;
        if (found?.CannotCheckLinks == true)
            throw new EditRefusedException($"{SafeText.OneLine(name)}'s links can't be checked, so its broken list entries aren't known: {found.Findings.Last(f => f.Severity == "ERROR").Text}.", "Give the folder that holds its masters with --masters-dir, or --data for the game's Data folder.");
        // a plugin whose reading stopped has no links, broken or not
        if (found is { BrokenLinks.Count: 0 } && found.Findings.FirstOrDefault(f => f is { Severity: "ERROR", Check: "read" }) is { } unread)
            throw new EditRefusedException($"{SafeText.OneLine(name)} can't be read in full, so its broken list entries aren't known: {unread.Text}", $"Make the record it names right first, or leave out {FormListFix.Option}.");
        // the new records first: every other edit is made in the plugin that has them
        using var made = plan.NewRecords.Count == 0 ? null : NewRecord.Make(bytes, readFrom, plan.NewRecords, find, StyleOf, dirs);
        // --set-light and the header's texts are for the new file: with --as-overrides that is the plugin of overrides
        var result = PluginEdit.Apply(made?.Bytes ?? bytes, name, StyleOf, overrides ? new() { Bulk = plan.Bulk } : plan, made?.Path ?? readFrom, find, dirs, found?.BrokenLinks ?? broken);
        if (made != null)
        {
            made.Others = result.Changes;
            result = result with { New = made, Changes = [.. made.Changes, .. result.Changes] };
        }
        if (preview && overrides && HeaderEdit.OfNewPlugin(plan) is var texts)
        {
            // the plugin of overrides is a full one until --set-light or --set-medium (AsOverrides)
            EditChange[] type = plan.NewStyle is { } now ? [FormIdChange.ChangeFromFull(now)] : [];
            result = result with { Header = texts, Changes = [.. texts.Changes, .. type, .. result.Changes],
                TypeWarning = plan.SetMedium ? FormIdChange.TypeWarning(outName == "" ? "the new plugin" : SafeText.OneLine(outName), Style.Full, Style.Medium) : null };
            if (outName != "") CopyRecords.Refuse(name, [.. RawHeader.Read(readFrom)!.Masters], outName, MasterFinder([.. dirs, Path.GetDirectoryName(readFrom)!]), newPlugin: true);
        }
        // a plugin of overrides takes no texts or archives from the input's name
        if (preview) return new() { Input = inFull, Out = outFull, Edit = result, Preview = true, Warnings = outFull == "" || overrides ? [] : NameWarnings(readFrom, outName) };
        if (overrides) return AsOverrides(inFull, outFull, plan, result, dataDir, [.. mastersDirs, Path.GetDirectoryName(readFrom)!], dataIsOwnFolder);

        // the input's side of gap and check first: if they can't run, nothing is written
        GapCheck.Result gapIn;
        try { gapIn = GapCheck.Check(readFrom, dirs); }
        catch (GapCheck.MasterNotFoundException e)
        {
            throw new EditRefusedException($"The proof can't run: {e.Message}.", "Give the folder that holds it with --masters-dir, or --data for the game's Data folder.");
        }
        var checkIn = found != null ? ErrorsOf(found) : CheckErrors(readFrom, dataDir, masterOnly, dataIsOwnFolder, outName);

        var written = CorruptForTest?.Invoke((byte[])result.Output.Clone()) ?? result.Output;
        var outcome = new EditOutcome { Input = inFull, Out = outFull, Edit = result, Warnings = NameWarnings(readFrom, outName) };
        foreach (var nw in outcome.AllWarnings) Log.Write($"edit: WARNING: {nw}");
        // 0.28.0: the temporary file has --out's name, so gap and check prove the file under the name it is kept as
        var tmp = PluginEdit.WriteTemp(outFull, outName, written);
        try
        {
            // the diff compares fields through Mutagen, which names own records by the file name, so it reads a second
            // temporary copy under the input's name (its own new folder), deleted as soon as the diff is done
            outcome.Proof.Add(Guard("diff", () =>
            {
                var allow = DiffAllowance.ForEdit(plan, result, StyleOf);
                ProofResult Diff(string file)
                {
                    var diff = DiffProof(readFrom, file, allow, find);
                    if (diff.Passed && (result.Names != null || result.Persistent != null || result.Partial != null || result.Import != null))
                    {
                        using var game = DataFolder.MastersFor(pluginDir, masterOnly);
                        if ((result.Names?.Problem(file, game) ?? result.Persistent?.Problem(file, result.Texts, game) ?? result.Partial?.Problem(file, game) ?? result.Import?.Problem(file, game, StyleOf)) is { } other) return new("diff", false, other);
                    }
                    // with no other changed record the diff proof doesn't ask Bulk, so it is asked here
                    if (diff.Passed && made != null && (made.Problem(file, result.Bulk?.ChangedKeys.ToHashSet() ?? []) ?? result.Bulk?.Problem(file)) is { } odd) return new("diff", false, odd);
                    return diff.Passed && result.Masters is { Moves: true } m && CopyProof.Renumbered(m, file, x => RawHeader.Read(find(x)!)!.Style, result.Texts) is { } wrong ? new("diff", false, wrong) : diff;
                }
                if (outName.Equals(name, PathCase)) return Diff(tmp);
                var asInput = PluginEdit.WriteTemp(outFull, name, written);
                try { return Diff(asInput); }
                finally { PluginEdit.DeleteTemp(asInput); }
            }));
            outcome.Proof.Add(Guard("gap", () => GapProof(() => gapIn, tmp, dirs, name, outName, result.Remap, result.Lists is { } lists ? w => lists.Intended(w, gapIn.Warnings) : result.Bulk is { } bulk ? w => bulk.Intended(w, [.. gapIn.Errors, .. gapIn.Warnings]) : result.Masters is { } moved ? moved.Intended : null, newNames: result.NewNames, compareWith: result.Masters?.Masters)));
            outcome.Proof.Add(Guard("check", () => CheckProof(() => checkIn, tmp, dataDir, dataIsOwnFolder, masterOnly, name, outName, result.Remap, newNames: result.NewNames)));
            foreach (var p in outcome.Proof) Log.Write($"edit: proof {p.Name}: {(p.Passed ? "passed" : "FAILED")}: {p.Reason}");
            if (outcome.Failed == null)
            {
                File.Move(tmp, outFull, overwrite: false);
                outcome.Kept = true;
                Log.Write($"edit: kept {outFull}");
            }
        }
        finally
        {
            PluginEdit.DeleteTemp(tmp);   // after a move only the empty folder is left
        }
        return outcome;
    }

    /// <summary>--as-overrides: copies the records that change into a plugin of their own, as `copy` does, and makes the edit in that one.</summary>
    /// <param name="found">the edit as made in the whole plugin, which says what changes</param>
    static EditOutcome AsOverrides(string inFull, string outFull, EditPlan plan, EditResult found, string dataDir, IReadOnlyList<string> mastersDirs, bool dataIsOwnFolder)
    {
        var keys = found.Bulk!.ChangedKeys.ToList();
        var work = WorkFolders.New("edit");
        try
        {
            var copy = Path.Combine(work, Path.GetFileName(outFull));
            var needs = found.Bulk.Needs.DistinctBy(n => n.File, StringComparer.OrdinalIgnoreCase).ToDictionary(n => n.File, n => $"{n.Option} names a record of it", StringComparer.OrdinalIgnoreCase);
            needs.TryAdd(Path.GetFileName(inFull), $"{BulkEdit.Overrides} changes its records");   // also when they are all overrides, so that the new plugin loads after it
            var made = CopyRecords.Run(inFull, copy, keys.Select(k => k.ToString()).ToList(), false, null, null, dataDir, mastersDirs, dataIsOwnFolder, needs);
            if (made.LeftOut.Count > 0 || !made.Kept)
                throw new EditRefusedException(made.LeftOut.Count > 0 ? $"{made.LeftOut[0].Record.Shown} can't be copied into a plugin of overrides: {made.LeftOut[0].Why}."
                    : $"The records can't be copied into a plugin of overrides: the {made.Failed?.Name} proof of the copy failed ({made.Failed?.Reason}).", $"Leave out {BulkEdit.Overrides} to change the records in a new copy of the whole plugin.");
            var its = Run(copy, outFull, new EditPlan { SetLight = plan.SetLight, SetMedium = plan.SetMedium, Author = plan.Author, Description = plan.Description, Bulk = new() { Type = plan.Bulk!.Type, Changes = plan.Bulk.Table == null ? found.Bulk.ByFormKey : [], Cells = found.Bulk.Table, Only = keys } }, dataDir, mastersDirs, dataIsOwnFolder);
            // the first edit names the records and the values as the plugin has them
            var outcome = new EditOutcome
            {
                Input = inFull, Out = outFull, Edit = its.Edit with { Changes = [.. its.Edit.Changes.Where(c => c.Bulk == null), .. found.Changes], Bulk = found.Bulk }, Kept = its.Kept, Warnings = its.Warnings,
                Overrides = (made.Copied.Count, made.Masters.Select(m => m.Name).ToList(), made.Texts == null ? null : its.Kept ? TextsKept(outFull, found.Bulk.Typed, MasterFinder(MasterDirs(outFull, mastersDirs, dataIsOwnFolder ? dataDir : DataFolder.Plugins(dataDir)))) : 0),
            };
            outcome.Proof.AddRange(its.Proof);
            return outcome;
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    /// <summary>How many of the input's texts a plugin of overrides holds: all but the empty ones and those that were typed.</summary>
    static int TextsKept(string path, IEnumerable<(FormKey Key, string Text)> typed, Func<string, string?> find)
    {
        var h = RawHeader.Read(path)!;
        var ids = new IdMap(Path.GetFileName(path), h.Style, h.Masters.Select(m => (m, find(m) is { } p ? RawHeader.Read(p)?.Style ?? Style.Full : Style.Full)));
        // another field of the record can hold the text that was typed for one
        var left = typed.Select(t => (t.Key, TextPlaces.Decode(TextImport.Stored(t.Text, out _)))).ToList();
        return TextPlaces.Held(File.ReadAllBytes(path), ids).Count(t => t.Data.Length > 1 && !left.Remove((t.Key, TextPlaces.Decode(t.Data))));
    }

    internal static ProofResult Guard(string name, Func<ProofResult> run)
    {
        try { return run(); }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            return new(name, false, $"the {name} proof couldn't run ({e.GetType().Name}: {SafeText.OneLine(e.Message)})");
        }
    }

    /// <summary>What Mutagen calls the field of a target. A field of --import-text can be in more than one part of a record.</summary>
    static IEnumerable<string> MutagenNames(TextTarget t) => t.Members ?? [MutagenName(t)];
    internal static string MutagenName(TextTarget t) => t.Field switch { "EDID" => "EditorID", "NAM1" => "Responses", "TIFL" => "TopicInfoList", "TIFC" => "TIFC",
        "FULL" => t.Sig switch { "REFR" => "MapMarker", "GBFM" or "PNDT" or "STDT" => "Components", _ => "Name" }, _ => "Description" };

    static string Shown(RecKey k, RecInfo r, string self) =>
        $"{r.Sig} {(r.EditorId is { Length: > 0 } e ? SafeText.OneLine(e) + " " : "")}[{k.Local:X6}:{(k.Own ? self : k.File)}]";

    /// <summary>diff: the header changes only as the allowance says, no record is added or renumbered, the records
    /// removed are exactly the allowance's (each re-proved from the input's bytes), and the only records whose fields
    /// change are the --set-text targets, the renamed ones and those with a restored name, in that one field. Records whose bytes change but whose fields are all equal
    /// (noise) are allowed only with a removed master (its renumbering), and for a --set-text target.</summary>
    internal static ProofResult DiffProof(string inFull, string tmp, DiffAllowance allow, Func<string, string?> find)
    {
        RawHeader? Header(string m) => find(m) is { } p ? RawHeader.Read(p) : null;
        var self = Path.GetFileName(inFull);
        var oldIx = RecordIndex.Build(inFull, Header, out var e1) ?? throw new InvalidDataException(e1);
        var newIx = RecordIndex.Build(tmp, Header, out var e2, allow.NewKeys);
        if (newIx == null) return new("diff", false, $"the new file can't be read back: {e2}");
        var d = PluginDiff.Compare(oldIx, newIx);
        DiffFields.Apply(d, self, allow.Masked, allow.MaskedOld, find);
        var word = allow.Word;

        foreach (var h in d.Header)
        {
            bool ok = allow.NewType == h.Text
                || allow.MasterFlag != null && h.Text.StartsWith("flags: ", StringComparison.Ordinal)   // which flags, below
                || allow.MastersRemoved.Any(m => h.Text.Equals("master removed: " + m, StringComparison.OrdinalIgnoreCase))
                || allow.MastersAdded.Any(m => h.Text.Equals("master added: " + m, StringComparison.OrdinalIgnoreCase))
                || allow.MasterOrder != null && h.Text.StartsWith("masters reordered: ", StringComparison.Ordinal)
                || allow.HeaderCounts && !h.Real && (h.Text.StartsWith("HEDR record count: ", StringComparison.Ordinal) || h.Text.StartsWith("HEDR next object ID: ", StringComparison.Ordinal));
            if (!ok) return new("diff", false, $"the header changed in a way the {word}s don't make: {h.Text}");
        }
        if (allow.NewType is { } type && !d.Header.Any(h => h.Text == type)) return new("diff", false, type == FormIdChange.TypeChange(Style.Light) ? "the light flag isn't set in the new file" : $"the new file's type isn't the one asked for ({type})");
        if (allow.MasterFlag is { } esm && (newIx.Header.Flags & ~(Flags.Light | Flags.Medium)) != ((esm ? oldIx.Header.Flags | Flags.Master : oldIx.Header.Flags & ~Flags.Master) & ~(Flags.Light | Flags.Medium)))
            return new("diff", false, $"the new file's header flags are {newIx.Header.Flags:X8}, and the input's {oldIx.Header.Flags:X8}: that isn't just the master flag {(esm ? "set" : "cleared")}");
        foreach (var m in allow.MastersRemoved)
            if (!d.Header.Any(h => h.Text.Equals("master removed: " + m, StringComparison.OrdinalIgnoreCase))) return new("diff", false, $"{m} is still a master of the new file");
        foreach (var m in allow.MastersAdded)
            if (!newIx.Header.Masters.Contains(m, StringComparer.OrdinalIgnoreCase)) return new("diff", false, $"{m} isn't a master of the new file");
        if (allow.MasterOrder?.SequenceEqual(newIx.Header.Masters, StringComparer.OrdinalIgnoreCase) == false)
            return new("diff", false, $"the new file's masters are {string.Join(", ", newIx.Header.Masters.Select(SafeText.OneLine))}, not {string.Join(", ", allow.MasterOrder.Select(SafeText.OneLine))}");
        if (d.Removed.FirstOrDefault(r => !allow.Removed.ContainsKey(r.Key)) is { Rec.Sig: not null } gone)
            return new("diff", false, $"a record is gone from the new file{(allow.Removed.Count > 0 ? $" that no {word} removes" : "")}: {Shown(gone.Key, gone.Rec, self)}");
        var removedKeys = d.Removed.Select(r => r.Key).ToHashSet();
        if (allow.Removed.Keys.FirstOrDefault(k => !removedKeys.Contains(k)) is { File: not null } kept)
            return new("diff", false, newIx.Records.TryGetValue(kept, out var still)
                ? $"{Shown(kept, still, self)} was to be removed ({allow.Removed[kept]}) but is still in the new file"
                : $"{kept.Show(self)} was to be removed ({allow.Removed[kept]}) but the input doesn't hold it");
        int pastEnd = oldIx.PastEnd - allow.Removed.Keys.Count(k => k.File.StartsWith(RecordIndex.PastEndFile, StringComparison.Ordinal));
        if (newIx.PastEnd != pastEnd || newIx.Duplicates != oldIx.Duplicates || newIx.Unpackable != oldIx.Unpackable || newIx.Walked != oldIx.Walked - allow.Removed.Count + allow.Added.Count)
            return new("diff", false, $"the new file's records don't line up with the input's ({newIx.Walked} records walked, {oldIx.Walked} in the input{(allow.Removed.Count > 0 ? $" less {allow.Removed.Count} removed" : "")}{(allow.Added.Count > 0 ? $" and {allow.Added.Count} added" : "")}; past the master list {newIx.PastEnd} and {pastEnd}; duplicates {newIx.Duplicates} and {oldIx.Duplicates}; compressed records that don't unpack {newIx.Unpackable} and {oldIx.Unpackable})");
        if (d.Added.FirstOrDefault(r => !allow.Added.Contains(r.Key)) is { Rec.Sig: not null } extra) return new("diff", false, $"the new file has a record the input doesn't: {Shown(extra.Key, extra.Rec, self)}");
        if (d.Added.Count != allow.Added.Count) return new("diff", false, $"{d.Added.Count} records were added, not {allow.Added.Count}");
        if (d.Renumbered.Count > 0) return new("diff", false, $"a record has a new FormID: {Shown(d.Renumbered[0].OldKey, d.Renumbered[0].Old, self)} -> {d.Renumbered[0].NewKey.Local:X6}");
        if (d.FieldsNote != null) return new("diff", false, $"the fields couldn't be compared: {d.FieldsNote}");
        if (allow.Removed.Count > 0 && allow.Reprove?.Invoke(allow.Removed) is { } rp) return new("diff", false, rp);

        var targets = allow.Texts.GroupBy(t => newIx.KeyOf(t.OutFormId, out _)).ToDictionary(g => g.Key, g => g.ToList());
        var oldBytes = File.ReadAllBytes(inFull);
        var newBytes = File.ReadAllBytes(tmp);
        if (HeaderFieldProblem(oldBytes, oldIx, newBytes, newIx, allow) is { } hp) return new("diff", false, hp);
        if (HiddenProblem(oldBytes, oldIx, newBytes, newIx, allow, targets, find, out var hidden, out var whole) is { } vp) return new("diff", false, vp);
        var seen = new HashSet<RecKey>();
        var seenChanged = new HashSet<RecKey>();
        foreach (var c in d.Changed.Concat(d.Noise))
        {
            var isNoise = d.Noise.Contains(c);
            if (allow.Changed.ContainsKey(c.Key)) { seenChanged.Add(c.Key); continue; }   // re-proved below
            if (whole.Contains(c.Key)) continue;   // compared byte for byte in the files above
            if (hidden.Contains(c.Key))   // those fields were compared in the files above; a new text or name is looked at below
            {
                if (c.NotCompared != null) return new("diff", false, $"{Shown(c.Key, c.New, self)}: {c.NotCompared}");
                if (c.Fields.FirstOrDefault(f => !ReadRaw.Contains(f) && targets.GetValueOrDefault(c.Key)?.Any(t => MutagenName(t) == f) != true) is { } wrong)
                    return new("diff", false, $"{Shown(c.Key, c.New, self)} changed in {Misread.NameOf(c.Old.Sig, wrong)}, and no {word} touches it");
                continue;
            }
            if (targets.TryGetValue(c.Key, out var t))
            {
                seen.Add(c.Key);
                if (c.NotCompared != null) return new("diff", false, $"{Shown(c.Key, c.New, self)}: {c.NotCompared}");
                var allowed = t.SelectMany(MutagenNames).ToList();
                if (c.Fields.FirstOrDefault(f => !allowed.Contains(f)) is { } other)
                    return new("diff", false, $"{Shown(c.Key, c.New, self)} changed in {Misread.NameOf(c.Old.Sig, other)}, not only its {(allowed is ["EditorID"] ? "EditorID" : allowed.Contains("TIFC") ? "list of lines" : "text")}");
                if (RawTextProblem(oldBytes, c.Old, newBytes, c.New, t, allow.Renumbering) is { } why)
                    return new("diff", false, $"{Shown(c.Key, c.New, self)}: {why}");
                continue;
            }
            // the renumbering: bytes differ, every field equal. Mutagen takes the rank -1 of an item's owner for a record of the plugin, so a changed one reads the same
            if (isNoise && allow.Renumbering && !NoRankChanged(Fields(oldBytes, c.Old.Offset), Fields(newBytes, c.New.Offset))) continue;
            if (c.NotCompared != null) return new("diff", false, $"{Shown(c.Key, c.New, self)} changed and {c.NotCompared}");
            return new("diff", false, isNoise
                ? $"{Shown(c.Key, c.New, self)} changed by bytes (its fields read the same), and no {word} touches it"
                : $"{Shown(c.Key, c.New, self)} changed in {string.Join(", ", c.FieldNames)}, and no {word} touches it");
        }
        // code review round 3: a --set-text target the diff saw no change in must already hold the new text (a new EditorID the same)
        foreach (var (key, t) in targets)
        {
            if (seen.Contains(key) || allow.TextsReproved.Contains(key)) continue;
            if (!newIx.Records.TryGetValue(key, out var n) || !oldIx.Records.TryGetValue(key, out var o))
                return new("diff", false, $"the {(t[0].Field == "EDID" ? "renamed record" : "--set-text target")} {t[0].Sig} {t[0].OutFormId:X8} isn't in the new file");
            if (RawTextProblem(oldBytes, o, newBytes, n, t, allow.Renumbering || allow.Changed.ContainsKey(key)) is { } why)
                return new("diff", false, $"{Shown(key, n, self)}: {why}");
        }
        if (allow.Changed.Keys.FirstOrDefault(k => !seenChanged.Contains(k)) is { File: not null } same)
            return new("diff", false, newIx.Records.TryGetValue(same, out var sr)
                ? $"{Shown(same, sr, self)} was to change ({allow.Changed[same]}) but reads the same as the input"
                : $"{same.Show(self)} was to change ({allow.Changed[same]}) but isn't in the new file");
        if (allow.Changed.Count > 0)
        {
            if (allow.ReproveChanged == null) return new("diff", false, $"{allow.Changed.Count} changed record(s) have no second reader to prove them");
            if (allow.ReproveChanged(allow.Changed, tmp, newIx) is { } rc) return new("diff", false, rc);
        }
        var counts = d.Total(true); var ovr = d.Total(false);
        return new("diff", true, $"only the intended changes: {d.Header.Count} header change{(d.Header.Count == 1 ? "" : "s")}, " +
                                 (allow.Removed.Count > 0 ? $"{allow.Removed.Count} record{(allow.Removed.Count == 1 ? "" : "s")} removed{(allow.Reprove != null ? " (each re-proved)" : "")}, " : "") +
                                 (allow.Added.Count > 0 ? $"{allow.Added.Count} record{(allow.Added.Count == 1 ? "" : "s")} added, " : "") +
                                 (allow.Changed.Count > 0 ? $"{allow.Changed.Count} record{(allow.Changed.Count == 1 ? "" : "s")} {allow.Changed.Values.First()} (each re-proved), " : "") +
                                 $"{d.Changed.Count} changed record{(d.Changed.Count == 1 ? "" : "s")}, {d.Noise.Count} renumbered without a change in meaning, " +
                                 $"{counts.Same + ovr.Same} the same");
    }

    /// <summary>Whether an item owner's -1 has become another number: it is never a link.</summary>
    internal static bool NoRankChanged(List<(string Type, byte[] Data)>? a, List<(string Type, byte[] Data)>? b) => a != null && b != null && a.Count == b.Count
        && a.Zip(b).Any(f => f.First.Type == "COED" && f.First.Data.Length >= 8 && f.Second.Data.Length >= 8 && LinkPlaces.U32(f.First.Data, 4) == uint.MaxValue && LinkPlaces.U32(f.Second.Data, 4) != uint.MaxValue);

    static List<(string Type, byte[] Data)>? Fields(byte[] file, long off)
    {
        var size = (int)BitConverter.ToUInt32(file, (int)off + 4);
        var body = file.AsSpan((int)off + 24, size).ToArray();
        if ((BitConverter.ToUInt32(file, (int)off + 8) & Flags.Compressed) != 0)
            body = Subrecords.Decompress(body, out _) ?? [];
        var f = Subrecords.Parse(body, out var why);
        return why == null ? f : null;
    }

    /// <summary>The fields with numbers that Mutagen reads wrongly (HiddenNumbers), as it names them: two right copies can differ in them to it.</summary>
    static readonly HashSet<string> ReadRaw = new(StringComparer.Ordinal) { "SnapLinks", "XNSE", "Responses" };

    /// <summary>A removed master moves the numbers in some fields that Mutagen reads wrongly (HiddenNumbers): a line's voice file number, snap links, a
    /// spline's references and an actor's links to its pack-in. So these records are compared in the files: each such number must be the new one, and nothing else but the numbers of links
    /// may differ. Mutagen then compares their other fields. In a record with another link that Mutagen doesn't list (DiffAllowance.HiddenLinks), LinkPlaces
    /// says again where the links are: each must have its new number, and every other byte must be the same.</summary>
    /// <param name="moved">the records with such a number</param>
    /// <param name="whole">the records compared byte for byte</param>
    static string? HiddenProblem(byte[] oldFile, RecordIndex oldIx, byte[] newFile, RecordIndex newIx, DiffAllowance allow, Dictionary<RecKey, List<TextTarget>> targets, Func<string, string?> find, out HashSet<RecKey> moved, out HashSet<RecKey> whole)
    {
        (moved, whole) = ([], []);
        if (allow.MastersRemoved.Count == 0) return null;
        // the plugin's own numbers come after the last master of their form, so its name ("" here) at the end of each list gives them, as in CopyProof.Renumbered
        var now = new IdMap("", newIx.Header.Style, newIx.Header.Masters.Select(m => (m, newIx.MasterStyles[m])).Concat(Enum.GetValues<Style>().Select(form => ("", form))));
        var recode = new IdRecode(oldIx.Ids, now, f => f == "" ? oldIx.Header.Style : oldIx.MasterStyles[f]);
        uint Voice(uint number) => CopyProof.VoiceIn(newIx.Ids, number, oldIx.Ids);
        bool Moves(string sig, string field, byte[] data) => HiddenNumbers.HasVoice(sig, field, data) ? LinkPlaces.U32(data, HiddenNumbers.VoiceAt) is var number && Voice(number) != number
            : HiddenNumbers.Links(sig, field, data)?.Any(at => recode.Moves(LinkPlaces.U32(data, at))) == true;
        string Line(RecKey key, RecInfo n) => $"{Shown(key, n, Path.GetFileName(oldIx.Path))}'s fields don't line up with the input's";
        // the lists of these two are links Mutagen gives as numbers or bytes (HiddenNumbers), so its own view of them rightly changes
        var lists = oldIx.Records.Where(r => r.Value.Sig is "LGDI" or "SFBK" && Fields(oldFile, r.Value.Offset)?.Any(f => Moves(r.Value.Sig, f.Type, f.Data)) == true).Select(r => r.Key);
        var named = allow.HiddenLinks.Union(lists).Where(k => !allow.Changed.ContainsKey(k) && oldIx.Records.ContainsKey(k)).ToDictionary(k => oldIx.Records[k].Offset);
        if (named.Count > 0)
        {
            var (_, masters, _, all) = PluginEdit.Layout(oldFile);
            var ids = new IdMap(Path.GetFileName(oldIx.Path), oldIx.Header.Style, masters.Select(m => (m, oldIx.MasterStyles[m])));   // the index has no name for the plugin
            foreach (var (offset, its) in LinksInDoubt.Ask(oldFile, oldIx.Path, ids, all, all.Where(r => named.ContainsKey(r.Offset)).ToList(), masters, find))
            {
                var (key, o) = (named[offset], oldIx.Records[named[offset]]);
                if (!newIx.Records.TryGetValue(key, out var n) || Fields(oldFile, offset) is not { } a || Fields(newFile, n.Offset) is not { } b || a.Count != b.Count) return Line(key, o);
                var seen = new Dictionary<string, int>();
                for (int i = 0; i < a.Count; i++)
                {
                    int nth = seen[a[i].Type] = seen.GetValueOrDefault(a[i].Type, -1) + 1;
                    if (targets.GetValueOrDefault(key)?.Any(t => t.Field == a[i].Type && t.Index == nth) == true) continue;
                    var due = a[i].Data.ToArray();
                    foreach (var p in its.Links.Where(p => p.Field == i && !recode.PastEnd(p.Number))) BitConverter.GetBytes(recode.Recode(p.Number) ?? p.Number).CopyTo(due, p.At);
                    if (HiddenNumbers.HasVoice(o.Sig, a[i].Type, due)) BitConverter.GetBytes(Voice(LinkPlaces.U32(due, HiddenNumbers.VoiceAt))).CopyTo(due, HiddenNumbers.VoiceAt);
                    if (a[i].Type != b[i].Type || !due.AsSpan().SequenceEqual(b[i].Data)) return $"{Shown(key, n, Path.GetFileName(oldIx.Path))}'s {SafeText.OneLine(a[i].Type)} field doesn't have just the new numbers of its links";
                }
                whole.Add(key);
            }
        }
        foreach (var (key, o) in oldIx.Records.Where(r => r.Value.Sig is "INFO" or "REFR" or "ACHR"))
        {
            if (whole.Contains(key) || !newIx.Records.TryGetValue(key, out var n) || Fields(oldFile, o.Offset) is not { } a) continue;
            if (allow.Changed.GetValueOrDefault(key) == "undeleted") continue;   // it has its master's fields now: CleanProof.RawUndeleteProblem
            if (!a.Any(f => Moves(o.Sig, f.Type, f.Data))) continue;
            moved.Add(key);
            if (Fields(newFile, n.Offset) is not { } b || a.Count != b.Count) return Line(key, n);
            var seen = new Dictionary<string, int>();
            for (int i = 0; i < a.Count; i++)
            {
                int nth = seen[a[i].Type] = seen.GetValueOrDefault(a[i].Type, -1) + 1;
                if (targets.GetValueOrDefault(key)?.Any(t => t.Field == a[i].Type && t.Index == nth) == true) continue;
                if (a[i].Type != b[i].Type || !CopyProof.OnlyRenumbered(o.Sig, a[i], b[i], recode, Voice)
                    || HiddenNumbers.Links(o.Sig, a[i].Type, a[i].Data)?.Any(at => recode.Recode(LinkPlaces.U32(a[i].Data, at)) is { } number && number != LinkPlaces.U32(b[i].Data, at) && !recode.PastEnd(LinkPlaces.U32(a[i].Data, at))) == true)
                    return $"{Shown(key, n, Path.GetFileName(oldIx.Path))}'s {SafeText.OneLine(a[i].Type)} field changed in more than the numbers of its links and voice files";
            }
        }
        return null;
    }

    /// <summary>The raw check of a --set-text target or a renamed record (the new text is never compared through Mutagen as a
    /// string, which reads it as Windows-1252): each named field holds exactly the bytes asked for, and every other field is the same
    /// (byte for byte, or with --drop-master the same type and size, the renumbering's change).</summary>
    static string? RawTextProblem(byte[] oldFile, RecInfo o, byte[] newFile, RecInfo n, List<TextTarget> targets, bool dropped)
    {
        var a = Fields(oldFile, o.Offset);
        var b = Fields(newFile, n.Offset);
        if (a == null || b == null) return "its fields can't be read";
        if (a.Count != b.Count) return $"it has {b.Count} fields, the input {a.Count}";
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Type != b[i].Type) return $"field {i + 1} is {b[i].Type}, the input's {a[i].Type}";
            int nth = seen[b[i].Type] = seen.GetValueOrDefault(b[i].Type, -1) + 1;
            if (targets.Find(x => x.Field == b[i].Type && x.Index == nth) is { } t)
            {
                if (!b[i].Data.AsSpan().SequenceEqual(t.Bytes)) return $"its {t.Field} doesn't hold the {(t.Field.StartsWith("TIF", StringComparison.Ordinal) ? "lines that stay" : "new text as written")}";
                continue;
            }
            if (a[i].Data.AsSpan().SequenceEqual(b[i].Data)) continue;
            if (dropped && a[i].Data.Length == b[i].Data.Length) continue;
            return $"its {b[i].Type} field (field {i + 1}) changed too";
        }
        return null;
    }

    /// <summary>The header's fields other than the master list (each MAST and the DATA after it) are the same: byte for
    /// byte, except ONAM, whose entries must name the same records (--drop-master renumbers them) (code review round 3).
    /// 0.34.0: an ONAM entry naming a record the allowance removes must be gone (an ONAM left empty goes as a whole), and
    /// with HeaderCounts HEDR's record count must be the new file's records plus groups, and its next object ID the same
    /// or raised (top byte kept).</summary>
    static string? HeaderFieldProblem(byte[] oldFile, RecordIndex oldIx, byte[] newFile, RecordIndex newIx, DiffAllowance allow)
    {
        static List<(string Type, byte[] Data)>? Fields(byte[] file)
        {
            var size = (int)BitConverter.ToUInt32(file, 4);
            if (24 + (long)size > file.Length) return null;
            var all = Subrecords.Parse(file.AsSpan(24, size).ToArray(), out var why);
            if (why != null) return null;
            var list = new List<(string Type, byte[] Data)>();
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Type == "MAST") { if (i + 1 < all.Count && all[i + 1].Type == "DATA") i++; continue; }
                list.Add(all[i]);
            }
            return list;
        }
        var a = Fields(oldFile);
        var b = Fields(newFile);
        if (a == null || b == null) return "the header's fields can't be read";
        foreach (var (type, due) in allow.HeaderTexts)
        {
            var has = b.Where(f => f.Type == type).ToList();
            if (due == null ? has.Count > 0 : has is not [var one] || !one.Data.AsSpan().SequenceEqual(due)) return $"the header's {type} field isn't the one asked for";
            a.RemoveAll(f => f.Type == type);
            b.RemoveAll(f => f.Type == type);
        }
        // the input's ONAM as it should read once the removed records are gone
        if (allow.Removed.Count > 0 || allow.OnamRemoved.Count > 0)
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i].Type != "ONAM") continue;
                var d = a[i].Data;
                var kept = new MemoryStream(d.Length);
                for (int j = 0; j + 4 <= d.Length; j += 4)
                    if (oldIx.KeyOf(BitConverter.ToUInt32(d, j), out _) is var k && !allow.Removed.ContainsKey(k) && !allow.OnamRemoved.Contains(k)) kept.Write(d, j, 4);
                if (d.Length % 4 != 0) kept.Write(d, d.Length - d.Length % 4, d.Length % 4);
                if (kept.Length == d.Length) continue;
                if (kept.Length == 0) { a.RemoveAt(i); i--; }
                else a[i] = ("ONAM", kept.ToArray());
            }
        // and its lists of scenes and topics: a record type, then FormIDs
        if (allow.Removed.Count > 0)
            for (int i = a.Count - 1; i >= 0; i--)
            {
                if (a[i].Type != "TNAM" || a[i].Data.Length < 8 || a[i].Data.Length % 4 != 0) continue;
                var words = a[i].Data.Chunk(4).ToList();
                var left = words.Where((w, n) => n == 0 || !allow.Removed.ContainsKey(oldIx.KeyOf(BitConverter.ToUInt32(w), out _))).ToList();
                if (left.Count == 1) a.RemoveAt(i);
                else if (left.Count < words.Count) a[i] = ("TNAM", left.SelectMany(w => w).ToArray());
            }
        // 0.34.0: the new file's ONAM with the entries the allowance adds left out (each must be there once); an ONAM
        // that held only those was made by the fix and is left out as a whole
        if (allow.OnamAdded.Count > 0)
        {
            int bi = b.FindIndex(f => f.Type == "ONAM");
            if (bi < 0) return $"the header has no ONAM, but the {allow.Word}s add {allow.OnamAdded.Count} entr{(allow.OnamAdded.Count == 1 ? "y" : "ies")} to it";
            var d = b[bi].Data;
            var kept = new MemoryStream(d.Length);
            var listed = new HashSet<RecKey>();
            for (int j = 0; j + 4 <= d.Length; j += 4)
            {
                var k = newIx.KeyOf(BitConverter.ToUInt32(d, j), out _);
                if (!allow.OnamAdded.Contains(k)) { kept.Write(d, j, 4); continue; }
                if (!listed.Add(k)) return $"the header's ONAM lists {k.Show("the plugin")} twice";
            }
            if (allow.OnamAdded.FirstOrDefault(k => !listed.Contains(k)) is { File: not null } miss)
                return $"the header's ONAM lacks {miss.Show("the plugin")}, which the {allow.Word}s add";
            if (d.Length % 4 != 0) kept.Write(d, d.Length - d.Length % 4, d.Length % 4);
            if (kept.Length == 0 && !a.Any(f => f.Type == "ONAM")) b.RemoveAt(bi);
            else b[bi] = ("ONAM", kept.ToArray());
        }
        if (a.Count != b.Count) return $"the header has {b.Count} fields besides the masters, the input's {a.Count}{(allow.Removed.Count > 0 ? " once the ONAM and TNAM entries of removed records are left out" : "")}";
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Type != b[i].Type) return $"header field {i + 1} is {b[i].Type}, the input's {a[i].Type}";
            if (a[i].Type == "HEDR" && allow.HeaderCounts && a[i].Data.Length == 12 && b[i].Data.Length == 12)
            {
                if (!a[i].Data.AsSpan(0, 4).SequenceEqual(b[i].Data.AsSpan(0, 4))) return "the header's HEDR version changed";
                uint count = BitConverter.ToUInt32(b[i].Data, 4), items = (uint)Clean.CountItems(newFile, 24 + BitConverter.ToUInt32(newFile, 4));
                if (count != items && !(allow.CountKept && count == BitConverter.ToUInt32(a[i].Data, 4) && items == Clean.CountItems(oldFile, 24 + BitConverter.ToUInt32(oldFile, 4)))) return $"the header's HEDR record count is {count}, but the new file holds {items} records and groups";
                uint on = BitConverter.ToUInt32(a[i].Data, 8), nn = BitConverter.ToUInt32(b[i].Data, 8);
                if (allow.NextId is { } next)
                {
                    if (nn != next) return $"the header's HEDR next object ID is {nn:X8}, not {next:X8}, the one after the plugin's last record";
                    continue;
                }
                if (nn != on && ((nn & 0xFF000000) != (on & 0xFF000000) || (nn & 0xFFFFFF) <= (on & 0xFFFFFF)))
                    return $"the header's HEDR next object ID went from {on:X8} to {nn:X8}, which isn't a raise";
                continue;
            }
            if (a[i].Type == "INCC" && allow.Added.Count > 0) continue;
            if (a[i].Type == "INCC" && allow.InteriorsRemoved)
            {
                using var f = new RawFile(newFile, "the new file");
                var cells = Clean.Interiors(f);
                if (!b[i].Data.AsSpan().SequenceEqual(BitConverter.GetBytes((uint)cells))) return $"the header's INCC doesn't count the {cells} interior cells the new file holds";
                continue;
            }
            if (a[i].Type == "TNAM" && a[i].Data.Length == b[i].Data.Length)   // a record type, then FormIDs
            {
                for (int j = 0; j + 4 <= a[i].Data.Length; j += 4)
                    if (BitConverter.ToUInt32(a[i].Data, j) is var ov && BitConverter.ToUInt32(b[i].Data, j) is var nv && (j == 0 ? ov != nv : oldIx.KeyOf(ov, out _) != newIx.KeyOf(nv, out _)))
                        return $"the header's TNAM names other records in the new file ({ov:X8} -> {nv:X8})";
                continue;
            }
            if (a[i].Type == "ONAM")
            {
                if (a[i].Data.Length != b[i].Data.Length) return "the header's ONAM list has a different length";
                if (allow.MasterOrder != null || allow.OnamRebuilt)   // a sorted list is sorted again by the new numbers
                {
                    static IEnumerable<RecKey> Named(byte[] d, RecordIndex ix) => Enumerable.Range(0, d.Length / 4).Select(j => ix.KeyOf(BitConverter.ToUInt32(d, j * 4), out _)).OrderBy(k => k.File, StringComparer.Ordinal).ThenBy(k => k.Local);
                    if (!Named(a[i].Data, oldIx).SequenceEqual(Named(b[i].Data, newIx))) return "the header's ONAM names other records in the new file";
                    continue;
                }
                for (int j = 0; j + 4 <= a[i].Data.Length; j += 4)
                {
                    var ov = BitConverter.ToUInt32(a[i].Data, j);
                    var nv = BitConverter.ToUInt32(b[i].Data, j);
                    if (oldIx.KeyOf(ov, out _) != newIx.KeyOf(nv, out _))
                        return $"ONAM entry {j / 4 + 1} names another record in the new file ({ov:X8} -> {nv:X8})";
                }
                continue;
            }
            if (!a[i].Data.AsSpan().SequenceEqual(b[i].Data)) return $"the header's {a[i].Type} field changed";
        }
        return null;
    }

    static readonly Regex Hex8 = new(@"\b[0-9A-Fa-f]{8}\b", RegexOptions.CultureInvariant);
    static readonly Regex MasterCount = new(@"\(\d+ (full|medium|light) masters\)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    // check's structure messages read "at 0x<file offset>:", and an edit moves the offsets (code review round 4)
    static readonly Regex Offset = new(@"\bat 0x[0-9A-Fa-f]+\b", RegexOptions.CultureInvariant);

    /// <summary>A message with the plugin's name taken out and, with --drop-master, the input's stored FormIDs written
    /// as the output stores them, so a message that names the same thing matches.</summary>
    public static string Normal(string msg, string name, Func<uint, uint>? remap) => Normal(msg, [name], remap);   // public for the tests

    /// <summary>Normal with several plugin names taken out, the longest first (the input's and --out's names on both
    /// sides, so a master whose name ends in one of them reads the same on both sides; 0.28.0 code review round 1).</summary>
    public static string Normal(string msg, IEnumerable<string> names, Func<uint, uint>? remap)
    {
        var s = msg;
        foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length))
            s = s.Replace(name, "<plugin>", StringComparison.OrdinalIgnoreCase);
        s = Offset.Replace(s, "at 0x<offset>");
        if (remap != null) s = Hex8.Replace(s, m => remap(Convert.ToUInt32(m.Value, 16)).ToString("X8"));
        // --drop-master: check's "(5 full masters)" reads "(4 full masters)" in the output (code review round 3)
        s = MasterCount.Replace(s, m => $"(N {m.Groups[1].Value} masters)");
        return s.ToUpperInvariant();
    }

    /// <summary>Whether a proof message of the output (the file under outName) is one the input (under name) had
    /// already, as Normal writes them (public for the tests).</summary>
    /// <param name="newNames">(edit --rename-editorids) a message with the new EditorIDs in it</param>
    public static Func<string, bool> KnownIn(IReadOnlyList<string> before, string name, string outName, Func<uint, uint>? remap, Func<string, string>? newNames = null)
    {
        string[] names = [name, outName];
        if (newNames != null) before = [.. before, .. before.Select(newNames)];
        var known = before.Select(e => Normal(e, names, null)).Concat(before.Select(e => Normal(e, names, remap))).ToHashSet(StringComparer.Ordinal);
        return after => known.Contains(Normal(after, names, null));
    }

    /// <summary>0.29.0 (PMTW6 row 17): what --out's new name loses. The game finds a localized plugin's text in
    /// Strings\&lt;name&gt;_&lt;language&gt;.STRINGS (and .DLSTRINGS, .ILSTRINGS) and loads a plugin's "&lt;name&gt; - *.ba2"
    /// archives by the plugin's name, so a new name without the same files shows no text or loses the archives. A
    /// warning, not a refusal: the new file is right, and the modder can rename it back or copy the files under the new
    /// name. No warning when --out keeps the input's name (another folder, or only another extension).</summary>
    public static List<string> NameWarnings(string inFull, string outName)
    {
        var warnings = new List<string>();
        var stem = Path.GetFileNameWithoutExtension(inFull);
        var outStem = Path.GetFileNameWithoutExtension(outName);
        if (stem.Equals(outStem, PathCase)) return warnings;
        string s = SafeText.OneLine(stem), o = SafeText.OneLine(outStem), oName = SafeText.OneLine(outName);
        if (RawHeader.Read(inFull) is { } head && (head.Flags & Flags.Localized) != 0)
            warnings.Add($"{SafeText.OneLine(Path.GetFileName(inFull))} is localized: the game finds its text in Strings\\{s}_<language>.STRINGS, .DLSTRINGS and .ILSTRINGS by the plugin's name, so {oName} shows no names or lines until you copy those files as Strings\\{o}_<language>.* (or give the new file the original's name).");
        var archives = new List<string>();
        try
        {
            if (DataFolder.AssetDirOf(inFull) is { } dir)   // 0.33.0: a mirror copy's archives are in its Data folder
                archives = Directory.EnumerateFiles(dir, "*.ba2")
                    .Select(Path.GetFileName).OfType<string>()
                    .Where(f => f.StartsWith(stem + " - ", PathCase))
                    .Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"edit: the archives beside the input can't be listed ({e.GetType().Name}: {e.Message})");
        }
        if (archives.Count > 0)
        {
            var shown = string.Join(", ", archives.Take(3).Select(SafeText.OneLine)) + (archives.Count > 3 ? $" and {archives.Count - 3} more" : "");
            warnings.Add($"{shown} beside the plugin load{(archives.Count == 1 ? "s" : "")} only with a plugin named {SafeText.OneLine(Path.GetFileName(inFull))}, so {oName} loads without {(archives.Count == 1 ? "it" : "them")} until you rename {(archives.Count == 1 ? "it" : "them")} to \"{o} - ...\" (or give the new file the original's name).");
        }
        return warnings;
    }

    /// <summary>The 0.28.0 refusals of --out's file name, before anything is written: a name that is one of the
    /// output's own masters, an .esl name for an output that isn't light (the game loads every .esl as light), and a
    /// name that isn't .esl for an .esl input that is light only by its extension.</summary>
    static void CheckOutName(string inFull, string outName, EditPlan plan)
    {
        if (RawHeader.Read(inFull) is not { } head) return;   // not a plugin: Apply refuses it with its own message
        var masters = head.Masters.Where(m => plan.DropMaster == null || !m.Equals(plan.DropMaster, PathCase)).Concat(plan.AddMasters);
        if (masters.Any(m => m.Equals(outName, PathCase)))
            throw new EditRefusedException($"--out {SafeText.OneLine(outName)} is the name of one of the new file's masters, and a plugin can't be its own master.",
                "Give --out another file name, for example MyMod-fixed.esm.");
        // the game loads an .esl as light with or without the flag (0.28.0 code review round 1)
        bool eslIn = Path.GetExtension(inFull).Equals(".esl", PathCase), eslOut = Path.GetExtension(outName).Equals(".esl", PathCase);
        if (eslOut && plan.NewStyle is { } type && type != Style.Light)
            throw new EditRefusedException($"--out {SafeText.OneLine(outName)} ends in .esl, which the game always loads as a light plugin, so the new file can't be a {FormIdChange.Named(type)} one.", "Give --out a name that ends in .esm.");
        // a medium plugin can't take --set-light (Apply refuses it), so only a full one is advised to (round 5)
        bool medium = head.Style == Style.Medium;
        if (eslIn && !eslOut && head.Style != Style.Light && !plan.SetLight)
            throw new EditRefusedException($"{SafeText.OneLine(Path.GetFileName(inFull))} {(medium ? "is a medium plugin" : "has no light flag")}, but its .esl name makes the game load it as a light plugin; --out {SafeText.OneLine(outName)} would make the new file a {(medium ? "medium" : "full")} plugin, so plugins that use it would point at the wrong records.",
                medium ? "Keep the .esl extension for --out." : "Add --set-light to set the flag, or keep the .esl extension for --out.");
        if (eslOut && !eslIn && head.Style != Style.Light && !plan.SetLight)
            throw new EditRefusedException($"--out {SafeText.OneLine(outName)} ends in .esl, which the game always loads as a light plugin, but the new file is a {head.Style.ToString().ToLowerInvariant()} plugin, so its own FormIDs would point at the wrong records.",
                medium ? "Keep the input's extension (.esm or .esp)." : "Add --set-light (if its own records fit in 000800 to 000FFF), or keep the input's extension (.esm or .esp).");
    }

    /// <summary>gap: no gap error or warning the input doesn't have. allowedWarning (clean, fix 2) names a new warning
    /// (edit: also the error for material swaps) that is an intended loss, and alsoKnown (copy --into) the messages of a second input. compareWith (edit with a changed master list): the
    /// input's masters, so that both files are held against the same copies.</summary>
    /// <param name="before">the input's messages, asked for only when the new file has one (copy: the input can be Starfield.esm, which takes minutes)</param>
    internal static ProofResult GapProof(Func<GapCheck.Result> before, string tmp, IReadOnlyList<string> dirs, string name, string outName, Func<uint, uint>? remap, Func<string, bool>? allowedWarning = null, Func<string, bool>? alsoKnown = null, Func<string, string>? newNames = null, IReadOnlyList<string>? compareWith = null, string allowedAs = "the fixes make on purpose")
    {
        var after = GapCheck.Check(tmp, dirs, compareWith);
        var known = new Lazy<Func<string, bool>>(() =>
        {
            var b = before();
            return KnownIn(b.Errors.Select(e => "E " + e).Concat(b.Warnings.Select(w => "W " + w)).ToList(), name, outName, remap, newNames);
        });
        int intended = 0;
        foreach (var (sev, m) in after.Errors.Select(e => ("E", e)).Concat(after.Warnings.Select(w => ("W", w))))
        {
            if (known.Value(sev + " " + m) || alsoKnown?.Invoke(sev + " " + m) == true) continue;
            if (allowedWarning?.Invoke(m) == true) { intended++; continue; }
            return new("gap", false, $"a new gap {(sev == "E" ? "error" : "warning")}: {SafeText.OneLine(m)}");
        }
        return new("gap", true, $"no new loss ({after.Errors.Count} error(s) and {after.Warnings.Count} warning(s), " +
                                (intended > 0 ? $"all in the input too but {intended} {allowedAs})" : "all in the input too)"));
    }

    /// <param name="outName">for an input: the new file's name. check passes over some faults in an official plugin, which it knows by its name, so
    /// when this name isn't official the input is read without that, or its old faults would count as new ones (0.42.0)</param>
    internal static List<string> CheckErrors(string plugin, string dataDir, List<string> mastersDirs, bool own, string? outName = null) => ErrorsOf(CheckRun(plugin, dataDir, mastersDirs, own, outName));

    static Result CheckRun(string plugin, string dataDir, List<string> mastersDirs, bool own, string? outName) =>
        Checker.Run(new Options { Plugin = plugin, DataDir = dataDir, DataIsOwnFolder = own, MastersDirs = mastersDirs, NoAssets = true, MaxPerCheck = int.MaxValue,
            OwnNameIsNotOfficial = outName != null && !Checker.IsOfficial(outName) });

    static List<string> ErrorsOf(Result r) => r.Findings.Where(f => f.Severity == "ERROR").Select(f => f.Check + ": " + f.Text).ToList();

    /// <param name="warned">the new errors that a WARNING of the run names</param>
    internal static ProofResult CheckProof(Func<List<string>> before, string tmp, string dataDir, bool own, List<string> mastersDirs, string name, string outName, Func<uint, uint>? remap, Func<string, bool>? alsoKnown = null, Func<string, string>? newNames = null, Func<string, bool>? warned = null)
    {
        var after = CheckErrors(tmp, dataDir, mastersDirs, own);
        var known = new Lazy<Func<string, bool>>(() => KnownIn(before(), name, outName, remap, newNames));
        int named = 0;
        foreach (var e in after)
        {
            if (known.Value(e)) continue;
            if (warned?.Invoke(e) == true) { named++; continue; }
            if (alsoKnown?.Invoke(e) != true) return new("check", false, $"a new check ERROR: {SafeText.OneLine(e)}");
        }
        return new("check", true, $"no new ERROR ({after.Count} in all, each in the input too{(named > 0 ? $" but {named} that a WARNING names" : "")})");
    }
}
