// patch --choices (0.41.0): a text file with the choices a person made for a patch, so that every run uses them.
//
// A line is one of these three, and nothing else is read:
//   <FormKey>=<plugin>            the plugin's value for every Choice field of the record, as --pick has it
//   <FormKey>:<Field>=<plugin>    the plugin's value for that field, as --pick has it
//   <FormKey>=leave-alone         the record stays out of the patch
// The FormKey is 6 hex digits, a colon and the file name of the plugin the record comes from; the field is letters, digits and _; a
// plugin's name ends in .esm, .esp or .esl. After that, white space and "#" start a comment. Blank lines and lines that start with "#"
// are skipped. Any other line stops the run, and so do two lines that decide the same thing, so no choice is lost without a word.
//
// A --pick wins over the file: a field --pick over the line for that field, a whole-record --pick over every line for that record, and
// both over the record's leave-alone.
using System.Text.RegularExpressions;
using BuildKit;
using Mutagen.Bethesda.Plugins;
using Pick = SfModCheck.PatchCommand.Pick;

namespace SfModCheck;

/// <summary>A --pick or a line that did nothing. Source: "--pick" or the file's name and the line.</summary>
public sealed record UnusedChoice(string Source, string Line, string Why);

public sealed partial class PatchChoices
{
    public const string LeaveAloneWord = "leave-alone";
    const string Form = "A line is <FormKey>=<plugin>, <FormKey>:<Field>=<plugin> or <FormKey>=" + LeaveAloneWord + ", for example 064F3C:Starfield.esm:Value=ModA.esm. " +
        "It is the part after --pick in the patch report, and " + PatchDecisions.FileName + " has a line for every value that the patch didn't take. A # starts a comment.";

    [GeneratedRegex(@"^(?<record>[0-9A-F]{6}:[^:=]+?\.es[mpl])(:(?<field>[A-Z0-9_]+))?\s*=\s*(?<value>" + LeaveAloneWord + @"|[^:=]+?\.es[mpl])(\s+#.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GoodLine { get; }

    public List<Pick> Picks { get; } = new();
    /// <summary>The records to leave alone, each with the line that says so ("choices.txt line 4").</summary>
    public Dictionary<FormKey, string> LeaveAlone { get; } = new();

    /// <summary>One line without the space around it: a pick, a record to leave alone (a pick with no plugin), or null when it isn't a good line.</summary>
    internal static Pick? Parse(string line, string source)
    {
        if (GoodLine.Match(line) is not { Success: true } m || !FormKey.TryFactory(m.Groups["record"].Value, out var record)) return null;
        var (field, value) = (m.Groups["field"] is { Success: true } f ? f.Value : null, m.Groups["value"].Value);
        if (value.Equals(LeaveAloneWord, StringComparison.OrdinalIgnoreCase)) return field is null ? new(record, null, "") { Source = source } : null;
        return GameData.IsPlainPluginName(value) ? new(record, field, value) { Source = source } : null;
    }

    /// <summary>Reads the file into this. Returns the message when it can't be read or a line in it can't be used.</summary>
    public string? Read(string full)
    {
        string[] lines;
        try { lines = File.ReadAllLines(full); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return File.Exists(full) || Directory.Exists(full)
                ? $"can't read --choices {SafeText.OneLine(full)}: {SafeText.OneLine(e.Message)} Give a text file with one choice on each line."
                : $"can't use --choices {SafeText.OneLine(full)}: no such file. A path with spaces needs quotes around it.";
        }
        var at = new Dictionary<FormKey, List<(string? Field, int Line)>>();
        for (int i = 0; i < lines.Length; i++)
        {
            var text = lines[i].Trim();
            if (text.Length == 0 || text.StartsWith('#')) continue;
            var source = $"{SafeText.OneLine(Path.GetFileName(full))} line {i + 1}";
            if (Parse(text, source) is not { } pick) return $"{source}: \"{SafeText.OneLine(text)}\" can't be read. {Form}";
            var alone = pick.Plugin.Length == 0;
            if (!at.TryGetValue(pick.FormKey, out var before)) at[pick.FormKey] = before = new();
            var whole = alone || LeaveAlone.ContainsKey(pick.FormKey);
            foreach (var b in before)
                if (whole || string.Equals(b.Field, pick.Field, StringComparison.OrdinalIgnoreCase))
                    return $"{source}: line {b.Line} already decides {pick.Target}{(whole ? $", and a record with {LeaveAloneWord} can have no other line" : "")}. Keep one of the two lines.";
            before.Add((pick.Field, i + 1));
            if (alone) LeaveAlone.Add(pick.FormKey, source);
            else Picks.Add(pick);
        }
        return null;
    }

    /// <summary>Takes out the lines that a --pick on the command line decides (the rule at the top) and returns them.</summary>
    public List<UnusedChoice> GiveWay(IEnumerable<Pick> typed)
    {
        var gone = new List<UnusedChoice>();
        foreach (var by in typed)
        {
            foreach (var pk in Picks.Where(pk => pk.FormKey == by.FormKey && (by.Field is null || string.Equals(pk.Field, by.Field, StringComparison.OrdinalIgnoreCase))).ToList())
            {
                Picks.Remove(pk);
                // the same choice twice needs no word
                if (pk.Field != by.Field || !pk.Plugin.Equals(by.Plugin, StringComparison.OrdinalIgnoreCase)) gone.Add(new(pk.Source!, pk.Text, $"{by.Label} wins over the file"));
            }
            if (LeaveAlone.Remove(by.FormKey, out var source)) gone.Add(new(source, LeaveAloneLine(by.FormKey), $"{by.Label} wins over the file"));
        }
        return gone;
    }

    /// <summary>Takes out the lines that name a plugin that isn't in the load order (a mod removed since the file was written) and returns them.</summary>
    public List<UnusedChoice> LeaveOutInactive(Func<string, bool> isActive)
    {
        var gone = Picks.Where(pk => !isActive(pk.Plugin)).ToList();
        Picks.RemoveAll(gone.Contains);
        return gone.Select(pk => new UnusedChoice(pk.Source!, pk.Text, $"{pk.Plugin} isn't active in the load order")).ToList();
    }

    public static string LeaveAloneLine(FormKey record) => $"{record}={LeaveAloneWord}";
}
