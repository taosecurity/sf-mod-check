// `edit --unlink-injected <plugin>` (0.41.0): takes out the links to records that another plugin put into the range of one of this plugin's masters
// (injected records). Without that plugin in the master list such a link is a broken one, and the record it is in can be kept in the other plugin
// instead: the report gives the `copy` command for it.
// What can be taken out: an entry of a list that --remove-from can shorten, and an optional link that has a field of its own, in a record type that
// --remove-from can change. Every other link to such a record is named and refuses the run, so a new file has none left.
// BulkEdit takes them out and reads each record again. Problem then asks Mutagen for every link of the new file.
using BuildKit;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;

namespace SfModCheck;

sealed class InjectedLinks : LinkRedirect
{
    public new const string Option = "--unlink-injected";
    const string Data = "Give the folder that holds it with --masters-dir, or --data for the game's Data folder.";

    /// <summary>A link that goes: the record it is in, the field as Mutagen calls it, and the record it names.</summary>
    /// <param name="Key">the FormKey of By</param>
    /// <param name="Single">the type of its field, when that holds only this link; null for an entry of a list</param>
    sealed record Gone(RawRecord By, FormKey Key, string Field, FormKey Of, string? Single);

    readonly string plugin;   // the other plugin, as the messages show it
    readonly Dictionary<FormKey, (string Sig, string? EditorId)> theirs = [];
    /// <summary>Every record the other plugin holds.</summary>
    readonly HashSet<FormKey> held = [];
    bool localized;   // copy can't put records into such a plugin
    readonly List<BulkEdit> edits = [];   // one for each record type

    InjectedLinks(byte[] input, IdMap ids, List<RawRecord> records, string plugin, Func<string, string?> masterPath, Func<string, Style?> masterStyle)
        : base(input, ids, records, masterPath, masterStyle, Option) => this.plugin = SafeText.OneLine(plugin);

    /// <summary>No link goes to another record.</summary>
    public override (int Links, int Records)? Count => null;

    /// <summary>Finds the links that go. Throws EditRefusedException when there are none, or when one of them can't be taken out.</summary>
    /// <param name="headerSize">the size of the plugin's header record</param>
    /// <param name="from">the file name of the plugin that put the records there</param>
    /// <param name="folders">where the plugin's masters are, the Data folder last</param>
    public static InjectedLinks Plan(byte[] input, int headerSize, List<string> masters, List<RawRecord> records, IdMap ids, string from, string inputPath,
        Func<string, string?> masterPath, Func<string, Style?> masterStyle, IReadOnlyList<string> folders)
    {
        var plan = new InjectedLinks(input, ids, records, from, masterPath, masterStyle);
        MasterList.RefuseUnreadable(plan.Self, masters, masterPath, "its links can't be read in full");
        plan.FindTheirs(from, masters);
        var gone = plan.FindGone(inputPath, folders);
        try
        {
            foreach (var g in gone.GroupBy(l => l.By.Sig))
                plan.edits.Add(BulkEdit.Plan(input, headerSize, masters, records, ids, new BulkPlan
                {
                    Type = g.Key, Only = g.Select(l => l.Key).ToHashSet(),
                    Changes = [.. g.Select(l => new BulkChange(BulkEdit.RemoveFrom, l.Field, l.Of.ToString())).Distinct()],
                    Single = [.. g.Where(l => l.Single != null).Select(l => (l.Field, l.Single!)).Distinct()],
                }, () => { }, inputPath, masterPath, masterStyle, folders));
        }
        catch (EditRefusedException e) when (e.Fix.Contains(BulkEdit.Where)) { throw new EditRefusedException(e.Reason, plan.Elsewhere); }   // this run has no --where
        plan.RefuseLost(gone);
        plan.Report(gone);
        return plan;
    }

    string Elsewhere => $"Point the link at another record with {LinkRedirect.Option} first, or change it in the Creation Kit, and then run edit with {Option} on the new {Self}.";

