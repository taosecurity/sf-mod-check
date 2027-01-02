// sf-mod-check: what a partial form holds, for spec-check (0.38.1). A partial form carries only the fields it changes, and the game keeps
// the earlier copy's value for the rest. A 0, a false, an empty text or an empty list that its file holds is a value it sets; since 0.44.0 find,
// conflict and patch ask here too (FieldCompare.Provides).
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck.Conflict;

namespace SfModCheck;

/// <summary>A field whose value the plugins' files don't show, or show and Mutagen can't give, with the reason in plain words.</summary>
sealed class PartialInDoubt(string why) : Exception(why);

static class PartialForm
{
    /// <summary>The record types that public definitions give the flag "Partial Form" to, and the only ones that partial forms in real plugins
    /// are of (NOTES.md, 0.38.1, module M20). spec-check compares no partial form of another type, so nothing below is asked about one.</summary>
    public static bool IsKnown(IMajorRecordGetter r) => r is ICellGetter or IDialogTopicGetter or ILocationGetter or IQuestGetter or IWorldspaceGetter;

    /// <summary>Whether a record's own copy holds a field; null when that can't be told.</summary>
    public static bool? Holds(IMajorRecordGetter r, PropertyInfo p)
    {
        // the record's header is always its own
        if (!FieldCompare.IsPartial(r) || p.Name is "MajorRecordFlagsRaw" or "IsDeleted") return true;
        if (SharedBy(r, p) != null) return null;
        if (PlaceOf(r, p) is not { } place) return Held(r, p, FieldCompare.Get(p, r));
        return Signatures(r) is not { } has ? null : place.Subrecords.Split(' ').Any(has.Contains) ? true : place.Count != null && has.Contains(place.Count) ? null : false;
    }

    /// <summary>Whether a partial copy's file holds a field that reads as 0, false or empty (0.44.0). False as well when that can't be told (Doubt).
    /// The header's flags and a copy that wasn't read from a file don't count.</summary>
    public static bool SetsEmpty(IMajorRecordGetter r, PropertyInfo p) =>
        p.Name is not ("MajorRecordFlagsRaw" or "IsDeleted") && Signatures(r) != null && Holds(r, p) == true && !PassedOver(r, p);

    /// <summary>Why it isn't known what a partial copy sets a field to, or null when its file says (0.44.0). Always: the copy has a value that Mutagen gives to another field or
    /// to none, so the doubt stands whatever the earlier copies have. Otherwise the copy empties the field or leaves it out, which is the same over an empty one.</summary>
    public static (string Why, bool Always)? Doubt(string plugin, IMajorRecordGetter r, PropertyInfo p)
    {
        if (!FieldCompare.IsPartial(r) || p.Name is "MajorRecordFlagsRaw" or "IsDeleted" || Signatures(r) == null) return null;
        if ((WhyShared(plugin, r, p) ?? WhyUnread(plugin, r, p)) is { } why) return (why, true);
        // without a count it is one of the four numbers that no subrecord holds (PartialDefaultFieldTests names them)
        return PlaceOf(r, p)?.Count is { } count && Holds(r, p) == null && FieldCompare.IsEmpty(FieldCompare.Get(p, r)) ? (Unsure(plugin, count), false) : null;
    }

    /// <summary>Whether a partial copy has none of the subrecords that a field is stored in. Some of Mutagen's readers fail on such a field (an NPC's flags).</summary>
    public static bool LeavesOut(IMajorRecordGetter r, PropertyInfo p) =>
        FieldCompare.IsPartial(r) && PlaceOf(r, p) is { } place && Signatures(r) is { } has && !place.Subrecords.Split(' ').Any(has.Contains) && !(place.Count != null && has.Contains(place.Count));

