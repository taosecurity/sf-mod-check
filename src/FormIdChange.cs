// `edit --compact light|medium` and `edit --renumber <from>` (0.37.0): new FormIDs for the plugin's own records.
//   --compact   only the records outside the range of a light (000800 to 000FFF) or medium (000800 to 00FFFF) plugin get a new
//               ID, the lowest free ones in it. The flag itself is --set-light's job, in the same run or later.
//   --renumber  every own record gets one, from the given ID on, in the order of the IDs they have.
// Overrides keep their numbers. Everything that names a renumbered record follows through RemasteredPlugin, and an interior cell also
// moves to the block its new ID asks for. Other plugins, saves, scripts and some file names aren't changed, which the warnings say.
// Design: NOTES.md, "0.37.0", "Step 14".
using System.Globalization;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

static class FormIdChange
{
    public const string Compact = "--compact", Renumber = "--renumber";

    /// <summary>The last ID a plugin of a type can hold. The first is always LinkPlaces.FirstModId here.</summary>
    static uint Last(Style style) => style switch { Style.Light => 0xFFF, Style.Medium => 0xFFFF, _ => 0xFFFFFF };
    static string Range(Style style) => $"{LinkPlaces.FirstModId:X6} to {Last(style):X6}";
    internal static string Many(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
    static string Named(Style style) => style.ToString().ToLowerInvariant();

    /// <summary>The value of --renumber, or null and what is wrong with it.</summary>
    public static uint? ParseFrom(string value, out string error)
    {
        var v = value.Trim();
        if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) v = v[2..];
        error = $"{Renumber} takes the first new ID in hex, from 000800 to FFFFFF, not \"{SafeText.OneLine(value)}\", for example: {Renumber} 001000.";
        if (v.Length > 6 || !uint.TryParse(v, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var from) || from < LinkPlaces.FirstModId) return null;
        error = "";
        return from;
    }

    /// <summary>The plugin with the new IDs one of the two options asks for. Throws EditRefusedException when it can't have them.</summary>
    /// <param name="folders">where the masters are, the Data folder last</param>
    public static RemasteredPlugin Plan(string inputPath, Style? compact, uint? from, Func<string, string?> find, IReadOnlyList<string> folders)
    {
        var self = SafeText.OneLine(Path.GetFileName(inputPath));
        MasterList.RefuseUnreadable(self, PluginEdit.Layout(File.ReadAllBytes(inputPath)).Masters, find);
        var plugin = new RemasteredPlugin(inputPath, folders, find);
        var option = compact is { } to ? $"{Compact} {Named(to)}" : $"{Renumber} {from:X6}";
        var own = plugin.Records.Select(r => plugin.Source.Ids.DecodeAsRead(r.FormId)).Where(d => d.File == plugin.Name).Select(d => d.Local).Distinct().Order().ToList();
        if (own.Count == 0)
            throw new EditRefusedException($"{self} has no records of its own, so {option} has nothing to renumber.", $"Leave out {option}.");
        if (own[^1] > Last(plugin.Style))
            throw new EditRefusedException($"{self} is marked as a {Named(plugin.Style)} plugin, but it has a record {own[^1]:X6} of its own, and that type holds {Range(plugin.Style)}. Two of its records could be read as one.",
                "sf-mod-check can't take the type flag off yet. In the Creation Kit, File > Convert Active File to... makes it a full master; then run the edit on that.");
        if (own[0] < LinkPlaces.FirstModId)
            throw new EditRefusedException($"{self} has {Many(own.Count(id => id < LinkPlaces.FirstModId))} of its own records below 000800 (the first is {own[0]:X6}). A number that small can also be a count or an index, so edit can't be sure to find every link to it.",
                "sf-mod-check can't renumber a plugin with records below 000800 yet.");

        Dictionary<uint, uint> ids;
        if (compact is { } style)
        {
            var room = (int)(Last(style) - LinkPlaces.FirstModId + 1);
            if (own.Count > room)
                throw new EditRefusedException($"{self} has {Many(own.Count)} records of its own, and a {Named(style)} plugin holds {Many(room)} ({Range(style)}).",
                    style == Style.Light && own.Count <= Last(Style.Medium) - LinkPlaces.FirstModId + 1 ? $"Use {Compact} medium, or keep the IDs it has." : "Keep it a full plugin.");
            var outside = own.Where(id => id > Last(style)).ToList();
            if (outside.Count == 0)
                throw new EditRefusedException($"{self}'s own records are all in {Range(style)} already.", $"Leave out {option}{(style == Style.Light && plugin.Style == Style.Full ? "; --set-light can set the light flag" : "")}.");
            var taken = own.ToHashSet();
            var free = Enumerable.Range((int)LinkPlaces.FirstModId, room).Select(id => (uint)id).Where(id => !taken.Contains(id));
            ids = outside.Zip(free).ToDictionary(p => p.First, p => p.Second);
        }
        else
        {
            var last = from!.Value + (uint)own.Count - 1;
            var end = plugin.Style == Style.Full ? Last(Style.Full) - 1 : Last(plugin.Style);   // the header's next free ID comes after it, in 24 bits
            if (last > end)
                throw new EditRefusedException($"{self} has {Many(own.Count)} records of its own, so {option} would end at {last:X6}, and new IDs in a {Named(plugin.Style)} plugin can go up to {end:X6}.",
                    own.Count > end - LinkPlaces.FirstModId + 1 ? $"Leave out {option}." : $"Start at {end - (uint)own.Count + 1:X6} or lower.");
            ids = own.Select((id, i) => (Old: id, New: from.Value + (uint)i)).Where(p => p.Old != p.New).ToDictionary(p => p.Old, p => p.New);
            if (ids.Count == 0)
                throw new EditRefusedException($"{self}'s own records have the IDs from {from:X6} on already.", $"Leave out {option}.");
        }
        plugin.SetIds(ids);
        plugin.FindLinks(folders, "edit", $"{option} changes FormIDs of {self}", "sf-mod-check can't renumber this plugin yet.");
        RefuseShortForms(plugin, option, own.Count);
        return plugin;
    }

