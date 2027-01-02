// The members of Mutagen's records that hold a link, or a line's voice file number, and that Mutagen 0.55.0 gives as a plain number,
// as four bytes or as text (0.38.1). HiddenNumbers and LinkPlaces say the same about a record's stored bytes; this is for the commands
// that read records with Mutagen: check asks for a record's links (Links), and a command that compares two plugins' values asks Same.
// A new kind of hidden link goes here and, where BuildKit's RecordCopy doesn't know its place, into HiddenNumbers. HiddenMembersTests holds that the two agree.
//
// An actor's links to its pack-in have no member at all: PackIns takes them from the record's stored bytes (0.44.0).
//
// Not here: data that Mutagen gives as plain bytes (reflection data), whose links only LinkPlaces finds, and a placed object's snap links,
// which Mutagen reads shifted, so only the bytes tell them (HiddenNumbers.Links).
using System.Collections.Concurrent;
using System.Text;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck;

static class HiddenMembers
{
    /// <summary>One hidden link of a record.</summary>
    /// <param name="Where">the member, for a message</param>
    /// <param name="Number">the link as stored</param>
    internal readonly record struct Hidden(string Where, uint Number, FormKey Key);

    static readonly Type[] Linked = [typeof(IConditionGetter), typeof(IResistanceDestructibleGetter), typeof(IDestructibleGetter), typeof(IDestructionStageGetter),
        typeof(IDisplayCaseComponentItemGetter), typeof(INpcRDSAGetter), typeof(ICameraSceneShotGetter), typeof(IPlanetContentManagerContentPropertiesComponentGetter),
        typeof(IPlacedObjectShipArrivalGetter)];
    static readonly PartWalker Holders = new(Linked);

    /// <summary>For a command that compares: every object Parts knows a member of, and a placed object's snap links.</summary>
    static readonly PartWalker Compared = new([.. Linked, typeof(IConditionDataGetter), typeof(IActivityGetter), typeof(IDialogResponseGetter), typeof(ISnapLinkGetter)]);
    static readonly ConcurrentDictionary<Type, bool> Holding = new();

    /// <summary>Whether a value of this type is or has such an object, so that its own Equals can't tell whether two plugins' values name the same records.
    /// (An entry of a package's data is a pair: ask for its value's type.)</summary>
    public static bool CanHold(Type type) => Holding.GetOrAdd(type, t => { lock (Compared) return Compared.Reach(t); });

    /// <summary>Those objects in a value, the outer ones first. (Not in a package's data either.)</summary>
    public static List<object> HoldersIn(object value)
    {
        var found = new List<object>();
        lock (Compared) Compared.ForEach(value, found.Add);
        return found;
    }

    /// <summary>Whether this member of an object can hold a hidden link. It depends on the object's type only.</summary>
    public static bool MayHold(object holder, string member) => Members(holder).Contains(member)
        || holder is IActivityGetter && member == nameof(IActivityGetter.Configuration) || holder is IDialogResponseGetter && member == nameof(IDialogResponseGetter.WEMFile);

    /// <summary>What a member means, when it holds a hidden link; null for any other member or value, which means what Mutagen says. Equal parts are the
    /// same value, whatever master lists the two were read with. A FormKey is a record, a VoiceFile a line's voice file; anything else is a
    /// plain part of the value (the text between a perk's links).</summary>
    /// <param name="holder">the object that has the member</param>
    /// <param name="ids">the master list of the plugin the object was read from</param>
    public static IReadOnlyList<object>? Parts(object holder, string member, object? value, IdMap ids)
    {
        if (holder is IActivityGetter && member == nameof(IActivityGetter.Configuration)) return value is string text ? InText(text, ids) : null;
        if (holder is IDialogResponseGetter && member == nameof(IDialogResponseGetter.WEMFile))
            return value is int or uint && VoiceFile.Of(Unsigned(value), ids) is { } file ? [file] : null;
        if (Number(holder, member, value) is not { } number || ids.Decode(number).File == null) return null;
        return Overrides.TryBlob(value!, out var bytes) && bytes.Length > 4 ? [PluginEdit.KeyFor(ids, number), Convert.ToHexString(bytes[4..])] : [PluginEdit.KeyFor(ids, number)];
    }

