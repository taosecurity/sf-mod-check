// The script-property check (0.37.0): part of `check`. A record's script data (VMAD) stores a value for each script
// property it fills, by name. The game matches the names and types with the compiled script when it loads the record,
// and its Papyrus log says what it couldn't use:
//   ERROR    the value doesn't fit the property's type (the game's log: "cannot be bound because ... is not the right
//            type"), so the property stays empty; a WARNING when nothing in the script or its parents uses it
//   WARNING  the script and its parents have no property of that name ("the script no longer contains that property"),
//            so the value is left out
//   WARNING  a Mandatory property has no value (the Creation Kit warns about it; the game says nothing)
//   NOTE     a script or a parent couldn't be found or read: named as not checked, never passed
// Every script of a record counts: attached scripts, the fragment script and a quest's alias scripts. What the master's
// copy of an overridden record has too isn't reported. For an official plugin the findings go to the log only.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

public sealed class ScriptProperties(ScriptProperties.Lookup look, Func<string, (PexFile? Pex, string? Problem)> scripts)
{
    public const string Rule = "script-property";
    static readonly StringComparer NoCase = StringComparer.OrdinalIgnoreCase;

    /// <summary>What the check asks about other records. Self: the plugin. SigOf: the record type a link leads to (null: no such record).
    /// Quest: a quest with its aliases. Copies: the copies of a record in the masters, the newest first. Record: any
    /// record whose scripts can be read (null: it can't be told).</summary>
    public sealed record Lookup(ModKey Self, Func<FormKey, string?> SigOf, Func<FormKey, IQuestGetter?> Quest,
        Func<IMajorRecordGetter, IEnumerable<IMajorRecordGetter>> Copies, Func<FormKey, IMajorRecordGetter?> Record);

    // the plugin's own records have no copy in a master, and looking for one makes Mutagen index every such record of the game
    IEnumerable<IMajorRecordGetter> Copies(IMajorRecordGetter rec) => rec.FormKey.ModKey == look.Self ? [] : look.Copies(rec);

    IMajorRecordGetter? Base(IMajorRecordGetter placed) => look.Record(placed is IPlacedObjectGetter o ? o.Base.FormKey : ((IPlacedNpcGetter)placed).Base.FormKey);

