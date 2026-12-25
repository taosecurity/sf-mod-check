// The rename compare: two builds of one plugin after the plugin file, its EditorIDs, its scripts or its texts were
// renamed. Records pair by local FormID (RecordIndex keys a plugin's own records without its file name), and a name map
// says what each old name should have become, so an expected rename is no difference and what is left is the real change.
// A name map can also show the opposite: an old name that is still there in the new build.
// Every value of a record is read with Mutagen into a tree (RenameTree.cs), the old one through the map, and the two trees
// are compared. Records that hold the same content under another FormID and name are suggested as pairs, as guesses only.
using System.Text.Json.Nodes;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using SfModCheck.Conflict;

namespace SfModCheck;

public enum RenameKind { Plugin, Namespace, Prefix, Text }

/// <summary>One expected rename. Plugin: a plugin's file name (also a renamed master's). Namespace: a script namespace,
/// with its colon. Prefix: what names start with. Text: anything else, replaced wherever it stands. Namespace and Prefix
/// apply where a name starts, and never to the texts a player reads.</summary>
public sealed record RenamePair(RenameKind Kind, string Old, string New)
{
    static bool IsPlugin(string s) => Path.GetExtension(s).ToLowerInvariant() is ".esm" or ".esp" or ".esl";

    /// <summary>Reads OLD=NEW and tells the kind from its shape: a plugin's extension, a last colon, a last underscore,
    /// or else text. Null, with the reason, when it isn't a pair.</summary>
    public static RenamePair? Parse(string pair, out string? error)
    {
        error = null;
        var at = pair.IndexOf('=');
        if (at <= 0 || at == pair.Length - 1) { error = $"\"{pair}\" isn't a rename: write OLD=NEW, with a name on both sides"; return null; }
        var (o, n) = (pair[..at], pair[(at + 1)..]);
        if (IsPlugin(o) != IsPlugin(n)) { error = $"\"{pair}\": give the file extension on both sides to rename a plugin"; return null; }
        if (IsPlugin(o)) return new(RenameKind.Plugin, o, n);
        if (o.EndsWith(':') != n.EndsWith(':')) { error = $"\"{pair}\": end both sides with a colon to rename a script namespace"; return null; }
        return new(o.EndsWith(':') ? RenameKind.Namespace : o.EndsWith('_') ? RenameKind.Prefix : RenameKind.Text, o, n);
    }

    public override string ToString() => $"{Old}={New}";
}

/// <summary>What to compare. MasterHeader finds a master's header by file name (null = not found), for both
/// plugins unless OldMasterHeader is given: a master can have another type beside each of them. The old plugin's own
/// file name is mapped to the new one's unless Map names it.</summary>
public sealed record RenameDiffSettings(string Old, string New, Func<string, RawHeader?> MasterHeader)
{
    public Func<string, RawHeader?>? OldMasterHeader { get; init; }
    public IReadOnlyList<RenamePair> Map { get; init; } = [];
}

/// <summary>An EditorID that changed (Expected: as the map says), or one the map should have changed and didn't (Kept).</summary>
public sealed record ChangedEditorId(string Sig, string Key, string? Old, string? New, bool Expected)
{
    public bool Kept => Old == New;
}

/// <summary>One value that differs. Kind: changed, added, removed, or one of TriageDetail's two for a list in another order.
/// ToGuess: a link to a record that is only a guessed pair of the one it named before.</summary>
public sealed record RenameChange(string Path, string Kind, string? Old, string? New, bool ToGuess = false);

/// <summary>A compared record that differs. OldNames: values that still hold a name the map renames.</summary>
public sealed class RenameDiffRecord
{
    public required string Sig, Key;
    public string? OldKey, EditorId;
    public List<RenameChange> Changes = [];
    public List<(string Path, string Value)> OldNames = [];
}

public sealed record LoneRecord(string Sig, string Key, string? EditorId);

public sealed class RenameDiffResult
{
    public required string Old, New;
    /// <summary>Why nothing was compared, or null.</summary>
    public string? Error;
    /// <summary>The renames used, and how many names each one matched in the old build.</summary>
    public List<(RenamePair Pair, bool Automatic, int Used)> Map = [];
    public List<HeaderChange> Header = [];
    public List<ChangedEditorId> EditorIds = [];
    /// <summary>Records compared: the same without any rename, equal once the renames are taken away, and different.</summary>
    public int Same, NamesOnly;
    /// <summary>Records with a part that couldn't be read and no difference in the rest.</summary>
    public int PartlyCompared;
    /// <summary>The records that differ, or that still hold an old name.</summary>
    public List<RenameDiffRecord> Records = [];
    /// <summary>Records found again by type and name under a new FormID.</summary>
    public List<(string Sig, string OldKey, string NewKey, string? EditorId)> Renumbered = [];
    /// <summary>FormIDs that name a record of another type now.</summary>
    public List<(string Key, string OldSig, string? OldEditorId, string NewSig, string? NewEditorId)> Reused = [];
    public List<LoneRecord> OnlyOld = [], OnlyNew = [];
    /// <summary>Guesses only: records left over on both sides whose content is the same. Values: how many set values
    /// agree. One record on each side is a guessed pair; more is a group nothing tells apart.</summary>
    public List<(string Sig, List<LoneRecord> Old, List<LoneRecord> New, int Values)> Guesses = [];
    /// <summary>What wasn't compared, and why. Complete is false when there is any.</summary>
    public List<string> Problems = [];

