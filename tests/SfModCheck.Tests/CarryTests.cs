// 0.42.0: a change through Mutagen, carried over to the record's own bytes (Carry.cs), and the options of a bulk edit that use it. Made-up records, but
// each way of storing something was first seen in released mods and in the game's plugins.
using System.Buffers.Binary;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Field = (string Type, byte[] Data);
using Game = SfModCheck.Tests.PatchLinksTests.Game;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;

namespace SfModCheck.Tests;

public class CarryTests
{
    // ---- the difference, put into the stored fields

    /// <summary>A light plugin with one full master and the records 800 to 802.</summary>
    static Carry Light() => new(new IdMap("Mod.esm", Style.Light, [("Base.esm", Style.Full)]), ["Base.esm"], _ => Style.Full,
        new uint[] { 0xFE000800, 0xFE000801, 0xFE000802 }.Select(n => new SfModCheck.RawRecord("MISC", 0, n, 0, 0, 0)));

    static List<Field> Fields(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Split(':')).Select(f => (f[0], Convert.FromHexString(f[1]))).ToList();

    static string Put(string stored, string before, string after)
    {
        var (fields, why) = Light().Put(Fields(stored), Fields(before), Fields(after));
        return fields == null ? why! : string.Join(" ", fields.Select(f => $"{f.Type}:{Convert.ToHexString(f.Data)}"));
    }

    [Theory]
    [InlineData("AAAA:01 BBBB:02", "AAAA:01 BBBB:02", "AAAA:01 BBBB:03", "AAAA:01 BBBB:03")]
    // a bit that Mutagen doesn't know stays, and so does a field it leaves out
    [InlineData("AAAA:85 XXXX:09 BBBB:02", "AAAA:05 BBBB:02", "AAAA:04 BBBB:02", "AAAA:84 XXXX:09 BBBB:02")]
    // of rows that are the same, the right one changes
    [InlineData("AAAA:01 BBBB:07 BBBB:07 BBBB:07 CCCC:01", "AAAA:01 BBBB:07 BBBB:07 BBBB:07 CCCC:01", "AAAA:01 BBBB:07 BBBB:08 BBBB:07 CCCC:01", "AAAA:01 BBBB:07 BBBB:08 BBBB:07 CCCC:01")]
    // a middle row goes, and another one comes; the bytes of the others stay
    [InlineData("AAAA:01 BBBB:87 BBBB:08 BBBB:89", "AAAA:01 BBBB:07 BBBB:08 BBBB:09", "AAAA:01 BBBB:07 BBBB:09", "AAAA:01 BBBB:87 BBBB:89")]
    [InlineData("AAAA:81 BBBB:87 CCCC:89", "AAAA:01 BBBB:07 CCCC:09", "AAAA:01 BBBB:07 BBBB:08 CCCC:09", "AAAA:81 BBBB:87 BBBB:08 CCCC:89")]
    // the first field of all goes, and comes
    [InlineData("AAAA:81 BBBB:87", "AAAA:01 BBBB:07", "BBBB:07", "BBBB:87")]
    [InlineData("BBBB:87", "BBBB:07", "AAAA:01 BBBB:07", "AAAA:01 BBBB:87")]
    // a row that moves keeps its bytes
    [InlineData("BBBB:87 BBBB:88 BBBB:89", "BBBB:07 BBBB:08 BBBB:09", "BBBB:08 BBBB:09 BBBB:07", "BBBB:88 BBBB:89 BBBB:87")]
    // of two rows that Mutagen reads as one and the same, the one that moves keeps its own
    [InlineData("BBBB:87 CCCC:01 BBBB:97", "BBBB:07 CCCC:01 BBBB:07", "CCCC:01 BBBB:07 BBBB:07", "CCCC:01 BBBB:87 BBBB:97")]
    // a field that Mutagen leaves out has the name of one that it reads
    [InlineData("AAAA:09 BBBB:01 AAAA:01", "BBBB:01 AAAA:01", "BBBB:01 AAAA:02", "AAAA:09 BBBB:01 AAAA:02")]
    // a field that the plugin has in another place than Mutagen writes it
    [InlineData("BBBB:02 AAAA:81", "AAAA:01 BBBB:02", "AAAA:03 BBBB:02", "BBBB:02 AAAA:83")]
    // a new size: a count in front and a row at the end change, and the byte between them stays
    [InlineData("AAAA:02008500010203", "AAAA:02000500010203", "AAAA:030005000102030405", "AAAA:030085000102030405")]
    [InlineData("AAAA:0207080985", "AAAA:0207080905", "AAAA:01070905", "AAAA:01070985")]
    // a link that the plugin has in another form than most of its links, and one to a record of the master beside it
    [InlineData("AAAA:0108000105000000", "AAAA:010800FE05000000", "AAAA:020800FE05000000", "AAAA:020800FE05000000")]
    [InlineData("AAAA:0108000105000000", "AAAA:010800FE05000000", "AAAA:010800FE06000000", "AAAA:0108000106000000")]
    public void Only_the_difference_goes_into_the_stored_fields(string stored, string before, string after, string now) => Assert.Equal(now, Put(stored, before, after));