    /// <summary>A number keeps its form, and a full plugin that was a light or medium one before can have links in that form.</summary>
    static void RefuseShortForms(RemasteredPlugin plugin, string option, int count)
    {
        foreach (var r in plugin.Records)
            foreach (var number in plugin.Links[plugin.KeyOf(r)].Links.Select(p => p.Number).Prepend(r.FormId))
                if (plugin.Source.Ids.Decode(number) is var (file, local, form) && file == plugin.Name && plugin.NewIds.TryGetValue(local, out var id) && id > Last(form))
                    throw new EditRefusedException($"{option} changes FormIDs of {SafeText.OneLine(plugin.Name)}, and {plugin.Shown(r)} {(number == r.FormId ? "is stored" : $"links to {local:X6}")} as {number:X8}, the {Named(form)} form, which can't hold the new ID {id:X6}.",
                        count <= Last(form) - LinkPlaces.FirstModId + 1 ? $"Start at {Last(form) - (uint)count + 1:X6} or lower." : "Keep the IDs it has.");
    }

    /// <summary>The records with a new ID, in the order of their old ones.</summary>
    static IEnumerable<(RawRecord Rec, FormKey Old, FormKey New)> Moved(RemasteredPlugin plugin) =>
        plugin.Records.Select(r => (Rec: r, Old: plugin.KeyOf(r))).Select(r => (r.Rec, r.Old, New: plugin.NewKey(r.Old))).Where(r => r.Old != r.New).OrderBy(r => r.Old.ID);

    /// <summary>What the report says: the edit as a whole, then each record with its old and new ID.</summary>
    /// <param name="setLight">whether the same run sets the light flag</param>
    public static List<EditChange> Changes(RemasteredPlugin plugin, Style? compact, bool setLight)
    {
        var edit = (compact != null ? Compact : Renumber)[2..];
        var moved = Moved(plugin).ToList();
        int links = plugin.Moved().Links;
        var flag = compact == null || setLight ? ""
            : plugin.Style == Style.Medium ? "; the plugin is still a medium one (--set-light takes only a full plugin)"
            : compact == Style.Light ? "; the plugin is still a full one (--set-light makes it light)" : "; the plugin is still a full one (sf-mod-check can't set the medium flag yet; in the Creation Kit, File > Convert Active File to... makes a medium master)";
        var all = new EditChange(edit, null, $"{Many(moved.Count)} of the plugin's own records {(moved.Count == 1 ? "has a new ID" : "have new IDs")}, {moved.Min(m => m.New.ID):X6} to {moved.Max(m => m.New.ID):X6}; {Many(links)} link{(links == 1 ? "" : "s")} renumbered{flag}");
        return [all, .. moved.Select(m =>
        {
            var name = plugin.EditorId(m.Rec);
            return new EditChange(edit, m.Old.ToString(), $"{m.Rec.Sig} {(name == null ? "" : name + " ")}{m.Old.ID:X6} -> {m.New.ID:X6}") { Moved = (m.Rec.Sig, name, m.New.ToString()) };
        })];
    }

    /// <summary>The files the game finds by a record's ID (read from the archives of 16 plugins with icons, and from face files; NOTES "0.37.0", "Step 14"). A line's
    /// voice files have the number stored in the line, so they stay right.</summary>
    static readonly (string[] Types, string What, string Folders)[] FilesById =
    [
        (["NPC_"], "NPC", @"baked face files, in Meshes\Actors\Character\FaceGenData\FaceGeom\<plugin> and Textures\Actors\Character\FaceCustomization\<plugin>"),
        (["ALCH", "ARMO", "BOOK", "KEYM", "MISC", "WEAP"], "item", @"inventory icon, in Textures\Interface\InventoryIcons\<plugin>"),
    ];

    /// <summary>What uses the old IDs and isn't changed.</summary>
    public static List<string> Warnings(RemasteredPlugin plugin)
    {
        var moved = Moved(plugin).ToList();
        var warnings = new List<string>
        {
            $"a save, another plugin or a script (Game.GetFormFromFile) that uses {(moved.Count == 1 ? "the renumbered record by its old ID loses it" : $"one of the {Many(moved.Count)} renumbered records by its old ID loses it")} or finds another record there. "
            + "`sf-mod-check find <record> --refs` shows which plugins of your load order link to a record; run it before you replace the old plugin.",
        };
        foreach (var (types, what, folders) in FilesById)
            if (moved.Where(m => types.Contains(m.Rec.Sig)).ToList() is { Count: > 0 } some)
                warnings.Add($"{Many(some.Count)} renumbered record{(some.Count == 1 ? " is an" : "s are")} {what}{(some.Count == 1 ? "" : "s")}, and the game finds an {what}'s {folders}, by its ID: if the mod has such files, rename {some[0].Old.ID:x8} to {some[0].New.ID:x8}{(some.Count == 1 ? "" : " and so on")} in their names.");
        return warnings;
    }

    /// <summary>A gap or check message of the input as the new file has it: with the new IDs in its FormKeys.</summary>
    public static Func<string, string> InMessages(RemasteredPlugin plugin) => message =>
        Regex.Replace(message, $@"\b[0-9A-Fa-f]{{6}}(?=:{Regex.Escape(plugin.Name)})", m =>
            plugin.NewIds.TryGetValue(Convert.ToUInt32(m.Value, 16), out var id) ? id.ToString("X6") : m.Value, RegexOptions.IgnoreCase);
}
