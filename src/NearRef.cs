// sf-mod-check near-ref: what sits near a placed reference, or near a point in a cell, nearest first. Read only.
// In an interior cell the distance is three-dimensional; in a worldspace it is flat (X and Y), as in cell --near. The
// report says which one was used. A height limit keeps other floors out, and a filter keeps the references whose base
// (or the template the base takes its data from) has a keyword or a script.
// The walk is CellCommand.Collect's, so moved and deleted references are judged by their winning copy. This file has no
// arguments, no console and no exit codes: the command reads the options and prints Text or Json.
using System.Globalization;
using System.Text.Json.Nodes;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;
using static SfModCheck.CellCommand;

namespace SfModCheck;

public static class NearRef
{
    const int PersistentFlag = 0x400, DisabledFlag = 0x800;
    static readonly FormKey Player = FormKey.Factory("000014:Starfield.esm");

    /// <summary>What to list. Give Ref (Cell is then the cell its winning copy sits in) or Point.</summary>
    public sealed record Settings
    {
        public required FormKey Cell { get; init; }
        public FormKey? Ref { get; init; }
        public P3Float? Point { get; init; }
        public required double Radius { get; init; }
        /// <summary>The most a reference may sit above and below the center, 0 or more; null is no limit.</summary>
        public double? Up { get; init; }
        public double? Down { get; init; }
        /// <summary>A keyword's EditorID or FormKey.</summary>
        public string? Keyword { get; init; }
        /// <summary>An attached script's name (letter case ignored).</summary>
        public string? Script { get; init; }
    }

    /// <summary>A reference in range.</summary>
    public sealed class Row
    {
        public required FormKey Key;
        public required string Type;
        public string? EditorId, Base, BaseType;
        public P3Float Position, Rotation;
        public double Distance, Height;
        public required string AddedBy, Winner;
        public required FormKey Cell;
        public bool Persistent, DisabledFlag;
        public string? Parent;
        public bool ParentOpposite;
        /// <summary>Whether it starts disabled, judged by its enable parent when it has one; null when that parent
        /// sits outside the cells read.</summary>
        public bool? StartsDisabled;
        /// <summary>The size of its primitive (a trigger), or a marker base's object bounds.</summary>
        public string? Bounds;
        /// <summary>Where the filter's keyword or script was found.</summary>
        public string? Match;
        /// <summary>The plugin that deleted its enable parent, or null.</summary>
        public string? ParentDeletedBy;
        /// <summary>Only partial copies were read, so fields they leave out aren't known.</summary>
        internal bool PartialOnly;
        internal FormKey? ParentKey;
        internal IFormLinkGetter? BaseLink;
        internal CellCommand.Ref Source = null!;
    }

    public sealed class Result
    {
        /// <summary>Why nothing could be listed (the command's exit 2), or null.</summary>
        public string? Problem;
        /// <summary>The problem is that no plugin has the cell.</summary>
        public bool NoCell;
        public required Settings Settings;
        public string CellText = "";
        /// <summary>The worldspace the cell sits in, or null for an interior cell.</summary>
        public string? WorldText;
        /// <summary>True when the distance ignores height (a worldspace).</summary>
        public bool Flat;
        public P3Float Center;
        public Row? CenterRow;
        /// <summary>The plugin that deleted the center reference, or null.</summary>
        public string? CenterDeletedBy;
        public List<Row> Rows = new();
        /// <summary>In range, but the filter couldn't tell (a leveled list, or a record that isn't loaded).</summary>
        public List<(Row Row, string Why)> FilterUnknown = new();
        /// <summary>Deleted by their winning copy; the last place they had is in range.</summary>
        public List<(Row Row, string By)> Deleted = new();
        /// <summary>Deleted, with no live copy in the cells read, so where they were isn't known.</summary>
        public List<(FormKey Key, string By)> DeletedNoPlace = new();
        /// <summary>Moved to another cell; the last place they had in the cells read is in range.</summary>
        public List<(FormKey Key, string? EditorId, string To, string By)> MovedOut = new();
        /// <summary>Pack-ins in range, before the filter; what they hold isn't listed.</summary>
        public int PackIns;
        /// <summary>Within the radius but outside the height limit.</summary>
        public int OutsideHeight;
        /// <summary>References and plugins that couldn't be read.</summary>
        public List<string> Unread = new();
        /// <summary>The names of the cells the rows sit in.</summary>
        internal Dictionary<FormKey, string> CellNames = new();
    }