    public int Changed => Records.Count(r => r.Changes.Count > 0);
    public int OldNamesOnly => Records.Count(r => r.Changes.Count == 0);
    public int Compared => Same + NamesOnly + PartlyCompared + Records.Count;
    public int OldNames => Records.Sum(r => r.OldNames.Count) + EditorIds.Count(e => e.Kept);
    public int Unexpected => EditorIds.Count(e => !e.Kept && !e.Expected);
    public bool Complete => Error == null && Problems.Count == 0;
    /// <summary>Whether anything is left that the name map doesn't explain.</summary>
    public bool Differs => Records.Count + OnlyOld.Count + OnlyNew.Count + Renumbered.Count + Unexpected + OldNames > 0 || Header.Any(h => h.Real);
}

/// <summary>The renames, applied to one text in one pass, so a new name is never renamed again. At each place the
/// longest old name wins.</summary>
sealed class NameMap(IEnumerable<RenamePair> pairs)
{
    readonly List<RenamePair> order = pairs.Where(p => p.Old != p.New).OrderByDescending(p => p.Old.Length).ToList();
    readonly Dictionary<RenamePair, int> used = [];

    public int Used(RenamePair p) => used.GetValueOrDefault(p);
    /// <summary>Whether a name found counts as used: only in what is compared, not while pairing.</summary>
    public bool Counting;
    public void Count(RenamePair p) => used[p] = Used(p) + 1;

    static StringComparison Case(RenamePair p) => p.Kind == RenameKind.Plugin ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>shown: a text a player reads, where only plugin and text renames apply.</summary>
    public string Apply(string s, bool shown)
    {
        var can = order.Where(p => !(shown && p.Kind is RenameKind.Namespace or RenameKind.Prefix) && s.Contains(p.Old, Case(p))).ToList();
        if (can.Count == 0) return s;
        var b = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length;)
        {
            if (can.Find(p => At(s, i, p)) is not { } hit) { b.Append(s[i++]); continue; }
            b.Append(hit.New);
            i += hit.Old.Length;
            if (Counting) Count(hit);
        }
        return b.ToString();
    }

    static bool At(string s, int i, RenamePair p)
    {
        if (string.Compare(s, i, p.Old, 0, p.Old.Length, Case(p)) != 0) return false;
        if (p.Kind != RenameKind.Text && i > 0 && char.IsLetterOrDigit(s[i - 1])) return false;
        if (p.Kind == RenameKind.Plugin && i > 1 && s[i - 1] is '-' or '_' or '.' && char.IsLetterOrDigit(s[i - 2])) return false;   // Patch-OldMod.esm is another plugin
        if (p.Kind == RenameKind.Plugin && i + p.Old.Length < s.Length && char.IsLetterOrDigit(s[i + p.Old.Length])) return false;
        // the new name can hold the old one (Ab_ -> BejAb_): a name that is already new stays
        for (int k = p.New.IndexOf(p.Old, Case(p)); k >= 0; k = p.New.IndexOf(p.Old, k + 1, Case(p)))
            if (i >= k && string.Compare(s, i - k, p.New, 0, p.New.Length, Case(p)) == 0) return false;
        return true;
    }
}

public static class RenameDiff
{
    public const int MaxChanges = 20;

