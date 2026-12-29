// A change to a record through Mutagen, carried over to the bytes that the plugin stores (0.42.0).
// Mutagen can set nearly every field, but a whole record that it writes has other bytes than the plugin's: links in another form,
// fields it doesn't know left out. So the record is written twice, without the change and with it, and only the difference between
// the two goes into the record's own bytes. What Mutagen loses is lost in both, so it never reaches the file. The result is read
// back and written once more, and that must be the record with the change.
using System.Collections.Concurrent;
using System.Reflection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;
using Field = (string Type, byte[] Data);

namespace SfModCheck;

/// <summary>What a change did to a record, or why it can't be done.</summary>
/// <param name="Old">the old and the new value for --json, as BulkEdit.Plain has them; null for none</param>
/// <param name="What">the same for the report, such as "2 -> 3"</param>
internal sealed record Said(string? Old, string? New, string What)
{
    /// <summary>Why it can't be done, as the end of a sentence, and what to do then (BulkEdit.LeaveOut when null).</summary>
    public string? Refusal { get; init; }
    public string? Fix { get; init; }
    /// <summary>The record has it so already.</summary>
    public bool Same { get; init; }
    /// <summary>The new text, when a text changes; whether it is one that the game translates; and whether it is the path of a file.</summary>
    public string? Text { get; init; }
    public bool Translated { get; init; }
    public bool Path { get; init; }
    /// <summary>What the field holds when that isn't quite what was typed, and the note that says so.</summary>
    public object? Held { get; init; }
    public string? Note { get; init; }

    /// <summary>For packed data: whether the old value is the one of the record's parent, because the record held none of its own.</summary>
    public bool? FromParent { get; init; }

    public static Said No(string why, string? fix = null) => new(null, null, "") { Refusal = why, Fix = fix };
    public static readonly Said Already = new(null, null, "") { Same = true };
}

/// <summary>A record's fields after a change, or the refusal in Said.</summary>
/// <param name="Fewer">the types of the stored fields that it has fewer of than before</param>
internal sealed record Carried(List<Field>? Fields, Said Said, IReadOnlySet<string> Fewer)
{
    /// <summary>New flags for the record's header.</summary>
    public uint? Flags { get; init; }
    /// <summary>The record's fields that changed (Mutagen's names), when the option can't say them before.</summary>
    public IReadOnlySet<string>? Tops { get; init; }
    public static Carried No(Said why) => new(null, why, new HashSet<string>());
}

