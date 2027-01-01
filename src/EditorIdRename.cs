// `edit --rename-editorids <old>=<new>` (0.37.0): new EditorIDs for the plugin's own records. The value is <old>=<new>
// (search and replace) or =<prefix> (put in front). Overrides keep theirs: they belong to the master.
// A few records are found by their EditorID instead of their FormID, and those are named in the report (Links). Which
// ones: a scan of every text field and of the voice and terrain files of the game (NOTES "0.37.0", "Step 10").
using System.Text;
using BuildKit;

namespace SfModCheck;

/// <summary>The rename as asked for: every Old in a name becomes New, or with an empty Old, New goes in front.</summary>
public sealed record EditorIdRename(string Old, string New)
{
    public const string Option = "--rename-editorids";
    const string Example = "for example: " + Option + " Old_=New_ (search and replace) or " + Option + " =New_ (a prefix for every name)";

    /// <summary>The option's value, or null and what is wrong with it.</summary>
    public static EditorIdRename? Parse(string value, out string error)
    {
        error = "";
        var parts = value.Split('=');
        if (parts.Length != 2)
            error = $"{Option} takes <old>=<new> with one = in it, not \"{SafeText.OneLine(value)}\", {Example}.";
        else if (parts[0] == parts[1])
            error = $"{Option} \"{SafeText.OneLine(value)}\" changes nothing: give an old and a new text that differ, {Example}.";
        else if (parts[1].Length > 0 && EditorIdPrefix.BadPrefix(parts[1], Option) != null)
            error = $"{Option} takes a new text with no spaces or control characters, not \"{SafeText.OneLine(parts[1])}\".";
        return error == "" ? new(parts[0], parts[1]) : null;
    }

    /// <summary>The name after the rename. What already has the new text is left as it is, so a half-renamed plugin gets no
    /// second prefix, and Old_=Abc_Old_ doesn't touch Abc_Old_Thing.</summary>
    public string Apply(string name)
    {
        if (Old == "") return name.StartsWith(New, StringComparison.Ordinal) ? name : New + name;
        var skip = New.Contains(Old, StringComparison.Ordinal);
        var made = new StringBuilder();
        for (int i = 0; i < name.Length;)
        {
            bool has = skip && string.CompareOrdinal(name, i, New, 0, New.Length) == 0;
            if (has || string.CompareOrdinal(name, i, Old, 0, Old.Length) == 0)
            {
                made.Append(New);
                i += has ? New.Length : Old.Length;
            }
            else made.Append(name[i++]);
        }
        return made.ToString();
    }

    public override string ToString() => $"{Old}={New}";
}

/// <summary>A record that something finds by its EditorID, for the report.</summary>
public sealed record NameLink(string Sig, string Name, string Key, string Why, string Detail)
{
    public override string ToString() => $"{Sig} {SafeText.OneLine(Name)} [{SafeText.OneLine(Key)}]: {Why}{Detail}";
}

/// <summary>One record's new name.</summary>
public sealed record RenamedRecord(RawRecord Rec, string Key, string Old, string New, byte[] Bytes);

static class EditorIdRenamer
{
    public const string GameSetting = "the game finds a game setting by its EditorID, so one with another EditorID does nothing";

    /// <summary>A name that can stand in a command as it is: in a shell, other signs can mean something.</summary>
    static readonly System.Text.RegularExpressions.Regex PlainName = new(@"^[A-Za-z0-9_]+\z");

    static readonly Dictionary<string, string> FoundByName = new()
    {
        ["AVMD"] = "other AVMD records link to it by its EditorID (in VNAM), so change it there too",
        ["VTYP"] = @"the game looks for its voice files in the folder Sound\Voice\<plugin>\<EditorID>, so rename that folder too",
        ["WRLD"] = @"the game looks for its terrain in Terrain\<EditorID>.btd, so rename that file too",
    };

