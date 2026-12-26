// The byte compare (ByteDiff.cs, ByteDiffLinks.cs) on made-up plugins put together byte by byte here, so each test says
// exactly which number is stored where: two builds of a plugin, and records copied under new FormIDs. New in 0.37.1.
using System.Text;
using System.Text.Json;
using Xunit;

namespace SfModCheck.Tests;

public class ByteDiffTests
{
    // ---- a plugin from parts ----

    sealed record Rec(string Sig, uint Id, params (string Sig, byte[] Data)[] Fields)
    {
        public uint Flags { get; init; }
        public ushort FormVersion { get; init; } = 582;
        public uint Stamp { get; init; }
        public bool Packed { get; init; }
        public System.IO.Compression.CompressionLevel Level { get; init; } = System.IO.Compression.CompressionLevel.Optimal;

        public byte[] Bytes()
        {
            var body = Fields.SelectMany(f => Field(f.Sig, f.Data)).ToArray();
            if (Packed)
            {
                var z = new MemoryStream();
                z.Write(U32((uint)body.Length));
                using (var s = new System.IO.Compression.ZLibStream(z, Level, leaveOpen: true)) s.Write(body);
                body = z.ToArray();
            }
            return [.. Sig4(Sig), .. U32((uint)body.Length), .. U32(Flags | (Packed ? SfModCheck.Flags.Compressed : 0)), .. U32(Id), .. U32(Stamp), .. U16(FormVersion), 0, 0, .. body];
        }
    }

    static byte[] Sig4(string s) => Encoding.ASCII.GetBytes(s);
    static byte[] U32(uint v) => BitConverter.GetBytes(v);
    static byte[] U16(ushort v) => BitConverter.GetBytes(v);
    static byte[] Text(string s) => Encoding.ASCII.GetBytes(s + "\0");
    static byte[] Field(string sig, byte[] d) => [.. Sig4(sig), .. U16((ushort)d.Length), .. d];
    static byte[] Group(uint label, int type, params byte[][] kids)
    {
        var body = kids.SelectMany(k => k).ToArray();
        return [.. Sig4("GRUP"), .. U32((uint)body.Length + 24), .. U32(label), .. BitConverter.GetBytes(type), .. new byte[8], .. body];
    }
    static byte[] Top(string sig, params Rec[] recs) => Group(BitConverter.ToUInt32(Sig4(sig)), 0, recs.Select(r => r.Bytes()).ToArray());

    static Rec Kw(uint id, string edid) => new("KYWD", id, ("EDID", Text(edid)));
    static Rec List(uint id, string edid, params uint[] links) => new("FLST", id, [("EDID", Text(edid)), .. links.Select(l => ("LNAM", U32(l)))]);
    static Rec Misc(uint id, string edid, uint value, params uint[] keywords) => new("MISC", id,
        ("EDID", Text(edid)), ("KSIZ", U32((uint)keywords.Length)), ("KWDA", keywords.SelectMany(U32).ToArray()), ("DATA", [.. U32(value), .. BitConverter.GetBytes(1.5f)]));

    sealed class Files : Sandbox
    {
        public string Write(string folder, string name, uint flags, string[] masters, params byte[][] groups)
        {
            byte[] h = [.. Field("HEDR", [.. BitConverter.GetBytes(0.96f), .. U32(1), .. U32(0x900)]), .. Field("CNAM", Text("test")), .. masters.SelectMany(m => Field("MAST", Text(m)))];
            var path = Path.Combine(Sub(folder), name);
            File.WriteAllBytes(path, [.. Sig4("TES4"), .. U32((uint)h.Length), .. U32(flags), .. U32(0), .. U32(0), .. U16(582), 0, 0, .. h, .. groups.SelectMany(g => g)]);
            return path;
        }

        /// <summary>Two full masters (BdOne.esm, BdTwo.esm) the test plugins name; only their headers are ever read.</summary>
        public Files()
        {
            Write("masters", "BdOne.esm", 1, []);
            Write("masters", "BdTwo.esm", 1, []);
        }

        RawHeader? Master(string name) => Path.Combine(Dir, "masters", name) is var p && File.Exists(p) ? RawHeader.Read(p) : null;

        public ByteDiffResult Builds(string a, string b) => ByteDiff.Run(new ByteDiffSettings(a, b, Master));
        public ByteDiffResult Copies(string a, string b, string prefix = "New_", bool only = false, params (string, string)[] pairs) =>
            ByteDiff.Run(new ByteDiffSettings(a, b, Master) { Copies = true, Prefix = prefix, Pairs = pairs, OnlyPairs = only });
    }

    static string Show(ByteDiffResult r) => string.Join("\n", ByteDiff.Lines(r, 0)) + "\nRESULT: " + ByteDiff.Summary(r);
    static readonly string[] OneTwo = ["BdOne.esm", "BdTwo.esm"];

    /// <summary>A build: full plugin on both masters (own records at index 02).</summary>
    static string Build(Files f, string folder, params byte[][] groups) => f.Write(folder, "BdMod.esm", 1, OneTwo, groups);

    // ---- two builds ----

    [Fact]
    public void Identical_files_say_so_and_count_the_records()
    {
        using var f = new Files();
        var r = f.Builds(Build(f, "a", Top("KYWD", Kw(0x02000800, "K1"))), Build(f, "b", Top("KYWD", Kw(0x02000800, "K1"))));
        Assert.True(r is { FilesIdentical: true, Complete: true, ContentDiffers: false, LayoutDiffers: false }, Show(r));
        Assert.Equal("identical files, 1 record", ByteDiff.Summary(r));
    }

