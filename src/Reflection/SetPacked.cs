// The options of `edit` whose path goes on into packed data (0.42.0): --set, --clear, --add-row, --remove-row and --move-row, for example
//   REFL.Entries[0].OverrideMaterialPath   Components[2].PCCC.Entries[last]
// The path has two halves. The first leads to the field that holds the block, as in every other change. ReflectionEdit takes the second.
using System.Runtime.CompilerServices;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Field = (string Type, byte[] Data);

namespace SfModCheck;

sealed class SetPacked : FieldChange
{
    const string Look = "`sf-mod-check find <record> --full` shows the parts of packed data with their names, and the rows of a list counted from 0.";

    /// <summary>What the options of one run share: the plugin and its masters are read once.</summary>
    static readonly ConditionalWeakTable<EditRun, PackedSources> shared = [];

    readonly ReflectionWish wish;
    /// <summary>What stands behind the block's own name.</summary>
    readonly List<(string Name, int? Index, string? Member, string? Value)> inside;

    SetPacked(BulkChange asked, List<PathPart> field, IEnumerable<PathPart> inside, ReflectionWish wish) : base(asked, field[0].Name, string.Join(".", field.Concat(inside).Select(p => p.Text))) =>
        (this.wish, this.inside) = (wish, [.. inside.Select(p => (p.Name, p.Last ? -1 : p.Index, p.MemberShown, p.Value))]);

    /// <summary>Whether a block was changed, so that the report says ReflectionEdit.NotTried.</summary>
    public bool Changed { get; private set; }

    /// <summary>The option as a change inside packed data; null when its path leads to something else, or to the whole field.</summary>
    public static SetPacked? Read(BulkChange c, string sig)
    {
        var (parts, rec) = (c.Path, FindWhere.Types.Value[sig].Class);
        for (int i = 1; i <= parts.Count; i++)
        {
            if (FieldPath.Of(string.Join(".", parts.Take(i).Select(p => p.Text)), rec, sig, c.Option, out _) is not { } path || !FieldPath.TypesAt(rec, path).Any(t => PackedData.IsField(path[^1].Name, t))) continue;
            var name = $"{sig}'s {string.Join(".", path.Select(p => p.Text))}";
            if (i == parts.Count) return c.Option != BulkEdit.Set ? null
                : throw new EditRefusedException($"{name} is packed data, and {c.Option} changes one part of it.", $"Name the part. {Look} {BulkEdit.SetRaw} gives a whole subrecord new bytes.");
            if (path.Find(p => p is { List: true, Picks: false }) is { } list)
                throw new EditRefusedException($"{name} is in a list, where a record can have several, and {c.Option} changes one of them.", $"Say which row of {list.Shown} is meant, for example {list.Shown}[0] or {list.Shown}[last]. {Look}");
            ReflectionWish? wish = c.Option switch
            {
                BulkEdit.Set => ReflectionWish.Set,
                ListRows.Clear => ReflectionWish.Clear,
                ListRows.Add => ReflectionWish.AddRow,
                ListRows.Remove => ReflectionWish.RemoveRow,
                ListRows.Move => ReflectionWish.MoveRow,
                _ => null,
            };
            return new(c, path, parts.Skip(i), wish ?? throw new EditRefusedException($"{name} is packed data, and {c.Option} doesn't change a part of it.", $"Use {BulkEdit.Set} for a value, and {ListRows.Add} or {ListRows.Remove} for a row of a list."));
        }
        return null;
    }

    (FormKey Key, string Sig, string? EditorId, uint Number)? target;
    string TargetShown => target is { } t ? $"{(t.EditorId is { } name ? SafeText.OneLine(name) + " " : "")}[{SafeText.OneLine(t.Key.ToString())}]" : "";
    public override IEnumerable<FormKey> Named => target is { } t ? [t.Key] : [];
    public override BulkChange ByFormKey => target is { } t ? Asked with { Value = t.Key.ToString() } : Asked;

