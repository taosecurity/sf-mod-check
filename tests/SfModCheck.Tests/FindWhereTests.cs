// sf-mod-check 0.27.0: find --where and --editorid-match (FindWhere.cs; the 0.27.0 design notes, parts B and D). All
// plugins are made up: Base.esm holds three NPCs, a race, two keywords, two factions and two misc items; A.esm changes
// two of the NPCs (one loses its Unique flag, one is a partial form without a name). No game files are needed.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

/// <summary>The made-up game, built once for every --where test (the runs only read it).</summary>
public sealed class WhereGame : Sandbox
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    public readonly string Data, BasePath;
    public readonly FormKey Boss, Plain, Later, Race, KOne, Crime, Coin, Gem;

    public WhereGame()
    {
        Data = Sub("Data");
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        var race = b.Races.AddNew("W_Race");
        var kOne = b.Keywords.AddNew("W_KeyOne");
        var kTwo = b.Keywords.AddNew("W_KeyTwo");
        var crime = b.Factions.AddNew("W_CrimeFaction");
        var other = b.Factions.AddNew("W_OtherFaction");
        var boss = b.Npcs.AddNew("W_Boss");
        boss.Name = "Big Boss";
        boss.Flags = Npc.Flag.Unique | Npc.Flag.Essential;
        boss.Race.SetTo(race);
        boss.Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { kOne.ToLink<IKeywordGetter>() };
        boss.Factions.Add(new RankPlacement { Faction = crime.ToLink<IFactionGetter>(), Rank = 1 });
        boss.Factions.Add(new RankPlacement { Faction = other.ToLink<IFactionGetter>(), Rank = 0 });
        var plain = b.Npcs.AddNew("W_Plain");
        plain.Race.SetTo(race);
        plain.Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { kTwo.ToLink<IKeywordGetter>() };
        plain.Factions.Add(new RankPlacement { Faction = other.ToLink<IFactionGetter>(), Rank = 2 });
        var later = b.Npcs.AddNew("W_Later");
        later.Name = "Later Boss";
        later.Flags = Npc.Flag.Unique;
        var coin = b.MiscItems.AddNew("W_Coin");
        coin.Value = 10;
        coin.Weight = 0.1f;
        coin.Name = "Gold Coin";
        var gem = b.MiscItems.AddNew("W_Gem");
        gem.Value = 250;
        gem.Weight = 0.5f;
        (Boss, Plain, Later, Race, KOne, Crime, Coin, Gem) = (boss.FormKey, plain.FormKey, later.FormKey, race.FormKey, kOne.FormKey, crime.FormKey, coin.FormKey, gem.FormKey);
        using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);
        BasePath = Path.Combine(Data, "Base.esm");

        // A.esm: W_Later loses its Unique flag; W_Boss is overridden as a partial form that leaves out its name
        using (var g = new GameData(Data))
        {
            var cache = g.Open("Base.esm").ToImmutableLinkCache();
            var a = Plugin.New("A.esm", PluginStyle.Light, "test", "made-up mod A");
            var l = (Npc)cache.ResolveAllContexts<INpc, INpcGetter>(Later).First().GetOrAddAsOverride(a);
            l.Flags = 0;
            var bo = (Npc)cache.ResolveAllContexts<INpc, INpcGetter>(Boss).First().GetOrAddAsOverride(a);
            bo.Name = null;
            bo.MajorRecordFlagsRaw |= 0x4000;
            PluginWriter.Write(a, Data, g, NoGap);
        }
    }

    public string PluginsTxt()
    {
        var txt = Path.Combine(Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*A.esm"]);
        return txt;
    }

    public (int Code, string Stdout, string Stderr) Run(params string[] args) =>
        ExeTests.RunSplit(["find", .. args, "--data", Data, "--plugins", PluginsTxt(), "--quiet"]);
}

public class FindWhereTests(WhereGame game) : IClassFixture<WhereGame>
{
    /// <summary>The EditorIDs of the records listed (the lines that start a match), in order.</summary>
    static List<string> Listed(string stdout) =>
        stdout.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("W_", StringComparison.Ordinal)).Select(l => l.Split(' ')[0]).ToList();

    (int Code, List<string> Ids, string Out) Where(params string[] args)
    {
        var (code, stdout, stderr) = game.Run(args);
        return (code, Listed(stdout), stdout + stderr);
    }

    [Fact]
    public void Exists_skips_empty_fields_and_a_partial_form_keeps_the_earlier_value()
    {
        // A.esm's partial W_Boss leaves out its name: the name from Base.esm still counts
        var (code, ids, o) = Where("--type", "NPC_", "--where", "Name exists");
        Assert.True(code == 0, o);
        Assert.Equal(["W_Boss", "W_Later"], ids.Order().ToList());
        (_, ids, o) = Where("--type", "NPC_", "--where", "Name = big boss");
        Assert.Equal(["W_Boss"], ids);
        Assert.Contains("(NPC_, winner A.esm)", o);
        Assert.Contains("\"Big Boss\" (NPC_, winner A.esm)", o);   // the earlier copy's name is shown for the partial winner
    }

    [Fact]
    public void The_option_mixes_that_dont_fit_are_refused()
    {
        var (code, _, stderr) = game.Run("W_Boss", "--type", "NPC_", "--where", "Name exists");
        Assert.Equal(2, code);
        Assert.Contains("--where lists every record that matches; leave out the record (W_Boss), or leave out --where.", stderr);
        (code, _, stderr) = game.Run("--where", "Name exists");
        Assert.Equal(2, code);
        Assert.Contains("--where needs --type <SIG>", stderr);
        foreach (var opt in new[] { "--full", "--versions", "--refs", "--layout" })
        {
            (code, _, stderr) = game.Run("--type", "NPC_", "--where", "Name exists", opt);
            Assert.Equal(2, code);
            Assert.Contains($"{opt} doesn't go with --where", stderr);
        }
        (code, _, stderr) = game.Run("--editorid-match", "W_(");
        Assert.Equal(2, code);
        Assert.Contains("--editorid-match needs a .NET regular expression", stderr);
    }

    [Fact]
    public void Record_types_map_to_their_Mutagen_classes_and_unnamed_flag_bits_print_in_hex()
    {
        Assert.Equal(typeof(Npc), FindWhere.Types.Value["NPC_"].Class);
        Assert.Equal(typeof(INpcGetter), FindWhere.Types.Value["NPC_"].Getter);
        Assert.Equal(typeof(MiscItem), FindWhere.Types.Value["MISC"].Class);
        Assert.Equal(typeof(Cell), FindWhere.Types.Value["CELL"].Class);
        Assert.Equal("Essential, Unique, 0x40000000", FindWhere.EnumText((Npc.Flag)0x40000022));
        Assert.Equal("Essential, Unique", FindWhere.EnumText(Npc.Flag.Unique | Npc.Flag.Essential));
    }
}
