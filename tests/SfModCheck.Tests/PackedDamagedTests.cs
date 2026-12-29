// Damaged packed data (0.42.0): a block that can't be read to its last byte stays a line of bytes, in every command that reads it. The blocks are made up: no
// real plugin has one like them.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.PackedBlock;

namespace SfModCheck.Tests;

/// <summary>Base.esm with records that hold damaged blocks. Mod.esm has a copy of each with a good block.</summary>
public sealed class DamagedGame : Sandbox
{
    public static readonly Dictionary<string, byte[]> Blocks = new()
    {
        ["D_InItself"] = InItself(("Again", 8)),
        ["D_InItselfTwice"] = InItself(("Again", 8), ("Too", 8)),
        ["D_InItselfWithValues"] = InItself(values: 12000, ("Number", 1), ("Again", 8)),
        ["D_InItselfWithoutFields"] = Empties(20, stored: true),
        ["D_Empties"] = Empties(20),
        ["D_CutInLink"] = CutInLink(),
        ["D_LongName"] = LongNames(letters: 513, levels: 1, links: 1),
    };
    /// <summary>The start of a false last line, in the name of a part that isn't damaged otherwise.</summary>
    public const string False = "RESULT: a false line";
    readonly string data;

    static byte[] InItself(params (string Name, int Size)[] fields) => InItself(0, fields);

    /// <summary>A class that stores itself and has fields of its own type (those of size 8), with fewer values than that needs.</summary>
    static byte[] InItself(int values, params (string Name, int Size)[] fields)
    {
        var b = new PackedBlock();
        uint loop = b.Name("Test::Loop");
        return b.Class("Test::Loop", 4, [.. fields.Select(f => (f.Name, f.Size == 8 ? loop : PackedBlock.UInt8, f.Size))])
            .Chunk("OBJT", loop).Chunk("USER", [loop, .. Enumerable.Repeat<object[]>([PackedBlock.UInt8, (byte)1], values).SelectMany(v => v), 0u]).Done();
    }

    /// <summary>Classes with two fields of the next class each. The last one has none, so 2 to the power of `levels` values take no bytes at all.</summary>
    /// <param name="stored">the first class stores itself</param>
    static byte[] Empties(int levels, bool stored = false)
    {
        var b = new PackedBlock();
        for (int i = 0; i < levels; i++) b.Class($"Test::Level{i}", stored && i == 0 ? 4 : 0, ("One", b.Name($"Test::Level{i + 1}"), 8), ("Two", b.Name($"Test::Level{i + 1}"), 8));
        b.Class($"Test::Level{levels}", 0).Chunk("OBJT", b.Name("Test::Level0"));
        return (stored ? b.Chunk("USER", b.Name("Test::Level0"), 0u) : b).Done();
    }

    /// <summary>A block that ends behind the type of its link.</summary>
    static byte[] CutInLink()
    {
        var b = new PackedBlock();
        return b.Class("Test::Holder", 0, ("Owner", Ref, 8)).Chunk("OBJT", b.Name("Test::Holder"), PackedBlock.UInt32).Done();
    }

    /// <summary>Classes inside each other whose parts all have the same very long name, and a list of links in the last one.</summary>
    public static byte[] LongNames(int letters, int levels, int links)
    {
        var b = new PackedBlock();
        var name = new string('N', letters);
        for (int i = 1; i < levels; i++) b.Class($"Test::Level{i}", 0, (name, b.Name($"Test::Level{i + 1}"), 8));
        return b.Class($"Test::Level{levels}", 0, (name, List, 16)).Chunk("OBJT", b.Name("Test::Level1"))
            .Chunk("LIST", [Ref, (uint)links, .. Enumerable.Range(1, links).SelectMany(n => (object[])[PackedBlock.UInt32, (uint)n])]).Done();
    }

    /// <summary>A class whose fields' names all start inside one long string, each at another place.</summary>
    public static byte[] NamesInOne(int letters, int fields)
    {
        var b = new PackedBlock();
        uint text = b.Name(new string('N', letters)), holder = b.Name("Test::Holder");
        return b.Chunk("CLAS", [holder, 0u, (ushort)0, (ushort)fields, .. Enumerable.Range(1, fields).SelectMany(i => (object[])[text + (uint)i, PackedBlock.UInt8, (ushort)0, (ushort)1])])
            .Chunk("OBJT", [holder, .. Enumerable.Repeat<object>((byte)1, fields)]).Done();
    }

    /// <summary>Rows of one byte each, whose one part has a long name.</summary>
    public static byte[] RowsOfOneByte(int letters, int rows)
    {
        var b = new PackedBlock();
        var row = b.Name("Test::Row");
        return b.Class("Test::Holder", 0, ("Rows", List, 16)).Class("Test::Row", 0, (new string('N', letters), PackedBlock.UInt8, 1))
            .Chunk("OBJT", b.Name("Test::Holder")).Chunk("LIST", [row, (uint)rows, .. Enumerable.Repeat<object>((byte)1, rows)]).Done();
    }

    /// <summary>Rows of a class that stores itself and has many fields, without a value for any of them.</summary>
    public static byte[] RowsWithoutValues(int fields, int rows)
    {
        var b = new PackedBlock();
        var row = b.Name("Test::Row");
        b.Class("Test::Holder", 0, ("Rows", List, 16)).Class("Test::Row", 4, [.. Enumerable.Repeat(("Number", PackedBlock.UInt8, 1), fields)]).Chunk("OBJT", b.Name("Test::Holder")).Chunk("LIST", row, (uint)rows);
        for (int i = 0; i < rows; i++) b.Chunk("USER", row, 0u);
        return b.Done();
    }

