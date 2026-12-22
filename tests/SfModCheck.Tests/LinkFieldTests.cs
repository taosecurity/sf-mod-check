// The field a link sits in (LinkFields.cs, 0.36.0): every link Mutagen lists for a record is found in a named field, and
// the list learned from the official masters names only fields that exist. Made-up records only; no game data.
using System.Reflection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class LinkFieldTests
{
    /// <summary>Every record type and every part of one, filled as far as MadeRecords can: the walk gives the links
    /// Mutagen's own list gives, kind by kind, and between them every field that can hold a link is opened. A Mutagen
    /// update that adds a field this can't open fails here.</summary>
    [Fact]
    public void Every_link_Mutagen_lists_is_found_in_a_field()
    {
        var mod = new StarfieldMod(ModKey.FromFileName("X.esm"), StarfieldRelease.Starfield);
        var wrong = new List<string>();
        var opened = new HashSet<(string Field, Type Kind)>();
        int made = 0;
        foreach (var t in typeof(StarfieldMod).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true })
                     .Where(t => typeof(IFormLinkContainerGetter).IsAssignableFrom(t) && !typeof(IModGetter).IsAssignableFrom(t) && !t.Name.StartsWith("StarfieldGroup") && !t.Name.StartsWith("StarfieldListGroup")))
        {
            var type = t.IsGenericTypeDefinition ? t.MakeGenericType(typeof(Weapon.Property)) : t;
            made++;
            foreach (var p in type.GetProperties().Where(p => !Overrides.HoldsRecords(p.PropertyType)))
                // less and less is filled, because a part cut off at the depth limit can lack what Mutagen's own list needs
                for (int depth = 1; depth <= 4; depth++)
                    try
                    {
                        var o = typeof(IMajorRecord).IsAssignableFrom(type) ? System.Activator.CreateInstance(type, mod)! : System.Activator.CreateInstance(type)!;
                        if (o is ConditionGlobal c) c.Data = new GetIsAliasRefConditionData();   // Mutagen's list needs it
                        if (!SetParameter(o, p) && !SetBlocks(o, p) && !MadeRecords.Set(o, p, depth)) break;
                        var listed = ((IFormLinkContainerGetter)o).EnumerateFormLinks().Where(l => !l.IsNull).Select(l => l.Type.Name).Order(StringComparer.Ordinal).ToList();
                        var walked = new List<string>();
                        LinkFields.Each(o, null, (field, l) => { walked.Add(l.Type.Name); opened.Add((field, l.Type)); });
                        // two places where the walk finds more. For a record made in memory (not one read from a file) Mutagen leaves
                        // out an armor addon's bone data modifiers. The made-up Transforms say that they end before their last link
                        var more = p.Name is "BoneDataModifiers" ? 2 : p.Name.StartsWith("Transforms") ? 1 : 0;
                        if (!listed.SequenceEqual(walked.Order(StringComparer.Ordinal)) && (more == 0 || walked.Count != listed.Count + more)) wrong.Add($"{t.Name}.{p.Name}: Mutagen lists {listed.Count} links, the walk finds {walked.Count}");
                        break;
                    }
                    catch (Exception) when (depth < 4) { }
                    catch (Exception e) { if (LinkFields.CanHold(p.PropertyType)) wrong.Add($"{t.Name}.{p.Name}: {(e.InnerException ?? e).GetType().Name}"); }
        }
        Assert.True(made > 1000, $"only {made} types were made, so this test looks in the wrong place");
        Assert.True(wrong.Count == 0, $"{wrong.Count}: {string.Join("\n", wrong)}");
        var never = LinkFields.All().Except(opened).Select(x => $"{x.Field} ({x.Kind.Name})").Order().ToList();
        Assert.True(never.Count == 0, $"{never.Count} fields that can hold a link were never opened: {string.Join("\n", never)}");

        // a surface pattern's grids of blocks
        static bool SetBlocks(object o, PropertyInfo p)
        {
            if (p.PropertyType != typeof(IArray2d<IFormLinkGetter<ISurfaceBlockGetter>>)) return false;
            p.SetValue(o, new Array2d<IFormLinkGetter<ISurfaceBlockGetter>>(16, 16, FormKey.Factory("000900:X.esm").ToLink<ISurfaceBlockGetter>()));
            return true;
        }

        // a condition's parameter: a link, or a number that names an alias
        static bool SetParameter(object o, PropertyInfo p)
        {
            if (!p.PropertyType.Name.StartsWith("IFormLinkOrIndex")) return false;
            var link = p.PropertyType.GetInterfaces().Append(p.PropertyType).Select(i => i.GetProperty("Link")).First(x => x != null)!.GetValue(p.GetValue(o))!;
            ((IFormLink<IMajorRecordGetter>)link).SetTo(FormKey.Factory("000900:X.esm"));
            return true;
        }
    }

    /// <summary>A line whose field Mutagen no longer has would never match, and its record types would become ERRORs.</summary>
    [Fact]
    public void Every_field_in_the_learned_list_exists()
    {
        var known = LinkFields.All().Select(x => $"{x.Kind.Name} {x.Field}").ToHashSet();
        using var s = typeof(Checker).Assembly.GetManifestResourceStream("link-types-seen.txt")!;
        var lines = new StreamReader(s).ReadToEnd().Split('\n').Where(l => l.Length > 0 && l[0] != '#' && !l.Contains(" ~")).ToList();
        Assert.True(lines.Count > 500, $"only {lines.Count} lines");
        Assert.Empty(lines.Select(l => string.Join(" ", l.Split(' ')[..2])).Distinct().Where(f => !known.Contains(f)));
    }
}