    [Theory]
    [InlineData("BBBB:02", "AAAA:01 BBBB:02", "AAAA:03 BBBB:02")]   // changes
    [InlineData("BBBB:02", "AAAA:01 BBBB:02", "BBBB:02")]   // goes
    [InlineData("BBBB:02", "AAAA:01 BBBB:02", "AAAA:01 AAAA:03 BBBB:02")]   // comes after it
    [InlineData("AAAA:010203", "AAAA:01", "AAAA:02")]   // of another size than Mutagen writes
    public void A_place_that_the_plugin_stores_in_another_way_is_refused(string stored, string before, string after) =>
        Assert.Equal("the plugin stores it in another way than Mutagen writes it", Put(stored, before, after));

    [Fact]
    public void Too_long_a_difference_is_refused()
    {
        var (a, b) = (Enumerable.Repeat(("AAAA", new byte[1]), 4100).ToList(), Enumerable.Repeat(("AAAA", new byte[] { 1 }), 4100).ToList());
        Assert.Equal("it is too long to compare", Light().Put(a, a, b).Why);
    }

    // ---- a record, read and written alone

    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");

    /// <summary>A recipe with four parts, of which the second and the third are the same, and what it needs beside it.</summary>
    static Game Recipes(PluginStyle style = PluginStyle.Light, Action<Builder>? also = null)
    {
        var game = new Game();
        game.Mod("Mod.esm", style, b =>
        {
            b.Fill(2);
            var items = new[] { "M_Iron", "M_Lead", "M_Gold" }.Select(n => b.Mod.MiscItems.AddNew(n)).ToList();
            foreach (var name in new[] { "M_First", "M_Second" })
            {
                var recipe = b.Mod.ConstructibleObjects.AddNew(name);
                recipe.Description = "Words";
                recipe.ConstructableComponents = [.. new[] { (0, 1u), (1, 5u), (1, 5u), (2, 9u) }.Select(r => new ConstructibleObjectComponent { Component = items[r.Item1].ToLink<IItemGetter>(), RequiredCount = r.Item2 })];
                recipe.Conditions.Add(new ConditionFloat { ComparisonValue = 1, Data = new GetDeadConditionData() });
            }
            also?.Invoke(b);
        });
        return game;
    }

    static readonly byte[] Head = new byte[24];

    /// <summary>Mutagen makes a record's TitleString from its EditorID, and a game setting's RawData from its Data. Each changes with that field, and that is no other change.</summary>
    [Fact]
    public void A_field_that_mutagen_makes_from_another_changes_with_it()
    {
        var its = Light().Change("MISC", Head, Fields("EDID:4100 DATA:010000000000803F"), new HashSet<string> { "EditorID" }, r => { r.EditorID = "B"; return Done; });
        Assert.Equal("EDID:4200", $"EDID:{Convert.ToHexString(its.Fields![0].Data)}");
        its = Light().Change("GMST", Head, Fields("EDID:754100 DATA:02000000"), new HashSet<string> { "Data" }, r => { ((GameSettingUInt)r).Data = 6; return Done; });
        Assert.Equal("06000000", Convert.ToHexString(its.Fields![1].Data));
    }

