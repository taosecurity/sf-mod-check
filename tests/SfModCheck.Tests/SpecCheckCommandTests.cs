// The spec-check command line, through the built exe on a made-up mod: the README's example, exit codes, refusals, --json,
// --max, --log, and the fields that Mutagen misreads (Misread.cs).
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class SpecCheckCommandTests
{
    const string Example = """
        { "records": [
          { "record": "MyMug", "fields": { "Name": "Tin Mug", "Value": 10, "Weight": 0.1, "Keywords": { "holds": ["MyKeyword"] } } },
          { "record": "MyMenu", "fields": { "MenuButtons.Text": ["Confirm", "Back"] } },
          { "record": "MyQuest", "fields": { "VirtualMachineAdapter.Scripts[Name=MyScript].Properties[Name=Cooldown].Data": 1.5 } },
          { "record": "MyLamp", "type": "MISC" }
        ] }
        """;

    /// <summary>A game folder whose Data holds a made-up Starfield.esm, and a mod folder with MyMod.esm and MySpell.esm.</summary>
    sealed class Setup : Sandbox
    {
        public string Data => Sub(Path.Combine("game", "Data"));
        public string Root => Sub("my mod");   // a path with a space
        public string Mod => Path.Combine(Root, "MyMod.esm");
        public string Fields => Path.Combine(Root, "MyFields.esm");

        public Setup()
        {
            var o = new WriteOptions { GapCheck = false, FixEffects = false };
            using (var g = new GameData(Data)) PluginWriter.Write(BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), Data, g, o);
            var m = BuildKit.Plugin.New("MyMod.esm", PluginStyle.Full, "test", "made-up mod");
            var kw = m.Keywords.AddNew("MyKeyword");
            var mug = m.MiscItems.AddNew("MyMug");
            (mug.Name, mug.Value, mug.Weight, mug.Keywords) = ("Tin Mug", 12, 0.1f, [kw.ToLink<IKeywordGetter>()]);
            var menu = m.Messages.AddNew("MyMenu");
            menu.MenuButtons.Add(new MessageButton { Text = "Confirm" });
            menu.MenuButtons.Add(new MessageButton { Text = "Back" });
            m.Quests.AddNew("MyQuest").VirtualMachineAdapter = new QuestAdapter
            {
                Scripts = [new ScriptEntry { Name = "MyScript", Properties = [new ScriptFloatProperty { Name = "Cooldown", Data = 1.5f }] }],
            };
            using (var g = new GameData(Data)) PluginWriter.Write(m, Root, g, o);

            var f = BuildKit.Plugin.New("MyFields.esm", PluginStyle.Full, "test", "made-up mod");
            var effect = f.MagicEffects.AddNew("MyEffect");
            f.Spells.AddNew("MySpell").Effects.Add(new Effect { BaseEffect = effect.ToNullableLink<IMagicEffectGetter>(), Data = new EffectData { Area = BitConverter.SingleToInt32Bits(4.5f), Duration = 7 } });
            f.Statics.AddNew("MyStatic").DirtinessScale = new Percent((BitConverter.SingleToUInt32Bits(0.8f) + 0.25) / uint.MaxValue);
            f.Worldspaces.AddNew("MyWorld").ObjectBoundsMin = new P2Float(-700 / 4096f, 0);
            using (var g = new GameData(Data)) PluginWriter.Write(f, Root, g, o);
        }

        public string Spec(string text, string name = "my spec.json") { var p = Path.Combine(Dir, name); File.WriteAllText(p, text); return p; }

        public (int Code, string Stdout, string Stderr) Run(params string[] args) => ExeTests.RunSplit([.. new[] { "spec-check" }, .. args, "--data", Data]);

        public (int Code, string Stdout, string Stderr) One(string plugin, string record, string field, string value) =>
            Run(plugin, Spec($$"""{ "records": [ { "record": "{{record}}", "fields": { "{{field}}": {{value}} } } ] }"""));
    }

    static string Last(string s) => s.TrimEnd().Split('\n')[^1].TrimEnd('\r');

    [Fact]
    public void The_readmes_example_says_what_the_readme_shows()
    {
        using var s = new Setup();
        var (code, stdout, stderr) = s.Run(s.Mod, s.Spec(Example, "myspec.json"));
        Assert.Equal("""
            MyMod.esm against myspec.json
            MISSING: MyLamp: the plugin has no record with this EditorID
            DIFFERENT: MISC MyMug [000801:MyMod.esm]
              Value:
                spec:   10
                plugin: 12
              3 other fields match
            matching (2):
              MESG MyMenu [000802:MyMod.esm]: 1 field
              QUST MyQuest [000803:MyMod.esm]: 1 field
            in the plugin, not in the spec, KYWD 1 (1):
              KYWD MyKeyword [000800:MyMod.esm]
            RESULT: 4 records in the spec: 2 matching, 1 different, 1 missing; 1 other record in the plugin
            """.ReplaceLineEndings("\n"), stdout.ReplaceLineEndings("\n").TrimEnd());
        Assert.Equal(1, code);
        Assert.Contains("sf-mod-check", stderr);
    }

    [Fact]
    public void Exit_0_only_when_every_record_matches_and_2_for_an_error_in_the_spec()
    {
        using var s = new Setup();
        Assert.Equal(0, s.One(s.Mod, "MyMug", "Value", "12").Code);
        Assert.Equal(1, s.One(s.Mod, "MyMug", "Value", "10").Code);
        Assert.Equal(1, s.One(s.Mod, "MyLamp", "Value", "12").Code);
        Assert.Equal(2, s.One(s.Mod, "MyMug", "Valu", "12").Code);
        // a FormKey with a mistake in it is no EditorID that the plugin lacks
        var (code, stdout, _) = s.One(s.Mod, "0801:MyMod.esm", "Value", "12");
        Assert.Equal(2, code);
        Assert.Contains("ERROR IN THE SPEC: 0801:MyMod.esm: this isn't a FormKey", stdout);
        Assert.Equal(2, s.One(s.Mod, "01000801", "Value", "12").Code);   // nor is a console FormID
        Assert.Equal(1, s.One(s.Mod, "MyMenu", "Flags", "\"NoSuchFlag\"").Code);
    }

    [Theory]
    [InlineData("MySpell", "Effects[0].Data.Area", "4.5", "1083179008")]
    [InlineData("MySpell", "Effects[Data.Area=4.5].Data.Duration", "7", "8")]
    [InlineData("MyStatic", "DirtinessScale", "0.8", "0.2476")]
    [InlineData("MyWorld", "ObjectBoundsMin", "\"-700, 0\"", "\"-0.1708984375, 0\"")]
    [InlineData("MyEffect", "CastType", "0", "\" \"")]   // blanks are no value, though the stored one is 0
    public void A_field_that_Mutagen_misreads_has_the_value_that_find_shows(string record, string field, string right, string wrong)
    {
        using var s = new Setup();
        var good = s.One(s.Fields, record, field, right);
        Assert.True(good.Code == 0, good.Stdout);
        Assert.Equal(1, s.One(s.Fields, record, field, wrong).Code);
    }

    [Fact]
    public void A_partial_form_of_another_type_has_one_reason_in_the_text_and_in_Json()
    {
        using var s = new Setup();
        var bytes = File.ReadAllBytes(s.Mod);
        var at = Enumerable.Range(0, bytes.Length - 24).Single(i => bytes.AsSpan(i, 4).SequenceEqual("MISC"u8) && BitConverter.ToUInt32(bytes, i + 12) == 0x801);
        bytes[at + 9] |= 0x40;   // MyMug's flag 0x4000
        File.WriteAllBytes(s.Mod, bytes);
        var spec = s.Spec(Example);
        const string Why = "this record type isn't one that xEdit's definitions give partial forms to (cells, topics, locations, quests and worldspaces)";
        var (code, stdout, _) = s.Run(s.Mod, spec);
        Assert.Equal(2, code);
        Assert.Equal(2, stdout.Split(Why).Length);
        Assert.Contains("NOT CHECKED: MISC MyMug [000801:MyMod.esm]", stdout);
        (code, stdout, _) = s.Run(s.Mod, spec, "--json");
        Assert.Equal(2, code);
        Assert.Equal(2, JsonDocument.Parse(stdout).RootElement.GetProperty("records").EnumerateArray().Select(r => r.GetRawText()).Aggregate("", string.Concat).Replace("\\u0027", "'").Split(Why).Length);
        Assert.Equal(1, JsonDocument.Parse(stdout).RootElement.GetProperty("recordsNotChecked").GetInt32());
    }

    [Fact]
    public void Json_has_every_key_and_max_cuts_only_the_text()
    {
        using var s = new Setup();
        var spec = s.Spec(Example);
        var (code, stdout, stderr) = s.Run(s.Mod, spec, "--json", "--max", "1");
        Assert.Equal((1, ""), (code, stderr));
        var o = JsonShape.Exactly(JsonDocument.Parse(stdout).RootElement, "spec-check", "tool:string", "version:string", "plugin:string", "spec:string", "records:array",
            "others:array", "matching:number", "different:number", "missing:number", "specErrors:number", "recordsNotChecked:number", "notChecked:array", "notes:array", "result:string");
        Assert.Equal(4, o.GetProperty("records").GetArrayLength());
        Assert.Equal("different", o.GetProperty("result").GetString());
        Assert.Contains("... and 1 more (--max 0 lists them all)", s.Run(s.Mod, spec, "--max", "1").Stdout);
        Assert.DoesNotContain("more (--max", s.Run(s.Mod, spec, "--max", "0").Stdout);
    }

    [Theory]
    [InlineData("spec-check doesn't take --plugins", "--plugins", "p.txt")]
    [InlineData("--max needs a whole number", "--max", "-1")]
    [InlineData("too many arguments", "other.json")]
    public void Bad_input_is_refused_with_the_reason(string why, params string[] args)
    {
        using var s = new Setup();
        var spec = s.Spec(Example);
        var (code, stdout, _) = s.Run([s.Mod, spec, .. args]);
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT CHECK (", Last(stdout));
        Assert.Contains(why, Last(stdout));
        var (json, jsonOut, _) = s.Run([s.Mod, spec, .. args, "--json"]);
        Assert.Equal(2, json);
        Assert.Contains(why, JsonDocument.Parse(jsonOut).RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public void A_plugin_or_a_spec_that_cannot_be_used_is_refused_by_name()
    {
        using var s = new Setup();
        var spec = s.Spec(Example);
        void Refused(string why, params string[] args)
        {
            var (code, stdout, _) = s.Run(args);
            Assert.Equal(2, code);
            Assert.Contains(why, Last(stdout));
        }
        Refused("no spec file given", s.Mod);
        Refused("no plugin given");
        Refused("gone.json can't be read", s.Mod, Path.Combine(s.Dir, "gone.json"));
        Refused("bad.json isn't valid JSON", s.Mod, s.Spec("{ \"records\": [", "bad.json"));
        Refused("Gone.esm doesn't exist", Path.Combine(s.Root, "Gone.esm"), spec);
        Refused("my mod is a folder", s.Mod, s.Root);
        Refused("give the plugin first and then the spec", spec, s.Mod);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("\"FB_Kw\"")]
    public void A_field_that_cannot_be_read_never_counts_as_empty(string value)
    {
        using var s = new Sandbox();
        var mod = FullReadTests.Build(s, "FR_Bad");
        (int Code, string Stdout, string Stderr) Run(string field, string v)
        {
            var spec = Path.Combine(s.Dir, "spec.json");
            File.WriteAllText(spec, $$"""{ "records": [ { "record": "FR_Bad", "fields": { "{{field}}": {{v}} } } ] }""");
            return ExeTests.RunSplit("spec-check", mod, spec, "--data", Path.GetDirectoryName(mod)!);
        }
        var bad = Run("PlanetID", value);
        Assert.Equal(2, bad.Code);
        Assert.Contains("PlanetID: it can't be read", bad.Stdout);
        Assert.Equal(0, Run("Keywords", "[\"FB_Kw\"]").Code);   // the rest of the record can
    }

    [Fact]
    public void Records_that_cannot_be_read_are_noted_for_the_plugin_and_not_for_its_masters()
    {
        using var w = new World();
        var (stray, _) = CleanUnreadableTests.Build(w, "stray", stray: true);
        var noGap = new WriteOptions { GapCheck = false, FixEffects = false };
        using (var g = new GameData(w.Dir))
        {
            g.Open("stray.esm");
            var m = BuildKit.Plugin.New("MyTop.esm", PluginStyle.Full, "test", "made-up mod");
            m.FormLists.AddNew("MyList").Items.Add(new FormKey(ModKey.FromFileName("stray.esm"), 0x800).ToLink<IStarfieldMajorRecordGetter>());
            PluginWriter.Write(m, w.Dir, g, noGap);
        }
        var spec = Path.Combine(w.Dir, "spec.json");
        File.WriteAllText(spec, """{ "records": [ { "record": "MyList" } ] }""");
        const string note = "records not read in full: stray.esm";
        Assert.Contains(note, ExeTests.RunSplit("spec-check", stray, spec, "--data", w.Dir).Stderr);
        var top = ExeTests.RunSplit("spec-check", Path.Combine(w.Dir, "MyTop.esm"), spec, "--data", w.Dir);
        Assert.True(top.Item1 == 0, top.Stdout + top.Stderr);
        Assert.DoesNotContain(note, top.Stderr);
    }

    // a localized plugin that has to be read around is read from a copy in the temp folder, which stays while a plugin is open
    [Fact]
    public void Nothing_is_left_in_the_temp_folder()
    {
        using var w = new World();
        var (stray, _) = CleanUnreadableTests.Build(w, "stray", stray: true);
        var bytes = File.ReadAllBytes(stray);
        bytes[8] |= 0x80;
        File.WriteAllBytes(stray, bytes);
        var spec = Path.Combine(w.Dir, "spec.json");
        File.WriteAllText(spec, """{ "records": [ { "record": "MyList" } ] }""");
        var tmp = w.Sub("temp");
        var log = Path.Combine(w.Dir, "run.log");
        var exe = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "sf-mod-check.exe" : "sf-mod-check");
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "spec-check", stray, spec, "--data", w.Dir, "--log", log }) psi.ArgumentList.Add(a);
        psi.Environment["TMP"] = psi.Environment["TEMP"] = psi.Environment["TMPDIR"] = tmp;
        psi.Environment.Remove("SFMODCHECK_MIRROR");
        using var p = System.Diagnostics.Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 2 && o.Contains("not checked"), o + err.Result);
        Assert.Empty(Directory.EnumerateFileSystemEntries(tmp, "sf-mod-check-read-*"));
    }

    [Fact]
    public void The_log_never_goes_over_the_spec()
    {
        using var s = new Setup();
        var spec = s.Spec(Example);
        var (code, stdout, _) = s.Run(s.Mod, spec, "--log", spec);
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT CHECK (", Last(stdout));
        Assert.Equal(Example, File.ReadAllText(spec));
    }
}
