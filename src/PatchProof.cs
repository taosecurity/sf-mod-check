// The patch proof: does a patch change only what it is meant to change? Each override is compared with the newest copy of
// the record among the patch's masters (RecordVersions, as find --versions), field by field and byte by byte, and the
// differences are held against an expectation file (PatchProofFile.cs). It can write a starter file from the patch as it
// is now. The bytes catch what Mutagen doesn't model: every subrecord type that differs has to be expected too. When both
// plugins number their masters alike the stored bytes are compared as they are; otherwise ByteDiff maps the links first.
// What couldn't be read or compared is a row of its own, and the proof is then not complete.
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>Order: the load order read, with the patch and its masters. Patch: the patch's file name in it. Expect: the
/// expectations, or null to only list the changes (for Starter). Against: the master to compare with when it has the
/// record, for a run without expectations (with them, the file says it).</summary>
public sealed record PatchProofSettings(LoadOrderSetup Order, string Patch)
{
    public PatchExpectations? Expect { get; init; }
    public string? Against { get; init; }
}

/// <summary>One difference of an override. Kind: one of PatchExpectations.Kinds. Before is for reading only (it may be
/// cut); After is the patch's whole value, or the whole entry for an entry added or removed. List: the list it is an entry
/// of. Object: the value behind After.</summary>
public sealed record ProofChange(string Path, string Kind, string Before, string? After, string? List, object? Object);

/// <summary>One override of the patch.</summary>
public sealed class ProofRecord
{
    public required FormKey Key;
    public required string Sig;
    public string? EditorId;
    /// <summary>The plugin whose copy the fields, and the one whose copy the bytes, were compared with; null when they weren't.</summary>
    public string? Against, BytesAgainst;
    /// <summary>No master has the record any more. TypeChanged: a master's copy has another record type.</summary>
    public bool NoMaster, TypeChanged, Partial;
    public List<ProofChange> Changes = [];
    /// <summary>The subrecord types whose bytes differ (PatchProof.HeaderFlags for the record header's flags).</summary>
    public List<string> Subrecords = [];
    public List<string> NotChecked = [];
    /// <summary>The fields, or paths in them, that couldn't be compared (each has a NotChecked text).</summary>
    public HashSet<string> UnreadFields = [];
    public bool Same => !NoMaster && !TypeChanged && Changes.Count + Subrecords.Count + NotChecked.Count == 0;
}

public enum ProofKind { Unexpected, NotMet, NoMaster, NotChecked }

/// <summary>One line of the result. Record is null for the plugin as a whole.</summary>
public sealed record ProofRow(ProofKind Kind, string? Record, string Where, string Text);

public sealed class PatchProofResult
{
    public required string Patch;
    /// <summary>Why nothing was compared, or null.</summary>
    public string? Error;
    public bool Checked;
    public List<ProofRecord> Overrides = [];
    public List<(FormKey Key, string Sig, string? EditorId)> New = [];
    public List<ProofRow> Rows = [];
    public List<string> Notes = [];

    public int Count(ProofKind k) => Rows.Count(r => r.Kind == k);
    public bool Complete => Error == null && Count(ProofKind.NotChecked) == 0;
    /// <summary>Every change was expected and every expectation was met, as far as it was compared (see Complete).</summary>
    public bool AsExpected => Error == null && Rows.All(r => r.Kind == ProofKind.NotChecked);
}

public static class PatchProof
{
    public const string HeaderFlags = "(flags)", Deleted = "(deleted)", ParentCell = DiffFields.ParentCell, ParentTopic = "(parent topic)";
    /// <summary>How much of a value a text line shows.</summary>
    public const int ShownValue = 300;

    public static PatchProofResult Run(PatchProofSettings s)
    {
        var r = new PatchProofResult { Patch = s.Patch, Checked = s.Expect != null };
        var patch = s.Order.Plugins.FirstOrDefault(p => p.FileName.Equals(s.Patch, StringComparison.OrdinalIgnoreCase));
        if (patch == null)
        {
            var why = s.Order.Problems.Where(p => p.StartsWith(s.Patch, StringComparison.OrdinalIgnoreCase)).ToList();
            r.Error = why.Count > 0 ? string.Join("; ", why) : $"{s.Patch} isn't in the load order that was read";
            return r;
        }
        r.Patch = patch.FileName;
        if (s.Expect is { } x && !x.Patch.Equals(patch.FileName, StringComparison.OrdinalIgnoreCase))
        {
            r.Error = $"the expectation file is for {x.Patch}, not {patch.FileName}";
            return r;
        }
        new Reader(s, r, patch).Read();
        if (r.Error != null) return r;
        foreach (var o in r.Overrides) Unread(r, o);
        if (s.Expect != null) new Matcher(s.Expect, r).Match();
        else foreach (var o in r.Overrides) Broken(r, o);
        return r;
    }

    static string Name(ProofRecord o) => $"{o.Sig} {o.Key}" + (o.EditorId is { Length: > 0 } e ? $" {e}" : "");

