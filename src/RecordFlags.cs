// Record flags and header facts: each record's header flags by name for its type, how many records of each type set each
// flag, and what a plugin's own header (TES4) says. Read from the raw bytes (RawWalker), so a big master costs one pass.
// The same bit means different things in different record types, so names are kept per type (RecordFlagNames). A bit
// whose meaning isn't known is shown as its number only.
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

/// <summary>What the header flags of a Starfield record mean, by record type. A name is here only when Mutagen 0.55.0's
/// MajorFlag enums and public definitions (see NOTICE) give the same meaning to the same bit of the same
/// type, or when a survey of the official plugins backs it (marked "survey"). Where the two disagree (KYWD and AACT
/// Restricted, for example) the bit has no name here. RecordFlagsTests lists every such difference.</summary>
public static class RecordFlagNames
{
    public const uint PartialForm = 0x4000;

    const string Navmesh = "4000000 Navmesh Filter; 8000000 Navmesh Bounding Box; 10000000 Navmesh Only Cut; 20000000 Navmesh Ignore Erosion; 40000000 Navmesh Ground";
    const string Usable = "4 Heading Marker; 10 Non Occluder; 40 Never Fades; 100 Must Update Anims; 200 Hidden From Local Map; 400 Headtrack Marker; " +
                          "800 Used As Platform; 2000 Pack-In Use Only; 10000 Random Anim Start; 20000 Dangerous; 100000 Ignore Object Interaction; " +
                          "800000 Is Marker; 2000000 Obstacle; " + Navmesh;
    const string Projectile = "80 Turn Off Fire; 400 Persistent; 800 Initially Disabled; 10000000 Reflected By Auto Water; 20000000 Don't Havok Settle; 40000000 No Respawn";

