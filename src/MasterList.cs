// A plugin under another master list, or with new IDs for its own records (0.37.0). Starfield counts full, medium and light masters apart, so a FormID changes when a
// master of its own kind goes in front of the file it names, or in front of the plugin's own records.
// RemasteredPlugin gives every number, link, group label and ONAM entry of the plugin its new value, through LinkPlaces. It is
// what `edit --add-master` and `edit --sort-masters` write (MasterList), `edit --compact`, `--renumber`, `--change-id` and `--clear-medium` (FormIdChange, ChangeId), and `copy --into` when its new masters move the numbers of the
// plugin the copies go into (CopyTarget). CopyProof.Renumbered reads the result again.
// Design: NOTES.md, "0.37.0", "Step 13".
using System.Text;
using BuildKit;
using Mutagen.Bethesda.Plugins;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>A plugin that gets another master list, new IDs for its records, or the full type.</summary>
class RemasteredPlugin
{
    readonly Dictionary<FormKey, RawRecord> byKey = [];
    readonly uint headerSize;
    readonly Dictionary<string, Style> styles = new(StringComparer.OrdinalIgnoreCase);
    readonly Func<string, string?> find;
    IdMap now;

    public string FilePath { get; }
    public string Name { get; }
    public byte[] Bytes { get; }
    public Style Style { get; }
    /// <summary>The form its own records' numbers have; a light plugin can store them in the full form.</summary>
    public Style OwnForm { get; }
    public List<string> Masters { get; }
    /// <summary>The master list of the new file.</summary>
    public List<string> NewMasters { get; private set; }
    /// <summary>The new keys of its records, by their old ones: other IDs of its own, or (--change-id) from its own range to a master's or back. Those that stay aren't in it.</summary>
    public IReadOnlyDictionary<FormKey, FormKey> NewKeys { get; private set; } = new Dictionary<FormKey, FormKey>();
    /// <summary>(--clear-medium) The form that no number of its own has any more: they get the full one. Null when the type stays.</summary>
    public Style? LeftForm => now.SelfStyle == Style ? null : Style;
    public List<RawRecord> Records { get; }
    public LinkPlaces.Source Source { get; }
    /// <summary>The links of its records, by their numbers in it; empty when every number stays.</summary>
    public Dictionary<FormKey, LinkPlaces.Found> Links { get; private set; } = [];

    /// <param name="folders">where its masters are, all of them found before</param>
    public RemasteredPlugin(string path, IReadOnlyList<string> folders, Func<string, string?> find)
    {
        (FilePath, Name, Bytes) = (path, Path.GetFileName(path), File.ReadAllBytes(path));
        (Style, Masters, headerSize, Records) = PluginEdit.Layout(Bytes);
        this.find = find;
        self = ModKey.FromFileName(Name);
        Source = LinkPlaces.Open(path, [Path.GetDirectoryName(path)!, .. folders]);
        OwnForm = Source.OwnRecord is { } own ? Source.Ids.Decode(own).Written : Style;
        foreach (var r in Records) byKey.TryAdd(KeyOf(r), r);
        (NewMasters, now) = (Masters, Source.Ids);
    }

    Style StyleOf(string master) => styles.TryGetValue(master, out var s) ? s : styles[master] = RawHeader.Read(find(master)!)!.Style;

    /// <summary>Gives the new file this master list, which has every master of the plugin.</summary>
    public void SetMasters(List<string> masters)
    {
        NewMasters = masters;
        now = new(Name, Style, masters.Select(m => (m, StyleOf(m))));
    }

    /// <summary>Gives records these new keys.</summary>
    public void SetKeys(IReadOnlyDictionary<FormKey, FormKey> keys) => (NewKeys, movedIds) = (keys, keys.Keys.Select(k => k.ID).ToHashSet());
    HashSet<uint> movedIds = [];   // most numbers can be passed over by their ID alone

    /// <summary>Makes a light or medium plugin a full one.</summary>
    public void SetFull() => now = new(Name, Style.Full, NewMasters.Select(m => (m, StyleOf(m))));

