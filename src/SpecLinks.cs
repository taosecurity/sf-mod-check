// sf-mod-check: what SpecCheck.cs needs where a link is stored in a place that Mutagen gives as a number, bytes or text, and the
// text of a condition (0.38.1). A plugin stores a link as a number whose first digits depend on its own master list. Compared as
// a number, a link would match another record in a plugin with other masters, so it is read as the record it names.
//
// Which places hold a link is not said here: HiddenMembers knows Mutagen's members, and LinkPlaces finds the links in a record's
// stored bytes. A value that they can't tell from a link is not compared (LinkInDoubt).
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>A value that holds a link, or may hold one, and that can't be read as the record it names.</summary>
sealed class LinkInDoubt(string why) : Exception($"not compared as a link: {why}. No value in the spec can be compared with it: leave this field out, and look at it with find --full");

/// <summary>The links that LinkPlaces finds in the records of a spec, looked for once for each plugin, when the first value needs it.</summary>
/// <param name="plugins">the load order, for the masters' kinds and folders</param>
/// <param name="records">the records of the spec that a plugin has</param>
sealed class SpecPlaces(IReadOnlyList<PluginInfo> plugins, Func<PluginInfo, List<FormKey>> records)
{
    /// <param name="Why">why the links couldn't be looked for</param>
    sealed record InPlugin(LinkPlaces.Source? Source, Dictionary<FormKey, LinkPlaces.Found> Found, string? Why);

    // by reference: a PluginInfo is a record, and its hash code goes through the whole plugin
    readonly Dictionary<PluginInfo, InPlugin> read = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<PluginInfo, IdMap> maps = new(ReferenceEqualityComparer.Instance);

    public IdMap Ids(PluginInfo p)
    {
        if (maps.TryGetValue(p, out var ids)) return ids;
        var styles = new Dictionary<string, Style>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in plugins) styles[x.FileName] = PerkActivityLinks.StyleOf(x.Mod);
        return maps[p] = PerkActivityLinks.IdsFor(p, styles);
    }

    InPlugin Read(PluginInfo p)
    {
        if (read.TryGetValue(p, out var done)) return done;
        try
        {
            var folders = plugins.Where(x => p.Masters.Contains(x.FileName, StringComparer.OrdinalIgnoreCase)).Prepend(p).Select(x => Path.GetDirectoryName(Path.GetFullPath(x.Path))!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var keys = records(p);
            var source = LinkPlaces.Open(p.Path, folders);
            source.Load(keys);
            return read[p] = new(source, LinkPlaces.Find(p.Path, folders, keys, "spec-check"), null);
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"spec-check: the links of {p.FileName} can't be looked for: {e.GetType().Name}: {SafeText.OneLine(e.Message)}");
            return read[p] = new(null, [], SafeText.OneLine(e.Message));
        }
    }

    /// <summary>The record that a number stored in this record names, when it is a link that Mutagen doesn't list; null when it is an ordinary number.</summary>
    public FormKey? Link(PluginInfo p, FormKey record, uint number)
    {
        if (number == 0) return null;
        var (source, found, why) = Read(p);
        if (!found.TryGetValue(record, out var its) || source?.Records.GetValueOrDefault(record) is not { } stored)
            return number >= LinkPlaces.FirstModId ? throw NotFound(number, why) : null;
        var links = its.Links.Where(l => l is { Unlisted: true, Text: 0, Voice: false } && l.Number == number).ToList();
        if (links.Count == 0) return its.Unplaced.Exists(l => l.Number == number) ? throw NotFound(number, null) : null;
        // the same four bytes at a place that is no link: this value can be either
        for (int i = 0; i < stored.Fields.Count; i++)
        {
            var data = stored.Fields[i].Data;
            for (int at = 0; at + 4 <= data.Length; at++)
                if (LinkPlaces.U32(data, at) == number && !its.Links.Exists(l => l.Field == i && Math.Abs(l.At - at) < 4))
                    throw new LinkInDoubt($"the record holds {number} as a link and as a plain number, and which of them this is can't be told");
        }
        return new FormKey(ModKey.FromFileName(links[0].File), links[0].Local);
    }

    static LinkInDoubt NotFound(uint number, string? why) => new($"{number} may name a record, and that can't be told{(why == null ? "" : $" ({why})")}");

    /// <summary>Stops when bytes that Mutagen gives as they are hold a link: its number depends on the order of the masters.</summary>
    public void Bytes(PluginInfo p, FormKey record, byte[] value)
    {
        if (value.Length < 4 || value.All(b => b == 0)) return;
        var (source, found, why) = Read(p);
        if (!found.TryGetValue(record, out var its) || source?.Records.GetValueOrDefault(record) is not { } stored)
        {
            for (int at = 0; at + 4 <= value.Length; at++)
                if (LinkPlaces.U32(value, at) >= LinkPlaces.FirstModId) throw new LinkInDoubt($"these bytes may hold a link, and that can't be told{(why == null ? "" : $" ({why})")}");
            return;
        }
        for (int i = 0; i < stored.Fields.Count; i++)
        {
            var data = stored.Fields[i].Data;
            for (int at = 0; at + value.Length <= data.Length && data.AsSpan(at).IndexOf(value) is >= 0 and var next; at++)
            {
                at += next;
                if (its.Links.Where(l => l.Unlisted && l.File.Length > 0).Concat(its.Unplaced).FirstOrDefault(l => l.Field == i && l.At >= at && l.At + 4 <= at + value.Length) is { File: not null } link)
                    throw new LinkInDoubt($"these bytes hold a link ({new FormKey(ModKey.FromFileName(link.File), link.Local)} at byte {link.At - at}), and its number depends on the order of the masters");
            }
        }
    }

    /// <summary>Stops at a link that Mutagen made of a count or a node number (a placed object's snap links).</summary>
    public void Listed(PluginInfo p, FormKey record, FormKey link)
    {
        if (link.ID is 0 or >= LinkPlaces.FirstModId || Read(p).Source is not { } source || source.Records.GetValueOrDefault(record) is not { } stored) return;
        if (source.Number(link.ModKey.FileName, link.ID) is { } number && HiddenNumbers.Counts(stored.Sig, stored.Fields).Contains(number))
            throw new LinkInDoubt($"Mutagen reads the number {number} of this record as a link to {link}, and it can be a count");
    }
}

