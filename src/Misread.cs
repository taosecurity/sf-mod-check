// Fields that Mutagen 0.55.0 reads as something else than the file holds (0.37.1). Every command that shows a value, or
// compares it with a value the user gave, reads it through here. The records themselves stay as Mutagen reads them, so
// what patch and clean write doesn't change.
using System.Reflection;
using Mutagen.Bethesda.Starfield;
using Noggog;

namespace SfModCheck;

internal static class Misread
{
    /// <summary>The Run On numbers where Mutagen's names are one too high. 11 has no name there; it shows as its number.</summary>
    internal enum RunOn { CommandTarget = 8, EventCameraRef = 9, MyKiller = 10 }

    /// <summary>A member of a nested value, as the file holds it.</summary>
    public static object? Get(PropertyInfo p, object holder) => Value(holder, p.Name, p.GetValue(holder));

    /// <summary>A value as the file holds it. holder: the object the field is in (null for a record's own field).</summary>
    public static object? Value(object? holder, string field, object? v)
    {
        switch (v)
        {
            case int area when field == nameof(IEffectDataGetter.Area) && holder is IEffectDataGetter:
                return BitConverter.Int32BitsToSingle(area);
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
        }
        return v;
    }

    /// <summary>The four bytes Mutagen divided by the largest whole number.</summary>
    static uint Stored(Percent p) => (uint)Math.Round(p.Value * uint.MaxValue);
}
