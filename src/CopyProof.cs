// The proofs of `sf-mod-check copy` (0.37.0): the new plugin is kept only when all pass.
//   (from a localized plugin each copy equals the original with the texts in place of their numbers, and Mutagen reads the same texts in both)
//   copies - it holds the chosen records, their parents and nothing else, each in the groups it has in the donor; each equals
//            the donor's but for the numbers of its links, which a second reader (IdRecode, and Mutagen's view of both files)
//            reads as the same records, and but for the fields a worldspace is copied without; a new record (--as-new) has
//            its new ID and EditorID, its links to records copied with it name their copies, and a new cell is in the block
//            its ID asks for; a new topic lists only the lines copied with it; and the header's ONAM, interior cell count (INCC) and next free ID match the records;
//   diff   - only with --into: edit's diff proof against that plugin (the target), with the copies and the new masters allowed; when
//            the masters move the target's own numbers, each of its records is also read like the copies; with --overwrite the
//            replaced records may change, which the copies proof compares with the donor's;
//   gap    - no gap error or warning that the donor or the target doesn't have;
//   check  - no check ERROR (assets left out) that the donor or the target doesn't have, but for those a WARNING of CopyReplace explains.
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;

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
        var made = outcome.Copied.Where(c => c.AsNew).ToList();
        // one reader for the overrides' links, and one for the new records', the records' own numbers and the group labels
        var recodes = new Lazy<(IdMap Ids, IdRecode Plain, IdRecode ToCopies)>(() =>
        {
            var (style, masters, _, _) = PluginEdit.Layout(File.ReadAllBytes(tmp));
            var ids = new IdMap(outName, style, masters.Select(m => (m, StyleOf(m))));
            var form = outcome.Into?.OwnForm ?? Style.Full;   // copy writes a full plugin when it makes a new one
            var own = CopyTarget.First(form, ids.List(form).Count);
            return (ids, new(donor.Ids, ids, StyleOf), new(donor.Ids, ids, StyleOf, made.ToDictionary(c => (c.Key.ModKey.FileName.String.ToLowerInvariant(), c.Key.ID), c => own | c.NewId)));
        });
        outcome.Proof.Add(EditProof.Guard("copies", () => Copies(outcome.Copied, outcome.Texts, outcome.Into, donorPath, tmp, donor, folders, recodes.Value.Ids, recodes.Value.Plain, recodes.Value.ToCopies)));
        var target = outcome.Into;
        if (target != null) outcome.Proof.Add(EditProof.Guard("diff", () => Diff(target, outcome, tmp, folders, find, StyleOf, NewId)));
        // the donor's messages name records by its own numbers, and a new record's original by its old name
        uint Remap(uint number) => recodes.Value.ToCopies.Recode(number) ?? number;
        string Renamed(string message)
        {
            foreach (var c in made)
            {
                message = message.Replace(c.Key.ToString(), NewKey(c, outName).ToString(), StringComparison.OrdinalIgnoreCase);
                if (c.EditorId is { } old && message.Contains(old, StringComparison.Ordinal)) message = Regex.Replace(message, $@"(?<!\w){Regex.Escape(old)}(?!\w)", _ => c.NewEditorId!);
            }
            return message;
        }
        // the --into plugin's own messages come first, because the donor can be Starfield.esm, which takes many minutes
        Func<string, bool> InDonor(Func<List<string>> messages, Func<string, string>? newNames = null)
        {
            var known = new Lazy<Func<string, bool>>(() => EditProof.KnownIn(messages(), name, outName, Remap, newNames));
            return message => known.Value(message);
        }
        outcome.Proof.Add(EditProof.Guard("gap", () =>
        {
            GapCheck.Result Of(string path) => GapCheck.Check(path, folders);
            if (target == null) return EditProof.GapProof(() => Of(donorPath), tmp, folders, name, outName, Remap);
            var inDonor = InDonor(() => Of(donorPath) is var g ? [.. g.Errors.Select(e => "E " + e), .. g.Warnings.Select(w => "W " + w)] : []);
            var byId = outcome.Copied.Where(c => !c.AsNew).ToDictionary(NewId);
            var older = new List<OlderCopy>();
            bool Allowed(string message)
            {
                if (CopyReplace.Older(message, byId) is not { } copy) return false;
                older.Add(copy);
                return true;
            }
            var result = EditProof.GapProof(() => Of(target.FilePath), tmp, folders, target.Name, outName, target.Move,
                allowedWarning: Allowed, alsoKnown: m => CopyReplace.Older(m[2..], byId) == null && inDonor(m), allowedAs: "that a WARNING names");
            outcome.Warnings.AddRange(CopyReplace.OlderWarnings(older, SafeText.OneLine(name)));
            return result;
        }));
        outcome.Proof.Add(EditProof.Guard("check", () =>
        {
            List<string> Errors(string path) => EditProof.CheckErrors(path, dataDir, masterDirs, dataIsOwnFolder, outName);
            if (target == null) return EditProof.CheckProof(() => Errors(donorPath), tmp, dataDir, dataIsOwnFolder, masterDirs, name, outName, Remap, newNames: Renamed);
            var inDonor = InDonor(() => Errors(donorPath), Renamed);
            return EditProof.CheckProof(() => Errors(target.FilePath), tmp, dataDir, dataIsOwnFolder, masterDirs, target.Name, outName, target.Move,
                inDonor, warned: e => CopyReplace.IsLost(e, outcome.Copied, k => CopyReplace.InNew(k, target.Name, outName)));
        }));
        uint NewId(CopiedRecord c) => (c.AsNew ? recodes.Value.ToCopies : recodes.Value.Plain).Recode(c.Rec.FormId)!.Value;
    }

    /// <summary>The new file against the target: the target's records are all there and unchanged, but for the replaced ones (--overwrite).</summary>
    static ProofResult Diff(CopyTarget target, CopyOutcome outcome, string tmp, List<string> folders, Func<string, string?> find, Func<string, Style> styleOf, Func<CopiedRecord, uint> newId)
    {
        // Mutagen names a plugin's own records by the file name, so the new file is read under the target's
        var same = target.Name.Equals(Path.GetFileName(tmp), StringComparison.OrdinalIgnoreCase) ? null : PluginEdit.WriteTemp(outcome.Out, target.Name, File.ReadAllBytes(tmp));
        try
        {
            return Diff(target, outcome, tmp, same ?? tmp, folders, find, styleOf, newId);
        }
        finally { if (same != null) PluginEdit.DeleteTemp(same); }
    }

    /// <param name="named">the new file under the target's name</param>
    static ProofResult Diff(CopyTarget target, CopyOutcome outcome, string tmp, string named, List<string> folders, Func<string, string?> find, Func<string, Style> styleOf, Func<CopiedRecord, uint> newId)
    {
        var index = CopyReplace.Index(named, find);
        // Renumbered, below, reads every record again when numbers move
        var allow = target.Allow(new() { Word = "copied record", HeaderCounts = true, NumbersMoved = target.Moves, ReproveChanged = (_, _, _) => null });
        allow.Added.UnionWith(outcome.Copied.Where(c => !c.Replaces).Select(c => index.KeyOf(newId(c), out _)));
        var listed = Onam(target.Bytes).Select(target.KeyOf).ToHashSet();
        allow.OnamAdded.UnionWith(outcome.Copied.Where(c => !c.AsNew && !listed.Contains(c.Key) && Clean.InOnam(c.Rec, CopyRecords.StyleOf(newId(c)))).Select(c => index.KeyOf(newId(c), out _)));
        var replaced = outcome.Copied.Where(c => c.Replaces).ToList();
        allow.OnamRemoved.UnionWith(replaced.Where(c => listed.Contains(c.Key) && !Clean.InOnam(c.Rec, CopyRecords.StyleOf(newId(c)))).Select(c => index.KeyOf(newId(c), out _)));
        if (replaced.Count > 0)
        {
            foreach (var c in replaced) allow.Changed.Remove(index.KeyOf(newId(c), out _));   // as renumbered: its old links are gone
            foreach (var key in CopyReplace.Compare(target, replaced, index, find, newId)) allow.Changed.Add(key, "replaced");
            CopyReplace.FindLost(outcome.Copied, target.FilePath, named, folders);
        }
        var result = EditProof.DiffProof(target.FilePath, named, allow, find);
        return result.Passed && (target.Moves || replaced.Exists(c => CopyRecords.LeftOutOf(c.Rec.Sig) != null))
            && Renumbered(target, tmp, styleOf, replaced: replaced.Select(c => c.Key).ToHashSet()) is { } wrong ? new("diff", false, wrong) : result;
    }

    static IEnumerable<uint> Onam(byte[] plugin) => Subrecords.Parse(plugin.AsSpan(24, BitConverter.ToInt32(plugin, 4)), out _).Where(f => f.Type == "ONAM")
        .SelectMany(f => Enumerable.Range(0, f.Data.Length / 4).Select(i => BitConverter.ToUInt32(f.Data, i * 4)));

    /// <summary>What differs in the target's records and their groups besides the numbers, and which number is wrong; null when all is right.</summary>
    /// <param name="edited">fields that other edits of the run change; the diff proof looks at those</param>
    /// <param name="replaced">(copy --overwrite) the records that are another plugin's version now: only the lists a worldspace keeps are compared</param>
    internal static string? Renumbered(RemasteredPlugin target, string tmp, Func<string, Style> styleOf, IReadOnlyList<TextTarget>? edited = null, IReadOnlySet<FormKey>? replaced = null)
    {
        var now = File.ReadAllBytes(tmp);
        var (style, masters, _, records) = PluginEdit.Layout(now);
        // the target's own records come after the last master of their form, so its name at the end of each list gives their numbers. A light
        // or medium plugin can use the full form too, for some or for all of them, and a full one that was light before the light form
        var ids = new IdMap("", style, masters.Select(m => (m, styleOf(m))).Concat(Enum.GetValues<Style>().Where(form => form != target.LeftForm).Select(form => (target.Name, form))));
        var recode = new IdRecode(target.Source.Ids, ids, styleOf, newKeys: target.NewKeys, ownForm: target.OwnForm);
        var byId = records.GroupBy(r => r.FormId).ToDictionary(g => g.Key, g => g.First());
        var (oldGroups, newGroups, read) = (Groups(target.FilePath), Groups(tmp), target.Reader(target.Name));
        foreach (var rec in target.Records)
        {
            if (recode.Recode(rec.FormId) is not { } id || !byId.TryGetValue(id, out var r) || r.Sig != rec.Sig) return $"{target.Shown(rec)} isn't in the new file";
            bool other = replaced?.Contains(target.KeyOf(rec)) == true;
            var own = other ? CopyRecords.LeftOutOf(rec.Sig) : null;
            if (other ? own == null : !target.Moves) continue;   // the copies proof or DiffProof compared it
            var (a, b) = (Subrecords.Parse(PluginEdit.Body(target.Bytes, rec), out _), Subrecords.Parse(PluginEdit.Body(now, r), out _));
            if (own != null)
            {
                a.RemoveAll(f => !own.Contains(f.Type));
                b.RemoveAll(f => !own.Contains(f.Type));
            }
            // a light plugin's labels can have another form than its records
            var (from, to) = (oldGroups[rec.Offset], newGroups[r.Offset]);
            // an interior cell with a new ID is in another block, with all that belongs to it
            var cell = rec.Sig == "CELL" ? target.KeyOf(rec) : from.Where(g => g.Type is 6 or 8 or 9).Select(g => target.KeyOf(g.Label)).FirstOrDefault();
            uint Block((int Type, uint Label) g) => target.NewKey(cell) is var key && key != cell ? CopyRecords.BlockOf(key.ID, g.Type) : g.Label;
            if (from.Count != to.Count || !from.Zip(to).All(g => g.First.Type == g.Second.Type
                    && (PluginEdit.FormIdGroups.Contains(g.First.Type) ? target.NewKey(target.KeyOf(g.First.Label)) == read(g.Second.Label)
                        : (g.First.Type is 2 or 3 ? Block(g.First) : g.First.Label) == g.Second.Label)))
                return $"{target.Shown(rec)} isn't in the same groups";
            if (a.Count != b.Count) return $"{target.Shown(rec)} has {b.Count} fields, not {a.Count}";
            var seen = new Dictionary<string, int>();
            for (int i = 0; i < a.Count; i++)
            {
                int nth = seen[a[i].Type] = seen.GetValueOrDefault(a[i].Type, -1) + 1;
                if (edited?.Any(t => t.OutFormId == id && t.Field == a[i].Type && t.Index == nth) == true) continue;
                if (a[i].Type != b[i].Type || !OnlyRenumbered(rec.Sig, a[i], b[i], recode, n => VoiceIn(ids, n, target.Source.Ids), target.Source)) return $"{target.Shown(rec)}'s {SafeText.OneLine(a[i].Type)} field changed in more than the numbers of its links";
                // the objects of a cell that are seen from far: two numbers, and eight bytes for each object, its FormID first
                if (own != null && a[i].Type == "RNAM" && Enumerable.Range(0, a[i].Data.Length / 8).Skip(1).Any(n => recode.Recode(BitConverter.ToUInt32(a[i].Data, 8 * n)) is { } due && due != BitConverter.ToUInt32(b[i].Data, 8 * n)))
                    return $"{target.Shown(rec)}'s RNAM field links to another record in the new file";
            }
            if (own != null) continue;
            var fields = b.Where(f => f.Type != "EDID").ToList();
            foreach (var p in target.Links[target.KeyOf(rec)].Links.Where(p => p.Text == 0 && !p.Voice))   // text and voice file numbers were compared whole
                if (recode.Recode(p.Number) != BitConverter.ToUInt32(fields[p.Field].Data, p.At)) return $"{target.Shown(rec)}'s {SafeText.OneLine(fields[p.Field].Type)} field links to another record in the new file";
        }
        return null;
    }

    /// <summary>Whether a field differs only in the numbers of its links, those written as text included. A count that Mutagen takes for a link must
    /// stay, and a line's voice file number must be the one asked for.</summary>
    /// <param name="voice">the voice file number the new field must hold, from the old one</param>
    /// <param name="source">the plugin the old field is from; it tells an item owner's rank, which must stay, from a global variable</param>
    internal static bool OnlyRenumbered(string record, (string Type, byte[] Data) a, (string Type, byte[] Data) b, IdRecode recode, Func<uint, uint> voice, LinkPlaces.Source? source = null)
    {
        if (a.Type == PerkActivityLinks.Field) return PerkActivityLinks.Recoded(a.Data, recode).AsSpan().SequenceEqual(b.Data);
        if (a.Data.Length != b.Data.Length) return false;
        if (a.Type == "COED" && a.Data.Length >= 8 && !a.Data.AsSpan(4, 4).SequenceEqual(b.Data.AsSpan(4, 4)) && source?.OwnersSecondIsLink(a.Data) != true) return false;
        if (HiddenNumbers.Links(record, a.Type, a.Data) is { } links)
            return Enumerable.Range(0, a.Data.Length).Where(i => !links.Any(at => i >= at && i < at + 4)).All(i => a.Data[i] == b.Data[i])
                && links.All(at => (BitConverter.ToUInt32(a.Data, at), BitConverter.ToUInt32(b.Data, at)) is var (was, now) && (was == now || recode.Recode(was) == now));
        // a condition's parameter that is a link must have its new number; an unchanged one names another record
        if (HiddenNumbers.InCondition(a.Type, a.Data).Any(at => recode.Recode(BitConverter.ToUInt32(a.Data, at)) is { } due && due != BitConverter.ToUInt32(b.Data, at))) return false;
        if (!HiddenNumbers.HasVoice(record, a.Type, a.Data)) return CleanRenumber.OnlyRenumbered(a.Data, b.Data, recode);
        if (BitConverter.ToUInt32(b.Data, HiddenNumbers.VoiceAt) != voice(BitConverter.ToUInt32(a.Data, HiddenNumbers.VoiceAt))) return false;
        var rest = b.Data.ToArray();
        a.Data.AsSpan(HiddenNumbers.VoiceAt, 4).CopyTo(rest.AsSpan(HiddenNumbers.VoiceAt));
        return CleanRenumber.OnlyRenumbered(a.Data, rest, recode);
    }

    /// <summary>A voice file number of one plugin as another must store it: the same file, with the place its plugin has in the new master list.</summary>
    internal static uint VoiceIn(IdMap now, uint number, IdMap was)
    {
        var place = number >> 24;
        var full = was.List(Style.Full);
        // (edit --clear-medium and --clear-light) a number in the medium or light form is the plugin's own file, and only a plugin that isn't of that type any more needs it in another form
        bool own = (place == 0xFD && was.SelfStyle == Style.Medium || place == 0xFE && was.SelfStyle == Style.Light) && now.SelfStyle != was.SelfStyle;
        if (!own && (place > full.Count || place >= 0xFD)) return number;   // it names no plugin
        var file = own || place == full.Count ? was.Self : full[(int)place];
        int At(Style style) => now.List(style).ToList().FindIndex(m => m.Equals(file, StringComparison.OrdinalIgnoreCase));
        return number & 0xFFFFFF | (At(Style.Full) is >= 0 and var at ? (uint)at << 24 : file == now.Self ? (uint)now.List(Style.Full).Count << 24 : At(Style.Medium) >= 0 ? 0xFD000000 : At(Style.Light) >= 0 ? 0xFE000000 : place << 24);
    }

    static string? First(IdMap ids) => ids.List(Style.Full).FirstOrDefault();

    internal static FormKey NewKey(CopiedRecord c, string outName) => c.AsNew ? new(ModKey.FromFileName(outName), c.NewId) : c.Key;

    static ProofResult Copies(List<CopiedRecord> copied, OwnTexts? texts, CopyTarget? target, string donorPath, string tmp, LinkPlaces.Source donor, List<string> folders, IdMap ids, IdRecode plain, IdRecode toCopies)
    {
        static ProofResult Bad(string why) => new("copies", false, why);
        var (was, now) = (File.ReadAllBytes(donorPath), File.ReadAllBytes(tmp));
        var (_, _, headerSize, records) = PluginEdit.Layout(now);
        if (BitConverter.ToUInt32(now, 24 + 6 + 4) is var count && count != Clean.CountItems(now, 24 + headerSize)) return Bad($"the header counts {count} records and groups, and the file holds {Clean.CountItems(now, 24 + headerSize)}");
        int others = (target?.Records.Count ?? 0) - copied.Count(c => c.Replaces);
        if (records.Count != copied.Count + others) return Bad($"the new file holds {records.Count} records, not the {copied.Count} chosen{(target != null ? $" and {others} of {SafeText.OneLine(target.Name)}" : "")}");
        var chosen = target == null ? null : copied.Select(c => (c.AsNew ? toCopies : plain).Recode(c.Rec.FormId) ?? 0).ToHashSet();
        if (HeaderProblem(now, headerSize, tmp, ids, chosen, counted: CopyRecords.AddsRecords(copied)) is { } wrong) return Bad(wrong);
        var (oldGroups, newGroups) = (Groups(donorPath, copied.Select(c => c.Rec.Offset).ToHashSet()), Groups(tmp));
        var byId = records.GroupBy(r => r.FormId).ToDictionary(g => g.Key, g => g.First());
        var originals = copied.Where(c => c.AsNew).Select(c => (c.Key.ModKey.FileName.String, c.Key.ID)).ToHashSet();   // of the new records
        int ungrouped = 0;
        foreach (var c in copied)
        {
            var recode = c.AsNew ? toCopies : plain;
            if (recode.Recode(c.Rec.FormId) is not { } id || !byId.TryGetValue(id, out var r) || r.Sig != c.Rec.Sig) return Bad($"{c.Shown} isn't in the new file");
            if (r.Flags != c.Rec.Flags || !was.AsSpan((int)c.Rec.Offset + 16, 8).SequenceEqual(now.AsSpan((int)r.Offset + 16, 8))) return Bad($"{c.Shown}'s record header differs from the original's");
            var (from, to) = (oldGroups[c.Rec.Offset], newGroups[r.Offset]);
            // under a parent the target holds, the groups around that one are the target's
            int up = 0;
            for (var p = c.Parent; p != null; p = p.Parent)
            {
                up = from.FindIndex(up, g => PluginEdit.ChildGroups.Contains(g.Type)) + 1;
                if (p.Held) { (from, to) = (from[..up], to[..Math.Min(up, to.Count)]); break; }
            }
            var cell = c;
            while (cell != null && cell.Rec.Sig != "CELL") cell = cell.Parent;
            uint? Label((int Type, uint Label) g) => PluginEdit.FormIdGroups.Contains(g.Type) ? toCopies.Recode(g.Label)
                : g.Type is 2 or 3 && cell is { AsNew: true } ? CopyRecords.BlockOf(cell.NewId, g.Type) : g.Label;
            if (from.Count != to.Count || !from.Zip(to).All(g => g.First.Type == g.Second.Type && Label(g.First) == g.Second.Label))
                return Bad($"{c.Shown} isn't in the same groups as in the original");
            var (a, b) = (Subrecords.Parse(PluginEdit.Body(was, c.Rec), out _), Subrecords.Parse(PluginEdit.Body(now, r), out var why));
            if (texts != null) a = texts.In(c.Key, a);
            if (CopyRecords.LeftOutOf(r.Sig) is { } without)
            {
                a.RemoveAll(f => without.Contains(f.Type));
                if (c.Replaces) b.RemoveAll(f => without.Contains(f.Type));   // the replaced version's lists, which Renumbered compares
            }
            if (CopiedGroups.Left(c, copied, a, donor) != null) ungrouped += a.RemoveAll(f => CopiedGroups.Field.Contains(f.Type));
            if (c.NewTopic) a = OwnLines(a, n => originals.Contains(donor.Decode(n)));
            if (why != null || a.Count != b.Count) return Bad($"{c.Shown} has {b.Count} fields, the original {a.Count}");
            if (c.NewEditorId != null && a.FindIndex(f => f.Type == "EDID") is >= 0 and var name)
            {
                if (RecordIndex.EditorId(PluginEdit.Body(now, r)) is var edid && edid != c.NewEditorId) return Bad($"{c.Shown} has the EditorID {SafeText.OneLine(edid)}, not {SafeText.OneLine(c.NewEditorId)}");
                a[name] = b[name];
            }
            for (int i = 0; i < a.Count; i++)
                if (a[i].Type != b[i].Type || !OnlyRenumbered(r.Sig, a[i], b[i], recode, n => c.AsNew ? n & 0xFFFFFF | id & 0xFF000000 : VoiceIn(ids, n, donor.Ids), donor))
                    return Bad($"{c.Shown}'s {SafeText.OneLine(a[i].Type)} field differs from the original in more than the numbers of its links");
        }

        // the same through Mutagen, which reads each file's numbers by its own master list
        var copy = LinkPlaces.Open(tmp, [Path.GetDirectoryName(tmp)!, .. folders]);
        FormKey New(CopiedRecord c) => NewKey(c, copy.Name);
        copy.Load(copied.Select(New).ToList());
        foreach (var c in copied)   // the lists a replaced worldspace keeps are the --into plugin's, and the links are found by the places of the other fields
            if (CopyRecords.LeftOutOf(c.Rec.Sig) is { } lists) copy.Records[New(c)] = copy.Records[New(c)].Without(lists);
        var toNew = copied.Where(c => c.AsNew).ToDictionary(c => c.Key, New);
        (string, uint) ToCopy((string File, uint Local) p) => toNew.TryGetValue(new FormKey(ModKey.FromFileName(p.File), p.Local), out var to) ? (to.ModKey.FileName, to.ID) : p;
        using var game = new BuildKit.GameData(folders[^1], folders.SkipLast(1));
        foreach (var m in donor.Masters.Concat(copy.Masters)) game.Open(m);
        // a localized one with its string tables. The game's own files have no component Mutagen doesn't know, and are too big to scan for one; ItmFields.Between compares those
        using var donorMod = Checker.IsOfficial(donor.Name) ? DataFolder.Open(donorPath, game.ReadParams()) : ReadRepair.OpenPastUnknown(donorPath, game.ReadParams());
        game.Open(donor.Name);
        using var copyMod = ReadRepair.OpenPastUnknown(tmp, game.ReadParams());
        static Dictionary<FormKey, IMajorRecordGetter> Read(IModGetter mod, HashSet<FormKey> keys) => mod.EnumerateMajorRecords().Where(r => keys.Contains(r.FormKey)).ToDictionary(r => r.FormKey);
        var (old, made) = (Read(donorMod, copied.Select(c => c.Key).ToHashSet()), Read(copyMod, copied.Select(New).ToHashSet()));
        var by = texts == null ? null : DeepCompare.DiffOfTexts;
        static List<TextCommand.Str> TextsOf(IMajorRecordGetter r)
        {
            int seen = 0, nonEmpty = 0;
            return TextCommand.Strings(r, ref seen, ref nonEmpty);
        }
        foreach (var c in copied)
        {
            if (!old.TryGetValue(c.Key, out var a) || !made.TryGetValue(New(c), out var b)) return Bad($"Mutagen doesn't find {c.Shown} in {(old.ContainsKey(c.Key) ? "the new file" : "the original")}");
            if (c.NewTopic && PatchCommand.CopyOf(a) is DialogTopic topic)
            {
                topic.TopicInfoList?.RemoveAll(l => !toNew.ContainsKey(l.FormKey));
                a = topic;
            }
            if (CopiedGroups.Left(c, copied, Subrecords.Parse(PluginEdit.Body(was, c.Rec), out _), donor) != null) a = CopiedGroups.Ungrouped(a);
            // a worldspace's RNAM lists objects; CopyOf leaves it out
            static List<FormKey> Links(IMajorRecordGetter r) => (r is IWorldspaceGetter ? PatchCommand.CopyOf(r) : r).EnumerateFormLinks(iterateNestedRecords: false).Select(l => l.FormKey).ToList();
            // a count Mutagen takes for a link into the first master names another record there when that master is another one
            var counts = First(donor.Ids) == First(ids) ? [] : HiddenNumbers.Counts(c.Rec.Sig, donor.Records[c.Key].Fields);
            var (ranks, newRanks) = (donor.Ranks(donor.Records[c.Key]), copy.Ranks(copy.Records[New(c)]));   // the same for the ranks of item owners
            List<FormKey> Real(List<FormKey> links, IdMap of, HashSet<FormKey> its) => links.Where(k => !its.Contains(k) && !(counts.Contains(k.ID) && k.ModKey.FileName == First(of))).ToList();
            if (!Real(Links(a), donor.Ids, ranks).Select(k => c.AsNew ? toNew.GetValueOrDefault(k, k) : k).SequenceEqual(Real(Links(b), ids, newRanks))) return Bad($"{c.Shown} links to other records in the new file");
            // some records aren't compared below, so the texts are read here
            if (texts != null && !TextsOf(a).SequenceEqual(TextsOf(b))) return Bad($"{c.Shown} has other texts in the new file");
            // a link Mutagen doesn't know is a number or bytes to it, which rightly differ
            if (!c.Unlisted && counts.Count == 0 && ranks.SetEquals(newRanks) && Differing(a, b, c, toNew, by) is { Count: > 0 } fields) return Bad($"{c.Shown} reads otherwise in {string.Join(", ", fields.Select(f => Misread.NameOf(a.GetType(), f)))}");
            foreach (var p in c.Links.Where(p => p.Text == 0 && !p.Voice))   // text and voice file numbers were compared whole above
            {
                var (sig, data) = copy.Records[New(c)].Fields[p.Field];
                if ((c.AsNew ? toCopies : plain).Recode(p.Number) != BitConverter.ToUInt32(data, p.At)) return Bad($"{c.Shown}'s {SafeText.OneLine(sig)} field links to another record in the new file");
            }
            // a new topic's list was compared whole above; when it is empty Mutagen doesn't write it, so it would seem to be a field Mutagen doesn't know
            if (ItmFields.Between(a, donor, b, copy, onePlugin: false, c.AsNew ? ToCopy : null, small: true).Where(s => !(c.NewTopic && s.Sig == RecordRemoval.LineList) && !LinksKnown(c.Rec.Sig, donor.Records[c.Key].Fields, s.Sig)).ToList() is { Count: > 0 } stored) return Bad($"{c.Shown} differs in {string.Join(", ", stored.Select(s => SafeText.OneLine(s.Sig)))}");
        }
        return new("copies", true, $"the new file holds the {copied.Count} record{(copied.Count == 1 ? "" : "s")} and nothing else{(target != null ? $" but {SafeText.OneLine(target.Name)}'s" : "")}, each equal to the original but for {(toNew.Count > 0 ? "the new IDs and EditorIDs and " : "")}the numbers of its links ({copied.Sum(c => c.Renumbered + c.Followed)}){(texts == null ? "" : $", with its texts in place of their numbers ({copied.Sum(c => texts.Count(c.Key))})")}{(ungrouped > 0 ? $", and without the dialogue group in {ungrouped} line{(ungrouped == 1 ? "" : "s")}" : "")}");
    }

    /// <summary>Whether a record has fields of this name and all their links are known (Copies looks at each). Any other number in them is none, even
    /// one that is some record's by chance. A difference with a name no field has (ItmFields.TraversalFlags) is never one of those.</summary>
    internal static bool LinksKnown(string record, IEnumerable<(string Sig, byte[] Data)> fields, string sig)
    {
        var its = fields.Where(f => f.Sig == sig).ToList();
        return its.Count > 0 && its.TrueForAll(f => HiddenNumbers.LinksKnown(record, f.Sig, f.Data));
    }

    /// <summary>The fields in which a copy reads otherwise than the original, without a value that can be read in neither.</summary>
    static List<string> Differing(IMajorRecordGetter original, IMajorRecordGetter copy, CopiedRecord c, Dictionary<FormKey, FormKey> toNew, DeepCompare? by)
    {
        if (!c.AsNew) return DiffFields.Differ(original, copy, by).Where(f => !UnreadInBoth(original, copy, f)).ToList();
        // a new record's links lead to the copies, so the original gets them in memory first; a value that can't be read can't go there
        var unread = DiffFields.Differ(original, copy, by).Where(f => UnreadInBoth(original, copy, f)).Select(f => f[..^DiffFields.Unreadable.Length]).ToList();
        return DiffFields.Differ(AsCopied(original, c, toNew, unread), InMemory(copy, unread), by).Where(f => f != "TitleString").ToList();
    }

    /// <summary>A copy of a record in memory, without the fields named.</summary>
    static IMajorRecord InMemory(IMajorRecordGetter r, List<string> without)
    {
        if (without.Count == 0) return PatchCommand.CopyOf(r);
        var type = r.Registration.ClassType.GetNestedType("TranslationMask")!;
        var mask = (MajorRecord.TranslationMask)System.Activator.CreateInstance(type, true, true)!;
        foreach (var name in without) type.GetField(name)!.SetValue(mask, false);
        return r.DeepCopy(mask);
    }

    /// <summary>Whether Mutagen can read a value (as Differ names it) in neither of the two, for the same reason: a record can end before it, and the
    /// stored bytes were compared above. Only for a plain value, which can't hold a link.</summary>
    static bool UnreadInBoth(IMajorRecordGetter a, IMajorRecordGetter b, string field)
    {
        if (!field.EndsWith(DiffFields.Unreadable, StringComparison.Ordinal) || a.GetType().GetProperty(field[..^DiffFields.Unreadable.Length]) is not { PropertyType.IsValueType: true } p) return false;
        string? Fault(IMajorRecordGetter r)
        {
            try { p.GetValue(r); return null; }
            catch (System.Reflection.TargetInvocationException e) { return $"{e.InnerException?.GetType()} {e.InnerException?.Message}"; }
        }
        return Fault(a) is { } why && why == Fault(b);
    }

    /// <summary>A topic's fields as its new record must have them, before the renumbering: its list of lines without those that aren't copied as new.</summary>
    static List<(string Type, byte[] Data)> OwnLines(List<(string Type, byte[] Data)> topic, Func<uint, bool> copied)
    {
        var lines = topic.Where(f => f.Type == RecordRemoval.LineList).SelectMany(f => f.Data.Chunk(4)).Where(n => n.Length == 4 && copied(BitConverter.ToUInt32(n))).ToList();
        return topic.Select(f => f.Type == RecordRemoval.LineList ? (f.Type, lines.SelectMany(n => n).ToArray()) : f.Type == RecordRemoval.LineCount ? (f.Type, BitConverter.GetBytes((uint)lines.Count)) : f).ToList();
    }

    /// <summary>The original as its new record must read: with the new EditorID, and with links to the copies. (Its TitleString is made from
    /// the EditorID and the FormKey, which rightly differs.)</summary>
    /// <param name="without">the fields to leave out (InMemory)</param>
    static IMajorRecord AsCopied(IMajorRecordGetter original, CopiedRecord c, Dictionary<FormKey, FormKey> copies, List<string> without)
    {
        var r = InMemory(original, without);
        r.RemapLinks(copies);
        if (r is ArmorAddon { BoneDataModifiers: { } bones })   // RemapLinks skips these
            foreach (var list in new[] { bones.Male, bones.Female }.OfType<ExtendedList<IFormLinkGetter<IBoneModifierGetter>>>())
                for (int i = 0; i < list.Count; i++)
                    if (copies.TryGetValue(list[i].FormKey, out var copy)) list[i] = new FormLink<IBoneModifierGetter>(copy);
        if (c.NewEditorId != null) r.EditorID = c.NewEditorId;
        return r;
    }

    /// <summary>What the header says otherwise than the records: ONAM names each navmesh, topic, line, scene, branch and
    /// temporary reference of a full or medium master once, told by its group and not by its flag, INCC counts the interior cells, and the
    /// next free ID is above the plugin's own records.</summary>
    /// <param name="copies">with --into, the copies: ONAM is only asked about these, and the diff proof looks at the rest</param>
    /// <param name="counted">whether a copy can change INCC; otherwise the diff proof shows that it stays</param>
    static string? HeaderProblem(byte[] now, uint headerSize, string tmp, IdMap ids, HashSet<uint>? copies, bool counted)
    {
        var fields = Subrecords.Parse(now.AsSpan(24, (int)headerSize), out _);
        var listed = Onam(now).Where(id => copies?.Contains(id) != false).ToList();
        var (needed, interiors, last) = (new HashSet<uint>(), 0u, 0u);
        Walk(tmp, (r, groups) =>
        {
            var type = groups.First().Type;
            if (type == 3) interiors++;
            if (ids.Decode(r.FormId) is var (file, local, _) && file == ids.Self) last = Math.Max(last, local);
            else if (type is 7 or 9 or 10 && CopyRecords.StyleOf(r.FormId) != Style.Light && copies?.Contains(r.FormId) != false) needed.Add(r.FormId);
        });
        if (listed.Count != needed.Count || !needed.SetEquals(listed)) return $"the header's ONAM lists {listed.Count} records, and the file holds {needed.Count} that belong in it";
        if (last > 0 && (BitConverter.ToUInt32(now, 24 + 6 + 8) & 0xFFFFFF) is var next && next <= last) return $"the header's next free ID is {next:X6}, and the file holds a record {last:X6} of its own";
        if (!counted || copies != null && !fields.Any(f => f.Type == "INCC")) return null;   // some plugins have none
        var incc = fields.Where(f => f.Type == "INCC").Select(f => BitConverter.ToUInt32(f.Data)).SingleOrDefault();
        return incc == interiors ? null : $"the header counts {incc} interior cells, and the file holds {interiors}";
    }

    /// <summary>The groups each record sits in, by the record's place in the file.</summary>
    internal static Dictionary<long, List<(int Type, uint Label)>> Groups(string path, HashSet<long>? which = null)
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
