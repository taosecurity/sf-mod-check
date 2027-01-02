// `sf-mod-check copy` (0.37.0): records of one plugin (the donor) in a new plugin, as overrides or, with --as-new, as records of
// its own (new FormIDs and EditorIDs, and links between the copies follow them). With --into, the new plugin also holds
// all of another plugin (the target; CopyMerge.cs). PluginEdit.Rewrite goes over the
// donor and drops every record that isn't chosen, so the chosen ones come over as stored; LinkPlaces says where their links
// are, and only a link whose number differs in the new file is written. A record in a group comes with its parents (its cell,
// worldspace, topic or quest), because the group stands behind the parent. CopyProof.cs proves the file before it is kept.
// From a localized plugin, such as Starfield.esm, the copies hold their texts themselves, in English (OwnTexts.cs).
// Design: NOTES.md, "0.37.0", "Step 5, design of `copy`".
using System.Buffers.Binary;
using System.Text;
using BuildKit;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One record to copy. Shown: its type, EditorID and FormKey, for the messages.</summary>
/// <param name="parent">the cell, worldspace, topic or quest whose group holds it; null at the top level</param>
/// <param name="along">whether it is only here as the parent of a chosen record</param>
/// <param name="edid">its EditorID in the donor, null for none</param>
/// <param name="prefix">--as-new: what its new EditorID starts with; null for an override, which a parent brought along always is</param>
/// <param name="inTarget">whether the --into plugin holds the record</param>
sealed class CopiedRecord(FormKey key, RawRecord rec, string shown, CopiedRecord? parent, bool along, string? edid, string? prefix, bool inTarget)
{
    /// <summary>A parent that the --into plugin holds: that one stays, and this copy is never written.</summary>
    public bool Held => along && inTarget;
    /// <summary>A chosen override of a record that the --into plugin holds: with --overwrite the copy takes its place.</summary>
    public bool Replaces => !along && prefix == null && inTarget;
    /// <summary>--overwrite: the groups it is in, from the inside out, when it replaces a record.</summary>
    public List<(int Type, uint Label)> Groups { get; set; } = [];
    /// <summary>--overwrite: the fields that differ from the replaced version's, as `diff` names them; null when they can't be compared.</summary>
    public List<string>? Changes { get; set; }
    /// <summary>--overwrite: the --into plugin's records that belong to the replaced one and stay.</summary>
    public List<RawRecord> Staying { get; } = [];
    /// <summary>--overwrite: the --into plugin's records that name a part of the replaced one by a number that isn't right any more.</summary>
    public List<LostParts> Lost { get; } = [];
    public FormKey Key => key;
    public RawRecord Rec => rec;
    public string Shown => shown;
    public CopiedRecord? Parent => parent;
    public bool Along => along;
    public bool AsNew => prefix != null;
    public string? EditorId => edid;
    /// <summary>The EditorID of a copy that is a new record; null when it has none.</summary>
    public string? NewEditorId => AsNew && edid != null ? prefix + edid : null;
    /// <summary>The local ID of a copy that is a new record.</summary>
    public uint NewId { get; set; }
    /// <summary>Its links, by their numbers in the donor.</summary>
    public List<LinkPlaces.Place> Links { get; set; } = [];
    /// <summary>How many of them have another number in the new plugin and name the same record.</summary>
    public int Renumbered { get; set; }
    /// <summary>How many of them name the copy of the record they named.</summary>
    public int Followed { get; set; }
    /// <summary>Whether one of them is a link Mutagen doesn't know, so that its view of the two copies differs.</summary>
    public bool Unlisted { get; set; }
    /// <summary>A new topic: it lists only the lines that are copied with it, because the others stay under the original.</summary>
    public bool NewTopic => AsNew && rec.Sig == RecordRemoval.Topics;
}

/// <summary>What a run did.</summary>
sealed class CopyOutcome
{
    public required string Input { get; init; }
    public required string Out { get; init; }
    public List<CopiedRecord> Copied { get; set; } = [];
    /// <summary>--into: the plugin the copies go into, and the parents of copies it holds.</summary>
    public CopyTarget? Into { get; init; }
    public List<CopiedRecord> Held { get; set; } = [];
    /// <summary>--into: what the new file's other name loses (archives).</summary>
    public List<string> Warnings { get; init; } = [];
    /// <summary>--as-new: the lines whose dialogue group isn't copied into their new topic, with that group, and whether copying it too would keep it (CopiedGroups.cs).</summary>
    public Dictionary<CopiedRecord, (FormKey Group, bool Held)> Ungrouped { get; } = [];
    /// <summary>The chosen records that can't be written whole, and why.</summary>
    public List<(CopiedRecord Record, string Why)> LeftOut { get; } = [];
    /// <summary>The new plugin's masters, and why each is there (empty for one the --into plugin has).</summary>
    public List<(string Name, string Why)> Masters { get; set; } = [];
    public List<ProofResult> Proof { get; } = [];
    /// <summary>--as-new: the copies are new records.</summary>
    public bool AsNew { get; init; }
    /// <summary>From a localized plugin: the texts the copies hold; null for any other plugin.</summary>
    public OwnTexts? Texts { get; set; }
    /// <summary>How many they are.</summary>
    public int TextCount => Copied.Sum(r => Texts?.Count(r.Key) ?? 0);
    public bool Kept { get; set; }
    public ProofResult? Failed => Proof.FirstOrDefault(p => !p.Passed);
}

/// <summary>The numbers a new plugin gives records. A link in a new record to a record that is copied as new too names that copy;
/// an override's links stay as they are.</summary>
/// <param name="own">the new plugin's name</param>
/// <param name="numbers">the numbers its master list gives</param>
sealed class CopyNumbers(string own, Func<string, uint, uint?> numbers, IEnumerable<CopiedRecord> copied)
{
    readonly Dictionary<FormKey, CopiedRecord> copies = copied.Where(r => r.AsNew).ToDictionary(r => r.Key);

