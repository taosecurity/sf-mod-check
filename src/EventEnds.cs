// The listens-after-end check (0.43.0): part of `check`. A script registers for another object's event, and its handler does nothing once a variable
// of the script is empty: the script has an end. When nothing unregisters the event there, the game goes on calling a script that is done.
//   WARNING  a function registers an event and fills a variable, nothing in the script or its parents unregisters the event, the handler (or a
//            function of the script that it calls) does nothing while the variable is None or False, and another function empties the variable
// Only this narrow form. A script that never unregisters is often right, because it wants the event for as long as it exists. And a variable that is
// filled by a function that doesn't register the event is often a state ("the crew gave up", a pause), not the end of the script's work.
//   Tried on 2026-12-31 on 6,832 scripts of the game and of installed mods, 662 of them with such a call: one hit, and it is a real one.
// Scripts are read as the quest-stage check reads them.
using Mutagen.Bethesda.Plugins.Records;

namespace SfModCheck;

public static class EventEnds
{

    /// <summary>An event that a script keeps: the function that registers it, the function whose first test ends the work, and the variable it
    /// tests with the function that empties it.</summary>
    internal sealed record Kept(string Event, string Registers, string Tests, string Variable, string Empties);

    /// <summary>One WARNING for each script with such events. attached: the scripts on the plugin's records, each with one of them.</summary>
    public static void Check(IReadOnlyList<(string Script, IMajorRecordGetter On)> attached, Func<string, (PexFile? Pex, string? Problem)> scripts,
        Func<IMajorRecordGetter, string> name, Action<string, string, string> add)
    {
        int read = 0, found = 0;
        foreach (var (script, on) in attached)
        {
            if (scripts(script).Pex is not { } pex) continue;
            read++;
            if (Of(pex, scripts) is not { Count: > 0 } kept) continue;
            found++;
            var text = SafeText.OneLine($"script {script} (on {name(on)}) keeps listening after its end: " + string.Join("; ", kept.Select(k =>
                $"{k.Registers} registers for {k.Event} and nothing unregisters it, but {k.Tests} returns at once when {k.Variable} is empty, and {k.Empties} empties it")));
            add("WARNING", "listens-after-end", text);
        }
        Log.Write($"event ends: {read} of {attached.Count} script(s) read, {found} keep an event after their end");
    }

