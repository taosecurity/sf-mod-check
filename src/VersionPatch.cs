// `sf-mod-check version-patch` (0.44.0): what a new version of a plugin changes, as a patch that loads after the old version.
// `diff` says which records the new version changed or added (RecordIndex, PluginDiff, DiffFields), and `copy` carries them as they are stored
// (CopyRecords). This file says which of them a patch can't hold, and proves the whole: the old version and the written patch, against the new one.
// A record that the new version added keeps its number, which is in the old plugin's range (an injected record), so each link to it stays right.
// The official SFBGS050.esm holds such records in the range of sfbgs00d.esm. A number that names another type of record in the old version is refused.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>A record whose state with the patch isn't the new version's, and why.</summary>
/// <param name="Kind">lost (only the old version has it), left out (the patch doesn't have it), or partly (it keeps some of the old version's fields)</param>
sealed record PatchLimit(string Kind, string Sig, string? EditorId, FormKey Key, string Why)
{
    public const string Lost = "lost", LeftOut = "left out", Partly = "partly";
    public string Shown => CopyRecords.Shown(Sig, EditorId, Key);
}

sealed class VersionPatchOutcome
{
    public required string New { get; init; }
    public required CopyOutcome Copy { get; init; }
    /// <summary>The records that only the new version has. Every other one that is copied, and isn't brought along, changed.</summary>
    public required IReadOnlySet<FormKey> Added { get; init; }
    /// <summary>The overrides that are the same in both versions and are in the patch because the new version has a new master.</summary>
    public required IReadOnlySet<FormKey> Again { get; init; }
    public required List<PatchLimit> Limits { get; init; }
    public required List<string> Warnings { get; init; }
}

static class VersionPatch
{
    const string Command = VersionPatchCommand.Name;

    /// <summary>One version: its path, and the plugin as `diff` and as `copy` read it.</summary>
    sealed class Version
    {
        public readonly string Path;
        public readonly RecordIndex Index;
        readonly string self;
        /// <summary>The record whose group holds each record: its cell, worldspace, topic or quest.</summary>
        public readonly Dictionary<RecKey, RecKey?> Parents;

        public Version(string path, RecordIndex index)
        {
            (Path, Index, self) = (path, index, System.IO.Path.GetFileName(path));
            Parents = ParentsOf(path, index);
        }

        public FormKey Key(RecKey key) => new(ModKey.FromFileName(key.Own ? self : Index.Header.Masters.First(m => m.Equals(key.File, StringComparison.OrdinalIgnoreCase))), key.Local);
        public string Shown(RecKey key) => CopyRecords.Shown(Index.Records[key].Sig, Index.Records[key].EditorId, Key(key));
        public PatchLimit Limit(string kind, RecKey key, string why) => new(kind, Index.Records[key].Sig, Index.Records[key].EditorId, Key(key), why);
        public List<(string Type, byte[] Data)> Fields(RecKey key)
        {
            using var f = new RawFile(Path);
            var r = Index.Records[key];
            return Subrecords.Parse(PluginEdit.Body(f, new(r.Sig, r.Flags, r.FormId, r.Offset, BitConverter.ToUInt32(f.Span(r.Offset + 4, 4)), 0)), out _);
        }
    }

    static Dictionary<RecKey, RecKey?> ParentsOf(string path, RecordIndex index)
    {
        var parents = new Dictionary<RecKey, RecKey?>();
        using var f = new RawFile(path);
        var walker = new RawWalker(f, deep: false, (_, _, _) => { });
        walker.OnRecord = r => parents.TryAdd(index.KeyOf(r.FormId, out _),
            walker.CurrentGroups.Where(g => PluginEdit.ChildGroups.Contains(g.Type)).Select(g => (RecKey?)index.KeyOf(g.Label, out _)).FirstOrDefault());
        walker.Walk();
        return parents;
    }