    static MiscItem WithKeyword(List<Field> fields, Carry carry, string keyword, out List<Field> now)
    {
        var its = carry.Change("MISC", Head, fields, new HashSet<string> { "Keywords" }, r => { (((IMiscItem)r).Keywords ??= []).Add(Keyword(keyword)); return Done; });
        now = its.Fields ?? throw new Xunit.Sdk.XunitException(its.Said.Refusal!);
        return (MiscItem)carry.Read("MISC", Head, now);
    }

    /// <summary>A light plugin can have its own records in two forms. A new link names one as the plugin does, and a record that isn't there as Mutagen's own would be.</summary>
    [Theory]
    [InlineData(0xFE000802, 0x802, 0xFE000802)]
    [InlineData(0x01000802, 0x802, 0x01000802)]
    [InlineData(0x01000802, 0x805, 0xFE000805)]
    public void A_new_link_has_the_number_that_the_plugin_gives_the_record(uint stored, uint named, uint number)
    {
        var carry = new Carry(new IdMap("Mod.esm", Style.Light, [("Base.esm", Style.Full)]), ["Base.esm"], _ => Style.Full, [new("KYWD", 0, stored, 0, 0, 0)]);
        WithKeyword(Fields("EDID:4100 KSIZ:01000000 KWDA:01080000"), carry, $"{named:X6}:Mod.esm", out var now);
        Assert.Equal([0x801u, number], Enumerable.Range(0, 2).Select(i => BitConverter.ToUInt32(now.Single(f => f.Type == "KWDA").Data, i * 4)));
    }

    /// <summary>A component that Mutagen doesn't know stops its reader, so it is left out of the read, and stays in the record.</summary>
    [Fact]
    public void A_component_that_mutagen_does_not_know_stays()
    {
        var name = Convert.ToHexString("BGSNoSuchThing_Component\0"u8);
        var text = $"EDID:4100 BFCB:{name} DATA:01020304 BFCE: KSIZ:01000000 KWDA:01080000";
        var its = WithKeyword(Fields(text), Light(), "000802:Base.esm", out var now);
        Assert.Equal(2, its.Keywords!.Count);
        Assert.Empty(its.Components);
        Assert.Equal($"EDID:4100 BFCB:{name} DATA:01020304 BFCE: KSIZ:02000000 KWDA:0108000002080000", string.Join(" ", now.Select(f => $"{f.Type}:{Convert.ToHexString(f.Data)}")));
    }

    /// <summary>The kind of a setting is in its name, and that of an object mod in its data.</summary>
    [Fact]
    public void A_record_type_of_several_classes_is_read_as_the_right_one()
    {
        Assert.IsType<GameSettingFloat>(Light().Read("GMST", Head, Fields("EDID:664100 DATA:0000803F")));
        Assert.IsType<GameSettingInt>(Light().Read("GMST", Head, Fields("EDID:694100 DATA:01000000")));
    }

    static (Carry Carry, SfModCheck.RawRecord Rec, byte[] Head, List<Field> Fields) Open(string path, string record)
    {
        var bytes = File.ReadAllBytes(path);
        var (style, masters, _, records) = PluginEdit.Layout(bytes);
        var ids = new IdMap(Path.GetFileName(path), style, masters.Select(m => (m, Style.Full)));
        var rec = records.Single(r => RecordIndex.EditorId(PluginEdit.Body(bytes, r)) == record);
        return (new(ids, masters, _ => Style.Full, records), rec, bytes.AsSpan((int)rec.Offset, 24).ToArray(), Subrecords.Parse(PluginEdit.Body(bytes, rec), out _));
    }

    static Said Done => new("a", "b", "a -> b");

