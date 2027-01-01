// `edit --fix-lists` for what is no form list (0.43.0): leveled lists, containers, the items of NPCs, and the properties of scripts. FormListFix.cs asks it for
// every other record with a link that `check` reports as broken, and does the form lists itself.
// A row of a list goes the way of --remove-row, so what that refuses is refused here too. A script goes by the places in its lists, so there an entry becomes none.
// Problem is the second reader: it compares the old and the new record row by row.
using System.Collections;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Field = (string Type, byte[] Data);

namespace SfModCheck;

sealed class ListFix
{
    /// <summary>The list of each type that this repairs (Mutagen's names).</summary>
    public static readonly IReadOnlyDictionary<string, string> Lists = new Dictionary<string, string>
    {
        ["LVLI"] = nameof(ILeveledItem.Entries), ["LVLN"] = nameof(ILeveledItem.Entries), ["LVLB"] = nameof(ILeveledItem.Entries), ["LVLP"] = nameof(ILeveledItem.Entries), ["LVSC"] = nameof(ILeveledItem.Entries),
        ["CONT"] = nameof(IContainer.Items), ["NPC_"] = nameof(INpc.Items),
    };
    internal const string What = "form lists, leveled lists, containers, the items of NPCs and the properties of scripts";

    sealed record Fix(RawRecord Rec, FormKey Key, string Shown, List<Field> Due, IReadOnlySet<string> Fewer);

    readonly EditRun run;
    readonly Dictionary<FormKey, HashSet<FormKey>> broken;
    readonly Dictionary<long, Fix> fixes = [];

    /// <summary>A wrong repair, for the tests of Problem.</summary>
    [ThreadStatic] internal static Func<List<Field>, List<Field>>? CorruptForTest;

    public List<EditChange> Changes { get; } = [];
    /// <summary>How many rows went out of how many lists.</summary>
    public (int Entries, int Lists) Count => Counted(c => c.Dropped!.Value.Property == null);
    /// <summary>How many places in scripts became none, in how many records.</summary>
    public (int Places, int Records) Emptied => Counted(c => c.Dropped!.Value.Property != null);
    (int, int) Counted(Func<EditChange, bool> which) => (Changes.Count(which), Changes.Where(which).Select(c => c.Record).Distinct().Count());

    ListFix(EditRun run, IEnumerable<BrokenLink> links) => (this.run, broken) = (run, links.GroupBy(l => l.From).ToDictionary(g => g.Key, g => g.Select(l => l.To).ToHashSet()));

    /// <summary>Finds the entries that go or become none.</summary>
    /// <param name="links">what `check` reports for this plugin</param>
    public static ListFix Plan(EditRun run, IReadOnlyList<BrokenLink> links)
    {
        var plan = new ListFix(run, links);
        foreach (var r in run.Records.Where(r => r.Sig != FormListFix.List)) plan.Look(r);
        return plan;
    }