    CopiedRecord? CopyOf(string file, uint local) => copies.GetValueOrDefault(new FormKey(ModKey.FromFileName(file), local));
    /// <summary>The number of the copy itself.</summary>
    public uint Of(CopiedRecord r) => (r.AsNew ? numbers(own, r.NewId) : numbers(r.Key.ModKey.FileName, r.Key.ID))!.Value;
    /// <summary>The number a record of the new plugin stores for a link that names this record in the donor.</summary>
    public uint? Link(CopiedRecord from, string file, uint local) => Follows(from, file, local) ? Of(CopyOf(file, local)!) : numbers(file, local);
    /// <summary>The number of a place. A new line's voice files go into the new plugin's folder, so its voice file number names that plugin.</summary>
    public uint? At(CopiedRecord from, LinkPlaces.Place p) => !p.Voice ? Link(from, p.File, p.Local)
        : (from.AsNew ? Of(from) : p.File == "" ? p.Number : numbers(p.File, 0)) is { } formId ? HiddenNumbers.Voice(p.Number, formId) : null;
    public bool Follows(CopiedRecord from, string file, uint local) => from.AsNew && CopyOf(file, local) != null;
    /// <summary>The label of a record's group.</summary>
    public uint? Label(string file, uint local) => CopyOf(file, local) is { } copy ? Of(copy) : numbers(file, local);
}

static class CopyRecords
{
    /// <summary>Why a record can't be a new one; null when it can.</summary>
    static string? NotAsNew(CopiedRecord r) =>
        (r.Rec.Flags & FieldCompare.PartialFormFlag) != 0 ? "it is a partial form, which holds only the fields it changes, so it can't be a new record"
        : (r.Rec.Flags & Flags.Deleted) != 0 ? "it is deleted, so there is nothing to make a new record of"
        : r.Rec.Sig switch
        {
            "NAVM" => "a new navmesh needs its own entries in the game's navmesh map, which the Creation Kit makes",
            "WRLD" => "a new worldspace needs cells of its own, and copy can't make new exterior cells",
            "CELL" when r.Parent != null => "it is an exterior cell, and its place in the worldspace is taken by the cell itself",
            "GMST" => EditorIdRenamer.GameSetting,
            _ => null,
        };

    /// <summary>The number of the interior block (group type 2) or sub-block (type 3) a cell goes into: the last digit of its
    /// local ID in decimal, and the one before it.</summary>
    internal static uint BlockOf(uint local, int type) => type == 2 ? local % 10 : local / 10 % 10;

    /// <summary>The fields a worldspace is copied without: they index the objects and cells of the plugin that holds them.</summary>
    internal static IReadOnlySet<string>? LeftOutOf(string sig) => sig == "WRLD" ? PatchFields.NotCopied : null;

