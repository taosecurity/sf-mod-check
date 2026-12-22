// The quest-fragment-cast check (0.36.0): part of `check`. A quest's stage fragments reach the quest's own script with
// "MyScript kmyQuest = __temp as MyScript", where __temp is the quest. The cast gives None unless the quest carries
// that script or a script that extends it, and then every call through it fails: no reward, no completed mission. It
// happens when a fragment script made for one quest is attached to another.
//   ERROR    a stage the quest has runs a fragment that calls through such a cast
//   WARNING  the fragment tests the cast first, or never calls through it (it may still hand it to a function)
//   NOTE     a script needed to tell couldn't be found or read: those quests are named as not checked, never passed
// Scripts are read as the quest-stage check reads them (QuestStages.ScriptSource). For an official plugin the findings
// go to the log only.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

public static class QuestFragmentCasts
{
    /// <summary>One cast of the quest in a fragment script: the script it names, the function it is in, and whether a
    /// call goes through it untested.</summary>
    readonly record struct QuestCast(string Script, string Function, bool Relied);

    // what every quest is, whatever scripts it carries, and the plain types the quest converts to
    static readonly string[] Always = ["Quest", "Form", "ScriptObject", "Bool", "Int", "Float", "String", "Var"];

    /// <summary>Runs the check on one plugin. copies gives the masters' copies of a quest, the newest first; scripts is the
    /// same as for QuestStages.Check.</summary>
    public static void Check(IStarfieldModGetter mod, Func<FormKey, IEnumerable<IQuestGetter>> copies, Func<string, (PexFile? Pex, string? Problem)> scripts,
        Func<IMajorRecordGetter, string> name, Action<string, string, string> add)
    {
        var official = Checker.IsOfficial(mod.ModKey.FileName.String);
        if (official && !Log.On) return;
        int withFragments = 0, reported = 0;
        var notChecked = new List<(string Quest, string Script, string Why)>();
        foreach (var q in mod.Quests)
        {
            if (q.VirtualMachineAdapter is not { } vm) continue;
            // a partial form keeps the stages and scripts of the copies under it, down to the newest full one
            var layers = new List<IQuestGetter> { q };
            if (Rules.IsPartial(q))
                foreach (var c in copies(q.FormKey)) { layers.Add(c); if (!Rules.IsPartial(c)) break; }
            var stages = layers.SelectMany(l => l.Stages).Select(s => (int)s.Index).ToHashSet();
            var fragments = vm.Fragments.Where(f => stages.Contains(f.Stage) && !string.IsNullOrWhiteSpace(f.FragmentName))
                .Select(f => (Script: (string.IsNullOrWhiteSpace(f.ScriptName) ? vm.Script?.Name : f.ScriptName)?.Trim() ?? "", Function: f.FragmentName.Trim(), Stage: (int)f.Stage))
                .Where(f => f.Script != "").ToList();
            if (fragments.Count == 0) continue;
            withFragments++;
            var carried = layers.SelectMany(l => l.VirtualMachineAdapter?.Scripts ?? []).Select(s => s.Name?.Trim() ?? "")
                .Where(s => s != "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var group in fragments.GroupBy(f => f.Script, StringComparer.OrdinalIgnoreCase))
            {
                var (pex, problem) = scripts(group.Key);
                if (pex == null) { notChecked.Add((name(q), group.Key, problem ?? "not found")); continue; }
                var stagesOf = group.ToLookup(f => f.Function, f => f.Stage, StringComparer.OrdinalIgnoreCase);
                var casts = Casts(pex, stagesOf.Contains);
                var (allowed, unread) = Carried([group.Key, .. carried], scripts);
                var bad = casts.Where(c => !allowed.Contains(c.Script)).ToList();
                Log.Write($"quest fragment casts: {name(q)}: {group.Key} casts the quest to " +
                          $"{(casts.Count == 0 ? "nothing" : string.Join(", ", casts.Select(c => c.Script).Distinct(StringComparer.OrdinalIgnoreCase)))}; {bad.Count} cast(s) not carried");
                if (bad.Count == 0) continue;
                // the script may be a parent of the one that couldn't be read
                if (unread is { } u) { notChecked.Add((name(q), u.Script, u.Why)); continue; }
                reported++;
                var sev = bad.Any(c => c.Relied) ? "ERROR" : "WARNING";
                var what = string.Join(", ", bad.GroupBy(c => c.Script, StringComparer.OrdinalIgnoreCase)
                    .Select(g => $"{g.Key} ({Where(g.Select(c => c.Function), stagesOf)})"));
                var text = SafeText.OneLine($"{name(q)}: fragment script {group.Key} casts the quest to {what}, but the quest carries " +
                           $"{(carried.Count == 0 ? "no script" : string.Join(", ", carried))}, so the cast gives None" +
                           (sev == "ERROR" ? " and the calls through it fail" : " (the fragment tests it first or never calls through it)"));
                if (official) Log.Write($"quest fragment casts: {sev} {text} (official plugin: log only)");
                else add(sev, "quest-fragment-cast", text);
            }
        }
        foreach (var n in notChecked) Log.Write($"quest fragment casts: {n.Quest} not checked: {n.Script}: {n.Why}");
        Log.Write($"quest fragment casts: {withFragments} quest(s) with stage fragments, {reported} with a cast to a script the quest doesn't carry, {notChecked.Count} not checked");
        if (notChecked.Count == 0 || official) return;
        var quests = notChecked.Select(n => n.Quest).Distinct().ToList();
        var why = notChecked.Select(n => $"{n.Script}: {n.Why}").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        static string Some(List<string> l) => string.Join(", ", l.Take(5)) + (l.Count > 5 ? $" and {l.Count - 5} more" : "");
        add("NOTE", "quest-fragment-cast", SafeText.OneLine($"stage fragments not checked for casts in {quests.Count} quest(s), because a script couldn't be found or read " +
                                           $"({Some(why)}): {Some(quests)}"));
    }

    static string Where(IEnumerable<string> functions, ILookup<string, int> stagesOf)
    {
        var names = functions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var stages = names.SelectMany(f => stagesOf[f]).Distinct().Order().ToList();
        return stages.Count > 0 ? $"stage {string.Join(", ", stages)}" : $"function {string.Join(", ", names)}";
    }

    /// <summary>The scripts given and every script they extend, and the first of them that couldn't be read (its parents
    /// are unknown then).</summary>
    static (HashSet<string> Names, (string Script, string Why)? Unread) Carried(IEnumerable<string> carried, Func<string, (PexFile? Pex, string? Problem)> scripts)
    {
        var names = new HashSet<string>(Always, StringComparer.OrdinalIgnoreCase);
        (string, string)? unread = null;
        foreach (var c in carried)
            for (var cur = c; cur != "" && names.Add(cur);)
            {
                var (pex, problem) = scripts(cur);
                if (pex == null) { unread ??= (cur, problem ?? "not found"); break; }
                cur = pex.Objects.FirstOrDefault()?.Parent ?? "";
            }
        return (names, unread);
    }

    /// <summary>Every cast of the quest in a fragment script. A Fragment_ function no stage runs is left out. One pass
    /// over each function's code follows which variables hold the quest (self, and what it is assigned or cast to).</summary>
    static List<QuestCast> Casts(PexFile pex, Func<string, bool> live)
    {
        var found = new List<QuestCast>();
        foreach (var o in pex.Objects)
            foreach (var f in o.Functions())
            {
                if (f.Name.StartsWith("Fragment_", StringComparison.OrdinalIgnoreCase) && !live(f.Name)) continue;
                string? TypeOf(string v) => f.Locals.Concat(f.Params).FirstOrDefault(l => l.Name.Equals(v, StringComparison.OrdinalIgnoreCase))?.Type
                    ?? o.Variables.FirstOrDefault(l => l.Name.Equals(v, StringComparison.OrdinalIgnoreCase))?.Type;
                // each variable that holds the quest, with the script it was last cast to (null: not cast)
                var holds = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["self"] = null };
                var casts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var called = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var tested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                void Note(PexValue v, HashSet<string> to)
                {
                    if (v.IsIdent && holds.TryGetValue(v.Text, out var s) && s != null) to.Add(s);
                }
                foreach (var i in f.Code)
                {
                    if (i.Name is "assign" or "cast")
                    {
                        var dest = i.Args[0].Text;
                        if (!i.Args[1].IsIdent || !holds.TryGetValue(i.Args[1].Text, out var script)) { holds.Remove(dest); continue; }
                        if (i.Name == "cast" && TypeOf(dest) is { } type)
                        {
                            if (type.Equals("Bool", StringComparison.OrdinalIgnoreCase)) Note(i.Args[1], tested);
                            casts.Add(script = type);
                        }
                        holds[dest] = script;
                        continue;
                    }
                    if (i.Name is "callmethod" or "propget" or "propset") Note(i.Args[1], called);
                    if (i.Name is "jmpt" or "jmpf") Note(i.Args[0], tested);
                    // "If !kmyQuest": the compiler negates the quest variable itself, with no cast to Bool first
                    if (i.Name == "not") Note(i.Args[1], tested);
                    // "__temp is MyScript": the quest is tested for that script before the cast
                    if (i.Name == "is" && i.Args[1].IsIdent && holds.ContainsKey(i.Args[1].Text)) tested.Add(i.Args[2].Text);
                    if (i.Name.StartsWith("cmp_", StringComparison.Ordinal)) { Note(i.Args[1], tested); Note(i.Args[2], tested); }
                    // the variable the instruction writes no longer holds the quest
                    var written = i.Name switch
                    {
                        "callmethod" or "callstatic" or "propget" => 2,
                        "callparent" => 1,
                        "jmp" or "jmpt" or "jmpf" or "return" or "propset" or "array_setelement" or "struct_set" => -1,
                        _ => 0,
                    };
                    if (written >= 0 && written < i.Args.Count && i.Args[written].IsIdent) holds.Remove(i.Args[written].Text);
                }
                found.AddRange(casts.Select(c => new QuestCast(c, f.Name, called.Contains(c) && !tested.Contains(c))));
            }
        return found;
    }
}