    /// <summary>A record stored twice is compared once, which only matters when the files differ.</summary>
    [Fact]
    public void Identical_files_with_a_record_stored_twice_are_identical()
    {
        using var f = new Files();
        string With(string folder, string second) => Build(f, folder, Top("KYWD", Kw(0x02000800, "K1"), Kw(0x02000800, second)));
        var r = f.Builds(With("a", "K1"), With("b", "K1"));
        Assert.True(r is { FilesIdentical: true, Complete: true }, Show(r));
        r = f.Builds(With("a", "K1"), With("c", "K2"));
        Assert.True(r is { FilesIdentical: false, Complete: false }, Show(r));
        Assert.Contains("more than once", Show(r));
    }

    [Fact]
    public void A_build_names_the_changed_added_and_removed_subrecords_and_prints_no_value()
    {
        using var f = new Files();
        var a = Build(f, "a", Top("MISC", Misc(0x02000800, "Thing", 11111)), Top("FLST", List(0x02000801, "L", 0x800, 0x801), List(0x02000802, "Gone", 0x800)));
        var changed = Misc(0x02000800, "Thing", 22222);
        var b = Build(f, "b", Top("MISC", changed with { Fields = [changed.Fields[0], ("FULL", Text("SecretName")), .. changed.Fields[1..]] }), Top("FLST", List(0x02000801, "L", 0x800), List(0x02000803, "Came", 0x800)));
        var r = f.Builds(a, b);
        var text = Show(r);
        Assert.Contains("  DIFFERS  MISC 000800:BdMod.esm Thing\n    added    FULL  at 12, 11 bytes\n", text);
        Assert.Matches(@"\n    changed  DATA  at \d+ -> \d+, 8 bytes, from byte 0\n", text);
        Assert.Contains("  DIFFERS  FLST 000801:BdMod.esm L\n    removed  LNAM  at 18, 4 bytes\n", text);
        Assert.Contains("  ADDED  FLST 000803:BdMod.esm Came\n  REMOVED  FLST 000802:BdMod.esm Gone\n", text);
        Assert.DoesNotContain("SecretName", text + ByteDiff.Json(r).ToJsonString());
        Assert.DoesNotContain("22222", text + ByteDiff.Json(r).ToJsonString());
        Assert.EndsWith("RESULT: 2 records compared, 0 with no difference found, 2 differ; 1 added; 1 removed", text);
        Assert.True(r.ContentDiffers && r.Complete);
    }

    [Fact]
    public void A_reordered_master_list_is_no_difference_when_the_links_follow_it()
    {
        using var f = new Files();
        var a = f.Write("a", "BdMod.esm", 1, ["BdOne.esm", "BdTwo.esm"], Top("FLST", List(0x02000800, "L", 0x00000801, 0x01000802, 0x02000800)));
        var b = f.Write("b", "BdMod.esm", 1, ["BdTwo.esm", "BdOne.esm"], Top("FLST", List(0x02000800, "L", 0x01000801, 0x00000802, 0x02000800)));
        var r = f.Builds(a, b);
        Assert.True(r is { Differ: 0, MappedLinks: 2, NotMapped: 0, Complete: true }, Show(r));
        Assert.Contains("masters reordered", Show(r));

        // the same bytes in the record, but the numbers now name other records
        var c = f.Write("c", "BdMod.esm", 1, ["BdTwo.esm", "BdOne.esm"], Top("FLST", List(0x02000800, "L", 0x00000801, 0x01000802, 0x02000800)));
        r = f.Builds(a, c);
        Assert.Equal(1, r.Differ);
        Assert.Contains("link at byte 0: 000801:bdone.esm -> 000801:bdtwo.esm", Show(r));
    }

    [Fact]
    public void A_renumbered_record_is_listed_and_links_that_follow_it_are_no_difference()
    {
        using var f = new Files();
        var a = Build(f, "a", Top("KYWD", Kw(0x02000801, "K")), Top("MISC", Misc(0x02000810, "Good", 5, 0x02000801), Misc(0x02000811, "Stale", 5, 0x02000801)));
        var b = Build(f, "b", Top("KYWD", Kw(0x02000901, "K")), Top("MISC", Misc(0x02000810, "Good", 5, 0x02000901), Misc(0x02000811, "Stale", 5, 0x02000801)));
        var r = f.Builds(a, b);
        Assert.Contains("  RENUMBERED  KYWD 000801:BdMod.esm -> 000901:BdMod.esm K", Show(r));
        var rec = Assert.Single(r.Records);
        Assert.Equal("Stale", rec.NewEditorId);   // its bytes are equal, and it still names the old number
        Assert.Contains("link at byte 0: 000801:BdMod.esm -> 000801:BdMod.esm (expected 000901:BdMod.esm)", Show(r));
        Assert.Equal(1, r.MappedLinks);
    }

