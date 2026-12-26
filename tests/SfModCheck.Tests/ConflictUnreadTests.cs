// 0.5.4 items 2, 5 and 6 (from the 0.5.3 reviews): plugins whose records could not all be read, the record signatures
// the drop rule relies on, and the lazy read behind the record-type pass's unread plugins.
using System.Reflection;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public class ConflictUnreadTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    /// <summary>A made-up game: Base.esm (full) with three keywords; mods are added with Mod(). (A trimmed copy of
    /// ConflictTests' Game, which is private there.)</summary>
    sealed class Game : Sandbox
    {
        public readonly string Data;
        public Game()
        {
            Data = Sub("Data");
            var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
            for (int i = 0; i < 3; i++) b.Keywords.AddNew($"B_K{i:000}");
            using var g = new GameData(Data);
            PluginWriter.Write(b, Data, g, NoGap);
        }

        public void Mod(string name, Action<StarfieldMod, Func<string, IStarfieldModGetter>> build)
        {
            var mod = Plugin.New(name, PluginStyle.Light, "test", "made-up mod");
            using var g = new GameData(Data);
            build(mod, n => g.Open(n));
            PluginWriter.Write(mod, Data, g, NoGap);
        }

        public string PluginsTxt(string[] active)
        {
            var txt = Path.Combine(Dir, "Plugins.txt");
            File.WriteAllLines(txt, active.Select(a => "*" + a));
            return txt;
        }
    }

    static List<string> Errors(System.Text.Json.JsonElement json) =>
        json.GetProperty("Errors").EnumerateArray().Select(e => e.GetString() ?? "").ToList();

    // Item 5: the drop rule needs the record signature of every record type the comparison passes read. They come from
    // Mutagen (rec.Registration.GetterType), so every concrete Starfield record getter type must have one.
    [Fact]
    public void Every_Starfield_record_type_has_a_known_signature()
    {
        var sigsOf = typeof(Checker).GetMethod("SigsOf", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var types = typeof(IStarfieldModGetter).Assembly.GetTypes();
        var classes = types.Where(t => t.IsClass && !t.IsAbstract && typeof(IMajorRecord).IsAssignableFrom(t)).ToList();
        // the getter interface of each record class, as the analyzer's AllConcrete finds them
        var getters = types.Where(t => t.IsInterface && t.Name.StartsWith('I') && t.Name.EndsWith("Getter")
                && typeof(IMajorRecordGetter).IsAssignableFrom(t)
                && classes.Any(c => c.FullName == $"{t.Namespace}.{t.Name[1..^"Getter".Length]}"))
            .ToHashSet();
        // and each record class's own registration, which is what the passes are grouped by
        foreach (var c in classes)
            if (c.GetProperty("StaticRegistration", BindingFlags.Static | BindingFlags.Public)?.GetValue(null) is Loqui.ILoquiRegistration reg)
                getters.Add(reg.GetterType);
        Assert.True(getters.Count > 100, $"only {getters.Count} record types found");
        Assert.Contains(typeof(IKeywordGetter), getters);
        var missing = getters.Where(t => sigsOf.Invoke(null, new object[] { t }) is not HashSet<string> { Count: > 0 })
            .Select(t => t.FullName).OrderBy(n => n).ToList();
        Assert.True(missing.Count == 0, "no signature: " + string.Join(", ", missing));
    }

    // Item 6: when the record-type pass can't read a plugin (ModP: its file is gone from where the raw reader looks)
    // but Mutagen can, ModP's overrides are read through Mutagen once. That read is named in "where it stopped" and is
    // held to --max-memory like the other reads.
    [Fact]
    public void The_lazy_read_of_a_type_unread_plugin_is_named_and_held_to_the_memory_limit()
    {
        using var game = new Game();
        FormKey injected = default;
        game.Mod("ModP.esm", (m, open) =>
        {
            var b = open("Base.esm");
            injected = new FormKey(b.ModKey, 0xF00);   // no record in Base.esm has this ID
            m.Keywords.GetOrAddAsOverride(b.Keywords.First()).EditorID = "P_K000";
        });
        // two injected records: the first one makes the lazy read, the second shows the label that follows it
        void Inject(StarfieldMod m, Func<string, IStarfieldModGetter> open, string id)
        {
            open("Base.esm");
            m.Keywords.Add(new Keyword(injected, StarfieldRelease.Starfield) { EditorID = id });
            m.Keywords.Add(new Keyword(new FormKey(injected.ModKey, 0xF01), StarfieldRelease.Starfield) { EditorID = id + "2" });
        }
        game.Mod("ModA.esm", (m, open) => Inject(m, open, "A_Kw"));
        game.Mod("ModB.esm", (m, open) => Inject(m, open, "B_Kw"));
        var txt = game.PluginsTxt(new[] { "Base.esm", "ModP.esm", "ModA.esm", "ModB.esm" });

        var lo = LoadOrderSetup.Build(game.Data, txt);
        var (maxBefore, bytesBefore) = (Analyzer.MaxManagedBytes, Analyzer.ManagedBytes);
        try
        {
            var i = lo.Plugins.FindIndex(p => p.FileName == "ModP.esm");
            lo.Plugins[i] = lo.Plugins[i] with { Path = Path.Combine(game.Dir, "missing", "ModP.esm") };   // the raw pass can't open it
            var seen = new List<string>();
            Analyzer.MaxManagedBytes = 1000;
            // over the limit only while the lazy read is the run's named step
            Analyzer.ManagedBytes = () => { seen.Add(Analyzer.Where); return Analyzer.Where.Contains("ModP.esm to see which records") ? 2000 : 0; };
            var e = Assert.Throws<MemoryLimitException>(() => Analyzer.Run(lo.Plugins));
            Assert.Equal("memory passed 0.0 GB while reading ModP.esm to see which records it overrides", e.Message);
            Assert.Equal("reading ModP.esm to see which records it overrides", Analyzer.Where);   // a stop leaves it named

            // without the limit the run goes on, and the comparison's own label comes back after the read
            seen.Clear();
            Analyzer.ManagedBytes = () => { seen.Add(Analyzer.Where); return 0; };
            var result = Analyzer.Run(lo.Plugins);
            Assert.Contains(result.Errors, x => x.StartsWith("ModP.esm: its records' types could not be read"));
            Assert.Equal("comparing Keyword records", seen[seen.IndexOf("reading ModP.esm to see which records it overrides") + 1]);
        }
        finally
        {
            (Analyzer.MaxManagedBytes, Analyzer.ManagedBytes) = (maxBefore, bytesBefore);
            foreach (var p in lo.Plugins) p.Mod.Dispose();
        }
    }

    // code review 2026-11-18: the assets check's lookups of the records overrides replace build link caches of the
    // masters (Starfield.esm's can be large), so they obey --max-memory: past it they stop, every missing path is
    // reported (the safe side), and the errors say so; the run itself goes on
    // 0.25.0 code review round 4: conflict keeps every missing sound event (conflicts.json lists them all; report.md
    // caps its rows per plugin); the 25-line cap is check's and release's only
    [Fact]
    public void The_conflict_assets_check_keeps_every_sound_event_past_25()
    {
        using var game = new Game();
        game.Mod("ModSnd.esm", (m, _) =>
        {
            for (int i = 0; i < 27; i++)
                m.MiscItems.AddNew($"SND_Misc{i}").PickupSound = new SoundReference { Start = SoundEventsTests.Rec($"{{{i + 1:X8}-0000-0000-0000-000000000000}}") };
        });
        var lo = LoadOrderSetup.Build(game.Data, game.PluginsTxt(new[] { "Base.esm", "ModSnd.esm" }));
        var a = new Analysis();
        Assets.CheckLoadOrder(lo.Plugins, new[] { game.Data }, Array.Empty<string>(), "en", a);
        Assert.Equal(27, a.MissingAssets.Count(f => f.Asset.Kind == "sound-event"));
        Assert.Empty(a.Errors);
        Assert.Equal(0, a.AssetNotes);
        a.AssetsChecked = true;
        Assert.Equal("27 (0 scripts, 0 models, 27 sound events)", Report.AssetsCount(a));
        Assert.Contains("27 missing sound events", Assert.Single(Report.AssetActions(a)).Text);
    }

    [Fact]
    public void The_assets_checks_lookups_stop_at_the_memory_limit_and_report_every_missing_path()
    {
        using var game = new Game();
        game.Mod("ModS.esm", (m, _) => m.MiscItems.AddNew("S_Misc").VirtualMachineAdapter =
            new VirtualMachineAdapter { Scripts = { new ScriptEntry { Name = "SfmTest:Gone" } } });
        game.Mod("ModT.esm", (m, open) => m.MiscItems.GetOrAddAsOverride(open("ModS.esm").MiscItems.First()).Value = 7);
        var txt = game.PluginsTxt(new[] { "Base.esm", "ModS.esm", "ModT.esm" });
        var lo = LoadOrderSetup.Build(game.Data, txt);
        var (maxBefore, bytesBefore) = (Analyzer.MaxManagedBytes, Analyzer.ManagedBytes);
        try
        {
            Analysis Run()
            {
                var a = new Analysis();
                Assets.CheckLoadOrder(lo.Plugins, new[] { game.Data }, Array.Empty<string>(), "en", a);
                return a;
            }
            Analyzer.ManagedBytes = () => 0;
            var under = Run();
            Assert.Equal(new[] { "ModS.esm" }, under.MissingAssets.Select(f => f.Plugin));
            Assert.Equal(1, under.AssetsInherited);
            Assert.Empty(under.Errors);

            Analyzer.MaxManagedBytes = 1000;
            Analyzer.ManagedBytes = () => 2000;
            var over = Run();
            Assert.Equal(new[] { "ModS.esm", "ModT.esm" }, over.MissingAssets.Select(f => f.Plugin));
            Assert.Equal(0, over.AssetsInherited);
            Assert.StartsWith("the assets check passed --max-memory (0.0 GB) while looking up the records overrides replace (at ModT.esm)", Assert.Single(over.Errors));
        }
        finally
        {
            (Analyzer.MaxManagedBytes, Analyzer.ManagedBytes) = (maxBefore, bytesBefore);
            foreach (var p in lo.Plugins) p.Mod.Dispose();
        }
    }

}
