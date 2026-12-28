// `edit --type <SIG> [--where "<filter>"]... --set "<field>=<value>" | --add-to "<list>=<record>" | --remove-from "<list>=<record>"`:
// (a set of flags is such a list too: --add-to "Flags=<flag>")
// one change to every record of a type that the plugin holds and that matches the filters.
// Fields have the names `find --where` uses, and the records are found with its search (FindWhere), so a list made with
// `find --plugin` shows what an edit would touch.
// Mutagen says what a field holds but not where. So the place of a value is found by trying: in a small plugin made of the
// records, the bytes that equal the old value are changed, and the place is right when Mutagen then reads just that field
// with just that change. A list is one of a few whose fields are known (Lists). What can't be shown to be right is refused.
// Problem is the second reader for the new file.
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
    /// <summary>Splits "field=value" at the first =. Null, with why, when it isn't one.</summary>
    public static BulkChange? Parse(string option, string text, out string why)
    {
        why = "";
        var at = text.IndexOf('=');
        var example = BulkEdit.ExampleOf(option);
        var field = at < 0 ? "" : text[..at].Trim();
        if (at < 0 || !FindWhere.FieldWord.IsMatch(field)) why = $"{option} needs <{(option == BulkEdit.Set ? "field>=<value" : "list>=<record or flag")}>, for example {option} {example}, not \"{SafeText.OneLine(text)}\".";
        else if (text[(at + 1)..].Trim().Length == 0) why = $"{option} \"{SafeText.OneLine(text)}\" has nothing after the =. {(option == BulkEdit.Set ? "A value can't be emptied" : "Name the record or the flag")}, for example: {option} {example}.";
        if (why != "") return null;
        var value = text[(at + 1)..];
        return new(option, field, text[at - 1] == ' ' && value[0] == ' ' ? value[1..] : value);   // "Name = Big cup", as in --where
    }
}

/// <summary>What the bulk edits of a run change, and in which records.</summary>
public sealed class BulkPlan
{
    public string? Type;
    public List<string> Where = [];
    public List<BulkChange> Changes = [];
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
    public const string Set = "--set", AddTo = "--add-to", RemoveFrom = "--remove-from", Type = "--type", Where = "--where", Preview = "--preview", Overrides = "--as-overrides";
    /// <summary>The options that make a bulk edit.</summary>
    internal static readonly string[] Options = [Set, AddTo, RemoveFrom];
    internal static string ExampleOf(string option) => option == Set ? "\"Weight=2.5\"" : "\"Keywords=MyMod_Keyword\"";

    /// <summary>The types whose records stand in the group of another record, or have such a group that the place in it depends on.</summary>
    internal static readonly HashSet<string> InGroups = [.. Clean.RefSigs, "CELL", "WRLD", "NAVM", "NAVI", "DIAL", "INFO", "SCEN", "DLBR"];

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

    /// <summary>One option as read: the field, its list (null for --set, and for a flag to add or take out), and the record a link names.</summary>
    sealed record Item(BulkChange Change, FindWhere.Filter Field, ListField? List)
    {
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
        public List<(string Type, byte[] Data)> Fields => fields;
        public IMajorRecordGetter Old => old;
        public string? EditorId => editorId;
        public string Shown => CopyRecords.Shown(rec.Sig, EditorId, key);
        /// <summary>--set: what each field reads after it.</summary>
        public List<(Item Item, object Value)> Due { get; } = [];
        public List<Write> Writes { get; } = [];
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

    public List<EditChange> Changes { get; } = [];
    /// <summary>How many records change, and how many were chosen and have it so already.</summary>
    public (int Changed, int Same) Count => (changed.Count, work.Count - changed.Count);
    public IEnumerable<FormKey> ChangedKeys => changed.Values.Select(w => w.Key);
    /// <summary>The files that hold the records new links name.</summary>
    public IEnumerable<(string File, string Option)> Needs => items.Where(i => i.Target?.Sig != null).Select(i => (i.Target!.Value.Key.ModKey.FileName.String, i.Change.Option));
    /// <summary>The same options with each record named by its FormKey, which means the same in every plugin.</summary>
    public List<BulkChange> ByFormKey => items.Select(i => i.Target is { } t ? i.Change with { Value = t.Key.ToString() } : i.Change).ToList();
    /// <summary>How many texts that the game translates --set puts in place of another one.</summary>
    public int TextsReplaced { get; private set; }
    /// <summary>How many of the new texts Windows-1252 can't hold.</summary>
    public int AsUtf8 { get; private set; }

