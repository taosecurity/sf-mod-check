// find --template-chain and --npc-names (catalog M3-8): the record that really supplies each part of an NPC or a ship,
// and the name that goes with it.
//
// NPCs. An NPC says which parts it takes from a template (UseTemplateActors, one bit per part). For such a part it
// names a template of its own (TPTA), or its Default Template (TPLT) counts. The template can pass the part on, or be a
// leveled list, which stands for one of its entries. The walk ends on the first NPC that keeps the part itself, or on a
// biome marker, which the game swaps for a creature of the planet's biome (official Creation Kit wiki, Biome Markers).
// The name is part of Base Data, not of Traits: the official Creation Kit wiki (Template Data) lists Name and Short Name
// under Base Data, and in five official files none of the 2,845
// NPC records with the Base Data bit has a name of its own (2026-12-22).
//
// Ships. A ship base form (GBFM) names an External Base Template and lists the parts it takes from a source (EXCN the
// part, EXCI the source: a base form or a leveled base form). A part that isn't listed is the record's own. The name is
// the part TESFullName_Component. Which name the game shows for a placed ship isn't proven in every case, so the text
// prints each level's name and what the records say, and names no winner.
//
// Records are read as the game uses them: the winning copy, with a partial copy's left-out fields from the copy below. A
// copy of another record type than the first one is left out, because the game refuses it (Conflict.TypeChanges.Hint).
// Only the types read here are compared; conflict reports a clash with any other type.
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>Plugins: the load order, in order. Progress gets one line per plugin read (null: none).</summary>
public sealed record TemplateChainSettings(IReadOnlyList<PluginInfo> Plugins, Action<string>? Progress = null);

/// <summary>A record as the report names it. Type: NPC_, LVLN, BMMO, GBFM, LVLB, or null when no loaded plugin has it as one of those.</summary>
public sealed record TemplateRecord(FormKey Key, string? Type, string? EditorId, string? Name, string? Winner)
{
    public string Text => string.IsNullOrEmpty(EditorId) ? $"[{Key}]" : $"{SafeText.OneLine(EditorId)} [{Key}]";
}

/// <summary>Where one walk ends. Problem: why it can't end on a record that holds the part (null when it does). Chain:
/// from the record asked about to End, both included. Via: the first leveled list on the way.</summary>
public sealed record TemplateSource(TemplateRecord End, IReadOnlyList<TemplateRecord> Chain, TemplateRecord? Via, string? Problem);

/// <summary>One part. Own: the record keeps the part itself (Sources is then the record alone).</summary>
public sealed record TemplatePart(string Part, bool Own, IReadOnlyList<TemplateSource> Sources);

public sealed class TemplateChainResult
{
    public required TemplateRecord Record;
    /// <summary>Why there is no answer: the record isn't there, or is no NPC and no ship.</summary>
    public string? Problem;
    public bool Ship;
    public List<TemplatePart> Parts = [];
    /// <summary>The part that holds the name (Base Data, or TESFullName_Component); null only with a Problem.</summary>
    public TemplatePart? Name;
    /// <summary>A ship's levels: the ship, its External Base Template, that one's, and so on, each leveled list branching.</summary>
    public List<TemplateSource> Levels = [];
    public List<string> Notes = [];
    /// <summary>What couldn't be read, so that the answer may be incomplete.</summary>
    public List<string> NotChecked = [];
}

/// <summary>One NPC of the bulk list, with its Base Data part.</summary>
public sealed record TemplateNameRow(TemplateRecord Npc, TemplatePart Name)
{
    /// <summary>The different names the NPC can have, in order.</summary>
    public IReadOnlyList<string> Names => Name.Sources.Where(s => s.Problem == null && s.End.Name != null).Select(s => s.End.Name!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    public bool SomeWithoutName => Name.Sources.Any(s => s.Problem == null && s.End.Name == null);
    public IReadOnlyList<string> Problems => Name.Sources.Where(s => s.Problem != null).Select(s => $"{s.End.Text}: {s.Problem}").ToList();
}

public sealed class TemplateNamesResult
{
    /// <summary>What was listed: a plugin's file name or a list record.</summary>
    public required string Of;
    public string? Problem;
    public List<TemplateNameRow> Rows = [];
    /// <summary>Entries of the list that are no NPC in the loaded plugins.</summary>
    public List<string> NotNpcs = [];
    public List<string> NotChecked = [];
}

public static class TemplateChain
{
    const string NamePart = "TESFullName_Component", BaseData = "Base Data";

