// `edit --clear-light`, `--set-esm`, `--clear-esm`, `--set-author` and `--set-description` (0.43.0). First run on real mods and official
// plugins; made-up plugins only here (EditFormIdsTests.Mod and CopyCommandTests.World).
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.EditFormIdsTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class HeaderEditTests
{
    internal static void Refused(Game game, string reason, string fix, params string[] args)
    {
        var (code, stdout, stderr) = Edit(game, args);
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: REFUSED (" + reason, stdout);
        Assert.Contains(fix, stderr);
        Assert.False(File.Exists(New(game)));
    }

    static List<(string Type, byte[] Data)> Fields(string plugin) => CleanHeaderTests.Fields(File.ReadAllBytes(plugin));

    static string? Text(string plugin, string field) => Fields(plugin).Where(f => f.Type == field).Select(f => Encoding.Latin1.GetString(f.Data)).SingleOrDefault();
    static uint FlagsOf(string plugin) => RawHeader.Read(plugin)!.Flags;

    static void Change(Game game, Action<List<(string Type, byte[] Data)>> fields, uint? flags = null)
    {
        var bytes = Bytes.RewriteHeader(File.ReadAllBytes(Input(game)), fields);
        if (flags is { } f) BitConverter.GetBytes(f).CopyTo(bytes, 8);
        File.WriteAllBytes(Input(game), bytes);
    }

    /// <summary>The bytes after the header.</summary>
    static byte[] Records(string plugin) => File.ReadAllBytes(plugin) is var b ? b[(24 + BitConverter.ToInt32(b, 4))..] : [];

    [Fact]
    public void Clearing_the_light_flag_writes_every_number_in_the_full_form()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Light, 0x800, 0xA01, 0x802, 0x803, 0x904, 0xFFF);
        var stdout = Ok(game, "--clear-light");
        Assert.Contains("edit clear-light: type: light -> full; 8 record IDs and 6 links are written as a full plugin's now", stdout);
        Assert.Contains("WARNING: the game counts full, medium and light masters apart, so in a plugin that has Mod.esm as a master, FormIDs name other records once Mod.esm is a full plugin and not a light one.", stdout);
        Assert.Equal(new[] { 0x800, 0xA01, 0x802, 0x803, 0x904, 0xFFF }.Select((id, i) => $"K{i} 01{id:X6}"), Keywords(New(game)));
        Assert.Equal(All, Links(New(game)));
        Assert.Equal((Style.Full, 1u), (RawHeader.Read(New(game))!.Style, FlagsOf(New(game))));
        Assert.DoesNotContain(CopyCommandTests.Records(New(game)), r => r.FormId >> 24 == 0xFE);
    }

    /// <summary>A light plugin with its numbers in the full form, as the Creation Kit writes it, changes in its flag only.</summary>
    [Fact]
    public void The_light_flag_is_cleared_and_set()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        var before = File.ReadAllBytes(Input(game));
        Ok(game, "--set-light");
        File.Move(New(game), Input(game), overwrite: true);
        Assert.Contains("edit clear-light: type: light -> full; its FormIDs were written as a full plugin's already", Ok(game, "--clear-light"));
        Assert.Equal(before, File.ReadAllBytes(New(game)));
    }

    [Fact]
    public void Clearing_the_light_flag_keeps_groups_and_lists()
    {
        using var game = World(PluginStyle.Light);
        File.Copy(Input(game), New(game));
        var (layout, header) = (Layout(game), Header(game));
        File.Delete(New(game));
        Ok(game, "--clear-light", "--set-author", "Somebody");
        Assert.Equal(layout, Layout(game));
        Assert.Equal(header, Header(game));
        Assert.Equal("Somebody\0", Text(New(game), "CNAM"));
    }

    [Theory]
    [InlineData(PluginStyle.Full, 0x900, "Mod.esm is a full plugin, not a light one.", "Leave out --clear-light.")]
    [InlineData(PluginStyle.Medium, 0x900, "Mod.esm is a medium plugin, not a light one.", "Leave out --clear-light.")]
    [InlineData(PluginStyle.Light, 0x123, "Mod.esm has 1 of its own records below 000800 (the first is 000123).", "sf-mod-check can't clear the light flag of a plugin with records below 000800 yet.")]
    public void A_light_flag_that_cant_be_cleared(PluginStyle style, uint id, string reason, string fix)
    {
        using var game = new Game();
        game.Mod("Mod.esm", style, b => b.Mod.Keywords.Add(new Keyword(new(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = "M_One" }));
        Refused(game, reason, fix, "--clear-light");
    }

    /// <summary>A number that the type has no room for means another record once the plugin is a full one.</summary>
    [Theory]
    [InlineData("--clear-light", 0x1234, 0x101, "Mod.esm has a record 001234 of its own, and a light plugin holds 000800 to 000FFF.")]
    [InlineData("--clear-medium", 0x12345, 0x401, "Mod.esm has a record 012345 of its own, and a medium plugin holds 000800 to 00FFFF.")]
    public void A_record_outside_the_range_is_refused(string option, uint id, uint flags, string reason)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.Keywords.Add(new Keyword(new(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = "M_One" }));
        Change(game, _ => { }, flags);
        Refused(game, reason, "sf-mod-check can't tell which one is meant.", option);
    }

    /// <summary>With both flags the plugin counts as light, and would be medium without the light one.</summary>
    [Fact]
    public void A_plugin_with_both_flags_is_refused()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Light, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        Change(game, _ => { }, 0x501);
        Refused(game, "Mod.esm has the light flag and the medium flag, so without the light one it is a medium plugin and not a full one.", "File > Convert Active File to...", "--clear-light");
    }

    [Fact]
    public void An_esl_name_is_refused()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Light, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        var (code, stdout, _) = EditMastersTests.EditFile(game, Input(game), Path.Combine(game.Dir, "New.esl"), "--clear-light");
        Assert.Equal(2, code);
        Assert.Contains("ends in .esl, which the game always loads as a light plugin, so the new file can't be a full one.", stdout);
    }

    /// <summary>World's Mod.esm changes two temporary references and a navmesh of a full master.</summary>
    [Fact]
    public void Setting_the_master_flag_writes_the_ONAM_list()
    {
        using var game = World();
        var before = File.ReadAllBytes(Input(game));
        Change(game, f => f.RemoveAll(x => x.Type == "ONAM"), 0);
        Assert.Contains("edit set-esm: the master flag is set; the header's ONAM list names the 3 records that belong in it (2 REFR, 1 NAVM); 3 added, 0 taken out", Ok(game, "--set-esm"));
        Assert.Equal(before, File.ReadAllBytes(New(game)));
    }

    [Fact]
    public void Setting_the_master_flag_on_a_plugin_that_needs_no_list()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Fill(2));
        var before = File.ReadAllBytes(Input(game));
        Change(game, _ => { }, 0);
        Assert.Contains("edit set-esm: the master flag is set; the header's ONAM list isn't needed", Ok(game, "--set-esm"));
        Assert.Equal(before, File.ReadAllBytes(New(game)));
    }

    /// <summary>The Creation Kit's lists aren't sorted: what stays keeps its place, what is missing comes at the end, and what doesn't belong goes.</summary>
    [Fact]
    public void An_unsorted_list_keeps_its_order()
    {
        using var game = World();
        var right = new[] { "B_Ref", "B_FarRef", "B_Navm" }.Select(r => Record(Input(game), r).FormId).Order().ToArray();
        Change(game, f => f[f.FindIndex(x => x.Type == "ONAM")] = ("ONAM", [.. Id(right[2]), .. Id(0x00ABCDEF), .. Id(right[0])]), 0);
        Assert.Contains("; 1 added, 1 taken out", Ok(game, "--set-esm"));
        Assert.Equal((byte[])[.. Id(right[2]), .. Id(right[0]), .. Id(right[1])], Fields(New(game)).Single(f => f.Type == "ONAM").Data);
    }

    /// <summary>An entry that stands twice stays once.</summary>
    [Fact]
    public void An_entry_that_stands_twice_stays_once()
    {
        using var game = World();
        var right = new[] { "B_Ref", "B_FarRef", "B_Navm" }.Select(r => Record(Input(game), r).FormId).Order().ToArray();
        Change(game, f => f[f.FindIndex(x => x.Type == "ONAM")] = ("ONAM", [.. Id(right[2]), .. Id(right[0]), .. Id(right[2]), .. Id(right[1])]), 0);
        Assert.Contains("names the 3 records that belong in it (2 REFR, 1 NAVM); 0 added, 1 taken out", Ok(game, "--set-esm"));
        Assert.Equal(right, CleanHeaderTests.Onam(File.ReadAllBytes(New(game))).Order());
    }

    /// <summary>A list whose every entry is out of date goes.</summary>
    [Fact]
    public void A_list_that_isnt_needed_goes()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Fill(2));
        var before = File.ReadAllBytes(Input(game));
        Change(game, f => f.Insert(f.FindIndex(x => x.Type == "INCC"), ("ONAM", [.. Id(0x00ABCDEF), .. Id(0x00ABCDEE)])), 0);
        Assert.Contains("the header has no ONAM list any more, because no record of the plugin belongs in one; 0 added, 2 taken out", Ok(game, "--set-esm"));
        Assert.Equal(before, File.ReadAllBytes(New(game)));
    }

    /// <summary>gap asks for the list whatever the flag says, and nobody knows what the game does.</summary>
    [Fact]
    public void Clearing_the_master_flag_keeps_the_ONAM_list()
    {
        using var game = World();
        var before = File.ReadAllBytes(Input(game));
        var stdout = Ok(game, "--clear-esm");
        Assert.Contains("edit clear-esm: the master flag is cleared; the header's ONAM list names the 3 records that belong in it already", stdout);
        Assert.Contains("WARNING: all of the game's own plugins have the master flag, and nobody has tested for sf-mod-check how the game loads a plugin without it, be it an .esm or an .esp file, or a plugin that has such a file as a master.", stdout);
        Assert.Contains("The header's ONAM list stays, because the game may still treat the file as a master", stdout);
        Assert.Contains("; 1 warning about the header; ", stdout);
        var after = File.ReadAllBytes(New(game));
        Assert.Equal(0u, FlagsOf(New(game)) & 1);
        after[8] |= 1;
        Assert.Equal(before, after);
    }

    [Fact]
    public void Clearing_the_master_flag_brings_the_list_up_to_date()
    {
        using var game = World();
        Change(game, f => f.RemoveAll(x => x.Type == "ONAM"));
        Assert.Contains("the master flag is cleared; the header's ONAM list names the 3 records that belong in it (2 REFR, 1 NAVM); 3 added, 0 taken out", Ok(game, "--clear-esm"));
        Assert.Equal("B_FarRef B_Navm B_Ref", Header(game).Onam);
    }

    [Fact]
    public void Without_a_list_the_warning_says_nothing_of_it()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b => b.Fill(2));
        var stdout = Ok(game, "--clear-esm");
        Assert.Contains("WARNING: all of the game's own plugins have the master flag", stdout);
        Assert.DoesNotContain("ONAM list stays", stdout);
        Assert.Equal(0x100u, FlagsOf(New(game)));
    }

    [Theory]
    [InlineData("--set-esm", 1, "Mod.esm has the master flag already.")]
    [InlineData("--clear-esm", 0, "Mod.esm has no master flag.")]
    public void A_flag_that_is_so_already(string option, uint flags, string reason)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => b.Fill(2));
        Change(game, _ => { }, flags);
        Refused(game, reason, $"Leave out {option}.", option);
    }

    /// <summary>Another flag of the run is written too, and the texts stand after HEDR in their order.</summary>
    [Fact]
    public void The_texts_and_flags_go_in_one_run()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        Change(game, f => f.RemoveAll(x => x.Type is "CNAM" or "SNAM"), 0x80000000);
        var stdout = Ok(game, "--set-esm", "--set-light", "--set-author", "Zoë", "--set-description", "Adds \"one\" rifle.\r\nAnd a scope.");
        Assert.Contains("edit set-author: author: none -> \"Zoë\"", stdout);
        Assert.Contains("edit set-description: description: none -> \"Adds ", stdout);
        Assert.Equal(0x80000101u, FlagsOf(New(game)));
        Assert.Equal(["HEDR", "CNAM", "SNAM"], Fields(New(game)).Select(f => f.Type).Take(3));
        Assert.Equal(("Zoë\0", "Adds \"one\" rifle.\r\nAnd a scope.\0"), (Text(New(game), "CNAM"), Text(New(game), "SNAM")));
        Assert.Equal(Records(Input(game)), Records(New(game)));
        Assert.DoesNotContain("WARNING", stdout);
    }

    [Fact]
    public void A_text_replaces_the_old_one_and_an_empty_description_goes()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        var outcome = EditProof.Run(Input(game), New(game), new EditPlan { Author = "", Description = "" }, game.Data, []);
        Assert.Contains("description: \"made-up mod\" -> none", outcome.Edit.Changes.Select(c => c.What));
        Assert.Equal(("\0", null), (Text(New(game), "CNAM"), Text(New(game), "SNAM")));
        File.Move(New(game), Input(game), overwrite: true);
        Ok(game, "--set-description", "made-up mod", "--set-author", "test");
        Assert.Equal(["HEDR", "CNAM", "SNAM"], Fields(New(game)).Select(f => f.Type).Take(3));
    }

    [Fact]
    public void A_text_can_be_empty_or_start_with_dashes()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        Assert.Contains("edit set-author: author: \"test\" -> none", Ok(game, "--set-author", "", "--set-description", "--- a mod ---"));
        Assert.Equal(("\0", "--- a mod ---\0"), (Text(New(game), "CNAM"), Text(New(game), "SNAM")));
        File.Move(New(game), Input(game), overwrite: true);
        Ok(game, "--set-author", "--me", "--set-description", "");
        Assert.Equal(("--me\0", null), (Text(New(game), "CNAM"), Text(New(game), "SNAM")));
    }

    [Fact]
    public void A_text_with_other_letters_is_UTF8_with_a_warning()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        var stdout = Ok(game, "--set-author", "Żółw");
        Assert.Contains("WARNING: the author is stored as UTF-8, because it has letters that Windows-1252, which the Creation Kit uses, doesn't have.", stdout);
        Assert.Equal("Żółw\0", Encoding.UTF8.GetString(Fields(New(game)).Single(f => f.Type == "CNAM").Data));
    }

    /// <summary>A tool that stored the header's text in the wrong encoding: it reads the same, but the bytes are others.</summary>
    [Theory]
    [InlineData("It\u2019s a rifle.", new byte[] { 0x49, 0x74, 0xE2, 0x80, 0x99, 0x73, 0x20, 0x61, 0x20, 0x72, 0x69, 0x66, 0x6C, 0x65, 0x2E, 0 }, "Windows-1252")]
    [InlineData("\u00e9\u017b", new byte[] { 0xE9, 0xC5, 0xBB, 0 }, "UTF-8")]
    public void The_same_text_in_other_bytes_is_changed(string text, byte[] stored, string now)
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        Change(game, f => f[f.FindIndex(x => x.Type == "SNAM")] = ("SNAM", stored));
        Assert.Contains($", the same text, is stored in {now} now", Ok(game, "--set-description", text));
        Assert.Equal(TextImport.Stored(text, out _), Fields(New(game)).Single(f => f.Type == "SNAM").Data);
        File.Move(New(game), Input(game), overwrite: true);
        Refused(game, "Mod.esm's description is ", "Leave out --set-description.", "--set-description", text);
    }

    [Theory]
    [InlineData("--set-author", "test", "Mod.esm's author is \"test\" already.", "Leave out --set-author.")]
    [InlineData("--set-description", "made-up mod", "Mod.esm's description is \"made-up mod\" already.", "Leave out --set-description.")]
    [InlineData("--set-author", "sf-mod-check patch", "sf-mod-check patch is the author that `sf-mod-check patch` gives its own patches", "Give another name.")]
    public void A_text_that_is_refused(string option, string text, string reason, string fix)
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        Refused(game, reason, fix, option, text);
    }

    static readonly string[] AsOverrides = ["--type", "KYWD", "--where", "EditorID = K0", "--set", "Notes=x", "--as-overrides"];

    /// <summary>--as-overrides makes a new plugin, so the one that a step on the way gave it is no old author.</summary>
    [Theory]
    [InlineData("sf-mod-check")]
    [InlineData("Me")]
    public void A_plugin_of_overrides_has_no_old_texts(string author)
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        var stdout = Ok(game, [.. AsOverrides, "--set-author", author, "--set-description", ""]);
        Assert.Contains($"edit set-author: author: \"{author}\"{Environment.NewLine}", stdout);
        Assert.Contains($"edit set-description: description: none{Environment.NewLine}", stdout);
        Assert.Equal((author + "\0", null), (Text(New(game), "CNAM"), Text(New(game), "SNAM")));
    }

    /// <summary>A preview of it says what the run says, and refuses what the run refuses.</summary>
    [Fact]
    public void A_preview_with_as_overrides_has_the_header_texts()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        var (code, stdout, _) = Edit(game, [.. AsOverrides, "--set-author", "Me", "--set-description", "\u017b\u00f3\u0142w", "--preview"]);
        Assert.Equal(0, code);
        Assert.Contains($"edit set-author: author: \"Me\"{Environment.NewLine}", stdout);
        Assert.Contains("edit set-description: description: \"", stdout);
        Assert.Contains("WARNING: the description is stored as UTF-8", stdout);
        Assert.Contains("RESULT: PREVIEW (1 record would change; ", stdout);
        Refused(game, "sf-mod-check patch is the author that `sf-mod-check patch` gives its own patches", "Give another name.", [.. AsOverrides, "--set-author", "sf-mod-check patch", "--preview"]);
    }

    [Fact]
    public void A_missing_text_is_empty_already()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Full, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        Change(game, f => f.RemoveAll(x => x.Type == "SNAM"));
        Refused(game, "Mod.esm's description is empty already.", "Leave out --set-description.", "--set-description", "");
    }

    /// <summary>`patch` knows its own patches by the author.</summary>
    [Fact]
    public void A_patch_with_another_author_gets_a_warning()
    {
        using var game = EditFormIdsTests.Mod(PluginStyle.Light, 0x800, 0x801, 0x802, 0x803, 0x804, 0x805);
        Change(game, f => f[f.FindIndex(x => x.Type == "CNAM")] = ("CNAM", "sf-mod-check patch\0"u8.ToArray()));
        Assert.NotNull(PatchCommand.OldPatchEvidence(Input(game), out _));
        Assert.Contains("WARNING: Mod.esm is a patch that `sf-mod-check patch` made, which it knows by the author.", Ok(game, "--set-author", "Me"));
        Assert.Null(PatchCommand.OldPatchEvidence(New(game), out _));
    }

    /// <summary>A wrong header isn't kept.</summary>
    [Theory]
    [InlineData("flag", "that isn't just the master flag set")]
    [InlineData("other flag", "that isn't just the master flag set")]
    [InlineData("author", "the header's CNAM field isn't the one asked for")]
    [InlineData("list", "the header's ONAM ")]
    public void A_bad_write_is_not_kept(string what, string reason)
    {
        using var game = World();
        Change(game, f => f.RemoveAll(x => x.Type == "ONAM"), 0);
        EditProof.CorruptForTest = bytes =>
        {
            int At(ReadOnlySpan<byte> sig) => bytes.AsSpan().IndexOf(sig) + 6;
            if (what == "flag") bytes[8] ^= 1;
            if (what == "other flag") bytes[10] ^= 8;
            if (what == "author") bytes[At("CNAM"u8)]++;
            if (what == "list") bytes[At("ONAM"u8) + 1]++;
            return bytes;
        };
        try
        {
            var (code, stdout, _) = Edit(game, "--set-esm", "--set-author", "Somebody");
            Assert.Equal(1, code);
            Assert.Contains("proof diff: FAILED: ", stdout);
            Assert.Contains(reason, stdout);
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>A light plugin with a line whose voice file number is in the light form, and a master of each type given.</summary>
    static Game Voiced(PluginStyle master)
    {
        var game = new Game();
        game.Mod("Other.esm", PluginStyle.Full, b => b.Fill(1));
        game.Mod("Extra.esm", master, b => b.Fill(1), ["Other.esm"]);
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            var quest = b.Mod.Quests.AddNew("M_Quest");
            var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink<IQuestGetter>() };
            topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = "M_Line" });
            quest.DialogTopics.Add(topic);
        }, ["Extra.esm", "Other.esm"], ("M_Line", "TRDA", _ => [.. Id(0), .. Id(0xFE000801), .. Id(0), .. Id(0)]));
        return game;
    }

    static uint VoiceOf(string plugin) => BitConverter.ToUInt32(HiddenLinksTests.Field(plugin, "M_Line", "TRDA"), HiddenNumbers.VoiceAt);

    /// <summary>A line's voice file number in the light form names the plugin's own file while it has no light master, and then follows the plugin. First
    /// seen on SFBGS004.esm, whose 512 numbers are all so.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, 0x03000801)]
    [InlineData(PluginStyle.Medium, 0x02000801)]
    [InlineData(PluginStyle.Light, 0)]
    public void A_voice_file_number_gets_the_full_form_too(PluginStyle master, uint due)
    {
        using var game = Voiced(master);
        if (due == 0) { Refused(game, "INFO M_Line [", "sf-mod-check can't clear the light flag of this plugin yet.", "--clear-light"); return; }
        Assert.Contains("; 1 voice file number has the new place of its plugin", Ok(game, "--clear-light"));
        Assert.Equal(due, VoiceOf(New(game)));
    }

    /// <summary>With an edit that leaves the plugin light it stays, and so it does in a copy into a full plugin.</summary>
    [Fact]
    public void A_voice_file_number_in_the_light_form_stays_otherwise()
    {
        using var game = Voiced(PluginStyle.Full);
        Ok(game, "--change-id", "M_Line=000900");
        Assert.Equal(0xFE000801u, VoiceOf(New(game)));
        File.Delete(New(game));
        game.Mod("Full.esm", PluginStyle.Full, b => b.Fill(1));
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = CopyCommand.Run([Input(game), "--record", "M_Line", "--into", Path.Combine(game.Data, "Full.esm"), "--out", New(game), "--data", game.Data, "--quiet"], "9.9.9", "byline", o, e);
        Assert.True(code == 0, o.ToString() + e);
        Assert.Equal(0xFE000801u, VoiceOf(New(game)));
    }

    /// <summary>A wrong place, a wrong file, and a number that was left in the light form aren't kept.</summary>
    [Theory]
    [InlineData(0x02000801)]
    [InlineData(0x03000802)]
    [InlineData(0xFE000801)]
    public void A_wrong_voice_file_number_is_not_kept(uint wrong)
    {
        using var game = Voiced(PluginStyle.Full);
        EditProof.CorruptForTest = bytes => { Id(wrong).CopyTo(bytes, bytes.AsSpan().IndexOf("TRDA"u8) + 6 + HiddenNumbers.VoiceAt); return bytes; };
        try
        {
            var (code, stdout, _) = Edit(game, "--clear-light");
            Assert.Equal(1, code);
            Assert.Contains("proof diff: FAILED: ", stdout);
            Assert.Contains("INFO M_Line [000802:Mod.esm]", stdout);
        }
        finally { EditProof.CorruptForTest = null; }
    }
}