    /// <summary>What a partial copy sets, in the names that find shows (0.44.0). Unread: fields that Mutagen can't read, so nobody knows. Unsure: those in
    /// doubt (Doubt). OffsetData and the
    /// other two that the Creation Kit makes anew are named too, although nothing compares them.</summary>
    internal sealed record SetFields(List<string> Names, List<string> Unread, List<string> Unsure)
    {
        public string Text => (Names.Count == 0 ? "no field" : Names is ["EditorID"] && Unsure.Count == 0 ? "no field but its EditorID" : string.Join(", ", Names))
            + (Unread.Count > 0 ? $"; can't be read: {string.Join(", ", Unread)}" : "") + (Unsure.Count > 0 ? $"; not known whether it sets: {string.Join(", ", Unsure)}" : "");
    }

    public static SetFields Sets(IMajorRecordGetter r)
    {
        var found = new SetFields([], [], []);
        foreach (var p in FieldsOf(r))
            try { if (Doubt("", r, p) != null) found.Unsure.Add(Misread.NameOf(p)); else if (FieldCompare.Provides(r, p, out _)) found.Names.Add(Misread.NameOf(p)); }
            catch (Exception e) when (Fatal.Recoverable(e)) { found.Unread.Add(Misread.NameOf(p)); }
        return found;
    }

    /// <summary>A record's fields, with those that the Creation Kit makes anew and without the quest reader's own bookkeeping and the number in the header of a quest's or a
    /// topic's child group.</summary>
    internal static IEnumerable<PropertyInfo> FieldsOf(IMajorRecordGetter r) =>
        FieldCompare.Fields(r.GetType()).Concat(FieldCompare.MadeAnew.Select(r.GetType().GetProperty).OfType<PropertyInfo>())
            .Where(p => p.Name != "QuestSubGroupTriggerSpecs" && !(p.Name == "Unknown" && r is IQuestGetter or IDialogTopicGetter));

    static string Unsure(string plugin, string? count) => $"{plugin} has a partial form of this record, " + (count == null ? "and its file doesn't show whether it sets this field to nothing or leaves it out"
        : $"which has the list's count ({count}) and none of its entries. The library that reads plugins doesn't read the count, so it isn't known whether the form empties the list") + ": look at the record in the Creation Kit";

    /// <summary>The subrecord name that a partial copy has for this field or for another one, with nothing in the copy to say for which. Mutagen
    /// gives the first of them to the first field. For a location that is right when the copy has one for each field, and when a subrecord that
    /// stands between the two is there: behind the one that is meant, or in front of it. For other types one for each field isn't enough (two in a
    /// row can both be the first field's), and spec-check compares no partial form of them.</summary>
    static string? SharedBy(IMajorRecordGetter r, PropertyInfo p) => !FieldCompare.IsPartial(r) ? null :
        Twins.FirstOrDefault(t => t.Type == r.Registration.ClassType.Name && t.Fields.Split(' ') is { } fields && fields.Contains(p.Name)
            && Signatures(r) is { } has && has.Count(x => x == t.Subrecord) is var n && n > 0 && n < fields.Length && !(t.Between?.Split(' ').Any(has.Contains) ?? false))?.Subrecord;

    /// <summary>Refuses a field that the copy may set, when nothing says so.</summary>
    static void Refuse((PluginInfo Plugin, IMajorRecordGetter Rec) copy, PropertyInfo p)
    {
        if (WhyShared(copy.Plugin.FileName, copy.Rec, p) is { } why) throw new PartialInDoubt(why);
    }

    static string? WhyShared(string plugin, IMajorRecordGetter r, PropertyInfo p) => SharedBy(r, p) is not { } sub ? null :
        $"the library that reads plugins has more than one field stored under the name {sub} in this record type, and it can't be trusted to tell which one the partial form in {plugin} sets: look at the record in the Creation Kit";

    /// <summary>Refuses a field that the copy sets and Mutagen doesn't give.</summary>
    static void RefuseUnread((PluginInfo Plugin, IMajorRecordGetter Rec) copy, PropertyInfo p)
    {
        if (WhyUnread(copy.Plugin.FileName, copy.Rec, p) is { } why) throw new PartialInDoubt(why);
    }

