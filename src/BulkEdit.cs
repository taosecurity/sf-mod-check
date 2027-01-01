// `edit --type <SIG> [--where "<filter>"]... --set "<field>=<value>" | --add-to "<list>=<record>" | --remove-from "<list>=<record>"`:
// (a set of flags is such a list too: --add-to "Flags=<flag>")
// one change to every record of a type that the plugin holds and that matches the filters.
// Fields have the names `find --where` uses, and the records are found with its search (FindWhere), so a list made with
// `find --plugin` shows what an edit would touch.
// Mutagen says what a field holds but not where. So the place of a value is found by trying: in a small plugin made of the
// records, the bytes that equal the old value are changed, and the place is right when Mutagen then reads just that field
// with just that change. A list is one of a few whose fields are known (Lists). What can't be shown to be right is refused.
// Since 0.42.0 every other change goes through Mutagen's own copy of the record and Carry.cs (FieldChange).
// The options work in the order they are given in. Problem is the second reader for the new file.
using System.Globalization;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One --set, --add-to or --remove-from: the field as named, and the value or record.</summary>
public sealed record BulkChange(string Option, string Field, string Value)
{
    /// <summary>The field as a path (FieldPath.Read).</summary>
    internal List<PathPart> Path => FieldPath.Read(Field, out _) ?? [];
    /// <summary>--set with a sign before the = (ValueMath): the sign, and what --round, --min and --max say after it.</summary>
    public char? Sign { get; init; }
    public string? Round { get; init; }
    public string? Min { get; init; }
    public string? Max { get; init; }

    /// <summary>Splits "field=value" at the first = outside brackets, or takes the whole text as the path for an option without a value. Null, with why, when it isn't one.</summary>
    public static BulkChange? Parse(string option, string text, out string why)
    {
        why = "";
        var (form, needs, row) = BulkEdit.FormOf(option);
        var at = FieldPath.EndOf(text);
        var example = $"{option} {BulkEdit.ExampleOf(option)}";
        var field = (at < 0 ? text : text[..at]).Trim();
        char? sign = option == BulkEdit.Set && at > 0 && field.Length > 1 && ValueMath.Signs.Contains(field[^1]) ? field[^1] : null;
        if (sign != null) field = field[..^1].TrimEnd();
        var said = SafeText.OneLine(text);
        var path = FieldPath.Read(field, out _);
        if (path == null || at < 0 && needs == true || at >= 0 && needs == false || row is { } picks && path[^1].Picks != picks || option == BulkEdit.SetRaw && path is not [{ Name.Length: 4, Member: null, Last: false }])
            why = $"{option} needs {form}, for example {example}, not \"{said}\".";
        else if (at >= 0 && text[(at + 1)..].Trim().Length == 0)
            why = $"{option} \"{said}\" has nothing after the =. {(option == BulkEdit.Set ? "A value can't be emptied" : option is BulkEdit.AddTo or BulkEdit.RemoveFrom ? "Name the record or the flag" : $"It needs {form}")}, for example: {example}.";
        if (why != "") return null;
        var value = at < 0 ? "" : text[(at + 1)..];
        return new(option, field, at > 0 && text[at - 1] == ' ' && value[0] == ' ' ? value[1..] : value) { Sign = sign };   // "Name = Big cup", as in --where
    }
}

/// <summary>What the bulk edits of a run change, and in which records.</summary>
public sealed class BulkPlan
{
    public string? Type;
    public List<string> Where = [];
    public List<BulkChange> Changes = [];
    /// <summary>`--import-table`: the file, or null.</summary>
    public string? Table;
    /// <summary>The same table once it was compared with the plugin (the second half of --as-overrides).</summary>
    internal TableImport? Cells;
    /// <summary>`--remove-chosen`: the chosen records go.</summary>
    public bool RemoveChosen;
    /// <summary>Whether it says what to do with the chosen records.</summary>
    internal bool Asks => Changes.Count > 0 || Table != null || RemoveChosen;
    /// <summary>`--preview`: say what would change and write nothing.</summary>
    public bool Preview;
    /// <summary>`--as-overrides`: the new file holds only the changed records, as overrides.</summary>
    public bool Overrides;
    /// <summary>The records to change, when they are chosen already (the second half of --as-overrides).</summary>
    internal IReadOnlyCollection<FormKey>? Only;
    /// <summary>(--unlink-injected) Fields of this type that hold one optional link and no more: Mutagen's name and the field's type. --remove-from takes such a field out.</summary>
    internal List<(string Name, string Field)> Single = [];
}

sealed class BulkEdit
{
    public const string Set = "--set", SetRaw = "--set-raw", AddTo = "--add-to", RemoveFrom = "--remove-from", Type = "--type", Where = "--where", Preview = "--preview", Overrides = "--as-overrides";
    /// <summary>The options that make a bulk edit.</summary>
    internal static readonly string[] Options = [Set, SetRaw, .. ListRows.Options, CopyField.Option, AddTo, RemoveFrom];
    internal static string ExampleOf(string option) => option switch
    {
        Set => "\"Weight=2.5\"",
        SetRaw => "\"MDOB=01 08 00 00\"",
        ListRows.Clear => "\"SharedDialog\"",
        ListRows.Add => "\"ConstructableComponents=[last]\"",
        ListRows.Remove => "\"Entries[3]\"",
        ListRows.Move => "\"Conditions[3]=0\"",
        CopyField.Option => "\"VirtualMachineAdapter=MyMod_Door01\"",
        _ => "\"Keywords=MyMod_Keyword\"",
    };
    /// <summary>How an option is written, whether it needs an = (null: with or without), and whether its path must end in a row (null: either way).</summary>
    internal static (string Form, bool? NeedsValue, bool? Row) FormOf(string option) => option switch
    {
        Set => ("<field>=<value>", true, null),
        SetRaw => ("<subrecord>=<hex>", true, null),
        ListRows.Clear => ("<field>", false, false),
        ListRows.Add => ("<list> or <list>=<row>", null, false),
        ListRows.Remove => ("<list>[<row>]", false, true),
        ListRows.Move => ("<list>[<row>]=<place>", true, true),
        CopyField.Option => ("<field>=<record>", true, null),
        _ => ("<list>=<record or flag>", true, null),
    };

    /// <summary>The types whose records stand in the group of another record, or have such a group that the place in it depends on. A plugin with one group
    /// can't hold them, so Mutagen reads each alone (ReadBack), and --unlink-injected leaves them as they are.</summary>
    internal static readonly HashSet<string> InGroups = [.. Clean.RefSigs, "CELL", "WRLD", "NAVM", "NAVI", "DIAL", "INFO", "SCEN", "DLBR"];

    /// <summary>The types of two groups: the outdoor cells of a sub-block, and the temporary objects of a cell.</summary>
    const int ExteriorSubBlock = 5, TemporaryGroup = 9;

    /// <summary>A list of links that can be changed, and how it is stored: the list's field, the field with the count right before it, and whether each
    /// entry has a field of its own. Each was compared with Mutagen in every record of Starfield.esm.</summary>
    sealed record ListField(string Name, string Field, string? Count, bool OneEach, string Types);

    static readonly ListField[] Lists =
    [
        new("Keywords", "KWDA", "KSIZ", false, "ACTI ALCH AMMO ARMO ARTO BMMO BOOK CAMS CONT DOOR FLOR FURN IDLM IRES KEYM LCTN LIGH MGEF MISC MSTT NPC_ PKIN RACE SOUN SPCH SPEL STDT STND TERM WEAP WTHR"),
        new("AttachParentSlots", "APPR", null, false, "ARMO CONT FLOR NPC_ WEAP"),
        new("ForcedLocations", "FTYP", null, false, "ACTI CONT DOOR FURN NPC_ PKIN STAT TERM"),
        new("Items", "INAM", null, false, "OTFT"),
        new("Items", FormListFix.Entry, null, true, FormListFix.List),
        new("AdditionalRaces", "MODL", null, true, "ARMA"),
        new("HeadParts", "PNAM", null, true, "NPC_"),
        new("ActorEffect", "SPLO", null, true, "NPC_ RACE"),
        new("Packages", "PKID", null, true, "NPC_"),
    ];

    /// <summary>Whether an entry of this list can be taken out.</summary>
    internal static bool Shortens(string type, string list) => Lists.Any(l => l.Name == list && l.Types.Split(' ').Contains(type));

    /// <summary>The stored field that holds the entries of this list, or null.</summary>
    internal static string? StoredIn(string type, string list) => Lists.FirstOrDefault(l => l.Name == list && l.Types.Split(' ').Contains(type))?.Field;

    /// <summary>One option as read: the field, its list (null for --set, and for a flag to add or take out), and the record a link names.</summary>
    sealed record Item(BulkChange Change, FindWhere.Filter Field, ListField? List)
    {
        /// <summary>For a change that goes through Carry; Field has only the name then.</summary>
        public FieldChange? By { get; init; }
        public static Item Of(FieldChange by) => new(by.Asked, new() { Text = by.Shown, Path = [by.Shown], Op = FindWhere.Op.Exists, OpText = "" }, null) { By = by };
        public (FormKey Key, string? Sig, string? EditorId, uint Number)? Target { get; set; }
        public string Top => Field.Path[0];
        public string TargetShown => Target is { } t ? $"{(t.EditorId is { } name ? SafeText.OneLine(name) + " " : "")}[{SafeText.OneLine(t.Key.ToString())}]" : "";
    }

    /// <summary>New bytes for a part of a field, or a whole field (At null).</summary>
    readonly record struct Write(int Field, int? At, byte[] Bytes);

