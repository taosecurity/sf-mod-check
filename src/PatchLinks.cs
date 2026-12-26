// The links in a conflict patch that Mutagen doesn't list (0.36.1; found by their place since 0.38.1). A plugin stores a link as a number that
// means a record only with that plugin's own master list. Mutagen gives most links as records and writes them right. It keeps some as
// plain numbers, bytes or text, and a patch takes values from several plugins, so such a number can mean another record there.
// So before a patch is put together, each copy of a record that holds such a link gets a version under the patch's own master list: LinkPlaces
// says where the links are and which records they name, and each gets the number that record has in the patch. The patch is then
// made from those versions, all with one numbering, and every value carries the right number wherever it goes: an entry of a merged list, or one
// field of a merged stage. No bytes are compared to find a link or the plugin it is from. A number at no known place is no link and stays.
// When a value that the patch takes has a place that may hold a link and nobody can tell, its record is refused (Check).
using System.Buffers.Binary;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;
using static SfModCheck.LinkPlaces;

namespace SfModCheck;

sealed class PatchLinks(LoadOrderSetup lo, string dataDir, IReadOnlyList<string> overDirs) : IDisposable
{
    /// <summary>One plugin's copy of a record.</summary>
    /// <param name="Fields">as the plugin file has them, the EDID too</param>
    /// <param name="Links">its links, by field and byte</param>
    /// <param name="Unsure">places that may hold a link</param>
    /// <param name="Misread">it has a number that Mutagen takes for a link, and that is none: a faction owner's rank, the -1 behind an owner, or a count</param>
    sealed record Copy(PluginInfo Plugin, IMajorRecordGetter Own, BuildKit.RawRecord Raw, List<(string Sig, byte[] Data)> Fields, List<Place> Links, List<Place> Unsure, bool Misread)
    {
        public FormKey Key => Own.FormKey;
        public bool NeedsVersion => Misread || Unsure.Count > 0 || Links.Any(l => l.Unlisted);
        public bool Equals(Copy? other) => ReferenceEquals(this, other);   // comparing the records' values would take long
        public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
    }

    /// <summary>A copy under the patch's master list.</summary>
    /// <param name="Record">the version, read as the plugin's own copy is</param>
    /// <param name="Wrong">members that Mutagen reads with other links than in the plugin's own copy; null when that can't be told by member</param>
    sealed record Version(Copy Copy, IMajorRecordGetter Record, IReadOnlySet<string>? Wrong)
    {
        /// <summary>What Hold found.</summary>
        public Dictionary<string, Dictionary<string, HashSet<int>?>?> Held { get; } = new();
        public bool Equals(Version? other) => ReferenceEquals(this, other);
        public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
    }

    readonly List<string> folders = [.. overDirs, dataDir];
    readonly Dictionary<string, (PluginInfo Plugin, Dictionary<FormKey, IMajorRecordGetter> Copies)> wanted = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Source> sources = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<(string Plugin, FormKey Key), Copy> copies = new();
    readonly HashSet<(string Plugin, FormKey Key)> done = new();   // looked at under this master list
    readonly Dictionary<(string Plugin, FormKey Key), Version> versions = new();
    readonly Dictionary<object, Version> byRecord = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<string, StringsFolderLookupOverlay> texts = new(StringComparer.OrdinalIgnoreCase);
    readonly List<IDisposable> open = new();
    readonly BinaryReadParameters read = new() { MasterFlagsLookup = new LoadOrder<IModMasterStyledGetter>(lo.Plugins.Select(p => (IModMasterStyledGetter)p.Mod)) };
    List<string> order = [];   // the master list of the versions: the patch's, then every other plugin a copy can link to
    int masters;   // how many of them are the patch's
    IReadOnlyList<string> typed = [];   // the masters the patch has without the links that Mutagen doesn't list
    Func<string, uint, uint?> numbers = (_, _) => null;
    string? work;
    int files;

    /// <summary>The copy the patch is made from: its version under the patch's master list when it has one. A copy that is asked for gets one
    /// at the next Renumber if it needs it.</summary>
    public IMajorRecordGetter Of(PluginInfo plugin, IMajorRecordGetter copy)
    {
        if (!wanted.TryGetValue(plugin.FileName, out var w)) wanted[plugin.FileName] = w = (plugin, new());
        w.Copies.TryAdd(copy.FormKey, copy);
        return versions.TryGetValue((plugin.FileName, copy.FormKey), out var v) ? v.Record : copy;
    }

