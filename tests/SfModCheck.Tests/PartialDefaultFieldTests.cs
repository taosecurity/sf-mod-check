// A partial copy that leaves out a field Mutagen never gives as null (0.36.0, CRIT s2 of 2026-12-22): an item's size, a
// light's field of view, a description and others read as their default value, and `patch` wrote that default over the
// earlier copy's value and ended RESULT: OK. Made-up plugins only; no game data.
using System.Reflection;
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

public class PartialDefaultFieldTests
{
    /// <summary>PdBase.esm: item PD_Item (size 1,2,3 to 4,5,6, weight 1.5), light PD_Light (field of view 45, falloff
    /// exponent 2, radius 10) and perk PD_Perk (a description). PdA.esm and PdC.esm: full copies; A changes the weight,
    /// the radius and the perk's name, C the names of the item and the light. PdThin.esm: partial copies whose file holds
    /// only the subrecords in `keep`.</summary>
    sealed class Set : Sandbox
    {
        public readonly string Data, Txt;
        public string Out => Path.Combine(Dir, "patch");
        static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

        void Save(StarfieldMod mod)
        {
            using var g = new GameData(Data);
            foreach (var f in new[] { "PdBase.esm", "PdA.esm", "PdC.esm" }.Where(f => File.Exists(Path.Combine(Data, f)))) g.Open(f);
            PluginWriter.Write(mod, Data, g, NoGap);
        }

        public Set(ObjectBounds? thinSize = null)
        {
            Data = Sub("Data");
            var b = Plugin.New("PdBase.esm", PluginStyle.Full, "test", "made-up base");
            FormKey item = b.MiscItems.AddNew("PD_Item").FormKey, light = b.Lights.AddNew("PD_Light").FormKey, perk = b.Perks.AddNew("PD_Perk").FormKey;
            void Fill(StarfieldMod m, float weight, uint radius, string name, string perkName)
            {
                m.MiscItems.Set(new MiscItem(item, StarfieldRelease.Starfield) { EditorID = "PD_Item", Name = name, Weight = weight, ObjectBounds = new() { First = new(1, 2, 3), Second = new(4, 5, 6) } });
                m.Lights.Set(new Light(light, StarfieldRelease.Starfield) { EditorID = "PD_Light", Name = name, FOV = 45, FalloffExponent = 2, Radius = radius });
                m.Perks.Set(new Perk(perk, StarfieldRelease.Starfield) { EditorID = "PD_Perk", Name = perkName, Description = "Made-up words" });
            }
            Fill(b, 1.5f, 10, "Base", "Base");
            Save(b);
            foreach (var (file, w, r, n, pn) in new[] { ("PdA.esm", 9f, 20u, "Base", "A"), ("PdC.esm", 1.5f, 10u, "C", "Base") })
            {
                var m = Plugin.New(file, PluginStyle.Full, "test", "made-up");
                Fill(m, w, r, n, pn);
                Save(m);
            }
            var t = Plugin.New("PdThin.esm", PluginStyle.Full, "test", "made-up partial copies");
            const int Partial = FieldCompare.PartialFormFlag;
            t.MiscItems.Add(new MiscItem(item, StarfieldRelease.Starfield) { EditorID = "PD_Item", ShortName = "Thin", MajorRecordFlagsRaw = Partial, ObjectBounds = thinSize ?? new() });
            t.Lights.Add(new Light(light, StarfieldRelease.Starfield) { EditorID = "PD_Light", MajorRecordFlagsRaw = Partial });
            t.Perks.Add(new Perk(perk, StarfieldRelease.Starfield) { EditorID = "PD_Perk", MajorRecordFlagsRaw = Partial });
            Save(t);
            // Mutagen always writes the size, the light's data and the description: take them out of the file again
            KeepOnly(Path.Combine(Data, "PdThin.esm"), thinSize is null ? ["EDID", "NNAM"] : ["EDID", "NNAM", "OBND"]);
            Txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(Txt, ["*PdBase.esm", "*PdA.esm", "*PdC.esm", "*PdThin.esm"]);
        }

        public (int Code, string Out, string Err) Run(string command, params string[] more) =>
            ExeTests.RunSplit([command, "--data", Data, "--plugins", Txt, "--quiet", .. more]);
    }

