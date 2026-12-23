// The text lint (catalog M6-13): typos, title case and wording rules in the text players read. Read only.
// It judges the strings the text command lists (TextCommand.PluginText), so it sees what that command sees: every string
// of a new record, and only the changed strings of an override. A slip the master's own text already has is counted, not
// reported. The built-in rules know English only: text that looks like another language is counted as not judged by them.
// The rules file is the user's own: words and patterns to refuse, each with a message, and words to allow.
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>Rules: the built-in rules to run (null: TextLint.DefaultRules). RulesFile: the user's own words and patterns.
/// Fail: a finding is a failure, not a warning.</summary>
public sealed record TextLintSettings
{
    public string? RulesFile { get; init; }
    public IReadOnlyCollection<string>? Rules { get; init; }
    public bool Fail { get; init; }
}

public enum TextLintVerdict { Clean, Warnings, Failed, Incomplete, CannotRun }

/// <summary>One finding: Found is the part of the text the rule matched, Message says what to do about it.</summary>
public sealed record TextLintFinding(string Plugin, string Type, string FormKey, string? EditorId, string Field, string Rule, string Found, string Message, string Text, int At);

public sealed class TextLintResult
{
    public string? Problem;                       // why it could not run
    public bool Fail;
    public IReadOnlyList<string> Rules = [];      // the built-in rules that ran
    public int OwnRules;                          // the words and patterns of the rules file
    public int Strings, InMaster;
    public readonly List<TextLintFinding> Findings = new();
    public readonly Dictionary<string, int> OtherLanguage = new(StringComparer.Ordinal);   // plugin -> strings the built-in rules skipped
    public readonly List<string> NotChecked = new();
    public readonly List<string> Notes = new();

    public TextLintVerdict Verdict =>
        Problem != null ? TextLintVerdict.CannotRun
        : Findings.Count > 0 ? (Fail ? TextLintVerdict.Failed : TextLintVerdict.Warnings)
        : NotChecked.Count > 0 || OtherLanguage.Values.Sum() * 2 > Strings ?   // a few lines in another language are normal; a mostly unjudged mod isn't clean
           TextLintVerdict.Incomplete
        : TextLintVerdict.Clean;
}

public static class TextLint
{
    public const string Misspelling = "misspelling", DoubledWord = "doubled-word", SpaceBefore = "space-before-punctuation",
        Brackets = "brackets", MixedQuotes = "mixed-quotes", TitleCase = "title-case", OwnRule = "rules-file";

    public static readonly IReadOnlyList<string> AllRules = [Misspelling, DoubledWord, SpaceBefore, Brackets, MixedQuotes, TitleCase];
    // Title case is off by default: the game's own objectives use it too often (17 to 18% of Starfield.esm's, 2026-12-22).
    public static readonly IReadOnlyList<string> DefaultRules = [Misspelling, DoubledWord, SpaceBefore, Brackets, MixedQuotes];

