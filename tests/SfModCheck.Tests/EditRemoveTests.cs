// `edit --remove` (0.37.0): takes new records and overrides out of a plugin, refuses while a record that stays links to one that
// would be lost, and keeps the header and the topics' lists of lines right. Made-up plugins only (CopyCommandTests.World and Made).
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;
using Builder = SfModCheck.Tests.PatchLinksTests.Builder;
using Game = SfModCheck.Tests.PatchLinksTests.Game;

namespace SfModCheck.Tests;

public class EditRemoveTests
{
    static string Input(Game game) => Path.Combine(game.Data, "Mod.esm");
    static string New(Game game) => CopyCommandTests.New(game);

    static (int Code, string Stdout, string Stderr) Edit(Game game, params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = EditCommand.Run([Input(game), "--out", New(game), "--data", game.Data, "--quiet", .. args], "9.9.9", "byline", o, e);
        return (code, o.ToString(), e.ToString());
    }

    static (int Code, string Stdout, string Stderr) Remove(Game game, string records, params string[] args) =>
        Edit(game, [.. records.Split(' ').SelectMany(r => new[] { "--remove", r }), .. args]);

    static Dictionary<string, BuildKit.RawRecord> Named(string path) => CopyCommandTests.Records(path).ToDictionary(PatchLinksTests.Edid);
    static uint[] Numbers(byte[] data) => Enumerable.Range(0, data.Length / 4).Select(i => BitConverter.ToUInt32(data, i * 4)).ToArray();
    static byte[]? Field(BuildKit.RawRecord r, string sig) => r.Subrecords().Where(s => s.Sig == sig).Select(s => s.Data).SingleOrDefault();
    static uint Hedr(string path, int at) => BitConverter.ToUInt32(RawPlugin.Read(path).Header.Subrecords().Single(s => s.Sig == "HEDR").Data, at);

    /// <summary>The new file lacks exactly these records, and every other one is byte for byte the input's (but for those named in changed).</summary>
    static void Gone(Game game, string records, params string[] changed)
    {
        var (before, after) = (Named(Input(game)), Named(New(game)));
        Assert.Equal(records.Split(' ').Order(StringComparer.Ordinal), before.Keys.Except(after.Keys).Order(StringComparer.Ordinal));
        Assert.Empty(after.Keys.Except(before.Keys));
        Assert.Equal(changed.Order(StringComparer.Ordinal), after.Where(r => !r.Value.Bytes.AsSpan().SequenceEqual(before[r.Key].Bytes)).Select(r => r.Key).Order(StringComparer.Ordinal));
        Assert.Equal((uint)RawPlugin.Read(New(game)).ItemCount(), Hedr(New(game), 4));
        Assert.Equal(Hedr(Input(game), 8), Hedr(New(game), 8));   // the next free ID stays
    }

    static Game Mod(Action<Builder> build, params (string, string, Func<uint, byte[]>)[] bytes)
    {
        var game = new Game();
        game.Mod("Mod.esm", PluginStyle.Full, b => { b.Fill(4); build(b); }, null, bytes);
        return game;
    }

    [Theory]
    [InlineData("B_Spell", false)]                 // an override: the master's record stays
    [InlineData("M_Box", true)]                    // a new record
    [InlineData("Mod_K0 Mod_K3 B_Spell", true)]
    public void The_named_records_go_and_nothing_else_changes(string records, bool lost)
    {
        using var game = CopyCommandTests.Made();
        var before = File.ReadAllBytes(Input(game));
        var (code, stdout, stderr) = Remove(game, records);
        Assert.True(code == 0, stdout + stderr);
        Gone(game, records);
        var n = records.Split(' ').Length;
        Assert.Contains($"RESULT: KEPT (3 proofs passed; New.esm; {n} record{(n == 1 ? "" : "s")} removed; {(lost ? "1 warning about the removed records; " : "")}", stdout);
        Assert.Equal(lost, stdout.Contains("WARNING: "));
        Assert.Equal(records.Contains("B_Spell"), System.Text.RegularExpressions.Regex.IsMatch(stdout, @"(?m)^SPEL B_Spell \[\w{6}:Base\.esm\] removed \(an override; the master's record stays\)\r?$"));
        Assert.Contains($"{n} record{(n == 1 ? "" : "s")} removed, 0 changed records, ", stdout);
        Assert.Equal(before, File.ReadAllBytes(Input(game)));
    }