    static string? WhyUnread(string plugin, IMajorRecordGetter r, PropertyInfo p) => !PassedOver(r, p) || Holds(r, p) != true ? null :
        $"{plugin} has a partial form of this record that sets this field, but the library that reads plugins gives the field only when the form has {PlaceOf(r, p)!.Needs} too, and it has none: look at the record in the Creation Kit";

    /// <summary>Mutagen doesn't give this field of a partial copy, because the subrecord it needs for that isn't there.</summary>
    static bool PassedOver(IMajorRecordGetter r, PropertyInfo p) => FieldCompare.IsPartial(r) && PlaceOf(r, p)?.Needs is { } needs && Signatures(r)?.Contains(needs) != true;

    static Place? PlaceOf(IMajorRecordGetter r, PropertyInfo p) => ByField.GetValueOrDefault((r.Registration.ClassType.Name, p.Name));

    /// <summary>Copies of one record. An object mod's class is named in its DATA, so Mutagen reads a partial form without one as
    /// UnknownObjectModification; it is the same record all the same.</summary>
    public static bool Same(IMajorRecordGetter a, IMajorRecordGetter b) => a.GetType() == b.GetType() || a is IAObjectModificationGetter && b is IAObjectModificationGetter;

    /// <summary>The class that a record's fields are looked up in: the newest copy's, or for an object mod the newest one's that has a DATA.</summary>
    public static Type ClassOf(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies) =>
        (copies.LastOrDefault(c => Same(c.Rec, copies[^1].Rec) && !(c.Rec is IUnknownObjectModificationGetter && FieldCompare.IsPartial(c.Rec)
            && Signatures(c.Rec)?.Contains("DATA") == false)).Rec ?? copies[^1].Rec).GetType();

    /// <summary>A field in a copy's own class, by its name.</summary>
    public static PropertyInfo? In(IMajorRecordGetter r, PropertyInfo p) => p.DeclaringType!.IsInstanceOfType(r) ? p : FieldCompare.Fields(r.GetType()).FirstOrDefault(x => x.Name == p.Name);

    /// <summary>The record's EditorID: a partial form without one keeps the earlier copy's.</summary>
    public static string? EditorId(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies)
    {
        for (int i = copies.Count - 1; i >= 0 && Same(copies[i].Rec, copies[^1].Rec); i--)
        {
            if (copies[i].Rec.EditorID is { Length: > 0 } id) return id;
            if (!FieldCompare.IsPartial(copies[i].Rec)) break;
        }
        return null;
    }

    /// <summary>What Mutagen's reader shows: its own mark (FieldCompare.IsHeld), a value, or a list with no entries. A list that the file doesn't
    /// hold is null where the class allows that, and otherwise an empty array. Null for a 0, an empty text or a null link without a mark.</summary>
    static bool? Held(object r, PropertyInfo p, object? v)
    {
        if (FieldCompare.TestOf(r.GetType(), p.Name) is { } mark) return mark(r) && (v != null || Nullable.GetUnderlyingType(p.PropertyType) == null);
        if (Nullable.GetUnderlyingType(p.PropertyType) != null) return v != null;
        if (v is null || !FieldCompare.IsEmpty(v)) return v is not null;
        return v is IEnumerable and not string ? v is not Array || MayBeNull(p) : null;
    }

    static readonly Dictionary<PropertyInfo, bool> Nullables = [];

    static bool MayBeNull(PropertyInfo p)
    {
        lock (Nullables) return Nullables.TryGetValue(p, out var known) ? known : Nullables[p] = new NullabilityInfoContext().Create(p).ReadState == NullabilityState.Nullable;
    }

    /// <summary>The subrecords that a field is stored in (any one of them holds it), for a field that Mutagen gives the same way when the file has a
    /// 0 there and when it has nothing, or that it passes over. Needs: one without which Mutagen doesn't give the field (of a worldspace's parent it
    /// passes over the flags in PNAM then). Count: the number of a list's entries. Mutagen doesn't read it, so nothing proves that a form with a count
    /// and no entries holds an empty list. Every row was proved for 0.38.1 by changing one subrecord at a time, and the
    /// counts by what Mutagen writes.</summary>
    internal sealed record Place(string Type, string Field, string Subrecords, string? Needs = null, string? Count = null);