    /// <summary>A placed object, which a plugin with one group can't hold, a cell, and a compressed record.</summary>
    [Fact]
    public void A_record_is_read_alone_whatever_group_it_is_in()
    {
        using var game = Recipes(also: b => { b.Ref().Scale = 3; b.Mod.MiscItems.First().IsCompressed = true; });
        var (carry, rec, head, fields) = Open(Input(game), "B_Ref");
        Assert.Equal(3, ((IPlacedObjectGetter)carry.Read("REFR", head, fields)).Scale);
        var its = carry.Change("REFR", head, fields, new HashSet<string> { "Scale" }, r => { ((IPlacedObject)r).Scale = 4; return Done; });
        Assert.Equal(["XSCL"], its.Fields!.Zip(fields).Where(p => !p.First.Data.AsSpan().SequenceEqual(p.Second.Data)).Select(p => p.First.Type));
        Assert.Equal(4, BitConverter.ToSingle(its.Fields!.Single(f => f.Type == "XSCL").Data));
        (carry, rec, head, fields) = Open(Input(game), "M_Iron");
        Assert.NotEqual(0u, rec.Flags & Flags.Compressed);
        Assert.Equal("M_Iron", carry.Read("MISC", head, fields).EditorID);
    }

    /// <summary>A light plugin's links to its own records keep their form, in the rows that stay and in a new one.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void A_middle_row_goes_out_and_comes_in_again(PluginStyle style)
    {
        using var game = Recipes(style);
        var (carry, _, head, fields) = Open(Input(game), "M_First");
        HashSet<string> tops = ["ConstructableComponents"];
        ConstructibleObjectComponent? row = null;
        var less = carry.Change("COBJ", head, fields, tops, r => { var l = ((IConstructibleObject)r).ConstructableComponents!; row = l[1]; l.RemoveAt(1); return Done; });
        Assert.NotEqual(fields.Select(f => Convert.ToHexString(f.Data)), less.Fields!.Select(f => Convert.ToHexString(f.Data)));
        var back = carry.Change("COBJ", head, less.Fields!, tops, r => { ((IConstructibleObject)r).ConstructableComponents!.Insert(1, row!); return Done; });
        Assert.Equal(fields.Select(f => f.Type + Convert.ToHexString(f.Data)), back.Fields!.Select(f => f.Type + Convert.ToHexString(f.Data)));
        Assert.Empty(back.Fewer);
    }

    [Fact]
    public void A_change_names_the_fields_there_are_fewer_of()
    {
        using var game = Recipes();
        var (carry, _, head, fields) = Open(Input(game), "M_First");
        var its = carry.Change("COBJ", head, fields, new HashSet<string> { "Conditions" }, r => { ((IConstructibleObject)r).Conditions.Clear(); return Done; });
        Assert.Equal(["CTDA"], its.Fewer);
        Assert.Equal(fields.Count - 1, its.Fields!.Count);
    }

    [Fact]
    public void What_a_change_must_not_do_is_refused()
    {
        using var game = Recipes();
        var (carry, _, head, fields) = Open(Input(game), "M_First");
        string? Why(Func<IConstructibleObject, Said> change)
        {
            var its = carry.Change("COBJ", head, fields, new HashSet<string> { "Description" }, r => change((IConstructibleObject)r));
            Assert.Null(its.Fields);
            return its.Said.Refusal;
        }
        Assert.Equal("Mutagen doesn't write a new value there", Why(_ => Done));
        Assert.Equal("its AmountProduced would change too", Why(r => { (r.Description, r.AmountProduced) = ("New", 7); return Done; }));
        Assert.Equal("it doesn't read as it should then", Why(r => { r.Description = "New\0"; return Done; }));
        Assert.Equal("not this one", Why(_ => Said.No("not this one")));
        Assert.Equal("Mutagen can't write it (no)", Why(_ => throw new InvalidOperationException("no")));
        Assert.Throws<EditRefusedException>(() => Why(_ => throw new EditRefusedException("a", "b")));
        Assert.True(carry.Change("COBJ", head, fields, new HashSet<string>(), _ => Said.Already).Said.Same);
        Assert.NotNull(carry.Change("COBJ", head, fields, new HashSet<string> { "EditorID" }, r => { r.EditorID = "M_Renamed"; return Done; }).Fields);   // Mutagen has it under two names
    }

