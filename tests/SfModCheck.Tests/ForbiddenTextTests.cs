// Forbidden text (lane F, module M03): words that must not appear in a zip, folder or plugin. Every input here is made
// up and built in the test: "OldCove" is the old name nobody should find any more.
using System.IO.Compression;
using System.Text;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using Xunit;
using Pack = SfModCheck.Tests.Ba2CommandTests.Pack;

namespace SfModCheck.Tests;

public class ForbiddenTextTests
{
    static byte[] U(string s) => Encoding.UTF8.GetBytes(s);
    static byte[] L(string s) => Encoding.Latin1.GetBytes(s);   // the same bytes as Windows-1252 for the letters used here

    sealed class Box : Sandbox
    {
        int runs;
        public string In => Sub("in");
        public string Put(string rel, byte[] data)
        {
            var p = Path.Combine(In, rel.Replace('\\', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, data);
            return p;
        }
        public string List(string name, string text) { var p = Path.Combine(Dir, name); File.WriteAllText(p, text); return p; }
        public ForbiddenTextResult Run(string words, string? input = null, string? allow = null, bool whole = false, bool matchCase = false, long? max = null)
        {
            var s = new ForbiddenTextSettings(input ?? In, List("words.txt", words), Sub("work" + ++runs))
            {
                AllowFile = allow == null ? null : List("allow.txt", allow), WholeWord = whole, MatchCase = matchCase,
            };
            return ForbiddenText.Run(max is { } m ? s with { MaxFileBytes = m } : s);
        }
    }

    static byte[] Zip(params (string Name, byte[] Data)[] files)
    {
        var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
            foreach (var (n, d) in files) { using var s = z.CreateEntry(n).Open(); s.Write(d); }
        return m.ToArray();
    }

    // ---- a plugin built byte by byte ----

    static byte[] Fld(string type, byte[] data) => [.. L(type), .. BitConverter.GetBytes((ushort)data.Length), .. data];
    static byte[] Z(string s) => [.. U(s), 0];
    static byte[] Rec(string sig, uint id, uint flags, params byte[][] fields)
    {
        var body = fields.SelectMany(f => f).ToArray();
        return [.. L(sig), .. BitConverter.GetBytes((uint)body.Length), .. BitConverter.GetBytes(flags), .. BitConverter.GetBytes(id), .. new byte[8], .. body];
    }
    static byte[] Plug(uint flags, params byte[][] miscs)
    {
        var body = miscs.SelectMany(m => m).ToArray();
        return [.. Rec("TES4", 0, flags, Fld("CNAM", Z("OldCove Author")), Fld("MAST", Z("Made.esm"))),
                .. L("GRUP"), .. BitConverter.GetBytes((uint)(24 + body.Length)), .. L("MISC"), .. new byte[12], .. body];
    }

    static void One(ForbiddenTextResult r, string file, string place, string word)
    {
        var h = Assert.Single(r.Hits);
        Assert.Equal((file, place, word), (h.File, h.Place, h.Word));
        Assert.Equal(ForbiddenVerdict.Found, r.Verdict);
    }

    [Fact]
    public void Text_files_give_the_line_and_column_and_letter_case_is_ignored_unless_asked()
    {
        using var b = new Box();
        b.Put("docs\\readme.txt", U("first line\r\nsee OLDCOVE here, oldcove there\r\n"));
        var r = b.Run("# old names\nOldCove\n\n");
        Assert.Equal(["line 2, column 5", "line 2, column 19"], r.Hits.Select(h => h.Place));
        Assert.All(r.Hits, h => Assert.Equal("docs\\readme.txt", h.File));
        Assert.Equal("see OLDCOVE here, oldcove there", r.Hits[0].Excerpt);
        Assert.Equal(["OldCove"], r.Words);
        Assert.Equal(ForbiddenVerdict.Clean, b.Run("OldCove", matchCase: true).Verdict);
    }