    void Look(RawRecord rec)
    {
        var key = PluginEdit.KeyFor(run.Ids, rec.FormId);
        if (!broken.TryGetValue(key, out var gone) || !FindWhere.Types.Value.ContainsKey(rec.Sig)) return;
        var body = PluginEdit.Body(run.Input, rec);
        var (fields, edid) = (Subrecords.Parse(body, out _), RecordIndex.EditorId(body) is { Length: > 0 } name ? name : null);
        var its = new ChosenRecord(rec, key, edid, CopyRecords.Shown(rec.Sig, edid, key), Head(run.Input, rec));
        var (due, fewer, changes) = (fields, new HashSet<string>(), new List<EditChange>());
        var read = Read(run.Input, rec, fields);
        var rows = Rows(read, rec.Sig) ?? Array.Empty<object>();
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            if (Target(rows[i]!) is not { } to || !gone.Contains(to)) continue;
            var list = Lists[rec.Sig];
            var done = RowChange.Read(new(ListRows.Remove, $"{list}[{i}]", ""), rec.Sig).Apply(run with { Sig = rec.Sig }, its, due);
            if (done.Said.Refusal is { } why) throw new EditRefusedException($"{its.Shown}: entry {i + 1} of {list} can't be repaired: {why}.", done.Said.Fix ?? $"Change it in the Creation Kit, or leave out {FormListFix.Option}.");
            due = done.Fields!;
            fewer.UnionWith(done.Fewer);
            changes.Insert(0, new(FormListFix.Option[2..], key.ToString(), $"{its.Shown}: entry {i + 1} of {rows.Count} dropped, {to}, which doesn't exist" + (HasConditions(rows[i]!) ? "; its conditions went with it" : ""))
                { Dropped = (rec.Sig, edid, i + 1, to.ToString(), null) });
        }
        if (changes.Count > 0 && changes.Count == rows.Count) changes[^1] = changes[^1] with { What = changes[^1].What + "; the list is empty now" };
        var places = Objects(read).Where(o => gone.Contains(o.Its.Object.FormKey)).ToList();
        if (places.Count > 0)
        {
            due = [.. due];
            var at = due.FindIndex(f => f.Type == "VMAD");
            due[at] = ("VMAD", WithNone(due[at].Data, places.ConvertAll(p => p.Its)) ?? throw new EditRefusedException($"{its.Shown}'s script data has a broken entry in a form that can't be changed yet.", $"Change it in the Creation Kit, or leave out {FormListFix.Option}."));
            foreach (var (o, place, entry, of) in places)
                changes.Add(new(FormListFix.Option[2..], key.ToString(), $"{its.Shown}: {place}{(of == 0 ? "" : $", entry {entry} of {of}")}: {o.Object.FormKey}, which doesn't exist, is none now")
                    { Dropped = (rec.Sig, edid, of == 0 ? null : entry, o.Object.FormKey.ToString(), place) });
        }
        if (changes.Count == 0) return;
        fixes[rec.Offset] = new(rec, key, its.Shown, CorruptForTest?.Invoke(due) ?? due, fewer);
        Changes.AddRange(changes);
        Log.Write($"edit: fix-lists: {its.Shown}: {changes.Count} changes");
    }

    /// <summary>Script data with these places set to none; null when they aren't all found. Each is stored as an unused number, the alias and the record's number, and Mutagen
    /// writes the properties of a script in another order than many plugins have, so they are changed where they stand.</summary>
    byte[]? WithNone(byte[] data, List<ScriptObjectProperty> places)
    {
        var made = data.ToArray();
        foreach (var same in places.GroupBy(o => (o.Unused, o.Alias, o.Object.FormKey)))
        {
            var at = Enumerable.Range(0, Math.Max(0, data.Length - 7)).Where(i => BitConverter.ToUInt16(data, i) == same.Key.Unused && BitConverter.ToInt16(data, i + 2) == same.Key.Alias
                && PluginEdit.KeyFor(run.Ids, LinkPlaces.U32(data, i + 4)) == same.Key.FormKey).ToList();
            if (at.Count != same.Count()) return null;
            foreach (var i in at) new byte[] { 0xFF, 0xFF, 0, 0, 0, 0 }.CopyTo(made, i + 2);   // alias -1, no record
        }
        return made;
    }

    static byte[] Head(byte[] file, RawRecord rec) => file.AsSpan((int)rec.Offset, 24).ToArray();
    IMajorRecord Read(byte[] file, RawRecord rec, List<Field> fields) => run.Carry.Read(rec.Sig, Head(file, rec), fields);

    static IList? Rows(IMajorRecordGetter rec, string sig) => Lists.TryGetValue(sig, out var list) ? (IList?)rec.GetType().GetProperty(list)!.GetValue(rec) : null;

    /// <summary>The record that a row gives.</summary>
    static FormKey? Target(object row) => ((row is ContainerEntry c ? c.Item.Item : row.GetType().GetProperty(nameof(ILeveledItemEntry.Reference))!.GetValue(row)) as IFormLinkGetter)?.FormKeyNullable;

    static bool HasConditions(object row) => row.GetType().GetProperty(nameof(ILeveledItemEntry.Conditions))?.GetValue(row) is ICollection { Count: > 0 };

    /// <summary>Every place in a record's scripts that holds a record: where it is, and its number in the list from 1, of how many (0 when it is no list).</summary>
    static IEnumerable<(ScriptObjectProperty Its, string Place, int At, int Of)> Objects(IMajorRecordGetter rec)
    {
        static IEnumerable<(ScriptObjectProperty, string, int, int)> In(string where, IEnumerable<ScriptProperty> all) => all.SelectMany(p => (p, $"{where}{SafeText.OneLine(p.Name)}") switch
        {
            (ScriptObjectProperty o, var at) => [(o, at, 0, 0)],
            (ScriptObjectListProperty l, var at) => l.Objects.Select((o, i) => (o, at, i + 1, l.Objects.Count)),
            (ScriptStructProperty s, var at) => s.Members.SelectMany(m => In(at + ".", m.Properties)),
            (ScriptStructListProperty l, var at) => l.Structs.SelectMany((s, i) => In($"{at}[{i}].", s.Members)),
            _ => Enumerable.Empty<(ScriptObjectProperty, string, int, int)>(),
        });
        return ScriptStructLinks.Entries(rec).SelectMany(e => In($"script {SafeText.OneLine(e.Entry.Name)}, property ", ((ScriptEntry)e.Entry).Properties));
    }

    /// <summary>The repaired record; null for one that keeps all it has.</summary>
    public PluginEdit.RecordChange? Change(RawRecord rec) => fixes.TryGetValue(rec.Offset, out var f) ? new(rec.FormId, _ => PluginEdit.PackFields(f.Due)) : null;

    public IEnumerable<RawRecord> Changed => fixes.Values.Select(f => f.Rec);

    /// <summary>The fields a record has fewer of, by how a gap warning names it, or null.</summary>
    public IReadOnlySet<string>? Fewer(string where) => fixes.Values.FirstOrDefault(f => where.StartsWith($"{f.Rec.Sig} {f.Rec.FormId:X8} (", StringComparison.Ordinal))?.Fewer;

    /// <summary>What is wrong with the repaired records of a new file, or null.</summary>
    /// <param name="edited">fields that other edits of the run change</param>
    public string? Problem(byte[] now, ILookup<(string, uint), RawRecord> made, IReadOnlyList<TextTarget> edited)
    {
        foreach (var f in fixes.Values)
        {
            if (made[(f.Rec.Sig, f.Rec.FormId)].ToList() is not [var r]) return $"{f.Shown} isn't in the new file once";
            if (!run.Input.AsSpan((int)f.Rec.Offset + 8, 16).SequenceEqual(now.AsSpan((int)r.Offset + 8, 16))) return $"{f.Shown}'s record header changed";
            var has = Subrecords.Parse(PluginEdit.Body(now, r), out _);
            var texts = edited.Where(t => t.OutFormId == r.FormId).ToList();
            if (has.Count != f.Due.Count || has.Zip(f.Due).Any(p => p.First.Type != p.Second.Type || !p.First.Data.AsSpan().SequenceEqual(p.Second.Data) && texts.All(t => t.Field != p.First.Type))) return $"{f.Shown} differs in more than its broken entries";
            var (old, its, gone) = (Read(run.Input, f.Rec, Subrecords.Parse(PluginEdit.Body(run.Input, f.Rec), out _)), Read(now, r, has), broken[f.Key]);
            var (rows, left) = (Rows(old, r.Sig)?.Cast<object>() ?? [], (Rows(its, r.Sig)?.Cast<object>() ?? []).ToList());
            if (!rows.Where(x => Target(x) is not { } to || !gone.Contains(to)).SequenceEqual(left)) return $"{f.Shown} doesn't have just the entries that exist";
            if (Lists.ContainsKey(r.Sig) && has.Where(x => x.Type is "LLCT" or "COCT").Select(x => x.Type == "LLCT" ? x.Data[0] : LinkPlaces.U32(x.Data, 0)).FirstOrDefault() != left.Count) return $"{f.Shown} counts another number of entries than it has";
            foreach (var o in Objects(old).Where(o => gone.Contains(o.Its.Object.FormKey))) (o.Its.Object.FormKey, o.Its.Alias) = (FormKey.Null, -1);
            if (Lists.TryGetValue(r.Sig, out var list)) old.GetType().GetProperty(list)!.SetValue(old, its.GetType().GetProperty(list)!.GetValue(its));   // compared already
            if (DiffFields.Differ(old, its).Except(texts.Select(EditProof.MutagenName)).ToList() is { Count: > 0 } other) return $"{f.Shown} reads otherwise in {string.Join(", ", other)}";
        }
        return null;
    }
}