    /// <summary>The hidden links of a record, but not of its child records. (Those in a perk's text: PerkActivityLinks.Of.)</summary>
    public static List<Hidden> Links(IMajorRecordGetter record, IdMap ids)
    {
        var found = new List<Hidden>();
        lock (Holders) Holders.ForEach(record, Look);
        if (record is IPackageGetter pack)   // its data inputs are a dictionary, which the walk doesn't enter
            foreach (var t in pack.Data.Values.OfType<IPackageDataTargetGetter>())
                foreach (var c in t.Conditions) Look(c);
        found.AddRange(PackIns(record, ids).Select(l => l.Hidden));
        return found;

        void Look(object part)
        {
            var holder = part is IConditionGetter c ? c.Data : part;
            foreach (var member in Members(holder))
                if (holder.GetType().GetProperty(member)?.GetValue(holder) is { } value && Number(holder, member, value) is { } number)
                    found.Add(new(holder is IConditionDataGetter d ? $"condition {FunctionName(d.Function)}'s parameter {(member == nameof(d.Unknown3) ? "3" : member is "SecondParameter" or "ParameterTwo" ? "2" : "1")}" : $"{Named(holder)}.{member}",
                        number, PluginEdit.KeyFor(ids, number)));
        }

        static string Named(object holder) => holder.GetType().Name.Replace("BinaryOverlay", "");
    }

    /// <summary>An actor's links between its XWPK marks, with the field of each; none for any other record, and for one that wasn't read from a file (0.44.0).</summary>
    public static List<PackInLink> PackIns(IMajorRecordGetter record, IdMap ids) =>
        !HasPackIn(record) || PartialForm.Body(record) is not { } body ? []
        : [.. from f in Subrecords.Parse(body.Span, out _) from at in HiddenNumbers.Links("ACHR", f.Type, f.Data) ?? [] let number = LinkPlaces.U32(f.Data, at) select new PackInLink(f.Type, number, PluginEdit.KeyFor(ids, number))];

    /// <summary>Whether an actor has the marks (XWPK) that such links stand between, also when each is 0.</summary>
    public static bool HasPackIn(IMajorRecordGetter record) => record is IPlacedNpcGetter && PartialForm.Body(record) is { } body && body.Span.IndexOf("XWPK"u8) >= 0;

    /// <summary>The same, by the master list that the record was read with.</summary>
    public static List<PackInLink> PackIns(IMajorRecordGetter record) => HiddenCompare.IdsOf(record) is { } ids ? PackIns(record, ids) : [];

    internal sealed record PackInLink(string Field, uint Number, FormKey Key)
    {
        public Hidden Hidden => new($"field {Field}", Number, Key);

        /// <summary>As a link for a text. A placed object hardly ever has an EditorID, and to look one up Mutagen would index every record of the kind.</summary>
        public IFormLinkGetter Link => new FormLinkInformation(Key, Field == "HNAM" ? typeof(IStarfieldMajorRecordGetter) : typeof(IPackInGetter));
    }

    /// <summary>For a command that compares a value of two plugins, whose master lists can differ: whether the two hold the same hidden links and are
    /// otherwise equal. Null when neither holds one: then compare them as before. (One stored number can be two records, and two numbers one.)</summary>
    public static bool? Same(object holder, string member, object? a, IdMap idsA, object? b, IdMap idsB) =>
        (Parts(holder, member, a, idsA), Parts(holder, member, b, idsB)) switch
        {
            (null, null) => null,
            ({ } x, { } y) => x.SequenceEqual(y),
            _ => false,
        };

