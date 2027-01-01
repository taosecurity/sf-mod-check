// `edit --copy-field "<field>=<record>"` (0.42.0): gives the chosen records a field as another record has it. And `--set "EditorID=<name>"`: a new name for one record.
// The other record is one of the plugin's, or of a master's. It is read again for each chosen record, and the field moves from that copy into the chosen
// record's; Carry.cs brings the difference into the stored bytes. Links are FormKeys there, so they keep naming the same records. What holds a record's
// number in another way, or a text's number, is refused when it would mean something else in this plugin. So is a list when something else in the record
// goes by the numbers of its rows (Numbers in ListRows.cs): such a number is never left wrong.
using System.Collections;
using System.Text;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

static class CopyField
{
    public const string Option = "--copy-field";
    const string Look = "`sf-mod-check find <record> --full` shows a record's fields with their names.";

    /// <summary>Checks the option before any other file is read. Throws EditRefusedException when it can't be done.</summary>
    internal static FieldChange Read(BulkChange change, string sig)
    {
        var rec = FindWhere.Types.Value[sig].Class;
        if (FieldPath.Of(change.Field, rec, sig, Option, out var why) is not { } path) throw new EditRefusedException(why + ".", Look);
        var shown = string.Join(".", path.Select(p => p.Text));
        var name = $"{sig}'s {shown}";
        if (path[0].Name is nameof(IMajorRecordGetter.EditorID)) throw new EditRefusedException($"{Option} doesn't copy EditorIDs: each record has its own.", $"Give one record a new one with {BulkEdit.Set} \"EditorID=<new name>\".");
        if (path[0].Name is nameof(IMajorRecordGetter.MajorRecordFlagsRaw) or nameof(IMajorRecordGetter.IsDeleted)) throw new EditRefusedException($"{Option} doesn't copy a record's flags.", $"Change one flag with {BulkEdit.AddTo} or {BulkEdit.RemoveFrom} \"{nameof(IMajorRecordGetter.MajorRecordFlagsRaw)}=<flag>\".");
        if (path.Any(p => p.Picks) || path.SkipLast(1).Any(p => p.List)) throw new EditRefusedException($"{name} is in a list, and {Option} copies a whole field.", $"Copy the whole list: {Option} \"{path[0].Shown}={SafeText.OneLine(change.Value)}\".");
        var types = FieldPath.TypesAt(rec, path);
        foreach (var t in types) SetField.RefuseFixed(sig, [.. path.Select(p => p.Name)], t, name, Option);
        return new FieldCopy(change, path, shown, types);
    }

    /// <summary>--set "EditorID=...": a new name for one record.</summary>
    internal static FieldChange ReadName(BulkChange change, string sig)
    {
        var name = change.Value.Trim();
        if (sig == "GMST") throw new EditRefusedException($"{BulkEdit.Set} doesn't change a game setting's EditorID: {EditorIdRenamer.GameSetting}.", "Make a new setting in the Creation Kit.");
        if (EditorIdPrefix.BadPrefix(name) != null) throw new EditRefusedException($"An EditorID has no spaces or control characters, and \"{SafeText.OneLine(name)}\" has one.", $"Write it like this: {BulkEdit.Set} \"EditorID=MyMod_NewName\".");
        return new NewName(change, name);
    }

    const string Diff = "ReflectionDiff", Parent = "ReflectionParent";