/// <summary>The run that a change belongs to.</summary>
/// <param name="RefuseTexts">throws the refusal for a plugin whose texts are in .STRINGS files; null when the run has the texts in the records</param>
internal sealed record EditRun(string Sig, Carry Carry, byte[] Input, List<RawRecord> Records, IdMap Ids, Func<string, string?> MasterPath, Func<string, Style?> MasterStyle, Action? RefuseTexts)
{
    /// <summary>The options of the run that change records, in their order.</summary>
    public IReadOnlyList<BulkChange> Asked { get; init; } = [];
    /// <summary>--as-overrides: the change is made once more in a new plugin, which has this one and some of its masters as masters.</summary>
    public bool Overrides { get; init; }
    /// <summary>How many records the options change; 0 until they are chosen.</summary>
    public int Chosen { get; set; }
    /// <summary>What a condition's parameter was before an option for the other one changed the kind of both, by the record and the path (SetCondition).</summary>
    public Dictionary<string, string> Were { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Where the plugin is, with its string tables where the game has them.</summary>
    public string InputPath { get; set; } = "";

    IStringsFolderLookup? tables;
    /// <summary>The texts of a localized plugin, for the report; null when the run has the texts in the records.</summary>
    public IStringsFolderLookup? Tables => RefuseTexts != null && OwnTexts.Needed(Input) ? tables ??= OwnTexts.Tables(InputPath) : null;

    readonly Dictionary<string, (FormKey Key, string Sig, string? EditorId, uint Number)> targets = [];

    /// <summary>The record that an option names, in the plugin or a master of it. Throws EditRefusedException when there is none.</summary>
    public (FormKey Key, string Sig, string? EditorId, uint Number) Target(string name, string option) => targets.TryGetValue(name, out var known) ? known
        : targets[name] = Engine(name) ?? LinkRedirect.NewTarget(Input, Records, Ids, name, option, MasterPath, MasterStyle);

    /// <summary>A record that the game makes itself, such as PlayerRef (000014:Starfield.esm): no plugin holds it.</summary>
    (FormKey Key, string Sig, string? EditorId, uint Number)? Engine(string name)
    {
        const string Game = "Starfield.esm";
        if (!Ids.Self.Equals(Game, StringComparison.OrdinalIgnoreCase) && Ids.List(Style.Full).All(m => !m.Equals(Game, StringComparison.OrdinalIgnoreCase))) return null;
        var key = FormKey.TryFactory(name, out var typed) ? typed : default(FormKey?);
        foreach (var ((file, id), its) in Checker.EngineForms.Value)
            if (key is { } k ? k.ID == id && k.ModKey.FileName.String.Equals(file, StringComparison.OrdinalIgnoreCase) : its.EditorId.Length > 0 && its.EditorId.Equals(name, StringComparison.OrdinalIgnoreCase))
                return (new(ModKey.FromFileName(Game), id), its.Sig, its.EditorId.Length > 0 ? its.EditorId : null, PluginEdit.Encode(Ids, Game, id, Style.Full)!.Value);
        return null;
    }
}

/// <summary>A record that a change is made in.</summary>
/// <param name="Head">the 24 bytes before its fields, with the flags that it has by now</param>
internal sealed record ChosenRecord(RawRecord Rec, FormKey Key, string? EditorId, string Shown, byte[] Head);

/// <summary>One option of a bulk edit that goes through Carry. The file of each option has its own (SetField is --set's), and BulkEdit does the rest:
/// it chooses the records, calls Apply in each in the order of the options, reads the result again and reports it.</summary>
/// <param name="Top">Mutagen's name of the record's field that changes</param>
/// <param name="Shown">the field as the report names it</param>
internal abstract class FieldChange(BulkChange asked, string top, string shown)
{
    public BulkChange Asked => asked;
    public string Top => top;
    public string Shown => shown;
    /// <summary>Mutagen's names of other fields that change with it.</summary>
    public virtual string[] With => [];
    public IEnumerable<string> Tops => With.Prepend(Top);
    /// <summary>Whether the path can mean another place after each option, so that it may be given again.</summary>
    public bool Moves => asked.Path.Any(p => p.Picks);
    /// <summary>The records that new links name.</summary>
    public virtual IEnumerable<FormKey> Named => [];
    /// <summary>The option with each record named by its FormKey, which means the same in every plugin.</summary>
    public virtual BulkChange ByFormKey => asked;
    /// <summary>Called once, when the plugin's masters are known to be readable and before the records are chosen.</summary>
    public virtual void Ready(EditRun run) { }
    /// <summary>Makes the change on the copy of a record that Mutagen reads.</summary>
    protected virtual Said Make(EditRun run, ChosenRecord rec, IMajorRecord copy) => throw new NotSupportedException();
    /// <summary>Makes the change in a record's stored fields: through Make and Carry, or in another way.</summary>
    public virtual Carried Apply(EditRun run, ChosenRecord rec, List<Field> fields) => run.Carry.Change(run.Sig, rec.Head, fields, Tops.ToHashSet(), copy => Make(run, rec, copy));
}

/// <summary>Changes the records of one plugin.</summary>
sealed class Carry
{
    readonly IReadOnlySeparatedMasterPackage package;
    readonly ModKey self;
    readonly IdMap ids;

    public Carry(IdMap ids, IReadOnlyList<string> masters, Func<string, Style?> masterStyle, IEnumerable<RawRecord> records)
    {
        this.ids = ids;
        self = ModKey.FromFileName(ids.Self);
        var style = ids.SelfStyle switch { Style.Light => MasterStyle.Small, Style.Medium => MasterStyle.Medium, _ => MasterStyle.Full };
        package = SeparatedMasterPackage.Factory(GameRelease.Starfield, self, style, new MasterReferenceCollection(self, masters.Select(m => new MasterReference { Master = ModKey.FromFileName(m) })),
            PluginEdit.MutagenStyles(masters, masterStyle));
        if (ids.SelfStyle == Style.Full) return;
        var own = new Dictionary<uint, uint>();
        foreach (var r in records)
            if (PluginEdit.KeyFor(ids, r.FormId) is var key && key.ModKey == self) own[key.ID] = r.FormId;
        package = new OwnNumbers(package, id => own.TryGetValue(id, out var number) ? number : PluginEdit.Encode(ids, ids.Self, id, ids.SelfStyle)!.Value);
    }

    // ---- one record, read and written alone

    static readonly ConcurrentDictionary<string, MethodInfo> readers = new();

