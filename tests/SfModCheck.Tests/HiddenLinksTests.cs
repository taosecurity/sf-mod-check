// 0.37.0: record numbers in fields Mutagen reads as plain numbers or bytes, and plain numbers it reads as links, through every command that
// gives records new numbers or a plugin another master list. The plugins are made up, and each field is compared raw.
using System.Buffers.Binary;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using static SfModCheck.Tests.CopyCommandTests;

namespace SfModCheck.Tests;

public class HiddenLinksTests
{
    /// <summary>The field of a placed object with the references of a navmesh spline, as every one in the game's plugins is: the names and classes, then a
    /// list of sides, each a text and a FormID.</summary>
    internal static byte[] Spline(params (string Side, uint Ref)[] refs)
    {
        static byte[] Chunk(string type, byte[] data) => [.. System.Text.Encoding.ASCII.GetBytes(type), .. Id((uint)data.Length), .. data];
        static byte[] Short(int n) => BitConverter.GetBytes((ushort)n);
        var names = "NavMeshSplineExtraData::ChunkData\0References\0NavMeshAreaFlag\0SplineColor_Packed\0NavMeshSplineExtraData::ChunkDataRef\0SplineSide\0RefID\0"u8.ToArray();
        byte[] Member(uint name, uint type, int at, int size) => [.. Id(name), .. Id(type), .. Short(at), .. Short(size)];
        var list = refs.SelectMany(r => (byte[])[.. Short(r.Side.Length + 1), .. System.Text.Encoding.ASCII.GetBytes(r.Side + "\0"), .. Id(r.Ref)]).ToArray();
        return [.. "BETH"u8, .. Id(8), .. Id(4), .. Id(7), .. Chunk("STRT", names), .. Chunk("TYPE", Id(2)),
            .. Chunk("CLAS", [.. Id(0), .. Id(0), .. Short(0), .. Short(3), .. Member(0x22, 0xFFFFFF03, 0, 16), .. Member(0x2D, 0xFFFFFF02, 16, 2), .. Member(0x3D, 0xFFFFFF0D, 20, 4)]),
            .. Chunk("CLAS", [.. Id(0x50), .. Id(0), .. Short(0), .. Short(2), .. Member(0x75, 0xFFFFFF02, 0, 1), .. Member(0x80, 0xFFFFFF0D, 4, 4)]),
            .. Chunk("OBJT", [.. Id(0), .. Short(11), .. "PreferPath\0"u8, .. Id(0x0147053F)]),
            .. Chunk("LIST", [.. Id(0x50), .. Id((uint)refs.Length), .. list])];
    }

    internal static byte[] Condition(ushort function, byte flags, uint first, uint second, uint runOn = 0, uint third = 0xFFFFFFFF)
    {
        var d = new byte[32];
        d[0] = flags;
        BitConverter.GetBytes(1f).CopyTo(d, 4);
        BitConverter.GetBytes(function).CopyTo(d, 8);
        Id(first).CopyTo(d, 12); Id(second).CopyTo(d, 16); Id(runOn).CopyTo(d, 20); Id(third).CopyTo(d, 28);
        return d;
    }

    internal static (int Code, string Out, string Err) Edit(string mod, Game game, params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = EditCommand.Run([mod, "--out", New(game), "--data", game.Data, "--quiet", .. args], "9.9.9", "byline", o, e);
        return (code, o.ToString(), e.ToString());
    }

    internal static string Kept(string mod, Game game, params string[] args)
    {
        var (code, stdout, stderr) = Edit(mod, game, args);
        Assert.True(code == 0 && stdout.Contains("RESULT: KEPT (3 proofs passed; New.esm; "), stdout + stderr);
        return stdout;
    }

    internal static Game WithMasters()
    {
        var game = new Game();
        game.Mod("Full2.esm", PluginStyle.Full, b => b.Fill(4));
        File.Copy(Path.Combine(game.Data, "Base.esm"), Path.Combine(game.Data, "Starfield.esm"));
        return game;
    }

