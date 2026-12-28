// 0.40.0: the archive-limit warning tells apart BA2 Limit Fix not found, installed but not confirmed by its log, and
// confirmed. Reported by a user whose 349 general archives all loaded with the fix working; the log lines below are the
// ones he quoted, in the format of the fix's own source (1.0.0, commit 299b8b3).
using System.Text.Json;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using SfModCheck.Conflict;
using Xunit;

namespace SfModCheck.Tests;

public sealed class Ba2LimitFixTests : IDisposable
{
    const string Game = "1.16.244.0";

    static readonly string[] GoodLog =
    [
        "BA2LimitSF v1.0.0.0",
        "Selected exact BA2 hook manifest for Starfield 1.16.244.0",
        "Committed 29 verified BA2-limit hook sites",
        "BA2 archive limit extended: native 256 slots; valid logical indices 0..65534",
        "GNRL archive registry crossed the native limit at full index 256",
        "BA2 archive registry at kPostDataLoad: GNRL=347 (91 overflow), DX10=207 (0 overflow)",
    ];

    readonly Sandbox s = new();
    readonly string data, log;

    public Ba2LimitFixTests()
    {
        data = s.Sub("Data");
        log = Path.Combine(s.Sub("Logs"), "BA2LimitSF.log");
        Ba2LimitFix.LogPathsOverride = [log, Path.Combine(s.Sub("Desktop"), "BA2LimitSF.log")];
        Ba2LimitFix.GameVersionOverride = _ => Game;
    }

    public void Dispose()
    {
        Ba2LimitFix.LogPathsOverride = null;
        Ba2LimitFix.GameVersionOverride = null;
        s.Dispose();
    }

