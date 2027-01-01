// The undoes-official check (0.43.0): part of `check`. Each official plugin after Starfield.esm changes records of the game: an update turns a light's
// flicker off, or takes a ship part out of a list. A mod whose override was made from the older record puts the older value back, because mods load
// after those plugins.
//   WARNING  the override holds a value that an official plugin changed, and it is the value from before that change
//   NOTE     official plugins that could not be compared, because they aren't in the Data folder
// Only the files the game loads before every mod count, and other official files when they are among the plugin's masters. The BlueprintShips files load
// after the mods. The compare is conflict's (FieldCompare), with its rules for partial forms and partial quests.
//   Tried on 2027-01-01 on 349 installed plugins: a cell's traversal data is left out, because the Creation Kit makes it again for each plugin
//   that has the cell, and so are the lists that a location has for each plugin and the fields that conflict's table calls harmless.
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

public static class UndoesOfficial
{
    const string Rule = "undoes-official";

    /// <summary>The official plugins that every up-to-date game has or can have, and that change records of Starfield.esm.</summary>
    internal static readonly string[] Updates = [.. LoadOrderSetup.OfficialOrder.Except(["Starfield.esm", "Constellation.esm", "OldMars.esm"])];

    // what the Creation Kit works out again for each plugin that has the cell, and the layer, which only its own window uses
    static readonly HashSet<string> LeftOut = [nameof(ICellGetter.Traversals), nameof(ICellGetter.NumTraversalFluffBytes), nameof(IPlacedObjectGetter.Layer)];

    /// <summary>Whether a field counts: not one that conflict's table of priorities calls harmless, such as an EditorID.</summary>
    static bool Counts(IMajorRecordGetter rec, string field) => !LeftOut.Contains(field) && !(rec is ILocationGetter && OwnPart(field))
        && FieldPriorityTable.Load().Of(rec.Registration.ClassType.Name, field) > FieldPriority.Benign;

    /// <summary>A location's lists of references and people: each plugin has in them only what it adds or removes itself, and the "Master" ones repeat
    /// what its masters have.</summary>
    static bool OwnPart(string field) => field.StartsWith("Added", StringComparison.Ordinal) || field.StartsWith("Removed", StringComparison.Ordinal) || field.StartsWith("Master", StringComparison.Ordinal);