    /// <summary>The plugin's own copy, for one that Of gave.</summary>
    public IMajorRecordGetter Own(IMajorRecordGetter copy) => byRecord.TryGetValue(copy, out var v) ? v.Copy.Own : copy;

    /// <summary>Gives the copies that need it a version under the patch's master list.</summary>
    /// <param name="without">the masters the patch has without the links that Mutagen doesn't list</param>
    /// <returns>whether a version is new or gone: the patch then has to be put together again</returns>
    public bool Renumber(IReadOnlyList<string> masters, IReadOnlyList<string> without) => PatchCommand.Quietly(() =>
    {
        var index = lo.Plugins.ToDictionary(p => p.FileName, p => p.Index, StringComparer.OrdinalIgnoreCase);
        var rest = wanted.Values.SelectMany(w => GameData.HeaderMasters(w.Plugin.Path).Append(w.Plugin.FileName)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(m => !masters.Contains(m, StringComparer.OrdinalIgnoreCase)).OrderBy(m => index.GetValueOrDefault(m, int.MaxValue)).ToList();
        bool changed = false;
        if (!order.SequenceEqual(masters.Concat(rest), StringComparer.OrdinalIgnoreCase) || !typed.SequenceEqual(without, StringComparer.OrdinalIgnoreCase))
        {
            order = [.. masters, .. rest];
            this.masters = masters.Count;
            typed = without;
            changed = versions.Count > 0;
            Forget();
            using var game = Game();
            foreach (var m in order) game.Open(m);
            var probe = Path.Combine(Folder(), SmallName);
            File.WriteAllBytes(probe, Header(Flags.Master, order));
            numbers = Numbers(probe, game);
        }
        foreach (var (plugin, its) in wanted.Values.OrderBy(w => w.Plugin.Index))
        {
            var need = Moved(plugin, its.Values.Where(c => done.Add((plugin.FileName, c.FormKey))).ToList()).Where(c => c.NeedsVersion).ToList();
            foreach (var (copy, record) in Read(plugin, need.Select(c => (c, (HashSet<Place>?)null)).ToList(), "with the patch's masters"))
            {
                var v = record is null ? new Version(copy, copy.Own, null) : new(copy, record, Wrong(copy, record));
                versions[(plugin.FileName, copy.Key)] = byRecord[v.Record] = v;
                changed = true;
                Log.Write($"patch: {plugin.FileName}'s copy of {copy.Key}: {copy.Links.Count(l => l.Unlisted)} link(s) that Mutagen doesn't list written for the patch's masters" +
                    $"{(copy.Unsure.Count > 0 ? $", {copy.Unsure.Count} number(s) that may be links left as they are" : "")}{(v.Wrong is null ? "; it reads back with other links" : v.Wrong.Count > 0 ? $"; {string.Join(", ", v.Wrong)} read back with other links" : "")}");
            }
        }
        return changed;
    });

    /// <summary>What a finished plan needs: the records that take a value whose links can't be placed are refused, and the plugins that the links
    /// Mutagen doesn't list point into, in the values it takes, must be masters.</summary>
    public (List<(FormKey FormKey, string Why)> Refused, HashSet<string> More) Check(PatchCommand.Plan plan)
    {
        var refused = new List<(FormKey, string)>();
        var more = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Elsewhere(string file) => file.Length > 0 && !typed.Contains(file, StringComparer.OrdinalIgnoreCase);
        bool NoMaster(string file) => !order.Take(masters).Contains(file, StringComparer.OrdinalIgnoreCase);
        // what has to be known of each version: where the links into a plugin are that may not be a master, and the places that may hold a link.
        // (A number that stays the same under the patch's masters is right whether it is a link or not.)
        var asked = new Dictionary<Version, (List<(string Field, List<Place> Places)> Unsure, List<(string File, List<Place> Places)> Into)>();
        foreach (var v in plan.Records.SelectMany(r => r.Versions).Distinct(ReferenceEqualityComparer.Instance).Where(c => byRecord.ContainsKey(c!)).Select(c => byRecord[c!]))
            asked[v] = (v.Copy.Unsure.Where(p => NoMaster(p.File) || NumberOf(p) != p.Number).GroupBy(p => v.Copy.Fields[p.Field].Sig).Select(g => (g.Key, g.ToList())).ToList(),
                v.Copy.Links.Where(l => l.Unlisted && Elsewhere(l.File)).GroupBy(l => l.File, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.ToList())).ToList());
        Hold(asked.SelectMany(a => a.Value.Unsure.Select(u => (a.Key, "field " + u.Field, u.Places)).Concat(a.Value.Into.Select(i => (a.Key, "links to " + i.File, i.Places)))));
        foreach (var r in plan.Records)
        {
            var into = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // they count only if the record stays
            string? why = null;
            foreach (var v in r.Versions.Distinct(ReferenceEqualityComparer.Instance).Where(c => byRecord.ContainsKey(c!)).Select(c => byRecord[c!]))
            {
                var name = v.Copy.Plugin.FileName;
                if (v.Wrong is null) { if (Takes(r, v, null)) why ??= $"it has links that can't be renumbered: {name}'s copy, written with the patch's masters, doesn't read back with the same links"; }
                else foreach (var m in v.Wrong.Order(StringComparer.Ordinal)) if (Takes(r, v, new() { [m] = null })) why ??= Cant(Misread.NameOf(v.Record.GetType(), m), name, "written with the patch's masters, it doesn't read back with the same links");
                foreach (var (field, _) in asked[v].Unsure)
                    if (why is null && v.Held["field " + field] is var held && Takes(r, v, held))
                        why = Cant(held is null ? field : string.Join(", ", held.Keys.Select(m => Misread.NameOf(v.Record.GetType(), m))), name, field == "COED" ? "no active plugin has the owner of an item, so the number after it can be a faction's rank or a link"
                            : "it isn't laid out as expected, so patch can't tell which numbers in it are links");
                foreach (var (file, _) in asked[v].Into)
                    if (Takes(r, v, v.Held["links to " + file])) into.Add(file);
            }
            if (why is not null) refused.Add((r.FormKey, why));
            else more.UnionWith(into);
        }
        return (refused, more);

        static string Cant(string field, string plugin, string cause) => $"it has a link in a field that can't be renumbered: {SafeText.OneLine(field)}, {plugin} ({cause})";
    }