    /// <summary>Why --set can't give a record this ReflectionParent (RFDP), or --clear take it out, or null. The block in its ReflectionDiff (RDIF) names the parent too (in each of the 1,274 blocks of
    /// Starfield.esm and ShatteredSpace.esm the same one), and says what differs from it.</summary>
    /// <param name="now">the record's fields with the new parent, or without one</param>
    internal static Said? OtherParent(EditRun run, RawRecord rec, List<(string Type, byte[] Data)> now)
    {
        static byte[]? In(List<(string Type, byte[] Data)> fields, string type) => fields.Find(f => f.Type == type).Data;
        // whether a record with these fields has a block that names this parent
        static bool Names(List<(string Type, byte[] Data)> fields, uint parent) => In(fields, "RDIF") is { } block && PackedData.Read(block) is { } read
            && PackedSources.Members(read.Root).Any(m => m.Part is { Field.Name: "pParent", Value: ReflectionRef { Target: ReflectionScalar { Value: uint its } } } && its == parent);
        var link = In(now, "RFDP") is { Length: 4 } its ? its : new byte[4];
        if (In(now, "RDIF") == null || LinkPlaces.U32(link, 0) is var parent && Names(now, parent)) return null;
        const string Why = $"its {Diff} says what differs from the parent that it has now, and names that one too";
        if (parent == 0) return Said.No(Why, $"Take both out: {ListRows.Clear} \"{Diff}\" {ListRows.Clear} \"{Parent}\".");
        // a copy of both fields works from a record of this plugin, and not in a plugin of overrides
        var from = run.Records.Where(r => !run.Overrides && r.Sig == rec.Sig && (r.Flags & 0x20) == 0 && Subrecords.Parse(PluginEdit.Body(run.Input, r), out _) is var other && Names(other, parent) && link.AsSpan().SequenceEqual(In(other, "RFDP")))
            .Select(r => SafeText.OneLine(PluginEdit.KeyFor(run.Ids, r.FormId).ToString())).FirstOrDefault();
        return Said.No(Why, from == null ? InTheKit : $"Copy both from a record that has that parent: {Option} \"{Diff}={from}\" {Option} \"{Parent}={from}\".");
    }

    const string InTheKit = "Copy it in the Creation Kit.";

    /// <summary>Every part of a value, with the name of the member that holds it.</summary>
    internal static IEnumerable<(string Name, object Value)> Inside(string name, object? value)
    {
        if (value == null) yield break;
        yield return (name, value);
        var parts = value is IEnumerable rows ? rows.Cast<object?>().Select(r => (name, r))
            : value.GetType().Namespace?.StartsWith("Mutagen", StringComparison.Ordinal) == true && !value.GetType().IsEnum ? FieldCompare.NestedProperties(value.GetType()).Select(p => (p.Name, p.GetValue(value))) : [];
        foreach (var (its, part) in parts)
            foreach (var x in Inside(its, part)) yield return x;
    }

    /// <summary>The record that a field is copied from.</summary>
    sealed record Source(IdMap Ids, Carry Carry, byte[] Head, List<(string Type, byte[] Data)> Fields, bool Localized)
    {
        /// <summary>The plugin whose copy of the record it is.</summary>
        public string File => Ids.Self;
    }

    sealed class FieldCopy(BulkChange asked, List<PathPart> path, string shown, List<Type> types) : FieldChange(asked, path[0].Name, shown)
    {
        (FormKey Key, string Sig, string? EditorId, uint Number) from;
        List<Source> copies = [];
        Source source = null!;   // the one of them that holds the field
        LinkPlaces.Found? links;   // the source's, once they are asked for
        readonly HashSet<FormKey> named = [];
        string From => CopyRecords.Shown(from.Sig, from.EditorId, from.Key);

        string NotInFull => $"the library behind sf-mod-check doesn't read all of it in {From}";

        public override IEnumerable<FormKey> Named => named;
        public override BulkChange ByFormKey => Asked with { Value = from.Key.ToString() };

        public override void Ready(EditRun run)
        {
            from = run.Target(Asked.Value, Option);
            if (from.Sig != run.Sig && !(FindWhere.Types.Value.TryGetValue(from.Sig, out var its) && FieldPath.Of(Asked.Field, its.Class, from.Sig, Option, out _) is { } there && FieldPath.TypesAt(its.Class, there).SequenceEqual(types)))
                throw new EditRefusedException($"{From} is a {from.Sig}, which has no {Shown} of the kind that a {run.Sig} has.", $"Name a {run.Sig} record.");
            if (run.Asked.Count(c => c.Option == Option && FieldPath.Of(c.Field, FindWhere.Types.Value[run.Sig].Class, run.Sig, Option, out _)!.Select(p => p.Name).SequenceEqual(path.Select(p => p.Name))) > 1)
                throw new EditRefusedException($"{Option} names {Shown} twice.", "Give each field once per run.");
            copies = Copies(run).ToList();
            if (copies.Count == 0) throw new EditRefusedException($"{From} is a record that the game makes itself, so there is no field to copy.", "Name a record that a plugin holds.");
        }