    /// <summary>The other plugin's records that have a number of this plugin or of one of its masters, and that neither this plugin nor any of its masters holds.</summary>
    void FindTheirs(string from, List<string> masters)
    {
        if (!GameData.IsPlainPluginName(from)) throw new EditRefusedException($"{Option} {plugin} isn't a plugin's file name.", "Give the file name alone, for example OtherMod.esm, and its folder with --masters-dir.");
        if (from.Equals(ids.Self, StringComparison.OrdinalIgnoreCase)) throw new EditRefusedException($"{Option} {plugin} is the plugin itself.", "Name the plugin that put the records into a master's range.");
        if (masters.Contains(from, StringComparer.OrdinalIgnoreCase)) throw new EditRefusedException($"{plugin} is a master of {Self}, so {Self} can link to every record in it.", $"Leave out {Option}.");
        if (masterPath(from) is not { } path || RawHeader.Read(path) is not { } header)
            throw new EditRefusedException($"{Option} {plugin} {(masterPath(from) == null ? "isn't found" : "isn't a plugin")}.", Data);
        MasterList.RefuseUnreadable(plugin, header.Masters, masterPath, "its records can't be named");
        localized = (header.Flags & Flags.Localized) != 0;

        var ranges = masters.Append(ids.Self).ToHashSet(StringComparer.OrdinalIgnoreCase);
        PluginEdit.WalkMaster(from, path, masterStyle, (its, f, r) =>
        {
            var key = PluginEdit.KeyFor(its, r.FormId);
            held.Add(key);
            if (key.ID >= LinkPlaces.FirstModId && (r.Flags & Flags.Deleted) == 0 && ranges.Contains(key.ModKey.FileName.String))
                theirs[key] = (r.Sig, EditorId(f, r));
        });
        foreach (var r in records) theirs.Remove(PluginEdit.KeyFor(ids, r.FormId));
        EachInMasters([.. theirs.Keys], (_, key, _, _) => theirs.Remove(key));
        Log.Write($"edit: unlink-injected: {plugin} holds {held.Count} records, {theirs.Count} of them in the range of {Self} or of a master, which don't have them");
        if (theirs.Count == 0)
            throw new EditRefusedException($"{plugin} put no record into the range of {Self} or of one of its masters.", $"Check the name. `sf-mod-check check {plugin}` gives a WARNING for each injected record of a plugin.");
    }

    string Named(FormKey key) => CopyRecords.Shown(theirs[key].Sig, theirs[key].EditorId, key);

