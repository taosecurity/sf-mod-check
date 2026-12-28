// sf-mod-check patch 0.13.0: cells and worldspaces are built (the record itself only). Each test builds a tiny game in a
// sandbox: Base.esm with an interior cell and a worldspace holding a persistent cell and one exterior cell, each cell
// with a placed object, then mods that change them. No game files are needed.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class PatchCellsTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    sealed class Game : Sandbox
    {
        public readonly string Data;
        public readonly FormKey Interior, Exterior, World, Persistent;
        // the placed object in each cell
        public readonly FormKey RefInterior, RefExterior, RefPersistent;
        // the navmesh in the interior cell (step 8c)
        public readonly FormKey Navmesh;
        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
            var misc = b.MiscItems.AddNew("B_Misc");
            var cell = new Cell(b) { EditorID = "B_Cell", Flags = Cell.Flag.IsInteriorCell };
            var refIn = new PlacedObject(b) { Base = misc.ToLink<IPlaceableObjectGetter>() };
            cell.Temporary.Add(refIn);
            cell.Components.Add(CityMap("maps\\city.dat"));
            var navm = new NavigationMesh(b) { EditorID = "B_Navm", NavmeshGeometry = Geometry(cell.FormKey, 0) };
            cell.NavigationMeshes.Add(navm);
            Navmesh = navm.FormKey;
            b.Cells.Add(new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { cell } } } });
            var world = b.Worldspaces.AddNew("B_World");
            world.EnvironmentMap = "base.dds";
            var top = new Cell(b) { EditorID = "B_WorldPersistent" };
            var refTop = new PlacedObject(b) { Base = misc.ToLink<IPlaceableObjectGetter>() };
            top.Persistent.Add(refTop);
            world.TopCell = top;
            var ext = new Cell(b) { EditorID = "B_Ext", Grid = new CellGrid { Point = new P2Int(1, 2) } };
            var refExt = new PlacedObject(b) { Base = misc.ToLink<IPlaceableObjectGetter>() };
            ext.Temporary.Add(refExt);
            world.SubCells.Add(new WorldspaceBlock
            {
                BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock,
                Items = new ExtendedList<WorldspaceSubBlock> { new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = new ExtendedList<Cell> { ext } } },
            });
            (Interior, Exterior, World, Persistent) = (cell.FormKey, ext.FormKey, world.FormKey, top.FormKey);
            (RefInterior, RefExterior, RefPersistent) = (refIn.FormKey, refExt.FormKey, refTop.FormKey);
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        public void Mod(string name, Action<StarfieldMod, IStarfieldModGetter, ILinkCache<IStarfieldMod, IStarfieldModGetter>> build)
        {
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            var b = g.Open("Base.esm");
            build(mod, b, b.ToImmutableLinkCache());
            PluginWriter.Write(mod, Data, g, NoGap);
        }

        /// <summary>The cell as an override in mod (an exterior cell brings its worldspace along, as Mutagen copies it).</summary>
        public static Cell CellIn(StarfieldMod mod, ILinkCache<IStarfieldMod, IStarfieldModGetter> cache, FormKey fk) =>
            (Cell)cache.ResolveAllContexts<ICell, ICellGetter>(fk).First().GetOrAddAsOverride(mod);

        /// <summary>The placed object as an override in mod (Mutagen brings its cell, and an exterior cell's worldspace, along).</summary>
        public static PlacedObject RefIn(StarfieldMod mod, ILinkCache<IStarfieldMod, IStarfieldModGetter> cache, FormKey fk) =>
            (PlacedObject)cache.ResolveAllContexts<IPlacedObject, IPlacedObjectGetter>(fk).First().GetOrAddAsOverride(mod);

        /// <summary>The navmesh as an override in mod (Mutagen brings its cell along).</summary>
        public static NavigationMesh NavIn(StarfieldMod mod, ILinkCache<IStarfieldMod, IStarfieldModGetter> cache, FormKey fk) =>
            (NavigationMesh)cache.ResolveAllContexts<INavigationMesh, INavigationMeshGetter>(fk).First().GetOrAddAsOverride(mod);

        /// <summary>A one-vertex navmesh geometry in an interior cell; x tells two meshes apart.</summary>
        public static NavmeshGeometry Geometry(FormKey cell, float x) => new()
        {
            Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell) },
            Vertices = new ExtendedList<NavmeshVertex> { new NavmeshVertex { Point = new P3Float(x, 0, 0) } },
        };

        /// <summary>A city-map component naming one file (a cell holds one component of this kind).</summary>
        public static CityMapsUsageComponent CityMap(string file) => new() { MOD2 = System.Text.Encoding.ASCII.GetBytes(file + "\0") };

        /// <summary>The worldspace as an override in mod, without its cells (a group override copies them too).</summary>
        public static Worldspace WorldIn(StarfieldMod mod, IStarfieldModGetter b)
        {
            var w = mod.Worldspaces.GetOrAddAsOverride(b.Worldspaces.First());
            w.SubCells.Clear();
            w.TopCell = null;
            return w;
        }

        public string Out => Path.Combine(Dir, "patch");

        public (int Code, string Stdout, string Stderr) Patch(params string[] active)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, active.Select(a => "*" + a));
            return ExeTests.RunSplit("patch", "--data", Data, "--plugins", txt, "--out", Out, "--quiet");
        }

        /// <summary>The patch run with a log file (what --verbose shows), for the log-line tests.</summary>
        public (int Code, string Stdout, string Stderr, string Log) PatchLogged(params string[] active)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, active.Select(a => "*" + a));
            var log = Path.Combine(Dir, "patch.log");
            var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", Data, "--plugins", txt, "--out", Out, "--quiet", "--log", log);
            return (code, stdout, stderr, File.Exists(log) ? File.ReadAllText(log) : "");
        }

        readonly List<GameData> opened = new();
        public IStarfieldModGetter OpenPatch()
        {
            var g = new GameData(Data, [Out]);
            opened.Add(g);
            return g.Open("ConflictPatch.esm");
        }

        public void ConflictIsClean()
        {
            var (code, stdout, stderr) = ExeTests.RunSplit("conflict", "--data", Data, "--plugins", Path.Combine(Out, "Plugins-with-patch.txt"),
                "--extra-data", Out, "--out", Path.Combine(Dir, "report"), "--quiet");
            Assert.True(code == 0, stdout + stderr);
            Assert.StartsWith("RESULT: OK, 0 lost-change entries", ExeTests.ResultLine(stdout));
        }

        public override void Dispose()
        {
            foreach (var g in opened) g.Dispose();
            base.Dispose();
        }
    }

    // 2026-11-22 (relay step 13, plan step 10's log read on real data): the log had no line for a record built as a patch
    // record, for one left out because it would equal today's, or for a record type that isn't built (NAVI's reason
    // was only in the report). Every record the patch decides on now has a log line saying what and why. The
    // not-built and left-out lines are checked on real data (NAVI and a quest), since a made-up game has neither.
    [Fact]
    public void The_log_has_a_line_for_every_record_built_or_left_out()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => Game.CellIn(m, c, game.Exterior).WaterHeight = 7);
        game.Mod("ModB.esm", (m, b, c) => Game.CellIn(m, c, game.Exterior).WaterEnvironmentMap = "modb.dds");
        var (code, stdout, stderr, log) = game.PatchLogged("Base.esm", "ModA.esm", "ModB.esm");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"patch: Cell B_Ext [{game.Exterior}] built: 1 field(s) forwarded (WaterHeight from ModA.esm)", log);
        Assert.Contains($"patch: cell B_Ext [{game.Exterior}] goes in worldspace {game.World}", log);
        Assert.Contains($"patch: worldspace B_World [{game.World}] added as the parent of 1 cell(s)", log);
    }

    // 2026-11-22 (relay step 8, real data): two city cells' only "lost" change was their one city-map component with the
    // file name in other letter case, and the entry-by-entry merge put both copies in. A component's kind is its identity.
    // (Step 8d made a case-only file name "No effect", so the two files here differ by a letter as well.)
    [Fact]
    public void Two_versions_of_one_component_never_both_go_in()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => { var x = Game.CellIn(m, c, game.Interior); x.Components.Clear(); x.Components.Add(Game.CityMap("Maps\\Town.dat")); });
        game.Mod("ModB.esm", (m, b, c) => { var x = Game.CellIn(m, c, game.Interior); x.Components.Clear(); x.Components.Add(Game.CityMap("MAPS\\CITY.DAT")); });
        var (code, stdout, stderr) = game.Patch("Base.esm", "ModA.esm", "ModB.esm");
        Assert.True(code == 0, stdout + stderr);
        // the winner's component stays the only one, so the cell would equal today's and is left out
        Assert.StartsWith("RESULT: OK, nothing to patch", ExeTests.ResultLine(stdout));
        Assert.Contains("the patched record would equal today's", File.ReadAllText(Path.Combine(game.Out, "patch-report.md")));
    }

    [Fact]
    public void Cells_worldspaces_placed_objects_and_navmeshes_are_built()
    {
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(ICellGetter)));
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(IWorldspaceGetter)));
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(IPlacedObjectGetter)));
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(IPlacedNpcGetter)));
        Assert.Null(PatchCommand.WhyNotBuilt(typeof(INavigationMeshGetter)));
        Assert.Contains("navmesh info map", PatchCommand.WhyNotBuilt(typeof(INavigationMeshInfoMapGetter)));
        Assert.Contains("scenes and dialogue branches", PatchCommand.WhyNotBuilt(typeof(ISceneGetter)));
    }

    static MemorySlice<byte> Nnam(byte b) => new byte[] { b, 0, 0, 0 };

    // step 8c: a navmesh one mod changes and another (the winner) leaves alone goes in whole, inside its cell
    [Fact]
    public void A_navmesh_a_later_mod_left_alone_is_forwarded_whole_into_its_cell()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => { var n = Game.NavIn(m, c, game.Navmesh); n.NavmeshGeometry = Game.Geometry(game.Interior, 5); n.NNAM = Nnam(7); });
        game.Mod("ModB.esm", (m, b, c) => Game.NavIn(m, c, game.Navmesh).EditorID = "B_NavmRenamed");
        var (code, stdout, stderr) = game.Patch("Base.esm", "ModA.esm", "ModB.esm");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("2 records, ", ExeTests.ResultLine(stdout));
        var patch = game.OpenPatch();
        var cell = Assert.Single(Assert.Single(Assert.Single(patch.Cells).SubBlocks).Cells);
        Assert.Equal(game.Interior, cell.FormKey);
        Assert.Empty(cell.Temporary);
        var n = Assert.Single(cell.NavigationMeshes);
        Assert.Equal(game.Navmesh, n.FormKey);
        Assert.Equal("B_NavmRenamed", n.EditorID);
        Assert.Equal(5f, Assert.Single(n.NavmeshGeometry!.Vertices).Point.X);
        Assert.Equal(new byte[] { 7, 0, 0, 0 }, n.NNAM!.Value.ToArray());
        Assert.Equal(2, patch.EnumerateMajorRecords().Count());
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        Assert.Contains("the parent of patched navmeshes", report);
        Assert.DoesNotContain("Not built", report);
        // 0.41.0: the decisions say that the cell is there only as the parent
        var d = Decisions(game);
        var parent = d.GetProperty("records").EnumerateArray().Single(r => r.GetProperty("formKey").GetString() == game.Interior.ToString());
        Assert.Equal((true, true, null, 0), (parent.GetProperty("inPatch").GetBoolean(), parent.GetProperty("parentOnly").GetBoolean(), parent.GetProperty("leaveAloneLine").GetString(), parent.GetProperty("fields").GetArrayLength()));
        Assert.Contains(d.GetProperty("notes").EnumerateArray(), x => x.GetString()!.Contains("is in the patch as the parent of"));
        game.ConflictIsClean();
        CheckIsClean(game);
        if (Environment.GetEnvironmentVariable("SFMODCHECK_PATCH_NAVMESH_KEEP") is { Length: > 0 } keep)
            foreach (var (from, to) in new[] { (game.Data, "Data"), (game.Out, "patch") })
            {
                Directory.CreateDirectory(Path.Combine(keep, to));
                foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(keep, to, Path.GetFileName(f)), true);
            }
    }

    static JsonElement Decisions(Game game) => JsonDocument.Parse(File.ReadAllText(Path.Combine(game.Out, "patch-decisions.json"))).RootElement;

    /// <summary>Runs patch on Base, ModA and ModB with these choices for the navmesh: in a file, or each as a --pick.</summary>
    static (int Code, string Stdout, string Stderr, string Log) PatchNavmesh(Game game, bool file, params string[] choices)
    {
        var (txt, list, log) = (Path.Combine(game.Dir, "Plugins.txt"), Path.Combine(game.Dir, "choices.txt"), Path.Combine(game.Dir, "patch.log"));
        File.WriteAllLines(txt, ["*Base.esm", "*ModA.esm", "*ModB.esm"]);
        var lines = choices.Select(c => game.Navmesh + c).ToArray();
        File.WriteAllLines(list, lines);
        var (code, stdout, stderr) = ExeTests.RunSplit(["patch", "--data", game.Data, "--plugins", txt, "--out", game.Out, "--quiet", "--log", log, .. file ? ["--choices", list] : lines.SelectMany(l => new[] { "--pick", l })]);
        return (code, stdout, stderr, File.ReadAllText(log));
    }

    // 0.41.0: the navmesh rules name a line of the choices file where they name a --pick
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_choices_for_one_navmeshs_mesh_stop_the_run(bool file)
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => Game.NavIn(m, c, game.Navmesh).NavmeshGeometry = Game.Geometry(game.Interior, 5));
        game.Mod("ModB.esm", (m, b, c) => Game.NavIn(m, c, game.Navmesh).NavmeshGeometry = Game.Geometry(game.Interior, 6));
        var run = PatchNavmesh(game, file, ":NavmeshGeometry=ModA.esm", ":NNAM=ModB.esm");
        Assert.Equal((2, $"RESULT: CANNOT BUILD ({(file ? "two choices" : "two --pick options")} name different plugins for one navmesh's mesh)"), (run.Code, ExeTests.ResultLine(run.Stdout)));
        Assert.Contains((file ? $"choices.txt line 1 ({game.Navmesh}:NavmeshGeometry=ModA.esm) and choices.txt line 2 ({game.Navmesh}:NNAM=ModB.esm)"
            : $"--pick {game.Navmesh}:NavmeshGeometry=ModA.esm and --pick {game.Navmesh}:NNAM=ModB.esm") + " name two plugins for the mesh of navmesh B_Navm", run.Stderr);
        Assert.Contains($"keep only the {(file ? "choice" : "--pick")} that names the plugin whose mesh you want", run.Stderr);
        Assert.False(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_choice_for_a_mesh_field_takes_the_whole_mesh_and_outranks_one_for_the_whole_navmesh(bool file)
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => Game.NavIn(m, c, game.Navmesh).NavmeshGeometry = Game.Geometry(game.Interior, 5));
        game.Mod("ModB.esm", (m, b, c) => Game.NavIn(m, c, game.Navmesh).NavmeshGeometry = Game.Geometry(game.Interior, 6));
        var run = PatchNavmesh(game, file, "=ModB.esm", ":NNAM=ModA.esm");
        Assert.True(run.Code == 0, run.Stdout + run.Stderr);
        Assert.Equal(5f, Assert.Single(Assert.Single(Assert.Single(Assert.Single(Assert.Single(game.OpenPatch().Cells).SubBlocks).Cells).NavigationMeshes).NavmeshGeometry!.Vertices).Point.X);
        Assert.Contains($"WARNING: {(file ? $"choices.txt line 1 ({game.Navmesh}=ModB.esm)" : $"--pick {game.Navmesh}=ModB.esm")} was not used: {(file ? "choices.txt line 2" : "the --pick")} on NNAM (ModA.esm) decides that navmesh's whole mesh, " +
                        "and a choice for a field ranks above one for the whole record", run.Stderr);
        var by = file ? "choices.txt line 2" : "--pick";
        var report = File.ReadAllText(Path.Combine(game.Out, "patch-report.md"));
        Assert.Contains($"{by}: ModA.esm's whole mesh is used", report);
        Assert.Contains($"picked with {by} (part of the navmesh's mesh)", report);
        Assert.Contains($"{by} takes ModA.esm's whole mesh", run.Log);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_choice_for_a_whole_navmesh_whose_mesh_is_no_choice_field_names_the_line_that_takes_it(bool file)
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => Game.NavIn(m, c, game.Navmesh).NavmeshGeometry = Game.Geometry(game.Interior, 5));
        game.Mod("ModB.esm", (m, b, c) => Game.NavIn(m, c, game.Navmesh).EditorID = "B_NavmRenamed");
        var run = PatchNavmesh(game, file, "=ModB.esm");
        Assert.True(run.Code == 0, run.Stdout + run.Stderr);
        Assert.Contains($"so a whole-record {(file ? "choice" : "--pick")} leaves it alone; to take ModB.esm's mesh, use {(file ? "the line" : "--pick")} {game.Navmesh}:NavmeshGeometry=ModB.esm", run.Stderr);
    }

    // review round 2 of 0.41.0: a choice for a field outside the mesh doesn't hide what the mesh's own rules say of a choice for the whole navmesh.
    // The reasons are 0.40.0's for the same two --pick options (its words for the first: "and a field --pick ranks above a whole-record --pick")
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_choice_for_another_field_of_a_navmesh_doesnt_hide_who_decides_the_mesh(bool file)
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => { var n = Game.NavIn(m, c, game.Navmesh); (n.EditorID, n.NavmeshGeometry) = ("B_NavmA", Game.Geometry(game.Interior, 5)); });
        game.Mod("ModB.esm", (m, b, c) => { var n = Game.NavIn(m, c, game.Navmesh); (n.EditorID, n.NavmeshGeometry) = ("B_NavmB", Game.Geometry(game.Interior, 6)); });
        var run = PatchNavmesh(game, file, "=ModA.esm", ":EditorID=ModA.esm", ":NNAM=ModB.esm");
        Assert.True(run.Code == 0, run.Stdout + run.Stderr);
        Assert.Equal([$"WARNING: {(file ? $"choices.txt line 1 ({game.Navmesh}=ModA.esm)" : $"--pick {game.Navmesh}=ModA.esm")} was not used: {(file ? "choices.txt line 3" : "the --pick")} on NNAM (ModB.esm) decides that navmesh's whole mesh, " +
                      "and a choice for a field ranks above one for the whole record"], Warnings(run.Stderr));

        // a choice for the whole navmesh that names the mesh's plugin got the mesh it asked for
        run = PatchNavmesh(game, file, "=ModA.esm", ":EditorID=ModB.esm", ":NNAM=ModA.esm");
        Assert.Equal((0, ""), (run.Code, string.Join(" ", Warnings(run.Stderr))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_choice_for_another_field_of_a_navmesh_doesnt_hide_the_line_that_takes_the_mesh(bool file)
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => Game.NavIn(m, c, game.Navmesh).EditorID = "B_NavmA");
        game.Mod("ModB.esm", (m, b, c) => { var n = Game.NavIn(m, c, game.Navmesh); (n.EditorID, n.NavmeshGeometry) = ("B_NavmB", Game.Geometry(game.Interior, 6)); });
        var run = PatchNavmesh(game, file, "=ModB.esm", ":EditorID=ModA.esm");
        Assert.True(run.Code == 0, run.Stdout + run.Stderr);
        Assert.Equal([$"WARNING: {(file ? $"choices.txt line 1 ({game.Navmesh}=ModB.esm)" : $"--pick {game.Navmesh}=ModB.esm")} was not used: that navmesh's mesh isn't a field the winner and another plugin both changed, " +
                      $"so a whole-record {(file ? "choice" : "--pick")} leaves it alone; to take ModB.esm's mesh, use {(file ? "the line" : "--pick")} {game.Navmesh}:NavmeshGeometry=ModB.esm"], Warnings(run.Stderr));
    }

    static string[] Warnings(string stderr) => stderr.Split('\n', StringSplitOptions.TrimEntries).Where(l => l.StartsWith("WARNING: ")).ToArray();

    // review round 2 of 0.41.0: a refused cell can still be in the patch as the parent of patched objects, and no choice for it was used
    [Fact]
    public void No_choice_for_a_refused_record_counts_as_used_when_it_is_in_only_as_a_parent()
    {
        var plan = new PatchCommand.Plan();
        var fk = FormKey.Factory("000801:Base.esm");
        plan.NotBuilt.Add(new(fk, "Cell", "B_Cell", "it could not be built (X: y)", new()));
        plan.Records.Add(new(fk, "Cell", "B_Cell", new Cell(fk, StarfieldRelease.Starfield), new(), new(), new(), new()) { Parent = true, Versions = [], MadeFrom = null! });
        plan.Choices.Add(new(fk, "Cell", "B_Cell", "Name", "ModB.esm", "ModA.esm", true, "--pick: ModA.esm's value is used"));
        List<PatchCommand.Pick> picks = [new(fk, "Name", "ModA.esm") { Used = true }, new(fk, null, "ModB.esm") { Why = "a choice for a field ranks above" }];
        PatchCommand.UnusePicksOfLeftOut(plan, picks);
        Assert.All(picks, pk => Assert.Equal((false, null), (pk.Used, pk.Why)));
        Assert.Empty(plan.Choices);
    }

    // a partial copy that holds only a part of the mesh can't give it: no ready-made line, and a line for it is not used
    [Fact]
    public void A_navmesh_copy_without_its_whole_mesh_gets_no_ready_made_line()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) =>
        {
            var n = Game.NavIn(m, c, game.Navmesh);
            n.MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag;
            (n.NavmeshGeometry, n.NNAM, n.EditorID) = (null, Nnam(7), "B_NavmA");
        });
        game.Mod("ModB.esm", (m, b, c) => { var n = Game.NavIn(m, c, game.Navmesh); (n.NNAM, n.PreCutMapEntries) = (Nnam(9), n.PreCutMapEntries); });
        var run = PatchNavmesh(game, true, ":NNAM=ModA.esm");
        Assert.Contains($"WARNING: choices.txt line 1 ({game.Navmesh}:NNAM=ModA.esm) was not used: ModA.esm's copy of that navmesh is partial and doesn't hold its whole mesh", run.Stderr);
        var values = PatchChoicesTests.Field(Decisions(game), game.Navmesh.ToString(), "NNAM").GetProperty("values").EnumerateArray().ToList();
        Assert.Equal([$"{game.Navmesh}:NNAM=Base.esm", null, null], values.Select(v => v.GetProperty("choicesLine").GetString()));
        Assert.Equal("ModA.esm", values[1].GetProperty("plugin").GetString());
        Assert.NotNull(values[1].GetProperty("value").GetString());
        Assert.False(values[1].GetProperty("sameAsPatch").GetBoolean());
    }

    [Fact]
    public void A_cell_that_failed_to_build_but_is_a_parent_says_so()
    {
        var plan = new PatchCommand.Plan();
        var fk = FormKey.Factory("000801:Base.esm");
        plan.NotBuilt.Add(new(fk, "Cell", "B_Cell", "it could not be built (X: y)", new()));
        PatchCommand.NoteNotBuiltParent(plan, fk, "1 patched placed object");
        var row = Assert.Single(plan.NotBuilt);
        Assert.StartsWith("it could not be built (X: y); it is in the patch only as the parent of 1 patched placed object", row.Why);
        Assert.EndsWith("so its own lost changes are still not patched", row.Why);
    }

    (int Code, string Stdout, string Stderr) PickRun(Game game, string[] active, params string[] picks)
    {
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, active.Select(a => "*" + a));
        var args = new List<string> { "patch", "--data", game.Data, "--plugins", txt, "--out", game.Out, "--quiet" };
        foreach (var p in picks) { args.Add("--pick"); args.Add(p); }
        return ExeTests.RunSplit(args.ToArray());
    }

    // code review 0.13.0, round 2: a parent cell left out after all (its worldspace couldn't be read again) has one
    // corrected "Not built" row, and its parent note goes
    [Fact]
    public void A_parent_cell_whose_worldspace_fails_keeps_one_corrected_row()
    {
        var plan = new PatchCommand.Plan();
        var fk = FormKey.Factory("000801:Base.esm");
        var other = FormKey.Factory("000802:Base.esm");
        var w = FormKey.Factory("000900:Base.esm");
        plan.NotBuilt.Add(new(fk, "Cell", "B_Cell", "it could not be built (X: y)", new()));
        PatchCommand.NoteNotBuiltParent(plan, fk, "1 patched placed object");
        plan.Notes.Add($"Cell B_Cell [{fk}] is in the patch as the parent of 1 patched placed object: the record as the game uses it today, with no field changed");
        plan.Notes.Add($"Cell B_Other [{other}] is in the patch as the parent of 1 patched navmesh: the record as the game uses it today, with no field changed");
        Assert.True(PatchCommand.NoteParentDropped(plan, fk, w));
        var row = Assert.Single(plan.NotBuilt);
        Assert.StartsWith("it could not be built (X: y); it was needed as the parent", row.Why);
        Assert.DoesNotContain("it is in the patch only", row.Why);
        Assert.Contains($"its worldspace {w} could not be read again", row.Why);
        Assert.Contains($"[{other}]", Assert.Single(plan.Notes));
        // a parent cell with no row of its own: its note goes, and the caller adds the row
        Assert.False(PatchCommand.NoteParentDropped(plan, other, w));
        Assert.Empty(plan.Notes);
    }

    // 0.36.1, code review round 2: a cell whose own build failed is in only as a parent, and a link of it then can't be
    // renumbered: its row no longer says that it is in the patch
    [Fact]
    public void A_parent_cell_refused_for_a_link_keeps_one_corrected_row()
    {
        var plan = new PatchCommand.Plan();
        PatchCommand.PatchRecord Rec(IMajorRecord r, string type, bool parent) =>
            new(r.FormKey, type, r.EditorID, r, new(), new() { "Base.esm" }, new(), new()) { Parent = parent, Versions = [], MadeFrom = [] };
        var cell = new Cell(FormKey.Factory("000801:Base.esm"), StarfieldRelease.Starfield) { EditorID = "B_Cell" };
        var obj = new PlacedObject(FormKey.Factory("000811:Base.esm"), StarfieldRelease.Starfield);
        plan.Records.AddRange([Rec(cell, "Cell", true), Rec(obj, "PlacedObject", false)]);
        plan.RefPlaces[obj.FormKey] = new(cell.FormKey, false);
        plan.NotBuilt.Add(new(cell.FormKey, "Cell", "B_Cell", "it could not be built (X: y)", new()));
        PatchCommand.NoteNotBuiltParent(plan, cell.FormKey, "1 patched placed object");

        PatchCommand.DropRefused(plan, cell.FormKey, "it has a link");

        Assert.Empty(plan.Records);
        Assert.Equal("it could not be built (X: y)", Assert.Single(plan.NotBuilt, r => r.FormKey == cell.FormKey).Why);
        Assert.Contains(plan.NotBuilt, r => r.FormKey == obj.FormKey);
        Assert.Contains("was needed only as the parent of patched records", Assert.Single(plan.Notes));
    }

    // code review 0.13.0, round 3: the worldspace-failure branch itself. A cell there only as a parent gets a note (it has
    // no changes to redo), a cell with changes of its own gets one row, a cell whose own build failed keeps its one
    // corrected row, and every object in them gets its own row
    [Fact]
    public void Cells_of_a_worldspace_that_fails_leave_with_one_explanation_each()
    {
        var plan = new PatchCommand.Plan();
        var w = FormKey.Factory("000900:Base.esm");
        PatchCommand.PatchRecord Rec(IMajorRecord r, string type, bool parent) =>
            new(r.FormKey, type, r.EditorID, r, new(), new() { "Base.esm" }, new(), new()) { Parent = parent, Versions = [], MadeFrom = [] };
        var pure = new Cell(FormKey.Factory("000801:Base.esm"), StarfieldRelease.Starfield) { EditorID = "B_Pure" };
        var own = new Cell(FormKey.Factory("000802:Base.esm"), StarfieldRelease.Starfield) { EditorID = "B_Own" };
        var failed = new Cell(FormKey.Factory("000803:Base.esm"), StarfieldRelease.Starfield) { EditorID = "B_Failed" };
        var obj = new PlacedObject(FormKey.Factory("000811:Base.esm"), StarfieldRelease.Starfield);
        var obj2 = new PlacedObject(FormKey.Factory("000813:Base.esm"), StarfieldRelease.Starfield);
        var cells = new List<PatchCommand.PatchRecord> { Rec(pure, "Cell", true), Rec(own, "Cell", false), Rec(failed, "Cell", true) };
        plan.Records.AddRange(cells);
        plan.Records.Add(Rec(obj, "PlacedObject", false));
        plan.Records.Add(Rec(obj2, "PlacedObject", false));
        plan.RefPlaces[obj.FormKey] = new(pure.FormKey, false);
        plan.RefPlaces[obj2.FormKey] = new(failed.FormKey, false);
        plan.NotBuilt.Add(new(failed.FormKey, "Cell", "B_Failed", "it could not be built (X: y)", new()));
        PatchCommand.NoteNotBuiltParent(plan, failed.FormKey, "1 patched placed object");
        foreach (var c in new[] { pure, failed })
            plan.Notes.Add($"Cell {c.EditorID} [{c.FormKey}] is in the patch as the parent of 1 patched placed object: the record as the game uses it today, with no field changed");

        PatchCommand.DropCellsOfLostWorld(plan, w, cells);

        Assert.Empty(plan.Records);
        Assert.DoesNotContain(plan.NotBuilt, r => r.FormKey == pure.FormKey);
        var note = Assert.Single(plan.Notes);
        Assert.StartsWith($"Cell B_Pure [{pure.FormKey}] was needed only as the parent of 1 patched placed object", note);
        Assert.Contains("it has no changes of its own", note);
        Assert.Equal($"its worldspace {w} could not be read again", Assert.Single(plan.NotBuilt, r => r.FormKey == own.FormKey).Why);
        var f = Assert.Single(plan.NotBuilt, r => r.FormKey == failed.FormKey);
        Assert.StartsWith("it could not be built (X: y); it was needed as the parent", f.Why);
        foreach (var o in new[] { obj, obj2 })
            Assert.Equal($"the worldspace {w} of its cell could not be read again", Assert.Single(plan.NotBuilt, r => r.FormKey == o.FormKey).Why);
        Assert.Equal(4, plan.NotBuilt.Count);   // the two cells with changes and the two objects; the pure parent has only its note
    }

    // code review 0.13.0, round 4: each object that leaves with its cell gets a log line, a pure parent with no children
    // left reads "patched objects" (not "the parent of , but"), and a child with no place fails loudly
    [Fact]
    public void Lost_worldspace_children_are_logged_and_never_left_without_a_place()
    {
        Assert.Equal("patched objects", PatchCommand.ChildrenText([]));
        var w = FormKey.Factory("000900:Base.esm");
        PatchCommand.PatchRecord Rec(IMajorRecord r, string type, bool parent) =>
            new(r.FormKey, type, r.EditorID, r, new(), new() { "Base.esm" }, new(), new()) { Parent = parent, Versions = [], MadeFrom = [] };
        var cell = new Cell(FormKey.Factory("000801:Base.esm"), StarfieldRelease.Starfield) { EditorID = "B_Pure" };
        var obj = new PlacedObject(FormKey.Factory("000811:Base.esm"), StarfieldRelease.Starfield);

        var plan = new PatchCommand.Plan();
        var cells = new List<PatchCommand.PatchRecord> { Rec(cell, "Cell", true) };
        plan.Records.AddRange(cells);
        plan.Records.Add(Rec(obj, "PlacedObject", false));
        plan.RefPlaces[obj.FormKey] = new(cell.FormKey, false);
        using var s = new Sandbox();
        var log = Path.Combine(s.Dir, "log.txt");
        Assert.Null(Log.ToFile(log));
        try { PatchCommand.DropCellsOfLostWorld(plan, w, cells); }
        finally { Log.Close(); }
        Assert.Contains($"patch: PlacedObject {obj.FormKey} not built: the worldspace {w} of its cell could not be read again", File.ReadAllText(log));

        // the cell's only child already left the plan: the note still reads well
        var plan2 = new PatchCommand.Plan();
        var cells2 = new List<PatchCommand.PatchRecord> { Rec(cell, "Cell", true) };
        plan2.Records.AddRange(cells2);
        PatchCommand.DropCellsOfLostWorld(plan2, w, cells2);
        Assert.Contains("was needed only as the parent of patched objects, but", Assert.Single(plan2.Notes));

        // a placed object with no place is a bug: it fails instead of staying without its cell
        var plan3 = new PatchCommand.Plan();
        var cells3 = new List<PatchCommand.PatchRecord> { Rec(cell, "Cell", true) };
        plan3.Records.AddRange(cells3);
        plan3.Records.Add(Rec(obj, "PlacedObject", false));
        // round 5: with a message that names the record and says it is a bug to report (not a bare KeyNotFoundException)
        var e = Assert.Throws<InvalidOperationException>(() => PatchCommand.DropCellsOfLostWorld(plan3, w, cells3));
        Assert.Contains($"PlacedObject [{obj.FormKey}] has no planned place in a cell", e.Message);
        Assert.Contains("a bug in sf-mod-check: please report it with the --log file", e.Message);
    }

    // code review 0.13.0, round 5: a field pick's row credits a dropped change to the version that brought the value in
    // (0 for the first version's value), so a plugin that only carried it forward isn't named
    [Fact]
    public void IntroducedAt_credits_the_version_that_brought_the_value_in()
    {
        object?[] values = ["base", "a", "a", "c", "c"];
        Assert.Equal(1, PatchCommand.IntroducedAt(i => values[i], 2));
        Assert.Equal(3, PatchCommand.IntroducedAt(i => values[i], 4));
        Assert.Equal(0, PatchCommand.IntroducedAt(i => new object?[] { "x", "x", "x" }[i], 2));
        Assert.Equal(0, PatchCommand.IntroducedAt(i => values[i], 0));
        // round 6: the first version's value held again after another plugin changed it is nobody's change
        Assert.Equal(0, PatchCommand.IntroducedAt(i => new object?[] { "x", "y", "x" }[i], 2));
        Assert.Equal(0, PatchCommand.IntroducedAt(i => new object?[] { null, "y", null, null }[i], 3));
    }

    // code review 0.13.0, round 7: a parent cell whose record can't be composed takes its placed object out with a row
    // that says so, and the rest of the patch is still written (before, the exception stopped the whole run)
    [Fact]
    public void A_parent_cell_that_cant_be_built_leaves_with_its_objects()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => Move(Game.RefIn(m, c, game.RefInterior)));
        game.Mod("ModB.esm", (m, b, c) => Game.RefIn(m, c, game.RefInterior).Scale = 2);
        game.Mod("ModW.esm", (m, b, c) => Game.WorldIn(m, b).EnvironmentMap = "modw.dds");
        game.Mod("ModV.esm", (m, b, c) => Game.WorldIn(m, b).WaterEnvironmentMap = "modv.dds");
        var plan = InProcessPlan(game, ["Base.esm", "ModA.esm", "ModB.esm", "ModW.esm", "ModV.esm"], fk => fk == game.Interior);
        Assert.DoesNotContain(plan.Records, r => r.FormKey == game.Interior || r.FormKey == game.RefInterior);
        var row = Assert.Single(plan.NotBuilt, r => r.FormKey == game.RefInterior);
        Assert.Equal($"its cell {game.Interior} could not be built (InvalidOperationException: made to fail by a test)", row.Why);
        Assert.Contains(plan.Records, r => r.FormKey == game.World);   // the rest of the patch is still there
    }

    // round 7: a worldspace whose own build failed but is needed as a patched cell's parent goes in as the game uses it
    // today, and its "Not built" row says so; one whose parent copy can't be built either takes its cells out with it
    [Theory]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public void A_worldspace_that_failed_to_build_but_is_a_parent_says_so(int failures)
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => Game.CellIn(m, c, game.Exterior).WaterHeight = 7);
        game.Mod("ModB.esm", (m, b, c) => Game.CellIn(m, c, game.Exterior).WaterEnvironmentMap = "modb.dds");
        game.Mod("ModW.esm", (m, b, c) => Game.WorldIn(m, b).EnvironmentMap = "modw.dds");
        game.Mod("ModV.esm", (m, b, c) => Game.WorldIn(m, b).WaterEnvironmentMap = "modv.dds");
        int left = failures;
        var plan = InProcessPlan(game, ["Base.esm", "ModA.esm", "ModB.esm", "ModW.esm", "ModV.esm"], fk => fk == game.World && left-- > 0);
        var row = Assert.Single(plan.NotBuilt, r => r.FormKey == game.World);
        Assert.StartsWith("it could not be built (InvalidOperationException: made to fail by a test)", row.Why);
        if (failures == 1)
        {
            Assert.Contains("; it is in the patch only as the parent of 1 patched cell, as the game uses it today, so its own lost changes are still not patched", row.Why);
            Assert.True(Assert.Single(plan.Records, r => r.FormKey == game.World).Parent);
            Assert.Contains(plan.Records, r => r.FormKey == game.Exterior);
        }
        else
        {
            Assert.DoesNotContain(plan.Records, r => r.FormKey == game.World || r.FormKey == game.Exterior);
            Assert.Equal($"its worldspace {game.World} could not be built (InvalidOperationException: made to fail by a test)",
                Assert.Single(plan.NotBuilt, r => r.FormKey == game.Exterior).Why);
        }
    }

    // code review 0.13.0, round 8: a navmesh left out with its parent cell takes its pick's row with it, and the pick
    // counts as not used, with the "Not built" reason (before, the report said the picked mesh was used)
    [Fact]
    public void A_pick_on_a_navmesh_left_out_with_its_cell_is_not_used()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => Game.NavIn(m, c, game.Navmesh).NavmeshGeometry = Game.Geometry(game.Interior, 5));
        game.Mod("ModB.esm", (m, b, c) => Game.NavIn(m, c, game.Navmesh).NavmeshGeometry = Game.Geometry(game.Interior, 6));
        var pick = new PatchCommand.Pick(game.Navmesh, "NavmeshGeometry", "ModA.esm");
        var plan = InProcessPlan(game, ["Base.esm", "ModA.esm", "ModB.esm"], fk => fk == game.Interior, [pick]);
        Assert.Contains(plan.NotBuilt, r => r.FormKey == game.Navmesh);
        Assert.DoesNotContain(plan.Choices, c => c.FormKey == game.Navmesh);
        Assert.False(pick.Used);
        Assert.StartsWith("that record isn't built: its cell ", pick.Why);
    }

    /// <summary>The patch plan worked out in this process (as `patch` does), with Compose made to fail for the records
    /// <paramref name="fails"/> picks.</summary>
    static PatchCommand.Plan InProcessPlan(Game game, string[] active, Func<FormKey, bool> fails, List<PatchCommand.Pick>? picks = null)
    {
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, active.Select(a => "*" + a));
        var lo = LoadOrderSetup.Build(game.Data, txt);
        try
        {
            PatchCommand.ComposeFailsForTest.Value = fails;
            return PatchCommand.Build(lo, Analyzer.Run(lo.Plugins), new HashSet<string>(), picks ?? new());
        }
        finally
        {
            PatchCommand.ComposeFailsForTest.Value = null;
            foreach (var p in lo.Plugins) p.Mod.Dispose();
        }
    }

    [Fact]
    public void Readme_and_agents_say_placed_objects_and_navmeshes_are_built()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "Program.cs"))) dir = dir.Parent;
        Assert.True(dir != null, "src\\Program.cs not found above " + AppContext.BaseDirectory);
        string Text(string f) => File.ReadAllText(Path.Combine(dir!.FullName, f)).ReplaceLineEndings(" ").Replace("  ", " ");
        // 0.19.0: dialogue topics and lines are built; scenes and dialogue branches are still left to xEdit
        Assert.Contains("**What it doesn't build yet:** scenes and dialogue branches (SCEN and DLBR)", Text("README.md"));
        Assert.Contains("**Quests and dialogue** (since 0.19.0)", Text("README.md"));
        Assert.Contains("dialogue topics and lines since 0.19.0", Text("AGENTS.md"));
        Assert.Contains("`patch` builds dialogue topics and dialogue lines (DIAL and INFO)", Text("CHANGELOG.md"));
        Assert.Contains("**Placed objects** (since 0.13.0", Text("README.md"));
        Assert.Contains("**Navmeshes** (since 0.13.0)", Text("README.md"));
        Assert.Contains("cells, worldspaces, placed objects and navmeshes are built since 0.13.0", Text("AGENTS.md"));
        Assert.Contains("and placed objects and navmeshes, each inside its cell", Text("AGENTS.md"));
        Assert.Contains("`patch` builds placed objects", Text("CHANGELOG.md"));
        Assert.Contains("`patch` builds navmeshes", Text("CHANGELOG.md"));
        // relay step 22: a field pick works on any field and can add a record with no lost change
        Assert.Contains("**A field pick works on any field** (since 0.13.0)", Text("README.md"));
        Assert.Contains("Since 0.13.0 a field pick works on any field", Text("AGENTS.md"));
        Assert.Contains("A field `--pick` (`<FormKey>:<Field>=<plugin>`) now works on any field", Text("CHANGELOG.md"));
    }

    /// <summary>Adds an empty component name (BFCB) to the plugin's one record of this type, a real fault that Mutagen can't
    /// read, so every command reads the plugin without that record's fields.</summary>
    internal static void MakeUnreadable(string path, string sig, params string[] editorIds)
    {
        var bytes = File.ReadAllBytes(path);
        int hit = 0;
        bool Wanted(RawRecord rec) => editorIds.Length == 0 ? hit == 0
            : Subrecords.Parse(PluginEdit.Body(bytes, rec), out _).Any(f => f.Type == "EDID" && editorIds.Contains(System.Text.Encoding.UTF8.GetString(f.Data).TrimEnd('\0')));
        bytes = PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, stored) => rec.Sig != sig || !Wanted(rec) || hit++ < 0 ? null
            : new PluginEdit.RecordChange(rec.FormId, body => PluginEdit.PackFields(Subrecords.Parse(body, out _).SelectMany(f =>
                f.Type == "EDID" ? new[] { f, ("BFCB", new byte[] { 0 }), ("BFCE", Array.Empty<byte>()) } : [f]))));
        Assert.True(hit == Math.Max(1, editorIds.Length), $"{path}: {hit} {sig}");
        File.WriteAllBytes(path, bytes);
    }

    // 0.36.0, code review round 6: a parent cell or worldspace whose last copy Mutagen can't read went into the patch from
    // that copy's EditorID alone, "as the game uses it today", and the patch then undid the mod's cell. The objects in it
    // are now "Not built" with the reason.
    [Theory]
    [InlineData("CELL")]
    [InlineData("WRLD")]
    public void A_parent_that_mutagen_cant_read_is_not_built(string sig)
    {
        using var game = new Game();
        var (cell, placed) = sig == "CELL" ? (game.Interior, game.RefInterior) : (game.Exterior, game.RefExterior);
        game.Mod("ModA.esm", (m, b, c) => Move(Game.RefIn(m, c, placed)));
        game.Mod("ModB.esm", (m, b, c) => Game.RefIn(m, c, placed).Scale = 2);
        game.Mod("ModC.esm", (m, b, c) => { if (sig == "CELL") Game.CellIn(m, c, cell).WaterHeight = 7; else Game.WorldIn(m, b).WaterEnvironmentMap = "modc.dds"; });
        MakeUnreadable(Path.Combine(game.Data, "ModC.esm"), sig);
        var (code, stdout, stderr) = game.Patch("Base.esm", "ModA.esm", "ModB.esm", "ModC.esm");
        Assert.True(code == 2, stdout + stderr);   // 0.36.1: a record to do by hand
        Assert.Contains("Mutagen can't read ModC.esm's copy", File.ReadAllText(Path.Combine(game.Out, "patch-report.md")));
        Assert.False(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")), stdout);
    }

    // 0.36.1: an object in an exterior cell whose copy in ModC can't be read is to do by hand, with the
    // plugin named, as for an interior cell. 0.36.0 stopped with "CANNOT BUILD" or said nothing.
    [Fact]
    public void An_object_in_an_unreadable_exterior_cell_is_not_built_and_the_plugin_is_named()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => Move(Game.RefIn(m, c, game.RefExterior)));
        game.Mod("ModB.esm", (m, b, c) => Game.RefIn(m, c, game.RefExterior).Scale = 2);
        game.Mod("ModC.esm", (m, b, c) => Game.CellIn(m, c, game.Exterior).WaterHeight = 7);
        MakeUnreadable(Path.Combine(game.Data, "ModC.esm"), "CELL");
        var (code, stdout, stderr) = game.Patch("Base.esm", "ModA.esm", "ModB.esm", "ModC.esm");
        Assert.Contains($"its cell {game.Exterior} could not be built (Mutagen can't read ModC.esm's copy of it", File.ReadAllText(Path.Combine(game.Out, "patch-report.md")));
        Assert.True(code == 2, stdout + stderr);
        Assert.False(File.Exists(Path.Combine(game.Out, "ConflictPatch.esm")), stdout);
    }

    /// <summary>A mod with its own worldspace: a persistent cell W_Top and twelve exterior cells W_0 to W_11, each with one
    /// object (R_0 to R_11), and an interior cell W_In.</summary>
    static string ManyCells(Game game)
    {
        game.Mod("ModW.esm", (m, b, c) =>
        {
            var world = m.Worldspaces.AddNew("W_World");
            world.TopCell = new Cell(m) { EditorID = "W_Top" };
            var cells = new ExtendedList<Cell>();
            for (int i = 0; i < 12; i++)
            {
                var cell = new Cell(m) { EditorID = $"W_{i}", Grid = new CellGrid { Point = new P2Int(i, 0) } };
                cell.Temporary.Add(new PlacedObject(m) { EditorID = $"R_{i}", Base = b.MiscItems.Single().ToLink<IPlaceableObjectGetter>() });
                cells.Add(cell);
            }
            world.SubCells.Add(new WorldspaceBlock
            {
                GroupType = GroupTypeEnum.ExteriorCellBlock,
                Items = new ExtendedList<WorldspaceSubBlock> { new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = cells } },
            });
            var inside = new Cell(m) { EditorID = "W_In", Flags = Cell.Flag.IsInteriorCell };
            m.Cells.Add(new CellBlock { GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { inside } } } });
        });
        return Path.Combine(game.Data, "ModW.esm");
    }

    // 0.36.1: Mutagen names no record when it stops at a cell inside a worldspace. Exactly the bad ones are
    // left out, beside records it does name (an object and an interior cell), and every other record is still read.
    [Fact]
    public void Read_repair_leaves_out_exactly_the_unreadable_cells_of_a_worldspace()
    {
        using var game = new Game();
        var path = ManyCells(game);
        int all;
        using (var g = new GameData(game.Data)) all = g.Open("ModW.esm").EnumerateMajorRecords().Count();
        MakeUnreadable(path, "CELL", "W_Top", "W_3", "W_4", "W_11", "W_In");
        MakeUnreadable(path, "REFR", "R_7", "R_3");
        using var set = DataFolder.MastersFor(game.Data);
        set.Open("Base.esm");
        using var mod = ReadRepair.Open(path, set.ReadParams(), out _, out var skipped);
        Assert.NotNull(skipped);
        Assert.StartsWith("Mutagen can't read 7 records of this plugin (5 CELL, 2 REFR)", skipped);
        foreach (var id in new[] { "W_Top", "W_3", "W_4", "W_11", "W_In", "R_7", "R_3" }) Assert.Contains($" {id} (BFCB: ", skipped);
        Assert.Equal(7, ReadRepair.LeftOutOf(mod).Count);
        var read = mod.EnumerateMajorRecords().ToList();
        Assert.Equal(all - 2, read.Count);   // a cell stays with its EditorID, for its objects; an object goes
        Assert.Equal(["W_11", "W_3", "W_4", "W_In", "W_Top"], read.Where(r => ReadRepair.LeftOutOf(mod).Contains(r.FormKey)).Select(r => r.EditorID).Order(StringComparer.Ordinal));
        Assert.Contains(read, r => r.EditorID == "R_4");
    }

    // clean never changes such a plugin: it still refuses it, and Mutagen's words for a cell it doesn't name stay
    [Fact]
    public void Clean_still_refuses_a_plugin_with_an_unreadable_exterior_cell()
    {
        using var game = new Game();
        var path = ManyCells(game);
        MakeUnreadable(path, "CELL", "W_3");
        using var set = DataFolder.MastersFor(game.Data);
        set.Open("Base.esm");
        var e = Assert.Throws<EditRefusedException>(() => Clean.RemoveItms(File.ReadAllBytes(path), "ModW.esm", set));
        Assert.Contains("it doesn't say which record that is", e.Message);
    }

    static void Move(PlacedObject r) => r.Position = new P3Float(10, 20, 30);

    static void CheckIsClean(Game game)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit("check", Path.Combine(game.Out, "ConflictPatch.esm"), "--data", game.Data, "--quiet", "--no-assets");
        Assert.True(code == 0, stdout + stderr);
    }

    // a cell patched for its own sake holds the patched object too, and isn't marked as a parent
    [Fact]
    public void A_patched_cell_holds_its_patched_placed_object()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => { Game.CellIn(m, c, game.Interior).WaterHeight = 5; Move(Game.RefIn(m, c, game.RefInterior)); });
        game.Mod("ModB.esm", (m, b, c) => { Game.CellIn(m, c, game.Interior).WaterEnvironmentMap = "modb.dds"; Game.RefIn(m, c, game.RefInterior).Scale = 2; });
        var (code, stdout, stderr) = game.Patch("Base.esm", "ModA.esm", "ModB.esm");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("2 records, 2 fields forwarded", ExeTests.ResultLine(stdout));
        var cell = Assert.Single(game.OpenPatch().EnumerateMajorRecords<ICellGetter>());
        Assert.Equal((5f, "modb.dds"), (cell.WaterHeight, cell.WaterEnvironmentMap));
        Assert.Equal(game.RefInterior, Assert.Single(cell.Temporary).FormKey);
        Assert.DoesNotContain("the parent of patched placed objects", File.ReadAllText(Path.Combine(game.Out, "patch-report.md")));
        game.ConflictIsClean();
        CheckIsClean(game);
    }

    // step 8d: a city-map component's file name is a fixed path buffer (260 bytes in the game's files), raw bytes in Mutagen
    static CityMapsUsageComponent PaddedCityMap(string file)
    {
        var bytes = new byte[260];
        System.Text.Encoding.ASCII.GetBytes(file).CopyTo(bytes, 0);
        return new() { MOD2 = bytes };
    }

    static IEnumerable<System.Text.Json.JsonElement> FindAll(System.Text.Json.JsonElement e, string name)
    {
        if (e.ValueKind == System.Text.Json.JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
            {
                if (p.Name == name) yield return p.Value;
                foreach (var x in FindAll(p.Value, name)) yield return x;
            }
        else if (e.ValueKind == System.Text.Json.JsonValueKind.Array)
            foreach (var v in e.EnumerateArray())
                foreach (var x in FindAll(v, name)) yield return x;
    }

    static (int Code, string Stdout, string Stderr) Conflict(Game game, params string[] active)
    {
        var txt = Path.Combine(game.Dir, "Plugins-conflict.txt");
        File.WriteAllLines(txt, active.Select(a => "*" + a));
        return ExeTests.RunSplit("conflict", "--data", game.Data, "--plugins", txt, "--out", Path.Combine(game.Dir, "report"), "--quiet");
    }

    // step 8d (real data: two city cells): a raw file name that differs only in letter case is letter case, as a string is
    [Fact]
    public void A_raw_file_name_that_differs_only_in_letter_case_is_no_effect()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => { var x = Game.CellIn(m, c, game.Interior); x.Components.Clear(); x.Components.Add(PaddedCityMap("CityMaps\\SFBGS008\\sfCity.dat")); });
        game.Mod("ModB.esm", (m, b, c) => { var x = Game.CellIn(m, c, game.Interior); x.Components.Clear(); x.Components.Add(PaddedCityMap("CityMaps\\SFBGS008\\SFCity.dat")); });
        var (code, stdout, stderr) = Conflict(game, "Base.esm", "ModA.esm", "ModB.esm");
        Assert.True(code == 0, stdout + stderr);
        // conflict still lists the entry, rated "No effect" (letter case), as it does a case-only string
        Assert.StartsWith("RESULT: OK, 1 lost-change entries", ExeTests.ResultLine(stdout));
        using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(game.Dir, "report", "conflicts.json"))))
        {
            var diffs = FindAll(doc.RootElement, "Differences").SelectMany(d => d.EnumerateArray()).ToList();
            Assert.NotEmpty(diffs);
            Assert.All(diffs, d => Assert.True(d.GetProperty("Minor").GetBoolean(), d.ToString()));
            Assert.Contains(diffs, d => d.GetProperty("Text").GetString()!.Contains("differs only in letter case"));
        }
        Assert.Contains("No effect", File.ReadAllText(Path.Combine(game.Dir, "report", "report.md")));
        (code, stdout, stderr) = game.Patch("Base.esm", "ModA.esm", "ModB.esm");
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: OK, nothing to patch", ExeTests.ResultLine(stdout));
    }

    [Theory]
    [InlineData("maps\\a.dat", "MAPS\\A.DAT", true)]
    [InlineData("maps\\a.dat", "maps\\a.dat", false)]      // equal: nothing to call letter case
    [InlineData("maps\\a.dat", "maps\\b.dat", false)]      // another letter
    [InlineData("maps\\a.dat", "maps|a.dat", false)]       // \ and | differ by 0x20 too, but aren't letters
    [InlineData("maps\\a.dat", "MAPS\\A.DA", false)]       // another length of text
    public void Text_blob_case_only_is_a_narrow_rule(string a, string b, bool expected)
    {
        byte[] Pad(string s) { var x = new byte[32]; System.Text.Encoding.ASCII.GetBytes(s).CopyTo(x, 0); return x; }
        Assert.Equal(expected, SfModCheck.Conflict.Impact.TextBlobCaseOnly(Pad(a), Pad(b)));
        Assert.Equal(expected, SfModCheck.Conflict.Impact.TextBlobCaseOnly(new MemorySlice<byte>(Pad(a)), new MemorySlice<byte>(Pad(b))));
    }

    [Fact]
    public void Text_blob_case_only_leaves_binary_data_and_bytes_after_the_text_alone()
    {
        // 'A' and 'a' as bytes of binary data (a byte below 0x20 before them): not text
        Assert.False(SfModCheck.Conflict.Impact.TextBlobCaseOnly(new byte[] { 1, 0x41, 2 }, new byte[] { 1, 0x61, 2 }));
        // a difference after the text's zero byte is junk in the buffer, not letter case
        Assert.False(SfModCheck.Conflict.Impact.TextBlobCaseOnly(new byte[] { 0x61, 0, 0x41 }, new byte[] { 0x61, 0, 0x61 }));
        // blobs of other lengths, and a value that isn't a blob
        Assert.False(SfModCheck.Conflict.Impact.TextBlobCaseOnly(new byte[] { 0x61 }, new byte[] { 0x41, 0 }));
        Assert.False(SfModCheck.Conflict.Impact.TextBlobCaseOnly("a", "A"));
        // code review 0.13.0, round 1: a number or flags kept as bytes is no file name (65 against 97, "AB" against "ab")
        Assert.False(SfModCheck.Conflict.Impact.TextBlobCaseOnly(new byte[] { 0x41, 0, 0, 0 }, new byte[] { 0x61, 0, 0, 0 }));
        Assert.False(SfModCheck.Conflict.Impact.TextBlobCaseOnly(new byte[] { 0x41, 0x42 }, new byte[] { 0x61, 0x62 }));
        Assert.False(SfModCheck.Conflict.Impact.TextBlobCaseOnly(new byte[] { 0x41, 0x42, 0x43, 0x44 }, new byte[] { 0x61, 0x62, 0x63, 0x64 }));
        Assert.True(SfModCheck.Conflict.Impact.TextBlobCaseOnly(new byte[] { 0x41, 0x2E, 0x42, 0 }, new byte[] { 0x61, 0x2E, 0x62, 0 }));
    }

    // ---------- relay step 22: a field --pick keeps a chosen plugin's value on any field (the city-water case) ----------

    /// <summary>ModO fills the worldspace's empty water field with its own water record (and, with more, also changes
    /// its water environment map).</summary>
    static void FillWater(StarfieldMod m, IStarfieldModGetter b, bool more = false)
    {
        var water = m.Waters.AddNew("O_WaterClear");
        var w = Game.WorldIn(m, b);
        w.Water.SetTo(water);
        if (more) w.WaterEnvironmentMap = "modo.dds";
    }

    // The forwarded field (Paradiso): ModO's water is a lost change the winner ModW left alone, so patch forwards it; a
    // pick of the winner keeps the winner's (empty) value instead, and the report names the change it drops.
    [Fact]
    public void A_field_pick_keeps_the_winners_value_on_a_forwarded_field()
    {
        using var game = new Game();
        game.Mod("ModO.esm", (m, b, c) => FillWater(m, b, more: true));
        game.Mod("ModW.esm", (m, b, c) => Game.WorldIn(m, b).EnvironmentMap = "modw.dds");
        var (code0, stdout0, stderr0, log0) = PickLogged(game, ["Base.esm", "ModO.esm", "ModW.esm"]);
        Assert.True(code0 == 0, stdout0 + stderr0);
        Assert.Contains("(Water from ModO.esm, WaterEnvironmentMap from ModO.esm)", log0);   // without the pick: ModO's water is forwarded
        Directory.Delete(game.Out, true);
        var (code, stdout, stderr) = PickRun(game, ["Base.esm", "ModO.esm", "ModW.esm"], $"{game.World}:Water=ModW.esm");
        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain("was not used", stdout + stderr);
        Assert.Contains("1 records, 1 fields forwarded, 1 picks used", ExeTests.ResultLine(stdout));
        var world = Assert.Single(game.OpenPatch().Worldspaces);
        Assert.True(world.Water.IsNull);
        Assert.Equal(("modw.dds", "modo.dds"), (world.EnvironmentMap, world.WaterEnvironmentMap));   // the other forwarded field stays
        Assert.Contains("--pick: ModW.esm's value is used; ModO.esm's change to Water is dropped", File.ReadAllText(Path.Combine(game.Out, "patch-report.md")));
    }

    // A record with no lost change (Hopetown): ModO wins the worldspace, so nothing is lost; a field pick adds the record
    // as the game uses it today with that one field from the plugin picked.
    [Fact]
    public void A_field_pick_adds_a_record_that_has_no_lost_change()
    {
        using var game = new Game();
        game.Mod("ModO.esm", (m, b, c) => FillWater(m, b, more: true));
        var (code0, stdout0, stderr0) = PickRun(game, ["Base.esm", "ModO.esm"]);
        Assert.True(code0 == 0, stdout0 + stderr0);
        Assert.StartsWith("RESULT: OK, nothing to patch", ExeTests.ResultLine(stdout0));
        var (code, stdout, stderr, log) = PickLogged(game, ["Base.esm", "ModO.esm"], $"{game.World}:Water=Base.esm");
        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain("was not used", stdout + stderr);
        Assert.Contains("1 records, 0 fields forwarded, 1 picks used", ExeTests.ResultLine(stdout));
        var patch = game.OpenPatch();
        var world = Assert.Single(patch.Worldspaces);
        Assert.True(world.Water.IsNull);
        Assert.Equal("modo.dds", world.WaterEnvironmentMap);   // everything else as the game uses it today
        Assert.Empty(world.SubCells);
        Assert.Single(patch.EnumerateMajorRecords());
        Assert.Contains("--pick: Base.esm's value is used; ModO.esm's change to Water is dropped", File.ReadAllText(Path.Combine(game.Out, "patch-report.md")));
        Assert.Contains($"patch: Worldspace B_World [{game.World}]: --pick keeps Base.esm's Water", log);
        var (checkCode, checkOut, checkErr) = ExeTests.RunSplit("check", Path.Combine(game.Out, "ConflictPatch.esm"), "--data", game.Data, "--quiet", "--no-assets");
        Assert.True(checkCode == 0, checkOut + checkErr);
    }

    // A worldspace that would be a parent (Neon): the pick makes it a patch record of its own, with the picked field,
    // and its patched cell still sits in it.
    [Fact]
    public void A_field_pick_on_a_parent_worldspace_makes_it_a_patch_record()
    {
        using var game = new Game();
        game.Mod("ModA.esm", (m, b, c) => Game.CellIn(m, c, game.Exterior).WaterHeight = 7);
        game.Mod("ModB.esm", (m, b, c) => Game.CellIn(m, c, game.Exterior).WaterEnvironmentMap = "modb.dds");
        game.Mod("ModO.esm", (m, b, c) => FillWater(m, b));
        var (code, stdout, stderr) = PickRun(game, ["Base.esm", "ModA.esm", "ModB.esm", "ModO.esm"], $"{game.World}:Water=Base.esm");
        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain("was not used", stdout + stderr);
        Assert.Contains("2 records, 1 fields forwarded, 1 picks used", ExeTests.ResultLine(stdout));
        var world = Assert.Single(game.OpenPatch().Worldspaces);
        Assert.True(world.Water.IsNull);
        var cell = Assert.Single(world.SubCells.SelectMany(x => x.Items).SelectMany(x => x.Items));
        Assert.Equal((7f, "modb.dds"), (cell.WaterHeight, cell.WaterEnvironmentMap));
        Assert.DoesNotContain("the parent of patched cells", File.ReadAllText(Path.Combine(game.Out, "patch-report.md")));
    }

    // The general warning text for a pick nothing took, with and without a field.
    [Fact]
    public void The_not_used_warning_names_the_field_or_the_reason()
    {
        var fk = FormKey.Factory("000801:Base.esm");
        Assert.Equal($"WARNING: --pick {fk}=ModA.esm was not used: that record has no Choice field that ModA.esm supplies, or the record isn't patched",
            PatchCommand.NotUsedWarning(new PatchCommand.Pick(fk, null, "ModA.esm")));
        // round 7: "or the record isn't patched" for a field pick too (a record with lost changes can still not be built)
        Assert.Equal($"WARNING: --pick {fk}:Value=ModA.esm was not used: that record has no field Value that ModA.esm supplies, or the record isn't patched",
            PatchCommand.NotUsedWarning(new PatchCommand.Pick(fk, "Value", "ModA.esm")));
        Assert.Equal($"WARNING: --pick {fk}:Value=ModA.esm was not used: why",
            PatchCommand.NotUsedWarning(new PatchCommand.Pick(fk, "Value", "ModA.esm") { Why = "why" }));
    }

    (int Code, string Stdout, string Stderr, string Log) PickLogged(Game game, string[] active, params string[] picks)
    {
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, active.Select(a => "*" + a));
        var log = Path.Combine(game.Dir, "patch.log");
        var args = new List<string> { "patch", "--data", game.Data, "--plugins", txt, "--out", game.Out, "--quiet", "--log", log };
        foreach (var p in picks) { args.Add("--pick"); args.Add(p); }
        var (code, stdout, stderr) = ExeTests.RunSplit(args.ToArray());
        return (code, stdout, stderr, File.Exists(log) ? File.ReadAllText(log) : "");
    }
}
