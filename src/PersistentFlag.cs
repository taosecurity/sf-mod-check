// `edit --persistent on|off <reference>` (0.37.0): sets or clears the persistent flag of a placed reference and puts it in the group that goes with
// the flag. Nothing else in the reference changes.
// In the 174 plugins looked at, the official ones included (3.3 million references in Starfield.esm alone), the flag and the group agree: a persistent
// reference stands in its cell's group of persistent references (type 8), a temporary one in the group of temporary ones (type 9). Outside, a persistent
// reference stands under the world's persistent cell, the one cell right under the worldspace, and a temporary one under the cell of the grid (100 by
// 100) at its position.
// When the plugin doesn't have the world's persistent cell, a copy of its master's comes along, as the official plugins have it.
// Problem is the second reader: it compares the two files' places raw, and asks Mutagen for the lists of the cells.
// Design: NOTES.md, "0.37.0", "Step 17".
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One --persistent as given: whether the flag goes on, and the reference's name.</summary>
public sealed record PersistentEdit(bool On, string Record);

/// <summary>A record that links to a reference that is temporary now, for the report.</summary>
public sealed record NeedsPersistent(string Sig, string Name, string Target, string Field, bool Sure)
{
    public const string Why = "it may need the reference while its cell isn't loaded, and a temporary one isn't there then; make it persistent again if so";
    public override string ToString() => $"{Name} {(Sure ? "links" : "seems to link")} to {Target} ({Field}): {Why}";
}

/// <summary>What --persistent changes.</summary>
sealed class PersistentFlag
{
    public const string Option = "--persistent";
    const uint Flag = Clean.PersistentFlag;
    const int PersistentGroup = 8, TemporaryGroup = 9, WorldGroup = 1;
    /// <summary>The size of a grid cell, in the units of a reference's position.</summary>
    const float GridSize = 100;

    /// <summary>What links to temporary references in the official plugins too: lists of what a place holds, and links between placed references.</summary>
    static readonly HashSet<string> ListsOfPlaced = ["LCTN", "RFGP", "NAVM", "NAVI", "WRLD", "CELL", "FLST"],
        BetweenPlaced = ["XLKR", "XPLK", "XSL1", "XNSE", "XPDO", "HNAM", "VLMS"];

    /// <summary>The fields a world's persistent cell has: 1,158 of them were looked at. Only LTMP is a link.</summary>
    static readonly HashSet<string> OfWorldCell = ["EDID", "DATA", "XCLC", "LTMP", "XCLW", "XILS", "XCLA", "XCLD"];
    const string Lighting = "LTMP";

    /// <param name="From">the stored number of the cell it stands under</param>
    /// <param name="To">the same for the new file</param>
    sealed record Placed(RawRecord Rec, FormKey Key, string? EditorId, bool On, uint From, uint To, uint? World)
    {
        public string Shown => CopyRecords.Shown(Rec.Sig, EditorId, Key);
        public int Group => On ? PersistentGroup : TemporaryGroup;
    }

    /// <summary>A world's persistent cell that the plugin gets from a master.</summary>
    /// <param name="Bytes">the record as the plugin stores it</param>
    sealed record NewCell(uint World, uint Number, byte[] Bytes, string Master, string? EditorId);

    readonly byte[] input;
    readonly IdMap ids;
    readonly List<RawRecord> records;
    readonly Clean.PlaceInfo places;
    readonly List<Placed> refs = [];
    readonly List<NewCell> cells = [];

    public List<EditChange> Changes { get; } = [];
    /// <summary>What links to a reference that is temporary now and may need a persistent one.</summary>
    public List<NeedsPersistent> Left { get; } = [];

    PersistentFlag(byte[] input, List<RawRecord> records, IdMap ids) =>
        (this.input, this.records, this.ids, places) = (input, records, ids, Clean.Places(input, 24 + LinkPlaces.U32(input, 4)));