    // Our own short list, written from memory for this tool: common slips that are no English word, British or American.
    static readonly Dictionary<string, string> Slips = new(StringComparer.OrdinalIgnoreCase)
    {
        ["abandonned"] = "abandoned", ["accomodate"] = "accommodate", ["accross"] = "across", ["acheive"] = "achieve", ["acheived"] = "achieved",
        ["acident"] = "accident", ["acording"] = "according", ["adress"] = "address", ["agressive"] = "aggressive", ["allready"] = "already",
        ["alot"] = "a lot", ["amature"] = "amateur", ["ammount"] = "amount", ["apparant"] = "apparent", ["appearence"] = "appearance",
        ["aproach"] = "approach", ["aquire"] = "acquire", ["aquired"] = "acquired", ["aquiring"] = "acquiring", ["arguement"] = "argument",
        ["assasin"] = "assassin", ["assasinate"] = "assassinate", ["attatch"] = "attach", ["attatched"] = "attached", ["avaliable"] = "available",
        ["availible"] = "available", ["basicly"] = "basically", ["beacuse"] = "because", ["becuase"] = "because", ["becasue"] = "because",
        ["begining"] = "beginning", ["beleive"] = "believe", ["beleived"] = "believed", ["benifit"] = "benefit", ["buisness"] = "business",
        ["calender"] = "calendar", ["catagory"] = "category", ["cemetary"] = "cemetery", ["collegue"] = "colleague", ["comming"] = "coming",
        ["commited"] = "committed", ["comittee"] = "committee", ["completly"] = "completely", ["concious"] = "conscious", ["condtion"] = "condition",
        ["definately"] = "definitely", ["definatly"] = "definitely", ["desparate"] = "desperate", ["destory"] = "destroy", ["destoryed"] = "destroyed",
        ["diffrent"] = "different", ["dissapear"] = "disappear", ["dissapeared"] = "disappeared", ["dissapoint"] = "disappoint",
        ["dissapointed"] = "disappointed", ["embarass"] = "embarrass", ["embarassing"] = "embarrassing", ["enviroment"] = "environment",
        ["equiptment"] = "equipment", ["equipement"] = "equipment", ["excercise"] = "exercise", ["existance"] = "existence", ["experiance"] = "experience",
        ["explaination"] = "explanation", ["familar"] = "familiar", ["finaly"] = "finally", ["foriegn"] = "foreign", ["foward"] = "forward",
        ["freind"] = "friend", ["freinds"] = "friends", ["futher"] = "further", ["garantee"] = "guarantee", ["gaurd"] = "guard", ["gaurds"] = "guards",
        ["goverment"] = "government", ["grammer"] = "grammar", ["happend"] = "happened", ["harrass"] = "harass", ["heigth"] = "height",
        ["humerous"] = "humorous", ["immediatly"] = "immediately", ["imediately"] = "immediately", ["independant"] = "independent",
        ["infomation"] = "information", ["intial"] = "initial", ["intresting"] = "interesting", ["knowlege"] = "knowledge", ["lenght"] = "length",
        ["libary"] = "library", ["liason"] = "liaison", ["maintainance"] = "maintenance",
        ["maintenence"] = "maintenance", ["manuever"] = "maneuver", ["millenium"] = "millennium", ["mispell"] = "misspell", ["neccessary"] = "necessary",
        ["necesary"] = "necessary", ["noticable"] = "noticeable", ["occassion"] = "occasion", ["occassionally"] = "occasionally", ["occured"] = "occurred",
        ["occuring"] = "occurring", ["occurence"] = "occurrence", ["oppurtunity"] = "opportunity", ["orignal"] = "original", ["paralell"] = "parallel",
        ["peice"] = "piece", ["peices"] = "pieces", ["persistant"] = "persistent", ["posession"] = "possession", ["possesion"] = "possession",
        ["prefered"] = "preferred", ["privelege"] = "privilege", ["priviledge"] = "privilege", ["probaly"] = "probably", ["probally"] = "probably",
        ["proccess"] = "process", ["recieve"] = "receive", ["recieved"] = "received", ["reciever"] = "receiver",
        ["recomend"] = "recommend", ["reccomend"] = "recommend", ["refered"] = "referred", ["relevent"] = "relevant", ["religous"] = "religious",
        ["rember"] = "remember", ["remeber"] = "remember", ["resistence"] = "resistance", ["resourse"] = "resource", ["resourses"] = "resources",
        ["rythm"] = "rhythm", ["saftey"] = "safety", ["sargeant"] = "sergeant", ["seperate"] = "separate", ["seperated"] = "separated",
        ["seperately"] = "separately", ["sheild"] = "shield", ["sheilds"] = "shields", ["sieze"] = "seize", ["siezed"] = "seized",
        ["similiar"] = "similar", ["sincerly"] = "sincerely", ["strenght"] = "strength", ["succesful"] = "successful", ["successfull"] = "successful",
        ["succesfully"] = "successfully", ["supress"] = "suppress", ["suprise"] = "surprise", ["suprised"] = "surprised", ["surveilance"] = "surveillance",
        ["teh"] = "the", ["temperture"] = "temperature", ["thier"] = "their", ["thiers"] = "theirs", ["threshhold"] = "threshold",
        ["tommorow"] = "tomorrow", ["tommorrow"] = "tomorrow", ["tounge"] = "tongue", ["transfered"] = "transferred", ["truely"] = "truly",
        ["unecessary"] = "unnecessary", ["unforseen"] = "unforeseen", ["unfortunatly"] = "unfortunately", ["untill"] = "until", ["usefull"] = "useful",
        ["vaccum"] = "vacuum", ["vehical"] = "vehicle", ["visable"] = "visible", ["wether"] = "whether", ["wich"] = "which", ["wierd"] = "weird",
        ["withdrawl"] = "withdrawal", ["wierdest"] = "weirdest", ["writen"] = "written", ["writting"] = "writing", ["yeild"] = "yield",
    };

