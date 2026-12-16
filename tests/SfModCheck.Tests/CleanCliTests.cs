// `clean` (0.34.0), plan step B2: the command line, the inputs and the output folder (CleanCommand.cs; NOTES.md
// "## 0.34.0 (unreleased): clean" > "(e) The CLI"). Made-up files only: a fake Data folder is a folder holding a file
// named Starfield.esm. CleanCommand is new in 0.34.0, so these tests don't build on the code before it (and `clean`
// used to be read as a plugin name by check).
using System.IO.Compression;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class CleanCliTests
{
    static CleanArgs? P(params string[] a) => CleanCommand.Parse(a, out _, out _);
    static string? Err(params string[] a) { CleanCommand.Parse(a, out var e, out _); return e; }

    [Fact]
    public void Parse_TakesOneInputAndTheOptions()
    {
        var o = P("MyMod.esm", "--out", "D:\\Modding\\Out", "--preview", "--masters-dir", "a", "--masters-dir", "b", "--json")!;
        Assert.Equal("MyMod.esm", o.Input);
        Assert.Equal("D:\\Modding\\Out", o.Out);
        Assert.True(o.Preview && o.Json);
        Assert.Equal(["a", "b"], o.MastersDirs);
        Assert.False(o.Batch);

        var b = P("--mo2", "D:\\MO2", "--profile", "Default", "--all")!;
        Assert.True(b.Batch && b.All);
        Assert.Null(b.Input);

        // B5: a load order with one input is for "what cleaning gives back", not a batch run
        var g = P("MyMod.esm", "--plugins", "D:\\Modding\\Plugins.txt")!;
        Assert.True(g.LoadOrderGiven);
        Assert.False(g.Batch);

        CleanCommand.Parse(["--help"], out _, out var help);
        Assert.True(help);
    }

    [Theory]
    [InlineData("give the plugin, mod archive or folder")]
    [InlineData("one plugin, archive or folder per run", "A.esm", "B.esm")]
    [InlineData("add --all", "--plugins", "Plugins.txt")]
    [InlineData("--all needs a load order", "A.esm", "--all")]
    [InlineData("not both", "A.esm", "--plugins", "Plugins.txt", "--all")]
    [InlineData("--plugins or --mo2, not both", "--plugins", "P.txt", "--mo2", "D:\\MO2", "--all")]
    [InlineData("--profile belongs to --mo2", "A.esm", "--profile", "Default")]
    [InlineData("give --out once", "A.esm", "--out", "x", "--out", "y")]
    [InlineData("needs the output folder", "A.esm", "--out")]
    [InlineData("unknown option", "A.esm", "--restore-everything")]
    public void Parse_RefusesBadArguments(string expected, params string[] a) =>
        Assert.Contains(expected, Err(a));

    [Fact]
    public void Resolve_FindsEachKind()
    {
        using var s = new Sandbox();
        var data = s.Sub("Game\\Data");
        File.WriteAllBytes(Path.Combine(data, "Starfield.esm"), [0]);
        File.WriteAllBytes(Path.Combine(data, "InData.esm"), [0]);
        var mods = s.Sub("Mods");
        File.WriteAllBytes(Path.Combine(mods, "Loose.esp"), [0]);
        File.WriteAllBytes(Path.Combine(mods, "Mod-1.0.zip"), [0]);
        File.WriteAllBytes(Path.Combine(mods, "readme.txt"), [0]);

        Assert.Equal(new CleanInput(CleanInputKind.Plugin, Path.Combine(mods, "Loose.esp"), false), CleanCommand.Resolve(Path.Combine(mods, "Loose.esp"), data, out _, out _));
        Assert.Equal(new CleanInput(CleanInputKind.Archive, Path.Combine(mods, "Mod-1.0.zip"), false), CleanCommand.Resolve(Path.Combine(mods, "Mod-1.0.zip"), data, out _, out _));
        Assert.Equal(new CleanInput(CleanInputKind.Folder, mods, false), CleanCommand.Resolve(mods, data, out _, out _));
        // a plugin inside the Data folder, by path and by bare name
        Assert.Equal(new CleanInput(CleanInputKind.Plugin, Path.Combine(data, "InData.esm"), true), CleanCommand.Resolve(Path.Combine(data, "InData.esm"), data, out _, out _));
        Assert.Equal(new CleanInput(CleanInputKind.Plugin, Path.Combine(data, "InData.esm"), true), CleanCommand.Resolve("InData.esm", data, out _, out _));
        Assert.True(CleanCommand.Resolve(data, data, out _, out _)!.InData);

        Assert.Null(CleanCommand.Resolve(Path.Combine(mods, "readme.txt"), data, out var why, out _));
        Assert.Contains("isn't a plugin, a mod archive or a folder", why);
        Assert.Null(CleanCommand.Resolve("Missing.esm", data, out why, out _));
        Assert.Contains("has no Missing.esm", why);
    }

    [Fact]
    public void DefaultOut_BesideOrInDocuments()
    {
        using var s = new Sandbox();
        var mods = s.Sub("Mods");
        var docs = s.Sub("Docs");
        var day = new DateTime(2026, 12, 15);
        var plugin = new CleanInput(CleanInputKind.Plugin, Path.Combine(mods, "MyMod.esm"), false);
        Assert.Equal(Path.Combine(mods, "MyMod-cleaned"), CleanCommand.DefaultOut(plugin, docs, day));
        Assert.Equal(Path.Combine(mods, "Mod-1.0-cleaned"), CleanCommand.DefaultOut(new(CleanInputKind.Archive, Path.Combine(mods, "Mod-1.0.zip"), false), docs, day));
        Assert.Equal(Path.Combine(s.Dir, "Mods-cleaned"), CleanCommand.DefaultOut(new(CleanInputKind.Folder, mods + Path.DirectorySeparatorChar, false), docs, day));
        Assert.Equal(Path.Combine(docs, "sf-mod-check cleaned", "MyMod-2026-12-15"), CleanCommand.DefaultOut(plugin with { InData = true }, docs, day));
        // an existing default folder gets -2, then -3
        Directory.CreateDirectory(Path.Combine(mods, "MyMod-cleaned"));
        Assert.Equal(Path.Combine(mods, "MyMod-cleaned-2"), CleanCommand.DefaultOut(plugin, docs, day));
        Directory.CreateDirectory(Path.Combine(mods, "MyMod-cleaned-2"));
        Assert.Equal(Path.Combine(mods, "MyMod-cleaned-3"), CleanCommand.DefaultOut(plugin, docs, day));
    }

    [Fact]
    public void OutProblem_RefusesDataAFileAndAFullFolder()
    {
        using var s = new Sandbox();
        var game = s.Sub("Game");
        var data = s.Sub("Game\\Data");
        File.WriteAllBytes(Path.Combine(data, "Starfield.esm"), [0]);
        Assert.Contains("inside the game's folder", CleanCommand.OutProblem(Path.Combine(data, "Cleaned")));
        Assert.Contains("inside the game's folder", CleanCommand.OutProblem(data));
        Assert.Null(CleanCommand.OutProblem(Path.Combine(game, "Cleaned")));   // the game's own folder above Data is not Data
        var full = s.Sub("Full");
        File.WriteAllBytes(Path.Combine(full, "x.txt"), [0]);
        Assert.Contains("isn't empty", CleanCommand.OutProblem(full));
        Assert.Contains("that is a file", CleanCommand.OutProblem(Path.Combine(full, "x.txt")));
        Assert.Null(CleanCommand.OutProblem(s.Sub("Empty")));
        Assert.Null(CleanCommand.OutProblem(Path.Combine(s.Dir, "New")));
    }

    [Fact]
    public void Run_RefusesAnOfficialPluginAndBadArguments()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        File.WriteAllBytes(Path.Combine(data, "Starfield.esm"), [0]);
        var o = new StringWriter(); var e = new StringWriter();
        Assert.Equal(2, CleanCommand.Run(["Starfield.esm", "--data", data, "--quiet"], "0.0.0", "", o, e));
        Assert.Contains("official plugin", e.ToString());
        Assert.StartsWith("RESULT: CANNOT CLEAN", o.ToString().Trim());

        o = new StringWriter(); e = new StringWriter();
        Assert.Equal(2, CleanCommand.Run(["A.esm", "B.esm"], "0.0.0", "", o, e));
        Assert.Contains("RESULT: CANNOT CLEAN (bad arguments", o.ToString());

        o = new StringWriter();
        Assert.Equal(0, CleanCommand.Run(["--help"], "0.0.0", "", o, new StringWriter()));
        Assert.Contains("usage: sf-mod-check clean", o.ToString());
    }

    // ---- the run (step 5): made-up plugins from CleanHeaderTests.Build (World plus two made-up masters), cleaned by
    // the command in process with --data pointing at the World folder (no mirror: Program.cs turns that on). Before
    // step 5 the command stopped with exit 2 before writing, so every test below failed on the old code.

    static (int Exit, string Out, string Err) R(params string[] a)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var x = CleanCommand.Run(a, "0.0.0", "", o, e);
        return (x, o.ToString(), e.ToString());
    }

    /// <summary>A plugin with ITMs, four unused masters and an ONAM entry for its unchanged ref, at World\file.esm.</summary>
    static string Made(World w, string file, PluginStyle style = PluginStyle.Full)
    {
        var path = CleanHeaderTests.Build(w, file, style, CleanHeaderTests.Five);
        var b = File.ReadAllBytes(path);
        File.WriteAllBytes(path, CleanHeaderTests.WithHeader(b, [CleanHeaderTests.StoredId(b, "REFR")]));
        return path;
    }

    static string[] Names(string dir) => Directory.EnumerateFileSystemEntries(dir).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray();

    // 1. a plugin: cleaned into <name>-cleaned beside it, the input untouched; cleaning the result again finds nothing
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void Run_KeepsTheCleanedPluginThenFindsItClean(PluginStyle style)
    {
        using var w = new World();
        var path = Made(w, "run", style);
        var before = File.ReadAllBytes(path);
        var r = R(path, "--data", w.Dir, "--quiet");
        Assert.True(r.Exit == 0, r.Out + r.Err);
        var outDir = Path.Combine(w.Dir, "run-cleaned");
        var kept = Path.Combine(outDir, "run.esm");
        Assert.Equal([CleanReport.HtmlName, CleanReport.MdName, "run.esm", "run.esm" + CleanReceipt.Suffix], Names(outDir));   // B6: the two reports beside it
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.NotEqual(before, File.ReadAllBytes(kept));
        Assert.Contains("ITMs removed: ", r.Out);
        Assert.Contains($"masters dropped: {World.Full}, {World.Medium}, {World.Light}, {CleanHeaderTests.Spare}", r.Out);
        Assert.Contains("ONAM entry removed", r.Out);
        Assert.Contains("proof diff: passed", r.Out);
        Assert.Contains("proof gap: passed", r.Out);
        Assert.Contains("proof check: passed", r.Out);
        Assert.Contains($"kept {kept}", r.Out);
        Assert.Contains($"RESULT: CLEANED (1 cleaned; output folder: {outDir})", r.Out);
        // the kept file's masters are in the Data folder (--data), not beside it
        var again = R(kept, "--data", w.Dir, "--quiet");
        Assert.True(again.Exit == 0, again.Out + again.Err);
        Assert.Contains("already clean: nothing to fix (already cleaned by sf-mod-check 0.0.0 on ", again.Out);   // B6: the receipt beside the kept copy
        // B6: every run that writes leaves its reports, so the second run's folder holds only them
        var again2 = Path.Combine(outDir, "run-cleaned");
        Assert.Contains($"RESULT: ALREADY CLEAN (1 already clean; only the reports written, in {again2})", again.Out);
        Assert.Equal([CleanReport.HtmlName, CleanReport.MdName], Names(again2));
        Assert.Equal([CleanReport.HtmlName, CleanReport.MdName, "run-cleaned", "run.esm", "run.esm" + CleanReceipt.Suffix], Names(outDir));
    }

    // 1b. B11 (code-review round 1, finding 2): a localized plugin whose override of a localized master's MISC is
    // unchanged (FULL included). The ITM pass read the plugin from memory without its string files, so it missed the
    // ITM, while the check proof (read with them) found it: "proof check" failed and nothing was kept.
    [Fact]
    public void Run_RemovesALocalizedItm()
    {
        using var w = new World();
        var nogap = new WriteOptions { GapCheck = false, FixEffects = false };
        var m = Plugin.New("LocBase.esm", PluginStyle.Full, "test", "made-up localized master", localized: true);
        m.MiscItems.AddNew("LB_Rock").Name = Localized.Text("Lucky Rock");
        using (var g = new GameData(w.Dir)) PluginWriter.Write(m, w.Dir, g, nogap);
        using (var g = new GameData(w.Dir))
        {
            var b = g.Open("LocBase.esm");
            var mod = Plugin.New("SfmLoc.esm", PluginStyle.Full, "test", "localized ITM test plugin", localized: true);
            mod.MiscItems.GetOrAddAsOverride(b.MiscItems.Single());
            mod.Keywords.AddNew("SL_Keyword");
            PluginWriter.Write(mod, w.Dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [Mutagen.Bethesda.Plugins.ModKey.FromFileName("LocBase.esm")] });
        }
        var path = Path.Combine(w.Dir, "SfmLoc.esm");
        Assert.True(File.Exists(Path.Combine(w.Dir, "Strings", "SfmLoc_en.STRINGS")), "the test plugin's string files weren't written");
        // check (reading the file) finds the ITM; Mutagen's read from memory, even told where the string files are,
        // reads the name empty (why clean reads a localized plugin from a temporary file now)
        Assert.Equal(1, Checker.Run(new Options { Plugin = path, DataDir = w.Dir, DataIsOwnFolder = true, MastersDirs = [w.Dir], NoAssets = true }).Itms);
        using (var set = DataFolder.MastersFor(w.Dir))
        {
            set.Open("LocBase.esm");
            using (var sm = StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(File.ReadAllBytes(path)), StarfieldRelease.Starfield, ModKey.FromFileName("SfmLoc.esm"), Clean.StreamParams(path, set.ReadParams())))
                Assert.NotEqual("Lucky Rock", sm.MiscItems.Single().Name?.String);
            using var view = new BytesView(File.ReadAllBytes(path), "SfmLoc.esm", set.ReadParams(), path);
            Assert.Equal("Lucky Rock", view.Mod.MiscItems.Single().Name?.String);
        }
        var r = R(path, "--data", w.Dir, "--quiet");
        Assert.True(r.Exit == 0, r.Out + r.Err);
        Assert.True(r.Out.Contains("ITMs removed: 1 ") && r.Out.Contains("proof check: passed"), r.Out);
        Assert.Contains($"kept {Path.Combine(w.Dir, "SfmLoc-cleaned", "SfmLoc.esm")}", r.Out);
    }

    // 2. --preview: the proofs run and only the two reports are written (no plugin, no receipt, no temporary file)
    [Fact]
    public void Run_PreviewWritesOnlyTheReports()
    {
        using var w = new World();
        var path = Made(w, "pv");
        var r = R(path, "--data", w.Dir, "--preview", "--quiet");
        Assert.True(r.Exit == 0, r.Out + r.Err);
        Assert.Contains("preview: every proof passed, not written", r.Out);
        var pv = Path.Combine(w.Dir, "pv-cleaned");
        Assert.Contains($"RESULT: PREVIEW (1 would be cleaned; only the reports written, in {pv})", r.Out);
        Assert.Contains("a preview writes only the reports, no plugin and no receipt", r.Out);
        Assert.Equal([CleanReport.HtmlName, CleanReport.MdName], Names(pv));
        Assert.Contains("This was a preview: no cleaned plugin and no receipt was written", File.ReadAllText(Path.Combine(pv, CleanReport.MdName)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(w.Dir, "*.tmp-*"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetTempPath(), "pv.esm.tmp-*"));
    }

    // 3. a folder of two plugins and a damaged one: both are kept in <folder>-cleaned, the damaged one is refused and
    // the run exits 2 (the worst code); --json gives the same in one object
    [Fact]
    public void Run_CleansAFolderAndRefusesADamagedPlugin()
    {
        using var w = new World();
        var mods = w.Sub("mods");
        foreach (var n in new[] { "one", "two" }) File.Move(Made(w, n, n == "one" ? PluginStyle.Full : PluginStyle.Medium), Path.Combine(mods, n + ".esm"));
        File.WriteAllText(Path.Combine(mods, "broken.esp"), "not a plugin at all, just some text");
        var r = R(mods, "--data", w.Dir, "--quiet");
        Assert.True(r.Exit == 2, r.Out + r.Err);
        var outDir = Path.Combine(w.Dir, "mods-cleaned");
        Assert.Equal([CleanReport.HtmlName, CleanReport.MdName, "one.esm", "one.esm" + CleanReceipt.Suffix, "two.esm", "two.esm" + CleanReceipt.Suffix], Names(outDir));
        Assert.Contains("broken.esp:\n  REFUSED: it is damaged", r.Out.Replace("\r\n", "\n"));
        Assert.Contains("RESULT: NOT ALL CLEANED (2 cleaned, 1 refused; output folder:", r.Out);

        Directory.Delete(outDir, true);
        var j = R(mods, "--data", w.Dir, "--json");
        Assert.Equal(2, j.Exit);
        using var doc = System.Text.Json.JsonDocument.Parse(j.Out);
        var plugins = doc.RootElement.GetProperty("plugins").EnumerateArray().ToList();
        Assert.Equal(["broken.esp", "one.esm", "two.esm"], plugins.Select(p => p.GetProperty("name").GetString()));
        Assert.Equal(["refused", "cleaned", "cleaned"], plugins.Select(p => p.GetProperty("result").GetString()));
        Assert.Equal(4, plugins[1].GetProperty("mastersDropped").GetArrayLength());
        Assert.Equal(2, doc.RootElement.GetProperty("exitCode").GetInt32());
    }

    // 4. an archive: the output copies its layout byte for byte, with the cleaned plugin in place
    [Fact]
    public void Run_CopiesAnArchivesLayoutWithTheCleanedPlugin()
    {
        using var w = new World();
        var path = Made(w, "arch");
        var zip = Path.Combine(w.Sub("zips"), "Arch-1.0.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            z.CreateEntryFromFile(path, "Data/arch.esm");
            using (var s = new StreamWriter(z.CreateEntry("readme.txt").Open())) s.Write("read me");
        }
        File.Delete(path);   // the masters stay in the World folder (--data); the plugin is only in the archive
        var r = R(zip, "--data", w.Dir, "--quiet");
        Assert.True(r.Exit == 0, r.Out + r.Err);
        var outDir = Path.Combine(w.Dir, "zips", "Arch-1.0-cleaned");
        Assert.Equal("read me", File.ReadAllText(Path.Combine(outDir, "readme.txt")));
        Assert.True(File.Exists(Path.Combine(outDir, "Data", "arch.esm")));
        Assert.Contains("proof check: passed", r.Out);
        Assert.Contains($"kept {Path.Combine(outDir, "Data", "arch.esm")}", r.Out);
    }

    // 5. a proof fails on a deliberate bad write: exit 1, nothing kept, no output folder left behind
    [Fact]
    public void Run_ExitsOneWhenAProofFails()
    {
        using var w = new World();
        var path = Made(w, "bad");
        EditProof.CorruptForTest = bytes =>
        {
            var at = Enumerable.Range(0, bytes.Length - 12).First(i => bytes.AsSpan(i, 12).SequenceEqual("SFM_Keyword\0"u8));
            bytes[at + 10] = (byte)'e';
            return bytes;
        };
        (int Exit, string Out, string Err) r;
        try { r = R(path, "--data", w.Dir, "--quiet"); }
        finally { EditProof.CorruptForTest = null; }
        Assert.True(r.Exit == 1, r.Out + r.Err);
        Assert.Contains("NOT KEPT: the diff proof failed", r.Out);
        var badOut = Path.Combine(w.Dir, "bad-cleaned");   // B6: only the reports, which name the failure
        Assert.Contains($"RESULT: PROOF FAILED (1 not kept (a proof failed); only the reports written, in {badOut})", r.Out);
        Assert.Equal([CleanReport.HtmlName, CleanReport.MdName], Names(badOut));
        Assert.Contains("the diff proof failed", File.ReadAllText(Path.Combine(badOut, CleanReport.MdName)));
    }

    // review round 6: an error no plugin's run catches (here one that must stop the run) still ends in one RESULT
    // line and exit 2, as every other command does, never an unhandled exception
    [Fact]
    public void Run_UncaughtErrorEndsInOneResultLine()
    {
        using var w = new World();
        var path = Made(w, "boom");
        EditProof.CorruptForTest = _ => throw new InsufficientExecutionStackException("test stop");
        (int Exit, string Out, string Err) r;
        try { r = R(path, "--data", w.Dir, "--quiet"); }
        finally { EditProof.CorruptForTest = null; }
        Assert.True(r.Exit == 2, r.Out + r.Err);
        Assert.Contains("RESULT: CANNOT CLEAN (InsufficientExecutionStackException: test stop)", r.Out);
        Assert.False(Directory.Exists(Path.Combine(w.Dir, "boom-cleaned")) && Names(Path.Combine(w.Dir, "boom-cleaned")).Any(n => n.EndsWith(".esm")));
    }

    // review round 6: --log naming a file inside a new --out folder doesn't make that folder look used
    [Fact]
    public void Run_LogInsideTheOutFolderIsAllowed()
    {
        using var w = new World();
        var path = Made(w, "logged");
        var outDir = w.Sub("cleanout");
        var log = Path.Combine(outDir, "clean-log.txt");
        var r = R(path, "--data", w.Dir, "--out", outDir, "--log", log, "--quiet");
        Assert.True(r.Exit == 0, r.Out + r.Err);
        Assert.True(File.Exists(Path.Combine(outDir, "logged.esm")), r.Out + r.Err);
        Assert.True(File.Exists(log));
    }
}
