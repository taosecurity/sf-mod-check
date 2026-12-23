// `sf-mod-check copy` (0.37.0): records of one plugin (the donor) as overrides in a new plugin. PluginEdit.Rewrite goes over the
// donor and drops every record that isn't chosen, so the chosen ones come over as stored; LinkPlaces says where their links
// are, and only a link whose number differs in the new file is written. A record in a group comes with its parents (its cell,
// worldspace, topic or quest), because the group stands behind the parent. CopyProof.cs proves the file before it is kept.
// Design: NOTES.md, "0.37.0", "Step 5, design of `copy`".
using System.Buffers.Binary;
using BuildKit;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

/// <summary>One record to copy. Shown: its type, EditorID and FormKey, for the messages.</summary>
/// <param name="parent">the cell, worldspace, topic or quest whose group holds it; null at the top level</param>
/// <param name="along">whether it is only here as the parent of a chosen record</param>
sealed class CopiedRecord(FormKey key, RawRecord rec, string shown, CopiedRecord? parent, bool along)
{
    public FormKey Key => key;
    public RawRecord Rec => rec;
    public string Shown => shown;
    public CopiedRecord? Parent => parent;
    public bool Along => along;
    /// <summary>Its links, by their numbers in the donor.</summary>
    public List<LinkPlaces.Place> Links { get; set; } = [];
    /// <summary>How many of them have another number in the new plugin.</summary>
    public int Renumbered { get; set; }
    /// <summary>Whether one of them is a link Mutagen doesn't know, so that its view of the two copies differs.</summary>
    public bool Unlisted { get; set; }
}

/// <summary>What a run did.</summary>
sealed class CopyOutcome
{
    public required string Input { get; init; }
    public required string Out { get; init; }
    public List<CopiedRecord> Copied { get; set; } = [];
    /// <summary>The chosen records that can't be written whole, and why.</summary>
    public List<(CopiedRecord Record, string Why)> LeftOut { get; } = [];
    /// <summary>The new plugin's masters, and why each is there.</summary>
    public List<(string Name, string Why)> Masters { get; set; } = [];
    public List<ProofResult> Proof { get; } = [];
    public bool Kept { get; set; }
    public ProofResult? Failed => Proof.FirstOrDefault(p => !p.Passed);
}

static class CopyRecords
{
    /// <summary>The fields a worldspace is copied without: they index the objects and cells of the plugin that holds them.</summary>
    internal static IReadOnlySet<string>? LeftOutOf(string sig) => sig == "WRLD" ? PatchFields.NotCopied : null;

    /// <summary>Copies the named records into a new plugin at outPath, which stays only when every proof passes. Throws
    /// EditRefusedException for a refusal (nothing is written then).</summary>
    /// <param name="records">EditorIDs, FormKeys or console FormIDs</param>
    /// <param name="withChildren">also everything under a named cell, worldspace, quest or topic</param>
    public static CopyOutcome Run(string input, string? outPath, IReadOnlyList<string> records, bool withChildren, string dataDir, IReadOnlyList<string> mastersDirs, bool dataIsOwnFolder)
    {
        var inFull = EditProof.CheckInput(input, "copy");
        var outFull = EditProof.CheckOut(outPath, inFull, "copy");
        var readFrom = dataIsOwnFolder ? inFull : DataFolder.CopyPath(inFull, dataDir);
        DataFolder.RefuseOldCopy(readFrom, "copy");
        var donorFolder = Path.GetDirectoryName(readFrom)!;
        var pluginDir = dataIsOwnFolder ? dataDir : DataFolder.Plugins(dataDir);
        // the masters' folders, and the donor's own, because the new plugin can have the donor as a master
        var folders = EditProof.MasterDirs(readFrom, [.. mastersDirs, donorFolder], pluginDir);
        var find = EditProof.MasterFinder(folders);
        var bytes = File.ReadAllBytes(readFrom);
        var outcome = new CopyOutcome { Input = inFull, Out = outFull };
        var (donorName, outName) = (Path.GetFileName(readFrom), Path.GetFileName(outFull));
        var (_, masters, _, all) = PluginEdit.Layout(bytes);
        Refuse(bytes, donorName, masters, outName, find);

        var donor = LinkPlaces.Open(readFrom, folders);
        var chosen = Choose(readFrom, bytes, donor, all, records, withChildren);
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
            outcome.Copied = chosen.Where(needed.Contains).ToList();
        }