    /// <summary>Writes the patch at outPath, which stays only when every proof passes. Throws EditRefusedException for a refusal (nothing is written then).</summary>
    /// <param name="tell">gets a line before a step that can take long</param>
    public static VersionPatchOutcome Run(string oldPath, string newPath, string? outPath, string dataDir, IReadOnlyList<string> mastersDirs, bool dataIsOwnFolder, Action<string>? tell)
    {
        var (oldFull, newFull) = (EditProof.CheckInput(oldPath, Command), EditProof.CheckInput(newPath, Command));
        _ = EditProof.CheckOut(outPath, EditCommand.SafeFullPath(outPath ?? "").Equals(oldFull, StringComparison.OrdinalIgnoreCase) ? oldFull : newFull, Command);
        var name = Path.GetFileName(newFull);
        var shown = SafeText.OneLine(name);
        if (!Path.GetFileName(oldFull).Equals(name, StringComparison.OrdinalIgnoreCase))
            throw new EditRefusedException($"{SafeText.OneLine(Path.GetFileName(oldFull))} and {shown} have different file names, so they aren't two versions of one plugin. The patch needs the name the game loads the old version by.",
                "Give both files that name, each in a folder of its own.");
        string ReadFrom(string full)
        {
            var path = dataIsOwnFolder ? full : DataFolder.CopyPath(full, dataDir);
            DataFolder.RefuseOldCopy(path, Command);
            return path;
        }
        var (oldFrom, newFrom) = (ReadFrom(oldFull), ReadFrom(newFull));
        var pluginDir = dataIsOwnFolder ? dataDir : DataFolder.Plugins(dataDir);
        var (oldDir, newDir) = (Path.GetDirectoryName(oldFrom)!, Path.GetDirectoryName(newFrom)!);
        var find = EditProof.MasterFinder(EditProof.MasterDirs(newFrom, [.. mastersDirs, newDir, oldDir], pluginDir));
        Version Read(string path)
        {
            var header = RawHeader.Read(path) ?? throw new EditRefusedException($"{SafeText.OneLine(path)} isn't a plugin: it doesn't start with a TES4 header.", "Download that version again.");
            CopyRecords.RefusePlugin(name, header.Masters, find);
            if ((header.Flags & Flags.Localized) != 0)
                throw new EditRefusedException($"{SafeText.OneLine(path)} is localized: its texts are in string files, so a text that changed isn't in its records.",
                    "Use `sf-mod-check diff` to see what changed, and `sf-mod-check copy` for the records you want. Its copies hold the English texts.");
            var index = RecordIndex.Build(path, m => Header(find(m)), out var error) ?? throw new EditRefusedException(SafeText.OneLine(error), "Use a whole copy of that version.");
            if (index.Duplicates + index.PastEnd + index.Unpackable > 0)
                throw new EditRefusedException($"{SafeText.OneLine(path)} holds {(index.Duplicates > 0 ? "a record twice" : index.PastEnd > 0 ? "a record whose number is past the end of its master list" : "a compressed record that can't be unpacked")}, so its records can't be compared safely.",
                    $"Run `sf-mod-check check` on that version: it names the record.");
            return new(path, index);
        }
        var (was, now) = (Read(oldFrom), Read(newFrom));
        RefuseNumbers(was, now, shown);

        tell?.Invoke($"comparing the two versions ({was.Index.Records.Count:N0} and {now.Index.Records.Count:N0} records)...");
        var diff = PluginDiff.Compare(was.Index, now.Index);
        DiffFields.Apply(diff, name, newMaster: find, links: true, tell: tell);
        if (NotCompared(diff) is { } unknown) throw new EditRefusedException($"the two versions of {shown} can't be compared: {unknown}", "Use the new version itself.");
        RefuseStrangers(was, now, diff, shown);
        var added = now.Index.Records.Keys.Where(k => !was.Index.Records.ContainsKey(k)).ToHashSet();
        RefuseMoved(was, now, added, shown);

        // an override that is the same in both versions loses to a new master that the game loads after the old version
        var newMasters = NewMasters(was, now);
        bool IsMap(RecKey k) => now.Index.Records[k].Sig == "NAVI";
        var changed = diff.Changed.Select(c => c.Key).ToHashSet();
        var again = newMasters.Count == 0 ? [] : now.Index.Records.Keys.Where(k => !k.Own && !IsMap(k) && !added.Contains(k) && !changed.Contains(k)).ToHashSet();
        var limits = was.Index.Records.Keys.Where(k => !now.Index.Records.ContainsKey(k)).Select(k => was.Limit(PatchLimit.Lost, k,
            k.Own ? "the new version doesn't have it, and a patch can't take a record out" : "the new version doesn't change this record any more, and a patch can't take the old version's change out")).ToList();
        foreach (var k in changed.Where(k => !IsMap(k)))
            if (Keeps(was, now, k) is { } why) limits.Add(now.Limit(PatchLimit.Partly, k, why));
        foreach (var k in now.Index.Records.Keys.Where(k => IsMap(k) && (changed.Contains(k) || added.Contains(k) || newMasters.Count > 0 && !k.Own)))
            limits.Add(now.Limit(PatchLimit.LeftOut, k, "it is the game's navmesh map, which only the Creation Kit can make: open the patch there and save it if a navmesh changed"));

        var chosen = now.Index.Records.Keys.Where(k => !IsMap(k) && (changed.Contains(k) || added.Contains(k) || again.Contains(k))).ToList();
        if (chosen.Count == 0)
            throw new EditRefusedException(limits.Count == 0 ? $"the two versions of {shown} hold the same records, so there is nothing to patch."
                : $"the new version of {shown} changes nothing that a patch can hold. It differs only in {(limits.Count == 1 ? "" : $"{limits.Count} records, such as ")}{limits[0].Shown}: {limits[0].Why}.", "Use the new version itself.");
        Log.Write($"{Command}: {changed.Count} record(s) changed, {added.Count} added, {diff.Noise.Count} differ only in how they are stored; {limits.Count} limit(s); new masters: {string.Join(", ", newMasters)}");

        var (addedKeys, left) = (added.Select(now.Key).ToHashSet(), new HashSet<FormKey>());
        void LeftOut(CopyOutcome o)
        {
            foreach (var (r, why) in o.LeftOut.Where(l => left.Add(l.Record.Key)))
            {
                if (addedKeys.Contains(r.Key))
                    throw new EditRefusedException($"the new version adds {r.Shown}, which can't go into a patch: {why}. Other records can link to it, and those links would point to nothing.", "Use the new version itself.");
                limits.Add(new(PatchLimit.LeftOut, r.Rec.Sig, r.EditorId, r.Key, why));
            }
            limits.RemoveAll(l => l.Kind == PatchLimit.Partly && left.Contains(l.Key));   // a record that isn't in the patch isn't there in part
        }
        var copy = CopyRecords.Run(newFull, outPath, [.. chosen.Select(k => now.Key(k).ToString())], withChildren: false, prefix: null, into: null, dataDir, mastersDirs, dataIsOwnFolder,
            alsoNeeded: MastersOf(now, name).ToDictionary(m => m, m => m == name ? "the patch loads after it" : "the new version has it"), alsoBeside: oldDir, moreProofs: (o, tmp) =>
        {
            LeftOut(o);
            return [EditProof.Guard("versions", () => Compare(was, now, diff, limits, tmp, find))];
        });
        LeftOut(copy);
        var copied = copy.Copied.Select(r => r.Key).ToHashSet();
        var warnings = copy.Warnings.Concat(diff.Changed.Where(c => c.Moved && copied.Contains(now.Key(c.Key))).Select(c =>
            $"{now.Shown(c.Key)} is in another cell in the new version. The patch has it there, and nobody has checked in the game that it moves.")).ToList();
        return new()
        {
            New = newFull, Copy = copy, Limits = limits, Warnings = warnings,
            Added = addedKeys, Again = again.Select(now.Key).ToHashSet(),
        };
    }

