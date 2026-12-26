// A Vortex load order export as a load order, on a made-up Data folder and staging folder. The files are made-up bytes,
// except where the load order is built, which uses made-up plugins. None of this exists before the module.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

/// <summary>Vortex's deployment record as Vortex writes it: when the deploy was, and for each file the mod it came from and
/// the staged file's modification time (whole seconds, in milliseconds). Only the winners are listed.</summary>
static class VortexRecord
{
    public static void Write(string data, string staging, IEnumerable<(string File, string Mod)> files, bool times = true)
    {
        long Time(string mod, string file) => new FileInfo(Path.Combine(staging, mod, file.Replace('\\', Path.DirectorySeparatorChar))) is { Exists: true } f
            ? new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeSeconds() * 1000 : 1_700_000_000_000;
        var list = files.Select(f => (File: f.File.Replace('/', '\\'), f.Mod)).ToList();
        Thread.Sleep(30);   // what was staged is older than the deploy, and what comes later is newer
        var path = Path.Combine(data, "vortex.deployment.starfield-data-folder.json");
        File.WriteAllText(path, times
            ? JsonSerializer.Serialize(new
            {
                version = 1, deploymentMethod = "hardlink_activator", deploymentTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), stagingPath = staging, targetPath = data,
                files = list.Select(f => new { relPath = f.File, source = f.Mod, target = "", time = Time(f.Mod, f.File) }),
            })
            : JsonSerializer.Serialize(new { stagingPath = staging, files = list.Select(f => new { relPath = f.File, source = f.Mod }) }));
        Thread.Sleep(30);
    }
}

public class VortexOrderTests
{
    sealed class Vortex : Sandbox
    {
        public readonly string Data, Staging, Export, Modlist, MyGames;

        public Vortex()
        {
            Data = Sub(Path.Combine("Game", "Data"));
            Staging = Sub("staging");
            Export = Path.Combine(Dir, "loadorder.json");
            Modlist = Path.Combine(Dir, "modlist.json");
            MyGames = Path.Combine(Dir, "no My Games Data");
        }