    // Words English doubles on purpose.
    static readonly HashSet<string> MayDouble = new(StringComparer.OrdinalIgnoreCase)
        { "that", "had", "no", "yes", "very", "bye", "ha", "hey", "blah", "knock", "now", "there", "well", "so", "long", "many", "really", "go", "wait",
          "cough", "uh", "oh", "ho", "heh", "har", "la", "ta", "hi", "tsk", "hush", "pew", "aye", "yeah", "whoa", "okay", "move", "test" };

    static readonly HashSet<string> English = new(StringComparer.OrdinalIgnoreCase)
        { "the", "and", "you", "to", "of", "is", "that", "it", "for", "with", "this", "your", "have", "are", "not", "what", "be", "my", "was", "will" };

    // Common short words of German, French, Spanish, Italian, Portuguese and Polish that are no common English word ("con", "per" and "pour" are left out).
    static readonly HashSet<string> Foreign = new(StringComparer.OrdinalIgnoreCase)
    {
        "der", "und", "ist", "nicht", "das", "ein", "eine", "ich", "sie", "mit", "auf", "für", "wir", "zu",
        "le", "les", "des", "est", "une", "et", "vous", "dans", "avec", "pas", "je", "du", "sur",
        "el", "los", "las", "que", "una", "para", "por", "del", "es", "está", "al",
        "il", "di", "che", "non", "della", "sono", "gli",
        "não", "uma", "os", "um", "você", "da",
        "się", "nie", "jest", "na", "że", "jak",
    };

    const string W = @"\p{L}\p{M}\p{Nd}";
    const RegexOptions Rx = RegexOptions.CultureInvariant;
    static readonly Regex Tag = new(@"<[^<>\r\n]{1,300}>", Rx);
    static readonly Regex OpenTag = new(@"<(?:Alias|Global|Token|mag|dur)\b[^<>]*(?=<|\z)", Rx | RegexOptions.IgnoreCase);
    static readonly Regex Word = new($@"[\p{{L}}\p{{M}}][{W}]*(?:['’\-][{W}]+)*", Rx);
    static readonly Regex Plain = new(@"(?<![\p{L}\p{M}\p{Nd}])\p{L}+(?![\p{L}\p{M}\p{Nd}])", Rx);   // each part of "well-known", and "guard" in "guard's"
    static readonly Regex Doubled = new($@"(?<![{W}'’\-])(\p{{L}}[\p{{L}}'’]*)(?:[ \t\u00A0]+(\1))+(?![{W}'’\-])", Rx | RegexOptions.IgnoreCase);
    static readonly Regex SpacePunct = new(@"(?<=[^\s.,;:!?\-])[ \t\u00A0]+(?:[,;]+|[!?]+(?![\p{L}!?])|\.(?=[\s""”’')\]]|\z))", Rx);   // no colon: aligned lists ("Name : 5") are common
    static readonly Regex ListMark = new(@"(?<=^|\n)[ \t]*(?:[0-9]{1,3}|[A-Za-z]|[ivxIVX]{1,4})\.?\)", Rx);

    /// <summary>One line of the rules file.</summary>
    sealed record Own(Regex Rx, string Message, bool Masked);

    sealed class RuleSet
    {
        public readonly List<Own> Own = new();
        public readonly HashSet<string> Allow = new(StringComparer.OrdinalIgnoreCase);
        public RuleSet(IEnumerable<string>? allow = null) { if (allow != null) Allow.UnionWith(allow); }
        public bool Allows(string w) => Allow.Contains(w) || Allow.Contains(NameSet.Base(w));
    }

    /// <summary>The names the title-case rule keeps: whole names of every record, and the single words of the names of
    /// people, places and factions ("Speak to Sarah" when the record's name is "Sarah Morgan").</summary>
    internal sealed class NameSet
    {
        readonly HashSet<string> phrases = new(StringComparer.Ordinal), words = new(StringComparer.Ordinal);
        public int Longest { get; private set; }
        public int Count => phrases.Count;

        static readonly HashSet<string> WordTypes = new(StringComparer.Ordinal) { "NPC_", "LCTN", "FACT", "PNDT", "STDT", "CELL", "WRLD", "RACE" };

        public void Add(string type, string name)
        {
            var w = Word.Matches(Tag.Replace(name, " ")).Select(m => Base(m.Value)).ToList();
            if (w.Count == 0) return;
            if (w.Count > 1 || WordTypes.Contains(type)) { phrases.Add(string.Join(' ', w)); Longest = Math.Max(Longest, w.Count); }
            if (WordTypes.Contains(type)) words.UnionWith(w);
        }

