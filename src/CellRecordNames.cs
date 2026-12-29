// conflict: the EditorID and type of the records that live inside cells (placed references and navmeshes), found from the
// record headers in the files (RawWalker, as TypeChanges does). Mutagen's link cache reads every cell of a plugin in full,
// once per record type, before it can name one of them: 20 to 40 seconds on a large load order (measured 2026-12-28).
// A record that Mutagen can't read (ReadRepair leaves it out) gets its name here too, on purpose: 0.41.0 gave its FormID, or
// the EditorID of another plugin's copy.
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;

namespace SfModCheck.Conflict;

internal sealed class CellRecordNames
{
    readonly IReadOnlyList<PluginInfo> plugins;
    readonly Dictionary<string, int> files = new(StringComparer.OrdinalIgnoreCase);   // a plugin's or master's file name, as a number
    readonly List<string> sigs = new();
    readonly Dictionary<ulong, (int Plugin, int Sig, long Offset)> last = new();       // the last plugin in load order that has the record
    readonly HashSet<ulong> mixed = new();                                             // plugins disagree about the record's type

    CellRecordNames(IReadOnlyList<PluginInfo> plugins) => this.plugins = plugins;

    /// <summary>True when all of these record types live inside cells.</summary>
    public static bool Covers(Type[] types) => types.All(t => typeof(IPlacedGetter).IsAssignableFrom(t) || typeof(INavigationMeshGetter).IsAssignableFrom(t));

    /// <summary>Null when a plugin can't be read to its end this way; the caller then asks the link cache.</summary>
    public static CellRecordNames? Read(IReadOnlyList<PluginInfo> plugins)
    {
        var names = new CellRecordNames(plugins);
        var reading = "";
        try
        {
            var styles = plugins.ToDictionary(p => reading = p.FileName, TypeChanges.StyleOf, StringComparer.OrdinalIgnoreCase);
            var wanted = Analyzer.AllConcrete.Value.Where(t => Covers([t])).SelectMany(t => Checker.SigsOf(t) ?? []).ToHashSet();
            for (int i = 0; i < plugins.Count; i++)
            {
                reading = plugins[i].FileName;
                if (names.Add(i, styles, wanted) is { } why) return NotUsed(why);
            }
            return names;
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { return NotUsed($"{e.GetType().Name}: {e.Message}"); }

        CellRecordNames? NotUsed(string why)
        {
            Log.Write($"names of placed references and navmeshes: {reading} can't be read to the end from its record headers ({SafeText.OneLine(why)}); Mutagen's link cache gives them, which is slower");
            return null;
        }
    }

    /// <summary>Null, or why the plugin can't be read to its end.</summary>
    string? Add(int plugin, Dictionary<string, Style> styles, HashSet<string> wanted)
    {
        var p = plugins[plugin];
        using var f = new RawFile(p.Path);
        var map = new IdMap(p.FileName, styles[p.FileName], p.Masters.Select(m => (m, styles.GetValueOrDefault(m, Style.Full))));
        var w = new RawWalker(f, deep: false, (_, _, _) => { })
        {
            OnRecord = rec =>
            {
                if (!wanted.Contains(rec.Sig)) return;
                var (file, local, _, _) = map.DecodeAsRead(rec.FormId);
                if (!files.TryGetValue(file, out var number)) files[file] = number = files.Count;
                var key = (ulong)number << 32 | IdMap.Mask(local, styles.GetValueOrDefault(file, Style.Full));
                var sig = sigs.IndexOf(rec.Sig);
                if (sig < 0) { sig = sigs.Count; sigs.Add(rec.Sig); }
                if (last.TryGetValue(key, out var had) && had.Sig != sig) mixed.Add(key);
                last[key] = (plugin, sig, rec.Offset);
            },
        };
        w.Walk();
        return w.StoppedEarly;
    }

    /// <summary>The link cache's answer for a record of one of these types: true with its EditorID and type, or false when
    /// no plugin has it. Null when plugins give the record different types, which only the link cache decides.</summary>
    public bool? Find(FormKey key, Type[] types, out string? editorId, out Type? found)
    {
        (editorId, found) = (null, null);
        if (!files.TryGetValue(key.ModKey.FileName.String, out var number)) return false;
        var id = (ulong)number << 32 | key.ID;
        if (mixed.Contains(id)) return null;
        if (!last.TryGetValue(id, out var at)) return false;
        found = types.FirstOrDefault(t => Checker.SigsOf(t)?.Contains(sigs[at.Sig]) == true);
        if (found is null) return false;
        using var f = new RawFile(plugins[at.Plugin].Path);
        editorId = TypeChanges.EditorIdAt(f, at.Offset, ForbiddenText.Cp1252);   // as Mutagen reads an EditorID
        return true;
    }
}