    [Fact]
    public void Compression_order_stamps_and_form_version_are_reported_apart_from_content()
    {
        using var f = new Files();
        var big = List(0x02000801, "L", Enumerable.Range(0x800, 60).Select(i => (uint)i).ToArray());
        var a = Build(f, "a", Top("KYWD", Kw(0x02000802, "A"), Kw(0x02000803, "B"), Kw(0x02000804, "C")), Top("FLST", big, big with { Id = 0x02000805, Packed = true }));
        var b = Build(f, "b",
            Top("FLST", big with { Packed = true }, big with { Id = 0x02000805, Packed = true, Level = System.IO.Compression.CompressionLevel.NoCompression }),
            Top("KYWD", Kw(0x02000804, "C") with { Stamp = 7 }, Kw(0x02000802, "A"), Kw(0x02000803, "B") with { FormVersion = 576 }));
        var r = f.Builds(a, b);
        var text = Show(r);
        Assert.True(r is { Differ: 0, ContentDiffers: false, LayoutDiffers: true, Complete: true }, text);
        Assert.Contains("form version 582 -> 576 in 1 record\n", text);
        Assert.Contains("version control bytes differ in 1 record\n", text);
        Assert.Contains("1 record compressed only in the new file\n", text);
        Assert.Contains("1 record compressed to other bytes with the same data\n", text);
        Assert.Contains("top-level groups in another order: KYWD FLST\n", text);
        Assert.Contains("-> FLST KYWD\n", text);
        Assert.Contains("1 record or block in another order inside a group\n", text);
        Assert.EndsWith("RESULT: 5 records compared, 5 with no difference found, 0 differ; group or record order differs", text);
    }

    [Fact]
    public void A_subrecord_at_another_place_in_the_record_is_a_move()
    {
        using var f = new Files();
        var r = f.Builds(Build(f, "a", Top("FLST", List(0x02000800, "L", 0x801, 0x802, 0x803))), Build(f, "b", Top("FLST", List(0x02000800, "L", 0x802, 0x803, 0x801))));
        var c = Assert.Single(Assert.Single(r.Records).Changes);
        Assert.Equal(("moved", "LNAM"), (c.Raw.Kind, c.Raw.Sig));
    }

    static byte[] Cells(uint cellOfRef, uint refFlags = 0, bool packed = false)
    {
        Rec Cell(uint id) => new("CELL", id, ("EDID", Text($"C{id & 0xF}")), ("DATA", [1, 0])) { Packed = packed };
        var one = new Rec("REFR", 0x02000820, ("NAME", U32(0x00000801)), ("DATA", new byte[24])) { Flags = refFlags };
        byte[] Under(uint id) => id == cellOfRef ? Group(id, 6, Group(id, 9, one.Bytes())) : [];
        return Group(BitConverter.ToUInt32(Sig4("CELL")), 0, Group(0, 2, Group(0, 3, Cell(0x02000811).Bytes(), Under(0x02000811), Cell(0x02000812).Bytes(), Under(0x02000812))));
    }

    [Fact]
    public void A_reference_moved_to_another_cell_is_a_difference()
    {
        using var f = new Files();
        var r = f.Builds(Build(f, "a", Cells(0x02000811)), Build(f, "b", Cells(0x02000812)));
        Assert.Equal("REFR", Assert.Single(r.Records).Sig);
        Assert.Contains("sits under: cell 000811:BdMod.esm, temporary -> cell 000812:BdMod.esm, temporary", Show(r));
    }

    [Theory]
    [InlineData(0u, false)]
    [InlineData(SfModCheck.Flags.Deleted, false)]
    [InlineData(0u, true)]
    public void Links_are_found_in_cells_with_children_and_in_deleted_and_compressed_records(uint refFlags, bool packed)
    {
        using var f = new Files();
        var a = f.Write("a", "BdMod.esm", 1, ["BdOne.esm", "BdTwo.esm"], Cells(0x02000811, refFlags, packed));
        var b = f.Write("b", "BdMod.esm", 1, ["BdTwo.esm", "BdOne.esm"], Cells(0x02000811, refFlags, packed));
        var r = f.Builds(a, b);
        Assert.True(r.NotMapped == 0 && r.Differ == 1, Show(r));   // the reference's base has the same number and is another record
        Assert.Contains("link at byte 0: 000801:bdone.esm -> 000801:bdtwo.esm", Show(r));
    }

    // ---- records copied under new FormIDs ----

    /// <summary>The original (full, on both masters, own index 02) and a light plugin with the copies (own index FE000).</summary>
    static (string Old, string New) Pair(Files f, byte[][] old, byte[][] copy, params string[] masters) =>
        (f.Write("old", "BdOrig.esm", 1, OneTwo, old), f.Write("new", "BdCopy.esm", 0x101, masters.Length == 0 ? ["BdTwo.esm"] : masters, copy));

    [Fact]
    public void A_copy_under_a_new_FormID_with_its_links_renumbered_is_no_difference()
    {
        using var f = new Files();
        // the copy drops the first master, so BdTwo.esm goes from index 01 to 00
        var (o, n) = Pair(f,
            [Top("KYWD", Kw(0x02000801, "K")), Top("MISC", Misc(0x02000810, "Thing", 5, 0x02000801, 0x01000805), Misc(0x02000811, "Left", 1))],
            [Top("KYWD", Kw(0xFE000A01, "New_K")), Top("MISC", Misc(0xFE000A10, "New_Thing", 5, 0xFE000A01, 0x00000805), Misc(0xFE000A11, "Own", 1))]);
        var r = f.Copies(o, n);
        Assert.True(r is { Compared: 2, Differ: 0, MappedLinks: 2, NotMapped: 0, Complete: true, ContentDiffers: false }, Show(r));
        Assert.Contains("  NO ORIGINAL  MISC 000A11:BdCopy.esm Own\n  NO COPY  MISC 000811:BdOrig.esm Left\n", Show(r));
    }

