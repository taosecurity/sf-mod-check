// The release command's voice-file check (0.18.0, GAPS G14), on made-up plugins and archives.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using Xunit;

namespace SfModCheck.Tests;

public class ReleaseVoiceTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false };

    static DialogResponses Info(StarfieldMod mod, DialogTopic topic, string edid, params uint[] numbers)
    {
        var i = new DialogResponses(mod) { EditorID = edid };
        foreach (var n in numbers) i.Responses.Add(new DialogResponse { WEMFile = n });
        topic.Responses.Add(i);
        return i;
    }

    static ConditionFloat IsId(INpcGetter npc)
    {
        var d = new GetIsIDConditionData();
        d.FirstParameter.Link.SetTo(npc.FormKey);
        return new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1, Data = d };
    }

    static ConditionFloat IsVoiceType(FormKey vtOrList)
    {
        var d = new GetIsVoiceTypeConditionData();
        d.VoiceTypeOrList.Link.SetTo(vtOrList);
        return new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1, Data = d };
    }

    /// <summary>A light plugin with two voice types, an NPC, a form list of both voice types and these lines:
    /// RV_Complete (GetIsID on the NPC, voice type A, 00000101), RV_MissingB (GetIsVoiceType on the list, 00000102),
    /// RV_NoFile (no condition, 00000103), RV_Player (a player line, 00000104), RV_NoFace (no condition, 00000105),
    /// RV_Header (no responses) and RV_Shared (a SharedDialog link, 00000106).</summary>
    static string WritePlugin(string dir, string name = "RvTest.esm", bool complete = false, uint first = 0x101)
    {
        Directory.CreateDirectory(dir);
        var mod = Plugin.New(name, PluginStyle.Light, "test", "release voice test");
        var a = mod.VoiceTypes.AddNew("RvVoiceA");
        var b = mod.VoiceTypes.AddNew("RvVoiceB");
        var npc = mod.Npcs.AddNew("RvNpc");
        npc.Voice.SetTo(a);
        var list = mod.FormLists.AddNew("RvVoices");
        list.Items.Add(a.ToLink<IStarfieldMajorRecordGetter>());
        list.Items.Add(b.ToLink<IStarfieldMajorRecordGetter>());
        var quest = mod.Quests.AddNew("RvQuest");
        DialogTopic Topic(string edid)
        {
            var t = new DialogTopic(mod) { EditorID = edid, Quest = quest.ToLink<IQuestGetter>() };
            quest.DialogTopics.Add(t);
            return t;
        }
        var topic = Topic("RvTopic");
        Info(mod, topic, "RV_Complete", first).Conditions.Add(IsId(npc));
        if (!complete)
        {
            Info(mod, topic, "RV_MissingB", 0x102).Conditions.Add(IsVoiceType(list.FormKey));
            Info(mod, topic, "RV_NoFile", 0x103);
            Info(mod, topic, "RV_NoFace", 0x105);
            var shared = Info(mod, topic, "RV_Shared", 0x106);
            shared.SharedDialog.SetTo(Info(mod, topic, "RV_SharedTarget").FormKey);
            Info(mod, topic, "RV_Header");
            var ptopic = Topic("RvPlayerTopic");
            Info(mod, ptopic, "RV_Player", 0x104);
            var scene = new Scene(mod) { EditorID = "RvScene", Quest = quest.ToNullableLink<IQuestGetter>() };
            quest.Scenes.Add(scene);
            scene.Actions = [new DialogueSceneAction { AliasID = -2, Topic = ptopic.ToNullableLink<IDialogTopicGetter>() }];
        }
        using (var g = new GameData(dir)) PluginWriter.Write(mod, dir, g, NoGap);
        return Path.Combine(dir, name);
    }

    static string Data(Sandbox s)
    {
        var data = s.Sub("Data");
        ReleaseNeedsTests.Write(data, "Starfield.esm", (_, _) => { });
        return data;
    }

    [Fact]
    public void A_missing_voice_type_and_a_line_with_no_file_warn_and_player_header_and_shared_lines_are_skipped()
    {
        using var s = new Sandbox();
        var data = Data(s);
        var pkg = s.Sub("RvTest");
        WritePlugin(pkg);
        File.WriteAllBytes(Path.Combine(pkg, "RvTest - Voices_en.ba2"), AssetsTests.Ba2("GNRL",
            "sound\\voice\\rvtest.esm\\rvvoicea\\00000101.wem", "sound\\voice\\rvtest.esm\\rvvoicea\\00000101.ffxanim",
            "sound\\voice\\rvtest.esm\\rvvoicea\\00000102.wem", "sound\\voice\\rvtest.esm\\rvvoicea\\00000102.ffxanim",
            "sound\\voice\\rvtest.esm\\rvvoiceb\\00000105.wem"));
        var f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s, pkg, data)).ToList();
        var list = ReleaseNeedsTests.List(f);
        var warn = f.Where(x => x.Level == Level.Warning).ToList();
        Assert.True(warn.Count == 2, list);
        Assert.All(warn, x => Assert.Equal("voice-missing", x.Rule));
        Assert.Contains(warn, x => x.Text.Contains("RV_MissingB") && x.Text.Contains("voice type rvvoiceb") &&
                                   x.Text.Contains("sound\\voice\\rvtest.esm\\rvvoiceb\\00000102.wem") && x.Text.Contains("RvTest - Voices_en.ba2"));
        Assert.Contains(warn, x => x.Text.Contains("RV_NoFile") && x.Text.Contains("00000103.wem") && x.Text.Contains("silent in every voice"));
        Assert.DoesNotContain(f, x => x.Text.Contains("RV_Complete") || x.Text.Contains("RV_Player") || x.Text.Contains("RV_Header") || x.Text.Contains("RV_Shared"));
        Assert.Contains(f, x => x.Level == Level.Note && x.Text.Contains("no .ffxanim") && x.Text.Contains("rvvoiceb\\00000105.ffxanim"));
    }

    // 0.36.1: the PC game doesn't load a console archive, so its voice files don't count for PC
    [Theory]
    [InlineData("RvTest - Main_xbox.ba2", "RvTest - Voices_en.ba2")]
    [InlineData("RvTest - Voices_en_xbox.ba2", "its loose files and archives")]
    [InlineData("RvTest - Main_xbox.ba2", "its loose files and archives")]
    [InlineData("RvTest - Main_ps.ba2", "its loose files and archives")]
    public void A_voice_file_that_only_a_console_archive_holds_is_missing_on_pc(string console, string label)
    {
        using var s = new Sandbox();
        var data = Data(s);
        var pkg = s.Sub("RvTest");
        WritePlugin(pkg, complete: true);
        string[] all = ["sound\\voice\\rvtest.esm\\rvvoicea\\00000101.wem", "sound\\voice\\rvtest.esm\\rvvoicea\\00000101.ffxanim"];
        File.WriteAllBytes(Path.Combine(pkg, console), AssetsTests.Ba2("GNRL", all));
        if (label.EndsWith(".ba2")) File.WriteAllBytes(Path.Combine(pkg, label), AssetsTests.Ba2("GNRL", "sound\\voice\\rvtest.esm\\rvvoicea\\00000999.wem"));
        var f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s, pkg, data)).ToList();
        var warn = Assert.Single(f, x => x.Level == Level.Warning);
        Assert.True(warn.Text.Contains("RV_Complete") && warn.Text.Contains(label), ReleaseNeedsTests.List(f));
        Assert.Contains($"; only in {console}, which the PC game doesn't load)", warn.Text);
        // the ordinary case beside it: the PC archive holds the voice too
        using var s2 = new Sandbox();
        data = Data(s2);
        pkg = s2.Sub("RvTest");
        WritePlugin(pkg, complete: true);
        foreach (var a in new[] { console, "RvTest - Main.ba2" }) File.WriteAllBytes(Path.Combine(pkg, a), AssetsTests.Ba2("GNRL", all));
        f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s2, pkg, data)).ToList();
        Assert.True(f.Count > 0 && f.All(x => x.Level == Level.Note && !x.Text.Contains("only in")), ReleaseNeedsTests.List(f));
    }

    // 0.36.1 code review: a console voice archive is judged with the other archives of its own platform, not with the PC's
    [Theory]
    [InlineData("RvTest - Voices_en.ba2", "RvTest - Main_xbox.ba2", false)]
    [InlineData("RvTest - Main.ba2", "RvTest - Main_xbox.ba2", false)]
    [InlineData("RvTest - Main.ba2", "RvTest - Main_ps.ba2", true)]
    [InlineData("RvTest - Main.ba2", null, true)]
    public void A_console_voice_archive_counts_its_own_platforms_other_archives(string pc, string? console, bool missing)
    {
        using var s = new Sandbox();
        var data = Data(s);
        var pkg = s.Sub("RvTest");
        WritePlugin(pkg, complete: true);
        string[] all = ["sound\\voice\\rvtest.esm\\rvvoicea\\00000101.wem", "sound\\voice\\rvtest.esm\\rvvoicea\\00000101.ffxanim"];
        foreach (var a in new[] { pc, console }.OfType<string>()) File.WriteAllBytes(Path.Combine(pkg, a), AssetsTests.Ba2("GNRL", all));
        File.WriteAllBytes(Path.Combine(pkg, "RvTest - Voices_en_xbox.ba2"), AssetsTests.Ba2("GNRL", "sound\\voice\\rvtest.esm\\rvvoicea\\00000999.wem"));
        var f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s, pkg, data)).ToList();
        var warn = f.Where(x => x.Level == Level.Warning).ToList();
        Assert.True(warn.Count == (missing ? 1 : 0), ReleaseNeedsTests.List(f));
        Assert.All(warn, x => Assert.Contains("in RvTest - Voices_en_xbox.ba2 (expected ", x.Text));
    }

    [Fact]
    public void A_line_with_no_named_speaker_names_the_console_archive_too_unless_a_pc_archive_of_another_language_has_the_file()
    {
        using var s = new Sandbox();
        var data = Data(s);
        var pkg = s.Sub("RvTest");
        WritePlugin(pkg);
        string[] files = ["sound\\voice\\rvtest.esm\\rvvoicea\\00000103.wem", "sound\\voice\\rvtest.esm\\rvvoicea\\00000105.wem"];
        File.WriteAllBytes(Path.Combine(pkg, "RvTest - Main_xbox.ba2"), AssetsTests.Ba2("GNRL", files));
        File.WriteAllBytes(Path.Combine(pkg, "RvTest - Voices_de.ba2"), AssetsTests.Ba2("GNRL", files[0]));
        File.WriteAllBytes(Path.Combine(pkg, "RvTest - Voices_en.ba2"), AssetsTests.Ba2("GNRL", "sound\\voice\\rvtest.esm\\rvvoicea\\00000999.wem"));
        var f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s, pkg, data)).Where(x => x.Text.Contains("in RvTest - Voices_en.ba2")).ToList();
        Assert.Contains(f, x => x.Text.Contains("RV_NoFace") && x.Text.Contains("in RvTest - Voices_en.ba2; only in RvTest - Main_xbox.ba2, which the PC game doesn't load, so the line is silent"));
        Assert.Contains(f, x => x.Text.Contains("RV_NoFile") && !x.Text.Contains("only in"));   // Voices_de.ba2 has it
    }

    // 0.18.0 code review round 2: a GetIsID speaker with no voice type of its own (a template voice) isn't dropped
    // without a word: one NOTE names the line
    [Fact]
    public void A_speaker_with_no_voice_type_of_its_own_gets_a_note()
    {
        using var s = new Sandbox();
        var data = Data(s);
        var pkg = s.Sub("RvTpl");
        Directory.CreateDirectory(pkg);
        var mod = Plugin.New("RvTpl.esm", PluginStyle.Light, "test", "release voice test");
        var a = mod.VoiceTypes.AddNew("RvVoiceA");
        var voiced = mod.Npcs.AddNew("RvVoiced");
        voiced.Voice.SetTo(a);
        var templated = mod.Npcs.AddNew("RvTemplated");   // no voice type of its own
        var quest = mod.Quests.AddNew("RvQuest");
        var topic = new DialogTopic(mod) { EditorID = "RvTopic", Quest = quest.ToLink<IQuestGetter>() };
        quest.DialogTopics.Add(topic);
        var info = Info(mod, topic, "RV_Both", 0x101);
        info.Conditions.Add(IsId(voiced));
        info.Conditions.Add(IsId(templated));
        using (var g = new GameData(pkg)) PluginWriter.Write(mod, pkg, g, NoGap);
        File.WriteAllBytes(Path.Combine(pkg, "RvTpl - Voices_en.ba2"), AssetsTests.Ba2("GNRL",
            "sound\\voice\\rvtpl.esm\\rvvoicea\\00000101.wem", "sound\\voice\\rvtpl.esm\\rvvoicea\\00000101.ffxanim"));
        var f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s, pkg, data)).ToList();
        var list = ReleaseNeedsTests.List(f);
        Assert.True(f.All(x => x.Level == Level.Note), list);
        Assert.Contains(f, x => x.Text.Contains("1 dialogue line with a GetIsID speaker that has no voice type of its own") && x.Text.Contains("RV_Both"));
    }

    [Fact]
    public void A_complete_mod_gets_one_clean_note_and_loose_files_count()
    {
        using var s = new Sandbox();
        var data = Data(s);
        var pkg = s.Sub("RvDone");
        WritePlugin(pkg, "RvDone.esm", complete: true);
        var dir = Path.Combine(pkg, "Sound", "Voice", "RvDone.esm", "RvVoiceA");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "00000101.wem"), new byte[4]);
        File.WriteAllBytes(Path.Combine(dir, "00000101.ffxanim"), new byte[4]);
        var f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s, pkg, data)).ToList();
        var n = Assert.Single(f);
        Assert.True(n.Level == Level.Note && n.Text.Contains("1 voiced dialogue response checked, every one has its voice file"), ReleaseNeedsTests.List(f));
    }

    [Fact]
    public void The_file_name_uses_the_low_24_bits_and_loose_files_under_a_Data_folder_count()
    {
        using var s = new Sandbox();
        var data = Data(s);
        var pkg = s.Sub("RvTop");
        var inner = Path.Combine(pkg, "Data");
        WritePlugin(inner, "RvTop.esm", complete: true, first: 0x02000101);   // top byte 02, as a plugin made at load index 2 has
        var dir = Path.Combine(inner, "Sound", "Voice", "RvTop.esm", "RvVoiceA");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "00000101.wem"), new byte[4]);
        File.WriteAllBytes(Path.Combine(dir, "00000101.ffxanim"), new byte[4]);
        var f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s, pkg, data)).ToList();
        var n = Assert.Single(f);
        Assert.True(n.Level == Level.Note && n.Text.Contains("every one has its voice file"), ReleaseNeedsTests.List(f));
    }

    [Fact]
    public void A_file_named_by_the_whole_number_warns_with_the_name_the_game_uses()
    {
        using var s = new Sandbox();
        var data = Data(s);
        var pkg = s.Sub("RvFull");
        WritePlugin(pkg, "RvFull.esm", complete: true, first: 0x01000101);
        File.WriteAllBytes(Path.Combine(pkg, "RvFull - Voices_en.ba2"), AssetsTests.Ba2("GNRL",
            "sound\\voice\\rvfull.esm\\rvvoicea\\01000101.wem", "sound\\voice\\rvfull.esm\\rvvoicea\\01000101.ffxanim"));
        var f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s, pkg, data)).ToList();
        var w = Assert.Single(f, x => x.Level == Level.Warning);
        Assert.True(w.Text.Contains("expected sound\\voice\\rvfull.esm\\rvvoicea\\00000101.wem") && w.Text.Contains("a file named 01000101.wem is there") &&
                    w.Text.Contains("rename it and its .ffxanim to 00000101"), ReleaseNeedsTests.List(f));
    }

    [Fact]
    public void Dialogue_with_no_voice_files_at_all_is_one_note_not_a_warning_per_line()
    {
        using var s = new Sandbox();
        var data = Data(s);
        var pkg = s.Sub("RvSilent");
        WritePlugin(pkg, "RvSilent.esm");
        var f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s, pkg, data)).ToList();
        var n = Assert.Single(f);
        Assert.True(n.Level == Level.Note && n.Rule == "voice-missing" && n.Text.Contains("no voice files") && n.Text.Contains("4 voiced dialogue responses"),
            ReleaseNeedsTests.List(f));
    }

    // 0.18.0 code review round 1: with a (light) master missing, the plugin's own lines can't be told from the
    // master's, so the check is skipped with one NOTE instead of quietly checking nothing
    [Fact]
    public void A_missing_master_skips_the_check_with_a_note()
    {
        using var s = new Sandbox();
        var data = Data(s);
        var pkg = s.Sub("RvChild");
        var master = Plugin.New("RvMaster.esm", PluginStyle.Light, "test", "release voice test master");
        var vt = master.VoiceTypes.AddNew("RvMasterVoice");
        using (var g = new GameData(pkg)) PluginWriter.Write(master, pkg, g, NoGap);
        var mod = Plugin.New("RvChild.esm", PluginStyle.Light, "test", "release voice test child");
        var npc = mod.Npcs.AddNew("RvChildNpc");
        npc.Voice.SetTo(vt);
        var quest = mod.Quests.AddNew("RvChildQuest");
        var topic = new DialogTopic(mod) { EditorID = "RvChildTopic", Quest = quest.ToLink<IQuestGetter>() };
        quest.DialogTopics.Add(topic);
        Info(mod, topic, "RV_ChildLine", 0x201).Conditions.Add(IsId(npc));
        using (var g = new GameData(pkg)) { Assert.NotNull(g.TryOpen("RvMaster.esm")); PluginWriter.Write(mod, pkg, g, NoGap); }
        Assert.Contains("RvMaster.esm", GameData.HeaderMasters(Path.Combine(pkg, "RvChild.esm")));
        File.Move(Path.Combine(pkg, "RvMaster.esm"), Path.Combine(s.Sub("Elsewhere"), "RvMaster.esm"));   // now not installed
        var f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s, pkg, data)).ToList();
        var n = Assert.Single(f);
        Assert.True(n.Level == Level.Note && n.Rule == "voice-missing" && n.Text.Contains("a master isn't installed"), ReleaseNeedsTests.List(f));
    }

    [Fact]
    public void Each_voice_language_is_checked_on_its_own_and_warnings_are_capped()
    {
        using var s = new Sandbox();
        var data = Data(s);
        var pkg = s.Sub("RvLang");
        WritePlugin(pkg, "RvLang.esm");
        string[] all = ["rvvoicea\\00000101", "rvvoicea\\00000102", "rvvoiceb\\00000102", "rvvoicea\\00000103", "rvvoicea\\00000105"];
        File.WriteAllBytes(Path.Combine(pkg, "RvLang - Voices_en.ba2"), AssetsTests.Ba2("GNRL",
            all.SelectMany(x => new[] { $"sound\\voice\\rvlang.esm\\{x}.wem", $"sound\\voice\\rvlang.esm\\{x}.ffxanim" }).ToArray()));
        File.WriteAllBytes(Path.Combine(pkg, "RvLang - Voices_de.ba2"), AssetsTests.Ba2("GNRL", "sound\\voice\\rvlang.esm\\rvvoicea\\00000101.wem"));
        var old = ReleaseVoice.MaxWarnings;
        ReleaseVoice.MaxWarnings = 2;
        try
        {
            var f = ReleaseVoice.Run(ReleaseNeedsTests.Context(s, pkg, data)).ToList();
            var list = ReleaseNeedsTests.List(f);
            Assert.True(f.Count(x => x.Level == Level.Warning && x.Text.Contains("Voices_en")) == 0, list);
            Assert.Contains(f, x => x.Level == Level.Note && x.Text.Contains("RvLang - Voices_en.ba2: 4 voiced dialogue responses checked"));
            var de = f.Where(x => x.Level == Level.Warning && x.Text.Contains("Voices_de")).ToList();
            Assert.True(de.Count == 3, list);   // 2 lines and "2 more voice files missing"
            Assert.Contains(de, x => x.Text.Contains("2 more voice files missing"));
        }
        finally { ReleaseVoice.MaxWarnings = old; }
    }
}
