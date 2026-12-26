// find never cuts a list or a value without saying so, and --max 0 shows all of it (0.37.1). Each test fails on 0.37.0.
using BuildKit;
using Mutagen.Bethesda;
using Xunit;

namespace SfModCheck.Tests;

public class FindCutShortTests
{
    [Fact]
    public void A_number_above_0_still_needs_a_list()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var mod = Plugin.New("CutMod.esm", PluginStyle.Light, "test", "made-up mod");
        mod.FormLists.AddNew("CUT_List");
        using (var g = new GameData(data)) PluginWriter.Write(mod, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        var (code, _, stderr) = ExeTests.RunSplit(["find", "CUT_List", "--max", "5", "--plugin", Path.Combine(data, "CutMod.esm")]);
        Assert.Equal(2, code);
        Assert.Contains("For one record, --max 0 lifts the limits on its lists and values.", stderr);
    }

    /// <summary>A text cut in the middle of a letter that takes two characters keeps neither half.</summary>
    [Fact]
    public void A_cut_text_counts_what_is_left()
    {
        var cut = new CutShort();
        Assert.Equal("abc", cut.Text("abc", 3));
        Assert.Equal("ab... (1 more character)", cut.Text("abc", 2));
        Assert.Equal("\"ab...\" (2 more characters)", cut.Quoted("abcd", 2));
        Assert.Equal("a... (2 more characters)", cut.Text("a\U0001F680", 2));
        Assert.Equal(3, cut.Values);
        Assert.Equal("\"abcd\"", new CutShort(all: true).Quoted("abcd", 2));
    }

    /// <summary>--where compares every byte of a value, not only the 64 that are shown.</summary>
    [Fact]
    public void A_filter_sees_the_bytes_past_the_part_shown()
    {
        var bytes = new byte[200];
        bytes[150] = 0xDE; bytes[151] = 0xAD;
        Assert.True(FindWhere.Contains(new Noggog.MemorySlice<byte>(bytes), "de ad", _ => null));
        Assert.False(FindWhere.Contains(new Noggog.MemorySlice<byte>(bytes), "be ef", _ => null));
    }

    [Fact]
    public void Bytes_are_whole_with_max_0()
    {
        var bytes = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();
        var cut = new CutShort();
        Assert.EndsWith(" 3F ...", FindTree.LeafText(bytes, null, out _, cut));
        Assert.Equal(1, cut.Values);
        Assert.EndsWith(" 62 63", FindTree.LeafText(bytes, null, out _, new(all: true)));
    }
}