    [Fact]
    public void A_copy_that_still_names_the_original_is_a_difference()
    {
        using var f = new Files();
        var (o, n) = Pair(f,
            [Top("KYWD", Kw(0x02000801, "K")), Top("MISC", Misc(0x02000810, "Thing", 5, 0x02000801))],
            [Top("KYWD", Kw(0xFE000A01, "New_K")), Top("MISC", Misc(0xFE000A10, "New_Thing", 5, 0x01000801))], "BdTwo.esm", "BdOrig.esm");
        File.Copy(o, Path.Combine(f.Dir, "masters", "BdOrig.esm"));
        var r = f.Copies(o, n);
        Assert.Equal(1, r.Differ);
        Assert.Contains("link at byte 0: 000801:BdOrig.esm -> 000801:bdorig.esm (expected 000A01:BdCopy.esm)", Show(r));
    }

    [Fact]
    public void A_number_that_looks_like_a_FormID_is_not_mapped()
    {
        using var f = new Files();
        byte[][] old = [Top("KYWD", Kw(0x02000801, "K")), Top("MISC", Misc(0x02000810, "Thing", 0x02000801))];
        var (o, same) = Pair(f, old, [Top("KYWD", Kw(0xFE000A01, "New_K")), Top("MISC", Misc(0xFE000A10, "New_Thing", 0x02000801))]);
        Assert.Equal(0, f.Copies(o, same).Differ);   // a value kept as it is stays equal

        var (_, moved) = Pair(f, old, [Top("KYWD", Kw(0xFE000A01, "New_K")), Top("MISC", Misc(0xFE000A10, "New_Thing", 0xFE000A01))]);
        var c = Assert.Single(Assert.Single(f.Copies(o, moved).Records).Changes);
        Assert.Equal(("DATA", 0, 1), (c.Raw.Sig, c.Links.Count, c.LookAlikes));
        Assert.Contains("1 number here looks like a renumbered FormID, but not in a link field", Show(f.Copies(o, moved)));
    }

    [Fact]
    public void Given_pairs_come_first_and_can_be_the_only_ones()
    {
        using var f = new Files();
        var (o, n) = Pair(f,
            [Top("KYWD", Kw(0x02000801, "K"), Kw(0x02000802, "K2")), Top("MISC", Misc(0x02000810, "Thing", 5, 0x02000801, 0x02000802))],
            [Top("KYWD", Kw(0xFE000A01, "Renamed"), Kw(0xFE000A02, "New_K2")), Top("MISC", Misc(0xFE000A10, "Other", 5, 0xFE000A01, 0xFE000A02))]);
        Assert.Equal(1, f.Copies(o, n).Compared);   // only New_K2 follows the prefix rule
        var r = f.Copies(o, n, pairs: [("K", "Renamed"), ("000810:BdOrig.esm", "Other")]);
        Assert.True(r is { Compared: 3, Differ: 0, Complete: true }, Show(r));

        // only the given pair is compared, and its link to a copy the prefix rule knows is still expected there
        r = f.Copies(o, n, only: true, pairs: [("Thing", "Other")]);
        Assert.Equal((1, 1), (r.Compared, r.Differ));
        var link = Assert.Single(Assert.Single(Assert.Single(r.Records).Changes).Links);
        Assert.Equal((0L, "000A01:BdCopy.esm"), (link.Offset, link.New));
    }

    [Fact]
    public void A_pair_that_can_t_be_compared_is_listed_and_the_result_is_not_complete()
    {
        using var f = new Files();
        var (o, n) = Pair(f, [Top("KYWD", Kw(0x02000801, "K"), Kw(0x02000802, "K"))], [Top("MISC", Misc(0xFE000A10, "M", 5))]);
        var r = f.Copies(o, n, pairs: [("Nowhere", "M"), ("K", "M"), ("000801:BdOrig.esm", "M")]);
        Assert.False(r.Complete);
        Assert.Equal(["BdOrig.esm has no record Nowhere", "BdOrig.esm has 2 records named K; give the FormID, such as 000801:BdOrig.esm",
                      "000801:BdOrig.esm is a KYWD and M is a MISC, so they weren't compared"], r.Problems);
        Assert.EndsWith("; 3 things not compared", ByteDiff.Summary(r));
    }

    [Fact]
    public void A_record_copied_inside_one_plugin_is_compared_with_its_original()
    {
        using var f = new Files();
        var p = Build(f, "a", Top("KYWD", Kw(0x02000801, "K")), Top("MISC", Misc(0x02000810, "Thing", 5, 0x02000801), Misc(0x02000811, "New_Thing", 6, 0x02000801)));
        var r = f.Copies(p, p);
        var c = Assert.Single(Assert.Single(r.Records).Changes);
        Assert.True(c.Raw.Sig == "DATA" && c.Links.Count == 0 && r.Compared == 1, Show(r));
    }

    [Fact]
    public void A_copy_into_a_master_of_the_original_s_plugin_names_the_same_records()
    {
        using var f = new Files();
        var n = f.Write("new", "BdTwo.esm", 1, [], Top("KYWD", Kw(0x801, "K")), Top("MISC", Misc(0x810, "New_Thing", 5, 0x801)));
        var o = f.Write("old", "BdOrig.esm", 1, OneTwo, Top("MISC", Misc(0x02000810, "Thing", 5, 0x01000801)));
        var r = f.Copies(o, n);
        Assert.True(r is { Compared: 1, Differ: 0, MappedLinks: 1 }, Show(r));

        // Old's override of New's own record is that record, not an original of it
        o = f.Write("old2", "BdOrig.esm", 1, OneTwo, Top("MISC", Misc(0x01000810, "New_Thing", 5), Misc(0x02000811, "New_Thing", 6)));
        r = f.Copies(o, n, prefix: "");
        Assert.True(r.Compared == 1 && r.Records.Single().Old == "000811:BdOrig.esm", Show(r));
    }

