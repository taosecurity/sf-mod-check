// 0.42.0: `check` passes over some faults in an official plugin, which it knows by its file name. An edit or a copy of one under another name
// was thrown away for a fault that the input has too. Made-up plugins with an official plugin's name.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class OfficialNameProofTests
{
    /// <summary>A quest with a scene of one part, a line that starts the scene at that part, and one that starts it at a part it doesn't have.</summary>
    static void Talk(Builder b, string prefix)
    {
        var quest = b.Mod.Quests.AddNew(prefix + "Quest");
        var scene = new Scene(b.Mod) { EditorID = prefix + "Scene", Quest = quest.ToNullableLink<IQuestGetter>() };
        scene.Phases.Add(new ScenePhase { Name = "OPENING" });
        quest.Scenes.Add(scene);
        var topic = new DialogTopic(b.Mod) { EditorID = prefix + "Topic", Quest = quest.ToLink<IQuestGetter>(), Category = DialogTopic.CategoryEnum.Scene, Subtype = DialogTopic.SubtypeEnum.Custom };
        foreach (var (line, part) in new[] { ("Bad", "5"), ("Good", "OPENING") })
        {
            var info = new DialogResponses(b.Mod) { EditorID = prefix + line, StartScenePhase = part };
            info.StartScene.SetTo(scene);
            info.Responses.Add(new DialogResponse { ResponseText = "Made-up line." });
            topic.Responses.Add(info);
        }
        quest.DialogTopics.Add(topic);
        var list = b.Mod.FormLists.AddNew(prefix + "List");
        list.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory("0009FF:Base.esm")));
    }

    static Game Made()
    {
        var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("sfta02.esm", PluginStyle.Full, b => Talk(b, "O_"));
        return game;
    }

    static (int Code, string Stdout, string Stderr) Edit(Game game, string output, params string[] args)
    {
        var made = Path.Combine(game.Dir, output);
        Directory.CreateDirectory(Path.GetDirectoryName(made)!);
        return EditMastersTests.EditFile(game, Path.Combine(game.Data, "sfta02.esm"), made, args);
    }

    [Theory]
    [InlineData("addm.esm", "no new ERROR (2 in all", "--add-master", "Extra.esm")]
    [InlineData("n/sfta02.esm", "no new ERROR (1 in all", "--add-master", "Extra.esm")]
    [InlineData("addm.esm", "no new ERROR (1 in all", "--fix-lists")]   // here the check that finds the entries is the proof's too
    public void An_official_plugins_old_fault_is_not_a_new_one(string output, string proof, params string[] args)
    {
        using var game = Made();
        var (code, stdout, stderr) = Edit(game, output, args);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("proof check: passed: " + proof, stdout);
        Assert.True(File.Exists(Path.Combine(game.Dir, output)));
    }

    /// <summary>Mutagen gives a plugin's own records a file name with the extension in small letters.</summary>
    [Fact]
    public void The_plugins_own_name_is_known_by_an_extension_in_capitals_too()
    {
        using var game = Made();
        var input = Path.Combine(Directory.CreateDirectory(Path.Combine(game.Dir, "in")).FullName, "sfta02.ESM");
        File.Copy(Path.Combine(game.Data, "sfta02.esm"), input);
        var (code, stdout, stderr) = EditMastersTests.EditFile(game, input, New(game), "--add-master", "Extra.esm");
        Assert.True(code == 0, stdout + stderr);
    }

    /// <summary>What check passes over in another official plugin's records stays so: the new file overrides them just the same.</summary>
    [Fact]
    public void Only_the_plugins_own_records_are_judged_as_a_mods()
    {
        using var game = Made();
        game.Mod("sfta03.esm", PluginStyle.Full, b =>
        {
            static FormKey Of(string id) => FormKey.Factory(id + ":sfta02.esm");
            var quest = new Quest(Of("000800"), StarfieldRelease.Starfield) { EditorID = "O_Quest" };
            var topic = new DialogTopic(Of("000802"), StarfieldRelease.Starfield) { EditorID = "O_Topic", Quest = quest.ToLink<IQuestGetter>(), Category = DialogTopic.CategoryEnum.Scene, Subtype = DialogTopic.SubtypeEnum.Custom };
            var line = new DialogResponses(Of("000803"), StarfieldRelease.Starfield) { EditorID = "O_Bad", StartScenePhase = "6" };
            line.StartScene.SetTo(Of("000801"));
            topic.Responses.Add(line);
            quest.DialogTopics.Add(topic);
            b.Mod.Quests.Add(quest);
            Talk(b, "T_");
        }, ["sfta02.esm"]);
        var found = EditProof.CheckErrors(Path.Combine(game.Data, "sfta03.esm"), game.Data, [game.Data], false, "New.esm").Where(e => e.StartsWith("scene-phase-missing"));
        Assert.Contains("T_Bad", Assert.Single(found));
        // under an official name nothing is judged as a mod's
        Assert.DoesNotContain(EditProof.CheckErrors(Path.Combine(game.Data, "sfta03.esm"), game.Data, [game.Data], false, "sfta04.esm"), e => e.StartsWith("scene-phase-missing"));
    }

    [Fact]
    public void A_new_fault_is_still_found()
    {
        using var game = Made();
        EditProof.CorruptForTest = bytes => { /* the line's: it comes before the scene */ "SOMEHOW"u8.CopyTo(bytes.AsSpan(bytes.AsSpan().IndexOf("OPENING"u8))); return bytes; };
        try
        {
            var (code, stdout, stderr) = Edit(game, "addm.esm", "--add-master", "Extra.esm");
            Assert.True(code == 1, stdout + stderr);
            Assert.True(stdout.Contains("proof check: FAILED: a new check ERROR: scene-phase-missing: O_Good [INFO:"), stdout);
        }
        finally { EditProof.CorruptForTest = null; }
        Assert.False(File.Exists(Path.Combine(game.Dir, "addm.esm")));
    }

    /// <summary>copy uses the same proof: for the plugin that the records come from, and for the one they go into.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_copy_of_an_official_line_or_into_an_official_plugin_keeps_the_old_fault(bool into)
    {
        using var game = Made();
        if (into) game.Mod("sfta03.esm", PluginStyle.Full, b => Talk(b, "T_"), ["Extra.esm"]);
        string[] args = into ? ["--record", "Extra_K0", "--into", Path.Combine(game.Data, "sfta03.esm")] : ["--record", "O_Topic", "--with-children", "--as-new", "--prefix", "N_"];
        var (code, stdout, stderr) = ExeTests.RunSplit(["copy", Path.Combine(game.Data, into ? "Extra.esm" : "sfta02.esm"), "--data", game.Data, "--out", New(game), "--quiet", .. args]);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"proof check: passed: no new ERROR ({(into ? 2 : 1)} in all", stdout);
    }
}
