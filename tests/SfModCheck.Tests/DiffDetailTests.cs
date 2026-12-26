// diff field detail (0.22.0 step 6, item G): each changed record gets triage's field-by-field lines (TriageDetail):
// changed values named, a reordered list and dropped translations named; unchanged records, noise and the summary
// lines stay as they were. Made-up plugins only.
using System.Text.Json.Nodes;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class DiffDetailTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Mod.esm (localized or not) with keywords 0x800 and 0x801, misc 0x810 (name, weight, value, keywords in
    /// the given order) and misc 0x811 that never changes.</summary>
    static string Build(Sandbox s, string sub, float weight = 1, int value = 5, bool swapKeywords = false, bool localized = false,
        string name = "Lucky Rock", int keywords = 2)
    {
        var mod = Plugin.New("Mod.esm", PluginStyle.Full, "test", "diff detail test", localized);
        var k1 = mod.Keywords.AddNew(new FormKey(mod.ModKey, 0x800)); k1.EditorID = "MOD_KwA";
        var k2 = mod.Keywords.AddNew(new FormKey(mod.ModKey, 0x801)); k2.EditorID = "MOD_KwB";
        var m = mod.MiscItems.AddNew(new FormKey(mod.ModKey, 0x810));
        m.EditorID = "MOD_Rock";
        m.Name = localized ? Localized.Text(name) : name;
        m.Weight = weight; m.Value = value;
        var kws = new List<IFormLinkGetter<IKeywordGetter>> { k1.ToLink<IKeywordGetter>(), k2.ToLink<IKeywordGetter>() };
        for (int i = 2; i < keywords; i++)
        {
            var k = mod.Keywords.AddNew(new FormKey(mod.ModKey, 0x900u + (uint)i)); k.EditorID = $"MOD_Kw{i}";
            kws.Add(k.ToLink<IKeywordGetter>());
        }
        if (swapKeywords) kws.Reverse();
        m.Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>>(kws);
        var same = mod.MiscItems.AddNew(new FormKey(mod.ModKey, 0x811));
        same.EditorID = "MOD_Same"; same.Weight = 3;
        var dir = s.Sub(sub);
        using var g = new GameData(s.Sub("data"));
        PluginWriter.Write(mod, dir, g, NoGap);
        return Path.Combine(dir, "Mod.esm");
    }

    static PluginDiff Diff(string a, string b)
    {
        var oi = RecordIndex.Build(a, _ => null, out var e1); Assert.Null(e1);
        var ni = RecordIndex.Build(b, _ => null, out var e2); Assert.Null(e2);
        var d = PluginDiff.Compare(oi!, ni!);
        DiffFields.Apply(d);
        return d;
    }

    [Fact]
    public void Changed_fields_are_named_with_their_values_and_unchanged_records_get_nothing()
    {
        using var s = new Sandbox();
        var d = Diff(Build(s, "a"), Build(s, "b", weight: 2, value: 9));
        var c = Assert.Single(d.Changed);   // MOD_Same and the keywords are unchanged
        Assert.Equal("MOD_Rock", c.New.EditorId);
        Assert.Equal(["Value", "Weight"], c.Fields.Order());
        Assert.Contains(c.Detail, x => x.Field == "Weight" && x.Line.Path == "Weight" && x.Line.Kind == TriageDetail.Changed && x.Line.Before == "1" && x.Line.After == "2");
        Assert.Contains(c.Detail, x => x.Field == "Value" && x.Line.Kind == TriageDetail.Changed && x.Line.Before == "5" && x.Line.After == "9");
        Assert.Equal(2, c.Detail.Count);
        Assert.Equal(0, c.DetailNotShown);
    }

    [Fact]
    public void A_reordered_list_is_named_once()
    {
        using var s = new Sandbox();
        var c = Assert.Single(Diff(Build(s, "a"), Build(s, "b", swapKeywords: true)).Changed);
        Assert.Equal(["Keywords"], c.Fields);
        var (field, line) = Assert.Single(c.Detail);
        Assert.Equal(("Keywords", "Keywords", TriageDetail.Reordered), (field, line.Path, line.Kind));
    }

    [Fact]
    public void Dropped_translations_are_named_beside_the_real_change()
    {
        using var s = new Sandbox();
        var c = Assert.Single(Diff(Build(s, "a", localized: true), Build(s, "b", weight: 2)).Changed);
        Assert.Equal(["Weight"], c.Fields);   // the field list is today's: the English text is the same
        Assert.Contains(c.Detail, x => x.Field == "Weight" && x.Line.Kind == TriageDetail.Changed);
        var name = Assert.Single(c.Detail, x => x.Field == "Name");
        Assert.Equal((TriageDetail.TranslationsDropped, "\"Lucky Rock\"", "\"Lucky Rock\""), (name.Line.Kind, name.Line.Before, name.Line.After));

        // the other way round: translations added
        var back = Assert.Single(Diff(Build(s, "c", weight: 2), Build(s, "d", localized: true)).Changed);
        Assert.Equal(TriageDetail.TranslationsAdded, Assert.Single(back.Detail, x => x.Field == "Name").Line.Kind);
    }

    [Fact]
    public void Noise_records_get_no_detail_and_stay_noise()
    {
        // the same record with only translations dropped: the English text is equal, so it stays noise as before
        using var s = new Sandbox();
        var d = Diff(Build(s, "a", localized: true), Build(s, "b"));
        Assert.DoesNotContain(d.Changed, c => c.New.EditorId == "MOD_Rock");
        Assert.Contains(d.Noise, c => c.New.EditorId == "MOD_Rock");
        Assert.All(d.Noise, c => Assert.Empty(c.Detail));
    }
}