    string Self => SafeText.OneLine(ids.Self);

    BulkEdit(byte[] input, int headerSize, IReadOnlyList<string> masters, IdMap ids, BulkPlan plan, List<RawRecord> records, Action refuseLocalized, Func<string, string?> masterPath, Func<string, Style?> masterStyle)
    {
        (this.input, this.headerSize, this.masters, this.ids, this.plan, this.records, this.refuseLocalized, this.masterPath, this.masterStyle) = (input, headerSize, masters, ids, plan, records, refuseLocalized, masterPath, masterStyle);
        sig = plan.Type!.Trim().ToUpperInvariant();
        withTexts = plan.Overrides && OwnTexts.Needed(input);
        read = new() { MasterFlagsLookup = PluginEdit.MutagenStyles(masters, masterStyle) };
    }

    /// <summary>Finds the records and what changes in each. Throws EditRefusedException when a part of it can't be done.</summary>
    /// <param name="headerSize">the size of the plugin's header record</param>
    /// <param name="refuseLocalized">throws the refusal when the plugin's texts are in .STRINGS files</param>
    /// <param name="folders">where the plugin's masters are, the Data folder last</param>
    public static BulkEdit Plan(byte[] input, int headerSize, List<string> masters, List<RawRecord> records, IdMap ids, BulkPlan plan, Action refuseLocalized, string inputPath,
        Func<string, string?> masterPath, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var bulk = new BulkEdit(input, headerSize, masters, ids, plan, records, refuseLocalized, masterPath, masterStyle);
        var filters = bulk.ReadOptions();
        MasterList.RefuseUnreadable(bulk.Self, masters, masterPath, "its records can't be read in full");
        foreach (var i in bulk.items) bulk.FindTarget(i);
        bulk.Choose(plan.Only ?? bulk.Search(filters, inputPath, folders[^1]), inputPath);
        bulk.Make();
        return bulk;
    }

    // ---- the options

    /// <summary>Checks the type and the names of the fields before any other file is read. Returns the filters.</summary>
    List<FindWhere.Filter> ReadOptions()
    {
        if (!FindWhere.Types.Value.ContainsKey(sig))
            throw new EditRefusedException($"{Type} {SafeText.OneLine(sig)} isn't a record type whose fields can be read.", "Give a four-letter record type, for example MISC.");
        if (InGroups.Contains(sig))
            throw new EditRefusedException($"{Type} {sig} isn't one that {Set}, {AddTo} and {RemoveFrom} change: cells, worldspaces, what is placed in them, and dialogue are left out.",
                "A line's text can be changed with --set-text, and a placed reference's Persistent flag with --persistent. sf-mod-check can't change their other fields yet: use the Creation Kit.");
        var filters = new List<FindWhere.Filter>();
        foreach (var w in plan.Where)
            filters.Add(FindWhere.Parse(w, out var wrong) ?? throw new EditRefusedException(wrong! + ".", $"The filters are the ones of `sf-mod-check find {Type} {sig} {Where}`."));
        if (FindWhere.Check(sig, filters) is { } why) throw new EditRefusedException(why + ".", $"The filters are the ones of `sf-mod-check find {Type} {sig} {Where}`.");
        foreach (var c in plan.Changes) items.Add(ReadOption(c));
        foreach (var g in items.GroupBy(i => i.Field.Field, StringComparer.Ordinal).Where(g => g.Count() > 1 && g.Any(i => i.Change.Option == Set)))
            throw new EditRefusedException($"{Set} names {g.Key} twice.", "Give each field once per run.");
        return filters;
    }

