// --editorid-prefix (0.31.0, next step 14): a modder who starts every EditorID with one prefix finds all of a mod's
// records with the Creation Kit's Object Window filter. This check lists every record the plugin adds (not overrides)
// whose EditorID doesn't start with the prefix (case-sensitive, as the filter is typed); records with no EditorID
// (placed references, dialogue lines) aren't in that window and are only counted. A check, never a rename.
// --editorid-exceptions <file> names records that keep their names (inherited from another author): one EditorID per
// line, a line ending in * matches a prefix, # starts a comment anywhere on a line, UTF-8 with or without a BOM. A line
// that matches no record the plugin adds is a WARNING. The format is the one a house build check reads, line for line.
// The file is only read when it is named: there is no default file (0.31.0 decision; release plugins sit in a temp folder).
using System.Text;

namespace SfModCheck;

/// <summary>An --editorid-exceptions file, read once: exact EditorIDs and prefixes (the lines ending in *).</summary>
public sealed record EditorIdExceptions(string Path, HashSet<string> Names, List<string> Prefixes)
{
    /// <summary>Every line as it counts (an exact name, or a prefix with its *), sorted, once each.</summary>
    public IEnumerable<string> Lines => Names.Concat(Prefixes.Select(p => p + "*")).Distinct().OrderBy(x => x, StringComparer.Ordinal);
}

public static class EditorIdPrefix
{
    public const string Check = "editorid-prefix";

    /// <summary>The file --log must not write over (Log.ToFile's keep list): the exceptions file, when one was named.</summary>
    public static (string Path, string What)[] KeepFromLog(EditorIdExceptions? ex) =>
        ex == null ? [] : [(ex.Path, "the --editorid-exceptions file")];

    /// <summary>Reads an exceptions file; null and an error message (with the fix) when it can't be read.</summary>
    public static EditorIdExceptions? Read(string path, out string error)
    {
        error = "";
        var full = System.IO.Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            error = $"can't use --editorid-exceptions {full}: {(Directory.Exists(full) ? "that is a folder, not a file" : "no such file")}. " +
                    "Give the text file that lists the EditorIDs that keep their names (a path with spaces needs quotes around it).";
            return null;
        }
        string text;
        try
        {
            var bytes = File.ReadAllBytes(full);
            // UTF-8 with or without a BOM; a byte that isn't UTF-8 is refused rather than guessed
            text = new UTF8Encoding(false, true).GetString(bytes.AsSpan(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0));
        }
        catch (DecoderFallbackException)
        {
            error = $"can't use --editorid-exceptions {full}: it isn't UTF-8 text. Save it as UTF-8 and run again.";
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = $"can't read --editorid-exceptions {full}: {e.Message} Close any program that has it open and try again.";
            return null;
        }
        return Parse(full, text);
    }

    /// <summary>The lines of an exceptions file: # starts a comment anywhere, a line ending in * is a prefix.</summary>
    public static EditorIdExceptions Parse(string path, string text)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var prefixes = new List<string>();
        foreach (var raw in text.Split(["\r\n", "\r", "\n"], StringSplitOptions.None))
        {
            var ln = raw;
            var hash = ln.IndexOf('#');
            if (hash >= 0) ln = ln[..hash];
            ln = ln.Trim();
            if (ln.EndsWith('*')) { if (!prefixes.Contains(ln[..^1])) prefixes.Add(ln[..^1]); }
            else if (ln.Length > 0) names.Add(ln);
        }
        return new EditorIdExceptions(path, names, prefixes);
    }

    /// <summary>The counts the summary line gives.</summary>
    public sealed record Counts(int Own, int WithPrefix, int Excepted, int ToRename, int NoEditorId);

    /// <summary>Checks the plugin's new records. own = (EditorID or null, display name); one ERROR per record to
    /// rename, and (when reportUnused) one WARNING per exceptions line that matched nothing. used gets the lines that
    /// matched (as Lines spells them), so a run over several plugins can report the unused ones once.</summary>
    public static Counts Run(IEnumerable<(string? EditorId, string Name)> own, string prefix, EditorIdExceptions? ex,
        Action<string, string, string> add, HashSet<string> used, bool reportUnused)
    {
        int n = 0, ok = 0, excepted = 0, bad = 0, none = 0;
        foreach (var (edid, name) in own)
        {
            n++;
            if (string.IsNullOrEmpty(edid)) { none++; continue; }
            if (edid.StartsWith(prefix, StringComparison.Ordinal)) { ok++; continue; }
            string? hit = ex == null ? null
                : ex.Names.Contains(edid) ? edid
                : ex.Prefixes.FirstOrDefault(p => edid.StartsWith(p, StringComparison.Ordinal)) is { } p ? p + "*" : null;
            if (hit != null) { excepted++; used.Add(hit); continue; }
            bad++;
            add("ERROR", "editorid-prefix", $"{name}: new record whose EditorID doesn't start with {prefix}: rename it, or list it in " +
                                (ex != null ? $"the exceptions file ({System.IO.Path.GetFileName(ex.Path)})" : "an --editorid-exceptions file") +
                                " if another author made it");
        }
        if (reportUnused && ex != null)
            foreach (var line in ex.Lines.Where(l => !used.Contains(l)))
                add("WARNING", "editorid-prefix", Unused(ex, line));
        return new Counts(n, ok, excepted, bad, none);
    }

    public static string Unused(EditorIdExceptions ex, string line, string who = "the plugin adds") =>
        $"{System.IO.Path.GetFileName(ex.Path)}: {line} matches no record {who}; remove the line";

    /// <summary>The one summary line (check prints it before RESULT; release makes it a NOTE).</summary>
    public static string Summary(Counts c, string prefix, EditorIdExceptions? ex) =>
        $"{Check}: {c.WithPrefix} of {c.Own} new records start with {prefix}; {c.Excepted} excepted " +
        $"({(ex != null ? System.IO.Path.GetFileName(ex.Path) : "no exceptions file")}), {c.ToRename} to rename, {c.NoEditorId} without an EditorID";

    /// <summary>A prefix the option takes: not empty, no spaces or control characters (an EditorID holds neither).</summary>
    public static string? BadPrefix(string p, string option = "--editorid-prefix") =>
        p.Length == 0 ? $"{option} needs the prefix every new record's EditorID starts with, for example: {option} Abc"
        : p.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ? $"{option} takes a prefix with no spaces or control characters, not \"{SafeText.OneLine(p)}\""
        : null;
}
