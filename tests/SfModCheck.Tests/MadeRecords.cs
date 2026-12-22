// Made-up records of every type, one field filled at a time (0.36.0, CRIT s2 of 2026-12-22). No game data.
using System.Collections;
using System.Reflection;
using System.Text;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using Noggog;
using SfModCheck.Conflict;

namespace SfModCheck.Tests;

/// <summary>Made-up records for PartOfFieldTests: Make and Set give a field, and every member below it, a value that isn't
/// its default; Write gives the record as Mutagen writes it; Read reads one back inside the groups its type sits in.</summary>
static class MadeRecords
{
    static readonly FormKey Own = FormKey.Factory("000900:X.esm");
    static readonly Assembly Records = typeof(StarfieldMod).Assembly;

    public static object? Make(Type t, int depth)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        if (t == typeof(string)) return "xx";
        if (t == typeof(bool)) return true;
        if (t.IsEnum) return Enum.GetValues(t).Cast<object>().FirstOrDefault(v => Convert.ToInt64(v) > 0) ?? Enum.ToObject(t, 1);
        if (t.IsPrimitive) return Convert.ChangeType(1, t);
        if (typeof(ITranslatedStringGetter).IsAssignableFrom(t)) return new TranslatedString(Language.English, "xx");
        if (t == typeof(MemorySlice<byte>)) return new MemorySlice<byte>(new byte[] { 1, 0, 0, 0 });
        if (t == typeof(Guid)) return new Guid(1, 2, 3, new byte[8]);
        if (t == typeof(System.Drawing.Color)) return System.Drawing.Color.FromArgb(1, 2, 3, 4);
        if (t == typeof(FormKey)) return Own;
        if (t == typeof(RecordType)) return new RecordType("MISC");
        if (t.IsGenericType)
        {
            var arg = t.GetGenericArguments()[0];
            var name = t.Name.Split('`')[0];
            if (name is "IFormLink" or "FormLink" or "IFormLinkNullable" or "FormLinkNullable" or "IFormLinkGetter")
                return System.Activator.CreateInstance((name.EndsWith("Nullable") ? typeof(FormLinkNullable<>) : typeof(FormLink<>)).MakeGenericType(arg), Own);
            if (name.EndsWith("GenderedItem"))
                return System.Activator.CreateInstance(typeof(GenderedItem<>).MakeGenericType(arg), Make(arg, depth), Make(arg, depth));
            if (name == "AssetLink") return System.Activator.CreateInstance(t, "xx.nif");
            if (name is "ExtendedList" or "IList" or "SliceList")
            {
                var list = (IList)System.Activator.CreateInstance(name == "IList" ? typeof(ExtendedList<>).MakeGenericType(arg) : t)!;
                list.Add(Make(arg, depth + 1));
                return list;
            }
        }
        if (t.IsValueType)
        {
            var ctor = t.GetConstructors().Where(c => c.GetParameters() is { Length: > 0 } ps && ps.All(p => p.ParameterType.IsPrimitive)).MaxBy(c => c.GetParameters().Length);
            return ctor is null ? System.Activator.CreateInstance(t) : ctor.Invoke(ctor.GetParameters().Select(p => Make(p.ParameterType, depth)).ToArray());
        }
        if (t.IsAbstract || t.IsInterface)
            t = Records.GetTypes().Where(x => !x.IsAbstract && t.IsAssignableFrom(x) && x.GetConstructor([]) is not null).OrderBy(x => x.Name, StringComparer.Ordinal).FirstOrDefault()
                ?? throw new InvalidOperationException($"no class for {t.Name}");
        var o = System.Activator.CreateInstance(t)!;
        if (depth < 4) foreach (var p in t.GetProperties()) Set(o, p, depth + 1);
        return o;
    }

    /// <summary>Gives one member a value. False when it has no setter and is no list.</summary>
    public static bool Set(object o, PropertyInfo p, int depth)
    {
        if (p.GetIndexParameters().Length > 0 || p.DeclaringType!.Namespace?.StartsWith("Mutagen") != true) return false;
        if (p.PropertyType.IsArray)
        {
            // a weather's cloud layers: always there, each to be filled
            var item = p.PropertyType.GetElementType()!;
            if (p.GetValue(o) is not Array array) p.SetValue(o, array = Array.CreateInstance(item, 32));
            for (int i = 0; i < array.Length; i++) array.SetValue(Make(item, depth + 1), i);
            return true;
        }
        if (p.CanWrite && p.SetMethod!.IsPublic)
        {
            p.SetValue(o, Make(p.PropertyType, depth));
            return true;
        }
        switch (p.GetValue(o))
        {
            case IFormLink<IMajorRecordGetter> l: l.SetTo(Own); return true;
            case IList { IsFixedSize: false, IsReadOnly: false } l when p.PropertyType.IsGenericType: l.Add(Make(p.PropertyType.GetGenericArguments()[0], depth + 1)); return true;
            default: return false;
        }
    }

    static byte[] Rec(string sig, int flags, uint id, byte[] body) =>
        [.. Encoding.ASCII.GetBytes(sig), .. BitConverter.GetBytes(body.Length), .. BitConverter.GetBytes(flags), .. BitConverter.GetBytes(id), 0, 0, 0, 0, 0x45, 2, 0, 0, .. body];

    static byte[] Group(int type, byte[] label, byte[] body) =>
        [.. "GRUP"u8, .. BitConverter.GetBytes(24 + body.Length), .. label, .. BitConverter.GetBytes(type), .. new byte[8], .. body];

    /// <summary>The record as Mutagen reads it from a plugin (always X.esm, record 000800), inside the quest, topic or cell
    /// its type needs. Null when it can't be read.</summary>
    public static IMajorRecordGetter? Read(string folder, Type type, string sig, int flags, byte[] body)
    {
        byte[] rec = Rec(sig, flags, 0x800, body), one = BitConverter.GetBytes(0x700), two = BitConverter.GetBytes(0x701), none = new byte[4];
        byte[] InCell(byte[] r) => Group(0, "CELL"u8.ToArray(), Group(2, none, Group(3, none, r)));
        var groups = typeof(IPlacedGetter).IsAssignableFrom(type) || type == typeof(NavigationMesh) ? InCell([.. Rec("CELL", 0, 0x700, []), .. Group(6, one, Group(9, one, rec))])
            : type == typeof(Cell) ? InCell(rec)
            : type == typeof(DialogResponses) ? Group(0, "QUST"u8.ToArray(), [.. Rec("QUST", 0, 0x700, []), .. Group(10, one, [.. Rec("DIAL", 0, 0x701, []), .. Group(7, two, rec)])])
            : type == typeof(DialogTopic) || type == typeof(DialogBranch) || type == typeof(Scene) ? Group(0, "QUST"u8.ToArray(), [.. Rec("QUST", 0, 0x700, []), .. Group(10, one, rec)])
            : Group(0, Encoding.ASCII.GetBytes(sig), rec);
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, Guid.NewGuid().ToString("N"))).FullName, "X.esm");
        File.WriteAllBytes(path, [.. Rec("TES4", 1, 0, [.. "HEDR"u8, 12, 0, .. BitConverter.GetBytes(0.96f), 1, 0, 0, 0, 0, 9, 0, 0]), .. groups]);
        try
        {
            using var mod = StarfieldMod.CreateFromBinaryOverlay(path, StarfieldRelease.Starfield);
            return mod.EnumerateMajorRecords().FirstOrDefault(r => r.FormKey.ID == 0x800);
        }
        catch (Exception) { return null; }
    }

    public static (string Sig, byte[] Body) Write(IMajorRecord r)
    {
        var key = ModKey.FromFileName("X.esm");
        var masters = new MasterReferenceCollection(key);
        var bundle = new WritingBundle(GameConstants.Starfield) { MasterReferences = masters };
        // Mutagen sets this one itself when it writes a whole plugin; its setter isn't public
        typeof(WritingBundle).GetProperty("SeparatedMasterPackage", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
            .SetValue(bundle, SeparatedMasterPackage.Factory(GameRelease.Starfield, key, MasterStyle.Full, masters, null!));
        using var s = new MemoryStream();
        using (var w = new MutagenWriter(s, bundle, dispose: false)) ((IBinaryItem)r).WriteToBinary(w, default);
        var all = s.ToArray();
        return (Encoding.ASCII.GetString(all, 0, 4), all[24..]);
    }
}
