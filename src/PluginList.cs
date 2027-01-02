// Several plugins in one run of check and skips (0.44.0): the plugins named on the command line, then those of a --plugins-from file.
// Each one gets a heading and then what its own run prints, byte for byte; one RESULT line for all ends the run. The exit code is
// the worst one, and a plugin that can't be read doesn't stop the others. SharedReads.cs is what they share.
// One thing of a plugin's own run is left to the end of the list: which entries of a file for all of them are unused (SharedEntries).
using System.Diagnostics;
using System.Text;

namespace SfModCheck;

/// <summary>The entries of a file that is for every plugin of a list (--editorid-exceptions, --answers), and which of them a plugin used. An entry that one
/// plugin doesn't use may be another's, so the list says at its end which are unused, and no plugin's own run does.</summary>
public sealed class SharedEntries<T>(IReadOnlyList<T> all)
{
    readonly HashSet<T> used = [];
    int read;

    public IReadOnlyList<T> All => all;

    /// <summary>One more plugin was read, and it used these.</summary>
    public void Read(IEnumerable<T> entries)
    {
        used.UnionWith(entries);
        read++;
    }

    /// <summary>What no plugin used. Empty when no plugin was read: then nothing is known.</summary>
    public List<T> Unused => read == 0 ? [] : [.. all.Where(x => !used.Contains(x))];

    /// <summary>What is true of the unused entries when one of the plugins couldn't be read, or null when all were: only then are they needed by none.</summary>
    /// <param name="what">the file's name, and the words for an entry, an input and its reading: "line", "plugin", "checked"</param>
    public string? MayBeNeeded(int inputs, (string File, string Entry, string One, string Read) what)
    {
        if (read == inputs || Unused.Count is not (> 0 and var n)) return null;
        var it = n == 1 ? "it" : "them";
        return $"{SafeText.OneLine(what.File)}: {n} of its {RecipeCommand.Count(all.Count, what.Entry)} {(n == 1 ? "was" : "were")} used by no {what.One} that could be {what.Read}. " +
               $"{inputs - read} of {RecipeCommand.Count(inputs, what.One)} couldn't be {what.Read} and may need {it}, so don't remove {it} yet.";
    }
}

public static class PluginList
{
    /// <summary>Why a command stops when Read gives an error, for its RESULT line.</summary>
    public const string CantUse = "the --plugins-from file can't be used; see the message above";

    /// <summary>Reads --plugins-from of a command line: given once, and Read later, when all the arguments are known.</summary>
    /// <param name="have">the file as far as it is known</param>
    public static void Option(OptionReader reader, Func<string?> have, Action<string> take) => reader.Value(CommonOptions.PluginsFrom.Name, v =>
    {
        if (have() != null) return new($"give {CommonOptions.PluginsFrom.Name} once.");
        take(v);
        return null;
    });

    /// <summary>The paths of a --plugins-from file, one on each line. Blank lines and lines that start with # are left out, and quote marks
    /// around a path are taken off, as Windows copies a path with them. Null with the error when it can't be read, isn't UTF-8 (or UTF-16 with its
    /// mark), has an option in it or names nothing.</summary>
    public static List<string>? Read(string file, out string? error)
    {
        error = null;
        var name = $"{CommonOptions.PluginsFrom.Name} {SafeText.OneLine(file)}";
        string text;
        try { text = Text(File.ReadAllBytes(file)); }
        catch (DecoderFallbackException)
        {
            error = $"can't use {name}: it isn't UTF-8 text. Save it as UTF-8 and run again.";
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = $"can't read {name}: {SafeText.OneLine(e.Message)} Give a text file with one plugin on each line.";
            return null;
        }
        var all = new List<string>();
        var number = 0;
        foreach (var line in text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None))
        {
            number++;
            var path = line.Trim();
            if (path.StartsWith('#')) continue;
            if (path.Length >= 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1];
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (path.StartsWith("--"))
            {
                var shown = SafeText.OneLine(path);
                error = $"can't use {name}, line {number}: {shown} is an option, not a path. Give options on the command line. For a file with such a name, write .{Path.DirectorySeparatorChar}{shown}";
                return null;
            }
            all.Add(path);
        }
        if (all.Count > 0) return all;
        error = $"{name} names no plugin (only blank and # lines). Put one path on each line.";
        return null;
    }

    /// <summary>The text of a list file. A byte that isn't the encoding's is an error, not guessed, and so is a zero (UTF-16 without its mark).</summary>
    static string Text(byte[] bytes)
    {
        var text = bytes switch
        {
            [0xFF, 0xFE, ..] => new UnicodeEncoding(false, false, true).GetString(bytes.AsSpan(2)),
            [0xFE, 0xFF, ..] => new UnicodeEncoding(true, false, true).GetString(bytes.AsSpan(2)),
            [0xEF, 0xBB, 0xBF, ..] => new UTF8Encoding(false, true).GetString(bytes.AsSpan(3)),
            _ => new UTF8Encoding(false, true).GetString(bytes),
        };
        return text.Contains('\0') ? throw new DecoderFallbackException() : text;
    }

    /// <summary>What the command calls one input, and its words in the RESULT line for exit codes 0, 1 and 2.</summary>
    public sealed record Words(string One, string Ok, string OkEach, string Attention, string AttentionEach, string Failed);

    /// <summary>Runs one input after the other and returns the worst exit code.</summary>
    /// <param name="run">prints what the input's own run prints, and returns its exit code</param>
    /// <param name="atEnd">prints what is true of the list as a whole, and returns what the last RESULT line says of it, or ""</param>
    /// <param name="json">the objects of the runs, which then print nothing: they go into one JSON list, with no heading and no RESULT line</param>
    public static int Run(IReadOnlyList<string> inputs, Words words, Func<string, int> run, Func<string> atEnd, Func<IEnumerable<string>>? json = null)
    {
        var sw = Stopwatch.StartNew();
        using var shared = SharedReads.Start();
        var codes = new List<int>();
        foreach (var input in inputs)
        {
            if (json == null) Console.WriteLine($"{words.One.ToUpperInvariant()} {codes.Count + 1} of {inputs.Count}: {SafeText.OneLine(input)}");
            Log.Write($"{words.One} {codes.Count + 1} of {inputs.Count}: {input}");
            Conflict.PartialQuest.SaidNothing();
            codes.Add(run(input));
            if (Log.On) Log.Write($"memory after {words.One} {codes.Count}: {GC.GetTotalMemory(false) / 1e9:F2} GB managed, {Environment.WorkingSet / 1e9:F2} GB in all; kept of the game: {shared.Kept}");
        }
        if (json != null)
        {
            var before = "[";
            foreach (var text in json())
            {
                Console.WriteLine(before);
                Console.WriteLine(text);
                before = ",";
            }
            Console.WriteLine("]");
            return codes.Max();
        }
        var more = atEnd();
        int Of(int code) => codes.Count(c => c == code);
        var each = string.Join(", ", new[] { (Of(0), words.OkEach), (Of(1), words.AttentionEach) }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}"));
        var all = RecipeCommand.Count(codes.Count, words.One);
        var result = codes.Max() switch
        {
            0 => $"{words.Ok}, {all}",
            1 => $"{words.Attention}, {all}",
            _ => $"{words.Failed} {Of(2)} of {all}",
        };
        Console.WriteLine($"RESULT: {result}{(each.Length > 0 ? ": " + each : "")}{more} ({sw.Elapsed.TotalSeconds:F1} s)");
        return codes.Max();
    }
}