        public bool HasPhrase(IEnumerable<string> w) => phrases.Contains(string.Join(' ', w));
        public bool HasWord(string w) => words.Contains(w);

        /// <summary>A word in lower case, without a possessive ending.</summary>
        public static string Base(string w)
        {
            w = w.ToLowerInvariant().Replace('’', '\'');
            return w.EndsWith("'s", StringComparison.Ordinal) ? w[..^2] : w;
        }
    }

    /// <summary>Lints the strings of the plugins the text command read. lo gives the names of the whole load order to the
    /// title-case rule; it is read only when an objective has a capital that rule would report.</summary>
    internal static TextLintResult Run(IReadOnlyList<TextCommand.PluginText> plugins, LoadOrderSetup? lo, TextLintSettings s)
    {
        var r = Run(plugins, x => lo == null ? null : NamesOf(lo, x), s);
        // a record Mutagen can't read was left out when the plugin was opened, so its text is in no list
        if (lo != null && r.Problem == null)
            r.NotChecked.AddRange(lo.NotRead.Where(l => plugins.Any(p => l.StartsWith(SafeText.OneLine(p.Name) + ": ", StringComparison.OrdinalIgnoreCase))));
        return r;
    }

    internal static TextLintResult Run(IReadOnlyList<TextCommand.PluginText> plugins, Func<TextLintResult, NameSet?> namesOf, TextLintSettings s)
    {
        var r = new TextLintResult { Fail = s.Fail };
        var on = (s.Rules ?? DefaultRules).ToHashSet(StringComparer.Ordinal);
        if (on.FirstOrDefault(x => !AllRules.Contains(x)) is { } unknown)
        {
            r.Problem = $"\"{unknown}\" isn't a text rule. The rules are {string.Join(", ", AllRules)}";
            return r;
        }
        var rules = new RuleSet();
        if (s.RulesFile != null && ReadRules(s.RulesFile, rules) is { } bad) { r.Problem = bad; return r; }
        r.Rules = AllRules.Where(on.Contains).ToList();
        r.OwnRules = rules.Own.Count;
        if (r.Rules.Count == 0 && r.OwnRules == 0) { r.Problem = "there is no rule to run: every built-in rule is off, and no rules file adds a word or a pattern"; return r; }
        var forMaster = new RuleSet(rules.Allow);
        NameSet? names = null;
        bool namesRead = false;
        NameSet Names()
        {
            if (!namesRead)
            {
                namesRead = true;
                names = namesOf(r) ?? new NameSet();
                foreach (var p in plugins)
                    foreach (var rec in p.Records)
                        foreach (var str in rec.Strings.Where(x => x.Field == "Name")) names.Add(rec.Type, str.Text);
            }
            return names!;
        }

        foreach (var p in plugins)
        {
            foreach (var u in p.Unread) r.NotChecked.Add($"{p.Name}: {u}");
            if (p.Warning != null) r.NotChecked.Add(p.Warning);
            if (p.MasterWarning != null) r.NotChecked.Add($"{p.Name}: {p.MasterWarning} So a slip of a master's own text can be reported here as this plugin's.");
            var strings = p.Records.SelectMany(rec => rec.Strings.Where(x => x.Text.Length > 0).Select(x => (rec, x))).ToList();
            var votes = strings.Select(x => Votes(x.x.Text)).ToList();
            int foreign = votes.Count(v => v.Foreign >= 2 && v.Foreign > v.English);
            bool foreignPlugin = foreign > votes.Count(v => v.English > v.Foreign) && foreign * 10 >= votes.Count(v => v.English + v.Foreign > 0);   // most item names hold no word that tells
            for (int i = 0; i < strings.Count; i++)
            {
                var (rec, str) = strings[i];
                r.Strings++;
                var (e, f, otherLetters) = votes[i];
                bool other = r.Rules.Count > 0 && (otherLetters || (foreignPlugin ? !(e >= 2 && e > f) : f >= 2 && f > e));
                if (other) r.OtherLanguage[p.Name] = r.OtherLanguage.GetValueOrDefault(p.Name) + 1;
                var hits = Judge(str.Field, str.Text, on, other, rules, Names, why => r.NotChecked.Add($"{p.Name}: {rec.Type} {rec.EditorId} [{rec.FormKey}] {str.Field}: {why}"));
                if (hits.Count > 0 && str.Was is { Length: > 0 } was)
                {
                    // a built-in slip the master's text has too isn't this plugin's; the user's own rules always speak
                    var old = Judge(str.Field, was, on, other, forMaster, Names, _ => { });
                    r.InMaster += hits.RemoveAll(h => h.Rule != OwnRule && old.RemoveAll(o => o.Rule == h.Rule && string.Equals(o.Key, h.Key, StringComparison.OrdinalIgnoreCase)) > 0);
                }
                // one row for all the capitals of an objective
                if (hits.Where(h => h.Rule == TitleCase).ToList() is { Count: > 1 } caps)
                {
                    hits.RemoveAll(h => h.Rule == TitleCase);
                    hits.Add(caps[0] with { Found = string.Join(", ", caps.Select(c => c.Found)) });
                }
                r.Findings.AddRange(hits.Select(h => new TextLintFinding(p.Name, rec.Type, rec.FormKey, rec.EditorId, str.Field, h.Rule, h.Found, h.Message, str.Text, h.At)));
            }
        }
        return r;
    }

