// Fields that Mutagen 0.55.0 reads as something else than the file holds (0.37.1). Every command that shows a value, or
// compares it with a value the user gave, reads it through here. The records themselves stay as Mutagen reads them, so
// what patch and clean write doesn't change. 0.38.1: also the names that Mutagen gives a wrong value or a wrong field.
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;

namespace SfModCheck;

internal static class Misread
{
    /// <summary>The Run On numbers where Mutagen's names are one too high. 11 has no name there; it shows as its number.</summary>
    internal enum RunOn { CommandTarget = 8, EventCameraRef = 9, MyKiller = 10 }

    /// <summary>A scene's flags (0.38.1). Mutagen has Fallout 4's bits from 0x8 up, and Fallout 4's name on 0x4. The names here have the meaning
    /// of public Starfield definitions (see NOTICE); the other bits show as their
    /// number. 0x2 is the Creation Kit's "Stop quest on end": the scene's end stops the quest, and Mutagen's name reads the other way round.
    /// 0x4 has the Creation Kit wiki's label too. Those definitions have 0x400 as "Allow/Disable Dialogue Camera", so which of the two it does isn't known.
    /// How far each name is proven is in NOTES.md.</summary>
    [Flags]
    internal enum SceneFlag
    {
        BeginOnQuestStart = 0x1, StopQuestWhenSceneEnds = 0x2, TopLevelTopicsOnEnd = 0x4, Interruptable = 0x8, PlayerDialogue = 0x10, PreventPlayerExitDialogue = 0x20,
        AllowOrDisableDialogueCamera = 0x400, NoFollowerIdleChatter = 0x800, Greeting = 0x1000, TopLevel = 0x2000,
    }

    /// <summary>A line's subtitle priority (0.38.1), where Mutagen's numbers are one too high.</summary>
    internal enum SubtitlePriority { Low, Normal, High, Force }

    /// <summary>A lock's flags (0.38.1). Mutagen has this name on 0x1.</summary>
    [Flags]
    internal enum LockFlag { LeveledLock = 0x4 }

    // ---- the names that Mutagen has wrong, by number (0.38.1) ----
    // Each name below was proven by counting the official plugins' records; the public source, the counts and what does not
    // fit are in NOTES.md ("the names in Misread.cs, module N02"). A value that has no proven name shows as its number.

    /// <summary>Mutagen has Loud 0, Normal 1, Silent 2, VeryLoud 3 and Quiet 4, so nearly every name stood for another level.</summary>
    internal enum SoundLevel { None, Silent, Quiet, Normal, Loud, VeryLoud }

    /// <summary>A light's flags. Mutagen has every one of them but CanBeCarried one bit too high.</summary>
    [Flags]
    internal enum LightFlag
    {
        CanBeCarried = 0x2, OffByDefault = 0x10, DisableSpecular = 0x20, DisableDistanceAttenuation = 0x40, IsDirectSpotlight = 0x80, UsePbrValue = 0x100,
        FocusSpotlightBeam = 0x200, ExternallyControlled = 0x1000,
    }

    /// <summary>A light's layers, one bit each. All of them together is 15; Mutagen has All on 16, which no light has.</summary>
    internal enum LightLayer { Default = 1, Helmet = 2, ShipInterior = 4, ShipExterior = 8, All = 15 }

    /// <summary>A faction's flags. Mutagen also has a name on 0x30000, which is IgnorePiracy and IgnoreSmuggling together.</summary>
    [Flags]
    internal enum FactionFlag
    {
        HiddenFromPC = 0x1, SpecialCombat = 0x2, TrackCrime = 0x40, IgnoreMurder = 0x80, IgnoreAssault = 0x100, IgnoreStealing = 0x200, IgnoreTrespass = 0x400,
        DoNotReportCrimesAgainstMembers = 0x800, CrimeGoldUseDefaults = 0x1000, IgnorePickpocket = 0x2000, Vendor = 0x4000, CanBeOwner = 0x8000,
        IgnorePiracy = 0x10000, IgnoreSmuggling = 0x20000,
    }

