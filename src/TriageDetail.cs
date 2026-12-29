// triage (0.17.0): the full difference between two versions of one field, as one line per changed value or list entry.
// Until 0.16.x the "Changes to official records" table showed each changed field's whole value before and after, cut at
// 160 characters, so a change deep inside a big record (a quest's aliases or stages) couldn't be seen. The walk names
// two common, often harmless kinds of difference: a list with the same entries in another order, and the same English
// text where one plugin keeps the translations (a localized plugin) and the other doesn't.
//
// It walks the same members as conflict's comparison (DeepCompare.Conflict) except Mutagen's padding members ("Unused",
// "Unused2", a condition's padding: DeepCompare rule 7), so it never finds a change triage's summary table doesn't
// (except the translation kinds, which that comparison can't see: it reads only the English text). A field whose only
// difference is padding gets one line that says so (bug hunt 0.17.0: a leveled-list mod gave a padding row for every
// entry, 290 of its 681 rows).
using System.Collections;
using System.Reflection;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Strings;

namespace SfModCheck.Conflict;

/// <summary>One line of a field's detail: where in the field (Path, such as "Aliases[ID 3].Factions"), what kind of
/// difference (<see cref="TriageDetail.Changed"/> and the other kinds), and the values before and after (one line each,
/// at most <see cref="TriageDetail.MaxValue"/> characters).</summary>
public record DetailLine(string Path, string Kind, string Before, string After)
{
    /// <summary>(0.37.1) The end of After that says something about the line and is no part of the value, so it is never cut.</summary>
    public string Note { get; init; } = "";
    /// <summary>(0.37.1) How many of the two values <see cref="TriageDetail.Shorten"/> cut.</summary>
    public int Cut { get; init; }
}

public sealed class TriageDetail
{
    public const string Changed = "changed", Added = "added", Removed = "removed", Reordered = "same entries, other order",
        Moved = "kept entries, other order",   // 0.37.1: beside the entries the list gained or lost
        TranslationsDropped = "same English text, translations dropped", TranslationsAdded = "same English text, translations added";

    /// <summary>Detail lines kept per record (all its fields together), and as many more of the translation kinds, so those
    /// never crowd out a real change (code review 0.17.0 round 3: translation lines under a changed field shared the
    /// real lines' limit); the rest are counted.</summary>
    public const int MaxPerRecord = 200;
    /// <summary>(0.37.1) This record's limit instead of <see cref="MaxPerRecord"/>.</summary>
    public int Limit { get; init; } = MaxPerRecord;
    /// <summary>(0.37.1) Keeps each value whole, for a caller that cuts it when it prints it.</summary>
    public bool WholeValues { get; init; }
    /// <summary>(0.37.1) Cuts each value at Max characters as it is kept, instead of at <see cref="MaxValue"/> (diff: it holds
    /// the lines of every changed record at once, and a list's value can be megabytes long).</summary>
    internal (CutShort By, int Max)? Shorten { get; init; }
    /// <summary>Characters kept of each value; a longer one says how many it left out.</summary>
    public const int MaxValue = 2000;

    // List members tried, in this order, as the key that matches entries of two lists (an alias's ID, a stage's index).
    static readonly string[] Keys = ["ID", "Index", "Stage", "Name", "EditorID", "ScriptName", "Actor", "Ref", "Reference", "Marker", "Target", "Item", "Keyword"];

