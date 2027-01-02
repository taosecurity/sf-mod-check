// Several plugins in one run of check and skips (0.44.0: PluginList.cs, SharedReads.cs). What a list prints for a plugin is what its own run prints,
// whatever stands before or after it. The plugins are made up so that state kept from one to the next would show: two versions of one plugin,
// two different masters of one name, a folder with its own Starfield.esm, a plugin with archives of its own, and some that can't be read.
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public sealed class ListGame : Sandbox
{
    const string Found = "{11111111-2222-3333-4444-555555555555}", Gone = "{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}", Theirs = "{01234567-89AB-CDEF-0123-456789ABCDEF}";
    public string Data => Sub(Path.Combine("game", "Data"));
    public readonly List<string> Plugins = [];
    public Dictionary<string, (int Code, string Text)> Alone = [];

    string Make(string folder, string name, Action<StarfieldMod> fill, params string[] masters) => Write(Data, Sub(folder), name, fill, masters);

    internal static string Write(string data, string dir, string name, Action<StarfieldMod> fill, params string[] masters)
    {
        var mod = Plugin.New(name, PluginStyle.Full, "test", "made up");
        fill(mod);
        using var g = new GameData(data, [dir]);
        foreach (var m in masters) g.Open(m);
        PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false, FixEffects = false });
        return Path.Combine(dir, name);
    }

    internal static void Patch(string path, params (string From, string To)[] names)
    {
        var bytes = File.ReadAllBytes(path);
        foreach (var (from, to) in names) Encoding.ASCII.GetBytes(to).CopyTo(bytes.AsSpan(bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(from))));
        File.WriteAllBytes(path, bytes);
    }

    static SoundReference Sound(string guid) => new() { Start = SoundEventsTests.Rec(guid) };
    static ScriptEntry Script(string name) => new() { Name = name };
    static void Attach(StarfieldMod m, string id, params string[] scripts)
    {
        var q = m.Quests.AddNew(id);
        q.VirtualMachineAdapter = new QuestAdapter();
        foreach (var s in scripts) q.VirtualMachineAdapter.Scripts.Add(Script(s));
    }

    static byte[] Pex(string name) => PexBytes.Build([new PObj(name, "Quest", States: [("", [])])]);
    static void Archive(string path, params (string, byte[], bool)[] files) => File.WriteAllBytes(path, TriageScriptsTests.Ba2(files));

    public ListGame()
    {
        FormKey cup = default, word = default, updated = default;
        const string game = "Starfield.esm", update = "SFBGS003.esm", other = "Other.esm";
        Make(Data, game, m =>
        {
            var c = m.MiscItems.AddNew("LG_Cup");
            (c.Weight, cup) = (1, c.FormKey);
            c.PickupSound = Sound(Theirs);   // in no bank, and no fault of a mod that names it too
            word = m.Keywords.AddNew("LG_Word").FormKey;
            Attach(m, "LG_Quest", "LG:Game");
        });
        Make(Data, update, m =>
        {
            m.MiscItems.Add(new MiscItem(cup, StarfieldRelease.Starfield) { EditorID = "LG_Cup", Weight = 2 });
            updated = m.Keywords.AddNew("LU_Word").FormKey;
        }, game);
        Archive(Path.Combine(Data, "Starfield - Main.ba2"), (@"scripts\lg\game.pex", Pex("LG:Game"), true), (@"sound\soundbanks\lg.bnk", SoundBanksTests.Bnk(140, 7), false),
            (@"sound\soundbanks\lg.json", SoundBanksTests.Manifest("LG", (Found, 7, "LG_Event")), false));
        Archive(Path.Combine(Data, "Starfield - Materials.ba2"), (AssetFiles.CdbPath, AssetFilesTests.Cdb(@"materials\lg\rock.mat"), false));

        void Uses(StarfieldMod m, string id, FormKey word)
        {
            var i = m.MiscItems.AddNew(id);
            i.Keywords = [word.ToLink<IKeywordGetter>()];
            (i.PickupSound, i.DropdownSound) = (Sound(Found), Sound(Gone));
            i.Model = new Model { File = @"meshes\lg\gone.nif" };
            foreach (var mat in new[] { "rock", "gone" }) m.TextureSets.AddNew($"{id}_{mat}").Material = $@"lg\{mat}.mat";
        }
        void Undoes(StarfieldMod m) => m.MiscItems.Add(new MiscItem(cup, StarfieldRelease.Starfield) { EditorID = "LG_Cup", Weight = 1, Value = 5 });
        void Keep(params string[] made) => Plugins.AddRange(made);

        // two versions of one plugin: each with scripts that only its own archive has, and one script that only the other's has
        foreach (var v in new[] { "v1", "v2" })
        {
            var path = Make(v, "Mod.esm", m =>
            {
                Undoes(m);
                Uses(m, "LM_Item", word);
                m.Keywords.AddNew("LG_Word");   // the game uses this name already
                Attach(m, "LM_Quest", "LM:Own_v1", "LM:Own_v2", "LG:Game");
            }, game);
            Archive(Path.Combine(Path.GetDirectoryName(path)!, "Mod - Main.ba2"), ($@"scripts\lm\own_{v}.pex", Pex($"LM:Own_{v}"), false));
            Keep(path);
        }
        // one name, two masters: only the first has the second keyword, and each has an archive of its own
        foreach (var v in new[] { "with", "without" })
        {
            FormKey theirs = default;
            Make(v, other, m =>
            {
                theirs = m.Keywords.AddNew("LO_First").FormKey;
                m.FormLists.AddNew("LO_List").Items.Add(word.ToLink<IStarfieldMajorRecordGetter>());
                if (v == "with") m.Keywords.AddNew("LO_Second");
            }, game);
            Archive(Path.Combine(Sub(v), "Other - Main.ba2"), ($@"scripts\lo\in_{v}.pex", Pex($"LO:In_{v}"), false));
            Keep(Make(v, "Needs.esm", m =>
            {
                Uses(m, "LO_Second", theirs);   // a name that only one of the two has
                var list = m.FormLists.AddNew("LN_List");
                foreach (var k in new[] { theirs, new FormKey(theirs.ModKey, theirs.ID + 2), word, updated }) list.Items.Add(k.ToLink<IStarfieldMajorRecordGetter>());
                Attach(m, "LN_Quest", "LO:In_with", "LO:In_without");
            }, game, update, other));
        }
        // a mod folder with a Starfield.esm of its own, in which the keyword isn't there
        var odd = Make(Sub("odd"), "Odd.esm", m => Uses(m, "LX_Item", word), game);
        Make("odd", game, m => m.MiscItems.AddNew("LX_Cup"));
        Keep(odd);
        Keep(Make("plain", "Plain.esm", m => Uses(m, "LP_Item", updated), game, update));
        Keep(Make("good", "Good.esm", m => m.Keywords.AddNew("GD_Word"), game));
        // each is the same as the record of its last master: a run with the masters of the other would say that neither is
        MiscItem Cup(float weight) => new(cup, StarfieldRelease.Starfield) { EditorID = "LG_Cup", Weight = weight };
        Keep(Make("same1", "Same.esm", m => { var c = Cup(1); c.PickupSound = Sound(Theirs); m.MiscItems.Add(c); }, game));
        Keep(Make("same2", "Same.esm", m => { m.MiscItems.Add(Cup(2)); m.FormLists.AddNew("LS_List").Items.Add(updated.ToLink<IStarfieldMajorRecordGetter>()); }, game, update));
        // the same plugin twice, whose headers spell the game's plugins differently, as Bethesda's own do: an open master has the spelling it was
        // asked for, and findings print it
        foreach (var lower in new[] { true, false })
        {
            var path = Make(lower ? "lower" : "upper", "Spelled.esm", m => { Undoes(m); m.FormLists.AddNew("LU_List").Items.Add(updated.ToLink<IStarfieldMajorRecordGetter>()); }, game, update);
            if (lower) Patch(path, ("Starfield.esm", "starfield.esm"), ("SFBGS003.esm", "sfbgs003.ESM"));
            Keep(path);
        }
        // the game's own file, and what can't be read: no such file, a master that isn't there, a file cut short, no plugin at all
        Keep(Path.Combine(Data, update), Path.Combine(Dir, "none", "None.esm"));
        var lost = Make("lost", "Lost.esm", m => Uses(m, "LL_Item", word), game);
        Patch(lost, ("Starfield.esm", "Starfielx.esm"));
        Keep(lost);
        var cut = Make("cut", "Cut.esm", m => { Uses(m, "LC_Item", word); Undoes(m); }, game);
        File.WriteAllBytes(cut, File.ReadAllBytes(cut)[..^9]);
        Keep(cut);
        var text = Path.Combine(Sub("text"), "Text.esm");
        File.WriteAllText(text, "no plugin");
        Keep(text);

        Parallel.ForEach(Plugins, p => { var one = Run("check", [p]); lock (Alone) Alone[p] = (one.Code, PluginListTests.NoTimes(one.Stdout)); });
    }

    public (int Code, string Stdout, string Stderr) Run(string command, IEnumerable<string> words) => ExeTests.RunSplit([command, .. words, "--data", Data]);

    public string List(params string[] lines)
    {
        var path = Path.Combine(Dir, $"list-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(path, lines);
        return path;
    }
}

