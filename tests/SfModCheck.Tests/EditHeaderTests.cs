// `edit --rebuild-onam`, `--set-medium` and `--clear-medium` (0.41.0): the header's ONAM list and the plugin's type. First shown on official and
// published plugins; made-up plugins only here (EditFormIdsTests.Mod and CopyCommandTests.World).
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.EditFormIdsTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class EditHeaderTests
{
    /// <summary>Gives the input this ONAM list, or none.</summary>
    static void SetOnam(Game game, params uint[] numbers)
    {
        var bytes = File.ReadAllBytes(Input(game));
        var size = 24 + BitConverter.ToInt32(bytes, 4);
        var fields = Subrecords.Parse(bytes.AsSpan(24, size - 24), out _).Where(f => f.Type != "ONAM").ToList();
        if (numbers.Length > 0) fields.Insert(fields.FindLastIndex(f => f.Type is "MAST" or "DATA") + 1, ("ONAM", [.. numbers.SelectMany(n => Id(n))]));
        File.WriteAllBytes(Input(game), [.. Clean.PackHeader(bytes.AsSpan(0, 24).ToArray(), fields), .. bytes.AsSpan(size)]);
    }

    static uint[] Numbers(Game game, params string[] records) => [.. records.Select(r => Record(Input(game), r).FormId).Order()];

    static void Refused(Game game, string reason, string fix, params string[] args)
    {
        var (code, stdout, stderr) = Edit(game, args);
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: REFUSED (" + reason, stdout);
        Assert.Contains(fix, stderr);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>A lost list comes back as it was, byte for byte.</summary>
    [Fact]
    public void A_lost_ONAM_list_comes_back()
    {
        using var game = World();
        var before = File.ReadAllBytes(Input(game));
        SetOnam(game);
        Assert.NotEqual(before.Length, File.ReadAllBytes(Input(game)).Length);
        Assert.Contains("edit rebuild-onam: the header's ONAM list names the 3 records that belong in it (2 REFR, 1 NAVM); 3 added, 0 taken out", Ok(game, "--rebuild-onam"));
        Assert.Equal(before, File.ReadAllBytes(New(game)));
    }

    /// <summary>What doesn't belong in the list goes: an own record, one the plugin doesn't hold, one listed twice.</summary>
    [Fact]
    public void A_wrong_ONAM_list_is_put_right()
    {
        using var game = World();
        var right = Numbers(game, "B_Ref", "B_FarRef", "B_Navm");
        SetOnam(game, right[2], right[1], right[1], 0x00ABCDEF, Record(Input(game), "M_Ref").FormId);
        Assert.Contains("; 1 added, 3 taken out", Ok(game, "--rebuild-onam", "--set-medium", "--rename-editorids", "M_=N_"));
        Assert.Equal("B_FarRef B_Navm B_Ref", Header(game).Onam);
        Assert.Equal(Style.Medium, RawHeader.Read(New(game))!.Style);
    }

    /// <summary>The Creation Kit's lists aren't sorted; the new one is, also when only one entry was missing.</summary>
    [Fact]
    public void An_ONAM_list_that_lacks_one_is_sorted()
    {
        using var game = World();
        var before = File.ReadAllBytes(Input(game));
        var right = Numbers(game, "B_Ref", "B_FarRef", "B_Navm");
        SetOnam(game, right[2], right[0]);
        Assert.Contains("; 1 added, 0 taken out", Ok(game, "--rebuild-onam"));
        Assert.Equal(before, File.ReadAllBytes(New(game)));
    }

    /// <summary>A list in which nothing belongs any more goes away.</summary>
    [Fact]
    public void An_ONAM_list_without_a_reason_goes()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        SetOnam(game, 0x00ABCDEF);
        Assert.Contains("the header has no ONAM list any more, because no record of the plugin belongs in one; 0 added, 1 taken out", OkWithRef(game));
        Assert.DoesNotContain(RawPlugin.Read(New(game)).Header.Subrecords(), f => f.Sig == "ONAM");
    }

    /// <summary>Mod.esm changes B_Ref, which is made persistent first: such a record isn't listed.</summary>
    static string OkWithRef(Game game)
    {
        var bytes = File.ReadAllBytes(Input(game));
        bytes[bytes.AsSpan().IndexOf("B_Ref"u8) - 6 - 24 + 8 + 1] |= 4;
        File.WriteAllBytes(Input(game), bytes);
        return Ok(game, "--rebuild-onam");
    }

    [Theory]
    [InlineData("right", "Mod.esm's ONAM list is right already: it names the 3 records that belong in it.")]
    [InlineData("order", "Mod.esm's ONAM list is right already: it names the 3 records that belong in it.")]
    [InlineData("plugin", "Mod.esm isn't flagged as a master, and only a master-flagged plugin needs an ONAM list.")]
    [InlineData("none", "Mod.esm changes no record of a master that belongs in an ONAM list, and it has no list.")]
    public void No_ONAM_list_to_rebuild(string what, string reason)
    {
        using var game = what == "none" ? new Game() : World();
        if (what == "none") game.Mod("Mod.esm", PluginStyle.Full, b => b.Fill(2));
        if (what == "order") SetOnam(game, [.. Numbers(game, "B_Ref", "B_FarRef", "B_Navm").Reverse()]);
        if (what == "plugin") { var bytes = File.ReadAllBytes(Input(game)); bytes[8] &= 0xFE; File.WriteAllBytes(Input(game), bytes); }
        Refused(game, reason, "Leave out --rebuild-onam.", "--rebuild-onam");
    }

    [Fact]
    public void A_bad_ONAM_list_is_not_kept()
    {
        using var game = World();
        SetOnam(game);
        EditProof.CorruptForTest = bytes => { bytes[bytes.AsSpan().IndexOf("ONAM"u8) + 6 + 1]++; return bytes; };
        try
        {
            var (code, stdout, _) = Edit(game, "--rebuild-onam");
            Assert.Equal(1, code);
            Assert.Contains("proof diff: FAILED: the header's ONAM ", stdout);
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>Only the flag changes; the records keep the full form, as a published medium plugin has them.</summary>
    [Fact]
    public void The_medium_flag_is_set_and_cleared()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x8001, 0x802, 0x803, 0x9804, 0xFFFF);
        var stdout = Ok(game, "--set-medium");
        Assert.Contains("edit set-medium: type: full -> medium", stdout);
        Assert.Contains("WARNING: the game counts full, medium and light masters apart, so in a plugin that has Mod.esm as a master, FormIDs name other records once Mod.esm is a medium plugin and not a full one.", stdout);
        Assert.Contains("; 1 warning about the new type; ", stdout);
        var (before, after) = (File.ReadAllBytes(Input(game)), File.ReadAllBytes(New(game)));
        Assert.Equal(0x401u, BitConverter.ToUInt32(after, 8));
        BitConverter.GetBytes(BitConverter.ToUInt32(before, 8)).CopyTo(after, 8);
        Assert.Equal(before, after);

        File.Move(New(game), Input(game), overwrite: true);
        Assert.Contains("edit clear-medium: type: medium -> full; its FormIDs were written as a full plugin's already", Ok(game, "--clear-medium"));
        Assert.Equal(before, File.ReadAllBytes(New(game)));
    }

    /// <summary>A medium plugin with its records in the medium form, as the Creation Kit writes it, gets the full form everywhere.</summary>
    [Fact]
    public void Clearing_the_medium_flag_writes_every_number_in_the_full_form()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Medium, 0x800, 0x8001, 0x802, 0x803, 0x9804, 0xFFFF);
        Assert.Contains("type: medium -> full; 8 record IDs and 6 links are written as a full plugin's now", Ok(game, "--clear-medium"));
        Assert.Equal(new[] { 0x800, 0x8001, 0x802, 0x803, 0x9804, 0xFFFF }.Select((id, i) => $"K{i} 01{id:X6}"), Keywords(New(game)));
        Assert.Equal(All, Links(New(game)));
        Assert.Equal((Style.Full, 1u), (RawHeader.Read(New(game))!.Style, BitConverter.ToUInt32(File.ReadAllBytes(New(game)), 8)));
        Assert.DoesNotContain(Records(New(game)), r => r.FormId >> 24 == 0xFD);
    }

    /// <summary>A line's voice file number in the medium form, as the Creation Kit writes it, names the plugin's own file only while it has no medium master.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    public void Voice_file_numbers_get_the_full_form_too(PluginStyle master)
    {
        using var game = Voiced(master);
        if (master == PluginStyle.Medium) { Refused(game, "INFO M_Line [", "sf-mod-check can't clear the medium flag of this plugin yet.", "--clear-medium"); return; }
        Assert.Contains("; 1 voice file number has the new place of its plugin", Ok(game, "--clear-medium"));
        Assert.Equal(0x03000801u, VoiceOf(New(game)));
    }

    /// <summary>With every other edit it stays as it is, and the proof takes that. First seen on SFBGS003.esm.</summary>
    [Theory]
    [InlineData("--add-master", "More.esm")]
    [InlineData("--sort-masters")]
    [InlineData("--drop-master", "Extra.esm")]
    [InlineData("--change-id", "M_Line=000900")]
    [InlineData("--renumber", "001000")]
    [InlineData("--compact", "light")]
    public void Voice_file_numbers_in_the_medium_form_stay(params string[] args)
    {
        using var game = Voiced(PluginStyle.Full);
        Ok(game, args);
        Assert.Equal(0xFD000801u, VoiceOf(New(game)));
    }

    static uint VoiceOf(string plugin) => BitConverter.ToUInt32(HiddenLinksTests.Field(plugin, "M_Line", "TRDA"), HiddenNumbers.VoiceAt);

    /// <summary>A medium plugin with a line whose voice file number is in the medium form, a master that comes before its own, and an ID that a light plugin can't have.</summary>
    static Game Voiced(PluginStyle master)
    {
        var game = new Game();
        game.Mod("Other.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("More.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Extra.esm", master, b => b.Fill(1), ["Other.esm"]);
        game.Mod("Mod.esm", PluginStyle.Medium, b =>
        {
            b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, 0x8001), StarfieldRelease.Starfield) { EditorID = "M_High" });
            var quest = b.Mod.Quests.AddNew("M_Quest");
            var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink<IQuestGetter>() };
            topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = "M_Line" });
            quest.DialogTopics.Add(topic);
        }, ["Extra.esm", "Other.esm"], ("M_Line", "TRDA", _ => [.. Id(0), .. Id(0xFD000801), .. Id(0), .. Id(0)]));
        return game;
    }

    /// <summary>A copy of the input with its extension in capitals.</summary>
    static string Capital(Game game)
    {
        var path = Path.Combine(game.Dir, "Mod.ESM");
        File.Copy(Input(game), path);
        return path;
    }

    /// <summary>The flag needs IDs in its range also when the same run gives them and the file's extension is in capitals.</summary>
    [Theory]
    [InlineData("--set-light", "012000", "000800 to 000FFF")]
    [InlineData("--set-medium", "012000", "000800 to 00FFFF")]
    public void New_IDs_outside_the_range_are_refused_whatever_the_extension(string flag, string from, string range)
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        var capital = Capital(game);
        foreach (var input in new[] { Input(game), capital })
        {
            var (code, stdout, stderr) = EditMastersTests.EditFile(game, input, New(game), "--renumber", from, flag);
            Assert.True(code == 2, stdout + stderr);
            Assert.Contains($"own records with an ID outside {range} (the first is ", stdout);
        }
    }

    /// <summary>The other new options take a plugin with such a name too.</summary>
    [Fact]
    public void An_extension_in_capitals_changes_nothing()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Medium, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        var capital = Capital(game);
        foreach (var args in new[] { new[] { "--change-id", "K4=000850" }, ["--change-id", "K4=0ABCDE:Base.esm"], ["--clear-medium"], ["--renumber", "001000"] })
        {
            foreach (var (input, output) in new[] { (Input(game), "Small.esm"), (capital, "Capital.esm") })
            {
                File.Delete(Path.Combine(game.Dir, output));
                var (code, stdout, stderr) = EditMastersTests.EditFile(game, input, Path.Combine(game.Dir, output), args);
                Assert.True(code == 0, stdout + stderr);
            }
            Assert.Equal(File.ReadAllBytes(Path.Combine(game.Dir, "Small.esm")), File.ReadAllBytes(Path.Combine(game.Dir, "Capital.esm")));
        }
    }

    /// <summary>The RESULT line counts the warnings about old IDs and about the new type apart.</summary>
    [Fact]
    public void The_result_counts_each_kind_of_warning()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x20804, 0x805);
        var stdout = Ok(game, "--compact", "medium", "--set-medium");
        Assert.Contains("; 1 record renumbered; 1 warning about the old IDs; 1 warning about the new type; ", stdout);
        Assert.Equal(2, stdout.Split("WARNING: ").Length - 1);
    }

    [Fact]
    public void Clearing_the_medium_flag_keeps_groups_and_lists()
    {
        using var game = World(PluginStyle.Medium);
        Tnam(Input(game), Record(Input(game), "M_Scene").FormId);
        File.Copy(Input(game), New(game));
        var (layout, header) = (Layout(game), Header(game));
        File.Delete(New(game));
        Ok(game, "--clear-medium");
        Assert.Equal(layout, Layout(game));
        Assert.Equal(header, Header(game));
        Assert.Equal([0x88u, Record(New(game), "M_Scene").FormId], TnamOf(New(game)));
        Assert.Equal(2u, Record(New(game), "M_Scene").FormId >> 24);
    }

    [Fact]
    public void Compact_and_the_medium_flag_in_one_run()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x12345, 0x802, 0x803, 0x10000, 0xFFFF);
        var stdout = Ok(game, "--compact", "medium", "--set-medium");
        Assert.DoesNotContain("still a full one", stdout);
        Assert.Equal(Style.Medium, RawHeader.Read(New(game))!.Style);
        Assert.Equal(All, Links(New(game)));
    }

    [Theory]
    [InlineData("--set-medium", PluginStyle.Full, 0x10000, "Mod.esm has 1 own record with an ID outside 000800 to 00FFFF (the first is KYWD 010000), and a medium plugin can only hold those.", "or add --compact medium, which renumbers those records in the same run.")]
    [InlineData("--set-medium", PluginStyle.Medium, 0x900, "Mod.esm is already a medium plugin.", "--set-medium only turns a full plugin into a medium one; leave it out.")]
    [InlineData("--set-medium", PluginStyle.Light, 0x900, "Mod.esm is already a light plugin.", "--set-medium only turns a full plugin into a medium one: run edit with --clear-light first, then again on the new file with --set-medium.")]
    [InlineData("--set-light", PluginStyle.Medium, 0x900, "Mod.esm is already a medium plugin.", "--set-light only turns a full plugin into a light one: run edit with --clear-medium first, then again on the new file with --set-light.")]
    [InlineData("--set-light", PluginStyle.Light, 0x900, "Mod.esm is already a light plugin.", "--set-light only turns a full plugin into a light one; leave it out.")]
    [InlineData("--clear-medium", PluginStyle.Full, 0x900, "Mod.esm is a full plugin, not a medium one.", "Leave out --clear-medium.")]
    [InlineData("--clear-medium", PluginStyle.Medium, 0x123, "Mod.esm has 1 of its own records below 000800 (the first is 000123).", "sf-mod-check can't clear the medium flag of a plugin with records below 000800 yet.")]
    public void A_type_that_cant_be_had(string option, PluginStyle style, uint id, string reason, string fix)
    {
        using var game = new Game();
        game.Mod("Mod.esm", style, b => b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = "M_One" }));
        Refused(game, reason, fix, option);
    }

    /// <summary>The game loads every .esl as light.</summary>
    [Theory]
    [InlineData("--set-medium", PluginStyle.Full, "medium")]
    [InlineData("--clear-medium", PluginStyle.Medium, "full")]
    public void An_esl_name_is_refused(string option, PluginStyle style, string type)
    {
        using var game = new Game();
        game.Mod("Mod.esm", style, b => b.Fill(1));
        var (o, e) = (new StringWriter(), new StringWriter());
        Assert.Equal(2, EditCommand.Run([Input(game), "--out", Path.Combine(game.Dir, "New.esl"), "--data", game.Data, "--quiet", option], "9.9.9", "byline", o, e));
        Assert.Contains($"ends in .esl, which the game always loads as a light plugin, so the new file can't be a {type} one.", o.ToString());
    }

    [Theory]
    [InlineData("--set-medium --set-light", "--set-light and --set-medium don't go in one run: a plugin has one type, so use the one you want.")]
    [InlineData("--set-light --clear-medium", "--clear-medium and --set-light don't go in one run: run edit with --clear-medium first, then again on the new file with --set-light.")]
    [InlineData("--clear-medium --compact light", "--compact and --clear-medium don't go in one run: run edit with --clear-medium first, then again on the new file with --compact.")]
    [InlineData("--rebuild-onam --remove A", "--remove and --rebuild-onam don't go in one run: run edit with --remove first, then again on the new file with --rebuild-onam.")]
    [InlineData("--rebuild-onam --persistent on A", "--persistent and --rebuild-onam don't go in one run: run edit with --persistent first")]
    [InlineData("--rebuild-onam --type MISC --set Weight=2", "--rebuild-onam and --set don't go in one run")]
    public void What_cant_be_asked_for(string args, string message)
    {
        Assert.Null(EditCommand.Parse(["Mod.esm", "--out", "New.esm", .. args.Split(' ')], out var error, out _));
        Assert.StartsWith(message, error);
    }

    /// <summary>A flag that isn't written, and a link left in the medium form's place of another plugin, aren't kept.</summary>
    [Theory]
    [InlineData("--set-medium", PluginStyle.Full, "flag", "the new file's type isn't the one asked for (type: full -> medium)")]
    [InlineData("--clear-medium", PluginStyle.Medium, "flag", "")]
    [InlineData("--clear-medium", PluginStyle.Medium, "link", "KWDA field")]
    public void A_bad_write_is_not_kept(string option, PluginStyle style, string what, string reason)
    {
        using var game = EditFormIdsTests.Mod(style, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        EditProof.CorruptForTest = bytes =>
        {
            if (what == "flag") bytes[9] ^= 4;
            else bytes[bytes.AsSpan(bytes.AsSpan().IndexOf("B_Misc"u8)).IndexOf("KWDA"u8) + bytes.AsSpan().IndexOf("B_Misc"u8) + 6 + 8]++;
            return bytes;
        };
        try
        {
            var (code, stdout, stderr) = Edit(game, option);
            Assert.True(code == 1, stdout + stderr);
            Assert.Contains(reason, stdout.Split('\n').Single(l => l.StartsWith("proof diff: FAILED: ")));
        }
        finally { EditProof.CorruptForTest = null; }
    }
}