    /// <summary>An AI package's flags. Mutagen has WearSleepOutfit as the decimal number 20,000,000, which is no bit.</summary>
    [Flags]
    internal enum PackageFlag : uint
    {
        OffersServices = 0x1, MustComplete = 0x4, MaintainSpeedAtGoal = 0x8, TreatAsPlayerFollower = 0x10, UnlockDoorsAtPackageStart = 0x40, UnlockDoorsAtPackageEnd = 0x80,
        RequestBlockIdles = 0x100, ContinueIfPcNear = 0x200, OncePerDay = 0x400, SkipLoadIntoFurniture = 0x1000, PreferredSpeed = 0x2000, AlwaysSneak = 0x20000,
        AllowSwimming = 0x40000, IgnoreCombat = 0x100000, WeaponsUnequipped = 0x200000, WeaponDrawn = 0x800000, NoCombatAlert = 0x8000000, WeaponDrawnReady = 0x20000000,
    }

    /// <summary>A model's flags.</summary>
    [Flags]
    internal enum ModelFlag { HasFaceBonesModel = 0x1, SupportModelOnlySwap = 0x2 }

    /// <summary>A race's body slots, where Mutagen has Fallout 4's. Each race names its own slots, and the names here are those no race
    /// contradicts: 1, 2, 4 to 12, 21, 28, 30 and 31 stay numbers.</summary>
    internal enum BipedSlot
    {
        None = -1, HideHair = 0, Body = 3, Misc1VisOnly = 13, Misc2VisOnly = 14, Misc3VisOnly = 15, Eyes = 16, Beard = 17, Neuroamp = 18,
        HideEar = 19, AddonRig = 20, Chronomark = 22, Chronomark1 = 23, Chronomark2 = 24, Chronomark3 = 25, Eyepatch = 26, MorphBeard = 27, Shield = 29,
    }

    /// <summary>The body slot of a piece of armor, a bit for each slot. Mutagen has SSMorphBeard on slot 55 and FaceLights on 59.</summary>
    internal enum FirstPersonSlot : ulong
    {
        HideHair = 1, MorphHair = 1 << 1, HideHead = 1 << 2, BODY = 1 << 3, Hat = 1 << 4, Backpack = 1 << 5, Gloves = 1 << 6, LowerBodyVisOnly = 1 << 7, SleevesVisOnly = 1 << 8,
        HeadVisOnly = 1 << 9, UpperBody1VisOnly = 1 << 10, UpperBody2VisOnly = 1 << 11, UpperBody3VisOnlyNoFirstPerson = 1 << 12, Misc1VisOnly = 1 << 13, Misc2VisOnly = 1 << 14,
        Misc3VisOnly = 1 << 15, Eyes = 1 << 16, Beard = 1 << 17, Neuroamp = 1 << 18, HideEar = 1 << 19, AddonRig = 1 << 20, Chronomark = 1 << 22, Chronomark1 = 1 << 23,
        Chronomark2 = 1 << 24, Chronomark3 = 1 << 25, Eyepatch = 1 << 26, MorphBeard = 1 << 27, Shield = 1 << 29, BoostPackFX = 1 << 30,
        SSHideHair = 1UL << 32, SSMorphHair = 1UL << 33, SSHideHead = 1UL << 34, SSBODY = 1UL << 35, SSHelmet = 1UL << 36, SSBackpack = 1UL << 37, SSGloves = 1UL << 38,
        SSLowerBody = 1UL << 39, SSSleeves = 1UL << 40, SSHeadVis = 1UL << 41, SSUBody1 = 1UL << 42, SSUBody2 = 1UL << 43, SSUBody3 = 1UL << 44, SSMisc1 = 1UL << 45,
        SSMisc2 = 1UL << 46, SSMisc3 = 1UL << 47, SSEyes = 1UL << 48, SSBeard = 1UL << 49, SSNeuroamp = 1UL << 50, SSHideEar = 1UL << 51, SSAddonRig = 1UL << 52,
        SSBackpackMisc = 1UL << 53, SSChronoMark = 1UL << 54, SSMorphBeard = 1UL << 59, FaceLights = 1UL << 63,
    }

    /// <summary>An outpost object's footprint. Mutagen has None on 4, which no record has.</summary>
    internal enum FootprintSize { XLarge = 0, Large = 1, Medium = 2, Small = 3, None = 5 }