    /// <summary>Key: what makes a slip the same one in the master's text (for a mark, the word before it too).</summary>
    sealed record Hit(string Rule, string Found, string Message, int At, string Key);

    static List<Hit> Judge(string field, string text, HashSet<string> on, bool otherLanguage, RuleSet rules, Func<NameSet> names, Action<string> gap)
    {
        var hits = new List<Hit>();
        // tags such as <Alias=Target> are covered by characters that are no letter, space or mark, so positions stay the same
        var t = Tag.Replace(text, m => new string('\uFFFC', m.Length));
        void Add(string rule, string found, string message, int at)
        {
            var key = rule is SpaceBefore or Brackets ? WordBefore(text, at) + " " + found : found;
            if (!hits.Any(h => h.Rule == rule && string.Equals(h.Key, key, StringComparison.OrdinalIgnoreCase) && h.Message == message)) hits.Add(new(rule, found, message, at, key));
        }
        foreach (var own in rules.Own.ToList())
        {
            try
            {
                foreach (Match m in own.Rx.Matches(own.Masked ? t : text)) if (m.Length > 0) Add(OwnRule, m.Value, own.Message, m.Index);
            }
            catch (RegexMatchTimeoutException)
            {
                rules.Own.Remove(own);   // one slow text is enough: thousands more would take hours
                gap($"the pattern {own.Rx} took more than {PatternTime.TotalSeconds:0} seconds on this text, so it was not used here or on any later text. Write it more simply");
            }
        }
        if (otherLanguage) return hits;
        if (on.Contains(Misspelling))
            foreach (Match m in Plain.Matches(t))
                if (Slips.TryGetValue(m.Value, out var right) && !rules.Allows(m.Value)
                    && !Word.Matches(t).Any(w => w.Index <= m.Index && w.Index + w.Length >= m.Index + m.Length && rules.Allows(w.Value))) Add(Misspelling, m.Value, $"did you mean \"{right}\"?", m.Index);
        if (on.Contains(DoubledWord))
            foreach (Match m in Doubled.Matches(t))
                if (!MayDouble.Contains(m.Groups[1].Value) && !rules.Allows(m.Groups[1].Value) && !char.IsUpper(m.Groups[2].Value[0]) && m.Groups[2].Captures.Count == 1)   // three times or more is meant ("move move move")
                    Add(DoubledWord, m.Value, "the word is there twice", m.Index);
        if (on.Contains(SpaceBefore))
            foreach (Match m in SpacePunct.Matches(t)) Add(SpaceBefore, m.Value, "a space before the punctuation", m.Index);
        if (on.Contains(Brackets)) Unbalanced(text, t, Add);
        // a console whose code page has no curly marks prints them straight, so the message says which one and where
        string Curly(int at) => $"straight and curly quotes in one text; the first curly one (U+{(int)text[at]:X4}) is in {WordAt(text, at)}";
        if (on.Contains(MixedQuotes))
        {
            if (t.Contains('"') && t.IndexOfAny(['“', '”']) is var a and >= 0) Add(MixedQuotes, "\" and " + t[a], Curly(a), a);
            if (t.Contains('\'') && t.IndexOfAny(['‘', '’']) is var b and >= 0) Add(MixedQuotes, "' and " + t[b], Curly(b), b);
        }
        if (on.Contains(TitleCase) && field.StartsWith("Objectives[", StringComparison.Ordinal) && field.EndsWith("].DisplayText", StringComparison.Ordinal)
            && Capitals(t, null, rules).Count > 0)
            foreach (var c in Capitals(t, names(), rules)) Add(TitleCase, c.Value, "a capital inside an objective, and no name in the plugin or its masters explains it", c.Index);
        return hits;
    }