    /// <summary>Whether a record of the patch takes one of these members, or of these entries of them, from this version.</summary>
    /// <param name="members">null for any member, and null for every entry of one</param>
    static bool Takes(PatchCommand.PatchRecord r, Version from, Dictionary<string, HashSet<int>?>? members)
    {
        foreach (var (field, copy) in r.Sources)
            if (ReferenceEquals(copy, from.Record) && members?.ContainsKey(field) != false) return true;
        foreach (var (field, plugins) in r.MergedFrom)
        {
            HashSet<int>? entries = null;
            if (members is not null && !members.TryGetValue(field, out entries)) continue;
            var its = Entries(from.Record.GetType().GetProperty(field)?.GetValue(from.Record));
            for (int i = 0; i < plugins.Count; i++)
                // an entry made of several copies can have a part of this one
                if (plugins[i] is not { } plugin || plugin.Equals(from.Copy.Plugin.FileName, StringComparison.OrdinalIgnoreCase)
                    && (entries is null || entries.Any(e => e < its.Count && DeepCompare.AsStored.Eq(its[e], r.Merged[field][i], 0)))) return true;
        }
        return r.Built.Keys.Any(f => members?.ContainsKey(f) != false);
    }

    static List<object?> Entries(object? value) => value is IEnumerable e and not string ? e.Cast<object?>().ToList() : [];

    /// <summary>Notes for each version the members that these places are in, by name (Version.Held): the ones that change when other numbers are written
    /// there. Null when Mutagen can't read that, so any member can hold them.</summary>
    void Hold(IEnumerable<(Version Version, string Name, List<Place> Places)> questions)
    {
        var left = questions.Where(q => !q.Version.Held.ContainsKey(q.Name)).ToList();
        while (left.Count > 0)
        {
            var now = left.DistinctBy(q => q.Version).ToList();   // a small plugin has a record once
            left = left.Except(now).ToList();
            foreach (var g in now.GroupBy(q => q.Version.Copy.Plugin.FileName, StringComparer.OrdinalIgnoreCase))
            {
                var by = g.ToDictionary(q => q.Version.Copy);
                foreach (var (copy, other) in Read(g.First().Version.Copy.Plugin, g.Select(q => (q.Version.Copy, (HashSet<Place>?)q.Places.ToHashSet())).ToList(), "with other numbers for its links"))
                    by[copy].Version.Held[by[copy].Name] = other is null ? null : Changed(by[copy].Version.Record, other);
            }
        }

        static Dictionary<string, HashSet<int>?>? Changed(IMajorRecordGetter record, IMajorRecordGetter other)
        {
            var found = new Dictionary<string, HashSet<int>?>();
            try
            {
                foreach (var p in FieldCompare.Fields(record.GetType()))
                {
                    object? a = FieldCompare.Get(p, record), b = FieldCompare.Get(p, other);
                    if (DeepCompare.AsStored.Eq(a, b, 0)) continue;
                    var (ea, eb) = (Entries(a), Entries(b));
                    found[p.Name] = ea.Count > 0 && ea.Count == eb.Count ? Enumerable.Range(0, ea.Count).Where(i => !DeepCompare.AsStored.Eq(ea[i], eb[i], 0)).ToHashSet() : null;
                }
                return found;
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                Log.Write($"patch: {record.FormKey} can't be compared with other numbers for its links: {SafeText.OneLine(e.Message)}");
                return null;
            }
        }
    }

