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
    internal static void KeepOnly(string path, params string[] keep)
    {
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, _) =>
            new PluginEdit.RecordChange(rec.FormId, body => PluginEdit.PackFields(Subrecords.Parse(body, out var _).Where(f => keep.Contains(f.Item1)))) { Flags = rec.Flags }));
    }

    [Fact]
    public void Patch_keeps_the_values_a_partial_copy_leaves_out()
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
    }

    /// <summary>A size of zeros that the partial copy's file does hold is a value it sets, not one it leaves out.</summary>
    [Fact]
    public void Patch_uses_a_size_of_zeros_that_a_partial_copy_sets()
    {
        using var s = new Set(new ObjectBounds());
        var (code, o, e) = s.Run("patch", "--out", s.Out);
        Assert.True(code == 0, o + e);
        using var g = new GameData(s.Data, [s.Out]);
        var item = Assert.Single(g.Open("ConflictPatch.esm").MiscItems);
        Assert.Equal((new P3Float(0, 0, 0), new P3Float(0, 0, 0)), (item.ObjectBounds.First, item.ObjectBounds.Second));
    }

    /// <summary>Patches four copies of one record: PdBase.esm and PdC.esm hold it as `make` gives it for "Base", PdA.esm
    /// for "A", and PdThin.esm holds a partial copy, as made for "Thin", with only the subrecords in `keep`.</summary>
    internal static (string Folder, string Said) RunPatch<T>(Sandbox s, Func<StarfieldMod, IGroup<T>> group, Func<FormKey, string, T> make, params string[] keep) where T : class, IStarfieldMajorRecord
    {
        var data = s.Sub("Data");
        var key = FormKey.Factory("000800:PdBase.esm");
        string[] files = ["PdBase.esm", "PdA.esm", "PdC.esm", "PdThin.esm"];
        foreach (var file in files)
        {
            var m = Plugin.New(file, PluginStyle.Full, "test", "made-up");
            var r = make(key, file switch { "PdA.esm" => "A", "PdThin.esm" => "Thin", _ => "Base" });
            if (file == "PdThin.esm") r.MajorRecordFlagsRaw = FieldCompare.PartialFormFlag;
            group(m).Set(r);
            using var g = new GameData(data);
            if (file != "PdBase.esm") g.Open("PdBase.esm");
            PluginWriter.Write(m, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        }
        KeepOnly(Path.Combine(data, "PdThin.esm"), keep);
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, files.Select(f => "*" + f));
        var output = Path.Combine(s.Dir, "patch");
        var (code, o, e) = ExeTests.RunSplit(["patch", "--data", data, "--plugins", txt, "--quiet", "--out", output]);
        Assert.True(code == (o.Contains(" to do by hand") ? 2 : 0), $"exit {code}: {o}{e}");
        return (output, o + e);
    }

    /// <summary>RunPatch, and the one record of the patch it wrote.</summary>
    internal static T PatchOf<T>(Sandbox s, Func<StarfieldMod, IGroup<T>> group, Func<FormKey, string, T> make, params string[] keep) where T : class, IStarfieldMajorRecord
    {
        var (output, said) = RunPatch(s, group, make, keep);
        Assert.True(File.Exists(Path.Combine(output, "ConflictPatch.esm")), said);
        using var game = new GameData(Path.Combine(s.Dir, "Data"), [output]);
        return Assert.IsAssignableFrom<T>(Assert.Single(game.Open("ConflictPatch.esm").EnumerateMajorRecords()).DeepCopy());
    }

    /// <summary>Mutagen can't read a projectile without its PROD, so a partial copy always holds that one.</summary>
    [Fact]
    public void Patch_keeps_the_size_a_partial_projectile_leaves_out()
    {
        using var s = new Sandbox();
        var p = PatchOf(s, m => m.Projectiles, (key, who) => new Projectile(key, StarfieldRelease.Starfield)
        {
            EditorID = "PD_Proj", Name = who, Speed = who == "Thin" ? 70 : 50,
            ObjectBounds = new() { First = new(1, 2, 3), Second = new(4, 5, 6) },
        }, "EDID", "PROD", "NAM1");
        Assert.Equal((new P3Float(1, 2, 3), new P3Float(4, 5, 6)), (p.ObjectBounds.First, p.ObjectBounds.Second));
        Assert.Equal(("A", 70f), (p.Name?.String, p.Speed));
    }

    /// <summary>The other type Mutagen can't read when it is empty: its fields all sit in ANAM.</summary>
    [Fact]
    public void Patch_takes_what_a_partial_sight_marker_sets()
    {
        using var s = new Sandbox();
        var a = PatchOf(s, m => m.AimOpticalSightMarkers, (key, who) => new AimOpticalSightMarker(key, StarfieldRelease.Starfield)
        {
            EditorID = who == "A" ? "PD_SightA" : "PD_Sight", OpticalSightAttachNode = "Node", FocalPointDistance = who == "Thin" ? 30 : 10,
            MaxLaserPointerDistance = who == "A" ? 9 : 5,
        }, "ANAM");
        // 9: the partial copy repeats the base's 5, so A's change is a lost one
        Assert.Equal(("PD_SightA", "Node", 30f, 9f), (a.EditorID, a.OpticalSightAttachNode, a.FocalPointDistance, a.MaxLaserPointerDistance));
    }

    /// <summary>Mutagen throws for a note's Data without its DNAM, so what the note holds can't be known: patch leaves the
    /// record out and says so.</summary>
    [Fact]
    public void Patch_leaves_out_a_record_with_a_field_it_cannot_read()
    {
        using var s = new Sandbox();
        var (output, said) = RunPatch(s, m => m.Notes, (key, who) => new Note(key, StarfieldRelease.Starfield)
        { EditorID = "PD_Note", Name = who, Weight = who == "Thin" ? 7 : 1, Data = new NoteVoice() }, "EDID", "DATA");
        Assert.Contains("1 records not built, 1 to do by hand, 1 plugin not fully compared (report: ", said);
        Assert.Contains("PD_Note", File.ReadAllText(Path.Combine(output, "patch-report.md")).Replace("\\", ""));
        Assert.False(File.Exists(Path.Combine(output, "ConflictPatch.esm")));
    }

    /// <summary>A field of view of 90 and a falloff exponent of 1 are what Mutagen gives for a light without its data. Here
    /// the partial copy's file does hold them.</summary>
    [Fact]
    public void Patch_uses_the_default_values_a_partial_light_sets()
    {
        using var s = new Sandbox();
        var l = PatchOf(s, m => m.Lights, (key, who) => new Light(key, StarfieldRelease.Starfield)
        {
            EditorID = "PD_Light", Name = who, FOV = who == "Thin" ? 90 : 45, FalloffExponent = who == "Thin" ? 1 : 2, Radius = who == "Thin" ? 33 : 10,
        }, "EDID", "DAT2");
        Assert.Equal(("A", 90f, 1f, 33f), (l.Name?.String, l.FOV, l.FalloffExponent, l.Radius));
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
    }

    /// <summary>Mutagen's armor addon reader has two private members named after this field and fills only one.</summary>
    [Fact]
    public void Patch_uses_the_bone_data_a_partial_armor_addon_sets()
    {
        using var s = new Sandbox();
        var a = PatchOf(s, m => m.ArmorAddons, (key, who) =>
        {
            var r = new ArmorAddon(key, StarfieldRelease.Starfield) { EditorID = who == "A" ? "PD_AddonA" : "PD_Addon" };
            if (who == "Thin") r.BoneDataModifiers.Male.Add(FormKey.Factory("000900:PdBase.esm"));
            return r;
        }, "BSMP", "BNAM");
        Assert.Equal("000900:PdBase.esm", Assert.Single(a.BoneDataModifiers.Male).FormKey.ToString());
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
    /// EditorID (and the one subrecord Mutagen can't read a projectile, a sight marker or an object mod's class without)
    /// sets no other field.
    /// Fails for any type it can't read and any field it can't, unless the list below names it.</summary>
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
        var unread = new HashSet<string>();
        var unsure = new HashSet<string>();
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
                    // part of the DATA this test puts in an object mod
                    if (p.Name is "DataName" or "MaxRank" or "LevelTierScaledOffset" && type.EndsWith("Modification", StringComparison.Ordinal) && type != "UnknownObjectModification") continue;
                    try
                    {
                        if (FieldCompare.Provides(r, p, out _)) wrong.Add($"{type}.{p.Name}");
                        // the zeros of the subrecord this test gives these are values they hold
                        if (type is "Projectile" or "AimOpticalSightMarker" || type.EndsWith("Modification", StringComparison.Ordinal) && type != "UnknownObjectModification") continue;
                        if (p.Name is "MajorRecordFlagsRaw" or "IsDeleted")   // the record's header, which every form has
                        {
                            if (PartialForm.Holds(r, p) != true) wrong.Add($"{type}.{p.Name} (spec-check)");
                            continue;
                        }
                        if (PartialForm.Holds(r, p) is not { } held) unsure.Add($"{type}.{p.Name}"); else if (held) wrong.Add($"{type}.{p.Name} (spec-check)");
                    }
                    catch (TargetInvocationException) { unread.Add($"{type}.{p.Name}"); }
                }
            }
        }
        // an object mod's DATA with no entries: what it changes is named in it, and Mutagen picks the class by that name
        static byte[] Mod(string changes) =>
            [.. "DATA"u8, (byte)(29 + changes.Length), 0, .. new byte[10], .. BitConverter.GetBytes(changes.Length + 1), .. Encoding.ASCII.GetBytes(changes), .. new byte[15]];
        var types = new HashSet<string>();
        foreach (var reg in typeof(StarfieldMod).Assembly.GetTypes().Where(t => t.Name.EndsWith("_Registration", StringComparison.Ordinal)))
        {
            var cls = reg.Assembly.GetType(reg.FullName![..^"_Registration".Length]);
            if (cls is null || cls.IsAbstract || !typeof(StarfieldMajorRecord).IsAssignableFrom(cls)) continue;
            types.Add(cls.Name);
            if (reg.GetField("TriggeringRecordType", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is not RecordType sig) continue;
            byte[] body = cls.Name switch
            {
                "Projectile" => [.. edid, .. "PROD"u8, 114, 0, .. new byte[114]],
                "AimOpticalSightMarker" => [.. edid, .. "ANAM"u8, 44, 0, .. new byte[44]],
                // a game setting's type is the first letter of its EditorID
                _ when cls.Name.StartsWith("GameSetting", StringComparison.Ordinal) => [.. "EDID"u8, 4, 0, (byte)char.ToLowerInvariant(cls.Name["GameSetting".Length]), .. "_X"u8, 0],
                "ArmorModification" => [.. edid, .. Mod("TESObjectARMOR_InstanceData")],
                "FloraModification" => [.. edid, .. Mod("TESFlora_InstanceData")],
                "NpcModification" => [.. edid, .. Mod("TESNPC_InstanceData")],
                "WeaponModification" => [.. edid, .. Mod("TESObjectWEAP_InstanceData")],
                "ObjectModification" => [.. edid, .. Mod(" NONE")],
                _ => edid,
            };
            Try(cls.Name, Group(0, Encoding.ASCII.GetBytes(sig.Type), Rec(sig.Type, Partial, 0x800, body)));
        }
        byte[] parent = BitConverter.GetBytes(0x800), topic = BitConverter.GetBytes(0x801), block = new byte[4];
        Try("InQuest", Group(0, "QUST"u8.ToArray(), [.. Rec("QUST", Partial, 0x800, edid), .. Group(10, parent,
            [.. Rec("DLBR", Partial, 0x804, edid), .. Rec("SCEN", Partial, 0x803, edid), .. Rec("DIAL", Partial, 0x801, edid), .. Group(7, topic, Rec("INFO", Partial, 0x802, edid))])]));
        Try("InCell", Group(0, "CELL"u8.ToArray(), Group(2, block, Group(3, block, [.. Rec("CELL", Partial, 0x800, edid), .. Group(6, parent, Group(9, parent,
            [.. Rec("REFR", Partial, 0x801, edid), .. Rec("ACHR", Partial, 0x802, edid), .. Rec("NAVM", Partial, 0x803, edid), .. Rec("PHZD", Partial, 0x804, edid), .. Rec("PGRE", Partial, 0x805, edid),
             .. Rec("PARW", Partial, 0x806, edid), .. Rec("PBEA", Partial, 0x807, edid), .. Rec("PFLA", Partial, 0x808, edid), .. Rec("PCON", Partial, 0x809, edid),
             .. Rec("PBAR", Partial, 0x80A, edid), .. Rec("PMIS", Partial, 0x80B, edid)]))]))));
        Assert.True(types.Count > 150, $"only {types.Count} record types were found");
        // Mutagen reads a container mod as UnknownObjectModification, never as its own class
        Assert.Equal(["ContainerModification"], types.Except(read));
        // these throw when their subrecord is missing, so nothing can take them for a set value: patch doesn't build such a
        // record and conflict counts it as not compared
        string[] throws = ["ColorRecord.Data", "ColorRecord.Flags", "Note.Data", "Npc.Flags", "Npc.Level",
            .. new[] { "AttachPoint", "DataName", "LevelTierScaledOffset", "MaxRank", "Unknown", "Unknown2", "Unknown3" }.Select(f => "UnknownObjectModification." + f)];
        Assert.True(unread.SetEquals(throws), string.Join(", ", unread.Order()));
        // two counts of unused bytes, and two numbers in a group's header: spec-check doesn't compare a 0 there
        Assert.Equal(["Cell.NumTraversalFluffBytes", "DialogTopic.Unknown", "PlacedObject.NumTraversalFluffBytes", "Quest.Unknown"], unsure.Order());
        Assert.True(wrong.Count == 0, $"{wrong.Count} fields: {string.Join(", ", wrong)}");
    }
}
