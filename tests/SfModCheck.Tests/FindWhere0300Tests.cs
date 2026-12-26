// sf-mod-check 0.30.0 (Round 4 C1n): --where field names are checked against every record class that shares the
// signature. v0.29.0 checked one class only, so `find --type OMOD --where "MaxRank exists"` was refused although find
// prints MaxRank for a weapon mod. No game files are needed: the check runs on Mutagen's record classes.
using Xunit;

namespace SfModCheck.Tests;

public class FindWhere0300Tests
{
    static string? Check(string sig, string where)
    {
        var f = FindWhere.Parse(where, out var why);
        Assert.True(f != null, why);
        return FindWhere.Check(sig, [f!]);
    }

    [Theory]
    [InlineData("MaxRank exists")]
    [InlineData("DataName exists")]
    [InlineData("LevelTierScaledOffset exists")]
    public void A_weapon_mod_field_passes_the_OMOD_field_check(string where) => Assert.Null(Check("OMOD", where));

    [Fact]
    public void Every_object_mod_kind_is_a_class_of_OMOD()
    {
        var names = FindWhere.Classes.Value["OMOD"].Select(c => c.Name).ToList();
        Assert.Contains("WeaponModification", names);
        Assert.Contains("ArmorModification", names);
        Assert.True(names.Count >= 2, string.Join(", ", names));
    }

    [Fact]
    public void A_field_no_OMOD_class_has_is_still_refused_with_the_list_of_fields()
    {
        var why = Check("OMOD", "Nonsense exists");
        Assert.NotNull(why);
        Assert.StartsWith("OMOD has no field \"Nonsense\". Its fields: ", why);
        Assert.Contains("MaxRank", why);
    }

    [Fact]
    public void A_one_class_signature_keeps_its_own_fields_only()
    {
        Assert.Null(Check("MISC", "Value = 5"));
        Assert.NotNull(Check("MISC", "MaxRank exists"));
    }
}

/// <summary>A made-up plugin with one armor mod and one weapon mod (both classes have MaxRank, and neither has ObjectModificationTargetName).</summary>
public sealed class OmodWhereGame : Sandbox
{
    public readonly string Data;

    public OmodWhereGame()
    {
        Data = Sub("Data");
        var b = BuildKit.Plugin.New("OmodBase.esm", BuildKit.PluginStyle.Full, "test", "made-up object mods");
        b.ObjectModifications.Add(new Mutagen.Bethesda.Starfield.ArmorModification(b) { EditorID = "W_ArmorMod" });
        b.ObjectModifications.Add(new Mutagen.Bethesda.Starfield.WeaponModification(b) { EditorID = "W_WeaponMod" });
        using var g = new BuildKit.GameData(Data);
        BuildKit.PluginWriter.Write(b, Data, g, new BuildKit.WriteOptions { GapCheck = false, FixEffects = false });
    }

    public (int Code, string Stdout, string Stderr) Run(params string[] args)
    {
        var txt = Path.Combine(Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*OmodBase.esm"]);
        return ExeTests.RunSplit(["find", .. args, "--data", Data, "--plugins", txt, "--quiet"]);
    }
}

// 0.30.0 code review round 4: a record whose class lacks the field matched `!=`, though the README says a record that
// lacks the field doesn't match. Of the OMOD classes find reads, only the unknown-kind one has ObjectModificationTargetName,
// so "ObjectModificationTargetName != X" listed every armor and weapon mod.
public class FindWhere0300RunTests(OmodWhereGame game) : IClassFixture<OmodWhereGame>
{
    static List<string> Listed(string stdout) =>
        stdout.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("W_", StringComparison.Ordinal)).Select(l => l.Split(' ')[0]).ToList();

    [Theory]
    [InlineData("ObjectModificationTargetName != W_Nothing")]
    [InlineData("ObjectModificationTargetName exists")]
    public void A_record_whose_class_lacks_the_field_never_matches(string where)
    {
        var (code, stdout, stderr) = game.Run("--type", "OMOD", "--where", where);
        Assert.True(code == 1, $"exit {code}\n{stdout}{stderr}");
        Assert.Empty(Listed(stdout));
    }

    [Fact]
    public void Not_equals_still_lists_records_whose_class_has_the_field()
    {
        var (_, stdout, stderr) = game.Run("--type", "OMOD", "--where", "MaxRank != 3");
        Assert.Equal(["W_ArmorMod", "W_WeaponMod"], Listed(stdout));
    }
}
