// What find and diff leave out of a long list or value, and how to see it (0.37.1). --max 0 lifts the limits. They stay where the
// text is made (FindTree, FindCommand, FindWhere, FindVersions, TriageDetail for diff, RenameDiff). Short by design, also with --max 0: the previews
// of --layout, the nested calls of --stage-effects, the lines quoted by --stage-checks, bytes and lists inside a value in find's fields
// (FindCommand.Value), and what is deep in a value in diff and --versions (FieldCompare.Dump). The help says so.
namespace SfModCheck;

/// <summary>The cutting of one record's output. all: --max 0, nothing is cut.</summary>
internal sealed class CutShort(bool all = false, string shows = CutShort.MaxShows)
{
    public const string MaxShows = "--max 0 shows";
    /// <summary>With --from, which doesn't go with --max.</summary>
    public const string AloneShows = "looking the record up alone with --max 0 shows";

    public bool All => all;
    /// <summary>How to see what was left out: "--max 0 shows", before "them all" or "them in full".</summary>
    public string Shows => shows;
    /// <summary>For a compare (0.43.0): the tree shows a share in full, and its nodes keep their values.</summary>
    public bool Exact { get; init; }
    /// <summary>The values cut short so far.</summary>
    public int Values { get; private set; }

    public CutShort Fresh() => new(all, shows) { Exact = Exact };

    /// <summary>A text of at most max characters, then how many more it has.</summary>
    public string Text(string s, int max) => Cut(s, max, "");

    /// <summary>The same for a text that ends in a note, which stays whole.</summary>
    public string Text(string s, int max, string note) => Cut(s[..^note.Length], max, "") + note;

    /// <summary>The same for a text in quotes.</summary>
    public string Quoted(string s, int max) => "\"" + (all || s.Length <= max ? s + "\"" : Cut(s, max, "\""));

    /// <summary>The end of a value that ItmFields cut (its bytes), which Text counts.</summary>
    public const string MoreBytes = " more bytes)";

    string Cut(string s, int max, string end)
    {
        if (all) return s;
        if (s.Length <= max)
        {
            if (s.EndsWith(MoreBytes, StringComparison.Ordinal)) Values++;
            return s;
        }
        Values++;
        int keep = char.IsHighSurrogate(s[max - 1]) ? max - 1 : max;
        return $"{s[..keep]}...{end} ({s.Length - keep:N0} more character{(s.Length - keep == 1 ? "" : "s")})";
    }

    /// <summary>Counts a value that its own text says is cut (bytes, a value too deep to show).</summary>
    public void Count() => Values++;

    /// <summary>The note under a text report that cut a value.</summary>
    public string Note => $"note: long values are cut short (\"...\"); {shows} them in full";
}