        /// <summary>The plugin's own copy of the record and those of its masters, the last one first, down to one that is no partial form: such a form leaves the fields that it doesn't hold to the copy before it.</summary>
        IEnumerable<Source> Copies(EditRun run)
        {
            List<(string Type, byte[] Data)> Parsed(byte[] body) => Subrecords.Parse(body, out var why) is var its && why == null ? its : throw new EditRefusedException($"{From} is damaged ({why}).", "Run `sf-mod-check check` on the plugin that holds it.");
            foreach (var r in run.Records.Where(r => PluginEdit.KeyFor(run.Ids, r.FormId) == from.Key))
            {
                yield return new(run.Ids, run.Carry, run.Input.AsSpan((int)r.Offset, 24).ToArray(), Parsed(PluginEdit.Body(run.Input, r)), OwnTexts.Needed(run.Input));
                if ((r.Flags & RecordFlagNames.PartialForm) == 0) yield break;
            }
            foreach (var master in PluginEdit.Layout(run.Input).Masters.AsEnumerable().Reverse())
            {
                Source? found = null;
                var (path, head) = (run.MasterPath(master)!, RawHeader.Read(run.MasterPath(master)!)!);
                PluginEdit.WalkMaster(master, path, run.MasterStyle, (ids, f, r) =>
                {
                    if (found == null && PluginEdit.KeyFor(ids, r.FormId) == from.Key)
                        found = new(ids, new(ids, head.Masters, run.MasterStyle, []), f.Span(r.Offset, 24).ToArray(), Parsed(PluginEdit.Body(f, r)), (head.Flags & Flags.Localized) != 0);
                });
                if (found == null) continue;
                yield return found;
                if ((LinkPlaces.U32(found.Head, 8) & RecordFlagNames.PartialForm) == 0) yield break;
            }
        }

        /// <summary>The field in a copy of the record; null when the copy has none. It is read again each time, so that no two records get the same object.</summary>
        /// <param name="up">how many parts of the path to leave out at its end</param>
        object? ValueIn(Source copy, int up = 0)
        {
            object? value = copy.Carry.Read(from.Sig, copy.Head, copy.Fields);
            foreach (var p in path.SkipLast(up)) value = value?.GetType().GetProperty(p.Name)?.GetValue(value);
            return value is IFormLinkGetter { FormKeyNullable: null } || value is IEnumerable rows && !rows.Cast<object?>().Any() ? null : value;
        }

        /// <summary>Whether the field is the list of components and one of them is unknown to Mutagen, which leaves it out.</summary>
        bool HasUnknown(Source copy) => Top == "Components" && copy.Fields.Any(f => f.Type == "BFCB" && !ReadRepair.Knows(ReadRepair.ComponentName(f.Data)));

        public override Carried Apply(EditRun run, ChosenRecord rec, List<(string Type, byte[] Data)> fields)
        {
            var its = run.Carry.Change(run.Sig, rec.Head, fields, Tops.ToHashSet(), copy => Copy(run, rec, copy, now => DiffFields.Differ(run.Carry.Read(run.Sig, rec.Head, fields), now).Count == 0));
            var brought = its.Fields?.Where(f => !fields.Any(old => old.Type == f.Type && old.Data.AsSpan().SequenceEqual(f.Data))).ToList();
            return brought != null && (RefusedAsStored(run, brought) ?? WithoutItsParent(run, brought, its.Fields!)) is { } why ? Carried.No(why) : its;
        }

        /// <summary>Why the stored fields that the record would get can't go into this plugin, or null. Packed data of another plugin (reflection data, which starts with BETH)
        /// has records' numbers in it. A number that Mutagen doesn't give as a link stays as it is stored, so it has to mean the same record in both plugins; LinkPlaces says where those
        /// numbers are. For --as-overrides the new plugin then gets every master of this one, so that its list
        /// lines up with this one's. That way the preview, which makes only the first of the two changes, says what the run does.</summary>
        Said? RefusedAsStored(EditRun run, List<(string Type, byte[] Data)> brought)
        {
            if (!Elsewhere(run)) return null;
            if (brought.Any(f => f.Data.AsSpan().StartsWith("BETH"u8))) return Said.No(OtherNumber(run), InTheKit);
            if (source.Ids.Decode(0).File == source.File && run.Ids.Decode(0).File == source.File) return null;   // a plugin without masters that is first in both lists, such as Starfield.esm
            if ((links ??= Links(run)) == null) return Said.No($"the links of {From} can't be read", InTheKit);
            var at = LinkPlaces.FieldNumbers(source.Fields.Select(f => f.Type));
            foreach (var p in links.Links.Where(p => p.Unlisted).Concat(links.Unplaced))
            {
                if (p.Field >= 0 && !brought.Any(f => f.Type == source.Fields[at[p.Field]].Type && (p.Text > 0 || p.At + 4 <= f.Data.Length && LinkPlaces.U32(f.Data, p.At) == p.Number))) continue;
                var (there, here) = (PluginEdit.KeyFor(source.Ids, p.Number), PluginEdit.KeyFor(run.Ids, p.Number));
                if (run.Overrides) named.UnionWith(new[] { Style.Full, Style.Medium, Style.Light }.SelectMany(run.Ids.List).Select(m => new FormKey(ModKey.FromFileName(m), 0)));
                if (p.Voice ? p.Sound?.Equals(VoiceFile.Of(p.Number, run.Ids)) == true : there == here) continue;
                return Said.No(p.Voice || Lists(run, there) ? OtherNumber(run) : NoMaster(run, there), InTheKit);
            }
            return null;
        }

