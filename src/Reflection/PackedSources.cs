// What a change in packed data needs from other records (0.42.0). A block has only the classes and names that it uses itself, so the rest comes from the
// blocks in the plugin that is edited and in its masters: how a row of an empty list is built, which names a value can have, and what a record's parent holds.
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

/// <param name="masters">the plugin's masters, in the order of its header</param>
internal sealed class PackedSources(byte[] input, IReadOnlyList<RawRecord> records, IReadOnlyList<string> masters, IdMap ids, Func<string, string?> masterPath, Func<string, Style?> masterStyle)
{
    /// <summary>A record's block, with what the numbers of its links mean.</summary>
    internal sealed record Block(byte[] Bytes, ReflectionData Data, ReflectionValue Root, IdMap Ids);

    /// <summary>The sources for one record's block.</summary>
    internal Of For(RawRecord rec) => new(this, rec);

    internal sealed class Of(PackedSources all, RawRecord rec)
    {
        /// <summary>The names that a field of a class has in the blocks of this type of record.</summary>
        public IReadOnlyCollection<string> Names(string type, string field) => all.NamesOf(rec.Sig).GetValueOrDefault((type, field)) ?? [];

        /// <summary>Blocks where this field of the class is a link, or a list with a row in it: one for each set of classes.</summary>
        public IReadOnlyList<(Block Block, ReflectionValue Value)> Examples(string type, string field) => all.ExamplesOf(rec.Sig, type, field);

        /// <summary>The blocks that this record's difference block builds on: its parent's, then that one's parent's, until one is whole.</summary>
        public IEnumerable<Block> Parents() => all.ParentsOf(rec);
    }

    IEnumerable<Block> ParentsOf(RawRecord rec)
    {
        var seen = new HashSet<FormKey>();
        for (var next = ParentOf(PluginEdit.Body(input, rec), ids); next is { } key && seen.Add(key);)
        {
            if (Find(rec.Sig, key) is not var (body, its) || Blocks(body, its).FirstOrDefault() is not { } block) yield break;
            yield return block;
            next = ParentOf(body, its);
        }
    }

    readonly Dictionary<string, Dictionary<(string, string), HashSet<string>>> names = [];
    readonly Dictionary<(string, string, string), IReadOnlyList<(Block, ReflectionValue)>> examples = [];

    /// <summary>The names in every field of this type of record, from one pass over the plugins.</summary>
    Dictionary<(string, string), HashSet<string>> NamesOf(string sig)
    {
        if (names.TryGetValue(sig, out var its)) return its;
        names[sig] = its = [];
        Each(sig, (_, body, of) =>
        {
            foreach (var (type, m) in Blocks(body, of).SelectMany(b => Members(b.Root)))
                if (m is { Field.MemorySize: < 8, Value: ReflectionScalar { Value: string name } })
                {
                    if (!its.TryGetValue((type, m.Field.Name), out var known)) its[(type, m.Field.Name)] = known = [];
                    known.Add(name);
                }
        });
        return its;
    }

    IReadOnlyList<(Block, ReflectionValue)> ExamplesOf(string sig, string type, string field)
    {
        if (examples.TryGetValue((sig, type, field), out var its)) return its;
        var found = new Dictionary<string, (Block, ReflectionValue)>();
        Each(sig, (_, body, of) =>
        {
            foreach (var b in Blocks(body, of))
                foreach (var (owner, m) in Members(b.Root))
                    if (owner == type && m.Field.Name == field && m.Value is ReflectionList { Items.Count: > 0 } or ReflectionMap { Pairs.Count: > 0 } or ReflectionRef { Target: not null })
                        found.TryAdd(string.Join("|", b.Data.Classes.Select(c => c.Name)), (b, m.Value));
        });
        return examples[(sig, type, field)] = [.. found.Values];
    }

    static FormKey? ParentOf(byte[] body, IdMap ids) =>
        Subrecords.Parse(body, out _).Find(f => f.Type == "RFDP").Data is { Length: 4 } link ? PluginEdit.KeyFor(ids, BitConverter.ToUInt32(link)) : null;

    static IEnumerable<Block> Blocks(byte[] body, IdMap ids)
    {
        foreach (var (_, data) in Subrecords.Parse(body, out _))
            if (ReflectionData.IsReflection(data) && PackedData.Read(data) is var (block, root)) yield return new(data, block, root, ids);
    }

    readonly Dictionary<string, Dictionary<FormKey, (byte[] Body, IdMap Ids)>> winning = [];

    /// <summary>A record's winning copy among the plugin and its masters.</summary>
    (byte[] Body, IdMap Ids)? Find(string sig, FormKey key)
    {
        if (!winning.TryGetValue(sig, out var its))
        {
            var all = winning[sig] = its = [];
            Each(sig, (rec, body, of) =>
            {
                if (PluginEdit.KeyFor(of, rec) is var one && (!all.TryGetValue(one, out var before) || before.Ids != ids)) all[one] = (body, of);
            });
        }
        return its.TryGetValue(key, out var found) ? found : null;
    }

    /// <summary>Goes through the records of a type: the plugin's own first, then those of its masters in their order.</summary>
    void Each(string sig, Action<uint, byte[], IdMap> on)
    {
        foreach (var r in records)
            if (r.Sig == sig) on(r.FormId, PluginEdit.Body(input, r), ids);
        foreach (var name in masters)
            if (masterPath(name) is { } path)
                PluginEdit.WalkMaster(name, path, masterStyle, (its, f, r) => { if (r.Sig == sig) on(r.FormId, PluginEdit.Body(f, r), its); });
    }

    /// <summary>Each part of each group in a block, with the name of the group's class.</summary>
    internal static IEnumerable<(string Class, ReflectionMember Part)> Members(ReflectionValue v)
    {
        IEnumerable<ReflectionValue> inside = v switch
        {
            ReflectionUser u => u.Values,
            ReflectionRef { Target: { } to } => [to],
            ReflectionList l => l.Items,
            ReflectionMap m => m.Pairs.SelectMany(p => (ReflectionValue[])[p.Key, p.Value]),
            ReflectionObject o => o.Members.Select(m => m.Value),
            _ => [],
        };
        if (v is ReflectionObject own)
            foreach (var m in own.Members) yield return (own.Class.Name, m);
        foreach (var x in inside)
            foreach (var found in Members(x)) yield return found;
    }
}