    string Self => SafeText.OneLine(ids.Self);
    string? EditorId(RawRecord r) => RecordIndex.EditorId(PluginEdit.Body(input, r)) is { Length: > 0 } name ? name : null;
    string Shown(string sig, uint number) => CopyRecords.Shown(sig, records.Where(r => r.Sig == sig && r.FormId == number).Select(EditorId).FirstOrDefault(), PluginEdit.KeyFor(ids, number));

    /// <summary>Finds the references and where each one goes. Throws EditRefusedException when one can't be changed.</summary>
    /// <param name="folders">where the plugin's masters are, the Data folder last</param>
    public static PersistentFlag Plan(byte[] input, List<RawRecord> records, IdMap ids, IReadOnlyList<PersistentEdit> edits, List<string> masters,
        string inputPath, Func<string, string?> masterPath, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var plan = new PersistentFlag(input, records, ids);
        var named = edits.Select(e => (e.On, Rec: PluginEdit.TheOne(input, records, ids, e.Record, Option))).ToList();
        if (named.GroupBy(n => n.Rec.Offset).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new EditRefusedException($"{plan.Shown(twice.First().Rec.Sig, twice.First().Rec.FormId)} is named by more than one {Option}.", "Give each reference once per run.");
        foreach (var (on, rec) in named) plan.CheckReference(rec, on);
        MasterList.RefuseUnreadable(plan.Self, masters, masterPath, "the masters' copies of the references and cells can't be read");
        plan.RefuseMadeTemporary(named.Where(n => !n.On).Select(n => n.Rec), masters, masterPath, masterStyle);
        foreach (var (on, rec) in named)
        {
            var (cell, _, world) = plan.places.Records[rec.Offset];
            var to = world is not { } w ? cell!.Value : on ? plan.WorldCell(w, masters, masterPath, masterStyle) : plan.GridCell(rec, w);
            plan.refs.Add(new(rec, PluginEdit.KeyFor(ids, rec.FormId), plan.EditorId(rec), on, cell!.Value, to, world));
        }
        plan.LookForUses(inputPath, folders);
        plan.Report();
        return plan;
    }

    void CheckReference(RawRecord rec, bool on)
    {
        var shown = Shown(rec.Sig, rec.FormId);
        if (!Clean.RefSigs.Contains(rec.Sig)) throw new EditRefusedException($"{shown} isn't a placed reference, so it can't be persistent or temporary.", $"Name a record that is placed in a cell, such as a REFR or an ACHR. `sf-mod-check cell` lists a cell's.");
        if ((rec.Flags & Flags.Deleted) != 0) throw new EditRefusedException($"{shown} is marked deleted, so its persistent flag has no use.", "`sf-mod-check clean` brings back a deleted copy of a master's reference. Do that first, or leave this one out.");
        bool persistent = (rec.Flags & Flag) != 0;
        if (persistent == on) throw new EditRefusedException($"{shown} is {(on ? "persistent" : "temporary")} already.", "Leave it out.");
        if (places.Records[rec.Offset] is var at && (at.Cell == null || at.GroupType != (persistent ? PersistentGroup : TemporaryGroup)))
            throw new EditRefusedException($"{shown} doesn't stand in its cell's group of {(persistent ? "persistent" : "temporary")} references, although its flag says so.", "sf-mod-check can't move it to the right group yet.");
    }

    /// <summary>A reference that is persistent in a master can't be made temporary: no installed plugin does that, and the masters' records may count on it.</summary>
    void RefuseMadeTemporary(IEnumerable<RawRecord> off, List<string> masters, Func<string, string?> masterPath, Func<string, Style?> masterStyle)
    {
        var keys = off.Select(r => PluginEdit.KeyFor(ids, r.FormId)).Where(k => k.ModKey.FileName != ids.Self).ToHashSet();
        if (keys.Count == 0) return;
        var locals = keys.Select(k => k.ID).ToHashSet();
        foreach (var master in masters)
            PluginEdit.WalkMaster(master, masterPath(master)!, masterStyle, (its, _, r) =>
            {
                if ((r.Flags & Flag) == 0 || !locals.Contains(PluginEdit.DecodeFor(its, r.FormId).Local) || !Clean.RefSigs.Contains(r.Sig) || PluginEdit.KeyFor(its, r.FormId) is var key && !keys.Contains(key)) return;
                throw new EditRefusedException($"{Shown(r.Sig, records.First(x => PluginEdit.KeyFor(ids, x.FormId) == key).FormId)} is persistent in {SafeText.OneLine(master)}, and what links to it there may count on that.",
                    "Leave it persistent. Only a new reference, or one its masters have as a temporary one, can be made temporary.");
            });
    }

    /// <summary>The square of the grid that a reference's position is in; null when it has none.</summary>
    internal static (int X, int Y)? Square(List<(string Type, byte[] Data)> fields) =>
        fields.Find(f => f.Type == "DATA").Data is { Length: >= 24 } at ? ((int)MathF.Floor(BitConverter.ToSingle(at, 0) / GridSize), (int)MathF.Floor(BitConverter.ToSingle(at, 4) / GridSize)) : null;

    /// <summary>The square that a cell outside is; null when it has none.</summary>
    internal static (int X, int Y)? GridOf(List<(string Type, byte[] Data)> fields) =>
        fields.Find(f => f.Type == "XCLC").Data is { Length: >= 8 } grid ? (BitConverter.ToInt32(grid, 0), BitConverter.ToInt32(grid, 4)) : null;

    /// <summary>The cell of the grid that a reference outside stands in by its position.</summary>
    uint GridCell(RawRecord rec, uint world)
    {
        var shown = Shown(rec.Sig, rec.FormId);
        if (Square(Subrecords.Parse(PluginEdit.Body(input, rec), out _)) is not var (x, y))
            throw new EditRefusedException($"{shown} has no position, so it can't be told which cell it goes to.", "Look at the reference in the Creation Kit.");
        foreach (var r in records.Where(r => r.Sig == "CELL" && places.Records[r.Offset] is { GroupType: 5 } p && p.World == world))
            if (GridOf(Subrecords.Parse(PluginEdit.Body(input, r), out _)) == (x, y))
                return r.FormId;
        throw new EditRefusedException($"{shown} stands in the cell at {x}, {y} of {Shown("WRLD", world)}, and {Self} doesn't have that cell, so there is no place for it as a temporary reference.",
            "The cell has to be in the plugin as an override first: `sf-mod-check copy` brings a master's record into a plugin with --into.");
    }

    /// <summary>The world's persistent cell. When the plugin doesn't have it, the last master that does gives a copy.</summary>
    uint WorldCell(uint world, List<string> masters, Func<string, string?> masterPath, Func<string, Style?> masterStyle)
    {
        foreach (var (number, at) in places.Cells)
            if (at.World == world && !at.Exterior) return number;
        if (cells.Find(c => c.World == world) is { } added) return added.Number;
        var key = PluginEdit.KeyFor(ids, world);
        foreach (var master in Enumerable.Reverse(masters))
        {
            NewCell? found = null;
            PluginEdit.WalkMaster(master, masterPath(master)!, masterStyle, (its, f, r, walker) =>
            {
                if (found != null || r.Sig != "CELL" || walker.CurrentGroupType != WorldGroup || PluginEdit.KeyFor(its, walker.CurrentWorld!.Value) != key) return;
                found = Copied(world, master, new IdRecode(its, ids, n => masterStyle(n) ?? Style.Full), f, r);
            });
            if (found == null) continue;
            cells.Add(found);
            return found.Number;
        }
        throw new EditRefusedException($"{Shown("WRLD", world)} has no persistent cell, neither in {Self} nor in its masters, so there is no place for a persistent reference.", "Set the flag in the Creation Kit, which makes that cell.");
    }

    NewCell Copied(uint world, string master, IdRecode recode, RawFile f, RawRecord r)
    {
        var body = PluginEdit.Body(f, r);
        var fields = Subrecords.Parse(body, out _);
        var links = fields.Where(x => x.Type == Lighting && x.Data.Length == 4 && LinkPlaces.U32(x.Data, 0) != 0).ToList();
        if (body.Length == 0 || fields.Any(x => !OfWorldCell.Contains(x.Type)) || recode.Recode(r.FormId) is not { } number || links.Any(l => recode.Recode(LinkPlaces.U32(l.Data, 0)) == null))
            throw new EditRefusedException($"{Self} needs the persistent cell of {Shown("WRLD", world)} for this, and {SafeText.OneLine(master)}'s copy of it has something that can't be taken over as it is.",
                "sf-mod-check can't make that cell for you yet: it has to be in the plugin as an override first.");
        for (int i = 0; i < fields.Count; i++)
            if (links.Contains(fields[i])) fields[i] = (Lighting, BitConverter.GetBytes(recode.Recode(LinkPlaces.U32(fields[i].Data, 0))!.Value));
        var stored = PluginEdit.PackFields(fields);
        if ((r.Flags & Flags.Compressed) != 0) stored = PluginEdit.Compress(stored);
        byte[] header = f.Span(r.Offset, 24).ToArray();
        BitConverter.GetBytes((uint)stored.Length).CopyTo(header, 4);
        BitConverter.GetBytes(number).CopyTo(header, 12);
        return new(world, number, [.. header, .. stored], master, RecordIndex.EditorId(body) is { Length: > 0 } name ? name : null);
    }

    /// <summary>Finds what links to a reference that is temporary now, where the official plugins link to persistent ones only.</summary>
    void LookForUses(string inputPath, IReadOnlyList<string> folders)
    {
        var off = refs.Where(r => !r.On).ToDictionary(r => r.Key);
        if (off.Count == 0) return;
        var found = new RecordUses(input, ids, records, off.ToDictionary(r => r.Key, r => (r.Value.Rec.Sig, r.Value.EditorId)));
        found.Find(records.Where(r => !ListsOfPlaced.Contains(r.Sig)), inputPath, folders, "a reference that would be temporary", (sig, field) => Clean.RefSigs.Contains(sig) && BetweenPlaced.Contains(field));
        foreach (var u in found.Uses.Where(u => off[u.Of].Rec.Offset != u.By.Offset).DistinctBy(u => (u.By.Offset, u.Of, u.Field)))
            Left.Add(new(u.By.Sig, Shown(u.By.Sig, u.By.FormId), off[u.Of].Shown, SafeText.OneLine(u.Field ?? "somewhere in it"), u.Kind != UseKind.Unsure));
        Log.Write($"edit: persistent: {Left.Count} records may need a reference that is temporary now, {found.Rest} more places hold such a number and aren't links");
    }

    void Report()
    {
        string World(uint world) => $"the persistent cell of {Shown("WRLD", world)}";
        string Cell(uint cell) => CopyRecords.Shown("CELL", cells.Find(c => c.Number == cell) is { } made ? made.EditorId : records.Where(r => r.Sig == "CELL" && r.FormId == cell).Select(EditorId).FirstOrDefault(), PluginEdit.KeyFor(ids, cell));
        foreach (var r in refs)
        {
            var where = r.World is not { } w ? $"in {Cell(r.From)}" : $"moved from {Cell(r.From)}{(r.On ? "" : $", {World(w)},")} to {Cell(r.To)}{(r.On ? $", {World(w)}" : "")}";
            Changes.Add(new(Option[2..], r.Key.ToString(), $"{r.Shown} is {(r.On ? "persistent" : "temporary")} now, {where}")
                { Placed = (r.Rec.Sig, r.EditorId, r.On, PluginEdit.KeyFor(ids, r.From).ToString(), PluginEdit.KeyFor(ids, r.To).ToString()) });
        }
        foreach (var c in cells) Changes.Add(new(Option[2..], PluginEdit.KeyFor(ids, c.Number).ToString(), $"{Cell(c.Number)}, {World(c.World)}, added as {SafeText.OneLine(c.Master)} has it"));
    }

    /// <summary>The reference with its new flag; null for any other record.</summary>
    public PluginEdit.RecordChange? Change(RawRecord rec) => refs.Any(r => r.Rec.Offset == rec.Offset) ? new(rec.FormId, null) { Flags = rec.Flags ^ Flag } : null;

    /// <summary>An override of a full or medium master's reference that belongs in a master-flagged plugin's ONAM as a temporary one, and doesn't as a persistent one.</summary>
    bool InOnam(Placed r) => (LinkPlaces.U32(input, 8) & Flags.Master) != 0 && r.Key.ModKey.FileName != ids.Self && Clean.InOnam(r.Rec with { Flags = r.Rec.Flags & ~Flag }, PluginEdit.StyleOf(ids, r.Key.ModKey.FileName));

    static List<uint> Onam(List<(string Type, byte[] Data)> fields) =>
        fields.Where(f => f.Type == "ONAM").SelectMany(f => Enumerable.Range(0, f.Data.Length / 4).Select(i => LinkPlaces.U32(f.Data, i * 4))).ToList();

    /// <summary>The plugin's header with ONAM as the new flags need it.</summary>
    public byte[] Header()
    {
        var old = input.AsSpan(0, 24 + (int)LinkPlaces.U32(input, 4)).ToArray();
        var fields = Subrecords.Parse(old.AsSpan(24), out _);
        var (added, taken) = OnamChanges(fields);
        if (taken.Count > 0) Clean.TakeOutOfOnam(fields, taken.Contains);
        if (added.Count > 0) Clean.AddToOnam(fields, added);
        return added.Count + taken.Count == 0 ? old : Clean.PackHeader(old, fields);
    }

    (List<uint> Added, List<uint> Taken) OnamChanges(List<(string Type, byte[] Data)> fields)
    {
        var listed = Onam(fields).ToHashSet();
        return (refs.Where(r => !r.On && InOnam(r) && !listed.Contains(r.Rec.FormId)).Select(r => r.Rec.FormId).ToList(), refs.Where(r => r.On && listed.Contains(r.Rec.FormId)).Select(r => r.Rec.FormId).ToList());
    }

    /// <summary>The new file with the references in their new places. The flags are changed already.</summary>
    public byte[] Move(byte[] output)
    {
        foreach (var c in cells) output = Clean.AddWorldCell(output, c.World, c.Bytes);
        output = Clean.MoveToCells(output, refs.ToDictionary(r => r.Rec.FormId, r => (r.To, r.Group)));
        RecordRemoval.SetCount(output);
        return output;
    }

    /// <summary>Tells the diff proof what changes. Problem then looks at the places.</summary>
    public DiffAllowance Allow(DiffAllowance allow)
    {
        foreach (var r in refs)
        {
            var key = PluginEdit.DiffKey(ids, r.Rec.FormId);
            allow.Changed[key] = $"made {(r.On ? "persistent" : "temporary")}";
            allow.TextsReproved.Add(key);
        }
        foreach (var c in cells) allow.Added.Add(PluginEdit.DiffKey(ids, c.Number));
        var (added, taken) = OnamChanges(Subrecords.Parse(input.AsSpan(24, (int)LinkPlaces.U32(input, 4)), out _));
        allow.OnamAdded.UnionWith(added.Select(n => PluginEdit.DiffKey(ids, n)));
        allow.OnamRemoved.UnionWith(taken.Select(n => PluginEdit.DiffKey(ids, n)));
        return allow;
    }

    /// <summary>What is wrong with the new file's references, or null.</summary>
    /// <param name="file">the new file, under the input's name</param>
    /// <param name="edited">fields that other edits of the run change</param>
    /// <param name="game">the masters</param>
    public string? Problem(string file, IReadOnlyList<TextTarget> edited, MasterSet game)
    {
        var now = File.ReadAllBytes(file);
        var made = PluginEdit.Layout(now).Records;
        var its = Clean.Places(now, 24 + LinkPlaces.U32(now, 4));
        var moved = refs.ToDictionary(r => r.Rec.FormId);
        var added = cells.Select(c => c.Number).ToHashSet();
        // every other record stands where it stood, in the order it had
        var before = records.Where(r => !moved.ContainsKey(r.FormId)).Select(r => (r.Sig, r.FormId, places.Records[r.Offset]));
        var after = made.Where(r => !moved.ContainsKey(r.FormId) && !(r.Sig == "CELL" && added.Contains(r.FormId))).Select(r => (r.Sig, r.FormId, its.Records[r.Offset]));
        if (!before.SequenceEqual(after)) return "a record that no edit touches stands in another place in the new file";
        foreach (var r in refs)
        {
            if (made.Where(m => m.FormId == r.Rec.FormId).ToList() is not [var m]) return $"{r.Shown} isn't in the new file once";
            if (its.Records[m.Offset] != (r.To, r.Group, r.World)) return $"{r.Shown} doesn't stand in the group for {(r.On ? "persistent" : "temporary")} references of its cell";
            if (m.Flags != (r.Rec.Flags ^ Flag) || !input.AsSpan((int)r.Rec.Offset + 16, 8).SequenceEqual(now.AsSpan((int)m.Offset + 16, 8))) return $"{r.Shown}'s record header changed in more than the persistent flag";
            if (!PluginEdit.Holds(now, m, Subrecords.Parse(PluginEdit.Body(input, r.Rec), out _), edited)) return $"{r.Shown} differs in more than its persistent flag";
        }

        foreach (var m in GameData.HeaderMasters(file)) game.Open(m);   // Mutagen reads the new file only with all of its masters open
        using var mod = ReadRepair.OpenPastUnknown(file, game.ReadParams());   // 0.38.0: the cell or a reference in it can have such a component
        var looked = refs.Select(r => PluginEdit.KeyFor(ids, r.To)).ToHashSet();
        var inLists = new Dictionary<FormKey, (FormKey Cell, bool Persistent)>();
        var ofWorlds = new Dictionary<FormKey, ICellGetter>();
        void Look(ICellGetter cell)
        {
            if (!looked.Contains(cell.FormKey)) return;
            foreach (var (list, persistent) in new[] { (cell.Persistent, true), (cell.Temporary, false) })
                foreach (var r in list) inLists[r.FormKey] = (cell.FormKey, persistent && (r.MajorRecordFlagsRaw & Flag) != 0);
        }
        foreach (var cell in mod.Cells.SelectMany(b => b.SubBlocks).SelectMany(b => b.Cells)) Look(cell);
        foreach (var world in mod.Worldspaces)
        {
            if (world.TopCell is { } top) { Look(top); ofWorlds[top.FormKey] = top; }
            foreach (var cell in world.SubCells.SelectMany(b => b.Items).SelectMany(b => b.Items)) Look(cell);
        }
        foreach (var r in refs)
            if (!inLists.TryGetValue(r.Key, out var at) || at != (PluginEdit.KeyFor(ids, r.To), r.On)) return $"Mutagen doesn't find {r.Shown} among the {(r.On ? "persistent" : "temporary")} references of its cell";
        foreach (var c in cells)
        {
            var key = PluginEdit.KeyFor(ids, c.Number);
            if (!ofWorlds.TryGetValue(key, out var cell)) return $"Mutagen doesn't find {key} as the persistent cell of its world";
            if (!game.Open(c.Master).ToImmutableLinkCache().TryResolve<ICellGetter>(key, out var source)) return $"Mutagen doesn't find {key} in {SafeText.OneLine(c.Master)}";
            if (DiffFields.Differ(source, cell).Except([nameof(cell.Persistent), nameof(cell.Temporary), nameof(cell.NavigationMeshes)]).ToList() is { Count: > 0 } other) return $"the added cell {key} differs from {SafeText.OneLine(c.Master)}'s in {string.Join(", ", other)}";
        }
        Log.Write($"edit: persistent: second reader: {refs.Count} references and {cells.Count} added cells of the new file are right");
        return null;
    }
}
