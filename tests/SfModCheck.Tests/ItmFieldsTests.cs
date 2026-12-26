// 0.36.1: an override whose only change is in a field Mutagen doesn't know (a spell's MDOB, a hazard's OPDS) looked identical
// to its master version, so check, summary and conflict called it an ITM and clean removed it. Each test runs the built program.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class ItmFieldsTests
{
    static byte[] Id(uint id) => BitConverter.GetBytes(id);

    /// <summary>The records of a plugin that the four commands call ITMs, by EditorID; they must agree. clean's are the ones gone
    /// from its output.</summary>
    static List<string> Itms(Game game, string plugin, params string[] active)
    {
        var path = Path.Combine(game.Data, plugin);
        var records = RawPlugin.Read(path).Records().Select(PatchLinksTests.Edid).ToList();
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, active.Select(a => "*" + a));
        (int Code, string Out) Run(params string[] args)
        {
            var (code, stdout, stderr) = ExeTests.RunSplit([.. args, "--data", game.Data]);
            return (code, stdout + stderr);
        }

        var check = Run("check", path).Out;
        var byCheck = records.Where(e => check.Contains($"WARNING [itm] {e} [")).Order().ToList();
        Assert.Contains($"({byCheck.Count} ITM)", check);

        var (code, summary) = Run("summary", path);
        Assert.True(code == 0, summary);
        Assert.Matches($@"\b{byCheck.Count} ITMs?\b", ExeTests.ResultLine(summary));

        var folder = Path.Combine(game.Dir, "conflict-" + plugin);
        (code, var conflict) = Run("conflict", "--plugins", txt, "--out", folder);
        Assert.True(code == 0, conflict);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "conflicts.json")));
        var byConflict = json.RootElement.GetProperty("itms").EnumerateArray().Where(i => i.EnumerateObject().Any(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == plugin))
            .Select(i => i.EnumerateObject().Single(p => p.Name.Equals("editorID", StringComparison.OrdinalIgnoreCase)).Value.GetString()!).Order().ToList();
        Assert.Equal(byCheck, byConflict);

        folder = Path.Combine(game.Dir, "clean-" + plugin);
        (code, var clean) = Run("clean", path, "--out", folder);
        Assert.True(code == 0, clean);
        var cleaned = Path.Combine(folder, plugin);
        var left = File.Exists(cleaned) ? RawPlugin.Read(cleaned).Records().Select(PatchLinksTests.Edid).ToList() : records;
        Assert.Equal(byCheck, records.Except(left).Order().ToList());
        return byCheck;
    }

    static string Hex(string plugin, string record, string sig) => Convert.ToHexString(
        RawPlugin.Read(plugin).Records().Single(r => PatchLinksTests.Edid(r) == record).Subrecords().Single(s => s.Sig == sig).Data);

    [Theory]
    [InlineData("B_Spell", "MDOB")]
    [InlineData("B_Hazard", "OPDS")]
    public void A_change_in_a_field_mutagen_doesnt_know_is_no_itm(string record, string sig)
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            if (sig == "MDOB") b.Top<Spell>("B_Spell"); else b.Top<Hazard>("B_Hazard");
            b.Top<ObjectEffect>("B_Ench");   // the true ITM beside it
        }, null, (record, sig, own => Id(own | 0x801)));
        Assert.Equal(["B_Ench"], Itms(game, "Early.esm", "Base.esm", "Early.esm"));
        Assert.Equal("01080001", Hex(Path.Combine(game.Dir, "clean-Early.esm", "Early.esm"), record, sig));
    }

    /// <summary>Mutagen reads a reflection field over 65,535 bytes as empty, so a change in one looked like none. With the same
    /// bytes in both plugins the override is still an ITM.</summary>
    [Fact]
    public void A_change_in_a_field_mutagen_reads_as_empty_is_no_itm()
    {
        using var game = new Game();
        static void Weathers(PatchLinksTests.Builder b) { b.Fill(4); b.Top<WeatherSetting>("B_Weather"); b.Top<WeatherSetting>("B_Weather2"); }
        game.Mod("Early.esm", PluginStyle.Full, Weathers, null, ("B_Weather", "REFL", _ => Game.Refl(76000, 7)), ("B_Weather2", "REFL", _ => Game.Refl(76000, 7)));
        // the misc item's link keeps Early.esm a master
        game.Mod("Late.esm", PluginStyle.Full, b => { Weathers(b); b.Top<MiscItem>("B_Misc").Keywords = [Early(0x800)]; }, ["Early.esm"],
            ("B_Weather", "REFL", _ => Game.Refl(76000, 9)), ("B_Weather2", "REFL", _ => Game.Refl(76000, 7)));
        Assert.Equal(["B_Weather2"], Itms(game, "Late.esm", "Base.esm", "Early.esm", "Late.esm"));
    }

    /// <summary>0.37.0: Mutagen reads traversal flags 1 and 2 as 0 and a light layer 0F as 1. With the same value in both plugins the
    /// override is still an ITM, and so it is when the link in it has another number.</summary>
    [Theory]
    [InlineData("XTV2")]
    [InlineData("XLLD")]
    public void A_change_in_a_value_mutagen_reads_in_part_is_no_itm(string sig)
    {
        using var game = new Game();
        byte[] Value(uint v, uint link) => sig == "XTV2" ? Game.Traversal(v & 2, link) : Id(v);
        static void Refs(PatchLinksTests.Builder b) { b.Fill(4); b.Ref(); b.Ref("B_FarRef"); }
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Early.esm", PluginStyle.Full, Refs, null, ("B_Ref", sig, own => Value(1, own | 0x801)), ("B_FarRef", sig, own => Value(15, own | 0x801)));
        game.Mod("Late.esm", PluginStyle.Full, b =>
        {
            Refs(b);
            b.Top<MiscItem>("B_Misc").Keywords = [Early(0x800)];
            // changed, so clean keeps them when the object in them goes
            var world = b.Mod.Worldspaces.Single();
            world.Name = "Late";
            world.SubCells[0].Items[0].Items[0].Name = "Late";
        }, ["Extra.esm", "Early.esm"],
            ("B_Ref", sig, _ => Value(15, 0x02000801)), ("B_FarRef", sig, _ => Value(15, 0x02000801)));
        Assert.Equal(["B_FarRef"], Itms(game, "Late.esm", "Base.esm", "Extra.esm", "Early.esm", "Late.esm"));
        var (code, stdout, stderr) = ExeTests.RunSplit(["find", "B_Ref", "--versions", "--data", game.Data, "--plugins", Path.Combine(game.Dir, "Plugins.txt")]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains(sig == "XTV2" ? "XTV2 traversal flags: changed: 0x0 -> 0x2" : "XLLD: changed: 01000000 -> 0F000000", stdout);
    }

    /// <summary>0.37.1: Mutagen reads nothing of a traversal that starts with zeros, so a change of its link looked like none.</summary>
    [Fact]
    public void A_change_in_a_traversal_that_starts_with_zeros_is_no_itm()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref(); b.Top<ObjectEffect>("B_Ench"); }, null, ("B_Ref", "XTV2", _ => Game.ZeroTraversal(0x801)));
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref(); b.Top<MiscItem>("B_Misc").Keywords = [Early(0x800)]; }, ["Early.esm"], ("B_Ref", "XTV2", _ => Game.ZeroTraversal(0x802)));
        Assert.DoesNotContain("B_Ref", Itms(game, "Late.esm", "Base.esm", "Early.esm", "Late.esm"));
    }

    /// <summary>One link has two numbers in two plugins, and one number is two links: Early.esm is master 01 in its own file and
    /// 02 in Late.esm, where 01 is Extra.esm.</summary>
    [Theory]
    [InlineData(0x02000801u, true)]
    [InlineData(0x01000801u, false)]
    [InlineData(0x02000802u, false)]
    public void Such_a_field_is_compared_by_the_record_it_links_to(uint link, bool itm)
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<Spell>("B_Spell"); }, null, ("B_Spell", "MDOB", own => Id(own | 0x801)));
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<Spell>("B_Spell"); b.Top<ObjectEffect>("B_Ench"); }, ["Extra.esm", "Early.esm"], ("B_Spell", "MDOB", _ => Id(link)));
        Assert.Equal(itm ? ["B_Ench", "B_Spell"] : ["B_Ench"], Itms(game, "Late.esm", "Base.esm", "Extra.esm", "Early.esm", "Late.esm"));
    }

    /// <summary>0.37.1: a link Mutagen knows but keeps as bytes (DSDL, XSAD, reflection data) is the same number to it when the
    /// number is the same. Early.esm is master 01 in its own file and 02 in Late.esm, where 01 is Extra.esm.</summary>
    [Theory]
    [InlineData("B_Misc", "DSDL")]
    [InlineData("B_Ref", "XSAD")]
    [InlineData("B_Weather", "REFL")]
    public void The_same_number_for_another_mods_record_is_no_itm(string record, string sig)
    {
        using var game = new Game();
        byte[] Link(uint id) => sig switch { "XSAD" => [.. Id(id), .. new byte[13]], "REFL" => [.. Game.Refl(8, 0)[..^4], .. Id(id)], _ => Id(id) };
        void Records(PatchLinksTests.Builder b)
        {
            b.Fill(4);
            if (sig == "XSAD") b.Ref(); else if (sig == "REFL") b.Top<WeatherSetting>(record); else b.Top<MiscItem>(record);
        }
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Early.esm", PluginStyle.Full, Records, null, (record, sig, own => Link(own | 0x801)));
        // the spell's link keeps Early.esm a master
        game.Mod("Late.esm", PluginStyle.Full, b => { Records(b); b.Top<Spell>("B_Spell").Keywords = [Early(0x800)]; b.Top<ObjectEffect>("B_Ench"); }, ["Extra.esm", "Early.esm"],
            (record, sig, _ => Link(0x01000801)));
        string[] active = ["Base.esm", "Extra.esm", "Early.esm", "Late.esm"];
        Assert.Equal(["B_Ench"], Itms(game, "Late.esm", active));

        var path = Path.Combine(game.Data, "Late.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit(["summary", path, "--data", game.Data]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Matches($@"{record}: 000801:Early\.esm( 0+)? -> 000801:Extra\.esm", stdout);   // a ship arrival has 13 bytes after its link
    }

    /// <summary>A link Mutagen reads that keeps its number and names another mod's record is one change, not two (0.37.1, code
    /// review round 12): a patch that takes one mod's keyword over another's, each the first record of its plugin. A link that
    /// Mutagen gives as a number still gets its line beside it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Find_versions_shows_a_changed_link_with_the_same_number_once(bool alsoBytes)
    {
        using var game = new Game();
        void Records(PatchLinksTests.Builder b, string keywordOf)
        {
            b.Fill(4);
            b.Top<MiscItem>("B_Misc").Keywords = [new FormLink<IKeywordGetter>(new FormKey(ModKey.FromFileName(keywordOf), 0x800))];
        }
        (string, string, Func<uint, byte[]>)[] bytes = alsoBytes ? [("B_Misc", "DSDL", _ => Id(0x01000801))] : [];
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Early.esm", PluginStyle.Full, b => Records(b, "Early.esm"), null, bytes);
        game.Mod("Late.esm", PluginStyle.Full, b => Records(b, "Extra.esm"), ["Extra.esm", "Early.esm"], bytes);
        foreach (var plugin in new[] { "Early.esm", "Late.esm" }) Assert.Equal("00080001", Hex(Path.Combine(game.Data, plugin), "B_Misc", "KWDA"));
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*Extra.esm", "*Early.esm", "*Late.esm"]);
        var (code, stdout, stderr) = ExeTests.RunSplit(["find", "B_Misc", "--versions", "--data", game.Data, "--plugins", txt]);
        Assert.True(code == 0, stdout + stderr);
        var late = stdout.Replace("\r", "")[stdout.Replace("\r", "").IndexOf("Late.esm (winner)", StringComparison.Ordinal)..];
        Assert.StartsWith($"Late.esm (winner): built on Early.esm, {(alsoBytes ? "2 changes\n         Destructible.DSDL: changed: 000801:Early.esm -> 000801:Extra.esm" : "1 change")}\n"
            + "         Keywords[0]: changed: 000800:Early.esm -> 000800:Extra.esm\nRESULT: ", late);
    }

    /// <summary>The number of the same record is no change in such a field. Nor is a number that is no record's in bytes that nothing calls a link.</summary>
    [Theory]
    [InlineData("DSDL", 0x00000801u)]   // Base.esm is master 00 in both
    [InlineData("REFL", 0x00000801u)]
    [InlineData("REFL", 0x01000FFFu)]   // no plugin has a record 000FFF
    [InlineData("REFL", 0x01000005u)]
    public void The_same_number_with_the_same_meaning_is_still_an_itm(string sig, uint number)
    {
        using var game = new Game();
        var record = sig == "REFL" ? "B_Weather" : "B_Misc";
        byte[] Link(uint _) => sig == "REFL" ? [.. Game.Refl(8, 0)[..^4], .. Id(number)] : Id(number);
        void Records(PatchLinksTests.Builder b) { b.Fill(4); if (sig == "REFL") b.Top<WeatherSetting>(record); else b.Top<MiscItem>(record); }
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Early.esm", PluginStyle.Full, Records, null, (record, sig, Link));
        game.Mod("Late.esm", PluginStyle.Full, Records, ["Extra.esm", "Early.esm"], (record, sig, Link));
        Assert.Equal([record], Itms(game, "Late.esm", "Base.esm", "Extra.esm", "Early.esm", "Late.esm"));
    }

    /// <summary>Bytes that only look like the number of Early.esm's record in Early.esm and Extra.esm's in Late.esm: the end of a leveled
    /// list's link with the count after it, the end of a script property's name with its type, and an NPC's flags.</summary>
    [Theory]
    [InlineData("LVLO")]
    [InlineData("VMAD")]
    [InlineData("ACBS")]
    public void Bytes_across_two_values_are_no_other_record(string sig)
    {
        using var game = new Game();
        var early = ModKey.FromFileName("Early.esm");
        void Records(PatchLinksTests.Builder b)
        {
            b.Fill(4);
            var key = new FormKey(early, 0x900);
            if (sig == "LVLO")
                b.Mod.LeveledItems.Add(new LeveledItem(key, StarfieldRelease.Starfield) { EditorID = "E_Record",
                    Entries = [new LeveledItemEntry { Level = 1, Count = 1, Reference = new FormLink<IItemGetter>(new FormKey(ModKey.FromFileName("Base.esm"), 0x0801CD)) }] });
            else if (sig == "ACBS") b.Mod.Npcs.Add(new Npc(key, StarfieldRelease.Starfield) { EditorID = "E_Record" });
            else
                b.Mod.MiscItems.Add(new MiscItem(key, StarfieldRelease.Starfield) { EditorID = "E_Record", VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [
                    new ScriptEntry { Name = "S", Properties = [new ScriptObjectProperty { Name = "EnemyType", Flags = ScriptProperty.Flag.Edited, Object = Early(0x800).FormKey.ToLink<IStarfieldMajorRecordGetter>() }] }] } });
        }
        (string, string, Func<uint, byte[]>)[] bytes = sig == "ACBS" ? [("E_Record", sig, _ => [.. new byte[11], .. Id(0x01000801), 0])] : [];
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Early.esm", PluginStyle.Full, b => { Records(b); b.Mod.Keywords.Add(new Keyword(new FormKey(early, 0x016570), StarfieldRelease.Starfield) { EditorID = "E_Far" }); }, null, bytes);
        game.Mod("Late.esm", PluginStyle.Full, Records, ["Extra.esm", "Early.esm"], bytes);
        var number = Convert.ToHexString(Id(sig == "VMAD" ? 0x01016570u : 0x01000801u));
        foreach (var plugin in new[] { "Early.esm", "Late.esm" }) Assert.Contains(number, Hex(Path.Combine(game.Data, plugin), "E_Record", sig));
        Assert.Equal(["E_Record"], Itms(game, "Late.esm", "Base.esm", "Extra.esm", "Early.esm", "Late.esm"));
    }

    /// <summary>0.5001 is 3F000800 as bytes, which reads as the first record of whichever plugin holds it. It is no link.</summary>
    /// <summary>0.37.1: a navmesh's corners 8, 1 (NVNM) and its triangle numbers 0800, 0100 (MNAM) read as 01000800, Early.esm's first keyword
    /// in Early.esm and Extra.esm's in Late.esm.</summary>
    [Theory]
    [InlineData("NVNM")]
    [InlineData("MNAM")]
    public void Corners_of_a_navmesh_are_no_other_record(string sig)
    {
        using var game = new Game();
        void Records(PatchLinksTests.Builder b)
        {
            b.Fill(4);
            var n = b.Navm();
            if (sig == "MNAM") n.PreCutMapEntries = [new PreCutMapEntry { Reference = new FormLink<IStarfieldMajorRecordGetter>(b.Ref().FormKey), Triangles = [0x800, 0x100] }];
            else n.NavmeshGeometry = PatchLinksTests.Mesh(((ICellNavmeshParentGetter)n.NavmeshGeometry!.Parent).Parent.FormKey, 3);
        }
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        game.Mod("Early.esm", PluginStyle.Full, Records);
        game.Mod("Late.esm", PluginStyle.Full, b => { Records(b); b.Ref().Scale = 5; }, ["Extra.esm", "Early.esm"]);   // the ref keeps the cell
        foreach (var plugin in new[] { "Early.esm", "Late.esm" }) Assert.Contains("00080001", Hex(Path.Combine(game.Data, plugin), "B_Navm", sig));
        Assert.Equal(["B_Navm"], Itms(game, "Late.esm", "Base.esm", "Extra.esm", "Early.esm", "Late.esm"));
    }

    [Fact]
    public void A_float_in_such_a_field_isnt_taken_for_a_link()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<Hazard>("B_Hazard"); }, null, ("B_Hazard", "OPDS", _ => Id(0x3F000800)));
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<Hazard>("B_Hazard"); }, ["Early.esm"], ("B_Hazard", "OPDS", _ => Id(0x3F000800)));
        Assert.Equal(["B_Hazard"], Itms(game, "Late.esm", "Base.esm", "Early.esm", "Late.esm"));
    }

    [Fact]
    public void Leaving_such_a_field_out_is_a_change_too()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<Spell>("B_Spell"); }, null, ("B_Spell", "MDOB", own => Id(own | 0x801)));
        // the misc item's link keeps Early.esm a master: without it the spell is Base.esm's, an ITM
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<Spell>("B_Spell"); b.Top<ObjectEffect>("B_Ench"); b.Top<MiscItem>("B_Misc").Keywords = [Early(0x800)]; }, ["Early.esm"]);
        Assert.Equal(["B_Ench"], Itms(game, "Late.esm", "Base.esm", "Early.esm", "Late.esm"));
    }

    /// <summary>Such an override is no ITM, so summary has to count it as changed (code review round 4).</summary>
    [Fact]
    public void Summary_lists_such_a_change()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<Spell>("B_Spell"); b.Top<ObjectEffect>("B_Ench"); }, null, ("B_Spell", "MDOB", own => Id(own | 0x801)));
        var (code, stdout, stderr) = ExeTests.RunSplit(["summary", Path.Combine(game.Data, "Early.esm"), "--data", game.Data]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains(", 1 ITM, 1 field changed in 1 override", ExeTests.ResultLine(stdout));
        Assert.Matches(@"(?m)^    SPEL MDOB: 1 override\r?\n      \w{6}:Base.esm B_Spell: null -> 01080001\r?$", stdout);
    }

    /// <summary>One record whose last field runs past its end stopped conflict, and check's whole ITM step (code review round
    /// 4). It is named, never called an ITM, and the true ITM beside it is found.</summary>
    [Fact]
    public void A_damaged_record_is_named_and_the_rest_is_compared()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<Spell>("B_Spell"); b.Top<ObjectEffect>("B_Ench"); });
        game.Damage("Early.esm", "B_Spell");
        Assert.Equal(["B_Ench"], Itms(game, "Early.esm", "Base.esm", "Early.esm"));
        var path = Path.Combine(game.Data, "Early.esm");
        Assert.Contains("1 override(s) couldn't be compared with their master version", ExeTests.RunSplit(["check", path, "--data", game.Data]).Stdout);
        var summary = ExeTests.RunSplit(["summary", path, "--data", game.Data]).Stdout;
        Assert.Contains("1 override couldn't be compared with the master version", summary);
        Assert.DoesNotContain("no master version", summary);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(game.Dir, "conflict-Early.esm", "conflicts.json")));
        Assert.Matches(@"Early\.esm: spell B_Spell \[\w{6}:Base\.esm\] may be an ITM, but its stored fields can't be compared", string.Join("\n", json.RootElement.GetProperty("Errors").EnumerateArray().Select(e => e.GetString())));
    }

    static IFormLinkGetter<IKeywordGetter> Early(uint id) => new FormLink<IKeywordGetter>(new FormKey(ModKey.FromFileName("Early.esm"), id));
}
