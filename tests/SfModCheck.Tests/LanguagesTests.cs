// text --languages and --string-id (Languages.cs, 0.37.1): a plugin's text in every language. Every plugin and table here
// is made by the test (made-up names).
using System.Text;
using System.Text.Json.Nodes;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;
using BuildKit;
using Xunit;

namespace SfModCheck.Tests;

public class LanguagesTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>A made-up localized mod, "Mod.esm": a misc item whose name differs in French, and a book.</summary>
    sealed class Fixture : Sandbox
    {
        public readonly string Data, Folder, Strings, Plugin;
        public PluginInfo Info;
        readonly LoadOrderSetup load;

        public Fixture(bool localized = true)
        {
            Data = Sub("Data");
            Folder = Sub("mod");
            Strings = Path.Combine(Folder, "Strings");
            Plugin = Path.Combine(Folder, "Mod.esm");
            var m = Plug.New(localized);
            var rock = m.MiscItems.AddNew("L_Rock");
            var name = Localized.Text("Lucky Rock");
            name.Set(Language.French, "Caillou porte-bonheur été");
            name.Set(Language.Japanese, "幸運の石");
            rock.Name = localized ? name : "Lucky Rock";
            var book = m.Books.AddNew("L_Book");
            book.Name = localized ? Localized.Text("Field Guide") : "Field Guide";
            book.Text = localized ? Localized.Text("Page one.") : "Page one.";
            using (var g = new GameData(Data, [Folder])) PluginWriter.Write(m, Folder, g, NoGap);
            load = LoadOrderSetup.Build(Folder, new LoadOrderSetup.PluginOrder(["Mod.esm"], new(), "test", Exact: true), []);
            Info = Assert.Single(load.Plugins);
        }

        public Languages.Result Read(string? language = null, uint? id = null, bool records = true, params string[] types) =>
            Languages.Read(new(Plugin, Folder, records ? Info : null, language, id, types.Length > 0 ? types.ToHashSet() : null));

        /// <summary>A table's path as it is spelled on disk (Mutagen writes "Mod_fr.STRINGS"): on Linux "Mod_fr.strings"
        /// is another file.</summary>
        public string Table(string code, string kind)
        {
            var name = $"Mod_{code}.{kind}";
            return Directory.EnumerateFiles(Strings).SingleOrDefault(p => Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? Path.Combine(Strings, name);
        }

        public override void Dispose()
        {
            foreach (var p in load.Plugins) p.Mod.Dispose();
            base.Dispose();
        }
    }

    /// <summary>A table file as the game reads it, written by hand.</summary>
    static byte[] TableBytes(bool prefixed, params (uint Id, string Text)[] strings)
    {
        using var data = new MemoryStream();
        var entries = new List<(uint, uint)>();
        foreach (var (id, text) in strings)
        {
            entries.Add((id, (uint)data.Length));
            var bytes = Encoding.UTF8.GetBytes(text + "\0");
            if (prefixed) data.Write(BitConverter.GetBytes(bytes.Length));
            data.Write(bytes);
        }
        using var o = new MemoryStream();
        using var w = new BinaryWriter(o);
        w.Write((uint)entries.Count);
        w.Write((uint)data.Length);
        foreach (var (id, at) in entries) { w.Write(id); w.Write(at); }
        w.Write(data.ToArray());
        w.Flush();
        return o.ToArray();
    }

    static uint IdOf(Languages.Result r, string editorId, string field) =>
        r.Records.Single(x => x.EditorId == editorId).Strings.Single(s => s.Field == field).Id!.Value;

    static string All(Languages.Result r, int max = 0) => string.Join("\n", Languages.Lines(r, max)) + "\nRESULT: " + Languages.Summary(r);

    [Fact]
    public void Lists_each_records_text_in_the_chosen_language_and_its_table()
    {
        using var f = new Fixture();
        var r = f.Read("French");
        Assert.Equal("fr", r.Language);
        Assert.Equal(Languages.GameCodes, r.Shipped);
        Assert.Empty(r.NotShipped);
        Assert.Empty(r.MissingStrings);
        Assert.Empty(r.CountDifferences());
        Assert.Equal(0, r.ExitCode);
        var rock = Assert.Single(r.Records.Single(x => x.EditorId == "L_Rock").Strings);
        Assert.Equal("Caillou porte-bonheur été", rock.Text);
        Assert.Equal("strings", rock.Table);
        var text = r.Records.Single(x => x.EditorId == "L_Book").Strings.Single(s => s.Text == "Page one.");
        Assert.Equal("dlstrings", text.Table);
        Assert.Contains("every language has the same string IDs", Languages.Summary(r));
        Assert.Equal("幸運の石", f.Read("ja").Records.Single(x => x.EditorId == "L_Rock").Strings[0].Text);
        Assert.Equal("Lucky Rock", f.Read().Records.Single(x => x.EditorId == "L_Rock").Strings[0].Text);
    }

    [Fact]
    public void Reports_a_string_one_language_lacks_and_the_counts_that_differ()
    {
        using var f = new Fixture();
        var before = f.Read();
        var (rock, book) = (IdOf(before, "L_Rock", "Name"), IdOf(before, "L_Book", "Name"));
        File.WriteAllBytes(f.Table("fr", "strings"), TableBytes(false, (book, "Guide")));
        File.Delete(f.Table("de", "dlstrings"));
        var r = f.Read("fr");
        Assert.Equal(1, r.ExitCode);
        Assert.Equal(2, r.MissingStrings.Count);
        var m = r.MissingStrings.Single(x => x.Id == rock);
        Assert.Equal(("strings", "en", "Lucky Rock"), (m.Kind, m.ShownIn, m.Text));
        Assert.Equal(["fr"], m.Lacking);
        Assert.Contains("L_Rock", m.UsedBy);
        Assert.Equal(["de"], r.MissingStrings.Single(x => x.Kind == "dlstrings").Lacking);
        Assert.Equal(["strings", "dlstrings"], r.CountDifferences().Select(d => d.Kind));
        var use = Assert.Single(r.Records.Single(x => x.EditorId == "L_Rock").Strings);
        Assert.Null(use.Text);
        Assert.Contains("en", use.Elsewhere);
        Assert.Equal(1, r.Unresolved);
        var all = All(r);
        Assert.Contains($"0x{rock:X8} .strings not in fr; en: \"Lucky Rock\"", all);
        Assert.Contains("MISSING in \"fr\"", all);
        Assert.Contains(".strings counts differ: en 2, de 2, es 2, fr 1", all);
        Assert.Contains("RESULT: MISSING: Mod.esm: 9 languages, ", all);
        // a cut list says how to see the rest
        Assert.Contains("  ... 1 more missing strings not shown (--max 0 shows all)", Languages.Lines(r, 1));
    }

    [Fact]
    public void With_types_only_the_strings_of_those_records_can_be_missing()
    {
        using var f = new Fixture();
        var book = IdOf(f.Read(), "L_Book", "Name");
        File.WriteAllBytes(f.Table("fr", "strings"), TableBytes(false, (book, "Guide")));   // the rock's name is missing
        var r = f.Read("fr", types: "BOOK");
        Assert.Empty(r.MissingStrings);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains("; every language has the strings of the chosen record types", Languages.Summary(r));
        r = f.Read("fr", types: "MISC");
        Assert.Contains("L_Rock", Assert.Single(r.MissingStrings).UsedBy);
        Assert.Equal(1, r.ExitCode);
        Assert.Equal(1, f.Read("fr").ExitCode);   // every type
    }

    [Fact]
    public void A_string_no_table_holds_is_missing_even_with_one_language()
    {
        using var f = new Fixture();
        var book = IdOf(f.Read(), "L_Book", "Name");
        foreach (var path in Directory.GetFiles(f.Strings)) if (!path.Contains("_en.", StringComparison.OrdinalIgnoreCase)) File.Delete(path);
        File.WriteAllBytes(f.Table("en", "strings"), TableBytes(false, (book, "Field Guide")));
        var r = f.Read();
        Assert.Equal(["en"], r.Shipped);
        Assert.Equal(1, r.Unresolved);
        Assert.Equal(1, r.ExitCode);
        Assert.Contains("MISSING in \"en\" and in every other language read", All(r));
        Assert.Contains("1 record string missing in \"en\"", Languages.Summary(r));
    }

    [Fact]
    public void Bytes_that_dont_decode_are_reported()
    {
        using var f = new Fixture();
        var id = IdOf(f.Read(), "L_Rock", "Name");
        var book = IdOf(f.Read(), "L_Book", "Name");
        var table = TableBytes(false, (id, "Lead#s Log"), (book, "Guide"));
        table[Array.IndexOf(table, (byte)'#')] = 0x92;   // a Windows-1252 apostrophe in a UTF-8 language
        File.WriteAllBytes(f.Table("zhhans", "strings"), table);
        var r = f.Read();
        var bad = Assert.Single(r.Undecoded);
        Assert.Equal(("zhhans", "strings", id), (bad.Language, bad.Kind, bad.Id));
        Assert.Empty(r.MissingStrings);
        Assert.Equal(0, r.ExitCode);
        Assert.Equal("Mod.esm: 9 languages, " + r.Tables.Count + " tables; every language has the same string IDs; 1 string has bytes that don't decode", Languages.Summary(r));
        Assert.Contains("\"Lead\uFFFDs Log\" (has bytes that don't decode)", All(f.Read(id: id)));
        Assert.Contains($"    0x{id:X8} .strings zhhans: \"Lead\uFFFDs Log\"", All(r));
        Assert.Single(JsonNode.Parse(Languages.Json(r).ToJsonString())!["undecoded"]!.AsArray());
    }

    // found on a real Creation: a .dlstrings table held empty entries under the IDs of dialogue lines, and the lines
    // were listed with that empty text
    [Fact]
    public void A_field_is_read_from_its_own_table_when_another_holds_the_same_id()
    {
        using var f = new Fixture();
        var id = IdOf(f.Read(), "L_Rock", "Name");
        File.WriteAllBytes(f.Table("fr", "dlstrings"), TableBytes(true, (id, "from the wrong table")));
        var use = Assert.Single(f.Read("fr").Records.Single(x => x.EditorId == "L_Rock").Strings);
        Assert.Equal(("strings", "Caillou porte-bonheur été"), (use.Table, use.Text));
        // and an ID that only another table holds is missing
        File.WriteAllBytes(f.Table("fr", "strings"), TableBytes(false, (999999, "x")));
        var r = f.Read("fr");
        Assert.Null(Assert.Single(r.Records.Single(x => x.EditorId == "L_Rock").Strings).Text);
        Assert.Contains("L_Rock", r.MissingStrings.Single(m => m.Id == id && m.Kind == "strings").UsedBy);
        Assert.Null(r.MissingStrings.Single(m => m.Id == id && m.Kind == "dlstrings").UsedBy);
    }

    [Fact]
    public void Looks_up_one_id_and_says_which_table_holds_it()
    {
        using var f = new Fixture();
        var id = IdOf(f.Read(), "L_Book", "Text");
        var r = f.Read(id: id);
        Assert.Equal(9, r.Hits.Count);
        Assert.All(r.Hits, h => Assert.Equal(("dlstrings", "Page one."), (h.Kind, h.Text)));
        Assert.Contains("L_Book", Assert.Single(r.IdUsedBy));
        Assert.Equal(0, r.ExitCode);
        Assert.Contains($"ID 0x{id:X8} is in .dlstrings of Mod.esm, 9 languages", Languages.Summary(r));
        var none = f.Read(id: 0x7FFFFFFF, records: false);
        Assert.Equal(1, none.ExitCode);
        Assert.Contains("NOT FOUND", Languages.Summary(none));
        Assert.Contains("records were not read", All(none));
    }

    [Fact]
    public void Reads_tables_from_the_plugins_archive_and_a_loose_file_wins()
    {
        using var f = new Fixture();
        var files = Directory.GetFiles(f.Strings).Select(p => ("strings/" + Path.GetFileName(p).ToLowerInvariant(), File.ReadAllBytes(p))).ToArray();
        File.WriteAllBytes(Path.Combine(f.Folder, "Mod - Main.ba2"), Ba2(files));
        Directory.Delete(f.Strings, true);
        var r = f.Read("fr");
        Assert.Equal(0, r.ExitCode);
        Assert.Equal(9, r.Shipped.Count);
        Assert.StartsWith("Mod - Main.ba2: ", r.Tables[0].From);
        Assert.Contains("tables from Mod - Main.ba2", All(r));
        Assert.Equal("dlstrings", r.Records.Single(x => x.EditorId == "L_Book").Strings.Single(s => s.Text == "Page one.").Table);
        var id = IdOf(r, "L_Rock", "Name");
        Directory.CreateDirectory(f.Strings);
        File.WriteAllBytes(f.Table("fr", "strings"), TableBytes(false, (id, "Loose")));
        var again = f.Read("fr", id: id);
        Assert.Equal("Loose", again.Hits.Single(h => h.Language == "fr").Text);
        var table = again.Tables.Single(t => t.Language == "fr" && t.Kind == "strings");
        Assert.Contains("Mod - Main.ba2", Assert.Single(table.Also));
    }

    [Fact]
    public void Another_plugins_tables_are_not_taken()
    {
        using var f = new Fixture();
        File.WriteAllBytes(Path.Combine(f.Strings, "Mod_Extra_en.strings"), TableBytes(false, (999, "Other")));
        File.WriteAllBytes(Path.Combine(f.Strings, "Modern_en.strings"), TableBytes(false, (998, "Other")));
        var r = f.Read();
        Assert.Equal(0, r.ExitCode);
        Assert.Empty(r.MissingStrings);
    }

    [Fact]
    public void A_damaged_table_is_not_checked_and_never_counted_as_empty()
    {
        using var f = new Fixture();
        var bytes = File.ReadAllBytes(f.Table("fr", "strings"));
        File.WriteAllBytes(f.Table("fr", "strings"), bytes[..^3]);
        var r = f.Read();
        Assert.Equal(2, r.ExitCode);
        Assert.True(r.NotChecked.Any(n => n.Contains("Mod_fr.strings", StringComparison.OrdinalIgnoreCase) && n.Contains("cut or damaged")), string.Join("|", r.NotChecked));
        Assert.Empty(r.MissingStrings);
        Assert.Empty(r.CountDifferences());
        Assert.Contains("not read", All(r));
        Assert.StartsWith("NOT CHECKED", Languages.Summary(r));
        // the damaged language itself: its names are "not read", never "missing"
        var fr = f.Read("fr");
        Assert.Equal(0, fr.Unresolved);
        Assert.DoesNotContain("MISSING", All(fr));
        Assert.True(Assert.Single(fr.Records.Single(x => x.EditorId == "L_Rock").Strings).NotRead);
        Assert.DoesNotContain("not in: fr", All(f.Read(id: IdOf(f.Read(), "L_Rock", "Name"))));
    }

    [Fact]
    public void What_was_found_is_said_beside_what_wasnt_checked()
    {
        using var f = new Fixture();
        var id = IdOf(f.Read(), "L_Rock", "Name");
        File.WriteAllBytes(f.Table("fr", "strings"), File.ReadAllBytes(f.Table("fr", "strings"))[..^3]);
        File.Delete(f.Table("de", "dlstrings"));
        var r = f.Read();
        Assert.Equal(2, r.ExitCode);
        Assert.Matches("^NOT CHECKED: .*Mod_fr.(strings|STRINGS) can't be read: .*; MISSING: Mod.esm: 9 languages, [0-9]+ tables; 1 string missing in some language$", Languages.Summary(r));
        Assert.Matches("^NOT CHECKED: .*; ID 0x[0-9A-F]{8} is in .strings of Mod.esm, 8 languages$", Languages.Summary(f.Read(id: id)));
    }

    [Fact]
    public void An_archive_that_cant_be_read_makes_no_string_missing()
    {
        using var f = new Fixture();
        foreach (var path in Directory.GetFiles(f.Strings, "*", SearchOption.TopDirectoryOnly).Where(p => p.EndsWith(".dlstrings", StringComparison.OrdinalIgnoreCase))) File.Delete(path);
        File.WriteAllText(Path.Combine(f.Folder, "Mod - Main.ba2"), "damaged, not BTDX at all......");
        var r = f.Read();
        Assert.Equal(2, r.ExitCode);
        Assert.Empty(r.MissingStrings);
        Assert.Empty(r.CountDifferences());
        Assert.Empty(r.NotShipped);
        Assert.Equal(0, r.Unresolved);
        Assert.StartsWith("NOT CHECKED: Mod - Main.ba2 can't be read", Languages.Summary(r));
    }

    [Fact]
    public void A_copy_of_a_table_is_ignored_and_said_so()
    {
        using var f = new Fixture();
        File.Copy(f.Table("en", "strings"), Path.Combine(f.Strings, "Mod_en - Copy.strings"));
        var r = f.Read();
        Assert.Equal(0, r.ExitCode);
        Assert.Equal(9, r.Shipped.Count);
        Assert.Contains("ignored, its name gives no language: ", All(r));
    }

    [Fact]
    public void A_localized_plugin_with_no_tables_is_not_checked()
    {
        using var f = new Fixture();
        Directory.Delete(f.Strings, true);
        var r = f.Read();
        Assert.Equal(2, r.ExitCode);
        Assert.Contains("no string table was found", Assert.Single(r.NotChecked));
        Assert.Empty(r.Records.SelectMany(x => x.Strings).Where(s => s.Text != null));
    }

    [Fact]
    public void A_language_the_plugin_lacks_or_the_game_has_no_code_for_is_refused()
    {
        using var f = new Fixture();
        foreach (var path in Directory.GetFiles(f.Strings, "Mod_pl.*")) File.Delete(path);
        var r = f.Read("pl");
        Assert.Equal(2, r.ExitCode);
        Assert.Contains("no string table for \"pl\"", Assert.Single(r.NotChecked));
        Assert.Equal(["pl"], r.NotShipped);
        Assert.Empty(r.Records.SelectMany(x => x.Strings));
        Assert.DoesNotContain("records with text", All(r));
        Assert.StartsWith("NOT CHECKED: Mod.esm has no string table for \"pl\"", Languages.Summary(r));
        var bad = f.Read("klingon");
        Assert.Equal(2, bad.ExitCode);
        Assert.Contains("isn't a language code", Assert.Single(bad.NotChecked));
    }

    [Fact]
    public void A_plugin_that_isnt_localized_has_one_language()
    {
        using var f = new Fixture(localized: false);
        var r = f.Read("fr");
        Assert.False(r.Localized);
        Assert.Equal(0, r.ExitCode);
        Assert.Empty(r.Tables);
        Assert.Equal("Lucky Rock", r.Records.Single(x => x.EditorId == "L_Rock").Strings[0].Text);
        Assert.Contains("isn't localized: one language", Languages.Summary(r));
        Assert.Contains("(3 strings in 2 records)", Languages.Summary(r));
        var lookup = f.Read(id: 5);
        Assert.Equal(1, lookup.ExitCode);
        Assert.Contains("no string table to hold ID", Languages.Summary(lookup));
    }

    [Fact]
    public void Json_holds_everything()
    {
        using var f = new Fixture();
        File.Delete(f.Table("it", "dlstrings"));
        var r = f.Read();
        var j = JsonNode.Parse(Languages.Json(r).ToJsonString())!;
        Assert.Equal("Mod.esm", (string)j["plugin"]!);
        Assert.Equal(9, j["languages"]!.AsArray().Count);
        Assert.Equal("dlstrings", (string)j["countsDiffer"]![0]!["table"]!);
        Assert.Equal(0, (int)j["countsDiffer"]![0]!["counts"]!["it"]!);
        Assert.Equal(r.MissingStrings.Count, j["missing"]!.AsArray().Count);
        Assert.Equal(2, j["records"]!.AsArray().Count);
        var one = JsonNode.Parse(Languages.Json(f.Read(id: IdOf(r, "L_Rock", "Name"))).ToJsonString())!;
        Assert.Equal(9, one["foundIn"]!.AsArray().Count);
        Assert.Single(one["usedBy"]!.AsArray());
    }

    /// <summary>A version 1 general BA2 holding these files stored.</summary>
    static byte[] Ba2((string Name, byte[] Data)[] files)
    {
        long dataAt = 24 + 36L * files.Length;
        long nameAt = dataAt + files.Sum(x => (long)x.Data.Length);
        using var o = new MemoryStream();
        using var w = new BinaryWriter(o);
        byte[] T(string s) => Encoding.ASCII.GetBytes(s);
        w.Write(T("BTDX")); w.Write(1u); w.Write(T("GNRL")); w.Write((uint)files.Length); w.Write((ulong)nameAt);
        long at = dataAt;
        foreach (var x in files)
        {
            w.Write(0u); w.Write(T("str\0")); w.Write(0u); w.Write(0x100100u);
            w.Write((ulong)at); w.Write(0u); w.Write((uint)x.Data.Length); w.Write(0xBAADF00Du);
            at += x.Data.Length;
        }
        foreach (var x in files) w.Write(x.Data);
        foreach (var x in files) { var b = T(x.Name); w.Write((ushort)b.Length); w.Write(b); }
        w.Flush();
        return o.ToArray();
    }
}

file static class Plug
{
    public static StarfieldMod New(bool localized) =>
        BuildKit.Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod", localized: localized);
}