    /// <summary>The own records whose names change, and the ones among them that something finds by name. Throws
    /// EditRefusedException when nothing changes or a new name is taken.</summary>
    /// <param name="masters">every master's file, of any depth</param>
    /// <param name="only">(edit --set "EditorID=...") the one record whose whole name becomes the new text; it may have none yet</param>
    public static (List<RenamedRecord> Renamed, List<NameLink> Links) Plan(byte[] input, string selfName, List<RawRecord> records, IdMap ids, EditorIdRename rename, IEnumerable<string> masters, RawRecord? only = null)
    {
        // a name's bytes one by one as characters, so a name that isn't UTF-8 keeps the bytes the rename doesn't touch
        static string Raw(string text) => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(text));
        static string Shown(string raw) => Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(raw));
        var raw = new EditorIdRename(Raw(rename.Old), Raw(rename.New));

        var renamed = new List<RenamedRecord>();
        var links = new List<NameLink>();
        var names = new List<(RawRecord Rec, string Key, string Old, string New)>();   // every named record of the plugin
        var byName = new List<(string User, string Text)>();                            // what AVMD records link to by name
        bool settings = false, otherCase = false;
        foreach (var rec in records)
        {
            var fields = Subrecords.Parse(PluginEdit.Body(input, rec), out var why);
            if (why != null) throw new EditRefusedException($"{rec.Sig} {rec.FormId:X8}'s fields don't add up ({why}).", "Run `sf-mod-check check` on the plugin; the record is damaged.");
            var key = PluginEdit.KeyOf(ids, rec.FormId);
            var old = Encoding.Latin1.GetString(fields.Find(f => f.Type == "EDID").Data ?? []).TrimEnd('\0');
            var made = old;
            if (only is { } one ? rec == one : old.Length > 0 && ids.DecodeAsRead(rec.FormId).File == selfName)
            {
                made = only == null ? raw.Apply(old) : raw.New;
                otherCase |= rename.Old != "" && old.Contains(raw.Old, StringComparison.OrdinalIgnoreCase);
                if (made != old && rec.Sig == "GMST")
                {
                    settings = true;
                    links.Add(new(rec.Sig, Shown(old), key, "it keeps its name, because " + GameSetting, ""));
                    made = old;
                }
                if (made.Length == 0)
                    throw new EditRefusedException($"{EditorIdRename.Option} {SafeText.OneLine(rename.ToString())} would leave {rec.Sig} {SafeText.OneLine(Shown(old))} [{key}] without a name.", "Give a new text after the =.");
                if (made != old) renamed.Add(new(rec, key, Shown(old), Shown(made), Encoding.Latin1.GetBytes(made + "\0")));
            }
            if (made.Length > 0) names.Add((rec, key, Shown(old), Shown(made)));
            if (rec.Sig == "AVMD")
                byName.AddRange(fields.Where(f => f.Type == "VNAM").Select(f => ($"{SafeText.OneLine(Shown(made))} [{key}]", Encoding.UTF8.GetString(f.Data).TrimEnd('\0'))));
        }

        if (renamed.Count == 0)
            throw new EditRefusedException(
                rename.Old == "" ? $"{(settings ? "The only records without the prefix are game settings, which keep their names" : $"Every named record of {selfName}'s own starts with {rename.New} already, or it has none")}."
                : settings ? $"Only game settings have {SafeText.OneLine(rename.Old)} in their EditorID, and they keep their names: {GameSetting}."
                : $"None of {selfName}'s own records has an EditorID with {SafeText.OneLine(rename.Old)} to rename{(otherCase ? " (some have it in other capitals, or renamed already)" : "")}.",
                rename.Old == "" ? "There is nothing to rename." : "Check the old text: capitals count, and records that belong to a master keep their names.");
        RefuseTaken(names, renamed, masters);

        foreach (var r in renamed)
            if (FoundByName.TryGetValue(r.Rec.Sig, out var why))
            {
                var uses = byName.Where(u => u.Text.Equals(r.Old, StringComparison.OrdinalIgnoreCase)).ToList();
                var users = uses.Select(u => u.User).Distinct().ToList();
                links.Add(new(r.Rec.Sig, r.New, r.Key, why, (r.Rec.Sig, users.Count) switch
                {
                    ("AVMD", 0) => $"; none in this plugin has the old name {SafeText.OneLine(r.Old)}",
                    ("AVMD", _) => $"; in this plugin these still have the old name {SafeText.OneLine(r.Old)}: {string.Join(", ", users)}{(new[] { r.Old, uses[0].Text, r.New }.All(PlainName.IsMatch) ? $". On the new file: `sf-mod-check edit <new plugin> --out <another new plugin> {BulkEdit.Type} AVMD {BulkEdit.Where} \"Entries.Value = {r.Old}\" {BulkEdit.Set} \"Entries[Value={uses[0].Text}].Value={r.New}\"`" : "")}",
                    _ => $" (it was {SafeText.OneLine(r.Old)})",
                }));
            }
        return (renamed, links);
    }

    /// <summary>A new name must be free in the plugin and its masters. Two records that shared a name before may go on sharing one.</summary>
    static void RefuseTaken(List<(RawRecord Rec, string Key, string Old, string New)> names, List<RenamedRecord> renamed, IEnumerable<string> masters)
    {
        const string Fix = "Give another new text.";
        var changed = renamed.Select(r => r.Rec.Offset).ToHashSet();
        foreach (var same in names.GroupBy(n => n.New, StringComparer.OrdinalIgnoreCase))
            if (same.Any(n => changed.Contains(n.Rec.Offset)) && same.DistinctBy(n => n.Old, StringComparer.OrdinalIgnoreCase).Count() > 1)
                throw new EditRefusedException($"{same.Count()} records would have the EditorID {SafeText.OneLine(same.Key)}: {string.Join(", ", same.Take(3).Select(n => $"{n.Rec.Sig} {SafeText.OneLine(n.Old)} [{n.Key}]"))}.", Fix);
        foreach (var path in masters)
        {
            var taken = EditorIds.Of(path);
            if (renamed.Find(r => taken.Contains(r.New.ToLowerInvariant())) is { } r)
                throw new EditRefusedException($"The new EditorID {SafeText.OneLine(r.New)} for {r.Rec.Sig} {SafeText.OneLine(r.Old)} [{r.Key}] is taken: {SafeText.OneLine(Path.GetFileName(path))} has a record with that name.", Fix);
        }
    }

    /// <summary>A gap or check message of the input as the new file has it: with the new names.</summary>
    public static Func<string, string>? InMessages(List<RenamedRecord> renamed)
    {
        if (renamed.Count == 0) return null;
        var names = renamed.GroupBy(r => r.Old).ToDictionary(g => g.Key, g => g.First().New);
        return message => System.Text.RegularExpressions.Regex.Replace(message, @"[^\s""'()\[\],;:]*[^\s""'()\[\],;:.]", m => names.GetValueOrDefault(m.Value, m.Value));
    }
}
