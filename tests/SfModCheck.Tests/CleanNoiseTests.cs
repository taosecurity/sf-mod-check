// `clean` (0.34.0), plan step B4: the opt-in fix 7 (--remove-noise), Clean.RemoveNoise. NOTES.md "## 0.34.0
// (unreleased): clean" > "### Design" (d) (the 0.001 threshold) and (f) (proofs). Every plugin is made up: a made-up
// Starfield.esm holds two interior cells of refs, and the test plugin overrides them with tiny nudges, one bigger nudge
// (0.005, like the real one that must stay), a nudge with another change, and an identical copy. Clean.RemoveNoise is
// new in 0.34.0, so these tests don't build on the code before it.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class CleanNoiseTests
{
    const string Base = CleanUdrTests.Base;
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>Starfield.esm (made up): MISC N_Misc, NPC N_Npc; interior cell N_Cell with temporary REFRs N_Nudge
    /// (1,2,3), N_Rot (4,5,6, rotation 0.1,0.2,0.3), N_Big (7,8,9), N_Other (10,11,12), N_Same (13,14,15) and the ACHR
    /// N_Actor (16,17,18); interior cell N_Cell2 with the one REFR N_Lone (19,20,21).</summary>
    static void Master(World w)
    {
        var m = Plugin.New(Base, PluginStyle.Full, "test", "made-up master with refs to nudge");
        var misc = m.MiscItems.AddNew("N_Misc");
        var npc = m.Npcs.AddNew("N_Npc");
        PlacedObject Ref(string eid, float x, float y, float z, P3Float? rot = null) =>
            new(m) { EditorID = eid, Base = misc.ToNullableLink<IPlaceableObjectGetter>(), Position = new P3Float(x, y, z), Rotation = rot ?? default };
        var cell = new Cell(m) { EditorID = "N_Cell" };
        cell.Temporary.Add(Ref("N_Nudge", 1, 2, 3));
        cell.Temporary.Add(Ref("N_Rot", 4, 5, 6, new P3Float(0.1f, 0.2f, 0.3f)));
        cell.Temporary.Add(Ref("N_Big", 7, 8, 9));
        cell.Temporary.Add(Ref("N_Other", 10, 11, 12));
        cell.Temporary.Add(Ref("N_Same", 13, 14, 15));
        cell.Temporary.Add(new PlacedNpc(m) { EditorID = "N_Actor", Base = npc.ToNullableLink<INpcGetter>(), Position = new P3Float(16, 17, 18) });
        var cell2 = new Cell(m) { EditorID = "N_Cell2" };
        cell2.Temporary.Add(Ref("N_Lone", 19, 20, 21));
        m.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell, cell2] }],
        });
        using var g = new GameData(w.Dir);
        g.Open(World.Full);
        PluginWriter.Write(m, w.Dir, g, NoGap);
    }

    /// <summary>The test plugin overrides both cells unchanged and every ref: N_Nudge X +0.0004, N_Rot rotation Z
    /// +0.0005, N_Actor Y -0.0003, N_Lone Z +0.0002 (near-ITMs); N_Big Y +0.005 (over the threshold); N_Other X +0.0002
    /// and its scale set (another change); N_Same identical (an ITM). ONAM lists every temporary ref. Returns the path
    /// and each record's stored FormID by EditorID.</summary>
    internal static (string Path, Dictionary<string, uint> Ids) Build(World w, string file, PluginStyle style)
    {
        Master(w);
        using var g = new GameData(w.Dir);
        var b = g.Open(Base);
        var mod = Plugin.New("SfmNoise.esm", style, "test", "clean noise test plugin");
        var cells = b.EnumerateMajorRecords<ICellGetter>().Select(c => (Cell)c.DeepCopy()).ToList();
        foreach (var c in cells)
            foreach (var r in c.Temporary)
            {
                switch (r)
                {
                    case PlacedObject o when o.EditorID == "N_Nudge": o.Position = new P3Float(o.Position.X + 0.0004f, o.Position.Y, o.Position.Z); break;
                    case PlacedObject o when o.EditorID == "N_Rot": o.Rotation = new P3Float(o.Rotation.X, o.Rotation.Y, o.Rotation.Z + 0.0005f); break;
                    case PlacedObject o when o.EditorID == "N_Big": o.Position = new P3Float(o.Position.X, o.Position.Y + 0.005f, o.Position.Z); break;
                    case PlacedObject o when o.EditorID == "N_Other": o.Position = new P3Float(o.Position.X + 0.0002f, o.Position.Y, o.Position.Z); o.Scale = 1.5f; break;
                    case PlacedObject o when o.EditorID == "N_Lone": o.Position = new P3Float(o.Position.X, o.Position.Y, o.Position.Z + 0.0002f); break;
                    case PlacedNpc n when n.EditorID == "N_Actor": n.Position = new P3Float(n.Position.X, n.Position.Y - 0.0003f, n.Position.Z); break;
                }
            }
        mod.Cells.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [.. cells] }],
        });
        var dir = w.Sub("build-" + file);
        PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false, FixEffects = false, Masters = [ModKey.FromFileName(Base)] });
        var bytes = File.ReadAllBytes(Path.Combine(dir, "SfmNoise.esm"));
        var ids = new Dictionary<string, uint>();
        foreach (var r in PluginEdit.Layout(bytes).Records)
            if (Subrecords.Parse(PluginEdit.Body(bytes, r), out _).FirstOrDefault(f => f.Type == "EDID").Data is { } e)
                ids[System.Text.Encoding.UTF8.GetString(e).TrimEnd('\0')] = r.FormId;
        bytes = CleanHeaderTests.WithHeader(bytes, [.. new[] { "N_Nudge", "N_Rot", "N_Big", "N_Other", "N_Same", "N_Actor", "N_Lone" }.Select(n => ids[n]).Order()]);
        var final = Path.Combine(w.Dir, file + ".esm");
        File.WriteAllBytes(final, bytes);
        return (final, ids);
    }

    static MasterSet Open(World w)
    {
        var set = DataFolder.MastersFor(w.Dir);
        set.Open(Base);
        return set;
    }

    static readonly string[] Near = ["N_Actor", "N_Lone", "N_Nudge", "N_Rot"];

    // 1. with the option, the four near-ITMs go, each with its largest difference; the 0.005 nudge, the nudge with a
    // scale and the identical copy (an ITM, left to the ITM passes) stay. The ITM passes then take N_Same and the cell
    // N_Cell2, which the removal left empty and identical (the cascade).
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Noise_RemovesOnlyTheNearItms(PluginStyle style)
    {
        using var w = new World();
        var (path, ids) = Build(w, "noise-" + style, style);
        var input = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        using var set = Open(w);
        var r = Clean.RemoveNoise(input, name, set, remove: true);

        Assert.Equal(Near, r.Removed.Select(x => x.EditorId!).Order(StringComparer.Ordinal));
        Assert.Empty(r.Available);
        Assert.All(r.Removed, x => Assert.Equal(Base, x.Source));
        Assert.All(r.Removed, x => Assert.InRange(x.Largest, 1e-5, Clean.NoiseThreshold));
        var nudge = r.Removed.Single(x => x.EditorId == "N_Nudge");
        Assert.Equal("position X", nudge.Field);
        Assert.Equal(0.0004, nudge.Largest, 4);
        var rot = r.Removed.Single(x => x.EditorId == "N_Rot");
        Assert.Equal("rotation Z", rot.Field);
        Assert.Equal(0.0005, rot.Largest, 4);   // the raw radians are Mutagen's Rotation (no degrees), so the proof's threshold means the same
        Assert.Equal("ACHR", r.Removed.Single(x => x.EditorId == "N_Actor").Sig);

        var left = PluginEdit.Layout(r.Output).Records.Select(x => x.FormId).ToHashSet();
        foreach (var gone in Near) Assert.DoesNotContain(ids[gone], left);
        foreach (var stays in new[] { "N_Big", "N_Other", "N_Same", "N_Cell", "N_Cell2" }) Assert.Contains(ids[stays], left);

        var itm = Clean.RemoveItms(r.Output, name, set);
        Assert.Equal(["CELL", "REFR"], itm.Removed.Select(x => x.Sig).Order(StringComparer.Ordinal));
        var after = PluginEdit.Layout(itm.Output).Records.Select(x => x.FormId).ToHashSet();
        Assert.DoesNotContain(ids["N_Cell2"], after);
        Assert.DoesNotContain(ids["N_Same"], after);
        Assert.Contains(ids["N_Cell"], after);

        // a second run finds nothing
        var again = Clean.RemoveNoise(itm.Output, name, set, true);
        Assert.Empty(again.Removed);
        Assert.Same(itm.Output, again.Output);
    }

    // 2. without the option nothing changes: the bytes are the input's, and the near-ITMs are listed
    [Fact]
    public void Noise_OnlyWithItsOption()
    {
        using var w = new World();
        var (path, _) = Build(w, "noise-off", PluginStyle.Full);
        var input = File.ReadAllBytes(path);
        using var set = Open(w);
        var off = Clean.RemoveNoise(input, Path.GetFileName(path), set, remove: false);
        Assert.Same(input, off.Output);
        Assert.Empty(off.Removed);
        Assert.Equal(Near, off.Available.Select(x => x.EditorId!).Order(StringComparer.Ordinal));
    }

    // 3. the raw rule on its own: a float off by 0.005, NaN, a change past the six floats, and an equal-in-value DATA
    // (an ITM) are not noise
    [Fact]
    public void NoiseOnly_TheRawRule()
    {
        static byte[] Body(params float[] data)
        {
            var d = new byte[28];
            for (int i = 0; i < data.Length; i++) BitConverter.GetBytes(data[i]).CopyTo(d, i * 4);
            return PluginEdit.PackFields([("NAME", new byte[4]), ("DATA", d)]);
        }
        var master = Body(1, 2, 3, 0, 0, 0);
        Assert.Equal((0, 0.0004), Round(Clean.NoiseOnly(Body(1.0004f, 2, 3, 0, 0, 0), master)));
        Assert.Equal((5, 0.0009), Round(Clean.NoiseOnly(Body(1, 2, 3, 0, 0, 0.0009f), master)));
        Assert.Null(Clean.NoiseOnly(Body(1, 2.005f, 3, 0, 0, 0), master));
        Assert.Null(Clean.NoiseOnly(Body(1, 2, float.NaN, 0, 0, 0), master));
        Assert.Null(Clean.NoiseOnly(Body(1, 2, 3, 0, 0, 0, 1), master));   // the 7th float (past the position and rotation)
        Assert.Null(Clean.NoiseOnly(Body(1, 2, 3, -0f, 0, 0), master));    // -0 and 0: equal in value, an ITM
        Assert.Null(Clean.NoiseOnly(master, master));
        static (int, double)? Round((int Part, double Largest)? x) => x is { } v ? (v.Part, Math.Round(v.Largest, 4)) : null;
    }

    // ---- the proofs ----

    static (CleanProofOutcome Outcome, Dictionary<string, uint> Ids, string Keep, NoiseFix Noise) CleanAndProve(World w, string file, PluginStyle style, Func<byte[], byte[]>? corrupt = null, string? alsoClaim = null)
    {
        var (path, ids) = Build(w, file, style);
        var input = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        using var set = Open(w);
        var udr = Clean.UndeleteRefs(input, name, set);
        var rs = Clean.RestoreDeleted(udr.Output, name, set, false, false);
        var noise = Clean.RemoveNoise(rs.Output, name, set, true);
        if (alsoClaim != null) noise.Removed.Add(new CleanNoise("REFR", $"{ids[alsoClaim] & 0xFFFFFF:X6}:{Base}", alsoClaim, Base, "position Y", 0.0001));
        var itm = Clean.RemoveItms(noise.Output, name, set);
        var mast = Clean.DropUnusedMasters(itm.Output, name, set);
        var h = Clean.FixHeader(input, mast.Output, name, set);
        var claims = CleanProof.Claims(path, itm, mast, set, udr, rs, noise);
        var keep = Path.Combine(w.Sub("out-" + file), name);
        EditProof.CorruptForTest = corrupt;
        try { return (CleanProof.Prove(path, h.Output, claims, w.Dir, [w.Dir], dataIsOwnFolder: true, keep), ids, keep, noise); }
        finally { EditProof.CorruptForTest = null; }
    }

    static string Shown(CleanProofOutcome o) => string.Join("\n", o.Proof.Select(p => $"{p.Name}: {p.Passed} {p.Reason}"));

    static byte[] Drop(byte[] b, uint id) => PluginEdit.Rewrite(b, b[..(24 + (int)Bytes.U32(b, 4))], (rec, _) => rec.FormId == id ? PluginEdit.RecordChange.Dropped(rec.FormId) : null);

    // 4. the whole run passes the three proofs on every style and is kept; the removed near-ITMs leave ONAM
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Proofs_PassOnANoiseCleanedPlugin(PluginStyle style)
    {
        using var w = new World();
        var (o, ids, keep, noise) = CleanAndProve(w, "proof-" + style, style);
        Assert.True(o.Failed == null, Shown(o));
        Assert.True(o.Kept);
        Assert.Equal(4, noise.Removed.Count);
        var onam = CleanHeaderTests.Onam(File.ReadAllBytes(keep));
        foreach (var gone in Near.Append("N_Same")) Assert.DoesNotContain(ids[gone], onam);
        Assert.Contains(ids["N_Big"], onam);
    }

    // 5. bad writes fail the diff proof and nothing is kept: the 0.005 nudge claimed as noise and dropped (the second
    // reader refuses it), and a record no fix names dropped
    [Fact]
    public void Proofs_FailWhenABigNudgeIsClaimedAsNoise()
    {
        using var w = new World();
        uint big;
        using (var w0 = new World()) big = Build(w0, "ids", PluginStyle.Full).Ids["N_Big"];
        var (o, _, keep, _) = CleanAndProve(w, "bad-big", PluginStyle.Full, b => Drop(b, big), alsoClaim: "N_Big");
        Assert.False(o.Kept);
        Assert.False(File.Exists(keep));
        var diff = o.Proof.Single(p => p.Name == "diff");
        Assert.False(diff.Passed, Shown(o));
        Assert.Contains("was removed as a near-ITM, but its position Y differs from its master version's by 0.005", diff.Reason);
    }

    [Fact]
    public void Proofs_FailWhenAnUnnamedRecordGoes()
    {
        using var w = new World();
        uint other;
        using (var w0 = new World()) other = Build(w0, "ids", PluginStyle.Full).Ids["N_Other"];
        var (o, _, keep, _) = CleanAndProve(w, "bad-other", PluginStyle.Full, b => Drop(b, other));
        Assert.False(o.Kept);
        Assert.False(File.Exists(keep));
        var diff = o.Proof.Single(p => p.Name == "diff");
        Assert.False(diff.Passed, Shown(o));
        Assert.Contains("a record is gone from the new file that no fix removes", diff.Reason);
    }

    // 6. the second reader refuses a claim it can't prove: the nudge with a scale (another field differs) and the
    // 0.005 nudge (over the threshold)
    [Theory]
    [InlineData("N_Other", "differs from its master version in Scale")]
    [InlineData("N_Big", "position Y differs")]
    public void Reprove_RefusesABadClaim(string eid, string expected)
    {
        using var w = new World();
        var (path, ids) = Build(w, "reprove-" + eid, PluginStyle.Full);
        using var set = Open(w);
        var key = DiffFields.KeyOf(new FormKey(ModKey.FromFileName(Base), ids[eid] & 0xFFFFFF), ModKey.FromFileName(Path.GetFileName(path)));
        var why = CleanProof.ReproveNoise(path, new Dictionary<RecKey, string> { [key] = CleanProof.NearItm }, set);
        Assert.NotNull(why);
        Assert.Contains(expected, why);
        // and accepts a real near-ITM
        var ok = DiffFields.KeyOf(new FormKey(ModKey.FromFileName(Base), ids["N_Rot"] & 0xFFFFFF), ModKey.FromFileName(Path.GetFileName(path)));
        Assert.Null(CleanProof.ReproveNoise(path, new Dictionary<RecKey, string> { [ok] = CleanProof.NearItm }, set));
    }

    // 7. the command: without the option the near-ITMs stay and the console says --remove-noise would remove them; with
    // it they go, every proof passes, the plugin is kept, and --json lists each with its largest difference
    [Fact]
    public void Command_RemovesNoiseOnlyWhenAsked()
    {
        using var w = new World();
        using var outs = new World();   // the made-up Starfield.esm makes w.Dir a game folder, which clean never writes to
        var (path, ids) = Build(w, "cmd", PluginStyle.Full);
        var o1 = new StringWriter(); var e1 = new StringWriter();
        var x1 = CleanCommand.Run([path, "--data", w.Dir, "--quiet", "--out", outs.Sub("plain")], "0.0.0", "", o1, e1);
        Assert.True(x1 == 0, o1.ToString() + e1.ToString());
        Assert.Contains("not changed: 4 near-ITMs (1 ACHR, 3 REFR) whose position or rotation is off by under 0.001 from the master; --remove-noise removes them", o1.ToString());
        var kept1 = PluginEdit.Layout(File.ReadAllBytes(Path.Combine(outs.Dir, "plain", "cmd.esm"))).Records.Select(r => r.FormId).ToHashSet();
        foreach (var stays in Near) Assert.Contains(ids[stays], kept1);

        var o2 = new StringWriter(); var e2 = new StringWriter();
        var x2 = CleanCommand.Run([path, "--data", w.Dir, "--quiet", "--out", outs.Sub("noise"), "--remove-noise"], "0.0.0", "", o2, e2);
        Assert.True(x2 == 0, o2.ToString() + e2.ToString());
        Assert.Contains("near-ITMs removed (position or rotation off by under 0.001; the master's version wins again): 4 (1 ACHR, 3 REFR)", o2.ToString());
        Assert.Contains("(N_Nudge): position X off by 0.0004", o2.ToString());
        Assert.DoesNotContain("FAILED", o2.ToString());
        var kept2 = PluginEdit.Layout(File.ReadAllBytes(Path.Combine(outs.Dir, "noise", "cmd.esm"))).Records.Select(r => r.FormId).ToHashSet();
        foreach (var gone in Near) Assert.DoesNotContain(ids[gone], kept2);
        Assert.Contains(ids["N_Big"], kept2);

        var o3 = new StringWriter(); var e3 = new StringWriter();
        var x3 = CleanCommand.Run([path, "--data", w.Dir, "--json", "--preview", "--out", outs.Sub("json"), "--remove-noise"], "0.0.0", "", o3, e3);
        Assert.True(x3 == 0, o3.ToString() + e3.ToString());
        using var doc = System.Text.Json.JsonDocument.Parse(o3.ToString());
        var noise = doc.RootElement.GetProperty("plugins")[0].GetProperty("noise");
        Assert.Equal(4, noise.GetProperty("removed").GetArrayLength());
        Assert.Contains(noise.GetProperty("removed").EnumerateArray(), x => x.GetProperty("editorId").GetString() == "N_Rot" && x.GetProperty("field").GetString() == "rotation Z");
    }
}