    /// <summary>The flags of a quest's location alias: those of a reference alias without IsCompanion (0x800000), which means something else
    /// on a location.</summary>
    [Flags]
    internal enum LocationAliasFlag
    {
        ReservesLocationOrReference = 0x1, Optional = 0x2, QuestObject = 0x4, AllowReuseInQuest = 0x8, AllowDead = 0x10, MatchingRefInLoadedArea = 0x20, Essential = 0x40,
        AllowDisabled = 0x80, StoresText = 0x100, AllowReserved = 0x200, Protected = 0x400, ForcedByAliases = 0x800, AllowDestroyed = 0x1000, MatchingRefClosest = 0x2000,
        UsesStoredText = 0x4000, InitiallyDisabled = 0x8000, AllowCleared = 0x10000, ClearNamesWhenRemoved = 0x20000, MatchingRefForActorsOnly = 0x40000, CreateRefTemp = 0x80000,
        ExternalAliasLinked = 0x100000, NoPickpocket = 0x200000, CanApplyDataToNonAliasedRefs = 0x400000, OptionalAllScenes = 0x1000000,
    }

    /// <summary>A scene actor's flags (0.43.0). Mutagen has RunOnlyScenePackages on 0x4 and NoCommandState on 0x8. The Creation Kit has the
    /// boxes in the order of the bits and shows 0x8 as "Scene Packages Only".</summary>
    [Flags]
    internal enum SceneActorFlag { NoPlayerActivation = 0x1, Optional = 0x2, CanBeRemoved = 0x4, RunOnlyScenePackages = 0x8, NoCommandState = 0x10 }

    /// <summary>A key's flags (0.43.0). Mutagen has AllowQuestItemCrafting on 0 and NonInstancedKey on 0x1. In the Creation Kit 0x1 ticks "Allow
    /// Quest Item Crafting", and 0x2 clears "Instanced Key".</summary>
    [Flags]
    internal enum KeyFlag { AllowQuestItemCrafting = 0x1, NonInstancedKey = 0x2 }

    /// <summary>Mutagen's sets of names that have a wrong one, each with the set used instead.</summary>
    internal static readonly IReadOnlyDictionary<Type, Type> Sets = new Dictionary<Type, Type>
    {
        [typeof(Scene.Flag)] = typeof(SceneFlag), [typeof(DialogResponses.SubtitlePriorityLevel)] = typeof(SubtitlePriority), [typeof(LockData.Flag)] = typeof(LockFlag),
        [typeof(Mutagen.Bethesda.Starfield.SoundLevel)] = typeof(SoundLevel), [typeof(Light.Flag)] = typeof(LightFlag), [typeof(Light.LightLayer)] = typeof(LightLayer),
        [typeof(Faction.FactionFlag)] = typeof(FactionFlag), [typeof(Package.Flag)] = typeof(PackageFlag), [typeof(Model.Flag)] = typeof(ModelFlag),
        [typeof(BipedObject)] = typeof(BipedSlot), [typeof(FirstPersonFlag)] = typeof(FirstPersonSlot), [typeof(ObjectPaletteDefaults.FootprintSizes)] = typeof(FootprintSize),
        [typeof(SceneActor.Flag)] = typeof(SceneActorFlag), [typeof(Key.Flag)] = typeof(KeyFlag),
    };

    // ---- the names that `edit --set` takes (0.40.0) ----