    /// <summary>The names Mutagen has none for, from a public table of the functions.</summary>
    static string FunctionName(Condition.Function f) => (int)f switch { 961 => "GetGamePlayOptionCurrentValue", 967 => "IsLevelGreaterThanGameplayOption", _ => f.ToString() };

    /// <summary>The members of a holder that can hold a hidden link.</summary>
    static string[] Members(object holder) => holder switch
    {
        IConditionDataGetter => ["FirstParameter", "ParameterOne", "SecondParameter", "ParameterTwo", nameof(IConditionDataGetter.Unknown3)],
        IResistanceDestructibleGetter => [nameof(IResistanceDestructibleGetter.Unknown)],   // a curve table
        IDestructibleGetter => [nameof(IDestructibleGetter.DSDL)],                          // a damage list
        IDestructionStageGetter => [nameof(IDestructionStageGetter.UnusedMaterialSwap)],
        IDisplayCaseComponentItemGetter => [nameof(IDisplayCaseComponentItemGetter.Unknown1)],
        IPlacedObjectShipArrivalGetter => [nameof(IPlacedObjectShipArrivalGetter.Data)],    // the target, then 13 other bytes
        INpcRDSAGetter => [nameof(INpcRDSAGetter.UnknownInt4)],
        ICameraSceneShotGetter => [nameof(ICameraSceneShotGetter.ALLA)],                    // a camera's target, or an alias
        IPlanetContentManagerContentPropertiesComponentGetter => ["UNAM", "NAM5", "NAM6", "NAM7"],   // a global, curve tables
        _ => [],
    };

    /// <summary>The number of the link that a member holds and Mutagen doesn't give as one; null when it holds none.</summary>
    static uint? Number(object holder, string member, object? value)
    {
        if (value is null || !Members(holder).Contains(member)) return null;
        if (holder is IConditionDataGetter data) return Parameter(data, member, value);
        uint? number = value is int or uint ? Unsigned(value) : Overrides.TryBlob(value, out var bytes) && (bytes.Length == 4 || holder is IPlacedObjectShipArrivalGetter && bytes.Length > 4) ? BitConverter.ToUInt32(bytes) : null;
        return number is null or 0 or uint.MaxValue || holder is ICameraSceneShotGetter && number < LinkPlaces.FirstModId ? null : number;
    }

    static uint Unsigned(object value) => value is uint u ? u : unchecked((uint)Convert.ToInt64(value));

    static uint? Parameter(IConditionDataGetter data, string member, object value)
    {
        uint? number = null;
        if (member == nameof(data.Unknown3))
            number = HiddenNumbers.ThirdIsLink((uint)data.RunOnType) ? unchecked((uint)data.Unknown3) : null;
        else if (member is "FirstParameter" or "ParameterOne" && HiddenNumbers.FirstIsLink((int)data.Function))
            number = value is int or uint or Enum ? Unsigned(value) : null;
        // a record, but the condition uses aliases or package data for another parameter: an alias or data number is small
        else if (ConditionWalker.Param(value) is { Kind: ConditionWalker.Kind.Alias or ConditionWalker.Kind.PackageData, Index: >= LinkPlaces.FirstModId and var index })
            number = index;
        return number is null or 0 or >= 0xFF000000 ? null : number;
    }

    /// <summary>A perk activity's text in pieces, with the record in the place of each number that names one.</summary>
    static List<object>? InText(string text, IdMap ids)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var places = PerkActivityLinks.Places(bytes);
        if (places.Count == 0) return null;
        var (parts, end) = (new List<object>(), 0);
        foreach (var (at, length, number) in places)
        {
            parts.Add(Encoding.UTF8.GetString(bytes, end, at - end));
            parts.Add(PluginEdit.KeyFor(ids, number));
            end = at + length;
        }
        parts.Add(Encoding.UTF8.GetString(bytes, end, bytes.Length - end));
        return parts;
    }
}
