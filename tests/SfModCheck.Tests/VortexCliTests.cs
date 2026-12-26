// --vortex-loadorder, --vortex-modlist and --vortex-staging (0.38.1) through the built program, on a made-up game: Base.esm
// in Data, and every mod in its own folder of a Vortex staging folder, none of them deployed. Before 0.38.1 the options
// are unknown (exit 2).
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Starfield.Assets;
using Xunit;

namespace SfModCheck.Tests;

public class VortexCliTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>ModA.esm (value 10, a loose model in its own folder) and ModB.esm (weight 2) override Base.esm's B_Misc,
    /// so ModA's value is lost to ModB in the export's order; Off.esm is disabled.</summary>
    sealed class Staged : Sandbox
    {
        public readonly string Data, Staging, Export, Modlist;

        public Staged()
        {
            Data = Sub(Path.Combine("Game", "Data"));
            Staging = Sub("staging");
            Export = Path.Combine(Dir, "loadorder.json");
            Modlist = Path.Combine(Dir, "modlist.json");
            var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
            var misc = b.MiscItems.AddNew("B_Misc");
            misc.Value = 5;
            misc.Weight = 1;
            using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);
            Mod("ModA-1", "ModA.esm", m =>
            {
                m.Value = 10;
                m.Model = new Model { File = new AssetLink<StarfieldModelAssetType>("VortexTest\\Thing.nif") };
            });
            var loose = Path.Combine(Staging, "ModA-1", "meshes", "VortexTest");
            Directory.CreateDirectory(loose);
            File.WriteAllBytes(Path.Combine(loose, "Thing.nif"), new byte[4]);
            Mod("ModB-1", "ModB.esm", m => m.Weight = 2);
            Mod("Off-1", "Off.esm", m => m.Value = 99);
            Entries(("base.esm", null, true), ("moda.esm", "ModA-1", true), ("modb.esm", "ModB-1", true), ("off.esm", "Off-1", false));
            Mods("ModA-1", "ModB-1", "Off-1");
        }

        /// <summary>Writes a light mod that overrides B_Misc into a staging folder, or into another folder.</summary>
        public string Mod(string folder, string name, Action<MiscItem> change, string? dir = null)
        {
            dir ??= Path.Combine(Staging, folder);
            Directory.CreateDirectory(dir);
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            change(mod.MiscItems.GetOrAddAsOverride(g.Open("Base.esm").MiscItems.First()));
            PluginWriter.Write(mod, dir, g, NoGap);
            return Path.Combine(dir, name);
        }

        public void Entries(params (string Name, string? Mod, bool On)[] entries) => File.WriteAllText(Export,
            JsonSerializer.Serialize(entries.Select(e => e.Mod == null ? new { id = e.Name, name = e.Name, enabled = e.On }
                : (object)new { id = e.Name, name = e.Name, enabled = e.On, modId = e.Mod })));

        public void Mods(params string[] ids) => File.WriteAllText(Modlist,
            JsonSerializer.Serialize(ids.Select(id => new { name = id, vortexId = id, enabled = true })));

        public void Loose(string mod, string rel, string? text = null)
        {
            var path = Path.Combine(Path.Combine(Staging, mod), rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text ?? mod);
        }

        /// <summary>Vortex's deployment record: which mod each file in Data came from.</summary>
        public void Record(params (string File, string Mod)[] files) => VortexRecord.Write(Data, Staging, files);

        /// <summary>ba2 find with --json: each name's winning holders ("mod folder/name" or the archive) and why it isn't settled.</summary>
        public Dictionary<string, (string[] Winners, string? Open)> Find(string pattern, params string[] more)
        {
            var (_, stdout, _) = Run("ba2", ["find", pattern, "--json", .. more]);
            using var doc = JsonDocument.Parse(stdout);
            return doc.RootElement.GetProperty("files").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!, f => (
                f.GetProperty("holders").EnumerateArray().Where(h => h.GetProperty("winner").GetBoolean())
                    .Select(h => h.TryGetProperty("path", out var p) ? Path.GetRelativePath(Dir, p.GetString()!).Replace('\\', '/') : h.GetProperty("archive").GetString()!).ToArray(),
                f.GetProperty("notSettled").GetString()));
        }

        public (int Code, string Stdout, string Stderr) Run(string command, params string[] more) => ExeTests.RunSplit(
            [command, .. more, "--vortex-loadorder", Export, "--vortex-modlist", Modlist, "--vortex-staging", Staging, "--data", Data]);
    }

    static string Text(string folder) => string.Join("\n", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .Where(f => Path.GetExtension(f) is ".md" or ".html" or ".json" or ".txt").Select(File.ReadAllText));

    [Fact]
    public void Conflict_reads_mods_that_are_not_deployed_and_leaves_the_folders_as_they_were()
    {
        using var v = new Staged();
        string[] Files() => Directory.EnumerateFiles(v.Dir, "*", SearchOption.AllDirectories).Where(f => !f.Contains("report"))
            .Select(f => $"{f} {new FileInfo(f).Length} {File.GetLastWriteTimeUtc(f).Ticks}").Order().ToArray();
        var before = Files();
        var report = Path.Combine(v.Dir, "report");

        var (code, stdout, stderr) = v.Run("conflict", "--out", report);

        Assert.Equal(0, code);
        Assert.StartsWith("RESULT: OK, 1 lost-change entries (0 official, 1 mod vs mod)", ExeTests.ResultLine(stdout));
        Assert.Contains("plugins: 4 listed, 1 disabled; read from: staging 3, Data 1", stderr);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(report, "conflicts.json")));
        var json = doc.RootElement;
        Assert.StartsWith("Vortex load order ", json.GetProperty("loadOrderSource").GetString());
        Assert.Equal(["Base.esm", "ModA.esm", "ModB.esm"], json.GetProperty("loadOrder").EnumerateArray().Select(p => p.GetProperty("FileName").GetString()));
        Assert.Empty(json.GetProperty("missingAssets").EnumerateArray());   // the loose model in ModA's staging folder
        Assert.Empty(json.GetProperty("loadOrderProblems").EnumerateArray());
        // the prompt names the staging folder and a new export, not a Plugins.txt
        var text = Text(report);
        Assert.Contains("under " + v.Staging, File.ReadAllText(Path.Combine(report, "report.md")));
        Assert.Contains("--vortex-loadorder <the new load order export> --vortex-modlist <the new modlist export> --vortex-staging", text.Replace("&lt;", "<").Replace("&gt;", ">"));
        Assert.DoesNotContain("copy of my load order", text);
        Assert.Equal(before, Files());
    }

    [Fact]
    public void The_options_that_do_not_go_together_are_refused()
    {
        using var v = new Staged();
        foreach (var (name, value) in new[] { ("--plugins", "p.txt"), ("--mo2", v.Dir), ("--profile", "Main"), ("--plugin", "My.esm") })
        {
            var (code, stdout, stderr) = ExeTests.RunSplit("find", "B_Misc", "--vortex-loadorder", v.Export, name, value);
            Assert.Equal(2, code);
            Assert.Contains("RESULT: CANNOT CHECK (", stdout);
            Assert.Contains(name, stderr);
        }
        // the staged mods are read only with the modlist: nothing else says which of them are enabled
        foreach (var command in CommandTable.All.Where(c => c.Option("--vortex-staging") != null).Select(c => c.Name))
        {
            var (code, stdout, stderr) = ExeTests.RunSplit([.. command.Split(' '), .. command is "conflict" or "patch" or "overrides" ? Array.Empty<string>() : ["B_Misc"],
                "--vortex-loadorder", v.Export, "--vortex-staging", v.Staging, "--data", v.Data]);
            Assert.Equal(2, code);
            Assert.Contains("(--vortex-staging without --vortex-modlist)", stdout);
            Assert.Contains("needs --vortex-modlist", stderr);
            Assert.Contains("which of the staged mods are enabled", stderr);
        }
        foreach (var (name, value) in new[] { ("--vortex-modlist", v.Modlist), ("--vortex-staging", v.Staging) })
        {
            var (code, stdout, stderr) = ExeTests.RunSplit("find", "B_Misc", name, value);
            Assert.Equal(2, code);
            Assert.Contains($"RESULT: CANNOT CHECK ({name} without --vortex-loadorder)", stdout);
            Assert.Contains("needs --vortex-loadorder", stderr);
        }
    }

    [Fact]
    public void Swapped_exports_and_a_folder_are_named_for_what_they_are()
    {
        using var v = new Staged();
        var (code, _, stderr) = ExeTests.RunSplit("find", "B_Misc", "--vortex-loadorder", v.Modlist, "--data", v.Data);
        Assert.Equal(2, code);
        Assert.Contains("it is a modlist export, which goes with --vortex-modlist", stderr);
        (code, _, stderr) = ExeTests.RunSplit("find", "B_Misc", "--vortex-loadorder", v.Export, "--vortex-modlist", v.Export, "--data", v.Data);
        Assert.Equal(2, code);
        Assert.Contains("it lists plugins, so it is a load order export", stderr);
        (code, _, stderr) = ExeTests.RunSplit("find", "B_Misc", "--vortex-loadorder", v.Staging, "--data", v.Data);
        Assert.Equal(2, code);
        Assert.Contains("it is a folder", stderr);
        foreach (var file in new[] { v.Export, v.Modlist })
        {
            (code, _, stderr) = ExeTests.RunSplit("conflict", "--plugins", file, "--data", v.Data, "--out", Path.Combine(v.Dir, "report"));
            Assert.Equal(2, code);
            Assert.Contains("is a Vortex export, not a Plugins.txt", stderr);
        }
    }

    [Fact]
    public void The_log_never_goes_over_an_export()
    {
        using var v = new Staged();
        // the shapes that the reader takes: a wrapper with only a version, entries with only a name
        var wrapper = Path.Combine(v.Dir, "wrapper.json");
        File.WriteAllText(wrapper, "{\"version\":1,\"entries\":[{\"name\":\"moda.esm\"},{\"name\":\"notes.txt\"}]}");
        foreach (var file in new[] { v.Export, v.Modlist, wrapper })
        {
            var before = File.ReadAllText(file);
            var (code, _, stderr) = v.Run("find", "B_Misc", "--log", file);
            Assert.Equal(2, code);
            Assert.Contains("is already a Vortex export", stderr);
            Assert.Equal(before, File.ReadAllText(file));
        }
    }

    [Fact]
    public void Extra_data_wins_over_the_staged_copy_and_settles_a_plugin_left_out()
    {
        using var v = new Staged();
        var extra = v.Sub("extra");
        v.Mod("", "ModB.esm", m => m.Weight = 7, extra);
        Assert.Contains("    Weight: 7", v.Run("find", "B_Misc", "--extra-data", extra).Stdout);

        // two staged copies of ModB.esm differ, and the export names neither mod
        v.Mod("ModB-2", "ModB.esm", m => m.Weight = 3);
        v.Entries(("base.esm", null, true), ("moda.esm", "ModA-1", true), ("modb.esm", null, true));
        v.Mods("ModA-1", "ModB-1", "ModB-2");
        // ModB.esm may be the winner of any record, so the commands that answer about one record name none
        foreach (var command in new[] { "find", "cell", "lines", "scenes", "overrides", "conflict", "patch" })
            foreach (var form in new[] { "--quiet", "--json" })
            {
                var (code, said, why) = v.Run(command, command switch
                {
                    "overrides" => [form],
                    "conflict" or "patch" => ["--quiet", "--out", Path.Combine(v.Dir, "stopped")],
                    _ => ["B_Misc", form],
                });
                Assert.False(Directory.Exists(Path.Combine(v.Dir, "stopped")));
                Assert.Equal(2, code);
                Assert.Contains("which copy of ModB.esm wins", said.Replace("\\u0027", "'"));
                Assert.DoesNotContain("winner", said);
                Assert.Contains("ModB.esm: two or more staged mods hold it with different content", why);
            }
        var (_, stdout, stderr) = v.Run("find", "B_Misc", "--extra-data", extra);
        Assert.Contains("    Weight: 7", stdout);
        Assert.DoesNotContain("two or more staged mods", stderr);
    }

    [Fact]
    public void Mods_of_another_profile_deployed_in_Data_are_named()
    {
        using var v = new Staged();
        File.WriteAllText(Path.Combine(v.Data, "vortex.deployment.starfield-data-folder.json"),
            JsonSerializer.Serialize(new { files = new[] { new { relPath = "ModA.esm", source = "ModA-1" }, new { relPath = "meshes\\x.nif", source = "Other-1" } } }));
        var (code, _, stderr) = v.Run("find", "B_Misc");
        Assert.Equal(0, code);
        Assert.Contains("1 mod that this export doesn't enable is deployed in Data (Other-1)", stderr);
    }

    [Fact]
    public void Patch_leaves_out_an_older_patch_and_says_how_to_check_the_new_one_with_Vortex()
    {
        using var v = new Staged();
        var outDir = Path.Combine(v.Dir, "patch");
        Assert.Equal(0, v.Run("patch", "--out", outDir).Code);
        var report = File.ReadAllText(Path.Combine(outDir, "patch-report.md"));
        Assert.Contains("drop the zip on Vortex's Mods page", report);
        Assert.Contains("sf-mod-check conflict --vortex-loadorder <the new load order export>", report);
        Assert.Equal(["*Base.esm", "*ModA.esm", "*ModB.esm", "Off.esm", "*ConflictPatch.esm"], File.ReadAllLines(Path.Combine(outDir, "Plugins-with-patch.txt")));

        // the patch installed in Vortex and the load order exported again: nothing is lost, and a new patch replaces it
        Directory.CreateDirectory(Path.Combine(v.Staging, "Patch-1"));
        File.Copy(Path.Combine(outDir, "ConflictPatch.esm"), Path.Combine(v.Staging, "Patch-1", "ConflictPatch.esm"));
        v.Entries(("base.esm", null, true), ("moda.esm", "ModA-1", true), ("modb.esm", "ModB-1", true), ("conflictpatch.esm", "Patch-1", true));
        v.Mods("ModA-1", "ModB-1", "Patch-1");
        Assert.Contains("0 lost-change entries", v.Run("conflict", "--out", Path.Combine(v.Dir, "report")).Stdout);
        var (code, _, stderr) = v.Run("patch", "--out", Path.Combine(v.Dir, "patch2"));
        Assert.Equal(0, code);
        Assert.Contains("your load order already has ConflictPatch.esm; it is left out", stderr);
        Assert.Equal(File.ReadAllBytes(Path.Combine(outDir, "ConflictPatch.esm")).Length, new FileInfo(Path.Combine(v.Dir, "patch2", "ConflictPatch.esm")).Length);
        // never into a staged mod
        (code, _, stderr) = v.Run("patch", "--out", Path.Combine(v.Staging, "ModA-1"));
        Assert.Equal(2, code);
        Assert.Contains("inside Vortex's staging folder", stderr);
    }

    [Fact]
    public void A_circle_of_winners_stops_patch_and_the_other_commands_read_the_right_plugin()
    {
        using var v = new Staged();
        // ModB-2 holds an older ModB.esm and wins a mesh over ModB-1, which wins the plugin (the last deploy)
        v.Mod("ModB-2", "ModB.esm", m => m.Weight = 3);
        foreach (var mod in new[] { "ModB-1", "ModB-2" })
        {
            Directory.CreateDirectory(Path.Combine(v.Staging, mod, "meshes"));
            File.WriteAllText(Path.Combine(v.Staging, mod, "meshes", "b.nif"), mod);
        }
        v.Record(("meshes/b.nif", "ModB-2"), ("ModB.esm", "ModB-1"));
        v.Mods("ModB-2", "ModA-1", "ModB-1");

        Assert.Contains("    Weight: 2", v.Run("find", "B_Misc").Stdout);
        var (code, stdout, stderr) = v.Run("patch", "--out", Path.Combine(v.Dir, "patch"));
        Assert.Equal(2, code);
        Assert.Contains("RESULT: CANNOT BUILD (the staged mods win over each other in a circle)", stdout);
        Assert.Contains("ModB.esm is in two staged mods", stderr);
        Assert.False(Directory.Exists(Path.Combine(v.Dir, "patch")));
        // each file's own winner is marked, whichever mod's folder comes first
        Assert.Equal(["staging/ModB-2/meshes/b.nif"], v.Find("meshes/b.nif")["meshes\\b.nif"].Winners);
        Assert.Equal(["staging/ModB-1/ModB.esm"], v.Find("modb.esm")["modb.esm"].Winners);
        // the same when the export names no mod for the plugin
        v.Entries(("base.esm", null, true), ("moda.esm", "ModA-1", true), ("modb.esm", null, true));
        (_, stdout, stderr) = v.Run("find", "B_Misc");
        Assert.Contains("    Weight: 2", stdout);
        Assert.DoesNotContain("because the winners go in a circle (first: ModB.esm", stderr);
        Assert.Equal(2, v.Run("patch", "--out", Path.Combine(v.Dir, "patch")).Code);
    }

    [Fact]
    public void A_loose_file_nothing_settles_is_named_with_the_result()
    {
        using var v = new Staged();
        foreach (var mod in new[] { "ModA-1", "ModB-1" })
        {
            Directory.CreateDirectory(Path.Combine(v.Staging, mod, "meshes"));
            File.WriteAllText(Path.Combine(v.Staging, mod, "meshes", "b.nif"), mod);
        }
        Assert.Contains("load-order problem: 1 file is in two or more staged mods with different content and it isn't known which wins (meshes\\b.nif), so the copy used may be the wrong one",
            v.Run("ba2", "find", "meshes/b.nif").Stdout);
    }

    [Fact]
    public void Ba2_find_marks_every_file_that_is_not_settled_and_no_winner_on_it()
    {
        using var v = new Staged();
        for (int i = 0; i < 5; i++) { v.Loose("ModA-1", $"meshes/l{i}.nif"); v.Loose("ModB-1", $"meshes/l{i}.nif"); }
        v.Loose("ModA-1", "meshes/own.nif");
        foreach (var mods in new[] { new[] { "ModA-1", "ModB-1" }, ["ModB-1", "ModA-1"] })
        {
            v.Mods(mods);
            var files = v.Find("meshes/*.nif", "--quiet");
            for (int i = 0; i < 5; i++)
            {
                Assert.Empty(files[$"meshes\\l{i}.nif"].Winners);
                Assert.Contains("nothing says which wins", files[$"meshes\\l{i}.nif"].Open);
            }
            Assert.Equal((1, null), (files["meshes\\own.nif"].Winners.Length, files["meshes\\own.nif"].Open));
            var text = v.Run("ba2", "find", "meshes/l*.nif", "--quiet").Stdout;
            Assert.DoesNotContain("<- wins", text);
            Assert.Equal(5, text.Split("  not settled: ").Length - 1);
            Assert.Contains("; 5 not settled (no copy is known to win)", ExeTests.ResultLine(text));
        }
    }

    [Fact]
    public void Ba2_find_believes_the_last_deploy_only_for_the_mods_it_had()
    {
        using var v = new Staged();
        v.Loose("ModA-1", "meshes/x.nif"); v.Loose("Retex-1", "meshes/x.nif");
        v.Record(("ModA.esm", "ModA-1"), ("meshes/x.nif", "Retex-1"), ("meshes/old.nif", "Gone-1"));
        Directory.CreateDirectory(Path.Combine(v.Data, "meshes"));
        File.WriteAllText(Path.Combine(v.Data, "meshes", "old.nif"), "old");
        v.Mods("ModA-1", "Retex-1");
        var stdout = v.Run("ba2", "find", "meshes/*.nif").Stdout;
        Assert.Matches(@"Retex-1\Smeshes\Sx\.nif   <- wins", stdout);
        // a file whose mod is gone: the next deploy takes it away
        Assert.Matches(@"old\.nif\r?\n  not settled: .*Gone-1", stdout);

        // a mod that wasn't in that deploy may win now
        v.Loose("ModB-1", "meshes/x.nif");
        v.Mods("ModA-1", "Retex-1", "ModB-1");
        var x = v.Find("meshes/x.nif").Single().Value;
        Assert.Empty(x.Winners);
        Assert.Contains("ModB-1 wasn't in it", x.Open);
    }

    [Fact]
    public void A_file_override_settles_a_plugin_for_the_record_commands()
    {
        using var v = new Staged();
        v.Mod("ModB-2", "ModB.esm", m => m.Weight = 3);
        File.WriteAllText(v.Modlist, JsonSerializer.Serialize(new object[]
        {
            new { name = "ModA-1", vortexId = "ModA-1", enabled = true }, new { name = "ModB-1", vortexId = "ModB-1", enabled = true },
            new { name = "ModB-2", vortexId = "ModB-2", enabled = true, rules = new[] { new { type = "after", reference = new { id = "ModB-1" } } },
                fileOverrides = new[] { @"C:\Games\Starfield\Data\ModB.esm" } },
        }));
        var (code, stdout, _) = v.Run("find", "B_Misc");
        Assert.Equal(0, code);
        Assert.Contains("    Weight: 2", stdout);
    }

    /// <summary>ModB.esm is left out, so its archive isn't loaded; the file it holds is in ModA's archive too.</summary>
    [Fact]
    public void Ba2_find_names_no_winner_when_a_later_archive_of_a_left_out_plugin_has_the_file()
    {
        using var v = new Staged();
        void Archive(string mod, string name, params string[] files) => File.WriteAllBytes(Path.Combine(v.Staging, mod, name),
            TriageScriptsTests.Ba2(files.Select(f => ($"meshes/{f}.nif", new byte[] { 1 }, false)).ToArray()));
        Archive("ModA-1", "ModA - Main.ba2", "both", "a");
        Archive("ModB-1", "ModB - Main.ba2", "both", "last", "b");
        v.Mod("Last-1", "Last.esm", m => m.Weight = 9);
        Archive("Last-1", "Last - Main.ba2", "last");
        v.Mod("ModB-2", "ModB.esm", m => m.Weight = 3);
        v.Entries(("base.esm", null, true), ("moda.esm", "ModA-1", true), ("modb.esm", "ModB-1", true), ("last.esm", "Last-1", true));
        v.Mods("ModA-1", "ModB-1", "ModB-2", "Last-1");

        var files = v.Find("meshes/*.nif");

        Assert.Equal(["meshes\\a.nif", "meshes\\both.nif", "meshes\\last.nif"], files.Keys.Where(k => !k.Contains("vortextest")).Order(StringComparer.Ordinal));
        Assert.Empty(files["meshes\\both.nif"].Winners);
        Assert.Contains("ModB - Main.ba2 has it too and loads later, but its plugin ModB.esm was left out", files["meshes\\both.nif"].Open);
        Assert.Equal((1, null), (files["meshes\\a.nif"].Winners.Length, files["meshes\\a.nif"].Open));
        Assert.Equal(["Last - Main.ba2"], files["meshes\\last.nif"].Winners);   // loads after ModB's
    }

    /// <summary>An official Creation listed after the left-out plugin loads before every mod, so it doesn't say where the
    /// plugin loads; and a plugin skipped for want of a left-out master would load its archives too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ba2_find_names_no_winner_when_an_archive_of_a_plugin_that_would_load_later_has_the_file(bool official)
    {
        using var v = new Staged();
        void Archive(string mod, string name) => File.WriteAllBytes(Path.Combine(v.Staging, mod, name), TriageScriptsTests.Ba2(("meshes/m.nif", new byte[] { 1 }, false)));
        Archive("ModA-1", "ModA - Main.ba2");
        v.Mod("ModB-2", "ModB.esm", m => m.Weight = 3);
        if (official)
        {
            Archive("ModB-1", "ModB - Main.ba2");
            v.Mod("", "SFBGS019.esm", m => m.Weight = 4, v.Data);
        }
        else
        {
            using var g = new GameData(v.Data, extraDirs: [Path.Combine(v.Staging, "ModB-1")]);
            var mod = Plugin.New("AddOn.esm", PluginStyle.Light, "test", "made-up mod");
            mod.MiscItems.GetOrAddAsOverride(g.Open("ModB.esm").MiscItems.First()).Weight = 8;
            var dir = v.Sub(Path.Combine("staging", "AddOn-1"));
            PluginWriter.Write(mod, dir, g, new() { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName("Base.esm"), ModKey.FromFileName("ModB.esm")] });
            Archive("AddOn-1", "AddOn - Main.ba2");
        }
        v.Entries(("base.esm", null, true), ("moda.esm", "ModA-1", true), ("modb.esm", "ModB-1", true), official ? ("sfbgs019.esm", null, true) : ("addon.esm", "AddOn-1", true));
        v.Mods("ModA-1", "ModB-1", "ModB-2", "AddOn-1");

        var file = v.Find("meshes/m.nif").Single().Value;

        Assert.Empty(file.Winners);
        Assert.Contains(official ? "its plugin ModB.esm was left out" : "its plugin AddOn.esm was left out", file.Open);
    }

    /// <summary>The load order alone is a Plugins.txt: every command says the same as with a Plugins.txt made from it.</summary>
    [Fact]
    public void The_load_order_alone_gives_the_answers_of_a_Plugins_txt()
    {
        using var v = new Staged();
        // Data holds an older deploy: ModA and an older ModB with an archive, each with its record; Late.esm isn't deployed
        File.Copy(Path.Combine(v.Staging, "ModA-1", "ModA.esm"), Path.Combine(v.Data, "ModA.esm"));
        v.Mod("", "ModB.esm", m => m.Weight = 3, v.Data);
        File.WriteAllBytes(Path.Combine(v.Data, "ModB - Main.ba2"), TriageScriptsTests.Ba2(("meshes/m.nif", new byte[] { 1 }, false), ("meshes/n.nif", new byte[] { 1 }, false)));
        Directory.CreateDirectory(Path.Combine(v.Data, "meshes"));
        File.WriteAllText(Path.Combine(v.Data, "meshes", "m.nif"), "m");
        v.Mod("Off-1", "Off.esm", m => m.Value = 99, v.Data);
        v.Mod("Late-1", "Late.esm", m => m.Weight = 6);
        v.Loose("ModA-1", "meshes/m.nif"); v.Loose("ModB-1", "meshes/m.nif");
        v.Record(("ModA.esm", "ModA-1"), ("ModB.esm", "ModB-1"), ("meshes/m.nif", "Gone-1"));
        v.Entries(("base.esm", null, true), ("moda.esm", "ModA-1", true), ("modb.esm", "ModB-1", true), ("late.esm", "Late-1", true), ("off.esm", "Off-1", false));
        var txt = Path.Combine(v.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*base.esm", "*moda.esm", "*modb.esm", "*late.esm", "off.esm"]);
        string Said(string text) => System.Text.RegularExpressions.Regex.Replace(string.Join("\n", text.Split('\n').Where(l => !l.StartsWith("note: the plugins, archives and loose files are"))),
            @"Vortex load order [^,]*|Plugins\.txt \([^)]*\)|; \d+ s\)|\(\d+ s\)|out[01]", "*");

        foreach (var command in new string[][] { ["find", "B_Misc"], ["find", "B_Misc", "--json"], ["cell", "B_Misc"], ["lines", "B_Misc"], ["scenes", "B_Misc"], ["overrides"],
                     ["ba2", "find", "meshes/*.nif"], ["conflict", "--quiet", "--out", "*"], ["patch", "--quiet", "--out", "*"] })
        {
            (int Code, string Stdout, string Stderr) Run(int i, string option, string file) =>
                ExeTests.RunSplit([.. command.Select(a => a == "*" ? Path.Combine(v.Dir, "out" + i) : a), option, file, "--data", v.Data]);
            var (alone, list) = (Run(0, "--vortex-loadorder", v.Export), Run(1, "--plugins", txt));
            Assert.Equal((command[0], list.Code), (command[0], alone.Code));
            Assert.Equal(Said(list.Stdout), Said(alone.Stdout));
        }
        JsonElement Report(int i) => JsonDocument.Parse(File.ReadAllText(Path.Combine(v.Dir, "out" + i, "conflicts.json"))).RootElement;
        foreach (var field in new[] { "loadOrder", "lost", "missingAssets", "loadOrderProblems" })
            Assert.Equal(Report(1).GetProperty(field).GetRawText(), Report(0).GetProperty(field).GetRawText());
        Assert.Contains("late.esm: listed but not found in Data", Report(0).GetProperty("loadOrderProblems").GetRawText());
        Assert.Equal(File.ReadAllBytes(Path.Combine(v.Dir, "out1", "ConflictPatch.esm")), File.ReadAllBytes(Path.Combine(v.Dir, "out0", "ConflictPatch.esm")));

        // it says once whose answer it is, names no staged mod, and has no "not settled"
        var (_, stdout, stderr) = ExeTests.RunSplit("ba2", "find", "meshes/*.nif", "--vortex-loadorder", v.Export, "--data", v.Data);
        Assert.Single(stderr.Split('\n'), l => l.Contains("Data folder as it is now") && l.Contains("--vortex-modlist"));
        Assert.Single(stdout.Split('\n'), l => l.Contains("Data folder as it is now"));
        Assert.DoesNotContain("not settled", stdout + stderr);
        Assert.DoesNotContain("-1", (stdout + stderr).Replace(v.Dir, ""));
        using var json = JsonDocument.Parse(ExeTests.RunSplit("ba2", "find", "meshes/*.nif", "--json", "--vortex-loadorder", v.Export, "--data", v.Data).Stdout);
        Assert.False(json.RootElement.TryGetProperty("notSettled", out _));
        Assert.Single(json.RootElement.GetProperty("notes").EnumerateArray());
        // the prompt and the patch's report say to deploy first, and name no staging folder
        var report = File.ReadAllText(Path.Combine(v.Dir, "out0", "report.md"));
        Assert.DoesNotContain(v.Staging, report);
        Assert.Contains("deploy, export the load order again", File.ReadAllText(Path.Combine(v.Dir, "out0", "patch-report.md")));
    }

    /// <summary>The shapes of review round 3's blocking findings, all with the modlist.</summary>
    [Fact]
    public void With_the_modlist_an_undeployed_fix_wins_and_a_mod_turned_off_since_the_deploy_does_not()
    {
        using var v = new Staged();
        void Deployed(string rel, string text) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(v.Data, rel))!); File.WriteAllText(Path.Combine(v.Data, rel), text); }
        string Mod(string id, bool on = true, string? after = null) => JsonSerializer.Serialize(new { name = id, vortexId = id, enabled = on,
            rules = after == null ? Array.Empty<object>() : [new { type = "after", reference = new { id = after } }] });
        void Mods(params string[] mods) => File.WriteAllText(v.Modlist, $"[{string.Join(",", mods)}]");

        // B1: a replacer with no plugin, not deployed, over an archive and over Data. H1, H2: a second mod with the same plugin
        File.WriteAllBytes(Path.Combine(v.Staging, "ModA-1", "ModA - Main.ba2"), TriageScriptsTests.Ba2(("meshes/a.nif", new byte[] { 1 }, false)));
        Deployed(Path.Combine("meshes", "van.nif"), "vanilla");
        v.Loose("Retex-1", "meshes/a.nif"); v.Loose("Retex-1", "meshes/van.nif");
        v.Mod("ModB-2", "ModB.esm", m => m.Weight = 3);
        Mods(Mod("ModA-1"), Mod("ModB-1"), Mod("Retex-1"), Mod("ModB-2", after: "ModB-1"));
        Assert.All(new[] { "a", "van" }, f => Assert.Equal([$"staging/Retex-1/meshes/{f}.nif"], v.Find($"meshes/{f}.nif").Single().Value.Winners));
        Assert.Contains("    Weight: 3", v.Run("find", "B_Misc").Stdout);
        Mods(Mod("ModA-1"), Mod("ModB-1"), Mod("Retex-1"), Mod("ModB-2"));
        Assert.Equal(2, v.Run("patch", "--out", Path.Combine(v.Dir, "patch")).Code);

        // F3, F4: Old-1 won the last deploy, and is turned off now
        v.Mod("Old-1", "ModB.esm", m => m.Weight = 7);
        foreach (var mod in new[] { "Old-1", "ModB-1" }) v.Loose(mod, "meshes/x.nif");
        v.Loose("Old-1", "meshes/only.nif");
        Deployed(Path.Combine("meshes", "x.nif"), "Old-1"); Deployed(Path.Combine("meshes", "only.nif"), "Old-1");
        v.Record(("ModB.esm", "Old-1"), ("meshes/x.nif", "Old-1"), ("meshes/only.nif", "Old-1"), ("ModA.esm", "ModA-1"));
        Mods(Mod("ModA-1"), Mod("ModB-1"), Mod("Old-1", on: false));
        Assert.Equal(["staging/ModB-1/meshes/x.nif"], v.Find("meshes/x.nif").Single().Value.Winners);
        Assert.Contains("    Weight: 2", v.Run("find", "B_Misc").Stdout);
        var only = v.Find("meshes/only.nif").Single().Value;
        Assert.Empty(only.Winners);
        Assert.Contains("deployed from mod Old-1, which this export doesn't enable", only.Open);
    }

    [Fact]
    public void Nothing_in_an_archive_that_is_not_settled_wins_and_its_scripts_are_not_read()
    {
        using var v = new Staged();
        byte[] Script(string name) => PexBytes.Build([new PObj(name)]);
        void Archive(string mod, params string[] scripts)
        {
            File.WriteAllBytes(Path.Combine(v.Staging, mod, "ModB - Main.ba2"),
                TriageScriptsTests.Ba2(scripts.Select(s => ($"scripts/{s}.pex", Script(s), false)).ToArray()));
        }
        Archive("ModA-1", "one", "both");
        Archive("ModB-1", "both", "two");
        LoadOrderInput Input()
        {
            var input = new LoadOrderInput(command: "find");
            var reader = new OptionReader(new CommandSpec("find", "Only the load-order options.") { Options = [.. LoadOrderInput.Options()] });
            input.Register(reader);
            reader.Argument(_ => null);
            Assert.Null(reader.Read(["--vortex-loadorder", v.Export, "--vortex-modlist", v.Modlist, "--vortex-staging", v.Staging, "--data", v.Data], out _));
            Assert.True(input.Resolve(out var why), why);
            return input;
        }
        (PexFile? Pex, string? Problem) Read(string script)
        {
            using var input = Input();
            var index = AssetIndex.Build(["Base.esm", "ModA.esm", "ModB.esm"], input.AssetDirs, [], "en");
            return new QuestStages.ScriptSource(index, index.GeneralArchivesInLoadOrder().ToList(), input.CopyDoubt).Get(script);
        }

        var open = v.Find("scripts/*.pex");
        Assert.Equal(["scripts\\both.pex", "scripts\\one.pex", "scripts\\two.pex"], open.Keys.Order(StringComparer.Ordinal));
        Assert.All(open.Values, f => { Assert.Empty(f.Winners); Assert.Contains("ModB - Main.ba2 has different copies in ModA-1, ModB-1", f.Open); });
        Assert.Contains("not read: ", Read("both").Problem);

        v.Record(("ModA.esm", "ModA-1"), ("ModB - Main.ba2", "ModB-1"));
        var settled = v.Find("scripts/*.pex");
        Assert.Equal(["scripts\\both.pex", "scripts\\two.pex"], settled.Keys.Order(StringComparer.Ordinal));
        Assert.All(settled.Values, f => Assert.Equal(["ModB - Main.ba2"], f.Winners));
        Assert.NotNull(Read("both").Pex);
    }

    [Fact]
    public void Conflict_does_not_say_OK_when_it_read_none_of_the_mods()
    {
        using var v = new Staged();
        var plugins = Path.Combine(v.Dir, "Plugins.txt");
        File.WriteAllLines(plugins, ["*ModA.esm", "*ModB.esm"]);   // neither is deployed
        var report = Path.Combine(v.Dir, "report");
        var (code, stdout, stderr) = ExeTests.RunSplit("conflict", "--plugins", plugins, "--data", v.Data, "--out", report);
        Assert.Equal(2, code);
        Assert.Equal("RESULT: CANNOT CHECK (none of the load order's 2 mods was read)", ExeTests.ResultLine(stdout));
        Assert.Contains("ModA.esm: listed but not found", stderr);
        Assert.Contains("--vortex-loadorder", stderr);
        Assert.False(Directory.Exists(report));
        File.WriteAllText(plugins, "# no mods\n");
        Assert.Equal(0, ExeTests.RunSplit("conflict", "--plugins", plugins, "--data", v.Data, "--out", report).Code);
    }

    [Fact]
    public void Nothing_is_written_inside_the_staging_folder()
    {
        using var v = new Staged();
        foreach (var (command, path) in new[] { ("conflict", "report"), ("patch", "New-1"), ("conflict", Path.Combine("ModA-1", "report")), ("scenes", "scenes.md") })
        {
            var target = Path.Combine(v.Staging, path);
            var (code, stdout, stderr) = v.Run(command, command == "scenes" ? ["B_Misc", "--out", target] : ["--out", target]);
            Assert.Equal(2, code);
            Assert.Contains("(--out is inside Vortex's staging folder)", stdout);
            Assert.Contains("whose files belong to your mods", stderr);
            Assert.False(Directory.Exists(target) || File.Exists(target));
        }
    }

    [Fact]
    public void The_report_names_a_plugin_that_is_not_in_the_export_and_one_whose_mod_is_disabled()
    {
        using var v = new Staged();
        File.Copy(Path.Combine(v.Staging, "ModB-1", "ModB.esm"), Path.Combine(v.Data, "ModB.esm"));
        v.Entries(("base.esm", null, true), ("modb.esm", "ModB-1", true));
        File.WriteAllText(v.Modlist, JsonSerializer.Serialize(new[] { ("ModA-1", true), ("ModB-1", false) }.Select(m => new { name = m.Item1, vortexId = m.Item1, enabled = m.Item2 })));
        var report = Path.Combine(v.Dir, "report");
        Assert.Contains("2 load-order problems", v.Run("conflict", "--out", report).Stdout);
        var text = File.ReadAllText(Path.Combine(report, "report.md"));
        Assert.Contains("ModA.esm (ModA-1)", text);
        Assert.Contains("the modlist doesn't enable its mod ModB-1", text);
    }

    [Fact]
    public void A_record_that_is_not_found_points_to_the_export_not_to_a_Plugins_txt()
    {
        using var v = new Staged();
        foreach (var command in new[] { "find", "cell", "lines", "scenes" })
        {
            var (_, stdout, stderr) = v.Run(command, "NoSuchRecord");
            Assert.Contains("check that it was enabled in Vortex when the load order was exported", stdout + stderr);
            Assert.DoesNotContain("give its Plugins.txt", stdout + stderr);
            Assert.DoesNotContain("that it is deployed", stdout + stderr);
            (_, stdout, stderr) = ExeTests.RunSplit(command, "NoSuchRecord", "--vortex-loadorder", v.Export, "--data", v.Data);
            Assert.Contains("when the load order was exported and that it is deployed (only --vortex-modlist reads mods that aren't)", stdout + stderr);
        }
    }

    [Fact]
    public void Quiet_leaves_the_findings_out_and_verbose_lists_them_all()
    {
        using var v = new Staged();
        v.Entries([("base.esm", null, true), .. Enumerable.Range(10, 30).Select(i => ($"gone{i}.esm", (string?)null, true))]);
        var (_, _, stderr) = v.Run("find", "B_Misc", "--quiet");
        Assert.DoesNotContain("mod folders searched", stderr);
        (_, _, stderr) = v.Run("find", "B_Misc");
        Assert.Contains("mod folders searched", stderr);
        Assert.Contains("(--verbose lists them all)", stderr);
        Assert.DoesNotContain("gone39.esm: it isn't in Data", stderr);
        (_, _, stderr) = v.Run("find", "B_Misc", "--verbose");
        Assert.Contains("gone39.esm: it isn't in Data", stderr);
    }

    [Fact]
    public void Every_command_that_reads_a_load_order_takes_the_options_and_names_them_in_its_usage()
    {
        var commands = CommandTable.All.Where(c => c.Option("--vortex-loadorder") != null).Select(c => c.Name).Order(StringComparer.Ordinal);
        Assert.Equal(["ba2 find", "cell", "conflict", "find", "lines", "overrides", "patch", "scenes"], commands);
        Assert.All(new[] { Ba2Find.Usage, CellCommand.Usage, ConflictCommand.Usage, FindCommand.Usage, LinesCommand.Usage, OverridesCommand.Usage, PatchCommand.Usage, ScenesCommand.Usage },
            u => Assert.All(new[] { "--vortex-loadorder", "--vortex-modlist", "--vortex-staging" }, o => Assert.Contains(o, u)));
    }
}