    // The Papyrus type of each record type. A record type that isn't here has no type of its own in the game's scripts
    // (or none is known), so a value of it isn't judged.
    static readonly Dictionary<string, string> TypeOfSig = new()
    {
        ["AACT"] = "Action", ["ACTI"] = "Activator", ["NPC_"] = "ActorBase", ["AVIF"] = "ActorValue", ["AFFE"] = "AffinityEvent", ["AMMO"] = "Ammo",
        ["ARMO"] = "Armor", ["ASTP"] = "AssociationType", ["BOOK"] = "Book", ["CAMS"] = "CameraShot", ["CELL"] = "Cell", ["CHAL"] = "Challenge",
        ["CLAS"] = "Class", ["COBJ"] = "ConstructibleObject", ["CSTY"] = "CombatStyle", ["CNDF"] = "ConditionForm", ["CONT"] = "Container", ["CURV"] = "Curve",
        ["DOOR"] = "Door", ["EFSH"] = "EffectShader", ["ENCH"] = "Enchantment", ["EXPL"] = "Explosion", ["FACT"] = "Faction", ["FLOR"] = "Flora",
        ["FLST"] = "FormList", ["FURN"] = "Furniture", ["GPOF"] = "GameplayOption", ["GLOB"] = "GlobalVariable", ["HAZD"] = "Hazard", ["HDPT"] = "HeadPart",
        ["IDLE"] = "Idle", ["IDLM"] = "IdleMarker", ["IMAD"] = "ImageSpaceModifier", ["IPDS"] = "ImpactDataSet", ["INNR"] = "InstanceNamingRules",
        ["KEYM"] = "Key", ["KYWD"] = "Keyword", ["LCRT"] = "LocationRefType", ["LCTN"] = "Location", ["LGDI"] = "LegendaryItem", ["LIGH"] = "Light",
        ["LVLI"] = "LeveledItem", ["LVLN"] = "LeveledActor", ["LVLB"] = "LeveledSpaceshipBase", ["LVSP"] = "LeveledSpell", ["MESG"] = "Message",
        ["MGEF"] = "MagicEffect", ["MISC"] = "MiscObject", ["MSTT"] = "MovableStatic", ["MUSC"] = "MusicType", ["NOTE"] = "Note", ["OMOD"] = "ObjectMod",
        ["REFR"] = "ObjectReference", ["ACHR"] = "Actor", ["OTFT"] = "Outfit", ["PACK"] = "Package", ["PKIN"] = "PackIn", ["PERK"] = "Perk", ["PNDT"] = "Planet",
        ["ALCH"] = "Potion", ["PROJ"] = "Projectile", ["QUST"] = "Quest", ["RACE"] = "Race", ["RSPJ"] = "ResearchProject", ["IRES"] = "Resource",
        ["SCEN"] = "Scene", ["GBFM"] = "SpaceshipBase", ["SPCH"] = "SpeechChallengeObject", ["SPEL"] = "Spell", ["STAT"] = "Static", ["TACT"] = "TalkingActivator",
        ["TERM"] = "Terminal", ["TMLM"] = "TerminalMenu", ["TXST"] = "TextureSet", ["DIAL"] = "Topic", ["INFO"] = "TopicInfo", ["VTYP"] = "VoiceType",
        ["WEAP"] = "Weapon", ["WTHR"] = "Weather", ["WRLD"] = "WorldSpace", ["WWED"] = "WwiseEvent",
    };
    // the script types that are the game's own: a value has them without carrying a script
    static readonly HashSet<string> Own = new(TypeOfSig.Values.Concat(["ScriptObject", "Form", "Alias", "ReferenceAlias", "LocationAlias", "RefCollectionAlias", "SpaceshipReference",
        "Ingredient", "Scroll", "ShaderParticleGeometry", "Shout", "SoulGem", "VisualEffect", "WordOfPower", "ActiveMagicEffect"]), NoCase);

    /// <summary>What each of the game's own types extends (read from the game's scripts, 1.16.244), so that they needn't be
    /// found: they have no property a record could fill.</summary>
    static string OwnParent(string own) => own.ToLowerInvariant() switch
    {
        "scriptobject" => "",
        "form" or "alias" or "activemagiceffect" => "ScriptObject",
        "referencealias" or "locationalias" or "refcollectionalias" => "Alias",
        "actor" or "spaceshipreference" => "ObjectReference",
        "flora" or "furniture" or "talkingactivator" => "Activator",
        "constructibleobject" or "key" or "soulgem" => "MiscObject",
        "locationreftype" => "Keyword",
        "movablestatic" => "Static",
        _ => "Form",
    };

    /// <summary>A script's properties, its parents' included, and the first parent that couldn't be read.</summary>
    sealed record Members(Dictionary<string, (PexProperty Property, PexObject In, bool Mandatory)> Properties, (string Script, string Why)? Unread);
    readonly Dictionary<string, Members> known = new(NoCase);
    readonly Dictionary<string, (List<string> Names, (string Script, string Why)? Unread)> chains = new(NoCase);

    /// <summary>A problem with one script of one record. Text has {0} where the property names go: the properties of one
    /// script with the same problem on the same record share a line, and so do the records with the same line.</summary>
    sealed record Problem(string Severity, string Script, string Property, string Text);

    // the script a value's type couldn't be told without, set by Fit
    (string Script, string Why)? gap;

    (List<string> Names, (string Script, string Why)? Unread) Chain(string script)
    {
        if (chains.TryGetValue(script, out var c)) return c;
        var names = new List<string>();
        (string, string)? unread = null;
        for (var cur = script; cur != "" && !names.Contains(cur, NoCase);)
        {
            names.Add(cur);
            if (Own.Contains(cur)) { cur = OwnParent(cur); continue; }
            var (pex, problem) = scripts(cur);
            if (pex == null) { unread = (cur, problem ?? "not found"); break; }
            cur = pex.Objects.FirstOrDefault()?.Parent ?? "";
        }
        return chains[script] = (names, unread);
    }