    const string Voice = "a voice file of ";

    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Each_number_follows_a_new_master(PluginStyle style)
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", style);
        var stdout = Kept(mod, game, "--add-master", "Full2.esm");
        Assert.Contains("; 1 voice file number has the new place of its plugin", stdout);
        Assert.Equal(Meant(game, mod), Meant(game, New(game), "Mod.esm"));
        Assert.Contains(Meant(game, mod), l => l.StartsWith($"H_Voice TRDA: {Voice}Mod.esm ABCDEF;"));
    }

    /// <summary>Starfield.esm goes in front of Base.esm, so a count that Mutagen reads as a link into the first master names another record.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Each_number_follows_when_the_masters_are_sorted(PluginStyle style)
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", style, ["Starfield.esm", "Full2.esm"], voice: 0x01ABCDEF);
        Kept(mod, game, "--sort-masters");
        Assert.Equal(["Starfield.esm", "Base.esm", "Full2.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal(Meant(game, mod), Meant(game, New(game), "Mod.esm"));
        Assert.Contains(Meant(game, mod), l => l.StartsWith($"H_Voice TRDA: {Voice}Starfield.esm ABCDEF;"));
    }

    /// <summary>A voice file keeps its name, so its number stays also when it is the line's own old ID.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Each_link_follows_a_new_ID(PluginStyle style)
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", style, voice: 0x01000801);
        Kept(mod, game, "--renumber", "A00");
        var meant = Meant(game, mod);
        Assert.Contains(meant, l => l.StartsWith($"H_Voice TRDA: {Voice}Mod.esm 000801;"));
        Assert.Equal(meant.Select(l => l.Contains(Voice) ? l : l.Replace("Mod.esm 000801", "Mod.esm 000A01")), Meant(game, New(game), "Mod.esm"));
        // and back
        File.Copy(New(game), mod, overwrite: true);
        File.Delete(New(game));
        Kept(mod, game, "--renumber", "800");
        Assert.Equal(meant, Meant(game, New(game), "Mod.esm"));
    }

    static string[] All => [.. Fields.SelectMany(f => new[] { "--record", f.Record })];

    /// <summary>The plugin is another number in the new file. A light or medium plugin has no place of its own in a voice file number there.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, false)]
    [InlineData(PluginStyle.Medium, false)]
    [InlineData(PluginStyle.Light, false)]
    [InlineData(PluginStyle.Full, true)]
    [InlineData(PluginStyle.Medium, true)]
    [InlineData(PluginStyle.Light, true)]
    public void Each_number_follows_a_copy(PluginStyle style, bool into)
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", style, ["Full2.esm"]);
        if (into) game.Mod("Mine.esm", style, b => b.Fill(2), ["Starfield.esm"]);
        var (code, stdout, stderr) = Copy(game, [.. All, .. into ? new[] { "--into", Path.Combine(game.Data, "Mine.esm") } : []]);
        Assert.True(code == 0, stdout + stderr);
        var place = style == PluginStyle.Full ? "Mod.esm" : style == PluginStyle.Medium ? "FD" : "FE";
        Assert.Equal(Meant(game, mod).Select(l => l.Replace(Voice + "Mod.esm", Voice + place)), Meant(game, New(game)));
    }

    /// <summary>`copy --into` gives the target's own records the new numbers.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Each_number_of_a_copys_target_follows(PluginStyle style)
    {
        using var game = WithMasters();
        var mine = Make(game, "Mine.esm", style);
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<MiscItem>("B_Misc").Keywords = [Keyword("000801:Mod.esm")]; });
        var (code, stdout, stderr) = Copy(game, "--record", "B_Misc", "--into", mine);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["Base.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal(Meant(game, mine), Meant(game, New(game), "Mine.esm"));
    }

    /// <summary>A new line's voice files go with the new plugin, so its number names that one.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Each_number_follows_a_copy_with_a_new_ID(PluginStyle style)
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", style, ["Full2.esm"]);
        var (code, stdout, stderr) = Copy(game, [.. All, "--record", "Mod_K1", "--as-new", "--prefix", "Zz_"]);
        Assert.True(code == 0, stdout + stderr);
        var key = $"New.esm {Record(New(game), "Zz_Mod_K1").FormId & 0xFFFFFF:X6}";
        Assert.Equal(Meant(game, mod).Select(l => l.Replace("Mod.esm 000801", key).Replace(Voice + "Mod.esm", Voice + "New.esm")), Meant(game, New(game)));
    }

    /// <summary>A redirect changes the links that Mutagen doesn't list too, a master's as well. The name of a voice file is no link.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Each_link_goes_to_the_new_record(PluginStyle style)
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", style, ["Full2.esm"], voice: 0x02000801);
        var bytes = File.ReadAllBytes(mod);
        bytes.AsSpan(bytes.AsSpan().IndexOf("XVL2"u8) + 6, 16).Clear();   // Mutagen lists these, and `check` finds that they can't be keywords
        File.WriteAllBytes(mod, bytes);
        var meant = Meant(game, mod);
        List<string> Redirected(string was, string now) => [.. meant.Select(l => l.Contains(Voice) ? l : l.Replace(was, now))];
        var stdout = Kept(mod, game, "--redirect", "Mod_K1=Mod_K2");
        Assert.DoesNotContain("WARNING", stdout);
        Assert.Contains("(XNSE, 1 link)", stdout);
        Assert.Equal(Redirected("Mod.esm 000801", "Mod.esm 000802"), Meant(game, New(game), "Mod.esm"));
        Assert.Contains(meant, l => l.StartsWith($"H_Voice TRDA: {Voice}Mod.esm 000801;"));
        File.Delete(New(game));
        Kept(mod, game, "--redirect", "000801:Base.esm=000802:Full2.esm", "--set-text", "H_Voice", "--text", "Other words.");
        Assert.Equal(Redirected("Base.esm 000801", "Full2.esm 000802"), Meant(game, New(game), "Mod.esm"));
    }

    /// <summary>Mutagen can't see these links, so the files are compared.</summary>
    [Theory]
    [InlineData("missed", "was to change (with redirected links) but reads the same as the input")]
    [InlineData("node", "XSL1 field changed in more than its links to a redirected record")]
    public void A_wrong_snap_link_fails_the_redirects_proof(string what, string why)
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", PluginStyle.Full, only: "H_Snap");
        EditProof.CorruptForTest = b => { int at = b.AsSpan().IndexOf([.. "XSL1"u8]) + 6; b[at + (what == "node" ? 12 : 4)] = 1; return b; };
        try { var stdout = Edit(mod, game, "--redirect", "Mod_K1=Mod_K2").Out; Assert.True(stdout.Contains(why), stdout); }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>A plugin's own numbers move when a master goes, also in the fields that Mutagen doesn't read as links, and the count of a water field stays.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Each_known_link_follows_a_removed_master(PluginStyle style)
    {
        foreach (var (record, _, _) in Fields)
        {
            using var game = WithMasters();
            var mod = Make(game, "Mod.esm", style, ["Full2.esm"], record);
            Kept(mod, game, "--drop-master", "Full2.esm", "--rename-editorids", "=Zz_");
            Assert.Equal(["Base.esm"], GameData.HeaderMasters(New(game)));
            Assert.Equal(Meant(game, mod), Meant(game, New(game), "Mod.esm"));
        }
    }

    /// <summary>`Make`'s plugin with only this field, whose own link names a record of Full2.esm instead.</summary>
    static string NamesFull2(Game game, PluginStyle style, string record, string sig, int[] at)
    {
        var mod = Make(game, "Mod.esm", style, ["Full2.esm"], record);
        var raw = RawPlugin.Read(mod);
        var rec = raw.Records().Single(r => PatchLinksTests.Edid(r) == record);
        var subs = rec.Subrecords();
        int i = subs.FindIndex(s => s.Sig == sig);
        var data = subs[i].Data.ToArray();
        foreach (var p in at) Id(0x01000801).CopyTo(data, p);
        subs[i] = (sig, data);
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [rec.FormId] = rec.WithSubrecords(subs) });
        raw.Write(mod);
        return mod;
    }

    /// <summary>When the only link into a master is in one of these fields, the master stays, for `edit` and for `clean`.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    public void A_master_that_a_field_names_stays(PluginStyle style)
    {
        foreach (var (record, sig, at) in Fields.Where(f => f.At is not []))
        {
            using var game = WithMasters();
            var mod = NamesFull2(game, style, record, sig, at);
            var (code, stdout, stderr) = Edit(mod, game, "--drop-master", "Full2.esm");
            Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED") && (stdout.Contains("Full2.esm is still used") || stdout.Contains("The two use checks disagree on Full2.esm") || stdout.Contains("names a voice file of Full2.esm")), $"{record} {sig}: {stdout}{stderr}");
            // Mutagen lists a volume's links itself, and the refusal then counts them
            if (sig != "XVL2") Assert.True(stdout.Contains(sig), $"{record} {sig}: {stdout}");
            Assert.False(File.Exists(New(game)));

            var masters = GameData.HeaderMasters(mod);
            using var set = new MasterSet(game.Data);
            foreach (var m in masters) set.Open(m);
            var cleaned = Clean.DropUnusedMasters(File.ReadAllBytes(mod), "Mod.esm", set);
            Assert.True(cleaned.Dropped.Count == 0 && cleaned.Kept.Any(k => k.Master == "Full2.esm"), $"{record} {sig}: dropped {string.Join(", ", cleaned.Dropped)}");
        }
    }

    const string Needs = "`sf-mod-check find --plugin <plugin> --needs <master>` lists what uses it.";

    /// <summary>The advice of such a refusal: find --needs lists the record that keeps Full2.esm.</summary>
    static void Lists(Game game, string record)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", Path.Combine(game.Data, "Mod.esm"), "--needs", "Full2.esm", "--data", game.Data);
        Assert.True(code == 0 && stdout.Contains(record), stdout + stderr);
    }

    /// <summary>Nobody can say what a number in a worldspace is when it names a record, so the master stays, whether the number names a record of it or one
    /// that would get a new number.</summary>
    [Theory]
    [InlineData(0x01000801u, "Full2.esm is still used: 1 value that Mutagen doesn't list as a link names its records: 1 in WRLD DNAM fields")]
    [InlineData(0x02000801u, "stores 02000801 in its DNAM field at byte 4, which names a record of Mod.esm (000801)")]
    public void A_number_that_may_be_a_link_keeps_the_master(uint number, string why)
    {
        using var game = WithMasters();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Mod.Worldspaces.AddNew("H_World"); }, ["Full2.esm"], ("H_World", "DNAM", _ => [.. Id(0), .. Id(number)]));
        var (code, stdout, stderr) = Edit(Path.Combine(game.Data, "Mod.esm"), game, "--drop-master", "Full2.esm");
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED") && stdout.Contains(why), stdout + stderr);
        // find --needs is named where it lists the use, and not for a number that isn't the master's
        Assert.Equal(why.Contains("still used"), stderr.Contains(Needs));
        if (why.Contains("still used")) Lists(game, "WRLD H_World ");
    }

    /// <summary>A condition names a record of the plugin and one that the master doesn't have any more.</summary>
    [Fact]
    public void A_link_to_a_record_that_is_gone_keeps_the_master()
    {
        using var game = WithMasters();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Mod.Quests.AddNew("H_Quest").DialogConditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() }); },
            ["Full2.esm"], ("H_Quest", "CTDA", own => Condition(72, 2, own | 0x801, 0x01000FFF)));
        var (code, stdout, stderr) = Edit(Path.Combine(game.Data, "Mod.esm"), game, "--drop-master", "Full2.esm");
        Assert.True(code == 2 && stdout.Contains("Full2.esm is still used: QUST ") && stdout.Contains(" links to 000FFF of it in its CTDA field"), stdout + stderr);
        Assert.DoesNotContain(Needs, stderr);   // find --needs doesn't list a record that is gone
    }

    /// <summary>`clean` drops a master that nothing names, and its proof follows the links that Mutagen doesn't list.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Each_known_link_follows_when_clean_drops_a_master(PluginStyle style)
    {
        foreach (var record in new[] { "H_QFirst", "H_QRun", "H_LSecond", "H_LTopic", "H_Ench" })
        {
            using var game = WithMasters();
            var mod = Make(game, "Mod.esm", style, ["Full2.esm"], record);
            var (o, e, folder) = (new StringWriter(), new StringWriter(), New(game) + "-cleaned");
            var code = CleanCommand.Run([mod, "--out", folder, "--data", game.Data, "--log", folder + ".log"], "9.9.9", "byline", o, e);
            Assert.True(code == 0 && o.ToString().Contains("RESULT: CLEANED"), record + ": " + o + e);
            var cleaned = Path.Combine(folder, "Mod.esm");
            Assert.DoesNotContain("Full2.esm", GameData.HeaderMasters(cleaned));
            Assert.Equal(Meant(game, mod), Meant(game, cleaned));
            Assert.Single(File.ReadAllLines(folder + ".log"), l => l.Contains("edit: drop-master Full2.esm: Mutagen finds"));   // the drop takes minutes on a large mod
        }
    }

    /// <summary>The proof asks again where the links are, because Mutagen reads the old number and the new one as plain numbers.</summary>
    [Theory]
    [InlineData(15)]   // the parameter's old number again
    [InlineData(4)]    // the number the condition compares with
    public void A_condition_left_wrong_fails_the_proof(int at)
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", PluginStyle.Full, ["Full2.esm"], "H_QFirst");
        EditProof.CorruptForTest = b => { b[b.AsSpan().IndexOf("CTDA"u8) + 6 + at]++; return b; };
        try { var stdout = Edit(mod, game, "--drop-master", "Full2.esm").Out; Assert.True(stdout.Contains("CTDA field doesn't have just the new numbers of its links"), stdout); }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>A line's new text, its voice file number and a condition that Mutagen doesn't read as a link go in one run.</summary>
    [Fact]
    public void A_new_text_goes_with_a_link_that_Mutagen_doesnt_list()
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", PluginStyle.Full, ["Full2.esm"], "H_LFirst");
        Kept(mod, game, "--drop-master", "Full2.esm", "--set-text", "H_LFirst", "--text", "Other words.");
        Assert.Equal(Meant(game, mod), Meant(game, New(game), "Mod.esm"));
        Assert.Equal("Other words.\0"u8.ToArray(), Field(New(game), "H_LFirst", "NAM1"));

        // a voice file number in the same line moves too
        File.Delete(New(game));
        File.Delete(mod);
        mod = Make(game, "Mod.esm", PluginStyle.Full, ["Full2.esm"], "H_Voice", withLink: true);
        var bytes = File.ReadAllBytes(mod);
        Condition(72, 2, 0x02000801, 0).CopyTo(bytes, bytes.AsSpan().IndexOf(Field(mod, "H_Voice", "CTDA")));
        File.WriteAllBytes(mod, bytes);
        Kept(mod, game, "--drop-master", "Full2.esm", "--set-text", "H_Voice", "--text", "Other words.");
        Assert.Equal(Condition(72, 2, 0x01000801, 0), Field(New(game), "H_Voice", "CTDA"));
        Assert.Equal(0x01ABCDEFu, BitConverter.ToUInt32(Field(New(game), "H_Voice", "TRDA"), 4));
    }

    [Fact]
    public void A_link_keeps_the_master_when_another_master_is_missing()
    {
        using var game = WithMasters();
        game.Mod("Gone.esm", PluginStyle.Full, b => b.Fill(1));
        var mod = Make(game, "Mod.esm", PluginStyle.Full, ["Full2.esm", "Gone.esm"], "H_QFirst");
        var bytes = File.ReadAllBytes(mod);
        Id(0x01000801).CopyTo(bytes, bytes.AsSpan().IndexOf(Field(mod, "H_QFirst", "CTDA")) + 12);
        File.WriteAllBytes(mod, bytes);
        File.Delete(Path.Combine(game.Data, "Gone.esm"));
        var (code, stdout, stderr) = Edit(mod, game, "--drop-master", "Full2.esm");
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED (Gone.esm can't be found, so a stored value that may be one of its FormIDs can't be checked"), stdout + stderr);
    }

    /// <summary>Mutagen reads a cell that holds one object twice, and an answer about one of the two could be wrong for the other.</summary>
    [Fact]
    public void An_object_that_is_there_twice_keeps_the_master()
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", PluginStyle.Full, ["Full2.esm"], "H_Volume");
        var bytes = File.ReadAllBytes(mod);
        int volume = bytes.AsSpan().IndexOf("EDID\u0009\0H_Volume\0"u8) - 24, size = 24 + (int)BitConverter.ToUInt32(bytes, volume + 4);
        for (int at = 0; at < volume; at++)   // each group around it grows
            if (bytes.AsSpan(at).StartsWith("GRUP"u8) && at + BitConverter.ToUInt32(bytes, at + 4) is var end && end > volume) Id((uint)(end - at + size)).CopyTo(bytes, at + 4);
        File.WriteAllBytes(mod, [.. bytes[..(volume + size)], .. bytes[volume..]]);
        var (code, stdout, stderr) = Edit(mod, game, "--drop-master", "Full2.esm");
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED (Mod.esm holds the record ") && stdout.Contains(" twice, so its links can't be told apart from other values."), stdout + stderr);
    }

    /// <summary>A number in a script's text that takes the place of its length, so that Mutagen can't read the script when the search for links tries
    /// another number there.</summary>
    [Fact]
    public void A_number_in_a_size_stays()
    {
        using var game = WithMasters();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            var script = new ScriptEntry { Name = "H_Script" };
            script.Properties.Add(new ScriptStringProperty { Name = "Long", Data = "\0\u0002" + new string('a', 0x802 - 2) });   // its length and first letters are 02000802, another record of the plugin
            script.Properties.Add(new ScriptObjectProperty { Name = "Key", Object = new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory("000801:Mod.esm")) });
            b.Mod.Activators.AddNew("H_Box").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { script } };
        }, ["Full2.esm"]);
        var mod = Path.Combine(game.Data, "Mod.esm");
        var was = Field(mod, "H_Box", "VMAD");
        int text = was.AsSpan().IndexOf(Id(0x02000802)), link = was.AsSpan().LastIndexOf(Id(0x02000801));
        Assert.True(text > 0 && link > text);
        var log = New(game) + ".log";
        Kept(mod, game, "--drop-master", "Full2.esm", "--log", log);
        Assert.Contains("Mutagen can't read ", File.ReadAllText(log));
        Id(0x01000801).CopyTo(was, link);
        Assert.Equal(was, Field(New(game), "H_Box", "VMAD"));
    }

    /// <summary>The navmesh map's links move with a removed master. Another number in it, a corner's place here, is none and stays.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void A_navmesh_maps_links_follow_a_removed_master(PluginStyle style)
    {
        using var game = WithMasters();
        var mod = Map(game, style, ["Full2.esm"], number: 0x02000801);
        byte[] Number(string path) => Record(path, "M_Navi").Subrecords().First(s => s.Sig == "NVMI").Data[52..56];
        Assert.Equal(Id(0x02000801), Number(mod));
        var meant = InMap(game, mod);
        Kept(mod, game, "--drop-master", "Full2.esm");
        Assert.Equal(meant, InMap(game, New(game)));
        Assert.Equal(Id(0x02000801), Number(New(game)));
    }

    /// <summary>A number that crosses two values of an object's bounds, and is one of the plugin's records by chance, stays.</summary>
    [Fact]
    public void A_number_across_two_bounds_stays()
    {
        using var game = WithMasters();
        byte[] bounds = [0, 0, 0, 0, 0, 0, 0, 0x01, 0x08, 0, 0x02, .. new byte[13]];
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Mod.Activators.AddNew("H_Box").ObjectBounds = new ObjectBounds(); }, ["Full2.esm"], ("H_Box", "OBND", _ => bounds));
        var mod = Path.Combine(game.Data, "Mod.esm");
        Assert.Contains("left 1 look-alike value alone", Kept(mod, game, "--drop-master", "Full2.esm"));
        Assert.Equal(bounds, Field(New(game), "H_Box", "OBND"));
    }

    /// <summary>A light or medium plugin's own snap link in the full form moves with the full masters.</summary>
    [Theory]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void A_snap_link_in_the_full_form_follows_a_removed_master(PluginStyle style)
    {
        using var game = WithMasters();
        game.Mod("Mod.esm", style, b => { b.Fill(4); b.Ref().Scale = 2; }, ["Full2.esm"], ("B_Ref", "XSL1", _ => [.. Id(1), .. Id(0x02000801), .. Id(1), .. Id(9), .. Id(8)]));
        Kept(Path.Combine(game.Data, "Mod.esm"), game, "--drop-master", "Full2.esm");
        Assert.Equal([.. Id(1), .. Id(0x01000801), .. Id(1), .. Id(9), .. Id(8)], Field(New(game), "B_Ref", "XSL1"));
    }

    /// <summary>Such a link into the master is a use, also when the master has no such record.</summary>
    [Theory]
    [InlineData("XSL1", 0x01000801u)]
    [InlineData("XSL1", 0x01000FFFu)]
    [InlineData("XNSE", 0x01000801u)]
    [InlineData("XNSE", 0x01000FFFu)]
    public void A_master_that_such_a_field_names_cant_be_removed(string sig, uint number)
    {
        using var game = WithMasters();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Scale = 2; }, ["Full2.esm"], ("B_Ref", sig, _ => sig == "XNSE" ? Spline(("Start", number)) : [.. Id(1), .. Id(number), .. Id(1), .. Id(9), .. Id(8)]));
        var (code, stdout, stderr) = Edit(Path.Combine(game.Data, "Mod.esm"), game, "--drop-master", "Full2.esm");
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED") && stdout.Contains($"1 in REFR {sig} fields"), stdout + stderr);
    }

    /// <summary>The proof looks at snap links itself, and Mutagen at the object's other links.</summary>
    [Theory]
    [InlineData("XSL1", 7, "XSL1 field changed in more than the numbers of its links and voice files")]
    [InlineData("XLRL", 3, "changed in Location, and no edit touches it")]
    public void A_link_left_behind_fails_the_proof(string sig, int at, string why)
    {
        using var game = WithMasters();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Scale = 2; }, ["Full2.esm", "Starfield.esm"],
            ("B_Ref", "XSL1", own => [.. Id(1), .. Id(own | 0x801), .. Id(1), .. Id(9), .. Id(8)]), ("B_Ref", "XLRL", _ => Id(0x02000801)));
        EditProof.CorruptForTest = b => { b[b.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(sig)) + 6 + at]++; return b; };   // the old number again
        try { var stdout = Edit(Path.Combine(game.Data, "Mod.esm"), game, "--drop-master", "Full2.esm").Out; Assert.True(stdout.Contains(why), stdout); }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>A line can have a voice file number and a link of the plugin's own, and both move.</summary>
    [Fact]
    public void A_voice_file_number_and_a_link_follow_together()
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", PluginStyle.Full, ["Full2.esm"], "H_Voice", withLink: true);
        Kept(mod, game, "--drop-master", "Full2.esm");
        Assert.Equal(Meant(game, mod), Meant(game, New(game), "Mod.esm"));
        Assert.Equal(0x01000801u, BitConverter.ToUInt32(Field(New(game), "H_Voice", "CTDA"), 12));
    }

    [Fact]
    public void A_record_that_such_a_field_names_cant_be_removed()
    {
        foreach (var (record, sig, _) in Fields.Where(f => f.At is not []))
        {
            using var game = WithMasters();
            var mod = Make(game, "Mod.esm", PluginStyle.Full, only: record, voice: record == "H_Voice" ? 0x01000801u : 0);
            var (code, stdout, stderr) = Edit(mod, game, "--remove", "Mod_K1");
            if (sig == "TRDA") Assert.True(code == 0, stdout + stderr);   // the name of a voice file is no link
            else Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED") && stdout.Contains(record) && stdout.Contains(sig), $"{record} {sig}: {stdout}{stderr}");
        }
    }

    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void A_voice_file_number_follows_a_removed_master(PluginStyle style)
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", style, ["Full2.esm"], "H_Voice");
        Assert.Contains("; 1 voice file number has the new place of its plugin", Kept(mod, game, "--drop-master", "Full2.esm", "--set-text", "H_Voice", "--text", "Other words."));
        Assert.Equal(0x01ABCDEFu, BitConverter.ToUInt32(Field(New(game), "H_Voice", "TRDA"), 4));
        Assert.Equal(Meant(game, mod), Meant(game, New(game), "Mod.esm"));

        File.Delete(New(game));
        mod = Make(game, "Mod.esm", style, ["Full2.esm"], "H_Voice", voice: 0x01ABCDEF);
        Assert.Contains("TRDA field names a voice file of Full2.esm (ABCDEF)", Edit(mod, game, "--drop-master", "Full2.esm").Out);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>The proof looks at the voice file numbers itself, because Mutagen reads them as plain numbers.</summary>
    [Fact]
    public void A_voice_file_number_left_behind_fails_the_proof()
    {
        using var game = WithMasters();
        var mod = Make(game, "Mod.esm", PluginStyle.Full, ["Full2.esm"], "H_Voice");
        EditProof.CorruptForTest = b => { b[b.AsSpan().IndexOf(new byte[] { 0xEF, 0xCD, 0xAB, 0x01 }) + 3] = 2; return b; };
        try { Assert.Contains("H_Voice [000812:Mod.esm]'s TRDA field changed in more than the numbers of its links and voice files", Edit(mod, game, "--drop-master", "Full2.esm").Out); }
        finally { EditProof.CorruptForTest = null; }
    }

    [Fact]
    public void A_spline_in_another_layout_is_refused()
    {
        using var game = WithMasters();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Scale = 2; }, null, ("B_Ref", "XNSE", own => [.. Spline(("Start", own | 0x801)), 0]));
        var (code, stdout, stderr) = Edit(Path.Combine(game.Data, "Mod.esm"), game, "--add-master", "Full2.esm");
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED") && stdout.Contains("B_Ref") && stdout.Contains("XNSE"), stdout + stderr);
    }

    /// <summary>Two mods change one object, and the second one has the field. Its number is another one in the patch.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    public void Each_number_follows_into_a_patch(PluginStyle style)
    {
        foreach (var (sig, data) in new (string, Func<uint, byte[]>)[] { ("XNSE", own => Spline(("Start", own | 0x801), ("End", 0x801))), ("XSL1", own => [.. Id(1), .. Id(own | 0x801), .. Id(1), .. Id(9), .. Id(8)]), ("XWCN", _ => Id(3)) })
        {
            using var game = new Game();
            game.Mod("Early.esm", style, b => { b.Fill(4); b.Ref().Scale = 2; });
            game.Mod("Late.esm", style, b => { b.Fill(4); b.Ref().Position = new P3Float(1, 2, 3); }, null, ("B_Ref", sig, data));
            var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
            Assert.True(code == 0, stdout + stderr + game.Report);
            var (was, now) = (Field(Path.Combine(game.Data, "Late.esm"), "B_Ref", sig), game.Bytes("B_Ref", sig));
            var links = sig == "XNSE" ? new[] { 323 } : sig == "XSL1" ? [4] : [];
            foreach (var at in links)
            {
                Assert.Equal("Late.esm 000801", game.Link("B_Ref", sig, at));
                was.AsSpan(at, 4).CopyTo(now.AsSpan(at));
            }
            Assert.Equal(was, now);
        }
    }

    /// <summary>The mod's first master isn't the patch's, so Mutagen gives the counts another number.</summary>
    [Fact]
    public void A_count_stays_in_a_patch()
    {
        foreach (var (sig, data) in new (string, byte[])[] { ("XSL1", [.. Id(1), .. Id(0x02000801), .. Id(1), .. Id(9), .. Id(8)]), ("XWCN", Id(3)) })
        {
            using var game = new Game();
            game.Mod("Full2.esm", PluginStyle.Full, b => b.Fill(4));
            game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Scale = 2; });
            game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Position = new P3Float(1, 2, 3); }, ["Full2.esm"], ("B_Ref", sig, _ => data));
            SwapMasters(Path.Combine(game.Data, "Late.esm"));
            var (code, stdout, stderr) = game.Patch("Base.esm", "Full2.esm", "Early.esm", "Late.esm");
            Assert.True(code == 0, stdout + stderr + game.Report);
            var now = game.Bytes("B_Ref", sig);
            if (sig == "XSL1") { Assert.Equal("Late.esm 000801", game.Link("B_Ref", sig, 4)); data.AsSpan(4, 4).CopyTo(now.AsSpan(4)); }
            Assert.Equal(data, now);
        }
    }

    /// <summary>The copy needs only the mod's second master, which is the first one of the new file.</summary>
    [Fact]
    public void A_count_stays_in_a_copy()
    {
        using var game = WithMasters();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Scale = 2; }, ["Full2.esm"],
            ("B_Ref", "XSL1", own => [.. Id(1), .. Id(own | 0x801), .. Id(1), .. Id(9), .. Id(8)]), ("B_Ref", "XWCN", _ => Id(3)));
        var mod = Path.Combine(game.Data, "Mod.esm");
        SwapMasters(mod);
        Assert.Equal(["Full2.esm", "Base.esm"], GameData.HeaderMasters(mod));
        var (code, stdout, stderr) = Copy(game, "--record", "B_Ref");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["Base.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal([.. Id(1), .. Id(0x01000801), .. Id(1), .. Id(9), .. Id(8)], Field(New(game), "B_Ref", "XSL1"));
        Assert.Equal(Id(3), Field(New(game), "B_Ref", "XWCN"));
    }

    /// <summary>The last two bytes of one link and the two zeros after it read as the number of the record's other link, so a search for that number finds it in
    /// the middle of the first, also when Mutagen doesn't list that one (hidden). It counts only when the plugin's first master gets another place: in `copy` with --into or with Starfield.esm further down,
    /// in a patch, and in a sort.</summary>
    [Theory]
    [InlineData(0x02B714u, 0x000002u, false)]
    [InlineData(0x02B714u, 0x000002u, true)]
    [InlineData(0x08B714u, 0x0008B7u, false)]
    [InlineData(0x08B714u, 0x0008B7u, true)]
    public void Two_links_whose_numbers_overlap_are_right(uint big, uint small, bool hidden)
    {
        foreach (var how in new[] { "into", "copy", "patch", "sort" })
        {
            using var game = WithMasters();
            game.Mod("First.esm", PluginStyle.Full, b =>
            {
                foreach (var id in new[] { big, small }) b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = $"F_{id:X6}" });
            });
            // two mods change the recipe, for the patch
            game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(2); b.Top<ConstructibleObject>("B_Recipe").AmountProduced = 7; });
            game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<ConstructibleObject>("B_Recipe").Description = "Other words"; }, how is "copy" or "sort" ? ["First.esm", "Starfield.esm"] : ["First.esm"]);
            var mod = Path.Combine(game.Data, "Mod.esm");
            SwapMasters(mod);
            var raw = RawPlugin.Read(mod);
            var recipe = raw.Records().Single(r => PatchLinksTests.Edid(r) == "B_Recipe");
            var subs = recipe.Subrecords();
            int at = subs.FindIndex(s => s.Sig == "CTDA");
            // HasKeyword; with its alias flag Mutagen takes the parameter for a plain number
            subs[at] = ("CTDA", Condition(682, (byte)(hidden ? 2 : 0), big, 0));
            subs.Insert(at + 1, ("CTDA", Condition(682, 0, small, 0)));
            raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [recipe.FormId] = recipe.WithSubrecords(subs) });
            raw.Write(mod);
            if (how == "into") game.Mod("Mine.esm", PluginStyle.Full, b => b.Fill(2));
            var (code, stdout, stderr) = how switch
            {
                "patch" => game.Patch("Base.esm", "First.esm", "Early.esm", "Mod.esm"),
                "sort" => Edit(mod, game, "--sort-masters"),
                _ => Copy(game, ["--record", "B_Recipe", .. how == "into" ? new[] { "--into", Path.Combine(game.Data, "Mine.esm") } : []]),
            };
            var made = how == "patch" ? game.PatchFile : New(game);
            Assert.True(code == 0, $"{how}: {stdout}{stderr}");
            var read = Reader(game, made, null);
            Assert.Equal([$"First.esm {big:X6}", $"First.esm {small:X6}"], Record(made, "B_Recipe").Subrecords().Where(s => s.Sig == "CTDA").Select(s => read(BitConverter.ToUInt32(s.Data, 12))));
            Assert.True(GameData.HeaderMasters(made).IndexOf("First.esm") > 0);   // it moved
        }
    }

    /// <summary>Puts a plugin's second full master in front of its first: in the header, its record numbers, its group labels and the object's base.</summary>
    static void SwapMasters(string path)
    {
        var b = File.ReadAllBytes(path);
        static uint Swap(uint n) => (n >> 24) switch { 0 => n | 0x01000000, 1 => n & 0xFFFFFF, _ => n };
        var head = b[..(24 + BitConverter.ToInt32(b, 4))];
        var fields = Subrecords.Parse(head.AsSpan(24), out string? _);
        var at = fields.Select((f, i) => (f.Type, i)).Where(f => f.Type == "MAST").Select(f => f.i).ToList();
        (fields[at[0]], fields[at[1]]) = (fields[at[1]], fields[at[0]]);
        PluginEdit.PackFields(fields).CopyTo(head, 24);
        File.WriteAllBytes(path, PluginEdit.Rewrite(b, head, (rec, _) => new(Swap(rec.FormId), body =>
        {
            var f = Subrecords.Parse(body.ToArray(), out string? _);
            for (int i = 0; i < f.Count; i++) if (f[i].Type == "NAME" && rec.Sig == "REFR") f[i] = ("NAME", Id(Swap(BitConverter.ToUInt32(f[i].Data))));
            return PluginEdit.PackFields(f);
        }), (label, _) => Swap(label)));
    }

    /// <summary>Two mods change a line of a third one. The second one lists a master that the patch doesn't have before it, or has a voice file of
    /// its own for the line.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, false)]
    [InlineData(PluginStyle.Full, true)]
    [InlineData(PluginStyle.Medium, true)]
    [InlineData(PluginStyle.Light, true)]
    [InlineData(PluginStyle.Medium, true, false)]
    [InlineData(PluginStyle.Light, true, false)]
    public void A_voice_file_number_follows_into_a_patch(PluginStyle style, bool own, bool moves = true)
    {
        using var game = new Game();
        game.Mod("Full2.esm", PluginStyle.Full, b => b.Fill(4));
        Make(game, "Mid.esm", PluginStyle.Full, only: "H_Voice");
        void Over(string name, PluginStyle s, string[] masters, uint voice, Action<DialogResponses> change) => game.Mod(name, s, b =>
        {
            using var g = new GameData(game.Data);
            g.Open("Base.esm");
            var quest = (Quest)g.Open("Mid.esm").Quests.Single(q => q.EditorID == "H_Quest").DeepCopy();
            var topic = quest.DialogTopics.Single();
            topic.Responses.RemoveAll(r => r.EditorID != "H_Voice");
            var line = topic.Responses.Single();
            line.Responses[0].WEMFile = voice;
            change(line);
            b.Mod.Quests.Add(quest);
        }, masters);
        // when nothing else moves, the patch has Late.esm's full masters (the condition needs Base.esm), and the only plugin of its style is Late.esm
        var data = new HasKeywordConditionData();
        data.FirstParameter.Link.SetTo(FormKey.Factory("000801:Base.esm"));
        Over("Early.esm", moves ? PluginStyle.Full : style == PluginStyle.Light ? PluginStyle.Medium : PluginStyle.Light, ["Mid.esm"], 0x01ABCDEF, l => l.Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = data }));
        Over("Late.esm", style, moves ? ["Full2.esm", "Mid.esm"] : ["Mid.esm"], (moves ? 0x03000000u : 0x02000000) - (own ? 0 : 0x01000000u) | (own ? 0x801u : 0xABCDEF), l => l.Responses[0].Edits = "Soft.");
        var (code, stdout, stderr) = game.Patch("Base.esm", "Full2.esm", "Mid.esm", "Early.esm", "Late.esm");
        Assert.True(code == 0, stdout + stderr + game.Report);
        var masters = GameData.HeaderMasters(game.PatchFile);
        var number = BitConverter.ToUInt32(game.Bytes("H_Voice", "TRDA"), 4);
        Assert.Equal(own ? 0x801u : 0xABCDEFu, number & 0xFFFFFF);
        Assert.Equal(style switch { PluginStyle.Medium => 0xFDu, PluginStyle.Light => 0xFEu, _ => (uint)masters.IndexOf(own ? "Late.esm" : "Mid.esm") }, number >> 24);
        Assert.True(own || number >> 24 != 2, string.Join(", ", masters));   // it moved
        if (!moves) Assert.Equal(["Base.esm", "Mid.esm"], masters.Take(2));
    }

    /// <summary>A navmesh map with an entry whose traversals and place are bytes to Mutagen. Its second entry names an object, as leftovers in the
    /// game's own map do.</summary>
    static string Map(Game game, PluginStyle style, string[]? masters = null, uint number = 0)
    {
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(4);
            b.Ref().Scale = 2;
            uint own = (uint)(1 + (masters?.Length ?? 0)) << 24;
            foreach (var mesh in new[] { "000800:Mod.esm", b.Ref().FormKey.ToString() })
            {
                var end = SfModCheck.Tests.Bytes.Traversal(own | 0x800, own | 0x801);
                Id(own | 0x802).CopyTo(end, 4 + 4);           // the traversal's cell
                Id(0x801).CopyTo(end, 4 + 8);                 // its traversal record, a master's
                if (number != 0) Id(number).CopyTo(end, 4 + 12);
                Id(own | 0x803).CopyTo(end, 4 + 60 + 1 + 8);   // the parent cell
                if (b.Mod.NavigationMeshInfoMaps.Count == 0) b.Mod.NavigationMeshInfoMaps.AddNew("M_Navi");
                b.Mod.NavigationMeshInfoMaps.Single().MapInfos.Add(new NavigationMapInfo { NavigationMesh = new FormLink<INavigationMeshGetter>(FormKey.Factory(mesh)), Data = new byte[20], Unknown = end });
            }
        }, masters);
        return Path.Combine(game.Data, "Mod.esm");
    }

    static string[] InMap(Game game, string path)
    {
        var read = Reader(game, path, "Mod.esm");
        return [.. Record(path, "M_Navi").Subrecords().Where(s => s.Sig == "NVMI").SelectMany(s => new[] { 0, 44, 48, 92, 96, 109 }.Select(at => read(BitConverter.ToUInt32(s.Data, at))))];
    }

    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void A_navmesh_maps_links_follow(PluginStyle style)
    {
        using var game = WithMasters();
        var mod = Map(game, style, ["Starfield.esm", "Full2.esm"]);
        string[] rest = ["Mod.esm 000802", "Base.esm 000801", "Mod.esm 000800", "Mod.esm 000801", "Mod.esm 000803"], meant = ["Mod.esm 000800", .. rest, "Base.esm " + $"{Record(Path.Combine(game.Data, "Base.esm"), "B_Ref").FormId:X6}", .. rest];
        Assert.Equal(meant, InMap(game, mod));
        Kept(mod, game, "--sort-masters");
        Assert.Equal(meant, InMap(game, New(game)));

        File.Delete(New(game));
        Kept(mod, game, "--renumber", "A00");
        Assert.Equal(meant.Select(l => l.Replace("Mod.esm 0008", "Mod.esm 000A")), InMap(game, New(game)));

        File.Copy(New(game), mod, overwrite: true);
        File.Delete(New(game));
        Kept(mod, game, "--renumber", "800");
        Assert.Equal(meant, InMap(game, New(game)));
    }

    [Fact]
    public void Compacting_moves_the_same_links()
    {
        using var game = WithMasters();
        foreach (var navi in new[] { false, true })
        {
            var mod = navi ? Map(game, PluginStyle.Full) : Make(game, "Mod.esm", PluginStyle.Full);
            var meant = navi ? InMap(game, mod) : [.. Meant(game, mod)];
            Kept(mod, game, "--renumber", "11800");
            File.Move(New(game), mod, overwrite: true);
            Kept(mod, game, "--compact", "light", "--set-light");
            // a full plugin's own numbers keep the full form, which a light plugin's links may have
            Assert.Equal(meant, navi ? InMap(game, New(game)) : [.. Meant(game, New(game), "Mod.esm")]);
            File.Delete(New(game));
        }
    }

    [Fact]
    public void A_navmesh_map_is_named_by_redirect_remove_and_copy()
    {
        using var game = WithMasters();
        var mod = Map(game, PluginStyle.Full);
        Assert.Contains("NAVI M_Navi [000804:Mod.esm] still holds KYWD Mod_K1 [000801:Mod.esm] (NVMI)", Edit(mod, game, "--redirect", "Mod_K1=Mod_K2").Out);
        var removed = Edit(mod, game, "--remove", "Mod_K1").Out;
        Assert.True(removed.Contains("RESULT: REFUSED") && removed.Contains("NVMI"), removed);
        Assert.Contains("NAVI", Copy(game, "--record", "M_Navi").Stdout);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>The fields with a number to follow: the record, the field, and where in it.</summary>
    static readonly (string Record, string Sig, int[] At)[] Fields =
    [
        ("H_Snap", "XSL1", [4]), ("H_Spline", "XNSE", [323, 333]), ("H_Volume", "XVL2", [0, 4, 8, 12]), ("H_Water", "XWCN", []),
        ("H_QFirst", "CTDA", [12]), ("H_QSecond", "CTDA", [16]), ("H_QRun", "CTDA", [28]), ("H_LFirst", "CTDA", [12]), ("H_LSecond", "CTDA", [16]),
        ("H_LTopic", "TPIC", [0]), ("H_LLine", "TROI", [0]), ("H_Ench", "ENIT", [19]), ("H_Voice", "TRDA", [4]),
    ];

    internal static string Make(Game game, string name, PluginStyle style, string[]? masters = null, string? only = null, uint? voice = null, bool withLink = false)
    {
        game.Mod(name, style, b =>
        {
            b.Fill(4);
            var cell = new Cell(b.Mod) { EditorID = "H_Cell", Flags = Cell.Flag.IsInteriorCell };
            foreach (var r in new[] { "H_Snap", "H_Spline", "H_Volume", "H_Water" })
                cell.Temporary.Add(new PlacedObject(b.Mod) { EditorID = r, Base = new FormLink<IPlaceableObjectGetter>(FormKey.Factory("000800:Base.esm")), Scale = 1 });
            b.Mod.Cells.Add(new CellBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { cell } } } });
            static ConditionFloat Any() => new() { ComparisonValue = 1, Data = new GetDeadConditionData() };
            foreach (var q in new[] { "H_QFirst", "H_QSecond", "H_QRun" }) b.Mod.Quests.AddNew(q).DialogConditions.Add(Any());
            var quest = b.Mod.Quests.AddNew("H_Quest");
            var topic = new DialogTopic(b.Mod) { EditorID = "H_Topic", Quest = quest.ToLink<IQuestGetter>() };
            quest.DialogTopics.Add(topic);
            foreach (var l in new[] { "H_LFirst", "H_LSecond", "H_LTopic", "H_LLine", "H_Voice" })
            {
                var line = new DialogResponses(b.Mod) { EditorID = l };
                if (l is "H_LFirst" or "H_LSecond") line.Conditions.Add(Any());
                if (l == "H_Voice" && withLink)
                {
                    var data = new HasKeywordConditionData();
                    data.FirstParameter.Link.SetTo(FormKey.Factory("000801:" + name));
                    line.Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = data });
                }
                line.Responses.Add(new DialogResponse { ResponseText = "Words.", WEMFile = l == "H_Voice" ? voice ?? (uint)(1 + (masters?.Length ?? 0)) << 24 | 0xABCDEF : 0 });
                topic.Responses.Add(line);
            }
            b.Mod.ObjectEffects.AddNew("H_Ench").Name = "Ench";
        }, masters, [.. new (string Record, string Sig, Func<uint, byte[]> Data)[] {
        ("H_Snap", "XSL1", own => [.. Id(1), .. Id(own | 0x801), .. Id(1), .. Id(9), .. Id(8)]),
        ("H_Spline", "XNSE", own => Spline(("Start", own | 0x801), ("End", 0x801))),
        ("H_Volume", "XVL2", own => [.. Id(own | 0x801), .. Id(own | 0x801), .. Id(own | 0x801), .. Id(own | 0x801), .. new byte[69]]),
        ("H_Water", "XWCN", _ => Id(3)),
        ("H_QFirst", "CTDA", own => Condition(72, 2, own | 0x801, 0)), ("H_QSecond", "CTDA", own => Condition(72, 8, 3, own | 0x801)), ("H_QRun", "CTDA", own => Condition(46, 0, 0, 0, 4, own | 0x801)),
        ("H_LFirst", "CTDA", own => Condition(72, 2, own | 0x801, 0)), ("H_LSecond", "CTDA", own => Condition(72, 8, 3, own | 0x801)),
        ("H_LTopic", "TPIC", own => Id(own | 0x801)), ("H_LLine", "TROI", own => Id(own | 0x801)) }.Where(f => only == null || f.Record == only)]);
        if (only is not (null or "H_Ench")) return Path.Combine(game.Data, name);
        // the enchantment's base sits among other values
        var path = Path.Combine(game.Data, name);
        var raw = RawPlugin.Read(path);
        var ench = raw.Records().Single(r => PatchLinksTests.Edid(r) == "H_Ench");
        var subs = ench.Subrecords();
        int i = subs.FindIndex(s => s.Sig == "ENIT");
        var enit = (byte[])subs[i].Data.Clone();
        Id((ench.FormId & (style == PluginStyle.Light ? 0xFFFFF000 : 0xFFFF0000)) | 0x801).CopyTo(enit, 19);
        subs[i] = ("ENIT", enit);
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [ench.FormId] = ench.WithSubrecords(subs) });
        raw.Write(path);
        return path;
    }

    internal static byte[] Field(string path, string record, string sig) => Record(path, record).Subrecords().Single(s => s.Sig == sig).Data;

    /// <summary>What a number of a plugin names, such as "Base.esm 000801".</summary>
    /// <param name="self">the plugin's name in the text, when its file has another one</param>
    internal static Func<uint, string> Reader(Game game, string path, string? self)
    {
        var ids = Ids(game, path);
        return n => ids.Decode(n) is var (file, local, _) ? $"{(file == ids.Self ? self ?? file : file ?? "none")} {local:X6}" : "";
    }

    internal static IdMap Ids(Game game, string path)
    {
        var name = Path.GetFileName(path);
        Style StyleOf(string n) => RawHeader.Read(n == name ? path : Path.Combine(game.Data, n))!.Style;
        return new(name, StyleOf(name), GameData.HeaderMasters(path).Select(m => (m, StyleOf(m))));
    }

    /// <summary>Each field that is there: what its numbers name, and all its other bytes.</summary>
    static List<string> Meant(Game game, string path, string? self = null)
    {
        var (ids, read, meant) = (Ids(game, path), Reader(game, path, self), new List<string>());
        var full = ids.List(Style.Full);
        string VoiceOf(uint n) => $"{Voice}{(n >> 24 is var at && at < full.Count ? full[(int)at] : at == full.Count ? self ?? ids.Self : $"{at:X2}")} {n & 0xFFFFFF:X6}";
        var records = Records(path).ToLookup(r => PatchLinksTests.Edid(r) is var e && e.StartsWith("Zz_") ? e[3..] : e);
        foreach (var (record, sig, at) in Fields)
        {
            if (records[record].SingleOrDefault()?.Subrecords().Where(s => s.Sig == sig).Select(s => s.Data.ToArray()).FirstOrDefault() is not { } data) continue;
            var numbers = at.Select(p => sig == "TRDA" ? VoiceOf(BitConverter.ToUInt32(data, p)) : read(BitConverter.ToUInt32(data, p))).ToList();
            foreach (var p in at) data.AsSpan(p, 4).Clear();
            meant.Add($"{record} {sig}: {string.Join(", ", numbers)}; {Convert.ToHexString(data)}");
        }
        return meant;
    }
}