        var work = Directory.CreateTempSubdirectory("sf-mod-check-copy-").FullName;
        string? tmp = null;
        try
        {
            donor.Load(chosen.Select(r => r.Key).ToList());
            foreach (var r in chosen)
                try
                {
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

            // each record left out can take a master with it, and then other numbers change
            byte[] header = [];
            Func<string, uint, uint?> numbers = (_, _) => null;
            for (bool again = true; again && outcome.Copied.Count > 0;)
            {
                outcome.Masters = MastersOf(masters, donorName, outcome.Copied, links);
                (header, numbers) = PatchCommand.Quietly(() => Header(outName, outcome.Masters.Select(m => m.Name).ToList(), folders, Path.Combine(work, "header")));
                again = false;
                foreach (var r in outcome.Copied)
                    if (links[r.Key].Unplaced.FirstOrDefault(p => numbers(p.File, p.Local) != p.Number) is { File: not null } stuck)
                    {
                        LeaveOut(r, stuck.Field < 0
                            ? $"it links to {stuck.Local:X6}:{SafeText.OneLine(stuck.File)}, whose number changes in the new plugin, and copy can't tell where that link is"
                            : $"its {SafeText.OneLine(donor.Records[r.Key].Fields[stuck.Field].Sig)} field seems to link to {stuck.Local:X6}:{SafeText.OneLine(stuck.File)}, whose number changes in the new plugin, and copy can't renumber links in that field");
                        again = true;
                    }
                if (again) Settle();
            }
            if (outcome.Copied.Count == 0) return outcome;

            var output = Write(bytes, header, donor, outcome.Copied, links, numbers);
            output = EditProof.CorruptForTest?.Invoke(output) ?? output;
            tmp = PluginEdit.WriteTemp(outFull, outName, output);
            CopyProof.Prove(outcome, readFrom, tmp, donor, folders, dataDir, dataIsOwnFolder);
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

    static void Refuse(byte[] bytes, string donorName, List<string> masters, string outName, Func<string, string?> find)
    {
        if ((BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)) & Flags.Localized) != 0)
            throw new EditRefusedException($"{SafeText.OneLine(donorName)} is localized: its text is in string files, so a copy would show wrong text.",
                "Copy the records in the Creation Kit or xEdit, or copy from a plugin that holds its own text.");
        if (masters.FirstOrDefault(m => find(m) == null) is { } missing)
            throw new EditRefusedException($"{SafeText.OneLine(donorName)}'s master {SafeText.OneLine(missing)} isn't found.",
                "Give the folder that holds it with --masters-dir, or --data for the game's Data folder.");
        if (outName.Equals(donorName, StringComparison.OrdinalIgnoreCase) || masters.Contains(outName, StringComparer.OrdinalIgnoreCase))
            throw new EditRefusedException($"--out {SafeText.OneLine(outName)} has the name of {(outName.Equals(donorName, StringComparison.OrdinalIgnoreCase) ? "the plugin the records come from" : "one of that plugin's masters")}, which the new plugin may need as a master.",
                "Give --out another file name, for example MyPatch.esm.");
        if (Path.GetExtension(outName).Equals(".esl", StringComparison.OrdinalIgnoreCase))
            throw new EditRefusedException($"--out {SafeText.OneLine(outName)} ends in .esl, which the game always loads as a light plugin, but copy writes a full one.",
                "Give --out an .esm name. To make the new plugin light, run `sf-mod-check edit` on it with --set-light.");
    }

    /// <summary>The records the names mean and the parents they need, in the donor's order, each once.</summary>
    static List<CopiedRecord> Choose(string path, byte[] bytes, LinkPlaces.Source donor, List<RawRecord> all, IReadOnlyList<string> names, bool withChildren)
    {
        var self = donor.Name;
        var named = new HashSet<long>();
        foreach (var name in names)
        {
            var hits = PluginEdit.Named(bytes, all, donor.Ids, self, name, "--record", out var what);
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
            return made[rec.Offset] = new(key, rec, $"{rec.Sig} {(string.IsNullOrEmpty(edid) ? "" : SafeText.OneLine(edid) + " ")}[{SafeText.OneLine(key.ToString())}]", parent, along);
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
            var c = Made(r, parent, along: false);
            if (r.Sig == "NAVI") throw new EditRefusedException($"{c.Shown} is the game's navmesh map, which no copy can keep right.", "Leave it out; the Creation Kit makes the map when it saves a navmesh.");
        };
        walker.Walk();
        return made.OrderBy(c => c.Key).Select(c => c.Value).ToList();
    }