    static readonly Dictionary<string, Dictionary<uint, string>> ByType = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ACHR"] = "200 Starts Dead; 400 Persistent; 800 Initially Disabled; 2000 Starts Unconscious; 2000000 No AI Acquire; 20000000 Don't Havok Settle",
        ["ACTI"] = Usable + "; 8000 Has Distant LOD",
        ["ALCH"] = "20000000 Medicine",
        ["AMMO"] = "4 Non-Playable",
        ["ARMA"] = "40 No Underarmor Scaling; 80 Is Skin; 100 Is Skin Hands; 400 No Model; 40000000 Hi-Res First Person Only",
        ["ARMO"] = "4 Non-Playable; 40 Shield",
        ["CELL"] = "4 Is Unique; 80 No PreVis; 400 Persistent; 4000 Partial Form; 20000 Off Limits; 80000 Can't Wait",
        ["CONT"] = "8000 Has Distant LOD; 10000 Random Anim Start; 2000000 Obstacle; " + Navmesh,
        ["CSTY"] = "80000 Allow Dual Wielding",
        ["DIAL"] = "4000 Partial Form",
        ["DOOR"] = "10 Non Occluder; 8000 Has Distant LOD; 10000 Random Anim Start; 800000 Is Marker",
        ["FURN"] = Usable + "; 80 Is Template",
        ["GBFM"] = "4 Unique",   // public definitions and a survey: 49 of Starfield.esm's 3,141 set it, story ships among them
        ["GLOB"] = "40 Constant",
        ["HDPT"] = "4 Non-Playable",
        ["IDLM"] = "20000000 Child Can Use",
        ["INFO"] = "40 Info Group; 80 Exclude From Export; 2000 Actor Changed",
        ["KEYM"] = "800 Calc Value From Components; 2000 Pack-In Use Only",
        ["LAYR"] = "8000000 Starts Frozen",
        ["LCTN"] = "800 Interior Cells Use Ref Location For World Map Player Marker; 4000 Partial Form; 20000 Off Limits; 80000 Can't Wait; 100000 Public Area",   // 4000: public definitions and a survey
        ["LIGH"] = "4 Non-Playable; 200 Hidden From Local Map; 8000 Adaptive Lighting; 10000 Random Anim Start; 80000 Has Currents; 2000000 Obstacle; 10000000 Portal-Strict",
        ["LSCR"] = "400 Displays In Main Menu; 8000 No Rotation",
        ["LVLB"] = "8000 Calculate All",
        ["LVLI"] = "8000 Use All",
        ["LVLN"] = "8000 Calculate All",
        ["LVLP"] = "80 Apply LRT To All But Pivot",
        ["MGEF"] = "4 Non-Playable; 10 Ground Piece; 200 Hidden From Local Map; 800 Used As Platform; 80000 Has Currents; " + Navmesh,
        ["MISC"] = "800 Calc From Components; 2000 Pack-In Use Only",   // Mutagen holds the bit numbers (11 and 13) as values
        ["MSTT"] = "100 Must Update Anims; 200 Hidden From Local Map; 800 Used As Platform; 2000 Pack-In Use Only; 8000 Has Distant LOD; 10000 Random Anim Start; " +
                   "80000 Has Currents; 2000000 Obstacle; 4000000 Navmesh Filter; 8000000 Navmesh Bounding Box; 40000000 Navmesh Ground",
        ["NAVM"] = "4000000 Autogen",
        ["NPC_"] = "20000000 Bleedout Override",
        ["PERK"] = "4 Non-Playable",
        ["QUST"] = "4000 Partial Form",
        // a placed object's other flags mean different things for different bases (a door, a light, a container)
        ["REFR"] = "400 Persistent; 800 Initially Disabled",
        ["REGN"] = "40 Border Region",
        ["SCOL"] = "200 Hidden From Local Map; 400 Loadscreen; 800 Used As Platform; 8000 Has Distant LOD; 2000000 Obstacle; 4000000 Navmesh Filter; " +
                   "8000000 Navmesh Bounding Box; 40000000 Navmesh Ground",
        ["STAT"] = "4 Heading Marker; 10 Non Occluder; 200 Hidden From Local Map; 400 Headtrack Marker; 800 Used As Platform; 2000 Pack-In Use Only; " +
                   "8000 Has Distant LOD; 80000 Has Currents; 800000 Is Marker; 2000000 Obstacle; 4000000 Navmesh Filter; 8000000 Navmesh Bounding Box; 40000000 Navmesh Ground",
        ["TERM"] = "8000 Has Distant LOD; 10000 Random Anim Start",
        ["WEAP"] = "4 Non-Playable",
        ["WRLD"] = "4000 Partial Form; 80000 Can't Wait",   // 4000: public definitions and a survey
        ["PARW"] = Projectile, ["PBAR"] = Projectile, ["PBEA"] = Projectile, ["PCON"] = Projectile,
        ["PFLA"] = Projectile, ["PGRE"] = Projectile, ["PHZD"] = Projectile, ["PMIS"] = Projectile,
    }.ToDictionary(t => t.Key, t => Parse(t.Value), StringComparer.Ordinal);

    // Overlay (Mutagen) and Update (public definitions) are both given for 0x200, so it has no name; 0x800 marks a BlueprintShips file
    static readonly Dictionary<uint, string> Plugin = new()
    {
        [Flags.Master] = "Master", [Flags.Localized] = "Localized", [Flags.Light] = "Light", [Flags.Medium] = "Medium", [0x800] = "Blueprint",
    };

    static Dictionary<uint, string> Parse(string list) => list.Split("; ")
        .ToDictionary(x => uint.Parse(x[..x.IndexOf(' ')], NumberStyles.HexNumber, CultureInfo.InvariantCulture), x => x[(x.IndexOf(' ') + 1)..]);

    /// <summary>The name of one bit in a record of this type ("TES4" = the plugin header), or null when it isn't known.</summary>
    public static string? Of(string sig, uint bit)
    {
        if (sig == "TES4") return Plugin.GetValueOrDefault(bit);
        if (bit == Flags.Deleted) return "Deleted";
        if (bit == Flags.Compressed) return "Compressed";
        return ByType.TryGetValue(sig, out var names) ? names.GetValueOrDefault(bit) : null;
    }

    /// <summary>Whether this type is known to use partial forms (a copy that holds only the fields it changes).</summary>
    public static bool CanBePartial(string sig) => Of(sig, PartialForm) != null;

    /// <summary>The single bits set in a flags value, lowest first.</summary>
    public static IEnumerable<uint> Bits(uint flags)
    {
        for (int i = 0; i < 32; i++) if ((flags & 1u << i) != 0) yield return 1u << i;
    }
}

