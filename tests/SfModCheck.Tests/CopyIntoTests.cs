// 0.37.0: `copy --into` starts the new plugin from an existing one (the target, Mine.esm here). Each test builds made-up plugins, runs the
// built program (or the command in process, to force a bad write) and reads the new plugin's numbers by its own master list.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class CopyIntoTests
{
    static string Mine(Game game) => Path.Combine(game.Data, "Mine.esm");
    static (int Code, string Stdout, string Stderr) Into(Game game, params string[] rest) => Copy(game, ["--into", Mine(game), .. rest]);

    /// <summary>The target: keywords, a misc item with links to the target's own records (DSDL is one Mutagen keeps as bytes), and a changed
    /// record of the base game.</summary>
    static void Target(Game game, PluginStyle style = PluginStyle.Full, string[]? masters = null) => game.Mod("Mine.esm", style, b =>
    {
        b.Fill(3);
        b.Mod.MiscItems.AddNew("T_Misc").Keywords = [Keyword("000801:Base.esm"), Keyword("000801:Mine.esm")];
        b.Top<ObjectEffect>("B_Ench").Name = "Mine";
    }, masters, ("T_Misc", "DSDL", own => Id(own | 0x802)));

    /// <summary>Stores a light target's own records and links in the full form (01000800 and not FE000800), as about every third real light plugin has them.</summary>
    static void ToFullForm(Game game)
    {
        var d = File.ReadAllBytes(Mine(game));
        for (int i = 0; i + 4 <= d.Length; i++)
            if (BitConverter.ToUInt32(d, i) is >= 0xFE000800 and < 0xFE000810 and var number) BitConverter.TryWriteBytes(d.AsSpan(i), number & 0xFFF | 0x01000000);
        File.WriteAllBytes(Mine(game), d);
        Assert.Contains(0x01000800u, Records(Mine(game)).Select(r => r.FormId));
    }

    static Dictionary<string, byte[]> Bytes(string path) => Records(path).ToDictionary(PatchLinksTests.Edid, r => r.Bytes);

    /// <summary>The copies need two more masters, one light and one full, so the numbers of a light or full target's own records change. A light or medium
    /// target stays one, and its own records keep their IDs.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    [InlineData(PluginStyle.Light, true)]
    public void The_target_gets_the_copies_and_the_masters_they_need(PluginStyle style, bool fullForm = false)
    {
        using var game = Made();
        Target(game, style);
        if (fullForm) ToFullForm(game);
        var before = File.ReadAllBytes(Mine(game));
        var (code, stdout, stderr) = Into(game, "--record", "B_Misc", "--record", "M_Sword");
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: KEPT (2 records copied; 4 proofs passed; New.esm; ", ExeTests.ResultLine(stdout));
        Assert.Equal(before, File.ReadAllBytes(Mine(game)));
        Assert.Equal(["Base.esm", "Small2.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal(["B_Ench", "B_Misc", "M_Sword", "Mine_K0", "Mine_K1", "Mine_K2", "T_Misc"], Records(New(game)).Select(PatchLinksTests.Edid).Order(StringComparer.Ordinal));
        Assert.Equal("Base.esm 000801, New.esm 000801", Links(game, "T_Misc", "KWDA"));
        Assert.Equal("New.esm 000802", Links(game, "T_Misc", "DSDL"));
        Assert.Equal("Base.esm 000801, Small2.esm 000802, Mod.esm 000801", Links(game, "B_Misc", "KWDA"));
        Assert.Equal("Mod.esm 000802", Links(game, "B_Misc", "DSDL"));
        Assert.Equal(RawHeader.Read(Mine(game))!.Flags, RawHeader.Read(New(game))!.Flags);
        Assert.Equal(style switch { PluginStyle.Medium => 0xFD000803u, PluginStyle.Light when !fullForm => 0xFE001803u, _ => 0x02000803u }, Record(New(game), "T_Misc").FormId);
        Assert.Equal(style != PluginStyle.Medium, stdout.Contains("from Mine.esm: its 5 records, with new numbers for its own ones"));
        Assert.Contains("master Small2.esm: MISC B_Misc [", stdout);
        Assert.DoesNotContain("master Base.esm", stdout);
        // each type has one group, also the one both plugins have
        var groups = RawPlugin.Read(New(game)).Groups.Select(g => g.LabelText).ToList();
        Assert.Equal(groups.Distinct(), groups);
    }

    /// <summary>The plugin the records come from needn't know the target's masters.</summary>
    [Fact]
    public void A_target_can_have_a_master_of_its_own()
    {
        using var game = Made();
        game.Mod("Other.esm", PluginStyle.Medium, b => b.Fill(2));
        Target(game, masters: ["Other.esm"]);
        var (code, stdout, stderr) = Into(game, "--record", "B_Misc");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["Base.esm", "Other.esm", "Small2.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal("Base.esm 000801, Small2.esm 000802, Mod.esm 000801", Links(game, "B_Misc", "KWDA"));
    }

    /// <summary>The three styles are counted apart, so a new full master leaves a light target's own numbers alone.</summary>
    [Fact]
    public void A_new_full_master_doesnt_move_a_light_targets_numbers()
    {
        using var game = Made();
        Target(game, PluginStyle.Light);
        var (code, stdout, stderr) = Into(game, "--record", "M_Sword");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["Base.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        var now = Bytes(New(game));
        Assert.All(Bytes(Mine(game)), r => Assert.Equal(r.Value, now[r.Key]));
        Assert.DoesNotContain("new numbers", stdout);
    }

    /// <summary>With the masters there already, the target's records stay byte for byte.</summary>
    [Fact]
    public void A_target_whose_numbers_stay_keeps_its_bytes()
    {
        using var game = Made();
        Target(game, masters: ["Small2.esm", "Mod.esm"]);
        var (code, stdout, stderr) = Into(game, "--record", "B_Misc", "--record", "B_Spell");
        Assert.True(code == 0, stdout + stderr);
        var (was, now) = (Bytes(Mine(game)), Bytes(New(game)));
        Assert.Equal(was.Count + 2, now.Count);
        Assert.All(was, r => Assert.Equal(r.Value, now[r.Key]));
        Assert.Equal(GameData.HeaderMasters(Mine(game)), GameData.HeaderMasters(New(game)));
        Assert.DoesNotContain("new numbers", stdout);
        Assert.DoesNotContain("\nmaster ", stdout);
    }

    /// <summary>A second copy goes into what the first one made: the parents that are there stay, and each group is there once.</summary>
    [Theory]
    [InlineData("B_Ref", "B_Navm", "B_Cell 3 2 0|B_Navm 9:B_Cell 6:B_Cell 3 2 0|B_Ref 9:B_Cell 6:B_Cell 3 2 0", "B_Navm B_Ref", 1u, 1)]
    [InlineData("M_Ref", "M_Stays", "M_Cell 3 2 0|M_Ref 9:M_Cell 6:M_Cell 3 2 0|M_Stays 8:M_Cell 6:M_Cell 3 2 0", "M_Ref", 1u, 1)]
    [InlineData("M_Cell", "M_Ref", "M_Cell 3 2 0|M_Ref 9:M_Cell 6:M_Cell 3 2 0", "M_Ref", 1u, 1)]
    [InlineData("M_World", "M_FarRef", "M_FarRef 9:M_Outside 6:M_Outside 5 4 1:M_World 0|M_Outside 5 4 1:M_World 0|M_World 0", "M_FarRef", 0u, 1)]
    [InlineData("M_Line", "M_Line2", "M_Line 7:M_Topic 10:M_Quest 0|M_Line2 7:M_Topic 10:M_Quest 0|M_Quest 0|M_Topic 10:M_Quest 0", "M_Line M_Line2 M_Topic", 0u, 2)]
    [InlineData("M_Line", "M_Scene", "M_Line 7:M_Topic 10:M_Quest 0|M_Quest 0|M_Scene 10:M_Quest 0|M_Topic 10:M_Quest 0", "M_Line M_Scene M_Topic", 0u, 1)]
    [InlineData("M_Ref", "B_Ref", "B_Cell 3 2 0|B_Ref 9:B_Cell 6:B_Cell 3 2 0|M_Cell 3 2 0|M_Ref 9:M_Cell 6:M_Cell 3 2 0", "B_Ref M_Ref", 2u, 0)]
    [InlineData("M_Scene", "M_Ref", "M_Cell 3 2 0|M_Quest 0|M_Ref 9:M_Cell 6:M_Cell 3 2 0|M_Scene 10:M_Quest 0", "M_Ref M_Scene", 1u, 0)]
    public void Records_go_into_the_groups_the_target_has(string first, string second, string layout, string onam, uint interiors, int held)
    {
        using var game = World();
        var (code, stdout, stderr) = Copy(game, "--record", first);
        Assert.True(code == 0, stdout + stderr);
        File.Move(New(game), Mine(game));
        var was = Bytes(Mine(game));
        (code, stdout, stderr) = Into(game, "--record", second);
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(layout.Split('|'), Layout(game).Order(StringComparer.Ordinal));
        Assert.Equal((onam, interiors), Header(game));
        Assert.Equal(held, stdout.Split('\n').Count(l => l.StartsWith("stays as Mine.esm has it: ")));
        var now = Bytes(New(game));
        Assert.All(was, r => Assert.Equal(r.Value, now[r.Key]));
        var groups = new List<string>();
        var bytes = File.ReadAllBytes(New(game));
        GroupsOf(bytes, groups, 24 + BitConverter.ToInt32(bytes, 4), bytes.Length, "");
        Assert.Equal(groups.Distinct(), groups);   // none is there twice
        if (second == "M_Stays") Assert.True(groups.FindIndex(g => g.StartsWith("8 ")) < groups.FindIndex(g => g.StartsWith("9 ")));
    }

    /// <summary>The groups of a plugin in its order, each as its type, label and place.</summary>
    static void GroupsOf(byte[] d, List<string> found, int at, int end, string where)
    {
        while (at < end)
        {
            var size = BitConverter.ToInt32(d, at + 4);
            if (!d.AsSpan(at, 4).SequenceEqual("GRUP"u8)) { at += 24 + size; continue; }
            var name = $"{BitConverter.ToInt32(d, at + 12)} {BitConverter.ToUInt32(d, at + 8):X8}{where}";
            found.Add(name);
            GroupsOf(d, found, at + 24, at + size, " in " + name);
            at += size;
        }
    }

    /// <summary>The cell is where the target has it, even in another block than in the plugin the record comes from.</summary>
    [Fact]
    public void A_parent_stays_where_the_target_has_it()
    {
        using var game = World();
        Assert.Equal(0, Copy(game, "--record", "M_Ref").Code);
        var bytes = File.ReadAllBytes(New(game));
        bytes[Enumerable.Range(0, bytes.Length - 24).Single(i => bytes.AsSpan(i, 4).SequenceEqual("GRUP"u8) && bytes[i + 12] == 2) + 8] = 7;
        File.WriteAllBytes(Mine(game), bytes);
        File.Delete(New(game));
        var (code, stdout, stderr) = Into(game, "--record", "M_Stays");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["M_Cell 3 2 0", "M_Stays 8:M_Cell 6:M_Cell 3 2 0", "M_Ref 9:M_Cell 6:M_Cell 3 2 0"], Layout(game));
        Assert.Equal((7u, 1u), Block(New(game), "M_Cell"));
    }

    /// <summary>A new top group goes where the plugin the records come from has it.</summary>
    [Fact]
    public void A_new_top_group_goes_where_the_donor_has_it()
    {
        using var game = Made();
        Target(game);
        var (code, stdout, stderr) = Into(game, "--record", "B_Spell");
        Assert.True(code == 0, stdout + stderr);
        var donor = RawPlugin.Read(Path.Combine(game.Data, "Mod.esm")).Groups.Select(g => g.LabelText).ToList();
        var made = RawPlugin.Read(New(game)).Groups.Select(g => g.LabelText).Where(donor.Contains).ToList();
        Assert.Contains("SPEL", made);
        Assert.True(made.Count > 1);
        Assert.Equal(donor.Where(made.Contains), made);
    }

    /// <summary>New records take the target's next free IDs, in its own style, and the target's own records keep theirs.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    [InlineData(PluginStyle.Light, true)]
    public void New_records_take_the_targets_free_ids(PluginStyle style, bool fullForm = false)
    {
        using var game = Made();
        Target(game, style);
        if (fullForm) ToFullForm(game);
        var (code, stdout, stderr) = Into(game, "--record", "B_Misc", "--record", "Mod_K1", "--record", "Mod_K2", "--as-new", "--prefix", "N_");
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: KEPT (3 records copied, 3 of them as new; 4 proofs passed; ", ExeTests.ResultLine(stdout));
        Assert.Equal(["Base.esm", "Small2.esm"], GameData.HeaderMasters(New(game)));
        uint Local(string edid) => Record(New(game), edid).FormId & 0xFFF;
        Assert.Equal([0x800u, 0x801u, 0x802u, 0x803u], new[] { "Mine_K0", "Mine_K1", "Mine_K2", "T_Misc" }.Select(Local));
        Assert.Equal([0x804u, 0x805u, 0x806u], new[] { "N_B_Misc", "N_Mod_K1", "N_Mod_K2" }.Select(Local).Order());
        Assert.Equal(0x807u, NextId(New(game)) & 0xFFFFFF);
        // all of the plugin's own records are stored under one number
        Assert.Single(Records(New(game)).Where(r => PatchLinksTests.Edid(r) != "B_Ench").Select(r => r.FormId >> 12).Distinct());
        Assert.Equal($"Base.esm 000801, Small2.esm 000802, New.esm {Local("N_Mod_K1"):X6}", Links(game, "N_B_Misc", "KWDA"));
        Assert.Equal($"New.esm {Local("N_Mod_K2"):X6}", Links(game, "N_B_Misc", "DSDL"));
        Assert.Equal("New.esm 000802", Links(game, "T_Misc", "DSDL"));
    }

    /// <summary>A quest whose script names these records, each in a property of that name.</summary>
    static void Scripted(PatchLinksTests.Builder b, string edid, params (string Name, string Key)[] properties) => b.Mod.Quests.AddNew(edid).VirtualMachineAdapter = new QuestAdapter
    {
        Scripts = { new ScriptEntry { Name = "My_SetupScript", Properties = [.. properties.Select(p => new ScriptObjectProperty { Name = p.Name, Object = new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory(p.Key)) })] } },
    };

    /// <summary>Mine.esm with new records in place of the one before it: every record it had keeps its bytes, its masters stay, both compares show only what was
    /// added, and the quest's script names these records.</summary>
    static void OnlyAdded(Game game, string made, string[] added, string quest, params string[] names)
    {
        var (was, now) = (Bytes(Mine(game)), Bytes(made));
        Assert.All(was, r => Assert.Equal(r.Value, now[r.Key]));
        Assert.Equal(added, now.Keys.Except(was.Keys).Order(StringComparer.Ordinal));
        Assert.Equal(GameData.HeaderMasters(Mine(game)), GameData.HeaderMasters(made));
        foreach (var (raw, result) in new[] { (Array.Empty<string>(), $"records: {added.Length} added, 0 removed, 0 changed, 0 renumbered, 0 noise)"), (["--raw"], $" 0 differ; {added.Length} added; ") })
        {
            var (code, stdout, stderr) = ExeTests.RunSplit(["diff", Mine(game), made, "--data", game.Data, .. raw]);
            Assert.True(code == 1, stdout + stderr);
            Assert.Contains(result, ExeTests.ResultLine(stdout));
        }
        File.Copy(made, Mine(game), true);
        using var data = new GameData(game.Data);
        var script = data.Open("Mine.esm").Quests.Single(q => q.EditorID == quest).VirtualMachineAdapter!.Scripts.Single();
        Assert.Equal(names, script.Properties.Cast<IScriptObjectPropertyGetter>().Select(p => $"{p.Name} {p.Object.FormKey}"));
    }

    /// <summary>The whole case (PMT catalog M2-8): records made in a small plugin, a quest whose script names a message, go into a plugin made by hand.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void New_records_from_a_small_plugin_go_into_a_hand_made_one(PluginStyle style)
    {
        using var game = new Game();
        Target(game, style);
        game.Mod("Donor.esm", PluginStyle.Full, b =>
        {
            b.Mod.Messages.AddNew("Ready").Description = "Ready to uninstall.";
            Scripted(b, "Setup", ("Marker", "000801:Base.esm"), ("ReadyMessage", "000800:Donor.esm"));
        });
        var made = Path.Combine(game.Sub("out"), "Mine.esm");
        var (code, stdout, stderr) = ExeTests.RunSplit(["copy", Path.Combine(game.Data, "Donor.esm"), "--record", "Setup", "--record", "Ready", "--as-new", "--prefix", "My_",
            "--into", Mine(game), "--out", made, "--data", game.Data]);
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: KEPT (2 records copied, 2 of them as new; 4 proofs passed; Mine.esm; ", ExeTests.ResultLine(stdout));
        OnlyAdded(game, made, ["My_Ready", "My_Setup"], "My_Setup", "Marker 000801:Base.esm", "ReadyMessage 000805:Mine.esm");
    }

    /// <summary>New records that name the plugin's own older ones are made in a copy of it under another name. That copy is a master of the new file until
    /// `edit --redirect` sends those links home.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void New_records_can_name_the_hand_made_plugins_own(PluginStyle style)
    {
        using var game = new Game();
        Target(game, style);
        game.Mod("Build.esm", style, b =>
        {
            b.Fill(3);
            b.Mod.MiscItems.AddNew("T_Misc");
            Scripted(b, "Setup", ("Item", "000803:Build.esm"));
        });
        string made = Path.Combine(game.Sub("a"), "Mine.esm"), redirected = Path.Combine(game.Sub("b"), "Mine.esm"), done = Path.Combine(game.Sub("c"), "Mine.esm");
        foreach (var run in new string[][]
        {
            ["copy", Path.Combine(game.Data, "Build.esm"), "--record", "Setup", "--as-new", "--prefix", "My_", "--into", Mine(game), "--out", made],
            ["edit", made, "--redirect", "000803:Build.esm=000803:Mine.esm", "--out", redirected],
            ["edit", redirected, "--drop-master", "Build.esm", "--out", done],
        })
        {
            var (code, stdout, stderr) = ExeTests.RunSplit([.. run, "--data", game.Data]);
            Assert.True(code == 0, stdout + stderr);
        }
        Assert.Equal(["Base.esm", "Build.esm"], GameData.HeaderMasters(made));
        OnlyAdded(game, done, ["My_Setup"], "My_Setup", "Item 000803:Mine.esm");
    }

    /// <summary>A light target with a record at the end of its range still has the IDs below, until those are taken too.</summary>
    [Theory]
    [InlineData(3, true)]
    [InlineData(0x7FD, false)]
    public void A_light_target_gives_only_its_free_ids(int keywords, bool fits)
    {
        using var game = Made();
        game.Mod("Mine.esm", PluginStyle.Light, b =>
        {
            b.Fill(keywords);
            b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, 0xFFF), StarfieldRelease.Starfield) { EditorID = "T_Last" });
        });
        var run = Into(game, "--record", "Mod_K1", "--record", "Mod_K2", "--record", "Mod_K3", "--as-new", "--prefix", "N_");
        if (!fits)
        {
            Refused(game, "Mine.esm is a light plugin with 2 free IDs, and the 3 new records need one each.", run);
            return;
        }
        Assert.True(run.Code == 0, run.Stdout + run.Stderr);
        Assert.Equal([0x803u, 0x804u, 0x805u], Records(New(game)).Where(r => PatchLinksTests.Edid(r).StartsWith("N_")).Select(r => r.FormId & 0xFFF).Order());
    }

    /// <summary>A plugin with only overrides can have any next free ID in its header (many have 0); new records still start at 000800.</summary>
    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(0x900u)]
    public void New_records_start_at_000800_or_later(uint next)
    {
        using var game = Made();
        game.Mod("Mine.esm", PluginStyle.Full, b => b.Top<Spell>("B_Spell").Name = "Mine");
        var bytes = File.ReadAllBytes(Mine(game));
        Id(next).CopyTo(bytes, 24 + 6 + 8);
        File.WriteAllBytes(Mine(game), bytes);
        var (code, stdout, stderr) = Into(game, "--record", "Mod_K1", "--as-new", "--prefix", "N_");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(Math.Max(next, 0x800), Record(New(game), "N_Mod_K1").FormId & 0xFFFFFF);
    }

    /// <summary>The target's topic stays as it is, so it doesn't list a line that joins it.</summary>
    [Fact]
    public void A_line_the_targets_topic_doesnt_list_gets_a_warning()
    {
        using var game = Talk();
        var (code, stdout, stderr) = Copy(game, "--record", "M_Topic");
        Assert.True(code == 0, stdout + stderr);
        File.Move(New(game), Mine(game));
        (code, stdout, stderr) = Into(game, "--record", "M_Line");   // the topic's override lists it
        Assert.True(code == 0 && !stdout.Contains("WARNING: DIAL"), stdout + stderr);
        File.Delete(New(game));

        var topic = Record(Mine(game), "M_Topic");
        var raw = RawPlugin.Read(Mine(game));
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [topic.FormId] = topic.WithSubrecords(topic.Subrecords().Select(f => f.Sig switch { "TIFL" => ("TIFL", Array.Empty<byte>()), "TIFC" => ("TIFC", Id(0)), _ => f }).ToList()) });
        raw.Write(Mine(game));
        (code, stdout, stderr) = Into(game, "--record", "M_Line", "--record", "M_Line2");
        Assert.True(code == 0, stdout + stderr);
        Assert.Matches(@"(?m)^WARNING: DIAL M_Topic \[\w{6}:Mod\.esm\] doesn't list 2 lines copied under it \(INFO M_Line2 \[\w{6}:Mod\.esm\], INFO M_Line \[", stdout);
    }

    [Fact]
    public void A_record_the_target_holds_is_refused()
    {
        using var game = Made();
        game.Mod("Mine.esm", PluginStyle.Full, b => b.Top<Spell>("B_Spell").Name = "Mine");
        Refused(game, "Mine.esm already holds SPEL B_Spell [", Into(game, "--record", "B_Spell", "--record", "B_Misc"));
        // as a new record it is another one
        var (code, stdout, stderr) = Into(game, "--record", "B_Spell", "--as-new", "--prefix", "N_");
        Assert.True(code == 0, stdout + stderr);
    }

    [Theory]
    [InlineData("localized", "Mine.esm is localized: its text is in string files")]
    [InlineData("master", "Mod.esm has Mine.esm as a master, so Mine.esm can't take records that may need Mod.esm as a master.")]
    [InlineData("name", "the new EditorID N_Mod_K1 for KYWD Mod_K1 [")]
    [InlineData("same", "--into Mod.esm is the plugin the records come from.")]
    [InlineData("esl", "--out New.esl ends in .esl, which the game always loads as a light plugin, but Mine.esm isn't marked as one.")]
    [InlineData("out master", "--out Extra.esm has the name of one of Mine.esm's masters.")]
    [InlineData("missing", "Mine.esm's master Extra.esm isn't found.")]
    [InlineData("there", "--out ")]
    [InlineData("stuck", "the copies need Mod.esm as new master(s) of Mine.esm, which changes the numbers of its own records, and CONT T_Box [")]
    public void What_cant_be_a_target_is_refused(string what, string reason)
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Mine.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.Containers.AddNew("T_Box"); b.Mod.MiscItems.AddNew("N_Mod_K1"); }, what is "out master" or "missing" ? ["Extra.esm"] : null,
            what == "stuck" ? [("T_Box", "OBTS", own => [1, .. Id(own | 0x800), 7, 7])] : []);
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Fill(2), what == "master" ? ["Mine.esm"] : null);
        if (what == "localized")
        {
            var bytes = File.ReadAllBytes(Mine(game));
            bytes[8] |= 0x80;
            File.WriteAllBytes(Mine(game), bytes);
        }
        if (what == "missing") File.Delete(Path.Combine(game.Data, "Extra.esm"));
        var before = File.ReadAllBytes(Mine(game));
        var into = what == "same" ? Path.Combine(game.Data, "Mod.esm") : Mine(game);
        var file = what switch { "esl" => Path.Combine(game.Dir, "New.esl"), "out master" => Path.Combine(game.Dir, "Extra.esm"), "there" => Mine(game), _ => New(game) };
        string[] asNew = what == "name" ? ["--as-new", "--prefix", "N_"] : [];
        var (code, stdout, stderr) = ExeTests.RunSplit(["copy", Path.Combine(game.Data, "Mod.esm"), "--record", "Mod_K1", "--into", into, "--out", file, "--data", game.Data, .. asNew]);
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: REFUSED (" + reason, ExeTests.ResultLine(stdout));
        if (what == "there") Assert.Contains("already exists, and copy never overwrites a file", stdout);
        else Assert.False(File.Exists(file));
        Assert.Equal(before, File.ReadAllBytes(Mine(game)));
    }

    /// <summary>An error the target has already isn't the copy's, also when the target's numbers change.</summary>
    [Fact]
    public void The_targets_own_errors_are_not_new()
    {
        using var game = Made();
        game.Mod("Mine.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            b.Mod.MiscItems.AddNew("T_Broken").Keywords = [Keyword("000999:Mine.esm")];
        });
        var (code, stdout, stderr) = Into(game, "--record", "M_Sword");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("proof check: passed: no new ERROR (1 in all", stdout);
    }

    /// <summary>A write that goes wrong in the target's records or header is found.</summary>
    [Theory]
    [InlineData("value", true, "MISC T_Misc [000803:Mine.esm]'s DATA field changed in more than the numbers of its links")]
    [InlineData("value", false, "MISC T_Misc [000803:Mine.esm] changed in Value, and no copied record touches it")]
    [InlineData("unlisted link", true, "MISC T_Misc [000803:Mine.esm]'s DSDL field links to another record in the new file")]
    [InlineData("author", false, "the header's CNAM field changed")]
    public void A_bad_write_in_the_target_is_not_kept(string what, bool moves, string reason)
    {
        using var game = Made();
        Target(game, masters: moves ? null : ["Mod.esm"]);
        EditProof.CorruptForTest = bytes =>
        {
            if (what == "author") { bytes[bytes.AsSpan().IndexOf("CNAM"u8) + 6]++; return bytes; }
            var path = Path.Combine(game.Dir, "bad.esm");
            File.WriteAllBytes(path, bytes);
            var raw = RawPlugin.Read(path);
            var r = raw.Records().Single(r => PatchLinksTests.Edid(r) == "T_Misc");
            var fields = r.Subrecords();
            // DSDL as it was: 01 is Mod.esm now
            if (what == "value") fields.Single(f => f.Sig == "DATA").Data[0]++; else Id(0x01000802).CopyTo(fields.Single(f => f.Sig == "DSDL").Data, 0);
            raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r.WithSubrecords(fields) });
            raw.Write(path);
            return File.ReadAllBytes(path);
        };
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = CopyCommand.Run(Args(game, "--record", "M_Sword", "--into", Mine(game)), "0", "", stdout, stderr);
            Assert.True(code == 1, stdout.ToString() + stderr);
            Assert.Contains(reason, stdout.ToString().Split('\n').Single(l => l.StartsWith("proof diff: FAILED: ")));
            Assert.Contains("Mod.esm and Mine.esm are unchanged.", stdout.ToString());
            Assert.False(File.Exists(New(game)));
            Assert.DoesNotContain(Directory.GetDirectories(game.Dir), d => d.Contains(".tmp-"));
        }
        finally { EditProof.CorruptForTest = null; }
    }
}
