// The rows of a list, for `edit` (0.42.0): --add-row, --remove-row and --move-row, and --clear, which takes a field out.
// Each changes the copy of a record that Mutagen reads, and Carry.cs brings the difference into the record's bytes, the list's count with it.
// Other data can name a row by its number, or say how many rows there are: those numbers change with the rows, or the change is refused (Numbers).
using System.Collections;
using System.Globalization;
using System.Reflection;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;
using Activator = System.Activator;
using Field = (string Type, byte[] Data);

namespace SfModCheck;

static class ListRows
{
    public const string Clear = "--clear", Add = "--add-row", Remove = "--remove-row", Move = "--move-row";
    internal static readonly string[] Options = [Clear, Add, Remove, Move];

    internal const string Look = "`sf-mod-check find <record> --full` shows a record's fields with their names, and the rows of a list counted from 0.";

    /// <summary>Checks one of these options before any other file is read. Throws EditRefusedException when it can't be done.</summary>
    internal static FieldChange Read(BulkChange change, string sig) => change.Option == Clear ? ClearField.Read(change, sig) : RowChange.Read(change, sig);

    /// <summary>Checks a path against the type. Throws the refusal of one that isn't there or can't change.</summary>
    internal static (List<PathPart> Path, string Name) PathOf(BulkChange c, string field, string sig)
    {
        var rec = FindWhere.Types.Value[sig].Class;
        if (FieldPath.Of(field, rec, sig, c.Option, out var why) is not { } path) throw new EditRefusedException(why + ".", Look);
        var name = $"{sig}'s {Shown(path)}";
        foreach (var t in FieldPath.TypesAt(rec, path)) SetField.RefuseFixed(sig, [.. path.Select(p => p.Name)], t, name, c.Option);
        if (path.SkipLast(1).FirstOrDefault(p => p is { List: true, Picks: false, Single: false }) is { } list)
            throw new EditRefusedException($"{name} is in a list, where a record can have several.", $"Say which row of {list.Shown} is meant, for example {list.Shown}[0] or {list.Shown}[last]. {Look}");
        return (path, name);
    }

    /// <summary>Refuses --add-to and --remove-from for the same list, or for a flag in what goes: BulkEdit makes all of those for one list together, where the first of
    /// them stands, so the rows wouldn't be the ones that they are at this option's place in the command.</summary>
    internal static void RefuseMixed(EditRun run, BulkChange c)
    {
        var its = PathIn(run, c).Select(p => p.Name).ToList();
        if (Entries(run.Sig, its[0]) is var list && list != its[0]) its = [list];
        foreach (var other in run.Asked.Where(Together))
            if (PathIn(run, other) is var path && path.Take(its.Count).Select(p => p.Name).SequenceEqual(its))
                throw InTwoRuns($"{c.Option} and {other.Option} don't go in one run for {run.Sig}'s {Shown(path)}");
    }

    /// <summary>Refuses --set and --set-raw on a row, and --copy-field of the list, between two of those options for it. Before the first and after the last of them the rows are the ones that
    /// they are at that place in the command.</summary>
    internal static void RefuseBetween(EditRun run)
    {
        foreach (var list in run.Asked.Select((c, at) => (Change: c, At: at)).Where(x => Together(x.Change)).GroupBy(x => Shown(PathIn(run, x.Change))))
            foreach (var c in run.Asked.Take(list.Last().At).Skip(list.First().At + 1))
                if (c.Option == CopyField.Option && PathIn(run, c).Select(p => Entries(run.Sig, p.Name)).ToList() is var its && PathIn(run, list.First().Change).Take(its.Count).Select(p => p.Name).SequenceEqual(its)
                    || c.Option == BulkEdit.Set && c.Path[0] is { Picks: true } row && Entries(run.Sig, row.Name).Equals(list.Key, StringComparison.OrdinalIgnoreCase) || c.Option == BulkEdit.SetRaw && c.Path[0].Name.Equals(BulkEdit.StoredIn(run.Sig, list.Key), StringComparison.OrdinalIgnoreCase))
                    throw InTwoRuns($"{c.Option} \"{SafeText.OneLine(c.Field)}\" stands between two options for {run.Sig}'s {list.Key}");
    }

    /// <summary>Whether BulkEdit makes an option together with the others for its field. One for a part of a row is made by itself.</summary>
    static bool Together(BulkChange c) => c.Option is BulkEdit.AddTo or BulkEdit.RemoveFrom && !c.Path.Any(p => p.Picks);

    static List<PathPart> PathIn(EditRun run, BulkChange c) => FieldPath.Of(c.Field, FindWhere.Types.Value[run.Sig].Class, run.Sig, c.Option, out _) ?? [];

    /// <summary>The list that a row belongs to. In a form list the conditions of an entry go with it, so they count as the entries.</summary>
    static string Entries(string sig, string list) => sig == FormListFix.List && list.Equals(nameof(IFormListGetter.ConditionalEntries), StringComparison.OrdinalIgnoreCase) ? nameof(IFormListGetter.Items) : list;

    static EditRefusedException InTwoRuns(string why) => new($"{why}: all {BulkEdit.AddTo} and {BulkEdit.RemoveFrom} options for it are made together, where the first of them stands.", "Use two runs, the second one on the new file of the first.");

    internal static string Shown(IEnumerable<PathPart> path) => string.Join(".", path.Select(p => p.Text));