        /// <summary>Refuses one of ReflectionDiff (RDIF) and ReflectionParent (RFDP) without the other: the block in the first names the record of the second too, and says what differs from it.</summary>
        Said? WithoutItsParent(EditRun run, List<(string Type, byte[] Data)> brought, List<(string Type, byte[] Data)> now)
        {
            byte[]? ParentOf(List<(string Type, byte[] Data)> fields) => fields.Find(f => f.Type == "RFDP").Data;
            bool block = brought.Any(f => f.Type == "RDIF");
            if (!block && !brought.Any(f => f.Type == "RFDP") || now.All(f => f.Type != "RDIF")) return null;
            if (block && ParentOf(source.Fields).AsSpan().SequenceEqual(ParentOf(now))) return null;
            if (run.Asked.Any(c => c.Option == Option && c.Field.Trim().Equals(block ? Parent : Diff, StringComparison.OrdinalIgnoreCase) && run.Target(c.Value, Option).Key == from.Key)) return null;
            return Said.No($"a record's {Diff} and its {Parent} go together, and only one of the two would come from {From}",
                Elsewhere(run) ? InTheKit : $"Copy both: {Option} \"{Diff}={SafeText.OneLine(Asked.Value)}\" {Option} \"{Parent}={SafeText.OneLine(Asked.Value)}\".");
        }

        /// <summary>Where the source's stored fields hold numbers of records; null when that can't be told. Throws EditRefusedException when a master of its plugin is missing.</summary>
        LinkPlaces.Found? Links(EditRun run)
        {
            string? temp = null;
            try
            {
                var path = run.MasterPath(source.File);
                if (source.File == run.Ids.Self) File.WriteAllBytes(temp = path = Path.Combine(WorkFolders.New("edit"), source.File), run.Input);
                var masters = RawHeader.Read(path!)!.Masters;
                if (masters.Find(m => run.MasterPath(m) == null) is { } missing)
                    throw new EditRefusedException($"{SafeText.OneLine(source.File)}'s master {SafeText.OneLine(missing)} isn't found, so the links of {From} can't be told.", "Give the folder that holds it with --masters-dir, or --data for the game's Data folder.");
                List<string> folders = [.. PluginEdit.AllMasters(masters, run.MasterPath).Prepend(path!).Select(p => Path.GetDirectoryName(Path.GetFullPath(p))!).Distinct(StringComparer.OrdinalIgnoreCase)];
                return LinkPlaces.Find(path!, folders, [from.Key], "edit").GetValueOrDefault(from.Key);
            }
            catch (Exception e) when (e is not EditRefusedException && Fatal.Recoverable(e))
            {
                Log.Write($"edit: {Option}: the links of {From} can't be told: {e}");
                return null;
            }
            finally { if (temp != null) PluginEdit.DeleteTemp(temp); }
        }

        /// <summary>Whether the field goes into another plugin than the one it is read from.</summary>
        bool Elsewhere(EditRun run) => source.File != run.Ids.Self || run.Overrides;

        /// <summary>Whether a record's plugin is this one or a master of it.</summary>
        static bool Lists(EditRun run, FormKey key) => key.ModKey.FileName.String is var file && PluginEdit.Encode(run.Ids, file, 0, PluginEdit.StyleOf(run.Ids, file)) != null;

        string NoMaster(EditRun run, FormKey link) => $"{From} links to {SafeText.OneLine(link.ToString())} there, and {SafeText.OneLine(link.ModKey.FileName.String)} isn't a master of {SafeText.OneLine(run.Ids.Self)}";