    Members Of(string script)
    {
        if (known.TryGetValue(script, out var m)) return m;
        var (names, unread) = Chain(script);
        var all = new Dictionary<string, (PexProperty, PexObject, bool)>(NoCase);
        foreach (var n in names)
        {
            if (Own.Contains(n) || scripts(n).Pex is not { } pex || pex.Objects.FirstOrDefault() is not { } o) continue;
            var bit = pex.UserFlags.Where(f => f.Name.Equals("mandatory", StringComparison.OrdinalIgnoreCase)).Select(f => 1u << f.Bit).FirstOrDefault();
            foreach (var p in o.Properties) all.TryAdd(p.Name, (p, o, (p.UserFlags & bit) != 0));
        }
        return known[script] = new(all, unread);
    }

    enum Fits { Yes, No, Unknown }

    static string KindOf(IScriptPropertyGetter p) => p switch
    {
        IScriptObjectPropertyGetter => "object", IScriptStringPropertyGetter => "String", IScriptIntPropertyGetter => "Int",
        IScriptFloatPropertyGetter => "Float", IScriptBoolPropertyGetter => "Bool", IScriptStructPropertyGetter => "struct",
        IScriptObjectListPropertyGetter => "object[]", IScriptStringListPropertyGetter => "String[]", IScriptIntListPropertyGetter => "Int[]",
        IScriptFloatListPropertyGetter => "Float[]", IScriptBoolListPropertyGetter => "Bool[]", IScriptStructListPropertyGetter => "struct[]",
        _ => "",   // no value
    };

    static string KindOf(string type)
    {
        var array = type.EndsWith("[]", StringComparison.Ordinal) ? "[]" : "";
        var one = type[..^array.Length];
        return (one.Contains('#') ? "struct" : one.ToLowerInvariant() switch { "int" => "Int", "float" => "Float", "bool" => "Bool", "string" => "String", "var" => "Var", _ => "object" }) + array;
    }

    /// <summary>Whether a value fits the type the script gives the property, and what it is when it doesn't.</summary>
    (Fits Fit, string Got) Fit(string type, IScriptPropertyGetter p)
    {
        var kind = KindOf(p);
        if (kind == "") return (Fits.Yes, "");
        var want = KindOf(type);
        if (kind != want) return (Fits.No, $"{Conflict.Impact.WithArticle(kind)} value");
        var one = type.EndsWith("[]", StringComparison.Ordinal) ? type[..^2] : type;
        return p switch
        {
            IScriptObjectPropertyGetter o => Object(one, o),
            IScriptObjectListPropertyGetter l => Worst(l.Objects.Select(o => Object(one, o))),
            IScriptStructPropertyGetter s => Worst(s.Members.SelectMany(m => m.Properties).Select(m => Member(one, m))),
            IScriptStructListPropertyGetter s => Worst(s.Structs.SelectMany(m => m.Members).Select(m => Member(one, m))),
            _ => (Fits.Yes, ""),
        };
    }

    static (Fits, string) Worst(IEnumerable<(Fits Fit, string Got)> all)
    {
        var worst = (Fit: Fits.Yes, Got: "");
        foreach (var f in all)
            if (f.Fit == Fits.No) return f;
            else if (f.Fit == Fits.Unknown) worst = f;
        return worst;
    }

    (Fits, string) Member(string type, IScriptPropertyGetter value)
    {
        var at = type.IndexOf('#');
        if (scripts(type[..at]) is not { Pex: { } pex }) { gap = (type[..at], scripts(type[..at]).Problem ?? "not found"); return (Fits.Unknown, type[..at]); }
        var s = pex.Objects.SelectMany(o => o.Structs).FirstOrDefault(s => s.Name.Equals(type[(at + 1)..], StringComparison.OrdinalIgnoreCase));
        if (s == null) return (Fits.Unknown, type);
        if (s.Members.FirstOrDefault(m => m.Name.Equals(value.Name, StringComparison.OrdinalIgnoreCase)) is not { } member)
            return (Fits.No, $"a struct value with a member {value.Name}, which {s.Name} doesn't have");
        // the links check doesn't see a link inside a struct, so one to a record that doesn't exist is named here
        if (value is IScriptObjectPropertyGetter { Object.IsNull: false } o && look.SigOf(o.Object.FormKey) == null)
            return (Fits.No, $"a struct value whose {member.Name} is {o.Object.FormKey}, which doesn't exist");
        var (fit, got) = Fit(member.Type, value);
        return (fit, fit == Fits.No ? $"a struct value whose {member.Name}, declared {member.Type}, is {got}" : got);
    }