    /// <summary>A record that is looked at: its fields, what Mutagen reads, and what changes.</summary>
    sealed class Work(RawRecord rec, FormKey key, string? editorId, List<(string Type, byte[] Data)> fields, IMajorRecordGetter old)
    {
        public RawRecord Rec => rec;
        public FormKey Key => key;
        /// <summary>The record's fields after the options so far, and what Mutagen reads in them.</summary>
        public List<(string Type, byte[] Data)> Fields { get; set; } = fields;
        public IMajorRecordGetter Old { get; set; } = old;
        /// <summary>The fields after the option that is being made, until Settle takes them.</summary>
        public List<(string Type, byte[] Data)>? Next { get; set; }
        /// <summary>Whether an option changed it. Its bytes can be new where Mutagen reads the same (--set-raw).</summary>
        public bool Changed => Due.Count + DueLists.Count + Carried.Count > 0 || Fields != fields;
        /// <summary>What Mutagen reads in the input.</summary>
        public IMajorRecordGetter First => old;
        public string? EditorId => editorId;
        public string Shown => CopyRecords.Shown(rec.Sig, EditorId, key);
        /// <summary>The flags in the record's header.</summary>
        public uint Flags { get; set; } = rec.Flags;
        /// <summary>--set: what each field reads after it.</summary>
        public List<(Item Item, object Value)> Due { get; } = [];
        public List<Write> Writes { get; } = [];
        /// <summary>The fields that a FieldChange may have changed, by Mutagen's names.</summary>
        public HashSet<string> Carried { get; } = [];
        /// <summary>The types of stored fields that the record may have fewer of than before.</summary>
        public HashSet<string> Fewer { get; } = [];
        /// <summary>--add-to and --remove-from: each list's entries after it.</summary>
        public Dictionary<string, (Item Item, List<FormKey> Entries)> DueLists { get; } = [];
        /// <summary>The whole record after the edits; null when nothing changes.</summary>
        public byte[]? Body { get; set; }
    }

    readonly byte[] input;
    /// <summary>--as-overrides from a localized plugin: the records are read as the new plugin will hold them, with their texts.</summary>
    readonly bool withTexts;
    readonly IdMap ids;
    readonly BulkPlan plan;
    readonly List<RawRecord> records;
    readonly IReadOnlyList<string> masters;
    readonly Func<string, string?> masterPath;
    readonly Func<string, Style?> masterStyle;
    readonly BinaryReadParameters read;
    readonly int headerSize;
    readonly Action refuseLocalized;
    readonly string sig;
    readonly List<Item> items = [];
    readonly List<Work> work = [];
    readonly Dictionary<long, Work> changed = [];
    readonly EditRun run;

    public List<EditChange> Changes { get; } = [];
    /// <summary>--import-table, or null.</summary>
    public TableImport? Table { get; private set; }
    /// <summary>How many records change, and how many were chosen and have it so already.</summary>
    public (int Changed, int Same) Count => (changed.Count, work.Count(w => !w.Changed && !Lacks(w)) + (Table?.Unchanged ?? 0));
    /// <summary>Whether a value was to be worked out from a field that the record hasn't got.</summary>
    bool Lacks(Work w) => items.Any(i => i.By is ValueMath m && m.Without.Contains(w.Key));
    public IEnumerable<FormKey> ChangedKeys => changed.Values.Select(w => w.Key);
    /// <summary>The files that hold the records new links name.</summary>
    public IEnumerable<(string File, string Option)> Needs => items.Where(i => i.Target?.Sig != null).Select(i => (i.Target!.Value.Key.ModKey.FileName.String, i.Change.Option))
        .Concat(items.Where(i => i.By != null).SelectMany(i => i.By!.Named.Select(k => (k.ModKey.FileName.String, i.Change.Option))));
    /// <summary>The same options with each record named by its FormKey, which means the same in every plugin.</summary>
    public List<BulkChange> ByFormKey => items.Select(i => i.By?.ByFormKey ?? (i.Target is { } t ? i.Change with { Value = t.Key.ToString() } : i.Change)).ToList();
    /// <summary>The texts that the game translates and that were typed, each with its record: in a plugin of overrides they aren't the input's own.</summary>
    public List<(FormKey Key, string Text)> Typed { get; } = [];
    /// <summary>How many of the new texts Windows-1252 can't hold.</summary>
    public int AsUtf8 { get; private set; }
    /// <summary>The same for the paths of files.</summary>
    public int PathsAsUtf8 { get; private set; }

    /// <summary>What the fields hold where that isn't quite what was typed, one line for each option.</summary>
    public List<string> Notes { get; } = [];
    void Note(Said said) { if (said.Note is { } note && !Notes.Contains(note)) Notes.Add(note); }

    /// <summary>What --set-raw can't promise; null when the run has none.</summary>
    public string? RawWarning => Changes.Where(c => "--" + c.Edit == SetRaw).Select(c => c.Bulk!.Value.Field).Distinct().ToList() is { Count: > 0 } its
        ? $"sf-mod-check can't tell what the bytes that {SetRaw} put into {string.Join(", ", its)} mean. Look at the record with `sf-mod-check find <record> --full` and test the plugin in the game." : null;

    string Self => SafeText.OneLine(ids.Self);

    BulkEdit(byte[] input, int headerSize, IReadOnlyList<string> masters, IdMap ids, BulkPlan plan, List<RawRecord> records, Action refuseLocalized, Func<string, string?> masterPath, Func<string, Style?> masterStyle)
    {
        (this.input, this.headerSize, this.masters, this.ids, this.plan, this.records, this.refuseLocalized, this.masterPath, this.masterStyle) = (input, headerSize, masters, ids, plan, records, refuseLocalized, masterPath, masterStyle);
        sig = plan.Type!.Trim().ToUpperInvariant();
        withTexts = plan.Overrides && OwnTexts.Needed(input);
        read = new() { MasterFlagsLookup = PluginEdit.MutagenStyles(masters, masterStyle) };
        run = new(sig, new(ids, masters, masterStyle, records), input, records, ids, masterPath, masterStyle, withTexts ? null : refuseLocalized) { Asked = plan.Changes, Overrides = plan.Overrides };
    }

    /// <summary>Finds the records and what changes in each. Throws EditRefusedException when a part of it can't be done.</summary>
    /// <param name="headerSize">the size of the plugin's header record</param>
    /// <param name="refuseLocalized">throws the refusal when the plugin's texts are in .STRINGS files</param>
    /// <param name="folders">where the plugin's masters are, the Data folder last</param>
    public static BulkEdit Plan(byte[] input, int headerSize, List<string> masters, List<RawRecord> records, IdMap ids, BulkPlan plan, Action refuseLocalized, string inputPath,
        Func<string, string?> masterPath, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var bulk = new BulkEdit(input, headerSize, masters, ids, plan, records, refuseLocalized, masterPath, masterStyle);
        bulk.run.InputPath = inputPath;
        var filters = bulk.ReadOptions();
        bulk.Table = plan.Cells ?? (plan.Table == null ? null : TableImport.Read(plan.Table, bulk.sig));
        ListRows.RefuseBetween(bulk.run);
        MasterList.RefuseUnreadable(bulk.Self, masters, masterPath, "its records can't be read in full");
        foreach (var i in bulk.items) bulk.FindTarget(i);
        var chosen = plan.Only ?? bulk.Search(filters, inputPath, folders[^1]);
        if (bulk.Table is { } table)
        {
            bulk.items.AddRange(table.Changes(c => bulk.ReadOption(c).By ?? SetField.Read(c, bulk.sig)).Select(Item.Of));
            bulk.Notes.AddRange(table.Notes);
        }
        bulk.Choose(chosen, inputPath);
        bulk.Make();
        return bulk;
    }

    /// <summary>The records that --remove-chosen takes out.</summary>
    public static RemoveChosen Chosen(byte[] input, int headerSize, List<string> masters, List<RawRecord> records, IdMap ids, BulkPlan plan, string inputPath,
        Func<string, string?> masterPath, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var bulk = new BulkEdit(input, headerSize, masters, ids, plan, records, () => { }, masterPath, masterStyle);
        var filters = bulk.ReadOptions();
        if (filters.Count > 0) MasterList.RefuseUnreadable(bulk.Self, masters, masterPath, "its records can't be read in full");
        return new(bulk.sig, bulk.Raw(bulk.Search(filters, inputPath, folders[^1])).ConvertAll(r => r.Rec), records.Count(r => r.Sig == bulk.sig && (r.Flags & Flags.Deleted) != 0));
    }

    // ---- the options

    /// <summary>Checks the type and the names of the fields before any other file is read. Returns the filters.</summary>
    List<FindWhere.Filter> ReadOptions()
    {
        if (!FindWhere.Types.Value.ContainsKey(sig))
            throw new EditRefusedException($"{Type} {SafeText.OneLine(sig)} isn't a record type whose fields can be read.", "Give a four-letter record type, for example MISC.");
        if (sig == "NAVI" && plan.RemoveChosen)
            throw new EditRefusedException($"{RemoveChosen.Option} doesn't take out the navmesh map ({sig}): the game finds the plugin's navmeshes through it.", $"Leave it in. To take out all of the plugin's navmeshes with it, use {Type} NAVM {RemoveChosen.Option} {RecordRemoval.Option} <the map's FormKey>.");
        if (sig is "NAVM" or "NAVI" && !plan.RemoveChosen)
            throw new EditRefusedException($"{Type} {sig} isn't one that edit changes: a navmesh and the game's map of them fit together, and a change to one field can break that.", "Change navmeshes in the Creation Kit, which makes both.");
        var filters = new List<FindWhere.Filter>();
        foreach (var w in plan.Where)
            filters.Add(FindWhere.Parse(w, out var wrong) ?? throw new EditRefusedException(wrong! + ".", $"The filters are the ones of `sf-mod-check find {Type} {sig} {Where}`."));
        if (FindWhere.Check(sig, filters) is { } why) throw new EditRefusedException(why + ".", $"The filters are the ones of `sf-mod-check find {Type} {sig} {Where}`.");
        foreach (var c in plan.Changes) items.Add(ReadOption(c));
        // a row's place can be another one after each option
        foreach (var g in items.Where(i => i.By?.Moves != true).GroupBy(i => (Raw: i.Change.Option == SetRaw, Name: i.Field.Field)).Where(g => g.Count() > 1 && g.Any(i => i.Change.Option is Set or SetRaw)))
            throw g.All(i => i.Change.Option is Set or SetRaw) ? new EditRefusedException($"{g.First().Change.Option} names {g.Key.Name} twice.", "Give each field once per run.")
                : BothName(g.First(i => i.Change.Option != Set).Change.Option, g.Key.Name);
        return filters;
    }