        string OtherNumber(EditRun run) => $"{From} holds the number of a record there in a way that can mean another record in {(run.Overrides ? "a plugin of overrides" : SafeText.OneLine(run.Ids.Self))}";

        /// <summary>Why the rows of another record can't stand in a list, or null: what names or counts the old rows by their numbers would mean other ones (Numbers).
        /// The rows bring the numbers that they hold themselves.</summary>
        Said? OtherRows(EditRun run, IMajorRecord copy, FieldSpot spot)
        {
            static bool Has(object? holder, string list) => holder?.GetType().GetProperty(list)?.GetValue(holder) is IEnumerable rows && rows.Cast<object?>().Any();
            string Named(string list) => string.Join(".", path.SkipLast(1).Select(p => p.Text).Append(list));
            if (Numbers.RefusesWhole(run.Sig, spot) is { } whole) return whole;
            if (Numbers.Partner(run.Sig, spot) is { } other && (Has(spot.Holder, other), Has(ValueIn(source, 1), other)) is var (here, there) && (here || there))
            {
                // a row option between the two copies would change the numbers in between
                bool Both(int i) => run.Asked.ElementAtOrDefault(i) is { Option: Option } c && c.Field.Trim().Equals(Named(other), StringComparison.OrdinalIgnoreCase) && run.Target(c.Value, Option).Key == from.Key;
                if (run.Asked.ToList().IndexOf(Asked) is var at && (Both(at - 1) || Both(at + 1))) return null;
                return Said.No($"its {Shown} and its {Named(other)} go together, and only one of the two would come from {From}",
                    spot.Holder is IDestructibleGetter ? CopyWhole
                    : there && !Numbers.IsWhole(path.Count == 1 ? run.Sig : spot.Holder.GetType().Name, other) ? $"Copy both, one right after the other: {Again(Shown)} {Again(Named(other))}."
                    : copy is IFormListGetter ? $"Take the old ones out first: {ListRows.Clear} \"{other}\" {Again(Shown)}." : InTheKit);
            }
            return Numbers.Refuses(run, copy, spot, 0) ?? Numbers.RefusesCopy(copy, spot);
        }

        /// <summary>Why the scripts of another record can't stand in this one, or null: those of a quest's aliases name their quest and the alias's number, a setting of any
        /// script can do that too, and a fragment can name a row that isn't there.</summary>
        Said? OtherScripts(EditRun run, IMajorRecord copy, object value)
        {
            if (Top == Numbers.Scripts && path[^1].Name is Numbers.Scripts or "Aliases" && copy is IQuestGetter { VirtualMachineAdapter.Aliases: { } on } && on.Any(a => a.Property.Object.FormKey != copy.FormKey))
                return Said.No($"{From} has scripts on its aliases too, and they name that quest and the numbers of its aliases", InTheKit);
            if (Top == Numbers.Scripts && from.Key != copy.FormKey && Numbers.AliasNamed(value, from.Key) is { } alias)
                return Said.No($"in {From} {alias}, and the copy would still name that quest's alias", InTheKit);
            if (Top != Numbers.Scripts || path.Count > 1 && !path[^1].Name.Contains("Fragments") || Numbers.Named(copy).FirstOrDefault(f => !f.There) is not { Names: { } names }) return null;
            var rows = copy switch { IQuestGetter => nameof(Quest.Stages), IPerkGetter => nameof(Perk.Ranks), ITerminalMenuGetter => nameof(TerminalMenu.MenuItems), _ => null };
            var whole = (IMajorRecordGetter)ValueIn(source, path.Count)!;
            // a copy of rows with texts is refused when they are in string files (Refused)
            bool texts = (source.Localized || run.RefuseTexts != null && OwnTexts.Needed(run.Input)) && rows != null && Inside(rows, whole.GetType().GetProperty(rows)!.GetValue(whole)).Any(p => p.Value is ITranslatedStringGetter);
            return Said.No($"a script fragment of {From} names {names}, and this record has none", rows == null || texts || Numbers.Named(whole).Any(f => !f.There)
                || Numbers.AliasNamed(ValueIn(source, path.Count - 1)!, from.Key) != null ? InTheKit
                : $"Copy both, without the scripts that it has now: {ListRows.Clear} \"{Top}\" {Again(rows)} {Again(Top)}.");
        }

