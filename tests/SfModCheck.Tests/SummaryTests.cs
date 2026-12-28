// sf-mod-check 0.26.0: the summary command (SummaryCommand.cs), parts C.1 to C.6 (header and masters, records per type,
// ITMs, changed fields, cells touched and placed references per worldspace). All plugins are made up: a made-up Starfield.esm stands in for the official file.
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Xunit;

namespace SfModCheck.Tests;

public class SummaryTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Data\Starfield.esm: keywords S_A and S_B, misc items S_Misc (value 5) and S_Part (named, value 7).
    /// mods\Mod.esm: adds M_New; overrides S_A unchanged (an ITM), S_B deleted, S_Misc with value 50, and S_Part as a
    /// partial form with no name and value 70. mods\Mod2.esm (masters Starfield.esm and Mod.esm): adds M2_New and
    /// overrides M_New unchanged (an ITM).</summary>
    sealed class Set : Sandbox
    {
        public readonly string Data, ModDir, Tmp;
        public readonly FormKey SA, SB, SMisc, SPart, MNew;

        public Set()
        {
            Data = Sub("Data");
            ModDir = Sub("mods");
            Tmp = Sub("tmp");
            var s = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
            SA = s.Keywords.AddNew("S_A").FormKey;
            SB = s.Keywords.AddNew("S_B").FormKey;
            var misc = s.MiscItems.AddNew("S_Misc");
            misc.Value = 5;
            SMisc = misc.FormKey;
            var part = s.MiscItems.AddNew("S_Part");
            part.Name = "Part";
            part.Value = 7;
            SPart = part.FormKey;
            using (var g = new GameData(Data)) PluginWriter.Write(s, Data, g, NoGap);
            using (var g = new GameData(Data, [ModDir]))
            {
                var sf = g.Open("Starfield.esm");
                var m = Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod");
                MNew = m.Keywords.AddNew("M_New").FormKey;
                m.Keywords.GetOrAddAsOverride(sf.Keywords.First(k => k.EditorID == "S_A"));
                m.Keywords.GetOrAddAsOverride(sf.Keywords.First(k => k.EditorID == "S_B")).IsDeleted = true;
                m.MiscItems.GetOrAddAsOverride(sf.MiscItems.First(k => k.EditorID == "S_Misc")).Value = 50;
                var p = m.MiscItems.GetOrAddAsOverride(sf.MiscItems.First(k => k.EditorID == "S_Part"));
                p.Name = null;
                p.Value = 70;
                p.MajorRecordFlagsRaw |= 0x4000;   // a partial form: the empty name keeps the earlier value
                PluginWriter.Write(m, ModDir, g, NoGap);
            }
            using (var g = new GameData(Data, [ModDir]))
            {
                var mod = g.Open("Mod.esm");
                var m2 = Plugin.New("Mod2.esm", PluginStyle.Full, "test", "made-up second mod");
                m2.Keywords.AddNew("M2_New");
                m2.Keywords.GetOrAddAsOverride(mod.Keywords.First(k => k.EditorID == "M_New"));
                PluginWriter.Write(m2, ModDir, g, NoGap);
            }
        }

        public string Zip(string name, params string[] plugins)
        {
            var zip = Path.Combine(Sub("zips"), name);
            using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
            foreach (var p in plugins) z.CreateEntryFromFile(Path.Combine(ModDir, p), "Data/" + p);
            return zip;
        }

        public (int Code, string Stdout, string Stderr) Run(params string[] args)
        {
            var dir = AppContext.BaseDirectory;
            var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "sf-mod-check.exe" : "sf-mod-check");
            var psi = File.Exists(exe) ? new ProcessStartInfo(exe) : new ProcessStartInfo("dotnet") { ArgumentList = { Path.Combine(dir, "sf-mod-check.dll") } };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["SFMODCHECK_CACHE_DIR"] = Path.Combine(TestSetup.RunDir, "exe-cache");
            psi.Environment.Remove("SFMODCHECK_MIRROR");   // 0.33.0: never the house Data-folder copy
            psi.Environment["TMP"] = psi.Environment["TEMP"] = psi.Environment["TMPDIR"] = Tmp;
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(120_000), "sf-mod-check didn't finish in 2 minutes");
            return (p.ExitCode, stdout.Result, stderr.Result);
        }

        public (int Code, string Stdout, string Stderr) Summary(string plugin, params string[] extra) =>
            Run(new[] { "summary", plugin, "--data", Data }.Concat(extra).ToArray());
    }

    static List<string> Lines(string stdout) => stdout.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

    /// <summary>0.40.0, seen on real mods: a whole override of a record whose newest master version is a partial form. The fields
    /// that the form leaves out are the earlier version's, so they aren't changes.</summary>
    [Fact]
    public void An_override_of_a_partial_form_changes_only_what_differs_from_the_record_in_the_game()
    {
        using var set = new Set();
        using (var g = new GameData(set.Data, [set.ModDir]))
        {
            var m = Plugin.New("Mod3.esm", PluginStyle.Full, "test", "made-up third mod");
            var o = m.MiscItems.GetOrAddAsOverride(g.Open("Starfield.esm").MiscItems.First(k => k.EditorID == "S_Part"));
            o.Value = 71;
            m.MiscItems.GetOrAddAsOverride(g.Open("Mod.esm").MiscItems.First(k => k.EditorID == "S_Misc"));   // makes Mod.esm a master
            m.MiscItems.AddNew("M3_Misc").Keywords = [set.MNew.ToLink<Mutagen.Bethesda.Starfield.IKeywordGetter>()];
            PluginWriter.Write(m, set.ModDir, g, NoGap);
        }
        var (code, stdout, stderr) = set.Summary(Path.Combine(set.ModDir, "Mod3.esm"));
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("S_Part: 70 -> 71", stdout);
        Assert.Contains("1 field changed in 1 override", ExeTests.ResultLine(stdout));   // not its Name too: null -> "Part"
    }

    /// <summary>0.40.0, seen on a real mod: a keyword added at the end of a long list, where the cut values look the same. The row
    /// shows the end of both lists, not the new keyword alone against "(not set)".</summary>
    [Theory]
    [InlineData(8)]
    [InlineData(25)]
    public void An_entry_added_to_a_long_list_shows_the_list_it_was_added_to(int before)
    {
        using var set = new Set();
        using (var g = new GameData(set.Data, [set.ModDir]))
        {
            var m = Plugin.New("Mod3.esm", PluginStyle.Full, "test", "made-up third mod");
            m.MiscItems.AddNew("M3_Misc").Keywords = [.. Enumerable.Range(0, before).Select(i => m.Keywords.AddNew($"M3_K{i}").ToLink<Mutagen.Bethesda.Starfield.IKeywordGetter>())];
            m.Keywords.GetOrAddAsOverride(g.Open("Starfield.esm").Keywords.First(k => k.EditorID == "S_A"));
            PluginWriter.Write(m, set.ModDir, g, NoGap);
        }
        using (var g = new GameData(set.Data, [set.ModDir]))
        {
            var m = Plugin.New("Mod4.esm", PluginStyle.Full, "test", "made-up fourth mod");
            m.MiscItems.GetOrAddAsOverride(g.Open("Mod3.esm").MiscItems.First()).Keywords!.Add(set.SA.ToLink<Mutagen.Bethesda.Starfield.IKeywordGetter>());
            PluginWriter.Write(m, set.ModDir, g, NoGap);
        }
        var (code, stdout, stderr) = set.Summary(Path.Combine(set.ModDir, "Mod4.esm"));
        Assert.True(code == 0, stdout + stderr);
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(stdout, $@"M3_Misc: (\.\.\.[0-9A-F]{{6}}:Mod3\.esm(; [0-9A-F]{{6}}:Mod3\.esm)*)\] -> \1; {set.SA}\]"), stdout);
        Assert.DoesNotContain("(not set)", stdout);
    }

    [Fact]
    public void Counts_per_type_with_deleted_overrides_and_the_masters_match_the_made_up_plugin()
    {
        using var s = new Set();
        var (code, stdout, stderr) = s.Summary(Path.Combine(s.ModDir, "Mod.esm"));
        Assert.True(code == 0, stdout + stderr);
        var lines = Lines(stdout);
        Assert.Contains("Mod.esm (full plugin)", lines);
        Assert.Contains("  Masters (1):", lines);
        Assert.Contains(lines, l => l.StartsWith("    Starfield.esm (full), in ") && l.EndsWith("Data"));
        Assert.Contains("  Records: 5 records (1 new, 4 overrides, 1 of them deleted)", lines);
        Assert.Contains("    KYWD: 1 new, 2 overrides (1 deleted), 1 ITM", lines);
        Assert.Contains("    MISC: 0 new, 2 overrides", lines);
        Assert.Contains("RESULT: Mod.esm: 5 records (1 new, 4 overrides, 1 deleted), 1 ITM, 1 field changed in 2 overrides", stdout);
    }

    /// <summary>C.5 and C.6. Data\Starfield.esm: a static S_Stat and a misc item S_Misc; worldspace S_World with the
    /// exterior cell S_Ext holding R1 (base S_Stat) and R2 (base S_Misc); the interior cell S_Int holding R3. mods\Places.esm:
    /// moves R1, deletes R2, adds a reference in S_Ext whose base is its own misc item M_Misc, and drops the cell's EditorID
    /// (so it comes from the master); adds a reference in S_Int whose base is missing; adds its own interior cell M_Int
    /// with a reference to S_Stat.</summary>
    sealed class PlaceSet : Sandbox
    {
        public readonly string Data, ModDir, Tmp;
        public readonly FormKey World, Ext, Int, MInt;

        public PlaceSet()
        {
            Data = Sub("Data");
            ModDir = Sub("mods");
            Tmp = Sub("tmp");
            var s = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
            var stat = s.Statics.AddNew("S_Stat");
            var misc = s.MiscItems.AddNew("S_Misc");
            var world = s.Worldspaces.AddNew("S_World");
            var ext = new Mutagen.Bethesda.Starfield.Cell(s) { EditorID = "S_Ext", Grid = new Mutagen.Bethesda.Starfield.CellGrid { Point = new Noggog.P2Int(1, 2) } };
            var r1 = new Mutagen.Bethesda.Starfield.PlacedObject(s) { Base = stat.ToLink<Mutagen.Bethesda.Starfield.IPlaceableObjectGetter>() };
            var r2 = new Mutagen.Bethesda.Starfield.PlacedObject(s) { Base = misc.ToLink<Mutagen.Bethesda.Starfield.IPlaceableObjectGetter>() };
            ext.Temporary.Add(r1);
            ext.Temporary.Add(r2);
            world.SubCells.Add(new Mutagen.Bethesda.Starfield.WorldspaceBlock
            {
                BlockNumberX = 0, BlockNumberY = 0, GroupType = Mutagen.Bethesda.Starfield.GroupTypeEnum.ExteriorCellBlock,
                Items = new Noggog.ExtendedList<Mutagen.Bethesda.Starfield.WorldspaceSubBlock> { new() { BlockNumberX = 0, BlockNumberY = 0,
                    GroupType = Mutagen.Bethesda.Starfield.GroupTypeEnum.ExteriorCellSubBlock, Items = new Noggog.ExtendedList<Mutagen.Bethesda.Starfield.Cell> { ext } } },
            });
            var inner = new Mutagen.Bethesda.Starfield.Cell(s) { EditorID = "S_Int", Flags = Mutagen.Bethesda.Starfield.Cell.Flag.IsInteriorCell };
            inner.Temporary.Add(new Mutagen.Bethesda.Starfield.PlacedObject(s) { Base = misc.ToLink<Mutagen.Bethesda.Starfield.IPlaceableObjectGetter>() });
            s.Cells.Add(InteriorBlock(inner));
            (World, Ext, Int) = (world.FormKey, ext.FormKey, inner.FormKey);
            using (var g = new GameData(Data)) PluginWriter.Write(s, Data, g, NoGap);
            using (var g = new GameData(Data, [ModDir]))
            {
                var sf = g.Open("Starfield.esm");
                var cache = sf.ToImmutableLinkCache<Mutagen.Bethesda.Starfield.IStarfieldMod, Mutagen.Bethesda.Starfield.IStarfieldModGetter>();
                var m = Plugin.New("Places.esm", PluginStyle.Full, "test", "made-up mod");
                var mMisc = m.MiscItems.AddNew("M_Misc");
                T Over<T, TGetter>(FormKey fk) where T : class, Mutagen.Bethesda.Starfield.IStarfieldMajorRecord, TGetter
                                                where TGetter : class, Mutagen.Bethesda.Starfield.IStarfieldMajorRecordGetter =>
                    (T)cache.ResolveAllContexts<T, TGetter>(fk).First().GetOrAddAsOverride(m);
                var o1 = Over<Mutagen.Bethesda.Starfield.IPlacedObject, Mutagen.Bethesda.Starfield.IPlacedObjectGetter>(r1.FormKey);
                o1.Position = new Noggog.P3Float(1, 2, 3);
                Over<Mutagen.Bethesda.Starfield.IPlacedObject, Mutagen.Bethesda.Starfield.IPlacedObjectGetter>(r2.FormKey).IsDeleted = true;
                var cExt = Over<Mutagen.Bethesda.Starfield.ICell, Mutagen.Bethesda.Starfield.ICellGetter>(ext.FormKey);
                cExt.EditorID = null;
                cExt.Temporary.Add(new Mutagen.Bethesda.Starfield.PlacedObject(m) { Base = mMisc.ToLink<Mutagen.Bethesda.Starfield.IPlaceableObjectGetter>() });
                var cInt = Over<Mutagen.Bethesda.Starfield.ICell, Mutagen.Bethesda.Starfield.ICellGetter>(inner.FormKey);
                cInt.Temporary.Add(new Mutagen.Bethesda.Starfield.PlacedObject(m)
                    { Base = new FormLink<Mutagen.Bethesda.Starfield.IPlaceableObjectGetter>(new FormKey(ModKey.FromFileName("Starfield.esm"), 0xABCDE)) });
                var own = new Mutagen.Bethesda.Starfield.Cell(m) { EditorID = "M_Int", Flags = Mutagen.Bethesda.Starfield.Cell.Flag.IsInteriorCell };
                own.Temporary.Add(new Mutagen.Bethesda.Starfield.PlacedObject(m) { Base = stat.ToLink<Mutagen.Bethesda.Starfield.IPlaceableObjectGetter>() });
                m.Cells.First().SubBlocks.First().Cells.Add(own);
                MInt = own.FormKey;
                PluginWriter.Write(m, ModDir, g, NoGap);
            }
        }

        static Mutagen.Bethesda.Starfield.CellBlock InteriorBlock(Mutagen.Bethesda.Starfield.Cell c) => new()
        {
            BlockNumber = 0, GroupType = Mutagen.Bethesda.Starfield.GroupTypeEnum.InteriorCellBlock,
            SubBlocks = new Noggog.ExtendedList<Mutagen.Bethesda.Starfield.CellSubBlock> { new() { BlockNumber = 0,
                GroupType = Mutagen.Bethesda.Starfield.GroupTypeEnum.InteriorCellSubBlock, Cells = new Noggog.ExtendedList<Mutagen.Bethesda.Starfield.Cell> { c } } },
        };

        public (int Code, string Stdout, string Stderr) Summary(params string[] extra)
        {
            var dir = AppContext.BaseDirectory;
            var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "sf-mod-check.exe" : "sf-mod-check");
            var psi = File.Exists(exe) ? new ProcessStartInfo(exe) : new ProcessStartInfo("dotnet") { ArgumentList = { Path.Combine(dir, "sf-mod-check.dll") } };
            foreach (var a in new[] { "summary", Path.Combine(ModDir, "Places.esm"), "--data", Data }.Concat(extra)) psi.ArgumentList.Add(a);
            psi.Environment["SFMODCHECK_CACHE_DIR"] = Path.Combine(TestSetup.RunDir, "exe-cache");
            psi.Environment.Remove("SFMODCHECK_MIRROR");   // 0.33.0: never the house Data-folder copy
            psi.Environment["TMP"] = psi.Environment["TEMP"] = psi.Environment["TMPDIR"] = Tmp;
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(120_000), "sf-mod-check didn't finish in 2 minutes");
            return (p.ExitCode, stdout.Result, stderr.Result);
        }
    }

    [Fact]
    public void Help_exits_0_and_the_top_level_help_names_summary()
    {
        using var s = new Set();
        var (code, stdout, _) = s.Run("summary", "--help");
        Assert.Equal(0, code);
        Assert.Contains("usage: sf-mod-check summary", stdout);
        var (_, top, topErr) = s.Run("--help");
        Assert.Contains("sf-mod-check summary", top + topErr);
    }
}