    /// <summary>The method of a record's class that reads one. A setting and an object mod are of several classes, and the class they are built on picks the right one.</summary>
    static MethodInfo ReaderOf(string sig) => readers.GetOrAdd(sig, static s =>
    {
        var c = FindWhere.Types.Value[s].Class;
        return (s is "GMST" or "OMOD" ? c.BaseType! : c).GetMethod("CreateFromBinary", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly, [typeof(MutagenFrame), typeof(TypedParseParams)])!;
    });

    /// <summary>A record as Mutagen reads it, alone, without the components it doesn't know. It works for a cell, a placed object and a line too, which a plugin with one group can't hold.</summary>
    /// <param name="head">the 24 bytes before the record's fields</param>
    /// <param name="texts">a localized plugin's string tables; without them its texts read as the bytes of their numbers</param>
    public IMajorRecord Read(string sig, ReadOnlySpan<byte> head, List<Field> fields, IStringsFolderLookup? texts = null)
    {
        var body = PluginEdit.PackFields(Known(fields));
        byte[] bytes = [.. head, .. body];
        BitConverter.GetBytes((uint)body.Length).CopyTo(bytes, 4);
        BitConverter.GetBytes(BitConverter.ToUInt32(bytes, 8) & ~Flags.Compressed).CopyTo(bytes, 8);
        var frame = new MutagenFrame(new MutagenMemoryReadStream(bytes, new ParsingMeta(GameConstants.Starfield, self, package) { StringsLookup = texts }));
        var rec = (IMajorRecord)ReaderOf(sig).Invoke(null, [frame, default(TypedParseParams)])!;
        // an entry's chance is in whole percents, and Mutagen writes 29%, 57% and 58% one lower than it read them
        if (sig is "LVLI" or "LVLN" or "LVLP" or "LVLB" or "LVSC")
            foreach (var entry in rec.GetType().GetProperty(nameof(ILeveledItem.Entries))!.GetValue(rec) as System.Collections.IEnumerable ?? Array.Empty<object>())
                if (entry.GetType().GetProperty(nameof(LeveledItemEntry.ChanceNone)) is { } chance) chance.SetValue(entry, FieldSet.Moved(chance.GetValue(entry)!, FieldSet.Hair));
        return rec;
    }

    static List<Field> Known(List<Field> fields)
    {
        if (!fields.Any(f => f.Type == "BFCB" && !ReadRepair.Knows(ReadRepair.ComponentName(f.Data)))) return fields;
        var known = new List<Field>();
        bool unknown = false;
        foreach (var f in fields)
        {
            if (f.Type == "BFCB") unknown = !ReadRepair.Knows(ReadRepair.ComponentName(f.Data));
            if (!unknown) known.Add(f);
            if (f.Type == "BFCE") unknown = false;
        }
        return known;
    }

    List<Field> Written(IMajorRecord rec) => PatchFields.Written(rec, package).ConvertAll(f => (Type: f.Sig, f.Data));

    /// <summary>Links to a light or medium plugin's own records with the numbers that they have in it. Mutagen writes most of them as a full plugin's.</summary>
    sealed class OwnNumbers(IReadOnlySeparatedMasterPackage all, Func<uint, uint> number) : IReadOnlySeparatedMasterPackage
    {
        public ModKey CurrentMod => all.CurrentMod;
        public IReadOnlyMasterReferenceCollection Raw => all.Raw;
        public bool TryLookupModKey(ModKey modKey, bool reference, out MasterStyle style, out uint index) => all.TryLookupModKey(modKey, reference, out style, out index);
        public FormKey GetFormKey(FormID formId, bool reference) => all.GetFormKey(formId, reference);
        public FormID GetFormID(FormKey formKey) => formKey.ModKey == CurrentMod ? new(number(formKey.ID)) : all.GetFormID(formKey);
    }

    // ---- a change

