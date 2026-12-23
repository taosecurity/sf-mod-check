// How a text report lists records (copy and edit, 0.37.0): each on its own line, or counted when there are many.
using System.Text;

namespace SfModCheck;

static class LongList
{
    /// <summary>The most records a list names one by one.</summary>
    public const int Listed = 20;

    /// <summary>One line for each record, or, for more than Listed of them, one for each group with a few names, the largest first. The log
    /// then gets the full lines.</summary>
    public static void Write<T>(StringBuilder sb, string command, IReadOnlyList<T> records, Func<T, string> line, Func<T, string> group, Func<string, List<T>, string> summary, Func<T, string> shown)
    {
        if (records.Count <= Listed)
        {
            foreach (var r in records) sb.AppendLine(line(r));
            return;
        }
        foreach (var r in records) Log.Write($"{command}: {line(r)}");
        var groups = records.GroupBy(group).Select(g => (g.Key, Records: g.ToList())).OrderByDescending(g => g.Records.Count).ToList();
        foreach (var (key, some) in groups.Take(Listed))
            sb.AppendLine($"{summary(key, some)}: {string.Join(", ", some.Take(3).Select(shown))}{(some.Count > 3 ? $" and {some.Count - 3} more" : "")}");
        if (groups.Skip(Listed).Sum(g => g.Records.Count) is > 0 and var rest) sb.AppendLine($"  and {rest} more of other kinds");
        sb.AppendLine("  (--json or --log names every one)");
    }
}
