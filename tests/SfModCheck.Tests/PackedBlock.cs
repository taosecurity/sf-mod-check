// Builds blocks of packed data for the tests, byte by byte and without the program's own writer. The names are made up.
using System.Text;

namespace SfModCheck.Tests;

public sealed class PackedBlock
{
    public const uint None = 0xFFFFFF01, Text = 0xFFFFFF02, List = 0xFFFFFF03, Map = 0xFFFFFF04, Ref = 0xFFFFFF05, Int8 = 0xFFFFFF08, UInt8 = 0xFFFFFF09, Int16 = 0xFFFFFF0A,
        UInt16 = 0xFFFFFF0B, Int32 = 0xFFFFFF0C, UInt32 = 0xFFFFFF0D, Int64 = 0xFFFFFF0E, UInt64 = 0xFFFFFF0F, Bool = 0xFFFFFF10, Float = 0xFFFFFF11, Double = 0xFFFFFF12;

    readonly List<(string Name, uint At)> names = [];
    readonly MemoryStream strings = new();
    readonly List<(string Sig, byte[] Data)> classes = [], objects = [];

    public uint Name(string name)
    {
        if (names.Find(n => n.Name == name) is { Name: not null } known) return known.At;
        names.Add((name, (uint)strings.Length));
        strings.Write(Encoding.Latin1.GetBytes(name + "\0"));
        return names[^1].At;
    }

    /// <summary>A class. flags: 4 for one that stores itself. A field's size: 8 for a text, 1 to 4 for a named value.</summary>
    public PackedBlock Class(string name, int flags, params (string Name, uint Type, int Size)[] fields)
    {
        var parts = new List<object> { Name(name), 0u, (ushort)flags, (ushort)fields.Length };
        foreach (var f in fields) parts.AddRange([Name(f.Name), f.Type, (ushort)0, (ushort)f.Size]);
        classes.Add(("CLAS", Bytes([.. parts])));
        return this;
    }

    public PackedBlock Chunk(string sig, params object[] values)
    {
        objects.Add((sig, Bytes(values)));
        return this;
    }

    /// <summary>A text gets its length in front and a 0 at its end; every other value stands as it is.</summary>
    public static byte[] Bytes(params object[] values) => [.. values.SelectMany(v => v switch
    {
        string s => [.. BitConverter.GetBytes((ushort)(s.Length + 1)), .. Encoding.Latin1.GetBytes(s + "\0")],
        bool b => [b ? (byte)1 : (byte)0],
        byte b => [b],
        sbyte b => [(byte)b],
        short n => BitConverter.GetBytes(n),
        ushort n => BitConverter.GetBytes(n),
        int n => BitConverter.GetBytes(n),
        uint n => BitConverter.GetBytes(n),
        long n => BitConverter.GetBytes(n),
        ulong n => BitConverter.GetBytes(n),
        float n => BitConverter.GetBytes(n),
        double n => BitConverter.GetBytes(n),
        _ => throw new ArgumentException(v.GetType().Name),
    })];

    public byte[] Done()
    {
        List<(string Sig, byte[] Data)> chunks = [("BETH", Bytes(4u, (uint)(3 + classes.Count + objects.Count))), ("STRT", strings.ToArray()), ("TYPE", Bytes((uint)classes.Count)), .. classes, .. objects];
        return [.. chunks.SelectMany(c => (byte[])[.. Encoding.ASCII.GetBytes(c.Sig), .. BitConverter.GetBytes(c.Data.Length), .. c.Data])];
    }

    /// <summary>A material swap in the layout of the game's: two texts, a link and an empty list in each entry. Without entries it has no class for one.</summary>
    public static byte[] Swap(uint[] keywords, params (string Key, uint Form, string Path)[] entries)
    {
        var b = new PackedBlock();
        b.Class("Test::Swap", 0, ("Keywords", List, 16), ("Entries", List, 16), ("SwapsCollection", List, 16));
        if (entries.Length > 0)
            b.Class("Test::Snapshot", 0, ("Entries", List, 400))
             .Class("Test::Swap::Entry", 0, ("Key", Text, 8), ("KeyMaterialPathForm", Ref, 8), ("OverrideMaterialPath", Text, 8), ("Properties", b.Name("Test::Snapshot"), 408));
        b.Chunk("OBJT", b.Name("Test::Swap"));
        b.Chunk("LIST", [keywords.Length > 0 ? Ref : None, (uint)keywords.Length, .. keywords.SelectMany(k => (object[])[UInt32, k])]);
        b.Chunk("LIST", [entries.Length > 0 ? b.Name("Test::Swap::Entry") : None, (uint)entries.Length, .. entries.SelectMany(e => (object[])[e.Key, UInt32, e.Form, e.Path])]);
        foreach (var _ in entries) b.Chunk("LIST", None, 0u);
        return b.Chunk("LIST", None, 0u).Done();
    }

