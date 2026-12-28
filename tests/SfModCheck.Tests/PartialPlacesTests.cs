// sf-mod-check spec-check: which subrecords a field is read from, asked of Mutagen's reader itself. PartialForm.Places says it by hand for some
// fields; here the parts of a group are held against that table. No game data.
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
                    Assert.Equal($"the library that reads plugins has more than one field stored under the name PRPS in this record type, and it can't be trusted to tell which one the partial form in {plugin} sets: look at the record in the Creation Kit", r.Fields.Single().Note);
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
                Assert.Equal($"{plugin} has a partial form of this record that sets this field, but the library that reads plugins gives the field only when the form has WNAM too, and it has none: look at the record in the Creation Kit", r.Fields.Single().Note);
            }
    }

    const string NotKnown = "the plugin has a partial form of it, and this record type isn't one of those known to have partial forms (cells, topics, locations, quests and worldspaces), " +
        "so spec-check doesn't judge which fields it holds: look at the record in the Creation Kit";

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
        Assert.Equal("PlMod.esm has a partial form of this record, which has the list's count (TIFC) and none of its entries. The library that reads plugins doesn't read the count, so it isn't known whether the form empties the list: look at the record in the Creation Kit",
            Answer("DIAL", full, Sub("TIFC", new byte[4]), "TopicInfoList", "[]").Fields.Single().Note);
        Is(SpecStatus.Matching, Answer("DIAL", full, All(Sub("TIFC", Zeros(4, 1)), Sub("TIFL", Zeros(4, 8, 9))), "TopicInfoList", "[\"000908:PlBase.esm\"]"));
    }
}