    // ---------- the links of a copy ----------

    /// <summary>These copies of a plugin with their links, as far as their numbers are others under the master list.</summary>
    List<Copy> Moved(PluginInfo plugin, List<IMajorRecordGetter> its)
    {
        if (its.Count == 0) return [];
        using var game = Game();
        if (!sources.TryGetValue(plugin.FileName, out var source)) sources[plugin.FileName] = source = new(plugin, lo, game);
        source.Records.Clear();
        uint? InPatch(string file, uint id) => typed.Contains(file, StringComparer.OrdinalIgnoreCase) ? numbers(file, id) : null;   // a link to a plugin that may not be a master counts too: Check has to see it
        bool moves = source.MovesIn(InPatch);
        var raw = Load(source, its.Select(c => c.FormKey).Where(k => !copies.ContainsKey((plugin.FileName, k))).ToHashSet());
        // a link in the full form to a record of a light or medium plugin's own is always another number in the patch, and so is the place
        // such a plugin has in its own lines' voice file numbers. And -1 behind an item's owner is a record of its own to Mutagen in each plugin that has the owner, so
        // that the same item is another one in each; a version has it once
        if (!moves)
            foreach (var k in source.Records.Where(r => source.InFullForm(r.Value).Count == 0 && !source.OwnVoice(r.Value) && !NoneBehindOwner(r.Value.Fields)).Select(r => r.Key).ToList()) source.Records.Remove(k);
        if (source.Records.Count > 0)
        {
            Log.Write($"patch: looking for the links of {source.Records.Count} record(s) from {plugin.FileName}, whose numbers change in the patch");
            var found = Find(source, folders, Folder(), "patch");
            var own = its.ToDictionary(c => c.FormKey);
            foreach (var (k, (links, unsure, misread)) in Placed(source, raw, found))
                copies[(plugin.FileName, k)] = new(plugin, own[k], raw[k], raw[k].Subrecords(), links, unsure, misread);
            source.Records.Clear();
        }
        return its.Select(c => copies.GetValueOrDefault((plugin.FileName, c.FormKey))).OfType<Copy>()
            .Where(c => moves || NoneBehindOwner(c.Fields) || c.Links.Concat(c.Unsure).Any(p => NumberOf(p) != p.Number)).ToList();
    }

    static bool NoneBehindOwner(List<(string Sig, byte[] Data)> fields) => fields.Any(f => f.Sig == "COED" && f.Data.Length >= 8 && U32(f.Data, 4) == uint.MaxValue);

    /// <summary>Loads records into source, and gives them whole. One that can't be read is left out: PatchFields refuses the records made from such a copy.</summary>
    static Dictionary<FormKey, BuildKit.RawRecord> Load(Source source, HashSet<FormKey> want)
    {
        var raw = new Dictionary<FormKey, BuildKit.RawRecord>();
        if (want.Count == 0) return raw;
        var ids = want.Select(k => k.ID).ToHashSet();
        using var f = new RawFile(source.FilePath!);
        new RawWalker(f, deep: false, (_, _, _) => { })
        {
            OnRecord = r =>
            {
                var (file, local) = source.Decode(r.FormId);
                if (ids.Contains(local) && new FormKey(ModKey.FromFileName(file), local) is var k && want.Contains(k)) raw[k] = new(r.Sig, r.FormId, r.Flags, f.Span(r.Offset, 24 + (int)r.Size).ToArray());
            },
        }.Walk();
        foreach (var (k, r) in raw.ToList())
            try
            {
                var stored = new Stored(r);
                _ = stored.Fields;
                source.Records[k] = stored;
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                raw.Remove(k);
                Log.Write($"patch: {source.Name}'s copy of {k} can't be read, so its links aren't looked for: {SafeText.OneLine(e.Message)}");
            }
        return raw;
    }

