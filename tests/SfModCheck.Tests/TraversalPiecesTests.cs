// 0.38.1: long traversal fields (XTV2), which LinkPlaces gives to BuildKit's RecordCopy in pieces (TraversalPieces). The plugins are made up.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using static SfModCheck.Tests.CopyCommandTests;

namespace SfModCheck.Tests;

public class TraversalPiecesTests
{
    /// <summary>A traversal field of about this many bytes, and where its links are: every third entry has one, to the plugin's own records and to
    /// those of its first master.</summary>
    /// <param name="own">the number of the plugin's own record 0</param>
    /// <param name="alike">whether other numbers in it are the same as one of the links, also across the border of two entries</param>
    static (byte[] Data, List<int> Links) Field(int size, uint own, bool alike)
    {
        var (made, links) = (new List<byte>(), new List<int>());
        for (int i = 0; made.Count < size; i++)
        {
            bool link = i % 3 == 0;
            byte[] entry = [.. Id((uint)i + 0x5000), .. Enumerable.Range(0, 9).SelectMany(n => BitConverter.GetBytes(n + i / 8f)), .. Id(link ? 0u : 4), .. new byte[link ? 12 : 8]];
            var number = Id((i % 2 == 0 ? own : 0) | (0x801 + (uint)(i % 5 / 2)));
            if (link)
            {
                links.Add(made.Count + 44);
                number.CopyTo(entry, 44);
            }
            if (alike)
            {
                if (i % 4 == 1) number.CopyTo(entry, 8 + i % 7);
                int before = 1 + i % 3;   // of the four bytes, those at the end of the entry before
                if (i > 0) for (int b = 0; b < 4; b++) if (b < before) made[^(before - b)] = number[b]; else entry[b - before] = number[b];
            }
            made.AddRange(entry);
        }
        return ([.. made], links);
    }