    /// <summary>The place that a path names in the copy of a record; null with the reason when the record hasn't got it.</summary>
    internal static FieldSpot? Find(EditRun run, BulkChange c, string field, IMajorRecord copy, out string? why) =>
        FieldPath.Of(field, copy.GetType(), run.Sig, c.Option, out why) is not { } path ? null : FieldSet.Find(copy, path, name => FormKey.TryFactory(name, out var key) ? key : run.Target(name, c.Option).Key, out why);

    /// <summary>Whether rows can come and go in a field of this type. A male and female pair, a grid, an array of a fixed size and a list that goes by a key are none.</summary>
    internal static bool HasRows(Type t) => typeof(IList).IsAssignableFrom(t) && !t.IsArray;

    /// <summary>Lists that Mutagen can leave out, but that every record of the game's own file has, with no rows in it when there are none (Starfield.esm, up to
    /// 6,000 records of each type). That file never holds another list without rows, two of LCTN's apart.</summary>
    static readonly HashSet<string> AlwaysThere = [.. ("AVMD.Entries CrowdComponentItem.Conditions CrowdComponentItem.Properties DIAL.TopicInfoList ExternalDataSourceComponent.EXASs FormLinkDataComponent.Links " +
        "InstanceNamingRuleSet`1.Names NPC_.Tints OTFT.Items PCBN.Conditions PCMT.Conditions PKIN.MaterialSwaps PNDT.MasterWorldspaces PlanetContentManagerContentPropertiesComponent.Conditions " +
        "ProgressionEvaluatorArgument.Conditions QUST.Aliases QUST.UnusedConditions SnapTemplateBehaviorItem.Conditions StartScene.Conditions TMLM.BodyTexts TMLM.MenuItems WRLD.CellWaterHeightLocations WRLD.WaterHeights").Split(' ')];

    /// <summary>Whether a place can be without a value: then null takes it out of the record.</summary>
    internal static bool CanGo(string sig, FieldSpot spot) => spot.Field.PropertyType is var t && t.IsValueType ? Nullable.GetUnderlyingType(t) != null
        : new NullabilityInfoContext().Create(spot.Field).ReadState == NullabilityState.Nullable && !AlwaysThere.Contains($"{(spot.Holder is IMajorRecordGetter ? sig : spot.Holder.GetType().Name)}.{spot.Field.Name}");

    internal const string Others = "the record would have other rows or values then";

    /// <summary>Makes a change through Carry, and reads the result once more: it must have the rows and values of the changed copy. A row that is left with nothing
    /// to store is no row in the file, though the bytes are the ones that Mutagen writes for it.</summary>
    /// <param name="fix">what to do when it hasn't</param>
    /// <param name="change">changes the first record. The second is for the report: the same record with its texts, where a localized plugin's first one has the bytes of their numbers</param>
    internal static Carried Change(EditRun run, ChosenRecord rec, List<Field> fields, HashSet<string> tops, string? fix, Func<IMajorRecord, IMajorRecord, Said> change)
    {
        IMajorRecord? copy = null;
        var its = run.Carry.Change(run.Sig, rec.Head, fields, tops, c => change(copy = c, run.Tables is { } texts ? run.Carry.Read(run.Sig, rec.Head, fields, texts) : c));
        // the gap proof counts the material swaps, which stand several in one field
        if (its.Fields != null && GapCheck.MolmSwaps(its.Fields) < GapCheck.MolmSwaps(fields)) its = its with { Fewer = new HashSet<string>(its.Fewer) { FormListFix.Swaps } };
        return its.Fields == null || !DiffFields.Differ(copy!, run.Carry.Read(run.Sig, rec.Head, its.Fields)).Any() ? its : Carried.No(Said.No(Others, fix));
    }

    /// <summary>A row in words, for the report.</summary>
    internal static string RowText(object? row) => row is IConditionGetter c ? SafeText.OneLine(FindCommand.ConditionText(c, l => l.FormKey.ToString()))
        : FieldCompare.Show(row, 200) + (ListCompare.TextMissing(row) ? " (a text in it isn't in the plugin's string files)" : "");

    internal static string Rows(int n) => n == 1 ? "1 row" : $"{n} rows";
}

/// <summary>--clear: the field out of the record, or a link that must stay set to none.</summary>
sealed class ClearField : FieldChange
{
    readonly string? whole, holder;
    readonly string[] with;

    ClearField(BulkChange asked, List<PathPart> path, string sig) : base(asked, path[0].Name, ListRows.Shown(path))
    {
        with = Numbers.With(sig, path);
        if (path.Count == 1) return;
        holder = ListRows.Shown(path.SkipLast(1));
        whole = $"Nothing would be left in {holder} that is stored, so take it out whole: {(path[^2].Picks ? ListRows.Remove : ListRows.Clear)} \"{holder}\".";
    }

    public override string[] With => with;

    public static ClearField Read(BulkChange c, string sig)
    {
        var (path, name) = ListRows.PathOf(c, c.Field, sig);
        if (path is [{ Name: "EditorID" }]) throw new EditRefusedException($"{c.Option} doesn't take a record's EditorID out.", "A record is found by it.");
        if (path is [{ Name: var top }] && (sig is "DIAL" or "DLBR" or "SCEN" && top == "Quest" || sig == "CELL" && top == "Grid"))
            throw new EditRefusedException($"{name} says where in the file the record stands, so {c.Option} can't take it out.", "Change it in the Creation Kit, which moves the record too.");
        return new(c, path, sig);
    }

    public override void Ready(EditRun run) => ListRows.RefuseMixed(run, Asked);

