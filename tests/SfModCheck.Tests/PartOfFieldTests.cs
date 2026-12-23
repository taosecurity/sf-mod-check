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
    [InlineData("MODL", "Model.LightLayer")]
    public void Patch_leaves_out_an_item_whose_partial_copy_holds_part_of_the_model(string held, string missing)
    {
        using var s = new Sandbox();
        Refused(PartialDefaultFieldTests.RunPatch(s, m => m.MiscItems, Item, "EDID", held),
            $"a partial form holds only part of Model: the copy in PdThin.esm leaves out {missing}, which PdC.esm's copy has");
    }

    [Fact]
    public void Patch_uses_a_model_that_a_partial_copy_holds_whole()
    {
        using var s = new Sandbox();
        var item = PartialDefaultFieldTests.PatchOf(s, m => m.MiscItems, Item, "EDID", "MODL", "FLLD");
        Assert.Equal(("A", 9u), (item.Name?.String, item.Model?.LightLayer));
        Assert.EndsWith("thin.nif", item.Model!.File.GivenPath);
    }

    /// <summary>The same field in a plugin before the last full copy: its value may be the one to forward.</summary>
    [Fact]
    public void Patch_leaves_out_an_item_whose_older_partial_copy_holds_part_of_the_model()
    {
        using var s = new Sandbox();
        PartialDefaultFieldTests.RunPatch(s, m => m.MiscItems, Item, "EDID", "FLLD");
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*PdBase.esm", "*PdA.esm", "*PdThin.esm", "*PdC.esm"]);
        var output = Path.Combine(s.Dir, "patch2");
        var (code, o, e) = ExeTests.RunSplit(["patch", "--data", Path.Combine(s.Dir, "Data"), "--plugins", txt, "--quiet", "--out", output]);
        Assert.True(code == 2, o + e);
        Refused((output, o + e), "the copy in PdThin.esm leaves out Model.File, which PdA.esm's copy has");
    }

    /// <summary>0.36.1: a run that left out a record to do by hand still writes the patch with the rest, gives the number in
    /// its RESULT line and ends with exit code 2 (0.36.0: 0). The same mods without that record end with 0.</summary>
    [Fact]
    public void Patch_writes_the_rest_and_ends_with_exit_code_2_when_it_left_out_a_record()
    {
        using var s = new Sandbox();
        PartialDefaultFieldTests.RunPatch(s, m => m.MiscItems, Item, "EDID", "FLLD");
        var data = Path.Combine(s.Dir, "Data");
        string[] others = ["PdTwo.esm", "PdTwoA.esm", "PdTwoB.esm"];
        foreach (var file in others)
        {
            var m = Plugin.New(file, PluginStyle.Full, "test", "made-up");
            m.MiscItems.Set(new MiscItem(FormKey.Factory("000800:PdTwo.esm"), StarfieldRelease.Starfield)
                { EditorID = "PF_Two", Value = file == "PdTwoA.esm" ? 10 : 1, Weight = file == "PdTwoB.esm" ? 2 : 1 });
            using var g = new GameData(data);
            if (file != "PdTwo.esm") g.Open("PdTwo.esm");
            PluginWriter.Write(m, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        }

        (int Code, string Result) Patch(string folder, IEnumerable<string> plugins)
        {
            var txt = Path.Combine(s.Dir, folder + ".txt");
            File.WriteAllLines(txt, plugins.Select(p => "*" + p));
            var output = Path.Combine(s.Dir, folder);
            var (code, o, e) = ExeTests.RunSplit(["patch", "--data", data, "--plugins", txt, "--quiet", "--out", output]);
            Assert.True(File.Exists(Path.Combine(output, "ConflictPatch.esm")), o + e);
            using var game = new GameData(data, [output]);
            var item = Assert.Single(game.Open("ConflictPatch.esm").MiscItems);
            Assert.Equal(("PF_Two", 10, 2f), (item.EditorID, item.Value, item.Weight));
            return (code, ExeTests.ResultLine(o));
        }

        var (code, result) = Patch("both", ["PdBase.esm", "PdA.esm", "PdC.esm", "PdThin.esm", .. others]);
        Assert.StartsWith("RESULT: OK, patch ", result);
        Assert.Contains("1 record not built " + Why + ", 1 to do by hand, ", result);
        Assert.Equal(2, code);

        (code, result) = Patch("rest", others);
        Assert.StartsWith("RESULT: OK, patch ", result);
        Assert.Contains("0 records not built, ", result);
        Assert.DoesNotContain("by hand", result);
        Assert.Equal(0, code);
    }

    [Fact]
    public void Patch_leaves_out_a_worldspace_whose_partial_copy_holds_the_parent_without_its_flags()
    {
        using var s = new Sandbox();
        Refused(PartialDefaultFieldTests.RunPatch(s, m => m.Worldspaces, (key, who) => new Worldspace(key, StarfieldRelease.Starfield)
        {
            EditorID = who == "A" ? "PF_WorldA" : "PF_World",
            Parent = new() { Worldspace = FormKey.Factory(who == "Thin" ? "000A51:PdBase.esm" : "000A50:PdBase.esm").ToLink<IWorldspaceGetter>(), Flags = (WorldspaceParent.Flag)3 },
        }, "WNAM"), "the copy in PdThin.esm leaves out Parent.Flags, which PdC.esm's copy has");
    }

    /// <summary>Only the cloud speeds of a weather: its 32 cloud layers are always there in Mutagen, so each one's parts
    /// count.</summary>
    [Fact]
    public void Patch_leaves_out_a_weather_whose_partial_copy_holds_only_the_cloud_speeds()
    {
        using var s = new Sandbox();
        var (folder, said) = PartialDefaultFieldTests.RunPatch(s, m => m.Weathers, (key, who) =>
        {
            var w = new Weather(key, StarfieldRelease.Starfield) { EditorID = who == "A" ? "PF_WeatherA" : "PF_Weather" };
            foreach (var c in w.Clouds) (c.Enabled, c.XSpeed, c.YSpeed, c.Alphas) = (true, 1, 1, new() { Sunrise = 1, Day = 1, Sunset = 1, Night = 1 });
            return w;
        }, "RNAM", "QNAM");
        Assert.Contains("not built " + Why, said);
        Assert.Contains("a partial form holds only part of Clouds: the copy in PdThin.esm leaves out Clouds", File.ReadAllText(Path.Combine(folder, "patch-report.md")).Replace("\\", ""));
    }

    static Weather DisabledClouds(FormKey key, string who)
    {
        var w = new Weather(key, StarfieldRelease.Starfield) { EditorID = who == "A" ? "PF_WeatherA" : "PF_Weather" };
        foreach (var c in w.Clouds) (c.Enabled, c.XSpeed, c.YSpeed, c.Colors, c.Alphas) = (false, who == "Thin" ? -0.1f : 0.1f, 0.1f, new(), new() { Day = 1 });
        return w;
    }

    /// <summary>0.36.1 (check CR11, case w1): every cloud layer is disabled (NAM1), and the partial copy holds the other four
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

    [Fact]
    public void Patch_uses_the_disabled_cloud_layers_a_partial_weather_holds_whole()
    {
        using var s = new Sandbox();
        var w = PartialDefaultFieldTests.PatchOf(s, m => m.Weathers, DisabledClouds, "RNAM", "QNAM", "PNAM", "JNAM", "NAM1");
        Assert.Equal("PF_WeatherA", w.EditorID);
        Assert.All(w.Clouds, c => Assert.Equal((false, -0.1f), (c.Enabled, MathF.Round(c.XSpeed!.Value, 1))));
    }

    /// <summary>The other field with a number that may be missing: a package's idle timer (IDLT). An earlier copy's 0 is a
    /// value too, and so is a 0 that the partial copy sets.</summary>
    [Fact]
    public void A_packages_idle_timer_of_0_counts_as_a_value_in_either_copy()
    {
        static Func<FormKey, string, Package> With(float before, float thin) => (key, who) => new Package(key, StarfieldRelease.Starfield)
        {
            EditorID = who == "A" ? "PF_PackA" : "PF_Pack",
            IdleAnimations = new() { Type = PackageIdles.Types.Random, TimerSetting = who == "Thin" ? thin : before, Animations = [FormKey.Factory("000A60:PdBase.esm").ToLink<IIdleAnimationGetter>()] },
        };
        using var left = new Sandbox();
        Refused(PartialDefaultFieldTests.RunPatch(left, m => m.Packages, With(0, 0), "PKDT", "PKCU", "IDLF", "IDLC", "IDLA"),
            "the copy in PdThin.esm leaves out IdleAnimations.TimerSetting, which PdC.esm's copy has");
        using var set = new Sandbox();
        var p = PartialDefaultFieldTests.PatchOf(set, m => m.Packages, With(5, 0), "PKDT", "PKCU", "IDLF", "IDLC", "IDLT", "IDLA");
        Assert.Equal(("PF_PackA", 0f), (p.EditorID, p.IdleAnimations?.TimerSetting));
    }

    /// <summary>A map marker with only its flags, on an object placed in a cell. Its cell isn't needed then either.</summary>
    [Fact]
    public void Patch_leaves_out_a_placed_object_whose_partial_copy_holds_part_of_the_map_marker()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        string[] files = ["PdBase.esm", "PdA.esm", "PdC.esm", "PdThin.esm"];
        foreach (var file in files)
        {
            var m = Plugin.New(file, PluginStyle.Full, "test", "made-up");
            var thin = file == "PdThin.esm";
            var cell = new Cell(FormKey.Factory("000801:PdBase.esm"), StarfieldRelease.Starfield) { EditorID = "PF_Cell", Flags = Cell.Flag.IsInteriorCell };
            cell.Persistent.Add(new PlacedObject(FormKey.Factory("000800:PdBase.esm"), StarfieldRelease.Starfield)
            {
                EditorID = file == "PdA.esm" ? "PF_RefA" : "PF_Ref", MajorRecordFlagsRaw = 0x400 | (thin ? FieldCompare.PartialFormFlag : 0),
                MapMarker = new() { Flags = (PlacedObjectMapMarker.Flag)(thin ? 1 : 3), Name = "Town", Type = 12 },
            });
            m.Cells.Add(new CellBlock
            {
                BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
                SubBlocks = new ExtendedList<CellSubBlock> { new() { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { cell } } },
            });
            using var g = new GameData(data);
            if (file != "PdBase.esm") g.Open("PdBase.esm");
            PluginWriter.Write(m, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        }
        PartialDefaultFieldTests.KeepOnly(Path.Combine(data, "PdThin.esm"), "XMRK", "FNAM");
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, files.Select(f => "*" + f));
        var output = Path.Combine(s.Dir, "patch");
        var (code, o, e) = ExeTests.RunSplit(["patch", "--data", data, "--plugins", txt, "--quiet", "--out", output]);
        Assert.True(code == 2, o + e);
        Refused((output, o + e), "a partial form holds only part of MapMarker: the copy in PdThin.esm leaves out MapMarker.Name, MapMarker.Type, which PdC.esm's copy has");
    }

    [Fact]
    public void Find_says_which_parts_a_partial_copy_leaves_out()
    {
        using var s = new Sandbox();
        PartialDefaultFieldTests.RunPatch(s, m => m.MiscItems, Item, "EDID", "FLLD");
        string[] find = ["find", "PF_Item", "--data", Path.Combine(s.Dir, "Data"), "--plugins", Path.Combine(s.Dir, "Plugins.txt"), "--quiet"];
        var (code, o, e) = ExeTests.RunSplit([.. find, "--full"]);
        Assert.True(code == 0, o + e);
        Assert.Contains("held in part: Model: the partial form in PdThin.esm leaves out Model.File, which PdC.esm's copy has", o);
        Assert.Contains("File: (left out by the partial form in PdThin.esm; PdC.esm's copy has it)", o);
        Assert.Contains("LightLayer: 9", o);
        (code, o, e) = ExeTests.RunSplit([.. find, "--json"]);
        Assert.True(code == 0, o + e);
        var part = Assert.Single(JsonDocument.Parse(o).RootElement.GetProperty("matches")[0].GetProperty("heldInPart").EnumerateArray());
        Assert.Equal(("Model", "PdThin.esm", "Model.File", "PdC.esm"), (part.GetProperty("field").GetString(), part.GetProperty("plugin").GetString(),
            part.GetProperty("leavesOut").GetString(), part.GetProperty("heldBy").GetString()));
    }

    /// <summary>A second partial copy after RunPatch's, which the game uses last: find's text for the item then.</summary>
    static string FindWithSecondPartial(Sandbox s, params string[] keep)
    {
        PartialDefaultFieldTests.RunPatch(s, m => m.MiscItems, Item, "EDID", "FLLD");
        var data = Path.Combine(s.Dir, "Data");
        var m = Plugin.New("PdLast.esm", PluginStyle.Full, "test", "made-up");
        var r = Item(FormKey.Factory("000800:PdBase.esm"), "Last");
        r.MajorRecordFlagsRaw = FieldCompare.PartialFormFlag;
        r.Model!.File = "pf\\last.nif";
        m.MiscItems.Set(r);
        using (var g = new GameData(data))
        {
            g.Open("PdBase.esm");
            PluginWriter.Write(m, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        }
        PartialDefaultFieldTests.KeepOnly(Path.Combine(data, "PdLast.esm"), keep);
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.AppendAllLines(txt, ["*PdLast.esm"]);
        var (code, o, e) = ExeTests.RunSplit(["find", "PF_Item", "--data", data, "--plugins", txt, "--quiet", "--full"]);
        Assert.True(code == 0, o + e);
        return o;
    }

    /// <summary>Code review round 7: an older partial copy's missing parts were shown over the whole field of the copy the
    /// game uses.</summary>
    [Fact]
    public void Find_shows_the_field_of_a_last_partial_copy_that_holds_it_whole()
    {
        using var s = new Sandbox();
        var o = FindWithSecondPartial(s, "EDID", "MODL", "FLLD");
        Assert.Contains("last.nif", o);
        Assert.DoesNotContain("held in part", o);
        Assert.DoesNotContain("left out by the partial form", o);
    }

    /// <summary>The other side: two partial copies that both leave out the mesh, which only the full copy has.</summary>
    [Fact]
    public void Find_looks_past_an_older_partial_copy_that_leaves_out_the_same_part()
    {
        using var s = new Sandbox();
        var o = FindWithSecondPartial(s, "EDID", "FLLD");
        Assert.Contains("held in part: Model: the partial form in PdLast.esm leaves out Model.File, which PdC.esm's copy has", o);
    }

    /// <summary>A value Mutagen gives as 0 is not shown as one the partial copy sets.</summary>
    [Fact]
    public void Find_does_not_show_a_left_out_zero_as_set()
    {
        using var s = new Sandbox();
        PartialDefaultFieldTests.RunPatch(s, m => m.Worldspaces, (key, who) => new Worldspace(key, StarfieldRelease.Starfield)
        { EditorID = "PF_World", Parent = new() { Worldspace = FormKey.Factory("000A50:PdBase.esm").ToLink<IWorldspaceGetter>(), Flags = (WorldspaceParent.Flag)3 } }, "WNAM");
        var (code, o, e) = ExeTests.RunSplit(["find", "PF_World", "--full", "--data", Path.Combine(s.Dir, "Data"), "--plugins", Path.Combine(s.Dir, "Plugins.txt"), "--quiet"]);
        Assert.True(code == 0, o + e);
        Assert.Contains("Flags: (left out by the partial form in PdThin.esm; PdC.esm's copy has it)", o);
    }

    /// <summary>Every field of every record type that Mutagen writes as two or more kinds of subrecord, lists aside (a copy
    /// holds a list whole): a partial copy with exactly one of them never passes for the whole field. The field reads as
    /// left out, or HeldInPart names what is missing. A copy with all of them is never refused. The second pass (0.36.1)
    /// leaves out exactly one of them, which the earlier copy holds as made, as all 0 or as all FF.
    /// Fails for a field it can't fill or read, unless a list below names it.</summary>
    [Fact]
    public void A_partial_copy_with_one_part_of_a_field_never_passes_for_the_whole_field()
    {
        using var box = new Sandbox();
        var covered = new SortedDictionary<string, int>(StringComparer.Ordinal);
        List<string> unfilled = [], unread = [], wrong = [], refused = [];
        int parts = 0, named = 0, compared = 0, namedOne = 0;
        var lost = new SortedDictionary<string, SortedDictionary<string, List<string>>>(StringComparer.Ordinal);
        foreach (var t in typeof(StarfieldMod).Assembly.GetTypes().Where(t => !t.IsAbstract && typeof(StarfieldMajorRecord).IsAssignableFrom(t)))
        {
            IMajorRecord New()
            {
                var r = (IMajorRecord)System.Activator.CreateInstance(t, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                    [FormKey.Factory("000800:X.esm"), StarfieldRelease.Starfield], null)!;
                r.EditorID = "X_X";
                // Mutagen doesn't write these two without it
                if (r is Note note) note.Data = new NoteVoice();
                if (r is InstanceNamingRules rules) rules.Rules = new ArmorInstanceNamingRules();
                return r;
            }
            static bool IsList(Type f) => typeof(IList).IsAssignableFrom(f) || f.IsGenericType && f.GetGenericTypeDefinition() == typeof(IDictionary<,>);
            static List<(string Sig, byte[] Bytes)> Fields(byte[] body) => Subrecords.Parse(body, out _).Select(f => (f.Item1, f.Item2)).ToList();
            string sig;
            Dictionary<string, int> blank;
            try
            {
                (sig, var body) = MadeRecords.Write(New());
                blank = Fields(body).CountBy(f => f.Sig).ToDictionary();
            }
            catch (Exception) { unfilled.Add(t.Name); continue; }
            foreach (var p in FieldCompare.Fields(t))
            {
                if (p.Name is "EditorID" or "MajorRecordFlagsRaw" || p.PropertyType != typeof(CloudLayer[]) && IsList(p.PropertyType)) continue;
                var name = $"{t.Name}.{p.Name}";
                var r = New();
                List<(string Sig, byte[] Bytes)> fields;
                try
                {
                    if (!MadeRecords.Set(r, p, 0)) continue;   // worked out from another field, no value of its own
                    fields = Fields(MadeRecords.Write(r).Body);
                }
                catch (Exception) { unfilled.Add(name); continue; }
                var own = fields.CountBy(f => f.Sig).Where(c => c.Value > blank.GetValueOrDefault(c.Key)).Select(c => c.Key).ToList();
                if (own.Count < 2) continue;
                IMajorRecordGetter? Copy(int flags, Func<string, bool> holds) =>
                    MadeRecords.Read(box.Dir, t, sig, flags, PluginEdit.PackFields(fields.Where(f => holds(f.Sig))));
                var full = Copy(0, _ => true);
                var same = Copy(FieldCompare.PartialFormFlag, _ => true);
                if (full is null || same is null || full.GetType().GetProperty(p.Name) is not { } g) { unread.Add(name); continue; }
                covered[p.Name] = covered.GetValueOrDefault(p.Name) + 1;
                if (!FieldCompare.Provides(same, g, out _) || FieldCompare.HeldInPart([full, same], g) is not null) refused.Add(name);
                foreach (var one in own)
                {
                    parts++;
                    var thin = Copy(FieldCompare.PartialFormFlag, f => f == one || !own.Contains(f));
                    if (thin is null || thin.GetType() != full.GetType()) { unread.Add(name); continue; }
                    if (!FieldCompare.Provides(thin, g, out var v)) continue;
                    if (FieldCompare.HeldInPart([full, thin], g) is not null) named++;
                    else if (!FieldCompare.DeepEq(v, FieldCompare.Get(g, full), 0)) wrong.Add($"{name} with only {one}");
                }
                foreach (var one in own)
                {
                    var thin = Copy(FieldCompare.PartialFormFlag, f => f != one);
                    foreach (var value in new[] { "", "=00", "=FF" })
                    {
                        var earlier = value == "" ? full : MadeRecords.Read(box.Dir, t, sig, 0, PluginEdit.PackFields(fields.Select(f =>
                            (f.Sig, f.Sig == one ? Enumerable.Repeat(Convert.ToByte(value[1..], 16), f.Bytes.Length).ToArray() : f.Bytes))));
                        if (thin is null || earlier is null) continue;
                        try
                        {
                            if (!FieldCompare.Provides(thin, g, out var v)) continue;
                            compared++;
                            if (FieldCompare.HeldInPart([earlier, thin], g) is not null) namedOne++;
                            else if (!FieldCompare.DeepEq(v, FieldCompare.Get(g, earlier), 0))
                            {
                                if (!lost.TryGetValue(p.Name, out var of)) lost[p.Name] = of = new(StringComparer.Ordinal);
                                if (!of.TryGetValue(one, out var values)) of[one] = values = [];
                                if (!values.Contains(value)) values.Add(value);
                            }
                        }
                        catch (Exception) { }   // a value of all 0 or FF that Mutagen can't read
                    }
                }
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} taken as whole: {string.Join(", ", wrong)}");
        // Mutagen knows these two parts of a race by the subrecords before them, which this made-up race doesn't have
        Assert.Equal("Race.HeadPartsAndBoneModifiers", string.Join(" ", refused));
        // Mutagen's grids, records it can't write, two kinds of option data it doesn't write alone, and an angle that isn't 0 to 1
        Assert.Equal("Cell.MaxHeightData ContainerModification DeletedObjectModification GameplayOption.Data GameplayOptionsGroup " +
            "SurfacePattern.Blocks SurfacePattern.MasterBlockRotations SurfacePattern.MasterBlocks " +
            "SurfacePattern.OverrideBlockRotations SurfacePattern.OverrideBlocks UnknownObjectModification " +
            "Weather.WindDirection", string.Join(" ", unfilled.Order(StringComparer.Ordinal)));
        // some of their parts alone (a male or female value without its marker) make a record Mutagen can't read, which the
        // commands count as not read
        Assert.Equal("Faction.FormationRadius Faction.Herd Race.ChargenAndSkintones Race.HeadPartsAndBoneModifiers " +
            "Race.SkeletalModel", string.Join(" ", unread.Distinct().Order(StringComparer.Ordinal)));
        Assert.Equal("AltSkeleton, Aurora, BodyData, ChargenAndSkintones, Clouds, CurrentZoneCell, DebugText, DefaultStartMarker, " +
            "Destructible 12, FirstPersonModel 2, FormationRadius, GroupedPackIn, HeadPartsAndBoneModifiers, Herd, " +
            "IdleAnimations, MapMarker, Model 44, Morphs, OnBegin, OnChange, OnEnd, Parent, Patrol, SkeletalModel, " +
            "SkinTexture, Water, Weather, WorldModel 2; 638 parts, 444 named",
             string.Join(", ", covered.Select(c => c.Value == 1 ? c.Key : $"{c.Key} {c.Value}")) + $"; {parts} parts, {named} named");
        // The second pass. A part of an entry of a list (destruction stages, chargen data): a list counts as held whole (README,
        // Known limits). A part with "=00" is only missed when it is empty in the earlier copy: no material swaps, no path.
        Assert.Equal("AltSkeleton: MOD6=00 MOD7=00; Aurora: MOLM=00; BodyData: MOLM=00; ChargenAndSkintones: FDSI FDSL FMRI FMRN FMRS " +
            "FMRU MPGM MPGN; Destructible: DMDL DMDS DMDT DSTA FLLD MODC MODF MOLM XFLG; FirstPersonModel: MLM3=00 MLM4=00; " +
            "Model: MOLM=00; SkeletalModel: MOLM=00; WorldModel: MLM1=00 MLM2=00 MLM4=00; 1779 compared, 1323 named",
            string.Join("; ", lost.Select(l => $"{l.Key}: " +
            string.Join(" ", l.Value.Select(o => o.Value.Contains("") ? o.Key : o.Key + string.Concat(o.Value))))) + $"; {compared} compared, {namedOne} named");
    }
}