    // ---- edit --set with a row in the path

    static string Ok(Game game, params string[] args) => EditListFixTests.Ok(game, args);

    static string No(Game game, params string[] args)
    {
        var (code, stdout, stderr) = EditListFixTests.Edit(game, args);
        Assert.True(code == 2 && stdout.Contains("RESULT: REFUSED"), stdout + stderr);
        Assert.False(File.Exists(New(game)));
        return stderr;
    }

    static string Parts(string path, string record)
    {
        var names = Records(path).Where(r => r.Type == "MISC").ToDictionary(r => r.FormId, r => PatchLinksTests.Edid(r));
        var data = Record(path, record).Subrecords().Single(s => s.Sig == "FVPA").Data;
        return string.Join(" ", data.Chunk(12).Select(c => $"{names.GetValueOrDefault(BitConverter.ToUInt32(c)) ?? Convert.ToHexString(c[..4])}:{BinaryPrimitives.ReadUInt32LittleEndian(c.AsSpan(4))}"));
    }

    static readonly string[] First = ["--type", "COBJ", "--where", "EditorID = M_First"];

    [Theory]
    [InlineData("ConstructableComponents[2].RequiredCount=6", "M_Iron:1 M_Lead:5 M_Lead:6 M_Gold:9", "ConstructableComponents[2].RequiredCount: 5 -> 6")]
    [InlineData("ConstructableComponents[last].RequiredCount=6", "M_Iron:1 M_Lead:5 M_Lead:5 M_Gold:6", "ConstructableComponents[last].RequiredCount: 9 -> 6")]
    [InlineData("ConstructableComponents[Component=M_Gold].RequiredCount=6", "M_Iron:1 M_Lead:5 M_Lead:5 M_Gold:6", "ConstructableComponents[Component=M_Gold].RequiredCount: 9 -> 6")]
    [InlineData("ConstructableComponents[RequiredCount=1].RequiredCount=6", "M_Iron:6 M_Lead:5 M_Lead:5 M_Gold:9", "ConstructableComponents[RequiredCount=1].RequiredCount: 1 -> 6")]
    [InlineData("ConstructableComponents[1].Component=M_Iron", "M_Iron:1 M_Iron:5 M_Lead:5 M_Gold:9", "ConstructableComponents[1].Component: [000803:Mod.esm] -> M_Iron [000802:Mod.esm]")]
    public void One_row_changes(string set, string now, string said)
    {
        using var game = Recipes();
        var stdout = Ok(game, [.. First, "--set", set]);
        Assert.Equal(now, Parts(New(game), "M_First"));
        Assert.Contains($"changed COBJ M_First [000805:Mod.esm]: {said}{Environment.NewLine}", stdout);
        Assert.Equal(Records(Input(game)).Where(r => PatchLinksTests.Edid(r) != "M_First").Select(r => Convert.ToHexString(r.Bytes)), Records(New(game)).Where(r => PatchLinksTests.Edid(r) != "M_First").Select(r => Convert.ToHexString(r.Bytes)));
        Assert.Equal(Record(Input(game), "M_First").Subrecords().Where(s => s.Sig != "FVPA").Select(s => s.Sig + Convert.ToHexString(s.Data)),
            Record(New(game), "M_First").Subrecords().Where(s => s.Sig != "FVPA").Select(s => s.Sig + Convert.ToHexString(s.Data)));
    }