    /// <summary>Mod.esm with a cell and a placed object of its own that have such a field.</summary>
    static string Make(Game game, PluginStyle style, int size, bool alike)
    {
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(4);
            var cell = new Cell(b.Mod) { EditorID = "M_Cell", Flags = Cell.Flag.IsInteriorCell };
            cell.Temporary.Add(new PlacedObject(b.Mod) { EditorID = "M_Ref", Scale = 1 });
            b.Mod.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
        }, null, ("M_Cell", "XTV2", own => Field(size, own, alike).Data), ("M_Ref", "XTV2", own => Field(size, own, alike).Data));
        return Path.Combine(game.Data, "Mod.esm");
    }

    static Game WithMaster()
    {
        var game = new Game();
        game.Mod("Full2.esm", PluginStyle.Full, b => b.Fill(4));
        return game;
    }

    /// <summary>The fields of the two records as RecordCopy writes them with another master in front.</summary>
    static List<List<(string Sig, byte[] Data)>> Copied(Game game, string path)
    {
        ModKey[] masters = [ModKey.FromFileName("Full2.esm"), ModKey.FromFileName("Base.esm"), ModKey.FromFileName("Mod.esm")];
        using var set = new GameData(game.Data, [Path.GetDirectoryName(path)!]);
        foreach (var m in masters) set.Open(m.FileName);
        using var from = set.OpenPlugin(path);
        var keys = from.EnumerateMajorRecords().Where(r => r.EditorID is "M_Cell" or "M_Ref").ToDictionary(r => r.EditorID!, r => r.FormKey);
        var mod = Plugin.New("Out.esm", PluginStyle.Full, "test", "");
        RecordCopy.Override(mod, set, path, [new(keys["M_Cell"], "CELL", "M_Cell"), new(keys["M_Ref"], "REFR", "M_Ref", keys["M_Cell"])], masters);
        var folder = game.Sub("out");
        PluginWriter.Write(mod, folder, set, new WriteOptions { Masters = masters, GapCheck = false });
        var file = Path.Combine(folder, "Out.esm");
        return [Record(file, "M_Cell").Subrecords(), Record(file, "M_Ref").Subrecords()];
    }

    /// <summary>What RecordCopy writes for the pieces, put together, is what it writes for the whole field: links and numbers that are the same as one.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, true)]
    [InlineData(PluginStyle.Medium, true)]
    [InlineData(PluginStyle.Light, true)]
    [InlineData(PluginStyle.Full, false)]
    public void The_pieces_say_what_the_whole_field_says(PluginStyle style, bool alike)
    {
        using var game = WithMaster();
        var path = Make(game, style, 20_000, alike);
        List<BuildKit.RawRecord> stored = [Record(path, "M_Cell"), Record(path, "M_Ref")];
        var whole = Copied(game, path);

        var raw = RawPlugin.Read(path);
        raw.Splice(stored.ToDictionary(r => r.FormId, r => r.WithSubrecords(TraversalPieces.Split(r.Type, r.Subrecords()))));
        var cut = Path.Combine(game.Sub("cut"), "Mod.esm");
        raw.Write(cut);
        Assert.InRange(Record(cut, "M_Cell").Subrecords().Count(s => s.Sig == "XTV2"), 9, 12);
        var pieces = Copied(game, cut);

        foreach (var (r, a, b) in stored.Zip(whole, pieces))
        {
            var its = r.Subrecords();
            var joined = TraversalPieces.Join(r.Type, its, b);
            Assert.Equal(a.Select(f => (f.Sig, Convert.ToHexString(f.Data))), joined.Select(f => (f.Sig, Convert.ToHexString(f.Data))));
            Assert.NotEqual(its.Single(f => f.Sig == "XTV2").Data, joined.Single(f => f.Sig == "XTV2").Data);
        }
    }

    static Dictionary<string, (LinkPlaces.Stored Stored, LinkPlaces.Found Found)> Find(Game game, string path, string work)
    {
        var source = LinkPlaces.Open(path, [game.Data]);
        var keys = new[] { "M_Cell", "M_Ref" }.ToDictionary(e => e, e => source.Decode(Record(path, e).FormId) is var d ? new FormKey(ModKey.FromFileName(d.File), d.Local) : default);
        source.Load([.. keys.Values]);
        var found = LinkPlaces.Find(source, [game.Data], work, "test");
        return keys.ToDictionary(k => k.Key, k => (source.Records[k.Value], found[k.Value]));
    }

    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Every_link_of_a_long_field_is_found_and_nothing_else(PluginStyle style)
    {
        using var game = WithMaster();
        var path = Make(game, style, 100_000, alike: false);
        var places = Field(100_000, 0, false).Links;
        foreach (var (record, (stored, found)) in Find(game, path, game.Sub("work")))
        {
            Assert.Empty(found.Unplaced);
            var its = found.Links.Where(p => p.Field >= 0 && stored.Fields[p.Field].Sig == "XTV2").OrderBy(p => p.At).ToList();
            Assert.Equal(places, its.Select(p => p.At));
            Assert.Equal(["Base.esm 000801", "Base.esm 000802", "Base.esm 000803", "Mod.esm 000801", "Mod.esm 000802", "Mod.esm 000803"], its.Select(p => $"{p.File} {p.Local:X6}").Distinct().Order());
        }
    }

    /// <summary>RecordCopy reads a traversal field from its front for each of its bytes, so its work is the square of the field's length. Counted, not timed:
    /// eight times the length has to be about eight times the work, not 64 times.</summary>
    [Fact]
    public void The_work_grows_in_a_straight_line()
    {
        double Work(int size)
        {
            using var game = WithMaster();
            var work = game.Sub("work");
            Find(game, Make(game, PluginStyle.Full, size, alike: false), work);
            // the plugins that Mutagen and RecordCopy wrote; Mutagen's has the whole fields
            var written = Directory.GetFiles(work, "sfmodcheck-links.esm", SearchOption.AllDirectories)
                .Select(f => Records(f).SelectMany(r => r.Subrecords()).Where(s => s.Sig == "XTV2").Sum(s => (double)s.Data.Length * s.Data.Length)).Where(n => n > 0).ToList();
            Assert.Equal(2, written.Count);
            return written.Min();
        }
        Assert.InRange(Work(800_000) / Work(100_000), 7, 9);
    }
}