    /// <summary>The refusal of --set and another option for one field, with what each of the two does.</summary>
    static EditRefusedException BothName(string other, string field) => new($"{Set} and {other} both name {field}.", "Use one of the two: " + other switch
    {
        ListRows.Clear => $"{Set} gives the field a value, and {other} takes it out.",
        CopyField.Option => $"{Set} gives the field a value, and {other} gives it the one that another record has.",
        _ => $"{Set} gives a field all of its flags, and {AddTo} and {RemoveFrom} change one flag each.",
    });

    Item ReadOption(BulkChange c)
    {
        if (c.Sign != null) return Item.Of(ValueMath.Read(c, sig));
        if (SetPacked.Read(c, sig) is { } packed) return Item.Of(packed);
        if (c.Option is Set or ListRows.Clear && SetCondition.Read(c, sig) is { } part) return Item.Of(part);
        if (ListRows.Options.Contains(c.Option)) return Item.Of(ListRows.Read(c, sig));
        if (c.Option == CopyField.Option) return Item.Of(CopyField.Read(c, sig));
        if (c.Option == SetRaw) return Item.Of(SetBytes.Read(c, sig, plan.Overrides));
        if (c.Path.Any(p => p.Picks)) return Item.Of(SetField.Read(c, sig));
        if (c.Field.Split('.')[0].Equals("QuestSubGroupTriggerSpecs", StringComparison.OrdinalIgnoreCase))
            throw new EditRefusedException($"{SafeText.OneLine(c.Field)} isn't stored in the record.", "It is a note of the library that reads the plugin, on where the quest's own records begin.");
        var field = FindWhere.ParseFields([c.Field], out _)![0];
        if (FindWhere.Check(sig, [field], c.Option) is { } why) throw new EditRefusedException(why + ".", $"`sf-mod-check find <record> --full` shows a record's fields with their names.");
        var name = $"{sig}'s {field.Field}";
        var type = field.Declared!;
        var isList = !field.ThroughList && FindWhere.ListType(type, out _);
        if (field.Path is ["MajorRecordFlagsRaw"] or ["IsDeleted"])
            return Item.Of(HeaderFlags.Read(c, sig, name, field.Path[0] == "IsDeleted"));
        var rec = FindWhere.Types.Value[sig].Class;
        if (c.Option != Set && field.ThroughList && FieldPath.Of(c.Field, rec, sig, c.Option, out _) is { } deep && FieldPath.TypesAt(rec, deep).Any(FindWhere.IsFlags))
            return Item.Of(SetField.Read(c, sig));   // a flag of a list's rows: it says that one row must be named
        if (c.Option != Set && (!FindWhere.IsFlags(type) || field.ThroughList))
        {
            var known = Lists.Where(l => l.Types.Split(' ').Contains(sig)).Concat(plan.Single.Select(s => new ListField(s.Name, s.Field, null, true, sig))).ToList();
            return new(c, field, known.Find(l => l.Name == field.Field) ?? throw new EditRefusedException(
                isList || field.ThroughList ? $"{name} is a list that {c.Option} can't change." : $"{name} is {FindWhere.Kind(type)} and no list.",
                (known.Count == 0 ? $"{sig} has no list it can change." : $"In {sig} it can change {string.Join(", ", known.Select(l => l.Name).Order(StringComparer.Ordinal))}.") + (!isList && !field.ThroughList ? $" Use {Set} for a single value."
                    : RowChange.ListOf(c, sig) is { } rows ? $" The rows of this one change with {ListRows.Add} \"{rows}=[0]\", {ListRows.Remove} \"{rows}[0]\" and {ListRows.Move} \"{rows}[0]=last\"." : " This one changes in the Creation Kit.")));
        }
        if (field.Field == "EditorID") return Item.Of(CopyField.ReadName(c, sig));
        if (isList && Lists.Any(l => l.Name == field.Field && l.Types.Split(' ').Contains(sig)))
            throw new EditRefusedException($"{name} is a list, and {Set} changes one value.", $"Use {AddTo} or {RemoveFrom}.");
        // a game setting's Data has another type in each kind of setting, so it is looked at in each record
        if (isList || field.ThroughList || sig != "GMST" && KindOf(type) == null) return Item.Of(SetField.Read(c, sig));
        SetField.RefuseFixed(sig, field.Path, type, name, c.Option);
        // only the texts the game translates are in the string files (a keyword's Notes is in the plugin). NewValue asks for a game setting
        if (sig != "GMST" && typeof(ITranslatedStringGetter).IsAssignableFrom(type) && !withTexts) refuseLocalized();
        return new(c, field, null);
    }

    /// <summary>What a field of this type is to --set: string for a text or a file's path, IFormLinkGetter for a link, or the own type of a number, a named value,
    /// a set of flags or a true/false value. Null for anything else.</summary>
    static System.Type? KindOf(System.Type t) =>
        t == typeof(string) || typeof(ITranslatedStringGetter).IsAssignableFrom(t) || typeof(IAssetLinkGetter).IsAssignableFrom(t) ? typeof(string)
        : typeof(IFormLinkGetter).IsAssignableFrom(t) ? typeof(IFormLinkGetter)
        : t.IsEnum || t == typeof(bool) || System.Type.GetTypeCode(t) is >= TypeCode.SByte and <= TypeCode.Double ? t : null;

    /// <summary>Finds the record that a link is to name. An entry to take out of a list can name one that doesn't exist any more.</summary>
    void FindTarget(Item item)
    {
        if (item.By != null) item.By.Ready(run);
        if (item.By != null || item.List == null && KindOf(item.Field.Declared!) != typeof(IFormLinkGetter)) return;
        var name = item.Change.Value.Trim();
        if (item.Change.Option == RemoveFrom && FormKey.TryFactory(name, out var key)) item.Target = (key, null, null, 0);
        else
        {
            var its = run.Target(name, item.Change.Option);
            item.Target = (its.Key, its.Sig, its.EditorId, its.Number);
        }
    }

    // ---- the records

