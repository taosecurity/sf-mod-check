// A partial copy that sets an optional field to 0 (0.36.0, Round 6 C1): `find --where` and `summary` read it as left out
// and used the earlier copy's value; `find --fields` has shown the 0 since 0.32.0. Made-up plugins only; no game data.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class PartialZeroFieldTests
{
    /// <summary>ZfBase.esm: location ZF_Loc with ActorFadeMult 2.5, and ZF_Kept with 3.5. ZfTop.esm: a partial copy of
    /// each; ZF_Loc's sets ActorFadeMult to 0, ZF_Kept's leaves it out.</summary>
    sealed class Set : Sandbox
    {
        public readonly string Data, Txt;

        public Set()
        {
            Data = Sub("Data");
            var b = Plugin.New("ZfBase.esm", PluginStyle.Full, "test", "made-up base");
            var loc = b.Locations.AddNew("ZF_Loc");
            loc.ActorFadeMult = 2.5f;
            var kept = b.Locations.AddNew("ZF_Kept");
            kept.ActorFadeMult = 3.5f;
            using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, new WriteOptions { GapCheck = false, FixEffects = false });
            using (var g = new GameData(Data))
            {
                g.Open("ZfBase.esm");
                var p = Plugin.New("ZfTop.esm", PluginStyle.Light, "test", "made-up partial copies");
                const int Partial = SfModCheck.Conflict.FieldCompare.PartialFormFlag;
                p.Locations.Add(new Location(loc.FormKey, StarfieldRelease.Starfield) { EditorID = "ZF_Loc", ActorFadeMult = 0f, MajorRecordFlagsRaw = Partial });
                p.Locations.Add(new Location(kept.FormKey, StarfieldRelease.Starfield) { EditorID = "ZF_Kept", MajorRecordFlagsRaw = Partial });
                PluginWriter.Write(p, Data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("ZfBase.esm")] });
            }
            Txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(Txt, ["*ZfBase.esm", "*ZfTop.esm"]);
        }

        public (int Code, string Out, string Err) Where(string filter) =>
            ExeTests.RunSplit(["find", "--type", "LCTN", "--where", filter, "--data", Data, "--plugins", Txt, "--quiet"]);
    }

    [Fact]
    public void Where_reads_the_zero_and_still_keeps_a_field_the_copy_leaves_out()
    {
        using var s = new Set();
        var (code, o, e) = s.Where("ActorFadeMult = 0");
        Assert.True(code == 0, o + e);
        Assert.Contains("ZF_Loc [", o);
        Assert.DoesNotContain("ZF_Kept [", o);
        (code, o, e) = s.Where("ActorFadeMult = 2.5");
        Assert.True(code == 1, o + e);
        (code, o, e) = s.Where("ActorFadeMult = 3.5");
        Assert.True(code == 0, o + e);
        Assert.Contains("ZF_Kept [", o);
    }

    [Fact]
    public void Summary_counts_the_zero_as_a_change_and_not_the_field_left_out()
    {
        using var s = new Set();
        var (code, o, e) = ExeTests.RunSplit("summary", Path.Combine(s.Data, "ZfTop.esm"), "--data", s.Data);
        Assert.True(code == 0, o + e);
        Assert.Contains("    LCTN ActorFadeMult: 1 override", o);
        Assert.Contains("ZF_Loc: 2.5 -> 0", o);
        Assert.DoesNotContain("3.5 ->", o);
    }
}
