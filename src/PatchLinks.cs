// The links in a conflict patch that Mutagen doesn't list (0.36.1). Mutagen writes a record's links with the patch's own
// master numbers, but only the links it knows: one it keeps as plain bytes, such as a placed object's Ship Arrival target
// (XSAD), kept the number it had in the plugin it was copied from, and in the patch that number can be another plugin's.
// BuildKit's RecordCopy has the list of those fields and nothing here repeats it. For each plugin whose numbers change in
// the patch, its records are put into a small plugin of the same name and masters, and written again under the patch's
// master list twice: by RecordCopy (every link right) and by Mutagen alone (as in the patch). Where the two differ, the
// patch gets RecordCopy's bytes. A field that can't be matched or renumbered is refused, never written as it is.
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

static class PatchLinks
{
    /// <param name="Refused">records with a link that can't be renumbered, and why</param>
    /// <param name="MoreMasters">plugins such a link points into that aren't masters of the patch yet</param>
    /// <param name="Renumbered">fields changed in the file (0 when a record is refused or a master is missing: the file is then as it was)</param>
    internal sealed record Outcome(List<(FormKey FormKey, string Why)> Refused, HashSet<string> MoreMasters, int Renumbered);

    /// <summary>A link whose number differs in the patch: its place in the field, its number in the plugin, and the file it points into.</summary>
    readonly record struct Moved(int At, uint Old, string? File);

    /// <summary>One field of one plugin's copy of a record. Written: as Mutagen writes it into the patch (null when that isn't
    /// known). Right: as it must be there (null when it can't be made). Moved: the links Mutagen left as they were.</summary>
    sealed record Field(string Plugin, string Sig, byte[]? Written, byte[]? Right, List<Moved> Moved);

    /// <summary>A record as the plugin file has it, without its EDID. Its fields are read on first use, so a damaged record
    /// fails on its own and not with its plugin's others.</summary>
    internal sealed class Stored(BuildKit.RawRecord raw)
    {
        List<(string Sig, byte[] Data)>? fields;
        public string Sig => raw.Type;
        public uint Flags => raw.Flags;
        public ushort FormVersion => raw.FormVersion;
        public List<(string Sig, byte[] Data)> Fields => fields ??= raw.Subrecords().Where(s => s.Sig != "EDID").ToList();
    }

    const uint FirstModId = 0x800;     // below it a number is nearly always a count, an index or an alias
    const uint FirstStandIn = 0xF00001;   // FormIDs for the records in the small plugins: far above any real record's
    const string ReferenceName = "sfmodcheck-links.esm";

    internal static Outcome Fix(string path, IReadOnlyList<PatchCommand.PatchRecord> records, LoadOrderSetup lo, string dataDir,
        IReadOnlyList<string> overDirs, IReadOnlyList<string> masters, string work)
    {
        using var game = new GameData(dataDir, overDirs.Count > 0 ? overDirs : null);
        foreach (var m in masters) game.Open(m);
        var plugins = records.SelectMany(r => r.Plugins).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(n => lo.Plugins.First(p => p.FileName.Equals(n, StringComparison.OrdinalIgnoreCase))).OrderBy(p => p.Index).ToList();
        var inPatch = Numbers(path, game);
        var held = new Dictionary<FormKey, List<Field>>();
        void Hold(FormKey k, IEnumerable<Field> fields)
        {
            if (!held.TryGetValue(k, out var list)) held[k] = list = new();
            list.AddRange(fields);
        }
        List<FormKey> Of(string plugin, IEnumerable<PatchCommand.PatchRecord> of) =>
            of.Where(r => r.Plugins.Contains(plugin, StringComparer.OrdinalIgnoreCase)).Select(r => r.FormKey).ToList();
        // a copy that can't be read is one the patch takes nothing from: PatchFields refused the records made from such a copy
        static void Load(Source source, List<FormKey> keys)
        {
            source.Load(keys);
            foreach (var k in keys.Where(source.Records.ContainsKey))
                try { _ = source.Records[k].Fields; }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    source.Records.Remove(k);
                    Log.Write($"patch: {source.Name}'s copy of {k} can't be read, so its links aren't checked: {SafeText.OneLine(e.Message)}");
                }
        }

