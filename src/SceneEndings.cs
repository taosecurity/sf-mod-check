// The scene-no-ending check (0.43.0): part of `check`. A scene can have several ways through it, one for each value of a global, and each way ends in a
// phase whose fragment tells the quest that the scene is over. When a mod gives the global a value that none of these phases accepts, the scene ends
// without that fragment, and the quest waits for it for good.
//   WARNING  a script of the plugin sets the global to such a value
// Narrow on purpose: the scene's last phase has a fragment or sets a stage, it and every other phase that does so test the global, and none accepts the
// value. A scene that tells its quest at its own end, or that doesn't start with that value, isn't listed, and the value the global starts with isn't asked.
// A script that a master's copy of the record has too is the game's (or that master's) and not the plugin's: UC09 itself sets such a value.
// Nor is a scene listed when the script that sets the value also calls a function that the scene's closing fragments call: it ends the matter itself.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

public static class SceneEndings
{
    /// <param name="earlier">the masters' copies of a record</param>
    /// <param name="scenes">the scenes that can name a global of one of these plugins, in the plugin and its masters: the last copy of each that isn't a partial form, which usually holds no phases</param>
    public static void Check(IReadOnlyList<IMajorRecordGetter> records, Func<IMajorRecordGetter, IEnumerable<IMajorRecordGetter>> earlier, Func<IReadOnlySet<ModKey>, IEnumerable<ISceneGetter>> scenes, Func<FormKey, IGlobalGetter?> globalOf,
        Func<string, (PexFile? Pex, string? Problem)> scripts, Func<IMajorRecordGetter, string> name, Action<string, string, string> add)
    {
        var given = new Dictionary<FormKey, Dictionary<float, (string Where, string Script)>>();
        foreach (var rec in records)
            foreach (var (entry, _) in ScriptStructLinks.Entries(rec))
            {
                var sets = Sets(entry, scripts).ToList();
                if (sets.Count == 0 || earlier(rec).SelectMany(ScriptStructLinks.Entries).Any(e => string.Equals(e.Entry.Name, entry.Name, StringComparison.OrdinalIgnoreCase))) continue;
                foreach (var (global, value, function) in sets)
                    (given.TryGetValue(global, out var l) ? l : given[global] = []).TryAdd(value, ($"script {entry.Name} ({function})", entry.Name!));
            }
        foreach (var (global, values) in given)
            if (globalOf(global)?.Data is { } start) values.Remove(start);
        foreach (var global in given.Keys.Where(g => given[g].Count == 0).ToList()) given.Remove(global);
        int found = 0;
        if (given.Count > 0)
            foreach (var scene in scenes(given.Keys.Select(g => g.ModKey).ToHashSet()))
            {
                // the last phase has to refuse a value, so most scenes are out at once
                var phases = scene.Phases;
                if (phases.Count == 0 || !phases[^1].StartConditions.Select(GlobalOf).OfType<FormKey>().Any(given.ContainsKey)) continue;
                var script = scene.VirtualMachineAdapter?.ScriptFragments;
                if (script is { OnEnd: not null } || scene.SetParentQuestStage is { OnEnd: > -1 }) continue;
                var fragments = script?.PhaseFragments ?? [];
                var ends = fragments.Select(f => (int)f.Index)
                    .Concat(phases.Select((p, i) => p.PhaseSetParentQuestStage is { } s && (s.OnBegin > -1 || s.OnEnd > -1) ? i : -1)).Where(i => i >= 0 && i < phases.Count).ToHashSet();
                if (!ends.Contains(phases.Count - 1)) continue;
                foreach (var global in ends.SelectMany(i => phases[i].StartConditions).Select(GlobalOf).OfType<FormKey>().Distinct().Where(given.ContainsKey))
                {
                    var without = given[global].Where(v => Accepts(scene.Conditions, global, v.Key) && !ends.Any(i => Accepts(phases[i].StartConditions, global, v.Key))).ToList();
                    if (without.Count == 0) continue;
                    var endCalls = fragments.SelectMany(f => Called(f.ScriptName, f.FragmentName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    without.RemoveAll(v => Called(v.Value.Script, null).Any(endCalls.Contains));
                    if (without.Count == 0) { Log.Write($"scene endings: {name(scene)}: a value has no ending, but the script that sets it calls what the endings call"); continue; }
                    found++;
                    add("WARNING", "scene-no-ending", SafeText.OneLine($"{string.Join(" and ", without.Select(v => $"{v.Value.Where} sets {(globalOf(global) is { } g ? name(g) : global)} to {v.Key}"))}, " +
                        $"and scene {name(scene)} has no ending for that: each of its phases that ends it asks for another value, so the scene stops without telling its quest"));
                }
            }
        Log.Write($"scene endings: {given.Count} global(s) set to a number by the plugin's scripts, {found} scene(s) without an ending for one");

        // the functions that a script, or one function of it, calls on something else than itself
        IEnumerable<string> Called(string script, string? function) => (scripts(script.Trim()).Pex?.Objects ?? []).SelectMany(o => o.Functions())
            .Where(f => function == null || f.Name.Equals(function, StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => f.Code).Where(i => i.Name == "callmethod" && !i.Args[1].Text.Equals("self", StringComparison.OrdinalIgnoreCase)).Select(i => i.Args[0].Text);
    }

    /// <summary>A quest's scenes without one that Mutagen can't read: in the plugin the read check says it, and another plugin's scene is not this one's matter.</summary>
    internal static IEnumerable<ISceneGetter> Readable(IQuestGetter quest)
    {
        for (int i = 0; i < quest.Scenes.Count; i++)
        {
            ISceneGetter? scene = null;
            try { scene = quest.Scenes[i]; }
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"scene endings: a scene of quest {quest.FormKey} was not read ({e.GetType().Name}: {e.Message.Split('\n')[0]})"); }
            if (scene != null) yield return scene;
        }
    }

    static FormKey? GlobalOf(IConditionGetter c) => c.Data is IGetGlobalValueConditionDataGetter g && !g.FirstParameter.Link.IsNull ? g.FirstParameter.Link.FormKey : null;

    /// <summary>Whether the conditions can be met when the global has the value: only tests of it are judged, every other condition may hold.</summary>
    static bool Accepts(IReadOnlyList<IConditionGetter> conditions, FormKey global, float value)
    {
        return DialogueLines.AndParts(conditions).All(p => p.Any(Holds));

        bool Holds(IConditionGetter c) => GlobalOf(c) != global || c is not IConditionFloatGetter f || c.CompareOperator switch
        {
            CompareOperator.EqualTo => value == f.ComparisonValue,
            CompareOperator.NotEqualTo => value != f.ComparisonValue,
            CompareOperator.GreaterThan => value > f.ComparisonValue,
            CompareOperator.GreaterThanOrEqualTo => value >= f.ComparisonValue,
            CompareOperator.LessThan => value < f.ComparisonValue,
            CompareOperator.LessThanOrEqualTo => value <= f.ComparisonValue,
            _ => true,
        };
    }

    /// <summary>The globals in a script's properties that it sets to a number: one written in the call, or one of those that a variable of the function is given.</summary>
    static IEnumerable<(FormKey Global, float Value, string Function)> Sets(IScriptEntryGetter entry, Func<string, (PexFile? Pex, string? Problem)> scripts)
    {
        var filled = ScriptStructLinks.Filled(entry);
        if (filled.Count == 0 || scripts(entry.Name?.Trim() ?? "").Pex?.Objects.FirstOrDefault() is not { } o) yield break;
        foreach (var f in o.Functions())
            foreach (var call in f.Code.Where(i => i.Name == "callmethod" && i.Args[0].Text.ToLowerInvariant() is "setvalue" or "setvalueint"))
            {
                if (ScriptStructLinks.Held(o, call.Args[1].Text, filled) is not { } global) continue;
                foreach (var value in Numbers(f, call.Extra[0], [])) yield return (global, value, f.Name);
            }
    }

    static IEnumerable<float> Numbers(PexFunction f, PexValue v, HashSet<string> seen) => v.Kind switch
    {
        PexValueKind.Int => [v.Int],
        PexValueKind.Float => [v.Float],
        PexValueKind.Ident when seen.Add(v.Text) => f.Code.Where(i => i.Name is "assign" or "cast" && i.Args[0].Text.Equals(v.Text, StringComparison.OrdinalIgnoreCase)).SelectMany(i => Numbers(f, i.Args[1], seen)),
        _ => [],
    };
}
