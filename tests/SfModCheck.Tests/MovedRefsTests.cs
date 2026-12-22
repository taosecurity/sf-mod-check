// Moved persistent references (0.31.0, plan step 5): diff lists them always, release --moved-since makes each a
// WARNING (or a PROBLEM with --moved-as-problem). Made-up plugins only.
using System.IO.Compression;
using System.Text.Json.Nodes;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class MovedRefsTests
{
    const int Persistent = 0x400;

    static PlacedObject Ref(StarfieldMod mod, uint id, MiscItem baseObj, P3Float pos, P3Float rot, bool persistent, string? edid = null) =>
        new(new FormKey(mod.ModKey, id), StarfieldRelease.Starfield)
        {
            Base = baseObj.ToLink<IPlaceableObjectGetter>(), Position = pos, Rotation = rot,
            MajorRecordFlagsRaw = persistent ? Persistent : 0, EditorID = edid,
        };

    /// <summary>MvMod.esm, version 1 or 2, in folder sub. Version 2 moves 822 (5 m), 823 (to cell B), 824 (rotated),
    /// and the temporary 825; it nudges 821 by less than the tolerance, turns 820 by a full circle, drops 826.</summary>
    static string Build(Sandbox s, string sub, bool v2, string name = "MvMod.esm") =>
        DiffCommandTests.Build(s, sub, name, PluginStyle.Full, (mod, _) =>
        {
            var misc = mod.MiscItems.AddNew(new FormKey(mod.ModKey, 0x801));
            misc.EditorID = "MV_Misc";
            var ca = new Cell(new FormKey(mod.ModKey, 0x810), StarfieldRelease.Starfield) { EditorID = "MV_CellA" };
            var cb = new Cell(new FormKey(mod.ModKey, 0x811), StarfieldRelease.Starfield) { EditorID = "MV_CellB" };
            var zero = new P3Float(0, 0, 0);
            ca.Persistent.Add(Ref(mod, 0x820, misc, new P3Float(1, 2, 3), v2 ? new P3Float(0, 0, 6.2831855f) : zero, true));
            ca.Persistent.Add(Ref(mod, 0x821, misc, new P3Float(v2 ? 10.005f : 10, 0, 0), zero, true));
            ca.Persistent.Add(Ref(mod, 0x822, misc, new P3Float(v2 ? 5 : 0, 0, 0), zero, true, "MV_Moved"));
            (v2 ? cb : ca).Persistent.Add(Ref(mod, 0x823, misc, new P3Float(7, 7, 7), zero, true, "MV_NewCell"));
            ca.Persistent.Add(Ref(mod, 0x824, misc, new P3Float(3, 3, 3), new P3Float(0, 0, v2 ? 0.5f : 0), true));
            ca.Temporary.Add(Ref(mod, 0x825, misc, new P3Float(v2 ? 50 : 0, 0, 0), zero, false));
            if (!v2) ca.Persistent.Add(Ref(mod, 0x826, misc, new P3Float(0, 0, 0), zero, true));
            mod.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { ca, cb } } } });
        });

    [Fact]
    public void Persistent_references_that_moved_turned_or_changed_cell_are_listed_and_nothing_else()
    {
        using var s = new Sandbox();
        var o = MovedRefs.Read(Build(s, "v1", false), _ => null, out var e1);
        var n = MovedRefs.Read(Build(s, "v2", true), _ => null, out var e2);
        Assert.Null(e1); Assert.Null(e2);
        var r = MovedRefs.Compare(o!, n!);
        Assert.Equal([0x822u, 0x823u, 0x824u], r.Moved.Select(m => m.Local));
        Assert.Equal(5, r.Compared);   // 820 to 824; the temporary 825 and the dropped 826 aren't compared
        Assert.Equal(0, r.NotRead);
        var moved = r.Moved[0];
        Assert.Equal("MV_Moved", moved.EditorId);
        Assert.Equal(5, moved.Distance, 3);
        Assert.False(moved.RotationChanged || moved.CellChanged);
        Assert.True(r.Moved[1].CellChanged);
        Assert.True(r.Moved[2].RotationChanged);
        var line = MovedRefs.Line(r.Moved[1], "MvMod.esm", "old.zip", o!, n!);
        Assert.Contains("persistent reference 000823 MV_NewCell (REFR) moved since old.zip", line);
        Assert.Contains("cell MV_CellA [000810:MvMod.esm] -> MV_CellB [000811:MvMod.esm]", line);
        Assert.EndsWith(MovedRefs.Advice, line);
    }

    // 0.36.0 code review round 2: a reference stored past the end of the master list is the plugin's own, as check reads it
    [Fact]
    public void A_moved_reference_stored_past_the_end_of_the_master_list_is_listed()
    {
        using var s = new Sandbox();
        RefPlaces Read(bool v2)
        {
            var path = Build(s, v2 ? "v2" : "v1", v2);
            var b = File.ReadAllBytes(path);
            var moved = Bytes.Items(b).Single(i => !i.Group && i.Sig == "REFR" && (Bytes.U32(b, i.Off + 12) & 0xFFFFFF) == 0x822);
            Bytes.SetU32(b, moved.Off + 12, 0x05000822);
            File.WriteAllBytes(path, b);
            var r = MovedRefs.Read(path, _ => null, out var error);
            Assert.Null(error);
            return r!;
        }
        var r = MovedRefs.Compare(Read(false), Read(true));
        Assert.Equal([0x822u, 0x823u, 0x824u], r.Moved.Select(m => m.Local));
        Assert.Equal(5, r.Compared);
    }

    [Theory]
    [InlineData(0f, 6.2831855f, false)]    // a full turn is the same angle
    [InlineData(-3.14159f, 3.14159f, false)]
    [InlineData(0f, 0.005f, false)]        // under the tolerance
    [InlineData(0f, 0.02f, true)]
    [InlineData(0.1f, 6.2f, true)]         // 0.18 rad apart across the wrap
    public void Angles_wrap_at_a_full_turn(float a, float b, bool changed) =>
        Assert.Equal(changed, MovedRefs.AngleDiff(a, b) > MovedRefs.RotationTolerance);

    [Fact]
    public void Diff_lists_moved_references_in_text_and_json()
    {
        using var s = new Sandbox();
        var a = Build(s, "v1", false);
        var b = Build(s, "v2", true);
        var data = s.Sub("data");
        var (code, stdout, _) = ExeTests.RunSplit("diff", a, b, "--data", data, "--quiet");
        Assert.Equal(1, code);
        Assert.Contains("persistent references moved (3; same FormID, new place):", stdout);
        Assert.Contains("persistent reference 000822 MV_Moved (REFR) moved since MvMod.esm: (0.00, 0.00, 0.00) -> (5.00, 0.00, 0.00), 5.00 m. A save", stdout);
        Assert.DoesNotContain("000825", stdout.Split("persistent references moved")[1]);
        var json = Path.Combine(s.Dir, "d.json");
        (code, _, _) = ExeTests.RunSplit("diff", a, b, "--data", data, "--quiet", "--json", "--out", json);
        Assert.Equal(1, code);
        var p = JsonNode.Parse(File.ReadAllText(json))!["plugins"]![0]!;
        var moved = p["moved_references"]!.AsArray();
        Assert.Equal(["000822:MvMod.esm", "000823:MvMod.esm", "000824:MvMod.esm"], moved.Select(m => (string)m!["key"]!));
        Assert.Equal(5.0, (double)moved[0]!["distance"]!, 3);
        Assert.True((bool)moved[1]!["cell_changed"]!);
        Assert.Equal("000811:MvMod.esm", (string)moved[1]!["new_cell"]!);
        Assert.True((bool)moved[2]!["rotation_changed"]!);
        Assert.Equal(0, (int)p["moved_not_read"]!);
    }

    [Fact]
    public void Release_moved_since_warns_or_fails_and_reads_a_zip_or_a_plugin()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var old = Build(s, "old", false);
        var oldZip = Path.Combine(s.Dir, "MvMod-1.0.zip");
        ZipFile.CreateFromDirectory(Path.GetDirectoryName(old)!, oldZip);
        var pkg = Path.GetDirectoryName(Build(s, "MvMod", true))!;
        Build(s, "MvMod", false, "MvOther.esm");   // a second plugin the older build doesn't have

        foreach (var since in new[] { old, oldZip })
        {
            var f = MovedRefs.Release(ReleaseNeedsTests.Context(s, pkg, data, o => o.MovedSince = since)).ToList();
            var list = ReleaseNeedsTests.List(f);
            Assert.Equal(3, f.Count(x => x.Level == Level.Warning && x.Rule == MovedRefs.Rule));
            Assert.Contains(f, x => x.Level == Level.Warning && x.Text.StartsWith("MvMod.esm: persistent reference 000822 MV_Moved (REFR) moved since " + Path.GetFileName(since)));
            Assert.Contains(f, x => x.Level == Level.Note && x.Text == $"MvMod.esm: 5 persistent references compared with {Path.GetFileName(since)}, 3 moved");
            Assert.Contains(f, x => x.Level == Level.Note && x.Text.StartsWith("MvOther.esm: not in the older build"));
            Assert.DoesNotContain(f, x => x.Level == Level.Problem);
            Directory.Delete(Path.Combine(s.Dir, "zips"), true);
            Directory.Delete(Path.Combine(s.Dir, "work"), true);
        }

        var strict = MovedRefs.Release(ReleaseNeedsTests.Context(s, pkg, data, o => { o.MovedSince = old; o.MovedAsProblem = true; })).ToList();
        Assert.Equal(3, strict.Count(x => x.Level == Level.Problem && x.Rule == MovedRefs.Rule));
        Directory.Delete(Path.Combine(s.Dir, "zips"), true);
        Directory.Delete(Path.Combine(s.Dir, "work"), true);

        // without the option, nothing runs
        Assert.Empty(MovedRefs.Release(ReleaseNeedsTests.Context(s, pkg, data)));
    }

    // code review round 2 (0.33.0): with SFMODCHECK_MIRROR on, --moved-since read an older build given in the Data
    // folder (and its masters' headers) from the live Data folder, not from the copy every other release step reads
    [Fact]
    public void Release_moved_since_reads_an_older_build_in_the_Data_folder_from_the_mirror_copy()
    {
        using var s = new Sandbox();
        var data = s.Sub("GameData");
        var live = Path.Combine(data, "MvMod.esm");
        File.Copy(Build(s, "old", false), live);
        var pkg = Path.GetDirectoryName(Build(s, "MvMod", true))!;
        var before = DataMirror.Settings;
        DataMirror.Settings = DataMirrorTests.Fast(new StringWriter());
        try
        {
            DataFolder.Reset(Path.Combine(s.Dir, "Mirror"), quiet: true);
            var copies = DataFolder.Plugins(data);   // the copy holds the older build
            File.Copy(Path.Combine(pkg, "MvMod.esm"), live, overwrite: true);   // the live file changes after the sync
            var f = MovedRefs.Release(ReleaseNeedsTests.Context(s, pkg, data, o => o.MovedSince = live)).ToList();
            Assert.True(f.Count(x => x.Level == Level.Warning && x.Rule == MovedRefs.Rule) == 3, ReleaseNeedsTests.List(f));
            Directory.Delete(Path.Combine(s.Dir, "zips"), true);
            Directory.Delete(Path.Combine(s.Dir, "work"), true);

            // no copy (held open during the sync): the finding says why, and nothing is read live
            File.Delete(Path.Combine(copies, "MvMod.esm"));
            f = MovedRefs.Release(ReleaseNeedsTests.Context(s, pkg, data, o => o.MovedSince = live)).ToList();
            Assert.Contains(f, x => x.Level == Level.Warning && x.Text.Contains("MvMod.esm couldn't be copied to the SFMODCHECK_MIRROR folder"));
        }
        finally
        {
            DataFolder.Reset();
            DataMirror.Settings = before;
        }
    }

    [Fact]
    public void Release_exe_fails_with_moved_as_problem_and_refuses_bad_option_values()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var old = Build(s, "old", false);
        var pkg = Path.GetDirectoryName(Build(s, "MvMod", true))!;
        var zip = Path.Combine(s.Dir, "MvMod-1.1.zip");
        ZipFile.CreateFromDirectory(pkg, zip);

        var (code, stdout, _) = ExeTests.RunSplit("release", zip, "--data", data, "--quiet", "--moved-since", old);
        Assert.Contains("WARNING  [moved-ref] MvMod.esm: persistent reference 000822 MV_Moved", stdout);
        Assert.DoesNotContain("PROBLEM  [moved-ref]", stdout);
        (code, stdout, _) = ExeTests.RunSplit("release", zip, "--data", data, "--quiet", "--moved-since", old, "--moved-as-problem");
        Assert.Equal(1, code);
        Assert.Contains("PROBLEM  [moved-ref] MvMod.esm: persistent reference 000822 MV_Moved", stdout);

        string err;
        (code, stdout, err) = ExeTests.RunSplit("release", zip, "--moved-as-problem");
        Assert.Equal(2, code);
        Assert.Contains("works only with --moved-since", err);
        (code, _, err) = ExeTests.RunSplit("release", zip, "--moved-since", old, "--moved-since", old);
        Assert.Equal(2, code);
        Assert.Contains("--moved-since is given twice", err);
        (code, stdout, err) = ExeTests.RunSplit("release", zip, "--data", data, "--moved-since", Path.Combine(s.Dir, "nope.zip"));
        Assert.Equal(2, code);
        Assert.Contains("RESULT: CANNOT CHECK", stdout);
        Assert.Contains("can't use --moved-since", stdout + err);
    }

    /// <summary>PfMod.esm (Round 5 B3): a worldspace with its persistent cell (0x811) and one exterior cell (0x812). The
    /// Creation Kit stores a persistent exterior reference under the persistent cell, so turning the flag on or off
    /// changes the cell a reference sits under even when it stays put. Version 2 makes 820 persistent at the same place,
    /// makes 821 persistent and moves it 5 m, and makes the persistent 822 temporary at the same place.</summary>
    static string BuildWorld(Sandbox s, string sub, bool v2) =>
        DiffCommandTests.Build(s, sub, "PfMod.esm", PluginStyle.Full, (mod, _) =>
        {
            var misc = mod.MiscItems.AddNew(new FormKey(mod.ModKey, 0x801));
            misc.EditorID = "PF_Misc";
            var world = mod.Worldspaces.AddNew(new FormKey(mod.ModKey, 0x810));
            world.EditorID = "PF_World";
            var top = new Cell(new FormKey(mod.ModKey, 0x811), StarfieldRelease.Starfield) { EditorID = "PF_Persistent" };
            var ext = new Cell(new FormKey(mod.ModKey, 0x812), StarfieldRelease.Starfield) { EditorID = "PF_Exterior", Grid = new CellGrid { Point = new P2Int(0, 0) } };
            var zero = new P3Float(0, 0, 0);
            void Put(PlacedObject r, bool persistent) => (persistent ? top.Persistent : ext.Temporary).Add(r);
            Put(Ref(mod, 0x820, misc, new P3Float(100, 200, 10), zero, v2, "PF_FlagOnly"), v2);
            Put(Ref(mod, 0x821, misc, new P3Float(v2 ? 105 : 100, 0, 0), zero, v2, "PF_FlagAndMove"), v2);
            Put(Ref(mod, 0x822, misc, new P3Float(300, 0, 0), zero, !v2, "PF_FlagOff"), !v2);
            world.TopCell = top;
            world.SubCells.Add(new WorldspaceBlock
            {
                BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock,
                Items = new ExtendedList<WorldspaceSubBlock> { new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = new ExtendedList<Cell> { ext } } },
            });
        });

    [Fact]
    public void A_persistent_flag_flip_at_the_same_place_is_not_a_move_but_a_flip_with_a_move_is()
    {
        using var s = new Sandbox();
        var o = MovedRefs.Read(BuildWorld(s, "v1", false), _ => null, out var e1);
        var n = MovedRefs.Read(BuildWorld(s, "v2", true), _ => null, out var e2);
        Assert.Null(e1); Assert.Null(e2);
        // the walk really does see the flip as a cell change (else this test proves nothing)
        Assert.NotEqual(o!.Refs[0x820].Cell, n!.Refs[0x820].Cell);
        var r = MovedRefs.Compare(o, n);
        Assert.Equal(3, r.Compared);
        Assert.Equal([0x821u], r.Moved.Select(m => m.Local));
        Assert.Equal(5, r.Moved[0].Distance, 3);
        Assert.False(r.Moved[0].CellChanged);
        var line = MovedRefs.Line(r.Moved[0], "PfMod.esm", "old.zip", o, n);
        Assert.Contains("persistent reference 000821 PF_FlagAndMove (REFR) moved since old.zip: (100.00, 0.00, 0.00) -> (105.00, 0.00, 0.00), 5.00 m. A save", line);
    }

    /// <summary>0.32.0 (V review of 0.31.1): the walk knows a world's persistent cell (PfMod.esm's 0x811, not its
    /// exterior cell 0x812), and a persistent flag flip skips the cell test only when one side's cell is such a cell. In
    /// MvFlip.esm (two interior cells) version 2 makes the temporary 830 in cell A persistent in cell B at the same
    /// coordinates: a real move to another cell, which 0.31.1 left out because the flag had changed.</summary>
    [Fact]
    public void A_flag_flip_with_a_move_to_another_interior_cell_is_listed_and_the_world_persistent_cell_is_known()
    {
        using var s = new Sandbox();
        var w = MovedRefs.Read(BuildWorld(s, "w1", false), _ => null, out var we);
        Assert.Null(we);
        Assert.Equal([new RecKey("", 0x811)], w!.WorldPersistentCells);

        string Flip(string sub, bool v2) =>
            DiffCommandTests.Build(s, sub, "MvFlip.esm", PluginStyle.Full, (mod, _) =>
            {
                var misc = mod.MiscItems.AddNew(new FormKey(mod.ModKey, 0x801));
                misc.EditorID = "MF_Misc";
                var ca = new Cell(new FormKey(mod.ModKey, 0x810), StarfieldRelease.Starfield) { EditorID = "MF_CellA", Flags = Cell.Flag.IsInteriorCell };
                var cb = new Cell(new FormKey(mod.ModKey, 0x811), StarfieldRelease.Starfield) { EditorID = "MF_CellB", Flags = Cell.Flag.IsInteriorCell };
                var r = Ref(mod, 0x830, misc, new P3Float(4, 4, 4), new P3Float(0, 0, 0), v2, "MF_FlipAndCell");
                if (v2) cb.Persistent.Add(r); else ca.Temporary.Add(r);
                mod.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { ca, cb } } } });
            });
        var o = MovedRefs.Read(Flip("f1", false), _ => null, out var e1);
        var n = MovedRefs.Read(Flip("f2", true), _ => null, out var e2);
        Assert.Null(e1); Assert.Null(e2);
        Assert.Empty(n!.WorldPersistentCells);
        var r = MovedRefs.Compare(o!, n);
        var m = Assert.Single(r.Moved);
        Assert.Equal(0x830u, m.Local);
        Assert.True(m.CellChanged);
        Assert.Equal(0, m.Distance, 3);
        Assert.Contains("cell MF_CellA [000810:MvFlip.esm] -> MF_CellB [000811:MvFlip.esm]", MovedRefs.Line(m, "MvFlip.esm", "old.zip", o!, n));
    }

    /// <summary>0.32.0 code review: a reference persistent under a world's persistent cell in version 1 and temporary in
    /// an interior cell at the same coordinates in version 2 moved out of the world. The flip alone doesn't excuse that
    /// cell change, because the two builds put the reference in different places (a world, then no world).</summary>
    [Fact]
    public void A_flag_flip_with_a_move_out_of_the_world_into_an_interior_is_listed()
    {
        using var s = new Sandbox();
        string Out(string sub, bool v2) =>
            DiffCommandTests.Build(s, sub, "MvOut.esm", PluginStyle.Full, (mod, _) =>
            {
                var misc = mod.MiscItems.AddNew(new FormKey(mod.ModKey, 0x801));
                misc.EditorID = "MO_Misc";
                var world = mod.Worldspaces.AddNew(new FormKey(mod.ModKey, 0x810));
                world.EditorID = "MO_World";
                var top = new Cell(new FormKey(mod.ModKey, 0x811), StarfieldRelease.Starfield) { EditorID = "MO_Persistent" };
                var inside = new Cell(new FormKey(mod.ModKey, 0x812), StarfieldRelease.Starfield) { EditorID = "MO_Inside", Flags = Cell.Flag.IsInteriorCell };
                var r = Ref(mod, 0x830, misc, new P3Float(4, 4, 4), new P3Float(0, 0, 0), !v2, "MO_FlipAndOut");
                if (v2) inside.Temporary.Add(r); else top.Persistent.Add(r);
                world.TopCell = top;
                mod.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { inside } } } });
            });
        var o = MovedRefs.Read(Out("o1", false), _ => null, out var e1);
        var n = MovedRefs.Read(Out("o2", true), _ => null, out var e2);
        Assert.Null(e1); Assert.Null(e2);
        Assert.Equal(new RecKey("", 0x810), o!.Refs[0x830].World);
        Assert.Null(n!.Refs[0x830].World);
        var m = Assert.Single(MovedRefs.Compare(o, n).Moved);
        Assert.Equal(0x830u, m.Local);
        Assert.True(m.CellChanged);
        Assert.Equal(0, m.Distance, 3);
    }

    [Fact]
    public void Release_moved_as_problem_passes_a_flag_flip_at_the_same_place()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var old = BuildWorld(s, "old", false);
        var pkg = Path.GetDirectoryName(BuildWorld(s, "PfMod", true))!;
        var f = MovedRefs.Release(ReleaseNeedsTests.Context(s, pkg, data, o => { o.MovedSince = old; o.MovedAsProblem = true; })).ToList();
        var problems = f.Where(x => x.Level == Level.Problem).ToList();
        Assert.True(problems.Count == 1, ReleaseNeedsTests.List(f));
        Assert.StartsWith("PfMod.esm: persistent reference 000821 PF_FlagAndMove", problems[0].Text);
        Assert.Contains(f, x => x.Level == Level.Note && x.Text == "PfMod.esm: 3 persistent references compared with PfMod.esm, 1 moved");
    }

    [Fact]
    public void Release_moved_since_with_no_plugin_of_the_same_name_says_no_check_ran_at_the_requested_level()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var old = Build(s, "old", false, "MvOld.esm");   // renamed since: nothing pairs
        var pkg = Path.GetDirectoryName(Build(s, "MvMod", true))!;
        foreach (var strict in new[] { false, true })
        {
            var f = MovedRefs.Release(ReleaseNeedsTests.Context(s, pkg, data, o => { o.MovedSince = old; o.MovedAsProblem = strict; })).ToList();
            var level = strict ? Level.Problem : Level.Warning;
            var hits = f.Where(x => x.Level == level && x.Rule == MovedRefs.Rule).ToList();
            Assert.True(hits.Count == 1, ReleaseNeedsTests.List(f));
            Assert.Contains("no release plugin has a plugin of the same file name in the older build MvOld.esm, so no moved-reference check ran", hits[0].Text);
            Assert.Contains(f, x => x.Level == Level.Note && x.Text.StartsWith("MvMod.esm: not in the older build"));
            Directory.Delete(Path.Combine(s.Dir, "zips"), true);
            Directory.Delete(Path.Combine(s.Dir, "work"), true);
        }
    }
}