public class PluginListTests(ListGame game) : IClassFixture<ListGame>
{
    internal static string NoTimes(string text) => Regex.Replace(text, @"\d+\.\d s\)", "# s)");

    /// <summary>What a list printed for each plugin, by its heading, and the last line.</summary>
    static (List<(string Plugin, string Text)> Each, string Last) Split(string stdout)
    {
        var parts = Regex.Split(NoTimes(stdout), @"(?m)^(?:PLUGIN|MOD) \d+ of \d+: (.*?)\r?\n");
        Assert.Equal("", parts[0]);
        var all = parts.Skip(1).Chunk(2).Select(p => (p[0], p[1])).ToList();
        var end = all[^1].Item2.TrimEnd().LastIndexOf('\n') + 1;
        var last = all[^1].Item2[end..].TrimEnd();
        all[^1] = (all[^1].Item1, all[^1].Item2[..end]);
        return (all, last);
    }

    void Same(IReadOnlyList<string> order)
    {
        var (code, stdout, stderr) = game.Run("check", ["--plugins-from", game.List([.. order])]);
        var (each, last) = Split(stdout);
        Assert.Equal(order, each.Select(e => e.Plugin));
        Assert.All(each, e => Assert.Equal(game.Alone[e.Plugin].Text, e.Text));
        Assert.Equal(order.Max(p => game.Alone[p].Code), code);
        var n = order.ToLookup(p => game.Alone[p].Code);
        Assert.Equal($"RESULT: CANNOT CHECK {n[2].Count()} of {order.Count} plugins: {n[0].Count()} without errors, {n[1].Count()} with errors (# s)", last);
        Assert.Equal(1, Regex.Count(stderr, "by Richard Bejtlich"));
    }

