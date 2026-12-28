// 0.36.1: the links in a patch that Mutagen doesn't list (PatchLinks), and the fields it can't write (PatchFields). Each test builds made-up plugins, some of whose fields
// are put in as bytes, runs the built program, and reads the numbers in the patch by the patch's own master list.
using System.Buffers.Binary;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class PatchLinksTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    static byte[] Id(uint id, int size = 4) { var d = new byte[size]; BinaryPrimitives.WriteUInt32LittleEndian(d, id); return d; }
    static uint U32(byte[] d, int at = 0) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));

    /// <summary>Base.esm (full) with a misc item, a spell, an enchantment, a message, a load screen, a recipe with a condition,
    /// and one placed object in an interior cell and one in a worldspace.</summary>
    internal sealed class Game : Sandbox
    {
        public readonly string Data;
        public string Out => Path.Combine(Dir, "patch");

        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
            var misc = b.MiscItems.AddNew("B_Misc");
            misc.Value = 5; misc.Weight = 1;
            b.Keywords.AddNew("B_Keyword");
            var spell = b.Spells.AddNew("B_Spell"); spell.Name = "Spell"; spell.Description = "Words";
            var ench = b.ObjectEffects.AddNew("B_Ench"); ench.Name = "Ench";
            b.Hazards.AddNew("B_Hazard").Name = "Hazard";
            b.WeatherSettings.AddNew("B_Weather"); b.WeatherSettings.AddNew("B_Weather2");
            var msg = b.Messages.AddNew("B_Msg"); msg.Name = "Title"; msg.Description = "Text";
            var screen = b.LoadScreens.AddNew("B_Screen"); screen.Description = "Words";
            var recipe = b.ConstructibleObjects.AddNew("B_Recipe"); recipe.Description = "Words";
            recipe.Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() });
            var cell = new Cell(b) { EditorID = "B_Cell", Flags = Cell.Flag.IsInteriorCell };
            cell.Temporary.Add(new PlacedObject(b) { EditorID = "B_Ref", Base = misc.ToLink<IPlaceableObjectGetter>(), Scale = 1 });
            cell.NavigationMeshes.Add(new NavigationMesh(b) { EditorID = "B_Navm", NavmeshGeometry = Mesh(cell.FormKey, 0) });
            b.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
            var outside = new Cell(b) { EditorID = "B_Outside", Grid = new CellGrid { Point = new P2Int(0, 0) } };
            outside.Temporary.Add(new PlacedObject(b) { EditorID = "B_FarRef", Base = misc.ToLink<IPlaceableObjectGetter>(), Scale = 1 });
            var world = b.Worldspaces.AddNew("B_World");
            world.SubCells.Add(new WorldspaceBlock { GroupType = GroupTypeEnum.ExteriorCellBlock, Items = new ExtendedList<WorldspaceSubBlock> {
                new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = new ExtendedList<Cell> { outside } } } });
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        /// <summary>A mod whose fields named in bytes are then put into its records (by EditorID), after the EDID or in place of one with the name.</summary>
        public void Mod(string name, PluginStyle style, Action<Builder> build, string[]? masters = null, params (string Record, string Sig, Func<uint, byte[]> Data)[] bytes)
        {
            var mod = Plugin.New(name, style, "test", "made-up mod");
            using var g = new GameData(Data);
            var from = g.Open("Base.esm");
            foreach (var m in masters ?? []) g.Open(m);
            build(new(mod, from));
            PluginWriter.Write(mod, Data, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [.. new[] { "Base.esm" }.Concat(masters ?? []).Select(m => ModKey.FromFileName(m))] });
            if (bytes.Length == 0) return;
            var path = Path.Combine(Data, name);
            var raw = RawPlugin.Read(path);
            var ids = Map(path, name);
            var own = raw.Records().Select(r => r.FormId).First(f => ids.DecodeAsRead(f).File == name);
            var first = LinkPlaces.Source.FirstOf(own);
            var records = raw.Records().ToDictionary(r => Edid(r));
            var replace = new Dictionary<uint, BuildKit.RawRecord>();
            foreach (var (record, sig, data) in bytes)
            {
                var r = replace.GetValueOrDefault(records[record].FormId, records[record]);
                var subs = r.Subrecords();
                var at = subs.FindIndex(s => s.Sig == sig);
                if (at >= 0) subs[at] = (sig, data(first)); else subs.Insert(1, (sig, data(first)));
                replace[r.FormId] = r.WithSubrecords(subs);
            }
            raw.Splice(replace);
            raw.Write(path);
        }

        /// <summary>A reflection field with this many bytes of data.</summary>
        public static byte[] Refl(int size, byte value)
        {
            var data = new byte[size];
            Array.Fill(data, value);
            return [.. "BETH"u8, .. Id(8), .. Id(4), .. Id(1), .. "OBJT"u8, .. Id((uint)size), .. data];
        }

        /// <summary>One traversal: ten floats, its flags, a link, 8 bytes.</summary>
        public static byte[] Traversal(uint flags, uint link) =>
            [.. new[] { 1f, 2, 3, 4, 5, 6, 7, 8, 9, 10 }.SelectMany(BitConverter.GetBytes), .. Id(flags), .. Id(link), .. new byte[8]];

        /// <summary>One traversal that is all zeros but for its link.</summary>
        public static byte[] ZeroTraversal(uint link) => [.. new byte[44], .. Id(link), .. new byte[8]];

        /// <summary>Damages a mod's record: after its last field comes one Mutagen doesn't know, whose size runs past the record's end.</summary>
        public void Damage(string name, string record)
        {
            var path = Path.Combine(Data, name);
            var raw = RawPlugin.Read(path);
            var r = raw.Records().Single(r => Edid(r) == record);
            byte[] bytes = [.. r.Bytes, .. "MDOB"u8, 0xFF, 0, 1, 0];
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 24);
            raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r with { Bytes = bytes } });
            raw.Write(path);
        }

        public IdMap Map(string path, string self)
        {
            Style StyleOf(string n) => RawHeader.Read(n == self ? path : Path.Combine(Data, n))!.Style;
            return new(self, StyleOf(self), GameData.HeaderMasters(path).Select(m => (m, StyleOf(m))));
        }

        public (int Code, string Stdout, string Stderr) Patch(params string[] active)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, active.Select(a => "*" + a));
            return ExeTests.RunSplit(["patch", "--data", Data, "--plugins", txt, "--out", Out, "--quiet"]);
        }

        /// <summary>Stores a keyword or misc item of a mod under another number.</summary>
        public void Restore(string name, uint from, uint to)
        {
            var path = Path.Combine(Data, name);
            var d = File.ReadAllBytes(path);
            var at = Enumerable.Range(0, d.Length - 24).Single(i => U32(d, i + 12) == from && System.Text.Encoding.ASCII.GetString(d, i, 4) is "KYWD" or "MISC" && U32(d, i + 12) == from);
            BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(at + 12), to);
            File.WriteAllBytes(path, d);
        }

        public string PatchFile => Path.Combine(Out, "ConflictPatch.esm");
        public string Report => File.ReadAllText(Path.Combine(Out, "patch-report.md"));

        /// <summary>The record a number in the patch means, such as "Late.esm 000801".</summary>
        public string Link(string record, string sig, int at = 0)
        {
            var data = RawPlugin.Read(PatchFile).Records().Single(r => Edid(r) == record).Subrecords().Single(s => s.Sig == sig).Data;
            var (file, local, _, _) = Map(PatchFile, "ConflictPatch.esm").DecodeAsRead(U32(data, at));
            return $"{file} {local:X6}";
        }

        public byte[] Bytes(string record, string sig) => RawPlugin.Read(PatchFile).Records().Single(r => Edid(r) == record).Subrecords().Single(s => s.Sig == sig).Data;

        public bool Has(string record, string sig) => RawPlugin.Read(PatchFile).Records().Single(r => Edid(r) == record).Subrecords().Any(s => s.Sig == sig);

        public HashSet<string> Records => RawPlugin.Read(PatchFile).Records().Select(Edid).ToHashSet();
    }

    internal static string Edid(BuildKit.RawRecord r) =>
        // the EDID comes first; a damaged field after it (Damage) doesn't matter here
        r.Data() is var d && d.AsSpan().StartsWith("EDID"u8) ? System.Text.Encoding.ASCII.GetString(d, 6, BitConverter.ToUInt16(d, 4)).TrimEnd('\0') : $"{r.FormId:X8}";

    internal sealed class Builder(StarfieldMod mod, IStarfieldModGetter from)
    {
        public StarfieldMod Mod => mod;
        public T Top<T>(string edid) where T : class, IMajorRecord
        {
            var copy = (T)(IMajorRecord)from.EnumerateMajorRecords().Single(r => r.EditorID == edid).DeepCopy();
            mod.GetTopLevelGroup(typeof(T)).AddUntyped(copy);
            return copy;
        }
        public NavigationMesh Navm() => (NavigationMesh)from.ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>()
            .ResolveAllContexts<INavigationMesh, INavigationMeshGetter>(from.EnumerateMajorRecords<INavigationMeshGetter>().Single().FormKey).First().GetOrAddAsOverride(mod);
        public PlacedObject Ref(string edid = "B_Ref") => (PlacedObject)from.ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>()
            .ResolveAllContexts<IPlacedObject, IPlacedObjectGetter>(from.EnumerateMajorRecords<IPlacedObjectGetter>().Single(r => r.EditorID == edid).FormKey).First().GetOrAddAsOverride(mod);
        public void Fill(int n) { for (var i = 0; i < n; i++) mod.Keywords.AddNew($"{mod.ModKey.Name}_K{i}"); }
    }

    /// <summary>A navmesh in an interior cell with two triangles. As bytes, their corners 8, 9 and 8, 1 hold 09000800 and
    /// 01000800, which read as FormIDs of a mod's own first record; x tells two meshes apart.</summary>
    internal static NavmeshGeometry Mesh(FormKey cell, float x)
    {
        var g = new NavmeshGeometry { Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell) } };
        for (var i = 0; i < 10; i++) g.Vertices.Add(new NavmeshVertex { Point = new P3Float(x + i, i % 3, 0) });
        g.Triangles.Add(new NavmeshTriangle { Vertices = new P3Int16(5, 8, 9) });
        g.Triangles.Add(new NavmeshTriangle { Vertices = new P3Int16(5, 8, 1) });
        return g;
    }

    static void Early(Builder b)
    {
        b.Fill(4);
        b.Top<MiscItem>("B_Misc").Weight = 9;
        b.Ref().Scale = 2;
    }

    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void A_link_mutagen_keeps_as_bytes_points_at_the_same_record_in_the_patch(PluginStyle style)
    {
        using var game = new Game();
        game.Mod("Early.esm", style, Early);
        game.Mod("Late.esm", style, b =>
        {
            b.Fill(4);
            var m = b.Top<MiscItem>("B_Misc");
            m.Value = 77;
            m.Keywords = [b.Mod.Keywords.First().ToLink<IKeywordGetter>()];
            b.Ref().Position = new P3Float(1, 2, 3);
        }, null, ("B_Misc", "DSDL", own => Id(own | 0x801)), ("B_Ref", "XSAD", own => Id(own | 0x802, 17)));
        var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
        Assert.True(code == 0, stdout + stderr + game.Report);
        Assert.Equal("Late.esm 000801", game.Link("B_Misc", "DSDL"));
        Assert.Equal("Late.esm 000802", game.Link("B_Ref", "XSAD"));
        Assert.Equal("Late.esm 000800", game.Link("B_Misc", "KWDA"));   // a link Mutagen knows
        Assert.Empty(Directory.GetDirectories(game.Out));   // the working folder is gone
    }

    /// <summary>0.37.0: a light or medium plugin's links to its own records can be in the full form (seen in a plugin that a tool converted to
    /// medium; the game's own plugins don't have them). The patch kept that number, which is another plugin's there, also when the plugin's
    /// other numbers stay the same.</summary>
    [Theory]
    [InlineData(PluginStyle.Medium, true)]
    public void A_snap_link_in_the_full_form_follows(PluginStyle style, bool moves)
    {
        using var game = new Game();
        game.Mod("Early.esm", moves ? style : PluginStyle.Full, b => { b.Fill(4); b.Ref().Scale = 2; });
        game.Mod("Late.esm", style, b => { b.Fill(4); b.Ref().Position = new P3Float(1, 2, 3); }, null, ("B_Ref", "XSL1", _ => [.. Id(1), .. Id(0x01000802), .. Id(1)]));
        var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
        Assert.True(code == 0, stdout + stderr + game.Report);
        Assert.Equal("Late.esm 000802", game.Link("B_Ref", "XSL1", 4));
        Assert.Equal("Base.esm 000001", game.Link("B_Ref", "XSL1", 8));
    }

    /// <summary>Code review round 2: a navmesh is mostly numbers, and Mutagen reads all of them, so none is a link it missed.</summary>
    [Fact]
    public void A_navmeshs_own_numbers_arent_taken_for_links()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, Early);
        game.Mod("Mesh.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            var n = b.Navm();
            n.NavmeshGeometry = Mesh(((ICellNavmeshParentGetter)n.NavmeshGeometry!.Parent).Parent.FormKey, 3);
            n.NavmeshGeometry.EdgeLinks.Add(new EdgeLink { Mesh = n.ToLink<INavigationMeshGetter>() });
            n.PreCutMapEntries = [new PreCutMapEntry { Reference = b.Ref().ToLink<IStarfieldMajorRecordGetter>(), Triangles = [1] }];
        });
        // it holds the game's own mesh, so Mesh.esm's change is lost without the patch
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Navm(); b.Ref().Position = new P3Float(1, 2, 3); b.Top<MiscItem>("B_Misc").Value = 77; });
        var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Mesh.esm", "Late.esm");
        Assert.True(code == 0, stdout + stderr + game.Report);
        Assert.Contains("B_Navm", game.Records);
        Assert.Contains("Early.esm", GameData.HeaderMasters(game.PatchFile));   // so Mesh.esm's own number moves
    }

    /// <summary>A spline's reflection data (XNSE) whose second part is cut off, so nobody knows which of its numbers are links.</summary>
    static byte[] Broken(uint number) => [.. "BETH"u8, .. Id(4), .. Id(number), .. "LIST"u8, .. Id(99)];

    /// <summary>A field Mutagen can't write (a spell's MDOB, a load screen's NNAM) was left out of the patch with
    /// RESULT: OK, so the patch undid it. The field is in the winner, or in the mod whose change is brought back.</summary>
    [Theory]
    [InlineData("MDOB", "Late.esm")]
    public void A_record_with_a_field_that_cant_be_written_is_refused_and_named(string sig, string holder)
    {
        using var game = new Game();
        var record = sig == "MDOB" ? "B_Spell" : "B_Screen";
        void Change(Builder b, bool early)
        {
            b.Fill(4);
            if (early) b.Top<MiscItem>("B_Misc").Weight = 9; else b.Top<MiscItem>("B_Misc").Value = 77;   // the harmless record beside it
            if (sig == "MDOB") { var s = b.Top<Spell>("B_Spell"); if (early) s.Name = "Early"; else s.Description = "Late"; }
            else { var s = b.Top<LoadScreen>("B_Screen"); if (early) s.Description = "Early"; }
        }
        foreach (var name in new[] { "Early.esm", "Late.esm" })
            game.Mod(name, PluginStyle.Full, b => Change(b, name == "Early.esm"), null, name == holder ? [(record, sig, own => Id(own | 0x800))] : []);
        var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: INCOMPLETE, patch ", ExeTests.ResultLine(stdout));
        Assert.Contains("1 to do by hand", ExeTests.ResultLine(stdout));
        Assert.Matches($@"(?m)^NOT KEPT: \w+ {record} \[\w{{6}}:Base.esm\]: field {sig} from {holder} can't be written", stdout);
        Assert.Contains($"field {sig} from {holder} can't be written", game.Report);
        Assert.Equal(["B_Misc"], game.Records);
    }

    /// <summary>Review round 2 of 0.41.0: a record can be refused after the choices for it were worked out. Then neither the field's choice nor the whole
    /// record's was used, and both warnings give the reason the record isn't built, not that one ranks above the other.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Choices_for_a_record_that_is_refused_both_say_that_it_isnt_built(bool file, bool navmesh)
    {
        using var game = new Game();
        void Mesh5(Builder b, float x) { var n = b.Navm(); n.NavmeshGeometry = Mesh(((ICellNavmeshParentGetter)n.NavmeshGeometry!.Parent).Parent.FormKey, x); }
        // a spell with a field that can't be written, or a navmesh whose cell has one
        game.Mod("Early.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            if (navmesh) { Mesh5(b, 5); b.Navm().EditorID = "B_NavmEarly"; }
            else { var s = b.Top<Spell>("B_Spell"); (s.Name, s.Description) = ("Early", "Early words"); }
        });
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); if (navmesh) Mesh5(b, 6); else b.Top<Spell>("B_Spell").Name = "Late"; }, null,
            navmesh ? ("B_Cell", "XTV2", own => Game.ZeroTraversal(own | 0x802)) : ("B_Spell", "MDOB", own => Id(own | 0x800)));
        string record;
        using (var g = new GameData(game.Data)) record = g.Open("Base.esm").EnumerateMajorRecords().Single(r => r.EditorID == (navmesh ? "B_Navm" : "B_Spell")).FormKey.ToString();
        string[] lines = [$"{record}=Early.esm", $"{record}:{(navmesh ? "NNAM" : "Name")}=Late.esm"];
        var (txt, list) = (Path.Combine(game.Dir, "Plugins.txt"), Path.Combine(game.Dir, "choices.txt"));
        File.WriteAllLines(txt, ["*Base.esm", "*Early.esm", "*Late.esm"]);
        File.WriteAllLines(list, lines);
        var (code, stdout, stderr) = ExeTests.RunSplit(["patch", "--data", game.Data, "--plugins", txt, "--out", game.Out, "--quiet", .. file ? ["--choices", list] : lines.SelectMany(l => new[] { "--pick", l })]);
        Assert.True(code == 2, stdout + stderr);
        var warnings = stderr.Split('\n', StringSplitOptions.TrimEntries).Where(l => l.StartsWith("WARNING: ")).ToArray();
        Assert.Equal(2, warnings.Length);
        for (int i = 0; i < 2; i++)
        {
            Assert.StartsWith($"WARNING: {(file ? $"choices.txt line {i + 1} ({lines[i]})" : "--pick " + lines[i])} was not used: that record isn't built: ", warnings[i]);
            Assert.Contains($"field {(navmesh ? "XTV2" : "MDOB")} from Late.esm", warnings[i]);
        }
        // the choices kept nothing, so the report has no word of them
        Assert.Contains("Nothing to patch: no lost change could be brought back by a patch built here.", game.Report);
    }

    /// <summary>0.37.0: Mutagen clears flags 1 and 2 of a traversal and makes a light layer 0F a 01, and the patch held those with
    /// RESULT: OK. The values are the winner's, or those of the mod whose change is brought back; the cell is there as a parent.</summary>
    [Theory]
    [InlineData("Late.esm", PluginStyle.Full)]
    [InlineData("Early.esm", PluginStyle.Full)]
    [InlineData("Late.esm", PluginStyle.Light)]
    [InlineData("Early.esm", PluginStyle.Light)]
    public void A_value_mutagen_changes_is_written_as_the_plugin_has_it(string holder, PluginStyle style)
    {
        using var game = new Game();
        (string, string, Func<uint, byte[]>)[] values =
        [
            ("B_Ref", "XTV2", own => [.. Game.Traversal(0, 0x801), .. Game.Traversal(2, own | 0x802), .. Game.Traversal(3, 0x801)]),
            ("B_Ref", "XLLD", _ => Id(15)),
        ];
        (string, string, Func<uint, byte[]>) cell = ("B_Cell", "XTV2", own => Game.Traversal(1, own | 0x801));
        game.Mod("Early.esm", style, Early, null, holder == "Early.esm" ? values : []);
        game.Mod("Late.esm", style, b => { b.Fill(4); b.Ref().Position = new P3Float(1, 2, 3); }, null, holder == "Late.esm" ? [.. values, cell] : [cell]);
        var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
        Assert.True(code == 0, stdout + stderr + game.Report);
        var t = game.Bytes("B_Ref", "XTV2");
        Assert.Equal([0u, 2, 3], GapCheck.Xtv2Flags(t));
        Assert.Equal(3 * 56, t.Length);
        Assert.Equal($"{holder} 000802", game.Link("B_Ref", "XTV2", 56 + 44));
        Assert.Equal("0F000000", Convert.ToHexString(game.Bytes("B_Ref", "XLLD")));
        Assert.Equal([1u], GapCheck.Xtv2Flags(game.Bytes("B_Cell", "XTV2")));
        Assert.Equal("Late.esm 000801", game.Link("B_Cell", "XTV2", 44));
    }

    /// <summary>0.37.1: Mutagen takes a traversal that starts with 16 zero bytes for the end of the list and writes zeros from there on, so the
    /// patch had no link there with RESULT: OK. Zeros alone at the end are normal in the game's own plugins.</summary>
    [Theory]
    [InlineData("first", false)]
    [InlineData("second", false)]
    [InlineData("zeros", true)]
    public void A_traversal_that_starts_with_zeros_is_refused_and_named(string which, bool built)
    {
        using var game = new Game();
        byte[] Value(uint own) => which switch
        {
            "first" => Game.ZeroTraversal(own | 0x802),
            "second" => [.. Game.Traversal(0, own | 0x801), .. Game.ZeroTraversal(own | 0x802)],
            _ => [.. Game.Traversal(0, own | 0x801), .. new byte[70]],
        };
        game.Mod("Early.esm", PluginStyle.Full, Early);
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Position = new P3Float(1, 2, 3); b.Top<MiscItem>("B_Misc").Value = 77; }, null, ("B_Ref", "XTV2", Value));
        var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
        Assert.True(code == (built ? 0 : 2), stdout + stderr);
        if (built)
        {
            Assert.Equal(56 + 70, game.Bytes("B_Ref", "XTV2").Length);
            Assert.Equal("Late.esm 000801", game.Link("B_Ref", "XTV2", 44));
            return;
        }
        Assert.StartsWith("RESULT: INCOMPLETE, patch ", ExeTests.ResultLine(stdout));
        Assert.Matches(@"(?m)^NOT KEPT: PlacedObject B_Ref \[00080B:Base.esm\]: field XTV2 from Late.esm can't be written\r?$", stdout);
        Assert.Equal(["B_Misc"], game.Records);
    }

    /// <summary>A traversal whose last entry is cut off is refused by its name, not with an error about an index.</summary>
    [Fact]
    public void A_traversal_that_is_cut_off_is_not_read_whole()
    {
        Assert.False(GapCheck.Xtv2ReadWhole(Game.Traversal(0, 0x801)[..52]));   // 56 bytes without flag 4
        Assert.True(GapCheck.Xtv2ReadWhole(Game.Traversal(4, 0x801)[..52]));
        Assert.True(GapCheck.Xtv2ReadWhole(Game.Traversal(0, 0x801)));
    }

    /// <summary>To Mutagen the two mods' values are equal, so nothing says which one the patch must hold.</summary>
    [Theory]
    [InlineData("XTV2", "XTV2 traversal flags")]
    [InlineData("XLLD", "XLLD light layer")]
    public void Two_values_that_mutagen_reads_as_one_are_refused_and_named(string sig, string shown)
    {
        using var game = new Game();
        byte[] Value(uint v) => sig == "XTV2" ? Game.Traversal(v & 2, 0x801) : Id(v);
        game.Mod("Early.esm", PluginStyle.Full, Early, null, ("B_Ref", sig, _ => Value(15)));
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Position = new P3Float(1, 2, 3); b.Top<MiscItem>("B_Misc").Value = 77; }, null, ("B_Ref", sig, _ => Value(1)));
        var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: INCOMPLETE, patch ", ExeTests.ResultLine(stdout));
        Assert.Matches($@"(?m)^NOT KEPT: PlacedObject B_Ref \[00080B:Base.esm\]: {shown}: Early.esm and Late.esm have different values, and patch can't tell which one to keep\r?$", stdout);
        Assert.Equal(["B_Misc"], game.Records);
    }

    /// <summary>Mutagen reads a reflection field over 65,535 bytes as empty, and the patch held it empty with RESULT: OK. A
    /// smaller one beside it is written whole.</summary>
    [Fact]
    public void A_field_that_would_be_written_empty_is_refused_and_named()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            foreach (var record in new[] { "B_Weather", "B_Weather2" }) b.Top<WeatherSetting>(record).ReflectionParent.SetTo(FormKey.Factory("000801:Base.esm"));
        });
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<WeatherSetting>("B_Weather"); b.Top<WeatherSetting>("B_Weather2"); },
            null, ("B_Weather", "REFL", _ => Game.Refl(76000, 9)), ("B_Weather2", "REFL", _ => Game.Refl(4000, 9)));
        var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: INCOMPLETE, patch ", ExeTests.ResultLine(stdout));
        Assert.Matches(@"(?m)^NOT KEPT: \w+ B_Weather \[\w{6}:Base.esm\]: field REFL from Late.esm can't be written", stdout);
        Assert.Equal(["B_Weather2"], game.Records);
        Assert.Equal(Game.Refl(4000, 9), RawPlugin.Read(game.PatchFile).Records().Single(r => Edid(r) == "B_Weather2").Subrecords().Single(s => s.Sig == "REFL").Data);
    }

    /// <summary>A patch leaves a worldspace's RNAM, OFST and CLSZ out on purpose (0.13.0), a field over 65535 bytes has its
    /// size in one of its own, and a change brought back can take a field away. None of the three is a loss.</summary>
    [Fact]
    public void Fields_left_out_on_purpose_dont_refuse_a_record()
    {
        using var game = new Game();
        static Worldspace World(Builder b) { var w = b.Top<Worldspace>("B_World"); w.SubCells.Clear(); return w; }
        game.Mod("Early.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            World(b).Name = "Early";
            b.Top<Spell>("B_Spell").Name = null;
            var n = b.Navm();
            n.NavmeshGeometry = Mesh(((ICellNavmeshParentGetter)n.NavmeshGeometry!.Parent).Parent.FormKey, 3);
            for (var i = 0; i < 9000; i++) n.NavmeshGeometry.Vertices.Add(new NavmeshVertex { Point = new P3Float(i, 1, 0) });
        });
        game.Mod("Late.esm", PluginStyle.Full, b =>
        {
            b.Fill(4);
            World(b).WaterEnvironmentMap = "late.dds";
            b.Navm();
            b.Top<Spell>("B_Spell").Description = "Late";
        }, null, ("B_World", "RNAM", _ => new byte[16]), ("B_World", "OFST", _ => new byte[8]), ("B_World", "CLSZ", _ => new byte[8]));
        var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
        Assert.True(code == 0, stdout + stderr + game.Report);
        Assert.Contains(", 0 records not built, ", ExeTests.ResultLine(stdout));
        Assert.Equal(["B_Cell", "B_Navm", "B_Spell", "B_World"], game.Records.Order());
        Assert.True(RawPlugin.Read(game.PatchFile).Records().Single(r => Edid(r) == "B_Navm").Subrecords().Single(s => s.Sig == "NVNM").Data.Length > 65535);
        Assert.False(game.Has("B_Spell", "FULL"));
        Assert.False(game.Has("B_World", "OFST"));
        Assert.False(game.Has("B_World", "RNAM"));   // a wrong one crashed the game on landing (2026-11-07)
    }

    [Fact]
    public void A_run_that_refuses_every_record_leaves_no_patch()
    {
        using var game = new Game();
        Directory.CreateDirectory(game.Out);
        game.Mod("Early.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Scale = 2; });
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Ref().Position = new P3Float(1, 2, 3); }, null, ("B_Ref", "XNSE", _ => Broken(0x01000801)));
        var (code, stdout, stderr) = game.Patch("Base.esm", "Early.esm", "Late.esm");
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: INCOMPLETE, no patch written", ExeTests.ResultLine(stdout));
        Assert.Contains("1 to do by hand", ExeTests.ResultLine(stdout));
        Assert.False(File.Exists(game.PatchFile));
    }

    [Fact]
    public void A_run_that_cant_replace_the_old_patch_leaves_it_whole()
    {
        if (!OperatingSystem.IsWindows()) return;   // elsewhere an open file can be replaced
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, Early);
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<MiscItem>("B_Misc").Value = 77; });
        Directory.CreateDirectory(game.Out);
        // a patch of an earlier run, open in another program
        Assert.Equal(0, game.Patch("Base.esm", "Early.esm", "Late.esm").Code);
        var old = File.ReadAllBytes(game.PatchFile);
        var beside = Beside(game);
        (int Code, string Stdout, string Stderr) run;
        using (new FileStream(game.PatchFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            run = game.Patch("Base.esm", "Early.esm", "Late.esm");
        Assert.True(run.Code == 2, run.Stdout + run.Stderr);
        Assert.Contains("is still the old one", run.Stdout + run.Stderr);
        Assert.Equal(old, File.ReadAllBytes(game.PatchFile));
        Assert.Equal(beside, Beside(game));
        Assert.Empty(Directory.GetDirectories(game.Out));
    }

    /// <summary>A run that stops after the new patch is in place leaves no old report, decisions or load order beside it: they describe another patch.</summary>
    [Fact]
    public void A_run_stopped_after_the_new_patch_leaves_nothing_of_the_old_one_beside_it()
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, Early);
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<MiscItem>("B_Misc").Value = 77; });
        Assert.Equal(0, game.Patch("Base.esm", "Early.esm", "Late.esm").Code);
        var old = File.ReadAllBytes(game.PatchFile);
        // the manifest is written right after the patch and its load order: a folder of that name stops the run there
        File.Delete(Path.Combine(game.Out, "patch-sources.json"));
        Directory.CreateDirectory(Path.Combine(game.Out, "patch-sources.json"));
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<MiscItem>("B_Misc").Value = 78; });
        var run = game.Patch("Base.esm", "Early.esm", "Late.esm");
        Assert.True(run.Code == 2, run.Stdout + run.Stderr);
        Assert.NotEqual(old, File.ReadAllBytes(game.PatchFile));
        Assert.False(File.Exists(Path.Combine(game.Out, "patch-decisions.json")), "the old decisions are beside the new patch");
        Assert.False(File.Exists(Path.Combine(game.Out, "patch-report.md")), "the old report is beside the new patch");
    }

    /// <summary>The files a run writes beside the patch, with their text.</summary>
    static List<string> Beside(Game game) => new[] { "patch-report.md", "patch-decisions.json", "Plugins-with-patch.txt", "patch-sources.json" }.Select(f => File.ReadAllText(Path.Combine(game.Out, f))).ToList();

    /// <summary>0.37.1: a patch that reads back differently replaced the last one. Run in this process, because no plugin is known to cause it.</summary>
    [Theory]
    [InlineData(true)]
    public void A_patch_that_reads_back_differently_leaves_the_old_one(bool before)
    {
        using var game = new Game();
        game.Mod("Early.esm", PluginStyle.Full, Early);
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<MiscItem>("B_Misc").Value = 77; });
        var old = new byte[0];
        List<string> beside = [];
        if (before)
        {
            Assert.Equal(0, game.Patch("Base.esm", "Early.esm", "Late.esm").Code);
            (old, beside) = (File.ReadAllBytes(game.PatchFile), Beside(game));
        }
        game.Mod("Late.esm", PluginStyle.Full, b => { b.Fill(4); b.Top<MiscItem>("B_Misc").Value = 78; });
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*Early.esm", "*Late.esm"]);
        var (output, said) = (Console.Out, new StringWriter());
        int code;
        try
        {
            PatchCommand.ReadBackFailsForTest.Value = true;
            Console.SetOut(said);
            code = PatchCommand.Run(["--data", game.Data, "--plugins", txt, "--out", game.Out, "--quiet"], "0.0.0", "test");
        }
        finally
        {
            Console.SetOut(output);
            PatchCommand.ReadBackFailsForTest.Value = false;
        }
        Assert.True(code == 1, said.ToString());
        Assert.Contains("ERROR [patch] made to differ by a test", said.ToString());
        Assert.Contains("no patch was written", PatchCommand.Spec.ExitCodes.Single(e => e.Code == 1).ToString());
        Assert.StartsWith("RESULT: FAILED, 1 read-back difference, no patch written" + (before ? $"; the old patch {game.PatchFile} is unchanged (" : " ("), ExeTests.ResultLine(said.ToString()));
        if (before)
        {
            Assert.Equal(old, File.ReadAllBytes(game.PatchFile));
            Assert.Equal(beside, Beside(game));
        }
        else Assert.False(File.Exists(game.PatchFile));
        Assert.Empty(Directory.GetDirectories(game.Out));
    }
}