    /// <summary>Each option sees what the ones before it did, also when a field that BulkEdit finds by itself is between them, and one path may be given again.</summary>
    [Fact]
    public void The_options_work_in_their_order()
    {
        using var game = Recipes();
        var stdout = Ok(game, [.. First, "--set", "ConstructableComponents[0].RequiredCount=2", "--set", "AmountProduced=3", "--set", "ConstructableComponents[RequiredCount=2].RequiredCount=4", "--set", "ConstructableComponents[0].RequiredCount=7"]);
        Assert.Equal("M_Iron:7 M_Lead:5 M_Lead:5 M_Gold:9", Parts(New(game), "M_First"));
        Assert.Contains("RequiredCount=2].RequiredCount: 2 -> 4", stdout);
        Assert.Contains("ConstructableComponents[0].RequiredCount: 4 -> 7", stdout);
        Assert.Contains("; 1 record changed; ", stdout);
    }

    [Fact]
    public void A_record_that_has_the_value_stays_as_it_is()
    {
        using var game = Recipes(also: b => b.Mod.ConstructibleObjects.Last().ConstructableComponents![0].RequiredCount = 4);
        Assert.Contains("M_First [000805:Mod.esm] is so already: --set ConstructableComponents[0].RequiredCount would change nothing.", No(game, [.. First, "--set", "ConstructableComponents[0].RequiredCount=1"]));
        var stdout = Ok(game, "--type", "COBJ", "--set", "ConstructableComponents[0].RequiredCount=4");
        Assert.Contains("; 1 record changed; ", stdout);
        Assert.Contains("already so: 1 of the records chosen, left as it is", stdout);
    }