/// <summary>Reads the numbers, bytes and texts of one copy of a record as links, by the master list of the plugin that has it.</summary>
sealed class SpecLinks(PluginInfo plugin, FormKey record, SpecPlaces places)
{
    static IFormLinkGetter Link(FormKey k) => new FormLink<IStarfieldMajorRecordGetter>(k);

    static uint Number(object v) => v is uint u ? u : unchecked((uint)(int)v);

    /// <summary>A member's value, or what it means when it holds a link that Mutagen doesn't give as one.</summary>
    public object? Member(object holder, string name, object? v) => v == null ? null
        : HiddenMembers.Parts(holder, name, v, places.Ids(plugin)) is not { } parts ? Value(v)
        : parts is [FormKey one] ? Link(one)
        : parts is [VoiceFile file] ? file
        : new SpecParts(parts);

    /// <summary>The same for a value that is no member, such as an entry of a list.</summary>
    public object? Value(object? v)
    {
        if (v is int or uint) return places.Link(plugin, record, Number(v)) is { } key ? Link(key) : v;
        if (v is IEnumerable<byte> all && all.ToArray() is var bytes)
        {
            if (bytes.Length == 4 && places.Link(plugin, record, BitConverter.ToUInt32(bytes)) is { } it) return Link(it);
            places.Bytes(plugin, record, bytes);
        }
        else if (v is IFormLinkGetter { IsNull: false } l) places.Listed(plugin, record, l.FormKey);
        return v;
    }

    /// <summary>The record that a condition's parameter names although Mutagen gives a number, an alias or a package's data; null when it is one of these.</summary>
    public IFormLinkGetter? Parameter(IConditionDataGetter d, string name, object? v)
    {
        if (v == null) return null;
        if (HiddenMembers.Parts(d, name, v, places.Ids(plugin)) is [FormKey key]) return Link(key);
        uint? n = v is int or uint ? Number(v) : ConditionWalker.Param(v) is { Kind: ConditionWalker.Kind.Alias or ConditionWalker.Kind.PackageData, Index: var index } ? index : null;
        return n >= LinkPlaces.FirstModId && places.Link(plugin, record, n.Value) is { } found ? Link(found) : null;
    }
}

/// <summary>A value with links among other parts (HiddenMembers.Parts): a perk activity's text, a ship arrival's bytes.</summary>
sealed class SpecParts(IReadOnlyList<object> parts)
{
    /// <param name="link">a record as the report shows it</param>
    public string Text(Func<FormKey, string> link) => string.Concat(parts.Select((p, i) => p is FormKey k ? link(k) : i > 0 && Bare ? " " + p : p));

    // the bytes behind a link, with a space between
    bool Bare => parts[0] is FormKey;

    /// <summary>The spec's text says the same: each record, by its EditorID or FormKey, stands where the value has its number.</summary>
    /// <param name="same">whether a piece of the spec's text names a record</param>
    /// <param name="plain">a text as it is compared</param>
    public bool Is(string want, Func<string, FormKey, bool> same, Func<string, string> plain)
    {
        int at = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i] is string text)
            {
                text = plain(text);
                if (string.CompareOrdinal(want, at, text, 0, text.Length) != 0) return false;
                at += text.Length;
                continue;
            }
            var next = i + 1 < parts.Count ? plain((string)parts[i + 1]) : "";
            var end = i + 2 < parts.Count ? want.IndexOf(next, at, StringComparison.Ordinal) : want.Length - next.Length;
            if (end < at || !same(want[at..end].Trim().Trim('"'), (FormKey)parts[i])) return false;
            at = end;
        }
        return at == want.Length;
    }
}

