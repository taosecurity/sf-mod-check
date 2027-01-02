// The document test (rule T1; 0.41.0): README.md and AGENTS.md name the commands, options and exit codes of the command table, and no others.
// Problems reads one document. ExeTests.Every_option_is_in_the_usage_readme_and_agents runs it on both, DocumentsTests on made-up ones.
//
// Only these forms count, so that a sentence can't name an option by accident:
//   command line    a line of a code block (indented by 4 or more, from the text of its list item when it is in one) that starts with
//                   "sf-mod-check <command>", with the lines right under it that are indented further. It names its command, and every --option on
//                   it is one of that command. A text in quotes on it doesn't count (a recipe line has one). The other lines of a code block, such
//                   as an example's output, name nothing.
//   code            a text between backticks. One that starts with a command ("edit --remove", "sf-mod-check edit --remove") names options of
//                   that command. Any other names options of the command that its part is about.
//   part            a heading, a numbered task or a bullet that starts with bold words, up to the next one. It is about the command that its heading
//                   has in code, that its bold words name ("`check`", "check input", "Exit codes (`check`)"), or that its first command line runs, else about the
//                   command of the ## section it is in. An option there that the command doesn't have can be another command's, so only one
//                   that no command has is a problem.
//   shared options  a table under "| Option | Commands that take it |": options in code, then the commands in code, or "every command", or "every
//                   command but" some. A row names all the commands that take its options, and no others.
//   exit code       in a part about the command: "exit 2", "exit code 2", or a list such as "Exit 0 = kept, 1 = not kept" or "Exit codes: 0 = ...".
//                   "Exit codes of `ba2 extract`: 0 = ..." names the command itself. Code doesn't count.
using System.Text.RegularExpressions;

namespace SfModCheck.Tests;

static class Documents
{
    /// <summary>Options that a document can name and the command table doesn't have: those of the program itself, of its build, and of dotnet.</summary>
    static readonly string[] Others = ["--help", "--version", "--add-source", "--learn-link-types", "--learn-conditions", "--learn-condition-functions", "--learn-required-fields"];
    const string Shared = "| Option | Commands that take it |", Every = "every command";

