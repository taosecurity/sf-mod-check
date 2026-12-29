// The flags in a record's header, for `edit --add-to` and `--remove-from "MajorRecordFlagsRaw=<flag>"` (0.42.0).
// They are four bytes before the record's fields, so nothing goes through Mutagen. The names are the ones that `flags` shows (RecordFlagNames), by the
// record's type; a flag without a proven name goes by its number. A flag that says how the record is stored or where it stands stays as it is.
using System.Globalization;
using System.Numerics;

namespace SfModCheck;

static class HeaderFlags
{
    const string Field = nameof(Mutagen.Bethesda.Plugins.Records.IMajorRecordGetter.MajorRecordFlagsRaw);

    /// <summary>Checks an option that names the record's flags. Throws EditRefusedException when it can't be done.</summary>
    /// <param name="name">the field with its record type, such as "MISC's MajorRecordFlagsRaw"</param>
    /// <param name="deleted">the field is IsDeleted, one of the flags</param>
    internal static FieldChange Read(BulkChange change, string sig, string name, bool deleted)
    {
        if (deleted) Refuse(sig, Flags.Deleted, $"{name} is one of the record's flags, which {change.Option} can't change.");
        if (change.Option is not (BulkEdit.AddTo or BulkEdit.RemoveFrom))
            throw new EditRefusedException($"{name} is the record's flags, which {change.Option} can't change.", $"Use {BulkEdit.AddTo} \"{Field}=<flag>\" or {BulkEdit.RemoveFrom} \"{Field}=<flag>\", which change one flag each. `sf-mod-check flags` shows them.");
        var flag = FlagOf(change, sig, name);
        Refuse(sig, flag, $"{change.Option} can't change a record's flag {NameOf(sig, flag)}.");
        return new FlagChange(change, sig, flag);
    }

    internal static string NameOf(string sig, uint flag) => flag == RecordFlagNames.PartialForm ? "Partial Form" : RecordFlagNames.Of(sig, flag) ?? $"0x{flag:X}";

    /// <summary>The flag that an option names, by its name for this type or by its number.</summary>
    static uint FlagOf(BulkChange change, string sig, string name)
    {
        var text = change.Value;
        var known = RecordFlagNames.Bits(uint.MaxValue).Where(b => RecordFlagNames.Of(sig, b) != null).ToList();
        var flag = known.Find(b => RecordFlagNames.Of(sig, b)!.Equals(text, StringComparison.OrdinalIgnoreCase));
        if (flag != 0 || (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? uint.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out flag) : uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out flag)) && BitOperations.IsPow2(flag)) return flag;
        var free = known.Where(b => Kept(sig, b) == null).Select(b => $"{RecordFlagNames.Of(sig, b)} (0x{b:X})").ToList();
        throw new EditRefusedException($"\"{SafeText.OneLine(text)}\" isn't one flag of {name}.", $"Give one flag, by its number, such as 0x800{(free.Count == 0 ? "" : $", or by its name: {string.Join(", ", free)}")}.");
    }

    static void Refuse(string sig, uint flag, string why) { if (Kept(sig, flag) is { } fix) throw new EditRefusedException(why, fix); }

    /// <summary>What to do instead for a flag that stays as it is; null for one that can change.</summary>
    static string? Kept(string sig, uint flag) => flag switch
    {
        Flags.Deleted => $"edit {RecordRemoval.Option} takes a record out of the plugin, and `sf-mod-check clean` turns a deleted placed object into a disabled one.",
        Flags.Compressed => "It says how the record is stored, and sf-mod-check keeps that as it is.",
        RecordFlagNames.PartialForm => "It says that the record leaves fields to its master. Change it in the Creation Kit.",
        Clean.PersistentFlag when Clean.RefSigs.Contains(sig) => $"edit {PersistentFlag.Option} on|off <reference> changes it, and puts the reference into the group that goes with it.",
        Clean.PersistentFlag when sig == "CELL" => "It marks the one cell that holds a world's persistent references. Change it in the Creation Kit.",
        _ => null,
    };

    /// <summary>One flag added to the ones a record has, or taken out.</summary>
    sealed class FlagChange(BulkChange asked, string sig, uint flag) : FieldChange(asked, Field, Field)
    {
        public override void Ready(EditRun run)
        {
            if (run.Asked.Count(c => c.Path is [var p] && p.Name.Equals(Field, StringComparison.OrdinalIgnoreCase) && FlagOf(c, sig, Field) == flag) > 1)
                throw new EditRefusedException($"{NameOf(sig, flag)} is named twice for {sig}'s {Field}.", $"Give each flag once, with {BulkEdit.AddTo} or {BulkEdit.RemoveFrom}.");
        }

        public override Carried Apply(EditRun run, ChosenRecord rec, List<(string Type, byte[] Data)> fields)
        {
            var (old, add) = (LinkPlaces.U32(rec.Head, 8), Asked.Option == BulkEdit.AddTo);
            var now = add ? old | flag : old & ~flag;
            if (now == old) return Carried.No(Said.Already);
            var (name, all) = (NameOf(sig, flag), string.Join(", ", RecordFlagNames.Bits(now).Select(b => NameOf(sig, b))));
            return new(fields, new(add ? null : name, add ? name : null, $"{name} {(add ? "added" : "taken out")}, now {(all == "" ? "none" : all)}"), new HashSet<string>()) { Flags = now };
        }
    }
}