        var unmoved = new List<Source>();
        foreach (var p in plugins)
        {
            var source = new Source(p, lo, game);
            if (!source.MovesIn(inPatch)) { unmoved.Add(source); continue; }
            var order = masters.Concat(source.Masters.Where(m => !masters.Contains(m, StringComparer.OrdinalIgnoreCase))).ToList();
            foreach (var m in order) game.Open(m);
            Load(source, Of(source.Name, records));
            Log.Write($"patch: checking the links of {source.Records.Count} record(s) from {source.Name}, whose numbers change in the patch");
            foreach (var (k, fields) in new Reference(source, game, order, Path.Combine(work, "links")).Fields()) Hold(k, fields);
        }
        var need = held.Where(h => h.Value.Any(f => f.Moved.Count > 0)).Select(h => h.Key).ToHashSet();
        var outcome = new Outcome(new(), new(StringComparer.OrdinalIgnoreCase), 0);
        if (need.Count == 0) return outcome;
        // the copies whose numbers stay the same: a field of the patch can be theirs
        foreach (var source in unmoved)
        {
            Load(source, Of(source.Name, records.Where(r => need.Contains(r.FormKey))));
            foreach (var (k, r) in source.Records) Hold(k, r.Fields.Select(f => new Field(source.Name, f.Sig, f.Data, f.Data, [])));
        }