    public override Carried Apply(EditRun run, ChosenRecord rec, List<Field> fields)
    {
        var its = ListRows.Change(run, rec, fields, Tops.ToHashSet(), whole, (copy, seen) => Make(run, copy, seen));
        return Top == nameof(IWeatherSettingGetter.ReflectionParent) && its.Fields is { } now && CopyField.OtherParent(run, rec.Rec, now) is { } why ? Carried.No(why) : its;
    }

    Said Make(EditRun run, IMajorRecord copy, IMajorRecord seen)
    {
        if (ListRows.Find(run, Asked, Asked.Field, copy, out var why) is not { } spot) return Said.No(why!, ListRows.Look);
        var old = spot.Stored;
        var can = ListRows.CanGo(run.Sig, spot);
        Func<Said?>? keep = null;
        if (old is IList { Count: > 0 } rows && ListRows.HasRows(old.GetType()))
        {
            if (Numbers.Refuses(run, copy, spot, 0) is { } no) return no;
            keep = Numbers.Keep(copy, spot, rows);
        }
        if (spot.Holder is Destructible { Stages.Count: > 0 } && spot.Field.Name == nameof(Destructible.Data)) return Said.No("it says how many stages there are", $"Take the stages out with it: {ListRows.Clear} \"{holder}\".");
        if (copy is Cell { Flags: { } flags } && spot.Holder == copy && spot.Field.Name == nameof(Cell.Flags) && flags.HasFlag(Cell.Flag.IsInteriorCell))
            return Said.No("it is an indoor cell and would be an outdoor one", $"Take out the flags that you mean with {BulkEdit.RemoveFrom}.");
        var shown = ListRows.Find(run, Asked, Asked.Field, seen, out _)?.Value;   // as find and --set show it
        var lost = shown is ITranslatedStringGetter && ListCompare.TextMissing(shown);   // not of a text in a row or a part of it
        if (shown != null && !lost) shown = BulkEdit.AsStored(shown);
        var plain = shown == null || lost || FieldSet.KindOf(shown.GetType()) == null ? null : BulkEdit.Plain(shown);
        var said = lost ? "a text that isn't in the plugin's string files -> none" : plain == null ? "taken out" : $"{BulkEdit.Text(shown)} -> none";
        if (old is IFormLinkGetter link)
        {
            // a link that can go has no number at all then, and another one has the number 0
            if (link.FormKeyNullable == null || link.IsNull && !link.GetType().Name.Contains("Nullable")) return Said.Already;
            spot.Stored = Activator.CreateInstance(link.GetType());
        }
        else if (old == null || old is IList { Count: 0 } && !can) return Said.Already;
        else if (can) spot.Stored = null;
        else if (ListRows.HasRows(old.GetType()))
        {
            said = $"{ListRows.Rows(((IList)old).Count)} taken out";
            ((IList)old).Clear();
        }
        else return Said.No("the record always stores it", $"Give it another value with {BulkEdit.Set}, or leave it as it is.");
        return keep?.Invoke() ?? new(plain, null, said);
    }
}

/// <summary>--add-row, --remove-row and --move-row.</summary>
sealed class RowChange : FieldChange
{
    /// <summary>The path of the list.</summary>
    readonly string list;
    /// <summary>--add-row: the path of the row to copy; null for an empty row.</summary>
    readonly string? from;
    /// <summary>--move-row: the new place; null for the last one.</summary>
    readonly int? to;
    readonly string[] with;

    RowChange(BulkChange asked, List<PathPart> path, string list, string? from, int? to, string[] with) : base(asked, path[0].Name, ListRows.Shown(path)) => (this.list, this.from, this.to, this.with) = (list, from, to, with);

    public override string[] With => with;

    public override void Ready(EditRun run) => ListRows.RefuseMixed(run, Asked);

    /// <summary>In real plugins a copy of a row of these lost some of its bytes, or stood in another order than the rows beside it.</summary>
    static readonly string[] NotInFull = ["LCTN.AddedEnablePointReferences", "LCTN.MasterEnablePointReferences", "RACE.Subgraphs"];

    /// <summary>A list as the row options name it, with row 0 of each list that it is in; null when they can't change it.</summary>
    public static string? ListOf(BulkChange c, string sig)
    {
        var rec = FindWhere.Types.Value[sig].Class;
        if (FieldPath.Of(c.Field, rec, sig, c.Option, out _) is not { } path) return null;
        var list = string.Join(".", path.Select((p, i) => i < path.Count - 1 && p is { List: true, Picks: false, Single: false } ? p.Shown + "[0]" : p.Text));
        try { Read(new(ListRows.Add, list, ""), sig); }
        catch (EditRefusedException) { return null; }
        return (path.Count == 1 ? [sig] : FieldPath.TypesAt(rec, path[..^1]).Select(t => t.Name)).Any(t => Numbers.IsWhole(t, path[^1].Name)) ? null : list;
    }

