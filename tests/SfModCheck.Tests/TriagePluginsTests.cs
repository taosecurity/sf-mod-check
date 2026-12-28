// Triage section "Plugins" (0.8.0, chunk C2) on made-up games and mods: a Starfield.esm and an SFBGS003.esm built here
// with BuildKit, a game archive made in the test, and mods that hold an ITM, a deleted official record, an undone official
// change, a missing script, temporary references left out of ONAM, a missing master and text that isn't UTF-8. No game
// files are read. Also ConflictAnalyzer's `only` set.
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class TriagePluginsTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    static readonly WriteOptions NoOnam = new() { GapCheck = false, FixEffects = false, OverriddenForms = Mutagen.Bethesda.Plugins.Binary.Parameters.OverriddenFormsOption.NoCheck };

    /// <summary>A made-up game: Starfield.esm with two keywords, a misc item (value 5, weight 1) and an interior cell
    /// holding one temporary placed object; SFBGS003.esm (an official update) raises the misc item's value to 10; the
    /// archive "Starfield - Misc.ba2" holds scripts\trtest\found.pex. Mods are written into ModDir.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data, ModDir;
        public Game(bool dlc = true)
        {
            Data = Path.Combine(Sub("Game"), "Data");
            Directory.CreateDirectory(Data);
            ModDir = Sub("Mod");
            var s = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
            s.Keywords.AddNew("S_KeepKw");
            s.Keywords.AddNew("S_GoneKw");
            var misc = s.MiscItems.AddNew("S_Misc");
            misc.Value = 5;
            misc.Weight = 1;
            var cell = new Cell(s) { EditorID = "S_Cell" };
            cell.Temporary.Add(new PlacedObject(s) { Base = misc.ToLink<IPlaceableObjectGetter>() });
            s.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
            using (var g = new GameData(Data)) PluginWriter.Write(s, Data, g, NoGap);
            if (dlc)
            {
                var d = Plugin.New("SFBGS003.esm", PluginStyle.Full, "test", "made-up official update");
                using var g = new GameData(Data);
                d.MiscItems.GetOrAddAsOverride(g.Open("Starfield.esm").MiscItems.First()).Value = 10;
                PluginWriter.Write(d, Data, g, NoGap);
            }
            File.WriteAllBytes(Path.Combine(Data, "Starfield - Misc.ba2"), TriageFilesTests.Gnrl(("scripts/TrTest/Found.pex", 10, false)));
        }

        /// <summary>Writes a light mod into ModDir (masters from Data and ModDir) and returns its path.</summary>
        public string Mod(string name, Action<StarfieldMod, Func<string, IStarfieldModGetter>> build, WriteOptions? o = null, string? dir = null, PluginStyle style = PluginStyle.Light)
        {
            var mod = Plugin.New(name, style, "test", "made-up mod");
            using var g = new GameData(Data, [ModDir]);
            build(mod, n => g.Open(n));
            return PluginWriter.Write(mod, dir ?? ModDir, g, o ?? NoGap);
        }

        /// <summary>The mod folder as triage's input, or with plugin set, that bare plugin (0.31.0).</summary>
        public TriageContext Context(string? dataDir = null, string? plugin = null)
        {
            var data = dataDir ?? Data;
            var kind = plugin == null ? TriageInputKind.Folder : TriageInputKind.Plugin;
            var input = plugin ?? ModDir;
            var (root, files) = TriageCommand.Gather(kind, input, "unused");
            var report = new TriageReport { InputName = "Mod", HasGame = File.Exists(Path.Combine(data, "Starfield.esm")), DataDir = data };
            return new TriageContext
            {
                Options = new TriageOptions { DataDir = data }, Kind = kind, InputPath = input, Root = root, Files = files,
                DataPrefix = "", DataDir = data, Work = Sub("work"), Report = report,
            };
        }
    }

    static List<TriageFinding> Run(TriageContext c)
    {
        VanillaIndex.ForgetLoaded();
        var f = TriagePlugins.Run(c).ToList();
        c.Report.Findings.AddRange(f);
        return f;
    }

    static string List(IEnumerable<TriageFinding> f) => string.Join("\n", f.Select(x => $"  {x.Level} {x.File}: {x.Text}"));

    static TriageFinding One(List<TriageFinding> f, TriageLevel level, string file, string fragment)
    {
        var hits = f.Where(x => x.Level == level && x.File == file && x.Text.Contains(fragment)).ToList();
        Assert.True(hits.Count == 1, $"wanted one {level} {file} ~'{fragment}', got:\n{List(f)}");
        return hits[0];
    }

    static void None(List<TriageFinding> f, TriageLevel level, string fragment) =>
        Assert.True(!f.Any(x => x.Level == level && x.Text.Contains(fragment)), $"wanted no {level} ~'{fragment}', got:\n{List(f)}");

    static TriageTable Table(TriageContext c, string title) => c.Report.Tables.Single(t => t.Title == title);

    /// <summary>The temporary placed object of Starfield.esm's cell, overridden with a change.</summary>
    static void PlacedOverride(StarfieldMod m, IStarfieldModGetter b)
    {
        var baseCell = b.Cells.Records.First().SubBlocks.First().Cells.First();
        var cell = (Cell)baseCell.DeepCopy();
        cell.Temporary.Clear(); cell.Persistent.Clear(); cell.NavigationMeshes.Clear();
        var r = (PlacedObject)baseCell.Temporary.First().DeepCopy();
        r.Radius = 5;
        cell.Temporary.Add(r);
        m.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
    }

    [Fact]
    public void The_tip_for_a_deleted_reference_says_clean_undeletes_the_placed_references()
    {
        using var game = new Game();
        game.Mod("TrDel.esm", (m, open) =>
        {
            PlacedOverride(m, open("Starfield.esm"));
            m.Cells.Records.First().SubBlocks.First().Cells.First().Temporary.First().IsDeleted = true;
        });
        var del = One(Run(game.Context()), TriageLevel.Look, "trdel.esm", "deletes 1 record of Starfield.esm");
        Assert.EndsWith(" (`sf-mod-check clean` undeletes and disables the placed references in a new copy)", del.Text);
    }

    // ---- 0.36.0: quest-fragment-cast, on the mod's scripts and the game's ----

    /// <summary>A mod with one quest whose stage 10 fragment casts it to the script given; the quest carries SFM:Carried,
    /// which extends the game's SFM:Base. The mod's scripts are loose or in its own archive.</summary>
    static List<TriageFinding> CastRun(Game game, string castTo, bool loose, bool shipFragment = true, string archive = "TrCast - Main.ba2")
    {
        const string frag = "SFM:QF_Cast", fn = "Fragment_Stage_0010_Item_00";
        static byte[] Script(string name, string parent, params PFn[] fns) => PexBytes.Build([new PObj(name, parent, States: [("", fns)])]);
        File.WriteAllBytes(Path.Combine(game.Data, "Starfield - Misc.ba2"), TriageScriptsTests.Ba2(("scripts/sfm/base.pex", Script("SFM:Base", "Quest"), true)));
        game.Mod("TrCast.esm", (m, _) =>
        {
            var q = m.Quests.AddNew("TrC_Quest");
            q.Stages.Add(new QuestStage { Index = 10, Flags = QuestStage.Flag.RunOnStart });
            q.VirtualMachineAdapter = new QuestAdapter { Script = new ScriptEntry { Name = frag } };
            q.VirtualMachineAdapter.Scripts.Add(new ScriptEntry { Name = "SFM:Carried" });
            q.VirtualMachineAdapter.Fragments.Add(new QuestScriptFragment { Stage = 10, ScriptName = frag, FragmentName = fn });
        });
        var scripts = new List<(string Name, byte[] Data)> { ("carried", Script("SFM:Carried", "SFM:Base")) };
        if (shipFragment)
            scripts.Add(("qf_cast", Script(frag, "Quest", new PFn(fn, Locals: [("::NoneVar", "None"), ("__temp", "Quest"), ("kmyQuest", castTo)],
                Code: [new PIns(0x0E, [PV.Id("__temp"), PV.Id("self")]), new PIns(0x0E, [PV.Id("kmyQuest"), PV.Id("__temp")]), PIns.CallMethod("GiveReward", "kmyQuest", "::NoneVar")]))));
        if (loose)
        {
            var dir = Path.Combine(game.ModDir, "Scripts", "SFM");
            Directory.CreateDirectory(dir);
            foreach (var (name, bytes) in scripts) File.WriteAllBytes(Path.Combine(dir, name + ".pex"), bytes);
        }
        else File.WriteAllBytes(Path.Combine(game.ModDir, archive), TriageScriptsTests.Ba2(scripts.Select(x => ("scripts/sfm/" + x.Name + ".pex", x.Data, true)).ToArray()));
        return Run(game.Context());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_stage_fragment_that_casts_the_quest_to_a_script_it_does_not_carry_is_a_look(bool loose)
    {
        using var game = new Game();
        var look = One(CastRun(game, "SFM:Other", loose), TriageLevel.Look, "trcast.esm", "1 error in its quest-fragment-cast check");
        Assert.Contains("casts the quest to SFM:Other (stage 10), but the quest carries SFM:Carried", look.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_stage_fragment_that_casts_the_quest_to_a_parent_in_the_games_archives_is_fine(bool loose)
    {
        using var game = new Game();
        Assert.DoesNotContain(CastRun(game, "SFM:Base", loose), x => x.Text.Contains("quest-fragment-cast"));
    }

    /// <summary>0.37.0: script-property runs here too, on the mod's own scripts.</summary>
    [Fact]
    public void A_script_property_with_a_value_of_the_wrong_type_is_a_look()
    {
        using var game = new Game();
        game.Mod("TrProp.esm", (m, _) =>
        {
            var item = m.MiscItems.AddNew("TrP_Item");
            var value = new ScriptObjectProperty { Name = "Prop" };
            value.Object.SetTo(m.Globals.AddNew("TrP_Glob").FormKey);
            var script = new ScriptEntry { Name = "SFM:Prop" };
            script.Properties.Add(value);
            item.VirtualMachineAdapter = new VirtualMachineAdapter();
            item.VirtualMachineAdapter.Scripts.Add(script);
        });
        var dir = Path.Combine(game.ModDir, "Scripts", "SFM");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "Prop.pex"), PexBytes.Build([new PObj("SFM:Prop", "MiscObject",
            Props: [new PProp("Prop", "Keyword", AutoVar: "::Prop_var")], States: [("", [new PFn("Run", Code: [PIns.Return(PV.Id("::Prop_var"))])])])]));
        var look = One(Run(game.Context()), TriageLevel.Look, "trprop.esm", "1 error in its script-property check");
        Assert.Contains("Prop is declared Keyword, but the value is ", look.Text);
    }

    [Fact]
    public void A_fragment_script_found_nowhere_is_noted_as_not_checked()
    {
        using var game = new Game();
        var note = One(CastRun(game, "SFM:Base", true, shipFragment: false), TriageLevel.Note, "trcast.esm", "1 note in its quest-fragment-cast check");
        Assert.Contains("SFM:QF_Cast: not in the files triage read or the game's archives", note.Text);
    }

    [Fact]
    public void A_fragment_script_only_in_a_console_archive_is_noted_as_not_checked_with_the_archive()
    {
        using var game = new Game();
        var f = CastRun(game, "SFM:Other", false, archive: "TrCast - Main_xbox.ba2");
        var note = One(f, TriageLevel.Note, "trcast.esm", "in its quest-fragment-cast check");
        Assert.Contains("SFM:QF_Cast: only in trcast - main_xbox.ba2, which the PC game doesn't load", note.Text);
        One(f, TriageLevel.Look, "trcast.esm", "2 attached scripts are in neither the mod");
    }

    /// <summary>0.36.1: a script that only the mod's Xbox archive holds was taken as there, so triage had nothing to look
    /// at, though the PC game can't find it.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("archive")]
    [InlineData("loose")]
    public void An_attached_script_only_in_a_console_archive_is_missing_on_pc(string? alsoOnPc)
    {
        using var game = new Game();
        game.Mod("TrCon.esm", (m, _) =>
            m.Activators.AddNew("TrC_Act").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { new ScriptEntry { Name = "TrTest:Con" } } });
        var ba2 = TriageFilesTests.Gnrl(("scripts/TrTest/Con.pex", 10, false));
        File.WriteAllBytes(Path.Combine(game.ModDir, "TrCon - Main_xbox.ba2"), ba2);
        if (alsoOnPc == "archive") File.WriteAllBytes(Path.Combine(game.ModDir, "TrCon - Main.ba2"), ba2);
        if (alsoOnPc == "loose")
        {
            Directory.CreateDirectory(Path.Combine(game.ModDir, "Scripts", "TrTest"));
            File.WriteAllText(Path.Combine(game.ModDir, "Scripts", "TrTest", "Con.pex"), "x");
        }
        var f = Run(game.Context());
        if (alsoOnPc != null)
        {
            Assert.DoesNotContain(f, x => x.Text.Contains("in neither the mod") || x.Text.Contains("which the PC game doesn't load"));
            One(f, TriageLevel.Note, "trcon.esm", "its records attach 1 different script (1 uses); each is in the mod or the game's archives");
            return;
        }
        var look = One(f, TriageLevel.Look, "trcon.esm", "1 attached script is in neither the mod (loose or in its PC archives) nor the game's archives, so it doesn't run");
        Assert.Contains("TrTest:Con (only in trcon - main_xbox.ba2, which the PC game doesn't load; used by ", look.Text);
    }

    /// <summary>0.36.1 code review: the archive's name was cut at its first " - ", so the archive of a plugin whose own name
    /// holds one was left out and its script was "in neither the mod".</summary>
    [Theory]
    [InlineData("TrDash - Patch - Main.ba2", true)]
    [InlineData("TrDash - Main.ba2", false)]    // another plugin's archive, which TrDash - Patch.esm doesn't load
    public void An_archive_of_a_plugin_whose_name_holds_a_dash_counts(string archive, bool found)
    {
        using var game = new Game();
        game.Mod("TrDash - Patch.esm", (m, _) =>
            m.Activators.AddNew("TrD_Act").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { new ScriptEntry { Name = "TrTest:Dash" } } });
        File.WriteAllBytes(Path.Combine(game.ModDir, archive), TriageFilesTests.Gnrl(("scripts/TrTest/Dash.pex", 10, false)));
        var f = Run(game.Context());
        if (found) One(f, TriageLevel.Note, "trdash - patch.esm", "its records attach 1 different script (1 uses); each is in the mod or the game's archives");
        else One(f, TriageLevel.Look, "trdash - patch.esm", "1 attached script is in neither the mod");
    }

    [Fact]
    public void A_missing_script_keeps_its_full_look_and_names_skipped_links()
    {
        // settled design of 0.9.1 (NOTES-triage.md): a skipped link never softens the missing-script LOOK (that could
        // hide a broken script); the LOOK keeps its wording and adds how many links were skipped
        using var game = new Game();
        game.Mod("TrLink.esm", (m, _) =>
            m.Activators.AddNew("TrL_Act").VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { new ScriptEntry { Name = "TrTest:InLink" } } });
        var c = game.Context();
        c.Skipped.Add(("trlink - main.ba2", TriageCommand.LinkWhy));
        c.Skipped.Add(("elsewhere\\x.pex", TriageCommand.LinkReachedWhy));   // reached through a link: not a link itself
        var look = One(Run(c), TriageLevel.Look, "trlink.esm", "1 attached script is in neither the mod (loose or in its archives) nor the game's archives, so it doesn't run");
        Assert.Contains("TrTest:InLink", look.Text);
        Assert.EndsWith(" (triage skipped 1 linked item, which may hold it; see Files)", look.Text);
    }

    [Fact]
    public void A_bare_plugins_scripts_loose_beside_it_are_found_not_missing()
    {
        // 0.31.0 (check 15): triage on a bare plugin reads only the plugin and its archives, so a script loose in the
        // Scripts folder beside it was called missing though the game runs it from there. It is now looked up there
        // (by name, never read) and named in a NOTE; a script found nowhere keeps its LOOK.
        using var game = new Game();
        var plugin = game.Mod("TrBare.esm", (m, _) =>
            m.Activators.AddNew("TrB_Act").VirtualMachineAdapter = new VirtualMachineAdapter
            {
                Scripts = { new ScriptEntry { Name = "TrTest:Beside" }, new ScriptEntry { Name = "TrTest:Deep:Frag" }, new ScriptEntry { Name = "TrTest:Gone" } },
            });
        Directory.CreateDirectory(Path.Combine(game.ModDir, "scripts", "TrTest", "Deep"));   // any case, as the game reads it
        File.WriteAllText(Path.Combine(game.ModDir, "scripts", "TrTest", "Beside.pex"), "x");
        File.WriteAllText(Path.Combine(game.ModDir, "scripts", "TrTest", "Deep", "Frag.pex"), "x");
        var c = game.Context(plugin: plugin);
        Assert.DoesNotContain(c.Files, x => x.EndsWith(".pex", StringComparison.Ordinal));   // still not read as the mod's files
        var f = Run(c);
        var miss = One(f, TriageLevel.Look, "trbare.esm", "1 attached script is in neither the mod");
        Assert.Contains("TrTest:Gone", miss.Text);
        Assert.DoesNotContain("TrTest:Beside", miss.Text);
        var note = One(f, TriageLevel.Note, "trbare.esm", "2 attached scripts aren't in the plugin's archives or the game's, but are loose in the Scripts folder beside it");
        Assert.Contains("give triage the mod's folder or download", note.Text);
    }

    [Fact]
    public void A_mod_with_an_itm_a_deleted_record_an_undone_change_and_a_missing_script()
    {
        using var game = new Game();
        game.Mod("TrMod.esm", (m, open) =>
        {
            var s = open("Starfield.esm");
            m.MiscItems.GetOrAddAsOverride(s.MiscItems.First()).Weight = 2;          // built on Starfield.esm: SFBGS003's value 10 is undone
            m.Keywords.GetOrAddAsOverride(s.Keywords.First(k => k.EditorID == "S_KeepKw"));   // unchanged: an ITM
            m.Keywords.GetOrAddAsOverride(s.Keywords.First(k => k.EditorID == "S_GoneKw")).IsDeleted = true;
            m.Activators.AddNew("Tr_Act").VirtualMachineAdapter = new VirtualMachineAdapter
            {
                Scripts =
                {
                    new ScriptEntry { Name = "TrTest:Missing" }, new ScriptEntry { Name = "TrTest:Found" }, new ScriptEntry { Name = "TrTest:Loose" },
                },
            };
        });
        Directory.CreateDirectory(Path.Combine(game.ModDir, "Scripts", "TrTest"));
        File.WriteAllText(Path.Combine(game.ModDir, "Scripts", "TrTest", "Loose.pex"), "x");
        var c = game.Context();
        var f = Run(c);

        One(f, TriageLevel.Note, "trmod.esm", "light master");
        One(f, TriageLevel.Look, "trmod.esm", "identical to the master version (ITM)");
        Assert.Contains(Table(c, "Identical to master (ITM)").Rows, r => r[1].Contains("S_KeepKw"));
        var del = One(f, TriageLevel.Look, "trmod.esm", "deletes 1 record of Starfield.esm");
        Assert.Contains("KYWD", del.Text);
        var undone = One(f, TriageLevel.Look, "trmod.esm", "undoes SFBGS003.esm");
        Assert.Contains("Value", undone.Text);
        Assert.Contains(Table(c, "Official changes undone").Rows, r => r[2] == "SFBGS003.esm" && r[3] == "Value" && r[4] == "10" && r[5] == "5");
        var miss = One(f, TriageLevel.Look, "trmod.esm", "1 attached script is in neither the mod");
        Assert.Contains("TrTest:Missing", miss.Text);
        Assert.Equal("scripts\\trtest\\missing.pex", Assert.Single(Table(c, "Attached scripts not found").Rows)[2]);
        // the mod's field changes to official records: the weight (and not the unchanged keyword)
        Assert.Contains(Table(c, "Changes to official records").Rows, r => r[1].Contains("S_Misc") && r[3] == "Weight" && r[4] == "1" && r[5] == "2");
        One(f, TriageLevel.Note, "trmod.esm", "changes 1 field in 1 official record");
        // tables by type and origin
        Assert.Contains(Table(c, "Records by type").Rows, r => r[1] == "KYWD" && r[3] == "2" && r[4] == "1");
        Assert.Contains(Table(c, "Overrides by origin").Rows, r => r[1] == "Starfield.esm" && r[2] == "MISC" && r[3] == "1");
        Assert.Contains(Table(c, "Deleted records of other plugins").Rows, r => r[1] == "KYWD" && r[3] == "Starfield.esm");
        // nothing pretends to be a verdict
        Assert.All(f, x => Assert.DoesNotMatch("(?i)malicious|unsafe|\\bbad\\b", x.Text));
    }

    [Fact]
    public void Temporary_references_left_out_of_onam_are_a_look()
    {
        using var game = new Game(dlc: false);
        game.Mod("TrOnam.esm", (m, open) => PlacedOverride(m, open("Starfield.esm")), NoOnam);
        var c = game.Context();
        var f = Run(c);
        One(f, TriageLevel.Look, "tronam.esm", "temporary reference of full masters that its ONAM list doesn't name");
        var row = Assert.Single(Table(c, "Temporary references missing from ONAM").Rows);
        Assert.Equal(("REFR", "Starfield.esm"), (row[1], row[3]));
    }

    [Fact]
    public void Onam_written_like_the_creation_kit_is_only_a_note()
    {
        using var game = new Game(dlc: false);
        game.Mod("TrOnamOk.esm", (m, open) => PlacedOverride(m, open("Starfield.esm")));   // BuildKit's default: ONAM filled
        var f = Run(game.Context());
        One(f, TriageLevel.Note, "tronamok.esm", "all listed in its ONAM field");
        None(f, TriageLevel.Look, "ONAM");
    }

    /// <summary>0.35.0 (fix 12): a light plugin with two full masters and one light master whose own record is written
    /// at full index 03 (the count of all its masters, one past its two full masters, as a real plugin had it). Triage
    /// left such a record out of both counts ("1 records: 0 new, 0 overrides") while check and summary count it as new.</summary>
    [Fact]
    public void A_record_past_the_full_master_list_counts_as_new_like_summary_counts_it()
    {
        using var game = new Game(dlc: false);
        game.Mod("TrFull.esm", (m, open) => m.Keywords.AddNew("TrFull_Kw"), style: PluginStyle.Full);
        game.Mod("TrLight.esm", (m, open) => m.Keywords.AddNew("TrLight_Kw"));
        var path = game.Mod("TrPast.esm", (m, open) =>
        {
            m.Keywords.AddNew("TrPast_Kw");
            var list = m.FormLists.AddNew("TrPast_List");
            foreach (var n in new[] { "Starfield.esm", "TrFull.esm", "TrLight.esm" })
                list.Items.Add(open(n).Keywords.First().FormKey.ToLink<IStarfieldMajorRecordGetter>());
        });
        var b = File.ReadAllBytes(path);
        var head = RawHeader.Read(path)!;
        Assert.Equal(3, head.Masters.Count);
        var kw = Bytes.Items(b).Single(i => i.Sig == "KYWD");
        var stored = 0x03000000u | (Bytes.U32(b, kw.Off + 12) & 0xFFF);
        Bytes.SetU32(b, kw.Off + 12, stored);
        File.WriteAllBytes(path, b);

        var f = Run(game.Context());
        One(f, TriageLevel.Note, "trpast.esm", "2 records: 2 new, 0 overrides of other plugins' records");
    }

    [Fact]
    public void A_missing_master_is_a_look_and_the_rest_is_still_reported()
    {
        using var game = new Game(dlc: false);
        var other = game.Sub("Other");
        game.Mod("TrDep.esm", (m, open) => m.Keywords.AddNew("Dep_Kw"), dir: other, style: PluginStyle.Full);   // a missing master is taken as full
        File.Copy(Path.Combine(other, "TrDep.esm"), Path.Combine(game.ModDir, "TrDep.esm"));   // there while building only
        game.Mod("TrNeeds.esm", (m, open) => m.Keywords.GetOrAddAsOverride(open("TrDep.esm").Keywords.First()));
        File.Delete(Path.Combine(game.ModDir, "TrDep.esm"));
        var c = game.Context();
        var f = Run(c);
        One(f, TriageLevel.Look, "trneeds.esm", "needs the master TrDep.esm, which is neither in the mod nor in the game's Data folder");
        One(f, TriageLevel.Note, "trneeds.esm", "1 overrides of other plugins' records");
        Assert.Contains(Table(c, "Plugin headers").Rows, r => r[0] == "TrNeeds.esm" && r[2].Contains("TrDep.esm"));
    }

    [Fact]
    public void A_master_that_cant_be_read_is_named_not_blamed_on_the_mod()
    {
        // 0.8.0 code review: a master in Data that can't be read (a lost read grant) made the mod's own plugin look damaged
        using var game = new Game(dlc: false);
        game.Mod("TrDep.esm", (m, open) => m.Keywords.AddNew("Dep_Kw"), dir: game.Data, style: PluginStyle.Full);
        game.Mod("TrNeeds.esm", (m, open) => m.Keywords.GetOrAddAsOverride(open("TrDep.esm").Keywords.First()));
        var c = game.Context();
        List<TriageFinding> f;
        using (new FileStream(Path.Combine(game.Data, "TrDep.esm"), FileMode.Open, FileAccess.Read, FileShare.None))   // locked: can't be opened
            f = Run(c);
        Assert.Contains("check that file's permissions", One(f, TriageLevel.Look, "trneeds.esm", "its master TrDep.esm is there but can't be read").Text);
        None(f, TriageLevel.Look, "can't be read to the end");
        None(f, TriageLevel.Look, "isn't a plugin the game can read");

        // a damaged master gets the other fix (second code review)
        var dep = Path.Combine(game.Data, "TrDep.esm");
        var bytes = File.ReadAllBytes(dep);
        File.WriteAllBytes(dep, bytes[..30]);   // the TES4 header cut short
        var c2 = game.Context();
        var f2 = Run(c2);
        // 30 bytes: its header still reads, so the plugin check and the comparison name it as unloadable
        Assert.True(f2.Any(x => x.File == "trneeds.esm" && x.Text.Contains("TrDep.esm is unloadable")), List(f2));
        None(f2, TriageLevel.Look, "can't be read to the end");
        None(f2, TriageLevel.Look, "isn't a plugin the game can read");

        // shorter than a plugin header: damaged too, never "missing" (third code review)
        File.WriteAllBytes(dep, bytes[..10]);
        var f3 = Run(game.Context());
        var damaged = One(f3, TriageLevel.Look, "trneeds.esm", "its master TrDep.esm is there but can't be read").Text;
        Assert.Contains("looks damaged or cut short", damaged);
        Assert.Contains("install it again", damaged);
        Assert.DoesNotContain("permissions", damaged);
        None(f3, TriageLevel.Look, "neither in the mod nor");
    }

    [Fact]
    public void A_requirement_installed_in_data_is_named_and_compared()
    {
        using var game = new Game(dlc: false);
        game.Mod("TrReq.esm", (m, open) => m.Keywords.AddNew("Req_Kw"), dir: game.Data);   // another mod the player has
        game.Mod("TrUser.esm", (m, open) => m.Keywords.GetOrAddAsOverride(open("TrReq.esm").Keywords.First()));
        var f = Run(game.Context());
        One(f, TriageLevel.Note, "truser.esm", "needs TrReq.esm, another mod's plugin");
        One(f, TriageLevel.Look, "truser.esm", "identical to the master version (ITM)");   // compared with TrReq's copy
        None(f, TriageLevel.Look, "needs the master");
    }

    [Fact]
    public void Text_that_isnt_utf8_is_noted()
    {
        using var game = new Game(dlc: false);
        var path = game.Mod("TrText.esm", (m, open) => m.Keywords.AddNew("TrEncX_e"));
        var bytes = File.ReadAllBytes(path);
        var at = bytes.AsSpan().IndexOf("TrEncX_e"u8);
        Assert.True(at > 0);
        bytes[at + 7] = 0xE9;   // a Windows-1252 e-acute: not valid UTF-8 on its own
        File.WriteAllBytes(path, bytes);
        var c = game.Context();
        var f = Run(c);
        One(f, TriageLevel.Note, "trtext.esm", "1 text field isn't valid UTF-8");
        Assert.Equal("EDID", Assert.Single(Table(c, "Text that isn't valid UTF-8").Rows)[2]);
    }

    [Fact]
    public void Without_the_game_the_plugin_alone_is_still_reported()
    {
        using var game = new Game(dlc: false);
        game.Mod("TrAlone.esm", (m, open) => { m.Keywords.AddNew("Alone_Kw"); m.Keywords.GetOrAddAsOverride(open("Starfield.esm").Keywords.First()); });
        var empty = game.Sub("NoGame");
        var c = game.Context(empty);
        var f = Run(c);
        Assert.Single(f, x => x.File == "" && x.Text.StartsWith("no game found"));
        One(f, TriageLevel.Note, "tralone.esm", "1 new, 1 overrides");
        None(f, TriageLevel.Look, "Starfield.esm");   // an official master isn't called missing without the game
        None(f, TriageLevel.Look, "ITM");
    }

    [Fact]
    public void A_file_that_isnt_a_plugin_is_a_look_not_a_stop()
    {
        using var game = new Game(dlc: false);
        File.WriteAllText(Path.Combine(game.ModDir, "Fake.esm"), "x");
        var f = Run(game.Context());
        One(f, TriageLevel.Look, "fake.esm", "isn't a plugin the game can read");
    }

    [Fact]
    public void A_mod_without_plugins_says_so()
    {
        using var game = new Game(dlc: false);
        File.WriteAllText(Path.Combine(game.ModDir, "readme.txt"), "x");
        var f = Run(game.Context());
        Assert.Equal("the mod has no plugins (.esm, .esp or .esl), so there are no records to check", Assert.Single(f).Text);
    }

    [Fact]
    public void Light_formids_past_the_range_are_a_look()
    {
        using var game = new Game(dlc: false);
        var path = game.Mod("TrLight.esm", (m, open) => m.Keywords.AddNew("L_Kw"));
        var bytes = File.ReadAllBytes(path);
        var rec = bytes.AsSpan().LastIndexOf("KYWD"u8);   // the record (the group's label comes before it)
        Assert.Equal(0xFE000800u, BitConverter.ToUInt32(bytes, rec + 12));   // light style: FE, light master index 0 = itself
        BitConverter.GetBytes(0x00001234u).CopyTo(bytes, rec + 12);         // full style (index 0 = itself: no masters), own ID 1234: past FFF
        File.WriteAllBytes(path, bytes);
        var f = Run(game.Context());
        One(f, TriageLevel.Look, "trlight.esm", "past the end of the light range");
    }

    // ---- ConflictAnalyzer's `only` set ----

    [Fact]
    public void Analyzer_only_limits_the_records_and_lists_their_changes()
    {
        using var game = new Game(dlc: false);
        game.Mod("TrA.esm", (m, open) => m.MiscItems.GetOrAddAsOverride(open("Starfield.esm").MiscItems.First()).Value = 7, dir: game.Data);
        game.Mod("TrB.esm", (m, open) => m.Keywords.GetOrAddAsOverride(open("Starfield.esm").Keywords.First()).EditorID = "S_KeepKwRenamed", dir: game.Data);
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*TrA.esm", "*TrB.esm"]);
        var lo = LoadOrderSetup.Build(game.Data, txt);
        try
        {
            var all = Analyzer.Run(lo.Plugins);
            Assert.Equal(2, all.RecordsOverriddenByMods);
            Assert.Empty(all.Changes);   // without `only`: as before, no changes listed
            var a = Analyzer.Run(lo.Plugins, new HashSet<string> { "tra.esm" });
            Assert.Equal(1, a.RecordsOverriddenByMods);
            var ch = Assert.Single(a.Changes);
            Assert.Equal(("TrA.esm", "Value", "Starfield.esm", "5", "7"), (ch.Plugin, ch.Field, ch.Base, ch.BaseValue, ch.NewValue));
            // onlyRecords: of those plugins' overrides, only these records
            var none = Analyzer.Run(lo.Plugins, new HashSet<string> { "TrA.esm", "TrB.esm" }, new HashSet<FormKey> { ch.FormKey });
            Assert.Equal(1, none.RecordsOverriddenByMods);
            Assert.Equal("TrA.esm", Assert.Single(none.Changes).Plugin);
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    // ---- records in cells, compared raw ----

    [Fact]
    public void A_mod_that_changes_only_placed_objects_is_not_pointed_to_an_empty_field_by_field_table()
    {
        // 0.17.0 code review round 4: the NOTE said each difference was in the field-by-field table, which has no rows
        // for records compared raw
        using var game = new Game(dlc: false);
        game.Mod("TrRaw.esm", (m, open) => PlacedOverride(m, open("Starfield.esm")));
        var c = game.Context();
        var f = Run(c);
        var note = One(f, TriageLevel.Note, "trraw.esm", "changes 1 field in 1 official record");
        Assert.Contains("compared raw, so the field-by-field table has no rows for them", note.Text);
        Assert.DoesNotContain("each difference inside it", note.Text);
        Assert.Empty(Table(c, "Changes to official records, field by field").Rows);
    }

    [Fact]
    public void An_official_change_to_a_placed_reference_the_mod_undoes_is_found_raw()
    {
        using var game = new Game(dlc: false);
        // an official update scales the placed object; the mod, built on Starfield.esm only, moves its radius instead
        var d = Plugin.New("SFBGS003.esm", PluginStyle.Full, "test", "made-up official update");
        using (var g = new GameData(game.Data))
        {
            var s = g.Open("Starfield.esm");
            var baseCell = s.Cells.Records.First().SubBlocks.First().Cells.First();
            var cell = (Cell)baseCell.DeepCopy();
            cell.Temporary.Clear(); cell.Persistent.Clear(); cell.NavigationMeshes.Clear();
            var r = (PlacedObject)baseCell.Temporary.First().DeepCopy();
            r.Scale = 2;
            cell.Temporary.Add(r);
            d.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
            PluginWriter.Write(d, game.Data, g, NoGap);
        }
        game.Mod("TrCell.esm", (m, open) => PlacedOverride(m, open("Starfield.esm")));
        var c = game.Context();
        var f = Run(c);
        var look = One(f, TriageLevel.Look, "trcell.esm", "undoes SFBGS003.esm");
        Assert.Contains("XSCL", look.Text);
        Assert.Contains(Table(c, "Official changes undone").Rows, r => r[2] == "SFBGS003.esm" && r[3] == "XSCL (scale)" && r[5] == "(none)");
        Assert.Contains(Table(c, "Changes to official records").Rows, r => r[0] == "TrCell.esm" && r[1].Contains("REFR") && r[3].StartsWith("XRDS"));
    }

    // ---- 0.29.0 (PMTW6 plan step 7b): an official partial form with a repeated field ----

    static TriagePlugins.RawVersion V(string plugin, bool official, bool partial, params (string Type, int Hash)[] fields) =>
        new(plugin, official, false, partial, "S_World", fields.Select(f => (f.Type, f.Hash, 4)).ToList());

    [Fact]
    public void A_partial_official_copy_holding_one_of_two_repeated_fields_is_laid_over_the_base_0290()
    {
        // a worldspace with two BNAM fields (one inside a component, one its own); the official update keeps both, the
        // official add-on's partial copy holds only the first (unchanged); the mod keeps both: nothing is undone
        var masters = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Starfield.esm", "SFBGS003.esm" };
        var vs = new List<TriagePlugins.RawVersion>
        {
            V("Starfield.esm", true, false, ("EDID", 1), ("BNAM", 10), ("FULL", 2), ("BNAM", 20)),
            V("SFBGS003.esm", true, false, ("EDID", 1), ("BNAM", 10), ("FULL", 2), ("BNAM", 20)),
            V("SFBGS050.esm", true, true, ("EDID", 1), ("BNAM", 10)),
            V("TrWorld.esm", false, false, ("EDID", 1), ("BNAM", 10), ("FULL", 3), ("BNAM", 20)),
        };
        Assert.Empty(TriagePlugins.UndoneIn(vs, 3, 1, "WRLD", masters));
        // the partial copy changes the first BNAM: the mod, which keeps the old one, undoes it (once, on BNAM)
        vs[2] = V("SFBGS050.esm", true, true, ("EDID", 1), ("BNAM", 11));
        var hit = Assert.Single(TriagePlugins.UndoneIn(vs, 3, 1, "WRLD", masters));
        Assert.Equal(("SFBGS050.esm", "BNAM"), (hit.Official.Plugin, hit.Type));
        // laid over the base: the first BNAM from the partial copy, the second and every other field from the base
        var layered = TriagePlugins.Layered(vs[1], vs[2]);
        Assert.Equal(new[] { ("EDID", 1), ("BNAM", 11), ("FULL", 2), ("BNAM", 20) }, layered.Fields.Select(f => (f.Type, f.Hash)));
        Assert.False(layered.Partial);
    }
}
