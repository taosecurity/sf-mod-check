// The texts that the program can print, read from src\*.cs (0.44.0), for AdvisedCommandTests. A text is a string literal with what is
// joined to it by "+". What stands in {} or between two literals is put in when it is a constant or an option's Name; of
// "a ? b : c" both texts are made, one in each reading; anything else becomes Unknown, one word.
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace SfModCheck.Tests;

sealed class SourceTexts
{
    /// <summary>What stands for a value that is known only when the program runs.</summary>
    public const string Unknown = "Any_1";

    public sealed record Text(string File, int Line, string Said);

    static readonly Dictionary<string, string> constants = Constants();
    readonly string file, source;
    readonly int[] lines;   // where each line starts
    readonly string[] own;
    readonly List<Text> found = [];
    bool first;

    SourceTexts(string path)
    {
        (file, source) = (Path.GetFileName(path), System.IO.File.ReadAllText(path).ReplaceLineEndings("\n"));
        lines = [0, .. Enumerable.Range(0, source.Length).Where(i => source[i] == '\n').Select(i => i + 1)];
        own = [.. Regex.Matches(source, @"\b(?:class|record|struct) (\w+)").Select(m => m.Groups[1].Value)];
    }

    public static List<Text> All()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(Path.Combine(dir.FullName, "src", "Program.cs"))) dir = dir.Parent;
        Assert.True(dir != null, "src\\Program.cs not found above " + AppContext.BaseDirectory);
        return Directory.GetFiles(Path.Combine(dir!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(Path.GetRelativePath(dir.FullName, f), @"^src[\\/](bin|obj)[\\/]")).SelectMany(Of).ToList();
    }

    static List<Text> Of(string path)
    {
        var s = new SourceTexts(path);
        foreach (var way in new[] { true, false })
        {
            s.first = way;
            s.Scan(s.source, 0);
        }
        return s.found.Distinct().ToList();
    }

    /// <summary>The string constants of the program, by "Class.Name", and the names of its options ("CommonOptions.Data.Name").</summary>
    static Dictionary<string, string> Constants()
    {
        var all = new Dictionary<string, string>();
        foreach (var type in typeof(CommandTable).Assembly.GetTypes())
            foreach (var f in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                if (f.IsLiteral && f.FieldType == typeof(string)) all.TryAdd($"{type.Name}.{f.Name}", (string)f.GetRawConstantValue()!);
                else if (f.FieldType == typeof(Param)) all.TryAdd($"{type.Name}.{f.Name}.Name", ((Param)f.GetValue(null)!).Name);
        return all;
    }

    /// <summary>Finds the texts of a piece of code, those inside the {} of others too.</summary>
    /// <param name="at">where the piece starts in the file</param>
    void Scan(string code, int at)
    {
        for (var i = 0; i < code.Length;)
        {
            if (Skip(code, ref i)) continue;
            if (!Literal(code, i)) { i++; continue; }
            var start = i;
            var said = new StringBuilder();
            while (true)
            {
                said.Append(Read(code, ref i, at));
                var next = i;
                Blank(code, ref next);
                if (next >= code.Length || code[next] != '+' || code[next + 1] == '=') break;
                next++;
                Blank(code, ref next);
                i = next;
                if (Literal(code, i)) continue;
                said.Append(Value(Operand(code, ref i)));
                Blank(code, ref i);
                while (i < code.Length && code[i] == '+')
                {
                    i++;
                    Blank(code, ref i);
                    if (Literal(code, i)) goto more;
                    said.Append(Value(Operand(code, ref i)));
                    Blank(code, ref i);
                }
                break;
                more: ;
            }
            var line = Array.BinarySearch(lines, at + start);
            found.Add(new(file, line >= 0 ? line + 1 : ~line, said.ToString()));
        }
    }

    static bool Literal(string s, int i) => i < s.Length && (s[i] == '"' || s[i] is '$' or '@' && Regex.IsMatch(s[i..Math.Min(s.Length, i + 4)], "^[$@]+\""));

    /// <summary>Passes a comment or a character.</summary>
    static bool Skip(string s, ref int i)
    {
        if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/') { i = s.IndexOf('\n', i) is var end and >= 0 ? end : s.Length; return true; }
        if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*') { i = s.IndexOf("*/", i, StringComparison.Ordinal) + 2; return true; }
        if (s[i] != '\'' || Regex.Match(s[i..Math.Min(s.Length, i + 12)], @"^'(\\.[0-9a-fA-F]*|[^\\])'") is not { Success: true } c) return false;
        i += c.Length;
        return true;
    }

    static void Blank(string s, ref int i)
    {
        while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == '/' && Skip(s, ref i))) if (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    /// <summary>One literal, from i to after its last quote mark.</summary>
    /// <param name="at">where s starts in the file, to find the texts inside the {} of the literal too</param>
    string Read(string s, ref int i, int? at = null)
    {
        var start = i;
        while (s[i] != '"') i++;
        var (dollars, verbatim) = (s[start..i].Count(c => c == '$'), s[start..i].Contains('@'));
        var marks = 0;
        while (i + marks < s.Length && s[i + marks] == '"') marks++;
        var raw = marks >= 3;
        if (!raw && marks == 2 && !verbatim) { i += 2; return ""; }
        i += raw ? marks : 1;
        var said = new StringBuilder();
        while (true)
        {
            if (raw ? string.CompareOrdinal(s, i, new string('"', marks), 0, marks) == 0 : s[i] == '"')
            {
                if (verbatim && i + 1 < s.Length && s[i + 1] == '"') { said.Append('"'); i += 2; continue; }
                i += raw ? marks : 1;
                return said.ToString();
            }
            if (!raw && !verbatim && s[i] == '\\')
            {
                i++;
                if (s[i] is 'u' or 'x') { said.Append('?'); i += 5; continue; }
                said.Append(s[i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', var c => c });
                i++;
                continue;
            }
            var braces = Math.Max(1, raw ? dollars : 1);
            if (dollars > 0 && s[i] is '{' or '}' && !raw && i + 1 < s.Length && s[i + 1] == s[i] && dollars > 0) { said.Append(s[i]); i += 2; continue; }
            if (dollars > 0 && s[i] == '{' && string.CompareOrdinal(s, i, new string('{', braces), 0, braces) == 0)
            {
                i += braces;
                var from = i;
                Inside(s, ref i, '}');
                var hole = s[from..i];
                if (at is { } offset) Scan(hole, offset + from);
                said.Append(Value(hole));
                i += braces;
                continue;
            }
            said.Append(s[i++]);
        }
    }

    /// <summary>Moves to the character that closes what i is in.</summary>
    void Inside(string s, ref int i, char close)
    {
        for (var depth = 0; i < s.Length;)
        {
            if (Skip(s, ref i)) continue;
            if (Literal(s, i)) { Read(s, ref i); continue; }
            if (s[i] is '(' or '[' or '{') depth++;
            else if (depth == 0 && s[i] == close) return;
            else if (s[i] is ')' or ']' or '}') depth--;
            i++;
        }
    }

    /// <summary>What stands after a "+": a name with its calls, or something in parentheses.</summary>
    string Operand(string s, ref int i)
    {
        var start = i;
        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '.' or '(' or '[' or '!'))
            if (s[i] is '(' or '[') { var close = s[i] == '(' ? ')' : ']'; i++; Inside(s, ref i, close); i++; }
            else i++;
        return s[start..i];
    }

    string Value(string code)
    {
        code = code.Trim();
        while (code.StartsWith('('))
        {
            var end = 1;
            Inside(code, ref end, ')');
            if (end != code.Length - 1) break;
            code = code[1..^1].Trim();
        }
        if (Split(code, '?') is { } test && Split(code[(test + 1)..], ':') is { } other)
            return Value(first ? code[(test + 1)..][..other] : code[(test + 1)..][(other + 1)..]);
        if (Split(code, '+') is { } plus) return Value(code[..plus]) + Value(code[(plus + 1)..]);
        if (Literal(code, 0))
        {
            var i = 0;
            var said = Read(code, ref i);
            return i == code.Length ? said : Unknown;
        }
        return constants.GetValueOrDefault(code) ?? own.Select(c => constants.GetValueOrDefault($"{c}.{code}")).FirstOrDefault(v => v != null) ?? Unknown;
    }

    /// <summary>Where the first such character stands that isn't inside something; a "?" only as the one of "a ? b : c".</summary>
    int? Split(string s, char at)
    {
        var (depth, tests) = (0, 0);
        for (var i = 0; i < s.Length;)
        {
            if (Skip(s, ref i)) continue;
            if (Literal(s, i)) { Read(s, ref i); continue; }
            var c = s[i];
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') depth--;
            else if (depth == 0)
            {
                var test = c == '?' && i + 1 < s.Length && char.IsWhiteSpace(s[i + 1]) && (i == 0 || s[i - 1] != '?');
                if (c == at && (at != '?' || test) && tests == 0) return i;
                if (at == ':' && test) tests++;
                else if (at == ':' && c == ':') tests--;
            }
            i++;
        }
        return null;
    }
}
