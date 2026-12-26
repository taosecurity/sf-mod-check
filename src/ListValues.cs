// sf-mod-check: the values of a list's entries, in the form in which find --compare (ListCompare.cs) matches and compares
// them (0.38.1). A plugin stores a link as a number whose first digits depend on its own master list, so a copy of an
// entry in a plugin with other masters has other numbers and says the same. Here every link is the record it names. Where
// Mutagen gives a number, bytes or a text for one, HiddenMembers and HiddenNumbers know the place: this file keeps no
// list of its own. Two values are equal when their parts are, and nothing in ListCompare compares stored numbers any other way.
//
// Not covered: other data that Mutagen gives as bytes, and a number of a condition function it doesn't know. Nothing here
// says where a link is in them (Unknown), so they are compared as they are, and ListCompare.Run adds a note.
using System.Collections;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>The parts of one value, in order: texts, numbers and other simple values, compared by their own Equals.
/// Error: why a part couldn't be read; that part counts as equal to another one that failed in the same way. Unknown: the parts that may hold a link nobody knows of.</summary>
sealed class PlainValue(List<object> parts, string? error, List<byte[]> unknown) : IEquatable<PlainValue>
{
    readonly int hash = parts.Aggregate(new HashCode(), (h, p) => { h.Add(p); return h; }).ToHashCode();
    readonly List<object> parts = parts;
    public readonly string? Error = error;
    public readonly List<byte[]> Unknown = unknown;

    /// <summary>What an entry known by its whole value is filed under. Equal values have the same one. VoiceFile A = B and B = C doesn't say A = C,
    /// so here a voice file is only its number, and the values themselves are compared pair by pair.</summary>
    public PlainValue Group => parts.Any(p => p is VoiceFile) ? new([.. parts.Select(p => p is VoiceFile f ? f.File : p)], Error, Unknown) : this;

    /// <summary>Whether it has a voice file number that can mean the file of more than one light or medium plugin.</summary>
    public bool VoiceUnsure => parts.Any(p => p is VoiceFile { Plugins.Count: > 1 });

    public bool Equals(PlainValue? o) => o != null && hash == o.hash && parts.SequenceEqual(o.parts);
    public override bool Equals(object? o) => Equals(o as PlainValue);
    public override int GetHashCode() => hash;
}

/// <summary>Reads the values of one plugin's list. plugins: the load order, which says what kind of record an owner is.</summary>
sealed class ListValues(PluginInfo plugin, IReadOnlyList<PluginInfo> plugins)
{
    const int MaxDepth = 40;   // a guard; real values stay far above it

    readonly Lazy<IdMap> ids = new(() => PerkActivityLinks.IdsFor(plugin, plugins.ToDictionary(p => p.FileName, p => PerkActivityLinks.StyleOf(p.Mod), StringComparer.OrdinalIgnoreCase)));

    /// <summary>A plugin's name in a FormKey keeps the spelling of the file it was read from; the game ignores letter case.</summary>
    public static string Key(FormKey k) => k.ToString().ToLowerInvariant();

    static string Link(FormKey k) => k.IsNull ? "no record" : "record " + Key(k);

    /// <summary>A value as it is compared. holder, name: the object and member it is from, when it is one member of an entry.</summary>
    public PlainValue Plain(object? v, object? holder = null, string name = "")
    {
        var parts = new List<object>();
        string? error = null;
        var unknown = new List<byte[]>();
        Try(() => AddMember(holder, name, v, 0));
        return new PlainValue(parts, error, unknown);

        void Try(Action read)
        {
            try { read(); }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                error = (e.InnerException ?? e).GetType().Name;
                parts.Add("not read: " + error);
            }
        }

        void AddMember(object? holder, string name, object? v, int depth)
        {
            // ListCompare gives an entry's whole numbers as long
            if (holder != null && HiddenMembers.Parts(holder, name, v is long n ? unchecked((int)n) : v, ids.Value) is { } hidden) parts.AddRange(hidden.Select(p => p is FormKey k ? Link(k) : p));
            else if (holder is IConditionDataGetter && Parameter(v) is { } p) parts.Add(p);
            else
            {
                if (holder is IUnknownConditionDataGetter && v is int i && (uint)i is > 0xFFFFFF and < 0xFF000000) unknown.Add(BitConverter.GetBytes(i));   // a plugin's digits in front
                Add(v, depth);
            }
        }