    static string WordAt(string text, int at)
    {
        while (at < text.Length && !char.IsWhiteSpace(text[at])) at++;
        return WordBefore(text, at);
    }

    static string WordBefore(string text, int at)
    {
        int end = at;
        while (end > 0 && char.IsWhiteSpace(text[end - 1])) end--;
        int from = end;
        while (from > 0 && !char.IsWhiteSpace(text[from - 1])) from--;
        return text[from..end];
    }

    static void Unbalanced(string text, string t, Action<string, string, string, int> add)
    {
        if (OpenTag.Match(t) is { Success: true } tag) add(Brackets, Cut(text.Substring(tag.Index, tag.Length), 40), "the tag has no closing >", tag.Index);
        var marks = ListMark.Matches(t).Select(m => m.Index + m.Length - 1).ToHashSet();   // "1) first": no opening bracket is meant
        var open = new Stack<int>();
        for (int i = 0; i < t.Length; i++)
        {
            int kind = "([{".IndexOf(t[i]);
            if (kind >= 0) { open.Push(i); continue; }
            kind = ")]}".IndexOf(t[i]);
            if (kind < 0 || marks.Contains(i)) continue;
            if (open.Count > 0 && t[open.Peek()] == "([{"[kind]) { open.Pop(); continue; }
            add(Brackets, t[i].ToString(), $"no {"([{"[kind]} before it", i);
            return;
        }
        if (open.Count > 0) add(Brackets, t[open.Peek()].ToString(), "never closed", open.Peek());
    }

    /// <summary>The words of an objective that start with a capital inside a sentence and are no name.</summary>
    static List<Match> Capitals(string t, NameSet? names, RuleSet rules)
    {
        var words = Word.Matches(t).ToList();
        var named = new bool[words.Count];
        if (names != null)
            for (int i = 0; i < words.Count; i++)
                for (int n = Math.Min(names.Longest, words.Count - i); n > 0; n--)
                    if (names.HasPhrase(words.Skip(i).Take(n).Select(w => NameSet.Base(w.Value)))) { Array.Fill(named, true, i, n); break; }
        var caps = new List<Match>();
        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i].Value;
            if (named[i] || !char.IsUpper(w[0]) || !w.Skip(1).Any(char.IsLower) || w.Skip(1).Any(char.IsUpper) || w.Any(char.IsDigit) || w.StartsWith("I'", StringComparison.Ordinal) || w.StartsWith("I’", StringComparison.Ordinal)) continue;
            if (rules.Allows(w) || names?.HasWord(NameSet.Base(w)) == true) continue;
            // the first word of the text, of a sentence, of a quote or of a part in brackets
            int from = i == 0 ? 0 : words[i - 1].Index + words[i - 1].Length;
            if (i == 0 || t.AsSpan(from, words[i].Index - from).IndexOfAny(".:!?()[]\"“\n/") >= 0) continue;
            caps.Add(words[i]);
        }
        return caps;
    }

    static (int English, int Foreign, bool OtherLetters) Votes(string text)
    {
        int e = 0, f = 0, latin = 0, other = 0;
        var t = Tag.Replace(text, " ");
        foreach (var ch in t) if (char.IsLetter(ch)) { if (ch < 0x250 || ch is >= '\u1E00' and <= '\u1EFF') latin++; else other++; }
        foreach (Match m in Word.Matches(t))
            if (English.Contains(m.Value)) e++;
            else if (Foreign.Contains(m.Value)) f++;
        return (e, f, other > latin);
    }

    /// <summary>The names of every record in the load order's top-level groups (cells and placed objects are inside others).</summary>
    static NameSet NamesOf(LoadOrderSetup lo, TextLintResult r)
    {
        var set = new NameSet();
        foreach (var p in lo.Plugins)
        {
            int translated = 0, withText = 0;
            foreach (var prop in p.Mod.GetType().GetProperties())
            {
                if (prop.GetIndexParameters().Length > 0 || !prop.PropertyType.IsGenericType || prop.PropertyType.GetGenericArguments() is not [var rec]) continue;
                // INamedGetter: a star's or planet's name is plain text; a ship's (GBFM) is in a component
                bool generic = typeof(IGenericBaseFormGetter).IsAssignableFrom(rec);
                if (!typeof(IMajorRecordGetter).IsAssignableFrom(rec) || !generic && !typeof(INamedGetter).IsAssignableFrom(rec) && !typeof(IPlanetGetter).IsAssignableFrom(rec)) continue;
                try
                {
                    if (prop.GetValue(p.Mod) is not IEnumerable<IMajorRecordGetter> group) continue;
                    var sig = Checker.SigsOf(rec)?.Order(StringComparer.Ordinal).FirstOrDefault() ?? "";
                    foreach (var x in group)
                    {
                        var ts = x is ITranslatedNamedGetter t ? t.Name
                            : generic ? ((IGenericBaseFormGetter)x).Components.OfType<IFullNameComponentGetter>().FirstOrDefault()?.Name : null;
                        if (ts != null) { translated++; if (!string.IsNullOrEmpty(ts.String)) withText++; }
                        if ((ts != null ? ts.String : x is IPlanetGetter planet ? planet.Name : (x as INamedGetter)?.Name) is { Length: > 0 } n) set.Add(sig, n);
                    }
                }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    r.Notes.Add($"the names of {p.FileName}'s {prop.Name} could not all be read ({e.GetType().Name}), so the title-case rule may report one of them");
                }
            }
            // a note, not a gap: it can only add a finding, never hide one (BlueprintShips-SFBGS050.esm's names read as empty)
            if (translated > 0 && withText == 0 && TextCommand.IsLocalized(p))
                r.Notes.Add($"{p.FileName}: every one of its {N(translated, "name")} reads as empty, because its string files weren't found, so the title-case rule can report names from it");
        }
        return set;
    }