    public static RowChange Read(BulkChange c, string sig)
    {
        var (path, name) = ListRows.PathOf(c, c.Field, sig);
        var its = path[^1];
        if (!its.List) throw new EditRefusedException($"{name} isn't a list.", $"{BulkEdit.Set} changes a single value, and {ListRows.Clear} takes a field out.");
        List<PathPart> whole = [.. path.SkipLast(1), new(its.Name, null, null, null) { Shown = its.Shown }];
        if (!FieldPath.TypesAt(FindWhere.Types.Value[sig].Class, whole).Any(ListRows.HasRows))
            throw new EditRefusedException($"{sig}'s {ListRows.Shown(whole)} always has the same rows, so none can be added, taken out or moved.", $"{BulkEdit.Set} changes what is in a row.");
        if (sig == "PACK" && its.Name == nameof(IPackageGetter.ProcedureTree))
            throw new EditRefusedException($"{name} is a tree: a row says how many of the rows after it belong to it, so {c.Option} would give the others another place in it.", "Change the procedures of a package in the Creation Kit.");
        if (NotInFull.Contains($"{sig}.{ListRows.Shown(whole)}"))
            throw new EditRefusedException($"{sig}'s {ListRows.Shown(whole)} is one of the few lists whose rows the library behind sf-mod-check doesn't read in full or writes in another order, so {c.Option} can't change it.", "Change it in the Creation Kit.");
        var (value, list) = (c.Value, ListRows.Shown(whole));
        int? to = null;
        if (c.Option == ListRows.Move && value != "last")
            to = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n
                : throw new EditRefusedException($"{c.Option} moves a row to a place, and \"{SafeText.OneLine(value)}\" isn't one.", $"Give the number that the row is to have, counted from 0, or last: {c.Option} \"{name[(sig.Length + 3)..]}=0\".");
        string? from = null;
        if (c.Option == ListRows.Add && value.Length > 0)
        {
            if (!value.StartsWith('[') || FieldPath.Read(from = c.Field + value, out _)?.Count != path.Count)
                throw new EditRefusedException($"{c.Option} copies a row of the same list, and \"{SafeText.OneLine(value)}\" isn't one.", $"Write its number in brackets, [last], or a value that only this row has: {c.Option} \"{list}=[0]\".");
        }
        return new(c, path, list, from, to, Numbers.With(sig, path));
    }

    public override Carried Apply(EditRun run, ChosenRecord rec, List<Field> fields)
    {
        // the row to copy comes from a second copy of the record, so the two rows share nothing: a number in one of them can change
        var its = ListRows.Change(run, rec, fields, Tops.ToHashSet(), null, (copy, seen) => Make(run, copy, seen, from == null ? null : run.Carry.Read(run.Sig, rec.Head, fields)));
        if (Asked.Option == ListRows.Add && from == null && its.Said.Refusal is { } why && (why is "it doesn't read as it should then" or ListRows.Others || why.StartsWith("Mutagen", StringComparison.Ordinal)))
            return Carried.No(Said.No("a row with nothing in it can't be stored there", CopyOne));
        return its;
    }

    string CopyOne => $"Copy a row that is like the new one, for example {ListRows.Add} \"{list}=[0]\", then change it with {BulkEdit.Set}.";

    Said Make(EditRun run, IMajorRecord copy, IMajorRecord seen, IMajorRecord? second)
    {
        if (ListRows.Find(run, Asked, Asked.Option == ListRows.Add ? list : Asked.Field, copy, out var why) is not { } spot) return Said.No(why!, ListRows.Look);
        if (Asked.Option == ListRows.Add) return AddOne(run, copy, seen, spot, second);
        var rows = (IList)spot.List!;
        var (at, its) = (spot.Row, rows[spot.Row]);
        var shown = ListRows.RowText(ListRows.Find(run, Asked, Asked.Field, seen, out _)?.Stored);
        if (Asked.Option == ListRows.Remove)
        {
            if (Numbers.Refuses(run, copy, spot, at) is { } used) return used;
            var keep = Numbers.Keep(copy, spot, rows);
            rows.RemoveAt(at);
            if (keep() is { } lost) return lost;
            if (rows.Count == 0 && ListRows.CanGo(run.Sig, spot)) spot.Field.SetValue(spot.Holder, null);
            return new(shown, null, $"row {at} taken out, {rows.Count} left: {shown}");
        }
        var place = to ?? rows.Count - 1;
        if (place >= rows.Count) return Said.No($"it has {ListRows.Rows(rows.Count)}, counted from 0, so there is no place {place}", ListRows.Look);
        var (low, high) = (Math.Min(at, place), Math.Max(at, place));
        if (Enumerable.Range(low, high - low + 1).All(i => Equals(rows[i], its))) return Said.Already;
        if (Numbers.Refuses(run, copy, spot, low) is { } named) return named;
        var after = Numbers.Keep(copy, spot, rows);
        rows.RemoveAt(at);
        rows.Insert(place, its);
        after();
        return new(at.ToString(CultureInfo.InvariantCulture), place.ToString(CultureInfo.InvariantCulture), $"row {at} is row {place} now: {shown}");
    }