        /// <summary>Why the script fragments and the script that holds their code can't come from two records, or null. In Starfield.esm every fragment of a quest, perk, terminal
        /// menu and scene names that script (2,107 records). The last option for the record's scripts looks at what all of them made. Two names that the record had before are no reason.</summary>
        Said? OtherFragments(EditRun run, ChosenRecord rec, IMajorRecord copy, bool unchanged)
        {
            if (Top != Numbers.Scripts || path.Count == 1) return null;
            var all = run.Asked.Where(c => c.Option == Option && c.Path[0].Name.Equals(Top, StringComparison.OrdinalIgnoreCase)).ToList();
            if (all[^1] != Asked || unchanged && all.Count == 1) return null;
            if (TwoScripts(copy) is not var (named1, script) || TwoScripts(run.Carry.Read(run.Sig, rec.Head, Subrecords.Parse(PluginEdit.Body(run.Input, rec.Rec), out _))) == (named1, script)) return null;
            return Said.No($"its script fragments would name {SafeText.OneLine(named1)}, and the script that holds their code would be {(script == null ? "none" : SafeText.OneLine(script))}", copy is IQuestGetter
                ? $"Copy both: {Again($"{Top}.{nameof(QuestAdapter.Script)}")} {Again($"{Top}.{nameof(QuestAdapter.Fragments)}")}." : $"Copy the two together: {Again($"{Top}.{nameof(PerkAdapter.ScriptFragments)}")}.");
        }

        /// <summary>The script that a fragment names and the one that holds the fragments' code, when they are two; else null.</summary>
        (string Named, string? Script)? TwoScripts(IMajorRecord copy)
        {
            var parts = Inside(Top, copy.GetType().GetProperty(Top)!.GetValue(copy)).ToList();
            var script = parts.Select(p => p is { Name: nameof(QuestAdapter.Script), Value: ScriptEntry s } ? s.Name : null).FirstOrDefault(n => n != null);
            return parts.Where(p => p.Name == nameof(QuestScriptFragment.ScriptName)).Select(p => p.Value as string).FirstOrDefault(n => n is { Length: > 0 } && !n.Equals(script, StringComparison.OrdinalIgnoreCase)) is { } named ? (named, script) : null;
        }

        string Again(string field) => $"{Option} \"{field}={SafeText.OneLine(Asked.Value)}\"";
        string CopyWhole => $"Copy the whole field: {Again(path[0].Shown)}.";

        /// <param name="same">whether the record is as it was</param>
        Said Copy(EditRun run, ChosenRecord rec, IMajorRecord copy, Func<IMajorRecord, bool> same)
        {
            source ??= copies.Find(c => HasUnknown(c) || ValueIn(c) != null)!;
            if (source == null) return Said.No($"{From} has none", "Name a record that has the field.");
            if (HasUnknown(source)) return Said.No(NotInFull, InTheKit);
            // the record is found again, and the same copy of it is read, when the change is made in a plugin of overrides
            named.UnionWith([from.Key, new(ModKey.FromFileName(source.File), from.Key.ID)]);
            var value = ValueIn(source)!;
            if (Refused(run, value) is { } why) return why;
            if (FieldSet.Find(copy, path, _ => null, out var gone) is not { } spot) return Said.No(gone!);
            if (spot.Field.GetSetMethod() == null) return Said.No("the library behind sf-mod-check has no way to put a whole one into a record", $"Change its parts with {BulkEdit.Set}.");
            if (!spot.Field.PropertyType.IsInstanceOfType(value)) return Said.No($"{From} has another kind of it");
            if (spot.Holder is IDestructibleGetter its && spot.Field.Name is nameof(its.Data) or nameof(its.Stages) && (ValueIn(source, 1) as IDestructibleGetter)?.Stages.Count != its.Stages.Count)
                return Said.No($"{From} has another number of stages, and the count of them is in Data", CopyWhole);
            var single = FieldSet.KindOf(FieldSet.ValueType(spot)) != null;
            var (old, before) = (single && spot.Value is { } was ? BulkEdit.Plain(was) : null, single ? BulkEdit.Text(spot.Value) : "");
            var no = path[^1].List ? OtherRows(run, copy, spot) : null;
            spot.Stored = value;
            bool unchanged = same(copy);
            if ((unchanged ? null : no ?? OtherScripts(run, copy, value)) is { } wrong) return wrong;
            if (OtherFragments(run, rec, copy, unchanged) is { } other) return other;
            if (unchanged) return Said.Already;
            foreach (var link in copy.EnumerateFormLinks().Where(l => !l.IsNull))
            {
                if (!Lists(run, link.FormKey))
                    return Said.No(NoMaster(run, link.FormKey), $"Add it first: `sf-mod-check edit <plugin> {MasterList.Add} {SafeText.OneLine(link.FormKey.ModKey.FileName.String)} --out <new plugin>`, then run this on the new file.");
                named.Add(link.FormKey);
            }
            return new(old, single ? BulkEdit.Plain(spot.Value!) : from.Key.ToString(), single ? $"{before} -> {BulkEdit.Text(spot.Value)}, as {From} has it" : $"now as {From} has it")
                { Text = value is ITranslatedStringGetter t ? t.String : null, Translated = value is ITranslatedStringGetter };
        }