    static byte[] Named(int number)
    {
        var b = new PackedBlock();
        return b.Class("Test::Holder", 0, ("Mode", PackedBlock.Int32, 4), ($"Bad\n{False}", b.Name("Test::Inside"), 4)).Class("Test::Inside", 0, ($"In\n{False}", PackedBlock.Int32, 4))
            .Chunk("OBJT", b.Name("Test::Holder"), 1, number).Done();
    }

    public DamagedGame()
    {
        data = Sub("Data");
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        foreach (var (id, block) in Blocks) b.VolumetricLightings.AddNew(id).REFL = block;
        b.VolumetricLightings.AddNew("D_Named").REFL = Named(1);
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, PackedGame.NoGap);
        using var game = new GameData(data);
        var cache = game.Open("Base.esm").ToImmutableLinkCache();
        var m = Plugin.New("Mod.esm", PluginStyle.Light, "test", "made-up mod");
        foreach (var key in b.VolumetricLightings.Select(v => v.FormKey).ToList())
        {
            var copy = (VolumetricLighting)cache.ResolveAllContexts<IVolumetricLighting, IVolumetricLightingGetter>(key).First().GetOrAddAsOverride(m);
            copy.REFL = copy.EditorID == "D_Named" ? Named(2) : Swap([]);
        }
        PluginWriter.Write(m, data, game, PackedGame.NoGap);
    }

    /// <summary>What find prints; the plugin's name says which copy is the winning one.</summary>
    public (int Code, string Out) Find(string plugin, params string[] args)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit(["find", .. args, "--data", data, "--plugin", Path.Combine(data, plugin), "--quiet"]);
        return (code, (stdout + stderr).ReplaceLineEndings("\n"));
    }
}

public class PackedDamagedTests(DamagedGame game) : IClassFixture<DamagedGame>
{
    public static TheoryData<string> Ids => [.. DamagedGame.Blocks.Keys];

    [Theory]
    [MemberData(nameof(Ids))]
    public void A_damaged_block_stays_a_line_of_bytes_in_every_command(string id)
    {
        var block = DamagedGame.Blocks[id];
        var hex = string.Join(" ", block.Take(64).Select(x => x.ToString("X2")));
        var (code, o) = game.Find("Base.esm", id, "--full");
        Assert.True(code == 0, o);
        Assert.Contains($"    REFL: ({block.Length} bytes) {hex}", o);

        (code, o) = game.Find("Base.esm", "--type", "VOLI", "--where", $"EditorID = {id}", "--fields", "EditorID,REFL");
        Assert.True(code == 0, o);
        Assert.Contains($"  REFL: ({block.Length} bytes) ", o);
        // none of its parts can be found
        (code, o) = game.Find("Base.esm", "--type", "VOLI", "--editorid-match", id, "--where", "REFL.Mode exists");
        Assert.True(code == 1, o);
        Assert.Contains("RESULT: ", o);

        (code, o) = game.Find("Mod.esm", id, "--versions");
        Assert.True(code == 0, o);
        Assert.Contains("REFL: changed: [66; 69; 84; 72; ", o);

        var edit = ReflectionEdit.Apply(block, [("Owner", null, null, null)], ReflectionWish.Set, "1", _ => null, n => $"{n}");
        Assert.Null(edit.Block);
        Assert.Contains("can't read the block to its last byte", edit.Refusal);
    }

    [Theory]
    [InlineData("names many levels deep", true)]
    [InlineData("names inside one long string", false)]
    [InlineData("many rows with one long name", false)]
    [InlineData("rows without their values", false)]
    public void A_block_takes_no_more_memory_than_its_size_explains(string shape, bool whole)
    {
        var block = shape switch
        {
            "names many levels deep" => DamagedGame.LongNames(letters: 512, levels: 60, links: 2000),
            "names inside one long string" => DamagedGame.NamesInOne(letters: 40000, fields: 5000),
            "many rows with one long name" => DamagedGame.RowsOfOneByte(letters: 30000, rows: 30000),
            _ => DamagedGame.RowsWithoutValues(fields: 2000, rows: 1000),
        };
        PackedData.Read(block);   // what the first call alone needs isn't counted
        var before = GC.GetAllocatedBytesForCurrentThread();
        var read = PackedData.Read(block);
        var used = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(used < 50 * block.Length, $"{shape}: {used:N0} bytes for a block of {block.Length:N0}");
        Assert.Equal(whole, read != null);
    }

    [Fact]
    public void The_name_of_a_part_stays_in_its_line()
    {
        foreach (var args in new[] { new[] { "D_Named", "--full" }, ["D_Named", "--versions"], ["--type", "VOLI", "--where", "REFL.Mode = 1", "--fields", "REFL"], ["--type", "VOLI", "--where", "REFL.Mode = 1", "--fields", "REFL", "--tsv"],
                     ["--type", "VOLI", "--editorid-match", "D_Named", "--where", "REFL.None = 1"], ["--type", "VOLI", "--editorid-match", "D_Named", "--fields", "REFL.None"] })
        {
            var o = game.Find("Mod.esm", args).Out;
            Assert.Contains($"\\n{DamagedGame.False}", o);
            Assert.DoesNotContain($"\n{DamagedGame.False}", o);
        }
    }
}