    Said AddOne(EditRun run, IMajorRecord copy, IMajorRecord seen, FieldSpot spot, IMajorRecord? second)
    {
        if (!ListRows.HasRows(spot.Declared)) return Said.No("it is one value here and no list", ListRows.Look);
        var rows = (IList)(spot.Stored ??= Activator.CreateInstance(spot.Declared))!;
        if (Numbers.Refuses(run, copy, spot, null) is { } no) return no;
        if (rows.Count >= Numbers.Most(run.Sig, spot))
            return Said.No($"it has {rows.Count} rows, and the plugin stores their number in one byte, which holds no higher number", spot.Holder is IMajorRecordGetter ? "Put the new entry in a second leveled list, and name that list in a row of this one." : $"Take a row out first with {ListRows.Remove}.");
        object? row, shown = null;
        string what = "empty";
        if (second != null)
        {
            if (ListRows.Find(run, Asked, from!, second, out var why) is not { } source) return Said.No(why!, ListRows.Look);
            (row, what, shown) = (((IList)source.List!)[source.Row], $"a copy of row {source.Row}", ListRows.Find(run, Asked, from!, seen, out _)?.Stored);
        }
        else if ((row = Empty(FieldPath.EntryType(spot.Field.PropertyType))) == null) return Said.No("a row of it can be of several kinds, and nothing says which", CopyOne);
        else if (HasText(row)) run.RefuseTexts?.Invoke();
        var keep = Numbers.Keep(copy, spot, rows);
        rows.Add(row);
        keep();
        if (run.Tables != null && shown != null && ListRows.Find(run, Asked, from!, seen, out _) is { List: IList theirs } there)
        {
            // the row for the report has its new numbers too
            var follow = Numbers.Keep(seen, there, theirs);
            theirs.Add(shown);
            follow();
            row = shown;
        }
        var text = ListRows.RowText(row);
        return new(null, text, $"row {rows.Count - 1} added, {what}: {text}{Numbers.Twice(spot, rows)}");
    }

    /// <summary>A row with nothing in it; null when it can be of several kinds.</summary>
    internal static object? Empty(Type t) =>
        typeof(IFormLinkGetter).IsAssignableFrom(t) ? Activator.CreateInstance(typeof(FormLink<>).MakeGenericType(t.GetGenericArguments()))
        : t == typeof(string) ? ""
        : t == typeof(Condition) ? new ConditionFloat { Data = new GetWantBlockingConditionData() }   // function 0, compared with 0
        : t.IsAbstract || t.IsInterface ? null : Activator.CreateInstance(t);

    /// <summary>Whether a new row has a text that the game translates: a localized plugin would need a number for it.</summary>
    internal static bool HasText(object? row) => row is ITranslatedStringGetter || row?.GetType() is { Namespace: "Mutagen.Bethesda.Starfield" } t && FieldCompare.NestedProperties(t).Any(p => HasText(p.GetValue(row)));
}

/// <summary>What names a row by its number, or says how many there are, in a place that Mutagen doesn't change with the list. Which numbers do was read
/// off every whole number in Mutagen's records, and off what each one is in Starfield.esm, ShatteredSpace.esm and 156 mods (2026-12-29).</summary>
static class Numbers
{
    static bool IsStages(FieldSpot spot) => spot.Holder is Destructible && spot.Field.Name == nameof(Destructible.Stages);

    /// <summary>How many rows a list can have. A leveled list (LLCT) and the stages of a destructible object (DEST) have the number in one byte.</summary>
    public static int Most(string sig, FieldSpot spot) => IsStages(spot) || sig is "LVLI" or "LVLN" or "LVLB" or "LVLP" or "LVSC" && spot.Field.Name == "Entries" ? byte.MaxValue : int.MaxValue;

    const string Ship = "a ship's parts and their colors are two lists, with a row for each part in both, and each part has a number", Display = "a display case has two lists that go together, Items and DCED",
        Water = "CellWaterHeightLocations and WaterHeights go together, row for row", Unknown = "each row has a number of its own, and what goes by it isn't known", Shown = "it has a number for each row of Resources",
        Counted = "the record says in another field how many rows it has";

    /// <summary>Lists that stay as they are, by the record or the part that they are in, each with what goes by the places or the number of its rows.</summary>
    static readonly Dictionary<string, string> Whole = new()
    {
        ["BlueprintComponent.Items"] = Ship, ["BlueprintComponent.BODSRows"] = Ship, ["DisplayCaseComponent.Items"] = Display, ["DisplayCaseComponent.DCED"] = Display,
        ["WRLD.CellWaterHeightLocations"] = Water, ["WRLD.WaterHeights"] = Water, ["CELL.XCLAs"] = Unknown, ["LGDI.HNAM"] = Unknown, ["LGDI.LnamEntries"] = Unknown,
        ["FACT.Ranks"] = "each rank has a number, and other records name it by that", ["STMP.Nodes"] = "each node has a number, and other records name it by that", ["STMP.ParentNodes"] = "each node has a number, and other records name it by that",
        ["SCCO.Scenes"] = Unknown, ["SCCO.XNAMs"] = Unknown, ["MGEF.CounterEffects"] = Counted, ["WKMF.Items"] = Counted, ["ALCH.ComponentDisplayIndices"] = Shown, ["KEYM.ComponentDisplayIndices"] = Shown,
    };

    /// <summary>Two lists of one record or part that have as many rows wherever both have any, in all of the game's own files.</summary>
    static readonly (string One, string Other)[] Pairs = [("MarkerParameters", "MarkerFiles"), ("Properties", "Properties2"), ("Stages", "Resistances"), ("Resources", "ComponentDisplayIndices")];

    static string Key(string sig, FieldSpot spot) => $"{(spot.Holder is IMajorRecordGetter ? sig : spot.Holder.GetType().Name)}.{spot.Field.Name}";

    /// <summary>Whether a list is one that stays as it is.</summary>
    /// <param name="holder">the record's signature, or the name of the type that holds the list</param>
    public static bool IsWhole(string holder, string list) => Whole.ContainsKey($"{holder}.{list}");

    public static Said? RefusesWhole(string sig, FieldSpot spot) => Whole.TryGetValue(Key(sig, spot), out var why) ? Said.No(why, "Change it in the Creation Kit.") : null;