    [Fact]
    public void Two_versions_of_one_file_pair_by_name_and_twins_in_one_plugin_do_not_stop_the_compare()
    {
        using var f = new Files();
        // the FormIDs moved up by one, so a compare of builds would pair B with A's number
        var a = Build(f, "a", Top("MISC", Misc(0x02000801, "A", 1), Misc(0x02000802, "B", 2), Misc(0x02000804, "Same", 4)));
        var b = Build(f, "b", Top("MISC", Misc(0x02000802, "A", 1), Misc(0x02000803, "B", 2), Misc(0x02000804, "Same", 4)));
        var r = f.Copies(a, b, prefix: "");
        Assert.True(r is { Compared: 3, Differ: 0, Complete: true }, Show(r));

        var twins = Build(f, "c", Top("MISC", Misc(0x02000801, "Thing", 1), Misc(0x02000802, "Thing", 2)));
        r = f.Copies(twins, twins, prefix: "");
        Assert.Equal((2, 2), (r.Compared, r.Differ));
    }

    [Fact]
    public void A_copy_whose_original_is_taken_or_not_clear_is_not_compared_and_says_so()
    {
        using var f = new Files();
        var (o, n) = Pair(f, [Top("MISC", Misc(0x02000801, "Thing", 5), Misc(0x02000802, "Twin", 5), Misc(0x02000803, "Twin", 5))],
                             [Top("MISC", Misc(0xFE000A01, "Other", 5), Misc(0xFE000A02, "New_Thing", 6), Misc(0xFE000A03, "New_Twin", 5))]);
        var r = f.Copies(o, n, pairs: [("Thing", "Other")]);
        Assert.Equal(["MISC 000A02:BdCopy.esm New_Thing: its original 000801:BdOrig.esm is already paired with 000A01:BdCopy.esm; compare it by itself",
                      "MISC 000A03:BdCopy.esm New_Twin: 2 records of BdOrig.esm have its original's name; give the pair by FormID"], r.Problems);
        Assert.Empty(r.OnlyNew);
        Assert.False(r.Complete);
    }

    // ---- what isn't known ----

    [Fact]
    public void Two_records_Mutagen_reads_under_one_FormID_are_compared_without_mapping()
    {
        using var f = new Files();
        // 05 is past the end of the master list, so Mutagen reads 05000810 as the plugin's own 000810
        byte[][] Groups(uint k) => [Top("MISC", Misc(0x02000810, "A", 5, k), Misc(0x05000810, "B", 5, k))];
        var a = f.Write("a", "BdMod.esm", 1, OneTwo, Groups(0x801));
        var b = f.Write("b", "BdMod.esm", 1, ["BdTwo.esm", "BdOne.esm"], Groups(0x01000801));
        var r = f.Builds(a, b);
        Assert.Equal(2, r.Compared);
        Assert.Equal(2, r.Records.Count(x => x.NotMapped.Any(m => m.Why.Contains("Mutagen reads two records under its FormID"))));   // neither is guessed at
    }

    [Fact]
    public void A_subrecord_whose_links_can_t_be_placed_is_said_to_be_compared_without_mapping()
    {
        using var f = new Files();
        Rec Odd(uint id, string edid) => new("FLST", id, ("EDID", Text(edid)), ("ZZZZ", U32(0x02000801)));
        var (o, n) = Pair(f, [Top("FLST", Odd(0x02000810, "L"), List(0x02000811, "L2", 0x01000801))], [Top("FLST", Odd(0xFE000A10, "New_L"), List(0xFE000A11, "New_L2", 0x00000801))]);
        var r = f.Copies(o, n);
        Assert.Contains("compared without mapping links: 2 subrecords.", Show(r));
        Assert.Contains("FLST ZZZZ  BdOrig.esm: ", Show(r));
        Assert.Equal((2, 0, 1), (r.Compared, r.Differ, r.MappedLinks));   // the record beside it is still mapped
        Assert.EndsWith("2 subrecords compared without mapping links", ByteDiff.Summary(r));
    }

    [Fact]
    public void A_missing_master_a_damaged_record_and_a_file_that_is_no_plugin_are_never_a_clean_result()
    {
        using var f = new Files();
        var (o, n) = Pair(f, [Top("KYWD", Kw(0x02000801, "K"))], [Top("KYWD", Kw(0xFE000A01, "New_K"))], "BdNotThere.esm");
        var r = f.Copies(o, n);
        Assert.False(r.Complete);
        Assert.Contains("master BdNotThere.esm wasn't found", Show(r));

        var cut = Kw(0x02000801, "K") with { Fields = [("EDID", Text("K")), ("KNAM", new byte[4])] };
        var good = Build(f, "a", Top("KYWD", cut));
        var bytes = File.ReadAllBytes(good);
        bytes[^6] = 0x40;   // KNAM says 64 bytes, and 4 are left
        var bad = Path.Combine(f.Sub("b"), "BdMod.esm");
        File.WriteAllBytes(bad, bytes);
        r = f.Builds(good, bad);
        Assert.False(r.Complete);
        Assert.Contains("the new file's copy can't be split into subrecords", Show(r));
        Assert.StartsWith("0 records compared, 0 with no difference found, 0 differ; 1 thing not compared", ByteDiff.Summary(r));

        File.WriteAllText(bad, "not a plugin at all, only text");
        r = f.Builds(good, bad);
        Assert.False(r.Complete);
        Assert.StartsWith("CANNOT CHECK (", ByteDiff.Summary(r));
    }

