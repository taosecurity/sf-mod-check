// sf-mod-check find --plugin <plugin> --needs <master> (0.43.0): what makes a plugin need one of its masters. Three parts: the records
// of the master that the plugin overrides, the fields that link to one of its records (LinkPlaces, which finds the links that Mutagen
// doesn't list too), and, apart from those, the numbers that may be links. `edit --drop-master` and `clean` keep a master for the same
// reasons (PluginEdit.PrepareDrop). When none is found, the drop itself is tried in memory, so this never calls a master unneeded that
// those two keep.
using System.Text;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using SfModCheck.Conflict;

namespace SfModCheck;

internal sealed class MasterNeeds
{
    /// <summary>A record as the report names it.</summary>
    /// <param name="Sig">null for a record the master doesn't have</param>
    internal sealed record Rec(string? Sig, FormKey Key, string? EditorId)
    {
        public override string ToString() => $"{(Sig == null ? "" : SafeText.OneLine(Sig) + " ")}{(string.IsNullOrEmpty(EditorId) ? "" : SafeText.OneLine(EditorId) + " ")}[{SafeText.OneLine(Key.ToString())}]";
    }

    /// <summary>One number in a record that names one of the master's records.</summary>
    /// <param name="Field">the subrecord; null when nothing shows where the link is</param>
    /// <param name="Nth">which of the record's subrecords of this type, from 1; 0 when it has one</param>
    /// <param name="At">the number's place in the subrecord, from 0; -1 when it isn't known</param>
    /// <param name="Name">Mutagen's name of the field; null when Mutagen doesn't list the link</param>
    internal sealed record Use(Rec From, string? Field, int Nth, int At, Rec To, string? Name);

    public required string Plugin, Master;
    /// <summary>Why nothing was looked for, or null.</summary>
    public string? Problem;
    public List<Rec> Overrides = [];
    public List<Use> Links = [], MayBe = [];
    /// <summary>The master's records that only the plugin's header lists or a group of its records names.</summary>
    public List<string> Elsewhere = [];
    public List<string> Notes = [], NotChecked = [];
    /// <summary>With nothing found: why `edit --drop-master` refuses all the same; null when it would drop the master.</summary>
    public string? DropRefused;

    /// <summary>Numbers that may be links weren't looked for: small counts look like the numbers of the first full master's records, and something else uses it.</summary>
    public bool NotLooked;

    public bool Found => Needed || MayBe.Count > 0;
    public bool Needed => Overrides.Count + Links.Count + Elsewhere.Count > 0;
    bool Settled => NotChecked.Count == 0 && DropRefused == null;
    /// <summary>0: something needs the master or may need it; 1: nothing does; 2: it couldn't be settled.</summary>
    public int ExitCode => !Settled ? 2 : Found ? 0 : 1;

    public string ResultText
    {
        get
        {
            var counts = $"{Localize.Count(Overrides.Count, "override")}, {Localize.Count(Links.Count, "link")}"
                + (NotLooked && MayBe.Count == 0 ? "" : $", {MayBe.Count} {(MayBe.Count == 1 ? "number that may be a link" : "numbers that may be links")}")
                + (Elsewhere.Count > 0 ? $", {Localize.Count(Elsewhere.Count, "other place")}" : "")
                + (NotLooked ? $"; {(MayBe.Count == 0 ? "numbers that may be links" : "more such numbers")} not looked for, because small counts look like numbers of {Master}'s records" : "") + (NotChecked.Count > 0 ? $"; {Localize.Count(NotChecked.Count, "thing")} not checked" : "");
            return Needed ? $"NEEDED: {Plugin} uses {Master} ({counts})"
                : MayBe.Count > 0 ? $"MAY BE NEEDED: {counts}"
                : !Settled ? $"NOT SETTLED: nothing was found in {Plugin} that uses {Master}, but {(DropRefused != null ? "edit --drop-master refuses to drop it" : "not everything could be checked")}"
                : $"NOT NEEDED: nothing in {Plugin} uses {Master}";
        }
    }