        void Add(object? v, int depth)
        {
            if (depth > MaxDepth) throw new InvalidOperationException("a value is nested too deep to be compared");
            switch (v)
            {
                case null: parts.Add("nothing"); return;
                case string s: parts.Add("text " + s); return;
                case ITranslatedStringGetter t: parts.Add("text " + t.String); return;
                case IFormLinkGetter l: parts.Add(Link(l.FormKey)); return;
                case IAssetLinkGetter a: parts.Add("file " + a.DataRelativePath.Path.ToLowerInvariant()); return;
                case Type t: parts.Add(t.FullName ?? t.Name); return;
                case IExtraDataGetter x: parts.Add(Owner(Typed(x).Owner)); parts.Add(x.ItemCondition); return;
            }
            if (Overrides.TryBlob(v, out var bytes)) { parts.Add("bytes " + Convert.ToHexString(bytes)); if (bytes.Length >= 4) unknown.Add(bytes.ToArray()); return; }
            var type = v.GetType();
            if (v is IEnumerable list)
            {
                var l = list.Cast<object?>().ToList();
                // the game finds scripts and their properties by name, so their order says nothing
                if (l.Count > 0 && l.All(x => x is IScriptEntryGetter)) l = l.OrderBy(x => ((IScriptEntryGetter)x!).Name, StringComparer.Ordinal).ToList();
                else if (l.Count > 0 && l.All(x => x is IScriptPropertyGetter)) l = l.OrderBy(x => ((IScriptPropertyGetter)x!).Name, StringComparer.Ordinal).ToList();
                parts.Add($"list of {l.Count}");
                foreach (var x in l) Add(x, depth + 1);
                return;
            }
            if (type.IsValueType && !(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))) { parts.Add(v); return; }
            parts.Add(type.FullName ?? type.Name);
            foreach (var p in DeepCompare.DiffIgnoringPadding.Properties(type))
            {
                parts.Add(p.Name);
                Try(() => AddMember(v, p.Name, p.GetValue(v), depth + 1));
            }
        }
    }

    /// <summary>What a condition parameter that Mutagen knows as a link, an alias or package data is compared by; Mutagen keeps the stored number beside it.</summary>
    static string? Parameter(object? v) => ConditionWalker.Param(v) switch
    {
        { Kind: ConditionWalker.Kind.Link, Key: var key } => Link(key),
        { Kind: ConditionWalker.Kind.NotForm } => null,
        { Kind: var kind, Index: var index } => $"{kind} {index}",
    };

    /// <summary>Whether these bytes, equal in both plugins, can still say two things: a number in them names an existing record (exists), and
    /// another one, or none, in the other plugin.</summary>
    public bool NamesAnother(byte[] data, ListValues other, Func<FormKey, bool> exists)
    {
        for (int at = 0; at + 4 <= data.Length; at++)
        {
            var n = LinkPlaces.U32(data, at);
            if ((n & 0xFFFFFF) == 0 || n >= 0xFF000000) continue;
            var (a, b) = (Named(n), other.Named(n));
            if (a != b && (a is { } x && exists(x) || b is { } y && exists(y))) return true;
        }
        return false;
    }

    FormKey? Named(uint n) => ids.Value.Decode(n).File == null ? null : PluginEdit.KeyFor(ids.Value, n);

    /// <summary>A placed object's snap links from the bytes of its XSL1 field (Mutagen reads them shifted): the linked object and the pairs of nodes.</summary>
    public List<SnapLink> Snaps(FormKey record)
    {
        var lay = RecordLayouts.ReadMany(plugin, [record], plugins.ToDictionary(p => p.FileName, p => (p.Mod.ModKey, PerkActivityLinks.StyleOf(p.Mod)), StringComparer.OrdinalIgnoreCase), plugin.Masters, 0, keepBody: true)[record];
        if (lay.Body == null) throw new InvalidDataException(lay.Problem);
        var data = Subrecords.Parse(lay.Body, out _).First(f => f.Type == "XSL1").Data;
        var found = new List<SnapLink>();
        foreach (var at in HiddenNumbers.Links("REFR", "XSL1", data) ?? throw new InvalidDataException("XSL1 isn't laid out as expected"))
        {
            var snap = new SnapLink();
            if (LinkPlaces.U32(data, at) is > 0 and var to) snap.LinkedReference.SetTo(PluginEdit.KeyFor(ids.Value, to));   // past the end of the masters: as Mutagen reads a link
            for (int i = 0; i < LinkPlaces.U32(data, at + 4); i++)
                snap.Links.Add(new SnapLinkItem { ParentNode = LinkPlaces.U32(data, at + 8 + 8 * i), LinkedNode = LinkPlaces.U32(data, at + 12 + 8 * i) });
            found.Add(snap);
        }
        return found;
    }

    /// <summary>An entry's extra data with its owner as what it is. Mutagen gives a faction or an NPC only when the plugin itself
    /// has a copy of it, and otherwise two links, of which the second is really a faction's rank.</summary>
    public IExtraDataGetter Typed(IExtraDataGetter x)
    {
        if (x.Owner is not IUntypedOwnerGetter o || o.OwnerData.IsNull) return x;
        var (who, other) = (o.OwnerData.FormKey, o.VariableData.FormKey);
        if (plugins.Any(p => p.Mod.Factions.ContainsKey(who)))
        {
            // the rank was read as a FormID; -1 is FFFFFFFF
            var owner = new FactionOwner { RequiredRank = other.ID == 0xFFFFFF ? -1 : (int)other.ID };
            owner.Faction.SetTo(who);
            return new ExtraData { Owner = owner, ItemCondition = x.ItemCondition };
        }
        if (plugins.Any(p => p.Mod.Npcs.ContainsKey(who)))
        {
            var owner = new NpcOwner();
            owner.Npc.SetTo(who);
            owner.Global.SetTo(other);
            return new ExtraData { Owner = owner, ItemCondition = x.ItemCondition };
        }
        return x;
    }

    static string Owner(IOwnerTargetGetter o) => o switch
    {
        IFactionOwnerGetter f => $"faction {Link(f.Faction.FormKey)} rank {f.RequiredRank}",
        INpcOwnerGetter n => $"NPC {Link(n.Npc.FormKey)} global {Link(n.Global.FormKey)}",
        IUntypedOwnerGetter u => $"owner {Link(u.OwnerData.FormKey)} {Link(u.VariableData.FormKey)}",
        _ => o.GetType().Name,
    };
}