    /// <summary>The list that goes with this one, row for row or by the numbers of its rows, or null.</summary>
    public static string? Partner(string sig, FieldSpot spot) =>
        Pairs.Append((One: nameof(FormList.Items), Other: sig == FormListFix.List ? nameof(FormList.ConditionalEntries) : "")).Select(p => spot.Field.Name == p.One ? p.Other : spot.Field.Name == p.Other ? p.One : null)
            .FirstOrDefault(p => p != null && spot.Holder.GetType().GetProperty(p) != null);

    public const string Scripts = "VirtualMachineAdapter";

    /// <summary>Why the rows of a list can't be another record's, or null, beside what Refuses says.</summary>
    public static Said? RefusesCopy(IMajorRecord copy, FieldSpot spot)
    {
        if (copy is Scene && spot.Field.Name == nameof(Scene.Actions)) return Said.No("the actions name the scene's phases by their numbers, and LastActionIndex is the highest of their own numbers", "Change them in the Creation Kit.");
        if (copy is Quest { VirtualMachineAdapter: { } scripts } && spot.Holder == copy && spot.Field.Name == nameof(Quest.Aliases) && AliasNamed(scripts, copy.FormKey) is { } names)
            return Said.No($"{names} by its number, and that can be another alias or none then", "Copy them in the Creation Kit.");
        return copy is Quest && spot.Field.Name == nameof(Quest.Stages) || copy is Perk && spot.Field.Name == nameof(Perk.Ranks) || copy is TerminalMenu && spot.Field.Name == nameof(TerminalMenu.MenuItems)
            ? Named(copy).Select(f => Said.No($"a script fragment names {f.Names}", $"Take the fragment out first: {ListRows.Remove} \"{f.Path}\".")).FirstOrDefault() : null;
    }

    /// <summary>What names an alias of this quest in these scripts, a script on the alias or a setting, or null. Both hold the quest and the alias's number.</summary>
    public static string? AliasNamed(object scripts, FormKey quest)
    {
        if (scripts is IQuestAdapterGetter { Aliases: var on } && on.FirstOrDefault(a => a.Property.Object.FormKey == quest) is { } first) return $"a script on alias {first.Property.Alias} names it";
        return CopyField.Inside(Scripts, scripts).Select(p => p.Value).OfType<IScriptObjectPropertyGetter>().FirstOrDefault(p => p.Alias >= 0 && p.Object.FormKey == quest) is { } its
            ? $"a script's setting{(its.Name is { Length: > 0 } name ? $" {SafeText.OneLine(name)}" : "")} names alias {its.Alias}" : null;
    }

    /// <summary>The script fragments that name a row of their record: the path of each, what it names, and whether that row is there.</summary>
    public static IEnumerable<(string Path, string Names, bool There)> Named(IMajorRecordGetter r) => r switch
    {
        IQuestGetter q => (q.VirtualMachineAdapter?.Fragments ?? []).Select((f, i) => ($"{Scripts}.Fragments[{i}]", $"log entry {f.StageIndex} of stage {f.Stage}", q.Stages.Any(s => s.Index == f.Stage && f.StageIndex < s.LogEntries.Count))),
        IPerkGetter p => (p.VirtualMachineAdapter?.ScriptFragments?.Fragments ?? []).Select((f, i) => ($"{Scripts}.ScriptFragments.Fragments[{i}]", $"the effect with PerkEntryID {f.Index}", p.Ranks.Any(x => x.Effects.Any(e => e.PerkEntryID == f.Index)))),
        ITerminalMenuGetter m => (m.VirtualMachineAdapter?.ScriptFragments?.Fragments ?? []).Select((f, i) => ($"{Scripts}.ScriptFragments.Fragments[{i}]", $"the item with ID {f.FragmentIndex}", m.MenuItems?.Any(x => x.ID == f.FragmentIndex) == true)),
        ISceneGetter s => (s.VirtualMachineAdapter?.ScriptFragments?.PhaseFragments ?? []).Select((f, i) => ($"{Scripts}.ScriptFragments.PhaseFragments[{i}]", $"phase {f.Index}", f.Index < (s.Phases?.Count ?? 0))),
        _ => [],
    };

    /// <summary>What a new number of a row leaves wrong elsewhere in the record, with the next step, or null: a script fragment that names no row any more.
    /// It is asked once all options of a run are done, so the row and what names it can change together.</summary>
    public static (string Why, string Fix)? Lost(IMajorRecordGetter before, IMajorRecordGetter now)
    {
        var had = Named(before).Where(f => !f.There).Select(f => f.Names).ToHashSet();
        if (Named(now).FirstOrDefault(f => !f.There && !had.Contains(f.Names)) is { Path: { } path, Names: var names })
        {
            var number = now switch { IQuestGetter => nameof(QuestScriptFragment.Stage), ITerminalMenuGetter => "FragmentIndex", _ => "Index" };
            return ($"a script fragment names {names}, and the record has none then", $"Give the fragment the new number in the same run: {BulkEdit.Set} \"{path}.{number}=<number>\".");
        }
        return null;
    }

    /// <summary>Why one option can't give an alias a new ID, with the next step, or null: an alias that the quest had keeps its own, also when another one would get that ID.
    /// A new row can have one. It begins as a copy, at the end of the list, so of two rows with one ID the first is the old one.</summary>
    public static (string Why, string Fix)? OldAlias(IMajorRecordGetter first, IMajorRecordGetter before, IMajorRecordGetter now)
    {
        static List<string?> Ids(IMajorRecordGetter r) => r is IQuestGetter q ? q.Aliases.Select(QuestMerge.KeyOf).ToList() : [];
        var (had, old, made) = (Ids(first), Ids(before), Ids(now));
        return old.Where((id, i) => id != made.ElementAtOrDefault(i) && old.IndexOf(id) == i && had.Contains(id)).FirstOrDefault() is { } its
            ? ($"scripts and conditions name {its} by its ID, and it would have another one", "Leave its ID as it is, or change it in the Creation Kit.") : null;
    }