    [Fact]
    public void A_cut_list_says_so_and_the_JSON_has_every_key_and_row()
    {
        using var f = new Files();
        var ids = Enumerable.Range(0x800, 5).Select(i => (uint)i | 0x02000000).ToArray();
        var r = f.Builds(Build(f, "a", Top("MISC", ids.Select(i => Misc(i, "M" + i, 1)).ToArray())), Build(f, "b", Top("MISC", ids.Select(i => Misc(i, "M" + i, 2)).ToArray())));
        var lines = ByteDiff.Lines(r, 2).ToList();
        Assert.Equal(2, lines.Count(l => l.StartsWith("  DIFFERS")));
        Assert.Contains("  ... and 3 more (--max 0 lists all)", lines);

        using var doc = JsonDocument.Parse(ByteDiff.Json(r).ToJsonString());
        var o = JsonShape.Exactly(doc.RootElement, "result", "old:string", "new:string", "mode:string", "complete:bool", "error:string?", "files_identical:bool",
            "content_differs:bool", "layout_differs:bool", "problems:array", "compared:number", "differ:number", "master_types:array", "header:array", "header_bytes:array", "added:array",
            "removed:array", "renumbered:array", "records:array", "mapped_links:number", "apart:object");
        Assert.Equal(5, o.GetProperty("records").GetArrayLength());
        var rec = JsonShape.Exactly(o.GetProperty("records")[0], "record", "type:string", "old:string", "new:string", "old_editor_id:string", "new_editor_id:string",
            "differs:bool", "header:array", "changes:array", "not_mapped:array");
        JsonShape.Exactly(rec.GetProperty("changes")[0], "change", "kind:string", "signature:string", "old_offset:number", "new_offset:number", "old_size:number",
            "new_size:number", "first_difference:number", "links:array", "other_bytes:number", "look_alikes:number", "not_mapped:string?");
    }

    // ---- the command line ----

    static (int Code, string Out, string Err) Diff(Files f, string a, string b, params string[] more) =>
        ExeTests.RunSplit(["diff", a, b, "--data", Path.Combine(f.Dir, "masters"), "--quiet", .. more]);