    public override Carried Apply(EditRun run, ChosenRecord rec, List<Field> fields)
    {
        if (FieldSet.Find(run.Carry.Read(run.Sig, rec.Head, fields), Path(run), Key, out var why) is not { } spot) return Carried.No(Said.No(why!, Look));
        // Mutagen reads a record's own field of more than 65,535 bytes as empty, and can't write one of that size anywhere
        var stored = spot.Stored is { } value && Overrides.TryBlob(value, out var read) ? read.ToArray() : null;
        var at = stored == null ? -1 : stored.Length == 0 ? PackedData.LargeAt(fields) : fields.FindIndex(f => f.Data.AsSpan().SequenceEqual(stored));
        if (at < 0) return Carried.No(Said.No("the record doesn't have it", Look));

        var links = new Dictionary<string, string>();
        string Shown(uint number)
        {
            var key = PluginEdit.KeyFor(run.Ids, number);
            var text = target?.Key == key ? TargetShown : $"[{SafeText.OneLine(key.ToString())}]";
            links[text] = key.ToString();
            return text;
        }
        uint? Link(string name)
        {
            var its = run.Target(name, Asked.Option);
            if (name == Asked.Value.Trim()) target = its;
            return its.Number;
        }
        var from = shared.GetValue(run, r => new(r.Input, r.Records, PluginEdit.Layout(r.Input).Masters, r.Ids, r.MasterPath, r.MasterStyle)).For(rec.Rec);
        var (block, old, now, refusal) = ReflectionEdit.Apply(fields[at].Data, inside, wish, Asked.Value, Link, Shown, from);
        if (block == null) return Carried.No(Said.No(refusal!, $"In the option, these names go behind \"{string.Join(".", Asked.Path.SkipLast(inside.Count).Select(p => p.Text))}.\". {Look}"));
        if (block.AsSpan().SequenceEqual(fields[at].Data)) return Carried.No(Said.Already);

        // a value for --json is the text or the link itself, as in every other change
        string? Plain(string shown) => shown is "none" or "" or ReflectionEdit.Removed or ReflectionEdit.Absent ? null : shown is ['"', .., '"'] ? shown[1..^1] : links.GetValueOrDefault(shown, shown);
        var fromParent = old.EndsWith(ReflectionEdit.OfParent, StringComparison.Ordinal);
        var was = fromParent ? old[..^ReflectionEdit.OfParent.Length] : old;
        if (fromParent && was is ['[', .. var key, ']']) links.TryAdd(was, key);
        var said = new Said(Plain(was), Plain(now), old == "" ? $"{now} added" : $"{old} -> {now}") { FromParent = fromParent };
        Carried its;
        if (Math.Max(block.Length, fields[at].Data.Length) > ushort.MaxValue)
        {
            if (fields.FindLastIndex(f => f.Data.AsSpan().SequenceEqual(fields[at].Data)) != at) return Carried.No(Said.No("the record has the same block twice, and one of more than 65,535 bytes is found by its bytes", Look));
            var next = fields.ToList();
            next[at] = (fields[at].Type, block);
            its = new(next, said, new HashSet<string>());
        }
        else its = run.Carry.Change(run.Sig, rec.Head, fields, Tops.ToHashSet(), copy =>
        {
            FieldSet.Put(FieldSet.Find(copy, Path(run), Key, out _)!, block);
            return said;
        });
        Changed = true;   // a change that can't be carried stops the whole run
        return its;

        FormKey? Key(string name) => run.Target(name, Asked.Option).Key;
    }

    /// <summary>The path to the block, as FieldPath.Of reads it.</summary>
    List<PathPart> Path(EditRun run) => FieldPath.Of(string.Join(".", Asked.Path.SkipLast(inside.Count).Select(p => p.Text)), FindWhere.Types.Value[run.Sig].Class, run.Sig, Asked.Option, out _)!;
}