    static List<string> NewMasters(Version was, Version now) => now.Index.Header.Masters.Except(was.Index.Header.Masters, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The patch's masters, whatever its records link to: those of the new version in its order (Starfield.esm first, as copy puts it), then the old version.
    /// So a number that the new version stores names the same record in the patch (but for an own one that a light or medium plugin stores in the full form), and the
    /// game loads the patch after all of them.</summary>
    static List<string> MastersOf(Version now, string name) =>
        now.Index.Header.Masters.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(m => m.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase) ? 0 : 1).Append(name).ToList();

    /// <summary>Why `diff` can't say which records changed, or null. It gives a record it can't compare as unchanged then, with a note.</summary>
    static string? NotCompared(PluginDiff d) => (d.FieldsNote ?? d.LinksNote) is { } note ? SafeText.OneLine(note) + "." : null;

    static RawHeader? Header(string? path) => path == null ? null : RawHeader.Read(path);

    /// <summary>Refuses a new version whose records the patch couldn't name.</summary>
    static void RefuseNumbers(Version was, Version now, string shown)
    {
        static string Type(Version v) => v.Index.Header.Style.ToString().ToLowerInvariant();
        if (was.Index.Header.Style != now.Index.Header.Style)
            throw new EditRefusedException($"the old version of {shown} is a {Type(was)} plugin and the new one a {Type(now)} plugin, so its records have other numbers in the game, and the patch can't name them.",
                "Use the new version itself, or give `sf-mod-check edit` the new one first, with an option such as --set-light, so that both are of one type.");

        var used = was.Index.Records.Where(r => now.Index.Records.TryGetValue(r.Key, out var other) && other.Sig != r.Value.Sig).ToList();
        if (used.Count > 0)
            throw new EditRefusedException($"the new version uses {(used.Count == 1 ? "a number that is" : $"{used.Count} numbers that are each")} another type of record in the old one: {string.Join("; ", used.Take(3).Select(r => $"{now.Shown(r.Key)} is {was.Shown(r.Key)} there"))}{(used.Count > 3 ? " and others" : "")}. The old record would stay under that number.",
                "Give the new record a number of its own in the new version, with `sf-mod-check edit <new version> --out <another file> --change-id <record>=<new ID>`, or use the new version itself.");
    }