    /// <summary>The links of the records. A place holds a link because a list says so, whatever number stands there: Mutagen's links and this tool's own lists (both from
    /// LinkPlaces), BuildKit's list (LinkSits), and one place that none of them has (IsEditorLink). Any other number is none. Null (0 and FFFFFFFF) is never a link, and in BuildKit's places a number that names no plugin is none. Two kinds of place stay unsure: the number after an
    /// item's owner that no active plugin has, and a number that may be a link in a field that isn't laid out as its list expects.</summary>
    Dictionary<FormKey, (List<Place> Links, List<Place> Unsure, bool Misread)> Placed(Source source, Dictionary<FormKey, BuildKit.RawRecord> raw, Dictionary<FormKey, Found> found)
    {
        var placed = new Dictionary<FormKey, (List<Place> Links, List<Place> Unsure, bool Misread)>();
        foreach (var (k, its) in found)
        {
            var (type, fields) = (source.Records[k].Sig, source.Records[k].Fields);
            bool misread = HiddenNumbers.Counts(type, fields.Select(f => (f.Sig, f.Data))).Count > 0 || NoneBehindOwner(fields);
            // LinkPlaces takes a number that BuildKit changes for a link, and BuildKit changes every four bytes with a listed link's number. So of those only the ones in its list count
            var links = its.Links.Where(p => !IsNull(p.Number) && !Second(p) && (!p.Unlisted || Known(type, fields[p.Field].Sig, fields[p.Field].Data, p))).ToList();
            var unsure = its.Unplaced.Where(p => p.Field >= 0 && (HiddenNumbers.Misfit(type, fields[p.Field].Sig, fields[p.Field].Data) || (type, fields[p.Field].Sig) == ("NAVI", "NVMI"))).ToList();
            var at = links.Select(p => (p.Field, p.At)).ToHashSet();
            var part = type;   // the record, or the component a field is in
            for (int i = 0; i < fields.Count; i++)
            {
                var (sig, data) = fields[i];
                if (sig is "BFCB" or "BFCE") part = sig == "BFCB" ? Encoding.ASCII.GetString(data).TrimEnd('\0') : type;
                if (sig == "COED" && data.Length >= 8 && NamesPlugin(U32(data, 4)))
                {
                    var (file, local) = source.Decode(U32(data, 0));
                    var owner = new FormKey(ModKey.FromFileName(file), local);
                    if (lo.Plugins.Any(p => p.Mod.Factions.ContainsKey(owner))) misread = true;   // the owner's rank
                    else Add(lo.Plugins.Any(p => p.Mod.Npcs.ContainsKey(owner)) ? links : unsure, 4);   // a global variable
                }
                else if (HiddenNumbers.Links(type, sig, data) is null)
                    for (int s = 0; s + 4 <= data.Length; s++)
                        if ((LinkSits(part, sig, data, s) || (part, sig) == ("BGSBlockEditorMetaData_Component", "DAT2") && IsEditorLink(data, s)) && NamesPlugin(U32(data, s)) && at.Add((i, s))) Add(links, s);

                void Add(List<Place> to, int s)
                {
                    var (file, local) = source.Decode(U32(data, s));
                    to.Add(new(i, s, U32(data, s), file, local, Unlisted: true));
                }
            }
            // a place counts the fields without the EDID
            var numbers = FieldNumbers(raw[k].Subrecords().Select(s => s.Sig));
            placed[k] = ([.. links.Select(p => p with { Field = numbers[p.Field] })], [.. unsure.Select(p => p with { Field = numbers[p.Field] })], misread);

            bool Second(Place p) => fields[p.Field].Sig == "COED" && p.At is > 0 and < 8;   // Mutagen takes a rank for a link
        }
        return placed;

        static bool IsNull(uint number) => number is 0 or uint.MaxValue;

        // a number past the plugin's master list is read as the plugin's own, but nearly every decimal number is one (a condition's parameter can be): so only in a form that the plugin can use
        bool NamesPlugin(uint number) => !IsNull(number) && (source.Decode(number).File != source.Name || number >> 24 == source.Ids.List(Style.Full).Count || source.OwnFirsts.Contains(Source.FirstOf(number)));
    }

    /// <summary>Whether this tool's own lists say that a link sits at this place.</summary>
    static bool Known(string record, string sig, byte[] data, Place p) => p.Voice || p.Text > 0 || HiddenNumbers.Links(record, sig, data) is not null
        || HiddenNumbers.InCondition(sig, data).Contains(p.At) || (record, sig) == ("NAVI", "NVMI");