    internal static readonly Place[] Places =
    [
        .. from t in new[] { "LeveledItem", "LeveledNpc", "LeveledPackIn", "LeveledSpaceCell" } select new Place(t, "ChanceNone", "LVLD"),
        .. from n in new[] { "PhaseLength", "SunriseBegin", "SunriseEnd", "SunsetBegin", "SunsetEnd" } select new Place("Climate", n, "TNAM"),
        new("Book", "Flags", "DNAM", Needs: "DATA"), new("Book", "Teaches", "DNAM", Needs: "DATA"),
        new("MagicEffect", "DATADataTypeState", "DATA"), new("ProjectedDecal", "DATADataTypeState", "DATA"),
        new("BendableSpline", "DNAMDataTypeState", "DNAM"), new("Static", "DNAMDataTypeState", "DNAM"),
        new("ColorRecord", "Flags", "FNAM"),
        new("Npc", "Flags", "ACBS"), new("Npc", "Level", "ACBS"),
        new("Worldspace", "ObjectBoundsMin", "NAM0"), new("Worldspace", "ObjectBoundsMax", "NAM9"),
        new("Worldspace", "Parent", "WNAM PNAM", Needs: "WNAM"),
        new("Package", "PackageTemplate", "PKCU"), new("Package", "DataInputVersion", "PKCU"),
        new("Package", "Data", "UNAM", Count: "PKCU"),   // the number of its entries stands in PKCU before the template
        .. from t in new[] { "Arrow", "Barrier", "Beam", "Cone", "Flame", "Missile", "Trap" } select new Place("Placed" + t, "Projectile", "NAME"),
        new("PlacedHazard", "Hazard", "NAME"),
        new("PlacedObject", "LightColors", "XLCD"),
        new("Race", "BipedObjects", "NAME"),
        new("IdleMarker", "Animations", "IDLA", Count: "IDLC"),
        new("DialogTopic", "TopicInfoList", "TIFL", Count: "TIFC"),
        new("SecondaryDamageList", "Damages", "DAMA", Count: "ITMC"),
        new("StoryManagerQuestNode", "Quests", "NNAM RNAM", Count: "QNAM"),
        .. from t in new[] { "Armor", "Flora", "Npc", "Object", "UnknownObject", "Weapon" }
           from n in new[] { "AttachPoint", "AttachParentSlots", "DataName", "Includes", "LevelTierScaledOffset", "MaxRank", "Properties", "Unknown", "Unknown2", "Unknown3" }
           select new Place(t + "Modification", n, "DATA"),
        new("UnknownObjectModification", "ObjectModificationTargetName", "DATA"),
    ];

    /// <summary>A subrecord name that Mutagen's reader has for more than one field of a record type, in the order of the fields. Between: subrecords
    /// that stand between the two, for the one type that has partial forms with a single one (a location's PRPS). The whole list,
    /// and Between, were found for 0.38.1 by asking the reader about every record type.</summary>
    internal sealed record Twin(string Type, string Subrecord, string Fields, string? Between = null);

