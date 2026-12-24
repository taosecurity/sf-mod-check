// `edit --restore-names` (0.37.0): gives each record the plugin overrides the name (FULL) its master has, byte for byte.
// The master's copy is the one in the last master of the list that has the record, as in the gap check. A partial form without a name keeps the
// name of the copy before it. Most official plugins are localized: their FULL is the number of a text in the string tables, and the English text is used.
// Only a name both copies have is changed. Where only one has one, a WARNING says so.
// Problem is the second reader: it reads both names through Mutagen.
// Design: NOTES.md, "0.37.0", "Step 16 (b)".
using BuildKit;
using System.Collections;
using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>An override whose name stays as it is although its master's differs, for the report.</summary>
public sealed record LeftName(string Sig, string Name, string Why)
{
    public override string ToString() => $"{Name} keeps what it has: {Why}";
}

sealed class NameRestore
{
    public const string Option = "--restore-names";
    const string Name = "FULL", NameComponent = "TESFullName_Component";

    /// <param name="Full">the field, as (which FULL of the record, from 0; its bytes), or null without a name</param>
    sealed record Override(RawRecord Rec, FormKey Key, string? EditorId, (int Index, byte[] Data)? Full)
    {
        public string Shown => CopyRecords.Shown(Rec.Sig, EditorId, Key);
    }

    readonly Dictionary<FormKey, string> from = [];   // each changed record, with the master its name comes from

    public List<EditChange> Changes { get; } = [];
    public List<TextTarget> Targets { get; } = [];
    /// <summary>The records of the targets.</summary>
    public List<RawRecord> Records { get; } = [];
    public List<LeftName> Left { get; } = [];

    /// <summary>Where a record's own name is: a FULL that isn't part of an object template (OBTE to STOP), an activity (ATAN to ATAF) or a component,
    /// but for the component that holds a planet's, a star's or a generic form's name. A map marker's name counts as its placed object's.</summary>
    static (int Index, byte[] Data)? Find(List<(string Type, byte[] Data)> fields)
    {
        string component = "";
        bool inside = false;
        int full = -1;
        foreach (var (type, data) in fields)
            switch (type)
            {
                case "BFCB": component = Encoding.ASCII.GetString(data).TrimEnd('\0'); break;
                case "BFCE": component = ""; break;
                case "OBTE" or "ATAN": inside = true; break;
                case "STOP" or "ATAF": inside = false; break;
                case Name:
                    full++;
                    if (component == NameComponent || component == "" && !inside) return (full, data);
                    break;
            }
        return null;
    }

    static bool Is(RawRecord r, uint flag) => (r.Flags & flag) != 0;