    /// <summary>The NPC parts in bit order, named as in the Creation Kit.</summary>
    public static readonly IReadOnlyList<string> NpcParts =
    [
        "Traits", "Stats", "Factions", "Spell List", "AI Data", "AI Packages", "Model/Animation", BaseData, "Inventory",
        "Script", "Def Package List", "Attack Data", "Keywords", "Reaction Radius", "Combat Style",
    ];

    /// <summary>One NPC or ship: each part's source, and its name.</summary>
    public static TemplateChainResult Run(TemplateChainSettings s, FormKey record)
    {
        var ix = new Index(s, lists: false);
        var node = ix.Get(record);
        var r = new TemplateChainResult { Record = node.Record, NotChecked = ix.NotChecked };
        if (node.Type is not ("NPC_" or "GBFM") || node.Problem != null)
        {
            r.Problem = (node.Problem is { } why ? $"{node.Record.Text}: {why}" : null) ?? (node.Type == null ? NotThere(ix, record) : $"{node.Record.Text} is a leveled list, not an NPC or a ship");
            return r;
        }
        r.Ship = node.Type == "GBFM";
        if (r.Ship && node.Sources.Count == 0 && node.Default == null && !node.IsShip)
        {
            r.Problem = $"{node.Record.Text} is a base form that is no ship and names no template";
            return r;
        }
        foreach (var part in r.Ship ? node.Sources.Keys.Append(NamePart).Distinct() : NpcParts)
            r.Parts.Add(Follow(ix, node, part));
        r.Name = r.Parts.First(p => p.Part == (r.Ship ? NamePart : BaseData));
        if (r.Ship) r.Levels = Walk(ix, node, n => n.Default);
        Notes(r, node);
        return r;
    }

    /// <summary>The name of every NPC a plugin holds (its own and its overrides), as the load order has them.</summary>
    public static TemplateNamesResult NamesOfPlugin(TemplateChainSettings s, string fileName)
    {
        var ix = new Index(s, lists: false);
        var r = new TemplateNamesResult { Of = SafeText.OneLine(fileName), NotChecked = ix.NotChecked };
        if (!s.Plugins.Any(p => p.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))) r.Problem = $"{r.Of} isn't in the load order";
        else Rows(ix, r, ix.HeldBy(fileName));
        return r;
    }

    /// <summary>The name of every NPC in a form list or a leveled NPC list; lists inside it are followed, and so are
    /// the entries other form lists add to a form list (Add To List).</summary>
    public static TemplateNamesResult NamesOfList(TemplateChainSettings s, FormKey list)
    {
        var ix = new Index(s, lists: true);
        var top = ix.Get(list);
        var r = new TemplateNamesResult { Of = top.Record.Text, NotChecked = ix.NotChecked };
        if (top.Type is not ("FLST" or "LVLN") || top.Problem != null)
        {
            r.Problem = (top.Problem is { } why ? $"{r.Of}: {why}" : null) ?? (top.Type == null ? NotThere(ix, list) : $"{r.Of} is no form list and no leveled NPC list");
            return r;
        }
        var npcs = new List<FormKey>();
        var seen = new HashSet<FormKey> { list };
        var todo = new Queue<Node>([top]);
        while (todo.TryDequeue(out var l))
            foreach (var k in l.Entries)
            {
                if (!seen.Add(k)) continue;
                var n = ix.Get(k);
                if (n.Type == "NPC_") npcs.Add(k);
                else if (n.Type is "FLST" or "LVLN" && n.Problem == null) todo.Enqueue(n);
                else r.NotNpcs.Add(n.Record.Text + (n.Problem is { } why ? $": {why}" : ""));
            }
        Rows(ix, r, npcs);
        return r;
    }

