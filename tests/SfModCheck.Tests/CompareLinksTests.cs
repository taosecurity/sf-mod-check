// 0.38.1: links that Mutagen gives as numbers or as bytes, compared between two plugins by the record they name (HiddenCompare), and a container's
// owner, which Mutagen reads as another type in another plugin. Lib.esm holds the records, Other.esm has records with the same IDs, and a mod has both
// as masters, so Lib.esm's own numbers name Other.esm's records there.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.HiddenLinksTests;

namespace SfModCheck.Tests;

public class CompareLinksTests
{
    const uint InLib = 0x02000000, InOther = 0x01000000;   // in a mod with the masters Base, Other and Lib

    /// <summary>A record's field with one link: where it is, and the bytes.</summary>
    static readonly (string Record, string Sig, int At, Func<uint, byte[]> Data)[] Places =
    [
        ("B_Misc", "DSDL", 0, n => Id(n)), ("B_Recipe", "CTDA", 12, n => Condition(961, 0, n, 0)),
        ("B_Ref", "XSAD", 0, n => [.. Id(n), 1, 2, 3, .. new byte[10]]), ("B_Ref", "XSL1", 4, n => [.. Id(1), .. Id(n), .. Id(1), .. Id(9), .. Id(8)]),
        ("B_Ref", "XNSE", Spline(("Start", 0)).Length - 4, n => Spline(("Start", n))),
    ];
    static readonly string[] Records = ["B_Misc", "B_Recipe", "B_Ref"];

    /// <summary>Lib.esm with a misc item, a recipe and a placed object, whose links are to its own record with this ID, and Other.esm with a record of that ID.</summary>
    static Game Start(uint id, bool records = true)
    {
        var game = new Game();
        game.Mod("Other.esm", PluginStyle.Full, b => Target(b, id));
        if (!records) return game;
        game.Mod("Lib.esm", PluginStyle.Full, b =>
        {
            Target(b, id);
            Recipe(b);
            var item = b.Mod.MiscItems.AddNew("B_Misc");
            var cell = new Cell(b.Mod) { EditorID = "L_Cell", Flags = Cell.Flag.IsInteriorCell };
            cell.Temporary.Add(new PlacedObject(b.Mod) { EditorID = "B_Ref", Base = item.ToLink<IPlaceableObjectGetter>(), Scale = 1 });
            b.Mod.Cells.Add(new CellBlock { SubBlocks = new ExtendedList<CellSubBlock> { new CellSubBlock { Cells = new ExtendedList<Cell> { cell } } } });
        }, null, At(own => own | id));
        return game;
    }