    /// <summary>The other fields of a record that change with the rows of a list.</summary>
    public static string[] With(string sig, List<PathPart> path) => (sig, path[^1].Name) switch
    {
        (FormListFix.List, nameof(FormList.Items)) => [nameof(FormList.ConditionalEntries)],
        ("QUST", nameof(QuestStage.LogEntries)) => [nameof(Quest.VirtualMachineAdapter)],
        _ => [],
    };

    /// <summary>Why the rows of a list can't change, or null.</summary>
    /// <param name="first">the first row that goes or gets another number; null for a new last row</param>
    public static Said? Refuses(EditRun run, IMajorRecord copy, FieldSpot spot, int? first)
    {
        if (RefusesWhole(run.Sig, spot) is { } whole) return whole;
        foreach (var (one, two) in Pairs)
            if ((spot.Field.Name == one ? two : spot.Field.Name == two ? one : null) is { } other && spot.Holder.GetType().GetProperty(other)?.GetValue(spot.Holder) is IList { Count: > 0 })
                return Said.No($"{other} has rows too, and in the game's own files the two lists have as many rows as each other", "Change both in the Creation Kit.");
        if (first is not { } from || copy is not Scene || spot.Field.Name != nameof(Scene.Phases)) return null;
        // which phase an action belongs in then is a choice. The scenes of other plugins that name one aren't known here
        var others = run.Records.Where(r => r.Sig == "SCEN" && (r.Flags & 0x20) == 0).Select(r => (IMajorRecordGetter)run.Carry.Read(r.Sig, run.Input.AsSpan((int)r.Offset, 24).ToArray(), Subrecords.Parse(PluginEdit.Body(run.Input, r), out _))).Where(s => s.FormKey != copy.FormKey);
        return others.Prepend(copy).Cast<ISceneGetter>().SelectMany(s => PhasesNamed(s, copy.FormKey)).FirstOrDefault(n => n.Phase >= from) is { Who: { } who } its
            ? Said.No($"{who} names phase {its.Phase} by its number, and that would be another phase or none then", "Change the phases in the Creation Kit.") : null;
    }

    /// <summary>What names a phase of a scene by its number: an action, a script fragment, and a start of the scene, in itself or in another scene.</summary>
    static IEnumerable<(string Who, long Phase)> PhasesNamed(ISceneGetter s, FormKey of)
    {
        var by = s.EditorID ?? s.FormKey.ToString();
        if (s.FormKey == of)
        {
            foreach (var a in s.Actions ?? []) yield return ("an action of the scene", Math.Max(a.StartPhase, a.EndPhase));
            foreach (var f in s.VirtualMachineAdapter?.ScriptFragments?.PhaseFragments ?? []) yield return ("a script fragment of the scene", f.Index);
        }
        foreach (var a in s.Actions ?? [])
            if (a is IStartSceneActionGetter { StartScenes: { } starts })
                foreach (var x in starts)
                {
                    if (x.LCEPScene.FormKey == of) yield return ($"a start of the scene in {by}", x.INTTPhaseIndex);
                    if (x.STSCScene.FormKey == of && x.ACTVPhaseIndex is { } active) yield return ($"a start of the scene in {by}", active);
                }
            else if (a is IPlayerDialogueSceneActionGetter { DialogueList: { } items })
                foreach (var x in items)
                    if (x.PhaseIndex is { } phase && (x.StartScene.FormKeyNullable ?? s.FormKey) == of) yield return ($"a choice of the player in {by}", phase);
    }

    static int PlaceOf(IEnumerable? rows, object row) => rows?.Cast<object>().ToList().FindIndex(r => ReferenceEquals(r, row)) ?? -1;

