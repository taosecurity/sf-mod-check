// 0.38.1: links that Mutagen gives as a plain number or as bytes, whatever the record's ID (light, medium and some full plugins have records below
// 000800), through every command that gives records new numbers, through check, and for a command that compares two plugins.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.HiddenLinksTests;

namespace SfModCheck.Tests;

public class HiddenMembersTests
{
    /// <summary>Each record with one such link: its field, where the link is, and the field's bytes for a link.</summary>
    static readonly (string Record, string Sig, int At, Func<uint, byte[]> Data)[] Places =
    [
        ("M_Equip", "CTDA", 12, n => Condition(479, 0, n, 0)), ("M_Option", "CTDA", 12, n => Condition(961, 0, n, 0)), ("M_Level", "CTDA", 12, n => Condition(967, 0, n, 0)),
        ("M_Run", "CTDA", 28, n => Condition(46, 0, 0, 0, 4, n)), ("B_Misc", "DSDL", 0, n => Id(n)), ("B_Ref", "XSAD", 0, n => [.. Id(n), 1, 2, 3, .. new byte[10]]),
    ];

    public static TheoryData<PluginStyle, uint> Styles()
    {
        var data = new TheoryData<PluginStyle, uint>();
        foreach (var style in new[] { PluginStyle.Full, PluginStyle.Medium, PluginStyle.Light }) foreach (var id in new[] { 0x2Fu, 0x82Fu }) data.Add(style, id);
        return data;
    }