    /// <summary>Links Mutagen lists and those it doesn't: in bytes, in a field nobody can place, inside a script's struct, in a perk's text and
    /// by EditorID. With the record that links gone too, there is nothing to refuse.</summary>
    [Theory]
    [InlineData("KWDA", "Mod_K0", "MISC M_Sword [", "] links to KYWD Mod_K0 [", "] (KWDA)")]
    [InlineData("DSDL", "Mod_K1", "MISC M_Sword [", "] links to KYWD Mod_K1 [", "] (DSDL)")]
    [InlineData("OBTS", "Mod_K1", "CONT M_Box [", "] seems to link to KYWD Mod_K1 [", "] (OBTS)")]
    [InlineData("VMAD", "Mod_K2", "QUST M_Scripted [", "] links to KYWD Mod_K2 [", "] (VMAD)")]
    [InlineData("ATAV", "Mod_K3", "PERK M_Perk [", "] names KYWD Mod_K3 [", "] in an activity's Stream text (ATAV)")]
    [InlineData("VNAM", "M_Colors", "AVMD M_User [", "] links to AVMD M_Colors [", "] by its EditorID (VNAM)")]
    public void A_record_that_something_links_to_is_refused(string kind, string record, params string[] shown)
    {
        using var game = Mod(b =>
        {
            uint own = b.Mod.Keywords.First(k => k.EditorID == "Mod_K3").FormKey.ID;
            if (kind is "KWDA" or "DSDL") b.Mod.MiscItems.AddNew("M_Sword").Keywords = [CopyCommandTests.Keyword("000801:Base.esm"), .. kind == "KWDA" ? [CopyCommandTests.Keyword("000800:Mod.esm")] : Array.Empty<FormLink<IKeywordGetter>>()];
            if (kind == "OBTS") b.Mod.Containers.AddNew("M_Box");
            if (kind == "VMAD") b.Mod.Quests.AddNew("M_Scripted").VirtualMachineAdapter = new QuestAdapter
            {
                Scripts = { new ScriptEntry { Name = "Test:Holder", Properties = { new ScriptStructProperty { Name = "One", Members = { new ScriptEntry { Properties =
                    { new ScriptObjectProperty { Name = "Target", Object = new FormLink<IStarfieldMajorRecordGetter>(FormKey.Factory("000802:Mod.esm")) } } } } } } } },
            };
            if (kind == "ATAV") b.Mod.Perks.AddNew("M_Perk").Ranks.Add(new PerkRank { Activities = new ExtendedList<Activity> { new Activity { ATAN = "Actor Value", Configuration = $"{{\"Stream\":[\"{0x01000000 | own}\"]}}" } } });
            if (kind != "VNAM") return;
            b.Mod.ActorValueModulations.AddNew("M_Colors");
            b.Mod.ActorValueModulations.AddNew("M_User").Entries = [new ActorValueModulationEntry { Name = "Main", Value = "m_colors" }];
        }, kind == "DSDL" ? [("M_Sword", "DSDL", own => CopyCommandTests.Id(own | 0x801))] : kind == "OBTS" ? [("M_Box", "OBTS", own => [1, .. CopyCommandTests.Id(own | 0x801), 7, 7])] : []);

        var (code, stdout, stderr) = Remove(game, record);
        Assert.True(code == 2, stdout + stderr);
        Assert.StartsWith("RESULT: REFUSED (1 record that stays links to what would be removed: ", stdout);
        int from = 0;
        foreach (var part in shown) { from = stdout.IndexOf(part, from, StringComparison.Ordinal); Assert.True(from >= 0, stdout); }
        Assert.Contains("another --remove in the same run", stderr);
        Assert.False(File.Exists(New(game)));

        var user = shown[0].Split(' ')[1];
        (code, stdout, stderr) = Remove(game, $"{record} {user}");
        Assert.True(code == 0, stdout + stderr);
        Gone(game, $"{record} {user}");
    }

    /// <summary>A link to a changed record finds the master's once the change is gone, but not when no master has the record.</summary>
    [Fact]
    public void Links_to_an_override_count_only_when_its_master_lacks_the_record()
    {
        using var game = Mod(b =>
        {
            b.Top<Keyword>("B_Keyword").Notes = "changed";
            b.Mod.Keywords.Add(new Keyword(FormKey.Factory("0ABCDE:Base.esm"), StarfieldRelease.Starfield) { EditorID = "M_Injected" });
            b.Mod.MiscItems.AddNew("M_Sword").Keywords = [CopyCommandTests.Keyword("000801:Base.esm"), CopyCommandTests.Keyword("0ABCDE:Base.esm")];
        });
        var (code, stdout, stderr) = Remove(game, "M_Injected");
        Assert.True(code == 2, stdout + stderr);
        Assert.Contains("MISC M_Sword [", stdout);
        (code, stdout, stderr) = Remove(game, "B_Keyword");
        Assert.True(code == 0, stdout + stderr);
        Gone(game, "B_Keyword");
        Assert.DoesNotContain("WARNING", stdout);
    }

