// sf-mod-check find --raw-diff (0.31.0, next step 10 part 1) on made-up plugins and made-up record bytes: a copy
// against the copy it overrides, byte for byte, in a load order and in a --plugin listing, text and JSON; repeated
// subrecords pair as lines in a text diff; the base is the latest earlier copy among the plugin's masters; no value
// is ever printed. Each fails on 0.30.0, where --raw-diff is an unknown option and RawDiffs doesn't exist.
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class FindRawDiffTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>RdBase.esm (full): misc items RB_Misc "Made-up Gadget" (value 5) and RB_Same (value 3). RdMod.esm (light)
    /// overrides RB_Misc with value 9, overrides RB_Same unchanged and adds keyword RM_Key. RdSide.esm (full, master
    /// RdBase.esm only) loads last and overrides RB_Same unchanged. Plugins.txt lists all three.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data, PluginsTxt, ModPath;
        public readonly FormKey Misc, Same, Key;

        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("RdBase.esm", PluginStyle.Full, "test", "made-up base");
            var misc = b.MiscItems.AddNew("RB_Misc");
            misc.Name = "Made-up Gadget";
            misc.Value = 5;
            Misc = misc.FormKey;
            var same = b.MiscItems.AddNew("RB_Same");
            same.Value = 3;
            Same = same.FormKey;
            using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);
            var mod = Plugin.New("RdMod.esm", PluginStyle.Light, "test", "made-up mod");
            using (var g = new GameData(Data))
            {
                var bm = g.Open("RdBase.esm");
                mod.MiscItems.GetOrAddAsOverride(bm.MiscItems.First(m => m.EditorID == "RB_Misc")).Value = 9;
                mod.MiscItems.GetOrAddAsOverride(bm.MiscItems.First(m => m.EditorID == "RB_Same"));
                Key = mod.Keywords.AddNew("RM_Key").FormKey;
                PluginWriter.Write(mod, Data, g, NoGap);
            }
            var side = Plugin.New("RdSide.esm", PluginStyle.Full, "test", "made-up side mod");
            using (var g = new GameData(Data))
            {
                side.MiscItems.GetOrAddAsOverride(g.Open("RdBase.esm").MiscItems.First(m => m.EditorID == "RB_Same"));
                PluginWriter.Write(side, Data, g, NoGap);
            }
            ModPath = Path.Combine(Data, "RdMod.esm");
            PluginsTxt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(PluginsTxt, ["*RdBase.esm", "*RdMod.esm", "*RdSide.esm"]);
        }

        public (int Code, string Stdout, string Stderr) Find(params string[] args) =>
            ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--data", Data, "--plugins", PluginsTxt]).ToArray());

        public (int Code, string Stdout, string Stderr) FindPlugin(params string[] args) =>
            ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--plugin", ModPath, "--data", Data]).ToArray());
    }

    [Fact]
    public void Raw_diff_names_the_changed_subrecord_of_the_winning_copy_against_the_copy_it_overrides()
    {
        using var game = new Game();
        var (code, stdout, stderr) = game.Find("RB_Misc", "--raw-diff");
        Assert.True(code == 0, stdout + stderr);
        // MISC DATA holds the value: the one subrecord that changed, same size, at the same offset
        Assert.Matches(@"  raw diff \(RdMod\.esm against RdBase\.esm\): 1 subrecord change \(\d+ subrecords -> \d+\): DATA", stdout);
        Assert.Matches(@"\n    changed  DATA  at (\d+) -> \1, (\d+) bytes, [1-9]\d* differ from byte \d+", stdout);
        Assert.DoesNotContain("added ", stdout);
        Assert.DoesNotContain("removed ", stdout);
        Assert.DoesNotContain("header ", stdout);

        // without the option, nothing new
        (code, stdout, _) = game.Find("RB_Misc");
        Assert.Equal(0, code);
        Assert.DoesNotContain("raw diff", stdout);
    }

    [Fact]
    public void Raw_diff_compares_with_the_latest_earlier_copy_among_the_plugins_masters()
    {
        using var game = new Game();
        // RdSide.esm wins RB_Same, but RdMod.esm isn't its master: the copy it overrides is RdBase.esm's
        var (code, stdout, stderr) = game.Find(game.Same.ToString(), "--raw-diff", "--json");
        Assert.True(code == 0, stdout + stderr);
        var rd = Assert.Single(JsonDocument.Parse(stdout).RootElement.GetProperty("matches").EnumerateArray()).GetProperty("rawDiff");
        Assert.Equal("RdSide.esm", rd.GetProperty("plugin").GetString());
        Assert.Equal("RdBase.esm", rd.GetProperty("against").GetString());
        Assert.Equal("identical", rd.GetProperty("status").GetString());
        Assert.Empty(rd.GetProperty("changes").EnumerateArray());
        Assert.Empty(rd.GetProperty("header").EnumerateArray());
        Assert.Equal(rd.GetProperty("subrecords").GetInt32(), rd.GetProperty("baseSubrecords").GetInt32());

        (code, stdout, _) = game.Find("RB_Same", "--raw-diff");
        Assert.Equal(0, code);
        Assert.Matches(@"  raw diff \(RdSide\.esm against RdBase\.esm\): identical byte for byte \(\d+ subrecords\)", stdout);
    }

    [Fact]
    public void Raw_diff_with_plugin_listing_compares_each_override_and_counts_them()
    {
        using var game = new Game();
        var (code, stdout, stderr) = game.FindPlugin("--raw-diff");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("  raw diff (RdMod.esm): RdMod.esm adds this record; there is no copy it overrides", stdout);
        Assert.Matches(@"  raw diff \(RdMod\.esm against RdBase\.esm\): identical byte for byte", stdout);
        Assert.Matches(@"  raw diff \(RdMod\.esm against RdBase\.esm\): 1 subrecord change", stdout);
        Assert.Contains("raw diff: 2 overrides compared, 1 identical, 1 differ (records per subrecord type: DATA 1); 1 new record", stdout);

        (code, stdout, stderr) = game.FindPlugin("--raw-diff", "--json");
        Assert.True(code == 0, stdout + stderr);
        var root = JsonDocument.Parse(stdout).RootElement;
        var sum = root.GetProperty("rawDiffSummary");
        Assert.Equal(2, sum.GetProperty("compared").GetInt32());
        Assert.Equal(1, sum.GetProperty("identical").GetInt32());
        Assert.Equal(1, sum.GetProperty("differ").GetInt32());
        Assert.Equal(1, sum.GetProperty("adds").GetInt32());
        Assert.Equal(1, sum.GetProperty("bySignature").GetProperty("DATA").GetInt32());
        var byKey = root.GetProperty("matches").EnumerateArray().ToDictionary(m => m.GetProperty("formKey").GetString()!, m => m.GetProperty("rawDiff"));
        Assert.Equal("adds", byKey[game.Key.ToString()].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, byKey[game.Key.ToString()].GetProperty("against").ValueKind);
        var changed = byKey[game.Misc.ToString()];
        Assert.Equal("differs", changed.GetProperty("status").GetString());
        var c = Assert.Single(changed.GetProperty("changes").EnumerateArray());
        Assert.Equal("changed", c.GetProperty("kind").GetString());
        Assert.Equal("DATA", c.GetProperty("signature").GetString());
        Assert.Equal(c.GetProperty("oldSize").GetInt64(), c.GetProperty("newSize").GetInt64());
        Assert.True(c.GetProperty("bytesDiffering").GetInt64() > 0);
        // only types, offsets, sizes and counts: no value of the record
        Assert.Equal(["kind", "signature", "oldOffset", "newOffset", "oldSize", "newSize", "firstDifference", "bytesDiffering"],
                     c.EnumerateObject().Select(p => p.Name));
        Assert.DoesNotContain("Made-up Gadget", changed.GetRawText());
        Assert.DoesNotContain("RB_Misc", changed.GetRawText());
    }

    [Fact]
    public void Raw_diff_is_refused_with_where()
    {
        using var game = new Game();
        var (code, _, stderr) = game.Find("--type", "MISC", "--where", "Value = 9", "--raw-diff");
        Assert.Equal(2, code);
        Assert.Contains("--raw-diff doesn't go with --where", stderr);
    }

    // ---- the pairing itself, on made-up record bytes ----

    static byte[] Body(params (string Sig, byte[] Data)[] subs)
    {
        var ms = new MemoryStream();
        foreach (var (sig, data) in subs)
        {
            ms.Write(Encoding.ASCII.GetBytes(sig));
            ms.Write(BitConverter.GetBytes((ushort)data.Length));
            ms.Write(data);
        }
        return ms.ToArray();
    }

    static (string, byte[]) S(string sig, params byte[] data) => (sig, data);

    [Fact]
    public void A_subrecord_inserted_among_repeated_ones_is_one_added_not_every_later_one_changed()
    {
        var old = Body(S("EDID", 65, 0), S("CTDA", 1, 1, 1, 1), S("CTDA", 2, 2, 2, 2), S("CTDA", 3, 3, 3, 3), S("DATA", 7));
        var nw = Body(S("EDID", 65, 0), S("CTDA", 1, 1, 1, 1), S("CTDA", 9, 9, 9, 9), S("CTDA", 2, 2, 2, 2), S("CTDA", 3, 3, 3, 3), S("DATA", 7));
        var d = new RawDiff { Plugin = "Made.esm", Against = "Base.esm" };
        Assert.True(RawDiffs.Compare(d, old, nw));
        var c = Assert.Single(d.Changes);
        Assert.Equal(("added", "CTDA", (long?)null, (long?)18, (long?)4), (c.Kind, c.Sig, c.OldOffset, c.NewOffset, c.NewSize));
        Assert.Equal(5, d.BaseSubrecords);
        Assert.Equal(6, d.Subrecords);
    }

    [Fact]
    public void Repeated_subrecords_that_changed_pair_in_order_and_extras_are_added_or_removed()
    {
        var old = Body(S("KWDA", 1, 2, 3, 4), S("CTDA", 1, 1), S("CTDA", 2, 2), S("FULL", 5, 0));
        var nw = Body(S("KWDA", 1, 2, 3, 4, 5, 6, 7, 8), S("CTDA", 1, 8), S("FULL", 5, 0), S("XNEW", 0));
        var d = new RawDiff { Plugin = "Made.esm", Against = "Base.esm" };
        Assert.True(RawDiffs.Compare(d, old, nw));
        var got = d.Changes.Select(c => $"{c.Kind} {c.Sig} {c.OldOffset} {c.NewOffset} {c.OldSize} {c.NewSize} {c.FirstDifference} {c.BytesDiffering}").ToList();
        Assert.Equal([
            "changed KWDA 0 0 4 8 4 ",            // longer: differs from where the shorter one ends; no byte count
            "changed CTDA 10 14 2 2 1 1",         // the first CTDA pairs with the first, one byte differs from byte 1
            "removed CTDA 18  2   ",              // the second CTDA is gone
            "added XNEW  30  1  ",
        ], got);
    }

    [Fact]
    public void Past_the_pairing_limit_identical_subrecords_are_not_listed_as_changed()
    {
        // 2,100 repeated subrecords a side, first and last edited: the middle is past MaxLcsCells, so pairing goes by
        // type alone, and the 2,098 identical ones in between must not show as "changed ... 0 differ"
        const int count = 2100;
        Assert.True((long)count * count > RawDiffs.MaxLcsCells);
        (string, byte[]) Entry(int i, byte last) => S("NVMI", (byte)(i & 0xFF), (byte)(i >> 8), 0, last);
        var old = Body(Enumerable.Range(0, count).Select(i => Entry(i, 0)).ToArray());
        var nw = Body(Enumerable.Range(0, count).Select(i => Entry(i, (byte)(i == 0 || i == count - 1 ? 1 : 0))).ToArray());
        var d = new RawDiff { Plugin = "Made.esm", Against = "Base.esm" };
        Assert.True(RawDiffs.Compare(d, old, nw));
        var got = d.Changes.Select(c => $"{c.Kind} {c.Sig} {c.OldOffset} {c.BytesDiffering}").ToList();
        Assert.Equal(["changed NVMI 0 1", $"changed NVMI {(count - 1) * 10} 1"], got);
    }

    [Fact]
    public void Identical_bodies_have_no_changes_and_a_damaged_body_is_not_compared()
    {
        var body = Body(S("EDID", 65, 0), S("DATA", 1, 2, 3));
        var d = new RawDiff { Plugin = "Made.esm", Against = "Base.esm" };
        Assert.True(RawDiffs.Compare(d, body, (byte[])body.Clone()));
        Assert.Empty(d.Changes);

        var cut = body[..^2];   // DATA says 3 bytes, 1 is left
        d = new RawDiff { Plugin = "Made.esm", Against = "Base.esm" };
        Assert.False(RawDiffs.Compare(d, body, cut));
        Assert.Contains("Made.esm's copy can't be split into subrecords (DATA at offset 8 says 3 bytes", d.Problem);
    }

    // 0.31.1 (next step 9): the type tags in find --raw-diff's text. A subrecord tag was already shown with any byte
    // outside letters, digits and '_' as '?' (RecordLayouts.Printable, 0.22.0), but the record type on the "header type"
    // line came raw from the record header, so a control character there (an escape sequence, a newline) could fake or
    // hide a line. Every tag in the text now goes through SafeText.OneLine.
    [Fact]
    public void A_control_character_in_a_type_tag_is_never_printed_raw()
    {
        var old = Body(S("EDID", 65, 0), S("X\u001b[2", 1));
        var nw = Body(S("EDID", 65, 0), S("X\u001b[2", 2), S("A\nB\r", 3));
        var d = new RawDiff { Plugin = "Made.esm", Against = "Base.esm", Status = "differs" };
        Assert.True(RawDiffs.Compare(d, old, nw));
        RawDiffs.CompareHeader(d, new RecordLayout { Plugin = "Base.esm", Sig = "MISC" }, new RecordLayout { Plugin = "Made.esm", Sig = "M\u001b\n\u0085" });
        var text = string.Join("\n", RawDiffs.Lines(d)) + "\n" + RawDiffs.SummaryLine(RawDiffs.Summarize([d]));
        // ordinal checks: xUnit's string Contains compares by culture, which ignores a control character
        bool Has(string part) => text.Contains(part, StringComparison.Ordinal);
        Assert.False(text.Contains('\u001b') || text.Contains('\r') || text.Contains('\u0085'), text);
        Assert.Equal(5, text.Split('\n').Length);                                   // 4 raw diff lines and the summary
        Assert.True(Has("    header   type MISC -> M\\u001b\\n\\u0085"), text);
        Assert.True(Has("    changed  X??2  at") && Has("    added    A?B?  at"), text);
        Assert.True(Has("records per subrecord type: (header) 1, A?B? 1, X??2 1"), text);
    }

    [Fact]
    public void Header_flags_other_than_compressed_and_form_version_count()
    {
        var a = new RecordLayout { Plugin = "Base.esm", Sig = "MISC", Flags = 0, FormVersion = 556 };
        var b = new RecordLayout { Plugin = "Made.esm", Sig = "MISC", Flags = Flags.Compressed, FormVersion = 556 };
        var d = new RawDiff { Plugin = "Made.esm" };
        RawDiffs.CompareHeader(d, a, b);
        Assert.Empty(d.Header);   // compressing a record doesn't change it
        b.Flags = Flags.Compressed | Flags.Deleted;
        b.FormVersion = 560;
        RawDiffs.CompareHeader(d, a, b);
        Assert.Equal([("flags", "0x00000000", "0x00000020"), ("form version", "556", "560")], d.Header);
        Assert.Contains("    header   flags 0x00000000 -> 0x00000020", RawDiffs.Lines(d).ToList());
    }

    [Fact]
    public void A_plugin_that_numbers_its_masters_differently_gets_a_note()
    {
        var files = new Dictionary<string, (ModKey Key, Style Style)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Base.esm"] = (ModKey.FromFileName("Base.esm"), Style.Full),
            ["Other.esm"] = (ModKey.FromFileName("Other.esm"), Style.Full),
            ["Made.esm"] = (ModKey.FromFileName("Made.esm"), Style.Full),
            ["Tiny.esm"] = (ModKey.FromFileName("Tiny.esm"), Style.Light),
        };
        var masters = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Base.esm"] = ["Other.esm"],
            ["Made.esm"] = ["Other.esm", "Base.esm"],
            ["Tiny.esm"] = ["Other.esm"],
        };
        Assert.Null(RawDiffs.NumberingNote("Base.esm", "Made.esm", files, masters));
        masters["Made.esm"] = ["Base.esm", "Other.esm"];
        Assert.Contains("numbers its masters differently from Base.esm", RawDiffs.NumberingNote("Base.esm", "Made.esm", files, masters));
        // a light plugin's own ID style doesn't shift the full masters: Tiny.esm's full list is Other.esm, as Made's starts
        masters["Made.esm"] = ["Other.esm", "Tiny.esm"];
        Assert.Null(RawDiffs.NumberingNote("Tiny.esm", "Made.esm", files, masters));
    }
}
