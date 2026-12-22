// A full plugin's own records written past the end of its full-master list (0.36.0, Round 6 A1): `edit --set-light` and
// clean's light-slot verdict count them as the plugin's own, as check and Mutagen read them (IdMap.DecodeAsRead).
// Made-up plugins only; no game data.
using Xunit;

namespace SfModCheck.Tests;

public class PastEndLightSlotTests
{
    /// <summary>The clean plugin (one full, one medium and one light master) as a full plugin, with its first keyword's
    /// FormID at index 02. Its own index is 01, so 02 is past the end.</summary>
    static string PastEnd(World w, uint local) => w.Patch("pastend", b =>
    {
        Bytes.SetU32(b, 8, Bytes.U32(b, 8) & ~Flags.Light);
        var kw = Bytes.Items(b).First(i => !i.Group && i.Sig == "KYWD");
        Bytes.SetU32(b, kw.Off + 12, 0x02000000 | local);
        return b;
    });

    static Style StyleIn(World w, string name) => RawHeader.Read(Path.Combine(w.Dir, name))!.Style;

    [Fact]
    public void Set_light_is_refused_for_a_record_past_the_end_with_an_ID_outside_the_light_range()
    {
        using var w = new World();
        var p = PastEnd(w, 0x1000);
        var e = Assert.Throws<EditRefusedException>(() =>
            PluginEdit.Apply(File.ReadAllBytes(p), Path.GetFileName(p), n => StyleIn(w, n), new EditPlan { SetLight = true }, p));
        Assert.Contains("1 own record ", e.Reason);
        Assert.Contains("KYWD 001000", e.Reason);
    }

    [Theory]
    [InlineData(0x1000u, "compact", 1)]
    [InlineData(0x900u, "set-light", 0)]
    public void The_light_slot_verdict_counts_a_record_past_the_end(uint local, string verdict, int outside)
    {
        using var w = new World();
        var full = w.Patch("full", b => { Bytes.SetU32(b, 8, Bytes.U32(b, 8) & ~Flags.Light); return b; });
        var own = CleanReports.JudgeLight(File.ReadAllBytes(full), "full.esm", n => StyleIn(w, n)).OwnRecords;
        var j = CleanReports.JudgeLight(File.ReadAllBytes(PastEnd(w, local)), "pastend.esm", n => StyleIn(w, n));
        Assert.Equal((verdict, own, outside), (j.Verdict, j.OwnRecords, j.Outside));
    }
}