    /// <summary>Refuses two plugins that share too little for a patch: strangers, or a version in which nearly all is new. Two versions have most of the numbers that both use for their own records under the same
    /// EditorIDs, in any case. Or the new one has most of the old one's records, overrides too, each with the same EditorID or changed in that alone; an own record that it
    /// doesn't have counts against it, because two strangers can change the same records of the game.</summary>
    static void RefuseStrangers(Version was, Version now, PluginDiff diff, string shown)
    {
        bool Named(RecKey k) => string.Equals(was.Index.Records[k].EditorId, now.Index.Records[k].EditorId, StringComparison.OrdinalIgnoreCase);
        var both = was.Index.Records.Keys.Where(now.Index.Records.ContainsKey).ToList();
        var own = both.Where(k => k.Own).ToList();
        if (own.Count(Named) * 2 > own.Count) return;
        int others = diff.Changed.Count(c => !Named(c.Key) && c.Fields is not [nameof(IMajorRecordGetter.EditorID)]), same = both.Count - others, of = both.Count + was.Index.Records.Keys.Count(k => k.Own) - own.Count;
        if (same * 2 <= of)   // also when they have none in common
            throw new EditRefusedException($"the two files named {shown} share too little for a patch: the first one has {was.Index.Records.Count:N0} record{(was.Index.Records.Count == 1 ? "" : "s")}, and the second one has " +
                $"{(both.Count == 0 ? "none" : $"{both.Count:N0}")} under the same number{(others == 0 ? "" : $", {others:N0} with another EditorID and other content")}.",
                "Use the new version itself. If these aren't two versions of one plugin, give two that are, the old one first.");
    }

    /// <summary>Refuses what moved to another topic, quest or worldspace, and a new navmesh.</summary>
    static void RefuseMoved(Version was, Version now, HashSet<RecKey> added, string shown)
    {
        foreach (var (key, rec) in now.Index.Records)
        {
            if (added.Contains(key))
            {
                if (rec.Sig == "NAVM")
                    throw new EditRefusedException($"the new version adds a navmesh, {now.Shown(key)}. It needs an entry in the game's navmesh map, which only the Creation Kit can make.", "Use the new version itself.");
                continue;
            }
            if (rec.Cell != null && was.Index.Records[key].Cell != null || was.Parents[key] == now.Parents[key]) continue;   // `diff` gives a move to another cell as a change
            string Place(Version v) => v.Parents[key] is not { } p ? "nothing" : v.Index.Records.ContainsKey(p) ? v.Shown(p) : p.Show(shown);
            throw new EditRefusedException($"{now.Shown(key)} belongs to {Place(now)} in the new version, and to {Place(was)} in the old one. With a patch it would be in both places.", "Use the new version itself.");
        }
    }