    /// <summary>The records that `find --plugin` lists for the type and the filters.</summary>
    IReadOnlyCollection<FormKey> Search(List<FindWhere.Filter> filters, string inputPath, string dataDir)
    {
        HashSet<FormKey> Held() => records.Where(r => r.Sig == sig && (r.Flags & Flags.Deleted) == 0).Select(r => PluginEdit.KeyFor(ids, r.FormId)).ToHashSet();
        if (filters.Count == 0 && Table == null) return Held();
        // each master after its own masters, the plugin last
        var (order, paths) = (new List<string>(), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        void Add(string name, string path)
        {
            if (!paths.TryAdd(name, path)) return;
            foreach (var m in RawHeader.Read(path)?.Masters ?? [])
                Add(m, masterPath(m) ?? throw new EditRefusedException($"{SafeText.OneLine(name)}'s master {SafeText.OneLine(m)} isn't found, so the records can't be compared with the filters.", "Give the folder that holds it with --masters-dir, or --data for the game's Data folder."));
            order.Add(name);
        }
        Add(ids.Self, inputPath);
        var lo = LoadOrderSetup.Build(dataDir, new LoadOrderSetup.PluginOrder(order, new(StringComparer.OrdinalIgnoreCase), $"{ids.Self} and its masters", Exact: true), [], paths);
        try
        {
            lo.LogProblems();
            const string Look = "Run `sf-mod-check check` on it for details.";
            if (lo.NotLoaded.Count > 0) throw new EditRefusedException($"{SafeText.OneLine(lo.NotLoaded[0].Plugin)} can't be read ({SafeText.OneLine(lo.NotLoaded[0].Why)}).", Look);
            var mod = lo.Plugins.Single(p => p.FileName.Equals(ids.Self, StringComparison.OrdinalIgnoreCase)).Mod;
            if (records.Where(r => r.Sig == sig).Select(r => PluginEdit.KeyFor(ids, r.FormId)).FirstOrDefault(ReadRepair.LeftOutOf(mod).Contains) is { IsNull: false } lost)
                throw new EditRefusedException($"Mutagen can't read {sig} {SafeText.OneLine(lost.ToString())}, so it can't be compared with the filters.", Look);
            var found = FindWhere.Search(lo, new(sig, filters, null, null, 0, false, true, true) { PluginNames = [ids.Self] }, TextWriter.Null, out var cantWhy)
                ?? throw new EditRefusedException($"The search for the records stopped: {cantWhy}.", "Give simpler filters.");
            if (found.Unread.Count > 0) throw new EditRefusedException($"Not every record could be compared with the filters: {found.Unread[0]}.", Look);
            if (Table == null) return found.Hits.Select(h => h.Key).ToHashSet();
            Table.Compare(found, Held(), ids.Self, sig);
            return Table.Chosen;
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    /// <summary>Where the chosen records are in the plugin. Throws EditRefusedException when there are none, or one is there twice.</summary>
    List<(RawRecord Rec, FormKey Key)> Raw(IReadOnlyCollection<FormKey> chosen)
    {
        if (chosen.Count == 0)
            throw new EditRefusedException($"{Self} holds no {sig} record{(plan.Where.Count > 0 ? $" that matches {string.Join(" and ", plan.Where.Select(w => $"\"{SafeText.OneLine(w.Trim())}\""))}" : "")}.",
                $"`sf-mod-check find --plugin <plugin> {Type} {sig}` lists the ones it holds{(plan.Where.Count > 0 ? $", and takes the same {Where}" : "")}.");
        var raw = records.Where(r => r.Sig == sig).Select(r => (Rec: r, Key: PluginEdit.KeyFor(ids, r.FormId))).Where(r => chosen.Contains(r.Key)).ToList();
        if (raw.GroupBy(r => r.Key).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new EditRefusedException($"{Self} holds {sig} {SafeText.OneLine(twice.Key.ToString())} {twice.Count()} times, so it isn't clear which one counts.", $"Leave it out with {Where}. sf-mod-check can't take just one of them out yet.");
        return raw;
    }

    /// <summary>Reads the chosen records.</summary>
    void Choose(IReadOnlyCollection<FormKey> chosen, string inputPath)
    {
        var raw = Raw(chosen);
        var texts = withTexts ? OwnTexts.Read(inputPath, input, raw.Select(r => (r.Key, r.Rec)), masterStyle) : null;
        var bodies = raw.Select(r => (r.Rec, texts?.In(r.Key, PluginEdit.Body(input, r.Rec)) ?? PluginEdit.Body(input, r.Rec))).ToList();
        var now = ReadBack(bodies);
        foreach (var ((rec, key), (_, body)) in raw.Zip(bodies))
        {
            var fields = Subrecords.Parse(body, out var why);
            if (why != null || !now.TryGetValue(key, out var its)) throw new EditRefusedException($"{sig} {SafeText.OneLine(key.ToString())} is damaged ({why ?? "Mutagen can't read it"}).", "Run `sf-mod-check check` on the plugin.");
            work.Add(new(rec, key, RecordIndex.EditorId(body) is { Length: > 0 } name ? name : null, fields, its));
        }
        if (work.Count != chosen.Count) throw new EditRefusedException($"{chosen.Count} {sig} records match, but {work.Count} of them are found in {Self}'s bytes.", "Run `sf-mod-check check` on the plugin.");
        if (work.Where(w => texts?.Problem(w.Key) != null).ToList() is { Count: > 0 } bad)
        {
            foreach (var w in bad) Log.Write($"edit: bulk: {w.Shown} can't be copied: {texts!.Problem(w.Key)}");
            throw new EditRefusedException($"{(bad.Count == 1 ? "" : $"{bad.Count} of the {work.Count} records chosen can't be copied into a plugin of overrides. The first is ")}{bad[0].Shown}{(bad.Count == 1 ? " can't be copied into a plugin of overrides" : "")}: {texts!.Problem(bad[0].Key)}.",
                $"Leave {(bad.Count == 1 ? "it" : "them")} out with {Where}{(bad.Count == 1 ? "" : " (--log names them all)")}, or change {(bad.Count == 1 ? "it" : "them")} in the Creation Kit: sf-mod-check can't change {(bad.Count == 1 ? "it" : "them")} this way yet.");
        }
        Log.Write($"edit: bulk: {work.Count} {sig} records chosen{(plan.Where.Count > 0 ? $" with {string.Join(" and ", plan.Where)}" : "")}");
    }

    /// <summary>A plugin with the input's header and just these records, uncompressed.</summary>
    byte[] Small(IEnumerable<(RawRecord Rec, byte[] Body)> of)
    {
        var o = new MemoryStream();
        var header = input.AsSpan(0, headerSize).ToArray();
        if (withTexts) BitConverter.GetBytes(LinkPlaces.U32(header, 8) & ~Flags.Localized).CopyTo(header, 8);
        o.Write(header);
        o.Write("GRUP"u8);
        o.Write(new byte[4]);
        o.Write(System.Text.Encoding.ASCII.GetBytes(sig));
        o.Write(new byte[12]);
        foreach (var (rec, body) in of)
        {
            var head = input.AsSpan((int)rec.Offset, 24).ToArray();
            BitConverter.GetBytes((uint)body.Length).CopyTo(head, 4);
            BitConverter.GetBytes(rec.Flags & ~Flags.Compressed).CopyTo(head, 8);
            o.Write(head);
            o.Write(body);
        }
        var file = o.ToArray();
        BitConverter.GetBytes((uint)(file.Length - headerSize)).CopyTo(file, headerSize + 4);
        return file;
    }

    /// <summary>What Mutagen reads in such a plugin, without the components it doesn't know (0.38.0), which stay as they are. A record it can't read is left out.</summary>
    Dictionary<FormKey, IMajorRecordGetter> ReadBack(IReadOnlyCollection<(RawRecord Rec, byte[] Body)> of)
    {
        // a climate's PhaseLength isn't in the file: the overlay takes it from the byte behind the record, and at the end of a plugin there is none
        if (InGroups.Contains(sig) || sig == "CLMT") return ReadAlone(of);
        try
        {
            var mod = StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(ReadRepair.PluginWithoutUnknown(Small(of)), writable: false), StarfieldRelease.Starfield, ModKey.FromFileName(ids.Self), read);
            return mod.EnumerateMajorRecords(FindWhere.Types.Value[sig].Getter).ToDictionary(r => r.FormKey);
        }
        catch (Exception e) when (Fatal.Recoverable(e))   // one of them can't be read, and it stops the others
        {
            return of.Count == 1 ? [] : of.SelectMany(r => ReadBack([r])).ToDictionary();
        }
    }

    /// <summary>The same for a type that such a plugin can't hold, or that it reads wrongly.</summary>
    Dictionary<FormKey, IMajorRecordGetter> ReadAlone(IReadOnlyCollection<(RawRecord Rec, byte[] Body)> of)
    {
        var read = new Dictionary<FormKey, IMajorRecordGetter>();
        foreach (var (rec, body) in of)
            try { read[PluginEdit.KeyFor(ids, rec.FormId)] = run.Carry.Read(sig, input.AsSpan((int)rec.Offset, 24), Subrecords.Parse(body, out _)); }
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"edit: bulk: {sig} {rec.FormId:X8} can't be read: {(e.InnerException ?? e).Message}"); }
        return read;
    }

    /// <summary>The values of an item's field in one copy of a record; empty when the record doesn't store it.</summary>
    List<object> ValuesOf(Item item, IMajorRecordGetter rec) =>
        (FindWhere.Values(item.Field, [(new(0, ids.Self, false, [], null!), rec)]) ?? []).OfType<object>().Where(v => v is not (ITranslatedStringGetter { String: null } or IFormLinkGetter { FormKeyNullable: null } or IAssetLinkGetter { GivenPath: null })).ToList();

    List<FormKey> EntriesOf(Item item, IMajorRecordGetter rec) =>
        ValuesOf(item, rec).SelectMany(l => l is System.Collections.IEnumerable list ? list.Cast<object>() : [l]).OfType<IFormLinkGetter>().Select(l => l.FormKey).ToList();

    // ---- the changes

    void Make()
    {
        run.Chosen = work.Count;
        // the flags of one field, and the entries of one list, change together, where the first of them stands
        var steps = items.GroupBy(i => (object?)i.By ?? (object?)i.List ?? i.Field.Field).Select(g => g.ToList()).ToList();
        foreach (var its in steps.Where(s => s[0].List != null)) CheckEntries(its);
        foreach (var its in steps)
        {
            if (its[0].By is { } by) foreach (var w in work) MakeCarried(by, w);
            else if (its[0].List == null) MakeSet(its);
            else foreach (var w in work) w.Next = Relist(w, w.Fields, its);
            Settle(its[0].Change.Path is [var list, .., var part] && list.Name.Equals(nameof(IQuestGetter.Aliases), StringComparison.OrdinalIgnoreCase) && part.Name.Equals("ID", StringComparison.OrdinalIgnoreCase));
        }
        foreach (var m in items.Select(i => i.By).OfType<ValueMath>()) Notes.AddRange(m.Notes(work.Count));
        foreach (var w in work.Where(w => w.Changed))
        {
            if (Elsewhere(w) is { } why)
                throw new EditRefusedException($"{w.Shown} can't get this change: {why}. A plugin keeps such a record in the group of the place it belongs to, and edit doesn't move it to another one.",
                    $"Leave it out with {Where}. Make this change in the Creation Kit, which moves the record too.");
            if (Numbers.Lost(w.First, w.Old) is { } lost) throw CantGet(w, lost);
            w.Body = PluginEdit.PackFields(w.Fields);
            changed[w.Rec.Offset] = w;
        }
        if (changed.Count == 0)
            throw new EditRefusedException($"{(work.Any(Lacks) ? $"none of the {FormIdChange.Many(work.Count)} {sig} records chosen would change" : work.Count == 1 ? $"{work[0].Shown} is so already" : $"all {FormIdChange.Many(work.Count)} {sig} records chosen are so already")}: {string.Join(" and ", items.Select(i => $"{i.Change.Option} {i.Field.Field}"))} would change nothing.",
                string.Join(" ", [.. Notes, "Check the value, or choose other records."]));
        Log.Write($"edit: bulk: {changed.Count} of {work.Count} records change");
    }

    static EditRefusedException CantGet(Work w, (string Why, string Fix) lost) => new($"{w.Shown} can't get this change: {lost.Why}.", lost.Fix);

    Clean.PlaceInfo? places;

    /// <summary>Why the record would stand in the wrong group of the plugin with its new fields, or null. In Starfield.esm an outdoor cell is in the block of its 32 by 32
    /// squares and the sub-block of its 8 by 8, and a temporary object outside is under the cell at its position (--persistent has the same rule).</summary>
    string? Elsewhere(Work w)
    {
        static FormKey? QuestOf(IMajorRecordGetter r) => r switch { ISceneGetter s => s.Quest.FormKeyNullable, IDialogTopicGetter t => t.Quest.FormKeyNullable, IDialogBranchGetter b => b.Quest.FormKeyNullable, _ => null };
        if (QuestOf(w.First) != QuestOf(w.Old)) return "its new Quest is another one than the quest it stands with";
        if (!Clean.RefSigs.Contains(sig) && sig != "CELL") return null;
        var (cell, group, world) = (places ??= Clean.Places(input, headerSize)).Records[w.Rec.Offset];
        var before = Subrecords.Parse(PluginEdit.Body(input, w.Rec), out _);
        if (sig == "CELL")
        {
            static bool Inside(IMajorRecordGetter r) => (((ICellGetter)r).Flags ?? 0).HasFlag(Cell.Flag.IsInteriorCell);
            static (int, int)? Part((int X, int Y)? at) => at is var (x, y) ? (x >> 3, y >> 3) : null;   // a block is 4 by 4 of these
            return Inside(w.First) != Inside(w.Old) ? $"it is an {(Inside(w.First) ? "indoor cell and would be an outdoor one" : "outdoor cell and would be an indoor one")}"
                : group == ExteriorSubBlock && Part(PersistentFlag.GridOf(before)) != Part(PersistentFlag.GridOf(w.Fields)) ? "its new Grid is in another sub-block of the world" : null;
        }
        if (group != TemporaryGroup || world == null || PersistentFlag.Square(w.Fields) is not { } now || now == PersistentFlag.Square(before)) return null;
        var home = records.Where(r => r.Sig == "CELL" && r.FormId == cell).Select(r => PersistentFlag.GridOf(Subrecords.Parse(PluginEdit.Body(input, r), out _))).FirstOrDefault();
        return now == home ? null : $"its new Position is in the outdoor cell at {now.X}, {now.Y}, and it stands under the one at {home?.X}, {home?.Y}";
    }

    /// <summary>Takes the new fields of records, once Mutagen reads what was asked for in them.</summary>
    /// <param name="aliasId">whether the option gives a quest's alias a new ID</param>
    void Settle(bool aliasId)
    {
        var next = work.Where(w => w.Next != null && w.Next != w.Fields).ToList();
        if (next.Count == 0) return;
        var after = ReadBack(next.Select(w => (w.Rec, PluginEdit.PackFields(w.Next!))).ToList());
        foreach (var w in next)
        {
            if (Wrong(w, after) is { } why) throw new EditRefusedException($"{w.Shown} can't be changed safely: {why}.", LeaveOut);
            if (aliasId && Numbers.OldAlias(w.First, w.Old, after[w.Key]) is { } lost) throw CantGet(w, lost);
            (w.Fields, w.Old, w.Next) = (w.Next!, after[w.Key], null);
        }
    }

    ChosenRecord Chosen(Work w)
    {
        var head = input.AsSpan((int)w.Rec.Offset, 24).ToArray();
        BitConverter.GetBytes(w.Flags).CopyTo(head, 8);
        return new(w.Rec, w.Key, w.EditorId, w.Shown, head);
    }

    static EditRefusedException Cannot(Work w, FieldChange by, Said said) => new($"{w.Shown}: {by.Asked.Option} can't change {by.Shown}: {said.Refusal}.", said.Fix ?? LeaveOut);

    /// <summary>One option that goes through Carry, in one record.</summary>
    /// <param name="report">what else to do than to report the one option</param>
    void MakeCarried(FieldChange by, Work w, Action? report = null)
    {
        var its = by.Apply(run, Chosen(w), w.Fields);
        if (its.Said.Refusal != null) throw Cannot(w, by, its.Said);
        Note(its.Said);
        if (its.Said.Same) return;
        // what earlier options were asked for in these fields doesn't count any more
        var tops = its.Tops ?? by.Tops.ToHashSet();
        w.Due.RemoveAll(d => tops.Contains(d.Item.Top));
        foreach (var top in tops) w.DueLists.Remove(top);
        w.Carried.UnionWith(tops);
        w.Fewer.UnionWith(its.Fewer);
        w.Flags = its.Flags ?? w.Flags;
        w.Next = its.Fields!;
        if (its.Said is { Text: { } typed, Translated: true }) Typed.Add((w.Key, typed));
        CountUtf8(its.Said.Text, its.Said.Path);
        if (report != null) report();
        else Changes.Add(new(by.Asked.Option[2..], w.Key.ToString(), $"{w.Shown}: {by.Shown}: {its.Said.What}") { Bulk = (sig, w.EditorId, by.Shown, its.Said.Old, its.Said.New), FromParent = its.Said.FromParent });
    }

    void CountUtf8(string? text, bool path)
    {
        if (text == null || TextImport.Fits(text)) return;
        if (path) PathsAsUtf8++;
        else AsUtf8++;
    }

    /// <summary>What is wrong with a changed record as Mutagen reads it, or null: each field must have the value asked for, and no other may differ.</summary>
    string? Wrong(Work w, Dictionary<FormKey, IMajorRecordGetter> after)
    {
        if (!after.TryGetValue(w.Key, out var now)) return "Mutagen can't read it then";
        foreach (var (item, value) in w.Due)
            if (ValuesOf(item, now) is not [var its] || !Same(its, value)) return $"its {item.Field.Field} doesn't read {Text(value)} then";
        foreach (var (item, entries) in w.DueLists.Values)
            if (!EntriesOf(item, now).SequenceEqual(entries)) return $"its {item.Field.Field} doesn't read as it should then";
        var asked = w.Due.Select(d => d.Item.Top).Concat(w.DueLists.Keys).Concat(w.Carried).ToHashSet();
        if (sig == FormListFix.List && w.DueLists.Count > 0) asked.Add(nameof(IFormListGetter.ConditionalEntries));   // an entry's conditions go with it
        return DiffFields.Differ(w.First, now).Where(f => !asked.Contains(f)).ToList() is { Count: > 0 } other ? $"its {string.Join(", ", other.Select(f => Misread.NameOf(sig, f)))} would change too" : null;
    }

    static bool Same(object a, object b) => (a, b) switch
    {
        (IFormLinkGetter l, FormKey key) => l.FormKey == key,
        (ITranslatedStringGetter t, string s) => t.String == s,
        (IAssetLinkGetter path, string s) => path.GivenPath == s,
        (string t, string s) => t == s,
        (Enum or bool, _) => a.Equals(b),
        _ => a.GetType() == b.GetType() && BytesOf(a) is { } x && BytesOf(b) is { } y && x.AsSpan().SequenceEqual(y),
    };

    static byte[]? BytesOf(object number) => number switch
    {
        sbyte v => [(byte)v],
        byte v => [v],
        short v => BitConverter.GetBytes(v),
        ushort v => BitConverter.GetBytes(v),
        int v => BitConverter.GetBytes(v),
        uint v => BitConverter.GetBytes(v),
        long v => BitConverter.GetBytes(v),
        ulong v => BitConverter.GetBytes(v),
        float v => BitConverter.GetBytes(v),
        double v => BitConverter.GetBytes(v),
        _ => null,
    };

    /// <summary>An old value for the report. Mutagen reads the bytes of a plugin's text as Windows-1252, also when they are UTF-8.</summary>
    internal static object AsStored(object value) =>
        (value is ITranslatedStringGetter t ? t.String : value is IAssetLinkGetter path ? path.GivenPath : value as string) is { } read && ForbiddenText.Cp1252.GetBytes(read) is var bytes
        && ForbiddenText.Cp1252.GetString(bytes) == read ? TextPlaces.Decode(bytes) : value;   // a text of a string file can have any letter

    internal static string Text(object? value) => value switch
    {
        null => "none",
        IFormLinkGetter l => l.IsNull ? "none" : $"[{SafeText.OneLine(l.FormKey.ToString())}]",
        ITranslatedStringGetter t => $"\"{SafeText.OneLine(t.String)}\"",
        IAssetLinkGetter path => $"\"{SafeText.OneLine(path.GivenPath)}\"",
        string s => $"\"{SafeText.OneLine(s)}\"",
        IEnumerable<byte> bytes when bytes.Count() is > 32 and var n => $"{Plain(bytes.Take(32))} ... ({n} bytes)",
        _ => SafeText.OneLine(Plain(value)),
    };

    // ---- --set

    /// <summary>One field's new value in every record. its: one --set, or the flags to add to it and take out of it.</summary>
    void MakeSet(List<Item> its)
    {
        var item = its[0];
        var isSet = item.Change.Option == Set;
        var bits = isSet ? [] : its.Select(FlagOf).ToList();
        if (its.Zip(bits).FirstOrDefault(p => its.Zip(bits).Any(q => q.First != p.First && (FindWhere.Bits(q.Second) & FindWhere.Bits(p.Second)) != 0)) is { First: { } twice })
            throw new EditRefusedException($"{SafeText.OneLine(twice.Change.Value.Trim())} is named twice for {sig}'s {item.Field.Field}.", $"Give each flag once, with {AddTo} or {RemoveFrom}.");
        var by = SetField.Read(item.Change, sig, isSet ? null : old => WithFlags((Enum)old, its, bits));
        by.Ready(run);
        var there = new Dictionary<Work, (object Old, object New)>();
        foreach (var w in work)
            if (ValuesOf(item, w.Old) is [var old]) there[w] = (old, isSet ? NewValue(item, w, old) : WithFlags((Enum)old, its, bits));
        var todo = there.Where(t => !Same(t.Value.Old, t.Value.New)).Select(t => (t.Key, t.Value.Old, t.Value.New)).ToList();
        FindPlaces(item, todo);
        foreach (var w in work)
        {
            if (!there.TryGetValue(w, out var values))   // the record doesn't store it yet
            {
                MakeCarried(by, w, isSet ? null : () => ReportFlags(w, (Enum)Enum.ToObject(bits[0].GetType(), 0)));
                continue;
            }
            var (old, now) = values;
            if (Same(old, now)) continue;
            // the place found by trying and the change through Mutagen are two answers to one question
            var carried = by.Apply(run, Chosen(w), w.Fields);
            var tried = w.Writes.Count == 0 ? null : w.Writes.Aggregate(w.Fields, (f, x) => With(f, x.Field, x.At, x.Bytes));
            w.Writes.Clear();
            if (carried.Said.Refusal == null) Note(carried.Said);
            if (carried.Said.Same) continue;
            now = carried.Said.Held ?? now;
            if (carried.Fields is not { } next) throw Cannot(w, by, carried.Said);
            if (tried != null) RefuseTwoAnswers(next, tried, w.Shown, item.Field.Field, item.Change.Option);
            w.Next = next;
            w.Fewer.UnionWith(carried.Fewer);   // a true can be the presence of a field
            w.Due.Add((item, now));
            if (isSet && old is ITranslatedStringGetter) Typed.Add((w.Key, item.Change.Value));
            CountUtf8(now is string ? item.Change.Value : null, old is IAssetLinkGetter);
            if (!isSet)
            {
                ReportFlags(w, (Enum)old);
                continue;
            }
            (old, now) = (AsStored(old), now is string ? item.Change.Value : now);
            var shown = item.Target != null ? item.TargetShown : Text(now);
            Changes.Add(new(Set[2..], w.Key.ToString(), $"{w.Shown}: {item.Field.Field}: {Text(old)} -> {shown}") { Bulk = (sig, w.EditorId, item.Field.Field, Plain(old), item.Target?.Key.ToString() ?? Plain(now)) });
        }

        // each option by itself
        void ReportFlags(Work w, Enum old)
        {
            var now = Text(WithFlags(old, its, bits));
            foreach (var (i, flag) in its.Zip(bits).Where(p => !Same(old, WithFlags(old, [p.First], [p.Second]))))
            {
                var (add, name) = (i.Change.Option == AddTo, FindWhere.EnumText(flag));
                Changes.Add(new(i.Change.Option[2..], w.Key.ToString(), $"{w.Shown}: {item.Field.Field}: {name} {(add ? "added" : "taken out")}, now {now}") { Bulk = (sig, w.EditorId, item.Field.Field, add ? null : name, add ? name : null) });
            }
        }
    }

    /// <summary>Refuses when Mutagen's way and the place found by trying give a record different fields.</summary>
    internal static void RefuseTwoAnswers(List<(string Type, byte[] Data)> carried, List<(string Type, byte[] Data)> tried, string shown, string field, string option)
    {
        if (!PluginEdit.PackFields(tried).AsSpan().SequenceEqual(PluginEdit.PackFields(carried)))
            throw new EditRefusedException($"{shown}: sf-mod-check finds {field} in two ways, and they don't agree on where it is stored, so {option} can't change it.", LeaveOut);
    }

    internal const string LeaveOut = $"Leave it out with {Where}. sf-mod-check can't change it there yet: use the Creation Kit.";

    Enum FlagOf(Item item) => FlagOf(sig, item.Change, item.Field.Field, item.Field.Declared!);

    /// <summary>The flag that --add-to or --remove-from names.</summary>
    static Enum FlagOf(string sig, BulkChange change, string field, System.Type names)
    {
        var said = SafeText.OneLine(change.Value.Trim());
        if (said.Contains(',')) throw new EditRefusedException($"{change.Option} \"{said}\" names more than one flag.", $"Give {change.Option} once for each flag.");
        var flag = Named(sig, change, field, names);
        return FindWhere.Bits(flag) != 0 ? flag : throw new EditRefusedException($"{said} is no flag.", $"{Set} \"{field}=0\" takes them all out.");
    }

    /// <summary>These flags with one more, or without one.</summary>
    internal static Enum WithFlag(string sig, BulkChange change, string field, Enum old) => WithFlag(old, change.Option, FlagOf(sig, change, field, old.GetType()));

    static Enum WithFlag(Enum old, string option, Enum flag) => (Enum)Enum.ToObject(old.GetType(), option == AddTo ? FindWhere.Bits(old) | FindWhere.Bits(flag) : FindWhere.Bits(old) & ~FindWhere.Bits(flag));

    static Enum WithFlags(Enum old, List<Item> its, List<Enum> flags) => its.Zip(flags).Aggregate(old, (now, p) => WithFlag(now, p.First.Change.Option, p.Second));

    Enum Named(Item item, System.Type names) => Named(sig, item.Change, item.Field.Field, names);

    /// <summary>The value of this set that an option gives, by a proven name (Misread.ProvenNames) or by its number.</summary>
    internal static Enum Named(string sig, BulkChange change, string field, System.Type names)
    {
        var (text, flags) = (change.Value.Trim(), FindWhere.IsFlags(names));
        var (name, what) = ($"{sig}'s {field}", flags ? "flag" : "value");
        string Number(string of) => (Enum)Enum.Parse(names, of) is var e && flags ? $"0x{FindWhere.Bits(e):X}" : e.ToString("D");
        var known = Misread.ProvenNames(names).ToList();
        var words = text.Split(',', StringSplitOptions.TrimEntries);
        if (words.Length > 1 && words.Contains(""))
            throw new EditRefusedException($"\"{SafeText.OneLine(text)}\" has a comma with nothing {(words[0] == "" ? "before" : "after")} it.", flags ? $"Give the flags with one comma between two of them, or 0 for none: {Set} \"{field}=0\"." : "Give one value.");
        foreach (var word in words)
            if (Enum.GetNames(names).FirstOrDefault(n => n.Equals(word, StringComparison.OrdinalIgnoreCase)) is { } open && !known.Contains(open))
                throw new EditRefusedException($"{name} shows {Number(open)} as {open}, but that name isn't proven for Starfield, so {change.Option} doesn't take it.", $"Give the number if it is the {what} you want: {change.Option} \"{field}={Number(open)}\".");
        return FindWhere.EnumOf(text, names) ?? throw new EditRefusedException(Misread.NoSuchName(names, text) is { } gone ? gone + "." : $"{name} has no {what} \"{SafeText.OneLine(text)}\".",
            $"Give a number{(known.Count == 0 ? field.Contains('[') ? ". `sf-mod-check find <record> --full` shows what a record has there" : $". `sf-mod-check find {Type} {sig} --fields {field}` shows what other records have" : $" or a name: {string.Join(", ", known.Select(n => $"{n} ({Number(n)})"))}")}.");
    }

    /// <summary>A value for --json: a text as it is, a link's FormKey, a number, a name as find shows it, bytes in hex.</summary>
    internal static string Plain(object value) => value switch
    {
        IFormLinkGetter l => l.FormKey.ToString(),
        ITranslatedStringGetter t => t.String ?? "",
        IAssetLinkGetter path => path.GivenPath,
        Enum named => FindWhere.EnumText(named),
        bool yes => yes ? "true" : "false",
        Noggog.Percent share => (share.Value * 100).ToString("0.####", CultureInfo.InvariantCulture) + "%",   // Mutagen shows a whole number, also for 12.5
        IEnumerable<byte> bytes => string.Join(" ", bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture))),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };

