// conflict --accept-file (0.41.0): lost changes the user has looked at and accepts. They are still listed, marked as
// accepted, and no longer count. Two kinds of file, told apart by the name's ending:
//
//   any text file   one lost change per line: <record>:<losing plugin>:<winning plugin>:<field>[,<field>...]
//                   "#" starts a comment, at the start of a line or after the fields; blank lines are skipped. A field
//                   that isn't named still counts, so a change that a mod's update loses later is never accepted unseen.
//   *.modgroups     groups of plugins that somebody checked together. "[Name]" starts a group, and each line below it is
//                   one plugin, in load order: signs, the file name, then optionally ":" and its CRC32 checksums with
//                   commas between them. ";" starts a comment line. The signs:
//                     (none)  it must be there; it hides the copies of the plugins above it, and may be hidden
//                     @       it may be hidden, and hides nothing        #   it hides others, and is never hidden
//                     -       it does neither                           +   it may be missing
//                     !       it must not be there
//                     {       its place among the lines beside it that have { too isn't checked
//                     }       its place isn't checked at all
//
// In a group, a plugin hides an earlier plugin's copy of a record only when it holds that record itself. The copy a record
// starts from and the one that wins lose nothing, so a group never hides them. A lost change of a hidden copy is accepted by
// the group, but only when the plugin that wins is in the group too (Judge): nobody checked the group against any other
// plugin. A plugin in the middle of a group can still hide a clash that nobody solved: every group's count of what it hides
// is therefore in the reports, in conflicts.json and on the screen, with each change listed. A group that doesn't fit the
// load order or a checksum is left out with a WARNING.
using System.Globalization;
using BuildKit;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck.Conflict;

/// <summary>One line of a text file. Source: the file's name and the line.</summary>
public sealed record AcceptLine(FormKey Record, string Loser, string Winner, IReadOnlyList<string> Fields, string Source)
{
    public string Text(IEnumerable<string> fields) => $"{Record}:{Loser}:{Winner}:{string.Join(", ", fields)}";
}

/// <summary>One plugin of a group. CanHide: it hides copies above it. CanBeHidden: its own may be hidden.</summary>
public sealed record GroupMember(string Plugin, bool Optional, bool Forbidden, bool CanHide, bool CanBeHidden, bool InBlock, bool AnyPlace, IReadOnlyList<uint> Checksums);

public sealed record PluginGroup(string Name, string Source, List<GroupMember> Members)
{
    /// <summary>Why the group isn't used (AcceptedConflicts.Apply); null when it is.</summary>
    public string? LeftOut { get; set; }
    /// <summary>What an accepted change says accepted it.</summary>
    public string Label => $"group \"{SafeText.OneLine(Name)}\" ({Source})";
}

/// <summary>A lost change taken out of Analysis.Lost, and the lines and groups that accept it.</summary>
public sealed record AcceptedChange(LostChange Change, List<AcceptLine> Lines, List<PluginGroup> Groups)
{
    public IEnumerable<string> By => Lines.Select(l => l.Source).Concat(Groups.Select(g => g.Label));
}

public sealed class AcceptedConflicts
{
    public const string GroupEnding = ".modgroups";
    const string Form = "A line is <record>:<losing plugin>:<winning plugin>:<field>[,<field>...], for example 00000A:Starfield.esm:ModA.esm:ModB.esm:Value (the report has a ready-made line for each lost change)";

    public List<string> Files { get; } = new();
    public List<AcceptLine> Lines { get; } = new();
    public List<PluginGroup> Groups { get; } = new();
    /// <summary>After Apply: the groups that fit the load order.</summary>
    public IEnumerable<PluginGroup> UsedGroups => Groups.Where(g => g.LeftOut is null);
    /// <summary>After Apply: the lost changes that still count although a group hides their copy, because a plugin that isn't in
    /// the group wins.</summary>
    public List<(PluginGroup Group, LostChange Change)> OutsideWins { get; } = new();
    /// <summary>After Apply: an accepted change could go into a patch all the same, since sf-mod-check patch doesn't read these
    /// files. Of the whole load order, with --candidate too.</summary>
    public bool PatchTakesSome { get; private set; }
    /// <summary>After Apply: the accepted changes, in Lost's order, and what the user should look at.</summary>
    public List<AcceptedChange> Changes { get; } = new();
    public List<string> Warnings { get; } = new();

    // ---- reading ----

