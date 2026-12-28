// sf-mod-check spec-check: a partial form's own empty values. What its file holds is its own, also when that is a 0, an empty list or
// nothing; what it leaves out is the earlier copy's. An answer from the wrong copy would be a false match. Made-up plugins only.
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class PartialFormTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };
    const int Partial = FieldCompare.PartialFormFlag;

    static SpecFieldRow Row(LoadOrderSetup order, string plugin, string record, string field, string value)
    {
        var spec = SpecCheck.Parse($$"""{ "records": [ { "record": "{{record}}", "fields": { "{{field}}": {{value}} } } ] }""", "spec", out var why);
        Assert.True(spec != null, why);
        return SpecCheck.Run(new SpecCheckSettings(order.Plugins, plugin, spec!)).Records.Single().Fields.Single();
    }

    static QuestAdapter Scripts(bool fragments) => new()
    {
        Scripts = { new ScriptEntry { Name = "PF_Script" } },
        Script = new ScriptEntry { Name = "PF_Fragments" },
        Fragments = fragments ? [new QuestScriptFragment { Stage = 10, FragmentName = "Fragment_10" }] : [],
    };

    /// <summary>PfBase.esm has every value. PfMod.esm has two partial forms of a quest: one sets the values to nothing (PF_OwnQuest), the
    /// other holds nothing (PF_LeftQuest).</summary>
    [Fact]
    public void What_the_file_holds_is_its_own_and_the_rest_is_the_masters()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var keys = new Dictionary<string, FormKey>();
        using (var g = new GameData(data))
        {
            var b = Plugin.New("PfBase.esm", PluginStyle.Full, "test", "made-up base");
            var word = b.Keywords.AddNew("PF_Word").ToLink<IKeywordGetter>();
            foreach (var n in new[] { "PF_OwnQuest", "PF_LeftQuest" })
            {
                var quest = b.Quests.AddNew(n);
                keys[n] = quest.FormKey;
                (quest.Keywords, quest.VirtualMachineAdapter) = ([word], Scripts(true));
                quest.DialogTopics.Add(new DialogTopic(b) { EditorID = n + "Topic", Quest = quest.ToNullableLink<IQuestGetter>() });
            }
            PluginWriter.Write(b, data, g, NoGap);
        }
        // the number in the header of each quest's group, which the writer leaves at 0
        var bytes = File.ReadAllBytes(Path.Combine(data, "PfBase.esm"));
        for (int at = 0; at + 24 <= bytes.Length; at++)
            if (bytes.AsSpan(at, 4).SequenceEqual("GRUP"u8) && BitConverter.ToInt32(bytes, at + 12) == 10) bytes[at + 20] = 5;
        File.WriteAllBytes(Path.Combine(data, "PfBase.esm"), bytes);
        using (var g = new GameData(data))
        {
            g.Open("PfBase.esm");
            var m = Plugin.New("PfMod.esm", PluginStyle.Full, "test", "made-up mod");
            m.Quests.Add(new Quest(keys["PF_OwnQuest"], StarfieldRelease.Starfield) { MajorRecordFlagsRaw = Partial, Keywords = [], VirtualMachineAdapter = Scripts(false) });
            m.Quests.Add(new Quest(keys["PF_LeftQuest"], StarfieldRelease.Starfield) { MajorRecordFlagsRaw = Partial });
            PluginWriter.Write(m, data, g, NoGap);
        }
        var order = LoadOrderSetup.Build(data, new LoadOrderSetup.PluginOrder(["PfBase.esm", "PfMod.esm"], [], "test", true), []);
        try
        {
            foreach (var (field, set, masters) in new[] { ("Keywords", "[]", "[\"PF_Word\"]"), ("VirtualMachineAdapter.Fragments.FragmentName", "[]", "[\"Fragment_10\"]") })
                foreach (var (who, right, wrong) in new[] { ("PF_OwnQuest", set, masters), ("PF_LeftQuest", masters, set) })
                    foreach (var value in new[] { right, wrong })
                    {
                        var row = Row(order, "PfMod.esm", who, field, value);
                        Assert.True(row.Status == (value == right ? SpecStatus.Matching : SpecStatus.Different), $"{who} {field} {value}: {row.Status} {row.Note} {string.Join(", ", row.Actual ?? [])}");
                    }
            // the partial form has no such group
            foreach (var value in new[] { "0", "5" })
            {
                var row = Row(order, "PfMod.esm", "PF_LeftQuest", "Unknown", value);
                Assert.Equal((SpecStatus.NotChecked, "PfMod.esm has a partial form of this record, and its file doesn't show whether it sets this field to nothing or leaves it out: look at the record in the Creation Kit"), (row.Status, row.Note));
            }
        }
        finally { foreach (var p in order.Plugins) p.Mod.Dispose(); }
    }

    /// <summary>It isn't proven that the game reads a partial quest, cell or topic. The answer stays, and one note for each such record names the
    /// compared fields that it holds itself. A partial location gets none, nor does a field that comes from the earlier copy.</summary>
    [Fact]
    public void A_partial_quest_gets_one_note_for_the_fields_it_holds()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        FormKey quest, other, place;
        using (var g = new GameData(data))
        {
            var b = Plugin.New("PfBase.esm", PluginStyle.Full, "test", "made-up base");
            Quest Made(string id) { var q = b.Quests.AddNew(id); (q.Name, q.Summary) = ("Old name", "Old text"); return q; }
            (quest, other) = (Made("PF_Quest").FormKey, Made("PF_Other").FormKey);
            var x = b.Locations.AddNew("PF_Place"); (x.Name, place) = ("Old place", x.FormKey);
            PluginWriter.Write(b, data, g, NoGap);
        }
        using (var g = new GameData(data))
        {
            g.Open("PfBase.esm");
            var m = Plugin.New("PfMod.esm", PluginStyle.Full, "test", "made-up mod");
            m.Quests.Add(new Quest(quest, StarfieldRelease.Starfield) { MajorRecordFlagsRaw = Partial, Name = "New name", Keywords = [] });
            m.Quests.Add(new Quest(other, StarfieldRelease.Starfield) { MajorRecordFlagsRaw = Partial, Name = "New name" });
            m.Locations.Add(new Location(place, StarfieldRelease.Starfield) { MajorRecordFlagsRaw = Partial, Name = "New place" });
            PluginWriter.Write(m, data, g, NoGap);
        }
        var order = LoadOrderSetup.Build(data, new LoadOrderSetup.PluginOrder(["PfBase.esm", "PfMod.esm"], [], "test", true), []);
        try
        {
            var spec = SpecCheck.Parse($$"""
                { "records": [ { "record": "{{quest}}", "fields": { "Name": "New name", "Keywords": ["PF_None"], "Summary": "Old text" } },
                  { "record": "{{other}}", "fields": { "Summary": "Old text" } }, { "record": "{{place}}", "fields": { "Name": "New place" } } ] }
                """, "spec", out var why);
            Assert.True(spec != null, why);
            var r = SpecCheck.Run(new SpecCheckSettings(order.Plugins, "PfMod.esm", spec!));
            Assert.Equal([SpecStatus.Different, SpecStatus.Matching, SpecStatus.Matching], r.Records.Select(x => x.Status));
            const string Note = "QUST PF_Quest [000800:PfBase.esm] is a partial copy of a quest, and it isn't proven that the game reads such a copy. If it doesn't, the game uses the earlier copy's value for Name, Keywords";
            Assert.Equal([Note], r.Notes);
            Assert.Equal(1, r.ExitCode);
            Assert.Contains("note: " + Note, SpecCheck.Lines(r, 20));
        }
        finally { foreach (var p in order.Plugins) p.Mod.Dispose(); }
    }

    /// <summary>The value of a field can come from a partial copy between the master and the plugin: the note names that copy. The record's flags
    /// are its own, and a script property has the one thing that a test in the game showed.</summary>
    [Fact]
    public void A_partial_quest_before_the_plugin_gets_the_note_too()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        string[] names = ["PfBase.esm", "PfMid.esm", "PfLast.esm"];
        FormKey quest = default;
        static QuestAdapter Script(int n) => new() { Scripts = { new ScriptEntry { Name = "PF_Script", Properties = { new ScriptIntProperty { Name = "Count", Data = n } } } } };
        for (int i = 0; i < 3; i++)
        {
            using var g = new GameData(data);
            foreach (var n in names.Take(i)) g.Open(n);
            var m = Plugin.New(names[i], PluginStyle.Full, "test", "made-up plugin");
            if (i == 0) { var q = m.Quests.AddNew("PF_Quest"); (q.Name, q.Summary, q.VirtualMachineAdapter, quest) = ("Old name", "Old text", Script(1), q.FormKey); }
            else m.Quests.Add(i == 1 ? new Quest(quest, StarfieldRelease.Starfield) { MajorRecordFlagsRaw = Partial, Name = "Mid name", VirtualMachineAdapter = Script(2) }
                : new Quest(quest, StarfieldRelease.Starfield) { MajorRecordFlagsRaw = Partial, Summary = "Last text" });
            PluginWriter.Write(m, data, g, NoGap);
        }
        var order = LoadOrderSetup.Build(data, new LoadOrderSetup.PluginOrder([.. names], [], "test", true), []);
        try
        {
            const string Property = "VirtualMachineAdapter.Scripts[Name=PF_Script].Properties[Name=Count].Data", Doubt = "and it isn't proven that the game reads such a copy. If it doesn't, the game uses the earlier copy's value for ";
            string[] Notes(string plugin, string fields)
            {
                var r = SpecCheck.Run(new SpecCheckSettings(order.Plugins, plugin, SpecCheck.Parse($$"""{ "records": [ { "record": "PF_Quest", "fields": { {{fields}} } } ] }""", "spec", out _)!));
                Assert.Equal([SpecStatus.Matching], r.Records.Select(x => x.Status));
                return [.. r.Notes];
            }
            Assert.Equal([$"QUST PF_Quest [000800:PfBase.esm] is a partial copy of a quest, {Doubt}Summary", $"QUST PF_Quest [000800:PfBase.esm] has, in PfMid.esm, a partial copy of the quest, {Doubt}Name"],
                Notes("PfLast.esm", """ "Name": "Mid name", "Summary": "Last text", "MajorRecordFlagsRaw": 0 """));
            Assert.Equal([$"QUST PF_Quest [000800:PfBase.esm] has, in PfMid.esm, a partial copy of the quest, {Doubt}{Property}. In an in-game test the game didn't use a script property's value from such a quest"],
                Notes("PfLast.esm", $""" "{Property}": 2 """));
            Assert.Empty(Notes("PfLast.esm", """ "MajorRecordFlagsRaw": 0 """));
            Assert.Empty(Notes("PfBase.esm", $""" "{Property}": 1, "Name": "Old name" """));
        }
        finally { foreach (var p in order.Plugins) p.Mod.Dispose(); }
    }

    static byte[] Sub(string sig, int zeros) => [.. Encoding.ASCII.GetBytes(sig), (byte)zeros, 0, .. new byte[zeros]];
    static byte[] Rec(string sig, uint id, params byte[] body) =>
        [.. Encoding.ASCII.GetBytes(sig), .. BitConverter.GetBytes(body.Length), .. BitConverter.GetBytes(Partial), .. BitConverter.GetBytes(id), 0, 0, 0, 0, 0x45, 2, 0, 0, .. body];
    static byte[] Group(string sig, byte[] body) => [.. "GRUP"u8, .. BitConverter.GetBytes(24 + body.Length), .. Encoding.ASCII.GetBytes(sig), .. new byte[12], .. body];

    static readonly byte[] Component = [.. "BFCB"u8, (byte)(NameOfComponent.Length + 1), 0, .. Encoding.ASCII.GetBytes(NameOfComponent), 0];
    const string NameOfComponent = "BGSOrbitalDataComponent_Component";

    /// <summary>The fields that Mutagen gives the same way for a stored 0 and for nothing: held when their subrecord is there, left out when it isn't,
    /// and when only a component has one of that name.</summary>
    [Theory]
    [InlineData("LVLI", "LVLD", 4, "ChanceNone")]
    [InlineData("LVLN", "LVLD", 4, "ChanceNone")]
    [InlineData("LVLP", "LVLD", 4, "ChanceNone")]
    [InlineData("LVSC", "LVLD", 4, "ChanceNone")]
    [InlineData("CLMT", "TNAM", 6, "PhaseLength,SunriseBegin,SunriseEnd,SunsetBegin,SunsetEnd")]
    [InlineData("BOOK", "DNAM", 17, "Flags,Teaches")]
    [InlineData("NPC_", "ACBS", 16, "Flags")]
    [InlineData("CLFM", "FNAM", 4, "Flags")]
    [InlineData("WRLD", "NAM0", 8, "ObjectBoundsMin")]
    [InlineData("WRLD", "NAM9", 8, "ObjectBoundsMax")]
    [InlineData("PACK", "PKCU", 12, "PackageTemplate,DataInputVersion,Data")]
    [InlineData("IDLM", "IDLA", 0, "Animations")]
    [InlineData("SDLT", "DAMA", 4, "Damages")]
    [InlineData("MISC", "KSIZ", 4, "Keywords")]
    public void A_stored_0_is_held(string type, string sub, int size, string fields)
    {
        using var s = new Sandbox();
        byte[] header = Rec("TES4", 0, [.. "HEDR"u8, 12, 0, .. BitConverter.GetBytes(0.96f), 1, 0, 0, 0, 0, 9, 0, 0]);
        BitConverter.GetBytes(1).CopyTo(header, 8);
        byte[] id = Sub("EDID", 1), place = Sub(sub, size);
        foreach (var (name, there, body) in new[] { ("PfThere.esm", true, (byte[])[.. id, .. place]), ("PfNot.esm", false, id), ("PfInside.esm", false, [.. id, .. Component, .. place, .. Sub("BFCE", 0)]) })
        {
            if (name == "PfInside.esm" && (type, sub) != ("BOOK", "DNAM")) continue;
            var path = Path.Combine(s.Dir, name);
            File.WriteAllBytes(path, [.. header, .. Group(type, Rec(type, 0x800, body))]);
            using var mod = StarfieldMod.CreateFromBinaryOverlay(path, StarfieldRelease.Starfield);
            var rec = mod.EnumerateMajorRecords().Single();
            foreach (var f in fields.Split(',')) Assert.Equal((f, (bool?)there), (f, PartialForm.Holds(rec, FieldCompare.Fields(rec.GetType()).First(p => p.Name == f))));
        }
    }
}
