// 0.37.0: where the links of a record are in its stored bytes (LinkPlaces.Find, behind copy). The plugins are made up, with some
// fields put in as bytes.
using System.Buffers.Binary;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class LinkPlacesTests
{
    static byte[] Id(uint id, int size = 4) { var d = new byte[size]; BinaryPrimitives.WriteUInt32LittleEndian(d, id); return d; }

    static LinkPlaces.Source Load(Game game, string plugin, params string[] records)
    {
        var path = Path.Combine(game.Data, plugin);
        var source = LinkPlaces.Open(path, [game.Data]);
        source.Load(RawPlugin.Read(path).Records().Where(r => records.Contains(PatchLinksTests.Edid(r)))
            .Select(r => source.Decode(r.FormId)).Select(d => new FormKey(ModKey.FromFileName(d.File), d.Local)).ToList());
        Assert.Equal(records.Length, source.Records.Count);
        return source;
    }

    /// <summary>The links of one record as "FIELD at: file ID", and those nobody can place.</summary>
    static (string[] Links, string[] Unplaced) Find(Game game, string plugin, string record)
    {
        var source = Load(game, plugin, record);
        var found = LinkPlaces.Find(source, [game.Data], Path.Combine(game.Dir, "links"), "test").Single().Value;
        var fields = source.Records.Single().Value.Fields;
        string[] Shown(List<LinkPlaces.Place> places) =>
            places.OrderBy(p => (p.Field, p.At)).Select(p => $"{(p.Field < 0 ? "?" : fields[p.Field].Sig)} {p.At}: {p.File} {p.Local:X6}").ToArray();
        return (Shown(found.Links), Shown(found.Unplaced));
    }

    /// <summary>DSDL is a link Mutagen keeps as bytes. A light and a medium master number their records in their own way.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Every_link_is_found_whatever_the_style_of_its_plugin(PluginStyle own)
    {
        using var game = new Game();
        game.Mod("Small.esm", PluginStyle.Light, b => b.Fill(4));
        game.Mod("Middle.esm", PluginStyle.Medium, b => b.Fill(4));
        game.Mod("Mod.esm", own, b =>
        {
            b.Fill(2);
            FormLink<IKeywordGetter> Keyword(string key) => new(FormKey.Factory(key));
            b.Top<MiscItem>("B_Misc").Keywords = [Keyword("000801:Base.esm"), Keyword("000802:Small.esm"), Keyword("000803:Middle.esm"), Keyword("000801:Mod.esm")];
        }, ["Small.esm", "Middle.esm"], ("B_Misc", "DSDL", _ => Id(0xFE000801)));
        var (links, unplaced) = Find(game, "Mod.esm", "B_Misc");
        Assert.Equal(["DSDL 0: Small.esm 000801", "KWDA 0: Base.esm 000801", "KWDA 4: Small.esm 000802", "KWDA 8: Middle.esm 000803", "KWDA 12: Mod.esm 000801"], links);
        Assert.Empty(unplaced);
    }

    /// <summary>The recipe makes 000002, and the condition's link 02000801 with the zeros after it holds the bytes 02 00 00 00 too.
    /// RecordCopy alone would take those for the first link and spoil the second.</summary>
    [Fact]
    public void A_small_number_that_overlaps_a_link_is_no_link()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        byte[] Ctda(uint link) { var d = new byte[32]; BitConverter.GetBytes(1f).CopyTo(d, 4); d[8] = 72; Id(link).CopyTo(d, 12); return d; }
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            b.Top<ConstructibleObject>("B_Recipe").CreatedObject.SetTo(FormKey.Factory("000002:Base.esm"));
        }, ["Extra.esm"], ("B_Recipe", "CTDA", own => Ctda(own | 0x801)));
        var (links, unplaced) = Find(game, "Mod.esm", "B_Recipe");
        Assert.Equal(["CTDA 12: Mod.esm 000801", "CNAM 0: Base.esm 000002"], links);
        Assert.Empty(unplaced);
    }

    /// <summary>The bytes 40 01 08 00 FD hold the medium plugin's own 000801 and, from one byte earlier, Base.esm's 080140, which changes in the
    /// same way. Only the first is a record's.</summary>
    [Fact]
    public void Of_two_readings_the_one_with_a_record_counts()
    {
        using var game = new Game();
        byte[] Ctda(uint link) { var d = new byte[32]; BitConverter.GetBytes(1f).CopyTo(d, 4); (d[8], d[9], d[10], d[11]) = (0xC1, 3, 0xF6, 0x40); Id(link).CopyTo(d, 12); return d; }
        game.Mod("Mod.esm", PluginStyle.Medium, b => { b.Fill(4); b.Top<ConstructibleObject>("B_Recipe").Description = "Changed"; }, null, ("B_Recipe", "CTDA", _ => Ctda(0xFD000801)));
        var (links, unplaced) = Find(game, "Mod.esm", "B_Recipe");
        Assert.Contains("CTDA 12: Mod.esm 000801", links);
        Assert.Empty(unplaced);
    }

    /// <summary>RecordCopy takes a scene and a branch only under their quest.</summary>
    [Fact]
    public void Scenes_and_branches_are_written_by_RecordCopy_too()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.Scenes.Add(new Scene(b.Mod) { EditorID = "M_Scene", Quest = quest.ToNullableLink<IQuestGetter>() });
            quest.DialogBranches.Add(new DialogBranch(b.Mod) { EditorID = "M_Branch", Quest = quest.ToLink<IQuestGetter>() });
        });
        var source = Load(game, "Mod.esm", "M_Scene", "M_Branch");
        using var data = new GameData(game.Data);
        foreach (var m in new[] { "Base.esm", "Mod.esm" }) data.Open(m);
        var both = new LinkPlaces.Rewritten(source, data, ["Base.esm", "Mod.esm"], Path.Combine(game.Dir, "links"), "test", withLinks: true).Run();
        Assert.Equal(2, both.Count);
        Assert.All(both.Values, b => { Assert.NotNull(b.Right); Assert.Single(b.Listed); });
    }

    /// <summary>A container's OBTS holds links whose places neither Mutagen nor BuildKit knows.</summary>
    [Fact]
    public void A_link_nobody_can_place_is_said()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Mod.Containers.AddNew("M_Box"); }, null, ("M_Box", "OBTS", own => [1, .. Id(own | 0x802), 7, 7]));
        var (links, unplaced) = Find(game, "Mod.esm", "M_Box");
        Assert.Empty(links);
        Assert.Equal(["OBTS 1: Mod.esm 000802"], unplaced);
    }
}
