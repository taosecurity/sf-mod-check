// find never cuts a list or a value without saying so, and --max 0 shows all of it (0.37.1), on made-up plugins whose
// records go past every limit. Each test fails on 0.37.0.
using System.Text.Json.Nodes;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public sealed class CutShortGame : IDisposable
{
    sealed class Box : Sandbox { public string Folder(string name) => Sub(name); public string Root => Dir; }

    /// <summary>The words at the end of a long text show that all of it was printed.</summary>
    public const string End = "the very end";
    public const int Links = 20_050;
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    readonly Box box = new();
    readonly string data, order;
    public string Mod => Path.Combine(data, "CutMod.esm");

    static string Long(int length) => string.Concat(Enumerable.Repeat("words ", length / 6)) + End;

    public CutShortGame()
    {
        data = box.Folder("Data");
        var b = Plugin.New("CutBase.esm", PluginStyle.Full, "test", "made-up base");
        var (red, blue) = (b.Keywords.AddNew("CUT_Red").FormKey, b.Keywords.AddNew("CUT_Blue").FormKey);
        var list = b.FormLists.AddNew("CUT_List");
        for (int i = 0; i < Links; i++) list.Items.Add(red.ToLink<IStarfieldMajorRecordGetter>());
        var message = b.Messages.AddNew("CUT_Message");
        message.Description = "short";
        message.MenuButtons.Add(new MessageButton { Text = Long(400) });
        var few = b.FormLists.AddNew("CUT_Few");
        few.Items.Add(red.ToLink<IStarfieldMajorRecordGetter>());
        // a value with a list of its own, longer than the 20 entries such a list was cut at
        var button = new MessageButton { Text = "many" };
        for (int i = 0; i < 25; i++) button.Conditions.Add(new ConditionFloat { Data = new GetIsIDConditionData(), ComparisonValue = 7000 + i });
        b.Messages.AddNew("CUT_Buttons").MenuButtons.Add(button);
        b.Quests.AddNew("CUT_Quest").Aliases = new() { new QuestReferenceAlias { ID = 0, Name = "two\nlines" } };
        Write(b);
        var mod = Plugin.New("CutMod.esm", PluginStyle.Light, "test", "made-up mod");
        using (var g = new GameData(data))
        {
            var from = g.Open("CutBase.esm");
            var changed = mod.FormLists.GetOrAddAsOverride(from.FormLists.First(l => l.EditorID == "CUT_List"));
            for (int i = 0; i < 250; i++) changed.Items[i] = blue.ToLink<IStarfieldMajorRecordGetter>();
            mod.Messages.GetOrAddAsOverride(from.Messages.First(m => m.EditorID == "CUT_Message")).Description = Long(2500);
            PluginWriter.Write(mod, data, g, NoGap);
        }
        order = Path.Combine(box.Root, "Plugins.txt");
        File.WriteAllLines(order, ["*CutBase.esm", "*CutMod.esm"]);
    }

    void Write(StarfieldMod mod) { using var g = new GameData(data); PluginWriter.Write(mod, data, g, NoGap); }

    public string Names(params string[] names)
    {
        var path = Path.Combine(box.Root, "names.txt");
        File.WriteAllLines(path, names);
        return path;
    }

    public string Find(params string[] args) => Run([.. args, "--data", data, "--plugins", order]);
    static string Run(string[] args)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit(["find", .. args]);
        Assert.True(code == 0, stdout[..Math.Min(stdout.Length, 2000)] + stderr);
        return stdout.ReplaceLineEndings("\n");
    }

    /// <summary>The one record of a JSON answer.</summary>
    public static JsonNode Only(string json) => Assert.Single(JsonNode.Parse(json)!["matches"]!.AsArray())!;

    public void Dispose() => box.Dispose();
}

public class FindCutShortTests(CutShortGame g) : IClassFixture<CutShortGame>
{
    const string Note = "note: long values are cut short (\"...\"); --max 0 shows them in full\n";
    [Fact]
    public void A_number_above_0_still_needs_a_list()
    {
        var (code, _, stderr) = ExeTests.RunSplit(["find", "CUT_List", "--max", "5", "--plugin", g.Mod]);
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