    /// <summary>What the game keeps of the old version's copy when the new version's is a partial form, or null. The fields, stages, objectives and aliases that only
    /// the old one holds stay. Whether the game also keeps an entry of a repeated field, or a part of a stage, objective or alias, that the new one doesn't
    /// have isn't known, so those are named as what may stay. One value for another is no limit.</summary>
    static string? Keeps(Version was, Version now, RecKey key)
    {
        if ((now.Index.Records[key].Flags & FieldCompare.PartialFormFlag) == 0) return null;
        static string Name((string? Of, string Type, byte[] Data) p) => p.Of ?? p.Type;
        var (old, has) = (Parts(was, key), Parts(now, key));
        var names = has.Select(Name).ToHashSet();
        var stay = old.Select(Name).Distinct().Where(n => !names.Contains(n)).ToList();
        var may = new List<string>();
        foreach (var its in old.Where(p => names.Contains(Name(p))).GroupBy(p => (p.Of, p.Type)))
        {
            var left = has.Where(p => (p.Of, p.Type) == its.Key).Select(p => p.Data).ToList();
            bool list = its.Count() > 1 || left.Count > 1, none = left.Count == 0;
            int missing = its.Count(p => left.FindIndex(d => Same(was, p.Data, now, d)) is var at && (at < 0 || Taken(at)));
            if (none || list && missing > 0) may.Add((none ? "" : missing == 1 ? "1 entry of " : $"{missing} entries of ") + its.Key.Type + (its.Key.Of is { } of ? $" in {of}" : ""));

            bool Taken(int at) { left.RemoveAt(at); return false; }
        }
        static string Some(List<string> l) => SafeText.OneLine(string.Join(", ", l.Take(8)) + (l.Count > 8 ? $" and {l.Count - 8} more" : ""));
        return stay.Count + may.Count == 0 ? null : "it is a partial form in the new version, which holds only the fields it changes, so " + string.Join("; and ", ((string?[])[
            stay.Count > 0 ? $"these fields of the old version stay: {Some(stay)}" : null,
            may.Count > 0 ? $"the game may keep these of the old version, which the new one doesn't have: {Some(may)}" : null]).OfType<string>());
    }

    /// <summary>The fields of a record but for its EditorID, each with the stage, objective or alias of a quest that it belongs to. ANAM stands between a quest's
    /// objectives and its aliases, and ALED ends an alias.</summary>
    static List<(string? Of, string Type, byte[] Data)> Parts(Version v, RecKey key)
    {
        var parts = new List<(string? Of, string Type, byte[] Data)>();
        string? of = null;
        foreach (var (type, data) in v.Fields(key).Where(f => f.Type != "EDID"))
        {
            if (v.Index.Records[key].Sig == "QUST")
                of = type switch
                {
                    "INDX" when data.Length >= 2 => $"stage {BitConverter.ToUInt16(data)}",
                    "QOBJ" when data.Length >= 2 => $"objective {BitConverter.ToUInt16(data)}",
                    "ALST" or "ALLS" or "ALCS" when data.Length >= 4 => $"alias {BitConverter.ToUInt32(data)}",
                    "ANAM" => null,
                    _ => of,
                };
            parts.Add((of, type, data));
            if (type == "ALED") of = null;
        }
        return parts;
    }

    /// <summary>Whether two stored fields are the same but for the numbers of their links, which another master list changes. Four bytes alone are read as a link.</summary>
    static bool Same(Version was, byte[] a, Version now, byte[] b)
    {
        bool Link(int at) => was.Index.KeyOf(BitConverter.ToUInt32(a, at), out _) == now.Index.KeyOf(BitConverter.ToUInt32(b, at), out _);
        if (a.Length != b.Length || a.Length == 4) return a.Length == b.Length && Link(0);
        for (int i = 0; i < a.Length;)
            if (i + 4 <= a.Length && !a.AsSpan(i, 4).SequenceEqual(b.AsSpan(i, 4)) && Link(i)) i += 4;
            else if (a[i] == b[i]) i++;
            else return false;
        return true;
    }

    /// <summary>Reads the written patch again: the version of each record that the game uses, the patch's or else the old plugin's, must be the new plugin's,
    /// but for the named limits.</summary>
    internal static ProofResult Prove(string oldPath, string newPath, string patch, List<PatchLimit> limits, Func<string, string?> find)
    {
        Version Of(string path) => new(path, CopyReplace.Index(path, find));
        var (was, now) = (Of(oldPath), Of(newPath));
        var diff = PluginDiff.Compare(was.Index, now.Index);
        DiffFields.Apply(diff, newMaster: find, links: true);
        return Compare(was, now, diff, limits, patch, find);
    }

