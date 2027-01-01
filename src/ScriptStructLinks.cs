using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

/// <summary>The links a record's script properties hold inside struct values. Mutagen's EnumerateFormLinks skips them
/// (found by the 0.20.0 real-data run: SFSearch's refs2 listed 11 quests whose only link to the location was a struct
/// member), so `find --refs` adds them. Plain object properties and lists are not repeated here: Mutagen does them.</summary>
static class ScriptStructLinks
{
    /// <summary>Every non-null link held in a struct member of the record's scripts (record, fragment and alias scripts). Every
    /// script-holding record type counts: plain scripted records, quests, dialogue lines, scenes, packages, perks and
    /// terminal menus each have their own adapter type, all of them an IAVirtualMachineAdapterGetter.</summary>
    public static IEnumerable<IFormLinkGetter> Of(IMajorRecordGetter rec) => Entries(rec).SelectMany(e => InScript(e.Entry));

    /// <summary>(0.38.0) Every link the property values of a quest's attached scripts hold, as Mutagen's enumerator gives them and Of adds them.</summary>
    public static IEnumerable<IFormLinkGetter> OfAttached(IQuestAdapterGetter vm) =>
        vm.Scripts.SelectMany(s => s.EnumerateFormLinks().Where(l => !l.IsNull).Concat(InScript(s)));

    /// <summary>The records that a script's object properties hold, by property name (0.43.0). A property that holds an alias isn't among them.</summary>
    internal static Dictionary<string, FormKey> Filled(IScriptEntryGetter entry)
    {
        var filled = new Dictionary<string, FormKey>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in entry.Properties.OfType<IScriptObjectPropertyGetter>().Where(p => p.Alias < 0 && !p.Object.IsNull)) filled[p.Name] = p.Object.FormKey;
        return filled;
    }

    /// <summary>The record in the auto property that a variable of the script belongs to, or null (0.43.0).</summary>
    internal static FormKey? Held(PexObject o, string variable, Dictionary<string, FormKey> filled) =>
        o.Properties.FirstOrDefault(p => p.AutoVar?.Equals(variable, StringComparison.OrdinalIgnoreCase) == true) is { } auto && filled.TryGetValue(auto.Name, out var fk) ? fk : null;

    /// <summary>Every script of a record with where it is: "" for an attached one, "fragments", or "alias 5".</summary>
    public static IEnumerable<(IScriptEntryGetter Entry, string Place)> Entries(IMajorRecordGetter rec)
    {
        if (rec is not IHaveVirtualMachineAdapterGetter { VirtualMachineAdapter: { } vm }) yield break;
        foreach (var s in vm.Scripts) yield return (s, "");
        // the fragment script (QF_, TIF_, SF_, PF_, PRKF_, TMF_ ...) has its own properties
        if (Fragment(vm) is { } frag) yield return (frag, "fragments");
        if (vm is IQuestAdapterGetter q)
            foreach (var a in q.Aliases) foreach (var s in a.Scripts) yield return (s, $"alias {a.Property.Alias}");
    }

    static IScriptEntryGetter? Fragment(IAVirtualMachineAdapterGetter vm) => vm switch
    {
        IQuestAdapterGetter q => q.Script,
        IDialogResponsesAdapterGetter d => d.ScriptFragments?.Script,
        ISceneAdapterGetter s => s.ScriptFragments?.Script,
        IPackageAdapterGetter p => p.ScriptFragments?.Script,
        IPerkAdapterGetter k => k.ScriptFragments?.Script,
        IVirtualMachineAdapterIndexedGetter x => x.ScriptFragments?.Script,
        _ => null,
    };

    static IEnumerable<IFormLinkGetter> InScript(IScriptEntryGetter s)
    {
        foreach (var p in s.Properties)
        {
            if (p is IScriptStructPropertyGetter sp)
                foreach (var e in sp.Members) foreach (var l in InMembers(e.Properties)) yield return l;
            else if (p is IScriptStructListPropertyGetter sl)
                foreach (var e in sl.Structs) foreach (var l in InMembers(e.Members)) yield return l;
        }
    }

    /// <summary>Everything linked from members of a struct, including members that are structs themselves.</summary>
    static IEnumerable<IFormLinkGetter> InMembers(IEnumerable<IScriptPropertyGetter> members)
    {
        foreach (var m in members)
        {
            switch (m)
            {
                case IScriptObjectPropertyGetter o when !o.Object.IsNull: yield return o.Object; break;
                case IScriptObjectListPropertyGetter ol:
                    foreach (var x in ol.Objects) if (!x.Object.IsNull) yield return x.Object;
                    break;
                case IScriptStructPropertyGetter sp:
                    foreach (var e in sp.Members) foreach (var l in InMembers(e.Properties)) yield return l;
                    break;
                case IScriptStructListPropertyGetter sl:
                    foreach (var e in sl.Structs) foreach (var l in InMembers(e.Members)) yield return l;
                    break;
            }
        }
    }
}