    static void Rows(Index ix, TemplateNamesResult r, IEnumerable<FormKey> npcs)
    {
        foreach (var k in npcs)
        {
            var n = ix.Get(k);
            r.Rows.Add(new TemplateNameRow(n.Record, n.Problem != null
                ? new TemplatePart(BaseData, true, [new TemplateSource(n.Record, [n.Record], null, n.Problem)])
                : Follow(ix, n, BaseData)));
        }
        r.Rows = r.Rows.OrderBy(x => x.Npc.EditorId, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Npc.Key.ToString(), StringComparer.Ordinal).ToList();
    }

    static string NotThere(Index ix, FormKey k) => $"no loaded plugin has [{k}] as an NPC, a ship or a leveled list of them"
        + (ix.NotChecked.Count > 0 ? ", but not everything could be read" : "");

    static void Notes(TemplateChainResult r, Node node)
    {
        if (!r.Ship)
        {
            var lists = r.Parts.Count(p => p.Sources.Any(x => x.Via != null));
            if (lists > 1)
                r.Notes.Add(node.EachTemplate
                    ? "Calc For Each Template is on, so each part that goes through a leveled list gets its own pick"
                    : "Calc For Each Template is off, so the game picks from a leveled list once and every part of that list comes from the same pick");
            foreach (var l in r.Name!.Sources.SelectMany(x => x.Chain).Where(c => c.Type == "LVLN" && c.Name != null).DistinctBy(c => c.Key))
                r.Notes.Add($"the leveled list {l.Text} has the override name \"{l.Name}\"; whether the game shows it here isn't proven");
            r.Notes.Add("a script or a quest alias can give a placed character another name");
        }
        else r.Notes.Add("which of these names the game shows for a placed ship isn't proven in every case: check it in the game");
    }

    // ---- the walk ----

    static TemplatePart Follow(Index ix, Node start, string part)
    {
        var sources = Walk(ix, start, n => n.Target(part), part);
        return new TemplatePart(part, sources is [{ Problem: null, Chain.Count: 1 }], sources);
    }

    /// <summary>Every record a walk from start can end on. next: the record a node points to, or null when the walk ends
    /// there. A record is walked once: the chain shown is the first that reaches it.</summary>
    static List<TemplateSource> Walk(Index ix, Node start, Func<Node, FormKey?> next, string? part = null)
    {
        var ends = new List<TemplateSource>();
        var done = new HashSet<FormKey>();
        var path = new List<Node>();
        void End(Node n, string? problem) => ends.Add(new TemplateSource(n.Record, path.Select(p => p.Record).ToList(),
            path.FirstOrDefault(p => p.IsList)?.Record, problem));
        void Visit(FormKey k)
        {
            var n = ix.Get(k);
            var loops = path.Any(p => p.Key == k);
            if (!loops && !done.Add(k)) return;
            path.Add(n);
            if (loops) End(n, "the chain comes back to this record, so it never ends");
            else if (n.Problem != null) End(n, n.Problem);
            else if (n.Type == null) End(n, NotThere(ix, k));
            else if (n.IsShipKind != start.IsShipKind) End(n, $"the template is a {n.Type} record, which can't supply this");
            else if (n.IsList)
            {
                if (n.Entries.Count == 0) End(n, "the leveled list has no entries");
                foreach (var e in n.Entries) Visit(e);
            }
            else if (part != null && n.Unset(part)) End(n, "the record takes this part from a template but names none");
            else if (next(n) is { } to) Visit(to);
            else End(n, null);
            path.RemoveAt(path.Count - 1);
        }
        Visit(start.Key);
        return ends;
    }

    // ---- reading ----

    /// <summary>A record as the game uses it, with only what the walk needs.</summary>
    sealed class Node
    {
        public required FormKey Key;
        public required TemplateRecord Record;
        public string? Type => Record.Type;
        public string? Problem;
        public bool IsShip, EachTemplate;
        public int Uses;
        public FormKey?[] Slots = [];
        /// <summary>An NPC's Default Template, a ship's External Base Template.</summary>
        public FormKey? Default;
        /// <summary>A ship's parts by name, with the record each comes from (null: the record names none).</summary>
        public Dictionary<string, FormKey?> Sources = new(StringComparer.Ordinal);
        /// <summary>A list's entries, each record once, in order.</summary>
        public List<FormKey> Entries = [];
        public bool IsList => Type is "LVLN" or "LVLB" or "FLST";
        public bool IsShipKind => Type is "GBFM" or "LVLB";