    /// <summary>Reads one file into this. Returns the message when it can't be read or a line in it is malformed.</summary>
    public string? Read(string path)
    {
        var full = Path.GetFullPath(path);
        string[] lines;
        try { lines = File.ReadAllLines(full); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return File.Exists(full) || Directory.Exists(full)
                ? $"can't read --accept-file {full}: {e.Message} Give a text file with one lost change per line, or a {GroupEnding} file."
                : $"can't use --accept-file {full}: no such file. A path with spaces needs quotes around it.";
        }
        Files.Add(full);
        return Path.GetExtension(full).Equals(GroupEnding, StringComparison.OrdinalIgnoreCase) ? ReadGroups(lines, Path.GetFileName(full)) : ReadLines(lines, Path.GetFileName(full));
    }

    string? ReadLines(string[] lines, string file)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            var text = lines[i].Trim();
            if (text.Length == 0 || text.StartsWith('#')) continue;
            string Bad(string why) => $"{file} line {i + 1}: \"{SafeText.OneLine(text)}\" {why}. {Form}.";
            var p = text.Split(':', 5);   // a file name holds no colon
            if (p.Length < 5) return Bad("doesn't have its five parts");
            if (!FormKey.TryFactory($"{p[0].Trim()}:{p[1].Trim()}", out var record)) return Bad("doesn't start with a record, such as 00000A:Starfield.esm");
            var (loser, winner) = (p[2].Trim(), p[3].Trim());
            foreach (var name in new[] { loser, winner })
                if (!GameData.IsPlainPluginName(name)) return Bad($"names \"{SafeText.OneLine(name)}\" where a plugin's file name goes");
            var fields = p[4].Split('#')[0].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0) return Bad("names no field");
            if (fields.Any(f => f.IndexOfAny(['*', '?']) >= 0)) return Bad("holds a wildcard (* or ?); name each field");
            Lines.Add(new(record, loser, winner, fields, $"{file} line {i + 1}"));
        }
        return null;
    }

    string? ReadGroups(string[] lines, string file)
    {
        List<GroupMember>? members = null;
        for (int i = 0; i < lines.Length; i++)
        {
            var text = lines[i].Trim();
            if (text.Length == 0 || text.StartsWith(';')) continue;
            string Bad(string why) => $"{file} line {i + 1}: \"{SafeText.OneLine(text)}\" {why}. In a {GroupEnding} file, [Name] starts a group, and each line below it is one plugin: its signs (+ - ! @ # {{ }}), its file name, and optionally a colon and CRC32 checksums of 8 hex digits with commas between them.";
            if (text.StartsWith('[') && text.EndsWith(']'))
            {
                if (text.Length == 2) return Bad("names no group");
                Groups.Add(new(text[1..^1].Trim(), $"{file} line {i + 1}", members = new()));
                continue;
            }
            if (members is null) return Bad("stands before the first group");
            int s = 0;
            while (s < text.Length && "+-!@#{}".Contains(text[s])) s++;
            var signs = text[..s];
            var parts = text[s..].Split(':', 2);
            var plugin = parts[0].Trim();
            if (!GameData.IsPlainPluginName(plugin)) return Bad("doesn't name a plugin");
            var sums = new List<uint>();
            if (parts.Length == 2)
                foreach (var sum in parts[1].Split(',', StringSplitOptions.TrimEntries))
                {
                    if (sum.Length != 8 || !uint.TryParse(sum, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var n)) return Bad($"has the checksum \"{SafeText.OneLine(sum)}\"");
                    sums.Add(n);
                }
            bool Has(char c) => signs.Contains(c);
            members.Add(new(plugin, Has('+'), Has('!'), CanHide: !Has('@') && !Has('-') && !Has('!'), CanBeHidden: !Has('#') && !Has('-') && !Has('!'), Has('{'), Has('}'), sums));
        }
        return null;
    }

    // ---- applying ----

    /// <summary>Moves the lost changes that a line or a group accepts from a.Lost to Changes. An entry that is accepted
    /// for some of its fields only stays in Lost with the others, as with the benign fields (FieldPriorityTable).</summary>
    public void Apply(Analysis a, IReadOnlyList<PluginInfo> plugins)
    {
        a.Accepted = this;
        var byName = new Dictionary<string, PluginInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in plugins) byName.TryAdd(p.FileName, p);
        var checksums = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in Groups)
            if ((g.LeftOut = WhyNot(g, byName, checksums)) is { } why) Warnings.Add($"{g.Label} is left out: {why}");

        var records = a.Records.ToLookup(r => r.FormKey);
        var lines = Lines.ToLookup(l => l.Record);
        var kept = new List<LostChange>();
        foreach (var l in a.Lost)
        {
            List<PluginGroup> Saying(Verdict v) => UsedGroups.Where(g => records[l.FormKey].Any(r => Judge(g, r, l) == v)).ToList();
            var hiding = Saying(Verdict.Accepts);
            var naming = lines[l.FormKey].Where(x => Is(x.Loser, l.Loser) && Is(x.Winner, l.Winner)).ToList();
            var (accepted, left) = (new List<LostField>(), new List<LostField>());
            foreach (var f in l.Fields) (hiding.Count > 0 || naming.Any(x => Names(x, f)) ? accepted : left).Add(f);
            if (left.Count > 0)
            {
                kept.Add(accepted.Count == 0 ? l : l with { Fields = left });
                OutsideWins.AddRange(Saying(Verdict.OutsideWins).Select(g => (g, l)));
            }
            if (accepted.Count > 0) Changes.Add(new(left.Count == 0 ? l : l with { Fields = accepted }, naming.Where(x => accepted.Any(f => Names(x, f))).ToList(), hiding));
        }
        a.Lost.Clear();
        a.Lost.AddRange(kept);
        PatchTakesSome = Changes.Any(c => c.Change.Fields.Any(f => PatchTakes(c.Change, f)));
        var settled = Changes.Select(c => c.Change.FormKey).Except(kept.Select(l => l.FormKey)).ToHashSet();
        for (int i = 0; i < a.Records.Count; i++)
            if (settled.Contains(a.Records[i].FormKey)) a.Records[i] = a.Records[i] with { Accepted = true };

        foreach (var x in Lines)
            if (x.Fields.Where(n => !Changes.Any(c => c.Lines.Contains(x) && c.Change.Fields.Any(f => Is(n, f.Name)))).ToList() is { Count: > 0 } idle)
                Warnings.Add($"{x.Source} matched no lost change: {SafeText.OneLine(x.Text(idle))}. Compare the record, the two plugins and the field with the report, or remove it from the line.");
        foreach (var g in UsedGroups.Where(g => HiddenBy(g).Count == 0))
            Warnings.Add($"{g.Label} hides no lost change");
    }

    /// <summary>Whether patch could build this lost change: a Forwardable field, or a Choice one (most lists that both plugins
    /// changed are merged without a --pick), of a record type patch builds. PatchCommand's loop over the lost records asks the
    /// same WhyNotBuilt and leaves out a type it doesn't know. Every other change stays out of a patch.</summary>
    internal static bool PatchTakes(LostChange l, LostField f) =>
        Impact.Kind(l, f) is "Forwardable" or "Choice"
        && typeof(Mutagen.Bethesda.Starfield.StarfieldMod).Assembly.GetType($"Mutagen.Bethesda.Starfield.I{l.RecordType}Getter") is { } getter && PatchCommand.WhyNotBuilt(getter) is null;

    static bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    static bool Names(AcceptLine x, LostField f) => x.Fields.Any(n => Is(n, f.Name));

    /// <summary>The accepted changes that a group hides. From the listed rows, so a report's count and its list agree.</summary>
    public List<AcceptedChange> HiddenBy(PluginGroup g) => Changes.Where(c => c.Groups.Contains(g)).ToList();

    /// <summary>What the reports and the screen say of the group: what it hides, and what it doesn't because a plugin outside
    /// it wins. Null when there is none.</summary>
    public string? Hiding(PluginGroup g) =>
        HiddenBy(g) is { Count: > 0 } hidden ? $"{g.Label} hides {Counted(hidden.Select(c => c.Change))}" : null;
    public string? NotHiding(PluginGroup g) =>
        OutsideWins.Where(x => x.Group == g).Select(x => x.Change).ToList() is { Count: > 0 } left
            ? $"{g.Label} does not hide {Counted(left)}, because a plugin that isn't in the group wins: {string.Join(", ", left.Select(l => SafeText.OneLine(l.Winner)).Distinct())}" : null;
    /// <summary>Both, for every group: the lines of the reports.</summary>
    public List<string> GroupLines => UsedGroups.SelectMany(g => new[] { Hiding(g), NotHiding(g) }).OfType<string>().ToList();

    static string Counted(IEnumerable<LostChange> changes)
    {
        var (n, r) = (changes.Count(), changes.Select(l => l.FormKey).Distinct().Count());
        return $"{n} lost change{(n == 1 ? "" : "s")} in {r} record{(r == 1 ? "" : "s")}";
    }

    enum Verdict { Nothing, OutsideWins, Accepts }

    /// <summary>What the group says of a lost change. It lets a change through, so it accepts one case only: the loser may be
    /// hidden, a member below it that hides holds the record and loads after it, and the winner is a member below it too.
    /// In every other case the change still counts.</summary>
    static Verdict Judge(PluginGroup g, ClassedRecord r, LostChange l)
    {
        int At(string plugin) => r.Copies.FindIndex(c => Is(c.Plugin, plugin));
        int loser = At(l.Loser);
        if (loser < 0) return Verdict.Nothing;   // the same FormID with another record type
        int line = g.Members.FindIndex(m => m.CanBeHidden && Is(m.Plugin, l.Loser));
        if (line < 0 || !g.Members.Skip(line + 1).Any(m => m.CanHide && At(m.Plugin) > loser)) return Verdict.Nothing;
        int winner = g.Members.FindLastIndex(m => !m.Forbidden && Is(m.Plugin, l.Winner));
        return winner > line ? Verdict.Accepts : winner < 0 ? Verdict.OutsideWins : Verdict.Nothing;
    }

    /// <summary>Why the group can't be used with this load order, or null.</summary>
    static string? WhyNot(PluginGroup g, Dictionary<string, PluginInfo> plugins, Dictionary<string, uint> checksums)
    {
        var here = new List<(GroupMember Member, int Index)>();
        foreach (var m in g.Members)
        {
            var name = SafeText.OneLine(m.Plugin);
            if (!plugins.TryGetValue(m.Plugin, out var p))
            {
                if (m.Optional || m.Forbidden) continue;
                return $"{name} isn't in the load order";
            }
            if (m.Checksums.Count > 0)
            {
                if (!checksums.TryGetValue(m.Plugin, out var sum))
                {
                    try { checksums[m.Plugin] = sum = Crc32(p.Path); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"{name} can't be read for its checksum ({SafeText.OneLine(e.Message)})"; }
                }
                if (!m.Checksums.Contains(sum))
                {
                    if (m.Forbidden) continue;   // only the versions it names are unwanted
                    return $"the checksum of {name} is {sum:X8}, and the group has {string.Join(", ", m.Checksums.Select(c => c.ToString("X8")))}, so the plugin changed after the group was made. Look at its conflicts again, then put the new checksum in the group";
                }
            }
            if (m.Forbidden) return $"{name} is in the load order, and the group is only for a load order without it";
            here.Add((m, p.Index));
        }
        // each plugin loads after those above it, except inside a block of { lines and for a } line
        var (above, block) = (new List<(GroupMember Member, int Index)>(), new List<(GroupMember, int)>());
        foreach (var x in here)
        {
            if (x.Member.AnyPlace) continue;
            if (!x.Member.InBlock) { above.AddRange(block); block.Clear(); }
            foreach (var y in above)
                if (y.Index > x.Index) return $"{SafeText.OneLine(x.Member.Plugin)} loads before {SafeText.OneLine(y.Member.Plugin)}, and the group has them the other way round";
            (x.Member.InBlock ? block : above).Add(x);
        }
        for (int i = 1; i < here.Count; i++)
            if (here[i].Member.CanHide && here.Take(i).Any(y => y.Member.CanBeHidden)) return null;
        return "no plugin in it can hide one above it";
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>The CRC-32 (the one zip files use) of a whole file.</summary>
    internal static uint Crc32(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        var (crc, buffer) = (0xFFFFFFFF, new byte[1 << 20]);
        for (int n; (n = f.Read(buffer)) > 0;)
            for (int i = 0; i < n; i++) crc = CrcTable[(byte)(crc ^ buffer[i])] ^ (crc >> 8);
        return ~crc;
    }

    // ---- what the reports and the RESULT line print ----

    /// <summary>The line that accepts one lost change, ready to paste into a text file.</summary>
    public static string LineFor(LostChange l) =>
        $"{SafeText.OneLine(l.FormKey.ToString())}:{SafeText.OneLine(l.Loser)}:{SafeText.OneLine(l.Winner)}:{string.Join(", ", l.Fields.Select(f => f.Name))}  # {l.RecordType} {SafeText.OneLine(l.EditorID)}".TrimEnd();

    /// <summary>"3 accepted entries shown apart (2 of them hidden by a group; 1 WARNING about --accept-file), " for the
    /// RESULT line.</summary>
    public string ResultPart
    {
        get
        {
            var hidden = Changes.Count(c => c.Groups.Count > 0);
            var notes = new List<string>();
            if (hidden > 0) notes.Add($"{hidden} of them hidden by a group");
            if (Warnings.Count > 0) notes.Add($"{Warnings.Count} WARNING{(Warnings.Count == 1 ? "" : "s")} about --accept-file");
            return $"{Changes.Count} accepted entr{(Changes.Count == 1 ? "y" : "ies")} shown apart{(notes.Count > 0 ? $" ({string.Join("; ", notes)})" : "")}, ";
        }
    }
}
