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