    Item ReadOption(BulkChange c)
    {
        if (c.Field.Split('.')[0].Equals("QuestSubGroupTriggerSpecs", StringComparison.OrdinalIgnoreCase))
            throw new EditRefusedException($"{SafeText.OneLine(c.Field)} isn't stored in the record.", "It is a note of the library that reads the plugin, on where the quest's own records begin.");
        var field = FindWhere.ParseFields([c.Field], out _)![0];
        if (FindWhere.Check(sig, [field], c.Option) is { } why) throw new EditRefusedException(why + ".", $"`sf-mod-check find <record> --full` shows a record's fields with their names.");
        var name = $"{sig}'s {field.Field}";
        var type = field.Declared!;
        var isList = !field.ThroughList && FindWhere.ListType(type, out _);
        if (field.Path is ["MajorRecordFlagsRaw"] or ["IsDeleted"])
            throw new EditRefusedException($"{name} is {(field.Path[0] == "IsDeleted" ? "one of the record's flags" : "the record's flags")}, which {c.Option} can't change.",
                "`sf-mod-check flags` shows them. edit --persistent changes one of them on a placed reference, and edit --remove takes a record out. sf-mod-check can't change the others yet: use the Creation Kit.");
        if (c.Option != Set && (!FindWhere.IsFlags(type) || field.ThroughList))
        {
            var known = Lists.Where(l => l.Types.Split(' ').Contains(sig)).Concat(plan.Single.Select(s => new ListField(s.Name, s.Field, null, true, sig))).ToList();
            return new(c, field, known.Find(l => l.Name == field.Field) ?? throw new EditRefusedException(
                isList || field.ThroughList ? $"{name} is a list that {c.Option} can't change." : $"{name} is {FindWhere.Kind(type)} and no list.",
                (known.Count == 0 ? $"{sig} has no list it can change." : $"In {sig} it can change {string.Join(", ", known.Select(l => l.Name).Order(StringComparer.Ordinal))}.") + (isList || field.ThroughList ? " sf-mod-check can't change this one yet: use the Creation Kit." : $" Use {Set} for a single value.")));
        }
        if (field.Field == "EditorID") throw new EditRefusedException($"{Set} doesn't change EditorIDs.", $"Use {EditorIdRename.Option}.");
        if (isList && Lists.Any(l => l.Name == field.Field && l.Types.Split(' ').Contains(sig)))
            throw new EditRefusedException($"{name} is a list, and {Set} changes one value.", $"Use {AddTo} or {RemoveFrom}.");
        const string Kinds = $"{Set} changes a number, a text, a named value, true or false, a set of flags, a file's path or a link to one record. sf-mod-check can't change this one yet: use the Creation Kit.";
        if (isList || field.ThroughList) throw new EditRefusedException($"{name} is {(isList ? "a list" : "in a list, where a record can have several")}, and {Set} changes one value of a record.", Kinds);
        // a game setting's Data has another type in each kind of setting, so it is looked at in each record
        if (sig != "GMST" && KindOf(type) == null) throw new EditRefusedException($"{name} is {FindWhere.Kind(type)}, which {Set} can't change.", Kinds);
        // Mutagen's own notes on which parts a record has (VersioningBreaks, DNAMDataType) aren't in the file
        if (field.Path[0] is "VirtualMachineAdapter" or "NavmeshGeometry" || field.Path[^1] == "DESTCount" || type.IsEnum && (type.Name == "VersioningBreaks" || type.Name.EndsWith("DataType", StringComparison.Ordinal)))
            throw new EditRefusedException($"{name} says how other data in the record is stored.", $"Leave it as it is: {c.Option} would make that data unreadable.");
        if (sig == "PACK" && field.Path[^1] == nameof(ILocationTargetRadiusGetter.Radius))
            throw new EditRefusedException($"{name} is a whole number in some packages and one with decimals in others, and nothing says which.", "Change it in the Creation Kit.");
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
        if (item.List == null && KindOf(item.Field.Declared!) != typeof(IFormLinkGetter)) return;
        var name = item.Change.Value.Trim();
        if (item.Change.Option == RemoveFrom && FormKey.TryFactory(name, out var key)) item.Target = (key, null, null, 0);
        else
        {
            var its = LinkRedirect.NewTarget(input, records, ids, name, item.Change.Option, masterPath, masterStyle);
            item.Target = (its.Key, its.Sig, its.EditorId, its.Number);
        }
    }

    // ---- the records