    static string Named(string? editorId, FormKey key) => editorId is { Length: > 0 } ? $"{SafeText.OneLine(editorId)} [{key}]" : $"[{key}]";

    static string Why(Exception e) => $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}";

    /// <summary>The newest copy's value (copies oldest first), looking past partial copies that leave it out.</summary>
    static T? Newest<T>(IEnumerable<IMajorRecordGetter> copies, Func<IMajorRecordGetter, T?> get) where T : class
    {
        foreach (var c in copies.Reverse())
        {
            if (get(c) is { } v) return v;
            if (!FieldCompare.IsPartial(c)) return null;
        }
        return null;
    }

    public static Result Run(Settings s, List<PluginInfo> plugins)
    {
        var res = new Result { Settings = s };
        plugins = plugins.OrderBy(p => p.Index).ToList();

        HashSet<FormKey>? keywords = null;
        if (s.Keyword != null)
        {
            keywords = Keywords(s.Keyword, plugins, res.Unread);
            if (keywords.Count == 0) { res.Problem = $"no keyword {SafeText.OneLine(s.Keyword)} in {plugins.Count} plugins"; return res; }
        }

        var world = WorldOf(s.Cell, plugins);
        res.Flat = world != null;
        var walk = CellCommand.Collect(plugins, (c, w) => world != null ? w?.FormKey == world : c.FormKey == s.Cell, res.Unread);
        if (walk.CellCopies.Count == 0) { (res.Problem, res.NoCell) = ($"no cell [{s.Cell}] in {plugins.Count} plugins", true); return res; }
        res.CellNames = walk.CellNames;
        res.CellText = CellText(res, s.Cell);
        if (world is { } wk) res.WorldText = Named(walk.CellCopies.Select(c => c.World is { } w ? EditorIdOf(w) : null).LastOrDefault(e => !string.IsNullOrEmpty(e)), wk);

        if (s.Ref is { } center)
        {
            if (!walk.Refs.TryGetValue(center, out var cr) || !walk.WantedCells.Contains(cr.Winner.Cell))
            {
                res.Problem = $"no placed reference [{center}] in {res.CellText}";
                return res;
            }
            try { res.CenterRow = MakeRow(cr, cr.Copies); }
            catch (Exception e) when (Fatal.Recoverable(e)) { res.Problem = $"[{center}] can't be read ({Why(e)})"; return res; }
            res.Center = res.CenterRow.Position;
            if (cr.Winner.Rec.IsDeleted) res.CenterDeletedBy = cr.Winner.Plugin.FileName;
        }
        else if (s.Point is { } p) res.Center = p;
        else throw new ArgumentException("near-ref needs a reference or a point");

        bool InRange(Row row, bool count)
        {
            double dx = (double)row.Position.X - res.Center.X, dy = (double)row.Position.Y - res.Center.Y, dz = (double)row.Position.Z - res.Center.Z;
            row.Height = dz;
            row.Distance = Math.Sqrt(dx * dx + dy * dy + (res.Flat ? 0 : dz * dz));
            if (!(row.Distance <= s.Radius)) return false;
            if (!(dz > s.Up) && !(-dz > s.Down)) return true;
            if (count) res.OutsideHeight++;
            return false;
        }

        foreach (var r in walk.Refs.Values)
        {
            if (r.Key == s.Ref) continue;
            var win = r.Winner;
            if (r.Copies.All(c => c.Rec.IsDeleted)) { res.DeletedNoPlace.Add((r.Key, win.Plugin.FileName)); continue; }
            try
            {
                if (!walk.WantedCells.Contains(win.Cell))
                {
                    var here = r.Copies.Where(c => walk.WantedCells.Contains(c.Cell)).ToList();
                    var old = MakeRow(r, here);
                    if (!InRange(old, false)) continue;
                    if (win.Rec.IsDeleted) res.Deleted.Add((old, win.Plugin.FileName));
                    else res.MovedOut.Add((r.Key, old.EditorId, CellText(res, win.Cell), win.Plugin.FileName));
                    continue;
                }
                var row = MakeRow(r, r.Copies);
                if (!InRange(row, !win.Rec.IsDeleted)) continue;
                if (win.Rec.IsDeleted) res.Deleted.Add((row, win.Plugin.FileName));
                else res.Rows.Add(row);
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { res.Unread.Add($"[{r.Key}] in {win.Plugin.FileName} can't be read ({Why(e)}); it isn't listed"); }
        }

        var bases = new Bases(plugins);
        foreach (var row in res.Rows.Concat(res.Deleted.Select(d => d.Row)).Concat(res.CenterRow is { } c ? [c] : []))
        {
            if (row.PartialOnly) res.Unread.Add($"[{row.Key}]: only partial copies of it were read (its full copy is in another cell), so what they leave out isn't known");
            try { Describe(row, walk, bases, row == res.CenterRow); }
            catch (Exception e) when (Fatal.Recoverable(e)) { res.Unread.Add($"[{row.Key}]: its base or bounds can't be read ({Why(e)})"); }
        }

        res.PackIns = res.Rows.Count(r => r.BaseType == "PKIN");
        if (keywords != null || s.Script != null)
        {
            var kept = new List<Row>();
            foreach (var row in res.Rows)
            {
                bool? all = true;
                var found = new List<string>();
                string? unknown = null;
                void Take((bool? Has, string Text) a)
                {
                    if (a.Has == true) found.Add(a.Text);
                    else if (a.Has == null) { unknown ??= a.Text; if (all == true) all = null; }
                    else all = false;
                }
                try
                {
                    if (keywords != null) Take(bases.HasKeyword(row, keywords));
                    if (s.Script != null) Take(
                        ScriptEntry(row.Source.Copies.Select(c => (IMajorRecordGetter)c.Rec).ToList(), s.Script) is { } own
                            ? (!Removed(own), "script on the reference itself")   // a reference can also take its base's script away
                            : bases.HasScript(row, s.Script));
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { (all, unknown) = (null, $"its base can't be read ({Why(e)})"); }
                row.Match = found.Count > 0 ? string.Join(", ", found) : null;
                if (all == true) kept.Add(row);
                else if (all == null) res.FilterUnknown.Add((row, unknown!));
            }
            res.Rows = kept;
        }

        static IEnumerable<T> Near<T>(IEnumerable<T> l, Func<T, Row> row) =>
            l.OrderBy(x => row(x).Distance).ThenBy(x => row(x).Key.ToString(), StringComparer.Ordinal);
        res.Rows = Near(res.Rows, x => x).ToList();
        res.FilterUnknown = Near(res.FilterUnknown, x => x.Row).ToList();
        res.Deleted = Near(res.Deleted, x => x.Row).ToList();
        res.DeletedNoPlace = res.DeletedNoPlace.OrderBy(d => d.Key.ToString(), StringComparer.Ordinal).ToList();
        res.MovedOut = res.MovedOut.OrderBy(m => m.Key.ToString(), StringComparer.Ordinal).ToList();
        res.Unread = res.Unread.Distinct().ToList();
        return res;
    }

    static string CellText(Result res, FormKey c) => Named(res.CellNames.GetValueOrDefault(c), c);

    /// <summary>The worldspace a cell sits in, or null for an interior cell (or a cell no plugin has).</summary>
    static FormKey? WorldOf(FormKey cell, List<PluginInfo> plugins)
    {
        foreach (var p in plugins)
            try
            {
                foreach (var (c, w, _) in PatchCommand.AllCellsWithWorld(p.Mod))
                    if (c.FormKey == cell) return w?.FormKey;
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"near-ref: {p.FileName}: {Why(e)}"); }   // Collect reads the same cells and lists it as unread
        return null;
    }

    static HashSet<FormKey> Keywords(string q, List<PluginInfo> plugins, List<string> unread)
    {
        bool byKey = FormKey.TryFactory(q, out var key);
        var keys = new HashSet<FormKey>();
        foreach (var p in plugins)
            try
            {
                foreach (var k in p.Mod.Keywords)
                    if (byKey ? k.FormKey == key : string.Equals(EditorIdOf(k), q, StringComparison.OrdinalIgnoreCase)) keys.Add(k.FormKey);
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { unread.Add($"{p.FileName}: its keywords couldn't be read in full ({Why(e)})"); }
        return keys;
    }

    /// <summary>A reference's row from its copies (oldest first). A deleted copy keeps no fields, so a deleted reference
    /// shows the copy before it; a partial copy that leaves a field out shows the earlier copy's.</summary>
    static Row MakeRow(CellCommand.Ref r, List<CellCommand.Copy> copies)
    {
        var live = copies.Where(c => !c.Rec.IsDeleted).ToList();
        if (live.Count == 0) live = copies;
        var recs = live.Select(c => (IMajorRecordGetter)c.Rec).ToList();
        var rec = live[^1].Rec;
        var row = new Row
        {
            Key = r.Key, Type = SigOf(rec.GetType()), Cell = copies[^1].Cell, Source = r,
            EditorId = recs.Select(EditorIdOf).LastOrDefault(e => !string.IsNullOrEmpty(e)),
            AddedBy = r.Key.ModKey.FileName.String, Winner = copies[^1].Plugin.FileName,
            DisabledFlag = (rec.MajorRecordFlagsRaw & DisabledFlag) != 0,
            Persistent = (rec.MajorRecordFlagsRaw & PersistentFlag) != 0 || copies[^1].InPersistentList,
            BaseLink = Newest(recs, c => CellCommand.BaseOf((IPlacedGetter)c) is { IsNull: false } b ? b : null),
        };
        // a partial or deleted copy without a position reads as all zeros
        var at = Newest(recs, c => c is IPositionRotationGetter p && !((c.IsDeleted || FieldCompare.IsPartial(c)) && p.Position == default && p.Rotation == default) ? p : null)
                 ?? throw new InvalidDataException(rec.IsDeleted ? "every copy read is deleted, so its place isn't known" : "it has no position");
        (row.Position, row.Rotation) = (at.Position, at.Rotation);
        row.PartialOnly = recs.All(FieldCompare.IsPartial);
        var parent = Newest(recs, c => CellCommand.EnableParentOf((IPlacedGetter)c));
        if (parent is { Reference.IsNull: false })
        {
            row.ParentKey = parent.Reference.FormKey;
            row.ParentOpposite = parent.Flags.HasFlag(EnableParent.Flag.SetEnableStateToOppositeOfParent);
        }
        return row;
    }

    static void Describe(Row row, CellCommand.Walk walk, Bases bases, bool center)
    {
        row.StartsDisabled = StartsDisabled(row.Source, walk, 0);
        if (row.ParentKey is { } pk)
        {
            walk.Refs.TryGetValue(pk, out var pr);
            row.ParentDeletedBy = pr?.Winner.Rec.IsDeleted == true ? pr.Winner.Plugin.FileName : null;
            row.Parent = pk == Player ? $"the player [{pk}]" : Named(pr?.Copies.Select(c => EditorIdOf(c.Rec)).LastOrDefault(e => !string.IsNullOrEmpty(e)), pk);
        }
        string? baseId = null;
        IReadOnlyList<IMajorRecordGetter> copies = [];
        if (row.BaseLink is { } link)
        {
            copies = bases.Copies(link.FormKey, BaseTypes(link.Type));
            baseId = copies.Select(EditorIdOf).LastOrDefault(e => !string.IsNullOrEmpty(e));
            row.Base = Named(baseId, link.FormKey);
            if (copies.Count > 0) row.BaseType = SigOf(copies[^1].GetType());
        }
        var recs = row.Source.Copies.Select(c => (IMajorRecordGetter)c.Rec).Where(c => !c.IsDeleted).ToList();
        var parts = new List<string>();
        if (Newest(recs, c => (c as IPlacedObjectGetter)?.Primitive) is { } prim)
            parts.Add($"{prim.Type.ToString().ToLowerInvariant()} {F(prim.Bounds.X)} x {F(prim.Bounds.Y)} x {F(prim.Bounds.Z)} (full size)");
        else if ((center || baseId?.Contains("Marker", StringComparison.OrdinalIgnoreCase) == true)
                 && Newest(copies, c => (c as IObjectBoundedOptionalGetter)?.ObjectBounds) is { } ob)
            parts.Add($"base bounds {Pos(ob.First)} to {Pos(ob.Second)}");
        if (parts.Count == 0) return;
        parts.Add($"turned {F(row.Rotation.Z * 180 / Math.PI)} degrees");
        if (Newest(recs, c => c is IPlacedObjectGetter { Scale: not null } o ? o : null)?.Scale is { } scale && scale != 1) parts.Add($"scale {F(scale)}");
        row.Bounds = string.Join(", ", parts);
    }

    /// <summary>Whether a reference starts disabled. One with an enable parent follows that parent whatever its own flag
    /// says (official CK wiki, Reference, "Enable Parent").</summary>
    static bool? StartsDisabled(CellCommand.Ref r, CellCommand.Walk walk, int depth)
    {
        var row = MakeRow(r, r.Copies);
        if (row.ParentKey is not { } pk) return row.PartialOnly ? null : row.DisabledFlag;
        if (pk == Player) return row.ParentOpposite;   // the player is always enabled ("undelete and disable" uses this)
        if (depth >= 16 || !walk.Refs.TryGetValue(pk, out var parent) || parent.Winner.Rec.IsDeleted) return null;   // 16: a chain that loops
        return StartsDisabled(parent, walk, depth + 1) is { } d ? d != row.ParentOpposite : null;
    }

    // The record types a base may be: CellCommand.BaseTypes, and every type with object bounds, because Mutagen 0.55.0
    // leaves some placeable types, keys (KEYM) among them, out of the base object types.
    static readonly Lazy<Type[]> Bounded = new(() => Analyzer.AllConcrete.Value.Where(typeof(IObjectBoundedOptionalGetter).IsAssignableFrom).ToArray());
    static Type[] BaseTypes(Type linkType) => CellCommand.BaseTypes(linkType).Concat(Bounded.Value).Distinct().ToArray();

    static bool HasKeyword(IReadOnlyList<IMajorRecordGetter> copies, HashSet<FormKey> want) =>
        Newest(copies, c => (c as IKeywordedGetter)?.Keywords)?.Any(k => want.Contains(k.FormKey)) == true
        || Newest(copies, KeywordComponent)?.Any(k => want.Contains(k.FormKey)) == true;

    /// <summary>The keywords of a record that keeps them in a component. The records that have components share no
    /// interface for them in Mutagen.</summary>
    static IReadOnlyList<IFormLinkGetter<IKeywordGetter>>? KeywordComponent(IMajorRecordGetter r) =>
        (r.GetType().GetProperty("Components")?.GetValue(r) as IEnumerable<IAComponentGetter>)?.OfType<IKeywordFormComponentGetter>().FirstOrDefault()?.Keywords;

    /// <summary>The script's entry in the winning script data, or null.</summary>
    static IScriptEntryGetter? ScriptEntry(IReadOnlyList<IMajorRecordGetter> copies, string want) =>
        Newest(copies, c => (c as IHaveVirtualMachineAdapterGetter)?.VirtualMachineAdapter)?.Scripts
            .FirstOrDefault(x => string.Equals(x.Name?.Trim(), want.Trim(), StringComparison.OrdinalIgnoreCase));

    static bool Removed(IScriptEntryGetter e) => e.Flags.HasFlag(Mutagen.Bethesda.Starfield.ScriptEntry.Flag.Removed);

    static bool HasScript(IReadOnlyList<IMajorRecordGetter> copies, string want) => ScriptEntry(copies, want) is { } e && !Removed(e);

    /// <summary>The base records and their templates, read as they are asked for.</summary>
    sealed class Bases(List<PluginInfo> plugins)
    {
        readonly ILinkCache cache = plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>();
        readonly Dictionary<FormKey, IReadOnlyList<IMajorRecordGetter>> known = new();
        readonly Dictionary<(FormKey, string), (bool?, string)> answers = new();

        /// <summary>A record's copies, oldest first; empty when no plugin has it.</summary>
        public IReadOnlyList<IMajorRecordGetter> Copies(FormKey key, params Type[] types)
        {
            if (known.TryGetValue(key, out var l)) return l;
            l = [];
            if (cache.TryResolveIdentifier(key, types, out _, out var type) && type != null)
                l = cache.ResolveAll(key, type).Reverse().ToList();   // it gives the winning copy first
            return known[key] = l;
        }

        /// <summary>Whether a row's base has one of the keywords (true, false, or null for not known) and where. An actor
        /// also has its race's keywords (official CK wiki, Race).</summary>
        public (bool? Has, string Text) HasKeyword(Row row, HashSet<FormKey> want) => Answer(row, "keyword", () =>
        {
            var own = Source(row, Npc.TemplateActorType.Keywords, t => t.KeywordsTemplate);
            if (own.Unknown == null && NearRef.HasKeyword(own.Copies, want)) return (true, $"keyword {own.Where}");
            if (own.Copies.Count == 0 || own.Copies[^1] is not INpcGetter) return own.Unknown != null ? (null, own.Unknown) : (false, "");
            var traits = Source(row, Npc.TemplateActorType.Traits, t => t.TraitTemplate);
            if (traits.Unknown == null && Newest(traits.Copies, c => ((INpcGetter)c).Race is { IsNull: false } r ? r : null) is { } race)
            {
                var copies = Copies(race.FormKey, typeof(IRaceGetter));
                if (copies.Count == 0) return (null, $"its race [{race.FormKey}] isn't in the plugins read");
                if (NearRef.HasKeyword(copies, want)) return (true, $"keyword from race {NameOf(copies, race.FormKey)}");
            }
            return (own.Unknown ?? traits.Unknown) is { } why ? (null, why) : (false, "");
        });

        public (bool? Has, string Text) HasScript(Row row, string script) => Answer(row, "script", () =>
        {
            var own = Source(row, Npc.TemplateActorType.Script, t => t.ScriptTemplate);
            return own.Unknown != null ? (null, own.Unknown) : NearRef.HasScript(own.Copies, script) ? (true, $"script {own.Where}") : (false, "");
        });

        (bool?, string) Answer(Row row, string what, Func<(bool?, string)> find)
        {
            if (row.BaseLink is not { } link) return (null, "it has no base that can be read");
            return answers.TryGetValue((link.FormKey, what), out var a) ? a : answers[(link.FormKey, what)] = find();
        }

        static string NameOf(IReadOnlyList<IMajorRecordGetter> copies, FormKey key) =>
            Named(copies.Select(EditorIdOf).LastOrDefault(e => !string.IsNullOrEmpty(e)), key);

        /// <summary>The record a row's base takes a category of its data from: itself, or for an NPC that takes the
        /// category from a template (official CK wiki, Template Data) that template: the category's own, or else the
        /// default one. Unknown says why it can't be told; Copies then holds the last record read.</summary>
        (IReadOnlyList<IMajorRecordGetter> Copies, string Where, string? Unknown) Source(Row row, Npc.TemplateActorType category,
                                                                                       Func<ITemplateActorsGetter, IFormLinkGetter> categoryTemplate)
        {
            var link = row.BaseLink!;
            var seen = new HashSet<FormKey>();
            var copies = Copies(link.FormKey, BaseTypes(link.Type));
            IReadOnlyList<IMajorRecordGetter> last = [];
            var key = link.FormKey;
            for (var place = "base"; ; place = "template")
            {
                if (copies.Count == 0) return (last, "", $"its {place} [{key}] isn't in the plugins read");
                var name = NameOf(copies, key);
                if (SigOf(copies[^1].GetType()).StartsWith("LVL", StringComparison.Ordinal))
                    return (last, "", $"its {place} is the leveled list {name}, so what spawns isn't known");
                last = copies;
                var where = place == "base" ? "on the base" : $"from template {name}";
                if (!seen.Add(key) || copies[^1] is not INpcGetter) return (copies, where, null);
                var uses = copies.Reverse().TakeUntilFull().OfType<INpcGetter>().Select(n => n.UseTemplateActors).FirstOrDefault(u => u != 0);
                var target = !uses.HasFlag(category) ? null
                    : Newest(copies, c => ((INpcGetter)c).TemplateActors is { } t && categoryTemplate(t) is { IsNull: false } own ? own : null)
                      ?? Newest(copies, c => ((INpcGetter)c).DefaultTemplate is { IsNull: false } d ? (IFormLinkGetter)d : null);
                if (target == null) return (copies, where, null);
                key = target.FormKey;
                copies = Copies(key, typeof(INpcGetter), typeof(ILeveledNpcGetter));
            }
        }
    }

    /// <summary>Copies newest first, up to and including the first full one.</summary>
    static IEnumerable<IMajorRecordGetter> TakeUntilFull(this IEnumerable<IMajorRecordGetter> newestFirst)
    {
        foreach (var c in newestFirst)
        {
            yield return c;
            if (!FieldCompare.IsPartial(c)) yield break;
        }
    }

    // two decimals: a game unit is a meter, and what sits on a desk is centimeters apart
    static string F(double v) => (Math.Round(v, 2) + 0.0).ToString("0.00", CultureInfo.InvariantCulture);
    static string Pos(P3Float p) => $"({F(p.X)}, {F(p.Y)}, {F(p.Z)})";
    static string S(int n) => n == 1 ? "" : "s";

    static string RowText(Result res, Row r)
    {
        var marks = new List<string> { r.Persistent ? "persistent" : "temporary" };
        if (r.StartsDisabled == true) marks.Add("starts disabled");
        if (r.Parent != null)
            marks.Add($"follows enable parent {r.Parent}{(r.ParentOpposite ? " (opposite)" : "")}" +
                      (r.ParentDeletedBy is { } gone ? $", which {SafeText.OneLine(gone)} deletes" : r.StartsDisabled == null ? ", whose start state isn't known here" : ""));
        return $"{Named(r.EditorId, r.Key)} {r.Type}" +
               (r.Base != null ? $" base {r.Base}{(r.BaseType != null ? $" ({r.BaseType})" : " (not in the plugins read)")}" : "") +
               $" at {Pos(r.Position)} {string.Join(", ", marks)}" +
               (r.Bounds != null ? $"; {r.Bounds}" : "") + (r.Match != null ? $"; {r.Match}" : "") +
               (r.Cell != res.Settings.Cell ? $"; in {CellText(res, r.Cell)}" : "") +
               $"; added by {SafeText.OneLine(r.AddedBy)}, winning copy in {SafeText.OneLine(r.Winner)}";
    }

    static string Measure(Row r) => $"{F(r.Distance),8}  height {(Math.Round(r.Height, 2) >= 0 ? "+" : "")}{F(r.Height)}  ";

    static string CenterText(Result res) => res.CenterRow is { } c ? Named(c.EditorId, c.Key) : Pos(res.Center);

    static string FilterText(Settings s) => string.Join(" and ", new[]
    {
        s.Keyword != null ? $"keyword {SafeText.OneLine(s.Keyword)}" : null, s.Script != null ? $"script {SafeText.OneLine(s.Script)}" : null,
    }.OfType<string>());

    /// <summary>The report's lines, the RESULT line last. max: the most references listed (0 lists them all).</summary>
    public static IEnumerable<string> Text(Result res, int max)
    {
        if (res.Problem != null)
        {
            foreach (var u in res.Unread) yield return $"not read: {u}";
            yield return $"RESULT: CANNOT CHECK ({res.Problem})";
            yield break;
        }
        var s = res.Settings;
        yield return $"Near {CenterText(res)} in {res.CellText}{(res.WorldText != null ? $" of worldspace {res.WorldText}" : "")}, radius {F(s.Radius)}" +
                     (s.Up is { } up ? $", at most {F(up)} above" : "") + (s.Down is { } down ? $", at most {F(down)} below" : "");
        yield return res.Flat ? "  distance: flat (X and Y), because the cell is in a worldspace; its other cells are searched too"
                              : "  distance: three-dimensional (an interior cell)";
        if (res.CenterRow is { } c) yield return $"  center: {RowText(res, c)}";
        if (res.CenterDeletedBy is { } by) yield return $"  the center is deleted by {SafeText.OneLine(by)}; its last place is used";
        var filter = FilterText(s);
        if (filter != "") yield return $"  filter: only references with {filter}";
        yield return res.Rows.Count == 0 ? "References (0)." : $"References ({res.Rows.Count}):";
        foreach (var r in max == 0 ? res.Rows : res.Rows.Take(max)) yield return Measure(r) + RowText(res, r);
        if (max != 0 && res.Rows.Count > max) yield return $"  ... and {res.Rows.Count - max} more (--max 0 lists them all)";
        if (res.FilterUnknown.Count > 0)
        {
            yield return $"In range, but the filter can't tell ({res.FilterUnknown.Count}):";
            // one line per reason: a room can hold dozens of the same loot list
            var groups = res.FilterUnknown.GroupBy(u => (u.Row.Base, u.Why)).ToList();
            foreach (var g in max == 0 ? groups : groups.Take(max))
                yield return $"  {g.Count()} of base {g.Key.Base ?? "unknown"}, the nearest {Named(g.First().Row.EditorId, g.First().Row.Key)} at {F(g.First().Row.Distance)}: {g.Key.Why}";
            if (max != 0 && groups.Count > max) yield return $"  ... and {groups.Count - max} more bases (--max 0 lists them all)";
        }
        if (res.OutsideHeight > 0) yield return $"Outside the height limit: {res.OutsideHeight} more within the radius";
        if (res.MovedOut.Count > 0) yield return $"Moved out ({res.MovedOut.Count}):";
        foreach (var m in res.MovedOut) yield return $"  {Named(m.EditorId, m.Key)} to {m.To} by {SafeText.OneLine(m.By)}";
        if (res.Deleted.Count > 0) yield return $"Deleted ({res.Deleted.Count}):";
        foreach (var (r, who) in res.Deleted) yield return $"  {Named(r.EditorId, r.Key)} deleted by {SafeText.OneLine(who)}";
        if (res.DeletedNoPlace.Count > 0) yield return $"Deleted, and where they were isn't known ({res.DeletedNoPlace.Count}): " +
            string.Join(", ", (max == 0 ? res.DeletedNoPlace : res.DeletedNoPlace.Take(max)).Select(d => $"[{d.Key}] by {SafeText.OneLine(d.By)}")) +
            (max != 0 && res.DeletedNoPlace.Count > max ? $", and {res.DeletedNoPlace.Count - max} more (--max 0 lists them all)" : "");
        if (res.PackIns > 0) yield return $"note: {res.PackIns} pack-in{S(res.PackIns)} in range; what a pack-in holds isn't listed{(filter != "" ? " or filtered" : "")}";
        if (res.Rows.Count == 0 && s.Script != null) yield return "note: a script's name isn't looked up, so check its spelling";
        foreach (var u in res.Unread) yield return $"not read: {u}";
        yield return $"RESULT: {res.Rows.Count} reference{S(res.Rows.Count)}{(filter != "" ? $" with {filter}" : "")} within {F(s.Radius)} of {CenterText(res)}" +
                     (res.FilterUnknown.Count > 0 ? $", {res.FilterUnknown.Count} the filter can't tell" : "") +
                     (res.Unread.Count > 0 ? $", {res.Unread.Count} not read" : "");
    }

    /// <summary>The report as JSON; the command adds the tool's name, version and load order.</summary>
    public static JsonObject Json(Result res, int max)
    {
        static JsonArray Arr<T>(IEnumerable<T> l, Func<T, JsonNode> f) => new(l.Select(f).ToArray());
        static JsonArray Vec(P3Float p) => new(p.X, p.Y, p.Z);
        var s = res.Settings;
        if (res.Problem != null)
            return new JsonObject { ["result"] = "cannot run", ["error"] = res.Problem, ["unread"] = Arr(res.Unread, u => u) };
        JsonObject Ref(Row r) => new()
        {
            ["formKey"] = r.Key.ToString(), ["type"] = r.Type, ["editorId"] = r.EditorId, ["base"] = r.Base, ["baseType"] = r.BaseType,
            ["distance"] = Math.Round(r.Distance, 3), ["height"] = Math.Round(r.Height, 3), ["position"] = Vec(r.Position), ["rotation"] = Vec(r.Rotation),
            ["persistent"] = r.Persistent, ["disabledFlag"] = r.DisabledFlag, ["startsDisabled"] = r.StartsDisabled,
            ["enableParent"] = r.Parent, ["enableParentOpposite"] = r.ParentOpposite, ["enableParentDeletedBy"] = r.ParentDeletedBy, ["bounds"] = r.Bounds, ["match"] = r.Match,
            ["cell"] = CellText(res, r.Cell), ["addedBy"] = r.AddedBy, ["winner"] = r.Winner,
        };
        var shown = max == 0 ? res.Rows : res.Rows.Take(max).ToList();
        var unknown = max == 0 ? res.FilterUnknown : res.FilterUnknown.Take(max).ToList();
        return new JsonObject
        {
            ["cell"] = res.CellText,
            ["worldspace"] = res.WorldText,
            ["distanceKind"] = res.Flat ? "flat" : "3d",
            ["center"] = new JsonObject
            {
                ["position"] = Vec(res.Center), ["reference"] = res.CenterRow is { } c ? Ref(c) : null, ["deletedBy"] = res.CenterDeletedBy,
            },
            ["radius"] = s.Radius, ["up"] = s.Up, ["down"] = s.Down, ["keyword"] = s.Keyword, ["script"] = s.Script,
            ["references"] = Arr(shown, r => Ref(r)),
            ["listed"] = shown.Count,
            ["total"] = res.Rows.Count,
            ["filterUnknown"] = Arr(unknown, u => { var o = Ref(u.Row); o["why"] = u.Why; return o; }),
            ["filterUnknownTotal"] = res.FilterUnknown.Count,
            ["outsideHeight"] = res.OutsideHeight,
            ["movedOut"] = Arr(res.MovedOut, m => new JsonObject { ["formKey"] = m.Key.ToString(), ["editorId"] = m.EditorId, ["toCell"] = m.To, ["by"] = m.By }),
            ["deleted"] = Arr(res.Deleted, d => new JsonObject { ["formKey"] = d.Row.Key.ToString(), ["editorId"] = d.Row.EditorId, ["by"] = d.By }),
            ["deletedNoPlace"] = Arr(res.DeletedNoPlace, d => new JsonObject { ["formKey"] = d.Key.ToString(), ["by"] = d.By }),
            ["packIns"] = res.PackIns,
            ["unread"] = Arr(res.Unread, u => u),
            ["result"] = "found",
        };
    }
}