    static void Unread(PatchProofResult r, ProofRecord o)
    {
        foreach (var n in o.NotChecked) r.Rows.Add(new(ProofKind.NotChecked, o.Key.ToString(), Name(o), n));
    }

    /// <summary>An override there is nothing to compare with. True when it is one.</summary>
    static bool Broken(PatchProofResult r, ProofRecord o)
    {
        if (o.NoMaster) r.Rows.Add(new(ProofKind.NoMaster, o.Key.ToString(), Name(o), $"none of the patch's masters has this record; {o.Key.ModKey.FileName}, which it belongs to, may have dropped it"));
        else if (o.TypeChanged) r.Rows.Add(new(ProofKind.NoMaster, o.Key.ToString(), Name(o), $"{o.Against}'s copy has another record type"));
        return o.NoMaster || o.TypeChanged;
    }

    // ---- what the patch changes ----

    sealed class Reader(PatchProofSettings s, PatchProofResult r, PluginInfo patch)
    {
        readonly Dictionary<string, PluginInfo> byName = s.Order.Plugins.ToDictionary(p => p.FileName, StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<FormKey, ProofRecord> records = [];
        /// <summary>The plugin whose copy the bytes are compared with: the newest one compared that isn't a partial form.</summary>
        readonly Dictionary<FormKey, PluginInfo> byteBase = [];
        /// <summary>That copy and the patch's, as Mutagen reads them.</summary>
        readonly Dictionary<FormKey, (IMajorRecordGetter From, IMajorRecordGetter Mine)> read = [];

        public void Read()
        {
            RecordIndex? ix;
            string? error;
            try { ix = RecordIndex.Build(patch.Path, Header, out error); }
            catch (Exception e) when (Fatal.Recoverable(e)) { ix = null; error = $"{patch.FileName} can't be read ({e.GetType().Name}: {e.Message})"; }
            if (ix == null) { r.Error = error; return; }

            var masters = SummaryCommand.MasterClosure(patch, s.Order);
            var givens = new[] { s.Against, s.Expect?.Against }.Concat(s.Expect?.Records.Select(x => x.Against) ?? []).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
            if (givens.FirstOrDefault(g => !masters.Contains(g)) is { } bad) { r.Error = $"\"against\" names {bad}, which isn't a master of {patch.FileName}"; return; }
            if (ix.Duplicates > 0) File($"{patch.FileName} stores {ix.Duplicates:N0} record(s) more than once; only the first copy of each was compared");

            var self = patch.Mod.ModKey;
            var own = new Dictionary<FormKey, IMajorRecordGetter>();
            RecordWalk.Each(patch, rec => own.TryAdd(rec.FormKey, rec), (what, e) => File($"{patch.FileName}'s {what} records can't be read ({Impact.Summary(e)})"));
            var leftOut = ReadRepair.LeftOutOf(patch.Mod);
            var past = ix.PastEndRecords.Select(p => p.Key).ToHashSet();
            var keys = own.Keys.Select(k => DiffFields.KeyOf(k, self)).ToHashSet();
            foreach (var (k, i) in ix.Records)
                if (!keys.Contains(k) && !past.Contains(k)) File($"{i.Sig} {k.Show(patch.FileName)}{(i.EditorId is { } e ? $" {e}" : "")}: Mutagen doesn't list this record of the patch, so it wasn't compared");

            foreach (var (k, rec) in own)
            {
                var info = ix.Records.TryGetValue(DiffFields.KeyOf(k, self), out var i) ? i : (RecInfo?)null;
                var sig = info?.Sig ?? Checker.SigsOf(rec.GetType())?.FirstOrDefault() ?? Analyzer.TypeShort(rec.GetType());
                var edid = info?.EditorId ?? EditorId(rec);
                if (k.ModKey == self) { r.New.Add((k, sig, edid)); continue; }
                records[k] = new() { Key = k, Sig = sig, EditorId = edid, Partial = FieldCompare.IsPartial(rec) };
                r.Overrides.Add(records[k]);
            }

            var unread = new List<string>();
            var known = own.Where(o => records.ContainsKey(o.Key)).ToDictionary(o => o.Key, o => new List<(PluginInfo, IMajorRecordGetter)> { (patch, o.Value) });
            var plugins = s.Order.Plugins.Where(p => masters.Contains(p.FileName)).ToList();
            foreach (var m in FindCommand.Copies([.. records.Keys], known, plugins, unread))
            {
                var o = records[m.Key];
                var damaged = plugins.Where(p => ReadRepair.LeftOutOf(p.Mod).Contains(m.Key)).ToList();
                bool deleted = ix.Records.TryGetValue(DiffFields.KeyOf(m.Key, self), out var info) && (info.Flags & Flags.Deleted) != 0;
                try { Compare(o, m.Copies, damaged, leftOut, deleted); }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    o.Against = null;
                    o.NotChecked.Add($"its fields can't be compared ({e.GetType().Name}: {SafeText.OneLine(e.Message)})");
                }
            }
            foreach (var u in unread) File(u);
            Bytes();
            Parents(ix);
            foreach (var o in r.Overrides) o.Subrecords.Sort(StringComparer.Ordinal);
        }

