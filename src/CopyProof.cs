// The proofs of `sf-mod-check copy` (0.37.0): the new plugin is kept only when all three pass.
//   copies - it holds the chosen records, their parents and nothing else, each in the groups it has in the donor; each equals
//            the donor's but for the numbers of its links, which a second reader (IdRecode, and Mutagen's view of both files)
//            reads as the same records, and but for the fields a worldspace is copied without; and the header's ONAM and
//            interior cell count (INCC) match the records;
//   gap    - no gap error or warning that the donor doesn't have;
//   check  - no check ERROR (assets left out) that the donor doesn't have.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

static class CopyProof
{
    internal static void Prove(CopyOutcome outcome, string donorPath, string tmp, LinkPlaces.Source donor, List<string> folders, string dataDir, bool dataIsOwnFolder)
    {
        var (name, outName) = (Path.GetFileName(donorPath), Path.GetFileName(tmp));
        var masterDirs = folders.SkipLast(1).ToList();   // check adds the Data folder itself
        if (masterDirs.Count == 0) masterDirs = folders;
        var find = EditProof.MasterFinder(folders);
        Style StyleOf(string file) => RawHeader.Read(file.Equals(name, StringComparison.OrdinalIgnoreCase) ? donorPath : find(file)!)!.Style;
        var recode = new Lazy<IdRecode>(() =>
        {
            var (style, masters, _, _) = PluginEdit.Layout(File.ReadAllBytes(tmp));
            return new IdRecode(donor.Ids, new IdMap(outName, style, masters.Select(m => (m, StyleOf(m)))), StyleOf);
        });
        outcome.Proof.Add(EditProof.Guard("copies", () => Copies(outcome.Copied, donorPath, tmp, donor, folders, recode.Value)));
        // the donor's messages name records by its own numbers
        uint Remap(uint number) => recode.Value.Recode(number) ?? number;
        outcome.Proof.Add(EditProof.Guard("gap", () => EditProof.GapProof(GapCheck.Check(donorPath, folders), tmp, folders, name, outName, Remap)));
        outcome.Proof.Add(EditProof.Guard("check", () => EditProof.CheckProof(EditProof.CheckErrors(donorPath, dataDir, masterDirs, dataIsOwnFolder),
            tmp, dataDir, dataIsOwnFolder, masterDirs, name, outName, Remap)));
    }