    /// <summary>Whether a new master moves its own records' numbers.</summary>
    public bool Renumbered => Count(OwnForm) != Source.Ids.List(OwnForm).Count;
    /// <summary>Whether a number can change: that of a master's record, or one of its own, which can be in any form (a full plugin that was a
    /// light one before can have links in the light form).</summary>
    public bool Moves => NewKeys.Count > 0 || LeftForm != null || new[] { Style.Full, Style.Medium, Style.Light }.Any(s =>
        !Source.Ids.List(s).SequenceEqual(now.List(s).Take(Source.Ids.List(s).Count), StringComparer.OrdinalIgnoreCase)
        || Count(s) != Source.Ids.List(s).Count);

    protected int Count(Style form) => now.List(form).Count;

    /// <summary>What a number of the new file means.</summary>
    public Func<uint, FormKey> Reader(string outName)
    {
        var ids = new IdMap(outName, now.SelfStyle, NewMasters.Select(m => (m, StyleOf(m))));
        return number => ids.DecodeAsRead(number) is var (file, local, _, _) ? new(ModKey.FromFileName(file), IdMap.Mask(local, file == outName ? now.SelfStyle : StyleOf(file))) : default;
    }

    public FormKey KeyOf(RawRecord r) => KeyOf(r.FormId);
    public FormKey KeyOf(uint number) => Source.Decode(number) is var (file, local) ? new(ModKey.FromFileName(file), local) : default;
    /// <summary>The key a record has in the new file.</summary>
    public FormKey NewKey(FormKey key) => NewKeys.GetValueOrDefault(key, key);
    /// <summary>Whether a key is in its own range. The file name in a key has its extension in small letters, so it isn't compared with Name.</summary>
    public bool Own(FormKey key) => key.ModKey == self;
    readonly ModKey self;
    public bool Holds(FormKey key) => byKey.ContainsKey(key);
    public RawRecord? Find(FormKey key) => byKey.TryGetValue(key, out var r) ? r : null;

    /// <summary>The first number of a file: its style, and its place among the masters of that style.</summary>
    internal static uint First(Style form, int index) => form switch
    {
        Style.Light => 0xFE000000u | (uint)index << 12,
        Style.Medium => 0xFD000000u | (uint)index << 16,
        _ => (uint)index << 24,
    };

    /// <summary>A number of this plugin as the new file has it. It keeps its form, unless the record goes to another file's range or the plugin gets another type.</summary>
    public uint Move(uint number)
    {
        if (Source.Ids.Decode(number) is not (string file, var local, var form)) return number;
        if (movedIds.Contains(local) && new FormKey(ModKey.FromFileName(file), local) is var old && NewKeys.TryGetValue(old, out var key))
        {
            if (key.ModKey != old.ModKey) form = Own(key) ? OwnForm : StyleOf(key.ModKey.FileName);
            (file, local) = (key.ModKey.FileName, key.ID);
        }
        return PluginEdit.Encode(now, file, local, file == Name && form == LeftForm ? Style.Full : form) ?? number;
    }

    public string? EditorId(RawRecord r)
    {
        try { return RecordIndex.EditorId(PluginEdit.Body(Bytes, r)) is { Length: > 0 } name ? name : null; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return null; }   // the key names a damaged record
    }

    public string Shown(RawRecord r) => CopyRecords.Shown(r.Sig, EditorId(r), KeyOf(r));

    /// <summary>A line's voice file number as the new file has it: with the new place of the plugin it names.</summary>
    uint MoveVoice(uint number) => (LeftForm is { } left && number >> 24 == First(left, 0) >> 24 ? Name : HiddenNumbers.VoiceOf(number, Source.Ids)) is { } file && PluginEdit.Encode(now, file, 0, Style.Full) is { } first ? HiddenNumbers.Voice(number, first) : number;

    /// <summary>How many links of its records change, and how many voice file numbers.</summary>
    public (int Links, int Voices) Moved() => Records.SelectMany(MovedLinks).ToLookup(p => p.Place.Voice) is var by ? (by[false].Count(), by[true].Count()) : default;