    /// <summary>Makes a change on the copy of a record that Mutagen reads, and puts what it changes into the record's own bytes.</summary>
    /// <param name="tops">the record's fields that may change (Mutagen's names)</param>
    /// <param name="change">changes the copy and says what it did</param>
    /// <param name="held">looks at the record as it is stored then, and whether its bytes changed: what is to be said instead, or null. A field can be smaller than what Mutagen's copy holds</param>
    public Carried Change(string sig, ReadOnlySpan<byte> head, List<Field> fields, IReadOnlySet<string> tops, Func<IMajorRecord, Said> change, Func<IMajorRecord, bool, Said?>? held = null)
    {
        static Carried No(string why) => Carried.No(Said.No(why));
        List<Field> before, after;
        IMajorRecord old;
        Said said;
        try
        {
            old = Read(sig, head, fields);
            before = Written(old);
            var copy = Read(sig, head, fields);
            said = change(copy);
            if (said.Refusal != null || said.Same) return Carried.No(said);
            after = Written(copy);
        }
        catch (Exception e) when (e is not EditRefusedException && Fatal.Recoverable(e))
        {
            Log.Write($"edit: carry: {e}");
            return No($"Mutagen can't write it ({SafeText.OneLine((e.InnerException ?? e).Message.Split('\n')[0].Trim())})");
        }
        if (Same(before, after)) return Carried.No(held?.Invoke(old, false) ?? Said.No("Mutagen doesn't write a new value there"));
        var (now, why) = Put(fields, before, after);
        if (now == null) return No(why!);
        if (FieldCompare.IsPartial(old) && now.Any(f => fields.All(x => x.Type != f.Type))) return No("it is a partial form that leaves this to its master, and a value of its own would take the master's place");
        IMajorRecord made;
        try
        {
            made = Read(sig, head, now);
            if (!Same(Written(made), after)) return No("it doesn't read as it should then");
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { return No("Mutagen can't read it then"); }
        if (DiffFields.Differ(old, made).Where(f => !tops.Contains(f) && !IsShadow(f)).ToList() is { Count: > 0 } other)
            return No($"its {string.Join(", ", other.Select(f => Misread.NameOf(sig, f)))} would change too");
        if (held?.Invoke(made, true) is { } its)
        {
            if (its.Refusal != null) return Carried.No(its);
            said = its;
        }
        var left = now.ToLookup(f => f.Type);
        return new(now, said, fields.GroupBy(f => f.Type).Where(g => left[g.Key].Count() < g.Count()).Select(g => g.Key).ToHashSet());
    }

    /// <summary>Whether Mutagen makes this field from another one, so it changes with that one: a name again, and the number in a game setting's Data.</summary>
    public static bool IsShadow(string field) => field is "TitleString" or "RawData";

    static bool Same(List<Field> a, List<Field> b) => a.Count == b.Count && a.Zip(b).All(p => Same(p.First, p.Second));
    static bool Same(Field a, Field b) => a.Type == b.Type && a.Data.AsSpan().SequenceEqual(b.Data);

    /// <summary>The pairs of equal places of two rows, in order, as many as there can be; null when the rows are too long to compare.</summary>
    static List<(int A, int B)>? Pairs(int n, int m, Func<int, int, bool> equal)
    {
        int first = 0, last = 0;
        while (first < n && first < m && equal(first, first)) first++;
        while (last < n - first && last < m - first && equal(n - 1 - last, m - 1 - last)) last++;
        var pairs = Enumerable.Range(0, first).Select(i => (i, i)).ToList();
        var (x, y) = (n - first - last, m - first - last);
        if ((long)x * y > 16_000_000) return null;
        var best = new int[x + 1, y + 1];
        for (int i = x - 1; i >= 0; i--)
            for (int j = y - 1; j >= 0; j--)
                best[i, j] = equal(first + i, first + j) ? best[i + 1, j + 1] + 1 : Math.Max(best[i + 1, j], best[i, j + 1]);
        for (int i = 0, j = 0; i < x && j < y;)
            if (equal(first + i, first + j)) pairs.Add((first + i++, first + j++));
            else if (best[i + 1, j] >= best[i, j + 1]) i++;
            else j++;
        pairs.AddRange(Enumerable.Range(0, last).Select(i => (n - last + i, m - last + i)));
        return pairs;
    }

    /// <summary>The difference between two writes of a record put into its own fields; null with the reason when a place for it isn't found.</summary>
    /// <param name="stored">the record's fields as the plugin has them</param>
    internal (List<Field>? Fields, string? Why) Put(List<Field> stored, List<Field> before, List<Field> after)
    {
        const string TooLong = "it is too long to compare", NoPlace = "the plugin stores it in another way than Mutagen writes it";
        // where each written field is in the plugin's: by its type and its place among the others
        if (Pairs(before.Count, stored.Count, (i, j) => before[i].Type == stored[j].Type) is not { } places || Pairs(before.Count, after.Count, (i, j) => Same(before[i], after[j])) is not { } kept) return (null, TooLong);
        var at = places.ToDictionary(p => p.A, p => p.B);
        // and one that stands elsewhere than Mutagen writes it, when there are as many of its type
        foreach (var type in before.GroupBy(f => f.Type).Select(g => g.Key))
        {
            List<int> Of(List<Field> all) => Enumerable.Range(0, all.Count).Where(i => all[i].Type == type).ToList();
            var (its, there) = (Of(before), Of(stored));
            if (its.Count == there.Count) foreach (var (a, b) in its.Zip(there)) at[a] = b;
        }
        var stay = kept.Select(k => k.A).ToHashSet();
        // a row that moves or is copied keeps its bytes, also what Mutagen doesn't read of them
        byte[] Added(Field f) => Enumerable.Range(0, before.Count).Where(i => at.ContainsKey(i) && Same(before[i], f)).OrderBy(stay.Contains).Select(i => stored[at[i]].Data).FirstOrDefault() ?? f.Data;
        var result = stored.ConvertAll(f => new List<Field> { f });
        result.Insert(0, []);   // what comes before the first field
        int from = 0, to = 0;   // the first fields of both that aren't looked at yet
        foreach (var (a, b) in kept.Append((before.Count, after.Count)))
        {
            // between two fields that stay: a field that changes is one of the same type in both, and the others go or come
            var (gone, come) = (from, to);
            if (Pairs(a - from, b - to, (i, j) => before[gone + i].Type == after[come + j].Type) is not { } changed) return (null, TooLong);
            foreach (var (x, y) in changed.Select(p => (gone + p.A, come + p.B)).Append((a, b)))
            {
                for (; from < x; from++)
                {
                    if (!at.TryGetValue(from, out var place)) return (null, NoPlace);
                    result[place + 1].RemoveAt(0);
                }
                int before1 = -1;
                if (to < y && from > 0 && !at.TryGetValue(from - 1, out before1)) return (null, NoPlace);
                for (; to < y; to++) result[before1 + 1].Add((after[to].Type, Added(after[to])));
                if (x < a)
                {
                    if (!at.TryGetValue(x, out var place)) return (null, NoPlace);
                    if (Splice(stored[place].Data, before[x].Data, after[y].Data) is not { } data) return (null, NoPlace);
                    result[place + 1][0] = (stored[place].Type, data);
                    (from, to) = (x + 1, y + 1);
                }
            }
            (from, to) = (a + 1, b + 1);
        }
        return (result.SelectMany(f => f).ToList(), null);
    }

    /// <summary>The difference between two writes of one field put into the field as it is stored; null when it isn't of the size that Mutagen writes.</summary>
    byte[]? Splice(byte[] stored, byte[] before, byte[] after)
    {
        if (stored.Length != before.Length) return null;
        if (before.Length == after.Length)
        {
            var data = stored.ToArray();
            for (int i = 0; i < data.Length; i++)
            {
                if (before[i] == after[i]) continue;
                if (OtherForm(stored, before, i) is { } at)
                {
                    after.AsSpan(at, 4).CopyTo(data.AsSpan(at));
                    i = at + 3;
                }
                else data[i] = (byte)(stored[i] ^ before[i] ^ after[i]);   // bits that Mutagen doesn't know stay as they are
            }
            return data;
        }
        int start = 0, end = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
        while (end < before.Length - start && end < after.Length - start && before[^(end + 1)] == after[^(end + 1)]) end++;
        var middle = after[start..^end];
        // several places can change (a count and a row), and what is between them stays as the plugin has it
        if (!stored.AsSpan(start..^end).SequenceEqual(before.AsSpan(start..^end)))
        {
            if (Pairs(before.Length - start - end, middle.Length, (i, j) => before[start + i] == after[start + j]) is not { } pairs) return null;
            foreach (var (a, b) in pairs) middle[b] = stored[start + a];
        }
        return [.. stored[..start], .. middle, .. stored[^end..]];
    }

    /// <summary>Where a link over this byte starts that is stored in another form than Mutagen writes it, or null.</summary>
    int? OtherForm(byte[] stored, byte[] before, int at)
    {
        for (int i = Math.Max(0, at - 3); i <= at && i + 4 <= stored.Length; i++)
            if (LinkPlaces.U32(stored, i) is var x && LinkPlaces.U32(before, i) is var y && x != y && ids.Decode(x).File != null && ids.Decode(y).File != null && PluginEdit.KeyFor(ids, x) == PluginEdit.KeyFor(ids, y)) return i;
        return null;
    }
}
