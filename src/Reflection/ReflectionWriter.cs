// Writes packed data back (0.42.0): the values of a block that ReflectionData has read, some of them changed, as the bytes the game stores. The names and the
// classes at the start of the block stay as they are: a change that needs another class is made in a block that has it (ReflectionEdit's Adopt).
using System.Buffers.Binary;
using System.Text;

namespace SfModCheck;

internal static class ReflectionWriter
{
    sealed record Chunk(string Signature, MemoryStream Data);

    /// <summary>The block with these objects in place of its own.</summary>
    public static byte[] Write(byte[] block, ReflectionData read, IReadOnlyList<ReflectionValue> objects)
    {
        var chunks = new List<Chunk>();
        foreach (var o in objects)
        {
            var c = New(chunks, IsDiff(o) ? "DIFF" : "OBJT");
            U32(c, o.TypeId);
            Value(chunks, c, o);
        }
        var before = read.Chunks[3 + read.Classes.Count - 1];   // BETH, STRT, TYPE and a CLAS for each class
        var result = new MemoryStream();
        result.Write(block.AsSpan(0, before.DataPosition + before.DataLength));
        foreach (var c in chunks)
        {
            result.Write(Encoding.ASCII.GetBytes(c.Signature));
            U32(result, (uint)c.Data.Length);
            c.Data.WriteTo(result);
        }
        var bytes = result.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)(3 + read.Classes.Count + chunks.Count));
        return bytes;
    }

    /// <summary>Whether a block's object is a difference: it holds only the parts that its parent has otherwise.</summary>
    static bool IsDiff(ReflectionValue v) => v is ReflectionObject { IsDiff: true };

    static MemoryStream New(List<Chunk> chunks, string signature)
    {
        var c = new Chunk(signature, new());
        chunks.Add(c);
        return c.Data;
    }

    static void U32(Stream to, uint n) => to.Write(BitConverter.GetBytes(n));
    static void U16(Stream to, int n) => to.Write(BitConverter.GetBytes((ushort)n));

    /// <summary>One value into c. A list, a map and an object that stores itself get a chunk of their own, behind the last one so far.</summary>
    static void Value(List<Chunk> chunks, MemoryStream c, ReflectionValue v)
    {
        switch (v)
        {
            case ReflectionScalar s: Scalar(c, s.Value); break;
            case ReflectionRef r:
                U32(c, r.TargetTypeId);
                if (r.Target != null) Value(chunks, c, r.Target);
                break;
            case ReflectionObject o:
                foreach (var m in o.Members)
                {
                    if (o.IsDiff) U16(c, m.FieldIndex);
                    Value(chunks, c, m.Value);
                }
                if (o.IsDiff) U16(c, 0xFFFF);
                break;
            case ReflectionList l:
                var list = New(chunks, "LIST");
                U32(list, l.ItemTypeId);
                U32(list, (uint)l.Items.Count);
                foreach (var i in l.Items) Value(chunks, list, i);
                break;
            case ReflectionMap m:
                var map = New(chunks, "MAPC");
                U32(map, m.KeyTypeId);
                U32(map, m.ValueTypeId);
                U32(map, (uint)m.Pairs.Count);
                foreach (var (key, value) in m.Pairs)
                {
                    Value(chunks, map, key);
                    Value(chunks, map, value);
                }
                break;
            case ReflectionUser u:
                var user = New(chunks, u.IsDiff ? "USRD" : "USER");
                int first = chunks.Count;
                U32(user, u.TypeId);
                foreach (var x in u.Values)
                {
                    if (x is ReflectionObject { Position: PackedData.Spread } spread) Each(spread);
                    else
                    {
                        U32(user, x.TypeId);
                        Value(chunks, user, x);
                    }
                }
                U32(user, (uint)(chunks.Count - first));
                break;

                void Each(ReflectionValue x)
                {
                    if (x is ReflectionObject o) foreach (var m in o.Members) Each(m.Value);
                    else if (x is ReflectionScalar) { U32(user, x.TypeId); Value(chunks, user, x); }
                    else Value(chunks, user, x);   // a pointer has its type in front as it is
                }
        }
    }

    static void Scalar(MemoryStream c, object value)
    {
        switch (value)
        {
            case string s:   // its length, with the 0 at its end
                U16(c, s.Length + 1);
                c.Write(Encoding.Latin1.GetBytes(s + "\0"));
                break;
            case bool b: c.WriteByte(b ? (byte)1 : (byte)0); break;
            case sbyte n: c.WriteByte((byte)n); break;
            case byte n: c.WriteByte(n); break;
            case short n: c.Write(BitConverter.GetBytes(n)); break;
            case ushort n: c.Write(BitConverter.GetBytes(n)); break;
            case int n: c.Write(BitConverter.GetBytes(n)); break;
            case uint n: c.Write(BitConverter.GetBytes(n)); break;
            case long n: c.Write(BitConverter.GetBytes(n)); break;
            case ulong n: c.Write(BitConverter.GetBytes(n)); break;
            case float n: c.Write(BitConverter.GetBytes(n)); break;
            case double n: c.Write(BitConverter.GetBytes(n)); break;
        }
    }
}
