// skips (0.43.0): what a mod does to the game's quests (QuestCalls.cs), which stages run because of it and the lists
// (StageReach.cs, SkipsRules.cs), and the answers file (SkipsCommand.cs). A made-up game and mod, through the built exe.
using System.Text.Json.Nodes;
using System.IO.Compression;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

/// <summary>A game folder with a made-up Starfield.esm, and a mod folder with MyMod.esm, both with loose compiled scripts.</summary>
sealed class SkipsGame : Sandbox
{
    public readonly StarfieldMod Base = BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
    public readonly StarfieldMod Mod = BuildKit.Plugin.New("MyMod.esm", PluginStyle.Full, "test", "made-up mod");
    public string Data => Sub(Path.Combine("game", "Data"));
    public string Root => Sub("my mod");   // a path with a space
    public string Plugin => Path.Combine(Root, "MyMod.esm");
    readonly List<GameQuest> quests = new();
    readonly ScriptEntry run = new() { Name = "MyMod:Run" };
    readonly List<(string Name, string Type)> props = new();
    bool written;

    public GameQuest Quest(string editorId)
    {
        var q = new GameQuest(Base.Quests.AddNew(editorId));
        quests.Add(q);
        return q;
    }

    /// <summary>A property of the mod's script, filled with a record or with a number.</summary>
    public SkipsGame Prop(string name, string type, object? fill)
    {
        props.Add((name, type));
        if (GameQuest.Filled(name, fill) is { } p) run.Properties.Add(p);
        return this;
    }

    /// <summary>The script that the mod's own one extends.</summary>
    public string Parent = "Quest";

    /// <summary>Variables of the mod's script.</summary>
    public (string Name, string Type, PV Value)[] Variables = [];

    /// <summary>The mod's one script, on its own quest.</summary>
    public void Run(params PFn[] functions)
    {
        var q = Mod.Quests.AddNew("MyMod_Quest");
        (q.VirtualMachineAdapter = new QuestAdapter()).Scripts.Add(run);
        Write(Root, "MyMod:Run", Parent, props, functions, Variables);
    }

    /// <summary>The mod's script with one function that makes these calls.</summary>
    public void Run(params PIns[] code) => Run(new PFn("OnQuestInit", Locals: GameQuest.Locals, Code: code));

    /// <summary>constants: the properties that no script can write (Auto Const).</summary>
    public static void Write(string folder, string name, string parent, IEnumerable<(string Name, string Type)> props, PFn[] functions, params string[] constants) =>
        Write(folder, name, parent, props, functions, [], constants);

    static void Write(string folder, string name, string parent, IEnumerable<(string Name, string Type)> props, PFn[] functions, (string Name, string Type, PV Value)[] variables, params string[] constants)
    {
        var path = Path.Combine([folder, "Scripts", .. name.Split(':')]) + ".pex";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, PexBytes.Build([new PObj(name, parent, Vars: [.. props.Select(p => ($"::{p.Name}_var", p.Type, PV.None)), .. variables],
            Props: props.Select(p => constants.Contains("get " + p.Name) ? new PProp(p.Name, p.Type, Get: new PFn("get", p.Type, Code: [PIns.Return(PV.Int(0))]))
                : new PProp(p.Name, p.Type, AutoVar: $"::{p.Name}_var")).ToArray(), States: [("", functions)], ConstVars: constants.Select(c => $"::{c}_var").ToArray())]));
    }

    public void Save()
    {
        if (written) return;
        written = true;
        var o = new WriteOptions { GapCheck = false, FixEffects = false };
        foreach (var q in quests) q.Save(Data);
        using (var g = new GameData(Data)) PluginWriter.Write(Base, Data, g, o);
        using (var g = new GameData(Data)) { g.Open("Starfield.esm"); PluginWriter.Write(Mod, Root, g, o); }
    }

    public (int Code, string Stdout, string Stderr) Skips(params string[] args) => Skips(Plugin, args);
    public (int Code, string Stdout, string Stderr) Skips(string input, string[] args)
    {
        Save();
        return ExeTests.RunSplit([.. new[] { "skips", input, "--data", Data }, .. args]);
    }

    public string Answers(params string[] lines)
    {
        var path = Path.Combine(Dir, "answers.txt");
        File.WriteAllLines(path, lines);
        return path;
    }
}

/// <summary>A quest of the made-up game, with a script for its stages.</summary>
sealed class GameQuest
{
    public readonly Quest Record;
    readonly string script;
    readonly ScriptEntry main;
    readonly List<(string Name, string Type)> props = new();
    readonly List<PFn> fragments = new();

    public static readonly (string, string)[] Locals = [("::temp0", "Quest"), ("::temp1", "Bool"), ("::temp2", "ObjectReference"), ("::temp3", "Int"), ("n", "Int"), ("::temp4", "Var[]")];

    public GameQuest(Quest quest)
    {
        Record = quest;
        script = $"QF_{quest.EditorID}";
        main = new() { Name = script };
        quest.VirtualMachineAdapter = new QuestAdapter { Script = main };
    }

    public static ScriptProperty? Filled(string name, object? fill)
    {
        if (fill is int n) return new ScriptIntProperty { Name = name, Data = n };
        if (fill is IMajorRecord?[] list)
        {
            var all = new ScriptObjectListProperty { Name = name };
            all.Objects.AddRange(list.Select(r => r == null ? new ScriptObjectProperty() : (ScriptObjectProperty)Filled("", r)!));
            return all;
        }
        if (fill is string text) return new ScriptStringProperty { Name = name, Data = text };
        if (fill is not (IMajorRecord or ValueTuple<IMajorRecord, short>)) return null;
        var (record, alias) = fill is (IMajorRecord r, short a) ? (r, a) : ((IMajorRecord)fill, (short)-1);
        var p = new ScriptObjectProperty { Name = name, Alias = alias };
        p.Object.SetTo(record.FormKey);
        return p;
    }

    public GameQuest Prop(string name, string type, object? fill)
    {
        props.Add((name, type));
        if (Filled(name, fill) is { } p) main.Properties.Add(p);
        return this;
    }

    /// <summary>The properties that no script can write. "get X": X has its own getter, which gives 0, and no setter.</summary>
    public readonly List<string> Constants = new();

    /// <summary>An alias with a script property Alias_Name.</summary>
    public GameQuest Alias(short id, string name, Action<QuestReferenceAlias>? change = null)
    {
        var a = new QuestReferenceAlias { ID = (uint)id, Name = name };
        change?.Invoke(a);
        (Record.Aliases ??= new()).Add(a);
        return Prop($"Alias_{name}", "ReferenceAlias", ((IMajorRecord)Record, id));
    }

    public QuestLogEntry Stage(int index, params PIns[] code) => Stage(index, 0, code);
    public QuestLogEntry Stage(int index, QuestStage.Flag flags, params PIns[] code)
    {
        var e = new QuestLogEntry();
        var s = new QuestStage { Index = (ushort)index, Flags = flags };
        s.LogEntries.Add(e);
        Record.Stages.Add(s);
        if (code.Length == 0) return e;
        fragments.Add(new PFn($"Fragment_{index}", Locals: Locals, Code: code));
        Record.VirtualMachineAdapter!.Fragments.Add(new QuestScriptFragment { Stage = (ushort)index, StageIndex = 0, ScriptName = script, FragmentName = $"Fragment_{index}" });
        return e;
    }

    public void Save(string data) => SkipsGame.Write(data, script, "Quest", props, fragments.ToArray(), [.. Constants]);
}

public class SkipsCommandTests
{
    static PIns Call(string on, string fn, params PV[] args) => PIns.CallMethod(fn, on, "::NoneVar", args);
    static PIns Set(string quest, int stage) => Call($"::{quest}_var", "SetStage", PV.Int(stage));
    static PIns IfNot(string variable, int offset) => new(0x16, [PV.Id(variable), PV.Int(offset)]);
    static PIns Go(int offset) => new(0x14, [PV.Int(offset)]);
    static PIns Lock(string alias, bool on) => Call($"::Alias_{alias}_var", "Lock", PV.Bool(on));
    /// <summary>Assert.Contains, with the whole report when it fails.</summary>
    static void Has(string part, string report) => Assert.True(report.Contains(part, StringComparison.Ordinal), $"not in the report: {part}\n{report}");
    static string Last(string s) => s.TrimEnd().Split('\n')[^1].TrimEnd('\r');

    /// <summary>One quest: 10 locks a door and starts stage 20, 30 unlocks it, 40 unlocks a safe, 100 completes the quest. The
    /// mod sets 10 and 100.</summary>
    static SkipsGame Door(out GameQuest quest)
    {
        var g = new SkipsGame();
        quest = g.Quest("SkQuest").Alias(1, "Door").Alias(2, "Safe").Prop("Fee", "GlobalVariable", g.Base.Globals.AddNew("SkFee"));
        quest.Stage(10, Lock("Door", true), Call("self", "SetStage", PV.Int(20)));
        quest.Stage(20, Call("::Fee_var", "SetValue", PV.Flt(1)));
        quest.Stage(30, Lock("Door", false));
        quest.Stage(40, Lock("Safe", false));
        quest.Stage(100).Flags = QuestLogEntry.Flag.CompleteQuest;
        g.Prop("Q", "Quest", quest.Record);
        g.Run(Set("Q", 10), Set("Q", 100));
        return g;
    }