    /// <summary>The donor's masters that the copies need, in its order, then the donor itself when they need it.</summary>
    static List<(string Name, string Why)> MastersOf(List<string> donorMasters, string donorName, List<CopiedRecord> copied, Dictionary<FormKey, LinkPlaces.Found> links)
    {
        var why = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in copied) why.TryAdd(r.Key.ModKey.FileName, $"{r.Shown} is its record");
        foreach (var r in copied)
            foreach (var p in links[r.Key].Links.Concat(links[r.Key].Unplaced)) why.TryAdd(p.File, $"{r.Shown} links to it");
        if (donorMasters.Find(m => m.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase)) is { } game) why.TryAdd(game, "the game's own plugin");
        return donorMasters.Append(donorName).Where(why.ContainsKey).OrderBy(m => m.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase) ? 0 : 1).Select(m => (m, why[m])).ToList();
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

    static byte[] Write(byte[] donorBytes, byte[] header, LinkPlaces.Source donor, List<CopiedRecord> copied, Dictionary<FormKey, LinkPlaces.Found> links, Func<string, uint, uint?> numbers)
    {
        var chosen = copied.ToDictionary(r => r.Rec.Offset);
        PluginEdit.RecordChange? Change(RawRecord rec)
        {
            if (!chosen.TryGetValue(rec.Offset, out var r)) return PluginEdit.RecordChange.Dropped(rec.FormId);
            var id = numbers(r.Key.ModKey.FileName, r.Key.ID)!.Value;
            r.Links = links[r.Key].Links;
            var moved = r.Links.Select(p => (Place: p, New: numbers(p.File, p.Local)!.Value)).Where(p => p.New != p.Place.Number).ToList();
            r.Renumbered = moved.Count;
            r.Unlisted = moved.Any(p => p.Place.Unlisted);
            if (moved.Count > 0) Log.Write($"copy: {r.Shown}: {moved.Count} link(s) renumbered");
            var without = LeftOutOf(rec.Sig);
            return new(id, moved.Count == 0 && without == null ? null : body => Renumber(body, moved, without));
        }
        // the group of a parent that isn't copied goes, so its label doesn't matter
        uint Label(uint label, int type) => donor.Decode(label) is var (file, local) ? numbers(file, local) ?? label : label;
        header = Listed(header, copied, r => numbers(r.Key.ModKey.FileName, r.Key.ID)!.Value);
        var output = PluginEdit.Rewrite(donorBytes, header, (rec, _) => Change(rec), Label, dropEmptyGroups: true);
        // the header's first field is HEDR: its version, the number of records and groups, the next free ID
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(24 + 6 + 4), Clean.CountItems(output, header.Length));
        return output;
    }

    /// <summary>The header with what it lists about the records: the masters' records that ONAM must name, and the number of
    /// interior cells (INCC, which BuildKit writes as 0 in an empty plugin).</summary>
    static byte[] Listed(byte[] header, List<CopiedRecord> copied, Func<CopiedRecord, uint> number)
    {
        var fields = Subrecords.Parse(header.AsSpan(24), out _);
        var onam = copied.Select(r => (r.Rec, Id: number(r))).Where(r => Clean.InOnam(r.Rec, StyleOf(r.Id))).Select(r => r.Id).ToList();
        if (onam.Count > 0) Clean.AddToOnam(fields, onam);
        var interiors = copied.Count(r => r.Rec.Sig == "CELL" && r.Parent == null);
        fields[fields.FindIndex(f => f.Type == "INCC")] = ("INCC", BitConverter.GetBytes((uint)interiors));
        Log.Write($"copy: header: {onam.Count} record(s) in ONAM, {interiors} interior cell(s) in INCC");
        return Clean.PackHeader(header, fields);
    }

    /// <summary>The style of the file a stored FormID belongs to.</summary>
    internal static Style StyleOf(uint id) => (id >> 24) switch { 0xFE => Style.Light, 0xFD => Style.Medium, _ => Style.Full };

    /// <summary>A record's fields with these links in their new numbers, and without some. A place's field counts neither those nor the EDID.</summary>
    static byte[] Renumber(byte[] body, List<(LinkPlaces.Place Place, uint New)> moved, IReadOnlySet<string>? without)
    {
        var fields = Subrecords.Parse(body, out _).Where(f => without?.Contains(f.Type) != true).ToList();
        var at = Enumerable.Range(0, fields.Count).Where(i => fields[i].Type != "EDID").ToList();
        foreach (var field in moved.GroupBy(m => at[m.Place.Field]))
        {
            var data = (byte[])fields[field.Key].Data.Clone();
            foreach (var (place, number) in field) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(place.At), number);
            fields[field.Key] = (fields[field.Key].Type, data);
        }
        return PluginEdit.PackFields(fields);
    }
}
