// RecordFlags: record header flags by name for their type, flag counts per type, and a plugin's header facts, on
// made-up plugins.
using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public sealed class RecordFlagsTests : IDisposable
{
    readonly World w = new();
    public void Dispose() => w.Dispose();

    RawHeader? Master(string name) => File.Exists(Path.Combine(w.Dir, name)) ? RawHeader.Read(Path.Combine(w.Dir, name)) : null;
    RecordFlagsResult Read(string path, string? type = null, FormKey? key = null, string? edid = null) => RecordFlags.Read(new([path], Master, type, key, edid));
    static string Text(RecordFlagsResult r, int max = 20) => string.Join("\n", RecordFlags.Lines(r, max));

    /// <summary>The clean plugin with the flags of the first record of each named type set.</summary>
    string WithFlags(string name, params (string Sig, uint Flags)[] set) => w.Patch(name, b =>
    {
        foreach (var (sig, flags) in set) Bytes.SetU32(b, Bytes.Items(b).First(i => i.Sig == sig).Off + 8, flags);
        return b;
    });

    static byte[] Z(string s) => Encoding.UTF8.GetBytes(s + "\0");

    [Fact]
    public void SameBitIsNamedByRecordType()
    {
        Assert.Equal("Shield", RecordFlagNames.Of("ARMO", 0x40));
        Assert.Equal("Constant", RecordFlagNames.Of("GLOB", 0x40));
        Assert.Equal("Unique", RecordFlagNames.Of("GBFM", 0x4));
        Assert.Equal("Light", RecordFlagNames.Of("TES4", 0x100));
        Assert.Null(RecordFlagNames.Of("TES4", 0x20));   // Deleted is a record's flag, not the header's
        Assert.Equal("0x00000025: 0x00000001 (meaning not known), Non-Playable, Deleted", RecordFlags.Describe("ARMO", 0x25));
    }

    [Fact]
    public void UnknownBitIsShownAsItsNumberAndCounted()
    {
        var r = Read(WithFlags("unknown", ("KYWD", 0x8000), ("MISC", 0x800)));
        var p = Assert.Single(r.Plugins);
        Assert.Equal(1, p.Types["KYWD"].Bits[0x8000]);
        Assert.Equal(1, p.Types["KYWD"].Flagged);
        Assert.Equal(0, p.Types["FLST"].Flagged);
        var text = Text(r);
        Assert.Contains("0x00008000          1  (meaning not known)", text);
        Assert.Contains("0x00000800          1  Calc From Components", text);
        var flag = RecordFlags.Json(r)["plugins"]![0]!["types"]!.AsArray().Single(t => (string)t!["type"]! == "KYWD")!["flags"]![0]!;
        Assert.Equal("00008000", (string)flag["bit"]!);
        Assert.Null(flag["name"]);
    }

    [Fact]
    public void DeletedAndPartialFormStandOut()
    {
        var r = Read(WithFlags("marks", ("QUST", 0x4000), ("KYWD", 0x20), ("MISC", 0x4000)));
        var p = r.Plugins[0];
        Assert.Equal("SFM_Keyword", Assert.Single(p.Deleted).EditorId);
        Assert.Equal("SFM_Quest", Assert.Single(p.Partial).EditorId);
        // the bit on a type that isn't known to use partial forms is never called one
        Assert.Equal("SFM_Misc", Assert.Single(p.PartialBitElsewhere).EditorId);
        var text = Text(r);
        Assert.Contains("deleted records: 1 (KYWD 1)", text);
        Assert.Contains("    DELETED  KYWD ", text);
        Assert.Contains("    PARTIAL FORM  QUST ", text);
        Assert.Contains("0x00004000 on a type not known to use partial forms: 1 (MISC 1)", text);
        Assert.Contains("1 deleted, 1 partial form", RecordFlags.Summary(r));
        var clean = Text(Read(w.Build("none")));
        Assert.Contains("deleted records: 0", clean);
        Assert.Contains("partial forms: 0", clean);
    }

    [Fact]
    public void CutListSaysSoAndHowToSeeTheRest()
    {
        var path = w.Patch("cut", b =>
        {
            foreach (var i in Bytes.Items(b).Where(i => !i.Group)) Bytes.SetU32(b, i.Off + 8, 0x20);
            return b;
        });
        var r = Read(path);
        var all = r.Plugins[0].Deleted.Count;
        Assert.True(all > 2);
        Assert.Contains($"... and {all - 2} more (--max 0 lists them all)", Text(r, 2));
        Assert.DoesNotContain("more (", Text(r, 0));
        Assert.Equal(all, RecordFlags.Json(r)["plugins"]![0]!["deleted"]!.AsArray().Count);
    }

    [Fact]
    public void HeaderFactsAreRead()
    {
        var path = w.Patch("head", b =>
        {
            Bytes.SetU32(b, 8, 0x1 | 0x80 | 0x100 | 0x200 | 0x400);
            Bytes.SetU16(b, 20, 555);
            return Bytes.RewriteHeader(b, f =>
            {
                f.RemoveAll(x => x.Type is "CNAM" or "SNAM" or "ONAM" or "INCC");
                f.Add(("CNAM", Z("An\nAuthor")));
                f.Add(("SNAM", Z("A made-up plugin")));
                f.Add(("ONAM", new byte[12]));
                f.Add(("INCC", BitConverter.GetBytes(7u)));
                var hedr = f.Single(x => x.Type == "HEDR").Data;
                BitConverter.GetBytes(1234u).CopyTo(hedr, 4);
                BitConverter.GetBytes(0x01000ABCu).CopyTo(hedr, 8);
            });
        });
        var r = Read(path);
        var p = r.Plugins[0];
        var h = p.Header!;
        Assert.Equal((555, 1234u, 0x01000ABCu, 3, 7u), (h.FormVersion, h.RecordCount!.Value, h.NextObjectId!.Value, h.OnamCount!.Value, h.Incc!.Value));
        Assert.Equal(RawHeader.Read(path)!.Masters, h.Masters);
        Assert.Equal(3, h.Masters.Count);
        var items = Bytes.Items(File.ReadAllBytes(path));
        Assert.Equal((items.Count(i => !i.Group), items.Count(i => i.Group)), (p.Records, p.Groups));
        var text = Text(r);
        Assert.Contains("header flags: 0x00000781: Master, Localized, Light, 0x00000200 (meaning not known), Medium", text);
        Assert.Contains("type: light (the light and medium marks are both set)", text);
        Assert.Contains($"    1. {h.Masters[0]}\n    2. {h.Masters[1]}\n    3. {h.Masters[2]}", text);
        Assert.Contains($"record count in the header: 1,234; in the file: {p.Records} records and {p.Groups} groups ({p.Records + p.Groups} together)", text);
        Assert.Contains("author: An\\nAuthor", text);   // outside text stays on one line
        Assert.Contains("description: A made-up plugin", text);
        Assert.Contains("overridden forms listed (ONAM): 3; interior cell count (INCC): 7", text);
        Assert.True(r.Complete);
    }

    [Fact]
    public void MissingHeaderFieldsReadNotThere()
    {
        var r = Read(w.Patch("bare", b => Bytes.RewriteHeader(b, f => f.RemoveAll(x => x.Type is "CNAM" or "SNAM" or "ONAM" or "INCC"))));
        var text = Text(r);
        Assert.Contains("author: not there", text);
        Assert.Contains("description: not there", text);
        Assert.Contains("(ONAM): not there; interior cell count (INCC): not there", text);
        r = Read(w.Patch("nohedr", b => Bytes.RewriteHeader(b, f => f.RemoveAll(x => x.Type == "HEDR"))));
        Assert.False(r.Complete);
        Assert.Contains("NOT FULLY CHECKED: the plugin header: it has no complete HEDR field", Text(r));
    }

    [Fact]
    public void TypeCountsOnlyThatType()
    {
        var path = WithFlags("typed", ("KYWD", 0x20), ("QUST", 0x4000));
        var r = Read(path, "QUST");
        var p = r.Plugins[0];
        Assert.Equal(["QUST"], p.Types.Keys);
        Assert.Empty(p.Deleted);
        Assert.Single(p.Partial);
        Assert.Contains("1 plugin, 1 QUST record, 1 with a flag, 0 deleted, 1 partial form", RecordFlags.Summary(r));
        Assert.Contains("no WEAP records", Text(Read(path, "WEAP")));
    }

    [Fact]
    public void OneRecordInEachPluginByEditorIdThenByFormId()
    {
        // the second plugin's copy of TestFull's TF_Keyword is deleted and holds no EditorID: it is found by its FormID
        var over = Path.Combine(w.Dir, w.Build("over", m =>
        {
            var kw = m.Keywords.GetOrAddAsOverride(w.FullMod.Keywords[w.FullKw]);
            kw.IsDeleted = true;
        }));
        var r = RecordFlags.Read(new([Path.Combine(w.Dir, World.Full), over, Path.Combine(w.Dir, World.Light)], Master, EditorId: "tf_keyword"));
        Assert.Equal([1, 1, 0], r.Plugins.Select(p => p.Copies.Count));
        Assert.Equal(2, r.CopiesFound);
        Assert.Equal($"{w.FullKw.ID:X6}:{World.Full}", r.Plugins[1].Copies[0].FormKey);
        var text = Text(r);
        Assert.Contains("(no EditorID): flags 0x00000020: Deleted; form version ", text);
        Assert.Contains("TF_Keyword: flags 0x00000000 (none)", text);
        Assert.Contains("record: this plugin has no copy of it", text);
        Assert.Contains(", 2 copies of the record", RecordFlags.Summary(r));
        Assert.Equal(1, Read(Path.Combine(w.Dir, World.Medium), key: w.MediumKw).CopiesFound);
        Assert.Equal(1, Read(Path.Combine(w.Dir, World.Light), key: w.LightKw).CopiesFound);
    }

    [Fact]
    public void MasterThatIsNotFoundIsNamed()
    {
        var r = RecordFlags.Read(new([w.Build("alone")], _ => null));
        Assert.Contains(World.Light, r.Plugins[0].UnknownMasters);
        Assert.Contains("masters not found or not readable: ", Text(r));
        Assert.True(r.Complete);   // the counts don't need the masters
        // looking for one record does: a master of the wrong style shifts the FormIDs
        r = RecordFlags.Read(new([w.Build("alone2")], _ => null, Key: w.LightKw));
        Assert.False(r.Complete);
        Assert.Contains("record: not found in what could be read", Text(r));
    }

    /// <summary>0.36.1 code review: a master another program holds open was reported as the plugin's own fault, and no record
    /// was read.</summary>
    [Fact]
    public void MasterThatCantBeOpenedIsNamedAndThePluginIsStillRead()
    {
        var path = w.Build("lockedmaster");
        var whole = Read(path).Plugins[0].Records;
        RawHeader? Locked(string name) => name == World.Light ? throw new UnauthorizedAccessException("access denied") : Master(name);
        var r = RecordFlags.Read(new([path], Locked));
        var p = r.Plugins[0];
        Assert.Null(p.Problem);
        Assert.Equal([World.Light], p.UnknownMasters);
        Assert.True(whole > 0 && p.Records == whole);
        Assert.True(r.Complete);
        Assert.Contains($"masters not found or not readable: {World.Light}.", Text(r));
        Assert.False(RecordFlags.Read(new([path], Locked, Key: w.LightKw)).Complete);
    }

    [Fact]
    public void AskedForRecordIsFoundWhateverTheTypeCounted()
    {
        var r = Read(w.Build("both"), "QUST", edid: "SFM_Keyword");
        Assert.Equal("KYWD", Assert.Single(r.Plugins[0].Copies).Sig);
        Assert.Equal(["QUST"], r.Plugins[0].Types.Keys);
    }

    [Fact]
    public void EarlierCopyWithAnotherNameIsFound()
    {
        var over = w.Build("renamed", m => m.Keywords.GetOrAddAsOverride(w.FullMod.Keywords[w.FullKw]).EditorID = "SFM_Renamed");
        var r = RecordFlags.Read(new([Path.Combine(w.Dir, World.Full), over], Master, EditorId: "SFM_Renamed"));
        Assert.Equal(["TF_Keyword", "SFM_Renamed"], r.Plugins.Select(p => Assert.Single(p.Copies).EditorId));
    }

    [Fact]
    public void FormIdPastTheMasterListIsWarnedAbout()
    {
        var r = Read(w.Patch("past", b => { Bytes.SetU32(b, Bytes.Items(b).First(i => i.Sig == "KYWD").Off + 12, 0x09000800); return b; }));
        Assert.Equal(["KYWD 09000800"], r.Plugins[0].PastEnd);
        Assert.Contains("WARNING: 1 record has a FormID whose master index is past the end", Text(r));
        Assert.DoesNotContain("WARNING", Text(Read(w.Build("inlist"))));
    }

    [Fact]
    public void DamagedFieldIsNotARecordWithNoName()
    {
        var r = Read(w.Patch("field", b => { Bytes.SetU16(b, (int)Bytes.Items(b).First(i => i.Sig == "KYWD").Off + 24 + 4, 0xFFF0); return b; }), edid: "SFM_Keyword");
        Assert.Equal((1, false), (r.Plugins[0].NamesUnread, r.Complete));
        Assert.True(Read(w.Build("whole"), edid: "SFM_Nothing").Complete);
    }

    [Fact]
    public void CompressedRecordsAreReadAndBadOnesNamed()
    {
        string Packed(string name, int delta) => w.Patch(name, b => Bytes.Compress(b, Bytes.Items(b).First(i => i.Sig == "KYWD"), delta));
        var ok = Read(Packed("packed", 0), edid: "SFM_Keyword");
        Assert.Equal("0x00040000: Compressed", RecordFlags.Describe("KYWD", Assert.Single(ok.Plugins[0].Copies).Flags));
        Assert.True(ok.Complete);
        var bad = Read(Packed("badpack", 5), edid: "SFM_Keyword");
        Assert.Equal((0, 1, false), (bad.CopiesFound, bad.Plugins[0].NamesUnread, bad.Complete));
        Assert.Contains("NOT CHECKED: 1 record whose data is damaged", Text(bad));
        Assert.Contains("record: not found in what could be read", Text(bad));
        Assert.DoesNotContain("has no copy", Text(bad));
        Assert.Contains("NOT FULLY CHECKED: badpack.esm", RecordFlags.Summary(bad));
    }

    [Fact]
    public void WhatCannotBeReadIsNeverAClean()
    {
        var damaged = w.Patch("damaged", b => { Bytes.SetU32(b, Bytes.Items(b).Last(i => !i.Group).Off + 4, 0x00FFFFFF); return b; });
        var text = Path.Combine(w.Dir, "text.esm");
        File.WriteAllText(text, "this is not a plugin, only some text");
        var empty = Path.Combine(w.Dir, "empty.esm");
        File.WriteAllBytes(empty, []);
        var r = RecordFlags.Read(new([damaged, text, empty, Path.Combine(w.Dir, "gone.esm")], Master, EditorId: "SFM_Nothing"));
        Assert.All(r.Plugins, p => Assert.NotNull(p.Problem));
        Assert.True(r.Plugins[0].Records > 0);
        Assert.False(r.Complete);
        var lines = Text(r);
        Assert.Equal(4, lines.Split("NOT FULLY CHECKED").Length - 1);
        Assert.Contains("record: not found in what could be read", lines);
        Assert.DoesNotContain("has no copy", lines);
        Assert.Contains("NOT FULLY CHECKED: damaged.esm, text.esm, empty.esm, gone.esm", RecordFlags.Summary(r));
    }

    [Fact]
    public void JsonHasExactlyTheseKeys()
    {
        var path = w.Patch("json", b =>
        {
            Bytes.SetU32(b, Bytes.Items(b).First(i => i.Sig == "QUST").Off + 8, 0x4020);
            return Bytes.RewriteHeader(b, f =>
            {
                f.RemoveAll(x => x.Type is "ONAM" or "INCC");
                f.Add(("ONAM", new byte[4]));
                f.Add(("INCC", new byte[4]));
            });
        });
        var json = RecordFlags.Json(Read(path, edid: "SFM_Quest")).ToJsonString();
        var o = System.Text.Json.JsonDocument.Parse(json).RootElement;
        JsonShape.Exactly(o, "root", "complete:bool", "type:string?", "copiesFound:number", "plugins:array");
        var p = JsonShape.Exactly(o.GetProperty("plugins")[0], "plugin", "plugin:string", "problem:string?", "header:object?", "records:number", "groups:number",
            "mastersNotFound:array", "pastEnd:array", "types:array", "deleted:array", "partialForms:array", "partialBitElsewhere:array", "copies:array", "editorIdsUnread:number");
        JsonShape.Exactly(p.GetProperty("header"), "header", "type:string", "flags:string", "flagNames:array", "formVersion:number", "headerVersion:number",
            "masters:array", "recordCount:number", "nextObjectId:string?", "author:string?", "description:string?", "onamCount:number", "incc:number", "problem:string?");
        JsonShape.Exactly(p.GetProperty("types")[0], "type", "type:string", "records:number", "withFlags:number", "flags:array");
        foreach (var list in new[] { "deleted", "partialForms", "copies" })
            JsonShape.Exactly(p.GetProperty(list)[0], list, "type:string", "formKey:string", "storedFormId:string", "editorId:string?", "editorIdUnread:bool",
                "flags:string", "flagNames:array", "formVersion:number");
    }

    /// <summary>Bits Mutagen names that this table leaves unnamed on purpose, because xEdit gives the bit another
    /// meaning or no meaning, or puts the name on another bit.</summary>
    static readonly HashSet<string> Disputed =
    [
        "AACT 80000", "CLFM 2", "COBJ 80000", "KEYM 2", "KYWD 80000", "PKIN 200", "SCOL 4", "STAT 40", "STAT 80", "STAT 20000", "STAT 10000000",
        "TRNS 8000", "WEAP 20000000",
    ];

    /// <summary>A Mutagen update that adds, moves or drops a flag name shows up here, so the table is looked at again.</summary>
    [Fact]
    public void EveryMutagenNameIsInTheTableOrListedAsDisputed()
    {
        var left = new HashSet<string>(Disputed);
        var wrong = new List<string>();
        foreach (var t in typeof(Npc).Assembly.GetTypes().Where(t => t.IsClass && !t.IsAbstract && typeof(IMajorRecordGetter).IsAssignableFrom(t)))
        {
            if (t.GetNestedType("MajorFlag") is not { } e || Checker.SigsOf(t) is not { Count: 1 } sigs) continue;
            var sig = sigs.Single();
            if (sig == "MISC") { Assert.Equal(["CalcFromComponents", "PackInUseOnly"], Enum.GetNames(e)); continue; }   // holds bit numbers, not bits
            foreach (var name in Enum.GetNames(e))
            {
                if (sig == "CONT" && name == "NavMeshIgnoreErosion") continue;   // the same value as NavMeshOnlyCut there
                var bit = unchecked((uint)Convert.ToInt64(Enum.Parse(e, name)));
                if (RecordFlagNames.Of(sig, bit) == null && !left.Remove($"{sig} {bit:X}")) wrong.Add($"{sig} {bit:X} {name}");
                if (RecordFlagNames.Of(sig, bit) != null && Disputed.Contains($"{sig} {bit:X}")) wrong.Add($"{sig} {bit:X} {name} is named");
            }
        }
        Assert.Empty(wrong);
        Assert.Empty(left);
    }

    // ---- the command line (FlagsCommand.cs) ----

    [Fact]
    public void FlagsCommandReportsPluginsAndArchives()
    {
        var mod = WithFlags("cli", ("KYWD", 0x20), ("QUST", 0x4000));
        var full = Path.Combine(w.Dir, World.Full);
        var noData = w.Sub("nodata");
        var (code, stdout, stderr) = ExeTests.RunSplit("flags", full, mod, "--data", noData, "--record", $"{w.FullKw.ID:X6}:{World.Full}", "--type", "kywd");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("TF_Keyword: flags 0x00000000 (none)", stdout);
        Assert.Contains("    DELETED  KYWD ", stdout);
        Assert.DoesNotContain("QUST", stdout);
        Assert.DoesNotContain("masters not found", stdout);   // they are in the plugin's own folder
        Assert.Contains("RESULT: 2 plugins, ", stdout);
        Assert.EndsWith(", 1 copy of the record", stdout.TrimEnd());

        // an archive alone: its masters are found with --masters-dir, and named when they aren't
        var zip = Path.Combine(w.Sub("zips"), "Mod-1.0.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(z, mod, "Data/" + Path.GetFileName(mod));
        (code, stdout, stderr) = ExeTests.RunSplit("flags", zip, "--data", noData, "--json");
        Assert.True(code == 0, stdout + stderr);
        var root = System.Text.Json.JsonDocument.Parse(stdout).RootElement;
        JsonShape.Exactly(root, "root", "tool:string", "version:string", "record:string?", "complete:bool", "type:string?", "copiesFound:number?", "plugins:array", "result:string");
        Assert.Equal((3, 1), (root.GetProperty("plugins")[0].GetProperty("mastersNotFound").GetArrayLength(), root.GetProperty("plugins")[0].GetProperty("partialForms").GetArrayLength()));
        (code, stdout, _) = ExeTests.RunSplit("flags", zip, "--data", noData, "--masters-dir", w.Dir);
        Assert.Equal(0, code);
        Assert.DoesNotContain("masters not found", stdout);
    }

    [Fact]
    public void FlagsCommandExitCodesAndRefusals()
    {
        var mod = w.Build("codes");
        var noData = w.Sub("nodata");
        (int Code, string Stdout, string Stderr) Flags(params string[] args) => ExeTests.RunSplit(["flags", .. args, "--data", noData]);
        var (code, stdout, _) = Flags(mod, "--record", "SFM_Nothing");
        Assert.Equal(1, code);
        Assert.Contains("0 copies of the record", stdout);
        var damaged = w.Patch("hurt", b => { Bytes.SetU32(b, Bytes.Items(b).Last(i => !i.Group).Off + 4, 0x00FFFFFF); return b; });
        (code, stdout, _) = Flags(damaged);
        Assert.Equal(2, code);
        Assert.EndsWith("NOT FULLY CHECKED: hurt.esm", stdout.TrimEnd());

        void Refused(string message, params string[] args)
        {
            var (c, o, e) = Flags(args);
            Assert.True(c == 2, $"{string.Join(' ', args)}: exit {c}\n{o}{e}");
            Assert.Contains(message, e);
            Assert.StartsWith("RESULT: CANNOT CHECK (", o);
        }
        Refused("flags needs a plugin or a mod archive");
        Refused("that file doesn't exist", Path.Combine(w.Dir, "gone.esm"));
        Refused("that is a folder", w.Dir);
        Refused("--type needs a Starfield record type", mod, "--type", "WXYZ");
        Refused("--max needs a whole number", mod, "--max", "-1");
        Refused("is a console FormID", mod, "--record", "0001295A");
        Refused("isn't a FormKey", mod, "--record", "12:My.esm");
    }
}