    [Fact]
    public void Each_plugin_of_a_list_gets_what_its_own_run_prints_in_any_order()
    {
        // the plugins say what they were made for
        string Of(string folder) => game.Alone.Single(a => Path.GetFileName(Path.GetDirectoryName(a.Key)) == folder).Value.Text;
        foreach (var (folder, what) in new[] { ("v1", "LM:Own_v2"), ("v2", "LM:Own_v1"), ("v1", "[undoes-official] LG_Cup"), ("v1", "which Starfield.esm already uses"), ("without", "which doesn't exist"),
                     ("without", "LO:In_with"), ("with", "which Other.esm already uses"), ("odd", "which doesn't exist"), ("same1", "(ITM)"), ("same2", "(ITM)"), ("plain", "AAAAAAAA-BBBB"), ("plain", @"gone.nif"), ("plain", @"materials\lg\gone.mat"), ("lost", "Starfielx.esm"), ("text", "not a plugin") })
            Assert.True(Of(folder).Contains(what), $"{folder} has no \"{what}\":\n{Of(folder)}");
        Assert.DoesNotContain("LO_First", Of("with"));
        Assert.Contains("sfbgs003.esm", Of("lower"));
        Assert.DoesNotContain("sfbgs003.esm", Of("upper"));
        Assert.DoesNotContain("rock.mat", Of("plain"));
        Assert.Equal([0, 1, 2], game.Alone.Values.Select(a => a.Code).Distinct().Order());

        Same(game.Plugins);
        Same([.. game.Plugins.AsEnumerable().Reverse()]);
        // the same plugin again, and those that differ in the folder alone beside one another
        Same([game.Plugins[3], game.Plugins[2], game.Plugins[3], game.Plugins[4], game.Plugins[0], game.Plugins[1], game.Plugins[0], game.Plugins[^4], game.Plugins[5], game.Plugins[8], game.Plugins[7], game.Plugins[8]]);
    }