    static readonly TimeSpan PatternTime = TimeSpan.FromSeconds(2);

    /// <summary>Reads the rules file into rules; the problem when a line isn't a rule.</summary>
    static string? ReadRules(string file, RuleSet rules)
    {
        string[] lines;
        try { lines = File.ReadAllLines(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return $"can't read the rules file {file}: {e.Message}"; }
        const string shape = "Write \"word: <word> | <message>\", \"pattern: <regular expression> | <message>\" or \"allow: <word>\"";
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            string at = $"{Path.GetFileName(file)}, line {i + 1}: ";
            if (line.Contains('\uFFFD') || line.Contains('\0')) return at + "the file isn't UTF-8 text. Save it as UTF-8";
            int colon = line.IndexOf(':');
            var kind = colon < 0 ? "" : line[..colon].Trim().ToLowerInvariant();
            var rest = colon < 0 ? "" : line[(colon + 1)..].Trim();
            if (kind is not ("word" or "pattern" or "allow") || rest.Length == 0) return at + "this isn't a rule. " + shape;
            if (kind == "allow")
            {
                if (Word.Match(rest).Length != rest.Length) return at + "allow takes one word. Write one line for each word of a name";
                rules.Allow.Add(rest);
                continue;
            }
            int bar = rest.LastIndexOf(" | ", StringComparison.Ordinal);
            if (bar <= 0) return at + "the rule has no message. " + shape;
            var (what, message) = (rest[..bar].Trim(), rest[(bar + 3)..].Trim());
            if (kind == "word")
            {
                // whole words: no letter or digit right before or after, when the word itself starts or ends with one
                var rx = (char.IsLetterOrDigit(what[0]) ? $"(?<![{W}])" : "") + Regex.Escape(what) + (char.IsLetterOrDigit(what[^1]) ? $"(?![{W}])" : "");
                rules.Own.Add(new(new Regex(rx, Rx | RegexOptions.IgnoreCase, PatternTime), message, true));
                continue;
            }
            try
            {
                var rx = new Regex(what, Rx, PatternTime);
                if (rx.IsMatch("")) return at + "the pattern matches an empty text, so it would match everywhere";
                rules.Own.Add(new(rx, message, false));
            }
            catch (ArgumentException e) { return at + "the pattern can't be read: " + e.Message; }
        }
        return null;
    }

    static string N(int n, string one, string? many = null) => $"{n:N0} {(n == 1 ? one : many ?? one + "s")}";

    static string Cut(string t, int max) => t.Length <= max ? t : t[..max] + "...";

