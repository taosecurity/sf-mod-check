// `edit --restore-names` (0.37.0): an override gets the name (FULL) of its master's copy again, byte for byte, also from the string tables of a
// localized master. Made-up plugins only.
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using static SfModCheck.Tests.EditListFixTests;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class EditNameRestoreTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");
    static byte[] Utf8(string text) => [.. Encoding.UTF8.GetBytes(text), 0];
    static byte[][] Fulls(string path, string record) => [.. Record(path, record).Subrecords().Where(s => s.Sig == "FULL").Select(s => s.Data)];
    static string Name(string path, string record) => Encoding.UTF8.GetString(Fulls(path, record).Single()).TrimEnd('\0');

    static MiscItem Misc(string key, string edid, string? name) => new(FormKey.Factory(key), StarfieldRelease.Starfield) { EditorID = edid, Name = name };

    /// <summary>The records that differ between the input and the new file, which have the same ones in the same order.</summary>
    static string[] Changed(Game game)
    {
        var (before, after) = (Records(Input(game)), Records(New(game)));
        Assert.Equal(before.Select(r => (r.Type, r.FormId)), after.Select(r => (r.Type, r.FormId)));
        return [.. before.Zip(after).Where(p => !p.First.Bytes.AsSpan().SequenceEqual(p.Second.Bytes)).Select(p => PatchLinksTests.Edid(p.First)).Order(StringComparer.Ordinal)];
    }

    /// <summary>Extra.esm (any style) with three named items, and Mod.esm, which overrides two of them.</summary>
    static Game Two(PluginStyle style, byte[] name)
    {
        var game = new Game();
        game.Mod("Extra.esm", style, b =>
        {
            foreach (var n in new[] { "E_One", "E_Two", "E_Three" }) b.Mod.MiscItems.AddNew(n).Name = n[2..];
        }, null, ("E_One", "FULL", _ => name));
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(1);
            b.Mod.MiscItems.AddNew("M_Own").Name = "My own";
            b.Mod.MiscItems.Add(Misc("000800:Extra.esm", "E_One", "Uno"));
            b.Mod.MiscItems.Add(Misc("000801:Extra.esm", "E_Two", "Two"));
            b.Top<Message>("B_Msg").Name = "Titel";
            b.Top<Spell>("B_Spell").Description = "Other words";
        }, ["Extra.esm"]);
        return game;
    }

    /// <summary>Names go back byte for byte, UTF-8 included. A name that is right stays, and so do the plugin's own records and every other text.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void An_override_gets_its_masters_name(PluginStyle style)
    {
        using var game = Two(style, Utf8("Één’s"));
        var stdout = Ok(game, "--restore-names");
        Assert.Equal(Utf8("Één’s"), Fulls(New(game), "E_One").Single());
        Assert.Equal("Title", Name(New(game), "B_Msg"));
        Assert.Equal(["B_Msg", "E_One"], Changed(game));
        Assert.Contains("restored name: MISC E_One [000800:Extra.esm]: \"Uno\" -> \"Één’s\" (from Extra.esm)", stdout);
        Assert.Contains("; 2 names restored; ", stdout);
        Assert.DoesNotContain("WARNING", stdout);
    }

    /// <summary>The second reader needs every master of the plugin, also one that no name comes from.</summary>
    [Fact]
    public void A_master_without_a_name_to_give_does_no_harm()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Light, b => b.Fill(1));
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.MiscItems.AddNew("M_Misc").Keywords = [Keyword("000800:Extra.esm")]; b.Top<Message>("B_Msg").Name = "Titel"; }, ["Extra.esm"]);
        Ok(game, "--restore-names");
        Assert.Equal("Title", Name(New(game), "B_Msg"));
    }

    /// <summary>The last master that has the record counts, as in the gap check. A partial form without a name leaves the one before it.</summary>
    [Theory]
    [InlineData("Late", false, "Late")]
    [InlineData(null, true, "First")]
    [InlineData("Late", true, "Late")]
    public void The_last_master_with_a_name_counts(string? late, bool partial, string expected)
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Mod.MiscItems.AddNew("E_One").Name = "First");
        game.Mod("Late.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            var item = Misc("000800:Extra.esm", "E_One", late);
            if (partial) item.MajorRecordFlagsRaw |= 0x4000;
            b.Mod.MiscItems.Add(item);
        }, ["Extra.esm"]);
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); b.Mod.MiscItems.Add(Misc("000800:Extra.esm", "E_One", "Mine")); }, ["Extra.esm", "Late.esm"]);
        if (expected == "First") Assert.Contains("(from Extra.esm)", Ok(game, "--restore-names"));
        else Assert.Contains("(from Late.esm)", Ok(game, "--restore-names"));
        Assert.Equal(expected, Name(New(game), "E_One"));
    }

    /// <summary>A name that only one of the two copies has stays, with a WARNING; a partial form without one has its master's anyway.</summary>
    [Fact]
    public void A_name_only_one_copy_has_stays()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b =>
        {
            b.Mod.MiscItems.AddNew("E_One").Name = "One";
            b.Mod.MiscItems.AddNew("E_None");
            b.Mod.MiscItems.AddNew("E_Lost").Name = "Lost";
            b.Mod.MiscItems.AddNew("E_Partial").Name = "Partial";
        });
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            b.Mod.MiscItems.Add(Misc("000800:Extra.esm", "E_One", "Uno"));
            b.Mod.MiscItems.Add(Misc("000801:Extra.esm", "E_None", "Named"));
            b.Mod.MiscItems.Add(Misc("000802:Extra.esm", "E_Lost", null));
            var partial = Misc("000803:Extra.esm", "E_Partial", null);
            partial.MajorRecordFlagsRaw |= 0x4000;
            b.Mod.MiscItems.Add(partial);
        }, ["Extra.esm"]);
        var stdout = Ok(game, "--restore-names");
        Assert.Equal(["E_One"], Changed(game));
        Assert.Contains("WARNING: MISC E_None [000801:Extra.esm] keeps what it has: the copy in Extra.esm has no name", stdout);
        Assert.Contains("WARNING: MISC E_Lost [000802:Extra.esm] keeps what it has: it has no name, and the copy in Extra.esm is called \"Lost\"; ", stdout);
        Assert.DoesNotContain("E_Partial", stdout);
        Assert.Contains("; 1 name restored; 2 warnings about names that stay; ", stdout);
    }

    /// <summary>The name of a template in a record isn't the record's name; a generic form's name is in a component, and a placed object's is its map marker's.</summary>
    [Fact]
    public void Only_the_records_own_name_changes()
    {
        static Armor Suit(FormKey key, string? name, string template, string edid = "E_Suit") => new(key, StarfieldRelease.Starfield)
        {
            EditorID = edid, Name = name, ObjectTemplates = [new ObjectTemplate<Armor.Property> { Name = template }],
        };
        static GenericBaseForm Form(FormKey key, string name) => new(key, StarfieldRelease.Starfield) { EditorID = "E_Form", Components = [new FullNameComponent { Name = name }] };
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b =>
        {
            b.Mod.Armors.Add(Suit(b.Mod.GetNextFormKey(), "Suit", "Standard"));
            b.Mod.GenericBaseForms.Add(Form(b.Mod.GetNextFormKey(), "Form"));
            b.Ref().MapMarker = new PlacedObjectMapMarker { Name = "Place" };
            b.Mod.Armors.Add(Suit(FormKey.Factory("000850:Extra.esm"), null, "Standard", "E_Bare"));
        });
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            b.Mod.Armors.Add(Suit(FormKey.Factory("000800:Extra.esm"), "Anzug", "Normal"));
            b.Mod.GenericBaseForms.Add(Form(FormKey.Factory("000801:Extra.esm"), "Ding"));
            b.Ref().MapMarker = new PlacedObjectMapMarker { Name = "Ort" };
            b.Mod.Armors.Add(Suit(FormKey.Factory("000850:Extra.esm"), null, "Normal", "E_Bare"));   // its only name is its template's
        }, ["Extra.esm"]);
        Ok(game, "--restore-names");
        Assert.Equal([Utf8("Suit"), Utf8("Normal")], Fulls(New(game), "E_Suit"));
        Assert.Equal([Utf8("Normal")], Fulls(New(game), "E_Bare"));
        Assert.Equal("Form", Name(New(game), "E_Form"));
        Assert.Equal("Place", Name(New(game), "B_Ref"));
    }

    static byte[] Id(uint id) => BitConverter.GetBytes(id);

    /// <summary>Makes a plugin localized: its header's flag, and a Strings folder with this English table. Its FULL fields must hold numbers already.</summary>
    internal static void Localize(Game game, string plugin, params (uint Id, byte[] Text)[] texts)
    {
        var path = Path.Combine(game.Data, plugin);
        var bytes = File.ReadAllBytes(path);
        bytes[8] |= 0x80;
        File.WriteAllBytes(path, bytes);
        if (texts.Length == 0) return;
        using var table = new BinaryWriter(File.Create(Path.Combine(Directory.CreateDirectory(Path.Combine(game.Data, "Strings")).FullName, Path.GetFileNameWithoutExtension(plugin) + "_en.STRINGS")));
        table.Write(texts.Length);
        table.Write(texts.Sum(t => t.Text.Length));
        int at = 0;
        foreach (var (id, text) in texts) { table.Write(id); table.Write(at); at += text.Length; }
        foreach (var (_, text) in texts) table.Write(text);
    }

    static Game FromLocalized(params (uint Id, byte[] Text)[] texts)
    {
        var game = new Game();
        game.Mod("Loc.esm", PluginStyle.Full, b => { foreach (var n in new[] { "L_One", "L_Empty", "L_Missing" }) b.Mod.MiscItems.AddNew(n).Name = "x"; }, null,
            ("L_One", "FULL", _ => Id(0x1234)), ("L_Empty", "FULL", _ => Id(0)), ("L_Missing", "FULL", _ => Id(0x99)));
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            b.Mod.MiscItems.Add(Misc("000800:Loc.esm", "L_One", "Uno"));
            b.Mod.MiscItems.Add(Misc("000801:Loc.esm", "L_Empty", "Named"));
            b.Mod.MiscItems.Add(Misc("000802:Loc.esm", "L_Missing", "Missing"));
        }, ["Loc.esm"]);
        Localize(game, "Loc.esm", texts);
        return game;
    }

    /// <summary>The English text of a localized master, with the bytes its string table has: Windows-1252, as in the official ones. One the table lacks is named in a WARNING.</summary>
    [Fact]
    public void A_localized_master_gives_its_english_text()
    {
        using var game = FromLocalized((0x1234, Windows("Café “Ünïq”")), (0x77, Utf8("Other")));
        var stdout = Ok(game, "--restore-names");
        Assert.Equal(Windows("Café “Ünïq”"), Fulls(New(game), "L_One").Single());
        Assert.Equal([0], Fulls(New(game), "L_Empty").Single());
        Assert.Equal(["L_Empty", "L_One"], Changed(game));
        Assert.Contains("restored name: MISC L_One [000800:Loc.esm]: \"Uno\" -> \"Café “Ünïq”\" (the English text of Loc.esm)", stdout);
        Assert.Contains("WARNING: MISC L_Missing [000802:Loc.esm] keeps what it has: the text of its name isn't in Loc.esm's English string table", stdout);
    }

    static byte[] Windows(string text) => TextImport.Stored(text, out var windows) is var bytes && windows ? bytes : throw new ArgumentException(text);

    /// <summary>A name that the override has in Windows-1252 already, as the Creation Kit writes it, is its master's.</summary>
    [Fact]
    public void A_name_in_the_creation_kits_code_page_stays()
    {
        using var game = FromLocalized((0x1234, Windows("Café")));
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            b.Mod.MiscItems.Add(Misc("000800:Loc.esm", "L_One", "x"));
            b.Mod.MiscItems.Add(Misc("000801:Loc.esm", "L_Empty", "Named"));
        }, ["Loc.esm"], ("L_One", "FULL", _ => Windows("Café")));
        Ok(game, "--restore-names");
        Assert.Equal(["L_Empty"], Changed(game));
    }

    [Fact]
    public void A_localized_master_without_its_tables_is_refused()
    {
        using var game = FromLocalized();
        var (code, stdout, stderr) = Edit(game, "--restore-names");
        Assert.True(code == 2, stdout);
        Assert.Contains(@"RESULT: REFUSED (Loc.esm is localized, and its English texts (Strings\Loc_en.STRINGS) aren't in ", stdout);
        Assert.Contains("--masters-dir", stderr);
    }

    [Fact]
    public void A_localized_plugin_is_refused()
    {
        using var game = Two(PluginStyle.Full, Utf8("One"));
        Localize(game, "Mod.esm");
        var (code, stdout, stderr) = Edit(game, "--restore-names");
        Assert.True(code == 2, stdout);
        Assert.Contains("RESULT: REFUSED (Mod.esm is localized: its text lives in Strings", stdout);
        Assert.Contains("Change the names in those string files", stderr);
    }

    [Theory]
    [InlineData(true, "every name in Mod.esm's overrides that can be restored is its master's already.")]
    [InlineData(false, "Mod.esm overrides no record with a name of its own.")]
    public void A_plugin_with_no_name_to_restore_is_refused(bool named, string why)
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(1); if (named) b.Top<Message>("B_Msg").Description = "New"; b.Top<MiscItem>("B_Misc").Weight = 9; });
        var (code, stdout, stderr) = Edit(game, "--restore-names");
        Assert.Equal((2, $"RESULT: REFUSED ({why})"), (code, stdout.TrimEnd()));
        Assert.Contains("Leave out --restore-names.", stderr);
    }

    [Fact]
    public void A_missing_master_is_refused()
    {
        using var game = Two(PluginStyle.Full, Utf8("One"));
        File.Delete(Path.Combine(game.Data, "Extra.esm"));
        var (code, stdout, _) = Edit(game, "--restore-names");
        Assert.Equal((2, "RESULT: REFUSED (Mod.esm's master Extra.esm isn't found, so the names in it can't be read.)"), (code, stdout.TrimEnd()));
    }

    /// <summary>One record can get a new text and its name back.</summary>
    [Fact]
    public void It_goes_with_set_text_on_the_same_record()
    {
        using var game = Two(PluginStyle.Full, Utf8("One"));
        Ok(game, "--restore-names", "--set-text", "B_Msg", "--text", "Hello");
        Assert.Equal("Title", Name(New(game), "B_Msg"));
        Assert.Equal(Utf8("Hello"), Record(New(game), "B_Msg").Subrecords().Single(s => s.Sig == "DESC").Data);
        Assert.Equal("One", Name(New(game), "E_One"));
    }

    [Theory]
    [InlineData("name", "its FULL doesn't hold the new text as written")]
    [InlineData("own", "changed in Name, and no edit touches it")]
    public void The_diff_proof_catches_a_wrong_name(string what, string why)
    {
        using var game = Two(PluginStyle.Full, Utf8("Right"));
        EditProof.CorruptForTest = bytes =>
        {
            bytes[bytes.AsSpan().IndexOf(what == "name" ? "Right"u8 : "My own"u8)] = (byte)'X';
            return bytes;
        };
        try
        {
            var (code, stdout, _) = Edit(game, "--restore-names");
            Assert.True(code == 1, stdout);
            Assert.Contains(why, stdout);
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }

    /// <summary>The second reader compares the names of the new file with the masters', whatever the plan says.</summary>
    [Fact]
    public void The_second_reader_reads_both_names()
    {
        using var game = Two(PluginStyle.Full, Utf8("One"));
        var bytes = File.ReadAllBytes(Input(game));
        var (_, masters, _, records) = PluginEdit.Layout(bytes);
        var ids = new IdMap("Mod.esm", Style.Full, masters.Select(m => (m, Style.Full)));
        var plan = NameRestore.Plan(bytes, records, ids, masters, m => Path.Combine(game.Data, m), _ => Style.Full);
        using (var set = DataFolder.MastersFor(game.Data)) Assert.Equal("E_One [000800:Extra.esm] is called \"Uno\" in the new file and \"One\" in Extra.esm", plan.Problem(Input(game), set));
        Ok(game, "--restore-names");
        File.Copy(New(game), Input(game), true);
        using (var set = DataFolder.MastersFor(game.Data)) Assert.Null(plan.Problem(Input(game), set));
    }

    [Fact]
    public void Json_lists_each_name()
    {
        using var game = Two(PluginStyle.Full, Utf8("One"));
        var edits = JsonDocument.Parse(Edit(game, "--restore-names", "--json").Stdout).RootElement.GetProperty("edits").EnumerateArray().ToList();
        Assert.Equal(2, edits.Count);
        var edit = edits.Single(e => e.GetProperty("record").GetString() == "000800:Extra.esm");
        Assert.Equal(("restore-names", "MISC", "E_One", "Uno", "One", "Extra.esm"), (edit.GetProperty("edit").GetString(), edit.GetProperty("type").GetString(), edit.GetProperty("editorId").GetString(),
            edit.GetProperty("oldName").GetString(), edit.GetProperty("newName").GetString(), edit.GetProperty("master").GetString()));
    }
}