    /// <summary>A link that is stored as a plain number: only this field of the game is one (ReflectionData.PlainFormIdFields).</summary>
    public static byte[] PlainLink(uint form)
    {
        var b = new PackedBlock();
        return b.Class("NavMeshSplineExtraData::ChunkDataRef", 0, ("RefID", UInt32, 4), ("Count", UInt32, 4)).Chunk("OBJT", b.Name("NavMeshSplineExtraData::ChunkDataRef"), form, 7u).Done();
    }

    /// <summary>A plain number, and a link that is stored as one; without a weight a difference block that holds nothing.</summary>
    public static byte[] Counted(uint? weight = null, uint form = 0)
    {
        var b = new PackedBlock();
        var link = b.Name("NavMeshSplineExtraData::ChunkDataRef");
        b.Class("Test::Counted", 0, ("Weight", UInt32, 4), ("Ref", link, 8)).Class("NavMeshSplineExtraData::ChunkDataRef", 0, ("RefID", UInt32, 4), ("Count", UInt32, 4));
        return (weight is { } n ? b.Chunk("OBJT", b.Name("Test::Counted"), n, form, 7u) : b.Chunk("DIFF", b.Name("Test::Counted"), (ushort)0xFFFF)).Done();
    }

    /// <summary>Rows with a link that is stored as a plain number.</summary>
    public static byte[] PlainLinks(params (uint Form, uint Count)[] rows)
    {
        var b = new PackedBlock();
        var link = b.Name("NavMeshSplineExtraData::ChunkDataRef");
        b.Class("Test::Spline", 0, ("References", List, 16)).Class("NavMeshSplineExtraData::ChunkDataRef", 0, ("RefID", UInt32, 4), ("Count", UInt32, 4));
        return b.Chunk("OBJT", b.Name("Test::Spline")).Chunk("LIST", [link, (uint)rows.Length, .. rows.SelectMany(r => (object[])[r.Form, r.Count])]).Done();
    }

    /// <summary>A block with one of everything: each kind of number, a map, an object that stores itself, pointers to a group, to nothing and to a named value.</summary>
    /// <param name="more">the number in the one row of the last list; without it the list is empty, and the classes stand in another order</param>
    public static byte[] Everything(int? more = null)
    {
        var b = new PackedBlock();
        if (more != null) b.Class("Test::More", 0, ("Number", Int32, 4));
        uint point = b.Name("Test::Point"), curve = b.Name("Test::Curve");
        b.Class("Test::Everything", 0, ("Small", Int8, 1), ("Byte", UInt8, 1), ("Short", Int16, 2), ("Word", UInt16, 2), ("Int", Int32, 4), ("Count", UInt32, 4), ("Long", Int64, 8), ("Huge", UInt64, 8),
                ("Yes", Bool, 1), ("Float", Float, 4), ("Double", Double, 8), ("Title", Text, 8), ("Mode", Text, 1), ("Shape", curve, 40), ("Points", List, 16), ("ByName", Map, 32), ("Any", Ref, 8), ("Nothing", Ref, 8), ("Owner", Ref, 8),
                ("Sound", b.Name("Test::Hook"), 48), ("More", List, 16))
            .Class("Test::Hook", 4, ("Start", b.Name("Test::Guid"), 16), ("Stop", b.Name("Test::Guid"), 16), ("pForm", Ref, 8))
            .Class("Test::Guid", 0, ("High", UInt64, 8), ("Low", UInt64, 8))
            .Class("Test::Point", 8, ("x", Float, 4), ("y", Float, 4))
            .Class("Test::Curve", 4, ("Edge", Text, 1), ("Controls", List, 16));
        b.Chunk("OBJT", b.Name("Test::Everything"), (sbyte)-5, (byte)200, (short)-300, (ushort)60000, -70000, 4000000000u, -5000000000L, 18000000000000000000UL, true, 0.1f, 0.2, "A \"title\"\nin two lines", "Fast",
                point, 5f, 6f, None, UInt32, 0x01000801u)
            .Chunk("USER", curve, curve, "Clamp", 1u)
            .Chunk("LIST", point, 2u, 1f, 2f, 3f, 4f)
            .Chunk("LIST", Ref, 2u, point, 1.5f, 2.5f, curve)
            .Chunk("USER", curve, curve, "Wrap", 1u)
            .Chunk("LIST", None, 0u)
            .Chunk("MAPC", Text, point, 2u, "one", 1f, 1f, "two", 2f, 2f)
            .Chunk("USER", b.Name("Test::Hook"), UInt64, 1UL, UInt64, 2UL, UInt64, 3UL, UInt64, 4UL, UInt32, 0u, 0u);   // a sound hook: its values one after another, each with its type
        return (more is { } n ? b.Chunk("LIST", b.Name("Test::More"), 1u, n) : b.Chunk("LIST", None, 0u)).Done();
    }

