// The reader of packed data and its writer (0.42.0), on blocks that the tests build byte by byte.
using Xunit;
using static SfModCheck.Tests.PackedBlock;

namespace SfModCheck.Tests;

public class ReflectionDataTests
{
    internal static byte[] Back(byte[] block)
    {
        var read = ReflectionData.TryParse(block)!;
        Assert.Null(read.Error);
        return ReflectionWriter.Write(block, read, read.Objects);
    }

    [Fact]
    public void A_block_written_back_unchanged_has_the_same_bytes()
    {
        foreach (var block in new[] { Everything(), Swap([]), Swap([0x01000801], ("a.mat", 0, "b.mat"), ("c.mat", 0x801, "d.mat")), Difference(0x801, 5, "Thin") })
        {
            Assert.Equal(block, Back(block));
            var (read, root) = PackedData.Read(block)!.Value;   // and in the form that edit changes
            Assert.Equal(block, ReflectionWriter.Write(block, read, [root]));
        }
        // an object that stores itself, in a difference block
        var b = new PackedBlock();
        uint curve = b.Name("Test::Curve");
        b.Class("Test::Holder", 0, ("Shape", curve, 40)).Class("Test::Curve", 4, ("Edge", Text, 1), ("Max", Float, 4));
        var diff = b.Chunk("DIFF", b.Name("Test::Holder"), (ushort)0, (ushort)0xFFFF).Chunk("USRD", curve, curve, (ushort)1, 2f, (ushort)0xFFFF, 0u).Done();
        Assert.Equal(diff, Back(diff));
    }

    [Fact]
    public void Each_field_that_Mutagen_keeps_packed_data_in_is_known()
    {
        var bytes = typeof(Mutagen.Bethesda.Starfield.IAtmosphereGetter).Assembly.GetTypes().Where(t => t.IsInterface && t.Name.EndsWith("Getter")).SelectMany(t => t.GetProperties());
        foreach (var name in new[] { "REFL", "ReflectionDiff", "PTCL", "PCCC", "XNSE" })
            Assert.True(bytes.Where(p => p.Name == name).ToList() is { Count: > 0 } its && its.All(p => PackedData.IsField(p.Name, p.PropertyType)), name);
        Assert.False(PackedData.IsField("REFL", typeof(string)));
    }

    /// <summary>A sound hook as the game stores it: its values one after another, each with its type, behind the fields that hold it.</summary>
    static byte[] Hooks(params object[] left)
    {
        var b = new PackedBlock();
        uint hook = b.Name("Test::Hook"), guid = b.Name("Test::Guid"), wrap = b.Name("Test::Wrap");
        b.Class("Test::Holder", 0, ("Any", Ref, 8), ("Rows", List, 16), ("ByName", Map, 32)).Class("Test::Wrap", 0, ("Hook", hook, 16)).Class("Test::Hook", 4, ("Guid", guid, 16)).Class("Test::Guid", 0, ("High", PackedBlock.UInt64, 8), ("Low", PackedBlock.UInt64, 8));
        b.Chunk("OBJT", b.Name("Test::Holder"), wrap).Chunk("USER", [hook, PackedBlock.UInt64, 1UL, PackedBlock.UInt64, 2UL, .. left, 0u])
            .Chunk("LIST", wrap, 1u).Chunk("USER", hook, PackedBlock.UInt64, 3UL, PackedBlock.UInt64, 4UL, 0u)
            .Chunk("MAPC", Text, wrap, 1u, "one").Chunk("USER", hook, PackedBlock.UInt64, 5UL, PackedBlock.UInt64, 6UL, 0u);
        return b.Done();
    }

    [Fact]
    public void An_object_that_stores_its_values_one_after_another_gets_its_fields_names()
    {
        var its = $"{PackedData.Open(this, Hooks())}";
        foreach (var part in new[] { "High=1, Low=2", "High=3, Low=4", "High=5, Low=6" }) Assert.Contains(part, its);
        Assert.Equal(Hooks(), ReflectionWriter.Write(Hooks(), PackedData.Read(Hooks())!.Value.Data, [PackedData.Read(Hooks())!.Value.Root]));
        // one with more values than fields has no names for them, so the block stays a line of bytes
        Assert.Null(ReflectionData.TryParse(Hooks(PackedBlock.UInt64, 9UL))!.Error);
        Assert.Null(PackedData.Read(Hooks(PackedBlock.UInt64, 9UL)));
        // links are numbers when the plugin's masters aren't known
        Assert.Contains("Owner=16779265", $"{PackedData.Open(this, Everything())}");
        // and one whose value has another type than its field
        var b = new PackedBlock();
        b.Class("Test::Hook", 4, ("Low", PackedBlock.UInt64, 8));
        var other = b.Chunk("OBJT", b.Name("Test::Hook")).Chunk("USER", b.Name("Test::Hook"), PackedBlock.UInt32, 9u, 0u).Done();
        Assert.Null(ReflectionData.TryParse(other)!.Error);
        Assert.Null(PackedData.Read(other));
    }

    [Fact]
    public void Every_kind_of_value_is_read()
    {
        var top = (ReflectionObject)ReflectionData.TryParse(Everything())!.Objects[0];
        Assert.Equal([(sbyte)-5, (byte)200, (short)-300, (ushort)60000, -70000, 4000000000u, -5000000000L, 18000000000000000000UL, true, 0.1f, 0.2, "A \"title\"\nin two lines", "Fast"],
            top.Members.Select(m => m.Value).OfType<ReflectionScalar>().Select(s => s.Value));
    }

    [Fact]
    public void An_entry_without_bytes_is_refused()
    {
        // 4,000,000,000 entries of a class without fields would fill the memory
        var b = new PackedBlock().Class("Test::Holder", 0, ("Rows", List, 16)).Class("Test::Empty", 0);
        var list = b.Chunk("OBJT", b.Name("Test::Holder")).Chunk("LIST", b.Name("Test::Empty"), 4000000000u).Done();
        Assert.Contains("an entry takes no bytes", ReflectionData.TryParse(list)!.Error);
        b = new PackedBlock().Class("Test::Holder", 0, ("Rows", Map, 16)).Class("Test::Empty", 0);
        var map = b.Chunk("OBJT", b.Name("Test::Holder")).Chunk("MAPC", b.Name("Test::Empty"), b.Name("Test::Empty"), 4000000000u).Done();
        Assert.Contains("an entry takes no bytes", ReflectionData.TryParse(map)!.Error);
    }

    [Fact]
    public void A_class_inside_itself_is_refused()
    {
        var b = new PackedBlock();
        b.Class("Test::Loop", 0, ("Again", b.Name("Test::Loop"), 8));
        Assert.Contains("levels deep", ReflectionData.TryParse(b.Chunk("OBJT", b.Name("Test::Loop")).Done())!.Error);
    }
}