    /// <summary>Finds the names that change. Throws EditRefusedException when there are none.</summary>
    /// <param name="masters">the plugin's master list, in its order</param>
    public static NameRestore Plan(byte[] input, List<RawRecord> records, IdMap ids, List<string> masters, Func<string, string?> masterPath, Func<string, Style?> masterStyle)
    {
        var self = SafeText.OneLine(ids.Self);
        MasterList.RefuseUnreadable(self, masters, masterPath, "the names in it can't be read");
        var plan = new NameRestore();
        var open = new Dictionary<FormKey, Override>();
        foreach (var r in records)
        {
            if (Is(r, Flags.Deleted) || ids.DecodeAsRead(r.FormId).File == ids.Self) continue;
            var fields = Subrecords.Parse(PluginEdit.Body(input, r), out var why);
            if (why != null) throw new EditRefusedException($"{r.Sig} {r.FormId:X8}'s fields don't add up ({why}).", "Run `sf-mod-check check` on the plugin; the record is damaged.");
            var full = Find(fields);
            if (full == null && Is(r, FieldCompare.PartialFormFlag)) continue;   // it has its master's name already
            var edid = fields.Find(f => f.Type == "EDID").Data is { Length: > 1 } e ? Encoding.UTF8.GetString(e).TrimEnd('\0') : null;
            open[PluginEdit.KeyFor(ids, r.FormId)] = new(r, PluginEdit.KeyFor(ids, r.FormId), edid, full);
        }
        int overrides = open.Count, named = open.Values.Count(o => o.Full != null);

        foreach (var master in Enumerable.Reverse(masters))
        {
            if (open.Count == 0) break;
            var path = masterPath(master)!;
            var wanted = open.Keys.Select(k => k.ID).ToHashSet();
            MasterText? text = null;
            PluginEdit.WalkMaster(master, path, masterStyle, (its, f, r) =>
            {
                if (!wanted.Contains(PluginEdit.DecodeFor(its, r.FormId).Local) || !open.TryGetValue(PluginEdit.KeyFor(its, r.FormId), out var mine)) return;
                var name = Find(Subrecords.Parse(PluginEdit.Body(f, r), out _));
                if (name == null && Is(r, FieldCompare.PartialFormFlag)) return;   // the copy before it has the name
                open.Remove(mine.Key);
                if (Is(r, Flags.Deleted)) return;
                if (name == null)
                {
                    if (mine.Full != null) plan.Left.Add(new(mine.Rec.Sig, mine.Shown, $"the copy in {SafeText.OneLine(master)} has no name"));
                    return;
                }
                var bytes = (text ??= new(master, path)).Of(name.Value.Data);
                if (bytes == null) plan.Left.Add(new(mine.Rec.Sig, mine.Shown, $"the text of its name isn't in {SafeText.OneLine(master)}'s English string table"));
                else if (mine.Full is not { } old) plan.Left.Add(new(mine.Rec.Sig, mine.Shown, $"it has no name, and the copy in {SafeText.OneLine(master)} is called \"{Text(bytes)}\"; add the name in the Creation Kit or xEdit if it is missing"));
                else if (!old.Data.AsSpan().SequenceEqual(bytes)) plan.Add(mine, old, bytes, master, text.Localized);
            });
        }
        foreach (var o in open.Values.Where(o => o.Full != null)) plan.Left.Add(new(o.Rec.Sig, o.Shown, "no master has this record"));
        Log.Write($"edit: restore-names: {overrides} overrides looked up, {named} with a name; {plan.Targets.Count} names change, {plan.Left.Count} stay with a warning");
        foreach (var l in plan.Left) Log.Write($"edit: restore-names: {l}");
        if (plan.Targets.Count == 0)
            throw new EditRefusedException(named == 0 ? $"{self} overrides no record with a name of its own." : $"every name in {self}'s overrides that can be restored is its master's already.",
                $"Leave out {Option}.{(plan.Left.Count > 0 ? $" {plan.Left.Count} record{(plan.Left.Count == 1 ? "" : "s")} can't be compared: {string.Join("; ", plan.Left.Take(3))}{(plan.Left.Count > 3 ? "; --log lists the others" : "")}." : "")}");
        return plan;
    }

    static string Text(byte[] name) => SafeText.OneLine(ForbiddenText.Decode(name).TrimEnd('\0'));

    void Add(Override o, (int Index, byte[] Data) old, byte[] bytes, string master, bool localized)
    {
        Targets.Add(new(o.Rec.FormId, o.Rec.Sig, Name, old.Index, bytes));
        Records.Add(o.Rec);
        from[o.Key] = master;
        var (was, now) = (ForbiddenText.Decode(old.Data).TrimEnd('\0'), ForbiddenText.Decode(bytes).TrimEnd('\0'));
        Changes.Add(new(Option[2..], o.Key.ToString(), $"{o.Shown}: \"{SafeText.OneLine(was)}\" -> \"{SafeText.OneLine(now)}\" ({(localized ? "the English text of " : "from ")}{SafeText.OneLine(master)})")
            { Named = (o.Rec.Sig, o.EditorId, was, now, master) });
    }

    /// <summary>The bytes of a master's names. A localized master has them in its string tables: loose files in the Strings folder, or in the archives beside it.</summary>
    sealed class MasterText
    {
        readonly StringsFolderLookupOverlay? tables;
        public bool Localized => tables != null;

        public MasterText(string master, string path)
        {
            if ((RawHeader.Read(path)!.Flags & Flags.Localized) == 0) return;
            var folder = DataFolder.AssetDirOf(path);
            tables = StringsFolderLookupOverlay.TypicalFactory(GameRelease.Starfield, ModKey.FromFileName(master), folder, DataFolder.ReadParams(path).StringsParam);
            if (!tables.AvailableLanguages(StringsSource.Normal).Contains(Language.English))
                throw new EditRefusedException($"{SafeText.OneLine(master)} is localized, and its English texts (Strings\\{SafeText.OneLine(Path.GetFileNameWithoutExtension(master))}_en.STRINGS) aren't in {SafeText.OneLine(folder)} or an archive there, so its names can't be read.",
                    "Give the folder that holds the master and its archives with --masters-dir, or --data for the game's Data folder.");
        }

        /// <summary>The name as a plugin that isn't localized stores it; null when the string tables don't have it.</summary>
        public byte[]? Of(byte[] field)
        {
            if (tables == null) return field;
            if (field.Length != 4) return null;
            var id = LinkPlaces.U32(field, 0);
            if (id == 0) return [0];   // an empty name
            // the official English tables are Windows-1252, as a plugin's own texts are (73 of their texts have letters outside ASCII), and Mutagen reads
            // them so; back in that code page the bytes are the table's own, whatever they are
            return tables.TryLookup(StringsSource.Normal, Language.English, id, out var text) ? [.. ForbiddenText.Cp1252.GetBytes(text), 0] : null;
        }
    }

    /// <summary>What is wrong with the new file's names, or null: Mutagen must read the same name in the new file as in the master.</summary>
    /// <param name="file">the new file, under the input's name</param>
    /// <param name="game">the masters</param>
    public string? Problem(string file, MasterSet game)
    {
        static string? NameOf(IMajorRecordGetter r) => r is IPlacedObjectGetter placed ? placed.MapMarker?.Name?.String
            : (r as INamedGetter)?.Name ?? (r.GetType().GetProperty("Components")?.GetValue(r) as IEnumerable)?.OfType<IFullNameComponentGetter>().FirstOrDefault()?.Name?.String;
        foreach (var m in GameData.HeaderMasters(file)) game.Open(m);   // Mutagen reads the new file only with all of its masters open
        var caches = from.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(m => m, m => game.Open(m).ToImmutableLinkCache(), StringComparer.OrdinalIgnoreCase);
        using var made = game.OpenPlugin(file);
        int seen = 0;
        foreach (var r in made.EnumerateMajorRecords().Where(r => from.ContainsKey(r.FormKey)))
        {
            var shown = SafeText.OneLine($"{r.EditorID} [{r.FormKey}]");
            if (!caches[from[r.FormKey]].TryResolve(r.FormKey, r.Registration.GetterType, out var its)) return $"Mutagen doesn't find {shown} in {from[r.FormKey]}";
            if ((NameOf(r) ?? "") != (NameOf(its) ?? "")) return $"{shown} is called \"{SafeText.OneLine(NameOf(r))}\" in the new file and \"{SafeText.OneLine(NameOf(its))}\" in {from[r.FormKey]}";
            seen++;
        }
        Log.Write($"edit: restore-names: second reader: {seen} names of the new file are their masters'");
        return seen == from.Count ? null : $"Mutagen finds {seen} of the {from.Count} records with a restored name";
    }
}