    /// <summary>Called before the rows of a list change. The function that it returns puts the numbers right that name or count them, each by the row that it named before,
    /// and says why that can't be done when such a row is gone.</summary>
    public static Func<Said?> Keep(IMajorRecord copy, FieldSpot spot, IList rows)
    {
        // a row's own number, which is its place: rows that had another one before keep it
        Action Own(Func<object, IEnumerable<int>> get, Action<object, int> set)
        {
            var was = rows.Cast<object>().ToList();
            var odd = was.Where((r, i) => get(r).Any(n => n != i)).ToHashSet(ReferenceEqualityComparer.Instance);
            return () => { for (int i = 0; i < rows.Count; i++) if (!odd.Contains(rows[i]!)) set(rows[i]!, i); };
        }
        if (IsStages(spot))
        {
            var holder = (Destructible)spot.Holder;
            var own = Own(r => [((DestructionStage)r).Index], (r, i) => ((DestructionStage)r).Index = (byte)i);
            return () =>
            {
                own();
                if (rows.Count > 0) holder.Data ??= new();
                if (holder.Data is { } data) data.DESTCount = (byte)rows.Count;
                return null;
            };
        }
        if (copy is FormList list && spot.Field.Name == nameof(FormList.Items))
        {
            // the conditions of the entries, each with the number of its entry
            var its = list.ConditionalEntries.Select(c => (Entry: c, Row: (c.Index ?? 0) < rows.Count ? rows[(int)(c.Index ?? 0)] : null)).Where(c => c.Row != null).ToList();
            return () =>
            {
                foreach (var (entry, row) in its)
                    if (PlaceOf(rows, row!) is >= 0 and var at) entry.Index = (uint)at;
                    else list.ConditionalEntries.Remove(entry);
                return null;
            };
        }
        if (spot.Holder == copy && spot.Field.Name == "ObjectTemplates")
        {
            // a template names its parent by the parent's place, and -1 is none
            var parent = FieldPath.EntryType(spot.Field.PropertyType).GetProperty("AddonIndex")!;
            var its = rows.Cast<object>().Select(r => (Row: r, Parent: (short)parent.GetValue(r)! is >= 0 and var at && at < rows.Count ? rows[at] : null)).Where(r => r.Parent != null).ToList();
            var was = rows.Cast<object>().ToList();
            return () =>
            {
                foreach (var (row, of) in its)
                    if (PlaceOf(rows, row) is >= 0 and var here)
                        if (PlaceOf(rows, of!) is >= 0 and var at) parent.SetValue(row, (short)at);
                        else return Said.No("another template names it as its parent", $"That is row {PlaceOf(was, row)}. Give it another parent first, for example {BulkEdit.Set} \"ObjectTemplates[{PlaceOf(was, row)}].ParentCombinationIndex=-1\" for none.");
                return null;
            };
        }
        var ranks = copy is Perk perk && spot.Field.Name == nameof(Perk.Ranks) && spot.Holder == copy
            ? Own(r => ((PerkRank)r).Effects.Select(e => (int)e.Rank), (r, i) => { foreach (var e in ((PerkRank)r).Effects) e.Rank = (byte)i; }) : null;
        var fragments = Fragments(copy);
        return () =>
        {
            ranks?.Invoke();
            foreach (var (path, names, place, set) in fragments)
                if (place() is >= 0 and var at) set?.Invoke(at);
                else return Said.No($"a script fragment names {names}", $"Take the fragment out first: {ListRows.Remove} \"{path}\".");
            return null;
        };
    }

    /// <summary>The script fragments that go by a row of the record, each with its path, what it names, the place of that row now (-1 when it is gone) and how to
    /// change the number. A quest's fragment has the place of a log entry; a perk's and a terminal menu's have the ID of an effect or an item.</summary>
    static List<(string Path, string Names, Func<int> Place, Action<int>? Set)> Fragments(IMajorRecord copy)
    {
        var all = new List<(string, string, Func<int>, Action<int>?)>();
        if (copy is Quest { VirtualMachineAdapter.Fragments: { } inQuest } quest)
            foreach (var (f, i) in inQuest.Select((f, i) => (f, i)))
                if (quest.Stages.FirstOrDefault(s => s.Index == f.Stage) is { } stage && stage.LogEntries.ElementAtOrDefault(f.StageIndex) is { } entry)
                    all.Add(($"VirtualMachineAdapter.Fragments[{i}]", $"log entry {f.StageIndex} of stage {f.Stage}", () => PlaceOf(quest.Stages, stage) < 0 ? -1 : PlaceOf(stage.LogEntries, entry), at => f.StageIndex = at));
        if (copy is Perk { VirtualMachineAdapter.ScriptFragments.Fragments: { } inPerk } perk)
            foreach (var (f, i) in inPerk.Select((f, i) => (f, i)))
                ById(i, $"the effect with PerkEntryID {f.Index}", () => perk.Ranks.Sum(r => r.Effects.Count(e => e.PerkEntryID == f.Index)));
        if (copy is TerminalMenu { VirtualMachineAdapter.ScriptFragments.Fragments: { } inMenu } menu)
            foreach (var (f, i) in inMenu.Select((f, i) => (f, i)))
                ById(i, $"the item with ID {f.FragmentIndex}", () => menu.MenuItems?.Count(m => m.ID == f.FragmentIndex) ?? 0);
        return all;

        // where several rows have the ID, which one the fragment means isn't known, so none of them may go
        void ById(int i, string names, Func<int> count)
        {
            var before = count();
            all.Add(($"VirtualMachineAdapter.ScriptFragments.Fragments[{i}]", names, () => count() < before ? -1 : 0, null));
        }
    }

    /// <summary>What the report says of a new last row that has the number of another one, because other data can name such a row by it.</summary>
    public static string Twice(FieldSpot spot, IList rows)
    {
        static (string Name, object Value)? IdOf(object? row) =>
            new[] { "ID", "Index", "PerkEntryID", "RunOnTabIndex", "MUID", "WEMFile" }.Select(n => (Name: n, Value: row?.GetType().GetProperty(n)?.GetValue(row))).Where(x => x.Value != null).Select(x => ((string, object)?)(x.Name, x.Value!)).FirstOrDefault();
        if (rows[^1] is PerkRank { Effects.Count: > 0 }) return $". Its effects have the same PerkEntryID as the ones it was copied from, and a script fragment goes by that: give them others with {BulkEdit.Set}";
        if (IdOf(rows[^1]) is not { } id || Enumerable.Range(0, rows.Count - 1).FirstOrDefault(i => id.Equals(IdOf(rows[i])), -1) is not (>= 0 and var other)) return "";
        return $". Its {id.Name} is {id.Value}, as in row {other}: give it another one with {BulkEdit.Set}" + (spot.Holder is Scene && spot.Field.Name == nameof(Scene.Actions) ? ", and give the scene's LastActionIndex the highest one" : "");
    }
}