    static ProofResult Compare(Version was, Version now, PluginDiff diff, List<PatchLimit> limits, string tmp, Func<string, string?> find)
    {
        ProofResult Wrong(string why) => new("versions", false, why);
        if (NotCompared(diff) is { } unknown) return Wrong($"the two versions can't be compared: {unknown}");
        var name = Path.GetFileName(now.Path);
        // both versions have the same type, so either can stand for the patch's master
        string? Find(string m) => m.Equals(name, StringComparison.OrdinalIgnoreCase) ? now.Path : find(m);
        var patch = RecordIndex.Build(tmp, m => Header(Find(m)), out var error, readAs: name);
        if (patch == null) return Wrong($"the patch can't be read back: {SafeText.OneLine(error)}");
        if (patch.Duplicates + patch.PastEnd + patch.Unpackable > 0) return Wrong("the patch holds a record twice, or one that can't be read");
        if (patch.Records.Values.FirstOrDefault(r => patch.Ids.Decode(r.FormId).File is "") is { Sig: not null } own) return Wrong($"{own.Sig} {SafeText.OneLine(own.EditorId ?? "")} is a record of the patch itself");

        var d = PluginDiff.Compare(now.Index, patch);
        DiffFields.Apply(d, name, newMaster: Find, links: true);
        if (NotCompared(d) is { } problem) return Wrong($"the patch can't be compared with the new version: {problem}");
        if (d.Added.Count + d.Renumbered.Count > 0) return Wrong($"the patch holds {(d.Added.Count > 0 ? d.Added[0].Key : d.Renumbered[0].NewKey).Show(SafeText.OneLine(name))}, which the new version doesn't have");
        foreach (var c in d.Changed)   // `diff` passes over the lists of a worldspace that copy leaves out
            return Wrong($"{now.Shown(c.Key)} isn't the new version's in the patch: {SafeText.OneLine(c.NotCompared ?? string.Join(", ", c.FieldNames))}");
        foreach (var (key, parent) in ParentsOf(tmp, patch))
            if (parent != now.Parents[key]) return Wrong($"{now.Shown(key)} doesn't belong to the same record in the patch as in the new version");

        var masters = MastersOf(now, name);
        if (masters.Find(m => !patch.Header.Masters.Contains(m, StringComparer.OrdinalIgnoreCase)) is { } master)
            return Wrong($"the patch doesn't have {SafeText.OneLine(master)} as a master, so the game can load it before that plugin");
        if (!masters.SequenceEqual(patch.Header.Masters, StringComparer.OrdinalIgnoreCase)) return Wrong("the patch's masters aren't those of the new version in their order, and the old plugin after them");

        var named = limits.Select(l => (l.Kind, l.Key)).ToHashSet();
        bool Named(string kind, FormKey key) => named.Contains((kind, key));
        var differs = diff.Changed.Select(c => c.Key).ToHashSet();
        foreach (var key in now.Index.Records.Keys.Where(k => !patch.Records.ContainsKey(k) && !Named(PatchLimit.LeftOut, now.Key(k))))
            if (!was.Index.Records.ContainsKey(key) || differs.Contains(key))
                return Wrong($"{now.Shown(key)} isn't in the patch, and the old version {(differs.Contains(key) ? "has another one" : "doesn't have it")}");
            else if (NewMasters(was, now).Count > 0 && !key.Own) return Wrong($"{now.Shown(key)} isn't in the patch, and a new master can win over the old version's");
        foreach (var key in differs.Where(patch.Records.ContainsKey))
            if (!Named(PatchLimit.Partly, now.Key(key)) && Keeps(was, now, key) != null) return Wrong($"{now.Shown(key)} is a partial form, and the report doesn't name what the old version keeps");
        foreach (var key in was.Index.Records.Keys.Where(k => !now.Index.Records.ContainsKey(k)))
            if (!Named(PatchLimit.Lost, was.Key(key))) return Wrong($"{was.Shown(key)} is only in the old version, and the report doesn't name it");
        return new("versions", true, $"read again, the old version with the patch has the new version's {now.Index.Records.Count:N0} records: {patch.Records.Count:N0} from the patch and the others from the old version" +
            (limits.Count > 0 ? $", but for the {limits.Count} named above" : ""));
    }
}