/// <summary>What to read. Plugins: plugin files in load order. MasterHeader: finds a master's header by file name (null =
/// not found; an error counts as not readable). Type: count (and list as deleted or partial) only this record type. Key or EditorId: also list each plugin's
/// copies of one record, whatever its type.</summary>
public sealed record RecordFlagsSettings(IReadOnlyList<string> Plugins, Func<string, RawHeader?> MasterHeader, string? Type = null,
                                         FormKey? Key = null, string? EditorId = null);

/// <summary>What a plugin's header says. A null number or text means the header doesn't have that field.</summary>
public sealed class HeaderFacts
{
    public uint Flags;
    public ushort FormVersion;
    public float? Version;
    /// <summary>HEDR's record count, as stored.</summary>
    public uint? RecordCount;
    public uint? NextObjectId;
    public string? Author, Description;
    public List<string> Masters = new();
    /// <summary>How many FormIDs the ONAM fields hold.</summary>
    public int? OnamCount;
    /// <summary>The number the INCC field holds (the interior cell count).</summary>
    public uint? Incc;
    /// <summary>Why part of the header couldn't be read, or null.</summary>
    public string? Problem;
    public Style Style => (Flags & SfModCheck.Flags.Light) != 0 ? Style.Light : (Flags & SfModCheck.Flags.Medium) != 0 ? Style.Medium : Style.Full;
}

/// <summary>One record's flags. EditorId null: the record has none, or (NameUnread) its data can't be read.</summary>
public sealed record FlaggedRecord(string Sig, string FormKey, uint StoredId, string? EditorId, bool NameUnread, uint Flags, ushort FormVersion);

/// <summary>One record type's counts: Bits is each flag bit to the number of records that set it.</summary>
public sealed class TypeFlags
{
    public int Records, Flagged;
    public SortedDictionary<uint, int> Bits = new();
}

public sealed class PluginFlags
{
    public required string Name;
    public HeaderFacts? Header;
    /// <summary>Every record and group reached, whatever Type asks for.</summary>
    public int Records, Groups;
    public SortedDictionary<string, TypeFlags> Types = new(StringComparer.Ordinal);
    public List<FlaggedRecord> Deleted = new(), Partial = new(), PartialBitElsewhere = new();
    /// <summary>The copies of the asked-for record.</summary>
    public List<FlaggedRecord> Copies = new();
    /// <summary>Records whose EditorID couldn't be read while looking for one by EditorID.</summary>
    public int NamesUnread;
    /// <summary>Masters whose header wasn't found or can't be read: FormIDs are read as if they were full masters.</summary>
    public List<string> UnknownMasters = new();
    /// <summary>Records whose FormID names a master index past the end of the master list, as "KYWD 03000800".</summary>
    public List<string> PastEnd = new();
    /// <summary>Why the plugin wasn't read, or not to its end (the counts then hold only what was reached).</summary>
    public string? Problem;
}

public sealed class RecordFlagsResult
{
    public required RecordFlagsSettings Settings;
    public List<PluginFlags> Plugins = new();
    /// <summary>Whether a plugin was read in full: its header, its records, and, when one record is asked for, every
    /// EditorID looked at and every master its FormIDs are numbered by.</summary>
    public bool IsComplete(PluginFlags p) => p.Problem == null && p.Header?.Problem == null && p.NamesUnread == 0 && !(AskedForRecord && p.UnknownMasters.Count > 0);
    public bool Complete => Plugins.All(IsComplete);
    public bool AskedForRecord => Settings.Key != null || Settings.EditorId != null;
    public int CopiesFound => Plugins.Sum(p => p.Copies.Count);
}