    [Fact]
    public void Stages_that_run_because_of_the_mod_are_followed_and_what_they_leave_open_comes_first()
    {
        using var g = Door(out _);
        var (code, stdout, _) = g.Skips();
        Assert.Equal(0, code);
        Has("SkQuest [000800:Starfield.esm]: the mod sets stages 10, 100; then stage 20 runs too; 2 of 5 never run", stdout);
        Has("  WARNING SkQuest [000800:Starfield.esm] stage 10: Lock(True) on alias 1 Door: only stage 30 would undo it, and it never runs", stdout);
        Has("never-opened: what only a stage that never runs unlocks, unblocks or opens, and the factions and perks it gives the player: 1", stdout);
        Has("  WARNING SkQuest [000800:Starfield.esm] stage 40: Lock(False) on alias 2 Safe: no stage that runs does it", stdout);
        Has("stage 20: SetValue(1) on SkFee [", stdout);   // also-done
        Assert.Equal("RESULT: LISTED (6 lasting effects, 0 with an answer, 6 without; 1 quest, 0 things not read)", Last(stdout));
    }

    [Fact]
    public void An_answer_covers_its_stages_and_strict_fails_until_every_effect_has_one()
    {
        using var g = Door(out _);
        var (code, stdout, _) = g.Skips("--strict");
        Assert.Equal(1, code);
        Assert.StartsWith("RESULT: FAIL (6 lasting effects, 0 with an answer, 6 without;", Last(stdout));

        // the long lists are answered by a quest and its stages; a line of a short list only by an entry with the list's name
        (code, stdout, _) = g.Skips("--strict", "--answers", g.Answers("# why", "SkQuest 10-100 the mod opens the door itself   # a comment"));
        Assert.Equal(1, code);
        Assert.Contains("6 lasting effects, 4 with an answer, 2 without", Last(stdout));
        Has("answered: 2 lines by SkQuest 10-100: the mod opens the door itself", stdout);

        var all = new[] { "SkQuest 10-100 fine", "left-undone SkQuest 10 it stays shut", "never-opened SkQuest 40 not needed" };
        (code, stdout, _) = g.Skips("--strict", "--answers", g.Answers([.. all, "SkQuest 7 nothing there", "left-undone SkQuest 30 wrong stage"]));
        Assert.Equal(0, code);
        Assert.StartsWith("RESULT: ALL ANSWERED (6 lasting effects, 6 with an answer, 0 without;", Last(stdout));
        Has("WARNING answer matched nothing: SkQuest 7 (from answers.txt line 4)", stdout);
        Has("WARNING answer matched nothing: left-undone SkQuest 30 (from answers.txt line 5)", stdout);
    }

