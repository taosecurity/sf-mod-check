// Fields that Mutagen 0.55.0 reads as something else than the file holds (0.37.1, Misread.cs): each command shows what
// the file holds, on made-up plugins and on two of the game's own records.
using System.Buffers.Binary;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class MisreadTests
{
    static int Bits(float f) => BitConverter.SingleToInt32Bits(f);
    static Percent Share(uint bits) => new((bits + 0.25) / uint.MaxValue);   // Mutagen's writer cuts the fraction off

    /// <summary>The values the made-up records hold in the file.</summary>
    sealed record Values(float Area, float Radius, uint WholeRadius, float Dirt, float Bounds, uint Chance, int RunOn);

    static readonly Values First = new(30f, 60f, 1000, 0.25f, -500f, 100, 10), Second = new(4.5f, 6.5f, 500, 0.8f, -700f, 50, 8);

    /// <summary>MisBase.esm holds one record for each field; MisMod.esm changes every one of them.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data, Old, New;
        static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

        public Game()
        {
            Data = Sub("Data");
            Write(Data, Mod("MisBase.esm", First, null));
            using (var g = new GameData(Data))
            {
                var mod = Mod("MisMod.esm", Second, g.Open("MisBase.esm"));
                PluginWriter.Write(mod, Data, g, NoGap);
            }
            (Old, New) = (Sub("old"), Sub("new"));
            Write(Old, Mod("MisBuild.esm", First, null));
            Write(New, Mod("MisBuild.esm", Second, null));
            File.WriteAllLines(Path.Combine(Dir, "Plugins.txt"), ["*MisBase.esm", "*MisMod.esm"]);
        }

        static void Write(string dir, StarfieldMod mod) { using var g = new GameData(dir); PluginWriter.Write(mod, dir, g, NoGap); }

        static StarfieldMod Mod(string name, Values v, IStarfieldModGetter? over)
        {
            var mod = Plugin.New(name, PluginStyle.Full, "test", "made-up plugin");
            T Of<T>(string id, Func<T> make, Func<IStarfieldModGetter, T> copy) => over == null ? make() : copy(over);
            var effect = Of("MIS_Effect", () => mod.MagicEffects.AddNew("MIS_Effect").FormKey, m => m.MagicEffects.First().FormKey);
            var keyword = Of("MIS_Keyword", () => mod.Keywords.AddNew("MIS_Keyword").FormKey, m => m.Keywords.First().FormKey);
            var spell = Of("MIS_Spell", () => mod.Spells.AddNew("MIS_Spell"), m => mod.Spells.GetOrAddAsOverride(m.Spells.First()));
            var entry = new Effect { BaseEffect = effect.ToNullableLink<IMagicEffectGetter>(), Data = new EffectData { Magnitude = 1, Area = Bits(v.Area), Duration = 7 } };
            entry.Conditions.Add(new ConditionFloat { Data = new GetIsIDConditionData { RunOnType = (Condition.RunOnType)v.RunOn }, ComparisonValue = 1 });
            spell.Effects.Clear();
            spell.Effects.Add(entry);
            foreach (var (id, bits) in new[] { ("MIS_FactionFloat", (uint)Bits(v.Radius)), ("MIS_FactionWhole", v.WholeRadius) })
            {
                var f = Of(id, () => mod.Factions.AddNew(id), m => mod.Factions.GetOrAddAsOverride(m.Factions.First(x => x.EditorID == id)));
                f.VendorLocation = new LocationTargetRadius { Target = new LocationFallback { Type = LocationTargetRadius.LocationType.NearSelf }, Radius = bits };
            }
            Of("MIS_Static", () => mod.Statics.AddNew("MIS_Static"), m => mod.Statics.GetOrAddAsOverride(m.Statics.First())).DirtinessScale = Share((uint)Bits(v.Dirt));
            var world = Of("MIS_World", () => mod.Worldspaces.AddNew("MIS_World"), m => mod.Worldspaces.GetOrAddAsOverride(m.Worldspaces.First()));
            world.ObjectBoundsMin = new P2Float(v.Bounds / 4096f, 0);
            world.ObjectBoundsMax = new P2Float(600 / 4096f, 600 / 4096f);
            var list = Of("MIS_List", () => mod.LeveledItems.AddNew("MIS_List"), m => mod.LeveledItems.GetOrAddAsOverride(m.LeveledItems.First()));
            list.FilterKeywordChances = [new FilterKeywordChance { Keyword = keyword.ToLink<IKeywordGetter>(), Chance = Share(v.Chance) }];
            return mod;
        }

        public string Find(params string[] args) => Run(["find", .. args, "--data", Data, "--plugins", Path.Combine(Dir, "Plugins.txt")]);

        public string Run(params string[] args)
        {
            var (_, o, e) = ExeTests.RunSplit(args);
            return o.Replace("\r\n", "\n") + e.Replace("\r\n", "\n");
        }
    }

    /// <summary>The data of the first subrecord with this signature, straight from the file.</summary>
    static byte[] Raw(string file, string sig, int nth = 0)
    {
        var b = File.ReadAllBytes(file);
        var s = System.Text.Encoding.ASCII.GetBytes(sig);
        for (int i = 0; i < b.Length - 6; i++)
            if (b.AsSpan(i, 4).SequenceEqual(s) && nth-- == 0) return b.AsSpan(i + 6, BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(i + 4))).ToArray();
        throw new InvalidOperationException($"no {sig} in {file}");
    }

    [Fact]
    public void The_made_up_plugin_holds_the_values_as_the_game_stores_them()
    {
        using var g = new Game();
        var f = Path.Combine(g.Data, "MisBase.esm");
        Assert.Equal(30f, BitConverter.ToSingle(Raw(f, "EFIT"), 4));
        Assert.Equal(60f, BitConverter.ToSingle(Raw(f, "PLVD"), 8));
        Assert.Equal(1000u, BitConverter.ToUInt32(Raw(f, "PLVD", 1), 8));
        Assert.Equal(0.25f, BitConverter.ToSingle(Raw(f, "ODTY", Array.FindIndex(Enumerable.Range(0, 9).ToArray(), n => BitConverter.ToSingle(Raw(f, "ODTY", n)) != 0)), 0));
        Assert.Equal(-500f, BitConverter.ToSingle(Raw(f, "NAM0"), 0));
        Assert.Equal(100u, BitConverter.ToUInt32(Raw(f, "LLKC"), 4));
        Assert.Equal(10u, BitConverter.ToUInt32(Raw(f, "CTDA"), 20));
    }

    [Theory]
    [InlineData("MIS_Spell", "Area: 4.5", "run on CommandTarget)")]
    [InlineData("MIS_FactionFloat", "Radius: 6.5", null)]
    [InlineData("MIS_Static", "DirtinessScale: 0.8", null)]
    [InlineData("MIS_World", "ObjectBoundsMin: -700, 0", "ObjectBoundsMax: 600, 600")]
    [InlineData("MIS_List", "Chance: 50", null)]
    public void Find_full_shows_what_the_file_holds(string record, string line, string? other)
    {
        using var g = new Game();
        var o = g.Find(record, "--full");
        Assert.Matches($@"(?m)^ *{System.Text.RegularExpressions.Regex.Escape(line)}$", o);
        if (other != null) Assert.Contains(other, o);
    }

    [Fact]
    public void Find_without_full_and_fields_show_the_same_values()
    {
        using var g = new Game();
        Assert.Contains("DirtinessScale: 0.8\n", g.Find("MIS_Static"));
        Assert.Contains("ObjectBoundsMin: -700, 0\n", g.Find("MIS_World"));
        Assert.Contains("Radius=6.5", g.Find("MIS_FactionFloat"));
        Assert.Contains("\t4.5", g.Find("--type", "SPEL", "--fields", "Effects.Data.Area", "--tsv"));
    }

    [Theory]
    [InlineData("SPEL", "Effects.Data.Area = 4.5", "Effects.Data.Area = 1083179008")]
    [InlineData("SPEL", "Effects.Conditions ~ CommandTarget", "Effects.Conditions ~ MyKiller")]
    [InlineData("FACT", "VendorLocation.Radius = 6.5", "VendorLocation.Radius = 60")]
    [InlineData("FACT", "VendorLocation.Radius = 500", "VendorLocation.Radius = 1000")]
    [InlineData("STAT", "DirtinessScale = 0.8", "DirtinessScale = 0.25")]
    [InlineData("LVLI", "FilterKeywordChances.Chance = 50", "FilterKeywordChances.Chance = 100")]
    [InlineData("WRLD", "ObjectBoundsMin ~ -700", "ObjectBoundsMin ~ -500")]
    public void Where_compares_with_what_the_file_holds(string type, string match, string noMatch)
    {
        using var g = new Game();
        Assert.Contains("RESULT: FOUND 1 ", g.Find("--type", type, "--where", match));
        Assert.Contains("RESULT: NOT FOUND", g.Find("--type", type, "--where", noMatch));
    }

    // A lock's level is one byte. The three after it are not part of it: Starfield.esm's 1,958 uncompressed XLOC subrecords
    // of 16 bytes have 00 00 00 there in 1,933 and leftover bytes in 25 (fd 5e 00 in 9 of them, "ee 1b c2" and the like in
    // the rest), and the first byte is 0, 25, 50, 75, 100 or 251 to 255. 089F63 holds "ff fd 5e 00": level 255, which
    // Mutagen reads as 6225407. Read from the file on 2026-12-26 (sf-mod-check 0.39.0).
    static StarfieldMod Locked(string name, uint level, Cell? over = null)
    {
        var mod = Plugin.New(name, PluginStyle.Full, "test", "made-up plugin");
        Cell cell;
        if (over == null)
        {
            var door = mod.Statics.AddNew("MIS_DoorBase");
            cell = new Cell(mod) { EditorID = "MIS_Cell", Flags = Cell.Flag.IsInteriorCell };
            cell.Temporary.Add(new PlacedObject(mod) { EditorID = "MIS_Door", Base = door.ToLink<IPlaceableObjectGetter>(), Lock = new LockData() });
        }
        else cell = over.DeepCopy();
        ((PlacedObject)cell.Temporary[0]).Lock!.Level = (LockLevel)level;
        ((PlacedObject)cell.Temporary[0]).Lock!.Flags = (LockData.Flag)0x4001;   // the flags are one byte too: sfta02.esm's locks hold "01 40 00 00"
        mod.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
        return mod;
    }

    [Fact]
    public void A_locks_level_is_its_first_byte_in_find_diff_conflict_and_spec_check()
    {
        using var s = new Sandbox();
        var (data, old, now) = (s.Sub("Data"), s.Sub("old"), s.Sub("new"));
        var write = new WriteOptions { GapCheck = false, FixEffects = false };
        void Write(string dir, StarfieldMod mod) { using var g = new GameData(dir); PluginWriter.Write(mod, dir, g, write); }
        var first = Locked("LockBase.esm", 0x005EFD19);   // 25, then the leftover bytes of the game's own locks
        Write(data, first);
        var cell = first.Cells.First().SubBlocks[0].Cells[0];
        foreach (var (name, level) in new[] { ("LockA.esm", 0x005EFDFFu), ("LockB.esm", 0x005EFDFEu) })
        {
            using var g = new GameData(data);
            g.Open("LockBase.esm");
            PluginWriter.Write(Locked(name, level, cell), data, g, write);
        }
        Write(old, Locked("LockBuild.esm", 0x005EFD19));
        Write(now, Locked("LockBuild.esm", 0x005EFDFF));
        var built = Path.Combine(now, "LockBuild.esm");
        Assert.Equal([0xFF, 0xFD, 0x5E, 0x00], Raw(built, "XLOC")[..4]);
        string Run(params string[] args) { var (_, o, e) = ExeTests.RunSplit(args); return (o + e).Replace("\r\n", "\n"); }
        string[] one = ["--plugin", built, "--data", data];

        Assert.Matches(@"(?m)^ *Level: RequiresKey$", Run(["find", "MIS_Door", "--full", .. one]));
        Assert.Contains("RESULT: FOUND 1 ", Run(["find", "--type", "REFR", "--where", "Lock.Level = 255", .. one]));
        Assert.Matches(@"(?m)^ *Flags: 0x1$", Run(["find", "MIS_Door", "--full", .. one]));
        Assert.Contains("RESULT: FOUND 1 ", Run(["find", "--type", "REFR", "--where", "Lock.Flags = 1", .. one]));
        Assert.Matches(@"Lock\.Level: .*\bNovice25 -> RequiresKey\b", Run("diff", Path.Combine(old, "LockBuild.esm"), built, "--data", data));

        var spec = Path.Combine(s.Dir, "spec.json");
        File.WriteAllText(spec, """{ "records": [ { "record": "MIS_Door", "fields": { "Lock.Level": 255 } } ] }""");
        Assert.Contains("1 matching, 0 different", Run("spec-check", built, spec, "--data", data));

        var list = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(list, ["*LockBase.esm", "*LockA.esm", "*LockB.esm"]);
        var report = Path.Combine(s.Dir, "report");
        Run("conflict", "--plugins", list, "--data", data, "--out", report);
        var json = File.ReadAllText(Path.Combine(report, "conflicts.json"));
        Assert.Contains("RequiresKey", json);
        Assert.Contains("Inaccessible", json);
        Assert.DoesNotContain("622", json);
    }

    static readonly (string Path, string Old, string New)[] Changes =
    [
        ("Area", "30", "4.5"), ("RunOnType", "MyKiller", "CommandTarget"), ("Radius", "60", "6.5"), ("Radius", "1000", "500"),
        ("DirtinessScale", "0.25", "0.8"), ("ObjectBoundsMin", "-500, 0", "-700, 0"), ("Chance", "100", "50"),
    ];

    [Fact]
    public void Diff_shows_both_values_as_the_files_hold_them()
    {
        using var g = new Game();
        var (old, now) = (Path.Combine(g.Old, "MisBuild.esm"), Path.Combine(g.New, "MisBuild.esm"));
        foreach (var o in new[] { g.Run("diff", old, now, "--data", g.Data), g.Run("diff", old, now, "--data", g.Data, "--renamed") })
            foreach (var (path, a, b) in Changes.Select(c => o.Contains("ObjectBoundsMin.x") && c.Path == "ObjectBoundsMin" ? ("ObjectBoundsMin.x", "-500", "-700") : c))
                Assert.Matches($@"{path}: .*\b{a} -> {b}\n".Replace("\\b-", "-"), o);
    }

    [Fact]
    public void Versions_and_summary_show_them_too()
    {
        using var g = new Game();
        Assert.Matches(@"Area.*: 30 -> 4\.5", g.Find("MIS_Spell", "--versions"));
        var s = g.Run("summary", Path.Combine(g.Data, "MisMod.esm"), "--data", g.Data);
        Assert.Contains("0.25 -> 0.8", s);
        Assert.Contains("-500, 0 -> -700, 0", s);
        Assert.Contains("Area=4.5", g.Run("summary", Path.Combine(g.Data, "MisMod.esm"), "--data", g.Data, "--json"));
    }

    /// <summary>Four object mods with a max rank of 3 and a level tier scaled offset of 7 in the bytes behind the class name.</summary>
    static string ObjectMods(Sandbox s)
    {
        var data = s.Sub("Data");
        using (var g = new GameData(data)) PluginWriter.Write(Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        var m = Plugin.New("OmMod.esm", PluginStyle.Full, "test", "made-up mod");
        foreach (var mod in new AObjectModification[] { new WeaponModification(m) { EditorID = "OM_Weapon" }, new ArmorModification(m) { EditorID = "OM_Armor" }, new NpcModification(m) { EditorID = "OM_Npc" },
                     new FloraModification(m) { EditorID = "OM_Flora" }, new ObjectModification(m) { EditorID = "OM_None" }, new UnknownObjectModification(m) { EditorID = "OM_Ship", ObjectModificationTargetName = "Spaceship_InstanceData" } })
        {
            mod.Unknown2 = 3 | 7 << 8;
            m.ObjectModifications.Add(mod);
        }
        using (var g = new GameData(data)) PluginWriter.Write(m, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        return Path.Combine(data, "OmMod.esm");
    }

    [Theory]
    [InlineData("OM_Weapon", "TESObjectWEAP_InstanceData", 0)]
    public void An_object_mods_rank_offset_and_class_name_are_the_files(string record, string name, int nth)
    {
        using var s = new Sandbox();
        var mod = ObjectMods(s);
        // the file: two counts, two bytes, the name's length, the name with its end byte, the rank, the offset
        var raw = Raw(mod, "DATA", nth);
        var end = 14 + BitConverter.ToInt32(raw, 10);
        Assert.Equal(name, System.Text.Encoding.ASCII.GetString(raw, 14, end - 14).TrimEnd('\0'));
        Assert.Equal([3, 7], raw[end..(end + 2)]);

        string[] here = ["--plugin", mod, "--data", Path.GetDirectoryName(mod)!];
        var shown = ExeTests.RunSplit(["find", record, "--full", .. here]).Stdout.Replace("\r\n", "\n");
        Assert.Matches(@"(?m)^ *MaxRank: 3$", shown);
        Assert.Matches(@"(?m)^ *LevelTierScaledOffset: 7$", shown);
        Assert.Matches($@"(?m)^ *DataName: ""?{name}""?$", shown);
        foreach (var (filter, found) in new[] { ("MaxRank = 3", true), ("MaxRank = 84", false), ("LevelTierScaledOffset = 7", true), ($"DataName ~ {name.Trim()}", true) })
            Assert.True(ExeTests.RunSplit(["find", "--type", "OMOD", "--where", $"EditorID = {record}", "--where", filter, .. here]).Stdout.Contains("RESULT: FOUND 1 ") == found, filter);
        foreach (var (field, value, code) in new[] { ("MaxRank", "3", 0), ("MaxRank", "84", 1), ("LevelTierScaledOffset", "7", 0), ("LevelTierScaledOffset", "69", 1), ("DataName", $"\"{name}\"", 0) })
        {
            var spec = Path.Combine(s.Dir, "spec.json");
            File.WriteAllText(spec, $$"""{ "records": [ { "record": "{{record}}", "fields": { "{{field}}": {{value}} } } ] }""");
            Assert.Equal(code, ExeTests.RunSplit("spec-check", mod, spec, "--data", Path.GetDirectoryName(mod)!).Code);
        }
    }

    /// <summary>A quest with a scene and two lines, and a terminal menu with a locked item.</summary>
    static string Named(Sandbox s)
    {
        var data = s.Sub("Data");
        var m = Plugin.New("NmMod.esm", PluginStyle.Full, "test", "made-up mod");
        var quest = m.Quests.AddNew("NM_Quest");
        quest.Scenes.Add(new Scene(m) { EditorID = "NM_Scene", Quest = quest.ToNullableLink<IQuestGetter>(), Flags = (Scene.Flag)0x3C3E });
        var topic = new DialogTopic(m) { EditorID = "NM_Topic", Quest = quest.ToNullableLink<IQuestGetter>() };
        foreach (var n in new[] { 0, 3 }) topic.Responses.Add(new DialogResponses(m) { EditorID = $"NM_Line{n}", SubtitlePriority = (DialogResponses.SubtitlePriorityLevel)n });
        quest.DialogTopics.Add(topic);
        var menu = m.TerminalMenus.AddNew("NM_Menu");
        menu.MenuItems = [.. new[] { 5, 1 }.Select((n, i) => new TerminalMenuItem { ID = (ushort)i, Target = new TerminalMenuItemSubmenu(), Lock = new LockData { Level = LockLevel.Master, Flags = (LockData.Flag)n } })];
        using (var g = new GameData(data)) PluginWriter.Write(m, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        return Path.Combine(data, "NmMod.esm");
    }

    /// <summary>The names of a scene's flags, a line's subtitle priority and a lock's flags, by the numbers in the file. The names and numbers were
    /// written into this test by hand from xEdit's Core/wbDefinitionsSF1.pas, commit b0e67b16 (0x2 after the Creation Kit's label); the test
    /// doesn't read that file, and doesn't prove what the game does with a bit.</summary>
    [Theory]
    [InlineData("SCEN", "NM_Scene", "Flags", "StopQuestWhenSceneEnds, TopLevelTopicsOnEnd, Interruptable, PlayerDialogue, PreventPlayerExitDialogue, AllowOrDisableDialogueCamera, NoFollowerIdleChatter, Greeting, TopLevel", "TopLevelTopicsOnEnd")]
    [InlineData("INFO", "NM_Line3", "SubtitlePriority", "Force", "High")]
    [InlineData("TMLM", "NM_Menu", "MenuItems[0].Lock.Flags", "0x1, LeveledLock", "LeveledLock")]
    public void Scene_subtitle_and_lock_names_stand_on_the_bits_written_here_from_xEdits_definitions(string type, string record, string field, string right, string wrong)
    {
        using var s = new Sandbox();
        var mod = Named(s);
        string[] here = ["--plugin", mod, "--data", Path.GetDirectoryName(mod)!];
        if (type != "TMLM")   // a list: the item that a filter means can't be named there
        {
            Assert.Matches($"(?m)^ *{field}: {right}\\r?$", ExeTests.RunSplit(["find", record, "--full", .. here]).Stdout);
            foreach (var (value, found) in new[] { (right, true), (wrong, false) })
                Assert.True(ExeTests.RunSplit(["find", "--type", type, "--where", $"EditorID = {record}", "--where", $"{field} = {value}", .. here]).Stdout.Contains("RESULT: FOUND 1 ") == found, value);
        }
        foreach (var (value, code) in new[] { (right, 0), (wrong, 1) })
        {
            var spec = Path.Combine(s.Dir, "spec.json");
            File.WriteAllText(spec, $$"""{ "records": [ { "record": "{{record}}", "fields": { "{{field}}": "{{value}}" } } ] }""");
            var (exit, o, _) = ExeTests.RunSplit("spec-check", mod, spec, "--data", Path.GetDirectoryName(mod)!);
            Assert.True(code == exit, o);
        }
    }

    [Fact]
    public void Eleven_has_no_name_and_the_other_run_on_names_stay()
    {
        object? Shown(int n) => Misread.Value(null, "RunOnType", (Condition.RunOnType)n);
        Assert.Equal(["Subject", "EventData", "CommandTarget", "EventCameraRef", "MyKiller", "11", "12", "PlayerShip"],
            new[] { 0, 7, 8, 9, 10, 11, 12, 14 }.Select(n => Shown(n)!.ToString()!));
    }

    // an effect of ArtifactPowerElementalBlast_Spell holds 00 00 F0 41 in its EFIT, which is 30.0
    [NeedsStarfieldFact]
    public void The_games_own_spell_has_an_area_of_30()
    {
        var (code, o, e) = ExeTests.RunSplit("find", "2C5391:Starfield.esm", "--full", "--plugin", Path.Combine(NeedsStarfieldFactAttribute.Data, "Starfield.esm"),
            "--data", NeedsStarfieldFactAttribute.Data);
        Assert.True(o.Contains("Area: 30"), $"exit {code}, error text: {e}\noutput: {o}");
        Assert.DoesNotContain("1106247680", o);
    }
}
