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
    public void Every_command_that_reads_a_load_order_takes_the_options_and_names_them_in_its_usage()
    {
        var commands = CommandTable.All.Where(c => c.Option("--vortex-loadorder") != null).Select(c => c.Name).Order(StringComparer.Ordinal);
        Assert.Equal(["ba2 find", "cell", "conflict", "find", "lines", "overrides", "patch", "scenes"], commands);
        Assert.All(new[] { Ba2Find.Usage, CellCommand.Usage, ConflictCommand.Usage, FindCommand.Usage, LinesCommand.Usage, OverridesCommand.Usage, PatchCommand.Usage, ScenesCommand.Usage },
            u => Assert.All(new[] { "--vortex-loadorder", "--vortex-modlist", "--vortex-staging" }, o => Assert.Contains(o, u)));
    }
}