    [Fact]
    public void A_list_file_has_one_path_on_each_line()
    {
        var (good, bad) = (game.Plugins[6], game.Plugins[3]);
        Assert.Equal("Good.esm", Path.GetFileName(good));
        var here = Path.GetRelativePath(Environment.CurrentDirectory, good);   // a path counts from the folder the command runs in
        var list = game.List("# the small ones", "", $"  {here}  ", $"\"{bad}\"", "   # no plugin");
        // the plugins on the command line come first, and one of a list file alone has its heading too
        var (each, last) = Split(game.Run("check", ["--plugins-from", list, good]).Stdout);
        Assert.Equal([good, here, bad], each.Select(e => e.Plugin));
        Assert.Equal(game.Alone[good].Text, each[1].Text);
        Assert.Equal("RESULT: FAILED, 3 plugins: 2 without errors, 1 with errors (# s)", last);
        Assert.Equal("RESULT: OK, 1 plugin: 1 without errors (# s)", Split(game.Run("check", ["--plugins-from", game.List(good)]).Stdout).Last);
        // a blank path in quote marks is a blank line, wherever it stands
        var blank = game.List("\"   \"", good, "\"\"");
        foreach (var command in new[] { "check", "skips" }) Assert.Equal([good], Split(game.Run(command, ["--plugins-from", blank]).Stdout).Each.Select(e => e.Plugin));
        // a file whose name starts as an option does, written as the refusal of --Name.esm says
        const string dashes = "--ListedMod.esm";
        File.Copy(good, dashes, true);
        try
        {
            var dotted = game.List($".{Path.DirectorySeparatorChar}{dashes}");
            foreach (var command in new[] { "check", "skips" }) Assert.Equal(0, game.Run(command, ["--plugins-from", dotted]).Code);
        }
        finally { File.Delete(dashes); }
        // UTF-8 and UTF-16 with their marks, as Windows PowerShell writes them
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            File.WriteAllText(list, $"{good}\r\nCaf\u00e9.esm\r\n", encoding);
            Assert.Equal([good, "Caf\u00e9.esm"], Split(game.Run("check", ["--plugins-from", list]).Stdout).Each.Select(e => e.Plugin));
        }
    }

    /// <summary>A damaged plugin of the game that is its own master, and two that need each other: a list ended there with a stack overflow.</summary>
    [Fact]
    public void A_loop_among_the_games_masters_ends_no_list()
    {
        using var box = new Sandbox();
        var data = box.Sub("Data");
        const string game = "Starfield.esm", left = "SFBGS007.esm", right = "SFBGS008.esm", both = "SFBGS009.esm", self = "SFBGS003.esm", one = "SFBGS00D.esm", two = "SFBGS00E.esm";
        var words = new Dictionary<string, FormKey>();
        string Make(string dir, string name, params string[] masters) => ListGame.Write(data, dir, name, m =>
        {
            words[name] = m.Keywords.AddNew($"{Path.GetFileNameWithoutExtension(name)}_Word").FormKey;
            var list = m.FormLists.AddNew($"{Path.GetFileNameWithoutExtension(name)}_List");
            foreach (var x in masters) list.Items.Add(words[x].ToLink<IStarfieldMajorRecordGetter>());
        }, masters);
        Make(data, game);
        foreach (var name in new[] { left, right }) Make(data, name, game);
        Make(data, both, game, left, right);   // both of its masters need Starfield.esm, which is no loop
        Make(data, self, game, left);
        Make(data, one, game, left);
        Make(data, two, game, one);
        string[] mods = [Make(box.Sub("self"), "Self.esm", game, self), Make(box.Sub("good"), "Good.esm", game, both), Make(box.Sub("pair"), "Pair.esm", game, two)];
        ListGame.Patch(Path.Combine(data, self), (left, self));
        ListGame.Patch(Path.Combine(data, one), (left, two));

        foreach (var command in new[] { "check", "skips" })
        {
            var alone = mods.ToDictionary(m => m, m => ExeTests.RunSplit(command, m, "--data", data));
            if (command == "check")
            {
                Assert.Contains($"master {self} lists itself as a master", alone[mods[0]].Stdout);
                Assert.Contains("list each other as masters", alone[mods[2]].Stdout);
            }
            Assert.Equal(0, alone[mods[1]].Code);
            var (code, stdout, stderr) = ExeTests.RunSplit([command, .. mods, .. mods, "--data", data]);
            Assert.True(code is >= 0 and <= 2, $"{command} ended with {code}:\n{string.Join("\n", stderr.Split('\n').Take(5))}");
            Assert.Equal(alone.Values.Max(a => a.Code), code);
            var each = Split(stdout).Each;
            Assert.Equal([.. mods, .. mods], each.Select(e => e.Plugin));
            Assert.All(each, e => Assert.Equal(NoTimes(alone[e.Plugin].Stdout), e.Text));
        }
        using var s = SharedReads.Start();
        s.Use(data, data);
        Assert.Equal([game, left, right, both], new[] { game, left, right, both, self, one, two }.Where(m => s.HasMaster(m, name => Path.Combine(data, name))));
    }

    /// <summary>skips says once for each quest that its script data can't be read: once for each mod, not once for a list.</summary>
    [Fact]
    public void A_warning_of_skips_comes_again_for_the_next_mod()
    {
        using var g = new SkipsGame();
        var q = g.Quest("SkFirst");
        q.Stage(10, new PIns[] { PIns.CallMethod("SetObjectiveDisplayed", "self", "::temp0", PV.Int(5)) });
        g.Prop("Q", "Quest", q.Record);
        g.Run(PIns.CallMethod("SetStage", "::Q_var", "::temp1", PV.Int(10)));
        g.Save();
        // two updates of the game with a partial copy of the quest; the script data of the first one can't be read
        const string first = "SFBGS003.esm", last = "SFBGS004.esm";
        foreach (var update in new[] { first, last })
            ListGame.Write(g.Data, g.Data, update, m =>
            {
                var partial = q.Record.DeepCopy();
                partial.MajorRecordFlagsRaw |= SfModCheck.Conflict.FieldCompare.PartialFormFlag;
                if (update == first) partial.VirtualMachineAdapter!.Script.Properties.Add(new ScriptIntProperty { Name = "SkNumber", Data = 1 });
                m.Quests.Add(partial);
            }, "Starfield.esm");
        ListGame.Patch(Path.Combine(g.Data, first), ("SkNumber\u0003", "SkNumber\u0063"));   // a property of type 99
        var second = Path.Combine(g.Root, "Second.esm");
        File.Copy(g.Plugin, second);
        List<string> Warnings(params string[] mods) => [.. ExeTests.RunSplit(["skips", .. mods, "--data", g.Data]).Stderr.Split('\n').Where(l => l.StartsWith("WARNING: "))];
        var one = Assert.Single(Warnings(g.Plugin));
        Assert.Contains("the rule for partial quests", one);
        Assert.Equal([one, one], Warnings(g.Plugin, second));
    }

    [Fact]
    public void What_a_list_cant_be_is_refused()
    {
        var good = game.Plugins[6];
        void Refused(string why, params string[] words)
        {
            foreach (var command in new[] { "check", "skips" }.Where(c => c == "check" || !words.Contains("--fix-plan")))
            {
                var (code, stdout, stderr) = game.Run(command, words);
                Assert.Equal(2, code);
                Assert.Matches("^RESULT: CANNOT [^\n]*\n$", stdout);
                Assert.Contains(why, stderr);
            }
        }
        Refused("names no plugin (only blank and # lines)", "--plugins-from", game.List("", "# none"));
        Refused("can't read --plugins-from ", "--plugins-from", Path.Combine(game.Dir, "gone.txt"));
        Refused("give --plugins-from once", "--plugins-from", "a", "--plugins-from", "b");
        Refused("--fix-plan writes the plan of one plugin", good, good, "--fix-plan", Path.Combine(game.Dir, "fixes.txt"));
        Refused("--fix-plan writes the plan of one plugin", "--plugins-from", game.List(good), "--fix-plan", Path.Combine(game.Dir, "fixes.txt"));
        // (after the hunt of 2027-01-01) quote marks around nothing are a blank line, and an empty name on the command line is refused
        Refused("names no plugin (only blank and # lines)", "--plugins-from", game.List("\"   \"", "\"\""));
        Refused("name is empty", "   ", good);
        // an option is no path: skips called it a missing value of --plugin, which it doesn't have
        Refused("line 3: --strict is an option, not a path.", "--plugins-from", game.List("# options", good, "  --strict"));
        Refused("line 1: --Mod.esm is an option, not a path.", "--plugins-from", game.List("\"--Mod.esm\"", good));
        // a list in another encoding would name files that aren't there
        string Bytes(byte[] bytes) { var path = game.List(); File.WriteAllBytes(path, bytes); return path; }
        Refused("isn't UTF-8 text", "--plugins-from", Bytes(Encoding.Latin1.GetBytes($"{good}\nCaf\u00e9.esm\n")));
        Refused("isn't UTF-8 text", "--plugins-from", Bytes([0xEF, 0xBB, 0xBF, .. Encoding.Latin1.GetBytes($"{good}\nCaf\u00e9.esm\n")]));
        Refused("isn't UTF-8 text", "--plugins-from", Bytes(Encoding.Unicode.GetBytes(good)));   // UTF-16 without its mark
        var list = game.List(good);
        Refused("the --plugins-from file", "--plugins-from", list, "--log", list);
        Assert.Equal(good, File.ReadAllText(list).Trim());
        Assert.Equal("a line of a recipe checks one plugin. Give each plugin a check line of its own.", CheckCli.LineProblem([good, good], out _));
    }

    [Fact]
    public void The_log_of_a_list_has_every_run()
    {
        var log = Path.Combine(game.Dir, "list-log.txt");
        game.Run("check", [game.Plugins[6], game.Plugins[5], "--log", log]);
        var text = File.ReadAllText(log);
        Assert.Equal(2, Regex.Count(text, "s  stage done: "));
        Assert.Equal(2, Regex.Count(text, "s  memory after plugin [12]: "));
    }

    [Fact]
    public void A_list_of_skips_is_each_mods_own_run_in_text_and_in_json()
    {
        using var g = new SkipsGame();
        var (q, r) = (g.Quest("SkFirst"), g.Quest("SkSecond"));
        foreach (var x in new[] { q, r })
        {
            x.Stage(10, new PIns[] { PIns.CallMethod("SetObjectiveDisplayed", "self", "::temp0", PV.Int(5)) });
            x.Stage(20, new PIns[] { PIns.CallMethod("SetObjectiveCompleted", "self", "::temp0", PV.Int(5)) });
        }
        static PIns Set(string quest, int stage) => PIns.CallMethod("SetStage", $"::{quest}_var", "::temp1", PV.Int(stage));
        g.Prop("Q", "Quest", q.Record).Prop("R", "Quest", r.Record);
        g.Run(Set("Q", 10));
        g.Save();
        // the same plugin with another script beside it, as a plugin, a folder and a zip
        var second = g.Sub("second");
        File.Copy(g.Plugin, Path.Combine(second, "MyMod.esm"));
        SkipsGame.Write(second, "MyMod:Run", "Quest", [("Q", "Quest"), ("R", "Quest")], [new PFn("OnQuestInit", Locals: GameQuest.Locals, Code: [Set("R", 20), Set("Q", 20)])]);
        var zip = Path.Combine(g.Dir, "MyMod.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(second, zip);
        string[] mods = [g.Plugin, second, Path.Combine(g.Data, "Starfield.esm"), zip, Path.Combine(g.Dir, "none.esm"), Path.Combine(second, "MyMod.esm"), g.Plugin];
        foreach (var json in new[] { false, true })
        {
            string[] more = json ? ["--data", g.Data, "--json"] : ["--data", g.Data];
            var alone = mods.Distinct().ToDictionary(m => m, m => ExeTests.RunSplit(["skips", m, .. more]));
            Assert.NotEqual(alone[g.Plugin].Stdout, alone[second].Stdout);
            foreach (var order in new[] { mods, [.. mods.Reverse()] })
            {
                var (code, stdout, _) = ExeTests.RunSplit(["skips", .. order, .. more]);
                Assert.Equal(2, code);
                if (json)
                {
                    Assert.Equal("[\n" + string.Join(",\n", order.Select(m => alone[m].Stdout.ReplaceLineEndings("\n"))) + "]\n", stdout.ReplaceLineEndings("\n"));
                    Assert.Equal(mods.Length, JsonNode.Parse(stdout)!.AsArray().Count);
                    continue;
                }
                var (each, last) = Split(stdout);
                Assert.Equal(order, each.Select(e => e.Plugin));
                Assert.All(each, e => Assert.Equal(alone[e.Plugin].Stdout, e.Text));
                Assert.Equal("RESULT: CANNOT LIST 2 of 7 mods: 5 listed (# s)", last);
            }
        }
        var log = Path.Combine(g.Dir, "skips-log.txt");
        ExeTests.RunSplit("skips", g.Plugin, second, "--data", g.Data, "--log", log);
        Assert.Equal(2, Regex.Count(File.ReadAllText(log), "kept of the game: .* 1 plugins of a load order"));
        Assert.Equal("RESULT: LISTED, 2 mods: 2 listed (# s)", Split(ExeTests.RunSplit("skips", g.Plugin, second, "--data", g.Data).Stdout).Last);
    }

    /// <summary>The exceptions file is for every plugin of the list: a line is unused only when none of them used it. That is said once, before the last
    /// RESULT line, and counts there (the review of 2027-01-02: each plugin was told to remove the lines that the others need).</summary>
    [Fact]
    public void An_exceptions_line_is_unused_only_when_no_plugin_of_the_list_used_it()
    {
        using var box = new Sandbox();
        string data = box.Sub("Data"), names = Path.Combine(box.Dir, "names.txt"), log = Path.Combine(box.Dir, "log.txt");
        string Make(string name, params string[] ids) => ListGame.Write(data, box.Sub(Path.GetFileNameWithoutExtension(name)), name, m => { foreach (var id in ids) m.Keywords.AddNew(id); });
        string one = Make("One.esm", "AB_One", "First_Word"), two = Make("Two.esm", "AB_Two"), three = Make("Three.esm", "AB_Three", "Last_Word");
        string bad = Make("Bad.esm", "Wrong_Word"), gone = Path.Combine(box.Dir, "Gone.esm");
        FormKey theirs = default;
        ListGame.Write(data, data, "Master.esm", m => theirs = m.Keywords.AddNew("AB_Word").FormKey);
        var lost = ListGame.Write(data, box.Sub("lost"), "Lost.esm", m => m.FormLists.AddNew("Lost_Word").Items.Add(theirs.ToLink<IStarfieldMajorRecordGetter>()), "Master.esm");
        File.Delete(Path.Combine(data, "Master.esm"));
        (int Code, string[] Lines) Check(string[] lines, params string[] words)
        {
            File.WriteAllLines(names, lines);
            var (code, stdout, _) = ExeTests.RunSplit(["check", .. words, "--data", data, "--no-assets", "--editorid-prefix", "AB_", "--editorid-exceptions", names]);
            return (code, NoTimes(stdout).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
        }
        static string Unused(string line, string who = "the plugins add") => $"WARNING [editorid-prefix] names.txt: {line} matches no record {who}; remove the line.";
        static string[] About(string[] lines) => [.. lines.Where(l => l.Contains("names.txt: "))];
        string[] needed = ["First_*", "Last_Word"];

        // a run of one plugin says it of each line that the plugin doesn't use, and counts it
        var alone = Check(needed, two);
        Assert.Equal([Unused("First_*", "the plugin adds"), Unused("Last_Word", "the plugin adds")], About(alone.Lines));
        Assert.StartsWith("RESULT: OK, 0 errors, 2 warnings (Two.esm", alone.Lines[^1]);

        // a line that the first plugin alone uses, or the last one alone, is needed, in any order
        foreach (var order in new string[][] { [one, two, three], [three, two, one], [one, one, three, three] })
        {
            var (code, lines) = Check(needed, order);
            Assert.Equal((0, $"RESULT: OK, {order.Length} plugins: {order.Length} without errors (# s)"), (code, lines[^1]));
            Assert.Equal([], About(lines));
            Assert.Equal(order.Length, lines.Count(l => l.StartsWith("RESULT: OK, 0 errors, 0 warnings (")));
        }

        // what none of them uses comes once, at the end
        foreach (var order in new string[][] { [one, two, three], [three, one, one] })
        {
            var (code, lines) = Check([.. needed, "Old_*"], [.. order, "--log", log]);
            Assert.Equal((0, "RESULT: OK, 3 plugins: 3 without errors; 1 warning for the whole list (# s)"), (code, lines[^1]));
            Assert.Equal([Unused("Old_*")], About(lines));
            Assert.Equal(Unused("Old_*"), lines[^2]);
            Assert.Contains("findings: 1 WARNING [editorid-prefix] for the whole list", File.ReadAllText(log));
        }
        var twice = Check(needed, two, two, "--max", "1");
        Assert.Equal([Unused("First_*"), "WARNING [editorid-prefix] ... and 1 more", "RESULT: OK, 2 plugins: 2 without errors; 2 warnings for the whole list (# s)"], twice.Lines[^3..]);
        var failed = Check(needed, bad, one);
        Assert.Equal((1, "RESULT: FAILED, 2 plugins: 1 without errors, 1 with errors; 1 warning for the whole list (# s)"), (failed.Code, failed.Lines[^1]));
        var listed = Check(needed, "--plugins-from", game.List(one));
        Assert.Equal([Unused("Last_Word", "the plugin adds"), "RESULT: OK, 1 plugin: 1 without errors; 1 warning for the whole list (# s)"], listed.Lines[^2..]);

        // a plugin that couldn't be checked (no such file, a master that isn't there) may need the line: nobody is told to remove it
        foreach (var (unread, last) in new[] { (gone, "CANNOT CHECK 1 of 2 plugins: 1 without errors"), (lost, "FAILED, 2 plugins: 1 without errors, 1 with errors") })
            foreach (var order in new string[][] { [one, unread], [unread, one] })
            {
                var (_, lines) = Check(needed, order);
                Assert.Equal(["NOTE [editorid-prefix] names.txt: 1 of its 2 lines was used by no plugin that could be checked. 1 of 2 plugins couldn't be checked and may need it, so don't remove it yet."], About(lines));
                Assert.Equal($"RESULT: {last} (# s)", lines[^1]);
            }
        Assert.Equal(["NOTE [editorid-prefix] names.txt: 2 of its 3 lines were used by no plugin that could be checked. 2 of 3 plugins couldn't be checked and may need them, so don't remove them yet."],
            About(Check([.. needed, "Old_*"], gone, one, lost).Lines));
        Assert.Equal([], About(Check(["First_*"], one, lost).Lines));
        Assert.Equal([], About(Check(needed, lost, gone).Lines));
    }

    /// <summary>The same for the answers file of skips, in the text and in --json.</summary>
    [Fact]
    public void An_answer_matched_nothing_only_when_no_mod_of_the_list_used_it()
    {
        using var g = new SkipsGame();
        var fee = g.Base.Globals.AddNew("SkFee");
        static PIns Call(string on, string fn, PV arg) => PIns.CallMethod(fn, on, "::temp1", arg);
        string[] quests = ["SkFirst", "SkSecond"];
        foreach (var (name, property) in quests.Zip(["Q", "R"]))
        {
            var q = g.Quest(name).Prop("Fee", "GlobalVariable", fee);
            q.Stage(10, Call("::Fee_var", "SetValue", PV.Flt(1)));
            g.Prop(property, "Quest", q.Record);
        }
        g.Run(Call("::Q_var", "SetStage", PV.Int(10)));
        g.Save();
        // the same plugin with a script that sets the other quest's stage
        string first = g.Plugin, second = Path.Combine(g.Sub("second"), "MyMod.esm"), gone = Path.Combine(g.Dir, "gone.esm");
        File.Copy(first, second);
        SkipsGame.Write(g.Sub("second"), "MyMod:Run", "Quest", [("Q", "Quest"), ("R", "Quest")], [new PFn("OnQuestInit", Locals: GameQuest.Locals, Code: [Call("::R_var", "SetStage", PV.Int(10))])]);
        (int Code, string Out, string Err) Skips(string[] answers, params string[] words) => ExeTests.RunSplit(["skips", .. words, "--data", g.Data, "--answers", g.Answers(answers)]);
        static string[] Lines(string stdout) => NoTimes(stdout).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        static string[] About(string stdout) => [.. Lines(stdout).Where(l => l.Contains("matched nothing") || l.StartsWith("NOTE "))];
        static string[] Without(JsonNode? one) => [.. one!["answersWithoutMatch"]!.AsArray().Select(x => $"{x!["answer"]} from {x["source"]}")];
        const string warning = "WARNING answer matched nothing: SkSecond 10 (from answers.txt line 2). Check the quest, the stages and the list's name, or remove the line.";
        string[] needed = ["SkFirst 10 paid", "SkSecond 10 paid"];

        // a run of one mod says it of the answer that the mod doesn't use
        Assert.Equal(["  " + warning], About(Skips(needed, first).Out));
        Assert.Equal(["SkSecond 10 from answers.txt line 2"], Without(JsonNode.Parse(Skips(needed, first, "--json").Out)));

        foreach (var order in new string[][] { [first, second], [second, first], [first, first, second] })
        {
            var (code, stdout, _) = Skips(needed, [.. order, "--strict"]);
            Assert.Equal((0, $"RESULT: LISTED, {order.Length} mods: {order.Length} listed (# s)"), (code, Lines(stdout)[^1]));
            Assert.Equal([], About(stdout));
            Assert.Equal(order.Length, Regex.Count(stdout, "RESULT: ALL ANSWERED "));
            var all = JsonNode.Parse(Skips(needed, [.. order, "--json"]).Out)!.AsArray();
            Assert.Equal(order.Length, all.Count);
            Assert.All(all, x => Assert.Equal([], Without(x)));
        }
        // what none of them uses comes once, at the end, and in --json in each object
        var unused = Skips([.. needed, "SkFirst 99 old"], first, second);
        Assert.Equal(["WARNING answer matched nothing: SkFirst 99 (from answers.txt line 3). Check the quest, the stages and the list's name, or remove the line."], About(unused.Out));
        Assert.Equal(About(unused.Out), Lines(unused.Out)[^2..^1]);
        Assert.Equal("RESULT: LISTED, 2 mods: 2 listed (# s)", Lines(unused.Out)[^1]);
        Assert.All(JsonNode.Parse(Skips([.. needed, "SkFirst 99 old"], first, second, "--json").Out)!.AsArray(), x => Assert.Equal(["SkFirst 99 from answers.txt line 3"], Without(x)));
        Assert.Equal([warning], About(Skips(needed, "--plugins-from", game.List(first)).Out));
        Assert.Equal([warning], About(Skips(needed, first, first).Out));

        // a mod that couldn't be read may need the answer
        foreach (var order in new string[][] { [first, gone], [gone, first] })
        {
            var (code, stdout, _) = Skips(needed, order);
            Assert.Equal(["NOTE answers.txt: 1 of its 2 answers was used by no mod that could be read. 1 of 2 mods couldn't be read and may need it, so don't remove it yet."], About(stdout));
            Assert.Equal((2, "RESULT: CANNOT LIST 1 of 2 mods: 1 listed (# s)"), (code, Lines(stdout)[^1]));
            var all = JsonNode.Parse(Skips(needed, [.. order, "--json"]).Out)!.AsArray();
            Assert.Equal("cannot run", (string?)all[Array.IndexOf(order, gone)]!["result"]);
        }
        Assert.Equal([], About(Skips(needed, gone, gone).Out));

        // a file of answers that can't be used is one mistake, found before the first mod
        foreach (var (answers, why) in new[] { (Path.Combine(g.Dir, "none.txt"), "no such file"), (g.Answers("SkFirst"), "names no stages") })
        {
            var (code, stdout, stderr) = ExeTests.RunSplit("skips", first, second, "--data", g.Data, "--answers", answers);
            Assert.Equal((2, "RESULT: CANNOT LIST (the answers file can't be used; see the message above)"), (code, stdout.TrimEnd()));
            Assert.Equal(1, Regex.Count(stderr, why));
        }
    }

    /// <summary>What a list keeps can't add up with its length: only the game's own files in the Data folder count.</summary>
    [Fact]
    public void Only_the_games_own_files_are_kept()
    {
        int reads = 0;
        int Twice(string path) { reads = 0; foreach (var _ in new[] { 1, 2 }) SharedReads.Once(path, "test", () => ++reads); return reads; }
        string main = Path.Combine(game.Data, "Starfield - Main.ba2"), own = Path.Combine(Path.GetDirectoryName(game.Plugins[0])!, "Mod - Main.ba2");
        Assert.Equal(2, Twice(main));   // no list is running
        using (var s = SharedReads.Start())
        {
            s.Use(game.Data, game.Data);
            Assert.Equal(1, Twice(main));
            Assert.Equal(1, Twice(Path.Combine(game.Data, "SFBGS003.esm")));
            Assert.Equal(2, Twice(own));
            Assert.Equal(2, Twice(game.Plugins[0]));
            Assert.Equal(2, Twice(Path.Combine(game.Dir, "odd", "Starfield.esm")));
            Assert.Equal(2, Twice(Path.Combine(game.Data, "Starfield - Gone.ba2")));
            foreach (var mod in new[] { "ListedMod.esm", "ListedMod - Main.ba2" })   // where players have their mods: beside the game's own files
            {
                var there = Path.Combine(game.Data, mod);
                File.Copy(own, there);
                try { Assert.Equal(2, Twice(there)); }
                finally { File.Delete(there); }
            }
            Assert.Throws<InvalidDataException>(() => SharedReads.Once<int>(main, "other", () => throw new InvalidDataException()));
            Assert.False(SharedReads.Has(main, "other"));

            // a master is opened once for every plugin, and a set that closes leaves it open
            IStarfieldModGetter Open(string folder)
            {
                using var set = DataFolder.MastersFor(game.Data, [Path.Combine(game.Dir, folder)], shared: true);
                return set.Open("Starfield.esm");
            }
            var shared = Open("v1");
            Assert.Same(shared, Open("plain"));
            Assert.Single(shared.MiscItems);
            Assert.NotSame(shared, Open("odd"));
            using (var set = DataFolder.MastersFor(game.Data, [Path.Combine(game.Dir, "with")], shared: true))
            {
                set.Open("Other.esm");
                Assert.Equal(["Starfield.esm", "Other.esm"], set.LoadOrder.Select(m => m.ModKey.FileName.String));
            }

            // a run that stops with an error lets everything go, and so does another Data folder
            Fatal.ResultLine(new OutOfMemoryException(), () => "");
            Assert.False(SharedReads.Has(main, "test"));
            Assert.Equal(1, Twice(main));
            s.Use(game.Dir, game.Dir);
            Assert.Equal(2, Twice(main));
        }
        Assert.Null(SharedReads.Now);
    }

    /// <summary>Each costly reading of a file of the game is made once for a list: after one plugin's check it is there for the next.</summary>
    [Fact]
    public void What_a_check_reads_of_the_game_is_kept_for_the_next_plugin()
    {
        using var s = SharedReads.Start();
        string At(string name) => Path.Combine(game.Data, name);
        void Check(string plugin) => Checker.Run(new Options { Plugin = plugin, DataDir = game.Data, MastersDirs = [Path.GetDirectoryName(plugin)!] });
        Check(game.Plugins[0]);
        Assert.Equal([], new[] { ("Starfield - Main.ba2", "names"), ("Starfield - Main.ba2", "sound banks"), ("Starfield - Main.ba2", @"sound\soundbanks\lg.bnk"),
            ("Starfield - Main.ba2", @"sound\soundbanks\lg.json"), ("Starfield - Main.ba2", "scripts"), ("Starfield - Materials.ba2", "names"),
            ("Starfield - Materials.ba2", "material IDs of " + AssetFiles.CdbPath), ("Starfield.esm", "records"), ("Starfield.esm", "EditorIDs") }
            .Where(x => !SharedReads.Has(At(x.Item1), x.Item2)));
        var kept = s.Kept;
        Assert.EndsWith(" readings, 2 masters, 1 and 1 link caches, 0 plugins of a load order", kept);   // undoes-official has a cache over the update alone
        Check(game.Plugins[1]);   // the other version, with an archive of its own
        Assert.Equal(kept, s.Kept);
        Check(game.Plugins[2]);   // with a master that isn't the game's
        Assert.Contains(", 2 masters, 1 and 1 link caches, ", s.Kept);
    }

    [Fact]
    public void A_longer_list_needs_no_more_memory()
    {
        using var s = SharedReads.Start();
        int made = 0;
        // each round has the plugins and their archives at new places and of new times, as the mods of a long list are: what is kept by either would add up
        long After(int rounds)
        {
            for (int i = 0; i < rounds; i++)
            {
                var (round, time) = (game.Sub($"round {++made}"), DateTime.UtcNow.AddDays(-made));
                foreach (var plugin in game.Plugins.Take(7))
                {
                    var from = Path.GetDirectoryName(plugin)!;
                    var to = Directory.CreateDirectory(Path.Combine(round, Path.GetFileName(from))).FullName;
                    foreach (var file in Directory.GetFiles(from))
                    {
                        File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
                        File.SetLastWriteTimeUtc(Path.Combine(to, Path.GetFileName(file)), time);
                    }
                    Checker.Run(new Options { Plugin = Path.Combine(to, Path.GetFileName(plugin)), DataDir = game.Data, MastersDirs = [to] });
                }
                Directory.Delete(round, true);
            }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return GC.GetTotalMemory(true);
        }
        After(2);
        var (kept, statics) = (s.Kept, Statics());
        var first = After(1);
        var more = After(10) - first;   // 70 more plugins
        Assert.Equal(kept, s.Kept);
        Assert.Equal(statics, Statics());
        Assert.InRange(more, long.MinValue, 50_000);   // measured: under 500 bytes
    }

    /// <summary>A run that stops (out of memory) while it finds out which records can have sounds: the next plugin of the list asks again, and isn't told
    /// that this type has none.</summary>
    [Fact]
    public void A_type_that_was_being_looked_at_when_a_run_stopped_is_looked_at_again()
    {
        var type = new StopsAtItsNamespace();
        foreach (var _ in new[] { 1, 2 }) Assert.Throws<OutOfMemoryException>(() => SoundRefs.Reaches(type));
    }

    sealed class StopsAtItsNamespace() : TypeDelegator(typeof(PluginListTests))
    {
        public override string? Namespace => throw new OutOfMemoryException();
    }

    /// <summary>How much each static collection of the program holds.</summary>
    static List<string> Statics()
    {
        static object? Of(object? value) => value is { } v && v.GetType() is { IsGenericType: true } t && t.GetGenericTypeDefinition() == typeof(Lazy<>)
            ? (bool)t.GetProperty("IsValueCreated")!.GetValue(v)! ? t.GetProperty("Value")!.GetValue(v) : null : value;
        return [.. from type in typeof(Checker).Assembly.GetTypes()
                   where !type.ContainsGenericParameters
                   from field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                   where !field.IsLiteral
                   let value = Of(field.GetValue(null))
                   where value is System.Collections.IEnumerable and not string
                   select $"{type.Name}.{field.Name}: {((System.Collections.IEnumerable)value).Cast<object?>().Count()}"];
    }
}
