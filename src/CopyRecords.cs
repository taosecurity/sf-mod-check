// `sf-mod-check copy` (0.37.0): records of one plugin (the donor) in a new plugin, as overrides or, with --as-new, as records of
// its own (new FormIDs and EditorIDs, and links between the copies follow them). PluginEdit.Rewrite goes over the
// donor and drops every record that isn't chosen, so the chosen ones come over as stored; LinkPlaces says where their links
// are, and only a link whose number differs in the new file is written. A record in a group comes with its parents (its cell,
// worldspace, topic or quest), because the group stands behind the parent. CopyProof.cs proves the file before it is kept.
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
sealed class CopiedRecord(FormKey key, RawRecord rec, string shown, CopiedRecord? parent, bool along, string? edid, string? prefix)
{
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
    /// <summary>--as-new: the copies are new records.</summary>
    public bool AsNew { get; init; }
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
            "GMST" => "the game finds a game setting by its EditorID, so one with another EditorID does nothing",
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
    public static CopyOutcome Run(string input, string? outPath, IReadOnlyList<string> records, bool withChildren, string? prefix, string dataDir, IReadOnlyList<string> mastersDirs, bool dataIsOwnFolder)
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
        var outcome = new CopyOutcome { Input = inFull, Out = outFull, AsNew = prefix != null };
        var (donorName, outName) = (Path.GetFileName(readFrom), Path.GetFileName(outFull));
        var (_, masters, _, all) = PluginEdit.Layout(bytes);
        Refuse(bytes, donorName, masters, outName, find);

        var donor = LinkPlaces.Open(readFrom, folders);
        var chosen = Choose(readFrom, bytes, donor, all, records, withChildren, prefix);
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
            foreach (var r in chosen.Where(r => r.AsNew))
                if (NotAsNew(r) is { } why) LeaveOut(r, why);
            Settle();
            donor.Load(outcome.Copied.Select(r => r.Key).ToList());
            foreach (var r in outcome.Copied.ToList())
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
            CopyNumbers numbers = null!;
            for (bool again = true; again && outcome.Copied.Count > 0;)
            {
                var next = LinkPlaces.FirstModId;
                foreach (var r in outcome.Copied.Where(r => r.AsNew)) r.NewId = next++;
                outcome.Masters = MastersOf(masters, donorName, outcome.Copied, links);
                (header, var stored) = PatchCommand.Quietly(() => Header(outName, outcome.Masters.Select(m => m.Name).ToList(), folders, Path.Combine(work, "header")));
                numbers = new(outName, stored, outcome.Copied);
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
            if (prefix != null) RefuseTaken(outcome.Copied, readFrom, masters.Select(m => find(m)!));

            var output = Write(bytes, header, donor, prefix, outcome.Copied, links, numbers);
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

    /// <summary>--as-new: a new EditorID must be free in the donor and its masters, and no two copies can have the same.</summary>
    static void RefuseTaken(List<CopiedRecord> copied, string donorPath, IEnumerable<string> masterPaths)
    {
        var made = copied.Where(r => r.NewEditorId != null).ToList();
        if (made.GroupBy(r => r.NewEditorId!, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twins)
            throw new EditRefusedException($"{twins.Count()} of the records would have the new EditorID {SafeText.OneLine(twins.Key)}: {string.Join(", ", twins.Take(3).Select(r => r.Shown))}.",
                "Copy them in separate runs, each with its own --prefix.");
        foreach (var path in masterPaths.Prepend(donorPath))
        {
            var taken = EditorIds.Of(path);
            if (made.Find(r => taken.Contains(r.NewEditorId!.ToLowerInvariant())) is { } r)
                throw new EditRefusedException($"the new EditorID {SafeText.OneLine(r.NewEditorId)} for {r.Shown} is taken: {SafeText.OneLine(Path.GetFileName(path))} has a record with that name.", "Give another --prefix.");
        }
    }

    /// <summary>The records the names mean and the parents they need, in the donor's order, each once.</summary>
    static List<CopiedRecord> Choose(string path, byte[] bytes, LinkPlaces.Source donor, List<RawRecord> all, IReadOnlyList<string> names, bool withChildren, string? prefix)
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
            return made[rec.Offset] = new(key, rec, $"{rec.Sig} {(string.IsNullOrEmpty(edid) ? "" : SafeText.OneLine(edid) + " ")}[{SafeText.OneLine(key.ToString())}]", parent, along, string.IsNullOrEmpty(edid) ? null : edid, along ? null : prefix);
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
        foreach (var r in copied.Where(r => !r.AsNew)) why.TryAdd(r.Key.ModKey.FileName, $"{r.Shown} is its record");
        var copies = copied.Where(r => r.AsNew).Select(r => r.Key).ToHashSet();
        foreach (var r in copied)
            foreach (var p in links[r.Key].Links.Concat(links[r.Key].Unplaced))
                if (!(r.AsNew && copies.Contains(new FormKey(ModKey.FromFileName(p.File), p.Local)))) why.TryAdd(p.File, $"{r.Shown} links to it");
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

    static byte[] Write(byte[] donorBytes, byte[] header, LinkPlaces.Source donor, string? prefix, List<CopiedRecord> copied, Dictionary<FormKey, LinkPlaces.Found> links, CopyNumbers numbers)
    {
        var chosen = copied.ToDictionary(r => r.Rec.Offset);
        PluginEdit.RecordChange? Change(RawRecord rec)
        {
            if (!chosen.TryGetValue(rec.Offset, out var r)) return PluginEdit.RecordChange.Dropped(rec.FormId);
            var id = numbers.Of(r);
            r.Links = links[r.Key].Links;
            var moved = r.Links.Select(p => (Place: p, New: numbers.Link(r, p.File, p.Local)!.Value)).Where(p => p.New != p.Place.Number).ToList();
            r.Followed = r.Links.Count(p => numbers.Follows(r, p.File, p.Local));
            r.Renumbered = moved.Count(p => !numbers.Follows(r, p.Place.File, p.Place.Local));
            r.Unlisted = moved.Any(p => p.Place.Unlisted);
            if (moved.Count > 0) Log.Write($"copy: {r.Shown}: {moved.Count} link(s) renumbered");
            var without = LeftOutOf(rec.Sig);
            return new(id, moved.Count == 0 && without == null && r.NewEditorId == null ? null : body => Renumber(body, moved, without, r.AsNew ? prefix : null));
        }
        // the group of a parent that isn't copied goes, so its label doesn't matter
        uint Label(uint label, int type) => donor.Decode(label) is var (file, local) ? numbers.Label(file, local) ?? label : label;
        header = Listed(header, copied, numbers.Of);
        var output = PluginEdit.Rewrite(donorBytes, header, (rec, _) => Change(rec), Label, dropEmptyGroups: true);
        var made = copied.Where(r => r.AsNew).ToList();
        if (made.Where(r => r.Rec.Sig == "CELL").ToDictionary(numbers.Of, r => r.NewId) is { Count: > 0 } cells) output = PlaceCells(output, header.Length, cells);
        // the header's first field is HEDR: its version, the number of records and groups, the next free ID
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(24 + 6 + 4), Clean.CountItems(output, header.Length));
        if (made.Count > 0) BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(24 + 6 + 8), made.Max(r => r.NewId) + 1);
        return output;
    }