    /// <summary>What a document lacks of these commands, and what it names that they don't have; one line each.</summary>
    /// <remarks>What isn't built yet (NotBuilt) can be missing: a document names it when it works.</remarks>
    /// <param name="exitCodes">whether the document has to name every exit code</param>
    public static List<string> Problems(string file, string text, CommandSpec[] commands, bool exitCodes)
    {
        var problems = new List<string>();
        var command = string.Join("|", commands.Select(c => c.Name).OrderByDescending(n => n.Length).Select(Regex.Escape));
        var ran = new Regex($@"^(?<in> *)sf-mod-check(\.exe)? (?<c>{command})(?= |$)");
        var starts = new Regex($@"^(sf-mod-check(\.exe)? )?(?<c>{command})(?= |$)");
        var lead = new Regex($@"^- \*\*(`(sf-mod-check )?(?<c>{command})`|(?<c>{command}) (input|output|exit codes)|[^*]*\(`(?<c>{command})`\))");
        var specs = commands.ToDictionary(c => c.Name);
        var known = commands.SelectMany(c => c.Options).Select(o => o.Name).Concat(Others).ToHashSet();
        var named = commands.ToDictionary(c => c.Name, _ => new HashSet<string>());
        var codes = commands.ToDictionary(c => c.Name, _ => new HashSet<int>());
        var shown = new HashSet<string>();
        string? section = null;

        void Name(string? of, string code)
        {
            foreach (var option in Options(code))
                if (!known.Contains(option)) problems.Add($"{file} names {option}, which no command has: {code}");
                else if (of != null && specs[of].Option(option) == null && !Others.Contains(option)) problems.Add($"{file} gives {of} the option {option}, which it doesn't have: {code}");
                else if (of != null) named[of].Add(option);
        }

        foreach (var part in Parts(text))
        {
            var about = part[0].StartsWith('#') ? Spans(part[0]).Select(s => starts.Match(s)).FirstOrDefault(m => m.Success)?.Groups["c"].Value : Group(lead.Match(part[0]));
            var prose = new List<string>();
            var textAt = 0;
            for (var i = 0; i < part.Count; i++)
            {
                if (Indent(part[i]) == 0 && part[i].Length > 0) textAt = Regex.Match(part[i], @"^(- |[0-9]+[a-z]?\. )").Length;
                if (Indent(part[i]) < textAt + 4) { prose.Add(part[i]); continue; }
                if (Regex.Match(part[i], @"^ +sf-mod-check(?:\.exe)? ([a-z][a-z0-9-]*)(?= |$)") is { Success: true } any && !ran.IsMatch(part[i]) && !commands.Any(c => c.Name.StartsWith(any.Groups[1].Value + " ")))
                    problems.Add($"{file} runs {any.Groups[1].Value}, which isn't a command: {part[i].Trim()}");
                if (ran.Match(part[i]) is not { Success: true } line) continue;
                var all = part[i].Trim();
                while (i + 1 < part.Count && part[i + 1].Trim().Length > 0 && Indent(part[i + 1]) > line.Groups["in"].Length) all += " " + part[++i].Trim();
                shown.Add(line.Groups["c"].Value);
                about ??= line.Groups["c"].Value;
                Name(line.Groups["c"].Value, all);
            }
            if (part[0].StartsWith("## ")) section = about;
            about ??= section;

            foreach (var paragraph in Regex.Split(string.Join("\n", prose), @"\n\s*\n"))
            {
                if (paragraph.Contains(Shared)) { ReadShared(paragraph[(paragraph.IndexOf(Shared, StringComparison.Ordinal) + Shared.Length)..]); continue; }
                foreach (var code in Spans(paragraph))
                    if (starts.Match(code) is { Success: true } m) Name(m.Groups["c"].Value, code);
                    else if (!code.StartsWith("dotnet ")) NameAbout(code);
            }
            ReadExitCodes();

            void NameAbout(string code)
            {
                Name(null, code);
                if (about != null) named[about].UnionWith(Options(code).Where(o => specs[about].Option(o) != null));
            }

            void ReadExitCodes()
            {
                var flat = Regex.Replace(string.Join(" ", prose), " +", " ");
                foreach (Match m in Regex.Matches(flat, $@"\b[Ee]xits?( codes?)?( of `(?<of>{command})`| \(`({command})`\))?:?(\*\*)? (?<first>[0-9])\b(?<more>(`[^`]*`|[^`.]|\.(?! ))*)"))
                {
                    if ((m.Groups["of"].Success ? m.Groups["of"].Value : about) is not { } of) continue;
                    var list = Regex.Replace(m.Groups["more"].Value, "`[^`]*`", "``");
                    foreach (var code in Regex.Matches(list, "[,;] ([0-9])(?= (=|[A-Za-z]))").Select(x => x.Groups[1].Value).Prepend(m.Groups["first"].Value).Select(int.Parse))
                        if (specs[of].ExitCodes.Any(e => e.Code == code)) codes[of].Add(code);
                        else problems.Add($"{file} gives {of} the exit code {code}, which it doesn't have: {m.Value[..Math.Min(80, m.Length)]}");
                }
            }
        }

        foreach (var c in commands.Where(c => !c.NotBuilt))
        {
            if (!shown.Contains(c.Name)) problems.Add($"{file} has no command line of {c.Name}: a line of a code block that starts with \"sf-mod-check {c.Name}\"");
            foreach (var o in c.Options.Where(o => !o.NotBuilt && !named[c.Name].Contains(o.Name)))
                problems.Add($"{file} doesn't name {o.Name} of {c.Name}. Put it on a command line of {c.Name}, or in code as `{c.Name} {o.Name}`");
            if (exitCodes)
                foreach (var e in c.ExitCodes.Where(e => !codes[c.Name].Contains(e.Code)))
                    problems.Add($"{file} doesn't name exit code {e.Code} of {c.Name} ({e.Meaning}) Write \"Exit codes of `{c.Name}`: {string.Join(", ", c.ExitCodes.Select(x => $"{x.Code} = ..."))}\"");
        }
        return problems.Distinct().ToList();

        void ReadShared(string table)
        {
            foreach (var row in table.Split('\n').Where(l => l.StartsWith("| `")))
            {
                var cells = row.Split('|');
                var listed = Spans(cells[2]).ToHashSet();
                var words = Regex.Replace(cells[2], "`[^`]*`|,| and ", "").Trim();
                foreach (var unknown in listed.Where(c => !specs.ContainsKey(c))) problems.Add($"{file}: {unknown} isn't a command, in the row {row}");
                if (words is not ("" or Every or Every + " but")) { problems.Add($"{file}: \"{words}\" isn't read in the row {row}"); continue; }
                foreach (var option in Spans(cells[1]))
                {
                    Name(null, option);
                    foreach (var c in commands.Where(c => !c.NotBuilt))
                    {
                        var says = words.Length == 0 ? listed.Contains(c.Name) : !listed.Contains(c.Name);
                        if (says != (c.Option(option) != null)) problems.Add($"{file}: {c.Name} {(says ? "doesn't take" : "takes")} {option}, unlike the row of {option} under \"{Shared}\"");
                        else if (says) named[c.Name].Add(option);
                    }
                }
            }
        }
    }

    static string? Group(Match m) => m.Success ? m.Groups["c"].Value : null;
    static int Indent(string line) => line.Length - line.TrimStart().Length;
    static IEnumerable<string> Options(string code) => Regex.Matches(Regex.Replace(code, "\"[^\"]*\"", "\"\""), @"(?<![\w-])--[a-z][a-z0-9-]*").Select(m => m.Value);
    static IEnumerable<string> Spans(string text) => Regex.Matches(text, "`([^`]+)`").Select(m => Regex.Replace(m.Groups[1].Value, @"\s+", " "));

    static List<List<string>> Parts(string text)
    {
        var parts = new List<List<string>> { new() };
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (Regex.IsMatch(line, @"^(#+ |[0-9]+[a-z]?\. |- \*\*)") && parts[^1].Count > 0) parts.Add([]);
            parts[^1].Add(line);
        }
        return parts;
    }
}
