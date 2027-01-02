// The checks. Read-only: nothing is written anywhere, except the file that --fix-plan names (FixPlan.cs).
//   structure  raw pass over every group, record and field (sizes, group layout, compressed records decode)
//   header     HEDR, Master/Light/Medium flags, masters present and in a valid order, record count, NextFormID
//   ids        each record's FormID: master index inside the lists, own IDs inside the plugin's range, no duplicates
//   read       Mutagen can read every record (and list its links)
//   links      every link points to an existing record of a type the field allows (medium/light aware), not to a
//              deleted record; every override overrides a record that exists, with the same type
//   trees      (0.10.0) overrides of official Story Manager and Planet Content Manager nodes (TreeNodes.cs)
//   perk-tab-count, scene-stops-quest, leveled-list-loop   (0.40.0) a perk effect the game skips (PerkTabs.cs), a scene that
//              stops its quest while the quest has other scenes (Rules.cs), a leveled list that contains itself (ListLoops.cs)
//   line-group, undoes-official, listens-after-end, waits-for-alias, never-completed, scene-no-ending   (0.43.0) a line whose dialogue group is another
//              topic's (LineGroups.cs), an override that puts back what an official plugin changed (UndoesOfficial.cs), a script that keeps
//              an event after its end (EventEnds.cs), a quest that needs an alias which may be empty at the start of a game, and a question
//              about a quest that nothing completes (both QuestStarts.cs), a global that a script sets to a value for which a scene has no
//              ending (SceneEndings.cs)
//   ships      (0.10.0) a listing of each ship's modules by system, class, weapon slots and missing systems (Ships.cs);
//              log plus a count line, and a WARNING for each added ship with a cockpit that lacks a required system
using System.Diagnostics;
using System.Reflection;
using BuildKit;
using SfModCheck.Conflict;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Records.Mapping;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

public sealed record Finding(string Severity, string Check, string Text);

public sealed class Options
{
    public required string Plugin;
    public string DataDir = DataFolder.Default;
    /// <summary>0.33.0: DataDir is the plugin's own folder (no Data folder was found), which is never mirrored.</summary>
    public bool DataIsOwnFolder;
    /// <summary>Searched for masters before the Data folder (by default the plugin's own folder).</summary>
    public List<string> MastersDirs = new();
    /// <summary>Most lines printed per check (the counts in RESULT are always complete).</summary>
    public int MaxPerCheck = 100;
    /// <summary>Let the private build's built-in scene-quirk list fill in when Data lacks an official master (SelfTest
    /// turns it off to act like the public build).</summary>
    public bool UseBuiltInSceneQuirks = true;
    /// <summary>Skip the assets check (0.6.0; package-check passes it: it checks staged scripts itself, and its
    /// masters folder holds plugins only, not their archives).</summary>
    public bool NoAssets;
    /// <summary>0.42.0: judge the plugin as one of the user's own even when its file name is an official plugin's, so that what check passes over
    /// in an official plugin is reported (edit and copy: the new file's name isn't official, and its faults are looked for in the input).</summary>
    public bool OwnNameIsNotOfficial;
    /// <summary>With NoAssets, where the caller (release, triage) finds compiled scripts, so quest-fragment-cast and script-property still run
    /// (0.36.0): the script, or null with the reason. Null = the check is skipped with the assets.</summary>
    public Func<string, (PexFile? Pex, string? Problem)>? Scripts;
    /// <summary>INI files read after Starfield.ini and StarfieldCustom.ini for the archive lists (--ini).</summary>
    public List<string> Inis = new();
    /// <summary>Voice archives of other languages are skipped (--language, default en).</summary>
    public string Language = "en";
    /// <summary>--editorid-prefix (0.31.0): every new record's EditorID must start with it (EditorIdPrefix.cs); null = no check.</summary>
    public string? EditorIdPrefix;
    /// <summary>--editorid-exceptions (0.31.0): records that keep their names; null = none.</summary>
    public EditorIdExceptions? EditorIdExceptions;
    /// <summary>--fix-plan (0.41.0): also write a recipe of the fixes (FixPlan.cs); null = none.</summary>
    public FixPlanArgs? FixPlan;
    /// <summary>False when the caller (release, over several plugins) reports the unused exceptions lines itself.</summary>
    public bool ReportUnusedEditorIdExceptions = true;
}

public sealed class Result
{
    public readonly List<Finding> Findings = new();
    public int Records, Groups, Links, Overrides, Itms, Scripts, Models;
    /// <summary>C1 (code review round 3): the ITM step stopped on a record Mutagen can't read, so Itms counts nothing
    /// (an ERROR says so); the summary and clean's check proof say the ITMs weren't counted.</summary>
    public bool ItmsNotChecked;
    /// <summary>0.38.0: the records Itms counts, for clean's check proof.</summary>
    public readonly List<FormKey> ItmRecords = new();
    /// <summary>0.36.0: the links in fields that may hold any record, so their target's type isn't tested.</summary>
    public int LinksOfAnyType;
    /// <summary>"12 links, 3 with no type to test": the count is printed, so a pass doesn't hide it.</summary>
    public string LinksText => $"{Links} links" + (LinksOfAnyType == 0 ? "" : $", {LinksOfAnyType} with no type to test");
    public TimeSpan Elapsed;
    public bool CannotCheckLinks;
    /// <summary>0.37.0: the links reported as broken, for `edit --fix-lists`.</summary>
    public readonly List<BrokenLink> BrokenLinks = new();
    /// <summary>0.41.0: what --fix-plan wrote, or why it wrote nothing; null without it.</summary>
    public string? FixPlan;
    /// <summary>0.41.0: the types of the masters' records that the plugin deletes, for the fix plan.</summary>
    public readonly HashSet<string> DeletedFromMasters = new();
    /// <summary>0.41.0: the missing files with every record that uses them; only kept for --fix-plan.</summary>
    public List<MissingAsset> MissingAssets = [];
    /// <summary>Official scenes in the plugin the scenes rule skipped because no quirk list covers their master
    /// (the master isn't in the Data folder), and why.</summary>
    public int ScenesNotChecked;
    public string ScenesNotCheckedWhy = "";
    public string Summary = "";
    /// <summary>0.10.0: the ships listing (Ships.cs); empty when the plugin has no ship base form.</summary>
    public List<Ships.Listing> ShipListings = new();
    /// <summary>0.31.0: the --editorid-prefix summary line (null when the option wasn't given or the plugin couldn't be read).</summary>
    public string? EditorIdPrefixSummary;
    /// <summary>0.31.0: the --editorid-exceptions lines that matched a record (as EditorIdExceptions.Lines spells them).</summary>
    public readonly HashSet<string> EditorIdExceptionsUsed = new(StringComparer.Ordinal);
    public int Errors => Findings.Count(f => f.Severity == "ERROR");
    public int Warnings => Findings.Count(f => f.Severity == "WARNING");
    public bool Has(string severity, string check) => Findings.Any(f => f.Severity == severity && f.Check == check);
}

public static class Checker
{
    /// <summary>Records the engine makes at run time (data\engine-forms.txt, see NOTICE): they count
    /// as Starfield.esm records, so links to them are found and type-checked. EditorId is "" when the list has none.</summary>
    internal static readonly Lazy<Dictionary<(string, uint), (string Sig, string EditorId)>> EngineForms = new(() =>
    {
        using var s = typeof(Checker).Assembly.GetManifestResourceStream("engine-forms.txt")!;
        using var rd = new StreamReader(s);
        var d = new Dictionary<(string, uint), (string, string)>();
        while (rd.ReadLine() is { } line)
        {
            if (line.StartsWith('#') || line.Length < 11) continue;
            var parts = line.Split(' ');
            d[("starfield.esm", Convert.ToUInt32(parts[0], 16))] = (parts[1], line.Length > 12 ? line[12..].Trim() : "");
        }
        return d;
    });

    /// <summary>The folders searched for masters before the Data folder: --masters-dir, else the plugin's own folder.</summary>
    public static List<string> MasterDirs(Options o) =>
        o.MastersDirs.Count > 0 ? o.MastersDirs.ToList() : [Path.GetDirectoryName(Path.GetFullPath(o.Plugin))!];

    /// <summary>The folder the Data folder's plugins are read from (0.33.0: the mirror's copy when it is on; the
    /// plugin's own folder, when it stands in for Data, is never mirrored).</summary>
    public static string PluginDir(Options o) => o.DataIsOwnFolder ? o.DataDir : DataFolder.Plugins(o.DataDir);