        static int Bit(string part) { for (int i = 0; i < NpcParts.Count; i++) if (NpcParts[i] == part) return i; return -1; }

        bool Takes(string part) => Type == "NPC_" ? (Uses >> Bit(part) & 1) != 0 : Sources.ContainsKey(part);

        public FormKey? Target(string part) => !Takes(part) ? null : Type == "NPC_" ? Slots.ElementAtOrDefault(Bit(part)) ?? Default : Sources[part];

        public bool Unset(string part) => Takes(part) && Target(part) == null;
    }

    sealed class Index
    {
        readonly Dictionary<FormKey, List<(PluginInfo Plugin, IMajorRecordGetter Rec)>> copies = [];
        readonly Dictionary<FormKey, Node> nodes = [];
        readonly HashSet<FormKey> leftOut = [];
        readonly List<(FormKey Key, string File, string Text)> about = [];
        /// <summary>What the answer lacks: groups that couldn't be read, and the copies left out of the records asked for.</summary>
        public readonly List<string> NotChecked = [];

        void About(FormKey k, PluginInfo p, string text) => about.Add((k, p.FileName, text));

        void Tell(Func<(FormKey Key, string File, string Text), bool> which)
        {
            foreach (var a in about.Where(which)) if (!NotChecked.Contains(a.Text)) NotChecked.Add(a.Text);
        }

        public Index(TemplateChainSettings s, bool lists)
        {
            foreach (var p in s.Plugins)
            {
                s.Progress?.Invoke($"Reading the NPCs, ships and leveled lists in {p.FileName}");
                Analyzer.Where = $"reading the templates in {p.FileName}";
                Read(p, "NPCs", () => p.Mod.Npcs);
                Read(p, "biome markers", () => p.Mod.BiomeMarkers);
                Read(p, "leveled NPC lists", () => p.Mod.LeveledNpcs);
                Read(p, "base forms", () => p.Mod.GenericBaseForms);
                Read(p, "leveled base forms", () => p.Mod.LeveledBaseForms);
                if (lists) Read(p, "form lists", () => p.Mod.FormLists);
                foreach (var k in ReadRepair.LeftOutOf(p.Mod))
                {
                    leftOut.Add(k);
                    About(k, p, $"[{k}] in {p.FileName}: the record couldn't be read, so this plugin's copy isn't counted");
                }
            }
        }

