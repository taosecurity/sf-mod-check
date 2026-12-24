// `text --export` and `edit --import-text` (0.37.0): a plugin's texts go into a table for translation and come back into the field each was in.
// Made-up plugins only.
using System.Globalization;
using System.IO.Compression;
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

public class TextTableTests
{
    const string Head = "FormKey\tType\tEditorID\tField\tNumber\tOriginal\tTranslation";

    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");
    static string Table(Game game) => Path.Combine(game.Dir, "texts.tsv");
    static byte[] Utf8(string text) => [.. Encoding.UTF8.GetBytes(text), 0];
    static readonly Encoding Windows = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    /// <summary>The fields of a type in a record, as stored.</summary>
    static byte[][] Held(string path, string record, string field) => [.. Record(path, record).Subrecords().Where(s => s.Sig == field).Select(s => s.Data)];
    static string[] Texts(string path, string record, string field) => [.. Held(path, record, field).Select(d => Windows.GetString(d).TrimEnd('\0'))];

    static (int Code, string Stdout, string Stderr) Export(Game game, params string[] args) =>
        ExeTests.RunSplit(["text", Input(game), "--export", Table(game), "--data", game.Data, .. args]);

    /// <summary>Exports, and gives the table without its first line; a line break in a cell shows as it is.</summary>
    static string Exported(Game game, params string[] args)
    {
        var (code, stdout, stderr) = Export(game, args);
        Assert.True(code == 0, stdout + stderr);
        var text = Encoding.UTF8.GetString(File.ReadAllBytes(Table(game)));
        Assert.StartsWith("\uFEFF" + Head + "\r\n", text);
        return text[(Head.Length + 3)..];
    }

    /// <summary>A table with these rows, each without its type and name.</summary>
    static string Write(Game game, params (string Key, string Field, int Number, string Original, string Translation)[] rows)
    {
        File.WriteAllText(Table(game), Head + "\r\n" + string.Concat(rows.Select(r => $"{r.Key}\t\t\t{r.Field}\t{r.Number}\t{r.Original}\t{r.Translation}\r\n")));
        return Table(game);
    }