    /// <summary>Takes every subrecord but these out of every record of a plugin.</summary>
    static void KeepOnly(string path, params string[] keep)
    {
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, _) =>
            new PluginEdit.RecordChange(rec.FormId, body => PluginEdit.PackFields(Subrecords.Parse(body, out var _).Where(f => keep.Contains(f.Item1)))) { Flags = rec.Flags }));
    }

    [Fact]
    public void Patch_keeps_the_values_a_partial_copy_leaves_out_and_says_so()
    {
        using var s = new Set();
        var (code, o, e) = s.Run("patch", "--out", s.Out);
        Assert.True(code == 0, o + e);
        using var g = new GameData(s.Data, [s.Out]);
        var patch = g.Open("ConflictPatch.esm");
        var item = Assert.Single(patch.MiscItems);
        Assert.Equal((new P3Float(1, 2, 3), new P3Float(4, 5, 6)), (item.ObjectBounds.First, item.ObjectBounds.Second));
        Assert.Equal((9f, "C", "Thin"), (item.Weight, item.Name?.String, item.ShortName?.String));
        var light = Assert.Single(patch.Lights);
        Assert.Equal((45f, 2f, 20u), (light.FOV, light.FalloffExponent, light.Radius));
        Assert.Equal("Made-up words", Assert.Single(patch.Perks).Description.String);
        var report = File.ReadAllText(Path.Combine(s.Out, "patch-report.md")).Replace("\\", "");
        Assert.Contains("PD_Item", report);
        Assert.Contains("PdThin.esm's partial copy holds no ObjectBounds, or only the default value (the two read the same), so the patch doesn't take it from that copy", report);
    }

    [Fact]
    public void Patch_uses_the_size_a_partial_copy_sets()
    {
        using var s = new Set(new ObjectBounds { First = new(7, 7, 7), Second = new(8, 8, 8) });
        var (code, o, e) = s.Run("patch", "--out", s.Out);
        Assert.True(code == 0, o + e);
        using var g = new GameData(s.Data, [s.Out]);
        var item = Assert.Single(g.Open("ConflictPatch.esm").MiscItems);
        Assert.Equal((new P3Float(7, 7, 7), new P3Float(8, 8, 8)), (item.ObjectBounds.First, item.ObjectBounds.Second));
        Assert.DoesNotContain("holds no ObjectBounds", File.ReadAllText(Path.Combine(s.Out, "patch-report.md")).Replace("\\", ""));
    }

    /// <summary>A topic sits inside its quest, not in a group of its own, and reads as Priority 50 without its PNAM.</summary>
    [Fact]
    public void Patch_keeps_the_priority_a_partial_topic_leaves_out()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var noGap = new WriteOptions { GapCheck = false, FixEffects = false };
        var b = Plugin.New("PdBase.esm", PluginStyle.Full, "test", "made-up base");
        FormKey quest = b.Quests.AddNew("PD_Quest").FormKey, topic = new DialogTopic(b).FormKey;
        void Save(string file, string name, DialogTopic.CategoryEnum category, int partial)
        {
            var m = file == "PdBase.esm" ? b : Plugin.New(file, PluginStyle.Full, "test", "made-up");
            var q = new Quest(quest, StarfieldRelease.Starfield) { EditorID = "PD_Quest", MajorRecordFlagsRaw = partial };
            q.DialogTopics.Add(new DialogTopic(topic, StarfieldRelease.Starfield)
            { EditorID = "PD_Topic", Quest = q.ToLink<IQuestGetter>(), Name = name, Priority = 70, Category = category, MajorRecordFlagsRaw = partial });
            m.Quests.Set(q);
            using var g = new GameData(data);
            if (m != b) g.Open("PdBase.esm");
            PluginWriter.Write(m, data, g, noGap);
        }
        Save("PdBase.esm", "Base", DialogTopic.CategoryEnum.Player, 0);
        Save("PdA.esm", "A", DialogTopic.CategoryEnum.Player, 0);
        Save("PdC.esm", "Base", DialogTopic.CategoryEnum.Misc, 0);
        Save("PdThin.esm", "Thin", DialogTopic.CategoryEnum.Player, FieldCompare.PartialFormFlag);
        KeepOnly(Path.Combine(data, "PdThin.esm"), "EDID", "QNAM");
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*PdBase.esm", "*PdA.esm", "*PdC.esm", "*PdThin.esm"]);
        var output = Path.Combine(s.Dir, "patch");
        var (code, o, e) = ExeTests.RunSplit(["patch", "--data", data, "--plugins", txt, "--quiet", "--out", output]);
        Assert.True(code == 0, o + e);
        using var game = new GameData(data, [output]);
        var t = Assert.Single(Assert.Single(game.Open("ConflictPatch.esm").Quests).DialogTopics);
        Assert.Equal(("A", DialogTopic.CategoryEnum.Misc, 70f), (t.Name?.String, t.Category, t.Priority));
        Assert.Contains("PdThin.esm's partial copy holds no Priority, or only the default value", File.ReadAllText(Path.Combine(output, "patch-report.md")).Replace("\\", ""));
    }

    [Fact]
    public void Find_shows_the_size_and_the_field_of_view_of_the_earlier_copy()
    {
        using var s = new Set();
        var (code, o, e) = s.Run("find", "--type", "MISC", "--fields", "ObjectBounds");
        Assert.True(code == 0, o + e);
        Assert.Contains("1, 2, 3", o);
        (code, o, e) = s.Run("find", "--type", "LIGH", "--where", "FOV = 45");
        Assert.True(code == 0, o + e);
        Assert.Contains("PD_Light [", o);
    }

    /// <summary>Every record type, in a group of its own or inside its quest or cell: a partial copy that holds only an
    /// EditorID sets no other field. The types left out can't be read, or some of their fields can't, from a record that
    /// holds nothing else.</summary>
    [Fact]
    public void A_partial_copy_with_only_an_EditorID_sets_no_other_field_in_any_record_type()
    {
        using var box = new Sandbox();
        static byte[] Rec(string sig, int flags, uint id, byte[] body) =>
            [.. Encoding.ASCII.GetBytes(sig), .. BitConverter.GetBytes(body.Length), .. BitConverter.GetBytes(flags), .. BitConverter.GetBytes(id), 0, 0, 0, 0, 0x45, 2, 0, 0, .. body];
        byte[] header = Rec("TES4", 1, 0, [.. "HEDR"u8, 12, 0, .. BitConverter.GetBytes(0.96f), 1, 0, 0, 0, 0, 9, 0, 0]);
        byte[] edid = [.. "EDID"u8, 4, 0, .. "X_X"u8, 0];
        static byte[] Group(int type, byte[] label, byte[] body) =>
            [.. "GRUP"u8, .. BitConverter.GetBytes(24 + body.Length), .. label, .. BitConverter.GetBytes(type), .. new byte[8], .. body];
        const int Partial = FieldCompare.PartialFormFlag;
        var read = new HashSet<string>();
        var wrong = new HashSet<string>();
        void Try(string name, byte[] groups)
        {
            var path = Path.Combine(box.Dir, name + ".esm");
            File.WriteAllBytes(path, [.. header, .. groups]);
            using var mod = StarfieldMod.CreateFromBinaryOverlay(path, StarfieldRelease.Starfield);
            List<IMajorRecordGetter> recs;
            try { recs = mod.EnumerateMajorRecords().ToList(); }
            catch (Exception) { return; }
            foreach (var r in recs)
            {
                var type = r.Registration.ClassType.Name;
                read.Add(type);
                foreach (var p in FieldCompare.Fields(r.GetType()))
                {
                    // the quest reader's own bookkeeping, no field of the record (PatchCommand.Compose)
                    if (p.Name is "EditorID" or "QuestSubGroupTriggerSpecs") continue;
                    try { if (FieldCompare.Provides(r, p, out _)) wrong.Add($"{type}.{p.Name}"); }
                    catch (TargetInvocationException) { }
                }
            }
        }
        foreach (var reg in typeof(StarfieldMod).Assembly.GetTypes().Where(t => t.Name.EndsWith("_Registration", StringComparison.Ordinal)))
        {
            var cls = reg.Assembly.GetType(reg.FullName![..^"_Registration".Length]);
            if (cls is null || cls.IsAbstract || !typeof(StarfieldMajorRecord).IsAssignableFrom(cls)) continue;
            if (reg.GetField("TriggeringRecordType", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is not RecordType sig) continue;
            Try(cls.Name, Group(0, Encoding.ASCII.GetBytes(sig.Type), Rec(sig.Type, Partial, 0x800, edid)));
        }
        byte[] parent = BitConverter.GetBytes(0x800), topic = BitConverter.GetBytes(0x801), block = new byte[4];
        Try("InQuest", Group(0, "QUST"u8.ToArray(), [.. Rec("QUST", Partial, 0x800, edid), .. Group(10, parent,
            [.. Rec("DLBR", Partial, 0x804, edid), .. Rec("SCEN", Partial, 0x803, edid), .. Rec("DIAL", Partial, 0x801, edid), .. Group(7, topic, Rec("INFO", Partial, 0x802, edid))])]));
        Try("InCell", Group(0, "CELL"u8.ToArray(), Group(2, block, Group(3, block, [.. Rec("CELL", Partial, 0x800, edid), .. Group(6, parent, Group(9, parent,
            [.. Rec("REFR", Partial, 0x801, edid), .. Rec("ACHR", Partial, 0x802, edid), .. Rec("NAVM", Partial, 0x803, edid), .. Rec("PHZD", Partial, 0x804, edid), .. Rec("PGRE", Partial, 0x805, edid)]))]))));
        Assert.True(read.Count > 150, $"only {read.Count} record types were read");
        string[] inside = ["Quest", "DialogBranch", "DialogTopic", "DialogResponses", "Scene", "Cell", "PlacedObject", "PlacedNpc", "NavigationMesh", "PlacedHazard"];
        Assert.Empty(inside.Except(read));
        Assert.True(wrong.Count == 0, $"{wrong.Count} fields: {string.Join(", ", wrong)}");
    }
}
