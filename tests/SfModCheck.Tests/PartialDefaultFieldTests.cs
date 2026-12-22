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
            var path = Path.Combine(Data, "PdThin.esm");
            var bytes = File.ReadAllBytes(path);
            string[] keep = thinSize is null ? ["EDID", "NNAM"] : ["EDID", "NNAM", "OBND"];
            File.WriteAllBytes(path, PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, _) =>
                new PluginEdit.RecordChange(rec.FormId, body => PluginEdit.PackFields(Subrecords.Parse(body, out var _).Where(f => keep.Contains(f.Item1)))) { Flags = rec.Flags }));
            Txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(Txt, ["*PdBase.esm", "*PdA.esm", "*PdC.esm", "*PdThin.esm"]);
        }

        public (int Code, string Out, string Err) Run(string command, params string[] more) =>
            ExeTests.RunSplit([command, "--data", Data, "--plugins", Txt, "--quiet", .. more]);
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

    /// <summary>Every top-level record type: a partial copy that holds only an EditorID sets no other field. The types
    /// left out can't be read, or some of their fields can't, from a record that holds nothing else.</summary>
    [Fact]
    public void A_partial_copy_with_only_an_EditorID_sets_no_other_field_in_any_record_type()
    {
        using var box = new Sandbox();
        static byte[] Rec(string sig, int flags, uint id, byte[] body) =>
            [.. Encoding.ASCII.GetBytes(sig), .. BitConverter.GetBytes(body.Length), .. BitConverter.GetBytes(flags), .. BitConverter.GetBytes(id), 0, 0, 0, 0, 0x45, 2, 0, 0, .. body];
        byte[] header = Rec("TES4", 1, 0, [.. "HEDR"u8, 12, 0, .. BitConverter.GetBytes(0.96f), 1, 0, 0, 0, 0, 9, 0, 0]);
        byte[] edid = [.. "EDID"u8, 4, 0, .. "X_X"u8, 0];
        int types = 0;
        var wrong = new List<string>();
        foreach (var reg in typeof(StarfieldMod).Assembly.GetTypes().Where(t => t.Name.EndsWith("_Registration", StringComparison.Ordinal)))
        {
            var cls = reg.Assembly.GetType(reg.FullName![..^"_Registration".Length]);
            if (cls is null || cls.IsAbstract || !typeof(StarfieldMajorRecord).IsAssignableFrom(cls)) continue;
            if (reg.GetField("TriggeringRecordType", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is not RecordType sig) continue;
            var rec = Rec(sig.Type, FieldCompare.PartialFormFlag, 0x800, edid);
            var path = Path.Combine(box.Dir, cls.Name + ".esm");
            File.WriteAllBytes(path, [.. header, .. "GRUP"u8, .. BitConverter.GetBytes(24 + rec.Length), .. Encoding.ASCII.GetBytes(sig.Type), .. new byte[12], .. rec]);
            using var mod = StarfieldMod.CreateFromBinaryOverlay(path, StarfieldRelease.Starfield);
            List<IMajorRecordGetter> recs;
            try { recs = mod.EnumerateMajorRecords().ToList(); }
            catch (Exception) { continue; }
            foreach (var r in recs)
            {
                types++;
                foreach (var p in FieldCompare.Fields(r.GetType()))
                {
                    // the quest reader's own bookkeeping, no field of the record (PatchCommand.Compose)
                    if (p.Name is "EditorID" or "QuestSubGroupTriggerSpecs") continue;
                    try { if (FieldCompare.Provides(r, p, out _)) wrong.Add($"{cls.Name}.{p.Name}"); }
                    catch (TargetInvocationException) { }
                }
            }
        }
        Assert.True(types > 150, $"only {types} record types were read");
        Assert.True(wrong.Count == 0, $"{wrong.Count} fields: {string.Join(", ", wrong)}");
    }
}