    /// <summary>The value asked for, as Mutagen will read it in place of the old one.</summary>
    object NewValue(Item item, Work w, object old)
    {
        var name = $"{sig}'s {item.Field.Field}";
        var text = item.Change.Value;
        switch (old)
        {
            case IFormLinkGetter link:
                if (item.Target is not { } to) break;
                RefuseWrongType(link.Type, item);
                return to.Key;
            case Enum: return Named(item, old.GetType());
            case bool:
                return bool.TryParse(text, out var yes) ? yes : throw new EditRefusedException($"{name} is true or false, and \"{SafeText.OneLine(text.Trim())}\" is neither.", $"Write {Set} \"{item.Field.Field}=true\" or \"{item.Field.Field}=false\".");
            case string or ITranslatedStringGetter or IAssetLinkGetter:
                if (sig == "GMST" && old is ITranslatedStringGetter && !withTexts) refuseLocalized();   // the record holds the text's number
                return ForbiddenText.Cp1252.GetString(TextImport.Stored(text, out _).AsSpan(0..^1));   // what Mutagen makes of UTF-8
            case float or double:
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || !double.IsFinite(d) || old is float && !float.IsFinite((float)d))
                    throw new EditRefusedException($"{name} is a number, and \"{SafeText.OneLine(text.Trim())}\" isn't one it can hold.", $"Write it with a point, for example {Set} \"{item.Field.Field}=2.5\".");
                return old is float ? (object)(float)d : d;
            case var _ when BytesOf(old) != null:
                try { return Convert.ChangeType(decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture), old.GetType(), CultureInfo.InvariantCulture); }
                catch (Exception e) when (e is FormatException or OverflowException)
                {
                    var limits = old.GetType();
                    throw new EditRefusedException($"{name} is a whole number, and \"{SafeText.OneLine(text.Trim())}\" isn't one it can hold.",
                        $"Give a whole number from {limits.GetField("MinValue")!.GetValue(null)} to {limits.GetField("MaxValue")!.GetValue(null)}.");
                }
        }
        throw new EditRefusedException($"{w.Shown}'s {item.Field.Field} is {FindWhere.Kind(old.GetType())}, which {Set} can't change.", LeaveOut);
    }

    /// <summary>Finds where each record stores the field, and notes the new bytes. A place that is right in one record is tried first in the others.
    /// Records in which it finds none get no Writes.</summary>
    void FindPlaces(Item item, List<(Work Work, object Old, object New)> todo)
    {
        var known = new List<(string Type, int Nth, int At)>();
        var left = todo.ToDictionary(t => t.Work);
        // the records among these where the place holds the field, each with what to write there
        List<(Work Work, Write Write)> Right(IReadOnlyDictionary<Work, int> places, int at, bool more)
        {
            var tests = places.Select(p => (Work: p.Key, Field: p.Value, Probe: Probe(left[p.Key].Old, left[p.Key].New, item, p.Key, p.Value, at, more))).Where(t => t.Probe != null).ToList();
            if (tests.Count == 0) return [];
            var now = ReadBack(tests.Select(t => (t.Work.Rec, PluginEdit.PackFields(With(t.Work.Fields, t.Field, t.Probe!.Value.At, t.Probe.Value.Bytes)))).ToList());
            return tests.Where(t => now.TryGetValue(t.Work.Key, out var its) && ValuesOf(item, its) is [var got] && Same(got, t.Probe!.Value.Value) && !DiffFields.Differ(t.Work.Old, its).Any(f => f != item.Top))
                .Select(t => (t.Work, new Write(t.Field, t.Probe!.Value.At, BytesOf(left[t.Work].New) ?? t.Probe.Value.Bytes))).ToList();   // a number was tried with other bytes, everything else with its own new ones
        }
        while (left.Count > 0)
        {
            var w = left.Keys.First();
            // a field from its end: the length of a text before the value, changed from 0, can move the value so that it seems to change. Seen in the planets
            // of Starfield.esm, and so a place counts only for fields of the same size
            var places = w.Fields.SelectMany((f, i) => Enumerable.Range(0, left[w].Old is string or ITranslatedStringGetter or IAssetLinkGetter ? 1 : f.Data.Length).Reverse().Select(at => (Field: i, At: at)))
                .OrderByDescending(p => known.Any(k => k.Type == w.Fields[p.Field].Type)).ToList();
            // Mutagen leaves a flag out that it shows as another field (an NPC's 0x80 says how Level is meant). So flags are looked for as they are read first, and then with more bits
            foreach (var ((field, last), more) in places.Select(p => (p, false)).Concat(left[w].Old is Enum set && FindWhere.IsFlags(set.GetType()) ? places.Select(p => (p, true)) : []))
            {
                Dictionary<Work, int> one = new() { [w] = field };
                var at = last;
                if (Right(one, at, more).Count == 0) continue;
                while (left[w].Old is bool && at > 0 && Right(one, at - 1, more).Count > 0) at--;   // some are true with a 1 in any of four bytes, and the game has it in the first
                var (type, size) = (w.Fields[field].Type, w.Fields[field].Data.Length);
                var nth = w.Fields.Take(field).Count(f => f.Type == type);
                known.Add((type, nth, at));
                var same = left.Keys.Select(x => (Work: x, Field: x.Fields.Select((f, i) => (f.Type, i)).Where(f => f.Type == type).Skip(nth).Select(f => (int?)f.i).FirstOrDefault()))
                    .Where(x => x.Field is { } i && (left[w].Old is not ValueType and not IFormLinkGetter || x.Work.Fields[i].Data.Length == size));
                foreach (var (x, write) in Right(same.ToDictionary(x => x.Work, x => x.Field!.Value), at, true))
                {
                    x.Writes.Add(write);
                    left.Remove(x);
                }
                break;
            }
            if (left.ContainsKey(w)) break;   // it isn't stored as a value of its own; the others are most likely the same
        }
        Log.Write($"edit: set {item.Field.Field}: {todo.Count - left.Count} of {todo.Count} records, stored in {string.Join(", ", known.Select(k => $"{k.Type} #{k.Nth + 1} at byte {k.At}"))}");
    }

    static List<(string Type, byte[] Data)> With(List<(string Type, byte[] Data)> fields, int field, int? at, byte[] bytes)
    {
        var data = at == null ? bytes : (byte[])fields[field].Data.Clone();
        if (at is { } from) bytes.CopyTo(data, from);
        var now = fields.ToList();
        now[field] = (fields[field].Type, data);
        return now;
    }

    /// <summary>What to write at a place to see whether it holds the field, and what the field then reads; null when the place doesn't hold the old value.
    /// A number changes in its first and last byte, so a place where fewer bytes count isn't taken. more: flags may have other bits set there, which stay.</summary>
    (int? At, byte[] Bytes, object Value)? Probe(object old, object now, Item item, Work w, int field, int at, bool more)
    {
        var data = w.Fields[field].Data;
        if (old is string or ITranslatedStringGetter or IAssetLinkGetter)
        {
            var text = Plain(old);
            return data.Length > 0 && data[^1] == 0 && ForbiddenText.Cp1252.GetString(data.AsSpan(0..^1)) == text ? (null, TextImport.Stored(item.Change.Value, out _), now) : null;
        }
        if (old is IFormLinkGetter link)
        {
            if (at + 4 > data.Length) return null;
            var number = LinkPlaces.U32(data, at);
            return (link.IsNull ? number == 0 : PluginEdit.KeyFor(ids, number) == link.FormKey) ? (at, BitConverter.GetBytes(item.Target!.Value.Number), now) : null;
        }
        if (old is bool yes) return at < data.Length && data[at] == (yes ? 1 : 0) ? (at, [(byte)(yes ? 0 : 1)], !yes) : null;
        if (old is Enum named)
        {
            // Mutagen doesn't say in how many bytes one is stored. The ones that both values need are enough: more of them are 0 before and after, and with fewer
            // the new value isn't read then
            var (was, its) = (FindWhere.Bits(named), FindWhere.Bits((Enum)now));
            var size = (was | its) switch { <= 0xFF => 1, <= 0xFFFF => 2, <= uint.MaxValue => 4, _ => 8 };
            if (at + size > data.Length) return null;
            var there = BitConverter.ToUInt64([.. data.AsSpan(at, size), .. new byte[8 - size]]);
            var others = more && FindWhere.IsFlags(old.GetType()) ? there & ~(was | its) : 0;
            return there == (was | others) ? (at, BitConverter.GetBytes(its | others)[..size], now) : null;
        }
        var bytes = BytesOf(old)!;
        if (at + bytes.Length > data.Length || !data.AsSpan(at, bytes.Length).SequenceEqual(bytes)) return null;
        bytes[0] ^= 1;
        if (bytes.Length > 1) bytes[^1] ^= 1;
        object value = old switch
        {
            sbyte => (object)(sbyte)bytes[0],   // object, or every number becomes a double
            byte => bytes[0],
            short => BitConverter.ToInt16(bytes),
            ushort => BitConverter.ToUInt16(bytes),
            int => BitConverter.ToInt32(bytes),
            uint => BitConverter.ToUInt32(bytes),
            long => BitConverter.ToInt64(bytes),
            ulong => BitConverter.ToUInt64(bytes),
            float => BitConverter.ToSingle(bytes),
            _ => BitConverter.ToDouble(bytes),
        };
        return (at, bytes, value);
    }

    // ---- --add-to and --remove-from

    /// <summary>Refuses options for one list that contradict each other, and an entry of a type that the list doesn't take.</summary>
    void CheckEntries(List<Item> its)
    {
        var name = $"{sig}'s {its[0].Field.Field}";
        if (its.GroupBy(i => i.Target!.Value.Key).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new EditRefusedException($"{twice.First().TargetShown} is named twice for {name}.", $"Give each entry once, with {AddTo} or {RemoveFrom}.");
        FindWhere.ListType(its[0].Field.Declared!, out var entry);
        var type = entry.IsGenericType ? entry.GetGenericArguments()[0] : null;
        foreach (var i in its.Where(i => i.Change.Option == AddTo))
            if (type != null) RefuseWrongType(type, i);
    }

    /// <summary>Refuses a record of a type that the link can't name. The answer is check's own: Mutagen's list of the types a link takes misses some that the game's files use.</summary>
    void RefuseWrongType(System.Type link, Item item)
    {
        var path = item.Field.Path;
        var holder = path.Length == 1 ? null : FieldPath.TypesAt(FindWhere.Types.Value[sig].Class, path[..^1].Select(p => new PathPart(p, null, null, null)).ToList()).First();
        RefuseWrongType(sig, link, holder == null ? $"{sig}.{path[0]}" : LinkFields.NameOf(holder, path[^1]), item.Field.Field, item.Target!.Value.Sig!, item.TargetShown);
    }

    /// <param name="name">the field as LinkFields names it, by the part that holds it</param>
    internal static void RefuseWrongType(string sig, System.Type link, string name, string field, string its, string shown)
    {
        if (Checker.AllowedSigs(link) is { } fit && !fit.Contains(its) && Checker.Judge(link, name, its) == "ERROR")
            throw new EditRefusedException($"{shown} is a {its}, and {sig}'s {field} doesn't take that type.", $"Name a record of a type it takes: {string.Join(", ", fit.Order(StringComparer.Ordinal).Take(8))}{(fit.Count > 8 ? " and others" : "")}.");
    }

    /// <summary>The record's fields with the entries of one list added and taken out.</summary>
    List<(string Type, byte[] Data)> Relist(Work w, List<(string Type, byte[] Data)> fields, List<Item> its)
    {
        var (item, list) = (its[0], its[0].List!);
        var name = $"{w.Shown}'s {item.Field.Field}";
        EditRefusedException Odd(string why) => new($"{name} isn't stored as this list is in the game's files ({why}), so it can't be changed.", LeaveOut);
        var tops = Tops(fields);   // a component can hold fields of any type
        var at = tops.Where(t => t.Name == list.Field).Select(t => t.At).ToList();
        if (at.Any(i => fields[i].Data.Length % 4 != 0 || list.OneEach && fields[i].Data.Length != 4)) throw Odd($"a {list.Field} field has an odd size");
        if (at.Count > 1 && (!list.OneEach || at[^1] - at[0] != at.Count - 1)) throw Odd($"it has {list.Field} fields in more than one place");
        var numbers = at.SelectMany(i => Enumerable.Range(0, fields[i].Data.Length / 4).Select(n => LinkPlaces.U32(fields[i].Data, n * 4))).ToList();
        var keys = numbers.Select(KeyOf).ToList();
        if (!keys.SequenceEqual(EntriesOf(item, w.Old))) throw Odd("Mutagen reads other entries");
        if (list.Count != null && at.Count == 1 && (at[0] == 0 || fields[at[0] - 1] is not ({ } before, { Length: 4 } count) || before != list.Count || LinkPlaces.U32(count, 0) != numbers.Count)) throw Odd($"its count ({list.Count}) doesn't fit");
        if (list.Count != null && at.Count == 0 && tops.Any(t => t.Name == list.Count)) throw Odd($"it has a count ({list.Count}) and no entries");

        var gone = its.Where(i => i.Change.Option == RemoveFrom).Select(i => i.Target!.Value.Key).ToHashSet();
        var places = Enumerable.Range(0, keys.Count).Where(i => gone.Contains(keys[i])).ToHashSet();
        var added = its.Where(i => i.Change.Option == AddTo && !keys.Contains(i.Target!.Value.Key)).ToList();
        if (places.Count == 0 && added.Count == 0) return fields;
        if (at.Count == 0 && FieldCompare.IsPartial(w.Old))
            throw new EditRefusedException($"{w.Shown} is a partial form that leaves {item.Field.Field} to its master, and a list of its own would take the master's place.", $"Leave it out with {Where}.");

        // a form list without an AddToList still has the field, with 0 in it: so do all 1142 lists of Starfield.esm
        bool zero = sig == FormListFix.List && list.Field == "ANAM";
        List<uint> now = zero ? [0] : [.. numbers.Where((_, i) => !places.Contains(i)), .. added.Select(i => i.Target!.Value.Number)];
        w.DueLists[item.Top] = (item, now.Select(KeyOf).ToList());
        w.Fewer.UnionWith(new[] { list.Field, list.Count }.OfType<string>().Concat(sig == FormListFix.List ? FormListFix.OfEntry : []));
        foreach (var i in its.Where(i => i.Change.Option == RemoveFrom && keys.Contains(i.Target!.Value.Key)))
            Changes.Add(new(RemoveFrom[2..], w.Key.ToString(), $"{w.Shown}: {item.Field.Field}: {i.TargetShown} taken out, {keys.Count - places.Count} left") { Bulk = (sig, w.EditorId, item.Field.Field, i.Target!.Value.Key.ToString(), null) });
        foreach (var i in added)
            Changes.Add(new(AddTo[2..], w.Key.ToString(), $"{w.Shown}: {item.Field.Field}: {i.TargetShown} added, {now.Count} in all") { Bulk = (sig, w.EditorId, item.Field.Field, null, i.Target!.Value.Key.ToString()) });

        List<(string Type, byte[] Data)> Stored(IEnumerable<uint> entries) => list.OneEach ? entries.Select(n => (list.Field, BitConverter.GetBytes(n))).ToList()
            : [.. list.Count == null ? Array.Empty<(string, byte[])>() : [(list.Count, BitConverter.GetBytes((uint)now.Count))], (list.Field, entries.SelectMany(BitConverter.GetBytes).ToArray())];
        var result = fields.ToList();
        if (at.Count == 0) result.InsertRange(PlaceFor(list, fields, name), Stored(now));
        else if (list.OneEach)
        {
            result.InsertRange(at[^1] + 1, Stored(added.Select(i => i.Target!.Value.Number)));
            result = sig == FormListFix.List && list.Field == FormListFix.Entry ? FormListFix.Without(result, places)
                : zero ? result.Select((f, i) => i == at[0] ? (f.Type, new byte[4]) : f).ToList() : result.Where((_, i) => !places.Contains(i - at[0])).ToList();
        }
        else
        {
            var first = list.Count == null ? at[0] : at[0] - 1;
            result.RemoveRange(first, at[0] - first + 1);
            if (now.Count > 0) result.InsertRange(first, Stored(now));   // the game's files never hold an empty one
        }
        return result;
    }

    FormKey KeyOf(uint number) => number == 0 ? FormKey.Null : PluginEdit.KeyFor(ids, number);

    readonly Dictionary<ListField, (HashSet<string> Before, HashSet<string> After)> orders = [];

    /// <summary>Where a record that lacks the list gets it: after the fields that stand before it, and before those that stand after it, in every record of the
    /// type that has it, in the plugin and its masters. Refused when they don't leave just one place.</summary>
    int PlaceFor(ListField list, List<(string Type, byte[] Data)> fields, string name)
    {
        if (!orders.TryGetValue(list, out var order))
        {
            order = orders[list] = ([], []);
            void Learn(byte[] body)
            {
                var its = Subrecords.Parse(body, out var why);
                if (why != null) return;
                var tops = Tops(its);
                var (first, last) = (tops.FindIndex(t => t.Name == list.Field), tops.FindLastIndex(t => t.Name == list.Field));
                if (first < 0) return;
                order.Before.UnionWith(tops.Take(first).SelectMany(t => new[] { t.Name, t.Pair }));
                order.After.UnionWith(tops.Skip(last + 1).SelectMany(t => new[] { t.Name, t.Pair }));
            }
            foreach (var r in records.Where(r => r.Sig == sig)) Learn(PluginEdit.Body(input, r));
            foreach (var m in masters)
                PluginEdit.WalkMaster(m, masterPath(m)!, masterStyle, (_, f, r) => { if (r.Sig == sig) Learn(PluginEdit.Body(f, r)); });
            Log.Write($"edit: {list.Field} in {sig}: after {string.Join(" ", order.Before.Except(order.After))}; before {string.Join(" ", order.After.Except(order.Before))}; either {string.Join(" ", order.Before.Intersect(order.After))}");
        }
        // a type that stands on both sides (an object template has a FULL too) is known by the field before it
        bool Only(HashSet<string> side, HashSet<string> other, (string Name, string Pair, int At) t) => side.Contains(t.Name) && !other.Contains(t.Name) || other.Contains(t.Name) && side.Contains(t.Pair) && !other.Contains(t.Pair);
        var here = Tops(fields);
        int from = here.FindLastIndex(t => Only(order.Before, order.After, t)) + 1;
        int to = here.FindIndex(t => Only(order.After, order.Before, t));
        if (to < 0) to = here.Count;
        if (order.Before.Count + order.After.Count == 0 || from != to)
            throw new EditRefusedException($"{name} is empty, and the other {sig} records don't show where in it the list goes.", sig == FormListFix.List && order.Before.Count == 0
                ? $"Neither the plugin nor a master has a form list with an entry. Add a plugin that has some as a master first: {MasterList.Add} Starfield.esm." : $"Leave the record out with {Where}, for example {Where} \"{list.Name} exists\", or add the first entry in the Creation Kit.");
        return from == here.Count ? fields.Count : here[from].At;
    }

    /// <summary>The record's fields with a component as one, called BFCB: each with the type before it and its own, and with where it starts.</summary>
    static List<(string Name, string Pair, int At)> Tops(List<(string Type, byte[] Data)> fields)
    {
        var tops = new List<(string Name, string Pair, int At)>();
        bool inside = false;
        for (int i = 0; i < fields.Count; i++)
        {
            if (!inside) tops.Add((fields[i].Type, $"{(tops.Count > 0 ? tops[^1].Name : "")} {fields[i].Type}", i));
            if (fields[i].Type == "BFCB") inside = true;
            if (fields[i].Type == "BFCE") inside = false;
        }
        return tops;
    }

    // ---- the new file

    /// <summary>The record with its new values; null for one that keeps all it has.</summary>
    public PluginEdit.RecordChange? Change(RawRecord rec) => changed.TryGetValue(rec.Offset, out var w) ? new(rec.FormId, _ => w.Body!) { Flags = w.Flags } : null;

    /// <summary>Tells the diff proof which records change. Problem then reads them again.</summary>
    public DiffAllowance Allow(DiffAllowance allow)
    {
        foreach (var w in changed.Values) allow.Changed[PluginEdit.DiffKey(ids, w.Rec.FormId)] = "with the new values";
        return allow;
    }

    /// <summary>Whether a gap warning only says that a list of this edit has fewer entries than its master's.</summary>
    /// <param name="before">the input's warnings: what a record lacked already is named in the new warning again</param>
    public bool Intended(string warning, IEnumerable<string> before) =>
        FormListFix.OnlyLacks(warning, before, where => changed.Values.FirstOrDefault(w => where.StartsWith($"{sig} {w.Rec.FormId:X8} (", StringComparison.Ordinal)) is { } w
            ? w.Fewer : new HashSet<string>());

    /// <summary>What is wrong with the changed records of the new file, or null.</summary>
    /// <param name="file">the new file, under the input's name</param>
    public string? Problem(string file)
    {
        var now = File.ReadAllBytes(file);
        var made = PluginEdit.Layout(now).Records.Where(r => r.Sig == sig).ToLookup(r => r.FormId);
        var bodies = new List<(RawRecord Rec, byte[] Body)>();
        // each record that the report names, and not only the ones that were written
        var reported = Changes.Select(c => c.Record).ToHashSet();
        var its = work.Where(w => reported.Contains(w.Key.ToString())).Union(changed.Values).ToList();
        foreach (var w in its)
        {
            if (made[w.Rec.FormId].ToList() is not [var r]) return $"{w.Shown} isn't in the new file once";
            if (r.Flags != w.Flags || !input.AsSpan((int)w.Rec.Offset + 12, 12).SequenceEqual(now.AsSpan((int)r.Offset + 12, 12))) return $"{w.Shown}'s record header changed";
            var body = PluginEdit.Body(now, r);
            if (!body.AsSpan().SequenceEqual(PluginEdit.PackFields(w.Fields))) return $"{w.Shown} differs in more than its new values";
            bodies.Add((w.Rec, body));
        }
        var after = ReadBack(bodies);
        foreach (var w in its)
            if (Wrong(w, after) is { } why) return $"{w.Shown}: {why}";
        Log.Write($"edit: bulk: second reader: {its.Count} records of the new file are right");
        return null;
    }
}
