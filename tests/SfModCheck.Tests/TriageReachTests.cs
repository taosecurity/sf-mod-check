// Triage, Replaces vanilla (0.32.0, TriageReach): each replaced game file is compared with the game's copy (lines added
// and removed for text, sizes for binary files), and the records and files that name it are listed. Everything here is
// made up in the test: a game Data folder with a made-up Starfield.esm (raw records, one compressed) and a made-up
// "Starfield - Animations.ba2", and a mod folder. Each test fails on 0.31.1, which only said "replaces".
using System.IO.Compression;
using System.Text;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class TriageReachTests
{
    static byte[] A(string s) => Encoding.ASCII.GetBytes(s);

    static void Put(string root, string rel, byte[] bytes)
    {
        var p = Path.Combine(root, rel.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes);
    }

    // ---- a made-up plugin, written raw: TES4 header, then one top group per record type

    /// <summary>A record: its type, FormID, EditorID, other fields (type, text, written with a closing NUL), and
    /// whether it is stored compressed.</summary>
    record Rec(string Sig, uint Id, string Edid, (string Type, string Text)[] Fields, bool Compressed = false);

    static byte[] Field(string type, byte[] data)
    {
        var b = new MemoryStream();
        b.Write(A(type)); b.Write(BitConverter.GetBytes((ushort)data.Length)); b.Write(data);
        return b.ToArray();
    }

    static byte[] Z(string s) => Encoding.UTF8.GetBytes(s + "\0");

    static byte[] Plugin(params Rec[] recs)
    {
        var o = new MemoryStream();
        var hedr = new byte[12];
        BitConverter.GetBytes(1.0f).CopyTo(hedr, 0);
        BitConverter.GetBytes((uint)recs.Length).CopyTo(hedr, 4);
        BitConverter.GetBytes(0x800u).CopyTo(hedr, 8);
        var head = Field("HEDR", hedr);
        o.Write(A("TES4")); o.Write(BitConverter.GetBytes((uint)head.Length)); o.Write(BitConverter.GetBytes(1u)); o.Write(new byte[12]); o.Write(head);
        foreach (var g in recs.GroupBy(r => r.Sig))
        {
            var group = new MemoryStream();
            foreach (var r in g)
            {
                var body = new MemoryStream();
                body.Write(Field("EDID", Z(r.Edid)));
                foreach (var (t, text) in r.Fields) body.Write(Field(t, Z(text)));
                var bytes = body.ToArray();
                uint flags = 0;
                if (r.Compressed)
                {
                    var z = new MemoryStream();
                    using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) zs.Write(bytes);
                    bytes = BitConverter.GetBytes((uint)bytes.Length).Concat(z.ToArray()).ToArray();
                    flags = 0x40000;
                }
                group.Write(A(r.Sig)); group.Write(BitConverter.GetBytes((uint)bytes.Length)); group.Write(BitConverter.GetBytes(flags));
                group.Write(BitConverter.GetBytes(r.Id)); group.Write(new byte[8]); group.Write(bytes);
            }
            var gb = group.ToArray();
            o.Write(A("GRUP")); o.Write(BitConverter.GetBytes((uint)(24 + gb.Length))); o.Write(A(g.Key)); o.Write(BitConverter.GetBytes(0)); o.Write(new byte[8]); o.Write(gb);
        }
        return o.ToArray();
    }

    // ---- the made-up game and mod

    const string Graph = "meshes\\animtextdata\\tables\\graphs\\testopenclose.agx";
    const string Wrapper = "meshes\\animtextdata\\tables\\graphs\\testwrapper.agx";
    const string List = "meshes\\animtextdata\\animationfiledata\\123456.txt";
    const string Nif = "meshes\\test\\things\\thing01.nif";
    const string Wem = "sound\\soundbanks\\55.wem";
    const string Afx = "meshes\\test\\same.afx";

    static string GraphText(string speed) =>
        "<root>\r\n<Name>Data\\Meshes\\AnimTextData\\Tables\\Graphs\\TestOpenClose.agx</Name>\r\n<node>\r\n" +
        $"\t<prop> <type>1</type> <value>{speed}</value> </prop>\r\n\t<name>Open</name>\r\n</node>\r\n</root>\r\n";

    static string ListText(params string[] extra) =>
        "3\n1\n123456\n" + (2 + extra.Length) + "\nAnimTextData\\Tables\\Graphs\\TestFurniture.agx\n" +
        "actors\\human\\animations\\common\\sit.af\nactors\\human\\animations\\common\\stand.af\n" + string.Concat(extra.Select(e => e + "\n"));

    /// <summary>The game: Starfield.esm with records that name the files (and two that only look like they do), and
    /// one general archive holding the game's copies.</summary>
    static string Game(Sandbox s)
    {
        var data = Path.Combine(s.Sub("Game"), "Data");
        Directory.CreateDirectory(data);
        File.WriteAllBytes(Path.Combine(data, "Starfield.esm"), Plugin(
            new Rec("DOOR", 0x00001001, "TestDoor", [("ANAM", "AnimTextData\\Tables\\Graphs\\TestOpenClose.agx"), ("MODL", "test/things\\thing01.nif")]),
            new Rec("IDLE", 0x00001002, "TestIdle", [("DNAM", "AnimTextData\\Tables\\Graphs\\TestFurniture.agx")], Compressed: true),
            new Rec("STAT", 0x00001003, "NotTheNif", [("MODL", "test\\things\\thing01.nifx")]),
            new Rec("STAT", 0x00001004, "OtherFolder", [("MODL", "bigtest\\things\\thing01.nif")])));
        File.WriteAllBytes(Path.Combine(data, "Starfield - Animations.ba2"), Ba2CommandTests.Gnrl(
            (Graph, Encoding.UTF8.GetBytes(GraphText("AnimSpeed")), Ba2CommandTests.Pack.Zlib),
            (Wrapper, A("<root>\r\n\t<prop> <type>2</type> <value>TestOpenClose</value> </prop>\r\n</root>\r\n"), Ba2CommandTests.Pack.Stored),
            (List, A(ListText()), Ba2CommandTests.Pack.Zlib),
            (Nif, [0x42, 0x54, 0x00, 0x01, 0x02, 0x03], Ba2CommandTests.Pack.Stored),
            (Wem, [0x52, 0x49, 0x46, 0x46, 0x00, 0x00], Ba2CommandTests.Pack.Stored),
            (Afx, A("<root>\n<tag>same</tag>\n</root>\n"), Ba2CommandTests.Pack.Stored)));
        return data;
    }

    static TriageContext Context(Sandbox s, string modRoot, string dataDir)
    {
        var (root, files) = TriageCommand.Gather(TriageInputKind.Folder, modRoot, "unused");
        var report = new TriageReport { InputName = "Mod", HasGame = true, DataDir = dataDir };
        return new TriageContext
        {
            Options = new TriageOptions { DataDir = dataDir }, Kind = TriageInputKind.Folder, InputPath = modRoot, Root = root, Files = files,
            DataPrefix = "", DataDir = dataDir, Work = s.Sub("work"), Report = report,
        };
    }

    static List<TriageFinding> Run(TriageContext c)
    {
        VanillaIndex.ForgetLoaded();
        var f = TriageFiles.Run(c).ToList();
        c.Report.Findings.AddRange(f);
        return f;
    }

    static string Show(IEnumerable<TriageFinding> f) => string.Join("\n", f.Select(x => $"  {x.Level} [{x.Section}] {x.File}: {x.Text}"));

    static List<List<string>> Rows(TriageContext c, string title) => c.Report.Tables.Single(t => t.Title == title).Rows;

    static TriageFinding Note(List<TriageFinding> f, string file, string fragment)
    {
        var hits = f.Where(x => x.Section == TriageSections.ReplacesVanilla && x.File == file && x.Text.Contains(fragment, StringComparison.Ordinal)).ToList();
        Assert.True(hits.Count == 1, $"wanted one finding {file} ~'{fragment}', got:\n{Show(f)}");
        Assert.Equal(TriageLevel.Note, hits[0].Level);
        return hits[0];
    }

    [Fact]
    public void Replaced_files_are_compared_with_the_game_and_what_names_them_is_listed()
    {
        using var s = new Sandbox();
        var data = Game(s);
        var mod = s.Sub("Mod");
        Put(mod, Graph, Encoding.UTF8.GetBytes(GraphText("3")));
        Put(mod, List, A(ListText("actors\\human\\animations\\pilotseat\\new.af")));
        Put(mod, Nif, [0x42, 0x54, 0x00, 0x09, 0x09, 0x09, 0x09]);
        Put(mod, Wem, [0x52, 0x49, 0x46, 0x46, 0x01, 0x01]);
        Put(mod, Afx, A("<root>\r\n<tag>same</tag>\r\n</root>\r\n"));   // the same text with other line endings
        Put(mod, "Mod.esm", Plugin(new Rec("FURN", 0x01000800, "ModSeat", [("ANAM", "Data/Meshes/AnimTextData/Tables/Graphs/TestOpenClose.agx")])));
        var c = Context(s, mod, data);
        var f = Run(c);

        // compared with the game's copy
        var cmp = Rows(c, TriageReach.CompareTable).ToDictionary(r => r[0], r => r);
        Assert.Equal(["text differs", "1", "1"], cmp[Graph][5..]);
        Assert.Equal(["text differs", "2", "1"], cmp[List][5..]);   // the count line changed, and one new animation
        Assert.Equal("differs", cmp[Nif][5]);
        Assert.Equal(["7", "6"], cmp[Nif][3..5]);
        Assert.Equal("differs", cmp[Wem][5]);
        Assert.Equal("same text (only line endings or a byte-order mark differ)", cmp[Afx][5]);

        // the lines, with their line numbers
        var lines = Rows(c, TriageReach.LinesTable).Select(r => string.Join("|", r)).ToList();
        Assert.Contains($"{Graph}|removed|4|\t<prop> <type>1</type> <value>AnimSpeed</value> </prop>", lines);
        Assert.Contains($"{Graph}|added|4|\t<prop> <type>1</type> <value>3</value> </prop>", lines);
        Assert.Contains($"{List}|added|8|actors\\human\\animations\\pilotseat\\new.af", lines);
        Assert.Contains($"{List}|removed|4|2", lines);
        Assert.Contains($"{List}|added|4|3", lines);

        // what names them: records (the compressed IDLE through the list's graph; the mod's own plugin), files
        var names = Rows(c, TriageReach.NamesTable).Select(r => string.Join("|", r)).ToList();
        Assert.Contains($"{Graph}|TestDoor [DOOR:00001001]|Starfield.esm|names the path (ANAM)", names);
        Assert.Contains($"{Graph}|ModSeat [FURN:01000800]|mod.esm|names the path (ANAM)", names);
        Assert.Contains($"{Graph}|{Wrapper}|the game (Starfield - Animations.ba2)|embeds the graph by name", names);
        Assert.Contains($"{Nif}|TestDoor [DOOR:00001001]|Starfield.esm|names the path (MODL)", names);
        Assert.Contains($"{List}|TestIdle [IDLE:00001002]|Starfield.esm|through the graph animtextdata\\tables\\graphs\\testfurniture.agx (DNAM)", names);
        Assert.DoesNotContain(names, n => n.Contains("NotTheNif", StringComparison.Ordinal) || n.Contains("OtherFolder", StringComparison.Ordinal));
        Assert.DoesNotContain(names, n => n.StartsWith(Graph + "|" + Graph, StringComparison.Ordinal));   // a file never names itself

        // the NOTEs
        var g = Note(f, Graph, "adds 1 line and removes 1 line");
        Assert.Contains("Named by 2 records (1 DOOR in Starfield.esm; 1 FURN in mod.esm)", g.Text);
        Assert.Contains($"1 of the game's animation files names it ({Wrapper})", g.Text);
        var l = Note(f, List, "It is the animation list of the graph animtextdata\\tables\\graphs\\testfurniture.agx. That graph is named by 1 record");
        Assert.Contains("the game finds an animation list by the number in its name", l.Text);
        Note(f, Nif, "differs (7 bytes against the game's 6). Named by 1 record (1 DOOR in Starfield.esm)");
        Note(f, Wem, "Not traced: a Wwise sound is played through the sound banks by its ID number");
        Note(f, Afx, "is the same (replacing it changes nothing today, but hides a later game update)");
        Note(f, "", "compared 5 of the 5 replaced files with the game's copies (1 the same, 4 different, 0 not compared)");
        Assert.DoesNotContain(f, x => x.Level == TriageLevel.Look);
    }

    [Fact]
    public void A_long_difference_is_cut_at_200_lines_with_a_count_of_the_rest()
    {
        using var s = new Sandbox();
        var data = Game(s);
        var mod = s.Sub("Mod");
        var extra = string.Concat(Enumerable.Range(1, 250).Select(i => $"\t<name>New{i}</name>\r\n"));
        Put(mod, Graph, Encoding.UTF8.GetBytes(GraphText("AnimSpeed").Replace("</root>", extra + "</root>")));
        var c = Context(s, mod, data);
        var f = Run(c);
        var rows = Rows(c, TriageReach.LinesTable);
        Assert.Equal(TriageReach.MaxDiffLines + 1, rows.Count);
        Assert.Equal(["cut", "", "and 50 more lines not listed (50 added, 0 removed)"], rows[^1][1..]);
        Assert.Equal(["added", "7", "\t<name>New1</name>"], rows[0][1..]);
        Note(f, Graph, "adds 250 lines and removes none (the table \"Lines the mod adds and removes\" lists them, the first 200)");
    }

    [Fact]
    public void A_file_in_the_mods_own_archive_is_compared_too()
    {
        using var s = new Sandbox();
        var data = Game(s);
        var mod = s.Sub("Mod");
        Put(mod, "Mod.esm", Plugin());
        Put(mod, "Mod - Main.ba2", Ba2CommandTests.Gnrl((Graph, Encoding.UTF8.GetBytes(GraphText("7")), Ba2CommandTests.Pack.Zlib)));
        var c = Context(s, mod, data);
        var f = Run(c);
        var row = Assert.Single(Rows(c, TriageReach.CompareTable));
        Assert.Equal([Graph, "mod - main.ba2"], row[..2]);
        Assert.Equal(["text differs", "1", "1"], row[5..]);
        Note(f, "mod - main.ba2", $"{Graph}: compared with the game's copy (in Starfield - Animations.ba2), the mod's copy adds 1 line and removes 1 line");
        Assert.Contains($"{Graph}|added|4|\t<prop> <type>1</type> <value>7</value> </prop>", Rows(c, TriageReach.LinesTable).Select(r => string.Join("|", r)));
    }

    [Fact]
    public void A_texture_archive_copy_is_not_compared_and_says_why()
    {
        using var s = new Sandbox();
        var data = Game(s);
        File.WriteAllBytes(Path.Combine(data, "Starfield - Textures01.ba2"), TriageFilesTests.Dx10(("textures\\test\\wall_d.dds", [(4096u, false)])));
        var mod = s.Sub("Mod");
        Put(mod, "textures\\test\\wall_d.dds", new byte[200]);
        var c = Context(s, mod, data);
        var f = Run(c);
        var row = Assert.Single(Rows(c, TriageReach.CompareTable));
        Assert.Equal("not compared: the game's copy is in a texture archive, which triage doesn't unpack", row[5]);
        Assert.Equal("?", row[4]);
        var n = Note(f, "textures\\test\\wall_d.dds", "it wasn't compared with the game's copy (the game's copy is in a texture archive");
        Assert.Contains("Not traced: textures are named by materials", n.Text);
    }

    [Fact]
    public void Nothing_replaced_adds_no_tables()
    {
        using var s = new Sandbox();
        var data = Game(s);
        var mod = s.Sub("Mod");
        Put(mod, "meshes\\mymod\\new.nif", [1, 2, 3]);
        var c = Context(s, mod, data);
        Run(c);
        Assert.DoesNotContain(c.Report.Tables, t => t.Title == TriageReach.CompareTable);
    }

    [Fact]
    public void A_mod_copy_that_wont_unpack_is_not_compared_and_not_counted_as_different()
    {
        // 0.32.0 code review: CompareOne set Compared before reading the mod's copy, so a damaged entry was counted
        // "different" in the NOTEs while the table said "not compared"
        using var s = new Sandbox();
        var data = Game(s);
        var mod = s.Sub("Mod");
        Put(mod, "Mod.esm", Plugin());
        Put(mod, "Mod - Main.ba2", Ba2CommandTests.Gnrl((_, size) => size + 5, (Graph, Encoding.UTF8.GetBytes(GraphText("7")), Ba2CommandTests.Pack.Zlib)));
        var c = Context(s, mod, data);
        var f = Run(c);
        var row = Assert.Single(Rows(c, TriageReach.CompareTable));
        Assert.StartsWith("not compared: it unpacks to", row[5]);
        Note(f, "", "compared 0 of the 1 replaced files with the game's copies (0 the same, 0 different, 1 not compared)");
        Assert.DoesNotContain(f, x => x.Text.Contains("it differs", StringComparison.Ordinal));
    }

    [Fact]
    public void A_path_or_script_name_counts_only_as_a_whole_name_of_the_same_folder_or_namespace()
    {
        // 0.32.0 code review: a needle after a backslash or ':' matched the end of another path or script name
        using var s = new Sandbox();
        var data = Game(s);
        const string topNif = "meshes\\thing02.nif", script = "scripts\\testscript.pex";
        File.WriteAllBytes(Path.Combine(data, "Starfield - Misc.ba2"), Ba2CommandTests.Gnrl(
            (topNif, [0x42, 0x54, 0x00, 0x01], Ba2CommandTests.Pack.Stored),
            (script, [0xFA, 0x57, 0xC0, 0xDE, 0x01], Ba2CommandTests.Pack.Stored)));
        File.WriteAllBytes(Path.Combine(data, "Starfield.esm"), Plugin(
            new Rec("STAT", 0x00002001, "TopNif", [("MODL", "Thing02.nif")]),
            new Rec("STAT", 0x00002002, "TopNifWithFolder", [("MODL", "Data\\Meshes\\Thing02.nif")]),
            new Rec("STAT", 0x00002003, "WeaponNif", [("MODL", "Weapons\\Thing02.nif")]),
            new Rec("STAT", 0x00002007, "SecondField", [("MOD2", "BigThing02.nif"), ("MOD3", "Thing02.nif")]),
            new Rec("ACTI", 0x00002004, "PlainScript", [("VMAD", "TestScript")]),
            new Rec("ACTI", 0x00002005, "OtherNamespace", [("VMAD", "Other:TestScript")]),
            new Rec("BOOK", 0x00002006, "WordInText", [("DESC", "a page about the TestScript and more")])));
        var mod = s.Sub("Mod");
        Put(mod, topNif, [0x42, 0x54, 0x00, 0x02, 0x02]);
        Put(mod, script, [0xFA, 0x57, 0xC0, 0xDE, 0x02, 0x02]);
        var c = Context(s, mod, data);
        Run(c);
        var names = Rows(c, TriageReach.NamesTable).Select(r => string.Join("|", r)).ToList();
        Assert.Contains($"{topNif}|TopNif [STAT:00002001]|Starfield.esm|names the path (MODL)", names);
        Assert.Contains($"{topNif}|TopNifWithFolder [STAT:00002002]|Starfield.esm|names the path (MODL)", names);
        Assert.Contains($"{script}|PlainScript [ACTI:00002004]|Starfield.esm|attaches the script (VMAD)", names);
        // the field named is the one holding the whole name, not the first that holds the text (0.32.0 code review)
        Assert.Contains($"{topNif}|SecondField [STAT:00002007]|Starfield.esm|names the path (MOD3)", names);
        Assert.DoesNotContain(names, n => n.Contains("WeaponNif", StringComparison.Ordinal) || n.Contains("OtherNamespace", StringComparison.Ordinal));
        // 0.32.0 code review, round 3: a script name in other text (DESC) is not an attachment
        Assert.DoesNotContain(names, n => n.Contains("WordInText", StringComparison.Ordinal));
    }

    // ---- the pieces

    [Fact]
    public void The_line_diff_gives_the_edits_in_order_and_compares_as_sets_past_its_limit()
    {
        var a = new[] { "a", "b", "c", "d", "e", "f" };
        var b = new[] { "a", "x", "c", "d", "f", "g" };
        var d = TriageReach.DiffLines(a, b, out var sets);
        Assert.False(sets);
        Assert.Equal([(false, 2, "b"), (true, 2, "x"), (false, 5, "e"), (true, 6, "g")], d);

        // applying the edits to a gives b, for many small edits
        var rnd = new Random(7);
        for (int round = 0; round < 50; round++)
        {
            var x = Enumerable.Range(0, rnd.Next(0, 40)).Select(_ => rnd.Next(0, 6).ToString()).ToArray();
            var y = Enumerable.Range(0, rnd.Next(0, 40)).Select(_ => rnd.Next(0, 6).ToString()).ToArray();
            var ops = TriageReach.DiffLines(x, y, out _);
            var removed = ops.Where(o => !o.Added).Select(o => o.Line - 1).ToHashSet();
            var kept = x.Where((_, i) => !removed.Contains(i)).ToList();
            var addedAt = ops.Where(o => o.Added).Select(o => o.Line - 1).ToHashSet();
            var keptInY = y.Where((_, i) => !addedAt.Contains(i)).ToList();
            Assert.Equal(kept, keptInY);
        }

        // past the limit: every line of each side differs
        var big1 = Enumerable.Range(0, 1500).Select(i => "old" + i).ToArray();
        var big2 = Enumerable.Range(0, 1500).Select(i => "new" + i).ToArray();
        var many = TriageReach.DiffLines(big1, big2, out sets);
        Assert.True(sets);
        Assert.Equal(1500, many.Count(o => o.Added));
        Assert.Equal(1500, many.Count(o => !o.Added));
    }

    [Fact]
    public void Text_is_told_from_binary_by_its_bytes()
    {
        Assert.Equal(["one", "two"], TriageReach.TextLines(Encoding.UTF8.GetBytes((char)0xFEFF + "one\r\ntwo\r\n"))!);
        Assert.Null(TriageReach.TextLines([0x41, 0x00, 0x42]));
        Assert.Null(TriageReach.TextLines([0x41, 0xFF, 0x42]));   // not UTF-8
        Assert.Null(TriageReach.TextLines([0x41, 0x1B, 0x42]));   // a control character
        Assert.Equal(["animtextdata\\tables\\graphs\\a.agx", "animtextdata\\tables\\graphs\\b.agx"],
            TriageReach.GraphsIn(A("V5\0>AnimTextData\\Tables\\Graphs\\A.agx\0\0x\nData\\Meshes\\AnimTextData/Tables/Graphs/B.agx\nC.agx\n")));
    }
}