    /// <summary>A number in bytes nobody reads gives a warning, and one Mutagen reads as data gives none.</summary>
    [Fact]
    public void A_number_in_bytes_nobody_reads_is_warned_about()
    {
        using var game = Mod(b =>
        {
            b.Mod.MiscItems.AddNew("M_Sword").Value = 0x01000801;
            b.Mod.MiscItems.AddNew("M_Shield").Value = 0x01000802;
        }, ("M_Sword", "REFL", own => [.. Game.Refl(8, 0), .. CopyCommandTests.Id(own | 0x801)]));
        var (code, stdout, stderr) = Remove(game, "Mod_K2");
        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain(UnreadPlace.Why, stdout);
        File.Delete(New(game));
        (code, stdout, stderr) = Remove(game, "Mod_K1");
        Assert.True(code == 0, stdout + stderr);
        var line = Assert.Single(stdout.Split('\n'), l => l.Contains(UnreadPlace.Why));
        Assert.Matches(@"^WARNING: MISC M_Sword \[\w{6}:Mod\.esm\]: .* \(REFL at byte \d+: KYWD Mod_K1 \[000801:Mod\.esm\]\)\r?$", line);
        Assert.Contains("2 warnings about the removed records; ", stdout);
    }

    /// <summary>A number that only ends like the removed record's ID is no record of the plugin.</summary>
    [Theory]
    [InlineData(PluginStyle.Full, 0x3F000801u)]    // an index past the master list
    [InlineData(PluginStyle.Light, 0x6C40E801u)]
    [InlineData(PluginStyle.Light, 0x0100E801u)]   // the plugin's index, but an ID no light plugin has
    [InlineData(PluginStyle.Medium, 0x01120801u)]
    public void A_number_that_only_ends_like_the_id_is_no_warning(PluginStyle style, uint number)
    {
        using var game = new Game();
        game.Mod("Mod.esm", style, b => { b.Fill(4); b.Mod.MiscItems.AddNew("M_Sword"); }, null, ("M_Sword", "REFL", _ => [.. Game.Refl(8, 0), .. CopyCommandTests.Id(number)]));
        var (code, stdout, stderr) = Remove(game, "Mod_K1");
        Assert.True(code == 0, stdout + stderr);
        Assert.DoesNotContain(UnreadPlace.Why, stdout);
    }

    [Theory]
    [InlineData("M_Cell", "2 records belong to it (2 REFR)", "M_Cell M_Ref M_Stays")]
    [InlineData("M_World", "2 records belong to it (1 CELL, 1 REFR)", "M_FarRef M_Outside M_World")]
    [InlineData("M_Quest", "5 records belong to it (1 DIAL, 2 INFO, 1 DLBR, 1 SCEN)", "M_Branch M_Line M_Line2 M_Quest M_Scene M_Topic")]
    [InlineData("M_Topic", "2 records belong to it (2 INFO)", "M_Line M_Line2 M_Topic")]
    [InlineData("B_World", "2 records belong to it (1 CELL, 1 REFR)", "B_FarRef B_Outside B_World")]
    public void What_belongs_to_a_record_goes_only_with_children(string record, string why, string all)
    {
        using var game = CopyCommandTests.World();
        var (code, stdout, stderr) = Remove(game, record);
        Assert.True(code == 2, stdout + stderr);
        foreach (var part in why[(why.IndexOf('(') + 1)..^1].Split(", ").Append(why[..why.IndexOf('(')])) Assert.Contains(part, stdout);
        Assert.Contains("Add --with-children", stderr);
        (code, stdout, stderr) = Remove(game, record, "--with-children");
        Assert.True(code == 0, stdout + stderr);
        Gone(game, all);
        Assert.Equal(RawPlugin.Read(Input(game)).Groups.Select(g => g.LabelText).Except(all switch { _ when record == "M_Quest" => ["QUST"], _ => Array.Empty<string>() }),
            RawPlugin.Read(New(game)).Groups.Select(g => g.LabelText));   // a group with nothing left in it goes
    }

