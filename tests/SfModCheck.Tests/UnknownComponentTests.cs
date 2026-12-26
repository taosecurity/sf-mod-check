// 0.38.0: a component (BFCB ... BFCE) Mutagen has no class for stopped its read of the whole record ("Requested value ...
// was not found"): check and find left the record out, release failed the zip with script-missing, and a plugin with such
// a plugin as its master couldn't be checked. ReadRepair now leaves only the component out of the read and names it.
// Every plugin is made up: a ship record (GBFM) with a keyword component, and the unknown component put in after it.
using System.IO.Compression;
using System.Text;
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

public class UnknownComponentTests
{
    const string Mark = "BGSCustomShipForm", Other = "BejMadeUp_Component";
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Data\Starfield.esm (made up): keyword S_A. Data\Ships.esm: keyword M_Kw, ship M_Ship (keyword component
    /// naming M_Kw) and form list M_List naming M_Ship and S_A. editable adds a message M_Msg and a list entry whose record
    /// doesn't exist.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data, Ships, Plain;
        public readonly FormKey Ship;

        public Game(string? script = null, bool brokenLink = false, bool editable = false, PluginStyle style = PluginStyle.Full)
        {
            Data = Sub("Data");
            var s = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
            s.Keywords.AddNew("S_A");
            using (var g = new GameData(Data)) PluginWriter.Write(s, Data, g, NoGap);
            using (var g = new GameData(Data))
            {
                var m = Plugin.New("Ships.esm", style, "test", "made-up mod");
                var kw = m.Keywords.AddNew("M_Kw");
                var ship = m.GenericBaseForms.AddNew("M_Ship");
                ship.Components.Add(new FullNameComponent { Name = "Made-up ship" });
                ship.Components.Add(new KeywordFormComponent { Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { brokenLink ? new FormKey(m.ModKey, 0xFF0).ToLink<IKeywordGetter>() : kw.ToLink<IKeywordGetter>() } });
                if (script != null) ship.VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = [new ScriptEntry { Name = script }] };
                Ship = ship.FormKey;
                var list = m.FormLists.AddNew("M_List");
                list.Items.Add(ship.ToLink<IStarfieldMajorRecordGetter>());
                list.Items.Add(g.Open("Starfield.esm").Keywords.First().ToLink<IStarfieldMajorRecordGetter>());
                if (editable)
                {
                    m.Messages.AddNew("M_Msg").Description = "Old text";
                    list.Items.Add(new FormKey(m.ModKey, 0xFF0).ToLink<IStarfieldMajorRecordGetter>());
                }
                PluginWriter.Write(m, Data, g, NoGap);
            }
            Ships = Path.Combine(Data, "Ships.esm");
            Plain = Path.Combine(Sub("plain"), "Ships.esm");
            File.Copy(Ships, Plain);
        }

        /// <summary>Data\{name}: a mod with an override of M_Ship, changed. Write it before Ships.esm gets a component.</summary>
        /// <param name="masters">its master list, when it isn't only what the ship needs</param>
        public string Override(string name, Action<GenericBaseForm>? change = null, params string[] masters)
        {
            using var g = new GameData(Data);
            var m = Plugin.New(name, PluginStyle.Full, "test", "made-up override");
            var ship = m.GenericBaseForms.GetOrAddAsOverride(g.Open("Ships.esm").GenericBaseForms.Single());
            change?.Invoke(ship);
            foreach (var x in masters) g.Open(x);
            PluginWriter.Write(m, Data, g, masters.Length == 0 ? NoGap
                : new WriteOptions { GapCheck = false, FixEffects = false, Masters = [.. masters.Select(x => ModKey.FromFileName(x))] });
            return Path.Combine(Data, name);
        }