    (Fits, string) Object(string type, IScriptObjectPropertyGetter o)
    {
        if (o.Object.IsNull) return (Fits.Yes, "");
        var fk = o.Object.FormKey;
        if (look.SigOf(fk) is not { } sig) return (Fits.Unknown, $"{fk}, which doesn't exist");
        string have, what;
        Func<(List<string>? Scripts, string Why)> carried;
        if (sig == "QUST" && o.Alias >= 0)
        {
            if (look.Quest(fk) is not { } q) return (Fits.Unknown, $"{fk}");
            what = $"alias {o.Alias} of {fk}";
            if (AliasTypes(q).FirstOrDefault(a => a.Id == o.Alias).Type is not { } aliasType) return (Fits.No, $"{what}, which that quest doesn't have");
            have = aliasType;
            what += $" ({have})";
            carried = () => (Copies(q).Prepend(q).OfType<IQuestGetter>().SelectMany(c => c.VirtualMachineAdapter?.Aliases ?? [])
                .Where(a => a.Property.Alias == o.Alias).SelectMany(a => a.Scripts).Select(s => s.Name).ToList(), "");
        }
        else
        {
            what = $"{fk} ({sig})";
            if (!TypeOfSig.TryGetValue(sig, out var t)) return (Fits.Unknown, what);
            have = t;
            carried = () => Scripts(fk);
        }
        var (haveChain, _) = Chain(have);
        if (haveChain.Contains(type, NoCase)) return (Fits.Yes, "");
        var (names, unread) = Chain(type);
        var own = names.FirstOrDefault(Own.Contains);
        if (own == null) { gap = unread; return (Fits.Unknown, type); }
        if (sig == "REFR" && own.Equals("SpaceshipReference", StringComparison.OrdinalIgnoreCase)) return (Fits.Unknown, what);
        if (!haveChain.Contains(own, NoCase)) return (Fits.No, what);
        var (on, why) = carried();
        if (on == null) return (Fits.Unknown, why);
        var carriedChains = on.Select(Chain).ToList();
        if (carriedChains.Any(c => c.Names.Contains(type, NoCase))) return (Fits.Yes, "");
        // a script that can't be read may extend the one asked for
        if (carriedChains.FirstOrDefault(c => c.Unread != null).Unread is { } hidden) { gap = hidden; return (Fits.Unknown, hidden.Script); }
        return (Fits.No, $"{what}, which has no script of that type");
    }

    static IEnumerable<(long Id, string Type)> AliasTypes(IQuestGetter q)
    {
        foreach (var a in q.Aliases ?? [])
            switch (a)
            {
                case IQuestReferenceAliasGetter r: yield return (r.ID, "ReferenceAlias"); break;
                case IQuestLocationAliasGetter l: yield return (l.ID, "LocationAlias"); break;
                case IQuestCollectionAliasGetter c:
                    foreach (var e in c.Collection)
                    {
                        if (e.ID is { } id) yield return (id, "RefCollectionAlias");
                        yield return (e.ReferenceAlias.ID, "ReferenceAlias");
                    }
                    break;
            }
    }

    /// <summary>The scripts on a record: its own, those of the copies under a partial form, and its base object's. Null
    /// when that can't be told.</summary>
    (List<string>? Scripts, string Why) Scripts(FormKey fk)
    {
        if (look.Record(fk) is not { } rec) return (null, $"{fk} isn't read");
        var all = Attached(rec).Select(s => s.Name).ToList();
        if (rec is IPlacedObjectGetter or IPlacedNpcGetter)
        {
            if (Base(rec) is not { } b) return (null, $"the base object of {fk} isn't read");
            if (b is INpcGetter { DefaultTemplate.IsNull: false }) return (null, $"{fk} may get scripts from an actor template");
            all.AddRange(Attached(b).Select(s => s.Name));
        }
        return (all, "");
    }