    static string Refused(Game game, params string[] args)
    {
        var (code, stdout, stderr) = Edit(game, args);
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: REFUSED (", stdout);
        Assert.False(File.Exists(New(game)));
        return stdout + stderr;
    }

    /// <summary>Records with texts in many fields. Other fields hold the same words: a quest's alias is called like the quest, and a message has one text twice.</summary>
    static Game Many(PluginStyle style)
    {
        var game = new Game();
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(1);   // 000800
            b.Mod.MiscItems.AddNew("M_Rock").Name = "Rock";
            var msg = b.Mod.Messages.AddNew("M_Msg");
            (msg.Name, msg.Description) = ("Same", "Same");
            foreach (var t in new[] { "Yes", "No", "Yes" }) msg.MenuButtons.Add(new MessageButton { Text = t });
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.Name = "Hunt";
            quest.Aliases = new ExtendedList<AQuestAlias> { new QuestReferenceAlias { ID = 0, Name = "Hunt" } };
            quest.Objectives.Add(new QuestObjective { Index = 10, DisplayText = "Find it" });
            quest.Objectives.Add(new QuestObjective { Index = 20, DisplayText = "Take \"it\"\thome" });
            var book = b.Mod.Books.AddNew("M_Book");
            (book.Name, book.Text) = (" Log", "One\r\nTwo");
            b.Mod.MiscItems.AddNew("M_Blank");
            b.Top<Message>("B_Msg").Description = "Changed";   // its name stays the master's
        });
        return game;
    }

    static readonly string Rows = string.Concat(new[]
    {
        "000804:Mod.esm\tBOOK\tM_Book\tFULL\t1\t Log\t", "000804:Mod.esm\tBOOK\tM_Book\tDESC\t1\t\"One\r\nTwo\"\t",
        "000802:Mod.esm\tMESG\tM_Msg\tDESC\t1\tSame\t", "000802:Mod.esm\tMESG\tM_Msg\tFULL\t1\tSame\t",
        "000802:Mod.esm\tMESG\tM_Msg\tITXT\t1\tYes\t", "000802:Mod.esm\tMESG\tM_Msg\tITXT\t2\tNo\t", "000802:Mod.esm\tMESG\tM_Msg\tITXT\t3\tYes\t",
        "KEY:Base.esm\tMESG\tB_Msg\tDESC\t1\tChanged\t", "KEY:Base.esm\tMESG\tB_Msg\tFULL\t1\tTitle\t",
        "000801:Mod.esm\tMISC\tM_Rock\tFULL\t1\tRock\t",
        "000803:Mod.esm\tQUST\tM_Quest\tFULL\t1\tHunt\t", "000803:Mod.esm\tQUST\tM_Quest\tNNAM\t1\tFind it\t", "000803:Mod.esm\tQUST\tM_Quest\tNNAM\t2\t\"Take \"\"it\"\"\thome\"\t",
    }.Select(r => r + "\r\n"));

    /// <summary>Each row's cells, and the lines a row takes.</summary>
    static List<string[]> Cells(string table)
    {
        var rows = new List<string[]>();
        var (cells, cell, inside) = (new List<string>(), new StringBuilder(), false);
        foreach (var c in table)
            if (c == '"') { if (!inside && cell.Length > 0) cell.Append('"'); inside = !inside; }
            else if (!inside && c is '\t' or '\n' && !inside) { cells.Add(cell.ToString()); cell.Clear(); if (c == '\n') { rows.Add([.. cells]); cells.Clear(); } }
            else if (inside || c != '\r') cell.Append(c);
        return rows;
    }

    /// <summary>Every text gets a row with the field that holds it, also one an override keeps. The same words in another field get none.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Every_text_is_exported_with_its_field(PluginStyle style)
    {
        using var game = Many(style);
        var before = File.ReadAllBytes(Input(game));
        var table = Exported(game);
        var key = Cells(table).First(r => r[2] == "B_Msg")[0][..6];
        Assert.Equal(Order(Rows.Replace("KEY", key)), Order(table));
        Assert.Equal(before, File.ReadAllBytes(Input(game)));

        // a message's fields come in the order the plugin has them
        static string[] Order(string rows) => [.. Cells(rows).Select(r => string.Join('|', r)).Order(StringComparer.Ordinal)];
    }

    /// <summary>What a program does to a table when it saves it.</summary>
    static byte[] Saved(string form, string table) => form switch
    {
        "commas" => [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Again(table, ','))],
        "semicolons" => Encoding.UTF8.GetBytes(Again(table, ';')),
        "utf-16" => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Again(table, '\t'))],
        _ => [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(table)],
    };

    /// <summary>With another separator, each cell in quotes and only LF in it, as spreadsheets write it.</summary>
    static string Again(string table, char separator) =>
        string.Concat(Cells(table).Select(r => string.Join(separator, r.Select(c => $"\"{c.Replace("\r\n", "\n").Replace("\"", "\"\"")}\"")) + "\r\n"));

    /// <summary>One filled row: the CHANGELOG's example.</summary>
    [Fact]
    public void Rows_without_a_translation_are_counted()
    {
        using var game = Many(PluginStyle.Full);
        File.WriteAllBytes(Table(game), Saved("as it is", Head + "\r\n" + Exported(game).Replace("FULL\t1\tRock\t", "FULL\t1\tRock\tStein")));
        Assert.Contains("edit import-text: 1 text from texts.tsv; 12 rows without a translation, 0 with one that is the original", Ok(game, "--import-text", Table(game)));
    }

    /// <summary>Every text changes, in the form a spreadsheet saves the table, and nothing else in the plugin does. A new export has the new texts.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, "as it is")]
    [InlineData(PluginStyle.Medium, "commas")]
    [InlineData(PluginStyle.Light, "semicolons")]
    [InlineData(PluginStyle.Full, "utf-16")]
    public void A_filled_table_goes_back_into_the_plugin(PluginStyle style, string form)
    {
        using var game = Many(style);
        var rows = Cells(Exported(game));
        foreach (var r in rows) r[6] = $"Ü{r[5].Replace("\r\n", "\n")}\n„{r[3]}“ {r[4]}, \"x\";";
        var filled = Head + "\r\n" + string.Concat(rows.Select(r => string.Join('\t', r.Select(c => $"\"{c.Replace("\"", "\"\"")}\"")) + "\r\n"));
        File.WriteAllBytes(Table(game), Saved(form, filled));
        var stdout = Ok(game, "--import-text", Table(game));
        Assert.Contains("; 13 texts imported; ", stdout);
        Assert.DoesNotContain("WARNING", stdout);
        Assert.Contains("edit import-text: 13 texts from texts.tsv; 0 rows without a translation, 0 with one that is the original", stdout);
        Assert.Contains("new text: MISC M_Rock [000801:Mod.esm] FULL 1: \"Rock\" -> \"ÜRock\\n„FULL“ 1, \"x\";\"", stdout);

        var (before, after) = (Records(Input(game)), Records(New(game)));
        Assert.Equal(before.Select(r => (r.Type, r.FormId)), after.Select(r => (r.Type, r.FormId)));
        var left = rows.ToDictionary(r => (r[2], r[3], int.Parse(r[4], CultureInfo.InvariantCulture)));
        foreach (var (a, b) in before.Zip(after))
        {
            var count = new Dictionary<string, int>();
            Assert.Equal(a.Subrecords().Select(s => s.Sig), b.Subrecords().Select(s => s.Sig));
            foreach (var (x, y) in a.Subrecords().Zip(b.Subrecords()))
            {
                var n = count[x.Sig] = count.GetValueOrDefault(x.Sig) + 1;
                if (!left.Remove((PatchLinksTests.Edid(a), x.Sig, n), out var row)) { Assert.Equal(x.Data, y.Data); continue; }
                // the text's own kind of line break, and LF where it had none
                Assert.Equal([.. Windows.GetBytes(row[5].Contains('\r') ? row[6].Replace("\n", "\r\n") : row[6]), 0], y.Data);
            }
        }
        Assert.Empty(left);

        File.Delete(Table(game));
        File.Move(New(game), Input(game), true);
        Assert.Equal(rows.Select(r => string.Join('|', r[..5]) + r[6]).Order(StringComparer.Ordinal), Cells(Exported(game)).Select(r => string.Join('|', r[..5]) + r[5].Replace("\r\n", "\n")).Order(StringComparer.Ordinal));
    }

    static Game Rock(byte[] name)
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Light, b =>
        {
            b.Mod.MiscItems.AddNew("M_Rock").Name = "Rock";
            b.Mod.MiscItems.AddNew("M_Leaf").Name = "Leaf";
        }, null, ("M_Rock", "FULL", _ => name));
        return game;
    }

    /// <summary>A stored text is read as UTF-8 when it is that, and as Windows-1252 otherwise. A new one is stored as Windows-1252 when it can be.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Both_ways_to_store_a_text_are_read(bool utf8)
    {
        using var game = Rock([.. (utf8 ? Encoding.UTF8 : Windows).GetBytes("Calderón’s"), 0]);
        Assert.Contains("\tCalderón’s\t\r\n", Exported(game));
        var stdout = Ok(game, "--import-text", Write(game, ("000800:Mod.esm", "FULL", 1, "Calderón’s", "Übel – 5 €")));
        Assert.Equal([.. Windows.GetBytes("Übel – 5 €"), 0], Held(New(game), "M_Rock", "FULL").Single());
        Assert.DoesNotContain("WARNING", stdout);
    }

    /// <summary>Some texts have the same bytes in Windows-1252 as other letters have in UTF-8 (an accented capital before three dots). The proof
    /// compares the bytes, so such a translation is kept.</summary>
    [Theory]
    [InlineData("TERMINÉ…")]
    [InlineData("Spaß…")]
    public void A_text_whose_bytes_are_also_utf8_is_kept(string text)
    {
        using var game = Rock(Utf8("Rock"));
        Ok(game, "--import-text", Write(game, ("000800:Mod.esm", "FULL", 1, "Rock", text), ("000801:Mod.esm", "FULL", 1, "Leaf", "Blatt")));
        Assert.Equal([.. Windows.GetBytes(text), 0], Held(New(game), "M_Rock", "FULL").Single());
    }

    /// <summary>One letter that Windows-1252 doesn't have makes every new text UTF-8, so that the plugin doesn't mix the two, with a WARNING.</summary>
    [Fact]
    public void A_letter_windows_1252_lacks_makes_the_new_texts_utf8()
    {
        using var game = Rock(Utf8("Rock"));
        var table = Write(game, ("000800:Mod.esm", "FULL", 1, "Rock", "Камень"), ("000801:Mod.esm", "FULL", 1, "Leaf", "é"));
        var stdout = Ok(game, "--import-text", table);
        Assert.Equal(Utf8("Камень"), Held(New(game), "M_Rock", "FULL").Single());
        Assert.Equal(Utf8("é"), Held(New(game), "M_Leaf", "FULL").Single());
        Assert.Contains("WARNING: the new texts are stored as UTF-8, because 1 of them has letters that Windows-1252, which the Creation Kit uses, doesn't have.", stdout);
        Assert.Contains("; 1 warning about how the texts are stored; ", stdout);
        File.Delete(New(game));
        using var json = JsonDocument.Parse(Ok2(game, "--import-text", table, "--json"));
        Assert.StartsWith("the new texts are stored as UTF-8", json.RootElement.GetProperty("warnings")[0].GetString());
        var edit = json.RootElement.GetProperty("edits")[1];
        Assert.Equal(("MISC", "M_Rock", "FULL", 1, "Rock", "Камень"), (edit.GetProperty("type").GetString(), edit.GetProperty("editorId").GetString(), edit.GetProperty("field").GetString(),
            edit.GetProperty("number").GetInt32(), edit.GetProperty("oldText").GetString(), edit.GetProperty("newText").GetString()));
        Assert.Equal("000800:Mod.esm", edit.GetProperty("record").GetString());
    }

    static string Ok2(Game game, params string[] args)
    {
        var (code, stdout, stderr) = Edit(game, args);
        Assert.True(code == 0, stdout + stderr);
        return stdout;
    }

    /// <summary>Rows without a translation, or with the original as one, change nothing, whatever else is in them. The line break of another system is no difference.</summary>
    [Fact]
    public void Empty_and_unchanged_rows_change_nothing()
    {
        using var game = Many(PluginStyle.Full);
        var stdout = Ok(game, "--import-text", Write(game, ("000801:Mod.esm", "FULL", 1, "Rock", "Stein"), ("gone", "FULL", 1, "x", ""), ("000801:Mod.esm", "FULL", 1, "Rock", "  "),
            ("000804:Mod.esm", "DESC", 1, "\"One\nTwo\"", "\"One\r\nTwo\""), ("", "", 0, "", "")));
        Assert.Contains("edit import-text: 1 text from texts.tsv; 3 rows without a translation, 1 with one that is the original", stdout);
        Assert.Equal(["Stein"], Texts(New(game), "M_Rock", "FULL"));
        Assert.Equal(1, Records(Input(game)).Zip(Records(New(game))).Count(p => !p.First.Bytes.AsSpan().SequenceEqual(p.Second.Bytes)));
        File.Delete(New(game));
        Assert.Contains("No row of texts.tsv changes a text: 1 without a translation, 1 with one that is the original", Refused(game, "--import-text", Write(game, ("000801:Mod.esm", "FULL", 1, "Rock", ""), ("000801:Mod.esm", "FULL", 1, "Rock", "Rock"))));
    }

    /// <summary>A row that doesn't fit the plugin refuses the whole table, and the message has its line.</summary>
    [Theory]
    [InlineData("line 3: Mod.esm holds no record 000999:Mod.esm", "000999:Mod.esm", "FULL", 1, "Rock")]
    [InlineData("line 3: Mod.esm holds no record 000801:Other.esm", "000801:Other.esm", "FULL", 1, "Rock")]
    [InlineData("line 3: Mod.esm holds no text 000801:Mod.esm DESC 1", "000801:Mod.esm", "DESC", 1, "Rock")]
    [InlineData("line 3: Mod.esm holds no text 000802:Mod.esm ITXT 4", "000802:Mod.esm", "ITXT", 4, "Yes")]
    [InlineData("line 3: the text of 000801:Mod.esm FULL 1 is \"Rock\" in the plugin, not \"Stone\"", "000801:Mod.esm", "FULL", 1, "Stone")]
    [InlineData("line 3: it isn't sure that 000803:Mod.esm ALID 1 is a text", "000803:Mod.esm", "ALID", 1, "Hunt")]
    [InlineData("line 3: it isn't sure that 000801:Mod.esm EDID 1 is a text", "000801:Mod.esm", "EDID", 1, "M_Rock")]
    [InlineData("line 3: \"Rock\" isn't a FormKey", "Rock", "FULL", 1, "Rock")]
    [InlineData("line 3: \"0\" isn't a field number", "000801:Mod.esm", "FULL", 0, "Rock")]
    [InlineData("line 3: \"-1\" isn't a field number", "000801:Mod.esm", "FULL", -1, "Rock")]
    [InlineData("line 3: line 2 has a translation for the same text (000802:Mod.esm ITXT 1)", "000802:Mod.esm", "ITXT", 1, "Yes")]
    public void A_row_that_does_not_fit_is_refused(string message, string key, string field, int number, string original)
    {
        using var game = Many(PluginStyle.Medium);
        var output = Refused(game, "--import-text", Write(game, ("000802:Mod.esm", "ITXT", 1, "Yes", "Ja"), (key, field, number, original, "Neu")));
        Assert.Contains("1 row of texts.tsv can't be used: " + message + ".", output);
    }

    [Fact]
    public void Every_wrong_row_is_counted_and_the_line_is_the_one_in_the_file()
    {
        using var game = Many(PluginStyle.Full);
        var output = Refused(game, "--import-text", Write(game, [("000804:Mod.esm", "DESC", 1, "\"One\r\nTwo\"", "\"Eins\r\nZwei\""), .. Enumerable.Range(1, 7).Select(i => ($"00090{i}:Mod.esm", "FULL", 1, "x", "y"))]));
        Assert.Contains("7 rows of texts.tsv can't be used: line 5: Mod.esm holds no record 000901:Mod.esm; line 6: ", output);
        Assert.Contains("; and 2 more (--log lists them).", output);
    }

    /// <summary>A file that isn't a table says so and names the place.</summary>
    [Theory]
    [InlineData("isn't a table of texts: its first line has to name the columns FormKey, Field, Number, Original, Translation", "Some notes\r\n")]
    [InlineData("isn't a table of texts", "")]
    [InlineData("Line 2 of ", Head + "\n000801:Mod.esm\t\t\tFULL\t1\tRock\t\"Stein\n\n")]
    [InlineData("a quote mark opens a cell there and none closes it", Head + "\n000801:Mod.esm\t\t\tFULL\t1\tRock\t\"Stein\n\n")]
    [InlineData("can't be read: there is text after the quote mark that closes a cell", Head + "\n000801:Mod.esm\t\t\tFULL\t1\tRock\t\"Stein\" neu\n")]
    [InlineData("its translation holds a zero character", Head + "\n000801:Mod.esm\t\t\tFULL\t1\tRock\tSt\0ein\n")]
    public void A_broken_table_is_refused(string message, string table)
    {
        using var game = Many(PluginStyle.Full);
        File.WriteAllText(Table(game), table);
        Assert.Contains(message, Refused(game, "--import-text", Table(game)));
    }

    [Fact]
    public void A_table_in_another_encoding_or_a_missing_one_is_refused()
    {
        using var game = Many(PluginStyle.Full);
        File.WriteAllBytes(Table(game), Windows.GetBytes(Head + "\n000801:Mod.esm\t\t\tFULL\t1\tRock\tKöder\n"));
        Assert.Contains("isn't UTF-8 or Unicode text", Refused(game, "--import-text", Table(game)));
        Assert.Contains("can't be read (", Refused(game, "--import-text", Path.Combine(game.Dir, "none.tsv")));
    }

    /// <summary>A quote mark inside a cell that doesn't start with one, and columns in another order with others between them, are read.</summary>
    [Fact]
    public void Columns_are_found_by_their_names()
    {
        using var game = Many(PluginStyle.Full);
        File.WriteAllText(Table(game), "Notes,Translation,Original,Number,Field,FormKey\nx,6\" Stein,Rock,1,FULL,000801:Mod.esm\nshort,\n");
        Ok(game, "--import-text", Table(game));
        Assert.Equal(["6\" Stein"], Texts(New(game), "M_Rock", "FULL"));
    }

    /// <summary>A planet's ANAM holds its name too, and only some other types have a text in ANAM. A deleted record shows no text, also when its fields are still there.</summary>
    [Fact]
    public void The_same_words_elsewhere_and_a_deleted_record_are_no_texts()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            var planet = b.Mod.Planets.AddNew("M_Planet");
            planet.Name = "Veyra";
            planet.Components.Add(new FullNameComponent { Name = "Veyra" });
            b.Mod.MiscItems.AddNew("M_Gone").Name = "Gone";
        });
        Changed(game, "MISC", r => new(r.FormId, null) { Flags = r.Flags | Flags.Deleted });
        Assert.Equal([["000800:Mod.esm", "PNDT", "M_Planet", "FULL", "1", "Veyra", ""]], Cells(Exported(game)));
    }

    /// <summary>Mutagen can't read an armor with a field at the wrong place (CleanUnreadableTests): its name isn't exported, and a WARNING says so.</summary>
    [Fact]
    public void The_texts_of_a_record_mutagen_cant_read_are_counted()
    {
        using var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            var vest = b.Mod.Armors.AddNew("M_Vest");
            vest.Name = "Vest";
            vest.WorldModel = new GenderedItem<Model?>(new Model { File = @"Made\Up.nif" }, new Model { File = @"Made\Up2.nif" });
            b.Mod.MiscItems.AddNew("M_Rock").Name = "Rock";
        });
        Changed(game, "ARMO", r => new(r.FormId, body =>
        {
            var fields = Subrecords.Parse(body, out _);
            return PluginEdit.PackFields(fields.Where(f => f.Type != "FLLD").Concat([("FLLD", BitConverter.GetBytes(1u)), ("FLLD", BitConverter.GetBytes(1u))]));
        }));
        var (code, stdout, stderr) = Export(game);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("WARNING: not exported: ARMO M_Vest [000800:Mod.esm]: Mutagen can't read this record, which has 1 text field\n", stdout.ReplaceLineEndings("\n"));
        Assert.Contains("RESULT: text: exported 1 text in 1 record of Mod.esm; WARNING: 1 not exported", stdout);
    }

    /// <summary>Changes the plugin's records of one type as raw bytes.</summary>
    static void Changed(Game game, string type, Func<SfModCheck.RawRecord, PluginEdit.RecordChange> change)
    {
        var bytes = File.ReadAllBytes(Input(game));
        File.WriteAllBytes(Input(game), PluginEdit.Rewrite(bytes, bytes[..(24 + (int)BitConverter.ToUInt32(bytes, 4))], (r, _) => r.Sig == type ? change(r) : null));
    }

    /// <summary>When the record has more or fewer such fields with the text than Mutagen lists, no field is sure: not exported, with a WARNING, and not imported.</summary>
    [Fact]
    public void A_text_whose_field_is_not_sure_stays_out()
    {
        using var game = Many(PluginStyle.Full);
        var raw = RawPlugin.Read(Input(game));
        var rock = raw.Records().Single(r => PatchLinksTests.Edid(r) == "M_Rock");
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [rock.FormId] = rock.WithSubrecords([.. rock.Subrecords(), ("FULL", Utf8("Rock"))]) });
        raw.Write(Input(game));
        var (code, stdout, stderr) = Export(game);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("WARNING: not exported: MISC M_Rock [000801:Mod.esm] Name: it isn't sure which field holds this text", stdout);
        Assert.Contains("RESULT: text: exported 12 texts in 4 records of Mod.esm; WARNING: 1 not exported", stdout);
        Assert.DoesNotContain("M_Rock", File.ReadAllText(Table(game)));
        Assert.Contains("line 2: it isn't sure that 000801:Mod.esm FULL 1 is a text", Refused(game, "--import-text", Write(game, ("000801:Mod.esm", "FULL", 1, "Rock", "Stein"))));
    }

    [Fact]
    public void Export_reports_what_it_wrote()
    {
        using var game = Many(PluginStyle.Full);
        var (code, stdout, stderr) = Export(game, "--type", "MISC,QUST");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"Wrote {Table(game)}: 4 texts in 2 records.", stdout);
        Assert.EndsWith("RESULT: text: exported 4 texts in 2 records of Mod.esm", stdout.TrimEnd());
        File.Delete(Table(game));
        (code, stdout, _) = Export(game, "--json");
        using var json = JsonDocument.Parse(stdout);
        var root = json.RootElement;
        Assert.Equal((0, "done", "Mod.esm", 13, 5, 0), (code, root.GetProperty("result").GetString(), root.GetProperty("plugin").GetString(), root.GetProperty("texts").GetInt32(), root.GetProperty("records").GetInt32(), root.GetProperty("notExported").GetArrayLength()));
        Assert.Equal(Table(game), root.GetProperty("export").GetString());
    }

    /// <summary>A table can hold someone's work, so an existing file is never replaced. Nor is anything else written over.</summary>
    [Fact]
    public void Export_writes_only_a_new_file()
    {
        using var game = Many(PluginStyle.Full);
        File.WriteAllText(Table(game), "work");
        var (code, stdout, stderr) = Export(game);
        Assert.Equal(2, code);
        Assert.Contains("exists already, and it can hold a translation", stderr);
        Assert.Contains("RESULT: CANNOT CHECK (the --export file exists already)", stdout);
        Assert.Equal("work", File.ReadAllText(Table(game)));
        File.Delete(Table(game));
        foreach (var (args, why) in new (string[], string)[] { (["--lint"], "--export and --lint don't go in one run"), (["--out", Path.Combine(game.Dir, "o.txt")], "--export and --out don't go in one run"),
            (["--log", Table(game)], "is the same file as the --log file") })
        {
            (code, stdout, stderr) = Export(game, args);
            Assert.Equal(2, code);
            Assert.Contains(why, stderr);
            Assert.False(File.Exists(Table(game)));
        }
        (code, _, stderr) = ExeTests.RunSplit(["text", Input(game), "--export", Path.Combine(game.Dir, "x.esm"), "--data", game.Data]);
        Assert.Equal(2, code);
        Assert.Contains("a table of texts", stderr);
    }

    [Fact]
    public void A_table_is_for_one_plugin()
    {
        using var game = Many(PluginStyle.Full);
        game.Mod("Second.esm", PluginStyle.Light, b => b.Mod.MiscItems.AddNew("S_Rock").Name = "Rock");
        (int, string, string) Zip(params string[] plugins)
        {
            var zip = Path.Combine(game.Sub("zips" + plugins.Length), "Mod.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) foreach (var p in plugins) z.CreateEntryFromFile(Path.Combine(game.Data, p), p);
            return ExeTests.RunSplit(["text", zip, "--export", Table(game), "--data", game.Data]);
        }
        var (code, stdout, stderr) = Zip("Mod.esm", "Second.esm");
        Assert.True(code == 2 && stderr.Contains("holds 2 plugins, and a table is for one"), stdout + stderr);
        Assert.False(File.Exists(Table(game)));
        (code, stdout, stderr) = Zip("Mod.esm");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("exported 13 texts in 5 records of Mod.esm", stdout);
    }

    [Fact]
    public void A_localized_plugin_is_refused_both_ways()
    {
        using var game = Many(PluginStyle.Full);
        var table = Write(game, ("000801:Mod.esm", "FULL", 1, "Rock", "Stein"));
        EditNameRestoreTests.Localize(game, "Mod.esm");
        Assert.Contains("RESULT: REFUSED (Mod.esm is localized: its text lives in Strings", Refused(game, "--import-text", table));
        File.Delete(table);
        var (code, stdout, stderr) = Export(game);
        Assert.Equal(2, code);
        Assert.Contains(@"Mod.esm is localized: its text is in Strings\Mod_<language>.STRINGS", stderr);
        Assert.Contains("RESULT: CANNOT CHECK (the plugin is localized)", stdout);
        Assert.False(File.Exists(table));
    }

    [Fact]
    public void It_goes_with_new_names_and_the_light_flag()
    {
        using var game = Many(PluginStyle.Full);
        Ok(game, "--import-text", Write(game, ("000801:Mod.esm", "FULL", 1, "Rock", "Stein"), ("000802:Mod.esm", "ITXT", 3, "Yes", "Ja"), ("000802:Mod.esm", "ITXT", 2, "No", "Nein")), "--rename-editorids", "M_=New_", "--set-light");
        Assert.Equal(["Stein"], Texts(New(game), "New_Rock", "FULL"));
        Assert.Equal(["Yes", "Nein", "Ja"], Texts(New(game), "New_Msg", "ITXT"));
    }

    [Theory]
    [InlineData("--set-text", "M_Msg", "--text", "x")]
    [InlineData("--restore-names")]
    [InlineData("--fix-lists")]
    [InlineData("--persistent", "on", "M_Rock")]
    [InlineData("--redirect", "M_Rock=M_Blank")]
    [InlineData("--remove", "M_Rock")]
    [InlineData("--compact", "light")]
    [InlineData("--renumber", "000900")]
    [InlineData("--drop-master", "Base.esm")]
    [InlineData("--add-master", "Base.esm")]
    [InlineData("--sort-masters")]
    public void Other_edits_need_a_run_of_their_own(params string[] other)
    {
        Assert.Null(EditCommand.Parse(["Mod.esm", "--out", "New.esm", "--import-text", "t.tsv", .. other], out var error, out _));
        Assert.StartsWith($"{other[0]} and --import-text don't go in one run: run edit with --import-text first, ", error);
    }

    [Fact]
    public void The_option_takes_one_table()
    {
        Assert.Null(EditCommand.Parse(["Mod.esm", "--import-text", "a.tsv", "--import-text", "b.tsv"], out var error, out _));
        Assert.StartsWith("give --import-text once per run (got a.tsv and b.tsv).", error);
        Assert.Null(EditCommand.Parse(["Mod.esm", "--import-text", " "], out error, out _));
        Assert.StartsWith("--import-text needs a table", error);
    }

    /// <summary>The new file is kept only after the second reader read all texts of the changed record, not only the new one.</summary>
    [Fact]
    public void The_second_reader_is_part_of_the_diff_proof()
    {
        using var game = Many(PluginStyle.Full);
        var log = Path.Combine(game.Dir, "edit.log");
        Ok(game, "--import-text", Write(game, ("000802:Mod.esm", "ITXT", 2, "No", "Nein")), "--log", log);
        Assert.Contains("edit: import-text: second reader: 5 texts of 1 records are as they should be", File.ReadAllText(log));
    }

    /// <summary>The log never goes over the table.</summary>
    [Fact]
    public void The_log_is_not_the_table()
    {
        using var game = Many(PluginStyle.Full);
        var table = Write(game, ("000801:Mod.esm", "FULL", 1, "Rock", "Stein"));
        var before = File.ReadAllBytes(table);
        var (code, _, stderr) = Edit(game, "--import-text", table, "--log", table);
        Assert.Equal(2, code);
        Assert.Contains("that is the table of --import-text", stderr);
        Assert.Equal(before, File.ReadAllBytes(table));
    }

    static (TextImport Plan, MasterSet Masters) Planned(Game game, string table)
    {
        var bytes = File.ReadAllBytes(Input(game));
        var (style, masters, _, records) = PluginEdit.Layout(bytes);
        var ids = new IdMap("Mod.esm", style, masters.Select(m => (m, Style.Full)));
        return (TextImport.Plan(table, bytes, records, ids, masters, Input(game), m => Path.Combine(game.Data, m), _ => Style.Full, [game.Data]), DataFolder.MastersFor(game.Data));
    }

    /// <summary>The second reader makes the table again: a text that didn't change, one that did by mistake, and one too many are all found.</summary>
    [Theory]
    [InlineData("the text of 000802:Mod.esm ITXT 2 reads \"No\" in the new file, not \"Nein\"", "ITXT", 1, "No")]
    [InlineData("the text of 000802:Mod.esm ITXT 1 reads \"Ja\" in the new file, not \"Yes\"", "ITXT", 0, "Ja")]
    [InlineData("the text of 000802:Mod.esm ITXT 3 isn't found in the new file", "ITXT", 2, "")]
    [InlineData(null, "ITXT", 1, "Nein")]
    public void The_second_reader_compares_every_text_of_the_changed_records(string? expected, string field, int nth, string text)
    {
        using var game = Many(PluginStyle.Full);
        var (plan, masters) = Planned(game, Write(game, ("000802:Mod.esm", "ITXT", 2, "No", "Nein")));
        using var _ = masters;
        var raw = RawPlugin.Read(Input(game));
        var msg = raw.Records().Single(r => PatchLinksTests.Edid(r) == "M_Msg");
        var subs = msg.Subrecords();
        void Put(int n, string t) { var at = Enumerable.Range(0, subs.Count).Where(i => subs[i].Sig == field).ElementAt(n); subs[at] = (field, Utf8(t)); }
        Put(1, "Nein");
        Put(nth, text);
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [msg.FormId] = msg.WithSubrecords(subs) });
        raw.Write(Input(game));
        Assert.Equal(expected, plan.Problem(Input(game), masters, _ => Style.Full));
    }

    /// <summary>The proof compares each field of the record on its own: another of the same type that changed too stops it.</summary>
    [Fact]
    public void A_wrong_byte_beside_the_new_text_is_found()
    {
        using var game = Many(PluginStyle.Full);
        var table = Write(game, ("000802:Mod.esm", "ITXT", 1, "Yes", "Ja"), ("000802:Mod.esm", "ITXT", 3, "Yes", "Jo"));
        EditProof.CorruptForTest = bytes =>
        {
            var at = Enumerable.Range(0, bytes.Length - 9).First(i => bytes.AsSpan(i, 9).SequenceEqual("ITXT\x03\0No\0"u8));
            bytes[at + 6] = (byte)'G';
            return bytes;
        };
        try
        {
            var (code, stdout, _) = Edit(game, "--import-text", table);
            Assert.Equal(1, code);
            Assert.Contains("its ITXT field (field ", stdout);
            Assert.Contains("RESULT: NOT KEPT (the diff proof failed", stdout);
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }
}