    /// <summary>Copies the named records into a new plugin at outPath, which stays only when every proof passes. Throws
    /// EditRefusedException for a refusal (nothing is written then).</summary>
    /// <param name="records">EditorIDs, FormKeys or console FormIDs</param>
    /// <param name="withChildren">also everything under a named cell, worldspace, quest or topic</param>
    /// <param name="prefix">--as-new: the copies are new records, whose EditorIDs start with this; null for overrides</param>
    /// <param name="into">--into: the plugin the new one starts from; null for an empty one</param>
    /// <param name="alsoNeeded">masters the new plugin must have besides those its records need, each with why (edit --as-overrides)</param>
    /// <param name="overwrite">--overwrite: a named record that the --into plugin holds is replaced there</param>
    /// <param name="moreProofs">what else the written file must pass before it is kept (version-patch); asked with the file, once copy's own proofs pass</param>
    /// <param name="alsoBeside">a folder to look for masters in after the input's own (version-patch: the old version's)</param>
    public static CopyOutcome Run(string input, string? outPath, IReadOnlyList<string> records, bool withChildren, string? prefix, string? into, string dataDir, IReadOnlyList<string> mastersDirs, bool dataIsOwnFolder, IReadOnlyDictionary<string, string>? alsoNeeded = null, bool overwrite = false,
        Func<CopyOutcome, string, IEnumerable<ProofResult>>? moreProofs = null, string? alsoBeside = null)
    {
        var inFull = EditProof.CheckInput(input, "copy");
        var outFull = EditProof.CheckOut(outPath, inFull, "copy");
        var intoFull = into == null ? null : EditProof.CheckInput(into, "copy");
        string ReadFrom(string full)
        {
            var path = dataIsOwnFolder ? full : DataFolder.CopyPath(full, dataDir);
            DataFolder.RefuseOldCopy(path, "copy");
            return path;
        }
        var readFrom = ReadFrom(inFull);
        var intoFrom = intoFull == null ? null : ReadFrom(intoFull);
        var donorFolder = Path.GetDirectoryName(readFrom)!;
        var pluginDir = dataIsOwnFolder ? dataDir : DataFolder.Plugins(dataDir);
        // the masters' folders, and the donor's own, because the new plugin can have the donor as a master
        var folders = EditProof.MasterDirs(readFrom, [.. mastersDirs, donorFolder, .. intoFrom == null ? Array.Empty<string>() : [Path.GetDirectoryName(intoFrom)!], .. alsoBeside == null ? Array.Empty<string>() : [alsoBeside]], pluginDir);
        var find = EditProof.MasterFinder(folders);
        var bytes = File.ReadAllBytes(readFrom);
        var (donorName, outName) = (Path.GetFileName(readFrom), Path.GetFileName(outFull));
        // the donor is looked up by name too (it can be a master of the new plugin), and the --masters-dir folders come first
        if (find(donorName) is { } same && !same.Equals(readFrom, StringComparison.OrdinalIgnoreCase) && !File.ReadAllBytes(same).AsSpan().SequenceEqual(bytes))
            throw new EditRefusedException($"{SafeText.OneLine(same)}, in a --masters-dir folder, is another version of the plugin to copy from, and copy would use it as the new plugin's master.",
                "Leave that folder out of --masters-dir. If it is the game's Data folder, give it with --data, which is searched last.");
        var (_, masters, _, all) = PluginEdit.Layout(bytes);
        Refuse(donorName, masters, outName, find, intoFrom == null);
        var target = intoFrom == null ? null : Target(intoFrom, donorName, outName, find, folders);
        var outcome = new CopyOutcome { Input = inFull, Out = outFull, AsNew = prefix != null, Into = target, Warnings = target == null ? [] : EditProof.NameWarnings(target.FilePath, outName) };

        var donor = LinkPlaces.Open(readFrom, folders);
        var chosen = Choose(readFrom, bytes, donor, all, records, withChildren, prefix, target);
        var replacing = chosen.Where(r => r.Replaces && r.Rec.Sig != "NAVI").ToList();
        if (!overwrite && replacing is { Count: > 0 } twice)
            throw new EditRefusedException($"{SafeText.OneLine(target!.Name)} already holds {(twice.Count == 1 ? "" : $"{twice.Count} of the records: ")}{string.Join(", ", twice.Take(3).Select(r => r.Shown))}{(twice.Count > 3 ? " and others" : "")}.",
                CopyReplace.Advice(twice, donor, target, find));
        Log.Write($"copy: {chosen.Count(r => !r.Along)} of {donorName}'s {all.Count} records chosen, {chosen.Count(r => r.Along)} brought along");
        var leftOut = new HashSet<CopiedRecord>();
        void LeaveOut(CopiedRecord r, string why)
        {
            leftOut.Add(r);
            outcome.LeftOut.Add((r, why));
            Log.Write($"copy: left out {r.Shown}: {why}");
        }
        // what stands under a left-out parent goes with it, and a parent stays only while a chosen record needs it
        void Settle()
        {
            foreach (var r in chosen)   // a parent comes before what stands under it
                if (r.Parent is { } p && leftOut.Contains(p) && !leftOut.Contains(r)) LeaveOut(r, $"it belongs to {p.Shown}, which isn't copied");
            var needed = new HashSet<CopiedRecord>();
            foreach (var r in chosen.Where(r => !r.Along && !leftOut.Contains(r)))
                for (var x = r; x != null && needed.Add(x); x = x.Parent) { }
            outcome.Copied = chosen.Where(r => needed.Contains(r) && !r.Held).ToList();
            outcome.Held = chosen.Where(r => needed.Contains(r) && r.Held).ToList();
        }

        var work = WorkFolders.New("copy");
        string? tmp = null;
        try
        {
            // 0.40.0: was a refusal of the whole copy, although the other records don't need the map
            foreach (var r in chosen.Where(r => r.Rec.Sig == "NAVI"))
                LeaveOut(r, "it is the game's navmesh map, which no copy can keep right; the Creation Kit makes the map when it saves a navmesh");
            foreach (var r in chosen.Where(r => r.AsNew && !leftOut.Contains(r)))
                if (NotAsNew(r) is { } why) LeaveOut(r, why);
            if (replacing.Count > 0)
                foreach (var (r, why) in CopyReplace.CantReplace(replacing, donor, target!, find)) LeaveOut(r, why);
            Settle();
            donor.Load(outcome.Copied.Select(r => r.Key).ToList());
            var texts = outcome.Texts = !OwnTexts.Needed(bytes) ? null
                : OwnTexts.Read(readFrom, bytes, outcome.Copied.Select(r => (r.Key, r.Rec)), m => find(m) is { } p ? RawHeader.Read(p)?.Style : null);
            foreach (var r in outcome.Copied.ToList())
                try
                {
                    if (texts?.Problem(r.Key) is { } why)
                    {
                        donor.Records.Remove(r.Key);
                        LeaveOut(r, why);
                        continue;
                    }
                    if (texts != null) donor.Records[r.Key] = donor.Records[r.Key].With(its => texts.In(r.Key, its));
                    if (LeftOutOf(r.Rec.Sig) is { } fields) donor.Records[r.Key] = donor.Records[r.Key].Without(fields);
                    _ = donor.Records[r.Key].Fields;
                }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    donor.Records.Remove(r.Key);
                    LeaveOut(r, $"it is damaged ({SafeText.OneLine(e.Message)})");
                }
            Settle();
            var links = donor.Records.Count > 0 ? PatchCommand.Quietly(() => LinkPlaces.Find(donor, folders, Path.Combine(work, "links"), "copy")) : [];
            foreach (var r in outcome.Copied.Where(r => links[r.Key].Unread != null).ToList())
                LeaveOut(r, $"Mutagen can't read it ({SafeText.OneLine(links[r.Key].Unread!)}), so copy can't tell which records it links to");
            Settle();

            // each record left out can take a master with it, and then other numbers change
            byte[] header = [];
            CopyNumbers numbers = null!;
            for (bool again = true; again && outcome.Copied.Count > 0;)
            {
                GiveIds(outcome.Copied.Where(r => r.AsNew).ToList(), target);
                foreach (var topic in outcome.Copied.Where(r => r.NewTopic)) ListOwnLines(links[topic.Key].Links, donor.Records[topic.Key], outcome.Copied);
                CopiedGroups.Leave(outcome, donor, links, all);
                outcome.Masters = MastersOf(masters, donorName, outcome.Copied, links, target, alsoNeeded);
                (header, var stored) = PatchCommand.Quietly(() => Header(outName, outcome.Masters.Select(m => m.Name).ToList(), folders, Path.Combine(work, "header")));
                numbers = new(outName, target == null ? stored : (file, local) => file == outName ? target.Own(local) : stored(file, local), outcome.Copied);
                again = false;
                foreach (var r in outcome.Copied)
                    if (links[r.Key].Unplaced.FirstOrDefault(p => numbers.Link(r, p.File, p.Local) != p.Number) is { File: not null } stuck)
                    {
                        LeaveOut(r, stuck.Field < 0
                            ? $"it links to {stuck.Local:X6}:{SafeText.OneLine(stuck.File)}, whose number changes in the new plugin, and copy can't tell where that link is"
                            : $"its {SafeText.OneLine(donor.Records[r.Key].Fields[stuck.Field].Sig)} field seems to link to {stuck.Local:X6}:{SafeText.OneLine(stuck.File)}, whose number changes in the new plugin, and copy can't renumber links in that field");
                        again = true;
                    }
                if (again) Settle();
            }
            if (outcome.Copied.Count == 0) return outcome;
            if (prefix != null)
                RefuseTaken(outcome.Copied, ((string[])[readFrom, .. target == null ? Array.Empty<string>() : [target.FilePath]])
                    .Concat(PluginEdit.AllMasters(masters.Concat(target?.Masters ?? []), find)));
            target?.FindLinks(folders, Path.Combine(work, "into"));
            if (outcome.Copied.Where(r => r.Replaces).ToList() is { Count: > 0 } replaced) CopyReplace.CountStaying(target!, replaced);
            outcome.Warnings.AddRange(UnlistedLines(outcome.Copied, bytes, donor, target, outName));

            var output = Write(bytes, header, donor, prefix, outcome, links, numbers);
            output = EditProof.CorruptForTest?.Invoke(output) ?? output;
            tmp = PluginEdit.WriteTemp(outFull, outName, output);
            CopyProof.Prove(outcome, readFrom, tmp, donor, folders, dataDir, dataIsOwnFolder);
            if (moreProofs != null && outcome.Failed == null) outcome.Proof.AddRange(moreProofs(outcome, tmp));
            if (target != null) outcome.Warnings.AddRange(CopyReplace.LostWarnings(outcome.Copied, SafeText.OneLine(donorName), SafeText.OneLine(target.Name)));
            foreach (var p in outcome.Proof) Log.Write($"copy: proof {p.Name}: {(p.Passed ? "passed" : "FAILED")}: {p.Reason}");
            if (outcome.Failed == null)
            {
                File.Move(tmp, outFull, overwrite: false);
                outcome.Kept = true;
                Log.Write($"copy: kept {outFull}");
            }
            return outcome;
        }
        finally
        {
            if (tmp != null) PluginEdit.DeleteTemp(tmp);   // after a move only the empty folder is left
            try { Directory.Delete(work, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"copy: {work} can't be deleted: {e.Message}"); }
        }
    }

    static bool InLineList(LinkPlaces.Place p, LinkPlaces.Stored record) => p.Field >= 0 && record.Fields[p.Field].Sig == RecordRemoval.LineList;

    /// <summary>Leaves in a new topic's list of lines only those that are copied with it, at their places in the shorter list.</summary>
    /// <param name="links">the topic's links, which it changes</param>
    static void ListOwnLines(List<LinkPlaces.Place> links, LinkPlaces.Stored topic, List<CopiedRecord> copied)
    {
        var made = copied.Where(r => r.AsNew).Select(r => r.Key).ToHashSet();
        links.RemoveAll(p => InLineList(p, topic) && !made.Contains(new FormKey(ModKey.FromFileName(p.File), p.Local)));
        int n = 0;
        foreach (var p in links.Where(p => InLineList(p, topic)).OrderBy(p => p.At).ToList()) links[links.IndexOf(p)] = p with { At = 4 * n++ };
    }

    /// <summary>The warnings about lines that end up under a topic that doesn't list them: new ones, any under a topic of the --into plugin, and that plugin's
    /// own lines under a topic that is replaced. Every line in the official plugins is in its topic's list (TIFL). Each line has its name in the new
    /// file, which the command in the warning takes.</summary>
    static IEnumerable<string> UnlistedLines(List<CopiedRecord> copied, byte[] bytes, LinkPlaces.Source donor, CopyTarget? target, string outName)
    {
        var under = copied.Where(r => r.Rec.Sig == "INFO" && r.Parent is { AsNew: false }).ToLookup(r => r.Parent!);
        foreach (var topic in under.Select(g => g.Key).Union(copied.Where(r => r.Replaces && r.Rec.Sig == RecordRemoval.Topics)))
        {
            var list = topic.Held ? target!.LineList(topic.Key)
                : LineList(PluginEdit.Body(bytes, topic.Rec), number => PluginEdit.KeyFor(donor.Ids, number));
            if (list == null) continue;   // it has no list at all
            var staying = topic.Staying.Where(r => !list.Contains(target!.KeyOf(r))).Select(r => Shown(r.Sig, target!.EditorId(r), CopyReplace.InNew(target.KeyOf(r), target.Name, outName))).ToList();
            var missing = under[topic].Where(l => l.AsNew || !list.Contains(l.Key)).Select(l => Shown(l.Rec.Sig, l.NewEditorId ?? l.EditorId, CopyProof.NewKey(l, outName))).Concat(staying).ToList();
            if (missing.Count > 0)
                yield return $"{topic.Shown} doesn't list {(missing.Count == 1 ? "a line" : $"{missing.Count} lines")} {(staying.Count == 0 ? "copied" : staying.Count == missing.Count ? $"of {SafeText.OneLine(target!.Name)}" : "copied or left")} under it ({string.Join(", ", missing.Take(3))}{(missing.Count > 3 ? " and others" : "")}), because copy leaves {(topic.Replaces ? "its list as the other plugin has it" : "that topic as it is")}, so the game may not play {(missing.Count == 1 ? "it" : "them")}: "
                    + $"add {(missing.Count == 1 ? "it" : "them")} to the topic's list of lines (TIFL) with `sf-mod-check edit <new file> --out <another file> --type DIAL --where \"FormKey = <topic>\" --add-row TopicInfoList --set \"TopicInfoList[last]=<line>\"`{(missing.Count == 1 ? "" : ", once for each line")}.";
        }
    }

    /// <summary>The lines a topic lists, or null when it has no list.</summary>
    internal static HashSet<FormKey>? LineList(byte[] body, Func<uint, FormKey> key) =>
        Subrecords.Parse(body, out _).Where(f => f.Type == RecordRemoval.LineList).Select(f => Enumerable.Range(0, f.Data.Length / 4).Select(i => key(LinkPlaces.U32(f.Data, i * 4))).ToHashSet()).FirstOrDefault();

    /// <summary>What the plugin the records come from and the one they go into both have to be.</summary>
    internal static void RefusePlugin(string name, IReadOnlyList<string> masters, Func<string, string?> find)
    {
        if (masters.FirstOrDefault(m => find(m) == null) is { } missing)
            throw new EditRefusedException($"{SafeText.OneLine(name)}'s master {SafeText.OneLine(missing)} isn't found.",
                "Give the folder that holds it with --masters-dir, or --data for the game's Data folder.");
    }

    /// <summary>The --into plugin, when the copies can go into it.</summary>
    static CopyTarget Target(string path, string donorName, string outName, Func<string, string?> find, IReadOnlyList<string> folders)
    {
        var name = Path.GetFileName(path);
        var shown = SafeText.OneLine(name);
        if (name.Equals(donorName, StringComparison.OrdinalIgnoreCase))
            throw new EditRefusedException($"--into {shown} is the plugin the records come from.", "Leave out --into to copy them into a new plugin, or name another one.");
        var bytes = File.ReadAllBytes(path);
        var (style, masters, _, _) = PluginEdit.Layout(bytes);
        if (OwnTexts.Needed(bytes))
            throw new EditRefusedException($"--into {shown} is localized: its texts are in string files, which the new plugin wouldn't have.",
                "Leave out --into to copy the records into a new plugin, or name one that holds its own texts.");
        RefusePlugin(name, masters, find);
        // a plugin the donor builds on can't get the donor, or another plugin that builds on it, as a master
        if (MasterList.NeededBy(donorName, name, find) is { } next)
            throw new EditRefusedException($"{SafeText.OneLine(next)} has {shown} as a master, so {shown} can't take records that may need {SafeText.OneLine(next)} as a master.",
                "Leave out --into to copy the records into a new plugin.");
        if (masters.Contains(outName, StringComparer.OrdinalIgnoreCase))
            throw new EditRefusedException($"--out {SafeText.OneLine(outName)} has the name of one of {shown}'s masters.", "Give --out another file name.");
        // the game loads every .esl as a light plugin
        bool Esl(string file) => Path.GetExtension(file).Equals(".esl", StringComparison.OrdinalIgnoreCase);
        if (style != Style.Light && (Esl(name) || Esl(outName)))
            throw new EditRefusedException($"{(Esl(name) ? $"--into {shown}" : $"--out {SafeText.OneLine(outName)}")} ends in .esl, which the game always loads as a light plugin, but {shown} isn't marked as one.",
                Esl(name) ? "Run `sf-mod-check edit` on it with --set-light first." : "Give --out an .esm name.");
        return new(path, folders, find);
    }

    /// <summary>The new records' IDs: from 000800, or those the --into plugin has free.</summary>
    static void GiveIds(List<CopiedRecord> made, CopyTarget? into)
    {
        var ids = (into?.FreeIds() ?? Enumerable.Range((int)LinkPlaces.FirstModId, made.Count).Select(i => (uint)i)).Take(made.Count).ToList();
        if (ids.Count < made.Count)
            throw new EditRefusedException($"{SafeText.OneLine(into!.Name)} is a {into.Style.ToString().ToLowerInvariant()} plugin with {ids.Count} free IDs, and the {made.Count} new records need one each.",
                "Copy fewer records, or leave out --into to copy them into a new plugin.");
        foreach (var (r, id) in made.Zip(ids)) r.NewId = id;
    }

    /// <summary>The refusals of the new plugin's name, and of a master that isn't found. The preview of edit --as-overrides asks it too.</summary>
    internal static void Refuse(string donorName, List<string> masters, string outName, Func<string, string?> find, bool newPlugin)
    {
        RefusePlugin(donorName, masters, find);
        if (outName.Equals(donorName, StringComparison.OrdinalIgnoreCase) || masters.Contains(outName, StringComparer.OrdinalIgnoreCase))
            throw new EditRefusedException($"--out {SafeText.OneLine(outName)} has the name of {(outName.Equals(donorName, StringComparison.OrdinalIgnoreCase) ? "the plugin the records come from" : "one of that plugin's masters")}, which the new plugin may need as a master.",
                "Give --out another file name, for example MyPatch.esm.");
        if (newPlugin && Path.GetExtension(outName).Equals(".esl", StringComparison.OrdinalIgnoreCase))
            throw new EditRefusedException($"--out {SafeText.OneLine(outName)} ends in .esl, which the game always loads as a light plugin, but copy writes a full one.",
                "Give --out an .esm name. To make the new plugin light, run `sf-mod-check edit` on it with --set-light.");
    }

    /// <summary>--as-new: a new EditorID must be free in these plugins (the donor, the --into plugin and their masters, to any depth), and no two copies can have the same.</summary>
    static void RefuseTaken(List<CopiedRecord> copied, IEnumerable<string> plugins)
    {
        var made = copied.Where(r => r.NewEditorId != null).ToList();
        if (made.GroupBy(r => r.NewEditorId!, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twins)
            throw new EditRefusedException($"{twins.Count()} of the records would have the new EditorID {SafeText.OneLine(twins.Key)}: {string.Join(", ", twins.Take(3).Select(r => r.Shown))}.",
                "Copy them in separate runs, each with its own --prefix.");
        foreach (var path in plugins)
        {
            var taken = EditorIds.Of(path);
            if (made.Find(r => taken.Contains(r.NewEditorId!.ToLowerInvariant())) is { } r)
                throw new EditRefusedException($"the new EditorID {SafeText.OneLine(r.NewEditorId)} for {r.Shown} is taken: {SafeText.OneLine(Path.GetFileName(path))} has a record with that name.", "Give another --prefix.");
        }
    }

    /// <summary>A record as the messages name it.</summary>
    internal static string Shown(string sig, string? edid, FormKey key) => $"{sig} {(string.IsNullOrEmpty(edid) ? "" : SafeText.OneLine(edid) + " ")}[{SafeText.OneLine(key.ToString())}]";

    /// <summary>The records the names mean and the parents they need, in the donor's order, each once.</summary>
    static List<CopiedRecord> Choose(string path, byte[] bytes, LinkPlaces.Source donor, List<RawRecord> all, IReadOnlyList<string> names, bool withChildren, string? prefix, CopyTarget? into)
    {
        var self = donor.Name;
        var named = new HashSet<long>();
        // edit --as-overrides names every record by its FormKey, and Starfield.esm holds millions: those are picked in one pass
        var keys = names.Where(IsKey).Select(n => FormKey.Factory(n.Trim())).ToHashSet();
        var byKey = (keys.Count == 0 ? [] : all.Select(r => (Rec: r, Key: PluginEdit.KeyFor(donor.Ids, r.FormId))).Where(r => keys.Contains(r.Key))).ToLookup(r => r.Key, r => r.Rec);
        static bool IsKey(string name) => FindCommand.ForcedEditorId(name.Trim()) == null && FormKey.TryFactory(name.Trim(), out _);
        foreach (var name in names)
        {
            var hits = PluginEdit.Named(bytes, IsKey(name) ? byKey[FormKey.Factory(name.Trim())].ToList() : all, donor.Ids, self, name, "--record", out var what);
            if (hits.Count == 0)
                throw new EditRefusedException($"{SafeText.OneLine(self)} holds no {what}.", "Check the name with `sf-mod-check find <record> --plugin <plugin>`; copy takes only records stored in the plugin itself.");
            if (hits.Count > 1)
                throw new EditRefusedException($"{SafeText.OneLine(self)} holds {hits.Count} records for {what}.", "Name the record by its FormKey (six hex digits, a colon and the plugin's file name).");
            named.Add(hits[0].Offset);
        }

        var made = new Dictionary<long, CopiedRecord>();
        CopiedRecord Made(RawRecord rec, CopiedRecord? parent, bool along)
        {
            if (made.TryGetValue(rec.Offset, out var known)) return known;
            var (file, local) = donor.Decode(rec.FormId);
            var key = new FormKey(ModKey.FromFileName(file), local);
            string? edid = null;
            try { edid = RecordIndex.EditorId(PluginEdit.Body(bytes, rec)); }
            catch (Exception e) when (Fatal.Recoverable(e)) { }   // a damaged record is left out later, and named by its key
            return made[rec.Offset] = new(key, rec, Shown(rec.Sig, edid, key), parent, along, string.IsNullOrEmpty(edid) ? null : edid, along ? null : prefix, into?.Holds(key) == true);
        }
        using var f = new RawFile(path);
        var walker = new RawWalker(f, deep: false, (_, _, _) => { });
        walker.OnRecord = r =>
        {
            // the records whose groups hold this one, the nearest first
            var above = walker.CurrentGroups.Where(g => PluginEdit.ChildGroups.Contains(g.Type)).Select(g => g.Before).ToList();
            if (!named.Contains(r.Offset) && !(withChildren && above.Any(p => p is { } x && named.Contains(x.Offset)))) return;
            CopiedRecord? parent = null;
            foreach (var p in Enumerable.Reverse(above))
                parent = Made(p ?? throw new EditRefusedException($"{SafeText.OneLine(self)} holds {Made(r, null, false).Shown} in a group without the cell, worldspace, topic or quest it belongs to.",
                    $"Run `sf-mod-check check` on {SafeText.OneLine(self)}: the plugin's groups are damaged."), parent, along: true);
            var its = Made(r, parent, along: false);
            if (its.Replaces) its.Groups = walker.CurrentGroups.Select(g => (g.Type, g.Label)).ToList();
        };
        walker.Walk();
        return made.OrderBy(c => c.Key).Select(c => c.Value).ToList();
    }

    /// <summary>The donor's masters that the copies need, in its order, then the donor itself when they need it. With --into, that plugin's
    /// own come first, as they are.</summary>
    static List<(string Name, string Why)> MastersOf(List<string> donorMasters, string donorName, List<CopiedRecord> copied, Dictionary<FormKey, LinkPlaces.Found> links, CopyTarget? into, IReadOnlyDictionary<string, string>? alsoNeeded)
    {
        var why = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in copied.Where(r => !r.AsNew)) why.TryAdd(r.Key.ModKey.FileName, $"{r.Shown} is its record");
        var copies = copied.Where(r => r.AsNew).Select(r => r.Key).ToHashSet();
        foreach (var r in copied)
            foreach (var p in links[r.Key].Links.Concat(links[r.Key].Unplaced))
                if (p.Voice ? !r.AsNew && p.File != "" : !(r.AsNew && copies.Contains(new FormKey(ModKey.FromFileName(p.File), p.Local)))) why.TryAdd(p.File, p.Voice ? $"{r.Shown} has a voice file of it" : $"{r.Shown} links to it");
        if (into == null && donorMasters.Find(m => m.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase)) is { } game) why.TryAdd(game, "the game's own plugin");
        foreach (var (file, its) in alsoNeeded ?? new Dictionary<string, string>()) why.TryAdd(file, its);
        var needed = donorMasters.Append(donorName).Where(why.ContainsKey).OrderBy(m => m.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        if (into == null) return needed.Select(m => (m, why[m])).ToList();
        return into.Add(needed).Select((m, i) => (m, i < into.Masters.Count ? "" : why[m])).ToList();
    }

    /// <summary>The header of an empty plugin with these masters, and the numbers it gives their records.</summary>
    static (byte[] Header, Func<string, uint, uint?> Numbers) Header(string name, List<string> masters, IReadOnlyList<string> folders, string work)
    {
        Directory.CreateDirectory(work);
        using var game = new GameData(folders[^1], folders.SkipLast(1));
        foreach (var m in masters) game.Open(m);
        PluginWriter.Write(BuildKit.Plugin.New(name, PluginStyle.Full, "sf-mod-check", ""), work, game,
            new WriteOptions { Masters = masters.Select(m => ModKey.FromFileName(m)).ToList(), GapCheck = false });
        var path = Path.Combine(work, name);
        return (File.ReadAllBytes(path), LinkPlaces.Numbers(path, game));
    }

    static byte[] Write(byte[] donorBytes, byte[] header, LinkPlaces.Source donor, string? prefix, CopyOutcome outcome, Dictionary<FormKey, LinkPlaces.Found> links, CopyNumbers numbers)
    {
        var (copied, into) = (outcome.Copied, outcome.Into);
        // a parent the --into plugin holds is written too, for its group; the merge drops it
        var chosen = copied.Concat(outcome.Held).ToDictionary(r => r.Rec.Offset);
        PluginEdit.RecordChange? Change(RawRecord rec)
        {
            if (!chosen.TryGetValue(rec.Offset, out var r)) return PluginEdit.RecordChange.Dropped(rec.FormId);
            var id = numbers.Of(r);
            if (r.Held) return new(id, null);
            r.Links = links[r.Key].Links;
            var moved = r.Links.Select(p => (Place: p, New: numbers.At(r, p)!.Value)).Where(p => p.New != p.Place.Number).ToList();
            r.Followed = r.Links.Count(p => !p.Voice && numbers.Follows(r, p.File, p.Local));
            r.Renumbered = moved.Count(p => !p.Place.Voice && !numbers.Follows(r, p.Place.File, p.Place.Local));
            r.Unlisted = moved.Any(p => p.Place.Unlisted);
            if (moved.Count > 0) Log.Write($"copy: {r.Shown}: {moved.Count(p => !p.Place.Voice)} link(s) and {moved.Count(p => p.Place.Voice)} voice file number(s) renumbered");
            var without = LeftOutOf(rec.Sig) ?? (outcome.Ungrouped.ContainsKey(r) ? CopiedGroups.Field : null);
            var lines = r.NewTopic ? r.Links.Where(p => InLineList(p, donor.Records[r.Key])).OrderBy(p => p.At).Select(p => p.Number).ToArray() : null;
            byte[] Texts(byte[] body) => outcome.Texts?.In(r.Key, body) ?? body;
            return new(id, moved.Count == 0 && without == null && r.NewEditorId == null && lines == null ? outcome.Texts == null ? null : Texts
                : body => Renumber(lines == null ? Texts(body) : RecordRemoval.WithLines(Texts(body), lines), moved, without, r.AsNew ? prefix : null));
        }
        // the group of a parent that isn't copied goes, so its label doesn't matter
        uint Label(uint label, int type) => donor.Decode(label) is var (file, local) ? numbers.Label(file, local) ?? label : label;
        var made = copied.Where(r => r.AsNew).ToList();
        if (into != null) header = into.Header(made.Select(r => r.NewId).DefaultIfEmpty().Max());
        header = Listed(header, copied, numbers.Of, into?.Interiors() ?? 0);
        var output = PluginEdit.Rewrite(donorBytes, header, (rec, _) => Change(rec), Label, dropEmptyGroups: true);
        if (made.Where(r => r.Rec.Sig == "CELL").ToDictionary(numbers.Of, r => r.NewId) is { Count: > 0 } cells) output = PlaceCells(output, header.Length, cells);
        if (into != null)
            output = CopyMerge.Merge(into.Rewritten(header), output, header.Length, into.Reader(Path.GetFileName(outcome.Out)), donorBytes, copied.Where(r => r.Replaces).Select(r => r.Key).ToHashSet());
        // the header's first field is HEDR: its version, the number of records and groups, the next free ID
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(24 + 6 + 4), Clean.CountItems(output, header.Length));
        if (into == null && made.Count > 0) BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(24 + 6 + 8), made.Max(r => r.NewId) + 1);
        return output;
    }

    /// <summary>Puts new interior cells, each with its children, into the block and sub-block their new IDs ask for. The rewrite
    /// left them in those of the cells they were copied from.</summary>
    /// <param name="start">where the groups start</param>
    /// <param name="cells">the new cells' local IDs, by their stored FormIDs</param>
    internal static byte[] PlaceCells(byte[] plugin, int start, Dictionary<uint, uint> cells)
    {
        uint At(int at) => BinaryPrimitives.ReadUInt32LittleEndian(plugin.AsSpan(at));
        int End(int at) => at + (int)At(at + 4) + (Is(at, "GRUP"u8) ? 0 : 24);
        bool Is(int at, ReadOnlySpan<byte> sig) => plugin.AsSpan(at, 4).SequenceEqual(sig);
        var top = start;
        while (top < plugin.Length && !(Is(top, "GRUP"u8) && Is(top + 8, "CELL"u8))) top = End(top);
        if (top >= plugin.Length) return plugin;   // all the cells are in worldspaces

        // blocks and sub-blocks by number, each with the header it had and what it holds
        var blocks = new SortedDictionary<uint, (byte[] Header, SortedDictionary<uint, (byte[] Header, MemoryStream Items)> Subs)>();
        for (var block = top + 24; block < End(top); block = End(block))
            for (var sub = block + 24; sub < End(block); sub = End(sub))
                for (int item = sub + 24, end; item < End(sub); item = end)
                {
                    end = End(item);
                    if (end < End(sub) && Is(end, "GRUP"u8)) end = End(end);   // the cell's children
                    var (b, s) = cells.TryGetValue(At(item + 12), out var local) ? (BlockOf(local, 2), BlockOf(local, 3)) : (At(block + 8), At(sub + 8));
                    if (!blocks.TryGetValue(b, out var into)) blocks[b] = into = (plugin.AsSpan(block, 24).ToArray(), new());
                    if (!into.Subs.TryGetValue(s, out var place)) into.Subs[s] = place = (plugin.AsSpan(sub, 24).ToArray(), new());
                    place.Items.Write(plugin.AsSpan(item, end - item));
                }

        static byte[] Group(byte[] header, uint label, byte[] items)
        {
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), 24 + items.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), label);
            return [.. header, .. items];
        }
        var all = blocks.SelectMany(b => Group(b.Value.Header, b.Key, b.Value.Subs.SelectMany(s => Group(s.Value.Header, s.Key, s.Value.Items.ToArray())).ToArray())).ToArray();
        return [.. plugin.AsSpan(0, top), .. Group(plugin.AsSpan(top, 24).ToArray(), At(top + 8), all), .. plugin.AsSpan(End(top))];
    }

    /// <summary>The header with what it lists about the records: the masters' records that ONAM must name, and the number of
    /// interior cells (INCC, which BuildKit writes as 0 in an empty plugin; an --into plugin without it stays so).</summary>
    /// <param name="others">the interior cells that are there besides the copies</param>
    static byte[] Listed(byte[] header, List<CopiedRecord> copied, Func<CopiedRecord, uint> number, int others)
    {
        var fields = Subrecords.Parse(header.AsSpan(24), out _);
        var there = fields.Where(f => f.Type == "ONAM").SelectMany(f => Enumerable.Range(0, f.Data.Length / 4).Select(i => LinkPlaces.U32(f.Data, i * 4))).ToHashSet();
        var onam = copied.Select(r => (r.Rec, r.AsNew, Id: number(r))).Where(r => !r.AsNew && Clean.InOnam(r.Rec, StyleOf(r.Id)) && !there.Contains(r.Id)).Select(r => r.Id).ToList();
        if (onam.Count > 0) Clean.AddToOnam(fields, onam);
        // one that is persistent now
        if (copied.Where(r => r.Replaces && !Clean.InOnam(r.Rec, StyleOf(number(r)))).Select(number).ToHashSet() is { Count: > 0 } not) Clean.TakeOutOfOnam(fields, not.Contains);
        var interiors = others + copied.Count(r => !r.Replaces && r.Rec.Sig == "CELL" && r.Parent == null);
        if (AddsRecords(copied) && fields.FindIndex(f => f.Type == "INCC") is >= 0 and var incc) fields[incc] = ("INCC", BitConverter.GetBytes((uint)interiors));
        Log.Write($"copy: header: {onam.Count} record(s) added to ONAM, {interiors} interior cell(s)");
        return Clean.PackHeader(header, fields);
    }

    /// <summary>Whether the --into plugin gets a record more. Replacing records changes no count in its header, not even a wrong one.</summary>
    internal static bool AddsRecords(List<CopiedRecord> copied) => copied.Exists(r => !r.Replaces);

    /// <summary>The style of the file a stored FormID belongs to.</summary>
    internal static Style StyleOf(uint id) => (id >> 24) switch { 0xFE => Style.Light, 0xFD => Style.Medium, _ => Style.Full };

    /// <summary>A record's fields with these links in their new numbers, and without some. A place's field counts neither those nor the EDID.</summary>
    /// <param name="prefix">what its EditorID gets in front, or null</param>
    internal static byte[] Renumber(byte[] body, List<(LinkPlaces.Place Place, uint New)> moved, IReadOnlySet<string>? without, string? prefix)
    {
        var fields = Subrecords.Parse(body, out _).Where(f => without?.Contains(f.Type) != true).ToList();
        var at = Enumerable.Range(0, fields.Count).Where(i => fields[i].Type != "EDID").ToList();
        foreach (var field in moved.GroupBy(m => at[m.Place.Field]))
        {
            var data = (byte[])fields[field.Key].Data.Clone();
            foreach (var (place, number) in field.OrderByDescending(m => m.Place.At))   // a number written as text can get longer
                if (place.Text > 0) data = PerkActivityLinks.With(data, place.At, place.Text, number);
                else BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(place.At), number);
            fields[field.Key] = (fields[field.Key].Type, data);
        }
        if (prefix != null && fields.FindIndex(f => f.Type == "EDID" && f.Data.Length > 1) is >= 0 and var edid)
            fields[edid] = ("EDID", [.. Encoding.UTF8.GetBytes(prefix), .. fields[edid].Data]);
        return PluginEdit.PackFields(fields);
    }
}