    /// <summary>The scripts attached to a record, with those of the copies under a partial form.</summary>
    IEnumerable<IScriptEntryGetter> Attached(IMajorRecordGetter rec) =>
        Layers(rec).SelectMany(r => (r as IHaveVirtualMachineAdapterGetter)?.VirtualMachineAdapter?.Scripts ?? []).Where(Counts);

    IEnumerable<IMajorRecordGetter> Layers(IMajorRecordGetter rec)
    {
        yield return rec;
        if (!Rules.IsPartial(rec)) yield break;
        foreach (var c in Copies(rec)) { yield return c; if (!Rules.IsPartial(c)) yield break; }
    }

    static bool Counts(IScriptEntryGetter s) => !string.IsNullOrWhiteSpace(s.Name) && s.Flags is ScriptEntry.Flag.Local or ScriptEntry.Flag.Inherited;

    /// <summary>Whether code in the script or a parent reads or sets the property: a child script does it by the property's
    /// name, the script that has it by the variable behind it.</summary>
    bool Used(string script, PexProperty p) => Chain(script).Names.Where(n => !Own.Contains(n)).SelectMany(n => scripts(n).Pex?.Objects ?? []).SelectMany(o => o.Functions())
        .SelectMany(f => f.Code).SelectMany(i => i.Args.Concat(i.Extra)).Any(a => a.IsIdent && (NoCase.Equals(a.Text, p.Name) || NoCase.Equals(a.Text, p.AutoVar)));

    static bool Filled(IScriptPropertyGetter p) => p.Flags != ScriptProperty.Flag.Removed && p switch
    {
        IScriptObjectPropertyGetter o => !o.Object.IsNull,
        _ => KindOf(p) != "",
    };

