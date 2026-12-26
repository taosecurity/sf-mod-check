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

    [Theory, MemberData(nameof(Styles))]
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

    /// <summary>Two mods change a record, and the second one has the link. Its number is another one in the patch.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void Each_link_follows_into_a_patch(PluginStyle style, uint id)
    {
        foreach (var (record, sig, at, data) in Places)
        {
            using var game = new Game();
            var on = sig == "CTDA" ? "B_Recipe" : record;
            game.Mod("Early.esm", style, b =>
            {
                b.Fill(4);
                if (sig == "CTDA") b.Top<ConstructibleObject>(on).AmountProduced = 7; else if (on == "B_Misc") b.Top<MiscItem>(on).Weight = 3; else b.Ref().Scale = 2;
            });
            game.Mod("Late.esm", style, b =>
            {
                b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = "L_Target" });
                if (sig == "CTDA") b.Top<ConstructibleObject>(on).Description = "Other words"; else if (on == "B_Misc") b.Top<MiscItem>(on).Value = 9; else b.Ref().Position = new P3Float(1, 2, 3);
            }, null, (on, sig, own => data(own | id)));
            var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
            Assert.True(code == 0, record + stdout + stderr + game.Report);
            Assert.True($"Late.esm {id:X6}" == game.Link(on, sig, at), $"{record}: {game.Link(on, sig, at)}");
        }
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

    /// <summary>How a command that compares two plugins asks: the same record under two numbers is the same, one number of two records isn't.</summary>
    [Theory, MemberData(nameof(Styles))]
    public void Two_plugins_values_are_compared_by_the_record_they_name(PluginStyle style, uint id)
    {
        using var game = WithMasters();
        game.Mod("Same.esm", style, b => b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = "S_Target" }));
        var mod = Make(game, style, id);
        Kept(mod, game, "--add-master", "Same.esm");
        // the new build with the old build's numbers, which name Same.esm's record there
        var stale = Path.Combine(game.Sub("stale"), "New.esm");
        var raw = RawPlugin.Read(New(game));
        var records = raw.Records().ToDictionary(r => PatchLinksTests.Edid(r));
        raw.Splice(Places.ToDictionary(p => records[p.Record].FormId, p =>
        {
            var subs = records[p.Record].Subrecords();
            subs[subs.FindIndex(s => s.Sig == p.Sig)] = (p.Sig, Field(mod, p.Record, p.Sig));
            return records[p.Record].WithSubrecords(subs);
        }));
        raw.Write(stale);

        var (was, now, left) = (Found(game, mod, out var a), Found(game, New(game), out var b), Found(game, stale, out var c));
        string Renamed(string file) => file == "Mod.esm" ? "New.esm" : file;
        FormKey Of(LinkPlaces.Source s, string edid) => s.Records.Keys.Single(k => PatchLinksTests.Edid(Records(s == a ? mod : New(game)).Single(r => s.Decode(r.FormId) is var d && d.File == k.ModKey.FileName && d.Local == k.ID)) == edid);
        foreach (var (record, _, _, _) in Places)
        {
            var (ka, kb) = (Of(a, record), Of(b, record));
            Assert.True(LinkPlaces.Same(a.Records[ka], was[ka], b.Records[kb], now[kb], Renamed), record);
            Assert.False(LinkPlaces.Same(a.Records[ka], was[ka], c.Records[kb], left[kb], Renamed), record);
        }

        // and for one value that Mutagen gave
        var (idsA, idsB) = (Ids(game, mod), Ids(game, New(game)));
        var number = BitConverter.ToInt32(Field(mod, "M_Option", "CTDA"), 12);
        var moved = BitConverter.ToInt32(Field(New(game), "M_Option", "CTDA"), 12);
        var holder = new UnknownConditionData { Function = (Condition.Function)961 };
        Assert.Equal([new FormKey(ModKey.FromFileName("Mod.esm"), id)], HiddenMembers.Parts(holder, "ParameterOne", number, idsA));
        Assert.Equal([new FormKey(ModKey.FromFileName("Same.esm"), id)], HiddenMembers.Parts(holder, "ParameterOne", number, idsB));
        Assert.True(HiddenMembers.Same(holder, "ParameterOne", number, idsA, number, idsA));
        Assert.False(HiddenMembers.Same(holder, "ParameterOne", number, idsB, moved, idsB));
        Assert.Null(HiddenMembers.Same(holder, "ParameterTwo", 5, idsA, 5, idsB));   // an ordinary value: compare it as before
    }

    static bool? SameVoice(uint a, IdMap idsA, uint b, IdMap idsB) => HiddenMembers.Same(new DialogResponse(), nameof(DialogResponse.WEMFile), a, idsA, b, idsB);
    static uint VoiceIn(string path) => BitConverter.ToUInt32(Field(path, "H_Voice", "TRDA"), 4);

    /// <summary>A light or medium plugin's own line has its place among the full masters (4 below) or FE or FD. The place follows the master list, FE and FD
    /// have none, `copy` changes one into the other, and both comparers say that the voice file is the same one.</summary>
    [Theory]
    [InlineData(PluginStyle.Light, false)]
    [InlineData(PluginStyle.Light, true)]
    [InlineData(PluginStyle.Medium, false)]
    [InlineData(PluginStyle.Medium, true)]
    public void A_small_plugins_voice_file_is_the_same_after_each_command(PluginStyle style, bool form)
    {
        using var game = WithMasters();
        game.Mod("Same.esm", style, b => b.Fill(2));
        uint small = style == PluginStyle.Light ? 0xFEABCDEF : 0xFDABCDEF;
        uint Own(uint place) => form ? small : place << 24 | 0xABCDEF;
        string Line(params string[] masters) => HiddenLinksTests.Make(game, "Mod.esm", style, masters, "H_Voice", voice: Own((uint)masters.Count(m => m != "Same.esm") + 1));

        var mod = Line();
        Kept(mod, game, "--add-master", "Full2.esm", "--add-master", "Same.esm");
        Same(New(game), Own(2));
        File.Delete(New(game));
        mod = Line("Starfield.esm", "Same.esm");
        Kept(mod, game, "--sort-masters");
        Same(New(game), Own(2));
        File.Delete(New(game));
        mod = Line("Full2.esm", "Same.esm");
        Kept(mod, game, "--drop-master", "Full2.esm");
        Same(New(game), Own(1));
        File.Delete(New(game));
        var (code, stdout, stderr) = Copy(game, "--record", "H_Voice");
        Assert.True(code == 0, stdout + stderr);
        Same(New(game), small, copy: true);
        File.Delete(New(game));
        (code, stdout, stderr) = Copy(game, "--record", "H_Voice", "--as-new", "--prefix", "Zz_");   // the files go with the new, full plugin
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(((uint)GameData.HeaderMasters(New(game)).Count(m => m is not ("Mod.esm" or "Same.esm")) << 24) | 0xABCDEF, BitConverter.ToUInt32(Field(New(game), "Zz_H_Voice", "TRDA"), 4));

        var folder = Path.Combine(game.Dir, "cleaned");
        var (o, e) = (new StringWriter(), new StringWriter());
        Assert.True(CleanCommand.Run([mod, "--out", folder, "--data", game.Data], "9.9.9", "byline", o, e) == 0 && o.ToString().Contains("RESULT: CLEANED"), $"{o}{e}");
        Same(Path.Combine(folder, "Mod.esm"), Own(1));

        void Same(string made, uint due, bool copy = false)
        {
            Assert.Equal($"{due:X8}", $"{VoiceIn(made):X8}");
            if (!copy && Path.GetFileName(made) != "Mod.esm") File.Copy(made, made = Path.Combine(game.Sub("made"), "Mod.esm"), true);
            Assert.True(SameVoice(VoiceIn(mod), Ids(game, mod), due, Ids(game, made)));
            var (was, now) = (Found(game, mod, out var a), Found(game, made, out var b));
            var key = a.Records.Single(r => r.Value.Fields.Any(f => HiddenNumbers.HasVoice(r.Value.Sig, f.Sig, f.Data))).Key;
            Assert.True(LinkPlaces.Same(a.Records[key], was[key], b.Records[key], now[key]));
        }
    }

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