    [Fact]
    public void A_word_is_found_in_utf8_windows_1252_and_utf16_text()
    {
        using var b = new Box();
        b.Put("a.txt", U("the Café plugin"));
        b.Put("b.txt", L("the Café plugin"));
        b.Put("c.txt", [.. L("x\xE9 then "), .. U("Café")]);   // both in one file
        b.Put("d.txt", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("the Café plugin")]);
        b.Put("e.txt", Encoding.Unicode.GetBytes("the Café plugin"));   // no byte order mark
        b.Put("f.txt", [0, 1, 0, 0, 7, 0, 0, 0, .. U("Café"), 0, 0]);   // binary data under a text name is searched too
        b.Put("g.txt", Encoding.Unicode.GetBytes("Ā дом дом дом дом дом дом Café"));   // hardly any zero byte
        var r = b.Run("café");
        Assert.Equal(["a.txt", "b.txt", "c.txt", "d.txt", "e.txt", "f.txt", "g.txt"], r.Hits.Select(h => h.File));
        Assert.Equal(7, b.Run("Café", whole: true, matchCase: true).Hits.Count);
    }

    [Fact]
    public void Whole_word_leaves_out_longer_names_and_an_underscore_ends_a_word()
    {
        using var b = new Box();
        b.Put("a.txt", U("OLD_Quest and BOLDER and OLDER and (old)"));
        Assert.Equal(4, b.Run("OLD").Hits.Count);
        Assert.Equal(["line 1, column 1", "line 1, column 37"], b.Run("OLD", whole: true).Hits.Select(h => h.Place));
    }

    [Fact]
    public void A_folder_name_is_one_hit_however_many_files_it_holds()
    {
        using var b = new Box();
        b.Put("OldCove\\a.txt", U("x"));
        b.Put("OldCove\\b.txt", U("x"));
        b.Put("OldCove\\OldCove.txt", U("x"));
        b.Put(".git\\OldCove", U("OldCove"));
        var r = b.Run("oldcove\nOldCove/b");
        Assert.Equal([("OldCove", "oldcove"), ("OldCove\\b.txt", "OldCove/b"), ("OldCove\\OldCove.txt", "oldcove")], r.Hits.Select(h => (h.File, h.Word)));
        Assert.Equal([".git"], r.LeftOut);
    }

    /// <summary>In a zip it goes out with the release, so a clean result would be wrong (code review round 4).</summary>
    [Fact]
    public void A_git_folder_in_a_zip_is_not_searched_and_the_result_says_so()
    {
        using var b = new Box();
        var zip = b.Put("Mod.zip", Zip(("a.txt", U("x")), (".git/config", U("OldCove")), ("old.zip", Zip((".git/config", U("OldCove"))))));
        var r = b.Run("OldCove", zip);
        Assert.Equal([".git", "old.zip > .git"], r.NotSearched.Select(n => n.File));
        Assert.Empty(r.LeftOut);
        Assert.Equal(ForbiddenVerdict.Incomplete, r.Verdict);
    }

