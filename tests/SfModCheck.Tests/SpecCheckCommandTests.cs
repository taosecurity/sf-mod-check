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