    internal static readonly Twin[] Twins =
    [
        new("Location", "PRPS", "Properties Properties2", "ACEP ACID ACPR ACSR ACUN ACUR FULL KSIZ KWDA LCEC LCEP LCID LCPR LCSR LCUN LCUR RCPR RCSR RCUR"),
        new("Location", "RCUR", "RemovedUniqueBaseForms RemovedUniqueNpcs"),
        new("Ammunition", "FLLD", "Model LightLayer"), new("MaterialType", "FLLD", "Model ModelData"), new("Projectile", "FLLD", "Model FLLD"),
        new("Weapon", "FLLD", "Model FirstPersonModel"), new("LegendaryItem", "FLLD", "FLLD Model"),
        new("ArmorAddon", "FLLD", "WorldModel ExtraLightLayers"),
        new("Biome", "KSIZ", "Keywords MarkerObjectKeywords"), new("Biome", "KWDA", "Keywords MarkerObjectKeywords"),
        new("MoveableStatic", "PTT2", "Transforms Transforms2"),
        new("ObjectEffect", "MAGF", "MAGF Effects"), new("ObjectEffect", "MUID", "MUID Effects"), new("Spell", "MAGF", "MAGF Effects"), new("Spell", "MUID", "MUID Effects"),
        new("PackIn", "OPDS", "ObjectPaletteDefaults ObjectPlacementDefaults2"),
        new("Planet", "CNAM", "MasterWorldspaces BodyType"), new("Planet", "FNAM", "SurfaceTree OrbitedData"), new("Planet", "GNAM", "ScanWorldspaceMultiplier GalaxyData"),
        new("Race", "FNAM", "SkeletalModel ChargenAndSkintones HeadPartsAndBoneModifiers"), new("Race", "MNAM", "SkeletalModel ChargenAndSkintones HeadPartsAndBoneModifiers"),
        new("SceneCollection", "VNAM", "VNAM VNAM2"),
        new("SurfaceTree", "FNAM", "SurfacePatterns SurfacePatterns2"), new("SurfaceTree", "GNAM", "GNAM GNAM2"),
    ];

    static readonly Dictionary<(string, string), Place> ByField = Places.ToDictionary(p => (p.Type, p.Field));

    static readonly FieldInfo? Stored = typeof(StarfieldMod).Assembly.GetType("Mutagen.Bethesda.Starfield.MiscItemBinaryOverlay")?.BaseType is { } t ? FieldOf(t, "_recordData") : null;

    static FieldInfo? FieldOf(Type? t, string name)
    {
        for (; t != null; t = t.BaseType) if (t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is { } f) return f;
        return null;
    }

    /// <summary>A record's fields as they are stored; null for a record that wasn't read from a file (0.44.0).</summary>
    internal static ReadOnlyMemorySlice<byte>? Body(IMajorRecordGetter r) => Stored?.DeclaringType!.IsInstanceOfType(r) == true && Stored.GetValue(r) is ReadOnlyMemorySlice<byte> data ? data : default(ReadOnlyMemorySlice<byte>?);

    static readonly ConditionalWeakTable<IMajorRecordGetter, IReadOnlyList<string>?> Walked = [];

    /// <summary>The subrecords in a record's own copy, in the file's order, without those inside its components; null when its bytes aren't at hand.
    /// Every field asks for them, so they are read once for each record object.</summary>
    static IReadOnlyList<string>? Signatures(IMajorRecordGetter r) => Walked.GetValue(r, Walk);

    static List<string>? Walk(IMajorRecordGetter r)
    {
        if (Body(r) is not { } data) return null;
        var found = new List<string>();
        var inside = false;
        long big = -1;
        for (int at = 0; at + 6 <= data.Length;)
        {
            var sig = Encoding.Latin1.GetString(data.Span.Slice(at, 4));
            long size = big >= 0 ? big : BitConverter.ToUInt16(data.Span.Slice(at + 4, 2));
            big = sig == "XXXX" && size == 4 && at + 10 <= data.Length ? BitConverter.ToUInt32(data.Span.Slice(at + 6, 4)) : -1;
            if (sig == "BFCB") inside = true;
            if (!inside) found.Add(sig);
            if (sig == "BFCE") inside = false;
            if (at + 6 + size > data.Length) return null;
            at += 6 + (int)size;
        }
        return found;
    }