        var patch = RawPlugin.Read(path);
        var stored = patch.ByFormId();
        var replace = new Dictionary<uint, BuildKit.RawRecord>();
        int renumbered = 0;
        foreach (var r in records.Where(r => need.Contains(r.FormKey)))
        {
            var id = inPatch(r.FormKey.ModKey.FileName, r.FormKey.ID)!.Value;
            var fields = stored[id].Subrecords();
            int changed = 0;
            var into = new List<string>();   // the plugins its renumbered links point into; they count only if the record stays
            for (int i = 0; i < fields.Count; i++)
            {
                var (sig, data) = fields[i];
                var same = held[r.FormKey].Where(f => f.Sig == sig).ToList();
                var moved = same.Where(f => f.Moved.Count > 0).ToList();
                if (moved.Count == 0) continue;
                var from = same.Where(f => f.Written is { } w && w.AsSpan().SequenceEqual(data)).ToList();
                // a field merged from several copies equals none of them: it is wrong only if such a link is in it
                var bad = from.Count == 0 ? moved.FirstOrDefault(f => f.Moved.Any(m => Holds(data, m.Old)))
                    : from.FirstOrDefault(f => f.Right is null)
                      ?? (from.All(f => f.Right.AsSpan().SequenceEqual(from[0].Right)) ? null : from.Last(f => f.Moved.Count > 0));
                if (bad is not null)
                {
                    outcome.Refused.Add((r.FormKey, $"it has a link in a field that can't be renumbered: {SafeText.OneLine(sig)}, {bad.Plugin}"));
                    changed = 0;
                    break;
                }
                if (from.Count == 0 || from[0].Right.AsSpan().SequenceEqual(data)) continue;
                into.AddRange(from.SelectMany(f => f.Moved).Select(m => m.File).OfType<string>().Where(f => !masters.Contains(f, StringComparer.OrdinalIgnoreCase)));
                fields[i] = (sig, from[0].Right!);
                changed++;
                Log.Write($"patch: {r.RecordType} {r.FormKey}: {SafeText.OneLine(sig)} from {from[^1].Plugin}: {from.Max(f => f.Moved.Count)} link(s) renumbered for the patch's masters");
            }
            if (changed == 0) continue;
            outcome.MoreMasters.UnionWith(into);
            replace[id] = stored[id].WithSubrecords(fields);
            renumbered += changed;
        }
        if (outcome.Refused.Count > 0 || outcome.MoreMasters.Count > 0) return outcome;
        if (replace.Count > 0)
        {
            patch.Splice(replace);
            patch.Write(path);
        }
        return outcome with { Renumbered = renumbered };
    }

    static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));

    static bool Holds(byte[] data, uint number)
    {
        for (int s = 0; s + 4 <= data.Length; s++) if (U32(data, s) == number) return true;
        return false;
    }

    /// <summary>The number a plugin file stores for a record, or null when the record's file is neither the plugin nor one of
    /// its masters. Mutagen's own mapping, which RecordCopy uses too.</summary>
    internal static Func<string, uint, uint?> Numbers(string path, GameData game) => Numbers(PackageOf(path, game));

    static IReadOnlySeparatedMasterPackage PackageOf(string path, GameData game) =>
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
        /// past the end of its master list, which Mutagen and xEdit read as its own.</summary>
        public HashSet<uint> OwnFirsts { get { Scan(); return ownFirsts!; } }
        uint? ownRecord;
        HashSet<uint>? ownFirsts;
        readonly Dictionary<string, Style> styles = new(StringComparer.OrdinalIgnoreCase);
        readonly IdMap ids;
        readonly Func<RawFile> open;
        readonly Func<string, string?> pathOf;
        readonly Func<string, uint, uint?> numbers;
        readonly Dictionary<string, HashSet<uint>> newRecords = new(StringComparer.OrdinalIgnoreCase);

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
                Walk(self ? open : () => new RawFile(path!), (_, r) => { var d = map.DecodeAsRead(r.FormId); if (d.File == map.Self) set.Add(IdMap.Mask(d.Local, map.SelfStyle)); });
            }
            return set.Contains(local);
        }

        /// <summary>Whether a stored number is that of a record that exists. An index past the end of the master list means the
        /// plugin itself, but counts only when it stores its own records so: nearly every float is such a number.</summary>
        public bool MayBeLink(uint number)
        {
            var (file, local) = Decode(number);
            return local >= FirstModId && (file != Name || OwnFirsts.Contains(FirstOf(number))) && Exists(file, local);
        }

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

    /// <summary>The records of one plugin, written under the patch's master list by RecordCopy and by Mutagen alone.</summary>
    sealed class Reference(Source source, GameData game, List<string> order, string work)
    {
        static readonly HashSet<string> InCell = ["REFR", "ACHR", "NAVM", "PGRE", "PHZD", "PMIS", "PARW", "PBAR", "PBEA", "PCON", "PFLA"];
        int folders;

        public IEnumerable<(FormKey Key, List<Field> Fields)> Fields()
        {
            var found = new Dictionary<FormKey, (List<(string Sig, byte[] Data)>? Mutagens, List<(string Sig, byte[] Data)>? Right)>();
            // RecordCopy takes no navmeshes, so those go through Mutagen alone. So does a plugin with its own records under more
            // than one index: RecordCopy knows one of them, and leaves a link with another as it was.
            Write(source.Records.Where(r => r.Value.Sig != "NAVM").Select(r => r.Key).ToList(), source.OwnFirsts.Count <= 1, found);
            Write(source.Records.Where(r => r.Value.Sig == "NAVM").Select(r => r.Key).ToList(), false, found);
            if (found.Count == 0) yield break;
            // any plugin written with this master list gives the numbers; the patch has the same ones, but for the masters added at the end
            var probe = Path.Combine(Folder(), ReferenceName);
            Save(BuildKit.Plugin.New(ReferenceName, PluginStyle.Full, "sf-mod-check", ""), Path.GetDirectoryName(probe)!);
            var numbers = Numbers(probe, game);
            Log.Write($"patch: {source.Name}: written both ways, comparing");
            foreach (var (k, (mutagens, right)) in found)
                yield return (k, source.Records[k].Fields.Select((f, i) =>
                    // Mutagen reads these two of a navmesh number by number, so it knows every link in them; the rest is
                    // corners and triangles, and many of those look like a FormID
                    source.Records[k].Sig == "NAVM" && f.Sig is "NVNM" or "MNAM" ? new Field(source.Name, f.Sig, null, null, [])
                    : Compare(f.Sig, f.Data, mutagens, right?[i].Data, numbers)).ToList());
        }

        string Folder() => Directory.CreateDirectory(Path.Combine(work, $"{++folders}")).FullName;

        /// <summary>Writes these records both ways. When that fails, each half on its own, so one record can't take the others with it.</summary>
        void Write(List<FormKey> keys, bool copy, Dictionary<FormKey, (List<(string, byte[])>?, List<(string, byte[])>?)> found)
        {
            if (keys.Count == 0) return;
            try
            {
                var (donor, standIns) = Donor(keys);
                var mutagens = Mutagens(donor);
                var right = copy ? Copies(donor, keys, standIns) : null;
                var numbers = Numbers(mutagens, game);
                var (a, b) = (RawPlugin.Read(mutagens).ByFormId(), right is null ? null : RawPlugin.Read(right).ByFormId());
                foreach (var k in keys)
                {
                    var id = numbers(standIns[k].ModKey.FileName, standIns[k].ID)!.Value;
                    var r = b?[id].Subrecords();
                    if (r is not null && r.Count != source.Records[k].Fields.Count) throw new InvalidOperationException($"the copy of {k} has {r.Count} fields");
                    found[k] = (a[id].Subrecords(), r);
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
                Log.Write($"patch: {source.Name}'s copy of {keys[0]} can't be checked for links with {(copy ? "RecordCopy" : "Mutagen")}: {e.GetType().Name}: {SafeText.OneLine(e.Message)}");
                if (copy) Write(keys, false, found);
                else found[keys[0]] = (null, null);
            }
        }

        /// <summary>Which links of a field Mutagen left as they were, and the field as it must be.</summary>
        Field Compare(string sig, byte[] data, List<(string Sig, byte[] Data)>? mutagens, byte[]? right, Func<string, uint, uint?> numbers)
        {
            var written = mutagens?.Where(m => m.Sig == sig).Select(m => m.Data).ToList();
            if (written is { Count: 0 }) return new(source.Name, sig, null, right, []);   // Mutagen can't write it, so the patch has none
            if (right is not null)
            {
                if (right.AsSpan().SequenceEqual(data)) return new(source.Name, sig, data, data, []);
                if (written?.Any(w => w.AsSpan().SequenceEqual(right)) == true) return new(source.Name, sig, right, right, []);
                var moved = Differences(data, right, numbers);
                var mine = written?.FirstOrDefault(w => w.Length == data.Length && SameBut(w, data, moved)
                    && moved.All(m => U32(w, m.At) == m.Old || U32(w, m.At) == U32(right, m.At)));
                return new(source.Name, sig, mine, right, mine is null ? moved : moved.Where(m => U32(mine, m.At) == m.Old).ToList());
            }
            // RecordCopy can't say which numbers are links: one of a record that exists, that Mutagen left as it was, may be one
            var suspects = new List<Moved>();
            for (int s = 0; s + 4 <= data.Length; s++)
            {
                var number = U32(data, s);
                var (file, local) = source.Decode(number);
                if (numbers(file, local) != number && source.MayBeLink(number)) suspects.Add(new(s, number, file));
            }
            if (suspects.Count == 0) return new(source.Name, sig, null, null, []);
            var kept = written?.FirstOrDefault(w => w.Length == data.Length && SameBut(w, data, suspects));
            return new(source.Name, sig, kept, null, kept is null ? suspects : suspects.Where(m => U32(kept, m.At) == m.Old).ToList());
        }

        List<Moved> Differences(byte[] data, byte[] right, Func<string, uint, uint?> numbers)
        {
            var moved = new List<Moved>();
            for (int s = 0; s + 4 <= data.Length; s++)
            {
                if (U32(data, s) == U32(right, s)) continue;
                var (file, local) = source.Decode(U32(data, s));
                if (numbers(file, local) == U32(right, s)) moved.Add(new(s, U32(data, s), file));
            }
            return moved;
        }

        static bool SameBut(byte[] a, byte[] b, List<Moved> places)
        {
            var linked = new bool[a.Length];   // a location's lists have tens of thousands of links
            foreach (var m in places) linked.AsSpan(m.At, 4).Fill(true);
            for (int k = 0; k < a.Length; k++)
                if (a[k] != b[k] && !linked[k]) return false;
            return true;
        }

        void Save(StarfieldMod mod, string folder) => PluginWriter.Write(mod, folder, game, new WriteOptions
        {
            Masters = order.Select(m => ModKey.FromFileName(m)).ToList(),
            GapCheck = false,
        });

        string Mutagens(string donor)
        {
            var mod = BuildKit.Plugin.New(ReferenceName, PluginStyle.Full, "sf-mod-check", "");
            using var from = game.OpenPlugin(donor);
            foreach (var b in from.Cells) mod.Cells.Records.Add(b.DeepCopy());
            foreach (var q in from.Quests) mod.Quests.Add(q.DeepCopy());
            foreach (var r in from.EnumerateMajorRecords().Where(r => r is not (ICellGetter or IPlacedGetter or INavigationMeshGetter or IQuestGetter or IDialogTopicGetter or IDialogResponsesGetter)))
            {
                var made = (IMajorRecord)r.DeepCopy();
                (((IMod)mod).TryGetTopLevelGroup(made.GetType()) ?? throw new InvalidOperationException($"no top-level group for {made.GetType().Name}")).AddUntyped(made);
            }
            var folder = Folder();
            Save(mod, folder);
            return Path.Combine(folder, ReferenceName);
        }

        string Copies(string donor, List<FormKey> keys, Dictionary<FormKey, FormKey> standIns)
        {
            var mod = BuildKit.Plugin.New(ReferenceName, PluginStyle.Full, "sf-mod-check", "");
            var (cell, quest, topic) = Parents();
            var list = new List<CopyRecord>();
            foreach (var k in keys)
            {
                var sig = source.Records[k].Sig;
                list.Add(new(standIns[k], sig, null, InCell.Contains(sig) ? cell : sig == "DIAL" ? quest : sig == "INFO" ? topic : null));
            }
            if (list.Any(r => r.Parent == cell)) list.Add(new(cell, "CELL", null));
            if (list.Any(r => r.Parent == topic)) list.Add(new(topic, "DIAL", null, quest));
            if (list.Any(r => r.Parent == quest)) list.Add(new(quest, "QUST", null));
            RecordCopy.Override(mod, game, donor, list, order.Select(m => ModKey.FromFileName(m)));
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
        /// EditorIDs: placed objects and navmeshes in one cell, topics in one quest, lines in one topic. A record of the
        /// source's own shows RecordCopy how it stores those.</summary>
        (string Path, Dictionary<FormKey, FormKey> StandIns) Donor(List<FormKey> keys)
        {
            var (file, first) = source.StandIns();
            var standIns = keys.Select((k, i) => (k, At: new FormKey(ModKey.FromFileName(file), FirstStandIn + 3 + (uint)i))).ToDictionary(x => x.k, x => x.At);
            byte[] Bytes(FormKey k) => Record(source.Records[k].Sig, first | standIns[k].ID, source.Records[k].FormVersion, source.Records[k].Fields);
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
            var (topics, lines) = (All(s => s == "DIAL"), All(s => s == "INFO"));
            if (topics.Length + lines.Length > 0 || keys.Any(k => source.Records[k].Sig == "QUST"))
                ms.Write(Group("QUST"u8, 0, [.. All(s => s == "QUST"), .. Record("QUST", quest, 582, []),
                    .. Group(Label(quest), 10, [.. topics, .. Record("DIAL", topic, 582, []), .. Group(Label(topic), 7, lines)])]));
            var top = keys.Select(k => source.Records[k].Sig).Where(s => !InCell.Contains(s) && s is not ("CELL" or "QUST" or "DIAL" or "INFO"));
            if (source.OwnRecord != null) top = top.Append("KYWD");
            foreach (var sig in top.Distinct().ToList())
                ms.Write(Group(Encoding.Latin1.GetBytes(sig), 0, [.. All(s => s == sig), .. sig == "KYWD" && source.OwnRecord is { } own ? Record("KYWD", own, 582, []) : []]));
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
}