    public static MasterNeeds Of(PluginInfo plugin, string asked, IReadOnlyList<PluginInfo> plugins)
    {
        var input = File.ReadAllBytes(plugin.Path);
        var (style, masters, headerSize, records) = PluginEdit.Layout(input);
        string? PathOf(string m) => plugins.FirstOrDefault(p => p.FileName.Equals(m, StringComparison.OrdinalIgnoreCase))?.Path;
        Style? StyleOf(string m) => PathOf(m) is { } p ? RawHeader.Read(p)?.Style : null;
        var master = masters.Find(m => m.Equals(asked.Trim(), StringComparison.OrdinalIgnoreCase));
        var r = new MasterNeeds { Plugin = SafeText.OneLine(plugin.FileName), Master = SafeText.OneLine(master ?? asked.Trim()) };
        if (master == null)
        {
            r.Problem = $"{r.Master} isn't a master of {r.Plugin}; its masters: {(masters.Count == 0 ? "none" : string.Join(", ", masters.Select(SafeText.OneLine)))}";
            return r;
        }
        if (PathOf(master) is not { } masterPath)
        {
            r.Problem = $"{r.Master} can't be found, so its records can't be told from other numbers; name its folder with --masters-dir";
            return r;
        }
        var ids = new IdMap(plugin.FileName, style, masters.Select(m => (m, StyleOf(m) ?? Style.Full)));
        var (own, masterStyle) = PluginEdit.MasterRecords(master, masterPath, StyleOf);
        // the digits in front of every number of the master's records
        int place = ids.List(masterStyle).ToList().IndexOf(master);
        var (front, rest) = masterStyle switch { Style.Light => (0xFE000000u | (uint)place << 12, 0xFFFu), Style.Medium => (0xFD000000u | (uint)place << 16, 0xFFFFu), _ => ((uint)place << 24, 0xFFFFFFu) };
        bool IsMasters(uint number) => (number & ~rest) == front;
        bool Names(uint number) => IsMasters(number) && own.Contains(number & rest);
        FormKey Key(uint number) => PluginEdit.KeyFor(ids, number);
        List<(string Type, byte[] Data)> FieldsOf(RawRecord rec) => Subrecords.Parse(PluginEdit.Body(input, rec), out _);
        string? EditorId(RawRecord rec) => RecordIndex.EditorId(PluginEdit.Body(input, rec));

        // where the records' bytes hold a number of one of the master's records: in the fields whose layout HiddenNumbers knows, and in all others
        var sure = new Dictionary<long, List<(int Field, int At, uint Number)>>();
        var hits = new Dictionary<long, List<(int Field, int At, uint Number)>>();
        foreach (var rec in records)
        {
            if (IsMasters(rec.FormId)) r.Overrides.Add(new(rec.Sig, Key(rec.FormId), EditorId(rec)));
            var its = FieldsOf(rec);
            for (int f = 0; f < its.Count; f++)
            {
                var data = its[f].Data;
                var layout = HiddenNumbers.Links(rec.Sig, its[f].Type, data);
                foreach (var at in layout ?? Enumerable.Range(0, Math.Max(0, data.Length - 3)))
                    if (LinkPlaces.U32(data, at) is > 0 and var v && (layout != null ? IsMasters(v) : Names(v)))
                    {
                        var into = layout != null ? sure : hits;
                        if (!into.TryGetValue(rec.Offset, out var l)) into[rec.Offset] = l = [];
                        l.Add((f, at, v));
                    }
            }
        }

        // the links Mutagen lists, by record, with the fields that hold them. Each leaves out a record's child records, which come by themselves
        var listed = new Dictionary<FormKey, Dictionary<FormKey, List<string>>>();
        var shown = new Dictionary<string, string>();
        bool cut = false;
        void Mutagen(Action read)   // what was read before a record Mutagen can't read is listed all the same
        {
            try { read(); }
            catch (Exception e) when (Fatal.Recoverable(e) && e is not EditRefusedException)
            {
                if (!cut) r.NotChecked.Add($"Mutagen can't read {r.Plugin} to its end ({e.GetType().Name}: {SafeText.OneLine(e.Message)}), so links can be missing here; run `sf-mod-check check` on it");
                cut = true;
            }
        }
        Mutagen(() =>
        {
            foreach (var rec in plugin.Mod.EnumerateMajorRecords())
            {
                var its = new Dictionary<FormKey, List<string>>();
                LinkFields.Each(rec, null, (field, l) =>
                {
                    if (!l.FormKey.ModKey.FileName.String.Equals(master, StringComparison.OrdinalIgnoreCase)) return;
                    if (!shown.TryGetValue(field, out var name)) shown[field] = name = LinkFields.Shown(field);
                    if (!its.TryGetValue(l.FormKey, out var at)) its[l.FormKey] = at = [];
                    if (!at.Contains(name)) at.Add(name);
                });
                if (its.Count > 0) listed[rec.FormKey] = its;
            }
        });

        // where each link is, and the numbers that may be one
        var about = records.Where(rec => sure.ContainsKey(rec.Offset) || hits.ContainsKey(rec.Offset) || listed.ContainsKey(Key(rec.FormId))).ToList();
        Dictionary<long, LinksInDoubt.Known> known = [];
        try { if (about.Count > 0) known = LinksInDoubt.Ask(input, plugin.Path, ids, records, about, masters, PathOf); }
        catch (EditRefusedException e) { r.NotChecked.Add($"only the links Mutagen lists are here, without their places: {e.Reason}"); }
        var uses = new Dictionary<long, List<(int Field, int At, FormKey To, bool Sure)>>();
        foreach (var rec in records)
        {
            var key = Key(rec.FormId);
            var its = known.GetValueOrDefault(rec.Offset) ?? new([], []);
            var here = its.Links.Where(p => IsMasters(p.Number)).Select(p => (p.Field, p.At, To: Key(p.Number), Sure: true)).ToList();
            var at = here.Select(h => (h.Field, h.At)).ToHashSet();
            here.AddRange(sure.GetValueOrDefault(rec.Offset, []).Where(x => at.Add((x.Field, x.At))).Select(x => (x.Field, x.At, Key(x.Number), true)));
            var unsure = its.Unsure.Where(p => p.Field >= 0 && IsMasters(p.Number)).Select(p => (p.Field, p.At, To: Key(p.Number))).ToList();
            if (listed.GetValueOrDefault(key) is { } mutagens)
                foreach (var to in mutagens.Keys.Except(here.Select(h => h.To)).ToList())
                {
                    // a link that Mutagen lists is where its number stands. Not for the first full master, whose numbers a count can be too
                    var places = front == 0 ? [] : unsure.Where(p => p.To == to).ToList();
                    here.AddRange(places.Count > 0 ? places.Select(p => (p.Field, p.At, to, true)) : [(-1, -1, to, true)]);
                    unsure.RemoveAll(places.Contains);
                }
            if (sure.ContainsKey(rec.Offset) || hits.ContainsKey(rec.Offset)) here.AddRange(unsure.Select(p => (p.Field, p.At, p.To, false)));
            if (rec.Sig == "PERK")   // the numbers in an activity's text
                here.AddRange(FieldsOf(rec).SelectMany((f, i) => f.Type != PerkActivityLinks.Field ? [] : PerkActivityLinks.Places(f.Data).Where(p => IsMasters(p.Number)).Select(p => (i, p.At, Key(p.Number), true))));
            if (here.Count > 0) uses[rec.Offset] = here;
        }

        // the records that only the header or a group names
        var named = new List<(FormKey Key, string How)>();
        foreach (var (type, data) in Subrecords.Parse(input.AsSpan(24, (int)headerSize), out _))
            if (type is "ONAM" or "TNAM")
                for (int at = type == "TNAM" ? 4 : 0; at + 4 <= data.Length; at += 4)
                    if (Names(LinkPlaces.U32(data, at))) named.Add((Key(LinkPlaces.U32(data, at)), "the header's list of changed records names"));
        for (long at = 24 + headerSize; at + 24 <= input.Length;)   // Layout has been through the same groups and records
        {
            bool group = input.AsSpan((int)at, 4).SequenceEqual("GRUP"u8);
            if (group && LinkPlaces.U32(input, (int)at + 12) is 1 or 6 or 7 or 8 or 9 or 10 && Names(LinkPlaces.U32(input, (int)at + 8))) named.Add((Key(LinkPlaces.U32(input, (int)at + 8)), "a group of records is under"));
            at += 24 + (group ? 0 : LinkPlaces.U32(input, (int)at + 4));
        }
        var over = r.Overrides.Select(o => o.Key).ToHashSet();
        named = named.Distinct().Where(n => !over.Contains(n.Key)).ToList();

        // With nothing so far, the drop is tried. A number in bytes that Mutagen keeps raw or doesn't read can refuse it, so then those are listed.
        // Beside a sure use they are listed too, but not for the first full master: its numbers have no digits in front, and every count looks like one
        bool none = uses.Count + r.Overrides.Count + named.Count + r.NotChecked.Count == 0;
        if (none)
            try { PluginEdit.Apply(input, plugin.FileName, StyleOf, new EditPlan { DropMaster = master, StopAtFirstUse = true }, plugin.Path, PathOf); }
            catch (EditRefusedException e) { r.DropRefused = e.Reason; }
        var open = records.Where(x => hits.ContainsKey(x.Offset)).SelectMany(x =>
        {
            var taken = uses.GetValueOrDefault(x.Offset, []).Where(u => u.At >= 0).Select(u => (u.Field, u.At)).ToHashSet();
            return hits[x.Offset].Where(h => !Enumerable.Range(h.At - 3, 7).Any(at => taken.Contains((h.Field, at)))).Select(h => (x, h.Field, h.At));
        }).ToList();
        r.NotLooked = !none && front == 0 && open.Count > 0;
        if (r.DropRefused != null || !none && front != 0)
        {
            if (open.Count > 0) Mutagen(() =>
            {
                foreach (var (rec, field, at) in PluginEdit.UnreadHits(input, input.AsSpan(0, 24 + (int)headerSize).ToArray(), open, x => ids.Decode(x.FormId) is var d && d.File != null ? (d.File.ToLowerInvariant(), d.Local) : null,
                    plugin.FileName, PluginEdit.MutagenStyles(masters, StyleOf), false, out _))
                {
                    if (!uses.TryGetValue(rec.Offset, out var l)) uses[rec.Offset] = l = [];
                    l.Add((field, at, Key(hits[rec.Offset].First(h => h.Field == field && h.At == at).Number), false));
                }
            });
            if (uses.Count > 0) r.DropRefused = null;
        }

        // the names of the master's records
        var wanted = uses.Values.SelectMany(l => l.Select(u => u.To)).Concat(named.Select(n => n.Key)).ToHashSet();
        var names = new Dictionary<FormKey, Rec>();
        if (wanted.Count > 0)
            PluginEdit.WalkMaster(master, masterPath, StyleOf, (its, f, rec) =>
            {
                if (PluginEdit.KeyFor(its, rec.FormId) is var k && wanted.Contains(k)) names[k] = new(rec.Sig, k, RecordIndex.EditorId(PluginEdit.Body(f, rec)));
            });
        // a record that no plugin holds, such as the player's, is one the game makes itself
        Rec To(FormKey k) => names.GetValueOrDefault(k) ?? (Checker.EngineForms.Value.TryGetValue((k.ModKey.FileName.String.ToLowerInvariant(), k.ID), out var its) ? new(its.Sig, k, its.EditorId) : new(null, k, null));
        foreach (var rec in records)
        {
            if (!uses.TryGetValue(rec.Offset, out var here)) continue;
            var from = new Rec(rec.Sig, Key(rec.FormId), EditorId(rec));
            var mutagens = listed.GetValueOrDefault(from.Key);
            var its = FieldsOf(rec).Select(f => f.Type).ToList();
            var count = its.CountBy(t => t).ToDictionary();
            var nth = new int[its.Count];
            var so = new Dictionary<string, int>();
            for (int i = 0; i < its.Count; i++) nth[i] = so[its[i]] = so.GetValueOrDefault(its[i]) + 1;
            foreach (var u in here.OrderBy(u => u.Field).ThenBy(u => u.At))
                (u.Sure ? r.Links : r.MayBe).Add(new(from, u.Field < 0 ? null : its[u.Field], u.Field >= 0 && count[its[u.Field]] > 1 ? nth[u.Field] : 0, u.At, To(u.To),
                    u.Sure && mutagens?.GetValueOrDefault(u.To) is { } n ? string.Join(" or ", n) : null));
        }
        r.Elsewhere.AddRange(named.Select(n => $"{n.How} {To(n.Key)}"));
        if (r.Overrides.Count(o => !own.Contains(o.Key.ID & rest)) is > 0 and var injected)
            r.Notes.Add($"{(injected == 1 ? "1 of the overrides is" : $"{injected} of the overrides are")} of a record that {r.Master} doesn't have: an injected record, which has the master's name in its FormKey");

        foreach (var m in masters.Where(m => m != master))
            if (MasterList.NeededBy(m, master, PathOf) is { } by)
                r.Notes.Add($"{SafeText.OneLine(m)}, another master, {(by == m ? $"has {r.Master} as a master itself" : $"needs {r.Master} through {SafeText.OneLine(by)}")}, so {r.Master} has to be installed as long as {SafeText.OneLine(m)} is a master, and clean keeps it while {r.Plugin} uses {SafeText.OneLine(m)}");
        Log.Write($"needs: {r.Plugin}, {r.Master}: {about.Count} records asked about, {hits.Values.Sum(l => l.Count)} numbers that look like its records', {r.ResultText}");
        return r;
    }