    static ProofResult Copies(List<CopiedRecord> copied, string donorPath, string tmp, LinkPlaces.Source donor, List<string> folders, IdRecode recode)
    {
        static ProofResult Bad(string why) => new("copies", false, why);
        var (was, now) = (File.ReadAllBytes(donorPath), File.ReadAllBytes(tmp));
        var (_, _, headerSize, records) = PluginEdit.Layout(now);
        if (BitConverter.ToUInt32(now, 24 + 6 + 4) is var count && count != Clean.CountItems(now, 24 + headerSize)) return Bad($"the header counts {count} records and groups, and the file holds {Clean.CountItems(now, 24 + headerSize)}");
        if (records.Count != copied.Count) return Bad($"the new file holds {records.Count} records, not the {copied.Count} chosen");
        if (HeaderProblem(now, headerSize, tmp) is { } wrong) return Bad(wrong);
        var (oldGroups, newGroups) = (Groups(donorPath, copied.Select(c => c.Rec.Offset).ToHashSet()), Groups(tmp));
        var byId = records.GroupBy(r => r.FormId).ToDictionary(g => g.Key, g => g.First());
        foreach (var c in copied)
        {
            if (recode.Recode(c.Rec.FormId) is not { } id || !byId.TryGetValue(id, out var r) || r.Sig != c.Rec.Sig) return Bad($"{c.Shown} isn't in the new file");
            if (r.Flags != c.Rec.Flags || !was.AsSpan((int)c.Rec.Offset + 16, 8).SequenceEqual(now.AsSpan((int)r.Offset + 16, 8))) return Bad($"{c.Shown}'s record header differs from the original's");
            var (from, to) = (oldGroups[c.Rec.Offset], newGroups[r.Offset]);
            if (from.Count != to.Count || !from.Zip(to).All(g => g.First.Type == g.Second.Type
                    && (PluginEdit.FormIdGroups.Contains(g.First.Type) ? recode.Recode(g.First.Label) : g.First.Label) == g.Second.Label))
                return Bad($"{c.Shown} isn't in the same groups as in the original");
            var (a, b) = (Subrecords.Parse(PluginEdit.Body(was, c.Rec), out _), Subrecords.Parse(PluginEdit.Body(now, r), out var why));
            if (CopyRecords.LeftOutOf(r.Sig) is { } without) a.RemoveAll(f => without.Contains(f.Type));
            if (why != null || a.Count != b.Count) return Bad($"{c.Shown} has {b.Count} fields, the original {a.Count}");
            for (int i = 0; i < a.Count; i++)
                if (a[i].Type != b[i].Type || !CleanRenumber.OnlyRenumbered(a[i].Data, b[i].Data, recode))
                    return Bad($"{c.Shown}'s {SafeText.OneLine(a[i].Type)} field differs from the original in more than the numbers of its links");
        }

        // the same through Mutagen, which reads each file's numbers by its own master list
        var copy = LinkPlaces.Open(tmp, [Path.GetDirectoryName(tmp)!, .. folders]);
        var keys = copied.Select(c => c.Key).ToHashSet();
        copy.Load(keys.ToList());
        using var game = new BuildKit.GameData(folders[^1], folders.SkipLast(1));
        foreach (var m in donor.Masters) game.Open(m);
        using var donorMod = game.OpenPlugin(donorPath);
        game.Open(donor.Name);
        using var copyMod = game.OpenPlugin(tmp);
        Dictionary<FormKey, IMajorRecordGetter> Read(IModGetter mod) => mod.EnumerateMajorRecords().Where(r => keys.Contains(r.FormKey)).ToDictionary(r => r.FormKey);
        var (old, made) = (Read(donorMod), Read(copyMod));
        foreach (var c in copied)
        {
            if (!old.TryGetValue(c.Key, out var a) || !made.TryGetValue(c.Key, out var b)) return Bad($"Mutagen doesn't find {c.Shown} in {(old.ContainsKey(c.Key) ? "the new file" : "the original")}");
            // a worldspace's RNAM lists objects; CopyOf leaves it out
            static List<FormKey> Links(IMajorRecordGetter r) => (r is IWorldspaceGetter ? PatchCommand.CopyOf(r) : r).EnumerateFormLinks(iterateNestedRecords: false).Select(l => l.FormKey).ToList();
            if (!Links(a).SequenceEqual(Links(b))) return Bad($"{c.Shown} links to other records in the new file");
            // a link Mutagen doesn't know is a number or bytes to it, which rightly differ
            if (!c.Unlisted && DiffFields.Differ(a, b) is { Count: > 0 } fields) return Bad($"{c.Shown} reads otherwise in {string.Join(", ", fields)}");
            foreach (var p in c.Links)
            {
                var (sig, data) = copy.Records[c.Key].Fields[p.Field];
                if (recode.Recode(p.Number) != BitConverter.ToUInt32(data, p.At)) return Bad($"{c.Shown}'s {SafeText.OneLine(sig)} field links to another record in the new file");
            }
            if (ItmFields.Between(a, donor, b, copy, onePlugin: false) is { Count: > 0 } stored) return Bad($"{c.Shown} differs in {string.Join(", ", stored.Select(s => SafeText.OneLine(s.Sig)))}");
        }
        return new("copies", true, $"the new file holds the {copied.Count} record{(copied.Count == 1 ? "" : "s")} and nothing else, each equal to the original but for the numbers of its links ({copied.Sum(c => c.Renumbered)})");
    }

    /// <summary>What the header says otherwise than the records: ONAM names each navmesh, topic, line, scene, branch and
    /// temporary reference of a full or medium master once, told by its group and not by its flag, and INCC counts the interior cells.</summary>
    static string? HeaderProblem(byte[] now, uint headerSize, string tmp)
    {
        var fields = Subrecords.Parse(now.AsSpan(24, (int)headerSize), out _);
        var listed = fields.Where(f => f.Type == "ONAM").SelectMany(f => Enumerable.Range(0, f.Data.Length / 4).Select(i => BitConverter.ToUInt32(f.Data, i * 4))).ToList();
        var (needed, interiors) = (new HashSet<uint>(), 0u);
        Walk(tmp, (r, groups) =>
        {
            var type = groups.First().Type;
            if (type == 3) interiors++;
            if (type is 7 or 9 or 10 && CopyRecords.StyleOf(r.FormId) != Style.Light) needed.Add(r.FormId);
        });
        if (listed.Count != needed.Count || !needed.SetEquals(listed)) return $"the header's ONAM lists {listed.Count} records, and the file holds {needed.Count} that belong in it";
        var incc = fields.Where(f => f.Type == "INCC").Select(f => BitConverter.ToUInt32(f.Data)).SingleOrDefault();
        return incc == interiors ? null : $"the header counts {incc} interior cells, and the file holds {interiors}";
    }

    /// <summary>The groups each record sits in, by the record's place in the file.</summary>
    static Dictionary<long, List<(int Type, uint Label)>> Groups(string path, HashSet<long>? which = null)
    {
        var found = new Dictionary<long, List<(int Type, uint Label)>>();
        Walk(path, (r, groups) => { if (which?.Contains(r.Offset) != false) found[r.Offset] = groups.ToList(); });
        return found;
    }

    static void Walk(string path, Action<RawRecord, IEnumerable<(int Type, uint Label)>> each)
    {
        using var f = new RawFile(path);
        var walker = new RawWalker(f, deep: false, (_, _, _) => { });
        walker.OnRecord = r => each(r, walker.CurrentGroups.Select(g => (g.Type, g.Label)));
        walker.Walk();
    }
}
