// sf-mod-check 0.27.0: the cell command (CellCommand.cs; the 0.27.0 design notes, parts A and D). All
// plugins are made up: Base.esm holds an interior cell with persistent and temporary references, an empty second
// interior cell (with one reference in its persistent list but no persistent flag), and a worldspace with a persistent cell and one exterior cell; A.esm and B.esm change, move and delete
// references in it. No game files are needed.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

/// <summary>The made-up game, built once for every cell test (the runs only read it).</summary>
public sealed class CellGame : Sandbox
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    public readonly string Data;
    public readonly FormKey Vault, Other, World, Top, Ext, Marker, Boss, Crate, Moved, Gone, FlagOnly, ListOnly, ANew, P1, E1, E2, E3;

    public CellGame()
    {
        Data = Sub("Data");
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        var xmarker = b.Statics.AddNew("B_XMarkerHeading");
        var crate = b.Containers.AddNew("B_Crate");
        var misc = b.MiscItems.AddNew("B_Misc");
        var npc = b.Npcs.AddNew("B_Npc");
        var bossType = b.LocationReferenceTypes.AddNew("B_BossRefType");
        var loc = b.Locations.AddNew("B_Loc");
        var worldLoc = b.Locations.AddNew("B_WorldLoc");

        var vault = new Cell(b) { EditorID = "B_Vault", Flags = Cell.Flag.IsInteriorCell, Name = "The Vault", Location = loc.ToNullableLink<ILocationGetter>() };
        var marker = new PlacedObject(b) { EditorID = "B_EnableMarker", Base = xmarker.ToLink<IPlaceableObjectGetter>(), MajorRecordFlagsRaw = 0x400 };
        var boss = new PlacedNpc(b) { EditorID = "B_Boss", Base = npc.ToLink<INpcGetter>(), MajorRecordFlagsRaw = 0x400, Position = new P3Float(5, 6, 7) };
        boss.LocationRefTypes = new ExtendedList<IFormLinkGetter<ILocationReferenceTypeGetter>> { bossType.ToLink<ILocationReferenceTypeGetter>() };
        vault.Persistent.Add(marker);
        vault.Persistent.Add(boss);
        var crateRef = new PlacedObject(b)
        {
            Base = crate.ToLink<IPlaceableObjectGetter>(), Position = new P3Float(1, 2, 0), MajorRecordFlagsRaw = 0x800,
            EnableParent = new EnableParent { Reference = marker.ToLink<IPlacedGetter>(), Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent },
        };
        var moved = new PlacedObject(b) { EditorID = "B_MovedMisc", Base = misc.ToLink<IPlaceableObjectGetter>() };
        var gone = new PlacedObject(b) { EditorID = "B_GoneMisc", Base = misc.ToLink<IPlaceableObjectGetter>() };
        var flagOnly = new PlacedObject(b) { EditorID = "B_FlagOnly", Base = misc.ToLink<IPlaceableObjectGetter>(), MajorRecordFlagsRaw = 0x400 };
        vault.Temporary.Add(crateRef);
        vault.Temporary.Add(moved);
        vault.Temporary.Add(gone);
        vault.Temporary.Add(flagOnly);
        vault.NavigationMeshes.Add(new NavigationMesh(b)
        {
            NavmeshGeometry = new NavmeshGeometry
            {
                Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(vault.FormKey) },
                Vertices = new ExtendedList<NavmeshVertex> { new NavmeshVertex { Point = new P3Float(0, 0, 0) } },
            },
        });
        var other = new Cell(b) { EditorID = "B_Other", Flags = Cell.Flag.IsInteriorCell };
        // in the persistent list without the 0x400 flag (a mod can do this; the list alone makes it persistent)
        var listOnly = new PlacedObject(b) { EditorID = "B_ListOnly", Base = misc.ToLink<IPlaceableObjectGetter>() };
        other.Persistent.Add(listOnly);
        ListOnly = listOnly.FormKey;
        b.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = new ExtendedList<Cell> { vault, other } } },
        });

        var world = b.Worldspaces.AddNew("B_World");
        world.Location = worldLoc.ToNullableLink<ILocationGetter>();
        var top = new Cell(b) { EditorID = "B_WorldPersistent" };
        var p1 = new PlacedObject(b) { EditorID = "B_P1", Base = xmarker.ToLink<IPlaceableObjectGetter>(), Position = new P3Float(100, 0, 0), MajorRecordFlagsRaw = 0x400 };
        top.Persistent.Add(p1);
        world.TopCell = top;
        var ext = new Cell(b) { EditorID = "B_Ext", Grid = new CellGrid { Point = new P2Int(1, 2) } };
        var e1 = new PlacedObject(b) { EditorID = "B_E1", Base = misc.ToLink<IPlaceableObjectGetter>(), Position = new P3Float(103, 4, 50) };      // exactly 5 away
        var e2 = new PlacedObject(b) { EditorID = "B_E2", Base = misc.ToLink<IPlaceableObjectGetter>(), Position = new P3Float(103.01f, 4, 0) };   // just beyond 5
        var e3 = new PlacedObject(b) { EditorID = "B_E3", Base = misc.ToLink<IPlaceableObjectGetter>(), Position = new P3Float(100, 0, 9999) };    // straight above
        ext.Temporary.Add(e1);
        ext.Temporary.Add(e2);
        ext.Temporary.Add(e3);
        world.SubCells.Add(new WorldspaceBlock
        {
            BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock,
            Items = new ExtendedList<WorldspaceSubBlock> { new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = new ExtendedList<Cell> { ext } } },
        });
        (Vault, Other, World, Top, Ext) = (vault.FormKey, other.FormKey, world.FormKey, top.FormKey, ext.FormKey);
        (Marker, Boss, Crate, Moved, Gone, FlagOnly) = (marker.FormKey, boss.FormKey, crateRef.FormKey, moved.FormKey, gone.FormKey, flagOnly.FormKey);
        (P1, E1, E2, E3) = (p1.FormKey, e1.FormKey, e2.FormKey, e3.FormKey);
        using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);

        // A.esm: changes the crate and adds a reference of its own in the vault
        using (var g = new GameData(Data))
        {
            var bm = g.Open("Base.esm");
            var cache = bm.ToImmutableLinkCache();
            var a = Plugin.New("A.esm", PluginStyle.Light, "test", "made-up mod A");
            var c = RefIn(a, cache, Crate);
            c.Position = new P3Float(1, 2, 5);
            var vaultA = (Cell)cache.ResolveAllContexts<ICell, ICellGetter>(Vault).First().GetOrAddAsOverride(a);
            var aNew = new PlacedObject(a) { EditorID = "A_New", Base = new FormLink<IPlaceableObjectGetter>(misc.FormKey) };
            vaultA.Temporary.Add(aNew);
            ANew = aNew.FormKey;
            PluginWriter.Write(a, Data, g, NoGap);
        }
        // B.esm: changes the crate again, moves B_MovedMisc to B_Other and deletes B_GoneMisc
        using (var g = new GameData(Data))
        {
            var bm = g.Open("Base.esm");
            var cache = bm.ToImmutableLinkCache();
            var bb = Plugin.New("B.esm", PluginStyle.Light, "test", "made-up mod B");
            RefIn(bb, cache, Crate).Position = new P3Float(1, 2, 7);
            RefIn(bb, cache, Gone).IsDeleted = true;
            var otherB = (Cell)cache.ResolveAllContexts<ICell, ICellGetter>(Other).First().GetOrAddAsOverride(bb);
            var movedCopy = (PlacedObject)cache.Resolve<IPlacedObjectGetter>(Moved).DeepCopy();
            movedCopy.Position = new P3Float(9, 9, 9);
            otherB.Temporary.Add(movedCopy);
            PluginWriter.Write(bb, Data, g, NoGap);
        }
    }

    static PlacedObject RefIn(StarfieldMod mod, ILinkCache<IStarfieldMod, IStarfieldModGetter> cache, FormKey fk) =>
        (PlacedObject)cache.ResolveAllContexts<IPlacedObject, IPlacedObjectGetter>(fk).First().GetOrAddAsOverride(mod);

    public string PluginsTxt()
    {
        var txt = Path.Combine(Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*A.esm", "*B.esm"]);
        return txt;
    }

    public (int Code, string Stdout, string Stderr) Run(params string[] args) =>
        ExeTests.RunSplit(["cell", .. args, "--data", Data, "--plugins", PluginsTxt(), "--quiet"]);
}