        void Read(PluginInfo p, string what, Func<IEnumerable<IMajorRecordGetter>> group)
        {
            try
            {
                foreach (var rec in group())
                {
                    if (!copies.TryGetValue(rec.FormKey, out var l)) copies[rec.FormKey] = l = [];
                    else if (Sig(l[0].Rec) is var first && first != Sig(rec))
                    {
                        About(rec.FormKey, p, $"[{rec.FormKey}] is a {first} record in {l[0].Plugin.FileName} and a {Sig(rec)} record in {p.FileName}; the game keeps the first, so the second is left out here");
                        continue;
                    }
                    // How the game merges the component list of a partial ship record isn't known.
                    else if (rec is IGenericBaseFormGetter && FieldCompare.IsPartial(rec))
                    {
                        About(rec.FormKey, p, $"[{rec.FormKey}] in {p.FileName} is a partial form; its changes aren't counted");
                        continue;
                    }
                    l.Add((p, rec));
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                NotChecked.Add($"{p.FileName}: its {what} couldn't be read in full ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])})");
            }
        }

        /// <summary>The NPCs a plugin holds. Its records that were left out are told, since any of them could be an NPC.</summary>
        public IEnumerable<FormKey> HeldBy(string file)
        {
            Tell(a => a.File.Equals(file, StringComparison.OrdinalIgnoreCase));
            return copies.Where(c => c.Value.Any(x => x.Rec is INpcGetter && x.Plugin.FileName.Equals(file, StringComparison.OrdinalIgnoreCase))).Select(c => c.Key);
        }

        public Node Get(FormKey k)
        {
            if (nodes.TryGetValue(k, out var n)) return n;
            Tell(a => a.Key == k);
            if (!copies.TryGetValue(k, out var l))
                n = new Node { Key = k, Record = new(k, null, null, null, null), Problem = leftOut.Contains(k) ? "the record couldn't be read" : null };
            else
            {
                var win = l[^1];
                string? eid = null;
                try
                {
                    eid = FindCommand.GameEditorId(l);
                    // a deleted copy holds no data, so it isn't parsed
                    n = !win.Rec.IsDeleted ? Parse(k, l, eid)
                        : new Node { Key = k, Record = new(k, Sig(win.Rec), eid, null, win.Plugin.FileName), Problem = $"the record is deleted in {win.Plugin.FileName}" };
                }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    n = new Node { Key = k, Record = new(k, Sig(win.Rec), eid, null, win.Plugin.FileName), Problem = $"the record couldn't be read ({e.GetType().Name})" };
                }
            }
            if (n.Type == "FLST") n.Entries = n.Entries.Concat(AddedTo(k)).Distinct().ToList();
            return nodes[k] = n;
        }

        Dictionary<FormKey, List<FormKey>>? adders;

        /// <summary>The entries that other form lists add to list k when the game loads (their Add To List field).</summary>
        IEnumerable<FormKey> AddedTo(FormKey k)
        {
            if (adders == null)
            {
                adders = [];
                if (leftOut.Count(x => !copies.TryGetValue(x, out var c) || c[^1].Rec is IFormListGetter) is > 0 and var n)
                    NotChecked.Add($"{S(n, "record")} in the load order couldn't be read; a form list among them could add entries to this list");
                foreach (var (key, l) in copies.Where(c => c.Value[^1].Rec is IFormListGetter { IsDeleted: false }))
                    try
                    {
                        if (Link(Field<IFormLinkGetter>(l, "AddToList")) is not { } to) continue;
                        if (!adders.TryGetValue(to, out var from)) adders[to] = from = [];
                        from.AddRange(Keys(Field<IEnumerable<IFormLinkGetter>>(l, "Items")));
                    }
                    catch (Exception e) when (Fatal.Recoverable(e)) { NotChecked.Add($"[{key}]: the form list couldn't be read ({e.GetType().Name})"); }
            }
            return adders.GetValueOrDefault(k) ?? [];
        }

        static string Sig(IMajorRecordGetter r) => r switch
        {
            INpcGetter => "NPC_", ILeveledNpcGetter => "LVLN", IGenericBaseFormGetter => "GBFM", ILeveledBaseFormGetter => "LVLB", IBiomeMarkerGetter => "BMMO", _ => "FLST",
        };

        static T? Field<T>(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> l, string name) =>
            FieldCompare.Fields(l[^1].Rec.GetType()).FirstOrDefault(p => p.Name == name) is { } p && FindCommand.GameValue(l, p, null) is T v ? v : default;

        static FormKey? Link(IFormLinkGetter? l) => l is { IsNull: false } ? l.FormKey : null;

