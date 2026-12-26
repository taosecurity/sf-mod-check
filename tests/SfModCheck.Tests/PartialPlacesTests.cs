// sf-mod-check spec-check: which subrecords a field is read from, asked of Mutagen's reader itself. PartialForm.Places says it by hand for some
// fields; here each row is held against what changes the field when only one subrecord of a made-up record changes. No game data.
using System.Collections;
using System.Reflection;
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class PartialPlacesTests
{
    static byte[] Rec(string sig, uint id, byte[] body) =>
        [.. Encoding.ASCII.GetBytes(sig), .. BitConverter.GetBytes(body.Length), .. BitConverter.GetBytes(FieldCompare.PartialFormFlag), .. BitConverter.GetBytes(id), 0, 0, 0, 0, 0x45, 2, 0, 0, .. body];
    static byte[] Sub(string sig, byte[] d) => [.. Encoding.ASCII.GetBytes(sig), .. BitConverter.GetBytes((ushort)d.Length), .. d];
    static byte[] Group(int type, byte[] label, byte[] body) => [.. "GRUP"u8, .. BitConverter.GetBytes(24 + body.Length), .. label, .. BitConverter.GetBytes(type), .. new byte[8], .. body];
    static readonly byte[] Header = [.. "TES4"u8, 18, 0, 0, 0, 1, 0, 0, 0, .. new byte[12], .. "HEDR"u8, 12, 0, .. BitConverter.GetBytes(0.96f), 1, 0, 0, 0, 0, 9, 0, 0];
    static readonly byte[] Id = Sub("EDID", [.. "X_X"u8, 0]), Up = Sub("EDID", [.. "X_Up"u8, 0]), Parent = BitConverter.GetBytes(0x800), Topic = BitConverter.GetBytes(0x801);

    /// <summary>The record in the group that its type stands in.</summary>
    static byte[] Wrap(string sig, byte[] rec) => sig switch
    {
        "INFO" => Group(0, "QUST"u8.ToArray(), [.. Rec("QUST", 0x800, Up), .. Group(10, Parent, [.. Rec("DIAL", 0x801, Up), .. Group(7, Topic, rec)])]),
        "CELL" => Group(0, "CELL"u8.ToArray(), Group(2, new byte[4], Group(3, new byte[4], rec))),
        "DIAL" or "SCEN" or "DLBR" => Group(0, "QUST"u8.ToArray(), [.. Rec("QUST", 0x800, Up), .. Group(10, Parent, rec)]),
        "REFR" or "ACHR" or "NAVM" or "PHZD" or "PGRE" or "PARW" or "PBEA" or "PFLA" or "PCON" or "PBAR" or "PMIS" =>
            Group(0, "CELL"u8.ToArray(), Group(2, new byte[4], Group(3, new byte[4], [.. Rec("CELL", 0x800, Up), .. Group(6, Parent, Group(9, Parent, rec))]))),
        _ => Group(0, Encoding.ASCII.GetBytes(sig), rec),
    };

    /// <summary>What a subrecord may hold: nothing, zeros and two patterns, in many sizes; for an object mod's DATA two real ones,
    /// and for the start of a component its name.</summary>
    static IEnumerable<byte[]> Contents(string type, string sub)
    {
        if (sub == "DATA" && type.EndsWith("Modification", StringComparison.Ordinal)) return [Mod(type, 0), Mod(type, 1)];
        if (sub == "BFCB") return [Encoding.ASCII.GetBytes("BGSOrbitalDataComponent_Component\0")];
        return new[] { 0, 1, 2, 4, 6, 8, 12, 16, 36, 64, 200 }.SelectMany(n => new[] { 0, 1, 2 }.Where(k => n > 0 || k == 0)
            .Select(k => Enumerable.Range(0, n).Select(i => (byte)(k == 2 ? (i % 4 == 0 ? 1 : 0) : k)).ToArray()));
    }

    /// <summary>An object mod's DATA, with every number 0 and no entries, or every number 1 and one entry in each list.</summary>
    static byte[] Mod(string type, byte n)
    {
        var name = Encoding.ASCII.GetBytes((type switch { "ArmorModification" => "TESObjectARMOR_InstanceData", "FloraModification" => "TESFlora_InstanceData", "NpcModification" => "TESNPC_InstanceData",
            "WeaponModification" => "TESObjectWEAP_InstanceData", "ObjectModification" => " NONE", _ => n == 0 ? "Made_InstanceData" : "Other_InstanceData" }) + "\0");
        var d = new List<byte> { n, 0, 0, 0, n, 0, 0, 0, n, 0 };      // how many includes and properties, two bytes
        d.AddRange(BitConverter.GetBytes(name.Length)); d.AddRange(name);
        d.AddRange(new byte[] { n, n, n, 8, 0, 0, n, 0, 0, 0 });      // rank, offset, attach point, how many parent slots
        if (n > 0) d.AddRange(new byte[] { 1, 8, 0, 0 });
        d.AddRange(new byte[] { n, 0, 0, 0 });
        if (n > 0) d.AddRange(new byte[7 + 24]);
        return d.ToArray();
    }

    /// <summary>A field of a made-up record. There: the reader gives something, if only an empty group.</summary>
    internal sealed record Seen(bool? Held, string Value, string Class, bool There = false);
    /// <summary>One subrecord; a race's NAME comes in a set of 64.</summary>
    internal sealed record Asked(string Sub, byte[] Data, int Times = 1);

    /// <summary>The fields of made-up partial records with these subrecords, in this order; null for a record that Mutagen can't read. All go into
    /// one plugin; when one of them stops the reader, the plugin is made again in halves.</summary>
    static Dictionary<string, Seen>?[] Read(string sig, string[] fields, IReadOnlyList<Asked[]> records)
    {
        if (records.Count == 0) return [];
        var body = new List<byte>();
        for (int i = 0; i < records.Count; i++)
        {
            var one = new List<byte>(Id);
            foreach (var x in records[i])
                for (int k = 0; k < x.Times; k++)
                {
                    if (x.Data.Length > ushort.MaxValue) one.AddRange(Sub("XXXX", BitConverter.GetBytes(x.Data.Length)));   // the size, and 0 in the subrecord itself
                    one.AddRange(Sub(x.Sub, x.Data));
                }
            body.AddRange(Rec(sig, 0x900 + (uint)i, one.ToArray()));
        }
        using var file = new MemoryStream(Header.Concat(Wrap(sig, body.ToArray())).ToArray());
        try
        {
            using var mod = StarfieldMod.CreateFromBinaryOverlay(file, StarfieldRelease.Starfield, "Pp.esm");
            var got = mod.EnumerateMajorRecords().Where(x => x.FormKey.ID >= 0x900).ToDictionary(x => (int)x.FormKey.ID - 0x900);
            if (got.Count != records.Count) throw new InvalidDataException();
            return [.. Enumerable.Range(0, records.Count).Select(i => fields.ToDictionary(f => f, f =>
            {
                var p = FieldCompare.Fields(got[i].GetType()).FirstOrDefault(x => x.Name == f);
                if (p == null) return new Seen(null, "no such field", got[i].Registration.ClassType.Name);
                string v;
                object? raw = null;
                try { v = FieldCompare.Dump(Misread.Own(got[i], f, raw = FieldCompare.Get(p, got[i]))); } catch (Exception) { v = "can't be read"; }
                bool? held;
                try { held = PartialForm.Holds(got[i], p); } catch (Exception) { held = null; }
                return new Seen(held, v, got[i].Registration.ClassType.Name, raw != null);
            }))];
        }
        catch (Exception) when (records.Count == 1) { return [null]; }
        catch (Exception) { return [.. Read(sig, fields, [.. records.Take(records.Count / 2)]), .. Read(sig, fields, [.. records.Skip(records.Count / 2)])]; }
    }

    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    static Type? Reg(string name) => typeof(StarfieldMod).Assembly.GetType($"Mutagen.Bethesda.Starfield.{name}_Registration");
    static IEnumerable<string> KnownTo(Type? reg)
    {
        var specs = reg?.GetProperty("TriggerSpecs", Any)?.GetValue(null) ?? reg?.GetField("_recordSpecs", Any)?.GetValue(null);
        if (specs?.GetType().GetProperty("Value") is { } lazy) specs = lazy.GetValue(specs);
        return specs == null ? [] : ((IEnumerable)specs.GetType().GetProperty("AllRecordTypes")!.GetValue(specs)!).Cast<RecordType>().Select(x => x.Type);
    }

    /// <summary>A type's signature, and the subrecords that Mutagen's reader knows for it.</summary>
    static (string Sig, List<string> Known) Of(string type)
    {
        var sig = ((RecordType)Reg(type)!.GetField("TriggeringRecordType", Any)!.GetValue(null)!).Type;
        var known = new List<string>();
        for (var t = typeof(StarfieldMod).Assembly.GetType($"Mutagen.Bethesda.Starfield.{type}"); t != null; t = t.BaseType) known.AddRange(KnownTo(Reg(t.Name)));
        return (sig, [.. known.Where(x => x is not ("EDID" or "XXXX") && x != sig).Distinct().Order()]);
    }

    public static TheoryData<string> Types => new(PartialForm.Places.Select(p => p.Type).Distinct());

    /// <summary>The subrecords that a field's value can't be read without, or that have a part of each entry. They come after the named one.</summary>
    static Asked[] Rest(string type, string field) => (type, field) switch
    {
        ("Package", "Data") => new[] { new Asked("ANAM", Encoding.ASCII.GetBytes("Bool\0")), new Asked("CNAM", new byte[] { 1 }), new Asked("UNAM", new byte[1]), new Asked("PNAM", new byte[4]) },
        ("Race", _) => new[] { new Asked("RBPC", new byte[256]) },
        ("SecondaryDamageList", _) => new[] { new Asked("ACTV", new byte[] { 1, 0, 0, 0 }) },
        _ => Array.Empty<Asked>(),
    };

    /// <summary>For every row of the table: the field changes when only a named subrecord changes, and it doesn't when any other one does, alone or
    /// beside the named one. The rows' own answers are used nowhere: Mutagen's reader gives every value.</summary>
    [Theory, MemberData(nameof(Types))]
    public void Every_row_names_the_subrecord_that_the_field_is_read_from(string type)
    {
        var (sig, known) = Of(type);
        var wrong = new List<string>();
        foreach (var row in PartialForm.Places.Where(p => p.Type == type))
        {
            var fields = new[] { row.Field };
            var named = row.Subrecords.Split(' ');
            // a worldspace's parent needs a subrecord that has a part of it too
            var ownNeed = named.Contains(row.Needs);
            var needs = row.Needs == null ? Array.Empty<Asked>() : new[] { new Asked(row.Needs, new byte[] { 1, 1, 1, 1, 1, 1, 1, 1 }) };
            var rest = Rest(type, row.Field);
            Seen?[] Ask(IEnumerable<Asked[]> records) => Read(sig, fields, records.ToList()).Select(x => x?[row.Field]).ToArray();
            string One(params Asked[] record) => Ask(new List<Asked[]> { record })[0]?.Value ?? "unreadable";

            var none = One();
            if (rest.Length > 0 && One(rest) != none) wrong.Add($"{row.Field}: {rest[0].Sub} gives it a value without {row.Subrecords}");
            if (row.Needs != null && !ownNeed && One(needs) != "can't be read") wrong.Add($"{row.Field}: {row.Needs} gives it a value");
            var bases = new List<Asked[]>();
            foreach (var n in named)
            {
                var all = Contents(type, n).Select(c => (n == row.Needs ? [] : needs).Append(new Asked(n, c, (type, n) == ("Race", "NAME") ? 64 : 1)).Concat(rest).ToArray()).ToList();
                var seen = Ask(all);
                var values = seen.Where(x => x != null).Select(x => x!.Value).Append(One(needs.Concat(rest).ToArray())).Distinct().ToList();
                if (values.Count < 2) wrong.Add($"{row.Field}: {n} doesn't change it ({values[0]})");
                if (seen.Any(x => x != null && (x.Held != true || x.Class != type))) wrong.Add($"{row.Field}: with {n}, not held");
                if (row.Needs != null && n != row.Needs && Ask(Contents(type, n).Select(c => new[] { new Asked(n, c) })).Any(x => x != null && x.Value != none)) wrong.Add($"{row.Field}: {n} changes it without {row.Needs}");
                // Two contents that give different values. 36 bytes are enough for every field here and are whole entries of each list; behind a
                // shorter one the reader reads on into the next subrecord.
                var good = all.Zip(seen).Where(x => x.Second != null).ToList();
                var whole = good.Where(x => x.First[^(1 + rest.Length)].Data.Length == 36).ToList();
                bases.AddRange((whole.Count > 0 ? whole : good).GroupBy(x => x.Second!.Value).Take(2).Select(g => g.Last().First));
            }

            var skip = named.Concat(rest.Select(x => x.Sub)).Append(row.Needs).ToHashSet();
            var others = known.Append(row.Count).OfType<string>().Distinct().Where(k => !skip.Contains(k)).SelectMany(k => Contents(type, k).Select(c => new Asked(k, c))).ToList();
            var alone = others.Zip(Ask(others.Select(x => new[] { x }))).Where(x => x.Second != null).ToList();
            var count = Count(type, row.Field);
            if (row.Count != count) wrong.Add($"{row.Field}: its count is {count ?? "nowhere"}, the row says {row.Count ?? "nowhere"}");
            foreach (var g in alone.GroupBy(x => x.First.Sub))
            {
                if (g.Any(x => x.Second!.Value != none)) wrong.Add($"{row.Field}: {g.Key} changes it");
                if (g.Any(x => x.Second!.Held != (g.Key == row.Count ? null : false))) wrong.Add($"{row.Field}: with {g.Key} alone, held");
            }
            var beside = new HashSet<string>();
            foreach (var b in bases)
            {
                var value = One(b);
                var few = alone.Select(x => x.First).Where(x => x.Data.Length is 4 or 34 or 36 or 200 || x.Sub == "DATA").ToList();
                // the count stands in front of its list
                foreach (var (x, got) in few.Zip(Ask(few.Select(x => x.Sub == row.Count ? b.Prepend(x).ToArray() : b.Append(x).ToArray()))))
                {
                    if (got == null) continue;
                    beside.Add(x.Sub);
                    if (got.Value != value) wrong.Add($"{row.Field}: {x.Sub} ({x.Data.Length} bytes) changes it beside {b[^(1 + rest.Length)].Sub}");
                }
            }
            var untried = others.Select(x => x.Sub).Distinct().Where(x => !beside.Contains(x)).ToList();
            // parts of a package's entries and of a race's body data, which the reader refuses out of their place
            if (string.Join(" ", untried) != (row is { Type: "Package", Field: not "Data" } ? "ANAM CITC CNAM CTDA PNAM" : type == "Race" ? "NAM1" : "")) wrong.Add($"{row.Field}: not tried: {string.Join(" ", untried)}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong.Distinct()));
    }

    /// <summary>In the types whose partial forms are compared, a field can be a group made from several subrecords. The reader passes over a part
    /// that stands without the group's first one, and the field looks left out: each such part must be in the table.</summary>
    [Fact]
    public void Every_part_of_a_group_that_the_reader_passes_over_is_in_the_table()
    {
        var found = new List<string>();
        foreach (var type in new[] { "Cell", "DialogTopic", "Location", "Quest", "Worldspace" })
            foreach (var p in FieldCompare.Fields(typeof(StarfieldMod).Assembly.GetType($"Mutagen.Bethesda.Starfield.{type}BinaryOverlay")!))
            {
                var name = p.PropertyType.Name[1..].Replace("Getter", "");
                if (typeof(StarfieldMod).Assembly.GetType($"Mutagen.Bethesda.Starfield.{name}BinaryOverlay")?.GetMethod("FillRecordType") == null) continue;
                foreach (var sub in KnownTo(Reg(name)).Distinct())
                {
                    var seen = Read(Of(type).Sig, [p.Name], [.. Contents(type, sub).Select(c => new[] { new Asked(sub, c) })]);
                    found.Add($"{type}.{p.Name} {sub}: {(seen.Any(x => x != null && x[p.Name].There) ? "read" : PartialForm.Places.Any(x => x.Type == type && x.Field == p.Name && x.Needs != null && x.Subrecords.Split(' ').Contains(sub)) ? "in the table" : "passed over")}");
                }
            }
        Assert.Equal("Cell.Ownership XOWN: read, Worldspace.Parent WNAM: read, Worldspace.Parent PNAM: in the table", string.Join(", ", found));
    }

    /// <summary>The subrecord that has the number of a list's entries, as Mutagen writes the list: the one with 2 for two entries and 3 for three.
    /// Null for a field that is no list, or a list without one.</summary>
    static string? Count(string type, string field)
    {
        // their lists are inside one subrecord, each with its count
        if (type is "PlacedObject" || type.EndsWith("Modification", StringComparison.Ordinal)) return null;
        var asm = typeof(StarfieldMod).Assembly;
        var sig = Of(type).Sig;
        Dictionary<string, byte[]> Written(int n)
        {
            var record = (IMajorRecord)System.Activator.CreateInstance(asm.GetType($"Mutagen.Bethesda.Starfield.{type}")!, new FormKey("Pp.esm", 0x900), StarfieldRelease.Starfield)!;
            var p = record.GetType().GetProperty(field);
            if (p == null || !p.PropertyType.IsGenericType || !typeof(IList).IsAssignableFrom(p.PropertyType)) return [];
            if (p.GetValue(record) is not IList list) p.SetValue(record, list = (IList)System.Activator.CreateInstance(p.PropertyType)!);
            var entry = p.PropertyType.GetGenericArguments()[0];
            for (int i = 0; i < n; i++)
                list.Add(entry.Name.StartsWith("IFormLink", StringComparison.Ordinal) ? System.Activator.CreateInstance(typeof(FormLink<>).MakeGenericType(entry.GetGenericArguments()[0]), new FormKey("Pp.esm", 0x901)) : System.Activator.CreateInstance(entry));
            var mod = new StarfieldMod(ModKey.FromNameAndExtension("Pp.esm"), StarfieldRelease.Starfield);
            if (record is DialogTopic topic) { var quest = new Quest(new FormKey("Pp.esm", 0x902), StarfieldRelease.Starfield); quest.DialogTopics.Add(topic); mod.Quests.Add(quest); }
            else mod.GetTopLevelGroup(record.GetType()).AddUntyped(record);
            using var box = new Sandbox();
            var path = Path.Combine(box.Dir, "Pp.esm");
            mod.WriteToBinary(path);
            var all = File.ReadAllBytes(path);
            var start = Enumerable.Range(0, all.Length - 24).First(i => all.AsSpan(i, 4).SequenceEqual(Encoding.ASCII.GetBytes(sig)) && BitConverter.ToUInt32(all, i + 12) == 0x900);
            var b = all[start..(start + 24 + BitConverter.ToInt32(all, start + 4))];
            var subs = new Dictionary<string, byte[]>();
            for (int at = 24; at + 6 <= b.Length; at += 6 + BitConverter.ToUInt16(b, at + 4)) subs.TryAdd(Encoding.ASCII.GetString(b, at, 4), b[(at + 6)..(at + 6 + BitConverter.ToUInt16(b, at + 4))]);
            return subs;
        }
        var (two, three) = (Written(2), Written(3));
        static bool Has(byte[] d, byte n) => d.Length is 1 or 2 or 4 && d[0] == n && d.Skip(1).All(x => x == 0);
        return two.Keys.SingleOrDefault(k => Has(two[k], 2) && three.TryGetValue(k, out var d) && Has(d, 3));
    }

    /// <summary>The fields that the reader gives something other than in an empty form, for the first few contents of a subrecord that it can read.</summary>
    static List<(Asked Sub, HashSet<string> Has)> Few(string type, string sub, Func<IEnumerable<Asked[]>, HashSet<string>?[]> ask)
    {
        // a weather's JNAM is read as 512 bytes, whatever its size
        var all = (sub == "JNAM" && type == "Weather" ? new[] { new byte[512] } : Contents(type, sub)).Select(c => new Asked(sub, c)).ToList();
        var read = all.Zip(ask(all.Select(x => new[] { x }))).Where(x => x.Second != null).Select(x => (x.First, x.Second!)).ToList();
        // the longest: behind a content that is too short the reader reads on into the next subrecord
        return [.. read.OrderByDescending(x => x.Item2.Count > 0).ThenByDescending(x => x.First.Data.Length).Take(2)];
    }

    /// <summary>The reader gives two fields of some record types from one subrecord name, and goes by the order. For every record type and every
    /// pair of its subrecords: does one in front change which field gets the other? The list must be the sweep's, no name more or less.</summary>
    [Fact]
    public void Every_subrecord_name_that_more_than_one_field_shares_is_in_the_list()
    {
        var asm = typeof(StarfieldMod).Assembly;
        var found = new List<string>();
        var unread = new List<string>();
        foreach (var t in asm.GetTypes().Where(t => t.IsClass && !t.IsAbstract && typeof(IMajorRecord).IsAssignableFrom(t) && asm.GetType(t.FullName + "_Registration") != null).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            var (sig, known) = Of(t.Name);
            var fields = FieldCompare.Fields(asm.GetType($"Mutagen.Bethesda.Starfield.{t.Name}BinaryOverlay") ?? t).Select(p => p.Name).ToArray();
            // two types can't be read without these
            var end = t.Name == "Projectile" ? new[] { new Asked("PROD", new byte[114]) } : t.Name == "AimOpticalSightMarker" ? new[] { new Asked("ANAM", new byte[44]) } : Array.Empty<Asked>();
            var none = Read(sig, fields, new List<Asked[]> { end })[0];
            if (none == null) { unread.Add(t.Name); continue; }
            HashSet<string>?[] Ask(IEnumerable<Asked[]> records) => Read(sig, fields, records.Select(r => r.Concat(end).ToArray()).ToList()).Select(x => x == null ? null : fields.Where(f => (x[f].Value, x[f].There) != (none[f].Value, none[f].There)).ToHashSet()).ToArray();
            var few = known.ToDictionary(k => k, k => Few(t.Name, k, Ask));
            unread.AddRange(few.Where(x => x.Value.Count == 0).Select(x => $"{t.Name} {x.Key}"));
            var pairs = new List<(Asked[] Both, HashSet<string> Front, HashSet<string> Alone)>();
            foreach (var x in known) foreach (var s in known) foreach (var front in few[x].Take(1)) foreach (var a in few[s]) pairs.Add((new[] { front.Sub, a.Sub }, front.Has, a.Has));
            var shared = new SortedDictionary<string, (SortedSet<string> First, SortedSet<string> Later, SortedSet<string> Behind)>(StringComparer.Ordinal);
            foreach (var ((both, front, alone), has) in pairs.Zip(Ask(pairs.Select(p => p.Both))))
            {
                if (has == null) continue;
                var more = has.Where(f => !front.Contains(f) && !alone.Contains(f)).ToList();
                // behind itself a list's subrecord may just add an entry; behind another one, the first field must have lost it
                if (more.Count == 0 || both[0].Sub != both[1].Sub && alone.All(f => front.Contains(f) || has.Contains(f))) continue;
                if (!shared.TryGetValue(both[1].Sub, out var w)) shared[both[1].Sub] = w = (new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal));
                w.First.UnionWith(alone);
                w.Later.UnionWith(more);
                if (both[0].Sub != both[1].Sub) w.Behind.Add(both[0].Sub);
            }
            foreach (var (sub, w) in shared) found.Add($"{t.Name} {sub}: {string.Join(" ", w.First)}, then {string.Join(" ", w.Later)}{(PartialForm.Twins.Any(x => x.Type == t.Name && x.Subrecord == sub && x.Between != null) ? "; between: " + string.Join(" ", w.Behind) : "")}");
        }
        var listed = PartialForm.Twins.Select(x => $"{x.Type} {x.Subrecord}: {x.Fields.Split(' ')[0]}, then {string.Join(" ", x.Fields.Split(' ').Skip(1))}{(x.Between != null ? "; between: " + x.Between : "")}").ToList();
        var (missing, extra) = (found.Except(listed).ToList(), listed.Except(found).ToList());
        Assert.True(missing.Count + extra.Count == 0, $"not in the list:\n{string.Join("\n", missing)}\nonly in the list:\n{string.Join("\n", extra)}");
        // nothing is known about these
        Assert.Equal("Faction CRGP, FootstepSet XCNT, GameSettingBool, GameSettingFloat, GameSettingInt, GameSettingString, GameSettingUInt, Race NAM1, Race NAME, Region RDAT, Scene ANAM", string.Join(", ", unread));
    }

    public static TheoryData<string, string> Shared { get { var d = new TheoryData<string, string>(); foreach (var t in PartialForm.Twins) d.Add(t.Type, t.Subrecord); return d; } }

    /// <summary>One subrecord with a shared name doesn't say which field it sets. As many as there are fields can be one for each, but needn't be
    /// (spec-check goes by it for a location alone). For a location's PRPS a subrecord that stands between the two says it too.</summary>
    [Theory, MemberData(nameof(Shared))]
    public void A_shared_name_is_not_checked_unless_the_form_says_which_field_it_is(string type, string sub)
    {
        var twin = PartialForm.Twins.Single(t => t.Type == type && t.Subrecord == sub);
        var fields = twin.Fields.Split(' ');
        var (sig, known) = Of(type);
        var end = type == "Projectile" ? new[] { new Asked("PROD", new byte[114]) } : Array.Empty<Asked>();
        Dictionary<string, Seen>?[] Ask(IEnumerable<Asked[]> records) => Read(sig, fields, records.Select(r => r.Concat(end).ToArray()).ToList());
        // a surface tree's FNAM is 65,536 links
        var all = (type == "SurfaceTree" && sub == "FNAM" ? new[] { Enumerable.Repeat((byte)1, 262144).ToArray() } : Contents(type, sub)).Select(c => new Asked(sub, c)).ToList();
        var one = all.Zip(Ask(all.Select(x => new[] { x }))).Where(x => x.Second != null).ToList();
        Assert.NotEmpty(one);
        Assert.All(one, x => Assert.All(fields, f => Assert.Null(x.Second![f].Held)));
        Assert.All(Ask(new List<Asked[]> { Array.Empty<Asked>() })[0]!.Values, x => Assert.NotEqual(true, x.Held));

        // as many as there are fields: in a row, or with another subrecord between them
        var a = one.OrderByDescending(x => x.First.Data.Length).First(x => x.First.Data.Any(b => b != 0) && x.Second!.Values.All(v => v.Value != "can't be read")).First;
        var none = Ask(new List<Asked[]> { Array.Empty<Asked>() })[0]!;
        var rows = known.Where(k => k != sub).SelectMany(k => Contents(type, k).Where(c => c.Length is 4 or 36 or 200).Select(c => new[] { new Asked(k, c) })).Prepend(Array.Empty<Asked>()).ToList();
        var both = rows.Zip(Ask(rows.Select(x => x.Prepend(a).Append(a).Concat(fields.Length == 3 ? new[] { a } : Array.Empty<Asked>()).ToArray()))).Where(x => x.Second != null).ToList();
        Assert.Contains(both, x => fields.Take(2).All(f => x.Second![f].Held == true && x.Second![f].Value != none[f].Value && x.Second![f].Value != "can't be read"));

        foreach (var k in twin.Between?.Split(' ') ?? [])
        {
            var x = new Asked(k, new byte[36]);
            var got = Ask(new List<Asked[]> { new[] { a, x }, new[] { x, a } });
            Assert.True(got[0]![fields[0]].Held == true && got[0]![fields[1]].Held == false && got[1]![fields[0]].Held == false && got[1]![fields[1]].Held == true, k);
        }
    }

    /// <summary>The same through the command, for a location: the master has both, and the form sets one, both or neither.</summary>
    [Fact]
    public void A_partial_form_with_one_of_two_subrecords_of_a_shared_name_is_not_checked()
    {
        byte[] F(params float[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();
        byte[] Prop(float v) => Sub("PRPS", All(Zeros(4, 7, 9), F(v), new byte[4]));
        byte[] name = Sub("FULL", Encoding.ASCII.GetBytes("x\0")), actors = Sub("ACUN", new byte[12]), radius = Sub("RNAM", F(3));
        var place = (First: "Properties.Value", Second: "Properties2.Value", Full: All(Prop(1), actors, name, Prop(2)));
        static string V(string v) => $"[{v}]";
        void Both(byte[] part, string one, string two, byte[]? middle = null)
        {
            foreach (var (f, v) in new[] { (place.First, one), (place.Second, two) })
            {
                Is(SpecStatus.Matching, Answer("LCTN", place.Full, part, f, V(v), middle: middle));
                Is(SpecStatus.Different, Answer("LCTN", place.Full, part, f, V("77"), middle: middle));
            }
        }
        void Neither(byte[] part, string plugin, byte[]? middle = null)
        {
            foreach (var f in new[] { place.First, place.Second })
                foreach (var v in new[] { "1", "2", "3", "7", "100" })
                {
                    var r = Answer("LCTN", place.Full, part, f, V(v), middle: middle);
                    Is(SpecStatus.NotChecked, r);
                    Assert.Equal($"the library that reads plugins has more than one field stored under the name PRPS in this record type, and it can't be trusted to tell which one the partial form in {plugin} sets: look at the record in xEdit", r.Fields.Single().Note);
                }
        }
        Neither(Prop(3), "PlMod.esm");
        Neither(All(Prop(3), radius), "PlMod.esm");
        Both(radius, "1", "2");
        Both(All(Prop(3), Prop(4)), "3", "4");
        Both(All(Prop(3), actors), "3", "2");   // as in the partial locations of real plugins
        Both(All(name, Prop(4)), "1", "4");
        // a copy in the middle with just one: it matters only for a field that the plugin's own form leaves out
        Both(All(Prop(3), Prop(4)), "3", "4", middle: Prop(5));
        Both(All(Prop(3), Prop(4)), "3", "4", middle: All(Prop(5), actors));
        Both(All(Prop(3), actors), "3", "5", middle: All(name, Prop(5)));
        Neither(radius, "PlMid.esm", middle: Prop(5));
        Neither(Prop(3), "PlMod.esm", middle: Prop(5));
        Is(SpecStatus.Matching, Answer("LCTN", place.Full, All(Prop(3), actors), place.First, V("3"), middle: Prop(5)));   // the second one is the middle copy's or the master's
        Is(SpecStatus.NotChecked, Answer("LCTN", place.Full, All(Prop(3), actors), place.Second, V("2"), middle: Prop(5)));
    }

    /// <summary>The plugin's own value, with a partial copy before it that has no such subrecord.</summary>
    [Fact]
    public void A_partial_copy_in_the_middle_without_the_subrecord_does_not_matter()
    {
        byte[] name = Sub("FULL", Encoding.ASCII.GetBytes("x\0")), full = Min(1), last = Min(4);
        Is(SpecStatus.Matching, Answer("WRLD", full, last, "ObjectBoundsMin", "\"4, 0\"", middle: name));
        Is(SpecStatus.Different, Answer("WRLD", full, last, "ObjectBoundsMin", "\"1, 0\"", middle: name));
        Is(SpecStatus.Matching, Answer("WRLD", full, name, "ObjectBoundsMin", "\"1, 0\"", middle: name));
    }

    /// <summary>A worldspace's corner of its bounds; Mutagen gives 0 without one.</summary>
    static byte[] Min(float x) => Sub("NAM0", All(BitConverter.GetBytes(x), new byte[4]));

    /// <summary>A form of each type that has them in real plugins: a value it sets is its own, also a 0, and what it leaves out is the earlier
    /// copy's.</summary>
    [Fact]
    public void A_partial_form_of_a_cell_topic_location_quest_or_worldspace_is_compared()
    {
        byte[] Name(string n) => Sub("FULL", Encoding.ASCII.GetBytes(n + "\0"));
        foreach (var (sig, sub, field) in new[] { ("CELL", "XCLW", "WaterHeight"), ("DIAL", "PNAM", "Priority"), ("LCTN", "RNAM", "WorldLocationRadius"), ("QUST", "", ""), ("WRLD", "NAM0", "ObjectBoundsMin") })
        {
            byte[] V(float v) => sub == "" ? Sub("NAM3", Encoding.ASCII.GetBytes($"t{v}\0")) : sub == "NAM0" ? Min(v) : Sub(sub, BitConverter.GetBytes(v));
            string S(float v) => sub == "" ? $"\"t{v}\"" : sub == "NAM0" ? $"\"{v}, 0\"" : $"{v}";
            var f = sub == "" ? "Summary" : field;
            var full = All(Name("Old"), V(5));
            Is(SpecStatus.Matching, Answer(sig, full, V(0), f, S(0)));
            Is(SpecStatus.Different, Answer(sig, full, V(0), f, S(5)));
            Is(SpecStatus.Matching, Answer(sig, full, V(0), "Name", "\"Old\""));
            Is(SpecStatus.Matching, Answer(sig, full, Name("New"), "Name", "\"New\""));
            Is(SpecStatus.Different, Answer(sig, full, Name("New"), "Name", "\"Old\""));
            Is(SpecStatus.Matching, Answer(sig, full, Name("New"), f, S(5)));
        }
    }

    /// <summary>A worldspace's parent is made from two subrecords: each part is the newest copy's that has it, also when it is a 0.</summary>
    [Fact]
    public void Each_part_that_a_partial_form_leaves_out_is_the_nearest_copys()
    {
        byte[] World(byte n) => Sub("WNAM", Zeros(4, n, 9));
        byte[] Flags(byte n) => Sub("PNAM", new byte[] { n, 0 });
        var full = All(World(7), Flags(2));
        string two = ((WorldspaceParent.Flag)2).ToString(), four = ((WorldspaceParent.Flag)4).ToString();
        foreach (var (part, middle, world, flags) in new (byte[], byte[]?, string, string)[]
        {
            (World(8), null, "000908", two), (All(World(8), Flags(4)), null, "000908", four), (All(World(8), Flags(0)), null, "000908", "0"), (World(8), All(World(6), Flags(4)), "000908", four),
            (World(8), All(World(6), Flags(0)), "000908", "0"), (Sub("NAM4", new byte[4]), World(8), "000908", two), (Sub("NAM4", new byte[4]), All(World(8), Flags(4)), "000908", four),
        })
            foreach (var (field, right, wrong) in new[] { ("Parent.Worldspace", world, world == "000907" ? "000908" : "000907"), ("Parent.Flags", flags, flags == two ? four : two) })
                foreach (var v in new[] { right, wrong })
                {
                    var r = Answer("WRLD", full, part, field, v.Length == 6 ? $"\"{v}:PlBase.esm\"" : v == "0" ? "null" : $"\"{v}\"", middle: middle);
                    Assert.True(r.Status == (v == right ? SpecStatus.Matching : SpecStatus.Different), $"{Convert.ToHexString(part)}, middle {Convert.ToHexString(middle ?? [])}: {field} {v}: {r.Status}, has {string.Join(", ", r.Fields.Single().Actual ?? [])}");
                }
        // the reader passes over a PNAM without a WNAM
        foreach (var (part, middle, plugin) in new (byte[], byte[]?, string)[] { (Flags(4), null, "PlMod.esm"), (Flags(4), World(8), "PlMod.esm"), (World(8), Flags(4), "PlMid.esm"), (Sub("NAM4", new byte[4]), Flags(4), "PlMid.esm") })
            foreach (var (field, value) in new[] { ("Parent.Flags", $"\"{two}\""), ("Parent.Flags", $"\"{four}\""), ("Parent.Worldspace", "\"000907:PlBase.esm\"") })
            {
                var r = Answer("WRLD", full, part, field, value, middle: middle);
                Is(SpecStatus.NotChecked, r);
                Assert.Equal($"{plugin} has a partial form of this record that sets this field, but the library that reads plugins gives the field only when the form has WNAM too, and it has none: look at the record in xEdit", r.Fields.Single().Note);
            }
    }

    const string NotKnown = "the plugin has a partial form of it, and this record type isn't one that xEdit's definitions give partial forms to (cells, topics, locations, quests and worldspaces), " +
        "so spec-check doesn't judge which fields it holds: look at the record in xEdit";

    /// <summary>A partial form of any other type isn't compared, whatever it holds: xEdit's definitions have none, and no real plugin that we know.
    /// Three reviews in a row found one that read as matching the master's value while the form had its own. A full copy is compared.</summary>
    [Fact]
    public void A_partial_form_of_another_record_type_is_not_checked()
    {
        byte[] F(params float[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();
        byte[] Pack(float v) => Sub("OPDS", F(Enumerable.Repeat(v, 20).ToArray()));
        byte[] Text(string sub, string t) => Sub(sub, Encoding.ASCII.GetBytes(t + "\0"));
        byte[] Light(byte n) => Sub("FLLD", Zeros(4, n));
        byte[] name = Text("FULL", "x"), none = new byte[0];
        byte[] Skeleton(string t) => All(Sub("MNAM", none), Text("ANAM", t + "m"), Sub("FNAM", none), Text("ANAM", t + "f"));
        byte[] body = All(Sub("NAM1", none), Sub("MNAM", none), Sub("INDX", new byte[4]), Text("MODL", "bm"), Sub("FNAM", none), Sub("INDX", new byte[4]), Text("MODL", "bf"));
        byte[] Heads(byte n) => All(Sub("MNAM", none), Sub("INDX", new byte[4]), Sub("HEAD", Zeros(4, n, 9)), Sub("FNAM", none), Sub("INDX", new byte[4]), Sub("HEAD", Zeros(4, n, 9)));
        byte[] data = Sub("DATA", new byte[8]), two = Sub("DNAM", Zeros(17, 2, 7)), four = Sub("DNAM", Zeros(17, 4)), entry = Zeros(4, 7, 9);
        byte[] Speeds(string sub, byte b) => Sub(sub, Enumerable.Repeat(b, 32).ToArray());
        byte[] Npc(byte flags, byte level) => Sub("ACBS", Zeros(20, flags, 0, 0, 0, 0, 0, level));
        byte[] planet = All(Sub("GNAM", F(1)), Text("ANAM", "P"), Sub("GNAM", Zeros(12, 2)));
        // the type, the master's record, the field with its value there, and partial forms
        foreach (var (sig, full, field, value, parts) in new (string, byte[], string, string, byte[][])[]
        {
            ("MISC", name, "Name", "\"x\"", [none, Text("FULL", "y")]),
            ("AMMO", All(Text("MODL", "a"), Light(1), Sub("DNAM", new byte[24]), Light(2)), "LightLayer", "2", [All(Text("MODL", "b"), Light(3), Light(4)), All(Text("MODL", "b"), Light(3)), Light(4)]),
            ("PROJ", All(Sub("PROD", new byte[114]), Text("MODL", "a"), Light(1), Sub("DATA", new byte[4]), Light(2)), "FLLD", "\"02 00 00 00\"", [All(Sub("PROD", new byte[114]), Text("MODL", "b"), Light(3), Light(4))]),
            ("ARMA", All(Text("MOD2", "a"), Light(1), Text("MOD3", "b"), Light(2), Text("MOD4", "c"), Light(3), Text("MOD5", "d"), Light(4), Light(5), Light(6)), "ExtraLightLayers", "[5, 6]", [All(Light(7), Light(8)), All(Text("MOD2", "b"), Light(3), Light(4))]),
            ("RACE", All(Skeleton("s"), body, Sub("UNWP", new byte[4]), Sub("MNAM", none), Sub("FNAM", none), Sub("NTOP", new byte[4]), Heads(7)), "HeadPartsAndBoneModifiers[0].HeadParts[0].Part", "\"000907:PlBase.esm\"", [All(Skeleton("t"), body, Heads(8)), Skeleton("t")]),
            ("BOOK", All(data, two), "Flags", "\"0x2\"", [name, data, two, four, All(data, four)]),
            ("PKIN", All(Pack(1), Text("FLTR", "a"), Pack(2)), "ObjectPaletteDefaults.Density", "1", [Pack(3), All(Pack(3), Pack(4)), name]),
            ("PNDT", planet, "GalaxyData.StarId", "2", [Sub("GNAM", Zeros(12, 100)), All(Sub("GNAM", F(5)), Sub("GNAM", Zeros(12, 6)))]),
            ("NPC_", Npc(2, 5), "Level.Level", "5", [name, Npc(32, 8)]),
            ("OMOD", Sub("DATA", Mod("WeaponModification", 1)), "MaxRank", "1", [name, Sub("DATA", Mod("WeaponModification", 0))]),
            ("WTHR", All(Speeds("RNAM", 254), Speeds("QNAM", 254)), "Clouds[31].YSpeed", "0.1", [Speeds("QNAM", 0)]),
            ("IDLM", All(Sub("IDLC", Zeros(4, 1)), Sub("IDLA", entry)), "Animations", "[\"000907:PlBase.esm\"]", [Sub("IDLC", new byte[4]), Sub("IDLF", new byte[1])]),
            ("SMQN", All(Sub("QNAM", Zeros(4, 1)), Sub("NNAM", entry)), "Quests.Quest", "[\"000907:PlBase.esm\"]", [Sub("QNAM", new byte[4])]),
        })
        {
            foreach (var part in parts)
                foreach (var middle in new[] { null, name })
                    foreach (var v in new[] { value, "null" })
                    {
                        var r = Answer(sig, full, part, field, v, middle: middle);
                        Assert.Equal((sig, SpecStatus.NotChecked, NotKnown), (sig, r.Status, r.Note));
                        Assert.Empty(r.Fields);
                    }
            // the master itself, and a full copy
            foreach (var (alone, flags) in new[] { (true, 0), (false, 0) })
            {
                Is(SpecStatus.Matching, Answer(sig, full, full, field, value, alone, flags: flags));
                Is(SpecStatus.Different, Answer(sig, full, full, field, "null", alone, flags: flags));
            }
        }
        // a full copy that holds nothing has nothing: the master's value isn't taken
        Is(SpecStatus.Different, Answer("MISC", name, none, "Name", "\"x\"", flags: 0));
    }

    /// <summary>The report has the reason once, for the record, and not for each field.</summary>
    [Fact]
    public void The_reason_stands_once_for_a_record()
    {
        Report("MISC", (r, o) =>
        {
            Assert.Equal(2, r.ExitCode);
            Assert.Single(o, l => l.Contains(NotKnown));
            Assert.Contains(o, l => l.StartsWith("NOT CHECKED: MISC X_X [000900:PlBase.esm]", StringComparison.Ordinal));
        }, "\"Name\": \"x\", \"Value\": 3, \"EditorID\": \"X_X\"");
        Report("LCTN", (r, o) => { Assert.Equal(0, r.ExitCode); Assert.DoesNotContain(o, l => l.Contains(NotKnown)); }, "\"Name\": \"x\"");
    }

    const int Full = 0;
    static byte[] Zeros(int n, params byte[] first) => first.Concat(new byte[n - first.Length]).ToArray();
    static byte[] All(params byte[][] parts) => parts.SelectMany(x => x).ToArray();

    static SpecRecordRow Answer(string sig, byte[] full, byte[] part, string field, string value, bool alone = false, byte[]? middle = null, int flags = FieldCompare.PartialFormFlag) =>
        Run(sig, full, part, $"\"{field}\": {value}", alone, middle, flags).Records.Single();

    static void Report(string sig, Action<SpecCheckResult, List<string>> check, string fields)
    {
        var r = Run(sig, Sub("FULL", Encoding.ASCII.GetBytes("x\0")), Array.Empty<byte>(), fields);
        check(r, [.. SpecCheck.Lines(r, 20)]);
    }

    /// <summary>PlBase.esm has the record in full. PlMod.esm has a partial form of it (or by flags a full copy) with just these subrecords, and
    /// PlMid.esm one with middle.</summary>
    static SpecCheckResult Run(string sig, byte[] full, byte[] part, string fields, bool alone = false, byte[]? middle = null, int flags = FieldCompare.PartialFormFlag)
    {
        using var s = new Sandbox();
        byte[] Made(uint flags, byte[] body) { var r = Rec(sig, 0x900, body); BitConverter.GetBytes(flags).CopyTo(r, 8); return Wrap(sig, r); }
        byte[] master = Sub("MAST", Encoding.ASCII.GetBytes("PlBase.esm\0")), header = All(Header, master);
        BitConverter.GetBytes(18 + master.Length).CopyTo(header, 4);
        File.WriteAllBytes(Path.Combine(s.Dir, "PlBase.esm"), All(Header, Made(Full, All(Id, full))));
        File.WriteAllBytes(Path.Combine(s.Dir, "PlMod.esm"), All(header, Made((uint)flags, flags == Full ? All(Id, part) : part)));
        if (middle != null) File.WriteAllBytes(Path.Combine(s.Dir, "PlMid.esm"), All(header, Made((uint)FieldCompare.PartialFormFlag, middle)));
        var order = LoadOrderSetup.Build(s.Dir, new LoadOrderSetup.PluginOrder(middle == null ? ["PlBase.esm", "PlMod.esm"] : ["PlBase.esm", "PlMid.esm", "PlMod.esm"], [], "test", true), []);
        try
        {
            var spec = SpecCheck.Parse($$"""{ "records": [ { "record": "X_X", "fields": { {{fields}} } } ] }""", "spec", out var why);
            Assert.True(spec != null, why);
            return SpecCheck.Run(new SpecCheckSettings(order.Plugins, alone ? "PlBase.esm" : "PlMod.esm", spec!));
        }
        finally { foreach (var p in order.Plugins) p.Mod.Dispose(); }
    }

    static void Is(SpecStatus right, SpecRecordRow r) => Assert.True(r.Status == right, $"{r.Status} {r.Note} {string.Join(" ", r.Fields.Select(f => $"{f.Field}: {f.Note} {string.Join(", ", f.Actual ?? [])}"))}");

    /// <summary>An NPC's level is in ACBS, where Mutagen fails without one.</summary>
    [Fact]
    public void An_NPCs_level_without_its_subrecord_has_a_plain_reason()
    {
        byte[] name = Sub("FULL", Encoding.ASCII.GetBytes("x\0"));
        var r = Answer("NPC_", name, name, "Level.Level", "5", alone: true);
        Is(SpecStatus.NotChecked, r);
        Assert.Equal("this field is stored in ACBS, and the record in PlBase.esm has none", r.Fields.Single().Note);
    }

    /// <summary>A subrecord of over 65,535 bytes has its size in an XXXX in front of it: the ones behind it are still found.</summary>
    [Fact]
    public void A_subrecord_behind_a_very_long_one_is_found()
    {
        byte[] big = All(Sub("XXXX", BitConverter.GetBytes(70000)), Encoding.ASCII.GetBytes("FULL"), new byte[2], Enumerable.Repeat((byte)'x', 69999).Append((byte)0).ToArray());
        Is(SpecStatus.Matching, Answer("WRLD", Min(2), big, "ObjectBoundsMin", "\"2, 0\""));
        Is(SpecStatus.Matching, Answer("WRLD", Min(2), All(big, Min(0)), "ObjectBoundsMin", "\"0, 0\""));
        Is(SpecStatus.Different, Answer("WRLD", Min(2), All(big, Min(0)), "ObjectBoundsMin", "\"2, 0\""));
    }

    /// <summary>A form with a list's count and none of its entries: Mutagen doesn't read the count, so it isn't known what the form sets.</summary>
    [Fact]
    public void A_count_without_entries_is_not_checked()
    {
        const string right = "[\"000907:PlBase.esm\"]";
        var full = All(Sub("TIFC", Zeros(4, 1)), Sub("TIFL", Zeros(4, 7, 9)));
        Is(SpecStatus.Matching, Answer("DIAL", full, Sub("TNAM", new byte[4]), "TopicInfoList", right));
        foreach (var n in new byte[] { 0, 1 }) foreach (var value in new[] { "[]", "null", right }) Is(SpecStatus.NotChecked, Answer("DIAL", full, Sub("TIFC", Zeros(4, n)), "TopicInfoList", value));
        Assert.Equal("PlMod.esm has a partial form of this record, which has the list's count (TIFC) and none of its entries. The library that reads plugins doesn't read the count, so it isn't known whether the form empties the list: look at the record in xEdit",
            Answer("DIAL", full, Sub("TIFC", new byte[4]), "TopicInfoList", "[]").Fields.Single().Note);
        Is(SpecStatus.Matching, Answer("DIAL", full, All(Sub("TIFC", Zeros(4, 1)), Sub("TIFL", Zeros(4, 8, 9))), "TopicInfoList", "[\"000908:PlBase.esm\"]"));
    }
}