    /// <summary>BuildKit's list of the places with a link that Mutagen doesn't list: whether one sits at this byte of a field. (record type or component, field, data, byte)
    /// The list is private there, and a copy of it here would grow old. PatchPlacesTests fails when a new BuildKit has it no longer.</summary>
    internal static readonly Func<string, string, byte[], int, bool> LinkSits =
        (typeof(RecordCopy).GetMethod("UnlistedLinkSits", BindingFlags.Static | BindingFlags.NonPublic) ?? throw new MissingMethodException(nameof(RecordCopy), "UnlistedLinkSits"))
        .CreateDelegate<Func<string, string, byte[], int, bool>>();

    /// <summary>The Creation Kit's notes on a surface block: a time, a byte, a time and the pattern's name, each text after its length; a count, and for each the pattern
    /// and a byte; then 24 or 32 bytes. No list has this place, and in real plugins 677 of 730 such notes have a link there.</summary>
    static bool IsEditorLink(byte[] data, int at)
    {
        long o = 0;
        for (int text = 0; text < 3; text++)
        {
            if (o + 4 > data.Length) return false;
            o += 4 + U32(data, (int)o) + (text == 0 ? 1 : 0);
        }
        if (o + 4 > data.Length) return false;
        long count = U32(data, (int)o), first = o + 4;
        return data.Length - first - 5 * count is 24 or 32 && at >= first && at < first + 5 * count && (at - first) % 5 == 0;
    }

    // ---------- the versions ----------

    /// <summary>The number of a link under the patch's master list. (A line's voice file number has only the plugin's place.)</summary>
    uint? NumberOf(Place p) => !p.Voice ? numbers(p.File, p.Local) : p.File.Length == 0 ? p.Number : numbers(p.File, 0) is { } first ? HiddenNumbers.Voice(p.Number, first) : null;

    internal const string SmallName = "sfmodcheck-links.esm";   // a plugin can't be its own master, so a copy can't be in one with its plugin's name

    /// <summary>Copies of one plugin with their links under the patch's master list, read by Mutagen from a small plugin; null for one it can't read.</summary>
    /// <param name="its">with each, places that get a number that is neither the old nor the new one (Hold)</param>
    /// <param name="how">for the log</param>
    List<(Copy Copy, IMajorRecordGetter? Record)> Read(PluginInfo plugin, List<(Copy Copy, HashSet<Place>? Other)> its, string how)
    {
        if (its.Count == 0) return [];
        try
        {
            var stored = its.Select(i => Stored(i.Copy, i.Other)).ToList();
            var folder = Folder();
            var file = Path.Combine(folder, SmallName);
            var localized = RawHeader.Read(plugin.Path)!.Flags & Flags.Localized;
            if (localized != 0) WriteStrings(plugin, stored.SelectMany(r => r.Subrecords()), Directory.CreateDirectory(Path.Combine(folder, "Strings")).FullName);
            File.WriteAllBytes(file, [.. Header(Flags.Master | localized, order), .. InGroups(stored)]);
            var mod = StarfieldMod.CreateFromBinaryOverlay(file, StarfieldRelease.Starfield, Clean.StreamParams(file, read));
            open.Add(mod);
            var found = new Dictionary<FormKey, IMajorRecordGetter>();
            foreach (var r in mod.EnumerateMajorRecords()) found.TryAdd(r.FormKey, r);
            if (its.All(i => found.ContainsKey(i.Copy.Key))) return its.Select(i => (i.Copy, (IMajorRecordGetter?)found[i.Copy.Key])).ToList();
            if (its.Count == 1) throw new InvalidDataException("Mutagen doesn't find the record");
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"patch: {(its.Count == 1 ? $"{plugin.FileName}'s copy of {its[0].Copy.Key}" : $"{its.Count} copies from {plugin.FileName}")} can't be read {how}: {SafeText.OneLine(e.Message)}");
            if (its.Count == 1) return [(its[0].Copy, null)];
        }
        return its.SelectMany(i => Read(plugin, [i], how)).ToList();   // one of them is damaged, or can't be in one plugin with another
    }