    /// <summary>The links to those records. Refuses the run when one of them isn't of the two kinds that can be taken out.</summary>
    List<Gone> FindGone(string inputPath, IReadOnlyList<string> folders)
    {
        var uses = new RecordUses(input, ids, records, theirs);
        uses.Find(records, inputPath, folders, "an injected record");
        var unread = uses.Unread(masterStyle).ToList();
        if (uses.Uses.Count + unread.Count == 0)
            throw new EditRefusedException($"nothing in {Self} links to a record that {plugin} put into the range of one of its masters.", $"Leave out {Option}.");

        var by = uses.Uses.Select(u => PluginEdit.KeyFor(ids, u.By.FormId)).ToHashSet();
        var listed = new Dictionary<FormKey, List<(string Field, FormKey Of)>>();
        using (var mod = Open(input))
            foreach (var r in mod.EnumerateMajorRecords().Where(r => by.Contains(r.FormKey)))
            {
                var its = listed[r.FormKey] = [];
                LinkFields.Each(r, null, (field, link) => { if (theirs.ContainsKey(link.FormKey)) its.Add((field, link.FormKey)); });
            }

        var gone = new List<Gone>();
        var stay = unread.Select(u => $"{Shown(u.By)} ({SafeText.OneLine(u.Field)} at byte {u.At}, bytes sf-mod-check can't read)").ToList();
        foreach (var g in uses.Uses.GroupBy(u => (u.By.Offset, u.Of)))
        {
            var (rec, places) = (g.First().By, g.ToList());
            var key = PluginEdit.KeyFor(ids, rec.FormId);
            var its = listed.GetValueOrDefault(key, []).Where(l => l.Of == g.Key.Of).ToList();
            // each place in the bytes must be a link that Mutagen lists too, in a type that BulkEdit changes, and in a field of the record itself
            bool readable = places.All(u => u.Kind == UseKind.Link) && its.Count == places.Count && !BulkEdit.InGroups.Contains(rec.Sig) && FindWhere.Types.Value.ContainsKey(rec.Sig);
            var ways = !readable ? [] : its.Select(l => Way(rec, key, l.Field, g.Key.Of, places)).OfType<Gone>().ToList();
            if (readable && ways.Count == its.Count) gone.AddRange(ways);
            else stay.Add($"{Shown(rec)} ({string.Join(", ", (its.Count > 0 ? its.Select(l => LinkFields.Shown(l.Field)) : g.Select(u => SafeText.OneLine(u.Field ?? "its place isn't known"))).Distinct())})");
        }
        Refuse(stay);
        return gone;
    }

    void Refuse(List<string> stay)
    {
        foreach (var s in stay) Log.Write($"edit: unlink-injected: can't be taken out: {s}");
        if (stay.Count > 0)
            throw new EditRefusedException($"{Self} links to records that {plugin} put into the range of one of its masters in {stay.Count} place{(stay.Count == 1 ? "" : "s")} where edit can't take a link out: {string.Join("; ", stay.Take(3))}{(stay.Count > 3 ? $"; and {stay.Count - 3} more (--log names them all)" : "")}.", Elsewhere);
    }

    /// <summary>How a link in a field of a record is taken out, or null when it can't be: an entry of a known list, or an optional link that is all its field holds.</summary>
    static Gone? Way(RawRecord rec, FormKey key, string path, FormKey of, List<RecordUse> places)
    {
        if (path.Split('.') is not [var owner, var name] || owner != rec.Sig) return null;
        if (BulkEdit.Shortens(rec.Sig, name)) return new(rec, key, name, of, null);
        var field = FindWhere.ParseFields([name], out _)![0];
        bool optional = FindWhere.Check(rec.Sig, [field], Option) == null && field.Declared!.GetInterfaces().Append(field.Declared).Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IFormLinkNullableGetter<>));
        return optional && places is [{ Field: { } single }] ? new(rec, key, name, of, single) : null;
    }

    /// <summary>Refuses a run that takes a whole field out of a record that needs it (its only link, or the last entry of a list): every official record of the
    /// type has it, or a master's version of this record does, whose links the game would lose.</summary>
    void RefuseLost(List<Gone> gone)
    {
        var lost = new Dictionary<FormKey, (RawRecord By, HashSet<string> Fields)>();
        var stay = new Dictionary<(FormKey, string Field), string>();
        void Keep(FormKey key, string field, string why) => stay.TryAdd((key, field), $"{Shown(lost[key].By)} ({SafeText.OneLine(field)}: {why})");
        foreach (var (key, by) in gone.DistinctBy(l => l.Key).Select(l => (l.Key, l.By)))
        {
            var body = PluginEdit.Body(input, by);
            var left = Subrecords.Parse(Change(by)!.Value.Body!(body), out _);
            var fields = Subrecords.Parse(body, out _).Select(f => f.Type).Except(left.Select(f => f.Type)).ToHashSet();
            if (fields.Count == 0) continue;
            lost[key] = (by, fields);
            var lacks = new RequiredFields.Findings();
            RequiredFields.Check(by, left, () => "", lacks);
            foreach (var f in fields.Where(f => lacks.Missing.ContainsKey((by.Sig, f)))) Keep(key, f, "every official record of its type has it");
        }
        EachInMasters([.. lost.Keys.Where(k => !k.ModKey.FileName.String.Equals(ids.Self, StringComparison.OrdinalIgnoreCase))], (m, key, f, r) =>
        {
            foreach (var t in Subrecords.Parse(PluginEdit.Body(f, r), out _).Select(x => x.Type).Where(lost[key].Fields.Contains))
                Keep(key, t, $"the record has that field in {SafeText.OneLine(m)}, and would lose it");
        });
        Refuse([.. stay.Values]);
    }

    /// <summary>What the report says: each link that went, and how the records can be kept in the other plugin.</summary>
    void Report(List<Gone> gone)
    {
        static string S(int n) => n == 1 ? "" : "s";
        var by = gone.Select(l => l.Key).Distinct().ToList();
        var copy = by.Where(k => !held.Contains(k)).ToList();
        var those = copy.Count == 1 ? "that record" : "those records";
        string keep;
        if (copy.Count == 0) keep = $"{plugin} holds its own version of {(by.Count == 1 ? "that record" : "each of those records")}, so nothing has to be copied";
        else if (localized) keep = $"{plugin} is localized, so `sf-mod-check copy` can't put {those} as before into it";
        else
        {
            bool few = copy.Count <= LongList.Listed;
            var named = few ? string.Join(" ", copy.Select(k => $"--record {k}")) : "--records-from <file>";
            keep = $"To keep {those} as before in {plugin}, which then has to load after {Self}: `sf-mod-check copy {Self} --into {plugin} --out <new plugin> {named}`, with this plugin as it was and not the new one"
                + (few ? "" : ". --json names the records for the file") + (copy.Count == by.Count ? "" : $". {plugin} holds its own version of {by.Count - copy.Count} more");
        }
        int targets = gone.Select(l => l.Of).Distinct().Count();
        Changes.Add(new(Option[2..], null, $"{gone.Count} link{S(gone.Count)} to {targets} record{S(targets)} of {plugin} taken out of {by.Count} record{S(by.Count)}. {keep}"));
        Changes.AddRange(gone.Select(l => new EditChange(Option[2..], l.Key.ToString(), $"{Shown(l.By)}: {l.Field}: the link to {Named(l.Of)} taken out") { Bulk = (l.By.Sig, EditorId(l.By), l.Field, l.Of.ToString(), null) }));
        Log.Write($"edit: unlink-injected: {gone.Count} links go from {by.Count} records");
    }

    /// <summary>The record without those links; null for one that keeps all it has.</summary>
    public override PluginEdit.RecordChange? Change(RawRecord rec) => edits.Select(e => e.Change(rec)).FirstOrDefault(c => c != null);

    public override DiffAllowance Allow(DiffAllowance allow) => edits.Aggregate(allow, (a, e) => e.Allow(a));

    /// <summary>What is wrong with the new file, or null: each changed record must be as planned, and Mutagen must read no link to one of those records anywhere.</summary>
    public override string? Problem(string file, IReadOnlyList<TextTarget> edited)
    {
        foreach (var e in edits)
            if (e.Problem(file) is { } wrong) return wrong;
        using var mod = Open(File.ReadAllBytes(file));
        foreach (var r in mod.EnumerateMajorRecords())
            try
            {
                if (r.EnumerateFormLinks(iterateNestedRecords: false).FirstOrDefault(l => theirs.ContainsKey(l.FormKey)) is { } link)
                    return $"{SafeText.OneLine(r.EditorID ?? r.FormKey.ToString())} still links to {Named(link.FormKey)}";
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"edit: unlink-injected: the links of {r.FormKey} can't be listed: {SafeText.OneLine(e.Message)}"); }
        return null;
    }
}