        public string Put(string mod, string rel, string content)
        {
            var path = Path.Combine(mod.Length == 0 ? Data : Path.Combine(Staging, mod), rel.Replace('\\', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        public static object Entry(string name, string? mod = null, bool enabled = true) =>
            mod == null ? new { id = name, name, enabled } : (object)new { id = name, name, enabled, modId = mod };

        public void Entries(params object[] entries) => File.WriteAllText(Export, JsonSerializer.Serialize(entries));
        public void Mods(params object[] mods) => File.WriteAllText(Modlist, JsonSerializer.Serialize(mods));
        public static object Mod(string id, bool enabled = true, object[]? rules = null, string[]? fileOverrides = null) =>
            new { name = id, vortexId = id, enabled, rules = rules ?? [], fileOverrides = fileOverrides ?? [] };
        public static object After(string other) => new { type = "after", reference = new { id = other, idHint = other } };
        public void Record(params (string File, string Mod)[] files) => VortexRecord.Write(Data, Staging, files);

        /// <summary>A file a mod got from an update after the deploy, with the old date it has in the mod's archive.</summary>
        public string Update(string mod, string rel, string content)
        {
            var path = Path.Combine(Staging, mod, rel.Replace('\\', Path.DirectorySeparatorChar));
            File.Delete(path);   // Vortex installs into a new folder, so the file is a new one
            Put(mod, rel, content);
            File.SetLastWriteTimeUtc(path, new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            return path;
        }

        /// <summary>A file override as Vortex writes it: the full path in the game's folder.</summary>
        public string InGame(string rel) => @"C:\Games\Starfield\Data\" + rel;

        public VortexOrder Read(bool modlist = true)
        {
            var vo = VortexOrder.Read(new(Export, Data, Staging, modlist ? Modlist : null, MyGames), out var error);
            Assert.True(vo != null, error);
            return vo!;
        }
    }

    [Fact]
    public void Staged_plugins_are_found_in_their_own_mod_with_the_real_name_and_order()
    {
        using var v = new Vortex();
        var a = v.Put("A-1", "ModA.esm", "a");
        var b = v.Put("B-1", "ModB.esm", "b");
        v.Entries(Vortex.Entry("modb.esm", "B-1"), Vortex.Entry("moda.esm", "A-1"));
        v.Mods(Vortex.Mod("A-1"), Vortex.Mod("B-1"));

        var vo = v.Read();

        Assert.Equal(["ModB.esm", "ModA.esm"], vo.Order.Listed);
        Assert.Equal(b, vo.PluginPaths["ModB.esm"]);
        Assert.Equal(a, vo.PluginPaths["ModA.esm"]);
        Assert.All(vo.Plugins, p => Assert.Equal("staging", p.Where));
        Assert.Empty(vo.Problems);
        Assert.StartsWith(VortexOrder.SourcePrefix, vo.Order.Source);
        Assert.Contains("2 active entries", vo.Order.Source);
    }

    [Fact]
    public void Disabled_plugins_are_turned_off_and_missing_ones_are_named()
    {
        using var v = new Vortex();
        v.Put("A-1", "ModA.esm", "a");
        v.Put("", "InData.esm", "d");
        v.Entries(Vortex.Entry("moda.esm", "A-1", enabled: false), Vortex.Entry("indata.esm"), Vortex.Entry("gone.esm", "Gone-1"), Vortex.Entry("stray.esm"));
        v.Mods(Vortex.Mod("A-1"), Vortex.Mod("Gone-1"));

        var vo = v.Read();

        Assert.Equal(["InData.esm", "gone.esm", "stray.esm"], vo.Order.Listed);
        Assert.Contains("ModA.esm", vo.Order.TurnedOff);
        Assert.Equal("Data", vo.Plugins.Single(p => p.Name == "InData.esm").Where);
        Assert.Equal(["gone.esm", "stray.esm"], vo.NotFound.Select(p => p.Name));
        Assert.Contains("Gone-1", vo.NotFound.First().Note);
        Assert.Contains("names no mod", vo.NotFound.Last().Note);
        Assert.Contains(vo.Problems, p => p.Contains("Gone-1") && p.Contains("no folder"));
        Assert.Contains("gone.esm: it isn't in Data", VortexOrder.Text(vo));
    }

    [Fact]
    public void Vortex_own_export_wrapper_is_read_and_other_json_is_refused()
    {
        using var v = new Vortex();
        v.Put("A-1", "ModA.esm", "a");
        File.WriteAllText(v.Export, JsonSerializer.Serialize(new { version = 1, loadOrderId = "default", entries = new[] { Vortex.Entry("moda.esm", "A-1") } }));
        v.Mods(Vortex.Mod("A-1"));
        Assert.Equal(["ModA.esm"], v.Read().Order.Listed);

        foreach (var bad in new[] { "{\"entries\":[]}", "[{\"enabled\":true}]", "not json", "[]" })
        {
            File.WriteAllText(v.Export, bad);
            Assert.Null(VortexOrder.Read(new(v.Export, v.Data, v.Staging, MyGamesData: v.MyGames), out var error));
            Assert.Contains(v.Export, error);
            Assert.Contains("Load Order Export", error);
        }
        v.Entries(Vortex.Entry("moda.esm", "A-1"));
        File.WriteAllText(v.Modlist, "{}");
        Assert.Null(VortexOrder.Read(new(v.Export, v.Data, v.Staging, v.Modlist, v.MyGames), out var why));
        Assert.Contains("modlist", why);
        v.Mods(Vortex.Mod("A-1"));
        Assert.Null(VortexOrder.Read(new(v.Export, v.Data, Path.Combine(v.Dir, "nowhere"), v.Modlist, v.MyGames), out var none));
        Assert.Contains("Mod Staging Folder", none);
    }

    [Fact]
    public void A_name_that_is_a_path_or_a_twice_listed_name_is_not_used()
    {
        using var v = new Vortex();
        v.Put("A-1", "ModA.esm", "a");
        v.Put("A-1", "Low.esm", "a");
        v.Entries(Vortex.Entry(@"..\x.esm"), Vortex.Entry("moda.esm", "A-1"), Vortex.Entry("moda.esm", "B-1"), Vortex.Entry("low.esm", "A-1"), Vortex.Entry("#c.esm"));
        v.Mods(Vortex.Mod(@"..\outside"), Vortex.Mod("A-1"));

        var vo = v.Read();

        Assert.Equal(["ModA.esm", "Low.esm"], vo.Order.Listed);
        Assert.Contains(vo.Problems, p => p.Contains(@"..\x.esm"));
        Assert.Contains(vo.Problems, p => p.Contains("#c.esm"));
        Assert.Contains(vo.Problems, p => p.Contains("single folder name"));
        Assert.Contains(vo.Notes, n => n.Contains("listed twice"));
    }

    [Fact]
    public void Same_file_in_two_mods_is_settled_by_overrides_rules_and_the_record()
    {
        using var v = new Vortex();
        // the plugin: a rule says B; the export's modId is the first enabled mod with the file
        v.Put("A-1", "Both.esm", "a");
        var mine = v.Put("B-1", "Both.esm", "b");
        // loose files: a rule, a file override, the deployment record, and nothing
        v.Put("A-1", @"meshes\rule.nif", "a"); v.Put("B-1", @"meshes\rule.nif", "b");
        v.Put("A-1", @"meshes\over.nif", "a"); v.Put("B-1", @"meshes\over.nif", "b");
        v.Put("C-1", @"meshes\rec.nif", "c"); v.Put("D-1", @"Meshes\rec.nif", "d");
        v.Put("C-1", @"meshes\none.nif", "c"); v.Put("D-1", @"meshes\none.nif", "d");
        v.Put("C-1", @"meshes\same.nif", "s"); v.Put("D-1", @"meshes\same.nif", "s");
        // a readme and the installer folder are no conflict
        v.Put("C-1", "README.txt", "c"); v.Put("D-1", "README.txt", "d");
        v.Put("C-1", @"fomod\info.xml", "c"); v.Put("D-1", @"fomod\info.xml", "d");
        v.Record((@"Meshes\rec.nif", "D-1"), (@"textures\c.dds", "C-1"));
        v.Entries(Vortex.Entry("both.esm", "A-1"));
        v.Mods(Vortex.Mod("A-1"), Vortex.Mod("B-1", rules: [Vortex.After("A-1")], fileOverrides: [v.InGame(@"meshes\over.nif")]), Vortex.Mod("C-1"), Vortex.Mod("D-1"));

        var vo = v.Read();

        string Winner(string file) => vo.Conflicts.Single(c => c.File == file).Winner ?? "(none)";
        Assert.Equal("B-1", Winner("Both.esm"));
        Assert.Equal(mine, vo.PluginPaths["Both.esm"]);
        Assert.Equal(("another mod", "the export names mod A-1, but the copy that wins is in B-1"), (vo.Plugins.Single().Where, vo.Plugins.Single().Note));
        Assert.Equal("B-1", Winner(@"meshes\rule.nif"));
        Assert.Equal("A-1", Winner(@"meshes\over.nif"));
        Assert.Equal("D-1", Winner(@"meshes\rec.nif"));
        Assert.Equal("(none)", Winner(@"meshes\none.nif"));
        Assert.Equal(5, vo.Conflicts.Count);
        Assert.Equal(1, vo.SameContent);
        // A wins over.nif and B wins rule.nif: one list of folders can't give both, and that is said
        Assert.Contains(vo.Problems, p => p.Contains("circle"));
        Assert.Contains(vo.Problems, p => p.Contains("it isn't known which wins"));
        Assert.Contains(@"meshes\none.nif: C-1, D-1 (nothing says which wins)", VortexOrder.Text(vo));
        var dirs = vo.ModDirs.Select(Path.GetFileName).ToList();
        Assert.True(dirs.IndexOf("D-1") < dirs.IndexOf("C-1"));
    }

    [Fact]
    public void A_rule_puts_the_winner_folder_first()
    {
        using var v = new Vortex();
        v.Put("A-1", "A.esm", "a"); v.Put("B-1", "B.esm", "b");
        v.Put("A-1", "Shared - Main.ba2", "a"); v.Put("B-1", "Shared - Main.ba2", "b");
        v.Entries(Vortex.Entry("a.esm", "A-1"), Vortex.Entry("b.esm", "B-1"));
        v.Mods(Vortex.Mod("A-1"), Vortex.Mod("B-1", rules: [new { type = "before", reference = new { id = "A-1" } }]));
        Assert.Equal(["A-1", "B-1"], v.Read().ModDirs.Select(Path.GetFileName));
        v.Mods(Vortex.Mod("A-1"), Vortex.Mod("B-1", rules: [new { type = "after", reference = new { fileExpression = "A-*" } }]));
        var vo = v.Read();
        Assert.Equal(["B-1", "A-1"], vo.ModDirs.Select(Path.GetFileName));
        Assert.Empty(vo.Problems);
    }

    [Fact]
    public void A_plugin_two_mods_hold_that_nothing_settles_is_left_out()
    {
        using var v = new Vortex();
        v.Put("A-1", "Both.esm", "a"); v.Put("B-1", "Both.esm", "b");
        v.Entries(Vortex.Entry("both.esm"));
        v.Mods(Vortex.Mod("A-1"), Vortex.Mod("B-1"));

        var vo = v.Read();

        Assert.Empty(vo.Order.Listed);
        Assert.Equal("left out", vo.Plugins.Single().Where);
        Assert.Empty(vo.PluginPaths);
        Assert.Contains(vo.Problems, p => p.StartsWith("Both.esm: two or more") && p.EndsWith("plugin skipped"));
    }

    [Fact]
    public void Unlisted_plugins_disabled_mods_and_stale_copies_are_named()
    {
        using var v = new Vortex();
        v.Put("A-1", "ModA.esm", "new");
        v.Put("", "ModA.esm", "old");
        v.Put("A-1", "Extra.esm", "x");
        v.Put("Off-1", "Off.esm", "o");
        v.Entries(Vortex.Entry("moda.esm", "A-1"), Vortex.Entry("off.esm", "Off-1"));
        v.Mods(Vortex.Mod("A-1"), Vortex.Mod("Off-1", enabled: false));

        var vo = v.Read();

        Assert.Equal(["Extra.esm (A-1)"], vo.NotInExport);
        Assert.Contains(vo.Problems, p => p.StartsWith("1 plugin of an enabled mod isn't in the load order export") && p.Contains("Extra.esm (A-1)"));
        Assert.Contains("different copy", vo.Plugins.Single(p => p.Name == "ModA.esm").Note);
        Assert.Equal("not found", vo.Plugins.Single(p => p.Name == "off.esm").Where);
        Assert.DoesNotContain(vo.ModDirs, d => d.EndsWith("Off-1"));
        Assert.DoesNotContain(vo.Problems, p => p.Contains("the modlist doesn't enable its mod"));
        v.Put("", "Off.esm", "o");   // still in Data from the last deploy
        Assert.Contains(v.Read().Problems, p => p.StartsWith("Off.esm is enabled in the load order, but the modlist doesn't enable its mod Off-1"));
    }

    [Fact]
    public void An_archive_in_another_staged_mod_is_searched()
    {
        using var v = new Vortex();
        v.Put("A-1", "ModA.esm", "a");
        v.Put("Assets-1", "ModA - Main.ba2", "b");
        v.Put("Assets-1", "Other.esp", "c");
        v.Entries(Vortex.Entry("moda.esm", "A-1"), Vortex.Entry("other.esp", "Assets-1"));
        v.Mods(Vortex.Mod("A-1"), Vortex.Mod("Assets-1"));

        var vo = v.Read();

        Assert.Contains(vo.ModDirs, d => File.Exists(Path.Combine(d, "ModA - Main.ba2")));
    }

    [Fact]
    public void The_built_load_order_has_the_official_files_and_the_staged_plugins()
    {
        using var v = new Vortex();
        var b = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
        b.MiscItems.AddNew("B_Misc");
        using (var g = new GameData(v.Data)) PluginWriter.Write(b, v.Data, g, new() { GapCheck = false, FixEffects = false });
        var folder = Path.Combine(v.Staging, "A-1");
        Directory.CreateDirectory(folder);
        using (var g = new GameData(v.Data))
        {
            var mod = Plugin.New("ModA.esm", PluginStyle.Light, "test", "made-up mod");
            mod.MiscItems.GetOrAddAsOverride(g.Open("Starfield.esm").MiscItems.First()).Value = 10;
            PluginWriter.Write(mod, folder, g, new() { GapCheck = false, FixEffects = false });
        }
        v.Entries(Vortex.Entry("moda.esm", "A-1"));   // the export doesn't list Starfield.esm
        v.Mods(Vortex.Mod("A-1"));

        var vo = v.Read();
        var lo = LoadOrderSetup.Build(v.Data, vo.Order, vo.ModDirs, vo.PluginPaths);

        Assert.Equal(["Starfield.esm", "ModA.esm"], lo.Plugins.Select(p => p.FileName));
        Assert.Equal(Path.Combine(folder, "ModA.esm"), lo.Plugins[1].Path);
        Assert.Empty(lo.Problems);
    }

    [Fact]
    public void The_folder_comes_from_installationPath_and_the_staging_folder_from_the_record()
    {
        using var v = new Vortex();
        v.Put("Foo-123", "Foo.esm", "a");
        v.Put("Other-1", "Foo.esm", "b");
        v.Record(("Foo.esm", "Foo-123"), (@"textures\o.dds", "Other-1"));
        v.Entries(new { name = "", id = "foo.esm", enabled = true });
        v.Mods(new { name = "Foo", vortexId = "Foo", installationPath = "Foo-123", enabled = true }, Vortex.Mod("Other-1"));

        var vo = VortexOrder.Read(new(v.Export, v.Data, v.Staging, v.Modlist, v.MyGames), out var error);

        Assert.True(vo != null, error);
        Assert.Equal("Foo", vo!.Conflicts.Single().Winner);
        Assert.EndsWith(Path.Combine("Foo-123", "Foo.esm"), vo.PluginPaths["Foo.esm"]);
        Assert.Empty(vo.Problems);
        // with no staging option the record's stagingPath is used, also when Vortex's usual folder still exists; then the usual one
        var usual = v.Sub("usual");
        Assert.Equal(v.Staging, VortexOrder.Read(new(v.Export, v.Data, null, v.Modlist, v.MyGames, UsualStaging: usual), out _)!.StagingDir);
        File.Delete(Path.Combine(v.Data, "vortex.deployment.starfield-data-folder.json"));
        Assert.Equal(usual, VortexOrder.Read(new(v.Export, v.Data, null, v.Modlist, v.MyGames, UsualStaging: usual), out _)!.StagingDir);
    }

    /// <summary>A mod can bring a deployment record, and Windows contacts the server of a path like these.</summary>
    [Theory, InlineData(@"\\127.0.0.1\no such share", false), InlineData(@"\\?\", true), InlineData("//?/", true), InlineData(@"\??\", true)]
    public void A_network_staging_folder_is_read_only_when_the_user_names_it(string start, bool local)
    {
        if (!OperatingSystem.IsWindows()) return;   // a plain folder name there
        using var v = new Vortex();
        v.Put("A-1", "ModA.esm", "a");
        v.Entries(Vortex.Entry("ModA.esm", "A-1"));
        v.Mods(Vortex.Mod("A-1"));
        VortexRecord.Write(v.Data, start + (local ? v.Staging : ""), [("ModA.esm", "A-1")]);

        Assert.Null(VortexOrder.Read(new(v.Export, v.Data, null, v.Modlist, v.MyGames, UsualStaging: v.Staging), out var error));
        Assert.Contains("vortex.deployment.starfield-data-folder.json names a network folder", error);
        Assert.Contains("give it with --vortex-staging", error);
        Assert.Equal(["ModA.esm"], v.Read().Order.Listed);   // the user named the folder
    }

    /// <summary>\ud800 alone is half a character: valid JSON that .NET can't give as text.</summary>
    [Fact]
    public void A_broken_text_in_an_export_gets_the_message_of_its_file()
    {
        using var v = new Vortex();
        v.Put("A-1", "ModA.esm", "a");
        File.WriteAllText(v.Export, "[{\"name\": \"\\ud800\"}]");
        Assert.Null(VortexOrder.Read(new(v.Export, v.Data, v.Staging, null, v.MyGames), out var error));
        Assert.Contains("loadorder.json isn't a Vortex load order export", error);
        File.WriteAllText(v.Export, "[{\"name\": \"ModA.esm\", \"\\ud800 a long name\": 1}]");
        Assert.Null(VortexOrder.Read(new(v.Export, v.Data, v.Staging, null, v.MyGames), out error));
        Assert.Contains("loadorder.json: the name of a value in it holds half a character", error);
        v.Entries(Vortex.Entry("ModA.esm", "A-1"));
        File.WriteAllText(v.Modlist, "[{\"vortexId\": \"\\ud800\"}]");
        Assert.Null(VortexOrder.Read(new(v.Export, v.Data, v.Staging, v.Modlist, v.MyGames), out error));
        Assert.Contains("modlist.json isn't a Modlist Backup modlist export", error);
        // in a place that says nothing about the mods it is passed over
        File.WriteAllText(v.Modlist, "[{\"vortexId\": \"A-1\", \"enabled\": true, \"name\": \"\\ud800\", \"fileOverrides\": [\"\\ud800\"]}]");
        Assert.Equal(["ModA.esm"], v.Read().Order.Listed);
    }

    [Theory, InlineData("[{\"vortexId\": \"\\ud800\"}]"), InlineData("[{\"vortexId\": \"\\ud800\", \"name\": \"A.esm\"}]"),
     InlineData("[{\"\\ud800 a long name\": 1, \"text\": \"x\"}]"), InlineData("{\"\\ud800 a long name\": 1}")]
    public void A_file_with_a_broken_text_is_looked_at_without_an_error(string json)
    {
        using var v = new Vortex();
        File.WriteAllText(v.Export, json);
        Assert.Equal(json.Contains("A.esm"), VortexOrder.IsExport(v.Export));
    }

    [Fact]
    public void A_circle_between_two_mods_leaves_the_others_right_and_the_recorded_winner_is_read()
    {
        using var v = new Vortex();
        v.Put("X-1", @"meshes\x.nif", "x"); v.Put("A-1", @"meshes\x.nif", "a");
        v.Put("A-1", @"meshes\1.nif", "a"); v.Put("B-1", @"meshes\1.nif", "b");
        v.Put("A-1", @"meshes\2.nif", "a"); v.Put("B-1", @"meshes\2.nif", "b");
        v.Put("A-1", "P.esm", "a");
        var won = v.Put("B-1", "P.esm", "b");
        v.Record((@"meshes\x.nif", "A-1"), (@"meshes\1.nif", "A-1"), (@"meshes\2.nif", "B-1"), ("P.esm", "B-1"), (@"textures\x.dds", "X-1"));
        v.Entries(Vortex.Entry("p.esm"));
        v.Mods(Vortex.Mod("X-1"), Vortex.Mod("A-1"), Vortex.Mod("B-1"));

        var vo = v.Read();

        var dirs = vo.ModDirs.Select(Path.GetFileName).ToList();
        Assert.True(dirs.IndexOf("A-1") < dirs.IndexOf("X-1"));
        Assert.Equal(won, vo.PluginPaths["P.esm"]);
    }

    /// <summary>Two or more sources that disagree, or a last deploy that can't know, settle nothing.</summary>
    [Fact]
    public void The_last_deploy_counts_only_for_the_mods_it_had_and_never_against_a_rule()
    {
        using var v = new Vortex();
        foreach (var mod in new[] { "A-1", "B-1", "C-1" }) v.Put(mod, @"meshes\x.nif", mod);
        void Record(string winner, params string[] alsoThere) => v.Record([.. alsoThere.Select(m => ($@"textures\{m}.dds", m)), (@"meshes\x.nif", winner)]);
        v.Entries(Vortex.Entry("a.esm", "A-1"));
        (string?, string) X() { var c = v.Read().Conflicts.Single(); return (c.Winner, c.How); }

        v.Mods(Vortex.Mod("A-1"), Vortex.Mod("B-1"), Vortex.Mod("C-1"));
        Record("B-1", "A-1", "C-1");
        Assert.Equal(("B-1", "Vortex's deployment record"), X());
        Record("B-1", "A-1");
        Assert.Equal((null, "the last deploy used B-1, but C-1 wasn't in it"), X());

        // a chain of rules: A after B, B after C. It settles nothing by itself, but B can't win over A
        v.Mods(Vortex.Mod("A-1", rules: [Vortex.After("B-1")]), Vortex.Mod("B-1", rules: [Vortex.After("C-1")]), Vortex.Mod("C-1"));
        Record("B-1", "A-1", "C-1");
        Assert.Equal((null, "the last deploy used B-1, but the modlist's rules put A-1 above it"), X());
        Record("C-1", "A-1", "B-1");
        Assert.Null(X().Item1);
        Record("A-1", "B-1", "C-1");
        Assert.Equal("A-1", X().Item1);
    }

    /// <summary>Vortex's Starfield extension names the first enabled mod that holds the file, whatever the rules say.</summary>
    [Fact]
    public void The_mod_the_export_names_for_a_plugin_settles_nothing()
    {
        using var v = new Vortex();
        v.Put("A-1", "P.esm", "a"); v.Put("B-1", "P.esm", "b");
        v.Entries(Vortex.Entry("p.esm", "A-1"));
        v.Mods(Vortex.Mod("A-1"), Vortex.Mod("B-1"));
        Assert.Equal("left out", v.Read().Plugins.Single().Where);

        foreach (var b in new[] { new[] { Vortex.Mod("A-1"), Vortex.Mod("B-1", rules: [Vortex.After("A-1")]) }, [Vortex.Mod("A-1", fileOverrides: [v.InGame("P.esm")]), Vortex.Mod("B-1")] })
        {
            v.Mods(b);
            var p = v.Read().Plugins.Single();
            Assert.Equal("B-1", p.Mod);
            Assert.EndsWith(Path.Combine("B-1", "P.esm"), p.Path);
        }
        v.Record(("P.esm", "B-1"), (@"textures\a.dds", "A-1"));
        v.Mods(Vortex.Mod("A-1"), Vortex.Mod("B-1"));
        Assert.Equal("B-1", v.Read().Plugins.Single().Mod);
    }

    /// <summary>A mod's fileOverrides are the files of that mod that Vortex doesn't deploy, by the full path in the game's
    /// folder. The path relative to the game or to Data is taken too.</summary>
    [Theory]
    [InlineData(@"C:\Games\Starfield\Data\meshes\lamp.nif")]
    [InlineData(@"d:/data/games/starfield/data/Meshes/Lamp.nif")]
    [InlineData(@"Data\meshes\lamp.nif")]
    [InlineData(@"meshes\lamp.nif")]
    public void A_mod_never_wins_a_file_it_has_a_file_override_for(string path)
    {
        using var v = new Vortex();
        v.Put("Lamps-1", @"meshes\lamp.nif", "lamps"); v.Put("Retex-1", @"meshes\lamp.nif", "retex");
        v.Put("Third-1", @"meshes\lamp.nif", "third");
        v.Entries(Vortex.Entry("lamps.esm", "Lamps-1"));
        // Retex loads after Lamps, but the user chose Lamps for this file: Vortex puts it on the list of the others
        v.Mods(Vortex.Mod("Lamps-1"), Vortex.Mod("Retex-1", rules: [Vortex.After("Lamps-1")], fileOverrides: [path]), Vortex.Mod("Third-1", fileOverrides: [path]));
        (string?, string) X() { var c = v.Read().Conflicts.Single(); return (c.Winner, c.How); }
        Assert.Equal(("Lamps-1", "the modlist's file override"), X());
        v.Record((@"meshes\lamp.nif", "Lamps-1"), (@"textures\r.dds", "Retex-1"));
        Assert.Equal("Lamps-1", X().Item1);
        // of the copies left, the rules decide
        v.Mods(Vortex.Mod("Lamps-1"), Vortex.Mod("Retex-1", rules: [Vortex.After("Lamps-1")]), Vortex.Mod("Third-1", fileOverrides: [path]));
        File.Delete(Path.Combine(v.Data, "vortex.deployment.starfield-data-folder.json"));
        Assert.Equal(("Retex-1", "the modlist's mod rules"), X());
    }

    [Fact]
    public void A_file_every_enabled_mod_has_an_override_for_has_no_winner()
    {
        using var v = new Vortex();
        v.Put("A-1", @"meshes\x.nif", "a"); v.Put("Off-1", @"meshes\x.nif", "off");
        v.Put("A-1", "P.esm", "a"); v.Put("B-1", "P.esm", "a");
        v.Entries(Vortex.Entry("p.esm", "A-1"));
        v.Mods(Vortex.Mod("A-1", fileOverrides: [v.InGame(@"meshes\x.nif"), v.InGame("P.esm")]), Vortex.Mod("B-1", fileOverrides: [v.InGame("P.esm")]), Vortex.Mod("Off-1", enabled: false));

        var vo = v.Read();

        Assert.All(vo.Conflicts, c => Assert.True(c.NoCopy && c.Winner == null));
        Assert.Equal(["A-1"], vo.Conflicts.Single(c => c.File == @"meshes\x.nif").Mods);
        Assert.Equal(@"meshes\x.nif is in A-1", vo.CopiesOf(@"meshes\x.nif")!.In(@"meshes\x.nif"));
        Assert.Equal("left out", vo.Plugins.Single().Where);
        Assert.Contains(vo.Problems, p => p.StartsWith("2 files have a file override in Vortex in every enabled mod that holds them, so Vortex deploys no copy"));
        Assert.DoesNotContain(vo.Problems, p => p.Contains("two or more"));
    }

    [Fact]
    public void An_override_or_a_rule_that_the_last_deploy_contradicts_settles_nothing()
    {
        using var v = new Vortex();
        v.Put("A-1", @"meshes\x.nif", "a"); v.Put("B-1", @"meshes\x.nif", "b");
        v.Entries(Vortex.Entry("a.esm", "A-1"));
        FileInfo record = new(Path.Combine(v.Data, "vortex.deployment.starfield-data-folder.json"));
        (string?, string) X() { var c = v.Read().Conflicts.Single(); return (c.Winner, c.How); }
        var over = new[] { Vortex.Mod("A-1", fileOverrides: [v.InGame(@"meshes\x.nif")]), Vortex.Mod("B-1") };
        var rule = new[] { Vortex.Mod("A-1"), Vortex.Mod("B-1", rules: [Vortex.After("A-1")]) };

        v.Record((@"meshes\x.nif", "A-1"), (@"textures\b.dds", "B-1"));
        v.Mods(over);
        Assert.Equal((null, "the modlist's file override says B-1, but the last deploy used A-1"), X());
        v.Mods(rule);
        Assert.Equal((null, "the modlist's mod rules say B-1, but the last deploy used A-1"), X());
        VortexRecord.Write(v.Data, v.Staging, [(@"meshes\x.nif", "A-1"), (@"textures\b.dds", "B-1")], times: false);
        Assert.Null(X().Item1);

        // B-1 got the file after that deploy, or wasn't in it at all: the deploy says nothing against it
        v.Record((@"meshes\x.nif", "A-1"), (@"textures\b.dds", "B-1"));
        v.Update("B-1", @"meshes\x.nif", "new");
        Assert.Equal("B-1", X().Item1);
        v.Record((@"meshes\x.nif", "A-1"));
        Assert.Equal("B-1", X().Item1);
    }

    /// <summary>Vortex updates a mod in the same folder under the same id (Replace), so the record names it still.</summary>
    [Fact]
    public void The_last_deploy_does_not_settle_a_file_that_a_mod_gained_or_changed_since()
    {
        using var v = new Vortex();
        v.Put("Lamps-1", @"meshes\lamp.nif", "lamps"); v.Put("Lamps-1", @"meshes\old.nif", "lamps"); v.Put("Retex-1", @"meshes\old.nif", "retex");
        v.Put("Lamps-1", "P.esm", "lamps");
        v.Entries(Vortex.Entry("p.esm"));
        v.Mods(Vortex.Mod("Lamps-1"), Vortex.Mod("Retex-1"));
        v.Record((@"meshes\lamp.nif", "Lamps-1"), (@"meshes\old.nif", "Lamps-1"), ("P.esm", "Lamps-1"), (@"textures\r.dds", "Retex-1"));
        Assert.Equal(("Lamps-1", "Vortex's deployment record"), (v.Read().Conflicts.Single().Winner, v.Read().Conflicts.Single().How));

        v.Update("Retex-1", @"meshes\lamp.nif", "retex");
        v.Update("Retex-1", "P.esm", "retex");
        var vo = v.Read();
        var lamp = vo.Conflicts.Single(c => c.File == @"meshes\lamp.nif");
        Assert.Equal((null, "the last deploy used Lamps-1, but the copy in Retex-1 was added or changed after it"), (lamp.Winner, lamp.How));
        Assert.Equal("left out", vo.Plugins.Single().Where);

        // the winner's own copy changed; then deployed again, and a record without times
        v.Record((@"meshes\lamp.nif", "Lamps-1"), (@"meshes\old.nif", "Lamps-1"), ("P.esm", "Lamps-1"), (@"textures\r.dds", "Retex-1"));
        Assert.All(v.Read().Conflicts, c => Assert.Equal("Lamps-1", c.Winner));
        v.Update("Lamps-1", @"meshes\lamp.nif", "lamps 2");
        Assert.Contains("the copy in Lamps-1 was added or changed", v.Read().Conflicts.Single(c => c.File == @"meshes\lamp.nif").How);
        VortexRecord.Write(v.Data, v.Staging, [(@"meshes\lamp.nif", "Lamps-1"), (@"textures\r.dds", "Retex-1")], times: false);
        Assert.Contains("Vortex's record doesn't say whether", v.Read().Conflicts.Single(c => c.File == @"meshes\lamp.nif").How);
    }

    [Fact]
    public void Datas_copy_of_a_file_that_its_mod_no_longer_holds_may_go()
    {
        using var v = new Vortex();
        v.Put("A-1", "ModA.esm", "a"); v.Put("", @"meshes\x.nif", "old"); v.Put("", "Old.esm", "old");
        v.Entries(Vortex.Entry("moda.esm", "A-1"), Vortex.Entry("old.esm"));
        v.Mods(Vortex.Mod("A-1"));
        v.Record(("ModA.esm", "A-1"), (@"meshes\x.nif", "A-1"), ("Old.esm", "A-1"));

        var vo = v.Read();

        Assert.Equal("Data's copy was deployed from mod A-1, which no longer holds it, so a deploy takes it away", vo.MayGo(@"meshes\x.nif"));
        Assert.Null(vo.MayGo("ModA.esm"));
        Assert.Contains(vo.Problems, p => p.StartsWith("Old.esm is enabled in the load order, but mod A-1, which it was deployed from, no longer holds it"));
        Assert.Single(vo.Problems);
    }

    /// <summary>The load order export doesn't say which mods are enabled, so by itself it is only an order.</summary>
    [Fact]
    public void Without_a_modlist_only_the_order_is_read_and_no_staged_mod()
    {
        using var v = new Vortex();
        v.Put("A-1", "ModA.esm", "a"); v.Put("Fix-1", "ModA.esm", "f"); v.Put("Retex-1", @"meshes\x.nif", "r");
        v.Record(("ModA.esm", "A-1"), (@"meshes\x.nif", "Retex-1"), (@"meshes\gone.nif", "Gone-1"));
        v.Entries(Vortex.Entry("modb.esm", "B-1"), Vortex.Entry("moda.esm", "A-1"), Vortex.Entry("off.esm", "Off-1", enabled: false));

        var vo = v.Read(modlist: false);

        Assert.Equal(["modb.esm", "moda.esm"], vo.Order.Listed);
        Assert.Equal(["off.esm"], vo.Order.TurnedOff);
        Assert.Null(vo.StagingDir);
        Assert.Empty(vo.ModDirs);
        Assert.Empty(vo.PluginPaths);
        Assert.Empty(vo.Conflicts);
        Assert.Empty(vo.Problems);
        Assert.Null(vo.MayGo(@"meshes\gone.nif"));
        Assert.Contains("Data folder as it is now", vo.Notes.Single());
        var text = VortexOrder.Text(vo);
        Assert.Contains("plugins: 3 listed, 1 disabled", text);
        Assert.DoesNotContain("-1", text.Replace(v.Dir, ""));   // no mod is named
    }

    /// <summary>The mod that the export names for a plugin doesn't count as enabled when the modlist says nothing of it.</summary>
    [Fact]
    public void A_mod_that_the_modlist_does_not_enable_is_not_read()
    {
        using var v = new Vortex();
        v.Put("A-1", "ModA.esm", "a"); v.Put("A-1", @"meshes\x.nif", "a"); v.Put("B-1", @"meshes\x.nif", "b");
        v.Entries(Vortex.Entry("moda.esm", "A-1"));
        v.Mods(Vortex.Mod("B-1"));

        var vo = v.Read();

        Assert.Equal(["B-1"], vo.ModDirs.Select(Path.GetFileName));
        Assert.Empty(vo.Conflicts);
        Assert.Equal("not found", vo.Plugins.Single().Where);
        v.Put("", "ModA.esm", "a");
        Assert.Contains(v.Read().Problems, p => p.StartsWith("ModA.esm is enabled in the load order, but the modlist doesn't enable its mod A-1"));
    }

    [Fact]
    public void With_a_modlist_and_no_staging_folder_the_reader_asks_for_it()
    {
        using var v = new Vortex();
        v.Entries(Vortex.Entry("moda.esm", "A-1"));
        v.Mods(Vortex.Mod("A-1"));
        Assert.Null(VortexOrder.Read(new(v.Export, v.Data, null, v.Modlist, v.MyGames, UsualStaging: Path.Combine(v.Dir, "nowhere")), out var error));
        Assert.Contains("--vortex-staging", error);
    }

    [Fact]
    public void Text_cuts_a_long_list_and_says_how_to_see_the_rest()
    {
        using var v = new Vortex();
        v.Entries(Enumerable.Range(1, 5).Select(i => Vortex.Entry($"m{i}.esm")).ToArray());
        v.Mods();

        var vo = v.Read();

        Assert.Contains("and 3 more (--verbose lists them all)", VortexOrder.Text(vo, max: 2));
        var all = VortexOrder.Text(vo, max: int.MaxValue);
        Assert.Contains("m5.esm: it isn't in Data", all);
        Assert.DoesNotContain("more (", all);
    }
}