    /// <summary>ONAM loses the entries of the removed changes, and INCC counts the interior cells that stay.</summary>
    [Theory]
    [InlineData("B_Ref", "B_FarRef B_Navm", 2u)]
    [InlineData("B_Ref B_FarRef B_Navm", "", 2u)]
    [InlineData("B_Cell B_Ref B_Navm", "B_FarRef", 1u)]
    [InlineData("Mod_K0", "B_FarRef B_Navm B_Ref", 2u)]
    public void The_header_stays_right(string records, string onam, uint interiors)
    {
        using var game = CopyCommandTests.World();
        // the plugin as the Creation Kit writes it: ONAM names the changed objects, INCC counts the interior cells
        var raw = RawPlugin.Read(Input(game));
        var names = Named(Input(game));
        var bytes = File.ReadAllBytes(Input(game));
        var fields = Subrecords.Parse(bytes.AsSpan(24, BitConverter.ToInt32(bytes, 4)), out _);
        fields.RemoveAll(f => f.Type is "ONAM" or "INCC");
        Clean.AddToOnam(fields, [.. new[] { "B_FarRef", "B_Navm", "B_Ref" }.Select(n => names[n].FormId)]);
        fields.Add(("INCC", BitConverter.GetBytes(2u)));
        File.WriteAllBytes(Input(game), [.. Clean.PackHeader(bytes[..24], fields), .. bytes.AsSpan(24 + BitConverter.ToInt32(bytes, 4))]);

        var (code, stdout, stderr) = Remove(game, records);
        Assert.True(code == 0, stdout + stderr);
        Gone(game, records);
        var header = RawPlugin.Read(New(game)).Header.Subrecords();
        Assert.Equal(onam == "" ? 0 : 1, header.Count(f => f.Sig == "ONAM"));
        Assert.Equal(onam, string.Join(" ", header.Where(f => f.Sig == "ONAM").SelectMany(f => Numbers(f.Data)).Select(id => names.Single(n => n.Value.FormId == id).Key).Order()));
        Assert.Equal(interiors, BitConverter.ToUInt32(header.Single(f => f.Sig == "INCC").Data));
    }

    /// <summary>The header's lists of scenes and topics (TNAM) name only records the plugin holds.</summary>
    [Fact]
    public void A_removed_scene_leaves_the_headers_list()
    {
        using var game = CopyCommandTests.World();
        var names = Named(Input(game));
        EditFormIdsTests.Tnam(Input(game), names["M_Scene"].FormId, names["M_Topic"].FormId);
        static uint[]? Tnam(string path) => RawPlugin.Read(path).Header.Subrecords().Where(f => f.Sig == "TNAM").Select(f => Numbers(f.Data)).SingleOrDefault();
        var (code, stdout, stderr) = Remove(game, "M_Scene");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal([0x88u, names["M_Topic"].FormId], Tnam(New(game)));

        // the last entry takes the list with it
        File.Delete(New(game));
        (code, stdout, stderr) = Remove(game, "M_Scene M_Topic", "--with-children");
        Assert.True(code == 0, stdout + stderr);
        Assert.Null(Tnam(New(game)));

        // and the proof sees one that stays
        File.Delete(New(game));
        EditProof.CorruptForTest = made => { CopyCommandTests.Id(names["M_Scene"].FormId).CopyTo(made, made.AsSpan().IndexOf("TNAM"u8) + 6 + 4); return made; };
        try { (code, stdout, stderr) = Remove(game, "M_Scene"); }
        finally { EditProof.CorruptForTest = null; }
        Assert.True(code == 1 && stdout.Contains("the header's TNAM names other records in the new file"), stdout + stderr);
    }

    internal static void ListLines(DialogTopic topic) => topic.TopicInfoList = topic.Responses.Select(l => (IFormLinkGetter<IDialogResponsesGetter>)l.ToLink<IDialogResponsesGetter>()).ToExtendedList();