public class CellTests(CellGame game) : IClassFixture<CellGame>
{
    static string Line(string stdout, string start) =>
        stdout.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.TrimStart().StartsWith(start, StringComparison.Ordinal))
        ?? throw new Xunit.Sdk.XunitException($"no line starting \"{start}\" in:\n{stdout}");

    [Fact]
    public void InteriorCellByEditorId()
    {
        var (code, stdout, stderr) = game.Run("B_Vault");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"Cell B_Vault [{game.Vault}] \"The Vault\" (interior)", stdout);
        Assert.Contains("location: B_Loc [", stdout);
        Assert.DoesNotContain("(from the worldspace)", stdout);
        Assert.Contains("added by Base.esm; changed by A.esm, B.esm", stdout);
        // the marker, the boss, the crate, the flag-only reference and A's new one; moved and deleted ones aren't counted
        Assert.Contains("references: 5 (persistent 3, temporary 2; initially disabled 1), navmeshes 1", stdout);
        Assert.Contains("by base type: MISC 2, CONT 1, NPC_ 1, STAT 1", stdout);
        Assert.Contains($"enable parents: B_EnableMarker [{game.Marker}] 1 child", stdout);
        var crate = Line(stdout, $"[{game.Crate}] REFR");
        Assert.Contains("base B_Crate [", crate);
        Assert.Contains("(CONT) at (1.0, 2.0, 7.0)", crate);   // B's copy wins
        Assert.Contains($"temporary, disabled, parent B_EnableMarker [{game.Marker}] (opposite)", crate);
        Assert.Contains("; added by Base.esm; changed by A.esm, B.esm", crate);
        var boss = Line(stdout, $"B_Boss [{game.Boss}] ACHR");
        Assert.Contains("base B_Npc [", boss);
        Assert.Contains("(NPC_)", boss);
        Assert.Contains(" persistent; location ref types: B_BossRefType [", boss);
        Assert.Contains("persistent (flag only: in the temporary list)", Line(stdout, $"B_FlagOnly [{game.FlagOnly}]"));
        Assert.Contains("added by A.esm", Line(stdout, $"A_New [{game.ANew}]"));
        Assert.DoesNotContain("changed by", Line(stdout, $"A_New [{game.ANew}]"));
        Assert.Contains("Moved out (1):", stdout);
        Assert.Contains($"[{game.Moved}] to B_Other [{game.Other}] by B.esm", stdout);
        Assert.Contains("Deleted (1):", stdout);
        Assert.Contains($"B_GoneMisc [{game.Gone}] deleted by B.esm", stdout);
        Assert.DoesNotContain($"B_MovedMisc [{game.Moved}] REFR", stdout);
        Assert.Matches($@"RESULT: B_Vault \[{System.Text.RegularExpressions.Regex.Escape(game.Vault.ToString())}\] holds 5 references, 3 persistent \(\d+ s\)\s*$", stdout);
    }

}
