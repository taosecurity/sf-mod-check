// `clean` (0.34.0), plan step B2: the proofs (CleanProof; NOTES.md "## 0.34.0 (unreleased): clean" > "(f)" > "Proofs").
// The plugins are CleanHeaderTests' made-up ones (World plus two made-up masters; no game data), cleaned with fixes 1, 3
// and 4 in order. A clean run passes all three proofs and is kept; each proof fails on a deliberate bad write through
// EditProof.CorruptForTest, as edit's tests do, and nothing is kept or left behind then. CleanProof, CleanClaims and
// DiffAllowance are new in 0.34.0, so these tests don't build on the code before it.
using System.Buffers.Binary;
using BuildKit;
using Xunit;

namespace SfModCheck.Tests;

public class CleanProofTests
{
    sealed record Cleaned(string Input, byte[] Output, CleanClaims Claims, MasterFix Masters, string Keep, uint Refr);

    /// <summary>Builds the plugin (its ONAM listing the cell's first ref), cleans it with fixes 1, 3 and 4, and gives
    /// what the proof needs. The masters are opened again by the proof run, so they are closed here.</summary>
    static Cleaned Clean(World w, string file, PluginStyle style, bool moveRef = false)
    {
        var path = CleanHeaderTests.Build(w, file, style, CleanHeaderTests.Five, moveRef: moveRef);
        var built = File.ReadAllBytes(path);
        var refr = CleanHeaderTests.StoredId(built, "REFR");
        var input = CleanHeaderTests.WithHeader(built, [refr]);
        File.WriteAllBytes(path, input);
        var name = Path.GetFileName(path);
        var set = CleanHeaderTests.Open(w, CleanHeaderTests.Five);
        var itm = SfModCheck.Clean.RemoveItms(input, name, set);
        var mast = SfModCheck.Clean.DropUnusedMasters(itm.Output, name, set);
        var h = SfModCheck.Clean.FixHeader(input, mast.Output, name, set);
        var claims = CleanProof.Claims(path, itm, mast, set);
        sets.Add(set);
        return new(path, h.Output, claims, mast, Path.Combine(w.Sub("out-" + file), name), refr);
    }

    // the master sets stay open until the test ends (the re-proof reads them)
    [ThreadStatic] static List<MasterSet>? setsField;
    static List<MasterSet> sets => setsField ??= [];

    static CleanProofOutcome Prove(World w, Cleaned c, Func<byte[], byte[]>? corrupt = null, bool preview = false)
    {
        EditProof.CorruptForTest = corrupt;
        try { return CleanProof.Prove(c.Input, c.Output, c.Claims, w.Dir, [w.Dir], dataIsOwnFolder: true, preview ? null : c.Keep); }
        finally
        {
            EditProof.CorruptForTest = null;
            foreach (var s in sets) s.Dispose();
            sets.Clear();
        }
    }

    static string Shown(CleanProofOutcome o) => string.Join("\n", o.Proof.Select(p => $"{p.Name}: {p.Passed} {p.Reason}"));