    public static Result Run(Options o)
    {
        var r = Examine(o);
        if (o.FixPlan == null) return r;
        // what was found is shown whatever becomes of the plan
        try { r.FixPlan = FixPlan.Write(o, r); }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"fix plan: {e}");
            r.FixPlan = $"no plan was written: {SafeText.OneLine(e.Message)}";
        }
        Console.Error.WriteLine($"fix plan: {r.FixPlan}");
        return r;
    }

    static Result Examine(Options o)
    {
        var sw = Stopwatch.StartNew();
        var r = new Result();
        void Add(string sev, string check, string text) => r.Findings.Add(new(sev, check, text));
        // 0.33.0: a plugin given in the Data folder is read from the mirror's copy, and masters come from the copy
        if (!o.DataIsOwnFolder) o.Plugin = DataFolder.PluginPath(o.Plugin, o.DataDir);
        var self = Path.GetFileName(o.Plugin);
        SharedReads.Now?.Use(PluginDir(o), o.DataDir);
        using var game = DataFolder.MastersFor(PluginDir(o), MasterDirs(o), shared: true);

        var h = RawHeader.Read(o.Plugin);
        if (h == null) { Log.Write("plugin header: none (the file doesn't start with TES4)"); Add("ERROR", "structure", "not a plugin: the file does not start with a TES4 header"); return Done(); }
        if (Log.On)
            Log.Write($"plugin header: {h.Style.ToString().ToLower()}{((h.Flags & Flags.Master) != 0 ? " master" : "")}, flags {h.Flags:X8}, " +
                      $"{h.Masters.Count} masters{(h.Masters.Count > 0 ? ": " + string.Join(", ", h.Masters.Select(GameData.Printable)) : "")}");

        // ---- header ----
        if (h.Fields.All(f => f.Type != "HEDR")) Add("ERROR", "header", "no HEDR field");
        else if (h.Fields.First(f => f.Type == "HEDR").Size != 12) Add("ERROR", "header", $"HEDR is {h.Fields.First(f => f.Type == "HEDR").Size} bytes, not 12");
        if ((h.Flags & Flags.Light) != 0 && (h.Flags & Flags.Medium) != 0) Add("ERROR", "header", "both the Light and the Medium flag are set");
        if (self.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) && (h.Flags & Flags.Master) == 0) Add("WARNING", "header", ".esm file without the Master flag");

        // masters: present (with their own masters), no duplicates, each one after its own masters
        var styleOf = new Dictionary<string, Style>(StringComparer.OrdinalIgnoreCase);
        var headers = new Dictionary<string, RawHeader?>(StringComparer.OrdinalIgnoreCase);
        var badNames = new HashSet<string>(StringComparer.Ordinal);
        RawHeader? HeaderOf(string name)
        {
            if (headers.TryGetValue(name, out var hh)) return hh;
            // A master name comes from the file itself. Anything but a plain file name (a network path such as
            // \\server\share\x.esm, a drive or "..") is never looked up: Windows would contact that server (0.4.1).
            if (!GameData.IsPlainPluginName(name))
            {
                if (badNames.Add(name)) Log.Write($"master \"{GameData.Printable(name)}\": not a plain plugin file name, not looked up");
                headers[name] = null;
                return null;
            }
            var p = game.Locate(name);
            hh = p == null ? null : RawHeader.Read(p);
            headers[name] = hh;
            if (!Log.On) { }
            else if (p == null) Log.Write($"master {name}: NOT FOUND (looked in {string.Join(", ", game.ExtraDirs.Append(game.DataDir))})");
            else Log.Write($"master {name}: {Log.Describe(p)}{(hh == null ? ", but it has no TES4 header" : $", {hh.Style.ToString().ToLower()}, {hh.Masters.Count} masters")}");
            if (hh != null) styleOf[name] = hh.Style;
            return hh;
        }
        var missing = new List<string>();
        var seenMissing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var walked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 0.28.1: a master that masters itself or a loop must not recurse forever
        // 0.29.0 (Round 3 leftover): the chain being walked, so a loop gets its own ERROR naming the plugins in it (two
        // plugins that list each other only had Mutagen's "is its own master" read error before)
        var chain = new List<string> { self };
        var loops = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Need(string name, string? by)
        {
            var at = chain.FindIndex(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
            // by == null: one of the plugin's own masters; the plugin naming itself has its own ERROR below
            if (at >= 0 && by != null && !(at == 0 && by.Equals(self, StringComparison.OrdinalIgnoreCase)))
            {
                var members = chain.Skip(at).ToList();
                if (loops.Add(string.Join("|", members.Order(StringComparer.OrdinalIgnoreCase))))
                {
                    string N(string x) => SafeText.OneLine(GameData.Printable(x));
                    Add("ERROR", "header", members.Count switch
                    {
                        1 => $"master {N(name)} lists itself as a master, so the game can't load it",
                        2 => $"{N(members[0])} and {N(members[1])} list each other as masters (a master loop), so the game can't load them",
                        _ => $"the masters form a loop: {string.Join(" needs ", members.Append(name).Select(N))}, so the game can't load them",
                    });
                }
                return;
            }
            if (!walked.Add(name)) return;
            var mh = HeaderOf(name);
            if (mh == null)
            {
                if (badNames.Contains(name))
                {
                    if (seenMissing.Add(name)) missing.Add($"{(by == null ? "the plugin" : by)} lists a master \"{GameData.Printable(name)}\" that is not a plain plugin " +
                        "file name (Name.esm, .esp or .esl with no folder, drive or network path); the file is damaged or unsafe, so it was not looked up");
                    return;
                }
                if (seenMissing.Add(name)) missing.Add(by == null ? $"master {name} is not installed (looked in {string.Join(", ", game.ExtraDirs.Append(game.DataDir))})" : $"{by} needs {name}, which is not installed");
                return;
            }
            chain.Add(name);
            foreach (var m in mh.Masters) Need(m, name);
            chain.RemoveAt(chain.Count - 1);
        }
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in h.Masters)
        {
            if (!listed.Add(m)) Add("ERROR", "header", $"master {m} is listed twice");
            if (m.Equals(self, StringComparison.OrdinalIgnoreCase)) Add("ERROR", "header", "the plugin lists itself as a master");
            Need(m, null);
        }
        foreach (var m in missing) Add("ERROR", "header", m);
        for (int i = 0; i < h.Masters.Count; i++)
            foreach (var mm in HeaderOf(h.Masters[i])?.Masters ?? [])
            {
                var j = h.Masters.FindIndex(x => x.Equals(mm, StringComparison.OrdinalIgnoreCase));
                // WARNING, not ERROR: the game loads by plugins.txt, and working mods do this (2026-11-07 calibration).
                if (j > i) Add("WARNING", "header", $"master {h.Masters[i]} comes before its own master {mm}");
            }

        // ---- structure (raw) ----
        var ids = new IdMap(self, h.Style, h.Masters.Select(m => (m, styleOf.GetValueOrDefault(m, Style.Full))));
        var recs = new List<RawRecord>();
        var rf = new Rules.RawFindings();
        var rff = new RequiredFields.Findings();
        var owners = new Dictionary<(string, uint), List<ItemOwner>>();   // of each record's items
        (string, uint) AsRead(uint number)
        {
            var (file, local, _, _) = ids.DecodeAsRead(number);
            return (file.ToLowerInvariant(), IdMap.Mask(local, file == self ? h.Style : styleOf.GetValueOrDefault(file, Style.Full)));
        }
        using (var f = new RawFile(o.Plugin))
        {
            var w = new RawWalker(f, deep: true, (sev, off, text) => Add(sev, "structure", $"at 0x{off:X}: {text}"))
            {
                SameId = (a, b) => a == b || ids.Decode(a) is var x && ids.Decode(b) is var y && x.File == y.File && x.File != null && x.Local == y.Local,
                OnRecord = recs.Add,
                OnFields = (rec, fields) =>
                {
                    Rules.OnRawFields(rec, fields, ids, rf);
                    RequiredFields.Check(rec, fields, () => Rules.RawName(rec, fields, ids), rff);
                    foreach (var (type, data) in fields)
                        if (type == "COED" && data.Length >= 8)
                        {
                            if (!owners.TryGetValue(AsRead(rec.FormId), out var list)) owners[AsRead(rec.FormId)] = list = [];
                            list.Add(new(AsRead(LinkPlaces.U32(data, 0)), AsRead(LinkPlaces.U32(data, 4)), data));
                        }
                },
            };
            w.Walk();
            r.Records = w.Records;
            r.Groups = w.Groups;
        }
        Log.Write($"stage raw read: {r.Records} records, {r.Groups} groups ({sw.Elapsed.TotalSeconds:F1} s so far)");
        foreach (var t in rf.Emotion0) Add("WARNING", "dialogue", t);
        foreach (var t in rf.NaviUnreadable) Add("WARNING", "navi", t);
        // fields (0.10.0): records that lack a field every official record of their type has. A listing in the log, not
        // a finding: many working mods lack fields the Creation Kit always writes (relay step 8, 2026-11-21: NOTES
        // "Required fields"), so whether any of it becomes a WARNING waits on the user.
        Log.Write($"fields: {rff.Checked} records of the {RequiredFields.TypeCount} record types with always-present fields checked " +
                  $"({RequiredFields.FieldCount} fields, data\\required-fields-seen.txt); {rff.Missing.Values.Sum(v => v.Count)} missing");
        foreach (var t in RequiredFields.Texts(rff)) Log.Write("fields: " + t);

        // (HEDR's record count is not checked: official masters store records + 1, Mutagen and the Creation Kit
        // count groups too, in different ways, and the game doesn't rely on it.)

        // ---- ids (raw) ----
        var (first, last) = Plugin.IdRange(h.Style switch { Style.Light => PluginStyle.Light, Style.Medium => PluginStyle.Medium, _ => PluginStyle.Full });
        uint maxOwn = 0;
        bool anyOwn = false;
        var seen = new Dictionary<(string, uint), RawRecord>();
        var deleted = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        var pastEnd = new List<string>();
        foreach (var rec in recs)
        {
            // 0.29.0 (PMTW6 row 19): an index past the end of its master list is read as the plugin itself, as
            // Mutagen reads it (one WARNING below says the game's handling is not proven); it used to be an ERROR per record
            var (file, local, written, past) = ids.DecodeAsRead(rec.FormId);
            var what = $"{rec.Sig} {rec.FormId:X8}";
            if (past) pastEnd.Add(what);
            // 0.3.0 (idea from SFSearch's Check): deleted records, summed up per record type below.
            if ((rec.Flags & Flags.Deleted) != 0)
            {
                if (!deleted.TryGetValue(rec.Sig, out var dl)) deleted[rec.Sig] = dl = new();
                dl.Add($"{local:X6}:{file}");
                if (file != self) r.DeletedFromMasters.Add(rec.Sig);
            }
            if (!seen.TryAdd((file.ToLowerInvariant(), local), rec)) Add("ERROR", "ids", $"{what}: the same record as {seen[(file.ToLowerInvariant(), local)].Sig} {seen[(file.ToLowerInvariant(), local)].FormId:X8} (duplicate FormID)");
            if (file != self) continue;
            anyOwn = true;
            maxOwn = Math.Max(maxOwn, local);
            if (written != Style.Full && written != h.Style) Add("WARNING", "ids", $"{what}: own record written {written.ToString().ToLower()}-style in a {h.Style.ToString().ToLower()} plugin");
            // (Own IDs below 0x800 are not flagged: Creation Kit light plugins use them and work in game.)
            if (local > last) Add("ERROR", "ids", $"{what}: own FormID {local:X6} is outside the {h.Style.ToString().ToLower()} range 000-{last:X}");
        }
        if (pastEnd.Count > 0)
        {
            Add("WARNING", "ids", IdMap.PastEndText(pastEnd.Count, pastEnd));
            Log.Write($"ids: {pastEnd.Count} record(s) past the master list: {string.Join(", ", pastEnd)}");
        }
        // Deleted records: one WARNING per record type. Calibration 2026-11-08: Bethesda's own masters delete records
        // routinely (SFBGS050 5,721 placed references, sfta01 169 navmeshes, SFBGS003 129 navmeshes), so it isn't an
        // error by itself; the risk is another mod still using the deleted record (the game can crash on a deleted
        // placed reference or navmesh). Undeleting and disabling is the safe way for placed references.
        foreach (var (sig, list) in deleted)
            Add("WARNING", "records", $"{list.Count} deleted {sig} record(s), e.g. {string.Join(", ", list.Take(3))}"
                + (sig is "REFR" or "ACHR" ? "; a mod that still uses one can crash the game (prefer Undelete and Disable)"
                   : sig == "NAVM" ? "; the Creation Kit does this when it replaces navmeshes; make sure no other mod uses them" : ""));

        // NextFormID: the Creation Kit often leaves the placeholder 800 (or 0), so only other values are compared.
        var next = (h.NextObjectId ?? 0) & 0xFFFFFF;
        if (anyOwn && next is not (0 or 0x800) && next <= maxOwn)
            Add("WARNING", "header", $"HEDR next FormID {next:X6} is not above the highest own FormID {maxOwn:X6}");

        // ---- read + links (Mutagen) ----
        if (missing.Count > 0) { Log.Write($"stopped before the Mutagen stages: {missing.Count} master(s) missing; install them, or point --data / --masters-dir at them"); r.CannotCheckLinks = true; return Done(); }
        try { foreach (var m in h.Masters) game.Open(m); }
        catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"Mutagen can't open the masters: {e}"); Add("ERROR", "read", $"Mutagen can't open the masters: {e.GetType().Name}: {e.Message}"); r.CannotCheckLinks = true; return Done(); }
        Log.Write($"stage masters opened with Mutagen: load order {string.Join(", ", game.LoadOrder.Select(m => m.ModKey.FileName.String))} ({sw.Elapsed.TotalSeconds:F1} s so far)");
        // NAVI NVMI navmesh IDs (read raw above), decoded with the plugin's own master lists
        var navKeys = new List<(string Rec, string What, uint Fid, (string, uint)? Key)>();
        foreach (var (rec, what, fid) in rf.NavLinks)
        {
            var (file, local, _) = ids.Decode(fid);
            var st = file == null ? Style.Full : file.Equals(self, StringComparison.OrdinalIgnoreCase) ? h.Style : styleOf.GetValueOrDefault(file, Style.Full);
            navKeys.Add((rec, what, fid, file == null ? null : (file.ToLowerInvariant(), IdMap.Mask(local, st))));
        }
        LinkPass(o, game, self, styleOf, headers, r, Add, navKeys, owners, sw);
        return Done();

        Result Done()
        {
            r.Elapsed = sw.Elapsed;
            Log.Write($"stage done: {sw.Elapsed.TotalSeconds:F1} s");
            r.Summary = $"{h?.Style.ToString().ToLower() ?? "?"}{((h?.Flags ?? 0) & Flags.Master) switch { 0 => "", _ => " master" }}, {h?.Masters.Count ?? 0} masters, {r.Records} records, {r.Overrides} overrides ({(r.ItmsNotChecked ? "ITMs not checked" : $"{r.Itms} ITM")}), {r.LinksText}";
            return r;
        }
    }

    sealed class Target
    {
        public string Sig = "", DefinedIn = "";
        public bool Deleted;
    }

    // Mutagen reads a snap link's "linked reference" as a link, but the field holds a small number (0.36.1): the official
    // masters go up to 11 there, and 20 read as a link to the player.
    const string SnapNumber = "SnapLink.LinkedReference";

    /// <summary>Whether what Mutagen reads as a snap link's linked reference is such a number; find --refs asks too.</summary>
    internal static bool IsSnapNumber(FormKey linked) => linked.ID < 0x800;

    // and a placed object's number of water rows (XWCN) as a link to a static
    const string WaterCount = "REFR.XWCN";

    static bool OnlyNumber(IMajorRecordGetter from, IFormLinkGetter l) =>
        IsSnapNumber(l.FormKey) && (l.Type == typeof(IPlacedObjectGetter) || l.Type == typeof(IStaticGetter) && from is IPlacedObjectGetter)
        && LinkFields.Of(from, l.Type, l.FormKey) is { Count: > 0 } fields && fields.All(f => f is SnapNumber or WaterCount);

    /// <summary>The owner of an item (COED): the owner and the second number as the records Mutagen takes them for, and the stored bytes.</summary>
    sealed record ItemOwner((string, uint) Owner, (string, uint) Second, byte[] Data);

    static void LinkPass(Options o, MasterSet game, string self, Dictionary<string, Style> styleOf, Dictionary<string, RawHeader?> headers, Result r, Action<string, string, string> add,
        List<(string Rec, string What, uint Fid, (string, uint)? Key)> navKeys, Dictionary<(string, uint), List<ItemOwner>> owners, Stopwatch sw)
    {
        bool IsOfficial(string file) => Checker.IsOfficial(file) && !(o.OwnNameIsNotOfficial && file.Equals(self, StringComparison.OrdinalIgnoreCase));
        IModGetter mod;
        // 0.29.0 (PMTW6 step 2): a layout Mutagen can't read (ReadRepair) is read from a repaired copy, with a WARNING,
        // so one such record no longer ends the check as CANNOT CHECK
        try
        {
            mod = ReadRepair.Open(o.Plugin, game.ReadParams(), out var readWarnings);
            foreach (var w in readWarnings) add("WARNING", "read", w);
            foreach (var m in ReadRepair.UnknownIn(mod)?.Marks() ?? []) add("NOTE", "read", m);
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"Mutagen can't open the plugin: {e}"); add("ERROR", "read", $"Mutagen can't open the plugin: {e.GetType().Name}: {e.Message}"); r.CannotCheckLinks = true; return; }
        void Stage(string what) => Log.Write($"stage {what} ({sw.Elapsed.TotalSeconds:F1} s so far)");
        using var _ = mod as IDisposable;
        var selfKey = mod.ModKey;
        static (string, uint) K(FormKey fk) => (fk.ModKey.FileName.String.ToLowerInvariant(), fk.ID);

        // 1. every record and its links, as Mutagen reads them
        var links = new List<(IMajorRecordGetter From, IFormLinkGetter Link)>();
        var overrides = new List<IMajorRecordGetter>();
        var targets = new HashSet<(string, uint)>();
        // A container record (quest, cell, worldspace...) also lists its child records' links, and the children are
        // enumerated on their own too. Report each link once, on the innermost record: subtract the children's links
        // from the container's (multiset, keyed by target and type). (2026-11-07: a test mod's links were counted twice, 460 = 2 x 230.)
        var perRecord = new List<(IMajorRecordGetter Rec, List<IFormLinkGetter> Links)>();
        var byKey = new Dictionary<FormKey, List<IFormLinkGetter>>();
        try
        {
            foreach (var rec in mod.EnumerateMajorRecords())
            {
                if (rec.FormKey.ModKey != selfKey) { overrides.Add(rec); targets.Add(K(rec.FormKey)); }
                try
                {
                    var ls = rec.EnumerateFormLinks().ToList();   // the empty ones go after the ranks
                    perRecord.Add((rec, ls));
                    byKey.TryAdd(rec.FormKey, ls);
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { add("ERROR", "read", $"{Name(rec)}: Mutagen can't read this record ({e.GetType().Name}: {e.Message})"); }
            }
            // 0.38.1: when another plugin has the faction that owns an item, Mutagen gives the faction and its rank as two links of any type. The rank isn't one, and neither is a number behind no owner.
            var stored = new Lazy<LinkPlaces.Source>(() => new(self, o.Plugin,
                SeparatedMasterPackage.Factory(GameRelease.Starfield, new ModPath(o.Plugin), game.ReadParams().MasterFlagsLookup), m => game.Locate(m)!));
            foreach (var (rec, ls) in perRecord)
                if (owners.TryGetValue(K(rec.FormKey), out var items))
                    for (int i = ls.Count - 1; i > 0; i--)
                        if (!ls[i].IsNull && ls[i].Type == typeof(IStarfieldMajorRecordGetter) && ls[i - 1].Type == ls[i].Type
                            && items.Any(x => (ls[i - 1].IsNull ? LinkPlaces.U32(x.Data, 0) == 0 : x.Owner == K(ls[i - 1].FormKey))
                                && x.Second == K(ls[i].FormKey) && stored.Value.OwnersSecondIsLink(x.Data) == false)) ls.RemoveAt(i);
            foreach (var (_, ls) in perRecord) ls.RemoveAll(l => l.IsNull);
            foreach (var (rec, ls) in perRecord)
            {
                var own = ls;
                if (rec is IMajorRecordGetterEnumerable container)
                {
                    // Only direct children: EnumerateMajorRecords is recursive, and a child's list already holds its
                    // own children's links (a quest's DIAL holds its INFOs'), so subtracting grandchildren too took
                    // the container's own links away (fixed 0.4.1).
                    var all = container.EnumerateMajorRecords().Where(c => c.FormKey != rec.FormKey).ToList();
                    var deeper = new HashSet<FormKey>();
                    foreach (var c in all)
                        if (c is IMajorRecordGetterEnumerable ce)
                            foreach (var g in ce.EnumerateMajorRecords()) if (g.FormKey != c.FormKey) deeper.Add(g.FormKey);
                    var inner = new Dictionary<(FormKey, Type), int>();
                    foreach (var child in all)
                        if (!deeper.Contains(child.FormKey) && byKey.TryGetValue(child.FormKey, out var cl))
                            foreach (var l in cl) inner[(l.FormKey, l.Type)] = inner.GetValueOrDefault((l.FormKey, l.Type)) + 1;
                    if (inner.Count > 0)
                    {
                        own = new List<IFormLinkGetter>();
                        foreach (var l in ls)
                        {
                            var k = (l.FormKey, l.Type);
                            if (inner.TryGetValue(k, out var n) && n > 0) inner[k] = n - 1;
                            else own.Add(l);
                        }
                    }
                }
                foreach (var l in own) { links.Add((rec, l)); targets.Add(K(l.FormKey)); }
                foreach (var l in ScriptStructLinks.Of(rec)) targets.Add(K(l.FormKey));   // 0.37.0: for the script-property check, which names them itself
            }
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { add("ERROR", "read", $"Mutagen stopped reading the plugin: {e.GetType().Name}: {e.Message}"); }
        // 0.38.1: the links that Mutagen gives as a number (HiddenMembers), a gameplay option in a condition for one
        var hidden = new List<(IMajorRecordGetter From, HiddenMembers.Hidden Link)>();
        var its = RawHeader.Read(o.Plugin)!;
        var selfIds = new IdMap(self, its.Style, its.Masters.Select(m => (m, styleOf.GetValueOrDefault(m, Style.Full))));
        foreach (var (rec, _) in perRecord)
            try { foreach (var l in HiddenMembers.Links(rec, selfIds)) { hidden.Add((rec, l)); targets.Add(K(l.Key)); } }
            catch (Exception e) when (Fatal.Recoverable(e)) { add("WARNING", "read", $"{Name(rec)}: its links that are stored as plain numbers weren't checked ({(e.InnerException ?? e).GetType().Name}: {(e.InnerException ?? e).Message})"); }
        r.Links = links.Count;
        r.Overrides = overrides.Count;
        Stage($"Mutagen read: {perRecord.Count} records, {overrides.Count} overrides, {links.Count} links");
        // 0.36.0: every field once, so a record Mutagen lists but can't read in full is named, not passed over
        if (FullRead.Of(perRecord.Select(p => p.Rec), selfKey.FileName, ReadRepair.LeftOutOf(mod)) is { Count: > 0 } partly) add("WARNING", "read", FullRead.Text(partly));
        Stage("full read");

        // 1b. content rules (0.2.0): conditions with an empty form parameter, scene alias numbers
        var ownQuests = new Dictionary<FormKey, IQuestGetter>();
        foreach (var (rec, _) in perRecord) if (rec is IQuestGetter q && !Rules.IsPartial(q)) ownQuests.TryAdd(q.FormKey, q);   // a partial override holds no aliases
        IQuestGetter? QuestOf(FormKey fk) =>
            ownQuests.TryGetValue(fk, out var q) ? q : Rules.FullQuest(game.LinkCache, fk);
        var ownScenes = new Dictionary<FormKey, ISceneGetter>();
        // A partial-form scene override usually holds no parts, so the parts come from the newest full copy.
        foreach (var (rec, _) in perRecord) if (rec is ISceneGetter sc && !Rules.IsPartial(sc)) ownScenes.TryAdd(sc.FormKey, sc);
        ISceneGetter? SceneOf(FormKey fk) =>
            ownScenes.TryGetValue(fk, out var sc) ? sc : game.LinkCache.ResolveAll<ISceneGetter>(fk).FirstOrDefault(s => !Rules.IsPartial(s));
        // Official scenes (overrides, or an official master checked itself): the ones that break the rule on purpose
        // are skipped. Their list is learned from Data's official masters and cached (LearnedCache); the private
        // build's built-in list only fills in when Data lacks the master. With neither, the scene isn't checked and
        // the RESULT line says so. New scenes never need the list.
        LearnedCache.SceneList? learned = null;
        bool asked = false;
        string learnFailed = "";
        var notChecked = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool SkipOfficialScene(ISceneGetter s)
        {
            var m = s.FormKey.ModKey.FileName.String;
            if (!IsOfficial(m)) return false;
            if (!asked)
            {
                asked = true;
                try { learned = LearnedCache.Scenes(PluginDir(o)); }
                catch (Exception e) when (Fatal.Recoverable(e)) { learnFailed = $"{e.GetType().Name}: {e.Message}"; Log.Write($"scene-quirks: couldn't learn the official scene list: {e}"); }
                if (learned == null && learnFailed == "") Log.Write($"scene-quirks: no official masters in {o.DataDir}, so no learned list" +
                    (o.UseBuiltInSceneQuirks && Rules.HaveBuiltInSceneQuirks ? " (the built-in list fills in)" : "; official scenes are not checked"));
            }
            if (learned != null && learned.Masters.Contains(m)) return learned.Quirks.Contains(s.FormKey.ToString());
            if (o.UseBuiltInSceneQuirks && Rules.HaveBuiltInSceneQuirks) return Rules.IsBuiltInSceneQuirk(s.FormKey);
            notChecked[m] = notChecked.GetValueOrDefault(m) + 1;
            return true;
        }
        // 0.10.0: the quest whose aliases a record's conditions name: a quest's own, a dialogue response's topic quest
        // (the response sits under its topic in the same plugin), a package's owner quest. An official plugin checked
        // itself isn't checked for this (its alias uses are the reference the rule compares with).
        var topicQuest = new Dictionary<FormKey, FormKey>();
        foreach (var (rec, _) in perRecord)
            if (rec is IDialogTopicGetter t && !t.Quest.IsNull)
                foreach (var resp in t.Responses) topicQuest.TryAdd(resp.FormKey, t.Quest.FormKey);
        bool selfOfficial = IsOfficial(selfKey.FileName.String);
        IQuestGetter? AliasQuestOf(IMajorRecordGetter rec) => selfOfficial ? null : rec switch
        {
            IQuestGetter q => QuestOf(q.FormKey),
            IDialogResponsesGetter i => topicQuest.TryGetValue(i.FormKey, out var tq) ? QuestOf(tq) : null,
            IPackageGetter p => p.OwnerQuest.IsNull ? null : QuestOf(p.OwnerQuest.FormKey),
            _ => null,
        };
        foreach (var (rec, _) in perRecord)
        {
            try
            {
                Rules.CheckConditions(rec, Name(rec), add);
                if (rec is IQuestGetter or IDialogResponsesGetter or IPackageGetter)
                    Rules.CheckConditionAliases(rec, Name(rec), AliasQuestOf(rec), () => Rules.OfficialAliasUses(game.LinkCache, rec, IsOfficial), add);
                if (rec is ISceneGetter s && !SkipOfficialScene(s)) Rules.CheckScene(s, Name(rec), QuestOf, add);
                // 0.24.0: a line that starts a scene at a part the scene doesn't have; official lines are skipped
                if (rec is IDialogResponsesGetter info && !IsOfficial(rec.FormKey.ModKey.FileName.String)) Rules.CheckScenePhase(info, Name(rec), SceneOf, add);
            }
            // (the name is built without the EditorID here: on a damaged record reading it is what throws)
            catch (Exception e) when (Fatal.Recoverable(e)) { add("ERROR", "read", $"[{SigOf(rec) ?? rec.GetType().Name}:{rec.FormKey}]: Mutagen can't read this record's conditions, scene data or EditorID ({e.GetType().Name}: {e.Message})"); }
        }
        // 0.40.0: a perk effect the game skips, a scene that stops its quest too early, a leveled list that contains itself. For an
        // official plugin they go to the log only.
        void Content(string rule, Action<Action<string, string, string>> check)
        {
            try { check((sev, c, text) => { if (selfOfficial) Log.Write($"{c}: {text} (official plugin: log only)"); else add(sev, c, text); }); }
            catch (Exception e) when (Fatal.Recoverable(e)) { add("WARNING", "read", $"the {rule} check stopped ({e.GetType().Name}: {SafeText.OneLine(e.Message)}), so it is not done or only partly done"); Log.Write($"{rule}: stopped ({e})"); }
        }
        var content = perRecord.Select(p => p.Rec).ToList();
        Content("perk-tab-count", say => PerkTabs.Check(content, game.LoadOrder.Where(m => IsOfficial(m.ModKey.FileName.String)), Name, say));
        Content("scene-stops-quest", say =>
        {
            foreach (var q in content.OfType<IQuestGetter>().Where(q => !q.IsDeleted))
                Rules.CheckSceneStops(q, game.LinkCache.ResolveAll<IQuestGetter>(q.FormKey).Reverse(), Name, say);
        });
        Content("leveled-list-loop", say => ListLoops.Check(content, game.LinkCache, Name, say));
        // 0.43.0: the masters' copies of a record, because what they have already isn't the plugin's
        IEnumerable<IMajorRecordGetter> MastersCopies(IMajorRecordGetter rec) => rec.FormKey.ModKey == selfKey ? [] : game.LinkCache.ResolveAll(rec.FormKey, rec.Registration.GetterType);
        // 0.43.0: a quest that starts with the game and needs what may not be there yet (QuestStarts.cs)
        Content("waits-for-alias", say => QuestStarts.Aliases(ownQuests.Values, QuestOf, MastersCopies, fk => Rules.FullQuest(game.LinkCache, fk), Name, say));
        if (notChecked.Count > 0)
        {
            r.ScenesNotChecked = notChecked.Values.Sum();
            var names = string.Join(", ", notChecked.Keys.Take(3)) + (notChecked.Count > 3 ? $" and {notChecked.Count - 3} more" : "");
            r.ScenesNotCheckedWhy = learnFailed != "" ? $"the official scene list couldn't be learned: {learnFailed}"
                : $"{names} not in the Data folder";
        }
        Stage("conditions, dialogue and scenes");
        // 1c. EditorIDs (0.3.0): repeated in the plugin, or reusing a master's (masters at any depth)
        try
        {
            var ownNames = new List<(string, string)>();
            foreach (var (rec, _) in perRecord)
                if (rec.FormKey.ModKey == selfKey && rec.EditorID is { Length: > 0 } ed) ownNames.Add((ed, Name(rec)));
            var masterPaths = game.LoadOrder.Select(m => game.Locate(m.ModKey.FileName)).Where(p => p != null).Cast<string>().ToList();
            EditorIds.Check(ownNames, masterPaths, add);
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"editorids: {e}"); add("WARNING", "editorids", $"EditorIDs not checked: {e.GetType().Name}: {e.Message}"); }
        Stage("editorids");
        // 1d. --editorid-prefix (0.31.0): every record the plugin adds (not overrides) starts with the prefix
        if (o.EditorIdPrefix is { } prefix)
        {
            try
            {
                var seen = new HashSet<FormKey>();
                var own = new List<(string?, string)>();
                foreach (var (rec, _) in perRecord)
                    if (rec.FormKey.ModKey == selfKey && seen.Add(rec.FormKey)) own.Add((rec.EditorID, Name(rec)));
                var counts = EditorIdPrefix.Run(own, prefix, o.EditorIdExceptions, add, r.EditorIdExceptionsUsed, o.ReportUnusedEditorIdExceptions);
                r.EditorIdPrefixSummary = EditorIdPrefix.Summary(counts, prefix, o.EditorIdExceptions);
                Log.Write(r.EditorIdPrefixSummary);
            }
            // asked for, so not checked is an ERROR, never a quiet pass
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"editorid-prefix: {e}"); add("ERROR", "editorid-prefix", $"EditorID prefix not checked: {e.GetType().Name}: {e.Message}"); }
            Stage("editorid-prefix");
        }

        foreach (var n in navKeys) if (n.Key is { } nk) targets.Add(nk);
        // 0.36.0: the topics each line a topic lists sits under, and each shared line a line links (CopiedTopics.cs)
        var records = perRecord.Select(p => p.Rec).ToList();
        var linesWanted = CopiedTopics.Listed(records, K);
        foreach (var i in records.OfType<IDialogResponsesGetter>()) if (!i.SharedDialog.IsNull) linesWanted.Add(K(i.SharedDialog.FormKey));
        linesWanted.UnionWith(LineGroups.Named(records).Select(K));   // 0.43.0
        var topicsOfLine = new Dictionary<(string, uint), HashSet<FormKey>>();

        // 2. which of those records exist, raw headers only: masters in load order, then the plugin
        var found = new Dictionary<(string, uint), Target>();
        var heldBy = overrides.Select(ov => K(ov.FormKey)).Distinct().ToDictionary(k => k, _ => new List<string>());   // 0.43.0: the masters that hold each overridden record
        foreach (var (key, (sig, _)) in EngineForms.Value)
            if (targets.Contains(key)) found[key] = new Target { Sig = sig, DefinedIn = "the engine" };
        var files = game.LoadOrder.Select(m => (Name: m.ModKey.FileName.String, Path: game.Locate(m.ModKey.FileName)!)).ToList();
        files.Add((self, o.Plugin));
        foreach (var (name, path) in files)
        {
            var hh = headers.GetValueOrDefault(name) ?? RawHeader.Read(path)!;   // masters were read in the header stage
            styleOf[name] = hh.Style;
            var map = new IdMap(name, hh.Style, hh.Masters.Select(m => (m, styleOf.GetValueOrDefault(m, Style.Full))));
            var lower = hh.Masters.Append(name).Distinct(StringComparer.Ordinal).ToDictionary(x => x, x => x.ToLowerInvariant(), StringComparer.Ordinal);   // once, not for every record
            RecordNumbers.Each(path, (sig, number, deleted, topic) =>
            {
                // 0.29.0: an index past the master list is the file itself, as Mutagen reads the links to it
                var (file, local, _, _) = map.DecodeAsRead(number);
                var key = (lower[file], IdMap.Mask(local, styleOf.GetValueOrDefault(file, Style.Full)));
                if (topic is { } stored && linesWanted.Contains(key))
                {
                    var (topicFile, topicLocal, _, _) = map.DecodeAsRead(stored);
                    if (!topicsOfLine.TryGetValue(key, out var at)) topicsOfLine[key] = at = [];
                    at.Add(new FormKey(ModKey.FromFileName(topicFile), IdMap.Mask(topicLocal, styleOf.GetValueOrDefault(topicFile, Style.Full))));
                }
                if (!targets.Contains(key)) return;
                if (path != o.Plugin && heldBy.TryGetValue(key, out var by) && !by.Contains(name)) by.Add(name);
                if (!found.TryGetValue(key, out var t)) found[key] = t = new Target { Sig = sig, DefinedIn = name };
                t.Deleted = deleted;
            });
        }
        Stage($"link targets looked up: {targets.Count} wanted, {found.Count} found in {files.Count} files and the engine list");

        foreach (var (from, l) in hidden)
            if (!found.ContainsKey(K(l.Key))) add("ERROR", "links", ToNothing(from, l));

        // 3. links
        var notTyped = new Dictionary<string, int>();
        IMajorRecordGetter? at = null;
        var tested = new HashSet<(Type, FormKey)>();   // of the record at hand
        foreach (var (from, l) in links)
        {
            if (OnlyNumber(from, l)) continue;
            var key = K(l.FormKey);
            if (!found.TryGetValue(key, out var t))
            {
                // FFFFFFFF in the file means "none"; low IDs vanilla also "links" to are values, not links.
                if (l.FormKey.ID == 0xFFFFFF || (l.FormKey.ID < 0x800 && SeenInKind(l.Type, "~" + l.FormKey.ID.ToString("X6")))) continue;
                add("ERROR", "links", $"{Name(from)} links to {l.FormKey}, which doesn't exist (expects {TypeName(l.Type)})");
                r.BrokenLinks.Add(new(from.FormKey, l.FormKey));
                continue;
            }
            var allowed = AllowedSigs(l.Type);
            if (allowed == null)
            {
                var kind = l.Type == typeof(IStarfieldMajorRecordGetter) ? "any record" : TypeName(l.Type);
                r.LinksOfAnyType++; notTyped[kind] = notTyped.GetValueOrDefault(kind) + 1;
            }
            else if (!allowed.Contains(t.Sig))
            {
                // Outside Mutagen's list, only what the official masters use in the same field is fine (until 0.35.1: in
                // any field of this kind). The fields of all the record's links to this target are looked at together.
                if (!ReferenceEquals(at, from)) { at = from; tested.Clear(); }
                if (tested.Add((l.Type, l.FormKey)))
                {
                    var fields = LinkFields.Of(from, l.Type, l.FormKey);
                    foreach (var field in fields.Count > 0 ? fields : ["a field that can't be named"])
                    {
                        if (field == SnapNumber && IsSnapNumber(l.FormKey)) continue;
                        if (Judge(l.Type, field, t.Sig) is not { } severity) continue;
                        var used = SeenByField.Value.GetValueOrDefault((l.Type.Name, field));
                        var doubt = severity == "WARNING";
                        add(severity, "links",
                            $"{Name(from)} links to {l.FormKey}, {Conflict.Impact.WithArticle(t.Sig)}, where it expects {TypeName(l.Type)} ({Short(allowed)}"
                            + (used?.IsSubsetOf(allowed) == false ? $" or what the official masters use there: {Short(used)}" : "") + $"; field {LinkFields.Shown(field)})"
                            + (doubt ? $". This may be right: Mutagen's list for this field is incomplete, and the official masters {(used == null ? "never fill it" : $"just never use {Conflict.Impact.WithArticle(t.Sig)} there")}" : ""));
                    }
                }
            }
            if (t.Deleted) add("WARNING", "links", $"{Name(from)} links to {l.FormKey} ({t.Sig}), which is deleted");
        }

        Stage($"link types: {links.Count} links, {r.LinksOfAnyType} not tested because the field may hold any record"
            + (notTyped.Count == 0 ? "" : $" ({string.Join(", ", notTyped.OrderBy(n => n.Key).Select(n => $"{n.Key} {n.Value}"))})"));

        // 3a. copied topics (0.36.0)
        IReadOnlyCollection<FormKey> TopicsOf(FormKey line) => topicsOfLine.TryGetValue(K(line), out var at) ? at : [];
        CopiedTopics.Check(selfKey, records, TopicsOf, Name, add);
        // (0.43.0) lines whose dialogue group is another topic's (LineGroups.cs)
        Content("line-group", say => LineGroups.Check(records, TopicsOf, Name, say));

        // 3b. NAVI NVMI traversal From/To navmeshes (raw: Mutagen 0.54.4 keeps traversals in NavigationMapInfo.Unknown;
        // the edge links and preferred edge links it does read, as MergedTo / PreferredMerges, so step 3 checks those)
        foreach (var (rec, what, fid, key) in navKeys)
        {
            if (key is not { } k) { add("ERROR", "navi", $"{rec}: {what} {fid:X8} has a master index past the master list"); continue; }
            if (!found.TryGetValue(k, out var t)) add("ERROR", "navi", $"{rec}: {what} {k.Item2:X6}:{k.Item1} doesn't exist (stored {fid:X8})");
            // like the link check: any type the official masters use for navmesh links is fine (NAVM, REFR of pack-ins and
            // ships, and a few odd vanilla values: ARMA, CELL, DIAL, INFO, NPC_, RFGP; data\link-types-seen.txt)
            else if (t.Sig != "NAVM" && !SeenInKind(typeof(INavigationMeshGetter), t.Sig)) add("ERROR", "navi", $"{rec}: {what} {k.Item2:X6}:{k.Item1} is {Conflict.Impact.WithArticle(t.Sig)} in {t.DefinedIn}, not a navmesh");
            else if (t.Deleted) add("WARNING", "navi", $"{rec}: {what} {k.Item2:X6}:{k.Item1} is a deleted navmesh");
        }

        // 4. overrides
        foreach (var ov in overrides)
        {
            var sig = SigOf(ov);
            if (!found.TryGetValue(K(ov.FormKey), out var t) || t.DefinedIn.Equals(self, StringComparison.OrdinalIgnoreCase))
                add("WARNING", "links", $"{Name(ov)} overrides {ov.FormKey}, which isn't in {ov.FormKey.ModKey} (injected record)");
            // Armor and armor addon records may replace each other in the game (Starfield 1.16.244, read in a
            // disassembler), so that swap is a WARNING, as conflict leaves it out (0.5.3); any other type change is dropped
            // by the game, an ERROR.
            else if (sig != null && t.Sig != sig)
            {
                var armor = Conflict.TypeChanges.ArmorPair(t.Sig, sig);
                add(armor ? "WARNING" : "ERROR", "links",
                    $"{Name(ov)} overrides {ov.FormKey}, which is {Conflict.Impact.WithArticle(t.Sig)} in {t.DefinedIn}"
                    + (armor ? " (the game lets armor and armor addon records replace each other, but this is usually a wrong FormID)" : ""));
            }
        }

        // 4b. trees (0.10.0): overrides of official Story Manager and Planet Content Manager nodes. Official plugins edit
        // each other's nodes by design (the DLCs extend Starfield.esm's trees), so they are counted in the log only.
        int treeOverrides = 0;
        foreach (var ov in overrides)
        {
            if (TreeNodes.FromSig(SigOf(ov)) is not { } kind || !IsOfficial(ov.FormKey.ModKey.FileName.String)) continue;
            treeOverrides++;
            Log.Write($"trees: {Name(ov)} overrides an official {kind.Tree} {kind.Node} from {ov.FormKey.ModKey.FileName}");
            if (!IsOfficial(self)) add("WARNING", "trees", TreeNodes.CheckText(Name(ov), kind, ov.FormKey.ModKey.FileName.String));
        }
        Stage($"trees: {treeOverrides} override(s) of official Story Manager or Planet Content Manager nodes{(IsOfficial(self) && treeOverrides > 0 ? " (official plugin: log only)" : "")}");

        // 4c. ships (0.10.0): a listing of every ship base form the plugin adds or overrides (Ships.cs), and a WARNING
        // for each added ship with a cockpit that lacks a required system (not for official plugins).
        if (mod is IStarfieldModGetter sfMod)
        {
            try { r.ShipListings = Ships.List(sfMod, game.LinkCache); }
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"ships: listing stopped: {e}"); add("WARNING", "read", $"ships not listed: {e.GetType().Name}: {e.Message}"); }
            foreach (var s in r.ShipListings)
            {
                Log.Write(Ships.Line(s));
                if (!s.Warns) continue;
                if (IsOfficial(self)) Log.Write($"ships: {s.Ship} would warn, but this is an official plugin (log only)");
                else add("WARNING", "ships", Ships.CheckText(s));
            }
        }
        Stage($"ships: {r.ShipListings.Count} ship base form(s) listed, {r.ShipListings.Count(s => s.Missing.Count > 0)} missing a required system, {r.ShipListings.Count(s => s.Warns)} added with a cockpit (warned unless official), {r.ShipListings.Count(s => s.OnePiece != null)} one-piece hull(s)");

        // 5. itm (0.4.0, from an earlier stand-alone itm-check): overrides identical to the master version they override
        var itmSw = Stopwatch.StartNew();
        bool itmTiming = Environment.GetEnvironmentVariable("SFMODCHECK_TIMING") == "1";
        if (itmTiming) { var pr = Process.GetCurrentProcess(); Console.Error.WriteLine($"itm: before, working set {pr.WorkingSet64 / 1e9:F2} GB, peak {pr.PeakWorkingSet64 / 1e9:F2} GB, managed {GC.GetTotalMemory(false) / 1e9:F2} GB"); }
        // B11: the ITM step reads the cells' children again, so a record there that Mutagen can't read (an empty BFCB
        // component in a ref) stopped the whole check here, though the read above had already reported it
        List<IMajorRecordGetter> itms; int notCompared;
        try { (itms, notCompared) = Overrides.FindItms(mod, overrides, game.LinkCache,
            () => ItmFields.Sources(game, (pathOf, styles) => ItmFields.Source(self, pathOf, styles, o.Plugin))); }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Log.Write($"itm: stopped: {e}");
            add("ERROR", "read", $"ITMs not checked: Mutagen stopped reading the plugin: {e.GetType().Name}: {e.Message}");
            (itms, notCompared) = ([], 0);
            r.ItmsNotChecked = true;
        }
        if (itmTiming) { var pr = Process.GetCurrentProcess(); Console.Error.WriteLine($"itm: after, working set {pr.WorkingSet64 / 1e9:F2} GB, peak {pr.PeakWorkingSet64 / 1e9:F2} GB, managed {GC.GetTotalMemory(false) / 1e9:F2} GB"); }
        r.Itms = itms.Count;
        r.ItmRecords.AddRange(itms.Select(i => i.FormKey));
        // Official plugins: the count only (user, 2026-11-09). Bethesda's DLC and Creations masters carry hundreds of
        // real ITMs (1,961 over 18 masters) that nobody can act on.
        if (!IsOfficial(self))
            foreach (var ov in itms) add("WARNING", "itm", $"{Name(ov)} is identical to the master version it overrides (ITM)");
        if (notCompared > 0) add("WARNING", "itm", $"{notCompared} override(s) couldn't be compared with their master version");
        Stage($"itm: {itms.Count} of {overrides.Count} overrides identical to master{(IsOfficial(self) ? " (official plugin: count only)" : "")}");
        if (Environment.GetEnvironmentVariable("SFMODCHECK_TIMING") == "1") Console.Error.WriteLine($"itm: {overrides.Count} overrides, {itms.Count} ITM, {itmSw.Elapsed.TotalSeconds:F2} s");

        // 7b2. (0.38.0) script property values the game doesn't use, because the quest is a partial copy (PartialQuest.cs).
        // For an official plugin they go to the log only, as the script properties' findings do.
        var notApplied = new HashSet<string>(StringComparer.Ordinal);   // the stage rules below meet the same failure
        void NotApplied(string text) { if (notApplied.Add(text)) add("WARNING", "partial-quest-property", text); }
        // the masters' copies of a partial quest; none, and a WARNING, when a master's quests can't be listed
        List<(string Plugin, IQuestGetter Quest)> Earlier(IQuestGetter q)
        {
            if (!Rules.IsPartial(q)) return [];
            try
            {
                return game.LinkCache.ResolveAllSimpleContexts<IQuestGetter>(q.FormKey)
                    .Where(c => c.ModKey != selfKey).Reverse().Select(c => (c.ModKey.FileName.String, c.Record)).ToList();
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { NotApplied(PartialQuest.NotApplied(q, [self], e)); return []; }
        }
        foreach (var q in records.OfType<IQuestGetter>().Where(q => Rules.IsPartial(q) && !q.IsDeleted && q.FormKey.ModKey != selfKey))
        {
            var theirs = Earlier(q);
            if (PartialQuest.Of([.. theirs.Select(c => (c.Plugin, (IMajorRecordGetter)c.Quest)), (self, q)], NotApplied)?.Unused(theirs.Count) is not { Count: > 0 } unused) continue;
            var text = $"{Name(q)} is a partial quest and sets {(unused.Count == 1 ? "a script property value that counts" : $"{unused.Count} script property values that count")} as not used by the game: " +
                string.Join("; ", unused.Take(10).Select(u => $"{u.Holds} ({u.Instead})")) + (unused.Count > 10 ? $"; and {unused.Count - 10} more" : "") +
                $". README (Traps, \"Partial forms\") says what was tested in the game. Set {(unused.Count == 1 ? "it" : "them")} from a script, or ship a full copy of the quest";
            if (IsOfficial(self)) Log.Write($"partial quests: {text}"); else add("WARNING", "partial-quest-property", text);
        }
        Stage("partial quests");

        // 7b3. (0.43.0) overrides that put back what an official plugin changed (UndoesOfficial.cs)
        if (mod is IStarfieldModGetter undoing) Content("undoes-official", say => UndoesOfficial.Check(self, undoing, overrides, game.LoadOrder, heldBy, game.LinkCache,
            () => DataFolder.MastersFor(PluginDir(o), MasterDirs(o), shared: true), Name, NotApplied, say));
        Stage("undoes-official");

        // 7c. (0.37.0) the values the records give their scripts' properties (ScriptProperties.cs)
        void CheckScriptProperties(Func<string, (PexFile? Pex, string? Problem)> read)
        {
            try
            {
                var own = new Dictionary<FormKey, IMajorRecordGetter>();
                foreach (var rec in records) own.TryAdd(rec.FormKey, rec);
                IEnumerable<IMajorRecordGetter> Copies(IMajorRecordGetter rec) =>
                    game.LinkCache.ResolveAll(rec.FormKey, rec.Registration.GetterType).Where(c => !ReferenceEquals(c, rec));
                new ScriptProperties(new(selfKey,
                    fk => found.GetValueOrDefault(K(fk))?.Sig, QuestOf, Copies,
                    // a master's placed objects aren't looked up: finding one makes Mutagen index every such record of the game
                    fk => own.GetValueOrDefault(fk) ?? (found.GetValueOrDefault(K(fk))?.Sig is { } sig && sig is not ("REFR" or "ACHR") && GetterOf(sig) is { } type
                        && game.LinkCache.TryResolve(fk, type, out var theirs) ? theirs : null)), read)
                    .Check(records, IsOfficial(self), Name, add);
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                add("WARNING", "script-property", $"the check of the script properties stopped ({e.GetType().Name}: {SafeText.OneLine(e.Message)}), so they were not checked or only partly checked");
                Log.Write($"script properties: stopped ({e})");
            }
            Stage("script properties");
            // 7d. (0.43.0) scripts that keep an event after their end (EventEnds.cs), and questions about a quest that nothing completes (QuestStarts.cs)
            Content("listens-after-end", say =>
            {
                var attached = new Dictionary<string, IMajorRecordGetter>(StringComparer.OrdinalIgnoreCase);
                foreach (var rec in records) foreach (var script in Assets.Scripts(rec)) attached.TryAdd(script, rec);
                EventEnds.Check(attached.Select(a => (a.Key, a.Value)).ToList(), read, Name, say);
            });
            Content("never-completed", say => QuestStarts.Completed(records, MastersCopies,
                fk => records.OfType<IQuestGetter>().Where(q => q.FormKey == fk).Concat(game.LinkCache.ResolveAll<IQuestGetter>(fk)),
                fk => game.LoadOrder.SkipWhile(m => m.ModKey != fk.ModKey).SelectMany(m => m.Quests), topicQuest, read, Name, say));
            Content("scene-no-ending", say => SceneEndings.Check(records, MastersCopies,
                from => game.LoadOrder.Append(mod).OfType<IStarfieldModGetter>().SkipWhile(m => !from.Contains(m.ModKey)).SelectMany(m => m.Quests).SelectMany(SceneEndings.Readable).Where(s => !Rules.IsPartial(s)).GroupBy(s => s.FormKey).Select(g => g.Last()),
                fk => records.OfType<IGlobalGetter>().LastOrDefault(g => g.FormKey == fk) ?? (game.LinkCache.TryResolve<IGlobalGetter>(fk, out var g) ? g : null), read, Name, say));
            Stage("events, completed quests and scene endings");
        }

        // 6. assets (0.6.0): attached scripts and model paths must be a loose file or in an archive that loads (the
        // plugin's and its masters' "<name> - *.ba2", and the INIs' archive lists)
        if (o.NoAssets)
        {
            Log.Write("assets: skipped (--no-assets)");
            Log.Write("quest stages: skipped (--no-assets: the check reads the plugin's scripts)");
            if (o.Scripts is { } readScript) CheckScriptProperties(readScript);
            if (o.Scripts is { } scripts && mod is IStarfieldModGetter castMod)
                try { QuestFragmentCasts.Check(castMod, fk => game.LinkCache.ResolveAll<IQuestGetter>(fk), scripts, Name, add); }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    add("WARNING", "quest-fragment-cast", $"the check of the stage fragments stopped ({e.GetType().Name}: {SafeText.OneLine(e.Message)}), so they were not checked or only partly checked");
                    Log.Write($"quest fragment casts: stopped ({e})");
                }
            return;
        }
        // the plugin's own archives and loose files come from its own folder first, even with --masters-dir (0.16.2:
        // without it, a script in the plugin's own "<plugin> - Main.ba2" was a false ERROR, while release read the same
        // files); the masters' archives keep the masters' search order, --masters-dir then Data (code review round 1:
        // a stale master archive beside the plugin must not win over the --masters-dir build). Build drops repeats.
        // 0.33.0: a folder of the mirror's copy stands for its Data folder here (archives and loose files stay there)
        var assetDirs = MasterDirs(o).Select(DataFolder.ForAssets).Append(o.DataDir).ToList();
        var ownDir = DataFolder.AssetDirOf(o.Plugin);
        var assetPlugins = game.LoadOrder.Select(m => m.ModKey.FileName.String).Append(self).ToList();
        // A folder that can't be listed (or another recoverable error) costs only this step, not the checks above
        // (code review 0.6.0, as conflict mode since 2026-11-18): one WARNING says the assets weren't checked.
        AssetIndex? index = null;
        try
        {
            index = AssetIndex.Build(assetPlugins, assetDirs, AssetIndex.DefaultInis(o.DataDir, o.Inis), o.Language, own: (self, ownDir));
            Assets.AfterIndex?.Invoke();
            var uses = new AssetUses();
            var (scriptCount, modelCount) = Assets.Check(mod, index, Name, add, game.LinkCache, uses, game.LoadOrder.Cast<IModGetter>().ToList(), official: IsOfficial(self));
            r.Scripts = scriptCount; r.Models = modelCount;
            if (o.FixPlan != null) r.MissingAssets = uses.Missing;
            Stage($"assets: {scriptCount} script uses, {modelCount} model uses, {uses.Textures} textures, {uses.Materials} materials, {uses.Meshes} meshes " +
                  $"({uses.FilesRead} of the plugin's own .nif, .mat and .bnk files read), {index.Loaded.Count} archives read");
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            var why = $"{e.GetType().Name}: {SafeText.OneLine(e.Message)}";
            add("WARNING", "assets", $"the assets check stopped ({why}), so scripts, models, materials, textures and sounds are not checked or only partly checked");
            Log.Write($"assets: stopped ({why})");
        }

        // 7. quest stages (0.19.0): stages of the plugin's new quests that nothing sets, and script calls that set a
        // stage a quest doesn't have (QuestStages.cs). It reads the plugin's scripts, so it needs the asset index.
        if (index == null) { Log.Write("quest stages: skipped (the assets step stopped before the archive list was ready)"); return; }
        if (mod is not IStarfieldModGetter questMod) return;
        try
        {
            var source = new QuestStages.ScriptSource(index, QuestStages.ArchivesFor(index, self, game.LoadOrder.Select(m => m.ModKey.FileName.String), o.DataDir));
            QuestStages.Check(questMod, QuestOf, Earlier, source.Get, Name, add, NotApplied);
            Stage("quest stages");
            // 7b. (0.36.0) stage fragments that cast the quest to a script it doesn't carry (QuestFragmentCasts.cs)
            QuestFragmentCasts.Check(questMod, fk => game.LinkCache.ResolveAll<IQuestGetter>(fk), source.Get, Name, add);
            Stage("quest fragment casts");
            CheckScriptProperties(source.Get);
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            var why = $"{e.GetType().Name}: {SafeText.OneLine(e.Message)}";
            add("WARNING", "quest-stage-unset", $"the quest-stage check stopped ({why}), so quest stages, stage fragments and script properties were not checked or only partly checked");
            Log.Write($"quest stages: stopped ({e})");
        }
    }

    static string Short(HashSet<string> s) => s.Count <= 8 ? string.Join("/", s.Order()) : string.Join("/", s.Order().Take(8)) + $"/... {s.Count} types";

    // Mutagen 0.54.4's Starfield link types are incomplete in places (for example IPlaceableObject lists only TXST,
    // IAliasVoiceType only FACT), so a target type the official masters themselves use in the same field is accepted
    // too. data\link-types-seen.txt is made by --learn-link-types (type names, field names and counts only).
    static readonly Lazy<Dictionary<(string Kind, string Field), HashSet<string>>> SeenByField = new(() =>
    {
        var d = new Dictionary<(string, string), HashSet<string>>();
        using var s = typeof(Checker).Assembly.GetManifestResourceStream("link-types-seen.txt");
        if (s == null) return d;
        using var rd = new StreamReader(s);
        while (rd.ReadLine() is { } line)
        {
            if (line.StartsWith('#') || line.Length == 0) continue;
            // "<kind> <field> <record type> <count>", or "<kind> ~<low ID> <count>" for the kind (field "")
            var p = line.Split(' ');
            var key = p[1].StartsWith('~') ? (p[0], "") : (p[0], p[1]);
            if (!d.TryGetValue(key, out var set)) d[key] = set = new();
            set.Add(p[1].StartsWith('~') ? p[1] : p[2]);
        }
        return d;
    });

    /// <summary>The same for a kind of link, in all of its fields.</summary>
    static readonly Lazy<Dictionary<string, HashSet<string>>> Seen = new(() =>
        SeenByField.Value.GroupBy(x => x.Key.Kind).ToDictionary(g => g.Key, g => g.SelectMany(x => x.Value).ToHashSet()));

    /// <summary>What a type outside Mutagen's list for the link is in this field: null = fine, because the official masters
    /// use it there, else the severity.</summary>
    internal static string? Judge(Type linkType, string field, string sig)
    {
        var used = SeenByField.Value.GetValueOrDefault((linkType.Name, field));
        return used?.Contains(sig) == true ? null : MayFit(linkType, AllowedSigs(linkType)!, used, sig) ? "WARNING" : "ERROR";
    }

    /// <summary>The record types that the official files use in a field, for links of this kind.</summary>
    internal static IEnumerable<string> SeenIn(Type linkType, string field) => SeenByField.Value.GetValueOrDefault((linkType.Name, field)) ?? [];

    /// <summary>The one doubt left about a type that is outside Mutagen's list for the link and that the official masters
    /// don't use in the field (used; null = they never fill it). Mutagen's list is known to be incomplete there (the masters
    /// go past it in the field, or in others of this kind when they never fill it), and the type is one they use for this
    /// kind of link, or one base object where they use others. They never count ammo with GetItemCount, but a mod may.
    /// Only a link declared as a group of types (a placeable object, an item) leaves that doubt. One declared as a single
    /// type (a perk, a spell, an actor value) is strict, whatever odd type the masters hold there (CRIT of 2026-12-22: a
    /// recipe's required perk could be a weapon).</summary>
    static bool MayFit(Type linkType, HashSet<string> allowed, HashSet<string>? used, string sig)
    {
        if (!LinkGroups.Value.Contains(linkType)) return false;
        var kind = Seen.Value.GetValueOrDefault(linkType.Name) ?? [];
        var past = (used ?? kind).Where(x => !x.StartsWith('~') && !allowed.Contains(x)).ToHashSet();
        return past.Count > 0 && (kind.Contains(sig) || BaseObjects.Value.Contains(sig) && past.Overlaps(BaseObjects.Value));
    }

    // The link types that stand for a group of record types.
    static readonly Lazy<HashSet<Type>> LinkGroups = new(() =>
        LinkInterfaceMapping.Instance.InterfaceToObjectTypes(GameCategory.Starfield).Keys.ToHashSet());

    // Mutagen's base objects, and the other base object types (see NOTICE). A released Creation
    // places a talking activator (TACT).
    static readonly Lazy<HashSet<string>> BaseObjects = new(() =>
        [.. AllowedSigs(typeof(IBaseObjectGetter))!, "BMMP", "CMPO", "INGR", "LVLB", "LVSP", "NOTE", "SCRL", "TACT", "TREE"]);

    static bool SeenInKind(Type linkType, string sig) => Seen.Value.TryGetValue(linkType.Name, out var s) && s.Contains(sig);

    // Bethesda's names exactly, as LoadOrderSetup since 0.5.0 (0.8.0 code review): the old prefix test (SFBGS\w+,
    // BlueprintShips-\w+) also matched mods such as SFBGS003Fixes.esm, whose ITMs were then counted only. \z, not $,
    // so a name with a trailing newline isn't Bethesda's (0.10.1 code review).
    static readonly System.Text.RegularExpressions.Regex Official = new(
        @"^(Starfield|ShatteredSpace|Constellation|OldMars|BlueprintShips-Starfield|(BlueprintShips-)?(SFBGS[0-9A-F]{3}|sfta[0-9]{2}))\.esm\z",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Bethesda's own masters (by file name).</summary>
    public static bool IsOfficial(string fileName) => Official.IsMatch(fileName);

    /// <summary>The official masters installed in Data, Starfield.esm first (what the learn modes read).</summary>
    public static List<string> OfficialMasters(string dataDir)
    {
        return Directory.GetFiles(dataDir, "*.esm").Select(Path.GetFileName).Where(n => Official.IsMatch(n!)).Cast<string>()
            .OrderBy(n => n.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
    }

    /// <summary>Lists, for each Mutagen link type and field, the record types its links point to in the official masters.</summary>
    public static void LearnLinkTypes(string dataDir, string outPath)
    {
        var sw = Stopwatch.StartNew();
        using var game = DataFolder.MastersFor(dataDir);
        foreach (var n in OfficialMasters(dataDir)) game.Open(n);
        var files = game.LoadOrder.Select(m => m.ModKey.FileName.String).ToList();
        var fileIdx = files.Select((f, i) => (f, i)).ToDictionary(x => x.f, x => x.i, StringComparer.OrdinalIgnoreCase);
        var styleOf = new Dictionary<string, Style>(StringComparer.OrdinalIgnoreCase);

        // every record in every official master: (file, local ID) -> record type
        var index = new Dictionary<ulong, string>();
        foreach (var name in files)
        {
            var path = game.Locate(name)!;
            var hh = RawHeader.Read(path)!;
            styleOf[name] = hh.Style;
            var map = new IdMap(name, hh.Style, hh.Masters.Select(m => (m, styleOf.GetValueOrDefault(m, Style.Full))));
            using var f = new RawFile(path);
            new RawWalker(f, false, (_, _, _) => { })
            {
                OnRecord = rec =>
                {
                    var (file, local, _) = map.Decode(rec.FormId);
                    if (file == null || !fileIdx.TryGetValue(file, out var fi)) return;
                    index.TryAdd(((ulong)fi << 32) | IdMap.Mask(local, styleOf.GetValueOrDefault(file, Style.Full)), string.Intern(rec.Sig));
                },
            }.Walk();
        }
        foreach (var (k, (sig, _)) in EngineForms.Value) index.TryAdd(((ulong)fileIdx["Starfield.esm"] << 32) | k.Item2, sig);
        Console.WriteLine($"indexed {index.Count} records in {files.Count} masters ({sw.Elapsed.TotalSeconds:F0} s)");

        // Each record's own fields (LinkFields.cs): a container's child records have their own turn. Where the count
        // differs from Mutagen's own list of the record's links, a link sits in a field this can't name.
        var counts = new Dictionary<(string Kind, string Field, string Sig), long>();
        var nowhere = new Dictionary<(string, string), long>();
        long links = 0, unresolved = 0, failed = 0, unplaced = 0;
        foreach (var mod in game.LoadOrder)
        {
            foreach (var rec in mod.EnumerateMajorRecords())
            {
                try
                {
                    int n = 0;
                    LinkFields.Each(rec, null, (field, l) =>
                    {
                        n++;
                        if (!fileIdx.TryGetValue(l.FormKey.ModKey.FileName, out var fi) || !index.TryGetValue(((ulong)fi << 32) | l.FormKey.ID, out var sig))
                        {
                            unresolved++;
                            var nk = (l.Type.Name, (l.FormKey.ModKey == mod.ModKey ? "self" : l.FormKey.ModKey.FileName.String) + ":" + l.FormKey.ID.ToString("X6") + " from " + SigOf(rec));
                            nowhere[nk] = nowhere.GetValueOrDefault(nk) + 1;
                        }
                        else if (AllowedSigs(l.Type) != null)
                        {
                            var key = (l.Type.Name, field, sig);
                            counts[key] = counts.GetValueOrDefault(key) + 1;
                        }
                    });
                    links += n;
                    if (rec is not IMajorRecordGetterEnumerable && rec.EnumerateFormLinks().Count(l => !l.IsNull) is var all && all != n)
                    {
                        if (unplaced++ < 20) Console.WriteLine($"  {Name(rec)}: Mutagen lists {all} links, its fields hold {n}");
                    }
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { failed++; }
            }
            Console.WriteLine($"  {mod.ModKey}: {links} links so far ({sw.Elapsed.TotalSeconds:F0} s)");
        }
        using var w = new StreamWriter(outPath, false, new System.Text.UTF8Encoding(false)) { NewLine = "\n" };
        w.WriteLine("# For each Mutagen link type (getter interface name) and field: a record type the field's links point to in the official masters, and how often.");
        w.WriteLine("# A field is <record type>.<field>, or <part>.<field> for a part that several record types share. Links that may go to any record aren't listed.");
        w.WriteLine($"# Made by sf-mod-check --learn-link-types (Mutagen {ProgramVersion.Mutagen}) from {string.Join(", ", files)}.");
        w.WriteLine($"# {links} links, {unresolved} pointing nowhere, {failed} records Mutagen couldn't read, {unplaced} records with a link in no known field.");
        foreach (var ((type, field, sig), n) in counts.OrderBy(k => k.Key.Kind, StringComparer.Ordinal).ThenBy(k => k.Key.Field, StringComparer.Ordinal).ThenBy(k => k.Key.Sig, StringComparer.Ordinal))
            w.WriteLine($"{type} {field} {sig} {n}");
        // Low IDs (below 800) that official links point to though no record has them: values Mutagen reads as links
        // in fields that aren't (e.g. LGDI and REFR values 8 and 9). Written as "<type> ~<ID>", for the kind of link.
        foreach (var g in nowhere.Select(k => (k.Key.Item1, Id: Convert.ToUInt32(k.Key.Item2.Split(':')[1][..6], 16), k.Value))
                     .Where(x => x.Id < 0x800).GroupBy(x => (x.Item1, x.Id)).OrderBy(g => g.Key.Item1, StringComparer.Ordinal).ThenBy(g => g.Key.Id))
            w.WriteLine($"{g.Key.Item1} ~{g.Key.Id:X6} {g.Sum(x => x.Value)}");
        using (var nw = new StreamWriter(Path.ChangeExtension(outPath, ".nowhere.txt"), false, new System.Text.UTF8Encoding(false)) { NewLine = "\n" })
            foreach (var ((type, what), n) in nowhere.OrderByDescending(k => k.Value))
                nw.WriteLine($"{n,9} {type} {what}");
        Console.WriteLine($"{counts.Count} lines -> {outPath} ({sw.Elapsed.TotalSeconds:F0} s)");
    }

    /// <summary>The ERROR of a link that Mutagen doesn't list and that names no record.</summary>
    internal static string ToNothing(IMajorRecordGetter from, HiddenMembers.Hidden link) => $"{Name(from)} links to {link.Key}, which doesn't exist ({link.Where})";

    internal static string Name(IMajorRecordGetter r) => $"{r.EditorID ?? "(no EditorID)"} [{SigOf(r) ?? r.GetType().Name}:{r.FormKey}]";

    internal static string? SigOf(IMajorRecordGetter r) => SigsOf(r.GetType())?.FirstOrDefault();

    internal static string TypeName(Type t) => t.Name.EndsWith("Getter") ? t.Name[1..^6] : t.Name;

    static readonly Dictionary<Type, HashSet<string>?> allowedCache = new();

    /// <summary>The record types a link of this Mutagen type may point to; null = any record.</summary>
    public static HashSet<string>? AllowedSigs(Type t)
    {
        lock (allowedCache)
        {
            if (allowedCache.TryGetValue(t, out var s)) return s;
            var map = LinkInterfaceMapping.Instance.InterfaceToObjectTypes(GameCategory.Starfield);
            if (map.TryGetValue(t, out var res))
            {
                s = new();
                foreach (var reg in res.Registrations)
                    if (TypesOf(reg.GetterType) is { } g) s.UnionWith(g);
                    else { s = null; break; }
            }
            else s = TypesOf(t);
            return allowedCache[t] = s;
        }
    }

    /// <summary>The record types of one Mutagen type. A type without its own (0.36.0: IAObjectModificationGetter, every object
    /// mod) stands for the types derived from it; until then one such type in a link's list made the link untested. null =
    /// any record.</summary>
    static HashSet<string>? TypesOf(Type t)
    {
        if (SigsOf(t) is { } own) return own;
        if (t.IsAssignableFrom(typeof(IStarfieldMajorRecordGetter))) return null;
        var derived = t.Assembly.GetTypes().Where(x => x.IsInterface && t.IsAssignableFrom(x)).SelectMany(x => SigsOf(x) ?? []).ToHashSet();
        return derived.Count > 0 ? derived : null;
    }

    static readonly Dictionary<string, Type?> getterCache = new();

    /// <summary>Mutagen's type for a record type: the broadest one with only that signature, or null.</summary>
    internal static Type? GetterOf(string sig)
    {
        lock (getterCache)
            return getterCache.TryGetValue(sig, out var t) ? t : getterCache[sig] = typeof(IStarfieldModGetter).Assembly.GetTypes()
                .Where(x => x.IsInterface && x.Name.EndsWith("Getter", StringComparison.Ordinal) && typeof(IStarfieldMajorRecordGetter).IsAssignableFrom(x) && SigsOf(x) is { Count: 1 } s && s.Contains(sig))
                .MinBy(x => x.GetInterfaces().Length);
    }

    internal static HashSet<string>? SigsOf(Type t)
    {
        var attrs = t.GetCustomAttributes<AssociatedRecordTypesAttribute>(true)
            .Concat(t.GetInterfaces().SelectMany(i => i.GetCustomAttributes<AssociatedRecordTypesAttribute>(true)))
            .ToList();
        // A concrete class (e.g. Keyword's overlay) carries the attribute only through its getter interface; a broad
        // interface like IStarfieldMajorRecordGetter has none, so any record type is fine for it.
        if (attrs.Count == 0) return null;
        return attrs.SelectMany(a => a.Types).Select(x => x.Type).ToHashSet();
    }
}