    /// <summary>A topic lists its lines, and that is no link that stops a line from going.</summary>
    [Fact]
    public void A_removed_line_leaves_its_topics_list()
    {
        using var game = Mod(b =>
        {
            var quest = b.Mod.Quests.AddNew("M_Quest");
            var topic = new DialogTopic(b.Mod) { EditorID = "M_Topic", Quest = quest.ToLink<IQuestGetter>() };
            foreach (var line in new[] { "M_Line", "M_Line2", "M_Line3" }) topic.Responses.Add(new DialogResponses(b.Mod) { EditorID = line });
            ListLines(topic);
            quest.DialogTopics.Add(topic);
        });
        var before = Named(Input(game));
        Assert.Equal(3u, BitConverter.ToUInt32(Field(before["M_Topic"], "TIFC")!));

        var (code, stdout, stderr) = Remove(game, "M_Line2");
        Assert.True(code == 0, stdout + stderr);
        Gone(game, "M_Line2", "M_Topic");
        var topic = Named(New(game))["M_Topic"];
        Assert.Equal([before["M_Line"].FormId, before["M_Line3"].FormId], Numbers(Field(topic, "TIFL")!));
        Assert.Equal(2u, BitConverter.ToUInt32(Field(topic, "TIFC")!));
        Assert.Contains("edit remove: removed lines taken out of the list of lines (TIFL) of 1 topic", stdout);

        // the last lines go, and the topic gets a new name in the same run
        File.Delete(New(game));
        (code, stdout, stderr) = Remove(game, "M_Line M_Line2 M_Line3", "--rename-editorids", "M_Topic=M_Empty");
        Assert.True(code == 0, stdout + stderr);
        topic = Named(New(game))["M_Empty"];
        Assert.Equal(before["M_Topic"].Subrecords().Select(s => s.Sig), topic.Subrecords().Select(s => s.Sig));
        Assert.Empty(Field(topic, "TIFL")!);
        Assert.Equal(0u, BitConverter.ToUInt32(Field(topic, "TIFC")!));
    }

    [Fact]
    public void The_navmesh_map_goes_only_with_the_navmeshes()
    {
        using var game = Mod(b =>
        {
            b.Navm();
            b.Mod.NavigationMeshInfoMaps.AddNew("M_Navi").NavMeshVersion = 15;
        });
        var (code, stdout, stderr) = Remove(game, "M_Navi");
        Assert.True(code == 2 && stdout.Contains("navmesh map (NAVI) can't go while its navmeshes stay"), stdout + stderr);
        (code, stdout, stderr) = Remove(game, "M_Navi B_Navm");
        Assert.True(code == 0, stdout + stderr);
        Gone(game, "M_Navi B_Navm");
    }

