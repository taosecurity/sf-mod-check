// conflict names placed references and navmeshes from the record headers (CellRecordNames). It must give the same answers
// as Mutagen's link cache, which it replaced because the link cache reads every cell of every plugin in full.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class CellRecordNamesTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    static readonly Type[] Placed = Analyzer.AllConcrete.Value.Where(typeof(IPlacedGetter).IsAssignableFrom).ToArray();
    static readonly Type[] Navmesh = [typeof(INavigationMeshGetter)];

    static void AddCell(StarfieldMod mod, Cell cell) =>
        mod.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });

    /// <summary>Base.esm (full) has a named and a nameless reference, a placed NPC and a navmesh. Light.esm (light) renames
    /// the named one and adds its own; Medium.esm (medium) adds one more.</summary>
    static List<PluginInfo> Plugins(Sandbox box)
    {
        var data = box.Sub("Data");
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        var cell = new Cell(b) { EditorID = "B_Cell" };
        var named = new PlacedObject(b) { EditorID = "B_Door" };
        cell.Temporary.Add(named);
        cell.Persistent.Add(new PlacedObject(b));
        cell.Persistent.Add(new PlacedNpc(b) { EditorID = "B_Guard" });
        cell.NavigationMeshes.Add(new NavigationMesh(b) { EditorID = "B_Navmesh" });
        AddCell(b, cell);
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        foreach (var (file, style) in new[] { ("Light.esm", PluginStyle.Light), ("Medium.esm", PluginStyle.Medium) })
        {
            var m = Plugin.New(file, style, "test", "made-up mod");
            var over = new Cell(cell.FormKey, StarfieldRelease.Starfield) { EditorID = "B_Cell" };
            if (style == PluginStyle.Light) over.Temporary.Add(new PlacedObject(named.FormKey, StarfieldRelease.Starfield) { EditorID = "L_DoorRenamed" });
            over.Temporary.Add(new PlacedObject(m) { EditorID = $"{style}_Own" });
            AddCell(m, over);
            using var g = new GameData(data);
            g.Open("Base.esm");
            PluginWriter.Write(m, data, g, NoGap);
        }
        var opened = new List<PluginInfo>();
        foreach (var name in new[] { "Base.esm", "Light.esm", "Medium.esm" })
        {
            var path = Path.Combine(data, name);
            var param = new BinaryReadParameters { MasterFlagsLookup = new LoadOrder<IModMasterStyledGetter>(opened.Select(p => (IModMasterStyledGetter)p.Mod)) };
            var mod = ReadRepair.Open(path, param, out _);
            opened.Add(new PluginInfo(opened.Count, name, opened.Count == 0, mod.MasterReferences.Select(r => r.Master.FileName.String).ToList(), mod) { Path = path });
        }
        return opened;
    }

    static (bool Known, string? EditorId, Type? Type) Cache(ILinkCache ids, FormKey key, Type[] types) =>
        ids.TryResolveIdentifier(key, types, out var id, out var type) ? (true, id, type) : (false, null, null);

    [Fact]
    public void Every_record_in_a_cell_gets_the_link_caches_answer()
    {
        using var box = new Sandbox();
        var plugins = Plugins(box);
        try
        {
            var names = CellRecordNames.Read(plugins);
            Assert.NotNull(names);
            var ids = plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
            var keys = plugins.SelectMany(p => p.Mod.EnumerateMajorRecords()).Select(r => r.FormKey).Distinct().Append(new FormKey("Base.esm", 0xABCDE)).Append(new FormKey("Gone.esm", 0x800)).ToList();
            var seen = new List<string?>();
            foreach (var types in new[] { Placed, Navmesh, [typeof(IPlacedNpcGetter)] })
                foreach (var key in keys)
                {
                    var known = names.Find(key, types, out var id, out var type);
                    Assert.Equal(Cache(ids, key, types), (known!.Value, id, type));
                    if (known.Value) seen.Add(id);
                }
            // the renamed door once, under the name of the last plugin that has it; the guard for both kinds of link
            Assert.Equal(new[] { null, "B_Guard", "B_Guard", "B_Navmesh", "L_DoorRenamed", "Light_Own", "Medium_Own" }, seen.Order(StringComparer.Ordinal));
        }
        finally { foreach (var p in plugins) p.Mod.Dispose(); }
    }

    [Fact]
    public void A_plugin_that_cannot_be_read_this_way_leaves_the_answer_to_the_link_cache()
    {
        using var box = new Sandbox();
        var plugins = Plugins(box);
        try
        {
            var cut = Path.Combine(box.Sub("Cut"), "Medium.esm");
            File.WriteAllBytes(cut, File.ReadAllBytes(plugins[2].Path)[..^30]);
            foreach (var path in new[] { "", cut })
            {
                var log = Path.Combine(box.Dir, "log.txt");
                Assert.Null(Log.ToFile(log));
                try { Assert.Null(CellRecordNames.Read([.. plugins.Take(2), plugins[2] with { Path = path }])); }
                finally { Log.Close(); }
                // one line, with the plugin and the reason, so that a slow run can be explained
                Assert.Matches(@"names of placed references and navmeshes: Medium\.esm can't be read .*\(\S.*\); Mutagen's link cache gives them, which is slower", Assert.Single(File.ReadAllLines(log)));
            }
        }
        finally { foreach (var p in plugins) p.Mod.Dispose(); }
    }

    /// <summary>The file with every `from` in it changed to `to`, which has the same length.</summary>
    static byte[] Changed(string path, byte[] from, byte[] to)
    {
        var bytes = File.ReadAllBytes(path);
        for (int at = 0, i; (i = bytes.AsSpan(at).IndexOf(from)) >= 0; at += i + to.Length) to.CopyTo(bytes, at + i);
        return bytes;
    }

    // An EditorID stored as Windows-1252 or as UTF-8: Mutagen reads either as Windows-1252, so the name does too.
    [Theory]
    [InlineData(new byte[] { 0xE9, (byte)'x' }, "B_Gua\u00E9x")]
    [InlineData(new byte[] { 0xC3, 0xA9 }, "B_Gua\u00C3\u00A9")]
    public void An_editor_id_with_a_letter_outside_ascii_reads_as_the_link_cache_reads_it(byte[] letters, string expected)
    {
        using var box = new Sandbox();
        var made = Plugins(box);
        var (path, guard) = (made[0].Path, made[0].Mod.EnumerateMajorRecords<IPlacedNpcGetter>().Single().FormKey);
        foreach (var p in made) p.Mod.Dispose();
        File.WriteAllBytes(path, Changed(path, "B_Guard"u8.ToArray(), [.. "B_Gua"u8, .. letters]));
        using var mod = ReadRepair.Open(path, new BinaryReadParameters(), out _);
        var names = CellRecordNames.Read([new PluginInfo(0, "Base.esm", true, [], mod) { Path = path }]);
        var ids = new[] { (IStarfieldModGetter)mod }.ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
        Assert.Equal((true, expected, typeof(IPlacedNpcGetter)), Cache(ids, guard, Placed));
        Assert.True(names!.Find(guard, Placed, out var id, out _));
        Assert.Equal(expected, id);
    }

    // The analyzer asks the index first, and the link cache only when the index leaves the answer to it. The index reads
    // each plugin's file and the link cache reads the opened plugin, so a copy of each file with other EditorIDs ("I_")
    // shows which of the two gave a name.
    [Fact]
    public void Conflict_names_a_placed_reference_from_the_index_and_from_the_link_cache_when_plugins_disagree_on_its_type()
    {
        using var box = new Sandbox();
        var data = box.Sub("Data");
        var b = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
        var cell = new Cell(b) { EditorID = "B_Cell" };
        var door = new PlacedObject(b) { EditorID = "B_Door" };
        var guard = new PlacedNpc(b) { EditorID = "B_Guard" };
        cell.Persistent.Add(door);
        cell.Persistent.Add(guard);
        AddCell(b, cell);
        var place = b.Locations.AddNew("B_Place");
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, NoGap);
        void Mod(string file, Action<StarfieldMod> fill)
        {
            var m = Plugin.New(file, PluginStyle.Full, "test", "made-up mod");
            fill(m);
            using var g = new GameData(data);
            g.Open("Starfield.esm");
            PluginWriter.Write(m, data, g, NoGap);
        }
        Mod("ModA.esm", m => m.Locations.GetOrAddAsOverride(place).WorldLocationMarkerRef.SetTo(guard.FormKey));
        Mod("ModB.esm", m => m.Locations.GetOrAddAsOverride(place).WorldLocationMarkerRef.SetTo(door.FormKey));
        // gives the guard's FormID to a placed object
        Mod("ModC.esm", m =>
        {
            var over = new Cell(cell.FormKey, StarfieldRelease.Starfield) { EditorID = "B_Cell" };
            over.Persistent.Add(new PlacedObject(guard.FormKey, StarfieldRelease.Starfield) { EditorID = "C_Crate" });
            AddCell(m, over);
        });

        string Text(params string[] mods)
        {
            var txt = Path.Combine(box.Sub("Profile"), "Plugins.txt");
            File.WriteAllLines(txt, mods.Select(m => "*" + m));
            var lo = LoadOrderSetup.Build(data, txt);
            try
            {
                var other = box.Sub("Other" + mods.Length);
                var plugins = lo.Plugins.Select(p =>
                {
                    var copy = Path.Combine(other, p.FileName);
                    File.WriteAllBytes(copy, Changed(p.Path, "B_Guard"u8.ToArray(), "I_Guard"u8.ToArray()));
                    File.WriteAllBytes(copy, Changed(copy, "B_Door"u8.ToArray(), "I_Door"u8.ToArray()));
                    File.WriteAllBytes(copy, Changed(copy, "C_Crate"u8.ToArray(), "I_Crate"u8.ToArray()));
                    return p with { Path = copy };
                }).ToList();
                var lost = Assert.Single(Analyzer.Run(plugins).Lost, l => l.RecordType == "Location");
                return string.Join("\n", lost.Fields.SelectMany(f => f.Differences).Select(d => d.Text));
            }
            finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
        }

        var index = Text("ModA.esm", "ModB.esm");
        Assert.Contains("I_Guard (placed NPC)", index);
        Assert.Contains("I_Door (placed object)", index);
        var mixed = Text("ModA.esm", "ModB.esm", "ModC.esm");
        Assert.Contains("B_Guard (placed NPC)", mixed);   // the link cache looks for one record type after the other
        Assert.Contains("I_Door (placed object)", mixed);
    }

    [Fact]
    public void Only_links_to_records_in_cells_are_covered()
    {
        Assert.True(CellRecordNames.Covers(Placed));
        Assert.True(CellRecordNames.Covers(Navmesh));
        Assert.False(CellRecordNames.Covers([typeof(IPlacedObjectGetter), typeof(INpcGetter)]));
    }
}
