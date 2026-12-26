// sf-mod-check find 0.16.1 on made-up plugins outside Data: --plugin with --masters-dir, a light master's link in a
// condition, the whole-plugin listing with --max and --type, the refused option mixes, and MO2's My Games Data folder.
// Each fails on 0.16.0: --plugin, --masters-dir and --max are unknown options there, and a list's entries (conditions)
// print only as a count.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class FindPluginTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>masters\ holds BaseQ.esm (full: magic effect BQ_Effect, global BQ_Global) and LightM.esm (light: actor
    /// value LM_Value). patch\ holds Patch.esm (full, masters BaseQ.esm and LightM.esm): it overrides BQ_Effect with two
    /// conditions, GetValue(LM_Value) == 0 OR'd with GetGlobalValue(BQ_Global) == 1, and adds keywords P_One, P_Two and
    /// P_Three. Data\ is an empty game folder, so nothing comes from a real game.</summary>
    sealed class Set : Sandbox
    {
        public readonly string Masters, PatchDir, Patch, Data;
        public readonly FormKey Effect, LightValue, Global;

        public Set()
        {
            Masters = Sub("masters");
            PatchDir = Sub("patch");
            Data = Sub("Data");
            var b = Plugin.New("BaseQ.esm", PluginStyle.Full, "test", "made-up base");
            Effect = b.MagicEffects.AddNew("BQ_Effect").FormKey;
            Global = b.Globals.AddNew("BQ_Global").FormKey;
            using (var g = new GameData(Masters)) PluginWriter.Write(b, Masters, g, NoGap);
            var l = Plugin.New("LightM.esm", PluginStyle.Light, "test", "made-up light master");
            LightValue = l.ActorValueInformation.AddNew("LM_Value").FormKey;
            using (var g = new GameData(Masters)) PluginWriter.Write(l, Masters, g, NoGap);

            var p = Plugin.New("Patch.esm", PluginStyle.Full, "test", "made-up patch");
            using (var g = new GameData(Masters))
            {
                var baseMod = g.Open("BaseQ.esm");
                g.Open("LightM.esm");
                var mgef = p.MagicEffects.GetOrAddAsOverride(baseMod.MagicEffects.First());
                var getValue = new GetValueConditionData();
                getValue.FirstParameter.SetTo(LightValue);
                mgef.Conditions.Add(new ConditionFloat { CompareOperator = CompareOperator.EqualTo, Flags = Condition.Flag.OR, Data = getValue, ComparisonValue = 0 });
                var getGlobal = new GetGlobalValueConditionData();
                getGlobal.FirstParameter.Link.SetTo(Global);
                mgef.Conditions.Add(new ConditionFloat { CompareOperator = CompareOperator.EqualTo, Data = getGlobal, ComparisonValue = 1 });
                p.Keywords.AddNew("P_One");
                p.Keywords.AddNew("P_Two");
                p.Keywords.AddNew("P_Three");
                PluginWriter.Write(p, PatchDir, g, NoGap);
            }
            Patch = Path.Combine(PatchDir, "Patch.esm");
        }

        public (int Code, string Stdout, string Stderr) Find(params string[] args) =>
            ExeTests.RunSplit(new[] { "find" }.Concat(args).Concat(["--data", Data]).ToArray());
    }

    [Fact]
    public void Option_mixes_that_would_ignore_an_option_and_a_missing_master_stop_with_exit_2()
    {
        using var s = new Set();
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*BaseQ.esm"]);
        var (code, stdout, stderr) = s.Find("BQ_Effect", "--plugin", s.Patch, "--plugins", txt);
        Assert.Equal(2, code);
        Assert.Contains("RESULT: CANNOT CHECK (--plugin with --plugins or --mo2: give one load order)", stdout);
        (code, stdout, stderr) = s.Find("BQ_Effect", "--plugin", s.Patch, "--extra-data", s.Masters);
        Assert.Equal(2, code);
        Assert.Contains("use --masters-dir", stderr);
        (code, stdout, stderr) = s.Find("BQ_Effect", "--masters-dir", s.Masters, "--plugins", txt);
        Assert.Equal(2, code);
        Assert.Contains("RESULT: CANNOT CHECK (--masters-dir without --plugin)", stdout);
        (code, stdout, stderr) = s.Find("BQ_Effect", "--plugin", s.Patch, "--masters-dir", s.Masters, "--max", "5");
        Assert.Equal(2, code);
        Assert.Contains("--max limits the whole-plugin listing", stderr);
        (code, stdout, stderr) = s.Find("--plugin", s.Patch, "--masters-dir", s.Masters, "--max", "many");
        Assert.Equal(2, code);
        Assert.Contains("--max needs a whole number", stderr);
        // without --masters-dir the masters are looked for in the plugin's folder and Data only
        (code, stdout, stderr) = s.Find("--plugin", s.Patch);
        Assert.Equal(2, code);
        Assert.Contains("can't find Patch.esm's master BaseQ.esm", stderr);
        Assert.Contains("give its folder with --masters-dir", stderr);
        // a folder given as --plugin says so (bug hunt 0.16.1), not "that file doesn't exist"
        (code, stdout, stderr) = s.Find("--plugin", s.Masters);
        Assert.Equal(2, code);
        Assert.Contains("that is a folder. Give the plugin file itself", stderr);
        // conflict doesn't take --plugin
        (code, _, stderr) = ExeTests.RunSplit("conflict", "--plugin", s.Patch, "--data", s.Data);
        Assert.Equal(2, code);
        Assert.Contains("unknown option --plugin", stderr);
    }

    [Fact]
    public void A_condition_parameter_of_0_still_prints()
    {
        var text = typeof(FindCommand).GetMethod("ConditionText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        string Link(IFormLinkGetter l) => $"[{l.FormKey}]";
        string Run(IConditionGetter c) => (string)text.Invoke(null, [c, (Func<IFormLinkGetter, string>)Link])!;
        var quest = FormKey.Factory("000800:BaseQ.esm");
        var stage = new GetStageDoneConditionData();
        stage.FirstParameter.Link.SetTo(quest);
        Assert.Equal($"GetStageDone([{quest}], 0) == 1 (run on Subject)",
            Run(new ConditionFloat { CompareOperator = CompareOperator.EqualTo, Data = stage, ComparisonValue = 1 }));
        Assert.Equal("GetIsAliasRef(0) == 1 (run on Subject)",
            Run(new ConditionFloat { CompareOperator = CompareOperator.EqualTo, Data = new GetIsAliasRefConditionData(), ComparisonValue = 1 }));
        var stageOf = new GetStageConditionData();
        stageOf.FirstParameter.Link.SetTo(quest);
        Assert.Equal($"GetStage([{quest}]) >= 10 (run on Subject)",
            Run(new ConditionFloat { CompareOperator = CompareOperator.GreaterThanOrEqualTo, Data = stageOf, ComparisonValue = 10 }));
    }

    /// <summary>Code review round 4: an enum parameter's first value is a real choice and prints; on 3e74e7b
    /// GetIsSex(Male) came out as GetIsSex() and GetPos(X) as GetPos().</summary>
    [Fact]
    public void An_enum_condition_parameter_at_its_first_value_still_prints()
    {
        var text = typeof(FindCommand).GetMethod("ConditionText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        string Link(IFormLinkGetter l) => $"[{l.FormKey}]";
        string Run(IConditionGetter c) => (string)text.Invoke(null, [c, (Func<IFormLinkGetter, string>)Link])!;
        var sex = new GetIsSexConditionData();
        var sexName = sex.FirstParameter.ToString();
        Assert.Equal($"GetIsSex({sexName}) == 1 (run on Subject)",
            Run(new ConditionFloat { CompareOperator = CompareOperator.EqualTo, Data = sex, ComparisonValue = 1 }));
        var pos = new GetPosConditionData();
        var axisName = pos.FirstParameter.ToString();
        Assert.Equal($"GetPos({axisName}) > 100 (run on Subject)",
            Run(new ConditionFloat { CompareOperator = CompareOperator.GreaterThan, Data = pos, ComparisonValue = 100 }));
    }

    [Fact]
    public void An_MO2_profile_also_searches_the_My_Games_Data_folder_after_the_mods()
    {
        using var s = new Sandbox();
        var inst = s.Sub("Instance");
        var profile = s.Sub(Path.Combine("Instance", "profiles", "Main"));
        var modA = s.Sub(Path.Combine("Instance", "mods", "ModA"));
        var myGames = s.Sub(Path.Combine("Documents", "My Games", "Starfield", "Data"));
        File.WriteAllLines(Path.Combine(inst, "ModOrganizer.ini"), ["[General]", "selected_profile=@ByteArray(Main)"]);
        File.WriteAllLines(Path.Combine(profile, "plugins.txt"), ["*ModA.esm"]);
        File.WriteAllLines(Path.Combine(profile, "modlist.txt"), ["+ModA"]);
        var mo = Mo2Profile.Read(inst, null, out var error, myGames);
        Assert.True(mo != null, error);
        Assert.Equal([modA, myGames], mo!.ModDirs);
        mo = Mo2Profile.Read(inst, null, out error, Path.Combine(s.Dir, "no such folder"));
        Assert.Equal([modA], mo!.ModDirs);
    }

}