    /// <summary>A plugin with each of the places, all to its own record with this ID.</summary>
    /// <param name="named">the ID that the places name, when it is another one</param>
    static string Make(Game game, PluginStyle style, uint id, string[]? masters = null, uint? named = null, string name = "Mod.esm")
    {
        game.Mod(name, style, b =>
        {
            b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = "M_Target" });
            foreach (var (record, _, _, _) in Places.Where(p => p.Sig == "CTDA"))
                b.Mod.Quests.AddNew(record).DialogConditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() });
            b.Top<MiscItem>("B_Misc").Value = 9;
            b.Ref().Scale = 2;
        }, masters, [.. Places.Select(p => (p.Record, p.Sig, (Func<uint, byte[]>)(own => p.Data(own | (named ?? id)))))]);
        return Path.Combine(game.Data, name);
    }

    static List<string> Meant(Game game, string path, string? self = null)
    {
        var read = Reader(game, path, self);
        return [.. Places.Select(p => Field(path, p.Record, p.Sig) is var data
            ? $"{p.Record} {p.Sig}: {read(BitConverter.ToUInt32(data, p.At))}; {Convert.ToHexString(data[..p.At])} {Convert.ToHexString(data[(p.At + 4)..])}" : "")];
    }

    [Theory, MemberData(nameof(Styles))]
    public void Each_link_follows_a_new_master_and_back(PluginStyle style, uint id)
    {
        using var game = WithMasters();
        var mod = Make(game, style, id);
        var meant = Meant(game, mod);
        Assert.All(meant, l => Assert.Contains($": Mod.esm {id:X6};", l));
        Kept(mod, game, "--add-master", "Full2.esm");
        Assert.Equal(meant, Meant(game, New(game), "Mod.esm"));
        if (style == PluginStyle.Full) Assert.NotEqual(Field(mod, "M_Option", "CTDA"), Field(New(game), "M_Option", "CTDA"));   // the number did change

        File.Move(New(game), mod, overwrite: true);
        Kept(mod, game, "--drop-master", "Full2.esm");
        Assert.Equal(meant, Meant(game, New(game), "Mod.esm"));
    }

    /// <summary>A new master of the plugin's own style, which moves the numbers of a light or medium plugin.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void Each_link_follows_a_new_master_of_the_same_style(PluginStyle style, uint id)
    {
        using var game = WithMasters();
        game.Mod("Same.esm", style, b => b.Fill(2));
        var mod = Make(game, style, id);
        Kept(mod, game, "--add-master", "Same.esm");
        Assert.Equal(Meant(game, mod), Meant(game, New(game), "Mod.esm"));
        Assert.All(Places, p => Assert.NotEqual(Field(mod, p.Record, p.Sig), Field(New(game), p.Record, p.Sig)));
    }

    [Theory, InlineData(PluginStyle.Light, 47u)]
    public void Each_link_follows_a_copy(PluginStyle style, uint id)
    {
        using var game = WithMasters();
        var mod = Make(game, style, id, ["Full2.esm"]);
        var (code, stdout, stderr) = Copy(game, [.. Places.SelectMany(p => new[] { "--record", p.Record })]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(Meant(game, mod), Meant(game, New(game)));
    }

    /// <summary>`clean` drops the master that nothing names, and the links follow.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void Each_link_follows_when_clean_drops_a_master(PluginStyle style, uint id)
    {
        using var game = WithMasters();
        var mod = Make(game, style, id, ["Full2.esm"]);
        var (o, e, folder) = (new StringWriter(), new StringWriter(), New(game) + "-cleaned");
        var code = CleanCommand.Run([mod, "--out", folder, "--data", game.Data], "9.9.9", "byline", o, e);
        Assert.True(code == 0 && o.ToString().Contains("RESULT: CLEANED"), $"{o}{e}");
        Assert.Equal(["Base.esm"], GameData.HeaderMasters(Path.Combine(folder, "Mod.esm")));
        Assert.Equal(Meant(game, mod), Meant(game, Path.Combine(folder, "Mod.esm")));
    }

    /// <summary>The old number names another record under the new master list, and Mutagen reads both as plain numbers.</summary>
    [Theory]
    [InlineData("M_Equip")]
    [InlineData("M_Option")]
    [InlineData("M_Level")]
    [InlineData("M_Run")]
    [InlineData("B_Misc")]
    [InlineData("B_Ref")]
    public void A_link_left_behind_fails_the_proof(string record)
    {
        using var game = WithMasters();
        var mod = Make(game, PluginStyle.Full, 0x2F);
        var (_, sig, at, _) = Places.Single(p => p.Record == record);
        var was = Field(mod, record, sig);
        EditProof.CorruptForTest = b =>
        {
            byte[] now = [.. was]; now[at + 3]++;
            was.CopyTo(b, b.AsSpan().IndexOf(now));
            return b;
        };
        try { var stdout = Edit(mod, game, "--add-master", "Full2.esm").Out; Assert.True(!stdout.Contains("RESULT: KEPT") && stdout.Contains("proof diff: FAILED"), stdout); }
        finally { EditProof.CorruptForTest = null; }
    }

    static Result Check(Game game, string mod) =>
        Checker.Run(new Options { Plugin = mod, DataDir = game.Data, DataIsOwnFolder = true, MastersDirs = [game.Data], NoAssets = true });

    [Theory, MemberData(nameof(Styles))]
    public void Check_names_each_link_to_no_record(PluginStyle style, uint id)
    {
        using var game = WithMasters();
        var fine = Check(game, Make(game, style, id));
        Assert.DoesNotContain(fine.Findings, i => i.Text.Contains("which doesn't exist"));
        var broken = Check(game, Make(game, style, id, named: id + 0x100)).Findings.Where(i => i.Text.Contains($"links to {id + 0x100:X6}:Mod.esm, which doesn't exist")).ToList();
        Assert.Equal(Places.Length, broken.Count);
        Assert.All(broken, i => Assert.Equal(("ERROR", "links"), (i.Severity, i.Check)));
        Assert.Contains(broken, i => i.Text.Contains("M_Option") && i.Text.Contains("(condition GetGamePlayOptionCurrentValue's parameter 1)"));
    }

    static Dictionary<FormKey, LinkPlaces.Found> Found(Game game, string path, out LinkPlaces.Source source)
    {
        source = LinkPlaces.Open(path, [Path.GetDirectoryName(path)!, game.Data]);
        var ids = source;
        source.Load([.. Records(path).Select(r => ids.Decode(r.FormId)).Select(d => new FormKey(ModKey.FromFileName(d.File), d.Local))]);
        return LinkPlaces.Find(source, [Path.GetDirectoryName(path)!, game.Data], game.Sub("work"), "test");
    }

    /// <summary>The two lists, for a record's stored bytes and for what Mutagen gives, name the same links.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void The_two_lists_agree(PluginStyle style, uint id)
    {
        using var game = WithMasters();
        var mod = Make(game, style, id, ["Full2.esm"]);
        var found = Found(game, mod, out var source);
        using var set = new GameData(game.Data);
        set.Open("Base.esm"); set.Open("Full2.esm");
        var read = set.Open("Mod.esm").EnumerateMajorRecords().ToDictionary(r => r.EditorID!);
        foreach (var (record, sig, at, _) in Places)
        {
            var rec = read[record];
            var link = Assert.Single(HiddenMembers.Links(rec, source.Ids));
            Assert.Equal($"{id:X6}:Mod.esm", link.Key.ToString());
            var place = Assert.Single(found[rec.FormKey].Links, p => p.Unlisted);
            Assert.Equal((at, link.Number, id), (place.At, place.Number, place.Local));
            Assert.Equal(sig, source.Records[rec.FormKey].Fields[place.Field].Sig);
        }
    }

    static bool? SameVoice(uint a, IdMap idsA, uint b, IdMap idsB) => HiddenMembers.Same(new DialogResponse(), nameof(DialogResponse.WEMFile), a, idsA, b, idsB);
    [Theory]
    [InlineData(PluginStyle.Light, 0xFEABCDEFu)]
    [InlineData(PluginStyle.Medium, 0xFDABCDEFu)]
    public void A_voice_file_of_another_plugin_is_another_one(PluginStyle style, uint small)
    {
        var form = style == PluginStyle.Light ? Style.Light : Style.Medium;
        IdMap Of(string self, params string[] masters) => new(self, form, masters.Select(m => (m, m == "Base.esm" ? Style.Full : form)));
        var (mod, other) = (Of("Mod.esm", "Base.esm"), Of("Other.esm", "Base.esm"));
        Assert.False(SameVoice(small, mod, small, other));                                          // the same stored number
        Assert.False(SameVoice(0x01ABCDEF, mod, small, other));
        Assert.False(SameVoice(0x00ABCDEF, mod, small, mod));                                       // the full master's
        Assert.False(SameVoice(small, mod, small + 1, mod));                                        // another file
        Assert.False(SameVoice(0x01ABCDEF, mod, small, Of("New.esm", "Base.esm", "Other.esm")));
        Assert.True(SameVoice(0x01ABCDEF, mod, small, Of("New.esm", "Base.esm", "Other.esm", "MOD.esm")));   // one of several can't be told
        Assert.True(SameVoice(0x01ABCDEF, mod, 0x01ABCDEF, new("Mod.esm", Style.Full, [("Base.esm", Style.Full)])));   // the plugin was made full
        Assert.Null(SameVoice(0x07ABCDEF, mod, 0x07ABCDEF, mod));                                   // no plugin's: compare the numbers
        Assert.Equal("ABCDEF:Other.esm or New.esm", $"{HiddenMembers.Parts(new DialogResponse(), nameof(DialogResponse.WEMFile), small, Of("New.esm", "Base.esm", "Other.esm"))!.Single()}");

        using var game = WithMasters();
        var (its, others) = (Line("Mod.esm", out var a), Line("Other.esm", out var b));
        var (x, y) = (a.Records.Single(), b.Records.Single());
        Assert.False(LinkPlaces.Same(x.Value, its, y.Value, others));
        Assert.True(LinkPlaces.Same(x.Value, its, y.Value, others, f => f == "Mod.esm" ? "Other.esm" : f));   // the same plugin, renamed

        LinkPlaces.Found Line(string name, out LinkPlaces.Source source)
        {
            var path = HiddenLinksTests.Make(game, name, style, only: "H_Voice", voice: small);
            source = LinkPlaces.Open(path, [game.Data]);
            source.Load([new FormKey(ModKey.FromFileName(name), Record(path, "H_Voice").FormId & 0xFFF)]);
            return LinkPlaces.Find(source, [game.Data], game.Sub("work" + name), "test").Values.Single();
        }
    }

    /// <summary>FE and FD have no place to follow a master with, so the proof takes no other number for them.</summary>
    [Theory]
    [InlineData(PluginStyle.Light, 0xFEABCDEFu)]
    [InlineData(PluginStyle.Medium, 0xFDABCDEFu)]
    public void A_small_plugins_voice_file_number_that_changed_fails_the_proof(PluginStyle style, uint small)
    {
        using var game = WithMasters();
        var mod = HiddenLinksTests.Make(game, "Mod.esm", style, only: "H_Voice", voice: small);
        EditProof.CorruptForTest = b => { b[b.AsSpan().IndexOf(BitConverter.GetBytes(small)) + 3] = 2; return b; };
        try { var stdout = Edit(mod, game, "--add-master", "Full2.esm").Out; Assert.True(!stdout.Contains("RESULT: KEPT") && stdout.Contains("proof diff: FAILED"), stdout); }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>What isn't a link: functions that no list has, and the second parameter of 967, which takes one. No plugin uses any of them.</summary>
    [Fact]
    public void A_parameter_that_no_table_has_is_no_link()
    {
        IdMap ids = new("Mod.esm", Style.Full, [("Base.esm", Style.Full)]);
        foreach (var (function, member) in new[] { (990, "ParameterOne"), (990, "ParameterTwo"), (967, "ParameterTwo") })
            Assert.Null(HiddenMembers.Parts(new UnknownConditionData { Function = (Condition.Function)function }, member, 0x01000801, ids));
        Assert.Equal([12], HiddenNumbers.InCondition("CTDA", Condition(967, 0, 0x01000801, 0x01000801)));
        Assert.Empty(HiddenNumbers.InCondition("CTDA", Condition(990, 0, 0x01000801, 0x01000801)));
    }
}