    /// <summary>Puts new interior cells, each with its children, into the block and sub-block their new IDs ask for. The rewrite
    /// left them in those of the cells they were copied from.</summary>
    /// <param name="start">where the groups start</param>
    /// <param name="cells">the new cells' local IDs, by their stored FormIDs</param>
    static byte[] PlaceCells(byte[] plugin, int start, Dictionary<uint, uint> cells)
    {
        uint At(int at) => BinaryPrimitives.ReadUInt32LittleEndian(plugin.AsSpan(at));
        int End(int at) => at + (int)At(at + 4) + (Is(at, "GRUP"u8) ? 0 : 24);
        bool Is(int at, ReadOnlySpan<byte> sig) => plugin.AsSpan(at, 4).SequenceEqual(sig);
        var top = start;
        while (!(Is(top, "GRUP"u8) && Is(top + 8, "CELL"u8))) top = End(top);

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
    /// interior cells (INCC, which BuildKit writes as 0 in an empty plugin).</summary>
    static byte[] Listed(byte[] header, List<CopiedRecord> copied, Func<CopiedRecord, uint> number)
    {
        var fields = Subrecords.Parse(header.AsSpan(24), out _);
        var onam = copied.Select(r => (r.Rec, r.AsNew, Id: number(r))).Where(r => !r.AsNew && Clean.InOnam(r.Rec, StyleOf(r.Id))).Select(r => r.Id).ToList();
        if (onam.Count > 0) Clean.AddToOnam(fields, onam);
        var interiors = copied.Count(r => r.Rec.Sig == "CELL" && r.Parent == null);
        fields[fields.FindIndex(f => f.Type == "INCC")] = ("INCC", BitConverter.GetBytes((uint)interiors));
        Log.Write($"copy: header: {onam.Count} record(s) in ONAM, {interiors} interior cell(s) in INCC");
        return Clean.PackHeader(header, fields);
    }

    /// <summary>The style of the file a stored FormID belongs to.</summary>
    internal static Style StyleOf(uint id) => (id >> 24) switch { 0xFE => Style.Light, 0xFD => Style.Medium, _ => Style.Full };

    /// <summary>A record's fields with these links in their new numbers, and without some. A place's field counts neither those nor the EDID.</summary>
    /// <param name="prefix">what its EditorID gets in front, or null</param>
    static byte[] Renumber(byte[] body, List<(LinkPlaces.Place Place, uint New)> moved, IReadOnlySet<string>? without, string? prefix)
    {
        var fields = Subrecords.Parse(body, out _).Where(f => without?.Contains(f.Type) != true).ToList();
        var at = Enumerable.Range(0, fields.Count).Where(i => fields[i].Type != "EDID").ToList();
        foreach (var field in moved.GroupBy(m => at[m.Place.Field]))
        {
            var data = (byte[])fields[field.Key].Data.Clone();
            foreach (var (place, number) in field) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(place.At), number);
            fields[field.Key] = (fields[field.Key].Type, data);
        }
        if (prefix != null && fields.FindIndex(f => f.Type == "EDID" && f.Data.Length > 1) is >= 0 and var edid)
            fields[edid] = ("EDID", [.. Encoding.UTF8.GetBytes(prefix), .. fields[edid].Data]);
        return PluginEdit.PackFields(fields);
    }
}