    internal static List<Kept> Of(PexFile pex, Func<string, (PexFile? Pex, string? Problem)> scripts)
    {
        var kept = new List<Kept>();
        foreach (var o in pex.Objects)
        {
            var functions = o.Functions().ToList();
            var registered = Calls(functions, "RegisterFor").Where(c => c.Event != null).GroupBy(c => c.Event!, StringComparer.OrdinalIgnoreCase).ToList();
            if (registered.Count == 0) continue;
            // a parent that can't be read may unregister it
            if (Parents(o, scripts) is not { } parents) continue;
            var dropped = Calls(functions.Concat(parents), "UnregisterFor").Select(c => c.Event).ToList();
            if (dropped.Contains(null)) continue;
            foreach (var g in registered.Where(g => !dropped.Contains(g.Key, StringComparer.OrdinalIgnoreCase)))
                foreach (var handler in functions.Where(f => f.Name.StartsWith("::remote_", StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith("_" + g.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    var called = handler.Code.Where(i => i.Op == Pex.CallMethod && IsSelf(i.Args[1])).Select(i => i.Args[0].Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var tests = functions.Where(f => f == handler || called.Contains(f.Name) && f.ReturnType.Equals("None", StringComparison.OrdinalIgnoreCase)).ToList();
                    var hit = (from v in o.Variables
                               let fills = g.Select(c => c.In).FirstOrDefault(f => f.Code.Any(i => Sets(i, v.Name) && !Empty(i.Args[1])))
                               where fills != null
                               let test = tests.FirstOrDefault(f => new Run(functions, v.Name, false).DoesNothing(f) && !new Run(functions, v.Name, true).DoesNothing(f))
                               where test != null
                               let empties = functions.FirstOrDefault(f => f != handler && f != test && !g.Any(c => c.In == f) && f.Code.Any(i => Sets(i, v.Name) && Empty(i.Args[1])))
                               where empties != null
                               where !functions.Any(f => !g.Any(c => c.In == f) && f.Code.Any(i => Sets(i, v.Name) && !Empty(i.Args[1])))
                               select new Kept(EventName(g.Key, handler), fills.Name, test == handler ? "its handler" : test.Name, Shown(v.Name), empties.Name)).FirstOrDefault();
                    if (hit == null) continue;
                    kept.Add(hit);
                    break;
                }
        }
        return kept;
    }

    /// <summary>A custom event is stored with its script in front (MyScript_MyEvent), and its handler's first parameter is that script.</summary>
    static string EventName(string stored, PexFunction handler) =>
        handler.Params.FirstOrDefault() is { } sender && stored.StartsWith(sender.Type + "_", StringComparison.OrdinalIgnoreCase) ? stored[(sender.Type.Length + 1)..] : stored;

    static bool IsSelf(PexValue v) => v.IsIdent && v.Text.Equals("self", StringComparison.OrdinalIgnoreCase);

    /// <summary>The variable's name in the source: an auto property's variable is ::Name_var.</summary>
    static string Shown(string variable) => variable.StartsWith("::", StringComparison.Ordinal) && variable.EndsWith("_var", StringComparison.OrdinalIgnoreCase) ? variable[2..^4] : variable;

    /// <summary>The script's own calls of the functions that start this way, with the event each one names; null when it doesn't name one event in so
    /// many words (UnregisterForAllEvents, a name worked out at run time).</summary>
    static IEnumerable<(PexFunction In, string? Event)> Calls(IEnumerable<PexFunction> functions, string start) =>
        from f in functions
        from i in f.Code
        where i.Op == Pex.CallMethod && i.Args[0].Text.StartsWith(start, StringComparison.OrdinalIgnoreCase)
        select (f, IsSelf(i.Args[1]) && i.Extra.Count >= 2 && i.Extra[1].IsStr ? i.Extra[1].Text : null);

    /// <summary>The functions of every script that this one extends; null when one of them can't be read.</summary>
    static List<PexFunction>? Parents(PexObject o, Func<string, (PexFile? Pex, string? Problem)> scripts)
    {
        var functions = new List<PexFunction>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var parent = o.Parent; parent != "" && seen.Add(parent);)
        {
            if (scripts(parent).Pex?.Objects.FirstOrDefault() is not { } p) return null;
            functions.AddRange(p.Functions());
            parent = p.Parent;
        }
        return functions;
    }

    static bool Sets(PexInstruction i, string variable) => i.Name is "assign" or "cast" && i.Args[0].Text.Equals(variable, StringComparison.OrdinalIgnoreCase);

    static bool Empty(PexValue v) => v.Kind == PexValueKind.None || v.Kind == PexValueKind.Bool && v.Int == 0;

    /// <summary>Follows functions of a script with one of its variables empty, or holding something (holds).</summary>
    sealed class Run(List<PexFunction> functions, string variable, bool holds)
    {
        int steps;

        /// <summary>Whether the function comes to its end on every way through it without doing anything.</summary>
        public bool DoesNothing(PexFunction f) => End(f, 0, Start(), 0, out _);

        Dictionary<string, bool> Start() => new(StringComparer.OrdinalIgnoreCase) { [variable] = holds };

        /// <param name="gives">what the function returns, when that is the same true or false on every way; else null</param>
        bool End(PexFunction f, int at, Dictionary<string, bool> known, int depth, out bool? gives)
        {
            gives = null;
            bool? Value(PexValue v) => v.Kind switch
            {
                PexValueKind.None => false,
                PexValueKind.Bool => v.Int != 0,
                PexValueKind.Ident => known.TryGetValue(v.Text, out var b) ? b : null,
                _ => null,
            };
            while (at >= 0 && at < f.Code.Count)
            {
                if (steps++ > 1000) return false;
                var i = f.Code[at];
                bool? result = null;
                int to = 0;   // the argument that the instruction writes
                switch (i.Name)
                {
                    case "return": gives = Value(i.Args[0]); return true;
                    case "jmp": at += i.Args[0].Int; continue;
                    case "jmpt" or "jmpf":
                        if (Value(i.Args[0]) is { } test) { at += test == (i.Name == "jmpt") ? i.Args[1].Int : 1; continue; }
                        // the variable doesn't decide this test: both ways must end
                        Dictionary<string, bool> With(bool tested) => new(known, known.Comparer) { [i.Args[0].Text] = tested };
                        if (!End(f, at + 1, With(i.Name == "jmpf"), depth, out var one) || !End(f, at + i.Args[1].Int, With(i.Name == "jmpt"), depth, out var two)) return false;
                        gives = one == two ? one : null;
                        return true;
                    case "not": result = !Value(i.Args[1]); break;
                    case "assign" or "cast": result = Value(i.Args[1]); break;
                    case "cmp_eq": result = Empty(i.Args[2]) && Value(i.Args[1]) is { } x ? !x : null; break;
                    // a function of the script that only answers a question
                    case "callmethod" when IsSelf(i.Args[1]) && depth < 3 && functions.FirstOrDefault(x => x.Name.Equals(i.Args[0].Text, StringComparison.OrdinalIgnoreCase)) is { } asked:
                        if (!End(asked, 0, Start(), depth + 1, out result)) return false;
                        to = 2;
                        break;
                    default: return false;
                }
                if (i.Args[to].Text.Equals(variable, StringComparison.OrdinalIgnoreCase)) return false;
                if (result is { } r) known[i.Args[to].Text] = r; else known.Remove(i.Args[to].Text);
                at++;
            }
            return true;
        }
    }
}