/// <summary>A condition as SpecCheck compares it: the text that find prints, with links for the numbers that are links, and in { }
/// what that text leaves out, so that two conditions with the same text say the same.</summary>
sealed class SpecCondition(IConditionGetter c, SpecLinks links)
{
    /// <summary>Members of a condition's data that find prints, or that hold nothing of the condition.</summary>
    static readonly HashSet<string> Known = ["Function", "FirstParameter", "SecondParameter", "RunOnType", "Reference", "Unknown3", "UseAliases", "UsePackageData",
        "StaticRegistration", "FirstUnusedStringParameter", "SecondUnusedStringParameter", "FirstUnusedIntParameter", "SecondUnusedIntParameter"];

    /// <summary>The spec's text says this condition. A record in it is a FormKey in brackets, with or without the EditorID in
    /// front: find leaves that out where a parameter takes records of every type.</summary>
    public bool Is(string want, Func<FormKey, string?> nameOf) => Keys(want, nameOf) == Text(KeyOnly);

    /// <summary>The spec's text is what find prints of this condition, but it has more to it.</summary>
    public bool IsWithout(string want, Func<FormKey, string?> nameOf) => Keys(want, nameOf) == Short(KeyOnly) && !Is(want, nameOf);

    static string KeyOnly(IFormLinkGetter l) => $"[{Key(l.FormKey)}]";

    /// <summary>A plugin's name keeps the spelling of the file it was read from; the game ignores letter case.</summary>
    static string Key(FormKey k) => k.ToString().ToLowerInvariant();

    static readonly Regex Bracketed = new(@"\[(?<key>[0-9A-Fa-f]{6}:[^\]]+)\]", RegexOptions.CultureInvariant);

    /// <summary>The text with each record as its FormKey alone. An EditorID that isn't the record's stays, so the texts differ.</summary>
    static string Keys(string want, Func<FormKey, string?> nameOf)
    {
        var o = new StringBuilder();
        var end = 0;
        foreach (Match m in Bracketed.Matches(want))
        {
            if (!FormKey.TryFactory(m.Groups["key"].Value, out var key)) continue;
            var before = want[end..m.Index];
            if (nameOf(key) is { Length: > 0 } name && before.EndsWith(name + " ", StringComparison.OrdinalIgnoreCase)) before = before[..^(name.Length + 1)];
            o.Append(before).Append('[').Append(Key(key)).Append(']');
            end = m.Index + m.Length;
        }
        return o.Append(want[end..]).ToString();
    }

    public string Text(Func<IFormLinkGetter, string> link) => Short(link) + (More(link).ToList() is { Count: > 0 } more ? $" {{{string.Join("; ", more)}}}" : "");

    string Short(Func<IFormLinkGetter, string> link)
    {
        var text = FindCommand.ConditionText(c, link);
        var open = text.IndexOf('(');
        foreach (var (name, first) in new[] { ("SecondParameter", false), ("FirstParameter", true) })
        {
            var v = c.Data.GetType().GetProperty(name)?.GetValue(c.Data);
            if (links.Parameter(c.Data, name, v) is not { } record || FindCommand.ParamText(v, link) is not { } shown) continue;
            // the text is Function(first, second) ..., and a parameter that isn't used is left out
            foreach (var before in first ? new[] { "(" } : [", ", "("])
                if (text.IndexOf(before + shown.Text, open, StringComparison.Ordinal) is >= 0 and var at)
                {
                    at += before.Length;
                    text = text[..at] + link(record) + text[(at + shown.Text.Length)..];
                    break;
                }
        }
        return text;
    }

    IEnumerable<string> More(Func<IFormLinkGetter, string> link)
    {
        var d = c.Data;
        if (c.Flags.HasFlag(Condition.Flag.SwapSubjectAndTarget)) yield return "subject and target swapped";
        var on = d.RunOnType;
        if (on == Condition.RunOnType.LinkedReference && d.Unknown3 != 0) yield return "linked by: " + (links.Parameter(d, nameof(d.Unknown3), d.Unknown3) is { } keyword ? link(keyword) : d.Unknown3.ToString(CultureInfo.InvariantCulture));
        else if (on is Condition.RunOnType.QuestAlias or Condition.RunOnType.PackageData or Condition.RunOnType.EventData)
            yield return $"{on} {d.Unknown3.ToString(CultureInfo.InvariantCulture)}";
        // GetEventData's own members, a voice type, an unknown function's parameters
        foreach (var p in FieldCompare.NestedProperties(d.GetType()).Where(p => !Known.Contains(p.Name) || p.Name == "Function" && p.PropertyType != typeof(Condition.Function)))
        {
            var v = p.GetValue(d);
            if (v is null or 0) continue;
            yield return $"{p.Name}: {(links.Parameter(d, p.Name, v) is { } record ? link(record) : FindCommand.ParamText(v, link)?.Text)}";
        }
    }
}
