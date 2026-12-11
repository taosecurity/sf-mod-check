// Triage, Menu files (SWF) (0.32.0, TriageSwf and Swf): each .swf and .gfx the mod ships is unpacked (plain, zlib or
// LZMA), compared with the game's copy at the same path, and its class, symbol and string names and network names are
// listed. Every SWF here is made up in the test (a hand-written ActionScript 3 block and tags), and so is the game's
// "Starfield - Interface.ba2"; no game or mod SWF is in the repo. Each test fails on 0.31.1, which had no such section.
using System.IO.Compression;
using System.Text;
using SharpCompress.Compressors.LZMA;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class TriageSwfTests
{
    // ---- a made-up SWF: header, tags, an ABC block

    static void U30(MemoryStream o, uint v)
    {
        do
        {
            var b = (byte)(v & 0x7F);
            v >>= 7;
            if (v != 0) b |= 0x80;
            o.WriteByte(b);
        } while (v != 0);
    }

    /// <summary>An ABC block with these strings in its pool, one package namespace per package, one class (pkg.Name)
    /// with a slot trait, and the AS3 builtin namespace (a web address that is a namespace name, not a link).</summary>
    internal static byte[] Abc(string[] strings, (string Pkg, string Name)? cls = null)
    {
        var pool = new List<string> { "" };   // index 1: the empty package name
        int S(string s) { var i = pool.IndexOf(s); if (i < 0) { pool.Add(s); i = pool.Count - 1; } return i + 1; }
        const string builtin = "http://adobe.com/AS3/2006/builtin";
        S(builtin);
        foreach (var s in strings) S(s);
        int pkgName = cls is { } c0 ? S(c0.Pkg) : 1, clsName = cls is { } c1 ? S(c1.Name) : 1, slotName = S("label_mc");
        var o = new MemoryStream();
        o.Write([16, 0, 46, 0]);                          // minor 16, major 46
        U30(o, 0); U30(o, 0); U30(o, 0);                  // no ints, uints, doubles
        U30(o, (uint)pool.Count + 1);
        foreach (var s in pool) { var b = Encoding.UTF8.GetBytes(s); U30(o, (uint)b.Length); o.Write(b); }
        // namespaces: 1 = the class's package, 2 = the builtin namespace (kind 0x08)
        U30(o, 3);
        o.WriteByte(0x16); U30(o, (uint)pkgName);
        o.WriteByte(0x08); U30(o, (uint)S(builtin));
        U30(o, 0);                                        // no namespace sets
        // multinames: 1 = the class, 2 = the slot's name, 3 = a generic Vector type (TypeName)
        U30(o, 4);
        o.WriteByte(0x07); U30(o, 1); U30(o, (uint)clsName);
        o.WriteByte(0x07); U30(o, 1); U30(o, (uint)slotName);
        o.WriteByte(0x1D); U30(o, 1); U30(o, 1); U30(o, 2);
        // one method with an optional parameter and parameter names
        U30(o, 1);
        U30(o, 1); U30(o, 0); U30(o, 0); U30(o, 0); o.WriteByte(0x88); U30(o, 1); U30(o, 0); o.WriteByte(0); U30(o, (uint)slotName);
        U30(o, 0);                                        // no metadata
        if (cls != null)
        {
            U30(o, 1);
            U30(o, 1); U30(o, 0); o.WriteByte(0x08); U30(o, 1); U30(o, 0); U30(o, 0);   // name, super, flags (protected ns), ns, interfaces, iinit
            U30(o, 1); U30(o, 2); o.WriteByte(0x00); U30(o, 0); U30(o, 0); U30(o, 0);   // one slot trait
            U30(o, 0); U30(o, 0);                         // class_info: cinit, no traits
        }
        else U30(o, 0);
        U30(o, 0); U30(o, 0);                             // no scripts, no method bodies
        return o.ToArray();
    }

    static byte[] Tag(int code, byte[] body)
    {
        var o = new MemoryStream();
        if (body.Length < 0x3F) o.Write(BitConverter.GetBytes((ushort)(code << 6 | body.Length)));
        else { o.Write(BitConverter.GetBytes((ushort)(code << 6 | 0x3F))); o.Write(BitConverter.GetBytes(body.Length)); }
        o.Write(body);
        return o.ToArray();
    }

    static byte[] CStr(string s) => Encoding.UTF8.GetBytes(s + "\0");

    static byte[] DoAbc(byte[] abc) => [.. BitConverter.GetBytes(1u), .. CStr("frame1"), .. abc];

    static byte[] SymbolClass(params string[] names)
    {
        var o = new MemoryStream();
        o.Write(BitConverter.GetBytes((ushort)names.Length));
        for (int i = 0; i < names.Length; i++) { o.Write(BitConverter.GetBytes((ushort)i)); o.Write(CStr(names[i])); }
        return o.ToArray();
    }

    /// <summary>A plain (FWS) SWF: version 12, the frame rate, one frame, the tags, then End.</summary>
    internal static byte[] Swf(double frameRate, params byte[][] tags)
    {
        var body = new MemoryStream();
        body.WriteByte(0x00);                             // RECT with 0-bit fields
        body.Write(BitConverter.GetBytes((ushort)(frameRate * 256)));
        body.Write(BitConverter.GetBytes((ushort)1));
        foreach (var t in tags) body.Write(t);
        body.Write([0, 0]);                               // End
        var b = body.ToArray();
        return [.. "FWS"u8, 12, .. BitConverter.GetBytes((uint)(8 + b.Length)), .. b];
    }

    static byte[] Cws(byte[] fws, string sig = "CWS")
    {
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) zs.Write(fws, 8, fws.Length - 8);
        return [.. Encoding.ASCII.GetBytes(sig), fws[3], .. fws[4..8], .. z.ToArray()];
    }

    static byte[] Zws(byte[] fws, uint? dictionary = null)
    {
        var z = new MemoryStream();
        byte[] props;
        using (var ls = LzmaStream.Create(new LzmaEncoderProperties(false), false, z))
        {
            ls.Write(fws, 8, fws.Length - 8);
            props = ls.Properties;
        }
        var data = z.ToArray();
        if (dictionary is { } d) BitConverter.GetBytes(d).CopyTo(props, 1);
        return [.. "ZWS"u8, fws[3], .. fws[4..8], .. BitConverter.GetBytes((uint)data.Length), .. props[..5], .. data];
    }

    /// <summary>A menu: one class Menu (package menus), a SymbolClass naming it, an ImportAssets2 of fonts, and the
    /// extra strings given.</summary>
    static byte[] Menu(double fps, params string[] strings) =>
        Swf(fps,
            Tag(69, [0x08, 0, 0, 0]),                                                    // FileAttributes: AS3, no UseNetwork
            Tag(71, [.. CStr("fonts_en.swf"), 1, 0, .. BitConverter.GetBytes((ushort)1), 0, 0, .. CStr("$MAIN_FONT")]),
            Tag(82, DoAbc(Abc(strings, ("menus", "Menu")))),
            Tag(76, SymbolClass("menus.Menu")));

    // ---- the reader

    [Fact]
    public void The_reader_unpacks_plain_zlib_and_LZMA_files_and_reads_their_names()
    {
        var fws = Menu(30, "Start_mc", "flash.net:URLLoader", "navigateToURL", "https://example.com/news", "URLVariables");
        var plain = SwfFile.Read(fws, 1 << 20);
        foreach (var (stored, bytes) in new[] { ("zlib", Cws(fws)), ("LZMA", Zws(fws)), ("LZMA", Zws(fws, 0xFFFFFFF0u)) })
        {
            var s = SwfFile.Read(bytes, 1 << 20);
            Assert.Equal(stored, s.Stored);
            Assert.Equal(plain.Unpacked, s.Unpacked);   // the signature is set back to FWS
            Assert.Empty(s.Problems);
        }
        Assert.Equal("plain", plain.Stored);
        Assert.Equal(12, plain.Version);
        Assert.Equal(30, plain.FrameRate);
        Assert.Equal(["menus.Menu"], plain.Classes);
        Assert.Equal(["$MAIN_FONT", "menus.Menu"], plain.Symbols);
        Assert.Equal(["fonts_en.swf"], plain.Imports);
        Assert.Contains("Start_mc", plain.Strings);
        Assert.Contains("http://adobe.com/AS3/2006/builtin", plain.NamespaceStrings);
        Assert.Equal([("URLLoader", "code name"), ("https://example.com/news", "web address"), ("navigateToURL", "code name")], plain.NetworkUse());
        Assert.False(plain.HasActionScript2);

        // a GFX file is the same format under another signature
        var gfx = fws.ToArray();
        "GFX"u8.CopyTo(gfx);
        Assert.Equal(["menus.Menu"], SwfFile.Read(gfx, 1 << 20).Classes);
        Assert.Equal("zlib", SwfFile.Read(Cws(fws, "CFX"), 1 << 20).Stored);
    }

    [Fact]
    public void Damaged_files_say_what_couldnt_be_read()
    {
        Assert.Throws<InvalidDataException>(() => SwfFile.Read("PK\x03\x04 not a swf"u8.ToArray(), 1 << 20));
        var fws = Menu(30, "Start_mc");
        Assert.Throws<InvalidDataException>(() => SwfFile.Read(fws, 16));   // unpacks to more than the cap

        // a code block cut short keeps the strings read before the cut, and says so
        var abc = Abc(["Kept_mc"], ("menus", "Menu"));
        var cut = Swf(30, Tag(82, DoAbc(abc[..^12])));
        var s = SwfFile.Read(cut, 1 << 20);
        Assert.Contains("Kept_mc", s.Strings);
        Assert.Contains(s.Problems, p => p.StartsWith("code block 1: ", StringComparison.Ordinal));

        // a tag that claims more bytes than are left
        var bad = Swf(30, Tag(76, SymbolClass("A")));
        bad[^8] = 0xFF;   // the SymbolClass count
        var b2 = Swf(30);
        var t = Tag(82, new byte[70]);
        BitConverter.GetBytes(999_999).CopyTo(t, 2);
        var longTag = Swf(30, t);
        Assert.Contains(SwfFile.Read(longTag, 1 << 20).Problems, p => p.Contains("more than is left", StringComparison.Ordinal));
        Assert.Contains(SwfFile.Read(bad, 1 << 20).Problems, p => p.StartsWith("tag 76", StringComparison.Ordinal));
        Assert.Empty(SwfFile.Read(b2, 1 << 20).Problems);

        // ActionScript 2 inside a sprite is named, not read
        var as2 = Swf(30, Tag(39, [1, 0, 1, 0, .. Tag(12, [0x00]), 0, 0]));
        Assert.True(SwfFile.Read(as2, 1 << 20).HasActionScript2);
    }

    [Fact]
    public void Damaged_bytes_never_escape_as_anything_but_InvalidDataException()
    {
        // every file the reader is given comes from a mod: changed bytes give a file read with problems, or one refused
        var rng = new Random(20261210);
        var plain = Menu(30, "Start_mc", "flash.net.URLLoader");
        foreach (var start in new[] { plain, Cws(plain), Zws(plain) })
            for (int i = 0; i < 2000; i++)
            {
                var b = start.ToArray();
                for (int k = rng.Next(1, 6); k > 0; k--) b[rng.Next(b.Length)] = (byte)rng.Next(256);
                if (rng.Next(4) == 0) b = b[..rng.Next(1, b.Length)];
                try { SwfFile.Read(b, 1 << 20).NetworkUse(); }
                catch (InvalidDataException) { }
            }
    }

    // ---- triage

    static void Put(string root, string rel, byte[] bytes)
    {
        var p = Path.Combine(root, rel.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes);
    }

    const string Changed = "interface\\testmenu.swf";
    const string Same = "interface\\samemenu.swf";
    const string Patched = "interface\\patchedmenu.swf";

    /// <summary>The game: an empty Starfield.esm and a "Starfield - Interface.ba2" with three menus.</summary>
    static string Game(Sandbox s)
    {
        var data = Path.Combine(s.Sub("Game"), "Data");
        Directory.CreateDirectory(data);
        File.WriteAllBytes(Path.Combine(data, "Starfield.esm"), []);
        File.WriteAllBytes(Path.Combine(data, "Starfield - Interface.ba2"), Ba2CommandTests.Gnrl(
            (Changed, Cws(Menu(30, "Start_mc", "Store_mc", "flash.net.URLRequest")), Ba2CommandTests.Pack.Stored),
            (Same, Cws(Menu(30, "Same_mc")), Ba2CommandTests.Pack.Zlib),
            (Patched, Cws(Swf(30, Tag(82, DoAbc(Abc(["Patch_mc"], ("menus", "Patched")))), Tag(87, new byte[40]))), Ba2CommandTests.Pack.Stored)));
        return data;
    }

    static TriageContext Context(Sandbox s, string modRoot, string dataDir)
    {
        var (root, files) = TriageCommand.Gather(TriageInputKind.Folder, modRoot, "unused");
        var report = new TriageReport { InputName = "Mod", HasGame = true, DataDir = dataDir };
        return new TriageContext
        {
            Options = new TriageOptions { DataDir = dataDir }, Kind = TriageInputKind.Folder, InputPath = modRoot, Root = root, Files = files,
            DataPrefix = "", DataDir = dataDir, Work = s.Sub("work"), Report = report, HasGame = true,
        };
    }

    static List<TriageFinding> Run(TriageContext c)
    {
        VanillaIndex.ForgetLoaded();
        var f = TriageSwf.Run(c).ToList();
        c.Report.Findings.AddRange(f);
        return f;
    }

    static string Show(IEnumerable<TriageFinding> f) => string.Join("\n", f.Select(x => $"  {x.Level} [{x.Section}] {x.File}: {x.Text}"));

    static List<List<string>> Rows(TriageContext c, string title) => c.Report.Tables.Single(t => t.Title == title).Rows;

    static TriageFinding One(List<TriageFinding> f, TriageLevel level, string file, string fragment)
    {
        var hits = f.Where(x => x.Section == TriageSections.MenuFiles && x.Level == level && x.File == file && x.Text.Contains(fragment, StringComparison.Ordinal)).ToList();
        Assert.True(hits.Count == 1, $"wanted one {level} {file} ~'{fragment}', got:\n{Show(f)}");
        return hits[0];
    }

    [Fact]
    public void Menus_are_compared_with_the_games_copies_and_their_names_and_network_calls_listed()
    {
        using var s = new Sandbox();
        var data = Game(s);
        var mod = s.Sub("Mod");
        // the game's menu at 60 frames a second, stored LZMA, with one name added and one dropped, and a new network name
        Put(mod, Changed, Zws(Menu(60, "Start_mc", "MOD_Added", "flash.net.URLRequest", "flash.net::Socket")));
        // the game's menu stored plain: the same once unpacked
        Put(mod, Same, Menu(30, "Same_mc"));
        // a new menu in the mod's own archive, with a web address
        Put(mod, "Mod.esm", []);
        Put(mod, "Mod - Main.ba2", Ba2CommandTests.Gnrl(("interface\\modmenu.gfx", Cws(Menu(30, "Mod_mc", "http://example.com/feed"), "CFX"), Ba2CommandTests.Pack.Zlib)));
        var c = Context(s, mod, data);
        var f = Run(c);

        var files = Rows(c, TriageSwf.FilesTable).ToDictionary(r => r[0], r => r);
        Assert.Equal(["ZWS (LZMA)", "12"], files[Changed][2..4]);
        Assert.Equal(["60", "Starfield - Interface.ba2"], files[Changed][5..7]);
        Assert.Equal(["30", "differs"], files[Changed][8..10]);
        Assert.Equal(["2 strings", "1 string", "Socket, URLRequest"], files[Changed][11..14]);
        Assert.Equal("same when unpacked (stored plain, the game's zlib)", files[Same][9]);
        Assert.Equal(["mod - main.ba2", "CFX (zlib)"], files["interface\\modmenu.gfx"][1..3]);
        Assert.Equal("new: no game file has this path", files["interface\\modmenu.gfx"][9]);

        var names = Rows(c, TriageSwf.NamesTable).Select(r => string.Join("|", r)).ToList();
        Assert.Contains($"{Changed}|{Changed}|{TriageSwf.OnlyMod}|string|MOD_Added", names);
        Assert.Contains($"{Changed}|{Changed}|{TriageSwf.OnlyMod}|string|flash.net::Socket", names);
        Assert.Contains($"{Changed}|{Changed}|{TriageSwf.OnlyGame}|string|Store_mc", names);
        Assert.Contains("interface\\modmenu.gfx|mod - main.ba2|in the mod's copy (no game copy)|class|menus.Menu", names);
        Assert.DoesNotContain(names, n => n.StartsWith(Same, StringComparison.Ordinal));

        var net = Rows(c, TriageSwf.NetworkTable).Select(r => string.Join("|", r)).ToList();
        Assert.Contains($"{Changed}|{Changed}|URLRequest|code name|yes", net);
        Assert.Contains($"{Changed}|{Changed}|Socket|code name|no", net);
        Assert.Contains("interface\\modmenu.gfx|mod - main.ba2|http://example.com/feed|web address|no game copy", net);

        var n1 = One(f, TriageLevel.Note, Changed, "Compared unpacked with the game's copy (in Starfield - Interface.ba2, ");
        Assert.Contains("The frame rate differs (60 against the game's 30).", n1.Text);
        Assert.Contains("It has 2 strings the game's copy lacks (for example MOD_Added, flash.net::Socket) and lacks 1 string the game's copy has (for example Store_mc)", n1.Text);
        One(f, TriageLevel.Look, Changed, "names network calls the game's copy doesn't: Socket.");
        One(f, TriageLevel.Note, Same, "the same once unpacked; only the way it is stored differs");
        var nm = One(f, TriageLevel.Note, "mod - main.ba2", "interface\\modmenu.gfx: a menu file (SWF version 12, stored zlib-compressed");
        Assert.Contains("so it is a new menu, not a replacement: it has 4 names (1 class, 2 symbols, 1 imported file), for example menus.Menu, $MAIN_FONT, fonts_en.swf.", nm.Text);
        Assert.Contains("Network names: http://example.com/feed.", nm.Text);
        One(f, TriageLevel.Look, "mod - main.ba2", "interface\\modmenu.gfx: names network calls (a new menu: no game copy to compare with): http://example.com/feed");
        var sum = One(f, TriageLevel.Note, "", "read 3 of the mod's 3 menu files (.swf and .gfx)");
        Assert.Contains("2 compared with the game's copies (1 the same, 1 different) and 1 new (no game file has the path)", sum.Text);
        Assert.Equal(2, f.Count(x => x.Level == TriageLevel.Look));

        // the section sits after Replaces vanilla and before Plugins in the report
        var text = c.Report.Text();
        Assert.True(text.IndexOf("== Replaces vanilla ==", StringComparison.Ordinal) < text.IndexOf($"== {TriageSections.MenuFiles} ==", StringComparison.Ordinal));
        Assert.True(text.IndexOf($"== {TriageSections.MenuFiles} ==", StringComparison.Ordinal) < text.IndexOf("== Plugins ==", StringComparison.Ordinal));
    }

    [Fact]
    public void A_same_size_edit_counts_the_bytes_that_differ()
    {
        using var s = new Sandbox();
        var data = Game(s);
        var mod = s.Sub("Mod");
        var edited = Swf(30, Tag(82, DoAbc(Abc(["Patch_mc"], ("menus", "Patched")))), Tag(87, [.. new byte[10], 1, 2, 3, 4, 5, 6, 7, 8, .. new byte[22]]));
        Put(mod, Patched, edited);
        var c = Context(s, mod, data);
        var f = Run(c);
        var row = Assert.Single(Rows(c, TriageSwf.FilesTable));
        Assert.Equal("differs", row[9]);
        Assert.Matches(@"^8, from offset [\d,]+ to [\d,]+$", row[10]);
        Assert.Equal(["0", "0", ""], row[11..14]);
        var n = One(f, TriageLevel.Note, Patched, "the same size, and 8 bytes differ, from offset");
        Assert.Contains("Its class, symbol and string names are the same as the game's copy's. It names no network calls.", n.Text);
        Assert.DoesNotContain(f, x => x.Level == TriageLevel.Look);
        Assert.Equal("1, at offset 3", TriageSwf.BytesDiffer([1, 2, 3, 4], [1, 2, 3, 9]));
        Assert.Equal("other size (3 bytes against 4); the first 1 bytes and the last 1 match", TriageSwf.BytesDiffer([1, 5, 4], [1, 2, 3, 4]));
    }

    [Fact]
    public void A_file_that_isnt_a_menu_is_a_LOOK_and_a_mod_without_menus_has_no_section()
    {
        using var s = new Sandbox();
        var data = Game(s);
        var mod = s.Sub("Mod");
        Put(mod, "interface\\broken.swf", "<html>not a swf</html>"u8.ToArray());
        var c = Context(s, mod, data);
        var f = Run(c);
        One(f, TriageLevel.Look, "interface\\broken.swf", "couldn't be read as a menu file (it doesn't start with a SWF signature");

        // 0.32.0 code review: a file over triage's own size limit is a LOOK that says so (its names weren't checked), not
        // one that says the game may not load it
        using var s3 = new Sandbox();
        var data3 = Game(s3);
        var mod3 = s3.Sub("Mod");
        Put(mod3, "interface\\big.swf", [(byte)'F', (byte)'W', (byte)'S', 12, 0xFF, 0xFF, 0xFF, 0x7F, 0, 0, 0, 0]);
        var f3 = Run(Context(s3, mod3, data3));
        One(f3, TriageLevel.Look, "interface\\big.swf", "wasn't read as a menu file (its header gives an unpacked size of");
        Assert.DoesNotContain(f3, x => x.File == "interface\\big.swf" && x.Text.Contains("the game may not load it", StringComparison.Ordinal));
        Assert.StartsWith("not read: ", Assert.Single(Rows(c, TriageSwf.FilesTable))[9]);

        using var s2 = new Sandbox();
        var data2 = Game(s2);
        var mod2 = s2.Sub("Mod");
        Put(mod2, "meshes\\thing.nif", [1, 2, 3]);
        var c2 = Context(s2, mod2, data2);
        Assert.Empty(Run(c2));
        Assert.DoesNotContain(c2.Report.Tables, t => t.Section == TriageSections.MenuFiles);
        Assert.DoesNotContain(TriageSections.MenuFiles, c2.Report.Text());
        Assert.DoesNotContain(TriageSections.MenuFiles, c2.Report.Html());
    }
}