        public string PluginsTxt(params string[] names)
        {
            var txt = Path.Combine(Sub("profile"), "Plugins.txt");
            File.WriteAllLines(txt, names.Select(n => "*" + n));
            return txt;
        }
    }

    /// <summary>Puts a component after the last one of every ship record of a plugin file.</summary>
    internal static void Put(string path, string name, bool end = true, bool compress = false, params (string Type, byte[] Data)[] fields)
    {
        var bytes = File.ReadAllBytes(path);
        var head = 24 + (int)Bytes.U32(bytes, 4);
        File.WriteAllBytes(path, PluginEdit.Rewrite(bytes, bytes[..head], (rec, _) => rec.Sig != "GBFM" ? null : new PluginEdit.RecordChange(rec.FormId, body =>
        {
            var all = Subrecords.Parse(body, out var problem);
            Assert.Null(problem);
            var at = all.FindLastIndex(f => f.Type == "BFCE") + 1;
            Assert.True(at > 0, "the ship has a component");
            all.InsertRange(at, [("BFCB", [.. Encoding.ASCII.GetBytes(name), 0]), .. fields]);
            if (end) all.Insert(at + 1 + fields.Length, ("BFCE", []));
            return PluginEdit.PackFields(all);
        }) { Flags = compress ? rec.Flags | Flags.Compressed : rec.Flags }));
    }

    static (string Type, byte[] Data)[] OneField => [("BTST", [1, 2, 3, 4])];

    static List<string> Lines(string s) => s.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

    /// <summary>check's findings (without the tool's own notes about assets) and its RESULT line up to the time.</summary>
    static (int Code, List<string> Findings, string Result) Check(Game g, string plugin)
    {
        var (code, stdout, stderr) = ExeTests.RunSplit("check", plugin, "--data", g.Data, "--no-assets");
        var lines = Lines(stdout);
        var result = lines.SingleOrDefault(l => l.StartsWith("RESULT: ", StringComparison.Ordinal));
        Assert.True(result != null, stdout + stderr);
        return (code, lines.Where(l => l.StartsWith("ERROR ") || l.StartsWith("WARNING ") || l.StartsWith("NOTE ") || l.StartsWith("HINT ")).ToList(), result![..result!.LastIndexOf(';')]);
    }

    // The ship mark: the same result line as without it, every link tested, and one NOTE that names it (no hint: nothing to fix)
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Check_reads_a_marked_ship_as_an_unmarked_one_and_notes_the_mark(bool compressed)
    {
        using var g = new Game();
        var plain = Check(g, g.Ships);
        Assert.Empty(plain.Findings);
        Assert.StartsWith("RESULT: OK, 0 errors, 0 warnings (Ships.esm: 3 records, 3 links", plain.Result);
        Put(g.Ships, Mark, compress: compressed);
        var before = File.ReadAllBytes(g.Ships);
        var marked = Check(g, g.Ships);
        Assert.Equal((plain.Code, plain.Result), (marked.Code, marked.Result));
        var note = Assert.Single(marked.Findings);
        Assert.StartsWith("NOTE [read] 1 record (GBFM ", note);
        Assert.Contains(" M_Ship) has the component BGSCustomShipForm, which Mutagen doesn't know. It is an empty mark", note);
        Assert.Equal(before, File.ReadAllBytes(g.Ships));
    }

    // A fault inside the ship is found in the marked one too (0.37.1 left the record out and said OK)
    [Fact]
    public void Check_finds_a_broken_link_inside_a_marked_ship()
    {
        using var g = new Game(brokenLink: true);
        var plain = Check(g, g.Ships);
        var error = Assert.Single(plain.Findings, f => f.StartsWith("ERROR "));
        Assert.Contains("M_Ship", error);
        Put(g.Ships, Mark);
        var marked = Check(g, g.Ships);
        Assert.Equal(1, marked.Code);
        Assert.Equal(plain.Result, marked.Result);
        Assert.Equal(plain.Findings, marked.Findings.Where(f => !f.StartsWith("NOTE [read]")));
    }

    // Any other unknown component, and the mark when it isn't empty, is a WARNING that names it, its record and its fields
    [Theory]
    [InlineData(Other, true, "the component itself wasn't checked (fields BTST)")]
    [InlineData(Other, false, "the component has no fields")]
    [InlineData(Mark, true, "the component itself wasn't checked (fields BTST)")]
    public void Check_warns_about_any_other_unknown_component_and_reads_the_rest(string name, bool field, string says)
    {
        using var g = new Game();
        Put(g.Ships, name, fields: field ? OneField : []);
        var r = Check(g, g.Ships);
        Assert.Equal(0, r.Code);
        Assert.StartsWith("RESULT: OK, 0 errors, 1 warnings (Ships.esm: 3 records, 3 links", r.Result);
        var w = Assert.Single(r.Findings, f => f.StartsWith("WARNING "));
        Assert.StartsWith("WARNING [read] 1 record (GBFM ", w);
        Assert.Contains($" M_Ship) has the component {name}, which Mutagen doesn't know", w);
        Assert.Contains(says, w);
        Assert.Contains("A component Mutagen doesn't know isn't a fault by itself", Assert.Single(r.Findings, f => f.StartsWith("HINT [read]")));
    }

    // A component with no end mark can't be told from what follows it: the record is left out and named, as before
    [Fact]
    public void Check_leaves_a_record_out_whose_unknown_component_has_no_end()
    {
        using var g = new Game();
        Put(g.Ships, Other, end: false, fields: OneField);
        var r = Check(g, g.Ships);
        Assert.Contains("Mutagen can't read 1 record of this plugin (1 GBFM)", Assert.Single(r.Findings, f => f.StartsWith("WARNING ")));
    }

    // Only the unknown component is left out of the read: the ones around it are all there
    [Fact]
    public void Open_leaves_out_only_the_unknown_components()
    {
        using var g = new Game();
        Put(g.Ships, Other, fields: OneField);
        Put(g.Ships, Mark);
        using var set = DataFolder.MastersFor(g.Data);
        set.Open("Starfield.esm");
        using var mod = ReadRepair.Open(g.Ships, set.ReadParams(), out var warnings, out var skipped);
        Assert.Null(skipped);
        Assert.Contains(Other, Assert.Single(warnings));
        Assert.Contains(Mark, Assert.Single(ReadRepair.UnknownIn(mod)!.Marks()));
        var ship = Assert.Single(mod.GenericBaseForms);
        Assert.Collection(ship.Components, c => Assert.IsAssignableFrom<IFullNameComponentGetter>(c), c => Assert.IsAssignableFrom<IKeywordFormComponentGetter>(c));
    }

    static (int Code, List<string> Lines) Release(Game g)
    {
        var dir = g.Sub("release-" + Guid.NewGuid().ToString("N"));
        var zip = Path.Combine(dir, "Ships-1.0.0.zip");
        var data = g.Sub(Path.Combine("release-game", "Data"));   // the game, without the mod
        File.Copy(Path.Combine(g.Data, "Starfield.esm"), Path.Combine(data, "Starfield.esm"), true);
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) z.CreateEntryFromFile(g.Ships, "Ships.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit("release", zip, "--data", data);
        Assert.Contains("RESULT: ", stdout + stderr);
        return (code, Lines(stdout).Where(l => l.StartsWith("PROBLEM ") || l.StartsWith("REVIEW ") || l.StartsWith("WARNING ") || l.StartsWith("RESULT: ")).ToList());
    }

    // release failed the marked plugin with "its attached scripts could not be checked"; now it says what it says of the plain
    // one, and still names a script that is really missing
    [Theory]
    [InlineData(null)]
    [InlineData("MadeUp:ShipScript")]
    public void Release_says_the_same_of_a_marked_ship(string? script)
    {
        using var g = new Game(script);
        var plain = Release(g);
        if (script == null) Assert.Equal(["RESULT: OK (0 problems, 0 to review, 0 warnings)"], plain.Lines);
        else Assert.Contains(plain.Lines, l => l.StartsWith("PROBLEM  [script-missing]") && l.Contains(script));
        Put(g.Ships, Mark);
        var marked = Release(g);
        Assert.Equal(plain.Lines, marked.Lines);
        Assert.Equal(plain.Code, marked.Code);
    }

    // A master without such a component is opened by GameData, which finds its text also when a file or folder is spelled
    // otherwise (only a case-sensitive disk can have that)
    [UnixFact]
    public void A_masters_text_is_found_in_a_strings_folder_of_another_spelling()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        using (var g = new GameData(data))
        {
            var m = Plugin.New("Loc.esm", PluginStyle.Full, "test", "made-up localized master", localized: true);
            m.MiscItems.AddNew("L_Rock").Name = Localized.Text("Lucky Rock");
            PluginWriter.Write(m, data, g, NoGap);
        }
        Directory.Move(Path.Combine(data, "Strings"), Path.Combine(data, "strings"));
        File.Move(Path.Combine(data, "Loc.esm"), Path.Combine(data, "loc.esm"));
        using var set = DataFolder.MastersFor(data);
        var master = set.Open("Loc.esm");
        Assert.Equal("Loc.esm", master.ModKey.FileName.String);
        Assert.Equal("Lucky Rock", master.MiscItems.Single().Name?.String);
    }

    // A plugin whose master has the mark: an override that leaves the mark out isn't identical, one that keeps it is
    [Fact]
    public void Check_compares_overrides_with_a_marked_master()
    {
        using var g = new Game();
        var keep = g.Override("Keep.esm");
        var drop = g.Override("Drop.esm");
        Assert.Contains(Check(g, drop).Findings, f => f.StartsWith("WARNING [itm]"));
        Put(g.Ships, Mark);
        Put(keep, Mark);
        Assert.DoesNotContain(Check(g, drop).Findings, f => f.Contains("[itm]"));
        Assert.Contains(Check(g, keep).Findings, f => f.StartsWith("WARNING [itm]"));
        Assert.DoesNotContain(Check(g, keep).Findings, f => f.StartsWith("ERROR "));
    }

    [Fact]
    public void Diff_names_the_mark_as_the_only_change()
    {
        using var g = new Game();
        Put(g.Ships, Mark);
        var (code, stdout, stderr) = ExeTests.RunSplit("diff", g.Plain, g.Ships, "--data", g.Data);
        Assert.True(code == 1, stdout + stderr);
        var lines = Lines(stdout);
        Assert.Contains(lines, l => l.EndsWith(" M_Ship: BFCB", StringComparison.Ordinal));
        Assert.Contains("      BFCB: added: BGSCustomShipForm", lines);
        Assert.DoesNotContain("BFCE", stdout);
        Assert.DoesNotContain("not compared", stdout);
    }

    // a change to a component Mutagen knows is shown once, and only the unknown one as a stored field
    [Fact]
    public void Diff_lists_only_the_unknown_component_as_a_stored_field()
    {
        using var g = new Game();
        var drop = g.Override("Drop.esm", s => s.Components.RemoveAt(1));
        var keep = g.Override("Keep.esm");
        Put(keep, Other, fields: OneField);
        var (_, stdout, _) = ExeTests.RunSplit("diff", drop, keep, "--data", g.Data);
        var lines = Lines(stdout);
        Assert.Contains("      BFCB: added: " + Other, lines);
        Assert.Contains("      BTST: added: 01020304", lines);
    }

    // --renamed is from another branch than the components: a link in one names the plugin's record under its new name
    [Fact]
    public void Diff_renamed_compares_an_unknown_component_too()
    {
        using var g = new Game();
        var now = Path.Combine(g.Data, "NewShips.esm");
        void Renamed(params string[] components)
        {
            var bytes = File.ReadAllBytes(g.Plain);
            var at = bytes.AsSpan().IndexOf("Made-up ship"u8);
            "Renamed ship"u8.CopyTo(bytes.AsSpan(at));
            File.WriteAllBytes(now, bytes);
            foreach (var c in components) Put(now, c, fields: c == Mark ? [] : [("BTST", Number(0x01000800))]);
        }
        (int Code, string Text) Diff()
        {
            var (code, stdout, stderr) = ExeTests.RunSplit("diff", g.Ships, now, "--data", g.Data, "--renamed", "--map", "Made-up ship=Renamed ship");
            return (code, stdout.Replace("\r", "") + stderr);
        }
        Put(g.Ships, Other, fields: ("BTST", Number(0x01000800)));   // M_Kw
        Renamed(Other);
        var (code, text) = Diff();
        Assert.True(code == 0, text);
        Assert.Contains("3 records compared: 2 the same, 1 with only expected renames, 0 changed", text);
        Renamed(Other, Mark);
        (code, text) = Diff();
        Assert.True(code == 1, text);
        Assert.Contains("\n    BFCB: added BGSCustomShipForm\n", text);
        Assert.DoesNotContain("BTST", text);
        Assert.DoesNotContain("BFCE", text);
    }

    [Fact]
    public void Find_and_text_read_a_marked_ship()
    {
        using var g = new Game();
        Put(g.Ships, Mark);
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", g.Ships, "--type", "GBFM", "--data", g.Data);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("RESULT: FOUND 1 record", stdout);
        Assert.Contains("Made-up ship", ExeTests.RunSplit("text", g.Ships, "--data", g.Data).Stdout);
    }

    // The component isn't in find's fields or --full's tree, so find names it, with the copies that have it
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void Find_names_the_unknown_component_of_the_record_it_shows(PluginStyle style)
    {
        using var g = new Game(style: style);
        var named = g.Override("Named.esm", s => ((FullNameComponent)s.Components[0]).Name = "Other name");
        g.Override("NoKw.esm", s => s.Components.RemoveAt(1));
        var txt = g.PluginsTxt("Ships.esm", "Named.esm", "NoKw.esm");
        string Find(params string[] more) => ExeTests.RunSplit(["find", "M_Ship", "--data", g.Data, "--plugins", txt, .. more]).Stdout;
        Assert.DoesNotContain("not read", Find("--full"));
        Assert.DoesNotContain("componentsNotRead", Find("--json"));
        Put(g.Ships, Other, fields: OneField);
        Put(named, Other, fields: OneField);
        Assert.Contains($"  not read: the component {Other} in Ships.esm, Named.esm, which Mutagen doesn't know", Lines(Find("--full")));
        using var json = JsonDocument.Parse(Find("--json"));
        var part = Assert.Single(json.RootElement.GetProperty("matches")[0].GetProperty("componentsNotRead").EnumerateArray());
        Assert.Equal(Other, part.GetProperty("component").GetString());
        Assert.Equal(["Ships.esm", "Named.esm"], part.GetProperty("plugins").EnumerateArray().Select(p => p.GetString()));
        Assert.DoesNotContain("not read:", ExeTests.RunSplit("find", "M_Kw", "--data", g.Data, "--plugins", txt).Stdout);
    }

    // find --compare --field Components can't compare such a component, so it doesn't call the lists the same; a mark both copies have is the same
    [Theory]
    [InlineData(Other, false, 2)]
    [InlineData(Other, true, 2)]
    [InlineData(Mark, false, 2)]
    [InlineData(Mark, true, 0)]
    public void Find_compare_names_a_component_it_cant_compare(string component, bool both, int exit)
    {
        using var g = new Game();
        var named = g.Override("Named.esm");
        var txt = g.PluginsTxt("Ships.esm", "Named.esm");
        (int Code, string Out) Compare()
        {
            var (code, stdout, _) = ExeTests.RunSplit("find", "M_Ship", "--compare", "Ships.esm", "--field", "Components", "--data", g.Data, "--plugins", txt);
            return (code, stdout);
        }
        Assert.Equal(0, Compare().Code);
        Put(named, component, fields: component == Mark ? [] : OneField);
        if (both) Put(g.Ships, component, fields: component == Mark ? [] : OneField);
        var (code, text) = Compare();
        Assert.True(code == exit, text);
        Assert.Equal(exit == 2, text.Contains($"the second list: the component {component} in Named.esm isn't compared, because Mutagen doesn't know it"));
        Assert.Equal(exit == 2 && both, text.Contains($"the first list: the component {component} in Ships.esm isn't compared, because Mutagen doesn't know it"));
    }

    // conflict compares the ship as one without the mark; patch can't write the component, so it doesn't build
    // the record, and names the plugin that has it
    [Fact]
    public void Conflict_compares_a_marked_ship_and_patch_refuses_it()
    {
        using var g = new Game();
        var named = g.Override("Named.esm", s => ((FullNameComponent)s.Components[0]).Name = "Other name");
        g.Override("NoKw.esm", s => s.Components.RemoveAt(1));
        var txt = g.PluginsTxt("Ships.esm", "Named.esm", "NoKw.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", g.Data, "--plugins", txt, "--out", Path.Combine(g.Dir, "plain-patch"), "--quiet");
        Assert.True(code == 0 && File.Exists(Path.Combine(g.Dir, "plain-patch", "ConflictPatch.esm")), stdout + stderr);
        Put(g.Ships, Mark);
        Put(named, Mark);

        var outDir = Path.Combine(g.Dir, "conflict");
        (code, stdout, stderr) = ExeTests.RunSplit("conflict", "--data", g.Data, "--plugins", txt, "--out", outDir, "--quiet");
        Assert.True(code == 0 && stdout.Contains("RESULT: OK, 1 lost-change entries"), stdout + stderr);
        Assert.DoesNotContain("not read in full", stdout);   // the mark holds nothing, and the last mod is the one without it

        var patchDir = Path.Combine(g.Dir, "patch");
        (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", g.Data, "--plugins", txt, "--out", patchDir, "--quiet");
        Assert.True(code == 2, stdout + stderr);
        Assert.False(File.Exists(Path.Combine(patchDir, "ConflictPatch.esm")));
        Assert.Contains("fields BFCB, BFCE from Named.esm can't be written", File.ReadAllText(Path.Combine(patchDir, "patch-report.md")));
    }

    // clean reads the plugin itself strictly: the marked ship stays as it is, byte for byte, and the report says so
    [Fact]
    public void Clean_leaves_a_marked_ship_as_it_is()
    {
        using var g = new Game();
        var keep = g.Override("Keep.esm");
        Put(g.Ships, Mark);
        Put(keep, Mark);
        var before = File.ReadAllBytes(keep);
        var (_, stdout, stderr) = ExeTests.RunSplit("clean", keep, "--data", g.Data, "--out", Path.Combine(g.Dir, "cleaned"));
        Assert.Contains("ITMs removed: 0", stdout + stderr);
        Assert.Contains("M_Ship): BFCB: Requested value 'BGSCustomShipForm' was not found", stdout + stderr);
        Assert.Equal(before, File.ReadAllBytes(keep));
    }

    // check finds that the marked override is an ITM, and clean leaves it: that must not fail the proof of what clean did
    // remove. Any other ITM left still fails it (CleanProofTests)
    [Fact]
    public void Clean_removes_the_other_ITMs_of_a_plugin_with_a_marked_ship()
    {
        using var g = new Game();
        string both;
        using (var data = new GameData(g.Data))
        {
            var m = Plugin.New("Both.esm", PluginStyle.Full, "test", "made-up override");
            m.GenericBaseForms.GetOrAddAsOverride(data.Open("Ships.esm").GenericBaseForms.Single());
            m.Keywords.GetOrAddAsOverride(data.Open("Ships.esm").Keywords.Single());
            PluginWriter.Write(m, g.Data, data, NoGap);
            both = Path.Combine(g.Data, "Both.esm");
        }
        Put(g.Ships, Mark);
        Put(both, Mark);
        Assert.Equal(2, Check(g, both).Findings.Count(f => f.StartsWith("WARNING [itm]")));
        var outDir = Path.Combine(g.Dir, "cleaned");
        var (code, stdout, stderr) = ExeTests.RunSplit("clean", both, "--data", g.Data, "--out", outDir);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("ITMs removed: 1 (1 KYWD)", stdout);
        Assert.Contains("1 ITM(s) left (1 among the records clean can't read), 2 in the input", stdout);
        static List<(string Sig, string Bytes)> Records(string path)
        {
            var bytes = File.ReadAllBytes(path);
            return PluginEdit.Layout(bytes).Records.Select(r => (r.Sig, Convert.ToHexString(PluginEdit.Body(bytes, r)))).ToList();
        }
        Assert.Equal(Records(both).Where(r => r.Sig == "GBFM"), Records(Path.Combine(outDir, "Both.esm")));
    }

    static List<(string Type, string Data)> Ship(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return Subrecords.Parse(PluginEdit.Body(bytes, PluginEdit.Layout(bytes).Records.Single(r => r.Sig == "GBFM")), out _).Select(f => (f.Type, Convert.ToHexString(f.Data))).ToList();
    }

    // the table text --export writes for a plugin with a marked ship goes back in, the ship's own name too
    [Fact]
    public void A_marked_ships_name_can_be_exported_and_imported()
    {
        using var g = new Game(editable: true);
        Put(g.Ships, Mark);
        var table = Path.Combine(g.Dir, "texts.tsv");
        var (code, stdout, stderr) = ExeTests.RunSplit("text", g.Ships, "--export", table, "--data", g.Data);
        Assert.True(code == 0 && stdout.Contains("exported 2 texts in 2 records"), stdout + stderr);
        var text = File.ReadAllText(table);
        Assert.Contains("\tMade-up ship\t", text);
        File.WriteAllText(table, text.Replace("\tMade-up ship\t", "\tMade-up ship\tNeues Schiff"));
        var made = Path.Combine(g.Sub("translated"), "Ships.esm");
        (code, stdout, stderr) = ExeTests.RunSplit("edit", g.Ships, "--import-text", table, "--out", made, "--data", g.Data);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(Ship(g.Ships).Select(f => f.Type == "FULL" ? (f.Type, Convert.ToHexString("Neues Schiff\0"u8)) : f), Ship(made));
    }

    // edit writes from the stored bytes, and its diff proof can read the ship now: an unknown component stays byte for byte
    [Theory]
    [InlineData("--rename-editorids", "M_=N_")]
    [InlineData("--set-text", "M_Msg", "--text", "New text")]
    [InlineData("--fix-lists")]
    public void Edit_keeps_an_unknown_component_byte_for_byte(params string[] edit)
    {
        using var g = new Game(editable: true);
        Put(g.Ships, Other, fields: OneField);
        Put(g.Ships, Mark);
        var made = Path.Combine(g.Sub("edited"), "Ships.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit(["edit", g.Ships, .. edit, "--out", made, "--data", g.Data]);
        Assert.True(code == 0, stdout + stderr);
        var before = Ship(g.Ships).Where(f => f.Type != "EDID").ToList();
        Assert.Equal(4, before.Count(f => f.Type == "BFCB"));
        Assert.Equal(before, Ship(made).Where(f => f.Type != "EDID"));
    }

    // ---- code review round 1 of 0.38.0

    // All of a marked ship's text is read, so the lint of it can pass; another component may hold text, so its lint can't
    [Fact]
    public void Lint_passes_a_marked_ship_and_not_one_with_another_unknown_component()
    {
        using var g = new Game();
        (int, string) Lint()
        {
            var (code, stdout, _) = ExeTests.RunSplit("text", g.Ships, "--lint", "--lint-fail", "--data", g.Data);
            return (code, Lines(stdout).Single(l => l.StartsWith("RESULT: ", StringComparison.Ordinal)));
        }
        var plain = Lint();
        Assert.True(plain.Item1 == 0, plain.Item2);
        Put(g.Ships, Mark);
        Assert.Equal(plain, Lint());
        Put(g.Ships, Other, fields: OneField);
        Assert.Equal(2, Lint().Item1);
    }

    static (int Code, string Result, string Report) Conflict(Game g, params string[] names)
    {
        var outDir = Path.Combine(g.Dir, "conflict-" + Guid.NewGuid().ToString("N"));
        var (code, stdout, stderr) = ExeTests.RunSplit("conflict", "--data", g.Data, "--plugins", g.PluginsTxt(names), "--out", outDir, "--quiet");
        Assert.True(File.Exists(Path.Combine(outDir, "report.md")), stdout + stderr);
        return (code, Lines(stdout).Single(l => l.StartsWith("RESULT: ", StringComparison.Ordinal)), File.ReadAllText(Path.Combine(outDir, "report.md")).Replace("\\_", "_"));
    }

    // A later mod without a component that an earlier one added or changed undoes that, which Mutagen's view doesn't show
    [Theory]
    [InlineData(Mark)]
    [InlineData(Other)]
    public void Conflict_says_when_a_later_mod_drops_an_unknown_component(string name)
    {
        using var g = new Game();
        var (first, last) = (g.Override("First.esm"), g.Override("Last.esm"));
        const string Says = "which Mutagen doesn't know, was not compared";
        Put(first, name, fields: name == Other ? OneField : []);
        Assert.Contains($"the component {name}, {Says}", Conflict(g, "Ships.esm", "First.esm", "Last.esm").Report);
        // the last mod has it too: nothing is lost
        Put(last, name, fields: name == Other ? OneField : []);
        Assert.DoesNotContain(Says, Conflict(g, "Ships.esm", "First.esm", "Last.esm").Report);
    }

    // A record left out whole for another reason isn't called read, and is counted once
    [Fact]
    public void A_marked_record_that_is_left_out_is_not_called_read()
    {
        using var g = new Game();
        var mod = g.Override("Bad.esm");
        Put(mod, Mark);
        Put(mod, Other, end: false, fields: OneField);
        var r = Check(g, mod);
        Assert.Contains("Mutagen can't read 1 record of this plugin (1 GBFM)", Assert.Single(r.Findings, f => f.StartsWith("WARNING [read]")));
        Assert.DoesNotContain(r.Findings, f => f.Contains("rest of the record was read"));
        Assert.Contains(", 1 record not read in full", Conflict(g, "Ships.esm", "Bad.esm").Result);
    }

    // README: --redirect stops only when it would change a link in such a record
    [Fact]
    public void Redirect_writes_a_plugin_with_a_marked_ship_when_it_leaves_the_ship_alone()
    {
        using var g = new Game();
        Put(g.Ships, Mark);
        Put(g.Ships, Other, fields: OneField);
        var made = Path.Combine(g.Sub("redirected"), "Ships.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit("edit", g.Ships, "--redirect", "S_A=M_Kw", "--out", made, "--data", g.Data);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(Ship(g.Ships), Ship(made));
        File.Delete(made);
        (code, stdout, stderr) = ExeTests.RunSplit("edit", g.Ships, "--redirect", "M_Kw=S_A", "--out", made, "--data", g.Data);
        Assert.True(code != 0 && !File.Exists(made), stdout + stderr);
    }

    /// <summary>Data\Turned.esm, with its masters in the wrong order (Ships.esm, Starfield.esm) and a ship. Both masters have a keyword 000700.</summary>
    /// <param name="listed">the ship's keyword component links to Starfield.esm's 000700; false: it has only a name</param>
    static string Turned(Game g, bool listed)
    {
        using (var none = new GameData(g.Data))
        {
            var low = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
            low.Keywords.AddNew("S_Low");
            PluginWriter.Write(low, g.Data, none, NoGap);
        }
        Low(Path.Combine(g.Data, "Starfield.esm"), "KYWD", 0x700, _ => null);
        Low(g.Ships, "KYWD", 0x01000700, _ => null);   // the old number names a keyword under the new list too, so check finds nothing wrong
        var path = Path.Combine(g.Data, "Turned.esm");
        using (var data = new GameData(g.Data))
        {
            var m = Plugin.New("Turned.esm", PluginStyle.Full, "test", "made-up mod with its masters in the wrong order");
            var ship = m.GenericBaseForms.AddNew("T_Ship");
            if (listed) ship.Components.Add(new KeywordFormComponent { Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { new FormKey(ModKey.FromFileName("Starfield.esm"), 0x800).ToLink<IKeywordGetter>() } });
            else ship.Components.Add(new FullNameComponent { Name = "Made-up ship" });
            data.Open("Ships.esm");
            PluginWriter.Write(m, g.Data, data, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("Ships.esm"), ModKey.FromFileName("Starfield.esm")] });
        }
        // the writer takes no ID below 000800: the keyword and the ship's link to it get theirs here
        Low(path, "GBFM", null, f => f.Type == "KWDA" ? BitConverter.GetBytes(0x01000700) : null);
        return path;
    }

    /// <summary>Gives every record of a type in a plugin file this FormID (null: it keeps its own), and its fields the bytes that other returns.</summary>
    static void Low(string file, string sig, uint? id, Func<(string Type, byte[] Data), byte[]?> other)
    {
        var bytes = File.ReadAllBytes(file);
        File.WriteAllBytes(file, PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, _) => rec.Sig != sig ? null :
            new PluginEdit.RecordChange(id ?? rec.FormId, body => PluginEdit.PackFields(Subrecords.Parse(body, out string? _).Select(f => (f.Type, other(f) ?? f.Data)).ToList()))));
    }

    // A link to a record below 000800 looks like a count, and only Mutagen's list of the ship's links tells it apart
    [Fact]
    public void Sort_masters_never_leaves_a_low_link_of_a_marked_ship_behind()
    {
        using var g = new Game();
        var path = Turned(g, listed: true);
        var made = Path.Combine(g.Sub("sorted"), "Turned.esm");
        (int, string) Sort() { var (c, o, e) = ExeTests.RunSplit("edit", path, "--sort-masters", "--out", made, "--data", g.Data); return (c, o + e); }
        var (code, text) = Sort();
        Assert.True(code == 0, text);
        Assert.Contains(("KWDA", "00070000"), Ship(made));
        File.Delete(made);
        Put(path, Mark);
        (code, text) = Sort();
        Assert.True(code != 0 && !File.Exists(made), text);
        Assert.Contains("T_Ship", text);
        Assert.Contains("RESULT: REFUSED", text);
    }

    // The component may hold the plugin's only link to a master
    [Fact]
    public void Triage_calls_no_master_unused_when_a_component_wasnt_read()
    {
        using var g = new Game();
        using (var data = new GameData(g.Data))
        {
            var m = Plugin.New("Extra.esm", PluginStyle.Full, "test", "made-up mod with a master it doesn't use");
            data.Open("Ships.esm");
            m.GenericBaseForms.AddNew("E_Ship").Components.Add(new FullNameComponent { Name = "Made-up ship" });
            PluginWriter.Write(m, g.Data, data, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("Starfield.esm"), ModKey.FromFileName("Ships.esm")] });
        }
        using var apart = new Sandbox();   // the mod's own folder, outside the game's
        var mod = Path.Combine(apart.Sub("mod"), "Extra.esm");
        File.Move(Path.Combine(g.Data, "Extra.esm"), mod);
        string Triage()
        {
            var outDir = Path.Combine(apart.Dir, "triage-" + Guid.NewGuid().ToString("N"));
            var (_, stdout, stderr) = ExeTests.RunSplit("triage", Path.GetDirectoryName(mod)!, "--game", g.Dir, "--out", outDir, "--quiet");
            Assert.True(File.Exists(Path.Combine(outDir, "mod-triage.txt")), stdout + stderr);
            return File.ReadAllText(Path.Combine(outDir, "mod-triage.txt"));
        }
        const string Unused = "lists Ships.esm as a master, but none of its records or links uses that file";
        Assert.Contains(Unused, Triage());
        Put(mod, Mark);
        Assert.Contains(Unused, Triage());   // the mark holds nothing
        Put(mod, Other, fields: OneField);
        var text = Triage();
        Assert.DoesNotContain(Unused, text);
        Assert.Contains("unused masters weren't looked for", text);
    }

    // clean lists who uses a record it restores, a marked ship of a master too
    [Fact]
    public void Clean_counts_a_marked_ship_among_the_users_of_a_restored_record()
    {
        using var g = new Game();
        using (var data = new GameData(g.Data))
        {
            var m = Plugin.New("Deletes.esm", PluginStyle.Full, "test", "made-up mod that deletes a keyword");
            m.Keywords.GetOrAddAsOverride(data.Open("Ships.esm").Keywords.Single()).IsDeleted = true;
            PluginWriter.Write(m, g.Data, data, NoGap);
        }
        Put(g.Ships, Mark);
        using var set = DataFolder.MastersFor(g.Data);
        set.Open("Ships.esm");
        var r = Clean.RestoreDeleted(File.ReadAllBytes(Path.Combine(g.Data, "Deletes.esm")), "Deletes.esm", set, true, false);
        Clean.FindUsers(r.Restored, r.Output, "Deletes.esm", set);
        Assert.Contains("M_Ship", Assert.Single(Assert.Single(r.Restored).UsedBy));
    }

    // a master that is there and can't be opened: the message names the file that is missing
    [Fact]
    public void A_missing_master_of_a_master_is_named()
    {
        using var g = new Game();
        g.Override("Child.esm");
        File.Delete(g.Ships);
        using var set = DataFolder.MastersFor(g.Data);
        var e = Assert.ThrowsAny<Exception>(() => set.Open("Child.esm"));
        Assert.Contains("Ships.esm", e.Message);
    }

    // ---- code review round 2 of 0.38.0

    static byte[] Number(uint n) => BitConverter.GetBytes(n);
    const string NotCompared = "which Mutagen doesn't know, was not compared";

    // Each mod is judged against the version its author saw: a mod that takes its master's component out changed it, although
    // the first plugin has none either, and one that only carries its master's component along didn't
    [Fact]
    public void Conflict_judges_an_unknown_component_against_the_mods_own_master()
    {
        using var g = new Game();
        var one = g.Override("One.esm");
        g.Override("Takes.esm", s => ((FullNameComponent)s.Components[0]).Name = "Other name", "Starfield.esm", "Ships.esm", "One.esm");
        var last = g.Override("Last.esm", null, "Starfield.esm", "Ships.esm", "One.esm");
        var carries = g.Override("Carries.esm", s => ((FullNameComponent)s.Components[0]).Name = "Other name", "Starfield.esm", "Ships.esm", "One.esm");
        g.Override("Without.esm");
        foreach (var p in new[] { one, last, carries }) Put(p, Other, fields: OneField);
        var report = Conflict(g, "Ships.esm", "One.esm", "Takes.esm", "Last.esm").Report;
        Assert.Contains($"{NotCompared}, and Last.esm, which loads later, doesn't have it as Takes.esm does", report);
        report = Conflict(g, "Ships.esm", "One.esm", "Carries.esm", "Without.esm").Report;
        Assert.Contains("doesn't have it as One.esm does", report);
        Assert.DoesNotContain("doesn't have it as Carries.esm does", report);
    }

    // The same link has another number under another master list
    [Fact]
    public void Conflict_knows_the_same_link_in_an_unknown_component_of_two_mods()
    {
        using var g = new Game();
        File.Copy(Path.Combine(g.Data, "Starfield.esm"), Path.Combine(g.Data, "More.esm"));
        var first = g.Override("First.esm", null, "Starfield.esm", "More.esm", "Ships.esm");
        var last = g.Override("Last.esm", null, "Starfield.esm", "Ships.esm");
        var other = g.Override("Other.esm", null, "Starfield.esm", "Ships.esm");
        Put(first, Other, fields: ("BTST", Number(0x02000800)));
        Put(last, Other, fields: ("BTST", Number(0x01000800)));
        Put(other, Other, fields: ("BTST", Number(0x01000801)));
        Assert.DoesNotContain(NotCompared, Conflict(g, "Ships.esm", "More.esm", "First.esm", "Last.esm").Report);
        Assert.Contains(NotCompared, Conflict(g, "Ships.esm", "More.esm", "First.esm", "Other.esm").Report);
    }

    // The patch would load after the only mod with the mark and take it out for good
    [Fact]
    public void Patch_refuses_a_ship_when_a_mod_it_takes_nothing_from_has_the_mark()
    {
        using var g = new Game();
        var marks = g.Override("Marks.esm");
        g.Override("Named.esm", s => ((FullNameComponent)s.Components[0]).Name = "Other name");
        g.Override("NoKw.esm", s => s.Components.RemoveAt(1));
        Put(marks, Mark);
        var patchDir = Path.Combine(g.Dir, "patch");
        var (code, stdout, stderr) = ExeTests.RunSplit("patch", "--data", g.Data, "--plugins", g.PluginsTxt("Ships.esm", "Marks.esm", "Named.esm", "NoKw.esm"), "--out", patchDir, "--quiet");
        Assert.True(code == 2, stdout + stderr);
        Assert.False(File.Exists(Path.Combine(patchDir, "ConflictPatch.esm")));
        Assert.Contains("fields BFCB, BFCE from Marks.esm can't be written", File.ReadAllText(Path.Combine(patchDir, "patch-report.md")));
    }

    // The text of a component that isn't read is named as not exported, as that of a record that isn't read
    [Fact]
    public void Export_names_the_text_in_an_unknown_component()
    {
        using var g = new Game();
        Put(g.Ships, Other, fields: ("FULL", "Hidden\0"u8.ToArray()));
        var (code, stdout, stderr) = ExeTests.RunSplit("text", g.Ships, "--export", Path.Combine(g.Dir, "texts.tsv"), "--data", g.Data);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("exported 1 text in 1 record", stdout);
        var line = Assert.Single(Lines(stdout), l => l.StartsWith("WARNING: not exported: ", StringComparison.Ordinal));
        Assert.Contains("M_Ship", line);
        Assert.Contains($"the component {Other}, which Mutagen doesn't know, has 1 text field", line);
        Assert.EndsWith("; WARNING: 1 not exported", Lines(stdout).Single(l => l.StartsWith("RESULT: ", StringComparison.Ordinal)));
    }

    // A condition could be in a component that isn't read, so the answer isn't sure; the mark holds nothing
    [Fact]
    public void Stage_checks_name_an_unknown_component_as_not_checked()
    {
        using var g = new Game();
        using (var data = new GameData(g.Data))
        {
            var m = Plugin.New("Quests.esm", PluginStyle.Full, "test", "made-up mod with a quest and a ship");
            m.Quests.AddNew("Q_Quest").Stages.Add(new QuestStage { Index = 10 });
            m.GenericBaseForms.AddNew("Q_Ship").Components.Add(new FullNameComponent { Name = "Made-up ship" });
            PluginWriter.Write(m, g.Data, data, NoGap);
        }
        var path = Path.Combine(g.Data, "Quests.esm");
        string Find() => ExeTests.RunSplit("find", "Q_Quest", "--stage-checks", "all", "--plugin", path, "--data", g.Data).Stdout;
        Put(path, Mark);
        Assert.Contains("Q_Quest", Find());
        Assert.DoesNotContain("not checked", Find());
        Put(path, Other, fields: OneField);
        var text = Find();
        Assert.Contains("; 1 not checked", Lines(text).Single(l => l.StartsWith("RESULT: ", StringComparison.Ordinal)));
        Assert.Contains($"in Quests.esm, its component {Other} (Mutagen doesn't know it)", text);
    }

    // The component itself holds the link: nothing lists it, so the edit stops, and a number that names no record doesn't stop it
    [Fact]
    public void Sort_masters_never_leaves_a_low_link_in_an_unknown_component_behind()
    {
        using var g = new Game();
        var path = Turned(g, listed: false);
        var plain = File.ReadAllBytes(path);
        var made = Path.Combine(g.Sub("sorted"), "Turned.esm");
        (int, string) Sort() { var (c, o, e) = ExeTests.RunSplit("edit", path, "--sort-masters", "--out", made, "--data", g.Data); return (c, o + e); }
        Put(path, Other, fields: ("BTST", Number(0x01000701)));
        var (code, text) = Sort();
        Assert.True(code == 0, text);
        File.Delete(made);
        File.WriteAllBytes(path, plain);
        Put(path, Other, fields: ("BTST", Number(0x01000700)));
        (code, text) = Sort();
        Assert.True(code != 0 && !File.Exists(made), text);
        Assert.Contains("RESULT: REFUSED", text);
        Assert.Contains("T_Ship", text);
    }

    // Such a record is searched, all but the component, and so the hint can't say that it isn't
    [Theory]
    [InlineData("find")]
    [InlineData("cell")]
    public void The_not_found_hint_says_what_is_not_searched(string command)
    {
        using var g = new Game();
        Put(g.Ships, Other, fields: OneField);
        var (_, stdout, stderr) = ExeTests.RunSplit(command, "M_Nothing", "--plugin", g.Ships, "--data", g.Data);
        Assert.Contains("1 record not read in full (plugins that didn't load, and what Mutagen can't read of a record, are not searched", stdout + stderr);
    }

    // One record with such a component and a field that can't be read is one record
    [Fact]
    public void A_record_with_two_unread_parts_is_counted_once()
    {
        using var s = new Sandbox();
        var path = FullReadTests.Build(s, "FR_Bad");
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, _) => rec.Sig != "LCTN" ? null : new PluginEdit.RecordChange(rec.FormId, body =>
        {
            var all = Subrecords.Parse(body, out string? _);
            if (Encoding.UTF8.GetString(all[0].Data) == "FR_Bad\0") all.InsertRange(1, [("BFCB", [.. Encoding.ASCII.GetBytes(Other), 0]), .. OneField, ("BFCE", [])]);
            return PluginEdit.PackFields(all);
        })));
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm", "*FrMod.esm"]);
        var (code, stdout, stderr) = ExeTests.RunSplit("conflict", "--data", Path.GetDirectoryName(path)!, "--plugins", txt, "--out", Path.Combine(s.Dir, "report"), "--no-assets");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains(", 1 record not read in full (report: ", stdout);
        var report = File.ReadAllText(Path.Combine(s.Dir, "report", "report.md")).Replace("\\_", "_");
        Assert.Contains(Other, report);
        Assert.Contains("PlanetID", report);
    }

    // ---- code review round 3 of 0.38.0

    // A color, a count or a text can hold the number of the record too. Mutagen then says whether it reads it as data, and it has to read
    // the plugin for that
    [Theory]
    [InlineData(Mark, "--redirect", "S_A=C_New")]
    [InlineData(Other, "--redirect", "S_A=C_New")]
    [InlineData(Mark, "--remove", "C_Old")]
    [InlineData(Other, "--remove", "C_Old")]
    public void Edit_tells_a_number_from_a_link_in_a_plugin_with_a_marked_ship(string component, string option, string value)
    {
        using var g = new Game();
        var path = Path.Combine(g.Data, "Color.esm");
        uint old;
        using (var data = new GameData(g.Data))
        {
            var m = Plugin.New("Color.esm", PluginStyle.Full, "test", "made-up mod with a ship and a color");
            old = m.Keywords.AddNew("C_Old").FormKey.ID;
            m.Keywords.AddNew("C_New");
            m.FormLists.AddNew("C_List").Items.Add(data.Open("Starfield.esm").Keywords.First().ToLink<IStarfieldMajorRecordGetter>());
            m.Messages.AddNew("C_Msg").Description = "Text";
            m.GenericBaseForms.AddNew("C_Ship").Components.Add(new FullNameComponent { Name = "Made-up ship" });
            PluginWriter.Write(m, g.Data, data, NoGap);
        }
        Low(path, "KYWD", null, f => f.Type == "CNAM" ? Number(option == "--remove" ? 0x01000000 | old : 0x800) : null);
        Assert.Contains(PluginEdit.Layout(File.ReadAllBytes(path)).Records, r => r.Sig == "KYWD" && Subrecords.Parse(PluginEdit.Body(File.ReadAllBytes(path), r), out _).Any(f => f.Type == "CNAM"));
        var made = Path.Combine(g.Sub("made"), "Color.esm");
        (int, string) Edit() { var (c, o, e) = ExeTests.RunSplit("edit", path, option, value, "--out", made, "--data", g.Data); return (c, o + e); }
        var (code, plain) = Edit();
        Assert.True(code == 0, plain);
        File.Delete(made);
        Put(path, component, fields: component == Other ? OneField : []);
        (code, var text) = Edit();
        Assert.True(code == 0, text);
        Assert.Equal(Ship(path), Ship(made));
        Assert.Equal(plain.Contains("WARNING"), text.Contains("WARNING"));
    }

    // A partial form that has the component brings it, as it does a known field
    [Fact]
    public void Conflict_names_an_unknown_component_that_a_partial_form_adds()
    {
        using var g = new Game();
        var first = g.Override("First.esm", s => s.MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag);
        var last = g.Override("Last.esm");
        string Report() => Conflict(g, "Ships.esm", "First.esm", "Last.esm").Report;
        Put(first, Mark);
        Assert.Contains($"{NotCompared}, and Last.esm, which loads later, doesn't have it as First.esm does", Report());
        Put(last, Mark);
        Assert.DoesNotContain(NotCompared, Report());
        // the last one is partial and hasn't it: the earlier one stays
        var end = g.Override("End.esm", s => s.MajorRecordFlagsRaw |= FieldCompare.PartialFormFlag);
        Assert.DoesNotContain(NotCompared, Conflict(g, "Ships.esm", "First.esm", "Last.esm", "End.esm").Report);
    }

    // A link to a record below 000800 in the component is compared as any other link
    [Fact]
    public void Conflict_knows_a_low_link_in_an_unknown_component()
    {
        using var g = new Game();
        var more = Path.Combine(g.Data, "More.esm");
        File.Copy(Path.Combine(g.Data, "Starfield.esm"), more);
        var first = g.Override("First.esm", null, "Starfield.esm", "More.esm", "Ships.esm");
        var last = g.Override("Last.esm", null, "Starfield.esm", "Ships.esm");
        var other = g.Override("Other.esm", null, "Starfield.esm", "More.esm", "Ships.esm");
        Low(more, "KYWD", 0x700, _ => null);
        Low(g.Ships, "KYWD", 0x01000700, _ => null);
        Put(first, Other, fields: ("BTST", Number(0x02000700)));
        Put(last, Other, fields: ("BTST", Number(0x01000700)));    // Ships.esm's
        Put(other, Other, fields: ("BTST", Number(0x01000700)));   // More.esm's
        Assert.DoesNotContain(NotCompared, Conflict(g, "Ships.esm", "More.esm", "First.esm", "Last.esm").Report);
        Assert.Contains(NotCompared, Conflict(g, "Ships.esm", "More.esm", "Other.esm", "Last.esm").Report);
    }

    // README, "Components Mutagen doesn't know": a link in such a record stays with a WARNING when --redirect changes others
    [Fact]
    public void Redirect_names_the_link_in_a_marked_ship_that_stays()
    {
        using var g = new Game();
        using (var data = new GameData(g.Data))
        {
            var m = Plugin.New("Two.esm", PluginStyle.Full, "test", "made-up mod with a ship and a list that use one keyword");
            var kw = m.Keywords.AddNew("T_Kw");
            m.Keywords.AddNew("T_New");
            m.FormLists.AddNew("T_List").Items.Add(kw.ToLink<IStarfieldMajorRecordGetter>());
            m.GenericBaseForms.AddNew("T_Ship").Components.Add(new KeywordFormComponent { Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { kw.ToLink<IKeywordGetter>() } });
            PluginWriter.Write(m, g.Data, data, NoGap);
        }
        var path = Path.Combine(g.Data, "Two.esm");
        Put(path, Mark);
        var made = Path.Combine(g.Sub("redirected"), "Two.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit("edit", path, "--redirect", "T_Kw=T_New", "--out", made, "--data", g.Data);
        Assert.True(File.Exists(made), $"exit {code}\n" + stdout + stderr);
        Assert.Equal(Ship(path), Ship(made));
        Assert.True(code == 0 && Lines(stdout).Any(l => l.Contains("WARNING") && l.Contains("T_Ship")), $"exit {code}\n" + stdout + stderr);
    }

    // README: --persistent and --set-light write such a plugin, and clean keeps a master that nothing uses
    [Theory]
    [InlineData(Mark)]
    [InlineData(Other)]
    public void Edit_and_clean_do_what_the_README_says_with_a_marked_ship(string component)
    {
        using var g = new Game();
        File.Copy(Path.Combine(g.Data, "Starfield.esm"), Path.Combine(g.Data, "More.esm"));
        var path = Path.Combine(g.Data, "Room.esm");
        using (var data = new GameData(g.Data))
        {
            var m = Plugin.New("Room.esm", PluginStyle.Full, "test", "made-up mod with a ship and a room");
            var thing = m.MiscItems.AddNew("R_Thing");
            m.GenericBaseForms.AddNew("R_Ship").Components.Add(new FullNameComponent { Name = "Made-up ship" });
            var r = new PlacedObject(m) { EditorID = "R_Ref", Base = new FormLinkNullable<IPlaceableObjectGetter>(thing.FormKey) };
            m.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = [new Cell(m) { EditorID = "R_Room", Flags = Cell.Flag.IsInteriorCell, Temporary = [r] }] } } });
            foreach (var x in new[] { "Starfield.esm", "More.esm" }) data.Open(x);
            PluginWriter.Write(m, g.Data, data, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("Starfield.esm"), ModKey.FromFileName("More.esm")] });
        }
        var cleaned = Path.Combine(g.Dir, "cleaned");
        (int Code, string Text) Clean() { var (c, o, e) = ExeTests.RunSplit("clean", path, "--data", g.Data, "--out", cleaned); return (c, o + e); }
        List<string> Masters(string file) => PluginEdit.Layout(File.ReadAllBytes(file)).Masters.ToList();
        var plain = Clean();
        Assert.True(plain.Code == 0, plain.Text);
        Assert.DoesNotContain("More.esm", Masters(Path.Combine(cleaned, "Room.esm")));
        Directory.Delete(cleaned, true);
        Put(path, component, fields: component == Other ? OneField : []);
        foreach (var edit in new[] { "--persistent on R_Ref", "--set-light" })
        {
            var made = Path.Combine(g.Sub("made" + edit.Length), "Room.esm");
            var (code, stdout, stderr) = ExeTests.RunSplit(["edit", path, .. edit.Split(' '), "--out", made, "--data", g.Data]);
            Assert.True(code == 0, stdout + stderr);
            Assert.Equal(Ship(path), Ship(made));
        }
        var marked = Clean();
        Assert.True(marked.Code == 0 && marked.Text.Contains("no master is dropped while it is there"), marked.Text);
        Assert.False(File.Exists(Path.Combine(cleaned, "Room.esm")));   // there was nothing else to clean
    }

    // ---- code review round 4 of 0.38.0, and the sweep of every command after it

    /// <summary>Puts a component after the EditorID of the records of a type whose EditorID this is.</summary>
    static void PutIn(string path, string sig, string editorId, string name, params (string Type, byte[] Data)[] fields)
    {
        var bytes = File.ReadAllBytes(path);
        int put = 0;
        File.WriteAllBytes(path, PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, _) =>
        {
            if (rec.Sig != sig) return null;
            var all = Subrecords.Parse(PluginEdit.Body(bytes, rec), out var problem);
            Assert.Null(problem);
            if (all[0].Type != "EDID" || Encoding.ASCII.GetString(all[0].Data).TrimEnd('\0') != editorId) return null;
            put++;
            all.InsertRange(1, [("BFCB", [.. Encoding.ASCII.GetBytes(name), 0]), .. fields, ("BFCE", [])]);
            return new PluginEdit.RecordChange(rec.FormId, _ => PluginEdit.PackFields(all));
        }));
        Assert.Equal(1, put);
    }

    // A link in the component is compared as conflict does: the same number can be two records, and two numbers one, below 000800 too
    [Theory]
    [InlineData(0x01000700u, false)]   // More.esm's 000700
    [InlineData(0x02000700u, true)]    // Ships.esm's, as in the master
    public void Check_knows_a_low_link_in_an_unknown_component(uint link, bool itm)
    {
        using var g = new Game();
        var more = Path.Combine(g.Data, "More.esm");
        File.Copy(Path.Combine(g.Data, "Starfield.esm"), more);
        var mod = g.Override("Mod.esm", null, "Starfield.esm", "More.esm", "Ships.esm");
        Low(more, "KYWD", 0x700, _ => null);
        Low(g.Ships, "KYWD", 0x01000700, _ => null);
        Put(g.Ships, Other, fields: ("BTST", Number(0x01000700)));
        Put(mod, Other, fields: ("BTST", Number(link)));
        Assert.Equal(itm, Check(g, mod).Findings.Any(f => f.StartsWith("WARNING [itm]")));
    }

    // The component has a text of its own: the ship's name can change beside it
    [Fact]
    public void Import_changes_the_name_of_a_ship_whose_unknown_component_has_a_text()
    {
        using var g = new Game();
        Put(g.Ships, Other, fields: ("FULL", "Hidden\0"u8.ToArray()));
        var table = Path.Combine(g.Dir, "texts.tsv");
        var (code, stdout, stderr) = ExeTests.RunSplit("text", g.Ships, "--export", table, "--data", g.Data);
        Assert.True(code == 0, stdout + stderr);
        File.WriteAllText(table, File.ReadAllText(table).Replace("\tMade-up ship\t", "\tMade-up ship\tNeues Schiff"));
        var made = Path.Combine(g.Sub("translated"), "Ships.esm");
        (code, stdout, stderr) = ExeTests.RunSplit("edit", g.Ships, "--import-text", table, "--out", made, "--data", g.Data);
        Assert.True(code == 0, stdout + stderr);
        var old = Convert.ToHexString("Made-up ship\0"u8);
        Assert.Equal(Ship(g.Ships).Select(f => f == ("FULL", old) ? (f.Type, Convert.ToHexString("Neues Schiff\0"u8)) : f), Ship(made));
        // diff shows the name once, and a change in the component's text as its own
        (_, stdout, _) = ExeTests.RunSplit("diff", g.Ships, made, "--data", g.Data);
        Assert.DoesNotContain("FULL", stdout);
    }

    // The component can be in the very records these options read again
    [Theory]
    [InlineData("CELL", "R_Room", "--persistent", "on", "R_Ref")]
    [InlineData("REFR", "R_Ref", "--persistent", "on", "R_Ref")]
    [InlineData("REFR", "R_Other", "--persistent", "on", "R_Ref")]
    [InlineData("FLST", "R_List", "--fix-lists")]
    public void Edit_writes_the_record_that_has_the_unknown_component(string sig, string editorId, params string[] edit)
    {
        using var g = new Game();
        var path = Path.Combine(g.Data, "Room.esm");
        using (var data = new GameData(g.Data))
        {
            var m = Plugin.New("Room.esm", PluginStyle.Full, "test", "made-up mod with a room and a list");
            var thing = m.MiscItems.AddNew("R_Thing");
            var list = m.FormLists.AddNew("R_List");
            list.Items.Add(thing.ToLink<IStarfieldMajorRecordGetter>());
            list.Items.Add(new FormKey(m.ModKey, 0xFF0).ToLink<IStarfieldMajorRecordGetter>());
            PlacedObject Ref(string name) => new(m) { EditorID = name, Base = new FormLinkNullable<IPlaceableObjectGetter>(thing.FormKey) };
            m.Cells.Add(Block(new Cell(m) { EditorID = "R_Room", Flags = Cell.Flag.IsInteriorCell, Temporary = [Ref("R_Ref"), Ref("R_Other")] }));
            PluginWriter.Write(m, g.Data, data, NoGap);
        }
        (int Code, string Text) Edit(string folder) { var (c, o, e) = ExeTests.RunSplit(["edit", path, .. edit, "--out", Path.Combine(g.Sub(folder), "Room.esm"), "--data", g.Data]); return (c, o + e); }
        var plain = Edit("plain");
        Assert.True(plain.Code == 0, plain.Text);
        PutIn(path, sig, editorId, Other, OneField);
        var made = Edit("made");
        Assert.True(made.Code == 0, made.Text);
        List<string> Unknown(string file) => ReadRepair.Scan(file)!.Unknown.Select(u => $"{u.Sig} {u.EditorId} {u.Name} {Convert.ToHexString(u.Data)}").ToList();
        Assert.Equal(Unknown(path), Unknown(Path.Combine(g.Dir, "made", "Room.esm")));
        Assert.Single(Unknown(path));
    }

    static CellBlock Block(Cell cell) => new() { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] } } };

    // README: diff --raw doesn't map the links of such a record, and says so
    [Fact]
    public void Raw_diff_says_that_it_maps_no_links_of_a_marked_ship()
    {
        using var g = new Game();
        Put(g.Ships, Mark);
        var (code, stdout, stderr) = ExeTests.RunSplit("diff", g.Plain, g.Ships, "--raw");
        Assert.True(code == 1, stdout + stderr);
        Assert.Contains("  DIFFERS  GBFM ", stdout);
        Assert.Contains("compared without mapping links", stdout);
    }

    // README: the master's version of a deleted reference has such a component
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clean_writes_nothing_when_a_deleted_references_master_version_has_an_unknown_component(bool component)
    {
        using var g = new Game();
        var room = Path.Combine(g.Data, "Room.esm");
        using (var data = new GameData(g.Data))
        {
            data.Open("Starfield.esm");
            var m = Plugin.New("Room.esm", PluginStyle.Full, "test", "made-up mod with a room");
            var thing = m.MiscItems.AddNew("R_Thing");
            m.Cells.Add(Block(new Cell(m) { EditorID = "R_Room", Flags = Cell.Flag.IsInteriorCell, Temporary = [new PlacedObject(m) { EditorID = "R_Ref", Base = new FormLinkNullable<IPlaceableObjectGetter>(thing.FormKey) }] }));
            PluginWriter.Write(m, g.Data, data, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("Starfield.esm")] });
        }
        var mod = Path.Combine(g.Data, "Deletes.esm");
        using (var data = new GameData(g.Data))
        {
            var m = Plugin.New("Deletes.esm", PluginStyle.Full, "test", "made-up mod that deletes a reference");
            var cell = data.Open("Room.esm").Cells.Single().SubBlocks.Single().Cells.Single().DeepCopy();
            cell.Temporary.Single().IsDeleted = true;
            m.Cells.Add(Block(cell));
            PluginWriter.Write(m, g.Data, data, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("Starfield.esm"), ModKey.FromFileName("Room.esm")] });
        }
        if (component) PutIn(room, "REFR", "R_Ref", Other, OneField);
        var cleaned = Path.Combine(g.Dir, "cleaned");
        var (code, stdout, stderr) = ExeTests.RunSplit("clean", mod, "--data", g.Data, "--out", cleaned);
        Assert.True(code == (component ? 1 : 0), stdout + stderr);
        Assert.Equal(!component, File.Exists(Path.Combine(cleaned, "Deletes.esm")));
        if (component) Assert.Contains("NOT KEPT: the diff proof failed", stdout);
    }
}
