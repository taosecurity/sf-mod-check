// sf-mod-check: many records in one find (FindBatch.cs, catalog M1-9). Made-up plugins only.
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class FindBatchTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>FbBase.esm (full): misc item FB_Misc, keywords FB_One, FB_Two and Dup. FbLight.esm (light) overrides FB_Misc,
    /// marks FB_Two deleted and adds its own keyword Dup.</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data;
        public readonly FormKey Misc, One, Two, Dup, LightDup;

        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("FbBase.esm", PluginStyle.Full, "test", "made-up base");
            var misc = b.MiscItems.AddNew("FB_Misc");
            misc.Value = 5;
            Misc = misc.FormKey;
            One = b.Keywords.AddNew("FB_One").FormKey;
            var two = b.Keywords.AddNew("FB_Two");
            Two = two.FormKey;
            Dup = b.Keywords.AddNew("Dup").FormKey;
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
            var m = Plugin.New("FbLight.esm", PluginStyle.Light, "test", "made-up mod");
            var baseMod = g.Open("FbBase.esm");
            m.MiscItems.GetOrAddAsOverride(baseMod.MiscItems.First()).Value = 9;
            m.Keywords.GetOrAddAsOverride(baseMod.Keywords.First(k => k.FormKey == Two)).IsDeleted = true;
            LightDup = m.Keywords.AddNew("Dup").FormKey;
            PluginWriter.Write(m, Data, g, NoGap);
        }

        T With<T>(Func<LoadOrderSetup, T> use)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, ["*FbBase.esm", "*FbLight.esm"]);
            var lo = LoadOrderSetup.Build(Data, txt);
            try { return use(lo); }
            finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
        }

        /// <summary>A run: the result, what the text view wrote and what the JSON view wrote. fill gets each record; the
        /// printed line is "EditorID [FormKey] value".</summary>
        public (FindBatchResult R, string Text, JsonElement Json) Run(Func<LoadOrderSetup, FindBatchSettings> settings, Action<FindCommand.Match>? fill = null) => With(lo =>
        {
            Action<FindCommand.Match> f = m => { m.Fields = [("Value", m.Winner.Rec is IMiscItemGetter x ? x.Value.ToString() : "-")]; fill?.Invoke(m); };
            var r = FindBatch.Find(settings(lo));
            var text = new StringWriter();
            FindBatch.WriteText(r, text, f, m => text.WriteLine($"{m.Winner.Rec.EditorID} [{m.Key}] {m.Fields[0].Value}"), Stopwatch.StartNew());
            Assert.All(r.Items, i => Assert.Empty(i.Match.Fields));   // let go once written
            r = FindBatch.Find(settings(lo));
            var json = new StringWriter();
            FindBatch.WriteJson(r, json, "test", f, m => new JsonObject { ["formKey"] = m.Key.ToString(), ["value"] = m.Fields[0].Value });
            return (r, text.ToString().Replace("\r", ""), JsonDocument.Parse(json.ToString()).RootElement);
        });

        public (FindBatchResult R, string Text, JsonElement Json) List(string list, string? type = null, Action<FindCommand.Match>? fill = null)
        {
            var entries = FindBatch.Read(new StringReader(list), false, out var problems);
            Assert.Empty(problems);
            return Run(lo => new(lo, type) { Entries = entries, ListName = "list.txt" }, fill);
        }

        public (FindBatchResult R, string Text, JsonElement Json) Match(string pattern, string? type = null, int max = 0, string[]? heldBy = null) =>
            Run(lo => new(lo, type) { Pattern = new Regex(pattern, RegexOptions.IgnoreCase), PatternText = pattern, Max = max, HeldBy = heldBy });
    }

    static string[] Keys(JsonElement json) => json.GetProperty("matches").EnumerateArray().Select(m => m.GetProperty("formKey").GetString()!).ToArray();
    static int Count(string text, string what) => text.Split(what).Length - 1;

    [Fact]
    public void Each_form_finds_its_record_in_the_lists_order()
    {
        using var g = new Game();
        // a light plugin's console FormID (FE000xxx), a full one's, an EditorID in other letter case, and a FormKey
        var (r, text, json) = g.List($"FE000{g.LightDup.ID:X3}\nfb_one\n{g.Misc}\n00{g.Dup.ID:X6}\n");
        Assert.Equal([g.LightDup.ToString(), g.One.ToString(), g.Misc.ToString(), g.Dup.ToString()], Keys(json));
        Assert.Equal(0, r.ExitCode);
        Assert.Contains($"FB_Misc [{g.Misc}] 9\n", text);   // the winning copy
        Assert.Contains("RESULT: FOUND 4 records for 4 names (", text);
        Assert.Equal("found", json.GetProperty("result").GetString());
        Assert.Equal(4, json.GetProperty("listed").GetInt32());
        Assert.False(json.TryGetProperty("error", out _));
    }

    [Fact]
    public void Comments_and_blank_lines_are_skipped_and_line_numbers_stay_the_files()
    {
        var e = FindBatch.Read(new StringReader("# a list\n\n  FB_One  # first\n\teid:0001295A\n0x0001295A\n01295A:Some_Mod#2.esm\n01295A:My Mod #2.esm\n01295A:My.esm # not Other.esm\nNone\n"), false, out var problems);
        Assert.Empty(problems);
        Assert.Equal([(3, "FB_One"), (4, "0001295A"), (5, null), (6, null), (7, null), (8, null), (9, "None")], e.Select(x => (x.Line, x.EditorId)));
        Assert.Equal(0x1295Au, e[2].FormId);
        Assert.Equal(["01295A:Some_Mod#2.esm", "01295A:My Mod #2.esm", "01295A:My.esm"], e.Skip(3).Take(3).Select(x => x.Key.ToString()));
    }

    [Fact]
    public void Lines_that_cant_be_used_are_all_named_and_nothing_is_looked_up()
    {
        using var s = new Sandbox();
        var file = Path.Combine(s.Dir, "list.txt");
        File.WriteAllText(file, "FB_One\n12:Mod.esm\neid:\n0001295A\n");
        Assert.Null(FindBatch.Load(file, () => Stream.Null, pluginMode: true, out var message, out var why));
        Assert.Equal("3 lines of the --from list can't be used", why);
        Assert.Contains("line 2: 12:Mod.esm isn't a FormKey", message);
        Assert.Contains("line 3: eid: names no EditorID", message);
        Assert.Contains("line 4: 0001295A is a console FormID", message);   // only with --plugin
        File.WriteAllText(file, "# nothing yet\n");
        Assert.Null(FindBatch.Load(file, () => Stream.Null, false, out _, out why));
        Assert.Equal("the --from list names no record", why);
        Assert.Null(FindBatch.Load(Path.Combine(s.Dir, "none.txt"), () => Stream.Null, false, out message, out why));
        Assert.Equal("the --from list can't be read", why);
        Assert.StartsWith("can't read none.txt", message);
        File.WriteAllBytes(file, [.. "TES4"u8, 0, 0, 1, 0]);
        Assert.Null(FindBatch.Load(file, () => Stream.Null, false, out message, out _));
        Assert.Contains("this isn't a text file", message);
    }

    [Fact]
    public void Standard_input_and_a_UTF16_file_are_read()
    {
        var e = FindBatch.Load("-", () => new MemoryStream("FB_One\r\nFB_Two\r\n"u8.ToArray()), false, out _, out _);
        Assert.Equal(["FB_One", "FB_Two"], e!.Select(x => x.EditorId));
        using var s = new Sandbox();
        var file = Path.Combine(s.Dir, "list.txt");
        File.WriteAllText(file, "FB_One\n", Encoding.Unicode);   // Windows PowerShell's >
        Assert.Equal("FB_One", Assert.Single(FindBatch.Load(file, () => Stream.Null, false, out _, out _)!).EditorId);
    }

    [Fact]
    public void A_record_named_twice_is_written_once_and_the_repeat_is_said()
    {
        using var g = new Game();
        var (r, text, json) = g.List($"FB_Misc\nFB_One\nfb_misc\n{g.Misc}\n");
        Assert.Equal(2, r.Items.Count);
        Assert.Equal(1, Count(text, $"[{g.Misc}]"));
        Assert.Contains($"Named more than once (listed once):\n  line 3: fb_misc: the same as line 1\n  line 4: {g.Misc}: the same as line 1\n", text);
        Assert.Equal(0, r.ExitCode);
        Assert.Equal([1, 3, 4], json.GetProperty("matches")[0].GetProperty("requested").EnumerateArray().Select(x => x.GetProperty("line").GetInt32()));
        Assert.Equal([1, 1], json.GetProperty("repeated").EnumerateArray().Select(x => x.GetProperty("sameAsLine").GetInt32()));
    }

    [Fact]
    public void An_EditorID_that_records_share_lists_them_all()
    {
        using var g = new Game();
        var (r, text, json) = g.List("Dup\n");
        Assert.Equal([g.Dup.ToString(), g.LightDup.ToString()], Keys(json));
        Assert.Contains("EditorIDs that several records share (all are listed):\n  line 1: Dup: 2 records\n", text);
        Assert.Contains("RESULT: FOUND 2 records for 1 name (", text);
        Assert.Equal(2, json.GetProperty("shared")[0].GetProperty("records").GetInt32());
    }

    [Fact]
    public void Names_that_arent_found_come_last_with_the_reason_and_exit_1()
    {
        using var g = new Game();
        var (r, text, json) = g.List("FB_Nope\nFB_Misc\nfb_nope\n000FFF:FbBase.esm\n000800:Other.esm\nFF000001\nFB_One\n" + g.One, "MISC");
        Assert.Equal(1, r.ExitCode);
        Assert.Contains("Not found:\n  line 1: FB_Nope: no record has this EditorID\n  line 4: 000FFF:FbBase.esm: no plugin holds this record\n" +
                        "  line 5: 000800:Other.esm: Other.esm isn't in this load order\n  line 6: FF000001: FormIDs that start with FF belong to the save game, not a plugin\n" +
                        $"  line 7: FB_One: found only as KYWD, not MISC\n  line 8: {g.One}: found only as KYWD, not MISC\n", text);
        Assert.Contains("RESULT: NOT FOUND (6 of 7 names; 1 record found for the others) (", text);
        Assert.Equal("some not found", json.GetProperty("result").GetString());
        Assert.Equal(6, json.GetProperty("notFound").GetArrayLength());
        // a missing name given twice is one name, a console FormID included
        (r, text, _) = g.List("FF000001\nFF000001\nFB_Nope\nfb_nope\n");
        Assert.Contains("RESULT: NOT FOUND (2 of 2 names; 0 records found for the others) (", text);
        Assert.Equal(2, r.Repeats.Count);
        (r, _, json) = g.List("FB_Nope\n");
        Assert.Equal("not found", json.GetProperty("result").GetString());
        Assert.Equal(0, json.GetProperty("matches").GetArrayLength());
    }

    [Fact]
    public void A_record_that_cant_be_read_is_listed_and_the_rest_are_written()
    {
        using var g = new Game();
        var (r, text, json) = g.List("FB_Misc\nFB_One\n", fill: m => { if (m.Key == g.Misc) throw new EndOfStreamException("bad field"); });
        Assert.Equal(2, r.ExitCode);
        Assert.Contains($"[{g.Misc}] MISC: couldn't be read (EndOfStreamException: bad field)", text);
        Assert.Contains("RESULT: CANNOT CHECK (1 of 2 records couldn't be read) (", text);
        Assert.Equal([g.One.ToString()], Keys(json));
        Assert.Equal(g.Misc.ToString(), json.GetProperty("notRead")[0].GetProperty("formKey").GetString());
        Assert.Equal("cannot run", json.GetProperty("result").GetString());
        Assert.Equal(1, json.GetProperty("listed").GetInt32());
    }

    [Fact]
    public void A_record_that_fails_while_it_is_printed_doesnt_stop_the_list()
    {
        using var g = new Game();
        using var text = new StringWriter();
        using var json = new StringWriter();
        var txt = Path.Combine(g.Dir, "order.txt");
        File.WriteAllLines(txt, ["*FbBase.esm"]);
        var lo = LoadOrderSetup.Build(g.Data, txt);
        try
        {
            FindBatchResult Find() => FindBatch.Find(new(lo, null) { Entries = FindBatch.Read(new StringReader("FB_Misc\nFB_One\n"), false, out _), ListName = "list.txt" });
            void Fail(FindCommand.Match m) { if (m.Key == g.Misc) throw new InvalidDataException("bad field"); }
            var r = Find();
            FindBatch.WriteText(r, text, _ => { }, m => { Fail(m); text.WriteLine($"[{m.Key}] printed"); }, Stopwatch.StartNew());
            Assert.Equal(2, r.ExitCode);
            Assert.Contains($"[{g.One}] printed", text.ToString());
            FindBatch.WriteJson(Find(), json, "test", _ => { }, m => { Fail(m); return new JsonObject { ["formKey"] = m.Key.ToString() }; });
            var root = JsonDocument.Parse(json.ToString()).RootElement;
            Assert.Equal([g.One.ToString()], Keys(root));
            Assert.Equal(1, root.GetProperty("notRead").GetArrayLength());
            // an output that can't be written stops the run; a plugin file that can't be opened is that record's failure
            Assert.Throws<IOException>(() => FindBatch.WriteText(Find(), text, _ => { }, _ => throw new IOException("closed pipe"), Stopwatch.StartNew()));
            r = Find();
            FindBatch.WriteText(r, text, _ => throw new IOException("locked"), _ => { }, Stopwatch.StartNew());
            Assert.Equal(2, r.NotRead.Count);
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    [Fact]
    public void Running_out_of_memory_on_the_way_still_closes_the_JSON()
    {
        using var g = new Game();
        using var s = new StringWriter();
        var txt = Path.Combine(g.Dir, "order.txt");
        File.WriteAllLines(txt, ["*FbBase.esm"]);
        var lo = LoadOrderSetup.Build(g.Data, txt);
        try
        {
            var r = FindBatch.Find(new(lo, null) { Entries = FindBatch.Read(new StringReader("FB_Misc\nFB_One\n"), false, out _), ListName = "list.txt" });
            FindBatch.WriteJson(r, s, "test", m => { if (m.Key == g.One) throw new OutOfMemoryException(); }, m => new JsonObject { ["formKey"] = m.Key.ToString() });
            var json = JsonDocument.Parse(s.ToString()).RootElement;
            Assert.Equal([g.Misc.ToString()], Keys(json));
            Assert.Equal("cannot run", json.GetProperty("result").GetString());
            Assert.Contains("OutOfMemoryException", json.GetProperty("error").GetString());
            Assert.Equal(2, r.ExitCode);
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    [Fact]
    public void A_pattern_lists_the_winning_EditorIDs_that_match_but_no_deleted_record()
    {
        using var g = new Game();
        var (r, text, json) = g.Match("^fb_");
        Assert.Equal([g.One.ToString(), g.Misc.ToString()], Keys(json));   // by winning plugin; FB_Two is deleted by its winner
        Assert.Contains("RESULT: FOUND 2 records (", text);
        Assert.Equal("^fb_", json.GetProperty("editorIdMatch").GetString());
        (r, text, json) = g.Match("^fb_", max: 1);
        Assert.Contains("... and 1 more (--max 0 lists them all)", text);
        Assert.Contains("RESULT: FOUND 2 records, 1 listed (", text);
        Assert.Equal((2, 1), (json.GetProperty("total").GetInt32(), json.GetProperty("listed").GetInt32()));
        Assert.Equal([g.One.ToString()], Keys(g.Match("^fb_", "KYWD").Json));
        Assert.Equal([g.Misc.ToString()], Keys(g.Match("^fb_", heldBy: ["FbLight.esm"]).Json));
        (r, text, _) = g.Match("^zz");
        Assert.Equal(1, r.ExitCode);
        Assert.Contains("RESULT: NOT FOUND (no record with an EditorID matching ^zz) (", text);
    }

    [Fact]
    public void A_plugin_that_didnt_load_is_said_beside_the_result()
    {
        using var g = new Game();
        File.WriteAllText(Path.Combine(g.Data, "FbLight.esm"), "not a plugin");
        var (r, text, json) = g.List("FB_Misc\n");
        Assert.Contains("isn't searched):\n  FbLight.esm", text);
        Assert.Contains("RESULT: FOUND 1 record for 1 name; 1 load-order problem, listed above (", text);
        Assert.Equal(1, json.GetProperty("loadOrderProblems").GetArrayLength());
        Assert.Equal(0, json.GetProperty("notSearched").GetArrayLength());
    }

    /// <summary>Records Mutagen can't read are counted apart from the load-order problems since 0.36.0.</summary>
    [Fact]
    public void Records_that_cant_be_read_are_named_in_the_report_and_the_result_line()
    {
        using var g = new Game();
        var (r, text, json) = g.Run(lo =>
        {
            if (lo.RecordsNotRead == 0) lo.AddNotRead("FbLight.esm: 2 records can't be read", 2);
            return new(lo, null) { Entries = [new(1, "FB_Misc", "FB_Misc", null, null)], ListName = "records.txt" };
        });
        Assert.Equal(0, r.ExitCode);
        Assert.Contains("Records that can't be read in full (what isn't read isn't searched):\n  FbLight.esm: 2 records can't be read\n", text);
        Assert.Contains("RESULT: FOUND 1 record for 1 name, 2 records not read in full (", text);
        Assert.Equal(1, json.GetProperty("recordsNotRead").GetArrayLength());
    }
}