        static Node Parse(FormKey k, List<(PluginInfo Plugin, IMajorRecordGetter Rec)> l, string? eid)
        {
            var sig = Sig(l[^1].Rec);
            k = l[0].Rec.FormKey;   // spelled as its own plugin's name, not as the plugin that links to it spells it
            Node New(string? name) => new() { Key = k, Record = new(k, sig, eid, name, l[^1].Plugin.FileName) };
            Node n;
            switch (l[^1].Rec)
            {
                case INpcGetter:
                    n = New(Name(Field<Mutagen.Bethesda.Strings.ITranslatedStringGetter>(l, "Name")));
                    n.Uses = (int)Field<Npc.TemplateActorType>(l, "UseTemplateActors");
                    n.EachTemplate = (Field<Npc.Flag>(l, "Flags") & Npc.Flag.CalcForEachTemplate) != 0;
                    n.Default = Link(Field<IFormLinkGetter>(l, "DefaultTemplate"));
                    if (Field<ITemplateActorsGetter>(l, "TemplateActors") is { } t)
                        n.Slots = new IFormLinkGetter[]
                        {
                            t.TraitTemplate, t.StatsTemplate, t.FactionsTemplate, t.SpellListTemplate, t.AiDataTemplate, t.AiPackagesTemplate,
                            t.ModelOrAnimationTemplate, t.BaseDataTemplate, t.InventoryTemplate, t.ScriptTemplate, t.DefPackListTemplate,
                            t.AttackDataTemplate, t.KeywordsTemplate, t.Unknown1, t.Unknown2,
                        }.Select(Link).ToArray();
                    return n;
                case ILeveledNpcGetter:
                    n = New(Name(Field<Mutagen.Bethesda.Strings.ITranslatedStringGetter>(l, "OverrideName")));
                    n.Entries = Keys(Field<IEnumerable<ILeveledNpcEntryGetter>>(l, "Entries")?.Select(e => (IFormLinkGetter)e.Reference));
                    return n;
                case ILeveledBaseFormGetter:
                    n = New(null);
                    n.Entries = Keys(Field<IEnumerable<ILeveledBaseFormEntryGetter>>(l, "Entries")?.Select(e => (IFormLinkGetter)e.Reference));
                    return n;
                case IGenericBaseFormGetter:
                    var parts = Field<IEnumerable<IAComponentGetter>>(l, "Components")?.ToList() ?? [];
                    n = New(Name(parts.OfType<IFullNameComponentGetter>().FirstOrDefault()?.Name));
                    n.IsShip = parts.OfType<IBlueprintComponentGetter>().Any();
                    foreach (var x in parts.OfType<IExternalDataSourceComponentGetter>())
                    {
                        n.Default ??= Link(x.ExternalBaseTemplate);
                        foreach (var src in x.Sources) n.Sources[src.Name] = Link(src.Source);
                    }
                    return n;
                case IBiomeMarkerGetter:
                    n = New(null);
                    n.Problem = "a biome marker, which the game swaps for a creature of the planet's biome, so the records don't say which";
                    return n;
                default:
                    n = New(null);
                    n.Entries = Keys(Field<IEnumerable<IFormLinkGetter>>(l, "Items"));
                    return n;
            }
        }

        static List<FormKey> Keys(IEnumerable<IFormLinkGetter>? links) => links?.Where(l => !l.IsNull).Select(l => l.FormKey).Distinct().ToList() ?? [];

        /// <summary>A name as text; null when the record has none. A name whose text isn't in the plugin's string files says so.</summary>
        static string? Name(Mutagen.Bethesda.Strings.ITranslatedStringGetter? s) =>
            s == null ? null : s.String is not { } text ? "(name text not found)" : text.Length == 0 ? null : SafeText.OneLine(text);
    }

    // ---- writing ----

