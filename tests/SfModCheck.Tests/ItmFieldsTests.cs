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

    /// <summary>Bytes that only look like the number of Early.esm's record in Early.esm and Extra.esm's in Late.esm: the end of a leveled
    /// list's link with the count after it, the end of a script property's name with its type, and an NPC's flags.</summary>
    [Theory]
    [InlineData("LVLO")]
    [InlineData("VMAD")]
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

    [Fact]
    public void A_float_in_such_a_field_isnt_taken_for_a_link()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<Hazard>("B_Hazard"); }, null, ("B_Hazard", "OPDS", _ => Id(0x3F000800)));
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<Hazard>("B_Hazard"); }, ["Early.esm"], ("B_Hazard", "OPDS", _ => Id(0x3F000800)));
        Assert.Equal(["B_Hazard"], Itms(game, "Late.esm", "Base.esm", "Early.esm", "Late.esm"));
    }

    static IFormLinkGetter<IKeywordGetter> Early(uint id) => new FormLink<IKeywordGetter>(new FormKey(ModKey.FromFileName("Early.esm"), id));
}
