// `edit --persistent on|off <reference>` (0.37.0): a placed reference gets or loses the persistent flag and moves to the group that goes with it, the
// world's persistent cell included, and nothing else changes. Made-up plugins only.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.EditListFixTests;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class EditPersistentTests
{
    const string World = "World.esm";
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");
    static readonly FormLinkNullable<IPlaceableObjectGetter> Misc = new(FormKey.Factory("000800:Base.esm"));

    static PlacedObject Ref(StarfieldMod mod, string name, float x = 5, float y = 5, bool persistent = false) =>
        new(mod) { EditorID = name, Base = Misc, Position = new P3Float(x, y, 1), MajorRecordFlagsRaw = persistent ? 0x400 : 0 };

    static Cell Outside(StarfieldMod mod, string name, int x, int y, params IPlaced[] refs) =>
        new(mod) { EditorID = name, Grid = new CellGrid { Point = new P2Int(x, y) }, Temporary = [.. refs] };

    static WorldspaceBlock Block(params Cell[] cells) => new()
    {
        GroupType = GroupTypeEnum.ExteriorCellBlock,
        Items = [new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = [.. cells] }],
    };

    static void Inside(StarfieldMod mod, params Cell[] cells) =>
        mod.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = [.. cells] } } });

    static Cell Room(StarfieldMod mod, string name, IPlaced[] persistent, IPlaced[] temporary) =>
        new(mod) { EditorID = name, Flags = Cell.Flag.IsInteriorCell, Persistent = [.. persistent], Temporary = [.. temporary] };

    static Game Mod(Action<Builder> build, PluginStyle style = PluginStyle.Full, params string[] masters)
    {
        var game = new Game();
        game.Mod("Mod.esm", style, b => { b.Fill(2); build(b); }, masters);
        return game;
    }

    /// <summary>Three rooms: one with both kinds of references, one with only a temporary one and one with only a persistent one.</summary>
    internal static Game Rooms(PluginStyle style = PluginStyle.Full) => Mod(b =>
    {
        var m = b.Mod;
        Inside(m, Room(m, "M_Both", [Ref(m, "M_P1", persistent: true), Ref(m, "M_P2", persistent: true)], [Ref(m, "M_T1"), Ref(m, "M_T2"), new PlacedNpc(m) { EditorID = "M_Actor", Position = new P3Float(1, 2, 3) }]),
            Room(m, "M_OnlyT", [], [Ref(m, "M_T3")]), Room(m, "M_OnlyP", [Ref(m, "M_P3", persistent: true)], []));
    }, style);

    /// <summary>A world with its persistent cell and four cells of the grid, one of them with negative coordinates. The first has the x of the second.</summary>
    internal static Game Outdoors(bool top = true) => Mod(b => Lands(b.Mod, top));

    static void Lands(StarfieldMod m, bool top, string p = "M")
    {
        var world = m.Worldspaces.AddNew($"{p}_World");
        if (top) world.TopCell = new Cell(m) { EditorID = $"{p}_Top", MajorRecordFlagsRaw = 0x400, Grid = new CellGrid(), Persistent = [Ref(m, $"{p}_Far", -20, 130, true), Ref(m, $"{p}_Near", 99.9f, 0, true), Ref(m, $"{p}_Lost", 950, 950, true)] };
        world.SubCells.Add(Block(Outside(m, $"{p}_C05", 0, 5), Outside(m, $"{p}_C00", 0, 0, Ref(m, $"{p}_T1", 10, 20), Ref(m, $"{p}_T2", 30, 40)), Outside(m, $"{p}_CN1", -1, 1), Outside(m, $"{p}_C10", 1, 0, Ref(m, $"{p}_T3", 110, 20))));
    }

    /// <summary>Each placed reference and cell with where it stands: "world / cell / group type", by EditorID, in the file's order. Read raw.</summary>
    static List<(string Name, string Where)> Places(string path)
    {
        var names = Records(path).GroupBy(r => r.FormId).ToDictionary(g => g.Key, g => PatchLinksTests.Edid(g.First()));
        var list = new List<(string, string)>();
        using var f = new RawFile(path);
        var w = new RawWalker(f, deep: false, (_, _, _) => { });
        string Name(uint? id) => id is { } n ? names.GetValueOrDefault(n) is { Length: > 0 } s ? s : n.ToString("X8") : "-";
        w.OnRecord = r => { if (r.Sig is "REFR" or "ACHR" or "CELL") list.Add((Name(r.FormId), $"{Name(w.CurrentWorld)} / {Name(w.CurrentCell)} / {w.CurrentGroupType}")); };
        w.Walk();
        return list;
    }

    static string Where(string path, string name) => Places(path).Single(p => p.Name == name).Where;
    static uint FlagsOf(string path, string name) => Record(path, name).Flags;

    /// <summary>Only these references changed: their flag and their place. Every other record has its bytes, and its place in the same order.</summary>
    static void Only(Game game, string moved, params string[] added)
    {
        var names = moved.Split(' ');
        var (before, after) = (Records(Input(game)), Records(New(game)));
        foreach (var name in names)
        {
            var (a, b) = (before.Single(r => PatchLinksTests.Edid(r) == name).Bytes.ToArray(), after.Single(r => PatchLinksTests.Edid(r) == name).Bytes.ToArray());
            a[9] ^= 4;   // the flag 0x400
            Assert.Equal(a, b);
        }
        bool Stays(string name) => !names.Contains(name) && !added.Contains(name);
        Assert.Equal(before.Where(r => Stays(PatchLinksTests.Edid(r))).Select(r => Convert.ToHexString(r.Bytes)), after.Where(r => Stays(PatchLinksTests.Edid(r))).Select(r => Convert.ToHexString(r.Bytes)));
        Assert.Equal(Places(Input(game)).Where(p => Stays(p.Name)), Places(New(game)).Where(p => Stays(p.Name)));
        var file = RawPlugin.Read(New(game));
        Assert.Equal((uint)file.ItemCount(), BitConverter.ToUInt32(file.Header.Subrecords().Single(s => s.Sig == "HEDR").Data, 4));
    }

    static string[] Args(string on, string off) =>
        [.. on.Split(' ', StringSplitOptions.RemoveEmptyEntries).SelectMany(r => new[] { "--persistent", "on", r }), .. off.Split(' ', StringSplitOptions.RemoveEmptyEntries).SelectMany(r => new[] { "--persistent", "off", r })];

    static string Refused(Game game, string why, string fix, params string[] args)
    {
        var (code, stdout, stderr) = Edit(game, args);
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains(why, stdout + stderr);
        Assert.Contains(fix, stderr);
        Assert.False(File.Exists(New(game)));
        return stderr;
    }

    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Inside_a_reference_goes_to_the_other_group_of_its_cell(PluginStyle style)
    {
        using var game = Rooms(style);
        var stdout = Ok(game, Args("M_T1 M_Actor M_T3", "M_P1 M_P3"));
        Only(game, "M_T1 M_Actor M_T3 M_P1 M_P3");
        foreach (var (name, where) in new[] { ("M_T1", "- / M_Both / 8"), ("M_Actor", "- / M_Both / 8"), ("M_T3", "- / M_OnlyT / 8"), ("M_P1", "- / M_Both / 9"), ("M_P3", "- / M_OnlyP / 9") })
            Assert.Equal(where, Where(New(game), name));
        Assert.Matches(@"(?m)^edit persistent \w{6}:Mod\.esm: REFR M_T1 \[\w{6}:Mod\.esm\] is persistent now, in CELL M_Both \[\w{6}:Mod\.esm\]\r?$", stdout);
        Assert.Matches(@"(?m)^edit persistent \w{6}:Mod\.esm: REFR M_P3 \[\w{6}:Mod\.esm\] is temporary now, in CELL M_OnlyP \[\w{6}:Mod\.esm\]\r?$", stdout);
        Assert.Contains("; 5 references changed; ", stdout);
        Assert.DoesNotContain("WARNING", stdout);
    }

    /// <summary>A cell keeps one group of each kind, and one that is left empty goes.</summary>
    [Fact]
    public void No_group_is_left_empty_or_made_twice()
    {
        using var game = Rooms();
        Ok(game, Args("M_T1 M_T2 M_Actor M_T3", "M_P1"));
        var mod = PluginEdit.Layout(File.ReadAllBytes(New(game)));
        var groups = new List<(uint, int)>();
        var b = File.ReadAllBytes(New(game));
        for (long pos = 24 + mod.HeaderSize; pos < b.Length;)
        {
            var size = BitConverter.ToUInt32(b, (int)pos + 4);
            if (System.Text.Encoding.ASCII.GetString(b, (int)pos, 4) != "GRUP") { pos += 24 + size; continue; }
            if (BitConverter.ToInt32(b, (int)pos + 12) is 8 or 9) { Assert.True(size > 24); groups.Add((BitConverter.ToUInt32(b, (int)pos + 8), BitConverter.ToInt32(b, (int)pos + 12))); }
            pos += 24;
        }
        Assert.Equal(groups.Distinct().Count(), groups.Count);
        Assert.Equal(4, groups.Count);   // M_Both has two, the other rooms one each
    }

    [Fact]
    public void Outside_it_goes_to_the_worlds_persistent_cell_and_back_to_the_cell_at_its_position()
    {
        using var game = Outdoors();
        var stdout = Ok(game, Args("M_T1 M_T3", "M_Far M_Near"));
        Only(game, "M_T1 M_T3 M_Far M_Near");
        foreach (var (name, where) in new[] { ("M_T1", "M_World / M_Top / 8"), ("M_T3", "M_World / M_Top / 8"), ("M_Far", "M_World / M_CN1 / 9"), ("M_Near", "M_World / M_C00 / 9") })
            Assert.Equal(where, Where(New(game), name));
        Assert.Matches(@"REFR M_T1 \[\w{6}:Mod\.esm\] is persistent now, moved from CELL M_C00 \[\w{6}:Mod\.esm\] to CELL M_Top \[\w{6}:Mod\.esm\], the persistent cell of WRLD M_World \[\w{6}:Mod\.esm\]", stdout);
        Assert.Matches(@"REFR M_Far \[\w{6}:Mod\.esm\] is temporary now, moved from CELL M_Top \[\w{6}:Mod\.esm\], the persistent cell of WRLD M_World \[\w{6}:Mod\.esm\], to CELL M_CN1 \[\w{6}:Mod\.esm\]", stdout);
    }

    [Fact]
    public void Outside_it_needs_a_cell_to_go_to()
    {
        using (var game = Outdoors())
            Refused(game, "stands in the cell at 9, 9 of WRLD M_World [", "The cell has to be in the plugin as an override first", Args("", "M_Lost"));
        using (var game = Outdoors(top: false))
            Refused(game, "WRLD M_World [", "Set the flag in the Creation Kit, which makes that cell.", Args("M_T1", ""));
    }

    /// <summary>World.esm has a world with a persistent cell, whose lighting is a record of World.esm. Late.esm changes that cell. Mod.esm changes the world's cell
    /// at 0, 0 and puts a reference there.</summary>
    static Game Overriding(bool late, bool compressed = false, bool other = false)
    {
        var game = new Game();
        game.Mod(World, PluginStyle.Full, b =>
        {
            Lands(b.Mod, true, "W");
            var top = b.Mod.Worldspaces.Single().TopCell!;
            var light = b.Mod.LightingTemplates.AddNew("W_Light");
            top.LightingTemplate.SetTo(light);
            top.WaterHeight = 3;
            if (compressed) top.MajorRecordFlagsRaw |= 0x40000;
            if (other) top.Name = "A name";
        });
        // the masters the mod lists before World.esm move World.esm's numbers
        game.Mod("Early.esm", PluginStyle.Full, b => b.Fill(1));
        Worldspace Its(bool grid)
        {
            using var g = new GameData(game.Data);
            g.Open("Base.esm");
            var world = (Worldspace)g.Open(World).Worldspaces.Single().DeepCopy();
            if (grid) world.TopCell = null; else { world.SubCells.Clear(); world.TopCell!.Persistent.Clear(); }
            return world;
        }
        if (late) game.Mod("Late.esm", PluginStyle.Full, b => { var w = Its(false); w.TopCell!.WaterHeight = 7; b.Mod.Worldspaces.Add(w); }, [World]);
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            var w = Its(true);
            var cell = w.SubCells.Single().Items.Single().Items.Single(c => c.EditorID == "W_C00");
            cell.Temporary.Add(Ref(b.Mod, "M_New", 50, 50));
            cell.Temporary.RemoveAll(r => r.EditorID == "W_T2");
            w.SubCells.Single().Items.Single().Items.RemoveAll(c => c.EditorID != "W_C00");
            b.Mod.Worldspaces.Add(w);
        }, ["Early.esm", World, .. late ? new[] { "Late.esm" } : []]);
        return game;
    }

    static float Water(string path, string cell) => BitConverter.ToSingle(Record(path, cell).Subrecords().Single(s => s.Sig == "XCLW").Data);

    /// <summary>The world's persistent cell comes along from the last master that has it, with its link to the lighting right.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_missing_persistent_cell_comes_from_the_last_master_that_has_it(bool late, bool compressed)
    {
        using var game = Overriding(late, compressed);
        var stdout = Ok(game, Args("M_New W_T1", ""));
        Only(game, "M_New W_T1", "W_Top");
        Assert.Equal("W_World / W_Top / 8", Where(New(game), "M_New"));
        Assert.Equal("W_World / W_Top / 8", Where(New(game), "W_T1"));
        Assert.Equal("W_World / - / 1", Where(New(game), "W_Top"));
        Assert.Equal(("W_Top", "M_New"), Places(New(game)).Where(p => p.Where.StartsWith("W_World")).Select(p => p.Name).ToList() is var l ? (l[0], l.First(n => n == "M_New")) : default);
        Assert.Equal(late ? 7 : 3, Water(New(game), "W_Top"));
        Assert.Equal(compressed, (FlagsOf(New(game), "W_Top") & 0x40000) != 0);
        Assert.Equal(Record(Path.Combine(game.Data, World), "W_Light").FormId & 0xFFFFFF | 0x02000000, BitConverter.ToUInt32(Record(New(game), "W_Top").Subrecords().Single(s => s.Sig == "LTMP").Data));
        Assert.Matches($@"(?m)^edit persistent \w{{6}}:World\.esm: CELL W_Top \[\w{{6}}:World\.esm\], the persistent cell of WRLD W_World \[\w{{6}}:World\.esm\], added as {(late ? "Late" : "World")}\.esm has it\r?$", stdout);
        Assert.Contains("; 2 references changed; ", stdout);
    }

    [Fact]
    public void A_persistent_cell_with_something_unknown_in_it_isnt_taken_over()
    {
        using var game = Overriding(false, other: true);
        Refused(game, "World.esm's copy of it has something that can't be taken over", "it has to be in the plugin as an override first", Args("M_New", ""));
    }

    static uint[] Onam(string path) => RawPlugin.Read(path).Header.Subrecords().Where(s => s.Sig == "ONAM").SelectMany(s => Enumerable.Range(0, s.Data.Length / 4).Select(i => BitConverter.ToUInt32(s.Data, i * 4))).ToArray();

    /// <summary>The header's ONAM lists a master's temporary reference, so it loses one that is persistent now and gets it back.</summary>
    [Fact]
    public void Onam_lists_a_masters_reference_only_while_it_is_temporary()
    {
        using var game = Mod(b => { b.Ref().Scale = 2; b.Navm(); });
        uint number = Record(Input(game), "B_Ref").FormId;
        var listed = Onam(Input(game));
        Assert.Contains(number, listed);
        Ok(game, Args("B_Ref", ""));
        Only(game, "B_Ref");
        Assert.Equal(listed.Where(n => n != number), Onam(New(game)));

        File.Copy(New(game), Input(game), overwrite: true);
        File.Delete(New(game));
        Ok(game, Args("", "B_Ref"));   // its master has it as a temporary one
        Only(game, "B_Ref");
        Assert.Equal(listed.Order(), Onam(New(game)).Order());
    }

    [Fact]
    public void A_reference_that_is_persistent_in_a_master_stays_persistent()
    {
        using var game = new Game();
        game.Mod(World, PluginStyle.Full, b => Lands(b.Mod, true, "W"));
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            using var g = new GameData(game.Data);
            g.Open("Base.esm");
            b.Mod.Worldspaces.Add((Worldspace)g.Open(World).Worldspaces.Single().DeepCopy());
        }, [World]);
        Refused(game, "REFR W_Near [", "Only a new reference, or one its masters have as a temporary one, can be made temporary.", Args("", "W_Near"));
        Ok(game, Args("W_T1", ""));
        Only(game, "W_T1");
    }

    [Theory]
    [InlineData("on", "M_Both", "isn't a placed reference")]
    [InlineData("on", "M_P1", "is persistent already")]
    [InlineData("off", "M_T1", "is temporary already")]
    [InlineData("on", "M_Nothing", "holds no ")]
    public void Some_records_are_refused(string state, string record, string why)
    {
        using var game = Rooms();
        Refused(game, why, "", "--persistent", state, record);
    }

    [Fact]
    public void A_reference_is_given_once()
    {
        using var game = Rooms();
        var id = $"{Record(Input(game), "M_T1").FormId & 0xFFFFFF:X6}:Mod.esm";
        Refused(game, "REFR M_T1 [", "Give each reference once per run.", "--persistent", "on", "M_T1", "--persistent", "on", id);
    }

    [Fact]
    public void A_deleted_reference_and_one_in_the_wrong_group_are_refused()
    {
        using var game = Rooms();
        void Flag(string name, uint flag)
        {
            var b = File.ReadAllBytes(Input(game));
            File.WriteAllBytes(Input(game), PluginEdit.Rewrite(b, b[..(24 + (int)Bytes.U32(b, 4))], (r, _) => r.FormId == Record(Input(game), name).FormId ? new PluginEdit.RecordChange(r.FormId, null) { Flags = r.Flags ^ flag } : null));
        }
        Flag("M_T1", 0x20);
        Flag("M_T2", 0x400);
        Refused(game, "is marked deleted", "`sf-mod-check clean`", Args("M_T1", ""));
        Refused(game, "doesn't stand in its cell's group of persistent references, although its flag says so", "sf-mod-check can't move it to the right group yet.", Args("", "M_T2"));
    }

    /// <summary>What links to a reference that is temporary now is named, but not where the official plugins link to temporary ones too.</summary>
    [Fact]
    public void What_may_need_a_persistent_reference_is_named()
    {
        using var game = Mod(b =>
        {
            var m = b.Mod;
            var target = Ref(m, "M_Target", persistent: true);
            FormLink<T> To<T>() where T : class, IMajorRecordGetter => new(target.FormKey);
            var child = Ref(m, "M_Child");
            child.EnableParent = new EnableParent { Reference = To<IPlacedGetter>() };
            var linked = Ref(m, "M_Linked");
            linked.LinkedReferences.Add(new LinkedReferences { Reference = To<IPlacedGetter>() });
            Inside(m, Room(m, "M_Room", [target, Ref(m, "M_Other", persistent: true)], [child, linked]));
            m.FormLists.AddNew("M_List").Items.Add(To<IStarfieldMajorRecordGetter>());
            m.Quests.AddNew("M_Quest").VirtualMachineAdapter = new QuestAdapter
            {
                Scripts = { new ScriptEntry { Name = "Test:Holder", Properties = { new ScriptObjectProperty { Name = "Target", Object = To<IStarfieldMajorRecordGetter>() } } } },
            };
        });
        var stdout = Ok(game, Args("", "M_Target M_Other"));
        var warnings = stdout.Split('\n').Where(l => l.StartsWith("WARNING: ")).Select(l => l.Trim()).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.StartsWith("WARNING: QUST M_Quest [") && w.Contains("] links to REFR M_Target [") && w.Contains("] (VMAD): it may need the reference while its cell isn't loaded"));
        Assert.Contains(warnings, w => w.StartsWith("WARNING: REFR M_Child [") && w.Contains("] (XESP): "));
        Assert.Contains("; 2 references changed; 2 warnings about references that are temporary now; ", stdout);
        File.Delete(New(game));
        Assert.DoesNotContain("WARNING", Ok(game, Args("M_Child", "M_Other")));
    }

    [Fact]
    public void Json_names_the_reference_its_flag_and_its_cells()
    {
        using var game = Outdoors();
        var (code, stdout, stderr) = Edit(game, [.. Args("M_T1", ""), "--json"]);
        Assert.True(code == 0, stdout + stderr);
        string Key(string name) => $"{Record(Input(game), name).FormId & 0xFFFFFF:X6}:Mod.esm";
        var edit = JsonDocument.Parse(stdout).RootElement.GetProperty("edits").EnumerateArray().Single();
        Assert.Equal(("persistent", Key("M_T1"), "REFR", "M_T1", true, Key("M_C00"), Key("M_Top")), (edit.GetProperty("edit").GetString(), edit.GetProperty("record").GetString(), edit.GetProperty("type").GetString(),
            edit.GetProperty("editorId").GetString(), edit.GetProperty("persistent").GetBoolean(), edit.GetProperty("oldCell").GetString(), edit.GetProperty("newCell").GetString()));
    }

    /// <summary>A renamed reference moves too, and the plugin can become a light one in the same run.</summary>
    [Fact]
    public void It_goes_with_new_names_and_the_light_flag()
    {
        using var game = Outdoors();
        Ok(game, [.. Args("M_T1", "M_Far"), "--rename-editorids", "M_=New_", "--set-light"]);
        Assert.Equal("New_World / New_Top / 8", Where(New(game), "New_T1"));
        Assert.Equal("New_World / New_CN1 / 9", Where(New(game), "New_Far"));
        Assert.Equal((0x400u, 0u), (FlagsOf(New(game), "New_T1") & 0x400, FlagsOf(New(game), "New_Far") & 0x400));
    }

    [Theory]
    [InlineData("takes on or off and then the reference, not \"yes\"", "--persistent", "yes", "M_T1")]
    [InlineData("needs two values: on or off, and the reference", "--persistent", "on")]
    [InlineData("--remove and --persistent don't go in one run", "--persistent", "on", "M_T1", "--remove", "M_T2")]
    [InlineData("--persistent and --fix-lists don't go in one run", "--persistent", "on", "M_T1", "--fix-lists")]
    [InlineData("--persistent and --restore-names don't go in one run", "--persistent", "on", "M_T1", "--restore-names")]
    public void Bad_arguments_are_refused(string why, params string[] args)
    {
        using var game = Rooms();
        Refused(game, why, "", args);
    }

    /// <summary>A file with the reference in another place, or with something else moved or changed, isn't kept.</summary>
    [Theory]
    [InlineData("not moved", "doesn't stand in the group for persistent references of its cell")]
    [InlineData("wrong cell", "doesn't stand in the group for persistent references of its cell")]
    [InlineData("other moved", "")]
    [InlineData("other order", "a record that no edit touches stands in another place in the new file")]
    [InlineData("other flag", "")]
    [InlineData("body", "")]
    [InlineData("no flag", "")]
    public void A_wrong_file_isnt_kept(string fault, string why)
    {
        using var game = Outdoors();
        uint Id(string name) => Record(Input(game), name).FormId;
        var (t1, t2, far, c00, c10, top) = (Id("M_T1"), Id("M_T2"), Id("M_Far"), Id("M_C00"), Id("M_C10"), Id("M_Top"));
        byte[] Changed(byte[] b, uint id, Func<BuildRecord, PluginEdit.RecordChange> change) => PluginEdit.Rewrite(b, b[..(24 + (int)Bytes.U32(b, 4))], (r, _) => r.FormId == id ? change(new(r.FormId, r.Flags)) : null);
        byte[] Counted(byte[] b) { RecordRemoval.SetCount(b); return b; }
        EditProof.CorruptForTest = b => fault switch
        {
            "not moved" => Counted(Clean.MoveToCells(b, new() { [t1] = (c00, 9) })),
            "wrong cell" => Counted(Clean.MoveToCells(b, new() { [t1] = (c10, 8) })),
            "other moved" => Counted(Clean.MoveToCells(b, new() { [t2] = (c10, 9) })),
            "other order" => Counted(Clean.MoveToCells(b, new() { [far] = (top, 8) })),   // from the first to the last in its group
            "other flag" => Changed(b, t1, r => new(r.Id, null) { Flags = r.Flags | 0x800 }),
            "no flag" => Changed(b, t1, r => new(r.Id, null) { Flags = r.Flags ^ 0x400 }),
            _ => Changed(b, t1, r => new(r.Id, body => { body = body.ToArray(); body[^1] ^= 1; return body; })),
        };
        try
        {
            var (code, stdout, stderr) = Edit(game, Args("M_T1", ""));
            Assert.True(code == 1, stdout + stderr);
            Assert.Contains("RESULT: NOT KEPT (the diff proof failed; ", stdout);
            Assert.Contains(why, stdout);
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }

    sealed record BuildRecord(uint Id, uint Flags);

    /// <summary>The added cell is the master's: another value in it is found.</summary>
    [Fact]
    public void An_added_cell_that_isnt_the_masters_isnt_kept()
    {
        using var game = Overriding(false);
        EditProof.CorruptForTest = b => PluginEdit.Rewrite(b, b[..(24 + (int)Bytes.U32(b, 4))], (r, _) => r.Sig != "CELL" || (r.Flags & 0x400) == 0 ? null
            : new PluginEdit.RecordChange(r.FormId, body => PluginEdit.PackFields(SfModCheck.Subrecords.Parse(body, out string? _).Select(f => f.Type == "XCLW" ? (f.Type, BitConverter.GetBytes(4f)) : f))));
        try
        {
            var (code, stdout, stderr) = Edit(game, Args("M_New", ""));
            Assert.True(code == 1, stdout + stderr);
            Assert.Contains("differs from World.esm's in WaterHeight", stdout);
        }
        finally { EditProof.CorruptForTest = null; }
    }
}