    /// <summary>A top-level field's value as the game has it, and the copy it is from: the newest copy that holds the field. The last copy's own
    /// when none does.</summary>
    public static (object? Value, int From) Value(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, PropertyInfo p)
    {
        string? unsure = null, count = null;
        for (int i = copies.Count - 1; i >= 0 && Same(copies[i].Rec, copies[^1].Rec); i--)
        {
            if (In(copies[i].Rec, p) is not { } own) continue;
            Refuse(copies[i], own);
            var held = Holds(copies[i].Rec, own);
            if (held == null && unsure == null) (unsure, count) = (copies[i].Plugin.FileName, PlaceOf(copies[i].Rec, own)?.Count);
            if (held != true) continue;
            RefuseUnread(copies[i], own);
            var v = Read(copies[i], own);
            if (unsure != null && !FieldCompare.IsEmpty(v)) throw new PartialInDoubt(Unsure(unsure, count));
            return (Misread.Own(copies[i].Rec, p.Name, v), i);
        }
        return (In(copies[^1].Rec, p) is { } last ? Misread.Own(copies[^1].Rec, p.Name, Read(copies[^1], last)) : null, copies.Count - 1);
    }

    /// <summary>A field of one copy. Where the subrecord that has it is missing, some of Mutagen's readers fail with a message about their code.</summary>
    static object? Read((PluginInfo Plugin, IMajorRecordGetter Rec) copy, PropertyInfo p)
    {
        try { return FieldCompare.Get(p, copy.Rec); }
        catch (Exception e) when (Fatal.Recoverable(e) && PlaceOf(copy.Rec, p) is { } place && Signatures(copy.Rec) is { } has && !place.Subrecords.Split(' ').Any(has.Contains))
        {
            throw new PartialInDoubt($"this field is stored in {place.Subrecords.Replace(" ", " or ")}, and the record in {copy.Plugin.FileName} has none");
        }
    }

    /// <summary>A field of one copy, for the parts that a later copy leaves out; null when this copy leaves out the whole field. A subrecord name
    /// that fields share needs no refusal here: a location's are lists, and a list has no parts to leave out.</summary>
    public static object? Part((PluginInfo Plugin, IMajorRecordGetter Rec) copy, PropertyInfo p)
    {
        if (Holds(copy.Rec, p) == false) return null;
        RefuseUnread(copy, p);
        return FieldCompare.Get(p, copy.Rec);
    }

    /// <summary>The parts that a partial copy leaves out of a field it holds, and that the earlier copy has, each as the names that lead to it.
    /// Mutagen builds some fields from several subrecords (a model from its mesh and light layer), and the copy may have just one of them. One
    /// that is read from a single subrecord (a script list) is there whole, and a list is one value.</summary>
    public static List<string[]> LeftOut(object? part, object? whole, string name)
    {
        var left = new List<string[]>();
        Walk(part, whole, [name]);
        return left;
        void Walk(object? a, object? b, string[] path)
        {
            if (a is null || b is null || a.GetType() != b.GetType()) return;
            if (a is IEnumerable x && b is IEnumerable y && !FieldCompare.IsGendered(a.GetType()))
            {
                // the weather reader's list of fixed length, an entry for each cloud layer
                if (path is not ["Clouds"]) return;
                foreach (var ((one, other), i) in x.Cast<object?>().Zip(y.Cast<object?>()).Select((z, i) => (z, i)))
                    if (one is null && other is not null) left.Add([.. path, $"[{i}]"]); else Walk(one, other, [.. path, $"[{i}]"]);
                return;
            }
            if (a.GetType().Namespace?.StartsWith("Mutagen") != true || a is IFormLinkGetter) return;
            // a reader with this method reads subrecords; the others read one struct
            if (!FieldCompare.IsGendered(a.GetType()) && a.GetType().GetMethod("FillRecordType") is null && a is not ICloudLayerGetter) return;
            foreach (var n in FieldCompare.NestedProperties(a.GetType()))
            {
                object? va = n.GetValue(a), vb = n.GetValue(b);
                // a 0 without a mark is in the subrecord that the group starts with (a region's Priority)
                bool In(object of, object? v) => Held(of, n, v) ?? true;
                if (!In(a, va)) { if (In(b, vb)) left.Add([.. path, n.Name]); }
                else Walk(va, vb, [.. path, n.Name]);
            }
        }
    }
}