    BuildKit.RawRecord Stored(Copy c, HashSet<Place>? other)
    {
        var fields = c.Fields.Select(f => (f.Sig, Data: f.Data.ToArray())).ToList();
        foreach (var p in c.Links.OrderByDescending(p => p.At))   // a number in a perk's text can change its length
        {
            var number = (NumberOf(p) ?? p.Number) ^ (other?.Contains(p) == true ? 1u : 0);
            if (p.Text > 0) fields[p.Field] = (fields[p.Field].Sig, PerkActivityLinks.With(fields[p.Field].Data, p.At, p.Text, number));
            else BinaryPrimitives.WriteUInt32LittleEndian(fields[p.Field].Data.AsSpan(p.At), number);
        }
        foreach (var p in c.Unsure.Where(p => other?.Contains(p) == true)) fields[p.Field].Data[p.At] ^= 1;   // these can overlap
        var id = numbers(c.Key.ModKey.FileName, c.Key.ID)!.Value;
        var flags = c.Raw.Flags & ~BuildKit.RawRecord.Compressed;
        var head = c.Raw.Bytes[..24];
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(8), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), id);
        return new BuildKit.RawRecord(c.Raw.Type, id, flags, head).WithSubrecords(fields);
    }

    /// <summary>Writes the texts of a localized plugin's copies in string tables for the small plugin. Any four bytes of a copy can be a text's number,
    /// so there can be texts in them that it doesn't use.</summary>
    void WriteStrings(PluginInfo plugin, IEnumerable<(string Sig, byte[] Data)> fields, string folder)
    {
        if (!texts.TryGetValue(plugin.FileName, out var its))
            texts[plugin.FileName] = its = StringsFolderLookupOverlay.TypicalFactory(GameRelease.Starfield, ModKey.FromFileName(plugin.FileName), Path.GetDirectoryName(plugin.Path)!,
                Clean.StreamParams(plugin.Path, read).StringsParam);
        var numbers = fields.SelectMany(f => Enumerable.Range(0, Math.Max(0, f.Data.Length - 3)).Select(s => U32(f.Data, s))).Where(n => n != 0).ToHashSet();
        foreach (var kind in Enum.GetValues<StringsSource>())
            foreach (var language in its.AvailableLanguages(kind))
            {
                var (index, data, count) = (new List<byte>(), new List<byte>(), 0);
                foreach (var n in numbers)
                {
                    if (!its.TryLookup(kind, language, n, out var text)) continue;
                    index.AddRange([.. BitConverter.GetBytes(n), .. BitConverter.GetBytes(data.Count)]);
                    byte[] bytes = [.. Encoding.UTF8.GetBytes(text), 0];
                    if (kind != StringsSource.Normal) data.AddRange(BitConverter.GetBytes(bytes.Length));
                    data.AddRange(bytes);
                    count++;
                }
                File.WriteAllBytes(Path.Combine(folder, StringsUtility.GetFileName(StringsLanguageFormat.Iso, ModKey.FromFileName(SmallName), language, kind)),
                    [.. BitConverter.GetBytes(count), .. BitConverter.GetBytes(data.Count), .. index, .. data]);
            }
    }

    /// <summary>Checks a version: Mutagen must read the same records as links in it as in the plugin's own copy, member by member, and
    /// so must HiddenCompare, which knows most of the others. (LinkPlaces, which gave the places, has no part in this.)</summary>
    /// <returns>the members with other links; null when that can't be told by member</returns>
    IReadOnlySet<string>? Wrong(Copy c, IMajorRecordGetter version)
    {
        try
        {
            var (own, its) = (HiddenCompare.LinksOf(c.Own).ToList(), HiddenCompare.LinksOf(version).ToList());
            if (!own.SequenceEqual(its))
            {
                Log.Write($"patch: {c.Plugin.FileName}'s copy of {c.Key} has links to {string.Join(", ", own)}, and its version to {string.Join(", ", its)}");
                return null;
            }
            var counts = HiddenNumbers.Counts(c.Raw.Type, c.Fields.Select(f => (f.Sig, f.Data)));
            var (was, now) = (Listed(c.Own, counts), Listed(version, counts));
            return was.Keys.Union(now.Keys).Where(m => !(was.GetValueOrDefault(m) ?? []).SequenceEqual(now.GetValueOrDefault(m) ?? [])).ToHashSet();
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"patch: {c.Plugin.FileName}'s copy of {c.Key}: its links can't be checked: {SafeText.OneLine(e.Message)}");
            return null;
        }
    }

    static readonly PartWalker Owners = new(typeof(IOwnerTargetGetter));

    /// <summary>The links Mutagen lists in each member of a record, sorted, without the counts it takes for links and the second number of an item's owner,
    /// which it lists or not.</summary>
    static Dictionary<string, List<FormKey>> Listed(IMajorRecordGetter record, HashSet<uint> counts)
    {
        var found = new Dictionary<string, List<FormKey>>();
        foreach (var p in FieldCompare.Fields(record.GetType()))
        {
            if (p.GetValue(record) is not { } value) continue;
            var keys = new List<FormKey>();
            Add(value);
            lock (Owners)
                Owners.ForEach(value, o =>
                {
                    if (o is IFormLinkContainerGetter owner) foreach (var l in owner.EnumerateFormLinks().Skip(1)) keys.Remove(l.FormKey);
                });
            keys.RemoveAll(k => k.IsNull || counts.Contains(k.ID));
            if (keys.Count > 0) found[p.Name] = [.. keys.OrderBy(k => k.ToString(), StringComparer.OrdinalIgnoreCase)];

            void Add(object v)
            {
                if (v is IFormLinkGetter link) keys.Add(link.FormKey);
                else if (v is IFormLinkContainerGetter holder) keys.AddRange(holder.EnumerateFormLinks().Select(l => l.FormKey));
                else if (v is IEnumerable list and not string && !Overrides.TryBlob(v, out _)) foreach (var x in list) if (x is not null) Add(x);
            }
        }
        return found;
    }

    // ---------- the small plugins ----------

    GameData Game() => new(dataDir, overDirs.Count > 0 ? overDirs : null);

    string Folder() => Directory.CreateDirectory(Path.Combine(work ??= Directory.CreateTempSubdirectory("sf-mod-check-patch-").FullName, $"{++files}")).FullName;

    static byte[] Header(uint flags, IReadOnlyList<string> masters) => Record("TES4", 0, flags,
        [("HEDR", [.. BitConverter.GetBytes(0.96f), .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(FirstModId)]), .. masters.Select(m => ("MAST", (byte[])[.. Encoding.UTF8.GetBytes(m), 0]))]);

    static byte[] Record(string sig, uint id, uint flags = 0, List<(string Sig, byte[] Data)>? fields = null)
    {
        var bytes = new byte[24];
        Encoding.Latin1.GetBytes(sig).CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), id);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 582);
        return new BuildKit.RawRecord(sig, id, flags, bytes).WithSubrecords(fields ?? []).Bytes;
    }

    /// <summary>Records in the groups Mutagen looks for them in. Parents that aren't among them are stand-ins without fields.</summary>
    static byte[] InGroups(List<BuildKit.RawRecord> records)
    {
        const uint Parent = FirstStandIn, Topic = FirstStandIn + 1;
        bool Quests(string sig) => sig is "QUST" or "INFO" or "DIAL" or "SCEN" or "DLBR";
        bool Cells(string sig) => sig == "CELL" || Rewritten.InCell.Contains(sig);
        byte[] All(Func<string, bool> which) => [.. records.Where(r => which(r.Type)).SelectMany(r => r.Bytes)];
        // a stand-in parent with the group of what is in it, or nothing
        byte[] In(string sig, uint id, int group, byte[] content) => content.Length == 0 ? [] : [.. Record(sig, id), .. Group(Id(id), group, content)];
        var bytes = new List<byte>();
        foreach (var g in records.Where(r => !Quests(r.Type) && !Cells(r.Type)).GroupBy(r => r.Type)) bytes.AddRange(Group(Encoding.Latin1.GetBytes(g.Key), 0, [.. g.SelectMany(r => r.Bytes)]));
        if (records.Any(r => Cells(r.Type)))
        {
            var refs = All(Rewritten.InCell.Contains);
            bytes.AddRange(Group("CELL"u8, 0, Group(Id(0), 2, Group(Id(0), 3,
                [.. All(s => s == "CELL"), .. refs.Length == 0 ? [] : (byte[])[.. Record("CELL", Parent), .. Group(Id(Parent), 6, Group(Id(Parent), 9, refs))]]))));
        }
        if (records.Any(r => Quests(r.Type)))
            bytes.AddRange(Group("QUST"u8, 0, [.. All(s => s == "QUST"), .. In("QUST", Parent, 10, [.. All(s => s is "DIAL" or "SCEN" or "DLBR"), .. In("DIAL", Topic, 7, All(s => s == "INFO"))])]));
        return [.. bytes];

        static byte[] Id(uint id) => BitConverter.GetBytes(id);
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

    void Forget()
    {
        foreach (var mod in open) mod.Dispose();
        open.Clear();
        versions.Clear();
        byRecord.Clear();
        done.Clear();
    }

    public void Dispose()
    {
        Forget();
        if (work is null) return;
        try { Directory.Delete(work, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"patch: {work} can't be deleted: {e.Message}"); }
    }
}