    /// <summary>A cell with a placed object, a world with a cell, and a quest with a branch, a topic, a line and a scene.</summary>
    static Game Groups(PluginStyle style = PluginStyle.Full) => Recipes(style, b =>
    {
        b.Ref().Scale = 1;
        var quest = b.Mod.Quests.AddNew("M_Quest");
        var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink(), Priority = 50 };
        foreach (var name in new[] { "M_Line", "M_Other" })
            topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = name, Responses = [new() { ResponseText = "Hello" }, new() { ResponseText = "Bye" }] });
        quest.DialogTopics.Add(topic);
        quest.DialogBranches.Add(new DialogBranch(b.Mod) { EditorID = "M_Branch", Quest = quest.ToNullableLink<IQuestGetter>(), Flags = DialogBranch.Flag.TopLevel });
        quest.Scenes.Add(new Scene(b.Mod) { EditorID = "M_Scene", Quest = new FormLinkNullable<IQuestGetter>(quest.FormKey), Actors = [new() { BehaviorFlags = 0 }, new() { BehaviorFlags = 0 }] });
        var world = b.Mod.Worldspaces.AddNew("M_World");
        world.DistantLodMultiplier = 2;
    });

    /// <summary>Records that stand in the group of another one: with a field that has a fixed place, and one that a list holds.</summary>
    [Theory]
    [InlineData("REFR", "B_Ref", "Scale=2", "XSCL")]
    [InlineData("CELL", "B_Cell", "Flags=0x3", "DATA")]
    [InlineData("WRLD", "M_World", "DistantLodMultiplier=3", "NAMA")]
    [InlineData("DIAL", "M_Topic", "Priority=60", "PNAM")]
    [InlineData("INFO", "M_Line", "Responses[1].ResponseText=Good night", "NAM1")]
    [InlineData("SCEN", "M_Scene", "Actors[last].BehaviorFlags=1", "LNAM DNAM")]
    [InlineData("DLBR", "M_Branch", "Flags=0", "DNAM")]
    public void A_record_inside_a_group_changes(string type, string record, string set, string field)
    {
        foreach (var style in new[] { PluginStyle.Full, PluginStyle.Light })
        {
            using var game = Groups(style);
            Ok(game, "--type", type, "--where", $"EditorID = {record}", "--set", set);
            var (old, now) = (Records(Input(game)), Records(New(game)));
            Assert.Equal(old.Select(r => (r.Type, r.FormId)), now.Select(r => (r.Type, r.FormId)));
            Assert.Equal([record], old.Zip(now).Where(p => !p.First.Bytes.AsSpan().SequenceEqual(p.Second.Bytes)).Select(p => PatchLinksTests.Edid(p.First)));
            var (was, its) = (Record(Input(game), record).Subrecords(), Record(New(game), record).Subrecords());
            Assert.Equal(was.Select(s => s.Sig), its.Select(s => s.Sig));
            Assert.Contains(was.Zip(its).Where(p => !p.First.Data.AsSpan().SequenceEqual(p.Second.Data)).Select(p => p.First.Sig).Distinct().Single(), field.Split(' '));
        }
    }

    [Theory]
    [InlineData("REFR", "B_Ref", "Scale=2", "XSCL")]
    [InlineData("INFO", "M_Line", "Responses[1].ResponseText=Good night", "NAM1")]
    public void A_record_inside_a_group_changes_in_a_plugin_of_overrides(string type, string record, string set, string field)
    {
        using var game = Groups();
        Assert.Contains("; 1 record changed; ", Ok(game, "--type", type, "--where", $"EditorID = {record}", "--set", set, "--as-overrides"));
        var (was, its) = (Record(Input(game), record).Subrecords(), Record(New(game), record).Subrecords());
        Assert.Equal([field], was.Zip(its).Where(p => !p.First.Data.AsSpan().SequenceEqual(p.Second.Data)).Select(p => p.First.Sig).Where(s => s is not ("NAME" or "TPIC")));
    }

    /// <summary>The links go to the new plugin of overrides by their FormKeys, and the file that a new link needs becomes its master.</summary>
    [Fact]
    public void A_row_changes_in_a_plugin_of_overrides()
    {
        using var game = Recipes();
        var stdout = Ok(game, [.. First, "--set", "ConstructableComponents[1].Component=B_Misc", "--as-overrides"]);
        Assert.Contains("ConstructableComponents[1].Component: [000803:Mod.esm] -> B_Misc [000800:Base.esm]", stdout);
        using var g = new GameData(game.Data);
        g.Open("Base.esm"); g.Open("Mod.esm");
        using var mod = g.OpenPlugin(New(game));
        Assert.Equal("000800:Base.esm", mod.ConstructibleObjects.Single().ConstructableComponents![1].Component.FormKey.ToString());
    }

    [Fact]
    public void A_record_of_the_wrong_type_is_refused()
    {
        using var game = Recipes(also: b => b.Mod.Npcs.AddNew("M_Npc").Factions.Add(new() { Faction = b.Mod.Factions.AddNew("M_Faction").ToLink<IFactionGetter>() }));
        Assert.Contains("M_Iron [000802:Mod.esm] is a MISC, and NPC_'s Factions[0].Faction doesn't take that type.", No(game, "--type", "NPC_", "--set", "Factions[0].Faction=M_Iron"));
    }

    [Theory]
    [InlineData("ConstructableComponents[4].RequiredCount=1", "COBJ M_First [000805:Mod.esm]: --set can't change ConstructableComponents[4].RequiredCount: it has no ConstructableComponents[4]: the list has 4 rows.")]
    [InlineData("ConstructableComponents[Component=M_Lead].RequiredCount=1", "2 rows of ConstructableComponents have Component = M_Lead.")]
    [InlineData("ConstructableComponents[Component=B_Misc].RequiredCount=1", "it has no ConstructableComponents[Component=B_Misc]: the list has 4 rows.")]
    [InlineData("ConstructableComponents[1].Count=1", "edit refused: ConstructableComponents[1] has no part \"Count\". Its parts: ")]
    [InlineData("ConstructableComponents[1]=1", "it is a group of fields.")]
    [InlineData("ConstructableComponents[1].RequiredCount=-1", "COBJ's ConstructableComponents[1].RequiredCount is a whole number, and \"-1\" isn't one it can hold.")]
    [InlineData("ConstructableComponents[1].Component=M_Nothing", "M_Nothing")]
    public void What_a_path_does_not_name_is_refused(string set, string why)
    {
        using var game = Recipes();
        Assert.Contains(why, No(game, [.. First, "--set", set]));
    }
}