    /// <summary>One WARNING for each override that puts an official plugin's change back.</summary>
    /// <param name="heldBy">the masters that hold a record that the plugin overrides, in the order of the masters (every master, at any depth)</param>
    /// <param name="records">the masters' records</param>
    /// <param name="open">a new set of masters that looks in the same folders</param>
    public static void Check(string self, IStarfieldModGetter plugin, IReadOnlyList<IMajorRecordGetter> overrides, IReadOnlyList<IStarfieldModGetter> masters,
        IReadOnlyDictionary<(string, uint), List<string>> heldBy, ILinkCache records, Func<MasterSet> open,
        Func<IMajorRecordGetter, string> name, Action<string> ruleFailed, Action<string, string, string> add)
    {
        var mine = new Dictionary<(string, uint), IMajorRecordGetter>();
        foreach (var r in overrides) if (Checker.IsOfficial(r.FormKey.ModKey.FileName.String)) mine.TryAdd(Key(r.FormKey), r);
        if (mine.Count == 0) { Log.Write($"{Rule}: no override of an official record"); return; }
        using var game = open();
        // the cell of everything that stands in one of the plugin's cells
        var cellOf = new Lazy<Dictionary<FormKey, FormKey>>(() =>
        {
            var d = new Dictionary<FormKey, FormKey>();
            foreach (var cell in plugin.EnumerateMajorRecords<ICellGetter>())
                foreach (var child in cell.EnumerateMajorRecords()) if (child.FormKey != cell.FormKey) d.TryAdd(child.FormKey, cell.FormKey);
            return d;
        });
        var others = Updates.Except(masters.Select(m => m.ModKey.FileName.String), StringComparer.OrdinalIgnoreCase)
            .Where(m => LoadOrderSetup.PlaceOf(m) < LoadOrderSetup.PlaceOf(self)).ToList();   // for an official plugin: the ones before it
        var absent = others.Where(m => game.Locate(m) == null).ToList();
        // which of the official plugins that aren't masters hold a record that the plugin overrides: raw headers only
        var more = new List<(string Plugin, HashSet<(string, uint)> Held, Lazy<Lookup> Records)>();
        foreach (var m in others.Except(absent))
            if (Held(game, m, mine.ContainsKey) is { Count: > 0 } held)
                more.Add((m, held, new Lazy<Lookup>(() => new(cellOf, game.Open(m).ToImmutableLinkCache()))));

        // the plugins whose string files weren't found, asked only when a value differs
        var noTexts = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var notTold = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Lacks(string name) => noTexts.TryGetValue(name, out var lacks) ? lacks : noTexts[name] = MissingTexts.Of(name == self ? plugin
            : masters.FirstOrDefault(m => m.ModKey.FileName.String.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? game.Open(name));

        var theirs = new Lookup(cellOf, records);
        int found = 0, changed = 0, notCompared = 0;
        foreach (var (key, rec) in mine)
        {
            var files = heldBy.GetValueOrDefault(key) ?? [];
            if (files.Where(Counts).Concat(more.Where(m => m.Held.Contains(key)).Select(m => m.Plugin)).Count() < 2) continue;
            changed++;
            var copies = theirs.Copies(rec);
            // the two lists come from two readers, so a difference means that the names would be given to the wrong copies
            if (copies.Count != files.Count) { notCompared++; Log.Write($"{Rule}: {rec.FormKey} not compared: {files.Count} of the masters hold it and {copies.Count} could be read"); continue; }
            var official = files.Zip(copies).Where(c => Counts(c.First)).Concat(more.Where(m => m.Held.Contains(key)).SelectMany(m => m.Records.Value.Copies(rec).Select(c => (m.Plugin, c))))
                .Select(c => (Plugin: c.Item1, Rec: c.Item2)).OrderBy(c => LoadOrderSetup.PlaceOf(c.Plugin)).ToList();
            if (official.Any(c => c.Rec.GetType() != rec.GetType())) { notCompared++; Log.Write($"{Rule}: {rec.FormKey} not compared: its record type differs"); continue; }
            if (Undone(official, (self, rec), Lacks, notTold, ruleFailed) is not { Count: > 0 } undone) continue;
            found++;
            add("WARNING", "undoes-official", SafeText.OneLine($"{name(rec)} puts back {(undone.Count == 1 ? "a value" : $"{undone.Count} values")} that a later plugin of the game changed: " +
                string.Join("; ", undone.Take(10).Select(u => $"{u.Field} {u.What}")) +
                (undone.Count > 10 ? $"; and {undone.Count - 10} more" : "")));
        }
        Log.Write($"{Rule}: {mine.Count} override(s) of official records, {changed} of them in two or more official plugins, {notCompared} not compared; {found} put a value back");
        foreach (var p in notTold) add("WARNING", Rule, $"{p}: {MissingTexts.NotCompared(p)}");
        if (absent.Count > 0)
            add("NOTE", Rule, $"overrides not compared with {string.Join(", ", absent.Select(LoadOrderSetup.Display))}, because {(absent.Count == 1 ? "it isn't" : "they aren't")} in {string.Join(" or ", game.ExtraDirs.Append(game.DataDir).Distinct())}: " +
                $"whether the plugin puts back a value that {(absent.Count == 1 ? "it changes" : "they change")} is not known");
    }

    static bool Counts(string plugin) => Checker.IsOfficial(plugin) && !LoadOrderSetup.IsBlueprint(plugin);

    /// <summary>The copies of the plugin's overrides in other plugins, in their order. What stands in a cell is found through the cell, and a cell with
    /// ResolveAll only, because each other way makes Mutagen index every cell or placed object of the game once more (Overrides.FindItms).</summary>
    sealed class Lookup(Lazy<Dictionary<FormKey, FormKey>> cellOf, ILinkCache records)
    {
        // cell -> what each copy of it holds of the plugin's overrides, so that a cell is read once and not once for each of them
        readonly Dictionary<FormKey, List<Dictionary<FormKey, IMajorRecordGetter>>> inCell = [];

        List<Dictionary<FormKey, IMajorRecordGetter>> In(FormKey cell) => inCell.TryGetValue(cell, out var at) ? at
            : inCell[cell] = records.ResolveAll<ICellGetter>(cell).Select(c => c.EnumerateMajorRecords().Where(r => cellOf.Value.ContainsKey(r.FormKey)).DistinctBy(r => r.FormKey).ToDictionary(r => r.FormKey)).ToList();

        public List<IMajorRecordGetter> Copies(IMajorRecordGetter rec) =>
            (rec is ICellGetter ? records.ResolveAll<ICellGetter>(rec.FormKey)
            : cellOf.Value.TryGetValue(rec.FormKey, out var cell) ? In(cell).Select(c => c.GetValueOrDefault(rec.FormKey)).OfType<IMajorRecordGetter>()
            : records.ResolveAll(rec.FormKey, rec.Registration.GetterType)).Reverse().ToList();
    }

    readonly record struct Undo(string Field, string What);

    /// <summary>The fields in which the plugin's copy (mine) has the value from before an official plugin's change.</summary>
    static List<Undo> Undone(List<(string Plugin, IMajorRecordGetter Rec)> official, (string Plugin, IMajorRecordGetter Rec) mine,
        Func<string, bool> lacksTexts, HashSet<string> notTold, Action<string> ruleFailed)
    {
        List<(string Plugin, IMajorRecordGetter Rec)> all = [.. official, mine];
        var quest = PartialQuest.Of(all, ruleFailed);
        var undone = new List<Undo>();
        // the same value, or the same but for a text that isn't known
        bool AsFarAsKnown(object? a, string inA, object? b, string inB)
        {
            if (Same(a, b)) return true;
            if (!DeepCompare.ConflictWithoutTexts.Eq(a, b, 0) || new[] { inA, inB }.Where(lacksTexts).ToList() is not { Count: > 0 } without) return false;
            notTold.UnionWith(without);
            return true;
        }
        foreach (var p in FieldCompare.Fields(mine.Rec.GetType()).Where(p => Counts(mine.Rec, p.Name)))
        {
            try
            {
                if (!FieldCompare.Compared(quest, all.Count - 1, mine.Rec, p, out var held)) continue;
                // a field that a partial copy leaves out isn't changed by it
                var gives = new List<(int At, object? Value)>();
                for (int i = official.Count - 1; i >= 0; i--) if (FieldCompare.Compared(quest, i, official[i].Rec, p, out var v)) gives.Add((i, v));
                if (gives.Count < 2 || AsFarAsKnown(held, mine.Plugin, gives[0].Value, official[gives[0].At].Plugin)) continue;
                int same = gives.TakeWhile(g => AsFarAsKnown(g.Value, official[g.At].Plugin, gives[0].Value, official[gives[0].At].Plugin)).Count();   // the copies from the one that made the latest value on
                if (!gives.Skip(same).Any(g => Same(held, g.Value))) continue;
                var by = official[gives[same - 1].At];
                if (What(p.Name, mine.Rec, held, by.Rec, gives[0].Value, LoadOrderSetup.Display(by.Plugin)) is { } what) undone.Add(new(Misread.NameOf(p), what));
            }
            // a field that can't be read is the read check's finding
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"{Rule}: {mine.Rec.FormKey} {p.Name}: not compared ({(e.InnerException ?? e).Message})"); }
        }
        return undone;
    }

    static bool Same(object? a, object? b) => FieldCompare.DeepEq(a, b, 0, true);

    /// <summary>Both values, or for a list what differs in it: a long list looks the same on both sides. Null when only the order or
    /// an undocumented part differs.</summary>
    static string? What(string field, IMajorRecordGetter here, object? mine, IMajorRecordGetter there, object? theirs, string by)
    {
        // components of other kinds are named on both sides; what differs inside one of the same kind, or only in their order, is said as for any list
        bool otherKinds = mine is IEnumerable<IAComponentGetter> kinds && !Kinds(kinds).Order().SequenceEqual(Kinds(theirs as IEnumerable<IAComponentGetter> ?? []).Order());
        if (!otherKinds && mine is System.Collections.IEnumerable and not (string or ITranslatedStringGetter) && !FieldCompare.IsEmpty(mine) && !FieldCompare.IsEmpty(theirs))
        {
            var changes = Conflict.Impact.Changes(field, mine, theirs, l => l.FormKey.ToString());
            if (changes.Count > 0 && changes.All(c => c.Minor)) return null;
            if (changes.Count > 0) return $"is as it was before {by}, which {string.Join(", ", changes.Take(3).Select(c => c.Text))}{(changes.Count > 3 ? $" and {changes.Count - 3} more" : "")}";
        }
        var (ours, its) = (Show(here, field, mine), Show(there, field, theirs));
        return ours == its ? $"is as it was before {by}, which changes it" : $"is {ours} here, and {its} in {by}";   // a long value is cut before the difference
    }

    static string Show(IMajorRecordGetter rec, string field, object? value) =>
        value is null or System.Collections.IEnumerable and not ITranslatedStringGetter && FieldCompare.IsEmpty(value) ? "nothing"
        // a component's own values can be bytes, so only what it is
        : value is IEnumerable<IAComponentGetter> parts ? string.Join(", ", Kinds(parts))
        // flags with their number, because a flag that Mutagen has no name for takes the names of the others away
        : value is Enum e && e.GetType().IsDefined(typeof(FlagsAttribute), false) ? $"0x{e:X}{(e.ToString().Any(char.IsLetter) ? $" ({FieldCompare.Show(rec, field, 80)})" : "")}"
        : FieldCompare.Show(rec, field, 80);

    static IEnumerable<string> Kinds(IEnumerable<IAComponentGetter> parts) => parts.Select(c => c.GetType().Name.Replace("BinaryOverlay", ""));

    /// <summary>The wanted records that a plugin holds.</summary>
    static HashSet<(string, uint)> Held(MasterSet game, string plugin, Func<(string, uint), bool> wanted)
    {
        var path = game.Locate(plugin)!;
        var held = new HashSet<(string, uint)>();
        if (RawHeader.Read(path) is null) return held;
        PluginEdit.WalkMaster(plugin, path, m => game.Locate(m) is { } at ? RawHeader.Read(at)?.Style : null, (its, _, rec) =>
        {
            var (file, local, _, _) = its.DecodeAsRead(rec.FormId);
            var key = (file.ToLowerInvariant(), local);
            if (wanted(key)) held.Add(key);
        });
        return held;
    }

    static (string, uint) Key(FormKey fk) => (fk.ModKey.FileName.String.ToLowerInvariant(), fk.ID);
}
