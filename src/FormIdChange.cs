// `edit --compact light|medium` and `edit --renumber <from>` (0.37.0): new FormIDs for the plugin's own records. Also `edit --clear-medium` (0.41.0),
// and `edit --clear-light` (0.43.0), which write a medium or light plugin's own numbers as a full plugin's. (--change-id is in ChangeId.cs.)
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
    public const string Compact = "--compact", Renumber = "--renumber", SetMedium = "--set-medium", ClearMedium = "--clear-medium";

    /// <summary>The last ID a plugin of a type can hold. The first is always LinkPlaces.FirstModId here.</summary>
    internal static uint Last(Style style) => style switch { Style.Light => 0xFFF, Style.Medium => 0xFFFF, _ => 0xFFFFFF };
    /// <summary>The last one an own record can get: a full plugin's next free ID in the header comes after it, in 24 bits.</summary>
    internal static uint LastNew(Style style) => style == Style.Full ? Last(style) - 1 : Last(style);
    /// <summary>How many records a plugin of a type holds.</summary>
    internal static int Room(Style style) => (int)(Last(style) - LinkPlaces.FirstModId + 1);
    internal static string Range(Style style) => $"{LinkPlaces.FirstModId:X6} to {Last(style):X6}";
    internal static string Many(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
    internal static string Named(Style style) => style.ToString().ToLowerInvariant();

    /// <summary>A change of the plugin's type, as the diff words it.</summary>
    /// <param name="to">the new type</param>
    /// <param name="from">the type a full one comes from</param>
    internal static string TypeChange(Style to, Style from = Style.Medium) => $"type: {(to == Style.Full ? Named(from) : "full")} -> {Named(to)}";

    /// <summary>The option that makes a full plugin a light or a medium one.</summary>
    internal static string SetOption(Style to) => to == Style.Light ? "--set-light" : SetMedium;
    /// <summary>What the report says of that option.</summary>
    internal static EditChange ChangeFromFull(Style to) => new(SetOption(to)[2..], null, TypeChange(to));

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

    /// <summary>The IDs of a plugin's own records, in order.</summary>
    static List<uint> OwnIds(RemasteredPlugin plugin) =>
        plugin.Records.Select(r => plugin.Source.Ids.DecodeAsRead(r.FormId)).Where(d => d.File == plugin.Name).Select(d => d.Local).Distinct().Order().ToList();

    static void RefuseLow(string self, List<uint> own, string fix)
    {
        if (own.Count > 0 && own[0] < LinkPlaces.FirstModId)
            throw new EditRefusedException($"{self} has {Many(own.Count(id => id < LinkPlaces.FirstModId))} of its own records below 000800 (the first is {own[0]:X6}). {LowReason}", fix);
    }
    internal const string LowReason = "A number that small can also be a count or an index, so edit can't be sure to find every link to it.";

    /// <summary>The plugin with the new IDs one of the two options asks for. Throws EditRefusedException when it can't have them.</summary>
    /// <param name="folders">where the masters are, the Data folder last</param>
    /// <param name="masters">the plugin's masters</param>
    public static RemasteredPlugin Plan(string inputPath, List<string> masters, Style? compact, uint? from, Func<string, string?> find, IReadOnlyList<string> folders)
    {
        var self = SafeText.OneLine(Path.GetFileName(inputPath));
        MasterList.RefuseUnreadable(self, masters, find);
        var plugin = new RemasteredPlugin(inputPath, folders, find);
        var option = compact is { } to ? $"{Compact} {Named(to)}" : $"{Renumber} {from:X6}";
        var own = OwnIds(plugin);
        if (own.Count == 0)
            throw new EditRefusedException($"{self} has no records of its own, so {option} has nothing to renumber.", $"Leave out {option}.");
        if (own[^1] > Last(plugin.Style))
            throw new EditRefusedException($"{self} is marked as a {Named(plugin.Style)} plugin, but it has a record {own[^1]:X6} of its own, and that type holds {Range(plugin.Style)}. Two of its records could be read as one.",
                "sf-mod-check can't take the type flag off such a plugin. In the Creation Kit, File > Convert Active File to... makes it a full master; then run the edit on that.");
        RefuseLow(self, own, "sf-mod-check can't renumber a plugin with records below 000800 yet.");

        Dictionary<uint, uint> ids;
        if (compact is { } style)
        {
            var room = Room(style);
            if (own.Count > room)
                throw new EditRefusedException($"{self} has {Many(own.Count)} records of its own, and a {Named(style)} plugin holds {Many(room)} ({Range(style)}).",
                    style == Style.Light && own.Count <= Room(Style.Medium) ? $"Use {Compact} medium, or keep the IDs it has." : "Keep it a full plugin.");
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
            var end = LastNew(plugin.Style);
            if (last > end)
                throw new EditRefusedException($"{self} has {Many(own.Count)} records of its own, so {option} would end at {last:X6}, and new IDs in a {Named(plugin.Style)} plugin can go up to {end:X6}.",
                    own.Count > end - LinkPlaces.FirstModId + 1 ? $"Leave out {option}." : $"Start at {end - (uint)own.Count + 1:X6} or lower.");
            ids = own.Select((id, i) => (Old: id, New: from.Value + (uint)i)).Where(p => p.Old != p.New).ToDictionary(p => p.Old, p => p.New);
            if (ids.Count == 0)
                throw new EditRefusedException($"{self}'s own records have the IDs from {from:X6} on already.", $"Leave out {option}.");
        }
        var mod = ModKey.FromFileName(plugin.Name);
        plugin.SetKeys(ids.ToDictionary(p => new FormKey(mod, p.Key), p => new FormKey(mod, p.Value)));
        plugin.FindLinks(folders, "edit", $"{option} changes FormIDs of {self}", "sf-mod-check can't renumber this plugin yet.");
        RefuseShortForms(plugin, option, own.Count);
        return plugin;
    }

    /// <summary>The option that makes a plugin of this type a full one.</summary>
    internal static string ClearOption(Style from) => from == Style.Light ? HeaderEdit.ClearLight : ClearMedium;

    /// <summary>--clear-medium and --clear-light: the plugin as a full one, with its own numbers in the full form.</summary>
    /// <param name="style">the type it has</param>
    /// <param name="from">the type that the option clears</param>
    public static RemasteredPlugin PlanFull(string inputPath, Style style, List<string> masters, Func<string, string?> find, IReadOnlyList<string> folders, Style from = Style.Medium)
    {
        var self = SafeText.OneLine(Path.GetFileName(inputPath));
        var (option, type) = (ClearOption(from), Named(from));
        if (style != from) throw new EditRefusedException($"{self} is a {Named(style)} plugin, not a {type} one.", $"Leave out {option}.");
        MasterList.RefuseUnreadable(self, masters, find);
        var plugin = new RemasteredPlugin(inputPath, folders, find);
        var own = OwnIds(plugin);
        if (own.Find(id => id > Last(style)) is > 0 and var past)
            throw new EditRefusedException($"{self} has a record {past:X6} of its own, and a {type} plugin holds {Range(style)}. In a full plugin that number means another record than it does now.",
                "Look at the record in the Creation Kit; sf-mod-check can't tell which one is meant.");
        RefuseLow(self, own, $"sf-mod-check can't clear the {type} flag of a plugin with records below 000800 yet.");
        plugin.SetFull();
        plugin.FindLinks(folders, "edit", $"{option} changes how the FormIDs of {self} are written", "sf-mod-check can't renumber this plugin yet.");
        // a voice file number in the medium or light form says only that the file is such a plugin's
        if (plugin.Source.Ids.List(from) is { Count: > 0 } others && plugin.Records.Find(r => plugin.Links[plugin.KeyOf(r)].Links.Any(p => p.Voice && p.Number >> 24 == RemasteredPlugin.First(from, 0) >> 24)) is { Sig: not null } line)
            throw new EditRefusedException($"{plugin.Shown(line)} has a voice file number that says only that the file is a {type} plugin's, and {self} has the {type} master{(others.Count == 1 ? "" : "s")} {string.Join(", ", others.Select(SafeText.OneLine))} too, so it can't be told whose file it is.",
                $"sf-mod-check can't clear the {type} flag of this plugin yet.");
        return plugin;
    }

    /// <summary>What the report says of --clear-medium and --clear-light.</summary>
    public static EditChange ChangeToFull(RemasteredPlugin plugin)
    {
        int records = plugin.Records.Count(r => plugin.Move(r.FormId) != r.FormId);
        var (links, voices) = plugin.Moved();
        return new(ClearOption(plugin.Style)[2..], null, $"{TypeChange(Style.Full, plugin.Style)}; {(records + links == 0 ? "its FormIDs were written as a full plugin's already" : $"{Many(records)} record ID{(records == 1 ? "" : "s")} and {Many(links)} link{(links == 1 ? "" : "s")} are written as a full plugin's now")}{MasterList.Voices(voices)}");
    }

    /// <summary>What --set-medium, --clear-medium and --clear-light change for the plugins that use this one.</summary>
    public static string TypeWarning(string self, Style was, Style now) =>
        $"the game counts full, medium and light masters apart, so in a plugin that has {self} as a master, FormIDs name other records once {self} is a {Named(now)} plugin and not a {Named(was)} one. Make the change before other plugins use it, or save each of them again in the Creation Kit with the new file.";

    /// <summary>A number keeps its form, and a full plugin that was a light or medium one before can have links in that form.</summary>
    /// <param name="count">--renumber and --compact: how many records get IDs in a row</param>
    internal static void RefuseShortForms(RemasteredPlugin plugin, string option, int? count = null)
    {
        foreach (var r in plugin.Records)
            foreach (var number in plugin.Links[plugin.KeyOf(r)].Links.Where(p => !p.Voice).Select(p => p.Number).Prepend(r.FormId))   // a line's voice file number is no FormID
                if (plugin.Source.Ids.Decode(number) is var (file, local, form) && file == plugin.Name && plugin.NewKeys.TryGetValue(plugin.KeyOf(number), out var to) && plugin.Own(to) && to.ID > Last(form))
                    throw new EditRefusedException($"{option} changes FormIDs of {SafeText.OneLine(plugin.Name)}, and {plugin.Shown(r)} {(number == r.FormId ? "is stored" : $"links to {local:X6}")} as {number:X8}, the {Named(form)} form, which can't hold the new ID {to.ID:X6}.",
                        count == null ? $"Give an ID up to {Last(form):X6}." : count <= Room(form) ? $"Start at {Last(form) - (uint)count + 1:X6} or lower." : "Keep the IDs it has.");
    }

    /// <summary>The records with a new ID, in the order of their old ones.</summary>
    static IEnumerable<(RawRecord Rec, FormKey Old, FormKey New)> Moved(RemasteredPlugin plugin) =>
        plugin.Records.Select(r => (Rec: r, Old: plugin.KeyOf(r))).Select(r => (r.Rec, r.Old, New: plugin.NewKey(r.Old))).Where(r => r.Old != r.New).OrderBy(r => r.Old.ID);

    /// <summary>What the report says: the edit as a whole, then each record with its old and new ID.</summary>
    /// <param name="option">the option that gives the IDs</param>
    /// <param name="setType">whether the same run sets the light or the medium flag</param>
    public static List<EditChange> Changes(RemasteredPlugin plugin, string option, Style? compact, bool setType)
    {
        var edit = option[2..];
        var moved = Moved(plugin).ToList();
        int links = plugin.Moved().Links;
        var flag = compact == null || setType ? ""
            : plugin.Style == Style.Medium ? $"; the plugin is still a medium one (--set-light and --set-medium take only a full plugin; {ClearMedium} makes it one)"
            : compact == Style.Light ? "; the plugin is still a full one (--set-light makes it light)" : $"; the plugin is still a full one ({SetMedium} makes it medium)";
        var range = option == ChangeId.Option ? "" : $", {moved.Min(m => m.New.ID):X6} to {moved.Max(m => m.New.ID):X6}";
        var all = new EditChange(edit, null, $"{Many(moved.Count)} of the plugin's own records {(moved.Count == 1 ? "has a new ID" : "have new IDs")}{range}; {Many(links)} link{(links == 1 ? "" : "s")} renumbered{flag}");
        return [all, .. moved.Select(m =>
        {
            var name = plugin.EditorId(m.Rec);
            return new EditChange(edit, m.Old.ToString(), $"{m.Rec.Sig} {(name == null ? "" : name + " ")}{Ids(m.Old, m.New)}") { Moved = (m.Rec.Sig, name, m.New.ToString()) };
        })];
    }

    /// <summary>A record's old and new ID, with the files when it goes to another one's range.</summary>
    internal static string Ids(FormKey old, FormKey now) => old.ModKey == now.ModKey ? $"{old.ID:X6} -> {now.ID:X6}" : $"{old} -> {now}";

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
                warnings.Add($"{Many(some.Count)} renumbered record{(some.Count == 1 ? " is an" : "s are")} {what}{(some.Count == 1 ? "" : "s")}, and the game finds an {what}'s {folders}, by its ID: if the mod has such files, rename {some[0].Old.ID:x8} to {some[0].New.ID:x8}{(some.Count == 1 ? "" : " and so on")} in their names{(some.Find(m => m.Old.ModKey != m.New.ModKey) is { Rec.Sig: not null } other ? $", and move them to the folder of {SafeText.OneLine(other.New.ModKey.FileName)}" : "")}.");
        if (moved.Where(m => m.New.ModKey != m.Old.ModKey && !plugin.Own(m.New)).ToList() is { Count: > 0 } into)
            warnings.Add($"{(into.Count == 1 ? "a record has" : $"{Many(into.Count)} records have")} an ID in the range of {string.Join(", ", into.Select(m => SafeText.OneLine(m.New.ModKey.FileName)).Distinct())} now. Only the plugin's masters were searched for "
                + $"{(into.Count == 1 ? "that ID" : "those IDs")}: another plugin that gives a record of its own the same one clashes with this one, and the last to load wins.");
        return warnings;
    }

    /// <summary>A gap or check message of the input as the new file has it: with the new IDs in its FormKeys.</summary>
    public static Func<string, string> InMessages(RemasteredPlugin plugin)
    {
        var keys = new Regex($@"\b[0-9A-Fa-f]{{6}}:({string.Join("|", plugin.NewKeys.Keys.Select(k => k.ModKey).Distinct().Select(k => Regex.Escape(k.FileName)))})", RegexOptions.IgnoreCase);
        return message => keys.Replace(message, m => FormKey.TryFactory(m.Value, out var key) && plugin.NewKeys.TryGetValue(key, out var now) ? now.ToString() : m.Value);
    }
}