    static string Place(Use u) => u.Field == null ? u.Name ?? "a place that isn't known"
        : $"{SafeText.OneLine(u.Field)}{(u.Nth > 0 ? $" {u.Nth}" : "")}{(u.At >= 0 ? $", byte {u.At}" : "")}{(u.Name != null ? $" ({u.Name})" : "")}";

    /// <summary>The report. max: at most this many lines of each part, 0 for all.</summary>
    public List<string> Lines(int max)
    {
        var o = new List<string>();
        void Part(string title, IEnumerable<string> lines)
        {
            var all = lines.ToList();
            if (all.Count == 0) return;
            o.Add($"{title} ({all.Count}):");
            o.AddRange((max > 0 ? all.Take(max) : all).Select(l => "  " + l));
            if (max > 0 && all.Count > max) o.Add($"  ... and {all.Count - max} more (--max 0 lists them all)");
        }
        static string Line(Use u) => $"{u.From}: {Place(u)} -> {u.To}{(u.To.Sig == null ? ", which the master doesn't have" : "")}";
        Part($"records of {Master} that {Plugin} overrides", Overrides.Select(x => x.ToString()));
        Part($"links to records of {Master}", Links.Select(Line));
        Part($"numbers that may be links to records of {Master}; edit --drop-master keeps the master for them", MayBe.Select(Line));
        Part("other places", Elsewhere);
        o.AddRange(Notes.Select(n => "note: " + n));
        o.AddRange(NotChecked.Select(n => "not checked: " + SafeText.OneLine(n)));
        if (DropRefused != null) o.Add($"edit --drop-master refuses to drop {Master}: {SafeText.OneLine(DropRefused)}");
        return o;
    }