    static string Dll(string dir)
    {
        var plugins = Directory.CreateDirectory(Path.Combine(dir, "SFSE", "Plugins")).FullName;
        var dll = Path.Combine(plugins, "BA2LimitSF.dll");
        File.WriteAllText(dll, "not a real DLL: only its name and time are read");
        File.SetLastWriteTimeUtc(dll, new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        return dll;
    }

    void Log_(IEnumerable<string> lines, int day = 3, string? path = null)
    {
        File.WriteAllLines(path ?? log, lines.Select(l => "[2020-01-03 10:00:00.000] [info] " + l));
        File.SetLastWriteTimeUtc(path ?? log, new DateTime(2020, 1, day, 0, 0, 0, DateTimeKind.Utc));
    }

    Analysis Over(int gnrl = 349, int dx10 = 207, params string[] modDirs)
    {
        var a = new Analysis { ArchivesCounted = true, GnrlArchives = gnrl, Dx10Archives = dx10 };
        Assets.FindLimitFix(modDirs, data, a);
        return a;
    }

    [Fact]
    public void Not_found_keeps_the_warning_and_the_High_action()
    {
        var a = Over();
        Assert.Equal(Ba2LimitFix.Status.NotFound, a.LimitFix!.State);
        Assert.EndsWith("Remove or merge mods that bring archives, or use a BA2 limit fix", Assert.Single(Assets.ArchiveLimitWarnings(a)));
        Assert.Equal("High", Assert.Single(Report.AssetActions(a)).Level);
        Assert.Equal(", WARNING 349 general archives (over 256)", ConflictCommand.ArchiveLimitPart(a));
        Assert.Null(Assets.ArchiveLimitNote(a));
    }

    [Fact]
    public void Installed_without_a_log_is_Medium_and_asks_for_one_start()
    {
        Dll(data);
        var a = Over();
        Assert.Equal(Ba2LimitFix.Status.Unconfirmed, a.LimitFix!.State);
        var w = Assert.Single(Assets.ArchiveLimitWarnings(a));
        Assert.Contains("installed, not yet confirmed (no BA2LimitSF.log was found", w);
        Assert.EndsWith("start the game once through SFSE, then run this again", w);
        Assert.Equal("Medium", Assert.Single(Report.AssetActions(a)).Level);
        Assert.Equal(", WARNING 349 general archives (over 256; BA2 Limit Fix not yet confirmed)", ConflictCommand.ArchiveLimitPart(a));
    }

    [Fact]
    public void A_current_good_log_drops_the_warning_and_shows_the_logs_totals()
    {
        Dll(data);
        Log_(GoodLog);
        var a = Over();
        Assert.Equal(Ba2LimitFix.Status.Confirmed, a.LimitFix!.State);
        Assert.Empty(Assets.ArchiveLimitWarnings(a));
        Assert.Empty(Report.AssetActions(a));
        var note = Assets.ArchiveLimitNote(a)!;
        Assert.Contains("shows it working on Starfield 1.16.244.0", note);
        Assert.Contains("GNRL=347 (91 overflow), DX10=207 (0 overflow)", note);
        Assert.Contains("Counted here: general 349, texture 207", note);
        Assert.Equal(", 349 general archives (over 256, handled by BA2 Limit Fix)", ConflictCommand.ArchiveLimitPart(a));
    }

    // \u0663 is the Arabic-Indic digit three: a digit to \d, not to int.Parse
    [Fact]
    public void A_totals_line_with_another_scripts_digit_is_not_read_and_stops_nothing()
    {
        Dll(data);
        Log_(GoodLog.Select(l => l.Replace("GNRL=347", "GNRL=\u066347")));
        var a = Over();
        Assert.Equal(Ba2LimitFix.Status.Confirmed, a.LimitFix!.State);
        Assert.Null(a.LimitFix.InGame);
    }

    [Fact]
    public void The_Desktop_log_counts_and_the_newer_of_the_two_wins()
    {
        Dll(data);
        var desktop = Ba2LimitFix.LogPathsOverride![1];
        Log_(GoodLog, day: 4, path: desktop);
        Log_(["BA2 limit extension was not installed; no game code was left patched"]);
        Assert.Equal(Ba2LimitFix.Status.Confirmed, Over().LimitFix!.State);
    }

    [Fact]
    public void A_log_older_than_the_DLL_is_not_proof()
    {
        Dll(data);
        Log_(GoodLog, day: 1);
        var a = Over();
        Assert.Equal((Ba2LimitFix.Status.Unconfirmed, "its log is older than its DLL"), (a.LimitFix!.State, a.LimitFix.Why));
        Assert.Single(Assets.ArchiveLimitWarnings(a));
    }

    [Fact]
    public void A_log_from_another_game_version_is_not_proof()
    {
        Dll(data);
        Log_(GoodLog);
        Ba2LimitFix.GameVersionOverride = _ => "1.16.250.0";
        var a = Over();
        Assert.Equal("OtherVersion", a.LimitFix!.State.ToString());
        var w = Assert.Single(Assets.ArchiveLimitWarnings(a));
        Assert.Contains("its last log is from Starfield 1.16.244.0, the game is now 1.16.250.0", w);
        Assert.EndsWith("look for a BA2 Limit Fix update that supports Starfield 1.16.250.0, or remove or merge mods that bring archives", w);
        Assert.DoesNotContain("start the game", w);
        Assert.Equal("High", Assert.Single(Report.AssetActions(a)).Level);
        Assert.Equal(", WARNING 349 general archives (over 256)", ConflictCommand.ArchiveLimitPart(a));
    }

    [Fact]
    public void A_current_log_of_a_failed_start_stays_High()
    {
        Dll(data);
        Log_(["BA2LimitSF v1.0.0.0", "Unsupported Starfield runtime 1.16.250.0; supported runtimes are 1.16.236.0 and 1.16.244.0",
              "BA2 limit extension was not installed; no game code was left patched"]);
        var a = Over();
        Assert.Equal(Ba2LimitFix.Status.Failed, a.LimitFix!.State);
        Assert.Contains("installed, but it did not load", Assert.Single(Assets.ArchiveLimitWarnings(a)));
        Assert.Equal("High", Assert.Single(Report.AssetActions(a)).Level);
    }

    [Fact]
    public void The_DLL_in_a_mod_folder_is_found()
    {
        var mod = s.Sub("mods\\BA2 Limit Fix");
        Dll(mod);
        Assert.Equal(Ba2LimitFix.Status.Unconfirmed, Over(modDirs: mod).LimitFix!.State);
    }

    [Fact]
    public void Over_the_fixs_own_65535_still_warns()
    {
        Dll(data);
        Log_(GoodLog);
        var a = Over(gnrl: 65536);
        Assert.Contains("over BA2 Limit Fix's 65535 slots for them by 1", Assert.Single(Assets.ArchiveLimitWarnings(a)));
        Assert.Contains("WARNING 65536 general archives", ConflictCommand.ArchiveLimitPart(a));
    }

    [Fact]
    public void Nothing_is_looked_for_at_256_archives_or_fewer()
    {
        Dll(data);
        var a = Over(gnrl: 256, dx10: 256);
        Assert.Null(a.LimitFix);
    }

    // the whole command: 257 general archives named after an active plugin, the fix in the Data folder
    [Fact]
    public void Conflict_reports_a_confirmed_fix_in_its_result_report_and_json()
    {
        var header = AssetsTests.Ba2("GNRL");
        for (var i = 0; i < 257; i++) File.WriteAllBytes(Path.Combine(data, $"Base - {i:000}.ba2"), header);
        var b = Plugin.New("Base.esm", PluginStyle.Full, "test", "made-up base game");
        using (var g = new GameData(data)) PluginWriter.Write(b, data, g, new WriteOptions { GapCheck = false, FixEffects = false });
        var txt = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(txt, ["*Base.esm"]);
        Dll(data);
        Log_(GoodLog);
        var outDir = Path.Combine(s.Dir, "report");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var (before, beforeErr) = (Console.Out, Console.Error);
        int code;
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            code = ConflictCommand.Run(["--data", data, "--plugins", txt, "--out", outDir, "--quiet"], "test", "test");
            Assert.DoesNotContain("BA2 Limit Fix raises that limit", stderr.ToString());
            ConflictCommand.Run(["--data", data, "--plugins", txt, "--out", Path.Combine(s.Dir, "loud")], "test", "test");
            Assert.Contains("note: 257 general (GNRL) archives load", stderr.ToString());
        }
        finally { Console.SetOut(before); Console.SetError(beforeErr); }
        Assert.Equal(0, code);
        Assert.Contains("257 general archives (over 256, handled by BA2 Limit Fix)", stdout.ToString());
        Assert.DoesNotContain("WARNING", stdout.ToString());
        var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "conflicts.json"))).RootElement;
        Assert.Equal("confirmed", json.GetProperty("archiveLimitFix").GetProperty("state").GetString());
        Assert.Equal(347, json.GetProperty("archiveLimitFix").GetProperty("inGame").GetProperty("gnrl").GetInt32());
        Assert.Empty(json.GetProperty("archiveLimitWarnings").EnumerateArray());
        var md = File.ReadAllText(Path.Combine(outDir, "report.md"));
        Assert.Contains("**Info** — Archive limit: 257 general (GNRL) archives load", md);
        Assert.Contains("(over 256, handled by BA2 Limit Fix)", md);
        var html = File.ReadAllText(Path.Combine(outDir, "report.html"));
        Assert.Contains("BA2 Limit Fix raises that limit", html);
        Assert.Contains("slots for each kind; without BA2 Limit Fix, more than that leads to", md);
        Assert.Contains("slots for each kind; without BA2 Limit Fix, more than that leads to", html);
    }
}