        /// <summary>Why a value of the other record can't go into this plugin, or null: what the copy that Mutagen reads doesn't have in full, a text that is in string files,
        /// and a placed object's snap links.</summary>
        Said? Refused(EditRun run, object value)
        {
            var parts = Inside(path[^1].Name, value).ToList();
            if (parts.Any(p => (from.Sig == "QUST" && p.Name == "Collection" || from.Sig == "PACK" && Top is "OnBegin" or "OnEnd" or "OnChange" && p.Name == "Topics") && !FieldCompare.IsEmpty(p.Value)))
                return Said.No(NotInFull, InTheKit);
            if (parts.Any(p => p.Value is ITranslatedStringGetter))
            {
                run.RefuseTexts?.Invoke();
                if (source.Localized) return Said.No($"{From} has a text there, and {SafeText.OneLine(source.File)} keeps its texts in string files", $"Give a text with {BulkEdit.Set}.");
            }
            // Mutagen reads snap links shifted, so it doesn't write them as they are
            return Elsewhere(run) && parts.Any(p => p.Name == "SnapLinks" && !FieldCompare.IsEmpty(p.Value)) ? Said.No(OtherNumber(run), InTheKit) : null;
        }
    }

    /// <summary>A new EditorID for the one record that is chosen, with the checks of --rename-editorids.</summary>
    sealed class NewName(BulkChange asked, string name) : FieldChange(asked, nameof(IMajorRecordGetter.EditorID), nameof(IMajorRecordGetter.EditorID))
    {
        /// <summary>Mutagen makes TitleString from the EditorID, so it changes with it.</summary>
        public override string[] With => ["TitleString"];

        public override void Ready(EditRun run)
        {
            if (run.Overrides) throw new EditRefusedException($"{BulkEdit.Overrides} makes overrides, and an override keeps its record's EditorID.", $"Leave out {BulkEdit.Overrides}: only a plugin's own records get a new EditorID, in that plugin.");
        }

        protected override Said Make(EditRun run, ChosenRecord rec, IMajorRecord copy)
        {
            if (run.Chosen > 1) throw new EditRefusedException($"{BulkEdit.Set} \"EditorID={SafeText.OneLine(name)}\" gives one record a name, and {run.Chosen} {run.Sig} records are chosen.",
                $"Choose one with {BulkEdit.Where} \"FormKey = {SafeText.OneLine(rec.Key.ToString())}\". {EditorIdRename.Option} renames many.");
            // the plugin holds it as UTF-8, as --rename-editorids writes it, and Mutagen reads and writes that as Windows-1252
            var stored = ForbiddenText.Cp1252.GetString(Encoding.UTF8.GetBytes(name));
            if (copy.EditorID == stored) return Said.Already;
            if (rec.Key.ModKey.FileName.String != run.Ids.Self) throw new EditRefusedException($"{rec.Shown} belongs to {SafeText.OneLine(rec.Key.ModKey.FileName.String)}, so it keeps its EditorID.", "Only a plugin's own records get a new one, in that plugin.");
            var (renamed, links) = EditorIdRenamer.Plan(run.Input, run.Ids.Self, run.Records, run.Ids, new("", name), PluginEdit.AllMasters(PluginEdit.Layout(run.Input).Masters, run.MasterPath), rec.Rec);
            var (old, link) = (renamed.Single().Old is { Length: > 0 } was ? was : null, links.SingleOrDefault());
            copy.EditorID = stored;
            return new(old, name, $"{BulkEdit.Text(old)} -> {BulkEdit.Text(name)}{(link == null ? "" : $". WARNING: {link.Why}{link.Detail}")}");
        }
    }
}