    public JsonObject Json(int max)
    {
        JsonArray List<T>(IEnumerable<T> l, Func<T, JsonNode?> node) => new((max > 0 ? l.Take(max) : l).Select(node).ToArray());
        static JsonArray All(IEnumerable<string> l) => new(l.Select(t => (JsonNode?)t).ToArray());   // these have no count beside them, so --max leaves them whole
        static JsonObject R(Rec x) => new() { ["formKey"] = x.Key.ToString(), ["type"] = x.Sig, ["editorId"] = x.EditorId };
        static JsonNode U(Use u) => new JsonObject
        {
            ["record"] = R(u.From), ["subrecord"] = u.Field, ["number"] = u.Nth > 0 ? u.Nth : 1, ["offset"] = u.At >= 0 ? u.At : null, ["field"] = u.Name, ["target"] = R(u.To),
        };
        return new()
        {
            ["master"] = Master, ["needed"] = Needed ? true : Settled && MayBe.Count == 0 ? false : null, ["overrideCount"] = Overrides.Count, ["linkCount"] = Links.Count, ["mayBeLinkCount"] = NotLooked && MayBe.Count == 0 ? null : MayBe.Count,
            ["overrides"] = List(Overrides, R), ["links"] = List(Links, U), ["mayBeLinks"] = List(MayBe, U), ["elsewhere"] = All(Elsewhere),
            ["notes"] = All(Notes), ["notChecked"] = All(NotChecked), ["dropRefused"] = DropRefused,
        };
    }
}