    /// <summary>The proof failed by name, nothing was kept, and no temporary file or folder is left beside the output.</summary>
    static ProofResult Failed(CleanProofOutcome o, Cleaned c, string proof)
    {
        Assert.False(o.Kept);
        Assert.False(File.Exists(c.Keep));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(c.Keep)!));
        var p = o.Proof.Single(x => x.Name == proof);
        Assert.False(p.Passed, Shown(o));
        return p;
    }

    static byte[] Hedr(byte[] b, Action<byte[]> edit) => Bytes.RewriteHeader(b, f =>
    {
        var i = f.FindIndex(x => x.Type == "HEDR");
        var d = (byte[])f[i].Data.Clone();
        edit(d);
        f[i] = ("HEDR", d);
    });

    // 1. a clean run (ITMs removed, four masters dropped and renumbered, HEDR and ONAM set) passes all three proofs and
    // is kept as written; --preview proves the same and keeps nothing
    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Medium)]
    [InlineData(PluginStyle.Light)]
    public void Proofs_PassOnACleanedPlugin(PluginStyle style)
    {
        using var w = new World();
        var c = Clean(w, "ok-" + style, style);
        Assert.Equal([World.Full, World.Medium, World.Light, CleanHeaderTests.Spare], c.Masters.Dropped);
        Assert.Contains(c.Claims.Diff.Removed.Values, v => v == "ITM");
        var o = Prove(w, c);
        Assert.True(o.Kept, Shown(o));
        Assert.Equal(["diff", "gap", "check"], o.Proof.Select(p => p.Name));
        Assert.All(o.Proof, p => Assert.True(p.Passed, p.Reason));
        Assert.Contains("removed (each re-proved)", o.Proof[0].Reason);
        Assert.Equal(c.Output, File.ReadAllBytes(c.Keep));
        Assert.Equal(["ok-" + style + ".esm"], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(c.Keep)!).Select(Path.GetFileName));

        var p2 = Clean(w, "preview-" + style, style);
        var pv = Prove(w, p2, preview: true);
        Assert.False(pv.Kept);
        Assert.All(pv.Proof, p => Assert.True(p.Passed, p.Reason));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(p2.Keep)!));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetTempPath(), Path.GetFileName(p2.Input) + ".tmp-*"));
    }

    // 2. diff: one byte of an untouched record changed (SFM_Keyword -> SFM_Keywore)
    [Fact]
    public void Diff_CatchesAChangedRecord()
    {
        using var w = new World();
        var c = Clean(w, "bytes", PluginStyle.Full);
        var o = Prove(w, c, bytes =>
        {
            var at = Enumerable.Range(0, bytes.Length - 12).First(i => bytes.AsSpan(i, 12).SequenceEqual("SFM_Keyword\0"u8));
            bytes[at + 10] = (byte)'e';
            return bytes;
        });
        var p = Failed(o, c, "diff");
        Assert.Contains("KYWD", p.Reason);
        Assert.Contains("no fix touches it", p.Reason);
    }

    /// <summary>The bytes without the KYWD override renamed CB_KeywordRenamed (a record no fix removes).</summary>
    static byte[] DropRenamed(byte[] bytes) =>
        PluginEdit.Rewrite(bytes, bytes[..(24 + (int)Bytes.U32(bytes, 4))], (rec, body) =>
            rec.Sig == "KYWD" && body.Span.IndexOf("CB_KeywordRenamed"u8) >= 0 ? PluginEdit.RecordChange.Dropped(rec.FormId) : null);

    // 3. diff: a record no fix removes is gone; an ITM the fixes removed is written back (the input as it was)
    [Fact]
    public void Diff_CatchesTheWrongRecordsGone()
    {
        using var w = new World();
        var c = Clean(w, "gone", PluginStyle.Full);
        var p = Failed(Prove(w, c, DropRenamed), c, "diff");
        Assert.Contains("a record is gone from the new file that no fix removes", p.Reason);
        Assert.Contains("CB_KeywordRenamed", p.Reason);

        var c2 = Clean(w, "back", PluginStyle.Full);
        var before = File.ReadAllBytes(c2.Input);
        var o = Prove(w, c2, _ => (byte[])before.Clone());
        p = Failed(o, c2, "diff");
        Assert.Contains("is still a master of the new file", p.Reason);
        // check sees the ITMs that are back
        Assert.Contains("ITM", Failed(o, c2, "check").Reason);
    }

    // 4. diff: a removed record is re-proved from the input's bytes: a changed override claimed as an ITM (and dropped)
    // is caught by the second reader, which names the field
    [Fact]
    public void Diff_ReprovesEachRemovedRecord()
    {
        using var w = new World();
        var c = Clean(w, "reprove", PluginStyle.Full);
        uint local;
        using (var g = new GameData(w.Dir)) local = g.Open(CleanHeaderTests.Base).Keywords.Single().FormKey.ID;
        c.Claims.Diff.Removed[new RecKey(CleanHeaderTests.Base.ToLowerInvariant(), local)] = "ITM";
        var p = Failed(Prove(w, c, DropRenamed), c, "diff");
        Assert.Contains("CB_KeywordRenamed", p.Reason);
        Assert.Contains("was removed as an ITM, but it differs from its master version in", p.Reason);
        Assert.Contains("EditorID", p.Reason);
    }

    // 5. diff: the header. A wrong HEDR count, the removed ref's ONAM entry put back, and a lowered next ID (which check
    // also warns about)
    [Fact]
    public void Diff_ChecksTheHeader()
    {
        using var w = new World();
        var c = Clean(w, "count", PluginStyle.Full);
        var p = Failed(Prove(w, c, b => Hedr(b, d => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(4)) + 1))), c, "diff");
        Assert.Contains("HEDR record count", p.Reason);

        var c2 = Clean(w, "onam", PluginStyle.Full);
        var back = c2.Masters.Remap!(c2.Refr);
        Assert.Empty(CleanHeaderTests.Onam(c2.Output));
        p = Failed(Prove(w, c2, b => Bytes.RewriteHeader(b, f => f.Add(("ONAM", BitConverter.GetBytes(back))))), c2, "diff");
        Assert.Contains("fields besides the masters", p.Reason);

        var c3 = Clean(w, "next", PluginStyle.Full);
        Assert.True(CleanHeaderTests.Next(c3.Output) > 0x801);
        var o = Prove(w, c3, b => Hedr(b, d => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(8), 0x801)));
        Assert.Contains("isn't a raise", Failed(o, c3, "diff").Reason);
        var ck = Failed(o, c3, "check");
        Assert.Contains("WARNING (header)", ck.Reason);
        Assert.Contains("next FormID", ck.Reason);
    }

    // 6. gap: a kept override of a full master's temporary ref (moved, so not an ITM) loses its ONAM entry
    [Fact]
    public void Gap_CatchesALostOnamEntry()
    {
        using var w = new World();
        var c = Clean(w, "gap", PluginStyle.Full, moveRef: true);
        Assert.DoesNotContain(c.Claims.Diff.Removed.Keys, k => k.File == CleanHeaderTests.Base.ToLowerInvariant());
        Assert.NotEmpty(CleanHeaderTests.Onam(c.Output));
        var p = Failed(Prove(w, c, b => Bytes.RewriteHeader(b, f => f.RemoveAll(x => x.Type == "ONAM"))), c, "gap");
        Assert.Contains("ONAM", p.Reason);
    }
}