    /// <summary>The whole text when it is short, else the part around the finding.</summary>
    static string Excerpt(TextLintFinding f)
    {
        const int whole = 160, side = 60;
        if (f.Text.Length <= whole) return f.Text;
        int a = Math.Max(0, f.At - side), b = Math.Min(f.Text.Length, f.At + f.Found.Length + side);
        return (a > 0 ? "..." : "") + f.Text[a..b] + (b < f.Text.Length ? "..." : "");
    }

    /// <summary>The report as text lines, without the RESULT line. max: the most rows of each list (0: all).</summary>
    public static List<string> Lines(TextLintResult r, int max)
    {
        var o = new List<string>();
        if (r.Problem != null) return o;
        void List<T>(string title, IReadOnlyList<T> rows, Func<T, string> line)
        {
            if (rows.Count == 0) return;
            o.Add(title);
            int shown = max <= 0 ? rows.Count : Math.Min(max, rows.Count);
            for (int i = 0; i < shown; i++) o.Add("  " + SafeText.OneLine(line(rows[i])));
            if (shown < rows.Count) o.Add($"  ... and {rows.Count - shown:N0} more (--max 0 lists them all)");
        }
        foreach (var rule in AllRules.Prepend(OwnRule))
            List($"{rule} ({r.Findings.Count(f => f.Rule == rule):N0}):", r.Findings.Where(f => f.Rule == rule).ToList(),
                f => $"{f.Plugin}: {f.Type}{(f.EditorId is { Length: > 0 } e ? " " + e : "")} [{f.FormKey}] {f.Field}: \"{f.Found}\": {f.Message}; text: \"{Excerpt(f)}\"");
        List($"NOT CHECKED ({r.NotChecked.Count:N0}):", r.NotChecked, x => x);
        List("Not judged by the built-in rules, because the text doesn't look like English:", r.OtherLanguage.ToList(), x => $"{x.Key}: {N(x.Value, "string")}");
        List("Notes:", r.Notes, x => x);
        if (r.InMaster > 0) o.Add($"Left out: {N(r.InMaster, "slip")} that the master's own text has too.");
        o.Add($"Rules: {(r.Rules.Count == 0 ? "no built-in rule" : string.Join(", ", r.Rules))}{(r.OwnRules > 0 ? $", and {N(r.OwnRules, "rule")} from the rules file" : "")}.");
        return o;
    }

    /// <summary>What the RESULT line says after its verdict word.</summary>
    public static string Summary(TextLintResult r)
    {
        if (r.Problem != null) return SafeText.OneLine(r.Problem);
        var t = r.Strings == 0 ? "no text to check"
            : (r.Findings.Count == 0 ? "no finding" : N(r.Findings.Count, "finding")) + $" in {N(r.Strings, "string")}";
        if (r.OtherLanguage.Count > 0) t += $", {N(r.OtherLanguage.Values.Sum(), "string")} not in English and not judged by the built-in rules";
        if (r.NotChecked.Count > 0) t += $", {N(r.NotChecked.Count, "item")} not checked";
        return t;
    }

    /// <summary>The whole result, uncut.</summary>
    public static JsonObject Json(TextLintResult r)
    {
        static JsonArray Strs(IEnumerable<string> l) => new(l.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        var other = new JsonObject();
        foreach (var kv in r.OtherLanguage) other[kv.Key] = kv.Value;
        return new JsonObject
        {
            ["result"] = r.Verdict switch
            {
                TextLintVerdict.Clean => "clean", TextLintVerdict.Warnings => "warnings", TextLintVerdict.Failed => "failed",
                TextLintVerdict.Incomplete => "not all checked", _ => "cannot run",
            },
            ["error"] = r.Problem,
            ["rules"] = Strs(r.Rules),
            ["ownRules"] = r.OwnRules,
            ["strings"] = r.Strings,
            ["findings"] = new JsonArray(r.Findings.Select(f => (JsonNode?)new JsonObject
            {
                ["plugin"] = f.Plugin, ["type"] = f.Type, ["formKey"] = f.FormKey, ["editorId"] = f.EditorId, ["field"] = f.Field,
                ["rule"] = f.Rule, ["found"] = f.Found, ["message"] = f.Message, ["at"] = f.At, ["text"] = f.Text,
            }).ToArray()),
            ["inMaster"] = r.InMaster,
            ["otherLanguage"] = other,
            ["notChecked"] = Strs(r.NotChecked),
            ["notes"] = Strs(r.Notes),
        };
    }
}