    /// <summary>The sets whose names can be typed to write a value, each with the names in it that stay open. A set is here when its names
    /// were compared with another program's and the two agree on what each value means, or when it is one of the corrected ones (Sets). A name
    /// is open when the comparison left it disputed or unproven, or when only one of the two has it. A set that isn't here had nothing to be compared
    /// with, so its values are given as numbers.</summary>
    static readonly IReadOnlyDictionary<Type, string[]> Proven = new Dictionary<Type, string[]>
    {
        [typeof(FactionFlag)] = [nameof(FactionFlag.HiddenFromPC)],
        [typeof(SceneActorFlag)] = [nameof(SceneActorFlag.CanBeRemoved), nameof(SceneActorFlag.NoCommandState)],   // named by the order of the Creation Kit's boxes only
        [typeof(FurnitureMarkerFlags)] = ["InteractionPoint20", "InteractionPoint21", "HasModel"],
        [typeof(CastType)] = ["Scroll"], [typeof(Projectile.Flag)] = ["PenetratesGeometry"], [typeof(Terminal.BackgroundType)] = ["Default"],
        [typeof(StoryManagerEventNode.Types)] = ["BountyEvent", "InstancedLocationCreatedEvent", "LCPGlobalValueEvent", "PlayerConnect", "QuickPlayMatchEvent", "SkillIncrease", "XPLLEvent"],
        [typeof(Mutagen.Bethesda.Starfield.Activator.Flag)] = [], [typeof(ActorValueInformation.Flag)] = [], [typeof(ActorValueInformation.Types)] = [], [typeof(AddonNode.Flag)] = [], [typeof(AffinityEvent.Flag)] = [],
        [typeof(Ammunition.Flag)] = [], [typeof(AStoryManagerNode.Flag)] = [], [typeof(Book.DataSlateTypeEnum)] = [], [typeof(Book.Flag)] = [], [typeof(CollisionLayer.Flag)] = [],
        [typeof(CombatStyle.Flag)] = [], [typeof(ConstructibleObject.Flag)] = [], [typeof(ConstructibleObject.LearnMethodEnum)] = [], [typeof(Container.Flag)] = [],
        [typeof(Destructible.DestructibleFlag)] = [], [typeof(Door.FacingAxisOverrideEnum)] = [], [typeof(Door.Flag)] = [], [typeof(EquipType.Flags)] = [], [typeof(EquipTypeFlag)] = [],
        [typeof(Explosion.Flag)] = [], [typeof(Furniture.BenchTypes)] = [], [typeof(Furniture.Flag)] = [], [typeof(Hazard.Flag)] = [], [typeof(HitBehavior)] = [], [typeof(IdleAnimation.Flag)] = [],
        [typeof(Ingestible.Flag)] = [], [typeof(Keyword.TypeEnum)] = [], [typeof(Layer.LodBehaviorType)] = [], [typeof(LeveledItem.Flag)] = [], [typeof(LeveledNpc.Flag)] = [],
        [typeof(LeveledPackIn.Flag)] = [], [typeof(LeveledSpaceCell.Flag)] = [], [typeof(Light.FlickerEffectOption)] = [], [typeof(Light.LightType)] = [], [typeof(LocationOwnerData.EncounterFlag)] = [],
        [typeof(MagicEffect.Flag)] = [], [typeof(MagicEffectArchetype.TypeEnum)] = [], [typeof(Message.Flag)] = [], [typeof(Npc.Flag)] = [], [typeof(ObjectPaletteDefaults.Flag)] = [],
        [typeof(Package.Group)] = [], [typeof(Package.Interrupt)] = [], [typeof(Package.InterruptFlag)] = [], [typeof(Package.Speed)] = [], [typeof(Package.Types)] = [], [typeof(Perk.Flag)] = [],
        [typeof(Perk.PerkCrewAssignment)] = [], [typeof(PerkCategory)] = [], [typeof(PerkSkillGroup)] = [], [typeof(Pronoun)] = [], [typeof(Quest.Flag)] = [], [typeof(Spell.Flag)] = [],
        [typeof(Spell.SpellType)] = [], [typeof(Stagger)] = [], [typeof(StoryManagerQuestNode.QuestFlag)] = [], [typeof(TargetObjectType)] = [], [typeof(TargetType)] = [],
        [typeof(TerminalMenu.MenuButtonStyleOption)] = [], [typeof(TerminalMenu.ShowBodyTextOption)] = [], [typeof(TerminalMenu.StyleOption)] = [], [typeof(Weapon.FiringTypeEnum)] = [],
    };

    /// <summary>The names of a set that are proven. names: the set of the value (Names, or the value's own type).</summary>
    public static IEnumerable<string> ProvenNames(Type names) =>
        Proven.TryGetValue(names, out var open) ? Enum.GetNames(names).Except(open) : Sets.Values.Contains(names) ? Enum.GetNames(names) : [];

    /// <summary>The names that Value gives the values of a field of this type.</summary>
    static Type Names(Type t) => Sets.GetValueOrDefault(t, t);

