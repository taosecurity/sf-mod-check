// Moved from an older private tool (Impact.cs) into sfmodcheck on 2026-11-16.
// Plain-English impact statements: what a lost change means in game, with the exact differences spelled out.
using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Strings;

namespace SfModCheck.Conflict;


// Minor: only list order or undocumented "Unknown" fields differ, which probably has no effect in game.
public record Difference(string Text, bool Minor);

// The parts of an impact statement: what the record is, where it started, what each plugin does, and the result.
public record ImpactText(string What, string Original, string LoserDid, string WinnerDid, string Result);

// One structural difference between two values; rendered as "in game" text or as "what a plugin changed" text.
record RawDiff(string Path, string Kind, string From, string To, bool Minor);

public static class Impact
{
    /// <summary>"a CELL", "an ARMO", "an OTFT", "an NPC_", "an FLST": a record signature with its article (0.5.3: check
    /// said "a ACHR"; conflict already picked a/an). Most signatures are read as words ("a CELL", "a MISC"), so their
    /// first letter decides; the ones in ReadAsLetters are spelled out, so "an" goes with them (0.5.4).</summary>
    public static string WithArticle(string sig) =>
        ("AEIOU".Contains(char.ToUpperInvariant(sig.FirstOrDefault())) || ReadAsLetters.Contains(sig) ? "an " : "a ") + sig;