    static string S(int n, string one, string? many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";
    static string Quoted(string? name) => name == null ? "(no name)" : $"\"{name}\"";
    static string PartName(string p) => SafeText.OneLine(p == NamePart ? "Name (TESFullName_Component)" : p);

    static void Cut(List<string> lines, int total, int max, string indent)
    {
        if (max > 0 && total > max) lines.Add($"{indent}... and {total - max} more (--max 0 lists all)");
    }

    static IEnumerable<T> Top<T>(IReadOnlyList<T> l, int max) => max > 0 ? l.Take(max) : l;

    /// <summary>The text of a result. max: records shown per list (0: all).</summary>
    public static List<string> Lines(TemplateChainResult r, int max)
    {
        if (r.Problem != null) return [r.Problem, .. NotCheckedLines(r.NotChecked)];
        var o = new List<string> { $"{(r.Ship ? "ship" : "NPC")} {r.Record.Text}, winner {r.Record.Winner}" };
        var name = r.Name!;
        if (r.Ship)
        {
            o.Add("  Names, level by level:");
            var levels = r.Levels.SelectMany(l => l.Chain).DistinctBy(c => c.Key).ToList();
            foreach (var c in Top(levels, max)) o.Add($"    {c.Text}: {(c.Type == "LVLB" ? "a leveled list" : c.Type == null ? "not found" : Quoted(c.Name))}");
            Cut(o, levels.Count, max, "    ");
            foreach (var l in r.Levels.Where(l => l.Problem != null && l.Chain.Count > 1)) o.Add($"    {l.End.Text}: {l.Problem}");
            if (levels.Count == 1) o.Add("    (the record names no External Base Template)");
        }
        if (name.Own) o.Add($"  Name{(r.Ship ? " the record says to use" : "")}: {Quoted(r.Record.Name)}, the record's own");
        else
        {
            var via = name.Sources.FirstOrDefault(s => s.Via != null)?.Via;
            o.Add($"  Name{(r.Ship ? " the record says to use" : "")}: from {(via != null ? $"one of {S(name.Sources.Count, "record")}, through the leveled list {via.Text}" : "its template")}");
            foreach (var s in Top(name.Sources, max)) o.Add($"    {(s.Problem ?? Quoted(s.End.Name))}, {s.End.Text}");
            Cut(o, name.Sources.Count, max, "    ");
            if (r.Record.Name != null) o.Add($"    the record's own name {Quoted(r.Record.Name)} is there too, but the record says to take the name from {(via != null ? "the list" : "the template")}");
        }
        if (r.Parts.Where(p => p.Own).ToList() is { Count: > 0 } own) o.Add($"  Its own: {string.Join(", ", own.Select(p => PartName(p.Part)))}");
        foreach (var g in r.Parts.Where(p => !p.Own).GroupBy(p => string.Join("|", p.Sources.Select(s => string.Join(">", s.Chain.Select(c => c.Key)) + s.Problem))))
        {
            var sources = g.First().Sources;
            o.Add($"  {string.Join(", ", g.Select(p => PartName(p.Part)))}: from {(sources.Count == 1 ? (sources[0].Problem == null ? sources[0].End.Text : "nowhere known") : $"one of {S(sources.Count, "record")}")}");
            foreach (var s in Top(sources, max))
                o.Add($"    {string.Join(" -> ", s.Chain.Select(c => c.Text + (c.Type is "LVLN" or "LVLB" ? " (leveled list)" : "")))}{(s.Problem != null ? $": {s.Problem}" : "")}");
            Cut(o, sources.Count, max, "    ");
        }
        foreach (var n in r.Notes) o.Add($"  Note: {n}");
        o.AddRange(NotCheckedLines(r.NotChecked));
        return o;
    }

    static IEnumerable<string> NotCheckedLines(List<string> l) => l.Select(x => $"  Not checked: {x}");

    public static string Summary(TemplateChainResult r)
    {
        if (r.Problem != null) return r.Problem;
        var taken = r.Parts.Count(p => !p.Own);
        var bad = r.Parts.Count(p => p.Sources.Any(s => s.Problem != null));
        return $"{taken} of {S(r.Parts.Count, "part")} from a template"
            + (bad > 0 ? $", {bad} with a chain that doesn't end on a record that holds the part" : "") + Unread(r.NotChecked);
    }

    static string Unread(List<string> l) => l.Count > 0 ? $"; {S(l.Count, "thing")} not checked" : "";

    /// <summary>The bulk list as text, one NPC per line. max: NPCs shown, and names shown per NPC (0: all).</summary>
    public static List<string> Lines(TemplateNamesResult r, int max)
    {
        if (r.Problem != null) return [r.Problem, .. NotCheckedLines(r.NotChecked)];
        var o = new List<string> { $"NPC names in {r.Of}" };
        foreach (var x in Top(r.Rows, max)) o.Add($"  {x.Npc.Text}: {RowText(x, max)}");
        Cut(o, r.Rows.Count, max, "  ");
        foreach (var x in Top(r.NotNpcs, max)) o.Add($"  not an NPC in the loaded plugins: {x}");
        Cut(o, r.NotNpcs.Count, max, "  ");
        if (r.Rows.Count > 0) o.Add("  Note: a script or a quest alias can give a placed character another name");
        o.AddRange(NotCheckedLines(r.NotChecked));
        return o;
    }

    static string RowText(TemplateNameRow x, int max)
    {
        var names = x.Names.Select(n => Quoted(n)).ToList();
        if (x.SomeWithoutName) names.Add("(no name)");
        var text = string.Join(" or ", Top(names, max)) + (max > 0 && names.Count > max ? $" or {names.Count - max} more" : "");
        if (x.Problems.Count > 0) text += (text.Length > 0 ? "; " : "") + string.Join("; ", Top(x.Problems, max));
        if (x.Name.Own) return text;
        var ends = x.Name.Sources.Where(s => s.Problem == null).ToList();
        return text + (ends.Count == 1 ? $", from {ends[0].End.Text}" : ends.Count > 1 ? $", from one of {ends.Count} records" : "")
            + (x.Name.Sources.FirstOrDefault(s => s.Via != null)?.Via is { } via ? $" through the leveled list {via.Text}" : "")
            + (x.Npc.Name != null ? $"; its own name {Quoted(x.Npc.Name)} is there too" : "");
    }

    public static string Summary(TemplateNamesResult r)
    {
        if (r.Problem != null) return r.Problem;
        var none = r.Rows.Count(x => x.Names.Count == 0 && x.Problems.Count == 0);
        var bad = r.Rows.Count(x => x.Problems.Count > 0);
        return $"{S(r.Rows.Count, "NPC")}, {r.Rows.Count(x => !x.Name.Own && x.Names.Count > 0)} with a name from a template, {none} with no name"
            + (bad > 0 ? $", {bad} with a chain that doesn't end on an NPC" : "") + Unread(r.NotChecked);
    }

    static JsonObject Json(TemplateRecord r) => new()
    {
        ["formKey"] = r.Key.ToString(), ["type"] = r.Type, ["editorId"] = r.EditorId, ["name"] = r.Name, ["winner"] = r.Winner,
    };

    static JsonArray Array<T>(IEnumerable<T> items, Func<T, JsonNode?> node) => new(items.Select(node).ToArray());

    static JsonObject Json(TemplateSource s) => new()
    {
        ["source"] = Json(s.End), ["problem"] = s.Problem, ["viaList"] = s.Via?.Key.ToString(), ["chain"] = Array(s.Chain, c => Json(c)),
    };

    static JsonObject Json(TemplatePart p, int max) => new()
    {
        ["part"] = p.Part, ["own"] = p.Own, ["sourceCount"] = p.Sources.Count, ["sources"] = Array(Top(p.Sources, max), s => Json(s)),
    };

    public static JsonObject Json(TemplateChainResult r, int max) => new()
    {
        ["record"] = Json(r.Record), ["problem"] = r.Problem, ["kind"] = r.Problem != null ? null : r.Ship ? "ship" : "npc",
        ["name"] = r.Name == null ? null : Json(r.Name, max),
        ["levels"] = Array(Top(r.Levels, max), s => Json(s)), ["levelCount"] = r.Levels.Count,
        ["parts"] = Array(r.Parts, p => Json(p, max)),
        ["notes"] = Array(r.Notes, x => JsonValue.Create(x)), ["notChecked"] = Array(r.NotChecked, x => JsonValue.Create(x)),
    };

    public static JsonObject Json(TemplateNamesResult r, int max) => new()
    {
        ["of"] = r.Of, ["problem"] = r.Problem, ["npcCount"] = r.Rows.Count,
        ["npcs"] = Array(Top(r.Rows, max), x => new JsonObject
        {
            ["npc"] = Json(x.Npc), ["names"] = Array(x.Names, n => JsonValue.Create(n)), ["someWithoutName"] = x.SomeWithoutName, ["baseData"] = Json(x.Name, max),
        }),
        ["notNpcCount"] = r.NotNpcs.Count, ["notNpcs"] = Array(Top(r.NotNpcs, max), x => JsonValue.Create(x)),
        ["notChecked"] = Array(r.NotChecked, x => JsonValue.Create(x)),
    };
}
