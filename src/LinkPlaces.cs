// Where the links of a record are in its stored bytes (0.37.0; from PatchLinks, 0.36.1). Mutagen lists most links, and
// BuildKit's RecordCopy also knows the fields with links that Mutagen keeps as plain bytes, so nothing here repeats that list.
// A plugin's records are put into a small plugin of the same name and masters, and written again under another master list
// twice: by Mutagen alone and by RecordCopy. A number that changed is a link. Find does that under a master list
// where every number changes, so it sees every link. patch (PatchLinks) takes only Mutagen's links and this tool's lists from it, and asks BuildKit's list for the rest.
// Design: NOTES.md, "0.37.0", "Step 5, design of `copy`".
using System.Buffers.Binary;
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

static class LinkPlaces
{
    internal const uint FirstModId = 0x800;     // below it a number is nearly always a count, an index or an alias
    internal const uint FirstStandIn = 0xF00001;   // FormIDs for the records in the small plugins: far above any real record's
    const string ReferenceName = "sfmodcheck-links.esm";

    /// <summary>A record as the plugin file has it, without its EDID. Its fields are read on first use, so a damaged record
    /// fails on its own and not with its plugin's others.</summary>
    /// <param name="without">fields that are left out</param>
    internal sealed class Stored(BuildKit.RawRecord raw, IReadOnlySet<string>? without = null)
    {
        List<(string Sig, byte[] Data)>? fields;
        public string Sig => raw.Type;
        public uint Flags => raw.Flags;
        public ushort FormVersion => raw.FormVersion;
        public List<(string Sig, byte[] Data)> Fields => fields ??= raw.Subrecords().Where(s => s.Sig != "EDID" && without?.Contains(s.Sig) != true).ToList();
        public Stored Without(IReadOnlySet<string> sigs) => new(raw, sigs);
        /// <summary>The record with other fields, the EDID among them.</summary>
        public Stored With(Func<List<(string Sig, byte[] Data)>, List<(string Sig, byte[] Data)>> change) => new(raw.WithSubrecords(change(raw.Subrecords())), without);
        /// <summary>0.38.0: the fields of the components Mutagen doesn't know, with the marks around them, and all the others.</summary>
        public ILookup<bool, (string Sig, byte[] Data)> InUnknown => inUnknown ??= Split().ToLookup(f => f.Unknown, f => f.Field);
        ILookup<bool, (string Sig, byte[] Data)>? inUnknown;

        IEnumerable<(bool Unknown, (string Sig, byte[] Data) Field)> Split()
        {
            bool unknown = false;
            foreach (var f in Fields)
            {
                if (f.Sig == "BFCB") unknown = !ReadRepair.Knows(ReadRepair.ComponentName(f.Data));
                yield return (unknown, f);
                if (f.Sig == "BFCE") unknown = false;
            }
        }
    }

