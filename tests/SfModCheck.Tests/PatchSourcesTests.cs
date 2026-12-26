// patch-sources.json (0.15.0): the manifest `patch` writes beside the patch, and the record hash it holds for each
// editor's copy of a patched record. Made-up plugins only.
using System.Security.Cryptography;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class PatchSourcesTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    sealed class Game : Sandbox
    {
        public readonly string Data;
        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
            var misc = b.MiscItems.AddNew("B_Misc");
            misc.Value = 5;
            misc.Weight = 1;
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        public void Mod(string name, Action<MiscItem> change)
        {
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            change(mod.MiscItems.GetOrAddAsOverride(g.Open("Base.esm").MiscItems.First(m => m.EditorID == "B_Misc")));
            PluginWriter.Write(mod, Data, g, NoGap);
        }

        public string Out => Path.Combine(Dir, "patch");
        public string Manifest => Path.Combine(Out, "patch-sources.json");

        public (int Code, string Stdout, string Stderr) Patch(params string[] active)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, active.Select(a => "*" + a));
            return ExeTests.RunSplit("patch", "--data", Data, "--plugins", txt, "--out", Out, "--quiet");
        }

        public JsonElement Read() => JsonDocument.Parse(File.ReadAllText(Manifest)).RootElement;

    }

    /// <summary>The record's header bytes the hash leaves out: version control and timestamp (16 to 19), form version
    /// (20 and 21) and the second version-control field (22 and 23).</summary>
    [Fact]
    public void The_hash_leaves_out_the_version_control_timestamp_and_form_version_fields()
    {
        using var game = new Game();
        game.Mod("ModA.esm", m => m.Value = 10);
        var path = Path.Combine(game.Data, "ModA.esm");
        string Hash(string file)
        {
            using var f = new RawFile(file);
            string? h = null;
            new RawWalker(f, deep: false, (_, _, _) => { }) { OnRecord = r => { if (r.Sig == "MISC") h = PatchSources.RecordHash(f, r); } }.Walk();
            return h!;
        }
        long Offset(string file)
        {
            using var f = new RawFile(file);
            long o = -1;
            new RawWalker(f, deep: false, (_, _, _) => { }) { OnRecord = r => { if (r.Sig == "MISC") o = r.Offset; } }.Walk();
            return o;
        }
        var before = Hash(path);
        var off = Offset(path);
        var bytes = File.ReadAllBytes(path);
        for (var i = 16; i < 24; i++) bytes[off + i] ^= 0x5A;
        var tweaked = Path.Combine(game.Sub("tweaked"), "ModA.esm");
        File.WriteAllBytes(tweaked, bytes);
        Assert.Equal(before, Hash(tweaked));
        // a byte of the record's data does count
        bytes[off + 24 + 8] ^= 0x01;
        File.WriteAllBytes(tweaked, bytes);
        Assert.NotEqual(before, Hash(tweaked));
    }

    [Fact]
    public void A_compressed_copy_hashes_like_the_same_data_stored_plain()
    {
        var body = new byte[] { (byte)'E', (byte)'D', (byte)'I', (byte)'D', 2, 0, (byte)'x', 0 };
        Assert.Equal(PatchSources.Hash(0x0, body), PatchSources.Hash(Flags.Compressed, body));
        Assert.NotEqual(PatchSources.Hash(0x0, body), PatchSources.Hash(Flags.Deleted, body));   // other flags count
    }

    [Fact]
    public void The_manifest_and_its_keys_are_in_the_readme_agents_and_changelog()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "PatchSources.cs"))) dir = dir.Parent;
        Assert.True(dir != null, "src\\PatchSources.cs not found above " + AppContext.BaseDirectory);
        string Doc(string n) => File.ReadAllText(Path.Combine(dir!.FullName, n));
        Assert.Contains("`patch-sources.json`", Doc("README.md"));
        Assert.Contains("`patch-sources.json`", Doc("CHANGELOG.md").Split("\n## 0.14.0")[0]);
        var agents = Doc("AGENTS.md");
        foreach (var key in new[] { "schema", "tool", "made", "patch", "loadOrder.plugins", "masters", "position", "modified", "sha256",
                                    "records", "formKey", "type", "editorId", "editors", "plugin", "hash" })
            Assert.True(agents.Contains("`" + key + "`"), $"AGENTS.md doesn't name patch-sources.json's key {key}");
    }

}
