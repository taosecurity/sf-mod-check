// The built program: exit codes 0/1/2, the RESULT line and the troubleshooting log. It runs as a separate process, so
// SFMODCHECK_CACHE_DIR points its caches into the test run's temp folder, never the user's real caches.
using System.Diagnostics;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class ExeTests
{
    static (int Code, string Out) Run(params string[] args)
    {
        var (code, stdout, stderr) = RunSplit(args);
        return (code, stdout + stderr);
    }

    internal static (int Code, string Stdout, string Stderr) RunSplit(params string[] args) => RunSplit(_ => { }, args);

    /// <param name="change">changes the environment the exe gets</param>
    internal static (int Code, string Stdout, string Stderr) RunSplit(Action<IDictionary<string, string?>> change, string[] args)
    {
        var dir = AppContext.BaseDirectory;
        var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "sf-mod-check.exe" : "sf-mod-check");
        var psi = File.Exists(exe) ? new ProcessStartInfo(exe) : new ProcessStartInfo("dotnet") { ArgumentList = { Path.Combine(dir, "sf-mod-check.dll") } };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["SFMODCHECK_CACHE_DIR"] = Path.Combine(TestSetup.RunDir, "exe-cache");   // never the user's real caches
        psi.Environment.Remove("SFMODCHECK_MIRROR");   // 0.33.0: never the house Data-folder copy
        if (!OperatingSystem.IsWindows()) psi.Environment.Remove("LocalAppData");   // as on a player's Linux PC, where nobody sets it
        change(psi.Environment);
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(120_000), "sf-mod-check didn't finish in 2 minutes");
        return (p.ExitCode, stdout.Result, stderr.Result);
    }

    static List<string> Lines(string output) => output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l != "").ToList();

    /// <summary>Solo.esm: a light master with no masters, one keyword and a misc item linking it.</summary>
    static string Solo(Sandbox s)
    {
        var mod = Plugin.New("Solo.esm", PluginStyle.Light, "test", "no masters");
        var kw = mod.Keywords.AddNew("SOLO_Keyword");
        mod.MiscItems.AddNew("SOLO_Misc").Keywords = [kw.ToLink<IKeywordGetter>()];
        var dir = s.Sub("plugin");
        using (var g = new GameData(dir)) PluginWriter.Write(mod, dir, g, new WriteOptions { GapCheck = false });
        return Path.Combine(dir, "Solo.esm");
    }

    internal static string ResultLine(string output) => output.Split('\n').Select(l => l.TrimEnd('\r')).LastOrDefault(l => l.StartsWith("RESULT: ")) ?? "(no RESULT line)\n" + output;

    // 0.5.3: the release candidate's package said 0.5.3 but --version said 0.5.2 (Program.cs kept its own constant).
    // 0.5.4: Program.cs reads the version from the assembly; this still checks it against the csproj's <Version> text,
    // and that SourceLink's "+<commit>" is cut off.
    [Fact]
    public void Version_text_matches_the_package_version()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "sfmodcheck.csproj"))) dir = dir.Parent;
        Assert.True(dir != null, "src\\sfmodcheck.csproj not found above " + AppContext.BaseDirectory);
        var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(dir!.FullName, "src", "sfmodcheck.csproj")), "<Version>([^<]+)</Version>");
        Assert.True(m.Success, "no <Version> in sfmodcheck.csproj");
        var (code, output) = Run("--version");
        Assert.Equal(0, code);
        Assert.StartsWith($"sf-mod-check {m.Groups[1].Value} by ", output);
        Assert.DoesNotContain("+", Lines(output)[0]);
    }

    [Fact]
    public void Clean_plugin_exits_0()
    {
        using var s = new Sandbox();
        var (code, output) = Run("check", Solo(s), "--data", s.Sub("data"));
        Assert.Equal(0, code);
        Assert.StartsWith("RESULT: OK, 0 errors, 0 warnings (Solo.esm: ", ResultLine(output));
    }

    [Fact]
    public void Plugin_with_an_error_exits_1()
    {
        using var s = new Sandbox();
        var p = Solo(s);
        var b = File.ReadAllBytes(p);
        Bytes.SetU32(b, 8, Bytes.U32(b, 8) | Flags.Medium);   // Light + Medium
        File.WriteAllBytes(p, b);
        var (code, output) = Run(p, "--data", s.Sub("data"));   // no "check": older callers leave it out
        Assert.Equal(1, code);
        Assert.Contains("ERROR [header] both the Light and the Medium flag are set", output);
        // (Mutagen can't read a plugin with both flags either, so there's a [read] error too and the links aren't checked)
        Assert.StartsWith("RESULT: FAILED, 2 errors, 0 warnings; links not checked (Solo.esm: ", ResultLine(output));
        // 0.42.0: every finding ends with a period, whatever its text ends with
        var findings = Lines(output).Where(l => l.StartsWith("ERROR [")).ToList();
        Assert.Equal(2, findings.Count);
        Assert.All(findings, l => Assert.Matches(@"[^.]\.$", l));
    }

    // 0.42.0 (the user's test of 0.41.0)
    [Theory]
    [InlineData("it has no name", "ERROR [links] it has no name.")]
    [InlineData("Give it a name.", "ERROR [links] Give it a name.")]
    [InlineData("Give it a name!", "ERROR [links] Give it a name!")]
    [InlineData("Is that its name?", "ERROR [links] Is that its name?")]
    public void A_finding_is_printed_with_one_mark_at_its_end(string text, string line) => Assert.Equal(line, CheckCli.Line(new("ERROR", "links", text)));

    [Fact]
    public void Missing_plugin_exits_2()
    {
        using var s = new Sandbox();
        var (code, output) = Run("check", Path.Combine(s.Dir, "NoSuch.esm"));
        Assert.Equal(2, code);
        Assert.Contains("no such file", output);
    }

    [Fact]
    public void Unknown_argument_exits_2()
    {
        using var s = new Sandbox();
        var (code, output) = Run("check", Solo(s), "--bogus");
        Assert.Equal(2, code);
        Assert.Contains("unknown option --bogus", output);
        Assert.Contains("usage: sf-mod-check check <plugin>", output);
    }

    /// <summary>0.40.0: with an archive beside the plugin, Mutagen asks where Plugins.txt is, and on Linux it threw there
    /// (TextsOnLinux): each name and text of a translated plugin was gone, and the run still said FOUND.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_translated_plugin_beside_an_archive_has_its_texts(bool inArchive)
    {
        using var s = new Sandbox();
        var data = s.Sub("data");
        var mod = Plugin.New("Texts.esm", PluginStyle.Full, "test", "a translated plugin", localized: true);
        mod.MiscItems.AddNew("TX_Rock").Name = Localized.Text("Lucky Rock");
        using (var g = new GameData(data)) PluginWriter.Write(mod, data, g, new WriteOptions { GapCheck = false });
        var strings = Path.Combine(data, "Strings");
        var tables = Directory.GetFiles(strings).Select(f => ("strings/" + Path.GetFileName(f).ToLowerInvariant(), File.ReadAllBytes(f), false)).ToArray();
        Assert.NotEmpty(tables);
        if (inArchive) Directory.Delete(strings, recursive: true);
        File.WriteAllBytes(Path.Combine(data, "Texts - Main.ba2"), TriageScriptsTests.Ba2(inArchive ? tables : [("scripts/a.pex", [1], false)]));
        var (code, stdout, stderr) = RunSplit("find", "TX_Rock", "--plugin", Path.Combine(data, "Texts.esm"), "--data", data, "--full");
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("Lucky Rock", stdout);
        Assert.DoesNotContain("InvalidOperationException", stdout + stderr);
    }

    // ---- 0.4.0 step 6: the troubleshooting log (--verbose, --log) and errors that name the fix ----

    /// <summary>Addon.esm (light) needs Solo.esm, which sits in its own folder: a master found through --masters-dir.</summary>
    static (string Addon, string MastersDir) AddonWithMaster(Sandbox s)
    {
        var master = Solo(s);
        var mm = Plugin.New("Addon.esm", PluginStyle.Light, "test", "needs Solo.esm");
        var dir = s.Sub("addon");
        using (var g = new GameData(s.Sub("data"), [Path.GetDirectoryName(master)!]))
        {
            var solo = g.Open("Solo.esm");
            mm.MiscItems.AddNew("ADDON_Misc").Keywords = [solo.Keywords.First().ToLink<IKeywordGetter>()];
            PluginWriter.Write(mm, dir, g, new WriteOptions { GapCheck = false });
        }
        return (Path.Combine(dir, "Addon.esm"), Path.GetDirectoryName(master)!);
    }

    [Fact]
    public void Missing_master_is_logged_with_every_place_looked()
    {
        using var s = new Sandbox();
        var (addon, mdir) = AddonWithMaster(s);
        File.Delete(Path.Combine(mdir, "Solo.esm"));
        var (code, stdout, stderr) = RunSplit("check", addon, "--data", s.Sub("data"), "--masters-dir", mdir, "--verbose");
        Assert.Equal(1, code);
        Assert.Contains("ERROR [header] master Solo.esm is not installed", stdout);
        Assert.Contains($"log: master Solo.esm: NOT FOUND (looked in {mdir}, {s.Sub("data")})", stderr);
        Assert.Contains("log: links not checked", stderr);
    }

    [Theory]
    [InlineData("--max", "abc", "--max needs a whole number")]
    [InlineData("--max", null, "--max needs a number after it")]
    [InlineData("--data", null, "--data needs the game's Data folder after it")]
    [InlineData("--log", null, "--log needs a file name after it")]
    [InlineData("--data", "", "--data needs the game's Data folder after it (it was given an empty value)")]
    [InlineData("--masters-dir", " ", "--masters-dir needs a folder after it (it was given an empty value)")]
    public void Bad_option_value_exits_2_with_the_fix(string option, string? value, string expected)
    {
        using var s = new Sandbox();
        var args = new List<string> { "check", Solo(s), option };
        if (value != null) args.Add(value);
        var (code, output) = Run(args.ToArray());
        Assert.Equal(2, code);
        Assert.Contains(expected, output);
        Assert.Contains("for example: " + option, output);
        Assert.DoesNotContain("   at ", output);   // no stack trace
    }

    [Fact]
    public void Empty_plugin_name_exits_2_with_the_fix()
    {
        var (code, output) = Run("check", "");
        Assert.Equal(2, code);
        Assert.Contains("the plugin name is empty", output);
        Assert.DoesNotContain("   at ", output);
    }

    [Theory]
    [InlineData("--data")]
    [InlineData("--plugins")]
    [InlineData("--out")]
    public void Conflict_option_with_an_empty_value_exits_2_with_the_fix(string option)
    {
        var (code, output) = Run("conflict", option, "", "--quiet");
        Assert.Equal(2, code);
        Assert.Contains($"{option} needs", output);
        Assert.Contains("(it was given an empty value)", output);
        Assert.DoesNotContain("ArgumentException", output);
    }

    [Fact]
    public void Log_in_a_missing_folder_exits_2_naming_the_folder()
    {
        using var s = new Sandbox();
        var log = Path.Combine(s.Dir, "no-such-folder", "run.log");
        var (code, output) = Run("check", Solo(s), "--data", s.Sub("data"), "--log", log);
        Assert.Equal(2, code);
        Assert.Contains($"can't write the log file {log}: the folder {Path.GetDirectoryName(log)} doesn't exist", output);
    }

    [Fact]
    public void Missing_plugin_names_the_path_and_the_fix()
    {
        using var s = new Sandbox();
        var p = Path.Combine(s.Dir, "NoSuch.esm");
        var (code, output) = Run("check", p, "--log", Path.Combine(s.Dir, "run.log"));
        Assert.Equal(2, code);
        Assert.Contains($"can't check {p}: no such file. Check the path", output);
        Assert.Contains($"stopped: plugin {p}: no such file", File.ReadAllText(Path.Combine(s.Dir, "run.log")));
    }

    // A bad argument still exits 2 with its RESULT line, also when --help comes after it (the error is found first).
    [Theory]
    [InlineData("RESULT: CANNOT CHECK (bad arguments; see the message above)", "check", "--no-such-option")]
    [InlineData("RESULT: CANNOT CHECK (bad arguments; see the message above)", "check", "--no-such-option", "--help")]
    [InlineData("RESULT: CANNOT CHECK (bad arguments; see the message above)", "conflict", "--no-such-option")]
    [InlineData("RESULT: CANNOT BUILD (bad arguments; see the message above)", "patch", "--no-such-option")]
    [InlineData("RESULT: CANNOT DIFF (bad arguments; see the message above)", "diff", "--no-such-option", "--help")]
    [InlineData("RESULT: CANNOT CHECK (bad arguments; see the message above)", "release", "--no-such-option")]
    [InlineData("RESULT: NO REPORT (bad arguments; see the message above)", "triage", "--no-such-option")]
    public void A_bad_argument_still_exits_2_with_a_result_line(string result, params string[] args)
    {
        var (code, stdout, stderr) = RunSplit(args);
        Assert.Equal(2, code);
        Assert.Equal(result, ResultLine(stdout));
        Assert.Contains("unknown option --no-such-option", stderr);
    }

    // release and triage printed no RESULT line for a bad argument before 0.13.0's bug hunt: a bad value, a missing
    // value, an extra input and no input at all each give one now, as the other commands do.
    [Theory]
    [InlineData("RESULT: CANNOT CHECK (bad arguments; see the message above)", "not \"bogus\"", "release", "a.zip", "--profile", "bogus")]
    [InlineData("RESULT: CANNOT CHECK (bad arguments; see the message above)", "--data needs", "release", "a.zip", "--data")]
    [InlineData("RESULT: CANNOT CHECK (bad arguments; see the message above)", "sf-mod-check release MyMod-1.0.0.zip", "release")]
    [InlineData("RESULT: NO REPORT (bad arguments; see the message above)", "one mod per run", "triage", "a.zip", "b.zip")]
    [InlineData("RESULT: NO REPORT (bad arguments; see the message above)", "--out needs", "triage", "a.zip", "--out")]
    [InlineData("RESULT: NO REPORT (bad arguments; see the message above)", "sf-mod-check triage SomeMod-1.2.zip", "triage")]
    public void Release_and_triage_bad_arguments_give_a_result_line(string result, string message, params string[] args)
    {
        var (code, stdout, stderr) = RunSplit(args);
        Assert.Equal(2, code);
        Assert.Equal(result, ResultLine(stdout));
        Assert.Contains(message, stderr);
    }

    [Fact]
    public void Readme_and_agents_name_the_release_and_triage_exit_2_result_lines()
    {
        // 0.13.0: the README's release and triage sections named only the success forms of their RESULT lines.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "Program.cs"))) dir = dir.Parent;
        Assert.True(dir != null, "src\\Program.cs not found above " + AppContext.BaseDirectory);
        var readme = File.ReadAllText(Path.Combine(dir.FullName, "README.md")).ReplaceLineEndings(" ");
        Assert.Contains("`RESULT: OK|FAIL (n problems, n to review, n warnings)` (with `, n accepted` added when an entry accepted a finding), or `RESULT: CANNOT CHECK (...)` when it can't check (exit 2)", readme);   // 0.15.2: --accept
        Assert.Contains("<path>`, or `RESULT: NO REPORT (...)` on bad arguments, bad setup or an error that stops the run (exit 2)", readme);
        var agents = System.Text.RegularExpressions.Regex.Replace(
            File.ReadAllText(Path.Combine(dir.FullName, "AGENTS.md")), @"\s+", " ");
        Assert.Contains("then `RESULT: OK|FAIL (n problems, n to review, n warnings)`, with `, n accepted` before the closing parenthesis when any were accepted (or `RESULT: CANNOT CHECK (...)`). Exit codes: 0 OK, 1 FAIL, 2 can't check", agents);
        Assert.Contains("<html path>` or `RESULT: NO REPORT (...)`. Exit codes: 0 = report written", agents);
    }

    [Fact]
    public void Readme_and_agents_say_help_exits_0()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "Program.cs"))) dir = dir.Parent;
        Assert.True(dir != null, "src\\Program.cs not found above " + AppContext.BaseDirectory);
        foreach (var file in new[] { "README.md", "AGENTS.md" })
            Assert.Contains("`--help`, `-h` and `<command> --help` print the help on stdout and exit 0 with no RESULT line",
                File.ReadAllText(Path.Combine(dir.FullName, file)).ReplaceLineEndings(" ").Replace("  ", " "));
    }

    [Fact]
    public void Every_option_is_in_the_usage_readme_and_agents()
    {
        // The command table, README.md and AGENTS.md must name the same commands, options and exit codes (AGENTS.md changes
        // in the same commit as any change to the options). Documents.cs says what counts as naming one.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "Program.cs"))) dir = dir.Parent;
        Assert.True(dir != null, "src\\Program.cs not found above " + AppContext.BaseDirectory);
        var check = CheckCli.Spec.Options.Select(o => o.Name).ToHashSet();   // 0.36.0: from the option table
        Assert.Equal(new[] { "--data", "--editorid-exceptions", "--editorid-prefix", "--fix-plan", "--ini", "--language", "--log", "--masters-dir", "--max", "--no-assets", "--no-hints", "--plugins-from", "--quiet", "--verbose" }, check.Order());   // --editorid-*: 0.31.0
        var conflict = ConflictCommand.Spec.Options.Select(o => o.Name).ToHashSet();
        Assert.Equal(new[] { "--accept-file", "--candidate", "--data", "--extra-data", "--ini", "--language", "--log", "--max-memory", "--mo2", "--no-assets", "--no-priorities", "--out", "--plugins", "--profile", "--quiet", "--verbose", "--vortex-loadorder", "--vortex-modlist", "--vortex-staging" }, conflict.Order());
        var (_, usage) = Run("check");
        var (_, conflictUsage) = Run("conflict", "--help");
        Assert.All(check, o => Assert.Contains(o, usage));
        Assert.All(conflict, o => Assert.Contains(o, conflictUsage));
        var problems = new[] { "README.md", "AGENTS.md" }.SelectMany(file => Documents.Problems(file, File.ReadAllText(Path.Combine(dir!.FullName, file)), CommandTable.All, exitCodes: file == "AGENTS.md")).ToList();
        Assert.True(problems.Count == 0, $"{problems.Count} differences between the documents and the command table (Documents.cs says what counts):\n{string.Join("\n", problems)}");
    }

    // ---- conflict: arguments and errors (part 2 of the move, 2026-11-16; synthetic conflict cases come later)

    static string PluginsTxt(Sandbox s, params string[] active)
    {
        var p = Path.Combine(s.Dir, "Plugins.txt");
        File.WriteAllLines(p, new[] { "# test load order" }.Concat(active.Select(a => "*" + a)));
        return p;
    }

    [Fact]
    public void Conflict_missing_data_folder_exits_2_with_cannot_check()
    {
        using var s = new Sandbox();
        var (code, output) = Run("conflict", "--data", Path.Combine(s.Dir, "no-such-data"), "--plugins", PluginsTxt(s, "Solo.esm"));
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT CHECK (the Data folder ", ResultLine(output));
        Assert.Contains("--data \"<the game's Data folder>\"", output);
    }

    [Fact]
    public void Conflict_missing_plugins_txt_exits_2_and_names_the_file()
    {
        using var s = new Sandbox();
        var missing = Path.Combine(s.Dir, "NoSuch.txt");
        var (code, output) = Run("conflict", "--data", s.Sub("data"), "--plugins", missing);
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT CHECK (the Plugins.txt ", ResultLine(output));
        Assert.Contains(missing, output);
    }

    [Theory]
    [InlineData("--max-memory", "lots")]
    [InlineData("--max-memory", "0")]
    [InlineData("--frobnicate", null)]
    [InlineData("MyMod.esm", null)]
    public void Conflict_bad_arguments_exit_2_with_the_usage(string arg, string? value)
    {
        using var s = new Sandbox();
        var args = new List<string> { "conflict", "--data", s.Sub("data"), "--plugins", PluginsTxt(s, "Solo.esm"), arg };
        if (value != null) args.Add(value);
        var (code, output) = Run(args.ToArray());
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT CHECK (bad arguments", ResultLine(output));
    }

    [Fact]
    public void Missing_data_folder_exits_2_with_cannot_check()
    {
        using var s = new Sandbox();
        var (code, output) = Run("check", Solo(s), "--data", Path.Combine(s.Dir, "no-such-data"));
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT CHECK Solo.esm (", ResultLine(output));
    }

    [Fact]
    public void Every_check_has_a_hint()
    {
        // The check names the checker can report, read from its source: Add("ERROR", "links", ...), add(sev, "scenes", ...).
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "Hints.cs"))) dir = dir.Parent;
        Assert.True(dir != null, "src\\Hints.cs not found above " + AppContext.BaseDirectory);
        var re = new System.Text.RegularExpressions.Regex(@"\b[Aa]dd\((?:""(?:ERROR|WARNING)""|sev), ""([a-z-]+)""");
        var used = Directory.GetFiles(Path.Combine(dir!.FullName, "src"), "*.cs")
            .SelectMany(f => re.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.Equal(37, used.Count);   // structure, header, ids, records, read, links, navi, conditions, dialogue, scenes, editorids, itm, assets, trees, ships (0.10.0), quest-stage-unset, quest-stage-missing (0.19.0), scene-phase-missing, scene-no-exit, stage-gate-unset, stage-set-unchecked, scene-topic-unused (0.24.0), editorid-prefix (0.31.0), quest-fragment-cast, topic-info-list, topic-group-shared (0.36.0), script-property (0.37.0), partial-quest-property (0.38.0), perk-tab-count, scene-stops-quest, leveled-list-loop (0.40.0), line-group, undoes-official, listens-after-end, waits-for-alias, never-completed, scene-no-ending (0.43.0)
        Assert.Equal(used.OrderBy(x => x), Hints.ByCheck.Keys.OrderBy(x => x));
        Assert.All(Hints.ByCheck.Values, h => Assert.True(h.Length > 40 && !h.Contains('\n'), "hint too short or not one line: " + h));
        // README's "For Creation Kit and xEdit authors" section repeats each hint word for word.
        var readme = File.ReadAllText(Path.Combine(dir.FullName, "README.md"));
        Assert.All(Hints.ByCheck, kv => Assert.True(readme.Contains($"- **{kv.Key}**: {kv.Value}\n") || readme.Contains($"- **{kv.Key}**: {kv.Value}\r\n"),
            $"README.md doesn't have the hint for {kv.Key} word for word"));
    }

    // 0.41.0: what each of these three hints offers, and what it says edit can't do yet
    [Theory]
    [InlineData("header", "`edit --set-light` and `--set-medium` set the Light or Medium flag of a full plugin, `--clear-light` and `--clear-medium` take it off again, and `--set-esm` and `--clear-esm` set and clear the ESM flag. sf-mod-check can't take the Light or the Medium flag off a plugin that has both yet: in the Creation Kit,")]
    [InlineData("ids", "Records written medium-style in a full plugin: `sf-mod-check edit <plugin> --out <new file> --set-medium` sets the flag that goes with them, if it is meant to be a medium plugin. sf-mod-check can't fix an ID outside the range yet: edit --compact, --renumber, --change-id, --clear-light and --clear-medium refuse a plugin that has records outside its type's range already.")]
    [InlineData("ids", "It also can't give a record with a duplicate FormID another one yet, or a record whose master index is past the master list, which is read as the plugin's own.")]
    [InlineData("links", "For a link to a deleted record, or to one that doesn't exist (give its FormKey): `--redirect <old>=<new>` points the links to it at another record of the same type and reports the ones it leaves; it refuses a deleted navmesh or dialogue line, and a missing record when none of the links to it says which type it takes. sf-mod-check can't repair every broken link yet.")]
    [InlineData("links", "the plugin adds a record in a master's FormID range, fine only if you meant it. `--change-id <record>=<new ID>` gives it an ID of the plugin's own. Links to a record that another plugin added that way are broken without that plugin: `--unlink-injected <plugin>` takes out the ones in lists and optional fields.")]
    // 0.42.0
    [InlineData("assets", "In a list, name the row too, counted from 0: `VirtualMachineAdapter.Scripts[0].Name=<script>` names another script. sf-mod-check can't change a path in a .nif or .mat file yet.")]
    [InlineData("links", "A row of another list: `--type <type> --where \"EditorID = <name>\" --remove-row \"<list>[<row>]\"`, with the rows counted from 0. Any other link: `--type <type> --where \"EditorID = <name>\" --set \"<field>=<record>\"` names another record, and `--clear \"<field>\"` takes the link out (neither in a navmesh).")]
    [InlineData("conditions", "--set \"Conditions[0].First=<record>\"` fills parameter 1 (Second is parameter 2; where a parameter is an alias, give the alias's number), `--set \"Conditions[0].Third=<alias>\"` names the alias that the condition runs on, `--set \"Conditions[0].Function=<function>\"` gives another function, and `--remove-row \"Conditions[0]\"` takes the condition out.")]
    [InlineData("dialogue", "--type INFO --where \"FormKey = <line>\" --set \"Responses[0].Emotion=AnimFaceArchetypeNeutral\"` sets it.")]
    [InlineData("scenes", "--set \"Actions[Index=<the finding's number>].AliasID=<number>\"` changes the alias of an action, because the finding names an action by its Index and not by its row. `--set \"Actors[0].ID=<number>\"` changes the alias of an actor.")]
    [InlineData("scene-stops-quest", "--remove-from \"Flags=StopQuestWhenSceneEnds\"` takes the flag out.")]
    [InlineData("perk-tab-count", "The finding counts ranks and effects from 1 and edit counts them from 0, so this is rank 1, effect 1.")]
    [InlineData("leveled-list-loop", "--remove-row \"Entries[1]\"` takes entry 2 out, and `--set \"Entries[1].Reference=<record>\"` points it at another record: the finding counts the entries from 1, and edit counts them from 0.")]
    [InlineData("script-property", "--set \"VirtualMachineAdapter.Scripts[Name=<script>].Properties[Name=<property>].Object=<record>\"` names another record, and `.Data=` in place of `.Object=` gives a number, a text, true or false.")]
    [InlineData("script-property", "`--add-row \"VirtualMachineAdapter.Scripts[Name=<script>].Properties=[<row>]\" --set \"VirtualMachineAdapter.Scripts[Name=<script>].Properties[last].Name=<property>\" --set \"VirtualMachineAdapter.Scripts[Name=<script>].Properties[last].Object=<record>\"`. They copy the script's row <row>, counted from 0, so choose one that has the same kind of value")]
    [InlineData("script-property", "For an alias, <record> is its quest, and `--set \"VirtualMachineAdapter.Scripts[Name=<script>].Properties[last].Alias=<alias number>\"` goes with them, because the new property has the alias of the copied row until then.")]
    [InlineData("topic-info-list", "--remove-row \"TopicInfoList[0]\"` takes a line out of the list, and `--add-row TopicInfoList --set \"TopicInfoList[last]=<line>\"` puts one in.")]
    [InlineData("topic-group-shared", "--clear SharedDialog` takes that link out.")]
    [InlineData("editorids", "--type <type> --where \"FormKey = <record>\" --set \"EditorID=<new name>\"` renames one record, also one of two that share a name.")]
    [InlineData("scene-phase-missing", "--set \"StartScenePhase=<phase>\"` names another phase.")]
    public void A_hint_names_the_edit_option_that_repairs_the_fault(string check, string sentence) => Assert.Contains(sentence, Hints.ByCheck[check]);

    /// <summary>0.42.0 changes conditions, scenes, script properties, topics' lists and the rows of leveled lists, so no hint may say that it can't.</summary>
    [Fact]
    public void No_hint_says_that_edit_cant_do_what_it_does_now() => Assert.All(["conditions", "dialogue", "scene-stops-quest", "perk-tab-count", "leveled-list-loop", "script-property",
        "topic-info-list", "topic-group-shared", "scene-phase-missing", "scene-topic-unused", "editorids"], check => Assert.DoesNotContain("sf-mod-check can't", Hints.ByCheck[check]));

    // ---- 0.4.1 (review fixes, 2026-11-16) ----

    /// <summary>A plugin whose master list holds a network path: never looked up, reported as a header ERROR.</summary>
    [Fact]
    public void Network_path_master_is_refused()
    {
        using var s = new Sandbox();
        var p = Solo(s);
        var b = File.ReadAllBytes(p);
        // Rebuild the TES4 header with one extra MAST/DATA pair holding a UNC path (".invalid" never resolves).
        var hsize = BitConverter.ToInt32(b, 4);
        var mast = System.Text.Encoding.UTF8.GetBytes(@"\attacker.invalid\s\x.esm" + "\0");
        var extra = new List<byte>();
        extra.AddRange("MAST"u8.ToArray()); extra.AddRange(BitConverter.GetBytes((ushort)mast.Length)); extra.AddRange(mast);
        extra.AddRange("DATA"u8.ToArray()); extra.AddRange(BitConverter.GetBytes((ushort)8)); extra.AddRange(new byte[8]);
        var outb = new List<byte>(b[..24]);
        var hedrEnd = 24 + 6 + 12;   // HEDR comes first: 6-byte field header + 12 bytes
        outb.AddRange(b[24..hedrEnd]); outb.AddRange(extra); outb.AddRange(b[hedrEnd..]);
        var arr = outb.ToArray();
        BitConverter.GetBytes(hsize + extra.Count).CopyTo(arr, 4);
        File.WriteAllBytes(p, arr);
        var (code, output) = Run("check", p, "--data", s.Sub("data"));
        Assert.Equal(1, code);
        Assert.Contains("not a plain plugin file name", output);
        Assert.StartsWith("RESULT: FAILED", ResultLine(output));
    }

    [Fact]
    public void Missing_plugin_still_prints_a_RESULT_line()
    {
        var (code, output) = Run("check", "No-Such-Plugin-7f3a.esm");
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT CHECK", ResultLine(output));
    }

    [Fact]
    public void Unknown_option_still_prints_a_RESULT_line()
    {
        var (code, output) = Run("check", "x.esm", "--no-such-option");
        Assert.Equal(2, code);
        Assert.StartsWith("RESULT: CANNOT CHECK", ResultLine(output));
    }

    [Fact]
    public void Missing_masters_dir_is_exit_2()
    {
        using var s = new Sandbox();
        var (code, output) = Run("check", Solo(s), "--data", s.Sub("data"), "--masters-dir", Path.Combine(s.Dir, "no-such-folder"));
        Assert.Equal(2, code);
        Assert.Contains("--masters-dir", output);
        Assert.StartsWith("RESULT: CANNOT CHECK", ResultLine(output));
    }

    [Fact]
    public void Log_never_overwrites_a_plugin()
    {
        using var s = new Sandbox();
        var p = Solo(s);
        var victim = Path.Combine(s.Sub("plugin"), "Victim.txt");
        File.Copy(p, victim);   // a plugin under another extension: refused by its TES4 start
        var before = File.ReadAllBytes(p);
        var (code, output) = Run("check", p, "--data", s.Sub("data"), "--log", p);
        Assert.Equal(2, code);
        Assert.Equal(before, File.ReadAllBytes(p));
        (code, _) = Run("check", p, "--data", s.Sub("data"), "--log", victim);
        Assert.Equal(2, code);
        Assert.Equal(before, File.ReadAllBytes(victim));
        Assert.StartsWith("RESULT: CANNOT CHECK", ResultLine(output));
    }
}
