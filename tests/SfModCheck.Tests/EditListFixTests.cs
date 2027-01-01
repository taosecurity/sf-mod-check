// `edit --fix-lists` (0.37.0): the entries that `check` reports as broken links go out of the plugin's form lists, and the conditions of the others
// stay on their entries. Made-up plugins only.
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class EditListFixTests
{
    internal static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");

    internal static (int Code, string Stdout, string Stderr) Edit(Game game, params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = EditCommand.Run([Input(game), "--out", New(game), "--data", game.Data, "--quiet", .. args], "9.9.9", "byline", o, e);
        return (code, o.ToString(), e.ToString());
    }

    internal static string Ok(Game game, params string[] args)
    {
        var before = File.ReadAllBytes(Input(game));
        var (code, stdout, stderr) = Edit(game, args);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("RESULT: KEPT (3 proofs passed; New.esm; ", stdout);
        Assert.Equal(before, File.ReadAllBytes(Input(game)));
        return stdout;
    }

    static Game Mod(Action<Builder> build, PluginStyle style = PluginStyle.Full, params (string, string, Func<uint, byte[]>)[] bytes)
    {
        var game = new Game();
        game.Mod("Mod.esm", style, b => { b.Fill(4); build(b); }, null, bytes);
        return game;
    }

    static FormListConditionalEntry When(uint entry, params float[] values) => new()
    {
        Index = entry, Conditions = new ExtendedList<Condition>(values.Select(v => (Condition)new ConditionFloat { ComparisonValue = v, Data = new GetDeadConditionData() })),
    };

    /// <summary>A list of these records, each with conditions of its own when it is named in when.</summary>
    static void List(Builder b, string name, string[] entries, params FormListConditionalEntry[] when)
    {
        var list = new FormList(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = name, ConditionalEntries = when.Length > 0 ? [.. when] : null };
        list.Items.AddRange(entries.Select(e => new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory(e))));
        b.Mod.FormLists.Add(list);
    }

    /// <summary>A list as text: its entries' FormKeys, and each entry that has conditions with the values they compare with.</summary>
    static (string Entries, string When) Read(Game game, string path, string list)
    {
        var fields = Record(path, list).Subrecords();
        var ids = game.Map(path, "Mod.esm");
        var entries = fields.Where(f => f.Sig == "LNAM").Select(f => ids.DecodeAsRead(BitConverter.ToUInt32(f.Data)) is var (file, local, _, _) ? $"{local:X6}:{file}" : "").ToList();
        var when = new List<string>();
        foreach (var (sig, data) in fields)
            if (sig == "INAM") when.Add($"{entries[(int)BitConverter.ToUInt32(data)]}:");
            else if (sig == "CTDA") when[^1] += $" {BitConverter.ToSingle(data, 4)}";
        return (string.Join(" ", entries), string.Join(", ", when));
    }

    static readonly string[] Five = ["000800:Mod.esm", "000900:Mod.esm", "000801:Base.esm", "0009FF:Base.esm", "000801:Mod.esm"];

    /// <summary>Broken entries go, of the plugin's own and of a master, with their conditions; the others keep their order and conditions.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Broken_entries_go_and_conditions_stay_on_their_entries(PluginStyle style)
    {
        using var game = Mod(b =>
        {
            List(b, "M_List", Five, When(4, 40, 41), When(1, 10), When(0, 1), When(2, 20));   // in no order, as the game's own lists have them
            List(b, "M_Good", ["000801:Mod.esm", "000801:Mod.esm"], When(1, 5));
        }, style);
        var stdout = Ok(game, "--fix-lists");
        Assert.Equal(("000800:Mod.esm 000801:Base.esm 000801:Mod.esm", "000801:Mod.esm: 40 41, 000800:Mod.esm: 1, 000801:Base.esm: 20"), Read(game, New(game), "M_List"));
        Assert.Equal(Records(Input(game)).Where(r => PatchLinksTests.Edid(r) != "M_List").Select(r => Convert.ToHexString(r.Bytes)), Records(New(game)).Where(r => PatchLinksTests.Edid(r) != "M_List").Select(r => Convert.ToHexString(r.Bytes)));
        Assert.Contains("fixed list: FLST M_List [000804:Mod.esm]: entry 2 of 5 dropped, 000900:Mod.esm, which doesn't exist; its conditions went with it", stdout);
        Assert.Contains("fixed list: FLST M_List [000804:Mod.esm]: entry 4 of 5 dropped, 0009FF:Base.esm, which doesn't exist" + Environment.NewLine, stdout);
        Assert.Contains("; 2 entries dropped from 1 list; ", stdout);
        Assert.DoesNotContain("M_Good", stdout);
    }

    /// <summary>A list keeps its other fields when no entry is left, as the game's own empty lists do.</summary>
    [Fact]
    public void A_list_can_be_left_empty()
    {
        using var game = Mod(b =>
        {
            List(b, "M_Target", ["000800:Mod.esm"]);
            List(b, "M_Gone", ["000900:Mod.esm", "000901:Mod.esm"], When(1, 3));
            var list = b.Mod.FormLists.Last();
            (list.Name, list.AddToList) = ("Things", b.Mod.FormLists.First().ToNullableLink<IFormListGetter>());
        });
        var stdout = Ok(game, "--fix-lists");
        Assert.Equal(["EDID", "FULL", "ANAM"], Record(New(game), "M_Gone").Subrecords().Select(s => s.Sig));
        Assert.Contains("entry 2 of 2 dropped, 000901:Mod.esm, which doesn't exist; its conditions went with it; the list is empty now", stdout);
        Assert.Contains("; 2 entries dropped from 1 list; ", stdout);
    }

    /// <summary>Only entries of lists go. check still reports the other broken links, and an entry whose record is deleted isn't broken.</summary>
    [Fact]
    public void Other_broken_links_stay()
    {
        using var game = Mod(b =>
        {
            List(b, "M_List", ["000900:Mod.esm", "000800:Mod.esm"]);
            b.Mod.FormLists.Last().AddToList = new FormLinkNullable<IFormListGetter>(FormKey.Factory("000902:Mod.esm"));
            b.Mod.MiscItems.AddNew("M_Misc").Keywords = [Keyword("000900:Mod.esm")];
            b.Mod.Keywords.First().IsDeleted = true;
        });
        Assert.Equal(3, EditProof.CheckErrors(Input(game), game.Data, [game.Data], false).Count(e => e.Contains("doesn't exist")));
        Ok(game, "--fix-lists");
        Assert.Equal(("000800:Mod.esm", ""), Read(game, New(game), "M_List"));
        var left = EditProof.CheckErrors(New(game), game.Data, [game.Data], false).Where(e => e.Contains("doesn't exist")).ToList();
        Assert.Equal(2, left.Count);
        Assert.Contains(left, e => e.Contains("M_Misc") && e.Contains("000900:New.esm"));
        Assert.Contains(left, e => e.Contains("M_List") && e.Contains("000902:New.esm"));
    }

    /// <summary>An override of a list that is broken in its master too: the gap proof lets the shorter list pass, also where the override lacked another field (ANAM) already.</summary>
    [Fact]
    public void An_override_can_be_shorter_than_its_masters_list()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(2); List(b, "E_List", ["000800:Extra.esm", "000900:Extra.esm", "000801:Extra.esm"], When(1, 7)); });
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            b.Fill(1);
            var list = new FormList(FormKey.Factory("000802:Extra.esm"), StarfieldRelease.Starfield) { EditorID = "E_List", ConditionalEntries = [When(1, 7)] };
            list.Items.AddRange(new[] { "000800:Extra.esm", "000900:Extra.esm", "000801:Extra.esm", "000800:Mod.esm" }.Select(e => new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory(e))));
            b.Mod.FormLists.Add(list);
        }, ["Extra.esm"]);
        Ok(game, "--fix-lists");
        Assert.Equal(("000800:Extra.esm 000801:Extra.esm 000800:Mod.esm", ""), Read(game, New(game), "E_List"));
    }

    [Theory]
    [InlineData("FLST 01000802 (Extra.esm E_List): fields the master has but this plugin lacks: CITC, CTDA x2, INAM, LNAM x12", true)]
    [InlineData("FLST 01000802 (Extra.esm E_List): fields the master has but this plugin lacks: ANAM, LNAM", true)]   // the input lacks ANAM too
    [InlineData("FLST 01000802 (Extra.esm E_List): fields the master has but this plugin lacks: FULL, LNAM", false)]
    [InlineData("FLST 01000803 (Extra.esm E_Other): fields the master has but this plugin lacks: LNAM", false)]
    [InlineData("MISC 01000802 (Extra.esm E_List): fields the master has but this plugin lacks: LNAM", false)]
    [InlineData("FLST 01000802 (Extra.esm E_List): fields the master has but this plugin lacks: ANAM x2", false)]
    [InlineData("FLST 01000802 (Extra.esm E_List): fields the master has but this plugin lacks: BNAM x3", true)]
    [InlineData("FLST 01000802 (Extra.esm E_List): fields the master has but this plugin lacks: BNAM x4", false)]
    public void Only_a_fixed_lists_own_loss_is_meant(string warning, bool meant)
    {
        using var game = Mod(b => List(b, "M_List", ["000900:Mod.esm"]));
        var bytes = File.ReadAllBytes(Input(game));
        var (_, masters, _, records) = PluginEdit.Layout(bytes);
        var ids = new IdMap("Mod.esm", Style.Full, masters.Select(m => (m, Style.Full)));
        var list = records.Single(r => r.Sig == "FLST");
        var fix = FormListFix.Plan(new("", new(ids, masters, _ => Style.Full, records), bytes, records, ids, _ => null, _ => Style.Full, null), [new(PluginEdit.KeyFor(ids, list.FormId), FormKey.Factory("000900:Mod.esm"))]);
        string At(string w) => w.Replace("01000802", $"{list.FormId:X8}");
        Assert.Equal(meant, fix.Intended(At(warning), [At("FLST 01000802 (Extra.esm E_List): fields the master has but this plugin lacks: ANAM, BNAM x3"), At("FLST 01000803 (Extra.esm E_Other): fields the master has but this plugin lacks: FULL")]));
    }

    [Fact]
    public void A_plugin_with_nothing_broken_is_refused()
    {
        using var game = Mod(b => { List(b, "M_List", ["000800:Mod.esm"]); b.Mod.MiscItems.AddNew("M_Misc").Keywords = [Keyword("000900:Mod.esm")]; });
        var (code, stdout, stderr) = Edit(game, "--fix-lists");
        Assert.Equal((2, "RESULT: REFUSED (--fix-lists finds no entry in Mod.esm whose record doesn't exist. It looks at form lists, leveled lists, containers, the items of NPCs and the properties of scripts.)"), (code, stdout.TrimEnd()));
        Assert.Contains("Leave out --fix-lists. `sf-mod-check check` lists every broken link of the plugin.", stderr);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>Without a master, every link into it would look broken.</summary>
    [Fact]
    public void A_missing_master_is_refused()
    {
        using var game = Mod(b => List(b, "M_List", ["000900:Mod.esm", "000801:Base.esm"]));
        File.Delete(Path.Combine(game.Data, "Base.esm"));
        var (code, stdout, stderr) = Edit(game, "--fix-lists");
        Assert.True(code == 2, stdout);
        Assert.Contains("RESULT: REFUSED (Mod.esm's links can't be checked, so its broken list entries aren't known: master Base.esm is not installed", stdout);
        Assert.Contains("--masters-dir", stderr);
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>A plugin whose reading stops has no links to look at, so it isn't said that no entry is broken.</summary>
    [Fact]
    public void A_plugin_that_cant_be_read_in_full_is_refused()
    {
        using var game = Mod(b =>
        {
            List(b, "M_List", ["000900:Mod.esm"]);
            var quest = b.Mod.Quests.AddNew("M_Quest");
            quest.DialogTopics.Add(new DialogTopic(b.Mod.GetNextFormKey(), StarfieldRelease.Starfield) { EditorID = "M_Topic", Quest = quest.ToLink() });
        });
        var bytes = File.ReadAllBytes(Input(game));
        var at = bytes.AsSpan().IndexOf("M_Quest\0"u8);
        var group = at + bytes.AsSpan(at).IndexOf("GRUP"u8);
        Assert.Equal(10, bytes[group + 12]);   // the quest's children
        bytes[group + 8]++;
        File.WriteAllBytes(Input(game), bytes);
        var (code, stdout, stderr) = Edit(game, "--fix-lists");
        Assert.True(code == 2, stdout);
        Assert.Contains("RESULT: REFUSED (Mod.esm can't be read in full, so its broken list entries aren't known: Mutagen stopped reading the plugin: ", stdout);
        Assert.Contains("or leave out --fix-lists.", stderr);
    }

    /// <summary>One list can lose entries and get a new EditorID and its master's name in the same run.</summary>
    [Fact]
    public void It_goes_with_the_edits_of_names_and_the_light_flag()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(1); List(b, "E_List", ["000800:Extra.esm"]); b.Mod.FormLists.First().Name = "Extra things"; });
        game.Mod("Mod.esm", PluginStyle.Full, b =>
        {
            List(b, "Old_List", ["000900:Mod.esm", "000800:Extra.esm"]);
            var list = new FormList(FormKey.Factory("000801:Extra.esm"), StarfieldRelease.Starfield) { EditorID = "E_List", Name = "Other things" };
            list.Items.AddRange([new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory("000901:Mod.esm")), new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory("000800:Extra.esm"))]);
            b.Mod.FormLists.Add(list);
        }, ["Extra.esm"]);
        var stdout = Ok(game, "--fix-lists", "--restore-names", "--rename-editorids", "Old_=New_", "--set-light");
        Assert.Equal(("000800:Extra.esm", ""), Read(game, New(game), "New_List"));
        Assert.Equal(("000800:Extra.esm", ""), Read(game, New(game), "E_List"));
        Assert.Equal([.. "Extra things\0"u8], Record(New(game), "E_List").Subrecords().Single(s => s.Sig == "FULL").Data);
        Assert.Equal(Style.Light, RawHeader.Read(New(game))!.Style);
        Assert.Contains("1 record renamed; ", stdout);
        Assert.Contains("1 name restored; 2 entries dropped from 2 lists; ", stdout);
    }

    [Theory]
    [InlineData("entry kept", "differs in more than its broken entries")]
    [InlineData("place", "differs in more than its broken entries")]
    [InlineData("name", "differs in more than its broken entries")]
    [InlineData("flags", "record header changed")]
    [InlineData("other list", "changed in Items, and no edit touches it")]
    public void The_diff_proof_catches_a_wrong_list(string what, string why)
    {
        using var game = Mod(b =>
        {
            List(b, "Old_List", ["000900:Mod.esm", "000801:Mod.esm", "000802:Mod.esm"], When(2, 9));
            List(b, "M_Good", ["000801:Mod.esm"]);
        });
        EditProof.CorruptForTest = bytes =>
        {
            int Of(byte[] what, int from) => from + bytes.AsSpan(from).IndexOf(what);
            int list = Of([.. "New_List"u8], 0), good = Of([.. "M_Good"u8], 0);
            switch (what)
            {
                case "entry kept": CopyCommandTests.Id(0x01000900).CopyTo(bytes, Of(CopyCommandTests.Id(0x01000801), list)); break;
                case "place": bytes[Of([.. "INAM"u8], list) + 6] = 0; break;
                case "name": bytes[list] = (byte)'X'; break;
                case "flags": bytes[list - 6 - 24 + 9] |= 1; break;
                default: CopyCommandTests.Id(0x01000802).CopyTo(bytes, Of(CopyCommandTests.Id(0x01000801), good)); break;
            }
            return bytes;
        };
        try
        {
            var (code, stdout, _) = Edit(game, "--fix-lists", "--rename-editorids", "Old_=New_");
            Assert.True(code == 1, stdout);
            Assert.Contains(why, stdout);
            Assert.False(File.Exists(New(game)));
        }
        finally { EditProof.CorruptForTest = null; }
    }

    [Fact]
    public void Json_lists_each_entry()
    {
        using var game = Mod(b => List(b, "M_List", ["000800:Mod.esm", "0009FF:Base.esm"]));
        var edit = JsonDocument.Parse(Edit(game, "--fix-lists", "--json").Stdout).RootElement.GetProperty("edits").EnumerateArray().Single();
        Assert.Equal(("fix-lists", "000804:Mod.esm", "FLST", "M_List", 2, "0009FF:Base.esm"), (edit.GetProperty("edit").GetString(), edit.GetProperty("record").GetString(), edit.GetProperty("type").GetString(),
            edit.GetProperty("editorId").GetString(), edit.GetProperty("entry").GetInt32(), edit.GetProperty("oldTarget").GetString()));
    }

    [Theory]
    [InlineData("--drop-master", "Base.esm")]
    [InlineData("--add-master", "Other.esm")]
    [InlineData("--sort-masters")]
    [InlineData("--compact", "light")]
    [InlineData("--renumber", "900")]
    [InlineData("--redirect", "A=B")]
    [InlineData("--remove", "Mod_K0")]
    public void Edits_that_renumber_redirect_or_remove_need_a_run_of_their_own(params string[] other)
    {
        using var game = Mod(b => List(b, "M_List", ["000900:Mod.esm"]));
        foreach (var option in new[] { "--fix-lists", "--restore-names" })
        {
            var (code, stdout, stderr) = Edit(game, [option, .. other]);
            Assert.Equal((2, "RESULT: CANNOT EDIT (bad arguments; see the message above)"), (code, stdout.TrimEnd()));
            Assert.Contains($"{other[0]} and {option} don't go in one run: run edit with {option} first, then again on the new file with {other[0]}.", stderr);
        }
    }
}