    [Fact]
    public void A_line_about_several_stages_stays_open_until_each_has_an_answer()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest").Alias(1, "Door");
        foreach (var n in new[] { 20, 30 }) q.Stage(n, Lock("Door", false));
        q.Stage(10);
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10));
        var half = g.Skips("--answers", g.Answers("never-opened SkQuest 20 no")).Stdout;
        Assert.Contains("0 with an answer, 1 without", half);
        Has("no stage that runs does it (stage 30 still has no answer)", half);
        Assert.DoesNotContain("matched nothing", half);
        var line = JsonNode.Parse(g.Skips("--json", "--answers", g.Answers("never-opened SkQuest 20 no")).Stdout)!["lines"]!.AsArray().Single(l => l!["list"]!.GetValue<string>() == "never-opened")!;
        Assert.Equal("[30]", line["unanswered"]!.ToJsonString());
        Assert.Contains("1 with an answer, 0 without", g.Skips("--answers", g.Answers("never-opened SkQuest 20 no", "never-opened SkQuest 30 no")).Stdout);
    }

    [Fact]
    public void The_report_names_the_mod_wherever_it_stands_among_the_options()
    {
        using var g = Door(out _);
        g.Save();
        var answers = g.Answers("SkQuest 10 fine");
        foreach (var (input, name) in new[] { (g.Plugin, "MyMod.esm"), (g.Root + Path.DirectorySeparatorChar, "my mod") })
            Assert.StartsWith($"skips: {name}: 1 script read", ExeTests.RunSplit("skips", "--answers", answers, "--data", g.Data, input).Stdout);
    }

    [Fact]
    public void An_answer_for_one_stage_matches_after_a_wider_one()
    {
        using var g = Door(out _);
        var stdout = g.Skips("--answers", g.Answers("SkQuest 10-100 the mod does it", "SkQuest 20 the fee is paid")).Stdout;
        Assert.DoesNotContain("matched nothing", stdout);
        Has("by SkQuest 10-100: the mod does it; SkQuest 20: the fee is paid", stdout);
    }

    [Theory]
    [InlineData("SkQuest", "names no stages")]
    [InlineData("SkQuest 10", "has no reason")]
    [InlineData("SkQuest ten because", "isn't a stage number or a range")]
    [InlineData("never-opened SkQuest 30-20 because", "runs backwards")]
    public void An_answer_without_stages_or_a_reason_is_refused(string line, string why)
    {
        using var g = Door(out _);
        var (code, stdout, stderr) = g.Skips("--answers", g.Answers("", line));
        Assert.Equal(2, code);
        Has($"answers.txt line 2: the answer \"{line}\" can't be used: ", stderr);
        Assert.Contains(why, stderr);
        Assert.Equal("RESULT: CANNOT LIST (the answers file can't be used; see the message above)", Last(stdout));
    }

    [Fact]
    public void A_plugin_a_folder_and_a_zip_give_the_same_report_and_json_holds_the_same_lines()
    {
        using var g = Door(out _);
        string Body(string s) => string.Join('\n', s.Split('\n').Skip(1));   // the first line names the file
        var plugin = g.Skips().Stdout;
        var zip = Path.Combine(g.Dir, "MyMod.zip");
        ZipFile.CreateFromDirectory(g.Root, zip);
        Assert.Equal(Body(plugin), Body(g.Skips(g.Root, []).Stdout));
        Assert.Equal(Body(plugin), Body(g.Skips(zip, []).Stdout));
        var json = JsonDocument.Parse(g.Skips("--json").Stdout).RootElement;
        Assert.Equal(("listed", 6), (json.GetProperty("result").GetString(), json.GetProperty("open").GetInt32()));
        var listed = json.GetProperty("lines").EnumerateArray().Where(l => l.GetProperty("counted").ValueKind == JsonValueKind.Null).ToList();
        Assert.Equal(6, listed.Count);
        Assert.All(listed, l => Assert.Contains(l.GetProperty("effect").GetString()!, plugin));
    }

    [Fact]
    public void A_function_of_another_script_that_can_set_a_stage_is_named_as_not_read()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest");
        q.Stage(10);
        q.Record.VirtualMachineAdapter!.Scripts.Add(new ScriptEntry { Name = "SkPlaceScript" });
        PFn Fn(string name, params PIns[] code) => new(name, Locals: GameQuest.Locals, Code: code);
        SkipsGame.Write(g.Data, "SkTop", "Quest", [], [Fn("Up", Set("self", 10))]);
        SkipsGame.Write(g.Data, "SkTools", "ScriptObject", [], [Fn("Go", Call("self", "CallFunction", PV.Str("Any"), PV.None)), Fn("GetGoing", Set("self", 10)), Fn("Sleep")]);
        SkipsGame.Write(g.Data, "SkPlaceScript", "SkTop", [("Talk", "Scene"), ("Next", "Quest")],
        [
            Fn("Work", Call("self", "Deep")),   // two that call each other
            Fn("Deep", Call("self", "Work"), Call("::Next_var", "Start")),
            Fn("Up", PIns.CallParent("Up", "::NoneVar")),
            Fn("Tools", PIns.CallStatic("SkTools", "Go", "::NoneVar")),
            Fn("GetReady", Call("self", "CompleteQuest")),   // one that only reads, by its name
            Fn("Play", Call("::Talk_var", "Start")),
            Fn("Light", Call("self", "Light")),
            Fn("IsReady", Call("self", "Light")),
        ]);
        g.Prop("Q", "SkPlaceScript", q.Record);
        g.Run(
            new PFn("OnQuestInit", Locals: GameQuest.Locals, Code:
            [
                Call("::Q_var", "Work"), Call("::Q_var", "Up"), Call("::Q_var", "Tools"), Call("::Q_var", "GetReady"), Call("::Q_var", "Play"), Call("::Q_var", "Light"), Call("::Q_var", "IsReady"),
                PIns.CallStatic("SkTools", "Go", "::NoneVar"), PIns.CallStatic("SkTools", "GetGoing", "::NoneVar"), PIns.CallStatic("SkTools", "Sleep", "::NoneVar"), Call("self", "Later", PV.Str("Work")), Call("self", "Later", PV.Str("Up")), Call("self", "Again"),
            ]),
            new PFn("Again", Locals: GameQuest.Locals, Code: [Call("::Q_var", "Up")]),
            new PFn("Later", Params: [("asName", "String")], Locals: GameQuest.Locals, Code: [Call("self", "CallFunction", PV.Id("asName"), PV.None)]));
        var stdout = g.Skips().Stdout;
        foreach (var fn in new[] { "SkPlaceScript.Work", "SkPlaceScript.Tools", "SkPlaceScript.GetReady", "SkTools.Go", "SkTools.GetGoing" })
            Has($"not read: {fn}, a function of a script that the mod doesn't ship: it can set a stage, and MyMod:Run.OnQuestInit calls it", stdout);
        Has("SkPlaceScript.Up, a function of a script that the mod doesn't ship: it can set a stage, and MyMod:Run.Again, MyMod:Run.OnQuestInit call it", stdout);
        Has("not read: what 3 functions of scripts that the mod doesn't ship do, which the mod calls and which set no stage themselves", stdout);
        Has("not read: CallFunction in MyMod:Run.OnQuestInit: what it runs isn't followed (\"Up\", \"Work\")", stdout);
        Has("8 things not read)", stdout);
        Has("the others, except\nthose that only read, are counted as \"set no stage themselves\": a timer or a story event that one starts, or a script\nthat can't be read, may still set one.", SkipsCommand.Usage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // in the mod's archive
    public void A_call_through_a_base_script_of_the_mod_is_no_call_into_a_script_that_it_doesnt_ship(bool packed)
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest");
        foreach (var n in new[] { 10, 20, 30 }) q.Stage(n);
        PFn Fn(string name, params PIns[] code) => new(name, Locals: GameQuest.Locals, Code: code);
        // two base scripts, and one that extends them and is on the mod's record; the names are written in other cases
        SkipsGame.Write(g.Root, "MyMod:Top", "Quest", [], [Fn("Ask"), new PFn("Go", Params: [("akQuest", "Quest"), ("aiStage", "Int")], Code: [Call("akQuest", "SetStage", PV.Id("aiStage"))])]);
        SkipsGame.Write(g.Root, "MyMod:Base", "mymod:top", [], [Fn("Work")]);
        SkipsGame.Write(g.Root, "MyMod:Skip", "MyMod:BASE", [("Q", "Quest")], [Fn("OnInit", Call("self", "Go", PV.Id("::Q_var"), PV.Int(10)))]);
        // a script of the game on a record of the mod is read, and stays the game's: another one that extends it is no script of the mod
        SkipsGame.Write(g.Data, "SkTop", "Quest", [("Q", "Quest")], [Fn("Light"), Fn("OnInit", Set("Q", 30))]);
        SkipsGame.Write(g.Data, "SkPlaceScript", "SkTop", [], []);
        var own = g.Mod.Quests.AddNew("MyMod_Skip");
        own.VirtualMachineAdapter = new QuestAdapter();
        own.VirtualMachineAdapter.Scripts.Add(new ScriptEntry { Name = "MyMod:Skip", Properties = { GameQuest.Filled("Q", q.Record)! } });
        own.VirtualMachineAdapter.Scripts.Add(new ScriptEntry { Name = "SkTop", Properties = { GameQuest.Filled("Q", q.Record)! } });
        g.Prop("Skip", "mymod:Base", own).Prop("Q", "Quest", q.Record).Prop("Place", "SkPlaceScript", q.Record);
        g.Run(Call("::Skip_var", "Work"), Call("::Skip_var", "Ask"), PIns.CallStatic("MyMod:base", "Ask", "::NoneVar"), Call("::Skip_var", "go", PV.Id("::Q_var"), PV.Int(20)), Call("::Place_var", "Light"));
        if (packed)
        {
            var folder = Path.Combine(g.Root, "Scripts");
            File.WriteAllBytes(Path.Combine(g.Root, "MyMod - Main.ba2"), TriageScriptsTests.Ba2(Directory.GetFiles(folder, "*.pex", SearchOption.AllDirectories)
                .Select(f => (Path.GetRelativePath(g.Root, f).Replace('/', '\\').ToLowerInvariant(), File.ReadAllBytes(f), false)).ToArray()));
            Directory.Delete(folder, true);
        }
        var stdout = g.Skips().Stdout;
        Has("the mod sets stages 10, 30; 1 of 3 never run", stdout);
        Assert.DoesNotContain("MyMod:Top.Go, a function of a script that the mod doesn't ship", stdout);
        Has("not read: what 1 function of scripts that the mod doesn't ship does, which the mod calls and which sets no stage itself", stdout);   // the game's
        // what the call through the base script gives isn't followed, and that is said
        Has("not read: SetStage on akQuest, given by the caller, in MyMod:Top.Go (line 7): the quest it runs on can't be told", stdout);
        Has("2 things not read)", stdout);
    }

    [Fact]
    public void A_folder_beside_the_plugin_that_windows_refuses_is_no_trouble()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest");
        q.Stage(10);
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10));
        var shut = Directory.CreateDirectory(Path.Combine(g.Root, "Shut"));
        var rule = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        void Change(Action<System.Security.AccessControl.DirectorySecurity> how) { var acl = shut.GetAccessControl(); how(acl); shut.SetAccessControl(acl); }
        Change(a => a.AddAccessRule(rule));
        try { Has("the mod sets stage 10; 0 of 1 never run", g.Skips().Stdout); }
        finally { Change(a => a.RemoveAccessRule(rule)); }
    }

    [Fact]
    public void The_stage_is_followed_through_the_mods_own_functions_and_what_cant_be_told_is_listed()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest");
        foreach (var n in new[] { 10, 20, 30, 40, 50, 60 }) q.Stage(n);
        g.Parent = "MyMod:Base";
        SkipsGame.Write(g.Root, "MyMod:Base", "Quest", [], [new PFn("Above", Params: [("akQuest", "Quest")], Code: [Call("akQuest", "SetStage", PV.Int(60))])]);
        g.Prop("Q", "Quest", q.Record).Prop("Number", "Int", 40).Prop("Empty", "Quest", null);
        g.Run(
            new PFn("OnQuestInit", Locals: GameQuest.Locals, Code:
            [
                Call("self", "Step", PV.Id("::Q_var"), PV.Int(10)),
                // a name written in the code, run on its own thread
                new PIns(0x1E, [PV.Id("::temp4"), PV.Int(2)]),
                new PIns(0x21, [PV.Id("::temp4"), PV.Int(0), PV.Id("::Q_var")]),
                new PIns(0x21, [PV.Id("::temp4"), PV.Int(1), PV.Int(20)]),
                Call("self", "CallFunctionNoWait", PV.Str("Step"), PV.Id("::temp4")),
                // a variable that two paths fill
                PIns.Assign("n", PV.Int(30)),
                IfNot("::temp1", 2),
                PIns.Assign("n", PV.Id("::Number_var")),
                Call("::Q_var", "SetStageNoWait", PV.Id("n")),
                PIns.CallStatic("Game", "GetFormFromFile", "::temp0", PV.Int(0x800), PV.Str("starfield.esm")),
                Call("::temp0", "SetStage", PV.Int(50)),
                // calls that do nothing, and a stage that the quest doesn't have
                PIns.Assign("::temp0", PV.None),
                Call("::temp0", "Stop"),
                Set("Q", -1),
                Set("Q", 65),
                Call("self", "Above", PV.Id("::Q_var")),
                Call("::Empty_var", "Start"),
                PIns.CallStatic("Utility", "RandomInt", "::temp3"),
                Call("::Q_var", "SetStage", PV.Id("::temp3")),
            ]),
            new PFn("Step", Params: [("akQuest", "Quest"), ("aiStage", "Int")], Code: [Call("akQuest", "SetStage", PV.Id("aiStage"))]),
            new PFn("Above", Params: [("akQuest", "Quest")], Code: [PIns.CallParent("Above", "::NoneVar", PV.Id("akQuest"))]));
        var stdout = g.Skips().Stdout;
        Has("the mod sets stages 10, 20, 30, 40, 50, 60; 0 of 6 never run", stdout);
        Has("not read: SetStage on SkQuest [000800:Starfield.esm], in MyMod:Run.OnQuestInit: the stage is Utility.RandomInt()", stdout);
        Has("not read: Start on property Empty, which MyMod_Quest doesn't fill, in MyMod:Run.OnQuestInit: the quest it runs on can't be told", stdout);
        Has("not read: SkQuest [000800:Starfield.esm] has no stage 65, which MyMod:Run.OnQuestInit sets", stdout);
        Has("3 things not read)", stdout);
        var json = g.Skips("--json").Stdout;
        Has("no stage (a number below 0)", json);   // the list of calls says what became of each
        Assert.Equal(("all answered", 3, 3), (JsonNode.Parse(json)!["result"]!.GetValue<string>(), JsonNode.Parse(json)!["notReadCount"]!.GetValue<int>(), JsonNode.Parse(json)!["notRead"]!.AsArray().Count));
    }

    [Fact]
    public void Start_and_stop_stages_come_from_the_record_and_a_test_of_a_stage_that_never_runs_closes_its_block()
    {
        using var g = new SkipsGame();
        var other = g.Quest("SkOther").Alias(1, "Gate");
        other.Stage(5, QuestStage.Flag.RunOnStart, Lock("Gate", true));
        other.Stage(9, Lock("Gate", false));
        other.Stage(2000, QuestStage.Flag.RunOnStop, Call("self", "SetStage", PV.Int(9)));
        var idle = g.Quest("SkIdle");   // stopping a quest that hasn't begun does nothing
        idle.Stage(7, QuestStage.Flag.RunOnStop);
        var q = g.Quest("SkQuest").Alias(1, "Door").Prop("Other", "Quest", other.Record).Prop("Idle", "Quest", idle.Record);
        q.Stage(10,
            PIns.CallMethod("GetStageDone", "self", "::temp1", PV.Int(30)),
            IfNot("::temp1", 2),
            Lock("Door", true),
            Call("::Other_var", "Start"));
        q.Stage(30, Lock("Door", false));
        q.Stage(40, Call("::Other_var", "SetStage", PV.Int(9)));
        q.Stage(50, Call("::Idle_var", "Stop"));
        g.Prop("Q", "Quest", q.Record).Prop("Other", "Quest", other.Record);
        g.Run(Set("Q", 10), Set("Q", 50), Call("::Other_var", "Stop"), Call("::Q_var", "CompleteQuest"));
        var stdout = g.Skips().Stdout;
        var idles = JsonNode.Parse(g.Skips("--json").Stdout)!["quests"]!.AsArray().Single(x => x!["quest"]!.GetValue<string>().StartsWith("SkIdle "))!;
        Assert.Equal("[]", idles["run"]!.ToJsonString());
        Has("SkOther [000800:Starfield.esm]: the mod stops it; then stages 5, 9, 2000 run too; 0 of 3 never run", stdout);
        Has("only a stage that never runs undoes: 0", stdout);   // the door is never locked, and the gate opens on stop
    }

    [Fact]
    public void A_lock_that_no_stage_undoes_counts_an_item_is_taken_back_by_its_object_and_test_stages_are_left_out()
    {
        using var g = new SkipsGame();
        var item = g.Base.MiscItems.AddNew("SkSlate");
        var q = g.Quest("SkQuest").Alias(1, "Door").Alias(2, "Slate", a => (a.CreateReferenceToObject = new CreateReferenceToObject()).Object.SetTo(item.FormKey))
            .Alias(3, "Chest").Alias(4, "Gate").Alias(5, "DebugBox").Prop("Item", "MiscObject", item);
        PIns[] player = [PIns.CallStatic("Game", "GetPlayer", "::temp2")];
        q.Stage(1, Lock("Chest", false)).Note = "Debug - open everything";
        q.Stage(10, [Lock("Door", true), .. player, Call("::temp2", "AddItem", PV.Id("::Alias_Slate_var"), PV.Int(1)), Call("self", "SetStage", PV.Int(2))]);
        q.Stage(2, Lock("Gate", false)).Note = "Quickstart";
        q.Stage(3, Lock("DebugBox", false));
        q.Stage(20, [.. player, Call("::temp2", "RemoveItem", PV.Id("::Item_var"), PV.Int(1))]);
        q.Stage(30, Lock("Gate", false));
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10), Call("::Q_var", "Stop"));
        var stdout = g.Skips().Stdout;
        Has("stage 10: Lock(True) on alias 1 Door: no stage of the quest unlocks it", stdout);
        Has("stage 10: AddItem(alias 2 Slate, 1) on Game.GetPlayer(): only stage 20 would undo it, and it never runs", stdout);
        Assert.DoesNotContain("Chest", stdout);
        Assert.DoesNotContain("DebugBox", stdout);
        Has("stage 30: Lock(False) on alias 4 Gate: no stage that runs does it, except stage 2 of SkQuest [000801:Starfield.esm], one of the game's test stages", stdout);
    }

    [Fact]
    public void Each_side_of_an_if_that_sets_other_stages_is_judged_without_the_other()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest").Alias(1, "Door");
        q.Stage(10);
        q.Stage(20, Lock("Door", false));
        q.Stage(30);
        q.Stage(100).Flags = QuestLogEntry.Flag.CompleteQuest;
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10), IfNot("::temp1", 3), Set("Q", 20), Go(2), Set("Q", 30), Set("Q", 100));
        var stdout = g.Skips().Stdout;
        Has("the mod sets stages 10, 20, 30, 100; 0 of 4 never run", stdout);
        Has("stage 20: Lock(False) on alias 1 Door: no stage that runs does it, when the mod sets stage 30 of SkQuest [000800:Starfield.esm] and not stage 20", stdout);
    }

    [Fact]
    public void Like_lists_what_the_example_does_and_the_mod_doesnt_and_what_is_done_twice_is_named()
    {
        using var g = new SkipsGame();
        var (item, coin) = (g.Base.MiscItems.AddNew("SkMedal"), g.Base.MiscItems.AddNew("SkCoin"));
        var (one, two) = (g.Base.Globals.AddNew("SkOne"), g.Base.Globals.AddNew("SkTwo"));
        PIns[] give = [PIns.CallStatic("Game", "GetPlayer", "::temp2"), Call("::temp2", "AddItem", PV.Id("::Item_var"), PV.Int(1))];
        PIns[] pay = [PIns.CallStatic("Game", "GetPlayer", "::temp2"), Call("::temp2", "AddItem", PV.Id("::Coin_var"), PV.Int(1))];
        var q = g.Quest("SkQuest").Prop("Item", "MiscObject", item).Prop("Coin", "MiscObject", coin).Prop("One", "GlobalVariable", one);
        q.Stage(10, [.. give, .. pay, Call("::One_var", "SetValue", PV.Flt(1))]);
        q.Stage(20, give);
        var skip = g.Quest("SkExample").Prop("One", "GlobalVariable", one).Prop("Two", "GlobalVariable", two);
        skip.Stage(1, Call("::One_var", "SetValue", PV.Flt(1)), Call("::Two_var", "SetValue", PV.Flt(1)));
        g.Prop("Q", "Quest", q.Record).Prop("Coin", "MiscObject", coin);
        g.Run([Set("Q", 10), Set("Q", 20), .. pay]);
        var stdout = g.Skips("--like", "SkExample").Stdout;
        Has("stage 10: AddItem(SkCoin [", stdout);
        Has("also done by MyMod:Run.OnQuestInit", stdout);
        Has("SkExample [", stdout);
        Has("like-does: what the quest of --like does and the mod doesn't", stdout);
        Has("stage 1: SetValue(1) on SkTwo [", stdout);
        Assert.DoesNotContain("stage 1: SetValue(1) on SkOne [", stdout);
        Has("stages 10, 20: AddItem(SkMedal [", stdout);
        Has("also done by another of these stages", stdout);
        var (code, _, stderr) = g.Skips("--like", "SkGone");
        Assert.Equal(2, code);
        Has("--like SkGone: no quest with that EditorID or FormKey in the game's plugins or the mod.", stderr);
    }

    [Fact]
    public void A_skipped_effect_that_another_skipped_stage_undoes_is_counted_and_scenes_are_too()
    {
        using var g = new SkipsGame();
        var fee = g.Base.Globals.AddNew("SkFee");
        var q = g.Quest("SkQuest").Prop("Fee", "GlobalVariable", fee).Alias(1, "Lamp").Prop("Talk", "Scene", null);
        q.Stage(10);
        q.Stage(20, Call("::Fee_var", "SetValue", PV.Flt(1)), Call("::Alias_Lamp_var", "TryToEnable"), Call("::Talk_var", "Start"));
        q.Stage(30, Call("::Fee_var", "SetValue", PV.Flt(0)));
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10), Call("::Q_var", "Stop"));
        var stdout = g.Skips().Stdout;
        Has("skipped: what the stages that never run would do: 1", stdout);
        Has("stage 20: TryToEnable() on alias 1 Lamp", stdout);
        Has("counted, not listed: undone by another skipped stage (2), scenes (1)", stdout);
    }

    [Fact]
    public void A_door_that_only_a_skipped_stage_opens_is_listed_as_skipped()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest").Alias(1, "Door");
        q.Stage(10);
        q.Stage(20, Call("::Alias_Door_var", "SetOpen", PV.Bool(true)));
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10), Call("::Q_var", "Stop"));
        var stdout = g.Skips().Stdout;
        Has("skipped: what the stages that never run would do: 1", stdout);
        Assert.DoesNotContain("undone by another skipped stage", stdout);
    }

    [Fact]
    public void A_call_of_the_parent_and_a_changed_array_are_listed_and_end_no_quest()
    {
        using var g = new SkipsGame();
        var place = g.Quest("SkPlace");
        place.Record.VirtualMachineAdapter!.Scripts.Add(new ScriptEntry { Name = "SkPlaceScript" });
        SkipsGame.Write(g.Data, "SkPlaceScript", "Quest", [("Rooms", "Int[]")], [new PFn("Fill", Code: [new PIns(0x21, [PV.Id("::Rooms_var"), PV.Int(0), PV.Int(1)])])]);
        var q = g.Quest("SkQuest").Prop("Codes", "Int[]", null).Prop("Place", "SkPlaceScript", place.Record);
        PIns Code(int n) => new(0x21, [PV.Id("::Codes_var"), PV.Int(0), PV.Int(n)]);
        q.Stage(10, PIns.CallParent("MissionFailed", "::NoneVar"), Code(1), Call("::Place_var", "Fill"));
        q.Stage(20, PIns.CallParent("MissionComplete", "::NoneVar"), Code(2));
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10), Call("::Q_var", "Stop"));
        var stdout = g.Skips("--like", "SkQuest").Stdout;
        Has("also-done: what the stages that run do: 3", stdout);
        Has("stage 10: Parent.MissionFailed() on this quest (the parent script's function, not followed)", stdout);
        Has("stage 10: changes the array on Codes", stdout);
        Has("stage 10: Fill() on SkPlace [000800:Starfield.esm], which does a change to Rooms", stdout);
        Has("skipped: what the stages that never run would do: 2", stdout);
        Has("stage 20: Parent.MissionComplete() on this quest", stdout);
        Has("stage 20: changes the array on Codes", stdout);
        Assert.DoesNotContain("the quest's own end", stdout);
        Assert.Contains("\"completed\": false", g.Skips("--json").Stdout);
    }

    [Fact]
    public void A_change_of_an_array_or_struct_that_is_about_a_tutorial_is_counted_with_the_tutorials()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest").Prop("TutorialData", "Int[]", null).Prop("Door", "SkQuest:State", null);
        PIns Field(string name, PV value) => new(0x27, [PV.Id("::Door_var"), PV.Id(name), value]);
        q.Stage(10);
        q.Stage(20, new PIns(0x21, [PV.Id("::TutorialData_var"), PV.Int(0), PV.Int(1)]), Field("bTutorialSeen", PV.Bool(true)), Field("Note", PV.Str("Tutorial")));
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10), Call("::Q_var", "Stop"));
        var stdout = g.Skips().Stdout;
        Has("skipped: what the stages that never run would do: 1", stdout);
        Has("stage 20: Note = ", stdout);
        Has("counted, not listed: messages and tutorials (2)", stdout);
    }

    [Fact]
    public void A_quest_that_the_mod_completes_without_starting_it_is_over()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest").Alias(1, "Lamp");
        q.Stage(5, QuestStage.Flag.RunOnStart);
        q.Stage(10, Call("::Alias_Lamp_var", "Disable"));
        g.Prop("Q", "Quest", q.Record);
        g.Run(Call("::Q_var", "CompleteQuest"));
        var stdout = g.Skips().Stdout;
        Has("SkQuest [000800:Starfield.esm]: the mod completes it; 2 of 2 never run; nothing here starts it", stdout);
        Has("skipped: what the stages that never run would do: 1", stdout);
        Has("WARNING SkQuest [000800:Starfield.esm] stage 10: Disable() on alias 1 Lamp", stdout);
    }

    [Fact]
    public void An_if_on_a_property_is_settled_only_when_no_script_can_write_it()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest").Alias(1, "Lamp").Alias(2, "Bell").Alias(3, "Horn").Alias(4, "Drum").Alias(5, "Pipe").Prop("One", "Int", 1).Prop("Loose", "Int", 0).Prop("Fixed", "Int", 0).Prop("Step", "Int", 30).Alias(6, "Gong").Prop("Zero", "Int", null);
        q.Constants.AddRange(["Fixed", "get Zero"]);
        q.Stage(10,
            IfNot("::Loose_var", 2), Call("::Alias_Lamp_var", "Disable"),
            IfNot("::Fixed_var", 2), Call("::Alias_Bell_var", "Disable"),
            new PIns(0x0A, [PV.Id("::temp1"), PV.Id("::One_var")]), IfNot("::temp1", 2), Call("::Alias_Drum_var", "Disable"),              // not
            new PIns(0x0F, [PV.Id("::temp1"), PV.Id("::One_var"), PV.Int(2)]), IfNot("::temp1", 2), Call("::Alias_Pipe_var", "Disable"),   // ==
            new PIns(0x1C, [PV.Id("Zero"), PV.Id("self"), PV.Id("::temp1")]), IfNot("::temp1", 2), Call("::Alias_Gong_var", "Disable"),
            // which stage it asks for can't be told either
            PIns.CallMethod("GetStageDone", "self", "::temp1", PV.Id("::Step_var")), IfNot("::temp1", 2), Call("::Alias_Horn_var", "Disable"));
        q.Stage(30);
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10));
        var stdout = g.Skips().Stdout;
        Has("stage 10: Disable() on alias 1 Lamp", stdout);
        foreach (var other in new[] { "3 Horn", "4 Drum", "5 Pipe" }) Has($"stage 10: Disable() on alias {other}", stdout);
        Assert.DoesNotContain("alias 2 Bell", stdout);
        Assert.DoesNotContain("alias 6 Gong", stdout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // a variable given to itself: read to an end, and named as not read
    public void A_script_variable_holds_the_value_it_starts_with_and_those_the_script_gives_it(bool itself)
    {
        using var g = new SkipsGame { Variables = [("Next", "Int", PV.Int(10)), ("Target", "Quest", PV.None), ("Loop", "Quest", PV.None)] };
        var q = g.Quest("SkQuest");
        foreach (var n in new[] { 10, 20, 30 }) q.Stage(n);
        g.Prop("Q", "Quest", q.Record);
        g.Run(PIns.Assign("Target", PV.Id("::Q_var")), Call("Target", "SetStage", PV.Id("Next")), PIns.Assign("Next", PV.Int(20)), itself ? PIns.Assign("Loop", PV.Id("Loop")) : new PIns(0, []), itself ? Call("Loop", "Start") : new PIns(0, []));
        var stdout = g.Skips().Stdout;
        Has("the mod sets stages 10, 20; 1 of 3 never run", stdout);
        Has(itself ? "1 thing not read)" : "0 things not read)", stdout);
    }

    [Fact]
    public void An_entry_of_a_list_property_is_counted_with_the_empty_ones_before_it()
    {
        using var g = new SkipsGame();
        var (first, second) = (g.Quest("SkFirst"), g.Quest("SkSecond"));
        foreach (var q in new[] { first, second }) { q.Stage(10); q.Stage(20); }
        g.Prop("All", "Quest[]", new IMajorRecord?[] { null, first.Record, second.Record });
        PIns Entry(PV n) => new(0x20, [PV.Id("::temp0"), PV.Id("::All_var"), n]);
        // one that is worked out can be any entry
        g.Run(Entry(PV.Int(1)), Call("::temp0", "SetStage", PV.Int(10)), Entry(PV.Int(0)), Call("::temp0", "Stop"), Entry(PV.Id("n")), Call("::temp0", "SetStage", PV.Int(20)));
        var stdout = g.Skips("--json").Stdout;
        Assert.Equal(["[10,20]", "[20]"], JsonNode.Parse(stdout)!["quests"]!.AsArray().Select(x => x!["set"]!.ToJsonString()));
        Has("None, on which a call does nothing", stdout);
    }

    [Fact]
    public void Calls_past_the_limit_are_named_as_not_read()
    {
        PIns Calls(string fn) => Call("self", fn);
        var pex = Pex.Read(PexBytes.Build([new PObj("MyMod:Run", "Quest", States: [("", [new PFn("OnQuestInit", Code: [Calls("SetActive"), Calls("Reset")])])])]), "Run.pex");
        QuestCallsResult Read(int records) => QuestCalls.Read(["MyMod:Run"], _ => (pex, null),
            Enumerable.Range(0, records).Select(n => new ScriptOn("MyMod:Run", new ScriptEntry { Name = "MyMod:Run" }, FormKey.Factory($"{n:X6}:MyMod.esm"), -1, null, "")).ToList(), _ => true, k => k.ToString());
        Assert.Contains($"after the first {QuestCalls.MaxOthers}: what they do doesn't count as done by the mod", Assert.Single(Read(QuestCalls.MaxOthers + 1).NotRead));
        Assert.Empty(Read(5).NotRead);
    }

    [Fact]
    public void The_player_moved_is_found_in_a_function_of_another_quest_and_in_a_scene()
    {
        using var g = new SkipsGame();
        var place = g.Quest("SkPlace");
        place.Record.VirtualMachineAdapter!.Scripts.Add(new ScriptEntry { Name = "SkPlaceScript" });
        SkipsGame.Write(g.Data, "SkPlaceScript", "Quest", [], [new PFn("Take", Locals: GameQuest.Locals, Code: [PIns.CallStatic("Game", "FadeOutGame", "::NoneVar", PV.Bool(true), PV.Bool(true))]),
            new PFn("Back", Locals: GameQuest.Locals, Code: [PIns.CallStatic("Game", "FadeOutGame", "::NoneVar", PV.Bool(false), PV.Bool(true))])]);
        var q = g.Quest("SkQuest");
        Scene Scene(string name, params ASceneAction[] actions)
        {
            var s = new Scene(g.Base) { EditorID = name };
            s.Quest.SetTo(q.Record.FormKey);
            (s.Actions ??= new()).AddRange(actions);
            q.Record.Scenes.Add(s);
            return s;
        }
        var moves = Scene("SkMoves", new MoveSceneAction { AliasID = -2 });
        var talks = Scene("SkTalks", new PlayerDialogueSceneAction());
        // the scene's own script has its quest fade the screen when the scene ends
        var fades = Scene("SkFades");
        q.Record.Scenes.Remove(fades);
        fades.Quest.SetTo(place.Record.FormKey);
        place.Record.Scenes.Add(fades);
        fades.VirtualMachineAdapter = new() { ScriptFragments = new() { Script = new() { Name = "SF_SkFades" }, OnEnd = new() { ScriptName = "SF_SkFades", FragmentName = "Fragment_End" } } };
        SkipsGame.Write(g.Data, "SF_SkFades", "Scene", [], [new PFn("Fragment_End", Locals: [("kmyQuest", "SkPlaceScript"), .. GameQuest.Locals], Code: [PIns.CallMethod("GetOwningQuest", "self", "::temp0"), new PIns(0x0E, [PV.Id("kmyQuest"), PV.Id("::temp0")]), Call("kmyQuest", "Take")])]);
        // this one's own script moves the player, in a function of its own
        var takes = Scene("SkTakes");
        var who = new ScriptEntry { Name = "SF_SkTakes", Properties = { GameQuest.Filled("Who", new Scene(FormKey.Factory("000014:Starfield.esm"), StarfieldRelease.Starfield))! } };
        takes.VirtualMachineAdapter = new() { ScriptFragments = new() { Script = who, OnBegin = new() { ScriptName = "SF_SkTakes", FragmentName = "Fragment_Begin" } } };
        SkipsGame.Write(g.Data, "SF_SkTakes", "Scene", [("Who", "ObjectReference")], [new PFn("Fragment_Begin", Locals: GameQuest.Locals, Code: [Call("self", "Go")]),
            new PFn("Go", Locals: GameQuest.Locals, Code: [Call("::Who_var", "MoveTo", PV.None)])]);
        var mute = Scene("SkMute");   // its script isn't there
        mute.VirtualMachineAdapter = new() { ScriptFragments = new() { Script = new() { Name = "SF_SkMute" }, OnBegin = new() { ScriptName = "SF_SkMute", FragmentName = "Fragment_Begin" } } };
        var starts = Scene("SkStarts", new StartSceneAction { StartScenes = { new StartScene() } });
        ((StartSceneAction)starts.Actions![0]).StartScenes[0].STSCScene.SetTo(talks.FormKey);
        q.Prop("Starts", "Scene", starts).Prop("Place", "SkPlaceScript", place.Record).Prop("Moves", "Scene", moves).Prop("Talks", "Scene", talks).Prop("Gone", "Scene", null)
            .Prop("Lost", "Scene", new Scene(FormKey.Factory("441991:Starfield.esm"), StarfieldRelease.Starfield)).Prop("Fades", "Scene", fades).Prop("Takes", "Scene", takes).Prop("Mute", "Scene", mute);
        q.Stage(10, Call("::Place_var", "Take"), Call("::Place_var", "Back"));
        q.Stage(20, Call("::Moves_var", "Start"));
        q.Stage(30, Call("::Talks_var", "Start"), Call("::Gone_var", "Start"));
        q.Stage(40, Call("::Moves_var", "Start"));
        q.Stage(50, Call("::Lost_var", "Start"));
        q.Stage(60, Call("::Fades_var", "Start"));
        q.Stage(70, Call("::Starts_var", "Start"));
        q.Stage(80, Call("::Takes_var", "Start"), Call("::Mute_var", "Start"));
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10), Set("Q", 20), Set("Q", 30), Set("Q", 50), Set("Q", 60), Set("Q", 70), Set("Q", 80), PIns.CallStatic("Game", "GetPlayer", "::temp2"), Call("::temp2", "MoveTo", PV.Id("::Q_var")));
        var (_, stdout, stderr) = g.Skips("--verbose");
        Has("RESULT: LISTED", stdout + stderr);
        Has("takes-player: what moves the player or fades the screen: 4", stdout);
        Has("stage 10: Take() on SkPlace [000800:Starfield.esm], which does FadeOutGame(True, True)", stdout);
        Has("stage 20: starts SkMoves [", stdout);
        Has("which moves the player", stdout);
        Has("talks-to-player: scenes that wait for the player, or that the record doesn't name: 4", stdout);
        Assert.DoesNotContain("more in this stage", stdout);   // fading back in takes nothing from the player
        Has("the mod moves the player too, in MyMod:Run.OnQuestInit", stdout);
        Has("stage 70: starts SkStarts [", stdout);
        Has("which starts SkTalks [", stdout);
        Has("the player chooses lines in it", stdout);
        Has("the record names no scene there", stdout);
        Has("stage 50: Start() on [441991:Starfield.esm]: the load order has no scene with this FormID, so nothing starts", stdout);
        Has("stage 60: starts SkFades [", stdout);
        Has("whose script does FadeOutGame(True, True)", stdout);
        Has("stage 80: starts SkTakes [", stdout);
        Has("not read: scene SkMute [", stdout);
        Has("SF_SkMute.Fragment_Begin: the script SF_SkMute was not found", stdout);
    }

    [Fact]
    public void Records_outside_a_finished_quest_that_ask_for_a_stage_that_never_runs_are_listed()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest");
        foreach (var n in new[] { 10, 20, 30, 40, 50, 60, 70, 80 }) q.Stage(n);
        q.Stage(100).Flags = QuestLogEntry.Flag.CompleteQuest;
        var other = g.Quest("SkOther");
        other.Stage(5);
        var scene = new Scene(g.Base) { EditorID = "SkGuards", Flags = (Scene.Flag)Misread.SceneFlag.PreventPlayerExitDialogue };
        var chat = new Scene(g.Base) { EditorID = "SkChat", Flags = (Scene.Flag)Misread.SceneFlag.PlayerDialogue };
        foreach (var s in new[] { scene, chat }) { s.Quest.SetTo(other.Record.FormKey); other.Record.Scenes.Add(s); }
        var goes = g.Quest("SkGoesOn");
        foreach (var n in new[] { 40, 50, 60 }) goes.Stage(n);
        void Topic(GameQuest owner, int lines, Scene? starts, params (int Stage, int Value)[] asks) => About(q, owner, lines, starts, asks);
        void About(GameQuest q, GameQuest owner, int lines, Scene? starts, params (int Stage, int Value)[] asks)
        {
            var t = new DialogTopic(g.Base);
            t.Quest.SetTo(owner.Record.FormKey);
            for (var i = 0; i < lines; i++)
            {
                var r = new DialogResponses(g.Base);
                if (starts != null) r.StartScene.SetTo(starts.FormKey);
                foreach (var (stage, value) in asks)
                {
                    var c = new GetStageDoneConditionData { SecondParameter = stage };
                    c.FirstParameter.Link.SetTo(q.Record.FormKey);
                    r.Conditions.Add(new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = value, Data = c });
                }
                t.Responses.Add(r);
            }
            owner.Record.DialogTopics.Add(t);
        }
        Topic(other, 1, scene, (10, 0));             // can still start the guards' scene, which the player can't leave
        Topic(other, 1, scene, (10, 0), (100, 0));   // can't: stage 100 is done
        Topic(other, 2, chat, (10, 0));              // a scene that the player can leave
        Topic(other, 1, null, (10, 0));              // a line of dialogue alone
        Topic(other, 10, null, (20, 1));             // ten lines nobody hears
        Topic(other, 12, null, (30, 1), (100, 0));   // stage 100 is done, so nobody hears these either way
        Topic(other, 9, null, (30, 1));              // nine, as at any choice
        Topic(other, 10, null, (40, 1));             // ten, and three more for a player who didn't do it: a choice
        Topic(other, 3, null, (40, 0));
        Topic(other, 4, null, (50, 1), (60, 0));     // ten in all that need stage 50: with one stage not done, or with another done
        Topic(other, 6, null, (50, 1), (70, 1));
        Topic(other, 10, null, (80, 1), (80, 0));    // nobody hears these whatever happens
        Topic(q, 12, null, (30, 1));                 // the quest's own
        About(goes, other, 10, null, (40, 1));
        About(goes, other, 10, null, (60, 1));
        g.Prop("Q", "Quest", q.Record);
        // a quest that goes on after stage 50: only the stages before that one are passed for good
        g.Prop("GoesOn", "Quest", goes.Record);
        g.Run(Call("::Q_var", "Start"), Set("Q", 100), Set("GoesOn", 50));
        var (_, stdout, stderr) = g.Skips();
        Has("still-waited-for: stages that never run and that records outside the quest ask for: 4", stdout + stderr);
        Has("stage 50: 10 records outside the quest can never be used, because the stage is never done: [", stdout);
        Has("SkGoesOn [000804:Starfield.esm] stage 40: 10 records outside the quest can never be used", stdout);
        Has("stage 10: 1 record outside the quest can still hold the player in a scene, because the stage is never done: [", stdout);
        Has("stage 20: 10 records outside the quest can never be used, because the stage is never done: [", stdout);
    }

    [Fact]
    public void A_partial_copy_of_a_scene_line_or_package_keeps_what_it_leaves_out()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest");
        foreach (var n in new[] { 10, 20 }) q.Stage(n);
        q.Stage(100).Flags = QuestLogEntry.Flag.CompleteQuest;
        var other = g.Quest("SkOther");
        ConditionFloat Done(int stage, float value)
        {
            var c = new GetStageDoneConditionData { SecondParameter = stage };
            c.FirstParameter.Link.SetTo(q.Record.FormKey);
            return new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = value, Data = c };
        }
        var scene = new Scene(g.Base) { Flags = (Scene.Flag)Misread.SceneFlag.PreventPlayerExitDialogue };
        scene.Quest.SetTo(other.Record.FormKey);
        other.Record.Scenes.Add(scene);
        var t = new DialogTopic(g.Base);
        t.Quest.SetTo(other.Record.FormKey);
        var line = new DialogResponses(g.Base) { Conditions = { Done(10, 0) } };   // starts a scene that the player can't leave
        line.StartScene.SetTo(scene.FormKey);
        t.Responses.Add(line);
        other.Record.DialogTopics.Add(t);
        var packages = Enumerable.Range(0, 10).Select(_ => g.Base.Packages.AddNew()).ToList();   // ten that need stage 20
        foreach (var p in packages) { p.OwnerQuest.SetTo(other.Record.FormKey); p.Conditions.Add(Done(20, 1)); }
        var (owned, freed) = (g.Base.Packages.AddNew(), g.Base.Packages.AddNew());   // one of the quest's own, and one that the mod's full copy frees
        foreach (var p in new[] { owned, freed }) { p.OwnerQuest.SetTo((p == owned ? q : other).Record.FormKey); p.Conditions.Add(Done(20, 1)); }
        g.Mod.Packages.Add(new Package(freed.FormKey, StarfieldRelease.Starfield));
        // the mod's partial copies hold nothing
        const int partial = 0x4000;
        var copy = g.Mod.Quests.GetOrAddAsOverride(other.Record);
        copy.Scenes.Clear();
        copy.DialogTopics.Clear();
        copy.Scenes.Add(new Scene(scene.FormKey, StarfieldRelease.Starfield) { MajorRecordFlagsRaw = partial });
        var topic = new DialogTopic(t.FormKey, StarfieldRelease.Starfield);
        topic.Quest.SetTo(other.Record.FormKey);
        topic.Responses.Add(new DialogResponses(line.FormKey, StarfieldRelease.Starfield) { MajorRecordFlagsRaw = partial });
        copy.DialogTopics.Add(topic);
        foreach (var p in packages.Append(owned)) g.Mod.Packages.Add(new Package(p.FormKey, StarfieldRelease.Starfield) { MajorRecordFlagsRaw = partial });
        g.Prop("Q", "Quest", q.Record);
        g.Run(Call("::Q_var", "Start"), Set("Q", 100));
        var stdout = g.Skips().Stdout;
        Has("stage 10: 1 record outside the quest can still hold the player in a scene", stdout);
        Has("stage 20: 10 records outside the quest can never be used", stdout);
    }

    [Fact]
    public void Nothing_is_left_undone_when_a_later_stage_or_another_quest_undoes_it_or_the_quest_goes_on()
    {
        using var g = new SkipsGame();
        var guild = g.Base.Factions.AddNew("SkGuildFaction");
        PIns Player(string fn) => Call("::temp2", fn, PV.Id("::Guild_var"));
        var get = PIns.CallStatic("Game", "GetPlayer", "::temp2");
        var other = g.Quest("SkOther").Prop("Guild", "Faction", guild);
        other.Stage(5, get, Player("RemoveFromFaction"));
        var q = g.Quest("SkQuest").Alias(1, "Door").Prop("Guild", "Faction", guild);
        q.Stage(10, Lock("Door", true), get, Player("AddToFaction"));
        q.Stage(20, Lock("Door", false));
        q.Stage(30, Lock("Door", false), get, Player("RemoveFromFaction"));
        q.Stage(100).Flags = QuestLogEntry.Flag.CompleteQuest;
        var goes = g.Quest("SkGoesOn").Alias(1, "Hatch");
        goes.Stage(10, Lock("Hatch", true));
        goes.Stage(20, Lock("Hatch", false));
        g.Prop("Q", "Quest", q.Record).Prop("Other", "Quest", other.Record).Prop("GoesOn", "Quest", goes.Record);
        g.Run(Set("Q", 10), Set("Q", 20), Set("Q", 100), Set("Other", 5), Set("GoesOn", 10));
        Has("only a stage that never runs undoes: 0", g.Skips().Stdout);
    }

    [Fact]
    public void A_stage_is_read_again_when_a_later_one_sets_the_stage_it_asks_for()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest").Alias(1, "Door");
        q.Stage(10, PIns.CallMethod("GetStageDone", "self", "::temp1", PV.Int(30)), IfNot("::temp1", 2), Lock("Door", true), Call("self", "SetStage", PV.Int(20)));
        q.Stage(20, Call("self", "SetStage", PV.Int(30)));
        q.Stage(30);
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10));
        Has("stage 10: Lock(True) on alias 1 Door", g.Skips().Stdout);
    }

    [Fact]
    public void A_script_with_its_own_code_for_a_stage_that_is_set_is_named_as_not_read()
    {
        using var g = new SkipsGame();
        SkipsGame.Write(g.Data, "SkHandler", "Quest", [], [new PFn("OnStageSet", Params: [("auiStageID", "Int"), ("auiItemID", "Int")], Code: [])]);
        SkipsGame.Write(g.Data, "SkPlain", "Quest", [], [new PFn("Other", Code: [])]);
        void Script(GameQuest to, string name) => to.Record.VirtualMachineAdapter!.Scripts.Add(new ScriptEntry { Name = name });
        var q = g.Quest("SkQuest");
        q.Stage(10);
        foreach (var name in new[] { "SkHandler", "SkPlain", "SkMissing" }) Script(q, name);
        var idle = g.Quest("SkIdle");   // no stage of it runs
        idle.Stage(10);
        Script(idle, "SkHandler");
        g.Prop("Q", "Quest", q.Record).Prop("Idle", "Quest", idle.Record);
        g.Run(Set("Q", 10), Call("::Idle_var", "Start"));
        var stdout = g.Skips().Stdout;
        Has("not read: SkQuest [000800:Starfield.esm]: what its script SkHandler does when a stage is set (OnStageSet)", stdout);
        Has("not read: SkQuest [000800:Starfield.esm]: what its script SkMissing does when a stage is set: the script SkMissing was not found", stdout);
        Has("2 things not read)", stdout);
        Assert.StartsWith("RESULT: ALL ANSWERED, BUT 2 THINGS NOT READ (0 lasting effects, ", Last(stdout));
    }

    [Fact]
    public void A_reference_is_one_by_a_property_and_by_an_alias_forced_to_it()
    {
        using var g = new SkipsGame();
        var door = new PlacedObject(FormKey.Factory("000123:Starfield.esm"), StarfieldRelease.Starfield);
        var q = g.Quest("SkQuest").Alias(1, "Door", a => a.ForcedReference.SetTo(door.FormKey)).Prop("Ref", "ObjectReference", door);
        q.Stage(10, Call("::Ref_var", "BlockActivation", PV.Bool(true)));
        q.Stage(20, Call("::Alias_Door_var", "BlockActivation", PV.Bool(false)));
        q.Stage(100).Flags = QuestLogEntry.Flag.CompleteQuest;
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10), Set("Q", 100));
        Has("only stage 20 would undo it, and it never runs", g.Skips().Stdout);
    }

    [Fact]
    public void An_actor_is_one_by_its_reference_and_by_an_alias_for_it()
    {
        using var g = new SkipsGame();
        var npc = g.Base.Npcs.AddNew("SkNpc");
        var cell = new Cell(g.Base) { EditorID = "SkCell", Flags = Cell.Flag.IsInteriorCell };
        var placed = new PlacedNpc(g.Base);
        placed.Base.SetTo(npc.FormKey);
        cell.Persistent.Add(placed);
        g.Base.Cells.Add(new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = { new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = { cell } } } });
        var q = g.Quest("SkQuest").Alias(1, "Friend", a => a.UniqueActor.SetTo(npc.FormKey)).Prop("Ref", "Actor", placed);
        q.Stage(10, Call("::Ref_var", "SetGhost", PV.Bool(true)));
        q.Stage(20, Call("::Alias_Friend_var", "SetGhost", PV.Bool(false)));
        q.Stage(100).Flags = QuestLogEntry.Flag.CompleteQuest;
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10), Set("Q", 100));
        var (_, stdout, stderr) = g.Skips();
        Has("only stage 20 would undo it, and it never runs", stdout + stderr);
    }

    [Fact]
    public void A_stage_that_a_constant_of_the_script_names_runs_and_one_worked_out_is_not_read()
    {
        using var g = new SkipsGame();
        var place = g.Quest("SkPlace");
        place.Record.VirtualMachineAdapter!.Scripts.Add(new ScriptEntry { Name = "SkPlaceScript" });
        place.Stage(60);
        place.Stage(70);
        place.Stage(80);
        place.Stage(90);
        var file = Path.Combine(g.Data, "Scripts", "SkPlaceScript.pex");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, PexBytes.Build([new PObj("SkPlaceScript", "Quest", Vars: [("CONST_EndStage", "Int", PV.Int(70)), ("NextStage", "Int", PV.Int(80)), ("::LastStage_var", "Int", PV.Int(90)), ("::Open_var", "Int", PV.Int(0))], ConstVars: ["CONST_EndStage"],
            Props: [new PProp("LastStage", "Int", AutoVar: "::LastStage_var"), new PProp("Open", "Int", AutoVar: "::Open_var")],
            States: [("", [new PFn("Finish", Locals: GameQuest.Locals, Code: [Call("self", "SetStage", PV.Id("CONST_EndStage")), Call("self", "SetStage", PV.Id("NextStage")), Call("self", "SetStage", PV.Id("::LastStage_var")),
                // another script can write the property, whatever it starts with
                IfNot("::Open_var", 2), Call("self", "SetStage", PV.Int(60))])])])]));
        var q = g.Quest("SkQuest").Prop("Place", "SkPlaceScript", place.Record);
        q.Stage(10, Call("::Place_var", "Finish"));
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10));
        var j = JsonNode.Parse(g.Skips("--json").Stdout)!;
        var ran = j["quests"]!.AsArray().Single(x => x!["quest"]!.GetValue<string>().StartsWith("SkPlace "))!;
        Assert.Equal("[60,70,90]", ran["run"]!.ToJsonString());
        Assert.Contains("SetStage(NextStage)", Assert.Single(j["notRead"]!.AsArray())!.GetValue<string>());
    }

    [Fact]
    public void A_stage_that_the_mods_own_line_of_dialogue_sets_counts_as_set_by_the_mod()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest").Alias(1, "Door");
        q.Stage(10, Lock("Door", true));
        q.Stage(20, Lock("Door", false));
        g.Prop("Q", "Quest", q.Record);
        g.Run(Call("::Q_var", "Stop"));
        var t = new DialogTopic(g.Mod);
        t.Quest.SetTo(q.Record.FormKey);
        t.Responses.Add(new DialogResponses(g.Mod) { EditorID = "MyMod_Line", SetParentQuestStage = new() { OnBegin = 10, OnEnd = -1 } });
        var copy = g.Mod.Quests.GetOrAddAsOverride(q.Record);
        copy.DialogTopics.Add(t);
        var j = JsonNode.Parse(g.Skips("--json").Stdout)!;
        var quest = Assert.Single(j["quests"]!.AsArray())!;
        Assert.Equal("[10]", quest["run"]!.ToJsonString());
        Assert.Contains("line of dialogue MyMod_Line", quest["setBy"]!["10"]!.ToJsonString());
        Assert.Contains(j["lines"]!.AsArray(), l => l!["list"]!.GetValue<string>() == "left-undone" && l["effect"]!.GetValue<string>().StartsWith("Lock("));
    }

    [Fact]
    public void A_faction_the_player_never_joins_is_listed_and_an_enemy_one_is_counted()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest").Prop("Guild", "Faction", g.Base.Factions.AddNew("SkGuildFaction")).Prop("Foes", "Faction", g.Base.Factions.AddNew("SkGuardEnemyFaction"));
        q.Stage(10);
        q.Stage(20, PIns.CallStatic("Game", "GetPlayer", "::temp2"), Call("::temp2", "AddToFaction", PV.Id("::Guild_var")), Call("::temp2", "AddToFaction", PV.Id("::Foes_var")));
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10));
        var (_, stdout, stderr) = g.Skips();
        Has("and the factions and perks it gives the player: 1", stdout + stderr);
        Has("stage 20: AddToFaction(SkGuildFaction [", stdout);
        Has("counted, not listed: factions that make the player an enemy (1)", stdout);
    }

    [Fact]
    public void What_a_stage_pays_is_a_note_that_needs_no_answer()
    {
        using var g = new SkipsGame();
        var credits = g.Base.Globals.AddNew("SkCredits");
        credits.Data = 10000;
        var suit = g.Base.MiscItems.AddNew("SkSuit");
        var q = g.Quest("SkQuest");
        var pay = new QuestStageRewardData();
        pay.BonusCredits.SetTo(credits.FormKey);
        pay.Rewards.Add(new QuestStageReward { Count = 2 });
        pay.Rewards[0].Item.SetTo(suit.FormKey);
        q.Stage(10).StageCompleteDatas.Add(new QuestStageCompleteData { RewardDatas = { pay } });
        q.Stage(20).StageCompleteDatas.Add(new QuestStageCompleteData());
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10), Set("Q", 20));
        var (code, stdout, _) = g.Skips("--strict");
        Assert.Equal(0, code);
        Has("pays-reward: what the stages that run pay, for the mod's page: 1", stdout);
        Has("NOTE SkQuest [", stdout);
        Has("stage 10: pays 10000 credits (SkCredits [", stdout);
        Has("2 x SkSuit [", stdout);
        Assert.StartsWith("RESULT: ALL ANSWERED (0 lasting effects", Last(stdout));
    }

    [Fact]
    public void Objectives_and_every_stage_played_are_asked_for()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest").Alias(1, "Door");
        q.Stage(10, Call("self", "SetObjectiveDisplayed", PV.Int(5)));
        q.Stage(20, Call("self", "SetObjectiveCompleted", PV.Int(5)));
        q.Stage(25, Call("self", "SetObjectiveCompleted", PV.Int(6)));
        q.Stage(35, Call("self", "SetObjectiveDisplayed", PV.Int(6)));
        q.Stage(30, Lock("Door", true));
        q.Stage(40, Lock("Door", false));
        q.Stage(100).Flags = QuestLogEntry.Flag.CompleteQuest;
        g.Prop("Q", "Quest", q.Record);
        g.Run(Set("Q", 10), Set("Q", 35), Set("Q", 100));
        Assert.Contains("only a stage that never runs undoes: 0", g.Skips().Stdout);
        Assert.Contains("stage 35: shows objective 6: only stage 25 would complete or hide it, and it never runs", g.Skips("--objectives").Stdout);
        Assert.Contains("stage 10: shows objective 5: only stage 20 would complete or hide it, and it never runs", g.Skips("--objectives").Stdout);
        Assert.Contains("stage 30: Lock(True) on alias 1 Door: only stage 40 would undo it, and it never runs", g.Skips("--partway").Stdout);
        // the other lists still take those stages as never run, and the first line says so
        Assert.EndsWith("on quests; left-undone also looks at what stages that never run do (--partway)", g.Skips("--partway").Stdout.Split('\n')[0].TrimEnd());
        Assert.DoesNotContain("left-undone also looks", g.Skips().Stdout);
    }

    [Fact]
    public void A_stage_that_completes_all_objectives_ends_those_shown_before_it()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkQuest");
        q.Stage(10, Call("self", "SetObjectiveDisplayed", PV.Int(5)));
        q.Stage(20, Call("self", "SetObjectiveCompleted", PV.Int(5)));
        var cut = g.Quest("SkCut");   // its stage 6 ends it, after stage 10
        cut.Stage(6, Call("self", "FailAllObjectives"), Call("self", "Stop"));
        var shut = g.Quest("SkShut");   // and its stage 5, by a flag
        shut.Stage(5, Call("self", "FailAllObjectives")).Flags = QuestLogEntry.Flag.CompleteQuest;
        foreach (var x in new[] { cut, shut })
        {
            x.Stage(10, Call("self", "SetObjectiveDisplayed", PV.Int(8)));
            x.Stage(20, Call("self", "SetObjectiveCompleted", PV.Int(8)));
        }
        q.Prop("Cut", "Quest", cut.Record).Stage(30, Call("self", "CompleteAllObjectives"), Call("::Cut_var", "Stop"));
        q.Stage(40, Call("self", "SetObjectiveDisplayed", PV.Int(7)));
        q.Stage(45, Call("::Cut_var", "CompleteAllObjectives"));   // another quest's
        q.Stage(50, Call("self", "FailAllObjectives"));
        q.Stage(100).Flags = QuestLogEntry.Flag.CompleteQuest;
        g.Prop("Q", "Quest", q.Record).Prop("Cut", "Quest", cut.Record).Prop("Shut", "Quest", shut.Record);
        g.Run(Set("Q", 10), Set("Q", 30), Set("Q", 40), Set("Q", 45), Set("Q", 100), Set("Cut", 10), Set("Cut", 6), Set("Shut", 10), Set("Shut", 5));
        var stdout = g.Skips("--objectives").Stdout;
        Assert.DoesNotContain("shows objective 8", stdout);
        Assert.DoesNotContain("shows objective 5", stdout);
        Has("stage 40: shows objective 7: only stage 50 would complete or hide it, and it never runs", stdout);
    }

    [Fact]
    public void An_objective_that_the_mod_ends_itself_isnt_open()
    {
        using var g = new SkipsGame();
        var (q, all) = (g.Quest("SkQuest"), g.Quest("SkAll"));
        foreach (var x in new[] { q, all })
        {
            x.Stage(10, Call("self", "SetObjectiveDisplayed", PV.Int(5)), Call("self", "SetObjectiveDisplayed", PV.Int(6)));
            x.Stage(20, Call("self", "SetObjectiveCompleted", PV.Int(5)), Call("self", "SetObjectiveCompleted", PV.Int(6)));
        }
        g.Prop("Q", "Quest", q.Record).Prop("All", "Quest", all.Record);
        g.Run(Set("Q", 10), Call("::Q_var", "SetObjectiveDisplayed", PV.Int(6), PV.Bool(true)), Call("::Q_var", "SetObjectiveCompleted", PV.Int(5)), Call("::Q_var", "Stop"),
            Set("All", 10), Call("::All_var", "CompleteAllObjectives"), Call("::All_var", "Stop"));
        var stdout = g.Skips("--objectives").Stdout;
        Has("only a stage that never runs undoes: 1", stdout);
        Has("SkQuest [000800:Starfield.esm] stage 10: shows objective 6: only stage 20", stdout);
    }

    [Fact]
    public void A_mod_that_isnt_one_is_refused()
    {
        using var g = Door(out _);
        g.Save();
        var (code, stdout, stderr) = ExeTests.RunSplit("skips", Path.Combine(g.Data, "Starfield.esm"), "--data", g.Data);
        Assert.Equal((2, "RESULT: CANNOT LIST (one of the game's own plugins)"), (code, Last(stdout)));
        Has("skips reads a mod; find <quest> --stage-effects all shows what a quest's stages do.", stderr);
        Assert.Contains("no mod given", ExeTests.RunSplit("skips").Stdout);
        Assert.Contains("skips reads one mod per run", ExeTests.RunSplit("skips", "A.esm", "B.esm").Stderr);
        Assert.Contains("doesn't take --plugin", ExeTests.RunSplit("skips", "A.esm", "--plugin", "B.esm").Stderr);
        Assert.Contains("no such file", g.Skips("--answers", Path.Combine(g.Dir, "gone.txt")).Stderr);
        var help = ExeTests.RunSplit("skips", "--help");
        Assert.Equal(0, help.Code);
        Assert.Contains("usage: sf-mod-check skips <mod>", help.Stdout);
        Assert.Contains("A stage that a scene or a line of dialogue of the game sets isn't counted as run; one that the", help.Stdout);
    }
}