    /// <summary>The names that Value gives the values of this field; a number's type where Mutagen has names on a field that has none.</summary>
    public static Type Names(PropertyInfo p) => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) is var t && IsDisableFlags(p.Name, t) ? typeof(uint)
        : t == typeof(Projectile.TypeEnum) ? typeof(ushort) : Names(t);

    // an acoustic space's flags, which Mutagen reads with the names of the sound levels
    static bool IsDisableFlags(string field, Type t) => field == nameof(IAcousticSpaceGetter.DisableFlags) && t == typeof(Mutagen.Bethesda.Starfield.SoundLevel);

    // what to say about an old name when the number it had isn't the whole answer
    static readonly Dictionary<(Type, string), string> Instead = new()
    {
        [(typeof(SceneFlag), "RepeatConditionsWhileTrue")] = "sf-mod-check has no proven scene flag of the name RepeatConditionsWhileTrue: the bit that had it up to 0.38.0 (0x8) is Interruptable",
        [(typeof(SceneFlag), "StopOnQuestEnd")] = "a scene's flag StopOnQuestEnd (0x2) is named StopQuestWhenSceneEnds since 0.38.1: the quest stops when the scene ends, not the other way round",
        [(typeof(SceneFlag), "ShowAllText")] = "a scene's flag ShowAllText (0x4) is named TopLevelTopicsOnEnd since 0.38.1: the old name was Fallout 4's",
        [(typeof(SceneFlag), "DisableDialogueCamera")] = "a scene's flag DisableDialogueCamera (0x800 up to 0.38.0, where 0x400 is right) is named AllowOrDisableDialogueCamera since 0.38.1: it isn't known which of the two it does",
        [(typeof(FactionFlag), "ReportCrimesByMembersAgainstMembers")] = "a faction's flag ReportCrimesByMembersAgainstMembers isn't used since 0.38.1: up to 0.38.0 it stood for 0x30000, which is IgnorePiracy and IgnoreSmuggling together. The name belongs to 0x40000, which sf-mod-check shows as that number",
        [(typeof(PackageFlag), "WearSleepOutfit")] = "a package's flag WearSleepOutfit isn't used since 0.38.1: up to 0.38.0 it stood for a mix of other bits. The bit it was meant for, 0x20000000, is WeaponDrawnReady",
        [(typeof(LocationAliasFlag), "IsCompanion")] = "a location alias has no flag IsCompanion: 0x800000 means something else there, and shows as that number since 0.38.1",
    };

    /// <summary>What to use for a name that was Mutagen's and isn't used any more; null for any other text, and for an old name that is now the
    /// right name of another value. names: the set of the value (Names, or the value's own type).</summary>
    public static string? NoSuchName(Type names, string? text)
    {
        var old = names == typeof(LocationAliasFlag) ? typeof(AQuestAlias.Flag) : Sets.FirstOrDefault(s => s.Value == names).Key;
        if (old == null || text == null || Enum.GetNames(old).Except(Enum.GetNames(names)).FirstOrDefault(n => Has(text, n)) is not { } gone) return null;
        if (Instead.TryGetValue((names, gone), out var say)) return say;
        var number = (Enum)Enum.Parse(old, gone);
        var flags = names.IsDefined(typeof(FlagsAttribute), false);
        var shown = flags ? $"0x{FindWhere.Bits(number):X}" : number.ToString("D");
        return $"the name {gone} isn't used since 0.38.1: it was Mutagen's, for the value {shown}, which is "
            + (Enum.GetName(names, Enum.ToObject(names, number)) is { } now ? now : "shown as that number (no name is proven for it)");
    }

    /// <summary>The same for a field: also a name given to one that is only a number.</summary>
    public static string? NoSuchName(PropertyInfo p, string? text) => Names(p) is var names && names.IsEnum ? NoSuchName(names, text)
        : (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) is { IsEnum: true } old && text != null && Enum.GetNames(old).FirstOrDefault(n => Has(text, n)) is { } gone
            ? $"{NameOf(p)} is a number since 0.38.1, and {gone} isn't one of its values: Mutagen has the names of something else there" : null;

    // the whole word: a new name can end in an old one
    static bool Has(string text, string old) => Regex.IsMatch(text, $@"\b{old}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The flag of the same name in the set that the value has: a quest's two kinds of alias have two sets. Null when that has none.</summary>
    public static Enum? SameFlag(Enum flag, Enum value) => flag.GetType() == value.GetType() ? flag
        : flag is AQuestAlias.Flag && value is LocationAliasFlag && Enum.TryParse(flag.ToString(), out LocationAliasFlag there) ? there : null;

    // ---- the names of fields (0.38.1) ----

    /// <summary>A field whose name says something else than the field holds: the part or record that has it (Mutagen's getter interface), Mutagen's
    /// name and the name used instead. The code reads a field by Mutagen's name; what is printed or typed goes through NameOf, Is and NoSuchField.</summary>
    internal sealed record Renamed(string Holder, string Field, string Name, string Why);

    internal static readonly IReadOnlyList<Renamed> Fields =
    [
        new(nameof(ICellLightingGetter), nameof(ICellLightingGetter.DirectionalFade), "GravityScale", "it is the cell's gravity"),
        new(nameof(IProjectileGetter), nameof(IProjectileGetter.Type), "UpperFlags", "it is the upper half of the projectile's flags, and its type is a byte that Mutagen names UnknownPROD4"),
        new(nameof(ILocationCellEnablePointGetter), nameof(ILocationCellEnablePointGetter.Actor), "Ref", "it is any reference that has an enable parent"),
        new(nameof(ILocationCellEnablePointGetter), nameof(ILocationCellEnablePointGetter.Ref), "EnableParent", "it is the enable parent of the other reference"),
        new(nameof(IQuestGetter), nameof(IQuestGetter.UnusedConditions), "StoryManagerConditions", "the story manager tests these conditions before it starts the quest"),
        new("IObjectTemplateGetter`1", "AddonIndex", "ParentCombinationIndex", "it is the number of another template of the same record"),
        new(nameof(INavmeshGeometryGetter), nameof(INavmeshGeometryGetter.GridMaxDistance), "GridSquareSize", "it is the size of one square of the grid (GridSize is how many squares there are on a side)"),
        new(nameof(IPlacedObjectLightingGetter), nameof(IPlacedObjectLightingGetter.NearClip), "InnerFOV", "it is added to the inner angle of a spotlight"),
    ];

    static readonly HashSet<string> OldFields = Fields.Select(f => f.Field).ToHashSet(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<(Type, string), Renamed?> renamed = new();

    static Renamed? Row(Type holder, string field) => !OldFields.Contains(field) ? null : renamed.GetOrAdd((holder, field), static k =>
        Fields.FirstOrDefault(f => f.Field == k.Item2 && k.Item1.GetInterfaces().Append(k.Item1).Any(i => i.Name == f.Holder)));

    /// <summary>A field's name as every command shows and takes it.</summary>
    public static string NameOf(PropertyInfo p) => NameOf(p.ReflectedType!, p.Name);

    /// <summary>The same for a field of this class; what stands behind the name, such as " (unreadable)", is kept.</summary>
    public static string NameOf(Type holder, string field) => field.IndexOf(' ') is > 0 and var end ? NameOf(holder, field[..end]) + field[end..] : Row(holder, field)?.Name ?? field;

    /// <summary>The same for a record's field, by the record's class name or its signature; a part's class name does too.</summary>
    public static string NameOf(string holder, string field) =>
        (typeof(Quest).Assembly.GetType($"{typeof(Quest).Namespace}.{holder}") ?? (FindWhere.Types.Value.TryGetValue(holder, out var t) ? t.Class : null)) is { } type ? NameOf(type, field) : field;

    /// <summary>Whether a typed name is this field's.</summary>
    public static bool Is(PropertyInfo p, string typed) => NameOf(p).Equals(typed, StringComparison.OrdinalIgnoreCase);

    /// <summary>What to use for a field's name that was Mutagen's and isn't used any more; null when one of these fields has it, and for any other text.</summary>
    public static string? NoSuchField(IEnumerable<PropertyInfo> fields, string typed)
    {
        var all = fields.ToList();
        return all.Any(p => Is(p, typed)) || all.Find(p => p.Name.Equals(typed, StringComparison.OrdinalIgnoreCase)) is not { } old || Row(old.ReflectedType!, old.Name) is not { } row ? null
            : $"the field {row.Field} is named {row.Name} since 0.38.1: {row.Why}";
    }

    /// <summary>A member of a nested value, as the file holds it.</summary>
    public static object? Get(PropertyInfo p, object holder) => Value(holder, p.Name, p.GetValue(holder));

    /// <summary>A value as the file holds it. holder: the object the field is in (null for a record's own field).</summary>
    public static object? Value(object? holder, string field, object? v)
    {
        switch (v)
        {
            case int area when field == nameof(IEffectDataGetter.Area) && holder is IEffectDataGetter:
                return BitConverter.Int32BitsToSingle(area);
            // one byte; the three after it hold leftover bytes in some of the game's own locks (0.39.0)
            case LockLevel level when holder is ILockDataGetter:
                return (LockLevel)((int)level & 0xFF);
            case LockData.Flag flags when holder is ILockDataGetter:   // one byte too
                return (LockFlag)((int)flags & 0xFF);
            // a float in most packages and a whole number in some, and nothing says which: as a float, a number this
            // small would be next to nothing, so it is the whole number
            case uint radius when field == nameof(ILocationTargetRadiusGetter.Radius) && holder is ILocationTargetRadiusGetter:
                return radius < 0x00800000 ? radius : BitConverter.UInt32BitsToSingle(radius);
            case Percent dirt when field == nameof(IStaticGetter.DirtinessScale):
                return BitConverter.UInt32BitsToSingle(Stored(dirt));
            case Percent chance when field == nameof(IFilterKeywordChanceGetter.Chance) && holder is IFilterKeywordChanceGetter:
                return Stored(chance);
            // Mutagen divides by 4096, which is exact, so this gives the stored numbers back
            case P2Float bounds when field is nameof(IWorldspaceGetter.ObjectBoundsMin) or nameof(IWorldspaceGetter.ObjectBoundsMax):
                return new P2Float(bounds.X * 4096f, bounds.Y * 4096f);
            case Condition.RunOnType on when (int)on is >= 8 and <= 11:
                return (RunOn)(int)on;
            case Mutagen.Bethesda.Starfield.SoundLevel flags when IsDisableFlags(field, flags.GetType()):
                return (uint)flags;
            case Projectile.TypeEnum upper:
                return (ushort)upper;
            case AQuestAlias.Flag flags when holder is IQuestLocationAliasGetter:
                return (LocationAliasFlag)(int)flags;
            case IEnumerable<KeyValuePair<BipedObject, IBipedObjectDataGetter>> slots:
                return slots.Select(s => KeyValuePair.Create((BipedSlot)(int)s.Key, s.Value)).ToList();
            case IEnumerable<KeyValuePair<BipedObject, BipedObjectData>> slots:
                return slots.Select(s => KeyValuePair.Create((BipedSlot)(int)s.Key, s.Value)).ToList();
            case Enum e when Sets.TryGetValue(e.GetType(), out var names):
                return Enum.ToObject(names, e);
        }
        return v;
    }

    /// <summary>A record's own field as that record holds it, for the fields whose bytes Mutagen's value doesn't have (0.38.1).
    /// An object mod's DATA is two counts, two bytes, the class name with its length in front, the max rank, the level tier
    /// scaled offset and the attach point. Mutagen's reader takes the two numbers from inside the name, where Fallout 4 has
    /// them, and starts the name at its length. It reads the bytes of the two numbers right, as Unknown2.</summary>
    public static object? Own(IMajorRecordGetter rec, string field, object? v) => rec is not IAObjectModificationGetter mod ? v : field switch
    {
        "MaxRank" => (byte)mod.Unknown2,
        "LevelTierScaledOffset" => (byte)(mod.Unknown2 >> 8),
        "DataName" => mod switch
        {
            IWeaponModificationGetter => "TESObjectWEAP_InstanceData",
            IArmorModificationGetter => "TESObjectARMOR_InstanceData",
            INpcModificationGetter => "TESNPC_InstanceData",
            IFloraModificationGetter => "TESFlora_InstanceData",
            IObjectModificationGetter => " NONE",
            IUnknownObjectModificationGetter other => other.ObjectModificationTargetName,
            _ => v,
        },
        _ => v,
    };

    /// <summary>The four bytes Mutagen divided by the largest whole number.</summary>
    static uint Stored(Percent p) => (uint)Math.Round(p.Value * uint.MaxValue);
}