    public static RenameDiffResult Run(RenameDiffSettings s)
    {
        var r = new RenameDiffResult { Old = Path.GetFileName(s.Old), New = Path.GetFileName(s.New) };
        if (s.Map.GroupBy(p => p.Kind == RenameKind.Plugin ? p.Old.ToLowerInvariant() : p.Old, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        { r.Error = $"the name {twice.Key} is renamed twice ({string.Join(", ", twice)}); give each old name once"; return r; }
        var a = RecordIndex.Build(s.Old, s.OldMasterHeader ?? s.MasterHeader, out var error);
        if (a == null) { r.Error = error; return r; }
        var b = RecordIndex.Build(s.New, s.MasterHeader, out error);
        if (b == null) { r.Error = error; return r; }
        new Work(s, r, a, b).Run();
        return r;
    }

    sealed class Work
    {
        readonly RenameDiffResult r;
        readonly RecordIndex a, b;
        readonly List<RenamePair> all;
        readonly bool automatic;
        readonly NameMap map;
        /// <summary>An old master's name (lower case) to its new one.</summary>
        readonly Dictionary<string, string> files = [];
        readonly Dictionary<RecKey, RecKey> renumbered = [], guessed = [];
        readonly HashSet<RecKey> loneOld = [], loneNew = [];
        readonly List<(RecKey Old, RecKey New)> pairs = [];
        /// <summary>Same FormID and type, but a name the map doesn't expect: a renamed record, or another one that has the
        /// FormID now. Left over until Guess has looked for the same content elsewhere.</summary>
        readonly List<(RecKey Old, RecKey New)> doubtful = [];

        public Work(RenameDiffSettings s, RenameDiffResult r, RecordIndex a, RecordIndex b)
        {
            (this.r, this.a, this.b) = (r, a, b);
            all = [.. s.Map];
            automatic = !Same(r.Old, r.New) && !all.Any(p => p.Kind == RenameKind.Plugin && Same(p.Old, r.Old));
            if (automatic) all.Add(new(RenameKind.Plugin, r.Old, r.New));
            map = new(all);
        }

        static bool Same(string x, string y) => x.Equals(y, StringComparison.OrdinalIgnoreCase);

        string OldSide => Same(r.Old, r.New) ? "the old file" : r.Old;
        string NewSide => Same(r.Old, r.New) ? "the new file" : r.New;

        public void Run()
        {
            if (!Masters()) return;
            foreach (var (ix, side) in new[] { (a, OldSide), (b, NewSide) })
            {
                if (ix.Duplicates > 0) r.Problems.Add($"{side} stores {ix.Duplicates:N0} record(s) more than once; only the first copy of each was compared");
                foreach (var m in ix.UnknownMasters) r.Problems.Add($"{side}'s master {m} wasn't found, so it was taken as a full master; links to it may be read wrongly");
            }
            Pair();
            using var old = Side.Open(a, OldSide, r.Problems);
            using var now = Side.Open(b, NewSide, r.Problems);
            if (old != null && now != null)
            {
                var alike = Guess(old, now);
                Settle();
                foreach (var (o, n, values) in alike)
                {
                    var (x, y) = (o.Where(loneOld.Contains).ToList(), n.Where(loneNew.Contains).ToList());
                    if (x.Count > 0 && y.Count > 0) r.Guesses.Add((a.Records[x[0]].Sig, x.Select(k => Lone(a, k, r.Old)).ToList(), y.Select(k => Lone(b, k, r.New)).ToList(), values));
                }
                map.Counting = true;
                Header(old, now);
                Compare(old, now);
                foreach (var side in new[] { old, now })
                    if (side.TextsMissing > 0) r.Problems.Add($"{side.Name}: {side.TextsMissing:N0} text(s) couldn't be read; put its string tables (the Strings folder or its .ba2) next to it");
            }
            else Settle();
            r.Map.AddRange(all.Select(p => (p, automatic && p == all[^1], map.Used(p))));
        }

        /// <summary>The old plugin's masters under their new names.</summary>
        bool Masters()
        {
            foreach (var p in all.Where(p => p.Kind == RenameKind.Plugin))
                if (a.Header.Masters.Any(m => Same(m, p.Old))) { files[p.Old.ToLowerInvariant()] = p.New; map.Count(p); }
            var names = a.Header.Masters.Select(NewFile).ToList();
            if (names.Find(n => Same(n, r.New) && !a.Header.Masters.Contains(r.New, StringComparer.OrdinalIgnoreCase)) != null)
                r.Error = $"the name map turns a master of {OldSide} into {r.New} itself; this compare can't follow records from a master into the plugin";
            else if (names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } g && files.Count > 0)
                r.Error = $"the name map gives two masters of {OldSide} the name {g.Key}; give each plugin its own new name";
            return r.Error == null;
        }

        string NewFile(string file) => files.GetValueOrDefault(file.ToLowerInvariant(), file);

        /// <summary>An old record's key as the new build should have it when its FormID was kept.</summary>
        RecKey Kept(RecKey k) => k.Own ? k : k with { File = NewFile(k.File).ToLowerInvariant() };

        // ---- which records are compared ----

        void Pair()
        {
            bool Paired(string? x, string? y) => x == y || x != null && y != null && Same(map.Apply(x, false), y);
            var left = new HashSet<RecKey>();
            var taken = new HashSet<RecKey>();
            foreach (var (k, o) in a.Records)
            {
                var at = Kept(k);
                // an own record whose name doesn't fit waits: its FormID may name another record now
                if (b.Records.TryGetValue(at, out var n) && n.Sig == o.Sig && (!k.Own || Paired(o.EditorId, n.EditorId))) { pairs.Add((k, at)); taken.Add(at); }
                else left.Add(k);
            }
            static Dictionary<(string, string), List<RecKey>> ByName(IEnumerable<(RecKey Key, string Sig, string? Name)> l) =>
                l.Where(x => x.Key.Own && !string.IsNullOrEmpty(x.Name)).GroupBy(x => (x.Sig, x.Name!.ToLowerInvariant())).ToDictionary(g => g.Key, g => g.Select(x => x.Key).ToList());
            foreach (var name in new Func<string, string>[] { x => map.Apply(x, false), x => x })
            {
                var olds = ByName(left.Select(k => (k, a.Records[k].Sig, a.Records[k].EditorId is { } e ? name(e) : null)));
                var news = ByName(b.Records.Where(x => !taken.Contains(x.Key)).Select(x => (x.Key, x.Value.Sig, x.Value.EditorId)));
                foreach (var (id, o) in olds)
                {
                    if (o.Count != 1 || !news.TryGetValue(id, out var n) || n.Count != 1) continue;
                    pairs.Add((o[0], n[0]));
                    taken.Add(n[0]);
                    left.Remove(o[0]);
                    if (o[0] == n[0]) continue;
                    renumbered[o[0]] = n[0];
                    r.Renumbered.Add((id.Item1, o[0].Show(r.Old), n[0].Show(r.New), b.Records[n[0]].EditorId));
                }
            }
            foreach (var k in left)
            {
                var at = Kept(k);
                if (b.Records.TryGetValue(at, out var n) && n.Sig == a.Records[k].Sig && !taken.Contains(at)) doubtful.Add((k, at));
                loneOld.Add(k);
            }
            loneNew.UnionWith(b.Records.Keys.Where(k => !taken.Contains(k)));
        }

        /// <summary>Pairs the doubtful records that no guess took, and lists what is left over.</summary>
        void Settle()
        {
            var guessedNew = guessed.Values.ToHashSet();
            foreach (var p in doubtful.Where(p => !guessed.ContainsKey(p.Old) && !guessedNew.Contains(p.New)))
            {
                pairs.Add(p);
                loneOld.Remove(p.Old);
                loneNew.Remove(p.New);
            }

            foreach (var (k, o) in a.Records)
                if (b.Records.TryGetValue(Kept(k), out var n) && n.Sig != o.Sig) r.Reused.Add((Kept(k).Show(r.New), o.Sig, o.EditorId, n.Sig, n.EditorId));
            r.OnlyOld.AddRange(Sorted(loneOld, a).Select(k => Lone(a, k, r.Old)));
            r.OnlyNew.AddRange(Sorted(loneNew, b).Select(k => Lone(b, k, r.New)));
            pairs.Sort((x, y) => Order(a.Records[x.Old].Sig, x.Old).CompareTo(Order(a.Records[y.Old].Sig, y.Old)));
        }

        static (string, string, uint) Order(string sig, RecKey k) => (sig, k.File, k.Local);
        static IEnumerable<RecKey> Sorted(IEnumerable<RecKey> keys, RecordIndex ix) => keys.OrderBy(k => Order(ix.Records[k].Sig, k));
        static LoneRecord Lone(RecordIndex ix, RecKey k, string file) => new(ix.Records[k].Sig, k.Show(file), ix.Records[k].EditorId);

        // ---- the two trees ----

        RenameTree Tree(Side side, bool old, bool loose) => new()
        {
            Text = old ? map.Apply : (x, _) => x,
            TextMissing = () => side.TextsMissing++,
            Link = fk =>
            {
                var k = DiffFields.KeyOf(fk, side.Mod.Mod.ModKey);
                var ix = old ? a : b;
                var shown = k.Show(old ? r.Old : r.New) + (ix.Records.TryGetValue(k, out var i) && !string.IsNullOrEmpty(i.EditorId) ? " " + i.EditorId : "");
                // for a guess, a link to another record that is left over names only its type
                if (loose && (old ? loneOld : loneNew).Contains(k)) return ($"a {i.Sig} without a pair", shown, k, false);
                if (old && k.Own && loneOld.Contains(k)) return ($"{k.Show("")}, which is gone", shown, k, false);   // its FormID may name another record now
                var to = old ? NewKey(k) : k;
                return (to.Show(""), shown, k, to != k);
            },
        };

        RecKey NewKey(RecKey k) => renumbered.TryGetValue(k, out var n) ? n : Kept(k);

        /// <summary>Finds left-over records with the same content on both sides. Returns the groups of several that nothing
        /// tells apart.</summary>
        List<(List<RecKey> Old, List<RecKey> New, int Values)> Guess(Side old, Side now)
        {
            var alike = new List<(List<RecKey>, List<RecKey>, int)>();
            RenameNode? Root(Side side, bool isOld, RecKey k)
            {
                if (!side.Records.TryGetValue(k, out var rec)) return null;
                var tree = Tree(side, isOld, loose: true);
                var root = tree.Build(rec);
                return root.Unread || root.Values == 0 ? null : root;
            }
            Dictionary<(string Sig, int Hash), List<RecKey>> ByContent(Side side, bool isOld, HashSet<RecKey> lone, HashSet<string> sigs)
            {
                var ix = isOld ? a : b;
                var found = new Dictionary<(string, int), List<RecKey>>();
                foreach (var k in Sorted(lone, ix).Where(k => k.Own && sigs.Contains(ix.Records[k].Sig)))
                    if (Root(side, isOld, k) is { } root) (found.TryGetValue((ix.Records[k].Sig, root.Hash), out var l) ? l : found[(ix.Records[k].Sig, root.Hash)] = []).Add(k);
                return found;
            }
            var sigs = loneOld.Select(k => a.Records[k].Sig).Intersect(loneNew.Select(k => b.Records[k].Sig)).ToHashSet();
            if (sigs.Count == 0) return alike;
            var missing = (old.TextsMissing, now.TextsMissing);
            var (olds, news) = (ByContent(old, true, loneOld, sigs), ByContent(now, false, loneNew, sigs));
            var sameId = doubtful.ToDictionary(p => p.Old, p => p.New);
            foreach (var (id, o) in olds)
            {
                if (!news.TryGetValue(id, out var n)) continue;
                var first = Root(old, true, o[0])!;
                o.RemoveAll(k => !RenameNode.Same(Root(old, true, k)!, first));
                n.RemoveAll(k => !RenameNode.Same(Root(now, false, k)!, first));
                // the same content under the same FormID is that record
                var kept = o.Where(k => sameId.TryGetValue(k, out var at) && n.Contains(at)).ToHashSet();
                n.RemoveAll(k => kept.Any(x => sameId[x] == k));
                o.RemoveAll(kept.Contains);
                if (o.Count == 0 || n.Count == 0) continue;
                if (o.Count == 1 && n.Count == 1) { guessed[o[0]] = n[0]; r.Guesses.Add((id.Sig, [Lone(a, o[0], r.Old)], [Lone(b, n[0], r.New)], first.Values)); }
                else alike.Add((o, n, first.Values));
            }
            (old.TextsMissing, now.TextsMissing) = missing;   // counted when a record is compared
            return alike;
        }

        void Compare(Side old, Side now)
        {
            int notFound = 0;
            bool lines = pairs.Any(p => a.Records[p.Old].Sig == "INFO");
            var (oldTopics, newTopics) = lines ? (Topics(old), Topics(now)) : ([], []);
            foreach (var (ok, nk) in pairs)
            {
                var (o, n) = (a.Records[ok], b.Records[nk]);
                var name = $"{n.Sig} {nk.Show(r.New)}{Edid(n.EditorId)}";
                bool renamed = false;
                if (o.EditorId != n.EditorId)
                {
                    renamed = o.EditorId != null && map.Apply(o.EditorId, false) == n.EditorId;
                    r.EditorIds.Add(new(n.Sig, nk.Show(r.New), o.EditorId, n.EditorId, renamed));
                }
                else if (nk.Own && o.EditorId != null && map.Apply(o.EditorId, false) != n.EditorId) r.EditorIds.Add(new(n.Sig, nk.Show(r.New), o.EditorId, n.EditorId, false));

                if (!old.Records.TryGetValue(ok, out var x) || !now.Records.TryGetValue(nk, out var y)) { notFound++; continue; }
                var (ta, tb) = (Tree(old, true, false), Tree(now, false, false));
                var (ra, rb) = (ta.Build(x), tb.Build(y));
                foreach (var why in ta.Unread.Select(u => $"{OldSide}: {u}").Concat(tb.Unread.Select(u => $"{NewSide}: {u}"))) r.Problems.Add($"{name}: not compared in {why}");
                var rec = new RenameDiffRecord { Sig = n.Sig, Key = nk.Show(r.New), OldKey = ok.Local == nk.Local ? null : ok.Show(r.Old), EditorId = n.EditorId };
                Parent(rec, "(parent cell)", o.Cell, n.Cell);
                if (o.Cell == null || n.Cell == null) Parent(rec, "(parent worldspace)", o.World, n.World);
                if (oldTopics.TryGetValue(ok, out var from) && newTopics.TryGetValue(nk, out var into)) Parent(rec, "(parent topic)", from, into);
                new RenameTreeDiff(rec, (k, l) => guessed.TryGetValue(k, out var g) && g == l).Walk("", ra, rb);
                if (rec.Changes.Count + rec.OldNames.Count > 0) r.Records.Add(rec);
                else if (ra.Unread || rb.Unread) r.PartlyCompared++;
                else if (renamed || ra.Mapped) r.NamesOnly++;
                else r.Same++;
            }
            if (notFound > 0) r.Problems.Add($"{notFound:N0} record(s) weren't compared, because Mutagen didn't read them");
        }

        void Parent(RenameDiffRecord rec, string what, RecKey? o, RecKey? n)
        {
            if (o == n && o == null) return;
            // a parent that is gone isn't the record that has its FormID now
            if (o is not { } k || loneOld.Contains(k) || NewKey(k) != n) rec.Changes.Add(new(what, "changed", o?.Show(r.Old), n?.Show(r.New)));
        }

        /// <summary>The topic each dialogue line sits under.</summary>
        Dictionary<RecKey, RecKey> Topics(Side side)
        {
            var found = new Dictionary<RecKey, RecKey>();
            var self = side.Mod.Mod.ModKey;
            try
            {
                foreach (var q in side.Mod.Mod.Quests)
                    foreach (var t in q.DialogTopics)
                        foreach (var i in t.Responses) found.TryAdd(DiffFields.KeyOf(i.FormKey, self), DiffFields.KeyOf(t.FormKey, self));
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { r.Problems.Add($"{side.Name}: not every dialogue line's topic could be read ({e.GetType().Name}: {SafeText.OneLine(e.Message)})"); }
            return found;
        }

        void Header(Side old, Side now)
        {
            var h = a.Header;
            r.Header = PluginDiff.HeaderChanges(new RawHeader { Flags = h.Flags, FormVersion = h.FormVersion, Version = h.Version, NumRecords = h.NumRecords, NextObjectId = h.NextObjectId, Masters = h.Masters.Select(NewFile).ToList() }, b.Header);
            foreach (var (what, x, y) in new[] { ("author", old.Mod.Mod.ModHeader.Author, now.Mod.Mod.ModHeader.Author), ("description", old.Mod.Mod.ModHeader.Description, now.Mod.Mod.ModHeader.Description) })
            {
                if (map.Apply(x ?? "", true) == (y ?? "")) continue;
                map.Counting = false;
                bool left = y != null && map.Apply(y, true) != y;   // a new version's text is no change, an old name left in it is
                map.Counting = true;
                static string Text(string? v) => v == null ? "(not set)" : SafeText.OneLine($"\"{v}\"");
                r.Header.Add(new($"{what}{(left ? " still has an old name" : "")}: {(x == y ? "" : Text(x) + " -> ")}{Text(y)}", left));
            }
        }
    }

    /// <summary>One build read with Mutagen.</summary>
    sealed class Side : IDisposable
    {
        public required string Name;
        public required BytesView Mod;
        public int TextsMissing;
        public readonly Dictionary<RecKey, IMajorRecordGetter> Records = [];

        public static Side? Open(RecordIndex ix, string name, List<string> problems)
        {
            BytesView mod;
            try { mod = Clean.OpenView(ix.Path, null, new BinaryReadParameters { MasterFlagsLookup = DiffFields.Styles(ix) }); }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                problems.Add($"no record was compared: Mutagen can't open {name} ({e.GetType().Name}: {SafeText.OneLine(e.Message)})");
                return null;
            }
            var side = new Side { Name = name, Mod = mod };
            var self = mod.Mod.ModKey;
            RecordWalk.Each(new PluginInfo(0, name, false, ix.Header.Masters, mod.Mod), rec => side.Records.TryAdd(DiffFields.KeyOf(rec.FormKey, self), rec),
                (group, e) => problems.Add($"{name}: Mutagen can't read every {group} record ({e.GetType().Name}: {SafeText.OneLine(e.Message)})"));
            return side;
        }

        public void Dispose() => Mod.Dispose();
    }

    // ---- the report ----

    static string Edid(string? e) => string.IsNullOrEmpty(e) ? "" : " " + SafeText.OneLine(e);

    /// <summary>A value on one line. A long one is cut to the part where it starts to differ from the other.</summary>
    static string Window(string? v, string? other, CutShort by)
    {
        const int Max = 160, Before = 40;
        if (v == null) return "(not set)";
        if (by.All || v.Length <= Max) return SafeText.OneLine(v);
        by.Count();
        int from = 0;
        if (other != null)
        {
            while (from < v.Length && from < other.Length && v[from] == other[from]) from++;
            from = Math.Clamp(from - Before, 0, v.Length - Max);
        }
        return SafeText.OneLine($"{(from > 0 ? "..." : "")}{v.Substring(from, Max)}{(from + Max < v.Length ? "..." : "")} ({v.Length:N0} characters)");
    }

    static string Count(int n, string one, string? many = null) => $"{n:N0} {(n == 1 ? one : many ?? one + "s")}";

    /// <summary>The text report, without the RESULT line. max: rows of each list (0 = all).</summary>
    public static List<string> Lines(RenameDiffResult r, int max)
    {
        if (r.Error != null) return [SafeText.OneLine(r.Error)];
        var l = new List<string> { $"{r.Old} -> {r.New}, records matched by FormID" };
        var by = new CutShort(max == 0);
        bool one = r.Old.Equals(r.New, StringComparison.OrdinalIgnoreCase);   // both files have the same name
        void Rows<T>(string head, IReadOnlyCollection<T> rows, Func<T, IEnumerable<string>> show)
        {
            if (rows.Count == 0) return;
            l.Add(head);
            foreach (var x in max > 0 ? rows.Take(max) : rows) l.AddRange(show(x));
            if (max > 0 && rows.Count > max) l.Add($"  ... and {rows.Count - max:N0} more; --max 0 shows all");
        }
        int alike = by.All ? int.MaxValue : 5;   // of each side, in a group of records that are all alike
        Rows("expected renames:", r.Map, m => [$"  {SafeText.OneLine(m.Pair.ToString())}  ({Kind(m.Pair.Kind)}{(m.Automatic ? ", from the file names" : "")}): {(m.Used == 0 ? "matched nothing" : $"matched {Count(m.Used, "name")}")}"]);
        Rows("plugin header:", r.Header, h => [$"  {(h.Real ? "" : "(for information) ")}{SafeText.OneLine(h.Text)}"]);
        Rows($"EditorIDs ({r.EditorIds.Count:N0}):", r.EditorIds.OrderBy(e => e.Expected).ToList(),
            e => [$"  {e.Sig} {e.Key} {SafeText.OneLine(e.Old) ?? "(none)"}{(e.Kept ? "  STILL THE OLD NAME" : $" -> {SafeText.OneLine(e.New) ?? "(none)"}{(e.Expected ? "" : "  NOT EXPECTED")}")}"]);
        Rows($"records that differ ({r.Records.Count:N0}):", r.Records, rec => Record(rec, by));
        Rows($"new FormID, same type and name ({r.Renumbered.Count:N0}):", r.Renumbered, x => [$"  {x.Sig} {x.OldKey} -> {x.NewKey}{Edid(x.EditorId)}"]);
        Rows($"FormIDs used for another record type now ({r.Reused.Count:N0}):", r.Reused, x => [$"  {x.Key} {x.OldSig}{Edid(x.OldEditorId)} -> {x.NewSig}{Edid(x.NewEditorId)}"]);
        Rows($"only in {(one ? "the old file" : r.Old)} ({r.OnlyOld.Count:N0}):", r.OnlyOld, x => ["  " + Show(x)]);
        Rows($"only in {(one ? "the new file" : r.New)} ({r.OnlyNew.Count:N0}):", r.OnlyNew, x => ["  " + Show(x)]);
        Rows($"GUESSES: the same content under another FormID and name ({r.Guesses.Count:N0}). Check each one:", r.Guesses, g =>
            g.Old.Count == 1 && g.New.Count == 1 ? [$"  {Show(g.Old[0])} -> {Show(g.New[0])}  ({Count(g.Values, "set value agrees", "set values agree")})"]
            : [$"  {g.Sig}: {Count(g.Old.Count, "old record")} and {Count(g.New.Count, "new record")} are all alike, so none is paired: {string.Join(", ", g.Old.Take(alike).Concat(g.New.Take(alike)).Select(x => x.Key))}{(Math.Max(0, g.Old.Count - alike) + Math.Max(0, g.New.Count - alike) is > 0 and var more ? $", and {more:N0} more; --max 0 shows all" : "")}"]);
        Rows("NOT COMPARED:", r.Problems, p => ["  " + SafeText.OneLine(p)]);
        if (by.Values > 0) l.Add($"  {by.Note}");
        return l;
    }

    static string Show(LoneRecord x) => $"{x.Sig} {x.Key}{Edid(x.EditorId)}";

    static string Kind(RenameKind k) => k switch { RenameKind.Plugin => "plugin", RenameKind.Namespace => "script namespace", RenameKind.Prefix => "prefix", _ => "text" };

    static IEnumerable<string> Record(RenameDiffRecord rec, CutShort by)
    {
        yield return $"  {rec.Sig} {rec.Key}{Edid(rec.EditorId)}{(rec.OldKey != null ? $"  (was {rec.OldKey})" : "")}";
        int cap = by.All ? int.MaxValue : MaxChanges;
        foreach (var c in rec.Changes.Take(cap))
            yield return $"    {SafeText.OneLine(c.Path)}: " + c.Kind switch
            {
                "changed" => $"{Window(c.Old, c.New, by)} -> {Window(c.New, c.Old, by)}{(c.ToGuess ? "  (a guessed pair)" : "")}",
                "added" => $"added {Window(c.New, null, by)}",
                "removed" => $"removed {Window(c.Old, null, by)}",
                _ => c.Kind,
            };
        if (rec.Changes.Count > cap) yield return $"    ... and {rec.Changes.Count - cap:N0} more; --max 0 shows all";
        foreach (var (path, value) in rec.OldNames.Take(cap)) yield return $"    {SafeText.OneLine(path)}: STILL AN OLD NAME: {Window(value, null, by)}";
        if (rec.OldNames.Count > cap) yield return $"    ... and {Count(rec.OldNames.Count - cap, "more old name")}; --max 0 shows all";
    }

    /// <summary>The RESULT line's text, counted from the rows the report prints.</summary>
    public static string Summary(RenameDiffResult r)
    {
        if (r.Error != null) return $"CANNOT COMPARE ({SafeText.OneLine(r.Error)})";
        var l = new List<string> { $"{Count(r.Compared, "record")} compared: {r.Same:N0} the same, {r.NamesOnly:N0} with only expected renames, {r.Changed:N0} changed" };
        if (r.OldNamesOnly > 0) l[0] += $", {r.OldNamesOnly:N0} with only old names left";
        if (r.PartlyCompared > 0) l[0] += $", {r.PartlyCompared:N0} only partly compared";
        void Add(int n, string text) { if (n > 0) l.Add(text); }
        Add(r.Unexpected, $"{Count(r.Unexpected, "EditorID")} renamed in a way the map doesn't expect");
        Add(r.OldNames, $"{Count(r.OldNames, "old name")} still there");
        Add(r.Renumbered.Count, $"{r.Renumbered.Count:N0} with a new FormID");
        Add(r.OnlyOld.Count, $"{r.OnlyOld.Count:N0} only in the old build");
        Add(r.OnlyNew.Count, $"{r.OnlyNew.Count:N0} only in the new build");
        Add(r.Header.Count(h => h.Real), $"{Count(r.Header.Count(h => h.Real), "plugin header change")}");
        Add(r.Problems.Count, $"{Count(r.Problems.Count, "thing")} not compared");
        return string.Join("; ", l);
    }

    public static JsonObject Json(RenameDiffResult r)
    {
        static JsonArray Arr<T>(IEnumerable<T> rows, Func<T, JsonNode?> show) => new(rows.Select(show).ToArray());
        static JsonNode Lone(LoneRecord x) => new JsonObject { ["type"] = x.Sig, ["form_key"] = x.Key, ["editor_id"] = x.EditorId };
        return new()
        {
            ["old"] = r.Old, ["new"] = r.New, ["mode"] = "renamed", ["error"] = r.Error, ["complete"] = r.Complete, ["differs"] = r.Differs,
            ["renames"] = Arr(r.Map, m => new JsonObject { ["kind"] = m.Pair.Kind.ToString().ToLowerInvariant(), ["old"] = m.Pair.Old, ["new"] = m.Pair.New, ["automatic"] = m.Automatic, ["matched"] = m.Used }),
            ["header"] = Arr(r.Header, h => new JsonObject { ["text"] = h.Text, ["change"] = h.Real }),
            ["counts"] = new JsonObject
            {
                ["compared"] = r.Compared, ["same"] = r.Same, ["names_only"] = r.NamesOnly, ["changed"] = r.Changed, ["old_names_only"] = r.OldNamesOnly, ["partly_compared"] = r.PartlyCompared,
                ["unexpected_editor_ids"] = r.Unexpected, ["old_names"] = r.OldNames,
            },
            ["editor_ids"] = Arr(r.EditorIds, e => new JsonObject { ["type"] = e.Sig, ["form_key"] = e.Key, ["old"] = e.Old, ["new"] = e.New, ["status"] = e.Kept ? "still old" : e.Expected ? "expected" : "not expected" }),
            ["records"] = Arr(r.Records, x => new JsonObject
            {
                ["type"] = x.Sig, ["form_key"] = x.Key, ["old_form_key"] = x.OldKey, ["editor_id"] = x.EditorId,
                ["changes"] = Arr(x.Changes, c => new JsonObject { ["path"] = c.Path, ["kind"] = c.Kind, ["old"] = c.Old, ["new"] = c.New, ["guessed_pair"] = c.ToGuess }),
                ["old_names"] = Arr(x.OldNames, n => new JsonObject { ["path"] = n.Path, ["value"] = n.Value }),
            }),
            ["renumbered"] = Arr(r.Renumbered, x => new JsonObject { ["type"] = x.Sig, ["old"] = x.OldKey, ["new"] = x.NewKey, ["editor_id"] = x.EditorId }),
            ["reused_form_ids"] = Arr(r.Reused, x => new JsonObject { ["form_key"] = x.Key, ["old_type"] = x.OldSig, ["old_editor_id"] = x.OldEditorId, ["new_type"] = x.NewSig, ["new_editor_id"] = x.NewEditorId }),
            ["only_old"] = Arr(r.OnlyOld, Lone), ["only_new"] = Arr(r.OnlyNew, Lone),
            ["guesses"] = Arr(r.Guesses, g => new JsonObject { ["type"] = g.Sig, ["old"] = Arr(g.Old, Lone), ["new"] = Arr(g.New, Lone), ["set_values"] = g.Values }),
            ["problems"] = Arr(r.Problems, p => JsonValue.Create(p)),
        };
    }
}