    /// <summary>The records that `find --plugin` lists for the type and the filters.</summary>
    IReadOnlyCollection<FormKey> Search(List<FindWhere.Filter> filters, string inputPath, string dataDir)
    {
        if (filters.Count == 0) return records.Where(r => r.Sig == sig && (r.Flags & Flags.Deleted) == 0).Select(r => PluginEdit.KeyFor(ids, r.FormId)).ToHashSet();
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
            return found.Hits.Select(h => h.Key).ToHashSet();
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    /// <summary>Reads the chosen records.</summary>
    void Choose(IReadOnlyCollection<FormKey> chosen, string inputPath)
    {
        if (chosen.Count == 0)
            throw new EditRefusedException($"{Self} holds no {sig} record{(plan.Where.Count > 0 ? $" that matches {string.Join(" and ", plan.Where.Select(w => $"\"{SafeText.OneLine(w.Trim())}\""))}" : "")}.",
                $"`sf-mod-check find --plugin <plugin> {Type} {sig}` lists the ones it holds{(plan.Where.Count > 0 ? $", and takes the same {Where}" : "")}.");
        var raw = records.Where(r => r.Sig == sig).Select(r => (Rec: r, Key: PluginEdit.KeyFor(ids, r.FormId))).Where(r => chosen.Contains(r.Key)).ToList();
        if (raw.GroupBy(r => r.Key).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new EditRefusedException($"{Self} holds {sig} {SafeText.OneLine(twice.Key.ToString())} {twice.Count()} times, so it isn't clear which one counts.", $"Leave it out with {Where}. sf-mod-check can't take just one of them out yet.");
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

    /// <summary>The values of an item's field in one copy of a record; empty when the record doesn't store it.</summary>
    List<object> ValuesOf(Item item, IMajorRecordGetter rec) =>
        (FindWhere.Values(item.Field, [(new(0, ids.Self, false, [], null!), rec)]) ?? []).OfType<object>().Where(v => v is not (ITranslatedStringGetter { String: null } or IFormLinkGetter { FormKeyNullable: null } or IAssetLinkGetter { GivenPath: null })).ToList();

    List<FormKey> EntriesOf(Item item, IMajorRecordGetter rec) =>
        ValuesOf(item, rec).SelectMany(l => l is System.Collections.IEnumerable list ? list.Cast<object>() : [l]).OfType<IFormLinkGetter>().Select(l => l.FormKey).ToList();

    // ---- the changes

    void Make()
    {
        foreach (var g in items.Where(i => i.List == null).GroupBy(i => i.Field.Field, StringComparer.Ordinal)) MakeSet(g.ToList());
        var lists = items.Where(i => i.List != null).GroupBy(i => i.List!).Select(g => g.ToList()).ToList();
        lists.ForEach(CheckEntries);
        foreach (var w in work)
        {
            var fields = w.Fields;
            foreach (var x in w.Writes) fields = With(fields, x.Field, x.At, x.Bytes);
            foreach (var its in lists) fields = Relist(w, fields, its);
            if (w.Writes.Count == 0 && w.DueLists.Count == 0) continue;
            w.Body = PluginEdit.PackFields(fields);
            changed[w.Rec.Offset] = w;
        }
        if (changed.Count == 0)
            throw new EditRefusedException($"{(work.Count == 1 ? $"{work[0].Shown} is so already" : $"all {FormIdChange.Many(work.Count)} {sig} records chosen are so already")}: {string.Join(" and ", items.Select(i => $"{i.Change.Option} {i.Field.Field}"))} would change nothing.",
                "Check the value, or choose other records.");
        var after = ReadBack(changed.Values.Select(w => (w.Rec, w.Body!)).ToList());
        foreach (var w in changed.Values)
            if (Wrong(w, after) is { } why) throw new EditRefusedException($"{w.Shown} can't be changed safely: {why}.", LeaveOut);
        Log.Write($"edit: bulk: {changed.Count} of {work.Count} records change");
    }

    /// <summary>What is wrong with a changed record as Mutagen reads it, or null: each field must have the value asked for, and no other may differ.</summary>
    string? Wrong(Work w, Dictionary<FormKey, IMajorRecordGetter> after)
    {
        if (!after.TryGetValue(w.Key, out var now)) return "Mutagen can't read it then";
        foreach (var (item, value) in w.Due)
            if (ValuesOf(item, now) is not [var its] || !Same(its, value)) return $"its {item.Field.Field} doesn't read {Text(value)} then";
        foreach (var (item, entries) in w.DueLists.Values)
            if (!EntriesOf(item, now).SequenceEqual(entries)) return $"its {item.Field.Field} doesn't read as it should then";
        var asked = w.Due.Select(d => d.Item.Top).Concat(w.DueLists.Keys).ToHashSet();
        if (sig == FormListFix.List && w.DueLists.Count > 0) asked.Add(nameof(IFormListGetter.ConditionalEntries));   // an entry's conditions go with it
        return DiffFields.Differ(w.Old, now).Where(f => !asked.Contains(f)).ToList() is { Count: > 0 } other ? $"its {string.Join(", ", other.Select(f => Misread.NameOf(sig, f)))} would change too" : null;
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

    static string Text(object value) => value switch
    {
        IFormLinkGetter l => l.IsNull ? "none" : $"[{SafeText.OneLine(l.FormKey.ToString())}]",
        ITranslatedStringGetter t => $"\"{SafeText.OneLine(t.String)}\"",
        IAssetLinkGetter path => $"\"{SafeText.OneLine(path.GivenPath)}\"",
        string s => $"\"{SafeText.OneLine(s)}\"",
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
        var missing = new List<Work>();
        var todo = new List<(Work Work, object Old, object New)>();
        foreach (var w in work)
        {
            if (ValuesOf(item, w.Old) is not [var old]) { missing.Add(w); continue; }
            var now = isSet ? NewValue(item, w, old) : WithFlags((Enum)old, its, bits);
            if (!Same(old, now)) todo.Add((w, old, now));
        }
        if (missing.Count > 0)
            throw new EditRefusedException($"{missing.Count} of the {work.Count} records chosen {(missing.Count == 1 ? "doesn't" : "don't")} store {item.Field.Field}, so there is nothing to change in {(missing.Count == 1 ? "it" : "them")}: {Some(missing)}.",
                $"Leave {(missing.Count == 1 ? "it" : "them")} out with {Where}, for example {Where} \"{item.Field.Field} exists\"{(KindOf(item.Field.Declared!) is { IsValueType: true } kind ? $", which also leaves out a {(kind == typeof(bool) ? "false" : "0")}" : "")}.");
        FindPlaces(item, todo);
        foreach (var (w, old, now) in todo)
        {
            w.Due.Add((item, now));
            if (old is ITranslatedStringGetter && Plain(old) != "") TextsReplaced++;
            if (!isSet)
            {
                foreach (var (i, flag) in its.Zip(bits).Where(p => !Same(old, WithFlags((Enum)old, [p.First], [p.Second]))))
                {
                    var (add, name) = (i.Change.Option == AddTo, FindWhere.EnumText(flag));
                    Changes.Add(new(i.Change.Option[2..], w.Key.ToString(), $"{w.Shown}: {item.Field.Field}: {name} {(add ? "added" : "taken out")}, now {Text(now)}") { Bulk = (sig, w.EditorId, item.Field.Field, add ? null : name, add ? name : null) });
                }
                continue;
            }
            var shown = item.Target != null ? item.TargetShown : Text(now);
            Changes.Add(new(Set[2..], w.Key.ToString(), $"{w.Shown}: {item.Field.Field}: {Text(old)} -> {shown}") { Bulk = (sig, w.EditorId, item.Field.Field, Plain(old), item.Target?.Key.ToString() ?? Plain(now)) });
        }
    }

    const string LeaveOut = $"Leave it out with {Where}. sf-mod-check can't change it there yet: use the Creation Kit.";

    static string Some(List<Work> of) => string.Join(", ", of.Take(3).Select(w => w.Shown)) + (of.Count > 3 ? $" and {of.Count - 3} more" : "");

    /// <summary>The flag that --add-to or --remove-from names.</summary>
    Enum FlagOf(Item item)
    {
        if (item.Change.Value.Contains(',')) throw new EditRefusedException($"{item.Change.Option} \"{SafeText.OneLine(item.Change.Value.Trim())}\" names more than one flag.", $"Give {item.Change.Option} once for each flag.");
        var flag = Named(item, item.Field.Declared!);
        return FindWhere.Bits(flag) != 0 ? flag : throw new EditRefusedException($"{SafeText.OneLine(item.Change.Value.Trim())} is no flag.", $"{Set} \"{item.Field.Field}=0\" takes them all out.");
    }

    static Enum WithFlags(Enum old, List<Item> its, List<Enum> flags)
    {
        var bits = FindWhere.Bits(old);
        foreach (var (i, flag) in its.Zip(flags)) bits = i.Change.Option == AddTo ? bits | FindWhere.Bits(flag) : bits & ~FindWhere.Bits(flag);
        return (Enum)Enum.ToObject(old.GetType(), bits);
    }

    /// <summary>The value of this set that an option gives, by a proven name (Misread.ProvenNames) or by its number.</summary>
    Enum Named(Item item, System.Type names)
    {
        var (text, field, flags) = (item.Change.Value.Trim(), item.Field.Field, FindWhere.IsFlags(names));
        var (name, what) = ($"{sig}'s {field}", flags ? "flag" : "value");
        string Number(string of) => (Enum)Enum.Parse(names, of) is var e && flags ? $"0x{FindWhere.Bits(e):X}" : e.ToString("D");
        var known = Misread.ProvenNames(names).ToList();
        foreach (var word in text.Split(',', StringSplitOptions.TrimEntries))
            if (Enum.GetNames(names).FirstOrDefault(n => n.Equals(word, StringComparison.OrdinalIgnoreCase)) is { } open && !known.Contains(open))
                throw new EditRefusedException($"{name} shows {Number(open)} as {open}, but that name isn't proven for Starfield, so {item.Change.Option} doesn't take it.", $"Give the number if it is the {what} you want: {item.Change.Option} \"{field}={Number(open)}\".");
        return FindWhere.EnumOf(text, names) ?? throw new EditRefusedException(Misread.NoSuchName(names, text) is { } gone ? gone + "." : $"{name} has no {what} \"{SafeText.OneLine(text)}\".",
            $"Give a number{(known.Count == 0 ? $". `sf-mod-check find {Type} {sig} --fields {field}` shows what other records have" : $" or a name: {string.Join(", ", known.Select(n => $"{n} ({Number(n)})"))}")}.");
    }

    /// <summary>A value for --json: a text as it is, a link's FormKey, a number, a name as find shows it.</summary>
    static string Plain(object value) => value switch
    {
        IFormLinkGetter l => l.FormKey.ToString(),
        ITranslatedStringGetter t => t.String ?? "",
        IAssetLinkGetter path => path.GivenPath,
        Enum named => FindWhere.EnumText(named),
        bool yes => yes ? "true" : "false",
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

    /// <summary>Finds where each record stores the field, and notes the new bytes. A place that is right in one record is tried first in the others.</summary>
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
            if (left.ContainsKey(w))
                throw new EditRefusedException($"{w.Shown} doesn't seem to store its {item.Field.Field} ({Text(left[w].Old)}) as a value of its own{(left[w].New is Enum big ? $" that can become {Text(big)}" : "")}, so {item.Change.Option} can't change it.", LeaveOut);
        }
        if (todo.Count > 0 && todo[0].New is string && !TextImport.Fits(item.Change.Value)) AsUtf8 += todo.Count;
        Log.Write($"edit: set {item.Field.Field}: {todo.Count} records, stored in {string.Join(", ", known.Select(k => $"{k.Type} #{k.Nth + 1} at byte {k.At}"))}");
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
        var its = item.Target!.Value.Sig!;
        if (Checker.AllowedSigs(link) is { } fit && !fit.Contains(its) && Checker.Judge(link, item.Field.Field, its) == "ERROR")
            throw new EditRefusedException($"{item.TargetShown} is a {its}, and {sig}'s {item.Field.Field} doesn't take that type.", $"Name a record of a type it takes: {string.Join(", ", fit.Order(StringComparer.Ordinal).Take(8))}{(fit.Count > 8 ? " and others" : "")}.");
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
            throw new EditRefusedException($"{name} is empty, and the other {sig} records don't show where in it the list goes.", $"Leave the record out with {Where}, for example {Where} \"{list.Name} exists\", or add the first entry in the Creation Kit.");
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
    public PluginEdit.RecordChange? Change(RawRecord rec) => changed.TryGetValue(rec.Offset, out var w) ? new(rec.FormId, _ => w.Body!) : null;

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
            ? w.DueLists.Values.SelectMany(d => new[] { d.Item.List!.Field, d.Item.List.Count }.OfType<string>().Concat(sig == FormListFix.List ? FormListFix.OfEntry : [])).ToHashSet() : []);

    /// <summary>What is wrong with the changed records of the new file, or null.</summary>
    /// <param name="file">the new file, under the input's name</param>
    public string? Problem(string file)
    {
        var now = File.ReadAllBytes(file);
        var made = PluginEdit.Layout(now).Records.Where(r => r.Sig == sig).ToLookup(r => r.FormId);
        var bodies = new List<(RawRecord Rec, byte[] Body)>();
        foreach (var w in changed.Values)
        {
            if (made[w.Rec.FormId].ToList() is not [var r]) return $"{w.Shown} isn't in the new file once";
            if (!input.AsSpan((int)w.Rec.Offset + 8, 16).SequenceEqual(now.AsSpan((int)r.Offset + 8, 16))) return $"{w.Shown}'s record header changed";
            var body = PluginEdit.Body(now, r);
            if (!body.AsSpan().SequenceEqual(w.Body)) return $"{w.Shown} differs in more than its new values";
            bodies.Add((w.Rec, body));
        }
        var after = ReadBack(bodies);
        foreach (var w in changed.Values)
            if (Wrong(w, after) is { } why) return $"{w.Shown}: {why}";
        Log.Write($"edit: bulk: second reader: {changed.Count} records of the new file are right");
        return null;
    }
}