    [Fact]
    public void Plugin_fields_name_the_record_and_the_header_counts_too()
    {
        using var b = new Box();
        var packed = new MemoryStream();
        var inner = Fld("EDID", Z("OldCove_Packed"));
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true)) z.Write(inner);
        b.Put("New.esm", Plug(0,
            Rec("MISC", 0x01000800, 0, Fld("EDID", Z("New_Item")), Fld("FULL", Z("The OldCove Key"))),
            Rec("MISC", 0x01000801, Flags.Compressed, [.. BitConverter.GetBytes((uint)inner.Length), .. packed.ToArray()])));
        var r = b.Run("OldCove");
        Assert.Equal(["plugin header, CNAM (author)", "MISC 01000800 New_Item, FULL (name)", "MISC 01000801 OldCove_Packed, EDID (EditorID)"], r.Hits.Select(h => h.Place));
        Assert.Equal("The OldCove Key", r.Hits[1].Excerpt);
        Assert.Equal(1, r.Plugins);
    }

    [Fact]
    public void Script_names_and_property_values_of_a_written_plugin_are_found()
    {
        using var w = new World();
        var path = w.Build("Scripted", m => m.MiscItems.First().VirtualMachineAdapter = new VirtualMachineAdapter
        {
            Scripts = { new ScriptEntry { Name = "OldCove:Thing", Properties = { new ScriptStringProperty { Name = "Tag", Data = "[OldCove]" } } } },
        });
        var words = Path.Combine(w.Dir, "words.txt");
        File.WriteAllText(words, "OldCove");
        var r = ForbiddenText.Run(new(path, words, w.Sub("work")) { WholeWord = true });
        Assert.Equal(2, r.Hits.Count(h => h.Place.Contains("SFM_Misc, VMAD (scripts)")));
        Assert.Contains(r.Hits, h => h.Excerpt.Contains("[OldCove]"));
    }

    [Fact]
    public void A_stored_string_ends_at_its_length_even_when_the_next_byte_looks_like_a_letter()
    {
        using var b = new Box();
        b.Put("New.esm", Plug(0,
            Rec("MISC", 0x01000800, 0, Fld("VMAD", [7, 0, .. U("OldCove"), (byte)'A', 0, 1])),
            Rec("MISC", 0x01000801, 0, Fld("VMAD", [8, 0, .. U("OldCoveA"), 0, 1]))));
        One(b.Run("OldCove\n", whole: true, allow: "OldCove Author"), "New.esm", "MISC 01000800, VMAD (scripts)", "OldCove");
    }

    [Fact]
    public void Scripts_give_doc_strings_texts_names_and_the_header()
    {
        using var b = new Box();
        var pex = PexBytes.Build([new PObj("OldCove:S", Vars: [("T", "String", PV.Str("say OldCove"))], Structs: [("Pair", [("A", "Int", "the OldCove# doc")])])]);
        // the doc string's # becomes a Windows-1252 é, as a source saved in that code page compiles to
        pex[Array.IndexOf(pex, (byte)'#')] = 0xE9;
        b.Put("scripts\\s.pex", pex);
        var r = b.Run("OldCove\nOldCoveé\ntestbox");
        Assert.Equal(["doc string", "doc string", "name in the script", "script header, computer", "text in the script"], r.Hits.Select(h => h.Place).Order(StringComparer.Ordinal));
        Assert.Equal(1, r.Scripts);
    }

    [Fact]
    public void Archives_inside_a_zip_are_searched_by_name_and_content()
    {
        using var b = new Box();
        var ba2 = Ba2CommandTests.Gnrl((@"Scripts\OldCove\a.txt", U("fine"), Pack.Zlib), (@"b.txt", U("an OldCove line"), Pack.Zlib), ("c.wem", new byte[50], Pack.Stored));
        var zip = b.Put("Mod.zip", Zip(("Data/New - Main.ba2", ba2), ("extra.zip", Zip(("in.txt", U("OldCove"))))));
        var r = b.Run("OldCove", zip);
        Assert.Equal([("extra.zip > in.txt", "line 1, column 1"), ("Data\\New - Main.ba2 > Scripts\\OldCove", "its name"), ("Data\\New - Main.ba2 > b.txt", "line 1, column 4")],
            r.Hits.Select(h => (h.File, h.Place)));
        Assert.Equal(["Data\\New - Main.ba2 > c.wem"], r.NamesOnly);
        Assert.Equal(3, r.Archives);
        // the archive's own name
        File.Move(zip, Path.Combine(b.Dir, "OldCove-1.0.zip"));
        Assert.Contains(b.Run("OldCove", Path.Combine(b.Dir, "OldCove-1.0.zip")).Hits, h => h.File == "OldCove-1.0.zip");
    }

    [Fact]
    public void A_localized_plugin_is_searched_through_its_string_files_and_missing_ones_are_a_gap()
    {
        using var b = new Box();
        var plugin = b.Put("New.esm", Plug(Flags.Localized, Rec("MISC", 0x01000800, 0, Fld("FULL", [5, 0, 0, 0]))));
        var r = b.Run("Old Cove", plugin);
        Assert.Equal(ForbiddenVerdict.Incomplete, r.Verdict);
        Assert.Contains("its .strings, .dlstrings, .ilstrings files weren't found", Assert.Single(r.NotSearched).Why);

        static byte[] Dir(uint id, byte[] data) => [1, 0, 0, 0, .. BitConverter.GetBytes((uint)data.Length), .. BitConverter.GetBytes(id), 0, 0, 0, 0, .. data];
        b.Put("Strings\\New_en.strings", Dir(5, Z("The Old Cove Key")));
        b.Put("Strings\\New_en.dlstrings", Dir(6, [17, 0, 0, 0, .. Z("The Old Cove Key")]));
        Assert.Contains("its .ilstrings files weren't found", Assert.Single(b.Run("Old Cove", plugin).NotSearched).Why);
        b.Put("Strings\\New_en.ilstrings", new byte[8]);
        foreach (var input in new[] { plugin, b.In })
        {
            r = b.Run("Old Cove", input);
            Assert.Equal([("Strings\\New_en.dlstrings", "string 00000006"), ("Strings\\New_en.strings", "string 00000005")], r.Hits.Select(h => (h.File, h.Place)));
            Assert.Empty(r.NotSearched);
            Assert.Equal("The Old Cove Key", r.Hits[0].Excerpt);
        }
        // the same files in an archive beside the plugin count; another plugin's, or another folder's, don't
        b.Put("New - Main.ba2", Ba2CommandTests.Gnrl(new[] { "strings", "dlstrings", "ilstrings" }.Select(x => ("strings\\new_en." + x, new byte[8], Pack.Stored)).ToArray()));
        Directory.Delete(Path.Combine(b.In, "Strings"), true);
        Assert.Empty(b.Run("Old Cove").NotSearched);
        File.Delete(Path.Combine(b.In, "New - Main.ba2"));
        foreach (var x in new[] { "strings", "dlstrings", "ilstrings" }) { b.Put("Strings\\New_Patch_en." + x, new byte[8]); b.Put("old\\Strings\\New_en." + x, new byte[8]); }
        Assert.Equal("New.esm", Assert.Single(b.Run("Old Cove").NotSearched).File);
    }

    [Fact]
    public void An_allow_line_for_one_file_leaves_the_folder_name_forbidden_for_the_others()
    {
        using var b = new Box();
        b.Put("x.ba2", Ba2CommandTests.Gnrl((@"Scripts\OldCove\a.txt", U("x"), Pack.Stored), (@"Scripts\OldCove\b.txt", U("x"), Pack.Stored)));
        var r = b.Run("OldCove", allow: "Scripts/OldCove/a.txt");
        One(r, "x.ba2 > Scripts\\OldCove", "its name", "OldCove");
        Assert.Single(r.Allowed);
    }

    [Fact]
    public void A_path_is_found_with_either_slash_and_with_doubled_backslashes()
    {
        using var b = new Box();
        b.Put("a.json", U("{\"p\": \"C:\\\\Made\\\\Up\"} C:/made/up C:\\Made\\Up2 C:\\Made up"));
        Assert.Equal(3, b.Run("C:\\Made\\Up").Hits.Count);
        var r = b.Run("C:/Made/Up", allow: "C:\\Made\\Up2", whole: true);
        Assert.Equal(["line 1, column 8", "line 1, column 23"], r.Hits.Select(h => h.Place));
        r = b.Run("C:/Made/Up", allow: "\"C:/Made/Up\"");
        Assert.Single(r.Allowed);
        // a word written with doubled backslashes still matches the shorter field
        b.Put("New.esm", Plug(0, Rec("MISC", 0x01000800, 0, Fld("FULL", U("C:\\Made\\Up")))));
        Assert.Contains(b.Run("C:\\\\Made\\\\Up").Hits, h => h.Place == "MISC 01000800, FULL (name)");
    }

    [Fact]
    public void Archives_and_documents_under_another_name_are_gaps()
    {
        using var b = new Box();
        b.Put("Guide.docx", Zip(("word/document.xml", U("OldCove"))));
        b.Put("New.esm.bak", Plug(0));
        b.Put("note.txt", U("TES4Edit cleaned the oldcove plugin"));
        b.Put("Guide.pdf", U("%PDF-1.7 no zero byte here"));
        var r = b.Run("OldCove");
        Assert.Equal(["Guide.docx", "Guide.pdf", "New.esm.bak"], r.NotSearched.Select(g => g.File));
        One(r, "note.txt", "line 1, column 22", "OldCove");
    }

    [Fact]
    public void An_empty_folder_in_a_zip_is_searched_by_name_and_an_empty_zip_isnt_clean()
    {
        using var b = new Box();
        var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) { z.CreateEntry("Data/OldCove/"); z.CreateEntry("Data/a.txt"); }
        One(b.Run("OldCove", b.Put("a.zip", m.ToArray())), "Data\\OldCove", "its name", "OldCove");
        Assert.Contains("holds no files", b.Run("OldCove", b.Put("b.zip", Zip())).Problem);
        One(b.Run("OldCove", Path.GetDirectoryName(b.Sub("bare\\OldCove"))!), "OldCove", "its name", "OldCove");
    }

    [Fact]
    public void A_ba2_name_that_isnt_utf8_is_a_gap()
    {
        using var b = new Box();
        var ba2 = Ba2CommandTests.Gnrl(("textures\\caf#.txt", U("x"), Pack.Stored));
        ba2[Array.LastIndexOf(ba2, (byte)'#')] = 0xE9;
        b.Put("x.ba2", ba2);
        Assert.Contains("isn't stored as UTF-8", Assert.Single(b.Run("Café").NotSearched).Why);
    }

    [Fact]
    public void The_allow_list_hides_a_phrase_counts_it_and_names_lines_that_hid_nothing()
    {
        using var b = new Box();
        b.Put("CHANGELOG.md", U("Was OldCove before"));
        b.Put("a.txt", U("OldCove Isle and OldCove"));
        var r = b.Run("OldCove", allow: "OldCove Isle\nchange*.md | was oldcove\n# note\nnever here\n");
        One(r, "a.txt", "line 1, column 18", "OldCove");
        Assert.Equal(2, r.Allowed.Count);
        Assert.Equal(["never here"], r.UnusedAllow);
        Assert.Contains("1 hit in 1 file or folder, 2 hidden by the allow list", ForbiddenText.Summary(r));
        // a phrase much shorter than the word can never hold the hit
        Assert.Equal((3, 0), (b.Run("OldCove", allow: "i").Hits.Count, b.Run("OldCove", allow: "i").NotSearched.Count));
        // a file pattern keeps the phrase forbidden everywhere else
        Assert.Equal(3, b.Run("OldCove", allow: "other.md | OldCove").Hits.Count);
        Assert.Equal(ForbiddenVerdict.Clean, b.Run("OldCove", allow: "OldCove").Verdict);
    }

    [Fact]
    public void What_cant_be_read_is_listed_and_is_never_clean()
    {
        using var b = new Box();
        b.Put("big.txt", U(new string('x', 200)));
        b.Put("bad.pex", U("not a script"));
        b.Put("bad.ba2", U("not an archive"));
        b.Put("bad.zip", U("not a zip"));
        b.Put("cut.esm", Plug(0)[..^4]);
        b.Put("mesh.nif", new byte[20]);
        var r = b.Run("OldCove Isle", max: 100);
        Assert.Equal(["bad.ba2", "bad.pex", "bad.zip", "big.txt", "cut.esm"], r.NotSearched.Select(g => g.File));
        Assert.Equal(["mesh.nif"], r.NamesOnly);
        Assert.Equal(ForbiddenVerdict.Incomplete, r.Verdict);
        Assert.Equal("no forbidden text found, 5 items not searched, 1 file searched by name only", ForbiddenText.Summary(r));
        var lines = ForbiddenText.Lines(r, 2);
        Assert.Contains("  ... and 3 more (--max 0 lists them all)", lines);
        Assert.Contains("  1 file .nif, for example mesh.nif", lines);
    }

    [Fact]
    public void A_damaged_record_and_a_damaged_archive_entry_are_gaps_and_the_rest_is_searched()
    {
        using var b = new Box();
        b.Put("New.esm", Plug(0, Rec("MISC", 0x01000800, Flags.Compressed, [1, 2, 3, 4, 5, 6]), Rec("MISC", 0x01000801, 0, Fld("EDID", Z("OldCove_B")))));
        b.Put("x.ba2", Ba2CommandTests.Gnrl((i, n) => i == 0 ? n + 9 : n, ("a.txt", U("some text"), Pack.Zlib), ("b.txt", U("OldCove"), Pack.Zlib)));
        var r = b.Run("OldCove_B\nOldCove", allow: "OldCove Author");
        Assert.Equal(["New.esm", "New.esm", "x.ba2 > b.txt"], r.Hits.Select(h => h.File));
        Assert.Equal(["New.esm", "x.ba2 > a.txt"], r.NotSearched.Select(g => g.File));
        Assert.Contains("MISC 01000800", r.NotSearched[0].Why);
    }

    [Fact]
    public void Lists_and_inputs_that_cant_be_used_say_why()
    {
        using var b = new Box();
        Assert.Contains("holds no files", b.Run("OldCove").Problem);
        b.Put("a.txt", U("x"));
        Assert.Contains("holds no words", b.Run("# only a note\n").Problem);
        Assert.Contains("needs a phrase", b.Run("OldCove", allow: "a.txt |").Problem);
        Assert.Contains("no file or folder", b.Run("OldCove", input: Path.Combine(b.Dir, "gone.zip")).Problem);
        var bad = b.Put("bad.zip", U("not a zip"));
        var r = b.Run("OldCove", input: bad);
        Assert.Equal(ForbiddenVerdict.CannotRun, r.Verdict);
        Assert.NotEqual("", ForbiddenText.Summary(r));
        Assert.StartsWith("the archive bad.zip can't be read: ", ForbiddenText.Summary(r));
    }

    [Fact]
    public void The_words_file_inside_the_searched_folder_isnt_its_own_hit()
    {
        using var b = new Box();
        b.Put("a.txt", U("x"));
        var words = b.Put("words.txt", U("OldCove"));
        var r = ForbiddenText.Run(new(b.In, words, b.Sub("work")));
        Assert.Equal(ForbiddenVerdict.Clean, r.Verdict);
        Assert.Equal(["words.txt"], r.LeftOut);
    }

    [Fact]
    public void Json_holds_the_whole_result_and_printed_text_is_escaped()
    {
        using var b = new Box();
        b.Put("a.txt", U("x\u202EOldCove"));
        var r = b.Run("OldCove");
        Assert.Contains(ForbiddenText.Lines(r, 0), l => l.Contains("\\u202eOldCove"));
        using var doc = System.Text.Json.JsonDocument.Parse(ForbiddenText.Json(r).ToJsonString());
        var o = JsonShape.Exactly(doc.RootElement, "root", "input:string", "result:string", "error:string?", "words:array", "hits:array", "allowed:array",
            "unusedAllow:array", "notSearched:array", "namesOnly:array", "leftOut:array", "searched:object");
        Assert.Equal("found", o.GetProperty("result").GetString());
        JsonShape.Exactly(o.GetProperty("hits")[0], "hit", "file:string", "place:string", "word:string", "text:string");
    }

    // ---- the command line (ForbiddenTextCommand.cs) ----

    [Fact]
    public void The_command_searches_a_zip_with_its_options_and_sets_the_exit_code()
    {
        using var b = new Box();
        var zip = b.Put("NewCove-1.0.zip", Zip(("New.esm", Plug(0, Rec("MISC", 0x01000800, 0, Fld("FULL", Z("OldCove Key"))))), ("CHANGELOG.md", U("Renamed from OldCove"))));
        var words = b.List("words.txt", "# old names\nOldCove\n");
        var (code, stdout, stderr) = ExeTests.RunSplit("forbidden-text", zip, "--words", words);
        Assert.True(code == 1, stdout + stderr);
        Assert.Contains("CHANGELOG.md: line 1, column 14: \"OldCove\" in \"Renamed from OldCove\"", stdout);
        Assert.EndsWith("RESULT: FAIL (3 hits in 2 files or folders)", stdout.TrimEnd());

        var allow = b.List("allow.txt", "CHANGELOG.md | Renamed from OldCove\nOldCove Author");
        (code, stdout, _) = ExeTests.RunSplit("forbidden-text", zip, "--words", words, "--allow", allow, "--max", "0");
        Assert.Equal(1, code);
        Assert.EndsWith("RESULT: FAIL (1 hit in 1 file or folder, 2 hidden by the allow list)", stdout.TrimEnd());
        (code, stdout, stderr) = ExeTests.RunSplit("forbidden-text", zip, "--words", b.List("lower.txt", "oldcove"), "--match-case");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("RESULT: OK (no forbidden text found)", stdout);
        (code, _, _) = ExeTests.RunSplit("forbidden-text", zip, "--words", b.List("part.txt", "OldCov"), "--whole-word");
        Assert.Equal(0, code);

        (code, stdout, _) = ExeTests.RunSplit("forbidden-text", zip, "--words", words, "--json");
        Assert.Equal(1, code);
        using var doc = System.Text.Json.JsonDocument.Parse(stdout);
        var o = JsonShape.Exactly(doc.RootElement, "root", "tool:string", "version:string", "input:string", "result:string", "error:string?", "words:array", "hits:array",
            "allowed:array", "unusedAllow:array", "notSearched:array", "namesOnly:array", "leftOut:array", "searched:object");
        Assert.Equal(3, o.GetProperty("hits").GetArrayLength());

        // a document that isn't opened could hold the word, so the result is never OK
        (code, stdout, _) = ExeTests.RunSplit("forbidden-text", b.Put("Guide.pdf", U("%PDF-1.4")), "--words", words);
        Assert.Equal(2, code);
        Assert.Contains("RESULT: NOT ALL SEARCHED (no forbidden text found, 1 item not searched)", stdout);
    }

    [Fact]
    public void The_command_refuses_what_it_cant_use()
    {
        using var b = new Box();
        var file = b.Put("a.txt", U("fine"));
        var words = b.List("words.txt", "OldCove");
        void Refused(string message, params string[] args)
        {
            var (c, o, e) = ExeTests.RunSplit(["forbidden-text", .. args]);
            Assert.True(c == 2, $"{string.Join(' ', args)}: exit {c}\n{o}{e}");
            Assert.Contains(message, e + o);
            Assert.Contains("RESULT: CANNOT CHECK (", o);
        }
        Refused("needs a release, folder, plugin or file");
        Refused("needs the words to look for", file);
        Refused("there is no such file or folder", Path.Combine(b.Dir, "gone.zip"), "--words", words);
        Refused("can't use --words", file, "--words", Path.Combine(b.Dir, "gone.txt"));
        Refused("can't use --allow", file, "--words", words, "--allow", Path.Combine(b.Dir, "gone.txt"));
        Refused("holds no words", file, "--words", b.List("empty.txt", "# nothing\n"));
        Refused("searches one input", file, words, "--words", words);
        Refused("--words is given twice", file, "--words", words, "--words", words);
        Refused("--max needs a whole number", file, "--words", words, "--max", "-1");
        // the log never goes over a file the run reads, nor into the folder it searches
        Refused("the --words file", file, "--words", words, "--log", words);
        Assert.Equal("OldCove", File.ReadAllText(words));
        Refused("inside the folder to search", b.In, "--words", words, "--log", Path.Combine(b.In, "log.txt"));
        Assert.False(File.Exists(Path.Combine(b.In, "log.txt")));
    }
}
