// `edit --redirect <old>=<new>` (0.37.0): what links to one record links to another of the same type after it. Both records stay as they are.
// Every link whose place is known for sure is changed (RecordUses), also one that Mutagen doesn't list. A number that may be a link stays, with a
// WARNING that names the record.
// The old record can be one that doesn't exist (0.41.0): neither the plugin nor any of its masters holds it, so the links to it are broken. The fields
// that name it say which types they take, and the new record must be of one that all of them take.
// Problem is the second reader: it compares the two files raw, and asks Mutagen for every link of every record in both.
// Design: NOTES.md, "0.37.0", "Step 15".
using BuildKit;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>One --redirect as given: the two records' names.</summary>
public sealed record RedirectNames(string Old, string New)
{
    /// <summary>The option's value, or null and what is wrong with it.</summary>
    public static RedirectNames? Parse(string value, out string error)
    {
        var parts = value.Split('=', StringSplitOptions.TrimEntries);
        error = parts.Length == 2 && parts.All(p => p.Length > 0) ? ""
            : $"{LinkRedirect.Option} takes <old>=<new> with one = in it, not \"{SafeText.OneLine(value)}\", for example: {LinkRedirect.Option} MyMod_OldSword=MyMod_NewSword.";
        return error == "" ? new(parts[0], parts[1]) : null;
    }

    public override string ToString() => $"{Old}={New}";
}

/// <summary>A link to the old record that stays, for the report.</summary>
public sealed record LeftLink(string Sig, string Name, string Target, string Field, string Why)
{
    public override string ToString() => $"{Name} still holds {Target} ({Field}): {Why}";
}