public static class RecordFlags
{
    public static RecordFlagsResult Read(RecordFlagsSettings s)
    {
        var result = new RecordFlagsResult { Settings = s };
        // the wanted record's keys: a copy is found by its key even when that copy has no EditorID or another one
        var wanted = new HashSet<(string, uint)>();
        if (s.Key is { } k) wanted.Add((k.ModKey.FileName.String.ToLowerInvariant(), k.ID));
        // an EditorID's keys are collected over every plugin first, because an earlier plugin's copy can have another name
        if (s.EditorId != null && s.Plugins.Count > 1)
            foreach (var path in s.Plugins)
                try { ReadPlugin(path, new PluginFlags { Name = Path.GetFileName(path) }, s, wanted); }
                catch (Exception e) when (Fatal.Recoverable(e)) { }   // the pass below reads it again and says why
        foreach (var path in s.Plugins)
        {
            var p = new PluginFlags { Name = Path.GetFileName(path) };
            result.Plugins.Add(p);
            try { ReadPlugin(path, p, s, wanted); }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                p.Problem = $"it can't be read ({e.GetType().Name}: {e.Message})";
                Log.Write($"record flags: {SafeText.OneLine(p.Name)}: {e.GetType().Name}: {SafeText.OneLine(e.Message)}");
            }
        }
        return result;
    }

    static void ReadPlugin(string path, PluginFlags p, RecordFlagsSettings s, HashSet<(string, uint)> wanted)
    {
        using var f = new RawFile(path);
        if (f.Length < 24 || f.Sig(0) != "TES4") { p.Problem = "it is not a plugin: it doesn't start with a TES4 header"; return; }
        var h = p.Header = ReadHeader(f);
        var styles = new Dictionary<string, Style>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in h.Masters)
        {
            if (styles.ContainsKey(m)) continue;
            RawHeader? mh = null;
            // a master that can't be opened (another program holds it, or no permission) isn't this plugin's fault
            try { if (BuildKit.GameData.IsPlainPluginName(m)) mh = s.MasterHeader(m); }
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"record flags: master {SafeText.OneLine(m)} can't be read: {e.GetType().Name}: {SafeText.OneLine(e.Message)}"); }
            styles[m] = mh?.Style ?? Style.Full;
            if (mh == null) p.UnknownMasters.Add(m);
        }
        var ids = new IdMap(p.Name, h.Style, h.Masters.Select(m => (m, styles[m])));
        (string File, uint Local, bool PastEnd) KeyOf(uint stored)
        {
            var (file, local, _, pastEnd) = ids.DecodeAsRead(stored);
            var style = file.Equals(p.Name, StringComparison.OrdinalIgnoreCase) ? h.Style : styles[file];
            return (file, IdMap.Mask(local, style), pastEnd);
        }

        var w = new RawWalker(f, deep: false, (_, _, _) => { });
        w.OnRecord = r =>
        {
            var sig = string.Intern(r.Sig);
            bool counted = s.Type == null || sig == s.Type;
            if (counted)
            {
                if (!p.Types.TryGetValue(sig, out var t)) p.Types[sig] = t = new();
                t.Records++;
                if (r.Flags != 0) t.Flagged++;
                foreach (var bit in RecordFlagNames.Bits(r.Flags)) t.Bits[bit] = t.Bits.GetValueOrDefault(bit) + 1;
            }

            bool deleted = counted && (r.Flags & Flags.Deleted) != 0, partial = counted && (r.Flags & RecordFlagNames.PartialForm) != 0;
            var key = KeyOf(r.FormId);
            if (key.PastEnd) p.PastEnd.Add($"{sig} {r.FormId:X8}");
            bool copy = wanted.Contains((key.File.ToLowerInvariant(), key.Local));
            if (!deleted && !partial && !copy && s.EditorId == null) return;
            var name = EditorIdOf(f, r, out var unread);
            if (s.EditorId != null)
            {
                if (unread) p.NamesUnread++;
                if (s.EditorId.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    copy = true;
                    wanted.Add((key.File.ToLowerInvariant(), key.Local));
                }
            }
            if (!deleted && !partial && !copy) return;
            var rec = new FlaggedRecord(sig, $"{key.Local:X6}:{key.File}", r.FormId, name, unread, r.Flags, r.FormVersion);
            if (deleted) p.Deleted.Add(rec);
            if (partial) (RecordFlagNames.CanBePartial(sig) ? p.Partial : p.PartialBitElsewhere).Add(rec);
            if (copy) p.Copies.Add(rec);
        };
        try { w.Walk(); }
        finally { p.Records = w.Records; p.Groups = w.Groups; }
        if (w.StoppedEarly is { } why) p.Problem = $"it can't be read to the end ({why}), so the records after that point are not counted";
    }

    static string? EditorIdOf(RawFile f, RawRecord r, out bool unread)
    {
        unread = r.Size > int.MaxValue;
        if (unread) return null;
        var body = f.Span(r.Offset + 24, (int)r.Size);
        if ((r.Flags & Flags.Compressed) != 0)
        {
            var unpacked = Subrecords.Decompress(body, out _);
            unread = unpacked == null;
            if (unread) return null;
            body = unpacked;
        }
        var name = RecordIndex.EditorId(body);
        // no name: the record has none, or a damaged field hides it
        if (name == null) { Subrecords.Parse(body, out var bad); unread = bad != null; }
        return name;
    }

    static HeaderFacts ReadHeader(RawFile f)
    {
        var h = new HeaderFacts { Flags = f.U32(8), FormVersion = f.U16(20) };
        var size = f.U32(4);
        if (size > f.Length - 24 || size > int.MaxValue) { h.Problem = $"the header ({size} bytes) runs past the end of the file"; return h; }
        static string Text(byte[] d) => Encoding.UTF8.GetString(d).TrimEnd('\0');
        foreach (var (type, d) in Subrecords.Parse(f.Span(24, (int)size), out h.Problem))
            switch (type)
            {
                case "HEDR" when d.Length >= 12:
                    h.Version = BitConverter.ToSingle(d, 0);
                    h.RecordCount = BitConverter.ToUInt32(d, 4);
                    h.NextObjectId = BitConverter.ToUInt32(d, 8);
                    break;
                case "MAST": h.Masters.Add(Text(d)); break;
                case "CNAM": h.Author = Text(d); break;
                case "SNAM": h.Description = Text(d); break;
                case "ONAM": h.OnamCount = (h.OnamCount ?? 0) + d.Length / 4; break;
                case "INCC" when d.Length >= 4: h.Incc = BitConverter.ToUInt32(d, 0); break;
            }
        if (h.Problem == null && h.RecordCount == null) h.Problem = "it has no complete HEDR field";
        return h;
    }

    static string Hex(uint v) => "0x" + v.ToString("X8", CultureInfo.InvariantCulture);
    static string N(long v) => v.ToString("N0", CultureInfo.InvariantCulture);
    static string Count(long n, string one) => $"{N(n)} {one}{(n == 1 ? "" : "s")}";

    /// <summary>A flags value with each bit named for the type, e.g. "0x00004420: Deleted, Persistent, Partial Form"; a
    /// bit with no known meaning is its number.</summary>
    public static string Describe(string sig, uint flags) => flags == 0 ? "0x00000000 (none)"
        : Hex(flags) + ": " + string.Join(", ", RecordFlagNames.Bits(flags).Select(b => RecordFlagNames.Of(sig, b) ?? $"{Hex(b)} (meaning not known)"));

    /// <summary>The report. max: how many deleted and partial records are listed per plugin (0 = all).</summary>
    public static IEnumerable<string> Lines(RecordFlagsResult result, int max)
    {
        var s = result.Settings;
        foreach (var p in result.Plugins)
        {
            yield return SafeText.OneLine(p.Name);
            if (p.Problem != null) yield return $"  NOT FULLY CHECKED: {SafeText.OneLine(p.Problem)}";
            if (p.Header is not { } h) continue;
            foreach (var l in HeaderLines(p, h)) yield return l;
            if (p.UnknownMasters.Count > 0)
                yield return $"  masters not found or not readable: {string.Join(", ", p.UnknownMasters.Select(m => SafeText.OneLine(m)))}. They are taken as full masters, so a FormID below may name the wrong record.";
            if (p.PastEnd.Count > 0) yield return "  WARNING: " + IdMap.PastEndText(p.PastEnd.Count, p.PastEnd);
            if (result.AskedForRecord)
            {
                foreach (var r in p.Copies) yield return $"  record {Show(r)}: flags {Describe(r.Sig, r.Flags)}; form version {r.FormVersion}";
                if (p.Copies.Count == 0) yield return "  record: " + (!result.IsComplete(p) ? "not found in what could be read" : "this plugin has no copy of it");
                if (p.NamesUnread > 0) yield return $"  NOT CHECKED: {Count(p.NamesUnread, "record")} whose data is damaged, so the EditorID can't be read";
            }
            foreach (var l in Listed("DELETED", "deleted records", p.Deleted, max)) yield return l;
            foreach (var l in Listed("PARTIAL FORM", "partial forms", p.Partial, max)) yield return l;
            if (p.PartialBitElsewhere.Count > 0)
                foreach (var l in Listed("0x00004000", "0x00004000 on a type not known to use partial forms", p.PartialBitElsewhere, max)) yield return l;
            if (p.Types.Count == 0)
            {
                yield return s.Type == null ? "  no records" + (p.Problem != null ? " reached" : "") : $"  no {s.Type} records" + (p.Problem != null ? " in the part that was read" : "");
                continue;
            }
            yield return "  flags by record type:";
            foreach (var (sig, t) in p.Types)
            {
                yield return $"    {sig}  {Count(t.Records, "record")}, {N(t.Flagged)} with a flag";
                foreach (var (bit, n) in t.Bits) yield return $"      {Hex(bit)}  {N(n),9}  {RecordFlagNames.Of(sig, bit) ?? "(meaning not known)"}";
            }
        }
    }

    static IEnumerable<string> HeaderLines(PluginFlags p, HeaderFacts h)
    {
        if (h.Problem != null) yield return $"  NOT FULLY CHECKED: the plugin header: {SafeText.OneLine(h.Problem)}";
        const uint both = Flags.Light | Flags.Medium;
        yield return $"  type: {h.Style.ToString().ToLowerInvariant()}" + ((h.Flags & both) == both ? " (the light and medium marks are both set)" : "");
        yield return $"  header flags: {Describe("TES4", h.Flags)}";
        yield return $"  form version: {h.FormVersion}; header version: {h.Version?.ToString(CultureInfo.InvariantCulture) ?? "not there"}";
        yield return $"  masters: {h.Masters.Count}";
        for (int i = 0; i < h.Masters.Count; i++) yield return $"    {i + 1}. {SafeText.OneLine(h.Masters[i])}";
        yield return $"  record count in the header: {(h.RecordCount is { } c ? N(c) : "not there")}; in the file: {Count(p.Records, "record")} and {Count(p.Groups, "group")} ({N((long)p.Records + p.Groups)} together)";
        yield return $"  next object ID: {(h.NextObjectId is { } id ? Hex(id) : "not there")}";
        yield return $"  author: {SafeText.OneLine(h.Author) ?? "not there"}";
        yield return $"  description: {SafeText.OneLine(h.Description) ?? "not there"}";
        yield return $"  overridden forms listed (ONAM): {(h.OnamCount is { } o ? N(o) : "not there")}; interior cell count (INCC): {(h.Incc is { } n ? N(n) : "not there")}";
    }

    static string Show(FlaggedRecord r) => $"{r.Sig} {SafeText.OneLine(r.FormKey)} " +
        (r.NameUnread ? "(EditorID can't be read)" : string.IsNullOrEmpty(r.EditorId) ? "(no EditorID)" : SafeText.OneLine(r.EditorId));

    static IEnumerable<string> Listed(string mark, string what, List<FlaggedRecord> list, int max)
    {
        yield return $"  {what}: {N(list.Count)}" + (list.Count == 0 ? "" : $" ({string.Join(", ", list.GroupBy(r => r.Sig).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {N(g.Count())}"))})");
        var shown = max <= 0 ? list.Count : Math.Min(max, list.Count);
        foreach (var r in list.Take(shown)) yield return $"    {mark}  {Show(r)}";
        if (shown < list.Count) yield return $"    ... and {N(list.Count - shown)} more (--max 0 lists them all)";
    }

    /// <summary>The counts for a RESULT line, from the same lists the report prints.</summary>
    public static string Summary(RecordFlagsResult result)
    {
        var ps = result.Plugins;
        var type = result.Settings.Type is { } t ? t + " " : "";
        return $"{Count(ps.Count, "plugin")}, {Count(ps.Sum(p => p.Types.Values.Sum(x => (long)x.Records)), type + "record")}, " +
               $"{N(ps.Sum(p => p.Types.Values.Sum(x => (long)x.Flagged)))} with a flag, {N(ps.Sum(p => p.Deleted.Count))} deleted, " +
               Count(ps.Sum(p => p.Partial.Count), "partial form") +
               (result.AskedForRecord ? $", {(result.CopiesFound == 1 ? "1 copy" : N(result.CopiesFound) + " copies")} of the record" : "") +
               (result.Complete ? "" : ", NOT FULLY CHECKED: " + string.Join(", ", ps.Where(p => !result.IsComplete(p)).Select(p => SafeText.OneLine(p.Name))));
    }

    /// <summary>The same facts as JSON. Nothing is cut.</summary>
    public static JsonObject Json(RecordFlagsResult result) => new()
    {
        ["complete"] = result.Complete,
        ["type"] = result.Settings.Type,
        ["copiesFound"] = result.AskedForRecord ? result.CopiesFound : null,
        ["plugins"] = Array(result.Plugins, PluginJson),
    };

    static JsonArray Array<T>(IEnumerable<T> items, Func<T, JsonNode?> one) => new(items.Select(one).ToArray());
    static string Raw(uint v) => v.ToString("X8", CultureInfo.InvariantCulture);

    static JsonArray FlagsJson(string sig, uint flags) =>
        Array(RecordFlagNames.Bits(flags), b => new JsonObject { ["bit"] = Raw(b), ["name"] = RecordFlagNames.Of(sig, b) });

    static JsonNode RecordJson(FlaggedRecord r) => new JsonObject
    {
        ["type"] = r.Sig, ["formKey"] = r.FormKey, ["storedFormId"] = Raw(r.StoredId), ["editorId"] = r.EditorId, ["editorIdUnread"] = r.NameUnread,
        ["flags"] = Raw(r.Flags), ["flagNames"] = FlagsJson(r.Sig, r.Flags), ["formVersion"] = r.FormVersion,
    };

    static JsonNode PluginJson(PluginFlags p) => new JsonObject
    {
        ["plugin"] = p.Name,
        ["problem"] = p.Problem,
        ["header"] = p.Header is not { } h ? null : new JsonObject
        {
            ["type"] = h.Style.ToString().ToLowerInvariant(), ["flags"] = Raw(h.Flags), ["flagNames"] = FlagsJson("TES4", h.Flags),
            ["formVersion"] = h.FormVersion, ["headerVersion"] = h.Version is { } v && float.IsFinite(v) ? v : null, ["masters"] = Array(h.Masters, m => m),
            ["recordCount"] = h.RecordCount, ["nextObjectId"] = h.NextObjectId is { } id ? Raw(id) : null,
            ["author"] = h.Author, ["description"] = h.Description, ["onamCount"] = h.OnamCount, ["incc"] = h.Incc, ["problem"] = h.Problem,
        },
        ["records"] = p.Records,
        ["groups"] = p.Groups,
        ["mastersNotFound"] = Array(p.UnknownMasters, m => m),
        ["pastEnd"] = Array(p.PastEnd, x => x),
        ["types"] = Array(p.Types, t => new JsonObject
        {
            ["type"] = t.Key, ["records"] = t.Value.Records, ["withFlags"] = t.Value.Flagged,
            ["flags"] = Array(t.Value.Bits, b => new JsonObject { ["bit"] = Raw(b.Key), ["name"] = RecordFlagNames.Of(t.Key, b.Key), ["records"] = b.Value }),
        }),
        ["deleted"] = Array(p.Deleted, RecordJson),
        ["partialForms"] = Array(p.Partial, RecordJson),
        ["partialBitElsewhere"] = Array(p.PartialBitElsewhere, RecordJson),
        ["copies"] = Array(p.Copies, RecordJson),
        ["editorIdsUnread"] = p.NamesUnread,
    };
}
