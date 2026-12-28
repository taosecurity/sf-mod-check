// `localize` (0.41.0): a plugin's texts go out into string files, one set for each language, and back into the plugin; and a table's translations go into the
// string files of one language. Each test builds a made-up plugin with a text of each kind that the game's own localized plugins have, and reads the files itself.
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class LocalizeCommandTests
{
    static readonly string[] All = ["en", "de", "es", "fr", "it", "ja", "pl", "ptbr", "zhhans"];
    static readonly Encoding Windows = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");
    static string Out(Game game, string folder) => Path.Combine(game.Dir, folder);
    static string Made(Game game, string folder) => Path.Combine(game.Dir, folder, "Mod.esm");

    static (int Code, string Stdout, string Stderr) Localize(Game game, string plugin, string folder, params string[] rest) =>
        ExeTests.RunSplit(["localize", plugin, "--out", Out(game, folder), "--data", game.Data, "--quiet", .. rest]);

    static string Ok(Game game, string plugin, string folder, params string[] rest)
    {
        var (code, stdout, stderr) = Localize(game, plugin, folder, rest);
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: KEPT (", stdout.TrimEnd().Split('\n')[^1]);
        // no letter was lost: none of the new files has a replacement character
        Assert.All(Directory.GetFiles(Out(game, folder), "*", SearchOption.AllDirectories), f => Assert.Equal(-1, File.ReadAllBytes(f).AsSpan().IndexOf("\ufffd"u8)));
        return stdout;
    }

    static string Refused(Game game, string plugin, string folder, params string[] rest)
    {
        var (code, stdout, stderr) = Localize(game, plugin, folder, rest);
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: ", stdout);
        Assert.False(File.Exists(Made(game, folder)) || Directory.Exists(Path.Combine(Out(game, folder), "Strings")));
        Assert.Empty(Directory.GetDirectories(game.Dir, "*.tmp-*"));
        return stdout + stderr;
    }

    /// <summary>Gives a field of a record other bytes.</summary>
    static void Change(string plugin, string record, string sig, byte[] data)
    {
        var raw = RawPlugin.Read(plugin);
        var rec = raw.Records().Single(r => PatchLinksTests.Edid(r) == record);
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [rec.FormId] = rec.WithSubrecords(rec.Subrecords().Select(s => s.Sig == sig ? (s.Sig, data) : s)) });
        raw.Write(plugin);
    }

    static string Strings(Game game, string folder, string file) => Path.Combine(Out(game, folder), "Strings", file);

    /// <summary>The numbers and texts of one string file.</summary>
    static Dictionary<uint, byte[]> Table(string folder, string language, string kind)
    {
        var b = File.ReadAllBytes(Path.Combine(folder, "Strings", $"Mod_{language}.{kind}"));
        var texts = new Dictionary<uint, byte[]>();
        var data = 8 + 8 * BitConverter.ToInt32(b, 0);
        Assert.Equal(b.Length, data + BitConverter.ToInt32(b, 4));
        for (int i = 8; i < data; i += 8)
        {
            var at = data + BitConverter.ToInt32(b, i + 4);
            if (kind != "strings") at += 4;
            var end = Array.IndexOf(b, (byte)0, at);
            if (kind != "strings") Assert.Equal(end - at + 1, BitConverter.ToInt32(b, at - 4));
            texts.Add(BitConverter.ToUInt32(b, i), b[at..end]);
        }
        Assert.Equal(texts.Keys.Order(), texts.Keys);
        // the same text is there once
        Assert.Equal(b.Length - data, texts.Values.DistinctBy(Convert.ToHexString).Sum(t => t.Length + (kind == "strings" ? 1 : 5)));
        return texts;
    }

    static byte[][] Fields(string path, string record, string sig) => [.. Record(path, record).Subrecords().Where(s => s.Sig == sig).Select(s => s.Data)];

    /// <summary>A plugin with 16 texts, two of them the same, and an empty one. Beside them are fields of the same names that hold no text.</summary>
    static Game Many(PluginStyle style = PluginStyle.Full)
    {
        var game = new Game();
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(2);
            foreach (var (id, name) in new[] { ("M_Cup", "Caf\u00e9 cup"), ("M_Rock", "Rock"), ("M_Same", "Rock"), ("M_Blank", "") }) b.Mod.MiscItems.AddNew(id).Name = name;
            var book = b.Mod.Books.AddNew("M_Book");
            (book.Name, book.Text) = ("Log", "One\r\nTwo");
            b.Mod.LoadScreens.AddNew("M_Screen").Description = "Wait";
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.Name = "Hunt";
            quest.Stages.Add(new QuestStage { Index = 10, LogEntries = { new QuestLogEntry { Entry = "It begins" } } });
            var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic", Name = "Ask", Quest = quest.ToLink<IQuestGetter>() };
            quest.DialogTopics.Add(topic);
            topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = "M_Line", Prompt = "Who?", Responses = { new DialogResponse { ResponseText = "Me.", WEMFile = 0x02ABCDEF } } });
            var perk = b.Mod.Perks.AddNew("M_Perk");
            (perk.Name, perk.Description) = ("Eye", "See");
            perk.Ranks.Add(new PerkRank { Effects = [new PerkEntryPointModifyValue { Value = 1 }, new PerkEntryPointSetText { Text = "Look" }] });
            var door = b.Mod.Doors.AddNew("M_Door");
            (door.AlternateTextOpen, door.AlternateTextClose) = ("Unseal", "Seal");
            door.Components.Add(new AnimationGraphComponent { ANAM = "", BNAM = "", CNAM = "doors\\animations", DNAM = "", ENAM = "" });   // its CNAM is no text

            b.Mod.GameSettings.Add(new GameSettingString(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "sTest", Data = "Blocked" });
            b.Mod.GameSettings.Add(new GameSettingFloat(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "fTest", Data = 1.5f });
        });
        return game;
    }

    const int Texts = 17;

    /// <summary>Every text goes into the kind of file in which the game's own plugins have it, once for each field, and the plugin gets its number. Back in the plugin, the file is the one it was.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void Texts_go_out_and_back(PluginStyle style)
    {
        using var game = Many(style);
        var before = File.ReadAllBytes(Input(game));
        var stdout = Ok(game, Input(game), "out");
        Assert.Contains($"{Texts} texts in 11 records of Mod.esm go into string files for 9 languages: en, de, es, fr, it, ja, pl, ptbr, zhhans.", stdout);
        Assert.Equal(before, File.ReadAllBytes(Input(game)));
        Assert.Equal(All.SelectMany(l => new[] { "dlstrings", "ilstrings", "strings" }.Select(k => $"Mod_{l}.{k}")).Order(StringComparer.Ordinal),
            Directory.GetFiles(Path.Combine(Out(game, "out"), "Strings")).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        Assert.Equal(["Mod.esm", "Strings"], Directory.GetFileSystemEntries(Out(game, "out")).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        var made = Made(game, "out");
        Assert.NotEqual(0u, RawHeader.Read(made)!.Flags & Flags.Localized);

        var numbers = new HashSet<uint>();
        void Is(string record, string sig, string kind, string text, int at = 0)
        {
            var data = Fields(made, record, sig)[at];
            Assert.Equal(4, data.Length);
            var number = BitConverter.ToUInt32(data);
            Assert.True(numbers.Add(number), $"{record} {sig} has the number of another text");
            foreach (var l in All)
                Assert.Equal((l == "en" ? Windows : Encoding.UTF8).GetBytes(text), Table(Out(game, "out"), l, kind)[number]);
        }
        Is("M_Cup", "FULL", "strings", "Caf\u00e9 cup");
        Is("M_Rock", "FULL", "strings", "Rock");
        Is("M_Same", "FULL", "strings", "Rock");
        Is("M_Book", "FULL", "strings", "Log");
        Is("M_Book", "DESC", "dlstrings", "One\r\nTwo");
        Is("M_Screen", "DESC", "strings", "Wait");
        Is("M_Quest", "FULL", "strings", "Hunt");
        Is("M_Quest", "CNAM", "dlstrings", "It begins");
        Is("M_Topic", "FULL", "strings", "Ask");
        Is("M_Line", "RNAM", "strings", "Who?");
        Is("M_Line", "NAM1", "ilstrings", "Me.");
        Is("M_Perk", "FULL", "strings", "Eye");
        Is("M_Perk", "DESC", "dlstrings", "See");
        Is("M_Perk", "EPFD", "strings", "Look", 1);
        Is("M_Door", "ONAM", "strings", "Unseal");
        Is("M_Door", "CNAM", "strings", "Seal", 1);
        Assert.Equal("doors\\animations\0"u8.ToArray(), Fields(made, "M_Door", "CNAM")[0]);
        Is("sTest", "DATA", "strings", "Blocked");
        Assert.Equal(Texts, new[] { "strings", "dlstrings", "ilstrings" }.Sum(k => Table(Out(game, "out"), "en", k).Count));
        Assert.Equal(Id(0), Fields(made, "M_Blank", "FULL").Single());
        Assert.Equal(BitConverter.GetBytes(1f), Fields(made, "M_Perk", "EPFD")[0]);
        Assert.Equal(BitConverter.GetBytes(1.5f), Fields(made, "fTest", "DATA").Single());

        stdout = Ok(game, made, "back", "--into-plugin");
        Assert.Contains($"{Texts} texts in 11 records go into Mod.esm itself, in one language: en. Left out: de, es, fr, it, ja, pl, ptbr, zhhans.", stdout);
        Assert.Equal(before, File.ReadAllBytes(Made(game, "back")));
        Assert.Equal(["Mod.esm"], Directory.GetFileSystemEntries(Out(game, "back")).Select(f => Path.GetFileName(f)!));
    }

    static void Fill(string table, params (string Original, string Translation)[] with)
    {
        var text = File.ReadAllText(table);
        foreach (var (original, translation) in with)
        {
            Assert.Contains($"\t{original}\t\t", text);
            text = text.Replace($"\t{original}\t\t", $"\t{original}\t{translation}\t");
        }
        File.WriteAllText(table, text);
    }

    static (int Code, string Stdout, string Stderr) Export(Game game, string plugin, string table, params string[] rest) =>
        ExeTests.RunSplit(["text", plugin, "--export", Path.Combine(game.Dir, table), "--data", game.Data, .. rest]);

    /// <summary>The table of a localized plugin has the same rows as before its texts went out, and names their language. Its translations go into the files of one
    /// language, which `text --export --language` then shows, and into the plugin itself with --into-plugin.</summary>
    [Fact]
    public void A_table_goes_into_the_files_of_one_language()
    {
        using var game = Many();
        Assert.Equal(0, Export(game, Input(game), "plain.tsv").Code);
        Ok(game, Input(game), "out");
        var (code, stdout, stderr) = Export(game, Made(game, "out"), "en.tsv");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("--import-text <table> --language <its language>", stdout);
        var table = Path.Combine(game.Dir, "en.tsv");
        var plain = File.ReadAllText(Path.Combine(game.Dir, "plain.tsv"));
        Assert.StartsWith("FormKey\tType\tEditorID\tField\tNumber\tOriginal\tTranslation\r\n", plain);
        Assert.Equal(plain.Replace("Translation\r\n", "Translation\tLanguage\r\n").Replace("\t\r\n", "\t\ten\r\n"), File.ReadAllText(table));

        Fill(table, ("Hunt", "Jagd \u2192"), ("Blocked", "Gesperrt"), ("Log", "Log"));
        // the files of German as they come from the plugin, without one of its texts
        stdout = Ok(game, Made(game, "out"), "de", "--import-text", table, "--language", "de");
        Assert.Contains("2 texts of the de string files changed, from a table in en; 14 rows without a translation.", stdout);
        Assert.DoesNotContain("WARNING", stdout);   // UTF-8 belongs in a German file
        Assert.Equal(["Strings"], Directory.GetFileSystemEntries(Out(game, "de")).Select(f => Path.GetFileName(f)!));
        Assert.Equal(["Mod_de.dlstrings", "Mod_de.ilstrings", "Mod_de.strings"], Directory.GetFiles(Path.Combine(Out(game, "de"), "Strings")).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        var (old, now) = (Table(Out(game, "out"), "de", "strings"), Table(Out(game, "de"), "de", "strings"));
        Assert.Equal(old.Keys, now.Keys);
        Assert.Equal(["Blocked>Gesperrt", "Hunt>Jagd \u2192"], old.Where(o => !o.Value.SequenceEqual(now[o.Key])).Select(o => Encoding.UTF8.GetString(o.Value) + ">" + Encoding.UTF8.GetString(now[o.Key])).Order(StringComparer.Ordinal));
        foreach (var kind in new[] { "dlstrings", "ilstrings" }) Assert.Equal(File.ReadAllBytes(Path.Combine(Out(game, "out"), "Strings", "Mod_de." + kind)), File.ReadAllBytes(Path.Combine(Out(game, "de"), "Strings", "Mod_de." + kind)));

        // beside the plugin
        foreach (var f in Directory.GetFiles(Path.Combine(Out(game, "de"), "Strings"))) File.Copy(f, Path.Combine(Out(game, "out"), "Strings", Path.GetFileName(f)), true);
        Assert.Equal(0, Export(game, Made(game, "out"), "de.tsv", "--language", "de").Code);
        Assert.Contains("\tFULL\t1\tJagd \u2192\t\tde\r\n", File.ReadAllText(Path.Combine(game.Dir, "de.tsv")));
        stdout = Ok(game, Made(game, "out"), "german", "--into-plugin", "--language", "de");
        Assert.Contains("Left out: en, es, fr, it, ja, pl, ptbr, zhhans.", stdout);
        Assert.Contains("WARNING: 1 of the new texts is stored as UTF-8", stdout);
        Assert.Equal([.. Encoding.UTF8.GetBytes("Jagd \u2192"), 0], Fields(Made(game, "german"), "M_Quest", "FULL").Single());
        Assert.Equal([.. Windows.GetBytes("Caf\u00e9 cup"), 0], Fields(Made(game, "german"), "M_Cup", "FULL").Single());

        // the same table again changes nothing
        Assert.Contains("No row of en.tsv changes a text of the de string files: 14 without a translation, 3 with one that is there already.", Refused(game, Made(game, "out"), "again", "--import-text", table, "--language", "de"));
    }

    /// <summary>A language without files gets them: the texts without a translation are those of the table's language.</summary>
    [Fact]
    public void A_language_without_files_gets_the_other_texts_from_the_original()
    {
        using var game = Many();
        Ok(game, Input(game), "out", "--language", "en");
        Assert.Equal(3, Directory.GetFiles(Path.Combine(Out(game, "out"), "Strings")).Length);
        Assert.Equal(0, Export(game, Made(game, "out"), "en.tsv").Code);
        Fill(Path.Combine(game.Dir, "en.tsv"), ("Hunt", "\u72e9\u308a"));
        var stdout = Ok(game, Made(game, "out"), "ja", "--import-text", Path.Combine(game.Dir, "en.tsv"), "--language", "ja");
        Assert.Contains("1 text of the ja string files changed, from a table in en; 16 rows without a translation. 16 texts had no ja text, and have the en one now.", stdout);
        Assert.Equal(["Blocked", "Caf\u00e9 cup", "\u72e9\u308a"], Table(Out(game, "ja"), "ja", "strings").Values.Select(Encoding.UTF8.GetString).Where(t => t is "Blocked" or "Caf\u00e9 cup" or "\u72e9\u308a").Order(StringComparer.Ordinal));
    }

    /// <summary>A sharp s before a no-break space is DF A0 in Windows-1252, and in UTF-8 those bytes are another letter. The official German files have such texts. They
    /// go into the plugin and into the English files as Windows-1252, and nothing says that they are UTF-8.</summary>
    [Fact]
    public void Bytes_that_are_a_text_in_two_encodings_are_no_fault()
    {
        const string text = "Ich wei\u00df\u00a0es";
        using var game = Many();
        Ok(game, Input(game), "out", "--language", "en,de");
        Assert.Equal(0, Export(game, Made(game, "out"), "en.tsv").Code);
        Fill(Path.Combine(game.Dir, "en.tsv"), ("Me.", text));
        Ok(game, Made(game, "out"), "de", "--import-text", Path.Combine(game.Dir, "en.tsv"), "--language", "de");
        File.Copy(Strings(game, "de", "Mod_de.ilstrings"), Strings(game, "out", "Mod_de.ilstrings"), true);
        Assert.Equal(Encoding.UTF8.GetBytes(text), Table(Out(game, "out"), "de", "ilstrings").Values.Single());

        var stdout = Ok(game, Made(game, "out"), "german", "--into-plugin", "--language", "de");
        Assert.Equal([.. "Ich wei"u8, 0xDF, 0xA0, .. "es\0"u8], Fields(Made(game, "german"), "M_Line", "NAM1").Single());
        Assert.DoesNotContain("UTF-8", stdout);
        stdout = Ok(game, Made(game, "out"), "en", "--import-text", Path.Combine(game.Dir, "en.tsv"), "--language", "en");
        Assert.Equal([.. "Ich wei"u8, 0xDF, 0xA0, .. "es"u8], Table(Out(game, "en"), "en", "ilstrings").Values.Single());
        Assert.DoesNotContain("UTF-8", stdout);
    }

    /// <summary>Some mods have files of another language in Windows-1252. Their letters are read, and a text that no translation changes keeps its bytes.</summary>
    [Fact]
    public void A_file_of_another_language_that_isnt_utf8_loses_no_letter()
    {
        using var game = Many();
        Ok(game, Input(game), "out", "--language", "en,it");
        var cup = Windows.GetBytes("Caf\u00e9 cup");
        File.Copy(Strings(game, "out", "Mod_en.strings"), Strings(game, "out", "Mod_it.strings"), true);
        Assert.Equal(0, Export(game, Made(game, "out"), "en.tsv").Code);
        Fill(Path.Combine(game.Dir, "en.tsv"), ("Hunt", "Caccia"));
        Ok(game, Made(game, "out"), "it", "--import-text", Path.Combine(game.Dir, "en.tsv"), "--language", "it");
        var (old, now) = (Table(Out(game, "out"), "it", "strings"), Table(Out(game, "it"), "it", "strings"));
        Assert.Contains(now.Values, t => t.SequenceEqual(cup));
        Assert.Equal(["Hunt>Caccia"], old.Where(o => !o.Value.SequenceEqual(now[o.Key])).Select(o => Encoding.ASCII.GetString(o.Value) + ">" + Encoding.ASCII.GetString(now[o.Key])));

        Assert.DoesNotContain("UTF-8", Ok(game, Made(game, "out"), "italian", "--into-plugin", "--language", "it"));
        Assert.Equal([.. cup, 0], Fields(Made(game, "italian"), "M_Cup", "FULL").Single());
        Assert.Equal(0, Export(game, Made(game, "out"), "it.tsv", "--language", "it").Code);
        Assert.Contains("\tCaf\u00e9 cup\t\tit\r\n", File.ReadAllText(Path.Combine(game.Dir, "it.tsv")));
    }

    /// <summary>Bytes that are neither UTF-8 nor Windows-1252 are no text that could be written another way: the run is refused, with the text's name, number and language.
    /// Where they can stay as they are, they do.</summary>
    [Fact]
    public void A_text_in_an_unknown_encoding_is_named()
    {
        using var game = Many();
        byte[] odd = [.. "Caf"u8, 0x81, .. " cup"u8];
        Change(Input(game), "M_Cup", "FULL", [.. odd, 0]);
        Assert.Contains("1 text of Mod.esm can't be read, being neither UTF-8 nor Windows-1252: MISC M_Cup [", Refused(game, Input(game), "a"));
        Ok(game, Input(game), "out", "--language", "en");
        Assert.Contains(Table(Out(game, "out"), "en", "strings").Values, t => t.SequenceEqual(odd));
        Ok(game, Made(game, "out"), "back", "--into-plugin");
        Assert.Equal(File.ReadAllBytes(Input(game)), File.ReadAllBytes(Made(game, "back")));

        // German has no files, so its texts would come from the English ones
        Assert.Equal(0, Export(game, Made(game, "out"), "en.tsv").Code);
        Fill(Path.Combine(game.Dir, "en.tsv"), ("Hunt", "Jagd"));
        string[] import = ["--import-text", Path.Combine(game.Dir, "en.tsv"), "--language", "de"];
        var number = BitConverter.ToUInt32(Fields(Made(game, "out"), "M_Cup", "FULL").Single());
        Assert.Matches($@"1 text of Mod\.esm in its en string files can't be read, being neither UTF-8 nor Windows-1252: MISC M_Cup \[.*\] FULL 1 \(number {number:X8}\)\.", Refused(game, Made(game, "out"), "de", import));
        foreach (var kind in new[] { "strings", "dlstrings", "ilstrings" }) File.Copy(Strings(game, "out", "Mod_en." + kind), Strings(game, "out", "Mod_de." + kind));
        Ok(game, Made(game, "out"), "de", import);
        Assert.Contains(Table(Out(game, "de"), "de", "strings").Values, t => t.SequenceEqual(odd));
        Assert.Contains("in its de string files can't be read", Refused(game, Made(game, "out"), "a", "--into-plugin", "--language", "de"));
    }

    /// <summary>English files are Windows-1252. A run whose English texts are UTF-8 says how many are, and whether they came from the plugin, the files or the table.</summary>
    [Fact]
    public void Utf8_in_the_english_files_gets_a_warning()
    {
        const string warning = "WARNING: 1 of the texts is UTF-8 in the English string files, and the game's own English files are Windows-1252.";
        using var game = Many();
        Ok(game, Input(game), "plain", "--language", "en");
        var hunt = Encoding.UTF8.GetBytes("Hunt \u2192");
        Change(Input(game), "M_Quest", "FULL", [.. hunt, 0]);
        Assert.Contains(warning, Ok(game, Input(game), "out"));
        Assert.DoesNotContain("WARNING", Ok(game, Input(game), "de", "--language", "de"));
        Assert.Contains(Table(Out(game, "out"), "en", "strings").Values, t => t.SequenceEqual(hunt));
        Assert.Contains(warning, Ok(game, Made(game, "out"), "back", "--into-plugin"));
        Assert.Equal(File.ReadAllBytes(Input(game)), File.ReadAllBytes(Made(game, "back")));

        var table = Path.Combine(game.Dir, "en.tsv");
        Assert.Equal(0, Export(game, Made(game, "out"), "en.tsv").Code);
        Fill(table, ("Rock", "Stone"));
        Assert.Contains(warning, Ok(game, Made(game, "out"), "kept", "--import-text", table, "--language", "en"));
        File.Delete(table);
        Assert.Equal(0, Export(game, Made(game, "plain"), "en.tsv").Code);
        Fill(table, ("Hunt", "Hunt \u2192"));
        Assert.Contains(warning, Ok(game, Made(game, "plain"), "new", "--import-text", table, "--language", "en"));
        File.Delete(table);
        Assert.Equal(0, Export(game, Made(game, "de"), "en.tsv", "--language", "de").Code);
        Fill(table, ("Rock", "Stone"));
        Assert.Contains(warning, Ok(game, Made(game, "de"), "filled", "--import-text", table, "--language", "en"));
    }

    /// <summary>String files in an archive that isn't named after the plugin aren't found, as an official plugin has them. Both commands say where they looked and what to do.</summary>
    [WindowsFact("Mutagen finds a plugin's archives only with the Windows Plugins.txt folder")]
    public void String_files_in_another_archive_are_not_found_and_the_message_says_so()
    {
        const string where = "aren't in a Strings folder beside the plugin or in an archive named after it", then = "When another archive has them, extract them into a Strings folder beside the plugin.";
        using var game = Many();
        Ok(game, Input(game), "out", "--language", "en");
        var strings = Path.Combine(Out(game, "out"), "Strings");
        var archive = TriageScriptsTests.Ba2(Directory.GetFiles(strings).Select(f => ("strings\\" + Path.GetFileName(f), File.ReadAllBytes(f), false)).ToArray());
        Directory.Delete(strings, true);
        File.WriteAllBytes(Path.Combine(Out(game, "out"), "Other - Main.ba2"), archive);
        var said = Refused(game, Made(game, "out"), "a", "--into-plugin");
        Assert.Contains($"its en string files (Strings\\Mod_en.strings, .dlstrings and .ilstrings) {where} (", said);
        Assert.Contains(then, said);
        var (code, _, stderr) = Export(game, Made(game, "out"), "t.tsv");
        Assert.Equal(2, code);
        Assert.Contains($"its en string files {where}. {then}", stderr);
        File.Move(Path.Combine(Out(game, "out"), "Other - Main.ba2"), Path.Combine(Out(game, "out"), "Mod - Main.ba2"));
        Ok(game, Made(game, "out"), "a", "--into-plugin");
    }

    /// <summary>A text that Mutagen reads in a field that isn't known to hold one would stay behind, so the plugin is refused: here a door without the flags field that says which CNAM is a text.</summary>
    [Fact]
    public void A_text_in_an_unknown_field_is_refused()
    {
        using var game = Many();
        var raw = RawPlugin.Read(Input(game));
        var door = raw.Records().Single(r => PatchLinksTests.Edid(r) == "M_Door");
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [door.FormId] = door.WithSubrecords(door.Subrecords().Where(s => s.Sig != "FNAM")) });
        raw.Write(Input(game));
        Assert.Contains("It isn't sure which fields of Mod.esm hold a text: Mutagen reads the text \"Seal\" in [", Refused(game, Input(game), "a"));
    }

    /// <summary>A string file ends a text at its first zero byte, so the rest would be lost.</summary>
    [Fact]
    public void A_zero_byte_inside_a_text_is_refused()
    {
        using var game = Many();
        Change(Input(game), "M_Rock", "FULL", "Ro\0ck\0"u8.ToArray());
        Assert.Contains("has a zero byte inside its text, and a string file ends a text there.", Refused(game, Input(game), "a"));
    }

    /// <summary>A row that isn't about a text the plugin has, as it is now, is refused by its line, and nothing is written.</summary>
    [Fact]
    public void A_table_that_doesnt_fit_the_plugin_is_refused()
    {
        using var game = Many();
        Ok(game, Input(game), "out");
        var table = Path.Combine(game.Dir, "en.tsv");
        const string head = "FormKey\tField\tNumber\tOriginal\tTranslation\tLanguage\r\n";
        var rock = Records(Input(game)).Single(r => PatchLinksTests.Edid(r) == "M_Rock").FormId & 0xFFFFFF;
        string Try(string rows)
        {
            File.WriteAllText(table, head + rows);
            return Refused(game, Made(game, "out"), "de", "--import-text", table, "--language", "de");
        }
        Assert.Contains($"line 2: the text of {rock:X6}:Mod.esm FULL 1 is \"Rock\" in the en string files, not \"Stone\"", Try($"{rock:X6}:Mod.esm\tFULL\t1\tStone\tStein\ten\r\n"));
        Assert.Contains($"line 2: Mod.esm holds no text {rock:X6}:Mod.esm DESC 1", Try($"{rock:X6}:Mod.esm\tDESC\t1\tRock\tStein\ten\r\n"));
        Assert.Contains("has to name one language", Try($"{rock:X6}:Mod.esm\tFULL\t1\tRock\tStein\ten\r\n{rock:X6}:Mod.esm\tFULL\t1\tRock\t\tfr\r\n"));
        Assert.Contains("has to name one language, that of the originals: en, de,", Try($"{rock:X6}:Mod.esm\tFULL\t1\tRock\tStein\txx\r\n"));
        Assert.Contains("isn't localized", Refused(game, Input(game), "de", "--import-text", table, "--language", "de"));
    }

    /// <summary>A deleted record's text goes along like any other, but it isn't in the table, and a row for it is refused.</summary>
    [Fact]
    public void A_deleted_records_text_is_moved_and_not_translated()
    {
        using var game = Many();
        var raw = RawPlugin.Read(Input(game));
        var rock = raw.Records().Single(r => PatchLinksTests.Edid(r) == "M_Rock").FormId;
        var file = File.ReadAllBytes(Input(game));
        var at = file.AsSpan().IndexOf("M_Rock"u8) - 30;   // its EDID field comes first
        Assert.Equal(("MISC", rock), (Encoding.ASCII.GetString(file, at, 4), BitConverter.ToUInt32(file, at + 12)));
        file[at + 8] |= 0x20;
        File.WriteAllBytes(Input(game), file);
        Ok(game, Input(game), "out", "--language", "en");
        Assert.Contains(Table(Out(game, "out"), "en", "strings").Keys, k => k == BitConverter.ToUInt32(Fields(Made(game, "out"), "M_Rock", "FULL").Single()));
        Assert.Equal(0, Export(game, Made(game, "out"), "en.tsv", "--type", "MISC").Code);
        var table = File.ReadAllText(Path.Combine(game.Dir, "en.tsv"));
        Assert.Equal(["FormKey", "M_Cup", "M_Same"], table.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split('\t')).Select(c => c[0] == "FormKey" ? c[0] : c[2]).Order(StringComparer.Ordinal));
        File.AppendAllText(Path.Combine(game.Dir, "en.tsv"), $"{rock & 0xFFFFFF:X6}:Mod.esm\tMISC\tM_Rock\tFULL\t1\tRock\tStein\ten\r\n");
        Assert.Contains("holds no text", Refused(game, Made(game, "out"), "de", "--import-text", Path.Combine(game.Dir, "en.tsv"), "--language", "de"));
    }

    /// <summary>A plugin of someone else can give two fields one number, so they can't get two translations.</summary>
    [Fact]
    public void Two_translations_for_one_number_are_refused()
    {
        using var game = Many();
        Ok(game, Input(game), "out");
        var raw = RawPlugin.Read(Made(game, "out"));
        var records = raw.Records().ToDictionary(r => PatchLinksTests.Edid(r));
        var cup = records["M_Cup"].Subrecords().Single(s => s.Sig == "FULL");
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [records["M_Rock"].FormId] = records["M_Rock"].WithSubrecords(records["M_Rock"].Subrecords().Select(s => s.Sig == "FULL" ? cup : s)) });
        raw.Write(Made(game, "out"));
        Assert.Equal(0, Export(game, Made(game, "out"), "en.tsv").Code);
        var table = Path.Combine(game.Dir, "en.tsv");
        var text = File.ReadAllText(table);
        var at = text.IndexOf("\tCaf\u00e9 cup\t\t", StringComparison.Ordinal);
        File.WriteAllText(table, text[..at] + "\tCaf\u00e9 cup\tTasse\t" + text[(at + 11)..].Replace("\tCaf\u00e9 cup\t\t", "\tCaf\u00e9 cup\tBecher\t"));
        Assert.Contains("as a text above it that has another translation", Refused(game, Made(game, "out"), "de", "--import-text", table, "--language", "de"));
    }

    static string NoText(Game game)
    {
        game.Mod("None.esm", PluginStyle.Full, b => b.Fill(1));
        return Path.Combine(game.Data, "None.esm");
    }

    /// <summary>A record whose text field has no number there stops the export with the record's name.</summary>
    [Fact]
    public void A_text_field_without_a_number_is_named()
    {
        using var game = Many();
        Ok(game, Input(game), "out");
        var raw = RawPlugin.Read(Made(game, "out"));
        var rock = raw.Records().Single(r => PatchLinksTests.Edid(r) == "M_Rock");
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [rock.FormId] = rock.WithSubrecords(rock.Subrecords().Select(s => s.Sig == "FULL" ? (s.Sig, "Rock\0"u8.ToArray()) : s)) });
        raw.Write(Made(game, "out"));
        var (code, stdout, stderr) = Export(game, Made(game, "out"), "t.tsv");
        Assert.Equal(2, code);
        Assert.Contains("The FULL of MISC M_Rock [", stdout + stderr);
        Assert.Contains("has 5 bytes, and a localized plugin has a 4-byte number there.", stderr);
        Assert.Contains("has 5 bytes", Refused(game, Made(game, "out"), "a", "--into-plugin"));
    }

    [Fact]
    public void It_refuses_what_it_cant_do_and_says_why()
    {
        using var game = Many();
        Assert.Contains("Mod.esm isn't localized: it holds its texts itself", Refused(game, Input(game), "a", "--into-plugin"));
        Assert.Contains("\"xx\" isn't one of the game's languages: en, de,", Refused(game, Input(game), "a", "--language", "xx"));
        Assert.Contains("keeps one language", Refused(game, Input(game), "a", "--into-plugin", "--language", "de,fr"));
        Assert.Contains("needs one --language", Refused(game, Input(game), "a", "--import-text", "t.tsv"));
        Assert.Contains("None.esm holds no text, so it needs no string files", Refused(game, NoText(game), "a"));
        Assert.Contains("isn't localized", Export(game, Input(game), "t.tsv", "--language", "de").Stderr);
        Assert.Contains("--language goes with --export", ExeTests.RunSplit("text", Input(game), "--language", "de", "--data", game.Data).Stderr);

        var master = Path.Combine(game.Data, RawHeader.Read(Input(game))!.Masters[0]);
        File.Move(master, master + ".away");
        Assert.Contains("the texts in it can't be read", Refused(game, Input(game), "a"));
        File.Move(master + ".away", master);

        Ok(game, Input(game), "out", "--language", "de,fr");
        Assert.Contains("is localized already", Refused(game, Made(game, "out"), "a"));
        Assert.Contains("It has string files for: de, fr.", Refused(game, Made(game, "out"), "a", "--into-plugin"));
        var (code, _, stderr) = Export(game, Made(game, "out"), "t.tsv");
        Assert.Equal(2, code);
        Assert.Contains("its en string files aren't in a Strings folder beside the plugin or in an archive named after it. It has: de, fr (--language).", stderr);

        // a text that isn't in the files of the language that is kept
        var file = Path.Combine(Out(game, "out"), "Strings", "Mod_de.ilstrings");
        File.WriteAllBytes(file, new byte[8]);
        Assert.Contains("1 text of Mod.esm isn't in its de string files: INFO M_Line [", Refused(game, Made(game, "out"), "a", "--into-plugin", "--language", "de"));
        (code, var stdout, _) = Export(game, Made(game, "out"), "t.tsv", "--language", "de");
        Assert.Equal(0, code);
        Assert.Matches(@"WARNING: not exported: INFO M_Line \[.*\] NAM1 1: the de string files have no text with its number \([0-9A-F]{8}\)", stdout);
        Assert.Contains("WARNING: 1 not exported", stdout);
        Ok(game, Made(game, "out"), "a", "--into-plugin", "--language", "fr");
    }

    /// <summary>What is wrong with the command line is said in one line, before anything is read.</summary>
    [Theory]
    [InlineData("give the plugin, for example")]
    [InlineData("--out is missing", "Mod.esm")]
    [InlineData("give --out once", "Mod.esm", "--out", "a", "--out", "b")]
    [InlineData("give --language once", "Mod.esm", "--out", "a", "--language", "de", "--language", "fr")]
    [InlineData("names a language twice", "Mod.esm", "--out", "a", "--language", "de,de")]
    [InlineData("localize takes one plugin per run", "Mod.esm", "Other.esm", "--out", "a")]
    [InlineData("don't go in one run", "Mod.esm", "--out", "a", "--into-plugin", "--import-text", "t.tsv", "--language", "de")]
    [InlineData("that folder doesn't exist", "Mod.esm", "--out", "a", "--masters-dir", "nowhere")]
    [InlineData("that is the table of --import-text", "Mod.esm", "--out", "a", "--import-text", "t.tsv", "--language", "de", "--log", "t.tsv")]
    public void Wrong_arguments_are_named(string why, params string[] args)
    {
        using var game = Many();
        var (code, _, stderr) = ExeTests.RunSplit(["localize", .. args.Select(a => a is "Mod.esm" or "a" or "b" or "nowhere" or "t.tsv" ? Path.Combine(game.Data, "..", a == "Mod.esm" ? Path.Combine(game.Data, a) : a) : a)]);
        Assert.Equal(2, code);
        Assert.Contains(why, stderr.Split("usage:")[0]);
        Assert.False(Directory.Exists(Out(game, "a")));
    }

    /// <summary>--json has the same facts for an import, a refusal and a run that isn't kept.</summary>
    [Fact]
    public void Json_has_what_the_text_report_says()
    {
        using var game = Many();
        JsonElement Run(int exit, string plugin, string folder, params string[] rest)
        {
            var (code, stdout, stderr) = Localize(game, plugin, folder, ["--json", .. rest]);
            Assert.True(exit == code, stdout + stderr);
            return JsonDocument.Parse(stdout).RootElement;
        }
        Run(0, Input(game), "out", "--language", "en");
        var (exported, table, _) = Export(game, Made(game, "out"), "en.tsv", "--json");
        Assert.Equal((0, "en"), (exported, JsonDocument.Parse(table).RootElement.GetProperty("language").GetString()));
        Fill(Path.Combine(game.Dir, "en.tsv"), ("Hunt", "Jagd"));
        var import = Run(0, Made(game, "out"), "de", "--import-text", Path.Combine(game.Dir, "en.tsv"), "--language", "de").GetProperty("import");
        Assert.Equal(("en", 1, 16, 16), (import.GetProperty("originals").GetString(), import.GetProperty("changed").GetInt32(), import.GetProperty("withoutTranslation").GetInt32(), import.GetProperty("filledFromOriginals").GetInt32()));
        var refused = Run(2, Made(game, "out"), "a");
        Assert.Equal(("refused", 2), (refused.GetProperty("result").GetString(), refused.GetProperty("exitCode").GetInt32()));
        Assert.Contains("is localized already", refused.GetProperty("error").GetString());
        Assert.Contains("--into-plugin", refused.GetProperty("fix").GetString());
        Assert.Contains("--language takes one language here", Export(game, Made(game, "out"), "t.tsv", "--language", "en,de").Stderr);
    }

    /// <summary>--out is a new or empty folder outside the Data folder, whatever way it is given.</summary>
    [Fact]
    public void It_writes_only_to_a_new_folder()
    {
        using var game = Many();
        File.WriteAllText(Path.Combine(game.Data, "Starfield.esm"), "");
        if (OperatingSystem.IsWindows()) Assert.Contains("isn't the name of a folder", ExeTests.RunSplit("localize", Input(game), "--out", Out(game, "new") + ":stream", "--data", game.Data).Stderr);
        foreach (var inside in new[] { game.Data, Path.Combine(game.Data, "New"), Path.Combine(game.Dir, "x", "..", Path.GetFileName(game.Data), "New") })
        {
            var (code, _, stderr) = ExeTests.RunSplit("localize", Input(game), "--out", inside, "--data", game.Data);
            Assert.Equal(2, code);
            Assert.Matches("isn't a new or empty folder|is inside the game's Data folder", stderr);
            Assert.False(Directory.Exists(Path.Combine(game.Data, "New")) || Directory.Exists(Path.Combine(game.Data, "Strings")));
        }
        // through a link that leads there
        Directory.CreateDirectory(Path.Combine(game.Data, "Empty"));
        Assert.True(FollowUps091Tests.TryLink(Out(game, "link"), Path.Combine(game.Data, "Empty"), folder: true));
        Assert.Contains("is inside the game's Data folder", Refused(game, Input(game), "link"));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(game.Data, "Empty")));
        File.Delete(Path.Combine(game.Data, "Starfield.esm"));
        Directory.CreateDirectory(Out(game, "full"));
        File.WriteAllText(Path.Combine(Out(game, "full"), "mine.txt"), "mine");
        Assert.Contains("isn't a new or empty folder", Refused(game, Input(game), "full"));
        File.WriteAllText(Out(game, "file"), "mine");
        Assert.Contains("isn't a new or empty folder", Refused(game, Input(game), "file"));
        Assert.Equal("mine", File.ReadAllText(Out(game, "file")));
        Directory.CreateDirectory(Out(game, "empty"));
        Ok(game, Input(game), "empty", "--log", Path.Combine(Out(game, "empty"), "log.txt"));   // the run's own log doesn't count
        Assert.Equal(["Mod.esm", "Strings", "log.txt"], Directory.GetFileSystemEntries(Out(game, "empty")).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
    }

    /// <summary>Mutagen doesn't read a line of dialogue after a field that it doesn't expect there, as one real mod has it, nor a type of record that it doesn't know. Such a text is moved
    /// too, with a warning: left behind, its first four bytes would be taken for a number.</summary>
    [Fact]
    public void A_text_that_mutagen_doesnt_read_is_moved_with_a_warning()
    {
        using var game = Many();
        var raw = RawPlugin.Read(Input(game));
        var line = raw.Records().Single(r => PatchLinksTests.Edid(r) == "M_Line");
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [line.FormId] = line.WithSubrecords(line.Subrecords().SelectMany(s => s.Sig == "NAM1" ? new[] { ("TROI", Id(0)), s } : [s])) });
        raw.Write(Input(game));
        var stdout = Ok(game, Input(game), "out");
        Assert.Contains($"proof texts: passed: the plugin's {Texts} texts are in the new string files, in 9 languages, and Mutagen reads all but 1 of them", stdout);
        Assert.Contains("WARNING: Mutagen doesn't read 1 text that is moved too, because the same field holds a text in the game's own plugins: INFO M_Line [", stdout);
        Assert.Equal("Me."u8.ToArray(), Table(Out(game, "out"), "fr", "ilstrings")[BitConverter.ToUInt32(Fields(Made(game, "out"), "M_Line", "NAM1").Single())]);
        Ok(game, Made(game, "out"), "back", "--into-plugin");
        Assert.Equal(File.ReadAllBytes(Input(game)), File.ReadAllBytes(Made(game, "back")));
    }

    /// <summary>A file that is written wrong is found by one of the two proofs, and nothing is kept.</summary>
    [Theory]
    [InlineData("Mod_pl.strings", "Hunt", "texts", "is \"Iunt\" in the new files (pl), not \"Hunt\"")]
    [InlineData("Mod_en.ilstrings", "Me.", "texts", "is \"Ne.\" in the new files (en), not \"Me.\"")]
    [InlineData("Mod.esm", "M_Rock", "rest", "the EDID of MISC ")]
    [InlineData("Mod.esm", "MISC", "texts", "proof rest: FAILED: the header of the group at offset ")]
    [InlineData("Mod.esm", "FULL", "texts", "the new plugin has 18 text fields, and the input has 19")]
    [InlineData("Mod.esm", "FULL", "texts", "01000806 doesn't have the fields it had")]
    [InlineData("Mod.esm", "a record's type", "texts", "proof rest: FAILED: the header of MISC ")]
    [InlineData("Mod.esm", "a record's number", "rest", "the header of MISC ")]
    [InlineData("Mod.esm", "", "rest", "one of the two files has more records")]
    public void A_wrong_file_is_not_kept(string file, string text, string proof, string why)
    {
        using var game = Many();
        SfModCheck.Localize.ChangeForTest = (name, data) =>
        {
            if (Path.GetFileName(name) != file) return data;
            if (text == "") return [.. data, .. "GRUP"u8, 24, 0, 0, 0, .. new byte[16]];   // one more group, an empty one
            var last = data.AsSpan().LastIndexOf("MISC"u8);
            data[text switch { "a record's type" => last, "a record's number" => last + 12, _ => data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) }]++;
            return data;
        };
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = LocalizeCommand.Run([Input(game), "--out", Out(game, "out"), "--data", game.Data], "0", "", stdout, stderr);
            Assert.True(code == 1, stdout.ToString() + stderr);
            Assert.True(stdout.ToString().Contains($"proof {proof}: FAILED: ") && stdout.ToString().Contains(why), stdout.ToString());
            Assert.Contains($"RESULT: NOT KEPT (the {proof} proof failed", stdout.ToString());
            Assert.False(Directory.Exists(Out(game, "out")));
            Assert.Empty(Directory.GetDirectories(game.Dir, "*.tmp-*"));
        }
        finally { SfModCheck.Localize.ChangeForTest = null; }
    }

    /// <summary>The proof compares the bytes: a file with the right words in the wrong encoding isn't kept. Here the English file gets what the German one has.</summary>
    [Fact]
    public void A_file_in_the_wrong_encoding_is_not_kept()
    {
        using var game = Many();
        byte[] german = [];
        SfModCheck.Localize.ChangeForTest = (name, data) => Path.GetFileName(name) == "Mod_de.strings" ? german = data : Path.GetFileName(name) == "Mod_en.strings" ? german : data;
        try
        {
            using var stdout = new StringWriter();
            var code = LocalizeCommand.Run([Input(game), "--out", Out(game, "out"), "--data", game.Data, "--language", "de,en", "--json"], "0", "", stdout, stdout);
            Assert.True(code == 1 && stdout.ToString().Contains("\"error\": \"the texts proof failed: the FULL of MISC M_Cup ["), stdout.ToString());
        }
        finally { SfModCheck.Localize.ChangeForTest = null; }
    }

    /// <summary>Nobody has seen the game read these files yet. The usage and each run that writes string files say so; a run that writes none doesn't.</summary>
    [Fact]
    public void It_says_that_the_string_files_were_not_tried_in_the_game()
    {
        const string words = "have not yet been tried in the game";
        using var game = Many();
        Assert.Contains($"NOTE: {LocalizeCommand.NotTried}", Ok(game, Input(game), "out"));
        Assert.Contains(words, LocalizeCommand.NotTried);
        Assert.Contains(words, ExeTests.RunSplit("localize", "--help").Stdout);
        Assert.DoesNotContain(words, Ok(game, Made(game, "out"), "back", "--into-plugin"));

        var (code, stdout, _) = Localize(game, Input(game), "json", "--json");
        Assert.Equal(0, code);
        var o = JsonShape.Exactly(JsonDocument.Parse(stdout).RootElement, "localize", "tool:string", "version:string", "input:string", "out:string", "work:string", "languages:array", "texts:number", "records:number",
            "files:array", "languagesLeftOut:array", "proof:object", "warnings:array", "note:string", "kept:bool", "result:string", "exitCode:number");
        Assert.Equal((Texts, 28, LocalizeCommand.NotTried), (o.GetProperty("texts").GetInt32(), o.GetProperty("files").GetArrayLength(), o.GetProperty("note").GetString()));
    }
}