    public void Check(IEnumerable<IMajorRecordGetter> records, bool official, Func<IMajorRecordGetter, string> name, Action<string, string, string> add)
    {
        if (official && !Log.On) return;
        var found = new List<(Problem P, string Record)>();
        var notChecked = new List<(string Record, string Script, string Why)>();
        int entries = 0, values = 0, unknown = 0, inherited = 0;
        foreach (var rec in records)
        {
            if (rec.IsDeleted) continue;
            List<(IScriptEntryGetter Entry, string Place)>? under = null;
            foreach (var (entry, place) in ScriptStructLinks.Entries(rec))
            {
                if (!Counts(entry)) continue;
                entries++;
                var script = entry.Name.Trim();
                var where = place == "" ? name(rec) : $"{name(rec)} ({place})";
                if (scripts(script).Pex == null) { notChecked.Add((where, script, scripts(script).Problem ?? "not found")); continue; }
                var members = Of(script);
                if (members.Unread is { } parent) notChecked.Add((where, parent.Script, parent.Why));
                IScriptEntryGetter? Under(IEnumerable<(IScriptEntryGetter Entry, string Place)> l) =>
                    l.FirstOrDefault(u => u.Place == place && u.Entry.Name.Trim().Equals(script, StringComparison.OrdinalIgnoreCase)).Entry;
                // the master's copy of an overridden record, looked up only for a problem
                bool Same(Func<IScriptEntryGetter, bool> alike)
                {
                    under ??= Copies(rec).Take(1).SelectMany(ScriptStructLinks.Entries).ToList();
                    if (Under(under) is not { } u || !alike(u)) return false;
                    inherited++;
                    return true;
                }
                foreach (var p in entry.Properties)
                {
                    if (p.Flags == ScriptProperty.Flag.Removed) continue;
                    values++;
                    if (!members.Properties.TryGetValue(p.Name, out var m))
                    {
                        if (members.Unread == null && !Same(e => e.Properties.Any(x => x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase))))
                            found.Add((new("WARNING", script, p.Name, "no such property in the script or its parents, so the game leaves the value out: {0}"), where));
                        continue;
                    }
                    gap = null;
                    var (fit, got) = Fit(m.Property.Type, p);
                    if (fit == Fits.Unknown && gap is { } g) notChecked.Add((where, g.Script, g.Why));
                    if (fit == Fits.Unknown) { unknown++; Log.Write($"script properties: {where}: {script}.{p.Name} ({m.Property.Type}): its value's type can't be told ({got})"); }
                    if (fit == Fits.No && !Same(e => e.Properties.Any(x => x.Equals(p))))
                    {
                        var used = Used(script, m.Property);
                        found.Add((new(used ? "ERROR" : "WARNING", script, p.Name, $"{{0}} is declared {m.Property.Type}, but the value is {got}, so it stays empty" + (used ? "" : " (nothing in the script uses it)")), where));
                    }
                }
                // a value on a placed object's base, or on the copies under a partial form, counts too
                HashSet<string>? filled = null;
                foreach (var (n, m) in members.Properties)
                {
                    if (!m.Mandatory || HasDefault(m.In, m.Property)) continue;
                    filled ??= FilledOn(rec, entry, place, script);
                    if (filled == null) { unknown++; Log.Write($"script properties: {where}: {script} is inherited, and the copy it comes from isn't read, so its Mandatory properties aren't checked"); break; }
                    if (filled.Contains(n) || Same(e => !e.Properties.Any(x => Filled(x) && x.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))) continue;
                    found.Add((new("WARNING", script, m.Property.Name, "Mandatory, but with no value: {0}"), where));
                }
            }
        }
        static string Some(IEnumerable<string> all)
        {
            var l = all.Distinct().ToList();
            return string.Join(", ", l.Take(5)) + (l.Count > 5 ? $" and {l.Count - 5} more" : "");
        }
        var lines = found.GroupBy(f => (f.Record, f.P.Severity, Script: f.P.Script.ToLowerInvariant(), f.P.Text))
            .Select(g => (g.Key.Record, g.Key.Severity, g.First().P.Script, Text: g.Key.Text.Replace("{0}", string.Join(", ", g.Select(f => f.P.Property)))))
            .GroupBy(l => (l.Severity, Script: l.Script.ToLowerInvariant(), l.Text));
        foreach (var l in lines)
        {
            var text = SafeText.OneLine($"{l.First().Script} on {Some(l.Select(x => x.Record))}: {l.Key.Text}");
            if (official) Log.Write($"script properties: {l.Key.Severity} {text} (official plugin: log only)");
            else add(l.Key.Severity, Rule, text);
        }
        foreach (var n in notChecked) Log.Write($"script properties: {n.Record} not checked: {n.Script}: {n.Why}");
        Log.Write($"script properties: {entries} script(s) with {values} value(s) checked, {found.Count} problem(s), {inherited} the master's copy has too, {unknown} value(s) whose type can't be told, {notChecked.Count} not checked");
        if (notChecked.Count == 0 || official) return;
        add("NOTE", Rule, SafeText.OneLine($"script properties not checked, or only partly, on {notChecked.Select(n => n.Record).Distinct().Count()} record(s), because a script couldn't be found or read " +
            $"({Some(notChecked.Select(n => $"{n.Script}: {n.Why}"))}): {Some(notChecked.Select(n => n.Record))}"));
    }

    static bool HasDefault(PexObject o, PexProperty p) =>
        p.AutoVar == null || o.Variables.FirstOrDefault(v => v.Name.Equals(p.AutoVar, StringComparison.OrdinalIgnoreCase)) is { Value.Kind: not PexValueKind.None };

    /// <summary>The script's properties with a value on the record, on the copies under a partial form or on its base object.
    /// Null for a script marked as inherited when none of those has it: an actor can get it from its template.</summary>
    HashSet<string>? FilledOn(IMajorRecordGetter rec, IScriptEntryGetter entry, string place, string script)
    {
        var all = new List<IScriptEntryGetter> { entry };
        foreach (var l in Layers(rec).Skip(1))
            all.AddRange(ScriptStructLinks.Entries(l).Where(e => e.Place == place && Counts(e.Entry)).Select(e => e.Entry));
        if (rec is IPlacedObjectGetter or IPlacedNpcGetter && Base(rec) is { } b) all.AddRange(Attached(b));
        all.RemoveAll(e => !NoCase.Equals(e.Name.Trim(), script));
        return all.Count == 1 && entry.Flags == ScriptEntry.Flag.Inherited ? null : all.SelectMany(e => e.Properties).Where(Filled).Select(p => p.Name).ToHashSet(NoCase);
    }
}