    /// <summary>The links of a record whose numbers change, with the new ones, and its voice file numbers.</summary>
    public List<(LinkPlaces.Place Place, uint New)> MovedLinks(RawRecord r) =>
        !Moves ? [] : Links[KeyOf(r)].Links.Select(p => (Place: p, New: p.Voice ? MoveVoice(p.Number) : Move(p.Number))).Where(p => p.New != p.Place.Number).ToList();

    /// <summary>Finds the links that have to be renumbered. Refuses when a record can't be.</summary>
    /// <param name="command">edit or copy, for the messages</param>
    /// <param name="why">what changes the numbers, and which</param>
    public void FindLinks(IReadOnlyList<string> folders, string work, string command, string why, string fix)
    {
        if (!Moves) return;
        if (Records.Find(r => Source.Ids.Decode(r.FormId).File == null) is { Sig: not null } past)
            throw new EditRefusedException($"{why}, and {Shown(past)} has a number past the end of the master list.", fix);
        if (byKey.Count != Records.Count)
            throw new EditRefusedException($"{why}, and it holds a record twice.", $"Run `sf-mod-check check` on {SafeText.OneLine(Name)}, and take one of the two out.");
        Source.Load(byKey.Keys.ToList());
        foreach (var (key, r) in byKey)
            try { _ = Source.Records[key].Fields; }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                throw new EditRefusedException($"{why}, and {Shown(r)} is damaged ({SafeText.OneLine(e.Message)}).", $"Run `sf-mod-check check` on {SafeText.OneLine(Name)}.");
            }
        Links = PatchCommand.Quietly(() => LinkPlaces.Find(Source, [Path.GetDirectoryName(FilePath)!, .. folders], work, command));
        foreach (var (key, r) in byKey)
            if (Links[key].Unplaced.FirstOrDefault(p => Move(p.Number) != p.Number) is { File: not null } stuck)
                throw new EditRefusedException($"{why}, and {Shown(r)} {(stuck.Field < 0 ? $"links to one of them where {command} can't tell the place"
                    : $"seems to link to one of them in its {SafeText.OneLine(Source.Records[key].Fields[stuck.Field].Sig)} field, where {command} can't renumber links")}.", fix);
        var (links, voices) = Moved();
        Log.Write($"{command}: {Name}: its numbers change, {links} links and {voices} voice file numbers to renumber");
    }

    /// <summary>The same, with a work folder of its own.</summary>
    public void FindLinks(IReadOnlyList<string> folders, string command, string why, string fix)
    {
        var work = WorkFolders.New(command);
        try { FindLinks(folders, work, command, why, fix); }
        finally
        {
            try { Directory.Delete(work, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"{command}: {work} can't be deleted: {e.Message}"); }
        }
    }

    /// <summary>The header's fields with the new master list, and with the ONAM and TNAM entries as the new file has them. (The Creation Kit
    /// lists scenes, and topics, in TNAM: a record type, then FormIDs.)</summary>
    protected List<(string Type, byte[] Data)> HeaderFields()
    {
        var fields = Subrecords.Parse(Bytes.AsSpan(24, (int)headerSize), out _);
        // each master goes with the size field (DATA) that can stand after it
        var blocks = new List<List<(string Type, byte[] Data)>>();
        int first = fields.FindIndex(f => f.Type == "MAST");
        if (first < 0) first = fields.FindLastIndex(f => f.Type is "HEDR" or "CNAM" or "SNAM") + 1;   // the list comes after the author and the description
        for (int i = first; i < fields.Count;)
        {
            if (fields[i].Type != "MAST") { i++; continue; }
            int n = i + 1 < fields.Count && fields[i + 1].Type == "DATA" ? 2 : 1;
            blocks.Add(fields.GetRange(i, n));
            fields.RemoveRange(i, n);
        }
        fields.InsertRange(first, NewMasters.SelectMany(m => Masters.FindIndex(x => x.Equals(m, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i
            ? blocks[i] : [("MAST", [.. Encoding.UTF8.GetBytes(m), 0])]));
        for (int i = 0; i < fields.Count; i++)
            if (fields[i].Type is "ONAM" or "TNAM" && fields[i].Data.Length % 4 == 0)
            {
                var old = Enumerable.Range(0, fields[i].Data.Length / 4).Select(n => LinkPlaces.U32(fields[i].Data, n * 4)).ToList();
                if (fields[i].Type == "TNAM")
                {
                    fields[i] = ("TNAM", old.Take(1).Concat(old.Skip(1).Select(Move)).SelectMany(BitConverter.GetBytes).ToArray());
                    continue;
                }
                var moved = old.Select(Move);
                if (old.Zip(old.Skip(1)).All(p => p.First <= p.Second)) moved = moved.Order();   // in order, as it was
                fields[i] = ("ONAM", moved.SelectMany(BitConverter.GetBytes).ToArray());
            }
        return fields;
    }

    /// <summary>The records that go to a master's range or come from one, and belong in the header's ONAM there. Without the master flag the game doesn't need them in it, but gap asks for them.</summary>
    IEnumerable<RawRecord> InOnam(bool now) => NewKeys.Where(k => k.Key.ModKey != k.Value.ModKey).Select(k => (Rec: byKey[k.Key], In: now ? k.Value : k.Key))
        .Where(r => !Own(r.In) && Clean.InOnam(r.Rec, StyleOf(r.In.ModKey.FileName))).Select(r => r.Rec);

    /// <summary>The header of the new file. With new IDs, the next free one comes after the last.</summary>
    public byte[] Header()
    {
        var fields = HeaderFields();
        Clean.TakeOutOfOnam(fields, InOnam(now: false).Select(r => Move(r.FormId)).ToHashSet().Contains);
        if (InOnam(now: true).Select(r => Move(r.FormId)).ToList() is { Count: > 0 } listed) Clean.AddToOnam(fields, listed);
        var header = Clean.PackHeader(Bytes.AsSpan(0, 24).ToArray(), fields);
        if (NewNextId is { } next) BitConverter.GetBytes(next).CopyTo(header, 24 + 6 + 8);   // HEDR comes first
        return header;
    }

    /// <summary>(--change-id) The header's record count stays, right or not, unless the number of records and groups changes. Its next free ID is only raised, and only when an own record has it or a later one, so that it never comes back to an ID that was used.
    /// The Creation Kit's 0 and 000800 stay, as in clean.</summary>
    public bool KeepsHeaderCounts { get; init; }

    /// <summary>The header's next free ID after new IDs, with the top byte it had; null when none are given.</summary>
    public uint? NewNextId
    {
        get
        {
            if (NewKeys.Count == 0) return null;
            var next = LinkPlaces.U32(Bytes, 24 + 6 + 8);
            var last = Records.Select(r => NewKey(KeyOf(r))).Where(Own).Select(k => k.ID).DefaultIfEmpty().Max();
            return KeepsHeaderCounts && (next & 0xFFFFFF) is var low && (low is 0 or LinkPlaces.FirstModId || low > last) ? next : next & 0xFF000000 | last + 1;
        }
    }

    /// <summary>(--change-id) Whether a gap warning says that no master holds a record this edit puts into a master's range: that is what it is for.</summary>
    public bool Intended(string warning) => NewKeys.Any(k => !Own(k.Value) && k.Value.ModKey != k.Key.ModKey
        && warning.StartsWith($"{byKey[k.Key].Sig} {Move(byKey[k.Key].FormId):X8}: overridden record not found in any master", StringComparison.Ordinal));

    /// <summary>Puts the interior cells with a new ID into the block that ID asks for, in the new file's bytes.</summary>
    public byte[] PlaceCells(byte[] output, int start) =>
        Records.Where(r => r.Sig == "CELL" && NewKey(KeyOf(r)) != KeyOf(r)).ToDictionary(r => Move(r.FormId), r => NewKey(KeyOf(r)).ID) is { Count: > 0 } cells
            ? CopyRecords.PlaceCells(output, start, cells) : output;

    /// <summary>What Rewrite does with a record: its own number and its links as the new file has them; null when it stays as it is.</summary>
    public PluginEdit.RecordChange? Change(RawRecord rec) => !Moves ? null
        : new(Move(rec.FormId), MovedLinks(rec) is { Count: > 0 } moved ? body => CopyRecords.Renumber(body, moved, null, null) : null);

    /// <summary>What the diff proof has to know of the new list. CopyProof.Renumbered then reads each record again.</summary>
    public DiffAllowance Allow(DiffAllowance allow)
    {
        allow.MastersAdded.UnionWith(NewMasters.Except(Masters, StringComparer.OrdinalIgnoreCase));
        allow.OnamAdded.UnionWith(InOnam(now: true).Select(r => PluginEdit.DiffKey(Source.Ids, r.FormId)));
        allow.OnamRemoved.UnionWith(InOnam(now: false).Select(r => PluginEdit.DiffKey(Source.Ids, r.FormId)));
        // a link Mutagen doesn't know is a number or bytes to it, which rightly differ; a count or a rank it takes for a link into the first master seems to
        // name another record when that master is another one. CopyProof.Renumbered compares these records in the files
        bool otherFirst = !string.Equals(Source.Ids.List(Style.Full).FirstOrDefault(), now.List(Style.Full).FirstOrDefault(), StringComparison.OrdinalIgnoreCase);
        foreach (var rec in Records.Where(r => MovedLinks(r) is { Count: > 0 } moved && (moved.Any(p => p.Place.Unlisted) || otherFirst && (HiddenNumbers.Counts(r.Sig, Source.Records[KeyOf(r)].Fields).Count > 0 || Source.Ranks(Source.Records[KeyOf(r)]).Count > 0))))
            allow.Changed[KeyOf(rec) is var key && Own(key) ? new("", key.ID) : new(key.ModKey.FileName.String.ToLowerInvariant(), key.ID)] = "renumbered in a field Mutagen doesn't read as a link";
        return allow;
    }
}

/// <summary>`edit --add-master` and `edit --sort-masters`.</summary>
static class MasterList
{
    public const string Add = "--add-master", Sort = "--sort-masters";

    /// <summary>The plugin under the master list the options ask for. Throws EditRefusedException when it can't have it.</summary>
    /// <param name="add">the new masters' file names</param>
    /// <param name="folders">where the masters are, the Data folder last</param>
    public static RemasteredPlugin Plan(string inputPath, IReadOnlyList<string> add, bool sort, Func<string, string?> find, IReadOnlyList<string> folders)
    {
        var name = Path.GetFileName(inputPath);
        var self = SafeText.OneLine(name);
        var masters = PluginEdit.Layout(File.ReadAllBytes(inputPath)).Masters;
        RefuseUnreadable(self, masters, find);
        var list = masters.ToList();
        foreach (var m in add)
        {
            var shown = SafeText.OneLine(m);
            if (!GameData.IsPlainPluginName(m))
                throw new EditRefusedException($"{Add} {shown} isn't a plugin's file name.", "Give the file name alone, for example OtherMod.esm, and its folder with --masters-dir.");
            if (m.Equals(name, StringComparison.OrdinalIgnoreCase))
                throw new EditRefusedException($"{Add} {shown} is the plugin itself.", "Name another plugin.");
            if (list.Contains(m, StringComparer.OrdinalIgnoreCase))
                throw new EditRefusedException($"{shown} is {(masters.Contains(m, StringComparer.OrdinalIgnoreCase) ? $"a master of {self} already" : $"named by {Add} twice")}.", $"Leave out {(add.Count > 1 ? "that" : "the")} {Add}.");
            if (find(m) is not { } file || RawHeader.Read(file) == null)
                throw new EditRefusedException($"{Add} {shown} {(find(m) == null ? "isn't found" : "isn't a plugin")}.", "Give the folder that holds it with --masters-dir, or --data for the game's Data folder.");
            if (NeededBy(m, name, find) is { } needs)
                throw new EditRefusedException($"{(needs.Equals(m, StringComparison.OrdinalIgnoreCase) ? shown : $"{shown} needs {SafeText.OneLine(needs)}, which")} has {self} as a master, so {self} can't have {shown} as one: the game can't load two plugins that need each other.",
                    $"Leave out {Add} {shown}.");
            list.Add(m);
        }
        if (sort) list = Sorted(list, find);
        if (list.SequenceEqual(masters, StringComparer.OrdinalIgnoreCase))
            throw new EditRefusedException($"{self}'s masters are in order already ({string.Join(", ", masters.Select(SafeText.OneLine))}).", $"Leave out {Sort}.");

        var plugin = new RemasteredPlugin(inputPath, folders, find);
        plugin.SetMasters(list);
        plugin.FindLinks(folders, "edit", $"the new master list changes FormIDs of {self}", "sf-mod-check can't change this plugin's master list yet.");
        return plugin;
    }

    /// <summary>Refuses a plugin whose numbers can't be read: a master listed twice, or one that isn't found.</summary>
    /// <param name="so">what can't be done without it</param>
    internal static void RefuseUnreadable(string self, List<string> masters, Func<string, string?> find, string so = "its FormIDs can't be renumbered")
    {
        if (masters.GroupBy(m => m, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new EditRefusedException($"{self} lists its master {SafeText.OneLine(twice.Key)} twice, so its FormIDs can be read two ways.", "sf-mod-check can't take one of the two out yet.");
        if (masters.Find(m => find(m) == null) is { } missing)
            throw new EditRefusedException($"{self}'s master {SafeText.OneLine(missing)} isn't found, so {so}.",
                "Give the folder that holds it with --masters-dir, or --data for the game's Data folder.");
    }

    /// <summary>What the report says: each new master, the sorted list, and how many numbers changed with it.</summary>
    public static IEnumerable<EditChange> Changes(RemasteredPlugin plugin, bool sorted)
    {
        var added = plugin.NewMasters.Except(plugin.Masters, StringComparer.OrdinalIgnoreCase).ToList();
        int Moved(IEnumerable<uint> numbers) => numbers.Count(n => plugin.Move(n) != n);
        int records = Moved(plugin.Records.Select(r => r.FormId));
        var (links, voices) = plugin.Moved();
        var changes = added.Select(m => new EditChange(Add[2..], null, $"master {m} added")).ToList();
        if (sorted) changes.Add(new(Sort[2..], null, $"masters are now {string.Join(", ", plugin.NewMasters)}"));
        changes[^1] = changes[^1] with { What = $"{changes[^1].What}; {(records + links == 0 ? "no FormID changes" : $"renumbered {records} record IDs and {links} links")}{Voices(voices)}" };
        return changes;
    }

    internal static string Voices(int voices) => voices == 0 ? "" : $"; {voices} voice file number{(voices == 1 ? " has" : "s have")} the new place of {(voices == 1 ? "its" : "their")} plugin";

    /// <summary>The plugin that has `name` as a master: start itself or one of its masters, at any depth. Null when there is none.</summary>
    internal static string? NeededBy(string start, string name, Func<string, string?> find)
    {
        var (seen, open) = (new HashSet<string>(StringComparer.OrdinalIgnoreCase) { start }, new Queue<string>([start]));
        while (open.TryDequeue(out var next))
            foreach (var m in find(next) is { } file ? RawHeader.Read(file)?.Masters ?? [] : [])
            {
                if (m.Equals(name, StringComparison.OrdinalIgnoreCase)) return next;
                if (seen.Add(m)) open.Enqueue(m);
            }
        return null;
    }

    /// <summary>The masters in order: first the files the game always loads first, as it loads them, then the others as they are, with each one
    /// after its own masters. The official BlueprintShips files go last, where the game loads them.</summary>
    internal static List<string> Sorted(List<string> masters, Func<string, string?> find)
    {
        var sorted = new List<string>();
        var open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Put(string m)
        {
            if (!open.Add(m)) return;
            var its = RawHeader.Read(find(m)!)?.Masters ?? [];
            foreach (var before in masters.Where(x => its.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList()) Put(before);
            sorted.Add(m);
        }
        foreach (var m in masters.OrderBy(LoadOrderSetup.PlaceOf)) Put(m);
        return sorted;
    }
}
