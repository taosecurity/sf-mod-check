// 0.42.0: `edit --set` on the parts of a condition (ConditionSet.cs). Each result is compared with a condition that Mutagen wrote so from the start.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class ConditionSetTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");

    /// <summary>A recipe M_Old with one condition, and M_New with what it is to become.</summary>
    static Game Pair(Func<Records, Condition> old, Func<Records, Condition> now)
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            FormKey Glob(string name)
            {
                var made = new Global(b.Mod) { EditorID = name, Data = 1 };
                b.Mod.Globals.Add(made);
                return made.FormKey;
            }
            var quests = new[] { "M_Quest", "M_Other" }.Select(n => b.Mod.Quests.AddNew(n).FormKey).ToArray();
            var its = new Records(quests[0], quests[1], Glob("M_Glob"), Glob("M_Glob2"), b.Mod.Keywords.AddNew("M_Word").FormKey, b.Ref().FormKey, b.Mod.MiscItems.AddNew("M_Thing").FormKey,
                b.Mod.ActorValueInformation.AddNew("M_Value").FormKey, b.Mod.EquipTypes.AddNew("M_Equip").FormKey);
            b.Mod.ConstructibleObjects.AddNew("M_Old").Conditions.Add(old(its));
            b.Mod.ConstructibleObjects.AddNew("M_New").Conditions.Add(now(its));
        });
        return game;
    }

    sealed record Records(FormKey Quest, FormKey Other, FormKey Glob, FormKey Glob2, FormKey Word, FormKey Ref, FormKey Thing, FormKey Value, FormKey Equip);

    static ConditionFloat Is(ConditionData data, float value = 1, CompareOperator op = CompareOperator.EqualTo)
    {
        if (data.Unknown3 == 0 && data.RunOnType is Condition.RunOnType.Subject or Condition.RunOnType.Target or Condition.RunOnType.Reference) data.Unknown3 = -1;
        return new() { ComparisonValue = value, CompareOperator = op, Data = data };
    }

    static GetStageConditionData Stage(FormKey quest)
    {
        var data = new GetStageConditionData();
        data.FirstParameter.Link.SetTo(quest);
        return data;
    }

    static GetStageDoneConditionData Done(FormKey quest, int stage)
    {
        var data = new GetStageDoneConditionData { SecondParameter = stage };
        data.FirstParameter.Link.SetTo(quest);
        return data;
    }

    static GetIsIDConditionData Id(FormKey? thing, uint alias = 0, bool package = false)
    {
        var data = new GetIsIDConditionData { UseAliases = thing == null && !package, UsePackageData = package };
        data.FirstParameter = thing is { } key ? new FormLinkOrIndex<IPlaceableObjectGetter>(data, key) : new(data, alias);
        return data;
    }

    static GetValueConditionData Value(FormKey value)
    {
        var data = new GetValueConditionData();
        data.FirstParameter.SetTo(value);
        return data;
    }

    static T With<T>(T data, Action<T> change)
    {
        change(data);
        return data;
    }

    static readonly Dictionary<string, (Func<Records, Condition> Old, Func<Records, Condition> New, string[] Sets, string Said)> Cases = new()
    {
        ["value"] = (r => Is(Stage(r.Quest), 10), r => Is(Stage(r.Quest), 20.5f), ["Value=20.5"], "Conditions[0].Value: 10 -> 20.5"),
        ["global"] = (r => Global(r.Glob, Stage(r.Quest)), r => Global(r.Glob2, Stage(r.Quest)), ["Value=M_Glob2"], "-> M_Glob2 ["),
        ["operator"] = (r => Is(Stage(r.Quest), 10), r => Is(Stage(r.Quest), 10, CompareOperator.GreaterThanOrEqualTo), ["Operator=>="], "Conditions[0].Operator: == -> >="),
        ["less"] = (r => Is(Stage(r.Quest), 10, CompareOperator.LessThanOrEqualTo), r => Is(Stage(r.Quest), 10, CompareOperator.NotEqualTo), ["Operator=!="], "Conditions[0].Operator: <= -> !="),
        ["or"] = (r => Is(Stage(r.Quest)), r => With(Is(Stage(r.Quest)), c => c.Flags = Condition.Flag.OR), ["Or=true"], "Conditions[0].Or: false -> true"),
        ["and"] = (r => With(Is(Stage(r.Quest)), c => c.Flags = Condition.Flag.OR | Condition.Flag.SwapSubjectAndTarget), r => With(Is(Stage(r.Quest)), c => c.Flags = Condition.Flag.SwapSubjectAndTarget), ["Or=false"], "Conditions[0].Or: true -> false"),
        ["first"] = (r => Is(Stage(r.Quest)), r => Is(Stage(r.Other)), ["First=M_Other"], "-> M_Other ["),
        ["first by its value"] = (r => Is(Value(FormKey.Null)), r => Is(Value(r.Value)), ["First=M_Value"], "Conditions[0].First: none -> M_Value ["),
        ["first that mutagen has as a number"] = (_ => Is(new GetIsUsedItemEquipTypeConditionData()), r => Is(new GetIsUsedItemEquipTypeConditionData { FirstParameter = (EquipTypeFlag)(r.Equip.ID | 0x01000000) }), ["First=M_Equip"], "Conditions[0].First: none -> M_Equip ["),
        ["second"] = (r => Is(Done(r.Quest, 10)), r => Is(Done(r.Quest, 20)), ["Second=20"], "Conditions[0].Second: 10 -> 20"),
        ["text"] = (r => Is(Variable(r.Quest, "::a_var")), r => Is(Variable(r.Quest, "::b_var")), ["Second=::b_var"], "Conditions[0].Second: ::a_var -> \"::b_var\""),
        ["record to alias"] = (r => Is(Id(r.Thing)), _ => Is(Id(null, 7)), ["First=alias 7"], "] -> alias 7"),
        ["alias to record"] = (_ => Is(Id(null, 7)), r => Is(Id(r.Thing)), ["First=M_Thing"], "alias 7 -> M_Thing ["),
        ["alias to alias"] = (_ => Is(Id(null, 7)), _ => Is(Id(null, 0)), ["First=alias 0"], "alias 7 -> alias 0"),
        ["alias to package data"] = (_ => Is(Id(null, 7)), _ => Is(Id(null, 3, package: true)), ["First=package data 3"], "alias 7 -> package data 3"),
        ["runs on a reference"] = (r => Is(Stage(r.Quest)), r => Is(With(Stage(r.Quest), d => { d.RunOnType = Condition.RunOnType.Reference; d.Reference.SetTo(r.Ref); })), ["RunOn=Reference", "Reference=B_Ref"], "Conditions[0].RunOn: Subject -> Reference"),
        ["runs on the subject again"] = (r => Is(With(Stage(r.Quest), d => { d.RunOnType = Condition.RunOnType.Reference; d.Reference.SetTo(r.Ref); })), r => Is(Stage(r.Quest)), ["RunOn=subject"], "Conditions[0].RunOn: Reference -> Subject"),
        ["runs on an alias"] = (r => Is(Stage(r.Quest)), r => Is(With(Stage(r.Quest), d => (d.RunOnType, d.Unknown3) = (Condition.RunOnType.QuestAlias, 4))), ["RunOn=QuestAlias", "Third=4"], "Conditions[0].Third: 0 -> 4"),
        ["runs on another alias"] = (r => Is(With(Stage(r.Quest), d => (d.RunOnType, d.Unknown3) = (Condition.RunOnType.QuestAlias, 4))), r => Is(With(Stage(r.Quest), d => (d.RunOnType, d.Unknown3) = (Condition.RunOnType.QuestAlias, 5))), ["Third=5"], "Conditions[0].Third: 4 -> 5"),
        ["runs on a linked reference"] = (r => Is(Stage(r.Quest)), r => Is(With(Stage(r.Quest), d => (d.RunOnType, d.Unknown3) = (Condition.RunOnType.LinkedReference, (int)r.Word.ID | 0x01000000))), ["RunOn=LinkedReference", "Third=M_Word"], "Conditions[0].Third: none -> M_Word ["),
        ["runs on the killer"] = (r => Is(Stage(r.Quest)), r => Is(With(Stage(r.Quest), d => (d.RunOnType, d.Unknown3) = ((Condition.RunOnType)10, -1))), ["RunOn=MyKiller"], "Conditions[0].RunOn: Subject -> MyKiller"),
        ["function with the same first"] = (r => Is(Stage(r.Quest), 10), r => Is(Done(r.Quest, 0), 10), ["Function=GetStageDone"], "(run on Subject) -> GetStageDone([000802:Mod.esm], 0) == 10 (run on Subject)"),
        ["function and its second"] = (r => Is(Stage(r.Quest), 10), r => Is(Done(r.Quest, 30), 10), ["Function=getstagedone", "Second=30"], "Conditions[0].Second: 0 -> 30"),
        ["function without parameters"] = (r => Is(Stage(r.Quest)), _ => Is(new IsSneakingConditionData()), ["Function=IsSneaking"], "GetStage([000802:Mod.esm]) == 1 (run on Subject) -> IsSneaking() == 1 (run on Subject) (First is 0 now)"),
        ["function with another first"] = (r => Is(Stage(r.Quest)), r => Is(Id(r.Thing)), ["Function=GetIsID", "First=M_Thing"], "Conditions[0].First: None -> M_Thing ["),
        ["function on another reference"] = (r => Is(With(Done(r.Quest, 5), d => { d.RunOnType = Condition.RunOnType.Reference; d.Reference.SetTo(r.Ref); })), r => Is(With(Stage(r.Quest), d => { d.SecondParameter = 5; d.RunOnType = Condition.RunOnType.Reference; d.Reference.SetTo(r.Ref); })), ["Function=GetStage"], "(run on Reference: ["),
        ["function keeps an alias"] = (_ => Is(With(new GetIsReferenceConditionData { UseAliases = true }, d => d.FirstParameter = new FormLinkOrIndex<IPlacedSimpleGetter>(d, 6))), _ => Is(With(new GetDistanceConditionData { UseAliases = true }, d => d.FirstParameter = new FormLinkOrIndex<IPlacedSimpleGetter>(d, 6))), ["Function=GetDistance"], "GetIsReference(alias 6)"),
        ["function drops an alias"] = (_ => Is(Id(null, 7)), _ => Is(new IsSneakingConditionData()), ["Function=IsSneaking"], "(First is 0 now)"),
        ["function with a text"] = (r => Is(Stage(r.Quest)), r => Is(Variable(r.Quest, "::x")), ["Function=GetVMQuestVariable", "Second=::x"], "-> \"::x\""),
        ["function that keeps a value's link"] = (r => Is(Value(r.Value)), r => Is(With(new GetBaseValueConditionData(), d => d.FirstParameter.SetTo(r.Value))), ["Function=GetBaseValue"], "GetValue([00080"),
    };

    static ConditionGlobal Global(FormKey global, ConditionData data)
    {
        data.Unknown3 = -1;
        var made = new ConditionGlobal { Data = data };
        made.ComparisonValue.SetTo(global);
        return made;
    }

    static GetVMQuestVariableConditionData Variable(FormKey quest, string name)
    {
        var data = new GetVMQuestVariableConditionData { SecondParameter = name };
        data.FirstParameter.Link.SetTo(quest);
        return data;
    }

    public static TheoryData<string> Names => [.. Cases.Keys];

    static List<string> Conditions(string path, string record) => Record(path, record).Subrecords().Where(s => s.Sig is "CTDA" or "CIS1" or "CIS2").Select(s => s.Sig + Convert.ToHexString(s.Data)).ToList();

    [Theory]
    [MemberData(nameof(Names))]
    public void A_part_of_a_condition_changes(string name)
    {
        var (old, now, sets, said) = Cases[name];
        using var game = Pair(old, now);
        Assert.NotEqual(Conditions(Input(game), "M_New"), Conditions(Input(game), "M_Old"));
        var stdout = EditListFixTests.Ok(game, ["--type", "COBJ", "--where", "EditorID = M_Old", .. sets.SelectMany(s => new[] { "--set", "Conditions[0]." + s })]);
        Assert.Equal(Conditions(Input(game), "M_New"), Conditions(New(game), "M_Old"));
        Assert.True(stdout.Contains(said), stdout);
        var others = Record(Input(game), "M_Old").Subrecords().Where(s => s.Sig is not ("CTDA" or "CIS1" or "CIS2")).Select(s => s.Sig + Convert.ToHexString(s.Data));
        Assert.Equal(others, Record(New(game), "M_Old").Subrecords().Where(s => s.Sig is not ("CTDA" or "CIS1" or "CIS2")).Select(s => s.Sig + Convert.ToHexString(s.Data)));
    }

    static string No(Game game, params string[] sets)
    {
        var (code, stdout, stderr) = EditListFixTests.Edit(game, ["--type", "COBJ", "--where", "EditorID = M_Old", .. sets.SelectMany(s => new[] { "--set", s })]);
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED"), stdout + stderr);
        return stderr;
    }

    [Theory]
    [InlineData("COBJ's Conditions[0] is a condition, which has no part \"Nme\".", "A condition's parts are Function, First, Second, Third, Value, Operator, RunOn, Reference, Or, for example --set \"Conditions[0].Value=1\".", "Conditions[0].Nme=1")]
    [InlineData("COBJ's Conditions[0] is a condition, which has no part \"Data.FirstParameter\".", "A condition's parts are Function", "Conditions[0].Data.FirstParameter=1")]
    [InlineData("COBJ's Conditions[0] is a condition, and --set changes one part of it.", "A condition's parts are Function", "Conditions[0]=1")]
    [InlineData("COBJ's Conditions is a list of conditions, and --set changes one part of one of them.", "Conditions[0]. A condition's parts are Function", "Conditions.Value=1")]
    [InlineData("can't change Conditions[1].Value: it has no Conditions[1]: the list has 1 row", "`sf-mod-check find <record> --full` shows the rows", "Conditions[1].Value=1")]
    [InlineData("COBJ's Conditions[0].Value is a number here (a condition can't change from a number to a global), and \"M_Glob\" isn't one it can hold.", "Conditions[0].Value=1", "Conditions[0].Value=M_Glob")]
    [InlineData("COBJ's Conditions[0].Operator is one of == != > >= < <=, and \"=>\" isn't.", "Conditions[0].Operator=>=", "Conditions[0].Operator==>")]
    [InlineData("COBJ's Conditions[0].Or is true or false, and \"1\" isn't one it can hold.", "Conditions[0].Or=true", "Conditions[0].Or=1")]
    [InlineData("COBJ's Conditions[0].Second is a whole number, and \"x\" isn't one it can hold.", "", "Conditions[0].Second=x")]
    [InlineData("COBJ's Conditions[0].Third is a whole number, and \"1.5\" isn't one it can hold.", "", "Conditions[0].Third=1.5")]
    [InlineData("M_Thing [", "doesn't take that type", "Conditions[0].First=M_Thing")]
    [InlineData("is so already", "", "Conditions[0].First=M_Quest")]
    [InlineData("is so already", "", "Conditions[0].Value=1", "Conditions[0].Function=GetStage", "Conditions[0].RunOn=0", "Conditions[0].Operator===")]
    [InlineData("can't change Conditions[0].Reference: the condition runs on Subject, where a reference counts for nothing.", "Give --set \"Conditions[0].RunOn=Reference\" before it, in the same run.", "Conditions[0].Reference=B_Ref")]
    [InlineData("can't change Conditions[0].RunOn: a condition that runs on Reference must also say which one.", "Give --set \"Conditions[0].Reference=<placed object>\" after it, in the same run.", "Conditions[0].RunOn=Reference")]
    [InlineData("can't change Conditions[0].RunOn: a condition that runs on QuestAlias must also say which one.", "Give --set \"Conditions[0].Third=<number>\" after it, in the same run.", "Conditions[0].Third=1", "Conditions[0].RunOn=QuestAlias")]
    [InlineData("COBJ's Conditions[0].RunOn has no value \"Me\".", "Give a number or a name: Subject (0), Target (1), Reference (2)", "Conditions[0].RunOn=Me")]
    [InlineData("can't change Conditions[0].Function: GetIsID takes another kind of First than GetStage.", "Give --set \"Conditions[0].First=<value>\" after it, in the same run, or --clear \"Conditions[0].First\" for none.", "Conditions[0].First=M_Other", "Conditions[0].Function=GetIsID")]
    [InlineData("COBJ's Conditions[0].Function is a condition function, and \"StageDone\" isn't one.", "These have it in their name: GetStageDone.", "Conditions[0].Function=StageDone")]
    [InlineData("COBJ's Conditions[0].Function is a condition function, and \"58\" isn't one.", "Conditions[0].Function=GetStageDone", "Conditions[0].Function=58")]
    [InlineData("can't change Conditions[0].Function: GetEventData has parameters that edit can't set.", "", "Conditions[0].Function=GetEventData")]
    public void What_a_condition_cant_become_is_refused(string why, string fix, params string[] sets)
    {
        using var game = Pair(r => Is(Stage(r.Quest)), r => Is(Stage(r.Quest)));
        var stderr = No(game, sets);
        Assert.True(stderr.Contains(why) && stderr.Contains(fix), stderr);
    }

    /// <summary>A parameter that is a record can be none: a function that takes one doesn't always have it.</summary>
    [Fact]
    public void A_parameter_becomes_none()
    {
        static ConditionData Crime(FormKey faction) => new GetCrimeGoldConditionData { FirstParameter = { Link = { FormKey = faction } } };
        using var game = Pair(r => Is(Stage(r.Quest)), r => Is(Crime(FormKey.Null)));
        var stdout = EditListFixTests.Ok(game, "--type", "COBJ", "--where", "EditorID = M_Old", "--set", "Conditions[0].Function=GetCrimeGold", "--clear", "Conditions[0].First");
        Assert.Equal(Conditions(Input(game), "M_New"), Conditions(New(game), "M_Old"));
        File.Delete(New(game));
        stdout = EditListFixTests.Ok(game, "--type", "COBJ", "--where", "EditorID = M_Old", "--clear", "Conditions[0].First");
        Assert.Matches(@"Conditions\[0\]\.First: M?.*\[.*:Mod\.esm\] -> none", stdout);
    }

    [Theory]
    [InlineData("--clear empties a condition's First or Second, and no other part of it.", "Conditions[0].Value")]
    [InlineData("can't change Conditions[0].Second: it is no record in GetStage.", "Conditions[0].Second")]
    public void No_other_part_becomes_none(string why, string part)
    {
        using var game = Pair(r => Is(Stage(r.Quest)), r => Is(Stage(r.Quest)));
        var (code, _, stderr) = EditListFixTests.Edit(game, "--type", "COBJ", "--where", "EditorID = M_Old", "--clear", part);
        Assert.True(code == 2 && stderr.Contains(why), stderr);
    }

    [Fact]
    public void A_global_that_is_there_already_changes_nothing()
    {
        using var game = Pair(r => Global(r.Glob, Stage(r.Quest)), r => Is(Stage(r.Quest)));
        Assert.Contains("is so already", No(game, "Conditions[0].Value=M_Glob"));
    }

    /// <summary>A text can't be none, so the refusal names only the option that gives it a value.</summary>
    [Fact]
    public void A_text_must_be_given()
    {
        using var game = Pair(r => Is(Stage(r.Quest)), r => Is(Stage(r.Quest)));
        var stderr = No(game, "Conditions[0].Function=GetVMQuestVariable");
        Assert.True(stderr.Contains("takes another kind of Second") && !stderr.Contains("--clear"), stderr);
    }

    /// <summary>Mutagen writes a condition's text in Windows-1252, and would put another letter in place of one that isn't in there.</summary>
    [Theory]
    [InlineData("::Zo\u00eb_var", true)]
    [InlineData("::\u0141\u00f3d\u017a_var", false)]
    [InlineData("::\u0416_var", false)]
    public void A_text_with_letters_that_cant_be_stored_is_refused(string text, bool fits)
    {
        using var game = Pair(r => Is(Stage(r.Quest)), r => Is(Stage(r.Quest)));
        string[] sets = ["Conditions[0].Function=GetVMQuestVariable", "Conditions[0].Second=" + text];
        if (fits)
        {
            EditListFixTests.Ok(game, "--type", "COBJ", "--where", "EditorID = M_Old", "--set", sets[0], "--set", sets[1]);
            Assert.Contains(Record(New(game), "M_Old").Subrecords(), s => s.Data.AsSpan().IndexOf(System.Text.Encoding.Latin1.GetBytes(text)) >= 0);
        }
        else Assert.Contains($"\"{text}\" has letters that Windows-1252 doesn't have.", No(game, sets));
    }

    /// <summary>A parameter that is none doesn't say which kind the other one must be.</summary>
    [Fact]
    public void One_parameter_changes_its_kind_when_the_other_is_none()
    {
        using var game = Pair(r => Is(With(new IsCloserToAThanBConditionData(), d => d.FirstParameter = new FormLinkOrIndex<IPlacedSimpleGetter>(d, r.Ref))), r => Is(Stage(r.Quest)));
        Assert.Contains("] -> alias 4", EditListFixTests.Ok(game, "--type", "COBJ", "--where", "EditorID = M_Old", "--set", "Conditions[0].First=alias 4"));
    }

    /// <summary>Mutagen has another name for the first parameter of GetIsVoiceType.</summary>
    [Fact]
    public void A_voice_type_is_a_first_parameter()
    {
        using var game = Pair(_ => Is(new GetIsVoiceTypeConditionData()), r => Is(Stage(r.Quest)));
        Assert.Contains("is a QUST, and COBJ's Conditions[0].First doesn't take that type", EditListFixTests.Edit(game, "--type", "COBJ", "--where", "EditorID = M_Old", "--set", "Conditions[0].First=M_Quest").Item3);
    }

    /// <summary>A whole condition, or a list of them, belongs to the option that takes a field out.</summary>
    [Theory]
    [InlineData("Conditions")]
    [InlineData("Conditions[0]")]
    public void A_whole_condition_is_no_part(string path) => Assert.Null(SetCondition.Read(new("--clear", path, ""), "COBJ"));

    /// <summary>One bit says for both parameters whether they are records, so one of them alone can't change its kind.</summary>
    [Fact]
    public void Both_parameters_change_their_kind_together()
    {
        static ConditionData Two(Records r, uint? first, uint? second)
        {
            var data = new IsCloserToAThanBConditionData { UseAliases = first != null };
            data.FirstParameter = first is { } a ? new FormLinkOrIndex<IPlacedSimpleGetter>(data, a) : new(data, r.Ref);
            data.SecondParameter = second is { } b ? new FormLinkOrIndex<IPlacedSimpleGetter>(data, b) : new(data, r.Ref);
            return data;
        }
        using var game = Pair(r => Is(Two(r, null, null)), r => Is(Two(r, 1, 2)));
        Assert.Contains("and a condition says once for both whether they are records or numbers of aliases", No(game, "Conditions[0].First=alias 1"));
        var there = EditListFixTests.Ok(game, "--type", "COBJ", "--where", "EditorID = M_Old", "--set", "Conditions[0].First=alias 1", "--set", "conditions[0].second=alias 2");
        Assert.Equal(Conditions(Input(game), "M_New"), Conditions(New(game), "M_Old"));
        // the second option finds the kind changed already, and reports what stood there before the run
        Assert.Matches(@"Conditions\[0\]\.First: \[[0-9A-F]{6}:Base\.esm\] -> alias 1", there);
        Assert.Matches(@"Conditions\[0\]\.Second: \[[0-9A-F]{6}:Base\.esm\] -> alias 2", there);
        File.Delete(New(game));
        var back = EditListFixTests.Ok(game, "--type", "COBJ", "--where", "EditorID = M_New", "--set", "Conditions[0].Second=B_Ref", "--set", "Conditions[0].First=B_Ref");
        Assert.Contains("Conditions[0].Second: alias 2 -> ", back);
        Assert.Contains("Conditions[0].First: alias 1 -> ", back);
    }

    /// <summary>The player is a record that the game makes itself, so no plugin holds it. It goes by its name or its FormKey.</summary>
    [Theory]
    [InlineData("PlayerRef")]
    [InlineData("000014:Starfield.esm")]
    public void A_condition_runs_on_the_player(string player)
    {
        using var game = new Game();
        game.Mod("Starfield.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Mod.esm", PluginStyle.Light, b => b.Mod.ConstructibleObjects.AddNew("M_Old").Conditions.Add(Is(new IsSneakingConditionData())), ["Starfield.esm"]);
        Assert.Contains("Conditions[0].Reference: none -> PlayerRef [000014:Starfield.esm]", EditListFixTests.Ok(game, "--type", "COBJ", "--set", "Conditions[0].RunOn=Reference", "--set", $"Conditions[0].Reference={player}"));
        var data = Record(New(game), "M_Old").Subrecords().Single(s => s.Sig == "CTDA").Data;
        Assert.Equal((2u, 0x01000014u), (BitConverter.ToUInt32(data, 20), BitConverter.ToUInt32(data, 24)));
    }

    /// <summary>The game's own file as the input: its records name the player too.</summary>
    [Theory]
    [InlineData("PlayerRef")]
    [InlineData("000014:Starfield.esm")]
    public void A_condition_of_the_games_own_file_runs_on_the_player(string player)
    {
        using var game = new Game();
        game.Mod("Starfield.esm", PluginStyle.Full, b => b.Mod.ConstructibleObjects.AddNew("M_Old").Conditions.Add(Is(new IsSneakingConditionData())));
        var (code, o, e) = ExeTests.RunSplit(["edit", Path.Combine(game.Data, "Starfield.esm"), "--data", game.Data, "--as-overrides", "--out", New(game), "--type", "COBJ", "--where", "EditorID = M_Old",
            "--set", "Conditions[0].RunOn=Reference", "--set", $"Conditions[0].Reference={player}"]);
        Assert.True(code == 0, o + e);
        Assert.Contains("Conditions[0].Reference: none -> PlayerRef [000014:Starfield.esm]", o);
        var at = RawHeader.Read(New(game))!.Masters.ToList().FindIndex(m => m.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(((uint)at << 24) | 0x14, BitConverter.ToUInt32(Record(New(game), "M_Old").Subrecords().Single(s => s.Sig == "CTDA").Data, 24));
    }

    [Fact]
    public void The_player_is_no_record_without_the_game_as_a_master()
    {
        using var game = Pair(r => Is(Stage(r.Quest)), r => Is(Stage(r.Quest)));
        Assert.Contains("neither Mod.esm nor a master of it holds", No(game, "Conditions[0].RunOn=Reference", "Conditions[0].Reference=PlayerRef"));
    }

    /// <summary>With --as-overrides the new plugin gives the records other numbers, and the option names them again there.</summary>
    [Fact]
    public void A_condition_changes_in_a_plugin_of_overrides()
    {
        using var game = Pair(r => Is(Stage(r.Quest)), r => Is(Stage(r.Other)));
        EditListFixTests.Ok(game, "--type", "COBJ", "--where", "EditorID = M_Old", "--as-overrides", "--set", "Conditions[0].First=M_Other");
        var data = Record(New(game), "M_Old").Subrecords().Single(s => s.Sig == "CTDA").Data;
        Assert.Equal(PatchLinksTests.Edid(Records(Input(game)).Single(r => (r.FormId & 0xFFFFFF) == (BitConverter.ToUInt32(data, 12) & 0xFFFFFF) && r.Type == "QUST")), "M_Other");
    }

    /// <summary>`check` says what to do about a function that the game hasn't got, and that works.</summary>
    [Fact]
    public void An_unknown_function_gets_another_one()
    {
        using var game = Pair(_ => Is(new UnknownConditionData { Function = (Condition.Function)9999 }), _ => Is(new GetDeadConditionData()));
        var said = ExeTests.RunSplit(["check", Input(game), "--data", game.Data]).Stdout;
        Assert.Contains("condition function 9999 isn't one sf-mod-check knows", said);
        Assert.Contains("or give the condition another function with `sf-mod-check edit --set \"Conditions[0].Function=<function>\"`, where [0] is its row", said);
        EditListFixTests.Ok(game, "--type", "COBJ", "--where", "EditorID = M_Old", "--set", "Conditions[0].Function=GetDead");
        Assert.DoesNotContain("condition function 9999", ExeTests.RunSplit(["check", New(game), "--data", game.Data]).Stdout);
    }
}
