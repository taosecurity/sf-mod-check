// sf-mod-check 0.29.0 (PMTW6 rows 5 and 6): a mod archive with several plugins. `find` with no record and `scenes` cover
// every plugin of the archive that loaded (they named only the last one); `summary <archive>` names a plugin it left out.
// Each test fails on 0.28.1. All plugins are made up.
using System.IO.Compression;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class ArchiveRows0290Tests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Data\ holds Base.esm (keyword B_Kw). mod\ holds Lib.esm (keyword L_Kw) and Mod.esm (master Base.esm; keywords
    /// M_One, M_Two). EmptyData\ holds no plugin, so Mod.esm's master isn't found there.</summary>
    sealed class Set : Sandbox
    {
        public readonly string Data, ModDir, EmptyData;

        public Set()
        {
            Data = Sub("Data");
            ModDir = Sub("mod");
            EmptyData = Sub("EmptyData");
            var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base");
            b.Keywords.AddNew("B_Kw");
            using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, NoGap);
            var lib = Plugin.New("Lib.esm", PluginStyle.Full, "test", "made-up library");
            lib.Keywords.AddNew("L_Kw");
            using (var g = new GameData(ModDir)) PluginWriter.Write(lib, ModDir, g, NoGap);
            using (var g = new GameData(Data))
            {
                var baseMod = g.Open("Base.esm");
                var m = Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod");
                m.Keywords.GetOrAddAsOverride(baseMod.Keywords.First());
                m.Keywords.AddNew("M_One");
                m.Keywords.AddNew("M_Two");
                PluginWriter.Write(m, ModDir, g, NoGap);
            }
        }

        public string Zip(string name, params string[] plugins)
        {
            var zip = Path.Combine(Sub("zips"), name);
            using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
            foreach (var p in plugins)
                using (var w = z.CreateEntry(p).Open()) w.Write(File.ReadAllBytes(Path.Combine(ModDir, p)));
            return zip;
        }
    }

    [Fact]
    public void Find_with_no_record_lists_every_plugin_of_an_archive_and_says_so()
    {
        using var s = new Set();
        var zip = s.Zip("Two.zip", "Lib.esm", "Mod.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", zip, "--data", s.Data);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("L_Kw", stdout);
        Assert.Contains("M_One", stdout);
        Assert.Contains("M_Two", stdout);
        Assert.Contains("Lib.esm, Mod.esm", stdout);   // the header and the RESULT line name both plugins
        Assert.Contains("RESULT: FOUND 4 records", stdout);   // L_Kw, B_Kw's override and M_One and M_Two
        Assert.DoesNotContain("is the one --plugin names", stderr);

        var (jc, json, je) = ExeTests.RunSplit("find", "--plugin", zip, "--data", s.Data, "--json");
        Assert.True(jc == 0, json + je);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(["Lib.esm", "Mod.esm"], doc.RootElement.GetProperty("plugins").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    /// <summary>0.29.0 code-review round 1: a plugin that holds the same FormID twice (M_Two given M_One's) shows that
    /// record once, held by the plugin once, as 0.28.1 did; and a plugin whose name has ", " in it stays one entry of
    /// the JSON `plugins` array.</summary>
    [Fact]
    public void Find_with_no_record_names_a_plugin_once_for_a_duplicate_record_and_keeps_a_name_with_a_comma_whole()
    {
        using var s = new Set();
        // Mutagen refuses a FormID twice in one group, so the second copy is in another group: a keyword and a misc item
        var dupDir = s.Sub("dup");
        var d = Plugin.New("Dup.esm", PluginStyle.Full, "test", "made-up damaged mod");
        d.Keywords.AddNew("D_Kw");
        d.MiscItems.AddNew("D_Misc");
        using (var g = new GameData(dupDir)) PluginWriter.Write(d, dupDir, g, NoGap);
        var dup = Path.Combine(dupDir, "Dup.esm");
        var b = File.ReadAllBytes(dup);
        var items = Bytes.Items(b);
        var dupId = Bytes.U32(b, items.Single(i => !i.Group && i.Sig == "KYWD").Off + 12);
        Bytes.SetU32(b, items.Single(i => !i.Group && i.Sig == "MISC").Off + 12, dupId);
        File.WriteAllBytes(dup, b);
        var (code, json, err) = ExeTests.RunSplit("find", "--plugin", dup, "--data", s.Data, "--json");
        Assert.True(code == 0, json + err);
        using (var doc = JsonDocument.Parse(json))
        {
            var holders = doc.RootElement.GetProperty("matches").EnumerateArray()
                .Where(m => m.GetProperty("formKey").GetString()!.StartsWith($"{dupId & 0xFFFFFF:X6}:"))
                .Select(m => m.GetProperty("plugins").EnumerateArray().Select(e => e.GetString()).ToArray()).ToList();
            Assert.True(holders.Count == 1, json);
            Assert.Equal(["Dup.esm"], holders[0]);
        }

        File.Copy(Path.Combine(s.ModDir, "Lib.esm"), Path.Combine(s.ModDir, "Lib, Two.esm"));
        var zip = s.Zip("Comma.zip", "Lib, Two.esm", "Mod.esm");
        var (jc, j2, je) = ExeTests.RunSplit("find", "--plugin", zip, "--data", s.Data, "--json");
        Assert.True(jc == 0, j2 + je);
        using var d2 = JsonDocument.Parse(j2);
        Assert.Equal(["Lib, Two.esm", "Mod.esm"], d2.RootElement.GetProperty("plugins").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    [Fact]
    public void Find_with_no_record_on_one_plugin_still_names_just_that_plugin()
    {
        using var s = new Set();
        var (code, stdout, stderr) = ExeTests.RunSplit("find", "--plugin", Path.Combine(s.ModDir, "Mod.esm"), "--data", s.Data);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("in Mod.esm", stdout);
        Assert.DoesNotContain("Lib.esm", stdout);
    }

    [Fact]
    public void Summary_of_an_archive_names_the_plugin_it_left_out()
    {
        using var s = new Set();
        var zip = s.Zip("Two.zip", "Lib.esm", "Mod.esm");
        // no Base.esm in this Data folder, so Mod.esm's master isn't found and Mod.esm is left out
        var (code, stdout, stderr) = ExeTests.RunSplit("summary", zip, "--data", s.EmptyData);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("left out: Mod.esm (from Two.zip): ", stdout);
        Assert.Contains("1 plugin left out (Mod.esm (from Two.zip))", stdout);
        Assert.Contains("RESULT: Lib.esm: ", stdout);

        var (jc, json, je) = ExeTests.RunSplit("summary", zip, "--data", s.EmptyData, "--json");
        Assert.True(jc == 0, json + je);
        using var doc = JsonDocument.Parse(json);
        var left = doc.RootElement.GetProperty("leftOut").EnumerateArray().ToList();
        Assert.Single(left);
        Assert.Equal("Mod.esm (from Two.zip)", left[0].GetProperty("input").GetString());
        Assert.Contains("Base.esm", left[0].GetProperty("why").GetString());

        // with the master found, nothing is left out and the text has no such line
        var (c2, o2, e2) = ExeTests.RunSplit("summary", zip, "--data", s.Data);
        Assert.True(c2 == 0, o2 + e2);
        Assert.DoesNotContain("left out", o2);
        using var doc2 = JsonDocument.Parse(ExeTests.RunSplit("summary", zip, "--data", s.Data, "--json").Stdout);
        Assert.Empty(doc2.RootElement.GetProperty("leftOut").EnumerateArray());
    }

    [Fact]
    public void Scenes_with_an_archive_reads_the_scenes_of_every_plugin_of_it()
    {
        using var s = new Set();
        // Lib.esm: quest ScQuest with scene ScSceneA. Mod.esm (master Lib.esm): scene ScSceneB on the same quest, in an
        // override of it. The last plugin in load order is Mod.esm.
        var a = Plugin.New("ScLib.esm", PluginStyle.Full, "test", "made-up scene library");
        var quest = a.Quests.AddNew("ScQuest");
        var sa = new Scene(a) { EditorID = "ScSceneA", Quest = quest.ToNullableLink<IQuestGetter>() };
        sa.Phases.Add(new ScenePhase { Name = "ONE" });
        sa.Actions = new();
        quest.Scenes.Add(sa);
        using (var g = new GameData(s.ModDir)) PluginWriter.Write(a, s.ModDir, g, NoGap);
        using (var g = new GameData(s.ModDir))
        {
            var lib = g.Open("ScLib.esm");
            var m = Plugin.New("ScMod.esm", PluginStyle.Full, "test", "made-up scene mod");
            var q2 = m.Quests.GetOrAddAsOverride(lib.Quests.First());
            var sb = new Scene(m) { EditorID = "ScSceneB", Quest = q2.ToNullableLink<IQuestGetter>() };
            sb.Phases.Add(new ScenePhase { Name = "ONE" });
            sb.Actions = new();
            q2.Scenes.Add(sb);
            PluginWriter.Write(m, s.ModDir, g, NoGap);
        }
        var zip = s.Zip("Scn.zip", "ScLib.esm", "ScMod.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit("scenes", "ScQuest", "--plugin", zip, "--data", s.Data, "--verbose");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("ScSceneA", stdout);
        Assert.Contains("ScSceneB", stdout);
        Assert.Contains("RESULT: 2 scenes", stdout);
        Assert.DoesNotContain("is the one --plugin names", stderr);
    }
}
