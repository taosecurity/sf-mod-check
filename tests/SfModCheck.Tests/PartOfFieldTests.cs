// A partial copy that holds only part of a field Mutagen builds from several subrecords (0.36.0, CRIT s2 of 2026-12-22):
// an item's light layer without its mesh. `patch` took the whole field from it, wrote the item without its mesh and ended
// RESULT: OK. Made-up plugins only; no game data.
using System.Collections;
using System.Reflection;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class PartOfFieldTests
{
    const string Why = "(1 because a partial form holds only part of a field)";

    /// <summary>The run said in its RESULT line that a record was left out for this reason, the report names the field and
    /// what is missing, and no patch was written.</summary>
    static void Refused((string Folder, string Said) run, string reason)
    {
        Assert.Contains("1 records not built " + Why + ", 1 to do by hand (report: ", run.Said);
        Assert.Contains(reason, File.ReadAllText(Path.Combine(run.Folder, "patch-report.md")).Replace("\\", ""));
        Assert.False(File.Exists(Path.Combine(run.Folder, "ConflictPatch.esm")));
    }

    static MiscItem Item(FormKey key, string who) => new(key, StarfieldRelease.Starfield)
    {
        EditorID = "PF_Item", Name = who == "A" ? "A" : "Base",
        Model = new() { File = who == "Thin" ? "pf\\thin.nif" : "pf\\base.nif", LightLayer = who == "Thin" ? 9u : 7u },
    };

    [Theory]
    [InlineData("FLLD", "Model.File")]
    public void Patch_leaves_out_an_item_whose_partial_copy_holds_part_of_the_model(string held, string missing)
    {
        using var s = new Sandbox();
        Refused(PartialDefaultFieldTests.RunPatch(s, m => m.MiscItems, Item, "EDID", held),
            $"a partial form holds only part of Model: the copy in PdThin.esm leaves out {missing}, which PdC.esm's copy has");
    }

    static Weather DisabledClouds(FormKey key, string who)
    {
        var w = new Weather(key, StarfieldRelease.Starfield) { EditorID = who == "A" ? "PF_WeatherA" : "PF_Weather" };
        foreach (var c in w.Clouds) (c.Enabled, c.XSpeed, c.YSpeed, c.Colors, c.Alphas) = (false, who == "Thin" ? -0.1f : 0.1f, 0.1f, new(), new() { Day = 1 });
        return w;
    }

    /// <summary>0.36.1: every cloud layer is disabled (NAM1), and the partial copy holds the other four
    /// cloud subrecords. A left-out "disabled" counted as nothing, so the patch turned the layers on and said RESULT: OK.</summary>
    [Fact]
    public void A_partial_weather_that_leaves_out_the_disabled_cloud_layers_is_named_and_not_built()
    {
        using var s = new Sandbox();
        Refused(PartialDefaultFieldTests.RunPatch(s, m => m.Weathers, DisabledClouds, "RNAM", "QNAM", "PNAM", "JNAM"),
            "a partial form holds only part of Clouds: the copy in PdThin.esm leaves out Clouds[0].Enabled, Clouds[1].Enabled, ");
        var (code, o, e) = ExeTests.RunSplit(["find", "PF_Weather", "--full", "--data", Path.Combine(s.Dir, "Data"), "--plugins", Path.Combine(s.Dir, "Plugins.txt"), "--quiet"]);
        Assert.True(code == 0, o + e);
        Assert.Contains("held in part: Clouds: the partial form in PdThin.esm leaves out Clouds[0].Enabled, ", o);
        Assert.Contains("Enabled: (left out by the partial form in PdThin.esm; PdC.esm's copy has it)", o);
    }

}
