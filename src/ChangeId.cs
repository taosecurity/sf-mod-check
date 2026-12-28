// `edit --change-id <record>=<new ID>` (0.41.0): a new FormID for one record. The ID is one of the plugin's own, or one in the range of a master that
// no master uses, which makes the record one that this plugin puts into that master's range; such a record can also come back. Every link in
// the plugin follows, as with --renumber. A master is only read.
using System.Globalization;
using System.Text.RegularExpressions;
using BuildKit;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

/// <summary>One --change-id: the record as named, the new local ID, and the file whose range it is in (null: the plugin's own).</summary>
public sealed partial record ChangeId(string Record, uint Id, string? File)
{
    public const string Option = "--change-id";

    [GeneratedRegex(@"^(?:0[xX])?([0-9A-Fa-f]{1,6})(?::(.+))?\z")] private static partial Regex Value();

    /// <summary>Splits "record=ID" or "record=ID:File.esm". Null, with why, when it isn't one.</summary>
    public static ChangeId? Parse(string text, out string why)
    {
        why = $"{Option} takes <record>=<new ID>, for example {Option} MyMod_Sword=000900, or {Option} MyMod_Sword=0ABCDE:OtherMaster.esm for an ID in a master's range, not \"{SafeText.OneLine(text)}\".";
        var at = text.LastIndexOf('=');
        if (at < 1 || text[..at].Trim() is not { Length: > 0 } record || Value().Match(text[(at + 1)..].Trim()) is not { Success: true } m) return null;
        var id = uint.Parse(m.Groups[1].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        if (m.Groups[2].Success && !GameData.IsPlainPluginName(m.Groups[2].Value)) return null;
        if (id < LinkPlaces.FirstModId) { why = $"{Option} \"{SafeText.OneLine(text)}\" gives an ID below 000800, which the game keeps for itself. Give one from 000800 on."; return null; }
        why = "";
        return new(record, id, m.Groups[2].Success ? m.Groups[2].Value : null);
    }

    public override string ToString() => $"{Record}={Id:X6}{(File == null ? "" : ":" + File)}";

    /// <summary>The plugin with the new IDs. Throws EditRefusedException when a record can't have the one it is to get.</summary>
    /// <param name="masters">the plugin's masters</param>
    /// <param name="folders">where the masters are, the Data folder last</param>
    internal static RemasteredPlugin Plan(string inputPath, byte[] input, List<string> masters, List<RawRecord> records, IdMap ids, IReadOnlyList<ChangeId> changes, Func<string, string?> find, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var self = SafeText.OneLine(ids.Self);
        MasterList.RefuseUnreadable(self, masters, find);
        var plugin = new RemasteredPlugin(inputPath, folders, find) { KeepsHeaderCounts = true };
        var keys = new Dictionary<FormKey, FormKey>();
        foreach (var c in changes)
        {
            var key = plugin.KeyOf(PluginEdit.TheOne(input, records, ids, c.Record, Option));
            var file = c.File == null || c.File.Equals(ids.Self, StringComparison.OrdinalIgnoreCase) ? plugin.Name : plugin.Masters.Find(m => m.Equals(c.File, StringComparison.OrdinalIgnoreCase))
                ?? throw new EditRefusedException($"{SafeText.OneLine(c.File)} isn't a master of {self}, so a record of {self} can't have an ID in its range.", $"Name a master of {self}, or run edit with {MasterList.Add} {SafeText.OneLine(c.File)} first.");
            var style = file == plugin.Name ? plugin.Style : PluginEdit.StyleOf(ids, file);
            uint last = file == plugin.Name ? FormIdChange.LastNew(style) : FormIdChange.Last(style);
            var to = new FormKey(ModKey.FromFileName(file), c.Id);
            if (c.Id > last) throw new EditRefusedException($"{SafeText.OneLine(file)} is a {FormIdChange.Named(style)} plugin, and its records have IDs from 000800 to {last:X6}, so {c.Id:X6} can't be one.", $"Give an ID up to {last:X6}.");
            if (key.ID < LinkPlaces.FirstModId)
                throw new EditRefusedException($"{Shown(key)} has an ID below 000800. {FormIdChange.LowReason}", $"Leave out that {Option}.");
            if (key == to) throw new EditRefusedException($"{SafeText.OneLine(c.Record)} has the ID {Shown(to)} already.", $"Leave out that {Option}.");
            if (plugin.Find(to) is { } there) throw new EditRefusedException($"{self} holds a record {Shown(to)} already ({plugin.Shown(there)}).", "Give an ID that no record has.");
            if (!keys.TryAdd(key, to)) throw new EditRefusedException($"{Shown(key)} is named by {Option} twice.", $"Give one {Option} for it.");
            if (keys.Values.Count(k => k == to) > 1) throw new EditRefusedException($"{Option} gives {Shown(to)} to two records.", "Give each record an ID of its own.");
        }
        if (InMasters(plugin, [.. keys.Keys, .. keys.Values], find, masterStyle).FirstOrDefault() is (string master, var taken, var type))
            throw !keys.ContainsKey(taken) ? new EditRefusedException($"{master} holds a record {Shown(taken)} already.", "Give an ID that no record has; `sf-mod-check find <ID>` shows whether one does.")
                : plugin.Find(taken)!.Value.Sig is var mine && mine != type ? new EditRefusedException($"{Shown(taken)} is a {mine} in {self} and a {type} in {master}, so it can't be told which of the two a link means.",
                    $"Leave out that {Option}. `sf-mod-check edit <plugin> --out <new file> {RecordRemoval.Option} <record>` takes the record out.")
                : new EditRefusedException($"{Shown(taken)} is a record of {master}, and {self} only changes it: an override has the number of the record it changes.", $"Name a new record of {self}. To make a new record from this one, use `sf-mod-check copy --as-new`.");
        plugin.SetKeys(keys);
        plugin.FindLinks(folders, "edit", $"{Option} changes {(keys.Count == 1 ? "a FormID" : "FormIDs")} of {self}", "sf-mod-check can't renumber this record's links yet.");
        FormIdChange.RefuseShortForms(plugin, Option);
        return plugin;
    }

    static string Shown(FormKey key) => SafeText.OneLine(key.ToString());

    /// <summary>Those of these keys, all in some master's range, that a master holds, each with the master's name and the record's type there. A master can hold one in another master's range.</summary>
    static IEnumerable<(string Master, FormKey Key, string Type)> InMasters(RemasteredPlugin plugin, IEnumerable<FormKey> keys, Func<string, string?> find, Func<string, Style?> masterStyle)
    {
        var asked = keys.Where(k => !plugin.Own(k)).ToHashSet();
        var ids = asked.Select(k => k.ID).ToHashSet();
        var found = new List<(string, FormKey, string)>();
        if (asked.Count == 0) return found;
        foreach (var path in PluginEdit.AllMasters(plugin.Masters, find))
            PluginEdit.WalkMaster(Path.GetFileName(path), path, masterStyle, (its, _, r) =>
            {
                if (ids.Contains(PluginEdit.DecodeFor(its, r.FormId).Local) && PluginEdit.KeyFor(its, r.FormId) is var key && asked.Contains(key)) found.Add((SafeText.OneLine(Path.GetFileName(path)), key, r.Sig));
            });
        return found;
    }
}
