// 0.44.0: `version-patch` writes what a new version of a plugin changes as a patch of the old one. Each test builds two versions of a made-up plugin,
// runs the command, and reads the patch's numbers by its own master list. What the proof catches is shown with patches that are wrong on purpose.
using System.Buffers.Binary;
using System.Text.Json.Nodes;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using static SfModCheck.Tests.CopyCommandTests;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class VersionPatchTests
{
    static string Of(Game game, string version) => Path.Combine(game.Dir, version, "Mod.esm");

    /// <summary>One version of Mod.esm, in a folder of its own.</summary>
    static string Version(Game game, string version, Action<Builder> build, PluginStyle style = PluginStyle.Full, string[]? masters = null, params (string Record, string Sig, Func<uint, byte[]> Data)[] bytes)
    {
        game.Mod("Mod.esm", style, build, masters, bytes);
        return Moved(game, version);
    }

    static string Moved(Game game, string version)
    {
        Directory.CreateDirectory(Path.Combine(game.Dir, version));
        File.Move(Path.Combine(game.Data, "Mod.esm"), Of(game, version), true);
        return Of(game, version);
    }

    /// <summary>One version with a record that can't be read.</summary>
    static void Damaged(Game game, string version, string record, Action<Builder> build)
    {
        game.Mod("Mod.esm", PluginStyle.Full, build);
        game.Damage("Mod.esm", record);
        Moved(game, version);
    }

    static string[] Args(Game game, params string[] rest) => [Of(game, "old"), Of(game, "new"), "--data", game.Data, "--out", New(game), "--quiet", .. rest];
    static (int Code, string Stdout, string Stderr) Run(Game game, params string[] rest) => ExeTests.RunSplit(["version-patch", .. Args(game, rest)]);

    /// <summary>The command in this process, with the settings that RunSplit gives the exe: caches in the test's own folder (Sandbox), no copy of the Data
    /// folder (TestSetup).</summary>
    static (int Code, string Stdout, string Stderr) InProcess(params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = VersionPatchCommand.Run(args, "9.9.9", "byline", o, e);
        return (code, o.ToString(), e.ToString());
    }

    static (string Stdout, string Result) Ends(Game game, int exit, params string[] rest)
    {
        File.Delete(New(game));
        var (code, stdout, stderr) = InProcess(Args(game, rest));
        Assert.True(code == exit, stdout + stderr);
        return (stdout.Replace("\r", ""), ExeTests.ResultLine(stdout));
    }

    static void Refused(Game game, string reason)
    {
        File.Delete(New(game));
        var (code, stdout, stderr) = InProcess(Args(game));
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("RESULT: REFUSED (", stdout);
        Assert.Contains(reason, ExeTests.ResultLine(stdout));
        Assert.Contains("version-patch refused: ", stderr);
        Assert.False(File.Exists(New(game)));
    }

    static MiscItem Item(Builder b, uint id, string name, int value = 1, params string[] keywords)
    {
        var m = new MiscItem(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = name, Value = value };
        if (keywords.Length > 0) m.Keywords = [.. keywords.Select(Keyword)];
        b.Mod.MiscItems.Add(m);
        return m;
    }

    static void OldOne(Builder b)
    {
        b.Fill(3);   // 000800 to 000802
        Item(b, 0x810, "M_Sword", 3, "000800:Mod.esm");
        Item(b, 0x811, "M_Shield", 4);
        b.Top<MiscItem>("B_Misc").Value = 6;
    }

    static void NewOne(Builder b)
    {
        b.Fill(3);
        b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, 0x820), StarfieldRelease.Starfield) { EditorID = "M_NewWord" });
        Item(b, 0x810, "M_Sword", 9, "000820:Mod.esm", "000801:Mod.esm");
        Item(b, 0x811, "M_Shield", 4);
        Item(b, 0x821, "M_Axe", 5, "000820:Mod.esm");
        b.Top<MiscItem>("B_Misc").Value = 6;
        b.Top<Spell>("B_Spell").Name = "Changed";
    }

    /// <summary>What changed is an override of the old plugin, and what is new has the number that the new version gave it, whatever type the plugin has.
    /// The unchanged records aren't in it.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void The_patch_holds_what_the_new_version_changed_and_added(PluginStyle style)
    {
        using var game = new Game();
        Version(game, "old", OldOne, style);
        Version(game, "new", NewOne, style);
        var (before, after) = (File.ReadAllBytes(Of(game, "old")), File.ReadAllBytes(Of(game, "new")));
        var (code, stdout, stderr) = Run(game);
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: KEPT (4 records: 1 changed, 3 added; 4 proofs passed; New.esm; ", ExeTests.ResultLine(stdout));
        Assert.Equal(["Base.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        Assert.Equal(["B_Spell", "M_Axe", "M_NewWord", "M_Sword"], Records(New(game)).Select(PatchLinksTests.Edid).Order());
        // the game has the old version beside the patch
        File.Copy(Of(game, "old"), Path.Combine(game.Data, "Mod.esm"), true);
        Assert.Equal("Mod.esm 000820, Mod.esm 000801", Links(game, "M_Sword", "KWDA"));
        Assert.Equal("Mod.esm 000820", Links(game, "M_Axe", "KWDA"));
        var ids = game.Map(New(game), "New.esm");
        Assert.Equal(("Mod.esm", 0x821u), ids.DecodeAsRead(Record(New(game), "M_Axe").FormId) is var d ? (d.File, d.Local) : default);
        Assert.Contains("added: KYWD M_NewWord [000820:Mod.esm]", stdout);
        Assert.Equal(before, File.ReadAllBytes(Of(game, "old")));
        Assert.Equal(after, File.ReadAllBytes(Of(game, "new")));
    }

    /// <summary>DSDL is a link that Mutagen keeps as bytes, so the proof has to compare it by the record it names: the plugin's own records are a master's in
    /// the patch.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void A_link_that_mutagen_keeps_as_bytes_names_the_same_record(PluginStyle style)
    {
        using var game = new Game();
        game.Mod("Extra.esm", style, b => b.Fill(1));   // a master of the plugin's own type counts in its numbers
        Version(game, "old", OldOne, style, ["Extra.esm"]);
        Version(game, "new", NewOne, style, ["Extra.esm"], ("M_Sword", "DSDL", own => Id(own | 0x820)));
        var (code, stdout, stderr) = Run(game);
        Assert.True(code == 0, stdout + stderr);
        File.Copy(Of(game, "old"), Path.Combine(game.Data, "Mod.esm"), true);
        Assert.Equal("Mod.esm 000820", Links(game, "M_Sword", "DSDL"));
    }

    /// <summary>An override can't take a record out, so each one is named, and the result says that the patch isn't the whole new version.</summary>
    [Fact]
    public void A_record_that_only_the_new_version_lost_is_named()
    {
        using var game = new Game();
        Version(game, "old", b => { OldOne(b); b.Top<Spell>("B_Spell").Name = "Changed"; Item(b, 0x830, "M_Gone"); });
        Version(game, "new", b => { b.Fill(3); Item(b, 0x810, "M_Sword", 9); Item(b, 0x811, "M_Shield", 4); b.Top<MiscItem>("B_Misc").Value = 6; });
        var (code, stdout, stderr) = Run(game);
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("STAYS: MISC M_Gone [000830:Mod.esm]: the new version doesn't have it, and a patch can't take a record out", stdout);
        Assert.Matches(@"(?m)^STAYS: SPEL B_Spell \[\w{6}:Base\.esm\]: the new version doesn't change this record any more", stdout);
        Assert.StartsWith("RESULT: INCOMPLETE (1 record: 1 changed; the old version keeps 2 things named above; 4 proofs passed; ", ExeTests.ResultLine(stdout));
        Assert.Equal(["M_Sword"], Records(New(game)).Select(PatchLinksTests.Edid));
        File.Delete(New(game));
        var json = JsonNode.Parse(Run(game, "--json").Stdout)!;
        Assert.Equal(["lost", "lost"], json["oldVersionKeeps"]!.AsArray().Select(l => (string)l!["kind"]!));
        Assert.Equal(("incomplete", true, "changed"), ((string)json["result"]!, (bool)json["kept"]!, (string)json["records"]![0]!["change"]!));
    }

    [Fact]
    public void A_number_that_another_type_of_record_has_in_the_old_version_is_refused()
    {
        using var game = new Game();
        Version(game, "old", OldOne);
        Version(game, "new", b => { OldOne(b); b.Mod.MiscItems.Remove(new FormKey(b.Mod.ModKey, 0x811)); b.Mod.Globals.Add(new Global(new FormKey(b.Mod.ModKey, 0x811), StarfieldRelease.Starfield) { EditorID = "M_Number", Data = 1 }); });
        Refused(game, "the new version uses a number that is another type of record in the old one: GLOB M_Number [000811:Mod.esm] is MISC M_Shield [000811:Mod.esm] there");
    }

    [Fact]
    public void Two_plugins_that_arent_versions_of_one_another_are_refused()
    {
        using var game = new Game();
        Version(game, "old", OldOne);
        // 000810 and 000811 are items in both, and B_Misc is changed by both
        Version(game, "new", b => { for (uint i = 0; i < 9; i++) Item(b, 0x810 + i, "Other" + i, 20 + (int)i); b.Top<MiscItem>("B_Misc").Value = 9; });
        Refused(game, "the two files named Mod.esm share too little for a patch: the first one has 6 records, and the second one has 3 under the same number, 2 with another EditorID and other content.");
        Version(game, "new", b => b.Top<MiscItem>("B_Misc").Value = 9);
        Refused(game, "the first one has 6 records, and the second one has 1 under the same number.");
        Version(game, "new", b => Item(b, 0x830, "Other"));
        Refused(game, "the first one has 6 records, and the second one has none under the same number.");
        File.Move(Of(game, "old"), Path.Combine(game.Dir, "old", "Mod-1.0.esm"));
        var (code, stdout, _) = InProcess([Path.Combine(game.Dir, "old", "Mod-1.0.esm"), .. Args(game)[1..]]);
        Assert.Equal(2, code);
        Assert.Contains("REFUSED (Mod-1.0.esm and Mod.esm have different file names", stdout);
    }

    [Fact]
    public void Another_type_of_plugin_and_two_equal_versions_are_refused()
    {
        using var game = new Game();
        Version(game, "old", OldOne);
        Version(game, "new", NewOne, PluginStyle.Light);
        Refused(game, "the old version of Mod.esm is a full plugin and the new one a light plugin");
        Version(game, "new", OldOne);
        Refused(game, "the two versions of Mod.esm hold the same records, so there is nothing to patch");
        Version(game, "new", b => { OldOne(b); b.Mod.MiscItems.Remove(new FormKey(b.Mod.ModKey, 0x811)); });
        Refused(game, "the new version of Mod.esm changes nothing that a patch can hold");
    }

    [Fact]
    public void A_localized_version_is_refused()
    {
        using var game = new Game();
        Version(game, "old", OldOne);
        var bytes = File.ReadAllBytes(Version(game, "new", NewOne));
        bytes[8] |= 0x80;
        File.WriteAllBytes(Of(game, "new"), bytes);
        Refused(game, "is localized: its texts are in string files");
    }

    static Cell Room(Builder b, uint id, string name, params PlacedObject[] refs)
    {
        var cell = new Cell(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = name, Flags = Cell.Flag.IsInteriorCell };
        cell.Temporary.AddRange(refs);
        var block = new CellSubBlock { BlockNumber = (int)CopyRecords.BlockOf(id, 3), GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] };
        b.Mod.Cells.Add(new CellBlock { BlockNumber = (int)CopyRecords.BlockOf(id, 2), GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = [block] });
        return cell;
    }
    static PlacedObject Placed(Builder b, uint id, string name, float scale = 1) => new(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = name, Scale = scale, Base = new FormLinkNullable<IPlaceableObjectGetter>(new FormKey(b.Mod.ModKey, 0x900)) };

    /// <summary>A placed object brings its cell along, and one that the new version moved to another cell is in that cell in the patch.</summary>
    [Fact]
    public void A_placed_object_is_in_the_cell_it_has_in_the_new_version()
    {
        using var game = new Game();
        Version(game, "old", b => { Item(b, 0x900, "M_Thing"); Room(b, 0x801, "M_Hall", Placed(b, 0x811, "M_Lamp"), Placed(b, 0x812, "M_Chair")); Room(b, 0x802, "M_Attic"); });
        Version(game, "new", b => { Item(b, 0x900, "M_Thing"); Room(b, 0x801, "M_Hall", Placed(b, 0x811, "M_Lamp", 2)); Room(b, 0x802, "M_Attic", Placed(b, 0x812, "M_Chair"), Placed(b, 0x813, "M_Box")); });
        var (code, stdout, stderr) = Run(game);
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("RESULT: KEPT (5 records: 2 changed, 1 added, 2 brought along; ", ExeTests.ResultLine(stdout));
        Assert.Contains("WARNING: REFR M_Chair [000812:Mod.esm] is in another cell in the new version", stdout);
        File.Copy(Of(game, "old"), Path.Combine(game.Data, "Mod.esm"), true);
        File.Copy(New(game), Path.Combine(game.Data, "New.esm"), true);
        var patch = RecordIndex.Build(Path.Combine(game.Data, "New.esm"), m => RawHeader.Read(Path.Combine(game.Data, m)), out _, readAs: "Mod.esm")!;
        Assert.Equal(["M_Box 802", "M_Chair 802", "M_Lamp 801"], patch.Records.Values.Where(r => r.Cell != null).Select(r => $"{r.EditorId} {r.Cell!.Value.Local:X}").Order());
    }

    [Fact]
    public void A_new_navmesh_is_refused()
    {
        using var game = new Game();
        Version(game, "old", b => { OldOne(b); Room(b, 0x901, "M_Hall"); });
        Version(game, "new", b =>
        {
            NewOne(b);
            var cell = Room(b, 0x901, "M_Hall");
            cell.NavigationMeshes.Add(new NavigationMesh(new FormKey(b.Mod.ModKey, 0x902), StarfieldRelease.Starfield) { EditorID = "M_Navm", NavmeshGeometry = PatchLinksTests.Mesh(cell.FormKey, 0) });
        });
        Refused(game, "the new version adds a navmesh, NAVM M_Navm [000902:Mod.esm]");
    }

    static void Talk(Builder b, uint lineUnder, string text = "")
    {
        var quest = new Quest(new FormKey(b.Mod.ModKey, 0x801), StarfieldRelease.Starfield) { EditorID = "M_Quest" };
        foreach (var id in new uint[] { 0x802, 0x803 })
        {
            var topic = new DialogTopic(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = $"M_Topic{id:X}", Name = text, Quest = quest.ToLink() };
            if (id == lineUnder) topic.Responses.Add(new DialogResponses(new FormKey(b.Mod.ModKey, 0x804), StarfieldRelease.Starfield) { EditorID = "M_Line" });
            quest.DialogTopics.Add(topic);
        }
        b.Mod.Quests.Add(quest);
    }

    /// <summary>A topic brings its quest along. A line that is under another topic now would be under both.</summary>
    [Fact]
    public void A_line_that_moved_to_another_topic_is_refused()
    {
        using var game = new Game();
        Version(game, "old", b => Talk(b, 0x802));
        Version(game, "new", b => Talk(b, 0x802, "Words"));
        var (code, stdout, stderr) = Run(game);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("brought along: QUST M_Quest [000801:Mod.esm], because a record that belongs to it is in the patch", stdout);
        File.Delete(New(game));
        Version(game, "new", b => Talk(b, 0x803));
        Refused(game, "INFO M_Line [000804:Mod.esm] belongs to DIAL M_Topic803 [000803:Mod.esm] in the new version, and to DIAL M_Topic802 [000802:Mod.esm] in the old one");
    }

    /// <summary>The game layers a partial form over the earlier copy, so a field that only the old version sets stays.</summary>
    [Fact]
    public void What_a_partial_form_leaves_of_the_old_version_is_named()
    {
        using var game = new Game();
        Version(game, "old", b => Quest(b, false, 10, 20));
        Version(game, "new", b => Quest(b, true, 20, 30));
        var (code, stdout, stderr) = Run(game);
        Assert.True(code == 2, stdout + stderr);
        var line = Assert.Single(stdout.Split('\n'), l => l.StartsWith("PARTLY: "));
        Assert.Contains("QUST M_Quest [000801:Mod.esm]: it is a partial form in the new version", line);
        Assert.Contains("stage 10", line);
        Assert.Contains("FULL", line);
        Assert.DoesNotContain("stage 20", line);
        Assert.StartsWith("RESULT: INCOMPLETE (1 record: 1 changed; the old version keeps 1 thing named above; ", ExeTests.ResultLine(stdout));
    }

    /// <summary>A new master loads after the old version, so an override that both versions have would lose to it.</summary>
    [Fact]
    public void Overrides_come_again_when_the_new_version_has_a_new_master()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(2); b.Top<MiscItem>("B_Misc").Value = 50; });
        Version(game, "old", OldOne);
        Version(game, "new", b => { OldOne(b); Item(b, 0x821, "M_Axe", 5, "000801:Extra.esm"); }, masters: ["Extra.esm"]);
        var (code, stdout, stderr) = Run(game);
        Assert.True(code == 0, stdout + stderr);
        Assert.Matches(@"(?m)^the same: MISC B_Misc \[\w{6}:Base\.esm\] in both versions, and here because the new version has a new master", stdout);
        Assert.Equal(["B_Misc", "M_Axe"], Records(New(game)).Select(PatchLinksTests.Edid).Order());
        File.Copy(Of(game, "old"), Path.Combine(game.Data, "Mod.esm"), true);
        Assert.Equal("Extra.esm 000801", Links(game, "M_Axe", "KWDA"));
    }

    /// <summary>copy leaves out the lists of a worldspace that the Creation Kit makes, and the proof passes over them and over nothing else.</summary>
    [Fact]
    public void A_changed_worldspace_goes_without_the_lists_of_the_creation_kit()
    {
        using var game = new Game();
        static void World(Builder b, string name) => b.Mod.Worldspaces.Add(new Worldspace(new FormKey(b.Mod.ModKey, 0x801), StarfieldRelease.Starfield) { EditorID = "M_World", Name = name });
        Version(game, "old", b => World(b, "One"));
        Version(game, "new", b => World(b, "Two"), bytes: [("M_World", "OFST", _ => Id(7, 8)), ("M_World", "RNAM", own => [.. Id(0), .. Id(1), .. Id(own | 0x801), .. Id(0)])]);
        var (code, stdout, stderr) = Run(game);
        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain(Record(New(game), "M_World").Subrecords(), s => s.Sig is "RNAM" or "OFST");
    }

    static ProofResult Prove(Game game, string patch, params PatchLimit[] limits) =>
        VersionPatch.Prove(Of(game, "old"), Of(game, "new"), patch, [.. limits], EditProof.MasterFinder([game.Data]));

    static void Change(RawPlugin raw, string record, string sig, Action<byte[]> change)
    {
        var r = raw.Records().Single(r => PatchLinksTests.Edid(r) == record);
        var subs = r.Subrecords().ConvertAll(s => (s.Sig, Data: s.Data.ToArray()));
        change(subs.Single(s => s.Sig == sig).Data);
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [r.FormId] = r.WithSubrecords(subs) });
    }

    /// <summary>The proof reads the file and not the plan: a patch of another version, with a record less, with a number that names another record, or
    /// with an unnamed limit doesn't pass.</summary>
    [Fact]
    public void The_proof_finds_a_patch_that_isnt_the_new_version()
    {
        using var game = new Game();
        Version(game, "old", OldOne);
        Version(game, "new", NewOne);
        Assert.Equal(0, Run(game).Code);
        var good = File.ReadAllBytes(New(game));
        Assert.True(Prove(game, New(game)) is { Passed: true }, Prove(game, New(game)).Reason);

        string Wrong(Action<RawPlugin> change)
        {
            var path = Path.Combine(game.Dir, "New.esm");
            File.WriteAllBytes(path, good);
            var raw = RawPlugin.Read(path);
            change(raw);
            raw.Write(path);
            var proof = Prove(game, path);
            Assert.False(proof.Passed);
            return proof.Reason;
        }
        // the keyword 000820 of the new version becomes 000802, which is another record
        Assert.Contains("MISC M_Axe [000821:Mod.esm] isn't the new version's in the patch: Keywords", Wrong(raw => Change(raw, "M_Axe", "KWDA", d => d[0] = 2)));
        Assert.Contains("MISC M_Sword [000810:Mod.esm] isn't the new version's in the patch", Wrong(raw => Change(raw, "M_Sword", "DATA", d => d[0] = 1)));

        // the new version goes on without the patch: a record more, a changed one that the patch doesn't have, and a lost one
        File.WriteAllBytes(New(game), good);
        Version(game, "new", b => { NewOne(b); Item(b, 0x822, "M_Late"); });
        Assert.Contains("MISC M_Late [000822:Mod.esm] isn't in the patch, and the old version doesn't have it", Prove(game, New(game)).Reason);
        Version(game, "new", b => { NewOne(b); b.Mod.MiscItems[new FormKey(b.Mod.ModKey, 0x811)].Value = 8; });
        Assert.Contains("MISC M_Shield [000811:Mod.esm] isn't in the patch, and the old version has another one", Prove(game, New(game)).Reason);
        Version(game, "new", b => { NewOne(b); b.Mod.MiscItems.Remove(new FormKey(b.Mod.ModKey, 0x811)); });
        Assert.Contains("MISC M_Shield [000811:Mod.esm] is only in the old version, and the report doesn't name it", Prove(game, New(game)).Reason);
        Version(game, "new", b => { NewOne(b); b.Mod.MiscItems.Remove(new FormKey(b.Mod.ModKey, 0x821)); });
        Assert.Contains("the patch holds 000821:Mod.esm, which the new version doesn't have", Prove(game, New(game)).Reason);
    }

    /// <summary>A changed record that copy can't carry is named and stays as the old version has it. A new one refuses the run, because a link to it would
    /// point to nothing.</summary>
    [Fact]
    public void A_record_that_copy_cant_carry_is_named_or_refuses_the_run()
    {
        using var game = new Game();
        Version(game, "old", OldOne);
        Damaged(game, "new", "M_Sword", NewOne);
        var (code, stdout, stderr) = Run(game);
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("LEFT OUT: MISC M_Sword [000810:Mod.esm]: ", stdout);
        Assert.StartsWith("RESULT: INCOMPLETE (3 records: 3 added; the old version keeps 1 thing named above; ", ExeTests.ResultLine(stdout));
        File.Delete(New(game));
        Damaged(game, "new", "M_Axe", NewOne);
        Refused(game, "the new version adds MISC M_Axe [000821:Mod.esm], which can't go into a patch: ");
    }

    /// <summary>`diff` reads the first of two records with one number, so a change of the second would be lost without a word.</summary>
    [Fact]
    public void A_version_that_holds_a_record_twice_is_refused()
    {
        using var game = new Game();
        Version(game, "old", OldOne);
        Version(game, "new", NewOne);
        File.Move(Of(game, "new"), Path.Combine(game.Data, "Mod.esm"));
        game.Restore("Mod.esm", 0x01000802, 0x01000801);
        File.Move(Path.Combine(game.Data, "Mod.esm"), Of(game, "new"));
        Refused(game, "holds a record twice, so its records can't be compared safely");
    }

    [Fact]
    public void Neither_version_is_written_over()
    {
        using var game = new Game();
        Version(game, "old", OldOne);
        Version(game, "new", NewOne);
        byte[] Both() => [.. File.ReadAllBytes(Of(game, "old")), .. File.ReadAllBytes(Of(game, "new"))];
        var before = Both();
        foreach (var version in new[] { "old", "new" })
        {
            var (code, stdout, stderr) = InProcess(Args(game, "--log", Of(game, version)));
            Assert.True(code == 2, stdout);
            Assert.StartsWith("RESULT: CANNOT WRITE (the log file can't be used)", ExeTests.ResultLine(stdout));
            Assert.Contains("that name is a plugin, archive or script", stderr);
            (code, stdout, _) = InProcess([.. Args(game)[..4], "--out", Of(game, version)]);
            Assert.True(code == 2, stdout);
            Assert.EndsWith("Mod.esm is the input; version-patch never changes the input.)", ExeTests.ResultLine(stdout));
            // a file that isn't a plugin, given as a version by mistake
            var notes = Path.Combine(game.Dir, "notes.txt");
            File.WriteAllText(notes, "mine");
            var args = Args(game, "--log", notes);
            args[version == "old" ? 0 : 1] = notes;
            (code, stdout, stderr) = InProcess(args);
            Assert.True(code == 2, stdout);
            Assert.Contains("notes.txt: that is the input. Give --log another file", stderr);
            Assert.Equal("mine", File.ReadAllText(notes));
        }
        Assert.Contains("for example --out MyPatch.esm", InProcess([.. Args(game)[..4], "--out", Path.Combine(game.Dir, "patch.txt")]).Stderr);
        Assert.Equal(before, Both());
    }

    /// <summary>A file that fails a proof isn't kept.</summary>
    [Fact]
    public void A_bad_write_leaves_no_file()
    {
        using var game = new Game();
        Version(game, "old", OldOne);
        Version(game, "new", NewOne);
        EditProof.CorruptForTest = d =>
        {
            var bad = d.ToArray();
            var at = bad.AsSpan().IndexOf("M_Sword"u8);
            bad[at] = (byte)'X';
            return bad;
        };
        try
        {
            var (stdout, result) = Ends(game, 1);
            Assert.StartsWith("RESULT: NOT KEPT (the copies proof failed; ", result);
            Assert.DoesNotContain("NOTE: ", stdout);
        }
        finally { EditProof.CorruptForTest = null; }
        Assert.False(File.Exists(New(game)));
    }

    /// <summary>Nobody has loaded such a patch in the game, and whoever makes one is told so (user, 2027-01-01).</summary>
    [Fact]
    public void A_note_says_that_such_a_patch_wasnt_tried_in_the_game()
    {
        using var game = new Game();
        Version(game, "old", OldOne);
        Version(game, "new", NewOne);
        const string note = "a patch that version-patch makes hasn't been tried in the game yet, so try it on a copy of a save first.";
        Assert.Contains("\nNOTE: " + note + "\n", Ends(game, 0).Stdout);
        var notes = JsonNode.Parse(Ends(game, 0, "--json").Stdout)!["notes"]!.AsArray().Select(n => (string)n!).ToList();
        Assert.Equal(2, notes.Count);
        Assert.StartsWith("the patch holds records only. Load it after the old Mod.esm", notes[0]);
        Assert.Equal(note, notes[1]);
    }

    // ---- what the hunt of 2027-01-01 found ----

    static void Three(Builder b, int misc, int sword) { b.Fill(3); Item(b, 0x810, "M_Sword", sword); b.Top<MiscItem>("B_Misc").Value = misc; }

    /// <summary>Only its master list makes the game load the patch after another plugin. An override links to nothing of the old version, or of the new master
    /// that it has to win over.</summary>
    [Fact]
    public void The_patch_loads_after_the_old_version_and_after_a_new_master()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc").Value = 50; });
        Version(game, "old", b => Three(b, 6, 3));
        string Masters(int misc, int sword, params string[] more)
        {
            Version(game, "new", b => Three(b, misc, sword), masters: more);
            Assert.Contains("master Mod.esm: ", Ends(game, 0).Stdout);
            return string.Join(", ", GameData.HeaderMasters(New(game)));
        }
        Assert.Equal("Base.esm, Mod.esm", Masters(9, 3));
        Assert.Equal("Base.esm, Extra.esm, Mod.esm", Masters(6, 9, "Extra.esm"));   // B_Misc again
        Assert.Equal("Base.esm, Extra.esm, Mod.esm", Masters(9, 3, "Extra.esm"));
    }

    /// <summary>When the masters changed, one stored number can name two records, and a record whose bytes are the same can be another one. What `diff` can't
    /// compare then it gives as unchanged, with a note.</summary>
    [Fact]
    public void What_diff_couldnt_compare_refuses_the_run()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        // 01000800 is Extra.esm's in the old version and the plugin's own in the new one. Mutagen stops at M_Shield
        void Both(int axe, params string[] masters) => Version(game, axe == 1 ? "old" : "new", b => { OldOne(b); Item(b, 0x821, "M_Axe", axe); }, masters: masters, bytes:
            [("M_Sword", "KWDA", _ => Id(0x01000800)), ("M_Shield", "BFCB", _ => [0])]);
        Both(1, "Extra.esm");
        Both(2);
        Refused(game, "the two versions of Mod.esm can't be compared: the old version: Mutagen stopped reading Mod.esm");
        File.Copy(Of(game, "new"), New(game));   // the proof says it too, whatever the patch is
        Assert.StartsWith("the two versions can't be compared: the old version: Mutagen stopped reading Mod.esm", Prove(game, New(game)).Reason);
        File.Delete(New(game));

        // the number in the OBTS field may be a link, and nobody can tell
        void Box(int axe, params string[] masters) => Version(game, axe == 1 ? "old" : "new", b => { OldOne(b); b.Mod.Containers.AddNew("M_Box"); Item(b, 0x821, "M_Axe", axe); }, masters: masters, bytes:
            [("M_Box", "OBTS", _ => [1, .. Id(0x01000801), 7, 7])]);
        Box(1);
        Box(2, "Extra.esm");
        Refused(game, "the two versions of Mod.esm can't be compared: 1 record holds a number that may be a link and names another record in the other version");

        // a patch that Mutagen can't read
        Version(game, "old", OldOne);
        Version(game, "new", NewOne);
        Ends(game, 0);
        var raw = RawPlugin.Read(New(game));
        var axe = raw.Records().Single(r => PatchLinksTests.Edid(r) == "M_Axe");
        raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [axe.FormId] = axe.WithSubrecords([.. axe.Subrecords(), ("BFCB", new byte[] { 0 })]) });
        raw.Write(New(game));
        Assert.StartsWith("the patch can't be compared with the new version: the new version: Mutagen stopped reading New.esm", Prove(game, New(game)).Reason);
    }

    static void Quest(Builder b, bool partial, params ushort[] stages) => Quest(b, partial, partial ? null : "Name", [.. stages.Select(s => (s, Array.Empty<string>()))]);
    static void Quest(Builder b, bool partial, string? name, (ushort Stage, string[] Entries)[] stages, params ushort[] objectives)
    {
        var q = new Quest(new FormKey(b.Mod.ModKey, 0x801), StarfieldRelease.Starfield) { EditorID = "M_Quest" };
        if (name != null) q.Name = name;
        if (partial) q.MajorRecordFlagsRaw |= (int)Conflict.FieldCompare.PartialFormFlag;
        foreach (var (s, entries) in stages) q.Stages.Add(new QuestStage { Index = s, LogEntries = [.. entries.Select(e => new QuestLogEntry { Entry = e })] });
        foreach (var o in objectives) q.Objectives.Add(new QuestObjective { Index = o, DisplayText = $"Do {o}" });
        b.Mod.Quests.Add(q);
    }

    static void List(Builder b, bool partial, params uint[] items)
    {
        b.Fill(4);
        var l = new FormList(new FormKey(b.Mod.ModKey, 0x840), StarfieldRelease.Starfield) { EditorID = "M_List" };
        if (partial) l.MajorRecordFlagsRaw |= (int)Conflict.FieldCompare.PartialFormFlag;
        foreach (var i in items) l.Items.Add(new FormLink<IStarfieldMajorRecordGetter>(new FormKey(i < 0x20 ? b.Mod.ModKey : ModKey.FromFileName("Extra.esm"), 0x800 + (i & 0xF))));
        b.Mod.FormLists.Add(l);
    }

    /// <summary>A partial form that holds a list, a stage or an objective with less in it: nothing shows that the game takes out what is missing, so it is named.
    /// One value for another isn't a limit.</summary>
    [Fact]
    public void An_entry_that_a_partial_form_drops_is_named()
    {
        using var game = new Game();
        string? Partly(Action<Builder> old, Action<Builder> now, string[]? masters = null, bool next = false)
        {
            Version(game, "old", old);
            Version(game, "new", now, masters: masters);
            foreach (var version in next ? new[] { "old", "new" } : [])   // the number of the next alias, as the Creation Kit writes it after the objectives
            {
                var raw = RawPlugin.Read(Of(game, version));
                var quest = raw.Records().Single(r => PatchLinksTests.Edid(r) == "M_Quest");
                raw.Splice(new Dictionary<uint, BuildKit.RawRecord> { [quest.FormId] = quest.WithSubrecords([.. quest.Subrecords(), ("ANAM", Id(5))]) });
                raw.Write(Of(game, version));
            }
            File.Delete(New(game));
            var (code, stdout, stderr) = InProcess(Args(game));
            var line = stdout.Split('\n').SingleOrDefault(l => l.StartsWith("PARTLY: "))?.TrimEnd('\r');
            Assert.True(code == (line == null ? 0 : 2) && File.Exists(New(game)), stdout + stderr);
            return line;
        }
        const string may = "the game may keep these of the old version, which the new one doesn't have: ";
        Assert.EndsWith(may + "1 entry of LNAM", Partly(b => List(b, false, 0x10, 0x11), b => List(b, true, 0x10)));
        Assert.EndsWith(may + "1 entry of LNAM", Partly(b => List(b, false, 0x10, 0x11), b => List(b, true, 0x10, 0x12)));
        Assert.Null(Partly(b => List(b, false, 0x10, 0x11), b => List(b, true, 0x10, 0x11, 0x12)));
        // the same records under other numbers
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(4));
        Assert.Null(Partly(b => List(b, false, 0x10, 0x11), b => List(b, true, 0x10, 0x11, 0x12), ["Extra.esm"]));
        // and another record under the same number
        Assert.EndsWith(may + "1 entry of LNAM", Partly(b => List(b, false, 0x10, 0x11), b => List(b, true, 0x10, 0x21), ["Extra.esm"]));

        (ushort, string[])[] both = [(10, ["One"]), (20, ["Two"])];
        Assert.EndsWith(may + "CNAM in stage 10", Partly(b => Quest(b, false, "Name", both), b => Quest(b, true, "Name", [(10, []), (20, ["Two"])])));
        Assert.EndsWith(may + "1 entry of CNAM in stage 10", Partly(b => Quest(b, false, "Name", [(10, ["One", "Two"])]), b => Quest(b, true, "Name", [(10, ["One"])])));
        Assert.Null(Partly(b => Quest(b, false, "Name", both, 10), b => Quest(b, true, "Other", [(10, ["Else"]), (20, ["Two"]), (30, [])], 10, 20), next: true));
        // a field with a link among other bytes, under another master list
        static void Conditions(Builder b, bool partial, params uint[] items)
        {
            foreach (var i in new uint[] { 0x810, 0x811, 0x812 }) Item(b, i, $"M_Item{i:X}");
            Quest(b, partial, "Name", []);
            foreach (var i in items)
            {
                var data = new GetIsIDConditionData();
                data.FirstParameter.Link.SetTo(new FormKey(b.Mod.ModKey, i));
                b.Mod.Quests.Single().DialogConditions.Add(new ConditionFloat { Data = data, ComparisonValue = 1 });
            }
        }
        Assert.Null(Partly(b => Conditions(b, false, 0x810, 0x811), b => Conditions(b, true, 0x810, 0x811, 0x812), ["Extra.esm"]));
        Assert.EndsWith(may + "1 entry of CTDA", Partly(b => Conditions(b, false, 0x810, 0x811), b => Conditions(b, true, 0x811), ["Extra.esm"]));
        // what stands after the last alias isn't a part of it
        static void Aliases(Builder b, bool partial, params uint[] ids)
        {
            Quest(b, partial, "Name", []);
            var q = b.Mod.Quests.Single();
            foreach (var id in ids) (q.Aliases ??= []).Add(new QuestReferenceAlias { ID = id, Name = $"A{id}" });
            q.Keywords = [Keyword("000801:Base.esm")];
        }
        Assert.Null(Partly(b => Aliases(b, false, 1), b => Aliases(b, true, 1, 2)));
        Assert.EndsWith("so these fields of the old version stay: alias 1", Partly(b => Aliases(b, false, 1, 2), b => Aliases(b, true, 2)));
    }

    /// <summary>A number that names the patch itself is no record's, whatever it was meant to be.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, 0x02000000u)]
    [InlineData(PluginStyle.Light, 0x01000000u)]
    public void The_proof_finds_a_link_to_the_patch_itself(PluginStyle style, uint patch)
    {
        using var game = new Game();
        void Line(Builder b, uint voice, int axe)
        {
            OldOne(b);
            b.Top<Spell>("B_Spell").Name = $"Spell {axe}";   // Base.esm is the patch's first master, and the plugin its second
            Item(b, 0x821, "M_Axe", axe, "000801:Mod.esm");
            var quest = b.Mod.Quests.AddNew("M_Quest");
            var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink<IQuestGetter>() };
            topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = "M_Line", Responses = { new DialogResponse { ResponseText = axe == 1 ? "Words." : "Others.", WEMFile = voice } } });
            quest.DialogTopics.Add(topic);
        }
        uint own = style == PluginStyle.Light ? 0xFE000000 : 0x01000000;
        Version(game, "old", b => Line(b, own | 0x804, 1), style);
        Version(game, "new", b => Line(b, own | 0x804, 2), style, null, ("M_Sword", "DSDL", o => Id(o | 0x801)));
        Ends(game, 0);
        var good = File.ReadAllBytes(New(game));
        Assert.True(Prove(game, New(game)) is { Passed: true }, Prove(game, New(game)).Reason);
        foreach (var (record, sig, local) in new[] { ("M_Axe", "KWDA", 0x801u), ("M_Sword", "DSDL", 0x801u), ("M_Line", "TRDA", 0x804u) })
        {
            File.WriteAllBytes(New(game), good);
            var raw = RawPlugin.Read(New(game));
            Change(raw, record, sig, d =>
            {
                var at = d.AsSpan().IndexOf(Id(own | local));
                Id(patch | local).CopyTo(d, at);
            });
            raw.Write(New(game));
            var proof = Prove(game, New(game));
            Assert.False(proof.Passed, record);
            Assert.Contains($" {record} [", proof.Reason);
            Assert.Contains("isn't the new version's in the patch", proof.Reason);
        }
    }

    /// <summary>The proof asks the two versions again what the report has to name, which records come again, and which plugins the patch loads after.</summary>
    [Fact]
    public void The_proof_asks_for_partial_forms_records_again_and_masters()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => { b.Fill(1); b.Top<MiscItem>("B_Misc").Value = 50; });
        void Fails(string reason)
        {
            var proof = Prove(game, New(game));
            Assert.False(proof.Passed, reason);
            Assert.Contains(reason, proof.Reason);
        }
        Version(game, "old", b => Quest(b, false, 10, 20));
        Version(game, "new", b => Quest(b, true, 20, 30));
        Ends(game, 2);
        Fails("QUST M_Quest [000801:Mod.esm] is a partial form, and the report doesn't name what the old version keeps");

        // the patch is made before both versions have an override that the new master changes too
        Version(game, "old", b => b.Fill(3));
        Version(game, "new", b => { b.Fill(3); Item(b, 0x821, "M_Axe", 5, "000800:Extra.esm"); }, masters: ["Extra.esm"]);
        Ends(game, 0);
        Version(game, "old", b => { b.Fill(3); b.Top<MiscItem>("B_Misc").Value = 6; });
        Version(game, "new", b => { b.Fill(3); b.Top<MiscItem>("B_Misc").Value = 6; Item(b, 0x821, "M_Axe", 5, "000800:Extra.esm"); }, masters: ["Extra.esm"]);
        Fails("MISC B_Misc [000800:Base.esm] isn't in the patch, and a new master can win over the old version's");

        // `copy` gives a plugin only the masters that its records need
        void Copied(params string[] masters)
        {
            Version(game, "new", b => { b.Fill(3); b.Top<MiscItem>("B_Misc").Value = 9; Item(b, 0x821, "M_Axe", 5, masters); }, masters: masters.Length > 0 ? ["Extra.esm"] : []);
            File.Delete(New(game));
            string[] records = masters.Length > 0 ? ["--record", "B_Misc", "--record", "M_Axe"] : ["--record", "B_Misc"];
            Assert.Equal(0, ExeTests.RunSplit(["copy", Of(game, "new"), "--data", game.Data, "--out", New(game), .. records]).Code);
        }
        Copied();
        Fails("the patch doesn't have Mod.esm as a master, so the game can load it before that plugin");
        Copied("000800:Mod.esm");
        Fails("the patch doesn't have Extra.esm as a master, so the game can load it before that plugin");
    }

    /// <summary>The help says "beside the two versions". The old version itself is never taken for the new one.</summary>
    [Fact]
    public void A_master_beside_the_old_version_is_found()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(2));
        Version(game, "old", OldOne, masters: ["Extra.esm"]);
        Version(game, "new", b => { NewOne(b); Item(b, 0x822, "M_Bow", 1, "000801:Extra.esm"); }, masters: ["Extra.esm"]);
        File.Move(Path.Combine(game.Data, "Extra.esm"), Path.Combine(game.Dir, "old", "Extra.esm"));
        Assert.StartsWith("RESULT: KEPT (5 records: 1 changed, 4 added; ", Ends(game, 0).Result);
    }

    /// <summary>An author can give records other EditorIDs, or letters of another case, and a plugin can be nearly all overrides.</summary>
    [Fact]
    public void A_version_with_renamed_records_is_a_version()
    {
        using var game = new Game();
        void Overrides(Builder b, int misc, string word, uint id = 0x800)
        {
            b.Mod.Keywords.Add(new Keyword(new FormKey(b.Mod.ModKey, id), StarfieldRelease.Starfield) { EditorID = word });
            b.Top<MiscItem>("B_Misc").Value = misc;
            b.Top<Spell>("B_Spell").Name = "Mine";
            b.Top<Hazard>("B_Hazard").Name = "Mine";
        }
        Version(game, "old", b => Overrides(b, 6, "M_Tag"));
        Version(game, "new", b => Overrides(b, 9, "M_Tag_v2"));
        Assert.StartsWith("RESULT: KEPT (2 records: 2 changed; ", Ends(game, 0).Result);
        Version(game, "new", b => Overrides(b, 9, "M_Tag_v2", 0x801));
        Assert.StartsWith("RESULT: INCOMPLETE (2 records: 1 changed, 1 added; ", Ends(game, 2).Result);

        static void Own(Builder b, string a, string c, int value) { Item(b, 0x810, a, value); Item(b, 0x811, c, 4); Item(b, 0x812, c + "2", value + 1); }
        Version(game, "old", b => Own(b, "M_Sword", "M_Shield", 3));
        Version(game, "new", b => Own(b, "m_sword", "m_shield", 9));
        Assert.StartsWith("RESULT: KEPT (3 records: 3 changed; ", Ends(game, 0).Result);
        Version(game, "new", b => Own(b, "X_Sword", "X_Shield", 3));
        Assert.StartsWith("RESULT: KEPT (3 records: 3 changed; ", Ends(game, 0).Result);

        // one record, and its number is another type of record now: the advice has to be the one about the number
        Version(game, "old", b => Item(b, 0x811, "M_Shield"));
        Version(game, "new", b => b.Mod.Globals.Add(new Global(new FormKey(b.Mod.ModKey, 0x811), StarfieldRelease.Starfield) { EditorID = "M_Number", Data = 1 }));
        Refused(game, "the new version uses a number that is another type of record in the old one");
    }

    /// <summary>What copy left out isn't in the patch, so nothing is said about how it is there; and the navmesh map is named also when only a new master can win over it.</summary>
    [Fact]
    public void A_record_is_named_once_and_by_what_the_patch_holds()
    {
        using var game = new Game();
        static void Rooms(Builder b, bool moved)
        {
            Item(b, 0x900, "M_Thing", moved ? 2 : 1);
            var (chair, rest) = (Placed(b, 0x812, "M_Chair"), Placed(b, 0x811, "M_Lamp"));
            Room(b, 0x801, "M_Hall", moved ? [rest] : [rest, chair]);
            Room(b, 0x802, "M_Attic", moved ? [chair] : []);
        }
        Version(game, "old", b => Rooms(b, false));
        Damaged(game, "new", "M_Chair", b => Rooms(b, true));
        var text = Ends(game, 2).Stdout;
        Assert.Contains("LEFT OUT: REFR M_Chair [000812:Mod.esm]: ", text);
        Assert.DoesNotContain("is in another cell", text);

        Version(game, "old", b => { Item(b, 0x900, "M_Thing"); Quest(b, false, 10, 20); });
        Damaged(game, "new", "M_Quest", b => { Item(b, 0x900, "M_Thing", 2); Quest(b, true, 20, 30); });
        var (report, result) = Ends(game, 2);
        Assert.Contains("LEFT OUT: QUST M_Quest [000801:Mod.esm]: ", report);
        Assert.DoesNotContain("PARTLY: ", report);
        Assert.Contains("; the old version keeps 1 thing named above; ", result);

        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(1));
        void Map(Builder b, int value) { Item(b, 0x900, "M_Thing", value); b.Mod.NavigationMeshInfoMaps.Add(new NavigationMeshInfoMap(FormKey.Factory("000F00:Base.esm"), StarfieldRelease.Starfield) { EditorID = "B_Map" }); }
        Version(game, "old", b => Map(b, 1));
        Version(game, "new", b => Map(b, 2), masters: ["Extra.esm"]);
        Assert.Contains("LEFT OUT: NAVI B_Map [000F00:Base.esm]: it is the game's navmesh map", Ends(game, 2).Stdout);
        Version(game, "new", b => Map(b, 2));
        Assert.DoesNotContain("LEFT OUT", Ends(game, 0).Stdout);
    }

    // ---- what code review round 1 found ----

    /// <summary>A box with two fields that nobody can read, one of them in a component that Mutagen doesn't know. Both hold a number
    /// that may be a link to the plugin's own keyword 000801, and one also a number that is past the end of any master list.</summary>
    static (string, string, Func<uint, byte[]>)[] Unread => [("M_Box", "BFCE", _ => []), ("M_Box", "BTST", own => Id(own | 0x801)), ("M_Box", "BFCB", _ => [.. "MadeUp_Component\0"u8]),
        ("M_Box", "OBTS", own => [1, .. Id(own | 0x801), 7, 7, .. Id(0x3F000801)])];

    static void Box(Builder b, string name, params string[] keywords)
    {
        b.Fill(3);
        var box = b.Mod.Containers.AddNew("M_Box");
        box.Name = name;
        box.Keywords = [.. keywords.Select(Keyword)];
    }

    /// <summary>The patch has each master of the new version, also one that its records don't need. Without it the plugin's own numbers would be others, and a
    /// record that holds one in a field nobody can read couldn't be in the patch.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void A_record_keeps_a_number_that_nobody_can_read(PluginStyle style)
    {
        using var game = new Game();
        foreach (var name in new[] { "One.esm", "Two.esm" }) game.Mod(name, style, b => b.Fill(2));
        Version(game, "old", b => Box(b, "Old", "000800:One.esm", "000800:Two.esm"), style, ["One.esm", "Two.esm"], Unread);
        Version(game, "new", b => Box(b, "New", "000800:Two.esm"), style, ["One.esm", "Two.esm"], Unread);
        var (stdout, result) = Ends(game, 0);
        Assert.StartsWith("RESULT: KEPT (1 record: 1 changed; 4 proofs passed; ", result);
        Assert.Equal(["Base.esm", "One.esm", "Two.esm", "Mod.esm"], GameData.HeaderMasters(New(game)));
        Assert.Contains("\nmaster One.esm: the new version has it\n", stdout);
        Assert.Contains("\nmaster Mod.esm: ", stdout);
        static List<string> Unknown(string path) => Record(path, "M_Box").Subrecords().Where(s => s.Sig is "OBTS" or "BTST").Select(s => Convert.ToHexString(s.Data.ToArray())).ToList();
        Assert.Equal(2, Unknown(New(game)).Count);
        Assert.Equal(Unknown(Of(game, "new")), Unknown(New(game)));

        // a number of the patch itself in such a field is none of the plugin's
        var good = File.ReadAllBytes(New(game));
        var box = Record(New(game), "M_Box").FormId;
        foreach (var sig in new[] { "OBTS", "BTST" })
        {
            File.WriteAllBytes(New(game), good);
            var raw = RawPlugin.Read(New(game));
            Change(raw, "M_Box", sig, d => Id((style == PluginStyle.Full ? 0x04000000u : 0x01000000) | 0x801).CopyTo(d, d.AsSpan().IndexOf(Id(box & ~0xFFFu | 0x801))));
            raw.Write(New(game));
            Assert.Equal($"CONT M_Box [000803:Mod.esm] isn't the new version's in the patch: {sig}", Prove(game, New(game)).Reason);
        }
    }

    /// <summary>The same number can name another record under the patch's master list. Here the two masters after Base.esm change places, and the box keeps its bytes:
    /// its number is a record of Two.esm then.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, 0x02000000u, 0x01000000u)]
    [InlineData(PluginStyle.Medium, 0xFD010000u, 0xFD000000u)]
    [InlineData(PluginStyle.Light, 0xFE001000u, 0xFE000000u)]
    public void The_proof_finds_a_number_that_names_another_record_in_the_patch(PluginStyle style, uint own, uint other)
    {
        using var game = new Game();
        game.Mod("Two.esm", style, b => b.Fill(2));
        Version(game, "old", b => Box(b, "Old"), style, ["Two.esm"], Unread);
        Version(game, "new", b => Box(b, "New"), style, ["Two.esm"], Unread);
        Ends(game, 0);
        Assert.True(Prove(game, New(game)) is { Passed: true }, Prove(game, New(game)).Reason);
        var d = File.ReadAllBytes(New(game));
        var box = Record(New(game), "M_Box").FormId;
        Assert.Equal(own, box & ~0xFFFu);
        SwapMasters(d);
        Id(box - own + other).CopyTo(d, d.AsSpan().IndexOf(Id(box)));
        File.WriteAllBytes(New(game), d);
        Assert.Equal(["Base.esm", "Mod.esm", "Two.esm"], GameData.HeaderMasters(New(game)));
        var proof = Prove(game, New(game));
        Assert.False(proof.Passed);
        Assert.StartsWith("the patch can't be compared with the new version: 1 record holds a number that may be a link and names another record in the other version", proof.Reason);
    }

    static void SwapMasters(byte[] d)
    {
        var (two, mod) = (d.AsSpan().IndexOf("Two.esm"u8), d.AsSpan().IndexOf("Mod.esm"u8));
        "Mod.esm"u8.CopyTo(d.AsSpan(two));
        "Two.esm"u8.CopyTo(d.AsSpan(mod));
    }

    /// <summary>The new version's masters can be others than the old one's: one more in the middle, one less, or both. The patch has the new version's, in its order.</summary>
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void The_patch_has_the_masters_of_the_new_version_in_its_order(PluginStyle style)
    {
        using var game = new Game();
        foreach (var name in new[] { "One.esm", "Two.esm", "Six.esm" }) game.Mod(name, style, b => b.Fill(2));
        void Both(Builder b, int sword) { b.Fill(3); Item(b, 0x810, "M_Sword", sword, "000801:Mod.esm"); b.Top<MiscItem>("B_Misc").Value = sword; }
        Version(game, "old", b => Both(b, 3), style, ["One.esm", "Two.esm"]);
        foreach (var masters in new string[][] { ["One.esm", "Six.esm", "Two.esm"], ["Two.esm"], ["Six.esm"], [] })
        {
            Version(game, "new", b => Both(b, 9), style, masters);
            Assert.StartsWith("RESULT: KEPT (2 records: 2 changed; ", Ends(game, 0).Result);
            Assert.Equal(["Base.esm", .. masters, "Mod.esm"], GameData.HeaderMasters(New(game)));
            File.Copy(Of(game, "old"), Path.Combine(game.Data, "Mod.esm"), true);
            Assert.Equal("Mod.esm 000801", Links(game, "M_Sword", "KWDA"));
            File.Delete(Path.Combine(game.Data, "Mod.esm"));
        }

        // the same masters in another order, in a patch whose numbers are all Base.esm's
        void Misc(Builder b, int value) { b.Fill(3); b.Top<MiscItem>("B_Misc").Value = value; }
        Version(game, "old", b => Misc(b, 3), style, ["Two.esm"]);
        Version(game, "new", b => Misc(b, 9), style, ["Two.esm"]);
        Ends(game, 0);
        Assert.True(Prove(game, New(game)) is { Passed: true }, Prove(game, New(game)).Reason);
        var d = File.ReadAllBytes(New(game));
        SwapMasters(d);
        File.WriteAllBytes(New(game), d);
        Assert.Equal("the patch's masters aren't those of the new version in their order, and the old plugin after them", Prove(game, New(game)).Reason);
    }

    /// <summary>Two real versions can share too little too, so the refusal says what was counted and not that they are strangers.</summary>
    [Fact]
    public void Two_versions_that_share_too_little_are_refused_with_what_was_counted()
    {
        using var game = new Game();
        void Old(Builder b) { for (uint i = 0; i < 9; i++) Item(b, 0x810 + i, $"Old{i}", 20 + (int)i); b.Top<MiscItem>("B_Misc").Value = 6; }
        Version(game, "old", Old);
        // 000810 and 000811 have another name and value, 000812 another name only, and B_Misc isn't there
        Version(game, "new", b => { Item(b, 0x810, "New0", 1); Item(b, 0x811, "New1", 2); Item(b, 0x812, "New2", 22); Item(b, 0x830, "New3"); });
        Refused(game, "the two files named Mod.esm share too little for a patch: the first one has 10 records, and the second one has 3 under the same number, 2 with another EditorID and other content.");
        File.Delete(New(game));
        var (_, stdout, stderr) = InProcess(Args(game));
        Assert.DoesNotContain("aren't versions of one plugin", stdout + stderr);
        Assert.Contains("Use the new version itself. If these aren't two versions of one plugin, give two that are, the old one first.", stdout + stderr);
    }

    [Fact]
    public void A_version_that_cant_be_read_whole_is_refused()
    {
        using var game = new Game();
        void Fresh() { Version(game, "old", OldOne); Version(game, "new", NewOne); }
        foreach (var version in new[] { "old", "new" })
        {
            void Spoil(string reason, Func<byte[], byte[]> change)
            {
                Fresh();
                File.WriteAllBytes(Of(game, version), change(File.ReadAllBytes(Of(game, version))));
                Refused(game, reason);
            }
            Spoil("isn't a plugin: it doesn't start with a TES4 header.", _ => [.. "These are only words, and no plugin at all."u8]);
            Spoil("can't be read to the end (", d => d[..^30]);

            Fresh();
            File.Move(Of(game, version), Path.Combine(game.Data, "Mod.esm"));
            game.Restore("Mod.esm", 0x01000802, 0x05000802);
            File.Move(Path.Combine(game.Data, "Mod.esm"), Of(game, version));
            Refused(game, "holds a record whose number is past the end of its master list, so its records can't be compared safely.");

            // the flag says that the record is compressed, and its bytes aren't
            Spoil("holds a compressed record that can't be unpacked, so its records can't be compared safely.", d =>
            {
                var at = d.AsSpan().IndexOf("M_Sword"u8) - 6 - 24;
                Assert.Equal("MISC"u8, d.AsSpan(at, 4));
                d[at + 10] |= 0x04;
                return d;
            });
        }
    }

    [Fact]
    public void A_master_that_isnt_found_refuses_the_run()
    {
        using var game = new Game();
        game.Mod("Extra.esm", PluginStyle.Full, b => b.Fill(1));
        Version(game, "old", OldOne);
        Version(game, "new", NewOne, masters: ["Extra.esm"]);
        File.Delete(Path.Combine(game.Data, "Extra.esm"));
        Refused(game, "Mod.esm's master Extra.esm isn't found.");
    }
}