    internal static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));

    /// <summary>The number a plugin file stores for a record, or null when the record's file is neither the plugin nor one of
    /// its masters. Mutagen's own mapping, which RecordCopy uses too.</summary>
    internal static Func<string, uint, uint?> Numbers(string path, GameData game) => Numbers(PackageOf(path, game));

    internal static IReadOnlySeparatedMasterPackage PackageOf(string path, GameData game) =>
        SeparatedMasterPackage.Factory(GameRelease.Starfield, new ModPath(path), game.MasterStyles);

    static Func<string, uint, uint?> Numbers(IReadOnlySeparatedMasterPackage p) =>
        (file, id) => p.TryLookupModKey(ModKey.FromFileName(file), true, out var style, out var index) ? FormID.Factory(style, index, id).Raw : null;

    /// <summary>A plugin that holds a version of a record, read raw.</summary>
    internal sealed class Source
    {
        public readonly string Name;
        /// <summary>The plugin's file, or null for one held in memory.</summary>
        public readonly string? FilePath;
        public readonly List<string> Masters;
        public readonly Dictionary<FormKey, Stored> Records = new();
        /// <summary>Its masters as Mutagen maps them.</summary>
        public readonly IReadOnlySeparatedMasterPackage Package;
        /// <summary>The stored FormID of a record of its own, which shows how it stores those; null when it has none.</summary>
        public uint? OwnRecord { get { Scan(); return ownRecord; } }
        /// <summary>The number of record 0 for each index its own records are stored under. More than one when some are stored
        /// past the end of its master list, which Mutagen reads as its own.</summary>
        public HashSet<uint> OwnFirsts { get { Scan(); return ownFirsts!; } }
        uint? ownRecord;
        HashSet<uint>? ownFirsts;
        readonly Dictionary<string, Style> styles = new(StringComparer.OrdinalIgnoreCase);
        readonly IdMap ids;
        public IdMap Ids => ids;
        readonly Func<RawFile> open;
        readonly Func<string, string?> pathOf;
        readonly Func<string, uint, uint?> numbers;
        readonly Dictionary<string, HashSet<uint>> newRecords = new(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<(string File, uint Local)> factions = [], actors = [];

        public Source(PluginInfo plugin, LoadOrderSetup lo, GameData game) : this(plugin.FileName, plugin.Path, Opened(plugin, game), PathIn(lo.Plugins)) { }

        /// <param name="pathOf">the file of a master, by its name</param>
        public Source(string name, string path, IReadOnlySeparatedMasterPackage package, Func<string, string> pathOf)
            : this(name, () => new RawFile(path), RawHeader.Read(path)!.Style, GameData.HeaderMasters(path), package, pathOf) => FilePath = path;

        /// <param name="pathOf">the file of a master, or null when it isn't found</param>
        /// <param name="masterStyles">the masters' styles, when they are known already (diff goes on without a master)</param>
        public Source(string name, Func<RawFile> open, Style style, List<string> masters, IReadOnlySeparatedMasterPackage package, Func<string, string?> pathOf,
            IReadOnlyDictionary<string, Style>? masterStyles = null)
        {
            foreach (var (m, s) in masterStyles ?? new Dictionary<string, Style>()) styles[m] = s;
            Name = name;
            Masters = masters;
            this.open = open;
            this.pathOf = pathOf;
            styles[name] = style;
            ids = Map(name, masters);
            numbers = Numbers(Package = package);
        }

        internal static Func<string, string> PathIn(IReadOnlyList<PluginInfo> plugins) => file => plugins.First(p => p.FileName.Equals(file, StringComparison.OrdinalIgnoreCase)).Path;

        static IReadOnlySeparatedMasterPackage Opened(PluginInfo plugin, GameData game)
        {
            foreach (var m in GameData.HeaderMasters(plugin.Path)) game.Open(m);
            game.Open(plugin.FileName);
            return PackageOf(plugin.Path, game);
        }

        void Scan()
        {
            if (ownFirsts != null) return;
            var firsts = new HashSet<uint>();
            Walk(open, (_, r) =>
            {
                if (ids.DecodeAsRead(r.FormId).File != ids.Self) return;
                ownRecord ??= r.FormId;
                firsts.Add(FirstOf(r.FormId));
            });
            ownFirsts = firsts;
        }

        IdMap Map(string file, List<string> masters) => new(file, StyleOf(file), masters.Select(m => (m, StyleOf(m))));

        Style StyleOf(string file) => styles.TryGetValue(file, out var s) ? s : styles[file] = pathOf(file) is { } path ? RawHeader.Read(path)!.Style : Style.Full;

        static void Walk(Func<RawFile> open, Action<RawFile, RawRecord> each)
        {
            using var f = open();
            new RawWalker(f, deep: false, (_, _, _) => { }) { OnRecord = r => each(f, r) }.Walk();
        }

        /// <summary>The number of record 0 of the file a stored number belongs to.</summary>
        public static uint FirstOf(uint number) => number & ((number >> 24) switch { 0xFE => 0xFFFFF000, 0xFD => 0xFFFF0000, _ => 0xFF000000 });

        /// <summary>The number of a master's or its own record 0, as the plugin stores it.</summary>
        uint First(string file) => file == ids.Self && OwnRecord is { } own ? FirstOf(own) : numbers(file, 0)!.Value;

        /// <summary>The number the plugin stores for a record; null when its file is neither the plugin nor one of its masters.</summary>
        public uint? Number(string file, uint local) => numbers(file, local);

        /// <summary>Whether any of its links has another number in the patch.</summary>
        public bool MovesIn(Func<string, uint, uint?> inPatch) =>
            Masters.Any(m => inPatch(m, 0) != First(m)) || OwnFirsts.Any(f => inPatch(Name, 0) != f);

        /// <summary>The file and local ID a stored number means.</summary>
        public (string File, uint Local) Decode(uint number)
        {
            var (file, local, _, _) = ids.DecodeAsRead(number);
            return (file, IdMap.Mask(local, StyleOf(file)));
        }

        /// <summary>Whether the file a stored number points into has a record of its own there. A file that isn't found may have it.</summary>
        public bool Exists(string file, uint local)
        {
            if (!newRecords.TryGetValue(file, out var set))
            {
                bool self = file == ids.Self;
                var path = self ? null : pathOf(file);
                if (!self && path is null) return true;
                newRecords[file] = set = new();
                var map = self ? ids : Map(file, GameData.HeaderMasters(path!));
                Walk(self ? open : () => new RawFile(path!), (_, r) =>
                {
                    var d = map.DecodeAsRead(r.FormId);
                    if (d.File != map.Self) return;
                    var id = IdMap.Mask(d.Local, map.SelfStyle);
                    set.Add(id);
                    if (r.Sig is "FACT" or "NPC_") (r.Sig == "FACT" ? factions : actors).Add((file.ToUpperInvariant(), id));
                });
            }
            return set.Contains(local);
        }

        /// <summary>Whether the second number of an item's owner (COED) is a link. An actor has a global variable there, and a faction a rank, which Mutagen
        /// gives as a link when another plugin has the faction. Null when the owner is neither, so nobody knows. -1 is never a link.</summary>
        public bool? OwnersSecondIsLink(byte[] coed)
        {
            if (coed.Length < 8) return null;
            if (U32(coed, 0) == 0 || U32(coed, 4) is 0 or uint.MaxValue) return false;
            var (file, local) = Decode(U32(coed, 0));
            Exists(file, local);   // reads the file's records
            var owner = (file.ToUpperInvariant(), local);
            return actors.Contains(owner) ? true : factions.Contains(owner) ? false : null;
        }

        /// <summary>The ranks of a record's item owners, as the records Mutagen takes them for.</summary>
        public HashSet<FormKey> Ranks(Stored record) => record.Fields.Where(f => f.Sig == "COED" && f.Data.Length >= 8 && U32(f.Data, 4) != 0 && OwnersSecondIsLink(f.Data) is not true)
            .Select(f => ids.DecodeAsRead(U32(f.Data, 4))).Select(d => new FormKey(ModKey.FromFileName(d.File), d.Local)).ToHashSet();

        /// <summary>The last ID that the file a stored number points into can have.</summary>
        public uint LastId(uint number) => IdMap.Mask(0xFFFFFF, StyleOf(ids.DecodeAsRead(number).File));

        /// <summary>Whether a number is in the light or medium form. Such a plugin can use every ID from 000001 on.</summary>
        internal static bool InShortForm(uint number) => number >> 24 is 0xFD or 0xFE;

        /// <summary>Whether a stored number is that of a record that exists. An index past the end of the master list means the
        /// plugin itself, but counts only when it stores its own records so: nearly every float is such a number.</summary>
        /// <param name="low">also a record with an ID below 000800</param>
        /// <param name="small">also a full plugin's ID below 000800, when that plugin's digits stand in front of it</param>
        public bool MayBeLink(uint number, bool low = false, bool small = false)
        {
            var (file, local) = Decode(number);
            return (low || local >= FirstModId || InShortForm(number) || small && number >> 24 != 0) && (file != Name || OwnFirsts.Contains(FirstOf(number))) && Exists(file, local);
        }

        /// <summary>The numbers in a record that may name records of the plugin's own in the full form, in a light or medium plugin that stores
        /// its records in its own form. Seen in plugins that a tool converted to medium or light (snap links, the navmesh
        /// map); the game's own plugins don't have such snap links.</summary>
        public HashSet<uint> InFullForm(Stored record)
        {
            var found = new HashSet<uint>();
            if (ids.SelfStyle == Style.Full || OwnRecord is not { } own || ids.Decode(own).Written == Style.Full) return found;
            uint first = (uint)ids.List(Style.Full).Count << 24;
            foreach (var (_, data) in record.Fields)
                for (int s = 0; s + 4 <= data.Length; s++)
                    if (U32(data, s) is var number && FirstOf(number) == first && (number - first) is >= FirstModId and var local
                        && IdMap.Mask(local, ids.SelfStyle) == local && !found.Contains(number) && Exists(Name, local)) found.Add(number);
            return found;
        }

        /// <summary>Whether a line of a light or medium plugin has a voice file number that names the plugin by its place among the full masters.</summary>
        public bool OwnVoice(Stored record) => ids.SelfStyle != Style.Full && record.Fields.Any(f =>
            HiddenNumbers.HasVoice(record.Sig, f.Sig, f.Data) && HiddenNumbers.VoiceOf(U32(f.Data, HiddenNumbers.VoiceAt), ids) == ids.Self);

        public void Load(List<FormKey> keys)
        {
            var want = keys.ToLookup(k => k.ID);
            Walk(open, (f, r) =>
            {
                var (file, local, _, _) = ids.DecodeAsRead(r.FormId);
                var k = want[file == ids.Self ? IdMap.Mask(local, ids.SelfStyle) : local]
                    .FirstOrDefault(k => k.ModKey.FileName.String.Equals(file, StringComparison.OrdinalIgnoreCase));
                if (k.IsNull) return;
                Records[k] = new(new(r.Sig, r.FormId, r.Flags, f.Span(r.Offset, 24 + (int)r.Size).ToArray()));
            });
        }

        /// <summary>Loads records whose places in the file are known.</summary>
        public void Load(IEnumerable<(FormKey Key, RecInfo At)> records)
        {
            using var f = open();
            foreach (var (k, r) in records)
                Records[k] = new(new(r.Sig, r.FormId, r.Flags, f.Span(r.Offset, 24 + (int)BitConverter.ToUInt32(f.Span(r.Offset + 4, 4))).ToArray()));
        }

        /// <summary>The file and first number the stand-in records take: a full master, so they count as changed copies of its records.</summary>
        public (string File, uint First) StandIns()
        {
            var full = Masters.FirstOrDefault(m => StyleOf(m) == Style.Full);
            if (full is null && ids.SelfStyle != Style.Full) throw new InvalidOperationException($"{Name} has no full master");
            return (full ?? Name, First(full ?? ids.Self));
        }
    }

    /// <summary>A record written under another master list: its fields as Mutagen writes them and as RecordCopy does (null when that
    /// one can't take the record, or can't place the links of a field), and the links Mutagen lists in it. Unsure: numbers in the full form that RecordCopy can't tell from a link.
    /// In Right a number changes only where RecordCopy or Mutagen knows that a link sits (Rewritten.Marked).</summary>
    internal sealed record Both(List<(string Sig, byte[] Data)>? Mutagens, List<(string Sig, byte[]? Data)>? Right, HashSet<FormKey> Listed)
    {
        public HashSet<uint> Unsure { get; init; } = [];
        /// <summary>Why Mutagen can't list the record's links; null when it can.</summary>
        public string? Unread { get; init; }
        /// <summary>The numbers of the links that Mutagen wrote.</summary>
        public HashSet<uint> Moved { get; init; } = [];
    }

    /// <summary>The records of one plugin, written under another master list by RecordCopy and by Mutagen alone.</summary>
    /// <param name="order">the master list: every master of the plugin and the plugin itself are in it</param>
    /// <param name="withLinks">whether Both.Listed is filled (patch doesn't need it)</param>
    internal sealed class Rewritten(Source source, GameData game, IReadOnlyList<string> order, string work, string command, bool withLinks)
    {
        internal static readonly HashSet<string> InCell = ["REFR", "ACHR", "NAVM", "PGRE", "PHZD", "PMIS", "PARW", "PBAR", "PBEA", "PCON", "PFLA"];
        static readonly HashSet<string> InQuest = ["DIAL", "SCEN", "DLBR"];
        int folders;

        public Dictionary<FormKey, Both> Run()
        {
            var found = new Dictionary<FormKey, Both>();
            // RecordCopy takes no navmeshes, navmesh maps or worldspaces, so those go through Mutagen alone. So does a plugin with its own
            // records under more than one index: RecordCopy knows one of them, and leaves a link with another as it was.
            Write(source.Records.Where(r => r.Value.Sig is not ("NAVM" or "NAVI" or "WRLD")).Select(r => r.Key).ToList(), source.OwnFirsts.Count <= 1, found);
            Write(source.Records.Where(r => r.Value.Sig is "NAVM" or "NAVI" or "WRLD").Select(r => r.Key).ToList(), false, found);
            FullForm(found.Where(f => f.Value.Right != null && source.InFullForm(source.Records[f.Key]).Count > 0).Select(f => f.Key).ToList(), found);
            var numbers = Numbering();
            foreach (var (k, both) in found.Where(f => f.Value.Right != null).ToList())
                found[k] = both with { Right = both.Right!.Select((f, i) => (f.Sig, f.Data is { } data && InDoubt(source.Records[k], i, data, both, numbers) ? null : f.Data)).ToList() };
            return found;
        }

        /// <summary>A record as RecordCopy gets it. RecordCopy knows some links by their place. For the links Mutagen lists it looks for their numbers at
        /// every byte, so it also changes an object's bounds that happen to be such a number. So each link Mutagen wrote gets a number that stands nowhere
        /// else in the record, and what RecordCopy changes then, it knows by the place.</summary>
        /// <returns>the fields, and the places that have another number in them</returns>
        (List<(string Sig, byte[] Data)> Fields, List<(int Field, int At)> Places) Marked(Stored record, List<(string Sig, byte[] Data)> mutagens, Func<string, uint, uint?> numbers)
        {
            var (fields, places, marks, free) = (record.Fields.ToList(), new List<(int, int)>(), new Dictionary<uint, uint>(), new Dictionary<uint, (HashSet<uint> Taken, uint Next)>());
            var written = Aligned(source, record.Fields, mutagens, numbers);
            for (int i = 0; i < fields.Count; i++)
            {
                var (sig, data) = record.Fields[i];
                if (written[i] is not { } its || its.AsSpan().SequenceEqual(data)) continue;
                var made = data.ToArray();
                for (int s = 0; s + 4 <= data.Length; s++)
                {
                    if (!IsMoved(source, data, its, s, numbers)) continue;
                    BinaryPrimitives.WriteUInt32LittleEndian(made.AsSpan(s), Mark(U32(data, s)));
                    places.Add((i, s));
                    s += 3;
                }
                fields[i] = (sig, made);
            }
            return (fields, places);

            // a number of the same plugin in the same form, from its last ID down; the same link has the same one everywhere
            uint Mark(uint number)
            {
                if (marks.TryGetValue(number, out var mark)) return mark;
                uint first = Source.FirstOf(number);
                if (!free.TryGetValue(first, out var its))
                    its = (record.Fields.SelectMany(f => Enumerable.Range(0, Math.Max(0, f.Data.Length - 3)).Select(s => U32(f.Data, s))).Where(n => Source.FirstOf(n) == first).ToHashSet(), first | source.LastId(number));
                while (its.Taken.Contains(its.Next)) its.Next--;
                if (its.Next - first < FirstModId) throw new InvalidOperationException("it links to more records of one plugin than the check has numbers for");
                free[first] = (its.Taken, its.Next - 1);
                return marks[number] = its.Next;
            }
        }

        /// <summary>RecordCopy's fields for a marked record, with the marked links' own new numbers. Null for a field where it changed a number that
        /// Mutagen still lists: that can be a link, or bytes that are the same.</summary>
        List<(string Sig, byte[]? Data)> Unmarked(Stored record, (List<(string Sig, byte[] Data)> Fields, List<(int Field, int At)> Places) marked, List<(string Sig, byte[] Data)> written, HashSet<FormKey> listed, Func<string, uint, uint?> numbers)
        {
            var its = marked.Places.ToLookup(p => p.Field, p => p.At);
            return record.Fields.Select((f, i) =>
            {
                if (written[i].Data is not { } copied || copied.Length != f.Data.Length) return (f.Sig, written[i].Data);
                var (data, known, placed) = (copied.ToArray(), new bool[copied.Length], HiddenNumbers.Links(record.Sig, f.Sig, f.Data) != null);
                foreach (var at in its[i])
                {
                    var (file, local) = source.Decode(U32(f.Data, at));
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), numbers(file, local)!.Value);
                    known.AsSpan(at, 4).Fill(true);
                }
                for (int s = 0; s + 4 <= data.Length; s++)
                    if (!placed && !known.AsSpan(s, 4).Contains(true) && IsMoved(source, f.Data, data, s, numbers) && source.Decode(U32(f.Data, s)) is var (file, local) && listed.Contains(new FormKey(ModKey.FromFileName(file), local)))
                        return (f.Sig, null);
                return (f.Sig, (byte[]?)data);
            }).ToList();
        }

        /// <summary>Whether a field has the number of a link that Mutagen wrote elsewhere in the record, at a place that neither writer knows. It can be a
        /// link, or bytes that are the same: nobody can tell.</summary>
        bool InDoubt(Stored record, int i, byte[] right, Both both, Func<string, uint, uint?> numbers)
        {
            var (sig, data) = record.Fields[i];
            if (HiddenNumbers.LinksKnown(record.Sig, sig, data) || HiddenNumbers.Links(record.Sig, sig, data) != null) return false;
            var known = new bool[data.Length];
            for (int s = 0; s + 4 <= data.Length; s++) if (IsMoved(source, data, right, s, numbers)) known.AsSpan(s, 4).Fill(true);
            if (HiddenNumbers.HasVoice(record.Sig, sig, data)) known.AsSpan(HiddenNumbers.VoiceAt, 4).Fill(true);
            for (int s = 0; s + 4 <= data.Length; s++)
                if (!known.AsSpan(s, 4).Contains(true) && U32(data, s) is var number && both.Moved.Contains(number) && source.MayBeLink(number, small: true)) return true;
            return false;
        }

        /// <summary>RecordCopy knows the form of the plugin's own numbers from one record of it, and leaves a link in the other form as it was. So
        /// these records go through it again with that record in the full form, and the links it changes then are put into the first result.</summary>
        void FullForm(List<FormKey> keys, Dictionary<FormKey, Both> found)
        {
            if (keys.Count == 0) return;
            try
            {
                var numbers = Numbering();
                var marked = keys.ToDictionary(k => k, k => Marked(source.Records[k], found[k].Mutagens!, numbers));
                var (donor, standIns) = Donor(keys, inFullForm: true, marked.ToDictionary(m => m.Key, m => m.Value.Fields));
                var written = Copies(donor, keys, standIns, out var listed);
                var records = RawPlugin.Read(written).ByFormId();
                foreach (var k in keys)
                {
                    var (stored, own) = (source.Records[k].Fields, source.InFullForm(source.Records[k]));
                    var fields = Unmarked(source.Records[k], marked[k], TraversalPieces.Join(source.Records[k].Sig, marked[k].Fields, records[numbers(standIns[k].ModKey.FileName, standIns[k].ID)!.Value].Subrecords()), listed[standIns[k]], numbers);
                    var right = found[k].Right!.ToList();
                    for (int i = 0; i < stored.Count; i++)
                    {
                        if (right[i].Data is not { } its) continue;
                        if (fields[i].Data is not { } now) { right[i] = (right[i].Sig, null); continue; }
                        var (was, data) = (stored[i].Data, its.ToArray());
                        if (now.Length != was.Length || data.Length != was.Length) continue;
                        for (int s = 0; s + 4 <= was.Length; s++)
                            if (U32(was, s) is var number && own.Contains(number) && U32(now, s) != number && U32(data, s) == number && U32(now, s) == numbers(source.Name, source.Decode(number).Local))
                                now.AsSpan(s, 4).CopyTo(data.AsSpan(s));
                        right[i] = (right[i].Sig, data);
                    }
                    found[k] = found[k] with { Right = right };
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                if (keys.Count > 1)
                {
                    FullForm(keys[..(keys.Count / 2)], found);
                    FullForm(keys[(keys.Count / 2)..], found);
                    return;
                }
                Log.Write($"{command}: {source.Name}'s copy of {keys[0]} can't be checked for links in the full form: {e.GetType().Name}: {SafeText.OneLine(e.Message)}");
                found[keys[0]] = found[keys[0]] with { Right = null, Unsure = source.InFullForm(source.Records[keys[0]]) };
            }
        }

        /// <summary>The numbers under the master list: any plugin written with it gives them.</summary>
        public Func<string, uint, uint?> Numbering()
        {
            if (numbering != null) return numbering;
            var probe = Path.Combine(Folder(), ReferenceName);
            Save(BuildKit.Plugin.New(ReferenceName, PluginStyle.Full, "sf-mod-check", ""), Path.GetDirectoryName(probe)!);
            return numbering = Numbers(probe, game);
        }
        Func<string, uint, uint?>? numbering;

        HashSet<FormKey> Listed(IMajorRecordGetter r)
        {
            try { return r.EnumerateFormLinks(iterateNestedRecords: false).Where(l => !l.IsNull).Select(l => l.FormKey).ToHashSet(); }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                Log.Write($"{command}: {source.Name}: the links of a {r.GetType().Name} can't be listed: {SafeText.OneLine(e.Message)}");
                return [];
            }
        }
        string Folder() => Directory.CreateDirectory(Path.Combine(work, $"{++folders}")).FullName;

        /// <summary>Writes these records both ways. When that fails, each half on its own, so one record can't take the others with it.</summary>
        void Write(List<FormKey> keys, bool copy, Dictionary<FormKey, Both> found)
        {
            if (keys.Count == 0) return;
            try
            {
                var (donor, standIns) = Donor(keys);
                var mutagens = Mutagens(donor, out var listed);
                var numbers = Numbering();
                var a = RawPlugin.Read(mutagens).ByFormId();
                uint Id(FormKey k) => numbers(standIns[k].ModKey.FileName, standIns[k].ID)!.Value;
                foreach (var k in keys) found[k] = new(a[Id(k)].Subrecords(), null, listed.GetValueOrDefault(standIns[k]) ?? []);
                if (!copy) return;
                var marked = keys.ToDictionary(k => k, k => Marked(source.Records[k], found[k].Mutagens!, numbers));
                var b = RawPlugin.Read(Copies(Donor(keys, fields: marked.ToDictionary(m => m.Key, m => m.Value.Fields)).Path, keys, standIns, out var still)).ByFormId();
                foreach (var k in keys)
                {
                    var record = source.Records[k];
                    var right = Unmarked(record, marked[k], TraversalPieces.Join(record.Sig, marked[k].Fields, b[Id(k)].Subrecords()), still[standIns[k]], numbers);
                    found[k] = found[k] with
                    {
                        Right = right.Select((f, i) => (f.Sig, f.Data is null ? null : Corrected(record, i, f.Data, numbers))).ToList(),
                        Moved = marked[k].Places.Select(p => U32(record.Fields[p.Field].Data, p.At)).ToHashSet(),
                    };
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                if (keys.Count > 1)
                {
                    Write(keys[..(keys.Count / 2)], copy, found);
                    Write(keys[(keys.Count / 2)..], copy, found);
                    return;
                }
                Log.Write($"{command}: {source.Name}'s copy of {keys[0]} can't be checked for links with {(copy ? "RecordCopy" : "Mutagen")}: {e.GetType().Name}: {SafeText.OneLine(e.Message)}");
                if (copy)
                {
                    Write(keys, false, found);
                    found[keys[0]] = found[keys[0]] with { Unsure = source.InFullForm(source.Records[keys[0]]) };
                }
                else found[keys[0]] = new(null, null, ListedPastUnknown(keys[0], out var unread)) { Unread = unread };
            }
        }

        /// <summary>0.38.0: the links Mutagen lists in a record that has a component it doesn't know, without that component; none when
        /// it can't read the record for another reason. Nothing shows where they are, so PlacesOf counts those it can't find as Unplaced.</summary>
        /// <param name="unread">why that other reason stops it</param>
        HashSet<FormKey> ListedPastUnknown(FormKey key, out string? unread)
        {
            unread = null;
            if (source.Records[key].Sig == "GMST") return [];   // Mutagen needs its EditorID, which the stand-in hasn't got; it has no links
            if (!withLinks) return [];
            try
            {
                var (donor, standIns) = Donor([key]);
                using var mod = ReadRepair.PastUnknown(donor, ModKey.FromFileName(source.Name), game.ReadParams());
                if (mod != null) return mod.EnumerateMajorRecords().Where(r => r.FormKey == standIns[key]).Select(Listed).FirstOrDefault() ?? [];
                using var plain = DataFolder.Open(donor, game.ReadParams());
                try { _ = plain.EnumerateMajorRecords().First(r => r.FormKey == standIns[key]).EnumerateFormLinks(iterateNestedRecords: false).Count(); }
                catch (Exception e) when (Fatal.Recoverable(e)) { unread = e.Message; }
                return [];
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                Log.Write($"{command}: {source.Name}: the links of {key} can't be listed without its component: {SafeText.OneLine(e.Message)}");
                return [];
            }
        }

        /// <summary>RecordCopy's bytes of a field, with the numbers it doesn't know (HiddenNumbers) as they must be; null when nobody can place them.</summary>
        byte[]? Corrected(Stored record, int i, byte[] copied, Func<string, uint, uint?> numbers)
        {
            var (sig, data) = record.Fields[i];
            if (HiddenNumbers.Misfit(record.Sig, sig, data)) return null;
            byte[] made;
            if (HiddenNumbers.InCondition(sig, data) is { Count: > 0 } parameters)
            {
                made = copied.ToArray();
                foreach (var at in parameters)
                    if (source.Decode(U32(data, at)) is var (file, local) && numbers(file, local) is { } number) BinaryPrimitives.WriteUInt32LittleEndian(made.AsSpan(at), number);
                return made;
            }
            if (HiddenNumbers.Links(record.Sig, sig, data) is { } links)
            {
                made = data.ToArray();
                foreach (var at in links.Where(at => U32(data, at) != 0))
                    if (source.Decode(U32(data, at)) is var (file, local) && numbers(file, local) is { } number) BinaryPrimitives.WriteUInt32LittleEndian(made.AsSpan(at), number);
                return made;
            }
            if (!HiddenNumbers.HasVoice(record.Sig, sig, data)) return copied;
            made = copied.ToArray();
            var voice = U32(data, HiddenNumbers.VoiceAt);
            BinaryPrimitives.WriteUInt32LittleEndian(made.AsSpan(HiddenNumbers.VoiceAt),
                HiddenNumbers.VoiceOf(voice, source.Ids) is { } its && numbers(its, 0) is { } first ? HiddenNumbers.Voice(voice, first) : voice);
            return made;
        }

        void Save(StarfieldMod mod, string folder) => PluginWriter.Write(mod, folder, game, new WriteOptions
        {
            Masters = order.Select(m => ModKey.FromFileName(m)).ToList(),
            GapCheck = false,
        });

        string Mutagens(string donor, out Dictionary<FormKey, HashSet<FormKey>> listed)
        {
            var mod = BuildKit.Plugin.New(ReferenceName, PluginStyle.Full, "sf-mod-check", "");
            using var from = game.OpenPlugin(donor);
            listed = !withLinks ? [] : from.EnumerateMajorRecords().ToDictionary(r => r.FormKey, Listed);
            foreach (var b in from.Cells) mod.Cells.Records.Add(b.DeepCopy());
            foreach (var q in from.Quests) mod.Quests.Add(q.DeepCopy());
            foreach (var r in from.EnumerateMajorRecords().Where(r => r is not (ICellGetter or IPlacedGetter or INavigationMeshGetter or IQuestGetter or IDialogTopicGetter or IDialogResponsesGetter or ISceneGetter or IDialogBranchGetter)))
            {
                var made = (IMajorRecord)r.DeepCopy();
                (((IMod)mod).TryGetTopLevelGroup(made.GetType()) ?? throw new InvalidOperationException($"no top-level group for {made.GetType().Name}")).AddUntyped(made);
            }
            var folder = Folder();
            Save(mod, folder);
            return Path.Combine(folder, ReferenceName);
        }

        /// <param name="listed">the links Mutagen lists in each record of the donor: RecordCopy looks for their numbers at every byte</param>
        string Copies(string donor, List<FormKey> keys, Dictionary<FormKey, FormKey> standIns, out Dictionary<FormKey, HashSet<FormKey>> listed)
        {
            var mod = BuildKit.Plugin.New(ReferenceName, PluginStyle.Full, "sf-mod-check", "");
            var (cell, quest, topic) = Parents();
            var list = new List<CopyRecord>();
            foreach (var k in keys)
            {
                var sig = source.Records[k].Sig;
                list.Add(new(standIns[k], sig, null, InCell.Contains(sig) ? cell : InQuest.Contains(sig) ? quest : sig == "INFO" ? topic : null));
            }
            if (list.Any(r => r.Parent == cell)) list.Add(new(cell, "CELL", null));
            if (list.Any(r => r.Parent == topic)) list.Add(new(topic, "DIAL", null, quest));
            if (list.Any(r => r.Parent == quest)) list.Add(new(quest, "QUST", null));
            RecordCopy.Override(mod, game, donor, list, order.Select(m => ModKey.FromFileName(m)));
            var its = mod.EnumerateMajorRecords().DistinctBy(r => r.FormKey).ToDictionary(r => r.FormKey);
            listed = keys.ToDictionary(k => standIns[k], k => Listed(its[standIns[k]]));
            var folder = Folder();
            Save(mod, folder);
            return Path.Combine(folder, ReferenceName);
        }

        (FormKey Cell, FormKey Quest, FormKey Topic) Parents()
        {
            var file = ModKey.FromFileName(source.StandIns().File);
            return (new(file, FirstStandIn), new(file, FirstStandIn + 1), new(file, FirstStandIn + 2));
        }

        /// <summary>A small plugin with the source's name, masters and these records under stand-in FormIDs, without their
        /// EditorIDs: placed objects and navmeshes in one cell, topics, scenes and branches in one quest, lines in one topic. A record of the
        /// source's own shows RecordCopy how it stores those.</summary>
        /// <param name="fields">for RecordCopy: each record's fields (Marked). Long traversal fields are cut as TraversalPieces does</param>
        (string Path, Dictionary<FormKey, FormKey> StandIns) Donor(List<FormKey> keys, bool inFullForm = false, Dictionary<FormKey, List<(string Sig, byte[] Data)>>? fields = null)
        {
            var ownRecord = inFullForm && source.OwnRecord is { } number ? (uint)source.Ids.List(Style.Full).Count << 24 | source.Decode(number).Local : source.OwnRecord;
            var (file, first) = source.StandIns();
            var standIns = keys.Select((k, i) => (k, At: new FormKey(ModKey.FromFileName(file), FirstStandIn + 3 + (uint)i))).ToDictionary(x => x.k, x => x.At);
            byte[] Bytes(FormKey k) => Record(source.Records[k].Sig, first | standIns[k].ID, source.Records[k].FormVersion, fields is null ? source.Records[k].Fields : TraversalPieces.Split(source.Records[k].Sig, fields[k]));
            byte[] All(Func<string, bool> of) => keys.Where(k => of(source.Records[k].Sig)).SelectMany(Bytes).ToArray();
            static byte[] Label(uint id) => BitConverter.GetBytes(id);
            var (cell, quest, topic) = (first | FirstStandIn, first | FirstStandIn + 1, first | FirstStandIn + 2);
            using var ms = new MemoryStream();
            var header = Header();
            ms.Write(header);
            var placed = All(InCell.Contains);
            if (placed.Length > 0 || keys.Any(k => source.Records[k].Sig == "CELL"))
                ms.Write(Group("CELL"u8, 0, Group(Label(0), 2, Group(Label(0), 3, [.. All(s => s == "CELL"), .. Record("CELL", cell, 582, []),
                    .. Group(Label(cell), 6, Group(Label(cell), 9, placed))]))));
            var (inQuest, lines) = (All(InQuest.Contains), All(s => s == "INFO"));
            if (inQuest.Length + lines.Length > 0 || keys.Any(k => source.Records[k].Sig == "QUST"))
                ms.Write(Group("QUST"u8, 0, [.. All(s => s == "QUST"), .. Record("QUST", quest, 582, []),
                    .. Group(Label(quest), 10, [.. inQuest, .. Record("DIAL", topic, 582, []), .. Group(Label(topic), 7, lines)])]));
            var top = keys.Select(k => source.Records[k].Sig).Where(s => !InCell.Contains(s) && !InQuest.Contains(s) && s is not ("CELL" or "QUST" or "INFO"));
            if (ownRecord != null) top = top.Append("KYWD");
            foreach (var sig in top.Distinct().ToList())
                ms.Write(Group(Encoding.Latin1.GetBytes(sig), 0, [.. All(s => s == sig), .. sig == "KYWD" && ownRecord is { } own ? Record("KYWD", own, 582, []) : []]));
            var path = Path.Combine(Folder(), source.Name);
            File.WriteAllBytes(path, ms.ToArray());
            return (path, standIns);
        }

        // The source's own header, but for the flag that says its text is in string files.
        byte[] Header()
        {
            var bytes = RawPlugin.ReadGroups(source.FilePath!, new HashSet<string>()).Header.Bytes.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), U32(bytes, 8) & ~Flags.Localized);
            return bytes;
        }

        static byte[] Record(string sig, uint id, ushort formVersion, List<(string Sig, byte[] Data)> fields)
        {
            var bytes = new byte[24];
            Encoding.Latin1.GetBytes(sig).CopyTo(bytes, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), id);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), formVersion);
            return new BuildKit.RawRecord(sig, id, 0, bytes).WithSubrecords(fields).Bytes;
        }

        static byte[] Group(ReadOnlySpan<byte> label, int type, byte[] content)
        {
            var bytes = new byte[24 + content.Length];
            "GRUP"u8.CopyTo(bytes);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length);
            label.CopyTo(bytes.AsSpan(8));
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), type);
            content.CopyTo(bytes, 24);
            return bytes;
        }
    }

    /// <summary>A link in a record: its field (from 0, the EDID not counted; -1 when nothing shows where it is), its place in
    /// it, its number, and the record it names. Unlisted: Mutagen doesn't know it. Text: how many bytes the number takes as text, 0 for a stored number.
    /// Voice: no link but a line's voice file number (HiddenNumbers), whose top byte is the place of File; File is "" when it names no plugin.
    /// Sound: the plugins that number can mean, FE and FD included; null when there are none.</summary>
    internal readonly record struct Place(int Field, int At, uint Number, string File, uint Local, bool Unlisted = false, int Text = 0, bool Voice = false, VoiceFile? Sound = null);

    /// <param name="Links">the record's links</param>
    /// <param name="Unplaced">numbers that may be links: a copy that would have to change one can't be written</param>
    internal sealed record Found(List<Place> Links, List<Place> Unplaced)
    {
        /// <summary>Why Mutagen can't list the record's links; null when it can.</summary>
        public string? Unread { get; init; }
    }

    /// <summary>For a command that compares two plugins' copies of a record, or two versions of one plugin: whether the stored fields say the same.
    /// Every link has to name the same record (a voice file number the same file), whatever its number, and all else has to be the same bytes. Null when
    /// one of the two has a number that may be a link (Unplaced). The links come from Find, once for each plugin.</summary>
    /// <param name="fileOf">the name a file of the first copy has for the second one, when a file was renamed</param>
    internal static bool? Same(Stored a, Found linksA, Stored b, Found linksB, Func<string, string>? fileOf = null)
    {
        if (linksA.Unplaced.Count + linksB.Unplaced.Count > 0) return null;
        if (!a.Fields.Select(f => f.Sig).SequenceEqual(b.Fields.Select(f => f.Sig))) return false;
        var (inA, inB) = (linksA.Links.ToLookup(p => p.Field), linksB.Links.ToLookup(p => p.Field));
        for (int i = 0; i < a.Fields.Count; i++)
        {
            var (x, y) = (Cut(a.Fields[i].Data, inA[i]), Cut(b.Fields[i].Data, inB[i]));
            if (x.Between.Count != y.Between.Count || !x.Between.Zip(y.Between).All(p => p.First.AsSpan().SequenceEqual(p.Second))) return false;
            if (!x.Links.Zip(y.Links).All(p => p.First.Local == p.Second.Local && p.First.Voice == p.Second.Voice && SameFile(p.First, p.Second))) return false;
        }
        return true;

        // File first: a caller can have given it another name. It is "" for a voice file number with FE or FD
        bool SameFile(Place x, Place y) =>
            (fileOf?.Invoke(x.File) ?? x.File).Equals(y.File, StringComparison.OrdinalIgnoreCase) && (x.File != "" || x.Sound == null || y.Sound == null)
            || x.Sound is { } its && y.Sound is { } other && (fileOf == null ? its : its.Renamed(fileOf)).Equals(other);

        // the bytes between the links; a number in a perk's text can have another length
        static (List<byte[]> Between, List<Place> Links) Cut(byte[] data, IEnumerable<Place> places)
        {
            var (rest, links, end) = (new List<byte[]>(), places.OrderBy(p => p.At).ToList(), 0);
            foreach (var p in links)
            {
                rest.Add(data[end..p.At]);
                end = p.At + (p.Text > 0 ? p.Text : 4);
            }
            rest.Add(data[end..]);
            return (rest, links);
        }
    }

    // two medium ones: with one, the third byte of a medium number would change as the top byte of a full one does, and the number one byte before
    // a link could be read as a link too
    static readonly (string Name, PluginStyle Style)[] InFront =
        [("sfmodcheck-full.esm", PluginStyle.Full), ("sfmodcheck-medium.esm", PluginStyle.Medium), ("sfmodcheck-medium2.esm", PluginStyle.Medium), ("sfmodcheck-light.esm", PluginStyle.Light)];

    /// <summary>Opens a plugin whose masters are all in these folders.</summary>
    internal static Source Open(string path, IReadOnlyList<string> folders)
    {
        using var game = new GameData(folders[^1], folders.SkipLast(1));
        foreach (var m in GameData.HeaderMasters(path)) game.Open(m);
        game.Open(Path.GetFileName(path));
        return new(Path.GetFileName(path), path, PackageOf(path, game), m => EditProof.MasterFinder(folders)(m)!);
    }

    /// <summary>The links of these records of a plugin.</summary>
    /// <param name="folders">where the plugin and its masters are, the first one first</param>
    /// <param name="command">for the log and the work folder's name</param>
    internal static Dictionary<FormKey, Found> Find(string path, IReadOnlyList<string> folders, List<FormKey> keys, string command)
    {
        var source = Open(path, folders);
        source.Load(keys);
        var work = WorkFolders.New(command);
        try { return PatchCommand.Quietly(() => Find(source, folders, work, command)); }
        finally
        {
            try { Directory.Delete(work, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"{command}: {work} can't be deleted: {e.Message}"); }
        }
    }

    /// <summary>The number in the whole record of each field that a Place counts: all but the EDID.</summary>
    internal static List<int> FieldNumbers(IEnumerable<string> types) => types.Select((t, i) => (t, i)).Where(f => f.t != "EDID").Select(f => f.i).ToList();

    /// <summary>The links of the source's loaded records. Made-up masters of each style go in front of the source's own, so
    /// every number changes.</summary>
    /// <param name="folders">where the source and its masters are, the first one first</param>
    internal static Dictionary<FormKey, Found> Find(Source source, IReadOnlyList<string> folders, string work, string command)
    {
        var front = Directory.CreateDirectory(Path.Combine(work, "front")).FullName;
        foreach (var (name, style) in InFront)
        {
            var mod = BuildKit.Plugin.New(name, style, "sf-mod-check", "");
            mod.Keywords.AddNew("InFront");
            using var none = new GameData(front);
            PluginWriter.Write(mod, front, none, new WriteOptions { GapCheck = false });
        }
        using var game = new GameData(folders[^1], [front, .. folders.SkipLast(1)]);
        List<string> order = [.. InFront.Select(m => m.Name), .. source.Masters, source.Name];
        foreach (var m in order) game.Open(m);
        var written = new Rewritten(source, game, order, work, command, withLinks: true);
        var both = written.Run();
        var numbers = written.Numbering();
        return both.ToDictionary(b => b.Key, b => PlacesOf(source, source.Records[b.Key], b.Value, numbers));
    }

    /// <summary>Whether a writer changed the number at this place as it changes a link's.</summary>
    static bool IsMoved(Source source, byte[] data, byte[] written, int at, Func<string, uint, uint?> numbers) =>
        U32(data, at) is var number && U32(written, at) is var now && now != number && source.Decode(number) is var (file, local) && numbers(file, local) == now;

    /// <summary>Mutagen's bytes for each stored field: null where it wrote none or another length. It writes some fields of one name in another order (a
    /// package's targets), so one that isn't the same but for its links gives way to one that is.</summary>
    static List<byte[]?> Aligned(Source source, List<(string Sig, byte[] Data)> fields, List<(string Sig, byte[] Data)> mutagens, Func<string, uint, uint?> numbers)
    {
        var byField = mutagens.ToLookup(f => f.Sig, f => f.Data).ToDictionary(g => g.Key, g => g.ToList());   // a navmesh map has tens of thousands of fields
        var nth = new Dictionary<string, int>();
        var found = fields.Select(f =>
        {
            int n = nth[f.Sig] = nth.GetValueOrDefault(f.Sig, -1) + 1;
            return byField.GetValueOrDefault(f.Sig)?.ElementAtOrDefault(n);
        }).ToList();
        foreach (var other in Enumerable.Range(0, fields.Count).Where(i => found[i] is { } its && !IsSame(fields[i].Data, its)).GroupBy(i => fields[i].Sig).Where(g => g.Count() > 1))
        {
            var left = other.Select(i => found[i]!).ToList();
            foreach (var i in other)
                if (left.FindIndex(w => IsSame(fields[i].Data, w)) is >= 0 and var at)
                {
                    found[i] = left[at];
                    left.RemoveAt(at);
                }
        }
        return found.Select((its, i) => its?.Length == fields[i].Data.Length ? its : null).ToList();

        bool IsSame(byte[] data, byte[] written)
        {
            if (data.Length != written.Length) return false;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] == written[i]) continue;
                int s = Math.Max(0, i - 3);
                while (s <= i && !(s + 4 <= data.Length && IsMoved(source, data, written, s, numbers))) s++;
                if (s > i) return false;
                i = s + 3;
            }
            return true;
        }
    }

    /// <summary>Mutagen's bytes come first, then the links that RecordCopy knows by their place and Mutagen doesn't. A small ID there is a record's when
    /// a plugin's digits are in front, or when the first full master has that record. (0.37.0 took no ID below 000800, but light and medium plugins, and
    /// some full ones, have records there.)</summary>
    static Found PlacesOf(Source source, Stored record, Both both, Func<string, uint, uint?> numbers)
    {
        var found = new Found([], []) { Unread = both.Unread };
        var nth = new Dictionary<string, int>();
        var counts = new HashSet<uint>();   // numbers Mutagen takes for links
        bool inUnknown = false;   // 0.38.0: in a component Mutagen doesn't know, where a low number may be a link too: nothing lists its links
        var ranks = source.Ranks(record);
        var written = both.Mutagens is null ? null : Aligned(source, record.Fields, both.Mutagens, numbers);
        for (int i = 0; i < record.Fields.Count; i++)
        {
            var (sig, data) = record.Fields[i];
            if (sig == "BFCB") inUnknown = !ReadRepair.Knows(ReadRepair.ComponentName(data));
            else if (sig == "BFCE") inUnknown = false;
            int n = nth[sig] = nth.GetValueOrDefault(sig) + 1;
            var mutagens = written?[i];
            var right = both.Right?[i].Data is { } its && its.Length == data.Length ? its : null;
            var taken = new bool[data.Length];
            if (sig == PerkActivityLinks.Field)
                foreach (var (at, length, number) in PerkActivityLinks.Places(data))
                {
                    var (file, local) = source.Decode(number);
                    found.Links.Add(new(i, at, number, file, local, Unlisted: true, length));
                    taken.AsSpan(at, length).Fill(true);
                }
            if (HiddenNumbers.Links(record.Sig, sig, data) is { } only)
            {
                foreach (var at in only.Where(at => U32(data, at) != 0))
                {
                    var (file, local) = source.Decode(U32(data, at));
                    // Mutagen reads some snap links by chance, where it expects the next one
                    found.Links.Add(new(i, at, U32(data, at), file, local, Unlisted: mutagens is null || U32(mutagens, at) == U32(data, at)));
                }
                for (int s = 0; s + 4 <= data.Length; s += 4) if (!only.Contains(s)) counts.Add(U32(data, s));
                continue;
            }
            if (HiddenNumbers.HasVoice(record.Sig, sig, data))
            {
                var voice = U32(data, HiddenNumbers.VoiceAt);
                found.Links.Add(new(i, HiddenNumbers.VoiceAt, voice, HiddenNumbers.VoiceOf(voice, source.Ids) ?? "", voice & 0xFFFFFF, Unlisted: true, Voice: true, Sound: VoiceFile.Of(voice, source.Ids)));
                taken.AsSpan(HiddenNumbers.VoiceAt, 4).Fill(true);
            }
            foreach (var at in HiddenNumbers.InCondition(sig, data))
            {
                var (file, local) = source.Decode(U32(data, at));
                found.Links.Add(new(i, at, U32(data, at), file, local, Unlisted: true));
                taken.AsSpan(at, 4).Fill(true);
            }
            // Mutagen keeps the end of a navmesh map entry as bytes. The numbers in it can be in the full form where the plugin stores its
            // records in the light or medium one, so a search for its own numbers can't find them.
            int unknown = 0;   // where the part begins that nobody can read
            if (record.Sig == "NAVI" && sig == "NVMI")
            {
                var places = new List<int>();
                if (Navmeshes.ReadNvmi(data, new(source.Ids, new Dictionary<string, (ModKey, Style)>()), n, 0, places).Fits)
                {
                    // Mutagen finds the entry's other links, so only the values after the parent, its last link, are left
                    if (mutagens is not null) unknown = places[^1] + 4;
                    foreach (var at in places.Where(at => U32(data, at) != 0))
                    {
                        var (file, local) = source.Decode(U32(data, at));
                        found.Links.Add(new(i, at, U32(data, at), file, local, Unlisted: true));
                        taken.AsSpan(at, 4).Fill(true);
                    }
                }
            }

            if (sig == "COED" && data.Length >= 8 && source.OwnersSecondIsLink(data) is var isLink && isLink != true)
            {
                if (isLink == null && source.Decode(U32(data, 4)) is var (file, local)) found.Unplaced.Add(new(i, 4, U32(data, 4), file, local));
                taken.AsSpan(4, 4).Fill(true);
            }

            // the numbers a writer changed as it changes a link, but for those that overlap a link found before
            void Take(byte[]? written, Func<Place, bool> which, bool sure = true)
            {
                if (written is null) return;
                var hits = new List<Place>();
                for (int s = 0; s + 4 <= data.Length; s++)
                {
                    var number = U32(data, s);
                    if (number == U32(written, s) || taken.AsSpan(s, 4).Contains(true)) continue;
                    var (file, local) = source.Decode(number);
                    var p = new Place(i, s, number, file, local, Unlisted: written == right);
                    if (numbers(file, local) == U32(written, s) && which(p)) hits.Add(p);
                }
                // of two readings of one change, one that names a record counts before one that names none (the hits are in order, so only the three on
                // each side can be so near)
                hits = hits.Where((p, h) => !hits.Take(Math.Max(0, h - 3)..(h + 4)).Any(q => q.At != p.At && Math.Abs(q.At - p.At) < 4 && source.Exists(q.File, q.Local) && !source.Exists(p.File, p.Local))).ToList();
                for (int h = 0; h < hits.Count; h++)
                {
                    // two readings of one change
                    bool two = h > 0 && hits[h].At - hits[h - 1].At < 4 || h + 1 < hits.Count && hits[h + 1].At - hits[h].At < 4;
                    (sure && !two ? found.Links : found.Unplaced).Add(hits[h]);
                    taken.AsSpan(hits[h].At, 4).Fill(true);
                }
            }
            bool IsListed(Place p) => both.Listed.Contains(new FormKey(ModKey.FromFileName(p.File), p.Local));
            Take(mutagens, IsListed);
            Take(mutagens, _ => true);
            Take(right, p => p.Local >= FirstModId || p.Number >> 24 != 0 || source.Exists(p.File, p.Local));
            if (mutagens is null) Take(right, _ => true, sure: false);
            if (right is null && (sig != "NVNM" && record.Sig != "NAVM" || mutagens is null))
                for (int s = unknown; s + 4 <= data.Length; s++)
                    if (!taken.AsSpan(s, 4).Contains(true) && (source.MayBeLink(U32(data, s), low: inUnknown && sig != "BFCB", small: true) || both.Unsure.Contains(U32(data, s))))
                    {
                        var (file, local) = source.Decode(U32(data, s));
                        found.Unplaced.Add(new(i, s, U32(data, s), file, local));
                    }
        }
        var placed = found.Links.Concat(found.Unplaced).Where(p => !p.Voice).Select(p => (p.Local, p.File.ToUpperInvariant())).ToHashSet();
        foreach (var l in both.Listed)
        {
            var file = l.ModKey.FileName.String;
            if (placed.Contains((l.ID, file.ToUpperInvariant())) || ranks.Contains(l)) continue;
            if (source.Number(file, l.ID) is { } number && !(number < FirstModId && counts.Contains(number))) found.Unplaced.Add(new(-1, 0, number, file, l.ID));
        }
        return found;
    }
}