    /// <summary>A list whose rows hold a text, a group, a group that stores itself and one that stores its values one after another.</summary>
    /// <param name="diff">whether it is a difference block, where each part has its number and each group an end mark, also in a row</param>
    /// <param name="classes">false for a block that knows only the list; it has no rows then</param>
    /// <param name="cut">true for rows without their last part, which only a difference block can store</param>
    /// <param name="rows">the number in every part of each row; 0 for an empty row</param>
    public static byte[] Rows(bool diff, int[] rows, bool classes = true, bool cut = false)
    {
        var b = new PackedBlock();
        uint holder = b.Name("Test::Holder"), row = b.Name("Test::Row"), point = b.Name("Test::RowPoint"), own = b.Name("Test::RowOwn"), hook = b.Name("Test::RowHook");
        if (!classes) (b, holder) = (new PackedBlock(), 0);
        b.Class("Test::Holder", 0, ("Rows", List, 16));
        if (classes)
            b.Class("Test::Row", 0, ("Name", Text, 8), ("Own", own, 8), ("Sound", hook, 16), ("Place", point, 4)).Class("Test::RowPoint", 0, ("x", Float, 4)).Class("Test::RowOwn", 4, ("Low", UInt64, 8)).Class("Test::RowHook", 4, ("High", UInt64, 8), ("Low", UInt64, 8));
        object[] at(int i) => diff ? [(ushort)i] : [];
        object[] end = diff ? [(ushort)0xFFFF] : [];
        b.Chunk(diff ? "DIFF" : "OBJT", [holder, .. at(0), .. end]);
        b.Chunk("LIST", [rows.Length > 0 ? row : None, (uint)rows.Length, .. rows.SelectMany(n => (object[])[.. at(0), n == 0 ? "" : $"{n}", .. at(1), .. at(2), .. cut ? [] : (object[])[.. at(3), .. at(0), (float)n, .. end], .. end])]);
        foreach (var n in rows)
            b.Chunk(diff ? "USRD" : "USER", [own, own, .. at(0), (ulong)n, .. end, 0u]).Chunk(diff ? "USRD" : "USER", hook, UInt64, (ulong)n, UInt64, (ulong)n, 0u);
        return b.Done();
    }

    static PackedBlock Atmosphere()
    {
        var b = new PackedBlock();
        return b.Class("Test::Atmosphere", 0, ("Settings", b.Name("Test::Settings"), 100))
            .Class("Test::Settings", 0, ("pParent", Ref, 8), ("Height", Float, 4), ("Width", Float, 4), ("Misc", b.Name("Test::Misc"), 60))
            .Class("Test::Misc", 0, ("Type", Text, 1), ("Resources", List, 16), ("Day", Ref, 8), ("Night", Ref, 8));
    }

    /// <summary>A whole block in the layout of an atmosphere's.</summary>
    public static byte[] Whole(float height, float width, string type, uint day)
    {
        var b = Atmosphere();
        return b.Chunk("OBJT", b.Name("Test::Atmosphere"), UInt32, 0u, height, width, type, UInt32, day, UInt32, 0u).Chunk("LIST", None, 0u).Done();
    }

    /// <summary>A difference block in that layout: only the parts that differ, each with its number.</summary>
    /// <param name="part">the part that has the number: 1 for Height, 2 for Width</param>
    public static byte[] Difference(uint parent, float height, string type, int part = 1)
    {
        var b = Atmosphere();
        static ushort at(int i) => (ushort)i;
        ushort end = 0xFFFF;
        return b.Chunk("DIFF", b.Name("Test::Atmosphere"), at(0), at(0), UInt32, parent, at(part), height, at(3), at(0), type, at(1), end, end, end)
            .Chunk("LIST", None, 0u).Done();
    }
}
