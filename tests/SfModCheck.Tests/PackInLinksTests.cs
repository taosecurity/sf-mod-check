// 0.44.0: the links of a placed actor (ACHR) to the pack-in it belongs to. They stand between two XWPK marks: GNAM and JNAM name a pack-in, HNAM a
// placed object. Mutagen has members for them on a placed object (REFR) only, so check and find didn't see an actor's, conflict and patch said nothing
// about a lost change of one, edit --drop-master left the old number in one that was broken already, and clean left a deleted actor as it was.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.HiddenLinksTests;

namespace SfModCheck.Tests;

public class PackInLinksTests
{
    const uint Pack = 0x810, Pack2 = 0x811, Ref = 0x812, Actor = 0x813;
    static readonly string[] Fields = ["GNAM", "HNAM", "JNAM"];
    static readonly string[] Right = ["Mod.esm 000810", "Mod.esm 000812", "Mod.esm 000811"];
    static readonly string[] StillBroken = ["Mod.esm 000901", "Mod.esm 000902", "Mod.esm 000903"];
    static uint[] Broken(uint own) => [own | 0x901, own | 0x902, own | 0x903];
    static byte[] Id(uint id) => BitConverter.GetBytes(id);

    /// <summary>A plugin with two pack-ins, a placed object and an actor that is linked to them.</summary>
    /// <param name="links">GNAM, HNAM and JNAM, from the number of the plugin's record 0; the right ones when null</param>
    static string Make(Game game, string name = "Mod.esm", PluginStyle style = PluginStyle.Full, string[]? masters = null, Func<uint, uint[]>? links = null)
    {
        game.Mod(name, style, b =>
        {
            FormKey Key(uint id) => new(b.Mod.ModKey, id);
            foreach (var (id, edid) in new[] { (Pack, "P_Pack"), (Pack2, "P_Pack2") }) b.Mod.PackIns.Add(new PackIn(Key(id), StarfieldRelease.Starfield) { EditorID = edid });
            var npc = b.Mod.Npcs.AddNew("P_Npc");
            var cell = new Cell(b.Mod) { EditorID = "P_Cell", Flags = Cell.Flag.IsInteriorCell };
            cell.Temporary.Add(new PlacedObject(Key(Ref), StarfieldRelease.Starfield) { EditorID = "P_Ref", Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")), Scale = 1 });
            cell.Temporary.Add(new PlacedNpc(Key(Actor), StarfieldRelease.Starfield) { EditorID = "P_Actor", Base = npc.ToNullableLink<INpcGetter>(), Position = new P3Float(1, 2, 3) });
            b.Mod.Cells.Add(new CellBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { cell } } } });
        }, masters);
        var path = Path.Combine(game.Data, name);
        var own = LinkPlaces.Source.FirstOf(Record(path, "P_Actor").FormId);
        Put(path, links?.Invoke(own) ?? [own | Pack, own | Ref, own | Pack2]);
        return path;
    }

    /// <summary>An override of the actor in another plugin.</summary>
    static string Override(Game game, string name, string of, Action<PlacedNpc> change, uint[]? links, params string[] masters)
    {
        game.Mod(name, PluginStyle.Full, b =>
        {
            b.Fill(1);
            using var g = new GameData(game.Data);
            var from = g.Open(of);
            change((PlacedNpc)from.ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>().ResolveAllContexts<IPlacedNpc, IPlacedNpcGetter>(from.EnumerateMajorRecords<IPlacedNpcGetter>().Single().FormKey)
                .First().GetOrAddAsOverride(b.Mod));
        }, masters);
        var path = Path.Combine(game.Data, name);
        if (links != null) Put(path, links);
        return path;
    }

    /// <summary>Puts the links into the actor as real plugins have them.</summary>
    /// <param name="id">the actor's stored number, when the plugin has two</param>
    static void Put(string path, uint[] links, uint? id = null)
    {
        var raw = RawPlugin.Read(path);
        var r = raw.Records().Single(r => id == null ? PatchLinksTests.Edid(r) == "P_Actor" : r.FormId == id);
        var subs = r.Subrecords().Where(s => s.Sig != "XWPK" && s.Sig != "LNAM" && s.Sig != "INAM" && !Fields.Contains(s.Sig)).ToList();
        subs.InsertRange(subs.FindIndex(s => s.Sig == "DATA"), [("XWPK", []), ("GNAM", Id(links[0])), ("HNAM", Id(links[1])), ("INAM", [1, 0]), ("JNAM", Id(links[2])), ("LNAM", Id(0)), ("XWPK", [])]);
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r.WithSubrecords(subs) });
        raw.Write(path);
    }

    static uint[] Stored(string path) => [.. Fields.Select(f => BitConverter.ToUInt32(Field(path, "P_Actor", f)))];
    static string[] Meant(Game game, string path, string? self = null) => [.. Stored(path).Select(Reader(game, path, self))];

    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Check_names_each_link_to_nothing(PluginStyle style)
    {
        using var game = WithMasters();
        var (code, stdout, stderr) = ExeTests.RunSplit(["check", Make(game, style: style), "--data", game.Data, "--no-assets"]);
        Assert.False((stdout + stderr).Contains("doesn't exist"), stdout + stderr);

        Make(game, style: style, links: Broken);
        (code, stdout, stderr) = ExeTests.RunSplit(["check", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--no-assets"]);
        Assert.Equal(1, code);
        foreach (var (field, id) in Fields.Zip(["000901", "000902", "000903"]))
            Assert.Contains($"links to {id}:Mod.esm, which doesn't exist (field {field})", stdout);

        Make(game, style: style, links: _ => [0, 0, 0]);
        (code, stdout, stderr) = ExeTests.RunSplit(["check", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data, "--no-assets"]);
        Assert.False((stdout + stderr).Contains("doesn't exist"), stdout + stderr);
    }

    static string PluginsTxt(Game game, string[] active)
    {
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, active.Select(a => "*" + a));
        return txt;
    }

    static (int Code, string Out, string Err) Find(Game game, string[] active, params string[] args) =>
        ExeTests.RunSplit(["find", .. args, "--data", game.Data, "--plugins", PluginsTxt(game, active)]);

    [Fact]
    public void Find_shows_the_links()
    {
        using var game = WithMasters();
        Make(game);
        string[] active = ["Base.esm", "Mod.esm"];
        foreach (var more in new string[][] { [], ["--full"] })
        {
            var (_, stdout, stderr) = Find(game, active, ["P_Actor", .. more]);
            Assert.True(stdout.Contains("    GNAM: P_Pack [000810:Mod.esm]") && stdout.Contains("    HNAM: [000812:Mod.esm]") && stdout.Contains("    JNAM: P_Pack2 [000811:Mod.esm]"), stdout + stderr);
        }
        var json = JsonDocument.Parse(Find(game, active, "P_Actor", "--json").Out);
        Assert.Contains("000812:Mod.esm", json.RootElement.ToString());
        Assert.DoesNotContain("GNAM", Find(game, active, "P_Npc").Out);
    }

    [Theory]
    [InlineData("P_Pack")]
    [InlineData("P_Pack2")]
    [InlineData("P_Ref")]
    public void Refs_lists_the_actor(string target)
    {
        using var game = WithMasters();
        Make(game);
        var (_, stdout, stderr) = Find(game, ["Base.esm", "Mod.esm"], target, "--refs");
        Assert.True(stdout.Contains("P_Actor") && stdout.Contains("ACHR"), stdout + stderr);

        // a later copy without the link takes it away
        Override(game, "Late.esm", "Mod.esm", a => a.Scale = 2, [0, 0, 0], "Mod.esm");
        (_, stdout, stderr) = Find(game, ["Base.esm", "Mod.esm", "Late.esm"], target, "--refs");
        Assert.False(stdout.Contains("P_Actor"), stdout + stderr);
    }

    /// <summary>Src.esm has the actor, One.esm changes links of it, and Two.esm, which doesn't know One.esm, loads later.</summary>
    static string[] Three(Game game, uint[] one, uint[]? two = null, string[]? twosMasters = null)
    {
        Make(game, "Src.esm");
        Override(game, "One.esm", "Src.esm", _ => { }, one, "Src.esm");
        Override(game, "Two.esm", "Src.esm", a => a.Scale = 2, two ?? [0x01000810, 0x01000812, 0x01000811], twosMasters ?? ["Src.esm"]);
        return ["Base.esm", "Src.esm", "One.esm", "Two.esm"];
    }

    const string Line = "000813:Src.esm (placed NPC): the change of GNAM, HNAM, which links it to its pack-in and which Mutagen doesn't read, was not compared, " +
                        "and Two.esm, which loads later, doesn't have it as One.esm does";

    static (string Conflict, string Patch, int Code) ConflictAndPatch(Game game, string[] active)
    {
        var folder = Path.Combine(game.Dir, "conflict");
        var (_, o, e) = ExeTests.RunSplit(["conflict", "--data", game.Data, "--plugins", PluginsTxt(game, active), "--out", folder, "--no-assets"]);
        Assert.True(Directory.Exists(folder), o + e);
        var (code, stdout, stderr) = game.Patch(active);
        return (File.ReadAllText(Path.Combine(folder, "report.md")), stdout + stderr + game.Report, code);
    }

    [Fact]
    public void Conflict_and_patch_name_a_lost_change_of_a_link()
    {
        using var game = new Game();
        var (conflict, patch, code) = ConflictAndPatch(game, Three(game, [0x01000811, 0x01000999, 0x01000811]));
        Assert.Contains(Line, conflict);
        Assert.Contains(Line, patch);
        Assert.Contains("1 plugin not fully compared", patch);
        Assert.Equal(2, code);
    }

    /// <summary>The last one has the same value, or saw the first one's, or the first one changed nothing that the last one changed.</summary>
    [Theory]
    [InlineData("same")]
    [InlineData("knows it")]
    [InlineData("only the last one's")]
    public void Conflict_and_patch_say_nothing_without_a_loss(string why)
    {
        using var game = new Game();
        uint[] changed = [0x01000811, 0x01000812, 0x01000811], first = [0x01000810, 0x01000812, 0x01000811];
        var active = why switch
        {
            "same" => Three(game, changed, changed),
            "knows it" => Three(game, changed, [0x01000810, 0x01000812, 0x01000811], ["Src.esm", "One.esm"]),
            _ => Three(game, first, changed),
        };
        var (conflict, patch, code) = ConflictAndPatch(game, active);
        Assert.DoesNotContain("pack-in", conflict);
        Assert.DoesNotContain("pack-in", patch);
        Assert.Equal(0, code);
    }

    /// <summary>Each edit, with right links and with links that are broken already.</summary>
    [Theory]
    [InlineData("--add-master", "Full2.esm")]
    [InlineData("--renumber", "B00")]
    [InlineData("--sort-masters")]
    [InlineData("--change-id", "P_Pack=000A10", "--change-id", "P_Pack2=000A11", "--change-id", "P_Ref=000A12")]
    [InlineData("--set-light")]
    [InlineData("--set-medium")]
    public void The_links_follow_an_edit(params string[] args)
    {
        foreach (var broken in new[] { false, true })
        {
            using var game = WithMasters();
            string[]? masters = args[0] == "--sort-masters" ? ["Full2.esm", "Starfield.esm"] : null;
            var mod = Make(game, masters: masters, links: broken ? Broken : null);
            Kept(mod, game, args);
            var ids = Records(New(game)).ToDictionary(PatchLinksTests.Edid, r => Reader(game, New(game), "Mod.esm")(r.FormId));
            Assert.Equal(broken ? StillBroken : [ids["P_Pack"], ids["P_Ref"], ids["P_Pack2"]], Meant(game, New(game), "Mod.esm"));
            if (args[0] == "--add-master") Assert.All(Stored(New(game)), n => Assert.Equal(2u, n >> 24));
        }
    }

    /// <summary>Edits that write the actor again, or move it to another list of its cell.</summary>
    [Theory]
    [InlineData("--persistent", "on", "P_Actor")]
    [InlineData("--type", "ACHR", "--set", "Scale=2")]
    [InlineData("--type", "ACHR", "--where", "EditorID = P_Actor", "--copy-field", "Base=000813:Src.esm")]
    public void The_links_stay_when_the_actor_itself_is_edited(params string[] args)
    {
        using var game = WithMasters();
        Make(game, "Src.esm");
        var mod = Make(game, masters: ["Src.esm"]);
        var (code, stdout, stderr) = Edit(mod, game, args);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(Right, Meant(game, New(game), "Mod.esm"));
    }

    [Fact]
    public void The_links_follow_when_the_numbers_are_compacted()
    {
        using var game = WithMasters();
        var mod = Make(game);
        Kept(mod, game, "--renumber", "11800");
        File.Move(New(game), mod, overwrite: true);
        Assert.All(Stored(mod), n => Assert.True((n & 0xFFFFFF) >= 0x11800));
        Kept(mod, game, "--compact", "light", "--set-light");
        var ids = Records(New(game)).ToDictionary(PatchLinksTests.Edid, r => Reader(game, New(game), "Mod.esm")(r.FormId));
        Assert.Equal([ids["P_Pack"], ids["P_Ref"], ids["P_Pack2"]], Meant(game, New(game), "Mod.esm"));
    }

    /// <summary>A 0 is no link: the first master's record 0 gets another number here, and the 0 doesn't.</summary>
    [Fact]
    public void A_zero_stays_when_the_first_master_moves()
    {
        using var game = WithMasters();
        var mod = Make(game, masters: ["Starfield.esm"], links: own => [0, own | Ref, 0]);
        Kept(mod, game, "--sort-masters");
        Assert.Equal("Starfield.esm", GameData.HeaderMasters(New(game))[0]);
        Assert.Equal([0u, Stored(mod)[1], 0u], Stored(New(game)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_links_follow_a_dropped_master_when_they_are_broken_too(bool broken)
    {
        using var game = WithMasters();
        var mod = Make(game, masters: ["Full2.esm"], links: broken ? Broken : null);
        Kept(mod, game, "--drop-master", "Full2.esm");
        Assert.Equal(broken ? StillBroken : Right, Meant(game, New(game), "Mod.esm"));
        Assert.All(Stored(New(game)), n => Assert.Equal(1u, n >> 24));
    }

    /// <summary>The old number is past the end of the new master list, which Mutagen and this program read as the plugin itself.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_link_left_behind_fails_the_proof(bool broken)
    {
        using var game = WithMasters();
        var mod = Make(game, masters: ["Full2.esm"], links: broken ? Broken : null);
        EditProof.CorruptForTest = b => { var at = b.AsSpan().IndexOf("HNAM"u8) + 6; b[at + 3] = 2; return b; };
        try
        {
            var (_, stdout, stderr) = Edit(mod, game, "--drop-master", "Full2.esm");
            Assert.True(stdout.Contains("RESULT: NOT KEPT") && stdout.Contains("ACHR P_Actor") && stdout.Contains("HNAM"), stdout + stderr);
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>The links into a master that keeps its number are looked at too.</summary>
    [Fact]
    public void A_link_that_should_have_stayed_fails_the_proof_as_well()
    {
        using var game = WithMasters();
        var mod = Make(game, masters: ["Full2.esm"], links: _ => [0x00000800, 0x00000800, 0]);
        EditProof.CorruptForTest = b => { var at = b.AsSpan().IndexOf("HNAM"u8) + 6; b[at] = 1; return b; };
        try
        {
            var (_, stdout, stderr) = Edit(mod, game, "--drop-master", "Full2.esm");
            Assert.True(stdout.Contains("RESULT: NOT KEPT") && stdout.Contains("ACHR P_Actor") && stdout.Contains("HNAM"), stdout + stderr);
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>What Mutagen's record gives is what LinkPlaces finds in the file, and a record that wasn't read from a file has none.</summary>
    [Fact]
    public void The_two_lists_agree()
    {
        using var game = WithMasters();
        var mod = Make(game);
        using var set = new GameData(game.Data);
        set.Open("Base.esm");
        var (ids, actor) = (Ids(game, mod), set.Open("Mod.esm").EnumerateMajorRecords<IPlacedNpcGetter>().Single());
        Assert.Equal(Fields.Zip(Stored(mod), Right).Select(f => $"field {f.First} {f.Second:X8} {f.Third}"), HiddenMembers.Links(actor, ids).Select(l => $"{l.Where} {l.Number:X8} {l.Key.ModKey.FileName} {l.Key.ID:X6}"));
        Assert.Empty(HiddenMembers.PackIns(actor.DeepCopy(), ids));
        Assert.Null(HiddenNumbers.Links("ACHR", "GNAM", [1, 2]));   // not laid out as expected
        Assert.Empty(HiddenNumbers.InPlaced("PHZD", "XWCN", [1, 0, 0, 0])!);   // clean reads another placed record's fields as a placed object's, as before
    }

    /// <summary>As real plugins can store it. The links are read from what Mutagen unpacked.</summary>
    [Fact]
    public void A_compressed_actor_is_read_too()
    {
        using var game = WithMasters();
        var mod = Make(game, links: Broken);
        WithFlags(mod, Flags.Compressed);
        Assert.NotEqual(0u, Record(mod, "P_Actor").Flags & Flags.Compressed);
        var (_, stdout, stderr) = ExeTests.RunSplit(["check", mod, "--data", game.Data, "--no-assets"]);
        Assert.True(stdout.Contains("(field GNAM)") && stdout.Contains("(field HNAM)") && stdout.Contains("(field JNAM)"), stdout + stderr);
    }

    /// <summary>Sets flags of the actor in the file.</summary>
    static void WithFlags(string mod, uint flags)
    {
        var bytes = File.ReadAllBytes(mod);
        var head = 24 + (int)Bytes.U32(bytes, 4);
        File.WriteAllBytes(mod, PluginEdit.Rewrite(bytes, bytes[..head], (rec, _) => rec.Sig != "ACHR" ? null : new PluginEdit.RecordChange(rec.FormId, null) { Flags = rec.Flags | flags }));
    }

    [Fact]
    public void A_change_that_takes_a_link_away_can_be_lost_too()
    {
        using var game = new Game();
        var (conflict, patch, _) = ConflictAndPatch(game, Three(game, [0x01000810, 0, 0x01000811]));
        Assert.Contains("the change of HNAM, which", conflict);
        Assert.Contains("the change of HNAM, which", patch);
    }

    /// <summary>A BlueprintShips file loads after every mod, so its own actor is the last of two copies.</summary>
    [Fact]
    public void A_change_that_loses_to_a_BlueprintShips_file_is_named()
    {
        using var game = new Game();
        const string ships = "BlueprintShips-Starfield.esm";
        Make(game, ships);
        Override(game, "One.esm", ships, a => a.Scale = 2, [0x01000811, 0x01000812, 0x01000811], ships);
        var (conflict, patch, _) = ConflictAndPatch(game, ["Base.esm", ships, "One.esm"]);
        var line = $"000813:{ships} (placed NPC): the change of GNAM, which links it to its pack-in and which Mutagen doesn't read, was not compared, and {ships}, which loads later, doesn't have it as One.esm does";
        Assert.Contains(line, conflict);
        Assert.Contains(line, patch);
    }

    /// <summary>A partial form without the links leaves them to the earlier copies, and one that has them, also with a 0, doesn't.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_partial_form_without_the_links_takes_none_away(bool has)
    {
        using var game = new Game();
        Make(game, "Src.esm");
        Override(game, "One.esm", "Src.esm", _ => { }, [0x01000811, 0x01000812, 0x01000811], "Src.esm");
        Override(game, "Two.esm", "Src.esm", a => a.MajorRecordFlagsRaw |= 0x4000, has ? [0, 0, 0] : null, "Src.esm");
        var (conflict, patch, _) = ConflictAndPatch(game, ["Base.esm", "Src.esm", "One.esm", "Two.esm"]);
        Assert.Equal(has, conflict.Contains("links it to its pack-in"));
        Assert.Equal(has, patch.Contains("links it to its pack-in"));
    }

    [Fact]
    public void The_links_follow_their_targets_into_new_records()
    {
        using var game = WithMasters();
        Make(game);
        var (code, stdout, stderr) = Copy(game, "--record", "P_Actor", "--record", "P_Ref", "--record", "P_Pack", "--record", "P_Pack2", "--as-new", "--prefix", "Zz_");
        Assert.True(code == 0, stdout + stderr);
        var copies = Records(New(game)).ToDictionary(PatchLinksTests.Edid, r => r.FormId);
        Assert.Equal([copies["Zz_P_Pack"], copies["Zz_P_Ref"], copies["Zz_P_Pack2"]], Fields.Select(f => BitConverter.ToUInt32(Field(New(game), "Zz_P_Actor", f))));
    }

    [Fact]
    public void A_master_or_record_that_only_such_a_link_needs_stays()
    {
        using var game = WithMasters();
        Make(game, "Src.esm");
        var mod = Make(game, masters: ["Src.esm"], links: own => [0x01000810, own | Ref, own | Pack2]);
        var (_, stdout, stderr) = Edit(mod, game, "--drop-master", "Src.esm");
        Assert.True(stdout.Contains("RESULT: REFUSED") && (stdout + stderr).Contains("GNAM"), stdout + stderr);
        (_, stdout, stderr) = Edit(mod, game, "--remove", "P_Pack2");
        Assert.True(stdout.Contains("RESULT: REFUSED") && (stdout + stderr).Contains("JNAM"), stdout + stderr);
        Assert.False(File.Exists(New(game)));
        using var set = new MasterSet(game.Data);
        foreach (var m in GameData.HeaderMasters(mod)) set.Open(m);
        var cleaned = Clean.DropUnusedMasters(File.ReadAllBytes(mod), "Mod.esm", set);
        Assert.Contains(cleaned.Kept, k => k.Master == "Src.esm");
    }

    [Fact]
    public void Redirect_moves_the_links()
    {
        using var game = WithMasters();
        var mod = Make(game);
        Kept(mod, game, "--redirect", "P_Pack=P_Pack2");
        Assert.Equal(["Mod.esm 000811", "Mod.esm 000812", "Mod.esm 000811"], Meant(game, New(game), "Mod.esm"));
    }

    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void The_links_follow_a_copy(PluginStyle style)
    {
        foreach (var broken in new[] { false, true })
        {
            using var game = WithMasters();
            Make(game, style: style, masters: ["Full2.esm"], links: broken ? Broken : null);
            var (code, stdout, stderr) = Copy(game, "--record", "P_Actor");
            Assert.True(code == 0, stdout + stderr);
            Assert.Equal(broken ? StillBroken : Right, Meant(game, New(game)));
        }
    }

    /// <summary>`clean` drops the master that nothing names.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_links_follow_when_clean_drops_a_master(bool broken)
    {
        using var game = WithMasters();
        var mod = Make(game, masters: ["Full2.esm"], links: broken ? Broken : null);
        var cleaned = Cleaned(game, mod, out _);
        Assert.Equal(["Base.esm"], GameData.HeaderMasters(cleaned));
        Assert.Equal(broken ? StillBroken : Right, Meant(game, cleaned));
    }

    static string Cleaned(Game game, string mod, out string said)
    {
        (var code, said) = RunClean(game, mod);
        Assert.True(code == 0 && said.Contains("RESULT: CLEANED"), said);
        return Path.Combine(New(game) + "-cleaned", Path.GetFileName(mod));
    }

    static (int Code, string Said) RunClean(Game game, string mod)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = CleanCommand.Run([mod, "--out", New(game) + "-cleaned", "--data", game.Data], "9.9.9", "byline", o, e);
        return (code, $"{o}{e}");
    }

    /// <summary>A link that is broken in the master's own version is no error that clean made, whether its number moves with a dropped master or not.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(1, false)]
    [InlineData(3, false)]
    [InlineData(1, true, PluginStyle.Medium)]
    [InlineData(1, true, PluginStyle.Light)]
    public void Clean_brings_an_actor_back_whose_links_are_broken_in_its_master(int broken, bool moves, PluginStyle style = PluginStyle.Full)
    {
        using var game = WithMasters();
        uint[] Links(uint own) => [.. Broken(own)[..broken], .. new[] { own | Pack, own | Ref, own | Pack2 }[broken..]];
        var src = Make(game, "Src.esm", style, links: Links);
        var mod = Override(game, "Mod.esm", "Src.esm", a => a.MajorRecordFlagsRaw |= 0x20, null, moves ? ["Starfield.esm", "Full2.esm", "Src.esm"] : ["Starfield.esm", "Src.esm"]);
        var cleaned = Cleaned(game, mod, out var said);
        Assert.True((Record(cleaned, "P_Actor").Flags & 0x20) == 0, said);
        Assert.Equal(Meant(game, src), Meant(game, cleaned));
        Assert.Contains($"but {broken} about a broken link that a deleted actor got back from its master", said);
    }

    /// <summary>The same when the actor comes from a master that spells its own master's name in other letters than the plugin does.</summary>
    [Fact]
    public void Clean_brings_an_actor_back_whose_master_spells_another_master_in_other_letters()
    {
        using var game = WithMasters();
        Make(game, "Src.esm");
        var two = Override(game, "Two.esm", "Src.esm", a => a.Scale = 2, [0x02000901, 0x02000812, 0x02000811], "Starfield.esm", "Src.esm");
        var bytes = File.ReadAllBytes(two);
        "SRC.esm"u8.CopyTo(bytes.AsSpan(bytes.AsSpan().IndexOf("Src.esm"u8)));   // the name in the header's list of masters
        File.WriteAllBytes(two, bytes);
        var mod = Override(game, "Mod.esm", "Two.esm", a => a.MajorRecordFlagsRaw |= 0x20, null, "Starfield.esm", "Src.esm", "Two.esm");
        var cleaned = Cleaned(game, mod, out var said);
        Assert.True((Record(cleaned, "P_Actor").Flags & 0x20) == 0, said);
        Assert.Contains("but 1 about a broken link that a deleted actor got back from its master", said);
    }

    /// <summary>Any other broken link still fails the check proof: another field of that actor, another record in the same field, and the same link in another actor.</summary>
    [Theory]
    [InlineData("HNAM", 0x02000901u, "000813:Src.esm] links to 000901:Src.esm, which doesn't exist (field HNAM)")]
    [InlineData("GNAM", 0x02000902u, "000813:Src.esm] links to 000902:Src.esm, which doesn't exist (field GNAM)")]
    [InlineData("other", 0x02000901u, "000813:Src2.esm] links to 000901:Src.esm, which doesn't exist (field GNAM)")]
    public void A_broken_link_that_clean_made_fails_the_proof(string where, uint number, string error)
    {
        using var game = WithMasters();
        Make(game, "Src.esm", links: own => [own | 0x901, own | Ref, own | Pack2]);
        Make(game, "Src2.esm");
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            using var g = new GameData(game.Data);
            foreach (var name in new[] { "Src.esm", "Src2.esm" })
            {
                var from = g.Open(name);
                var actor = (PlacedNpc)from.ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>().ResolveAllContexts<IPlacedNpc, IPlacedNpcGetter>(from.EnumerateMajorRecords<IPlacedNpcGetter>().Single().FormKey)
                    .First().GetOrAddAsOverride(b.Mod);
                if (name == "Src.esm") actor.MajorRecordFlagsRaw |= 0x20; else actor.Scale = 2;
            }
        }, ["Starfield.esm", "Src.esm", "Src2.esm"]);
        var mod = Path.Combine(game.Data, "Mod.esm");
        Put(mod, [0x03000810, 0x03000812, 0x03000811], 0x03000813);
        Cleaned(game, mod, out _);
        Directory.Delete(New(game) + "-cleaned", true);
        EditProof.CorruptForTest = b =>
        {
            // the record of the actor, then its field
            var record = b.AsSpan().IndexOf([.. Id(where == "other" ? 0x03000813u : 0x02000813u), .. BitConverter.GetBytes(0)]);
            var at = record + b.AsSpan(record).IndexOf(where == "HNAM" ? "HNAM"u8 : "GNAM"u8) + 6;
            Id(number).CopyTo(b, at);
            return b;
        };
        try
        {
            var (code, said) = RunClean(game, mod);
            Assert.NotEqual(0, code);
            Assert.True(said.Split('\n').Any(l => l.Contains("proof check: FAILED") && l.Contains(error)), said);
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>FFFFFFFF is no link, as elsewhere in a plugin: nothing reports or renumbers it, and the other two links are treated as before.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void All_bits_set_is_no_link(int which)
    {
        uint[] Links(uint own) { uint[] l = [own | Pack, own | Ref, own | Pack2]; l[which] = uint.MaxValue; return l; }
        void Same(Game game, string path, string self)
        {
            Assert.Equal(uint.MaxValue, Stored(path)[which]);
            foreach (var i in Enumerable.Range(0, 3).Where(i => i != which)) Assert.Equal(Right[i].Replace("Mod.esm", self), Meant(game, path, self == "Mod.esm" ? self : null)[i]);
        }
        using (var game = WithMasters())
        {
            var mod = Make(game, masters: ["Full2.esm"], links: Links);
            var (_, stdout, stderr) = ExeTests.RunSplit(["check", mod, "--data", game.Data, "--no-assets"]);
            Assert.False(stdout.Contains("doesn't exist"), stdout + stderr);
            (_, stdout, stderr) = Find(game, ["Base.esm", "Full2.esm", "Mod.esm"], "P_Actor", "--full");
            Assert.Equal(Fields.Where((_, i) => i != which), Fields.Where(f => stdout.Contains($" {f}: ")));
            Kept(mod, game, "--drop-master", "Full2.esm");
            Same(game, New(game), "Mod.esm");
            File.Delete(New(game));
            Kept(mod, game, "--add-master", "Starfield.esm");
            Same(game, New(game), "Mod.esm");
            File.Delete(New(game));
            var (code, o, e) = Copy(game, "--record", "P_Actor");
            Assert.True(code == 0, o + e);
            Assert.Equal(uint.MaxValue, Stored(New(game))[which]);
        }
        using (var game = WithMasters())
        {
            Make(game, "Src.esm", links: Links);
            Same(game, Cleaned(game, Override(game, "Mod.esm", "Src.esm", a => a.MajorRecordFlagsRaw |= 0x20, null, "Starfield.esm", "Full2.esm", "Src.esm"), out _), "Src.esm");
        }
        using (var game = new Game())
        {
            // FFFFFFFF in place of a 0 changes no link
            uint[] none = [0x01000810, 0x01000812, 0x01000811], all = [.. none];
            (none[which], all[which]) = (0, uint.MaxValue);
            Make(game, "Src.esm", links: _ => none);
            Override(game, "One.esm", "Src.esm", _ => { }, all, "Src.esm");
            Override(game, "Two.esm", "Src.esm", a => a.Scale = 2, none, "Src.esm");
            Assert.DoesNotContain("pack-in", ConflictAndPatch(game, ["Base.esm", "Src.esm", "One.esm", "Two.esm"]).Conflict);
        }
    }

    /// <summary>A deleted actor gets its master's fields back, with the numbers of this plugin's master list.</summary>
    /// <param name="links">whether the deleted record still has its links; clean drops Full2.esm in the same run</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clean_brings_a_deleted_actor_back(bool links)
    {
        using var game = WithMasters();
        Make(game, "Src.esm");
        var mod = Override(game, "Mod.esm", "Src.esm", links ? _ => { } : a => a.MajorRecordFlagsRaw |= 0x20, links ? [0x03000810, 0x03000812, 0x03000811] : null, "Starfield.esm", "Full2.esm", "Src.esm");
        if (links) WithFlags(mod, 0x20);
        var cleaned = Cleaned(game, mod, out var said);
        var actor = Record(cleaned, "P_Actor");
        Assert.True((actor.Flags & 0x20) == 0, said);
        Assert.Equal(Right.Select(r => r.Replace("Mod.esm", "Src.esm")), Meant(game, cleaned));
        Assert.NotEqual(Stored(Path.Combine(game.Data, "Src.esm")), Stored(cleaned));
    }

    /// <summary>An override that differs from its master in a broken link only is no duplicate, and one with the same broken link is one. The two plugins
    /// have other numbers for one record, and one number for two.</summary>
    [Theory]
    [InlineData(0x01000900u, true)]
    [InlineData(0x02000900u, false)]
    public void Clean_keeps_an_actor_whose_broken_link_was_changed(uint own, bool stays)
    {
        using var game = WithMasters();
        Make(game, "Src.esm", links: Broken);
        var mod = Override(game, "Mod.esm", "Src.esm", _ => { }, Broken(own), "Full2.esm", "Src.esm", "Starfield.esm");
        var cleaned = Cleaned(game, mod, out var said);
        Assert.True(stays == Records(cleaned).Any(r => PatchLinksTests.Edid(r) == "P_Actor"), said);
    }

    /// <summary>The raw proof of such a record: a link that wasn't given its new number fails, although the master's own bytes are there.</summary>
    [Fact]
    public void The_proof_of_clean_wants_each_link_renumbered()
    {
        var master = new IdMap("Src.esm", Style.Full, [("Base.esm", Style.Full)]);
        var plugin = new IdMap("Mod.esm", Style.Full, [("Base.esm", Style.Full), ("Full2.esm", Style.Full), ("Src.esm", Style.Full)]);
        var recode = new IdRecode(master, plugin, _ => Style.Full);
        byte[] Body(uint link) => PluginEdit.PackFields([("NAME", Id(7)), ("HNAM", Id(link)), ("XESP", [0x14, 0, 0, 0, 1, 0, 0, 0])]);
        Assert.Null(CleanProof.RawUndeleteProblem("ACHR", Body(0x02000812), Body(0x01000812), true, recode));
        Assert.Equal("its HNAM field doesn't hold the master's links and counts", CleanProof.RawUndeleteProblem("ACHR", Body(0x01000812), Body(0x01000812), true, recode));
    }
}