    /// <summary>The other edits see only the records that stay: a name that is free again, and an ID that kept the plugin from being light.</summary>
    [Fact]
    public void Removing_goes_with_the_other_edits()
    {
        using var game = Mod(b => b.Mod.Globals.Add(new Global(FormKey.Factory("012345:Mod.esm"), StarfieldRelease.Starfield) { EditorID = "Mod_Far" }));
        var (code, stdout, stderr) = Edit(game, "--set-light");
        Assert.True(code == 2 && stdout.Contains("outside 000800 to 000FFF"), stdout + stderr);
        (code, stdout, stderr) = Remove(game, "Mod_Far Mod_K1", "--set-light", "--rename-editorids", "Mod_K0=Mod_K1");
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["Mod_K1", "Mod_K2", "Mod_K3"], Named(New(game)).Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Style.Light, RawHeader.Read(New(game))!.Style);
        (code, stdout, stderr) = Remove(game, "Mod_K1", "--drop-master", "Base.esm");
        Assert.True(code == 2 && stderr.Contains("don't go in one run"), stdout + stderr);
        (code, stdout, stderr) = Edit(game, "--with-children", "--set-light");
        Assert.True(code == 2 && stderr.Contains("--with-children belongs to --remove"), stdout + stderr);
    }

    [Theory]
    [InlineData("M_Nothing", "Mod.esm holds no EditorID M_Nothing")]
    [InlineData("M_Twin", "Mod.esm holds 2 records for EditorID M_Twin")]
    [InlineData("eid:", "--remove eid: names no EditorID")]
    public void A_name_that_means_no_single_record_is_refused(string record, string why)
    {
        using var game = Mod(b => { b.Mod.Globals.AddNew("M_Twin"); b.Mod.MiscItems.AddNew("M_Twin"); });
        var (code, stdout, stderr) = Remove(game, record);
        Assert.True(code == 2 && stdout.Contains(why), stdout + stderr);
    }

    /// <summary>Another record that went, a header that wasn't kept right, or a list of lines that is wrong fails the diff proof.</summary>
    [Theory]
    [InlineData("record", "a record is gone from the new file that no edit removes: KYWD Mod_K3 [")]
    [InlineData("count", "the header's HEDR record count is ")]
    [InlineData("incc", "the header's INCC doesn't count the 1 interior cells the new file holds")]
    [InlineData("lines", "its TIFL doesn't hold the lines that stay")]
    public void The_diff_proof_catches_any_other_change(string what, string why)
    {
        using var game = CopyCommandTests.World();
        var bytes = File.ReadAllBytes(Input(game));
        var names = Named(Input(game));
        var fields = Subrecords.Parse(bytes.AsSpan(24, BitConverter.ToInt32(bytes, 4)), out _);
        fields.RemoveAll(f => f.Type == "INCC");
        fields.Add(("INCC", BitConverter.GetBytes(2u)));
        bytes = [.. Clean.PackHeader(bytes[..24], fields), .. bytes.AsSpan(24 + BitConverter.ToInt32(bytes, 4))];
        static byte[] Head(byte[] b) => b[..(24 + BitConverter.ToInt32(b, 4))];
        byte[] list = [.. CopyCommandTests.Id(names["M_Line"].FormId), .. CopyCommandTests.Id(names["M_Line2"].FormId)];
        bytes = PluginEdit.Rewrite(bytes, Head(bytes), (r, stored) => r.FormId == names["M_Topic"].FormId
            ? new(r.FormId, b => PluginEdit.PackFields([.. Subrecords.Parse(b, out _).Where(f => f.Type is not ("TIFC" or "TIFL")), ("TIFC", CopyCommandTests.Id(2)), ("TIFL", list)])) : null);
        File.WriteAllBytes(Input(game), bytes);

        EditProof.CorruptForTest = made =>
        {
            if (what == "record")
            {
                made = PluginEdit.Rewrite(made, Head(made), (r, _) => r.FormId == names["Mod_K3"].FormId ? PluginEdit.RecordChange.Dropped(r.FormId) : null);
                RecordRemoval.SetCount(made);
            }
            if (what == "count") made[24 + 6 + 4]++;
            if (what == "incc") made[made.AsSpan().IndexOf("INCC"u8) + 6]++;
            if (what == "lines") BinaryPrimitives.WriteUInt32LittleEndian(made.AsSpan(made.AsSpan().IndexOf("TIFL"u8) + 6), names["M_Line2"].FormId);
            return made;
        };
        try
        {
            var (code, stdout, stderr) = Remove(game, "B_Cell B_Ref B_Navm M_Line2");
            Assert.True(code == 1, stdout + stderr);
            Assert.Contains("proof diff: FAILED: ", stdout);
            Assert.Contains(why, stdout);
        }
        finally { EditProof.CorruptForTest = null; }
        Assert.False(File.Exists(New(game)));
        var good = Remove(game, "B_Cell B_Ref B_Navm M_Line2");
        Assert.True(good.Code == 0, good.Stdout + good.Stderr);
    }

    /// <summary>Up to 20 removed records are named one by one; more are counted by type, and --json has each.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(21)]
    public void Many_removed_records_are_counted_by_type(int globals)
    {
        using var game = Mod(b => { b.Top<Spell>("B_Spell").Name = "Changed"; for (int i = 0; i < globals - 1; i++) b.Mod.Globals.AddNew($"M_{i:D2}"); });
        var records = string.Join(" ", Enumerable.Range(0, globals - 1).Select(i => $"M_{i:D2}").Append("B_Spell"));
        var (code, stdout, stderr) = Remove(game, records);
        Assert.True(code == 0, stdout + stderr);
        if (globals == 20) Assert.Equal(20, stdout.Split('\n').Count(l => l.Contains("] removed")));
        else Assert.Contains("removed 20 GLOB: M_00, M_01, M_02 and 17 more", stdout);

        File.Delete(New(game));
        (code, stdout, _) = Remove(game, records, "--json");
        Assert.Equal(0, code);
        var root = JsonDocument.Parse(stdout).RootElement;
        var edits = root.GetProperty("edits").EnumerateArray().ToList();
        Assert.Equal(globals, edits.Count);
        foreach (var e in edits) JsonShape.Exactly(e, "edits", "edit:string", "record:string", "changed:string", "type:string", "editorId:string", "override:bool");
        Assert.Equal(1, edits.Count(e => e.GetProperty("override").GetBoolean()));
        Assert.StartsWith($"{globals - 1} of the removed records are in no other plugin", Assert.Single(root.GetProperty("warnings").EnumerateArray()).GetString());
    }
}