    static void Recipe(PatchLinksTests.Builder b)
    {
        var recipe = b.Mod.ConstructibleObjects.AddNew("B_Recipe");
        recipe.Description = "Words";
        recipe.Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() });
    }

    static void Target(PatchLinksTests.Builder b, uint id) => b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = b.Mod.ModKey.Name + "_Target" });
    static (string, string, Func<uint, byte[]>)[] At(Func<uint, uint> link) => [.. Places.Select(p => (p.Record, p.Sig, (Func<uint, byte[]>)(own => p.Data(link(own)))))];

    /// <summary>A mod with copies of Lib.esm's records. (Its one own keyword shows how it numbers its own.)</summary>
    static string Copy(Game game, string name, string[] masters, (string, string, Func<uint, byte[]>)[] bytes, Action<PatchLinksTests.Builder> change)
    {
        using var data = new GameData(game.Data);
        data.Open("Base.esm");
        var lib = data.Open("Lib.esm");
        game.Mod(name, PluginStyle.Full, b => { b.Fill(1); change(new(b.Mod, lib)); }, masters, bytes);
        return Path.Combine(game.Data, name);
    }

    /// <summary>Mod.esm has the three records with links to this number.</summary>
    static string Mod(Game game, uint link, Action<MiscItem, ConstructibleObject, PlacedObject>? change = null) => Copy(game, "Mod.esm", ["Other.esm", "Lib.esm"], At(_ => link), b =>
    {
        var (item, recipe, placed) = (b.Top<MiscItem>("B_Misc"), b.Top<ConstructibleObject>("B_Recipe"), b.Ref());
        change?.Invoke(item, recipe, placed);
    });

    /// <summary>Last.esm doesn't know Mod.esm, has Lib.esm's links, and changes another field of each record.</summary>
    static void Last(Game game, uint id) => Copy(game, "Last.esm", ["Lib.esm"], At(_ => 0x01000000 | id), b =>
    {
        b.Top<MiscItem>("B_Misc").Weight = 9; b.Top<ConstructibleObject>("B_Recipe").AmountProduced = 7; b.Ref().Position = new P3Float(1, 2, 3);
    });

    static readonly string[] Order = ["Base.esm", "Lib.esm", "Other.esm", "Mod.esm", "Last.esm"];

    /// <summary>conflict's lost changes, as "B_Misc Destructible" and so on.</summary>
    static List<string> Lost(Game game, params string[] active)
    {
        var (txt, dir) = (Path.Combine(game.Dir, "Plugins.txt"), Path.Combine(game.Dir, "conflict"));
        File.WriteAllLines(txt, active.Select(a => "*" + a));
        var (code, stdout, stderr) = ExeTests.RunSplit("conflict", "--data", game.Data, "--plugins", txt, "--out", dir, "--no-assets", "--quiet");
        Assert.True(code == 0, stdout + stderr);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "conflicts.json")));
        return [.. json.RootElement.GetProperty("lost").EnumerateArray().Where(l => l.GetProperty("Loser").GetString() == "Mod.esm")
            .SelectMany(l => l.GetProperty("Fields").EnumerateArray().Select(f => $"{l.GetProperty("EditorID").GetString()} {f.GetProperty("Field").GetString()}")).Order(StringComparer.Ordinal)];
    }

    static string Find(Game game, string record, params string[] active)
    {
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, active.Select(a => "*" + a));
        var (code, stdout, stderr) = ExeTests.RunSplit("find", record, "--versions", "--data", game.Data, "--plugins", txt);
        Assert.True(code == 0, stdout + stderr);
        var lines = stdout.Replace("\r", "").Split('\n').SkipWhile(l => !l.Contains(". Mod.esm")).ToList();
        return string.Join('\n', lines.Take(1).Concat(lines.Skip(1).TakeWhile(l => l.StartsWith("         "))));
    }

    /// <summary>The records of Mod.esm that check calls identical to the master version.</summary>
    static List<string> Identical(Game game, string mod) => [.. Checker.Run(new Options { Plugin = mod, DataDir = game.Data, DataIsOwnFolder = true, MastersDirs = [game.Data], NoAssets = true })
        .Findings.Where(f => f.Check == "itm" && f.Severity == "WARNING").Select(f => f.Text.Split(' ')[0]).Order(StringComparer.Ordinal)];

    /// <summary>The records of Mod.esm that are left after clean.</summary>
    static List<string> Cleaned(Game game, string mod)
    {
        var (o, e, folder) = (new StringWriter(), new StringWriter(), Path.Combine(game.Dir, "cleaned"));
        var code = CleanCommand.Run([mod, "--out", folder, "--data", game.Data], "9.9.9", "byline", o, e);
        Assert.True(code == 0, $"{o}{e}");
        Assert.DoesNotContain("read in part", o.ToString());
        var cleaned = Path.Combine(folder, "Mod.esm");
        return [.. RawPlugin.Read(File.Exists(cleaned) ? cleaned : mod).Records().Select(PatchLinksTests.Edid).Where(r => r != "Mod_K0").Order(StringComparer.Ordinal)];
    }

    [Theory, InlineData(0x2F), InlineData(0x82F)]
    public void The_same_number_of_another_record_is_a_change(uint id)
    {
        using var game = Start(id);
        var mod = Mod(game, InOther | id);
        Last(game, id);
        Assert.Empty(Identical(game, mod));
        Assert.Equal(["B_Misc", "B_Recipe", "B_Ref"], Cleaned(game, mod).Where(Records.Contains));
        Assert.Equal(["B_Misc Destructible", "B_Recipe Conditions", "B_Ref ShipArrival", "B_Ref SnapLinks", "B_Ref XNSE"], Lost(game, Order));
        foreach (var record in Records)
        {
            var text = Find(game, record, Order);
            Assert.Contains($"{id:X6}:Lib.esm", text);
            Assert.Contains($"{id:X6}:Other.esm", text);
            Assert.DoesNotContain("identical", text);
        }
        var (code, stdout, stderr) = game.Patch(Order);
        Assert.True(code == 0, stdout + stderr + game.Report);
        foreach (var (record, sig, at, _) in Places) Assert.Equal($"{sig} Other.esm {id:X6}", $"{sig} {game.Link(record, sig, at)}");
    }

    [Theory, InlineData(0x2F), InlineData(0x82F)]
    public void The_same_record_under_another_number_is_no_change(uint id)
    {
        using var game = Start(id);
        var mod = Mod(game, InLib | id);
        Last(game, id);
        Assert.Equal(Records, Identical(game, mod));
        Assert.DoesNotContain(Cleaned(game, mod), Records.Contains);
        Assert.Empty(Lost(game, Order));
        foreach (var record in Records) Assert.Contains("built on Lib.esm, no changes (an identical copy)", Find(game, record, Order));
        var (code, stdout, stderr) = game.Patch(Order);
        Assert.True(code == 0 && stdout.Contains("nothing to patch"), stdout + stderr);
    }

    /// <summary>Two mods with another order of masters change one placed object each in their own way, and neither its snap links. Before, the links counted as
    /// changed by both, and the patch couldn't renumber them.</summary>
    [Theory, InlineData(0x2F), InlineData(0x82F)]
    public void A_patch_takes_the_real_change_when_only_the_numbers_of_the_links_differ(uint id)
    {
        using var game = Start(id);
        Mod(game, InLib | id, (item, recipe, placed) => { item.Value = 77; recipe.Description = "Other words"; placed.Scale = 2; });
        var (sum, summary, error) = ExeTests.RunSplit("summary", Path.Combine(game.Data, "Mod.esm"), "--data", game.Data);
        Assert.True(sum == 0 && summary.Contains("3 fields changed in 3 overrides"), summary + error);
        Last(game, id);
        Assert.Equal(["B_Misc Value", "B_Recipe Description", "B_Ref Scale"], Lost(game, Order));
        var (code, stdout, stderr) = game.Patch(Order);
        Assert.True(code == 0 && stdout.Contains(" 0 records not built"), stdout + stderr + game.Report);
        Assert.Contains("3 fields forwarded", stdout);
        Assert.Contains("0 choices kept", stdout);
        foreach (var (record, sig, at, _) in Places) Assert.Equal($"{sig} Lib.esm {id:X6}", $"{sig} {game.Link(record, sig, at)}");
    }

    /// <summary>A third parameter that is a link has no name in Mutagen, and an undocumented difference is one that conflict calls harmless and patch leaves out.</summary>
    [Fact]
    public void A_link_in_a_member_without_a_name_counts_as_a_real_change()
    {
        using var game = Start(0x82F, records: false);
        (string, string, Func<uint, byte[]>)[] Third(uint link) => [("B_Recipe", "CTDA", _ => Condition(46, 0, 0, 0, 4, link))];
        game.Mod("Lib.esm", PluginStyle.Full, b => { Target(b, 0x82F); Recipe(b); }, null, Third(0x0100082F));
        Copy(game, "Mod.esm", ["Other.esm", "Lib.esm"], Third(InOther | 0x82F), b => b.Top<ConstructibleObject>("B_Recipe"));
        Copy(game, "Last.esm", ["Lib.esm"], Third(0x0100082F), b => b.Top<ConstructibleObject>("B_Recipe").AmountProduced = 7);
        Assert.Equal(["B_Recipe Conditions"], Lost(game, Order));
        Assert.Contains("0 benign", ExeTests.RunSplit("conflict", "--data", game.Data, "--plugins", Path.Combine(game.Dir, "Plugins.txt"), "--out", Path.Combine(game.Dir, "again"), "--no-assets").Stdout);
        var (code, stdout, stderr) = game.Patch(Order);
        Assert.True(code == 0, stdout + stderr + game.Report);
        Assert.Equal("Other.esm 00082F", game.Link("B_Recipe", "CTDA", 28));
    }

    /// <summary>A condition's parameter that Mutagen does read as a link also gives the stored number, which check compared.</summary>
    [Fact]
    public void An_unchanged_condition_is_identical_under_another_order_of_masters()
    {
        using var game = Start(0x82F, records: false);
        (string, string, Func<uint, byte[]>)[] Global(uint link) => [("B_Recipe", "CTDA", _ => Condition(74, 0, link, 0))];
        game.Mod("Lib.esm", PluginStyle.Full, b => { b.Mod.Globals.Add(new Global(new FormKey(b.Mod.ModKey, 0x82F), StarfieldRelease.Starfield) { EditorID = "L_Global", Data = 1 }); Recipe(b); }, null, Global(0x0100082F));
        string Made(uint link) => Copy(game, "Mod.esm", ["Other.esm", "Lib.esm"], Global(link), b => b.Top<ConstructibleObject>("B_Recipe"));
        var mod = Made(InLib | 0x82F);
        Assert.Equal(["B_Recipe"], Identical(game, mod));
        Assert.Empty(Cleaned(game, mod));
        Directory.Delete(Path.Combine(game.Dir, "cleaned"), true);
        Made(InOther | 0x82F);
        Assert.Empty(Identical(game, mod));
        Assert.Equal(["B_Recipe"], Cleaned(game, mod));
    }

    /// <summary>A field Mutagen keeps as bytes, and that only LinkPlaces knows. `clean` took the copy out, because the link is to a record below 000800.</summary>
    [Fact]
    public void Clean_keeps_a_copy_whose_link_in_plain_bytes_names_another_record()
    {
        using var game = new Game();
        foreach (var name in new[] { "Lib.esm", "Other.esm" })
            game.Mod(name, PluginStyle.Full, b => { Target(b, 0x2F); if (name == "Lib.esm") b.Mod.Npcs.AddNew("L_Npc"); }, null, name == "Lib.esm" ? [("L_Npc", "ONA2", own => Id(own | 0x2F))] : []);
        var mod = Copy(game, "Mod.esm", ["Other.esm", "Lib.esm"], [("L_Npc", "ONA2", _ => Id(InOther | 0x2F))], b => b.Top<Npc>("L_Npc"));
        Assert.Empty(Identical(game, mod));
        Assert.Equal(["L_Npc"], Cleaned(game, mod));
    }

    /// <summary>diff goes by the record too (DiffLinks): a new version with another order of masters, whose links have other numbers and name the same records,
    /// and one whose links kept their numbers and so name Other.esm's.</summary>
    [Fact]
    public void Diff_calls_a_field_changed_when_its_link_names_another_record_not_when_only_the_number_is_another()
    {
        using var game = Start(0x82F);
        var old = Copy(game, "Mod.esm", ["Lib.esm"], At(_ => 0x0100082F), b => { b.Top<MiscItem>("B_Misc"); b.Top<ConstructibleObject>("B_Recipe"); b.Ref(); });
        var kept = Path.Combine(game.Sub("old"), "Mod.esm");
        File.Move(old, kept);
        string[] fields = ["Destructible.DSDL", "Conditions[0].Data.ParameterOne", "ShipArrival", "SnapLinks", "XNSE"];

        Mod(game, InLib | 0x82F);
        var (code, stdout, stderr) = ExeTests.RunSplit("diff", kept, old, "--data", game.Data);
        Assert.True(code == 1 && ExeTests.ResultLine(stdout).Contains(" 0 changed"), stdout + stderr);   // 1: the new master
        Assert.DoesNotContain(fields, stdout.Contains);

        Mod(game, InOther | 0x82F);
        (code, stdout, stderr) = ExeTests.RunSplit("diff", kept, old, "--data", game.Data);
        Assert.True(code == 1 && ExeTests.ResultLine(stdout).Contains(" 3 changed"), stdout + stderr);
        var lines = stdout.Replace("\r", "").Split('\n').Select(l => l.Trim()).ToList();
        foreach (var field in fields)
            Assert.Contains(lines, l => l.StartsWith(field) && l.Split(" -> ") is [var from, var to] && from.Contains("00082F:Lib.esm") && to.Contains("00082F:Other.esm"));
    }

    // ---- the plugin a field of the patch was taken from ----

    /// <summary>Two mods, two fields, one number: each link is of the mod its field was taken from, whether the compare sees it (RDSA) or not (ONA2). Without a
    /// pick RDSA is one list from both mods, with the record of each.</summary>
    [Theory]
    [InlineData("Mod 802", "Last.esm 000802", "RDSAs")]
    [InlineData("Mod 802", "Mod.esm 000802", "RDSAs", "ONA2")]
    [InlineData("Last 802, Mod 802", "Mod.esm 000802", "ONA2")]
    [InlineData("Last 802, Mod 802", "Last.esm 000802")]
    public void A_picked_fields_link_is_of_the_mod_it_is_picked_from(string rdsa, string ona2, params string[] picks)
    {
        using var game = new Game();
        (string, string, Func<uint, byte[]>)[] Fields(uint id) =>
            [("L_Npc", "RDSA", own => [.. new byte[60], .. Id(own | id), .. new byte[16]]), ("L_Npc", "ONA2", own => [.. Id(8), .. Id(0), .. Id(own | id)])];
        game.Mod("Lib.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.Npcs.AddNew("L_Npc"); }, null, Fields(0x800));
        foreach (var name in new[] { "Mod.esm", "Last.esm" })
            Copy(game, name, ["Lib.esm"], Fields(0x802), b => { b.Mod.Keywords.AddNew("Second"); b.Mod.Keywords.AddNew("Third"); b.Top<Npc>("L_Npc"); });
        var (code, text) = Patch(game, [.. picks.Select(f => $"000801:Lib.esm:{f}=Mod.esm")], "Base.esm", "Lib.esm", "Mod.esm", "Last.esm");
        Assert.True(code == 0, text);
        var (ids, data) = (game.Map(game.PatchFile, "ConflictPatch.esm"), game.Bytes("L_Npc", "RDSA"));
        var links = Enumerable.Range(0, data.Length / 80).Select(i => ids.DecodeAsRead(LinkPlaces.U32(data, i * 80 + 60)) is var (file, local, _, _) ? $"{Path.GetFileNameWithoutExtension(file)} {local:X}" : "");
        Assert.Equal((rdsa, ona2), (string.Join(", ", links.Order()), game.Link("L_Npc", "ONA2", 8)));
    }

    static (int Code, string Text) Patch(Game game, string[] picks, params string[] active)
    {
        var txt = Path.Combine(game.Dir, "Plugins.txt");
        File.WriteAllLines(txt, active.Select(a => "*" + a));
        var (code, stdout, stderr) = ExeTests.RunSplit(["patch", "--data", game.Data, "--plugins", txt, "--out", game.Out, .. picks.SelectMany(p => new[] { "--pick", p })]);
        return (code, stdout + stderr);
    }

    /// <summary>Lib.esm's quest in a plugin, with conditions on keywords: those of its dialogue, of stage 10, of stage 20 and of its alias, each as "Lib 801" or "own 801".</summary>
    static void Quest(Game game, string name, PluginStyle style, string dialogue, string stage10, string stage20, string alias, string title = "Quest")
    {
        string[][] places = [.. new[] { dialogue, stage10, stage20, alias }.Select(p => p.Split(", ", StringSplitOptions.RemoveEmptyEntries))];
        IEnumerable<Condition> Made(int place) => places[place].Select(_ => new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() });
        bool lib = name == "Lib.esm";
        using (var data = new GameData(game.Data))
        {
            var from = data.Open("Base.esm");
            if (!lib) from = data.Open("Lib.esm");
            game.Mod(name, style, b =>
            {
                b.Fill(4);
                var quest = lib ? b.Mod.Quests.AddNew("L_Quest") : new PatchLinksTests.Builder(b.Mod, from).Top<Quest>("L_Quest");
                quest.Name = title;
                quest.DialogConditions.SetTo(Made(0));
                quest.Stages.SetTo(new[] { 1, 2 }.Select(i =>
                {
                    var entry = new QuestLogEntry { Flags = 0 };
                    entry.Conditions.SetTo(Made(i));
                    return new QuestStage { Index = (ushort)(i * 10), LogEntries = { entry } };
                }));
                var npc = new QuestReferenceAlias { ID = 0, Name = "Npc" };
                npc.Conditions.SetTo(Made(3));
                quest.Aliases = [npc];
            }, lib ? null : ["Lib.esm"]);
        }
        var (path, links) = (Path.Combine(game.Data, name), places.SelectMany(p => p).ToList());
        var raw = RawPlugin.Read(path);
        var own = raw.Records().Single(r => PatchLinksTests.Edid(r) == Path.GetFileNameWithoutExtension(name) + "_K0").FormId & 0xFFFFF000;
        var record = raw.Records().Single(r => PatchLinksTests.Edid(r) == "L_Quest");
        int n = 0;
        var fields = record.Subrecords().Select(f => f.Sig != "CTDA" ? f : (f.Sig, Condition(961, 0, (links[n].StartsWith("own") ? own : 0x01000000) | Convert.ToUInt32(links[n++].Split(' ')[1], 16), 0))).ToList();
        Assert.Equal(links.Count, n);
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [record.FormId] = record.WithSubrecords(fields) });
        raw.Write(path);
    }

    /// <summary>The records that the conditions of the patch's quest name, in the order of the file: dialogue, stages, alias.</summary>
    static List<string> Conditions(Game game)
    {
        var ids = game.Map(game.PatchFile, "ConflictPatch.esm");
        return [.. RawPlugin.Read(game.PatchFile).Records().Single(r => PatchLinksTests.Edid(r) == "L_Quest").Subrecords().Where(f => f.Sig == "CTDA")
            .Select(f => ids.DecodeAsRead(LinkPlaces.U32(f.Data, 12)) is var (file, local, _, _) ? $"{Path.GetFileNameWithoutExtension(file)} {local:X}" : "")];
    }

    /// <summary>Two mods put a condition on their own record 801 on one quest, and Mod.esm also has it on another place. What only the number told apart was
    /// written as Last.esm's record.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, PluginStyle.Full)]
    [InlineData(PluginStyle.Light, PluginStyle.Light)]
    [InlineData(PluginStyle.Medium, PluginStyle.Medium)]
    [InlineData(PluginStyle.Full, PluginStyle.Light)]
    [InlineData(PluginStyle.Light, PluginStyle.Full)]
    public void A_stage_keeps_the_link_of_the_mod_it_is_from(PluginStyle mod, PluginStyle last)
    {
        using var game = new Game();
        Quest(game, "Lib.esm", PluginStyle.Full, "", "", "", "");
        Quest(game, "Mod.esm", mod, "own 801", "", "own 801", "");
        Quest(game, "Last.esm", last, "own 801", "", "", "", "Renamed");
        var (code, text) = Patch(game, [], "Base.esm", "Lib.esm", "Mod.esm", "Last.esm");
        Assert.True(code == 0, text);
        Assert.Equal(["Last 801", "Mod 801"], Conditions(game));
    }

    /// <summary>Both mods change stage 10, with one number for a record of each, and one of them stage 20 too. patch compared the links in the stages by the number:
    /// it took the two for the same and said there was nothing to patch.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void Stages_that_two_mods_change_are_compared_by_the_records(PluginStyle style)
    {
        using var game = new Game();
        Quest(game, "Lib.esm", PluginStyle.Full, "", "", "", "");
        Quest(game, "Mod.esm", style, "", "own 801", "own 801", "");
        Quest(game, "Last.esm", style, "", "own 801", "", "");
        var (code, text) = Patch(game, [], "Base.esm", "Lib.esm", "Mod.esm", "Last.esm");
        Assert.True(code == 0, text);
        Assert.Contains("both changed stage 10's LogEntries; Last.esm's value is kept", game.Report.Replace("\\", ""));
        Assert.Equal(["Last 801", "Mod 801"], Conditions(game));
    }

    /// <summary>Three mods, a condition each: on a stage, on the alias and on the quest's dialogue.</summary>
    [Theory]
    [InlineData("801", "802", "803")]
    [InlineData("801", "801", "803")]
    [InlineData("801", "801", "801")]
    public void Three_mods_conditions_on_one_quest_keep_their_records(string stage, string alias, string dialogue)
    {
        using var game = new Game();
        Quest(game, "Lib.esm", PluginStyle.Full, "", "", "", "");
        Quest(game, "Mod.esm", PluginStyle.Light, "", "", "own " + stage, "");
        Quest(game, "Mid.esm", PluginStyle.Light, "", "", "", "own " + alias);
        Quest(game, "Last.esm", PluginStyle.Light, "own " + dialogue, "", "", "", "Renamed");
        var (code, text) = Patch(game, [], "Base.esm", "Lib.esm", "Mod.esm", "Mid.esm", "Last.esm");
        Assert.True(code == 0, text);
        Assert.Equal([$"Last {dialogue}", $"Mod {stage}", $"Mid {alias}"], Conditions(game));
    }

    /// <summary>Two fields with one number, and one of them has another difference too: Last.esm has a second condition. The conditions are picked from Mod.esm,
    /// and the destructible data stays Last.esm's.</summary>
    [Fact]
    public void A_field_with_another_difference_keeps_its_own_mods_link()
    {
        using var game = new Game();
        (string, string, Func<uint, byte[]>)[] Fields(Func<uint, uint> link) => [("L_Acti", "DSDL", own => Id(link(own))), ("L_Acti", "CTDA", own => Condition(961, 0, link(own), 0))];
        void Add(Mutagen.Bethesda.Starfield.Activator a, float value) => (a.Conditions ??= []).Add(new ConditionFloat { ComparisonValue = value, Data = new GetDeadConditionData() });
        game.Mod("Lib.esm", PluginStyle.Full, b => { b.Fill(4); Add(b.Mod.Activators.AddNew("L_Acti"), 1); }, null, Fields(own => own | 0x801));
        foreach (var name in new[] { "Mod.esm", "Last.esm" })
            Copy(game, name, ["Lib.esm"], Fields(own => own | 0x802), b => { b.Mod.Keywords.AddNew("Second"); b.Mod.Keywords.AddNew("Third"); var a = b.Top<Mutagen.Bethesda.Starfield.Activator>("L_Acti"); if (name == "Last.esm") Add(a, 2); });
        var (code, text) = Patch(game, ["000804:Lib.esm:Conditions=Mod.esm"], "Base.esm", "Lib.esm", "Mod.esm", "Last.esm");
        Assert.True(code == 0, text);
        Assert.Equal(("Last.esm 000802", "Mod.esm 000802"), (game.Link("L_Acti", "DSDL"), game.Link("L_Acti", "CTDA", 12)));
    }

    /// <summary>What Mod.esm's second condition must become is what its first one is in Mod.esm. patch took that for the second one, called it right, and wrote
    /// Last.esm's record (0.37.1 too).</summary>
    [Fact]
    public void A_link_isnt_right_because_another_field_has_its_number()
    {
        using var game = new Game();
        Quest(game, "Lib.esm", PluginStyle.Full, "", "Lib 801", "", "");
        Quest(game, "Mod.esm", PluginStyle.Full, "", "Lib 801", "own 801", "");
        Quest(game, "Last.esm", PluginStyle.Full, "", "", "", "");
        var (code, text) = Patch(game, [], "Base.esm", "Lib.esm", "Mod.esm", "Last.esm");
        Assert.True(code == 0, text);
        Assert.Equal(["Mod 801"], Conditions(game));
    }

    // ---- a container's owner ----

    static byte[] Coed(uint owner, int second) => [.. Id(owner), .. BitConverter.GetBytes(second), .. BitConverter.GetBytes(1f)];

    /// <summary>Lib.esm has a box whose one item belongs to its faction or actor (80F). Mutagen reads the owner as such there, and as two links of no type in Mod.esm.</summary>
    /// <param name="ship">the plugin that has a ship from the ship builder too: Mutagen doesn't know its mark, so that plugin is read from memory (ReadRepair)</param>
    static string Box(Game game, bool actor, int second, uint owner, int secondInMod, string name = "Mod.esm", string? ship = null)
    {
        void Mod(string file, string[]? masters, uint link, int with, Action<PatchLinksTests.Builder> build)
        {
            game.Mod(file, PluginStyle.Full, b =>
            {
                build(b);
                if (file == ship) b.Mod.GenericBaseForms.AddNew("Ship").Components.Add(new FullNameComponent { Name = "Made-up ship" });
            }, masters, ("L_Box", "COED", _ => Coed(link, with)));
            if (file == ship) UnknownComponentTests.Put(Path.Combine(game.Data, file), "BGSCustomShipForm");
        }
        if (!File.Exists(Path.Combine(game.Data, "Lib.esm")))
        {
            Mod("Lib.esm", null, 0x0100080F, second, b =>
            {
                foreach (var id in new uint[] { 0x80F, 0x810 })
                    if (actor) b.Mod.Npcs.Add(new Npc(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = $"L_{id:X}" });
                    else b.Mod.Factions.Add(new Faction(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = $"L_{id:X}" });
                b.Mod.Globals.Add(new Global(new FormKey(b.Mod.ModKey, 0x811), StarfieldRelease.Starfield) { EditorID = "L_Global", Data = 1 });
                var box = new Container(new FormKey(b.Mod.ModKey, 0x820), StarfieldRelease.Starfield) { EditorID = "L_Box" };
                box.Items = [new ContainerEntry { Item = new ContainerItem { Item = new FormLink<IItemGetter>(new FormKey(ModKey.FromFileName("Base.esm"), 0x800)), Count = 2 }, Data = new ExtraData { ItemCondition = 1 } }];
                b.Mod.Containers.Add(box);
            });
            game.Mod("Other.esm", PluginStyle.Full, b => b.Mod.Factions.Add(new Faction(new FormKey(b.Mod.ModKey, 0x80F), StarfieldRelease.Starfield) { EditorID = "O_Faction" }));
        }
        using var data = new GameData(game.Data);
        var made = data.Open("Lib.esm").Containers.Single();
        Mod(name, name == "Mod.esm" ? ["Other.esm", "Lib.esm"] : ["Lib.esm"], owner, secondInMod, b => { b.Fill(1); var box = b.Mod.Containers.GetOrAddAsOverride(made); if (name != "Mod.esm") box.Name = "Renamed"; });
        return Path.Combine(game.Data, name);
    }

    [Theory]
    [InlineData(false, 0, 0)]
    [InlineData(false, 3, 3)]
    [InlineData(false, -1, -1)]
    [InlineData(true, 0, 0)]
    [InlineData(true, 0x01000811, 0x02000811)]   // the actor's global variable is a link
    [InlineData(false, 3, 3, "Lib.esm")]
    [InlineData(false, 3, 3, "Mod.esm")]
    [InlineData(true, 0x01000811, 0x02000811, "Lib.esm")]
    [InlineData(true, 0x01000811, 0x02000811, "Mod.esm")]
    public void A_container_with_an_owner_can_be_identical(bool actor, int second, int inMod, string? ship = null)
    {
        using var game = new Game();
        var mod = Box(game, actor, second, InLib | 0x80F, inMod, ship: ship);
        Box(game, actor, second, 0x0100080F, second, "Last.esm");
        Assert.Equal(["L_Box"], Identical(game, mod));
        Assert.Equal(ship == "Mod.esm" ? ["Ship"] : [], Cleaned(game, mod));
        Assert.Empty(Lost(game, Order));
        Assert.Contains("built on Lib.esm, no changes (an identical copy)", Find(game, "L_Box", Order));
        var (code, stdout, stderr) = game.Patch(Order);
        Assert.True(code == 0 && stdout.Contains("nothing to patch"), stdout + stderr);
    }

    [Theory]
    [InlineData(false, 0, InLib | 0x810, 0)]                   // another faction
    [InlineData(false, 0, InOther | 0x80F, 0)]                 // the same number, another plugin's faction
    [InlineData(false, 0, InLib | 0x80F, 3)]                   // another rank
    [InlineData(false, 3, InLib | 0x80F, 0)]
    [InlineData(true, 0, InLib | 0x810, 0)]                    // another actor
    [InlineData(true, 0x01000811, InLib | 0x80F, 0)]           // no global variable
    [InlineData(false, 0, InOther | 0x80F, 0, "Lib.esm")]
    [InlineData(false, 0, InOther | 0x80F, 0, "Mod.esm")]
    [InlineData(true, 0, InLib | 0x810, 0, "Mod.esm")]
    public void A_container_with_another_owner_is_changed(bool actor, int second, uint owner, int inMod, string? ship = null)
    {
        using var game = new Game();
        var mod = Box(game, actor, second, owner, inMod, ship: ship);
        Box(game, actor, second, 0x0100080F, second, "Last.esm");
        Assert.Empty(Identical(game, mod));
        Assert.Equal(ship == "Mod.esm" ? ["L_Box", "Ship"] : ["L_Box"], Cleaned(game, mod));
        Assert.Equal(["L_Box Items"], Lost(game, Order));
        Assert.Contains("built on Lib.esm, 1 change\n         Items[0].Data.Owner: changed", Find(game, "L_Box", Order));
        var (code, stdout, stderr) = game.Patch(Order);
        Assert.True(code == 0, stdout + stderr + game.Report);
        Assert.Equal($"{(owner >> 24 == 1 ? "Other.esm" : "Lib.esm")} {owner & 0xFFFFFF:X6}", game.Link("L_Box", "COED"));
        Assert.Equal(inMod, BitConverter.ToInt32(game.Bytes("L_Box", "COED"), 4));
    }

    /// <summary>A faction owner's rank -1 is FFFFFFFF, which Mutagen takes for a link to a record of the plugin it reads. patch wrote it as another number, and
    /// put an entry that two mods have in a merged list twice.</summary>
    [Theory, InlineData(-1), InlineData(0), InlineData(2)]
    public void A_patch_keeps_the_rank_of_an_owner(int rank)
    {
        using var game = new Game();
        Box(game, false, rank, InLib | 0x80F, rank);
        Box(game, false, rank, 0x0100080F, rank, "Last.esm");
        var item = new FormLink<IItemGetter>(new FormKey(ModKey.FromFileName("Base.esm"), 0x800));
        // Mod.esm adds an entry before the box is renamed by Last.esm, which adds one too
        foreach (var (name, masters, owner, count) in new[] { ("Mod.esm", new[] { "Other.esm", "Lib.esm" }, InLib | 0x80F, 5), ("Last.esm", new[] { "Lib.esm" }, 0x0100080Fu, 7) })
        {
            using var data = new GameData(game.Data);
            foreach (var m in new[] { "Base.esm", "Other.esm" }) data.Open(m);
            var made = data.Open("Lib.esm").Containers.Single();
            game.Mod(name, PluginStyle.Full, b =>
            {
                b.Fill(1);
                var box = b.Mod.Containers.GetOrAddAsOverride(made);
                box.Items!.Add(new ContainerEntry { Item = new ContainerItem { Item = item, Count = count } });
            }, masters, ("L_Box", "COED", _ => Coed(owner, rank)));
        }
        var (code, stdout, stderr) = game.Patch(Order);
        Assert.True(code == 0, stdout + stderr + game.Report);
        Assert.Contains("1 shared lists merged", stdout);
        var fields = RawPlugin.Read(game.PatchFile).Records().Single(r => PatchLinksTests.Edid(r) == "L_Box").Subrecords();
        Assert.Equal([2, 5, 7], fields.Where(f => f.Sig == "CNTO").Select(f => BitConverter.ToInt32(f.Data, 4)).Order());
        Assert.Equal(rank, BitConverter.ToInt32(fields.Single(f => f.Sig == "COED").Data, 4));
        Assert.Equal("Lib.esm 00080F", game.Link("L_Box", "COED"));
    }

    /// <summary>To Mutagen a faction owner's rank is a record of the plugin's first full master. Mod.esm's is Own.esm, the patch's is Base.esm: the rank 5 was written as
    /// 01000005, and so was the count 5 of another item.</summary>
    [Fact]
    public void A_patch_keeps_an_owners_rank_under_another_first_master()
    {
        using var game = new Game();
        void Write(string name, string[] masters, Action<StarfieldMod, GameData> build)
        {
            var mod = Plugin.New(name, PluginStyle.Full, "test", "made-up plugin");
            using var data = new GameData(game.Data);
            foreach (var m in masters) data.Open(m);
            build(mod, data);
            PluginWriter.Write(mod, game.Data, data, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [.. masters.Select(m => ModKey.FromFileName(m))] });
        }
        FormKey In(string file, uint id) => new(ModKey.FromFileName(file), id);
        ContainerEntry Entry(FormKey item, int count, int? rank = null)
        {
            var entry = new ContainerEntry { Item = new ContainerItem { Item = new FormLink<IItemGetter>(item), Count = count } };
            if (rank is { } r) entry.Data = new ExtraData { Owner = new FactionOwner { Faction = new FormLink<IFactionGetter>(In("Own.esm", 0x800)), RequiredRank = r }, ItemCondition = 1 };
            return entry;
        }
        Write("Own.esm", [], (mod, _) =>
        {
            mod.Factions.AddNew("O_Faction");
            mod.MiscItems.AddNew("O_Item");
            mod.Containers.AddNew("O_Box").Items = [Entry(In("Own.esm", 0x801), 1)];
        });
        Write("Mod.esm", ["Own.esm"], (mod, data) => mod.Containers.GetOrAddAsOverride(data.Open("Own.esm").Containers.Single()).Items!.AddRange([Entry(In("Own.esm", 0x801), 2, 5), Entry(In("Own.esm", 0x801), 5)]));
        Write("Last.esm", ["Base.esm", "Own.esm"], (mod, data) => mod.Containers.GetOrAddAsOverride(data.Open("Own.esm").Containers.Single()).Items!.Add(Entry(In("Base.esm", 0x800), 7)));
        var (code, text) = Patch(game, [], "Base.esm", "Own.esm", "Mod.esm", "Last.esm");
        Assert.True(code == 0, text);
        var fields = RawPlugin.Read(game.PatchFile).Records().Single(r => PatchLinksTests.Edid(r) == "O_Box").Subrecords();
        Assert.Equal([1, 2, 5, 7], fields.Where(f => f.Sig == "CNTO").Select(f => BitConverter.ToInt32(f.Data, 4)).Order());
        Assert.Equal(5, BitConverter.ToInt32(fields.Single(f => f.Sig == "COED").Data, 4));
        Assert.Equal("Own.esm 000800", game.Link("O_Box", "COED"));
    }

    // ---- the comparer itself ----

    /// <summary>The master list comes from a private field of Mutagen's. Without it every compare here would quietly go by the numbers again.</summary>
    [Fact]
    public void Every_object_read_from_a_plugin_knows_its_masters()
    {
        using var game = Start(0x82F);
        Mod(game, InLib | 0x82F);
        using var data = new GameData(game.Data);
        foreach (var m in new[] { "Base.esm", "Other.esm", "Lib.esm" }) data.Open(m);
        var item = data.Open("Mod.esm").EnumerateMajorRecords<IPlacedObjectGetter>().Single();
        foreach (var part in new object[] { item, item.SnapLinks![0], item.ShipArrival! })
        {
            var ids = HiddenCompare.IdsOf(part)!;
            Assert.Equal(("Mod.esm", "Base.esm Other.esm Lib.esm"), (ids.Self, string.Join(' ', ids.List(Style.Full))));
        }
        Assert.Null(HiddenCompare.IdsOf(item.DeepCopy()));
    }

    /// <summary>The conditions of a package's data are in a dictionary, whose entries Mutagen compares by itself.</summary>
    [Fact]
    public void Conditions_in_a_packages_data_are_compared_by_the_records_they_name()
    {
        using var game = new Game();
        foreach (var name in new[] { "Lib.esm", "Other.esm" }) game.Mod(name, PluginStyle.Full, b => { Target(b, 0x82F); if (name == "Lib.esm") Pack(b.Mod); }, null, name == "Lib.esm" ? [("L_Pack", "CTDA", own => Condition(961, 0, own | 0x82F, 0))] : []);
        foreach (var (file, link) in new[] { ("Same.esm", InLib | 0x82F), ("Changed.esm", InOther | 0x82F) })
            Copy(game, file, ["Other.esm", "Lib.esm"], [("L_Pack", "CTDA", _ => Condition(961, 0, link, 0))], b => b.Top<Package>("L_Pack"));
        using var data = new GameData(game.Data);
        foreach (var m in new[] { "Base.esm", "Other.esm" }) data.Open(m);
        var (lib, same, changed) = (data.Open("Lib.esm").Packages.Single(), data.Open("Same.esm").Packages.Single(), data.Open("Changed.esm").Packages.Single());
        foreach (var by in new[] { DeepCompare.Conflict, DeepCompare.ConflictIgnoringUnknown, DeepCompare.Itm, DeepCompare.DiffWithMaster })
        {
            object? Data(IPackageGetter pack) => HiddenCompare.Field(pack, nameof(pack.Data), pack.Data);
            Assert.True(by.Eq(Data(lib), Data(same), 0));
            Assert.False(by.Eq(Data(lib), Data(changed), 0));
        }

        static void Pack(StarfieldMod mod)
        {
            var data = new PackageDataTarget(new PackageTargetSelf());
            data.Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() });
            var pack = mod.Packages.AddNew("L_Pack");
            pack.Data[0] = data;
        }
    }

    /// <summary>patch puts long lists in groups by their hash, so two values that are equal need one hash.</summary>
    [Fact]
    public void Equal_values_have_one_hash()
    {
        using var game = Start(0x82F);
        Mod(game, InLib | 0x82F);
        using var data = new GameData(game.Data);
        foreach (var m in new[] { "Base.esm", "Other.esm" }) data.Open(m);
        var (a, b) = (data.Open("Lib.esm"), data.Open("Mod.esm"));
        void Same(object? x, object? y) { Assert.True(FieldCompare.DeepEq(x, y, 0)); Assert.Equal(FieldCompare.DeepHash(x, 0), FieldCompare.DeepHash(y, 0)); }
        Same(a.ConstructibleObjects.Single().Conditions, b.ConstructibleObjects.Single().Conditions);
        Same(a.MiscItems.Single().Destructible, b.MiscItems.Single().Destructible);
        var (r, s) = (a.EnumerateMajorRecords<IPlacedObjectGetter>().Single(), b.EnumerateMajorRecords<IPlacedObjectGetter>().Single());
        Same(r.SnapLinks, s.SnapLinks);
        Same(r.ShipArrival, s.ShipArrival);
        var (link, faction) = (new FormLink<IStarfieldMajorRecordGetter>(a.ModKey.MakeFormKey(0x80F)), new FormLink<IFactionGetter>(a.ModKey.MakeFormKey(0x80F)));
        Same(new UntypedOwner { OwnerData = link }, new FactionOwner { Faction = faction });
        UntypedOwner NoRank(IModGetter of) => new() { OwnerData = link, VariableData = new FormLink<IStarfieldMajorRecordGetter>(of.ModKey.MakeFormKey(0xFFFFFF)) };
        Same(NoRank(a), NoRank(b));
        Same(NoRank(a), new FactionOwner { Faction = faction, RequiredRank = -1 });
        Assert.False(DeepCompare.DiffIgnoringPadding.Eq(NoRank(a), NoRank(b), 0));   // diff goes by what Mutagen gives
    }
}