    // conflict's comparison without the padding members (rule 7); scripts stay compared by position, as conflict does
    static readonly DeepCompare NoPadding = new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, TypesByEquals = false, EmptyByEquals = false, IgnorePadding = true, HiddenLinks = true, OwnersByMeaning = true,
        SelectProperties = FieldCompare.NestedProperties,
    };
    static readonly DeepCompare NoPaddingByNumber = new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, TypesByEquals = false, EmptyByEquals = false, IgnorePadding = true,
        SelectProperties = FieldCompare.NestedProperties,
    };
    /// <summary>(0.38.1, diff) Compares and shows a link that Mutagen gives as a number by that number, but where Rules know it. By the record it names (HiddenCompare),
    /// a field that changed only in the number would have no line.</summary>
    internal bool ByNumber { get; init; }
    /// <summary>The note on a field's one line when only padding differs.</summary>
    public const string PaddingOnly = " (only padding differs: Mutagen's Unused members, which the game doesn't read)";

    /// <summary>(0.42.0, find --versions) Shows what differs inside packed data, not the bytes of the whole block.</summary>
    internal bool Packed { get; init; }

    DeepCompare cmp => Rules ?? (ByNumber ? NoPaddingByNumber : NoPadding);
    /// <summary>(0.38.1, diff) Rules that also know the links Mutagen doesn't give as such (rule 11), which then get a line that names the records.</summary>
    internal DeepCompare? Rules { get; init; }

    /// <summary>These rules for two builds with the same masters.</summary>
    internal static DeepCompare NoPaddingWith(DeepCompare.LinkPair links) => new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, TypesByEquals = false, EmptyByEquals = false, IgnorePadding = true, Links = links,
        SelectProperties = FieldCompare.NestedProperties,
    };

    /// <summary>Adds the line of a member with such a link. False when the two values hold none, when only one of them is there, and when the masters are the
    /// same and only the number is another (a voice file has two forms): those get the line that any value gets.</summary>
    bool Linked(string path, object? ha, object? hb, string member, object? a, object? b)
    {
        if (a == null || b == null || cmp.LinksIn(ha, hb, member, a, b) is not var (x, y, same)) return false;
        if (same) return cmp.NewKeys != null;
        var (from, to) = x != null && y != null ? DiffLinks.Show(x, y, cmp.Links!.Moved) : (x != null ? DiffLinks.Whole(x) : Show(a, true), y != null ? DiffLinks.Whole(y) : Show(b, true));
        AddText(path, Changed, () => from, () => to);
        return true;
    }
    readonly List<DetailLine> lines = new(), trLines = new();   // real lines, translation lines
    /// <summary>Lines found past <see cref="Limit"/>.</summary>
    public int NotShown { get; private set; }
    // The translation kind of the field being walked (set by Field), or null when both plugins are localized alike.
    string? translationKind;

    /// <summary>The translation kind for a change built on a version from a plugin that is (or isn't) localized (header
    /// flag 0x80), made by a plugin that is (or isn't): <see cref="TranslationsDropped"/> when only the base is,
    /// <see cref="TranslationsAdded"/> when only the new one is, else null (equal values then hold no difference).</summary>
    public static string? TranslationKind(bool baseLocalized, bool newLocalized) =>
        baseLocalized == newLocalized ? null : baseLocalized ? TranslationsDropped : TranslationsAdded;

    /// <summary>The lines this record has given so far, and how many past the limit.</summary>
    public int Count => lines.Count + trLines.Count + NotShown;

    /// <summary>Walks one field (its name is the path's start) and returns the lines it added within the record's limits
    /// (real differences first, then the translation kinds), and how many more it found past them.
    /// translations: <see cref="TranslationKind"/>'s answer for the two plugins.</summary>
    /// knownEqual: the caller has found the two values equal (conflict's comparison), so the walk only looks for the
    /// translation kinds and compares nothing again (code review 0.17.0: an equal field was compared at every level).
    /// When the walk throws, the lines it added are taken back, so they don't use up the record's limit unseen.</summary>
    /// <param name="holders">the two records, for the links in the field's own value</param>
    public (List<DetailLine> Lines, int NotShown) Field(PropertyInfo field, object? before, object? after, string? translations, bool knownEqual = false, (object Before, object After)? holders = null) =>
        Field(field.Name, before, after, translations, knownEqual, Misread.NameOf(field), holders);

    /// <summary>The same for a field that isn't one of the record's class; shown: the name the lines have, when it isn't field.</summary>
    public (List<DetailLine> Lines, int NotShown) Field(string field, object? before, object? after, string? translations, bool knownEqual = false, string? shown = null,
        (object Before, object After)? holders = null)
    {
        translationKind = translations;
        (before, after) = (Misread.Value(null, field, before), Misread.Value(null, field, after));
        int start = lines.Count, trStart = trLines.Count, hidden = NotShown, startReal = real;
        try
        {
            if (knownEqual || holders is not var (ha, hb) || !Linked(shown ?? field, ha, hb, field, before, after)) Walk(shown ?? field, before, after, 0, knownEqual ? true : null);
            // conflict calls the field changed, but the walk (without padding) found nothing: only padding differs
            if (!knownEqual && real == startReal && cmp.NewKeys == null && !(ByNumber ? DeepCompare.ByNumber : DeepCompare.Conflict).Eq(before, after, 0))
                Add(shown ?? field, Changed, before, after, PaddingOnly);
        }
        catch
        {
            lines.RemoveRange(start, lines.Count - start);
            trLines.RemoveRange(trStart, trLines.Count - trStart);
            NotShown = hidden; real = startReal;
            throw;
        }
        var added = lines.GetRange(start, lines.Count - start);
        added.AddRange(trLines.GetRange(trStart, trLines.Count - trStart));
        return (added, NotShown - hidden);
    }

    // Lines (kept or not) of a kind other than the translation kinds: a real difference was placed.
    int real;

    // The values are shown (Show, a full dump) only for a line that is kept.
    void Add(string path, string kind, object? before, object? after, string afterNote = "") =>
        AddText(path, kind, () => Show(before, WholeValues || Shorten != null), () => Show(after, WholeValues || Shorten != null), afterNote);

    void AddText(string path, string kind, Func<string> before, Func<string> after, string afterNote = "")
    {
        bool tr = kind == TranslationsDropped || kind == TranslationsAdded;
        if (!tr) real++;
        var to = tr ? trLines : lines;
        if (to.Count >= Limit) NotShown++;
        else
        {
            var line = new DetailLine(path, kind, before(), after() + afterNote) { Note = afterNote };
            to.Add(Shorten is { } s ? Short(line, s) : line);
        }
    }

    /// <summary>A line of whole values with each cut at Max characters.</summary>
    internal static DetailLine Short(DetailLine l, (CutShort By, int Max) s)
    {
        int was = s.By.Values;
        var (before, after) = (s.By.Text(l.Before, s.Max), s.By.Text(l.After, s.Max, l.Note));
        return l with { Before = before, After = after, Cut = s.By.Values - was };
    }

    /// <summary>A value on one line, cut at <see cref="MaxValue"/> characters with how many were left out, or whole.</summary>
    public static string Show(object? v, bool whole = false)
    {
        string s;
        try { s = v is null ? "(not set)" : SafeText.OneLine(FieldCompare.Dump(v, 0, int.MaxValue)); }
        catch (Exception e) when (Fatal.Recoverable(e)) { SfModCheck.Overrides.OnUnreadable?.Invoke(); return $"(unreadable: {e.GetType().Name})"; }
        return whole ? s : Cap(s);
    }

    /// <summary>Text cut at <see cref="MaxValue"/> characters, saying how many it left out.</summary>
    public static string Cap(string s) => s.Length > MaxValue ? $"{s[..MaxValue]}… ({s.Length - MaxValue:N0} more characters)" : s;

    bool Eq(object? a, object? b, int depth) => cmp.Eq(a, b, depth);

    // knownEqual: true when an outer value was found equal (so this one is too, and isn't compared again)
    void Walk(string path, object? a, object? b, int depth, bool? knownEqual = null)
    {
        if (!ByNumber) (a, b) = HiddenCompare.Whole(a, b);
        bool equal = knownEqual ?? Eq(a, b, depth);
        bool? inner = equal ? true : null;
        if (equal && translationKind is null) return;
        if (a is null || b is null)
        {
            if (!equal) Add(path, a is null ? Added : Removed, a, b);
            return;
        }
        if (a is ITranslatedStringGetter ta && b is ITranslatedStringGetter tb)
        {
            if (!equal) Add(path, Changed, a, b);
            else if (!string.IsNullOrEmpty(ta.String)) Add(path, translationKind!, a, b);
            return;
        }
        int before = real;
        var t = a.GetType();
        bool leaf = a is string || b is string || t != b.GetType() || t.IsPrimitive || t.IsEnum || a is IFormLinkGetter
                    || SfModCheck.Overrides.BlobEq(a, b) is not null || depth > DeepCompare.MaxDepth
                    // a list of any kind (a plain List<T> too) is walked; other values only when they are Mutagen's
                    || (a is not IEnumerable && t.Namespace?.StartsWith("Mutagen", StringComparison.Ordinal) != true);
        if (a is PackedGroup pa && b is PackedGroup pb)
            foreach (var name in pa.Parts.Concat(pb.Parts).Select(p => p.Name).Distinct().ToList()) Walk($"{path}.{name}", pa.Part(name)?.Value, pb.Part(name)?.Value, depth + 1, inner);
        else if (!leaf && a is IEnumerable ea && b is IEnumerable eb) Lists(path, ea.Cast<object?>().ToList(), eb.Cast<object?>().ToList(), equal, depth);
        else if (!leaf && !t.IsValueType)
        {
            foreach (var p in cmp.Properties(t))
            {
                var (va, vb) = ByNumber ? (Misread.Get(p, a), Misread.Get(p, b)) : HiddenCompare.Shown(p, a, b);
                if (Packed) (va, vb) = PackedData.OpenBoth(va, vb, x => PackedData.Open(a, x), x => PackedData.Open(b, x));
                if (equal || !Linked($"{path}.{Misread.NameOf(p)}", a, b, p.Name, va, vb)) Walk($"{path}.{Misread.NameOf(p)}", va, vb, depth + 1, inner);
            }
            foreach (var f in cmp.Fields(t)) Walk($"{path}.{f.Name}", f.GetValue(a), f.GetValue(b), depth + 1, inner);
        }
        // a difference the walk couldn't place below this value (a simple value, or one only its own Equals tells apart);
        // translation lines below it don't count as placing it (code review 0.17.0)
        if (!equal && real == before && !Linked(path, null, null, "", a, b)) Add(path, Changed, a, b);
    }

    void Lists(string path, List<object?> la, List<object?> lb, bool equal, int depth)
    {
        if (equal)   // only to find translation kinds: entries are equal in order
        {
            // labeled by the same unique key as a changed list (code review 0.17.0), else by position
            var k = KeyOf(la, lb);
            for (int i = 0; i < Math.Min(la.Count, lb.Count); i++)
                Walk($"{path}[{(k is null ? i.ToString() : $"{k} {KeyValue(la[i], k)}")}]", la[i], lb[i], depth + 1, true);
            return;
        }
        // same entries, other order: one line, not a line per moved entry
        if (la.Count == lb.Count && Match(la, lb, depth + 1) is { } m && m.All(x => x >= 0))
        {
            int first = Enumerable.Range(0, la.Count).FirstOrDefault(i => !Eq(la[i], lb[i], depth + 1), -1);
            Add(path, Reordered, la, lb, first < 0 ? "" : $" (first different at entry {first + 1} of {la.Count})");
            return;
        }
        // entries matched by a key member every entry has, distinct in each list
        if (KeyOf(la, lb) is { } key)
        {
            var keyName = Misread.NameOf(la.Concat(lb).First()!.GetType(), key);
            var bByKey = lb.ToDictionary(x => KeyValue(x, key)!, x => x);
            var aKeys = new HashSet<string>(la.Select(x => KeyValue(x, key)!));
            if (!la.Select(x => KeyValue(x, key)!).Where(bByKey.ContainsKey).SequenceEqual(lb.Select(x => KeyValue(x, key)!).Where(aKeys.Contains)))
                Add(path, Moved, la, lb);
            foreach (var x in la)
            {
                var k = KeyValue(x, key)!;
                if (bByKey.TryGetValue(k, out var y)) Walk($"{path}[{keyName} {k}]", x, y, depth + 1);
                else Add($"{path}[{keyName} {k}]", Removed, x, null);
            }
            foreach (var y in lb)
                if (!aKeys.Contains(KeyValue(y, key)!)) Add($"{path}[{keyName} {KeyValue(y, key)}]", Added, null, y);
            return;
        }
        if (la.Count == lb.Count)
        {
            for (int i = 0; i < la.Count; i++) Walk($"{path}[{i}]", la[i], lb[i], depth + 1);
            return;
        }
        // different lengths and no key: entries without an equal partner were removed or added
        // too long to match: one line for the whole list, not every entry as removed and added (code review 0.17.0 round 2)
        if (Match(la, lb, depth + 1) is not { } match)
        {
            Add(path, Changed, la, lb, $" ({la.Count:N0} entries before, {lb.Count:N0} after; too long to match entry by entry)");
            return;
        }
        var used = new HashSet<int>(match.Where(x => x >= 0));
        if (OtherOrder(la, lb, match, depth + 1)) Add(path, Moved, la, lb);
        for (int i = 0; i < la.Count; i++) if (match[i] < 0) Add($"{path}[{i}]", Removed, la[i], null);
        for (int j = 0; j < lb.Count; j++) if (!used.Contains(j)) Add($"{path}[{j}]", Added, null, lb[j]);
    }

    /// <summary>Whether the entries that match (Match's answer) stand in another order in lb. Equal entries can stand for
    /// each other, so B, A to A, B, A is an entry added in front and no move: the longest run of entries both lists hold in
    /// one order is then as long as the number that match.</summary>
    bool OtherOrder(List<object?> la, List<object?> lb, int[] match, int depth)
    {
        var kept = match.Where(x => x >= 0).ToList();
        if (kept.Zip(kept.Skip(1)).All(p => p.First < p.Second)) return false;
        // each entry's number: equal entries get the same one
        var seen = new List<(int Hash, object? Entry)>();
        int Number(object? x)
        {
            var h = cmp.Hash(x, depth);
            int n = seen.FindIndex(s => (s.Hash == h || s.Hash == 2 || h == 2) && Eq(s.Entry, x, depth));   // 2: no hash (Match)
            if (n >= 0) return n;
            seen.Add((h, x));
            return seen.Count - 1;
        }
        var a = la.Select(Number).ToList();
        var b = lb.Select(Number).ToList();
        return InOneOrder(a, b) < kept.Count;
    }

    /// <summary>The longest run of entries that both lists hold in one order, with any others between them.</summary>
    internal static int InOneOrder<T>(IReadOnlyList<T> a, IReadOnlyList<T> b) where T : IEquatable<T>
    {
        var run = new int[b.Count + 1];   // run[j]: the longest one of a's entries so far and b's first j
        foreach (var x in a)
            for (int j = 1, corner = 0; j <= b.Count; j++)
                (corner, run[j]) = (run[j], x.Equals(b[j - 1]) ? corner + 1 : Math.Max(run[j], run[j - 1]));
        return run[^1];
    }

    /// <summary>The line for a list whose kept entries moved, for a caller that matched the entries itself (diff's leveled lists).</summary>
    internal List<DetailLine> KeptMoved(string field, object? before, object? after)
    {
        int start = lines.Count;
        Add(field, Moved, before, after);
        return lines.GetRange(start, lines.Count - start);
    }

    /// <summary>For each entry of la, the index of an equal entry of lb, each used once (-1: none); null when the lists are
    /// too long to match (more than 2,000 entries). Entries are grouped by DeepCompare's hash first.</summary>
    int[]? Match(List<object?> la, List<object?> lb, int depth)
    {
        if (la.Count > 2000 || lb.Count > 2000) return null;
        var free = new Dictionary<int, List<int>>();
        var wild = new List<int>();   // entries whose hash couldn't be made (2): compared with every free entry
        for (int j = 0; j < lb.Count; j++)
        {
            var h = cmp.Hash(lb[j], depth);
            if (h == 2) wild.Add(j); else (free.TryGetValue(h, out var c) ? c : free[h] = new()).Add(j);
        }
        var used = new HashSet<int>();
        var result = new int[la.Count];
        for (int i = 0; i < la.Count; i++)
        {
            var h = cmp.Hash(la[i], depth);
            IEnumerable<int> cands = h == 2 ? Enumerable.Range(0, lb.Count) : (free.GetValueOrDefault(h) ?? new()).Concat(wild);
            result[i] = -1;
            foreach (var j in cands)
                if (!used.Contains(j) && Eq(la[i], lb[j], depth)) { result[i] = j; used.Add(j); break; }
        }
        return result;
    }

    /// <summary>The first key member every entry of both lists has (a string, number or link), with no repeats in either list.</summary>
    static string? KeyOf(List<object?> la, List<object?> lb)
    {
        if (la.Count == 0 && lb.Count == 0) return null;
        if (la.Concat(lb).Any(x => x is null || x.GetType().IsPrimitive || x is string)) return null;
        foreach (var k in Keys)
        {
            var ka = la.Select(x => KeyValue(x, k)).ToList();
            var kb = lb.Select(x => KeyValue(x, k)).ToList();
            if (ka.Concat(kb).Any(v => v is null)) continue;
            if (ka.Distinct().Count() == ka.Count && kb.Distinct().Count() == kb.Count) return k;
        }
        return null;
    }

    /// <summary>An entry's key member as text, or null when it has none (or it's empty).</summary>
    static string? KeyValue(object? x, string key)
    {
        if (x is null) return null;
        object? v;
        try { v = x.GetType().GetProperty(key)?.GetValue(x); } catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
        return v switch
        {
            string s when s.Length > 0 => SafeText.OneLine(s),
            IFormLinkGetter fl when !fl.IsNull => fl.FormKey.ToString(),
            _ when v is not null && (v.GetType().IsPrimitive || v.GetType().IsEnum) => v.ToString(),
            _ => null,
        };
    }
}