    [Fact]
    public void Exe_raw_compares_two_builds_and_the_exit_code_says_whether_content_differs()
    {
        using var f = new Files();
        var ids = Enumerable.Range(0x800, 3).Select(i => (uint)i | 0x02000000).ToArray();
        var a = Build(f, "a", Top("MISC", ids.Select(i => Misc(i, "M" + i, 1)).ToArray()), Top("KYWD", Kw(0x02000900, "K")));
        var b = Build(f, "b", Top("MISC", ids.Select(i => Misc(i, "M" + i, 2)).ToArray()), Top("KYWD", Kw(0x02000900, "K")));
        var restamped = Build(f, "c", Top("MISC", ids.Select(i => Misc(i, "M" + i, 1) with { Stamp = 7 }).ToArray()), Top("KYWD", Kw(0x02000900, "K")));

        var r = Diff(f, a, b, "--raw");
        Assert.Equal((1, "RESULT: DIFFERENCES (4 records compared, 1 with no difference found, 3 differ)"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.Equal(3, r.Out.Split("  DIFFERS  MISC").Length - 1);
        r = Diff(f, a, b, "--raw", "--max", "1");
        Assert.Equal(1, r.Out.Split("  DIFFERS  MISC").Length - 1);
        Assert.Contains("... and 2 more (--max 0 lists all)", r.Out);
        r = Diff(f, a, b, "--raw", "--type", "kywd");
        Assert.Equal((0, "RESULT: NO DIFFERENCES (1 record compared, 1 with no difference found, 0 differ)"), (r.Code, ExeTests.ResultLine(r.Out)));
        r = Diff(f, a, restamped, "--raw");
        Assert.Equal(0, r.Code);
        Assert.Contains("apart from content: version control bytes differ in 3 records", r.Out);

        var report = Path.Combine(f.Dir, "report.json");
        r = Diff(f, a, b, "--raw", "--json", "--max", "1", "--out", report);
        Assert.Equal(1, r.Code);
        Assert.EndsWith(report, ExeTests.ResultLine(r.Out));
        using var doc = JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal((DiffCommand.JsonSchema, "builds", 3, 1), (doc.RootElement.GetProperty("schema").GetInt32(), doc.RootElement.GetProperty("mode").GetString(),
            doc.RootElement.GetProperty("records").GetArrayLength(), doc.RootElement.GetProperty("exit_code").GetInt32()));
    }

    [Fact]
    public void Exe_copies_are_compared_with_their_originals_by_prefix_or_pair()
    {
        using var f = new Files();
        var (o, n) = Pair(f, [Top("KYWD", Kw(0x02000801, "K")), Top("MISC", Misc(0x02000810, "Thing", 5, 0x02000801))],
            [Top("KYWD", Kw(0xFE000A01, "New_K")), Top("MISC", Misc(0xFE000A10, "Other", 6, 0xFE000A01))]);
        var r = Diff(f, o, n, "--raw", "--copies", "--prefix", "New_");
        Assert.Equal((0, "RESULT: NO DIFFERENCES (1 copied record compared, 1 with no difference found, 0 differ; 1 with no original found; 1 with no copy found)"), (r.Code, ExeTests.ResultLine(r.Out)));
        r = Diff(f, o, n, "--raw", "--copies", "--prefix", "New_", "--pair", "Thing=000A10:BdCopy.esm", "--only-pairs");
        Assert.Equal((1, "RESULT: DIFFERENCES (1 copied record compared, 0 with no difference found, 1 differs)"), (r.Code, ExeTests.ResultLine(r.Out)));

        // what wasn't compared is no clean result
        r = Diff(f, o, n, "--raw", "--copies", "--prefix", "New_", "--pair", "Thing=Missing");
        Assert.Equal((2, true), (r.Code, ExeTests.ResultLine(r.Out).StartsWith("RESULT: NOT COMPLETE (")));
        r = Diff(f, o, n, "--raw", "--copies", "--prefix", "Nwe_");
        Assert.Equal((2, "RESULT: CANNOT DIFF (no copied record was found)"), (r.Code, ExeTests.ResultLine(r.Out)));
        using (var doc = JsonDocument.Parse(Diff(f, o, n, "--raw", "--copies", "--prefix", "New_", "--json").Out.Split("RESULT:")[0]))
            Assert.Equal((1, 1), (doc.RootElement.GetProperty("no_original").GetArrayLength(), doc.RootElement.GetProperty("no_copy").GetArrayLength()));
        Assert.Contains("Check --prefix", r.Err);
        r = Diff(f, o, n, "--raw", "--type", "WEAP");
        Assert.Equal((2, "RESULT: CANNOT DIFF (no WEAP record)"), (r.Code, ExeTests.ResultLine(r.Out)));
    }

    [Fact]
    public void Exe_each_plugin_uses_the_masters_beside_it()
    {
        using var f = new Files();
        // the master was a full plugin beside the old build and is a light one beside the new build
        f.Write("a", "BdLib.esm", 1, []);
        f.Write("b", "BdLib.esm", 0x101, []);
        var a = f.Write("a", "BdMod.esm", 1, ["BdLib.esm"], Top("FLST", List(0x01000800, "L", 0x00000801, 0x01000800)));
        var b = f.Write("b", "BdMod.esm", 1, ["BdLib.esm"], Top("FLST", List(0x00000800, "L", 0xFE000801, 0x00000800)));
        var r = Diff(f, a, b, "--raw");
        Assert.Equal((0, "RESULT: NO DIFFERENCES (1 record compared, 1 with no difference found, 0 differ)"), (r.Code, ExeTests.ResultLine(r.Out)));
        // with the new build's master for both, the old build's links name other records
        Assert.True(ByteDiff.Run(new(a, b, m => RawHeader.Read(Path.Combine(Path.GetDirectoryName(b)!, m)))).ContentDiffers);
    }

    [Fact]
    public void Exe_a_link_left_with_its_number_when_a_master_became_light_names_another_record()
    {
        using var f = new Files();
        f.Write("a", "BdOne.esm", 1, []);
        f.Write("b", "BdOne.esm", 0x101, []);   // light now, so BdTwo.esm is 00 and the plugin's own records are 01
        var a = f.Write("a", "BdMod.esm", 1, OneTwo, Top("FLST", List(0x02000800, "L", 0x01000801)));
        var b = f.Write("b", "BdMod.esm", 1, OneTwo, Top("FLST", List(0x01000800, "L", 0x01000801)));
        var r = Diff(f, a, b, "--raw");
        Assert.Equal((1, "RESULT: DIFFERENCES (1 record compared, 0 with no difference found, 1 differs)"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.Contains("link at byte 0: 000801:bdtwo.esm -> 000801:BdMod.esm", r.Out);
    }

    /// <summary>A build whose header also has a list of FormIDs.</summary>
    static string WithHeaderList(string path, string sig, params uint[] words)
    {
        var bytes = File.ReadAllBytes(path);
        var end = 24 + (int)BitConverter.ToUInt32(bytes, 4);
        var field = Field(sig, words.SelectMany(U32).ToArray());
        U32((uint)(end - 24 + field.Length)).CopyTo(bytes, 4);
        File.WriteAllBytes(path, [.. bytes[..end], .. field, .. bytes[end..]]);
        return path;
    }

    [Theory]
    [InlineData("ONAM", 0x00000900u, 0)]
    [InlineData("TNAM", 0x00000900u, 0)]
    [InlineData("ONAM", 0x00000901u, 1)]
    [InlineData("ONAM", 0x01000900u, 1)]   // the old number, another record now
    public void Exe_the_header_lists_are_compared_by_the_record_they_name(string sig, uint now, int code)
    {
        using var f = new Files();
        f.Write("a", "BdOne.esm", 1, []);
        f.Write("b", "BdOne.esm", 0x101, []);   // light now, so BdTwo.esm is 00 and the plugin's own records are 01
        uint[] type = sig == "TNAM" ? [BitConverter.ToUInt32(Sig4("SCEN"))] : [];
        var a = WithHeaderList(f.Write("a", "BdMod.esm", 1, OneTwo, Top("FLST", List(0x02000800, "L", 0x01000801))), sig, [.. type, 0x01000900]);
        var b = WithHeaderList(f.Write("b", "BdMod.esm", 1, OneTwo, Top("FLST", List(0x01000800, "L", 0x00000801))), sig, [.. type, now]);
        var r = Diff(f, a, b, "--raw");
        Assert.True(code == r.Code, r.Out);
        Assert.Equal(code == 1, r.Out.Contains($"plugin header: changed  {sig}"));
        Assert.Contains("  master BdOne.esm is full beside the old file and light beside the new file, so the same number can name another record", r.Out);
    }

    [Theory]
    [InlineData(0x01000801u, 1)]   // BdTwo.esm's record, and then the plugin's own number
    [InlineData(0u, 0)]
    public void Exe_identical_files_are_compared_when_a_master_changed_its_type(uint link, int code)
    {
        using var f = new Files();
        f.Write("a", "BdTwo.esm", 1, []);
        f.Write("b", "BdTwo.esm", 0x101, []);   // the numbers of BdOne.esm stay
        var a = f.Write("a", "BdMod.esm", 1, OneTwo, Top("FLST", List(0x00000800, "L", link)));
        var b = f.Write("b", "BdMod.esm", 1, OneTwo, Top("FLST", List(0x00000800, "L", link)));
        var r = Diff(f, a, a, "--raw");
        Assert.Equal((0, "RESULT: NO DIFFERENCES (identical files, 1 record)"), (r.Code, ExeTests.ResultLine(r.Out)));
        r = Diff(f, a, b, "--raw");
        Assert.True(code == r.Code, r.Out);
        Assert.Contains("  the files are identical byte for byte", r.Out);
        Assert.Contains("  master BdTwo.esm is full beside the old file and light beside the new file", r.Out);
        Assert.DoesNotContain("identical files", ExeTests.ResultLine(r.Out));
        Assert.DoesNotContain("NOT COMPARED", r.Out);
    }

    [Fact]
    public void Exe_the_plugin_header_does_not_count_when_one_type_is_compared()
    {
        using var f = new Files();
        var a = Build(f, "a", Top("MISC", Misc(0x02000800, "M", 1)));
        var b = Build(f, "b", Top("MISC", Misc(0x02000800, "M", 1)));
        var bytes = File.ReadAllBytes(b);
        bytes[bytes.AsSpan().IndexOf("test"u8)] = (byte)'T';   // the author
        File.WriteAllBytes(b, bytes);
        var r = Diff(f, a, b, "--raw");
        Assert.Equal((1, "RESULT: DIFFERENCES (1 record compared, 1 with no difference found, 0 differ; the plugin header differs)"), (r.Code, ExeTests.ResultLine(r.Out)));
        r = Diff(f, a, b, "--raw", "--type", "MISC");
        Assert.Equal((0, "RESULT: NO DIFFERENCES (1 record compared, 1 with no difference found, 0 differ)"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.DoesNotContain("plugin header", r.Out);
    }

    [Fact]
    public void Exe_a_new_master_order_or_FormID_is_a_difference_and_the_help_says_so()
    {
        using var f = new Files();
        var a = f.Write("a", "BdMod.esm", 1, ["BdOne.esm", "BdTwo.esm"], Top("FLST", List(0x02000800, "L", 0x00000801)));
        var b = f.Write("b", "BdMod.esm", 1, ["BdTwo.esm", "BdOne.esm"], Top("FLST", List(0x02000800, "L", 0x01000801)));
        var r = Diff(f, a, b, "--raw");
        Assert.Equal((1, "RESULT: DIFFERENCES (1 record compared, 1 with no difference found, 0 differ; the plugin header differs)"), (r.Code, ExeTests.ResultLine(r.Out)));
        var c = f.Write("c", "BdMod.esm", 1, ["BdOne.esm", "BdTwo.esm"], Top("FLST", List(0x02000900, "L", 0x00000801)));
        r = Diff(f, a, c, "--raw");
        Assert.Equal((1, "RESULT: DIFFERENCES (1 record compared, 1 with no difference found, 0 differ; 1 renumbered)"), (r.Code, ExeTests.ResultLine(r.Out)));
        static string Flat(string s) => string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("The new order or FormID itself is a difference", Flat(DiffCommand.Usage));
        Assert.Contains("The new order or FormID itself is a difference", DiffCommand.Spec.Options.Single(o => o.Name == "--raw").Help);
    }

    [Theory]
    [InlineData("--copies goes with --raw", "--copies")]
    [InlineData("--max 5 goes with --raw or --renamed", "--max", "5")]
    [InlineData("--prefix goes with --copies", "--raw", "--prefix", "New_")]
    [InlineData("--only-pairs compares only the records given with --pair", "--raw", "--copies", "--only-pairs")]
    [InlineData("--pair needs an original and its copy, as OLD=NEW", "--raw", "--copies", "--pair", "Thing")]
    [InlineData("--all doesn't go with --raw: use --max 0", "--raw", "--all")]
    [InlineData("--max needs a whole number of rows", "--raw", "--max", "many")]
    [InlineData("--type needs a Starfield record type", "--raw", "--type", "WEPA")]
    public void Exe_options_that_do_not_go_together_are_refused(string message, params string[] options)
    {
        using var f = new Files();
        var a = Build(f, "a", Top("KYWD", Kw(0x02000800, "K")));
        var r = Diff(f, a, a, options);
        Assert.Equal((2, "RESULT: CANNOT DIFF (bad arguments; see the message above)"), (r.Code, ExeTests.ResultLine(r.Out)));
        Assert.Contains(message, r.Err);
    }

    [Fact]
    public void Exe_raw_takes_plugins_only()
    {
        using var f = new Files();
        var r = Diff(f, f.Sub("a"), f.Sub("b"), "--raw");
        Assert.Equal(2, r.Code);
        Assert.Contains("--raw compares two plugins, not two mods", r.Err);
    }
}
