// The files that ship (src, data and NOTICE) don't name the other
// plugin editor (user, 2026-12-27). Only the credit stays: its paragraphs in NOTICE and one line in
// the header of each of the two tables made from its files. data\gen is left out: the generator there has to name the
// files it reads, and it isn't needed at run time.
using System.Text.RegularExpressions;
using Xunit;

namespace SfModCheck.Tests;

public class ShippedWordTests
{
    static readonly Regex Word = new("xedit|sf1edit|tes[45]edit|fo4edit|sseedit", RegexOptions.IgnoreCase);

    static readonly string[] Tables = ["data/engine-forms.txt", "data/field-priorities.txt"];

    /// <summary>The paragraphs of NOTICE that give the credit: one for each table, and one for what src takes.</summary>
    static readonly string[] NoticeCredits = [.. Tables, "Names, type lists and record layouts in src"];

    [Fact]
    public void Shipped_files_do_not_name_the_other_editor()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src", "Hints.cs"))) root = root.Parent;
        Assert.True(root != null, "src\\Hints.cs not found above " + AppContext.BaseDirectory);

        var files = new[] { "src", "data" }
            .SelectMany(d => Directory.GetFiles(Path.Combine(root!.FullName, d), "*", SearchOption.AllDirectories))
            .Select(f => Path.GetRelativePath(root!.FullName, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("src/bin/") && !f.StartsWith("src/obj/") && !f.StartsWith("data/gen/"))
            .Append("NOTICE").ToList();
        Assert.Contains("src/Hints.cs", files);

        var found = new List<string>();
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(Path.Combine(root!.FullName, file));
            var paragraph = "";   // NOTICE: the last line that starts at the margin names what the indented ones are about
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length > 0 && !char.IsWhiteSpace(lines[i][0])) paragraph = lines[i].Trim();
                if (!Word.IsMatch(lines[i])) continue;
                var credit = file == "NOTICE" ? NoticeCredits.Contains(paragraph)
                    : Tables.Contains(file) && lines[i].StartsWith("# ") && lines[i].EndsWith("MPL-2.0; see NOTICE.");
                if (!credit) found.Add($"{file}:{i + 1}: {lines[i].Trim()}");
            }
        }
        Assert.True(found.Count == 0, $"{found.Count} line(s) of the shipped files name it:\n" + string.Join("\n", found));
    }
}
