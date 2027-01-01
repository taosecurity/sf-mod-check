// Records of a localized plugin in a new plugin, which holds their English texts itself: `edit --as-overrides` and `copy`.
// Made-up plugins with made-up string tables only.
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class OwnTextsTests
{
    const uint Name = 0x10, Shared = 0x11, Words = 0x12, Lost = 0x99;

    static byte[] Windows(string text) => Encoding.Latin1.GetBytes(text);

    /// <summary>A string table: .strings, or .dlstrings and .ilstrings, which have each text's length in front of it.</summary>
    static byte[] Table(bool lengths, params (uint Id, byte[] Text)[] texts)
    {
        var data = new MemoryStream();
        var list = new MemoryStream();
        foreach (var (id, text) in texts)
        {
            list.Write(Id(id));
            list.Write(Id((uint)data.Length));
            if (lengths) data.Write(Id((uint)text.Length + 1));
            data.Write([.. text, 0]);
        }
        return [.. Id((uint)texts.Length), .. Id((uint)data.Length), .. list.ToArray(), .. data.ToArray()];
    }

    /// <summary>The tables of Mod.esm: English ones, with a letter outside ASCII, and German ones.</summary>
    static (string File, byte[] Bytes)[] Tables(params string[] languages) =>
    [
        .. languages.SelectMany(l => new[]
        {
            ($"Mod_{l}.strings", Table(false, (Name, l == "en" ? Windows("Caf\u00e9 cup") : "Kaffeetasse \u00fc"u8.ToArray()), (Shared, Encoding.ASCII.GetBytes(l + " shared")), (0x01000801, Encoding.ASCII.GetBytes(l + " number")))),
            ($"Mod_{l}.dlstrings", Table(true, (Words, Encoding.ASCII.GetBytes(l + " words\r\nand more")))),
        }),
    ];

    /// <summary>A localized Mod.esm. Its misc items: M_One (a name), M_Number (its name's number is the FormID of its keyword), M_Empty (the number 0), M_None (no name),
    /// M_Lost (a number that no table has). Its spell has a name and a description, which is in the .dlstrings table.</summary>
    static Game Mod((string File, byte[] Bytes)[] tables, bool archive = false, Action<PatchLinksTests.Builder>? also = null, params (string Record, string Sig, Func<uint, byte[]> Data)[] more)
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(2);
            foreach (var n in new[] { "M_One", "M_Number", "M_Empty", "M_None", "M_Lost" })
            {
                var m = b.Mod.MiscItems.AddNew(n);
                (m.Name, m.Value, m.Weight) = (n == "M_None" ? null : "x", 5, 1.5f);
                m.Keywords = [Keyword("000801:Mod.esm"), Keyword("000801:Base.esm")];
            }
            var spell = b.Mod.Spells.AddNew("M_Spell");
            (spell.Name, spell.Description) = ("x", "x");
            also?.Invoke(b);
        }, null, [("M_One", "FULL", _ => Id(Name)), ("M_Number", "FULL", own => Id(own | 0x801)), ("M_Empty", "FULL", _ => Id(0)), ("M_Lost", "FULL", _ => Id(Lost)),
            ("M_Spell", "FULL", _ => Id(Shared)), ("M_Spell", "DESC", _ => Id(Words)), .. more]);
        EditNameRestoreTests.Localize(game, "Mod.esm");
        if (archive) File.WriteAllBytes(Path.Combine(game.Data, "Mod - Main.ba2"), TriageScriptsTests.Ba2(tables.Select(t => ("strings\\" + t.File, t.Bytes, false)).ToArray()));
        else foreach (var (file, bytes) in tables) File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(game.Data, "Strings")).FullName, file), bytes);
        return game;
    }

    static readonly string[] Misc = ["--type", "MISC", "--as-overrides", "--set", "Value=9"];
    static readonly string[] Good = [.. Misc, "--where", "EditorID != M_Lost"];

    static byte[]? Field(Game game, string record, string sig, string? path = null) => Record(path ?? New(game), record).Subrecords().Where(s => s.Sig == sig).Select(s => s.Data).SingleOrDefault();

    /// <summary>The English texts go into the new plugin byte for byte, from loose tables or an archive, and nothing else changes but the value asked for. A German table
    /// beside them changes nothing. A name whose number is also the FormID of a link stays a text.</summary>
    [Fact]
    public void Overrides_of_a_localized_plugin_hold_their_english_texts() => EnglishTexts(archive: false);

    [WindowsFact("Mutagen finds a plugin's archives only with the Windows Plugins.txt folder")]
    public void So_they_do_when_the_tables_are_in_an_archive() => EnglishTexts(archive: true);

    static void EnglishTexts(bool archive)
    {
        using var game = Mod(Tables("de", "en"), archive);
        var stdout = EditListFixTests.Ok(game, Good);
        Assert.Equal(["M_One", "M_Number", "M_Empty", "M_None"], Records(New(game)).Select(PatchLinksTests.Edid));
        Assert.Equal(0u, RawHeader.Read(New(game))!.Flags & Flags.Localized);
        Assert.Equal([.. Windows("Caf\u00e9 cup"), 0], Field(game, "M_One", "FULL"));
        Assert.Equal("en number\0"u8.ToArray(), Field(game, "M_Number", "FULL"));
        Assert.Equal([0], Field(game, "M_Empty", "FULL")!);
        Assert.Null(Field(game, "M_None", "FULL"));
        foreach (var name in new[] { "M_One", "M_Number", "M_Empty", "M_None" })
        {
            var (old, now) = (Record(Path.Combine(game.Data, "Mod.esm"), name).Subrecords(), Record(New(game), name).Subrecords());
            Assert.Equal(old.Select(s => s.Sig), now.Select(s => s.Sig));
            // both files have Base.esm and then Mod.esm's own records, so the links' numbers are the same
            Assert.Equal(old.Where(s => s.Sig is not ("FULL" or "DATA")).Select(s => Convert.ToHexString(s.Data)), now.Where(s => s.Sig is not ("FULL" or "DATA")).Select(s => Convert.ToHexString(s.Data)));
        }
        Assert.Equal([.. Id(9), .. BitConverter.GetBytes(1.5f)], Field(game, "M_One", "DATA"));
        Assert.Contains("texts: 2 English texts of Mod.esm are in the new plugin itself, which has no string files. A game in another language shows them in English too.", stdout);
    }

    /// <summary>--json says the same, and for a plugin that isn't localized there are none.</summary>
    [Fact]
    public void Json_counts_the_texts()
    {
        using var game = Mod(Tables("en"));
        var (code, stdout, _) = EditListFixTests.Edit(game, [.. Good, "--json"]);
        Assert.Equal(0, code);
        var texts = JsonShape.Exactly(JsonDocument.Parse(stdout).RootElement.GetProperty("overrides"), "overrides", "records:number", "masters:array", "texts:object").GetProperty("texts");
        JsonShape.Exactly(texts, "texts", "language:string", "count:number");
        Assert.Equal(("en", 2), (texts.GetProperty("language").GetString(), texts.GetProperty("count").GetInt32()));

        using var plain = new Game();
        plain.Mod("Mod.esm", PluginStyle.Full, b => b.Mod.MiscItems.AddNew("M_One").Name = "One");
        (_, stdout, _) = EditListFixTests.Edit(plain, [.. Misc, "--json"]);
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(stdout).RootElement.GetProperty("overrides").GetProperty("texts").ValueKind);
        Assert.Equal("One\0"u8.ToArray(), Field(plain, "M_One", "FULL"));
    }

    static void Refused(Game game, string reason, params string[] args)
    {
        var (code, stdout, stderr) = EditListFixTests.Edit(game, args);
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED"), stdout + stderr);
        Assert.Contains(reason, stderr);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>A text that isn't in the English tables is never left empty or taken from another language: the run names the record and the field.</summary>
    [Fact]
    public void A_missing_text_is_refused_by_name()
    {
        using var game = Mod([.. Tables("en"), ("Mod_de.strings", Table(false, (Lost, "nur deutsch"u8.ToArray())))]);
        const string why = "the text of its Name (number 00000099) isn't in Mod.esm's English string tables";
        Refused(game, $"M_Lost [000806:Mod.esm] can't be copied into a plugin of overrides: {why}", Misc);
        Refused(game, why, [.. Misc, "--preview"]);
        Refused(game, why, [.. Misc, "--where", "EditorID = M_Lost"]);   // the tables are there, also when none of the texts is
        // copy leaves it out and copies the others
        var (code, stdout, stderr) = Copy(game, "--record", "M_Lost", "--record", "M_One");
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains($"NOT COPIED: MISC M_Lost [000806:Mod.esm]: {why}", stdout);
        Assert.Equal(["M_One"], Records(New(game)).Select(PatchLinksTests.Edid));
    }

    [Theory]
    [InlineData]
    [InlineData("de")]
    public void A_localized_plugin_without_english_tables_is_refused(params string[] languages)
    {
        using var game = Mod(Tables(languages));
        Refused(game, @"Mod.esm is localized, and its English texts (Strings\Mod_en.STRINGS, .DLSTRINGS and .ILSTRINGS) aren't in ", Good);
        CopyCommandTests.Refused(game, "Mod.esm is localized, and its English texts ", Copy(game, "--record", "M_One"));
        // a record without a text needs none
        EditListFixTests.Ok(game, [.. Misc, "--where", "EditorID = M_None"]);
    }

    /// <summary>A text field that Mutagen doesn't read in this type of record: with the number of the name, it isn't sure which of the two is the name.</summary>
    [Theory]
    [InlineData(Name, "it isn't sure which of its fields holds the text of its Name")]
    [InlineData(Shared, "Mutagen doesn't read the text of its ATTX field (number 00000011)")]
    public void A_text_whose_field_isnt_sure_is_refused(uint number, string why)
    {
        using var game = Mod(Tables("en"), more: ("M_One", "ATTX", _ => Id(number)));
        Refused(game, "M_One [000802:Mod.esm] can't be copied into a plugin of overrides: " + why, [.. Misc, "--where", "EditorID = M_One"]);
        // the refusal counts the records, M_Lost among them
        Refused(game, "2 of the 5 records chosen can't be copied into a plugin of overrides. The first is MISC M_One [", Misc);
    }

    /// <summary>A number that isn't a text and has the value 0 (a perk's EPFD) stays beside an empty text.</summary>
    [Fact]
    public void A_zero_that_is_a_number_stays()
    {
        using var game = Mod(Tables("en"), also: b =>
        {
            var perk = b.Mod.Perks.AddNew("M_Perk");
            (perk.Name, perk.Description) = ("x", "x");
            perk.Ranks.Add(new PerkRank { Effects = [new PerkEntryPointModifyValue { Value = 0 }] });
        }, more: ("M_Perk", "FULL", _ => Id(Shared)));
        var path = Path.Combine(game.Data, "Mod.esm");
        var raw = RawPlugin.Read(path);
        var perk = raw.Records().Single(r => PatchLinksTests.Edid(r) == "M_Perk");
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [perk.FormId] = perk.WithSubrecords(perk.Subrecords().Select(s => s.Sig == "DESC" ? (s.Sig, Id(0)) : s)) });   // its own and its rank's
        raw.Write(path);
        Assert.Equal(Id(0), Field(game, "M_Perk", "EPFD", path));
        var (code, stdout, stderr) = Copy(game, "--record", "M_Perk");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal([1, 1], Record(New(game), "M_Perk").Subrecords().Where(s => s.Sig == "DESC").Select(s => s.Data.Length));
        Assert.Equal(Id(0), Field(game, "M_Perk", "EPFD"));
        Assert.Equal("en shared\0"u8.ToArray(), Field(game, "M_Perk", "FULL"));
    }

    /// <summary>--set can give such a record a new text, and the preview shows the old English one.</summary>
    [Fact]
    public void The_edit_can_set_a_text_itself()
    {
        using var game = Mod(Tables("de", "en"));
        string[] args = ["--type", "SPEL", "--as-overrides", "--set", "Name=Zo\u00eb's spell"];
        Assert.Contains("would change SPEL M_Spell [000807:Mod.esm]: Name: \"en shared\" -> \"Zo\u00eb's spell\"", EditListFixTests.Edit(game, [.. args, "--preview"]).Stdout);
        var stdout = EditListFixTests.Ok(game, args);
        Assert.Equal([.. Windows("Zo\u00eb's spell"), 0], Field(game, "M_Spell", "FULL"));
        Assert.Equal("en words\r\nand more\0"u8.ToArray(), Field(game, "M_Spell", "DESC"));
        Assert.Contains("texts: 1 English text of Mod.esm is in the new plugin itself", stdout);
        File.Delete(New(game));
        // without --as-overrides the new file is the whole localized plugin, whose texts stay in its tables
        Refused(game, "Mod.esm is localized: its text lives in Strings", "--type", "SPEL", "--set", "Name=New");
    }

    /// <summary>The same for a text in a list, which --set changes through Mutagen's copy of the record.</summary>
    [Fact]
    public void The_edit_can_set_a_text_in_a_list()
    {
        using var game = Mod(Tables("en"), also: b => b.Mod.Messages.AddNew("M_Msg").MenuButtons.Add(new MessageButton { Text = "x" }), more: [("M_Msg", "ITXT", _ => Id(Shared)), ("M_Msg", "DESC", _ => Id(Words))]);
        string[] args = ["--type", "MESG", "--set", "MenuButtons[0].Text=New"];
        Refused(game, "Mod.esm is localized: its text lives in Strings", args);
        var stdout = EditListFixTests.Ok(game, [.. args, "--as-overrides"]);
        Assert.Contains("MenuButtons[0].Text: \"en shared\" -> \"New\"", stdout);
        Assert.Equal("New\0"u8.ToArray(), Field(game, "M_Msg", "ITXT"));
        Assert.Contains("texts: 1 English text of Mod.esm is in the new plugin itself", stdout);   // its description
    }

    /// <summary>The count is of the texts that the new plugin really holds: one that was cleared, or went with its row, isn't there, one that was typed isn't the input's, and one in a copied row is.</summary>
    [Theory]
    [InlineData(1, "--clear", "Name")]
    [InlineData(1, "--remove-row", "MenuButtons[0]")]
    [InlineData(0, "--set", "MenuButtons[0].Text=New", "--set", "Name=Newer")]
    [InlineData(3, "--add-row", "MenuButtons=[0]")]
    [InlineData(2, "--add-row", "MenuButtons=[0]", "--set", "MenuButtons[1].Text=New")]
    [InlineData(2, "--set", "Flags=MessageBox")]
    public void The_texts_are_counted_in_the_new_plugin(int count, params string[] edit)
    {
        using var game = Mod(Tables("en"), also: b =>
        {
            var msg = b.Mod.Messages.AddNew("M_Msg");
            msg.Name = "x";
            msg.MenuButtons.Add(new MessageButton { Text = "x" });
        }, more: [("M_Msg", "ITXT", _ => Id(Shared)), ("M_Msg", "FULL", _ => Id(Shared)), ("M_Msg", "DESC", _ => Id(0))]);
        string[] args = ["--type", "MESG", "--where", "EditorID = M_Msg", "--as-overrides", .. edit];
        var stdout = EditListFixTests.Ok(game, args);
        Assert.Contains($"texts: {count} English text{(count == 1 ? " of Mod.esm is" : "s of Mod.esm are")} in the new plugin itself", stdout);
        File.Delete(New(game));
        Assert.Equal(count, JsonDocument.Parse(EditListFixTests.Edit(game, [.. args, "--json"]).Stdout).RootElement.GetProperty("overrides").GetProperty("texts").GetProperty("count").GetInt32());
    }

    /// <summary>A text game setting of a localized plugin holds the text's number: only --as-overrides can set it. A number setting beside it is no text.</summary>
    [Fact]
    public void A_text_game_setting_of_a_localized_plugin_needs_overrides()
    {
        // the number of a real setting: as bytes it looks like a short text
        const uint number = 0x00014E33;
        using var game = Mod([("Mod_en.strings", Table(false, (number, "Blocked"u8.ToArray())))], also: b =>
        {
            b.Mod.GameSettings.Add(new GameSettingString(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "sTest", Data = "x" });
            b.Mod.GameSettings.Add(new GameSettingFloat(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "fTest", Data = 1.5f });
        }, more: ("sTest", "DATA", _ => Id(number)));
        string[] Set(string name, string value) => ["--type", "GMST", "--where", "EditorID = " + name, "--set", "Data=" + value];
        Refused(game, "Mod.esm is localized: its text lives in Strings", Set("sTest", "Blocked now."));
        Refused(game, "Use --as-overrides, which puts the changed records in a new plugin with their English texts, or change the texts in those string files", Set("sTest", "Blocked now."));
        EditListFixTests.Ok(game, Set("fTest", "2.5"));
        Assert.Equal(BitConverter.GetBytes(2.5f), Field(game, "fTest", "DATA"));
        File.Delete(New(game));
        Assert.Contains("Data: \"Blocked\" -> \"Blocked now.\"", EditListFixTests.Ok(game, [.. Set("sTest", "Blocked now."), "--as-overrides"]));
        Assert.Equal("Blocked now.\0"u8.ToArray(), Field(game, "sTest", "DATA"));
    }

    /// <summary>A keyword's Notes is no text the game translates: a localized plugin holds it itself, and it doesn't count as one of its texts.</summary>
    [Fact]
    public void A_plain_text_of_a_localized_plugin_changes_in_the_plugin()
    {
        using var game = Mod(Tables("en"), also: b => b.Mod.Keywords.First().Notes = "Old");
        string[] args = ["--type", "KYWD", "--where", "Notes = Old", "--set", "Notes=New"];
        Assert.Contains("Notes: \"Old\" -> \"New\"", EditListFixTests.Ok(game, args));
        Assert.NotEqual(0u, RawHeader.Read(New(game))!.Flags & Flags.Localized);
        File.Delete(New(game));
        Assert.Contains("texts: 0 English texts of Mod.esm", EditListFixTests.Ok(game, [.. args, "--as-overrides"]));
    }

    /// <summary>A text that was typed for one field and that another one has already: that one is still a text of the plugin.</summary>
    [Fact]
    public void A_typed_text_that_another_field_has_is_counted_once()
    {
        using var game = Mod(Tables("en"));
        Assert.Contains("texts: 1 English text of Mod.esm is in the new plugin itself", EditListFixTests.Ok(game, "--type", "SPEL", "--set", "Name=en words\r\nand more", "--as-overrides"));
        File.Delete(New(game));
        Assert.Contains("texts: 1 English text of Mod.esm is in the new plugin itself", EditListFixTests.Ok(game, "--type", "SPEL", "--set", "Name=Caf\u00c3\u00a9", "--as-overrides"));   // its bytes read as UTF-8
    }

    /// <summary>A table can't change a text that is in a string file.</summary>
    [Fact]
    public void A_table_leaves_the_texts_of_a_localized_plugin_alone()
    {
        using var game = Mod(Tables("en"));
        string Write(string text)
        {
            var path = Path.Combine(game.Dir, "mine.tsv");
            File.WriteAllText(path, text);
            return path;
        }
        var (_, _, stderr) = EditListFixTests.Edit(game, "--type", "SPEL", "--import-table", Write("FormKey\tDescription\n000807:Mod.esm\tother words"));
        Assert.Contains("Mod.esm is localized", stderr);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>copy does the same, also for new records.</summary>
    [Fact]
    public void Copies_of_a_localized_plugin_hold_their_texts()
    {
        using var game = Mod(Tables("en"));
        var (code, stdout, stderr) = Copy(game, "--record", "M_Number", "--record", "M_Spell", "--as-new", "--prefix", "N_");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["Base.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));   // for the keyword
        Assert.Equal("en number\0"u8.ToArray(), Field(game, "N_M_Number", "FULL"));
        Assert.Equal(("en shared\0", "en words\r\nand more\0"), (Encoding.Latin1.GetString(Field(game, "N_M_Spell", "FULL")!), Encoding.Latin1.GetString(Field(game, "N_M_Spell", "DESC")!)));
        Assert.Contains("texts: 3 English texts of Mod.esm are in the new plugin itself", stdout);
        Assert.Contains("with its texts in place of their numbers (3)", stdout);
    }

    /// <summary>--into a plugin that holds its own texts.</summary>
    [Fact]
    public void Copies_go_into_a_plugin_with_texts_of_its_own()
    {
        using var game = Mod(Tables("en"));
        game.Mod("Mine.esm", PluginStyle.Full, b => b.Mod.MiscItems.AddNew("I_One").Name = "Mine");
        var (code, stdout, stderr) = Copy(game, "--record", "M_One", "--into", Path.Combine(game.Data, "Mine.esm"));
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("Mine\0"u8.ToArray(), Field(game, "I_One", "FULL"));
        Assert.Equal([.. Windows("Caf\u00e9 cup"), 0], Field(game, "M_One", "FULL"));
        // a localized one can't take them
        File.Delete(New(game));
        EditNameRestoreTests.Localize(game, "Mine.esm");
        CopyCommandTests.Refused(game, "--into Mine.esm is localized: its texts are in string files", Copy(game, "--record", "M_One", "--into", Path.Combine(game.Data, "Mine.esm")));
    }

    /// <summary>A text that is written wrong is found, and the file goes.</summary>
    [Fact]
    public void A_wrong_text_is_not_kept()
    {
        using var game = Mod(Tables("en"));
        EditProof.CorruptForTest = bytes =>
        {
            bytes[bytes.AsSpan().IndexOf("en shared"u8)]++;
            return bytes;
        };
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = CopyCommand.Run(Args(game, "--record", "M_Spell"), "0", "", stdout, stderr);
            Assert.True(code == 1, stdout.ToString() + stderr);
            Assert.Contains("proof copies: FAILED: SPEL M_Spell [000807:Mod.esm]", stdout.ToString());
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }
}