/// <summary>What --redirect changes.</summary>
class LinkRedirect
{
    public const string Option = "--redirect";
    const string InTheKit = "; change it in the Creation Kit if it has to follow";
    /// <summary>The records other records stand under.</summary>
    static readonly HashSet<string> Parents = ["CELL", "WRLD", "QUST", "DIAL"];
    /// <summary>A location's lists of placed references and cells: persistent, unique, special and disabled ones, enable parents, encounter cells.</summary>
    static readonly System.Text.RegularExpressions.Regex PlacedLists = new("^[ALR]C(PR|UN|SR|ID|EP|EC)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Whether a use says where the old record is, or what is in it: navmesh data, a worldspace's list of large objects (RNAM), a location's lists.</summary>
    static bool SaysWhere(RecordUse use, string oldSig) => use.By.Sig is "NAVM" or "NAVI" || use is { By.Sig: "WRLD", Field: "RNAM" }
        || use.By.Sig == "LCTN" && (oldSig is "CELL" or "WRLD" || LinkPlaces.Rewritten.InCell.Contains(oldSig)) && PlacedLists.IsMatch(use.Field ?? "");

    /// <param name="Missing">whether no plugin holds the record; Add then gives it the new record's type, which RefuseOtherTypes checks</param>
    sealed record Target(FormKey Key, string Sig, string? EditorId, bool Missing = false)
    {
        public string Shown => Missing ? $"the missing record [{SafeText.OneLine(Key.ToString())}]" : CopyRecords.Shown(Sig, EditorId, Key);
    }

    /// <param name="Number">the new record's number as the plugin stores it</param>
    sealed record Pair(Target Old, Target New, uint Number);

    protected readonly byte[] input;
    readonly string option;   // what the messages about a name speak of
    protected readonly IdMap ids;
    protected readonly List<RawRecord> records;
    protected readonly Func<string, string?> masterPath;
    protected readonly Func<string, Style?> masterStyle;
    readonly List<Pair> pairs = [];
    readonly Dictionary<long, List<(LinkPlaces.Place Place, FormKey Of, uint New)>> moved = [];
    readonly HashSet<(FormKey By, FormKey Of)> stay = [];   // records whose links to an old one stay

    public List<EditChange> Changes { get; } = [];
    public List<LeftLink> Left { get; } = [];
    /// <summary>How many links change, and in how many records. Null when none goes to another record (InjectedLinks).</summary>
    public virtual (int Links, int Records)? Count => (moved.Values.Sum(m => m.Count), moved.Count);

    protected LinkRedirect(byte[] input, IdMap ids, List<RawRecord> records, Func<string, string?> masterPath, Func<string, Style?> masterStyle, string option = Option) =>
        (this.input, this.ids, this.records, this.masterPath, this.masterStyle, this.option) = (input, ids, records, masterPath, masterStyle, option);

    /// <summary>The record a new link is to name (also for edit --set, --add-to and --remove-from), and its number as the plugin stores it.</summary>
    /// <param name="option">the option that names it, for the messages</param>
    internal static (FormKey Key, string Sig, string? EditorId, uint Number) NewTarget(byte[] input, List<RawRecord> records, IdMap ids, string name, string option, Func<string, string?> masterPath, Func<string, Style?> masterStyle)
    {
        var plan = new LinkRedirect(input, ids, records, masterPath, masterStyle, option);
        var its = plan.Find(name, isNew: true);
        return (its.Key, its.Sig, its.EditorId, plan.NumberOf(its.Key));
    }

    /// <summary>A record's number as the plugin stores it: a light plugin can write its own records in two ways.</summary>
    uint NumberOf(FormKey key) => records.Where(r => PluginEdit.KeyFor(ids, r.FormId) == key).Select(r => (uint?)r.FormId).FirstOrDefault()
        ?? PluginEdit.Encode(ids, key.ModKey.FileName, key.ID, PluginEdit.StyleOf(ids, key.ModKey.FileName))!.Value;

    protected string Self => SafeText.OneLine(ids.Self);

    /// <summary>Finds both records of each redirect and the links that change. Throws EditRefusedException when one can't be done.</summary>
    /// <param name="folders">where the plugin's masters are, the Data folder last</param>
    public static LinkRedirect Plan(byte[] input, List<RawRecord> records, IdMap ids, IReadOnlyList<RedirectNames> names,
        string inputPath, Func<string, string?> masterPath, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var plan = new LinkRedirect(input, ids, records, masterPath, masterStyle);
        MasterList.RefuseUnreadable(plan.Self, PluginEdit.Layout(input).Masters, masterPath);
        foreach (var n in names) plan.Add(n);
        plan.FindLinks(inputPath, folders);
        plan.RefuseOtherTypes();
        return plan;
    }

    void Add(RedirectNames names)
    {
        var (old, now) = (Find(names.Old, isNew: false), Find(names.New, isNew: true));
        if (old.Key == now.Key)
            throw new EditRefusedException($"{Option} {SafeText.OneLine(names.ToString())} names one record twice, {old.Shown}.", "Name two records.");
        if (old.Missing) old = old with { Sig = now.Sig };
        if (old.Sig != now.Sig)
            throw new EditRefusedException($"{old.Shown} and {now.Shown} have different types, and a link made for one type can't be relied on to take the other.", $"Name a new record of the type {old.Sig}.");
        if (old.Sig is "NAVM" or "INFO")
            throw new EditRefusedException($"{(old.Missing ? now : old).Shown} is a {(old.Sig == "NAVM" ? "navmesh, and links to one say where it is" : "dialogue line, and links to one say where it stands in its topic")}, so they can't go to another.", "Change them in the Creation Kit.");
        foreach (var key in new[] { old, now })
            if (pairs.Find(p => p.Old.Key == key.Key || p.New.Key == old.Key) is { } other)
                throw new EditRefusedException($"{key.Shown} is in two {Option} options of one run ({other.Old.Shown} to {other.New.Shown} is the other), so it isn't clear where its links should go.",
                    "Run edit once for the first, then again on the new file for the second.");
        pairs.Add(new(old, now, NumberOf(now.Key)));
    }

    /// <summary>The record a name means: one the plugin holds, or one of a master's. An old one can also be the FormKey of a record that doesn't exist.</summary>
    Target Find(string name, bool isNew)
    {
        var hits = PluginEdit.Named(input, records, ids, ids.Self, name, option, out var what);
        Target? found = null;
        if (hits.Count > 0)
        {
            if (hits.Count > 1) throw Several(what, hits.Select(r => PluginEdit.KeyFor(ids, r.FormId)));
            found = new(PluginEdit.KeyFor(ids, hits[0].FormId), hits[0].Sig, EditorId(hits[0]));
        }
        else if (FindCommand.ForcedEditorId(name) == null && FormKey.TryFactory(name, out var key))
        {
            var file = key.ModKey.FileName.String;
            if (!file.Equals(ids.Self, StringComparison.OrdinalIgnoreCase))
            {
                RefuseNoMaster(key, isNew);
                var its = RecordIndex.FindOwn(masterPath(file)!, m => masterPath(m) is { } p ? RawHeader.Read(p) : null, new Dictionary<uint, RecordIndex.Want> { [key.ID] = RecordIndex.Want.EditorId }, out _);
                found = its?.TryGetValue(key.ID, out var rec) == true ? new(key, rec.Sig, rec.EditorId) : PutThere(key);
            }
            // below that an ID is one of the game's own records or a plain number
            if (found == null && !isNew && key.ID >= LinkPlaces.FirstModId) return new(key, "", null, Missing: true);
        }
        else if (what.StartsWith("EditorID ", StringComparison.Ordinal))
        {
            var inMasters = InMasters(FindCommand.ForcedEditorId(name) ?? name.Trim());
            if (inMasters.Count > 1) throw Several(what, inMasters.Select(r => r.Key));
            if (inMasters.Count == 1) RefuseNoMaster((found = inMasters[0]).Key, isNew);
        }
        return found ?? throw new EditRefusedException($"neither {Self} nor a master of it holds {what}.",
            what.StartsWith("console", StringComparison.Ordinal) ? "A console FormID names only the plugin's own records here: name a master's record by its FormKey (six hex digits, a colon and the plugin's file name) or its EditorID."
            : $"Check the name with `sf-mod-check find <record>`.{(isNew ? $" A record of another plugin needs that plugin as a master first ({MasterList.Add} in an earlier run)." : " One that doesn't exist any more is named by its FormKey, as `sf-mod-check check` shows it.")}");
    }

    /// <summary>A record that one master has under the number of another one, or null.</summary>
    Target? PutThere(FormKey key)
    {
        Target? found = null;
        EachInMasters([key], (_, _, f, r) => found ??= new(key, r.Sig, EditorId(f, r)));
        return found;
    }

    IEnumerable<string> Masters => new[] { Style.Full, Style.Medium, Style.Light }.SelectMany(ids.List);

    /// <summary>Each record with one of these keys that a master holds, with the master's name. It leaves out the masters that can't hold one.</summary>
    protected void EachInMasters(HashSet<FormKey> keys, Action<string, FormKey, RawFile, RawRecord> onRecord)
    {
        var files = keys.Select(k => k.ModKey.FileName.String).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ends = keys.Select(k => k.ID & 0xFFF).ToHashSet();   // every form of a number keeps the last 12 bits of the ID
        foreach (var m in Masters.Where(m => files.Contains(m) || RawHeader.Read(masterPath(m)!)!.Masters.Any(files.Contains)))
            PluginEdit.WalkMaster(m, masterPath(m)!, masterStyle, (its, f, r) =>
            {
                if (ends.Contains(r.FormId & 0xFFF) && PluginEdit.KeyFor(its, r.FormId) is var key && keys.Contains(key)) onRecord(m, key, f, r);
            });
    }

    static EditRefusedException Several(string what, IEnumerable<FormKey> keys) =>
        new($"{what} names more than one record ({string.Join(", ", keys.Take(5).Select(k => SafeText.OneLine(k.ToString())))}).", "Name the record by its FormKey (six hex digits, a colon and the plugin's file name).");

    void RefuseNoMaster(FormKey key, bool isNew)
    {
        var file = key.ModKey.FileName.String;
        if (Masters.Contains(file, StringComparer.OrdinalIgnoreCase)) return;
        var shown = SafeText.OneLine(file);
        throw new EditRefusedException($"{shown} isn't a master of {Self}, so {(isNew ? "nothing in it can link to" : "nothing in it links to")} {SafeText.OneLine(key.ToString())}.",
            isNew ? $"Run edit with {MasterList.Add} {shown} first, then again on the new file with {option}." : "Check the FormKey.");
    }

    protected string? EditorId(RawRecord r) => EditorId(PluginEdit.Body(input, r));
    protected static string? EditorId(RawFile f, RawRecord r) => EditorId(PluginEdit.Body(f, r));
    static string? EditorId(byte[] body) => RecordIndex.EditorId(body) is { Length: > 0 } name ? name : null;

    /// <summary>The masters' records with an EditorID, each once.</summary>
    List<Target> InMasters(string name)
    {
        var found = new List<Target>();
        foreach (var master in Masters)
        {
            var path = masterPath(master)!;
            if (!EditorIds.Of(path).Contains(name.ToLowerInvariant())) continue;
            PluginEdit.WalkMaster(master, path, masterStyle, (its, f, r) =>
            {
                if (RecordIndex.EditorId(PluginEdit.Body(f, r)) is { } edid && edid.Equals(name, StringComparison.OrdinalIgnoreCase)) found.Add(new(PluginEdit.KeyFor(its, r.FormId), r.Sig, edid));
            });
        }
        return found.DistinctBy(t => t.Key).ToList();
    }

    void FindLinks(string inputPath, IReadOnlyList<string> folders)
    {
        var byOld = pairs.ToDictionary(p => p.Old.Key);
        var uses = new RecordUses(input, ids, records, byOld.ToDictionary(p => p.Key, p => (p.Value.Old.Sig, p.Value.Old.EditorId)));
        uses.Find(records, inputPath, folders, "a record to redirect");
        var under = Under(byOld);
        var inside = pairs.ToDictionary(p => p.Old.Key, _ => 0);   // links that stay in the old record and in what belongs to it
        var changes = pairs.ToDictionary(p => p.Old.Key, _ => new List<EditChange>());
        foreach (var g in uses.Uses.GroupBy(u => (u.By.Offset, u.Of)))
        {
            var (by, pair) = (g.First().By, byOld[g.Key.Of]);
            var key = PluginEdit.KeyFor(ids, by.FormId);
            if (key == pair.Old.Key || under.Contains((by.Offset, pair.Old.Key)))
            {
                inside[pair.Old.Key] += g.Count();
                stay.Add((key, pair.Old.Key));
                Log.Write($"edit: redirect: {g.Count()} links to {pair.Old.Shown} stay in {Shown(by)}, which it is or which belongs to it");
                continue;
            }
            var whole = g.Any(u => SaysWhere(u, pair.Old.Sig)) ? "this says where things are placed, so edit leaves it alone" + InTheKit
                : key == pair.New.Key ? "this is the new record itself, and it would link to itself" + InTheKit
                : g.Any(u => u.Kind == UseKind.Unsure) ? "edit can't tell which of its bytes are the link" + InTheKit : null;
            if (whole != null) stay.Add((key, pair.Old.Key));
            foreach (var f in g.GroupBy(u => (u.Field, Why: whole ?? u.Kind switch
                     {
                         UseKind.Link => null,
                         UseKind.Name => "this names the record by its EditorID and not by a link" + InTheKit,
                         _ => "this is text that names the record, so edit leaves it alone" + InTheKit,
                     })))
            {
                if (f.Key.Why != null)
                {
                    Left.Add(new(by.Sig, Shown(by), pair.Old.Shown, SafeText.OneLine(f.Key.Field ?? "its place isn't known"), f.Key.Why));
                    continue;
                }
                if (!moved.TryGetValue(by.Offset, out var its)) moved[by.Offset] = its = [];
                its.AddRange(f.Select(u => (u.Place, u.Of, pair.Number)));
                int n = f.Count();
                changes[pair.Old.Key].Add(new(Option[2..], key.ToString(), $"{Shown(by)} ({SafeText.OneLine(f.Key.Field)}, {n} link{(n == 1 ? "" : "s")})")
                    { Redirected = (by.Sig, EditorId(by), f.Key.Field!, n, pair.Old.Key.ToString(), pair.New.Key.ToString()) });
            }
        }
        foreach (var (by, field, at, of) in uses.Unread(masterStyle))
            Left.Add(new(by.Sig, Shown(by), byOld[of].Old.Shown, $"{SafeText.OneLine(field)} at byte {at}", "it may be a link, in bytes sf-mod-check can't read; it can't check it yet, so look at the record in the Creation Kit"));

        const string Elsewhere = "`sf-mod-check find <record> --refs` lists the links in other plugins, and `sf-mod-check copy` brings a master's record into this one";
        foreach (var p in pairs)
        {
            var (its, kept) = (changes[p.Old.Key], inside[p.Old.Key]);
            var left = Left.Where(l => l.Target == p.Old.Shown).ToList();
            var staying = kept == 0 ? "" : $"{kept} link{(kept == 1 ? " stays" : "s stay")} in {p.Old.Sig} {(p.Old.EditorId is { } name ? SafeText.OneLine(name) : p.Old.Key.ToString())} itself or in what belongs to it";
            if (its.Count == 0)
                throw new EditRefusedException(kept + left.Count == 0 ? $"nothing in {Self} links to {p.Old.Shown}."
                    : $"{Self} has no link to {p.Old.Shown} that can be redirected: {string.Join("; ", left.Take(3).Select(l => l.ToString()).Prepend(staying).Where(t => t != ""))}{(left.Count > 3 ? $"; and {left.Count - 3} more" : "")}.",
                    p.Old.Missing && kept + left.Count == 0 ? "Check the FormKey: `sf-mod-check check` lists each link of the plugin to a record that doesn't exist." : $"Leave out this {Option}. {Elsewhere}.");
            int links = its.Sum(c => c.Redirected!.Value.Links), by = its.Select(c => c.Record).Distinct().Count();
            Changes.Add(new(Option[2..], p.Old.Key.ToString(), $"{p.Old.Shown} -> {p.New.Shown}: {links} link{(links == 1 ? "" : "s")} in {by} record{(by == 1 ? "" : "s")} changed{(staying == "" ? "" : "; " + staying)}"
                + (p == pairs[^1] ? $". Only this plugin's records are changed: {Elsewhere}" : "")));
        }
        Changes.AddRange(pairs.SelectMany(p => changes[p.Old.Key]));
        Log.Write($"edit: redirect: {moved.Values.Sum(m => m.Count)} links in {moved.Count} records change, {Left.Count} places stay with a warning");
    }

    /// <summary>An old record that doesn't exist has no type to compare. So each field that names it is asked which types it takes: at least one must say, and
    /// each of those must take the new record's. The answer is check's own.</summary>
    void RefuseOtherTypes()
    {
        var missing = pairs.Where(p => p.Old.Missing).ToDictionary(p => p.Old.Key);
        if (missing.Count == 0) return;
        var by = records.Where(r => moved.TryGetValue(r.Offset, out var its) && its.Any(m => missing.ContainsKey(m.Of))).Select(r => PluginEdit.KeyFor(ids, r.FormId)).ToHashSet();
        var typed = new HashSet<FormKey>();
        using var mod = Open(input);
        foreach (var r in mod.EnumerateMajorRecords().Where(r => by.Contains(r.FormKey)))
            LinkFields.Each(r, null, (field, link) =>
            {
                if (!missing.TryGetValue(link.FormKey, out var p) || Checker.AllowedSigs(link.Type) is not { } fit) return;
                typed.Add(link.FormKey);
                if (!fit.Contains(p.New.Sig) && Checker.Judge(link.Type, field, p.New.Sig) == "ERROR")
                    throw new EditRefusedException($"{SafeText.OneLine(r.EditorID ?? r.FormKey.ToString())} links to {p.Old.Shown} in the field {LinkFields.Shown(field)}, which doesn't take a {p.New.Sig}, and {p.New.Shown} is one.",
                        $"Name a new record of a type it takes: {string.Join(", ", fit.Order(StringComparer.Ordinal).Take(8))}{(fit.Count > 8 ? " and others" : "")}.");
            });
        if (missing.Values.FirstOrDefault(p => !typed.Contains(p.Old.Key)) is { } unknown)
            throw new EditRefusedException($"no field that names {unknown.Old.Shown} says which type it had (a list or a script's property can take any), so it can't be told whether {unknown.New.Shown} can stand in for it.",
                $"Change the link in the Creation Kit. In a form list, {FormListFix.Option} takes out every entry that doesn't exist, and {BulkEdit.AddTo} adds another one. In a script's property, {FormListFix.Option} makes such an entry none.");
    }

    protected IStarfieldModDisposableGetter Open(byte[] bytes) => StarfieldMod.CreateFromBinaryOverlay(new MemoryStream(ReadRepair.PluginWithoutUnknown(bytes), writable: false), StarfieldRelease.Starfield, ModKey.FromFileName(ids.Self),
        new BinaryReadParameters { MasterFlagsLookup = PluginEdit.MutagenStyles(PluginEdit.Layout(input).Masters, masterStyle) });

    protected string Shown(RawRecord r) => CopyRecords.Shown(r.Sig, EditorId(r), PluginEdit.KeyFor(ids, r.FormId));

    /// <summary>The records that stand under an old one: a topic names its quest, for example, and stays in its group.</summary>
    HashSet<(long By, FormKey Of)> Under(Dictionary<FormKey, Pair> byOld)
    {
        var under = new HashSet<(long, FormKey)>();
        if (!pairs.Any(p => Parents.Contains(p.Old.Sig))) return under;
        using var f = new RawFile(input, ids.Self);
        var walker = new RawWalker(f, deep: false, (_, _, _) => { });
        walker.OnRecord = r =>
        {
            foreach (var g in walker.CurrentGroups)
                if (PluginEdit.ChildGroups.Contains(g.Type) && PluginEdit.KeyFor(ids, g.Label) is var parent && byOld.ContainsKey(parent)) under.Add((r.Offset, parent));
        };
        walker.Walk();
        return under;
    }

    /// <summary>A record's fields with its new links; null when none changes.</summary>
    public virtual PluginEdit.RecordChange? Change(RawRecord rec) =>
        moved.TryGetValue(rec.Offset, out var its) ? new(rec.FormId, body => CopyRecords.Renumber(body, its.Select(m => (m.Place, m.New)).ToList(), null, null)) : null;

    /// <summary>Tells the diff proof which records change. Problem then reads them again.</summary>
    public virtual DiffAllowance Allow(DiffAllowance allow)
    {
        foreach (var r in records.Where(r => moved.ContainsKey(r.Offset))) allow.Changed[PluginEdit.DiffKey(ids, r.FormId)] = "with redirected links";
        return allow;
    }

    /// <summary>What is wrong with the new file, or null: each changed record must have the new number at exactly the planned places and be the same
    /// otherwise, and Mutagen must read no link to an old record but those that were left, and each other link and value as before.</summary>
    /// <param name="file">the new file, under the input's name</param>
    /// <param name="edited">fields that other edits of the run change; the diff proof looks at those</param>
    public virtual string? Problem(string file, IReadOnlyList<TextTarget> edited)
    {
        var now = File.ReadAllBytes(file);
        var made = PluginEdit.Layout(now).Records.ToLookup(r => (r.Sig, r.FormId));
        var recode = new IdRecode(ids, ids, f => f == ids.Self ? ids.SelfStyle : PluginEdit.StyleOf(ids, f), pairs.ToDictionary(p => (p.Old.Key.ModKey.FileName.String.ToLowerInvariant(), p.Old.Key.ID), p => p.Number));
        foreach (var rec in records.Where(r => moved.ContainsKey(r.Offset)))
        {
            var shown = Shown(rec);
            if (made[(rec.Sig, rec.FormId)].ToList() is not [var r]) return $"{shown} isn't in the new file once";
            if (!input.AsSpan((int)rec.Offset + 8, 16).SequenceEqual(now.AsSpan((int)r.Offset + 8, 16))) return $"{shown}'s record header changed";
            var (a, b) = (Subrecords.Parse(PluginEdit.Body(input, rec), out _), Subrecords.Parse(PluginEdit.Body(now, r), out _));
            if (a.Count != b.Count) return $"{shown} has {b.Count} fields, not {a.Count}";
            var seen = new Dictionary<string, int>();
            for (int i = 0; i < a.Count; i++)
            {
                int nth = seen[a[i].Type] = seen.GetValueOrDefault(a[i].Type, -1) + 1;
                if (edited.Any(t => t.OutFormId == rec.FormId && t.Field == a[i].Type && t.Index == nth)) continue;
                if (a[i].Type != b[i].Type || !CleanRenumber.OnlyRenumbered(a[i].Data, b[i].Data, recode)) return $"{shown}'s {SafeText.OneLine(a[i].Type)} field changed in more than its links to a redirected record";
            }
            var fields = b.Where(f => f.Type != "EDID").ToList();
            foreach (var (place, _, number) in moved[rec.Offset])
                if (LinkPlaces.U32(fields[place.Field].Data, place.At) != number) return $"{shown}'s {SafeText.OneLine(fields[place.Field].Type)} field doesn't link to the new record";
        }

        // the same through Mutagen, which knows nothing of the places
        // (Open leaves out the components it doesn't know: the bytes of the changed records were compared above)
        // a link it doesn't list is a number or bytes to it, which rightly differ. The places were compared above, so its input has those links already
        var known = moved.ToDictionary(m => m.Key, m => m.Value.Where(p => p.Place.Unlisted).ToList());
        using var was = Open(!known.Values.Any(p => p.Count > 0) ? input : PluginEdit.Rewrite(input, input.AsSpan(0, 24 + (int)PluginEdit.Layout(input).HeaderSize).ToArray(),
            (rec, _) => known.GetValueOrDefault(rec.Offset) is { Count: > 0 } its ? new(rec.FormId, body => CopyRecords.Renumber(body, its.Select(m => (m.Place, m.New)).ToList(), null, null)) : null));
        using var has = Open(now);
        var maps = records.Where(r => moved.ContainsKey(r.Offset)).ToDictionary(r => PluginEdit.KeyFor(ids, r.FormId),
            r => moved[r.Offset].Select(m => m.Of).Distinct().ToDictionary(k => k, k => pairs.First(p => p.Old.Key == k).New.Key));
        var before = was.EnumerateMajorRecords().Where(r => maps.ContainsKey(r.FormKey)).ToDictionary(r => r.FormKey);
        int checkedLinks = 0;
        foreach (var r in has.EnumerateMajorRecords())
        {
            List<FormKey> links;
            static List<FormKey> Links(IMajorRecordGetter r) => r.EnumerateFormLinks(iterateNestedRecords: false).Select(l => l.FormKey).ToList();
            try { links = Links(r); }
            catch (Exception e) when (Fatal.Recoverable(e) && !maps.ContainsKey(r.FormKey))
            {
                Log.Write($"edit: redirect: the links of {r.FormKey} can't be listed, and it didn't change: {SafeText.OneLine(e.Message)}");
                continue;
            }
            checkedLinks += links.Count;
            var name = $"{r.GetType().Name.Replace("BinaryOverlay", "")} {SafeText.OneLine(r.EditorID)} [{SafeText.OneLine(r.FormKey.ToString())}]";
            if (pairs.Find(p => links.Contains(p.Old.Key) && !stay.Contains((r.FormKey, p.Old.Key))) is { } missed) return $"{name} still links to {missed.Old.Shown}";
            if (!maps.TryGetValue(r.FormKey, out var map)) continue;
            if (!before.Remove(r.FormKey, out var old)) return $"Mutagen doesn't find {name} in the input";
            if (!Links(old).Select(k => map.GetValueOrDefault(k, k)).SequenceEqual(links)) return $"{name} links to other records than planned";
            var texts = edited.Where(t => PluginEdit.KeyFor(ids, t.OutFormId) == r.FormKey).Select(EditProof.MutagenName).ToList();
            if (DiffFields.Differ(old, r, DeepCompare.DiffWith(map)).Except(texts).ToList() is { Count: > 0 } other) return $"{name} reads otherwise in {string.Join(", ", other.Select(f => Misread.NameOf(r.GetType(), f)))}";
        }
        if (before.Count > 0) return $"Mutagen doesn't find {before.Keys.First()} in the new file";
        Log.Write($"edit: redirect: second reader: {moved.Count} records and {checkedLinks} links of the new file are right");
        return null;
    }
}