    // Starfield signatures that modders spell out letter by letter rather than say as a word (0.5.4, review of 0.5.3).
    // Only those starting with a letter whose name begins with a vowel sound matter (F "eff", H "aitch", L "ell",
    // M "em", N "en", R "ar", S "ess", X "ex"): they take "an" although their first letter is a consonant. Spelled-out
    // signatures starting with other consonants (KYWD, GMST, CSTY, DFOB ...) take "a" either way, and A, E, I, O take
    // "an" either way, so they aren't listed. No Starfield signature starts with U. Signatures said as words stay with
    // the first-letter rule: a MISC, a NAVM, a SCEN, a FURN, a HAZD, a LIGH, a LCTN ("location"), a MRPH ("morph").
    // Both lists together cover every Starfield signature starting with F, H, L, M, N, R, S or X (a test checks it
    // against Mutagen's record types, so a new one fails the test until it is sorted). Said as words:
    public static readonly IReadOnlySet<string> SaidAsWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "FACT", "FLOR", "FOGV", "FORC", "FURN",
        "HAZD",
        "LAYR", "LCTN", "LENS", "LIGH",
        "MATT", "MESG", "MISC", "MOVT", "MRPH", "MUSC", "MUST",
        "NAVI", "NAVM", "NOTE",
        "RACE", "REFR", "REGN", "REVB",
        "SCEN", "SCOL", "SECH", "SOUN", "SPCH", "SPEL", "STAG", "STAT", "STMP", "SUNP",
    };

    // Spelled out:

    public static readonly IReadOnlySet<string> ReadAsLetters = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "FFKW", "FLST", "FSTP", "FSTS", "FXPD",          // form folder keyword list, form list, footsteps, effect presets
        "HDPT",                                          // head part
        "LCRT", "LGDI", "LGTM", "LMSW", "LSCR", "LTEX",  // location ref type, ..., lighting template, layered swap, load screen, land texture
        "LVLB", "LVLI", "LVLN", "LVLP", "LVSC",          // leveled lists
        "MAAM", "MGEF", "MSTT", "MSWP", "MTPT",          // ..., magic effect, moveable static, material swap
        "NOCM", "NPC_",
        "RFGP", "RSGD", "RSPJ",                          // reference group, research
        "SCCO", "SDLT", "SFBK", "SFPC", "SFPT", "SFTR",  // ..., surface blocks, pattern configs, patterns, trees
        "SMBN", "SMEN", "SMQN", "SNDR", "SPGD", "STBH", "STDT", "STND",   // story manager nodes, sound descriptor, ...
    };

    /// <summary>An exception as one short line, "IOException: first line of its message" (0.5.3: one helper for every
    /// read-problem note in conflict).</summary>
    public static string Summary(Exception e) => $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}";

    // What a field means to a player, by field name. Anything not listed falls back to its split-up name.
    static readonly Dictionary<string, string> FieldMeaning = new()
    {
        ["Name"] = "the name shown in game",
        ["EditorID"] = "its editor ID (an internal name with no effect in game)",
        ["MapMarker"] = "its map marker (the name and icon shown on the map)",
        ["VirtualMachineAdapter"] = "the scripts attached to it",
        ["Conditions"] = "the conditions that control when it applies",
        ["DialogConditions"] = "the conditions that control when its dialogue can play",
        ["Aliases"] = "the quest aliases (the actors, objects and places the quest tracks)",
        ["Stages"] = "the quest stages",
        ["Objectives"] = "the quest objectives shown in the mission log",
        ["Keywords"] = "its keywords (tags other game systems check)",
        ["Items"] = "its contents",
        ["Value"] = "its value in credits",
        ["Weight"] = "its weight",
        ["Model"] = "its 3D model",
        ["Effects"] = "its effects",
        ["Components"] = "its component data (for worlds: surface, biome and content settings)",
        ["Location"] = "the location it belongs to",
        ["LocationReference"] = "the location it belongs to",
        ["Data"] = "its main settings",
        ["MajorRecordFlagsRaw"] = "its record flags (persistence, disabled state and similar)",
        ["Base"] = "what object this is (its base object)",
        ["Position"] = "its position",
        ["Rotation"] = "its rotation",
        ["Placement"] = "its position and rotation",
        ["EnableParent"] = "what enables or disables it",
        ["ActorReactions"] = "which companions react and how strongly",
        ["RequiredFaction"] = "the faction required for the reaction",
        ["Factions"] = "its faction memberships",
        ["Outfit"] = "its outfit",
        ["Perks"] = "its perks",
        ["Spells"] = "its spells and abilities",
        ["Packages"] = "its AI packages (daily behaviour)",
        ["QuestType"] = "the quest category",
        ["LightingTemplate"] = "its lighting template",
        ["NumTraversalFluffBytes"] = "its pathing data",
        ["AddedSpecialReferences"] = "the special references added to this location (key objects such as bosses, map markers, doors or quest targets that the location tracks by role)",
        ["MasterSpecialReferences"] = "the special references this location inherits from the master files",
        ["AddedPersistLocationReferences"] = "the persistent references added to this location",
        ["MasterPersistLocationReferences"] = "the persistent references this location inherits",
        ["AddedUniqueNpcs"] = "the unique NPCs added to this location",
        ["MasterUniqueNpcs"] = "the unique NPCs this location inherits",
        ["LocationCellUniqueReferences"] = "the unique NPCs placed in this location's cells",
        ["Flags"] = "its flags",
    };

    // What a record type is, for the "What this is" line.
    static readonly Dictionary<string, string> TypeMeaning = new()
    {
        ["Location"] = "a named place (a city, outpost, ship or planet area) that quests, encounters and the map use",
        ["PlacedObject"] = "one specific object placed in the world",
        ["PlacedNpc"] = "one specific NPC placed in the world",
        ["Quest"] = "a quest or background quest that runs game logic",
        ["Worldspace"] = "a world: a planet surface or other large exterior",
        ["Cell"] = "an interior, or one piece of a world",
        ["AffinityEvent"] = "an event that companions react to",
        ["DialogResponses"] = "a line of dialogue",
        ["DialogTopic"] = "a dialogue topic",
        ["Scene"] = "a scripted scene",
        ["Npc"] = "an NPC or creature template",
        ["FormList"] = "a list of records that scripts and conditions check",
        ["GameSettingFloat"] = "an engine setting", ["GameSettingInt"] = "an engine setting", ["GameSettingUInt"] = "an engine setting",
    };

    // Short nouns for summary lines ("the game uses X's scripts instead of Y's").
    static readonly Dictionary<string, string> FieldNoun = new()
    {
        ["Name"] = "name", ["MapMarker"] = "map marker", ["VirtualMachineAdapter"] = "scripts", ["Conditions"] = "conditions",
        ["DialogConditions"] = "dialogue conditions", ["Aliases"] = "quest aliases", ["Stages"] = "quest stages",
        ["Objectives"] = "objectives", ["Components"] = "component data", ["MajorRecordFlagsRaw"] = "record flags",
        ["Data"] = "main settings", ["Base"] = "base object", ["ActorReactions"] = "companion reactions",
    };

    static readonly Dictionary<string, string> TypeNames = new()
    {
        ["PlacedObject"] = "placed object", ["PlacedNpc"] = "placed NPC", ["Npc"] = "NPC", ["Cell"] = "cell",
        ["Worldspace"] = "world", ["Quest"] = "quest", ["AffinityEvent"] = "companion reaction event",
        ["DialogResponses"] = "dialogue line", ["DialogTopic"] = "dialogue topic", ["Scene"] = "scene",
        ["GameSettingFloat"] = "game setting", ["GameSettingInt"] = "game setting", ["GameSettingUInt"] = "game setting",
        ["GameSettingBool"] = "game setting", ["GameSettingString"] = "game setting", ["FormList"] = "form list",
        ["LeveledItem"] = "leveled list", ["LeveledNpc"] = "leveled NPC list", ["Weapon"] = "weapon", ["Armor"] = "armor piece",
        ["Location"] = "location", ["Container"] = "container", ["Perk"] = "perk", ["Spell"] = "spell", ["MagicEffect"] = "magic effect",
        ["ObjectModification"] = "mod (item modification)", ["Terminal"] = "terminal", ["Book"] = "book", ["Faction"] = "faction",
        ["StoryManagerBranchNode"] = "Story Manager branch node", ["StoryManagerQuestNode"] = "Story Manager quest node",
        ["StoryManagerEventNode"] = "Story Manager event node", ["PlanetContentManagerTree"] = "Planet Content Manager tree",
        ["PlanetContentManagerBranchNode"] = "Planet Content Manager branch node",
        ["PlanetContentManagerContentNode"] = "Planet Content Manager content node",
    };

    static string D(string plugin) => LoadOrderSetup.Display(plugin);

    public static string Noun(string field) => FieldNoun.TryGetValue(field, out var n) ? n : Words(field);

    public static string Meaning(string field) => FieldMeaning.TryGetValue(field, out var m) ? m : "its " + Words(field);

    public static string TypeName(string recordType, int count = 1)
    {
        var n = TypeNames.TryGetValue(recordType, out var t) ? t : Words(recordType);
        if (count == 1) return n;
        if (t is null) return n + " records";   // not in the table: no guessing at English plurals (0.5.0)
        var cut = n.IndexOf(" (", StringComparison.Ordinal);   // "mod (item modification)" -> "mods (item modification)"
        return cut < 0 ? n + "s" : n[..cut] + "s" + n[cut..];   // the table holds regular singular nouns only
    }

    static string Words(string camel) => Regex.Replace(camel, "(?<=[a-z0-9])(?=[A-Z])", " ").ToLowerInvariant();

    // The four-part impact for a single lost field.
    public static ImpactText ForField(LostChange l, LostField f)
    {
        var node = TreeNodes.FromType(l.RecordType);
        var what = node != null ? TreeNodes.Describe(node) : TypeMeaning.TryGetValue(l.RecordType, out var tm) ? tm : TypeName(l.RecordType);
        var id = l.RecordName is { Length: > 0 } rn ? $"\"{rn}\" ({l.EditorID ?? l.FormKey.ToString()})" : (l.EditorID ?? l.FormKey.ToString());
        var whatLine = $"{Cap(TypeName(l.RecordType))} {id}: {what}. The conflict is in {Meaning(f.Name)}.";
        // 0.10.0: Story Manager and Planet Content Manager nodes say the conflict-free alternative
        if (node != null) whatLine += " " + TreeNodes.Alternative;
        if (l.EditorID is { } ed && Regex.IsMatch(ed, "(Debug|Test|Dev)(?![a-z])"))
            whatLine += " Its editor ID marks it as a developer test record, so it probably never matters in normal play.";
        var orig = f.Original.Length > 450 ? f.Original[..450] + "…" : f.Original;
        var original = $"In {(l.Origin.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase) ? "the base game (Starfield.esm)" : D(l.Origin))}: {orig}.";
        string Did(string plugin, List<Difference> changes) => changes.Count == 0
            ? $"{D(plugin)} keeps the base game value."
            : $"{D(plugin)}: " + string.Join("; ", changes.Select(c => c.Text)) + ".";
        var loserDid = Did(l.Loser, f.LoserChanges);
        var winnerDid = Did(l.Winner, f.WinnerChanges);

        string result;
        if (IsMinor(f))
            result = f.LoserChanges.Count > 0 && f.LoserChanges.All(d => d.Minor)
                ? $"{D(l.Winner)} wins, so the change from {D(l.Loser)} does not happen, but that change only reorders a list, changes letter case or touches undocumented fields. This probably has no visible effect. No action needed."
                : $"{D(l.Winner)} wins, but its version differs from {D(l.Loser)} only in list order, letter case or undocumented fields, so this probably has no visible effect. No action needed.";
        else
        {
            var lost = f.Differences.Count == 0 ? "" : " Compared with what " + D(l.Loser) + " wanted: " + string.Join("; ", f.Differences.Select(d => d.Text)) + ".";
            result = LoadOrderSetup.IsBlueprint(l.Winner) && IsNavi(l.RecordType)
                ? NaviBlueprintNote(l.Winner)
                : LostToBlueprint(l)
                ? $"{D(l.Winner)} loads after every mod, so its version is used and the change from {D(l.Loser)} does not happen.{lost} No load order or patch brings this change back."
                : f.WinnerChangedToo
                ?$"{D(l.Winner)} loads later, so its version is used and the change from {D(l.Loser)} does not happen.{lost} Keep it as is if you prefer the {D(l.Winner)} version; otherwise a patch has to combine the two."
                : $"{D(l.Winner)} loads later but did not mean to change this; it carries the older value, so the change from {D(l.Loser)} does not happen.{lost} A patch can restore it without affecting the rest of {D(l.Winner)}.";
            if (l.LoserOfficial) result += $" This undoes part of the official {D(l.Loser)}.";
        }
        return new(whatLine, original, loserDid, winnerDid, result);
    }

    // Losing this field costs nothing visible: the loser only reordered or touched undocumented data, or the versions differ only that way.
    /// <summary>The navmesh info map (NAVI): each plugin's copy lists only its own navmeshes, so it isn't a record one
    /// plugin wins whole and is never patched (0.9.0 rule). It keeps that handling even when a BlueprintShips file wins it.</summary>
    public static bool IsNavi(string recordType) => recordType.Equals("NavigationMeshInfoMap", StringComparison.OrdinalIgnoreCase);

    /// <summary>A change lost to an official BlueprintShips file, which loads after every mod: nothing brings it back
    /// (0.12.0). The navmesh info map is left out (see IsNavi).</summary>
    public static bool LostToBlueprint(LostChange l) => LoadOrderSetup.IsBlueprint(l.Winner) && !IsNavi(l.RecordType);

    /// <summary>A lost field's label in the report tables: No effect, Lost (to a BlueprintShips file), Choice or Forwardable.</summary>
    public static string Kind(LostChange l, LostField f) =>
        IsMinor(f) ? "No effect" : LostToBlueprint(l) ? "Lost" : f.WinnerChangedToo ? "Choice" : "Forwardable";

    /// <summary>How many fields of these lost changes have this Kind label (the pair tables' count columns).</summary>
    public static int CountKind(IEnumerable<LostChange> changes, string kind) =>
        changes.Sum(l => l.Fields.Count(f => Kind(l, f) == kind));

    /// <summary>The navmesh info map's note when a BlueprintShips file has the last copy (0.12.0).</summary>
    public static string NaviBlueprintNote(string winner) =>
        $"{LoadOrderSetup.Display(winner)} loads after every mod, so its copy of the navmesh info map loads last. " +
        "Each plugin's copy lists only its own navmeshes, so this isn't a record one plugin wins whole: it isn't patched, " +
        "and don't copy it by hand either (the Creation Kit rebuilds it when a navmesh is finalized).";

    public static bool IsMinor(LostField f) =>
        (f.LoserChanges.Count > 0 && f.LoserChanges.All(d => d.Minor)) ||
        (f.Differences.Count > 0 && f.Differences.All(d => d.Minor));

    public static string Flat(ImpactText t) => $"{t.What} {t.Original} {t.LoserDid} {t.WinnerDid} Result: {t.Result}";

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    // Short summary for a whole winner/loser pair.
    public static List<string> ForGroup(IGrouping<(string Winner, string Loser), LostChange> g)
    {
        var lines = new List<string>();
        var byField = g.SelectMany(l => l.Fields.Select(f => (l, f)))
            .GroupBy(x => (Field: x.f.Name, x.l.RecordType))
            .OrderByDescending(x => x.Count());
        foreach (var fg in byField)
        {
            var n = fg.Count();
            var fwd = fg.Count(x => !x.f.WinnerChangedToo);
            var example = fg.SelectMany(x => x.f.LoserChanges).Where(d => !d.Minor).OrderBy(d => d.Text.Length).FirstOrDefault();
            var line = $"{n} {TypeName(fg.Key.RecordType, n)}: the game uses the {Noun(fg.Key.Field)} from {D(g.Key.Winner)} instead of the version from {D(g.Key.Loser)}";
            if (example is not null && !fg.All(x => IsMinor(x.f))) line += $", so this change from {D(g.Key.Loser)} does not happen: it {example.Text}";
            if (fg.All(x => IsMinor(x.f))) line += ". The difference is only list order, letter case or undocumented fields, so this probably has no visible effect. No action needed.";
            // 0.12.0: nothing loads after a BlueprintShips file, so its losses are neither forwardable nor a choice
            else if (LoadOrderSetup.IsBlueprint(g.Key.Winner) && IsNavi(fg.Key.RecordType))
                line += ". Each plugin's copy of the navmesh info map lists only its own navmeshes, so it isn't patched.";
            else if (LoadOrderSetup.IsBlueprint(g.Key.Winner))
                line += $". {D(g.Key.Winner)} loads after every mod, so no load order or patch brings this back; there is nothing to do.";
            else line += fwd == n ? ". A patch can restore these." : fwd == 0 ? ". Both plugins changed this, so it is a choice." : $". {fwd} can be restored by a patch; the rest are a choice.";
            lines.Add(line);
        }
        return lines;
    }

    // What differs between the lost value and the one in game, worded from the game's side. shown: the field's name when it isn't field (Misread.NameOf).
    public static List<Difference> Differences(string field, object? lost, object? inGame, Func<IFormLinkGetter, string> name, Action? unreadable = null, string? shown = null) =>
        Raw(field, shown, lost, inGame, name, unreadable).Select(d => new Difference(d.Kind switch
        {
            "changed" => $"{d.Path} is {d.To} in game instead of {d.From}{(d.Minor ? " (an undocumented field)" : "")}",
            "removed" => $"{d.Path} is missing {d.From} in game",
            "added" => $"{d.Path} has an extra {(d.To.StartsWith("an ") ? d.To[3..] : d.To)} in game",   // not "an extra an entry" (0.5.1)
            "reordered" => $"{d.Path} has the same entries in a different order",
            "case" => $"{d.Path} differs only in letter case",
            "undoc" => $"{d.Path} differs only in undocumented fields",
            _ => $"{d.Path} has {d.To} entries in game instead of {d.From}",
        }, d.Minor)).ToList();

    // What a plugin changed relative to the base game, worded as actions.
    public static List<Difference> Changes(string field, object? from, object? to, Func<IFormLinkGetter, string> name, Action? unreadable = null, string? shown = null) =>
        Raw(field, shown, from, to, name, unreadable).Select(d => new Difference(d.Kind switch
        {
            "changed" => $"changes {d.Path} from {d.From} to {d.To}{(d.Minor ? " (an undocumented field)" : "")}",
            "removed" => $"removes {d.From} from {d.Path}",
            "added" => $"adds {d.To} to {d.Path}",
            "reordered" => $"reorders {d.Path} (same entries)",
            "case" => $"changes only the letter case of {d.Path}",
            "undoc" => $"changes only undocumented fields of {d.Path}",
            _ => $"changes {d.Path} from {d.From} to {d.To} entries",
        }, d.Minor)).ToList();

    // A readable rendering of a whole value ("3 entries: A; B; C").
    public static string Describe(object? v, Func<IFormLinkGetter, string> name, int depth = 0)
    {
        if (v is null) return "not set";
        if (v is Mutagen.Bethesda.Starfield.ICellGridGetter g) return $"point {g.Point}, land flags {SfModCheck.Overrides.LandFlagsText(g)}";   // without the junk bytes (0.5.0)
        if (IsLeaf(v)) return Plain(v, name);
        if (v is IEnumerable e)
        {
            var items = e.Cast<object?>().ToList();
            if (items.Count == 0) return "empty";
            var shown = items.Take(6).Select(i => Describe(i, name, depth + 1));
            return $"{items.Count} {(items.Count == 1 ? "entry" : "entries")}: " + string.Join("; ", shown) + (items.Count > 6 ? $"; and {items.Count - 6} more" : "");
        }
        if (depth >= 3) return TypeLabel(v);
        var parts = new List<string>();
        foreach (var p in v.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || p.GetIndexParameters().Length > 0 || p.Name is "StaticRegistration" or "Registration" || p.Name.StartsWith("Unknown")) continue;
            object? pv;
            try { pv = Misread.Get(p, v); } catch (Exception err) when (Fatal.Recoverable(err)) { continue; }
            if (FieldCompare.IsEmpty(pv)) continue;
            parts.Add($"{Words(Misread.NameOf(p))} {Describe(pv, name, depth + 1)}");
            if (parts.Count >= 5) break;
        }
        return parts.Count == 0 ? TypeLabel(v) : string.Join(", ", parts);
    }

    // unreadable: called when a part of the value can't be read during the walk, so the caller can count it under
    // "Tool limits hit" instead of the part silently dropping out of the text (0.5.1). Kept in Overrides.OnUnreadable,
    // which LandFlagsText also calls; without one given, the caller's own (if any) stays in force.
    static List<RawDiff> Raw(string field, string? shown, object? a, object? b, Func<IFormLinkGetter, string> name, Action? unreadable)
    {
        var res = new List<RawDiff>();
        var outer = SfModCheck.Overrides.OnUnreadable;
        SfModCheck.Overrides.OnUnreadable = unreadable ?? outer;
        try { Walk(Misread.Value(null, field, a), Misread.Value(null, field, b), Noun(shown ?? field).Replace(' ', '_'), 0, res, name); }
        finally { SfModCheck.Overrides.OnUnreadable = outer; }
        return res;
    }

    static void Walk(object? a, object? b, string path, int depth, List<RawDiff> res, Func<IFormLinkGetter, string> name)
    {
        (a, b) = HiddenCompare.Whole(a, b);
        if (res.Count >= 6 || FieldCompare.DeepEq(a, b, 0)) return;
        // An unset list next to a filled one reads as "adds/removes entries", not "changes from not set to ...".
        if (a is null && b is IEnumerable && !IsLeaf(b)) a = Array.Empty<object>();
        if (b is null && a is IEnumerable && !IsLeaf(a)) b = Array.Empty<object>();
        // Localized strings are enumerable (language -> text) but read as one value.
        if (a is IEnumerable ea && b is IEnumerable eb && !IsLeaf(a) && !IsLeaf(b))
        {
            var la = ea.Cast<object?>().ToList(); var lb = eb.Cast<object?>().ToList();
            // Same entries in the same order once undocumented fields are ignored (condition padding, for example).
            if (la.Count == lb.Count && la.Zip(lb).All(z => FieldCompare.DeepEq(z.First, z.Second, 0, ignoreUnknown: true)))
            {
                res.Add(new(Label(path), "undoc", "", "", true));
                return;
            }
            List<object?> missing, extra;
            if (Math.Max(la.Count, lb.Count) <= LongList)
            {
                missing = la.Where(x => !lb.Any(y => FieldCompare.DeepEq(x, y, 0))).ToList();
                extra = lb.Where(y => !la.Any(x => FieldCompare.DeepEq(x, y, 0))).ToList();
            }
            else
            {
                // Same rule, but each entry is only compared with the entries that have the same hash.
                var (ha, hb) = (Hashes(ea, la), Hashes(eb, lb));
                missing = NotIn(la, ha, lb, hb); extra = NotIn(lb, hb, la, ha);
            }
            if (missing.Count == 0 && extra.Count == 0) { res.Add(new(Label(path), "reordered", "", "", true)); return; }
            // Same length with a few entries changed in place: describe each entry's change; otherwise list what is
            // missing or extra. A list that was also reordered is paired by entry name below (0.5.1): index by index,
            // every shifted entry read as "changed".
            if (la.Count == lb.Count && missing.Count <= 2 && ChangedInPlace(la, lb) <= 2)
            {
                for (int i = 0; i < la.Count; i++) Walk(la[i], lb[i], $"{path} {ItemName(la[i], i, name)}", depth + 1, res, name);
                return;
            }
            // An entry removed and re-added under the same name (stage 415, a script) was edited: describe the edit.
            // Extra entries' names are worked out once (they were recomputed for every missing entry before).
            // Only an entry with a name of its own is paired (OwnName), so no linked record's name is looked up here: on the
            // navmesh info map that was 145,000 lookups, and a search of the whole list for each missing entry.
            var extraNames = extra.Select(x => OwnName(x, out _)).ToList();
            foreach (var m in missing.ToList())
            {
                if (OwnName(m, out _) is not { } key) continue;
                var at = extraNames.IndexOf(key);
                var twin = at < 0 ? null : extra[at];
                if (twin is null) continue;
                missing.Remove(m);
                var gone = extra.IndexOf(twin);  // List.Remove's choice (first Equals match), as before
                extra.RemoveAt(gone); extraNames.RemoveAt(gone);
                Walk(m, twin, $"{path} {key}", depth + 1, res, name);
            }
            foreach (var m in missing.Take(3)) res.Add(new(Label(path), "removed", Entry(m, name), "", false));
            foreach (var x in extra.Take(3)) res.Add(new(Label(path), "added", "", Entry(x, name), false));
            if (missing.Count + extra.Count > 6 && la.Count != lb.Count) res.Add(new(Label(path), "count", la.Count.ToString(), lb.Count.ToString(), false));
            return;
        }
        if (a is null || b is null || IsLeaf(a) || depth >= 4 || a.GetType() != b.GetType())
        {
            if (FieldCompare.IsEmpty(a) && FieldCompare.IsEmpty(b)) return;  // "" vs not set: no real change
            // Script names and paths are case-insensitive, so a letter-case-only difference changes nothing.
            // 0.13.0: the same for a file name held as raw bytes (a city-map component's MOD2 path buffer).
            if ((a is string sa && b is string sb && sa.Equals(sb, StringComparison.OrdinalIgnoreCase)) || (a is not null && b is not null && TextBlobCaseOnly(a, b)))
            {
                res.Add(new(Label(path), "case", "", "", true));
                return;
            }
            // Top-level field paths come through Noun() in lower case ("unknown"), nested ones keep Mutagen's case.
            // One that Mutagen has no name for, but that names a record, is known (0.38.1).
            var minor = a is not HiddenCompare.Named && b is not HiddenCompare.Named && path.Split(' ').Any(t => t.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase));
            // long byte blobs of the same length would both read "N bytes of data": show where they differ (code review)
            var (from, to) = a is not null && b is not null && BlobPair(a, b) is { } pair ? pair : (Describe(a, name, 1), Describe(b, name, 1));
            res.Add(new(Label(path), "changed", from, to, minor));
            return;
        }
        foreach (var p in a.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || p.GetIndexParameters().Length > 0 || p.Name is "StaticRegistration" or "Registration") continue;
            if (p.Name == "Flags" && a is Mutagen.Bethesda.Starfield.ICellGridGetter ga && b is Mutagen.Bethesda.Starfield.ICellGridGetter gb)
            {   // XCLC: only the land-flag byte, read typed (0.5.0)
                uint fa, fb;
                try { (fa, fb) = (SfModCheck.Overrides.LandFlags(ga), SfModCheck.Overrides.LandFlags(gb)); } catch (Exception e) when (Fatal.Recoverable(e)) { SfModCheck.Overrides.OnUnreadable?.Invoke(); continue; }
                if (fa != fb) res.Add(new(Label($"{path} land flags"), "changed", $"0x{fa:X2}", $"0x{fb:X2}", false));
                continue;
            }
            object? va, vb;
            try { (va, vb) = HiddenCompare.Shown(p, a, b); } catch (Exception e) when (Fatal.Recoverable(e)) { SfModCheck.Overrides.OnUnreadable?.Invoke(); continue; }
            Walk(va, vb, $"{path} {Misread.NameOf(p)}", depth + 1, res, name);
        }
    }

    // Lists longer than this find their missing and extra entries through hash groups. Comparing every entry with every
    // other one never finished on the navmesh info map (CHANGELOG.md, 0.5.0). Checked on 2026-11-16 by forcing every
    // list over 5 entries through this path: the same findings and the same text, word for word, on two load orders.
    const int LongList = 500;

    // Entry hashes per list object, worked out once: each version's field value is passed in as the same object every
    // time, while the entries read from it are new objects on every read.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, int[]> HashCache = new();
    static int[] Hashes(IEnumerable list, List<object?> items) =>
        HashCache.GetValue(list, _ => items.Select(x => FieldCompare.DeepHash(x, 0)).ToArray());

    // Entries of a with no DeepEq match in b, as the plain rule finds them; only entries with the same hash are compared.
    // DeepEq-equal entries share a hash (DeepHash walks the same way), unless a type's own Equals calls two entries
    // equal while their contents differ; such an entry would be listed as missing, never hidden.
    static List<object?> NotIn(List<object?> a, int[] ha, List<object?> b, int[] hb)
    {
        var groups = new Dictionary<int, List<int>>();
        for (int j = 0; j < b.Count; j++)
        {
            if (!groups.TryGetValue(hb[j], out var g)) groups[hb[j]] = g = new();
            g.Add(j);
        }
        var res = new List<object?>();
        for (int i = 0; i < a.Count; i++)
            if (!(groups.TryGetValue(ha[i], out var g) && g.Any(j => FieldCompare.DeepEq(a[i], b[j], 0)))) res.Add(a[i]);
        return res;
    }

    // How many positions hold different entries in two lists of the same length (counting stops at 3).
    static int ChangedInPlace(List<object?> a, List<object?> b)
    {
        int n = 0;
        for (int i = 0; i < a.Count && n < 3; i++) if (!FieldCompare.DeepEq(a[i], b[i], 0)) n++;
        return n;
    }

    static string Entry(object? item, Func<IFormLinkGetter, string> name)
    {
        var n = ItemName(item, -1, name);
        return n.StartsWith('(') ? $"an entry {n}" : $"entry {n}";
    }

    // Byte blobs are one value too (0.5.1): byte[] was walked byte by byte, as boxed entries; the slice types were
    // already leaves (value types).
    static bool IsLeaf(object v) => v is string or IFormLinkGetter or ITranslatedStringGetter or byte[] or HiddenCompare.Named || v.GetType().IsValueType;

    // A byte blob as text: its bytes in hex when short ("01 00 00 00"), else its length; null when v isn't a blob.
    static string? BlobText(object v)
    {
        if (!SfModCheck.Overrides.TryBlob(v, out var s)) return null;
        return Short(s) ?? $"{s.Length} bytes of data";
    }

    // A blob of 16 bytes or fewer in full ("no bytes", or its hex); null for a longer one.
    static string? Short(ReadOnlySpan<byte> s) => s.Length == 0 ? "no bytes" : s.Length <= 16 ? Hex(s) : null;

    static string Hex(ReadOnlySpan<byte> s) => BitConverter.ToString(s.ToArray()).Replace('-', ' ');

    // Two byte blobs, one of them over 16 bytes, as "N bytes (from byte K: 01 02 …)": the length alone reads the same
    // for both. Null when they aren't both blobs or are both short (BlobText shows those in full).
    static (string From, string To)? BlobPair(object a, object b)
    {
        if (!SfModCheck.Overrides.TryBlob(a, out var sa) || !SfModCheck.Overrides.TryBlob(b, out var sb) || (sa.Length <= 16 && sb.Length <= 16)) return null;
        int at = 0;
        while (at < sa.Length && at < sb.Length && sa[at] == sb[at]) at++;
        return (Part(sa, at), Part(sb, at));
    }

    /// <summary>True when two byte blobs hold the same text that differs only in letter case (0.13.0): same length,
    /// each holds printable ASCII text up to its first zero byte (or its end), every differing byte lies in that text and
    /// is the same ASCII letter in the other case, and the text looks like a file name (three characters or more, with a
    /// dot or a path separator). A raw file name (a city-map component's MOD2 path buffer) is such a
    /// blob; game paths ignore letter case, as the string rule above says. Any other byte difference stays a real one.</summary>
    internal static bool TextBlobCaseOnly(object a, object b)
    {
        if (!SfModCheck.Overrides.TryBlob(a, out var sa) || !SfModCheck.Overrides.TryBlob(b, out var sb) || sa.Length != sb.Length || sa.Length == 0) return false;
        int ta = TextLength(sa), tb = TextLength(sb);
        if (ta <= 0 || ta != tb) return false;
        // only a file name: at least "a.b" long and holding a dot or a path separator, so a small number or a flags
        // field kept as bytes (0x41 against 0x61) stays a real change (code review 0.13.0, round 1)
        if (ta < 3 || !sa[..ta].ContainsAny((byte)'.', (byte)'\\', (byte)'/')) return false;
        bool differs = false;
        for (int i = 0; i < sa.Length; i++)
        {
            if (sa[i] == sb[i]) continue;
            if (i >= ta || (sa[i] ^ sb[i]) != 0x20 || !char.IsAsciiLetter((char)sa[i]) || !char.IsAsciiLetter((char)sb[i])) return false;
            differs = true;
        }
        return differs;
    }

    // The length of a blob's leading printable ASCII text (up to the first zero byte or the end); -1 when a byte before it isn't printable.
    static int TextLength(ReadOnlySpan<byte> s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == 0) return i;
            if (s[i] < 0x20 || s[i] > 0x7E) return -1;
        }
        return s.Length;
    }

    static string Part(ReadOnlySpan<byte> s, int at) => Short(s) ??   // a short one in full, as BlobText
        $"{s.Length} bytes of data" + (at < s.Length ? $" (from byte {at}: {Hex(s.Slice(at, Math.Min(8, s.Length - at)))}{(s.Length - at > 8 ? " …" : "")})" : "");

    static string TypeLabel(object v) => Words(v.GetType().Name.Replace("BinaryOverlay", ""));

    // " MapMarker Name" -> "map marker name"; quoted names, FormKeys and parenthesized entries keep their case.
    static string Label(string path)
    {
        var parts = path.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.StartsWith('"') || t.StartsWith('#') || t.StartsWith('(') || t.Contains(':') || t.EndsWith(')') ? t : Words(t).Replace('_', ' '));
        // Drop repeated words ("scripts scripts" when the field and its list share a name).
        var words = string.Join(" ", parts).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var s = string.Join(" ", words.Where((w, i) => i == 0 || !w.Equals(words[i - 1], StringComparison.OrdinalIgnoreCase)));
        return s.Length > 0 ? s : "the value";
    }

    // Names list entries by their most telling property (script name, stage, actor...), else a short description.
    static string ItemName(object? item, int index, Func<IFormLinkGetter, string> name)
    {
        if (item is null) return index >= 0 ? $"#{index + 1}" : "(empty)";
        if (OwnName(item, out var link) is { } own) return own;
        if (link is var (at, target)) return $"({Words(Misread.NameOf(at))} {SafeText.OneLine(name(target))})";
        var d = Describe(item, name, 1);
        return d.Length > 120 ? $"({d[..120]}…)" : $"({d})";
    }

    // An entry's own name (text or a number it holds), or null when it has none. Then `link` is the link that names it
    // instead, if there is one. Entries are paired by their own name only.
    static string? OwnName(object? item, out (PropertyInfo At, IFormLinkGetter Target)? link)
    {
        link = null;
        if (item is null) return null;
        foreach (var p in NameProperties.GetOrAdd(item.GetType(), t => NamedBy.Select(n => t.GetProperty(n)).OfType<PropertyInfo>().ToArray()))
        {
            object? v;
            try { v = p.GetValue(item); } catch (Exception e) when (Fatal.Recoverable(e)) { continue; }
            if (v is string s && s.Length > 0) return $"\"{SafeText.OneLine(s)}\"";
            if (v is IFormLinkGetter fl && !fl.IsNull) { link = (p, fl); return null; }
            if (v is not null && v.GetType().IsPrimitive) return $"{Misread.NameOf(p)} {v}";
        }
        return null;
    }

    static readonly string[] NamedBy = ["Name", "EditorID", "Stage", "Index", "ScriptName", "Actor", "Ref", "Reference", "Marker", "Target", "Item", "Keyword"];
    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, PropertyInfo[]> NameProperties = new();

    // Text from a plugin stays on one line in the reports, so a crafted value can't start a new Markdown line or list
    // item (0.5.0 security review): SafeText.OneLine (since 0.13.0 control, line-break and format characters are
    // escaped as \n or \uXXXX; before, they became spaces).

    static string Plain(object? v, Func<IFormLinkGetter, string> name) => v switch
    {
        null => "not set",
        IFormLinkGetter fl => fl.IsNull ? "not set" : SafeText.OneLine(name(fl)),
        ITranslatedStringGetter ts => $"\"{SafeText.OneLine(ts.String)}\"",
        string s => $"\"{SafeText.OneLine(s)}\"",
        HiddenCompare.Named n => SafeText.OneLine(n.ToString()),
        _ when BlobText(v) is { } blob => blob,
        IEnumerable e => $"a list of {e.Cast<object?>().Count()}",
        _ when v.GetType().IsValueType => v.ToString() ?? "",
        _ => TypeLabel(v),
    };
}