        void File(string text) => r.Rows.Add(new(ProofKind.NotChecked, null, patch.FileName, text));

        RawHeader? Header(string name) => byName.TryGetValue(name, out var m) ? RawHeader.Read(m.Path) : null;

        static string? EditorId(IMajorRecordGetter rec)
        {
            try { return rec.EditorID; }
            catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
        }

        string? Against(ProofRecord o) => s.Expect == null ? s.Against : Matcher.For(s.Expect, o)?.Against ?? s.Expect.Against;

        void Compare(ProofRecord o, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, List<PluginInfo> damaged, IReadOnlySet<FormKey> leftOut, bool deleted)
        {
            if (leftOut.Contains(o.Key)) { o.NotChecked.Add("Mutagen can't read the patch's copy"); return; }
            // a master's copy Mutagen can't read is missing from the copies, or there with its EditorID alone
            var bases = copies.Where(c => c.Plugin.Index != patch.Index && damaged.All(d => d.Index != c.Plugin.Index)).ToList();
            if (Against(o) is { } wanted)
            {
                int at = bases.FindIndex(b => b.Plugin.FileName.Equals(wanted, StringComparison.OrdinalIgnoreCase));
                if (at >= 0)
                {
                    bases = bases[..(at + 1)];
                    damaged = damaged.Where(d => d.Index < bases[^1].Plugin.Index).ToList();
                }
                else if (damaged.Find(d => d.FileName.Equals(wanted, StringComparison.OrdinalIgnoreCase)) is { } gone) { o.NotChecked.Add($"Mutagen can't read {gone.FileName}'s copy"); return; }
                else if (s.Expect != null && Matcher.For(s.Expect, o)?.Against != null) { o.NotChecked.Add($"{wanted}, which the expectation file compares it with, doesn't have this record"); return; }
            }
            // an older copy must not stand in for a damaged one; one older than the newest whole copy isn't used at all
            int whole = bases.FindLast(b => !FieldCompare.IsPartial(b.Rec)).Plugin?.Index ?? -1;
            if (damaged.Find(d => d.Index > whole) is { } bad) { o.NotChecked.Add($"Mutagen can't read {bad.FileName}'s copy"); return; }
            if (bases.Count == 0) { o.NoMaster = true; return; }
            if (!bases.Any(b => b.Plugin.Mod.ModKey == o.Key.ModKey))
                r.Notes.Add($"{Name(o)}: {o.Key.ModKey.FileName}, which it belongs to, doesn't have it; compared with {bases[^1].Plugin.FileName}'s copy");
            o.EditorId ??= EditorId(bases[^1].Rec);   // a deleted override often keeps none
            var mine = copies.Single(c => c.Plugin.Index == patch.Index);
            var versions = bases.Append(mine).OrderBy(c => c.Plugin.Index).ToList();
            var infos = RecordVersions.Compare(o.Key, versions, s.Order.Plugins, out var typesDiffer);
            var v = infos.Single(i => i.Index == patch.Index);
            o.Against = v.BuiltOn ?? bases[^1].Plugin.FileName;
            if (typesDiffer) { o.TypeChanged = true; return; }
            if (deleted) { o.Changes.Add(new(Deleted, "deleted", "", null, null, null)); return; }   // what it keeps of its fields says nothing

            var from = bases.FindLast(b => b.Plugin.FileName == o.Against && !FieldCompare.IsPartial(b.Rec));
            if (from.Plugin == null) from = bases.FindLast(b => !FieldCompare.IsPartial(b.Rec));
            if (from.Plugin != null) (byteBase[o.Key], read[o.Key]) = (from.Plugin, (from.Rec, mine.Rec));
            else o.NotChecked.Add("every master's copy is a partial form, so the bytes weren't compared");

            // a field that can't be read in a master's copy was compared with an older one, unless a newer copy gave it
            var newer = new List<IMajorRecordGetter>();
            bool Given(string field) => newer.Any(n => FieldCompare.Provides(n, n.GetType().GetProperty(field)!, out _));
            var used = new List<VersionInfo> { v };
            foreach (var (_, rec, i) in versions.Zip(infos, (x, i) => (x.Plugin, x.Rec, i)).Where(x => x.i != v).Reverse())
            {
                i.Unreadable.RemoveAll(u => Given(u.Split(' ')[0]));
                used.Add(i);
                if (!FieldCompare.IsPartial(rec)) break;
                newer.Add(rec);
            }
            foreach (var i in used)
                foreach (var u in i.Unreadable)
                {
                    o.NotChecked.Add($"{i.Plugin}'s copy, field {u}");
                    o.UnreadFields.Add(u.Split(' ')[0]);
                }
            if (v.NotShown > 0) o.NotChecked.Add($"it has {v.NotShown:N0} more changes than the {TriageDetail.MaxPerRecord} the field compare lists");
            foreach (var c in v.Changes)
            {
                if (c.After.EndsWith(TriageDetail.PaddingOnly, StringComparison.Ordinal)) continue;   // the bytes say it
                bool removed = c.Kind == TriageDetail.Removed;
                FoundValue? In(IMajorRecordGetter? rec) =>
                    rec == null ? null : PatchValues.Find(c.Field, FieldCompare.Get(rec.GetType().GetProperty(c.Field)!, rec), c.Path);
                try
                {
                    var was = c.Kind == TriageDetail.Added ? null : In(versions.FirstOrDefault(x => x.Plugin.FileName == c.Base).Rec);
                    var now = removed ? null : In(mine.Rec);
                    if ((removed ? was : now) is not { } at) { o.NotChecked.Add($"{c.Path}: the value couldn't be found again"); o.UnreadFields.Add(c.Path); continue; }
                    // the field compare gives a list that was or becomes empty as one change; here it is its entries
                    if (at.List == null && PatchValues.Entries(was?.Value, now?.Value) is var (kind, entries))
                    {
                        o.Changes.AddRange(entries.Select((e, i) => new ProofChange($"{c.Path}[{i}]", kind, "", PatchValues.Text(e), c.Path, e)));
                        continue;
                    }
                    // an entry in another one's place (lists of one length are compared by position) is one removed and one added
                    if (at.List != null && c.Kind == TriageDetail.Changed && was != null)
                    {
                        o.Changes.Add(new(c.Path, "removed", c.Before, PatchValues.Text(was.Value), at.List, was.Value));
                        o.Changes.Add(new(c.Path, "added", "", PatchValues.Text(at.Value), at.List, at.Value));
                        continue;
                    }
                    o.Changes.Add(new(c.Path, Kind(c.Kind), c.Before, removed && at.List == null ? null : PatchValues.Text(at.Value), at.List, at.Value));
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { o.NotChecked.Add($"{c.Path}: the value can't be read ({e.GetType().Name})"); o.UnreadFields.Add(c.Path); }
            }
        }

        static string Kind(string detail) => detail switch
        {
            TriageDetail.Reordered or TriageDetail.Moved => "reordered",
            TriageDetail.TranslationsDropped => "translations dropped",
            TriageDetail.TranslationsAdded => "translations added",
            _ => detail,
        };

        // ---- bytes ----

        void Bytes()
        {
            if (byteBase.Count == 0) return;
            var (files, lists) = PatchSources.Styles(s.Order);
            Dictionary<FormKey, RecordLayout> Layouts(PluginInfo p, List<FormKey> keys) =>
                RecordLayouts.ReadMany(p, keys, files, lists.GetValueOrDefault(p.FileName) ?? [], 0, keepBody: true);
            foreach (var g in byteBase.GroupBy(b => b.Value.Index, b => b.Key))
            {
                var from = s.Order.Plugins.Single(p => p.Index == g.Key);
                var keys = g.ToList();
                if (RawDiffs.NumberingNote(from.FileName, patch.FileName, files, lists) != null) { Mapped(from, keys); continue; }
                var (old, mine) = (Layouts(from, keys), Layouts(patch, keys));
                foreach (var k in keys)
                {
                    var d = new RawDiff { Plugin = patch.FileName, Against = from.FileName };
                    var (a, b) = (old[k], mine[k]);
                    if (a.Body == null || b.Body == null) d.Problem = $"{(a.Body == null ? from : patch).FileName}'s copy: {a.Problem ?? b.Problem}";
                    else if (RawDiffs.Compare(d, a.Body, b.Body)) RawDiffs.CompareHeader(d, a, b);
                    if (d.Problem != null) records[k].NotChecked.Add($"its bytes can't be compared: {d.Problem}");
                    else Differ(records[k], from, d.Changes, d.Header.Any(h => h.Field == "flags"));
                }
            }
        }

        /// <summary>The bytes of records whose links the two plugins may store as different numbers.</summary>
        void Mapped(PluginInfo from, List<FormKey> keys)
        {
            var d = ByteDiff.Run(new(from.Path, patch.Path, Header)
            {
                // the same record in both plugins; no EditorID starts with a zero character, so nothing pairs by name
                Copies = true, OnlyPairs = true, Prefix = "\0", Pairs = keys.Select(k => (k.ToString(), k.ToString())).ToList(),
            });
            var why = d.Error ?? (d.Problems.Count > 0 ? string.Join("; ", d.Problems) : null);
            if (why != null)
            {
                File($"the bytes of {keys.Count:N0} record(s) weren't all compared with {from.FileName}: {why}");
                if (d.Error != null) return;
            }
            SameNumber(from, keys);
            var differ = d.Records.ToDictionary(x => FormKey.Factory(x.New));
            foreach (var k in keys)
            {
                var o = records[k];
                if (!differ.TryGetValue(k, out var x)) { if (why == null) Differ(o, from, [], false); }
                else
                {
                    Differ(o, from, x.Changes.Select(c => c.Raw), x.Header.Any(h => h.Field == "flags"));
                    // what a partial form doesn't hold isn't compared, so only the patch's own subrecords count there
                    foreach (var n in x.NotMapped.Where(n => !o.Partial || n.Why.StartsWith(patch.FileName + ":", StringComparison.OrdinalIgnoreCase)).GroupBy(n => n.Sig))
                        o.NotChecked.Add($"bytes: {n.Key} may hold a FormID that names another record in the two plugins ({n.First().Why})");
                }
                // ByteDiff's copies have an EditorID of their own, so it never reports one
                if (o.Changes.Any(c => c.Path == "EditorID")) o.Subrecords.Add("EDID");
            }
        }

        /// <summary>Links that Mutagen keeps as bytes (a ship arrival's XSAD) and that kept the number they have in the master, where it
        /// names another record: the fields and the bytes are the same, and the link is wrong.</summary>
        void SameNumber(PluginInfo from, List<FormKey> keys)
        {
            var files = ItmFields.Sources(s.Order.Plugins, p => p.Index == from.Index || p.Index == patch.Index);
            foreach (var f in files) f.Load(keys);
            var (old, now) = (files.Single(f => f.Name == from.FileName), files.Single(f => f.Name == patch.FileName));
            foreach (var k in keys)
                try
                {
                    foreach (var (sig, was, has) in ItmFields.OtherRecords(read[k].From, old, read[k].Mine, now))
                        records[k].Changes.Add(new(sig, "changed", was, has, null, null));
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { records[k].NotChecked.Add($"the links Mutagen keeps as bytes can't be compared ({e.GetType().Name}: {SafeText.OneLine(e.Message)})"); }
        }

        static void Differ(ProofRecord o, PluginInfo from, IEnumerable<RawChange> changes, bool flags)
        {
            o.BytesAgainst = from.FileName;
            // a partial form holds only what it changes: what it doesn't hold isn't removed
            o.Subrecords.AddRange(changes.Where(c => !o.Partial || c.Kind is not ("removed" or "moved")).Select(c => c.Sig).Distinct());
            if (flags) o.Subrecords.Add(HeaderFlags);
        }

        // ---- the cell or topic a record sits under ----

        void Parents(RecordIndex ix)
        {
            var wanted = byteBase.Where(b => records[b.Key].Changes.All(c => c.Kind != "deleted")).ToDictionary();
            if (wanted.Count == 0) return;
            var mine = Under(patch, [.. wanted.Keys], out var why);
            if (why != null) { File(why); return; }
            foreach (var k in wanted.Keys.Where(k => !mine.ContainsKey(k)).ToList()) wanted.Remove(k);
            foreach (var g in wanted.GroupBy(w => w.Value.Index, w => w.Key))
            {
                var from = s.Order.Plugins.Single(p => p.Index == g.Key);
                var old = Under(from, [.. g], out why);
                if (why != null) { File(why); continue; }
                foreach (var k in g)
                    if (old.GetValueOrDefault(k).Parent is var was && was != mine[k].Parent)
                        records[k].Changes.Add(new(mine[k].Topic ? ParentTopic : ParentCell, "moved", was?.ToString() ?? "(none)", mine[k].Parent.ToString(), null, null));
            }
        }

        /// <summary>The cell or topic each wanted record sits under, for the ones that sit under one.</summary>
        Dictionary<FormKey, (FormKey? Parent, bool Topic)> Under(PluginInfo p, HashSet<FormKey> wanted, out string? why)
        {
            var found = new Dictionary<FormKey, (FormKey? Parent, bool Topic)>();
            why = null;
            try
            {
                var (files, lists) = PatchSources.Styles(s.Order);
                var map = new IdMap(p.FileName, files[p.FileName].Style, lists[p.FileName].Select(m => (m, files.TryGetValue(m, out var x) ? x.Style : Style.Full)));
                FormKey? Key(uint id) => map.DecodeAsRead(id) is var d && files.TryGetValue(d.File, out var f) ? new FormKey(f.Key, IdMap.Mask(d.Local, f.Style)) : null;
                using var raw = new RawFile(p.Path);
                var w = new RawWalker(raw, deep: false, (_, _, _) => { });
                w.OnRecord = rec =>
                {
                    if ((w.CurrentTopic ?? w.CurrentCell) is not { } parent || Key(rec.FormId) is not { } k || !wanted.Contains(k)) return;
                    found.TryAdd(k, (Key(parent), w.CurrentTopic != null));
                };
                w.Walk();
                if (w.StoppedEarly != null) why = $"{p.FileName} can't be read to the end ({w.StoppedEarly}), so moved records weren't looked for";
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { why = $"{p.FileName} can't be read ({e.GetType().Name}), so moved records weren't looked for"; }
            return found;
        }
    }

    // ---- against the expectations ----

    sealed class Matcher(PatchExpectations x, PatchProofResult r)
    {
        static bool IsFor(string name, FormKey key, string? edid) =>
            FormKey.TryFactory(name, out var fk) ? fk == key : edid != null && name.Equals(edid, StringComparison.OrdinalIgnoreCase);

        public static ExpectedRecord? For(PatchExpectations x, ProofRecord o) => x.Records.FirstOrDefault(e => IsFor(e.Record, o.Key, o.EditorId));

        void Row(ProofKind k, ProofRecord o, string text) => r.Rows.Add(new(k, o.Key.ToString(), Name(o), text));

        public void Match()
        {
            foreach (var e in x.Records)
            {
                var hits = r.Overrides.Where(o => IsFor(e.Record, o.Key, o.EditorId)).ToList();
                var where = e.Record + (e.EditorId is { } n && n != e.Record ? $" {n}" : "");
                if (hits.Count > 1) r.Rows.Add(new(ProofKind.NotMet, null, where, $"{hits.Count} overrides have this name; give the FormID, such as {hits[0].Key}"));
                else if (hits.Count == 1 && For(x, hits[0]) != e) r.Rows.Add(new(ProofKind.NotMet, null, where, "the file lists this record more than once; only the first entry was used"));
                else if (hits.Count == 0)
                    r.Rows.Add(new(ProofKind.NotMet, null, where, r.New.Any(w => IsFor(e.Record, w.Key, w.EditorId))
                        ? "it is a new record of the patch, not an override; list it under \"newRecords\"" : "the patch doesn't override this record"));
            }
            foreach (var e in x.NewRecords)
            {
                var hits = r.New.Where(w => IsFor(e.Record, w.Key, w.EditorId)).ToList();
                if (hits.Count == 0) r.Rows.Add(new(ProofKind.NotMet, null, e.Record, "the patch doesn't add this record"));
                else if (hits.Count > 1) r.Rows.Add(new(ProofKind.NotMet, null, e.Record, $"{hits.Count} new records have this name; give the FormID, such as {hits[0].Key}"));
            }
            foreach (var w in r.New)
                if (!x.NewRecords.Any(e => IsFor(e.Record, w.Key, w.EditorId))) r.Rows.Add(new(ProofKind.Unexpected, w.Key.ToString(), $"{w.Sig} {w.Key} {w.EditorId}".TrimEnd(), "new record"));
            foreach (var o in r.Overrides) Record(o);
        }

        void Record(ProofRecord o)
        {
            var e = For(x, o);
            if (Broken(r, o)) return;
            if (e == null && o.Same) { r.Notes.Add($"{Name(o)}: the same as {o.Against}'s copy, and the file doesn't list it"); return; }
            if (o.Against != null) Fields(o, e?.Changes ?? []);   // else its NotChecked row says why
            Subrecords(o, e);
        }

        void Fields(ProofRecord o, List<ExpectedChange> expected)
        {
            var used = new HashSet<ProofChange>(ReferenceEqualityComparer.Instance);
            void Unmet(string field, string text) { if (!o.UnreadFields.Any(f => Covers(f, field) || Covers(field, f))) Row(ProofKind.NotMet, o, text); }
            var entries = expected.SelectMany(c => (c.Adds ?? []).Select(a => (c.Field, Entry: a, Kind: "added")).Concat((c.Removes ?? []).Select(d => (c.Field, Entry: d, Kind: "removed")))).ToList();
            // the entries given in full first, so one given by its FormID alone doesn't take another's
            foreach (var byName in new[] { false, true })
                foreach (var x in entries.ToList())
                {
                    var free = o.Changes.Where(h => h.Kind == x.Kind && h.List == x.Field && !used.Contains(h));
                    var hit = !byName ? free.FirstOrDefault(h => h.After == x.Entry) : FormKey.TryFactory(x.Entry, out var fk) ? free.FirstOrDefault(h => PatchValues.Names(h.Object, fk)) : null;
                    if (hit == null) continue;
                    used.Add(hit);
                    entries.Remove(x);
                }
            foreach (var x in entries) Unmet(x.Field, $"{x.Field}: no such entry is {x.Kind}, compared with {o.Against}: {Cut(x.Entry)}");
            foreach (var c in expected.Where(c => c.ValueText != null))
            {
                // a removed entry can have the path of one added in its place; its text isn't the patch's value
                if (o.Changes.Find(h => h.Path == c.Field && (c.Change == null ? h.Kind != "removed" || h.List == null : h.Kind == c.Change)) is { } at)
                {
                    used.Add(at);
                    if (at.After != c.ValueText) Row(ProofKind.NotMet, o, $"{c.Field}: expected {Cut(c.ValueText!)}, the patch has {Cut(at.After ?? "(not set)")}");
                    continue;
                }
                var below = o.Changes.Where(h => Covers(c.Field, h.Path)).Select(h => h.Path).ToList();
                Unmet(c.Field, below.Count == 0 ? NoChange(o, c) : $"{c.Field}: the change is reported as {string.Join(", ", below.Take(3))}{(below.Count > 3 ? ", ..." : "")}; give the value there");
            }
            foreach (var c in expected.Where(c => c.ValueText == null && c.Adds == null && c.Removes == null))
            {
                var at = o.Changes.Where(h => Covers(c.Field, h.Path) && (c.Change ?? h.Kind) == h.Kind).ToList();
                used.UnionWith(at);
                if (at.Count == 0) Unmet(c.Field, NoChange(o, c));
            }
            foreach (var h in o.Changes.Where(h => !used.Contains(h))) Row(ProofKind.Unexpected, o, Text(h));
        }

        static string NoChange(ProofRecord o, ExpectedChange c) => $"{c.Field}: {(c.Change != null ? $"no difference of the kind \"{c.Change}\"" : "no difference")} from {o.Against}'s copy";

        static bool Covers(string field, string path) =>
            path.StartsWith(field, StringComparison.Ordinal) && (path.Length == field.Length || path[field.Length] is '.' or '[');

        void Subrecords(ProofRecord o, ExpectedRecord? e)
        {
            // no change Mutagen reads: only the bytes tell the two copies apart
            var only = o.Changes.Count == 0 && o.NotChecked.Count == 0 ? "bytes only (every field reads the same)" : "bytes";
            if (e?.Subrecords is { } given)
            {
                foreach (var g in o.Subrecords.Except(given)) Row(ProofKind.Unexpected, o, $"{only}: {g} differs from {o.BytesAgainst}'s copy");
                if (o.BytesAgainst != null)
                    foreach (var g in given.Except(o.Subrecords)) Row(ProofKind.NotMet, o, $"bytes: {g} doesn't differ from {o.BytesAgainst}'s copy");
            }
            else if (o.Subrecords.Count == 0) return;
            else if (e == null || o.Changes.Count == 0) Row(ProofKind.Unexpected, o, $"{only}: {string.Join(", ", o.Subrecords)} differ{(o.Subrecords.Count == 1 ? "s" : "")} from {o.BytesAgainst}'s copy");
            else Row(ProofKind.NotChecked, o, "the file doesn't say which subrecords may differ. If the expected fields explain these, add " +
                                              $"\"subrecords\": [{string.Join(", ", o.Subrecords.Select(g => $"\"{g}\""))}]");
        }
    }

    // ---- the starter file ----

    /// <summary>The expectations that describe the patch as it is now, from a Run without expectations. A record that
    /// couldn't be compared in full is in the file with what is known; the result's rows say what is missing.</summary>
    public static PatchExpectations Starter(PatchProofResult r, string? against = null) => new()
    {
        Format = PatchExpectations.CurrentFormat, Patch = r.Patch, Against = against,
        Records = r.Overrides.Where(o => !o.NoMaster && !o.TypeChanged).Select(o => new ExpectedRecord
        {
            Record = o.Key.ToString(), Type = o.Sig, EditorId = o.EditorId, Changes = Expected(o), Subrecords = o.Subrecords.Count > 0 ? o.Subrecords : null,
        }).ToList(),
        NewRecords = r.New.Select(n => new ExpectedNew { Record = n.Key.ToString(), Type = n.Sig, EditorId = n.EditorId }).ToList(),
    };

    static List<ExpectedChange> Expected(ProofRecord o)
    {
        var l = new List<ExpectedChange>();
        // an entry put in another one's place keeps its place in the file: "adds" says nothing about the order
        var gone = o.Changes.Where(c => c.List != null && c.Kind == "removed").Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var g in o.Changes.Where(IsEntry).GroupBy(c => c.List!))
            l.Add(new() { Field = g.Key, Adds = Of(g, "added"), Removes = Of(g, "removed") });
        foreach (var c in o.Changes.Where(c => !IsEntry(c)))
            l.Add(new()
            {
                Field = c.Path, Change = c.Kind == "changed" || c.List != null ? null : c.Kind,
                Value = c.After != null ? JsonSerializer.SerializeToElement(c.After) : null,
            });
        return l;
        bool IsEntry(ProofChange c) => c.List != null && (c.Kind == "removed" || c.Kind == "added" && !gone.Contains(c.Path));
        static List<string>? Of(IEnumerable<ProofChange> g, string kind) => g.Where(c => c.Kind == kind).Select(c => c.After!).ToList() is { Count: > 0 } x ? x : null;
    }

    // ---- printing ----

    static string Cut(string s) => SafeText.OneLine(s.Length > ShownValue ? $"{s[..ShownValue]}... ({s.Length - ShownValue:N0} more characters)" : s);

    static string Text(ProofChange c) => c.Kind switch
    {
        "added" => $"{c.Path}: added: {Cut(c.After ?? "")}",
        "removed" => $"{c.Path}: removed: {Cut(c.After ?? c.Before)}",
        "deleted" => "the patch deletes this record",
        "reordered" or "translations dropped" or "translations added" => $"{c.Path}: {c.Kind}",
        _ => $"{c.Path}: {c.Kind}: {Cut(c.Before)} -> {Cut(c.After ?? "(not set)")}",
    };

    static string Label(ProofKind k) => k switch { ProofKind.Unexpected => "UNEXPECTED ", ProofKind.NotMet => "NOT MET    ", ProofKind.NoMaster => "NO MASTER  ", _ => "NOT CHECKED" };

    /// <summary>The report's lines. max: rows and notes shown at most (0 = all).</summary>
    public static IEnumerable<string> Lines(PatchProofResult r, int max)
    {
        if (r.Error != null) yield break;   // Summary says it
        foreach (var l in Shown(r.Rows, w => $"{Label(w.Kind)}  {SafeText.OneLine(w.Where)}: {SafeText.OneLine(w.Text)}", "rows")) yield return l;
        foreach (var l in Shown(r.Notes, n => $"note: {SafeText.OneLine(n)}", "notes")) yield return l;
        foreach (var g in r.Overrides.Where(o => o.Against != null).GroupBy(o => o.Against!).OrderByDescending(g => g.Count()))
            yield return $"compared with {SafeText.OneLine(g.Key)}: {Count(g.Count(), "override")}";
        if (r.New.Count > 0) yield return $"{Count(r.New.Count, "new record")}: what a new record holds isn't checked";

        IEnumerable<string> Shown<T>(List<T> all, Func<T, string> line, string what)
        {
            var n = max == 0 ? all.Count : Math.Min(max, all.Count);
            return all.Take(n).Select(line).Concat(n < all.Count ? [$"... and {all.Count - n:N0} more {what} (--max 0 or --json lists them all)"] : []);
        }
    }

    static string Count(int n, string one, string? many = null) => $"{n:N0} {(n == 1 ? one : many ?? one + "s")}";

    /// <summary>The result in one line, from the same rows the report prints.</summary>
    public static string Summary(PatchProofResult r)
    {
        if (r.Error != null) return $"CANNOT CHECK ({SafeText.OneLine(r.Error)})";
        var parts = new List<string>();
        void Add(ProofKind k, string one, string? many = null) { if (r.Count(k) is > 0 and var n) parts.Add(Count(n, one, many)); }
        Add(ProofKind.Unexpected, "unexpected change");
        Add(ProofKind.NotMet, "expectation not met", "expectations not met");
        Add(ProofKind.NoMaster, "override with no master copy to compare with", "overrides with no master copy to compare with");
        Add(ProofKind.NotChecked, "thing not checked", "things not checked");
        var of = $"{Count(r.Overrides.Count, "override")}, {Count(r.New.Count, "new record")}";
        if (!r.Checked) return $"{Count(r.Overrides.Sum(o => o.Changes.Count), "change")} in {of}" + (parts.Count > 0 ? "; " + string.Join(", ", parts) : "");
        return (!r.Complete ? "NOT PROVEN" : r.AsExpected ? "AS EXPECTED" : "NOT AS EXPECTED") + $" ({of}{(parts.Count > 0 ? "; " + string.Join(", ", parts) : "")})";
    }

    public static JsonObject Json(PatchProofResult r) => new()
    {
        ["patch"] = r.Patch, ["error"] = r.Error, ["complete"] = r.Complete, ["asExpected"] = r.Checked ? r.AsExpected : null,
        ["unexpected"] = r.Count(ProofKind.Unexpected), ["notMet"] = r.Count(ProofKind.NotMet), ["noMaster"] = r.Count(ProofKind.NoMaster), ["notChecked"] = r.Count(ProofKind.NotChecked),
        ["rows"] = new JsonArray(r.Rows.Select(w => (JsonNode)new JsonObject { ["kind"] = JsonNamingPolicy.CamelCase.ConvertName(w.Kind.ToString()), ["record"] = w.Record, ["where"] = w.Where, ["text"] = w.Text }).ToArray()),
        ["notes"] = new JsonArray(r.Notes.Select(n => (JsonNode)n).ToArray()),
        ["overrides"] = new JsonArray(r.Overrides.Select(o => (JsonNode)new JsonObject
        {
            ["record"] = o.Key.ToString(), ["type"] = o.Sig, ["editorId"] = o.EditorId, ["against"] = o.Against, ["bytesAgainst"] = o.BytesAgainst, ["partial"] = o.Partial,
            ["changes"] = new JsonArray(o.Changes.Select(c => (JsonNode)new JsonObject { ["path"] = c.Path, ["change"] = c.Kind, ["before"] = c.Before, ["after"] = c.After }).ToArray()),
            ["subrecords"] = new JsonArray(o.Subrecords.Select(g => (JsonNode)g).ToArray()),
        }).ToArray()),
        ["newRecords"] = new JsonArray(r.New.Select(n => (JsonNode)new JsonObject { ["record"] = n.Key.ToString(), ["type"] = n.Sig, ["editorId"] = n.EditorId }).ToArray()),
    };
}
