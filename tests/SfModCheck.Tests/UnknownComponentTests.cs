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

    static List<(string Type, string Data)> Ship(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return Subrecords.Parse(PluginEdit.Body(bytes, PluginEdit.Layout(bytes).Records.Single(r => r.Sig == "GBFM")), out _).Select(f => (f.Type, Convert.ToHexString(f.Data))).ToList();
    }

    // ---- code review round 1 of 0.38.0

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

    const string NotCompared = "which Mutagen doesn't know, was not compared";
}
